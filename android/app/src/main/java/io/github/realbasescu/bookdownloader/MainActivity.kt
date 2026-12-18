package io.github.realbasescu.bookdownloader

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.launch
import io.github.realbasescu.bookdownloader.ui.AppRoot
import io.github.realbasescu.bookdownloader.ui.AppTheme
import io.github.realbasescu.bookdownloader.ui.AppViewModel
import io.github.realbasescu.bookdownloader.ui.Palettes

class MainActivity : ComponentActivity() {
    private val vm: AppViewModel by viewModels()
    /** Pagina cerută din notificare („downloads”) sau din „Trimite” (text: DOI sau titlu). */
    val requestedTab = mutableStateOf<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        handle(intent)
        setContent {
            Settings.version.collectAsState().value
            val themeKey = Settings.theme
            val p = Palettes.resolve(themeKey, isSystemInDarkTheme())
            LaunchedEffect(p.key) {
                val scrim = (0xFF000000 or p.bg).toInt()
                enableEdgeToEdge(
                    statusBarStyle = if (p.dark) SystemBarStyle.dark(android.graphics.Color.TRANSPARENT) else SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.TRANSPARENT),
                    navigationBarStyle = if (p.dark) SystemBarStyle.dark(scrim) else SystemBarStyle.light(scrim, scrim),
                )
                window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(scrim))
            }
            AppTheme(themeKey) {
                val tab by requestedTab
                AppRoot(vm, tab) { requestedTab.value = null }
            }
        }
        vm.onStart()
        // confirmarea instalării unei actualizări (vezi Updater.confirm)
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                Updater.confirm.collect { c ->
                    if (c == null) return@collect
                    Updater.confirm.value = null
                    try { startActivity(c) } catch (e: Exception) {
                        val st = Updater.status.value
                        Updater.setStatus(Updater.Status.Error("Nu pot deschide confirmarea instalării (${e.message}); folosește „Instalează manual”.", (st as? Updater.Status.Installing)?.info))
                    }
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        LibraryStore.scanAllFolders()
        (window.decorView as? android.view.ViewGroup)?.let { PageRenderer.attachHost(it) }
    }

    override fun onDestroy() {
        (window.decorView as? android.view.ViewGroup)?.let { PageRenderer.detachHost(it) }
        super.onDestroy()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    private fun handle(intent: Intent?) {
        if (intent == null) return
        intent.getStringExtra("tab")?.let { requestedTab.value = it }
        if (intent.action == Intent.ACTION_SEND && intent.type == "text/plain") {
            val text = intent.getStringExtra(Intent.EXTRA_TEXT)?.trim() ?: return
            val id = SciHub.normalizeId(text)
            if (SciHub.isDoi(id)) {
                vm.articleMode = 0
                vm.doiText = id
                requestedTab.value = "articles"
            } else {
                vm.bookQuery = text.take(200)
                vm.bookColumn = if (TextMatch.isIsbn(text)) "i" else "t,a,s,y,p,i"
                requestedTab.value = "books"
                vm.searchBooks()
            }
        }
    }
}
