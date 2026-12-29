package io.github.realbasescu.bookdownloader

import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.net.ConnectivityManager
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.Call
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import kotlin.coroutines.coroutineContext

enum class DState { QUEUED, RESOLVING, DOWNLOADING, DONE, FAILED, CANCELED }

/** O sursă pentru același fișier: linkurile se cer abia când e nevoie (unele chei expiră). */
class DownloadSource(
    val label: String,
    val md5: String?,
    val fileName: String?,
    val isAlternative: Boolean,
    val sizeHint: Long,
    val resolve: suspend (DownloadItem) -> List<String>,
)

class DownloadItem(
    var name: String,
    val source: String,
    val expectPdf: Boolean = false,
    /** Fișier de pe un site oarecare: se acceptă doar formate de carte, verificate după conținut. */
    val strictBook: Boolean = false,
    var browserFallback: String? = null,
    /** O carte (nu un articol): un PDF de câteva pagini e doar o previzualizare. */
    val isBook: Boolean = false,
    var meta: LibraryEntry? = null,
    var libraryEntryId: String = "",
) {
    val id: String = UUID.randomUUID().toString().substring(0, 8)
    val sources = mutableListOf<DownloadSource>()
    @Volatile var state = DState.QUEUED
    @Volatile var detail = "În așteptare"
    @Volatile var currentHost = ""
    @Volatile var note = ""
    @Volatile var received = 0L
    @Volatile var total = -1L
    @Volatile var sizeHint = -1L
    @Volatile var speed = 0.0
    @Volatile var attempt = 0
    @Volatile var attemptCount = 0
    @Volatile var resultUri: String? = null
    @Volatile var mime: String = "application/octet-stream"
    @Volatile var finishedAt = 0L
    @Volatile var lastUrl: String? = null
    internal val badFiles = HashSet<String>()
    /** Serverele lăsate în pauză în timpul descărcării (au răspuns 429/503): server → (până când, ce au răspuns). */
    internal val cooled = HashMap<String, Pair<Long, String>>()
    internal var job: Job? = null
    @Volatile internal var call: Call? = null
    private val log = mutableListOf<String>()

    private val _rev = MutableStateFlow(0)
    val rev: StateFlow<Int> = _rev
    fun notifyChanged() { _rev.value++; DownloadManager.onItemChanged() }

    fun log(line: String) { synchronized(log) { log.add(SimpleDateFormat("HH:mm:ss", Locale.US).format(Date()) + "  " + line) } }
    fun logText(): String = synchronized(log) { log.joinToString("\n") }

    val finished get() = state == DState.DONE || state == DState.FAILED || state == DState.CANCELED
    val active get() = state == DState.QUEUED || state == DState.RESOLVING || state == DState.DOWNLOADING

    /** 0..1; -1 = necunoscut (bara devine animată). */
    val fraction: Float get() = when {
        state == DState.DONE -> 1f
        total > 0 -> (received.toFloat() / total).coerceIn(0f, 1f)
        sizeHint > 0 && received > 0 -> (received.toFloat() / sizeHint).coerceIn(0f, 0.99f)
        else -> -1f
    }

    val stateText: String get() = when (state) {
        DState.QUEUED -> "În așteptare"
        DState.RESOLVING -> detail
        DState.DOWNLOADING -> "De pe $currentHost" + (if (attemptCount > 1) " · link $attempt/$attemptCount" else "") + (if (note.isNotEmpty()) " · $note" else "")
        DState.DONE -> "Terminat" + (if (note.isNotEmpty()) " · $note" else "")
        DState.CANCELED -> "Anulat"
        DState.FAILED -> "Eșuat: $detail"
    }

    val progressText: String get() {
        if (state == DState.DONE) return Fmt.size(if (total > 0) total else received)
        val f = fraction
        var s = if (state == DState.DOWNLOADING && f >= 0) {
            (if (total <= 0) "~" else "") + (f * 100).toInt() + "% · " + Fmt.size(received) + (if (total > 0) " / " + Fmt.size(total) else "")
        } else if (received > 0) Fmt.size(received) else ""
        if (state == DState.DOWNLOADING && speed > 0) s += (if (s.isNotEmpty()) " · " else "") + Fmt.speed(speed)
        return s
    }
}

/** Recunoașterea tipului real după primii octeți (nu după nume). */
object FileSafety {
    val BOOK_TYPES = setOf("pdf", "epub", "djvu", "mobi", "fb2", "txt")

    fun sniff(b: ByteArray, len: Int): String? {
        if (len <= 0) return null
        fun at(off: Int, sig: String): Boolean {
            if (off + sig.length > len) return false
            for (i in sig.indices) if (b[off + i] != sig[i].code.toByte()) return false
            return true
        }
        val head = String(b, 0, minOf(len, 1024), Charsets.ISO_8859_1)
        if (at(0, "MZ")) return "exe"
        if (at(0, "%PDF") || head.indexOf("%PDF-").let { it in 0..1023 }) return "pdf"
        if (at(0, "AT&TFORM")) return "djvu"
        if (at(60, "BOOKMOBI") || at(60, "TEXtREAd")) return "mobi"
        if (at(0, "PK\u0003\u0004")) return if (head.contains("mimetypeapplication/epub+zip")) "epub" else "zip"
        if (at(0, "\u00D0\u00CF\u0011\u00E0")) return "ole"
        if (at(0, "Rar!")) return "rar"
        if (at(0, "7z\u00BC\u00AF")) return "7z"
        if (at(0, "ITSF")) return "chm"
        if (at(0, "{\\rtf")) return "rtf"
        if (at(0, "\u007FELF") || at(0, "dex\n")) return "exe"
        val t = head.trimStart('\uFEFF', ' ', '\r', '\n', '\t').lowercase()
        if (t.startsWith("<?xml") && head.contains("FictionBook")) return "fb2"
        if (t.startsWith("<!doctype html") || t.startsWith("<html") || t.startsWith("<head") || t.startsWith("<body")) return "html"
        if (t.startsWith("#!") || t.startsWith("@echo") || t.startsWith("<script") || t.startsWith("<?php")) return "script"
        var bad = 0
        val n = minOf(len, 4096)
        for (i in 0 until n) { val c = b[i].toInt() and 0xFF; if (c == 0) return null; if (c < 9 || (c in 14..31)) bad++ }
        return if (bad * 50 < n) "txt" else null
    }

    /** null = fișierul poate fi păstrat; altfel motivul respingerii. */
    fun check(b: ByteArray, len: Int, strict: Boolean): String? {
        val type = sniff(b, len)
        if (type == "exe" || type == "script") return "fișierul primit este un program sau un script, nu o carte (respins)"
        if (!strict) return null
        if (type == null) return "format necunoscut (respins: se acceptă doar PDF, EPUB, DjVu, MOBI, FB2, TXT)"
        if (type !in BOOK_TYPES) return "fișier ${type.uppercase()} (respins: se acceptă doar PDF, EPUB, DjVu, MOBI, FB2, TXT)"
        return null
    }

    fun extensionFor(f: File): String? = runCatching {
        val buf = ByteArray(4096)
        val n = f.inputStream().use { it.read(buf) }
        sniff(buf, n)?.takeIf { it in BOOK_TYPES }
    }.getOrNull()

    fun mimeFor(ext: String): String = when (ext.lowercase()) {
        "pdf" -> "application/pdf"
        "epub" -> "application/epub+zip"
        "djvu" -> "image/vnd.djvu"
        "mobi" -> "application/x-mobipocket-ebook"
        "azw3", "azw" -> "application/vnd.amazon.ebook"
        "fb2" -> "application/x-fictionbook+xml"
        "txt" -> "text/plain"
        "rtf" -> "application/rtf"
        "doc" -> "application/msword"
        "docx" -> "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
        "cbz" -> "application/vnd.comicbook+zip"
        "cbr" -> "application/vnd.comicbook-rar"
        "zip" -> "application/zip"
        "chm" -> "application/vnd.ms-htmlhelp"
        else -> "application/octet-stream"
    }
}

/**
 * Coada de descărcări. Pentru fiecare fișier:
 *  1. cere linkurile tuturor surselor și le ordonează după vitezele învățate (ProviderStats);
 *  2. trece la linkul următor dacă unul dă eroare, se blochează, trimite o pagină în loc de fișier sau e mult mai lent;
 *     când MD5-ul e cunoscut, continuă fișierul parțial de pe noul server (HTTP Range);
 *  3. verifică MD5-ul la final; un fișier greșit e aruncat și se încearcă alt link;
 *  4. dacă toate linkurile cad, reia în runde și, la nevoie, încearcă alte fișiere ale aceleiași cărți.
 * Fișierele terminate ajung în Descărcări/Book Downloader (Download/Book Downloader).
 */
object DownloadManager {
    private lateinit var app: Context
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val lock = Any()
    private val _items = MutableStateFlow<List<DownloadItem>>(emptyList())
    val items: StateFlow<List<DownloadItem>> = _items
    private val _activeCount = MutableStateFlow(0)
    val activeCount: StateFlow<Int> = _activeCount
    /** Se schimbă la fiecare actualizare (pentru notificare), cel mult de câteva ori pe secundă. */
    private val _tick = MutableStateFlow(0L)
    val tick: StateFlow<Long> = _tick
    private var running = 0
    private val roundDelays = intArrayOf(0, 10, 30, 60)
    const val FOLDER = "Book Downloader"
    private lateinit var historyFile: File
    var onFinished: ((DownloadItem) -> Unit)? = null

    fun init(ctx: Context) {
        app = ctx.applicationContext
        historyFile = File(app.filesDir, "downloads.json")
        LibraryStore.init(app)
        loadHistory()
        scope.launch {
            LibraryStore.reconcileDownloadHistory(_items.value)
            // fișierele parțiale rămase după o închidere forțată
            runCatching { partDir().listFiles()?.filter { System.currentTimeMillis() - it.lastModified() > 3 * 86400_000L }?.forEach { it.delete() } }
        }
    }

    fun partDir(): File = File(app.getExternalFilesDir(null) ?: app.filesDir, "partial").apply { mkdirs() }

    internal fun onItemChanged() {
        val now = System.currentTimeMillis()
        if (now - _tick.value > 400) _tick.value = now
    }

    private fun updateActive() { _activeCount.value = _items.value.count { it.active } }

    fun enqueue(item: DownloadItem) {
        PageRenderer.releaseIdle()
        synchronized(lock) { _items.value = listOf(item) + _items.value }
        updateActive()
        DownloadService.ensureRunning(app)
        pump()
    }

    fun cancel(item: DownloadItem) {
        if (item.state == DState.QUEUED) { item.state = DState.CANCELED; item.notifyChanged(); updateActive(); return }
        item.call?.cancel()
        item.job?.cancel()
    }

    fun retry(item: DownloadItem) {
        if (!item.finished || item.state == DState.DONE) return
        item.state = DState.QUEUED; item.detail = "În așteptare"; item.note = ""; item.received = 0; item.total = -1; item.speed = 0.0
        item.notifyChanged()
        updateActive()
        DownloadService.ensureRunning(app)
        pump()
    }

    fun remove(item: DownloadItem) {
        if (item.active) cancel(item)
        synchronized(lock) { _items.value = _items.value.filter { it !== item } }
        updateActive()
        saveHistory()
    }

    fun clearFinished() {
        synchronized(lock) { _items.value = _items.value.filter { !it.finished } }
        saveHistory()
    }

    fun removeByEntryId(entryId: String, uri: String) {
        synchronized(lock) {
            _items.value = _items.value.filterNot {
                it.finished && ((entryId.isNotBlank() && it.libraryEntryId == entryId) || (uri.isNotBlank() && it.resultUri == uri))
            }
        }
        saveHistory()
    }

    fun syncFromLibraryEntry(e: LibraryEntry) {
        var touched = false
        synchronized(lock) {
            for (it in _items.value) {
                if (it.state == DState.DONE && ((e.id.isNotBlank() && it.libraryEntryId == e.id) || (e.uri.isNotBlank() && it.resultUri == e.uri))) {
                    it.resultUri = e.uri
                    it.name = e.fileName()
                    it.meta = e
                    it.libraryEntryId = e.id
                    it.notifyChanged()
                    touched = true
                }
            }
        }
        if (touched) saveHistory()
    }

    private fun pump() {
        while (true) {
            val next: DownloadItem
            synchronized(lock) {
                if (running >= Settings.maxParallel) return
                next = _items.value.lastOrNull { it.state == DState.QUEUED } ?: return
                running++
                next.state = DState.RESOLVING; next.detail = "Pornesc…"
            }
            next.job = scope.launch {
                try { run(next) } finally {
                    synchronized(lock) { running-- }
                    next.job = null
                    next.call = null
                    if (next.finished) { next.finishedAt = System.currentTimeMillis(); saveHistory(); onFinished?.invoke(next) }
                    ProviderStats.save(true)
                    updateActive()
                    next.notifyChanged()
                    pump()
                }
            }
        }
    }

    private fun setStatus(item: DownloadItem, detail: String) {
        item.state = DState.RESOLVING
        item.detail = detail
        item.notifyChanged()
    }

    private suspend fun run(item: DownloadItem) {
        val errors = mutableListOf<String>()
        item.cooled.clear()
        try {
            val primary = item.sources[0]
            val alts = item.sources.drop(1)
            // cartea cerută de două ori, apoi celelalte fișiere ale ei, apoi încă o dată toate
            val rounds = mutableListOf(listOf(primary), listOf(primary))
            if (alts.isNotEmpty()) rounds.add(alts)
            rounds.add(listOf(primary) + alts)
            // sursele ale căror servere sunt toate în pauză: nu se mai reiau în rundele următoare
            val cooling = HashSet<DownloadSource>()
            for ((r, all) in rounds.withIndex()) {
                val round = all.filter { it !in cooling }
                if (round.isEmpty()) continue
                val wait = roundDelays[minOf(r, roundDelays.size - 1)]
                for (s in wait downTo 1) {
                    setStatus(item, "Niciun link n-a mers; reîncerc în $s s (runda ${r + 1}/${rounds.size})")
                    delay(1000)
                }
                if (r > 0) item.log("— runda ${r + 1} —")
                for (src in round) {
                    coroutineContext.ensureActive()
                    waitForNetwork(item)
                    when (trySource(item, src, errors)) {
                        Outcome.DONE -> {
                            item.state = DState.DONE; item.speed = 0.0
                            item.log("Salvat: ${item.name}")
                            return
                        }
                        Outcome.COOLING -> cooling.add(src)
                        Outcome.FAILED -> {}
                    }
                }
            }
            throw Exception(failureText(item, errors))
        } catch (e: kotlinx.coroutines.CancellationException) {
            item.state = DState.CANCELED
            item.log("Anulat.")
        } catch (e: Exception) {
            item.state = DState.FAILED
            item.detail = e.message ?: "eroare"
            item.log("Eșuat: " + item.detail)
        } finally {
            item.speed = 0.0
            for (src in item.sources) if (item.state != DState.FAILED || src.md5 == null) partFile(item, src).delete()
        }
    }

    /** „Doar pe Wi-Fi”: așteaptă o rețea fără limită de date. */
    private suspend fun waitForNetwork(item: DownloadItem) {
        val cm = app.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        while (Settings.wifiOnly && cm.isActiveNetworkMetered) {
            setStatus(item, "Aștept o rețea Wi-Fi (Setări → Doar pe Wi-Fi)")
            delay(3000)
        }
    }

    private fun summarize(errors: List<String>): String {
        val d = errors.distinct()
        return when {
            d.isEmpty() -> "niciun link de descărcare"
            d.size > 5 -> d.take(5).joinToString("; ") + " … (+${d.size - 5})"
            else -> d.joinToString("; ")
        }
    }

    /**
     * Motivul eșecului. Dacă un server a fost lăsat în pauză (a răspuns „ocupat” sau „prea multe cereri”), mesajul spune
     * asta clar, cu ora până la care nu-l mai întrebăm, și apoi ce au răspuns celelalte surse.
     */
    private fun failureText(item: DownloadItem, errors: List<String>): String {
        val worst = item.cooled.maxByOrNull { it.value.first } ?: return summarize(errors)
        val host = worst.key
        val (until, status) = worst.value
        val libgen = host.contains("booksdl", true) || host.contains("libgen", true)
        val refused = status.contains("429") || status.contains("503")
        var text = (if (libgen) "Serverul de fișiere LibGen ($host)" else "Serverul $host") +
            (if (refused) " e ocupat sau refuză acum cererile de la tine" else " nu răspunde") +
            (if (status.isNotEmpty()) " ($status)" else "") +
            (if (refused) ". Ca să nu-ți fie blocată adresa, nu-l mai încerc" else ". Nu-l mai încerc") + " până la ${Fmt.clock(until)}."
        val others = errors.filter { e -> item.cooled.keys.none { e.startsWith("$it:", true) } }
        text += if (others.isNotEmpty()) " Celelalte surse n-au mers: ${summarize(others)}." else " Nicio altă sursă nu a avut fișierul."
        return "$text Reîncearcă după ora aceea."
    }

    private fun partFile(item: DownloadItem, src: DownloadSource): File {
        var stem = FileNames.sanitize(FileNames.stem(src.fileName ?: item.name))
        if (stem.length > 60) stem = stem.substring(0, 60).trim()
        return File(partDir(), stem + "." + item.id + (src.md5?.let { "-" + it.take(6) } ?: "") + ".part")
    }

    private enum class Kind { OK, SLOW, BUSY, FAIL, PAGE }
    /** DONE = fișierul e descărcat și verificat; COOLING = toate linkurile duc la servere aflate în pauză. */
    private enum class Outcome { DONE, FAILED, COOLING }
    private class Res(var kind: Kind, val host: String, var error: String?) {
        var next: List<String> = emptyList()
        var status = 0                  // codul HTTP când serverul a răspuns cu o eroare
        var retryAfterMs: Long? = null  // cât cere serverul să așteptăm (antetul Retry-After)
    }

    private suspend fun trySource(item: DownloadItem, src: DownloadSource, errors: MutableList<String>): Outcome {
        item.sizeHint = src.sizeHint
        setStatus(item, if (src.isAlternative) "Caut linkuri pentru alt fișier al cărții…" else "Caut linkurile de descărcare…")
        val urls: List<String> = try { src.resolve(item) } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
            errors.add(e.message ?: "eroare la linkuri"); item.log("Linkuri: ${e.message}"); return Outcome.FAILED
        }
        if (urls.isEmpty()) { errors.add("niciun link găsit"); return Outcome.FAILED }
        val ordered = ProviderStats.order(urls.filter { it.isNotEmpty() }.distinct()).toMutableList()
        item.log((if (src.isAlternative) "Alt fișier (${src.label}): " else "") + "${ordered.size} linkuri: " +
            ordered.joinToString(", ") { Http.hostOf(it) + " ~" + Fmt.speed(ProviderStats.expectedSpeed(Http.hostOf(it))) })
        val canResume = src.md5 != null
        val part = partFile(item, src)
        if (!canResume) part.delete()

        val slow = mutableListOf<String>()
        val tried = HashSet<String>()
        val deadHosts = HashSet<String>()
        var pageHops = 0
        var i = 0
        while (i < ordered.size) {
            val url = ordered[i]
            tried.add(url)
            item.attempt = i + 1
            item.attemptCount = ordered.size
            val via = ProviderStats.resolveHost(Http.hostOf(url))
            if (via in deadHosts) { item.log("${Http.hostOf(url)}: sar peste (duce la $via, care tocmai a căzut)"); i++; continue }
            val cool = ProviderStats.cooling(Http.hostOf(url))
            if (cool != null) {
                // serverul a refuzat de curând („ocupat”, „prea multe cereri”): nu-l mai întrebăm până expiră pauza
                item.log("${Http.hostOf(url)}: sar peste (" + (if (cool.server != Http.hostOf(url).lowercase()) "duce la ${cool.server}, " else "") +
                    "în pauză până la ${Fmt.clock(cool.until)}" + (if (cool.reason.isNotEmpty()) " după ${cool.reason}" else "") + ")")
                item.cooled.getOrPut(cool.server) { cool.until to cool.reason }
                i++; continue
            }
            if (src.md5 != null && "${src.md5}|$via" in item.badFiles) { item.log("${Http.hostOf(url)}: sar peste ($via a trimis deja un fișier greșit)"); i++; continue }
            val remaining = ordered.drop(i + 1)
            val bestOther: ((String) -> Double)? = if (Settings.switchSlow && remaining.isNotEmpty()) { current ->
                remaining.filter { !ProviderStats.resolveHost(Http.hostOf(it)).equals(current, true) }
                    .maxOfOrNull { ProviderStats.expectedSpeed(Http.hostOf(it)) } ?: 0.0
            } else null
            val res = attemptWithRetry(item, url, part, canResume, bestOther)
            when {
                res.kind == Kind.OK -> { if (finish(item, src, part, res.host, errors)) return Outcome.DONE }
                res.kind == Kind.SLOW -> slow.add(url)
                res.kind == Kind.PAGE && pageHops < 12 && res.next.any { it !in tried && it !in ordered } -> {
                    val next = res.next.filter { it !in tried && it !in ordered }.take(4)
                    pageHops += next.size
                    item.log("Pagina de pe ${res.host} trimite la: " + next.joinToString(", ") { Http.hostOf(it) })
                    ordered.addAll(i + 1, next)
                }
                else -> {
                    errors.add("${res.host}: ${res.error}")
                    if (res.kind == Kind.FAIL && res.host.isNotEmpty() && res.error?.startsWith("HTTP 5") == true) deadHosts.add(res.host)
                }
            }
            i++
        }
        // toate celelalte au căzut: ne întoarcem la cele lente și le lăsăm să termine
        for (url in slow) {
            item.log("Revin la ${Http.hostOf(url)} (lent, dar funcțional).")
            val res = attemptWithRetry(item, url, part, canResume, null)
            if (res.kind == Kind.OK && finish(item, src, part, res.host, errors)) return Outcome.DONE
            if (res.kind != Kind.OK) errors.add("${res.host}: ${res.error}")
        }
        return if (ordered.all { ProviderStats.cooling(Http.hostOf(it)) != null }) Outcome.COOLING else Outcome.FAILED
    }

    private suspend fun attemptWithRetry(item: DownloadItem, url: String, part: File, canResume: Boolean, bestOther: ((String) -> Double)?): Res {
        fun logIt(r: Res) = item.log(Http.hostOf(url) + (if (r.host != Http.hostOf(url)) " → " + r.host else "") + ": " + (if (r.kind == Kind.OK) "transfer complet" else r.error))
        var res = attempt(item, url, part, canResume, bestOther)
        logIt(res)
        // 416: fișierul parțial nu se potrivea și s-a șters, deci o luăm imediat de la capăt.
        // 502/504: legătura dintre Cloudflare și server a picat; o singură reîncercare după 5 s.
        // 429/503 („prea multe cereri”, „ocupat”) nu se reîncearcă: insistența e exact ce duce la blocarea adresei.
        if (res.kind == Kind.BUSY && res.status in setOf(416, 502, 504)) {
            if (res.status != 416) { setStatus(item, "${Http.hostOf(url)} nu răspunde (${res.error}), reîncerc o dată în 5 s…"); delay(5000) }
            res = attempt(item, url, part, canResume, bestOther)
            logIt(res)
        }
        if (res.kind == Kind.BUSY) {
            res.kind = Kind.FAIL
            if (res.status == 416) { ProviderStats.recordFailure(res.host, res.error); return res }
            val shortPause = res.status == 502 || res.status == 504
            val status = "HTTP ${res.status}"
            val until = ProviderStats.startCooldown(res.host, res.retryAfterMs, status, shortPause)
            item.cooled[res.host.lowercase()] = until to status
            res.error = status + (if (shortPause) ", serverul nu răspunde" else ", ocupat sau refuză cererile") + "; nu-l mai încerc până la ${Fmt.clock(until)}"
            item.log("${res.host}: pauză până la ${Fmt.clock(until)} ($status" + (res.retryAfterMs?.let { ", Retry-After ${it / 1000} s" } ?: "") + ")")
        }
        return res
    }

    /** Antetul Retry-After (secunde sau dată HTTP), în ms; null dacă lipsește. */
    private fun retryAfterOf(resp: okhttp3.Response): Long? {
        val v = resp.header("Retry-After")?.trim() ?: return null
        v.toLongOrNull()?.let { return it * 1000 }
        val date = runCatching { java.text.SimpleDateFormat("EEE, dd MMM yyyy HH:mm:ss zzz", Locale.US).parse(v) }.getOrNull() ?: return null
        return (date.time - System.currentTimeMillis()).takeIf { it > 0 }
    }

    private const val HTML_REASON = "serverul a trimis o pagină web în loc de fișier"

    /** Un transfer de pe un link. Păstrează fișierul parțial când se poate relua de pe alt server. */
    private suspend fun attempt(item: DownloadItem, url: String, part: File, canResume: Boolean, bestOther: ((String) -> Double)?): Res = withContext(Dispatchers.IO) {
        val host = Http.hostOf(url)
        item.state = DState.DOWNLOADING
        item.currentHost = host
        item.lastUrl = url
        item.speed = 0.0
        var existing = if (canResume && part.exists()) part.length() else 0L
        if (!canResume) part.delete()
        item.received = existing
        item.total = -1
        item.notifyChanged()

        var sessionBytes = 0L
        val t0 = System.nanoTime()
        fun now() = (System.nanoTime() - t0) / 1e9
        var transferStart = -1.0
        var finalHost = host
        try {
            val rb = try { Request.Builder().url(url) } catch (e: IllegalArgumentException) { return@withContext Res(Kind.FAIL, host, "adresă invalidă") }
            if (existing > 0) rb.header("Range", "bytes=$existing-")
            val call = Http.fileClient.newCall(rb.build())
            item.call = call
            call.await().use { resp ->
                finalHost = Http.hostOf(resp.request.url.toString())
                ProviderStats.recordAlias(host, finalHost)
                item.currentHost = finalHost
                val status = resp.code
                if (status == 416 && existing > 0) { part.delete(); return@withContext Res(Kind.BUSY, finalHost, "reluare refuzată (416), o iau de la capăt").also { it.status = 416 } }
                if (!resp.isSuccessful) {
                    val busy = status == 502 || status == 503 || status == 429 || status == 504
                    if (!busy) ProviderStats.recordFailure(finalHost, "HTTP $status")
                    return@withContext Res(if (busy) Kind.BUSY else Kind.FAIL, finalHost, "HTTP $status").also { it.status = status; it.retryAfterMs = retryAfterOf(resp) }
                }
                val append = existing > 0 && status == 206
                if (existing > 0 && !append) { existing = 0; item.received = 0 } else if (append) item.note = "reluat de la " + Fmt.size(existing)
                val body = resp.body ?: return@withContext Res(Kind.FAIL, finalHost, "răspuns gol")
                val mediaType = body.contentType()?.toString() ?: ""
                val cr = resp.header("Content-Range")
                val len = body.contentLength()
                item.total = when {
                    append && cr != null -> cr.substringAfterLast('/').toLongOrNull() ?: -1
                    len > 0 -> existing + len
                    else -> -1
                }
                val input = body.byteStream()
                val buffer = ByteArray(64 * 1024)
                var head = 0
                if (!append) {
                    while (head < 1024) { val n = input.read(buffer, head, 1024 - head); if (n <= 0) break; head += n }
                    if (head == 0) { ProviderStats.recordFailure(finalHost, "răspuns gol"); return@withContext Res(Kind.FAIL, finalHost, "răspuns gol") }
                    val reason = validate(buffer, head, mediaType, item.expectPdf) ?: FileSafety.check(buffer, head, item.strictBook)
                    if (reason != null) {
                        if (reason == HTML_REASON) {
                            // pagina intermediară (max. 1 MB): căutăm în ea linkul real de descărcare
                            val bos = java.io.ByteArrayOutputStream()
                            bos.write(buffer, 0, head)
                            while (bos.size() < (1 shl 20)) { val n = input.read(buffer); if (n <= 0) break; bos.write(buffer, 0, n) }
                            val page = String(bos.toByteArray(), Charsets.UTF_8)
                            val found = extractDownloadLinks(page, resp.request.url.toString())
                            val challenge = Http.isChallenge(HttpResult(status, page))
                            val pr = Res(Kind.PAGE, finalHost, if (challenge) "cere verificare anti-bot (se poate deschide în browser)" else reason)
                            pr.next = found
                            if (found.isEmpty()) ProviderStats.recordFailure(finalHost, pr.error)
                            return@withContext pr
                        }
                        ProviderStats.recordFailure(finalHost, reason)
                        return@withContext Res(Kind.FAIL, finalHost, reason)
                    }
                }
                FileOutputStream(part, append).use { out ->
                    if (head > 0) { out.write(buffer, 0, head); item.received += head; sessionBytes += head }
                    transferStart = now()
                    val samples = ArrayDeque<Pair<Double, Long>>()
                    var lastNotify = 0.0
                    while (true) {
                        coroutineContext.ensureActive()
                        val n = input.read(buffer)
                        if (n <= 0) break
                        out.write(buffer, 0, n)
                        item.received += n
                        sessionBytes += n
                        val t = now()
                        samples.addLast(t to sessionBytes)
                        while (samples.size > 2 && t - samples.first().first > 8) samples.removeFirst()
                        if (t - lastNotify > 0.4) {
                            lastNotify = t
                            val first = samples.first()
                            val span = t - first.first
                            if (span > 0.5) item.speed = (sessionBytes - first.second) / span
                            item.notifyChanged()
                            val slow = slowReason(item, finalHost, t - transferStart, bestOther)
                            if (slow != null) {
                                ProviderStats.recordSpeed(finalHost, sessionBytes, t - transferStart)
                                return@withContext Res(Kind.SLOW, finalHost, slow)
                            }
                        }
                    }
                    if (samples.size >= 2) {
                        val first = samples.first()
                        val span = now() - first.first
                        if (span > 0.2) item.speed = (sessionBytes - first.second) / span
                    }
                    item.notifyChanged()
                }
            }
            ProviderStats.recordSpeed(finalHost, sessionBytes, now() - maxOf(0.0, transferStart))
            if (item.total > 0 && item.received < item.total) {
                ProviderStats.recordFailure(finalHost, "transfer întrerupt")
                return@withContext Res(Kind.FAIL, finalHost, "transfer întrerupt la ${item.received * 100 / item.total}%")
            }
            Res(Kind.OK, finalHost, null)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            coroutineContext.ensureActive()
            if (transferStart >= 0) ProviderStats.recordSpeed(finalHost, sessionBytes, now() - transferStart)
            val err = if (e is java.io.InterruptedIOException || e is java.net.SocketTimeoutException)
                (if (sessionBytes > 0) "conexiunea s-a blocat la " + Fmt.size(item.received) else "serverul nu răspunde") else Http.describe(e)
            ProviderStats.recordFailure(finalHost, err)
            Res(Kind.FAIL, finalHost, err)
        } finally {
            item.call = null
        }
    }

    /** După 12 s de transfer: dacă viteza e sub o treime din a celui mai bun alt server și mai e mult de descărcat. */
    private fun slowReason(item: DownloadItem, host: String, elapsed: Double, bestOther: ((String) -> Double)?): String? {
        if (bestOther == null || elapsed < 12 || item.speed <= 0) return null
        val other = bestOther(host)
        if (other <= 0) return null
        val remaining = if (item.total > 0) (item.total - item.received).toDouble() else Double.MAX_VALUE
        val etaHere = remaining / item.speed
        val etaThere = remaining / other + 10
        if (etaHere < 25) return null
        if (item.speed < other / 3 && etaThere < etaHere / 2) return "prea lent (${Fmt.speed(item.speed)}); trec pe un server cu ~${Fmt.speed(other)}"
        if (item.speed < 8 * 1024 && elapsed > 20) return "aproape oprit (${Fmt.speed(item.speed)}); încerc alt server"
        return null
    }

    private fun validate(buf: ByteArray, len: Int, mediaType: String, expectPdf: Boolean): String? {
        val start = String(buf, 0, minOf(len, 512), Charsets.ISO_8859_1).trimStart().lowercase()
        val looksHtml = start.startsWith("<!doctype html") || start.startsWith("<html") || start.startsWith("<head") ||
            (mediaType.contains("html") && start.startsWith("<"))
        if (looksHtml) return HTML_REASON
        if (expectPdf && !start.startsWith("%pdf")) return "fișierul primit nu este PDF"
        return null
    }

    /** Linkurile de descărcare dintr-o pagină intermediară (butonul GET de pe LibGen, IPFS, fișiere directe). */
    fun extractDownloadLinks(html: String, pageUrl: String): List<String> {
        val list = mutableListOf<String>()
        for (m in Regex("<a\\b[^>]*\\bhref\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>([\\s\\S]{0,300}?)</a>", RegexOption.IGNORE_CASE).findAll(html)) {
            val href = Html.decode(m.groupValues[1])
            val text = Html.text(m.groupValues[2]).trim().lowercase()
            if (href.startsWith("#") || href.startsWith("javascript:") || href.contains("torrent") || href.startsWith("magnet:")) continue
            val useful = href.contains("get.php?") || href.contains("/ipfs/") || href.contains("/api/download?") ||
                Regex("\\.(pdf|epub|mobi|azw3?|djvu|fb2|cbz|cbr|zip|rar|7z|doc|docx|rtf|txt|chm)(\\?|$)", RegexOption.IGNORE_CASE).containsMatchIn(href) ||
                text == "get" || text == "download" || text == "descarcă" || text == "descarca"
            if (!useful) continue
            val abs = Html.resolve(pageUrl, href) ?: continue
            if (abs.startsWith("http") && abs !in list) list.add(abs)
        }
        return list
    }

    private fun md5Of(f: File): String {
        val md = MessageDigest.getInstance("MD5")
        f.inputStream().buffered(1 shl 20).use { s -> val b = ByteArray(1 shl 16); while (true) { val n = s.read(b); if (n <= 0) break; md.update(b, 0, n) } }
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    /** Verifică MD5-ul și mută fișierul în Descărcări/Book Downloader. */
    private suspend fun finish(item: DownloadItem, src: DownloadSource, part: File, host: String, errors: MutableList<String>): Boolean {
        if (Settings.verifyMd5 && src.md5 != null) {
            setStatus(item, "Verific MD5…")
            val actual = withContext(Dispatchers.IO) { md5Of(part) }
            if (!actual.equals(src.md5, true)) {
                item.log("MD5 greșit de la $host: $actual (așteptat ${src.md5})")
                ProviderStats.recordFailure(host, "fișier cu MD5 greșit")
                item.badFiles.add("${src.md5}|$host")
                errors.add("$host: fișier diferit de cel cerut (MD5)")
                part.delete()
                return false
            }
            item.log("MD5 verificat: $actual")
        }
        var name = src.fileName ?: item.name
        // tipul real decide extensia (numele dat de sursă poate minți)
        val real = FileSafety.extensionFor(part)
        if (item.strictBook) {
            if (real == null) {
                item.log("Respins: $host a trimis un fișier care nu e o carte.")
                errors.add("$host: fișierul nu e o carte (respins)")
                part.delete()
                return false
            }
            name = FileNames.stem(name) + "." + real
        } else if (real != null && real != "txt" && FileNames.ext(name) != real && FileNames.ext(name) !in setOf("azw3", "azw", "cbz", "cbr")) {
            name = FileNames.stem(name) + "." + real
        }
        var previewPages = -1
        if (item.isBook && (real == "pdf" || FileNames.ext(name).equals("pdf", true))) {
            // o „carte” de câteva pagini e de obicei previzualizarea editurii sau a magazinului, nu cartea întreagă
            setStatus(item, "Verific fișierul…")
            val pages = withContext(Dispatchers.IO) { Relevance.pdfPagesInFile(part) }
            if (pages in 1..Relevance.PREVIEW_MAX_PAGES) previewPages = pages
        }
        setStatus(item, "Salvez fișierul…")
        val (uri, savedName) = withContext(Dispatchers.IO) { publish(part, name) }
        item.resultUri = uri
        item.name = savedName
        item.mime = FileSafety.mimeFor(FileNames.ext(savedName))
        if (item.total <= 0) item.total = item.received
        withContext(Dispatchers.IO) { LibraryStore.registerFinishedDownload(item, uri, savedName) }
        if (src.isAlternative) item.note = "alt fișier al aceleiași cărți"
        if (previewPages > 0) {
            item.note = "PREVIZUALIZARE: doar $previewPages " + (if (previewPages == 1) "pagină" else "pagini") + ", nu cartea întreagă"
            item.log("Fișierul are doar $previewPages pagini: pare o previzualizare (fragment), nu cartea întreagă. Încearcă altă sursă.")
        }
        ProviderStats.recordSuccess(host)
        return true
    }

    /** Mută fișierul terminat în Download/Book Downloader (MediaStore pe Android 10+, fișier direct pe Android 8–9). */
    internal fun publish(part: File, name: String): Pair<String, String> {
        val mime = FileSafety.mimeFor(FileNames.ext(name))
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val resolver = app.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, name)
                put(MediaStore.Downloads.MIME_TYPE, mime)
                put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + FOLDER)
                put(MediaStore.Downloads.IS_PENDING, 1)
            }
            val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: throw Exception("nu pot crea fișierul în Descărcări")
            try {
                resolver.openOutputStream(uri)!!.use { out -> part.inputStream().use { it.copyTo(out, 1 shl 16) } }
                values.clear(); values.put(MediaStore.Downloads.IS_PENDING, 0)
                resolver.update(uri, values, null, null)
            } catch (e: Exception) {
                runCatching { resolver.delete(uri, null, null) }
                throw Exception("nu pot salva fișierul: " + (e.message ?: "spațiu insuficient?"))
            }
            part.delete()
            // numele final (MediaStore adaugă „(1)” dacă există deja)
            val finalName = runCatching {
                resolver.query(uri, arrayOf(MediaStore.Downloads.DISPLAY_NAME), null, null, null)?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
            }.getOrNull() ?: name
            return uri.toString() to finalName
        }
        // Android 8–9: folderul public Download (permisiunea de scriere se cere la prima descărcare);
        // fără permisiune, fișierul rămâne în folderul aplicației
        @Suppress("DEPRECATION")
        val publicDir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), FOLDER)
        val dir = if (Permissions.canWriteLegacy(app) && (publicDir.isDirectory || publicDir.mkdirs())) publicDir
        else File(app.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: app.filesDir, FOLDER).apply { mkdirs() }
        var target = File(dir, name)
        var i = 2
        while (target.exists()) { target = File(dir, FileNames.stem(name) + " ($i)." + FileNames.ext(name)); i++ }
        if (!part.renameTo(target)) { part.inputStream().use { inp -> target.outputStream().use { inp.copyTo(it) } }; part.delete() }
        MediaScannerConnection.scanFile(app, arrayOf(target.absolutePath), arrayOf(mime), null)
        return ("file://" + target.absolutePath) to target.name
    }

    // ------------------------------------------------------------------ istoricul descărcărilor terminate
    private fun saveHistory() {
        val arr = JSONArray()
        _items.value.filter { it.state == DState.DONE && it.resultUri != null }.take(300).forEach {
            arr.put(JSONObject().put("name", it.name).put("source", it.source).put("uri", it.resultUri).put("mime", it.mime)
                .put("size", if (it.total > 0) it.total else it.received).put("at", it.finishedAt).put("entryId", it.libraryEntryId))
        }
        runCatching { historyFile.writeText(arr.toString()) }
    }

    private fun loadHistory() {
        val arr = runCatching { JSONArray(historyFile.readText()) }.getOrNull() ?: return
        val list = mutableListOf<DownloadItem>()
        for (i in 0 until arr.length()) {
            val o = arr.optJSONObject(i) ?: continue
            val it = DownloadItem(o.optString("name"), o.optString("source"))
            it.state = DState.DONE
            it.resultUri = o.optString("uri")
            it.mime = o.optString("mime", "application/octet-stream")
            it.total = o.optLong("size", -1)
            it.received = it.total
            it.finishedAt = o.optLong("at")
            it.libraryEntryId = o.optString("entryId")
            list.add(it)
        }
        _items.value = list
    }
}
