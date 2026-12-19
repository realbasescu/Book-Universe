using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>O versiune publicată pe GitHub Releases.</summary>
    public class UpdateInfo
    {
        public Version Version;
        public string Tag;
        public string Notes;          // descrierea release-ului (ce s-a schimbat)
        public string PageUrl;        // pagina release-ului
        public string InstallerUrl;   // installerul atașat
        public string InstallerName;
        public long InstallerSize;
        public string Sha256;         // hash-ul installerului, din GitHub sau din descriere
    }

    /// <summary>
    /// Actualizări automate: verifică ultima versiune de pe GitHub Releases, descarcă installerul,
    /// îi verifică SHA-256 și îl pornește în modul silențios (Inno Setup înlocuiește versiunea instalată).
    /// </summary>
    public static class Updater
    {
        /// <summary>Repo-ul GitHub cu release-urile (owner/nume).</summary>
        public const string Repo = "realbasescu/Book-Universe";

        public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases"; } }

        public static Version CurrentVersion
        {
            get { return Normalize(Assembly.GetExecutingAssembly().GetName().Version); }
        }

        static readonly HttpClient client = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
            c.Timeout = Timeout.InfiniteTimeSpan;
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader-Updater");
            return c;
        }

        static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>Întoarce ultima versiune publicată dacă e mai nouă decât <paramref name="current"/>, altfel null.</summary>
        public static async Task<UpdateInfo> CheckAsync(Version current, CancellationToken ct)
        {
            if (Platform.IsLinux) return await LinuxUpdater.CheckAsync(client, current, ct);
            string json;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + Repo + "/releases/latest");
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                using (var resp = await client.SendAsync(req, cts.Token))
                {
                    if ((int)resp.StatusCode == 404) return null;   // încă nu există niciun release
                    resp.EnsureSuccessStatusCode();
                    json = await resp.Content.ReadAsStringAsync();
                }
            }

            var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json);
            string tag = Str(root, "tag_name");
            Version latest;
            if (!TryParseVersion(tag, out latest)) throw new InvalidDataException("Versiune necunoscută: " + tag);
            if (latest <= Normalize(current)) return null;

            var info = new UpdateInfo
            {
                Version = latest,
                Tag = tag,
                Notes = Str(root, "body"),
                PageUrl = Str(root, "html_url"),
            };

            var assets = root.ContainsKey("assets") ? root["assets"] as System.Collections.ArrayList : null;
            if (assets != null)
            {
                foreach (var o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = Str(a, "name");
                    if (!Regex.IsMatch(name, @"^BookDownloader-Setup-[\d.]+\.exe$", RegexOptions.IgnoreCase)) continue;
                    info.InstallerName = name;
                    info.InstallerUrl = Str(a, "browser_download_url");
                    long size;
                    if (a.ContainsKey("size") && long.TryParse(Convert.ToString(a["size"]), out size)) info.InstallerSize = size;
                    string digest = Str(a, "digest");   // „sha256:…”, calculat de GitHub la încărcare
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7);
                    break;
                }
            }
            if (info.Sha256 == null && info.Notes != null)
            {
                var m = Regex.Match(info.Notes, @"SHA-?256[^0-9a-fA-F]{0,20}([0-9a-fA-F]{64})", RegexOptions.IgnoreCase);
                if (m.Success) info.Sha256 = m.Groups[1].Value;
            }
            if (info.Sha256 != null) info.Sha256 = info.Sha256.ToLowerInvariant();
            return info;
        }

        public static bool TryParseVersion(string tag, out Version v)
        {
            v = null;
            if (string.IsNullOrEmpty(tag)) return false;
            var m = Regex.Match(tag, @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return false;
            v = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
            return true;
        }

        /// <summary>
        /// Descarcă installerul în %TEMP%\BookDownloader-update și îi verifică SHA-256.
        /// progress primește fracția descărcată (0…1). Întoarce calea fișierului.
        /// </summary>
        public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double> progress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(info.InstallerUrl))
                throw new InvalidOperationException("Release-ul nu are atașat un installer.");
            // accept doar fișiere din release-urile acestui repo
            if (!info.InstallerUrl.StartsWith("https://github.com/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Linkul installerului nu este din repo-ul aplicației.");
            if (string.IsNullOrEmpty(info.Sha256))
                throw new InvalidOperationException("Release-ul nu are hash SHA-256, așa că installerul nu poate fi verificat.");

            string dir = Path.Combine(Path.GetTempPath(), "BookDownloader-update");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Path.GetFileName(info.InstallerName));
            string part = path + ".part";

            using (var resp = await client.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? info.InstallerSize;
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[81920];
                    long done = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, n, ct);
                        done += n;
                        if (progress != null && total > 0) progress.Report(Math.Min(1.0, (double)done / total));
                    }
                }
            }

            string hash;
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(part))
                hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
            if (hash != info.Sha256)
            {
                try { File.Delete(part); } catch { }
                throw new InvalidDataException("Installerul descărcat nu are hash-ul așteptat; nu îl instalez.");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }

        /// <summary>
        /// Pornește installerul în modul silențios. /UPDATE=1 îi spune scriptului Inno Setup
        /// să repornească aplicația la final. După apel, aplicația trebuie să se închidă.
        /// </summary>
        public static void StartInstaller(string path)
        {
            if (Platform.IsLinux) { LinuxUpdater.StartInstaller(path); return; }
            Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /UPDATE=1")
            {
                UseShellExecute = true
            });
        }

        internal static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d.TryGetValue(key, out o) && o != null ? Convert.ToString(o) : "";
        }
    }
}
