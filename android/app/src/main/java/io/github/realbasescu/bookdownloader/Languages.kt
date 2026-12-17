package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import org.json.JSONArray
import java.util.concurrent.ConcurrentHashMap

/** Limbile cărților: recunoaște limba scrisă în orice formă (English, eng, en, engleză…), ca în versiunea Windows. */
object Languages {
    /** Filtrul de limbă din pagina Cărți: numele afișat și codul ISO 639-1 (null = orice limbă). */
    val OPTIONS = listOf(
        "Orice limbă" to null, "Română" to "ro", "Engleză" to "en", "Germană" to "de", "Franceză" to "fr", "Italiană" to "it",
        "Spaniolă" to "es", "Portugheză" to "pt", "Rusă" to "ru", "Maghiară" to "hu", "Latină" to "la", "Greacă" to "el", "Polonă" to "pl",
    )

    // codul ISO 639-1, numele în română, apoi toate formele în care îl scriu sursele
    private val TABLE = listOf(
        listOf("ro", "Română", "rum", "ron", "mol", "romanian", "romana", "rumanisch", "roumain", "rumeno", "rumano", "moldavian", "moldovan", "moldoveneasca", "румынский"),
        listOf("en", "Engleză", "eng", "english", "engleza", "englisch", "anglais", "inglese", "ingles", "английский"),
        listOf("de", "Germană", "ger", "deu", "gmh", "goh", "german", "germana", "deutsch", "allemand", "tedesco", "aleman", "alemao", "немецкий"),
        listOf("fr", "Franceză", "fre", "fra", "frm", "fro", "french", "franceza", "francais", "franzosisch", "francese", "frances", "французский"),
        listOf("it", "Italiană", "ita", "italian", "italiana", "italiano", "italien", "italienisch", "итальянский"),
        listOf("es", "Spaniolă", "spa", "spanish", "spaniola", "espanol", "castellano", "castilian", "espagnol", "spanisch", "spagnolo", "espanhol", "испанский"),
        listOf("pt", "Portugheză", "por", "portuguese", "portugheza", "portugues", "portugais", "portugiesisch", "portoghese", "португальский"),
        listOf("ru", "Rusă", "rus", "russian", "rusa", "русский", "russe", "russisch", "russo", "ruso"),
        listOf("pl", "Polonă", "pol", "polish", "polona", "polski", "polonais", "polnisch", "polacco", "polaco"),
        listOf("hu", "Maghiară", "hun", "hungarian", "maghiara", "magyar", "hongrois", "ungarisch", "ungherese", "hungaro"),
        listOf("nl", "Olandeză", "dut", "nld", "dutch", "olandeza", "nederlands", "flemish", "neerlandais", "niederlandisch", "olandese", "holandes"),
        listOf("cs", "Cehă", "cze", "ces", "czech", "ceha", "cestina", "tcheque", "tschechisch", "ceco", "checo"),
        listOf("sk", "Slovacă", "slo", "slk", "slovak", "slovaca", "slovencina"),
        listOf("uk", "Ucraineană", "ukr", "ukrainian", "ucraineana", "украинский", "українська"),
        listOf("el", "Greacă", "gre", "ell", "grc", "greek", "greaca", "ancient greek", "modern greek", "ελληνικα", "grec", "griechisch", "greco", "griego"),
        listOf("tr", "Turcă", "tur", "ota", "turkish", "turca", "turkce", "turc", "turkisch", "turco"),
        listOf("sv", "Suedeză", "swe", "swedish", "suedeza", "svenska", "suedois", "schwedisch", "svedese", "sueco"),
        listOf("la", "Latină", "lat", "latin", "latina", "latein", "latino"),
        listOf("no", "Norvegiană", "nor", "nob", "nno", "nb", "nn", "norwegian", "norvegiana", "norsk", "bokmal", "nynorsk"),
        listOf("da", "Daneză", "dan", "danish", "daneza", "dansk", "danois", "danisch"),
        listOf("fi", "Finlandeză", "fin", "finnish", "finlandeza", "suomi", "finnois", "finnisch"),
        listOf("bg", "Bulgară", "bul", "bulgarian", "bulgara", "български", "bulgare", "bulgarisch"),
        listOf("sr", "Sârbă", "srp", "scc", "serbian", "sarba", "srpski", "српски"),
        listOf("hr", "Croată", "hrv", "scr", "croatian", "croata", "hrvatski"),
        listOf("sh", "Sârbo-croată", "hbs", "serbo-croatian", "sarbo-croata"),
        listOf("bs", "Bosniacă", "bos", "bosnian", "bosniaca"),
        listOf("sl", "Slovenă", "slv", "slovenian", "slovene", "slovena", "slovenscina"),
        listOf("mk", "Macedoneană", "mac", "mkd", "macedonian", "macedoneana"),
        listOf("sq", "Albaneză", "alb", "sqi", "albanian", "albaneza", "shqip"),
        listOf("be", "Belarusă", "bel", "belarusian", "byelorussian", "belarusa"),
        listOf("lt", "Lituaniană", "lit", "lithuanian", "lituaniana", "lietuviu"),
        listOf("lv", "Letonă", "lav", "latvian", "letona", "latviesu"),
        listOf("et", "Estonă", "est", "estonian", "estona", "eesti"),
        listOf("is", "Islandeză", "ice", "isl", "icelandic", "islandeza", "islenska"),
        listOf("ga", "Irlandeză", "gle", "irish", "irlandeza", "gaeilge"),
        listOf("cy", "Galeză", "wel", "cym", "welsh", "galeza", "cymraeg"),
        listOf("ca", "Catalană", "cat", "catalan", "catalana"),
        listOf("eu", "Bască", "baq", "eus", "basque", "basca", "euskara"),
        listOf("gl", "Galiciană", "glg", "galician", "galiciana", "galego"),
        listOf("eo", "Esperanto", "epo", "esperanto"),
        listOf("ja", "Japoneză", "jpn", "japanese", "japoneza", "日本語"),
        listOf("zh", "Chineză", "chi", "zho", "chinese", "chineza", "mandarin", "中文"),
        listOf("ko", "Coreeană", "kor", "korean", "coreeana", "한국어"),
        listOf("ar", "Arabă", "ara", "arabic", "araba", "العربية"),
        listOf("he", "Ebraică", "heb", "iw", "hebrew", "ebraica", "עברית"),
        listOf("yi", "Idiș", "yid", "yiddish", "idis"),
        listOf("fa", "Persană", "per", "fas", "persian", "farsi", "persana"),
        listOf("hi", "Hindi", "hin", "hindi"),
        listOf("sa", "Sanscrită", "san", "sanskrit", "sanscrita"),
        listOf("hy", "Armeană", "arm", "hye", "armenian", "armeana"),
        listOf("ka", "Georgiană", "geo", "kat", "georgian", "georgiana"),
        listOf("az", "Azeră", "aze", "azerbaijani", "azera"),
        listOf("kk", "Kazahă", "kaz", "kazakh", "kazaha"),
        listOf("id", "Indoneziană", "ind", "indonesian", "indoneziana", "bahasa indonesia"),
        listOf("ms", "Malaeză", "may", "msa", "malay", "malaeza"),
        listOf("vi", "Vietnameză", "vie", "vietnamese", "vietnameza"),
        listOf("th", "Thailandeză", "tha", "thai", "thailandeza"),
        listOf("bn", "Bengaleză", "ben", "bengali", "bengaleza"),
        listOf("ur", "Urdu", "urd", "urdu"),
        listOf("ta", "Tamilă", "tam", "tamil", "tamila"),
        listOf("af", "Afrikaans", "afr", "afrikaans"),
        listOf("sw", "Swahili", "swa", "swahili"),
        listOf("cu", "Slavonă", "chu", "church slavic", "church slavonic", "old church slavonic", "slavona"),
        listOf("mul", "Mai multe limbi", "multiple languages", "multilingual", "multilingv", "polyglot"),
    )

    private val unknown = setOf("und", "zxx", "unknown", "undetermined", "n/a", "na", "none", "null", "-", "?", "nedeterminata", "modern", "ancient", "old", "middle")

    private val index: Map<String, List<String>> by lazy {
        val d = HashMap<String, List<String>>()
        for (row in TABLE) {
            d.putIfAbsent(row[0], row)
            for (i in 1 until row.size) d.putIfAbsent(TextMatch.fold(row[i]), row)
        }
        d
    }

    private fun lookup(part: String): List<String>? {
        val t = TextMatch.fold(part).trim().trim('.', '"', '\'', '[', ']')
        if (t.isEmpty() || t in unknown) return null
        index[t]?.let { return it }
        Regex("^([a-z]{2,3})[-_][a-z0-9]{2,8}$").find(t)?.let { m -> index[m.groupValues[1]]?.let { return it } }
        val w = Regex("^(?:limba|in|en|the)\\s+|\\s+(?:language|lang|sprache|langue)$").replace(t, "")
        if (w != t) index[w]?.let { return it }
        return null
    }

    private fun parts(raw: String?): List<String> {
        val s = Regex("\\([^)]*\\)|\\[[^\\]]*]").replace(raw ?: "", " ")
        return s.split(Regex("\\s*(?:[,;/|+&]|\\band\\b|\\bși\\b|\\bsi\\b)\\s*")).map { it.trim() }.filter { it.isNotEmpty() }
    }

    /** Codurile ISO 639-1 ale limbilor dintr-un text de catalog („ita”, „Spanish”, „fre, eng”, „en-US”, „română”). */
    fun codes(raw: String?): List<String> {
        val list = mutableListOf<String>()
        for (p in parts(raw)) lookup(p)?.let { if (it[0] !in list) list.add(it[0]) }
        return list
    }

    fun name(code: String?): String? = lookup(code ?: "")?.get(1)

    /** „spa” → „Spaniolă”, „fre, eng” → „Franceză, Engleză”; „und” devine gol. */
    fun display(raw: String?): String {
        if (raw.isNullOrBlank()) return ""
        val names = mutableListOf<String>()
        for (p in parts(raw)) {
            val row = lookup(p)
            val n = if (row != null) row[1] else {
                val f = TextMatch.fold(p).trim()
                if (f.isEmpty() || f in unknown) continue
                if (p.length <= 3) p.uppercase() else p.replaceFirstChar { it.uppercase() }
            }
            if (n !in names) names.add(n)
        }
        return names.joinToString(", ")
    }

    /** Limba unei cărți: cea declarată de sursă sau, lipsind, ghicită din titlu (marcată așa). */
    fun displayFor(declared: String?, title: String?, mark: Boolean = false): String {
        val d = display(declared)
        if (d.isNotEmpty()) return d
        val g = TopicFilter.guess(title) ?: return ""
        val n = name(g) ?: g
        return if (mark) "$n (după titlu)" else n
    }

    /** Cartea e în limba cu codul dat (null = orice limbă). Fără limbă declarată se ghicește din titlu; necunoscută = nu trece. */
    fun matches(declared: String?, title: String?, code: String?): Boolean {
        if (code == null) return true
        val c = codes(declared).filter { it != "mul" }
        if (c.isNotEmpty()) return code in c
        val g = TopicFilter.guess(title) ?: return false
        return g == code
    }
}

/** O limbă în care se poate traduce o căutare. Download = cuvântul folosit pe site-urile din acea limbă. */
class Lang(val code: String, val name: String, val iso3: String, val region: String, val download: String) {
    companion object {
        val ALL = listOf(
            Lang("ro", "Română", "rum", "ro-ro", "descarca"),
            Lang("en", "Engleză", "eng", "us-en", "download"),
            Lang("de", "Germană", "ger", "de-de", "herunterladen"),
            Lang("fr", "Franceză", "fre", "fr-fr", "télécharger"),
            Lang("it", "Italiană", "ita", "it-it", "scaricare"),
            Lang("es", "Spaniolă", "spa", "es-es", "descargar"),
            Lang("pt", "Portugheză", "por", "pt-pt", "baixar"),
            Lang("ru", "Rusă", "rus", "ru-ru", "скачать"),
            Lang("pl", "Polonă", "pol", "pl-pl", "pobierz"),
            Lang("hu", "Maghiară", "hun", "hu-hu", "letöltés"),
            Lang("nl", "Olandeză", "dut", "nl-nl", "downloaden"),
            Lang("cs", "Cehă", "cze", "cz-cs", "stáhnout"),
            Lang("uk", "Ucraineană", "ukr", "ua-uk", "завантажити"),
            Lang("el", "Greacă", "gre", "gr-el", "κατέβασμα"),
            Lang("tr", "Turcă", "tur", "tr-tr", "indir"),
            Lang("sv", "Suedeză", "swe", "se-sv", "ladda ner"),
            Lang("la", "Latină", "lat", "", "pdf"),
        )

        fun find(code: String?) = ALL.firstOrNull { it.code.equals(code, true) }
    }
}

/** O formulare a căutării într-o limbă. */
class TopicQuery(var lang: String, val text: String, val original: Boolean = false)

/**
 * Filtrul rezultatelor tematice: limba (declarată sau ghicită din titlu) trebuie să fie una dintre cele alese, iar titlul
 * trebuie să conțină cuvintele temei în una dintre formulări (port al TopicFilter din versiunea Windows).
 */
object TopicFilter {
    private val stop = mapOf(
        "ro" to listOf("si", "in", "de", "la", "cu", "pe", "din", "pentru", "a", "al", "ale", "ai", "o", "un", "una", "unei", "unui", "despre", "sau", "ca", "care", "ce", "este", "sunt", "lui", "lor", "intre", "prin", "spre", "fara", "asupra", "dupa", "catre", "le", "isi", "se"),
        "en" to listOf("the", "of", "and", "in", "on", "for", "to", "a", "an", "with", "by", "from", "about", "at", "as", "is", "are", "into", "its", "their", "how", "what", "why", "or"),
        "de" to listOf("der", "die", "das", "und", "in", "im", "von", "zu", "zur", "zum", "mit", "fur", "auf", "den", "dem", "des", "ein", "eine", "einer", "uber", "oder"),
        "fr" to listOf("le", "la", "les", "de", "des", "du", "et", "en", "un", "une", "pour", "dans", "sur", "par", "avec", "au", "aux", "l", "d", "ou"),
        "es" to listOf("el", "la", "los", "las", "de", "del", "y", "en", "un", "una", "para", "por", "con", "sobre", "o"),
        "it" to listOf("il", "lo", "la", "i", "gli", "le", "di", "del", "della", "e", "in", "un", "una", "per", "con", "su", "da", "o"),
        "pt" to listOf("o", "a", "os", "as", "de", "do", "da", "dos", "das", "e", "em", "um", "uma", "para", "por", "com", "sobre"),
    )
    private val allStop by lazy { stop.values.flatten().toSet() }

    private val marks = mapOf(
        "ro" to setOf("si", "din", "pentru", "despre", "unei", "unui", "lui", "catre", "asupra", "intre", "sau", "este", "sunt"),
        "en" to setOf("the", "of", "and", "for", "with", "from", "how", "what", "why", "is", "are", "its", "their", "an"),
        "fr" to setOf("le", "les", "des", "du", "et", "une", "pour", "dans", "sur", "avec", "aux", "nous", "vous", "est", "qui", "que", "au", "comment", "pourquoi", "quand", "sommes", "sont", "etre", "notre", "nos", "leur", "leurs", "ces", "cette", "pas", "ou", "malgre", "chez", "selon", "entre", "sans", "tout", "tous"),
        "de" to setOf("der", "die", "das", "und", "fur", "mit", "von", "zur", "zum", "uber", "ein", "eine", "im", "ist", "wie"),
        "es" to setOf("el", "los", "las", "del", "y", "para", "por", "como", "una", "sobre"),
        "it" to setOf("il", "della", "delle", "degli", "gli", "per", "nel", "nella", "di", "dei"),
        "pt" to setOf("do", "da", "dos", "das", "em", "com", "uma", "pelo", "pela", "nao", "ao", "aos"),
    )

    fun codes(raw: String?) = Languages.codes(raw).filter { it != "mul" }

    private fun words(s: String?) = TextMatch.fold(s ?: "").split(Regex("[^a-z0-9]+")).filter { it.isNotEmpty() }

    private val roEnding = Regex("(?:ului|ilor|elor|iunea|iunii|tatea|tatii|urile|urilor|ismul)$")

    /** Limba unui titlu, din cuvintele și literele lui; null când nu e clar. */
    fun guess(title: String?, ignore: Collection<String>? = null): String? {
        var t = title ?: ""
        val bare = Regex("\\([^)]*\\)|\\[[^\\]]*]").replace(t, " ")
        if (Regex("\\p{L}{3}").containsMatchIn(bare)) t = bare
        if (Regex("[ășşțţĂȘŞȚŢ]").containsMatchIn(t)) return "ro"
        if (Regex("[äöüßÄÖÜ]").containsMatchIn(t)) return "de"
        if (Regex("[ñ¿¡]").containsMatchIn(t)) return "es"
        if (Regex("[ãõÃÕ]").containsMatchIn(t)) return "pt"
        if (Regex("[èêœÈÊŒëïÿ]").containsMatchIn(t)) return "fr"
        val ws = words(t.replace("’", "'").replace("'", " ")).filter { ignore == null || it !in ignore }
        val score = marks.mapValues { (_, v) -> ws.count { it in v } }.toMutableMap()
        if (Regex("[éÉàÀôÔûÛù]").containsMatchIn(t)) { score["fr"] = score["fr"]!! + 1; if (Regex("[éÉ]").containsMatchIn(t)) score["es"] = score["es"]!! + 1 }
        if (Regex("[çÇ]").containsMatchIn(t)) { score["fr"] = score["fr"]!! + 1; score["pt"] = score["pt"]!! + 1 }
        if (Regex("[íóúáÍÓÚÁ]").containsMatchIn(t)) { score["es"] = score["es"]!! + 1; score["pt"] = score["pt"]!! + 1 }
        if (Regex("[ìòÌÒ]").containsMatchIn(t)) score["it"] = score["it"]!! + 1
        score["ro"] = score["ro"]!! + ws.count { it.length >= 7 && roEnding.containsMatchIn(it) }
        val best = score.entries.sortedByDescending { it.value }
        return if (best[0].value >= 1 && best[0].value > best[1].value && (best[0].value >= 2 || ws.size <= 6)) best[0].key else null
    }

    private val letters = mapOf(
        "ro" to "ăâîșşțţ", "en" to "", "fr" to "éèêëàâùûüôîïçœæÿ", "es" to "áéíóúñü", "pt" to "áâãàéêíóôõúç",
        "it" to "àèéìíòóùú", "de" to "äöüß", "hu" to "áéíóöőúüű", "pl" to "ąćęłńóśźż", "cs" to "áčďéěíňóřšťúůýž",
        "nl" to "éëïöü", "sv" to "åäö", "tr" to "çğıöşü", "la" to "", "ru" to "", "uk" to "", "el" to "",
    )

    private fun foreignLetters(title: String?, langs: Collection<String>): Boolean {
        val allowed = langs.joinToString("") { letters[it] ?: "" }
        for (ch in (title ?: "").lowercase()) {
            if (ch.code < 0xC0 || !ch.isLetter()) continue
            if (ch.code >= 0x370) return langs.none { it == "ru" || it == "uk" || it == "el" }
            if (allowed.indexOf(ch) < 0) return true
        }
        return false
    }

    /** Cartea (sau articolul) e într-una din limbile alese? Necunoscut = da. */
    fun langOk(declared: String?, title: String?, langs: Collection<String>, ignore: Collection<String>? = null): Boolean {
        if (langs.isEmpty()) return true
        val c = codes(declared)
        val g = guess(title, ignore)
        if (c.size > 1 && g != null && g in c) return g in langs
        if (c.isNotEmpty()) return c.any { it in langs }
        if (g != null) return g in langs
        return !foreignLetters(title, langs)
    }

    fun terms(v: TopicQuery): List<String> {
        val st = stop[v.lang]?.toSet() ?: allStop
        return words(v.text).filter { it.length >= 2 && it !in st }.distinct()
    }

    private fun has(words: List<String>, term: String): Boolean {
        val stem = if (term.length >= 7) term.substring(0, maxOf(5, term.length - 3)) else term
        return words.any { if (term.length >= 5) it.startsWith(stem) else it == term }
    }

    fun score(title: String?, variants: List<List<String>>, weighted: Boolean = false): Double {
        val ws = words(title)
        var best = 0.0
        for (terms in variants) {
            if (terms.isEmpty()) continue
            val s = if (weighted) terms.filter { has(ws, it) }.sumOf { it.length }.toDouble() / terms.sumOf { it.length }
            else terms.count { has(ws, it) }.toDouble() / terms.size
            if (s > best) best = s
        }
        return best
    }

    fun relevant(score: Double, variants: List<List<String>>): Boolean {
        val n = variants.filter { it.isNotEmpty() }.minOfOrNull { it.size } ?: 1
        return if (n <= 2) score >= 0.99 else if (n <= 4) score >= 0.66 else score >= 0.5 - 1e-9
    }

    /** Doar cărțile pe temă și în limbile alese; cele cu toate cuvintele temei primele. partial = niciuna n-a avut toată tema. */
    fun apply(books: List<Book>, variants: List<TopicQuery>, langs: Collection<String>): Pair<List<Book>, Boolean> {
        val terms = variants.map { terms(it) }
        val ignore = terms.flatten().toSet()
        val scored = books.mapIndexed { i, b -> Triple(b, i, score(b.title, terms) to score(b.title, terms, true)) }
            .filter { langOk(it.first.language, it.first.title, langs, ignore) }
        var strict = scored.filter { relevant(it.third.first, terms) }
        val partial = strict.isEmpty()
        if (partial) strict = scored.filter { it.third.second >= 0.6 }
        return strict.sortedWith(compareByDescending<Triple<Book, Int, Pair<Double, Double>>> { it.third.second }.thenBy { it.second }).map { it.first } to partial
    }

    /** Articolele: la temă, doar cele pe temă; la titlu și autor, doar filtrul de limbă. */
    fun applyArticles(list: List<Article>, variants: List<TopicQuery>, langs: Collection<String>, topic: Boolean): List<Article> {
        val terms = variants.map { terms(it) }
        val ignore = terms.flatten().toSet()
        return list.mapIndexed { i, a -> Triple(a, i, if (topic) score(a.title + " " + a.abstract, terms) else 1.0) }
            .filter { (!topic || relevant(it.third, terms)) && langOk(it.first.language, it.first.title, langs, ignore) }
            .sortedWith(compareByDescending<Triple<Article, Int, Double>> { if (it.third >= 0.99) 1 else 0 }.thenBy { it.second })
            .map { it.first }
    }
}

/** Traducere automată rapidă (Google Translate, cu MyMemory ca rezervă), cu memorie în sesiune. */
object Translator {
    private val cache = ConcurrentHashMap<String, String>()
    private val detected = ConcurrentHashMap<String, String>()

    suspend fun to(text: String, target: String): String? {
        val key = "$target|$text"
        cache[key]?.let { return it }
        var result: String? = null
        val r = Http.getText("https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=$target&dt=t&q=" + Http.enc(text), 8_000, accept = "application/json")
        if (r.ok) runCatching {
            val root = JSONArray(r.body)
            val segs = root.optJSONArray(0)
            if (segs != null) {
                val sb = StringBuilder()
                for (i in 0 until segs.length()) segs.optJSONArray(i)?.opt(0)?.takeIf { it is String }?.let { sb.append(it) }
                result = sb.toString().trim()
                (root.opt(2) as? String)?.let { detected[text] = it }
            }
        }
        if (result.isNullOrEmpty()) {
            val src = detected[text] ?: "ro"
            if (src == target) return text
            val r2 = Http.getText("https://api.mymemory.translated.net/get?q=" + Http.enc(text) + "&langpair=$src|$target", 8_000)
            val t = J.obj(r2.body).obj("responseData").str("translatedText")
            if (t.isNotEmpty() && !t.startsWith("MYMEMORY WARNING", true)) result = Html.decode(t)
        }
        if (!result.isNullOrEmpty()) cache[key] = result!!
        return result?.ifEmpty { null }
    }

    fun sourceLang(text: String): String? = detected[text]

    /** Traduce în engleză un lot de titluri (grupuri de câte 20, cu memorare în sesiune). Întoarce titlu -> (traducere, limbă detectată). */
    suspend fun batchToEn(texts: List<String>): Map<String, Pair<String, String>> = kotlinx.coroutines.coroutineScope {
        val res = java.util.concurrent.ConcurrentHashMap<String, Pair<String, String>>()
        val todo = mutableListOf<String>()
        for (raw in texts) {
            val t = raw.trim()
            if (t.isEmpty() || res.containsKey(t)) continue
            val cached = cache["en|$t"]
            val lang = detected[t] ?: ""
            if (!cached.isNullOrEmpty()) { res[t] = cached to lang; continue }
            res[t] = t to lang
            todo.add(t)
        }
        if (todo.isEmpty()) return@coroutineScope res

        val batches = mutableListOf<List<String>>()
        var cur = mutableListOf<String>()
        var curLen = 0
        for (t in todo) {
            val clean = t.replace('\r', ' ').replace('\n', ' ').trim()
            if (cur.size >= 20 || (cur.isNotEmpty() && curLen + clean.length + 1 > 1400)) {
                batches.add(cur); cur = mutableListOf(); curLen = 0
            }
            cur.add(t); curLen += clean.length + 1
        }
        if (cur.isNotEmpty()) batches.add(cur)

        val fallback = java.util.Collections.synchronizedList(mutableListOf<String>())
        val gate = kotlinx.coroutines.sync.Semaphore(4)
        batches.map { b ->
            async {
                gate.acquire()
                try {
                    val joined = b.joinToString("\n") { it.replace('\r', ' ').replace('\n', ' ').trim() }
                    val r = Http.getText("https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=en&dt=t&q=" + Http.enc(joined), 8_000, accept = "application/json")
                    if (r.ok) {
                        val root = JSONArray(r.body)
                        val segs = root.optJSONArray(0)
                        if (segs != null) {
                            val sb = StringBuilder()
                            for (i in 0 until segs.length()) segs.optJSONArray(i)?.opt(0)?.takeIf { it is String }?.let { sb.append(it) }
                            val lines = sb.toString().split('\n')
                            val batchLang = (root.opt(2) as? String) ?: ""
                            if (lines.size == b.size) {
                                for (i in b.indices) {
                                    val orig = b[i]
                                    val tr = lines[i].trim().ifEmpty { orig }
                                    val g = TopicFilter.guess(orig) ?: (if (b.size == 1) batchLang else "")
                                    cache["en|$orig"] = tr
                                    if (g.isNotEmpty()) detected[orig] = g
                                    res[orig] = tr to g
                                }
                                return@async
                            }
                        }
                    }
                } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (_: Exception) {
                } finally { gate.release() }
                fallback.addAll(b)
            }
        }.awaitAll()

        if (fallback.isNotEmpty()) {
            val fgate = kotlinx.coroutines.sync.Semaphore(6)
            fallback.map { orig ->
                async {
                    fgate.acquire()
                    try {
                        val tr = safe { to(orig, "en") }
                        val lang = sourceLang(orig) ?: TopicFilter.guess(orig) ?: ""
                        if (!tr.isNullOrEmpty()) res[orig] = tr to lang
                    } finally { fgate.release() }
                }
            }.awaitAll()
        }
        res
    }

    /** Formulările căutării în limbile alese: textul original plus traducerile (cele identice cu originalul nu se repetă). */
    suspend fun expand(text: String, langs: List<String>): List<TopicQuery> = coroutineScope {
        val tasks = langs.distinct().map { l -> l to async { safe { to(text, l) } } }
        val results = tasks.map { (l, t) -> l to t.await() }
        val src = sourceLang(text) ?: ""
        val own = if (src in langs) src else if ("ro" in langs) "ro" else langs.firstOrNull() ?: "ro"
        val list = mutableListOf(TopicQuery(own, text, true))
        for ((l, tr) in results) {
            if (tr == null) continue
            if (list.any { TextMatch.fold(it.text) == TextMatch.fold(tr) }) continue
            list.add(TopicQuery(l, tr))
        }
        list
    }
}

/** Sugestii pentru termeni scriși greșit („Liebniz” → „Leibniz”), din căutarea Wikipedia; doar când nu e niciun rezultat. */
object Spelling {
    suspend fun suggest(query: String): String? {
        val q = query.trim()
        if (q.length < 3 || TextMatch.isIsbn(q)) return null
        for (lang in listOf("en", "ro")) {
            val r = Http.getText("https://$lang.wikipedia.org/w/api.php?action=query&list=search&srsearch=" + Http.enc(q) +
                "&srinfo=suggestion&srprop=&srlimit=1&format=json", 8_000, appUa = true)
            if (!r.ok) continue
            val sugg = J.obj(r.body).obj("query").obj("searchinfo").str("suggestion")
            if (sugg.isEmpty()) continue
            val s = matchCase(q, sugg)
            if (s.isNotEmpty() && TextMatch.fold(s) != TextMatch.fold(q)) return s
        }
        return null
    }

    private fun matchCase(original: String, suggestion: String): String {
        val ow = original.split(' ').filter { it.isNotEmpty() }
        val sw = suggestion.split(' ').filter { it.isNotEmpty() }.toMutableList()
        for (i in sw.indices) {
            val o = ow.getOrElse(i) { "" }
            if (o.isNotEmpty() && o[0].isUpperCase() && sw[i].isNotEmpty())
                sw[i] = if (o.length > 1 && o.all { !it.isLetter() || it.isUpperCase() }) sw[i].uppercase() else sw[i].replaceFirstChar { it.uppercase() }
        }
        return sw.joinToString(" ")
    }
}
