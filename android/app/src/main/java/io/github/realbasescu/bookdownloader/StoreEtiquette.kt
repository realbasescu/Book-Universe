package io.github.realbasescu.bookdownloader

import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap

/**
 * Bunele maniere față de magazine (ca pe Windows), ca aplicația să nu pară un robot și să nu fie blocată:
 * ține minte, pe domeniu, dacă site-ul trebuie citit direct în browserul intern (data viitoare: o singură cerere),
 * dacă a cerut verificarea „nu sunt robot” (pauză 12–24 h, fără nicio cerere) sau nu a răspuns (pauză 30 min).
 * Se păstrează între porniri, în filesDir/stores-etiquette.tsv.
 */
object StoreEtiquette {
    private class Info(@Volatile var render: Boolean = false, @Volatile var blockedUntil: Long = 0, @Volatile var downUntil: Long = 0)

    private val map = ConcurrentHashMap<String, Info>()
    private var file: File? = null

    fun init(dir: File) {
        file = File(dir, "stores-etiquette.tsv")
        runCatching {
            file?.takeIf { it.exists() }?.readLines()?.forEach { line ->
                val p = line.split('\t')
                if (p.size >= 4 && p[0].isNotEmpty()) map[p[0].lowercase()] = Info(p[1] == "1", p[2].toLongOrNull() ?: 0, p[3].toLongOrNull() ?: 0)
            }
        }
    }

    @Synchronized private fun save() {
        val f = file ?: return
        runCatching {
            f.writeText(map.entries.joinToString("\n") { (k, v) -> "$k\t${if (v.render) "1" else "0"}\t${v.blockedUntil}\t${v.downUntil}" })
        }
    }

    private fun get(domain: String) = map.getOrPut(domain.lowercase()) { Info() }
    private fun peek(domain: String) = map[domain.lowercase()]

    fun prefersRender(domain: String) = peek(domain)?.render == true
    fun noteRender(domain: String) { val i = get(domain); if (!i.render) { i.render = true; save() } }
    fun noteBlocked(domain: String, hours: Int) { get(domain).blockedUntil = System.currentTimeMillis() + hours * 3_600_000L; save() }
    fun noteDown(domain: String) { get(domain).downUntil = System.currentTimeMillis() + 30 * 60_000L; save() }
    fun isBlocked(domain: String) = (peek(domain)?.blockedUntil ?: 0) > System.currentTimeMillis()

    /** Motivul pentru care nu trimitem acum nicio cerere către site (null = putem verifica). */
    fun pauseReason(domain: String): String? {
        val i = peek(domain) ?: return null
        val now = System.currentTimeMillis()
        if (i.blockedUntil > now)
            return "a cerut recent verificarea „nu sunt robot”: fără cereri automate până la " +
                SimpleDateFormat("dd.MM HH:mm", Locale.ROOT).format(Date(i.blockedUntil)) + "; deschide în browser"
        if (i.downUntil > now)
            return "nu a răspuns recent: următoarea verificare după " + SimpleDateFormat("HH:mm", Locale.ROOT).format(Date(i.downUntil)) + "; poți deschide site-ul în browser"
        return null
    }

    /** Anulează pauzele (de ex. din „Reîncarcă lista”). */
    fun clearPauses() {
        for (i in map.values) { i.blockedUntil = 0; i.downUntil = 0 }
        save()
    }
}
