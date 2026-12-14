package io.github.realbasescu.bookdownloader

import java.text.Normalizer

/** Potrivirea textelor (port al StoreSearch din versiunea Windows): fără diacritice, pe cuvinte, cu forme apropiate. */
object TextMatch {
    fun fold(s: String?): String {
        if (s.isNullOrEmpty()) return ""
        val d = Normalizer.normalize(s.lowercase(), Normalizer.Form.NFD)
        val sb = StringBuilder(d.length)
        for (c in d) if (Character.getType(c) != Character.NON_SPACING_MARK.toInt()) sb.append(c)
        return sb.toString().replace('ß', 's').replace('ł', 'l').replace('ø', 'o').replace('æ', 'a')
    }

    private val stop = setOf(
        "de", "si", "la", "a", "al", "ale", "un", "o", "cu", "pe", "din", "in", "sau", "the", "of", "and", "an", "to", "for",
        "der", "die", "das", "und", "le", "les", "des", "du", "et", "el", "los", "las", "il", "lo", "di", "e", "y", "von", "van", "vol"
    )
    private val nonWord = Regex("[^a-z0-9]+")

    fun tokens(query: String?): List<String> =
        fold(query).split(nonWord).filter { it.isNotEmpty() && (it.length > 1 || it[0].isDigit()) && it !in stop }.distinct()

    fun isIsbn(q: String?): Boolean = Regex("^(97[89])?\\d{9}[\\dXx]$").matches((q ?: "").replace(Regex("[\\s-]"), ""))

    /**
     * Același cuvânt cu altă terminație („monadologia” – „Monadologie”, „Leibniz” – „Leibnitz”). Doar pentru cuvinte lungi,
     * cu rădăcina comună de cel puțin 6 litere și terminații scurte.
     */
    fun similarWords(w: String, t: String): Boolean {
        if (t.length < 6 || w.length < 5 || w == t) return w == t
        if (!t.all { it.isLetter() } || !w.all { it.isLetter() }) return false
        var l = 0
        val max = minOf(w.length, t.length)
        while (l < max && w[l] == t[l]) l++
        val tw = w.length - l
        val tt = t.length - l
        return l >= maxOf(6, t.length - 2) && tw <= 3 && tt <= 2 && tw + tt <= 4
    }

    private val wordRx = Regex("[\\p{L}\\p{N}]+")

    private fun similarWord(folded: String, token: String): Boolean {
        if (token.length < 6 || folded.length < 5) return false
        if (!folded.contains(token.substring(0, 6))) return false
        return wordRx.findAll(folded).any { similarWords(it.value, token) }
    }

    /** Textul (deja trecut prin fold) conține termenul: ca parte dintr-un cuvânt, ca întreg sau într-o formă apropiată. */
    fun hasTerm(folded: String, token: String): Boolean = folded.contains(token) || similarWord(folded, token)

    /** Numele de familie al unui autor („Popescu, Ion” sau „Ion Popescu”). */
    fun surname(author: String?): String {
        if (author.isNullOrBlank()) return ""
        val a = author.split(';', '&')[0].trim()
        if (a.contains(',')) return a.split(',')[0].trim()
        return a.split(' ').filter { it.isNotEmpty() }.lastOrNull() ?: ""
    }

    fun norm(s: String?): String {
        var x = fold(s ?: "")
        x = x.replace(Regex("\\(.*?\\)|\\[.*?]"), " ")
        x = x.replace(Regex("[^a-z0-9 ]"), " ")
        return x.replace(Regex("\\s+"), " ").trim()
    }

    fun year(s: String?): Int? = Regex("\\b(1[4-9]\\d\\d|20\\d\\d)\\b").find(s ?: "")?.value?.toInt()
}

/**
 * Transformă textul liber din coloana „Author(s)” a LibGen într-o listă de nume.
 * Port al src/parsers/authors/ din totallynotdavid/books (licență MIT), prin versiunea C#.
 */
object AuthorParser {
    private const val L = "a-zа-яёA-ZА-ЯЁ"
    private const val U = "A-ZА-ЯЁ"
    private val nameSuffix = Regex("^(?:jr|sr|ii|iii|iv|esq|phd|md)\\.?$", RegexOption.IGNORE_CASE)
    private val nameTitle = Regex("^(?:st|dr|prof|sir|rev|fr)\\.?$", RegexOption.IGNORE_CASE)
    private val andSplit = Regex("\\s+(?:and|&)\\s+")
    private val periodDetect = Regex("([$L]{3,})\\.\\s*(?=[$U]|$)")
    private val periodSplit = Regex("([$L]{3,})\\.\\s+")
    private val trailingPeriod = Regex("([$L]{3,})\\.\\s*$", RegexOption.IGNORE_CASE)
    private val abbreviations = mapOf(
        "coll." to "Collection", "coll" to "Collection", "ed." to "Editor", "ed" to "Editor", "eds." to "Editors", "eds" to "Editors",
        "comp." to "Compiler", "comp" to "Compiler", "trans." to "Translator", "trans" to "Translator",
    )
    private val bibliographic = setOf("Collection", "Editor", "Editors", "Compiler", "Translator")

    fun parse(authorText: String?, publisherFallback: String?): List<String> {
        if (authorText.isNullOrBlank()) return emptyList()
        val processed = splitAuthors(removeBrackets(authorText)).map { applyTransforms(it) }.filter { it.isNotEmpty() }
        return applyPublisherFallback(processed, publisherFallback)
    }

    private fun clean(parts: List<String>) = parts.map { it.trim() }.filter { it.isNotEmpty() }

    private fun splitAuthors(text: String): List<String> {
        if (text.contains(";")) return clean(text.split(';'))
        if (!(text.contains(" & ") || text.contains(" and "))) {
            val count = periodDetect.findAll(text).count { !nameTitle.matches(it.groupValues[1]) }
            if (count >= 2) {
                val parts = mutableListOf<String>()
                var start = 0
                for (m in periodSplit.findAll(text)) {
                    if (nameTitle.matches(m.groupValues[1])) continue
                    val end = m.range.first + m.groupValues[1].length
                    if (end >= start) parts.add(text.substring(start, end))
                    start = m.range.last + 1
                }
                parts.add(text.substring(minOf(start, text.length)))
                return clean(parts)
            }
        }
        if (text.contains(",") && (text.contains(", and ") || text.contains(", & "))) {
            return clean(text.split(',').flatMap { seg -> if (seg.contains(" and ") || seg.contains(" & ")) seg.split(andSplit) else listOf(seg) })
        }
        if (text.contains(" and ") || text.contains(" & ")) return clean(text.split(andSplit))
        if (text.contains(",")) {
            val parts = text.split(',').map { it.trim() }
            if (parts.size == 3) {
                val (last, first, third) = parts
                if (last.isEmpty() || first.isEmpty() || third.isEmpty()) return parts
                if (nameSuffix.matches(third) || nameTitle.matches(third)) return listOf(text)
                return listOf("$first $last", third)
            }
            if (parts.size == 2) {
                val w0 = parts[0].split(Regex("\\s+")).size
                val w1 = parts[1].split(Regex("\\s+")).size
                if (w0 <= 3 && w1 <= 2) return listOf(text)
            }
            return parts
        }
        return listOf(text)
    }

    private fun removeBrackets(t: String) = t.replace(Regex("\\s*\\[.*?]\\s*"), " ").trim()
    private fun removeParentheses(t: String) = t.replace(Regex("\\s*\\(.*?\\)\\s*"), " ").trim()
    private fun removePrefixes(t: String) = t.replace(Regex("^(By|Illustrated\\s+By)\\s+", RegexOption.IGNORE_CASE), "")
        .replace(Regex("^(Составитель\\s*-|Русский\\sТекст\\s*-|Иллюстрации\\s*-)\\s*", RegexOption.IGNORE_CASE), "").trim()
    private fun expandAbbreviations(t: String) = abbreviations[t.lowercase().trim()] ?: t
    private fun removeTrailingPeriod(t: String) = trailingPeriod.replace(t, "$1")

    private fun reverseLastNameFirst(t: String): String {
        if (!t.contains(",")) return t
        val p = t.split(',').map { it.trim() }
        if (p.any { it.isEmpty() }) return t
        if (p.size == 2) return p[1] + " " + p[0]
        if (p.size == 3) {
            if (nameSuffix.matches(p[2])) return p[1] + " " + p[0] + " " + p[2]
            if (nameTitle.matches(p[2])) return p[2] + " " + p[1] + " " + p[0]
        }
        return t
    }

    private fun capitalizeWords(t: String): String {
        if (Regex("^https?://", RegexOption.IGNORE_CASE).containsMatchIn(t)) return t
        val words = t.split(Regex("\\s+")).toMutableList()
        for (i in words.indices) {
            val w = words[i]
            if (i > 0 && i == words.size - 1 && Regex("^(?:ii|iii|iv)$", RegexOption.IGNORE_CASE).matches(w)) { words[i] = w.uppercase(); continue }
            if (w.isEmpty() || w.contains(".")) continue
            if (w != w.lowercase() && w != w.uppercase()) continue   // McNelly, DeVito
            words[i] = Regex("(^|['-])(.)").replace(w.lowercase()) { m -> m.groupValues[1] + m.groupValues[2].uppercase() }
        }
        return words.joinToString(" ")
    }

    private fun applyTransforms(t0: String): String {
        var t = removeBrackets(t0)
        t = removeParentheses(t)
        t = removePrefixes(t)
        t = expandAbbreviations(t)
        t = removeTrailingPeriod(t)
        t = reverseLastNameFirst(t)
        t = capitalizeWords(t)
        return t.trim()
    }

    private fun applyPublisherFallback(authors: List<String>, publisherFallback: String?): List<String> {
        val publisher = (publisherFallback ?: "").replace(Regex(",?\\s*\\d{4}.*$"), "").trim()
        if (publisher.isEmpty()) return authors
        val mapped = authors.map { if (it in bibliographic) publisher else it }
        return mapped.filterIndexed { i, a -> a != publisher || mapped.indexOf(a) == i }
    }
}
