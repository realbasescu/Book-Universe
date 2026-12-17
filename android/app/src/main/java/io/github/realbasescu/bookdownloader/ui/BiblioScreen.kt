package io.github.realbasescu.bookdownloader.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.LibraryBooks
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.Article
import io.github.realbasescu.bookdownloader.Bibliography
import io.github.realbasescu.bookdownloader.Book
import io.github.realbasescu.bookdownloader.BookAccess
import io.github.realbasescu.bookdownloader.Languages
import io.github.realbasescu.bookdownloader.Work

/**
 * Bibliografie: toată opera unui autor (cărți și articole), câte un card pe lucrare (traducerile grupate împreună),
 * detalii în panou lateral (tablete) sau foaie de detalii (telefon), deschidere în browser și descărcare.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BiblioScreen(vm: AppViewModel, perms: DownloadPermissions) {
    var detail by remember { mutableStateOf<Work?>(null) }
    val shown = vm.biblioWorks.filter { !vm.biblioOnlyDownloadable || it.downloadable }
    val wide = LocalConfiguration.current.screenWidthDp >= 720

    val listPane: @Composable (Modifier) -> Unit = { mod ->
        Column(mod.fillMaxHeight()) {
            Text("Bibliografie", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 4.dp))
            SearchField(vm.biblioQuery, { vm.biblioQuery = it }, "Numele autorului, ex. Mircea Eliade", { vm.searchBiblio() }, Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
            Spacer(Modifier.height(6.dp))
            ChipRow(listOf("Cărți și articole" to 0, "Doar cărți" to 1, "Doar articole" to 2), vm.biblioWhat, { vm.biblioWhat = it })
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Switch(checked = vm.biblioOnlyDownloadable, onCheckedChange = { vm.biblioOnlyDownloadable = it })
                Text("Doar descărcabile", Modifier.padding(start = 10.dp).weight(1f), style = MaterialTheme.typography.bodyMedium)
                if (vm.biblioBusy) OutlinedButton(onClick = { vm.stopBiblio() }) { Icon(Icons.Outlined.Stop, null) }
                else Button(onClick = { vm.searchBiblio() }, enabled = vm.biblioQuery.isNotBlank()) { Text("Caută") }
            }
            BusyBar(vm.biblioBusy)
            StatusLine(vm.biblioStatus, vm.biblioErrors, link = vm.biblioLinkText, onLink = { vm.followBiblioLink() })
            if (shown.isEmpty() && !vm.biblioBusy) EmptyState(
                Icons.AutoMirrored.Outlined.LibraryBooks,
                if (vm.biblioSearched) (if (vm.biblioWorks.isEmpty()) "Nicio lucrare găsită" else "Nicio lucrare descărcabilă") else "Opera unui autor",
                if (vm.biblioSearched) "Verifică numele (prenumele întreg, cu sau fără diacritice) sau caută doar numele de familie."
                else "Cărțile și articolele lui, câte una pe rând (traducerile aceleiași lucrări sunt grupate împreună), cu detalii, browser și descărcare.",
            )
            LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(shown, key = { System.identityHashCode(it) }) { w ->
                    WorkCard(w, selected = wide && detail === w, onOpen = { detail = w }) { perms.request(); vm.downloadWork(w) }
                }
            }
        }
    }

    if (wide) {
        Row(Modifier.fillMaxSize()) {
            listPane(Modifier.weight(1.1f))
            val selected = detail?.takeIf { it in shown }
            Surface(
                Modifier.weight(0.9f).fillMaxHeight().padding(top = 12.dp, end = 12.dp, bottom = 12.dp),
                shape = MaterialTheme.shapes.large,
                color = MaterialTheme.colorScheme.surfaceContainerLow,
            ) {
                if (selected == null) {
                    EmptyState(Icons.AutoMirrored.Outlined.LibraryBooks, "Detalii lucrare", "Selectează o lucrare din stânga pentru detalii, traduceri, browser și descărcare.")
                } else {
                    WorkDetailContent(
                        selected, vm,
                        onDownload = { perms.request(); vm.downloadWork(selected) },
                        onDownloadBook = { b -> perms.request(); vm.downloadBook(b.copy().also { it.variants = selected.books }) },
                        onDownloadArticle = { a -> perms.request(); vm.downloadArticle(a) },
                        onAfterNav = {},
                        modifier = Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(18.dp),
                    )
                }
            }
        }
    } else {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            listPane(Modifier.widthIn(max = ContentMaxWidth))
        }
        detail?.let { w ->
            ModalBottomSheet(onDismissRequest = { detail = null }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
                WorkDetailContent(
                    w, vm,
                    onDownload = { perms.request(); vm.downloadWork(w); detail = null },
                    onDownloadBook = { b -> perms.request(); vm.downloadBook(b.copy().also { it.variants = w.books }); detail = null },
                    onDownloadArticle = { a -> perms.request(); vm.downloadArticle(a); detail = null },
                    onAfterNav = { detail = null },
                    modifier = Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding(),
                )
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun WorkCard(w: Work, selected: Boolean, onOpen: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    Card(
        Modifier.fillMaxWidth().clickable(onClick = onOpen),
        colors = CardDefaults.cardColors(containerColor = if (selected) MaterialTheme.colorScheme.surfaceContainerHigh else MaterialTheme.colorScheme.surfaceContainerLow),
        border = if (selected) BorderStroke(1.dp, MaterialTheme.colorScheme.primary) else null,
    ) {
        Row(Modifier.padding(start = 14.dp, top = 12.dp, bottom = 12.dp, end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(w.title, style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                val yr = w.year?.let { y -> if (w.maxYear != null) "$y–${w.maxYear}" else y.toString() }
                val meta = listOfNotNull(yr, w.venue.ifEmpty { null }).joinToString(" · ")
                if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(6.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Tag(if (w.isArticle) "articol" else "carte", if (w.isArticle) MaterialTheme.colorScheme.tertiary else MaterialTheme.colorScheme.primary, strong = true)
                    w.formats.forEach { f -> Tag(f.uppercase(), if (f in setOf("fișă", "doi", "pagină", "online", "împrumut", "previzualizare")) x.muted else x.success) }
                    w.languages.take(3).forEach { Tag(it) }
                    Tag(w.sources.joinToString(", ") + if (w.copies > 1) " (${w.copies})" else "")
                }
            }
            FilledTonalIconButton(onClick = onDownload, modifier = Modifier.padding(start = 4.dp)) {
                Icon(if (w.downloadable) Icons.Outlined.Download else Icons.Outlined.Search, if (w.downloadable) "Descarcă" else "Caută fișierele")
            }
        }
    }
}

@Composable
private fun WorkDetailContent(
    w: Work,
    vm: AppViewModel,
    onDownload: () -> Unit,
    onDownloadBook: (Book) -> Unit,
    onDownloadArticle: (Article) -> Unit,
    onAfterNav: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val x = LocalExtra.current
    Column(modifier) {
        Text(w.title, style = MaterialTheme.typography.titleLarge)
        if (w.authors.isNotEmpty()) Text(w.authors.take(6).joinToString(", "), style = MaterialTheme.typography.bodyMedium, color = x.soft, modifier = Modifier.padding(top = 4.dp))
        val yr = w.year?.let { y -> if (w.maxYear != null) "$y – ${w.maxYear}" else y.toString() }
        val meta = listOfNotNull(if (w.isArticle) "Articol" else "Carte", yr, w.venue.ifEmpty { null }).joinToString(" · ")
        Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 6.dp))
        if (w.languages.isNotEmpty()) Text("Limbi: " + w.languages.joinToString(", "), style = MaterialTheme.typography.bodySmall, color = x.muted)
        if (w.formats.isNotEmpty()) Text("Formate: " + w.formats.joinToString(", ").uppercase(), style = MaterialTheme.typography.bodySmall, color = x.muted)
        if (w.doi.isNotEmpty()) Text("DOI: " + w.doi, style = MaterialTheme.typography.bodySmall, color = x.muted)
        if (w.isbn.isNotEmpty()) Text("ISBN: " + w.isbn, style = MaterialTheme.typography.bodySmall, color = x.muted)

        if (w.alternateTitles.isNotEmpty()) {
            Spacer(Modifier.height(10.dp))
            Text("Traduceri și alte titluri", style = MaterialTheme.typography.titleSmall)
            w.alternateTitles.take(6).forEach { alt ->
                Text("• $alt", style = MaterialTheme.typography.bodySmall, color = x.soft, modifier = Modifier.padding(top = 2.dp))
            }
        }
        if (w.abstractText.isNotEmpty()) {
            Spacer(Modifier.height(10.dp))
            Text("Rezumat", style = MaterialTheme.typography.titleSmall)
            Text(w.abstractText, style = MaterialTheme.typography.bodySmall, color = x.soft, modifier = Modifier.padding(top = 2.dp), maxLines = 6, overflow = TextOverflow.Ellipsis)
        }

        Spacer(Modifier.height(12.dp))
        Text("Ediții și înregistrări (${w.copies})", style = MaterialTheme.typography.titleSmall)
        Spacer(Modifier.height(4.dp))
        w.books.forEach { v ->
            val lang = Languages.displayFor(v.language, v.title)
            val line = listOfNotNull(v.source, Bibliography.formatOf(v).uppercase(), v.fileSize.ifEmpty { null }, v.year?.toString(), lang.ifEmpty { null }).joinToString(" · ")
            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(v.title, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(line, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                if (vm.bookBrowserUrl(v) != null) {
                    IconButton(onClick = { vm.openWorkInBrowser(w, book = v) }) { Icon(Icons.Outlined.OpenInBrowser, "Deschide în browser") }
                }
                IconButton(onClick = { onDownloadBook(v) }) { Icon(if (v.access == BookAccess.FILE) Icons.Outlined.Download else Icons.Outlined.Search, "Descarcă") }
            }
            HorizontalDivider()
        }
        w.articles.forEach { a ->
            val lang = Languages.displayFor(a.language, a.title)
            val line = listOfNotNull(a.source, a.year?.toString(), lang.ifEmpty { null }, if (a.oaUrl != null) "PDF liber" else if (a.doi.isNotEmpty()) "DOI " + a.doi else "doar pagină").joinToString(" · ")
            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(a.title, style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(line, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                if (vm.articleBrowserUrl(a) != null) {
                    IconButton(onClick = { vm.openWorkInBrowser(w, article = a) }) { Icon(Icons.Outlined.OpenInBrowser, "Deschide în browser") }
                }
                if (a.oaUrl != null || a.doi.isNotEmpty()) {
                    IconButton(onClick = { onDownloadArticle(a) }) { Icon(Icons.Outlined.Download, "Descarcă PDF") }
                }
            }
            HorizontalDivider()
        }

        Spacer(Modifier.height(14.dp))
        Button(onClick = onDownload, modifier = Modifier.fillMaxWidth()) {
            Icon(if (w.downloadable) Icons.Outlined.Download else Icons.Outlined.Search, null, Modifier.size(18.dp)); Spacer(Modifier.size(6.dp))
            Text(if (w.downloadable) "Descarcă" else "Caută fișierele")
        }
        if (vm.workBrowserUrl(w) != null) {
            OutlinedButton(onClick = { vm.openWorkInBrowser(w) }, modifier = Modifier.fillMaxWidth().padding(top = 8.dp)) {
                Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp))
                Text("Deschide în browser")
            }
        }
        TextButton(onClick = { vm.openWorkInBooks(w); onAfterNav() }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp)) {
            Text(if (w.books.isEmpty()) "Deschide în Articole" else "Alege sursa în Cărți")
        }
    }
}
