using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>O temă: culori, fonturi și cât de rotunjite sunt colțurile.</summary>
    public class Palette
    {
        public string Key, Name, Description;
        public int Bg, Sidebar, Surface, SurfaceAlt, Surface2, Hover, Border, Text, TextSoft, Muted,
                   Accent, Accent2, Selection, Success, Warning, Danger, OnAccent;
        public string[] UiFonts, UiBoldFonts, HeadFonts, MonoFonts;
        public FontStyle HeadStyle = FontStyle.Regular;
        public float Radius = 1f;          // factor pentru colțuri (1 = rotunjit, 0.3 = aproape drept)
        public float UiSize = 9.75f;
        public string Tagline;             // textul mic de sub numele aplicației
        public bool Flat;                  // butoane și accente cu culoare plină, fără gradient
        public bool SerifHeads;            // titluri cu serife, nu îngroșate
        public float HeadScale = 1f;       // mărimea titlurilor (1 = normală)
        public int IconBadge = -1;         // culoarea insignei din iconiță, dacă diferă de Accent2 (-1 = automată)
    }

    /// <summary>
    /// Tema personalizată: cinci culori, fontul, mărimea, gradient sau culoare plină, colțuri.
    /// Restul culorilor (margini, suprafețe, text estompat, selecție) se calculează din ele.
    /// Se salvează ca „cheie:valoare;…” în settings.ini.
    /// </summary>
    public class CustomSpec
    {
        public string Base = "neon";
        public int Bg = 0x0A0E1A, Surface = 0x111829, Text = 0xE6EAF5, Accent = 0x22D3EE, Accent2 = 0xA855F7;
        public string Font = "Segoe UI", HeadFont = "";
        public float Size = 9.75f;
        public bool Flat;
        public int Sidebar = -1;          // culoarea barei laterale; -1 = automată (din fundal)
        public float Radius = 1f;         // colțuri: 0.2 drepte … 1.6 foarte rotunjite
        public int Border = 1;            // margini: 0 subtile, 1 normale, 2 pronunțate
        public float HeadScale = 1f;      // mărimea titlurilor
        public string Tagline = "";       // textul mic de sub numele aplicației
        public string Name = "";          // numele temei, ales de utilizator („Personalizată” dacă e gol)
        public string Key = Theme.CustomKey;   // „custom”, „custom-2”…: pot fi mai multe teme personalizate

        public CustomSpec Clone() { return (CustomSpec)MemberwiseClone(); }

        /// <summary>Toate temele personalizate salvate (în setări, despărțite prin „||”).</summary>
        public static List<CustomSpec> ParseAll(string s)
        {
            var list = new List<CustomSpec>();
            foreach (var part in (s ?? "").Split(new[] { "||" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var c = Parse(part);
                if (c == null || list.Any(x => x.Key == c.Key)) continue;
                list.Add(c);
            }
            return list;
        }

        public static string JoinAll(IEnumerable<CustomSpec> specs) { return string.Join("||", specs.Select(x => x.ToString())); }

        public static CustomSpec FromPalette(Palette p)
        {
            return new CustomSpec
            {
                Base = p.Key, Bg = p.Bg, Surface = p.Surface, Text = p.Text, Accent = p.Accent, Accent2 = p.Accent2,
                Font = p.UiFonts[0], HeadFont = p.SerifHeads ? p.HeadFonts[0] : "", Size = p.UiSize, Flat = p.Flat,
                Sidebar = p.Sidebar, Radius = p.Radius, HeadScale = p.HeadScale, Tagline = Theme.IsCustom(p.Key) ? "" : (p.Tagline ?? "")
            };
        }

        public override string ToString()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            return "base:" + Base + ";bg:" + Bg.ToString("X6") + ";surface:" + Surface.ToString("X6") + ";text:" + Text.ToString("X6") +
                   ";accent:" + Accent.ToString("X6") + ";accent2:" + Accent2.ToString("X6") + ";font:" + Font + ";head:" + HeadFont +
                   ";size:" + Size.ToString(ci) + ";flat:" + (Flat ? 1 : 0) + ";square:" + (Radius < 0.5f ? 1 : 0) +
                   ";sidebar:" + (Sidebar < 0 ? "auto" : Sidebar.ToString("X6")) + ";radius:" + Radius.ToString(ci) + ";border:" + Border +
                   ";heads:" + HeadScale.ToString(ci) + ";key:" + Key + ";name:" + Clean(Name) + ";tagline:" + Clean(Tagline);
        }

        static string Clean(string v) { return (v ?? "").Replace(";", ",").Replace("|", "/").Replace("\r", "").Replace("\n", " ");
        }

        public static CustomSpec Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var c = new CustomSpec();
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            float f;
            foreach (var part in s.Split(';'))
            {
                int i = part.IndexOf(':');
                if (i <= 0) continue;
                string k = part.Substring(0, i).Trim(), v = part.Substring(i + 1).Trim();
                int hex;
                bool isHex = int.TryParse(v, System.Globalization.NumberStyles.HexNumber, ci, out hex);
                switch (k)
                {
                    case "base": c.Base = v; break;
                    case "bg": if (isHex) c.Bg = hex; break;
                    case "surface": if (isHex) c.Surface = hex; break;
                    case "text": if (isHex) c.Text = hex; break;
                    case "accent": if (isHex) c.Accent = hex; break;
                    case "accent2": if (isHex) c.Accent2 = hex; break;
                    case "font": if (v.Length > 0) c.Font = v; break;
                    case "head": c.HeadFont = v; break;
                    case "size": if (float.TryParse(v, System.Globalization.NumberStyles.Float, ci, out f) && f >= 8 && f <= 14) c.Size = f; break;
                    case "flat": c.Flat = v == "1"; break;
                    case "square": if (v == "1") c.Radius = 0.2f; break;   // versiunile vechi: doar „colțuri drepte”
                    case "radius": if (float.TryParse(v, System.Globalization.NumberStyles.Float, ci, out f) && f >= 0 && f <= 2) c.Radius = f; break;
                    case "sidebar": c.Sidebar = isHex && v != "auto" ? hex : -1; break;
                    case "border": int bl; if (int.TryParse(v, out bl) && bl >= 0 && bl <= 2) c.Border = bl; break;
                    case "heads": if (float.TryParse(v, System.Globalization.NumberStyles.Float, ci, out f) && f >= 0.7f && f <= 1.5f) c.HeadScale = f; break;
                    case "tagline": c.Tagline = v; break;
                    case "name": c.Name = v; break;
                    case "key": if (Theme.IsCustom(v)) c.Key = v; break;
                }
            }
            return c;
        }
    }

    /// <summary>Paleta curentă, fonturile și utilitarele de desen. Culorile se schimbă la schimbarea temei.</summary>
    public static class Theme
    {
        public static Color Bg, Sidebar, Surface, SurfaceAlt, Surface2, Hover, Border, Text, TextSoft, Muted,
                            Accent, Accent2, Selection, Success, Warning, Danger, OnAccent;
        public static float RadiusScale = 1f;
        public static Palette Current;
        public static event Action Changed;

        public const string CustomKey = "custom";

        public static Palette[] Palettes =
        {
            new Palette
            {
                Key = "academic", Name = "Academic", Description = "gri-maroniu cald, accent teracotă, titluri cu serife",
                Bg = 0x262624, Sidebar = 0x1F1E1D, Surface = 0x2B2A27, SurfaceAlt = 0x2F2E2B, Surface2 = 0x353430,
                Hover = 0x3F3D38, Border = 0x47453F, Text = 0xF0EEE6, TextSoft = 0xD3CFC4, Muted = 0x9E998D,
                Accent = 0xD97757, Accent2 = 0xC2603F, Selection = 0x4A372D, Success = 0x6FCF4F, Warning = 0xF2B33D,
                Danger = 0xF2493B, OnAccent = 0xFFFFFF, SerifHeads = true,
                UiFonts = new[] { "Segoe UI" }, UiBoldFonts = new[] { "Segoe UI Semibold" },
                HeadFonts = new[] { "Georgia", "Cambria", "Times New Roman" }, MonoFonts = new[] { "Cascadia Mono", "Consolas" },
                HeadStyle = FontStyle.Regular, Radius = 0.75f, Tagline = "BIBLIOTECĂ  ·  ANTICARIAT"
            },
            new Palette
            {
                // după sci-hub: hârtie (îngălbenită, ca să nu orbească), text gri-închis, roșu-închis (#8B0000) la butoane și titluri,
                // galben-muștar (#E8A202) la evidențieri, litere de mașină de scris, colțuri abia rotunjite, fără gradient
                Key = "scihub", Name = "Sci-Hub", Description = "hârtie veche, roșu-închis și muștar, litere de mașină de scris",
                // hârtie îngălbenită, nu albă: aceeași estetică, mai puțin luminoasă
                Bg = 0xDEDAD0, Sidebar = 0xD5D0C4, Surface = 0xE9E5DC, SurfaceAlt = 0xE3DFD5, Surface2 = 0xDCD7CC,
                Hover = 0xD2CBBD, Border = 0xB9B2A3, Text = 0x2B2824, TextSoft = 0x3A3631, Muted = 0x66605A,
                Accent = 0x8B0000, Accent2 = 0x9A6600, Selection = 0xE6CF96, Success = 0x2E7D32, Warning = 0x9A6700,
                Danger = 0xB71C1C, OnAccent = 0xFFFFFF, Flat = true,
                UiFonts = new[] { "Segoe UI" }, UiBoldFonts = new[] { "Segoe UI Semibold" },
                HeadFonts = new[] { "Courier New", "Courier Prime" }, MonoFonts = new[] { "Consolas", "Cascadia Mono" },
                HeadStyle = FontStyle.Bold, SerifHeads = true, Radius = 0.35f, UiSize = 9.5f, Tagline = "emanciparea cunoașterii", IconBadge = 0xE8A202
            },
            new Palette
            {
                Key = "neon", Name = "Neon", Description = "albastru-noapte, accente cyan și violet",
                Bg = 0x0A0E1A, Sidebar = 0x0C1222, Surface = 0x111829, SurfaceAlt = 0x141C30, Surface2 = 0x18223A,
                Hover = 0x1E2A47, Border = 0x27324F, Text = 0xE6EAF5, TextSoft = 0xC2C9DE, Muted = 0x8590B0,
                Accent = 0x22D3EE, Accent2 = 0xA855F7, Selection = 0x15324A, Success = 0x34D399, Warning = 0xFBBF24,
                Danger = 0xF87171, OnAccent = 0x050A14,
                UiFonts = new[] { "Segoe UI" }, UiBoldFonts = new[] { "Segoe UI Semibold" },
                HeadFonts = new[] { "Segoe UI Semibold" }, MonoFonts = new[] { "Cascadia Mono", "Consolas" },
                Radius = 1f, Tagline = "L I B G E N  ·  S C I - H U B"
            },
            new Palette
            {
                Key = "terminal", Name = "Terminal", Description = "negru, culori de editor de cod, contrast mare, fără gradient",
                Bg = 0x0C0C0C, Sidebar = 0x050505, Surface = 0x141414, SurfaceAlt = 0x191919, Surface2 = 0x202020,
                Hover = 0x2C2C2C, Border = 0x3A3A3A, Text = 0xF8F8F2, TextSoft = 0xD6D6CE, Muted = 0x9A9A92,
                Accent = 0x66D9EF, Accent2 = 0xF92672, Selection = 0x16343C, Success = 0xA6E22E, Warning = 0xE6DB74,
                Danger = 0xFF5C57, OnAccent = 0x0C0C0C, Flat = true,
                UiFonts = new[] { "Cascadia Mono", "Consolas" }, UiBoldFonts = new[] { "Cascadia Mono SemiBold", "Cascadia Code SemiBold", "Consolas" },
                HeadFonts = new[] { "Cascadia Mono SemiBold", "Cascadia Code SemiBold", "Consolas" }, MonoFonts = new[] { "Cascadia Mono", "Consolas" },
                HeadStyle = FontStyle.Regular, Radius = 0.25f, UiSize = 9.25f, Tagline = "$ libgen --verify"
            },
        };

        public static float K = 1f;
        public static int S(int v) { return (int)Math.Round(v * K); }
        public static float Sf(float v) { return v * K; }

        public static Font UI, UIBold, Small, SmallBold, H1, H2, Title, Input, Mono, Icons, IconsLarge, IconsSmall, IconsHuge;

        public static void Init()
        {
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) K = Math.Max(1f, g.DpiX / 96f); } catch { K = 1f; }
            Icons = Pick(10.5f, FontStyle.Regular, "Segoe Fluent Icons", "Segoe MDL2 Assets");
            IconsLarge = Pick(13f, FontStyle.Regular, "Segoe Fluent Icons", "Segoe MDL2 Assets");
            IconsSmall = Pick(7.5f, FontStyle.Regular, "Segoe Fluent Icons", "Segoe MDL2 Assets");
            IconsHuge = Pick(28f, FontStyle.Regular, "Segoe Fluent Icons", "Segoe MDL2 Assets");
            Apply(Palettes[0].Key, false);
        }

        /// <summary>Construiește paleta personalizată din cele cinci culori alese; restul se derivă.</summary>
        public static Palette BuildCustom(CustomSpec c)
        {
            Color bg = Hex(c.Bg), surf = Hex(c.Surface), text = Hex(c.Text), acc = Hex(c.Accent);
            bool dark = Luma(bg) < 0.5;
            Func<Color, int> I = x => (x.R << 16) | (x.G << 8) | x.B;
            var p = new Palette
            {
                Key = IsCustom(c.Key) ? c.Key : CustomKey, Name = string.IsNullOrWhiteSpace(c.Name) ? "Personalizată" : c.Name.Trim(), Description = "temă personalizată",
                Bg = c.Bg, Surface = c.Surface, Text = c.Text, Accent = c.Accent, Accent2 = c.Flat ? c.Accent : c.Accent2,
                Sidebar = c.Sidebar >= 0 ? c.Sidebar : I(Mix(bg, Color.Black, dark ? 0.25f : 0.035f)),
                SurfaceAlt = I(Mix(surf, text, 0.025f)),
                Surface2 = I(Mix(surf, text, dark ? 0.06f : 0.045f)),
                Hover = I(Mix(surf, text, 0.12f)),
                Border = I(Mix(surf, text, new[] { 0.11f, 0.2f, 0.34f }[Math.Max(0, Math.Min(2, c.Border))])),
                TextSoft = I(Mix(text, surf, 0.18f)),
                Muted = I(Mix(text, surf, 0.42f)),
                Selection = I(Mix(surf, acc, dark ? 0.28f : 0.2f)),
                Success = dark ? 0x4ADE80 : 0x15803D,
                Warning = dark ? 0xFACC15 : 0xB45309,
                Danger = dark ? 0xF87171 : 0xDC2626,
                OnAccent = Luma(acc) > 0.55 ? I(Mix(bg, Color.Black, dark ? 0.5f : 0.85f)) : 0xFFFFFF,
                UiFonts = new[] { c.Font, "Segoe UI" },
                UiBoldFonts = new[] { c.Font + " Semibold", c.Font + " SemiBold", c.Font },
                HeadFonts = c.HeadFont.Length > 0 ? new[] { c.HeadFont, "Georgia" } : new[] { c.Font + " Semibold", c.Font + " SemiBold", c.Font },
                MonoFonts = new[] { "Cascadia Mono", "Consolas" },
                SerifHeads = c.HeadFont.Length > 0, UiSize = c.Size, Radius = c.Radius, Flat = c.Flat, HeadScale = c.HeadScale,
                Tagline = string.IsNullOrWhiteSpace(c.Tagline) ? "T E M A   T A" : c.Tagline
            };
            return p;
        }

        /// <summary>Tema e una personalizată („custom”, „custom-2”…)?</summary>
        public static bool IsCustom(string key)
        {
            return key != null && (key == CustomKey || key.StartsWith(CustomKey + "-", StringComparison.Ordinal));
        }

        /// <summary>Cheia unei teme personalizate noi.</summary>
        public static string NextCustomKey()
        {
            if (!Palettes.Any(x => x.Key == CustomKey)) return CustomKey;
            for (int n = 2; ; n++) if (!Palettes.Any(x => x.Key == CustomKey + "-" + n)) return CustomKey + "-" + n;
        }

        /// <summary>Pune tema personalizată în listă (după cele incluse), înlocuind-o pe cea cu aceeași cheie.</summary>
        public static Palette SetCustom(CustomSpec c)
        {
            var p = BuildCustom(c);
            var list = new System.Collections.Generic.List<Palette>(Palettes);
            int i = list.FindIndex(x => x.Key == p.Key);
            if (i >= 0) list[i] = p; else list.Add(p);
            Palettes = list.ToArray();
            return p;
        }

        /// <summary>Scoate o temă personalizată din listă (ștearsă sau o previzualizare anulată a uneia noi).</summary>
        public static void RemoveCustom(string key)
        {
            Palettes = Palettes.Where(x => x.Key != key).ToArray();
        }

        public static double Luma(Color c) { return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0; }
        public static bool IsDark { get { return Luma(Bg) < 0.5; } }
        /// <summary>A doua culoare a gradientului (aceeași cu Accent în temele „plate”).</summary>
        public static Color GradEnd { get { return Current != null && Current.Flat ? Accent : Accent2; } }

        public static Palette Find(string key)
        {
            foreach (var p in Palettes) if (string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) return p;
            return Palettes[0];
        }

        /// <summary>Activează o temă: schimbă culorile și fonturile, apoi anunță interfața (evenimentul Changed).</summary>
        public static void Apply(string key, bool notify)
        {
            var p = Find(key);
            Current = p;
            Bg = Hex(p.Bg); Sidebar = Hex(p.Sidebar); Surface = Hex(p.Surface); SurfaceAlt = Hex(p.SurfaceAlt);
            Surface2 = Hex(p.Surface2); Hover = Hex(p.Hover); Border = Hex(p.Border); Text = Hex(p.Text);
            TextSoft = Hex(p.TextSoft); Muted = Hex(p.Muted); Accent = Hex(p.Accent); Accent2 = Hex(p.Accent2);
            Selection = Hex(p.Selection); Success = Hex(p.Success); Warning = Hex(p.Warning); Danger = Hex(p.Danger);
            OnAccent = Hex(p.OnAccent);
            RadiusScale = p.Radius;
            float u = p.UiSize;
            UI = Pick(u, FontStyle.Regular, p.UiFonts);
            UIBold = PickBold(u, p.UiBoldFonts);
            Small = Pick(u - 1.25f, FontStyle.Regular, p.UiFonts);
            SmallBold = PickBold(u - 1.75f, p.UiBoldFonts);
            float hs = p.HeadScale <= 0 ? 1f : p.HeadScale;
            H1 = p.SerifHeads ? Pick(20f * hs, p.HeadStyle, p.HeadFonts) : PickBold(18f * hs, p.HeadFonts);
            H2 = p.SerifHeads ? Pick(12.5f * hs, p.HeadStyle, p.HeadFonts) : PickBold(11.5f * hs, p.HeadFonts);
            Title = p.SerifHeads ? Pick(14f * hs, p.HeadStyle, p.HeadFonts) : PickBold(13f * hs, p.HeadFonts);
            Input = Pick(u + 1.25f, FontStyle.Regular, p.UiFonts);
            Mono = Pick(9f, FontStyle.Regular, p.MonoFonts);
            if (notify)
            {
                var h = Changed;
                if (h != null) h();
            }
        }

        /// <summary>Lista de fonturi ale temei curente, în aceeași ordine (pentru înlocuirea lor la schimbarea temei).</summary>
        public static Font[] FontSlots()
        {
            return new[] { UI, UIBold, Small, SmallBold, H1, H2, Title, Input, Mono };
        }

        public static Color[] ColorSlots()
        {
            return new[] { Bg, Sidebar, Surface, SurfaceAlt, Surface2, Hover, Border, Text, TextSoft, Muted,
                           Accent, Accent2, Selection, Success, Warning, Danger, OnAccent };
        }

        static Font Pick(float size, FontStyle style, params string[] names)
        {
            foreach (var n in names)
            {
                var f = new Font(n, size, style);
                if (string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase)) return f;
                f.Dispose();
            }
            return new Font("Segoe UI", size, style);
        }

        /// <summary>Un font „semibold”; dacă familia aleasă nu are variantă semibold separată, folosește stilul Bold.</summary>
        static Font PickBold(float size, params string[] names)
        {
            var f = Pick(size, FontStyle.Regular, names);
            if (f.Name.IndexOf("Semi", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0) return f;
            var b = new Font(f.FontFamily, size, FontStyle.Bold);
            f.Dispose();
            return b;
        }

        public static Color Hex(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        /// <summary>
        /// O culoare de semnalizare (sursă, format, stare) lizibilă pe tema curentă: pe temele închise rămâne cum e,
        /// pe cele deschise se închide până are contrast suficient cu fundalul cardurilor (pastelurile nu se văd pe alb).
        /// </summary>
        public static Color Ink(int rgb)
        {
            var c = Hex(rgb);
            if (IsDark) return c;
            for (int i = 0; i < 12 && Contrast(c, Surface) < 4.2; i++) c = Mix(c, Color.Black, 0.12f);
            return c;
        }

        static double Lin(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }

        /// <summary>
        /// Culorile iconiței pentru tema curentă. Temele închise: plăcuța în nuanța fundalului, cu margine și insignă
        /// în culoarea de accent. Temele deschise: plăcuța în culoarea de accent (închisă), insigna în a doua culoare.
        /// </summary>
        public static AppIcon.Colors IconColors()
        {
            Color white = Color.FromArgb(0xFA, 0xF8, 0xF3);
            var c = new AppIcon.Colors { Page = white };
            if (IsDark)
            {
                c.TileTop = Mix(Surface2, Accent, 0.14f);
                c.TileBottom = Mix(Sidebar, Color.Black, 0.2f);
                c.Edge = Color.FromArgb(170, Mix(Accent, Color.White, 0.25f));
                c.PageShade = Mix(white, Accent, 0.16f);
                c.Lines = Mix(Accent, Surface, 0.25f);
                c.Badge = Accent;
                c.Arrow = Luma(Accent) > 0.55 ? Mix(Sidebar, Color.Black, 0.3f) : Color.White;
            }
            else
            {
                Color ink = Luma(Accent) < 0.45 ? Accent : Text;
                Color second = Current != null && Current.Flat && Accent2.ToArgb() == Accent.ToArgb() ? Text : Accent2;
                c.TileTop = Mix(ink, Color.White, 0.12f);
                c.TileBottom = Mix(ink, Color.Black, 0.3f);
                c.Edge = Color.FromArgb(120, Color.White);
                c.PageShade = Mix(white, second, 0.18f);
                c.Lines = Mix(ink, white, 0.45f);
                c.Badge = Current != null && Current.IconBadge >= 0 ? Hex(Current.IconBadge) : second;
                c.Arrow = Luma(c.Badge) > 0.6 ? c.TileBottom : Color.White;
            }
            c.BadgeEdge = c.TileBottom;
            return c;
        }

        /// <summary>Raportul de contrast WCAG dintre două culori (1–21).</summary>
        public static double Contrast(Color a, Color b)
        {
            double la = 0.2126 * Lin(a.R) + 0.7152 * Lin(a.G) + 0.0722 * Lin(a.B), lb = 0.2126 * Lin(b.R) + 0.7152 * Lin(b.G) + 0.0722 * Lin(b.B);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb(255, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            // Pill-urile și comutatoarele (rază = jumătate din înălțime) rămân rotunde; restul urmează tema.
            if (radius < Math.Min(r.Width, r.Height) / 2 - 0.5f) radius *= RadiusScale;
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static LinearGradientBrush AccentBrush(RectangleF r, float alpha)
        {
            int a = (int)(255 * alpha);
            return new LinearGradientBrush(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2),
                Color.FromArgb(a, Accent), Color.FromArgb(a, GradEnd), LinearGradientMode.Horizontal);
        }

        // ---------------------------------------------------------------- Windows: bară de titlu și scrollbar-uri întunecate
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        public static void DarkTitleBar(Form f)
        {
            try
            {
                int on = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);
                int caption = ColorRef(Sidebar); DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);
                int text = ColorRef(Text); DwmSetWindowAttribute(f.Handle, 36, ref text, 4);
                int border = ColorRef(Border); DwmSetWindowAttribute(f.Handle, 34, ref border, 4);
            }
            catch { }
        }

        public static void DarkScrollbars(Control c)
        {
            EventHandler apply = (s, e) => { try { SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null); } catch { } };
            if (c.IsHandleCreated) apply(c, EventArgs.Empty);
            c.HandleCreated += apply;
            // la schimbarea temei (deschisă ↔ închisă) barele de derulare trec și ele pe noua culoare
            Action again = () => { if (!c.IsDisposed && c.IsHandleCreated) { apply(c, EventArgs.Empty); c.Invalidate(true); } };
            Changed += again;
            c.Disposed += (s, e) => Changed -= again;
        }

        public static void Cue(TextBox t, string text)
        {
            EventHandler apply = (s, e) => SendMessage(t.Handle, 0x1501, (IntPtr)1, text); // EM_SETCUEBANNER
            if (t.IsHandleCreated) apply(t, EventArgs.Empty);
            t.HandleCreated += apply;
        }

        public static Label MakeLabel(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, BackColor = Color.Transparent };
        }
    }

    // ==================================================================== butoane
    public enum ButtonKind { Primary, Secondary, Ghost, Danger }

    public class NeonButton : Button
    {
        public ButtonKind Kind;
        string glyph;
        bool hover, down;

        public NeonButton(string text, string glyph, ButtonKind kind)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Kind = kind;
            this.glyph = glyph;
            Text = text;
            Font = kind == ButtonKind.Primary ? Theme.UIBold : Theme.UI;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Margin = new Padding(0, 0, Theme.S(8), 0);
            Height = Theme.S(36);
            Fit();
        }

        public string Glyph { get { return glyph; } set { glyph = value; Fit(); Invalidate(); } }

        bool busy;
        /// <summary>Lucrează în fundal: în locul iconiței se rotește un cerc (butonul rămâne apăsabil, de obicei ca „Oprește”).</summary>
        public bool Busy
        {
            get { return busy; }
            set { if (busy == value) return; busy = value; Spinner.Attach(this, value); Fit(); Invalidate(); }
        }

        public int ExtraWidth;
        public Color TextColor = Color.Empty;   // culoare proprie pentru textul butoanelor Ghost/Secondary (ex. „Salvată” în verde)

        public void Fit()
        {
            int w = TextRenderer.MeasureText(Text ?? "", Font).Width + Theme.S(28) + ExtraWidth;
            if (!string.IsNullOrEmpty(glyph) || busy) w += Theme.S(string.IsNullOrEmpty(Text) ? 6 : 24);
            Width = w;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float alpha = Enabled ? 1f : 0.35f;
            Color fg;
            using (var path = Theme.Round(r, Theme.Sf(8)))
            {
                switch (Kind)
                {
                    case ButtonKind.Primary:
                        using (var b = Theme.AccentBrush(r, alpha)) g.FillPath(b, path);
                        if (hover && Enabled)
                            using (var w = new SolidBrush(Color.FromArgb(down ? 50 : 30, Color.White))) g.FillPath(w, path);
                        fg = Color.FromArgb((int)(255 * alpha), Theme.OnAccent);
                        break;
                    case ButtonKind.Ghost:
                        if (hover && Enabled) using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                        fg = Color.FromArgb((int)(255 * alpha), !TextColor.IsEmpty ? TextColor : hover ? Theme.Accent : Theme.TextSoft);
                        break;
                    default:
                        Color fill = down ? Theme.Hover : hover ? Theme.Mix(Theme.Surface2, Theme.Hover, 0.6f) : Theme.Surface2;
                        Color edge = Kind == ButtonKind.Danger ? (hover ? Theme.Danger : Theme.Mix(Theme.Border, Theme.Danger, 0.35f))
                                                              : (hover || Focused ? Theme.Accent : Theme.Border);
                        using (var b = new SolidBrush(Color.FromArgb((int)(255 * alpha), fill))) g.FillPath(b, path);
                        using (var p = new Pen(Color.FromArgb((int)(255 * alpha), edge))) g.DrawPath(p, path);
                        fg = Color.FromArgb((int)(255 * alpha), Kind == ButtonKind.Danger && hover ? Theme.Danger : Theme.Text);
                        break;
                }
                if (Focused && ShowFocusCues && Kind == ButtonKind.Primary)
                    using (var p = new Pen(Color.FromArgb(160, Color.White), 1.5f)) g.DrawPath(p, path);
            }

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int x = Theme.S(14);
            if (busy)
            {
                float d = Theme.Sf(15);
                float cx = string.IsNullOrEmpty(Text) ? (Width - d) / 2f : x + Theme.Sf(1.5f);
                Spinner.Draw(g, new RectangleF(cx, (Height - d) / 2f, d, d), fg, Theme.Sf(2));
                x += Theme.S(24);
            }
            else if (!string.IsNullOrEmpty(glyph))
            {
                var gr = new Rectangle(x, 0, Theme.S(18), Height);
                if (string.IsNullOrEmpty(Text)) gr = new Rectangle(0, 0, Width, Height);
                TextRenderer.DrawText(g, glyph, Theme.Icons, gr, fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                x += Theme.S(24);
            }
            if (!string.IsNullOrEmpty(Text))
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - Theme.S(8), Height), fg, flags);
        }
    }

    // ==================================================================== panouri rotunjite („carduri”)
    public class Card : Panel
    {
        public Color Fill = Theme.Surface;
        public Color Edge = Theme.Border;
        public bool Glow;

        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Padding = new Padding(Theme.S(16));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.Sf(12)))
            {
                using (var b = new SolidBrush(Fill)) g.FillPath(b, path);
                using (var p = new Pen(Edge)) g.DrawPath(p, path);
            }
            if (Glow)
            {
                // linie neon subțire în partea de sus
                var line = new RectangleF(Theme.Sf(14), 0, Width - Theme.Sf(28), Theme.Sf(2));
                using (var b = Theme.AccentBrush(line, 0.9f)) g.FillRectangle(b, line);
            }
        }
    }

    // ==================================================================== câmpuri de text
    public class InputBox : Panel
    {
        public readonly TextBox Box;
        readonly string glyph;
        bool focused;
        int flashStart = -1;   // Environment.TickCount când a început semnalul roșu („câmpul ăsta trebuie completat”)
        const int FlashMs = 1800;

        /// <summary>Marchează scurt câmpul cu roșu: aici lipsește ceva.</summary>
        public void Flash()
        {
            flashStart = Environment.TickCount;
            Spinner.Attach(this, true);
            Invalidate();
        }

        float FlashLevel()
        {
            if (flashStart < 0) return 0;
            int t = unchecked(Environment.TickCount - flashStart);
            if (t >= FlashMs) { flashStart = -1; Spinner.Attach(this, false); return 0; }
            // trei pulsuri care se sting
            return (float)((0.55 + 0.45 * Math.Cos(t / 1000.0 * Math.PI * 4)) * (1 - (double)t / FlashMs));
        }

        public InputBox(string glyph, bool multiline)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.glyph = glyph;
            BackColor = Theme.Surface2;
            Box = new TextBox
            {
                BorderStyle = BorderStyle.None, BackColor = Theme.Surface2, ForeColor = Theme.Text,
                Font = Theme.UI, Multiline = multiline
            };
            if (multiline) { Box.ScrollBars = ScrollBars.Vertical; Theme.DarkScrollbars(Box); }
            Box.GotFocus += (s, e) => { focused = true; Invalidate(); };
            Box.LostFocus += (s, e) => { focused = false; Invalidate(); };
            Controls.Add(Box);
            Height = Theme.S(multiline ? 120 : 38);
            Cursor = Cursors.IBeam;
            Click += (s, e) => Box.Focus();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int left = Theme.S(string.IsNullOrEmpty(glyph) ? 12 : 38);
            if (Box.Multiline)
                Box.SetBounds(left, Theme.S(10), Width - left - Theme.S(6), Height - Theme.S(18));
            else
            {
                int h = Box.PreferredHeight;
                Box.SetBounds(left, (Height - h) / 2 + 1, Width - left - Theme.S(12), h);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.Sf(9)))
            {
                using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                float fl = FlashLevel();
                if (fl > 0)
                {
                    using (var b = new SolidBrush(Color.FromArgb((int)(40 * fl), Theme.Danger))) g.FillPath(b, path);
                    using (var p = new Pen(Theme.Mix(Theme.Border, Theme.Danger, Math.Min(1f, 0.4f + fl)), 1.8f)) g.DrawPath(p, path);
                }
                else if (focused)
                {
                    using (var p = new Pen(Theme.AccentBrush(r, 1f), 1.6f)) g.DrawPath(p, path);
                }
                else using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
            }
            if (!string.IsNullOrEmpty(glyph))
            {
                var gr = Box.Multiline ? new Rectangle(Theme.S(10), Theme.S(10), Theme.S(20), Theme.S(20)) : new Rectangle(Theme.S(10), 0, Theme.S(20), Height);
                TextRenderer.DrawText(g, glyph, Theme.Icons, gr, focused ? Theme.Accent : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
        }

        public override string Text { get { return Box.Text; } set { Box.Text = value; } }
    }

    // ==================================================================== liste derulante întunecate
    public class DarkCombo : ComboBox
    {
        public DarkCombo()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.Surface2;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            ItemHeight = Theme.S(26);
            Cursor = Cursors.Hand;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
            using (var b = new SolidBrush(sel ? Theme.Selection : Theme.Surface2)) e.Graphics.FillRectangle(b, e.Bounds);
            if (sel)
                using (var a = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y + 3, Theme.S(2), e.Bounds.Height - 6);
            var r = new Rectangle(e.Bounds.X + Theme.S(edit ? 6 : 10), e.Bounds.Y, e.Bounds.Width - Theme.S(12), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, sel ? Theme.Accent : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        bool hover;
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnDropDownClosed(EventArgs e) { Invalidate(); base.OnDropDownClosed(e); }
        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }

        [StructLayout(LayoutKind.Sequential)]
        struct PAINTSTRUCT
        {
            public IntPtr hdc; public bool fErase; public int left, top, right, bottom;
            public bool fRestore, fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
        }
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

        protected override void WndProc(ref Message m)
        {
            const int WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014;
            // Controlul e desenat în întregime aici: desenul nativ (cu animația de hover a săgeții, câteva cadre
            // pe secundă) urmat de al nostru peste el făcea săgeata să pâlpâie alb-albastru.
            if (m.Msg == WM_ERASEBKGND) { m.Result = (IntPtr)1; return; }
            if (m.Msg != WM_PAINT) { base.WndProc(ref m); return; }
            var ps = new PAINTSTRUCT();
            IntPtr hdc = BeginPaint(Handle, ref ps);
            try
            {
                using (var buf = BufferedGraphicsManager.Current.Allocate(hdc, ClientRectangle))
                {
                    PaintControl(buf.Graphics);
                    buf.Render();
                }
            }
            catch { }
            finally { EndPaint(Handle, ref ps); }
            m.Result = IntPtr.Zero;
        }

        void PaintControl(Graphics g)
        {
            var r = ClientRectangle;
            bool active = Focused || DroppedDown;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            using (var b = new SolidBrush(hover && Enabled && !active ? Theme.Mix(Theme.Surface2, Theme.Hover, 0.6f) : Theme.Surface2))
                g.FillRectangle(b, r);
            int aw = SystemInformation.VerticalScrollBarWidth + Theme.S(4);
            var text = new Rectangle(Theme.S(8), 0, r.Width - aw - Theme.S(10), r.Height);
            if (SelectedIndex >= 0)
                TextRenderer.DrawText(g, GetItemText(SelectedItem), Font, text, Enabled ? Theme.Text : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var arrow = new Rectangle(r.Width - aw - 1, 1, aw, r.Height - 2);
            TextRenderer.DrawText(g, "", Theme.IconsSmall, arrow,
                active || hover ? Theme.Accent : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using (var p = new Pen(active ? Theme.Accent : hover ? Theme.Mix(Theme.Border, Theme.Accent, 0.5f) : Theme.Border))
                g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
        }
    }

    // ==================================================================== comutator (în loc de bifă)
    public class ToggleSwitch : CheckBox
    {
        public ToggleSwitch(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = text;
            Font = Theme.UI;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            AutoSize = false;
            Height = Theme.S(30);
            Fit();
            Margin = new Padding(0, Theme.S(4), 0, Theme.S(4));
        }

        public void Fit() { Width = TextRenderer.MeasureText(Text ?? "", Font).Width + Theme.S(62); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float tw = Theme.Sf(40), th = Theme.Sf(22);
            var track = new RectangleF(1, (Height - th) / 2, tw, th);
            using (var path = Theme.Round(track, th / 2))
            {
                if (Checked) using (var b = Theme.AccentBrush(track, 1f)) g.FillPath(b, path);
                else
                {
                    using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                    using (var p = new Pen(Focused ? Theme.Accent : Theme.Border)) g.DrawPath(p, path);
                }
            }
            float k = th - Theme.Sf(6);
            float kx = Checked ? track.Right - k - Theme.Sf(3) : track.X + Theme.Sf(3);
            using (var b = new SolidBrush(Checked ? Theme.OnAccent : Theme.Muted))
                g.FillEllipse(b, kx, track.Y + Theme.Sf(3), k, k);
            TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(tw + Theme.Sf(12)), 0, Width - (int)tw - Theme.S(12), Height),
                Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
    }

    // ==================================================================== listă întunecată, desenată manual
    public class DarkListView : ListView
    {
        public Func<DrawListViewSubItemEventArgs, bool> CustomCell;
        public int FillColumn = -1;
        ListViewItem hot;
        HeaderPainter header;
        bool fitting;

        public DarkListView()
        {
            DoubleBuffered = true;
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            Dock = DockStyle.Fill;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            Theme.DarkScrollbars(this);
            // rânduri mai înalte și aerisite
            SmallImageList = new ImageList { ImageSize = new Size(1, Theme.S(30)) };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var h = SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
            if (h != IntPtr.Zero) { header = new HeaderPainter(this); header.AssignHandle(h); }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (header != null) { header.ReleaseHandle(); header = null; }
            base.OnHandleDestroyed(e);
        }

        // o coloană îngustată de mână: coloana care umple (titlul) ia spațiul rămas, ca să nu rămână un gol la dreapta
        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e)
        {
            base.OnColumnWidthChanged(e);
            int col = FillColumn >= 0 ? FillColumn : Columns.Count - 1;
            if (!fitting && e.ColumnIndex != col && IsHandleCreated) FitColumn();
            if (header != null) header.Repaint();
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref RECT l);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>
        /// Antetul listei: coloanele se desenează în OnDrawColumnHeader, dar zona goală de după ultima coloană o desenează
        /// Windows, în alb. O acoperim cu culoarea temei după fiecare desenare.
        /// </summary>
        sealed class HeaderPainter : NativeWindow
        {
            readonly DarkListView owner;
            public HeaderPainter(DarkListView o) { owner = o; }

            public void Repaint() { if (Handle != IntPtr.Zero) InvalidateRect(Handle, IntPtr.Zero, true); }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0x000F && m.Msg != 0x0014) return;   // WM_PAINT, WM_ERASEBKGND
                try
                {
                    RECT client;
                    if (!GetClientRect(Handle, out client)) return;
                    int right = 0;
                    for (int i = 0; i < owner.Columns.Count; i++)
                    {
                        var r = new RECT();
                        if (SendMessage(Handle, 0x1207, (IntPtr)i, ref r) != IntPtr.Zero) right = Math.Max(right, r.Right);   // HDM_GETITEMRECT
                    }
                    if (right >= client.Right) return;
                    using (var g = Graphics.FromHwnd(Handle))
                    {
                        using (var b = new SolidBrush(Theme.Sidebar)) g.FillRectangle(b, right, 0, client.Right - right, client.Bottom);
                        using (var p = new Pen(Theme.Border)) g.DrawLine(p, right, client.Bottom - 1, client.Right, client.Bottom - 1);
                    }
                }
                catch { }
            }
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.Sidebar)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var r = new Rectangle(e.Bounds.X + Theme.S(10), e.Bounds.Y, e.Bounds.Width - Theme.S(14), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header.Text.ToUpperInvariant(), Theme.SmallBold, r, Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { e.DrawDefault = false; }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            bool sel = e.Item.Selected;
            Color bg = sel ? Theme.Selection : e.Item == hot ? Theme.Mix(Theme.Surface, Theme.Hover, 0.55f)
                : (e.ItemIndex % 2 == 0 ? Theme.Surface : Theme.SurfaceAlt);
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            if (sel && e.ColumnIndex == 0)
                using (var a = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y + Theme.S(4), Theme.S(3), e.Bounds.Height - Theme.S(8));

            if (CustomCell != null && CustomCell(e)) return;

            Color fg = e.Item.ForeColor;
            if (fg == ForeColor || fg.IsEmpty || fg == SystemColors.WindowText) fg = e.ColumnIndex == 0 ? Theme.Text : Theme.TextSoft;
            var r = new Rectangle(e.Bounds.X + Theme.S(10), e.Bounds.Y, e.Bounds.Width - Theme.S(14), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, e.ColumnIndex == 0 ? Theme.UIBold : Font, r, fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var it = GetItemAt(e.X, e.Y);
            if (it == hot) return;
            var old = hot;
            hot = it;
            if (old != null && old.ListView == this) Invalidate(old.Bounds);
            if (hot != null) Invalidate(hot.Bounds);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != null && hot.ListView == this) Invalidate(hot.Bounds);
            hot = null;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitColumn();
        }

        public void FitColumn()
        {
            int col = FillColumn >= 0 ? FillColumn : Columns.Count - 1;
            if (col < 0 || col >= Columns.Count) return;
            int others = 0;
            for (int i = 0; i < Columns.Count; i++) if (i != col) others += Columns[i].Width;
            int w = ClientSize.Width - others - 1;
            fitting = true;
            try { Columns[col].Width = Math.Max(Theme.S(140), w); }
            finally { fitting = false; }
            if (header != null) header.Repaint();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // Tema Windows desenează linii de coloană în zona goală de sub ultimul rând: o acoperim.
            if (m.Msg == 0x000F && Items.Count > 0)
            {
                try
                {
                    int top = Items[Items.Count - 1].Bounds.Bottom;
                    if (top < ClientSize.Height)
                        using (var g = Graphics.FromHwnd(Handle))
                        using (var b = new SolidBrush(BackColor))
                            g.FillRectangle(b, 0, Math.Max(0, top), ClientSize.Width, ClientSize.Height - top);
                }
                catch { }
            }
        }

        public static void Pill(Graphics g, Rectangle cell, string text, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Size ts = TextRenderer.MeasureText(text, Theme.SmallBold);
            var r = new RectangleF(cell.X + Theme.S(10), cell.Y + (cell.Height - Theme.S(22)) / 2f, ts.Width + Theme.S(22), Theme.S(22));
            using (var path = Theme.Round(r, r.Height / 2))
            using (var b = new SolidBrush(Color.FromArgb(38, color)))
            using (var p = new Pen(Color.FromArgb(110, color)))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            float d = Theme.Sf(6);
            using (var b = new SolidBrush(color)) g.FillEllipse(b, r.X + Theme.Sf(8), r.Y + (r.Height - d) / 2, d, d);
            TextRenderer.DrawText(g, text, Theme.SmallBold, new Rectangle((int)(r.X + Theme.Sf(17)), (int)r.Y, ts.Width + Theme.S(4), (int)r.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }

    // ==================================================================== buton de navigare din meniul lateral
    public class NavButton : Control
    {
        public string Glyph;
        public string Badge;
        bool active, hover, busy;

        /// <summary>Pagina lucrează în fundal (căutare, actualizare): un cerc care se rotește lângă nume.</summary>
        public bool Busy
        {
            get { return busy; }
            set { if (busy == value) return; busy = value; Spinner.Attach(this, value); Invalidate(); }
        }

        public NavButton(string text, string glyph)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Text = text;
            Glyph = glyph;
            Font = Theme.UI;
            Height = Theme.S(44);
            Dock = DockStyle.Top;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public bool Active { get { return active; } set { active = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Sidebar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(Theme.Sf(10), Theme.Sf(3), Width - Theme.Sf(20), Height - Theme.Sf(6));
            if (active || hover || Focused)
            {
                using (var path = Theme.Round(r, Theme.Sf(9)))
                {
                    using (var b = new SolidBrush(active ? Theme.Surface2 : Theme.Mix(Theme.Sidebar, Theme.Surface2, 0.6f))) g.FillPath(b, path);
                    if (active)
                        using (var b = new LinearGradientBrush(r, Color.FromArgb(55, Theme.Accent), Color.FromArgb(0, Theme.GradEnd), LinearGradientMode.Horizontal))
                            g.FillPath(b, path);
                }
            }
            if (active)
            {
                var bar = new RectangleF(Theme.Sf(10), r.Y + Theme.Sf(9), Theme.Sf(3), r.Height - Theme.Sf(18));
                using (var path = Theme.Round(bar, Theme.Sf(1.5f)))
                using (var b = new LinearGradientBrush(new RectangleF(bar.X, bar.Y - 1, bar.Width, bar.Height + 2), Theme.Accent, Theme.GradEnd, LinearGradientMode.Vertical))
                    g.FillPath(b, path);
            }
            Color fg = active ? Theme.Text : hover ? Theme.TextSoft : Theme.Muted;
            TextRenderer.DrawText(g, Glyph, Theme.IconsLarge, new Rectangle(Theme.S(24), 0, Theme.S(24), Height), active ? Theme.Accent : fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Text, active ? Theme.UIBold : Theme.UI, new Rectangle(Theme.S(58), 0, Width - Theme.S(100), Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (busy && string.IsNullOrEmpty(Badge))
            {
                float d = Theme.Sf(14);
                Spinner.Draw(g, new RectangleF(Width - Theme.Sf(24) - d, (Height - d) / 2f, d, d), Theme.Accent, Theme.Sf(2));
            }
            if (!string.IsNullOrEmpty(Badge))
            {
                Size ts = TextRenderer.MeasureText(Badge, Theme.SmallBold);
                float bw = Math.Max(Theme.Sf(22), ts.Width + Theme.Sf(10)), bh = Theme.Sf(20);
                var br = new RectangleF(Width - Theme.Sf(22) - bw, (Height - bh) / 2, bw, bh);
                using (var path = Theme.Round(br, bh / 2))
                using (var b = Theme.AccentBrush(br, 1f)) g.FillPath(b, path);
                TextRenderer.DrawText(g, Badge, Theme.SmallBold, Rectangle.Round(br), Theme.OnAccent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    // ==================================================================== indicator de stare (punct colorat + text)
    public class StatusDot : Control
    {
        public Color DotColor = Theme.Muted;
        public string Caption = "";

        public StatusDot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(22);
            Dock = DockStyle.Top;
            Font = Theme.Small;
        }

        public void Set(string caption, string value, Color color)
        {
            Caption = caption;
            Text = value;
            DotColor = color;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Sidebar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Theme.Sf(7);
            float y = (Height - d) / 2;
            using (var glow = new SolidBrush(Color.FromArgb(60, DotColor))) g.FillEllipse(glow, Theme.Sf(22) - 3, y - 3, d + 6, d + 6);
            using (var b = new SolidBrush(DotColor)) g.FillEllipse(b, Theme.Sf(22), y, d, d);
            int x = Theme.S(38);
            TextRenderer.DrawText(g, Caption, Theme.SmallBold, new Rectangle(x, 0, Theme.S(60), Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            TextRenderer.DrawText(g, Text, Theme.Small, new Rectangle(x + Theme.S(58), 0, Width - x - Theme.S(62), Height), Theme.TextSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }

    // ==================================================================== animația comună: cercul care se rotește
    /// <summary>
    /// Un singur timer pentru toate animațiile mici (butoane ocupate, pagini care lucrează, bara de stare, câmpuri semnalate):
    /// pornește doar cât timp le folosește cineva.
    /// </summary>
    public static class Spinner
    {
        static Timer timer;
        static readonly System.Collections.Generic.HashSet<Control> users = new System.Collections.Generic.HashSet<Control>();
        public static float Angle;

        public static void Attach(Control c, bool on)
        {
            if (on) users.Add(c); else users.Remove(c);
            if (timer == null)
            {
                timer = new Timer { Interval = 40 };
                timer.Tick += (s, e) =>
                {
                    Angle = (Angle + 14) % 360;
                    foreach (var u in users.ToList())
                        if (u.IsDisposed) users.Remove(u); else if (u.Visible) u.Invalidate();
                    if (users.Count == 0) timer.Stop();
                };
            }
            if (users.Count > 0 && !timer.Enabled) timer.Start();
        }

        public static void Draw(Graphics g, RectangleF r, Color color, float width)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rr = new RectangleF(r.X + width / 2, r.Y + width / 2, r.Width - width, r.Height - width);
            using (var track = new Pen(Color.FromArgb(55, color), width)) g.DrawEllipse(track, rr);
            using (var p = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, rr, Angle, 100);
            g.SmoothingMode = old;
        }
    }

    public enum Tone { Info, Busy, Success, Warning, Error }

    // ==================================================================== bara de stare: mesaj cu iconiță și culoare + activitatea din fundal
    public class StatusBarView : Control
    {
        Tone tone = Tone.Info;
        string activity = "";
        int flashStart = -1;
        Rectangle activityRect;
        bool hoverActivity;
        public bool Working;          // există operații în curs (altfel un mesaj „Busy” rămas se arată ca Info)
        public event EventHandler ActivityClick;

        public StatusBarView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Small;
            Text = "Gata.";
        }

        public Tone Tone { get { return tone; } }

        Font underFont;
        Font UnderFont()
        {
            if (underFont == null || underFont.Size != Font.Size) underFont = new Font(Font, FontStyle.Underline);
            return underFont;
        }

        public void Show(string text, Tone t)
        {
            Text = text ?? "";
            tone = t;
            if (t == Tone.Error || t == Tone.Warning || t == Tone.Success) flashStart = Environment.TickCount;
            Sync();
            Invalidate();
        }

        /// <summary>Textul din dreapta („Caut în 84 de magazine” / „3 operații în curs”); gol = nimic în fundal.</summary>
        public string Activity
        {
            get { return activity; }
            set { activity = value ?? ""; Working = activity.Length > 0; Sync(); Invalidate(); }
        }

        bool Flashing { get { return flashStart >= 0 && unchecked(Environment.TickCount - flashStart) < 2200; } }

        void Sync() { Spinner.Attach(this, Working || Flashing); }

        public static string GlyphOf(Tone t)
        {
            switch (t)
            {
                case Tone.Success: return "\uE73E";
                case Tone.Warning: return "\uE7BA";
                case Tone.Error: return "\uEA39";
                default: return "\uE946";
            }
        }

        public static Color ColorOf(Tone t)
        {
            switch (t)
            {
                case Tone.Success: return Theme.Success;
                case Tone.Warning: return Theme.Warning;
                case Tone.Error: return Theme.Danger;
                case Tone.Busy: return Theme.Accent;
                default: return Theme.Muted;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = activity.Length > 0 && activityRect.Contains(e.Location);
            if (h != hoverActivity) { hoverActivity = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hoverActivity = false; Cursor = Cursors.Default; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (activity.Length > 0 && activityRect.Contains(e.Location)) { var h = ActivityClick; if (h != null) h(this, EventArgs.Empty); }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Sidebar);
            var t = tone == Tone.Busy && !Working ? Tone.Info : tone;
            Color c = ColorOf(t);
            if (Flashing)
            {
                double k = unchecked(Environment.TickCount - flashStart) / 2200.0;
                using (var b = new SolidBrush(Color.FromArgb((int)(46 * (1 - k)), c))) g.FillRectangle(b, ClientRectangle);
            }
            else if (flashStart >= 0) { flashStart = -1; Sync(); }
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, 0, Width, 0);
            if (Working)
            {
                // linia care curge pe marginea de sus: ceva se lucrează în fundal
                float seg = Math.Max(Theme.Sf(80), Width / 5f);
                float x = (Environment.TickCount % 1600) / 1600f * (Width + seg) - seg;
                var lr = new RectangleF(x, 0, seg, Theme.Sf(2));
                using (var b = new LinearGradientBrush(new RectangleF(x - 1, 0, seg + 2, 2), Color.FromArgb(0, Theme.Accent), Theme.Accent, LinearGradientMode.Horizontal))
                {
                    var blend = new ColorBlend(3) { Colors = new[] { Color.FromArgb(0, Theme.Accent), Theme.Accent, Color.FromArgb(0, Theme.GradEnd) }, Positions = new[] { 0f, 0.5f, 1f } };
                    b.InterpolationColors = blend;
                    g.FillRectangle(b, lr);
                }
            }
            int left = Theme.S(14);
            float d = Theme.Sf(13);
            var ir = new RectangleF(left, (Height - d) / 2f, d, d);
            if (t == Tone.Busy) Spinner.Draw(g, ir, c, Theme.Sf(1.8f));
            else TextRenderer.DrawText(g, GlyphOf(t), Theme.IconsSmall, Rectangle.Round(new RectangleF(ir.X - 2, 0, d + 4, Height)), c,
                     TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            int right = Width - Theme.S(14);
            activityRect = Rectangle.Empty;
            // aceeași operație ca mesajul din stânga: nu o mai repetăm în dreapta
            bool same = activity.Length > 0 && Text.TrimEnd('…', '.').StartsWith(activity, StringComparison.CurrentCultureIgnoreCase);
            if (activity.Length > 0 && !same)
            {
                int tw = Math.Min(TextRenderer.MeasureText(activity, Font).Width, Width / 2);
                int aw = tw + Theme.S(24);
                activityRect = new Rectangle(right - aw, 0, aw, Height);
                Spinner.Draw(g, new RectangleF(activityRect.X, (Height - d) / 2f, d, d), Theme.Accent, Theme.Sf(1.8f));
                TextRenderer.DrawText(g, activity, hoverActivity ? UnderFont() : Font,
                    new Rectangle(activityRect.X + Theme.S(20), 0, tw + Theme.S(4), Height), Theme.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                right = activityRect.X - Theme.S(16);
            }
            Color fg = t == Tone.Error ? Theme.Danger : t == Tone.Warning ? Theme.Warning : t == Tone.Info ? Theme.Muted : Theme.TextSoft;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(left + Theme.S(20), 0, Math.Max(10, right - left - Theme.S(20)), Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
