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

    fun recordSuccess(host: String) { if (host.isEmpty()) return; synchronized(map) { val s = get(host); s.ok++; s.lastOk = System.currentTimeMillis() }; changed() }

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

    fun reset() { synchronized(map) { map.clear(); aliases.clear(); dirty = true }; save(true) }
}
