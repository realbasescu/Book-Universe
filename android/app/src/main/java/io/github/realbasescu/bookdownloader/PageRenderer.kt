package io.github.realbasescu.bookdownloader

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.view.View
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import org.json.JSONArray
import kotlin.coroutines.resume

/**
 * Browserul intern, ascuns (ca pe Windows, unde e WebView2): pentru paginile de căutare pe care o cerere HTTP simplă nu le
 * poate citi: rezultatele aduse prin JavaScript sau verificarea automată „Un moment…” a site-ului. Pagina se încarcă într-un
 * WebView nevăzut (fără imagini), se așteaptă să se liniștească și se citește HTML-ul final, fără elementele ascunse.
 * O verificare care cere omului să rezolve ceva („nu sunt robot”) nu se ocolește: magazinul rămâne „blocat”, de deschis în browser.
 */
// ține doar contextul aplicației (nu al unei activități) și WebView-urile create cu el: nu reține ecrane închise
@SuppressLint("StaticFieldLeak")
object PageRenderer {
    /** Câte pagini se încarcă deodată (pe Windows 5; pe telefon mai puține, pentru memorie). */
    const val SLOTS = 2
    private var app: Context? = null
    @Volatile private var failed = false
    private val gate = Semaphore(SLOTS)
    private val idle = ArrayDeque<WebView>()   // doar pe firul principal
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var cleanupJob: Job? = null

    val enabled get() = app != null && !failed

    fun init(ctx: Context) { app = ctx.applicationContext }

    /**
     * Fereastra activității, în care WebView-urile se atașează în afara ecranului cât încarcă: un WebView neatașat e tratat de
     * Chromium ca filă ascunsă (fără animații, temporizatoare încetinite) și multe magazine nu își mai afișează rezultatele.
     */
    private var host: java.lang.ref.WeakReference<android.view.ViewGroup>? = null

    fun attachHost(v: android.view.ViewGroup) {
        scope.launch { if (host?.get() !== v) { releaseHost(host?.get()); host = java.lang.ref.WeakReference(v) } }
    }

    /** La închiderea activității: WebView-urile se desprind de fereastra ei (paginile în curs continuă neatașate). */
    fun detachHost(v: android.view.ViewGroup) {
        scope.launch { if (host?.get() === v) { releaseHost(v); host = null } }
    }

    private fun releaseHost(old: android.view.ViewGroup?) {
        if (old == null) return
        for (w in current.keys + idle) if (w.parent === old) runCatching { old.removeView(w) }
    }

    private fun attach(wv: WebView) {
        val h = host?.get() ?: return
        if (wv.parent != null || !h.isAttachedToWindow) return
        runCatching {
            wv.translationX = -30_000f   // în afara ecranului, în spatele conținutului: nu se vede și nu primește atingeri
            wv.isFocusable = false
            wv.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
            h.addView(wv, 0, android.view.ViewGroup.LayoutParams(1080, 2200))
        }
    }

    private fun detach(wv: WebView) {
        runCatching { (wv.parent as? android.view.ViewGroup)?.removeView(wv) }
    }

    fun releaseIdle() {
        scope.launch {
            cleanupJob?.cancel()
            cleanupJob = null
            while (idle.isNotEmpty()) {
                val w = idle.removeFirst()
                runCatching { w.destroy() }
            }
        }
    }

    private fun scheduleIdleCleanup() {
        cleanupJob?.cancel()
        cleanupJob = scope.launch {
            delay(25_000)
            if (current.isEmpty()) {
                while (idle.isNotEmpty()) {
                    val w = idle.removeFirst()
                    runCatching { w.destroy() }
                }
            }
        }
    }

    // starea paginii: readyState, lungimea HTML-ului, titlul și câți termeni căutați conține deja textul
    private const val INFO_JS = """(function(h){var d=document,b=d.body,t='';try{t=(b?b.innerText:'')||'';}catch(e){}
var f=t.normalize('NFD').replace(/[̀-ͯ]/g,'').toLowerCase(),n=0;for(var i=0;i<h.length;i++)if(f.indexOf(h[i])>=0)n++;
return [d.readyState,d.documentElement.outerHTML.length,d.title||'',n,t.length].join('\u0001');})("""
    // HTML-ul paginii fără elementele invizibile (display:none, visibility:hidden): ce vede omul. Scripturile și JSON-LD rămân.
    // Dacă pagina își ține conținutul ascuns până termină (ecran de încărcare, animații de apariție), după filtru rămâne aproape
    // nimic: atunci se întoarce HTML-ul întreg, ca să nu raportăm greșit „site-ul nu afișează nimic”.
    private const val VISIBLE_HTML_JS = """(function(){var orig=document.documentElement.outerHTML,b=document.body,before=b?(b.textContent||'').length:0;if(b){var all=b.getElementsByTagName('*'),rm=[];
for(var i=0;i<all.length;i++){var e=all[i],t=e.tagName;if(t==='SCRIPT'||t==='STYLE'||t==='TEMPLATE'||t==='NOSCRIPT')continue;
var s=getComputedStyle(e);if(s.display==='none'||s.visibility==='hidden')rm.push(e);}
for(var j=0;j<rm.length;j++){var p=rm[j].parentNode;if(p&&p.contains(rm[j]))p.removeChild(rm[j]);}}
var after=b?(b.textContent||'').replace(/\s+/g,' ').length:0;if(after<400&&before>1500)return orig;
return document.documentElement.outerHTML;})()"""
    private val challengeTitle = Regex(
        "just a moment|un moment|attention required|checking your browser|verifying|verificare|pardon our interruption|please wait|one moment|bitte warten|ddos-guard|security check",
        RegexOption.IGNORE_CASE,
    )

    private class Page(val view: WebView) {
        @Volatile var status = 0
        @Volatile var navDone = false
        @Volatile var crashed = false
    }

    /**
     * Încarcă pagina și întoarce HTML-ul ei după ce JavaScript-ul a terminat. hints: cuvinte (fără diacritice, mici) care,
     * odată apărute în pagină, arată că rezultatele s-au încărcat, ca să nu așteptăm degeaba.
     */
    suspend fun render(url: String, hints: List<String>, timeoutMs: Long = 20_000): HttpResult {
        if (!enabled) return HttpResult(error = "browserul intern nu e disponibil")
        return gate.withPermit {
            withContext(Dispatchers.Main) {
                try { run(url, hints.filter { it.length >= 3 }, timeoutMs) }
                catch (e: kotlinx.coroutines.CancellationException) { throw e }
                catch (e: Throwable) {
                    if (e is UnsatisfiedLinkError || e is NoClassDefFoundError || e.javaClass.name.contains("MissingWebViewPackage")) failed = true
                    HttpResult(error = "browserul intern: " + (e.message ?: e.javaClass.simpleName))
                }
            }
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun create(): WebView {
        val wv = WebView(app!!)
        wv.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            loadsImagesAutomatically = false
            blockNetworkImage = true
            mediaPlaybackRequiresUserGesture = true
            setSupportMultipleWindows(false)
            javaScriptCanOpenWindowsAutomatically = false
            setGeolocationEnabled(false)
            allowFileAccess = false
            allowContentAccess = false
        }
        wv.webViewClient = BoundClient(wv)
        // pagina are dimensiunea unui telefon, deși nu e afișată nicăieri
        wv.measure(View.MeasureSpec.makeMeasureSpec(1080, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(2200, View.MeasureSpec.EXACTLY))
        wv.layout(0, 0, 1080, 2200)
        return wv
    }

    private val current = java.util.concurrent.ConcurrentHashMap<WebView, Page>()

    private suspend fun run(url: String, hints: List<String>, timeoutMs: Long): HttpResult {
        val wv = idle.removeFirstOrNull() ?: create()
        attach(wv)
        // clientul WebView-ului (refolosit) raportează în pagina curentă
        val page = Page(wv)
        current[wv] = page
        val t0 = System.currentTimeMillis()
        var result: HttpResult
        var dead = false
        try {
            wv.loadUrl(url)
            val js = INFO_JS + JSONArray(hints).toString() + ")"
            var lastLen = -1
            var stableSince = 0L
            var error: String? = null
            while (true) {
                delay(300)
                if (page.crashed) { error = "pagina s-a blocat în browserul intern"; dead = true; break }
                val t = System.currentTimeMillis() - t0
                val timeUp = t > timeoutMs
                if (!page.navDone && t < 2500 && !timeUp) continue
                val p = (eval(wv, js) ?: "").split('\u0001')
                if (p.size < 5) { if (timeUp) break; continue }
                val len = p[1].toIntOrNull() ?: 0
                val matched = p[3].toIntOrNull() ?: 0
                val textLen = p[4].toIntOrNull() ?: 0
                val challenge = challengeTitle.containsMatchIn(p[2]) && textLen < 1500   // pagina de verificare, cu puțin text
                if (lastLen < 0 || kotlin.math.abs(len - lastLen) > maxOf(200, lastLen / 100)) { lastLen = len; stableSince = t }
                val quiet = t - stableSince
                // o pagină aproape goală încă își aduce conținutul: o mai așteptăm (cel mult până la timp)
                val ready = p[0] != "loading" && !challenge && t >= 1500 &&
                    (if (matched > 0 && matched >= minOf(2, hints.size)) quiet >= 900 else quiet >= (if (textLen < 400) 5000 else 2200))
                if (ready || timeUp) break
            }
            result = if (error != null) HttpResult(error = error) else {
                val body = eval(wv, VISIBLE_HTML_JS) ?: ""
                val st = if (page.status == 0 || page.status in 200..299) (if (body.isNotEmpty()) 200 else 0) else page.status
                HttpResult(st, body, wv.url, if (st == 0) "pagina nu s-a încărcat" else null)
            }
        } finally {
            current.remove(wv)
            detach(wv)
            if (dead) runCatching { wv.destroy() }
            else {
                runCatching { wv.stopLoading(); wv.loadUrl("about:blank") }
                if (idle.size < SLOTS) {
                    idle.addLast(wv)
                    scheduleIdleCleanup()
                } else runCatching { wv.destroy() }
            }
        }
        return result
    }

    /** Clientul unui WebView (refolosit între pagini): raportează în pagina curentă a lui. */
    private class BoundClient(private val wv: WebView) : WebViewClient() {
        private fun page() = current[wv]
        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
            val s = request.url.scheme?.lowercase()
            return s != "http" && s != "https"
        }
        override fun onPageStarted(view: WebView, url: String?, favicon: Bitmap?) { if (url != "about:blank") page()?.navDone = false }
        override fun onPageFinished(view: WebView, url: String?) { if (url != "about:blank") page()?.navDone = true }
        override fun onReceivedHttpError(view: WebView, request: WebResourceRequest, errorResponse: WebResourceResponse) {
            if (request.isForMainFrame) page()?.status = errorResponse.statusCode
        }
        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            page()?.crashed = true
            return true
        }
    }

    private suspend fun eval(wv: WebView, js: String): String? = suspendCancellableCoroutine { c ->
        wv.evaluateJavascript(js) { v ->
            val s = if (v == null || v == "null") null else runCatching { JSONArray("[$v]").optString(0, null) }.getOrNull()
            if (c.isActive) c.resume(s)
        }
    }
}
