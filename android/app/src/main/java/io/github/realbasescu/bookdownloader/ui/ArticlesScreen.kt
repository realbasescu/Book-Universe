package io.github.realbasescu.bookdownloader.ui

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
import androidx.compose.foundation.layout.heightIn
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
import androidx.compose.material.icons.outlined.Translate
import androidx.compose.material.icons.outlined.ContentCopy
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Science
import androidx.compose.material.icons.outlined.Stop
import androidx.compose.material.icons.outlined.Tune
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.realbasescu.bookdownloader.Article
import io.github.realbasescu.bookdownloader.ArticleSearch
import io.github.realbasescu.bookdownloader.BrowserTrack
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Fmt
import io.github.realbasescu.bookdownloader.Http
import io.github.realbasescu.bookdownloader.Settings

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ArticlesScreen(vm: AppViewModel, perms: DownloadPermissions) {
    var detail by remember { mutableStateOf<Article?>(null) }
    var showSources by remember { mutableStateOf(false) }
    var showLangs by remember { mutableStateOf(false) }
    val modeHistory = remember { mutableStateListOf<Int>() }
    Settings.version.collectAsState().value

    BackHandler(enabled = modeHistory.isNotEmpty()) {
        vm.articleMode = modeHistory.removeAt(modeHistory.lastIndex)
    }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = ContentMaxWidth).fillMaxSize()) {
            Row(Modifier.padding(start = 16.dp, end = 8.dp, top = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Articole", style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                if (vm.articleMode == 1) AssistChip(onClick = { showSources = true }, label = run { val t = "Surse: ${Settings.articleSources.size}"; { Text(t) } }, leadingIcon = { Icon(Icons.Outlined.Tune, null, Modifier.size(18.dp)) })
            }
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
                listOf("După DOI", "Căutare").forEachIndexed { i, label ->
                    SegmentedButton(
                        selected = vm.articleMode == i,
                        onClick = {
                            if (i != vm.articleMode) {
                                if (modeHistory.lastOrNull() != vm.articleMode) modeHistory.add(vm.articleMode)
                                if (modeHistory.size > 10) modeHistory.removeAt(0)
                                vm.articleMode = i
                            }
                        },
                        shape = SegmentedButtonDefaults.itemShape(i, 2),
                    ) { Text(label) }
                }
            }
            if (vm.articleMode == 0) DoiPane(vm, perms) else {
                SearchField(vm.articleQuery, { vm.articleQuery = it }, "Temă, titlu sau autor", { vm.searchArticles() }, Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
                Spacer(Modifier.height(6.dp))
                ChipRow(ArticleSearch.MODES, vm.articleSearchMode, { vm.articleSearchMode = it })
                Row(Modifier.padding(horizontal = 16.dp)) {
                    AssistChip(onClick = { showLangs = true }, label = run { val t = "Limbi: " + langsText(Settings.articleLangs, "orice limbă"); { Text(t) } },
                        leadingIcon = { Icon(Icons.Outlined.Translate, null, Modifier.size(18.dp)) })
                }
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Switch(checked = vm.onlyPdf, onCheckedChange = { vm.onlyPdf = it })
                    Text("Doar cu PDF liber", Modifier.padding(start = 10.dp).weight(1f), style = MaterialTheme.typography.bodyMedium)
                    if (vm.articleBusy) OutlinedButton(onClick = { vm.stopArticles() }) { Icon(Icons.Outlined.Stop, null) }
                    else Button(onClick = { vm.searchArticles() }, enabled = vm.articleQuery.isNotBlank()) { Text("Caută") }
                }
                BusyBar(vm.articleBusy)
                StatusLine(vm.articleStatus, vm.articleErrors)
                if (vm.articles.isEmpty() && !vm.articleBusy) EmptyState(
                    Icons.Outlined.Science,
                    if (vm.articleSearched) "Niciun articol găsit" else "Caută articole științifice",
                    if (vm.articleSearched) "Încearcă alte cuvinte sau dezactivează „Doar cu PDF liber”." else "În Crossref, OpenAlex, CORE și DOAJ. Un articol se descarcă întâi din sursa liberă, apoi de pe pagina lui, apoi după DOI.",
                )
                LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 4.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(vm.articles, key = { it.key + "|" + it.source + "|" + it.rank }) { a ->
                        ArticleCard(a, vm.articleRev, { detail = a }) { perms.request(); vm.downloadArticle(a) }
                    }
                }
            }
        }
    }
    detail?.let { a -> ArticleSheet(a, { detail = null }) { perms.request(); vm.downloadArticle(a); detail = null } }
    if (showLangs) LangSheet("Limbile articolelor",
        "La „Temă”, căutarea se traduce în limbile bifate și rămân doar articolele pe temă, în aceste limbi. La titlu și autor rămâne doar filtrul de limbă. Nimic bifat = orice limbă, fără traducere.",
        Settings.articleLangs, { Settings.articleLangs = it }) { showLangs = false }
    if (showSources) ModalBottomSheet(onDismissRequest = { showSources = false }) {
        Settings.version.collectAsState().value
        Column(Modifier.padding(bottom = 16.dp).navigationBarsPadding()) {
            Text("Unde caut articole", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(horizontal = 20.dp))
            ArticleSearch.ALL_SOURCES.forEach { s ->
                val on = s in Settings.articleSources
                Row(Modifier.fillMaxWidth().clickable { Settings.articleSources = if (on) Settings.articleSources - s else Settings.articleSources + s }.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = on, onCheckedChange = null, modifier = Modifier.padding(12.dp))
                    Text(s, style = MaterialTheme.typography.bodyLarge)
                }
            }
        }
    }
}

@Composable
private fun DoiPane(vm: AppViewModel, perms: DownloadPermissions) {
    val clip = LocalClipboardManager.current
    Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 16.dp)) {
        OutlinedTextField(
            value = vm.doiText, onValueChange = { vm.doiText = it },
            modifier = Modifier.fillMaxWidth().heightIn(min = 140.dp),
            placeholder = { Text("10.1038/nature12373\nhttps://doi.org/…\nPMID sau link de editură\n(câte unul pe linie)") },
            shape = MaterialTheme.shapes.large,
            colors = OutlinedTextFieldDefaults.colors(unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainerLow, focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerLow),
        )
        Row(Modifier.fillMaxWidth().padding(vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = { clip.getText()?.text?.let { t -> vm.doiText = (vm.doiText.trim() + "\n" + t.trim()).trim() } }) {
                Icon(Icons.Outlined.ContentPaste, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Lipește")
            }
            Button(onClick = { perms.request(); if (vm.downloadDois() > 0) vm.doiText = "" }, enabled = vm.doiText.isNotBlank(), modifier = Modifier.weight(1f)) {
                Icon(Icons.Outlined.Download, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Descarcă PDF")
            }
        }
        Text(
            "Ordinea: PDF-ul liber (revista, depozitul universității), apoi oglinzile Sci-Hub, iar ce nu e pe Sci-Hub (cărți, lucrări de după 2021) se caută după titlu în LibGen, Randombook și Anna's Archive. Numele fișierului vine de la Crossref.\n\nPoți trimite un DOI direct din browser: Partajează → Book Downloader.",
            style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.muted, modifier = Modifier.padding(top = 8.dp, bottom = 24.dp),
        )
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ArticleCard(a: Article, @Suppress("UNUSED_PARAMETER") rev: Int, onOpen: () -> Unit, onDownload: () -> Unit) {
    val x = LocalExtra.current
    Card(Modifier.fillMaxWidth().clickable(onClick = onOpen), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
        Row(Modifier.padding(start = 14.dp, top = 12.dp, bottom = 12.dp, end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(a.title, style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                if (a.authors.isNotEmpty()) Text(a.authorsText, style = MaterialTheme.typography.bodyMedium, color = x.soft, maxLines = 1, overflow = TextOverflow.Ellipsis)
                val meta = listOfNotNull(a.venue.ifEmpty { null }, a.year?.toString()).joinToString(" · ")
                if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(6.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    when {
                        a.check != null -> Tag(a.check!!, MaterialTheme.colorScheme.primary)
                        a.oaUrl != null -> Tag(if (a.verified) "PDF verificat" else "PDF liber", x.success, strong = true)
                        a.doi.isNotEmpty() -> Tag("DOI", MaterialTheme.colorScheme.primary, strong = true)
                        else -> Tag("doar pagină", x.warning)
                    }
                    if (a.citations > 0) Tag("${a.citations} citări")
                    Tag(a.source)
                    if (a.language.isNotEmpty()) Tag(Fmt.language(a.language))
                }
            }
            FilledTonalIconButton(onClick = onDownload, modifier = Modifier.padding(start = 4.dp)) {
                Icon(if (a.oaUrl != null || a.doi.isNotEmpty()) Icons.Outlined.Download else Icons.Outlined.OpenInBrowser, "Descarcă")
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ArticleSheet(a: Article, onDismiss: () -> Unit, onDownload: () -> Unit) {
    val ctx = LocalContext.current
    val x = LocalExtra.current
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Settings.version.collectAsState().value
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp).navigationBarsPadding()) {
            Text(a.title, style = MaterialTheme.typography.titleLarge)
            if (a.authors.isNotEmpty()) Text(a.authors.joinToString(", "), style = MaterialTheme.typography.bodyMedium, color = x.soft, modifier = Modifier.padding(top = 4.dp))
            val meta = listOfNotNull(a.venue.ifEmpty { null }, a.publisher.ifEmpty { null }, a.year?.toString(), if (a.doi.isNotEmpty()) "DOI " + a.doi else null).joinToString(" · ")
            if (meta.isNotEmpty()) Text(meta, style = MaterialTheme.typography.bodySmall, color = x.muted, modifier = Modifier.padding(top = 6.dp))
            if (a.note.isNotEmpty()) Text(a.note, style = MaterialTheme.typography.bodySmall, color = x.muted)
            Spacer(Modifier.height(14.dp))
            Button(onClick = onDownload, modifier = Modifier.fillMaxWidth()) {
                Icon(Icons.Outlined.Download, null); Spacer(Modifier.width(8.dp))
                Text(if (a.oaUrl != null || a.doi.isNotEmpty()) "Descarcă PDF" else "Deschide pagina")
            }
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = {
                    copy(ctx, (if (a.authors.isNotEmpty()) a.authors.take(6).joinToString(", ") + (if (a.authors.size > 6) " et al." else "") + ". " else "") +
                        (a.year?.let { "($it). " } ?: "") + a.title + ". " + (if (a.venue.isNotEmpty()) a.venue + ". " else "") +
                        (if (a.doi.isNotEmpty()) "https://doi.org/" + a.doi else a.pageUrl ?: ""))
                }, modifier = Modifier.weight(1f)) { Icon(Icons.Outlined.ContentCopy, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Referința") }
                OutlinedButton(onClick = {
                    val u = a.pageUrl ?: a.oaUrl
                    BrowserTrack.trackArticle(a, u)
                    Files.openUrl(ctx, u)
                }, enabled = (a.pageUrl ?: a.oaUrl) != null, modifier = Modifier.weight(1f)) {
                    Icon(Icons.Outlined.OpenInBrowser, null, Modifier.size(18.dp)); Spacer(Modifier.width(6.dp)); Text("Pagina")
                }
            }
            a.oaUrl?.let { Text("PDF liber: " + Http.hostOf(it), style = MaterialTheme.typography.bodySmall, color = x.success, modifier = Modifier.padding(top = 8.dp)) }
            if (a.abstract.isNotEmpty()) {
                Text("Rezumat", style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(top = 16.dp, bottom = 4.dp))
                Text(a.abstract, style = MaterialTheme.typography.bodyMedium, color = x.soft)
            }
        }
    }
}
