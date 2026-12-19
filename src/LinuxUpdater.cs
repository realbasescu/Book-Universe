using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Actualizările versiunii pentru Linux: release-urile „linux-vX.Y.Z” din același repo (cele de Windows rămân „vX.Y.Z”,
    /// cele de Android „android-v…”). Pachetul se alege după cum a fost instalată aplicația: .deb (în /usr/lib) sau arhiva
    /// .tar.gz (în folderul utilizatorului). Hash-ul SHA-256 se verifică la fel ca pe Windows.
    /// </summary>
    public static class LinuxUpdater
    {
        public const string TagPrefix = "linux-v";

        /// <summary>Folderul aplicației (unde e BookDownloader.exe).</summary>
        public static string AppDir { get { return Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)); } }

        /// <summary>Instalată din pachetul .deb (fișierele sunt ale sistemului).</summary>
        public static bool IsDeb { get { return AppDir.StartsWith("/usr/", StringComparison.Ordinal); } }

        public static async Task<UpdateInfo> CheckAsync(HttpClient client, Version current, CancellationToken ct)
        {
            string json;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + Updater.Repo + "/releases?per_page=40");
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                using (var resp = await client.SendAsync(req, cts.Token))
                {
                    if ((int)resp.StatusCode == 404) return null;
                    resp.EnsureSuccessStatusCode();
                    json = await resp.Content.ReadAsStringAsync();
                }
            }
            var list = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as object[];
            if (list == null) return null;
            Dictionary<string, object> best = null;
            Version bestV = null;
            foreach (var o in list)
            {
                var r = o as Dictionary<string, object>;
                if (r == null) continue;
                string tag = Updater.Str(r, "tag_name");
                if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (Updater.Str(r, "draft") == "True" || Updater.Str(r, "prerelease") == "True") continue;
                Version v;
                if (!Updater.TryParseVersion(tag.Substring(TagPrefix.Length), out v)) continue;
                if (bestV == null || v > bestV) { bestV = v; best = r; }
            }
            if (best == null || bestV <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;

            var info = new UpdateInfo { Version = bestV, Tag = Updater.Str(best, "tag_name"), Notes = Updater.Str(best, "body"), PageUrl = Updater.Str(best, "html_url") };
            string pattern = IsDeb ? @"^book-downloader_[\d.]+_all\.deb$" : @"^BookDownloader-Linux-[\d.]+\.tar\.gz$";
            var assets = best.ContainsKey("assets") ? best["assets"] as object[] : null;
            if (assets == null && best.ContainsKey("assets") && best["assets"] is System.Collections.ArrayList)
                assets = ((System.Collections.ArrayList)best["assets"]).ToArray();
            if (assets != null)
                foreach (var o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = Updater.Str(a, "name");
                    if (!Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase)) continue;
                    info.InstallerName = name;
                    info.InstallerUrl = Updater.Str(a, "browser_download_url");
                    long size;
                    if (long.TryParse(Updater.Str(a, "size"), out size)) info.InstallerSize = size;
                    string digest = Updater.Str(a, "digest");
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = digest.Substring(7);
                    break;
                }
            if (info.Sha256 == null && info.Notes != null && info.InstallerName != null)
            {
                // în descriere: „SHA-256 (nume): hash”
                var m = Regex.Match(info.Notes, Regex.Escape(info.InstallerName) + @"[^0-9a-fA-F]{0,40}([0-9a-fA-F]{64})", RegexOptions.IgnoreCase);
                if (m.Success) info.Sha256 = m.Groups[1].Value;
            }
            if (info.Sha256 != null) info.Sha256 = info.Sha256.ToLowerInvariant();
            return info;
        }

        /// <summary>
        /// Pornește instalarea după ce aplicația se închide: un script mic așteaptă ieșirea procesului, instalează
        /// (.deb cu apt prin pkexec, arhiva prin despachetare peste folderul aplicației) și repornește aplicația.
        /// </summary>
        public static void StartInstaller(string path)
        {
            int pid = Process.GetCurrentProcess().Id;
            string dir = Path.GetDirectoryName(path);
            string script = Path.Combine(dir, "actualizeaza.sh");
            var sb = new StringBuilder();
            sb.Append("#!/bin/sh\n");
            sb.Append("while kill -0 " + pid + " 2>/dev/null; do sleep 0.5; done\n");
            if (IsDeb)
            {
                sb.Append("if pkexec env DEBIAN_FRONTEND=noninteractive apt-get install -y " + Platform.Quote(path) + "; then\n");
                sb.Append("  rm -f " + Platform.Quote(path) + "\n");
                sb.Append("fi\n");
                sb.Append("exec /usr/bin/book-downloader\n");
            }
            else
            {
                string app = AppDir;
                string stage = Path.Combine(dir, "nou");
                sb.Append("rm -rf " + Platform.Quote(stage) + " && mkdir -p " + Platform.Quote(stage) + "\n");
                sb.Append("if tar -xzf " + Platform.Quote(path) + " -C " + Platform.Quote(stage) + " --strip-components=1; then\n");
                sb.Append("  cp -rf " + Platform.Quote(stage) + "/. " + Platform.Quote(app) + "/\n");
                sb.Append("  rm -rf " + Platform.Quote(stage) + " " + Platform.Quote(path) + "\n");
                sb.Append("fi\n");
                sb.Append("exec " + Platform.Quote(Path.Combine(app, "book-downloader")) + "\n");
            }
            File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));
            string sh = Platform.Which("setsid") != null ? Platform.Which("setsid") : "/bin/sh";
            string args = sh.EndsWith("setsid", StringComparison.Ordinal) ? "/bin/sh " + Platform.Quote(script) : Platform.Quote(script);
            Process.Start(new ProcessStartInfo(sh, args) { UseShellExecute = false, CreateNoWindow = true });
        }
    }
}
