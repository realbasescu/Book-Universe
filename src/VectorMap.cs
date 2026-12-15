using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>O versiune a hărții detaliate, publicată pe GitHub Releases (tag „harta-AAAA-LL-ZZ”).</summary>
    public class MapRelease
    {
        public string Tag, Url, Sha256, PageUrl;
        public long Size;
    }

    /// <summary>
    /// Harta detaliată (vectorială), generată din datele OpenStreetMap cu tools/map și publicată ca arhivă pe GitHub:
    /// se descarcă o singură dată, la cerere, în %LOCALAPPDATA%\BookDownloader\harta, și se citește direct din arhivă.
    /// Pagina hărții o cere de la https://harta.bookdownloader/ (servită de MapView). Fără cereri către serverele OSM.
    /// </summary>
    public static class VectorMap
    {
        public const string Host = "harta.bookdownloader";
        public const string Base = "https://" + Host;
        public const string AssetName = "harta-romania.zip";
        public const string TagPrefix = "harta-";

        static readonly object sync = new object();
        static ZipArchive zip;
        static readonly HttpClient client = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
            c.Timeout = Timeout.InfiniteTimeSpan;
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader/" + Updater.CurrentVersion.ToString(3) + " (+https://github.com/" + Updater.Repo + ")");
            return c;
        }

        public static string Dir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                string root = !string.IsNullOrEmpty(custom) ? custom
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
                return Path.Combine(root, "harta");
            }
        }

        static string ZipPath { get { return Path.Combine(Dir, AssetName); } }
        static string TagPath { get { return Path.Combine(Dir, "versiune.txt"); } }

        public static bool Installed { get { return File.Exists(ZipPath); } }

        /// <summary>Tag-ul versiunii descărcate („harta-2026-12-16”), sau „” dacă nu se știe.</summary>
        public static string InstalledTag
        {
            get { try { return File.Exists(TagPath) ? File.ReadAllText(TagPath).Trim() : ""; } catch { return ""; } }
        }

        public static long InstalledSize
        {
            get { try { return Installed ? new FileInfo(ZipPath).Length : 0; } catch { return 0; } }
        }

        /// <summary>Un fișier din arhivă („style.json”, „tiles/14/9234/5873.pbf”, „fonts/…”), sau null dacă lipsește.</summary>
        public static byte[] Read(string path)
        {
            lock (sync)
            {
                try
                {
                    if (zip == null)
                    {
                        if (!Installed) return null;
                        zip = new ZipArchive(new FileStream(ZipPath, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read);
                    }
                    var e = zip.GetEntry(path);
                    if (e == null) return null;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream((int)Math.Max(0, e.Length)))
                    {
                        s.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
                catch { return null; }
            }
        }

        static void Close()
        {
            lock (sync)
            {
                if (zip != null) { try { zip.Dispose(); } catch { } zip = null; }
            }
        }

        public static void Delete()
        {
            Close();
            try { if (File.Exists(ZipPath)) File.Delete(ZipPath); } catch { }
            try { if (File.Exists(TagPath)) File.Delete(TagPath); } catch { }
        }

        /// <summary>Cea mai nouă hartă publicată (release-urile „harta-…” cu arhiva atașată), sau null.</summary>
        public static async Task<MapRelease> FindAsync(CancellationToken ct)
        {
            string json;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + Updater.Repo + "/releases?per_page=50");
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                using (var resp = await client.SendAsync(req, cts.Token))
                {
                    resp.EnsureSuccessStatusCode();
                    json = await resp.Content.ReadAsStringAsync();
                }
            }
            var list = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as object[];
            if (list == null) return null;
            MapRelease best = null;
            foreach (var o in list)
            {
                var r = o as Dictionary<string, object>;
                if (r == null) continue;
                string tag = Str(r, "tag_name");
                if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase) || Str(r, "draft") == "True") continue;
                var assets = r.ContainsKey("assets") ? r["assets"] as object[] : null;
                if (assets == null) continue;
                foreach (var ao in assets)
                {
                    var a = ao as Dictionary<string, object>;
                    if (a == null || !string.Equals(Str(a, "name"), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = new MapRelease { Tag = tag, Url = Str(a, "browser_download_url"), PageUrl = Str(r, "html_url") };
                    long size;
                    if (long.TryParse(Str(a, "size"), out size)) m.Size = size;
                    string digest = Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) m.Sha256 = digest.Substring(7).ToLowerInvariant();
                    if (m.Sha256 == null)
                    {
                        var h = Regex.Match(Str(r, "body"), @"SHA-?256[^0-9a-fA-F]{0,20}([0-9a-fA-F]{64})", RegexOptions.IgnoreCase);
                        if (h.Success) m.Sha256 = h.Groups[1].Value.ToLowerInvariant();
                    }
                    // tag-urile au data în nume: cel mai mare e cel mai nou
                    if (best == null || string.CompareOrdinal(tag, best.Tag) > 0) best = m;
                }
            }
            return best;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : "";
        }

        /// <summary>Descarcă harta (progres 0..1), îi verifică SHA-256 și că se poate deschide, apoi o pune în locul celei vechi.</summary>
        public static async Task DownloadAsync(MapRelease r, Action<long, long> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Dir);
            string part = ZipPath + ".part";
            using (var resp = await client.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? r.Size;
                using (var sha = SHA256.Create())
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[1 << 16];
                    long done = 0;
                    var last = DateTime.MinValue;
                    int n;
                    using (var timeout = new CancellationTokenSource())
                    {
                        while (true)
                        {
                            // fără date 60 de secunde: conexiunea s-a blocat
                            timeout.CancelAfter(TimeSpan.FromSeconds(60));
                            var read = src.ReadAsync(buf, 0, buf.Length, ct);
                            var first = await Task.WhenAny(read, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(t => 0));
                            if (first != read) throw new IOException("Descărcarea s-a oprit: serverul nu mai trimite date.");
                            n = await read;
                            if (n <= 0) break;
                            dst.Write(buf, 0, n);
                            sha.TransformBlock(buf, 0, n, null, 0);
                            done += n;
                            if (progress != null && (DateTime.UtcNow - last).TotalMilliseconds > 250) { last = DateTime.UtcNow; progress(done, total); }
                        }
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    if (progress != null) progress(done, total);
                    if (total > 0 && done != total) throw new IOException("Descărcarea e incompletă (" + done + " din " + total + " octeți).");
                    string hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    if (r.Sha256 != null && hash != r.Sha256) throw new IOException("Fișierul descărcat nu se potrivește cu cel publicat (SHA-256 diferit).");
                }
            }
            // arhiva trebuie să se deschidă și să aibă stilul hărții
            using (var test = new ZipArchive(File.OpenRead(part), ZipArchiveMode.Read))
                if (test.GetEntry("style.json") == null) throw new IOException("Arhiva descărcată nu conține harta.");
            Close();
            if (File.Exists(ZipPath)) File.Delete(ZipPath);
            File.Move(part, ZipPath);
            File.WriteAllText(TagPath, r.Tag);
        }

        /// <summary>Răspunsul pentru o cerere a paginii către https://harta.bookdownloader/… : (conținut, tip) sau null.</summary>
        public static byte[] Serve(string url, out string contentType)
        {
            contentType = "application/octet-stream";
            string path = url.Substring(Base.Length).TrimStart('/');
            int q = path.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) path = path.Substring(0, q);
            path = Uri.UnescapeDataString(path);
            if (path.Contains("..")) return null;
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) contentType = "application/json";
            else if (path.EndsWith(".pbf", StringComparison.OrdinalIgnoreCase)) contentType = "application/x-protobuf";
            var b = Read(path);
            // plăcile din afara zonelor cu detaliu nu există: o placă goală (dedesubt rămâne harta mai puțin detaliată)
            if (b == null && path.StartsWith("tiles/", StringComparison.Ordinal) && Installed) b = new byte[0];
            return b;
        }
    }
}
