package io.github.realbasescu.bookdownloader.ui

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings as AndroidSettings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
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
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.AutoStories
import androidx.compose.material.icons.outlined.BatteryAlert
import androidx.compose.material.icons.outlined.Check
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.DeleteOutline
import androidx.compose.material.icons.outlined.DeleteSweep
import androidx.compose.material.icons.outlined.Description
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.Edit
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.Folder
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.MoreVert
import androidx.compose.material.icons.outlined.MoveToInbox
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.PhoneAndroid
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Science
import androidx.compose.material.icons.outlined.Share
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Checkbox
import androidx.compose.material3.Switch
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.launch
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.CustomOrgSpec
import io.github.realbasescu.bookdownloader.DState
import io.github.realbasescu.bookdownloader.DownloadItem
import io.github.realbasescu.bookdownloader.DownloadManager
import io.github.realbasescu.bookdownloader.FileNames
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.LibraryEntry
import io.github.realbasescu.bookdownloader.LibraryOrganizer
import io.github.realbasescu.bookdownloader.LibraryStore
import io.github.realbasescu.bookdownloader.Permissions
import io.github.realbasescu.bookdownloader.Settings
import java.util.Locale

private enum class LibFilter(val label: String) {
    ALL("Toate"),
    BOOKS("Cărți"),
    ARTICLES("Articole"),
    BROWSER("Browser"),
    MANUAL("Manual"),
}

@Composable
fun rememberDirectStorageAccess(): Boolean {
    val ctx = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    var granted by remember { mutableStateOf(Permissions.hasDirectStorageAccess(ctx)) }
    DisposableEffect(lifecycleOwner, ctx) {
        val obs = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                val nowGranted = Permissions.hasDirectStorageAccess(ctx)
                if (nowGranted != granted) {
                    granted = nowGranted
                    if (nowGranted) LibraryStore.scanAllFolders()
                }
            }
        }
        lifecycleOwner.lifecycle.addObserver(obs)
        onDispose { lifecycleOwner.lifecycle.removeObserver(obs) }
    }
    return granted
}

@Composable
fun DownloadsScreen() {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    Settings.version.collectAsState().value
    LibraryStore.version.collectAsState().value
    val hasDirectAccess = rememberDirectStorageAccess()

    val items by DownloadManager.items.collectAsState()
    val active by DownloadManager.activeCount.collectAsState()
    val entries by LibraryStore.entries.collectAsState()
    val libBusy by LibraryStore.busy.collectAsState()
    val libStatus by LibraryStore.status.collectAsState()

    var logFor by remember { mutableStateOf<DownloadItem?>(null) }
    var editFor by remember { mutableStateOf<LibraryEntry?>(null) }
    var deleteFor by remember { mutableStateOf<LibraryEntry?>(null) }
    var showOrgDialog by remember { mutableStateOf(false) }
    var showDeviceScan by remember { mutableStateOf(false) }
    var showReceive by remember { mutableStateOf(false) }
    var batteryTip by remember { mutableStateOf(!Settings.askedBattery && !ignoresBattery(ctx)) }
    var browserPermDismissed by remember { mutableStateOf(false) }
    var query by remember { mutableStateOf("") }
    var filter by remember { mutableStateOf(LibFilter.ALL) }

    val treeLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
        if (uri != null) {
            persistBrowserTreeUri(ctx, uri)
            LibraryStore.scanAllFolders { rep ->
                val msg = buildString {
                    if (rep.browserAdded > 0) append("${rep.browserAdded} din browser")
                    if (rep.browserAdded > 0 && rep.manualAdded > 0) append(" · ")
                    if (rep.manualAdded > 0) append("${rep.manualAdded} adăugate manual")
                }
                Files.toast(ctx, if (msg.isNotEmpty()) "Importat: $msg" else "Folder selectat; monitorizarea din browser este activă.")
            }
        }
    }

    LaunchedEffect(Unit) {
        LibraryStore.scanAllFolders()
    }

    val activeOrFailed = remember(items) {
        items.filter { it.state != DState.DONE }
    }

    val filteredEntries = remember(entries, query, filter) {
        val q = query.trim().lowercase(Locale.ROOT)
        entries.filter { e ->
            val passFilter = when (filter) {
                LibFilter.ALL -> true
                LibFilter.BOOKS -> !e.isArticle
                LibFilter.ARTICLES -> e.isArticle
                LibFilter.BROWSER -> e.origin == "browser"
                LibFilter.MANUAL -> e.origin == "manual"
            }
            if (!passFilter) return@filter false
            if (q.isEmpty()) return@filter true
            e.displayTitle().lowercase(Locale.ROOT).contains(q) ||
                e.authorsDisplay().lowercase(Locale.ROOT).contains(q) ||
                e.venue.lowercase(Locale.ROOT).contains(q) ||
                e.currentRelPath.lowercase(Locale.ROOT).contains(q) ||
                e.originLabel().lowercase(Locale.ROOT).contains(q) ||
                e.resolvedFormat().lowercase(Locale.ROOT).contains(q) ||
                (e.year > 0 && e.year.toString().contains(q))
        }
    }

    val orgMode = Settings.libraryOrganization
    val preset = LibraryOrganizer.presetFor(orgMode)
    val bookCount = remember(entries) { entries.count { !it.isArticle } }
    val articleCount = remember(entries) { entries.count { it.isArticle } }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            Row(
                Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 12.dp, bottom = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(Modifier.weight(1f)) {
                    Text("Descărcări", style = MaterialTheme.typography.titleLarge)
                    Text(
                        buildString {
                            if (active > 0) append("$active în curs · ")
                            append("${entries.size} lucrări ($bookCount cărți, $articleCount articole)")
                            if (orgMode != "none") append(" · ${shortPresetLabel(orgMode)}")
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = x.muted,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                FilledTonalButton(onClick = { showReceive = true }, contentPadding = PaddingValues(horizontal = 14.dp)) {
                    Icon(Icons.Outlined.MoveToInbox, null, Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Primește")
                }
                IconButton(
                    onClick = {
                        LibraryStore.scanAllFolders { rep ->
                            if (rep.needsBrowserFolderPermission && Settings.watchBrowserDownloads && Build.VERSION.SDK_INT >= 29) {
                                Files.toast(
                                    ctx,
                                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) "Activează «Acces la toate fișierele» pentru detecția din browser."
                                    else "Alege folderul Download pentru detecția fișierelor din browser.",
                                )
                            } else {
                                val parts = buildList {
                                    if (rep.browserAdded > 0) add("${rep.browserAdded} din browser")
                                    if (rep.manualAdded > 0) add("${rep.manualAdded} adăugate manual")
                                }
                                Files.toast(ctx, if (parts.isEmpty()) "Niciun fișier nou găsit." else "Detectat: " + parts.joinToString(", "))
                            }
                        }
                    },
                    enabled = !libBusy,
                ) {
                    Icon(Icons.Outlined.Refresh, "Scanează folderul")
                }
                if (activeOrFailed.any { it.finished }) {
                    IconButton(onClick = { DownloadManager.clearFinished() }) { Icon(Icons.Outlined.DeleteSweep, "Golește descărcările încheiate") }
                }
            }

            BusyBar(libBusy || active > 0)
            if (libStatus.isNotBlank()) {
                Text(libStatus, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp))
            }

            if (entries.isNotEmpty() || query.isNotEmpty()) {
                SearchField(
                    value = query,
                    onChange = { query = it },
                    placeholder = "Caută în bibliotecă (titlu, autor, revistă, folder…)",
                    onSearch = {},
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                )
            }

            LazyRow(
                Modifier.padding(vertical = 4.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                contentPadding = PaddingValues(horizontal = 16.dp),
            ) {
                items(LibFilter.entries) { f ->
                    FilterChip(
                        selected = filter == f,
                        onClick = { filter = f },
                        label = { Text(f.label) },
                        colors = FilterChipDefaults.filterChipColors(
                            selectedContainerColor = MaterialTheme.colorScheme.primaryContainer,
                            selectedLabelColor = MaterialTheme.colorScheme.onPrimaryContainer,
                        ),
                    )
                }
                item {
                    AssistChip(
                        onClick = { showOrgDialog = true },
                        enabled = !libBusy,
                        label = { Text("Organizare: ${shortPresetLabel(orgMode)}") },
                        leadingIcon = { Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp)) },
                    )
                }
                item {
                    AssistChip(
                        onClick = { showDeviceScan = true },
                        enabled = !libBusy,
                        label = { Text("Scanează telefonul") },
                        leadingIcon = { Icon(Icons.Outlined.PhoneAndroid, null, Modifier.size(18.dp)) },
                    )
                }
                if (orgMode != "none") {
                    item {
                        AssistChip(
                            onClick = {
                                LibraryStore.changeOrganization("none") { rep ->
                                    Files.toast(ctx, "Restabilit la starea inițială (${rep.moved} fișiere).")
                                }
                            },
                            enabled = !libBusy,
                            label = { Text("Revino la inițial") },
                            leadingIcon = { Icon(Icons.Outlined.FolderOpen, null, Modifier.size(18.dp)) },
                        )
                    }
                }
            }

            if (batteryTip && items.isNotEmpty()) {
                BatteryTip(
                    onOpen = { openBatterySettings(ctx); Settings.askedBattery = true; batteryTip = false },
                    onDismiss = { Settings.askedBattery = true; batteryTip = false },
                )
            }

            if (Settings.watchBrowserDownloads && !hasDirectAccess && Build.VERSION.SDK_INT >= 29 && Settings.browserTreeUri.isBlank() && !browserPermDismissed) {
                BrowserFolderTip(
                    onChoose = {
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) Permissions.openAllFilesAccess(ctx)
                        else treeLauncher.launch(null)
                    },
                    onDismiss = { browserPermDismissed = true },
                )
            }

            if (activeOrFailed.isEmpty() && filteredEntries.isEmpty()) {
                EmptyState(
                    Icons.Outlined.Download,
                    if (entries.isEmpty()) "Nicio descărcare încă" else "Niciun rezultat în bibliotecă",
                    if (entries.isEmpty())
                        "Cărțile și articolele descărcate din aplicație, prin browser (inclusiv cu VPN) sau copiate în Download/Book Downloader apar aici."
                    else
                        "Încearcă alt filtru sau șterge căutarea.",
                )
            } else {
                LazyColumn(
                    Modifier.weight(1f),
                    contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    items(activeOrFailed, key = { "dl_" + it.id }) { item ->
                        DownloadCard(item) { logFor = item }
                    }
                    val groupPalette = listOf(x.success, x.warning, Color(0xFF38BDF8), Color(0xFFA78BFA), Color(0xFFF472B6))
                    itemsIndexed(filteredEntries, key = { _, e -> "lib_" + e.id }) { idx, entry ->
                        val curFolder = entry.folderDisplay()
                        val prevFolder = if (idx > 0) filteredEntries[idx - 1].folderDisplay() else null
                        val showGroupHeaders = orgMode != "none" && curFolder != "(rădăcină)"
                        val grpIdx = remember(filteredEntries, idx) {
                            var g = 0
                            for (k in 1..idx) {
                                if (filteredEntries[k].folderDisplay() != filteredEntries[k - 1].folderDisplay()) g++
                            }
                            g
                        }
                        val accent = if (showGroupHeaders) groupPalette[grpIdx % groupPalette.size] else null
                        if (showGroupHeaders && curFolder != prevFolder) {
                            val grpCount = remember(filteredEntries, idx, curFolder) {
                                var c = 0
                                for (k in idx until filteredEntries.size) {
                                    if (filteredEntries[k].folderDisplay() == curFolder) c++ else break
                                }
                                c
                            }
                            Row(
                                Modifier
                                    .fillMaxWidth()
                                    .padding(top = if (idx > 0) 6.dp else 0.dp, bottom = 2.dp, start = 4.dp, end = 4.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                Icon(Icons.Outlined.Folder, null, Modifier.size(16.dp), tint = accent ?: x.warning)
                                Text(curFolder, style = MaterialTheme.typography.labelLarge, color = accent ?: MaterialTheme.colorScheme.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                                Text("$grpCount", style = MaterialTheme.typography.labelSmall, color = x.muted)
                            }
                        }
                        val linkedItem = remember(items, entry.id) {
                            items.firstOrNull { it.libraryEntryId == entry.id || it.resultUri == entry.uri }
                        }
                        LibraryCard(
                            entry = entry,
                            showFolder = orgMode != "none" || curFolder != "(rădăcină)",
                            groupAccent = accent,
                            onEdit = { editFor = entry },
                            onDelete = { deleteFor = entry },
                            onLog = linkedItem?.let { dl -> { logFor = dl } },
                        )
                    }
                }
            }
        }
    }

    if (showOrgDialog) {
        OrganizationPickerDialog(
            currentMode = orgMode,
            onSelect = { mode ->
                showOrgDialog = false
                if (mode != orgMode || mode == "custom") {
                    LibraryStore.changeOrganization(mode) { rep ->
                        val msg = if (mode == "none") {
                            "Starea inițială restabilită (${rep.moved} fișiere)."
                        } else {
                            "Organizat: ${LibraryOrganizer.presetFor(mode).name} (${rep.moved} mutate" +
                                (if (rep.skipped > 0) ", ${rep.skipped} omise)" else ")")
                        }
                        Files.toast(ctx, msg)
                    }
                }
            },
            onDismiss = { showOrgDialog = false },
        )
    }

    if (showReceive) ReceiveDialog(onDismiss = { showReceive = false })
    if (showDeviceScan) {
        DeviceScanDialog(onDismiss = { showDeviceScan = false })
    }

    editFor?.let { entry ->
        EditMetadataDialog(
            entry = entry,
            onSave = { title, authors, year, venue, isArt ->
                editFor = null
                LibraryStore.updateMetadata(entry.id, title, authors, year, venue, isArt) {
                    Files.toast(ctx, "Detalii actualizate.")
                }
            },
            onDismiss = { editFor = null },
        )
    }

    deleteFor?.let { entry ->
        AlertDialog(
            onDismissRequest = { deleteFor = null },
            title = { Text("Ștergi fișierul de pe disc?") },
            text = {
                Text("„${entry.displayTitle()}” (${entry.fileName()}) va fi șters definitiv din ${DownloadManager.FOLDER}.")
            },
            confirmButton = {
                TextButton(onClick = {
                    deleteFor = null
                    LibraryStore.deleteEntry(entry, deleteFileFromDisk = true)
                    Files.toast(ctx, "Fișier șters.")
                }) {
                    Text("Șterge", color = x.danger)
                }
            },
            dismissButton = {
                TextButton(onClick = { deleteFor = null }) { Text("Anulează") }
            },
        )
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

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun LibraryCard(
    entry: LibraryEntry,
    showFolder: Boolean,
    groupAccent: Color? = null,
    onEdit: () -> Unit,
    onDelete: () -> Unit,
    onLog: (() -> Unit)?,
) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    var menu by remember { mutableStateOf(false) }

    Card(
        Modifier.fillMaxWidth().clickable { LibraryStore.openEntry(ctx, entry) },
        border = groupAccent?.let { BorderStroke(1.dp, it.copy(alpha = 0.38f)) },
        colors = CardDefaults.cardColors(
            containerColor = groupAccent?.let { MaterialTheme.colorScheme.surfaceContainerLow } ?: MaterialTheme.colorScheme.surfaceContainerLow,
        ),
    ) {
        Column(Modifier.padding(start = 14.dp, top = 10.dp, end = 4.dp, bottom = 10.dp)) {
            Row(verticalAlignment = Alignment.Top) {
                Icon(
                    if (entry.isArticle) Icons.Outlined.Science else Icons.Outlined.AutoStories,
                    null,
                    Modifier.padding(top = 2.dp, end = 10.dp).size(22.dp),
                    tint = if (entry.isArticle) x.warning else MaterialTheme.colorScheme.primary,
                )
                Column(Modifier.weight(1f)) {
                    Text(entry.displayTitle(), style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    val sub = buildList {
                        val a = if (entry.canonicalAuthor.isNotBlank()) entry.canonicalAuthor else entry.authorsDisplay()
                        if (a.isNotBlank()) add(a)
                        if (entry.year in 1400..2100) add(entry.year.toString())
                        if (entry.venue.isNotBlank()) add(entry.venue)
                    }.joinToString(" · ")
                    if (sub.isNotBlank()) {
                        Text(sub, style = MaterialTheme.typography.bodySmall, color = x.soft, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                    FlowRow(
                        Modifier.padding(top = 6.dp),
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        Tag(entry.typeLabel(), if (entry.isArticle) x.warning else MaterialTheme.colorScheme.primary, strong = true)
                        val fmt = entry.resolvedFormat()
                        if (fmt.isNotEmpty()) Tag(fmt.uppercase(Locale.ROOT), MaterialTheme.colorScheme.secondary)
                        if (entry.editionTag.isNotBlank()) Tag(entry.editionTag, MaterialTheme.colorScheme.tertiary, strong = true)
                        Tag(
                            entry.originLabel(),
                            when (entry.origin) {
                                "browser" -> x.success
                                "manual" -> MaterialTheme.colorScheme.tertiary
                                else -> x.muted
                            },
                        )
                        if (showFolder) Tag(entry.folderDisplay(), groupAccent ?: x.soft)
                        if (entry.fileSize > 0) Tag(Fmt.size(entry.fileSize), x.muted)
                    }
                }
                Box {
                    IconButton(onClick = { menu = true }) { Icon(Icons.Outlined.MoreVert, "Mai mult") }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                        DropdownMenuItem(
                            text = { Text("Editează detalii") },
                            onClick = { menu = false; onEdit() },
                            leadingIcon = { Icon(Icons.Outlined.Edit, null) },
                        )
                        if (onLog != null) {
                            DropdownMenuItem(
                                text = { Text("Jurnal descărcare") },
                                onClick = { menu = false; onLog() },
                                leadingIcon = { Icon(Icons.Outlined.Description, null) },
                            )
                        }
                        if (entry.browserUrl.isNotBlank()) {
                            DropdownMenuItem(
                                text = { Text("Deschide link original") },
                                onClick = { menu = false; Files.openUrl(ctx, entry.browserUrl) },
                                leadingIcon = { Icon(Icons.Outlined.OpenInBrowser, null) },
                            )
                        }
                        DropdownMenuItem(
                            text = { Text("Scoate din listă") },
                            onClick = { menu = false; LibraryStore.deleteEntry(entry, deleteFileFromDisk = false) },
                            leadingIcon = { Icon(Icons.Outlined.DeleteSweep, null) },
                        )
                        DropdownMenuItem(
                            text = { Text("Șterge de pe disc", color = x.danger) },
                            onClick = { menu = false; onDelete() },
                            leadingIcon = { Icon(Icons.Outlined.DeleteOutline, null, tint = x.danger) },
                        )
                    }
                }
            }
            Row(Modifier.padding(top = 8.dp, end = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilledTonalButton(onClick = { LibraryStore.openEntry(ctx, entry) }) { Text("Deschide") }
                OutlinedButton(onClick = { LibraryStore.shareEntry(ctx, entry) }) {
                    Icon(Icons.Outlined.Share, null, Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("Trimite")
                }
            }
        }
    }
}

@Composable
private fun DownloadCard(item: DownloadItem, onLog: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    item.rev.collectAsState().value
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
                    val ext = FileNames.ext(item.name).uppercase(Locale.ROOT)
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(top = 2.dp)) {
                        if (ext.isNotEmpty()) Tag(ext, MaterialTheme.colorScheme.secondary)
                        Text(
                            item.stateText, style = MaterialTheme.typography.bodySmall, maxLines = 3, overflow = TextOverflow.Ellipsis,
                            color = when { failed -> x.danger; done -> x.success; else -> x.soft },
                        )
                    }
                    val p = item.progressText
                    if (p.isNotEmpty()) Text(p, style = MaterialTheme.typography.bodySmall, color = x.muted)
                }
                Box {
                    IconButton(onClick = { menu = true }) { Icon(Icons.Outlined.MoreVert, "Mai mult") }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                        DropdownMenuItem(text = { Text("Jurnal") }, onClick = { menu = false; onLog() }, leadingIcon = { Icon(Icons.Outlined.Description, null) })
                        item.browserFallback?.let { url ->
                            DropdownMenuItem(
                                text = { Text("Deschide în browser") },
                                onClick = {
                                    menu = false
                                    item.meta?.let { m ->
                                        io.github.realbasescu.bookdownloader.BrowserTrack.trackSearch(m.displayTitle(), m.authorsDisplay(), url)
                                    }
                                    Files.openUrl(ctx, url)
                                },
                                leadingIcon = { Icon(Icons.Outlined.OpenInBrowser, null) },
                            )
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
                        OutlinedButton(onClick = {
                            item.meta?.let { m ->
                                io.github.realbasescu.bookdownloader.BrowserTrack.trackSearch(m.displayTitle(), m.authorsDisplay(), url)
                            }
                            Files.openUrl(ctx, url)
                        }) {
                            Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Browser")
                        }
                    }
                }
            }
        }
    }
}

@Composable
fun OrganizationPickerDialog(
    currentMode: String,
    onSelect: (String) -> Unit,
    onDismiss: () -> Unit,
) {
    val x = LocalExtra.current
    var picked by remember(currentMode) { mutableStateOf(currentMode) }
    var showCustom by remember { mutableStateOf(false) }

    if (showCustom) {
        val seed = remember(picked, Settings.libraryCustomSpec) {
            if (picked == "custom" || Settings.libraryCustomSpec.isNotBlank()) CustomOrgSpec.parse(Settings.libraryCustomSpec)
            else CustomOrgSpec.fromPreset(picked)
        }
        CustomOrganizationDialog(
            initial = seed,
            onSave = { spec ->
                Settings.libraryCustomSpec = spec.toJsonString()
                showCustom = false
                onSelect("custom")
            },
            onDismiss = { showCustom = false },
        )
        return
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Organizare bibliotecă personală") },
        text = {
            Column(Modifier.heightIn(max = 460.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    "Poți schimba modul oricând, personaliza complet regulile sau reveni la starea inițială; aplicația mută fișierele în siguranță.",
                    style = MaterialTheme.typography.bodySmall,
                    color = x.soft,
                )
                OutlinedButton(onClick = { showCustom = true }, modifier = Modifier.fillMaxWidth()) {
                    Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(if (picked == "custom") "Editează organizarea personalizată…" else "Personalizează organizarea…")
                }
                LibraryOrganizer.PRESETS.forEach { p ->
                    val sel = p.key == picked
                    Card(
                        modifier = Modifier.fillMaxWidth().animateContentSize().clickable { picked = p.key },
                        border = if (sel) BorderStroke(1.5.dp, MaterialTheme.colorScheme.primary) else null,
                        colors = CardDefaults.cardColors(
                            containerColor = if (sel) MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.35f)
                            else MaterialTheme.colorScheme.surfaceContainerLow,
                        ),
                    ) {
                        Column(Modifier.padding(10.dp)) {
                            Row(verticalAlignment = Alignment.Top) {
                                RadioButton(selected = sel, onClick = { picked = p.key })
                                Column(Modifier.weight(1f).padding(start = 4.dp)) {
                                    Text(p.name, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                                    Text(p.description, style = MaterialTheme.typography.bodySmall, color = x.soft)
                                }
                            }
                            OrgPresetDiagram(p.key, sel)
                        }
                    }
                }
            }
        },
        confirmButton = {
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                TextButton(onClick = { showCustom = true }) { Text("Personalizează…") }
                TextButton(onClick = { onSelect(picked) }) {
                    Icon(Icons.Outlined.Check, null, Modifier.size(18.dp))
                    Spacer(Modifier.width(4.dp))
                    Text(if (picked == "none") "Revino la inițial" else "Aplică")
                }
            }
        },
        dismissButton = {
            Row {
                if (currentMode != "none") {
                    TextButton(onClick = { onSelect("none") }) { Text("Inițial") }
                }
                TextButton(onClick = onDismiss) { Text("Anulează") }
            }
        },
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun CustomOrganizationDialog(
    initial: CustomOrgSpec,
    onSave: (CustomOrgSpec) -> Unit,
    onDismiss: () -> Unit,
) {
    val x = LocalExtra.current
    val levelOpts = listOf("(niciunul)" to "", "{Tip}" to "{Tip}", "{Autor}" to "{Autor}", "{Initiala}" to "{Initiala}", "{Deceniu}" to "{Deceniu}", "{An}" to "{An}", "{Format}" to "{Format}", "{Limba}" to "{Limba}")
    var lvl1 by remember { mutableStateOf(initial.folderLevels.getOrNull(0) ?: "") }
    var lvl2 by remember { mutableStateOf(initial.folderLevels.getOrNull(1) ?: "") }
    var lvl3 by remember { mutableStateOf(initial.folderLevels.getOrNull(2) ?: "") }
    var bookTpl by remember { mutableStateOf(initial.bookFileTemplate) }
    var artTpl by remember { mutableStateOf(initial.articleFileTemplate) }
    var sepArt by remember { mutableStateOf(initial.separateArticleTemplate) }
    var aStyle by remember { mutableStateOf(initial.authorStyle) }
    var autoEd by remember { mutableStateOf(initial.includeAutoEdition) }
    var noDia by remember { mutableStateOf(initial.stripDiacritics) }
    var under by remember { mutableStateOf(initial.spacesAsUnderscores) }

    val spec = remember(lvl1, lvl2, lvl3, bookTpl, artTpl, sepArt, aStyle, autoEd, noDia, under) {
        CustomOrgSpec(
            folderLevels = listOf(lvl1, lvl2, lvl3).filter { it.isNotBlank() },
            bookFileTemplate = bookTpl,
            articleFileTemplate = artTpl,
            separateArticleTemplate = sepArt,
            authorStyle = aStyle,
            includeAutoEdition = autoEd,
            stripDiacritics = noDia,
            spacesAsUnderscores = under,
        )
    }
    val sampleBook = remember {
        LibraryEntry(title = "Ora 25", authors = mutableListOf("Constantin Virgil Gheorghiu"), canonicalAuthor = "Gheorghiu, Constantin Virgil", year = 1991, format = "pdf", editionTag = "var. 2.5 MB", currentRelPath = "ora25.pdf")
    }
    val sampleArt = remember {
        LibraryEntry(title = "Symbolism of the Centre", authors = mutableListOf("Mircea Eliade"), year = 1952, isArticle = true, venue = "Eranos", format = "pdf", currentRelPath = "sym.pdf")
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Organizare personalizată") },
        text = {
            Column(Modifier.heightIn(max = 460.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Niveluri de foldere", style = MaterialTheme.typography.titleSmall)
                DropChip("Nivel 1", levelOpts, lvl1) { lvl1 = it }
                DropChip("Nivel 2", levelOpts, lvl2) { lvl2 = it }
                DropChip("Nivel 3", levelOpts, lvl3) { lvl3 = it }
                OutlinedTextField(value = bookTpl, onValueChange = { bookTpl = it }, label = { Text("Șablon fișier cărți") }, modifier = Modifier.fillMaxWidth())
                FlowRow(horizontalArrangement = Arrangement.spacedBy(4.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    listOf("{Autor}", "{Titlu}", "({An})", "{Editie}", "[{TipSingular}]", "[{Format}]").forEach { tk ->
                        AssistChip(onClick = { bookTpl = (bookTpl.trimEnd() + " " + tk).trim() }, label = { Text("+$tk", style = MaterialTheme.typography.labelSmall) })
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = sepArt, onCheckedChange = { sepArt = it })
                    Text("Șablon separat articole", style = MaterialTheme.typography.bodySmall)
                }
                if (sepArt) {
                    OutlinedTextField(value = artTpl, onValueChange = { artTpl = it }, label = { Text("Șablon fișier articole") }, modifier = Modifier.fillMaxWidth())
                }
                DropChip("Autor", listOf("Nume, Prenume" to 0, "Prenume Nume" to 1, "Nume, I." to 2), aStyle) { aStyle = it }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = autoEd, onCheckedChange = { autoEd = it })
                    Text("Diferențiază edițiile multiple", style = MaterialTheme.typography.bodySmall)
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = noDia, onCheckedChange = { noDia = it })
                    Text("Fără diacritice", style = MaterialTheme.typography.bodySmall)
                    Spacer(Modifier.width(8.dp))
                    Checkbox(checked = under, onCheckedChange = { under = it })
                    Text("Spații → _", style = MaterialTheme.typography.bodySmall)
                }
                HorizontalDivider()
                Text("Exemplu rezultat:", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary)
                Text(spec.evaluate(sampleBook), style = MaterialTheme.typography.labelSmall, fontFamily = FontFamily.Monospace, color = x.soft)
                Text(spec.evaluate(sampleArt), style = MaterialTheme.typography.labelSmall, fontFamily = FontFamily.Monospace, color = x.soft)
            }
        },
        confirmButton = { TextButton(onClick = { onSave(spec) }) { Text("Salvează și aplică") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Anulează") } },
    )
}

@OptIn(androidx.compose.material3.ExperimentalMaterial3Api::class)
@Composable
private fun EditMetadataDialog(
    entry: LibraryEntry,
    onSave: (title: String, authors: String, year: Int, venue: String, isArticle: Boolean) -> Unit,
    onDismiss: () -> Unit,
) {
    var title by remember(entry.id) { mutableStateOf(entry.displayTitle()) }
    var authors by remember(entry.id) { mutableStateOf(entry.authorsDisplay()) }
    var yearStr by remember(entry.id) { mutableStateOf(if (entry.year > 0) entry.year.toString() else "") }
    var venue by remember(entry.id) { mutableStateOf(entry.venue) }
    var isArt by remember(entry.id) { mutableStateOf(entry.isArticle) }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Editează detaliile lucrării") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    SegmentedButton(
                        selected = !isArt,
                        onClick = { isArt = false },
                        shape = SegmentedButtonDefaults.itemShape(0, 2),
                        label = { Text("Carte") },
                    )
                    SegmentedButton(
                        selected = isArt,
                        onClick = { isArt = true },
                        shape = SegmentedButtonDefaults.itemShape(1, 2),
                        label = { Text("Articol") },
                    )
                }
                OutlinedTextField(value = title, onValueChange = { title = it }, label = { Text("Titlu") }, singleLine = false, maxLines = 3, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(value = authors, onValueChange = { authors = it }, label = { Text("Autori (despărțiți cu ; sau and)") }, singleLine = false, maxLines = 2, modifier = Modifier.fillMaxWidth())
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(value = yearStr, onValueChange = { yearStr = it.filter(Char::isDigit).take(4) }, label = { Text("An") }, singleLine = true, modifier = Modifier.weight(0.35f))
                    OutlinedTextField(value = venue, onValueChange = { venue = it }, label = { Text(if (isArt) "Revistă" else "Editură") }, singleLine = true, modifier = Modifier.weight(0.65f))
                }
            }
        },
        confirmButton = {
            TextButton(onClick = { onSave(title, authors, yearStr.toIntOrNull() ?: 0, venue, isArt) }) { Text("Salvează") }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Anulează") }
        },
    )
}

@Composable
private fun BrowserFolderTip(onChoose: () -> Unit, onDismiss: () -> Unit) {
    val allFiles = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R
    Card(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
    ) {
        Row(Modifier.padding(12.dp), verticalAlignment = Alignment.Top) {
            Icon(Icons.Outlined.FolderOpen, null, Modifier.padding(end = 10.dp, top = 2.dp))
            Column(Modifier.weight(1f)) {
                Text("Detectează descărcările din browser", style = MaterialTheme.typography.titleSmall)
                Text(
                    if (allFiles) "Activează o singură dată «Acces la toate fișierele» ca aplicația să citească direct folderul Download al browserului (și subfolderele Browser / DuckDuckGo), fără să mai creezi un dosar separat."
                    else "Acordă acces o singură dată la folderul Download ca aplicația să preia automat cărțile descărcate în Chrome (inclusiv cu VPN).",
                    style = MaterialTheme.typography.bodySmall,
                )
                Row(Modifier.padding(top = 4.dp)) {
                    TextButton(onClick = onChoose) {
                        Text(if (allFiles) "Activează accesul la Download" else "Alege folderul Download")
                    }
                    TextButton(onClick = onDismiss) { Text("Mai târziu") }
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

fun persistBrowserTreeUri(ctx: Context, uri: Uri?) {
    if (uri == null) return
    val flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
    runCatching { ctx.contentResolver.takePersistableUriPermission(uri, flags) }
        .onFailure {
            runCatching { ctx.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        }
    Settings.browserTreeUri = uri.toString()
}

fun shortPresetLabel(mode: String): String = when (mode) {
    "flat_named" -> "După nume"
    "by_type" -> "Cărți / Articole"
    "by_author" -> "Pe autori"
    "by_type_author" -> "Tip → Autor"
    "by_author_type" -> "Autor → Tip"
    "by_letter_author" -> "A–Z → Autor"
    "by_type_year" -> "Tip → Deceniu"
    "by_format" -> "După format"
    "custom" -> "Personalizat"
    else -> "Neorganizat"
}

private data class OrgVisualNode(
    val depth: Int,
    val isFolder: Boolean,
    val label: String,
    val ext: String = "",
    val isArticle: Boolean = false,
)

@Composable
fun OrgPresetDiagram(modeKey: String, selected: Boolean) {
    val x = LocalExtra.current
    val nodes = remember(modeKey) {
        when (modeKey) {
            "none" -> listOf(
                OrgVisualNode(0, false, "Mircea Eliade - Sacrul si profanul (1957)", "EPUB", false),
                OrgVisualNode(0, false, "Eliade - Symbolism of the Centre (1952)", "PDF", true),
            )
            "flat_named" -> listOf(
                OrgVisualNode(0, false, "Eliade, Mircea - Sacrul și… [Carte]", "EPUB", false),
                OrgVisualNode(0, false, "Eliade, Mircea - Symbolism… [Articol]", "PDF", true),
            )
            "by_type" -> listOf(
                OrgVisualNode(0, true, "Cărți"),
                OrgVisualNode(1, false, "Eliade, Mircea - Sacrul și profanul", "EPUB", false),
                OrgVisualNode(0, true, "Articole"),
                OrgVisualNode(1, false, "Eliade, Mircea - Symbolism… — Eranos", "PDF", true),
            )
            "by_author" -> listOf(
                OrgVisualNode(0, true, "Eliade, Mircea"),
                OrgVisualNode(1, false, "Sacrul și profanul [Carte]", "EPUB", false),
                OrgVisualNode(1, false, "Symbolism… [Articol · Eranos]", "PDF", true),
            )
            "by_type_author" -> listOf(
                OrgVisualNode(0, true, "Cărți"),
                OrgVisualNode(1, true, "Eliade, Mircea"),
                OrgVisualNode(2, false, "Sacrul și profanul (1957)", "EPUB", false),
                OrgVisualNode(0, true, "Articole"),
                OrgVisualNode(1, true, "Eliade, Mircea"),
                OrgVisualNode(2, false, "Symbolism of the Centre", "PDF", true),
            )
            "by_author_type" -> listOf(
                OrgVisualNode(0, true, "Eliade, Mircea"),
                OrgVisualNode(1, true, "Cărți"),
                OrgVisualNode(2, false, "Sacrul și profanul (1957)", "EPUB", false),
                OrgVisualNode(1, true, "Articole"),
                OrgVisualNode(2, false, "Symbolism of the Centre", "PDF", true),
            )
            "by_letter_author" -> listOf(
                OrgVisualNode(0, true, "E"),
                OrgVisualNode(1, true, "Eliade, Mircea"),
                OrgVisualNode(2, false, "Sacrul și profanul [Carte]", "EPUB", false),
                OrgVisualNode(2, false, "Symbolism… [Articol]", "PDF", true),
            )
            "by_type_year" -> listOf(
                OrgVisualNode(0, true, "Cărți"),
                OrgVisualNode(1, true, "1950–1959"),
                OrgVisualNode(2, false, "1957 - Eliade - Sacrul și profanul", "EPUB", false),
            )
            "by_format" -> listOf(
                OrgVisualNode(0, true, "EPUB"),
                OrgVisualNode(1, false, "Eliade, Mircea - Sacrul… [Carte]", "EPUB", false),
                OrgVisualNode(0, true, "PDF"),
                OrgVisualNode(1, false, "Eliade, Mircea - Symbolism… [Articol]", "PDF", true),
            )
            else -> emptyList()
        }
    }
    Column(
        Modifier
            .fillMaxWidth()
            .padding(top = 8.dp)
            .background(MaterialTheme.colorScheme.surfaceContainerLowest, RoundedCornerShape(8.dp))
            .border(1.dp, if (selected) MaterialTheme.colorScheme.primary.copy(alpha = 0.45f) else MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.45f), RoundedCornerShape(8.dp))
            .padding(horizontal = 10.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        nodes.forEach { n ->
            Row(
                Modifier.padding(start = (n.depth * 14).dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                if (n.depth > 0) {
                    Text("└", style = MaterialTheme.typography.labelSmall, color = x.muted)
                }
                if (n.isFolder) {
                    Icon(Icons.Outlined.Folder, null, Modifier.size(14.dp), tint = x.warning)
                    Text(n.label, style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                } else {
                    Tag(n.ext, if (n.isArticle) x.danger else x.success, strong = true)
                    Text(n.label, style = MaterialTheme.typography.labelSmall, color = x.soft, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
}

@Composable
fun DeviceScanDialog(onDismiss: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    val scope = rememberCoroutineScope()
    var scanning by remember { mutableStateOf(true) }
    var scanFilesCount by remember { mutableStateOf(0) }
    var scanHitsCount by remember { mutableStateOf(0) }
    var scanCurFolder by remember { mutableStateOf("Download") }
    var includeFiltered by remember { mutableStateOf(false) }
    var moveFiles by remember { mutableStateOf(false) }
    var candidates by remember { mutableStateOf<List<LibraryStore.DeviceScanCandidate>>(emptyList()) }
    var rev by remember { mutableStateOf(0) }
    val hasDirectAccess = rememberDirectStorageAccess()

    LaunchedEffect(includeFiltered, hasDirectAccess) {
        scanning = true
        scanFilesCount = 0
        scanHitsCount = 0
        scanCurFolder = "Download"
        candidates = LibraryStore.scanDeviceForBooks(ctx, includeFiltered) { sc, fnd, dir ->
            scanFilesCount = sc
            scanHitsCount = fnd
            scanCurFolder = dir
        }
        scanning = false
        rev++
    }

    val selectedCount = remember(candidates, rev) { candidates.count { it.checked } }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Cărți și articole din telefon") },
        text = {
            Column(Modifier.heightIn(max = 460.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    "Se filtrează documentele administrative (facturi, adeverințe, fișiere prea mici). Deciziile se păstrează între actualizări.",
                    style = MaterialTheme.typography.bodySmall,
                    color = x.soft,
                )
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                    Checkbox(checked = includeFiltered, onCheckedChange = { includeFiltered = it })
                    Text("Arată și excluse", style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f))
                    TextButton(
                        onClick = {
                            candidates.forEach {
                                if (it.likelyBook && !it.isExactDuplicate && it.previousDecision != "ignore" && it.previousDecision != "imported") {
                                    it.checked = true
                                    LibraryStore.DeviceScanMemory.set(ctx, it, "keep")
                                }
                            }
                            rev++
                        },
                        enabled = !scanning && candidates.isNotEmpty(),
                    ) { Text("Bifează noi") }
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && !hasDirectAccess) {
                    Card(
                        Modifier.fillMaxWidth(),
                        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.secondaryContainer),
                    ) {
                        Row(Modifier.padding(10.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text(
                                "Pentru a găsi cărțile descărcate în Chrome sau salvate în telefon, activează accesul la toate fișierele.",
                                style = MaterialTheme.typography.bodySmall,
                                modifier = Modifier.weight(1f),
                            )
                            TextButton(onClick = { Permissions.openAllFilesAccess(ctx) }) {
                                Text("Activează")
                            }
                        }
                    }
                }
                if (scanning) {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(
                            "Scanez memoria telefonului… $scanFilesCount fișiere verificate · $scanHitsCount cărți/articole găsite",
                            style = MaterialTheme.typography.bodySmall,
                            fontWeight = FontWeight.Medium,
                        )
                        LinearProgressIndicator(Modifier.fillMaxWidth())
                        Text(
                            "Folder curent: $scanCurFolder",
                            style = MaterialTheme.typography.labelSmall,
                            color = x.muted,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                } else if (candidates.isEmpty()) {
                    Text(
                        if (hasDirectAccess) "Nicio carte/articol nou găsit în telefon."
                        else "Nicio carte/articol nou găsit în Download. (Pentru acces complet pe Android 11+, activează «Acces la toate fișierele».)",
                        style = MaterialTheme.typography.bodySmall,
                        color = x.muted,
                    )
                } else {
                    Column(Modifier.weight(1f, fill = false).heightIn(max = 260.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        candidates.forEach { c ->
                            Row(
                                Modifier
                                    .fillMaxWidth()
                                    .clickable(enabled = !c.isExactDuplicate) {
                                        c.checked = !c.checked
                                        LibraryStore.DeviceScanMemory.set(ctx, c, if (c.checked) "keep" else "ignore")
                                        rev++
                                    }
                                    .padding(vertical = 4.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Checkbox(
                                    checked = c.checked,
                                    enabled = !c.isExactDuplicate,
                                    onCheckedChange = { v ->
                                        if (!c.isExactDuplicate) {
                                            c.checked = v
                                            LibraryStore.DeviceScanMemory.set(ctx, c, if (v) "keep" else "ignore")
                                            rev++
                                        }
                                    },
                                )
                                Column(Modifier.weight(1f)) {
                                    Text(c.meta.title.ifBlank { c.fileName }, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                                        Tag(c.format.uppercase(Locale.ROOT), MaterialTheme.colorScheme.secondary)
                                        if (c.isExactDuplicate) Tag("Dublură exactă", x.muted)
                                        else Text("${c.folder} · ${Fmt.size(c.fileSize)}", style = MaterialTheme.typography.labelSmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    }
                                }
                                IconButton(onClick = {
                                    val tmpEntry = LibraryEntry(uri = c.uriStr, format = c.format, currentRelPath = c.fileName)
                                    LibraryStore.openEntry(ctx, tmpEntry)
                                }) {
                                    Icon(Icons.Outlined.OpenInBrowser, "Deschide", Modifier.size(18.dp))
                                }
                            }
                        }
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Switch(checked = moveFiles, onCheckedChange = { moveFiles = it })
                    Spacer(Modifier.width(8.dp))
                    Text(if (moveFiles) "Mută în bibliotecă (șterge originalul)" else "Copiază în bibliotecă", style = MaterialTheme.typography.bodySmall)
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = {
                    val chosen = candidates.filter { it.checked }
                    scope.launch {
                        val (n, skippedDups) = LibraryStore.importDeviceCandidates(ctx, chosen, moveFiles)
                        val msg = when {
                            n > 0 && skippedDups > 0 -> "Importate $n lucrări ($skippedDups dubluri exacte omise)."
                            n > 0 -> "Importate $n lucrări în bibliotecă."
                            skippedDups > 0 -> "Nimic nou ($skippedDups dubluri exacte omise)."
                            else -> "Nimic importat."
                        }
                        Files.toast(ctx, msg)
                        onDismiss()
                    }
                },
                enabled = !scanning && selectedCount > 0,
            ) { Text("Importă ($selectedCount)") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Închide") } },
    )
}

private fun ignoresBattery(ctx: Context): Boolean =
    runCatching { (ctx.getSystemService(Context.POWER_SERVICE) as PowerManager).isIgnoringBatteryOptimizations(ctx.packageName) }.getOrDefault(true)

private fun openBatterySettings(ctx: Context) {
    val tries = listOf(
        Intent(AndroidSettings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS),
        Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + ctx.packageName)),
    )
    for (i in tries) {
        if (runCatching { ctx.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }.isSuccess) return
    }
    Files.toast(ctx, "Deschide Setări → Aplicații → Book Downloader → Baterie.")
}
