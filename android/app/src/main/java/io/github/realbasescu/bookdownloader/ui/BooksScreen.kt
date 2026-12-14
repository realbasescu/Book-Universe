package io.github.realbasescu.bookdownloader.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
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
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.AutoStories
import androidx.compose.material.icons.outlined.ContentCopy
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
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
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.LibGen
import io.github.realbasescu.bookdownloader.Settings
import io.github.realbasescu.bookdownloader.Sources

@Composable
fun BooksScreen(vm: AppViewModel, perms: DownloadPermissions) {
    var showSources by remember { mutableStateOf(false) }
    var detail by remember { mutableStateOf<Book?>(null) }
    Settings.version.collectAsState().value
    val list = rememberLazyListState()

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            Row(Modifier.padding(start = 16.dp, end = 8.dp, top = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Cărți", style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                AssistChip(onClick = { showSources = true }, label = { Text("Surse: ${Settings.bookSources.size}") }, leadingIcon = { Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp)) })
            }
            SearchField(
                vm.bookQuery, { vm.bookQuery = it },
                placeholder = when (vm.bookColumn) { "a" -> "Numele autorului"; "i" -> "ISBN"; "s" -> "Seria"; "p" -> "Editura"; "t" -> "Titlul cărții"; else -> "Titlu, autor, ISBN…" },
                onSearch = { vm.searchBooks() },
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
            )
            ChipRow(LibGen.COLUMNS, vm.bookColumn, { vm.bookColumn = it; if (vm.bookQuery.isNotBlank() && vm.bookSearched) vm.searchBooks() })
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { vm.searchBooks() }, enabled = vm.bookQuery.isNotBlank(), modifier = Modifier.weight(1f)) { Text("Caută") }
                if (vm.bookBusy) OutlinedButton(onClick = { vm.stopBooks() }) { Icon(Icons.Outlined.Stop, null); Spacer(Modifier.width(4.dp)); Text("Oprește") }
            }
            BusyBar(vm.bookBusy)
            StatusLine(vm.bookStatus, vm.bookErrors)
            if (vm.books.isEmpty() && !vm.bookBusy) {
                EmptyState(
                    Icons.Outlined.AutoStories,
                    if (vm.bookSearched) "Nicio carte găsită" else "Caută o carte",
                    if (vm.bookSearched) "Încearcă alt câmp (Oriunde), mai puține cuvinte sau alte surse." else
                        "Scrie titlul, autorul sau ISBN-ul. Aplicația caută în LibGen, Memory of the World, Randombook, archive.org, Gutenberg și Open Library, apoi descarcă de pe cel mai rapid server și verifică fișierul.",
                )
            }
            LazyColumn(state = list, modifier = Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(vm.books, key = { it.key }) { b ->
                    BookCard(b, onOpen = { detail = b }, onDownload = { perms.request(); vm.downloadBook(b) })
                }
            }
        }
    }
    if (showSources) SourcesSheet(vm) { showSources = false }
    detail?.let { b -> BookSheet(b, { detail = null }) { perms.request(); vm.downloadBook(b); detail = null } }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun BookCard(b: Book, onOpen: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    Card(
        modifier = Modifier.fillMaxWidth().clickable(onClick = onOpen),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
    ) {
        Row(Modifier.padding(start = 14.dp, top = 12.dp, bottom = 12.dp, end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(b.title, style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                if (b.authors.isNotEmpty()) Text(b.authorsText, style = MaterialTheme.typography.bodyMedium, color = x.soft, maxLines = 2, overflow = TextOverflow.Ellipsis)
                val meta = listOfNotNull(b.year?.toString(), Fmt.language(b.language).ifEmpty { null }, b.publisher.ifEmpty { null }).joinToString(" · ")
                if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(6.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    if (b.fileType.isNotEmpty()) Tag(b.fileType.uppercase(), MaterialTheme.colorScheme.primary, strong = true)
                    if (b.fileSize.isNotEmpty()) Tag(b.fileSize)
                    Tag(b.source)
                    if (b.access != BookAccess.FILE) Tag(b.access, x.warning)
                }
            }
            FilledTonalIconButton(onClick = onDownload, modifier = Modifier.padding(start = 4.dp)) {
                Icon(if (b.access == BookAccess.FILE) Icons.Outlined.Download else Icons.Outlined.OpenInBrowser, if (b.access == BookAccess.FILE) "Descarcă" else "Deschide")
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun BookSheet(b: Book, onDismiss: () -> Unit, onDownload: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(b.title, style = MaterialTheme.typography.titleLarge)
            if (b.authors.isNotEmpty()) Text(b.authorsText, style = MaterialTheme.typography.bodyLarge, color = x.soft, modifier = Modifier.padding(top = 4.dp))
            Spacer(Modifier.height(12.dp))
            fun row(k: String, v: String?) = if (!v.isNullOrBlank()) k to v else null
            listOfNotNull(
                row("Editură", b.publisher), row("An", b.year?.toString()), row("Limba", Fmt.language(b.language)),
                row("Format", b.fileType.uppercase()), row("Mărime", b.fileSize), row("ISBN", b.isbn), row("Sursa", b.source + (b.mirror?.let { " ($it)" } ?: "")),
                row("Acces", b.access), row("Notă", b.note), row("MD5", if (b.hasMd5) b.id else null),
            ).forEach { (k, v) ->
                Row(Modifier.padding(vertical = 3.dp)) {
                    Text(k, style = MaterialTheme.typography.bodyMedium, color = x.muted, modifier = Modifier.width(84.dp))
                    Text(v, style = MaterialTheme.typography.bodyMedium)
                }
            }
            Spacer(Modifier.height(16.dp))
            Button(onClick = onDownload, modifier = Modifier.fillMaxWidth()) {
                Icon(if (b.access == BookAccess.FILE) Icons.Outlined.Download else Icons.Outlined.OpenInBrowser, null)
                Spacer(Modifier.width(8.dp))
                Text(if (b.access == BookAccess.FILE) "Descarcă" else "Deschide pagina cărții")
            }
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { copy(ctx, b.title + (if (b.authors.isNotEmpty()) " — " + b.authorsText else "")) }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.ContentCopy, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Copiază")
                }
                OutlinedButton(onClick = { Files.openUrl(ctx, Sources.browserPagesFor(b).firstOrNull()) }, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("În browser")
                }
            }
            val pages = Sources.browserPagesFor(b)
            if (pages.size > 1) {
                Spacer(Modifier.height(12.dp))
                Text("Pagina cărții pe alte site-uri (descărcare manuală)", style = MaterialTheme.typography.labelMedium, color = x.muted)
                pages.forEach { p ->
                    TextButton(onClick = { Files.openUrl(ctx, p) }) { Text(io.github.realbasescu.bookdownloader.Http.hostOf(p), maxLines = 1) }
                }
            }
        }
    }
}

fun copy(ctx: Context, text: String) {
    (ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("Book Downloader", text))
    if (android.os.Build.VERSION.SDK_INT < 33) Files.toast(ctx, "Copiat")
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SourcesSheet(vm: AppViewModel, onDismiss: () -> Unit) {
    Settings.version.collectAsState().value
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss) {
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
                "Wikisource" to "texte transcrise, fără paginație",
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
            HorizontalDivider(Modifier.padding(vertical = 12.dp))
            Text("Colecția (LibGen, Randombook)", style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(horizontal = 20.dp))
            Spacer(Modifier.height(8.dp))
            ChipRow(LibGen.TOPICS, vm.bookTopics, { vm.bookTopics = it })
        }
    }
}
