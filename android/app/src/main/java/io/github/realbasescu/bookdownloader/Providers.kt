package io.github.realbasescu.bookdownloader

import java.io.File
import java.util.Locale

class ProviderStat(val host: String) {
    var speed = 0.0          // medie exponențială, octeți/s
    var bestSpeed = 0.0
    var ok = 0
    var fail = 0
    var bytes = 0L
    var lastOk = 0L
    var lastFail = 0L
    var lastError = ""
    val successRate get() = (ok + 1.0) / (ok + fail + 2.0)
}

/**
 * Memoria vitezelor de descărcare: fiecare transfer actualizează viteza serverului care a trimis efectiv fișierul;
 * linkurile se încearcă apoi în ordinea scorului (viteză × rată de reușită, penalizare pentru eșecurile recente).
 */
object ProviderStats {
    private const val ALPHA = 0.35
    private const val UNKNOWN_PRIOR = 400.0 * 1024
    private val map = HashMap<String, ProviderStat>()
    private val aliases = HashMap<String, String>()
    /** Serverele care au spus „ocupat / prea multe cereri” (429, 503): nu le mai întrebăm până la [Cooldown.until]. */
    private val cooldowns = HashMap<String, Cooldown>()
    private class Cooldown(val until: Long, val strikes: Int, val reason: String)
    /** Un server aflat în pauză: până când (ms) și ce a răspuns (ex. „HTTP 503”). */
    class Cooling(val server: String, val until: Long, val reason: String)
    private const val COOLDOWN_MIN = 20.0
    private const val COOLDOWN_MAX_MIN = 240.0
    private const val SHORT_COOLDOWN_MIN = 5.0
    private lateinit var file: File
    @Volatile private var dirty = false
    private var lastSave = 0L

    fun init(dir: File) {
        file = File(dir, "providers.tsv")
        synchronized(map) {
            runCatching {
                if (!file.exists()) return
                for (line in file.readLines()) {
                    if (line.startsWith("#")) continue
                    val p = line.split('\t')
                    if (p.size >= 2 && p[0] == "alias") { aliases[p[1]] = p.getOrElse(2) { "" }; continue }
                    if (p.size >= 4 && p[0] == "cooldown") {
                        val until = p[2].toLongOrNull() ?: 0
                        if (until > System.currentTimeMillis() - 6 * 3600_000L) cooldowns[p[1]] = Cooldown(until, p[3].toIntOrNull() ?: 0, p.getOrElse(4) { "" })
                        continue
                    }
                    if (p.size < 9) continue
                    val s = get(p[0])
                    s.speed = p[1].toDoubleOrNull() ?: 0.0; s.bestSpeed = p[2].toDoubleOrNull() ?: 0.0
                    s.ok = p[3].toIntOrNull() ?: 0; s.fail = p[4].toIntOrNull() ?: 0; s.bytes = p[5].toLongOrNull() ?: 0
                    s.lastOk = p[6].toLongOrNull() ?: 0; s.lastFail = p[7].toLongOrNull() ?: 0; s.lastError = p[8]
                }
            }
        }
    }

    private fun get(host: String) = map.getOrPut(host.lowercase()) { ProviderStat(host.lowercase()) }

    fun save(force: Boolean) {
        val text: String
        synchronized(map) {
            if (!dirty || (!force && System.currentTimeMillis() - lastSave < 10_000)) return
            val sb = StringBuilder("# host\tviteza\tviteza_max\treusite\tesecuri\toctet\tultima_reusita\tultimul_esec\tultima_eroare\n")
            for (s in map.values) sb.append(s.host).append('\t').append(String.format(Locale.US, "%.0f", s.speed)).append('\t')
                .append(String.format(Locale.US, "%.0f", s.bestSpeed)).append('\t').append(s.ok).append('\t').append(s.fail).append('\t')
                .append(s.bytes).append('\t').append(s.lastOk).append('\t').append(s.lastFail).append('\t')
                .append(s.lastError.replace('\t', ' ').replace('\n', ' ')).append('\n')
            for ((k, v) in aliases) sb.append("alias\t").append(k).append('\t').append(v).append('\n')
            for ((k, c) in cooldowns) sb.append("cooldown\t").append(k).append('\t').append(c.until).append('\t').append(c.strikes).append('\t')
                .append(c.reason.replace('\t', ' ').replace('\n', ' ')).append('\n')
            text = sb.toString(); dirty = false; lastSave = System.currentTimeMillis()
        }
        runCatching { file.writeText(text) }
    }

    private fun changed() { dirty = true; save(false) }

    fun recordAlias(from: String, to: String) {
        if (from.isEmpty() || to.isEmpty() || from.equals(to, true)) return
        synchronized(map) { if (aliases[from.lowercase()] == to.lowercase()) return; aliases[from.lowercase()] = to.lowercase(); dirty = true }
    }

    fun recordSpeed(host: String, bytes: Long, seconds: Double) {
        if (host.isEmpty() || seconds < 1.5 || bytes < 128 * 1024) return
        val v = bytes / seconds
        synchronized(map) {
            val s = get(host)
            s.speed = if (s.speed <= 0) v else s.speed * (1 - ALPHA) + v * ALPHA
            if (v > s.bestSpeed) s.bestSpeed = v
            s.bytes += bytes
        }
        changed()
    }

    fun recordSuccess(host: String) {
        if (host.isEmpty()) return
        synchronized(map) { val s = get(host); s.ok++; s.lastOk = System.currentTimeMillis(); cooldowns.remove(host.lowercase()) }
        changed()
    }

    /**
     * Serverul a răspuns 429 sau 503 („prea multe cereri”, „ocupat”): nu-l mai întrebăm o vreme, ca să nu arătăm ca un
     * robot care bate la ușă (asta duce la blocarea adresei). Pauza e de 20 de minute și se dublează (până la 4 ore) dacă
     * refuză din nou imediat după ce expiră; un Retry-After mai lung trimis de server are prioritate.
     * shortPause: erorile de legătură (502, 504) primesc doar 5 minute, fără să crească pauza. Întoarce ora de sfârșit (ms).
     */
    fun startCooldown(host: String, retryAfterMs: Long?, reason: String, shortPause: Boolean): Long {
        val until: Long
        synchronized(map) {
            val key = host.lowercase()
            val now = System.currentTimeMillis()
            val old = cooldowns[key]
            val recent = old != null && now - old.until < 6 * 3600_000L
            val strikes = if (shortPause) (if (recent) old!!.strikes else 0) else (if (recent) old!!.strikes + 1 else 1)
            var minutes = if (shortPause) SHORT_COOLDOWN_MIN else minOf(COOLDOWN_MAX_MIN, COOLDOWN_MIN * Math.pow(2.0, maxOf(0, strikes - 1).toDouble()))
            if (retryAfterMs != null) minutes = maxOf(minutes, minOf(COOLDOWN_MAX_MIN, retryAfterMs / 60000.0))
            until = now + (minutes * 60000).toLong()
            cooldowns[key] = Cooldown(until, strikes, reason)
            val s = get(host); s.fail++; s.lastFail = now; s.lastError = "$reason (pauză până la ${Fmt.clock(until)})"
        }
        changed()
        return until
    }

    /** E în pauză hostul unui link sau serverul la care duce linkul (ex. libgen.li → cdn2.booksdl.lc)? null = se poate încerca. */
    fun cooling(host: String): Cooling? = synchronized(map) {
        if (host.isEmpty()) return null
        val now = System.currentTimeMillis()
        listOf(host.lowercase(), resolve(host)).mapNotNull { h -> cooldowns[h]?.takeIf { it.until > now }?.let { Cooling(h, it.until, it.reason) } }
            .maxByOrNull { it.until }
    }

    fun recordFailure(host: String, reason: String?) {
        if (host.isEmpty()) return
        synchronized(map) { val s = get(host); s.fail++; s.lastFail = System.currentTimeMillis(); s.lastError = reason ?: "" }
        changed()
    }

    private fun resolve(host: String): String = aliases[host.lowercase()]?.takeIf { it.isNotEmpty() } ?: host.lowercase()
    fun resolveHost(host: String) = synchronized(map) { resolve(host) }

    fun expectedSpeed(host: String): Double = synchronized(map) {
        map[resolve(host)]?.takeIf { it.speed > 0 }?.let { return it.speed }
        val known = map.values.filter { it.speed > 0 }.map { it.speed }.sorted()
        if (known.isEmpty()) UNKNOWN_PRIOR else maxOf(UNKNOWN_PRIOR / 2, known[known.size / 2])
    }

    fun score(host: String): Double {
        val speed = expectedSpeed(host)
        synchronized(map) {
            if ((cooldowns[resolve(host)]?.until ?: 0) > System.currentTimeMillis()) return 0.0   // în pauză: ultimul
            val s = map[resolve(host)] ?: return speed * 0.5
            var score = speed * s.successRate
            val minutes = (System.currentTimeMillis() - s.lastFail) / 60000.0
            if (s.lastFail > s.lastOk && minutes < 30) score *= 0.15 + 0.85 * (minutes / 30.0)
            return score
        }
    }

    fun order(urls: List<String>): List<String> =
        urls.withIndex().map { Triple(it.value, it.index, score(Http.hostOf(it.value))) }
            .sortedWith(compareByDescending<Triple<String, Int, Double>> { it.third }.thenBy { it.second }).map { it.first }

    fun snapshot(): List<ProviderStat> = synchronized(map) { map.values.toList() }.sortedByDescending { score(it.host) }

    fun reset() { synchronized(map) { map.clear(); aliases.clear(); cooldowns.clear(); dirty = true }; save(true) }
}
