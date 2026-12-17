package io.github.realbasescu.bookdownloader.ui

import android.Manifest
import android.app.Activity
import android.content.pm.PackageManager
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.only
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.Article
import androidx.compose.material.icons.automirrored.outlined.LibraryBooks
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.OpenInBrowser
import androidx.compose.material.icons.outlined.Storefront
import androidx.compose.material.icons.automirrored.outlined.MenuBook
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.outlined.SystemUpdate
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.NavigationRailItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import io.github.realbasescu.bookdownloader.BuildConfig
import io.github.realbasescu.bookdownloader.DownloadManager
import io.github.realbasescu.bookdownloader.Files
import io.github.realbasescu.bookdownloader.Updater

enum class Tab(val key: String, val label: String, val icon: ImageVector) {
    BOOKS("books", "Cărți", Icons.AutoMirrored.Outlined.MenuBook),
    ARTICLES("articles", "Articole", Icons.AutoMirrored.Outlined.Article),
    BIBLIO("biblio", "Bibliografie", Icons.AutoMirrored.Outlined.LibraryBooks),
    SHOPS("shops", "Librării", Icons.Outlined.Storefront),
    DOWNLOADS("downloads", "Descărcări", Icons.Outlined.Download),
    SETTINGS("settings", "Setări", Icons.Outlined.Settings),
}

/** Cererea permisiunilor la prima descărcare (notificări pe Android 13+, scriere în Download pe Android 8–9). */
class DownloadPermissions(val request: () -> Unit)

@Composable
fun AppRoot(vm: AppViewModel, requestedTab: String?, onTabConsumed: () -> Unit) {
    var tab by rememberSaveable { mutableStateOf(Tab.BOOKS) }
    val tabHistory = remember { mutableStateListOf<Tab>() }
    var lastBackMs by remember { mutableLongStateOf(0L) }
    val ctx = LocalContext.current

    fun navigateTo(next: Tab) {
        if (next != tab) {
            if (tabHistory.lastOrNull() != tab) tabHistory.add(tab)
            if (tabHistory.size > 20) tabHistory.removeAt(0)
            tab = next
        }
    }

    // Handler-ul rădăcină: definit înaintea ecranelor copil ca acestea (sub-taburi, hartă) să aibă prioritate la Înapoi
    BackHandler(enabled = true) {
        when {
            tabHistory.isNotEmpty() -> tab = tabHistory.removeAt(tabHistory.lastIndex)
            tab != Tab.BOOKS -> tab = Tab.BOOKS
            else -> {
                val now = System.currentTimeMillis()
                if (now - lastBackMs < 2000L) {
                    (ctx as? Activity)?.finish()
                } else {
                    lastBackMs = now
                    Toast.makeText(ctx, "Apasă din nou Înapoi pentru a ieși", Toast.LENGTH_SHORT).show()
                }
            }
        }
    }

    LaunchedEffect(requestedTab) {
        if (requestedTab != null) { Tab.entries.firstOrNull { it.key == requestedTab }?.let { navigateTo(it) }; onTabConsumed() }
    }
    LaunchedEffect(vm.navRequest) {
        when (vm.navRequest) {
            "shops" -> navigateTo(Tab.SHOPS)
            "books" -> { navigateTo(Tab.BOOKS); vm.navRequest = null }
            "articles" -> { navigateTo(Tab.ARTICLES); vm.navRequest = null }
        }
    }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { }
    val perms = remember {
        DownloadPermissions {
            val need = buildList {
                if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(ctx, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                    add(Manifest.permission.POST_NOTIFICATIONS)
                if (Build.VERSION.SDK_INT == 29 && ContextCompat.checkSelfPermission(ctx, Manifest.permission.READ_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED)
                    add(Manifest.permission.READ_EXTERNAL_STORAGE)
                if (Build.VERSION.SDK_INT < 29 && ContextCompat.checkSelfPermission(ctx, Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED)
                    add(Manifest.permission.WRITE_EXTERNAL_STORAGE)
            }
            if (need.isNotEmpty()) launcher.launch(need.toTypedArray())
        }
    }
    val active by DownloadManager.activeCount.collectAsState()
    val wide = LocalConfiguration.current.screenWidthDp >= 600

    val content: @Composable (Modifier) -> Unit = { mod ->
        Column(mod.fillMaxSize()) {
            UpdateBanner(vm)
            Box(Modifier.weight(1f)) {
                when (tab) {
                    Tab.BOOKS -> BooksScreen(vm, perms)
                    Tab.ARTICLES -> ArticlesScreen(vm, perms)
                    Tab.BIBLIO -> BiblioScreen(vm, perms)
                    Tab.SHOPS -> ShopsScreen(vm)
                    Tab.DOWNLOADS -> DownloadsScreen()
                    Tab.SETTINGS -> SettingsScreen(vm)
                }
            }
        }
    }

    if (wide) {
        // tablete, telefoane pliabile deschise, ecran pe orizontală: meniul pe lateral
        Scaffold(contentWindowInsets = WindowInsets(0)) { pad ->
            Row(Modifier.fillMaxSize().padding(pad)) {
                NavigationRail(
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                    modifier = Modifier.windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Start + WindowInsetsSides.Vertical)),
                ) {
                    Spacer(Modifier.height(8.dp))
                    Tab.entries.forEach { t ->
                        NavigationRailItem(
                            selected = tab == t, onClick = { navigateTo(t) },
                            icon = { TabIcon(t, active) }, label = { Text(t.label) },
                            colors = NavigationRailItemDefaults.colors(indicatorColor = MaterialTheme.colorScheme.primaryContainer),
                        )
                    }
                }
                content(Modifier.windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.End + WindowInsetsSides.Vertical)))
            }
        }
    } else {
        Scaffold(
            contentWindowInsets = WindowInsets(0),
            bottomBar = {
                NavigationBar(containerColor = MaterialTheme.colorScheme.surfaceContainerLow, tonalElevation = 0.dp) {
                    Tab.entries.forEach { t ->
                        NavigationBarItem(
                            selected = tab == t, onClick = { navigateTo(t) },
                            icon = { TabIcon(t, active) },
                            label = { Text(t.label, maxLines = 1, softWrap = false, overflow = TextOverflow.Visible, style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp, letterSpacing = 0.sp)) },
                            colors = NavigationBarItemDefaults.colors(indicatorColor = MaterialTheme.colorScheme.primaryContainer),
                        )
                    }
                }
            },
        ) { pad -> content(Modifier.padding(pad).statusBarsPadding()) }
    }
}

@Composable
private fun TabIcon(t: Tab, active: Int) {
    if (t == Tab.DOWNLOADS && active > 0) BadgedBox(badge = { Badge { Text("$active") } }) { Icon(t.icon, t.label) }
    else Icon(t.icon, t.label)
}

private fun manualInstall(ctx: android.content.Context, apk: java.io.File) {
    try { ctx.startActivity(Updater.manualInstallIntent(ctx, apk)) }
    catch (e: Exception) { Updater.setStatus(Updater.Status.Error("Nu pot deschide instalatorul: ${e.message}")) }
}

/** Versiune nouă pe GitHub: banda de sus, cu descărcarea în browser ca opțiune principală și instalare în aplicație. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun UpdateBanner(vm: AppViewModel) {
    val st by Updater.status.collectAsState()
    val ctx = LocalContext.current
    var notes by remember { mutableStateOf(false) }
    var needPermission by remember { mutableStateOf(false) }
    val show = st is Updater.Status.Available || st is Updater.Status.Downloading || st is Updater.Status.Installing ||
        (st is Updater.Status.Error && (st as Updater.Status.Error).info != null)
    AnimatedVisibility(show) {
        Card(
            Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp).widthIn(max = ContentMaxWidth),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.primaryContainer),
        ) {
            Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Outlined.SystemUpdate, null, tint = MaterialTheme.colorScheme.primary)
                    Column(Modifier.weight(1f).padding(start = 12.dp)) {
                        when (val s = st) {
                            is Updater.Status.Available -> {
                                Text("Versiune nouă: ${s.info.version}", style = MaterialTheme.typography.titleSmall)
                                Text("Ai ${BuildConfig.VERSION_NAME}. Deschide direct pagina versiunii pe GitHub sau actualizează din aplicație.", style = MaterialTheme.typography.bodySmall, color = LocalExtra.current.soft)
                            }
                            is Updater.Status.Downloading -> Text("Descarc actualizarea ${s.info.version}… ${(s.fraction * 100).toInt()}%", style = MaterialTheme.typography.titleSmall)
                            is Updater.Status.Installing -> Text("Confirmă instalarea în fereastra Android", style = MaterialTheme.typography.titleSmall)
                            is Updater.Status.Error -> Text(s.message, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
                            else -> {}
                        }
                    }
                }
                val s = st
                if (s is Updater.Status.Downloading) LinearProgressIndicator(progress = { s.fraction }, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                val info = when (s) { is Updater.Status.Available -> s.info; is Updater.Status.Error -> s.info; else -> null }
                // după descărcare: instalatorul obișnuit al telefonului, dacă fereastra de confirmare nu apare sau instalarea e refuzată
                val apk = Updater.lastApk?.takeIf { it.exists() && (s is Updater.Status.Installing || s is Updater.Status.Error) }
                if (apk != null && info == null) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                    TextButton(onClick = { manualInstall(ctx, apk) }) { Text("Instalează manual") }
                }
                if (info != null) {
                    val releaseUrl = info.pageUrl.ifBlank { Updater.RELEASES_PAGE }
                    Spacer(Modifier.height(8.dp))
                    FlowRow(
                        Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        if (info.notes.isNotBlank()) TextButton(onClick = { notes = true }) { Text("Ce e nou") }
                        if (apk != null) TextButton(onClick = { manualInstall(ctx, apk) }) { Text("Instalează manual") }
                        else TextButton(onClick = { vm.skipUpdate(info) }) { Text("Mai târziu") }
                        TextButton(onClick = {
                            if (!Updater.canInstall(ctx)) needPermission = true else vm.installUpdate(info)
                        }) { Text(if (s is Updater.Status.Error) "Încearcă din nou" else "În aplicație") }
                        Button(onClick = { Files.openUrl(ctx, releaseUrl) }) {
                            Icon(Icons.Outlined.OpenInBrowser, null, Modifier.padding(end = 6.dp))
                            Text("Descarcă în browser")
                        }
                    }
                    if (notes) AlertDialog(
                        onDismissRequest = { notes = false },
                        title = { Text("Ce e nou în ${info.version}") },
                        text = { Text(info.notes) },
                        confirmButton = { TextButton(onClick = { notes = false }) { Text("Închide") } },
                    )
                    if (needPermission) AlertDialog(
                        onDismissRequest = { needPermission = false },
                        title = { Text("Permite actualizările") },
                        text = { Text("Ca să se poată actualiza singură, aplicația are nevoie de permisiunea „Instalează aplicații necunoscute”. Se cere o singură dată: activeaz-o în ecranul care se deschide, apoi revino și apasă din nou „Actualizează”.") },
                        confirmButton = { TextButton(onClick = { needPermission = false; ctx.startActivity(Updater.unknownSourcesIntent(ctx)) }) { Text("Deschide setarea") } },
                        dismissButton = { TextButton(onClick = { needPermission = false }) { Text("Renunță") } },
                    )
                }
            }
        }
    }
}
