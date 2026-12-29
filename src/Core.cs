using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>Setările aplicației, salvate în %APPDATA%\BookDownloader\settings.ini.</summary>
    public class AppSettings
    {
        public string DownloadFolder;
        public bool AutoUpdateMirrors = true;
        public bool OpenBrowserOnFailure = false;
        public int MaxParallelDownloads = 3;
        public string Theme = "academic";
        public bool VerifyMd5 = true;
        public bool SwitchSlowProviders = true;
        public string StoreCategories = "";   // categoriile debifate în pagina Disponibilitate, separate prin „;”
        public bool AutoCheckUpdates = true;  // verifică pe GitHub, la pornire, dacă există o versiune nouă
        public string BookSources = "LibGen,MotW,Randombook,archive.org,Gutenberg,Open Library,Wikisource";   // sursele bifate în pagina Cărți
        public string TopicLangs = "ro,en";   // limbile în care se traduce o căutare tematică sau avansată
        public string StoreCities = "";       // orașele alese în Disponibilitate (gol = toate)
        public bool StoreIncludeOnline = true; // cu orașe alese: include și magazinele fără oraș (online, toată țara)
        public int StoreMode;                  // 0 titlu+autor, 1 doar titlu, 2 doar autor, 3 oriunde
        public int StoreKind;                  // 0 fizic+ebook, 1 doar fizic, 2 doar ebook
        public string CustomTheme = "";       // temele personalizate (vezi Theme.CustomSpec), despărțite prin „||”
        public string OpenAlexKey = "";       // opțional: cheie gratuită OpenAlex (articole)
        public string GoogleBooksKey = "";    // opțional: cheie Google Books API
        public string WindowBounds = "";      // poziția și mărimea ferestrei la ultima închidere: x,y,lățime,înălțime
        public bool WindowMaximized;          // fereastra era maximizată
        public string CalibrePath = "";       // opțional: ebook-convert.exe ales de mână (Calibre portabil)
        public string MapView = "";           // pagina Hartă: centrul și zoomul la ultima vizită (lat,lon,zoom)
        public string MapFilters = "a,l";     // pagina Hartă: a = anticariate, l = librării, site = doar cu site
        public bool WatchBrowserDownloads = true;   // detectează în folderul browserului lucrările deschise din aplicație
        public bool MoveBrowserDownloads = false;   // mută fișierul în locul copierii (pentru ordine suplimentară)
        public string BrowserDownloadFolder = "";   // gol = folderul Downloads al Windows-ului
        public string LibraryOrganization = "none"; // modul de organizare a bibliotecii personale („none” = fără organizare)
        public string LibraryCustomSpec = "";     // JSON pe o linie pentru modul de organizare personalizat („custom”)
        public string LibraryGroup = "author";
        public string DictNoticeOff = "";         // limbile pentru care anunțul „lipsește dicționarul” nu se mai arată (ro,fr,...)    // gruparea în tab-ul Descărcări (author, folder, none)
        public int LibraryRepair;                 // ultima reparație automată a bibliotecii rulată (1 = titlurile articolelor JSTOR)
        public string LibrarySort = "date_desc";  // ordonarea implicită în tab-ul Descărcări (date_desc, date_asc, org, title, author, size)

        public static string Dir
        {
            get
            {
                // BOOKDOWNLOADER_DATA: alt folder de date (pentru teste, ca setările reale să nu fie atinse)
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                if (!string.IsNullOrEmpty(custom)) return custom;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BookDownloader");
            }
        }

        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static string DefaultFolder()
        {
            if (Platform.IsLinux) return Path.Combine(Platform.DownloadsDir, "Book Downloader");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "Downloads", "Book Downloader");
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            s.DownloadFolder = DefaultFolder();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (k == "DownloadFolder" && v.Length > 0) s.DownloadFolder = v;
                        else if (k == "AutoUpdateMirrors") s.AutoUpdateMirrors = v == "1";
                        else if (k == "OpenBrowserOnFailure") s.OpenBrowserOnFailure = v == "1";
                        else if (k == "Theme" && v.Length > 0) s.Theme = v;
                        else if (k == "VerifyMd5") s.VerifyMd5 = v == "1";
                        else if (k == "SwitchSlowProviders") s.SwitchSlowProviders = v == "1";
                        else if (k == "StoreCategoriesOff") s.StoreCategories = v;
                        else if (k == "AutoCheckUpdates") s.AutoCheckUpdates = v == "1";
                        else if (k == "BookSources") s.BookSources = v;
                        else if (k == "TopicLangs" && v.Length > 0) s.TopicLangs = v;
                        else if (k == "StoreCities") s.StoreCities = v;
                        else if (k == "StoreIncludeOnline") s.StoreIncludeOnline = v == "1";
                        else if (k == "StoreMode") int.TryParse(v, out s.StoreMode);
                        else if (k == "StoreKind") int.TryParse(v, out s.StoreKind);
                        else if (k == "CustomTheme") s.CustomTheme = v;
                        else if (k == "OpenAlexKey") s.OpenAlexKey = v;
                        else if (k == "GoogleBooksKey") s.GoogleBooksKey = v;
                        else if (k == "WindowBounds") s.WindowBounds = v;
                        else if (k == "WindowMaximized") s.WindowMaximized = v == "1";
                        else if (k == "CalibrePath") s.CalibrePath = v;
                        else if (k == "MapView") s.MapView = v;
                        else if (k == "MapFilters") s.MapFilters = v;
                        else if (k == "WatchBrowserDownloads") s.WatchBrowserDownloads = v == "1";
                        else if (k == "MoveBrowserDownloads") s.MoveBrowserDownloads = v == "1";
                        else if (k == "BrowserDownloadFolder") s.BrowserDownloadFolder = v;
                        else if (k == "LibraryOrganization" && v.Length > 0) s.LibraryOrganization = v;
                        else if (k == "LibraryCustomSpec") s.LibraryCustomSpec = v;
                        else if (k == "LibrarySort" && v.Length > 0) s.LibrarySort = v;
                        else if (k == "LibraryGroup" && v.Length > 0) s.LibraryGroup = v;
                        else if (k == "DictNoticeOff") s.DictNoticeOff = v;
                        else if (k == "LibraryRepair") int.TryParse(v, out s.LibraryRepair);
                        else if (k == "MaxParallelDownloads")
                        {
                            int n;
                            if (int.TryParse(v, out n) && n >= 1 && n <= 10) s.MaxParallelDownloads = n;
                        }
                    }
                }
            }
            catch { }
            s.loadedOpenAlexKey = s.OpenAlexKey;
            s.loadedGoogleBooksKey = s.GoogleBooksKey;
            return s;
        }

        // cheile API așa cum erau la pornire: dacă altă fereastră a aplicației le-a salvat între timp, nu le ștergem
        string loadedOpenAlexKey = "", loadedGoogleBooksKey = "";

        static string ReadSaved(string key)
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    if (line.StartsWith(key + "=", StringComparison.Ordinal)) return line.Substring(key.Length + 1).Trim();
            }
            catch { }
            return null;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                // o cheie neschimbată aici, dar salvată între timp de altă instanță, se păstrează
                string saved = ReadSaved("OpenAlexKey");
                if (OpenAlexKey == loadedOpenAlexKey && !string.IsNullOrEmpty(saved)) OpenAlexKey = saved;
                saved = ReadSaved("GoogleBooksKey");
                if (GoogleBooksKey == loadedGoogleBooksKey && !string.IsNullOrEmpty(saved)) GoogleBooksKey = saved;
                var sb = new StringBuilder();
                sb.AppendLine("DownloadFolder=" + DownloadFolder);
                sb.AppendLine("AutoUpdateMirrors=" + (AutoUpdateMirrors ? "1" : "0"));
                sb.AppendLine("OpenBrowserOnFailure=" + (OpenBrowserOnFailure ? "1" : "0"));
                sb.AppendLine("MaxParallelDownloads=" + MaxParallelDownloads);
                sb.AppendLine("Theme=" + Theme);
                sb.AppendLine("VerifyMd5=" + (VerifyMd5 ? "1" : "0"));
                sb.AppendLine("SwitchSlowProviders=" + (SwitchSlowProviders ? "1" : "0"));
                sb.AppendLine("StoreCategoriesOff=" + StoreCategories);
                sb.AppendLine("AutoCheckUpdates=" + (AutoCheckUpdates ? "1" : "0"));
                sb.AppendLine("BookSources=" + BookSources);
                sb.AppendLine("TopicLangs=" + TopicLangs);
                sb.AppendLine("StoreCities=" + StoreCities);
                sb.AppendLine("StoreIncludeOnline=" + (StoreIncludeOnline ? "1" : "0"));
                sb.AppendLine("StoreMode=" + StoreMode);
                sb.AppendLine("StoreKind=" + StoreKind);
                sb.AppendLine("CustomTheme=" + CustomTheme);
                sb.AppendLine("OpenAlexKey=" + OpenAlexKey);
                sb.AppendLine("GoogleBooksKey=" + GoogleBooksKey);
                sb.AppendLine("WindowBounds=" + WindowBounds);
                sb.AppendLine("WindowMaximized=" + (WindowMaximized ? "1" : "0"));
                sb.AppendLine("CalibrePath=" + CalibrePath);
                sb.AppendLine("MapView=" + MapView);
                sb.AppendLine("MapFilters=" + MapFilters);
                sb.AppendLine("WatchBrowserDownloads=" + (WatchBrowserDownloads ? "1" : "0"));
                sb.AppendLine("MoveBrowserDownloads=" + (MoveBrowserDownloads ? "1" : "0"));
                sb.AppendLine("BrowserDownloadFolder=" + BrowserDownloadFolder);
                sb.AppendLine("LibraryOrganization=" + LibraryOrganization);
                sb.AppendLine("LibraryCustomSpec=" + (LibraryCustomSpec ?? "").Replace("\r", "").Replace("\n", ""));
                sb.AppendLine("LibrarySort=" + (LibrarySort ?? "date_desc"));
                sb.AppendLine("LibraryGroup=" + (LibraryGroup ?? "author"));
                sb.AppendLine("DictNoticeOff=" + (DictNoticeOff ?? ""));
                sb.AppendLine("LibraryRepair=" + LibraryRepair);
                // scriere sigură: întâi într-un fișier temporar, apoi înlocuire (o întrerupere nu lasă setările pe jumătate)
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                loadedOpenAlexKey = OpenAlexKey;
                loadedGoogleBooksKey = GoogleBooksKey;
            }
            catch { }
        }
    }

    public class HttpResult
    {
        public int Status;
        public string Body = "";
        public string FinalUrl;
        public string Error;
        public bool Ok { get { return Error == null && Status >= 200 && Status < 300; } }
    }

    /// <summary>Cereri HTTP comune (echivalentul src/http.ts din proiectul original).</summary>
    public static class Http
    {
        public const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        public static readonly CookieContainer Cookies = new CookieContainer();
        static HttpClient pageClient;
        static HttpClient fileClient;

        public static void Init()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            }
            ServicePointManager.DefaultConnectionLimit = 16;
            pageClient = Create(TimeSpan.FromSeconds(30));
            fileClient = Create(Timeout.InfiniteTimeSpan);
        }

        static HttpClient Create(TimeSpan timeout)
        {
            var handler = new HttpClientHandler();
            handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            handler.CookieContainer = Cookies;
            handler.UseCookies = true;
            handler.AllowAutoRedirect = true;
            var c = new HttpClient(handler);
            c.Timeout = timeout;
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
                "text/html,application/xhtml+xml,application/xml;q=0.9,application/json;q=0.8,*/*;q=0.7");
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ro-RO,ro;q=0.9,en-US;q=0.8,en;q=0.7");
            return c;
        }

        public static HttpClient FileClient { get { return fileClient; } }

        public static Task<HttpResult> GetText(string url, CancellationToken ct)
        {
            return GetText(url, ct, TimeSpan.Zero);
        }

        /// <summary>Descarcă o pagină ca text. timeout = 0 înseamnă timpul implicit (30 s).</summary>
        public static async Task<HttpResult> GetText(string url, CancellationToken ct, TimeSpan timeout)
        {
            var r = new HttpResult();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (timeout > TimeSpan.Zero) cts.CancelAfter(timeout);
                try
                {
                    using (var resp = await pageClient.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token))
                    {
                        r.Status = (int)resp.StatusCode;
                        r.FinalUrl = resp.RequestMessage != null && resp.RequestMessage.RequestUri != null
                            ? resp.RequestMessage.RequestUri.ToString() : url;
                        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                        string charset = resp.Content.Headers.ContentType != null ? resp.Content.Headers.ContentType.CharSet : null;
                        r.Body = Decode(bytes, charset);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    r.Error = "timp expirat";
                }
                catch (Exception ex)
                {
                    r.Error = Inner(ex).Message;
                }
            }
            return r;
        }

        /// <summary>POST fără conținut (unele API-uri cer POST chiar și pentru citire).</summary>
        public static async Task<HttpResult> PostText(string url, CancellationToken ct, TimeSpan timeout)
        {
            var r = new HttpResult();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout);
                try
                {
                    using (var resp = await pageClient.PostAsync(url, new StringContent(""), cts.Token))
                    {
                        r.Status = (int)resp.StatusCode;
                        r.FinalUrl = resp.RequestMessage.RequestUri.ToString();
                        r.Body = Decode(await resp.Content.ReadAsByteArrayAsync(), null);
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; r.Error = "timp expirat"; }
                catch (Exception ex) { r.Error = Inner(ex).Message; }
            }
            return r;
        }

        /// <summary>Decodează folosind charset-ul din antet sau din &lt;meta&gt;; implicit UTF-8.</summary>
        static string Decode(byte[] bytes, string charset)
        {
            Encoding enc = null;
            if (string.IsNullOrEmpty(charset))
            {
                string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
                var m = Regex.Match(head, "<meta[^>]+charset\\s*=\\s*[\"']?([\\w-]+)", RegexOptions.IgnoreCase);
                if (m.Success) charset = m.Groups[1].Value;
            }
            if (!string.IsNullOrEmpty(charset))
            {
                try { enc = Encoding.GetEncoding(charset.Trim('"', '\'')); } catch { enc = null; }
            }
            return (enc ?? Encoding.UTF8).GetString(bytes);
        }

        /// <summary>O cerere către API-ul GitHub. Cu token doar dacă e dat în BOOKDOWNLOADER_GITHUB_TOKEN
        /// (testele automate, unde limita de cereri fără token e comună tuturor); altfel ca până acum.</summary>
        public static HttpRequestMessage GitHubApi(string url)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            string token = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_GITHUB_TOKEN");
            if (!string.IsNullOrEmpty(token) && url.StartsWith("https://api.github.com/", StringComparison.Ordinal))
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            return req;
        }

        public static Exception Inner(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }

        /// <summary>Pagini de verificare anti-bot (Cloudflare, DDoS-Guard, captcha). Aplicația nu le ocolește.</summary>
        public static bool IsChallenge(HttpResult r)
        {
            string b = r.Body ?? "";
            // Paginile normale pot încărca scriptul Cloudflare „challenge-platform”; îl socotim verificare
            // doar împreună cu un cod de blocare.
            if (b.Contains("cf_chl_") || b.Contains("<title>Just a moment") || b.Contains("Attention Required! | Cloudflare")
                || b.Contains("altcha") || b.Contains("are you are robot") || b.Contains("проверка на робота")
                || b.Contains("DDoS-Guard") || b.Contains("captcha-delivery.com"))
                return true;
            // pagini minuscule care doar se reîncarcă după ce setează un cookie din JavaScript
            if (b.Length < 600 && (b.Contains("location.reload") || b.Contains("document.cookie"))) return true;
            bool blockedStatus = r.Status == 403 || r.Status == 503 || r.Status == 429 || r.Status == 202;
            return blockedStatus && (b.Contains("challenge-platform") || b.Contains("ddos-guard") || b.Contains("captcha")
                                     || b.Length < 3000);
        }

        public static string HostOf(string url)
        {
            // host[:port] (portul doar dacă nu e cel implicit): două servere pe același host sunt provideri diferiți
            try { return new Uri(url).Authority; } catch { return url; }
        }
    }

    public static class Html
    {
        static readonly Regex Tags = new Regex("<[^>]+>", RegexOptions.Singleline);
        static readonly Regex Spaces = new Regex(@"\s+");

        public static string Text(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            string t = Tags.Replace(html, " ");
            t = WebUtility.HtmlDecode(t);
            return Spaces.Replace(t, " ").Trim();
        }

        public static string Attr(string tag, string name)
        {
            var m = Regex.Match(tag, "\\b" + name + "\\s*=\\s*(\"([^\"]*)\"|'([^']*)')", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string v = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            return WebUtility.HtmlDecode(v);
        }

        public static string Resolve(string baseUrl, string href)
        {
            if (string.IsNullOrEmpty(href)) return null;
            try
            {
                return new Uri(new Uri(baseUrl), href.Trim()).AbsoluteUri;
            }
            catch { return null; }
        }
    }

    public static class FileNames
    {
        public static string Sanitize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "fisier";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var sb = new StringBuilder();
            foreach (char c in name) sb.Append(invalid.Contains(c) ? ' ' : c);
            string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.');
            if (s.Length > 150) s = s.Substring(0, 150).Trim();
            return s.Length == 0 ? "fisier" : s;
        }

        public static string Unique(string folder, string fileName)
        {
            string ext = Path.GetExtension(fileName) ?? "";
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrEmpty(stem)) stem = "fisier";
            // trunchiem sigur numele înainte de Path.Combine ca nici destinația, nici .tmp să nu depășească MAX_PATH (260)
            int maxStem = Math.Max(8, 240 - (folder != null ? folder.Length : 0) - 1 - ext.Length - 10);
            if (stem.Length > maxStem) stem = stem.Substring(0, maxStem).Trim().TrimEnd('.');
            if (stem.Length == 0) stem = "fisier";

            string path = Path.Combine(folder, stem + ext);
            if (!File.Exists(path)) return path;
            for (int i = 2; i < 1000; i++)
            {
                string p = Path.Combine(folder, stem + " (" + i + ")" + ext);
                if (!File.Exists(p)) return p;
            }
            return Path.Combine(folder, stem + " " + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }
    }
}
