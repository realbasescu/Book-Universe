package io.github.realbasescu.bookdownloader.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ReceiptLong
import androidx.compose.material.icons.outlined.AutoStories
import androidx.compose.material.icons.outlined.Check
import androidx.compose.material.icons.outlined.ContentCopy
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.LocalLibrary
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material.icons.outlined.Storefront
import androidx.compose.material.icons.outlined.Translate
import androidx.compose.material.icons.outlined.TravelExplore
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import io.github.realbasescu.bookdownloader.BrowserTrack
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.Book
import io.github.realbasescu.bookdownloader.BookAccess
import io.github.realbasescu.bookdownloader.BookSearch
import io.github.realbasescu.bookdownloader.DeepSearch
import io.github.realbasescu.bookdownloader.Discovery
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Http
import io.github.realbasescu.bookdownloader.Lang
import io.github.realbasescu.bookdownloader.Languages
import io.github.realbasescu.bookdownloader.LibGen
import io.github.realbasescu.bookdownloader.Relevance
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.Sources

val BOOK_FORMATS = listOf("Orice format" to "", "PDF" to "pdf", "EPUB" to "epub", "MOBI" to "mobi", "AZW3" to "azw3", "DjVu" to "djvu", "FB2" to "fb2", "TXT" to "txt", "DOC" to "doc", "RTF" to "rtf")
val BOOK_SORTS = listOf("Relevanță" to 0, "An (cele noi)" to 1, "An (cele vechi)" to 2, "Titlu" to 3, "Autor" to 4, "Mărime" to 5, "Limbă" to 6)
private val MODES = listOf("Precisă", "Tematică", "Avansată")

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BooksScreen(vm: AppViewModel, perms: DownloadPermissions) {
    var sheet by remember { mutableStateOf<String?>(null) }
    var detail by remember { mutableStateOf<Book?>(null) }
    Settings.version.collectAsState().value
    val rev = vm.bookRev
    val list = rememberLazyListState()
    val t = vm.tab
    val ctx = LocalContext.current
    val modeHistory = remember { mutableStateListOf<Int>() }

    BackHandler(enabled = t.back != null || modeHistory.isNotEmpty()) {
        if (t.back != null) vm.followLink()
        else if (modeHistory.isNotEmpty()) vm.bookMode = modeHistory.removeAt(modeHistory.lastIndex)
    }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            Row(Modifier.padding(start = 16.dp, end = 8.dp, top = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Cărți", style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                when (vm.bookMode) {
                    0 -> AssistChip(onClick = { sheet = "sources" }, label = run { val t = "Surse: ${Settings.bookSources.size}"; { Text(t) } }, leadingIcon = { Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp)) })
                    1 -> AssistChip(onClick = { sheet = "catalogs" }, label = run { val t = "Cataloage: ${Settings.topicSources.size}"; { Text(t) } }, leadingIcon = { Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp)) })
                    else -> AssistChip(onClick = { sheet = "log" }, label = { Text("Jurnal") }, leadingIcon = { Icon(Icons.AutoMirrored.Outlined.ReceiptLong, null, Modifier.size(18.dp)) })
                }
            }
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp)) {
                MODES.forEachIndexed { i, m ->
                    SegmentedButton(
                        selected = vm.bookMode == i,
                        onClick = {
                            if (i != vm.bookMode) {
                                if (modeHistory.lastOrNull() != vm.bookMode) modeHistory.add(vm.bookMode)
                                if (modeHistory.size > 10) modeHistory.removeAt(0)
                                vm.bookMode = i
                            }
                        },
                        shape = SegmentedButtonDefaults.itemShape(i, MODES.size),
                    ) { Text(m, maxLines = 1) }
                }
            }
            when (vm.bookMode) {
                0 -> {
                    SearchField(
                        vm.bookQuery, { vm.bookQuery = it },
                        placeholder = when (vm.bookColumn) { "a" -> "Numele autorului"; "i" -> "ISBN"; "s" -> "Seria"; "p" -> "Editura"; "t" -> "Titlul cărții"; else -> "Titlu, autor, ISBN…" },
                        onSearch = { vm.searchBooks() },
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                    )
                    ChipRow(LibGen.COLUMNS, vm.bookColumn, { vm.bookColumn = it; if (vm.bookQuery.isNotBlank() && t.searched) vm.searchBooks() })
                }
                1 -> {
                    SearchField(vm.topicQuery, { vm.topicQuery = it }, placeholder = "Tema (ex.: filosofia lui Leibniz)", onSearch = { vm.searchTopic() },
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
                        item {
                            Settings.version.collectAsState().value   // eticheta urmează setările și în LazyRow
                            AssistChip(onClick = { sheet = "topicLangs" }, label = run { val t = "Limbi: " + langsText(Settings.topicLangs); { Text(t) } },
                                leadingIcon = { Icon(Icons.Outlined.Translate, null, Modifier.size(18.dp)) })
                        }
                    }
                }
                else -> {
                    SearchField(vm.deepTitle, { vm.deepTitle = it }, placeholder = "Titlul cărții (sau ISBN)", onSearch = { vm.searchDeep() },
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
                    SearchField(vm.deepAuthor, { vm.deepAuthor = it }, placeholder = "Autorul (opțional)", onSearch = { vm.searchDeep() },
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp))
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
                        item {
                            Settings.version.collectAsState().value   // eticheta urmează setările și în LazyRow
                            AssistChip(onClick = { sheet = "deepLangs" }, label = run { val t = "Limbi: " + langsText(Settings.deepLangs, "doar originalul"); { Text(t) } },
                                leadingIcon = { Icon(Icons.Outlined.Translate, null, Modifier.size(18.dp)) })
                        }
                        item {
                            Settings.version.collectAsState().value
                            DropChip("Căutare", listOf("rapidă (~2 min)" to false, "completă (~6 min)" to true), Settings.deepThorough) { Settings.deepThorough = it }
                        }
                        item {
                            AssistChip(onClick = { vm.deepBrowserQueries().forEach { BrowserTrack.trackSearch(vm.deepTitle, vm.deepAuthor, it); Files.openUrl(ctx, it) } }, enabled = vm.deepTitle.isNotBlank(),
                                label = { Text("Caută și în browser") }, leadingIcon = { Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)) })
                        }
                    }
                }
            }
            // filtrele rezultatelor (toate modurile)
            LazyRow(Modifier.padding(top = 2.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
                item { Settings.version.collectAsState().value; DropChip("Limbă", Languages.OPTIONS.map { it.first to (it.second ?: "") }, Settings.bookLang) { Settings.bookLang = it } }
                item { Settings.version.collectAsState().value; DropChip("Format", BOOK_FORMATS, Settings.bookFormat) { Settings.bookFormat = it } }
                item { Settings.version.collectAsState().value; DropChip("Ordine", BOOK_SORTS, vm.bookSort) { vm.bookSort = it } }
                if (vm.bookMode == 0) item { Settings.version.collectAsState().value; DropChip("Rezultate", listOf("50" to 50, "25" to 25, "100" to 100), Settings.bookCount) { Settings.bookCount = it } }
            }
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                val canSearch = when (vm.bookMode) { 1 -> vm.topicQuery.isNotBlank(); 2 -> vm.deepTitle.isNotBlank(); else -> vm.bookQuery.isNotBlank() }
                Button(onClick = { vm.search() }, enabled = canSearch, modifier = Modifier.weight(1f)) {
                    Text(when (vm.bookMode) { 1 -> "Caută pe temă"; 2 -> "Caută pe tot internetul"; else -> "Caută" })
                }
                if (t.busy) OutlinedButton(onClick = { vm.stopBooks() }) { Icon(Icons.Outlined.Stop, null); Spacer(Modifier.width(4.dp)); Text("Oprește") }
            }
            BusyBar(t.busy)
            StatusLine(t.status, t.errors)
            t.linkText?.let { link ->
                TextButton(onClick = { vm.followLink() }, modifier = Modifier.padding(horizontal = 4.dp)) { Text(link, maxLines = 2) }
            }
            val visible = remember(t.results, rev, Settings.bookLang, Settings.bookFormat, vm.bookSort) { vm.visibleBooks(t.results) }
            val hidden = t.results.size - visible.size
            if (hidden > 0) {
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("$hidden ascunse de filtrul de limbă sau format", style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.warning, modifier = Modifier.weight(1f))
                    TextButton(onClick = { Settings.bookLang = ""; Settings.bookFormat = "" }) { Text("Arată tot") }
                }
            }
            if (visible.isEmpty() && !t.busy) {
                EmptyState(
                    when (vm.bookMode) { 1 -> Icons.Outlined.Translate; 2 -> Icons.Outlined.TravelExplore; else -> Icons.Outlined.AutoStories },
                    if (!t.searched) when (vm.bookMode) { 1 -> "Caută după temă"; 2 -> "Caută pe tot internetul"; else -> "Caută o carte" }
                    else if (hidden > 0) "Niciun rezultat în limba sau formatul ales" else "Nicio carte găsită",
                    if (!t.searched) when (vm.bookMode) {
                        1 -> "Scrie tema (de exemplu „filosofia lui Leibniz”). Aplicația o traduce în limbile alese și caută în Crossref, Google Books, Open Library, archive.org și LibGen; apoi verifică ce fișe au fișiere."
                        2 -> "Ultima soluție când cartea nu e în biblioteci: caută în textul cărților de pe archive.org, în Europeana și pe web, în limbile alese. Fiecare fișier e verificat (să fie chiar cartea, nu un program)."
                        else -> "Scrie titlul, autorul sau ISBN-ul. Aplicația caută în 9 surse (LibGen, Memory of the World, Randombook, archive.org, Anna's Archive, Gutenberg, Open Library, Wikisource, Google Books), apoi descarcă de pe cel mai rapid server și verifică fișierul."
                    } else if (hidden > 0) "Alege „Orice limbă” / „Orice format” sau apasă „Arată tot”." else t.empty ?: "Încearcă alte cuvinte sau alte surse.",
                )
            } else if (visible.isEmpty() && t.empty != null) {
                Text(t.empty!!, style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.muted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
            }
            LazyColumn(state = list, modifier = Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(visible, key = { it.key }) { b ->
                    BookCard(b, rev, onOpen = { detail = b }, onDownload = { perms.request(); vm.downloadBook(b) })
                }
            }
        }
    }
    when (sheet) {
        "sources" -> SourcesSheet(vm) { sheet = null }
        "catalogs" -> CheckSheet("Cataloage pentru căutarea tematică", Discovery.TOPIC_SOURCES.map { it to (TOPIC_NOTES[it] ?: "") }, Settings.topicSources,
            { Settings.topicSources = it }) { sheet = null }
        "topicLangs" -> LangSheet("Limbile temei", "Tema se traduce automat în fiecare limbă bifată; rămân doar cărțile în aceste limbi.", Settings.topicLangs,
            { Settings.topicLangs = it }) { sheet = null }
        "deepLangs" -> LangSheet("Limbile titlului", "Titlul se caută și tradus în limbile bifate (pentru traducerile cărții).", Settings.deepLangs,
            { Settings.deepLangs = it }) { sheet = null }
        "log" -> LogSheet(vm.deepLog) { sheet = null }
    }
    detail?.let { b ->
        BookSheet(b, rev, { detail = null },
            onDownload = { perms.request(); vm.downloadBook(b); detail = null },
            onStores = { vm.checkInStores(b); detail = null },
            onDeep = { vm.deepFrom(b); detail = null },
            onVariant = { v -> perms.request(); vm.downloadBook(v); detail = null },
        )
    }
}

private val TOPIC_NOTES = mapOf(
    "Crossref" to "cărți academice (monografii, volume); rezerva: OpenAlex",
    "Google Books" to "relevanță foarte bună pe teme (are o limită zilnică)",
    "Open Library" to "fișe de carte, unele libere sau de împrumutat",
    "archive.org" to "cărți scanate; multe se descarcă liber",
    "LibGen" to "fișiere; caută după titlu",
    "Gutenberg" to "domeniul public (doar în engleză și în limba originală)",
)

fun langsText(set: Set<String>, empty: String = "toate"): String =
    if (set.isEmpty()) empty else Lang.ALL.filter { it.code in set }.joinToString(", ") { it.code }

/** Un filtru cu listă derulantă: „Limbă: Română”. Prima opțiune e cea implicită (nemarcată). */
@Composable
fun <T> DropChip(label: String, options: List<Pair<String, T>>, selected: T, onSelect: (T) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val current = options.firstOrNull { it.second == selected }?.first ?: options.first().first
    Box {
        FilterChip(
            selected = selected != options.first().second,
            onClick = { open = true },
            label = { Text("$label: $current", maxLines = 1) },
            colors = FilterChipDefaults.filterChipColors(
                selectedContainerColor = MaterialTheme.colorScheme.primaryContainer,
                selectedLabelColor = MaterialTheme.colorScheme.onPrimaryContainer,
            ),
        )
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            options.forEach { (text, v) ->
                DropdownMenuItem(text = { Text(text) }, onClick = { onSelect(v); open = false },
                    leadingIcon = if (v == selected) ({ Icon(Icons.Outlined.Check, null) }) else null)
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun BookCard(b: Book, rev: Int, onOpen: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    if (rev < 0) return   // rev schimbă cardul când cartea se modifică pe loc
    Card(
        modifier = Modifier.fillMaxWidth().clickable(onClick = onOpen),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
    ) {
        Row(Modifier.padding(start = 14.dp, top = 12.dp, bottom = 12.dp, end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(b.title, style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                if (b.authors.isNotEmpty()) Text(b.authorsText, style = MaterialTheme.typography.bodyMedium, color = x.soft, maxLines = 2, overflow = TextOverflow.Ellipsis)
                val meta = listOfNotNull(b.year?.toString(), Languages.displayFor(b.language, b.title, true).ifEmpty { null }, b.publisher.ifEmpty { null }).joinToString(" · ")
                if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(6.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    // un rând poate avea mai multe surse (aceeași carte): formatele și sursele tuturor variantelor
                    val fmts = Relevance.formatsOf(b)
                    if (fmts.size > 1) Tag(fmts.joinToString(", ") { it.uppercase() }, MaterialTheme.colorScheme.primary, strong = true)
                    else if (b.fileType.isNotEmpty()) Tag(b.fileType.uppercase(), MaterialTheme.colorScheme.primary, strong = true)
                    if (b.fileSize.isNotEmpty()) Tag(b.fileSize)
                    val srcs = Relevance.sourcesOf(b)
                    Tag(if (srcs.size > 2) srcs.take(2).joinToString(", ") + " +" + (srcs.size - 2) else srcs.joinToString(", "))
                    val fc = b.fileCheck
                    when {
                        fc != null -> Tag(fc, if (fc.first().isDigit()) x.success else x.muted, strong = fc.first().isDigit())
                        b.access != BookAccess.FILE -> Tag(b.access, x.warning)
                        b.source == "Web" -> Tag(if (b.note.startsWith("verificat")) "fișier verificat" else "fișier probabil", if (b.note.startsWith("verificat")) x.success else x.warning)
                    }
                }
            }
            val icon = when {
                b.access == BookAccess.FILE -> Icons.Outlined.Download
                !b.files.isNullOrEmpty() -> Icons.Outlined.FolderOpen
                b.access == BookAccess.CATALOG || b.access == BookAccess.PREVIEW -> Icons.Outlined.Search
                else -> Icons.Outlined.OpenInBrowser
            }
            FilledTonalIconButton(onClick = onDownload, modifier = Modifier.padding(start = 4.dp)) { Icon(icon, primaryLabel(b)) }
        }
    }
}

private fun primaryLabel(b: Book) = when {
    b.access == BookAccess.FILE -> "Descarcă"
    !b.files.isNullOrEmpty() -> "Vezi fișierele (${b.files!!.size})"
    b.access == BookAccess.CATALOG || b.access == BookAccess.PREVIEW -> "Caută fișierele cărții"
    else -> "Deschide pagina cărții"
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun BookSheet(b: Book, rev: Int, onDismiss: () -> Unit, onDownload: () -> Unit, onStores: () -> Unit, onDeep: () -> Unit, onVariant: (Book) -> Unit = {}) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    if (rev < 0) return
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(b.title, style = MaterialTheme.typography.titleLarge)
            if (b.authors.isNotEmpty()) Text(b.authorsText, style = MaterialTheme.typography.bodyLarge, color = x.soft, modifier = Modifier.padding(top = 4.dp))
            Spacer(Modifier.height(12.dp))
            fun row(k: String, v: String?) = if (!v.isNullOrBlank()) k to v else null
            listOfNotNull(
                row("Editură", b.publisher), row("An", b.year?.toString()), row("Limba", Languages.displayFor(b.language, b.title, true)),
                row("Format", b.fileType.uppercase()), row("Mărime", b.fileSize), row("ISBN", b.isbn), row("Sursa", b.source + (b.mirror?.let { " ($it)" } ?: "")),
                row("Acces", b.fileCheck ?: b.access), row("Notă", b.note), row("MD5", if (b.hasMd5) b.id else null),
            ).forEach { (k, v) ->
                Row(Modifier.padding(vertical = 3.dp)) {
                    Text(k, style = MaterialTheme.typography.bodyMedium, color = x.muted, modifier = Modifier.width(84.dp))
                    Text(v, style = MaterialTheme.typography.bodyMedium)
                }
            }
            b.variants?.let { vs ->
                // aceeași carte din mai multe surse: ce diferă (format, mărime, an, editură) și descărcarea variantei alese
                Spacer(Modifier.height(12.dp))
                Text("Surse (${vs.size}): alege varianta", style = MaterialTheme.typography.titleSmall)
                vs.forEach { v ->
                    Row(Modifier.fillMaxWidth().clickable { onVariant(v) }.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text(Relevance.variantText(v), style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
                        Icon(if (v.access == BookAccess.FILE) Icons.Outlined.Download else if (v.access == BookAccess.CATALOG) Icons.Outlined.Search else Icons.Outlined.OpenInBrowser,
                            primaryLabel(v), tint = MaterialTheme.colorScheme.primary, modifier = Modifier.padding(start = 8.dp))
                    }
                }
            }
            Spacer(Modifier.height(16.dp))
            Button(onClick = onDownload, modifier = Modifier.fillMaxWidth()) {
                Icon(
                    if (b.access == BookAccess.FILE) Icons.Outlined.Download
                    else if (b.access == BookAccess.CATALOG || !b.files.isNullOrEmpty()) Icons.Outlined.Search else Icons.Outlined.OpenInBrowser, null,
                )
                Spacer(Modifier.width(8.dp))
                Text(primaryLabel(b))
            }
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = onStores, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.Storefront, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("În librării", maxLines = 1)
                }
                OutlinedButton(onClick = onDeep, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.TravelExplore, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Pe internet", maxLines = 1)
                }
            }
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = {
                    Files.openUrl(ctx, "https://search.worldcat.org/search?q=" + Http.enc((Discovery.shortTitle(b.title) + " " + DeepSearch.surname(b.authors.firstOrNull())).trim()))
                }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.LocalLibrary, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("WorldCat", maxLines = 1)
                }
                OutlinedButton(onClick = {
                    val u = Sources.browserPagesFor(b).firstOrNull()
                    BrowserTrack.trackBook(b, u)
                    Files.openUrl(ctx, u)
                }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("În browser", maxLines = 1)
                }
            }
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { copy(ctx, b.title + (if (b.authors.isNotEmpty()) " — " + b.authorsText else "")) }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.ContentCopy, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Copiază titlul", maxLines = 1)
                }
                if (b.hasMd5) OutlinedButton(onClick = { copy(ctx, b.id) }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.ContentCopy, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Copiază MD5", maxLines = 1)
                }
            }
            val pages = Sources.browserPagesFor(b)
            if (pages.size > 1) {
                Spacer(Modifier.height(12.dp))
                Text("Pagina cărții pe alte site-uri (descărcare manuală)", style = MaterialTheme.typography.labelMedium, color = x.muted)
                pages.forEach { p ->
                    TextButton(onClick = { BrowserTrack.trackBook(b, p); Files.openUrl(ctx, p) }) { Text(Http.hostOf(p), maxLines = 1) }
                }
            }
        }
    }
}

fun copy(ctx: Context, text: String) {
    (ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("Book Downloader", text))
    if (android.os.Build.VERSION.SDK_INT < 33) Files.toast(ctx, "Copiat")
}

/** O listă de bife într-o foaie de jos (cataloage, categorii de magazine). */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun CheckSheet(title: String, items: List<Pair<String, String>>, selected: Set<String>, onChange: (Set<String>) -> Unit, onDismiss: () -> Unit) {
    Settings.version.collectAsState().value
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(title, style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(horizontal = 20.dp))
            Spacer(Modifier.height(8.dp))
            items.forEach { (k, note) ->
                val on = k in selected
                Row(Modifier.fillMaxWidth().clickable { onChange(if (on) selected - k else selected + k) }.padding(horizontal = 12.dp, vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = on, onCheckedChange = null, modifier = Modifier.padding(12.dp))
                    Column {
                        Text(k, style = MaterialTheme.typography.bodyLarge)
                        if (note.isNotEmpty()) Text(note, style = MaterialTheme.typography.bodySmall, color = x.muted)
                    }
                }
            }
        }
    }
}

/** Limbile (traducerea căutării și filtrul de limbă). */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun LangSheet(title: String, hint: String, selected: Set<String>, onChange: (Set<String>) -> Unit, onDismiss: () -> Unit) {
    Settings.version.collectAsState().value
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(title, style = MaterialTheme.typography.titleLarge)
            Text(hint, style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.muted, modifier = Modifier.padding(top = 4.dp, bottom = 12.dp))
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Lang.ALL.forEach { l ->
                    val on = l.code in selected
                    FilterChip(
                        selected = on, onClick = { onChange(if (on) selected - l.code else selected + l.code) }, label = { Text(l.name) },
                        colors = FilterChipDefaults.filterChipColors(
                            selectedContainerColor = MaterialTheme.colorScheme.primaryContainer,
                            selectedLabelColor = MaterialTheme.colorScheme.onPrimaryContainer,
                        ),
                    )
                }
            }
            Row(Modifier.fillMaxWidth().padding(top = 8.dp), horizontalArrangement = Arrangement.End) {
                TextButton(onClick = { onChange(emptySet()) }) { Text("Niciuna") }
                TextButton(onClick = { onChange(setOf("ro", "en")) }) { Text("Română și engleză") }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun LogSheet(lines: List<String>, onDismiss: () -> Unit) {
    val ctx = LocalContext.current
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Jurnalul căutării avansate", style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                if (lines.isNotEmpty()) TextButton(onClick = { copy(ctx, lines.joinToString("\n")) }) { Text("Copiază") }
            }
            Spacer(Modifier.height(8.dp))
            if (lines.isEmpty()) Text("Încă nimic: pornește o căutare avansată.", style = MaterialTheme.typography.bodyMedium, color = LocalExtra.current.muted)
            lines.forEach { Text(it, style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(vertical = 2.dp)) }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SourcesSheet(vm: AppViewModel, onDismiss: () -> Unit) {
    Settings.version.collectAsState().value
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text("Unde caut", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(horizontal = 20.dp))
            Spacer(Modifier.height(8.dp))
            val notes = mapOf(
                "LibGen" to "cea mai mare bibliotecă; fișiere verificate prin MD5",
                "Memory of the World" to "bibliotecă publică, descărcare directă",
                "Randombook" to "oglinda LibGen (libgen.pw/.me/.xyz)",
                "Anna's Archive" to "merge doar când nu cere verificare anti-bot",
                "Internet Archive" to "archive.org: cărți scanate, libere",
                "Gutenberg" to "domeniul public, EPUB și text",
                "Open Library" to "fișe de carte; unele libere, altele de împrumutat",
                "Wikisource" to "texte transcrise, fără paginație (în limbile temei, plus engleza)",
                "Google Books" to "fișe de carte; fișier doar pentru domeniul public",
            )
            BookSearch.ALL_SOURCES.forEach { s ->
                val on = s in Settings.bookSources
                Row(Modifier.fillMaxWidth().clickable { Settings.bookSources = if (on) Settings.bookSources - s else Settings.bookSources + s }.padding(horizontal = 12.dp, vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = on, onCheckedChange = null, modifier = Modifier.padding(12.dp))
                    Column {
                        Text(s, style = MaterialTheme.typography.bodyLarge)
                        Text(notes[s] ?: "", style = MaterialTheme.typography.bodySmall, color = x.muted)
                    }
                }
            }
        }
    }
}
