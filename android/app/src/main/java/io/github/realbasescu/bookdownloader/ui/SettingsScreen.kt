package io.github.realbasescu.bookdownloader.ui

import android.os.Build
import android.text.format.DateUtils
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Check
import androidx.compose.material.icons.outlined.ExpandLess
import androidx.compose.material.icons.outlined.ExpandMore
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import kotlinx.coroutines.launch
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.BuildConfig
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.LibraryOrganizer
import io.github.realbasescu.bookdownloader.LibraryStore
import io.github.realbasescu.bookdownloader.Mirrors
import io.github.realbasescu.bookdownloader.Permissions
import io.github.realbasescu.bookdownloader.ProviderStats
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.Updater
import io.github.realbasescu.bookdownloader.VectorMap

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SettingsScreen(vm: AppViewModel) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    Settings.version.collectAsState().value
    LibraryStore.version.collectAsState().value
    val hasDirectAccess = rememberDirectStorageAccess()
    val mapCheckScope = rememberCoroutineScope()
    val upd by Updater.status.collectAsState()
    val mirrors by Mirrors.all.collectAsState()
    val lastMirrors by Mirrors.lastUpdate.collectAsState()
    var showMirrors by remember { mutableStateOf(false) }
    var showStats by remember { mutableStateOf(false) }
    var key by remember { mutableStateOf(Settings.openAlexKey) }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp)) {
            Text("Setări", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(top = 12.dp))

            // ---------------------------------------------------------- teme
            SectionTitle("Temă")
            val systemDark = isSystemInDarkTheme()
            FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Palettes.all.forEach { p -> ThemeTile(p.name, p, Settings.theme == p.key) { Settings.theme = p.key } }
                ThemeTile("Automat", Palettes.resolve("auto", systemDark), Settings.theme == "auto") { Settings.theme = "auto" }
            }
            val current = Palettes.all.firstOrNull { it.key == Settings.theme }
            Text(
                current?.description ?: "Urmează tema telefonului: Dark mode noaptea sau când telefonul e pe întunecat, Sci-Hub ziua.",
                style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 8.dp),
            )

            // ---------------------------------------------------------- descărcări
            SectionTitle("Descărcări")
            Group {
                Text("Descărcări simultane: ${Settings.maxParallel}", style = MaterialTheme.typography.bodyLarge)
                Slider(value = Settings.maxParallel.toFloat(), onValueChange = { Settings.maxParallel = it.toInt() }, valueRange = 1f..5f, steps = 3)
                Text("Pe date mobile sau pe telefoane mai vechi, 1–2 e de obicei cel mai rapid.", style = MaterialTheme.typography.bodySmall, color = x.muted)
                HorizontalDivider(Modifier.padding(vertical = 8.dp))
                SwitchRow("Doar pe Wi-Fi", "Descărcările așteaptă o rețea Wi-Fi (nu consumă date mobile).", Settings.wifiOnly) { Settings.wifiOnly = it }
                SwitchRow("Verifică MD5", "Compară fișierul cu suma de control din LibGen; un fișier stricat se ia din altă sursă.", Settings.verifyMd5) { Settings.verifyMd5 = it }
                SwitchRow("Schimbă serverele lente", "Dacă un server merge mult mai încet decât de obicei, trece la altul.", Settings.switchSlow) { Settings.switchSlow = it }
            }
            Text(
                "Fișierele se salvează în " + (if (Build.VERSION.SDK_INT >= 29) "Download/Book Downloader" else "Download/Book Downloader (sau în folderul aplicației dacă nu dai permisiunea de stocare)") + ".",
                style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 6.dp),
            )

            // ---------------------------------------------------------- bibliotecă personală și browser
            SectionTitle("Bibliotecă personală și browser")
            val orgMode = Settings.libraryOrganization
            val curPreset = LibraryOrganizer.presetFor(orgMode)
            var showOrgPicker by remember { mutableStateOf(false) }
            var showDeviceScan by remember { mutableStateOf(false) }
            val treeLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
                if (uri != null) {
                    persistBrowserTreeUri(ctx, uri)
                    LibraryStore.scanAllFolders { rep ->
                        val imported = rep.browserAdded + rep.manualAdded
                        Files.toast(ctx, if (imported > 0) "$imported fișiere preluate în bibliotecă." else "Folderul Download a fost conectat.")
                    }
                }
            }
            Group {
                SwitchRow(
                    "Detectează descărcările din browser",
                    "Monitorizează folderul Download și copiază în bibliotecă lucrările deschise din aplicație (inclusiv cu VPN în browser).",
                    Settings.watchBrowserDownloads,
                ) { Settings.watchBrowserDownloads = it }
                SwitchRow(
                    "Mută fișierul în locul copierii",
                    "Șterge fișierul original din Download-ul browserului după mutare, pentru ordine în telefon.",
                    Settings.moveBrowserDownloads,
                ) { Settings.moveBrowserDownloads = it }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    HorizontalDivider(Modifier.padding(vertical = 8.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f).padding(end = 8.dp)) {
                            Text("Acces direct la folderul Download al browserului", style = MaterialTheme.typography.bodyLarge)
                            Text(
                                when {
                                    hasDirectAccess -> "Activ — citește direct Download și subfolderele browserului, fără dosar separat."
                                    Settings.browserTreeUri.isNotBlank() -> "Subdosar selectat manual. Poți activa «Acces la toate fișierele» pentru întregul folder Download."
                                    else -> "Neactivat — activează «Acces la toate fișierele» ca să nu mai fie nevoie de un dosar separat."
                                },
                                style = MaterialTheme.typography.bodySmall,
                                color = if (hasDirectAccess || Settings.browserTreeUri.isNotBlank()) x.success else x.muted,
                            )
                        }
                        OutlinedButton(onClick = { Permissions.openAllFilesAccess(ctx) }) {
                            Text(if (hasDirectAccess) "Setări" else "Activează")
                        }
                    }
                    if (!hasDirectAccess) {
                        TextButton(
                            onClick = { treeLauncher.launch(null) },
                            modifier = Modifier.padding(top = 2.dp),
                        ) { Text("Sau alege un subdosar…") }
                    }
                } else if (Build.VERSION.SDK_INT == Build.VERSION_CODES.Q && !hasDirectAccess) {
                    HorizontalDivider(Modifier.padding(vertical = 8.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("Acces la folderul Download al browserului", style = MaterialTheme.typography.bodyLarge)
                            Text(
                                if (Settings.browserTreeUri.isNotBlank()) "Folder configurat (acces persistent activ)."
                                else "Neselectat — alege folderul Download pentru import automat din Chrome/browser.",
                                style = MaterialTheme.typography.bodySmall,
                                color = if (Settings.browserTreeUri.isNotBlank()) x.success else x.muted,
                            )
                        }
                        OutlinedButton(onClick = { treeLauncher.launch(null) }) {
                            Text(if (Settings.browserTreeUri.isNotBlank()) "Schimbă" else "Alege")
                        }
                    }
                }
                HorizontalDivider(Modifier.padding(vertical = 8.dp))
                Text("Organizare automată: ${curPreset.name}", style = MaterialTheme.typography.bodyLarge)
                Text(curPreset.description, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 2.dp))
                Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { showOrgPicker = true }) { Text("Alege modul de organizare") }
                    if (orgMode != "none") {
                        TextButton(onClick = {
                            LibraryStore.changeOrganization("none") { rep ->
                                Files.toast(ctx, "Restabilit la starea inițială (${rep.moved} fișiere).")
                            }
                        }) { Text("Revino la inițial") }
                    }
                }
                OutlinedButton(onClick = { showDeviceScan = true }, modifier = Modifier.padding(top = 6.dp)) {
                    Text("Caută cărți și articole în telefon…")
                }
            }
            if (showDeviceScan) {
                DeviceScanDialog(onDismiss = { showDeviceScan = false })
            }
            if (showOrgPicker) {
                OrganizationPickerDialog(
                    currentMode = orgMode,
                    onSelect = { mode ->
                        showOrgPicker = false
                        if (mode != orgMode || mode == "custom") {
                            LibraryStore.changeOrganization(mode) { rep ->
                                Files.toast(
                                    ctx,
                                    if (mode == "none") "Restabilit la starea inițială (${rep.moved} fișiere)."
                                    else "Organizat: ${LibraryOrganizer.presetFor(mode).name} (${rep.moved} mutate).",
                                )
                            }
                        }
                    },
                    onDismiss = { showOrgPicker = false },
                )
            }

            // ---------------------------------------------------------- hartă offline
            SectionTitle("Hartă offline")
            Group {
                VectorMap.changed.collectAsState().value
                val dl by VectorMap.download.collectAsState()
                val has = VectorMap.installed(ctx)
                val tag = VectorMap.installedTag(ctx).removePrefix(VectorMap.TAG_PREFIX)
                var checkingMap by remember { mutableStateOf(false) }
                Text(
                    when {
                        dl.active -> "Se descarcă" + if (dl.total > 0) " (${dl.done * 100 / dl.total}%)…" else "…"
                        has -> "Instalată" + (if (tag.isNotEmpty()) ", date din $tag" else "") + " · ocupă " + String.format(java.util.Locale.forLanguageTag("ro-RO"), "%.0f MB", VectorMap.installedSize(ctx) / 1048576.0)
                        else -> "Nedescărcată (nu vine inclusă în APK; aproximativ 65 MB)."
                    },
                    style = MaterialTheme.typography.bodyLarge,
                )
                Text(
                    "Străzile din localitățile cu librării și clădirile din jurul fiecărei librării (din OpenStreetMap; merge fără internet).",
                    style = MaterialTheme.typography.bodySmall,
                    color = x.muted,
                )
                if (!dl.active) {
                    Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (!has) {
                            Button(onClick = { VectorMap.start(ctx) }) { Text("Descarcă hartă offline") }
                        } else {
                            Button(
                                onClick = {
                                    checkingMap = true
                                    mapCheckScope.launch {
                                        val res = runCatching { VectorMap.find(force = true) }
                                        checkingMap = false
                                        if (res.isFailure) {
                                            Files.toast(ctx, "Nu am putut verifica pe GitHub: ${res.exceptionOrNull()?.message ?: "eroare"}")
                                        } else if (VectorMap.updateAvailable(ctx)) {
                                            Files.toast(ctx, "Descarc noua versiune a hărții offline…")
                                            VectorMap.start(ctx)
                                        } else {
                                            Files.toast(ctx, "Ai deja ultima versiune a hărții offline${if (tag.isNotEmpty()) " ($tag)" else ""}.")
                                        }
                                    }
                                },
                                enabled = !checkingMap,
                            ) { Text(if (checkingMap) "Verific…" else "Actualizează hartă") }
                            OutlinedButton(onClick = { VectorMap.delete(ctx) }) { Text("Șterge harta") }
                        }
                    }
                }
            }

            // ---------------------------------------------------------- actualizări
            SectionTitle("Actualizări")
            Group {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("Versiunea ${BuildConfig.VERSION_NAME}", style = MaterialTheme.typography.bodyLarge)
                        Text(
                            when (val s = upd) {
                                is Updater.Status.Checking -> "Verific pe GitHub…"
                                is Updater.Status.UpToDate -> "Ai cea mai nouă versiune."
                                is Updater.Status.Available -> "Versiunea ${s.info.version} e disponibilă (vezi sus)."
                                is Updater.Status.Downloading -> "Descarc versiunea ${s.info.version}…"
                                is Updater.Status.Installing -> "Instalez versiunea ${s.info.version}…"
                                is Updater.Status.Error -> s.message
                                else -> if (Settings.lastUpdateCheck > 0) "Ultima verificare: " + DateUtils.getRelativeTimeSpanString(Settings.lastUpdateCheck) else "Actualizările vin din GitHub Releases."
                            },
                            style = MaterialTheme.typography.bodySmall, color = if (upd is Updater.Status.Error) x.danger else x.muted,
                        )
                    }
                    OutlinedButton(onClick = { vm.checkUpdates(manual = true) }, enabled = upd !is Updater.Status.Checking) { Text("Verifică") }
                }
                HorizontalDivider(Modifier.padding(vertical = 8.dp))
                if (upd is Updater.Status.Available) {
                    val info = (upd as Updater.Status.Available).info
                    Button(
                        onClick = { Files.openUrl(ctx, info.pageUrl.ifBlank { Updater.RELEASES_PAGE }) },
                        modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp),
                    ) {
                        Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text("Descarcă ${info.version} în browser")
                    }
                }
                SwitchRow("Verifică automat", "La pornire, caută o versiune nouă pe GitHub.", Settings.autoCheckUpdates) { Settings.autoCheckUpdates = it }
                TextButton(onClick = { Files.openUrl(ctx, Updater.RELEASES_PAGE) }, modifier = Modifier.padding(top = 2.dp)) { Text("Toate versiunile pe GitHub") }
            }

            // ---------------------------------------------------------- oglinzi
            SectionTitle("Oglinzi LibGen, Sci-Hub, Anna's Archive")
            Group {
                SwitchRow("Actualizează la pornire", "Citește de pe open-slum.org care oglinzi funcționează acum.", Settings.autoUpdateMirrors) { Settings.autoUpdateMirrors = it }
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 4.dp)) {
                    Text(
                        vm.mirrorsStatus.ifEmpty { if (lastMirrors > 0) "${mirrors.size} oglinzi · actualizat " + DateUtils.getRelativeTimeSpanString(lastMirrors) else "Se folosește lista încorporată." },
                        style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.weight(1f),
                    )
                    OutlinedButton(onClick = { vm.refreshMirrors() }, enabled = !vm.mirrorsBusy) { Text(if (vm.mirrorsBusy) "…" else "Actualizează") }
                }
                if (mirrors.isNotEmpty()) {
                    TextButton(onClick = { showMirrors = !showMirrors }) {
                        Text(if (showMirrors) "Ascunde lista" else "Arată lista (${mirrors.size})")
                        Icon(if (showMirrors) Icons.Outlined.ExpandLess else Icons.Outlined.ExpandMore, null)
                    }
                    if (showMirrors) mirrors.forEach { m ->
                        Row(Modifier.fillMaxWidth().clickable { vm.probe(m.domain) }.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                            Box(Modifier.size(9.dp).clip(CircleShape).background(when (m.status) { "UP" -> x.success; "DOWN" -> x.danger; else -> x.warning }))
                            Column(Modifier.weight(1f).padding(start = 10.dp)) {
                                Text(m.domain, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(listOf(m.service, Mirrors.usedFor(m.domain)).filter { it.isNotEmpty() }.distinct().joinToString(" · "), style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                            Text(vm.probes[m.domain] ?: "testează", style = MaterialTheme.typography.labelSmall, color = if (vm.probes[m.domain] == null) MaterialTheme.colorScheme.primary else x.soft)
                        }
                    }
                }
            }

            // ---------------------------------------------------------- servere învățate
            SectionTitle("Viteza serverelor")
            Group {
                Text("Aplicația ține minte cât de repede merge fiecare server și îl încearcă întâi pe cel mai bun.", style = MaterialTheme.typography.bodySmall, color = x.muted)
                val stats = remember(showStats) { ProviderStats.snapshot() }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(onClick = { showStats = !showStats }) { Text(if (showStats) "Ascunde" else "Arată serverele (${stats.size})") }
                    Spacer(Modifier.weight(1f))
                    TextButton(onClick = { ProviderStats.reset(); showStats = false; Files.toast(ctx, "Statisticile au fost șterse.") }) { Text("Șterge", color = x.danger) }
                }
                if (showStats) stats.take(40).forEach { s ->
                    Row(Modifier.fillMaxWidth().padding(vertical = 3.dp)) {
                        Text(s.host, style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(Fmt.speed(s.speed) + " · ${s.ok}✓ ${s.fail}✗", style = MaterialTheme.typography.bodySmall, color = x.muted)
                    }
                }
            }

            // ---------------------------------------------------------- articole
            SectionTitle("Articole")
            Group {
                Text("Cheie OpenAlex (opțional)", style = MaterialTheme.typography.bodyLarge)
                Text("Fără cheie, OpenAlex permite mai puține căutări pe zi. Cheia e gratuită pe openalex.org.", style = MaterialTheme.typography.bodySmall, color = x.muted)
                OutlinedTextField(
                    value = key, onValueChange = { key = it; Settings.openAlexKey = it }, singleLine = true,
                    modifier = Modifier.fillMaxWidth().padding(top = 6.dp), placeholder = { Text("cheie API") },
                )
            }

            // ---------------------------------------------------------- despre
            SectionTitle("Despre")
            Group {
                Text("Book Downloader ${BuildConfig.VERSION_NAME} pentru Android", style = MaterialTheme.typography.bodyLarge)
                Text(
                    "Caută cărți în LibGen, Memory of the World, Randombook, Anna's Archive, Internet Archive, Gutenberg, Open Library și Wikisource, " +
                        "și articole în Crossref, OpenAlex, CORE și DOAJ. Harta: © contributorii OpenStreetMap (ODbL), Leaflet (BSD-2).",
                    style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 4.dp),
                )
                Text("Android ${Build.VERSION.RELEASE} · ${Build.MANUFACTURER} ${Build.MODEL}", style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 6.dp))
            }
            Spacer(Modifier.height(32.dp))
        }
    }
}

@Composable
private fun Group(content: @Composable () -> Unit) {
    Card(Modifier.fillMaxWidth(), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
        Column(Modifier.padding(14.dp)) { content() }
    }
}

@Composable
private fun SwitchRow(title: String, text: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().clickable { onChange(!checked) }.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text(title, style = MaterialTheme.typography.bodyLarge)
            Text(text, style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.muted)
        }
        Switch(checked = checked, onCheckedChange = onChange)
    }
}

/** Mostră de temă: fundalul, o suprafață și cele două culori de accent. */
@Composable
private fun ThemeTile(label: String, p: Palette, selected: Boolean, onClick: () -> Unit) {
    fun c(v: Long) = Color(0xFF000000 or v)
    val shape = RoundedCornerShape(14.dp)
    Column(
        Modifier.width(96.dp).clip(shape)
            .border(if (selected) BorderStroke(2.dp, MaterialTheme.colorScheme.primary) else BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), shape)
            .clickable(onClick = onClick),
    ) {
        Box(Modifier.fillMaxWidth().height(58.dp).background(c(p.bg)).padding(8.dp)) {
            Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(c(p.surface)).padding(6.dp)) {
                Box(Modifier.fillMaxWidth(0.8f).height(5.dp).clip(CircleShape).background(c(p.text)))
                Spacer(Modifier.height(4.dp))
                Row {
                    Box(Modifier.size(width = 22.dp, height = 8.dp).clip(CircleShape).background(c(p.accent)))
                    Spacer(Modifier.width(4.dp))
                    Box(Modifier.size(width = 14.dp, height = 8.dp).clip(CircleShape).background(c(p.accent2)))
                }
            }
            if (selected) Icon(
                Icons.Outlined.Check, null, tint = c(p.onAccent),
                modifier = Modifier.align(Alignment.BottomEnd).size(18.dp).clip(CircleShape).background(c(p.accent)).padding(2.dp),
            )
        }
        Text(
            label, style = MaterialTheme.typography.labelMedium, fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
            maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(horizontal = 8.dp, vertical = 6.dp),
        )
    }
}
