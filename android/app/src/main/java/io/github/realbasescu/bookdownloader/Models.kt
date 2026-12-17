package io.github.realbasescu.bookdownloader

import java.util.Locale

/** Cum se poate obține o carte din rezultate. */
object BookAccess {
    const val FILE = "fișier"            // se descarcă direct
    const val FREE = "liber online"      // bibliotecă digitală, domeniu public
    const val BORROW = "împrumut online" // Open Library / archive.org, cere cont
    const val CATALOG = "doar fișă"      // există cartea, fișierul trebuie căutat
    const val PAGE = "pagină web"        // textul cărții se citește pe o pagină (fără fișier)
    const val PREVIEW = "previzualizare" // doar un fragment (câteva pagini), nu cartea întreagă
}

class Book(
    var id: String = "",
    var title: String = "",
    var authors: MutableList<String> = mutableListOf(),
    var publisher: String = "",
    var year: Int? = null,
    var language: String = "",
    var fileSize: String = "",
    var fileType: String = "",
    var mirror: String? = null,
    var source: String = "LibGen",
    val directUrls: MutableList<String> = mutableListOf(),
    var isbn: String = "",
    var access: String = BookAccess.FILE,
    var infoUrl: String? = null,
    var note: String = "",
    var rank: Int = 0,
) {
    /** Fișier de pe un site necunoscut (căutarea avansată): se acceptă doar dacă e chiar o carte. */
    var strictWeb = false
    /** Fișierele găsite pentru o fișă de catalog (verificarea din fundal a căutării tematice). */
    var files: List<Book>? = null
    /** Starea verificării din fundal („caut fișiere…”, „2 fișiere (pdf, epub)”, „fără fișier”). */
    var fileCheck: String? = null
    /** Aceeași carte din mai multe surse (Relevance.group): toate variantele, cea afișată prima. */
    var variants: List<Book>? = null
    /** Numărul de pagini, când se știe (PDF verificat). */
    var pages: Int = -1
    var workId: String = ""
    var isbns: List<String> = emptyList()

    /** O copie a rezultatului, fără variante (pentru lista de variante a unui rând grupat). */
    fun copy(): Book = Book(id, title, authors.toMutableList(), publisher, year, language, fileSize, fileType, mirror, source,
        directUrls.toMutableList(), isbn, access, infoUrl, note, rank).also { it.strictWeb = strictWeb; it.files = files; it.fileCheck = fileCheck; it.pages = pages; it.workId = workId; it.isbns = isbns }

    val authorsText get() = authors.joinToString(", ")
    val hasMd5 get() = Regex("^[a-f0-9]{32}$").matches(id)
    /** Cheie stabilă pentru listele din interfață. */
    val key get() = "$source|$id"

    fun suggestedFileName(): String {
        val sb = StringBuilder()
        if (authors.isNotEmpty()) sb.append(authors[0]).append(" - ")
        sb.append(title)
        year?.let { sb.append(" (").append(it).append(")") }
        val ext = fileType.ifEmpty { "bin" }.lowercase()
        return FileNames.sanitize(sb.toString()) + "." + ext
    }
}

/** Un articol găsit la căutare. */
class Article(
    var doi: String = "",
    var title: String = "",
    var venue: String = "",
    var language: String = "",
    var source: String = "",
    var oaUrl: String? = null,
    var pageUrl: String? = null,
    var note: String = "",
    var abstract: String = "",
    var publisher: String = "",
    val authors: MutableList<String> = mutableListOf(),
    var year: Int? = null,
    var citations: Int = -1,
    var rank: Int = 0,
    var docType: String = "",
) {
    /** PDF verificat (verificarea din fundal, ca pe Windows). */
    var verified = false
    /** Starea verificării din fundal („verific PDF…”). */
    var check: String? = null

    val authorsText get() = if (authors.size > 3) authors.take(3).joinToString(", ") + " et al." else authors.joinToString(", ")
    val key get() = if (doi.isNotEmpty()) "doi:" + doi.lowercase() else "t:" + TextMatch.norm(title)

    fun fileName(): String {
        val author = if (authors.isNotEmpty()) TextMatch.surname(authors[0]) else ""
        val t = if (title.length > 120) title.substring(0, 120) else title
        val name = (if (author.isNotEmpty()) "$author - " else "") + t + (year?.let { " ($it)" } ?: "")
        return FileNames.sanitize(name) + ".pdf"
    }
}

object Fmt {
    fun size(bytes: Long): String = when {
        bytes < 0 -> ""
        bytes < 1024 -> "$bytes B"
        bytes < 1024 * 1024 -> String.format(Locale.US, "%.1f KB", bytes / 1024.0)
        bytes < 1024L * 1024 * 1024 -> String.format(Locale.US, "%.1f MB", bytes / 1048576.0)
        else -> String.format(Locale.US, "%.2f GB", bytes / 1073741824.0)
    }

    fun speed(bps: Double): String = when {
        bps <= 0 -> "—"
        bps < 1024 * 1024 -> String.format(Locale.US, "%.0f KB/s", bps / 1024)
        else -> String.format(Locale.US, "%.1f MB/s", bps / 1048576)
    }

    /** Ora unui moment (ms), ex. „21:40”. */
    fun clock(ms: Long): String = java.text.SimpleDateFormat("HH:mm", Locale.US).format(java.util.Date(ms))

    /** „10 MB”, „785 kB”, „1,2 GB” → octeți; -1 dacă nu se înțelege. */
    fun parseSize(text: String?): Long {
        if (text.isNullOrEmpty()) return -1
        val m = Regex("(\\d+(?:[.,]\\d+)?)\\s*([kmgt]i?b|[kmgt]o|bytes?|b)?", RegexOption.IGNORE_CASE).find(text) ?: return -1
        val v = m.groupValues[1].replace(',', '.').toDoubleOrNull() ?: return -1
        val u = m.groupValues[2].lowercase()
        val mul = when {
            u.startsWith("k") -> 1024.0; u.startsWith("m") -> 1048576.0; u.startsWith("g") -> 1073741824.0; u.startsWith("t") -> 1099511627776.0
            else -> 1.0
        }
        val bytes = (v * mul).toLong()
        return if (bytes >= 1024) bytes else -1
    }

    private val langNames = mapOf(
        "ro" to "Română", "rum" to "Română", "ron" to "Română", "romanian" to "Română",
        "en" to "Engleză", "eng" to "Engleză", "english" to "Engleză",
        "de" to "Germană", "ger" to "Germană", "deu" to "Germană", "german" to "Germană",
        "fr" to "Franceză", "fre" to "Franceză", "fra" to "Franceză", "french" to "Franceză",
        "it" to "Italiană", "ita" to "Italiană", "italian" to "Italiană",
        "es" to "Spaniolă", "spa" to "Spaniolă", "spanish" to "Spaniolă",
        "ru" to "Rusă", "rus" to "Rusă", "russian" to "Rusă",
        "hu" to "Maghiară", "hun" to "Maghiară", "hungarian" to "Maghiară",
        "pt" to "Portugheză", "por" to "Portugheză", "portuguese" to "Portugheză",
        "la" to "Latină", "lat" to "Latină", "latin" to "Latină",
        "el" to "Greacă", "gre" to "Greacă", "ell" to "Greacă", "greek" to "Greacă", "grc" to "Greacă veche",
        "pl" to "Poloneză", "pol" to "Poloneză", "polish" to "Poloneză",
        "nl" to "Olandeză", "dut" to "Olandeză", "nld" to "Olandeză", "dutch" to "Olandeză",
        "uk" to "Ucraineană", "ukr" to "Ucraineană", "ukrainian" to "Ucraineană",
        "zh" to "Chineză", "chi" to "Chineză", "zho" to "Chineză", "chinese" to "Chineză",
        "ja" to "Japoneză", "jpn" to "Japoneză", "japanese" to "Japoneză",
        "ar" to "Arabă", "ara" to "Arabă", "arabic" to "Arabă",
        "tr" to "Turcă", "tur" to "Turcă", "turkish" to "Turcă",
        "cs" to "Cehă", "cze" to "Cehă", "ces" to "Cehă", "czech" to "Cehă",
        "sv" to "Suedeză", "swe" to "Suedeză", "swedish" to "Suedeză",
        "bg" to "Bulgară", "bul" to "Bulgară", "bulgarian" to "Bulgară",
        "sr" to "Sârbă", "srp" to "Sârbă", "serbian" to "Sârbă",
        "he" to "Ebraică", "heb" to "Ebraică", "hebrew" to "Ebraică",
    )

    /** Limba scrisă complet, în română („ita”, „it”, „Italian”, „es-ES” → „Italiană”, „Spaniolă”). */
    fun language(raw: String?): String {
        if (raw.isNullOrBlank()) return ""
        return raw.split(',', ';', '/').map { it.trim() }.filter { it.isNotEmpty() }.map { p ->
            val k = p.lowercase().substringBefore('-').substringBefore('_').substringBefore(' ').trim()
            langNames[k] ?: p.replaceFirstChar { it.uppercase() }
        }.distinct().joinToString(", ")
    }
}
