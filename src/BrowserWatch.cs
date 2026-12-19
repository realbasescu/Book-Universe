using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace BookDownloader
{
    public class OpenedWork
    {
        public string Title = "";
        public List<string> Authors = new List<string>();
        public int? Year;
        public bool IsArticle;
        public string Venue = "";
        public string Language = "";
        public string Md5 = "";
        public string Doi = "";
        public string Isbn = "";
        public string Source = "";
        public string Url = "";
        public string Host = "";
        public string OpenedAtUtc = "";
        public bool Consumed;
    }

    /// <summary>
    /// Detectează în folderul de descărcări al browserului (ex. Chrome, inclusiv cu extensie VPN) lucrările găsite și
    /// deschise din aplicație, apoi le copiază sau le mută în biblioteca aplicației ca „descărcat în browser”.
    /// </summary>
    public sealed class BrowserWatch : IDisposable
    {
        static readonly object trackLock = new object();
        static readonly List<OpenedWork> tracked = new List<OpenedWork>();
        static bool trackedLoaded;

        static readonly HashSet<string> IncompleteExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".crdownload", ".part", ".tmp", ".opdownload", ".download", ".partial"
        };

        static readonly string[] KnownBookDomains =
        {
            "annas-archive", "libgen", "welib", "z-lib", "singlelogin", "sci-hub", "archive.org", "gutenberg",
            "memoryoftheworld", "randombook", "doi.org", "core.ac.uk", "doaj", "openalex", "springer",
            "sciencedirect", "wiley", "jstor", "arxiv", "tandfonline", "researchgate", "academia",
            "booksdl", "books.ms", "library.lol", "wikimedia", "wikisource", "openlibrary"
        };

        static string PendingPath { get { return Path.Combine(AppSettings.Dir, "browser-pending.json"); } }
        static string SeenPath { get { return Path.Combine(AppSettings.Dir, "browser-seen.txt"); } }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        public static string GetSystemDownloadsFolder()
        {
            if (Platform.IsLinux) return Platform.DownloadsDir;
            IntPtr ptr = IntPtr.Zero;
            try
            {
                Guid downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    string p = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                }
            }
            catch { }
            finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        // ------------------------------------------------------------------ lucrări deschise din aplicație

        public static void TrackOpened(OpenedWork w)
        {
            if (w == null) return;
            lock (trackLock)
            {
                EnsureTrackedLoadedLocked();
                if (string.IsNullOrEmpty(w.OpenedAtUtc)) w.OpenedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(w.Host) && !string.IsNullOrEmpty(w.Url)) w.Host = Http.HostOf(w.Url);
                PruneTrackedLocked();
                tracked.Insert(0, w);
                if (tracked.Count > 50) tracked.RemoveRange(50, tracked.Count - 50);
                SaveTrackedLocked();
            }
        }

        public static void TrackBook(Book b, string url)
        {
            if (b == null) return;
            TrackOpened(new OpenedWork
            {
                Title = b.Title ?? "",
                Authors = (b.Authors ?? new List<string>()).ToList(),
                Year = b.Year,
                IsArticle = false,
                Venue = b.Publisher ?? "",
                Language = b.Language ?? "",
                Md5 = b.HasMd5 ? b.Id.ToLowerInvariant() : "",
                Isbn = b.Isbn ?? "",
                Source = b.Source ?? "",
                Url = url ?? "",
            });
        }

        public static void TrackArticle(Article a, string url)
        {
            if (a == null) return;
            TrackOpened(new OpenedWork
            {
                Title = a.Title ?? "",
                Authors = (a.Authors ?? new List<string>()).ToList(),
                Year = a.Year,
                IsArticle = true,
                Venue = a.Venue ?? "",
                Language = a.Language ?? "",
                Doi = a.Doi ?? "",
                Source = a.Source ?? "",
                Url = url ?? "",
            });
        }

        public static void TrackWork(Work w, string url)
        {
            if (w == null) return;
            TrackOpened(new OpenedWork
            {
                Title = w.Title ?? "",
                Authors = (w.Authors ?? new List<string>()).ToList(),
                Year = w.Year,
                IsArticle = w.IsArticle,
                Venue = w.Venue ?? "",
                Language = w.Languages != null && w.Languages.Count > 0 ? w.Languages[0] : "",
                Md5 = w.Book != null && w.Book.HasMd5 ? w.Book.Id.ToLowerInvariant() : "",
                Doi = w.Doi ?? "",
                Isbn = w.Isbn ?? "",
                Source = w.Sources != null && w.Sources.Count > 0 ? w.Sources[0] : "",
                Url = url ?? "",
            });
        }

        static void EnsureTrackedLoadedLocked()
        {
            if (trackedLoaded) return;
            trackedLoaded = true;
            try
            {
                if (!File.Exists(PendingPath)) return;
                var d = Json().DeserializeObject(File.ReadAllText(PendingPath, Encoding.UTF8)) as Dictionary<string, object>;
                foreach (var it in J.Objs(d, "items"))
                {
                    var w = new OpenedWork
                    {
                        Title = J.Str(it, "title"),
                        Venue = J.Str(it, "venue"),
                        Language = J.Str(it, "lang"),
                        Md5 = J.Str(it, "md5"),
                        Doi = J.Str(it, "doi"),
                        Isbn = J.Str(it, "isbn"),
                        Source = J.Str(it, "source"),
                        Url = J.Str(it, "url"),
                        Host = J.Str(it, "host"),
                        OpenedAtUtc = J.Str(it, "at"),
                    };
                    object art; if (it.TryGetValue("art", out art) && art is bool) w.IsArticle = (bool)art;
                    object cons; if (it.TryGetValue("consumed", out cons) && cons is bool) w.Consumed = (bool)cons;
                    int y; if (int.TryParse(J.Str(it, "year"), out y) && y > 0) w.Year = y;
                    foreach (var a in J.Strs(it, "authors")) w.Authors.Add(a);
                    tracked.Add(w);
                }
                PruneTrackedLocked();
            }
            catch { }
        }

        static void PruneTrackedLocked()
        {
            DateTime cutoff = DateTime.UtcNow.AddHours(-2);
            tracked.RemoveAll(w =>
            {
                DateTime dt;
                return !DateTime.TryParse(w.OpenedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt) || dt < cutoff;
            });
        }

        static void SaveTrackedLocked()
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                var arr = tracked.Select(w => new Dictionary<string, object>
                {
                    { "title", w.Title }, { "authors", w.Authors.ToArray() }, { "year", w.Year.HasValue ? (object)w.Year.Value : null },
                    { "art", w.IsArticle }, { "venue", w.Venue }, { "lang", w.Language }, { "md5", w.Md5 }, { "doi", w.Doi },
                    { "isbn", w.Isbn }, { "source", w.Source }, { "url", w.Url }, { "host", w.Host }, { "at", w.OpenedAtUtc },
                    { "consumed", w.Consumed }
                }).ToArray();
                File.WriteAllText(PendingPath, Json().Serialize(new Dictionary<string, object> { { "items", arr } }), Encoding.UTF8);
            }
            catch { }
        }

        // ------------------------------------------------------------------ Zone.Identifier (Windows NTFS ADS)

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        static void ReadZoneIdentifier(string path, out int zoneId, out string hostUrl, out string referrerUrl)
        {
            zoneId = -1;
            hostUrl = "";
            referrerUrl = "";
            if (Platform.IsLinux)
            {
                // Chrome, Chromium și Firefox pun pe Linux sursa descărcării în atributele extinse (xattr)
                hostUrl = Platform.GetXattr(path, "user.xdg.origin.url");
                referrerUrl = Platform.GetXattr(path, "user.xdg.referrer.url");
                if (hostUrl.Length > 0 || referrerUrl.Length > 0) zoneId = 3;
                return;
            }
            try
            {
                string full = Path.GetFullPath(path);
                using (var h = CreateFile(@"\\?\" + full + ":Zone.Identifier", 0x80000000 /*GENERIC_READ*/, 1 /*FILE_SHARE_READ*/, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0x80, IntPtr.Zero))
                {
                    if (h.IsInvalid) return;
                    using (var fs = new FileStream(h, FileAccess.Read))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase))
                            {
                                int z;
                                if (int.TryParse(line.Substring(7).Trim(), out z)) zoneId = z;
                            }
                            else if (line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase))
                                hostUrl = line.Substring(8).Trim();
                            else if (line.StartsWith("ReferrerUrl=", StringComparison.OrdinalIgnoreCase))
                                referrerUrl = line.Substring(12).Trim();
                        }
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ potrivire locală (funcționează și cu extensie VPN în Chrome)

        static readonly HashSet<string> EbookStrictExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".epub", ".mobi", ".azw3", ".azw", ".djvu", ".fb2", ".cbz", ".cbr", ".chm", ".lit"
        };

        /// <summary>Potrivește un fișier descărcat în browser cu o lucrare deschisă din aplicație; null dacă e un fișier oarecare.</summary>
        public static OpenedWork MatchTrackedWork(string filePath, BookMetadata meta)
        {
            int dummy;
            FileInfo fi = null;
            try { if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath)) fi = new FileInfo(filePath); } catch { }
            return MatchTrackedWorkDetailed(filePath, meta, fi, out dummy);
        }

        public static OpenedWork MatchTrackedWorkDetailed(string filePath, BookMetadata meta, FileInfo info, out int matchScore)
        {
            matchScore = 0;
            List<OpenedWork> cand;
            lock (trackLock)
            {
                EnsureTrackedLoadedLocked();
                PruneTrackedLocked();
                cand = tracked.ToList();
            }
            if (cand.Count == 0) return null;

            string ext = Path.GetExtension(filePath ?? "");
            string rawNameNoExt = Path.GetFileNameWithoutExtension(filePath ?? "");
            bool adminJunk = BookMetadataReader.IsNonBookAdminName(rawNameNoExt) ||
                             (meta != null && !string.IsNullOrEmpty(meta.Title) && BookMetadataReader.IsNonBookAdminName(meta.Title));

            DateTime fileTimeUtc = DateTime.UtcNow;
            if (info != null)
            {
                fileTimeUtc = info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
            }

            int zoneId;
            string hostUrl, refUrl;
            ReadZoneIdentifier(filePath, out zoneId, out hostUrl, out refUrl);
            string zoneCombined = (hostUrl + " " + refUrl).ToLowerInvariant();
            string fnameFold = Relevance.Fold(rawNameNoExt);
            string fnameCompact = Regex.Replace(fnameFold, @"[^a-z0-9]", "");
            string metaTitleFold = Relevance.Fold(meta != null ? meta.Title : "");
            string metaDoi = (meta != null ? meta.Doi : "") ?? "";

            OpenedWork best = null;
            int bestScore = 0;
            foreach (var w in cand)
            {
                DateTime opened;
                if (!DateTime.TryParse(w.OpenedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out opened))
                    continue;
                // Un fișier creat/modificat mai devreme decât click-ul din aplicație NU poate proveni din acel click
                if (info != null && fileTimeUtc < opened.AddSeconds(-15))
                    continue;

                double ageMins = (DateTime.UtcNow - opened).TotalMinutes;
                int score = 0;

                if (!string.IsNullOrEmpty(w.Md5) && (fnameFold.Contains(w.Md5) || zoneCombined.Contains(w.Md5)))
                    score = Math.Max(score, 100);
                if (!string.IsNullOrEmpty(w.Doi))
                {
                    string dl = w.Doi.ToLowerInvariant();
                    string dClean = Regex.Replace(dl, @"[^a-z0-9]", "");
                    if (metaDoi.Equals(dl, StringComparison.OrdinalIgnoreCase) || zoneCombined.Contains(dl) ||
                        (dClean.Length >= 6 && fnameCompact.Contains(dClean)))
                        score = Math.Max(score, 100);
                }
                if (!string.IsNullOrEmpty(w.Isbn))
                {
                    string isbn = Regex.Replace(w.Isbn, @"[^0-9Xx]", "").ToLowerInvariant();
                    if (isbn.Length >= 10 && (fnameFold.Contains(isbn) || zoneCombined.Contains(isbn)))
                        score = Math.Max(score, 100);
                }

                // Potrivire după identificatorul / slug-ul din URL (ex. archive.org/details/papalprimacyfrom0000scha -> papalprimacyfrom0000scha.epub)
                if (!string.IsNullOrEmpty(w.Url) && fnameCompact.Length >= 6)
                {
                    try
                    {
                        var uri = new Uri(w.Url);
                        foreach (var seg in uri.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string sc = Regex.Replace(Relevance.Fold(Uri.UnescapeDataString(seg)), @"[^a-z0-9]", "");
                            if (sc.Length < 6) continue;
                            if (sc == "details" || sc == "download" || sc == "books" || sc == "article" || sc == "search" || sc == "viewer") continue;
                            if (fnameCompact.Contains(sc) || (fnameCompact.Length >= 8 && sc.Contains(fnameCompact)))
                                score = Math.Max(score, 95);
                        }
                    }
                    catch { }
                }

                var req = Relevance.Required(w.Title);
                if (req.Count > 0)
                {
                    var fileWords = Relevance.Words(fnameFold + " " + metaTitleFold);
                    int matched = req.Count(t => fileWords.Any(fw => Relevance.WordMatch(t, fw)) || (t.Length >= 4 && fnameCompact.Contains(t)));
                    double ratio = (double)matched / req.Count;
                    if (ratio >= 0.50 && matched >= Math.Min(2, req.Count)) score = Math.Max(score, 80);
                    else if (matched >= 1 && req.Any(t => t.Length >= 5 && (fileWords.Any(fw => Relevance.WordMatch(t, fw)) || fnameCompact.Contains(t)))) score = Math.Max(score, 55);
                }

                if (w.Authors != null && w.Authors.Count > 0)
                {
                    string surname = Relevance.Surname(w.Authors[0]);
                    if (surname.Length >= 3)
                    {
                        string surCompact = Regex.Replace(surname, @"[^a-z0-9]", "");
                        string surPref = surCompact.Length >= 4 ? surCompact.Substring(0, 4) : surCompact;
                        var allAuthorWords = Relevance.Words(fnameFold + " " + (meta != null ? string.Join(" ", meta.Authors) : ""));
                        bool authHit = allAuthorWords.Any(aw => Relevance.WordMatch(surname, aw)) ||
                                       (surCompact.Length >= 4 && fnameCompact.Contains(surCompact)) ||
                                       (score >= 55 && surPref.Length >= 4 && fnameCompact.Contains(surPref));
                        if (authHit)
                        {
                            if (score >= 55) score += 20;
                            else if (w.Year.HasValue && fnameFold.Contains(w.Year.Value.ToString())) score = Math.Max(score, 65);
                        }
                    }
                }

                if (score < 55 && !w.Consumed && !adminJunk && ageMins <= 30)
                {
                    string h = (w.Host ?? "").ToLowerInvariant();
                    if ((h.Length > 0 && zoneCombined.Contains(h)) || KnownBookDomains.Any(dom => zoneCombined.Contains(dom)))
                        score = Math.Max(score, 55);
                }

                // extensiile VPN din Chrome rescriu/ascund uneori ReferrerUrl / HostUrl sau Zone.Identifier:
                // acceptăm fallback-ul de sesiune o singură dată pe lucrare, în <= 15 min, pentru formate de carte/articol
                // și niciodată pentru fișiere administrative (facturi, adeverințe, contracte, documente Word vechi).
                if (score < 45 && !w.Consumed && !adminJunk && w == cand[0] && ageMins <= 15.0 && (zoneId >= 3 || zoneId == -1) &&
                    EbookStrictExts.Contains(ext) && (info == null || fileTimeUtc >= opened.AddSeconds(-10)))
                {
                    score = 45;
                }

                if (score < 55 && w.Consumed) continue;
                if (score > bestScore) { bestScore = score; best = w; }
            }
            matchScore = bestScore;
            return bestScore >= 45 ? best : null;
        }

        static void MarkConsumed(OpenedWork w)
        {
            if (w == null) return;
            lock (trackLock)
            {
                w.Consumed = true;
                SaveTrackedLocked();
            }
        }

        // ------------------------------------------------------------------ supraveghetorul folderului de browser

        readonly object watchLock = new object();
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> preExisting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> inFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime watchStartedUtc = DateTime.UtcNow;
        FileSystemWatcher watcher;
        System.Threading.Timer pollTimer;
        string browserFolder = "";
        string appFolder = "";
        Func<bool> getMoveMode;
        Func<string> getOrgMode;
        Action<LibraryEntry> onImported;
        bool seenLoaded;

        public void Configure(string browserDir, string appDir, bool enabled, Func<bool> moveMode, Func<string> orgMode, Action<LibraryEntry> importedCallback)
        {
            Stop();
            browserFolder = string.IsNullOrWhiteSpace(browserDir) ? GetSystemDownloadsFolder() : browserDir.Trim();
            appFolder = string.IsNullOrWhiteSpace(appDir) ? AppSettings.DefaultFolder() : appDir.Trim();
            getMoveMode = moveMode;
            getOrgMode = orgMode;
            onImported = importedCallback;
            if (!enabled || !Directory.Exists(browserFolder)) return;

            watchStartedUtc = DateTime.UtcNow;
            lock (watchLock)
            {
                if (!seenLoaded) { LoadSeenLocked(); seenLoaded = true; }
                preExisting.Clear();
                try
                {
                    foreach (var f in Directory.GetFiles(browserFolder))
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            preExisting.Add(Path.GetFullPath(f) + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            try
            {
                watcher = new FileSystemWatcher(browserFolder)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
                };
                watcher.Created += (s, e) => EnqueueCandidate(e.FullPath);
                watcher.Renamed += (s, e) => EnqueueCandidate(e.FullPath);
                watcher.Changed += (s, e) => EnqueueCandidate(e.FullPath);
                watcher.EnableRaisingEvents = true;
                pollTimer = new System.Threading.Timer(_ => PollOnce(), null, 3000, 3000);
            }
            catch { }
        }

        void LoadSeenLocked()
        {
            try
            {
                if (File.Exists(SeenPath))
                    foreach (var l in File.ReadAllLines(SeenPath, Encoding.UTF8)) if (l.Length > 0) seen.Add(l);
            }
            catch { }
        }

        void RecordSeenLocked(string sig)
        {
            if (!seen.Add(sig)) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                File.AppendAllText(SeenPath, sig + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        void PollOnce()
        {
            try
            {
                if (string.IsNullOrEmpty(browserFolder) || !Directory.Exists(browserFolder)) return;
                foreach (var f in Directory.GetFiles(browserFolder)) EnqueueCandidate(f);
            }
            catch { }
        }

        void EnqueueCandidate(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string ext = Path.GetExtension(path);
            if (IncompleteExts.Contains(ext) || !BookMetadataReader.IsSupported(path)) return;

            lock (watchLock)
            {
                if (!inFlight.Add(path)) return;
            }
            Task.Run(async () =>
            {
                try { await ProcessCandidateAsync(path).ConfigureAwait(false); }
                finally { lock (watchLock) inFlight.Remove(path); }
            });
        }

        async Task ProcessCandidateAsync(string path)
        {
            // așteptăm până când browserul (inclusiv Chrome + VPN) termină scrierea și fișierul e stabil
            long stableSize = -1;
            int stableTicks = 0;
            for (int i = 0; i < 30; i++)
            {
                if (!File.Exists(path)) return;
                long sz = -1;
                bool readable = false;
                try
                {
                    var fi = new FileInfo(path);
                    sz = fi.Length;
                    if (sz > 512)
                    {
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { readable = true; }
                    }
                }
                catch { }
                if (readable && sz > 512 && sz == stableSize)
                {
                    stableTicks++;
                    if (stableTicks >= 2) break;
                }
                else
                {
                    stableSize = sz;
                    stableTicks = 0;
                }
                await Task.Delay(1000).ConfigureAwait(false);
            }

            if (!File.Exists(path)) return;
            FileInfo info;
            try { info = new FileInfo(path); } catch { return; }
            if (!info.Exists || info.Length <= 512) return;

            string sig = Path.GetFullPath(path) + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
            lock (watchLock) { if (seen.Contains(sig) || preExisting.Contains(sig)) return; }
            DateTime fileStamp = info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
            if (fileStamp < watchStartedUtc.AddSeconds(-15))
            {
                lock (watchLock) preExisting.Add(sig);
                return;
            }

            // verificăm dacă fișierul nu e deja o programă/pagină HTML
            try
            {
                var buf = new byte[4096];
                int n;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = fs.Read(buf, 0, buf.Length);
                string sniff = FileSafety.Sniff(buf, n);
                if (sniff == "exe" || sniff == "script" || sniff == "html")
                {
                    lock (watchLock) RecordSeenLocked(sig);
                    return;
                }
            }
            catch { return; }

            var meta = BookMetadataReader.Extract(path);
            int score;
            var matched = MatchTrackedWorkDetailed(path, meta, info, out score);
            if (matched == null)
            {
                // nu e o lucrare deschisă din aplicație: îl ignorăm (fără să-l atingem)
                return;
            }

            MarkConsumed(matched);
            lock (watchLock) RecordSeenLocked(sig);

            try
            {
                if (string.IsNullOrWhiteSpace(appFolder)) return;
                Directory.CreateDirectory(appFolder);
                if (LibraryStore.FindExactDuplicate(appFolder, path, info.Length) != null)
                    return;

                string targetFull = Path.GetFullPath(path);
                string srcDir = LibraryStore.SafeDirName(path);
                bool sameDir = srcDir.Length > 0 && string.Equals(Path.GetFullPath(srcDir), Path.GetFullPath(appFolder), StringComparison.OrdinalIgnoreCase);

                if (!sameDir)
                {
                    targetFull = FileNames.Unique(appFolder, Path.GetFileName(path));
                    string tmp = targetFull + ".tmp";
                    using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await src.CopyToAsync(dst).ConfigureAwait(false);

                    if (new FileInfo(tmp).Length != info.Length)
                    {
                        try { File.Delete(tmp); } catch { }
                        return;
                    }
                    File.Move(tmp, targetFull);

                    if (getMoveMode != null && getMoveMode())
                    {
                        try { File.Delete(path); } catch { }
                    }
                }

                string rel = LibraryStore.RelPathOf(appFolder, targetFull);
                bool useMatchedMeta = score >= 55 || string.IsNullOrWhiteSpace(meta.Title);
                var entry = new LibraryEntry
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                    CurrentRelPath = rel,
                    OriginalRelPath = rel,
                    Origin = "browser",
                    Source = string.IsNullOrEmpty(matched.Source) ? "Browser" : matched.Source,
                    IsArticle = useMatchedMeta ? (matched.IsArticle || meta.IsArticle) : meta.IsArticle,
                    Title = useMatchedMeta && !string.IsNullOrEmpty(matched.Title) ? matched.Title : meta.Title,
                    Authors = useMatchedMeta && matched.Authors != null && matched.Authors.Count > 0 ? matched.Authors.ToList() : meta.Authors,
                    Year = (useMatchedMeta ? matched.Year : null) ?? meta.Year,
                    Venue = !string.IsNullOrEmpty(matched.Venue) ? matched.Venue : meta.Venue,
                    Language = !string.IsNullOrEmpty(matched.Language) ? matched.Language : meta.Language,
                    Format = Path.GetExtension(targetFull).TrimStart('.').ToLowerInvariant(),
                    Doi = !string.IsNullOrEmpty(matched.Doi) ? matched.Doi : meta.Doi,
                    Isbn = !string.IsNullOrEmpty(matched.Isbn) ? matched.Isbn : meta.Isbn,
                    Md5 = matched.Md5 ?? "",
                    BrowserUrl = matched.Url ?? "",
                    FileSize = info.Length,
                    PageCount = meta != null ? meta.PageCount : 0,
                    ContentHash = FileHasher.Sha256(targetFull),
                    AddedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                };

                string org = getOrgMode != null ? getOrgMode() : "none";
                LibraryStore.AddAndOrganize(appFolder, entry, org);
                if (onImported != null) onImported(entry);
            }
            catch { }
        }

        public void Stop()
        {
            if (watcher != null) { try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { } watcher = null; }
            if (pollTimer != null) { try { pollTimer.Dispose(); } catch { } pollTimer = null; }
        }

        public void Dispose() { Stop(); }
    }
}
