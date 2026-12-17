package io.github.realbasescu.bookdownloader.ui

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.compose.runtime.mutableStateListOf
import io.github.realbasescu.bookdownloader.DeepSearch
import io.github.realbasescu.bookdownloader.Discovery
import io.github.realbasescu.bookdownloader.Languages
import io.github.realbasescu.bookdownloader.Spelling
import io.github.realbasescu.bookdownloader.StoreCatalog
import io.github.realbasescu.bookdownloader.StoreQuery
import io.github.realbasescu.bookdownloader.StoreResult
import io.github.realbasescu.bookdownloader.StoreSearch
import io.github.realbasescu.bookdownloader.StoreStatus
import io.github.realbasescu.bookdownloader.TextMatch
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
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
import io.github.realbasescu.bookdownloader.BrowserTrack
import io.github.realbasescu.bookdownloader.LibraryEntry
import io.github.realbasescu.bookdownloader.Mirrors
import io.github.realbasescu.bookdownloader.SciHub
import io.github.realbasescu.bookdownloader.LibGen
import io.github.realbasescu.bookdownloader.Relevance
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.Sources
import io.github.realbasescu.bookdownloader.Updater
import io.github.realbasescu.bookdownloader.safe
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import io.github.realbasescu.bookdownloader.Bibliography
import io.github.realbasescu.bookdownloader.Work
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.withContext

const val BACK_TEXT = "← Înapoi la rezultatele anterioare"

class AppViewModel(app: Application) : AndroidViewModel(app) {
    private val ctx get() = getApplication<Application>()
    val mapHost by lazy { MapWebHost(app) }

    override fun onCleared() {
        super.onCleared()
        mapHost.destroy()
    }

    // ------------------------------------------------------------------ Cărți: trei moduri, fiecare cu rezultatele lui
    /** Starea unui mod al paginii Cărți (precisă, tematică, avansată). */
    class BookTab {
        var results by mutableStateOf<List<Book>>(emptyList())
        var status by mutableStateOf("")
        var errors by mutableStateOf<List<String>>(emptyList())
        var searched by mutableStateOf(false)
        var busy by mutableStateOf(false)
        /** Legătura de sub stare: „Ai vrut să scrii…”, „caută exact așa”, „← Înapoi”. linkQuery null = înapoi. */
        var linkText by mutableStateOf<String?>(null)
        var linkQuery: String? = null
        var empty by mutableStateOf<String?>(null)
        var back: List<Book>? = null
        var backStatus = ""
        var backLinkText: String? = null
        var backLinkQuery: String? = null
        var job: Job? = null
    }

    val bookTabs = listOf(BookTab(), BookTab(), BookTab())
    var bookMode by mutableStateOf(0)
    val tab get() = bookTabs[bookMode]
    /** Crește când cărțile afișate se schimbă pe loc (verificarea fișierelor, a linkurilor Google Books). */
    var bookRev by mutableStateOf(0); private set
    var bookSort by mutableStateOf(0)

    var bookQuery by mutableStateOf("")
    var bookColumn by mutableStateOf("t")
    /** Căutare generală în toate colecțiile LibGen (filtrul „Colecție” a fost scos, ca pe Windows). */
    val bookTopics = LibGen.ALL_TOPICS
    var topicQuery by mutableStateOf("")
    var deepTitle by mutableStateOf("")
    var deepAuthor by mutableStateOf("")
    val deepLog = mutableStateListOf<String>()
    private var fileJob: Job? = null

    private fun bump() { bookRev++ }

    private fun begin(t: BookTab) {
        t.job?.cancel()
        t.back = null; t.linkText = null; t.linkQuery = null; t.empty = null
        t.busy = true; t.searched = true; t.results = emptyList(); t.errors = emptyList()
    }

    /** Căutarea precisă în sursele bifate; fără niciun rezultat se încearcă o variantă corectată („Liebniz” → „Leibniz”). */
    fun searchBooks(query: String? = null, allowCorrection: Boolean = true) {
        val q = (query ?: bookQuery).trim()
        if (q.isEmpty()) return
        if (query != null) bookQuery = q
        val t = bookTabs[0]
        begin(t)
        val count = if (Settings.bookLang.isNotEmpty()) 100 else Settings.bookCount
        val sources = Settings.bookSources
        t.status = "Caut în ${sources.size} surse…"
        t.job = viewModelScope.launch {
            try {
                val run: suspend (String) -> BookSearch.Outcome = { text ->
                    withContext(Dispatchers.IO) {
                        BookSearch.search(text, bookColumn, bookTopics, sources, count, Settings.topicLangs.toList()) { partial -> viewModelScope.launch { if (t.busy) t.results = Relevance.group(partial) } }
                    }
                }
                var out = run(q)
                var shown = q
                if (out.books.isEmpty() && allowCorrection) {
                    t.status = "Niciun rezultat pentru „$q”; caut o variantă corectată…"
                    val sugg = withContext(Dispatchers.IO) { Spelling.suggest(q) }
                    if (sugg != null) {
                        t.status = "Caut „$sugg”…"
                        val second = run(sugg)
                        if (second.books.isNotEmpty()) { out = second; shown = sugg }
                    }
                }
                // aceeași carte din mai multe surse: un rând cu variante (ca pe Windows)
                val rows = Relevance.group(out.books)
                t.results = rows
                t.errors = out.errors
                if (shown != q) { t.linkText = "Am căutat „$shown”. Caută exact „$q”"; t.linkQuery = "=$q" }
                t.status = if (out.books.isEmpty()) "Nimic găsit" + (if (out.errors.isNotEmpty()) " (unele surse nu au răspuns)" else "")
                else "${rows.size} " + (if (rows.size == 1) "carte" else "cărți") + (if (rows.size != out.books.size) " (${out.books.size} rezultate)" else "") + " · " + out.counts.filter { it.value > 0 }.entries.joinToString(", ") { "${it.key} ${it.value}" }
                if (out.books.isEmpty()) t.empty = "Încearcă alt câmp (Oriunde), mai puține cuvinte sau alte surse."
                verifyGoogleLinks(out.books)
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                t.status = "Căutarea a eșuat: ${e.message}"
            } finally { t.busy = false }
        }
    }

    /** Legătura de sub stare: corectura sau „Înapoi”. */
    fun followLink() {
        val t = tab
        val q = t.linkQuery
        when {
            q == null -> goBack(t)
            q.startsWith("=") -> searchBooks(q.substring(1), allowCorrection = false)
            else -> searchBooks(q)
        }
    }

    /** Căutarea tematică: tema tradusă în limbile alese, în cataloagele bifate; apoi verific în fundal care fișe au fișiere. */
    fun searchTopic() {
        val q = topicQuery.trim()
        if (q.isEmpty()) return
        val langs = Settings.topicLangs.toList().ifEmpty { listOf("ro", "en") }
        val sources = Settings.topicSources.ifEmpty { Discovery.DEFAULT_TOPIC_SOURCES }
        val t = bookTabs[1]
        begin(t)
        fileJob?.cancel()
        t.status = "Traduc tema în limbile alese…"
        t.empty = "Se traduce tema și se caută în cataloage…"
        val started = System.currentTimeMillis()
        t.job = viewModelScope.launch {
            var forms = ""
            try {
                val out = withContext(Dispatchers.IO) {
                    Discovery.topicSearch(q, langs, sources, { v ->
                        forms = v.joinToString(" · ") { it.text }
                        viewModelScope.launch { t.status = "Caut: $forms" }
                    }) { now -> viewModelScope.launch { if (t.busy) { t.results = Relevance.group(Relevance.workFilter(now, q)); t.status = "${t.results.size} cărți până acum · $forms" } } }
                }
                // tema e chiar titlul unei opere („Moartea fericită”): doar opera, traducerile ei și cărțile cu expresia în titlu
                val kept = Relevance.workFilter(out.books, q)
                val dropped = out.dropped + (out.books.size - kept.size)
                val books = Relevance.group(kept)
                t.results = books
                t.errors = out.errors
                val secs = String.format(java.util.Locale.US, "%.1f", (System.currentTimeMillis() - started) / 1000.0)
                t.status = if (books.isEmpty()) "Nicio carte găsită pentru „$q”" else
                    books.size.toString() + (if (out.partial) " cărți cu o parte din cuvintele temei" else " cărți despre „$q”") + " · " +
                        kept.groupBy { it.source }.entries.sortedBy { it.key }.joinToString(", ") { "${it.key} ${it.value.size}" } +
                        " · ${out.variants.size} " + (if (out.variants.size == 1) "limbă" else "limbi") +
                        (if (dropped > 0) " · ${dropped} ascunse (altă temă sau altă limbă)" else "") + " · $secs s" +
                        (if (Discovery.crossrefFellBack) " · Crossref ocupat: rezerva OpenAlex" else "")
                t.empty = if (books.isNotEmpty()) null else if (dropped > 0)
                    "Niciun rezultat pe temă în limbile alese (${dropped} cărți ascunse: altă temă sau altă limbă). Încearcă o formulare mai generală sau mai multe limbi."
                else "Niciun rezultat. Încearcă o formulare mai generală sau mai multe limbi și cataloage."
                startFileChecks(books.filter { it.access != BookAccess.FILE && it.access != BookAccess.PAGE }.take(15))
                verifyGoogleLinks(kept)
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                t.status = "Căutarea tematică a eșuat: ${e.message}"; t.empty = null
            } finally { t.busy = false }
        }
    }

    /** Pentru fișele din catalog (fără fișier) verific, în fundal, dacă LibGen are cartea. */
    private fun startFileChecks(list: List<Book>) {
        fileJob?.cancel()
        if (list.isEmpty()) return
        list.forEach { it.fileCheck = "caut fișiere…" }
        bump()
        fileJob = viewModelScope.launch {
            val gate = Semaphore(3)
            try {
                list.map { b ->
                    launch {
                        gate.withPermit {
                            val files = withContext(Dispatchers.IO) { safe { Discovery.findFiles(b) } }
                            if (files == null) b.fileCheck = null else {
                                b.files = files
                                b.fileCheck = if (files.isNotEmpty())
                                    files.size.toString() + (if (files.size == 1) " fișier" else " fișiere") + " (" + files.map { it.fileType }.filter { it.isNotEmpty() }.distinct().take(3).joinToString(", ") + ")"
                                else if (b.access == BookAccess.CATALOG) "fără fișier" else null
                            }
                            bump()
                        }
                    }
                }.joinAll()
            } finally {
                list.forEach { if (it.fileCheck == "caut fișiere…") it.fileCheck = null }
                bump()
            }
        }
    }

    /** Linkurile directe Google Books se verifică: dacă nu dau o carte, devin „liber online”. */
    private fun verifyGoogleLinks(list: List<Book>) {
        val gb = list.filter { it.source == "Google Books" && it.access == BookAccess.FILE && it.directUrls.isNotEmpty() }.take(15)
        if (gb.isEmpty()) return
        viewModelScope.launch {
            gb.map { b -> launch(Dispatchers.IO) { DeepSearch.verifyDirect(b); withContext(Dispatchers.Main) { bump() } } }.joinAll()
        }
    }

    private fun rememberBack(t: BookTab) {
        if (t.back != null) return
        t.back = t.results; t.backStatus = t.status; t.backLinkText = t.linkText; t.backLinkQuery = t.linkQuery
    }

    fun goBack(t: BookTab = tab) {
        val back = t.back ?: return
        t.job?.cancel(); t.busy = false
        t.back = null
        t.results = back; t.status = t.backStatus; t.linkText = t.backLinkText; t.linkQuery = t.backLinkQuery
    }

    /** O fișă din catalog: fișierele găsite deja sau o căutare a fișierelor în toate bibliotecile. */
    fun actOnCatalogBook(b: Book) {
        val files = b.files
        val t = tab
        if (!files.isNullOrEmpty()) {
            rememberBack(t)
            t.results = files.toList()
            t.status = files.size.toString() + (if (files.size == 1) " fișier" else " fișiere") + " pentru „" + Discovery.shortTitle(b.title) + "”"
            t.linkText = BACK_TEXT; t.linkQuery = null
            return
        }
        if (b.access == BookAccess.PAGE) { Files.openUrl(ctx, b.infoUrl); return }
        findFilesFor(b)
    }

    private fun findFilesFor(b: Book) {
        val t = tab
        t.job?.cancel()
        rememberBack(t)
        val title = Discovery.shortTitle(b.title)
        val q = (title + " " + DeepSearch.surname(b.authors.firstOrNull())).trim()
        t.linkText = BACK_TEXT; t.linkQuery = null
        t.status = "Caut fișierele pentru „$title”…"
        t.busy = true
        val tok = TextMatch.tokens(title)
        val relevant: (List<Book>) -> List<Book> = { list ->
            list.filter { x ->
                if (x.access != BookAccess.FILE) false else {
                    val f = TextMatch.fold(x.title)
                    tok.count { TextMatch.hasTerm(f, it) } >= maxOf(1, Math.ceil(tok.size * 0.7).toInt())
                }
            }
        }
        val sources = (Settings.bookSources - "Google Books").ifEmpty { BookSearch.DEFAULT_SOURCES }
        t.job = viewModelScope.launch {
            try {
                val out = withContext(Dispatchers.IO) {
                    BookSearch.search(q, "t,a,s,y,p,i", "l,f", sources, 50) { part -> viewModelScope.launch { if (t.busy) t.results = relevant(part) } }
                }
                val files = relevant(out.books)
                if (files.isEmpty()) {
                    goBack(t)
                    Files.toast(ctx, "Niciun fișier pentru „$title” în bibliotecile online. Încearcă „Caută pe tot internetul”.")
                    return@launch
                }
                t.results = files
                t.status = files.size.toString() + (if (files.size == 1) " fișier" else " fișiere") + " pentru „$title”"
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                t.status = "Căutarea fișierelor a eșuat: ${e.message}"
            } finally { t.busy = false }
        }
    }

    /** Căutarea avansată pe internet (biblioteci + archive.org text integral + Europeana + web), cu fișierele verificate. */
    fun searchDeep() {
        val title = deepTitle.trim()
        if (title.isEmpty()) return
        val t = bookTabs[2]
        begin(t)
        fileJob?.cancel()
        deepLog.clear()
        val req = DeepSearch.Request(title, deepAuthor.trim(), Settings.deepLangs.toList(), Settings.deepThorough)
        val stamp = { java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.US).format(java.util.Date()) }
        val log: (String) -> Unit = { line -> viewModelScope.launch { deepLog.add(stamp() + "  " + line) } }
        log("Căutare avansată: „$title”" + (if (req.author.isNotEmpty()) " de ${req.author}" else "") + " · limbi: " +
            (if (req.langs.isEmpty()) "doar originalul" else req.langs.joinToString(", ")) + " · " + (if (req.thorough) "completă" else "rapidă"))
        t.empty = "Caut în toate bibliotecile, apoi pe internet… Rezultatele verificate apar aici pe măsură ce sunt găsite."
        val started = System.currentTimeMillis()
        var precise = listOf<Book>()
        val web = mutableListOf<Book>()
        var prog = DeepSearch.Progress()
        fun elapsed(): String { val s = (System.currentTimeMillis() - started) / 1000; return "${s / 60}:" + String.format(java.util.Locale.US, "%02d", s % 60) }
        fun refresh() {
            t.results = precise + web
            t.status = "Căutare avansată · ${precise.size} în biblioteci, ${web.size} de pe internet · ${prog.queries} interogări, ${prog.pages} pagini și ${prog.files} fișiere verificate · ${elapsed()}"
        }
        val tok = TextMatch.tokens(title)
        val relevant: (List<Book>) -> List<Book> = { list ->
            list.filter { x -> val f = TextMatch.fold(x.title); tok.count { TextMatch.hasTerm(f, it) } >= maxOf(1, Math.ceil(tok.size * 0.7).toInt()) }
        }
        t.job = viewModelScope.launch {
            val clock = launch { while (true) { delay(1000); refresh() } }
            try {
                val q = (title + " " + DeepSearch.surname(req.author)).trim()
                val lib = async(Dispatchers.IO) {
                    try {
                        val out = BookSearch.search(q, "t,a,s,y,p,i", "l,f,r,c,m", BookSearch.ALL_SOURCES.toSet() - "Google Books", 50, req.langs) { part ->
                            viewModelScope.launch { precise = relevant(part); refresh() }
                        }
                        withContext(Dispatchers.Main) {
                            precise = relevant(out.books)
                            log("Biblioteci online: " + out.counts.entries.joinToString(", ") { "${it.key} ${it.value}" } + (if (out.errors.isNotEmpty()) " (" + out.errors.joinToString("; ") + ")" else ""))
                            refresh()
                        }
                    } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) { log("Biblioteci online: ${e.message}") }
                }
                withContext(Dispatchers.IO) {
                    DeepSearch.run(req, { b -> viewModelScope.launch { if (web.none { it.id == b.id }) { web.add(b); refresh() } } }, log) { p -> prog = p }
                }
                lib.await()
                delay(50)
                refresh()
                val verified = web.count { it.note.startsWith("verificat") }
                t.status = "${precise.size + web.size} rezultate pentru „$title” · ${precise.size} în biblioteci, ${web.size} de pe internet ($verified verificate) · ${elapsed()}"
                log("Gata: ${precise.size} în biblioteci, ${web.size} de pe internet.")
                t.empty = if (precise.size + web.size == 0) "Nu am găsit nicio copie verificată. Poți deschide aceleași căutări în browser (Google, Yandex, Bing) cu „Caută și în browser”." else null
            } catch (e: kotlinx.coroutines.CancellationException) {
                log("Oprită de utilizator."); throw e
            } catch (e: Exception) {
                log("Eroare: ${e.message}"); t.status = "Căutarea avansată a eșuat: ${e.message}"
            } finally { clock.cancel(); t.busy = false; if (t.empty?.startsWith("Caut în toate") == true) t.empty = null }
        }
    }

    fun deepBrowserQueries(): List<String> = DeepSearch.browserQueries(deepTitle, deepAuthor)

    /** „Caută pe tot internetul” din fișa unei cărți. */
    fun deepFrom(b: Book) {
        deepTitle = Discovery.shortTitle(b.title)
        deepAuthor = b.authors.firstOrNull() ?: ""
        bookMode = 2
        searchDeep()
    }

    fun search() = when (bookMode) { 1 -> searchTopic(); 2 -> searchDeep(); else -> searchBooks() }

    fun stopBooks() {
        val t = tab
        t.job?.cancel(); t.busy = false
        if (bookMode == 1) fileJob?.cancel()
        t.status = "Căutare oprită · ${t.results.size} rezultate (rămân în listă)"
    }

    /** Ce se vede: filtrul de limbă și de format, apoi ordinea aleasă. */
    fun visibleBooks(list: List<Book>): List<Book> {
        val lang = Settings.bookLang.ifEmpty { null }
        val fmt = Settings.bookFormat
        // un rând poate avea mai multe variante (aceeași carte din mai multe surse): filtrele aleg varianta potrivită
        fun ok(v: Book) = (fmt.isEmpty() || v.fileType.equals(fmt, true)) && Languages.matches(v.language, v.title, lang)
        val f = list.mapNotNull { b0 ->
            if (ok(b0)) b0 else b0.variants?.firstOrNull { ok(it) }?.let { v -> v.copy().also { it.variants = b0.variants } }
        }
        return when (bookSort) {
            1 -> f.sortedByDescending { it.year ?: 0 }
            2 -> f.sortedBy { it.year ?: 9999 }
            3 -> f.sortedBy { TextMatch.fold(it.title) }
            4 -> f.sortedBy { TextMatch.fold(it.authorsText) }
            5 -> f.sortedByDescending { Fmt.parseSize(it.fileSize) }
            6 -> f.sortedBy { Languages.displayFor(it.language, it.title) }
            else -> f
        }
    }

    // ------------------------------------------------------------------ Disponibilitate (magazinele)
    var storeTitle by mutableStateOf("")
    var storeAuthor by mutableStateOf("")
    var storeResults by mutableStateOf<List<StoreResult>>(emptyList()); private set
    var storeBusy by mutableStateOf(false); private set
    var storeStatus by mutableStateOf(""); private set
    var storeSearched by mutableStateOf(false); private set
    var storeDone by mutableStateOf(0); private set
    var storeTotal by mutableStateOf(0); private set
    var lastStoreQuery: StoreQuery? = null; private set
    var selectedMapStores by mutableStateOf<Set<String>>(emptySet()); private set
    private var storeJob: Job? = null
    /** Fila cerută din altă pagină („Verifică în librării”). */
    var navRequest by mutableStateOf<String?>(null)

    fun toggleMapStore(name: String) {
        selectedMapStores = if (name in selectedMapStores) selectedMapStores - name else selectedMapStores + name
    }

    fun clearMapStores() {
        selectedMapStores = emptySet()
    }

    fun searchStores() {
        val sq = StoreQuery.from(Settings.storeMode, storeTitle, storeAuthor)
        if (sq.text.isEmpty()) return
        val stores = StoreCatalog.active(Settings.storeCategories, Settings.storeCities, Settings.storeOnline)
        if (stores.isEmpty()) { storeStatus = "Niciun magazin pentru filtrele alese: bifează o categorie sau alt oraș."; return }
        storeJob?.cancel()
        lastStoreQuery = sq
        selectedMapStores = emptySet()
        storeBusy = true; storeSearched = true; storeDone = 0; storeTotal = stores.size
        storeResults = stores.map { StoreResult(it) }
        storeStatus = "Caut " + sq.describe() + " în ${stores.size} magazine…"
        val started = System.currentTimeMillis()
        storeJob = viewModelScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    StoreSearch.searchAll(sq, stores) { r ->
                        storeResults = storeResults.map { if (it.store === r.store) r else it }
                        storeDone++
                    }
                }
                val found = storeResults.count { it.status == StoreStatus.FOUND }
                MapAvail.set(storeResults, sq.describe(), null)   // harta: cu verde, locurile magazinelor cu cartea
                storeStatus = "Gata în ${(System.currentTimeMillis() - started) / 1000} s · $found din ${stores.size} magazine au " + sq.describe()
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                storeStatus = "Căutarea a eșuat: ${e.message}"
            } finally { storeBusy = false }
        }
    }

    fun stopStores() { storeJob?.cancel(); storeBusy = false; storeStatus = "Oprită · $storeDone din $storeTotal magazine verificate" }

    /** „Verifică în librării” din fișa unei cărți: titlul fără subtitlu și numele autorului. */
    fun checkInStores(b: Book) {
        storeTitle = Discovery.shortTitle(b.title)
        storeAuthor = DeepSearch.surname(b.authors.firstOrNull())
        Settings.storeMode = StoreQuery.TITLE_AND_AUTHOR
        navRequest = "shops"
        searchStores()
    }

    fun downloadBook(b: Book) {
        // o previzualizare (fragment) nu e cartea: se caută fișierele cărții întregi, ca la o fișă de catalog
        if (b.access != BookAccess.FILE && (b.access == BookAccess.CATALOG || b.access == BookAccess.PREVIEW || !b.files.isNullOrEmpty())) { actOnCatalogBook(b); return }
        if (b.access != BookAccess.FILE) {
            val u = b.infoUrl ?: Sources.browserPagesFor(b).firstOrNull()
            BrowserTrack.trackBook(b, u)
            Files.openUrl(ctx, u)
            return
        }
        val name = b.suggestedFileName()
        val item = DownloadItem(name, b.source, strictBook = b.strictWeb, browserFallback = Sources.browserPagesFor(b).firstOrNull(), isBook = true)
        item.meta = LibraryEntry(
            isArticle = false,
            title = b.title,
            authors = b.authors.toMutableList(),
            year = b.year ?: 0,
            venue = b.publisher,
            language = b.language,
            format = b.fileType,
            isbn = b.isbns.firstOrNull() ?: b.isbn,
            md5 = if (b.hasMd5) b.id else "",
            source = b.source,
            browserUrl = item.browserFallback ?: "",
        )
        item.sizeHint = Fmt.parseSize(b.fileSize)
        item.sources.add(sourceFor(b, false))
        // rezervele: aceeași carte din alte surse (variantele rândului și celelalte rezultate)
        val pool = (b.variants ?: emptyList()) + tab.results.flatMap { it.variants ?: listOf(it) }
        for (alt in Sources.equivalents(b, pool.distinct())) item.sources.add(sourceFor(alt, true))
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
                    ArticleSearch.search(q, articleSearchMode, Settings.articleSources, onlyPdf, Settings.articleLangs.toList()) { partial -> viewModelScope.launch { if (articleBusy) articles = partial } }
                }
                articles = out.articles
                articleErrors = out.errors
                startArticleChecks(out.articles.take(60))
                val free = out.articles.count { it.oaUrl != null }
                articleStatus = (if (out.articles.isEmpty()) "Nimic găsit" else "${out.articles.size} articole · $free cu PDF liber") +
                    (if (out.variants.size > 1) " · " + out.variants.joinToString(" · ") { it.text } else "") +
                    (if (out.hidden > 0) " · ${out.hidden} ascunse (" + (if (articleSearchMode == 0) "altă temă sau altă limbă" else if (articleSearchMode == 2) "alt autor sau altă limbă" else "alt titlu sau altă limbă") + (if (onlyPdf) " sau fără PDF" else "") + ")" else "")
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                articleStatus = "Căutarea a eșuat: ${e.message}"
            } finally { articleBusy = false }
        }
    }

    fun stopArticles() { articleJob?.cancel(); articleBusy = false }

    /** Crește când articolele afișate se schimbă pe loc (verificarea PDF-urilor). */
    var articleRev by mutableStateOf(0); private set
    private var articleCheckJob: Job? = null

    /**
     * Verifică în fundal (ca pe Windows) ce scrie la „PDF liber”: linkul chiar duce la un PDF (altfel se caută PDF-ul pe
     * pagina lui sau linkul se scoate), iar pentru articolele doar cu DOI se caută un PDF liber pe pagina articolului.
     * 8 în paralel, cu limite scurte: e doar o indicație, descărcarea încearcă oricum tot.
     */
    private fun startArticleChecks(list: List<Article>) {
        articleCheckJob?.cancel()
        val todo = list.filter { it.source != "Web" && !it.verified && (it.oaUrl != null || it.doi.isNotEmpty()) }.take(40)
        if (todo.isEmpty()) return
        todo.forEach { it.check = "verific PDF…" }
        articleRev++
        articleCheckJob = viewModelScope.launch {
            val gate = Semaphore(8)
            try {
                todo.map { a ->
                    launch {
                        gate.withPermit {
                            val hadOa = a.oaUrl != null
                            val found = withContext(Dispatchers.IO) { safe { verifyArticlePdf(a) } }
                            a.check = null
                            if (found != null) {
                                a.oaUrl = found.first; a.verified = true
                                a.note = "PDF verificat" + (if (found.second > 0) ", " + Fmt.size(found.second) else "") + " pe " + Http.hostOf(found.first)
                            } else if (hadOa) {
                                a.oaUrl = null   // linkul „liber” nu duce la un PDF: nu-l mai prezentăm ca descărcabil
                                a.note = "linkul liber oferit de sursă nu duce la un PDF"
                            }
                            articleRev++
                        }
                    }
                }.joinAll()
            } finally { todo.forEach { it.check = null }; articleRev++ }
        }
    }

    /** PDF-ul liber al unui articol: linkul sursei, PDF-ul de pe pagina lui, apoi de pe pagina articolului (DOI); null dacă nu e. */
    private suspend fun verifyArticlePdf(a: Article): Pair<String, Long>? {
        val tried = HashSet<String>()
        // candidații de pe o pagină se încearcă în paralel; câștigă primul din listă care e chiar un PDF
        suspend fun tryAll(urls: List<String?>): Pair<String, Long>? = kotlinx.coroutines.coroutineScope {
            val cand = urls.filterNotNull().filter { tried.add(it) }.take(3)
            val probes = cand.map { u -> async { safe { DeepSearch.probe(u, 10_000) } } }.awaitAll()
            cand.indices.firstOrNull { probes[it]?.type == "pdf" }?.let { cand[it] to (probes[it]?.size ?: -1L) }
        }
        val oa = a.oaUrl
        if (oa != null) { tryAll(listOf(oa))?.let { return it }; tryAll(LandingPdf.find(oa, 12_000))?.let { return it } }
        val landing = a.pageUrl ?: (if (a.doi.isNotEmpty()) "https://doi.org/" + a.doi else null)
        if (landing != null && landing != oa) tryAll(LandingPdf.find(landing, 12_000))?.let { return it }
        return null
    }

    fun downloadArticle(a: Article) {
        if (a.oaUrl == null && a.doi.isEmpty()) {
            BrowserTrack.trackArticle(a, a.pageUrl)
            Files.openUrl(ctx, a.pageUrl)
            return
        }
        val item = DownloadItem(a.fileName(), if (a.oaUrl != null) a.source else "Sci-Hub", expectPdf = true, strictBook = true, browserFallback = a.pageUrl ?: a.oaUrl)
        item.meta = LibraryEntry(
            isArticle = true,
            title = a.title,
            authors = a.authors.toMutableList(),
            year = a.year ?: 0,
            venue = a.venue,
            language = a.language,
            format = "pdf",
            doi = a.doi,
            source = if (a.oaUrl != null) a.source else "Sci-Hub",
            browserUrl = item.browserFallback ?: "",
        )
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
            item.meta = LibraryEntry(
                isArticle = true,
                doi = if (SciHub.isDoi(id)) id else "",
                source = "Sci-Hub",
                format = "pdf",
                browserUrl = if (id.startsWith("http")) id else "",
            )
            item.sources.add(DownloadSource("DOI", null, null, false, -1) { it ->
                it.detail = "Caut titlul articolului (Crossref)…"; it.notifyChanged()
                val meta = if (SciHub.isDoi(id)) safe { SciHub.meta(id) } else null
                if (meta != null) {
                    it.name = SciHub.fileName(id, meta)
                    it.meta?.apply {
                        if (meta.title.isNotBlank()) title = meta.title
                        if (meta.authors.isNotEmpty()) authors = meta.authors.toMutableList()
                        meta.year?.let { y -> year = y }
                    }
                    it.notifyChanged()
                }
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
                try { withContext(Dispatchers.IO) { Updater.install(ctx, apk) } }
                catch (e: kotlinx.coroutines.CancellationException) { throw e }
                catch (e: Exception) {
                    // unele telefoane refuză sesiunea PackageInstaller: instalatorul obișnuit al telefonului
                    Updater.setStatus(Updater.Status.Error("Instalarea automată a fost refuzată (${e.message}); apasă „Instalează manual”.", info))
                }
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

    // ------------------------------------------------------------------ Bibliografie
    var biblioQuery by mutableStateOf("")
    var biblioWhat by mutableStateOf(0)               // 0 cărți și articole, 1 doar cărți, 2 doar articole
    var biblioOnlyDownloadable by mutableStateOf(false)
    var biblioWorks by mutableStateOf<List<Work>>(emptyList()); private set
    var biblioBusy by mutableStateOf(false); private set
    var biblioStatus by mutableStateOf(""); private set
    var biblioErrors by mutableStateOf<List<String>>(emptyList()); private set
    var biblioSearched by mutableStateOf(false); private set
    var biblioLinkText by mutableStateOf<String?>(null); private set
    private var biblioExactQuery: String? = null
    private var biblioJob: Job? = null

    /** Toată opera autorului: cărți și articole, câte un rând pe lucrare (Bibliography, ca pe Windows). */
    fun searchBiblio(queryOverride: String? = null, allowCorrection: Boolean = true) {
        val q = (queryOverride ?: biblioQuery).trim()
        if (q.isEmpty()) return
        if (queryOverride != null) biblioQuery = q
        biblioJob?.cancel()
        biblioBusy = true; biblioSearched = true; biblioWorks = emptyList(); biblioErrors = emptyList()
        biblioLinkText = null; biblioExactQuery = null
        biblioStatus = "Caut cărțile și articolele lui „$q”…"
        val t0 = System.currentTimeMillis()
        biblioJob = viewModelScope.launch {
            try {
                val run = withContext(Dispatchers.IO) {
                    Bibliography.collect(q, biblioWhat != 2, biblioWhat != 1, Settings.topicLangs.toList(), allowCorrection) { part ->
                        viewModelScope.launch {
                            if (!biblioBusy) return@launch
                            biblioWorks = part.works
                            if (part.correctedAuthor.isNotEmpty()) {
                                biblioLinkText = "Am căutat „${part.correctedAuthor}”. Caută exact „$q”"
                                biblioExactQuery = q
                            }
                            biblioStatus = summary(part) + " · caut în continuare" + (if (part.booksDone) " articolele" else if (part.articlesDone) " cărțile" else "") + "…"
                        }
                    }
                }
                biblioWorks = run.works
                biblioErrors = run.errors
                if (run.correctedAuthor.isNotEmpty()) {
                    biblioLinkText = "Am căutat „${run.correctedAuthor}”. Caută exact „$q”"
                    biblioExactQuery = q
                }
                biblioStatus = if (run.works.isEmpty()) "Nicio lucrare a lui „${run.correctedAuthor.ifEmpty { q }}”" else summary(run) + " · " + "%.1f s".format((System.currentTimeMillis() - t0) / 1000.0)
            } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                biblioStatus = "Căutarea a eșuat: ${e.message}"
            } finally { biblioBusy = false }
        }
    }

    fun followBiblioLink() {
        val q = biblioExactQuery ?: return
        searchBiblio(q, allowCorrection = false)
    }

    private fun summary(r: Bibliography.Run): String {
        val langs = r.works.flatMap { it.languages }.groupingBy { it }.eachCount().entries.sortedByDescending { it.value }.take(4).map { it.key }
        return "${r.works.size} lucrări: ${r.books} cărți, ${r.articles} articole" + (if (langs.isNotEmpty()) " · " + langs.joinToString(", ") else "")
    }

    fun stopBiblio() { biblioJob?.cancel(); biblioBusy = false; biblioStatus = "Oprit. " + biblioStatus.substringBefore(" · caut") }

    /** Descarcă lucrarea: cartea din cea mai bună sursă (celelalte sunt rezerve), articolul ca PDF (liber, apoi după DOI). */
    fun downloadWork(w: Work) {
        val fileBook = w.books.firstOrNull { it.access == BookAccess.FILE }
        if (fileBook != null) {
            val pick = fileBook.copy().also { it.variants = w.books }
            downloadBook(pick); return
        }
        val art = w.articles.sortedWith(compareBy<Article>({ if (it.oaUrl != null) 0 else 1 }, { if (it.doi.isNotEmpty()) 0 else 1 })).firstOrNull()
        if (art != null) { downloadArticle(art); return }
        if (w.book != null) openWorkInBooks(w)
    }

    fun bookBrowserUrl(b: Book): String? =
        b.infoUrl ?: b.directUrls.firstOrNull() ?: Sources.browserPagesFor(b).firstOrNull()

    fun articleBrowserUrl(a: Article): String? =
        a.pageUrl ?: a.oaUrl ?: (if (a.doi.isNotEmpty()) "https://doi.org/" + a.doi else null)

    fun workBrowserUrl(w: Work): String? =
        w.books.firstNotNullOfOrNull { bookBrowserUrl(it) } ?: w.articles.firstNotNullOfOrNull { articleBrowserUrl(it) }

    fun openWorkInBrowser(w: Work, book: Book? = null, article: Article? = null) {
        val url = when {
            book != null -> bookBrowserUrl(book)
            article != null -> articleBrowserUrl(article)
            else -> workBrowserUrl(w)
        } ?: return
        when {
            book != null -> BrowserTrack.trackBook(book, url)
            article != null -> BrowserTrack.trackArticle(article, url)
            else -> BrowserTrack.trackWork(w, url)
        }
        Files.openUrl(ctx, url)
    }

    /** Toate exemplarele lucrării în pagina Cărți (de unde se alege sursa) sau înregistrările ei în pagina Articole. */
    fun openWorkInBooks(w: Work) {
        if (w.books.isEmpty() && w.articles.isNotEmpty()) {
            articleMode = 1
            articles = w.articles.toList()
            articleErrors = emptyList()
            articleSearched = true
            articleStatus = "${w.articles.size} " + (if (w.articles.size == 1) "înregistrare" else "înregistrări") + " pentru „" + Discovery.shortTitle(w.title) + "” (din Bibliografie)"
            startArticleChecks(articles)
            navRequest = "articles"
            return
        }
        val vs = w.books.map { it.copy() }
        if (vs.isEmpty()) return
        bookMode = 0
        val t = tab
        t.job?.cancel(); t.busy = false
        rememberBack(t)
        t.results = vs
        t.status = "${vs.size} " + (if (vs.size == 1) "exemplar" else "exemplare") + " pentru „" + Discovery.shortTitle(w.title) + "” (din Bibliografie)"
        t.linkText = BACK_TEXT; t.linkQuery = null
        navRequest = "books"
    }

}
