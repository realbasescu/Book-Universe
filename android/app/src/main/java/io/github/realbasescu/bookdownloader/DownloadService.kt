package io.github.realbasescu.bookdownloader

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

/**
 * Serviciu în prim-plan cât timp există descărcări active: ține procesul în viață cu ecranul stins sau cu altă
 * aplicație deschisă (Samsung, Xiaomi, Oppo opresc altfel aplicațiile din fundal) și arată progresul în notificare.
 */
class DownloadService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var wake: PowerManager.WakeLock? = null
    private var started = false

    companion object {
        @Volatile private var running = false

        fun ensureRunning(ctx: Context) {
            if (running) return
            try { ContextCompat.startForegroundService(ctx, Intent(ctx, DownloadService::class.java)) }
            catch (_: Exception) { /* pornit din fundal pe Android 12+: descărcările merg cât aplicația e deschisă */ }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        running = true
        goForeground()
        wake = (getSystemService(POWER_SERVICE) as PowerManager).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "BookDownloader:download").apply {
            setReferenceCounted(false)
            acquire(60 * 60 * 1000L)
        }
        scope.launch {
            var lastNotifyMs = 0L
            var lastActive = -1
            var lastState: DState? = null
            combine(DownloadManager.activeCount, DownloadManager.tick) { a, _ -> a }.collect { active ->
                if (active == 0) { stopSelfNow(); return@collect }
                if (wake?.isHeld != true) wake?.acquire(60 * 60 * 1000L)
                val items = DownloadManager.items.value.filter { it.active }
                val curState = (items.firstOrNull { it.state == DState.DOWNLOADING } ?: items.firstOrNull())?.state
                val nowMs = System.currentTimeMillis()
                if (active != lastActive || curState != lastState || nowMs - lastNotifyMs >= 1000L) {
                    lastActive = active
                    lastState = curState
                    lastNotifyMs = nowMs
                    if (Permissions.canNotify(this@DownloadService)) {
                        try { NotificationManagerCompat.from(this@DownloadService).notify(Notifications.ID_PROGRESS, build()) } catch (_: SecurityException) { }
                    }
                }
            }
        }
    }

    private fun goForeground() {
        if (started) return
        started = true
        try {
            ServiceCompat.startForeground(
                this, Notifications.ID_PROGRESS, build(),
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC else 0
            )
        } catch (_: Exception) { }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        goForeground()
        if (DownloadManager.activeCount.value == 0) stopSelfNow()
        return START_NOT_STICKY
    }

    private fun build(): android.app.Notification {
        val items = DownloadManager.items.value.filter { it.active }
        val cur = items.firstOrNull { it.state == DState.DOWNLOADING } ?: items.firstOrNull()
        val title = when {
            items.isEmpty() -> "Pregătesc descărcarea…"
            items.size == 1 -> cur!!.name
            else -> "${items.size} descărcări în curs"
        }
        val b = NotificationCompat.Builder(this, Notifications.CH_PROGRESS)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(cur?.let { (if (items.size > 1) it.name + " · " else "") + it.progressText.ifEmpty { it.stateText } } ?: "")
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
            .setContentIntent(Notifications.mainIntent(this, "downloads"))
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
        val f = cur?.fraction ?: -1f
        if (cur != null && cur.state == DState.DOWNLOADING && f >= 0) b.setProgress(1000, (f * 1000).toInt(), false)
        else b.setProgress(0, 0, true)
        return b.build()
    }

    private fun stopSelfNow() {
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    /** Android 15: limita de timp a serviciilor „dataSync”. Descărcările continuă cât aplicația e deschisă. */
    override fun onTimeout(startId: Int, fgsType: Int) { stopSelfNow() }

    override fun onDestroy() {
        running = false
        scope.cancel()
        runCatching { if (wake?.isHeld == true) wake?.release() }
        super.onDestroy()
    }
}
