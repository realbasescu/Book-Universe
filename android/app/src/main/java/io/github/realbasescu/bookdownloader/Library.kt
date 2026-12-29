package io.github.realbasescu.bookdownloader

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.InputStream
import java.security.MessageDigest
import java.text.Normalizer
import java.util.Locale
import java.util.UUID
import java.util.zip.ZipInputStream
import javax.xml.parsers.DocumentBuilderFactory

data class LibraryEntry(
    var id: String = UUID.randomUUID().toString(),
    var uri: String = "",
    var currentRelPath: String = "",
    var originalRelPath: String = "",
    var origin: String = "app", // "app" | "browser" | "manual" | "converted" | "received"
    var source: String = "",
    var isArticle: Boolean = false,
    var title: String = "",
    var authors: MutableList<String> = mutableListOf(),
    var year: Int = 0,
    var venue: String = "",
    var language: String = "",
    var format: String = "",
    var doi: String = "",
    var isbn: String = "",
    var md5: String = "",
    var browserUrl: String = "",
    var fileSize: Long = 0L,
    var addedAtUtc: Long = System.currentTimeMillis(),
    var contentHash: String = "",
    var pageCount: Int = 0,
    var canonicalAuthor: String = "",
    var editionTag: String = "",
) {
    fun displayTitle(): String {
        if (title.isNotBlank()) return title
        val fn = currentRelPath.substringAfterLast('/')
        return fn.substringBeforeLast('.').ifBlank { fn }
    }

    fun authorsDisplay(): String = authors.filter { it.isNotBlank() }.joinToString(", ")

    fun primaryAuthorSort(): String {
        if (canonicalAuthor.isNotBlank()) return canonicalAuthor
        val first = authors.firstOrNull { it.isNotBlank() }?.trim() ?: return "Autor necunoscut"
        return formatAuthorSort(first)
    }

    fun formatAuthorSort(first: String): String {
        if (',' in first) return first
        val parts = first.split(Regex("\\s+")).filter { it.isNotBlank() }
        if (parts.size <= 1) return first
        val last = parts.last()
        val given = parts.dropLast(1).joinToString(" ")
        return "$last, $given"
    }

    fun originLabel(): String = when (origin) {
        "browser" -> "descărcat în browser"
        "manual" -> "adăugat manual"
        "converted" -> "convertit în aplicație"
        "received" -> if (source.isNotBlank()) "primit de pe $source" else "primit de pe calculator"
        else -> if (source.isNotBlank()) "descărcat în aplicație · $source" else "descărcat în aplicație"
    }

    fun originShortLabel(): String = when (origin) {
        "browser" -> "descărcat în browser"
        "manual" -> "adăugat manual"
        "converted" -> "convertit"
        "received" -> "primit de pe calculator"
        else -> "aplicație"
    }

    fun typeLabel(): String = if (isArticle) "Articol" else "Carte"

    fun folderDisplay(): String {
        val idx = currentRelPath.lastIndexOf('/')
        return if (idx <= 0) "(rădăcină)" else currentRelPath.substring(0, idx)
    }

    fun fileName(): String = currentRelPath.substringAfterLast('/').ifBlank { originalRelPath.substringAfterLast('/') }

    fun resolvedFormat(): String = format.lowercase(Locale.ROOT).trim().ifBlank {
        FileNames.ext(fileName()).lowercase(Locale.ROOT)
    }

    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("uri", uri)
        put("currentRelPath", currentRelPath)
        put("originalRelPath", originalRelPath)
        put("origin", origin)
        put("source", source)
        put("isArticle", isArticle)
        put("title", title)
        put("authors", JSONArray(authors))
        put("year", year)
        put("venue", venue)
        put("language", language)
        put("format", format)
        put("doi", doi)
        put("isbn", isbn)
        put("md5", md5)
        put("browserUrl", browserUrl)
        put("fileSize", fileSize)
        put("addedAtUtc", addedAtUtc)
        put("contentHash", contentHash)
        put("pageCount", pageCount)
        put("canonicalAuthor", canonicalAuthor)
        put("editionTag", editionTag)
    }

    companion object {
        fun fromJson(o: JSONObject): LibraryEntry {
            val auth = mutableListOf<String>()
            o.optJSONArray("authors")?.let { arr ->
                for (i in 0 until arr.length()) {
                    val s = arr.optString(i).trim()
                    if (s.isNotEmpty()) auth.add(s)
                }
            }
            return LibraryEntry(
                id = o.optString("id").ifBlank { UUID.randomUUID().toString() },
                uri = o.optString("uri"),
                currentRelPath = o.optString("currentRelPath"),
                originalRelPath = o.optString("originalRelPath"),
                origin = o.optString("origin", "app"),
                source = o.optString("source"),
                isArticle = o.optBoolean("isArticle", false),
                title = o.optString("title"),
                authors = auth,
                year = o.optInt("year", 0),
                venue = o.optString("venue"),
                language = o.optString("language"),
                format = o.optString("format"),
                doi = o.optString("doi"),
                isbn = o.optString("isbn"),
                md5 = o.optString("md5"),
                browserUrl = o.optString("browserUrl"),
                fileSize = o.optLong("fileSize", 0L),
                addedAtUtc = o.optLong("addedAtUtc", System.currentTimeMillis()),
                contentHash = o.optString("contentHash"),
                pageCount = o.optInt("pageCount", 0),
                canonicalAuthor = o.optString("canonicalAuthor"),
                editionTag = o.optString("editionTag"),
            )
        }
    }
}

data class OrgPreset(
    val key: String,
    val name: String,
    val description: String,
    val exampleBook: String,
    val exampleArticle: String,
)

object LibraryOrganizer {
    val PRESETS: List<OrgPreset> = listOf(
        OrgPreset(
            key = "none",
            name = "Fără organizare (starea inițială)",
            description = "Fișierele rămân exact cu numele și în locul lor inițial.",
            exampleBook = "Mircea Eliade - Sacrul și profanul (1957).epub",
            exampleArticle = "Eliade - Symbolism of the Centre (1952).pdf",
        ),
        OrgPreset(
            key = "flat_named",
            name = "Toate la un loc, ordonate prin denumire",
            description = "Fără subfoldere: toate fișierele împreună, ordonate alfabetic după autor, cu [Carte] / [Articol · Revistă] în nume.",
            exampleBook = "Eliade, Mircea - Sacrul și profanul (1957) [Carte].epub",
            exampleArticle = "Eliade, Mircea - Symbolism of the Centre (1952) [Articol · Eranos].pdf",
        ),
        OrgPreset(
            key = "by_type",
            name = "Două foldere: Cărți și Articole",
            description = "Împarte biblioteca în două foldere principale (Cărți și Articole), ordonate după autor.",
            exampleBook = "Cărți/Eliade, Mircea - Sacrul și profanul (1957).epub",
            exampleArticle = "Articole/Eliade, Mircea - Symbolism of the Centre (1952) — Eranos.pdf",
        ),
        OrgPreset(
            key = "by_author",
            name = "Un folder pentru fiecare autor",
            description = "Cărțile și articolele aceluiași autor stau împreună în folderul lui.",
            exampleBook = "Eliade, Mircea/Sacrul și profanul (1957) [Carte].epub",
            exampleArticle = "Eliade, Mircea/Symbolism of the Centre (1952) [Articol · Eranos].pdf",
        ),
        OrgPreset(
            key = "by_type_author",
            name = "Tip → Autor (Cărți/Autor, Articole/Autor)",
            description = "Întâi separare în Cărți și Articole, apoi câte un folder pentru fiecare autor.",
            exampleBook = "Cărți/Eliade, Mircea/Sacrul și profanul (1957).epub",
            exampleArticle = "Articole/Eliade, Mircea/Symbolism of the Centre (1952) — Eranos.pdf",
        ),
        OrgPreset(
            key = "by_author_type",
            name = "Autor → Tip (Autor/Cărți, Autor/Articole)",
            description = "Dosar complet pe fiecare autor, separat în subfolderele Cărți și Articole.",
            exampleBook = "Eliade, Mircea/Cărți/Sacrul și profanul (1957).epub",
            exampleArticle = "Eliade, Mircea/Articole/Symbolism of the Centre (1952) — Eranos.pdf",
        ),
        OrgPreset(
            key = "by_letter_author",
            name = "Alfabetic (A–Z) → Autor",
            description = "Pentru biblioteci mari: grupează autorii sub litera inițială a numelui.",
            exampleBook = "E/Eliade, Mircea/Sacrul și profanul (1957) [Carte].epub",
            exampleArticle = "E/Eliade, Mircea/Symbolism of the Centre (1952) [Articol · Eranos].pdf",
        ),
        OrgPreset(
            key = "by_type_year",
            name = "Tip → Deceniu (cronologic)",
            description = "Grupează cărțile și articolele pe decenii (1960–1969, 2020–2029, Fără an).",
            exampleBook = "Cărți/1950–1959/1957 - Eliade, Mircea - Sacrul și profanul.epub",
            exampleArticle = "Articole/1950–1959/1952 - Eliade, Mircea - Symbolism of the Centre.pdf",
        ),
        OrgPreset(
            key = "by_format",
            name = "După format (EPUB, PDF, DJVU…)",
            description = "Separat pe foldere de format, util pentru transfer pe e-reader.",
            exampleBook = "EPUB/Eliade, Mircea - Sacrul și profanul (1957) [Carte].epub",
            exampleArticle = "PDF/Eliade, Mircea - Symbolism of the Centre (1952) [Articol].pdf",
        ),
    )

    fun presetFor(key: String?): OrgPreset {
        if (key == "custom") {
            return OrgPreset(
                key = "custom",
                name = "Organizare personalizată",
                description = "Structură proprie de foldere, denumire și etichete definită de tine.",
                exampleBook = "",
                exampleArticle = "",
            )
        }
        return PRESETS.firstOrNull { it.key == key } ?: PRESETS[0]
    }

    fun relPathFor(e: LibraryEntry, mode: String): String {
        val ext = e.resolvedFormat().ifBlank { "pdf" }
        val dotExt = ".$ext"
        if (mode == "none" || mode.isBlank()) {
            val orig = e.originalRelPath.replace('\\', '/').trim('/')
            if (orig.isNotEmpty()) return orig
            return safeSegment(e.fileName().ifBlank { "${e.displayTitle()}$dotExt" }, 140)
        }
        if (mode == "custom") {
            return CustomOrgSpec.parse(Settings.libraryCustomSpec).evaluate(e)
        }

        val authorFolder = safeSegment(e.primaryAuthorSort().ifBlank { "Autor necunoscut" }, 70)
        val typeFolder = if (e.isArticle) "Articole" else "Cărți"
        val yearStr = if (e.year in 1400..2100) " (${e.year})" else ""
        val edStr = if (e.editionTag.isNotBlank()) " [${safeSegment(e.editionTag, 28)}]" else ""
        val venueClean = safeSegment(e.venue, 36)
        val typeTag = when {
            e.isArticle && venueClean.isNotEmpty() -> "[Articol · $venueClean]"
            e.isArticle -> "[Articol]"
            else -> "[Carte]"
        }
        val titleClean = safeSegment(e.displayTitle(), 95).ifBlank { "Fără titlu" }
        val authorInline = safeSegment(e.primaryAuthorSort(), 65)

        fun buildName(includeAuthor: Boolean, includeTypeTag: Boolean, yearFirst: Boolean = false): String {
            val base = buildString {
                if (yearFirst) {
                    append(if (e.year in 1400..2100) "${e.year}" else "Fără an")
                    append(" - ")
                }
                if (includeAuthor && authorInline.isNotEmpty()) {
                    append(authorInline)
                    append(" - ")
                }
                append(titleClean)
                if (!yearFirst && yearStr.isNotEmpty()) append(yearStr)
                if (edStr.isNotEmpty()) append(edStr)
                if (includeTypeTag) {
                    append(' ')
                    append(typeTag)
                } else if (e.isArticle && venueClean.isNotEmpty()) {
                    append(" — ")
                    append(venueClean)
                }
            }
            return safeSegment(base, 130) + dotExt
        }

        return when (mode) {
            "flat_named" -> buildName(includeAuthor = true, includeTypeTag = true)
            "by_type" -> "$typeFolder/${buildName(includeAuthor = true, includeTypeTag = false)}"
            "by_author" -> "$authorFolder/${buildName(includeAuthor = false, includeTypeTag = true)}"
            "by_type_author" -> "$typeFolder/$authorFolder/${buildName(includeAuthor = false, includeTypeTag = false)}"
            "by_author_type" -> "$authorFolder/$typeFolder/${buildName(includeAuthor = false, includeTypeTag = false)}"
            "by_letter_author" -> "${initialFolder(authorFolder)}/$authorFolder/${buildName(includeAuthor = false, includeTypeTag = true)}"
            "by_type_year" -> "$typeFolder/${decadeFolder(e.year)}/${buildName(includeAuthor = true, includeTypeTag = false, yearFirst = true)}"
            "by_format" -> "${ext.uppercase(Locale.ROOT).ifBlank { "ALTE" }}/${buildName(includeAuthor = true, includeTypeTag = true)}"
            else -> e.originalRelPath.ifBlank { safeSegment(e.fileName(), 140) }
        }
    }

    fun sortEntries(items: List<LibraryEntry>, mode: String): List<LibraryEntry> {
        if (mode == "none" || mode.isBlank()) {
            return items.sortedWith(compareByDescending<LibraryEntry> { it.addedAtUtc }.thenBy { it.displayTitle().lowercase(Locale.ROOT) })
        }
        return items.sortedWith(
            compareBy<LibraryEntry>(
                { it.folderDisplay().lowercase(Locale.ROOT) },
                { it.primaryAuthorSort().lowercase(Locale.ROOT) },
                { if (it.isArticle) 1 else 0 },
                { it.displayTitle().lowercase(Locale.ROOT) },
                { it.year },
            )
        )
    }

    fun initialFolder(authorFolder: String): String {
        val norm = Normalizer.normalize(authorFolder, Normalizer.Form.NFD)
            .replace(Regex("\\p{M}+"), "")
        val ch = norm.firstOrNull { it.isLetterOrDigit() }?.uppercaseChar() ?: '#'
        return if (ch.isLetter()) ch.toString() else "0–9"
    }

    fun decadeFolder(year: Int): String {
        if (year !in 1400..2100) return "Fără an"
        val start = (year / 10) * 10
        return "$start–${start + 9}"
    }

    fun safeSegment(s: String?, maxLen: Int): String {
        var x = (s ?: "").replace(Regex("[\\\\/:*?\"<>|\\u0000-\\u001F]"), " ")
        x = x.replace(Regex("\\s+"), " ").trim().trim('.')
        if (x.length > maxLen) x = x.substring(0, maxLen).trim().trim('.')
        return x
    }
}

data class CustomOrgSpec(
    var folderLevels: List<String> = listOf("{Tip}", "{Autor}"),
    var bookFileTemplate: String = "{Autor} - {Titlu} ({An}) {Editie}",
    var articleFileTemplate: String = "{Autor} - {Titlu} ({An}) — {Revista}",
    var separateArticleTemplate: Boolean = true,
    var authorStyle: Int = 0, // 0 = Nume, Prenume; 1 = Prenume Nume; 2 = Nume, P.
    var authorCount: Int = 0, // 0 = primul; 1 = primul + et al.; 2 = toți
    var booksFolderName: String = "Cărți",
    var articlesFolderName: String = "Articole",
    var unknownAuthorName: String = "Autor necunoscut",
    var unknownYearName: String = "Fără an",
    var includeAutoEdition: Boolean = true,
    var stripDiacritics: Boolean = false,
    var spacesAsUnderscores: Boolean = false,
) {
    fun toJsonString(): String = JSONObject().apply {
        put("levels", JSONArray(folderLevels.filter { it.isNotBlank() }.take(4)))
        put("book", bookFileTemplate)
        put("art", articleFileTemplate)
        put("sepArt", separateArticleTemplate)
        put("aStyle", authorStyle)
        put("aCount", authorCount)
        put("booksDir", booksFolderName)
        put("artsDir", articlesFolderName)
        put("unkAuth", unknownAuthorName)
        put("unkYear", unknownYearName)
        put("autoEd", includeAutoEdition)
        put("noDia", stripDiacritics)
        put("under", spacesAsUnderscores)
    }.toString()

    fun evaluate(e: LibraryEntry): String {
        val ext = e.resolvedFormat().ifBlank { "pdf" }
        val dirs = folderLevels.take(4).mapNotNull { lvl ->
            if (lvl.isBlank()) null
            else expandTokens(lvl, e, ext).takeIf { it.isNotBlank() }?.let { applyStyle(it, 56) }
        }
        val tpl = if (e.isArticle && separateArticleTemplate && articleFileTemplate.isNotBlank()) articleFileTemplate else bookFileTemplate
        val stemRaw = expandTokens(tpl.ifBlank { "{Autor} - {Titlu}" }, e, ext).ifBlank { e.displayTitle() }
        val stem = applyStyle(stemRaw, 130).ifBlank { "fisier" }
        return if (dirs.isEmpty()) "$stem.$ext" else "${dirs.joinToString("/")}/$stem.$ext"
    }

    private fun formatAuthorSingle(raw: String, style: Int): String {
        val sort = LibraryEntry().formatAuthorSort(raw).ifBlank { return unknownAuthorName }
        if (sort == "Autor necunoscut") return unknownAuthorName
        if (style == 0) return sort
        val comma = sort.indexOf(',')
        val last = if (comma > 0) sort.substring(0, comma).trim() else sort
        val first = if (comma > 0) sort.substring(comma + 1).trim() else ""
        if (style == 1) return if (first.isNotEmpty()) "$first $last" else last
        if (first.isNotEmpty()) {
            val inits = first.split(Regex("\\s+")).filter { it.isNotBlank() }.joinToString(" ") { "${it[0].uppercaseChar()}." }
            return "$last, $inits"
        }
        return last
    }

    private fun authorToken(e: LibraryEntry, style: Int): String {
        if (e.canonicalAuthor.isNotBlank()) {
            val c = formatAuthorSingle(e.canonicalAuthor, style)
            return when {
                e.authors.size > 1 && authorCount == 1 -> "$c et al."
                e.authors.size > 1 && authorCount == 2 -> (listOf(c) + e.authors.drop(1).take(2).map { formatAuthorSingle(it, style) }).joinToString("; ")
                else -> c
            }
        }
        if (e.authors.isEmpty()) return unknownAuthorName
        if (authorCount == 0 || e.authors.size == 1) return formatAuthorSingle(e.authors[0], style)
        if (authorCount == 1) return "${formatAuthorSingle(e.authors[0], style)} et al."
        return e.authors.take(3).joinToString("; ") { formatAuthorSingle(it, style) }
    }

    private fun expandTokens(tpl: String, e: LibraryEntry, ext: String): String {
        val auth = authorToken(e, authorStyle)
        val authFirstLast = authorToken(e, 1)
        val authLastFirst = authorToken(e, 0)
        val initial = LibraryOrganizer.initialFolder(authLastFirst)
        val yearStr = if (e.year in 1400..2100) e.year.toString() else ""
        val decStr = LibraryOrganizer.decadeFolder(e.year).let { if (it == "Fără an") unknownYearName else it }
        val typePl = if (e.isArticle) articlesFolderName.ifBlank { "Articole" } else booksFolderName.ifBlank { "Cărți" }
        val edStr = if (includeAutoEdition && e.editionTag.isNotBlank()) "[${e.editionTag}]" else ""
        val map = listOf(
            "{Autor}" to auth,
            "{AutorPrenumeNume}" to authFirstLast,
            "{AutorNumePrenume}" to authLastFirst,
            "{Initiala}" to initial,
            "{Titlu}" to e.displayTitle(),
            "{An}" to yearStr,
            "{Deceniu}" to decStr,
            "{Editie}" to edStr,
            "{Tip}" to typePl,
            "{TipSingular}" to if (e.isArticle) "Articol" else "Carte",
            "{Editura}" to if (e.isArticle) "" else e.venue,
            "{Revista}" to e.venue,
            "{Format}" to ext.uppercase(Locale.ROOT),
            "{Limba}" to e.language.uppercase(Locale.ROOT),
            "{Origine}" to e.originLabel(),
            "{Sursa}" to e.source,
            "{ISBN}" to e.isbn,
            "{DOI}" to e.doi,
        )
        var res = tpl
        for ((k, v) in map) res = res.replace(k, v, ignoreCase = true)
        res = res.replace(Regex("\\(\\s*\\)|\\[\\s*\\]"), " ")
        res = res.replace(Regex("\\s+"), " ").trim()
        res = res.replace(Regex("(?:\\s*[—\\-·]\\s*){2,}"), " - ")
        return res.trim(' ', '-', '—', '–', '·', '_')
    }

    private fun applyStyle(seg: String, maxLen: Int): String {
        var s = seg
        if (stripDiacritics) {
            s = Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "")
        }
        if (spacesAsUnderscores) s = s.trim().replace(Regex("\\s+"), "_")
        return LibraryOrganizer.safeSegment(s, maxLen)
    }

    companion object {
        fun fromPreset(key: String): CustomOrgSpec = when (key) {
            "flat_named" -> CustomOrgSpec(emptyList(), "{Autor} - {Titlu} ({An}) {Editie} [{TipSingular}]", "{Autor} - {Titlu} ({An}) {Editie} [{TipSingular} · {Revista}]")
            "by_type" -> CustomOrgSpec(listOf("{Tip}"), "{Autor} - {Titlu} ({An}) {Editie}", "{Autor} - {Titlu} ({An}) {Editie} — {Revista}")
            "by_author" -> CustomOrgSpec(listOf("{Autor}"), "{Titlu} ({An}) {Editie} [{TipSingular}]", "{Titlu} ({An}) {Editie} [{TipSingular} · {Revista}]")
            "by_author_type" -> CustomOrgSpec(listOf("{Autor}", "{Tip}"), "{Titlu} ({An}) {Editie}", "{Titlu} ({An}) {Editie} — {Revista}")
            "by_letter_author" -> CustomOrgSpec(listOf("{Initiala}", "{Autor}"), "{Titlu} ({An}) {Editie} [{TipSingular}]", "{Titlu} ({An}) {Editie} [{TipSingular} · {Revista}]")
            "by_type_year" -> CustomOrgSpec(listOf("{Tip}", "{Deceniu}"), "{An} - {Autor} - {Titlu} {Editie}", "{An} - {Autor} - {Titlu} {Editie}")
            "by_format" -> CustomOrgSpec(listOf("{Format}"), "{Autor} - {Titlu} ({An}) {Editie} [{TipSingular}]", "{Autor} - {Titlu} ({An}) {Editie} [{TipSingular}]")
            else -> CustomOrgSpec()
        }

        fun parse(json: String?): CustomOrgSpec {
            val s = CustomOrgSpec()
            if (json.isNullOrBlank()) return s
            val o = runCatching { JSONObject(json) }.getOrNull() ?: return s
            o.optJSONArray("levels")?.let { arr ->
                s.folderLevels = (0 until arr.length()).mapNotNull { arr.optString(it).takeIf { x -> x.isNotBlank() } }.take(4)
            }
            o.optString("book").takeIf { it.isNotBlank() }?.let { s.bookFileTemplate = it }
            o.optString("art").takeIf { it.isNotBlank() }?.let { s.articleFileTemplate = it }
            if (o.has("sepArt")) s.separateArticleTemplate = o.optBoolean("sepArt", true)
            if (o.has("autoEd")) s.includeAutoEdition = o.optBoolean("autoEd", true)
            if (o.has("noDia")) s.stripDiacritics = o.optBoolean("noDia", false)
            if (o.has("under")) s.spacesAsUnderscores = o.optBoolean("under", false)
            s.authorStyle = o.optInt("aStyle", 0).coerceIn(0, 2)
            s.authorCount = o.optInt("aCount", 0).coerceIn(0, 2)
            o.optString("booksDir").takeIf { it.isNotBlank() }?.let { s.booksFolderName = it }
            o.optString("artsDir").takeIf { it.isNotBlank() }?.let { s.articlesFolderName = it }
            o.optString("unkAuth").takeIf { it.isNotBlank() }?.let { s.unknownAuthorName = it }
            o.optString("unkYear").takeIf { it.isNotBlank() }?.let { s.unknownYearName = it }
            return s
        }
    }
}

object AndroidMetadataReader {
    val SUPPORTED_EXTENSIONS = setOf(
        "pdf", "epub", "mobi", "azw3", "azw", "djvu", "fb2", "txt", "rtf", "doc", "docx", "odt", "cbz", "cbr", "chm", "lit"
    )

    fun isSupportedName(name: String?): Boolean {
        val ext = FileNames.ext(name ?: "").lowercase(Locale.ROOT)
        return ext.isNotEmpty() && ext in SUPPORTED_EXTENSIONS
    }

    data class Meta(
        var title: String = "",
        var authors: MutableList<String> = mutableListOf(),
        var year: Int = 0,
        var venue: String = "",
        var language: String = "",
        var doi: String = "",
        var isbn: String = "",
        var isArticle: Boolean = false,
        var pageCount: Int = 0,
    )

    private val JUNK_AUTHORS = setOf(
        "pc", "user", "utilizator", "admin", "administrator", "owner", "guest",
        "windows", "microsoft", "office", "word", "acrobat", "adobe", "calibre",
        "abbyy", "finereader", "scanner", "scan", "unknown", "necunoscut", "anonim",
        "anonymous", "author", "autor", "none", "null", "default", "desktop",
        "laptop", "home", "work", "lenovo", "asus", "acer", "dell", "hp",
        "toshiba", "samsung", "huawei", "me", "eu", "test",
    )

    fun isJunkAuthor(raw: String?): Boolean {
        val t = (raw ?: "").replace(Regex("\\s+"), " ").trim()
        if (t.isEmpty() || '@' in t || "://" in t || '\\' in t) return true
        val folded = Normalizer.normalize(t, Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "").lowercase(Locale.ROOT).trim()
        val letters = folded.replace(Regex("[^a-z]"), "")
        if (letters.length <= 2) return true
        if (folded in JUNK_AUTHORS) return true
        return folded.matches(Regex("(?:user|pc|admin|desktop|laptop|win)\\s*\\d+"))
    }

    fun extract(ctx: Context, uriStr: String, fileName: String): Meta {
        val meta = parseFilename(fileName)
        val ext = FileNames.ext(fileName).lowercase(Locale.ROOT)
        runCatching {
            when (ext) {
                "epub" -> openUriStream(ctx, uriStr)?.use { readEpub(it, meta) }
                "pdf" -> readPdf(ctx, uriStr, meta)
                "fb2" -> openUriStream(ctx, uriStr)?.use { readFb2(it, meta) }
                "docx" -> openUriStream(ctx, uriStr)?.use { readDocx(it, meta) }
            }
        }
        if (meta.title.isBlank()) {
            meta.title = cleanPiece(FileNames.stem(fileName).replace('_', ' '))
        }
        val cleaned = stripOrganizerTagsAndYearsInternal(meta.title, meta.isArticle, meta.venue, meta.year)
        meta.title = cleaned.title
        meta.isArticle = cleaned.isArticle
        meta.venue = cleaned.venue
        meta.year = cleaned.year
        return meta
    }

    private data class CleanedTitle(val title: String, val isArticle: Boolean, val venue: String, val year: Int)

    fun stripOrganizerTagsAndYears(raw: String, initArt: Boolean, initVenue: String, initYear: Int): Triple<String, Boolean, Pair<String, Int>> {
        val c = stripOrganizerTagsAndYearsInternal(raw, initArt, initVenue, initYear)
        return Triple(c.title, c.isArticle, c.venue to c.year)
    }

    private fun stripOrganizerTagsAndYearsInternal(raw: String, initArt: Boolean, initVenue: String, initYear: Int): CleanedTitle {
        var s = cleanPiece(raw)
        if (s.isEmpty()) return CleanedTitle("", initArt, initVenue, initYear)
        val orig = s
        var isArt = initArt
        var venue = initVenue
        var yr = initYear
        while (s.isNotEmpty()) {
            var changed = false
            val mCopy = Regex("\\]\\s*\\(\\d{1,2}\\)\\s*$").find(s)
            if (mCopy != null) {
                s = s.substring(0, mCopy.range.first + 1).trim()
                changed = true
            }
            val mArt = Regex("\\s*\\[\\s*Articol(?:\\s*[·\\-—]\\s*([^\\[\\]]+))?\\s*\\]\\s*$", RegexOption.IGNORE_CASE).find(s)
            if (mArt != null) {
                isArt = true
                val v = cleanPiece(mArt.groupValues[1])
                if (venue.isBlank() && v.isNotEmpty()) venue = v
                s = s.removeRange(mArt.range).trim()
                changed = true
            }
            val mType = Regex("\\s*\\[\\s*(?:Carte|Art\\.?|Cărți|Articole)\\s*\\]\\s*$", RegexOption.IGNORE_CASE).find(s)
            if (mType != null) {
                if ("art" in mType.value.lowercase(Locale.ROOT)) isArt = true
                s = s.removeRange(mType.range).trim()
                changed = true
            }
            val mEd = Regex("\\s*\\[\\s*(?:var\\.\\s*[^\\[\\]]+|\\d+\\s*pag\\.?|ed\\.\\s*[^\\[\\]]+|PDF|EPUB|DOCX|DOC|MOBI|AZW3|AZW|DJVU|FB2|TXT|RTF|ODT|CBZ|CBR|CHM|LIT)\\s*\\]\\s*$", RegexOption.IGNORE_CASE).find(s)
            if (mEd != null) {
                s = s.removeRange(mEd.range).trim()
                changed = true
            }
            // „(1919)” sau, cum scrie versiunea Windows, „(1919, 20 pag.)”
            val mYr = Regex("\\s*\\((\\d{4})(,\\s*\\d+\\s*pag\\.?)?\\)\\s*$").find(s)
            if (mYr != null) {
                val y = mYr.groupValues[1].toIntOrNull() ?: 0
                if (y in 1450..2035) {
                    // anul pus de aplicație în nume e al lucrării; cel din PDF poate fi al scanării
                    if (yr == 0 || mYr.groupValues[2].isNotEmpty()) yr = y
                    s = s.removeRange(mYr.range).trim()
                    changed = true
                }
            }
            if (!changed) break
        }
        return CleanedTitle(if (s.isNotEmpty()) s else orig, isArt, venue, yr)
    }

    private val STRUCTURAL_FOLDER_STOP = setOf(
        "autor necunoscut", "unknown author", "carti", "articole", "books", "articles",
        "fara an", "manual", "aplicatie", "descarcat in browser", "convertit",
        "downloads", "download", "desktop", "documents", "documente",
        "books downloader", "book downloader", "alte", "vechi", "nou", "diverse",
        "arhiva", "cursuri", "scoala", "facultate", "backup", "locked", "temp", "tmp",
        "test", "old", "misc", "other"
    )

    fun recoverAuthorFromRelPath(relPath: String?): Pair<String, Boolean> {
        val norm = (relPath ?: "").replace('\\', '/')
        val idx = norm.lastIndexOf('/')
        if (idx <= 0) return "" to false
        val segs = norm.substring(0, idx).split('/').filter { it.isNotBlank() }
        var found = ""
        var isArt = false
        for (raw in segs) {
            val seg = cleanPiece(raw)
            if (seg.isEmpty()) continue
            val folded = Normalizer.normalize(seg, Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "").lowercase(Locale.ROOT).trim()
            if (folded == "articole" || folded == "articles") { isArt = true; continue }
            if (folded.length <= 1 || folded == "0-9" || folded == "0–9" || folded.startsWith("_reorg_tmp_")) continue
            if (folded in SUPPORTED_EXTENSIONS) continue
            if (folded.matches(Regex("\\d{4}(?:\\s*[–\\-]\\s*\\d{4})?"))) continue
            if (folded in STRUCTURAL_FOLDER_STOP || isJunkAuthor(seg) || BrowserTrack.isNonBookAdminName(seg)) continue
            if (',' in seg) {
                val p = seg.split(',', limit = 2)
                val l0 = Normalizer.normalize(p[0], Normalizer.Form.NFD).replace(Regex("[^a-zA-Z]"), "")
                val l1 = Normalizer.normalize(p[1], Normalizer.Form.NFD).replace(Regex("[^a-zA-Z]"), "")
                if (l0.length >= 2 && l1.isNotEmpty()) found = seg
                continue
            }
            val words = seg.split(Regex("\\s+")).filter { it.isNotBlank() }
            if (words.size in 1..4 && words.all { it.matches(Regex("[A-ZȘȚÂÎĂÉÈÜÖÄÁÍÓÚ][A-Za-zșțâîăȘȚÂÎĂéèüöäáíóú.\\-']*")) }) {
                found = seg
            }
        }
        return found to isArt
    }

    private fun readDocx(input: InputStream, meta: Meta) {
        ZipInputStream(input).use { zis ->
            while (true) {
                val e = zis.nextEntry ?: break
                if (!e.isDirectory && e.name.equals("docProps/core.xml", true)) {
                    val bytes = zis.readBytes()
                    val doc = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(bytes.inputStream())
                    firstText(doc, "title")?.let { raw ->
                        val t = cleanPiece(raw).replace(Regex("^Microsoft Word\\s*-\\s*", RegexOption.IGNORE_CASE), "").trim()
                        if (t.length >= 2 && !looksJunkPdfTitle(t)) {
                            val cl = stripOrganizerTagsAndYearsInternal(t, meta.isArticle, meta.venue, meta.year)
                            meta.title = cl.title
                            meta.isArticle = cl.isArticle
                            meta.venue = cl.venue
                            meta.year = cl.year
                        }
                    }
                    val creators = allTexts(doc, "creator").flatMap { parseAuthorList(cleanPiece(it)) }.filter { !isJunkAuthor(it) }.distinct()
                    if (creators.isNotEmpty()) meta.authors = creators.toMutableList()
                    if (meta.year == 0) {
                        firstText(doc, "created")?.let { d ->
                            Regex("\\b(1[4-9]\\d\\d|20\\d\\d)\\b").find(d)?.value?.toIntOrNull()?.let { meta.year = it }
                        }
                    }
                    break
                }
            }
        }
    }

    fun openUriStream(ctx: Context, uriStr: String): InputStream? {
        if (uriStr.isBlank()) return null
        return if (uriStr.startsWith("file://")) {
            val f = File(uriStr.removePrefix("file://"))
            if (f.isFile) f.inputStream() else null
        } else {
            runCatching { ctx.contentResolver.openInputStream(Uri.parse(uriStr)) }.getOrNull()
        }
    }

    fun parseFilename(fileName: String): Meta {
        val m = Meta()
        var s = FileNames.stem(fileName).trim()
        val cl = stripOrganizerTagsAndYearsInternal(s, m.isArticle, m.venue, m.year)
        s = cl.title
        m.isArticle = cl.isArticle
        m.venue = cl.venue
        m.year = cl.year
        // DOI în nume (ex: 10.1038_nature12373)
        val doiMatch = Regex("(10\\.\\d{4,9}[/_][^\\s]+)").find(s)
        if (doiMatch != null) {
            m.doi = doiMatch.groupValues[1].replace('_', '/')
            m.isArticle = true
        }
        // an între paranteze la final (curăță inclusiv ani repetați: (1983) (1983))
        while (true) {
            val endY = Regex("\\((\\d{4})\\)\\s*$").find(s) ?: break
            val y = endY.groupValues[1].toIntOrNull() ?: break
            if (y !in 1400..2100) break
            if (m.year == 0) m.year = y
            s = s.removeRange(endY.range).trim()
        }
        val yearMatch = Regex("(?:\\((\\d{4})\\)|\\b(1[5-9]\\d\\d|20\\d\\d)\\b)").find(s)
        if (yearMatch != null) {
            val y = (yearMatch.groupValues[1].ifEmpty { yearMatch.groupValues[2] }).toIntOrNull() ?: 0
            if (y in 1400..2100 && m.year == 0) m.year = y
            s = s.replace(Regex("\\(\\s*$y\\s*\\)"), "").trim()
        }
        // „Autor - Titlu” sau „Autor — Titlu”
        val sep = listOf(" — ", " - ", " – ").firstOrNull { it in s }
        if (sep != null) {
            val idx = s.indexOf(sep)
            val left = cleanPiece(s.substring(0, idx))
            val right = cleanPiece(s.substring(idx + sep.length))
            if (left.isNotEmpty() && right.isNotEmpty() && left.length <= 75) {
                m.authors = parseAuthorList(left)
                m.title = right
                return m
            }
        }
        m.title = cleanPiece(s.replace('_', ' '))
        return m
    }

    private fun readEpub(input: InputStream, meta: Meta) {
        var opfPath: String? = null
        val entries = mutableMapOf<String, ByteArray>()
        ZipInputStream(input).use { zis ->
            while (true) {
                val e = zis.nextEntry ?: break
                if (!e.isDirectory && (e.name.equals("META-INF/container.xml", true) || e.name.endsWith(".opf", true))) {
                    val bytes = zis.readBytes()
                    entries[e.name.lowercase(Locale.ROOT)] = bytes
                    if (entries.size >= 4) break
                }
            }
        }
        entries["meta-inf/container.xml"]?.let { cBytes ->
            val doc = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(cBytes.inputStream())
            val nodes = doc.getElementsByTagNameNS("*", "rootfile")
            if (nodes.length > 0) {
                opfPath = nodes.item(0).attributes?.getNamedItem("full-path")?.nodeValue
            }
        }
        val opfBytes = opfPath?.lowercase(Locale.ROOT)?.let { entries[it] }
            ?: entries.entries.firstOrNull { it.key.endsWith(".opf") }?.value
            ?: return
        val doc = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(opfBytes.inputStream())
        firstText(doc, "title")?.takeIf { it.isNotBlank() }?.let { meta.title = cleanPiece(it) }
        val creators = allTexts(doc, "creator").map { cleanPiece(it) }.filter { it.isNotEmpty() && !isJunkAuthor(it) }.distinct()
        if (creators.isNotEmpty()) meta.authors = creators.toMutableList()
        firstText(doc, "publisher")?.takeIf { it.isNotBlank() }?.let { meta.venue = cleanPiece(it) }
        firstText(doc, "language")?.takeIf { it.isNotBlank() }?.let { meta.language = it.trim() }
        firstText(doc, "date")?.let { d ->
            Regex("\\b(1[4-9]\\d\\d|20\\d\\d)\\b").find(d)?.value?.toIntOrNull()?.let { meta.year = it }
        }
        allTexts(doc, "identifier").forEach { id ->
            val digits = id.replace("-", "").replace(" ", "")
            if (digits.matches(Regex("(?:ISBN)?\\d{9}[\\dXx]|\\d{13}", RegexOption.IGNORE_CASE))) {
                meta.isbn = digits.removePrefix("ISBN").removePrefix("isbn")
            }
        }
    }

    private fun readPdf(ctx: Context, uriStr: String, meta: Meta) {
        val (head, tail, totalLen) = readHeadTail(ctx, uriStr) ?: return
        val all = head + "\n" + tail
        pdfInfo(all, "Title")?.takeIf { it.length >= 2 && !looksJunkPdfTitle(it) }?.let { meta.title = it }
        pdfInfo(all, "Author")?.takeIf { it.length >= 2 && !isJunkAuthor(it) }?.let {
            val parsed = parseAuthorList(it)
            if (parsed.isNotEmpty()) meta.authors = parsed
        }
        // data creării PDF-ului e adesea cea a scanării: contează doar dacă numele fișierului nu spune anul
        if (meta.year == 0) pdfInfo(all, "CreationDate")?.let { cd ->
            Regex("D:(19\\d\\d|20\\d\\d)").find(cd)?.groupValues?.get(1)?.toIntOrNull()?.let { meta.year = it }
        }
        if (meta.doi.isEmpty()) {
            Regex("\\b(10\\.\\d{4,9}/[^\\s\"<>\\]\\)]+)").find(all)?.groupValues?.get(1)?.let {
                meta.doi = it.trimEnd('.', ',', ';')
            }
        }
        // număr aproximativ de pagini
        var pages = Regex("/Count\\s+(\\d+)").findAll(all).mapNotNull { it.groupValues[1].toIntOrNull() }.maxOrNull() ?: 0
        if (pages == 0) pages = Regex("/Type\\s*/Page\\b").findAll(all).count()
        meta.pageCount = pages
        val hasJournalHint = Regex("\\b(journal|proceedings|transactions|volume|issue|doi:|issn|abstract|keywords)\\b", RegexOption.IGNORE_CASE).containsMatchIn(all)
        if ((pages in 1..38 && hasJournalHint) || (meta.doi.isNotEmpty() && pages in 0..45 && totalLen < 12 * 1024 * 1024L)) {
            meta.isArticle = true
        }
    }

    private fun readFb2(input: InputStream, meta: Meta) {
        val buf = ByteArray(65536)
        var total = 0
        while (total < buf.size) {
            val n = input.read(buf, total, buf.size - total)
            if (n <= 0) break
            total += n
        }
        if (total <= 0) return
        val doc = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(java.io.ByteArrayInputStream(buf, 0, total))
        firstText(doc, "book-title")?.takeIf { it.isNotBlank() }?.let { meta.title = cleanPiece(it) }
        val f = firstText(doc, "first-name") ?: ""
        val l = firstText(doc, "last-name") ?: ""
        val name = cleanPiece("$f $l")
        if (name.isNotEmpty() && !isJunkAuthor(name)) meta.authors = mutableListOf(name)
        firstText(doc, "lang")?.takeIf { it.isNotBlank() }?.let { meta.language = it.trim() }
        firstText(doc, "date")?.let { d -> Regex("\\b(1[4-9]\\d\\d|20\\d\\d)\\b").find(d)?.value?.toIntOrNull()?.let { meta.year = it } }
    }

    private fun readHeadTail(ctx: Context, uriStr: String): Triple<String, String, Long>? {
        return runCatching {
            if (uriStr.startsWith("file://")) {
                val f = File(uriStr.removePrefix("file://"))
                if (!f.isFile || f.length() == 0L) return null
                val len = f.length()
                val raf = java.io.RandomAccessFile(f, "r")
                raf.use {
                    val hLen = minOf(65536L, len).toInt()
                    val h = ByteArray(hLen); it.readFully(h)
                    val tLen = if (len > 65536L) minOf(65536L, len - hLen).toInt() else 0
                    val t = ByteArray(tLen)
                    if (tLen > 0) { it.seek(len - tLen); it.readFully(t) }
                    Triple(String(h, Charsets.ISO_8859_1), String(t, Charsets.ISO_8859_1), len)
                }
            } else {
                val uri = Uri.parse(uriStr)
                ctx.contentResolver.openAssetFileDescriptor(uri, "r")?.use { afd ->
                    val len = afd.length.takeIf { it > 0 } ?: 0L
                    afd.createInputStream().use { inp ->
                        val h = ByteArray(65536)
                        val hRead = inp.read(h)
                        val headStr = if (hRead > 0) String(h, 0, hRead, Charsets.ISO_8859_1) else ""
                        Triple(headStr, "", len)
                    }
                }
            }
        }.getOrNull()
    }

    private fun pdfInfo(text: String, key: String): String? {
        val m = Regex("/$key\\s*\\(([^()]{1,220})\\)").find(text) ?: return null
        var v = m.groupValues[1]
            .replace("\\(", "(").replace("\\)", ")").replace("\\\\", "\\")
            .replace("\\r", " ").replace("\\n", " ")
        v = cleanPiece(v)
        return v.ifEmpty { null }
    }

    private fun looksJunkPdfTitle(t: String): Boolean =
        Regex("^(ejc cover page|early journal content.*|jstor.*|untitled|microsoft word|document\\d*|slide\\s*\\d*|page\\s*\\d*|\\d+\\.pdf)$", RegexOption.IGNORE_CASE).containsMatchIn(t.trim())

    private fun firstText(doc: org.w3c.dom.Document, localName: String): String? {
        val nl = doc.getElementsByTagNameNS("*", localName)
        if (nl.length > 0) return nl.item(0).textContent
        val plain = doc.getElementsByTagName(localName)
        return if (plain.length > 0) plain.item(0).textContent else null
    }

    private fun allTexts(doc: org.w3c.dom.Document, localName: String): List<String> {
        val out = mutableListOf<String>()
        val nl = doc.getElementsByTagNameNS("*", localName)
        for (i in 0 until nl.length) nl.item(i).textContent?.let { out.add(it) }
        if (out.isEmpty()) {
            val plain = doc.getElementsByTagName(localName)
            for (i in 0 until plain.length) plain.item(i).textContent?.let { out.add(it) }
        }
        return out
    }

    fun parseAuthorList(raw: String): MutableList<String> {
        val cleaned = cleanPiece(raw)
        if (cleaned.isEmpty()) return mutableListOf()
        val parts = if (';' in cleaned) cleaned.split(';')
        else if (Regex("\\band\\b|\\bși\\b|\\&", RegexOption.IGNORE_CASE).containsMatchIn(cleaned))
            cleaned.split(Regex("\\s+(?:and|și|&)\\s+", RegexOption.IGNORE_CASE))
        else listOf(cleaned)
        return parts.map { cleanPiece(it) }.filter { it.length >= 2 && !isJunkAuthor(it) }.distinct().toMutableList()
    }

    fun cleanPiece(s: String?): String = (s ?: "").replace('\r', ' ').replace('\n', ' ').replace(Regex("\\s+"), " ").trim()
}

data class OpenedWork(
    val id: String = UUID.randomUUID().toString(),
    val title: String = "",
    val authors: String = "",
    val year: Int = 0,
    val venue: String = "",
    val language: String = "",
    val format: String = "",
    val isArticle: Boolean = false,
    val doi: String = "",
    val isbn: String = "",
    val md5: String = "",
    val source: String = "",
    val url: String = "",
    val openedAtUtc: Long = System.currentTimeMillis(),
    var consumed: Boolean = false,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id); put("title", title); put("authors", authors); put("year", year)
        put("venue", venue); put("language", language); put("format", format)
        put("isArticle", isArticle); put("doi", doi); put("isbn", isbn); put("md5", md5)
        put("source", source); put("url", url); put("openedAtUtc", openedAtUtc); put("consumed", consumed)
    }

    companion object {
        fun fromJson(o: JSONObject) = OpenedWork(
            id = o.optString("id"),
            title = o.optString("title"),
            authors = o.optString("authors"),
            year = o.optInt("year", 0),
            venue = o.optString("venue"),
            language = o.optString("language"),
            format = o.optString("format"),
            isArticle = o.optBoolean("isArticle", false),
            doi = o.optString("doi"),
            isbn = o.optString("isbn"),
            md5 = o.optString("md5"),
            source = o.optString("source"),
            url = o.optString("url"),
            openedAtUtc = o.optLong("openedAtUtc", 0L),
            consumed = o.optBoolean("consumed", false),
        )
    }
}

object BrowserTrack {
    private val lock = Any()
    private val pending = mutableListOf<OpenedWork>()
    private lateinit var pendingFile: File
    private const val TTL_MS = 2 * 3600_000L

    fun init(appDir: File) {
        pendingFile = File(appDir, "browser_pending.json")
        synchronized(lock) {
            pending.clear()
            val arr = runCatching { JSONArray(pendingFile.readText()) }.getOrNull() ?: return
            val now = System.currentTimeMillis()
            for (i in 0 until arr.length()) {
                val w = OpenedWork.fromJson(arr.optJSONObject(i) ?: continue)
                if (now - w.openedAtUtc <= TTL_MS) pending.add(w)
            }
        }
    }

    fun trackBook(b: Book, url: String?) {
        if (url.isNullOrBlank()) return
        add(
            OpenedWork(
                title = b.title,
                authors = b.authorsText,
                year = b.year ?: 0,
                venue = b.publisher,
                language = b.language,
                format = b.fileType,
                isArticle = false,
                isbn = b.isbns.firstOrNull() ?: b.isbn,
                md5 = if (b.hasMd5) b.id else "",
                source = b.source,
                url = url,
            )
        )
    }

    fun trackArticle(a: Article, url: String?) {
        if (url.isNullOrBlank()) return
        add(
            OpenedWork(
                title = a.title,
                authors = a.authors.joinToString(", "),
                year = a.year ?: 0,
                venue = a.venue,
                format = "pdf",
                isArticle = true,
                doi = a.doi,
                source = a.source,
                url = url,
            )
        )
    }

    fun trackWork(w: Work, url: String?) {
        if (url.isNullOrBlank()) return
        val firstBook = w.books.firstOrNull()
        val firstArt = w.articles.firstOrNull()
        add(
            OpenedWork(
                title = w.title,
                authors = w.authors.joinToString(", "),
                year = w.year ?: 0,
                venue = w.venue.ifBlank { firstArt?.venue ?: firstBook?.publisher ?: "" },
                language = w.languages.firstOrNull() ?: "",
                format = w.formats.firstOrNull() ?: if (w.isArticle) "pdf" else "",
                isArticle = w.isArticle,
                doi = w.doi,
                isbn = w.isbn.ifBlank { firstBook?.isbns?.firstOrNull() ?: firstBook?.isbn ?: "" },
                md5 = firstBook?.let { if (it.hasMd5) it.id else "" } ?: "",
                source = w.sources.firstOrNull() ?: "",
                url = url,
            )
        )
    }

    fun trackSearch(title: String, authors: String, url: String?) {
        if (url.isNullOrBlank() || title.isBlank()) return
        add(OpenedWork(title = title, authors = authors, source = "Căutare web", url = url))
    }

    private fun add(w: OpenedWork) {
        if (!::pendingFile.isInitialized) return
        synchronized(lock) {
            val now = System.currentTimeMillis()
            pending.removeAll { now - it.openedAtUtc > TTL_MS }
            pending.removeAll { it.url == w.url && it.title.equals(w.title, true) }
            pending.add(0, w)
            if (pending.size > 40) pending.subList(40, pending.size).clear()
            saveLocked()
        }
    }

    fun matchFile(fileName: String, meta: AndroidMetadataReader.Meta, md5Hex: String?, fileTimeMs: Long): OpenedWork? {
        val active = synchronized(lock) {
            val now = System.currentTimeMillis()
            pending.removeAll { now - it.openedAtUtc > TTL_MS }
            pending.toList()
        }
        if (active.isEmpty()) return null
        val fnLower = fileName.lowercase(Locale.ROOT)
        val fnCompact = norm(FileNames.stem(fileName)).replace(" ", "")
        val extLower = FileNames.ext(fileName).lowercase(Locale.ROOT)
        val strictEbookExts = setOf("pdf", "epub", "mobi", "azw3", "azw", "djvu", "fb2", "cbz", "cbr", "chm", "lit")
        val adminJunk = isNonBookAdminName(FileNames.stem(fileName)) || isNonBookAdminName(meta.title)
        val hay = norm("$fileName ${meta.title} ${meta.authors.joinToString(" ")} ${meta.doi} ${meta.isbn}")
        var best: OpenedWork? = null
        var bestScore = 0
        for (w in active) {
            if (fileTimeMs > 0L && fileTimeMs < w.openedAtUtc - 15_000L) continue
            var score = 0
            if (!md5Hex.isNullOrBlank() && w.md5.isNotBlank() && md5Hex.equals(w.md5, true)) score += 100
            if (w.md5.isNotBlank() && w.md5.lowercase(Locale.ROOT) in fnLower) score += 90
            if (w.doi.isNotBlank()) {
                val cleanDoi = w.doi.lowercase(Locale.ROOT)
                if (cleanDoi in fnLower || cleanDoi.replace('/', '_') in fnLower || meta.doi.equals(w.doi, true)) score += 90
            }
            if (w.isbn.isNotBlank() && (w.isbn in fnLower || meta.isbn == w.isbn)) score += 80
            // Slug URL (ex. archive.org/details/papalprimacyfrom0000scha -> papalprimacyfrom0000scha.epub)
            if (w.url.isNotBlank() && fnCompact.length >= 6) {
                runCatching {
                    val path = Uri.parse(w.url).path ?: ""
                    for (seg in path.split('/')) {
                        val sc = norm(Uri.decode(seg)).replace(" ", "")
                        if (sc.length < 6 || sc in setOf("details", "download", "books", "article", "search", "viewer")) continue
                        if (sc in fnCompact || (fnCompact.length >= 8 && fnCompact in sc)) score = maxOf(score, 95)
                    }
                }
            }
            val titleTokens = tokens(w.title)
            if (titleTokens.isNotEmpty()) {
                val hits = titleTokens.count { it in hay || (it.length >= 4 && it in fnCompact) }
                val ratio = hits.toDouble() / titleTokens.size
                if (hits >= 2 && ratio >= 0.5) score += (ratio * 55).toInt()
                else if (titleTokens.size == 1 && hits == 1 && titleTokens[0].length >= 5) score += 38
            }
            val authTokens = tokens(w.authors)
            if (authTokens.isNotEmpty() && authTokens.any { it.length >= 4 && (it in hay || it in fnCompact) }) score += 20
            if (w.year in 1400..2100 && (meta.year == w.year || w.year.toString() in fnLower)) score += 10
            // fallback VPN (<= 15 min, format de carte/articol, fără nume administrativ)
            if (score == 0 && !w.consumed && !adminJunk && w == active.first() && extLower in strictEbookExts &&
                fileTimeMs >= w.openedAtUtc - 10_000L && System.currentTimeMillis() - w.openedAtUtc <= 15 * 60_000L) {
                score = 22
            }
            if (score < 35 && w.consumed) continue
            if (score > bestScore) {
                bestScore = score
                best = w
            }
        }
        if (best != null && bestScore >= 20) {
            synchronized(lock) {
                best.consumed = true
                saveLocked()
            }
            return best
        }
        return null
    }

    fun isNonBookAdminName(s: String?): Boolean {
        val f = norm(s ?: "")
        if (f.isBlank()) return false
        val rx = Regex("(?:^|\\s)(?:factur[aei]?|invoice|chitant[ae]?|receipt|bon\\s*fiscal|extras\\s*(?:de\\s*)?cont|bank\\s*statement|adeverint[ae]?|cerere|declarati[ae]|contract[eul]*|act[e]?\\s+de\\s+proprietate|proces\\s*verbal|pv|comunicare\\s+pf|notificare|somatie|procura|imputernicire|buletin|carte\\s+de\\s+identitate|pasaport|certificat|diploma|cv|curriculum\\s*vitae|bilet|boarding\\s*pass|rezervare|voucher|polita|asigurare|rca|casco|talon|fluturas|stat\\s+de\\s+plata|ordin\\s+de\\s+plata|deviz|garantie|manual\\s+de\\s+utilizare|user\\s*manual|datasheet|camscanner|scan\\d{3,}|img\\s*\\d+|download\\s+\\d+)(?:$|\\s)")
        return rx.containsMatchIn(f) || f.matches(Regex("(?:\\d{1,3}|scan|img|doc|document|download)(?:\\s+\\d+)?"))
    }

    private fun saveLocked() {
        val arr = JSONArray()
        pending.forEach { arr.put(it.toJson()) }
        runCatching { pendingFile.writeText(arr.toString()) }
    }

    private fun tokens(s: String): List<String> = norm(s).split(' ').filter { it.length >= 3 }.distinct()

    private fun norm(s: String): String = Normalizer.normalize(s, Normalizer.Form.NFD)
        .replace(Regex("\\p{M}+"), "")
        .lowercase(Locale.ROOT)
        .replace(Regex("[^a-z0-9]+"), " ")
        .trim()
}

data class ReorgReport(val moved: Int = 0, val skipped: Int = 0, val errors: List<String> = emptyList())
data class ScanReport(val manualAdded: Int = 0, val browserAdded: Int = 0, val needsBrowserFolderPermission: Boolean = false)

object AndroidAuthorCanonicalizer {
    private fun fold(s: String): String = Normalizer.normalize(s, Normalizer.Form.NFD)
        .replace(Regex("\\p{M}+"), "")
        .lowercase(Locale.ROOT)
        .trim()

    fun workKey(title: String): String {
        var s = title.replace(Regex("\\s*\\[[^\\]]*\\]\\s*"), " ")
        s = s.replace(Regex("\\s*\\(\\s*(?:1[4-9]\\d\\d|20\\d\\d)\\s*\\)\\s*"), " ")
        s = fold(s).replace(Regex("\\b(?:ed(?:itia)?\\.?\\s*(?:a\\s+)?[ivx\\d]+(?:-a)?|edition|revazuta|adaugita|vol(?:um(?:ul)?)?\\.?\\s*[ivx\\d]+)\\b"), " ")
        return s.replace(Regex("[^a-z0-9]+"), " ").trim()
    }

    private data class Profile(val sortForm: String, val surname: String, val givens: List<String>, val allTokens: List<String>, val score: Int)

    private fun parseProfile(raw: String): Profile? {
        if (raw.isBlank() || AndroidMetadataReader.isJunkAuthor(raw)) return null
        val sort = LibraryEntry().formatAuthorSort(raw)
        if (sort.isBlank() || sort == "Autor necunoscut" || AndroidMetadataReader.isJunkAuthor(sort)) return null
        val comma = sort.indexOf(',')
        val last = if (comma > 0) sort.substring(0, comma).trim() else sort
        val given = if (comma > 0) sort.substring(comma + 1).trim() else ""
        val lastFold = fold(last).replace(Regex("[^a-z]"), "")
        if (lastFold.length < 2) return null
        val gFolds = fold(given).replace(Regex("[^a-z]+"), " ").split(' ').filter { it.isNotEmpty() }
        val allTok = fold(sort).replace(Regex("[^a-z]+"), " ").split(' ').filter { it.isNotEmpty() }
        val score = gFolds.count { it.length >= 3 } * 100 + gFolds.sumOf { it.length } + last.length
        return Profile(sort, lastFold, gFolds, allTok, score)
    }

    private fun allTokensSubset(shorter: List<String>, longer: List<String>, minFull: Int): Boolean {
        if (shorter.size < 2 || shorter.size > longer.size) return false
        val used = BooleanArray(longer.size)
        var full = 0
        for (s in shorter) {
            var hit = false
            for (j in longer.indices) {
                if (used[j]) continue
                val l = longer[j]
                val ok = s == l || (s.length == 1 && l.startsWith(s)) || (l.length == 1 && s.startsWith(l)) || (s.length >= 5 && l.length >= 5 && editDistance(s, l) <= 1)
                if (ok) {
                    used[j] = true
                    hit = true
                    if (s.length >= 4 && l.length >= 4) full++
                    break
                }
            }
            if (!hit) return false
        }
        return full >= minFull
    }

    private fun editDistance(a: String, b: String): Int {
        if (a == b) return 0
        val d = Array(a.length + 1) { IntArray(b.length + 1) }
        for (i in 0..a.length) d[i][0] = i
        for (j in 0..b.length) d[0][j] = j
        for (i in 1..a.length) for (j in 1..b.length) {
            d[i][j] = minOf(d[i - 1][j] + 1, d[i][j - 1] + 1, d[i - 1][j - 1] + if (a[i - 1] == b[j - 1]) 0 else 1)
        }
        return d[a.length][b.length]
    }

    private fun givenCompatible(a: List<String>, b: List<String>, requireFull: Boolean): Boolean {
        val shorter = if (a.size <= b.size) a else b
        val longer = if (a.size <= b.size) b else a
        if (shorter.isEmpty()) return true
        var fullMatches = 0
        for (s in shorter) {
            val hit = longer.any { l ->
                s == l || (s.length == 1 && l.startsWith(s)) || (l.length == 1 && s.startsWith(l)) || (s.length >= 5 && l.length >= 5 && editDistance(s, l) <= 1)
            }
            if (!hit) return false
            if (s.length >= 4 && longer.any { l -> l.length >= 4 && (s == l || (s.length >= 5 && editDistance(s, l) <= 1)) }) fullMatches++
        }
        return !requireFull || fullMatches >= 1
    }

    private val GENERIC_TITLE_STOP = setOf(
        "cuprins", "introducere", "prefata", "postfata", "index", "bibliografie",
        "capitolul", "anexa", "untitled", "document"
    )

    fun apply(entries: MutableList<LibraryEntry>) {
        for (e in entries) {
            e.authors = e.authors.filterNot { AndroidMetadataReader.isJunkAuthor(it) }.toMutableList()
            if (AndroidMetadataReader.isJunkAuthor(e.canonicalAuthor)) e.canonicalAuthor = ""
            if (e.title.isNotBlank()) {
                val (cleanT, art, pair) = AndroidMetadataReader.stripOrganizerTagsAndYears(e.title, e.isArticle, e.venue, e.year)
                if (cleanT.isNotBlank()) e.title = cleanT
                if (art) e.isArticle = true
                if (e.venue.isBlank() && pair.first.isNotBlank()) e.venue = pair.first
                if (e.year == 0 && pair.second > 0) e.year = pair.second
            }
            if (e.authors.isEmpty()) {
                var fm = AndroidMetadataReader.parseFilename(e.originalRelPath.ifBlank { e.currentRelPath }.substringAfterLast('/'))
                if (fm.authors.isEmpty() && e.currentRelPath.isNotBlank()) {
                    fm = AndroidMetadataReader.parseFilename(e.currentRelPath.substringAfterLast('/'))
                }
                if (fm.authors.isNotEmpty()) {
                    e.authors = fm.authors
                } else {
                    val (fa1, art1) = AndroidMetadataReader.recoverAuthorFromRelPath(e.originalRelPath)
                    val (fa2, art2) = AndroidMetadataReader.recoverAuthorFromRelPath(e.currentRelPath)
                    val fa = fa1.ifBlank { fa2 }
                    if (fa.isNotBlank()) e.authors = mutableListOf(fa)
                    if (art1 || art2) e.isArticle = true
                }
            }
        }
        val knownSorts = entries.flatMap { x ->
            buildList {
                x.authors.firstOrNull()?.let { add(LibraryEntry().formatAuthorSort(it)) }
                if (x.canonicalAuthor.isNotBlank()) add(x.canonicalAuthor)
            }
        }.filter { ',' in it && it != "Autor necunoscut" && !AndroidMetadataReader.isJunkAuthor(it) }
            .distinct()
            .sortedByDescending { it.length }
        for (e in entries) {
            if (e.authors.isNotEmpty() || e.title.isBlank()) continue
            val ft = fold(e.title)
            val matched = knownSorts.firstOrNull { ft.startsWith(fold(it) + " ") }
            if (matched != null) {
                e.authors = mutableListOf(matched)
                val rest = e.title.substring(matched.length).trim(' ', '-', '—', '–', ':')
                if (rest.length > 1) e.title = rest
            }
        }
        val profs = entries.mapNotNull { e -> e.authors.firstOrNull()?.let { a -> parseProfile(a)?.let { e to it } } }
        val workMap = HashMap<String, MutableList<Profile>>()
        for ((e, p) in profs) {
            val wk = workKey(e.displayTitle())
            if (wk.length >= 3) workMap.getOrPut(wk) { mutableListOf() }.add(p)
        }
        val allProfs = profs.map { it.second }
        for ((e, cur) in profs) {
            var best = cur
            val wk = workKey(e.displayTitle())
            if (wk.length >= 3) {
                workMap[wk]?.forEach { p ->
                    val sClose = p.surname == cur.surname || (p.surname.length >= 5 && cur.surname.length >= 5 && editDistance(p.surname, cur.surname) <= 2)
                    val m = (sClose && givenCompatible(cur.givens, p.givens, false)) || allTokensSubset(cur.allTokens, p.allTokens, 1)
                    if (m && p.score > best.score) best = p
                }
            }
            allProfs.forEach { p ->
                val m = (p.surname == cur.surname && cur.surname.length >= 4 && givenCompatible(cur.givens, p.givens, true)) ||
                    allTokensSubset(cur.allTokens, p.allTokens, 2)
                if (m && p.score > best.score) best = p
            }
            e.canonicalAuthor = best.sortForm
            if (e.title.isNotBlank()) {
                val fCanon = fold(best.sortForm)
                val fTitle = fold(e.title)
                if (fCanon.length >= 6 && fTitle.startsWith("$fCanon ")) {
                    val healedFull = e.title.substring(best.sortForm.length).trim(' ', '-', '—', '–', ':')
                    if (healedFull.length >= 3) e.title = healedFull
                } else if (best.givens.size > 1) {
                    val words = e.title.split(Regex("\\s+")).filter { it.isNotBlank() }
                    if (words.size >= 2) {
                        val w0 = fold(words[0])
                        val origBase = fold(e.originalRelPath.ifBlank { e.currentRelPath }.substringAfterLast('/').substringBeforeLast('.'))
                        val origStartsFull = origBase.startsWith("$fCanon ")
                        val authMissing = e.authors.isNotEmpty() && w0 !in fold(e.authors[0])
                        if (w0.length >= 3 && w0 in best.givens && (origStartsFull || authMissing)) {
                            val healed = words.drop(1).joinToString(" ").trim(' ', '-', '—', '–', ':')
                            if (healed.length >= 3) e.title = healed
                        }
                    }
                }
            }
        }
        val canonByWork = HashMap<String, String>()
        entries.filter { it.title.isNotBlank() && it.canonicalAuthor.isNotBlank() }
            .groupBy { workKey(it.title) }
            .forEach { (wk, grp) ->
                if (wk.length >= 4 && wk !in GENERIC_TITLE_STOP) {
                    val distinct = grp.map { it.canonicalAuthor }.distinct()
                    if (distinct.size == 1) canonByWork[wk] = distinct[0]
                }
            }
        for (e in entries) {
            if (e.authors.isNotEmpty() && e.primaryAuthorSort() != "Autor necunoscut") continue
            val wk = workKey(e.displayTitle())
            val canon = canonByWork[wk]
            if (!canon.isNullOrBlank()) {
                e.authors = mutableListOf(canon)
                e.canonicalAuthor = canon
            }
        }
    }
}

object AndroidEditionResolver {
    private fun editionWorkKey(title: String): String {
        var s = title.replace(Regex("\\s*\\[[^\\]]*\\]\\s*"), " ")
        s = s.replace(Regex("\\s*\\(\\s*(?:1[4-9]\\d\\d|20\\d\\d)\\s*\\)\\s*"), " ")
        val folded = Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "").lowercase(Locale.ROOT)
        return folded.replace(Regex("\\b(?:ed(?:itia)?\\.?\\s*(?:a\\s+)?[ivx\\d]+(?:-a)?|edition|revazuta|adaugita)\\b"), " ")
            .replace(Regex("[^a-z0-9]+"), " ").trim()
    }

    private fun explicitEdition(e: LibraryEntry): String {
        val src = "${e.title} ${e.originalRelPath}"
        return Regex("\\b(ed(?:i[tț]ia)?\\.?\\s*(?:a\\s+)?[IVX\\d]+(?:-a)?|\\d+(?:st|nd|rd|th)\\s+ed\\.?|edi[tț]ie\\s+rev[aă]zut[aă]|revised\\s+ed(?:ition)?)\\b", RegexOption.IGNORE_CASE)
            .find(src)?.groupValues?.get(1)?.replace(Regex("\\s+"), " ")?.trim() ?: ""
    }

    fun assignEditionTags(entries: MutableList<LibraryEntry>) {
        val groups = entries.groupBy {
            it.primaryAuthorSort().lowercase(Locale.ROOT) + "||" + editionWorkKey(it.displayTitle())
        }
        for ((_, list) in groups) {
            val wk = editionWorkKey(list.first().displayTitle())
            if (list.size <= 1 || wk.length < 3) {
                list.forEach { it.editionTag = "" }
                continue
            }
            for ((_, byFmt) in list.groupBy { it.resolvedFormat() }) {
                if (byFmt.size == 1) {
                    byFmt[0].editionTag = explicitEdition(byFmt[0])
                    continue
                }
                for ((_, byYear) in byFmt.groupBy { it.year }) {
                    if (byYear.size == 1) {
                        byYear[0].editionTag = explicitEdition(byYear[0])
                        continue
                    }
                    val expls = byYear.map { explicitEdition(it) }
                    val explOk = expls.all { it.isNotEmpty() } && expls.map { it.lowercase(Locale.ROOT) }.distinct().size == byYear.size
                    val venueOk = byYear.all { it.venue.isNotBlank() } && byYear.map { it.venue.lowercase(Locale.ROOT) }.distinct().size == byYear.size
                    val pagesOk = byYear.all { it.pageCount > 0 } && byYear.map { it.pageCount }.distinct().size == byYear.size
                    val sizeOk = byYear.all { it.fileSize > 0 } && byYear.map { Fmt.size(it.fileSize) }.distinct().size == byYear.size
                    byYear.forEachIndexed { idx, it ->
                        it.editionTag = when {
                            explOk -> expls[idx]
                            venueOk -> "ed. ${LibraryOrganizer.safeSegment(it.venue, 22)}"
                            pagesOk -> "${it.pageCount} pag."
                            sizeOk -> "var. ${Fmt.size(it.fileSize)}"
                            else -> "var. ${idx + 1}"
                        }
                    }
                }
            }
        }
    }
}

object LibraryStore {
    private val lock = Any()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private lateinit var app: Context
    private lateinit var storeFile: File
    private lateinit var seenBrowserFile: File
    private val seenBrowser = mutableSetOf<String>()

    private val _entries = MutableStateFlow<List<LibraryEntry>>(emptyList())
    val entries: StateFlow<List<LibraryEntry>> = _entries

    private val _busy = MutableStateFlow(false)
    val busy: StateFlow<Boolean> = _busy

    private val _status = MutableStateFlow("")
    val status: StateFlow<String> = _status

    private val _version = MutableStateFlow(0)
    val version: StateFlow<Int> = _version

    fun init(ctx: Context) {
        if (::app.isInitialized) return
        app = ctx.applicationContext
        storeFile = File(app.filesDir, "library.json")
        seenBrowserFile = File(app.filesDir, "seen_browser.json")
        BrowserTrack.init(app.filesDir)
        load()
    }

    private fun load() {
        synchronized(lock) {
            val loaded = mutableListOf<LibraryEntry>()
            val arr = runCatching { JSONArray(storeFile.readText()) }.getOrNull()
            if (arr != null) {
                for (i in 0 until arr.length()) {
                    arr.optJSONObject(i)?.let { loaded.add(LibraryEntry.fromJson(it)) }
                }
            }
            val seen = runCatching { JSONArray(seenBrowserFile.readText()) }.getOrNull()
            if (seen != null) {
                for (i in 0 until seen.length()) seenBrowser.add(seen.optString(i))
            }
            AndroidAuthorCanonicalizer.apply(loaded)
            AndroidEditionResolver.assignEditionTags(loaded)
            _entries.value = LibraryOrganizer.sortEntries(loaded, Settings.libraryOrganization)
        }
    }

    /** Sincronizează istoricul DownloadManager cu biblioteca personală (pentru versiunile vechi înainte de 1.4.0). */
    fun reconcileDownloadHistory(items: List<DownloadItem>) {
        if (!::app.isInitialized) return
        var changed = false
        synchronized(lock) {
            val list = _entries.value.toMutableList()
            for (it in items) {
                if (it.state != DState.DONE || it.resultUri.isNullOrBlank()) continue
                val existing = list.firstOrNull { e ->
                    (it.libraryEntryId.isNotBlank() && e.id == it.libraryEntryId) || e.uri == it.resultUri
                }
                if (existing != null) {
                    it.libraryEntryId = existing.id
                    it.meta = existing
                    continue
                }
                val meta = AndroidMetadataReader.extract(app, it.resultUri!!, it.name)
                val entry = LibraryEntry(
                    uri = it.resultUri!!,
                    currentRelPath = it.name,
                    originalRelPath = it.name,
                    origin = "app",
                    source = it.source,
                    isArticle = meta.isArticle || (!it.isBook && it.expectPdf && meta.doi.isNotEmpty()),
                    title = meta.title,
                    authors = meta.authors,
                    year = meta.year,
                    venue = meta.venue,
                    language = meta.language,
                    format = FileNames.ext(it.name),
                    doi = meta.doi,
                    isbn = meta.isbn,
                    browserUrl = it.browserFallback ?: "",
                    fileSize = if (it.total > 0) it.total else it.received,
                    addedAtUtc = if (it.finishedAt > 0) it.finishedAt else System.currentTimeMillis(),
                )
                it.libraryEntryId = entry.id
                it.meta = entry
                list.add(entry)
                changed = true
            }
            if (changed) saveAndPublishLocked(list)
        }
    }

    fun registerFinishedDownload(item: DownloadItem, uri: String, savedName: String) {
        if (!::app.isInitialized) return
        val base = item.meta?.copy() ?: LibraryEntry()
        val parsed = AndroidMetadataReader.extract(app, uri, savedName)
        if (base.title.isBlank()) base.title = parsed.title
        if (base.authors.isEmpty()) base.authors = parsed.authors
        if (base.year == 0) base.year = parsed.year
        if (base.venue.isBlank()) base.venue = parsed.venue
        if (base.language.isBlank()) base.language = parsed.language
        if (base.doi.isBlank()) base.doi = parsed.doi
        if (base.isbn.isBlank()) base.isbn = parsed.isbn
        if (!base.isArticle && !item.isBook && parsed.isArticle) base.isArticle = true

        base.uri = uri
        base.currentRelPath = savedName
        base.originalRelPath = savedName
        base.origin = base.origin.ifBlank { "app" }
        if (base.source.isBlank()) base.source = item.source
        base.format = FileNames.ext(savedName).lowercase(Locale.ROOT)
        base.fileSize = if (item.total > 0) item.total else item.received
        if (item.browserFallback != null && base.browserUrl.isBlank()) base.browserUrl = item.browserFallback!!
        base.addedAtUtc = System.currentTimeMillis()

        val mode = Settings.libraryOrganization
        // curățăm intrările șterse între timp de pe disc
        synchronized(lock) {
            val alive = _entries.value.filter { uriExists(it.uri) }
            if (alive.size != _entries.value.size) saveAndPublishLocked(alive)
        }
        if (mode != "none") {
            val targetRel = LibraryOrganizer.relPathFor(base, mode)
            moveEntryFile(base, targetRel, usedTargets = currentRelSetExcluding(base.id))
            item.name = base.fileName()
            item.resultUri = base.uri
        }

        item.libraryEntryId = base.id
        item.meta = base

        synchronized(lock) {
            val list = _entries.value.toMutableList()
            list.removeAll { it.id == base.id || it.uri == base.uri }
            list.add(base)
            saveAndPublishLocked(list)
        }
    }

    /** Un fișier primit de pe calculator ([PhoneReceiver]): intră în bibliotecă cu datele știute acolo (titlu, autori, revistă…). */
    fun addReceived(part: File, fileName: String, size: Long, sha256: String, meta: JSONObject?, from: String): PhoneReceiver.Received {
        findExactDuplicate("", size, sha256)?.let { part.delete(); return PhoneReceiver.Received(it.displayTitle(), already = true) }
        val e = LibraryEntry(
            origin = "received", source = from, isArticle = meta?.optBoolean("article") ?: false,
            title = meta.str("title"), authors = meta.arr("authors").map { it.toString().trim() }.filter { it.isNotEmpty() }.toMutableList(),
            year = meta?.optInt("year") ?: 0, venue = meta.str("venue"), language = meta.str("lang"), doi = meta.str("doi"), isbn = meta.str("isbn"),
            pageCount = meta?.optInt("pages") ?: 0, contentHash = sha256,
        )
        val (uri, name) = DownloadManager.publish(part, fileName)
        val item = DownloadItem(name, from, isBook = meta?.has("article") == true && !e.isArticle, meta = e).apply { total = size }
        registerFinishedDownload(item, uri, name)
        return PhoneReceiver.Received((item.meta ?: e).displayTitle(), already = false)
    }

    fun changeOrganization(newMode: String, onDone: ((ReorgReport) -> Unit)? = null) {
        if (!::app.isInitialized || _busy.value) return
        _busy.value = true
        _status.value = if (newMode == "none") "Restabilesc starea inițială…" else "Reorganizez biblioteca…"
        scope.launch {
            val report = reorganizeBlocking(newMode)
            Settings.libraryOrganization = newMode
            synchronized(lock) {
                saveAndPublishLocked(_entries.value, newMode)
            }
            _busy.value = false
            _status.value = if (newMode == "none") {
                "Restabilit la starea inițială (${report.moved} fișiere)"
            } else {
                "Organizat: ${LibraryOrganizer.presetFor(newMode).name} (${report.moved} mutate)"
            }
            withContext(Dispatchers.Main) { onDone?.invoke(report) }
        }
    }

    private fun reorganizeBlocking(mode: String): ReorgReport {
        val snapshot = synchronized(lock) {
            _entries.value.map { it.copy(authors = it.authors.toMutableList()) }.toMutableList().also {
                AndroidAuthorCanonicalizer.apply(it)
                AndroidEditionResolver.assignEditionTags(it)
            }
        }
        Settings.libraryOrganization = mode
        val usedTargets = mutableSetOf<String>()
        val targets = mutableMapOf<String, String>()
        for (entry in snapshot) {
            if (!uriExists(entry.uri)) continue
            var desired = LibraryOrganizer.relPathFor(entry, mode)
            desired = makeUniqueRelPath(desired, usedTargets)
            usedTargets.add(desired.lowercase(Locale.ROOT))
            targets[entry.id] = desired
        }

        // Pasul 1: mutăm temporar fișierele a căror cale curentă blochează o altă destinație
        val targetValuesLower = targets.values.map { it.lowercase(Locale.ROOT) }.toSet()
        for (entry in snapshot) {
            val curLower = entry.currentRelPath.replace('\\', '/').lowercase(Locale.ROOT)
            val desired = targets[entry.id] ?: continue
            if (curLower in targetValuesLower && !desired.equals(entry.currentRelPath.replace('\\', '/'), true)) {
                val tmpName = "_reorg_tmp_${entry.id.take(6)}_${entry.fileName()}"
                moveEntryFile(entry, tmpName, usedTargets)
            }
        }

        // Pasul 2: mutăm fiecare fișier la calea finală
        var moved = 0
        var skipped = 0
        val errors = mutableListOf<String>()
        for (entry in snapshot) {
            val desired = targets[entry.id]
            if (desired == null) {
                skipped++
                continue
            }
            if (desired.equals(entry.currentRelPath.replace('\\', '/'), true)) {
                continue
            }
            val ok = moveEntryFile(entry, desired, usedTargets)
            if (ok) {
                moved++
                DownloadManager.syncFromLibraryEntry(entry)
            } else {
                skipped++
                errors.add(entry.fileName())
            }
        }
        cleanupEmptyDirsLegacy()
        synchronized(lock) {
            val list = _entries.value.map { cur ->
                snapshot.firstOrNull { it.id == cur.id } ?: cur
            }
            saveAndPublishLocked(list, mode)
        }
        return ReorgReport(moved, skipped, errors)
    }

    fun updateMetadata(id: String, title: String, authorsRaw: String, year: Int, venue: String, isArticle: Boolean, onDone: (() -> Unit)? = null) {
        if (!::app.isInitialized) return
        scope.launch {
            val list = synchronized(lock) { _entries.value.map { it.copy(authors = it.authors.toMutableList()) }.toMutableList() }
            val entry = list.firstOrNull { it.id == id } ?: return@launch
            entry.title = title.trim()
            entry.authors = AndroidMetadataReader.parseAuthorList(authorsRaw)
            entry.year = year
            entry.venue = venue.trim()
            entry.isArticle = isArticle
            val mode = Settings.libraryOrganization
        // curățăm intrările șterse între timp de pe disc
        synchronized(lock) {
            val alive = _entries.value.filter { uriExists(it.uri) }
            if (alive.size != _entries.value.size) saveAndPublishLocked(alive)
        }
            if (mode != "none" && uriExists(entry.uri)) {
                val desired = makeUniqueRelPath(LibraryOrganizer.relPathFor(entry, mode), currentRelSetExcluding(entry.id))
                if (!desired.equals(entry.currentRelPath, true)) moveEntryFile(entry, desired, currentRelSetExcluding(entry.id))
            }
            synchronized(lock) { saveAndPublishLocked(list) }
            withContext(Dispatchers.Main) { onDone?.invoke() }
        }
    }

    fun deleteEntry(entry: LibraryEntry, deleteFileFromDisk: Boolean) {
        if (!::app.isInitialized) return
        scope.launch {
            if (deleteFileFromDisk) {
                runCatching {
                    if (entry.uri.startsWith("file://")) {
                        File(entry.uri.removePrefix("file://")).delete()
                        cleanupEmptyDirsLegacy()
                    } else if (entry.uri.isNotBlank()) {
                        app.contentResolver.delete(Uri.parse(entry.uri), null, null)
                    }
                }
            }
            synchronized(lock) {
                val list = _entries.value.filterNot { it.id == entry.id }
                saveAndPublishLocked(list)
            }
            DownloadManager.removeByEntryId(entry.id, entry.uri)
        }
    }

    fun scanAllFolders(onDone: ((ScanReport) -> Unit)? = null) {
        if (!::app.isInitialized) return
        scope.launch {
            val manual = scanAppLibraryFolderBlocking()
            val (browser, needsPerm) = if (Settings.watchBrowserDownloads) scanBrowserDownloadsBlocking() else (0 to false)
            if (manual > 0 || browser > 0) {
                _status.value = buildString {
                    if (browser > 0) append("$browser din browser")
                    if (browser > 0 && manual > 0) append(" · ")
                    if (manual > 0) append("$manual adăugate manual")
                }
            }
            withContext(Dispatchers.Main) { onDone?.invoke(ScanReport(manual, browser, needsPerm)) }
        }
    }

    private fun scanAppLibraryFolderBlocking(): Int {
        var added = 0
        val existingUris = synchronized(lock) { _entries.value.map { it.uri }.toSet() }
        val existingPaths = synchronized(lock) { _entries.value.map { it.currentRelPath.lowercase(Locale.ROOT) }.toSet() }
        val newEntries = mutableListOf<LibraryEntry>()
        val mode = Settings.libraryOrganization
        // curățăm intrările șterse între timp de pe disc
        synchronized(lock) {
            val alive = _entries.value.filter { uriExists(it.uri) }
            if (alive.size != _entries.value.size) saveAndPublishLocked(alive)
        }

        val firstBaseline = seenBrowser.isEmpty()
        var touchedBaseline = false

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val proj = arrayOf(
                MediaStore.Downloads._ID,
                MediaStore.Downloads.DISPLAY_NAME,
                MediaStore.Downloads.RELATIVE_PATH,
                MediaStore.Downloads.SIZE,
                MediaStore.Downloads.DATE_ADDED,
                MediaStore.Downloads.IS_PENDING,
            )
            val basePrefix = Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER
            val sel = "${MediaStore.Downloads.RELATIVE_PATH} LIKE ? AND ${MediaStore.Downloads.IS_PENDING} = 0"
            runCatching {
                app.contentResolver.query(MediaStore.Downloads.EXTERNAL_CONTENT_URI, proj, sel, arrayOf("$basePrefix%"), null)?.use { c ->
                    val idxId = c.getColumnIndexOrThrow(MediaStore.Downloads._ID)
                    val idxName = c.getColumnIndexOrThrow(MediaStore.Downloads.DISPLAY_NAME)
                    val idxRel = c.getColumnIndexOrThrow(MediaStore.Downloads.RELATIVE_PATH)
                    val idxSize = c.getColumnIndexOrThrow(MediaStore.Downloads.SIZE)
                    val idxDate = c.getColumnIndexOrThrow(MediaStore.Downloads.DATE_ADDED)
                    while (c.moveToNext()) {
                        val name = c.getString(idxName) ?: continue
                        if (!AndroidMetadataReader.isSupportedName(name)) continue
                        val id = c.getLong(idxId)
                        val uriStr = ContentUris.withAppendedId(MediaStore.Downloads.EXTERNAL_CONTENT_URI, id).toString()
                        val relDir = (c.getString(idxRel) ?: "").trim('/')
                        val sub = relDir.removePrefix(basePrefix).trim('/')
                        val relPath = if (sub.isEmpty()) name else "$sub/$name"
                        if (uriStr in existingUris || relPath.lowercase(Locale.ROOT) in existingPaths) continue

                        val meta = AndroidMetadataReader.extract(app, uriStr, name)
                        if (meta.authors.isEmpty()) {
                            val (fa, art) = AndroidMetadataReader.recoverAuthorFromRelPath(relPath)
                            if (fa.isNotEmpty()) meta.authors = mutableListOf(fa)
                            if (art) meta.isArticle = true
                        }
                        val e = LibraryEntry(
                            uri = uriStr,
                            currentRelPath = relPath,
                            originalRelPath = relPath,
                            origin = "manual",
                            source = "Folder aplicație",
                            isArticle = meta.isArticle,
                            title = meta.title,
                            authors = meta.authors,
                            year = meta.year,
                            venue = meta.venue,
                            language = meta.language,
                            format = FileNames.ext(name).lowercase(Locale.ROOT),
                            doi = meta.doi,
                            isbn = meta.isbn,
                            fileSize = c.getLong(idxSize),
                            addedAtUtc = (c.getLong(idxDate) * 1000L).takeIf { it > 0 } ?: System.currentTimeMillis(),
                        )
                        if (mode != "none") {
                            val target = makeUniqueRelPath(LibraryOrganizer.relPathFor(e, mode), currentRelSetExcluding(e.id))
                            moveEntryFile(e, target, currentRelSetExcluding(e.id))
                        }
                        newEntries.add(e)
                        added++
                    }
                }
            }
        } else {
            val dir = legacyLibraryDir()
            if (dir.isDirectory) {
                dir.walkTopDown().filter { it.isFile && AndroidMetadataReader.isSupportedName(it.name) }.forEach { f ->
                    val uriStr = "file://" + f.absolutePath
                    val relPath = f.relativeTo(dir).path.replace('\\', '/')
                    if (uriStr !in existingUris && relPath.lowercase(Locale.ROOT) !in existingPaths) {
                        val meta = AndroidMetadataReader.extract(app, uriStr, f.name)
                        if (meta.authors.isEmpty()) {
                            val (fa, art) = AndroidMetadataReader.recoverAuthorFromRelPath(relPath)
                            if (fa.isNotEmpty()) meta.authors = mutableListOf(fa)
                            if (art) meta.isArticle = true
                        }
                        val e = LibraryEntry(
                            uri = uriStr,
                            currentRelPath = relPath,
                            originalRelPath = relPath,
                            origin = "manual",
                            source = "Folder aplicație",
                            isArticle = meta.isArticle,
                            title = meta.title,
                            authors = meta.authors,
                            year = meta.year,
                            venue = meta.venue,
                            language = meta.language,
                            format = FileNames.ext(f.name).lowercase(Locale.ROOT),
                            doi = meta.doi,
                            isbn = meta.isbn,
                            fileSize = f.length(),
                            addedAtUtc = f.lastModified().takeIf { it > 0 } ?: System.currentTimeMillis(),
                        )
                        if (mode != "none") {
                            val target = makeUniqueRelPath(LibraryOrganizer.relPathFor(e, mode), currentRelSetExcluding(e.id))
                            moveEntryFile(e, target, currentRelSetExcluding(e.id))
                        }
                        newEntries.add(e)
                        added++
                    }
                }
            }
        }

        if (newEntries.isNotEmpty()) {
            synchronized(lock) {
                val list = _entries.value.toMutableList()
                list.addAll(newEntries)
                saveAndPublishLocked(list)
            }
        }
        return added
    }

    private fun isTempDownloadName(name: String): Boolean {
        val lower = name.lowercase(Locale.ROOT)
        return lower.endsWith(".crdownload") || lower.endsWith(".part") || lower.endsWith(".tmp") || lower.endsWith(".download")
    }

    private fun scanBrowserDownloadsBlocking(): Pair<Int, Boolean> {
        val mode = Settings.libraryOrganization
        // curățăm intrările șterse între timp de pe disc
        synchronized(lock) {
            val alive = _entries.value.filter { uriExists(it.uri) }
            if (alive.size != _entries.value.size) saveAndPublishLocked(alive)
        }
        val move = Settings.moveBrowserDownloads
        var imported = 0
        val treeStr = Settings.browserTreeUri

        val firstBaseline = seenBrowser.isEmpty()
        var touchedBaseline = false

        if (Permissions.hasDirectStorageAccess(app)) {
            @Suppress("DEPRECATION")
            val dlDir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
            if (!dlDir.isDirectory) return 0 to false
            val topItems = dlDir.listFiles() ?: return 0 to false
            val files = mutableListOf<File>()
            for (item in topItems) {
                if (item.isFile) {
                    files.add(item)
                } else if (item.isDirectory && !item.name.equals(DownloadManager.FOLDER, true) && !item.name.startsWith(".")) {
                    item.listFiles()?.forEach { sub -> if (sub.isFile) files.add(sub) }
                }
            }
            for (f in files) {
                if (!f.isFile || f.length() <= 0L || isTempDownloadName(f.name) || !AndroidMetadataReader.isSupportedName(f.name)) continue
                val sig = "${f.absolutePath}|${f.length()}|${f.lastModified()}"
                val legacySig = "${f.name}|${f.length()}|${f.lastModified()}"
                if (sig in seenBrowser || legacySig in seenBrowser) continue
                val srcUri = "file://" + f.absolutePath
                if (findExactDuplicate(srcUri, f.length()) != null) {
                    seenBrowser.add(sig)
                    touchedBaseline = true
                    continue
                }
                val meta = AndroidMetadataReader.extract(app, srcUri, f.name)
                val md5Hex = md5OfUri(srcUri, f.length())
                val matched = BrowserTrack.matchFile(f.name, meta, md5Hex, f.lastModified())
                if (matched == null) {
                    if (firstBaseline || f.lastModified() < System.currentTimeMillis() - 120_000L) {
                        seenBrowser.add(sig)
                        touchedBaseline = true
                    }
                    continue
                }

                val dest = importFileIntoAppLibrary(f, meta, matched, move) ?: continue
                seenBrowser.add(sig)
                if (mode != "none") {
                    val target = makeUniqueRelPath(LibraryOrganizer.relPathFor(dest, mode), currentRelSetExcluding(dest.id))
                    moveEntryFile(dest, target, currentRelSetExcluding(dest.id))
                }
                synchronized(lock) {
                    val list = _entries.value.toMutableList()
                    list.add(dest)
                    saveAndPublishLocked(list)
                }
                saveSeenBrowser()
                imported++
            }
            if (touchedBaseline) saveSeenBrowser()
            return imported to false
        } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            if (treeStr.isBlank()) return 0 to true
            val treeUri = runCatching { Uri.parse(treeStr) }.getOrNull() ?: return 0 to true
            val hasPerm = app.contentResolver.persistedUriPermissions.any { it.uri == treeUri && it.isReadPermission }
            if (!hasPerm) return 0 to true

            val docId = runCatching { DocumentsContract.getTreeDocumentId(treeUri) }.getOrNull() ?: return 0 to true
            val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, docId)
            val proj = arrayOf(
                DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                DocumentsContract.Document.COLUMN_MIME_TYPE,
                DocumentsContract.Document.COLUMN_SIZE,
                DocumentsContract.Document.COLUMN_LAST_MODIFIED,
            )
            runCatching {
                app.contentResolver.query(childrenUri, proj, null, null, null)?.use { c ->
                    val iId = c.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DOCUMENT_ID)
                    val iName = c.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DISPLAY_NAME)
                    val iMime = c.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_MIME_TYPE)
                    val iSize = c.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_SIZE)
                    val iMod = c.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_LAST_MODIFIED)
                    while (c.moveToNext()) {
                        val mime = c.getString(iMime) ?: ""
                        if (mime == DocumentsContract.Document.MIME_TYPE_DIR) continue
                        val name = c.getString(iName) ?: continue
                        val size = c.getLong(iSize)
                        val mod = c.getLong(iMod)
                        if (size <= 0L || isTempDownloadName(name) || !AndroidMetadataReader.isSupportedName(name)) continue
                        val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, c.getString(iId))
                        val sig = "$name|$size|$mod"
                        if (sig in seenBrowser) continue

                        if (findExactDuplicate(docUri.toString(), size) != null) {
                            seenBrowser.add(sig)
                            touchedBaseline = true
                            continue
                        }

                        val meta = AndroidMetadataReader.extract(app, docUri.toString(), name)
                        val md5Hex = md5OfUri(docUri.toString(), size)
                        val matched = BrowserTrack.matchFile(name, meta, md5Hex, mod)
                        if (matched == null) {
                            if (firstBaseline || mod < System.currentTimeMillis() - 120_000L) {
                                seenBrowser.add(sig)
                                touchedBaseline = true
                            }
                            continue
                        }

                        val dest = copyDocIntoAppLibrary(docUri, name, meta, matched) ?: continue
                        seenBrowser.add(sig)
                        if (move) runCatching { DocumentsContract.deleteDocument(app.contentResolver, docUri) }
                        if (mode != "none") {
                            val target = makeUniqueRelPath(LibraryOrganizer.relPathFor(dest, mode), currentRelSetExcluding(dest.id))
                            moveEntryFile(dest, target, currentRelSetExcluding(dest.id))
                        }
                        synchronized(lock) {
                            val list = _entries.value.toMutableList()
                            list.add(dest)
                            saveAndPublishLocked(list)
                        }
                        saveSeenBrowser()
                        imported++
                    }
                }
            }
            if (touchedBaseline) saveSeenBrowser()
            return imported to false
        } else {
            return 0 to false
        }
    }

    private fun importFileIntoAppLibrary(src: File, meta: AndroidMetadataReader.Meta, matched: OpenedWork, move: Boolean): LibraryEntry? {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val mime = FileSafety.mimeFor(FileNames.ext(src.name))
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, src.name)
                put(MediaStore.Downloads.MIME_TYPE, mime)
                put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER + "/")
                put(MediaStore.Downloads.IS_PENDING, 1)
            }
            val destUri = app.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: return null
            return try {
                src.inputStream().use { inp ->
                    app.contentResolver.openOutputStream(destUri)!!.use { out -> inp.copyTo(out, 1 shl 16) }
                }
                values.clear(); values.put(MediaStore.Downloads.IS_PENDING, 0)
                app.contentResolver.update(destUri, values, null, null)
                if (move && src.delete()) {
                    MediaScannerConnection.scanFile(app, arrayOf(src.absolutePath), null, null)
                }
                val finalName = queryDisplayName(destUri) ?: src.name
                buildBrowserEntry(destUri.toString(), finalName, meta, matched)
            } catch (_: Exception) {
                runCatching { app.contentResolver.delete(destUri, null, null) }
                null
            }
        }
        return copyLegacyIntoAppLibrary(src, meta, matched, move)
    }

    private fun copyDocIntoAppLibrary(srcUri: Uri, fileName: String, meta: AndroidMetadataReader.Meta, matched: OpenedWork): LibraryEntry? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return null
        val mime = FileSafety.mimeFor(FileNames.ext(fileName))
        val values = ContentValues().apply {
            put(MediaStore.Downloads.DISPLAY_NAME, fileName)
            put(MediaStore.Downloads.MIME_TYPE, mime)
            put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER + "/")
            put(MediaStore.Downloads.IS_PENDING, 1)
        }
        val destUri = app.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: return null
        return try {
            app.contentResolver.openInputStream(srcUri)!!.use { inp ->
                app.contentResolver.openOutputStream(destUri)!!.use { out -> inp.copyTo(out, 1 shl 16) }
            }
            values.clear(); values.put(MediaStore.Downloads.IS_PENDING, 0)
            app.contentResolver.update(destUri, values, null, null)
            val finalName = queryDisplayName(destUri) ?: fileName
            buildBrowserEntry(destUri.toString(), finalName, meta, matched)
        } catch (_: Exception) {
            runCatching { app.contentResolver.delete(destUri, null, null) }
            null
        }
    }

    private fun copyLegacyIntoAppLibrary(src: File, meta: AndroidMetadataReader.Meta, matched: OpenedWork, move: Boolean): LibraryEntry? {
        val dir = legacyLibraryDir().apply { mkdirs() }
        var target = File(dir, src.name)
        var i = 2
        while (target.exists()) {
            target = File(dir, "${FileNames.stem(src.name)} ($i).${FileNames.ext(src.name)}"); i++
        }
        val ok = runCatching {
            if (move && src.renameTo(target)) true
            else {
                src.inputStream().use { inp -> target.outputStream().use { inp.copyTo(it) } }
                if (move) src.delete()
                true
            }
        }.getOrDefault(false)
        if (!ok) return null
        MediaScannerConnection.scanFile(app, arrayOf(target.absolutePath), arrayOf(FileSafety.mimeFor(FileNames.ext(target.name))), null)
        return buildBrowserEntry("file://" + target.absolutePath, target.name, meta, matched)
    }

    private fun buildBrowserEntry(uriStr: String, fileName: String, meta: AndroidMetadataReader.Meta, matched: OpenedWork): LibraryEntry {
        val authors = if (matched.authors.isNotBlank()) AndroidMetadataReader.parseAuthorList(matched.authors) else meta.authors
        return LibraryEntry(
            uri = uriStr,
            currentRelPath = fileName,
            originalRelPath = fileName,
            origin = "browser",
            source = matched.source.ifBlank { "Browser" },
            isArticle = matched.isArticle || meta.isArticle,
            title = matched.title.ifBlank { meta.title },
            authors = authors,
            year = if (matched.year > 0) matched.year else meta.year,
            venue = matched.venue.ifBlank { meta.venue },
            language = matched.language.ifBlank { meta.language },
            format = FileNames.ext(fileName).lowercase(Locale.ROOT),
            doi = matched.doi.ifBlank { meta.doi },
            isbn = matched.isbn.ifBlank { meta.isbn },
            md5 = matched.md5,
            browserUrl = matched.url,
            fileSize = querySize(uriStr),
            addedAtUtc = System.currentTimeMillis(),
        )
    }

    private fun moveEntryFile(entry: LibraryEntry, desiredRelPath: String, usedTargets: MutableSet<String>): Boolean {
        val rel = desiredRelPath.replace('\\', '/').trim('/')
        if (rel.isEmpty()) return false
        val slash = rel.lastIndexOf('/')
        val subDir = if (slash > 0) rel.substring(0, slash) else ""
        val fileName = if (slash > 0) rel.substring(slash + 1) else rel

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && !entry.uri.startsWith("file://")) {
            val uri = runCatching { Uri.parse(entry.uri) }.getOrNull() ?: return false
            val targetFolder = Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER + (if (subDir.isNotEmpty()) "/$subDir/" else "/")
            val values = ContentValues().apply {
                put(MediaStore.Downloads.RELATIVE_PATH, targetFolder)
                put(MediaStore.Downloads.DISPLAY_NAME, fileName)
            }
            val updated = runCatching { app.contentResolver.update(uri, values, null, null) }.getOrDefault(0)
            if (updated > 0) {
                val actualName = queryDisplayName(uri) ?: fileName
                entry.currentRelPath = if (subDir.isEmpty()) actualName else "$subDir/$actualName"
                return true
            }
            // MediaStore conflict or fallback: copy into target and delete old if possible
            val insertVals = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                put(MediaStore.Downloads.MIME_TYPE, FileSafety.mimeFor(FileNames.ext(fileName)))
                put(MediaStore.Downloads.RELATIVE_PATH, targetFolder)
                put(MediaStore.Downloads.IS_PENDING, 1)
            }
            val newUri = runCatching { app.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, insertVals) }.getOrNull() ?: return false
            val copied = runCatching {
                app.contentResolver.openInputStream(uri)!!.use { inp ->
                    app.contentResolver.openOutputStream(newUri)!!.use { out -> inp.copyTo(out, 1 shl 16) }
                }
                insertVals.clear(); insertVals.put(MediaStore.Downloads.IS_PENDING, 0)
                app.contentResolver.update(newUri, insertVals, null, null)
                true
            }.getOrDefault(false)
            if (!copied) {
                runCatching { app.contentResolver.delete(newUri, null, null) }
                return false
            }
            runCatching { app.contentResolver.delete(uri, null, null) }
            val actualName = queryDisplayName(newUri) ?: fileName
            entry.uri = newUri.toString()
            entry.currentRelPath = if (subDir.isEmpty()) actualName else "$subDir/$actualName"
            usedTargets.add(entry.currentRelPath.lowercase(Locale.ROOT))
            return true
        }

        // Android 8–9 or file:// URI
        val oldFile = if (entry.uri.startsWith("file://")) File(entry.uri.removePrefix("file://")) else return false
        if (!oldFile.isFile) return false
        val baseDir = legacyLibraryDir()
        var target = File(baseDir, rel.replace('/', File.separatorChar))
        target.parentFile?.mkdirs()
        if (target.exists() && !target.absolutePath.equals(oldFile.absolutePath, true)) {
            val stem = target.nameWithoutExtension
            val ext = target.extension
            var idx = 2
            while (target.exists()) {
                target = File(target.parentFile, if (ext.isEmpty()) "$stem ($idx)" else "$stem ($idx).$ext")
                idx++
            }
        }
        val movedOk = oldFile.renameTo(target) || runCatching {
            oldFile.inputStream().use { inp -> target.outputStream().use { inp.copyTo(it) } }
            oldFile.delete()
            true
        }.getOrDefault(false)
        if (!movedOk) return false
        entry.uri = "file://" + target.absolutePath
        entry.currentRelPath = target.relativeTo(baseDir).path.replace('\\', '/')
        MediaScannerConnection.scanFile(app, arrayOf(target.absolutePath), arrayOf(FileSafety.mimeFor(target.extension)), null)
        return true
    }

    private fun legacyLibraryDir(): File {
        @Suppress("DEPRECATION")
        val publicDir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), DownloadManager.FOLDER)
        return if (Permissions.canWriteLegacy(app) && (publicDir.isDirectory || publicDir.mkdirs())) publicDir
        else File(app.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: app.filesDir, DownloadManager.FOLDER).apply { mkdirs() }
    }

    private fun cleanupEmptyDirsLegacy() {
        val dir = legacyLibraryDir()
        if (!dir.isDirectory) return
        val dirs = dir.walkBottomUp().filter { it.isDirectory && it.absolutePath != dir.absolutePath }.toList()
        for (d in dirs) {
            if (d.listFiles()?.isEmpty() == true) runCatching { d.delete() }
        }
    }

    fun uriExists(uriStr: String?): Boolean {
        if (uriStr.isNullOrBlank()) return false
        if (uriStr.startsWith("file://")) return File(uriStr.removePrefix("file://")).exists()
        return runCatching { app.contentResolver.openFileDescriptor(Uri.parse(uriStr), "r")?.use { true } ?: false }.getOrDefault(false)
    }

    fun openEntry(ctx: Context, e: LibraryEntry) {
        val mime = FileSafety.mimeFor(e.resolvedFormat())
        val uri = uriForEntry(ctx, e) ?: run {
            Files.toast(ctx, "Fișierul nu mai există (a fost mutat sau șters)."); return
        }
        val intent = IntentView(uri, mime)
        try {
            ctx.startActivity(android.content.Intent.createChooser(intent, "Deschide cu").addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK))
        } catch (_: android.content.ActivityNotFoundException) {
            Files.toast(ctx, "Nicio aplicație nu poate deschide fișiere ${e.resolvedFormat().uppercase(Locale.ROOT)}.")
        }
    }

    fun shareEntry(ctx: Context, e: LibraryEntry) {
        val mime = FileSafety.mimeFor(e.resolvedFormat())
        val uri = uriForEntry(ctx, e) ?: run { Files.toast(ctx, "Fișierul nu mai există."); return }
        val i = android.content.Intent(android.content.Intent.ACTION_SEND)
            .setType(mime)
            .putExtra(android.content.Intent.EXTRA_STREAM, uri)
            .addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION)
        ctx.startActivity(android.content.Intent.createChooser(i, "Trimite").addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    private fun IntentView(uri: Uri, mime: String) = android.content.Intent(android.content.Intent.ACTION_VIEW)
        .setDataAndType(uri, mime)
        .addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION or android.content.Intent.FLAG_ACTIVITY_NEW_TASK)

    private fun uriForEntry(ctx: Context, e: LibraryEntry): Uri? {
        val u = e.uri
        if (u.isBlank()) return null
        if (u.startsWith("file://")) {
            val f = File(u.removePrefix("file://"))
            if (!f.exists()) return null
            return runCatching { androidx.core.content.FileProvider.getUriForFile(ctx, ctx.packageName + ".files", f) }.getOrNull()
        }
        return if (uriExists(u)) Uri.parse(u) else null
    }

    private fun queryDisplayName(uri: Uri): String? = runCatching {
        app.contentResolver.query(uri, arrayOf(MediaStore.Downloads.DISPLAY_NAME), null, null, null)?.use { c ->
            if (c.moveToFirst()) c.getString(0) else null
        }
    }.getOrNull()

    private fun querySize(uriStr: String): Long {
        if (uriStr.startsWith("file://")) return File(uriStr.removePrefix("file://")).length()
        return runCatching {
            app.contentResolver.query(Uri.parse(uriStr), arrayOf(MediaStore.Downloads.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getLong(0) else 0L
            } ?: 0L
        }.getOrDefault(0L)
    }

    private fun sha256OfUri(uriStr: String): String? = runCatching {
        val md = MessageDigest.getInstance("SHA-256")
        AndroidMetadataReader.openUriStream(app, uriStr)?.use { inp ->
            val buf = ByteArray(65536)
            while (true) {
                val n = inp.read(buf)
                if (n <= 0) break
                md.update(buf, 0, n)
            }
        } ?: return@runCatching null
        md.digest().joinToString("") { "%02x".format(it) }
    }.getOrNull()

    fun findExactDuplicate(uriStr: String, size: Long, precomputedSha: String? = null): LibraryEntry? {
        if (size <= 0L) return null
        val sizeMatches = synchronized(lock) { _entries.value.filter { it.fileSize == size && uriExists(it.uri) } }
        if (sizeMatches.isEmpty()) return null
        val candSha = precomputedSha?.takeIf { it.isNotBlank() } ?: sha256OfUri(uriStr) ?: return null
        var dirty = false
        var hit: LibraryEntry? = null
        for (e in sizeMatches) {
            if (e.contentHash.isBlank()) {
                val h = sha256OfUri(e.uri)
                if (!h.isNullOrBlank()) {
                    e.contentHash = h
                    dirty = true
                }
            }
            if (e.contentHash.equals(candSha, ignoreCase = true)) {
                hit = e
                break
            }
        }
        if (dirty) synchronized(lock) { saveAndPublishLocked(_entries.value) }
        return hit
    }

    private fun md5OfUri(uriStr: String, size: Long): String? {
        if (size <= 0 || size > 45 * 1024 * 1024L) return null
        return runCatching {
            val md = MessageDigest.getInstance("MD5")
            AndroidMetadataReader.openUriStream(app, uriStr)?.use { inp ->
                val buf = ByteArray(8192)
                while (true) {
                    val n = inp.read(buf)
                    if (n <= 0) break
                    md.update(buf, 0, n)
                }
            }
            md.digest().joinToString("") { "%02x".format(it) }
        }.getOrNull()
    }

    private fun currentRelSetExcluding(excludeId: String): MutableSet<String> = synchronized(lock) {
        _entries.value.filter { it.id != excludeId }.map { it.currentRelPath.replace('\\', '/').lowercase(Locale.ROOT) }.toMutableSet()
    }

    private fun makeUniqueRelPath(desired: String, used: Set<String>): String {
        val norm = desired.replace('\\', '/').trim('/')
        if (norm.lowercase(Locale.ROOT) !in used) return norm
        val slash = norm.lastIndexOf('/')
        val dir = if (slash > 0) norm.substring(0, slash + 1) else ""
        val name = if (slash > 0) norm.substring(slash + 1) else norm
        val stem = FileNames.stem(name)
        val ext = FileNames.ext(name)
        var i = 2
        while (true) {
            val cand = if (ext.isEmpty()) "$dir$stem ($i)" else "$dir$stem ($i).$ext"
            if (cand.lowercase(Locale.ROOT) !in used) return cand
            i++
        }
    }

    private fun saveAndPublishLocked(list: List<LibraryEntry>, mode: String = Settings.libraryOrganization) {
        val working = list.toMutableList()
        AndroidAuthorCanonicalizer.apply(working)
        AndroidEditionResolver.assignEditionTags(working)
        val sorted = LibraryOrganizer.sortEntries(working, mode)
        val arr = JSONArray()
        sorted.forEach { arr.put(it.toJson()) }
        val tmp = File(storeFile.parentFile, "library.json.tmp")
        runCatching {
            tmp.writeText(arr.toString())
            if (!tmp.renameTo(storeFile)) {
                storeFile.writeText(arr.toString())
                tmp.delete()
            }
        }
        _entries.value = sorted
        _version.value = _version.value + 1
    }

    private fun saveSeenBrowser() {
        val arr = JSONArray()
        seenBrowser.toList().takeLast(500).forEach { arr.put(it) }
        runCatching { seenBrowserFile.writeText(arr.toString()) }
    }

    // ------------------------------------------------------------------ căutare cărți și articole existente pe dispozitiv

    data class DeviceScanCandidate(
        val key: String,
        val uriStr: String,
        val fileName: String,
        val folder: String,
        val format: String,
        val fileSize: Long,
        val modifiedMs: Long,
        val meta: AndroidMetadataReader.Meta,
        val likelyBook: Boolean,
        val filterReason: String,
        var previousDecision: String = "", // "", "keep", "ignore", "imported"
        var isExactDuplicate: Boolean = false,
        var duplicateNote: String = "",
        var contentHash: String = "",
        var checked: Boolean = false,
    )

    object DeviceScanMemory {
        private val lock = Any()
        private val decisions = HashMap<String, JSONObject>()
        private var loaded = false

        private fun memFile(ctx: Context) = File(ctx.applicationContext.filesDir, "device_scan_memory.json")

        fun ensureLoaded(ctx: Context) {
            synchronized(lock) {
                if (loaded) return
                loaded = true
                val arr = runCatching { JSONArray(memFile(ctx).readText()) }.getOrNull() ?: return
                for (i in 0 until arr.length()) {
                    val o = arr.optJSONObject(i) ?: continue
                    val k = o.optString("k")
                    if (k.isNotEmpty()) decisions[k] = o
                }
            }
        }

        fun get(ctx: Context, key: String, size: Long, modMs: Long): String {
            ensureLoaded(ctx)
            synchronized(lock) {
                val o = decisions[key] ?: return ""
                return if (o.optLong("sz") == size && o.optLong("mod") == modMs) o.optString("dec") else ""
            }
        }

        fun set(ctx: Context, c: DeviceScanCandidate, decision: String) {
            ensureLoaded(ctx)
            synchronized(lock) {
                if (decision.isBlank()) decisions.remove(c.key)
                else decisions[c.key] = JSONObject().put("k", c.key).put("sz", c.fileSize).put("mod", c.modifiedMs).put("dec", decision)
                c.previousDecision = decision
            }
            save(ctx)
        }

        fun save(ctx: Context) {
            synchronized(lock) {
                val arr = JSONArray()
                decisions.values.forEach { arr.put(it) }
                runCatching { memFile(ctx).writeText(arr.toString()) }
            }
        }
    }

    private fun isLikelyBookCandidate(ctx: Context, uriStr: String, fileName: String, size: Long): Pair<Boolean, String> {
        val ext = FileNames.ext(fileName).lowercase(Locale.ROOT)
        val stem = FileNames.stem(fileName)
        if (BrowserTrack.isNonBookAdminName(stem)) return false to "nume de document administrativ"
        if (ext in setOf("epub", "mobi", "azw3", "azw", "djvu", "fb2", "cbz", "cbr", "chm", "lit")) {
            return if (size >= 5120L) (true to "") else (false to "fișier prea mic")
        }
        if (ext == "pdf") {
            if (size < 25 * 1024L) return false to "PDF prea mic (<25 KB)"
            return true to ""
        }
        return false to "document Word/TXT"
    }

    suspend fun scanDeviceForBooks(
        ctx: Context,
        includeFiltered: Boolean = false,
        onProgress: ((scanned: Int, found: Int, folder: String) -> Unit)? = null,
    ): List<DeviceScanCandidate> = withContext(Dispatchers.IO) {
        init(ctx)
        DeviceScanMemory.ensureLoaded(ctx)
        val appCtx = ctx.applicationContext
        val out = mutableListOf<DeviceScanCandidate>()
        val seenKeys = HashSet<String>()
        val existingUris = synchronized(lock) { _entries.value.map { it.uri }.toSet() }
        val scanBySize = HashMap<Long, MutableList<DeviceScanCandidate>>()
        val allowedExts = setOf("pdf", "epub", "mobi", "azw3", "azw", "djvu", "fb2", "cbz", "cbr", "chm", "lit")
        var scannedCount = 0
        var lastReportMs = 0L

        fun consider(uriStr: String, name: String, folderLabel: String, size: Long, modMs: Long) {
            scannedCount++
            val nowMs = System.currentTimeMillis()
            if (onProgress != null && (nowMs - lastReportMs >= 120L || scannedCount == 1)) {
                lastReportMs = nowMs
                onProgress(scannedCount, out.size, folderLabel)
            }
            if (uriStr in existingUris || size <= 0L) return
            val ext = FileNames.ext(name).lowercase(Locale.ROOT)
            if (ext !in allowedExts) return
            val key = "${name.lowercase(Locale.ROOT)}|$size|${uriStr.hashCode()}"
            if (!seenKeys.add(key)) return

            val (likely, reason) = isLikelyBookCandidate(appCtx, uriStr, name, size)
            if (!likely && !includeFiltered) return
            val meta = AndroidMetadataReader.extract(appCtx, uriStr, name)
            if (likely && BrowserTrack.isNonBookAdminName(meta.title) && !includeFiltered) return

            var prev = DeviceScanMemory.get(appCtx, key, size, modMs)
            var isDup = false
            var dupNote = ""
            var candSha = ""
            val libDup = findExactDuplicate(uriStr, size)
            if (libDup != null) {
                isDup = true
                dupNote = "dublură exactă (deja în bibliotecă)"
                prev = "imported"
                candSha = libDup.contentHash
            } else {
                val sameSize = scanBySize[size]
                if (!sameSize.isNullOrEmpty()) {
                    candSha = sha256OfUri(uriStr) ?: ""
                    if (candSha.isNotEmpty()) {
                        for (other in sameSize) {
                            if (other.contentHash.isEmpty()) other.contentHash = sha256OfUri(other.uriStr) ?: ""
                            if (other.contentHash.equals(candSha, true)) {
                                isDup = true
                                dupNote = "dublură exactă (${other.fileName})"
                                break
                            }
                        }
                    }
                }
            }

            val cand = DeviceScanCandidate(
                key = key,
                uriStr = uriStr,
                fileName = name,
                folder = folderLabel,
                format = ext,
                fileSize = size,
                modifiedMs = modMs,
                meta = meta,
                likelyBook = likely && !BrowserTrack.isNonBookAdminName(meta.title),
                filterReason = reason,
                previousDecision = prev,
                isExactDuplicate = isDup,
                duplicateNote = dupNote,
                contentHash = candSha,
                checked = !isDup && prev == "keep",
            )
            if (!isDup) scanBySize.getOrPut(size) { mutableListOf() }.add(cand)
            out.add(cand)
        }

        if (Permissions.hasDirectStorageAccess(appCtx)) {
            @Suppress("DEPRECATION")
            val root = Environment.getExternalStorageDirectory()
            @Suppress("DEPRECATION")
            val appBookDir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), DownloadManager.FOLDER).absolutePath
            val excludedRoots = setOf(
                "android", "dcim", "pictures", "movies", "music",
                "alarms", "notifications", "ringtones", "podcasts",
                "audiobooks", "recordings", "miui",
            )
            val priority = listOf("download", "documents", "books", "ebooks")
            val topDirs = (root.listFiles() ?: emptyArray())
                .filter { it.isDirectory && !it.name.startsWith(".") && it.name.lowercase(Locale.ROOT) !in excludedRoots }
                .sortedWith(compareBy({ priority.indexOf(it.name.lowercase(Locale.ROOT)).let { p -> if (p < 0) 99 else p } }, { it.name.lowercase(Locale.ROOT) }))
            for (top in topDirs) {
                top.walkTopDown()
                    .onEnter { d -> !d.name.startsWith(".") && !d.absolutePath.equals(appBookDir, true) }
                    .maxDepth(4)
                    .forEach { f ->
                        if (f.isFile && !isTempDownloadName(f.name)) {
                            val folderLabel = runCatching { f.parentFile?.relativeTo(root)?.path?.replace('\\', '/') }
                                .getOrNull()?.ifBlank { top.name } ?: top.name
                            consider("file://" + f.absolutePath, f.name, folderLabel, f.length(), f.lastModified())
                        }
                    }
            }
        } else {
            // 1. SAF folder conectat (ex. Download/Browser)
            val treeStr = Settings.browserTreeUri
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && treeStr.isNotBlank()) {
                val treeUri = runCatching { Uri.parse(treeStr) }.getOrNull()
                if (treeUri != null && appCtx.contentResolver.persistedUriPermissions.any { it.uri == treeUri && it.isReadPermission }) {
                    val stack = ArrayDeque<Pair<String, String>>()
                    runCatching { DocumentsContract.getTreeDocumentId(treeUri) }.getOrNull()?.let { rootId ->
                        stack.addLast(rootId to "Download")
                    }
                    while (stack.isNotEmpty()) {
                        val (docId, label) = stack.removeLast()
                        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, docId)
                        runCatching {
                            appCtx.contentResolver.query(
                                childrenUri,
                                arrayOf(
                                    DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                                    DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                                    DocumentsContract.Document.COLUMN_MIME_TYPE,
                                    DocumentsContract.Document.COLUMN_SIZE,
                                    DocumentsContract.Document.COLUMN_LAST_MODIFIED,
                                ),
                                null, null, null,
                            )?.use { c ->
                                while (c.moveToNext()) {
                                    val cid = c.getString(0) ?: continue
                                    val cname = c.getString(1) ?: continue
                                    val mime = c.getString(2) ?: ""
                                    if (mime == DocumentsContract.Document.MIME_TYPE_DIR) {
                                        if (!cname.equals(DownloadManager.FOLDER, true) && !cname.startsWith(".")) {
                                            stack.addLast(cid to "$label/$cname")
                                        }
                                        continue
                                    }
                                    val sz = c.getLong(3)
                                    val mod = c.getLong(4)
                                    val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, cid)
                                    consider(docUri.toString(), cname, label, sz, mod)
                                }
                            }
                        }
                    }
                }
            }

            // 2. MediaStore.Downloads (fără folderul Book Downloader)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val excludePrefix = (Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER).lowercase(Locale.ROOT)
                runCatching {
                    appCtx.contentResolver.query(
                        MediaStore.Downloads.EXTERNAL_CONTENT_URI,
                        arrayOf(MediaStore.Downloads._ID, MediaStore.Downloads.DISPLAY_NAME, MediaStore.Downloads.RELATIVE_PATH, MediaStore.Downloads.SIZE, MediaStore.Downloads.DATE_MODIFIED),
                        "${MediaStore.Downloads.IS_PENDING} = 0", null, null,
                    )?.use { c ->
                        while (c.moveToNext()) {
                            val name = c.getString(1) ?: continue
                            val rel = (c.getString(2) ?: "").trim('/')
                            if (rel.lowercase(Locale.ROOT).startsWith(excludePrefix)) continue
                            val docUri = ContentUris.withAppendedId(MediaStore.Downloads.EXTERNAL_CONTENT_URI, c.getLong(0))
                            consider(docUri.toString(), name, rel.ifBlank { "Download" }, c.getLong(3), c.getLong(4) * 1000L)
                        }
                    }
                }
            }
        }

        out.sortedBy { it.fileName.lowercase(Locale.ROOT) }
    }

    suspend fun importDeviceCandidates(ctx: Context, chosen: List<DeviceScanCandidate>, moveFiles: Boolean): Pair<Int, Int> = withContext(Dispatchers.IO) {
        init(ctx)
        var imported = 0
        var skippedDup = 0
        val batchHashes = HashSet<String>()
        val mode = Settings.libraryOrganization
        for (c in chosen) {
            val sha = c.contentHash.ifBlank { sha256OfUri(c.uriStr) ?: "" }
            if (findExactDuplicate(c.uriStr, c.fileSize, sha) != null || (sha.isNotEmpty() && !batchHashes.add("${c.fileSize}|$sha"))) {
                c.isExactDuplicate = true
                c.duplicateNote = "dublură exactă (deja în bibliotecă)"
                DeviceScanMemory.set(app, c, "imported")
                c.checked = false
                skippedDup++
                continue
            }
            val entry: LibraryEntry? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val mime = FileSafety.mimeFor(c.format)
                val vals = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, c.fileName)
                    put(MediaStore.Downloads.MIME_TYPE, mime)
                    put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + DownloadManager.FOLDER + "/")
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val destUri = app.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, vals) ?: continue
                val ok = runCatching {
                    AndroidMetadataReader.openUriStream(app, c.uriStr)!!.use { inp ->
                        app.contentResolver.openOutputStream(destUri)!!.use { out -> inp.copyTo(out, 1 shl 16) }
                    }
                    vals.clear(); vals.put(MediaStore.Downloads.IS_PENDING, 0)
                    app.contentResolver.update(destUri, vals, null, null)
                    true
                }.getOrDefault(false)
                if (!ok) {
                    runCatching { app.contentResolver.delete(destUri, null, null) }
                    null
                } else {
                    if (moveFiles) {
                        if (c.uriStr.startsWith("file://")) {
                            val srcFile = File(c.uriStr.removePrefix("file://"))
                            if (srcFile.delete()) {
                                MediaScannerConnection.scanFile(app, arrayOf(srcFile.absolutePath), null, null)
                            }
                        } else {
                            val srcUri = runCatching { Uri.parse(c.uriStr) }.getOrNull()
                            if (srcUri != null) {
                                runCatching { DocumentsContract.deleteDocument(app.contentResolver, srcUri) }
                                    .onFailure { runCatching { app.contentResolver.delete(srcUri, null, null) } }
                            }
                        }
                    }
                    val finalName = queryDisplayName(destUri) ?: c.fileName
                    LibraryEntry(
                        uri = destUri.toString(),
                        currentRelPath = finalName,
                        originalRelPath = finalName,
                        origin = "manual",
                        source = "Scanare telefon",
                        isArticle = c.meta.isArticle,
                        title = c.meta.title,
                        authors = c.meta.authors,
                        year = c.meta.year,
                        venue = c.meta.venue,
                        language = c.meta.language,
                        format = c.format,
                        doi = c.meta.doi,
                        isbn = c.meta.isbn,
                        fileSize = c.fileSize,
                        addedAtUtc = System.currentTimeMillis(),
                    )
                }
            } else {
                val srcFile = File(c.uriStr.removePrefix("file://"))
                if (!srcFile.isFile) continue
                val dir = legacyLibraryDir().apply { mkdirs() }
                var target = File(dir, srcFile.name)
                var i = 2
                while (target.exists()) {
                    target = File(dir, "${FileNames.stem(srcFile.name)} ($i).${FileNames.ext(srcFile.name)}"); i++
                }
                val ok = runCatching {
                    if (moveFiles && srcFile.renameTo(target)) true
                    else {
                        srcFile.inputStream().use { inp -> target.outputStream().use { inp.copyTo(it) } }
                        if (moveFiles) srcFile.delete()
                        true
                    }
                }.getOrDefault(false)
                if (!ok) null else {
                    MediaScannerConnection.scanFile(app, arrayOf(target.absolutePath), arrayOf(FileSafety.mimeFor(c.format)), null)
                    LibraryEntry(
                        uri = "file://" + target.absolutePath,
                        currentRelPath = target.name,
                        originalRelPath = target.name,
                        origin = "manual",
                        source = "Scanare telefon",
                        isArticle = c.meta.isArticle,
                        title = c.meta.title,
                        authors = c.meta.authors,
                        year = c.meta.year,
                        venue = c.meta.venue,
                        language = c.meta.language,
                        format = c.format,
                        doi = c.meta.doi,
                        isbn = c.meta.isbn,
                        fileSize = c.fileSize,
                        pageCount = c.meta.pageCount,
                        contentHash = sha,
                        addedAtUtc = System.currentTimeMillis(),
                    )
                }
            }
            if (entry != null) {
                entry.pageCount = c.meta.pageCount
                entry.contentHash = sha
                if (mode != "none") {
                    val targetRel = makeUniqueRelPath(LibraryOrganizer.relPathFor(entry, mode), currentRelSetExcluding(entry.id))
                    moveEntryFile(entry, targetRel, currentRelSetExcluding(entry.id))
                }
                synchronized(lock) {
                    val list = _entries.value.toMutableList()
                    list.add(entry)
                    saveAndPublishLocked(list)
                }
                DeviceScanMemory.set(app, c, "imported")
                c.checked = false
                imported++
            }
        }
        imported to skippedDup
    }
}
