package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull

/** O lucrare din bibliografia unui autor: o carte (cu toate edițiile/traducerile) sau un articol (din toate indexurile). */
class Work(
    var title: String = "",
    var isArticle: Boolean = false,
    var authors: List<String> = emptyList(),
    var year: Int? = null,
    var maxYear: Int? = null,
    var book: Book? = null,
    val books: MutableList<Book> = mutableListOf(),
    val articles: MutableList<Article> = mutableListOf(),
    val alternateTitles: MutableList<String> = mutableListOf(),
    val languages: MutableList<String> = mutableListOf(),
    val formats: MutableList<String> = mutableListOf(),
    val sources: MutableList<String> = mutableListOf(),
    var copies: Int = 1,
    var venue: String = "",
    var doi: String = "",
    var isbn: String = "",
    var abstractText: String = "",
) {
    val downloadable: Boolean
        get() = if (isArticle) articles.any { it.oaUrl != null || it.doi.isNotEmpty() }
        else books.any { it.access == BookAccess.FILE }
}

/**
 * Bibliografia unui autor: toate cărțile (aceleași 9 surse ca la Cărți) și articolele lui (Crossref, OpenAlex,
 * CORE, DOAJ), grupate pe lucrări, inclusiv traducerile aceleiași lucrări în alte limbi (port 1-to-1 al Bibliography.cs).
 */
object Bibliography {
    val BOOK_SOURCES = BookSearch.ALL_SOURCES.toSet()
    const val BOOK_COUNT = 100
    const val ARTICLE_ROWS = 50

    class Run(
        val works: List<Work>,
        val books: Int,
        val articles: Int,
        val errors: List<String>,
        val booksDone: Boolean,
        val articlesDone: Boolean,
        val correctedAuthor: String = "",
    )

    suspend fun collect(
        author: String,
        books: Boolean,
        articles: Boolean,
        wsLangs: List<String>,
        allowCorrection: Boolean = true,
        onProgress: (Run) -> Unit,
    ): Run = coroutineScope {
        var queryAuthor = author.trim()
        var corrected = ""
        if (allowCorrection && Relevance.words(queryAuthor).size >= 2) {
            val sugg = withTimeoutOrNull(3000L) { safe { Spelling.suggest(queryAuthor) } }
            if (!sugg.isNullOrEmpty() && closeAuthorSpelling(queryAuthor, sugg)) {
                corrected = sugg
                queryAuthor = sugg
            }
        }

        val errors = java.util.Collections.synchronizedList(mutableListOf<String>())
        val lock = Any()
        var bookList: List<Book> = emptyList()
        var artList: List<Article> = emptyList()
        var booksDone = !books
        var articlesDone = !articles
        fun snapshot(): Run = synchronized(lock) {
            val w = build(bookList, artList, queryAuthor)
            Run(w, w.count { !it.isArticle }, w.count { it.isArticle }, errors.toList(), booksDone, articlesDone, corrected)
        }
        val jobs = listOfNotNull(
            if (books) async {
                try {
                    val out = BookSearch.search(queryAuthor, "a", LibGen.ALL_TOPICS, BOOK_SOURCES, BOOK_COUNT, wsLangs) { part ->
                        synchronized(lock) { bookList = part }
                        onProgress(snapshot())
                    }
                    synchronized(lock) { bookList = out.books; errors.addAll(out.errors) }
                } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                    errors.add("cărți: " + (e.message ?: e.javaClass.simpleName))
                }
                synchronized(lock) { booksDone = true }
                onProgress(snapshot())
            } else null,
            if (articles) async {
                val list = articlesOf(queryAuthor, errors)
                synchronized(lock) { artList = list; articlesDone = true }
                onProgress(snapshot())
            } else null,
        )
        jobs.awaitAll()
        val finalWorks = buildAsync(bookList, artList, queryAuthor)
        Run(finalWorks, finalWorks.count { !it.isArticle }, finalWorks.count { it.isArticle }, errors.toList(), booksDone, articlesDone, corrected)
    }

    private fun closeAuthorSpelling(a: String, b: String): Boolean {
        val wa = Relevance.words(a); val wb = Relevance.words(b)
        if (wa.size != wb.size || wa.isEmpty()) return false
        var diffs = 0
        for (i in wa.indices) {
            val d = levenshtein(wa[i], wb[i])
            if (d > 2) return false
            diffs += d
        }
        return diffs in 1..3
    }

    private suspend fun articlesOf(author: String, errors: MutableList<String>): List<Article> = coroutineScope {
        val names = listOf("Crossref", "OpenAlex", "CORE", "DOAJ")
        val lists = names.map { name ->
            async {
                try {
                    withTimeout(if (name == "Crossref") 50_000L else 25_000L) {
                        when (name) {
                            "Crossref" -> ArticleSearch.crossref(author, 2, ARTICLE_ROWS)
                            "OpenAlex" -> ArticleSearch.openAlex(author, 2, ARTICLE_ROWS)
                            "CORE" -> ArticleSearch.core(author, 2, ARTICLE_ROWS - 10)
                            else -> ArticleSearch.doaj(author, 2, ARTICLE_ROWS - 10)
                        }
                    }
                } catch (_: kotlinx.coroutines.TimeoutCancellationException) { errors.add("$name: timp expirat"); null
                } catch (e: kotlinx.coroutines.CancellationException) { throw e
                } catch (e: Exception) { errors.add(name + ": " + (e.message ?: e.javaClass.simpleName)); null }
            }
        }.awaitAll().filterNotNull()
        Relevance.rankArticles(mergeArticles(lists), author, 2)
    }

    fun mergeArticles(lists: List<List<Article>>): List<Article> {
        val res = mutableListOf<Article>()
        val longest = lists.maxOfOrNull { it.size } ?: 0
        for (i in 0 until longest) for (l in lists) if (i < l.size) res.add(l[i])
        res.forEachIndexed { i, a -> a.rank = i }
        return res
    }

    // ------------------------------------------------------------------ curățare titluri și grupare între limbi

    private val stopWords = setOf(
        "a", "an", "the", "of", "and", "or", "in", "on", "to", "for", "with", "by", "at", "from", "into", "as",
        "de", "la", "si", "din", "cu", "pe", "un", "o", "al", "ale", "ai", "lui", "despre", "pentru", "sau", "prin", "ca", "ce", "sa",
        "le", "les", "des", "du", "et", "en", "une", "pour", "sur", "dans", "par", "avec",
        "der", "die", "das", "ein", "eine", "und", "von", "zu", "im", "mit", "uber",
        "il", "lo", "gli", "di", "della", "del", "e", "nel", "nella", "sul", "con",
        "el", "los", "las", "y", "sobre", "para", "por", "uma", "dos", "das", "os", "as"
    )

    private val genericAcademicWords = setOf(
        "media", "history", "philosophy", "essay", "essays", "study", "studies", "introduction",
        "selected", "works", "work", "complete", "collected", "volume", "book", "theory", "new",
        "science", "art", "culture", "society", "modern", "world", "life", "man", "men"
    )

    private val enSynonyms = mapOf(
        "human" to "man", "mankind" to "man", "men" to "man", "humankind" to "man", "people" to "man",
        "medium" to "media", "means" to "media",
        "understanding" to "understand", "comprehend" to "understand", "comprehension" to "understand", "comprehending" to "understand",
        "law" to "law", "laws" to "law",
        "galaxia" to "galaxy", "gutemberg" to "gutenberg",
        "myth" to "myth", "myths" to "myth",
        "sacred" to "sacred", "holy" to "sacred",
        "profane" to "profane", "secular" to "profane",
        "extension" to "extension", "extensions" to "extension", "prolongation" to "extension", "prolongations" to "extension",
        "technological" to "technology",
        "massage" to "massage", "message" to "massage",
    )

    fun cleanTitle(raw: String?): String {
        var t = (raw ?: "").trim()
        if (t.isEmpty()) return ""
        t = t.replace(Regex("\\s*/\\s*(?:by|de|von|par|di)\\b[^/]*$", RegexOption.IGNORE_CASE), "")
        t = t.replace(Regex("\\s*\\[(?:excerpts?|electronic resource|microform|text|resurs[aă] electronic[aă])\\]\\s*", RegexOption.IGNORE_CASE), " ")
        t = t.replace(Regex("\\s*/\\s*$"), "")
        t = t.replace(Regex("\\.\\s*:\\s*"), ": ")
        t = t.replace(Regex("\\s*:\\s*"), ": ")
        return t.replace(Regex("\\s+"), " ").trim().trimEnd('.', ',', ';', '/').trim()
    }

    fun mainTitleLoose(t: String?): String {
        val s = cleanTitle(t)
        val m = Regex("^(.+?)(?:\\s*[:;—–]\\s*|\\s+-\\s|\\s*\\(|\\s*\\[|\\s*/\\s)").find(s)
        return (if (m != null && m.groupValues[1].trim().length >= 2) m.groupValues[1] else s).trim()
    }

    private fun volumeTag(t: String?): String {
        val m = Regex("\\b(?:vol(?:ume)?|tom(?:e|ul)?|part(?:ea)?|book|band|cartea?)\\s*\\.?\\s*(\\d+|i{1,3}|iv|v|vi{0,3}|ix|x)\\b")
            .find(Relevance.fold(t ?: "")) ?: return ""
        return when (val v = m.groupValues[1]) {
            "i" -> "1"; "ii" -> "2"; "iii" -> "3"; "iv" -> "4"; "v" -> "5"
            "vi" -> "6"; "vii" -> "7"; "viii" -> "8"; "ix" -> "9"; "x" -> "10"
            else -> v
        }
    }

    private fun derivativeTag(t: String?): String {
        val f = Relevance.fold(t ?: "")
        if (Regex("\\b(interview|intervista|entretien|interviu|gesprach)\\b").containsMatchIn(f)) return "interview"
        if (Regex("\\b(book review|review of|recenzie|compte rendu|rezension)\\b").containsMatchIn(f)) return "review"
        if (Regex("\\b(preface to|foreword to|introduction to|prefata|introducere la|commentary on)\\b").containsMatchIn(f)) return "intro"
        return ""
    }

    private fun contentWords(text: String, canonicalEn: Boolean): List<String> {
        val raw = Relevance.words(text)
        val res = mutableListOf<String>()
        for (w0 in raw) {
            if (w0.length <= 1 && !w0[0].isDigit()) continue
            if (w0 in stopWords) continue
            var w = w0
            if (canonicalEn) {
                w = enSynonyms[w] ?: if (w.length >= 5 && w.endsWith("s") && !w.endsWith("ss") && !w.endsWith("us") && !w.endsWith("is")) w.dropLast(1) else w
            }
            if (w !in res) res.add(w)
        }
        return if (res.isNotEmpty()) res else raw
    }

    private fun levenshtein(a: String, b: String): Int {
        val n = a.length; val m = b.length
        if (n == 0) return m
        if (m == 0) return n
        val d = IntArray(m + 1) { it }
        for (i in 1..n) {
            var prev = d[0]
            d[0] = i
            for (j in 1..m) {
                val cur = d[j]
                val cost = if (a[i - 1] == b[j - 1]) 0 else 1
                d[j] = minOf(d[j] + 1, d[j - 1] + 1, prev + cost)
                prev = cur
            }
        }
        return d[m]
    }

    private fun wordFuzzyMatch(a: String, b: String): Boolean {
        if (a == b) return true
        if (a.length >= 5 && b.length >= 5 && levenshtein(a, b) <= 1) return true
        return Relevance.wordMatch(a, b)
    }

    private fun diceFuzzy(a: List<String>, b: List<String>): Double {
        if (a.isEmpty() || b.isEmpty()) return 0.0
        var matches = 0
        val used = BooleanArray(b.size)
        for (x in a) {
            for (j in b.indices) {
                if (!used[j] && wordFuzzyMatch(x, b[j])) { used[j] = true; matches++; break }
            }
        }
        return (2.0 * matches) / (a.size + b.size)
    }

    private fun sameLanguageTitlesMatch(t1: String, t2: String): Boolean {
        val w1 = contentWords(mainTitleLoose(t1), false)
        val w2 = contentWords(mainTitleLoose(t2), false)
        if (w1.isEmpty() || w2.isEmpty()) return false
        if (w1.size == 1 && w2.size == 1) return w1[0].length >= 5 && w2[0].length >= 5 && wordFuzzyMatch(w1[0], w2[0])
        val d = diceFuzzy(w1, w2)
        if (d >= 0.80 && minOf(w1.size, w2.size) >= 2) return true
        val f1 = contentWords(cleanTitle(t1), false)
        val f2 = contentWords(cleanTitle(t2), false)
        return minOf(f1.size, f2.size) >= 3 && diceFuzzy(f1, f2) >= 0.85
    }

    private fun crossLanguageTitlesMatch(en1: String, en2: String): Boolean {
        val mw1 = contentWords(mainTitleLoose(en1), true)
        val mw2 = contentWords(mainTitleLoose(en2), true)
        if (mw1.isEmpty() || mw2.isEmpty()) return false
        if (mw1.size == 1 && mw2.size == 1) return mw1[0].length >= 6 && mw2[0].length >= 6 && wordFuzzyMatch(mw1[0], mw2[0])
        if (minOf(mw1.size, mw2.size) >= 2 && diceFuzzy(mw1, mw2) >= 0.72) return true

        val fw1 = contentWords(cleanTitle(en1), true)
        val fw2 = contentWords(cleanTitle(en2), true)
        var shared = 0
        var hasSpecific = false
        val used = BooleanArray(fw2.size)
        for (x in fw1) {
            for (j in fw2.indices) {
                if (!used[j] && wordFuzzyMatch(x, fw2[j])) {
                    used[j] = true; shared++
                    if (x.length >= 6 && x !in genericAcademicWords) hasSpecific = true
                    break
                }
            }
        }
        val minLen = minOf(fw1.size, fw2.size)
        return shared >= 2 && hasSpecific && minLen > 0 && (shared.toDouble() / minLen) >= 0.50
    }

    private class ItemRec(
        val book: Book? = null,
        val article: Article? = null,
        val rawTitle: String,
        val cleanedTitle: String,
        val vol: String,
        val deriv: String,
        val doi: String,
        val workId: String,
        val isbns: List<String>,
        val rawLang: String,
        val year: Int?,
        val isBookLike: Boolean,
        val order: Int,
        var enTitle: String = "",
        var detectedLang: String = "",
    )

    private fun isBookLikeArticle(a: Article): Boolean {
        val dt = a.docType.lowercase()
        if (dt.contains("book") || dt.contains("monograph")) return true
        if (a.source == "CORE") {
            val v = a.venue.lowercase()
            if (a.title.contains("/") || a.title.contains(" :") || v.contains("press") || v.contains("ediciones") || v.contains("editions") || v.contains("university") || v.contains("biblio"))
                return true
        }
        return false
    }

    private fun normalizeIsbns(raw: List<String>): List<String> {
        val out = mutableListOf<String>()
        for (s in raw) {
            val d = s.replace(Regex("[^0-9Xx]"), "").uppercase()
            if (d.length == 10 || d.length == 13) {
                if (d !in out) out.add(d)
                val core = if (d.length == 13 && d.startsWith("978")) d.substring(3, 12) else if (d.length == 10) d.substring(0, 9) else ""
                if (core.isNotEmpty() && core !in out) out.add(core)
            }
        }
        return out
    }

    private fun collectItems(books: List<Book>, articles: List<Article>, author: String): List<ItemRec> {
        val items = mutableListOf<ItemRec>()
        var ord = 0
        val flatBooks = mutableListOf<Book>()
        val seenBook = HashSet<String>()
        for (b0 in Relevance.rank(books, author, "a")) {
            val vs = b0.variants ?: listOf(b0)
            for (v in vs) if (seenBook.add("${v.source.lowercase()}|${v.id.lowercase()}")) flatBooks.add(v)
        }
        for (b in flatBooks) {
            val doi = if (b.id.startsWith("doi:", true)) b.id.substring(4) else ""
            val isbns = buildList { if (b.isbn.isNotEmpty()) add(b.isbn); addAll(b.isbns) }
            items.add(ItemRec(
                book = b, rawTitle = b.title, cleanedTitle = cleanTitle(b.title),
                vol = volumeTag(b.title), deriv = derivativeTag(b.title),
                doi = doi, workId = b.workId, isbns = normalizeIsbns(isbns),
                rawLang = b.language, year = b.year?.takeIf { it > 0 }, isBookLike = true, order = ord++,
            ))
        }
        for (a in articles) {
            items.add(ItemRec(
                article = a, rawTitle = a.title, cleanedTitle = cleanTitle(a.title),
                vol = volumeTag(a.title), deriv = derivativeTag(a.title),
                doi = a.doi, workId = "", isbns = emptyList(),
                rawLang = a.language, year = a.year?.takeIf { it > 0 }, isBookLike = isBookLikeArticle(a), order = ord++,
            ))
        }
        return items
    }

    private fun clusterSameLanguage(items: List<ItemRec>): MutableList<MutableList<ItemRec>> {
        val groups = mutableListOf<MutableList<ItemRec>>()
        val byDoi = HashMap<String, MutableList<ItemRec>>()
        val byWorkId = HashMap<String, MutableList<ItemRec>>()
        val byIsbn = HashMap<String, MutableList<ItemRec>>()

        for (it in items) {
            var g: MutableList<ItemRec>? = if (it.doi.isNotEmpty()) byDoi[it.doi.lowercase()] else null
            if (g == null && it.workId.isNotEmpty()) g = byWorkId[it.workId.lowercase()]
            if (g == null) for (isbn in it.isbns) { g = byIsbn[isbn.lowercase()]; if (g != null) break }
            if (g == null && it.cleanedTitle.isNotEmpty()) {
                for (cand in groups) {
                    val rep = cand[0]
                    if (rep.vol != it.vol || rep.deriv != it.deriv) continue
                    if (cand.any { x -> sameLanguageTitlesMatch(x.cleanedTitle, it.cleanedTitle) }) { g = cand; break }
                }
            }
            if (g == null) { g = mutableListOf(); groups.add(g) }
            g.add(it)
            if (it.doi.isNotEmpty()) byDoi.putIfAbsent(it.doi.lowercase(), g)
            if (it.workId.isNotEmpty()) byWorkId.putIfAbsent(it.workId.lowercase(), g)
            for (isbn in it.isbns) byIsbn.putIfAbsent(isbn.lowercase(), g)
        }
        return groups
    }

    fun build(books: List<Book>, articles: List<Article>, author: String): List<Work> =
        finalizeWorks(clusterSameLanguage(collectItems(books, articles, author)))

    suspend fun buildAsync(books: List<Book>, articles: List<Article>, author: String): List<Work> {
        val items = collectItems(books, articles, author)
        val groups = clusterSameLanguage(items)

        val toTranslate = mutableListOf<String>()
        for (g in groups) {
            val rep = pickCleanestItem(g)
            val title = rep.cleanedTitle
            if (title.isEmpty()) continue
            val codes = Languages.codes(rep.rawLang)
            val guess = TopicFilter.guess(title)
            val isEnglish = (codes.size == 1 && codes[0] == "en") || (codes.isEmpty() && guess == "en")
            if (!isEnglish) toTranslate.add(title)
        }
        if (toTranslate.isNotEmpty()) {
            val tr = Translator.batchToEn(toTranslate)
            for (g in groups) {
                val rep = pickCleanestItem(g)
                tr[rep.cleanedTitle]?.let { (en, lang) ->
                    for (it in g) {
                        if (it.enTitle.isEmpty()) it.enTitle = en
                        if (it.detectedLang.isEmpty() && lang.isNotEmpty()) it.detectedLang = lang
                    }
                }
            }
        }
        for (g in groups) for (it in g) if (it.enTitle.isEmpty()) it.enTitle = it.cleanedTitle

        val merged = mutableListOf<MutableList<ItemRec>>()
        for (g in groups) {
            val rep = pickCleanestItem(g)
            var target: MutableList<ItemRec>? = null
            for (m in merged) {
                val mrep = pickCleanestItem(m)
                if (mrep.vol != rep.vol || mrep.deriv != rep.deriv) continue
                if (crossLanguageTitlesMatch(mrep.enTitle, rep.enTitle)) { target = m; break }
            }
            if (target == null) merged.add(g) else target.addAll(g)
        }
        return finalizeWorks(merged)
    }

    private fun pickCleanestItem(g: List<ItemRec>): ItemRec =
        g.maxBy { scoreTitleCandidate(it, g.mapNotNull { y -> y.year }.minOrNull() ?: 9999, "") }

    private fun firstLangCode(it: ItemRec): String =
        Languages.codes(it.rawLang).firstOrNull() ?: it.detectedLang.ifEmpty { TopicFilter.guess(it.cleanedTitle) ?: "" }

    private fun scoreTitleCandidate(it: ItemRec, earliestYear: Int, dominantLang: String): Int {
        var s = 0
        if (it.book != null) s += 40 else if (it.isBookLike) s += 15
        if (it.year != null && earliestYear < 9999 && kotlin.math.abs(it.year - earliestYear) <= 2) s += 25
        val lang = firstLangCode(it)
        if (dominantLang.isNotEmpty() && lang == dominantLang) s += 20
        when (lang) {
            "ro" -> s += 15
            "en" -> s += 12
            "fr", "de", "it", "es" -> s += 5
        }
        val raw = it.rawTitle
        val fold = Relevance.fold(raw)
        if (fold.contains("[excerpt") || fold.contains("traduc") || fold.contains("translat")) s -= 25
        if (raw.endsWith("/")) s -= 15
        if (raw.length > 110) s -= 15
        if (raw.length >= 8 && raw == raw.uppercase()) s -= 20
        if (it.book?.access == BookAccess.FILE) s += 8
        return s
    }

    private fun finalizeWorks(groups: List<List<ItemRec>>): List<Work> {
        val langCounts = HashMap<String, Int>()
        for (g in groups) {
            val early = g.minBy { it.year ?: 9999 }
            val lc = firstLangCode(early)
            if (lc.isNotEmpty()) langCounts[lc] = (langCounts[lc] ?: 0) + 1
        }
        val dominantLang = langCounts.maxByOrNull { it.value }?.key ?: ""

        val works = mutableListOf<Work>()
        for (g in groups) {
            val earliest = g.mapNotNull { it.year }.minOrNull() ?: 9999
            val canonical = g.maxBy { scoreTitleCandidate(it, earliest, dominantLang) }
            val rawBooks = g.mapNotNull { it.book }
            val orderedBooks = rawBooks.withIndex()
                .sortedWith(compareBy<IndexedValue<Book>> { Relevance.accessTier(it.value.access) }.thenBy { it.index })
                .map { it.value }
            val articles = g.mapNotNull { it.article }
            val repBook = orderedBooks.firstOrNull()?.copy()?.also { if (orderedBooks.size > 1) it.variants = orderedBooks }
            val anyBook = orderedBooks.isNotEmpty() || g.any { it.isBookLike }

            val w = Work(
                title = canonical.cleanedTitle.ifEmpty { canonical.rawTitle },
                isArticle = !anyBook,
                book = repBook,
                copies = orderedBooks.size + articles.size,
            )
            w.books.addAll(orderedBooks)
            w.articles.addAll(articles)

            val years = g.mapNotNull { it.year }
            if (years.isNotEmpty()) {
                w.year = years.min()
                val maxY = years.max()
                if (maxY > w.year!!) w.maxYear = maxY
            }
            w.authors = (orderedBooks.firstOrNull { it.authors.isNotEmpty() }?.authors
                ?: articles.firstOrNull { it.authors.isNotEmpty() }?.authors ?: emptyList()).toList()

            val seenAlt = HashSet<String>()
            seenAlt.add(Relevance.fold(w.title))
            for (it in g) {
                val rawL = it.rawLang.ifBlank { it.detectedLang }
                val disp = Languages.displayFor(rawL, it.cleanedTitle)
                disp.split(", ").filter { it.isNotEmpty() }.forEach { if (it !in w.languages) w.languages.add(it) }

                if (it.book != null) {
                    val f = formatOf(it.book)
                    if (f.isNotEmpty() && f !in w.formats) w.formats.add(f)
                    val src = if (it.book.source == "Web") (it.book.mirror ?: "Web") else it.book.source
                    if (src.isNotEmpty() && src !in w.sources) w.sources.add(src)
                    if (w.venue.isEmpty() && it.book.publisher.isNotEmpty()) w.venue = it.book.publisher
                    if (w.isbn.isEmpty() && it.book.isbn.isNotEmpty()) w.isbn = it.book.isbn
                } else if (it.article != null) {
                    val a = it.article
                    val f = if (a.oaUrl != null) "pdf" else if (a.doi.isNotEmpty()) "doi" else "pagină"
                    if (f !in w.formats) w.formats.add(f)
                    if (a.source.isNotEmpty() && a.source !in w.sources) w.sources.add(a.source)
                    if (w.venue.isEmpty() && a.venue.isNotEmpty()) w.venue = a.venue
                    if (w.doi.isEmpty() && a.doi.isNotEmpty()) w.doi = a.doi
                    if (w.abstractText.isEmpty() && a.abstract.isNotEmpty()) w.abstractText = a.abstract
                }

                val alt = it.cleanedTitle
                val altFold = Relevance.fold(alt)
                if (alt.isNotEmpty() && seenAlt.add(altFold)) {
                    val tag = if (disp.isNotEmpty()) " ($disp)" else ""
                    w.alternateTitles.add(alt + tag)
                }
            }

            if (w.isArticle) {
                if ("pdf" in w.formats) w.formats.retainAll(listOf("pdf"))
                else if ("doi" in w.formats) w.formats.remove("pagină")
            } else {
                val nonFile = setOf("fișă", "pagină", "doi", "online", "împrumut", "previzualizare")
                if (w.formats.any { it !in nonFile }) w.formats.removeAll(listOf("pagină", "doi"))
            }
            works.add(w)
        }

        return works.withIndex()
            .sortedWith(compareBy<IndexedValue<Work>> { if (it.value.year != null) 0 else 1 }.thenByDescending { it.value.year ?: 0 }.thenBy { it.index })
            .map { it.value }
    }

    fun formatOf(v: Book): String = when {
        v.access == BookAccess.FILE && v.fileType.isNotEmpty() -> v.fileType.lowercase()
        v.access == BookAccess.PREVIEW -> "previzualizare"
        v.access == BookAccess.CATALOG -> "fișă"
        v.access == BookAccess.BORROW -> "împrumut"
        else -> "online"
    }
}
