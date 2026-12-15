package io.github.realbasescu.bookdownloader.ui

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
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.LibraryBooks
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.Search
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.BookAccess
import io.github.realbasescu.bookdownloader.Work

/**
 * Bibliografie: toată opera unui autor (cărți și articole), câte un card pe lucrare, cu limbile, formatele și sursele ei.
 * Aceeași căutare ca pe Windows (Bibliography); descărcarea și alegerea sursei trec prin paginile Cărți și Articole.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BiblioScreen(vm: AppViewModel, perms: DownloadPermissions) {
    var detail by remember { mutableStateOf<Work?>(null) }
    val shown = vm.biblioWorks.filter { !vm.biblioOnlyDownloadable || it.downloadable }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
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
            StatusLine(vm.biblioStatus, vm.biblioErrors)
            if (shown.isEmpty() && !vm.biblioBusy) EmptyState(
                Icons.AutoMirrored.Outlined.LibraryBooks,
                if (vm.biblioSearched) (if (vm.biblioWorks.isEmpty()) "Nicio lucrare găsită" else "Nicio lucrare descărcabilă") else "Opera unui autor",
                if (vm.biblioSearched) "Verifică numele (prenumele întreg, cu sau fără diacritice) sau caută doar numele de familie."
                else "Cărțile și articolele lui, câte una pe rând, cu limbile, formatele și sursele fiecărei lucrări. „Oana Șerban” găsește doar autorii cu acest prenume (și „O. Șerban”); „Șerban” singur îi găsește pe toți.",
            )
            LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(shown, key = { System.identityHashCode(it) }) { w ->
                    WorkCard(w, { detail = w }) { perms.request(); vm.downloadWork(w) }
                }
            }
        }
    }
    detail?.let { w -> WorkSheet(w, vm, { detail = null }) { perms.request(); vm.downloadWork(w); detail = null } }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun WorkCard(w: Work, onOpen: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    Card(Modifier.fillMaxWidth().clickable(onClick = onOpen), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
        Row(Modifier.padding(start = 14.dp, top = 12.dp, bottom = 12.dp, end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(w.title, style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                val meta = listOfNotNull(w.year?.toString(), w.venue.ifEmpty { null }).joinToString(" · ")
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

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun WorkSheet(w: Work, vm: AppViewModel, onDismiss: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(w.title, style = MaterialTheme.typography.titleLarge)
            if (w.authors.isNotEmpty()) Text(w.authors.take(6).joinToString(", "), style = MaterialTheme.typography.bodyMedium, color = x.soft, modifier = Modifier.padding(top = 4.dp))
            val meta = listOfNotNull(if (w.isArticle) "articol" else "carte", w.year?.toString(), w.venue.ifEmpty { null }).joinToString(" · ")
            Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 6.dp))
            if (w.languages.isNotEmpty()) Text("Limbi: " + w.languages.joinToString(", "), style = MaterialTheme.typography.bodySmall, color = x.muted)
            if (w.formats.isNotEmpty()) Text("Formate: " + w.formats.joinToString(", "), style = MaterialTheme.typography.bodySmall, color = x.muted)
            Spacer(Modifier.height(12.dp))
            Text((if (w.isArticle) "Înregistrări" else "Exemplare") + " (${w.copies}): " + w.sources.joinToString(", "), style = MaterialTheme.typography.titleSmall)
            Spacer(Modifier.height(4.dp))
            if (w.isArticle) w.articles.forEach { a ->
                val line = listOfNotNull(a.source, a.year?.toString(), if (a.oaUrl != null) "PDF liber" else if (a.doi.isNotEmpty()) "DOI " + a.doi else "doar pagină").joinToString(" · ")
                Text(line, style = MaterialTheme.typography.bodySmall, color = x.soft, modifier = Modifier.padding(vertical = 2.dp))
            } else (w.book?.variants ?: listOfNotNull(w.book)).forEach { v ->
                val line = listOfNotNull(v.source, v.fileType.uppercase().ifEmpty { null }, v.fileSize.ifEmpty { null }, v.year?.toString(), v.language.ifEmpty { null },
                    if (v.access != BookAccess.FILE) v.access else null).joinToString(" · ")
                Text(line, style = MaterialTheme.typography.bodySmall, color = x.soft, modifier = Modifier.padding(vertical = 2.dp))
            }
            Spacer(Modifier.height(14.dp))
            Button(onClick = onDownload, modifier = Modifier.fillMaxWidth()) {
                Icon(if (w.downloadable) Icons.Outlined.Download else Icons.Outlined.Search, null, Modifier.size(18.dp)); Spacer(Modifier.size(6.dp))
                Text(if (w.downloadable) "Descarcă" else "Caută fișierele")
            }
            OutlinedButton(onClick = { vm.openWorkInBooks(w); onDismiss() }, modifier = Modifier.fillMaxWidth().padding(top = 8.dp)) {
                Text(if (w.isArticle) "Deschide în Articole" else "Alege sursa în Cărți")
            }
        }
    }
}
