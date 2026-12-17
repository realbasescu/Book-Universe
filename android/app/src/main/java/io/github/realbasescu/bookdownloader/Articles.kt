package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONObject

class SciHubResult {
    var pdfUrl: String? = null
    var mirror: String? = null
    var pageUrl: String? = null
    var browserFallback: String? = null
    val attempts = mutableListOf<String>()
}

/** Articole științifice: DOI-ul pe oglinzile Sci-Hub, metadate Crossref. */
object SciHub {
    /** Acceptă DOI simplu, „doi:…”, linkuri doi.org, linkuri de editură sau PMID. */
    fun normalizeId(input: String?): String {
        var s = (input ?: "").trim().trim('"', '\'', '<', '>')
        s = s.replace(Regex("^(https?://)?(dx\\.)?doi\\.org/", RegexOption.IGNORE_CASE), "")
        s = s.replace(Regex("^doi:\\s*", RegexOption.IGNORE_CASE), "")
        if (s.startsWith("10.") || Regex("^\\d+$").matches(s) || s.startsWith("http", true)) return s
        return Regex("10\\.\\d{4,9}/\\S+").find(s)?.value?.trimEnd('.', ',', ';') ?: s
    }

    fun isDoi(id: String?) = Regex("^10\\.\\d{4,9}/\\S+$").matches(id ?: "")

    suspend fun resolve(id: String): SciHubResult {
        val res = SciHubResult()
        for (mirror in Mirrors.orderedSciHub()) {
            val page = "https://$mirror/$id"
            val r = Http.getText(page, 25_000)
            if (r.error != null) { res.attempts.add("$mirror: ${r.error}"); continue }
            if (Http.isChallenge(r)) { res.attempts.add("$mirror: cere verificare anti-robot"); if (res.browserFallback == null) res.browserFallback = page; continue }
            if (!r.ok) { res.attempts.add("$mirror: HTTP ${r.status}"); continue }
            val pdf = findPdf(r.body, r.finalUrl ?: page)
            if (pdf != null) {
                res.pdfUrl = pdf; res.mirror = mirror; res.pageUrl = page
                Mirrors.workingSciHub = mirror
                return res
            }
            res.attempts.add("$mirror: articolul nu este disponibil aici")
            if (res.browserFallback == null) res.browserFallback = page
        }
        return res
    }

    private val pdfPatterns = listOf(
        "<object[^>]*\\bdata\\s*=\\s*[\"']([^\"']+)[\"']",
        "<embed[^>]*\\bsrc\\s*=\\s*[\"']([^\"']+)[\"']",
        "<iframe[^>]*\\bsrc\\s*=\\s*[\"']([^\"']+\\.pdf[^\"']*)[\"']",
        "citation_pdf_url\"\\s*content\\s*=\\s*\"([^\"]+)\"",
        "[\"'](/(?:storage|downloads|tree)/[^\"'#]+\\.pdf)",
        "[\"']((?:https?:)?//[^\"'#\\s]+\\.pdf)",
    ).map { Regex(it, RegexOption.IGNORE_CASE) }

    private fun findPdf(html: String, pageUrl: String): String? {
        for (p in pdfPatterns) {
            val m = p.find(html) ?: continue
            val href = Html.decode(m.groupValues[1]).substringBefore('#')
            if (href.isEmpty()) continue
            Html.resolve(pageUrl, href)?.let { return it }
        }
        return null
    }

    class Meta(val title: String, val authors: List<String>, val journal: String, val year: Int?)

    /** Metadate de la Crossref, pentru numele fișierului. */
    suspend fun meta(doi: String): Meta? {
        if (!isDoi(doi)) return null
        val r = Crossref.get("https://api.crossref.org/works/" + Http.enc(doi), 30_000)
        if (!r.ok) return null
        val msg = J.obj(r.body).obj("message") ?: return null
        val who = if (msg.optJSONArray("author") != null) "author" else if (msg.optJSONArray("editor") != null) "editor" else null
        val authors = if (who == null) emptyList() else msg.objs(who).mapNotNull { a ->
            val full = (a.str("given") + " " + a.str("family")).trim().ifEmpty { a.str("name") }
            full.ifEmpty { null }
        }
        var year: Int? = null
        for (key in listOf("published-print", "published-online", "issued", "created")) {
            val parts = msg.optJSONObject(key)?.optJSONArray("date-parts")?.optJSONArray(0) ?: continue
            if (parts.length() > 0 && !parts.isNull(0)) { year = parts.optInt(0); break }
        }
        return Meta(Html.text(msg.strs("title").firstOrNull() ?: msg.str("title")), authors, Html.text(msg.strs("container-title").firstOrNull() ?: ""), year)
    }

    fun fileName(id: String, meta: Meta?): String {
        if (meta != null && meta.title.isNotEmpty()) {
            val sb = StringBuilder()
            if (meta.authors.isNotEmpty()) {
                sb.append(TextMatch.surname(meta.authors[0]))
                if (meta.authors.size > 1) sb.append(" et al.")
                sb.append(" ")
            }
            meta.year?.let { sb.append(it).append(" ") }
            sb.append("- ").append(meta.title)
            return FileNames.sanitize(sb.toString()) + ".pdf"
        }
        return FileNames.sanitize(id.replace('/', '_')) + ".pdf"
    }
}

/** Crossref fără cont primește o cerere odată și cel mult una pe secundă: cererile stau la rând. */
object Crossref {
    private val gate = Mutex()
    private var next = 0L

    suspend fun get(url: String, maxWaitMs: Long): HttpResult {
        val start = System.currentTimeMillis()
        var r = HttpResult(status = 429, error = "prea multe cereri")
        for (attempt in 0 until 3) {
            if (System.currentTimeMillis() - start > maxWaitMs) return r
            r = gate.withLock {
                val wait = next - System.currentTimeMillis()
                if (wait > 0) delay(wait)
                val x = Http.getText(url, 20_000, appUa = true)
                next = System.currentTimeMillis() + if (x.status == 429) 2500 else 1050
                x
            }
            if (r.status != 429 && !(r.status >= 500 && attempt == 0)) return r
        }
        return r
    }
}

/** Căutarea de articole: Crossref, OpenAlex, CORE, DOAJ. */
object ArticleSearch {
    val ALL_SOURCES = listOf("Crossref", "OpenAlex", "CORE", "DOAJ")
    val DEFAULT_SOURCES = setOf("Crossref", "OpenAlex", "DOAJ")
    /** 0 temă/oriunde, 1 titlu, 2 autor. */
    val MODES = listOf("Temă" to 0, "Titlu" to 1, "Autor" to 2)

    private fun clean(s: String?) = Html.text(s ?: "").replace(Regex("\\s+"), " ").trim()

    private suspend fun json(url: String, name: String, appUa: Boolean, timeout: Long = 20_000): JSONObject {
        val r = Http.getText(url, timeout, appUa = appUa, accept = "application/json, */*;q=0.8")
        if (r.status == 429) throw Exception("$name: limita de cereri e atinsă; încearcă peste un minut")
        if (!r.ok) throw Exception("$name: " + (r.error ?: "HTTP ${r.status}"))
        return J.obj(r.body) ?: throw Exception("$name: răspuns neașteptat")
    }

    suspend fun crossref(q: String, mode: Int, rows: Int): List<Article> {
        val param = if (mode == 2) "query.author" else "query.bibliographic"
        val url = "https://api.crossref.org/works?$param=${Http.enc(q)}&rows=$rows" +
            "&filter=type:journal-article,type:proceedings-article,type:book-chapter,type:posted-content" +
            "&select=DOI,title,author,published,container-title,is-referenced-by-count,URL,abstract,publisher"
        val r = Crossref.get(url, 15_000)
        if (r.status == 429) throw Exception("Crossref: prea multe cereri; încearcă din nou peste un minut")
        if (!r.ok) throw Exception("Crossref: " + (r.error ?: "HTTP ${r.status}"))
        val list = mutableListOf<Article>()
        var rank = 0
        for (it in J.obj(r.body).obj("message").objs("items")) {
            val a = Article(
                doi = it.str("DOI"), title = clean(it.strs("title").firstOrNull()), venue = clean(it.strs("container-title").firstOrNull()),
                source = "Crossref", rank = rank++, pageUrl = "https://doi.org/" + it.str("DOI"), abstract = abstractText(it.str("abstract")),
                publisher = clean(it.str("publisher")),
            )
            it.str("is-referenced-by-count").toIntOrNull()?.let { c -> a.citations = c }
            it.objs("author").take(8).forEach { au -> a.authors.add((au.str("given") + " " + au.str("family")).trim()) }
            it.optJSONObject("published")?.optJSONArray("date-parts")?.optJSONArray(0)?.let { p -> if (p.length() > 0) a.year = TextMatch.year(p.opt(0)?.toString()) }
            if (a.title.isNotEmpty()) list.add(a)
        }
        return if (mode == 1) list.filter { titleHas(it.title, q) } else list
    }

    suspend fun openAlex(q: String, mode: Int, rows: Int): List<Article> {
        val filters = buildList {
            if (mode == 1) add("title.search:" + q.replace(",", " "))
            if (mode == 2) add("raw_author_name.search:" + q.replace(",", " "))
        }
        val key = Settings.openAlexKey
        val url = "https://api.openalex.org/works?per-page=$rows" + (if (mode == 0) "&search=" + Http.enc(q) else "") +
            (if (filters.isNotEmpty()) "&filter=" + Http.enc(filters.joinToString(",")) else "") +
            (if (key.isNotEmpty()) "&api_key=" + Http.enc(key) else "")
        val root = json(url, "OpenAlex", true)
        val list = mutableListOf<Article>()
        var rank = 0
        for (it in root.objs("results")) {
            val a = Article(
                doi = it.str("doi").replace(Regex("^https?://doi\\.org/"), ""), title = clean(it.str("display_name")), source = "OpenAlex", rank = rank++,
                language = it.str("language"), year = TextMatch.year(it.str("publication_year")), docType = it.str("type"),
            )
            it.str("cited_by_count").toIntOrNull()?.let { c -> a.citations = c }
            a.venue = it.obj("primary_location").obj("source").str("display_name")
            a.abstract = invertedAbstract(it.optJSONObject("abstract_inverted_index"))
            it.objs("authorships").take(8).forEach { au -> a.authors.add(au.obj("author").str("display_name")) }
            it.obj("best_oa_location").str("pdf_url").takeIf { p -> p.isNotEmpty() }?.let { p -> a.oaUrl = p }
            a.pageUrl = if (a.doi.isNotEmpty()) "https://doi.org/" + a.doi else it.obj("open_access").str("oa_url").ifEmpty { null }
            if (a.title.isNotEmpty()) list.add(a)
        }
        return list
    }

    suspend fun core(q: String, mode: Int, rows: Int): List<Article> {
        val query = when (mode) { 1 -> "title:\"$q\""; 2 -> "authors:\"$q\""; else -> q }
        val root = json("https://api.core.ac.uk/v3/search/works/?q=${Http.enc(query)}&limit=$rows", "CORE", false, 35_000)
        val list = mutableListOf<Article>()
        var rank = 0
        for (it in root.objs("results")) {
            val a = Article(
                doi = it.str("doi"), title = clean(it.str("title")), venue = it.str("publisher"), source = "CORE", rank = rank++,
                language = it.obj("language").str("code"), year = TextMatch.year(it.str("yearPublished")), abstract = abstractText(it.str("abstract")),
                docType = it.str("documentType"),
            )
            it.objs("authors").take(8).forEach { au -> a.authors.add(au.str("name")) }
            it.str("downloadUrl").takeIf { d -> d.isNotEmpty() }?.let { d -> a.oaUrl = d }
            for (l in it.objs("links")) if (l.str("type") == "display" && a.pageUrl == null) a.pageUrl = l.str("url")
            if (a.pageUrl == null && a.doi.isNotEmpty()) a.pageUrl = "https://doi.org/" + a.doi
            if (a.title.isNotEmpty()) list.add(a)
        }
        return list
    }

    suspend fun doaj(q: String, mode: Int, rows: Int): List<Article> {
        val query = when (mode) { 1 -> "bibjson.title:\"$q\""; 2 -> "bibjson.author.name:\"$q\""; else -> q }
        val root = json("https://doaj.org/api/search/articles/${Http.enc(query)}?pageSize=$rows", "DOAJ", false)
        val list = mutableListOf<Article>()
        var rank = 0
        for (it in root.objs("results")) {
            val bj = it.obj("bibjson")
            val a = Article(
                title = clean(bj.str("title")), venue = bj.obj("journal").str("title"), source = "DOAJ", rank = rank++, year = TextMatch.year(bj.str("year")),
                language = bj.obj("journal").strs("language").joinToString(", "), abstract = abstractText(bj.str("abstract")),
                publisher = clean(bj.obj("journal").obj("publisher").str("name")),
            )
            for (id in bj.objs("identifier")) if (id.str("type").lowercase() == "doi") a.doi = id.str("id")
            bj.objs("author").take(8).forEach { au -> a.authors.add(au.str("name")) }
            for (l in bj.objs("link")) if (l.str("type") == "fulltext") {
                a.pageUrl = l.str("url")
                if (l.str("content_type").lowercase().contains("pdf")) a.oaUrl = a.pageUrl
            }
            if (a.title.isNotEmpty()) list.add(a)
        }
        return list
    }

    fun abstractText(raw: String?): String {
        if (raw.isNullOrEmpty()) return ""
        var t = raw.replace(Regex("<jats:title>\\s*(abstract|rezumat|résumé|resumen|zusammenfassung)\\s*</jats:title>", RegexOption.IGNORE_CASE), " ")
        t = t.replace(Regex("</(jats:)?p>"), "\n")
        t = Html.decode(t.replace(Regex("<[^>]+>"), " "))
        t = t.replace(Regex("[ \\t\\r]+"), " ").replace(Regex("\\s*\\n\\s*"), "\n").trim()
        return if (t.length > 4000) t.substring(0, 4000) + "…" else t
    }

    private fun invertedAbstract(idx: JSONObject?): String {
        if (idx == null || idx.length() == 0) return ""
        val words = java.util.TreeMap<Int, String>()
        for (k in idx.keys()) {
            val pos = idx.optJSONArray(k) ?: continue
            for (i in 0 until pos.length()) words[pos.optInt(i)] = k
        }
        return abstractText(words.values.joinToString(" "))
    }

    private fun titleHas(title: String, q: String): Boolean {
        val toks = TextMatch.tokens(q)
        val f = TextMatch.fold(title)
        return toks.isEmpty() || toks.count { TextMatch.hasTerm(f, it) } >= maxOf(1, Math.ceil(toks.size * 0.75).toInt())
    }

    class Outcome(val articles: List<Article>, val errors: List<String>)

    class Outcome2(val articles: List<Article>, val errors: List<String>, val hidden: Int, val variants: List<TopicQuery>)

    /**
     * langs = limbile alese (ca în versiunea Windows): la temă (mode 0) căutarea se traduce în fiecare limbă și rămân doar
     * articolele pe temă; la titlu și autor rămâne doar filtrul de limbă. Fără limbi alese: fără traducere și fără filtru.
     */
    suspend fun search(q: String, mode: Int, sources: Set<String>, onlyPdf: Boolean, langs: List<String> = emptyList(),
                       onPartial: (List<Article>) -> Unit): Outcome2 = coroutineScope {
        val variants = if (mode == 0 && langs.isNotEmpty()) safe { Translator.expand(q, langs) } ?: listOf(TopicQuery("", q, true))
        else listOf(TopicQuery("", q, true))
        val slots = arrayOfNulls<List<Article>>(variants.size * 4)
        val errors = java.util.Collections.synchronizedList(mutableListOf<String>())
        val names = listOf("Crossref", "OpenAlex", "CORE", "DOAJ")
        fun merged(): List<Article> {
            val seen = HashMap<String, Article>()
            val res = mutableListOf<Article>()
            val ls = slots.filterNotNull()
            val longest = ls.maxOfOrNull { it.size } ?: 0
            for (i in 0 until longest) for (l in ls) {
                if (i >= l.size) continue
                val a = l[i]
                val prev = seen[a.key]
                if (prev != null) {
                    if (prev.oaUrl == null && a.oaUrl != null) prev.oaUrl = a.oaUrl
                    if (prev.abstract.isEmpty()) prev.abstract = a.abstract
                    if (prev.citations < 0) prev.citations = a.citations
                    continue
                }
                seen[a.key] = a
                res.add(a)
            }
            val pdf = if (onlyPdf) res.filter { it.oaUrl != null } else res
            // la titlu: toate cuvintele în titlu; la autor: un autor cu numele căutat („Oana Șerban”, nu orice Șerban)
            return Relevance.rankArticles(if (langs.isEmpty()) pdf else TopicFilter.applyArticles(pdf, variants, langs, mode == 0), q, mode)
        }
        val lock = Any()
        val rows = if (variants.size > 1) 25 else 40
        variants.flatMapIndexed { vi, v ->
            names.mapIndexedNotNull { si, name ->
                if (name !in sources) return@mapIndexedNotNull null
                async {
                    try {
                        val list = when (name) {
                            "Crossref" -> try { crossref(v.text, mode, rows) } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                                // Crossref nu răspunde: aceleași DOI-uri din OpenAlex
                                if ("OpenAlex" in sources) throw e
                                openAlex(v.text, mode, rows).onEach { a -> a.note = "prin OpenAlex (rezerva pentru Crossref)" }
                            }
                            "OpenAlex" -> openAlex(v.text, mode, rows)
                            "CORE" -> core(v.text, mode, rows - 10)
                            else -> doaj(v.text, mode, rows - 10)
                        }
                        val now = synchronized(lock) { slots[vi * 4 + si] = list; merged() }
                        onPartial(now)
                    } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                        val m = e.message ?: name
                        if (errors.none { it.startsWith(name) }) errors.add(m)
                    }
                }
            }
        }.awaitAll()
        val all = synchronized(lock) { merged() }
        val total = slots.filterNotNull().flatten().map { it.key }.distinct().size
        Outcome2(all, errors.toList(), if (langs.isEmpty() && !onlyPdf) 0 else maxOf(0, total - all.size), variants)
    }
}

/**
 * PDF-ul de pe pagina unui articol (pagina la care duce DOI-ul, un depozit instituțional, o revistă OJS):
 * metadatele citation_pdf_url, linkurile de depozit (DSpace, EPrints, OJS) și API-ul DSpace 7.
 */
object LandingPdf {
    private val strong = listOf(
        "<meta[^>]+name\\s*=\\s*[\"'](?:citation_pdf_url|bepress_citation_pdf_url|eprints\\.document_url)[\"'][^>]*content\\s*=\\s*[\"']([^\"']+)[\"']",
        "<meta[^>]+content\\s*=\\s*[\"']([^\"']+)[\"'][^>]*name\\s*=\\s*[\"'](?:citation_pdf_url|bepress_citation_pdf_url)[\"']",
        "<link[^>]+type\\s*=\\s*[\"']application/pdf[\"'][^>]*href\\s*=\\s*[\"']([^\"']+)[\"']",
        "<link[^>]+href\\s*=\\s*[\"']([^\"']+)[\"'][^>]*type\\s*=\\s*[\"']application/pdf[\"']",
        "href\\s*=\\s*[\"']([^\"']*/bitstream/(?:handle/)?[^\"']+?\\.pdf(?:\\?[^\"']*)?)[\"']",
        "href\\s*=\\s*[\"']([^\"']*/bitstreams/[0-9a-f-]{36}/download)[\"']",
        "href\\s*=\\s*[\"']([^\"']*/article/download/[^\"']+)[\"']",
    ).map { Regex(it, RegexOption.IGNORE_CASE) }
    private val anyPdf = Regex("href\\s*=\\s*[\"']([^\"'#\\s]+\\.pdf(?:\\?[^\"'#\\s]*)?)[\"']", RegexOption.IGNORE_CASE)
    private val notArticle = Regex("guide|instruct|template|policy|politic|regulament|licen[cs]e|ethic|etic|author|autori|cover|poster|program|norme|formular", RegexOption.IGNORE_CASE)

    suspend fun find(url: String?, timeoutMs: Long = 25_000): List<String> {
        if (url.isNullOrEmpty()) return emptyList()
        val r = Http.getText(url, timeoutMs)
        val page = r.finalUrl ?: url
        if (r.ok && r.body.startsWith("%PDF")) return listOf(page)
        val found = mutableListOf<String>()
        if (r.ok) found.addAll(fromHtml(r.body, page))
        if (found.isEmpty() && r.body.contains("<ds-app")) found.addAll(dspace7(page))
        return found.distinct()
    }

    private fun fileName(url: String) = runCatching { java.net.URLDecoder.decode(url.substringBefore('?').substringAfterLast('/'), "UTF-8") }.getOrDefault(url)

    fun fromHtml(html: String, pageUrl: String): List<String> {
        val list = mutableListOf<String>()
        for (rx in strong) for (m in rx.findAll(html)) {
            val abs = Html.resolve(pageUrl, Html.decode(m.groupValues[1]).trim()) ?: continue
            if (abs !in list && !notArticle.containsMatchIn(fileName(abs))) list.add(abs)
        }
        if (list.isNotEmpty()) return list
        val any = anyPdf.findAll(html).mapNotNull { Html.resolve(pageUrl, Html.decode(it.groupValues[1])) }
            .filter { !notArticle.containsMatchIn(fileName(it)) }.distinct().toList()
        if (any.size == 1) list.add(any[0])
        return list
    }

    private suspend fun dspace7(page: String): List<String> {
        val u = runCatching { java.net.URI(page) }.getOrNull() ?: return emptyList()
        val api = u.scheme + "://" + u.authority + "/server/api"
        val h = Regex("/handle/(\\d+(?:\\.\\d+)*/\\d+)").find(u.path ?: "")
        val it = Regex("/(?:items|entities/[a-z]+)/([0-9a-f-]{36})", RegexOption.IGNORE_CASE).find(u.path ?: "")
        val itemUrl = when { it != null -> api + "/core/items/" + it.groupValues[1]; h != null -> api + "/pid/find?id=" + h.groupValues[1]; else -> return emptyList() }
        return safe {
            val item = J.obj(Http.getText(itemUrl, 20_000).body)
            val bundles = item.obj("_links").obj("bundles").str("href")
            if (bundles.isEmpty()) return@safe emptyList()
            val b = J.obj(Http.getText("$bundles?embed=bitstreams", 20_000).body)
            val list = mutableListOf<String>()
            for (bundle in b.obj("_embedded").objs("bundles")) {
                if (bundle.str("name") != "ORIGINAL") continue
                for (bs in bundle.obj("_embedded").obj("bitstreams").obj("_embedded").objs("bitstreams")) {
                    val content = bs.obj("_links").obj("content").str("href")
                    if (content.isNotEmpty() && bs.str("name").endsWith(".pdf", true)) list.add(content)
                }
            }
            list
        } ?: emptyList()
    }

    /** Toate linkurile posibile pentru PDF-ul unui articol: liber, pe pagina lui, Sci-Hub, apoi bibliotecile de cărți. */
    suspend fun articleCandidates(a: Article, log: (String) -> Unit, status: (String) -> Unit, fallback: (String) -> Unit): List<String> = coroutineScope {
        val urls = mutableListOf<String>()
        a.oaUrl?.let { urls.add(it) }
        val landing = a.pageUrl ?: if (a.doi.isNotEmpty()) "https://doi.org/" + a.doi else null
        if (landing != null) {
            status("Caut PDF-ul pe pagina articolului…")
            safe { find(landing) }?.forEach { if (it !in urls) urls.add(it) }
        }
        if (a.doi.isNotEmpty()) {
            status("Caut PDF-ul după DOI…")
            val res = safe { SciHub.resolve(a.doi) }
            res?.pdfUrl?.let { urls.add(it) }
            (res?.browserFallback ?: res?.pageUrl)?.let(fallback)
            if (res?.pdfUrl == null) {
                log("Sci-Hub: " + (res?.attempts?.take(3)?.joinToString(" | ") ?: "eroare"))
                status("Caut lucrarea în LibGen, Randombook, Anna's Archive…")
                val books = safe { Sources.findByTitle(a.title, a.authors) } ?: emptyList()
                for (b in books.take(3)) {
                    safe { Sources.resolveAll(b) }?.urls?.forEach { if (it !in urls) urls.add(it) }
                }
            }
        }
        urls
    }

}
