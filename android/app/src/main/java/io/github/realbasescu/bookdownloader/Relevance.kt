package io.github.realbasescu.bookdownloader

import java.io.File
import java.net.URI
import java.net.URLDecoder

/**
 * Relevanța rezultatelor, aceeași ca în aplicația pentru Windows (src/Relevance.cs): un rezultat rămâne doar dacă are
 * cuvintele căutate în câmpul ales (titlu, autor, editură…), autorii se potrivesc cu prenume sau cu inițiala
 * prenumelui, aceeași carte venită din mai multe surse devine un singur rând cu variante, iar fișierele care sunt doar
 * fragmente de previzualizare se recunosc.
 */
object Relevance {
    // cuvinte de legătură care nu trebuie să existe neapărat în titlu
    private val stop = setOf(
        "a", "an", "the", "of", "and", "or", "in", "on", "to", "for", "with", "by", "at", "from",
        "de", "la", "si", "din", "cu", "pe", "un", "o", "al", "ale", "ai", "lui", "despre", "pentru", "sau", "prin", "ca", "ce",
        "le", "les", "des", "du", "et", "en", "une", "der", "die", "das", "und", "von", "zu", "im", "il", "lo", "gli", "di", "e",
        "del", "della", "el", "los", "las", "y", "van", "vol",
    )
    private val nonWord = Regex("[^a-z0-9]+")

    fun fold(s: String?): String = TextMatch.fold(s).replace('œ', 'o').replace('đ', 'd').replace('ı', 'i')

    fun words(s: String?): List<String> = fold(s).split(nonWord).filter { it.isNotEmpty() }

    /** Cuvintele care trebuie găsite: fără cuvintele de legătură (dacă rămâne ceva) și fără litere izolate. */
    fun required(q: String?): List<String> {
        val w = words(q).filter { it.length > 1 || it[0].isDigit() }.distinct()
        val strong = w.filter { it !in stop }
        return strong.ifEmpty { w }
    }

    /** Același cuvânt, cu altă terminație: „fericită” ~ „fericirea”, „moartea” ~ „moarte”, „Leibniz” ~ „Leibnizian”. */
    fun wordMatch(t: String, w: String): Boolean {
        if (t == w) return true
        if (t[0].isDigit() || w[0].isDigit()) return false
        val max = maxOf(t.length, w.length); val min = minOf(t.length, w.length)
        if (min < 4) return false
        var cp = 0
        while (cp < min && t[cp] == w[cp]) cp++
        return cp >= maxOf(4, max - 3)
    }

    private fun allIn(req: List<String>, words: List<String>): Boolean =
        req.isNotEmpty() && req.all { t -> words.any { w -> wordMatch(t, w) } }

    private val mainTitleRx = Regex("^(.+?)(?:\\s*[:;—–]\\s|\\s+-\\s|\\s*\\(|\\s*\\[|\\s*/\\s)")

    /** Titlul fără subtitlu („Moartea fericită: roman” → „Moartea fericită”). */
    fun mainTitle(t0: String?): String {
        val t = t0 ?: ""
        val m = mainTitleRx.find(t)
        return (if (m != null && m.groupValues[1].trim().length >= 2) m.groupValues[1] else t).trim()
    }

    /** 3 = titlul este exact cel căutat; 2 = îl conține ca expresie; 1 = are toate cuvintele; 0 = nu se potrivește. */
    fun titleScore(title: String?, q: String): Int {
        val fq = words(q).joinToString(" ")
        if (fq.isEmpty()) return 0
        val ft = words(title).joinToString(" "); val fm = words(mainTitle(title)).joinToString(" ")
        if (ft == fq || fm == fq) return 3
        if (" $ft ".contains(" $fq ")) return 2
        return if (allIn(required(q), words(title))) 1 else 0
    }

    /**
     * Un nume de autor se potrivește cu căutarea dacă are toate cuvintele ei: „Oana Șerban” găsește „Șerban, Oana”,
     * „Oana-Maria Șerban” și „O. Șerban” (inițiala prenumelui), nu și „Octavian Șerban”; „Șerban” găsește toți Șerbanii.
     * 2 = toate cuvintele întregi; 1 = un prenume doar prin inițială; 0 = nu se potrivește.
     */
    fun authorMatch(name: String?, q: String): Int {
        val all = words(q)
        val qw = all.filter { it.length == 1 || it !in stop }.ifEmpty { all }
        val aw = words(name)
        if (qw.isEmpty() || aw.isEmpty()) return 0
        var full = false; var viaInitial = false
        for (t in qw) {
            if (t.length == 1) {
                // inițială în căutare („O. Șerban”): orice prenume cu aceeași literă
                if (aw.none { it[0] == t[0] }) return 0
                viaInitial = true; continue
            }
            if (aw.any { w -> w == t || (w.length >= 5 && t.length >= 5 && wordMatch(t, w) && kotlin.math.abs(w.length - t.length) <= 2) }) { full = true; continue }
            // inițiala prenumelui în numele autorului („O. Șerban” când se caută „Oana Șerban”)
            if (aw.any { it.length == 1 && it[0] == t[0] }) { viaInitial = true; continue }
            return 0
        }
        if (!full) return 0
        return if (viaInitial) 1 else 2
    }

    fun authorsScore(authors: List<String>?, q: String): Int = (authors ?: emptyList()).maxOfOrNull { authorMatch(it, q) } ?: 0

    /** Cât de bine se potrivește o carte cu căutarea în câmpul ales (t, a, s, y, p, i sau „q”/mai multe = oriunde). */
    fun bookScore(b: Book, q: String, field: String): Int = when (field) {
        "t" -> titleScore(b.title, q)
        "a" -> authorsScore(b.authors, q).let { if (it > 0) 1 + it else 0 }
        "p" -> if (b.publisher.isEmpty()) 1 else if (allIn(required(q), words(b.publisher))) 2 else 0
        "i" -> {
            val d = q.replace(Regex("[^0-9Xx]"), "").uppercase(); val bi = b.isbn.replace(Regex("[^0-9Xx;,]"), "").uppercase()
            if (bi.isEmpty() || bi.contains(d) || (isbn10To13(d).isNotEmpty() && bi.contains(isbn10To13(d)))) 2 else 1
        }
        "y" -> if (b.year != null && q.trim() == b.year.toString()) 2 else if (b.year != null) 0 else 1
        "s" -> 1   // seria nu vine de la toate sursele: rămâne ordinea sursei
        else -> {
            val ts = titleScore(b.title, q)
            if (ts >= 2) ts + 1
            else if (allIn(required(q), words(b.title + " " + b.authors.joinToString(" ") + " " + b.publisher + " " + (b.year?.toString() ?: "") + " " + b.isbn))) 1 else 0
        }
    }

    private fun isbn10To13(d: String): String {
        if (d.length != 10) return ""
        val s = "978" + d.substring(0, 9)
        var sum = 0
        for (i in 0 until 12) sum += (s[i] - '0') * (if (i % 2 == 0) 1 else 3)
        return s + ((10 - sum % 10) % 10)
    }

    /**
     * Articolele, după modul căutării: 1 = titlu (toate cuvintele în titlu, titlul exact sus), 2 = autor (un autor cu numele
     * căutat, cu prenume sau inițială), 0 = temă (neschimbat: filtrul temei îl face TopicFilter).
     */
    fun rankArticles(list: List<Article>, q: String, mode: Int): List<Article> {
        if (mode != 1 && mode != 2) return list
        return list.mapIndexed { i, a -> Triple(a, i, if (mode == 1) titleScore(a.title, q) else authorsScore(a.authors, q)) }
            .filter { it.third > 0 }.sortedWith(compareByDescending<Triple<Article, Int, Int>> { it.third }.thenBy { it.second }).map { it.first }
    }

    fun accessTier(access: String): Int = when (access) {
        BookAccess.FILE -> 0; BookAccess.FREE -> 1; BookAccess.BORROW -> 2; BookAccess.PAGE -> 3; BookAccess.CATALOG -> 4
        else -> 5   // previzualizare
    }

    /** Alternare între surse (primele rezultate ale fiecăreia sus); același fișier (sursă și id, sau MD5) o singură dată. */
    fun interleave(lists: List<List<Book>>): List<Book> {
        val res = mutableListOf<Book>()
        val seen = HashSet<String>()
        val longest = lists.maxOfOrNull { it.size } ?: 0
        for (i in 0 until longest) for (l in lists) {
            if (i >= l.size) continue
            val b = l[i]
            if (seen.add((if (b.hasMd5) "md5:" + b.id else b.source + "|" + b.id).lowercase())) res.add(b)
        }
        return res
    }

    /**
     * Căutarea precisă: rămân doar rezultatele care se potrivesc cu câmpul ales, cele mai potrivite sus
     * (titlul exact, apoi expresia, apoi toate cuvintele), iar la potrivire egală întâi cele descărcabile.
     */
    fun rank(books: List<Book>, q: String, field: String): List<Book> =
        books.mapIndexed { i, b -> Triple(b, i, bookScore(b, q, field)) }.filter { it.third > 0 }
            .sortedWith(compareByDescending<Triple<Book, Int, Int>> { it.third }.thenBy { accessTier(it.first.access) }.thenBy { it.second })
            .map { it.first }

    /**
     * Căutarea tematică după titlul unei opere („Moartea fericită”): dacă tema este exact titlul unei cărți cu autor
     * cunoscut, traducerile temei („Happy Death”) aduc și cărți fără legătură („Happy Death Day”); rămân doar cărțile
     * acelui autor și cele care au în titlu chiar expresia căutată.
     */
    fun workFilter(books: List<Book>, q: String): List<Book> {
        if (required(q).size < 2) return books
        val exact = books.filter { it.authors.isNotEmpty() && titleScore(it.title, q) == 3 }
        if (exact.isEmpty()) return books
        val surnames = exact.flatMap { b -> b.authors.map { surname(it) } }.filter { it.length >= 3 }.toHashSet()
        if (surnames.isEmpty() || surnames.size > 2) return books   // mai mulți autori cu același titlu: e o temă, nu o operă
        return books.filter { b -> titleScore(b.title, q) >= 2 || b.authors.any { a -> words(a).any { it in surnames } } }
    }

    /** Numele de familie (folded): „Camus, Albert” → camus, „Albert Camus” → camus. */
    fun surname(author: String?): String {
        if (author.isNullOrEmpty()) return ""
        val a = author.split(';', '&')[0]
        if (a.contains(',')) return words(a.split(',')[0]).maxByOrNull { it.length } ?: ""
        return words(a).filter { it.length > 1 }.lastOrNull() ?: ""
    }

    private fun groupTitle(b: Book) = words(mainTitle(b.title)).joinToString(" ")

    private fun sameAuthors(a: Book, b: Book): Boolean {
        if (a.authors.isEmpty() || b.authors.isEmpty()) return true
        val sa = a.authors.flatMap { words(it) }.filter { it.length >= 3 }.toHashSet()
        return b.authors.flatMap { words(it) }.any { it.length >= 3 && it in sa }
    }

    /**
     * Aceeași carte din mai multe surse (același titlu fără subtitlu și un autor comun) devine un singur rând: varianta
     * cea mai ușor de obținut (fișier, apoi online…) e afișată, iar toate variantele stau în variants.
     */
    fun group(books: List<Book>): List<Book> {
        // un rând deja grupat se desface în variantele lui; fiecare fișier (sursă și id) o singură dată
        val flat = mutableListOf<Book>()
        val seen = HashSet<String>()
        for (b0 in books) for (b in b0.variants?.takeIf { it.isNotEmpty() } ?: listOf(b0)) if (seen.add((b.source + "|" + b.id).lowercase())) flat.add(b)
        flat.forEach { it.variants = null }

        val groups = mutableListOf<MutableList<Book>>()
        val byTitle = HashMap<String, MutableList<MutableList<Book>>>()
        for (b in flat) {
            val k = groupTitle(b)
            if (k.isEmpty()) { groups.add(mutableListOf(b)); continue }
            val cands = byTitle.getOrPut(k) { mutableListOf() }
            var g = cands.firstOrNull { x -> x.any { sameAuthors(it, b) } }
            if (g == null) { g = mutableListOf(); cands.add(g); groups.add(g) }
            g.add(b)
        }
        return groups.map { g ->
            val ordered = g.withIndex().sortedWith(compareBy({ accessTier(it.value.access) }, { it.index })).map { it.value }
            ordered[0].also { it.variants = if (ordered.size > 1) ordered else null }
        }
    }

    /** Sursele unui rând (cu variante): „LibGen, Anna's Archive, Google Books”. */
    fun sourcesOf(b: Book): List<String> = (b.variants ?: listOf(b)).map { if (it.source == "Web") it.mirror ?: "Web" else it.source }.distinct()

    /** Formatele descărcabile ale unui rând (cu variante). */
    fun formatsOf(b: Book): List<String> =
        (b.variants ?: listOf(b)).filter { it.access == BookAccess.FILE && it.fileType.isNotEmpty() }.map { it.fileType.lowercase() }.distinct()

    /** Ce diferă între variante (format, mărime, an, editură, limbă), pentru alegerea sursei. */
    fun variantText(v: Book): String = buildList {
        add(if (v.source == "Web") v.mirror ?: "Web" else v.source)
        if (v.fileType.isNotEmpty()) add(v.fileType.uppercase())
        if (v.fileSize.isNotEmpty()) add(v.fileSize)
        v.year?.let { add(it.toString()) }
        if (v.publisher.isNotEmpty()) add(v.publisher)
        if (v.language.isNotEmpty()) add(v.language)
        if (v.access != BookAccess.FILE) add(v.access)
    }.joinToString(" · ")

    // ------------------------------------------------------------------ previzualizări (fragmente, nu cartea întreagă)

    private val previewMarker = Regex(
        "(?:^|[^a-z])(?:sample|samples|preview|excerpt|extract|leseprobe|fragment|fragmente|extras|teaser|look-?inside|probeseiten|front-?matter|anteprima|extrait|primul-capitol|first-chapter|chapter-?1)(?:[^a-z]|$)")

    /** Linkul sau numele fișierului spune că e un fragment („…-sample.pdf”, „leseprobe”, „fragment”). */
    fun previewName(urlOrName: String?): Boolean {
        if (urlOrName.isNullOrEmpty()) return false
        val s = runCatching { val u = URI(urlOrName); URLDecoder.decode((u.rawPath ?: "") + " " + (u.rawQuery ?: ""), "UTF-8") }.getOrNull() ?: urlOrName
        return previewMarker.containsMatchIn(fold(s).replace('_', '-'))
    }

    private val linearizedRx = Regex("/Linearized[^>]{0,200}?/N\\s+(\\d+)")
    private val pagesRx = Regex("/Type\\s*/Pages\\b[^<>]{0,300}?/Count\\s+(\\d+)|/Count\\s+(\\d+)[^<>]{0,300}?/Type\\s*/Pages\\b")

    /** Numărul de pagini al unui PDF din primii octeți (antetul /Linearized /N sau /Type /Pages /Count); -1 dacă nu se vede. */
    fun pdfPagesFromHead(latin1: String?): Int {
        if (latin1.isNullOrEmpty()) return -1
        linearizedRx.find(latin1)?.let { return it.groupValues[1].toInt() }
        var best = -1
        for (c in pagesRx.findAll(latin1)) {
            val n = (c.groupValues[1].ifEmpty { c.groupValues[2] }).toIntOrNull() ?: continue
            if (n > best) best = n
        }
        return best
    }

    /** Numărul de pagini al unui PDF fără a încărca fișierul în RAM (antet/coadă, apoi scanare în blocuri mici). */
    fun pdfPagesInFile(f: File): Int = runCatching {
        if (!f.isFile || f.length() <= 0L) return -1
        val len = f.length()
        val window = 131_072
        var headStr = ""
        var tailStr = ""
        java.io.RandomAccessFile(f, "r").use { raf ->
            val hLen = minOf(window.toLong(), len).toInt()
            val h = ByteArray(hLen)
            raf.readFully(h)
            headStr = String(h, Charsets.ISO_8859_1)
            if (len > hLen.toLong()) {
                val tLen = minOf(window.toLong(), len - hLen).toInt()
                val t = ByteArray(tLen)
                raf.seek(len - tLen)
                raf.readFully(t)
                tailStr = String(t, Charsets.ISO_8859_1)
            }
        }
        val fromDict = maxOf(pdfPagesFromHead(headStr), pdfPagesFromHead(tailStr))
        if (fromDict > 0) return fromDict
        // Un PDF peste 25 MB fără /Count vizibil nu este o previzualizare de <= 30 pagini
        if (len > 25L * 1024 * 1024) return -1
        countPdfPageObjectsStreaming(f, PREVIEW_MAX_PAGES + 1)
    }.getOrDefault(-1)

    private fun isPdfWs(b: Int): Boolean =
        b == 0x20 || b == 0x0A || b == 0x0D || b == 0x09 || b == 0x0C || b == 0x00

    private fun isAsciiLetter(b: Int): Boolean =
        (b in 65..90) || (b in 97..122)

    private fun countPdfPageObjectsStreaming(f: File, stopAfter: Int): Int {
        val typeTag = byteArrayOf(47, 84, 121, 112, 101) // /Type
        val pageTag = byteArrayOf(47, 80, 97, 103, 101) // /Page
        val maxWs = 16
        val carryGuard = 32
        val buf = ByteArray(65536)
        var carry = 0
        var count = 0

        fun scanRange(limitStart: Int, totalEnd: Int, atEof: Boolean): Boolean {
            var i = 0
            while (i < limitStart) {
                if (buf[i] != typeTag[0]) { i++; continue }
                if (i + typeTag.size + pageTag.size > totalEnd) break
                var ok = true
                for (k in 1 until typeTag.size) {
                    if (buf[i + k] != typeTag[k]) { ok = false; break }
                }
                if (!ok) { i++; continue }
                var p = i + typeTag.size
                var ws = 0
                while (p < totalEnd && ws < maxWs && isPdfWs(buf[p].toInt() and 0xFF)) {
                    p++; ws++
                }
                if (p + pageTag.size > totalEnd) { i++; continue }
                for (k in pageTag.indices) {
                    if (buf[p + k] != pageTag[k]) { ok = false; break }
                }
                if (!ok) { i++; continue }
                val afterIdx = p + pageTag.size
                val isPageObj = if (afterIdx < totalEnd) {
                    !isAsciiLetter(buf[afterIdx].toInt() and 0xFF)
                } else {
                    atEof
                }
                if (isPageObj) {
                    count++
                    if (count >= stopAfter) return true
                    i = afterIdx
                } else {
                    i++
                }
            }
            return false
        }

        f.inputStream().use { inp ->
            while (true) {
                val n = inp.read(buf, carry, buf.size - carry)
                if (n <= 0) {
                    if (carry > 0) scanRange(carry, carry, atEof = true)
                    break
                }
                val total = carry + n
                val scanLimit = if (total > carryGuard) total - carryGuard else 0
                if (scanLimit > 0) {
                    if (scanRange(scanLimit, total, atEof = false)) return count
                    val rem = total - scanLimit
                    System.arraycopy(buf, scanLimit, buf, 0, rem)
                    carry = rem
                } else {
                    carry = total
                }
            }
        }
        return if (count > 0) count else -1
    }

    /** Pragul sub care un PDF de carte e de fapt o previzualizare. */
    const val PREVIEW_MAX_PAGES = 30

    /**
     * Un fișier „de carte” care e de fapt o previzualizare: numele o spune, PDF-ul are cel mult 30 de pagini sau e prea
     * mic pentru o carte (PDF sub 80 KB, EPUB sub 25 KB).
     */
    fun looksLikePreview(type: String?, size: Long, pages: Int, url: String?): Boolean {
        if (previewName(url)) return true
        val t = (type ?: "").lowercase()
        if (t == "pdf" && pages in 1..PREVIEW_MAX_PAGES) return true
        if (t == "pdf" && size in 1 until 80 * 1024) return true
        if (t == "epub" && size in 1 until 25 * 1024) return true
        return false
    }
}
