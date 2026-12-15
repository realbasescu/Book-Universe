package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.withTimeout

/** O lucrare din bibliografia unui autor: o carte (cu toate exemplarele găsite) sau un articol (din toate indexurile). */
class Work(
    var title: String = "",
    val isArticle: Boolean = false,
    var authors: List<String> = emptyList(),
    var year: Int? = null,
    var book: Book? = null,                                  // cartea (rândul grupat, cu variants)
    val articles: MutableList<Article> = mutableListOf(),    // același articol din mai multe indexuri
    val languages: MutableList<String> = mutableListOf(),
    val formats: MutableList<String> = mutableListOf(),
    val sources: MutableList<String> = mutableListOf(),
    var copies: Int = 1,
    var venue: String = "",
) {
    val downloadable: Boolean
        get() = if (isArticle) articles.any { it.oaUrl != null || it.doi.isNotEmpty() }
        else (book?.variants ?: listOfNotNull(book)).any { it.access == BookAccess.FILE }
}

/**
 * Bibliografia unui autor: toate cărțile (aceleași 9 surse ca la Cărți, după autor) și articolele lui (Crossref, OpenAlex,
 * CORE, DOAJ, după autor), doar cele în care el chiar e autor (Relevance.authorMatch: prenumele trebuie să se potrivească,
 * inițiala e acceptată), grupate pe lucrări. Aceeași logică ca în versiunea pentru Windows (Bibliography.cs).
 */
object Bibliography {
    val BOOK_SOURCES = BookSearch.ALL_SOURCES.toSet()
    const val BOOK_COUNT = 100
    const val ARTICLE_ROWS = 50

    class Run(val works: List<Work>, val books: Int, val articles: Int, val errors: List<String>, val booksDone: Boolean, val articlesDone: Boolean)

    suspend fun collect(author: String, books: Boolean, articles: Boolean, wsLangs: List<String>, onProgress: (Run) -> Unit): Run = coroutineScope {
        val errors = java.util.Collections.synchronizedList(mutableListOf<String>())
        val lock = Any()
        var bookList: List<Book> = emptyList()
        var artList: List<Article> = emptyList()
        var booksDone = !books
        var articlesDone = !articles
        fun snapshot(): Run = synchronized(lock) {
            val w = build(bookList, artList, author)
            Run(w, w.count { !it.isArticle }, w.count { it.isArticle }, errors.toList(), booksDone, articlesDone)
        }
        val jobs = listOfNotNull(
            if (books) async {
                try {
                    val out = BookSearch.search(author, "a", LibGen.ALL_TOPICS, BOOK_SOURCES, BOOK_COUNT, wsLangs) { part ->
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
                val list = articlesOf(author, errors)
                synchronized(lock) { artList = list; articlesDone = true }
                onProgress(snapshot())
            } else null,
        )
        jobs.awaitAll()
        snapshot()
    }

    /** Articolele autorului din cele 4 indexuri, doar cele în care el chiar e autor. */
    private suspend fun articlesOf(author: String, errors: MutableList<String>): List<Article> = coroutineScope {
        val names = listOf("Crossref", "OpenAlex", "CORE", "DOAJ")
        val lists = names.map { name ->
            async {
                try {
                    // Crossref răspunde la o cerere pe secundă: are mai mult timp
                    withTimeout(if (name == "Crossref") 50_000L else 25_000L) {
                        when (name) {
                            "Crossref" -> ArticleSearch.crossref(author, 2, ARTICLE_ROWS)
                            "OpenAlex" -> ArticleSearch.openAlex(author, 2, ARTICLE_ROWS)
                            "CORE" -> ArticleSearch.core(author, 2, ARTICLE_ROWS - 10)
                            else -> ArticleSearch.doaj(author, 2, ARTICLE_ROWS - 10)
                        }
                    }
                } catch (e: kotlinx.coroutines.TimeoutCancellationException) { errors.add("$name: timp expirat"); null
                } catch (e: kotlinx.coroutines.CancellationException) { throw e
                } catch (e: Exception) { errors.add(name + ": " + (e.message ?: e.javaClass.simpleName)); null }
            }
        }.awaitAll().filterNotNull()
        Relevance.rankArticles(mergeArticles(lists), author, 2)
    }

    /** Listele indexurilor, pe rând (câte unul din fiecare); dublurile rămân, build le pune în aceeași lucrare. */
    fun mergeArticles(lists: List<List<Article>>): List<Article> {
        val res = mutableListOf<Article>()
        val longest = lists.maxOfOrNull { it.size } ?: 0
        for (i in 0 until longest) for (l in lists) if (i < l.size) res.add(l[i])
        res.forEachIndexed { i, a -> a.rank = i }
        return res
    }

    /** Cărțile și articolele, grupate pe lucrări; cele mai noi primele, cele fără an la sfârșit. */
    fun build(books: List<Book>, articles: List<Article>, author: String): List<Work> {
        val works = mutableListOf<Work>()
        for (b in Relevance.group(Relevance.rank(books, author, "a"))) {
            val vs = b.variants ?: listOf(b)
            val w = Work(
                title = b.title, authors = b.authors.toList(), book = b, copies = vs.size,
                year = vs.mapNotNull { it.year?.takeIf { y -> y > 0 } }.minOrNull(),
                venue = vs.firstOrNull { it.publisher.isNotEmpty() }?.publisher ?: "",
            )
            vs.flatMap { Fmt.language(it.language).split(", ") }.filter { it.isNotEmpty() }.distinct().forEach { w.languages.add(it) }
            vs.map { formatOf(it) }.filter { it.isNotEmpty() }.distinct().forEach { w.formats.add(it) }
            w.sources.addAll(Relevance.sourcesOf(b))
            works.add(w)
        }
        // același articol din mai multe indexuri: după DOI, iar fără DOI (sau cu DOI diferit) după titlu
        val byTitle = HashMap<String, Work>()
        val byDoi = HashMap<String, Work>()
        for (a in articles) {
            val k = Relevance.words(Relevance.mainTitle(a.title)).joinToString(" ")
            val doi = a.doi.lowercase()
            var w = (if (doi.isNotEmpty()) byDoi[doi] else null) ?: (if (k.isNotEmpty()) byTitle[k] else null)
            if (w == null) {
                w = Work(title = a.title, isArticle = true, authors = a.authors.toList(), venue = a.venue, copies = 0)
                works.add(w)
            }
            if (k.isNotEmpty()) byTitle.putIfAbsent(k, w)
            if (doi.isNotEmpty()) byDoi.putIfAbsent(doi, w)
            w.articles.add(a)
            w.copies = w.articles.size
            a.year?.let { y -> if (w.year == null || y < w.year!!) w.year = y }
            Fmt.language(a.language).split(", ").filter { it.isNotEmpty() }.forEach { if (it !in w.languages) w.languages.add(it) }
            val f = if (a.oaUrl != null) "pdf" else if (a.doi.isNotEmpty()) "doi" else "pagină"
            if (f !in w.formats) w.formats.add(f)
            if ("pdf" in w.formats) w.formats.retainAll(listOf("pdf")) else if ("doi" in w.formats) w.formats.remove("pagină")
            if (a.source !in w.sources) w.sources.add(a.source)
            if (w.venue.isEmpty()) w.venue = a.venue
        }
        return works.withIndex()
            .sortedWith(compareBy<IndexedValue<Work>> { if (it.value.year != null) 0 else 1 }.thenByDescending { it.value.year ?: 0 }.thenBy { it.index })
            .map { it.value }
    }

    /** Formatul unui exemplar: fișierul (pdf, epub…), „fișă” (catalog, fără fișier), „online” (de citit pe site). */
    private fun formatOf(v: Book): String = when {
        v.access == BookAccess.FILE && v.fileType.isNotEmpty() -> v.fileType.lowercase()
        v.access == BookAccess.PREVIEW -> "previzualizare"
        v.access == BookAccess.CATALOG -> "fișă"
        v.access == BookAccess.BORROW -> "împrumut"
        else -> "online"
    }
}
