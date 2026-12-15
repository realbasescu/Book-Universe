package io.github.realbasescu.bookdownloader

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.TimeZone
import kotlin.math.cos
import kotlin.math.sqrt

/**
 * Librăriile și anticariatele de pe hartă, din instantaneul OpenStreetMap inclus în aplicație
 * (port al Bookshops.LoadOsm / ToJson din versiunea Windows).
 */
object Bookshops {
    private val antiqRx = Regex("anticar|antikv|antiqu|second[- ]?hand|carte veche|carti vechi|used book|buchantiquariat|antikvar", RegexOption.IGNORE_CASE)

    /** Site-urile verificate ale locurilor din OpenStreetMap care nu au unul acolo: nume | oraș | site | tip. */
    private val knownSites = listOf(
        listOf("galeriile cismigiu", "bucuresti", "https://galeriile-cismigiu.ro/", "anticariat"),
        listOf("anticariat academic", "cluj-napoca", "https://anticariat-academic.ro/", "anticariat"),
        listOf("radivon", "brasov", "https://anticariatradivon.ro/", "anticariat"),
        listOf("antic exlibris", "bucuresti", "", "anticariat"),
        listOf("bookstory", "cluj-napoca", "https://bookstory.ro/", ""),
        listOf("cartea de nisip", "timisoara", "https://librariacarteadenisip.ro/", ""),
        listOf("compas", "satu mare", "https://librariacompas.ro/", ""),
        listOf("viata crestina", "cluj-napoca", "https://viata-crestina.ro/", ""),
        listOf("agir", "bucuresti", "https://agir.ro/librarie/", ""),
        listOf("cu dichis", "popesti-leordeni", "https://librariacudichis.ro/", ""),
        listOf("pauline", "bucuresti", "https://pauline.ro/", ""),
        listOf("libmag", "bucuresti", "https://libmag.ro/", ""),
        listOf("universitaria", "constanta", "https://librariauniversitaria.ro/", ""),
        listOf("bookcity", "alba iulia", "https://bookcity.ro/", ""),
        listOf("bookcity", "iasi", "https://bookcity.ro/", ""),
        listOf("koinonia", "cluj-napoca", "https://koinonia.ro/", ""),
        listOf("koffer", "cluj-napoca", "https://koinonia.ro/", ""),
        listOf("librarul cu papion", "timisoara", "https://librarulcupapion.ro/", ""),
        listOf("tritonic", "bucuresti", "https://tritonic.ro/", ""),
    )

    private fun tag(t: JSONObject, k: String) = t.optString(k, "").trim()
    private fun first(t: JSONObject, vararg keys: String): String {
        for (k in keys) { val v = tag(t, k); if (v.isNotEmpty()) return v.split(';')[0].trim() }
        return ""
    }
    private fun normUrl(u0: String): String {
        val u = u0.trim()
        if (u.isEmpty()) return ""
        return if (u.startsWith("http", true)) u else "https://" + u.trimStart('/')
    }
    private fun facebook(v0: String): String {
        val v = v0.trim()
        if (v.isEmpty()) return ""
        if (Regex("^(https?://)?([a-z0-9-]+\\.)?(facebook|fb)\\.com/", RegexOption.IGNORE_CASE).containsMatchIn(v)) return normUrl(v)
        val n = v.trimStart('@')
        return if (Regex("^[A-Za-z0-9.\\-]{3,}$").matches(n) && !n.contains("..")) "https://www.facebook.com/$n" else ""
    }

    private fun km(lat1: Double, lon1: Double, lat2: Double, lon2: Double): Double {
        val dLat = (lat2 - lat1) * 111.2
        val dLon = (lon2 - lon1) * 111.2 * cos(Math.toRadians((lat1 + lat2) / 2))
        return sqrt(dLat * dLat + dLon * dLon)
    }

    private val generic = Regex("\\b(librari[ai]|librariile|libraria|anticariat(ul)?|editura|carti?|online|ro)\\b|\\([^)]*\\)|[^\\p{L}\\p{N} ]", RegexOption.IGNORE_CASE)

    /** Cuvântul distinctiv al numelui unui magazin („Librăriile Humanitas” → „humanitas”), ca în versiunea Windows. */
    private fun storeKey(s: Store): String {
        val n = generic.replace(TextMatch.fold(s.name), " ").replace(Regex("\\s+"), " ").trim()
        return if (n.length >= 3 && n !in setOf("all", "rao", "art", "trei")) n else ""
    }

    private fun siteOf(s: Store): String = runCatching {
        val u = java.net.URI(s.build("x")); u.scheme + "://" + u.host + "/"
    }.getOrDefault("")

    private fun wordIn(text: String, w: String) = Regex("(^|[^a-z0-9])" + Regex.escape(w) + "($|[^a-z0-9])").containsMatchIn(text)

    /** Mesajul „data” pentru pagina hărții (locuri + orașe), construit din instantaneul OpenStreetMap. */
    fun mapJson(ctx: Context): String {
        val text = ctx.assets.open("map/bookshops-osm.json").use { it.readBytes().toString(Charsets.UTF_8) }
        val root = JSONObject(text)
        val places = JSONArray()
        val towns = mutableListOf<JSONObject>()
        val pending = mutableListOf<JSONObject>()
        val els = root.optJSONArray("elements") ?: JSONArray()
        for (i in 0 until els.length()) {
            val e = els.optJSONObject(i) ?: continue
            val t = e.optJSONObject("tags") ?: continue
            val c = if (e.has("lat")) e else e.optJSONObject("center") ?: continue
            if (!c.has("lat") || !c.has("lon")) continue
            val lat = c.optDouble("lat"); val lon = c.optDouble("lon")
            val place = tag(t, "place")
            if (place.isNotEmpty()) {
                val n = tag(t, "name")
                if (n.isNotEmpty()) towns.add(JSONObject().put("n", n).put("lat", lat).put("lon", lon)
                    .put("p", tag(t, "population").replace(".", "").replace(" ", "").toIntOrNull() ?: 0).put("c", place == "city"))
                continue
            }
            val shop = tag(t, "shop")
            if (shop.isEmpty()) continue
            val type = e.optString("type", "n").let { if (it.startsWith("w")) "way" else if (it.startsWith("r")) "relation" else "node" }
            val id = e.optLong("id")
            var name = first(t, "name", "name:ro", "brand", "operator")
            val all = name + " " + tag(t, "description") + " " + tag(t, "books") + " " + tag(t, "second_hand") + " " + tag(t, "old_name")
            var antiq = shop == "second_hand" || shop == "antiques" || antiqRx.containsMatchIn(TextMatch.fold(all))
            var unnamed = false
            if (name.isEmpty()) { name = if (antiq) "Anticariat" else "Librărie"; unnamed = true }
            var street = tag(t, "addr:street").ifEmpty { tag(t, "addr:place") }
            val nr = tag(t, "addr:housenumber")
            street = (street + if (nr.isNotEmpty()) " $nr" else "").trim()
            var web = normUrl(first(t, "website", "contact:website", "url"))
            if (!Regex("^https?://[^/\\s]+\\.[a-z]{2,}", RegexOption.IGNORE_CASE).containsMatchIn(web)) web = ""
            val city = tag(t, "addr:city")
            val p = JSONObject().put("id", "o" + type[0] + id).put("n", name).put("lat", lat).put("lon", lon)
                .put("st", street).put("city", city).put("pc", tag(t, "addr:postcode"))
                .put("ph", first(t, "phone", "contact:phone", "contact:mobile")).put("web", web)
                .put("fb", facebook(tag(t, "contact:facebook"))).put("em", first(t, "email", "contact:email"))
                .put("h", tag(t, "opening_hours")).put("note", tag(t, "description")).put("src", "osm")
                .put("osm", "$type/$id").put("store", "").put("srcUrl", "").put("approx", false).put("unnamed", unnamed)
            p.put("k", if (antiq) "a" else "l")
            pending.add(p)
        }
        for (p in pending) {
            if (p.optString("city").isEmpty()) {
                var best: JSONObject? = null
                var bd = 15.0
                for (t in towns) { val d = km(p.optDouble("lat"), p.optDouble("lon"), t.optDouble("lat"), t.optDouble("lon")); if (d < bd) { bd = d; best = t } }
                if (best != null) p.put("city", best.optString("n"))
            }
            val n = TextMatch.fold(p.optString("n")).replace("-", " ")
            val c = TextMatch.fold(p.optString("city"))
            for (k in knownSites) {
                if (c != k[1] || !wordIn(n, k[0])) continue
                if (p.optString("web").isEmpty() && k[2].isNotEmpty()) p.put("web", k[2])
                if (k[3].isNotEmpty()) p.put("k", "a")
                break
            }
            places.put(p)
        }
        // lanțurile de librării din lista de la Disponibilitate (Cărturești, Humanitas…): magazinul (pentru „cartea e aici”) și site-ul
        for (s in StoreCatalog.all) {
            if (s.kind == "browser" || (s.category != StoreCatalog.ANT_RO && s.category != StoreCatalog.LIB_RO)) continue
            val key = storeKey(s)
            if (key.isEmpty()) continue
            val cities = s.cities.map { TextMatch.fold(it) }
            for (i in 0 until places.length()) {
                val p = places.getJSONObject(i)
                if (p.optString("store").isNotEmpty() || !wordIn(TextMatch.fold(p.optString("n")), key)) continue
                if (cities.isNotEmpty() && TextMatch.fold(p.optString("city")) !in cities) continue
                p.put("store", s.name)
                if (p.optString("web").isEmpty()) p.put("web", siteOf(s))
                if (s.category == StoreCatalog.ANT_RO) p.put("k", "a")
            }
        }
        val ts = JSONArray().apply { towns.forEach { put(it) } }
        var date = ""
        root.optString("timestamp").takeIf { it.isNotEmpty() }?.let { s ->
            runCatching {
                val inF = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }
                date = SimpleDateFormat("d MMMM yyyy", Locale.forLanguageTag("ro-RO")).format(inF.parse(s)!!)
            }
        }
        return JSONObject().put("type", "data").put("places", places).put("towns", ts).put("osmDate", date).toString()
    }
}
