#if LINUX
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Browserul intern pe Linux: Chromium / Google Chrome / Edge / Brave în modul fără fereastră (--headless --dump-dom),
    /// dacă unul e instalat. Ca pe Windows: pentru paginile aduse prin JavaScript sau verificarea automată „Un moment…”;
    /// o verificare care cere omului să rezolve ceva nu se ocolește. Fără browser, aplicația merge doar cu cereri HTTP simple.
    /// </summary>
    public static class PageRenderer
    {
        static Control owner;
        static volatile bool failed;
        /// <summary>Câte pagini se încarcă în paralel (fiecare e un proces de browser).</summary>
        public const int Slots = 3;

        static readonly List<string> candidates = FindBrowsers();
        static volatile string browser = candidates.FirstOrDefault();
        static readonly SemaphoreSlim gate = new SemaphoreSlim(Slots);
        static readonly ConcurrentBag<int> freeProfiles = new ConcurrentBag<int>(Enumerable.Range(0, Slots));

        /// <summary>Programul browserului găsit (sau null).</summary>
        public static string Browser { get { return browser; } }

        public static bool Enabled
        {
            get { return owner != null && !failed && browser != null && Environment.GetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER") != "1"; }
        }

        public static void Attach(Control ui) { owner = ui; }

        internal static void Fail() { failed = true; }

        static List<string> FindBrowsers()
        {
            var list = new List<string>();
            string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_CHROMIUM");
            if (!string.IsNullOrEmpty(custom) && File.Exists(custom)) list.Add(custom);
            foreach (var n in new[] { "chromium", "chromium-browser", "google-chrome-stable", "google-chrome", "microsoft-edge-stable", "microsoft-edge", "brave-browser", "vivaldi-stable" })
            {
                string p = Platform.Which(n);
                if (p == null) continue;
                if (!list.Contains(p)) list.Add(p);
            }
            return list;
        }

        /// <summary>Browserul curent nu poate porni (ex. sandbox-ul lui e blocat de sistem): trecem la următorul instalat.</summary>
        static bool NextBrowser(string bad)
        {
            lock (candidates)
            {
                candidates.Remove(bad);
                browser = candidates.FirstOrDefault();
                return browser != null;
            }
        }

        static string ProfileDir(int slot)
        {
            // Chromium din snap nu are voie în folderele ascunse din home: îi dăm folderul lui
            string root = browser != null && (browser.StartsWith("/snap/", StringComparison.Ordinal) || browser.Contains("/snap/"))
                ? Path.Combine(Platform.Home, "snap", "chromium", "common", "bookdownloader")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader", "chromium");
            string d = Path.Combine(root, "profil-" + slot);
            Directory.CreateDirectory(d);
            return d;
        }

        /// <summary>Încarcă pagina și întoarce HTML-ul ei după ce JavaScript-ul a lucrat.</summary>
        public static async Task<HttpResult> Render(string url, IList<string> hints, CancellationToken ct, TimeSpan timeout)
        {
            if (!Enabled) return new HttpResult { Error = "browserul intern nu e disponibil" };
            try { await gate.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            int slot;
            if (!freeProfiles.TryTake(out slot)) slot = 0;
            try
            {
                return await Task.Run(() =>
                {
                    string used = browser;
                    bool broken;
                    var r = RenderCore(used, url, slot, ct, timeout, out broken);
                    // un browser care se oprește imediat (cod de eroare, nimic întors) nu e folosit mai departe
                    while (broken && NextBrowser(used))
                    {
                        used = browser;
                        r = RenderCore(used, url, slot, ct, timeout, out broken);
                    }
                    return r;
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                freeProfiles.Add(slot);
                gate.Release();
            }
        }

        static HttpResult RenderCore(string exe, string url, int slot, CancellationToken ct, TimeSpan timeout, out bool broken)
        {
            broken = false;
            int budget = (int)Math.Max(3000, Math.Min(12000, timeout.TotalMilliseconds - 4000));
            string args = "--headless=new --disable-gpu --no-first-run --no-default-browser-check --disable-extensions --disable-sync " +
                          "--disable-background-networking --mute-audio --hide-scrollbars --blink-settings=imagesEnabled=false " +
                          "--user-agent=" + Platform.Quote(Http.UserAgent) + " --user-data-dir=" + Platform.Quote(ProfileDir(slot)) +
                          " --virtual-time-budget=" + budget + " --dump-dom " + Platform.Quote(url);
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            try
            {
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    var err = p.StandardError.ReadToEndAsync();
                    var started = DateTime.UtcNow;
                    var end = DateTime.UtcNow + timeout;
                    while (!p.WaitForExit(200))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow > end)
                        {
                            Platform.KillTree(p);
                            ct.ThrowIfCancellationRequested();
                            return new HttpResult { Error = "pagina nu s-a încărcat în " + (int)timeout.TotalSeconds + " s" };
                        }
                    }
                    p.WaitForExit();
                    string html = o.Result ?? "";
                    if (html.Trim().Length == 0)
                    {
                        string e = (err.Result ?? "").Trim();
                        string last = e.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("[end of stack", StringComparison.Ordinal)
                            && !l.StartsWith("#", StringComparison.Ordinal)) ?? "";
                        foreach (var l in e.Split('\n')) if (l.Contains("FATAL") || l.Contains("sandbox")) { last = l.Trim(); break; }
                        broken = p.ExitCode != 0 && (DateTime.UtcNow - started).TotalSeconds < 15;
                        return new HttpResult { Error = "browserul " + Path.GetFileName(exe) + " nu a întors pagina (cod " + p.ExitCode + ")" + (last.Length > 0 ? ": " + (last.Length > 220 ? last.Substring(0, 220) : last) : "") };
                    }
                    return new HttpResult { Status = 200, Body = html, FinalUrl = url };
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (ex is System.ComponentModel.Win32Exception) failed = true;
                return new HttpResult { Error = "browserul intern nu a pornit: " + ex.Message };
            }
        }
    }
}
#endif
