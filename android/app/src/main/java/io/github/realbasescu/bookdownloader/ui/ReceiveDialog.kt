package io.github.realbasescu.bookdownloader.ui

import android.bluetooth.BluetoothAdapter
import android.content.Intent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Bluetooth
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.Wifi
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.PhoneReceiver
import kotlinx.coroutines.delay

/** „Primește”: cât e deschisă fereastra, telefonul poate fi găsit de Book Downloader de pe calculator. */
@Composable
fun ReceiveDialog(onDismiss: () -> Unit) {
    val ctx = LocalContext.current
    val view = LocalView.current
    val x = LocalExtra.current
    val st by PhoneReceiver.state.collectAsStateWithLifecycle()

    DisposableEffect(Unit) {
        PhoneReceiver.start(ctx)
        view.keepScreenOn = true
        onDispose { view.keepScreenOn = false; PhoneReceiver.stop() }
    }
    // telefonul se poate conecta la Wi-Fi cât fereastra e deschisă
    LaunchedEffect(Unit) { while (true) { delay(2000); PhoneReceiver.refreshAddresses() } }

    // întrebarea sistemului „Permiți ca telefonul să fie vizibil?” pornește la nevoie și Bluetooth
    val visible = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { PhoneReceiver.startBluetooth() }
    val askVisible = {
        try { visible.launch(Intent(BluetoothAdapter.ACTION_REQUEST_DISCOVERABLE).putExtra(BluetoothAdapter.EXTRA_DISCOVERABLE_DURATION, 300)) }
        catch (_: Exception) { Files.toast(ctx, "Pornește Bluetooth din setările telefonului, apoi deschide din nou „Primește”.") }
    }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { r ->
        if (r.values.all { it }) askVisible() else Files.toast(ctx, "Fără permisiunea pentru dispozitive din apropiere, primirea merge doar prin Wi-Fi.")
    }
    val hasBluetooth = remember { PhoneReceiver.bluetoothAdapter(ctx) != null }

    AlertDialog(
        // o atingere alături nu trebuie să oprească un transfer
        properties = DialogProperties(dismissOnClickOutside = false, dismissOnBackPress = !st.busy),
        onDismissRequest = onDismiss,
        title = { Text(if (st.code.isNotEmpty()) "E același cod?" else if (st.busy) "Primesc…" else "Primește de pe calculator") },
        text = {
            Column(Modifier.heightIn(max = 460.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                when {
                    st.code.isNotEmpty() -> {
                        Text("„${st.peer}” vrea să trimită " + (if (st.count == 1) "o lucrare" else "${st.count} lucrări") + " (${Fmt.size(st.total)}). Pe calculator trebuie să apară același cod:")
                        Text(st.code, fontSize = 44.sp, fontWeight = FontWeight.Bold, letterSpacing = 6.sp, color = MaterialTheme.colorScheme.primary, modifier = Modifier.align(Alignment.CenterHorizontally))
                        Text("Codul se cere doar prima dată.", style = MaterialTheme.typography.bodySmall, color = x.muted)
                    }
                    st.busy -> {
                        Text("De pe „${st.peer}”, prin ${st.channel}" + if (st.count > 1) "  ·  ${st.index + 1} din ${st.count}" else "", style = MaterialTheme.typography.bodyMedium, color = x.soft)
                        if (st.file.isNotEmpty()) Text(st.file, fontWeight = FontWeight.SemiBold, maxLines = 3, overflow = TextOverflow.Ellipsis)
                        if (st.total > 0 && st.got > 0) {
                            LinearProgressIndicator(progress = { (st.got.toFloat() / st.total).coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                            Text("${Fmt.size(st.got)} din ${Fmt.size(st.total)}", style = MaterialTheme.typography.bodySmall, color = x.muted)
                        } else LinearProgressIndicator(Modifier.fillMaxWidth())
                    }
                    else -> {
                        Text("Pe calculator, în Book Downloader: click dreapta pe o lucrare din Descărcări → Trimite → „Pe telefon”.", style = MaterialTheme.typography.bodyMedium, color = x.soft)
                        Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHighest)) {
                            Column(Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                Text(st.name, style = MaterialTheme.typography.titleMedium)
                                Way(Icons.Outlined.Wifi, st.addresses.isNotEmpty(),
                                    if (st.addresses.isNotEmpty()) "Aștept prin Wi-Fi  ·  adresa " + st.addresses.joinToString(" sau ")
                                    else "Fără Wi-Fi. Conectează telefonul la aceeași rețea cu calculatorul" + if (hasBluetooth) " sau folosește Bluetooth." else ".")
                                if (hasBluetooth) {
                                    Way(Icons.Outlined.Bluetooth, st.bluetooth, if (st.bluetooth) "Aștept prin Bluetooth" else "Bluetooth: pentru când nu e nicio rețea")
                                    TextButton(
                                        onClick = { if (PhoneReceiver.canUseBluetooth(ctx)) askVisible() else permission.launch(PhoneReceiver.bluetoothPermissions()) },
                                        modifier = Modifier.padding(start = 22.dp),
                                    ) { Text(if (st.bluetooth) "Calculatorul nu îl găsește? Fă-l vizibil" else "Primește și prin Bluetooth") }
                                }
                            }
                        }
                        LinearProgressIndicator(Modifier.fillMaxWidth(), trackColor = MaterialTheme.colorScheme.surfaceContainerHighest)
                    }
                }
                if (!st.busy && st.message.isNotEmpty())
                    Text(st.message, color = if (st.error) x.warning else x.success, style = MaterialTheme.typography.bodyMedium)
                st.received.take(20).forEach { r ->
                    Row(verticalAlignment = Alignment.Top) {
                        Icon(Icons.Outlined.CheckCircle, null, Modifier.size(18.dp), tint = x.success)
                        Spacer(Modifier.width(8.dp))
                        Text(r.title + if (r.already) "  (era deja în bibliotecă)" else "", style = MaterialTheme.typography.bodySmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        },
        confirmButton = {
            when {
                st.code.isNotEmpty() -> Button(onClick = { PhoneReceiver.answer(true) }) { Text("Da, e același cod") }
                st.busy -> TextButton(onClick = { PhoneReceiver.cancelTransfer() }) { Text("Oprește") }
                else -> TextButton(onClick = onDismiss) { Text("Închide") }
            }
        },
        dismissButton = if (st.code.isNotEmpty()) { { TextButton(onClick = { PhoneReceiver.answer(false) }) { Text("Refuz") } } } else null,
    )
}

@Composable
private fun Way(icon: ImageVector, ready: Boolean, text: String) {
    val x = LocalExtra.current
    Row(verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, null, Modifier.size(20.dp), tint = if (ready) MaterialTheme.colorScheme.primary else x.muted)
        Spacer(Modifier.width(10.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f), color = if (ready) MaterialTheme.colorScheme.onSurface else x.muted)
        if (ready) { Spacer(Modifier.width(8.dp)); Box(Modifier.size(8.dp).background(x.success, CircleShape)) }
    }
}
