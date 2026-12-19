#if !LINUX
// Windows: WebView2. Versiunea pentru Linux e în Linux/MapView.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BookDownloader
{
    /// <summary>
    /// Harta (Leaflet + harta detaliată MapLibre, din datele OpenStreetMap) într-un WebView2. Pagina (map.html) și bibliotecile ei sunt incluse în exe și se
    /// scriu în %LOCALAPPDATA%\BookDownloader\map, servite ca https://map.bookdownloader/. Pagina comunică prin mesaje JSON.
    /// Toate tipurile WebView2 rămân în metodele de mai jos, ca aplicația să pornească și fără DLL-urile lui.
    /// </summary>
    public class MapView : Panel
    {
        const string Host = "map.bookdownloader";
        static readonly System.Text.RegularExpressions.Regex TileUrl =
            new System.Text.RegularExpressions.Regex(@"^https://tile\.openstreetmap\.org/(\d+)/(\d+)/(\d+)\.png");
        public event Action<Dictionary<string, object>> Message;
        public event Action<string> OpenExternal;
        public bool Ready { get; private set; }
        public string Error { get; private set; }

        Control browser;
        object core;
        bool started;
        readonly List<string> queue = new List<string>();
        Label info;

        public MapView()
        {
            BackColor = Theme.Bg;
        }

        static string LocalDir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                if (!string.IsNullOrEmpty(custom)) return custom;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
            }
        }

        /// <summary>Pornește browserul (o singură dată, la prima afișare a paginii).</summary>
        public void Start()
        {
            if (started) return;
            started = true;
            try { StartCore(); }
            catch (Exception ex) { Fail(ex); }
        }

        void Fail(Exception ex)
        {
            Error = ex is FileNotFoundException || ex is TypeLoadException || ex is DllNotFoundException || ex is WebView2RuntimeMissing
                ? "Harta are nevoie de Microsoft Edge WebView2 Runtime, care nu pare să fie instalat. Îl poți instala gratuit de la Microsoft: https://go.microsoft.com/fwlink/p/?LinkId=2124703"
                : "Harta nu a putut porni: " + ex.Message;
            if (info == null)
            {
                info = new Label
                {
                    Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, BackColor = Theme.Bg, UseMnemonic = false,
                    Font = Theme.UI, Padding = new Padding(Theme.S(40))
                };
                info.Click += (s, e) => { if (Error != null && Error.Contains("https://") && OpenExternal != null) OpenExternal(Error.Substring(Error.IndexOf("https://"))); };
                Controls.Add(info);
                info.BringToFront();
            }
            info.Text = Error;
            info.Cursor = Error.Contains("https://") ? Cursors.Hand : Cursors.Default;
        }

        class WebView2RuntimeMissing : Exception { public WebView2RuntimeMissing(string m) : base(m) { } }

        /// <summary>Scrie pagina hărții și bibliotecile ei din resursele exe-ului (doar când s-au schimbat).</summary>
        static string ExtractAssets()
        {
            string dir = Path.Combine(LocalDir, "map");
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "map.html", "leaflet.js", "leaflet.css", "maplibre-gl.js", "maplibre-gl.css", "leaflet-maplibre-gl.js" })
            {
                var bytes = Bookshops.Resource(name);
                if (bytes == null) throw new Exception("lipsește resursa " + name);
                string path = Path.Combine(dir, name);
                if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
            }
            return dir;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        async void StartCore()
        {
            try
            {
                string dir = ExtractAssets();
                WebView2Setup.PrepareLoader();
                try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
                catch (WebView2RuntimeNotFoundException ex) { throw new WebView2RuntimeMissing(ex.Message); }

                // o singură dată: plăcile păstrate de browserul hărții în versiunile vechi devin harta offline
                // (înainte să pornească browserul, care își blochează fișierele de cache)
                string oldCache = Path.Combine(LocalDir, "WebView2", "EBWebView", "Default", "Cache", "Cache_Data");
                await Task.Run(() => TileStore.ImportBrowserCache(oldCache));

                var wv = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Bg };
                browser = wv;
                Controls.Add(wv);
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(LocalDir, "WebView2"), null);
                await wv.EnsureCoreWebView2Async(env);
                var c = wv.CoreWebView2;
                core = c;
                c.Settings.AreDefaultContextMenusEnabled = false;
                c.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DEVTOOLS") == "1";
                c.Settings.IsStatusBarEnabled = false;
                c.Settings.IsZoomControlEnabled = false;
                c.Settings.AreBrowserAcceleratorKeysEnabled = false;
                c.Settings.IsGeneralAutofillEnabled = false;
                c.Settings.IsPasswordAutosaveEnabled = false;
                c.SetVirtualHostNameToFolderMapping(Host, dir, CoreWebView2HostResourceAccessKind.Allow);
                // plăcile hărții le cere aplicația (TileStore): User-Agent cu numele aplicației, cache, hartă offline
                c.AddWebResourceRequestedFilter("https://tile.openstreetmap.org/*", CoreWebView2WebResourceContext.Image);
                c.WebResourceRequested += async (s, e) =>
                {
                    var tm = TileUrl.Match(e.Request.Uri);
                    if (!tm.Success) return;
                    var deferral = e.GetDeferral();
                    try
                    {
                        byte[] png = await TileStore.Get(int.Parse(tm.Groups[1].Value), int.Parse(tm.Groups[2].Value), int.Parse(tm.Groups[3].Value));
                        e.Response = png != null
                            ? env.CreateWebResourceResponse(new MemoryStream(png), 200, "OK", "Content-Type: image/png\r\nAccess-Control-Allow-Origin: *")
                            : env.CreateWebResourceResponse(null, 404, "Not Found", "");
                        if (TileStore.TakeOfflineNotice())
                        Post(new Dictionary<string, object> { { "type", "toast" }, { "ms", 9000 }, { "text", "Serverele OpenStreetMap nu trimit acum harta: folosesc hărțile salvate (offline)." } });
                    }
                    catch { }
                    finally { deferral.Complete(); }
                };
                // harta detaliată, citită din arhiva descărcată (VectorMap)
                c.AddWebResourceRequestedFilter(VectorMap.Base + "/*", CoreWebView2WebResourceContext.All);
                c.WebResourceRequested += (s, e) =>
                {
                    if (!e.Request.Uri.StartsWith(VectorMap.Base + "/", StringComparison.OrdinalIgnoreCase)) return;
                    try
                    {
                        string type;
                        byte[] b = VectorMap.Serve(e.Request.Uri, out type);
                        e.Response = b != null
                            ? env.CreateWebResourceResponse(new MemoryStream(b), 200, "OK", "Content-Type: " + type + "\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-cache")
                            : env.CreateWebResourceResponse(null, 404, "Not Found", "Access-Control-Allow-Origin: *");
                    }
                    catch { }
                };
                c.NewWindowRequested += (s, e) => { e.Handled = true; External(e.Uri); };
                c.NavigationStarting += (s, e) =>
                {
                    if (e.Uri.StartsWith("https://" + Host + "/", StringComparison.OrdinalIgnoreCase)) return;
                    e.Cancel = true;
                    External(e.Uri);
                };
                c.WebMessageReceived += (s, e) =>
                {
                    Dictionary<string, object> m = null;
                    try { m = new JavaScriptSerializer().DeserializeObject(e.WebMessageAsJson) as Dictionary<string, object>; } catch { }
                    if (m == null) return;
                    object t;
                    if (m.TryGetValue("type", out t) && (t as string) == "ready")
                    {
                        Ready = true;
                        foreach (var q in queue) c.PostWebMessageAsJson(q);
                        queue.Clear();
                    }
                    if (Message != null) Message(m);
                };
                c.ProcessFailed += (s, e) =>
                {
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) { Ready = false; Fail(new Exception("browserul hărții s-a închis.")); }
                    else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) { Ready = false; c.Reload(); }
                };
                c.Navigate("https://" + Host + "/map.html");
            }
            catch (Exception ex) { Fail(ex); }
        }

        void External(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                  url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))) return;
            if (OpenExternal != null) OpenExternal(url);
        }

        /// <summary>Trimite un mesaj JSON paginii (îl păstrează până când pagina e gata).</summary>
        public void Post(string json)
        {
            if (Ready && core != null) PostCore(json);
            else
            {
                // un singur mesaj de fiecare tip în așteptare (ultimul câștigă)
                string type = TypeOf(json);
                if (type != null) queue.RemoveAll(q => TypeOf(q) == type);
                queue.Add(json);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void PostCore(string json)
        {
            try { ((CoreWebView2)core).PostWebMessageAsJson(json); } catch { }
        }

        static string TypeOf(string json)
        {
            var m = System.Text.RegularExpressions.Regex.Match(json, "^\\{\"type\":\"([a-z]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        public void Post(Dictionary<string, object> msg)
        {
            Post(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(msg));
        }

        /// <summary>Culorile temei curente, pentru pagina hărții.</summary>
        public void SendTheme()
        {
            Func<Color, string> hex = c => "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2");
            bool dark = Theme.IsDark;
            // cu site: albastru; fără site: portocaliu (aceleași în toate temele, ca legenda să se citească la fel)
            Color site = dark ? Color.FromArgb(0x38, 0xBD, 0xF8) : Color.FromArgb(0x02, 0x84, 0xC7);
            Color noSite = dark ? Color.FromArgb(0xFB, 0x92, 0x3C) : Color.FromArgb(0xEA, 0x58, 0x0C);
            Post(new Dictionary<string, object>
            {
                { "type", "theme" }, { "dark", dark },
                { "colors", new Dictionary<string, object>
                    {
                        { "bg", hex(Theme.Bg) }, { "surface", hex(Theme.Surface) }, { "surface2", hex(Theme.Surface2) }, { "hover", hex(Theme.Hover) },
                        { "border", hex(Theme.Border) }, { "text", hex(Theme.Text) }, { "soft", hex(Theme.TextSoft) }, { "muted", hex(Theme.Muted) },
                        { "accent", hex(Theme.Accent) }, { "accent2", hex(Theme.Accent2) }, { "onAccent", hex(Theme.OnAccent) },
                        { "site", hex(site) }, { "nosite", hex(noSite) }, { "danger", hex(Theme.Danger) },
                    }
                },
                { "font", Theme.UI.FontFamily.Name },
            });
            if (browser != null) SetBackground();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void SetBackground()
        {
            try { ((WebView2)browser).DefaultBackgroundColor = Theme.Bg; } catch { }
        }
    }
}
#endif
