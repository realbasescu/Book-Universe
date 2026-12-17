package io.github.realbasescu.bookdownloader

import android.content.Context
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.Request
import org.json.JSONArray
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.locks.ReentrantReadWriteLock
import java.util.zip.ZipFile

/**
 * Harta detaliată (port al VectorMap.cs din versiunea Windows): o arhivă cu plăci vectoriale, stilul și fonturile,
 * generată din OpenStreetMap cu tools/map și publicată pe GitHub ca release „harta-AAAA-LL-ZZ” (fișierul harta-romania.zip).
 * Nu vine cu aplicația: se descarcă la cerere, din pagina Hartă, și se păstrează în memoria internă a aplicației.
 * Pagina hărții o citește prin https://appassets.androidplatform.net/map/harta/… (servită de aici, din arhivă).
 */
object VectorMap {
    const val TAG_PREFIX = "harta-"
    private const val ASSET = "harta-romania.zip"

    class Release(val tag: String, val url: String, val sha256: String?, val size: Long)

    /** Descărcarea în curs (sau ultima): ce arată pagina hărții și Setările. */
    data class Download(val active: Boolean = false, val done: Long = 0, val total: Long = 0, val error: String? = null, val finished: String? = null)

    private val _download = MutableStateFlow(Download())
    val download: StateFlow<Download> = _download
    /** Schimbă la fiecare instalare sau ștergere a hărții (pentru Setări). */
    val changed = MutableStateFlow(0)

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    @Volatile private var job: Job? = null
    @Volatile private var dir: File? = null
    private val rwLock = ReentrantReadWriteLock()
    private val memCache = object : android.util.LruCache<String, ByteArray>(4 * 1024 * 1024) {
        override fun sizeOf(key: String, value: ByteArray) = value.size
    }
    private var zip: ZipFile? = null

    /** Ultima hartă publicată (aflată o dată pe sesiune) și dacă utilizatorul a ales „Mai târziu”. */
    @Volatile var release: Release? = null; private set
    @Volatile var releaseChecked = false; private set
    @Volatile var later = false

    private fun dir(ctx: Context): File = dir ?: File(ctx.applicationContext.filesDir, "harta").also { dir = it }
    private fun zipFile(ctx: Context) = File(dir(ctx), ASSET)
    private fun tagFile(ctx: Context) = File(dir(ctx), "versiune.txt")

    fun installed(ctx: Context) = zipFile(ctx).isFile
    fun installedTag(ctx: Context): String = runCatching { tagFile(ctx).readText().trim() }.getOrDefault("")
    fun installedSize(ctx: Context): Long = zipFile(ctx).let { if (it.isFile) it.length() else 0L }
    fun updateAvailable(ctx: Context): Boolean = release?.let { installed(ctx) && it.tag > installedTag(ctx) } ?: false

    /** Un fișier din arhivă (style.json, tiles/z/x/y.pbf, fonts/…); null dacă lipsește. */
    fun read(ctx: Context, path: String): ByteArray? {
        if (path.contains("..")) return null
        memCache.get(path)?.let { return it }
        var bytes: ByteArray? = null
        rwLock.readLock().lock()
        var z = zip
        if (z == null) {
            rwLock.readLock().unlock()
            rwLock.writeLock().lock()
            try {
                z = zip ?: run {
                    val f = zipFile(ctx)
                    if (f.isFile) runCatching { ZipFile(f) }.getOrNull()?.also { zip = it } else null
                }
                if (z != null) {
                    val e = z.getEntry(path)
                    if (e != null) bytes = runCatching { z.getInputStream(e).use { it.readBytes() } }.getOrNull()
                }
            } finally {
                rwLock.writeLock().unlock()
            }
        } else {
            try {
                val e = z.getEntry(path)
                if (e != null) bytes = runCatching { z.getInputStream(e).use { it.readBytes() } }.getOrNull()
            } finally {
                rwLock.readLock().unlock()
            }
        }
        if (bytes != null && bytes!!.size in 1..(512 * 1024)) {
            memCache.put(path, bytes!!)
        }
        return bytes
    }

    private fun close() {
        rwLock.writeLock().lock()
        try {
            memCache.evictAll()
            runCatching { zip?.close() }
            zip = null
        } finally {
            rwLock.writeLock().unlock()
        }
    }

    fun delete(ctx: Context) {
        close()
        zipFile(ctx).delete(); tagFile(ctx).delete()
        changed.value++
    }

    /** Cea mai nouă hartă publicată pe GitHub (release-urile „harta-…” cu fișierul harta-romania.zip). */
    suspend fun find(force: Boolean = false): Release? {
        if (releaseChecked && !force) return release
        val r = Http.getText("https://api.github.com/repos/${Updater.REPO}/releases?per_page=50", 20_000, appUa = true, accept = "application/vnd.github+json")
        if (r.status == 403 || r.status == 429) throw Exception("GitHub limitează temporar cererile; încearcă mai târziu")
        if (!r.ok) throw Exception(r.error ?: "GitHub: HTTP ${r.status}")
        val arr = runCatching { JSONArray(r.body) }.getOrNull() ?: throw Exception("GitHub: răspuns neașteptat")
        var best: Release? = null
        for (i in 0 until arr.length()) {
            val rel = arr.optJSONObject(i) ?: continue
            if (rel.optBoolean("draft") || rel.optBoolean("prerelease")) continue
            val tag = rel.str("tag_name")
            if (!tag.startsWith(TAG_PREFIX) || (best != null && tag <= best.tag)) continue
            val asset = rel.objs("assets").firstOrNull { it.str("name").equals(ASSET, true) } ?: continue
            var sha = asset.str("digest").takeIf { it.startsWith("sha256:", true) }?.substring(7)
            if (sha == null) sha = Regex("SHA-?256[^0-9a-fA-F]{0,20}([0-9a-fA-F]{64})", RegexOption.IGNORE_CASE).find(rel.str("body"))?.groupValues?.get(1)
            best = Release(tag, asset.str("browser_download_url"), sha?.lowercase(), asset.optLong("size", -1))
        }
        release = best
        releaseChecked = true
        return best
    }

    /** Pornește descărcarea (o singură dată; continuă și dacă utilizatorul pleacă de pe hartă). */
    fun start(ctx: Context) {
        if (job?.isActive == true) return
        val app = ctx.applicationContext
        _download.value = Download(active = true)
        job = scope.launch {
            try {
                val r = find(force = release == null) ?: throw Exception("harta nu e publicată (încă) pe pagina GitHub a aplicației.")
                fetch(app, r)
                _download.value = Download(finished = r.tag)
                changed.value++
            } catch (e: kotlinx.coroutines.CancellationException) {
                _download.value = Download()
            } catch (e: Exception) {
                _download.value = Download(error = e.message ?: e.toString())
            }
        }
    }

    fun stop() { job?.cancel() }

    private suspend fun fetch(ctx: Context, r: Release) = withContext(Dispatchers.IO) {
        if (!r.url.startsWith("https://github.com/${Updater.REPO}/releases/download/", true)) throw Exception("linkul nu este din repo-ul aplicației.")
        val sha = r.sha256 ?: throw Exception("release-ul hărții nu are hash SHA-256, așa că nu poate fi verificat.")
        val d = dir(ctx).apply { mkdirs() }
        val part = File(d, "$ASSET.part")
        val md = MessageDigest.getInstance("SHA-256")
        var done = 0L
        try {
            Http.fileClient.newCall(Request.Builder().url(r.url).header("User-Agent", Http.APP_AGENT).build()).await().use { resp ->
                if (!resp.isSuccessful) throw Exception("GitHub: HTTP ${resp.code}")
                val body = resp.body ?: throw Exception("răspuns gol")
                val total = body.contentLength().takeIf { it > 0 } ?: r.size
                var last = 0L
                body.byteStream().use { input ->
                    part.outputStream().use { out ->
                        val buf = ByteArray(64 * 1024)
                        while (true) {
                            ensureActive()
                            val n = input.read(buf)
                            if (n <= 0) break
                            out.write(buf, 0, n); md.update(buf, 0, n); done += n
                            val now = System.currentTimeMillis()
                            if (now - last > 250) { last = now; _download.value = Download(active = true, done = done, total = total) }
                        }
                    }
                }
                if (total > 0 && done != total) throw Exception("descărcarea s-a întrerupt (${done / 1048576} din ${total / 1048576} MB).")
            }
            val hash = md.digest().joinToString("") { "%02x".format(it) }
            if (hash != sha) throw Exception("arhiva descărcată nu are hash-ul așteptat; încearcă din nou.")
            ZipFile(part).use { if (it.getEntry("style.json") == null) throw Exception("arhiva nu conține o hartă.") }
            close()
            val target = zipFile(ctx)
            target.delete()
            if (!part.renameTo(target)) throw Exception("nu pot salva harta în memoria aplicației.")
            tagFile(ctx).writeText(r.tag)
        } finally {
            part.delete()
        }
    }
}
