using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    public sealed class ScanCandidate
    {
        public string FullPath = "";
        public string FileName = "";
        public string Folder = "";
        public string Format = "";
        public long FileSize;
        public long ModifiedTicks;
        public int PageCount;
        public bool IsArticle;
        public bool LikelyBookOrArticle = true;
        public string FilterReason = "";
        public BookMetadata Meta = new BookMetadata();
        public string PreviousDecision = ""; // "", "keep", "ignore", "imported"
        public bool IsExactDuplicate;
        public string DuplicateNote = "";
        public string ContentHash = "";
        public bool Checked;
    }

    public sealed class ScanDecisionRecord
    {
        public string Key = "";
        public string Path = "";
        public long Size;
        public long Ticks;
        public string Decision = ""; // "keep" | "ignore" | "imported"
        public string UpdatedUtc = "";
    }

    /// <summary>
    /// Clasifică fișierele de pe disc: păstrează cărțile și articolele științifice și exclude facturile,
    /// adeverințele, contractele, scanările scurte și alte documente administrative.
    /// </summary>
    public static class BookArticleClassifier
    {
        static readonly HashSet<string> PrimaryEbookExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".epub", ".mobi", ".azw3", ".azw", ".djvu", ".fb2", ".lit", ".cbz", ".cbr", ".chm"
        };

        static readonly HashSet<string> OfficeTextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".doc", ".docx", ".odt", ".rtf", ".txt"
        };

        static readonly Regex AcademicCueRx = new Regex(
            @"\b(abstract|rezumat|introduction|introducere|bibliography|bibliografie|references|journal|proceedings|transactions|university|universitatea|editura|press|publishing|issn|isbn|doi:|vol\.|volume|issue|chapter|capitolul|partea|prefata|preface)\b",
            RegexOptions.IgnoreCase);

        static readonly Regex IsbnCueRx = new Regex(@"(?:isbn[\s:\-]*[\d\-]{9,17}|\b97[89][\- ]?\d[\d\- ]{8,14}[\dXx]\b)", RegexOptions.IgnoreCase);
        static readonly Regex DoiCueRx = new Regex(@"\b10\.\d{4,9}/[^\s""<>\]\)]+", RegexOptions.IgnoreCase);

        public static ScanCandidate Classify(string fullPath, bool includeOfficeDocs)
        {
            var c = new ScanCandidate
            {
                FullPath = Path.GetFullPath(fullPath),
                FileName = Path.GetFileName(fullPath),
                Folder = Path.GetDirectoryName(fullPath) ?? "",
                Format = Path.GetExtension(fullPath).TrimStart('.').ToLowerInvariant(),
            };

            FileInfo fi;
            try { fi = new FileInfo(fullPath); }
            catch { c.LikelyBookOrArticle = false; c.FilterReason = "fișier inaccesibil"; return c; }
            if (!fi.Exists) { c.LikelyBookOrArticle = false; c.FilterReason = "inexistent"; return c; }

            c.FileSize = fi.Length;
            c.ModifiedTicks = fi.LastWriteTimeUtc.Ticks;

            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            string stem = Path.GetFileNameWithoutExtension(fullPath);

            if (PrimaryEbookExts.Contains(ext))
            {
                if (fi.Length < 5120)
                {
                    c.LikelyBookOrArticle = false;
                    c.FilterReason = "fișier prea mic (<5 KB)";
                    return c;
                }
                c.Meta = BookMetadataReader.Extract(fullPath);
                if (BookMetadataReader.IsNonBookAdminName(stem) || BookMetadataReader.IsNonBookAdminName(c.Meta.Title))
                {
                    c.LikelyBookOrArticle = false;
                    c.FilterReason = "nume de document administrativ";
                    return c;
                }
                c.IsArticle = c.Meta.IsArticle;
                c.LikelyBookOrArticle = true;
                return c;
            }

            if (OfficeTextExts.Contains(ext))
            {
                if (!includeOfficeDocs)
                {
                    c.LikelyBookOrArticle = false;
                    c.FilterReason = "document Word/TXT (dezactivat implicit)";
                    return c;
                }
                if (fi.Length < 100 * 1024)
                {
                    c.LikelyBookOrArticle = false;
                    c.FilterReason = "document text/Word scurt (<100 KB)";
                    return c;
                }
                c.Meta = BookMetadataReader.Extract(fullPath);
                if (BookMetadataReader.IsNonBookAdminName(stem) || BookMetadataReader.IsNonBookAdminName(c.Meta.Title))
                {
                    c.LikelyBookOrArticle = false;
                    c.FilterReason = "document administrativ";
                    return c;
                }
                c.IsArticle = fi.Length < 350 * 1024;
                c.LikelyBookOrArticle = true;
                return c;
            }

            if (ext != ".pdf")
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "format nesuportat";
                return c;
            }

            // Analiză PDF rapidă (primele + ultimele 64 KB)
            if (fi.Length < 25 * 1024)
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "PDF prea mic (<25 KB)";
                return c;
            }

            c.Meta = BookMetadataReader.Extract(fullPath);
            if (BookMetadataReader.IsNonBookAdminName(stem) || BookMetadataReader.IsNonBookAdminName(c.Meta.Title))
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "document administrativ / factură";
                return c;
            }

            int pages = 0;
            bool hasAcademic = false;
            bool hasIsbn = !string.IsNullOrEmpty(c.Meta.Isbn);
            bool hasDoi = !string.IsNullOrEmpty(c.Meta.Doi);
            InspectPdfSignals(fullPath, fi.Length, out pages, out hasAcademic, ref hasIsbn, ref hasDoi);
            c.PageCount = pages;

            if (hasDoi && string.IsNullOrEmpty(c.Meta.Doi)) c.Meta.Doi = "doi";

            // Respingem PDF-urile scurte fără semnale clare de carte/articol
            if (pages > 0 && pages <= 2 && !hasDoi && !hasIsbn)
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "prea puține pagini (" + pages + ")";
                return c;
            }
            if (pages > 2 && pages < 12 && !hasDoi && !hasIsbn && !hasAcademic)
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "document scurt fără repere de articol/carte (" + pages + " pag.)";
                return c;
            }
            if (pages == 0 && fi.Length < 90 * 1024 && !hasDoi && !hasIsbn && !hasAcademic)
            {
                c.LikelyBookOrArticle = false;
                c.FilterReason = "PDF scurt fără repere academice";
                return c;
            }

            c.IsArticle = c.Meta.IsArticle || (hasDoi && pages <= 45) || (pages >= 3 && pages <= 38 && hasAcademic && !hasIsbn);
            c.LikelyBookOrArticle = true;
            return c;
        }

        static void InspectPdfSignals(string path, long len, out int pages, out bool hasAcademic, ref bool hasIsbn, ref bool hasDoi)
        {
            pages = 0;
            hasAcademic = false;
            try
            {
                var chunks = new List<string>();
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int h = (int)Math.Min(65536, fs.Length);
                    var b1 = new byte[h];
                    fs.Read(b1, 0, h);
                    chunks.Add(Encoding.GetEncoding("ISO-8859-1").GetString(b1));
                    if (fs.Length > 65536)
                    {
                        int t = (int)Math.Min(65536, fs.Length - h);
                        fs.Seek(fs.Length - t, SeekOrigin.Begin);
                        var b2 = new byte[t];
                        fs.Read(b2, 0, t);
                        chunks.Add(Encoding.GetEncoding("ISO-8859-1").GetString(b2));
                    }
                }
                string all = string.Join("\n", chunks);
                int maxCount = 0;
                foreach (Match m in Regex.Matches(all, @"/Count\s+(\d+)"))
                {
                    int v;
                    if (int.TryParse(m.Groups[1].Value, out v) && v > maxCount && v < 20000) maxCount = v;
                }
                if (maxCount == 0)
                    maxCount = Regex.Matches(all, @"/Type\s*/Page\b").Count;
                pages = maxCount;
                hasAcademic = AcademicCueRx.IsMatch(all);
                if (!hasIsbn && IsbnCueRx.IsMatch(all)) hasIsbn = true;
                if (!hasDoi && DoiCueRx.IsMatch(all)) hasDoi = true;
            }
            catch { }
        }
    }

    /// <summary>
    /// Memorie persistentă (%APPDATA%\BookDownloader\pc-scan-memory.json) a deciziilor din căutarea generală:
    /// păstrează între update-uri ce fișiere a marcat utilizatorul ca păstrate, ignorate sau deja importate.
    /// </summary>
    public static class PcScanMemory
    {
        static readonly object sync = new object();
        static readonly Dictionary<string, ScanDecisionRecord> map = new Dictionary<string, ScanDecisionRecord>(StringComparer.OrdinalIgnoreCase);
        static bool loaded;

        static string MemoryPath { get { return Path.Combine(AppSettings.Dir, "pc-scan-memory.json"); } }
        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static string KeyFor(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return "";
            try { return Path.GetFullPath(fullPath).ToLowerInvariant(); } catch { return ""; }
        }

        public static void Load()
        {
            lock (sync)
            {
                map.Clear();
                loaded = true;
                try
                {
                    if (!File.Exists(MemoryPath)) return;
                    var root = Json().DeserializeObject(File.ReadAllText(MemoryPath, Encoding.UTF8)) as Dictionary<string, object>;
                    foreach (var d in J.Objs(root, "items"))
                    {
                        var r = new ScanDecisionRecord
                        {
                            Key = J.Str(d, "k"),
                            Path = J.Str(d, "p"),
                            Decision = J.Str(d, "dec"),
                            UpdatedUtc = J.Str(d, "at"),
                        };
                        long sz; if (long.TryParse(J.Str(d, "sz"), out sz)) r.Size = sz;
                        long tk; if (long.TryParse(J.Str(d, "tk"), out tk)) r.Ticks = tk;
                        if (!string.IsNullOrEmpty(r.Key) && !string.IsNullOrEmpty(r.Decision))
                            map[r.Key] = r;
                    }
                }
                catch { }
            }
        }

        public static ScanDecisionRecord Get(string fullPath)
        {
            lock (sync)
            {
                if (!loaded) Load();
                ScanDecisionRecord r;
                return map.TryGetValue(KeyFor(fullPath), out r) ? r : null;
            }
        }

        public static void SetDecision(ScanCandidate c, string decision)
        {
            if (c == null || string.IsNullOrEmpty(c.FullPath)) return;
            lock (sync)
            {
                if (!loaded) Load();
                string key = KeyFor(c.FullPath);
                if (string.IsNullOrEmpty(decision))
                {
                    map.Remove(key);
                }
                else
                {
                    map[key] = new ScanDecisionRecord
                    {
                        Key = key,
                        Path = c.FullPath,
                        Size = c.FileSize,
                        Ticks = c.ModifiedTicks,
                        Decision = decision,
                        UpdatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    };
                }
                c.PreviousDecision = decision ?? "";
            }
        }

        public static void Save()
        {
            lock (sync)
            {
                if (!loaded) return;
                try
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    var arr = map.Values.Select(r => new Dictionary<string, object>
                    {
                        { "k", r.Key }, { "p", r.Path }, { "sz", r.Size }, { "tk", r.Ticks },
                        { "dec", r.Decision }, { "at", r.UpdatedUtc }
                    }).ToArray();
                    string tmp = MemoryPath + ".tmp";
                    File.WriteAllText(tmp, Json().Serialize(new Dictionary<string, object> { { "version", 1 }, { "items", arr } }), Encoding.UTF8);
                    if (File.Exists(MemoryPath)) File.Replace(tmp, MemoryPath, MemoryPath + ".bak");
                    else File.Move(tmp, MemoryPath);
                }
                catch { }
            }
        }
    }

    public sealed class PcImportReport
    {
        public int Imported;
        public int Skipped;
        public int SkippedDuplicates;
        public readonly List<string> Errors = new List<string>();
    }

    public sealed class PcScanProgress
    {
        public string Phase = ""; // "discover" | "analyze" | "done"
        public string CurrentFolder = "";
        public int FoldersScanned;
        public int TotalFilesSeen;
        public int TotalCandidateFiles;
        public int AnalyzedFiles;
        public int BooksFound;
        public int ArticlesFound;
        public int DuplicatesFound;
        public double ElapsedSeconds;
        public int EstimatedRemainingSeconds = -1;
        public double Percent;
    }

    /// <summary>Motorul de căutare în tot computerul și de import sigur (copiere sau mutare) în bibliotecă.</summary>
    public static class PcScanner
    {
        static readonly HashSet<string> SkipDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData",
            "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs",
            "node_modules", ".git", ".vs", ".venv", "venv", "__pycache__", "packages", "Temp"
        };

        // Linux: folderele sistemului (nu au cărți și unele, ca /proc, nu se termină niciodată)
        static readonly HashSet<string> LinuxSystemDirs = new HashSet<string>(StringComparer.Ordinal)
        {
            "/proc", "/sys", "/dev", "/run/user", "/run/lock", "/usr", "/lib", "/lib32", "/lib64", "/libx32", "/bin", "/sbin", "/etc",
            "/var", "/snap", "/boot", "/tmp", "/opt", "/srv", "/lost+found", "/root", "/efi", "/cdrom"
        };

        static readonly HashSet<string> ScanExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".epub", ".mobi", ".azw3", ".azw", ".djvu", ".fb2", ".lit", ".cbz", ".cbr", ".chm",
            ".doc", ".docx", ".odt", ".rtf", ".txt"
        };

        public static List<ScanCandidate> Scan(
            IList<string> roots,
            string appDownloadFolder,
            bool includeFiltered,
            bool includeOfficeDocs,
            Action<string, int, int> onProgress,
            CancellationToken ct)
        {
            Action<PcScanProgress> fwd = null;
            if (onProgress != null)
                fwd = p => onProgress(p.CurrentFolder, p.Phase == "discover" ? p.TotalFilesSeen : p.AnalyzedFiles, p.BooksFound + p.ArticlesFound);
            return ScanWithProgress(roots, appDownloadFolder, includeFiltered, includeOfficeDocs, fwd, ct);
        }

        public static List<ScanCandidate> ScanWithProgress(
            IList<string> roots,
            string appDownloadFolder,
            bool includeFiltered,
            bool includeOfficeDocs,
            Action<PcScanProgress> onDetailedProgress,
            CancellationToken ct)
        {
            PcScanMemory.Load();
            if (!string.IsNullOrWhiteSpace(appDownloadFolder)) LibraryStore.Load(appDownloadFolder);
            string appRoot = string.IsNullOrWhiteSpace(appDownloadFolder) ? "" : Path.GetFullPath(appDownloadFolder).TrimEnd('\\') + "\\";
            var libBySize = BuildLibrarySizeIndex(appDownloadFolder);
            var libShaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var scanBySize = new Dictionary<long, List<ScanCandidate>>();
            var candidateFiles = new List<string>();
            var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long lastEmitMs = -1000;
            int foldersScanned = 0, totalFilesSeen = 0;

            Action<string, string, int, int, int, int, double, int, bool> emit = (phase, curDir, pTotalCand, analyzed, books, arts, pct, eta, force) =>
            {
                if (onDetailedProgress == null) return;
                long nowMs = sw.ElapsedMilliseconds;
                if (!force && nowMs - lastEmitMs < 75) return;
                lastEmitMs = nowMs;
                onDetailedProgress(new PcScanProgress
                {
                    Phase = phase,
                    CurrentFolder = curDir ?? "",
                    FoldersScanned = foldersScanned,
                    TotalFilesSeen = totalFilesSeen,
                    TotalCandidateFiles = pTotalCand,
                    AnalyzedFiles = analyzed,
                    BooksFound = books,
                    ArticlesFound = arts,
                    DuplicatesFound = 0,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds,
                    EstimatedRemainingSeconds = eta,
                    Percent = pct,
                });
            };

            // Faza 1: Descoperirea rapidă a tuturor fișierelor candidat din folderele selectate (0% -> 15%)
            var stack = new Stack<string>();
            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r)) stack.Push(Path.GetFullPath(r));
            }

            emit("discover", "Pregătesc scanarea…", 0, 0, 0, 0, 1.0, -1, true);

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                string dirWithSlash = dir.TrimEnd('\\') + "\\";
                if (appRoot.Length > 0 && dirWithSlash.StartsWith(appRoot, StringComparison.OrdinalIgnoreCase)) continue;
                foldersScanned++;

                string[] files = null;
                try { files = Directory.GetFiles(dir); } catch { }
                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        totalFilesSeen++;
                        string f = files[i];
                        string ext = Path.GetExtension(f);
                        if (!ScanExts.Contains(ext)) continue;
                        string full;
                        try { full = Path.GetFullPath(f); } catch { continue; }
                        if (visitedPaths.Add(full)) candidateFiles.Add(full);
                    }
                }

                double discPct = Math.Min(14.5, 1.0 + foldersScanned / 25.0);
                emit("discover", dir, candidateFiles.Count, 0, 0, 0, discPct, -1, false);

                string[] subs = null;
                try { subs = Directory.GetDirectories(dir); } catch { }
                if (subs != null)
                {
                    foreach (var sub in subs)
                    {
                        try
                        {
                            var attr = File.GetAttributes(sub);
                            if ((attr & FileAttributes.ReparsePoint) != 0) continue; // evită loop-uri de symlink/junction Windows
                            string name = Path.GetFileName(sub.TrimEnd('\\'));
                            if (SkipDirNames.Contains(name)) continue;
                            if (Platform.IsLinux && (name.StartsWith(".", StringComparison.Ordinal) || LinuxSystemDirs.Contains(sub.TrimEnd('/')))) continue;
                            stack.Push(sub);
                        }
                        catch { }
                    }
                }
            }

            // Faza 2: Clasificare cărți/articole, memorie și detecție dubluri SHA-256 (15% -> 100%)
            var results = new List<ScanCandidate>();
            int totalCand = candidateFiles.Count;
            int booksFound = 0, articlesFound = 0, duplicatesFound = 0;
            var analyzeSw = System.Diagnostics.Stopwatch.StartNew();
            emit("analyze", totalCand > 0 ? Path.GetDirectoryName(candidateFiles[0]) : "", totalCand, 0, 0, 0, 15.0, -1, true);

            for (int idx = 0; idx < totalCand; idx++)
            {
                ct.ThrowIfCancellationRequested();
                string full = candidateFiles[idx];
                var cand = BookArticleClassifier.Classify(full, includeOfficeDocs);
                if (cand.LikelyBookOrArticle || includeFiltered)
                {
                    var mem = PcScanMemory.Get(full);
                    if (mem != null && mem.Size == cand.FileSize && mem.Ticks == cand.ModifiedTicks)
                    {
                        cand.PreviousDecision = mem.Decision;
                        cand.Checked = mem.Decision == "keep";
                    }
                    else
                    {
                        cand.PreviousDecision = "";
                        cand.Checked = false;
                    }

                    // Detectare dublură EXACTĂ (aceeași dimensiune + același SHA-256) față de bibliotecă sau de alt fișier deja găsit
                    List<string> libMatches;
                    if (cand.FileSize > 0 && libBySize.TryGetValue(cand.FileSize, out libMatches) && libMatches.Count > 0)
                    {
                        cand.ContentHash = FileHasher.Sha256(full);
                        if (!string.IsNullOrEmpty(cand.ContentHash))
                        {
                            foreach (var lp in libMatches)
                            {
                                string lsha;
                                if (!libShaCache.TryGetValue(lp, out lsha))
                                {
                                    var le = LibraryStore.FindByRelPath(LibraryStore.RelPathOf(appDownloadFolder, lp));
                                    lsha = le != null && !string.IsNullOrEmpty(le.ContentHash) ? le.ContentHash : FileHasher.Sha256(lp);
                                    libShaCache[lp] = lsha;
                                }
                                if (string.Equals(cand.ContentHash, lsha, StringComparison.OrdinalIgnoreCase))
                                {
                                    cand.IsExactDuplicate = true;
                                    cand.DuplicateNote = "dublură exactă (deja în bibliotecă)";
                                    cand.PreviousDecision = "imported";
                                    cand.Checked = false;
                                    break;
                                }
                            }
                        }
                    }

                    List<ScanCandidate> sameSizeScan;
                    if (!cand.IsExactDuplicate && cand.FileSize > 0 && scanBySize.TryGetValue(cand.FileSize, out sameSizeScan))
                    {
                        if (string.IsNullOrEmpty(cand.ContentHash)) cand.ContentHash = FileHasher.Sha256(full);
                        if (!string.IsNullOrEmpty(cand.ContentHash))
                        {
                            foreach (var prev in sameSizeScan)
                            {
                                if (string.IsNullOrEmpty(prev.ContentHash)) prev.ContentHash = FileHasher.Sha256(prev.FullPath);
                                if (string.Equals(cand.ContentHash, prev.ContentHash, StringComparison.OrdinalIgnoreCase))
                                {
                                    cand.IsExactDuplicate = true;
                                    cand.DuplicateNote = "dublură exactă (" + prev.FileName + ")";
                                    cand.Checked = false;
                                    break;
                                }
                            }
                        }
                    }

                    if (!cand.IsExactDuplicate && cand.FileSize > 0)
                    {
                        List<ScanCandidate> bucket;
                        if (!scanBySize.TryGetValue(cand.FileSize, out bucket)) scanBySize[cand.FileSize] = bucket = new List<ScanCandidate>();
                        bucket.Add(cand);
                    }

                    if (cand.LikelyBookOrArticle)
                    {
                        if (cand.IsArticle) articlesFound++;
                        else booksFound++;
                    }
                    if (cand.IsExactDuplicate) duplicatesFound++;
                    results.Add(cand);
                }

                int analyzed = idx + 1;
                double frac = totalCand > 0 ? (double)analyzed / totalCand : 1.0;
                double pct = 15.0 + 85.0 * frac;
                int etaSec = -1;
                if (analyzed >= 6 && analyzeSw.Elapsed.TotalSeconds >= 0.8)
                {
                    double perItem = analyzeSw.Elapsed.TotalSeconds / analyzed;
                    etaSec = (int)Math.Ceiling(perItem * (totalCand - analyzed));
                }

                if (onDetailedProgress != null && (sw.ElapsedMilliseconds - lastEmitMs >= 75 || analyzed == totalCand))
                {
                    lastEmitMs = sw.ElapsedMilliseconds;
                    onDetailedProgress(new PcScanProgress
                    {
                        Phase = "analyze",
                        CurrentFolder = cand.Folder,
                        FoldersScanned = foldersScanned,
                        TotalFilesSeen = totalFilesSeen,
                        TotalCandidateFiles = totalCand,
                        AnalyzedFiles = analyzed,
                        BooksFound = booksFound,
                        ArticlesFound = articlesFound,
                        DuplicatesFound = duplicatesFound,
                        ElapsedSeconds = sw.Elapsed.TotalSeconds,
                        EstimatedRemainingSeconds = etaSec,
                        Percent = pct,
                    });
                }
            }

            if (onDetailedProgress != null)
            {
                onDetailedProgress(new PcScanProgress
                {
                    Phase = "done",
                    CurrentFolder = "Gata",
                    FoldersScanned = foldersScanned,
                    TotalFilesSeen = totalFilesSeen,
                    TotalCandidateFiles = totalCand,
                    AnalyzedFiles = totalCand,
                    BooksFound = booksFound,
                    ArticlesFound = articlesFound,
                    DuplicatesFound = duplicatesFound,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds,
                    EstimatedRemainingSeconds = 0,
                    Percent = 100.0,
                });
            }
            return results;
        }

        public static PcImportReport ImportSelections(
            IList<ScanCandidate> selected,
            string appDownloadFolder,
            string orgMode,
            bool moveFiles)
        {
            var report = new PcImportReport();
            if (selected == null || selected.Count == 0) return report;

            Directory.CreateDirectory(appDownloadFolder);
            LibraryStore.Load(appDownloadFolder);
            LibraryStore.WatcherPaused = true;
            var batchHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var c in selected)
                {
                    if (c == null || !File.Exists(c.FullPath)) { report.Skipped++; continue; }
                    try
                    {
                        var srcInfo = new FileInfo(c.FullPath);
                        string sha = !string.IsNullOrEmpty(c.ContentHash) ? c.ContentHash : FileHasher.Sha256(c.FullPath);
                        if (LibraryStore.FindExactDuplicate(appDownloadFolder, c.FullPath, srcInfo.Length, sha) != null ||
                            (!string.IsNullOrEmpty(sha) && !batchHashes.Add(srcInfo.Length + "|" + sha)))
                        {
                            c.IsExactDuplicate = true;
                            c.DuplicateNote = "dublură exactă (deja în bibliotecă)";
                            PcScanMemory.SetDecision(c, "imported");
                            c.Checked = false;
                            report.SkippedDuplicates++;
                            continue;
                        }

                        string targetFull = FileNames.Unique(appDownloadFolder, c.FileName);
                        string tmp = targetFull + ".tmp";
                        using (var src = new FileStream(c.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            src.CopyTo(dst);

                        if (new FileInfo(tmp).Length != srcInfo.Length)
                        {
                            try { File.Delete(tmp); } catch { }
                            report.Errors.Add(c.FileName + " (copiere incompletă)");
                            continue;
                        }
                        File.Move(tmp, targetFull);

                        if (moveFiles)
                        {
                            try { File.Delete(c.FullPath); }
                            catch (Exception delEx) { report.Errors.Add(c.FileName + " (copiat, dar nu s-a putut șterge originalul: " + delEx.Message + ")"); }
                        }

                        string rel = LibraryStore.RelPathOf(appDownloadFolder, targetFull);
                        var entry = new LibraryEntry
                        {
                            Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                            CurrentRelPath = rel,
                            OriginalRelPath = rel,
                            Origin = "manual",
                            Source = "Scanare PC",
                            IsArticle = c.IsArticle,
                            Title = !string.IsNullOrEmpty(c.Meta.Title) ? c.Meta.Title : Path.GetFileNameWithoutExtension(c.FileName),
                            Authors = c.Meta.Authors != null ? c.Meta.Authors.ToList() : new List<string>(),
                            Year = c.Meta.Year,
                            Venue = c.Meta.Venue ?? "",
                            Language = c.Meta.Language ?? "",
                            Format = c.Format,
                            Doi = c.Meta.Doi ?? "",
                            Isbn = c.Meta.Isbn ?? "",
                            FileSize = srcInfo.Length,
                            PageCount = c.PageCount,
                            ContentHash = sha,
                            AddedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                        };
                        LibraryStore.AddAndOrganize(appDownloadFolder, entry, orgMode ?? "none");
                        PcScanMemory.SetDecision(c, "imported");
                        c.Checked = false;
                        report.Imported++;
                    }
                    catch (Exception ex)
                    {
                        report.Errors.Add(c.FileName + ": " + ex.Message);
                    }
                }
                PcScanMemory.Save();
            }
            finally
            {
                LibraryStore.WatcherPaused = false;
            }
            return report;
        }

        static Dictionary<long, List<string>> BuildLibrarySizeIndex(string appDownloadFolder)
        {
            var dict = new Dictionary<long, List<string>>();
            if (string.IsNullOrWhiteSpace(appDownloadFolder) || !Directory.Exists(appDownloadFolder)) return dict;
            try
            {
                foreach (var f in Directory.GetFiles(appDownloadFolder, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (!fi.Exists || fi.Length <= 0) continue;
                        List<string> list;
                        if (!dict.TryGetValue(fi.Length, out list)) dict[fi.Length] = list = new List<string>();
                        list.Add(fi.FullName);
                    }
                    catch { }
                }
            }
            catch { }
            return dict;
        }
    }
}
