package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.ConcurrentHashMap

/** Cataloagele căutării tematice (ca în versiunea Windows): Crossref (cu rezerva OpenAlex), Google Books, Open Library, archive.org, LibGen, Gutenberg. */
object Discovery {
    val TOPIC_SOURCES = listOf("Crossref", "Google Books", "Open Library", "archive.org", "LibGen", "Gutenberg")
    val DEFAULT_TOPIC_SOURCES = setOf("Crossref", "Google Books", "Open Library", "archive.org", "LibGen")

    @Volatile var crossrefFellBack = false

    private fun clean(s: String?) = Html.text(s ?: "").replace(Regex("\\s+"), " ").trim()

    fun norm(s: String?): String {
        var t = TextMatch.fold(s ?: "")
        t = Regex("\\(.*?\\)|\\[.*?]").replace(t, " ")
        t = Regex("[^a-z0-9 ]").replace(t, " ")
        return Regex("\\s+").replace(t, " ").trim()
    }

    /** Cărți academice (Crossref); când Crossref nu răspunde, aceleași cărți din OpenAlex. */
    suspend fun crossrefBooks(q: String, rows: Int): List<Book> {
        val first = try { return crossrefOnly(q, rows) } catch (e: CancellationException) { throw e } catch (e: Exception) { e }
        try {
            val alt = openAlexBooks(q, rows)
            crossrefFellBack = true
            return alt
        } catch (e: CancellationException) { throw e } catch (e2: Exception) {
            throw Exception(first.message + "; rezerva OpenAlex: " + (e2.message ?: "").removePrefix("OpenAlex: "))
        }
    }

    private suspend fun crossrefOnly(q: String, rows: Int): List<Book> {
        val r = Crossref.get("https://api.crossref.org/works?query.bibliographic=" + Http.enc(q) + "&rows=$rows" +
            "&filter=type:book,type:monograph,type:edited-book,type:reference-book", 10_000)
        if (r.status == 429) throw Exception("Crossref: prea multe cereri; încearcă din nou peste un minut")
        if (!r.ok) throw Exception("Crossref: " + (r.error ?: "HTTP ${r.status}"))
        val root = J.obj(r.body) ?: throw Exception("Crossref: răspuns neașteptat")
        val books = mutableListOf<Book>()
        var rank = 0
        for (it in root.obj("message").objs("items")) {
            val title = clean(it.strs("title").firstOrNull())
            if (title.isEmpty()) continue
            val sub = clean(it.strs("subtitle").firstOrNull())
            val doi = it.str("DOI")
            val b = Book(
                id = "doi:$doi", title = if (sub.isNotEmpty() && !title.contains(sub)) "$title: $sub" else title,
                publisher = it.str("publisher"), language = it.str("language"), source = "Crossref",
                access = BookAccess.CATALOG, infoUrl = "https://doi.org/$doi", rank = rank++, isbn = it.strs("ISBN").firstOrNull() ?: "",
            )
            for (a in (it.objs("author") + it.objs("editor")).take(4)) b.authors.add((a.str("given") + " " + a.str("family")).trim())
            val parts = it.obj("published")?.optJSONArray("date-parts")?.optJSONArray(0)
            if (parts != null && parts.length() > 0) b.year = TextMatch.year(parts.opt(0)?.toString())
            books.add(b)
        }
        return books
    }

    suspend fun openAlexBooks(q: String, rows: Int): List<Book> {
        val key = Settings.openAlexKey
        val url = "https://api.openalex.org/works?per-page=" + minOf(50, rows) + "&search=" + Http.enc(q) + "&filter=" + Http.enc("type:book") +
            "&select=id,doi,display_name,publication_year,language,authorships,primary_location,ids" + (if (key.isNotEmpty()) "&api_key=" + Http.enc(key) else "")
        val r = Http.getText(url, 15_000, appUa = true)
        if (!r.ok) throw Exception("OpenAlex: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (it in J.obj(r.body).objs("results")) {
            val title = clean(it.str("display_name"))
            if (title.isEmpty()) continue
            val doi = it.str("doi").replace(Regex("^https?://doi\\.org/"), "")
            val src = it.obj("primary_location").obj("source")
            val b = Book(
                id = if (doi.isNotEmpty()) "doi:$doi" else "oa:" + it.str("id"), title = title, source = "Crossref", note = "prin OpenAlex (rezerva pentru Crossref)",
                publisher = src.str("host_organization_name"), language = it.str("language"), access = BookAccess.CATALOG,
                infoUrl = if (doi.isNotEmpty()) "https://doi.org/$doi" else it.str("id"), rank = rank++, year = TextMatch.year(it.str("publication_year")),
            )
            for (au in it.objs("authorships").take(4)) b.authors.add(au.obj("author").str("display_name"))
            books.add(b)
        }
        return books
    }

    /** Cărți de pe archive.org pe o temă (subiect, titlu, descriere). */
    suspend fun archiveTopic(q: String, rows: Int): List<Book> {
        val t = Regex("[^\\p{L}\\p{N}\\s'\\-]").replace(q, " ").trim()
        if (t.isEmpty()) return emptyList()
        val terms = "($t)"
        val lucene = "(subject:$terms OR title:$terms OR description:$terms) AND mediatype:texts"
        val url = "https://archive.org/advancedsearch.php?q=" + Http.enc(lucene) +
            "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=year&fl%5B%5D=language&fl%5B%5D=format&fl%5B%5D=publisher&fl%5B%5D=access-restricted-item" +
            "&rows=$rows&output=json"
        val r = Http.getText(url, 15_000)
        if (!r.ok) throw Exception("archive.org: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (d in J.obj(r.body).obj("response").objs("docs")) {
            val formats = d.strs("format")
            val type = when { formats.any { it == "Text PDF" || it == "PDF" } -> "pdf"; "EPUB" in formats -> "epub"; "DjVu" in formats -> "djvu"; else -> "" }
            val restricted = d.str("access-restricted-item") == "true"
            val b = Book(
                id = "ia:" + d.str("identifier"), title = clean(d.strs("title").joinToString(" ")), source = Sources.ARCHIVE, mirror = "archive.org",
                language = d.strs("language").joinToString(", "), publisher = d.strs("publisher").firstOrNull() ?: "", fileType = if (restricted) "" else type, rank = rank++,
                access = if (restricted) BookAccess.BORROW else if (type.isNotEmpty()) BookAccess.FILE else BookAccess.CATALOG,
                infoUrl = "https://archive.org/details/" + d.str("identifier"), year = TextMatch.year(d.str("year")),
            )
            for (a in d.strs("creator").take(3)) b.authors.add(Regex(",?\\s*\\d{4}\\s*-\\s*(\\d{4})?\\.?\\s*$").replace(a, "").trim())
            if (b.title.isNotEmpty()) books.add(b)
        }
        return books
    }

    /** Google Books: relevanță foarte bună; cărțile din domeniul public au fișier. */
    suspend fun googleBooks(q: String, lang: String?, rows: Int): List<Book> {
        val url = "https://www.googleapis.com/books/v1/volumes?q=" + Http.enc(q) + "&maxResults=" + minOf(40, rows) + "&printType=books" +
            (if (lang.isNullOrEmpty()) "" else "&langRestrict=$lang")
        val r = Http.getText(url, 12_000, accept = "application/json")
        if (!r.ok) throw Exception("Google Books: " + (r.error ?: if (r.status == 429) "prea multe cereri (limita zilnică)" else "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (it in J.obj(r.body).objs("items")) {
            val v = it.obj("volumeInfo")
            val acc = it.obj("accessInfo")
            val title = clean(v.str("title"))
            if (title.isEmpty()) continue
            val sub = clean(v.str("subtitle"))
            val b = Book(
                id = "gb:" + it.str("id"), title = if (sub.isNotEmpty()) "$title: $sub" else title, publisher = v.str("publisher"),
                language = v.str("language"), source = "Google Books", rank = rank++, access = BookAccess.CATALOG,
                infoUrl = v.str("infoLink").ifEmpty { "https://books.google.com/books?id=" + it.str("id") }, year = TextMatch.year(v.str("publishedDate")),
            )
            b.authors.addAll(v.strs("authors").take(4))
            for (id in v.objs("industryIdentifiers"))
                if (id.str("type") == "ISBN_13" || (b.isbn.isEmpty() && id.str("type") == "ISBN_10")) b.isbn = id.str("identifier")
            if (acc.str("viewability") == "ALL_PAGES" || acc.str("publicDomain") == "true") {
                b.access = BookAccess.FREE
                val pdf = acc.obj("pdf").str("downloadLink"); val epub = acc.obj("epub").str("downloadLink")
                if (pdf.isNotEmpty()) { b.directUrls.add(pdf); b.fileType = "pdf"; b.access = BookAccess.FILE }
                else if (epub.isNotEmpty()) { b.directUrls.add(epub); b.fileType = "epub"; b.access = BookAccess.FILE }
            }
            books.add(b)
        }
        return books
    }

    /** Open Library cu filtrul de limbă (cod ISO 639-2, ex. „rum”). */
    suspend fun openLibrary(q: String, lang3: String?, rows: Int): List<Book> {
        val url = "https://openlibrary.org/search.json?q=" + Http.enc(q) + "&limit=$rows" + (if (lang3.isNullOrEmpty()) "" else "&language=$lang3") +
            "&fields=key,title,subtitle,author_name,first_publish_year,language,ebook_access,ia,isbn,publisher"
        val r = Http.getText(url, 15_000, appUa = true)
        if (!r.ok) throw Exception("Open Library: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (d in J.obj(r.body).objs("docs")) {
            val title = clean(d.str("title"))
            if (title.isEmpty()) continue
            val access = d.str("ebook_access")
            val ia = d.strs("ia").firstOrNull()
            val b = Book(
                title = title, source = "Open Library", rank = rank++, infoUrl = "https://openlibrary.org" + d.str("key"),
                language = d.strs("language").take(3).joinToString(", "), publisher = d.strs("publisher").firstOrNull() ?: "",
                year = TextMatch.year(d.str("first_publish_year")), isbn = d.strs("isbn").firstOrNull() ?: "",
            ).also { it.workId = d.str("key"); it.isbns = d.strs("isbn").take(8) }
            b.authors.addAll(d.strs("author_name").take(3))
            if (access == "public" && !ia.isNullOrEmpty()) {
                b.id = "ia:$ia"; b.source = Sources.ARCHIVE; b.mirror = "archive.org"; b.fileType = "pdf"; b.access = BookAccess.FILE; b.note = "prin Open Library"
            } else {
                b.id = "ol:" + d.str("key")
                b.access = if (access == "borrowable" || access == "printdisabled") BookAccess.BORROW else BookAccess.CATALOG
            }
            books.add(b)
        }
        return books
    }

    private fun accessRank(b: Book) = when (b.access) { BookAccess.FILE -> 0; BookAccess.FREE -> 1; BookAccess.BORROW -> 2; else -> 3 }

    fun workKey(b: Book): String {
        val t = norm(Regex("\\s*[:;].*$").replace(b.title, ""))
        val a = b.authors.firstOrNull()?.let { au -> norm(au).split(' ').filter { it.length > 2 }.maxByOrNull { it.length } } ?: ""
        return t + "|" + a + if (b.access == BookAccess.FILE) "|" + b.id else ""
    }

    /** Amestecă listele prin alternare; aceeași carte din mai multe cataloage apare o dată (cu accesul cel mai bun). */
    fun interleave(lists: List<List<Book>>, max: Int): List<Book> {
        val result = mutableListOf<Book>()
        val keys = HashMap<String, Book>()
        val longest = lists.maxOfOrNull { it.size } ?: 0
        var i = 0
        while (i < longest && result.size < max) {
            for (l in lists) {
                if (i >= l.size) continue
                val b = l[i]
                val key = workKey(b)
                val prev = keys[key]
                if (prev != null) {
                    if (accessRank(b) < accessRank(prev) && b.access != BookAccess.FILE) {
                        val at = result.indexOf(prev); if (at >= 0) result[at] = b; keys[key] = b
                    }
                    if (b.isbn.isNotEmpty() && prev.isbn.isEmpty()) prev.isbn = b.isbn
                    if (b.access != BookAccess.FILE) continue
                } else keys[key] = b
                if (b !in result && result.none { it.id == b.id && it.source == b.source }) result.add(b)
            }
            i++
        }
        return result
    }

    fun shortTitle(title: String?): String {
        val t = Regex("\\s*[:;(\\[].*$").replace(title ?: "", "").trim()
        return if (t.length < 3) (title ?: "").trim() else t
    }

    /** Fișierele LibGen ale unei fișe de catalog: după ISBN, apoi după titlu, filtrate după autor. */
    suspend fun findFiles(b: Book): List<Book> {
        val surname = TextMatch.fold(TextMatch.surname(b.authors.firstOrNull()))
        val titleTok = TextMatch.tokens(shortTitle(b.title))
        val isbn = b.isbn.replace(Regex("[^\\dXx]"), "")
        var found: List<Book> = emptyList()
        if (isbn.length == 10 || isbn.length == 13) found = safe { LibGen.search(isbn, "i", "l,f", 25) } ?: emptyList()
        if (found.isEmpty() && titleTok.isNotEmpty()) {
            found = LibGen.search(shortTitle(b.title), "t", "l,f", 50).filter { x ->
                val ft = TextMatch.fold(x.title)
                val n = titleTok.count { TextMatch.hasTerm(ft, it) }
                n >= maxOf(1, Math.ceil(titleTok.size * 0.8).toInt()) && (surname.length < 3 || TextMatch.fold(x.authorsText).contains(surname))
            }
        }
        return found
    }

    /** Căutarea tematică: traduce tema, întreabă cataloagele în fiecare limbă și păstrează doar cărțile pe temă. */
    class TopicOutcome(val books: List<Book>, val variants: List<TopicQuery>, val partial: Boolean, val dropped: Int, val errors: List<String>)

    suspend fun topicSearch(q: String, langs: List<String>, sources: Set<String>, onVariants: (List<TopicQuery>) -> Unit, onPartial: (List<Book>) -> Unit): TopicOutcome = coroutineScope {
        crossrefFellBack = false
        val variants = Translator.expand(q, langs)
        onVariants(variants)
        val jobs = mutableListOf<Pair<String, suspend () -> List<Book>>>()
        for (v in variants) {
            val lang = Lang.find(v.lang)
            if ("Crossref" in sources) jobs.add("Crossref" to { crossrefBooks(v.text, 40) })
            if ("Google Books" in sources) jobs.add("Google Books" to { googleBooks(v.text, lang?.code?.takeIf { it != "la" }, 40) })
            if ("Open Library" in sources) jobs.add("Open Library" to { openLibrary(v.text, lang?.iso3, 20) })
            if ("archive.org" in sources) jobs.add("archive.org" to { archiveTopic(v.text, 40) })
            if ("LibGen" in sources) jobs.add("LibGen" to { LibGen.search(v.text, "t", "l,f", 25) })
            if ("Gutenberg" in sources && (v.original || v.lang == "en")) jobs.add("Gutenberg" to { Sources.gutenberg(v.text, "q").filter { it.fileType == "epub" } })
        }
        val slots = arrayOfNulls<List<Book>>(jobs.size)
        val errors = java.util.Collections.synchronizedList(mutableListOf<String>())
        val lock = Any()
        jobs.mapIndexed { idx, (name, f) ->
            async {
                val limit = when (name) { "LibGen" -> 40_000L; "Crossref" -> 50_000L; else -> 20_000L }
                try {
                    val res = withTimeoutOrNull(limit) { f() }
                    if (res == null) { if (errors.none { it.startsWith(name) }) errors.add("$name: timp expirat"); return@async }
                    val now = synchronized(lock) {
                        slots[idx] = res
                        TopicFilter.apply(interleave(slots.filterNotNull(), 400), variants, langs).first
                    }
                    onPartial(now)
                } catch (e: CancellationException) { throw e } catch (e: Exception) {
                    if (errors.none { it.startsWith(name) }) errors.add(name + ": " + (e.message ?: "eroare").removePrefix("$name: "))
                }
            }
        }.awaitAll()
        val all = interleave(slots.filterNotNull(), 400)
        val (final, partial) = TopicFilter.apply(all, variants, langs)
        TopicOutcome(final, variants, partial, all.size - final.size, errors.toList())
    }
}

/**
 * Căutarea avansată (port din versiunea Windows): textul integral al cărților de pe archive.org, Europeana, apoi web-ul
 * (DuckDuckGo) în limbile alese. Fiecare fișier găsit e verificat (primii 64 KB: trebuie să fie chiar o carte, iar numele
 * sau titlul din PDF trebuie să conțină titlul căutat). Anti-robot: aplicația nu ocolește verificările.
 */
object DeepSearch {
    class Request(val title: String, val author: String, val langs: List<String>, val thorough: Boolean) {
        val isbn: String = if (TextMatch.isIsbn(title)) title.replace(Regex("[\\s-]"), "") else ""
    }

    class Progress { @Volatile var queries = 0; @Volatile var pages = 0; @Volatile var files = 0; @Volatile var found = 0 }

    private val skipHosts = listOf(
        "google.", "bing.com", "duckduckgo.com", "yandex.", "facebook.com", "twitter.com", "x.com", "instagram.com", "pinterest.", "youtube.com",
        "tiktok.com", "amazon.", "goodreads.com", "wikipedia.org", "wikidata.org", "reddit.com", "quora.com", "linkedin.com", "scribd.com",
        "academia.edu", "researchgate.net", "dokumen.pub", "studocu.com", "coursehero.com", "pdfcoffee.com", "vdoc.pub", "ebin.pub", "epdf.pub",
    )
    private val fileExt = Regex("\\.(pdf|epub|djvu|djv|mobi|azw3?|fb2|txt)(?:$|[?#])", RegexOption.IGNORE_CASE)
    private val spamRx = Regex("create (?:a )?free account|sign up to download|register to download|start (?:your )?free trial|download (?:the )?ebook for free after|unlimited downloads|members only", RegexOption.IGNORE_CASE)

    fun surname(author: String?): String {
        if (author.isNullOrBlank()) return ""
        val a = author.split(';', '&')[0].trim()
        if (a.contains(',')) return a.split(',')[0].trim()
        return a.split(' ').filter { it.isNotEmpty() }.lastOrNull() ?: ""
    }

    /** Aceleași căutări, de deschis în browser (Google, Yandex, Bing), când motorul integrat cere verificare. */
    fun browserQueries(title: String, author: String): List<String> {
        val a = surname(author)
        val t = "\"" + title.trim() + "\"" + (if (a.isNotEmpty()) " $a" else "")
        return listOf(
            "https://www.google.com/search?q=" + Http.enc("$t filetype:pdf"),
            "https://www.google.com/search?q=" + Http.enc("$t (epub OR djvu OR mobi OR fb2)"),
            "https://yandex.com/search/?text=" + Http.enc("$t pdf"),
            "https://www.bing.com/search?q=" + Http.enc("$t pdf"),
            "https://www.google.com/search?q=" + Http.enc("intitle:\"index of\" \"" + title.trim() + "\""),
        )
    }

    private fun canon(url: String?) = Regex("^https?://(www\\.)?").replace(url ?: "", "").trimEnd('/')

    private fun frac(tokens: List<String>, text: String?): Double {
        if (tokens.isEmpty()) return 1.0
        val f = TextMatch.fold(text ?: "").replace('_', ' ').replace('-', ' ').replace('.', ' ').replace('+', ' ')
        val words by lazy { TextMatch.tokens(f) }
        val n = tokens.count { t -> Regex("(?<![a-z0-9])" + Regex.escape(t)).containsMatchIn(f) || (TextMatch.hasTerm(f, t) && words.any { w -> TextMatch.similarWords(w, t) }) }
        return n.toDouble() / tokens.size
    }

    private fun titleMatch(variants: List<TopicQuery>, text: String?) = variants.maxOfOrNull { frac(TextMatch.tokens(it.text), text) } ?: 0.0

    private fun fileName(url: String) = runCatching { java.net.URLDecoder.decode(url.toHttpUrlPath().substringAfterLast('/'), "UTF-8") }.getOrDefault("")
    private fun String.toHttpUrlPath(): String = Regex("^https?://[^/]+").replace(substringBefore('?').substringBefore('#'), "")

    class WebResult(val url: String, val title: String = "", val snippet: String = "", val engine: String = "", val lang: String = "")

    suspend fun run(r: Request, onHit: (Book) -> Unit, log: (String) -> Unit, onProgress: (Progress) -> Unit) = coroutineScope {
        val prog = Progress()
        val seenUrls = ConcurrentHashMap.newKeySet<String>()
        val seenFiles = ConcurrentHashMap.newKeySet<String>()
        val budget = if (r.thorough) 330_000L else 100_000L
        val done = withTimeoutOrNull(budget) {
            val variants = mutableListOf(TopicQuery("", r.title.trim(), true))
            safe { Translator.expand(r.title.trim(), r.langs) }?.let { exp ->
                exp.filter { !it.original }.forEach { variants.add(it) }
                variants[0].lang = exp[0].lang
            }
            if (variants.size > 1) log("Titlul în limbile alese: " + variants.joinToString(" · ") { (if (it.lang.isNotEmpty()) it.lang + ": " else "") + it.text })
            val verify = Semaphore(if (r.thorough) 5 else 3)
            val enqueue: (WebResult) -> Unit = { wr ->
                if (seenUrls.add(canon(wr.url).lowercase()) && skipHosts.none { Http.hostOf(wr.url).contains(it) }) {
                    launch { verify.withPermit { try { verify(r, wr, variants, seenFiles, onHit, prog, onProgress) } catch (e: CancellationException) { throw e } catch (_: Exception) {} } }
                }
            }
            launch { try { archiveFullText(r, onHit, log) } catch (e: CancellationException) { throw e } catch (_: Exception) {} }
            launch { try { europeana(r, onHit, log) } catch (e: CancellationException) { throw e } catch (_: Exception) {} }
            webPhase(r, variants, enqueue, log, prog, onProgress)
            true
        }
        if (done == null) log("Timpul alocat (" + budget / 60_000 + " min) s-a terminat; rezultatele de mai sus sunt cele verificate până acum.")
        onProgress(prog)
    }

    private suspend fun archiveFullText(r: Request, onHit: (Book) -> Unit, log: (String) -> Unit) {
        val a = surname(r.author)
        val q = "\"" + r.title.trim() + "\"" + (if (a.isNotEmpty()) " $a" else "")
        val res = Http.getText("https://archive.org/services/search/beta/page_production/?service_backend=fts&hits_per_page=40&page=1&user_query=" + Http.enc(q), 25_000)
        if (!res.ok) { log("archive.org (text integral): " + (res.error ?: "HTTP ${res.status}")); return }
        val hits = J.obj(res.body).obj("response").obj("body").obj("hits")
        val seen = HashSet<String>()
        val titleTok = TextMatch.tokens(r.title)
        val found = mutableListOf<Book>()
        var n = 0
        for (h in hits.objs("hits")) {
            val f = h.obj("fields")
            val id = f.str("identifier")
            if (id.isEmpty() || !seen.add(id)) continue
            val title = f.str("title").replace(Regex("\\s+-\\s+Our Digital Library$"), "")
            val same = frac(titleTok, title) >= 0.7
            val b = Book(
                id = "ia:$id", title = title, source = Sources.ARCHIVE, mirror = "archive.org", fileType = "pdf", infoUrl = "https://archive.org/details/$id",
                access = BookAccess.FILE, rank = n++, note = if (same) "archive.org, găsit în textul integral" else "o carte care conține textul căutat (posibil o ediție sau o antologie)",
                year = TextMatch.year(f.str("year")), language = f.strs("language").joinToString(", "),
            )
            b.authors.addAll(f.strs("creator").take(2))
            found.add(b)
        }
        archiveMetadata(found)
        found.forEach(onHit)
        log("archive.org (căutare în textul cărților): ${seen.size} documente")
    }

    /** Limba, editura și formatul real al cărților de pe archive.org, dintr-o singură cerere. */
    private suspend fun archiveMetadata(books: List<Book>) {
        val ids = books.filter { it.id.startsWith("ia:") }.map { it.id.substring(3) }.distinct()
        for (chunk in ids.chunked(50)) {
            val q = "identifier:(" + chunk.joinToString(" OR ") { "\"" + it.replace("\"", "") + "\"" } + ")"
            val res = safe {
                Http.getText("https://archive.org/advancedsearch.php?q=" + Http.enc(q) +
                    "&fl%5B%5D=identifier&fl%5B%5D=language&fl%5B%5D=publisher&fl%5B%5D=format&fl%5B%5D=access-restricted-item&rows=${chunk.size}&output=json", 20_000)
            } ?: continue
            if (!res.ok) continue
            for (d in J.obj(res.body).obj("response").objs("docs")) {
                val id = d.str("identifier")
                for (b in books.filter { it.id == "ia:$id" }) {
                    val lang = d.strs("language").joinToString(", ")
                    if (lang.isNotEmpty()) b.language = lang
                    if (b.publisher.isEmpty()) b.publisher = d.strs("publisher").firstOrNull() ?: ""
                    val formats = d.strs("format")
                    val type = when { formats.any { it == "Text PDF" || it == "PDF" } -> "pdf"; "EPUB" in formats -> "epub"; "DjVu" in formats -> "djvu"; else -> "" }
                    when {
                        d.str("access-restricted-item") == "true" -> { b.access = BookAccess.BORROW; b.fileType = "" }
                        type.isNotEmpty() -> b.fileType = type
                        formats.isNotEmpty() -> { b.access = BookAccess.PAGE; b.fileType = "" }
                    }
                }
            }
        }
    }

    private suspend fun europeana(r: Request, onHit: (Book) -> Unit, log: (String) -> Unit) {
        val a = surname(r.author)
        val q = "\"" + r.title.trim() + "\"" + (if (a.isNotEmpty()) " $a" else "")
        val res = Http.getText("https://api.europeana.eu/record/v2/search.json?wskey=api2demo&rows=20&qf=TYPE:TEXT&query=" + Http.enc(q), 20_000)
        if (!res.ok) { log("Europeana: " + (res.error ?: "HTTP ${res.status}")); return }
        val tok = TextMatch.tokens(r.title)
        var n = 0
        for (it in J.obj(res.body).objs("items")) {
            val title = it.strs("title").firstOrNull() ?: ""
            if (frac(tok, title) < 0.6) continue
            val page = it.strs("edmIsShownAt").firstOrNull() ?: it.str("guid").replace(Regex("\\?.*$"), "")
            val file = it.strs("edmIsShownBy").firstOrNull()
            val b = Book(
                id = "eu:" + it.str("id"), title = title.trimEnd(' ', '/'), source = "Europeana", mirror = Http.hostOf(page), rank = n++,
                language = it.strs("dcLanguage").joinToString(", "), infoUrl = page, access = BookAccess.PAGE,
                note = "bibliotecă europeană: " + (it.strs("dataProvider").firstOrNull() ?: ""), year = TextMatch.year(it.strs("year").firstOrNull()),
            )
            b.authors.addAll(it.strs("dcCreator").filter { x -> !x.startsWith("http") && !x.startsWith("#") }.distinct().take(2))
            if (file != null) fileExt.find(file)?.let { m -> b.directUrls.add(file); b.strictWeb = true; b.access = BookAccess.FILE; b.fileType = m.groupValues[1].lowercase() }
            onHit(b)
        }
        log("Europeana: $n rezultate")
    }

    private suspend fun webPhase(r: Request, variants: List<TopicQuery>, enqueue: (WebResult) -> Unit, log: (String) -> Unit, prog: Progress, onProgress: (Progress) -> Unit) {
        val a = surname(r.author)
        val queries = mutableListOf<Pair<String, String>>()
        fun add(q: String, l: String) { if (queries.none { it.first == q }) queries.add(q to l) }
        for (v in variants) {
            val t = "\"" + v.text + "\"" + (if (a.isNotEmpty()) " $a" else "")
            val lang = Lang.find(v.lang)
            add("$t filetype:pdf", v.lang)
            add("$t epub OR djvu OR mobi OR fb2", v.lang)
            if (lang != null && lang.download != "pdf") add("$t pdf " + lang.download, v.lang)
            if (r.thorough) {
                add("intitle:\"index of\" \"" + v.text + "\"", v.lang)
                add("$t djvu", v.lang)
                add("$t txt", v.lang)
            }
        }
        if (r.isbn.isNotEmpty()) add(r.isbn + " pdf", "")
        val list = queries.take(if (r.thorough) 30 else 10)
        log("Pe web: ${list.size} interogări, pe rând (motorul de căutare blochează cererile prea dese).")
        for ((i, q) in list.withIndex()) {
            if (i > 0) delay(if (r.thorough) 4500 else 3500)
            val res = duckDuckGo(q.first, q.second)
            prog.queries++
            onProgress(prog)
            if (res == null) {
                log("DuckDuckGo a cerut o verificare anti-robot după $i interogări; aplicația nu o ocolește. Celelalte căutări se pot deschide în browser („Caută și în browser”).")
                return
            }
            res.forEach(enqueue)
        }
    }

    /** Rezultatele DuckDuckGo (versiunea HTML). null = motorul cere verificare anti-robot. */
    private suspend fun duckDuckGo(q: String, lang: String): List<WebResult>? {
        val l = Lang.find(lang)
        val res = Http.getText("https://html.duckduckgo.com/html/?q=" + Http.enc(q) + (if (l != null && l.region.isNotEmpty()) "&kl=" + l.region else ""), 20_000)
        if (res.status == 202 || res.status == 403 || res.status == 429 || res.body.contains("anomaly-modal")) return null
        if (!res.ok) return emptyList()
        val list = mutableListOf<WebResult>()
        for (m in Regex("<a[^>]*class=\"result__a\"[^>]*href=\"([^\"]+)\"[^>]*>([\\s\\S]*?)</a>[\\s\\S]*?(?:class=\"result__snippet\"[^>]*>([\\s\\S]*?)</a>|</div>\\s*</div>)").findAll(res.body)) {
            val href = Html.decode(m.groupValues[1])
            val u = Regex("[?&]uddg=([^&]+)").find(href)
            var target = if (u != null) java.net.URLDecoder.decode(u.groupValues[1], "UTF-8") else href
            if (target.startsWith("//")) target = "https:$target"
            if (!target.startsWith("http") || target.contains("duckduckgo.com/y.js")) continue
            list.add(WebResult(target, Html.text(m.groupValues[2]), Html.text(m.groupValues[3]), "DuckDuckGo", lang))
        }
        return list
    }

    private suspend fun verify(r: Request, wr: WebResult, variants: List<TopicQuery>, seenFiles: MutableSet<String>, onHit: (Book) -> Unit, prog: Progress, onProgress: (Progress) -> Unit) {
        val authorTok = TextMatch.tokens(surname(r.author))
        if (fileExt.containsMatchIn(wr.url)) {
            val probe = probe(wr.url)
            prog.files++; onProgress(prog)
            if (probe == null) return
            if (probe.type == "html") { verifyPage(r, wr, variants, seenFiles, onHit, prog, onProgress, probe.finalUrl); return }
            accept(r, wr.url, wr.url, fileName(wr.url) + " " + wr.title + " " + probe.pdfTitle, wr.title + " " + wr.snippet, probe, variants, authorTok, seenFiles, onHit, prog, wr.engine)
            return
        }
        verifyPage(r, wr, variants, seenFiles, onHit, prog, onProgress, null)
    }

    private suspend fun verifyPage(r: Request, wr: WebResult, variants: List<TopicQuery>, seenFiles: MutableSet<String>, onHit: (Book) -> Unit, prog: Progress, onProgress: (Progress) -> Unit, finalUrl: String?) {
        val authorTok = TextMatch.tokens(surname(r.author))
        val page = Http.getText(finalUrl ?: wr.url, 15_000)
        prog.pages++; onProgress(prog)
        if (!page.ok || Http.isChallenge(page) || page.body.length > 4_000_000) return
        val body = page.body
        val pageUrl = page.finalUrl ?: wr.url
        val pageTitle = Html.text(Regex("<title[^>]*>([\\s\\S]*?)</title>", RegexOption.IGNORE_CASE).find(body)?.groupValues?.get(1))
        val h1 = Html.text(Regex("<h1[^>]*>([\\s\\S]*?)</h1>", RegexOption.IGNORE_CASE).find(body)?.groupValues?.get(1))
        var text = Html.text(Regex("<(script|style)\\b[\\s\\S]*?</\\1>", RegexOption.IGNORE_CASE).replace(body, " "))
        if (text.length > 200_000) text = text.substring(0, 200_000)
        val directory = Regex("^\\s*index of\\b", RegexOption.IGNORE_CASE).containsMatchIn(pageTitle)
        val pageMatch = maxOf(titleMatch(variants, "$pageTitle $h1"), titleMatch(variants, wr.title))
        val authorOnPage = authorTok.isEmpty() || frac(authorTok, text) >= 1
        if (!directory && spamRx.containsMatchIn(text)) return
        val links = LinkedHashMap<String, String>()
        for (m in Regex("<a\\b[^>]*\\bhref\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>([\\s\\S]{0,300}?)</a>", RegexOption.IGNORE_CASE).findAll(body)) {
            val href = Html.decode(m.groupValues[1])
            if (!fileExt.containsMatchIn(href)) continue
            val abs = Html.resolve(pageUrl, href) ?: continue
            if (abs.startsWith("http")) links.putIfAbsent(abs, Html.text(m.groupValues[2]))
        }
        val dedicated = !directory && pageMatch >= 0.8 && authorOnPage && links.size <= 6
        val chosen = links.map { (u, t) -> Triple(u, t, titleMatch(variants, fileName(u) + " " + t)) }
            .filter { it.third >= 0.6 || dedicated }.sortedByDescending { it.third }.take(3)
        for ((u, t, _) in chosen) {
            val probe = probe(u)
            prog.files++; onProgress(prog)
            if (probe == null || probe.type == "html") continue
            val nameText = fileName(u) + " " + t + " " + probe.pdfTitle + (if (dedicated) " $pageTitle $h1" else "")
            accept(r, u, pageUrl, nameText, if (text.length > 3000) text.substring(0, 3000) else text, probe, variants, authorTok, seenFiles, onHit, prog, wr.engine)
        }
        if (chosen.isEmpty() && !directory && pageMatch >= 0.85 && authorOnPage &&
            Regex("\\b(read online|citeste online|citește online|full text|text integral|volltext|texte intégral|digitalizat|digitised|digitized|scan|facsimil)", RegexOption.IGNORE_CASE).containsMatchIn(text)) {
            if (!seenFiles.add("page:" + canon(pageUrl))) return
            val b = Book(
                id = "web:" + canon(pageUrl), title = pageTitle.ifEmpty { wr.title }, source = "Web", mirror = Http.hostOf(pageUrl), infoUrl = pageUrl,
                access = BookAccess.PAGE, note = "pagină cu textul cărții (fără fișier descărcabil); de verificat în browser",
            )
            if (r.author.isNotEmpty()) b.authors.add(r.author)
            prog.found++
            onHit(b)
        }
    }

    private fun accept(r: Request, fileUrl: String, pageUrl: String, nameText: String, context: String, probe: Probe, variants: List<TopicQuery>,
                       authorTok: List<String>, seenFiles: MutableSet<String>, onHit: (Book) -> Unit, prog: Progress, engine: String) {
        if (probe.type !in FileSafety.BOOK_TYPES) return
        val tm = titleMatch(variants, nameText)
        val author = authorTok.isEmpty() || frac(authorTok, "$nameText $context") >= 1
        if (tm < (if (probe.type == "txt") 0.85 else 0.6) || !author) return
        if (probe.size in 1 until (if (probe.type == "txt") 20_000 else 60_000)) return
        val key = if (probe.size > 0) Http.hostOf(fileUrl) + "|" + probe.size else canon(fileUrl)
        if (!seenFiles.add(key) || !seenFiles.add(canon(fileUrl))) return
        val sure = tm >= 0.85 && (authorTok.isEmpty() || frac(authorTok, nameText) >= 1 || probe.pdfTitle.isNotEmpty())
        val name = fileName(fileUrl)
        var title = if (probe.pdfTitle.length > 3 && titleMatch(variants, probe.pdfTitle) >= 0.6) probe.pdfTitle
        else Regex("[_+]+").replace(name.substringBeforeLast('.'), " ").trim()
        if (title.length < 3) title = r.title
        val size = if (probe.size > 0) Fmt.size(probe.size) else ""
        val b = Book(
            id = "web:" + canon(fileUrl), title = title, source = "Web", mirror = Http.hostOf(fileUrl), fileType = probe.type, fileSize = size,
            infoUrl = pageUrl, access = BookAccess.FILE,
            note = (if (sure) "verificat" else "probabil") + ": " + probe.type.uppercase() + (if (size.isNotEmpty()) ", $size" else "") +
                (if (probe.type == "txt") " (text simplu, fără paginație)" else "") + " · găsit prin " + engine,
        )
        b.strictWeb = true
        if (r.author.isNotEmpty()) b.authors.add(r.author)
        b.directUrls.add(fileUrl)
        b.pages = probe.pages
        // doar un fragment (previzualizarea editurii, „sample”, câteva pagini): nu „descărcabil”, ci separat
        if (Relevance.looksLikePreview(probe.type, probe.size, probe.pages, fileUrl)) {
            b.access = BookAccess.PREVIEW
            b.note = "previzualizare (fragment" + (if (probe.pages > 0) ", ${probe.pages} pagini" else "") + "), nu cartea întreagă · găsit prin " + engine
        }
        prog.found++
        onHit(b)
    }

    class Probe(val type: String, val size: Long, val pdfTitle: String, val finalUrl: String, val pages: Int = -1)

    /** Primii 64 KB ai unui link: ce fel de fișier e (pdf, epub…, „html”), sau null la eroare. */
    suspend fun probe(url: String, timeoutMs: Long = 20_000): Probe? = withTimeoutOrNull(timeoutMs) {
        try {
            val req = okhttp3.Request.Builder().url(url).header("Range", "bytes=0-65535").build()
            Http.fileClient.newCall(req).await().use { resp ->
                if (!resp.isSuccessful) return@use null
                var size = -1L
                resp.header("Content-Range")?.let { cr -> Regex("/(\\d+)").find(cr)?.let { size = it.groupValues[1].toLong() } }
                if (size < 0 && resp.code == 200) size = resp.body?.contentLength() ?: -1
                val buf = ByteArray(65536)
                var len = 0
                resp.body?.byteStream()?.use { s ->
                    while (len < buf.size) { val n = s.read(buf, len, buf.size - len); if (n <= 0) break; len += n }
                }
                val type = FileSafety.sniff(buf, len) ?: return@use null
                var pdfTitle = ""
                var pages = -1
                if (type == "pdf") {
                    val head = String(buf, 0, len, Charsets.ISO_8859_1)
                    pages = Relevance.pdfPagesFromHead(head)
                    Regex("/Title\\s*\\(((?:[^()\\\\]|\\\\.){3,200})\\)").find(head)?.let { t ->
                        if (!t.groupValues[1].startsWith("þÿ")) pdfTitle = Regex("\\\\(.)").replace(t.groupValues[1], "$1")
                    }
                    Regex("<dc:title>[\\s\\S]*?<rdf:li[^>]*>([\\s\\S]{1,300}?)</rdf:li>").find(String(buf, 0, len, Charsets.UTF_8))?.let { x ->
                        pdfTitle = (pdfTitle + " " + Html.text(x.groupValues[1])).trim()
                    }
                }
                Probe(type, size, pdfTitle, resp.request.url.toString(), pages)
            }
        } catch (e: CancellationException) { throw e } catch (_: Exception) { null }
    }

    /** Linkurile directe de pe Google Books se verifică: cele care nu dau un fișier de carte devin „liber online”. */
    suspend fun verifyDirect(b: Book) {
        val url = b.directUrls.firstOrNull() ?: return
        val p = probe(url)
        if (p != null && p.type in FileSafety.BOOK_TYPES && Relevance.looksLikePreview(p.type, p.size, p.pages, url)) {
            // Google Books dă uneori doar câteva pagini: previzualizare, nu carte
            b.access = BookAccess.PREVIEW
            b.pages = p.pages
            b.note = "previzualizare: " + (if (p.pages > 0) "${p.pages} pagini" else "fragment") + ", nu cartea întreagă"
        } else if (p != null && p.type in FileSafety.BOOK_TYPES) {
            b.note = "verificat: " + p.type.uppercase() + (if (p.size > 0) ", " + Fmt.size(p.size) else "")
            if (p.size > 0) b.fileSize = Fmt.size(p.size)
        } else {
            b.directUrls.clear(); b.fileType = ""; b.access = BookAccess.FREE
            b.note = "Google Books nu oferă fișierul spre descărcare directă; se poate citi online"
        }
    }

}
