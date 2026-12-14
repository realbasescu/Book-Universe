package io.github.realbasescu.bookdownloader.ui

import android.content.Context
import android.content.Intent
import android.os.PowerManager
import android.provider.Settings as AndroidSettings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.BatteryAlert
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.DeleteSweep
import androidx.compose.material.icons.outlined.Description
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.MoreVert
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Share
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.DState
import io.github.realbasescu.bookdownloader.DownloadItem
import io.github.realbasescu.bookdownloader.DownloadManager
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Settings

@Composable
fun DownloadsScreen() {
    val ctx = LocalContext.current
    val items by DownloadManager.items.collectAsState()
    val active by DownloadManager.activeCount.collectAsState()
    var logFor by remember { mutableStateOf<DownloadItem?>(null) }
    var batteryTip by remember { mutableStateOf(!Settings.askedBattery && !ignoresBattery(ctx)) }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 12.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Descărcări", style = MaterialTheme.typography.titleLarge)
                    Text(
                        if (active > 0) "$active în curs · câte ${Settings.maxParallel} deodată" else "Fișierele ajung în Download/Book Downloader",
                        style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.muted,
                    )
                }
                if (items.any { it.finished }) TextButton(onClick = { DownloadManager.clearFinished() }) {
                    Icon(Icons.Outlined.DeleteSweep, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Golește")
                }
            }
            if (batteryTip && items.isNotEmpty()) BatteryTip(
                onOpen = { openBatterySettings(ctx); Settings.askedBattery = true; batteryTip = false },
                onDismiss = { Settings.askedBattery = true; batteryTip = false },
            )
            if (items.isEmpty()) EmptyState(
                Icons.Outlined.Download, "Nicio descărcare",
                "Cărțile și articolele pe care le descarci apar aici. Fișierele terminate sunt în folderul Download/Book Downloader al telefonului.",
            )
            LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(items, key = { it.id }) { item -> DownloadCard(item) { logFor = item } }
            }
        }
    }
    logFor?.let { item ->
        AlertDialog(
            onDismissRequest = { logFor = null },
            title = { Text("Jurnal · ${item.name}", maxLines = 2, overflow = TextOverflow.Ellipsis) },
            text = {
                SelectionContainer {
                    Text(
                        item.logText().ifEmpty { "(gol)" },
                        style = MaterialTheme.typography.bodySmall.copy(fontFamily = FontFamily.Monospace),
                        modifier = Modifier.heightIn(max = 420.dp).verticalScroll(rememberScrollState()),
                    )
                }
            },
            confirmButton = { TextButton(onClick = { logFor = null }) { Text("Închide") } },
            dismissButton = { TextButton(onClick = { copy(ctx, item.name + "\n" + item.stateText + "\n\n" + item.logText()) }) { Text("Copiază") } },
        )
    }
}

@Composable
private fun DownloadCard(item: DownloadItem, onLog: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    item.rev.collectAsState().value       // recompune la fiecare schimbare a descărcării
    DownloadManager.tick.collectAsState().value
    var menu by remember { mutableStateOf(false) }
    val failed = item.state == DState.FAILED
    val done = item.state == DState.DONE

    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
        Column(Modifier.padding(start = 14.dp, top = 10.dp, end = 4.dp, bottom = 10.dp)) {
            Row(verticalAlignment = Alignment.Top) {
                Icon(
                    when { done -> Icons.Outlined.CheckCircle; failed -> Icons.Outlined.ErrorOutline; else -> Icons.Outlined.Description },
                    null, Modifier.padding(top = 2.dp, end = 10.dp).size(22.dp),
                    tint = when { done -> x.success; failed -> x.danger; else -> MaterialTheme.colorScheme.primary },
                )
                Column(Modifier.weight(1f)) {
                    Text(item.name, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text(
                        item.stateText, style = MaterialTheme.typography.bodySmall, maxLines = 3, overflow = TextOverflow.Ellipsis,
                        color = when { failed -> x.danger; done -> x.success; else -> x.soft },
                    )
                    val p = item.progressText
                    if (p.isNotEmpty()) Text(p, style = MaterialTheme.typography.bodySmall, color = x.muted)
                }
                Box {
                    IconButton(onClick = { menu = true }) { Icon(Icons.Outlined.MoreVert, "Mai mult") }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                        DropdownMenuItem(text = { Text("Jurnal") }, onClick = { menu = false; onLog() }, leadingIcon = { Icon(Icons.Outlined.Description, null) })
                        item.browserFallback?.let { url ->
                            DropdownMenuItem(text = { Text("Deschide în browser") }, onClick = { menu = false; Files.openUrl(ctx, url) }, leadingIcon = { Icon(Icons.Outlined.OpenInBrowser, null) })
                        }
                        if (item.active) DropdownMenuItem(text = { Text("Anulează") }, onClick = { menu = false; DownloadManager.cancel(item) }, leadingIcon = { Icon(Icons.Outlined.Close, null) })
                        else DropdownMenuItem(text = { Text("Scoate din listă") }, onClick = { menu = false; DownloadManager.remove(item) }, leadingIcon = { Icon(Icons.Outlined.DeleteSweep, null) })
                    }
                }
            }
            if (item.active) {
                val f = item.fraction
                Spacer(Modifier.height(8.dp))
                if (f >= 0 && item.state == DState.DOWNLOADING) LinearProgressIndicator(progress = { f }, modifier = Modifier.fillMaxWidth().padding(end = 10.dp))
                else LinearProgressIndicator(modifier = Modifier.fillMaxWidth().padding(end = 10.dp))
            }
            if (!item.active) Row(Modifier.padding(top = 8.dp, end = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (done) {
                    FilledTonalButton(onClick = { Files.open(ctx, item) }) { Text("Deschide") }
                    OutlinedButton(onClick = { Files.share(ctx, item) }) { Icon(Icons.Outlined.Share, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Trimite") }
                } else {
                    FilledTonalButton(onClick = { DownloadManager.retry(item) }) { Icon(Icons.Outlined.Refresh, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Reîncearcă") }
                    item.browserFallback?.let { url ->
                        OutlinedButton(onClick = { Files.openUrl(ctx, url) }) { Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Browser") }
                    }
                }
            }
        }
    }
}

@Composable
private fun BatteryTip(onOpen: () -> Unit, onDismiss: () -> Unit) {
    Card(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
    ) {
        Row(Modifier.padding(14.dp), verticalAlignment = Alignment.Top) {
            Icon(Icons.Outlined.BatteryAlert, null, Modifier.padding(end = 12.dp))
            Column(Modifier.weight(1f)) {
                Text("Descărcări fără întreruperi", style = MaterialTheme.typography.titleSmall)
                Text(
                    "Pe Samsung, Xiaomi, Oppo, Realme, Huawei și alții, economisirea bateriei poate opri descărcările mari când ecranul e stins. " +
                        "Alege „Fără restricții” (sau „Nu optimiza”) pentru Book Downloader.",
                    style = MaterialTheme.typography.bodySmall,
                )
                Row(Modifier.padding(top = 6.dp)) {
                    TextButton(onClick = onOpen) { Text("Deschide setările") }
                    TextButton(onClick = onDismiss) { Text("Nu acum") }
                }
            }
        }
    }
}

private fun ignoresBattery(ctx: Context): Boolean =
    runCatching { (ctx.getSystemService(Context.POWER_SERVICE) as PowerManager).isIgnoringBatteryOptimizations(ctx.packageName) }.getOrDefault(true)

private fun openBatterySettings(ctx: Context) {
    val tries = listOf(
        Intent(AndroidSettings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS),
        Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS, android.net.Uri.parse("package:" + ctx.packageName)),
    )
    for (i in tries) {
        if (runCatching { ctx.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }.isSuccess) return
    }
    Files.toast(ctx, "Deschide Setări → Aplicații → Book Downloader → Baterie.")
}

