#if LINUX
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Harta pe Linux: Mono nu are un browser încorporat (WebView2 e doar pentru Windows), așa că aceeași pagină (map.html, Leaflet, MapLibre)
    /// se deschide în browserul utilizatorului, servită de aplicație doar pe 127.0.0.1, la o adresă cu un cod secret.
    /// Pagina vorbește cu aplicația exact ca în WebView2 (window.chrome.webview, imitat peste HTTP), deci harta face aceleași lucruri.
    /// </summary>
    public class MapView : Panel
    {
        public event Action<Dictionary<string, object>> Message;
        public event Action<string> OpenExternal;
        public bool Ready { get; private set; }
        public string Error { get; private set; }

        readonly List<string> queue = new List<string>();   // mesajele trimise înainte să se deschidă vreo pagină
        readonly Label info;
        readonly NeonButton bOpen, bCopy;
        MapServer server;
        bool started;

        public MapView()
        {
            BackColor = Theme.Bg;
            info = new Label
            {
                Dock = DockStyle.Top, Height = Theme.S(150), TextAlign = ContentAlignment.BottomCenter, ForeColor = Theme.TextSoft, BackColor = Theme.Bg,
                UseMnemonic = false, Font = Theme.UI, Padding = new Padding(Theme.S(40), 0, Theme.S(40), Theme.S(12)),
                Text = "Pe Linux, harta librăriilor și anticariatelor se deschide în browserul tău (Firefox, Chrome…), servită de aplicație doar pe acest calculator.\n" +
                       "Căutarea, filtrele, disponibilitatea cărților și harta offline merg la fel: ce faci în aplicație apare pe hartă."
            };
            var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(50), BackColor = Theme.Bg, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            bOpen = new NeonButton("Deschide harta în browser", "\uE707", ButtonKind.Primary);
            bCopy = new NeonButton("Copiază adresa", "\uE8C8", ButtonKind.Ghost);
            bOpen.Click += (s, e) => { Start(); OpenInBrowser(); };
            bCopy.Click += (s, e) => { Start(); if (server != null) try { Clipboard.SetText(server.Url); } catch { } };
            row.Controls.Add(bOpen);
            row.Controls.Add(bCopy);
            row.Layout += (s, e) =>
            {
                int w = bOpen.Width + bOpen.Margin.Horizontal + bCopy.Width + bCopy.Margin.Horizontal;
                row.Padding = new Padding(Math.Max(0, (row.ClientSize.Width - w) / 2), Theme.S(6), 0, 0);
            };
            Controls.Add(row);
            Controls.Add(info);
            Theme.Changed += () => { BackColor = info.BackColor = row.BackColor = Theme.Bg; info.ForeColor = Theme.TextSoft; };
        }

        /// <summary>Pornește serverul hărții și deschide pagina (o singură dată, la prima afișare a paginii).</summary>
        public void Start()
        {
            if (started) return;
            started = true;
            try
            {
                if (!IsHandleCreated) CreateHandle();
                server = new MapServer(this);
                server.Start();
                if (Environment.GetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER") != "1") OpenInBrowser();
            }
            catch (Exception ex)
            {
                Error = "Harta nu a putut porni: " + ex.Message;
                info.Text = Error;
            }
        }

        void OpenInBrowser()
        {
            if (server == null) return;
            try { Platform.Open(server.Url); }
            catch (Exception ex) { info.Text = "Nu am putut deschide browserul (" + ex.Message + "). Deschide manual adresa: " + server.Url; }
        }

        /// <summary>Adresa paginii (pentru teste).</summary>
        public string Url { get { return server != null ? server.Url : null; } }

        internal void FromPage(string cid, string json)
        {
            Dictionary<string, object> m = null;
            try { m = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; } catch { }
            if (m == null) return;
            object t;
            string type = m.TryGetValue("type", out t) ? t as string : null;
            Action run = () =>
            {
                if (type == "ready")
                {
                    Ready = true;
                    foreach (var q in queue) server.Send(cid, q);
                    queue.Clear();
                }
                if (Message != null) Message(m);
            };
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(run); } catch { }
        }

        /// <summary>Trimite un mesaj JSON paginilor deschise (îl păstrează până se deschide una).</summary>
        public void Post(string json)
        {
            // harta detaliată vine tot de la server, la /harta
            json = json.Replace(VectorMap.Base, "/harta");
            if (Ready && server != null && server.HasClients) server.Broadcast(json);
            else
            {
                string type = TypeOf(json);
                if (type != null) queue.RemoveAll(q => TypeOf(q) == type);
                queue.Add(json);
            }
        }

        static string TypeOf(string json)
        {
            var m = Regex.Match(json, "^\\{\"type\":\"([a-z]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        public void Post(Dictionary<string, object> msg)
        {
            Post(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(msg));
        }

        /// <summary>Culorile temei curente, pentru pagina hărții (aceleași ca pe Windows).</summary>
        public void SendTheme()
        {
            Func<Color, string> hex = c => "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2");
            bool dark = Theme.IsDark;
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
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && server != null) { server.Stop(); server = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>Serverul local al hărții: fișierele paginii, plăcile OSM (prin TileStore), harta offline și canalul de mesaje.</summary>
    sealed class MapServer
    {
        sealed class Client
        {
            public readonly Queue<string> Out = new Queue<string>();
            public TaskCompletionSource<bool> Wake;
            public DateTime Seen = DateTime.UtcNow;
        }

        static readonly Regex OsmTile = new Regex(@"^osm/(\d+)/(\d+)/(\d+)\.png$");
        readonly MapView owner;
        readonly HttpListener listener = new HttpListener();
        readonly Dictionary<string, Client> clients = new Dictionary<string, Client>();
        readonly string token;
        int port;
        volatile bool running;

        public MapServer(MapView owner)
        {
            this.owner = owner;
            var b = new byte[16];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            token = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        public string Url { get { return "http://127.0.0.1:" + port + "/" + token + "/map.html"; } }

        public bool HasClients { get { lock (clients) { Prune(); return clients.Count > 0; } } }

        public void Start()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            running = true;
            var t = new Thread(Loop) { IsBackground = true, Name = "MapServer" };
            t.Start();
        }

        public void Stop()
        {
            running = false;
            try { listener.Stop(); listener.Close(); } catch { }
        }

        void Loop()
        {
            while (running)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { if (!running) return; continue; }
                Task.Run(() => Handle(ctx));
            }
        }

        void Prune()
        {
            foreach (var k in clients.Where(kv => (DateTime.UtcNow - kv.Value.Seen).TotalSeconds > 90).Select(kv => kv.Key).ToList()) clients.Remove(k);
        }

        public void Send(string cid, string json)
        {
            lock (clients)
            {
                Client c;
                if (!clients.TryGetValue(cid, out c)) return;
                c.Out.Enqueue(json);
                if (c.Wake != null) c.Wake.TrySetResult(true);
            }
        }

        public void Broadcast(string json)
        {
            lock (clients)
            {
                Prune();
                foreach (var c in clients.Values)
                {
                    c.Out.Enqueue(json);
                    while (c.Out.Count > 500) c.Out.Dequeue();
                    if (c.Wake != null) c.Wake.TrySetResult(true);
                }
            }
        }

        async Task Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                string path = req.Url.AbsolutePath.TrimStart('/');
                // doar adresele cu codul secret (alte pagini deschise în browser nu pot vorbi cu aplicația)
                if (!path.StartsWith(token + "/", StringComparison.Ordinal)) { resp.StatusCode = 404; resp.Close(); return; }
                path = path.Substring(token.Length + 1);
                string cid = req.QueryString["c"] ?? "";
                if (path == "msg" && req.HttpMethod == "POST")
                {
                    string body;
                    using (var r = new StreamReader(req.InputStream, Encoding.UTF8)) body = r.ReadToEnd();
                    lock (clients)
                    {
                        Client c;
                        if (!clients.TryGetValue(cid, out c)) { c = new Client(); clients[cid] = c; }
                        c.Seen = DateTime.UtcNow;
                    }
                    owner.FromPage(cid, body);
                    Write(resp, 204, null, null);
                    return;
                }
                if (path == "poll")
                {
                    Client c;
                    Task wait = null;
                    lock (clients)
                    {
                        if (!clients.TryGetValue(cid, out c)) { c = new Client(); clients[cid] = c; }
                        c.Seen = DateTime.UtcNow;
                        if (c.Out.Count == 0) { c.Wake = new TaskCompletionSource<bool>(); wait = c.Wake.Task; }
                    }
                    if (wait != null) await Task.WhenAny(wait, Task.Delay(25000)).ConfigureAwait(false);
                    var sb = new StringBuilder("[");
                    lock (clients)
                    {
                        c.Seen = DateTime.UtcNow;
                        c.Wake = null;
                        bool first = true;
                        while (c.Out.Count > 0) { if (!first) sb.Append(','); sb.Append(c.Out.Dequeue()); first = false; }
                    }
                    sb.Append(']');
                    Write(resp, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(sb.ToString()));
                    return;
                }
                var tm = OsmTile.Match(path);
                if (tm.Success)
                {
                    byte[] png = await TileStore.Get(int.Parse(tm.Groups[1].Value), int.Parse(tm.Groups[2].Value), int.Parse(tm.Groups[3].Value)).ConfigureAwait(false);
                    if (TileStore.TakeOfflineNotice())
                        owner.BeginInvoke((Action)(() => owner.Post(new Dictionary<string, object> { { "type", "toast" }, { "ms", 9000 }, { "text", "Serverele OpenStreetMap nu trimit acum harta: folosesc hărțile salvate (offline)." } })));
                    if (png != null) Write(resp, 200, "image/png", png); else Write(resp, 404, null, null);
                    return;
                }
                if (path.StartsWith("harta/", StringComparison.Ordinal))
                {
                    string type;
                    byte[] b = VectorMap.Serve(VectorMap.Base + "/" + path.Substring(6) + req.Url.Query, out type);
                    if (b != null) Write(resp, 200, type, b); else Write(resp, 404, null, null);
                    return;
                }
                if (path == "icons.ttf")
                {
                    string f = Path.Combine(LinuxUpdater.AppDir, "BookDownloaderIcons.ttf");
                    if (File.Exists(f)) Write(resp, 200, "font/ttf", File.ReadAllBytes(f)); else Write(resp, 404, null, null);
                    return;
                }
                var asset = new[] { "map.html", "leaflet.js", "leaflet.css", "maplibre-gl.js", "maplibre-gl.css", "leaflet-maplibre-gl.js" }.FirstOrDefault(n => n == path);
                if (asset != null)
                {
                    byte[] bytes = Bookshops.Resource(asset);
                    if (bytes == null) { Write(resp, 404, null, null); return; }
                    string mime = asset.EndsWith(".html") ? "text/html; charset=utf-8" : asset.EndsWith(".js") ? "application/javascript; charset=utf-8" : "text/css; charset=utf-8";
                    if (asset == "map.html") bytes = Encoding.UTF8.GetBytes(Page(Encoding.UTF8.GetString(bytes)));
                    Write(resp, 200, mime, bytes);
                    return;
                }
                Write(resp, 404, null, null);
            }
            catch
            {
                try { resp.StatusCode = 500; resp.Close(); } catch { }
            }
        }

        /// <summary>Pagina hărții, cu legătura către aplicație (în locul celei din WebView2) și iconițele aplicației.</summary>
        static string Page(string html)
        {
            const string shim = @"<style>@font-face{font-family:""Book Downloader Icons"";src:url(""icons.ttf"") format(""truetype"")}.ico{font-family:""Book Downloader Icons""!important}</style>
<script>
(function(){
  var subs=[], cid=Math.random().toString(36).slice(2)+Date.now().toString(36);
  window.chrome=window.chrome||{};
  window.chrome.webview={
    postMessage:function(m){ fetch('msg?c='+cid,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(m)}).catch(function(){}); },
    addEventListener:function(t,f){ if(t==='message') subs.push(f); }
  };
  function poll(){
    fetch('poll?c='+cid,{cache:'no-store'}).then(function(r){ if(!r.ok) throw new Error(r.status); return r.json(); })
      .then(function(a){ a.forEach(function(d){ subs.forEach(function(f){ try{ f({data:d}); }catch(e){ if(window.console) console.log(e); } }); }); poll(); })
      .catch(function(){ setTimeout(poll, 3000); });
  }
  setTimeout(poll, 0);
})();
</script>
";
            int at = html.IndexOf("<script", StringComparison.OrdinalIgnoreCase);
            if (at < 0) at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (at >= 0) html = html.Insert(at, shim);
            // plăcile OpenStreetMap trec prin aplicație (cache, harta offline, User-Agent-ul aplicației), ca pe Windows
            return html.Replace("https://tile.openstreetmap.org/{z}/{x}/{y}.png", "osm/{z}/{x}/{y}.png");
        }

        static void Write(HttpListenerResponse resp, int status, string type, byte[] body)
        {
            try
            {
                resp.StatusCode = status;
                resp.Headers["Cache-Control"] = "no-store";
                resp.Headers["X-Content-Type-Options"] = "nosniff";
                if (type != null) resp.ContentType = type;
                if (body != null)
                {
                    resp.ContentLength64 = body.Length;
                    resp.OutputStream.Write(body, 0, body.Length);
                }
                resp.Close();
            }
            catch { try { resp.Abort(); } catch { } }
        }
    }
}
#endif
