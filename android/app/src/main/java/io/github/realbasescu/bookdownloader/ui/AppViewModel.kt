package io.github.realbasescu.bookdownloader.ui

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import io.github.realbasescu.bookdownloader.Article
import io.github.realbasescu.bookdownloader.ArticleSearch
import io.github.realbasescu.bookdownloader.Book
import io.github.realbasescu.bookdownloader.BookAccess
import io.github.realbasescu.bookdownloader.BookSearch
import io.github.realbasescu.bookdownloader.DownloadItem
import io.github.realbasescu.bookdownloader.DownloadManager
import io.github.realbasescu.bookdownloader.DownloadSource
import io.github.realbasescu.bookdownloader.FileNames
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.Http
import io.github.realbasescu.bookdownloader.LandingPdf
import io.github.realbasescu.bookdownloader.Mirrors
import io.github.realbasescu.bookdownloader.SciHub
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.Sources
import io.github.realbasescu.bookdownloader.Updater
import io.github.realbasescu.bookdownloader.safe
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class AppViewModel(app: Application) : AndroidViewModel(app) {
    private val ctx get() = getApplication<Application>()

    // ------------------------------------------------------------------ Cărți
    var bookQuery by mutableStateOf("")
    var bookColumn by mutableStateOf("t")
    var bookTopics by mutableStateOf("l")
    var books by mutableStateOf<List<Book>>(emptyList()); private set
    var bookBusy by mutableStateOf(false); private set
    var bookStatus by mutableStateOf(""); private set
    var bookErrors by mutableStateOf<List<String>>(emptyList()); private set
    var bookSearched by mutableStateOf(false); private set
    private var bookJob: Job? = null

    fun searchBooks() {
        val q = bookQuery.trim()
        if (q.isEmpty()) return
        bookJob?.cancel()
        bookBusy = true; bookSearched = true; books = emptyList(); bookErrors = emptyList(); bookStatus = "Caut în ${Settings.bookSources.size} surse…"
        bookJob = viewModelScope.launch {
            try {
                val out = withContext(Dispatchers.IO) {
                    BookSearch.search(q, bookColumn, bookTopics, Settings.bookSources) { partial -> viewModelScope.launch { if (bookBusy) books = partial } }
                }
                books = out.books
                bookErrors = out.errors
                bookStatus = if (out.books.isEmpty()) "Nimic găsit" + (if (out.errors.isNotEmpty()) " (unele surse nu au răspuns)" else "")
                else "${out.books.size} rezultate · " + out.counts.filter { it.value > 0 }.entries.joinToString(", ") { "${it.key} ${it.value}" }
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                bookStatus = "Căutarea a eșuat: ${e.message}"
            } finally { bookBusy = false }
        }
    }

    fun stopBooks() { bookJob?.cancel(); bookBusy = false; bookStatus = "Căutare oprită · ${books.size} rezultate" }

    fun downloadBook(b: Book) {
        if (b.access != BookAccess.FILE) { Files.openUrl(ctx, b.infoUrl ?: Sources.browserPagesFor(b).firstOrNull()); return }
        val name = b.suggestedFileName()
        val item = DownloadItem(name, b.source, browserFallback = Sources.browserPagesFor(b).firstOrNull())
        item.sizeHint = Fmt.parseSize(b.fileSize)
        item.sources.add(sourceFor(b, false))
        for (alt in Sources.equivalents(b, books)) item.sources.add(sourceFor(alt, true))
        DownloadManager.enqueue(item)
        Files.toast(ctx, "Adăugat în Descărcări: ${b.title}")
    }

    private fun sourceFor(b: Book, alt: Boolean) = DownloadSource(
        label = b.source + (if (b.fileType.isNotEmpty()) " · " + b.fileType.uppercase() else ""),
        md5 = if (b.hasMd5) b.id else null,
        fileName = b.suggestedFileName(),
        isAlternative = alt,
        sizeHint = Fmt.parseSize(b.fileSize),
    ) { item ->
        val links = Sources.resolveAll(b)
        if (links.notes.isNotEmpty()) item.log(links.notes.joinToString("; "))
        if (item.browserFallback == null) item.browserFallback = links.browserPages.firstOrNull()
        links.urls
    }

    // ------------------------------------------------------------------ Articole
    var articleMode by mutableStateOf(0)            // 0 după DOI, 1 căutare
    var doiText by mutableStateOf("")
    var articleQuery by mutableStateOf("")
    var articleSearchMode by mutableStateOf(0)
    var onlyPdf by mutableStateOf(false)
    var articles by mutableStateOf<List<Article>>(emptyList()); private set
    var articleBusy by mutableStateOf(false); private set
    var articleStatus by mutableStateOf(""); private set
    var articleErrors by mutableStateOf<List<String>>(emptyList()); private set
    var articleSearched by mutableStateOf(false); private set
    private var articleJob: Job? = null

    fun searchArticles() {
        val q = articleQuery.trim()
        if (q.isEmpty()) return
        articleJob?.cancel()
        articleBusy = true; articleSearched = true; articles = emptyList(); articleErrors = emptyList(); articleStatus = "Caut articole…"
        articleJob = viewModelScope.launch {
            try {
                val out = withContext(Dispatchers.IO) {
                    ArticleSearch.search(q, articleSearchMode, Settings.articleSources, onlyPdf) { partial -> viewModelScope.launch { if (articleBusy) articles = partial } }
                }
                articles = out.articles
                articleErrors = out.errors
                val free = out.articles.count { it.oaUrl != null }
                articleStatus = if (out.articles.isEmpty()) "Nimic găsit" else "${out.articles.size} articole · $free cu PDF liber"
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                articleStatus = "Căutarea a eșuat: ${e.message}"
            } finally { articleBusy = false }
        }
    }

    fun stopArticles() { articleJob?.cancel(); articleBusy = false }

    fun downloadArticle(a: Article) {
        if (a.oaUrl == null && a.doi.isEmpty()) { Files.openUrl(ctx, a.pageUrl); return }
        val item = DownloadItem(a.fileName(), if (a.oaUrl != null) a.source else "Sci-Hub", expectPdf = true, strictBook = true, browserFallback = a.pageUrl ?: a.oaUrl)
        item.sources.add(DownloadSource(a.source, null, null, false, -1) { it ->
            val urls = LandingPdf.articleCandidates(a, { l -> it.log(l) }, { s -> it.detail = s; it.notifyChanged() }) { f -> if (it.browserFallback == null) it.browserFallback = f }
            if (urls.isEmpty()) throw Exception("niciun PDF găsit (nici liber, nici pe pagina articolului, nici după DOI, nici în biblioteci)")
            urls
        })
        DownloadManager.enqueue(item)
        Files.toast(ctx, "Adăugat în Descărcări: ${a.title}")
    }

    /** Descarcă fiecare DOI (sau link, PMID) de pe câte o linie. */
    fun downloadDois(): Int {
        val ids = doiText.lines().map { SciHub.normalizeId(it) }.filter { it.isNotBlank() }.distinct()
        for (id in ids) {
            val item = DownloadItem(FileNames.sanitize(id.replace('/', '_')) + ".pdf", "Sci-Hub", expectPdf = true, strictBook = true)
            item.sources.add(DownloadSource("DOI", null, null, false, -1) { it ->
                it.detail = "Caut titlul articolului (Crossref)…"; it.notifyChanged()
                val meta = if (SciHub.isDoi(id)) safe { SciHub.meta(id) } else null
                if (meta != null) { it.name = SciHub.fileName(id, meta); it.notifyChanged() }
                val urls = mutableListOf<String>()
                if (SciHub.isDoi(id)) {
                    val a = Article(doi = id, title = meta?.title ?: "", year = meta?.year)
                    meta?.authors?.let { au -> a.authors.addAll(au) }
                    urls.addAll(LandingPdf.articleCandidates(a, { l -> it.log(l) }, { s -> it.detail = s; it.notifyChanged() }) { f -> if (it.browserFallback == null) it.browserFallback = f })
                } else {
                    if (id.startsWith("http")) safe { LandingPdf.find(id) }?.let { urls.addAll(it) }
                    val res = safe { SciHub.resolve(id) }
                    res?.pdfUrl?.let { u -> urls.add(u) }
                    it.browserFallback = res?.browserFallback ?: id.takeIf { x -> x.startsWith("http") }
                }
                if (urls.isEmpty()) throw Exception("niciun PDF găsit pentru $id")
                urls
            })
            DownloadManager.enqueue(item)
        }
        if (ids.isNotEmpty()) Files.toast(ctx, if (ids.size == 1) "Articolul a fost adăugat în Descărcări" else "${ids.size} articole adăugate în Descărcări")
        return ids.size
    }

    // ------------------------------------------------------------------ oglinzi și actualizări
    var mirrorsBusy by mutableStateOf(false); private set
    var mirrorsStatus by mutableStateOf(""); private set
    val probes = androidx.compose.runtime.mutableStateMapOf<String, String>()

    fun refreshMirrors(silent: Boolean = false) {
        if (mirrorsBusy) return
        mirrorsBusy = true
        if (!silent) mirrorsStatus = "Citesc stările de pe open-slum.org…"
        viewModelScope.launch {
            try {
                val list = withContext(Dispatchers.IO) { Mirrors.refresh() }
                mirrorsStatus = "${list.size} oglinzi · ${list.count { it.status == "UP" }} funcționale"
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                mirrorsStatus = "open-slum.org nu răspunde: ${e.message}"
            } finally { mirrorsBusy = false }
        }
    }

    fun probe(domain: String) {
        probes[domain] = "testez…"
        viewModelScope.launch { probes[domain] = withContext(Dispatchers.IO) { Mirrors.probe(domain) } }
    }

    fun checkUpdates(manual: Boolean) {
        val st = Updater.status.value
        if (st is Updater.Status.Checking || st is Updater.Status.Downloading || st is Updater.Status.Installing) return
        Updater.setStatus(Updater.Status.Checking)
        viewModelScope.launch {
            try {
                val info = withContext(Dispatchers.IO) { Updater.check() }
                Settings.lastUpdateCheck = System.currentTimeMillis()
                Updater.setStatus(
                    when {
                        info == null -> if (manual) Updater.Status.UpToDate else Updater.Status.Idle
                        !manual && Settings.skippedUpdate == info.version -> Updater.Status.Idle
                        else -> Updater.Status.Available(info)
                    }
                )
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                Updater.setStatus(if (manual) Updater.Status.Error("Verificarea a eșuat: ${e.message}") else Updater.Status.Idle)
            }
        }
    }

    fun installUpdate(info: io.github.realbasescu.bookdownloader.UpdateInfo) {
        Updater.setStatus(Updater.Status.Downloading(info, 0f))
        viewModelScope.launch {
            try {
                val apk = withContext(Dispatchers.IO) {
                    Updater.download(ctx, info) { f -> Updater.setStatus(Updater.Status.Downloading(info, f)) }
                }
                Updater.setStatus(Updater.Status.Installing(info))
                withContext(Dispatchers.IO) { Updater.install(ctx, apk) }
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                Updater.setStatus(Updater.Status.Error(e.message ?: Http.describe(e), info))
            }
        }
    }

    fun skipUpdate(info: io.github.realbasescu.bookdownloader.UpdateInfo) {
        Settings.skippedUpdate = info.version
        Updater.setStatus(Updater.Status.Idle)
    }

    private var started = false
    fun onStart() {
        if (started) return
        started = true
        if (Settings.autoUpdateMirrors) refreshMirrors(silent = true)
        if (Settings.autoCheckUpdates) checkUpdates(manual = false)
    }
}
