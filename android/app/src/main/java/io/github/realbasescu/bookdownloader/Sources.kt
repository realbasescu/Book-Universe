package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope

/**
 * Bibliotecile folosite pe lângă LibGen (port al Sources.cs și al părții de biblioteci din Discovery.cs):
 * Memory of the World, Randombook, Anna's Archive (doar fără verificare anti-bot), Internet Archive,
 * Project Gutenberg, Open Library și Wikisource.
 */
object Sources {
    const val ARCHIVE = "Internet Archive"
    private const val API_TIMEOUT = 20_000L

    // ------------------------------------------------------------------ Memory of the World
    suspend fun searchMotw(query: String, column: String): List<Book> {
        val field = when { column == "a" -> "authors"; column == "t" -> "title"; column.contains(",") -> "all"; else -> return emptyList() }
        for (domain in Mirrors.orderedMotw()) {
            val r = Http.getText("https://$domain/search/$field/${Http.enc(query.trim())}", API_TIMEOUT)
            if (!r.ok || Http.isChallenge(r)) continue
            val root = J.obj(r.body) ?: continue
            val books = mutableListOf<Book>()
            for (it in root.objs("_items")) {
                val baseUrl = it.str("baseurl").trimEnd('/')
                for (f in it.objs("formats")) {
                    val b = Book(
                        id = it.str("_id") + ":" + f.str("format"), title = Html.text(it.str("title")), publisher = it.str("publisher"),
                        fileType = f.str("format").lowercase(), source = "Memory of the World", mirror = domain,
                    )
                    b.authors.addAll(it.strs("authors"))
                    Regex("^\\d{4}").find(it.str("pubdate"))?.value?.let { y -> if (y != "0101") b.year = y.toInt() }
                    b.language = it.strs("languages").joinToString(", ")
                    f.str("size").toLongOrNull()?.let { s -> b.fileSize = Fmt.size(s) }
                    for (idd in it.objs("identifiers")) if (idd.str("scheme") == "isbn") b.isbn = idd.str("code")
                    val path = f.str("dir_path") + f.str("file_name")
                    b.directUrls.add("https://$domain$baseUrl/" + path.split('/').joinToString("/") { p -> Http.enc(p) })
                    if (b.title.isNotEmpty()) books.add(b)
                }
            }
            Mirrors.workingMotw = domain
            return books
        }
        throw Exception("Memory of the World nu răspunde")
    }

    // ------------------------------------------------------------------ Randombook
    suspend fun searchRandombook(query: String, topics: String): List<Book> {
        val collections = buildList { if (topics.contains("l")) add("libgen"); if (topics.contains("f")) add("fiction") }
        if (collections.isEmpty()) return emptyList()
        var last: String? = null
        for (domain in Mirrors.orderedRandombook()) {
            try {
                val books = mutableListOf<Book>()
                for (coll in collections) {
                    val r = Http.getText("https://$domain/api/search/by-params?query=${Http.enc(query.trim())}&collection=$coll&from=0", API_TIMEOUT)
                    if (!r.ok || Http.isChallenge(r)) throw Exception("$domain: " + (r.error ?: "HTTP ${r.status}"))
                    val root = J.obj(r.body) ?: throw Exception("$domain: răspuns neașteptat")
                    val holder = root.optJSONObject("result") ?: root
                    if (!holder.has("books")) throw Exception("$domain: răspuns fără listă de cărți")
                    for (it in holder.objs("books")) {
                        val id = (if (it.str("md5").length == 32) it.str("md5") else it.str("id")).lowercase()
                        val b = Book(
                            id = id, title = Html.text(it.str("title")), fileType = it.str("fileExtension").lowercase(),
                            language = it.str("language"), publisher = it.str("publisher"), source = "Randombook", mirror = domain,
                        )
                        b.authors.addAll(it.strs("author"))
                        it.str("fileSize").toLongOrNull()?.let { s -> b.fileSize = Fmt.size(s) }
                        it.str("year").toIntOrNull()?.let { y -> if (y > 0) b.year = y }
                        if (b.title.isNotEmpty() && id.isNotEmpty()) books.add(b)
                    }
                }
                Mirrors.workingRandombook = domain
                return books
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) { last = e.message }
        }
        throw Exception("Randombook nu răspunde" + (last?.let { " ($it)" } ?: ""))
    }

    /** Linkurile Randombook pentru un MD5: „?l=…” se decodează prin POST /api/decrypt. */
    suspend fun randombookLinks(id: String): List<String> = coroutineScope {
        for (domain in Mirrors.orderedRandombook()) {
            val r = Http.getText("https://$domain/api/download/links-by-id?id=${Http.enc(id)}", API_TIMEOUT)
            if (!r.ok || Http.isChallenge(r)) continue
            val raw = J.obj(r.body)?.optJSONObject("result").strs("links")
            Mirrors.workingRandombook = domain
            val decoded = raw.filter { it.contains("?l=") }.map { u ->
                async {
                    safe {
                        val host = Http.hostOf(u)
                        val l = Regex("[?&]l=([^&]+)").find(u)?.groupValues?.get(1) ?: return@safe null
                        val d = Http.postText("https://$host/api/decrypt?l=$l", API_TIMEOUT)
                        if (!d.ok) return@safe null
                        val link = J.obj(d.body).str("downloadLink")
                        if (link.isEmpty()) null else Html.resolve("https://$host/", link)
                    }
                }
            }.awaitAll().filterNotNull().toMutableList()
            decoded.addAll(raw.filter { !it.contains("?l=") && !it.contains("/md5/") })
            return@coroutineScope decoded.distinct()
        }
        emptyList()
    }

    // ------------------------------------------------------------------ Anna's Archive / welib
    private val annaRow = Regex("<div class=\"flex\\s+pt-3 pb-3 border-b[^\"]*\">", RegexOption.IGNORE_CASE)
    private val annaTitle = Regex("<a href=\"/md5/([a-f0-9]{32})\"[^>]*\\bjs-vim-focus\\b[^>]*>([\\s\\S]*?)</a>", RegexOption.IGNORE_CASE)

    /** Căutarea în Anna's Archive, doar când site-ul răspunde fără verificare anti-bot (nu o ocolim). */
    suspend fun searchAnna(query: String): List<Book> {
        val failures = mutableListOf<String>()
        val tokens = if (TextMatch.isIsbn(query)) emptyList() else TextMatch.tokens(query)
        for (domain in Mirrors.orderedAnna().take(4)) {
            val r = Http.getText("https://$domain/search?q=${Http.enc(query.trim())}", API_TIMEOUT)
            val books = if (r.ok && !Http.isChallenge(r)) parseAnna(r.body, domain, tokens) else null
            if (books == null) { failures.add("$domain: " + (r.error ?: if (Http.isChallenge(r) || !r.ok) "verificare anti-bot" else "pagină necunoscută")); continue }
            Mirrors.workingAnna = domain
            return books
        }
        throw Exception("Anna's Archive cere verificare anti-bot sau nu răspunde")
    }

    fun parseAnna(html0: String, domain: String, tokens: List<String>): List<Book>? {
        if (html0.isEmpty()) return null
        val html = html0.replace(Regex("<!--[\\s\\S]*?-->"), " ")
        var starts = annaRow.findAll(html).map { it.range.first }.toList()
        if (starts.isEmpty()) {
            val resultsPage = html.contains("js-aarecord-list-outer") || Regex("No files found|0 results", RegexOption.IGNORE_CASE).containsMatchIn(html)
            if (!resultsPage) return null
            starts = annaTitle.findAll(html).map { it.range.first }.toList()
        }
        val books = mutableListOf<Book>()
        val seen = HashSet<String>()
        for (i in starts.indices) {
            val end = if (i + 1 < starts.size) starts[i + 1] else minOf(html.length, starts[i] + 12000)
            val row = html.substring(starts[i], end)
            val tm = annaTitle.find(row) ?: continue
            val md5 = tm.groupValues[1].lowercase()
            val title = Html.text(tm.groupValues[2]).trim()
            if (title.isEmpty() || !seen.add(md5)) continue
            val b = Book(id = md5, title = title, source = "Anna's Archive", mirror = domain)
            Regex("<a[^>]*>\\s*<span class=\"[^\"]*mdi--user-edit[^\"]*\"[^>]*></span>([\\s\\S]*?)</a>").find(row)?.let {
                val a = Html.text(it.groupValues[1]).trim(); if (a.isNotEmpty() && !a.equals("Author Unknown", true)) b.authors.add(a)
            }
            Regex("<a[^>]*>\\s*<span class=\"[^\"]*mdi--company[^\"]*\"[^>]*></span>([\\s\\S]*?)</a>").find(row)?.let { b.publisher = Html.text(it.groupValues[1]).trim() }
            val path = Html.text(Regex("<div class=\"[^\"]*font-mono[^\"]*\">([\\s\\S]*?)</div>").find(row)?.groupValues?.get(1))
            val line = Regex("<div class=\"[^\"]*font-semibold text-sm[^\"]*\">([\\s\\S]*?)(?:<a\\b|</div>)").find(row)?.let { Html.text(it.groupValues[1]) } ?: ""
            b.language = Regex("\\[([a-z]{2,3})(?:-[A-Za-z]+)?]").findAll(line).map { it.groupValues[1] }.distinct().joinToString(", ")
            for (part in line.split('·').map { it.trim() }) {
                when {
                    Regex("^(pdf|epub|mobi|azw3|djvu|fb2|cbz|cbr|txt|doc|docx|rtf|chm|lit)$", RegexOption.IGNORE_CASE).matches(part) -> b.fileType = part.lowercase()
                    Regex("^\\d+(?:\\.\\d+)?\\s?(?:KB|MB|GB)$", RegexOption.IGNORE_CASE).matches(part) -> b.fileSize = part
                    Regex("^(1[4-9]|20)\\d\\d$").matches(part) -> b.year = part.toInt()
                }
            }
            if (tokens.isNotEmpty()) {
                val f = TextMatch.fold(title + " " + b.authorsText + " " + b.publisher + " " + path)
                val n = tokens.count { TextMatch.hasTerm(f, it) }
                if (n < maxOf(1, Math.ceil(tokens.size * 0.5).toInt())) continue
            }
            books.add(b)
        }
        return books
    }

    /** Linkurile externe de pe pagina /md5/ a Anna's Archive (când se poate citi fără verificare). */
    suspend fun annaLinks(md5: String): List<String> {
        for (domain in Mirrors.orderedAnna().take(3)) {
            val page = "https://$domain/md5/$md5"
            val r = Http.getText(page, API_TIMEOUT)
            if (!r.ok || (Http.isChallenge(r) && !r.body.contains("/md5/$md5"))) continue
            val urls = mutableListOf<String>()
            for (m in Regex("href=\"([^\"]+)\"", RegexOption.IGNORE_CASE).findAll(r.body)) {
                val href = Html.decode(m.groupValues[1])
                if (href.contains("/slow_download/") || href.contains("/fast_download/")) continue
                val useful = href.contains("/ipfs/") || href.contains("get.php?md5=") || href.contains("/main/$md5") ||
                    Regex("\\.(pdf|epub|mobi|azw3|djvu|fb2)(\\?|$)", RegexOption.IGNORE_CASE).containsMatchIn(href)
                if (!useful) continue
                val abs = Html.resolve(page, href) ?: continue
                if (abs.startsWith("http") && abs !in urls) urls.add(abs)
            }
            if (urls.isEmpty()) urls.addAll(extractGenericDownloadLinks(r.body, page, md5))
            Mirrors.workingAnna = domain
            return urls
        }
        return emptyList()
    }

    private fun scoreGenericCandidate(abs: String, label: String, md5: String): Int {
        if (!abs.startsWith("http", true)) return -1
        val low = abs.lowercase()
        if ("/slow_download/" in low || "/fast_download/" in low || "login" in low || "register" in low ||
            "signup" in low || "donate" in low || "account" in low || ".torrent" in low || low.startsWith("magnet:")) return -1
        if (Regex("\\.(css|js|png|jpe?g|gif|svg|ico|woff2?|webp)(\\?|$)").containsMatchIn(low)) return -1
        var score = 0
        if (Regex("\\.(pdf|epub|mobi|azw3?|djvu|fb2|cb[zr]|chm|lit)(\\?|$)").containsMatchIn(low)) score += 80
        if ("/get.php" in low || "get.php?" in low) score += 75
        if ("/ipfs/" in low || "cloudflare-ipfs" in low || "dweb.link" in low) score += 70
        if ("/download" in low || "/dl/" in low || "/file/" in low) score += 55
        if (md5.isNotEmpty() && "/main/${md5.lowercase()}" in low) score += 60
        val txt = Html.text(label).lowercase()
        if (Regex("\\b(get|download|descarc[aă]|cloudflare|ipfs|direct|mirror\\s*\\d*)\\b").containsMatchIn(txt)) score += 45
        if (score > 0 && md5.isNotEmpty() && md5.lowercase() in low) score += 15
        return score
    }

    fun extractGenericDownloadLinks(html: String, pageUrl: String, md5: String): List<String> {
        if (html.isEmpty()) return emptyList()
        val scored = HashMap<String, Int>()
        fun consider(raw: String?, label: String, bonus: Int) {
            if (raw.isNullOrBlank()) return
            val decoded = Html.decode(raw).replace("\\/", "/")
            val abs = Html.resolve(pageUrl, decoded) ?: return
            val s = scoreGenericCandidate(abs, label, md5)
            if (s <= 0) return
            val total = s + bonus
            if ((scored[abs] ?: -1) < total) scored[abs] = total
        }
        Regex("<a\\b[^>]*href\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>([\\s\\S]*?)</a>", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider(it.groupValues[1], it.groupValues[2], 0) }
        Regex("<form\\b[^>]*action\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider(it.groupValues[1], "download", 10) }
        Regex("http-equiv\\s*=\\s*[\"']refresh[\"'][^>]*url\\s*=\\s*([^\"';\\s>]+)", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider(it.groupValues[1], "download", 20) }
        Regex("data-(?:url|download|href)\\s*=\\s*[\"']([^\"']+)[\"']", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider(it.groupValues[1], "download", 10) }
        Regex("\"(?:downloadLink|download_url|direct_url|file_url)\"\\s*:\\s*\"([^\"]+)\"", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider(it.groupValues[1], "download", 25) }
        Regex("\"ipfs_cid\"\\s*:\\s*\"([a-zA-Z0-9]{40,})\"", RegexOption.IGNORE_CASE).findAll(html)
            .forEach { consider("https://ipfs.io/ipfs/${it.groupValues[1]}", "ipfs", 20) }
        return scored.entries.sortedByDescending { it.value }.map { it.key }.take(12)
    }

    suspend fun dynamicMirrorLinks(md5: String): List<String> {
        if (md5.isEmpty()) return emptyList()
        val dyn = Mirrors.orderedDynamic()
        if (dyn.isEmpty()) return emptyList()
        val urls = mutableListOf<String>()
        val templates = listOf("/md5/$md5", "/ads.php?md5=$md5", "/book/$md5")
        for (domain in dyn.take(4)) {
            if (Mirrors.statusOf(domain) == "DOWN") continue
            for (path in templates) {
                val page = "https://$domain$path"
                val r = Http.getText(page, API_TIMEOUT)
                if (!r.ok || Http.isChallenge(r)) continue
                for (u in extractGenericDownloadLinks(r.body, page, md5)) if (u !in urls) urls.add(u)
                if (urls.isNotEmpty()) { Mirrors.workingDynamic = domain; return urls }
            }
        }
        return urls
    }

    // ------------------------------------------------------------------ Internet Archive
    suspend fun searchArchive(query: String, column: String, rows: Int = 40): List<Book> {
        val q = query.trim().replace(Regex("[^\\p{L}\\p{N}\\s'\\-]"), " ").trim()
        if (q.isEmpty()) return emptyList()
        val terms = "($q)"
        val field = when (column) { "t", "s" -> "title:$terms"; "a" -> "creator:$terms"; "i" -> "isbn:$terms"; "p" -> "publisher:$terms"; else -> terms }
        val lucene = "$field AND mediatype:texts AND NOT access-restricted-item:true"
        val url = "https://archive.org/advancedsearch.php?q=" + Http.enc(lucene) +
            "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=year&fl%5B%5D=language&fl%5B%5D=format&fl%5B%5D=publisher&rows=$rows&output=json"
        val r = Http.getText(url, API_TIMEOUT)
        if (!r.ok) throw Exception("archive.org nu răspunde (" + (r.error ?: "HTTP ${r.status}") + ")")
        val books = mutableListOf<Book>()
        for (d in J.obj(r.body).obj("response").objs("docs")) {
            val formats = d.strs("format")
            val type = when {
                formats.any { it == "Text PDF" || it == "PDF" } -> "pdf"
                "EPUB" in formats -> "epub"
                "DjVu" in formats -> "djvu"
                else -> continue
            }
            val b = Book(
                id = "ia:" + d.str("identifier"), title = Html.text(d.strs("title").joinToString(" ")), fileType = type, source = ARCHIVE,
                mirror = "archive.org", language = d.strs("language").joinToString(", "), publisher = d.strs("publisher").joinToString(", "),
                infoUrl = "https://archive.org/details/" + d.str("identifier"),
            )
            d.strs("creator").take(3).forEach { a -> b.authors.add(a.replace(Regex(",?\\s*\\d{4}\\s*-\\s*(\\d{4})?\\.?\\s*$"), "").trim()) }
            b.year = Regex("\\d{4}").find(d.str("year"))?.value?.toInt()
            if (b.title.isNotEmpty()) books.add(b)
        }
        return books
    }

    suspend fun archiveLinks(book: Book): List<String> {
        val id = book.id.removePrefix("ia:")
        val r = Http.getText("https://archive.org/metadata/${Http.enc(id)}/files", API_TIMEOUT)
        if (!r.ok) return emptyList()
        val ext = "." + book.fileType.ifEmpty { "pdf" }
        return J.obj(r.body).objs("result")
            .filter { it.str("name").endsWith(ext, true) && it.str("private") != "true" }
            .sortedWith(compareBy({ if (it.str("format") in setOf("Text PDF", "EPUB", "DjVu")) 0 else 1 }, { if (it.str("source") == "original") 0 else 1 }))
            .map { "https://archive.org/download/${Http.enc(id)}/" + it.str("name").split('/').joinToString("/") { p -> Http.enc(p) } }
    }

    // ------------------------------------------------------------------ Project Gutenberg, Open Library, Wikisource
    suspend fun gutenberg(q: String, field: String): List<Book> {
        if (field == "i" || field == "p" || field == "s") return emptyList()
        val r = Http.getText("https://www.gutenberg.org/ebooks/search.opds/?query=" + Http.enc(q), 15_000, accept = "application/atom+xml, */*")
        if (!r.ok) throw Exception("Gutenberg: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (m in Regex("<entry>([\\s\\S]*?)</entry>").findAll(r.body)) {
            val e = m.groupValues[1]
            val n = Regex("<id>[^<]*/ebooks/(\\d+)\\.opds</id>").find(e)?.groupValues?.get(1) ?: continue
            val rawTitle = Html.text(Regex("<title>([\\s\\S]*?)</title>").find(e)?.groupValues?.get(1))
            val author = Html.text(Regex("<content[^>]*>([\\s\\S]*?)</content>").find(e)?.groupValues?.get(1))
            val lm = Regex("\\s*\\(([A-Z][a-z]+)\\)\\s*$").find(rawTitle)
            val title = if (lm != null) rawTitle.substring(0, lm.range.first).trim() else rawTitle.trim()
            for (fmt in listOf("epub", "txt")) {
                val b = Book(
                    id = "pg:$n:$fmt", title = title, source = "Gutenberg", mirror = "gutenberg.org", fileType = fmt, rank = rank,
                    language = lm?.groupValues?.get(1) ?: "English", infoUrl = "https://www.gutenberg.org/ebooks/$n", note = "domeniu public",
                )
                if (author.isNotEmpty()) b.authors.add(author)
                b.directUrls.add(if (fmt == "epub") "https://www.gutenberg.org/ebooks/$n.epub3.images" else "https://www.gutenberg.org/cache/epub/$n/pg$n.txt")
                if (fmt == "epub") b.directUrls.add("https://www.gutenberg.org/ebooks/$n.epub.noimages")
                books.add(b)
            }
            rank++
        }
        return books
    }

    suspend fun openLibrary(q: String, field: String, rows: Int = 30): List<Book> {
        val param = when (field) { "t" -> "title"; "a" -> "author"; "i" -> "isbn"; else -> "q" }
        val url = "https://openlibrary.org/search.json?$param=${Http.enc(q)}&limit=$rows" +
            "&fields=key,title,subtitle,author_name,first_publish_year,language,ebook_access,ia,isbn,publisher"
        val r = Http.getText(url, 15_000, appUa = true)
        if (!r.ok) throw Exception("Open Library: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        var rank = 0
        for (d in J.obj(r.body).objs("docs")) {
            val title = Html.text(d.str("title"))
            if (title.isEmpty()) continue
            val access = d.str("ebook_access")
            val ia = d.strs("ia").firstOrNull()
            val b = Book(
                title = title, source = "Open Library", rank = rank++, infoUrl = "https://openlibrary.org" + d.str("key"),
                language = d.strs("language").take(3).joinToString(", "), publisher = d.strs("publisher").firstOrNull() ?: "",
                year = TextMatch.year(d.str("first_publish_year")), isbn = d.strs("isbn").firstOrNull() ?: "",
            )
            b.authors.addAll(d.strs("author_name").take(3))
            if (access == "public" && !ia.isNullOrEmpty()) {
                b.id = "ia:$ia"; b.source = ARCHIVE; b.mirror = "archive.org"; b.fileType = "pdf"; b.access = BookAccess.FILE; b.note = "prin Open Library"
            } else {
                b.id = "ol:" + d.str("key")
                b.access = if (access == "borrowable" || access == "printdisabled") BookAccess.BORROW else BookAccess.CATALOG
            }
            books.add(b)
        }
        return books
    }

    suspend fun wikisource(q: String, lang: String, titleOnly: Boolean, rows: Int = 15): List<Book> {
        val url = "https://$lang.wikisource.org/w/api.php?action=query&list=search&srnamespace=0&srlimit=$rows&srprop=snippet&format=json&srsearch=" +
            Http.enc(if (titleOnly) "intitle:$q" else q)
        val r = Http.getText(url, 12_000, appUa = true)
        if (!r.ok) throw Exception("Wikisource: " + (r.error ?: "HTTP ${r.status}"))
        val books = mutableListOf<Book>()
        val seen = HashSet<String>()
        var rank = 0
        for (it in J.obj(r.body).obj("query").objs("search")) {
            val work = it.str("title").split('/')[0]
            if (!seen.add(work)) continue
            val page = Http.enc(work.replace(' ', '_'))
            val b = Book(
                id = "ws:$lang:$work", title = work, source = "Wikisource", mirror = "$lang.wikisource.org", fileType = "epub", rank = rank++,
                language = lang, infoUrl = "https://$lang.wikisource.org/wiki/$page", note = "text transcris, fără paginația originală",
            )
            b.directUrls.add("https://ws-export.wmcloud.org/?lang=$lang&page=$page&format=epub")
            books.add(b)
        }
        return books
    }

    // ------------------------------------------------------------------ toate linkurile unei cărți
    class BookLinks {
        val urls = mutableListOf<String>()
        val browserPages = mutableListOf<String>()
        val notes = mutableListOf<String>()
    }

    /** Adună linkurile de descărcare de la toate sursele, în paralel. Ordinea finală o decide DownloadManager. */
    suspend fun resolveAll(book: Book): BookLinks = coroutineScope {
        val res = BookLinks()
        res.urls.addAll(book.directUrls)
        if (!book.hasMd5) {
            if (book.source == ARCHIVE) {
                val ia = safe { archiveLinks(book) }
                if (ia != null) res.urls.addAll(ia)
                res.notes.add("archive.org: " + (ia?.let { "${it.size} fișiere" } ?: "eroare"))
            }
            if (book.source == "Randombook") safe { randombookLinks(book.id) }?.let { res.urls.addAll(it) }
            book.infoUrl?.let { res.browserPages.add(it) }
            res.browserPages.addAll(browserPagesFor(book))
            return@coroutineScope res
        }
        val lg = async { safe { LibGen.allDownloadLinks(book) } }
        val rb = async { safe { randombookLinks(book.id) } }
        val aa = async { safe { annaLinks(book.id) } }
        val dyn = async { safe { dynamicMirrorLinks(book.id) } }
        val lgr = lg.await(); val rbr = rb.await(); val aar = aa.await(); val dynr = dyn.await()
        lgr?.forEach { l -> l.all().forEach { if (it !in res.urls) res.urls.add(it) } }
        res.notes.add("LibGen: " + (lgr?.let { "${it.size} oglinzi cu linkuri" } ?: "eroare"))
        rbr?.forEach { if (it !in res.urls) res.urls.add(it) }
        res.notes.add("Randombook: " + (rbr?.let { "${it.size} linkuri" } ?: "eroare"))
        aar?.forEach { if (it !in res.urls) res.urls.add(it) }
        res.notes.add("Anna's Archive: " + if (aar.isNullOrEmpty()) "indisponibil fără browser" else "${aar.size} linkuri")
        if (!dynr.isNullOrEmpty()) {
            dynr.forEach { if (it !in res.urls) res.urls.add(it) }
            res.notes.add("Oglinzi noi (open-slum): ${dynr.size} linkuri")
        }
        res.browserPages.addAll(browserPagesFor(book))
        res
    }

    /** Paginile cărții pe toate serviciile, pentru descărcare manuală din browser. */
    fun browserPagesFor(book: Book): List<String> {
        val pages = mutableListOf<String>()
        if (book.source == ARCHIVE && book.id.startsWith("ia:")) pages.add("https://archive.org/details/" + book.id.substring(3))
        book.infoUrl?.let { if (it !in pages) pages.add(it) }
        if (book.hasMd5) {
            pages.add("https://" + (if (book.source == "LibGen" && book.mirror != null) book.mirror else Mirrors.orderedLibGen().first()) + "/ads.php?md5=" + book.id)
            pages.add("https://" + Mirrors.orderedAnna().first() + "/md5/" + book.id)
            pages.add("https://" + Mirrors.orderedRandombook().first() + "/book/" + book.id)
            Mirrors.orderedDynamic().filter { Mirrors.statusOf(it) != "DOWN" }.take(2).forEach {
                pages.add("https://$it/md5/${book.id}")
            }
        }
        val q = Http.enc((book.title + " " + (book.authors.firstOrNull() ?: "")).trim())
        pages.add("https://" + Mirrors.orderedZLib().first() + "/s/" + q)
        Mirrors.orderedLiber3().firstOrNull { Mirrors.statusOf(it) != "DOWN" }?.let { pages.add("https://$it/#/search?q=$q") }
        return pages
    }

    // ------------------------------------------------------------------ un DOI care nu e pe Sci-Hub
    private fun mainTitle(t: String?) = (t ?: "").replace(Regex("\\s*(?:[:—–]|\\s-\\s).*$"), "").trim()

    /** Fișierele aceleiași lucrări în LibGen, Randombook și Anna's Archive (titlu aproape identic, același autor). */
    suspend fun findByTitle(title: String, authors: List<String>): List<Book> = coroutineScope {
        val main = mainTitle(title)
        val want = TextMatch.tokens(main)
        if (want.isEmpty()) return@coroutineScope emptyList()
        val surnameRaw = authors.firstOrNull()?.let { TextMatch.surname(it) } ?: ""
        val surname = TextMatch.fold(surnameRaw)
        val q = "$main $surnameRaw".trim()
        val lg = async { safe { LibGen.search(main, "t", "l", 50) } }
        val rb = async { safe { searchRandombook(q, "l") } }
        val aa = async { safe { searchAnna(q) } }
        val res = mutableListOf<Book>()
        for (list in listOf(lg.await(), rb.await(), aa.await())) {
            for (b in list ?: continue) {
                if (!b.hasMd5 && b.source != "Randombook") continue
                val bt = TextMatch.fold(mainTitle(b.title))
                val have = TextMatch.tokens(bt)
                val a1 = want.count { TextMatch.hasTerm(bt, it) }
                val a2 = have.count { TextMatch.hasTerm(TextMatch.fold(main), it) }
                if (a1 < want.size || a2 < have.size - 1) continue
                if (surname.isNotEmpty() && b.authors.isNotEmpty() && !TextMatch.hasTerm(TextMatch.fold(b.authorsText), surname)) continue
                if (res.none { it.hasMd5 && b.hasMd5 && it.id.equals(b.id, true) }) res.add(b)
            }
        }
        res.sortedWith(compareBy({ if (it.fileType.equals("pdf", true)) 0 else 1 }, { if (it.hasMd5) 0 else 1 }))
    }

    // ------------------------------------------------------------------ alte fișiere ale aceleiași cărți
    private fun surnameOf(b: Book): String =
        TextMatch.norm(b.authors.firstOrNull() ?: "").split(' ').filter { it.length > 1 }.maxByOrNull { it.length } ?: ""

    /** Fișiere din aceleași rezultate care sunt aceeași carte; se folosesc doar dacă fișierul cerut nu se poate descărca. */
    fun equivalents(book: Book, pool: List<Book>): List<Book> {
        val t = TextMatch.norm(book.title)
        val a = surnameOf(book)
        if (t.length < 3) return emptyList()
        return pool.filter { it !== book && it.id != book.id && it.access == BookAccess.FILE && TextMatch.norm(it.title) == t && (a.isEmpty() || TextMatch.norm(it.authorsText).contains(a)) }
            .sortedWith(compareBy({ if (it.fileType.equals(book.fileType, true)) 0 else 1 }, { if (it.source == "LibGen") 0 else 1 }))
            .take(4)
    }
}

/** Căutarea de cărți în sursele alese, în paralel; rezultatele se amestecă (cele mai relevante din fiecare sursă sus). */
object BookSearch {
    val ALL_SOURCES = listOf("LibGen", "Memory of the World", "Randombook", "Anna's Archive", "Internet Archive", "Gutenberg", "Open Library", "Wikisource", "Google Books")
    /** Implicit toate sursele, ca pe Windows („toate (9)”). */
    val DEFAULT_SOURCES = ALL_SOURCES.toSet()
    /** Setul implicit vechi (până la 1.1.0): cine nu l-a schimbat primește acum toate sursele. */
    val OLD_DEFAULT_SOURCES = setOf("LibGen", "Memory of the World", "Randombook", "Internet Archive", "Gutenberg", "Open Library")

    class Outcome(val books: List<Book>, val errors: List<String>, val counts: Map<String, Int>)

    /** count = câte rezultate cer de la fiecare sursă (25, 50, 100); wsLangs = limbile Wikisource (cele alese la căutarea tematică). */
    suspend fun search(query: String, column: String, topics: String, sources: Set<String>, count: Int = 50, wsLangs: List<String> = listOf("ro", "en"),
                       onPartial: (List<Book>) -> Unit): Outcome = coroutineScope {
        val q = query.trim()
        val lists = java.util.concurrent.ConcurrentHashMap<String, List<Book>>()
        val errors = java.util.Collections.synchronizedList(mutableListOf<String>())
        val field = if (column.contains(',')) "q" else column
        val jobs = buildList<Pair<String, suspend () -> List<Book>>> {
            if ("LibGen" in sources) add("LibGen" to { LibGen.search(q, column, topics, if (count <= 25) 25 else if (count <= 50) 50 else 100) })
            if ("Memory of the World" in sources) add("Memory of the World" to { Sources.searchMotw(q, column) })
            if ("Randombook" in sources) add("Randombook" to { Sources.searchRandombook(q, topics) })
            if ("Anna's Archive" in sources) add("Anna's Archive" to { Sources.searchAnna(q) })
            if ("Internet Archive" in sources) add("Internet Archive" to { Sources.searchArchive(q, column, count) })
            if ("Gutenberg" in sources) add("Gutenberg" to { Sources.gutenberg(q, column) })
            if ("Open Library" in sources) add("Open Library" to { Sources.openLibrary(q, column, minOf(count, 40)) })
            if ("Wikisource" in sources && (field == "t" || field == "q")) add("Wikisource" to { wikisourceAll(q, field == "t", wsLangs) })
            if ("Google Books" in sources) {
                val gq = when (field) { "t" -> "intitle:$q"; "a" -> "inauthor:$q"; "i" -> "isbn:$q"; "p" -> "inpublisher:$q"; else -> q }
                add("Google Books" to { Discovery.googleBooks(gq, null, minOf(count, 40)) })
            }
        }
        val order = jobs.map { it.first }
        jobs.map { (name, f) ->
            async {
                try {
                    lists[name] = Relevance.rank(f().take(if (name == "Gutenberg") count * 2 else count), q, field)
                    onPartial(Relevance.rank(Relevance.interleave(order.mapNotNull { lists[it] }), q, field))
                } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                    errors.add(name + ": " + (e.message ?: "eroare"))
                }
            }
        }.awaitAll()
        // ca pe Windows (BookSearch.SearchAll): alternare între surse, apoi doar rezultatele potrivite câmpului căutat,
        // cele mai potrivite sus; gruparea pe rânduri (Relevance.group) o face pagina
        Outcome(Relevance.rank(Relevance.interleave(order.mapNotNull { lists[it] }), q, field), errors.toList(), order.filter { lists.containsKey(it) }.associateWith { lists[it]!!.size })
    }

    /** Wikisource în limbile alese (cel mult trei), plus engleza; doar operele care au toate cuvintele căutate în titlu. */
    private suspend fun wikisourceAll(q: String, titleOnly: Boolean, langs: List<String>): List<Book> = coroutineScope {
        val ls = langs.filter { it.length == 2 && it != "la" }.take(3).toMutableList()
        if ("en" !in ls) ls.add("en")
        val res = ls.map { l -> async { safe { Sources.wikisource(q, l, titleOnly, 6) } } }.awaitAll().filterNotNull()
        if (res.isEmpty()) throw Exception("Wikisource nu răspunde")
        val tok = TextMatch.tokens(q)
        res.flatten().filter { b -> tok.isEmpty() || tok.all { TextMatch.fold(b.title).contains(it) } }
    }

    /** Alternare între surse: primele rezultate ale fiecăreia apar sus; aceeași carte (MD5) o singură dată. */
    fun merge(lists: List<List<Book>>): List<Book> {
        val res = mutableListOf<Book>()
        val seen = HashSet<String>()
        val longest = lists.maxOfOrNull { it.size } ?: 0
        for (i in 0 until longest) for (l in lists) {
            if (i >= l.size) continue
            val b = l[i]
            val k = if (b.hasMd5) "md5:" + b.id else b.key
            if (seen.add(k)) res.add(b)
        }
        // pe telefon, întâi ce se poate descărca; fișele de catalog la urmă (ordinea din fiecare grup rămâne)
        return res.sortedBy {
            when (it.access) { BookAccess.FILE -> 0; BookAccess.FREE -> 1; BookAccess.BORROW -> 2; else -> 3 }
        }
    }
}
