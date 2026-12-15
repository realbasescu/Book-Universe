package io.github.realbasescu.bookdownloader.ui

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.util.LruCache
import android.os.Handler
import android.os.Looper
import android.view.ViewGroup
import android.util.Log
import android.webkit.ConsoleMessage
import android.webkit.JavascriptInterface
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import io.github.realbasescu.bookdownloader.Bookshops
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Settings
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import io.github.realbasescu.bookdownloader.BuildConfig
import okhttp3.Cache
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

/** Datele hărții (anticariate și librării din OpenStreetMap), pregătite o singură dată. */
private object MapData {
    @Volatile private var json: String? = null
    fun get(ctx: Context): String = json ?: synchronized(this) { json ?: Bookshops.mapJson(ctx).also { json = it } }
}

private const val ORIGIN = "https://appassets.androidplatform.net/"

/**
 * Plăcile hărții le cere aplicația, nu WebView-ul (OpenStreetMap cere ca aplicația să se prezinte prin User-Agent
 * și să păstreze plăcile în cache). Dacă serverele OSM nu răspund sau trimit imaginea „Access blocked”, harta
 * merge offline, cu plăcile salvate de aplicația pentru Windows (assets/map/tiles); unde nu există placa exactă,
 * se mărește o porțiune din placa de la un zoom mai mic (mai neclară, dar harta rămâne lizibilă).
 */
private object TileProxy {
    private const val TAG = "MapTiles"
    // imaginile „Access blocked” cunoscute (403 / 418)
    private val blockedMd5 = setOf("8e8d1ff492c2bdae445a83ccdb8e449f", "3639655accb2d683226aef3023f7496f")
    private val tileRx = Regex("^https://tile\\.openstreetmap\\.org/(\\d+)/(\\d+)/(\\d+)\\.png")
    /** Cât timp nu mai întrebăm serverele OSM după un refuz (să nu le încărcăm degeaba). */
    @Volatile private var pauseUntil = 0L
    @Volatile private var client: OkHttpClient? = null
    /** Se apelează o dată pe sesiune, când harta trece pe plăcile salvate. */
    @Volatile var onOffline: (() -> Unit)? = null
    @Volatile private var announced = false
    private val ancestors = object : LruCache<String, Bitmap>(12) {}

    private fun client(ctx: Context): OkHttpClient = client ?: synchronized(this) {
        client ?: OkHttpClient.Builder()
            .cache(Cache(File(ctx.cacheDir, "tiles"), 80L * 1024 * 1024))
            .connectTimeout(10, TimeUnit.SECONDS).readTimeout(15, TimeUnit.SECONDS)
            .build().also { client = it }
    }

    fun isTile(url: String) = url.startsWith("https://tile.openstreetmap.org/")

    fun fetch(ctx: Context, url: String): WebResourceResponse {
        val m = tileRx.find(url) ?: return missing()
        val (z, x, y) = m.destructured.toList().map { it.toInt() }
        if (System.currentTimeMillis() >= pauseUntil) network(ctx, url)?.let { return png(it) }
        // serverul n-a trimis placa: harta merge offline cu plăcile salvate
        offlineUsed()
        offline(ctx, z, x, y)?.let { return png(it) }
        return missing()
    }

    private fun network(ctx: Context, url: String): ByteArray? = try {
        client(ctx).newCall(
            Request.Builder().url(url)
                .header("User-Agent", "BookDownloader-Android/${BuildConfig.VERSION_NAME} (+https://github.com/${io.github.realbasescu.bookdownloader.Updater.REPO})")
                .build()
        ).execute().use { r ->
            val bytes = if (r.isSuccessful) r.body?.bytes() else null
            if (BuildConfig.DEBUG) Log.d(TAG, "${r.code} ${if (r.cacheResponse != null) "cache" else "net"} $url")
            when {
                bytes == null -> { if (r.code == 403 || r.code == 418 || r.code == 429 || r.code >= 500) refused(ctx, url); null }
                isBlockedImage(bytes) -> { refused(ctx, url); null }
                else -> bytes
            }
        }
    } catch (e: Exception) {
        if (BuildConfig.DEBUG) Log.d(TAG, "error $url: $e")
        null
    }

    /** OSM a refuzat: pauză 15 minute și scoatem imaginea de refuz din cache, ca harta să-și revină când revin serverele. */
    private fun refused(ctx: Context, url: String) {
        pauseUntil = System.currentTimeMillis() + 15 * 60_000L
        runCatching { client(ctx).cache?.urls()?.let { it.forEach { u -> if (u == url) it.remove() } } }
    }

    /** Imaginea „Access blocked”: după hash sau după dunga galben-neagră din stânga (verificat: 0 potriviri false pe 1202 plăci reale). */
    private fun isBlockedImage(b: ByteArray): Boolean {
        val md5 = MessageDigest.getInstance("MD5").digest(b).joinToString("") { "%02x".format(it) }
        if (md5 in blockedMd5) return true
        if (b.size !in 5_000..9_000) return false
        val bmp = BitmapFactory.decodeByteArray(b, 0, b.size) ?: return false
        var yellow = 0; var black = 0
        for (yy in 0 until bmp.height step 2) {
            val c = bmp.getPixel(13, yy)   // dunga galben-neagră e între x = 8 și 19
            val r = (c shr 16) and 0xff; val g = (c shr 8) and 0xff; val bl = c and 0xff
            if (r > 200 && g > 170 && bl < 80) yellow++ else if (r < 50 && g < 50 && bl < 50) black++
        }
        bmp.recycle()
        return yellow > 20 && black > 20
    }

    private fun asset(ctx: Context, z: Int, x: Int, y: Int): ByteArray? =
        runCatching { ctx.assets.open("map/tiles/$z/$x/$y.png").use { it.readBytes() } }.getOrNull()

    private val made = object : LruCache<String, ByteArray>(96) {}

    private fun offline(ctx: Context, z: Int, x: Int, y: Int): ByteArray? {
        asset(ctx, z, x, y)?.let { return it }
        made.get("$z/$x/$y")?.let { return it }
        // zoom mai mic decât plăcile salvate (vederea de ansamblu): placa se compune din cele 4 (16, 64) de dedesubt
        fromChildren(ctx, z, x, y, 1)?.let { bmp ->
            val out = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.PNG, 100, out)
            bmp.recycle()
            return out.toByteArray().also { made.put("$z/$x/$y", it) }
        }
        for (k in 1..6) {
            val az = z - k
            if (az < 0) break
            val ax = x shr k; val ay = y shr k
            val key = "$az/$ax/$ay"
            val src = ancestors.get(key) ?: asset(ctx, az, ax, ay)?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }?.also { ancestors.put(key, it) } ?: continue
            val size = src.width shr k
            if (size < 4) return null
            val part = Bitmap.createBitmap(src, (x - (ax shl k)) * size, (y - (ay shl k)) * size, size, size)
            val big = Bitmap.createScaledBitmap(part, 256, 256, true)
            val out = ByteArrayOutputStream()
            big.compress(Bitmap.CompressFormat.PNG, 100, out)
            if (part !== src) part.recycle()
            big.recycle()
            return out.toByteArray()
        }
        return null
    }

    private fun fromChildren(ctx: Context, z: Int, x: Int, y: Int, depth: Int): Bitmap? {
        if (depth > 3 || z >= 19) return null
        var out: Bitmap? = null
        val paint = Paint(Paint.FILTER_BITMAP_FLAG)
        for (dx in 0..1) for (dy in 0..1) {
            val cx = 2 * x + dx; val cy = 2 * y + dy
            val child = asset(ctx, z + 1, cx, cy)?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }
                ?: fromChildren(ctx, z + 1, cx, cy, depth + 1) ?: continue
            if (out == null) out = Bitmap.createBitmap(256, 256, Bitmap.Config.ARGB_8888)
            Canvas(out).drawBitmap(child, null, Rect(dx * 128, dy * 128, dx * 128 + 128, dy * 128 + 128), paint)
            child.recycle()
        }
        return out
    }

    private fun offlineUsed() {
        if (announced) return
        announced = true
        onOffline?.invoke()
    }

    private fun png(b: ByteArray) = WebResourceResponse("image/png", null, 200, "OK", mapOf("Access-Control-Allow-Origin" to "*"), ByteArrayInputStream(b))
    private fun missing() = WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null)
}

/** Puntea dintre pagina hărții și aplicație („window.AndroidMap.post(json)”). */
private class MapBridge(private val ctx: Context, private val web: () -> WebView?, private val palette: () -> Palette) {
    private val main = Handler(Looper.getMainLooper())
    private val io = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    fun send(json: String) = main.post {
        web()?.evaluateJavascript("window.__onHost && window.__onHost({data: $json});", null)
    }

    @JavascriptInterface
    fun post(message: String) {
        val m = runCatching { JSONObject(message) }.getOrNull() ?: return
        when (m.optString("type")) {
            "ready" -> {
                send(palette().mapTheme().toString())
                runCatching { JSONObject(Settings.mapView) }.getOrNull()?.let { v -> send(v.put("type", "view").toString()) }
                val f = Settings.mapFilters.split(',')
                send(JSONObject().put("type", "filters").put("a", "a" in f).put("l", "l" in f).put("site", "site" in f).toString())
                send(JSONObject().put("type", "busy").put("text", "Încarc anticariatele și librăriile…").toString())
                io.launch {
                    val data = runCatching { MapData.get(ctx) }.getOrNull()
                    send(JSONObject().put("type", "busy").put("text", "").toString())
                    if (data != null) send(data)
                    else send(JSONObject().put("type", "toast").put("text", "Nu am putut citi datele hărții.").toString())
                }
            }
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

    fun close() { io.coroutineContext[kotlinx.coroutines.Job]?.cancel() }
}

@SuppressLint("SetJavaScriptEnabled", "JavascriptInterface") // MapBridge.post are @JavascriptInterface; lint nu vede tipul din remember {}
@Composable
fun MapScreen() {
    val ctx = LocalContext.current
    val palette = LocalExtra.current.palette
    val holder = remember { arrayOfNulls<WebView>(1) }
    val paletteRef = remember { arrayOf(palette) }
    paletteRef[0] = palette
    val bridge: MapBridge = remember { MapBridge(ctx.applicationContext, { holder[0] }, { paletteRef[0] }) }

    LaunchedEffect(palette.key) { bridge.send(palette.mapTheme().toString()) }
    DisposableEffect(Unit) {
        TileProxy.onOffline = {
            bridge.send(JSONObject().put("type", "toast").put("ms", 9000)
                .put("text", "Serverele OpenStreetMap nu trimit acum harta: folosesc harta salvată în aplicație (offline).").toString())
        }
        onDispose { TileProxy.onOffline = null; bridge.close() }
    }
    // în fundal WebView-ul nu mai desenează; la revenire își reia desenarea (altfel harta putea rămâne înghețată)
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val obs = androidx.lifecycle.LifecycleEventObserver { _, e ->
            when (e) {
                androidx.lifecycle.Lifecycle.Event.ON_PAUSE -> holder[0]?.onPause()
                androidx.lifecycle.Lifecycle.Event.ON_RESUME -> holder[0]?.onResume()
                else -> {}
            }
        }
        lifecycle.addObserver(obs)
        onDispose { lifecycle.removeObserver(obs) }
    }

    AndroidView(
        modifier = Modifier.fillMaxSize(),
        factory = { c ->
            WebView(c).apply {
                layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
                setBackgroundColor(Color.TRANSPARENT)
                settings.javaScriptEnabled = true
                settings.domStorageEnabled = true
                settings.allowFileAccess = false
                settings.allowContentAccess = false
                settings.setSupportZoom(false)
                settings.builtInZoomControls = false
                // OpenStreetMap cere ca aplicațiile să se prezinte
                settings.userAgentString = settings.userAgentString + " BookDownloader-Android"
                addJavascriptInterface(bridge, "AndroidMap")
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
                        if (TileProxy.isTile(url)) return TileProxy.fetch(view.context.applicationContext, url)
                        if (!url.startsWith(ORIGIN)) return null
                        val path = url.removePrefix(ORIGIN).substringBefore('?').substringBefore('#')
                        if (!path.startsWith("map/") || path.contains("..")) return WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null)
                        val mime = when (path.substringAfterLast('.').lowercase()) {
                            "html" -> "text/html"; "js" -> "application/javascript"; "css" -> "text/css"; "json" -> "application/json"
                            "png" -> "image/png"; "svg" -> "image/svg+xml"; else -> "application/octet-stream"
                        }
                        return runCatching { WebResourceResponse(mime, "utf-8", view.context.assets.open(path)) }
                            .getOrElse { WebResourceResponse("text/plain", "utf-8", 404, "Not Found", emptyMap(), null) }
                    }

                    override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                        val url = request.url.toString()
                        if (url.startsWith(ORIGIN)) return false
                        Files.openUrl(view.context, url)
                        return true
                    }
                }
                holder[0] = this
                loadUrl(ORIGIN + "map/map.html")
            }
        },
        onRelease = { w ->
            holder[0] = null
            w.removeJavascriptInterface("AndroidMap")
            w.stopLoading()
            w.destroy()
        },
    )
}
