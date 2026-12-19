using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>
    /// Plăcile hărții (tile.openstreetmap.org), cerute de aplicație și nu de browserul hărții, cum cere politica OSM:
    /// un User-Agent care numește aplicația, fără cookie-uri, și cache local (aici 7 zile, în %LOCALAPPDATA%\BookDownloader\tiles).
    /// Când OSM refuză (imaginea „Access blocked”, 403, 418, 429, 5xx) sau nu e internet, harta merge offline cu plăcile salvate;
    /// unde lipsește placa exactă, se mărește o bucată dintr-o placă de zoom mai mic sau se compun cele de dedesubt.
    /// După un refuz, serverele OSM nu mai sunt întrebate 15 minute.
    /// </summary>
    public static class TileStore
    {
        static readonly TimeSpan Fresh = TimeSpan.FromDays(7);
        static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);
        // imaginile „Access blocked” cunoscute (cu 403 și 418 în colț)
        static readonly HashSet<string> BlockedMd5 = new HashSet<string> { "8e8d1ff492c2bdae445a83ccdb8e449f", "3639655accb2d683226aef3023f7496f" };
        static readonly object sync = new object();
        static readonly SemaphoreSlim gate = new SemaphoreSlim(4);
        static readonly Dictionary<string, byte[]> made = new Dictionary<string, byte[]>();
        static HttpClient client;
        static DateTime pauseUntil = DateTime.MinValue;
        static bool offlineAnnounced, offlineNotice;

        public static string Dir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                string root = !string.IsNullOrEmpty(custom) ? custom
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
                return Path.Combine(root, "tiles");
            }
        }

        public static string UserAgent
        {
            get
            {
                var v = typeof(TileStore).Assembly.GetName().Version;
                return "BookDownloader/" + v.Major + "." + v.Minor + "." + v.Build + " (" + Platform.OsName + "; +https://github.com/realbasescu/Book-Universe)";
            }
        }

        static HttpClient Client
        {
            get
            {
                lock (sync)
                {
                    if (client == null)
                    {
                        var h = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
                        client = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(15) };
                        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
                        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "image/png,image/*;q=0.8");
                    }
                    return client;
                }
            }
        }

        static string PathOf(int z, int x, int y)
        {
            return Path.Combine(Dir, z.ToString(), x.ToString(), y + ".png");
        }

        /// <summary>Placa z/x/y: din cache dacă e proaspătă, altfel de la OSM, altfel offline; null dacă nu există deloc.</summary>
        /// <summary>
        /// Plăcile se cer serverelor OSM? Nu: OpenStreetMap a blocat aplicația pe serverele lui de plăci (decembrie 2026),
        /// așa că pagina Hartă folosește harta detaliată descărcată (VectorMap); până atunci, doar plăcile deja salvate.
        /// </summary>
        public static bool Online = false;

        public static async Task<byte[]> Get(int z, int x, int y)
        {
            string path = PathOf(z, x, y);
            var fi = new FileInfo(path);
            if (fi.Exists && DateTime.UtcNow - fi.LastWriteTimeUtc < Fresh) { var b = ReadFile(path); if (b != null) return b; }
            if (Online && DateTime.UtcNow >= pauseUntil)
            {
                byte[] net = await Download(z, x, y).ConfigureAwait(false);
                if (net != null) { Save(path, net); return net; }
            }
            // serverul n-a trimis placa: harta merge offline cu plăcile salvate
            if (Online) lock (sync) { if (!offlineAnnounced) { offlineAnnounced = true; offlineNotice = true; } }
            byte[] off = fi.Exists ? ReadFile(path) : null;
            if (off == null) off = FromAncestor(z, x, y);
            if (off == null) off = Composed(z, x, y);
            return off;
        }

        /// <summary>true o singură dată, prima oară când harta a trecut pe plăcile salvate.</summary>
        public static bool TakeOfflineNotice()
        {
            lock (sync) { bool r = offlineNotice; offlineNotice = false; return r; }
        }

        static async Task<byte[]> Download(int z, int x, int y)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                using (var r = await Client.GetAsync("https://tile.openstreetmap.org/" + z + "/" + x + "/" + y + ".png").ConfigureAwait(false))
                {
                    int code = (int)r.StatusCode;
                    if (!r.IsSuccessStatusCode)
                    {
                        if (code == 403 || code == 418 || code == 429 || code >= 500) Refused();
                        return null;
                    }
                    byte[] b = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (!IsPng(b)) return null;
                    if (IsBlockedImage(b)) { Refused(); return null; }
                    return b;
                }
            }
            catch { return null; }
            finally { gate.Release(); }
        }

        static void Refused()
        {
            lock (sync) pauseUntil = DateTime.UtcNow + Pause;
        }

        static bool IsPng(byte[] b)
        {
            return b != null && b.Length > 16 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
        }

        /// <summary>Imaginea „Access blocked”: după hash sau după dunga galben-neagră din stânga (x = 8…19).</summary>
        public static bool IsBlockedImage(byte[] b)
        {
            using (var md5 = MD5.Create())
            {
                var sb = new StringBuilder();
                foreach (var v in md5.ComputeHash(b)) sb.Append(v.ToString("x2"));
                if (BlockedMd5.Contains(sb.ToString())) return true;
            }
            if (b.Length < 5000 || b.Length > 9000) return false;
            using (var bmp = Load(b))
            {
                if (bmp == null || bmp.Width < 20) return false;
                int yellow = 0, black = 0;
                for (int y = 0; y < bmp.Height; y += 2)
                {
                    var c = bmp.GetPixel(13, y);
                    if (c.R > 200 && c.G > 170 && c.B < 80) yellow++;
                    else if (c.R < 50 && c.G < 50 && c.B < 50) black++;
                }
                return yellow > 20 && black > 20;
            }
        }

        static byte[] ReadFile(string path)
        {
            try { return File.ReadAllBytes(path); } catch { return null; }
        }

        static void Save(string path, byte[] b)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, b);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        static Bitmap Load(byte[] b)
        {
            try
            {
                using (var ms = new MemoryStream(b))
                using (var img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            catch { return null; }
        }

        static byte[] Png(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        /// <summary>Zoom mai mare decât plăcile salvate: se mărește bucata potrivită dintr-o placă de deasupra (până la 6 niveluri).</summary>
        static byte[] FromAncestor(int z, int x, int y)
        {
            for (int k = 1; k <= 6; k++)
            {
                int az = z - k;
                if (az < 0) break;
                int ax = x >> k, ay = y >> k;
                string p = PathOf(az, ax, ay);
                if (!File.Exists(p)) continue;
                using (var src = Load(ReadFile(p) ?? new byte[0]))
                {
                    if (src == null) continue;
                    int size = src.Width >> k;
                    if (size < 4) return null;
                    using (var dst = new Bitmap(256, 256))
                    using (var g = Graphics.FromImage(dst))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(src, new Rectangle(0, 0, 256, 256), new Rectangle((x - (ax << k)) * size, (y - (ay << k)) * size, size, size), GraphicsUnit.Pixel);
                        return Png(dst);
                    }
                }
            }
            return null;
        }

        /// <summary>Zoom mai mic decât plăcile salvate (vederea de ansamblu): placa se compune din cele 4 (16, 64) de dedesubt.</summary>
        static byte[] Composed(int z, int x, int y)
        {
            string key = z + "/" + x + "/" + y;
            lock (made) { byte[] c; if (made.TryGetValue(key, out c)) return c; }
            byte[] result = null;
            using (var bmp = FromChildren(z, x, y, 1)) if (bmp != null) result = Png(bmp);
            if (result != null) lock (made) { if (made.Count > 200) made.Clear(); made[key] = result; }
            return result;
        }

        static Bitmap FromChildren(int z, int x, int y, int depth)
        {
            if (depth > 3 || z >= 19) return null;
            Bitmap output = null;
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    int cx = 2 * x + dx, cy = 2 * y + dy;
                    string p = PathOf(z + 1, cx, cy);
                    Bitmap child = File.Exists(p) ? Load(ReadFile(p) ?? new byte[0]) : null;
                    if (child == null) child = FromChildren(z + 1, cx, cy, depth + 1);
                    if (child == null) continue;
                    if (output == null) output = new Bitmap(256, 256);
                    using (child)
                    using (var g = Graphics.FromImage(output))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(child, new Rectangle(dx * 128, dy * 128, 128, 128));
                    }
                }
            return output;
        }

        // ------------------------------------------------------------------ plăcile din cache-ul vechi al browserului hărții

        static readonly Regex TileKey = new Regex(@"https://tile\.openstreetmap\.org/(\d+)/(\d+)/(\d+)\.png$");
        static readonly Regex StatusLine = new Regex(@"HTTP/[\d.]+ (\d{3})");

        /// <summary>
        /// O singură dată: copiază plăcile pe care browserul hărții (WebView2) le-a păstrat în cache-ul lui (formatul „blockfile”
        /// Chromium) în folderul de plăci, ca hartă offline. Se apelează înainte de pornirea browserului hărții.
        /// Plăcile importate sunt marcate vechi, deci la internet se cer din nou de la OSM.
        /// </summary>
        public static int ImportBrowserCache(string cacheData)
        {
            string marker = Path.Combine(Dir, ".browser-cache-imported");
            if (File.Exists(marker) || !Directory.Exists(cacheData)) return 0;
            int count = 0;
            try
            {
                var blockFiles = new Dictionary<int, byte[]>();
                Func<int, byte[]> block = n =>
                {
                    byte[] d;
                    if (!blockFiles.TryGetValue(n, out d)) { d = ReadShared(Path.Combine(cacheData, "data_" + n)) ?? new byte[0]; blockFiles[n] = d; }
                    return d;
                };
                Func<uint, int, byte[]> read = (addr, size) =>
                {
                    if ((addr & 0x80000000u) == 0 || size <= 0) return null;
                    int kind = (int)((addr >> 28) & 7);
                    if (kind == 0)
                    {
                        var f = ReadShared(Path.Combine(cacheData, "f_" + (addr & 0x0FFFFFFF).ToString("x6")));
                        if (f == null) return null;
                        if (f.Length > size) Array.Resize(ref f, size);
                        return f;
                    }
                    int bs = kind == 2 ? 256 : kind == 3 ? 1024 : kind == 4 ? 4096 : 0;
                    if (bs == 0) return null;
                    byte[] data = block((int)((addr >> 16) & 0xFF));
                    long off = 8192L + (addr & 0xFFFF) * (long)bs;
                    if (off + size > data.Length) return null;
                    var r = new byte[size];
                    Array.Copy(data, off, r, 0, size);
                    return r;
                };
                byte[] d1 = block(1);
                var latin = Encoding.GetEncoding(28591);
                for (int off = 8192; off + 256 <= d1.Length; off += 256)
                {
                    int keyLen = BitConverter.ToInt32(d1, off + 32);
                    uint longKey = BitConverter.ToUInt32(d1, off + 36);
                    if (keyLen <= 0 || keyLen > 1024 || longKey != 0 || off + 96 + keyLen > d1.Length) continue;
                    var m = TileKey.Match(Encoding.ASCII.GetString(d1, off + 96, keyLen));
                    if (!m.Success) continue;
                    byte[] head = read(BitConverter.ToUInt32(d1, off + 56), BitConverter.ToInt32(d1, off + 40));
                    byte[] body = read(BitConverter.ToUInt32(d1, off + 60), BitConverter.ToInt32(d1, off + 44));
                    if (head == null || body == null || !IsPng(body)) continue;
                    var st = StatusLine.Match(latin.GetString(head));
                    if (!st.Success || st.Groups[1].Value != "200" || IsBlockedImage(body)) continue;
                    string path = PathOf(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
                    if (File.Exists(path)) continue;
                    Save(path, body);
                    try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromDays(30)); } catch { }
                    count++;
                }
                Directory.CreateDirectory(Dir);
                File.WriteAllText(marker, DateTime.Now.ToString("s") + " " + count);
            }
            catch { }
            return count;
        }

        static byte[] ReadShared(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }
    }
}
