package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.selects.onTimeout
import kotlinx.coroutines.selects.select

class DownloadLinks(val mirror: String, val adsPage: String) {
    var getPhp: String? = null
    var ipfs: List<String> = emptyList()
    fun all(): List<String> = listOfNotNull(getPhp) + ipfs
}

/** Căutare și linkuri de descărcare de pe LibGen (port al searchBooks / getDownloadUrls). */
object LibGen {
    /** Câmpurile de căutare: eticheta și coloanele LibGen. */
    val COLUMNS = listOf("Titlu" to "t", "Autor" to "a", "ISBN" to "i", "Serie" to "s", "Editură" to "p", "Oriunde" to "t,a,s,y,p,i")
    /** Rândurile unei pagini de rezultate LibGen. */
    const val PAGE_SIZE = 25
    /** Toate colecțiile LibGen: căutarea generală (filtrul „Colecție” a fost scos). */
    const val ALL_TOPICS = "l,f,r,c,m"
    val TOPICS = listOf("Non-ficțiune" to "l", "Ficțiune" to "f", "Ficțiune rusă" to "r", "Benzi desenate" to "c", "Reviste" to "m", "Toate colecțiile" to "l,f,r,c,m")

    private const val COL_TITLE = 0; private const val COL_AUTHORS = 1; private const val COL_PUBLISHER = 2; private const val COL_YEAR = 3
    private const val COL_LANGUAGE = 4; private const val COL_SIZE = 6; private const val COL_EXT = 7; private const val COL_MIRRORS = 8

    fun buildQuery(query: String, columns: String, topics: String, results: Int): String {
        val sb = StringBuilder("index.php?req=").append(Http.enc(query.trim()))
        for (c in columns.split(',')) sb.append("&columns%5B%5D=").append(c)
        sb.append("&objects%5B%5D=f")
        for (t in topics.split(',')) sb.append("&topics%5B%5D=").append(t)
        sb.append("&res=").append(results)
        return sb.toString()
    }

    /**
     * Oglinzile se încearcă în ordine, dar una care nu răspunde nu blochează căutarea: dacă nu a răspuns în 6 s,
     * pornește și următoarea, în paralel; câștigă primul răspuns bun.
     */
    @OptIn(ExperimentalCoroutinesApi::class)
    suspend fun search(query: String, columns: String, topics: String, results: Int = 50): List<Book> = coroutineScope {
        require(query.isNotBlank()) { "Scrie ceva de căutat." }
        val path = buildQuery(query, columns, topics, results)
        val mirrors = Mirrors.orderedLibGen()
        val failures = mutableListOf<String>()
        val running = mutableMapOf<Deferred<HttpResult>, String>()
        var next = 0
        fun startNext() { val m = mirrors[next++]; running[async { Http.getText("https://$m/$path") }] = m }
        startNext()
        try {
            while (running.isNotEmpty()) {
                val done: Deferred<HttpResult>? = select {
                    running.keys.forEach { d -> d.onAwait { d } }
                    if (next < mirrors.size) onTimeout(6000) { null }
                }
                if (done == null) { startNext(); continue }
                val mirror = running.remove(done)!!
                val r = done.await()
                val fail = r.error ?: when {
                    Http.isChallenge(r) -> "verificare anti-bot"
                    !r.ok -> "HTTP ${r.status}"
                    !r.body.contains("tablelibgen") && !r.body.contains("index.php") -> "pagină neașteptată"
                    else -> null
                }
                if (fail != null) {
                    failures.add("$mirror: $fail")
                    if (next < mirrors.size) startNext()
                    continue
                }
                val books = parseSearchResults(r.body).toMutableList()
                // LibGen trimite 25 de rânduri pe pagină oricât ar cere „res”: pentru 50 sau 100 se cer și paginile următoare
                if (books.size >= PAGE_SIZE && results > PAGE_SIZE) {
                    val more = (2..(results + PAGE_SIZE - 1) / PAGE_SIZE).map { pg -> async { safe { Http.getText("https://$mirror/$path&page=$pg") } } }.awaitAll()
                    val ids = books.map { it.id }.toHashSet()
                    for (m in more) if (m != null && m.ok) parseSearchResults(m.body).forEach { if (ids.add(it.id)) books.add(it) }
                }
                books.forEach { it.mirror = mirror }
                Mirrors.workingLibGen = mirror
                return@coroutineScope books
            }
        } finally {
            running.keys.forEach { it.cancel() }
        }
        throw Exception("Nicio oglindă LibGen nu a răspuns (" + failures.take(3).joinToString("; ") + ")")
    }

    private val rowRx = Regex("<tr[^>]*>(.*?)</tr>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))
    private val cellRx = Regex("<td[^>]*>(.*?)</td>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))
    private val md5Rx = Regex("ads\\.php\\?md5=([a-fA-F0-9]{32})")
    private val titleRx = Regex("href=\"edition\\.php[^\"]*\"[^>]*>(.*?)</a>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))
    private val italicRx = Regex("<i\\b[^>]*>.*?</i>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE))

    fun parseSearchResults(html: String): List<Book> {
        val books = mutableListOf<Book>()
        val seen = HashSet<String>()
        val t = html.indexOf("id=\"tablelibgen\"")
        if (t < 0) return books
        val tb = html.indexOf("<tbody", t, ignoreCase = true)
        if (tb < 0) return books
        val end = html.indexOf("</table>", tb, ignoreCase = true)
        val body = if (end > 0) html.substring(tb, end) else html.substring(tb)
        for (row in rowRx.findAll(body)) {
            val cells = cellRx.findAll(row.groupValues[1]).map { it.groupValues[1] }.toList()
            if (cells.size <= COL_MIRRORS) continue
            val b = parseRow(cells) ?: continue
            if (seen.add(b.id)) books.add(b)
        }
        return books
    }

    private fun parseRow(cells: List<String>): Book? {
        val md5 = md5Rx.find(cells[COL_MIRRORS]) ?: return null
        val tm = titleRx.find(cells[COL_TITLE]) ?: return null
        val title = Html.text(italicRx.replace(tm.groupValues[1], ""))
        if (title.isEmpty()) return null
        val b = Book(id = md5.groupValues[1].lowercase(), title = title)
        b.publisher = Html.text(cells[COL_PUBLISHER])
        b.authors = AuthorParser.parse(Html.text(cells[COL_AUTHORS]), b.publisher).toMutableList()
        b.year = Regex("\\b\\d{4}\\b").find(Html.text(cells[COL_YEAR]))?.value?.toInt()
        b.language = Html.text(cells[COL_LANGUAGE])
        b.fileSize = Html.text(cells[COL_SIZE])
        b.fileType = Html.text(cells[COL_EXT]).lowercase()
        return b
    }

    /** Linkurile de pe toate oglinzile LibGen, cerute în paralel (cheile get.php expiră, deci se cer chiar înainte de descărcare). */
    suspend fun allDownloadLinks(book: Book): List<DownloadLinks> = coroutineScope {
        val order = Mirrors.orderedLibGen().toMutableList()
        book.mirror?.let { if (order.remove(it)) order.add(0, it) }
        order.map { mirror ->
            async {
                val md5 = Http.enc(book.id)
                val adsUrl = "https://$mirror/ads.php?md5=$md5"
                val links = DownloadLinks(mirror, adsUrl)
                val ads = async { Http.getText(adsUrl, 20_000) }
                val file = async { Http.getText("https://$mirror/file.php?md5=$md5", 20_000) }
                val a = ads.await(); val f = file.await()
                if (a.ok && !Http.isChallenge(a)) links.getPhp = parseGetPhp(a.body, adsUrl)
                if (f.ok && !Http.isChallenge(f)) links.ipfs = parseIpfs(f.body)
                links
            }
        }.awaitAll().filter { it.all().isNotEmpty() }
    }

    private val aTag = Regex("<a\\b[^>]*>", RegexOption.IGNORE_CASE)

    fun parseGetPhp(html: String, pageUrl: String): String? {
        for (m in aTag.findAll(html)) {
            val href = Html.attr(m.value, "href")
            if (href != null && href.contains("get.php")) return Html.resolve(pageUrl, href)
        }
        return null
    }

    /** Gateway-urile IPFS de pe file.php; IPFS.io primul. */
    fun parseIpfs(html: String): List<String> {
        val result = mutableListOf<String>()
        for (m in aTag.findAll(html)) {
            val title = Html.attr(m.value, "title") ?: ""
            val href = Html.attr(m.value, "href") ?: continue
            if (!href.contains("/ipfs/") || !title.lowercase().contains("ipfs")) continue
            if (href.contains("localhost") || href.contains("127.0.0.1") || href.contains("cloudflare-ipfs.com")) continue
            if (!href.startsWith("http")) continue
            if (title == "IPFS.io") result.add(0, href) else if (href !in result) result.add(href)
        }
        return result
    }

}
