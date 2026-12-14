package io.github.realbasescu.bookdownloader

import kotlinx.coroutines.suspendCancellableCoroutine
import okhttp3.Call
import okhttp3.Callback
import okhttp3.Cookie
import okhttp3.CookieJar
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import java.io.IOException
import java.nio.charset.Charset
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resumeWithException

/** Rezultatul unei cereri de pagină: Error != null = nu s-a primit răspuns. */
class HttpResult(
    val status: Int = 0,
    val body: String = "",
    val finalUrl: String? = null,
    val error: String? = null,
) {
    val ok get() = error == null && status in 200..299
}

/** Cookie-uri ținute în memorie (ca în aplicația pentru Windows), pentru oglinzile care le cer între pagini. */
private class MemoryCookies : CookieJar {
    private val store = ConcurrentHashMap<String, MutableList<Cookie>>()
    override fun saveFromResponse(url: HttpUrl, cookies: List<Cookie>) {
        val list = store.getOrPut(url.host) { mutableListOf() }
        synchronized(list) {
            for (c in cookies) { list.removeAll { it.name == c.name && it.path == c.path }; list.add(c) }
        }
    }
    override fun loadForRequest(url: HttpUrl): List<Cookie> {
        val now = System.currentTimeMillis()
        val list = store[url.host] ?: return emptyList()
        synchronized(list) { list.removeAll { it.expiresAt < now }; return list.filter { it.matches(url) } }
    }
}

/** Așteaptă un apel OkHttp fără să blocheze un fir; anularea corutinei anulează cererea. */
@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
suspend fun Call.await(): Response = suspendCancellableCoroutine { cont ->
    enqueue(object : Callback {
        override fun onResponse(call: Call, response: Response) { cont.resume(response) { response.close() } }
        override fun onFailure(call: Call, e: IOException) { if (!cont.isCancelled) cont.resumeWithException(e) }
    })
    cont.invokeOnCancellation { runCatching { cancel() } }
}

object Http {
    const val USER_AGENT =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
    val APP_AGENT get() = "BookDownloader-Android/${BuildConfig.VERSION_NAME} (https://github.com/${Updater.REPO})"

    private val cookies: CookieJar = MemoryCookies()

    /** Pagini web și API-uri: 30 s implicit. */
    val pageClient: OkHttpClient = OkHttpClient.Builder()
        .cookieJar(cookies)
        .followRedirects(true).followSslRedirects(true)
        .connectTimeout(20, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .callTimeout(30, TimeUnit.SECONDS)
        .retryOnConnectionFailure(true)
        .addInterceptor { chain ->
            val r = chain.request()
            val b = r.newBuilder()
            if (r.header("User-Agent") == null) b.header("User-Agent", USER_AGENT)
            if (r.header("Accept") == null) b.header("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,application/json;q=0.8,*/*;q=0.7")
            if (r.header("Accept-Language") == null) b.header("Accept-Language", "ro-RO,ro;q=0.9,en-US;q=0.8,en;q=0.7")
            chain.proceed(b.build())
        }
        .build()

    /** Fișiere: fără limită totală; 30 s fără niciun octet = conexiune blocată. */
    val fileClient: OkHttpClient = pageClient.newBuilder()
        .callTimeout(0, TimeUnit.MILLISECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .build()

    private fun clientFor(timeoutMs: Long) =
        if (timeoutMs <= 0 || timeoutMs == 30_000L) pageClient
        else pageClient.newBuilder().callTimeout(timeoutMs, TimeUnit.MILLISECONDS).readTimeout(timeoutMs, TimeUnit.MILLISECONDS).build()

    /** Descarcă o pagină ca text. appUa = User-Agent de aplicație (Crossref, Wikimedia, OpenAlex îl cer). */
    suspend fun getText(url: String, timeoutMs: Long = 30_000, appUa: Boolean = false, accept: String? = null): HttpResult =
        exec(url, timeoutMs) { b ->
            if (appUa) b.header("User-Agent", APP_AGENT)
            if (accept != null) b.header("Accept", accept)
            b.get()
        }

    /** POST fără conținut (unele API-uri cer POST și pentru citire). */
    suspend fun postText(url: String, timeoutMs: Long = 30_000): HttpResult =
        exec(url, timeoutMs) { it.post(ByteArray(0).toRequestBody(null)) }

    private suspend fun exec(url: String, timeoutMs: Long, build: (Request.Builder) -> Request.Builder): HttpResult {
        val req = try { build(Request.Builder().url(url)).build() } catch (e: IllegalArgumentException) {
            return HttpResult(error = "adresă invalidă")
        }
        return try {
            clientFor(timeoutMs).newCall(req).await().use { resp ->
                val bytes = resp.body?.bytes() ?: ByteArray(0)
                HttpResult(resp.code, decode(bytes, resp.body?.contentType()?.charset()), resp.request.url.toString())
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: java.io.InterruptedIOException) {
            HttpResult(error = "timp expirat")
        } catch (e: Exception) {
            HttpResult(error = describe(e))
        }
    }

    fun describe(e: Throwable): String {
        var x: Throwable = e
        while (x.cause != null && x.cause !== x) x = x.cause!!
        return when (x) {
            is java.net.UnknownHostException -> "serverul nu poate fi găsit (fără internet sau domeniu blocat)"
            is java.net.ConnectException -> "conexiune refuzată"
            is javax.net.ssl.SSLException -> "eroare de conexiune securizată (SSL)"
            is java.net.SocketTimeoutException, is java.io.InterruptedIOException -> "timp expirat"
            else -> x.message ?: x.javaClass.simpleName
        }
    }

    private val metaCharset = Regex("<meta[^>]+charset\\s*=\\s*[\"']?([\\w-]+)", RegexOption.IGNORE_CASE)

    /** Decodează cu charset-ul din antet sau din &lt;meta&gt;; implicit UTF-8. */
    fun decode(bytes: ByteArray, headerCharset: Charset?): String {
        var cs = headerCharset
        if (cs == null) {
            val head = String(bytes, 0, minOf(bytes.size, 2048), Charsets.ISO_8859_1)
            metaCharset.find(head)?.let { m -> cs = runCatching { Charset.forName(m.groupValues[1].trim('"', '\'')) }.getOrNull() }
        }
        return String(bytes, cs ?: Charsets.UTF_8)
    }

    /** Pagini de verificare anti-bot (Cloudflare, DDoS-Guard, captcha). Aplicația nu le ocolește. */
    fun isChallenge(r: HttpResult): Boolean {
        val b = r.body
        if (b.contains("cf_chl_") || b.contains("<title>Just a moment") || b.contains("Attention Required! | Cloudflare") ||
            b.contains("altcha") || b.contains("are you are robot") || b.contains("проверка на робота") ||
            b.contains("DDoS-Guard") || b.contains("captcha-delivery.com")) return true
        if (b.length < 600 && (b.contains("location.reload") || b.contains("document.cookie"))) return true
        val blocked = r.status == 403 || r.status == 503 || r.status == 429 || r.status == 202
        return blocked && (b.contains("challenge-platform") || b.contains("ddos-guard") || b.contains("captcha") || b.length < 3000)
    }

    /** host[:port] (portul doar dacă nu e cel implicit): două servere pe același host sunt provideri diferiți. */
    fun hostOf(url: String): String {
        val u = url.toHttpUrlOrNull() ?: return url
        val default = HttpUrl.defaultPort(u.scheme)
        return if (u.port == default) u.host else "${u.host}:${u.port}"
    }

    fun enc(s: String): String = java.net.URLEncoder.encode(s, "UTF-8").replace("+", "%20")
}

object Html {
    private val tags = Regex("<[^>]+>")
    private val spaces = Regex("\\s+")
    private val entity = Regex("&(#[0-9]+|#[xX][0-9a-fA-F]+|[a-zA-Z][a-zA-Z0-9]{1,31});")
    private val named = mapOf(
        "amp" to "&", "lt" to "<", "gt" to ">", "quot" to "\"", "apos" to "'", "nbsp" to " ", "ndash" to "–", "mdash" to "—",
        "hellip" to "…", "laquo" to "«", "raquo" to "»", "bdquo" to "„", "ldquo" to "“", "rdquo" to "”", "lsquo" to "‘", "rsquo" to "’",
        "copy" to "©", "reg" to "®", "middot" to "·", "bull" to "•", "deg" to "°", "shy" to "", "zwnj" to "", "zwj" to "",
        "eacute" to "é", "egrave" to "è", "ecirc" to "ê", "euml" to "ë", "aacute" to "á", "agrave" to "à", "acirc" to "â", "auml" to "ä",
        "atilde" to "ã", "aring" to "å", "iacute" to "í", "icirc" to "î", "iuml" to "ï", "oacute" to "ó", "ocirc" to "ô", "ouml" to "ö",
        "otilde" to "õ", "oslash" to "ø", "uacute" to "ú", "ucirc" to "û", "uuml" to "ü", "ccedil" to "ç", "ntilde" to "ñ", "szlig" to "ß",
        "Eacute" to "É", "Aacute" to "Á", "Acirc" to "Â", "Icirc" to "Î", "Ouml" to "Ö", "Uuml" to "Ü", "Auml" to "Ä", "Ccedil" to "Ç",
        "times" to "×", "euro" to "€", "pound" to "£", "sect" to "§", "para" to "¶", "frac12" to "½",
    )

    fun decode(s: String?): String {
        if (s.isNullOrEmpty() || !s.contains('&')) return s ?: ""
        return entity.replace(s) { m ->
            val v = m.groupValues[1]
            when {
                v.startsWith("#x") || v.startsWith("#X") -> v.substring(2).toIntOrNull(16)?.let { String(Character.toChars(it)) } ?: m.value
                v.startsWith("#") -> v.substring(1).toIntOrNull()?.takeIf { it in 1..0x10FFFF }?.let { String(Character.toChars(it)) } ?: m.value
                else -> named[v] ?: m.value
            }
        }
    }

    /** Textul vizibil dintr-un fragment HTML, cu spațiile comasate. */
    fun text(html: String?): String {
        if (html.isNullOrEmpty()) return ""
        return spaces.replace(decode(tags.replace(html, " ")), " ").trim()
    }

    fun attr(tag: String, name: String): String? {
        val m = Regex("\\b" + name + "\\s*=\\s*(\"([^\"]*)\"|'([^']*)')", RegexOption.IGNORE_CASE).find(tag) ?: return null
        val v = if (m.groups[2] != null) m.groupValues[2] else m.groupValues[3]
        return decode(v)
    }

    fun resolve(baseUrl: String, href: String?): String? {
        if (href.isNullOrBlank()) return null
        val h = href.trim()
        if (h.startsWith("javascript:", true) || h.startsWith("mailto:", true)) return null
        return baseUrl.toHttpUrlOrNull()?.resolve(h)?.toString()
    }
}

object FileNames {
    private val invalid = "\\/:*?\"<>|".toSet()

    fun sanitize(name: String?): String {
        var n = if (name.isNullOrBlank()) "fisier" else name
        n = n.map { if (it in invalid || it.code < 32) ' ' else it }.joinToString("")
        n = n.replace(Regex("\\s+"), " ").trim().trimEnd('.')
        if (n.length > 150) n = n.substring(0, 150).trim()
        return n.ifEmpty { "fisier" }
    }

    fun ext(name: String): String = name.substringAfterLast('.', "").lowercase()
    fun stem(name: String): String = if (name.contains('.')) name.substringBeforeLast('.') else name
}

// ------------------------------------------------------------------ JSON (org.json, inclus în Android)
object J {
    fun parse(body: String?): Any? = try { JSONTokener(body ?: "").nextValue() } catch (_: Exception) { null }
    fun obj(body: String?): JSONObject? = parse(body) as? JSONObject
}

/** Valoarea ca text; un tablou devine valorile lui despărțite prin spațiu (ca J.Str din versiunea Windows). */
fun JSONObject?.str(key: String): String {
    if (this == null || !has(key) || isNull(key)) return ""
    return when (val v = opt(key)) {
        is JSONArray -> (0 until v.length()).mapNotNull { i -> v.opt(i)?.takeIf { it !is JSONObject && it !is JSONArray && it != JSONObject.NULL }?.toString() }.joinToString(" ")
        is JSONObject -> ""
        null -> ""
        else -> v.toString()
    }
}

fun JSONObject?.obj(key: String): JSONObject? = this?.optJSONObject(key)

/** Elementele unui tablou (o valoare simplă devine un tablou cu un element). */
fun JSONObject?.arr(key: String): List<Any> {
    if (this == null || !has(key) || isNull(key)) return emptyList()
    return when (val v = opt(key)) {
        is JSONArray -> (0 until v.length()).mapNotNull { v.opt(it)?.takeIf { x -> x != JSONObject.NULL } }
        null -> emptyList()
        else -> listOf(v)
    }
}

fun JSONObject?.objs(key: String): List<JSONObject> = arr(key).filterIsInstance<JSONObject>()
fun JSONObject?.strs(key: String): List<String> = arr(key).filter { it !is JSONObject && it !is JSONArray }.map { it.toString() }

/** Rulează și întoarce null la eroare (dar lasă anularea să treacă). */
suspend fun <T> safe(f: suspend () -> T): T? = try { f() } catch (e: kotlinx.coroutines.CancellationException) { throw e } catch (_: Exception) { null }
