package io.github.realbasescu.bookdownloader.ui

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.MutableContextWrapper
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.ViewGroup
import android.webkit.ConsoleMessage
import android.webkit.JavascriptInterface
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.viewinterop.AndroidView
import io.github.realbasescu.bookdownloader.Bookshops
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.StoreCatalog
import io.github.realbasescu.bookdownloader.StoreResult
import io.github.realbasescu.bookdownloader.VectorMap
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayInputStream

/** Datele hărții (anticariate și librării din OpenStreetMap), pregătite o singură dată. */
private object MapData {
    @Volatile private var json: String? = null
    fun get(ctx: Context): String = json ?: synchronized(this) { json ?: Bookshops.mapJson(ctx).also { json = it } }
}

private const val ORIGIN = "https://appassets.androidplatform.net/"

/**
 * Harta de fundal: doar harta detaliată descărcată la cerere (VectorMap), servită din arhivă la ORIGIN/map/harta/….
 * Plăcile de pe tile.openstreetmap.org nu se mai cer: serverele OpenStreetMap au blocat aplicația (și nu încercăm să ocolim blocarea).
 */
private const val HARTA = "map/harta/"

/** Cartea căutată la Disponibilitate, pentru hartă (magazinele în care e, cu verde). Se trimite paginii când e gata. */
object MapAvail {
    @Volatile var message: JSONObject? = null
    @Volatile var version: Int = 0
        private set

    /** Mesajul „avail”: magazinele cu cartea; focus = magazinul ales, priceStores = cele selectate pentru hartă (nume + preț + listă). */
    fun set(results: List<StoreResult>, title: String, focus: String?, priceStores: Set<String> = emptySet()) {
        val stores = JSONObject()
        val pArr = JSONArray()
        for (r in results) {
            if (!(r.available || r.stockUnknown)) continue
            val b = r.best
            stores.put(
                r.store.name,
                JSONObject()
                    .put("title", b?.title ?: "")
                    .put("author", b?.author ?: "")
                    .put("price", b?.price ?: "")
                    .put("url", b?.url ?: r.searchUrl ?: "")
                    .put("stock", r.available)
                    .put("kind", r.kindText)
                    .put("hits", r.hits.size)
                    .put("cat", r.store.kind)
                    .put("city", r.store.cities.joinToString(", "))
            )
            if (r.store.name in priceStores) pArr.put(r.store.name)
        }
        message = JSONObject()
            .put("type", "avail")
            .put("title", title)
            .put("stores", stores)
            .put("priceStores", pArr)
            .also { if (focus != null) it.put("focus", focus) }
        version++
    }

    /** Șterge selecția/focusul magazinelor păstrând evidențierea cărții. */
    fun clearFocus() {
        val m = message ?: return
        m.remove("focus")
        m.put("priceStores", JSONArray())
        version++
    }

    fun clear() {
        if (message != null) {
            message = null
            version++
        }
    }

    /** Pe hartă pot apărea doar magazinele din România cu locuri fizice (anticariatele și librăriile). */
    fun mappable(r: StoreResult) = (r.available || r.stockUnknown) &&
        (r.store.category == StoreCatalog.ANT_RO || r.store.category == StoreCatalog.LIB_RO)
}

/** Puntea dintre pagina hărții și aplicație („window.AndroidMap.post(json)”). */
private class MapBridge(
    private val ctx: Context,
    private val web: () -> WebView?,
    private val palette: () -> Palette,
    private val onOverlay: (Boolean) -> Unit,
) {
    private val main = Handler(Looper.getMainLooper())
    private val io = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    @Volatile var isReady = false
    private var lastAvailVer = -1
    private var lastPaletteKey = ""
    private var sentVectorTag: String? = null
    private var watchJob: Job? = null

    fun send(json: String) = main.post {
        web()?.evaluateJavascript("window.__onHost && window.__onHost({data: $json});", null)
    }

    private fun pushAvailIfChanged() {
        val ver = MapAvail.version
        if (ver == lastAvailVer) return
        lastAvailVer = ver
        val a = MapAvail.message
        if (a != null) {
            send(a.toString())
            a.remove("focus")
        } else {
            send(JSONObject().put("type", "availOff").toString())
        }
    }

    fun onReattached() {
        if (!isReady) return
        val p = palette()
        if (p.key != lastPaletteKey) {
            lastPaletteKey = p.key
            send(p.mapTheme().toString())
        }
        pushAvailIfChanged()
        io.launch {
            syncVectorState()
        }
    }

    fun onThemeChanged(p: Palette) {
        if (p.key == lastPaletteKey) return
        lastPaletteKey = p.key
        if (isReady) send(p.mapTheme().toString())
    }

    @JavascriptInterface
    fun post(message: String) {
        val m = runCatching { JSONObject(message) }.getOrNull() ?: return
        when (m.optString("type")) {
            "ready" -> {
                isReady = true
                val p = palette()
                lastPaletteKey = p.key
                send(p.mapTheme().toString())
                runCatching { JSONObject(Settings.mapView) }.getOrNull()?.let { v -> send(v.put("type", "view").toString()) }
                val f = Settings.mapFilters.split(',')
                send(JSONObject().put("type", "filters").put("a", "a" in f).put("l", "l" in f).put("site", "site" in f).toString())
                // pornim harta offline imediat în paralel cu încărcarea listei de librării
                if (VectorMap.installed(ctx)) {
                    val tag = VectorMap.installedTag(ctx)
                    sentVectorTag = tag
                    send(vector(tag))
                } else {
                    sentVectorTag = null
                }
                send(JSONObject().put("type", "busy").put("text", "Încarc anticariatele și librăriile…").toString())
                io.launch {
                    val data = runCatching { MapData.get(ctx) }.getOrNull()
                    send(JSONObject().put("type", "busy").put("text", "").toString())
                    if (data != null) send(data)
                    else send(JSONObject().put("type", "toast").put("text", "Nu am putut citi datele hărții.").toString())
                    pushAvailIfChanged()
                    checkVectorReleaseAndOffer()
                }
            }
            "uiState" -> main.post { onOverlay(m.optBoolean("overlay", false)) }
            "mapDownload" -> { VectorMap.later = false; VectorMap.start(ctx) }
            "mapDownloadStop" -> VectorMap.stop()
            "mapLater" -> VectorMap.later = true
            "availOff" -> { MapAvail.clear(); lastAvailVer = MapAvail.version }
            "availClearFocus" -> { MapAvail.clearFocus(); lastAvailVer = MapAvail.version }
            "open" -> main.post { Files.openUrl(ctx, m.optString("url")) }
            "view" -> Settings.mapView = JSONObject().put("lat", m.optDouble("lat")).put("lon", m.optDouble("lon")).put("zoom", m.optInt("zoom")).toString()
            "filters" -> Settings.mapFilters = buildList {
                if (m.optBoolean("a", true)) add("a"); if (m.optBoolean("l", true)) add("l"); if (m.optBoolean("site", false)) add("site")
            }.joinToString(",")
            "copy" -> main.post {
                (ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("Coordonate", m.optString("text")))
            }
        }
    }

    private fun mb(b: Long) = String.format(java.util.Locale.forLanguageTag("ro-RO"), if (b < 10L * 1048576) "%.1f MB" else "%.0f MB", b / 1048576.0)

    private fun dateOf(tag: String): String {
        val t = tag.removePrefix(VectorMap.TAG_PREFIX)
        return runCatching {
            java.text.SimpleDateFormat("d MMMM yyyy", java.util.Locale.forLanguageTag("ro-RO")).format(java.text.SimpleDateFormat("yyyy-MM-dd", java.util.Locale.US).parse(t)!!)
        }.getOrDefault(t)
    }

    private fun vector(tag: String) = JSONObject().put("type", "vector").put("base", ORIGIN + HARTA.trimEnd('/')).put("ver", tag).toString()
    private fun mapdl(state: String) = JSONObject().put("type", "mapdl").put("state", state)

    private fun syncVectorState() {
        val installed = VectorMap.installed(ctx)
        if (installed) {
            val tag = VectorMap.installedTag(ctx)
            if (tag != sentVectorTag) {
                sentVectorTag = tag
                send(vector(tag))
            }
        } else if (sentVectorTag != null) {
            sentVectorTag = null
            send(JSONObject().put("type", "vectorOff").toString())
        }
        offer()
    }

    private suspend fun checkVectorReleaseAndOffer() {
        if (!VectorMap.releaseChecked) runCatching { VectorMap.find() }
        offer()
    }

    private fun offer() {
        if (VectorMap.download.value.active) return
        val installed = VectorMap.installed(ctx); val newer = VectorMap.updateAvailable(ctx)
        if ((installed && !newer) || VectorMap.later) { send(mapdl("hide").toString()); return }
        val r = VectorMap.release
        val m = mapdl(if (r == null) "error" else "offer")
        if (newer && r != null) {
            m.put("title", "Actualizează harta offline").put("text", "Din " + dateOf(r.tag) + ". Harta de acum rămâne până se termină descărcarea.")
        } else {
            m.put("title", "Descarcă hartă offline").put("text", if (r == null) "Nu o găsesc acum pe pagina GitHub a aplicației (fără internet?)."
                else "Străzile din toate localitățile cu librării și, în jurul fiecărei librării, clădirile, magazinele și numerele de casă. " +
                     "Nu vine inclusă în APK: se descarcă o singură dată și merge fără internet; o poți actualiza sau șterge din Setări.")
        }
        if (r != null && r.size > 0) m.put("size", mb(r.size))
        send(m.toString())
    }

    init {
        watchJob = io.launch {
            var wasActive = false
            VectorMap.download.collect { d ->
                when {
                    d.active -> {
                        wasActive = true
                        val t = if (d.done == 0L) "Caut harta pe GitHub…" else mb(d.done) + if (d.total > 0) " din " + mb(d.total) else ""
                        send(mapdl("progress").put("title", "Descarc harta offline…").put("text", t).put("pct", if (d.total > 0) 100.0 * d.done / d.total else 0.0).toString())
                    }
                    !wasActive -> {}
                    d.finished != null -> {
                        wasActive = false
                        sentVectorTag = d.finished
                        send(mapdl("hide").toString())
                        send(vector(d.finished))
                    }
                    d.error != null -> { wasActive = false; send(mapdl("error").put("title", "Harta offline nu s-a descărcat").put("text", d.error).toString()) }
                    else -> { wasActive = false; offer() }
                }
            }
        }
    }

    fun close() {
        watchJob?.cancel()
        io.coroutineContext[Job]?.cancel()
    }
}

/** Păstrează WebView-ul hărții în viață între comutările de taburi (evită reîncărcarea la fiecare revenire). */
class MapWebHost(appContext: Context) {
    private val appCtx = appContext.applicationContext
    private val contextWrapper = MutableContextWrapper(appCtx)
    private val main = Handler(Looper.getMainLooper())
    private var webView: WebView? = null
    private var bridge: MapBridge? = null
    @Volatile private var palette: Palette = Palettes.all.first()
    private val _overlayOpen = mutableStateOf(false)
    val overlayOpen: State<Boolean> get() = _overlayOpen

    @SuppressLint("SetJavaScriptEnabled", "JavascriptInterface")
    private fun ensureCreated(): WebView {
        webView?.let { return it }
        val br = MapBridge(appCtx, { webView }, { palette }, { open -> _overlayOpen.value = open })
        bridge = br
        return WebView(contextWrapper).apply {
            layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
            setBackgroundColor(Color.TRANSPARENT)
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.allowFileAccess = false
            settings.allowContentAccess = false
            settings.setSupportZoom(false)
            settings.builtInZoomControls = false
            addJavascriptInterface(br, "AndroidMap")
            webChromeClient = object : WebChromeClient() {
                override fun onConsoleMessage(m: ConsoleMessage): Boolean {
                    if (m.messageLevel() == ConsoleMessage.MessageLevel.ERROR || m.messageLevel() == ConsoleMessage.MessageLevel.WARNING)
                        Log.w("MapPage", "${m.message()} (${m.sourceId()}:${m.lineNumber()})")
                    return true
                }
            }
            webViewClient = object : WebViewClient() {
                override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
                    val url = request.url.toString()
                    // plăcile OpenStreetMap nu se mai cer (vezi HARTA): răspuns gol, fără nicio cerere în rețea
                    if (url.startsWith("https://tile.openstreetmap.org/")) return WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null)
                    if (!url.startsWith(ORIGIN)) return null
                    val path = url.removePrefix(ORIGIN).substringBefore('?').substringBefore('#')
                    if (path.startsWith(HARTA)) {
                        val sub = path.removePrefix(HARTA).let { runCatching { java.net.URLDecoder.decode(it.replace("+", "%2B"), "UTF-8") }.getOrDefault(it) }
                        val bytes = VectorMap.read(appCtx, sub)
                        val type = if (sub.endsWith(".json")) "application/json" else "application/x-protobuf"
                        val headers = mapOf("Access-Control-Allow-Origin" to "*", "Cache-Control" to "public, max-age=86400")
                        return when {
                            bytes != null -> WebResourceResponse(type, null, 200, "OK", headers, ByteArrayInputStream(bytes))
                            // placă lipsă (în afara zonelor detaliate): goală, ca să se vadă harta mai puțin detaliată de dedesubt
                            sub.startsWith("tiles/") -> WebResourceResponse(type, null, 200, "OK", headers, ByteArrayInputStream(ByteArray(0)))
                            else -> WebResourceResponse("text/plain", "utf-8", 404, "Not Found", headers, null)
                        }
                    }
                    if (!path.startsWith("map/") || path.contains("..")) return WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null)
                    val mime = when (path.substringAfterLast('.').lowercase()) {
                        "html" -> "text/html"; "js" -> "application/javascript"; "css" -> "text/css"; "json" -> "application/json"
                        "png" -> "image/png"; "svg" -> "image/svg+xml"; else -> "application/octet-stream"
                    }
                    return runCatching { WebResourceResponse(mime, "utf-8", appCtx.assets.open(path)) }
                        .getOrElse { WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null) }
                }

                override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                    val url = request.url.toString()
                    if (url.startsWith(ORIGIN)) return false
                    Files.openUrl(view.context, url)
                    return true
                }
            }
            webView = this
            loadUrl(ORIGIN + "map/map.html")
        }
    }

    fun attach(activityCtx: Context, p: Palette): WebView {
        palette = p
        contextWrapper.baseContext = activityCtx
        val w = ensureCreated()
        (w.parent as? ViewGroup)?.removeView(w)
        w.onResume()
        bridge?.onReattached()
        return w
    }

    fun detach(w: WebView) {
        w.onPause()
        (w.parent as? ViewGroup)?.removeView(w)
        contextWrapper.baseContext = appCtx
    }

    fun setPalette(p: Palette) {
        palette = p
        bridge?.onThemeChanged(p)
    }

    fun pause() { webView?.onPause() }
    fun resume() { webView?.onResume() }

    fun handleBack() {
        main.post {
            webView?.evaluateJavascript("window.__handleBack && window.__handleBack();", null)
        }
    }

    fun destroy() {
        bridge?.close()
        bridge = null
        val w = webView
        webView = null
        if (w != null) {
            (w.parent as? ViewGroup)?.removeView(w)
            w.removeJavascriptInterface("AndroidMap")
            w.stopLoading()
            w.destroy()
        }
        contextWrapper.baseContext = appCtx
    }
}

@Composable
fun MapScreen(vm: AppViewModel) {
    val palette = LocalExtra.current.palette
    val host = vm.mapHost
    val overlayOpen = host.overlayOpen.value

    BackHandler(enabled = overlayOpen) {
        host.handleBack()
    }

    LaunchedEffect(palette.key) { host.setPalette(palette) }

    // în fundal WebView-ul nu mai desenează; la revenire își reia desenarea (altfel harta putea rămâne înghețată)
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, host) {
        val obs = androidx.lifecycle.LifecycleEventObserver { _, e ->
            when (e) {
                androidx.lifecycle.Lifecycle.Event.ON_PAUSE -> host.pause()
                androidx.lifecycle.Lifecycle.Event.ON_RESUME -> host.resume()
                else -> {}
            }
        }
        lifecycle.addObserver(obs)
        onDispose { lifecycle.removeObserver(obs) }
    }

    AndroidView(
        modifier = Modifier.fillMaxSize(),
        factory = { c -> host.attach(c, palette) },
        onRelease = { w -> host.detach(w) },
    )
}
