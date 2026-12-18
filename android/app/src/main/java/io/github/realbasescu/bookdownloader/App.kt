package io.github.realbasescu.bookdownloader

import android.Manifest
import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.widget.Toast
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import java.io.File

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        Settings.init(this)
        PageRenderer.init(this)
        StoreEtiquette.init(filesDir)
        ProviderStats.init(filesDir)
        DownloadManager.init(this)
        Notifications.createChannels(this)
        DownloadManager.onFinished = { item -> Notifications.finished(this, item) }
    }

    override fun onTrimMemory(level: Int) {
        super.onTrimMemory(level)
        if (level >= TRIM_MEMORY_RUNNING_LOW || level >= TRIM_MEMORY_UI_HIDDEN) {
            PageRenderer.releaseIdle()
        }
    }

    override fun onLowMemory() {
        super.onLowMemory()
        PageRenderer.releaseIdle()
    }
}

object Permissions {
    fun hasDirectStorageAccess(ctx: Context): Boolean = when {
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.R -> Environment.isExternalStorageManager()
        Build.VERSION.SDK_INT == Build.VERSION_CODES.Q ->
            Environment.isExternalStorageLegacy() &&
                ContextCompat.checkSelfPermission(ctx, Manifest.permission.READ_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
        else -> ContextCompat.checkSelfPermission(ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
    }

    fun canWriteLegacy(ctx: Context): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q ||
            ContextCompat.checkSelfPermission(ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED

    fun canNotify(ctx: Context): Boolean =
        Build.VERSION.SDK_INT < 33 || ContextCompat.checkSelfPermission(ctx, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    fun openAllFilesAccess(ctx: Context) {
        val pkgUri = Uri.parse("package:" + ctx.packageName)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            try {
                ctx.startActivity(
                    Intent(android.provider.Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, pkgUri)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                )
                return
            } catch (_: Exception) { }
            try {
                ctx.startActivity(
                    Intent(android.provider.Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)
                        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                )
                return
            } catch (_: Exception) { }
        }
        try {
            ctx.startActivity(
                Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS, pkgUri)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            )
        } catch (_: Exception) { }
    }
}

object Notifications {
    const val CH_PROGRESS = "progress"
    const val CH_DONE = "done"
    const val CH_UPDATE = "update"
    const val ID_PROGRESS = 1

    fun createChannels(ctx: Context) {
        val nm = ctx.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_PROGRESS, "Descărcări în curs", NotificationManager.IMPORTANCE_LOW).apply {
            description = "Progresul descărcărilor (ține aplicația activă cât descarcă)"; setShowBadge(false)
        })
        nm.createNotificationChannel(NotificationChannel(CH_DONE, "Descărcări terminate", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Anunță când o carte sau un articol s-a descărcat"
        })
        nm.createNotificationChannel(NotificationChannel(CH_UPDATE, "Actualizări", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Versiuni noi ale aplicației"
        })
    }

    fun mainIntent(ctx: Context, tab: String? = null): PendingIntent {
        val i = Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        if (tab != null) i.putExtra("tab", tab)
        return PendingIntent.getActivity(ctx, tab.hashCode(), i, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
    }

    fun finished(ctx: Context, item: DownloadItem) {
        if (!Permissions.canNotify(ctx) || item.state == DState.CANCELED) return
        val done = item.state == DState.DONE
        val b = NotificationCompat.Builder(ctx, CH_DONE)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(if (done) "Descărcat" else "Descărcarea a eșuat")
            .setContentText(item.name)
            .setStyle(NotificationCompat.BigTextStyle().bigText(if (done) item.name + "\nAtinge pentru a deschide." else item.name + "\n" + item.detail))
            .setAutoCancel(true)
        val open = if (done) Files.viewIntent(ctx, item) else null
        b.setContentIntent(
            if (open != null) PendingIntent.getActivity(ctx, item.id.hashCode(), open, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
            else mainIntent(ctx, "downloads")
        )
        try { NotificationManagerCompat.from(ctx).notify(item.id.hashCode(), b.build()) } catch (_: SecurityException) { }
    }
}

/** Deschiderea și partajarea fișierelor descărcate și a paginilor web. */
object Files {
    fun uriOf(ctx: Context, item: DownloadItem): Uri? {
        val u = item.resultUri ?: return null
        if (u.startsWith("file://")) {
            val f = File(u.removePrefix("file://"))
            if (!f.exists()) return null
            return runCatching { FileProvider.getUriForFile(ctx, ctx.packageName + ".files", f) }.getOrNull()
        }
        return Uri.parse(u)
    }

    fun exists(ctx: Context, item: DownloadItem): Boolean {
        val u = item.resultUri ?: return false
        if (u.startsWith("file://")) return File(u.removePrefix("file://")).exists()
        return runCatching { ctx.contentResolver.openFileDescriptor(Uri.parse(u), "r")?.use { true } ?: false }.getOrDefault(false)
    }

    fun viewIntent(ctx: Context, item: DownloadItem): Intent? {
        val uri = uriOf(ctx, item) ?: return null
        return Intent(Intent.ACTION_VIEW).setDataAndType(uri, item.mime)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
    }

    fun open(ctx: Context, item: DownloadItem) {
        val i = viewIntent(ctx, item)
        if (i == null) { toast(ctx, "Fișierul nu mai există (a fost mutat sau șters)."); return }
        try { ctx.startActivity(Intent.createChooser(i, "Deschide cu").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
        catch (_: ActivityNotFoundException) { toast(ctx, "Nicio aplicație nu poate deschide fișiere ${FileNames.ext(item.name).uppercase()}. Instalează un cititor (de ex. pentru EPUB sau DjVu).") }
    }

    fun share(ctx: Context, item: DownloadItem) {
        val uri = uriOf(ctx, item) ?: run { toast(ctx, "Fișierul nu mai există."); return }
        val i = Intent(Intent.ACTION_SEND).setType(item.mime).putExtra(Intent.EXTRA_STREAM, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        ctx.startActivity(Intent.createChooser(i, "Trimite").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    fun openUrl(ctx: Context, url: String?) {
        if (url.isNullOrBlank()) return
        try { ctx.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
        catch (_: ActivityNotFoundException) { toast(ctx, "Nu am găsit un browser pentru a deschide linkul.") }
    }

    fun toast(ctx: Context, text: String) = Toast.makeText(ctx, text, Toast.LENGTH_LONG).show()
}
