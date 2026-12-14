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
        get() = p.getStringSet("bookSources", null) ?: BookSearch.DEFAULT_SOURCES
        set(v) { p.edit().putStringSet("bookSources", v).apply(); changed() }

    var articleSources: Set<String>
        get() = p.getStringSet("articleSources", null) ?: ArticleSearch.DEFAULT_SOURCES
        set(v) { p.edit().putStringSet("articleSources", v).apply(); changed() }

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

    var askedBattery: Boolean
        get() = p.getBoolean("askedBattery", false)
        set(v) { p.edit().putBoolean("askedBattery", v).apply() }
}
