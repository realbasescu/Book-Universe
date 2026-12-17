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
 * Librăriile și anticariatele de pe hartă, din instantaneul OpenStreetMap inclus în aplicație,
 * magazinele verificate pe site-urile lor și adresele din catalog (port al Bookshops.cs din Windows).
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

    private val geoSeed: Map<String, DoubleArray> = listOf(
        "str. mașina de pâine 49-51, bucurești|44.4551108|26.1262425",
        "str. doamnei 27-29, bucurești|44.4337613|26.1025694",
        "bd. gheorghe magheru 18, bucurești|44.4430943|26.0988338",
        "bd. gheorghe șincai 1-1a, bucurești|44.4147582|26.1048496",
        "piața unirii 25, cluj-napoca|46.7708290|23.5893808",
        "str. academiei 4-6, bucurești|44.4343204|26.0997418",
        "str. zborului 5, iași|47.1599790|27.6290870",
        "str. bariera vâlcii 259, craiova|44.3506294|23.8169478",
        "mogoșești, jud. iași|47.0252514|27.5079336",
        "str. andrei șaguna, sibiu|45.7934452|24.1447113",
        "str. alexandru lăpușneanu 11, iași|47.1676394|27.5785076",
        "str. iacob negruzzi 37, bucurești|44.4504995|26.0751685",
        "șos. mihai bravu 2, bucurești|44.4483678|26.1245842",
        "bd. iancu de hunedoara 64, bucurești|44.4527515|26.0983538",
        "piața victoriei 8, timișoara|45.7517793|21.2242825",
        "piața unirii 2, iași|47.1665950|27.5796242",
        "str. râpei 21, mogoșești, jud. iași|47.0252514|27.5079336",
        "bd. timișoara 101, bucurești|44.423326|25.998853",
        "str. bibescu vodă 19, bucurești|44.4253212|26.1025319",
        "str. mureșenilor 14, brașov|45.6438332|25.5893664",
        "bd. regina elisabeta 16, bucurești|44.4352632|26.0993710",
        "str. doamnei 23, bucurești|44.4335046|26.1021653",
        "bd. nicolae bălcescu 18, bucurești|44.4381363|26.1013558",
        "bd. carol i 40-42, bucurești|44.4368545|26.1106120",
        "str. luigi cazzavillan 12, bucurești|44.4412131|26.0878090",
        "str. alexandru lăpușneanu, iași|47.1677500|27.5783800|~",
        "pietonalul lăpușneanu, iași|47.1674800|27.5786800|~",
        "bd. eroilor 18, cluj-napoca|46.7695785|23.5938946",
        "iulius mall, cluj-napoca|46.7717863|23.6261591",
        "vivo, str. avram iancu 492-500, florești|46.7500111|23.5339756",
        "shopping city, timișoara|45.7257920|21.1986526",
        "str. nicolae bălcescu 10, galați|45.4353556|28.0535982",
    ).associate { line ->
        val p = line.split('|')
        geoKey(p[0]) to doubleArrayOf(p[1].toDouble(), p[2].toDouble(), if (p.size > 3 && p[3] == "~") 1.0 else 0.0)
    }

    private class ShopFact(
        val store: String = "",
        val name: String,
        val kind: String = "a",
        val address: String,
        val hours: String = "",
        val phone: String = "",
        val website: String = "",
        val note: String = "",
        val source: String,
    )

    private fun tc(name: String, address: String) = ShopFact(
        store = "Târgul Cărții", name = name, address = address,
        hours = "Mo-Fr 09:00-21:00; Sa 10:00-21:00; Su 10:00-20:00",
        website = "https://www.targulcartii.ro/", source = "https://www.targulcartii.ro/magazine-anticariat",
    )

    private val facts = listOf(
        tc("Târgul Cărții Doamnei", "Str. Doamnei 27-29, București"),
        tc("Târgul Cărții Magheru", "Bd. Gheorghe Magheru 18, București"),
        tc("Târgul Cărții Tineretului", "Bd. Gheorghe Șincai 1-1A, București"),
        tc("Târgul Cărții Obor", "Șos. Mihai Bravu 2, București"),
        tc("Târgul Cărții Perla", "Bd. Iancu de Hunedoara 64, București"),
        tc("Târgul Cărții Timișoara", "Piața Victoriei 8, Timișoara"),
        tc("Târgul Cărții Cluj-Napoca", "Piața Unirii 25, Cluj-Napoca"),
        tc("Târgul Cărții Iași", "Piața Unirii 2, Iași"),
        ShopFact("Anticariat Unu", "Anticariat Unu", "a", "Str. Academiei 4-6, București", "Mo-Fr 09:00-20:00; Sa 10:00-16:00; Su off", "0765 217 487", "https://www.anticariat-unu.ro/", source = "https://cumparvandcarti.ro/contacteaza-ne/"),
        ShopFact("PrintreCarti", "PrintreCarti", "a", "Str. Mașina de Pâine 49-51, București", "Mo-Fr 10:00-18:00", "021 555 2102", "https://www.printrecarti.ro/", "Etajul 1; aici se ridică și comenzile online.", "https://www.printrecarti.ro/contact.html"),
        ShopFact("Anticariat Doamnei", "Anticariat Doamnei", "a", "Bd. Timișoara 101, București (Târgul Valea Cascadelor)", "Mo-Su 11:00-22:00", "0744 504 276", "https://www.anticariat-doamnei.com/", "În Târgul Valea Cascadelor – Bazarul cu Amintiri. Pe site, firma are adresa Str. Ion Manolescu 3-5.", "https://www.anticariat-doamnei.com/despre-noi"),
        ShopFact(name = "Antic Exlibris", address = "Str. Doamnei 23, București", hours = "Mo-Su 10:00-20:00", phone = "031 805 21 66", website = "https://www.anticexlibris.ro/", note = "Mai ales cărți în limba engleză.", source = "https://www.anticexlibris.ro/contact"),
        ShopFact("Anticariat Logos (Iași)", "Anticariat Logos", "a", "Str. Zborului 5, Iași", website = "https://anticariatlogos.ro/", source = "https://anticariatlogos.ro/"),
        ShopFact("Anticariat Albert", "Anticariat Albert", "a", "Str. Alexandru Lăpușneanu 11, Iași", website = "https://anticariatalbert.com/", note = "Vizite după programare telefonică.", source = "https://anticariatalbert.com/pages/contact"),
        ShopFact("Anticariat Ursu (Iași)", "Anticariat Ursu", "a", "Str. Râpei 21, Mogoșești, jud. Iași", website = "https://anticariat-ursu.ro/", source = "https://anticariat-ursu.ro/contacteaza-ne"),
        ShopFact("Anticariatonline.ro", "Anticariatonline.ro", "a", "Str. Bariera Vâlcii 259, Craiova", "Mo-Fr 09:00-17:00", "0351 405 223", "https://www.anticariatonline.ro/", "Pe site e adresa poștală; programul e al telefonului de comenzi.", "https://www.anticariatonline.ro/contact"),
        ShopFact(name = "Anticariat Sala Dalles", address = "Bd. Nicolae Bălcescu 18, București", phone = "0792 529 355; 0762 283 969", website = "https://www.anticariatdalles.ro/", note = "La intrarea în Sala Dalles.", source = "https://www.anticariatdalles.ro/cumparam-carti"),
        ShopFact(name = "Anticariat Prăvălia nr. 2", address = "Bd. Carol I 40-42, București", phone = "0786 300 000", note = "Magazin de vechituri, cu cărți.", source = "https://www.facebook.com/people/Magazin-de-Vechituri-Pravalia-Doi/61556014294871/"),
        ShopFact(name = "Anticariat Sigma", address = "Str. Luigi Cazzavillan 12, București", note = "Adresa e din fișa firmei pe ghidul.ro; verifică înainte să mergi.", source = "https://www.ghidul.ro/anticariatsigma/"),
        ShopFact(name = "Anticariat Odin", address = "Str. Alexandru Lăpușneanu, Iași", hours = "Mo-Fr 10:00-18:00", phone = "0764 053 433", website = "https://anticariat-odin.ro/", source = "https://anticariat-odin.ro/contact"),
        ShopFact(name = "Anticariat ABC", address = "Pietonalul Lăpușneanu, Iași", phone = "0752 004 929", website = "https://anticariat.weebly.com/", note = "Are același telefon ca Anticariat Agora (anticariatagora.ro).", source = "https://anticariat.weebly.com/contact.html"),
        ShopFact(name = "Anticariat Hašek", address = "Bd. Eroilor 18, Cluj-Napoca", phone = "0729 926 543", website = "https://anticariathasek.com/", source = "https://anticariathasek.com/contact/"),
        ShopFact(name = "Anticariat Socrate (Iulius Mall)", address = "Iulius Mall, Cluj-Napoca", phone = "0742 361 205; 0757 045 041", source = "https://www.facebook.com/AnticariatSocrate/"),
        ShopFact(name = "Anticariat Socrate (VIVO)", address = "VIVO, Str. Avram Iancu 492-500, Florești", phone = "0757 045 041", source = "https://www.facebook.com/AnticariatSocrate/"),
        ShopFact(name = "Anticariatul Queen", address = "Shopping City, Timișoara", source = "https://www.facebook.com/anticariatqueentimisoara/"),
        ShopFact(name = "Anticariat Cronos", address = "Str. Nicolae Bălcescu 10, Galați", hours = "Mo-Fr 09:00-17:00", phone = "0751 167 540", website = "https://anticariat-cronos.ro/", note = "Și antichități, tablouri.", source = "https://anticariat-cronos.ro/"),
        ShopFact("Librăria Sophia", "Librăria Sophia", "l", "Str. Bibescu Vodă 19, București", website = "https://www.librariasophia.ro/", note = "Carte ortodoxă.", source = "https://www.librariasophia.ro/"),
        ShopFact("Libris", "Librăria Ștefan Octavian Iosif", "l", "Str. Mureșenilor 14, Brașov", website = "https://www.libris.ro/", note = "Librăria Libris din Brașov; la aceeași adresă e și sediul libris.ro.", source = "https://www.libris.ro/"),
        ShopFact("Librăria Eminescu", "Librăria Mihai Eminescu", "l", "Bd. Regina Elisabeta 16, București", hours = "Mo-Fr 10:30-18:00", website = "https://www.librariaeminescu.ro/", source = "https://librariaeminescu.ro/contact/"),
    )

    private val osmDuplicates = setOf("node/1814904281")

    private fun geoKey(address: String): String =
        address.replace(Regex("\\([^)]*\\)"), " ").replace(Regex("\\s+"), " ").trim().trimEnd(',', ';').trim().lowercase()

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

    private fun storeKey(s: Store): String {
        val n = generic.replace(TextMatch.fold(s.name), " ").replace(Regex("\\s+"), " ").trim()
        return if (n.length >= 3 && n !in setOf("all", "rao", "art", "trei")) n else ""
    }

    private fun nameKey(name: String): String {
        val n = generic.replace(TextMatch.fold(name), " ")
        return n.split(' ').filter { it.isNotEmpty() && it != "nr" && !it.all(Char::isDigit) }.joinToString(" ")
    }

    private fun sameName(placeName: String, key: String): Boolean {
        val ck = key.replace(" ", "")
        if (ck.length < 3) return false
        val lists = listOf(
            nameKey(placeName).split(' '),
            TextMatch.fold(placeName).replace(Regex("[^\\p{L}\\p{N}]+"), " ").trim().split(' '),
        )
        for (words in lists) {
            var acc = ""
            for (w in words) { acc += w; if (acc == ck) return true; if (acc.length >= ck.length) break }
            if (ck.length >= 8) {
                acc = ""
                for (i in words.indices.reversed()) { acc = words[i] + acc; if (acc == ck) return true; if (acc.length >= ck.length) break }
            }
        }
        return false
    }

    private fun sharesDistinctiveWord(a: String, b: String): Boolean {
        val wa = nameKey(a).split(' ').filter { it.length >= 4 }
        val wb = nameKey(b).split(' ').filter { it.length >= 4 }.toSet()
        return wa.any { it in wb }
    }

    private fun richness(p: JSONObject): Int =
        listOf("st", "web", "ph", "h", "em", "fb").count { p.optString(it).isNotEmpty() }

    private fun siteOf(s: Store): String = runCatching {
        val u = java.net.URI(s.build("x")); u.scheme + "://" + u.host + "/"
    }.getOrDefault("")

    private fun wordIn(text: String, w: String) = Regex("(^|[^a-z0-9])" + Regex.escape(w) + "($|[^a-z0-9])").containsMatchIn(text)

    private fun streetOf(addr: String): String {
        val a = addr.replace(Regex("\\([^)]*\\)"), " ").trim()
        val i = a.lastIndexOf(',')
        return (if (i > 0) a.substring(0, i) else a).trim()
    }

    private fun cityOf(addr: String, s: Store?): String {
        val a = addr.replace(Regex("\\([^)]*\\)"), " ").trim()
        val i = a.lastIndexOf(',')
        var c = if (i > 0) a.substring(i + 1).trim() else ""
        if (c.isEmpty() && s != null && s.cities.isNotEmpty()) c = s.cities[0]
        return c.replace(Regex("^jud\\.\\s*", RegexOption.IGNORE_CASE), "")
    }

    /** Mesajul „data” pentru pagina hărții (locuri + orașe), construit din instantaneul OpenStreetMap + date verificate. */
    fun mapJson(ctx: Context): String {
        val text = ctx.assets.open("map/bookshops-osm.json").use { it.readBytes().toString(Charsets.UTF_8) }
        val root = JSONObject(text)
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
            val osmRef = "$type/$id"
            if (osmRef in osmDuplicates) continue
            var name = first(t, "name", "name:ro", "brand", "operator")
            val all = name + " " + tag(t, "description") + " " + tag(t, "books") + " " + tag(t, "second_hand") + " " + tag(t, "old_name")
            val antiq = shop == "second_hand" || shop == "antiques" || antiqRx.containsMatchIn(TextMatch.fold(all))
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
                .put("osm", osmRef).put("store", "").put("srcUrl", "").put("approx", false).put("unnamed", unnamed)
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
        }
        // dublurile din OpenStreetMap (același nume, la mai puțin de 60 m): rămâne cel cu mai multe date
        val drop = HashSet<Int>()
        for (i in pending.indices) {
            for (j in i + 1 until pending.size) {
                if (i in drop || j in drop) continue
                val a = pending[i]; val b = pending[j]
                if (a.optBoolean("unnamed") || b.optBoolean("unnamed")) continue
                val ka = nameKey(a.optString("n"))
                if (ka.length < 3 || ka.replace(" ", "") != nameKey(b.optString("n")).replace(" ", "")) continue
                if (km(a.optDouble("lat"), a.optDouble("lon"), b.optDouble("lat"), b.optDouble("lon")) > 0.15) continue
                drop.add(if (richness(a) >= richness(b)) j else i)
            }
        }
        val list = pending.filterIndexed { idx, _ -> idx !in drop }.toMutableList()
        val local = StoreCatalog.all.filter { it.kind != "browser" && (it.category == StoreCatalog.ANT_RO || it.category == StoreCatalog.LIB_RO) }

        // 1. lanțurile de librării
        for (s in local) {
            val key = storeKey(s)
            if (key.isEmpty()) continue
            val cities = s.cities.map { TextMatch.fold(it) }
            for (p in list) {
                if (p.optString("store").isNotEmpty() || !sameName(p.optString("n"), key)) continue
                if (cities.isNotEmpty() && TextMatch.fold(p.optString("city")) !in cities) continue
                p.put("store", s.name)
                if (p.optString("web").isEmpty()) p.put("web", siteOf(s))
                if (s.category == StoreCatalog.ANT_RO) p.put("k", "a")
            }
        }

        // 2. magazinele verificate pe site-urile lor
        var n = 0
        for (f in facts) {
            val c = geoSeed[geoKey(f.address)] ?: continue
            val fkey = generic.replace(TextMatch.fold(f.store.ifEmpty { f.name }), " ").replace(Regex("\\s+"), " ").trim()
            var same = list.filter { it.optString("src") == "osm" && km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) < 0.2 }
                .sortedBy { km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) }
                .firstOrNull { sameName(it.optString("n"), fkey) || sameName(it.optString("n"), nameKey(f.name)) }
            if (same == null) {
                same = list.filter { it.optString("src") == "osm" && km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) < 0.03 }
                    .sortedBy { km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) }
                    .firstOrNull { it.optBoolean("unnamed") || sharesDistinctiveWord(it.optString("n"), f.name) }
            }
            if (same == null) {
                same = JSONObject().put("id", "s" + (++n)).put("n", f.name).put("lat", c[0]).put("lon", c[1])
                    .put("st", "").put("city", "").put("pc", "").put("ph", "").put("web", "").put("fb", "")
                    .put("em", "").put("h", "").put("note", "").put("src", "site").put("osm", "").put("store", "")
                    .put("srcUrl", "").put("approx", c[2] > 0).put("unnamed", false)
                list.add(same)
            }
            same.put("k", f.kind)
            if (same.optBoolean("unnamed") || same.optString("src") == "site" ||
                TextMatch.fold(f.name).startsWith(TextMatch.fold(same.optString("n")) + " ")) {
                same.put("n", f.name); same.put("unnamed", false)
            }
            if (same.optString("st").isEmpty() || same.optString("src") == "site") {
                same.put("st", streetOf(f.address)); same.put("city", cityOf(f.address, null))
            }
            if (same.optString("web").isEmpty() && f.website.isNotEmpty()) same.put("web", f.website)
            if (f.hours.isNotEmpty()) same.put("h", f.hours)
            if (f.phone.isNotEmpty()) same.put("ph", f.phone)
            if (f.note.isNotEmpty()) same.put("note", f.note)
            same.put("srcUrl", f.source)
            if (same.optString("fb").isEmpty() && f.source.contains("facebook.com", true)) same.put("fb", f.source)
            if (f.store.isNotEmpty()) same.put("store", f.store)
        }

        // 3. magazinele din catalog cu adresă geocodată
        for (s in local) {
            for (addr in s.addresses) {
                val c = geoSeed[geoKey(addr)] ?: continue
                val near = list.filter { km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) < 0.15 }
                    .sortedBy { km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) }
                val key = storeKey(s)
                val same = near.firstOrNull { it.optString("store") == s.name || sameName(it.optString("n"), key) }
                if (same != null) {
                    same.put("store", s.name)
                    if (same.optString("web").isEmpty()) same.put("web", siteOf(s))
                    if (s.category == StoreCatalog.ANT_RO) same.put("k", "a")
                    if (same.optString("st").isEmpty()) same.put("st", streetOf(addr))
                    continue
                }
                if (near.any { it.optString("src") != "osm" && km(it.optDouble("lat"), it.optDouble("lon"), c[0], c[1]) < 0.025 }) continue
                list.add(JSONObject().put("id", "c" + (++n)).put("n", s.name)
                    .put("k", if (s.category == StoreCatalog.ANT_RO) "a" else "l")
                    .put("lat", c[0]).put("lon", c[1]).put("approx", c[2] > 0)
                    .put("st", streetOf(addr)).put("city", cityOf(addr, s)).put("pc", "")
                    .put("ph", "").put("web", siteOf(s)).put("fb", "").put("em", "").put("h", "").put("note", "")
                    .put("src", "catalog").put("osm", "").put("store", s.name).put("srcUrl", "").put("unnamed", false))
            }
        }

        // 4. site-urile verificate pentru locurile din OSM fără website
        for (p in list) {
            val nm = TextMatch.fold(p.optString("n")).replace("-", " ")
            val ct = TextMatch.fold(p.optString("city"))
            for (k in knownSites) {
                if (ct != k[1] || !wordIn(nm, k[0])) continue
                if (p.optString("web").isEmpty() && k[2].isNotEmpty()) p.put("web", k[2])
                if (k[3].isNotEmpty()) p.put("k", "a")
                break
            }
            if (p.optString("n") == "Anthony Frost English Bookshop" && p.optString("fb").isEmpty()) {
                p.put("fb", "https://www.facebook.com/anthonyrfrost")
            }
        }

        val places = JSONArray().apply { list.forEach { put(it) } }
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
