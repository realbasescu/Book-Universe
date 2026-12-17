package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

class MirrorInfo(var service: String, val domain: String, val status: String, val section: String) {
    val url get() = "https://$domain"
}

/**
 * Listele de oglinzi LibGen, Sci-Hub, Anna's Archive, Randombook, Memory of the World. Stările vin de la open-slum.org
 * (Shadow Library Uptime Monitor); aplicația încearcă oglinzile în ordinea stării și ține minte ultima care a mers.
 */
object Mirrors {
    const val OPEN_SLUM = "https://open-slum.org/"
    const val OPEN_SLUM_FALLBACK = "https://open-slum.pages.dev/"

    private val lock = Any()
    val libGen = mutableListOf("libgen.li", "libgen.gl", "libgen.la", "libgen.vg", "libgen.bz")
    val sciHub = mutableListOf("sci-hub.ru", "sci-hub.st", "sci-hub.reatk.com", "sci-hub.su", "sci-hub.box", "sci-hub.red", "sci-hub.shop", "sci-hub.vg", "sci-hub.al")
    val anna = mutableListOf("annas-archive.gl", "annas-archive.pk", "annas-archive.gd")
    val annaFiles = mutableListOf("yqrii5.org", "wbsg8v.xyz")
    val randombook = mutableListOf("randombook.org", "libgen.pw", "libgen.me", "libgen.xyz")
    val zlib = mutableListOf("z-library.sk", "z-lib.sk", "1lib.sk", "z-lib.gl", "z-lib.gd", "go-to-library.sk", "library-access.sk")
    val welib = mutableListOf("welib.org")
    val motw = mutableListOf("library.memoryoftheworld.org")
    val liber3 = mutableListOf("liber3.eth.limo")
    val dynamicMirrors = mutableListOf<String>()

    @Volatile var workingLibGen: String? = null
    @Volatile var workingSciHub: String? = null
    @Volatile var workingAnna: String? = null
    @Volatile var workingRandombook: String? = null
    @Volatile var workingMotw: String? = null
    @Volatile var workingDynamic: String? = null

    private val status = HashMap<String, String>()
    private val probed = HashMap<String, Int>()   // 0 merge, 1 lent/verificare, 4 nu merge

    private val _all = MutableStateFlow<List<MirrorInfo>>(emptyList())
    val all: StateFlow<List<MirrorInfo>> = _all
    private val _lastUpdate = MutableStateFlow(0L)
    val lastUpdate: StateFlow<Long> = _lastUpdate

    private fun rank(domain: String): Int = synchronized(lock) {
        probed[domain]?.let { return it }
        when (status[domain] ?: "UNKNOWN") {
            "UP" -> 0; "PROTECTED" -> 1; "DEGRADED", "COLLECTING" -> 2; "UNKNOWN" -> 3; else -> 4
        }
    }

    private fun ordered(list: List<String>, working: String?): List<String> {
        val copy = synchronized(lock) { list.toList() }
        return copy.withIndex().sortedWith(compareBy({ if (it.value == working) -1 else rank(it.value) }, { it.index })).map { it.value }
    }

    fun orderedLibGen() = ordered(libGen, workingLibGen)
    fun orderedSciHub() = ordered(sciHub, workingSciHub)
    fun orderedAnna() = ordered(anna + welib, workingAnna)
    fun orderedRandombook() = ordered(randombook, workingRandombook)
    fun orderedZLib() = ordered(zlib, null)
    fun orderedMotw() = ordered(motw, workingMotw)
    fun orderedLiber3() = ordered(liber3, null)
    fun orderedDynamic() = ordered(dynamicMirrors, workingDynamic)

    fun statusOf(domain: String): String = synchronized(lock) { status[domain] ?: "—" }

    fun usedFor(domain: String): String = when {
        domain in libGen -> "cărți: căutare + linkuri de descărcare"
        domain in sciHub -> "articole: PDF după DOI"
        domain in motw -> "cărți: căutare + descărcare directă"
        domain in randombook -> "cărți: căutare + linkuri după MD5"
        domain in annaFiles -> "cărți: serverele de fișiere Anna's Archive"
        domain in anna || domain in welib -> "cărți: căutare + linkuri, dacă nu cere verificare"
        domain in zlib -> "cărți: doar în browser (cere cont)"
        domain in liber3 -> "cărți: doar în browser (căutare Liber3 / IPFS)"
        domain in dynamicMirrors -> "cărți: oglindă detectată automat (open-slum)"
        else -> "doar link (browser)"
    }

    private fun isNonBookMetaHost(domain: String): Boolean {
        val d = domain.lowercase()
        if (d.startsWith("software.") || d.startsWith("blog.") || d.startsWith("forum.") || d.startsWith("status.") || d.startsWith("docs.") || d.startsWith("wiki.")) return true
        return "github.com" in d || "fmhy.net" in d || "open-slum." in d || "reddit.com" in d || d == "t.me" || "telegram." in d || "wikipedia.org" in d
    }

    private fun addTo(list: MutableList<String>, d: String) { if (list.none { it.equals(d, true) }) list.add(d.lowercase()) }

    /** Citește open-slum.org (cu fallback pe open-slum.pages.dev): serviciile, domeniile și stările lor. */
    suspend fun refresh(): List<MirrorInfo> {
        var found: List<MirrorInfo>? = null
        var lastErr: Exception? = null
        for (slumUrl in listOf(OPEN_SLUM, OPEN_SLUM_FALLBACK)) {
            try {
                val r = Http.getText(slumUrl)
                if (!r.ok) throw Exception(r.error ?: "HTTP ${r.status}")
                val parsed = parse(r.body)
                if (parsed.isEmpty()) throw Exception("Pagina open-slum nu a putut fi citită (structura s-a schimbat?).")
                found = parsed
                break
            } catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (e: Exception) { lastErr = e }
        }
        val list = found ?: throw (lastErr ?: Exception("open-slum indisponibil"))
        synchronized(lock) {
            for (m in list) status[m.domain] = m.status
            for (m in list) {
                val svc = m.service.lowercase()
                val d = m.domain
                if (svc.contains("library genesis") || svc.contains("libgen")) addTo(libGen, d)
                if (svc.contains("sci-hub") && !d.startsWith("software.", true)) addTo(sciHub, d)
                if (m.section.contains("download", true)) {
                    anna.removeAll { it.equals(d, true) }
                    if (svc.contains("anna")) addTo(annaFiles, d)
                    m.service = m.service + " (fișiere)"
                    continue
                }
                when {
                    svc.contains("anna") && !d.startsWith("software.") -> addTo(anna, d)
                    svc.contains("randombook") -> addTo(randombook, d)
                    svc.contains("z-library") || svc.contains("zlibrary") || svc.contains("z-lib") -> addTo(zlib, d)
                    d.contains("welib") -> addTo(welib, d)
                    d.contains("memoryoftheworld") -> addTo(motw, d)
                    d.contains("liber3") -> addTo(liber3, d)
                    d !in libGen && d !in sciHub && d !in annaFiles && !isNonBookMetaHost(d) -> addTo(dynamicMirrors, d)
                }
            }
        }
        _all.value = list
        _lastUpdate.value = System.currentTimeMillis()
        return list
    }

    fun parse(html: String): List<MirrorInfo> {
        val list = mutableListOf<MirrorInfo>()
        val cards = html.split("<div class=\"site-card\">")
        for (c in 1 until cards.size) {
            val card = cards[c]
            val service = Regex("class=\"site-card-title\"[^>]*>([^<]+)<").find(card)?.let { Html.text(it.groupValues[1]) } ?: "?"
            val parts = card.split("<div class=\"domain-subsection\"")
            for ((p, part) in parts.withIndex()) {
                val section = if (p > 0) Regex("class=\"domain-subsection-title\"[^>]*>([^<]+)<").find(part)?.let { Html.text(it.groupValues[1]).trim() } ?: "?" else ""
                val items = part.split("<li class=\"domain-item-dense\">")
                for (i in 1 until items.size) {
                    val item = items[i]
                    val tag = Regex("<a[^>]*domain-link[^>]*>").find(item) ?: continue
                    val href = Html.attr(tag.value, "href") ?: continue
                    val host = Http.hostOf(href)
                    if (host.isEmpty() || host == href) continue
                    val st = Regex("status-badge compact ([a-zA-Z]+)").find(item)?.groupValues?.get(1)?.uppercase() ?: "UNKNOWN"
                    list.add(MirrorInfo(service, host.lowercase(), st, section))
                }
            }
        }
        return list
    }

    /** Testează un domeniu cum îl folosește aplicația (LibGen: o căutare; Randombook, MotW: API-ul). */
    suspend fun probe(domain: String): String {
        var url = "https://$domain/"
        var expect: String? = null
        var slowMs = 8000L
        var fileServer = false
        when (domain) {
            in libGen -> { url += "index.php?req=test&res=25"; expect = "tablelibgen"; slowMs = 10000 }
            in randombook -> { url += "api/search/by-params?query=test&collection=libgen&from=0"; expect = "\"result\"" }
            in motw -> { url += "search/title/test"; expect = "\"_items\"" }
            in annaFiles -> fileServer = true
        }
        val t0 = System.currentTimeMillis()
        val r = Http.getText(url)
        val ms = System.currentTimeMillis() - t0
        val time = if (ms >= 10000) String.format(java.util.Locale.US, "%.1f s", ms / 1000.0) else "$ms ms"
        val (rank, text) = when {
            r.error != null -> 4 to "eroare: ${r.error}"
            fileServer && r.status == 403 && r.body.contains("Link expired", true) -> 0 to "OK, $time (server de fișiere)"
            r.status == 429 -> 1 to "limită de cereri (429)"
            Http.isChallenge(r) || r.body.contains("anomaly-modal") -> 1 to "verificare anti-bot (${r.status})"
            !r.ok -> 4 to "HTTP ${r.status}"
            expect != null && !r.body.contains(expect) -> 4 to "răspuns neașteptat"
            ms > slowMs -> 1 to "OK, dar lent: $time"
            else -> 0 to "OK, $time"
        }
        synchronized(lock) { probed[domain] = rank }
        return text
    }
}
