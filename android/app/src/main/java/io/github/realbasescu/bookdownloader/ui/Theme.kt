package io.github.realbasescu.bookdownloader.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** O temă: aceleași culori ca în aplicația pentru Windows (Academic, Sci-Hub, Neon, Terminal), plus Dark mode. */
data class Palette(
    val key: String,
    val name: String,
    val description: String,
    val dark: Boolean,
    val bg: Long, val surface: Long, val surface2: Long, val hover: Long, val border: Long,
    val text: Long, val soft: Long, val muted: Long,
    val accent: Long, val accent2: Long, val selection: Long,
    val success: Long, val warning: Long, val danger: Long, val onAccent: Long,
    val heads: FontFamily = FontFamily.Default,
    val body: FontFamily = FontFamily.Default,
    val headWeight: FontWeight = FontWeight.SemiBold,
    val radius: Int = 14,
    val tagline: String = "",
)

object Palettes {
    val academic = Palette(
        "academic", "Academic", "gri-maroniu cald, accent teracotă, titluri cu serife", true,
        0x262624, 0x2B2A27, 0x353430, 0x3F3D38, 0x47453F, 0xF0EEE6, 0xD3CFC4, 0x9E998D,
        0xD97757, 0xC2603F, 0x4A372D, 0x6FCF4F, 0xF2B33D, 0xF2493B, 0xFFFFFF,
        heads = FontFamily.Serif, headWeight = FontWeight.Normal, radius = 12, tagline = "BIBLIOTECĂ · ANTICARIAT",
    )
    val scihub = Palette(
        "scihub", "Sci-Hub", "hârtie veche, roșu-închis și muștar, litere de mașină de scris", false,
        0xDEDAD0, 0xE9E5DC, 0xDCD7CC, 0xD2CBBD, 0xB9B2A3, 0x2B2824, 0x3A3631, 0x66605A,
        0x8B0000, 0x9A6600, 0xE6CF96, 0x2E7D32, 0x9A6700, 0xB71C1C, 0xFFFFFF,
        heads = FontFamily.Monospace, headWeight = FontWeight.Bold, radius = 6, tagline = "emanciparea cunoașterii",
    )
    val neon = Palette(
        "neon", "Neon", "albastru-noapte, accente cyan și violet", true,
        0x0A0E1A, 0x111829, 0x18223A, 0x1E2A47, 0x27324F, 0xE6EAF5, 0xC2C9DE, 0x8590B0,
        0x22D3EE, 0xA855F7, 0x15324A, 0x34D399, 0xFBBF24, 0xF87171, 0x050A14,
        radius = 16, tagline = "L I B G E N · S C I - H U B",
    )
    val terminal = Palette(
        "terminal", "Terminal", "negru, culori de editor de cod, contrast mare", true,
        0x0C0C0C, 0x141414, 0x202020, 0x2C2C2C, 0x3A3A3A, 0xF8F8F2, 0xD6D6CE, 0x9A9A92,
        0x66D9EF, 0xF92672, 0x16343C, 0xA6E22E, 0xE6DB74, 0xFF5C57, 0x0C0C0C,
        heads = FontFamily.Monospace, body = FontFamily.Monospace, headWeight = FontWeight.Medium, radius = 4, tagline = "$ libgen --verify",
    )
    /** Nouă pe telefon: negru adevărat (economisește bateria pe ecranele AMOLED/OLED), accent albastru, contrast mare. */
    val darkMode = Palette(
        "dark", "Dark mode", "negru adevărat pentru ecrane OLED, accent albastru, citire comodă noaptea", true,
        0x000000, 0x121214, 0x1D1D20, 0x29292D, 0x34343A, 0xECECEF, 0xC8C8CE, 0x8E8E96,
        0x8AB4F8, 0xC58AF9, 0x1B2B45, 0x81C995, 0xFDD663, 0xF28B82, 0x0B1A33,
        radius = 18, tagline = "DARK MODE",
    )
    val all = listOf(academic, scihub, neon, terminal, darkMode)

    /** „auto”: Dark mode când telefonul e pe modul întunecat, Sci-Hub (hârtie) când e pe cel luminos. */
    fun resolve(key: String, systemDark: Boolean): Palette =
        if (key == "auto") (if (systemDark) darkMode else scihub) else all.firstOrNull { it.key == key } ?: academic
}

/** Culori în plus față de Material: stările (reușit, atenție, eroare), textul estompat. */
data class Extra(val palette: Palette, val success: Color, val warning: Color, val danger: Color, val muted: Color, val soft: Color, val border: Color)

val LocalExtra = staticCompositionLocalOf { Extra(Palettes.academic, Color.Green, Color.Yellow, Color.Red, Color.Gray, Color.LightGray, Color.DarkGray) }

private fun c(v: Long) = Color(0xFF000000 or v)

private fun scheme(p: Palette): ColorScheme {
    val base = if (p.dark) darkColorScheme() else lightColorScheme()
    return base.copy(
        primary = c(p.accent), onPrimary = c(p.onAccent), primaryContainer = c(p.selection), onPrimaryContainer = c(p.text),
        secondary = c(p.accent2), onSecondary = c(p.onAccent), secondaryContainer = c(p.selection), onSecondaryContainer = c(p.text),
        tertiary = c(p.success), onTertiary = c(p.bg), tertiaryContainer = c(p.surface2), onTertiaryContainer = c(p.text),
        background = c(p.bg), onBackground = c(p.text),
        surface = c(p.bg), onSurface = c(p.text), surfaceVariant = c(p.surface2), onSurfaceVariant = c(p.soft),
        surfaceTint = c(p.accent), inverseSurface = c(p.text), inverseOnSurface = c(p.bg), inversePrimary = c(p.accent2),
        surfaceBright = c(p.hover), surfaceDim = c(p.bg),
        surfaceContainerLowest = c(p.bg), surfaceContainerLow = c(p.surface), surfaceContainer = c(p.surface),
        surfaceContainerHigh = c(p.surface2), surfaceContainerHighest = c(p.hover),
        outline = c(p.muted), outlineVariant = c(p.border),
        error = c(p.danger), onError = c(if (p.dark) p.bg else 0xFFFFFF), errorContainer = c(p.surface2), onErrorContainer = c(p.danger),
        scrim = Color.Black,
    )
}

private fun typography(p: Palette): Typography {
    val t = Typography()
    fun h(s: TextStyle) = s.copy(fontFamily = p.heads, fontWeight = p.headWeight)
    fun b(s: TextStyle) = s.copy(fontFamily = p.body)
    return t.copy(
        displaySmall = h(t.displaySmall), headlineLarge = h(t.headlineLarge), headlineMedium = h(t.headlineMedium),
        headlineSmall = h(t.headlineSmall), titleLarge = h(t.titleLarge.copy(fontSize = 22.sp)),
        titleMedium = h(t.titleMedium.copy(fontSize = 17.sp, lineHeight = 22.sp)),
        titleSmall = b(t.titleSmall), bodyLarge = b(t.bodyLarge), bodyMedium = b(t.bodyMedium), bodySmall = b(t.bodySmall),
        labelLarge = b(t.labelLarge), labelMedium = b(t.labelMedium), labelSmall = b(t.labelSmall),
    )
}

@Composable
fun AppTheme(themeKey: String, content: @Composable () -> Unit) {
    val p = Palettes.resolve(themeKey, isSystemInDarkTheme())
    val r = p.radius
    val extra = Extra(p, c(p.success), c(p.warning), c(p.danger), c(p.muted), c(p.soft), c(p.border))
    CompositionLocalProvider(LocalExtra provides extra) {
        MaterialTheme(
            colorScheme = scheme(p),
            typography = typography(p),
            shapes = Shapes(
                extraSmall = RoundedCornerShape((r / 3).dp), small = RoundedCornerShape((r / 2).dp), medium = RoundedCornerShape(r.dp),
                large = RoundedCornerShape((r + 4).dp), extraLarge = RoundedCornerShape((r + 10).dp),
            ),
            content = content,
        )
    }
}

/** Culorile temei ca text hex, pentru pagina hărții. */
fun Palette.mapTheme(): org.json.JSONObject {
    fun hex(v: Long) = "#%06x".format(v)
    val site = if (dark) "#38bdf8" else "#0284c7"
    val noSite = if (dark) "#fb923c" else "#ea580c"
    return org.json.JSONObject().put("type", "theme").put("dark", dark).put(
        "colors", org.json.JSONObject()
            .put("bg", hex(bg)).put("surface", hex(surface)).put("surface2", hex(surface2)).put("hover", hex(hover))
            .put("border", hex(border)).put("text", hex(text)).put("soft", hex(soft)).put("muted", hex(muted))
            .put("accent", hex(accent)).put("accent2", hex(accent2)).put("onAccent", hex(onAccent))
            .put("site", site).put("nosite", noSite).put("danger", hex(danger))
    ).put("font", if (body == FontFamily.Monospace) "monospace" else "sans-serif")
}
