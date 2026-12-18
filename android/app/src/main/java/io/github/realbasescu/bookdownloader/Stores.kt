package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import java.util.concurrent.ConcurrentHashMap

/*
 * Disponibilitate: o carte căutată în paralel în librăriile, anticariatele și editurile din România și în marile
 * librării din străinătate (port al Stores.cs din versiunea Windows). Paginile de rezultate se interpretează fără reguli
 * scrise pentru fiecare site: date structurate (JSON-LD), apoi linkurile de produs care se potrivesc cu căutarea, cu prețul
 * și stocul din apropiere. Site-urile cu verificare anti-robot nu sunt ocolite: apar „blocat” și se deschid în browser.
 */

enum class StoreStatus { PENDING, FOUND, NOT_FOUND, BLOCKED, UNVERIFIABLE, ERROR, BROWSER_ONLY }

class Store(
    val category: String,
    val name: String,
    val searchUrl: String,
    val kind: String = "",
    val city: String = "",
    val address: String = "",
) {
    val cities: List<String> get() = city.split(',').map { it.trim() }.filter { it.isNotEmpty() }
    val addresses: List<String> get() = address.split(';').map { it.trim() }.filter { it.isNotEmpty() }
    val domain: String get() = Http.hostOf(searchUrl.replace("{q}", "x").replace("{q+}", "x").replace("{q-}", "x"))
    val hasTemplate: Boolean get() = searchUrl.contains("{q")

    fun build(query: String, template: String = searchUrl): String {
        val q = query.trim()
        val words = q.split(' ').filter { it.isNotEmpty() }
        val plus = words.joinToString("+") { Http.enc(it) }
        val dash = TextMatch.fold(q).split(' ').filter { it.isNotEmpty() }.joinToString("-") { Http.enc(it) }
        return template.replace("{q+}", plus).replace("{q-}", dash).replace("{q}", Http.enc(q))
    }
}

class StoreHit {
    var title = ""; var url = ""; var price = ""; var detail = ""
    var author = ""
    var kind = ""            // fizic, ebook, fizic+ebook, audio
    var context = ""         // textul din jurul produsului (pentru filtrul „doar autor”)
    var inStock: Boolean? = null
    var score = 0.0
    var titleMatch = true
}

class StoreResult(val store: Store) {
    var status = StoreStatus.PENDING
    var hits: List<StoreHit> = emptyList()
    var message = ""
    var searchUrl: String? = null
    var ms = 0L

    val best: StoreHit?
        get() = hits.sortedWith(
            compareByDescending<StoreHit> { if (it.inStock == true) 2 else if (it.inStock == null) 1 else 0 }
                .thenByDescending { it.score }.thenBy { if (it.price.isEmpty()) 1 else 0 }
        ).firstOrNull()

    val available: Boolean get() = status == StoreStatus.FOUND && hits.any { it.inStock == true }
    val stockUnknown: Boolean get() = status == StoreStatus.FOUND && !available && hits.any { it.inStock == null }

    val kindText: String
        get() {
            var hs = hits.filter { it.inStock != false }
            if (hs.isEmpty()) hs = hits
            val phys = hs.any { it.kind.contains("fizic") }; val eb = hs.any { it.kind.contains("ebook") }; val au = hs.any { it.kind == "audio" }
            val parts = mutableListOf<String>()
            if (phys) parts.add("Fizic")
            if (eb) parts.add(if (parts.isNotEmpty()) "ebook" else "Ebook")
            if (au) parts.add(if (parts.isNotEmpty()) "audio" else "Audio")
            return parts.joinToString(", ")
        }

    /** Rezultatul văzut prin filtrul de ediție (0 toate, 1 doar tipărită, 2 doar electronică). */
    fun view(kind: Int): StoreResult {
        if (kind == 0 || status != StoreStatus.FOUND) return this
        val hs = hits.filter { if (kind == 1) it.kind.contains("fizic") || it.kind.isEmpty() else it.kind.contains("ebook") }
        if (hs.size == hits.size) return this
        return StoreResult(store).also { v ->
            v.status = if (hs.isNotEmpty()) StoreStatus.FOUND else StoreStatus.NOT_FOUND
            v.hits = hs; v.searchUrl = searchUrl; v.ms = ms
            v.message = if (hs.isNotEmpty()) "${hs.size} " + (if (hs.size == 1) "potrivire" else "potriviri")
            else if (kind == 1) "are doar ediția electronică" else "are doar ediția tipărită"
        }
    }

    /** Ordinea în listă: disponibile, stoc necunoscut, epuizate, de verificat, blocate, nu are, erori. */
    val rank: Int
        get() = when (status) {
            StoreStatus.FOUND -> if (available) 0 else if (stockUnknown) 1 else 2
            StoreStatus.UNVERIFIABLE -> 3
            StoreStatus.BROWSER_ONLY -> 4
            StoreStatus.BLOCKED -> 5
            StoreStatus.NOT_FOUND -> 6
            StoreStatus.ERROR -> 7
            else -> 8
        }

    val needsBrowser: Boolean get() = status == StoreStatus.BLOCKED || status == StoreStatus.BROWSER_ONLY || status == StoreStatus.UNVERIFIABLE

    /** Pagina de deschis: produsul găsit sau pagina de căutare a magazinului. */
    fun openUrl(query: String): String = best?.takeIf { status == StoreStatus.FOUND }?.url?.ifEmpty { null }
        ?: searchUrl ?: if (store.hasTemplate) store.build(query) else store.searchUrl
}

/** Ce caută utilizatorul în magazine și cum se potrivesc rezultatele. */
class StoreQuery(var mode: Int = ANYWHERE, var title: String = "", var author: String = "") {
    val text: String
        get() = when (mode) {
            AUTHOR_ONLY -> author.trim()
            TITLE_ONLY -> title.trim()
            else -> "$title $author".trim()
        }

    fun describe(): String = when (mode) {
        TITLE_ONLY -> "titlul „${title.trim()}”"
        AUTHOR_ONLY -> "autorul „${author.trim()}”"
        TITLE_AND_AUTHOR -> "„${title.trim()}”" + (if (author.isNotBlank()) " de ${author.trim()}" else "")
        else -> "„$text”"
    }

    companion object {
        const val TITLE_AND_AUTHOR = 0; const val TITLE_ONLY = 1; const val AUTHOR_ONLY = 2; const val ANYWHERE = 3
        val MODES = listOf("Titlu și autor" to TITLE_AND_AUTHOR, "Doar titlu" to TITLE_ONLY, "Doar autor" to AUTHOR_ONLY, "Oriunde" to ANYWHERE)
        val HINTS = mapOf(
            TITLE_AND_AUTHOR to "Cartea trebuie să aibă titlul și autorul căutate.",
            TITLE_ONLY to "Orice ediție cu acest titlu, indiferent de autor.",
            AUTHOR_ONLY to "Toate cărțile autorului, în fiecare magazin.",
            ANYWHERE to "Orice produs care menționează cuvintele; util pentru o temă (ex.: „Leibniz”).",
        )

        /** Interpretarea formularului (ca în versiunea Windows): ISBN = oriunde; un câmp gol schimbă modul. */
        fun from(mode0: Int, title0: String, author0: String): StoreQuery {
            val q = StoreQuery(mode0, title0.trim(), author0.trim())
            when {
                TextMatch.isIsbn(q.title) -> { q.mode = ANYWHERE; q.author = "" }
                q.mode == AUTHOR_ONLY && q.author.isEmpty() -> { q.author = q.title; q.title = "" }
                q.mode == TITLE_ONLY && q.title.isEmpty() -> { q.title = q.author; q.author = "" }
                q.mode == TITLE_AND_AUTHOR && q.author.isEmpty() -> q.mode = TITLE_ONLY
                q.mode == TITLE_AND_AUTHOR && q.title.isEmpty() -> q.mode = AUTHOR_ONLY
            }
            if (q.mode == AUTHOR_ONLY) q.title = ""
            if (q.mode == TITLE_ONLY) q.author = ""
            return q
        }
    }
}

/** Lista de magazine (aceeași ca în versiunea Windows, catalogul 9). */
object StoreCatalog {
    const val ANT_RO = "Anticariate și second-hand (RO)"
    const val LIB_RO = "Librării (RO)"
    const val ED_RO = "Edituri (RO)"
    const val NEW_WORLD = "Carte nouă (străinătate)"
    const val USED_WORLD = "Anticariate (străinătate)"
    val CATEGORIES = listOf(ANT_RO, LIB_RO, ED_RO, NEW_WORLD, USED_WORLD)
    val LOCAL = setOf(ANT_RO, LIB_RO, ED_RO)
    val SHORT = mapOf(ANT_RO to "Anticariate RO", LIB_RO to "Librării RO", ED_RO to "Edituri RO", NEW_WORLD to "Carte nouă (străinătate)", USED_WORLD to "Anticariate (străinătate)")

    private val DEFAULTS = listOf(
        "$ANT_RO|PrintreCarti|https://www.printrecarti.ro/?cauta={q}||București|Str. Mașina de Pâine 49-51, București",
        "$ANT_RO|Târgul Cărții|https://www.targulcartii.ro/cauta/{q-}||București, Cluj-Napoca, Timișoara, Iași|Str. Doamnei 27-29, București; Bd. Gheorghe Magheru 18, București; Bd. Gheorghe Șincai 1-1A, București; Șos. Mihai Bravu 2, București; Bd. Iancu de Hunedoara 64, București; Piața Victoriei 8, Timișoara; Piața Unirii 25, Cluj-Napoca; Piața Unirii 2, Iași",
        "$ANT_RO|Anticariat Unu|https://www.anticariat-unu.ro/cautare?keyword={q}||București|Str. Academiei 4-6, București",
        "$ANT_RO|Anticariat Logos (Iași)|https://anticariatlogos.ro/index.php?controller=search&s={q}||Iași|Str. Zborului 5, Iași",
        "$ANT_RO|Anticariat Arhaic|https://anticariatarhaic.ro/?s={q}&post_type=product|",
        "$ANT_RO|Anticariatonline.ro|https://www.anticariatonline.ro/cautare/{q}||Craiova|Str. Bariera Vâlcii 259, Craiova",
        "$ANT_RO|Anticariat Ursu (Iași)|https://anticariat-ursu.ro/index.php?route=product/search&search={q}||Iași|Mogoșești, jud. Iași (lângă Iași)",
        "$ANT_RO|Anticariat.org|https://www.anticariat.org/advanced_search_result.php?keywords={q}||Sibiu|Str. Andrei Șaguna, Sibiu",
        "$ANT_RO|Cărți Online (anticariat)|https://www.carti-online.ro/?s={q}&post_type=product||Sibiu|Str. Andrei Șaguna, Sibiu",
        "$ANT_RO|Anticariat Albert|https://anticariatalbert.com/search/suggest.json?q={q}&resources%5Btype%5D=product&resources%5Blimit%5D=10|shopify|Iași|Str. Alexandru Lăpușneanu 11, Iași",
        "$ANT_RO|Anticariat Doamnei|https://www.anticariat-doamnei.com/||București|Bd. Timișoara 101, București (Târgul Valea Cascadelor)",
        "$ANT_RO|Cartea de citit|https://www.carteadecitit.ro/?s={q}&post_type=product|",
        "$ANT_RO|Cumpăr și vând cărți|https://cumparvandcarti.ro/?s={q}&post_type=product||București|Str. Academiei 4-6, București (la Anticariat Unu)",
        "$ANT_RO|OLX — cărți|https://www.olx.ro/oferte/q-{q-}/|",
        "$ANT_RO|Okazii|https://www.okazii.ro/cautare/{q+}.html|",
        "$LIB_RO|Libris|https://www.libris.ro/search?iv.q={q}||Brașov|Str. Mureșenilor 14, Brașov",
        "$LIB_RO|Cărturești|https://carturesti.ro/product/search/{q}|",
        "$LIB_RO|Elefant|https://www.elefant.ro/search?SearchTerm={q}|",
        "$LIB_RO|eMAG (cărți)|https://www.emag.ro/search/{q}|",
        "$LIB_RO|Librex|https://www.librex.ro/search/{q+}/?q={q+}|",
        "$LIB_RO|Bookzone|https://bookzone.ro/cautare?term={q}|",
        "$LIB_RO|Books Express (carte străină)|https://www.books-express.ro/search?q={q}|",
        "$LIB_RO|Okian (carte străină)|https://okian.ro/catalogsearch/result/?q={q}|",
        "$LIB_RO|Libristo|https://www.libristo.ro/ro/cautare?t={q}|",
        "$LIB_RO|Cartepedia|https://www.cartepedia.ro/f/search/{q}|",
        "$LIB_RO|Librăria Delfin|https://www.librariadelfin.ro/cauta?q={q}|",
        "$LIB_RO|LibrăriaOnline.ro|https://www.librariaonline.ro/advanced_search_result.html?keywords={q}||București|Str. Iacob Negruzzi 37, București",
        "$LIB_RO|Librarie.net|https://www.librarie.net/cautare-rezultate.php?t={q}|",
        "$LIB_RO|Librăria Sophia|https://www.librariasophia.ro/?filters.q={q}||București|Str. Bibescu Vodă 19, București",
        "$LIB_RO|BookNation|https://www.booknation.ro/cauta?q={q}|",
        "$LIB_RO|CLB|https://www.clb.ro/toate-produsele?fts_fts={q}&ord=200|",
        "$LIB_RO|Diverta|https://diverta.ro/?q={q}&dispatch=search.results&match=all&pname=Y&pkeywords=Y&search_performed=Y|",
        "$LIB_RO|Librăria Eminescu|https://www.librariaeminescu.ro/?s={q}&post_type=product||București|Bd. Regina Elisabeta 16, București",
        "$LIB_RO|Librăriile Humanitas|https://www.libhumanitas.ro/catalogsearch/result/?q={q}|",
        "$LIB_RO|Paideia|https://www.paideia.ro/en/search?search_query={q}&controller=search||București",
        "$LIB_RO|Cartier (Chișinău)|https://www.cartier.md/?s={q}&post_type=product||Chișinău",
        "$ED_RO|Humanitas|https://humanitas.ro/search/{q}|",
        "$ED_RO|Polirom|https://polirom.ro/module/iqitsearch/searchiqit?s={q}|",
        "$ED_RO|Nemira|https://nemira.ro/catalogsearch/result/?q={q}|",
        "$ED_RO|Litera|https://www.litera.ro/catalogsearch/result/?q={q}|",
        "$ED_RO|Editura Trei|https://www.edituratrei.ro/cautare?q={q}|",
        "$ED_RO|RAO|https://www.raobooks.com/?s={q}|",
        "$ED_RO|Corint|https://www.corint.ro/?s={q}&post_type=product|",
        "$ED_RO|Curtea Veche|https://www.curteaveche.ro/?s={q}&post_type=product|",
        "$ED_RO|Paralela 45|https://www.edituraparalela45.ro/catalogsearch/result/?q={q}|",
        "$ED_RO|ALL|https://www.all.ro/catalogsearch/result/?q={q}|",
        "$ED_RO|Vremea|https://www.edituravremea.ro/colectii1?search=true&keyword={q}&limitstart=0&option=com_virtuemart&view=category&virtuemart_category_id=0|",
        "$ED_RO|Cartea Românească|https://www.cartearomaneasca.ro/info/search/{q}|",
        "$ED_RO|Grupul Editorial Art|https://www.editura-art.ro/info/search/{q}|",
        "$NEW_WORLD|Amazon.com|https://www.amazon.com/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Amazon.de|https://www.amazon.de/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Amazon.co.uk|https://www.amazon.co.uk/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Amazon.fr|https://www.amazon.fr/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Amazon.it|https://www.amazon.it/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Amazon.es|https://www.amazon.es/s?k={q+}&i=stripbooks|",
        "$NEW_WORLD|Barnes & Noble|https://www.barnesandnoble.com/search?q={q}|",
        "$NEW_WORLD|Waterstones|https://www.waterstones.com/books/search/term/{q+}|",
        "$NEW_WORLD|Blackwell's|https://blackwells.co.uk/bookshop/search/?keyword={q}|",
        "$NEW_WORLD|Foyles|https://www.foyles.co.uk/search?term={q}|",
        "$NEW_WORLD|Bookshop.org|https://bookshop.org/search?keywords={q}|",
        "$NEW_WORLD|Hugendubel|https://www.hugendubel.de/de/search?q={q}|",
        "$NEW_WORLD|Thalia|https://www.thalia.de/suche?sq={q}|",
        "$NEW_WORLD|Fnac|https://www.fnac.com/SearchResult/ResultList.aspx?Search={q}|",
        "$NEW_WORLD|IBS.it|https://www.ibs.it/search/?ts=as&query={q}|",
        "$NEW_WORLD|laFeltrinelli|https://www.lafeltrinelli.it/search/?ts=as&query={q}|",
        "$NEW_WORLD|Casa del Libro|https://www.casadellibro.com/?q={q}|",
        "$NEW_WORLD|bol.com|https://www.bol.com/nl/nl/s/?searchtext={q}|",
        "$NEW_WORLD|Kobo (e-book)|https://www.kobo.com/ww/en/search?query={q}|",
        "$USED_WORLD|AbeBooks|https://www.abebooks.com/servlet/SearchResults?kn={q}|",
        "$USED_WORLD|ZVAB|https://www.zvab.com/servlet/SearchResults?kn={q}|",
        "$USED_WORLD|IberLibro|https://www.iberlibro.com/servlet/SearchResults?kn={q}|",
        "$USED_WORLD|AbeBooks.fr|https://www.abebooks.fr/servlet/SearchResults?kn={q}|",
        "$USED_WORLD|Booklooker|https://www.booklooker.de/B%C3%BCcher/Angebote/titel={q}|",
        "$USED_WORLD|World of Books|https://www.wob.com/en-gb/search?q={q}|",
        "$USED_WORLD|Biblio.com|https://www.biblio.com/search.php?keyisbn={q}|",
        "$USED_WORLD|Alibris|https://www.alibris.com/booksearch?keyword={q}|",
        "$USED_WORLD|Better World Books|https://www.betterworldbooks.com/search/results?q={q}|",
        "$USED_WORLD|eBay (cărți)|https://www.ebay.com/sch/i.html?_nkw={q+}&_sacat=267|",
        "$USED_WORLD|Maremagnum|https://www.maremagnum.com/en/risultati-ricerca/?free_search={q}|",
        "$USED_WORLD|BookFinder (comparator)|https://www.bookfinder.com/search/?keywords={q}&mode=basic&st=sr&ac=qr|browser",
        "$USED_WORLD|viaLibri (meta-căutare)|https://www.vialibri.net/searches?all_text={q}|browser",
    )

    val all: List<Store> by lazy {
        DEFAULTS.map { line ->
            val p = line.split('|').map { it.trim() }
            Store(p[0], p[1], p[2], p.getOrElse(3) { "" }, p.getOrElse(4) { "" }, p.getOrElse(5) { "" })
        }
    }

    /** Orașele (cu diacritice) în care au magazine fizice categoriile alese, cu numărul de magazine. */
    fun cities(categories: Set<String>): List<Pair<String, Int>> {
        val count = LinkedHashMap<String, Int>()
        for (s in all) if (s.category in categories && s.category in LOCAL) for (c in s.cities) count[c] = (count[c] ?: 0) + 1
        val coll = java.text.Collator.getInstance(java.util.Locale.forLanguageTag("ro-RO"))
        return count.entries.sortedWith { a, b -> coll.compare(a.key, b.key) }.map { it.key to it.value }
    }

    /** Magazinele care corespund filtrelor (categoriile, orașele alese; „online” = și magazinele fără magazin fizic). */
    fun active(categories: Set<String>, cities: Set<String>, includeOnline: Boolean): List<Store> {
        val folded = cities.map { TextMatch.fold(it) }.toSet()
        return all.filter { s ->
            s.category in categories && (folded.isEmpty() || s.category !in LOCAL ||
                s.cities.any { TextMatch.fold(it) in folded } || (s.cities.isEmpty() && includeOnline))
        }
    }
}

object StoreSearch {
    private const val TIMEOUT = 25_000L
    private val discovered = ConcurrentHashMap<String, String>()

    private fun fold(s: String?) = TextMatch.fold(s)

    // ------------------------------------------------------------------ potrivirea textului
    private val echoBefore = Regex(
        "(?<![a-z0-9])(?:rezultat\\w*|cautat\\w*|cautare\\w*|cauta|cautati|search\\w*|results?|showing|suche\\w*|gesucht|ergebnis\\w*|treffer|recherche\\w*|resultat\\w*|ricerca|risultat\\w*|busqueda|resultados?|zoek\\w*|keywords?|termen\\w*|pentru|dupa|for|nach|pour|per|para|instead|vrut|mean|meinten|vouliez|intendevi|quisiste)" +
            "[^a-z0-9]{0,6}(?:[a-z0-9]+[^a-z0-9]{1,3})?$"
    )

    private fun containsWord(folded: String, token: String, noEcho: Boolean = false) =
        exactWord(folded, token, noEcho) || similarWord(folded, token, noEcho)

    private fun exactWord(folded: String, token: String, noEcho: Boolean): Boolean {
        var i = 0
        while (true) {
            i = folded.indexOf(token, i)
            if (i < 0) return false
            val startOk = i == 0 || !folded[i - 1].isLetterOrDigit()
            val end = i + token.length
            var extra = 0
            while (end + extra < folded.length && folded[end + extra].isLetter()) extra++
            if (startOk && extra <= 2 && (!noEcho || !isEcho(folded, i))) return true
            i = end
        }
    }

    private fun isEcho(folded: String, i: Int): Boolean {
        val from = maxOf(0, i - 40)
        return echoBefore.containsMatchIn(folded.substring(from, i))
    }

    private val wordRx = Regex("[\\p{L}\\p{N}]+")

    private fun similarWord(folded: String, token: String, noEcho: Boolean): Boolean {
        if (token.length < 6 || folded.length < 5) return false
        if (!folded.contains(token.substring(0, 6))) return false
        for (m in wordRx.findAll(folded)) if (TextMatch.similarWords(m.value, token) && (!noEcho || !isEcho(folded, m.range.first))) return true
        return false
    }

    fun hasTerm(folded: String, token: String) = folded.contains(token) || similarWord(folded, token, false)

    private fun matchScore(tokens: List<String>, folded: String): Double =
        if (tokens.isEmpty()) 0.0 else tokens.count { containsWord(folded, it) }.toDouble() / tokens.size

    private fun romanianAscii(q: String): String {
        val sb = StringBuilder(q.length)
        for (ch in q) sb.append(
            when (ch) {
                'ă', 'â' -> 'a'; 'Ă', 'Â' -> 'A'; 'î' -> 'i'; 'Î' -> 'I'; 'ș', 'ş' -> 's'; 'Ș', 'Ş' -> 'S'; 'ț', 'ţ' -> 't'; 'Ț', 'Ţ' -> 'T'
                else -> ch
            }
        )
        return sb.toString()
    }

    // ------------------------------------------------------------------ căutarea
    /** Caută în toate magazinele, câte 12 deodată (fiecare cel mult un minut, cu browserul intern); fiecare rezultat ajunge la [onResult] imediat ce e gata. */
    suspend fun searchAll(query: StoreQuery, stores: List<Store>, onResult: (StoreResult) -> Unit) = coroutineScope {
        val gate = Semaphore(12)
        stores.map { s ->
            async(Dispatchers.IO) {
                val r = gate.withPermit {
                    try {
                        withTimeoutOrNull(60_000) { searchOne(s, query) } ?: StoreResult(s).apply { status = StoreStatus.ERROR; message = "timp expirat" }
                    } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (e: Exception) {
                        StoreResult(s).apply { status = StoreStatus.ERROR; message = Http.describe(e) }
                    }
                }
                withContext(Dispatchers.Main) { onResult(r) }
            }
        }.awaitAll()
    }

    suspend fun searchOne(store: Store, sq: StoreQuery): StoreResult {
        val query = romanianAscii(sq.text)
        val res = StoreResult(store)
        val t0 = System.currentTimeMillis()
        var tokens = TextMatch.tokens(query)
        val isbn = TextMatch.isIsbn(query)
        if (isbn) tokens = listOf(query.replace(Regex("[\\s-]"), "").lowercase())

        var template = if (store.hasTemplate) store.searchUrl else discovered[store.domain]
        if (template == null) {
            template = discover(store.searchUrl)
            if (template == null) {
                res.status = if (store.kind == "browser") StoreStatus.BROWSER_ONLY else StoreStatus.UNVERIFIABLE
                res.message = "nu am găsit formularul de căutare al site-ului"
                res.searchUrl = store.searchUrl
                res.ms = System.currentTimeMillis() - t0
                return res
            }
            discovered[store.domain] = template
        }
        var fetchUrl = store.build(query, template)
        res.searchUrl = when (store.kind) {
            "shopify" -> "https://${store.domain}/search?q=${Http.enc(query)}&type=product"
            else -> fetchUrl
        }
        // politețe față de site-uri: după o verificare anti-bot sau un server căzut nu mai trimitem cereri o vreme
        StoreEtiquette.pauseReason(store.domain)?.let { why ->
            res.status = if (StoreEtiquette.isBlocked(store.domain)) StoreStatus.BLOCKED else StoreStatus.ERROR
            res.message = why
            res.ms = System.currentTimeMillis() - t0
            return res
        }
        // paginile HTML (nu API-urile JSON) se pot încărca și în browserul intern, când cererea simplă nu ajunge (ca pe Windows)
        val canRender = PageRenderer.enabled && (store.kind.isEmpty() || store.kind == "browser")
        var rendered = false
        var r: HttpResult
        // O singură verificare pe link: fără reîncercări după erori, fără redescoperirea formularului la 404.
        // Dacă data trecută site-ul a avut nevoie de browserul intern, mergem direct acolo (o singură cerere).
        if (store.kind == "browser" || (canRender && StoreEtiquette.prefersRender(store.domain))) {
            if (!canRender) {
                res.status = StoreStatus.BROWSER_ONLY
                res.message = "se verifică doar în browser"
                res.ms = System.currentTimeMillis() - t0
                return res
            }
            r = render(fetchUrl, tokens)
            rendered = true
        } else {
            r = Http.getText(fetchUrl, TIMEOUT)
            // 403 / verificare JavaScript: browserul intern o trece ca un om, o singură dată;
            // 429 („prea multe cereri”) și erorile de rețea nu se repetă deloc
            if (canRender && r.error == null && refused(r) && r.status != 429) {
                StoreEtiquette.noteRender(store.domain)
                val rr = render(fetchUrl, tokens)
                if (rr.error == null) { r = rr; rendered = true }
            }
        }

        while (true) {
            res.ms = System.currentTimeMillis() - t0
            if (r.error != null) {
                StoreEtiquette.noteDown(store.domain)
                res.status = StoreStatus.ERROR
                res.message = r.error + " (nu reîncerc automat; poți deschide site-ul în browser)"
                return res
            }
            if (r.status == 404 && !softNotFound(r) && !(if (rendered) renderedChallenge(r) else refused(r))) {
                if (!store.hasTemplate) discovered.remove(store.domain)
                res.status = StoreStatus.ERROR
                res.message = "adresa de căutare a magazinului nu mai există (404); deschide site-ul"
                return res
            }
            if (if (rendered) renderedChallenge(r) else refused(r)) {
                StoreEtiquette.noteBlocked(store.domain, if (r.status == 429) 24 else 12)
                res.status = StoreStatus.BLOCKED
                res.message = when {
                    rendered -> "site-ul cere verificarea „nu sunt robot”; deschide în browser"
                    r.status == 429 -> "prea multe cereri (429); deschide în browser"
                    r.status == 404 -> "site-ul refuză cererile automate; deschide în browser"
                    else -> "protejat de verificare anti-bot; deschide în browser"
                }
                return res
            }
            if (!r.ok && !softNotFound(r)) {
                if (r.status >= 500) StoreEtiquette.noteDown(store.domain)
                res.status = StoreStatus.ERROR
                res.message = if (r.status >= 500) "site-ul nu răspunde acum (HTTP ${r.status}); încearcă mai târziu" else "HTTP ${r.status}"
                return res
            }
            val baseUrl = r.finalUrl ?: fetchUrl
            var hits: List<StoreHit> = try {
                when (store.kind) {
                    "shopify" -> parseShopify(r.body, "https://${store.domain}", tokens)
                    else -> parseHtml(r.body, baseUrl, tokens, isbn)
                }
            } catch (e: Exception) {
                res.status = StoreStatus.ERROR; res.message = "nu am putut citi răspunsul: ${e.message}"; return res
            }
            val html = store.kind.isEmpty() || store.kind == "browser"
            // pagina spune explicit că nu a găsit nimic: rămân doar produsele cu termenul în titlu
            if (hits.isNotEmpty() && html && noResults(r.body)) hits = hits.filter { it.titleMatch }
            val raw = hits.size
            for (h in hits) if (h.kind.isEmpty()) h.kind = defaultKind(store)
            if (!isbn) hits = applyMode(hits, sq)
            hits = hits.sortedByDescending { it.score }.take(if (sq.mode == StoreQuery.AUTHOR_ONLY) 30 else 15)
            res.hits = hits
            when {
                hits.isEmpty() && raw > 0 -> {
                    res.status = StoreStatus.NOT_FOUND
                    res.message = when (sq.mode) {
                        StoreQuery.AUTHOR_ONLY -> "are cărți despre „${sq.author.trim()}”, dar nu scrise de el"
                        StoreQuery.TITLE_ONLY -> "termenul apare doar la autor sau în descriere, nu în titlu"
                        else -> "rezultatele nu se potrivesc cu titlul și autorul"
                    }
                    return res
                }
                hits.isNotEmpty() -> {
                    res.status = StoreStatus.FOUND
                    val inS = hits.count { it.inStock == true }; val outS = hits.count { it.inStock == false }
                    res.message = "${hits.size} " + (if (hits.size == 1) "potrivire" else "potriviri") +
                        (if (inS > 0) ", $inS în stoc" else "") + (if (outS > 0) ", $outS epuizate" else "")
                }
                !html || noResults(r.body) -> { res.status = StoreStatus.NOT_FOUND; res.message = "nu are cartea" }
                looksDynamic(r.body) || priceCount(r.body) < 3 || !mentionsQuery(r.body, tokens) -> {
                    // (o pagină de rezultate randată pe server repetă de obicei termenii căutați; dacă nu apar deloc,
                    //  rezultatele sunt aduse ulterior prin JavaScript și „nu are” ar fi o concluzie greșită)
                    if (canRender && !rendered) {
                        // rezultatele vin prin JavaScript: de acum înainte site-ul se verifică direct în browserul intern
                        StoreEtiquette.noteRender(store.domain)
                        val rr = render(fetchUrl, tokens)
                        if (rr.error == null) { r = rr; rendered = true; continue }
                    }
                    if (rendered && (echoesQuery(r.body, tokens) || priceCount(r.body) >= 3 && mentionsQuery(r.body, tokens))) {
                        // pagina randată complet repetă căutarea (sau arată alte produse), dar nu are cartea
                        res.status = StoreStatus.NOT_FOUND
                        res.message = "nicio potrivire în pagina de rezultate"
                    } else {
                        res.status = StoreStatus.UNVERIFIABLE
                        res.message = when {
                            rendered && visibleText(r.body).length < 400 -> "site-ul nu afișează nimic (poate e în lucru); verifică în browser"
                            rendered -> "pagina nu arată rezultatele în formă de listă; verifică în browser"
                            else -> "rezultatele se încarcă prin JavaScript; verifică în browser"
                        }
                    }
                }
                else -> { res.status = StoreStatus.NOT_FOUND; res.message = "nicio potrivire în pagina de rezultate" }
            }
            if (rendered && res.message.isNotEmpty() && res.status != StoreStatus.UNVERIFIABLE) res.message += " (browser intern)"
            return res
        }
    }

    private suspend fun render(url: String, tokens: List<String>) = PageRenderer.render(url, tokens, 20_000)

    /** În browserul intern, doar o pagină care rămâne la verificare (nu un cod HTTP vechi) înseamnă blocaj. */
    private fun renderedChallenge(r: HttpResult): Boolean {
        if (r.error != null) return false
        val b = r.body
        if (Http.isChallenge(r)) return true
        if (r.status == 403 || r.status == 429 || r.status == 503 || r.status == 401) return visibleText(b).length < 1500
        if (r.status == 404 && b.length < 600) return true   // „Not Found” de câțiva octeți: filtru anti-bot (Akamai)
        return challengeRx.containsMatchIn(b) && visibleText(b).length < 1500
    }
    private val challengeRx = Regex("captcha-delivery|px-captcha|g-recaptcha|h-captcha|cf-turnstile|challenges\\.cloudflare\\.com", RegexOption.IGNORE_CASE)

    private fun echoesQuery(html: String, tokens: List<String>): Boolean {
        if (tokens.isEmpty()) return false
        val t = visibleText(html)
        return tokens.all { hasTerm(t, it) }
    }

    private fun softNotFound(r: HttpResult) = r.error == null && (r.status == 404 || r.status == 410) && r.body.length > 5000 && noResults(r.body)

    private fun refused(r: HttpResult): Boolean {
        if (r.error != null) return false
        return Http.isChallenge(r) || r.status == 403 || r.status == 429 || r.status == 202 || r.status == 503 || (r.status == 404 && r.body.length < 600)
    }

    private val noResultPhrases = listOf(
        "nu am gasit", "nu a fost gasit", "nu au fost gasite", "nu s-au gasit", "nu s-a gasit", "niciun rezultat", "nici un rezultat",
        "am gasit 0 rezultate", "nu exista produse", "nu exista rezultate", "nu exista carti", "nu exista nicio carte", "cautarea nu a returnat",
        "nu corespunde niciun", "nu a returnat niciun", "0 rezultate pentru", "your search returned no", "no products were found",
        "nu am putut gasi", "no results", "nothing found", "did not match any", "no matches", "we couldn't find",
        "we could not find", "keine ergebnisse", "keine treffer", "nichts gefunden", "aucun resultat", "aucun produit", "nessun risultato",
        "sin resultados", "no se han encontrado", "geen resultaten", "nothing matches", "momentan nu sunt produse", "nu sunt produse in aceasta",
        "nu a fost gasita nici o inregistrare", "nici o inregistrare", "nu exista produse care sa corespunda",
    )
    private val scriptStyle = Regex("<(script|style|noscript|svg)\\b[\\s\\S]*?</\\1>", RegexOption.IGNORE_CASE)
    private val scriptOnly = Regex("<(script|style)\\b[\\s\\S]*?</\\1>", RegexOption.IGNORE_CASE)

    private fun visibleText(html: String) = fold(Html.text(scriptStyle.replace(html, " ")))

    private val zeroResults = Regex("(?<![\\d.,])0\\s+(?:results?|rezultate|resultados|risultati|resultats|ergebnisse|treffer)\\b|\\b(?:rezultate|results|resultados|risultati|resultats|treffer)\\s*:\\s*0(?![\\d.,])")

    private fun noResults(html: String): Boolean {
        val t = visibleText(html)
        return noResultPhrases.any { t.contains(it) } || zeroResults.containsMatchIn(t)
    }

    private fun mentionsQuery(html: String, tokens: List<String>): Boolean {
        if (tokens.isEmpty()) return true
        val f = fold(html)
        return tokens.any { hasTerm(f, it) }
    }

    private fun priceCount(html: String): Int {
        val t = Html.text(scriptStyle.replace(html, " "))
        return priceRx.findAll(t).count { Regex("[1-9]").containsMatchIn(it.value) }
    }

    private val dynamicRx = Regex("id=\"(__next|__nuxt|app|root)\"|ng-app|data-reactroot|algolia|instantsearch|searchanise|doofinder|klevu|luigisbox|typesense", RegexOption.IGNORE_CASE)
    private fun looksDynamic(html: String) = visibleText(html).length < 1500 || dynamicRx.containsMatchIn(html)

    // ------------------------------------------------------------------ formularul de căutare al site-ului
    private val formRx = Regex("<form\\b([^>]*)>([\\s\\S]*?)</form>", RegexOption.IGNORE_CASE)
    private val inputRx = Regex("<input\\b[^>]*>", RegexOption.IGNORE_CASE)
    private val queryNameRx = Regex("^(q|s|search|query|keyword|keywords|term|searchterm|search_query|text|cauta|cautare|k|kw|fts|string|w|sq|search_text|filter_name|qs)$", RegexOption.IGNORE_CASE)

    suspend fun discover(siteUrl: String): String? {
        val r = Http.getText(siteUrl, TIMEOUT)
        if (!r.ok) return null
        if (!Http.isChallenge(r)) formTemplate(r.body, r.finalUrl ?: siteUrl)?.let { return it }
        return platformTemplate(r.body, r.finalUrl ?: siteUrl)
    }

    private fun platformTemplate(html: String, page: String): String? {
        val u = runCatching { java.net.URI(page) }.getOrNull() ?: return null
        val root = "${u.scheme}://${u.rawAuthority}/"
        fun has(p: String) = Regex(p, RegexOption.IGNORE_CASE).containsMatchIn(html)
        return when {
            has("woocommerce|wc-block|/wp-content/plugins/woocommerce") -> root + "?s={q}&post_type=product"
            has("cdn\\.shopify\\.com|Shopify\\.theme") -> root + "search?q={q}&type=product"
            has("prestashop") -> root + "index.php?controller=search&s={q}"
            has("route=common/home|catalog/view/theme") -> root + "index.php?route=product/search&search={q}"
            has("Magento_|mage/cookies|/static/version\\d+/frontend/") -> root + "catalogsearch/result/?q={q}"
            has("/wp-content/|/wp-includes/") -> root + "?s={q}"
            else -> null
        }
    }

    private fun formTemplate(body: String, page: String): String? {
        var best: String? = null
        var bestScore = -1
        for (fm in formRx.findAll(body)) {
            val attrs = fm.groupValues[1]; val inner = fm.groupValues[2]
            val method = Html.attr("<x $attrs>", "method") ?: "get"
            if (!method.equals("get", true)) continue
            val action = Html.attr("<x $attrs>", "action")
            var qname: String? = null
            var score = 0
            val hidden = mutableListOf<String>()
            for (im in inputRx.findAll(inner)) {
                val tag = im.value
                val name = Html.attr(tag, "name")
                val type = (Html.attr(tag, "type") ?: "text").lowercase()
                if (name.isNullOrEmpty()) continue
                if (type == "hidden") { hidden.add(Http.enc(name) + "=" + Http.enc(Html.attr(tag, "value") ?: "")); continue }
                if (qname != null || (type != "text" && type != "search")) continue
                val ph = fold(Html.attr(tag, "placeholder") ?: "")
                val sc = (if (type == "search") 3 else 0) + (if (queryNameRx.matches(name)) 3 else 0) +
                    (if (Regex("caut|search|such|cherch|busca|cerca|titlu|carte|autor").containsMatchIn(ph)) 2 else 0)
                if (sc >= 2) { qname = name; score = sc }
            }
            if (qname == null) continue
            if (action != null && Regex("login|cont|account|newsletter|subscribe", RegexOption.IGNORE_CASE).containsMatchIn(action)) continue
            var target = Html.resolve(page, if (action.isNullOrEmpty()) page else action) ?: continue
            target = target.substringBefore('#')
            var tpl = target + (if (target.contains("?")) "&" else "?") + Http.enc(qname) + "={q}" +
                (if (hidden.isNotEmpty()) "&" + hidden.filter { !it.startsWith("form_key") && !it.contains("token") }.joinToString("&") else "")
            tpl = tpl.trimEnd('&')
            if (score > bestScore) { bestScore = score; best = tpl }
        }
        return best
    }

    // ------------------------------------------------------------------ interpretarea paginilor HTML
    private val skipHref = listOf("javascript:", "mailto:", "tel:", "#")
    private val navHref = Regex("/search|/cauta|/cautare|/catalogsearch|/tag/|/tags/|/autor|/author|/autori|/categor|/category|/collections?/?$|/login|/cont(/|$)|/account|/cart(/|$)|/basket|/cos(/|$)|cos-adauga|add-to-cart|addtocart|add_to_cart|adauga-in-cos|wishlist|favorit|/compare|/blog/|/sspa/|/gp/help|/customer-reviews", RegexOption.IGNORE_CASE)
    private val genericText = Regex("^(adauga|adaugă|cos|coș|cumpara|cumpără|detalii|vezi|mai mult|citeste|add to (cart|basket)|buy|details|view|more|in den warenkorb|ajouter|aggiungi|comprar|anadir)\\b", RegexOption.IGNORE_CASE)
    private val priceRx = Regex(
        "(?:(?<n3>\\d{1,3}(?:\\.\\d{3})*)(?:\\s?[.,]\\s|\\s[.,]?\\s?)(?<d3>\\d{2})\\s?(?<c3>lei|ron)(?![a-z]))" +
            "|(?:(?<c>€|£|\\$|US\\$|EUR|USD|GBP|RON|CHF)\\s?(?<n>\\d{1,3}(?:[.,\\s]\\d{3})*(?:[.,]\\d{2})|\\d+(?:[.,]\\d{2})?))" +
            "|(?:(?<n2>\\d{1,3}(?:[.\\s]\\d{3})*(?:[.,]\\d{1,2})?|\\d+(?:[.,]\\d{1,2})?)\\s?(?<c2>lei|ron|€|eur|£|\\$|usd|gbp|chf|zł|kč)(?![a-z]))",
        RegexOption.IGNORE_CASE,
    )
    private val outRx = Regex(
        "stoc epuizat|epuizat|lips[aă] (din )?stoc|indisponibil|nu (mai )?este (in|în) stoc|nu e in stoc|nu (mai )?este disponibil|nu mai avem|\\bv[aâ]ndut[aă]?\\b|" +
            "\\bsto[ck]\\s*:?\\s*0(?![\\d.,])|\\b0\\s*(?:buc\\b|bucăți|bucati|exemplare|ex\\.)|cantitate\\s*(?:disponibil[aă]\\s*)?:?\\s*0(?![\\d.,])|\\b0 (?:in|în|on) (?:stoc|stock)|" +
            "out of stock|sold out|currently unavailable|nicht (mehr )?verfügbar|ausverkauft|vergriffen|indisponible|épuisé|esaurito|non disponibile|agotado|no disponible",
        RegexOption.IGNORE_CASE,
    )
    private val inRx = Regex("\\b(?:in stoc|în stoc|stoc limitat|stoc furnizor|disponibil[aă]?|livrare in|livrare în|in stock|add to cart|adauga in cos|adaugă în coș|adauga in co|auf lager|sofort lieferbar|en stock|disponibile|disponible)\\b", RegexOption.IGNORE_CASE)

    private class Anchor(val start: Int, val end: Int, val href: String, val text: String, val extra: String) {
        var score = 0.0; var window = ""; var inAnchor = false; var author = ""; var own = ""; var kindText = ""
    }

    private val badge = Regex("^(?:-?\\d{1,2}\\s?%|sponsored ad\\s?–|sponsored|sponsorizat|vezi detalii|detalii|nou|new|reducere|xmas deals|black friday|lips[aă] stoc|stoc epuizat|epuizat|top|bestseller|promo(?:tie)?|ofert[aă])(?=\\s|$)\\s*", RegexOption.IGNORE_CASE)
    private val imageCaption = Regex("^(?:copert[aă]\\s+(?:produs|c[aă]r[tț]ii)|imagine(?:a)?\\s+(?:produs(?:ului)?|c[aă]r[tț]ii)|fotografia produsului|product image|cover(?: image)?(?: of)?)\\s*[:\\-–]?\\s*|\\s*(?:fotografia produsului|detalii carte|vezi detalii|product image)$", RegexOption.IGNORE_CASE)
    private val spaces = Regex("\\s+")

    private fun titleOf(t0: String): String {
        var t = spaces.replace(t0, " ").trim()
        var prev: String
        do { prev = t; t = badge.replace(t, "").trim() } while (t != prev && t.isNotEmpty())
        t = imageCaption.replace(t, "").trim().trim('\'', '"', '„', '”').trim()
        t = Regex("\\s*\\b(?:copert[aă] produs|fotografia produsului|detalii carte)\\b\\s*", RegexOption.IGNORE_CASE).replace(t, " ").trim()
        val half = t.length / 2
        if (t.length > 8 && t.length % 2 == 1 && t[half] == ' ' && t.substring(0, half) == t.substring(half + 1)) t = t.substring(0, half)
        return t
    }

    private val echoText = Regex("^(search instead for|did you mean|showing results for|ai vrut sa|cauta in schimb|cautati in schimb|meinten sie|stattdessen suchen|vouliez-vous|rechercher plutot|forse cercavi|quisiste decir|buscar en su lugar)\\b")
    private val altRx = Regex("\\balt\\s*=\\s*\"([^\"]*)\"")

    fun parseHtml(html0: String, baseUrl: String, tokens: List<String>, isbn: Boolean): List<StoreHit> {
        val hits = mutableListOf<StoreHit>()
        if (tokens.isEmpty()) return hits
        hits.addAll(parseJsonLd(html0, baseUrl, tokens))
        // titluri care doar repetă căutarea: le golesc, ca să nu se lipească de linkurile din jur
        val echo = tokens.joinToString("[\\s\\-,.]+") { Regex.escape(it) }
        val html = Regex("(<(h[1-6]|strong|b|em|mark|title)\\b[^>]*>)(?:\\s*<[^>/][^>]*>)*\\s*[\"„“”'«»]?\\s*$echo\\s*[\"„“”'«»]?\\s*(?:</[^>]+>\\s*)*?(</\\2>)", RegexOption.IGNORE_CASE)
            .replace(html0, "$1$3")

        val baseHost = rootDomain(Http.hostOf(baseUrl))
        val searchPath = runCatching { java.net.URI(baseUrl).rawPath ?: "" }.getOrDefault("")
        val searchPathNorm = normPath(searchPath)
        val anchors = mutableListOf<Anchor>()
        var pos = 0
        while (true) {
            val a = indexOfTag(html, "<a", pos)
            if (a < 0) break
            val gt = html.indexOf('>', a)
            if (gt < 0) break
            val close = html.indexOf("</a>", gt, ignoreCase = true)
            pos = gt + 1
            if (close < 0 || close - gt > 3000) continue
            val tag = html.substring(a, gt + 1)
            val href = Html.attr(tag, "href")
            if (href.isNullOrEmpty() || skipHref.any { href.startsWith(it, true) }) continue
            val inner = html.substring(gt + 1, close)
            var text = Html.text(inner)
            val extraRaw = (Html.attr(tag, "title") ?: "") + " " + altRx.findAll(inner).joinToString(" ") { it.groupValues[1] }
            val extra = Html.decode(extraRaw).trim()
            if (text.isEmpty()) text = extra
            if (text.isEmpty() || text.length > 400) continue
            val abs = Html.resolve(baseUrl, href) ?: continue
            if (!abs.startsWith("http")) continue
            if (rootDomain(Http.hostOf(abs)) != baseHost) continue
            val uri = runCatching { java.net.URI(abs) }.getOrNull() ?: continue
            val path = uri.rawPath ?: ""
            val query = uri.rawQuery ?: ""
            if ((path == "/" && query.isEmpty()) || navHref.containsMatchIn(path)) continue
            if (path == searchPath && query.isNotEmpty() && tokens.any { fold(runCatching { java.net.URLDecoder.decode(query, "UTF-8") }.getOrDefault(query)).contains(it) }) continue
            if (searchPathNorm.length > 1 && normPath(path) == searchPathNorm) continue
            anchors.add(Anchor(a, close + 4, abs.substringBefore('#'), text, extra))
        }

        val candidates = mutableListOf<Anchor>()
        for (i in anchors.indices) {
            val an = anchors[i]
            if (echoText.containsMatchIn(fold(an.text).trim())) continue
            val ft = fold(an.text + " " + an.extra)
            val hasInAnchor = tokens.count { containsWord(ft, it, true) }
            if (hasInAnchor == 0 && tokens.size > 1 && !isbn) continue
            if (genericText.containsMatchIn(fold(an.text).trim())) continue
            val end = minOf(html.length, an.end + 8000)
            var after = Html.text(scriptOnly.replace(html.substring(an.end, end), " "))
            if (after.length > 600) after = after.substring(0, 600)
            val prevEnd = if (i > 0) anchors[i - 1].end else maxOf(0, an.start - 700)
            val nextStart = if (i + 1 < anchors.size) anchors[i + 1].start else end
            var ownBefore = blockText(html, maxOf(prevEnd, an.start - 700), an.start)
            var ownAfter = blockText(html, an.end, minOf(maxOf(nextStart, an.end), an.end + 3000))
            if (ownBefore.length > 200) ownBefore = ownBefore.substring(ownBefore.length - 200)
            if (ownAfter.length > 300) ownAfter = ownAfter.substring(0, 300)
            val own = fold(an.text + " " + an.extra + " " + ownBefore + " " + ownAfter)
            val score = tokens.count { containsWord(own, it, true) }.toDouble() / tokens.size
            var nextProduct = end
            for (j in i + 1 until anchors.size) if (anchors[j].href != an.href && anchors[j].text.length >= 15) { nextProduct = anchors[j].start; break }
            var productWin = blockText(html, an.end, minOf(maxOf(nextProduct, an.end), an.end + 3000))
            if (productWin.length > 400) productWin = productWin.substring(0, 400)
            val productLike = priceRx.containsMatchIn(productWin) || inRx.containsMatchIn(productWin) || outRx.containsMatchIn(productWin)
            val ok = when {
                isbn -> own.replace("-", "").contains(tokens[0]) && an.text.length >= 3 && (hasInAnchor > 0 || productLike)
                tokens.size == 1 -> hasInAnchor == 1 || (score >= 1 && productLike && an.text.length in 3..150)
                else -> hasInAnchor >= 1 && score >= (if (tokens.size <= 2) 0.99 else 0.66) && (hasInAnchor >= tokens.size || productLike)
            }
            if (!ok) continue
            an.score = score + if (hasInAnchor > 0) 0.2 * hasInAnchor / tokens.size else 0.0
            val approx = tokens.count { !exactWord(own, it, true) && similarWord(own, it, true) }
            if (approx > 0) an.score -= 0.15 * approx / tokens.size
            an.inAnchor = hasInAnchor > 0
            an.window = after
            val blockStart = maxOf(prevEnd, an.start - 700)
            val blockEnd = minOf(maxOf(nextProduct, an.end), an.end + 3000)
            an.author = extractAuthor(html.substring(blockStart, maxOf(blockStart, blockEnd)), productWin)
            an.own = own
            an.kindText = an.text + " " + an.extra + " " + productWin + " " + an.href
            candidates.add(an)
        }

        for ((_, group) in candidates.groupBy { it.href.trimEnd('/') }) {
            val best = group.sortedWith(compareByDescending<Anchor> { it.score }.thenByDescending { minOf(it.text.length, 160) }).first()
            val title = group.map { titleOf(it.text) }.filter { it.isNotEmpty() && it.length <= 220 }
                .sortedWith(compareByDescending<String> { t -> tokens.count { tok -> containsWord(fold(t), tok) } }.thenByDescending { it.length })
                .firstOrNull() ?: titleOf(best.text)
            val hit = StoreHit().apply {
                this.title = clean(title); url = best.href; this.score = best.score; titleMatch = group.any { it.inAnchor }
                author = group.map { it.author }.firstOrNull { it.isNotEmpty() } ?: ""
                context = best.own
                kind = detectKind(group.joinToString(" ") { it.kindText })
            }
            val nextStart = anchors.firstOrNull { it.start > best.end && it in candidates && it.href != best.href }?.start ?: -1
            var localWin = best.window
            if (nextStart > 0) {
                val len = minOf(localWin.length, maxOf(40, Html.text(html.substring(best.end, minOf(nextStart, best.end + 8000))).length))
                localWin = localWin.substring(0, len)
            }
            priceRx.find(localWin)?.let { hit.price = normalizePrice(it) }
            val first = group.minByOrNull { it.start }!!
            val (card, cardHtml) = cardText(html, first, candidates)
            var cp = if (card.isNotEmpty()) priceRx.find(card) else null
            if (cp != null && Regex("\\b(?:PRP|pre[tț] vechi|pre[tț] recomandat|RRP)\\s*:?\\s*$", RegexOption.IGNORE_CASE)
                    .containsMatchIn(card.substring(maxOf(0, cp.range.first - 12), cp.range.first))) {
                cp.next()?.let { cp = it }
            }
            val cardOut = outRx.containsMatchIn(card) || soldOutImage.containsMatchIn(cardHtml)
            if (cardOut || cp != null || inRx.containsMatchIn(card)) {
                hit.price = cp?.let { normalizePrice(it) } ?: ""
                hit.inStock = !(cardOut || group.any { outRx.containsMatchIn(it.text) })
            } else if (outRx.containsMatchIn(localWin) || group.any { outRx.containsMatchIn(it.text) }) hit.inStock = false
            else if (inRx.containsMatchIn(localWin) || hit.price.isNotEmpty()) hit.inStock = true
            val existing = hits.firstOrNull { sameUrl(it.url, hit.url) }
            if (existing == null) hits.add(hit)
            else {
                if (existing.price.isEmpty()) existing.price = hit.price
                if (existing.inStock == null) existing.inStock = hit.inStock
            }
        }
        return hits
    }

    private val cardOpen = Regex("<(div|li|article|section|tr)\\b[^>]*\\bclass\\s*=\\s*[\"'][^\"']*\\b(?:product|produs|item|card)[^\"']*[\"']", RegexOption.IGNORE_CASE)
    private val soldOutImage = Regex("<img\\b[^>]*\\b(?:src|alt|title)\\s*=\\s*[\"'][^\"']*(?:sold[-_ ]?out|out[-_ ]?of[-_ ]?stock|epuizat|nueste|nu[-_ ]este[-_ ]in[-_ ]stoc|indisponibil)", RegexOption.IGNORE_CASE)

    /** Textul cardului de produs în care stă linkul (cel mai larg element „product/item/card” fără alt produs). */
    private fun cardText(html: String, an: Anchor, products: List<Anchor>): Pair<String, String> {
        val from = maxOf(0, an.start - 2500)
        val ms = cardOpen.findAll(html.substring(from, an.start)).toList()
        var best = ""; var bestHtml = ""
        for (k in ms.indices.reversed()) {
            val start = from + ms[k].range.first
            val end = elementEnd(html, start, ms[k].groupValues[1], start + 8000)
            if (end < 0 || end < an.end) continue
            val other = products.any { it.start >= start && it.end <= end && !it.href.trimEnd('/').equals(an.href.trimEnd('/'), true) }
            if (other) break
            val visible = stripHidden(html.substring(start, end))
            val t = blockText(visible, 0, visible.length)
            if (t.length > 1500) break
            best = t; bestHtml = visible
        }
        return best to bestHtml
    }

    private val hiddenOpen = Regex("<(div|span|p|li|section)\\b[^>]*(?:\\bclass\\s*=\\s*[\"'](?:[^\"']*\\s)?(?:hidden|d-none|is-hidden|hide)(?:\\s[^\"']*)?[\"']|\\bstyle\\s*=\\s*[\"'][^\"']*display\\s*:\\s*none|\\shidden(?=[\\s>]))[^>]*>", RegexOption.IGNORE_CASE)

    private fun stripHidden(html0: String): String {
        var html = html0
        repeat(50) {
            val m = hiddenOpen.find(html) ?: return html
            val end = elementEnd(html, m.range.first, m.groupValues[1], html.length)
            if (end < 0) return html
            val close = html.indexOf('>', end)
            html = html.removeRange(m.range.first, if (close < 0) html.length else close + 1)
        }
        return html
    }

    private fun elementEnd(html: String, start: Int, tag: String, limit0: Int): Int {
        val limit = minOf(limit0, html.length)
        val rx = Regex("<(/?)$tag\\b", RegexOption.IGNORE_CASE)
        var depth = 0
        for (m in rx.findAll(html.substring(start, limit))) {
            if (m.groupValues[1].isEmpty()) depth++
            else if (--depth == 0) return start + m.range.first
        }
        return -1
    }

    private fun blockText(html: String, start: Int, end: Int): String =
        if (end <= start) "" else Html.text(scriptOnly.replace(html.substring(start, end), " "))

    private fun normPath(path: String): String =
        runCatching { fold(java.net.URLDecoder.decode(path, "UTF-8")).trimEnd('/') }.getOrDefault(path)   // „+” devine spațiu

    private fun indexOfTag(html: String, tag: String, from0: Int): Int {
        var from = from0
        while (true) {
            val i = html.indexOf(tag, from, ignoreCase = true)
            if (i < 0 || i + tag.length >= html.length) return -1
            val c = html[i + tag.length]
            if (c == ' ' || c == '\n' || c == '\r' || c == '\t') return i
            from = i + tag.length
        }
    }

    private fun clean(t0: String): String {
        val t = spaces.replace(t0, " ").trim()
        return if (t.length > 200) t.substring(0, 197) + "…" else t
    }

    private fun sameUrl(a: String, b: String) = a.trimEnd('/').equals(b.trimEnd('/'), true)

    private fun rootDomain(host: String): String {
        val p = host.lowercase().split('.')
        if (p.size <= 2) return host.lowercase()
        val last2 = p[p.size - 2] + "." + p[p.size - 1]
        if (p[p.size - 2].length <= 3 && (p[p.size - 2] == "co" || p[p.size - 2] == "com" || p[p.size - 2] == "org")) return p[p.size - 3] + "." + last2
        return last2
    }

    private fun normalizePrice(m: MatchResult): String {
        val g = m.groups as MatchNamedGroupCollection
        g["n3"]?.let { return it.value + "," + g["d3"]!!.value + " lei" }
        val n = (g["n"] ?: g["n2"])?.value ?: ""
        var c = (g["c"] ?: g["c2"])?.value ?: ""
        if (c.equals("lei", true) || c.equals("ron", true)) c = "lei"
        return (n.trim() + " " + c).trim()
    }

    // ------------------------------------------------------------------ autor, tip, filtrul după titlu sau autor
    private val authorElem = Regex("<(\\w+)\\b[^>]*\\b(?:class|itemprop|id)\\s*=\\s*[\"'][^\"']*(?:author|autor|brand|manufacturer|creator|contributor|writer|scriitor|verfasser|auteur|autore)[^\"']*[\"'][^>]*>([\\s\\S]{0,400}?)</\\1>", RegexOption.IGNORE_CASE)
    private val authorLink = Regex("<a\\b[^>]*href\\s*=\\s*[\"'][^\"']*(?:/autori?/|/autor-|/authors?/|/author-|/contributors?/|/scriitori?/|/autoren/|/auteurs?/|[?&](?:autor|author|manufacturer_id|brand)=)[^\"']*[\"'][^>]*>([\\s\\S]{0,200}?)</a>", RegexOption.IGNORE_CASE)
    private val authorLabel = Regex("(?:^|[\\s|•·,;(])(?:autor(?:i|ul)?|author(?:s)?|de|by|von|par|di|por|scris de|written by)\\s*:?\\s+([A-ZĂÂÎȘŞȚŢÄÖÜÉÈ][\\w.\\-' ăâîșşțţäöüéèáíóúñ]{2,60}?)(?=\\s*(?:$|[|•·;(\\n]|\\d|lei|ron|€|\\$|editura|publisher|isbn|an |pret|preț))")

    private fun extractAuthor(blockHtml: String, blockText: String): String {
        val found = mutableListOf<String>()
        for (m in authorElem.findAll(blockHtml)) {
            val t = Regex("^(autor(i|ul)?|author(s)?|de|by|von|par)\\s*:?\\s*", RegexOption.IGNORE_CASE).replace(Html.text(m.groupValues[2]).trim(), "").trim()
            if (t.length in 3..80) found.add(t)
        }
        for (m in authorLink.findAll(blockHtml)) {
            val t = Html.text(m.groupValues[1]).trim()
            if (t.length in 3..80) found.add(t)
        }
        if (found.isEmpty()) authorLabel.find(blockText)?.let { found.add(it.groupValues[1].trim()) }
        return found.distinct().take(3).joinToString(", ")
    }

    private val ebookRx = Regex("\\b(?:e-?books?|epub|kindle|carte electronic[aă]|carte digital[aă]|format (?:electronic|digital)|e-?carte|digitale ausgabe|livre num[ée]rique|libro digitale|libro electr[oó]nico|pdf)\\b", RegexOption.IGNORE_CASE)
    private val audioRx = Regex("\\b(?:audiobook|audio ?book|carte audio|audiocarte|h[öo]rbuch|livre audio|audiolibro|audible)\\b", RegexOption.IGNORE_CASE)
    private val physRx = Regex("\\b(?:paperback|hardcover|hardback|softcover|bro[sș]at[aă]?|cartonat[aă]?|copert[aă]|taschenbuch|gebunden|broch[ée]|reli[ée]|tapa (?:blanda|dura)|copertina|mass market)\\b", RegexOption.IGNORE_CASE)

    private fun detectKind(text: String): String {
        val eb = ebookRx.containsMatchIn(text); val ph = physRx.containsMatchIn(text); val au = audioRx.containsMatchIn(text)
        return when { eb && ph -> "fizic+ebook"; eb -> "ebook"; au && !ph -> "audio"; ph -> "fizic"; else -> "" }
    }

    private fun defaultKind(store: Store): String {
        val n = fold(store.name + " " + store.domain)
        return if (n.contains("kobo") || n.contains("e-book") || n.contains("ebook")) "ebook" else "fizic"
    }

    private val titleWords = setOf("si", "sau", "despre", "pentru", "istoria", "opere", "the", "of", "and", "on", "in", "la", "de", "din", "cu", "und", "der", "die", "das", "et", "le", "les", "il", "vol", "volumul", "editia", "carte")

    private fun sides(title: String): List<String>? {
        val m = Regex("^(.+?)\\s+(?:[-–—/|]|de|by|von|par)\\s+(.+)$").find(title) ?: return null
        return listOf(m.groupValues[1].trim(), m.groupValues[2].trim())
    }

    private fun nameLike(s: String): Boolean {
        val words = s.split(Regex("[\\s,]+")).filter { it.isNotEmpty() }
        if (words.isEmpty() || words.size > 5) return false
        return words.all { w -> fold(w) !in titleWords && (w[0].isUpperCase() || w[0].isDigit()) }
    }

    private fun hasAll(text: String, tokens: List<String>): Boolean {
        if (tokens.isEmpty()) return true
        val f = fold(text)
        val n = tokens.count { containsWord(f, it) }
        return if (tokens.size >= 4) n >= Math.ceil(tokens.size * 0.8) else n == tokens.size
    }

    private fun hasTitle(text: String, tokens: List<String>): Boolean {
        if (!hasAll(text, tokens)) return false
        val f = fold(text)
        val fuzzy = tokens.count { !exactWord(f, it, false) && similarWord(f, it, false) }
        return fuzzy <= (if (tokens.size <= 2) 1 else tokens.size / 2)
    }

    private fun titlePart(h: StoreHit): String {
        val t = Regex("\\s+—\\s+.*$").replace(h.title, "")
        val s = sides(t) ?: return t
        val l = nameLike(s[0]); val r = nameLike(s[1])
        val af = fold(h.author)
        if (l && r && af.isNotEmpty()) {
            if (af.contains(fold(s[0])) || fold(s[0]).contains(af)) return s[1]
            if (af.contains(fold(s[1])) || fold(s[1]).contains(af)) return s[0]
            return t
        }
        if (l && !r) return s[1]
        if (r && !l) return s[0]
        return t
    }

    private fun applyMode(hits: List<StoreHit>, q: StoreQuery): List<StoreHit> {
        if (q.mode == StoreQuery.ANYWHERE) return hits
        val tt = TextMatch.tokens(q.title)
        val at = TextMatch.tokens(q.author)
        val noAuthors = at.isNotEmpty() && hits.isNotEmpty() && hits.all { it.author.isEmpty() }
        return hits.filter { h ->
            val tp = titlePart(h)
            val authorOk = when {
                at.isEmpty() -> true
                hasAll(h.author, at) -> true
                else -> {
                    val s = sides(Regex("\\s+—\\s+").replace(h.title, " - "))
                    val inNameSide = s != null && s.any { sd -> nameLike(sd) && hasAll(sd, at) && fold(sd) != fold(tp) }
                    inNameSide || (h.author.isEmpty() && !hasAll(h.title, at) && hasAll(h.context, at))
                }
            }
            if (q.mode == StoreQuery.AUTHOR_ONLY) return@filter authorOk
            val titleOk = hasTitle(tp, tt)
            if (q.mode == StoreQuery.TITLE_ONLY) return@filter titleOk
            if (titleOk && !authorOk && !hasAll(h.title + " " + h.context, at) && noAuthors &&
                fold(tp).split(' ').count { it.isNotEmpty() } <= tt.size + 4) {
                if (!h.detail.contains("autorul")) h.detail = (if (h.detail.isNotEmpty()) h.detail + "; " else "") + "magazinul nu afișează autorul; verifică pe pagina cărții"
                return@filter true
            }
            titleOk && (authorOk || hasAll(h.title + " " + h.context, at))
        }
    }

    // ------------------------------------------------------------------ JSON-LD (schema.org Product / Book)
    private val ldRx = Regex("<script[^>]+application/ld\\+json[^>]*>([\\s\\S]*?)</script>", RegexOption.IGNORE_CASE)

    private fun parseJsonLd(html: String, baseUrl: String, tokens: List<String>): List<StoreHit> {
        val hits = mutableListOf<StoreHit>()
        for (m in ldRx.findAll(html)) {
            val root = runCatching { JSONTokener(m.groupValues[1].trim()).nextValue() }.getOrNull() ?: continue
            walk(root, baseUrl, tokens, hits, 0)
        }
        return hits
    }

    private fun s(d: JSONObject?, k: String): String {
        if (d == null || !d.has(k) || d.isNull(k)) return ""
        return when (val v = d.get(k)) {
            is JSONObject -> s(v, "name")
            is JSONArray -> (0 until v.length()).map { i -> v.opt(i).let { x -> if (x is JSONObject) s(x, "name") else x?.toString() ?: "" } }.joinToString(", ")
            else -> v.toString()
        }
    }

    private fun walk(node: Any?, baseUrl: String, tokens: List<String>, hits: MutableList<StoreHit>, depth: Int) {
        if (node == null || depth > 8) return
        if (node is JSONArray) { for (i in 0 until node.length()) walk(node.opt(i), baseUrl, tokens, hits, depth + 1); return }
        val d = node as? JSONObject ?: return
        val type = s(d, "@type")
        if (Regex("\\b(Product|Book|IndividualProduct)\\b").containsMatchIn(type) && s(d, "name").isNotEmpty()) {
            val name = Html.text(s(d, "name"))
            val author = s(d, "author") + " " + s(d, "brand")
            val score = matchScore(tokens, fold(name + " " + author + " " + s(d, "isbn") + " " + s(d, "gtin13")))
            if (score >= (if (tokens.size <= 2) 0.99 else 0.66)) {
                val hit = StoreHit().apply {
                    title = clean(name + if (author.isNotBlank()) " — " + author.trim() else "")
                    this.score = score + 0.3
                    this.author = s(d, "author").trim()
                    val fmt = s(d, "bookFormat")
                    kind = when {
                        fmt.contains("EBook") -> "ebook"; fmt.contains("Audiobook") -> "audio"
                        fmt.contains("Paperback") || fmt.contains("Hardcover") -> "fizic"; else -> detectKind(name)
                    }
                    url = Html.resolve(baseUrl, s(d, "url")) ?: ""
                }
                val offers = d.opt("offers")
                val od = offers as? JSONObject ?: (offers as? JSONArray)?.optJSONObject(0)
                if (od != null) {
                    val price = s(od, "price").ifEmpty { s(od, "lowPrice") }
                    if (price.isNotEmpty()) hit.price = price + " " + s(od, "priceCurrency").replace("RON", "lei")
                    val av = s(od, "availability")
                    if (av.contains("OutOfStock") || av.contains("SoldOut") || av.contains("Discontinued")) hit.inStock = false
                    else if (av.contains("InStock") || av.contains("LimitedAvailability") || av.contains("PreOrder")) hit.inStock = true
                    if (hit.url.isEmpty()) hit.url = Html.resolve(baseUrl, s(od, "url")) ?: ""
                }
                if (hit.url.isNotEmpty() && hits.none { sameUrl(it.url, hit.url) }) hits.add(hit)
            }
        }
        val keys = d.keys()
        while (keys.hasNext()) {
            val v = d.opt(keys.next())
            if (v is JSONArray || v is JSONObject) walk(v, baseUrl, tokens, hits, depth + 1)
        }
    }

    private fun parseShopify(body: String, site: String, tokens: List<String>): List<StoreHit> {
        val products = JSONObject(body).optJSONObject("resources")?.optJSONObject("results")?.optJSONArray("products") ?: return emptyList()
        val hits = mutableListOf<StoreHit>()
        for (i in 0 until products.length()) {
            val p = products.optJSONObject(i) ?: continue
            val title = s(p, "title")
            val score = matchScore(tokens, fold(title + " " + s(p, "vendor") + " " + Html.text(s(p, "body"))))
            if (score < 0.66) continue
            hits.add(StoreHit().apply {
                this.title = clean(title); url = Html.resolve(site, s(p, "url").substringBefore('?')) ?: site; this.score = score; author = s(p, "vendor")
                s(p, "price").takeIf { it.isNotEmpty() }?.let { price = "$it lei" }
                s(p, "available").takeIf { it.isNotEmpty() }?.let { inStock = it.equals("true", true) }
            })
        }
        return hits
    }
}
