package io.github.realbasescu.bookdownloader

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.withContext
import okhttp3.Request
import java.io.File
import java.security.MessageDigest

class UpdateInfo(
    val version: String,
    val tag: String,
    val notes: String,
    val pageUrl: String,
    val apkUrl: String,
    val apkName: String,
    val apkSize: Long,
    val sha256: String?,
)

/**
 * Actualizări de pe GitHub Releases, ca la aplicația pentru Windows. Versiunile Android sunt release-uri separate,
 * cu eticheta „android-vX.Y.Z” și fișierul BookDownloader-Android-X.Y.Z.apk; aplicația ia cea mai nouă, verifică
 * SHA-256 (calculat de GitHub la încărcare), apoi o dă instalatorului Android. Telefonul acceptă actualizarea doar
 * dacă e semnată cu aceeași cheie ca versiunea instalată.
 */
object Updater {
    const val REPO = "realbasescu/Book-Universe"
    const val RELEASES_PAGE = "https://github.com/$REPO/releases"
    private val tagRx = Regex("^android-v(\\d+)\\.(\\d+)\\.(\\d+)$")
    private val apkRx = Regex("^BookDownloader-Android-[\\d.]+\\.apk$", RegexOption.IGNORE_CASE)

    sealed class Status {
        data object Idle : Status()
        data object Checking : Status()
        data object UpToDate : Status()
        data class Available(val info: UpdateInfo) : Status()
        data class Downloading(val info: UpdateInfo, val fraction: Float) : Status()
        data class Installing(val info: UpdateInfo) : Status()
        data class Error(val message: String, val info: UpdateInfo? = null) : Status()
    }

    private val _status = MutableStateFlow<Status>(Status.Idle)
    val status: StateFlow<Status> = _status
    fun setStatus(s: Status) { _status.value = s }

    /**
     * Fereastra de confirmare a instalării, deschisă de activitate (nu din BroadcastReceiver): pe MIUI/HyperOS și pe
     * alte telefoane, o activitate pornită din receiver e blocată în tăcere („ferestre pop-up din fundal”), iar
     * actualizarea rămânea la „Confirmă instalarea” fără nicio fereastră.
     */
    val confirm = MutableStateFlow<Intent?>(null)

    /** Ultimul APK verificat, pentru instalarea manuală (instalatorul obișnuit al telefonului). */
    @Volatile var lastApk: File? = null; private set

    fun current(): List<Int> = parse(BuildConfig.VERSION_NAME.substringBefore('-')) ?: listOf(0, 0, 0)

    private fun parse(v: String): List<Int>? {
        val m = Regex("(\\d+)\\.(\\d+)(?:\\.(\\d+))?").find(v) ?: return null
        return listOf(m.groupValues[1].toInt(), m.groupValues[2].toInt(), m.groupValues[3].toIntOrNull() ?: 0)
    }

    private fun newer(a: List<Int>, b: List<Int>): Boolean {
        for (i in 0..2) if (a[i] != b[i]) return a[i] > b[i]
        return false
    }

    /** Cea mai nouă versiune Android publicată, dacă e mai nouă decât cea instalată; altfel null. */
    suspend fun check(): UpdateInfo? {
        val r = Http.getText("https://api.github.com/repos/$REPO/releases?per_page=30", 20_000, appUa = true, accept = "application/vnd.github+json")
        if (r.status == 404) return null
        if (r.status == 403 || r.status == 429) throw Exception("GitHub limitează temporar verificările; încearcă mai târziu")
        if (!r.ok) throw Exception(r.error ?: "GitHub: HTTP ${r.status}")
        val arr = runCatching { org.json.JSONArray(r.body) }.getOrNull() ?: throw Exception("GitHub: răspuns neașteptat")
        var best: UpdateInfo? = null
        var bestV = current()
        for (i in 0 until arr.length()) {
            val rel = arr.optJSONObject(i) ?: continue
            if (rel.optBoolean("draft") || rel.optBoolean("prerelease")) continue
            val tag = rel.str("tag_name")
            val m = tagRx.matchEntire(tag) ?: continue
            val v = m.groupValues.drop(1).map { it.toInt() }
            if (!newer(v, bestV)) continue
            val asset = rel.objs("assets").firstOrNull { apkRx.matches(it.str("name")) } ?: continue
            var sha = asset.str("digest").takeIf { it.startsWith("sha256:", true) }?.substring(7)
            if (sha == null) sha = Regex("SHA-?256[^0-9a-fA-F]{0,20}([0-9a-fA-F]{64})", RegexOption.IGNORE_CASE).find(rel.str("body"))?.groupValues?.get(1)
            best = UpdateInfo(
                version = v.joinToString("."), tag = tag, notes = rel.str("body").replace(Regex("\\n*SHA-?256:?\\s*[0-9a-fA-F]{64}\\s*$"), "").trim(),
                pageUrl = rel.str("html_url"), apkUrl = asset.str("browser_download_url"), apkName = asset.str("name"),
                apkSize = asset.optLong("size", -1), sha256 = sha?.lowercase(),
            )
            bestV = v
        }
        return best
    }

    /** Descarcă APK-ul în cache și îi verifică SHA-256, pachetul și versiunea. */
    suspend fun download(ctx: Context, info: UpdateInfo, progress: (Float) -> Unit): File = withContext(Dispatchers.IO) {
        if (!info.apkUrl.startsWith("https://github.com/$REPO/releases/download/", true)) throw Exception("Linkul nu este din repo-ul aplicației.")
        val sha = info.sha256 ?: throw Exception("Release-ul nu are hash SHA-256, așa că nu poate fi verificat.")
        val dir = File(ctx.cacheDir, "update").apply { mkdirs(); listFiles()?.forEach { it.delete() } }
        val part = File(dir, "update.apk.part")
        val md = MessageDigest.getInstance("SHA-256")
        Http.fileClient.newCall(Request.Builder().url(info.apkUrl).header("User-Agent", Http.APP_AGENT).build()).await().use { resp ->
            if (!resp.isSuccessful) throw Exception("GitHub: HTTP ${resp.code}")
            val body = resp.body ?: throw Exception("răspuns gol")
            val total = body.contentLength().takeIf { it > 0 } ?: info.apkSize
            body.byteStream().use { input ->
                part.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    var done = 0L
                    while (true) {
                        ensureActive()
                        val n = input.read(buf)
                        if (n <= 0) break
                        out.write(buf, 0, n); md.update(buf, 0, n); done += n
                        if (total > 0) progress((done.toFloat() / total).coerceIn(0f, 1f))
                    }
                }
            }
        }
        val hash = md.digest().joinToString("") { "%02x".format(it) }
        if (hash != sha) { part.delete(); throw Exception("APK-ul descărcat nu are hash-ul așteptat; nu îl instalez.") }
        val apk = File(dir, "BookDownloader-${info.version}.apk")
        part.renameTo(apk)
        lastApk = apk
        // același pachet și o versiune mai mare (altfel Android ar refuza cu un mesaj greu de înțeles)
        val pi: PackageInfo? = ctx.packageManager.getPackageArchiveInfo(apk.path, 0)
        if (pi == null || pi.packageName != ctx.packageName) { apk.delete(); throw Exception("Fișierul descărcat nu este o actualizare a acestei aplicații.") }
        @Suppress("DEPRECATION")
        val newCode = if (Build.VERSION.SDK_INT >= 28) pi.longVersionCode else pi.versionCode.toLong()
        if (newCode <= BuildConfig.VERSION_CODE) { apk.delete(); throw Exception("Versiunea descărcată nu e mai nouă decât cea instalată.") }
        apk
    }

    fun canInstall(ctx: Context): Boolean = ctx.packageManager.canRequestPackageInstalls()

    fun unknownSourcesIntent(ctx: Context): Intent =
        Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + ctx.packageName))

    /**
     * Instalarea prin instalatorul obișnuit al telefonului (ca la deschiderea APK-ului din Descărcări): merge și pe
     * telefoanele care refuză sesiunile PackageInstaller ale aplicațiilor.
     */
    fun manualInstallIntent(ctx: Context, apk: File): Intent {
        val uri = androidx.core.content.FileProvider.getUriForFile(ctx, ctx.packageName + ".files", apk)
        @Suppress("DEPRECATION")
        return Intent(Intent.ACTION_INSTALL_PACKAGE).setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            .putExtra(Intent.EXTRA_NOT_UNKNOWN_SOURCE, true)
    }

    /** Dă APK-ul instalatorului Android (PackageInstaller). Telefonul cere confirmarea; apoi aplicația repornește actualizată. */
    fun install(ctx: Context, apk: File) {
        val pi = ctx.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        params.setAppPackageName(ctx.packageName)
        params.setSize(apk.length())
        if (Build.VERSION.SDK_INT >= 31) params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
        if (Build.VERSION.SDK_INT >= 26) params.setInstallReason(PackageManager.INSTALL_REASON_USER)
        val id = pi.createSession(params)
        pi.openSession(id).use { s ->
            apk.inputStream().use { input -> s.openWrite("base.apk", 0, apk.length()).use { out -> input.copyTo(out, 1 shl 16); s.fsync(out) } }
            val intent = Intent(ctx, InstallReceiver::class.java).setAction(InstallReceiver.ACTION)
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0)
            s.commit(PendingIntent.getBroadcast(ctx, id, intent, flags).intentSender)
        }
    }
}

/** Rezultatul instalării: confirmarea utilizatorului, reușita sau motivul eșecului. */
class InstallReceiver : BroadcastReceiver() {
    companion object { const val ACTION = "io.github.realbasescu.bookdownloader.INSTALL_RESULT" }

    /** Actualizarea în curs, ca banda să păstreze butoanele „Încearcă din nou” și „Instalează manual”. */
    private fun installing(): UpdateInfo? = when (val s = Updater.status.value) {
        is Updater.Status.Installing -> s.info
        is Updater.Status.Error -> s.info
        else -> null
    }

    override fun onReceive(ctx: Context, intent: Intent) {
        when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                @Suppress("DEPRECATION")
                val confirm = if (Build.VERSION.SDK_INT >= 33) intent.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java) else intent.getParcelableExtra(Intent.EXTRA_INTENT)
                // o deschide activitatea (MainActivity), chiar dacă aplicația era în fundal când a venit cererea
                if (confirm != null) Updater.confirm.value = confirm
                else {
                    val st = Updater.status.value
                    Updater.setStatus(Updater.Status.Error("Android nu a deschis confirmarea instalării; folosește „Instalează manual”.", (st as? Updater.Status.Installing)?.info))
                }
            }
            PackageInstaller.STATUS_SUCCESS -> Updater.setStatus(Updater.Status.Idle)
            PackageInstaller.STATUS_FAILURE_ABORTED -> Updater.setStatus(Updater.Status.Error("Instalarea a fost anulată.", installing()))
            else -> {
                val msg = intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "eroare necunoscută"
                val hint = if (msg.contains("signature", true) || msg.contains("INCOMPATIBLE", true) || msg.contains("conflict", true))
                    " Versiunea instalată e semnată cu altă cheie: dezinstalează aplicația și instalează APK-ul de pe GitHub." else ""
                Updater.setStatus(Updater.Status.Error("Instalarea a eșuat: $msg.$hint", installing()))
            }
        }
    }
}
