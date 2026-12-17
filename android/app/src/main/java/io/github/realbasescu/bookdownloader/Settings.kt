package io.github.realbasescu.bookdownloader

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

/** Setările aplicației (SharedPreferences). Schimbările se văd imediat în interfață prin [version]. */
object Settings {
    private lateinit var p: SharedPreferences
    private val _version = MutableStateFlow(0)
    val version: StateFlow<Int> = _version

    fun init(ctx: Context) { p = ctx.getSharedPreferences("settings", Context.MODE_PRIVATE) }

    private fun changed() { _version.value++ }

    /** Tema: academic, scihub, neon, terminal, dark (Dark mode) sau auto (Dark mode / Sci-Hub după telefon). */
    var theme: String
        get() = p.getString("theme", "academic") ?: "academic"
        set(v) { p.edit().putString("theme", v).apply(); changed() }

    var maxParallel: Int
        get() = p.getInt("maxParallel", 2).coerceIn(1, 5)
        set(v) { p.edit().putInt("maxParallel", v.coerceIn(1, 5)).apply(); changed() }

    var verifyMd5: Boolean
        get() = p.getBoolean("verifyMd5", true)
        set(v) { p.edit().putBoolean("verifyMd5", v).apply(); changed() }

    var switchSlow: Boolean
        get() = p.getBoolean("switchSlow", true)
        set(v) { p.edit().putBoolean("switchSlow", v).apply(); changed() }

    var autoUpdateMirrors: Boolean
        get() = p.getBoolean("autoUpdateMirrors", true)
        set(v) { p.edit().putBoolean("autoUpdateMirrors", v).apply(); changed() }

    var autoCheckUpdates: Boolean
        get() = p.getBoolean("autoCheckUpdates", true)
        set(v) { p.edit().putBoolean("autoCheckUpdates", v).apply(); changed() }

    /** Doar pe Wi-Fi: descărcările mari așteaptă o rețea fără limită de date. */
    var wifiOnly: Boolean
        get() = p.getBoolean("wifiOnly", false)
        set(v) { p.edit().putBoolean("wifiOnly", v).apply(); changed() }

    /** Sursele bifate în pagina Cărți. */
    var bookSources: Set<String>
        get() = p.getStringSet("bookSources", null)?.takeIf { it != BookSearch.OLD_DEFAULT_SOURCES } ?: BookSearch.DEFAULT_SOURCES
        set(v) { p.edit().putStringSet("bookSources", v).apply(); changed() }

    var articleSources: Set<String>
        get() = p.getStringSet("articleSources", null) ?: ArticleSearch.DEFAULT_SOURCES
        set(v) { p.edit().putStringSet("articleSources", v).apply(); changed() }

    /** Limbile articolelor (gol = orice limbă, fără traducere). */
    var articleLangs: Set<String>
        get() = p.getStringSet("articleLangs", null) ?: emptySet()
        set(v) { p.edit().putStringSet("articleLangs", v).apply(); changed() }

    var openAlexKey: String
        get() = p.getString("openAlexKey", "") ?: ""
        set(v) { p.edit().putString("openAlexKey", v.trim()).apply(); changed() }

    var mapView: String
        get() = p.getString("mapView", "") ?: ""
        set(v) { p.edit().putString("mapView", v).apply() }

    var mapFilters: String
        get() = p.getString("mapFilters", "a,l") ?: "a,l"
        set(v) { p.edit().putString("mapFilters", v).apply() }

    /** Versiunea pentru care utilizatorul a ales „Mai târziu” (nu mai insistăm pentru ea). */
    var skippedUpdate: String
        get() = p.getString("skippedUpdate", "") ?: ""
        set(v) { p.edit().putString("skippedUpdate", v).apply(); changed() }

    var lastUpdateCheck: Long
        get() = p.getLong("lastUpdateCheck", 0)
        set(v) { p.edit().putLong("lastUpdateCheck", v).apply() }

    // ------------------------------------------------------------------ pagina Cărți: filtrele și modurile (ca în versiunea Windows)
    private fun strSet(key: String, def: Set<String>) = p.getStringSet(key, null) ?: def
    private fun putSet(key: String, v: Set<String>) { p.edit().putStringSet(key, v).apply(); changed() }

    /** Câte rezultate cere de la fiecare sursă (25, 50, 100). */
    var bookCount: Int
        get() = p.getInt("bookCount", 50)
        set(v) { p.edit().putInt("bookCount", v).apply(); changed() }

    /** Filtrul de limbă al rezultatelor (cod ISO 639-1; gol = orice limbă). */
    var bookLang: String
        get() = p.getString("bookLang", "") ?: ""
        set(v) { p.edit().putString("bookLang", v).apply(); changed() }

    /** Filtrul de format (pdf, epub…; gol = orice format). */
    var bookFormat: String
        get() = p.getString("bookFormat", "") ?: ""
        set(v) { p.edit().putString("bookFormat", v).apply(); changed() }

    var topicLangs: Set<String>
        get() = strSet("topicLangs", setOf("ro", "en"))
        set(v) = putSet("topicLangs", v)

    var topicSources: Set<String>
        get() = strSet("topicSources", Discovery.DEFAULT_TOPIC_SOURCES)
        set(v) = putSet("topicSources", v)

    var deepLangs: Set<String>
        get() = strSet("deepLangs", setOf("ro", "en"))
        set(v) = putSet("deepLangs", v)

    var deepThorough: Boolean
        get() = p.getBoolean("deepThorough", false)
        set(v) { p.edit().putBoolean("deepThorough", v).apply(); changed() }

    // ------------------------------------------------------------------ Disponibilitate (magazinele)
    var storeCategories: Set<String>
        get() = strSet("storeCategories", StoreCatalog.LOCAL)
        set(v) = putSet("storeCategories", v)

    /** Orașele alese (gol = toată țara). */
    var storeCities: Set<String>
        get() = strSet("storeCities", emptySet())
        set(v) = putSet("storeCities", v)

    var storeOnline: Boolean
        get() = p.getBoolean("storeOnline", true)
        set(v) { p.edit().putBoolean("storeOnline", v).apply(); changed() }

    var storeMode: Int
        get() = p.getInt("storeMode", StoreQuery.TITLE_AND_AUTHOR)
        set(v) { p.edit().putInt("storeMode", v).apply(); changed() }

    /** Ediția: 0 tipărită și electronică, 1 doar tipărită, 2 doar electronică. */
    var storeKind: Int
        get() = p.getInt("storeKind", 0)
        set(v) { p.edit().putInt("storeKind", v).apply(); changed() }

    var askedBattery: Boolean
        get() = p.getBoolean("askedBattery", false)
        set(v) { p.edit().putBoolean("askedBattery", v).apply() }

    /** Mod de organizare bibliotecă personală: "none" (implicit), presets, sau "custom". */
    var libraryOrganization: String
        get() = p.getString("libraryOrganization", "none") ?: "none"
        set(v) { p.edit().putString("libraryOrganization", v.ifBlank { "none" }).apply(); changed() }

    /** Configurație personalizată (JSON) pentru modul „custom”. */
    var libraryCustomSpec: String
        get() = p.getString("libraryCustomSpec", "") ?: ""
        set(v) { p.edit().putString("libraryCustomSpec", v).apply(); changed() }

    /** Detectează descărcările pornite din aplicație și salvate prin browser (folder Download). */
    var watchBrowserDownloads: Boolean
        get() = p.getBoolean("watchBrowserDownloads", true)
        set(v) { p.edit().putBoolean("watchBrowserDownloads", v).apply(); changed() }

    /** Mută fișierul din Download-ul browserului în biblioteca aplicației în loc să îl copieze. */
    var moveBrowserDownloads: Boolean
        get() = p.getBoolean("moveBrowserDownloads", false)
        set(v) { p.edit().putBoolean("moveBrowserDownloads", v).apply(); changed() }

    /** URI persistent SAF pentru folderul Download extern (pentru detecția descărcărilor din browser pe Android 10+). */
    var browserTreeUri: String
        get() = p.getString("browserTreeUri", "") ?: ""
        set(v) { p.edit().putString("browserTreeUri", v).apply(); changed() }

    var lastBrowserScanMs: Long
        get() = p.getLong("lastBrowserScanMs", 0L)
        set(v) { p.edit().putLong("lastBrowserScanMs", v).apply() }
}
