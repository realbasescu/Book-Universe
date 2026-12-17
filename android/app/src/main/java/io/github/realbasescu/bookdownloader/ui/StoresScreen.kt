package io.github.realbasescu.bookdownloader.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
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
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ExpandLess
import androidx.compose.material.icons.outlined.ExpandMore
import androidx.compose.material.icons.outlined.Map
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Place
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material.icons.outlined.Storefront
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Http
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.StoreCatalog
import io.github.realbasescu.bookdownloader.StoreQuery
import io.github.realbasescu.bookdownloader.StoreResult
import io.github.realbasescu.bookdownloader.StoreStatus

/** Fila Librării: disponibilitatea unei cărți în magazine și harta anticariatelor și librăriilor. */
@Composable
fun ShopsScreen(vm: AppViewModel) {
    var seg by rememberSaveable { mutableStateOf(0) }
    val focus = LocalFocusManager.current
    androidx.compose.runtime.LaunchedEffect(vm.navRequest) { if (vm.navRequest == "shops") { seg = 0; vm.navRequest = null } }
    BackHandler(enabled = seg == 1) { seg = 0 }
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.TopCenter) {
            SingleChoiceSegmentedButtonRow(Modifier.widthIn(max = ContentMaxWidth).fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
                listOf("Disponibilitate", "Hartă").forEachIndexed { i, m ->
                    SegmentedButton(selected = seg == i, onClick = { focus.clearFocus(force = true); seg = i }, shape = SegmentedButtonDefaults.itemShape(i, 2)) { Text(m) }
                }
            }
        }
        Box(Modifier.weight(1f)) {
            if (seg == 0) StoresScreen(vm) { focusStore, priceStores ->
                // „Vezi pe hartă”: locurile magazinelor cu cartea apar cu verde (focus = magazinul ales, priceStores = preț deasupra)
                MapAvail.set(vm.storeResults, vm.lastStoreQuery?.describe() ?: "", focusStore, priceStores)
                seg = 1
            } else MapScreen(vm)
        }
    }
}

private val KINDS = listOf("Tipărită și electronică" to 0, "Doar tipărită" to 1, "Doar electronică" to 2)

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun StoresScreen(vm: AppViewModel, onShowMap: (String?, Set<String>) -> Unit) {
    Settings.version.collectAsState().value
    val ctx = LocalContext.current
    val x = LocalExtra.current
    val focus = LocalFocusManager.current
    var filters by remember { mutableStateOf(false) }
    var detail by remember { mutableStateOf<StoreResult?>(null) }
    var searchExpanded by rememberSaveable { mutableStateOf(true) }
    val kind = Settings.storeKind
    val shown = remember(vm.storeResults, kind) {
        vm.storeResults.map { it.view(kind) }.sortedWith(compareBy<StoreResult> { if (it.status == StoreStatus.PENDING) 9 else it.rank })
    }
    val q = vm.lastStoreQuery
    val activeStoresCount = StoreCatalog.active(Settings.storeCategories, Settings.storeCities, Settings.storeOnline).size
    val hasResultsOrBusy = shown.isNotEmpty() || vm.storeBusy
    val showForm = searchExpanded || !hasResultsOrBusy
    val listState = androidx.compose.foundation.lazy.rememberLazyListState()
    // rezultatele se reordonează pe măsură ce sosesc (disponibile sus): lista rămâne la început cât timp nu a derulat utilizatorul
    androidx.compose.runtime.LaunchedEffect(vm.storeDone, vm.storeBusy) {
        if (!listState.isScrollInProgress && listState.firstVisibleItemIndex <= 2) listState.scrollToItem(0)
    }

    fun runSearch() {
        if (vm.storeTitle.isBlank() && vm.storeAuthor.isBlank()) return
        focus.clearFocus(force = true)
        searchExpanded = false
        vm.searchStores()
    }

    BackHandler(enabled = searchExpanded && hasResultsOrBusy) {
        focus.clearFocus(force = true)
        searchExpanded = false
    }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            if (showForm) {
                SearchField(vm.storeTitle, { vm.storeTitle = it }, placeholder = "Titlul cărții (sau ISBN)", onSearch = { runSearch() },
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp))
                SearchField(vm.storeAuthor, { vm.storeAuthor = it }, placeholder = "Autorul", onSearch = { runSearch() },
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp))
                Spacer(Modifier.height(4.dp))
                ChipRow(StoreQuery.MODES, Settings.storeMode, { Settings.storeMode = it })
                Text(StoreQuery.HINTS[Settings.storeMode] ?: "", style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp))
                LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
                    item {
                        Settings.version.collectAsState().value   // eticheta urmează setările și în LazyRow
                        val t = "Magazine: $activeStoresCount" + if (Settings.storeCities.isEmpty()) "" else " · " + Settings.storeCities.size + " orașe"
                        AssistChip(onClick = { filters = true }, label = { Text(t) },
                            leadingIcon = { Icon(Icons.Outlined.Place, null, Modifier.size(18.dp)) })
                    }
                    item { Settings.version.collectAsState().value; DropChip("Ediția", KINDS, kind) { Settings.storeKind = it } }
                }
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Button(onClick = { runSearch() }, enabled = vm.storeTitle.isNotBlank() || vm.storeAuthor.isNotBlank(), modifier = Modifier.weight(1f)) { Text("Verifică disponibilitatea") }
                    if (vm.storeBusy) OutlinedButton(onClick = { vm.stopStores() }) { Icon(Icons.Outlined.Stop, null); Spacer(Modifier.width(4.dp)); Text("Oprește") }
                    if (hasResultsOrBusy) TextButton(onClick = { focus.clearFocus(force = true); searchExpanded = false }) {
                        Icon(Icons.Outlined.ExpandLess, null, Modifier.size(18.dp)); Text("Restrânge")
                    }
                }
            } else {
                val modeLabel = StoreQuery.MODES.firstOrNull { it.second == Settings.storeMode }?.first ?: ""
                val querySummary = q?.text ?: listOf(vm.storeTitle, vm.storeAuthor).filter { it.isNotBlank() }.joinToString(" · ")
                Surface(
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 2.dp).clickable { searchExpanded = true },
                    shape = MaterialTheme.shapes.medium,
                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                    border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
                ) {
                    Row(Modifier.padding(start = 12.dp, end = 6.dp, top = 6.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Outlined.Search, null, Modifier.size(18.dp), tint = MaterialTheme.colorScheme.primary)
                        Column(Modifier.weight(1f).padding(horizontal = 10.dp)) {
                            Text(querySummary.ifEmpty { "Căutare magazine" }, style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                buildString {
                                    if (modeLabel.isNotEmpty()) append(modeLabel).append(" · ")
                                    append(activeStoresCount).append(" magazine")
                                    if (Settings.storeCities.isNotEmpty()) append(" · ").append(Settings.storeCities.size).append(" orașe")
                                },
                                style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                        }
                        if (vm.storeBusy) {
                            TextButton(onClick = { vm.stopStores() }, contentPadding = PaddingValues(horizontal = 8.dp)) {
                                Icon(Icons.Outlined.Stop, null, Modifier.size(16.dp)); Spacer(Modifier.width(4.dp)); Text("Oprește")
                            }
                        } else {
                            Text("Modifică", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary)
                            Icon(Icons.Outlined.ExpandMore, "Deschide formularul", tint = MaterialTheme.colorScheme.primary)
                        }
                    }
                }
            }
            if (vm.storeBusy && vm.storeTotal > 0) LinearProgressIndicator(progress = { vm.storeDone.toFloat() / vm.storeTotal }, modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 2.dp))
            if (shown.isEmpty()) {
                if (vm.storeStatus.isNotEmpty()) Text(vm.storeStatus, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
                EmptyState(
                    Icons.Outlined.Storefront, "Unde găsesc cartea?",
                    "Scrie titlul și autorul: aplicația verifică pe loc anticariatele, librăriile și editurile din România (și, la cerere, magazinele din străinătate) " +
                        "și arată unde e în stoc, cu prețul. Unele magazine cer verificare în browser; acelea apar „de verificat”.",
                )
            }
            LazyColumn(Modifier.weight(1f), state = listState, contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = if (vm.selectedMapStores.isNotEmpty()) 12.dp else 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (shown.isNotEmpty() && q != null) {
                    item(key = "summary") {
                        val avail = shown.count { it.available }; val unk = shown.count { it.stockUnknown }
                        val out = shown.count { it.status == StoreStatus.FOUND && !it.available && !it.stockUnknown }
                        val check = shown.count { it.needsBrowser }; val none = shown.count { it.status == StoreStatus.NOT_FOUND }
                        Column(Modifier.fillMaxWidth().padding(horizontal = 4.dp, vertical = 2.dp)) {
                            if (vm.storeStatus.isNotEmpty()) Text(vm.storeStatus, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(bottom = 4.dp))
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                if (avail > 0) Tag("$avail disponibile", x.success, strong = true)
                                if (unk > 0) Tag("$unk stoc necunoscut", MaterialTheme.colorScheme.primary)
                                if (out > 0) Tag("$out epuizate", x.warning)
                                if (check > 0) Tag("$check de verificat în browser", x.warning)
                                if (none > 0) Tag("$none nu au", x.muted)
                            }
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                TextButton(onClick = { Files.openUrl(ctx, "https://www.google.com/search?q=" + Http.enc(q.text + " carte")) }, contentPadding = PaddingValues(horizontal = 8.dp)) {
                                    Icon(Icons.Outlined.Search, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Caută și pe Google")
                                }
                                if (shown.any { MapAvail.mappable(it) }) TextButton(onClick = { onShowMap(null, vm.selectedMapStores) }, contentPadding = PaddingValues(horizontal = 8.dp)) {
                                    Icon(Icons.Outlined.Map, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp))
                                    Text(if (vm.selectedMapStores.isEmpty()) "Vezi toate pe hartă" else "Vezi pe hartă (${vm.selectedMapStores.size})")
                                }
                            }
                            if ((avail > 0 || unk > 0) && vm.selectedMapStores.isEmpty()) {
                                Text("Bifează mai multe anticariate/librării ca să le vezi pe hartă cu prețuri și denumiri.",
                                    style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(horizontal = 4.dp, vertical = 2.dp))
                            }
                        }
                    }
                }
                items(shown, key = { it.store.name + "|" + it.store.searchUrl }) { r ->
                    val canSelectPrice = r.available || r.stockUnknown
                    val isPricePicked = r.store.name in vm.selectedMapStores
                    StoreCard(
                        r = r,
                        canSelect = canSelectPrice,
                        priceSelected = isPricePicked,
                        onOpen = { if (r.hits.isNotEmpty()) detail = r else Files.openUrl(ctx, r.openUrl(q?.text ?: "")) },
                        onToggleSelect = { if (canSelectPrice) vm.toggleMapStore(r.store.name) },
                        onBrowser = { Files.openUrl(ctx, r.openUrl(q?.text ?: "")) },
                    )
                }
            }
            AnimatedVisibility(vm.selectedMapStores.isNotEmpty()) {
                Surface(
                    modifier = Modifier.fillMaxWidth(),
                    tonalElevation = 4.dp,
                    shadowElevation = 6.dp,
                    color = MaterialTheme.colorScheme.surfaceContainerHigh,
                ) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("${vm.selectedMapStores.size} " + if (vm.selectedMapStores.size == 1) "selectat" else "selectate",
                            style = MaterialTheme.typography.titleSmall, color = x.success, modifier = Modifier.weight(1f))
                        TextButton(onClick = { vm.clearMapStores() }) { Text("Deselectează") }
                        Button(onClick = { onShowMap(null, vm.selectedMapStores) }) {
                            Icon(Icons.Outlined.Map, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp))
                            Text("Vezi pe hartă (${vm.selectedMapStores.size})")
                        }
                    }
                }
            }
        }
    }
    if (filters) StoreFiltersSheet { filters = false }
    detail?.let { r ->
        StoreHitsSheet(r, q?.text ?: "", onMap = if (MapAvail.mappable(r)) ({ detail = null; onShowMap(r.store.name, emptySet()) }) else null) { detail = null }
    }
}

@Composable
private fun statusPill(r: StoreResult): Pair<String, Color> {
    val x = LocalExtra.current
    return when (r.status) {
        StoreStatus.FOUND -> if (r.available) "DISPONIBIL" to x.success else if (r.stockUnknown) "STOC NECUNOSCUT" to MaterialTheme.colorScheme.primary else "STOC EPUIZAT" to x.warning
        StoreStatus.NOT_FOUND -> "NU ARE" to x.muted
        StoreStatus.BLOCKED -> "BLOCAT → BROWSER" to x.warning
        StoreStatus.UNVERIFIABLE -> "DE VERIFICAT" to x.warning
        StoreStatus.BROWSER_ONLY -> "DOAR ÎN BROWSER" to x.warning
        StoreStatus.ERROR -> "EROARE" to x.danger
        StoreStatus.PENDING -> "CAUT…" to x.muted
    }
}

@OptIn(ExperimentalLayoutApi::class, ExperimentalFoundationApi::class)
@Composable
private fun StoreCard(r: StoreResult, canSelect: Boolean, priceSelected: Boolean, onOpen: () -> Unit, onToggleSelect: () -> Unit, onBrowser: () -> Unit) {
    val x = LocalExtra.current
    val (pill, color) = statusPill(r)
    Card(
        Modifier.fillMaxWidth().combinedClickable(onClick = onOpen, onLongClick = onToggleSelect),
        border = if (priceSelected) BorderStroke(1.5.dp, x.success) else null,
        colors = CardDefaults.cardColors(
            containerColor = if (priceSelected) x.success.copy(alpha = 0.08f) else MaterialTheme.colorScheme.surfaceContainerLow,
        ),
    ) {
        Row(Modifier.padding(start = if (canSelect) 4.dp else 14.dp, top = 10.dp, bottom = 10.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            if (canSelect) {
                Checkbox(
                    checked = priceSelected,
                    onCheckedChange = { onToggleSelect() },
                    colors = CheckboxDefaults.colors(checkedColor = x.success),
                )
            }
            Column(Modifier.weight(1f)) {
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(r.store.name, style = MaterialTheme.typography.titleSmall)
                    Tag(pill, color, strong = r.status == StoreStatus.FOUND)
                }
                val where = listOfNotNull(r.store.cities.joinToString(", ").ifEmpty { null } ?: "online", r.store.kind.ifEmpty { null }).joinToString(" · ")
                Text(where, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                val best = r.best
                if (r.status == StoreStatus.FOUND && best != null) {
                    Text(best.title, style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 2.dp))
                    val meta = listOfNotNull(best.price.ifEmpty { null }, r.kindText.ifEmpty { null }, if (r.hits.size > 1) "${r.hits.size} potriviri" else null).joinToString(" · ")
                    if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.soft)
                } else if (r.message.isNotEmpty() && r.status != StoreStatus.PENDING) {
                    Text(r.message, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
            if (r.status != StoreStatus.PENDING) androidx.compose.material3.IconButton(onClick = onBrowser) { Icon(Icons.Outlined.OpenInBrowser, "Deschide în browser") }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun StoreHitsSheet(r: StoreResult, query: String, onMap: (() -> Unit)?, onDismiss: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(r.store.name, style = MaterialTheme.typography.titleLarge)
            r.store.addresses.forEach { Text(it, style = MaterialTheme.typography.bodySmall, color = x.muted) }
            Spacer(Modifier.height(8.dp))
            r.hits.sortedWith(compareByDescending<io.github.realbasescu.bookdownloader.StoreHit> { if (it.inStock == true) 2 else if (it.inStock == null) 1 else 0 }.thenByDescending { it.score })
                .forEach { h ->
                    Column(Modifier.fillMaxWidth().clickable(enabled = h.url.isNotEmpty()) { Files.openUrl(ctx, h.url) }.padding(vertical = 8.dp)) {
                        Text(h.title, style = MaterialTheme.typography.bodyLarge)
                        val meta = listOfNotNull(h.author.ifEmpty { null }, h.price.ifEmpty { null }, h.kind.ifEmpty { null },
                            when (h.inStock) { true -> "în stoc"; false -> "stoc epuizat"; else -> null }, h.detail.ifEmpty { null }).joinToString(" · ")
                        if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall,
                            color = when (h.inStock) { true -> x.success; false -> x.warning; else -> x.soft })
                    }
                    HorizontalDivider()
                }
            Button(onClick = { Files.openUrl(ctx, r.searchUrl ?: r.openUrl(query)) }, modifier = Modifier.fillMaxWidth().padding(top = 12.dp)) {
                Icon(Icons.Outlined.OpenInBrowser, null); Spacer(Modifier.width(8.dp)); Text("Căutarea în magazin")
            }
            if (onMap != null) OutlinedButton(onClick = onMap, modifier = Modifier.fillMaxWidth().padding(top = 6.dp)) {
                Icon(Icons.Outlined.Map, null); Spacer(Modifier.width(8.dp)); Text("Arată pe hartă unde se află")
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
private fun StoreFiltersSheet(onDismiss: () -> Unit) {
    Settings.version.collectAsState().value
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text("Unde verific", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(horizontal = 20.dp))
            Spacer(Modifier.height(4.dp))
            StoreCatalog.CATEGORIES.forEach { c ->
                val on = c in Settings.storeCategories
                val n = StoreCatalog.all.count { it.category == c }
                Row(Modifier.fillMaxWidth().clickable { Settings.storeCategories = if (on) Settings.storeCategories - c else Settings.storeCategories + c }
                    .padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = on, onCheckedChange = null, modifier = Modifier.padding(12.dp))
                    Text(c, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f))
                    Text("$n", style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(end = 12.dp))
                }
            }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            Text("Orașe (pentru magazinele din România)", style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(horizontal = 20.dp))
            Text(if (Settings.storeCities.isEmpty()) "Toată țara. Alege orașe ca să vezi doar magazinele de acolo." else Settings.storeCities.sorted().joinToString(", "),
                style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp))
            FlowRow(Modifier.padding(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                StoreCatalog.cities(Settings.storeCategories).forEach { (city, n) ->
                    val on = Settings.storeCities.any { it.equals(city, true) }
                    FilterChip(
                        selected = on, onClick = { Settings.storeCities = if (on) Settings.storeCities.filterNot { it.equals(city, true) }.toSet() else Settings.storeCities + city },
                        label = { Text("$city ($n)") },
                        colors = FilterChipDefaults.filterChipColors(selectedContainerColor = MaterialTheme.colorScheme.primaryContainer, selectedLabelColor = MaterialTheme.colorScheme.onPrimaryContainer),
                    )
                }
            }
            if (Settings.storeCities.isNotEmpty()) TextButton(onClick = { Settings.storeCities = emptySet() }, modifier = Modifier.padding(horizontal = 8.dp)) { Text("Toată țara") }
            Row(Modifier.fillMaxWidth().clickable { Settings.storeOnline = !Settings.storeOnline }.padding(horizontal = 20.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Și magazinele online", style = MaterialTheme.typography.bodyLarge)
                    Text("Cu orașe alese: include și magazinele fără magazin fizic", style = MaterialTheme.typography.bodySmall, color = x.muted)
                }
                Switch(checked = Settings.storeOnline, onCheckedChange = { Settings.storeOnline = it })
            }
        }
    }
}
