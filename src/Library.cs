using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;

namespace BookDownloader
{
    /// <summary>O carte sau un articol din biblioteca personală (tab-ul Descărcări și folderul de descărcări).</summary>
    public class LibraryEntry
    {
        public string Id = "";
        public string CurrentRelPath = "";
        public string OriginalRelPath = "";   // neschimbat de la prima înregistrare: permite revenirea exactă la starea inițială
        public string Origin = "app";         // app | browser | manual | converted
        public string Source = "";
        public bool IsArticle;
        public string Title = "";
        public List<string> Authors = new List<string>();
        public int? Year;
        public string Venue = "";             // revistă (articole) sau editură (cărți)
        public string Language = "";
        public string Format = "";
        public string Doi = "";
        public string Isbn = "";
        public string Md5 = "";
        public string BrowserUrl = "";
        public long FileSize;
        public string AddedAtUtc = "";
        public string ConvertedFromId = "";
        public string ContentHash = "";       // SHA-256 hex al conținutului fișierului (pentru detectarea dublurilor exacte)
        public int PageCount;                 // număr estimat de pagini (pentru diferențierea edițiilor)
        public string CanonicalAuthor = "";   // autor unificat între variantele aceleiași cărți / autorului
        public string EditionTag = "";        // etichetă automată de ediție/variantă când aceeași lucrare apare de mai multe ori
        public string Subtitle = "";
        public List<string> Translators = new List<string>();
        public List<string> Editors = new List<string>();
        public int? OriginalYear;
        public string City = "";
        public string Edition = "";
        public string Volume = "";
        public string Series = "";
        public string Issn = "";
        public string Cdu = "";
        public List<string> Subjects = new List<string>();
        public string DocumentType = "";
        public string MetaConfidence = "";
        public string MetaSources = "";
        public string SuggestedFileName = "";
        public bool MetaDetected;

        public string OriginLabel
        {
            get
            {
                if (Origin == "browser") return "descărcat în browser";
                if (Origin == "manual") return "adăugat manual";
                if (Origin == "converted") return "convertit";
                return string.IsNullOrEmpty(Source) ? "aplicație" : Source;
            }
        }

        public string AuthorsText
        {
            get { return Authors == null || Authors.Count == 0 ? "" : string.Join(", ", Authors); }
        }

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                return Path.GetFileNameWithoutExtension(CurrentRelPath ?? "");
            }
        }

        /// <summary>Cheia alfabetică a primului autor: „McLuhan, Marshall” sau „Autor necunoscut”.</summary>
        public string AuthorSortKey
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CanonicalAuthor)) return CanonicalAuthor;
                if (Authors == null || Authors.Count == 0 || string.IsNullOrWhiteSpace(Authors[0]))
                    return "Autor necunoscut";
                return FormatAuthorSortKey(Authors[0]);
            }
        }

        public static string FormatAuthorSortKey(string authorRaw)
        {
            if (string.IsNullOrWhiteSpace(authorRaw)) return "Autor necunoscut";
            string raw = Regex.Replace(authorRaw, @"\s+", " ").Trim();
            // rolurile rămase din detectări mai vechi („Editor Mircea Flonta”) nu fac parte din nume
            raw = Regex.Replace(raw, @"^(?:editor(?:s|i)?|ed\.|eds\.|edited by|îngrijit[ăa] de|traducere de|trad\.|translated by)\s+", "", RegexOptions.IgnoreCase).Trim();
            if (raw.Length == 0) return "Autor necunoscut";
            if (raw.Contains(","))
            {
                var parts = raw.Split(new[] { ',' }, 2).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                if (parts.Length == 2) return parts[0] + ", " + parts[1];
                return raw;
            }
            var words = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1) return words[0];
            string last = words[words.Length - 1];
            string first = string.Join(" ", words.Take(words.Length - 1));
            return last + ", " + first;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object>
            {
                { "id", Id ?? "" },
                { "cur", CurrentRelPath ?? "" },
                { "orig", OriginalRelPath ?? "" },
                { "origin", Origin ?? "app" },
                { "source", Source ?? "" },
                { "art", IsArticle },
                { "title", Title ?? "" },
                { "authors", (Authors ?? new List<string>()).ToArray() },
                { "year", Year.HasValue ? (object)Year.Value : null },
                { "venue", Venue ?? "" },
                { "lang", Language ?? "" },
                { "fmt", Format ?? "" },
                { "doi", Doi ?? "" },
                { "isbn", Isbn ?? "" },
                { "md5", Md5 ?? "" },
                { "url", BrowserUrl ?? "" },
                { "size", FileSize },
                { "at", AddedAtUtc ?? "" },
                { "convFrom", ConvertedFromId ?? "" },
                { "sha", ContentHash ?? "" },
                { "pages", PageCount > 0 ? (object)PageCount : null },
                { "canonAuth", CanonicalAuthor ?? "" },
                { "ed", EditionTag ?? "" },
                { "subtitle", Subtitle ?? "" },
                { "translators", (Translators ?? new List<string>()).ToArray() },
                { "editors", (Editors ?? new List<string>()).ToArray() },
                { "origYear", OriginalYear.HasValue ? (object)OriginalYear.Value : null },
                { "city", City ?? "" },
                { "edition", Edition ?? "" },
                { "volume", Volume ?? "" },
                { "series", Series ?? "" },
                { "issn", Issn ?? "" },
                { "cdu", Cdu ?? "" },
                { "subjects", (Subjects ?? new List<string>()).ToArray() },
                { "docType", DocumentType ?? "" },
                { "metaConf", MetaConfidence ?? "" },
                { "metaSrc", MetaSources ?? "" },
                { "suggested", SuggestedFileName ?? "" },
                { "metaDet", MetaDetected },
            };
        }

        public static LibraryEntry FromDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var e = new LibraryEntry
            {
                Id = J.Str(d, "id"),
                CurrentRelPath = J.Str(d, "cur"),
                OriginalRelPath = J.Str(d, "orig"),
                Origin = J.Str(d, "origin"),
                Source = J.Str(d, "source"),
                Title = J.Str(d, "title"),
                Venue = J.Str(d, "venue"),
                Language = J.Str(d, "lang"),
                Format = J.Str(d, "fmt"),
                Doi = J.Str(d, "doi"),
                Isbn = J.Str(d, "isbn"),
                Md5 = J.Str(d, "md5"),
                BrowserUrl = J.Str(d, "url"),
                AddedAtUtc = J.Str(d, "at"),
                ConvertedFromId = J.Str(d, "convFrom"),
                ContentHash = J.Str(d, "sha"),
                CanonicalAuthor = J.Str(d, "canonAuth"),
                EditionTag = J.Str(d, "ed"),
                Subtitle = J.Str(d, "subtitle"),
                City = J.Str(d, "city"),
                Edition = J.Str(d, "edition"),
                Volume = J.Str(d, "volume"),
                Series = J.Str(d, "series"),
                Issn = J.Str(d, "issn"),
                Cdu = J.Str(d, "cdu"),
                DocumentType = J.Str(d, "docType"),
                MetaConfidence = J.Str(d, "metaConf"),
                MetaSources = J.Str(d, "metaSrc"),
                SuggestedFileName = J.Str(d, "suggested"),
            };
            object v;
            if (d.TryGetValue("art", out v) && v is bool) e.IsArticle = (bool)v;
            if (d.TryGetValue("metaDet", out v) && v is bool) e.MetaDetected = (bool)v;
            int y;
            if (int.TryParse(J.Str(d, "year"), out y) && y > 0) e.Year = y;
            int oy;
            if (int.TryParse(J.Str(d, "origYear"), out oy) && oy > 0) e.OriginalYear = oy;
            int pg;
            if (int.TryParse(J.Str(d, "pages"), out pg) && pg > 0) e.PageCount = pg;
            long sz;
            if (long.TryParse(J.Str(d, "size"), out sz)) e.FileSize = sz;
            foreach (var a in J.Strs(d, "authors")) if (!string.IsNullOrWhiteSpace(a)) e.Authors.Add(a.Trim());
            foreach (var tr in J.Strs(d, "translators")) if (!string.IsNullOrWhiteSpace(tr)) e.Translators.Add(tr.Trim());
            foreach (var ed in J.Strs(d, "editors")) if (!string.IsNullOrWhiteSpace(ed)) e.Editors.Add(ed.Trim());
            foreach (var sbj in J.Strs(d, "subjects")) if (!string.IsNullOrWhiteSpace(sbj)) e.Subjects.Add(sbj.Trim());
            if (string.IsNullOrEmpty(e.Id)) e.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            if (string.IsNullOrEmpty(e.Origin)) e.Origin = "app";
            if (string.IsNullOrEmpty(e.OriginalRelPath)) e.OriginalRelPath = e.CurrentRelPath;
            return e;
        }

        public void ApplyDetectedMetadata(MetadataDetector.DetectedMetadata det)
        {
            if (det == null) return;
            if (!string.IsNullOrWhiteSpace(det.Title)) Title = det.Title.Trim();
            if (!string.IsNullOrWhiteSpace(det.Subtitle)) Subtitle = det.Subtitle.Trim();
            if (det.Authors != null && det.Authors.Count > 0)
            {
                Authors = det.Authors.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                CanonicalAuthor = "";
            }
            if (det.Translators != null && det.Translators.Count > 0)
                Translators = det.Translators.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (det.Editors != null && det.Editors.Count > 0)
                Editors = det.Editors.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (det.Year.HasValue && det.Year.Value > 0) Year = det.Year.Value;
            if (det.OriginalYear.HasValue && det.OriginalYear.Value > 0) OriginalYear = det.OriginalYear.Value;
            if (det.PageCount > 0) PageCount = det.PageCount;
            if (!string.IsNullOrWhiteSpace(det.Publisher)) Venue = det.Publisher.Trim();
            if (!string.IsNullOrWhiteSpace(det.City)) City = det.City.Trim();
            if (!string.IsNullOrWhiteSpace(det.Edition)) Edition = det.Edition.Trim();
            if (!string.IsNullOrWhiteSpace(det.Volume)) Volume = det.Volume.Trim();
            if (!string.IsNullOrWhiteSpace(det.Series)) Series = det.Series.Trim();
            if (!string.IsNullOrWhiteSpace(det.Isbn)) Isbn = det.Isbn.Trim();
            if (!string.IsNullOrWhiteSpace(det.Doi)) Doi = det.Doi.Trim();
            if (!string.IsNullOrWhiteSpace(det.Issn)) Issn = det.Issn.Trim();
            if (!string.IsNullOrWhiteSpace(det.Cdu)) Cdu = det.Cdu.Trim();
            if (det.Subjects != null && det.Subjects.Count > 0)
                Subjects = det.Subjects.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!string.IsNullOrWhiteSpace(det.Language)) Language = det.Language.Trim();
            if (!string.IsNullOrWhiteSpace(det.DocumentType)) DocumentType = det.DocumentType.Trim();
            IsArticle = det.IsArticle || string.Equals(det.DocumentType, "Articol", StringComparison.OrdinalIgnoreCase);
            MetaConfidence = det.OverallConfidence ?? "";
            MetaSources = "T:" + (det.TitleSource ?? "-") + " | A:" + (det.AuthorSource ?? "-") + " | Y:" + (det.YearSource ?? "-") + " | P:" + (det.PageCountSource ?? "-");
            SuggestedFileName = det.SuggestedFileName ?? "";
            MetaDetected = true;
        }

        public MetadataDetector.DetectedMetadata ToDetectedMetadata(string rootFolder)
        {
            string full = LibraryStore.FullPathOf(rootFolder, this);
            string ext = Path.GetExtension(CurrentRelPath ?? "");
            if (string.IsNullOrEmpty(ext) && !string.IsNullOrEmpty(Format)) ext = "." + Format.TrimStart('.');
            string dateStr = "";
            DateTime dt;
            if (!string.IsNullOrEmpty(AddedAtUtc) && DateTime.TryParse(AddedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                dateStr = dt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else if (!string.IsNullOrEmpty(full) && File.Exists(full))
            {
                try { dateStr = File.GetLastWriteTime(full).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } catch { }
            }

            var dm = new MetadataDetector.DetectedMetadata
            {
                FilePath = full,
                FileName = Path.GetFileName(CurrentRelPath ?? ""),
                Extension = (ext ?? "").ToLowerInvariant(),
                Title = DisplayName,
                Subtitle = Subtitle ?? "",
                Year = Year,
                OriginalYear = OriginalYear,
                PageCount = PageCount,
                Publisher = Venue ?? "",
                City = City ?? "",
                Edition = Edition ?? "",
                Volume = Volume ?? "",
                Series = Series ?? "",
                Isbn = Isbn ?? "",
                Doi = Doi ?? "",
                Issn = Issn ?? "",
                Cdu = Cdu ?? "",
                Language = Language ?? "",
                DocumentType = !string.IsNullOrEmpty(DocumentType) ? DocumentType : (IsArticle ? "Articol" : "Carte"),
                IsArticle = IsArticle,
                FileSizeBytes = FileSize,
                FileDate = dateStr,
                OverallConfidence = string.IsNullOrEmpty(MetaConfidence) ? (Authors != null && Authors.Count > 0 ? "Medium" : "NeedsReview") : MetaConfidence,
                TitleSource = !string.IsNullOrEmpty(MetaSources) ? MetaSources : OriginLabel,
                SuggestedFileName = SuggestedFileName ?? "",
            };
            if (Authors != null) dm.Authors.AddRange(Authors);
            if (Translators != null) dm.Translators.AddRange(Translators);
            if (Editors != null) dm.Editors.AddRange(Editors);
            if (Subjects != null) dm.Subjects.AddRange(Subjects);
            if (string.IsNullOrWhiteSpace(dm.SuggestedFileName))
                dm.SuggestedFileName = MetadataDetector.FilenameFormatter.Format(dm, null);
            return dm;
        }
    }

    public class BookMetadata
    {
        public string Title = "";
        public List<string> Authors = new List<string>();
        public int? Year;
        public string Venue = "";
        public string Language = "";
        public string Isbn = "";
        public string Doi = "";
        public bool IsArticle;
        public int PageCount;
    }

    /// <summary>Extrage titlul, autorii, anul și tipul (carte/articol) din EPUB, PDF, FB2 și numele fișierului.</summary>
    public static class BookMetadataReader
    {
        public static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".epub", ".mobi", ".azw3", ".azw", ".djvu", ".fb2", ".txt", ".rtf", ".doc", ".docx", ".odt", ".cbz", ".cbr", ".chm", ".lit"
        };

        public static bool IsSupported(string path)
        {
            string ext = Path.GetExtension(path ?? "");
            return ext.Length > 0 && SupportedExtensions.Contains(ext);
        }

        public static BookMetadata Extract(string path)
        {
            var meta = ParseFilename(Path.GetFileNameWithoutExtension(path ?? ""));
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return meta;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                if (ext == ".epub") ReadEpub(path, meta);
                else if (ext == ".pdf") ReadPdf(path, meta);
                else if (ext == ".fb2") ReadFb2(path, meta);
                else if (ext == ".docx") ReadDocx(path, meta);
            }
            catch { }
            if (string.IsNullOrWhiteSpace(meta.Title))
                meta.Title = CleanPiece(Path.GetFileNameWithoutExtension(path));
            meta.Title = StripOrganizerTagsAndYears(meta.Title, ref meta.IsArticle, ref meta.Venue, ref meta.Year);
            return meta;
        }

        static void ReadDocx(string path, BookMetadata meta)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var core = zip.GetEntry("docProps/core.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("docProps/core.xml", StringComparison.OrdinalIgnoreCase));
                if (core == null) return;
                using (var s = core.Open())
                {
                    var x = XDocument.Load(s);
                    var title = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "title");
                    if (title != null && !string.IsNullOrWhiteSpace(title.Value))
                    {
                        string t = CleanPiece(title.Value);
                        t = Regex.Replace(t, @"^Microsoft Word\s*-\s*", "", RegexOptions.IgnoreCase).Trim();
                        if (t.Length >= 2 && !LooksJunkPdfTitle(t))
                            meta.Title = StripOrganizerTagsAndYears(t, ref meta.IsArticle, ref meta.Venue, ref meta.Year);
                    }
                    var creators = x.Descendants().Where(e => e.Name.LocalName == "creator" && !string.IsNullOrWhiteSpace(e.Value))
                                    .SelectMany(e => AuthorParser.Parse(CleanPiece(e.Value), ""))
                                    .Where(v => v.Length > 0 && !IsJunkAuthor(v))
                                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (creators.Count > 0) meta.Authors = creators;
                    var created = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "created");
                    if (created != null && !meta.Year.HasValue)
                    {
                        var ym = Regex.Match(created.Value ?? "", @"\b(1[4-9]\d\d|20\d\d)\b");
                        if (ym.Success) meta.Year = int.Parse(ym.Value);
                    }
                }
            }
        }

        static void ReadEpub(string path, BookMetadata meta)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var cont = zip.GetEntry("META-INF/container.xml");
                if (cont == null) return;
                string opfPath = null;
                using (var s = cont.Open())
                {
                    var x = XDocument.Load(s);
                    var rf = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
                    if (rf != null && rf.Attribute("full-path") != null) opfPath = rf.Attribute("full-path").Value;
                }
                if (string.IsNullOrEmpty(opfPath)) return;
                var opf = zip.GetEntry(opfPath) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(opfPath, StringComparison.OrdinalIgnoreCase));
                if (opf == null) return;
                using (var s = opf.Open())
                {
                    var x = XDocument.Load(s);
                    var title = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "title");
                    if (title != null && !string.IsNullOrWhiteSpace(title.Value)) meta.Title = CleanPiece(title.Value);
                    var creators = x.Descendants().Where(e => e.Name.LocalName == "creator" && !string.IsNullOrWhiteSpace(e.Value))
                                    .Select(e => CleanPiece(e.Value)).Where(v => v.Length > 0 && !IsJunkAuthor(v)).Distinct().ToList();
                    if (creators.Count > 0) meta.Authors = creators;
                    var pub = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "publisher");
                    if (pub != null && !string.IsNullOrWhiteSpace(pub.Value)) meta.Venue = CleanPiece(pub.Value);
                    var lang = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "language");
                    if (lang != null && !string.IsNullOrWhiteSpace(lang.Value)) meta.Language = lang.Value.Trim();
                    var date = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "date");
                    if (date != null)
                    {
                        var ym = Regex.Match(date.Value ?? "", @"\b(1[4-9]\d\d|20\d\d)\b");
                        if (ym.Success) meta.Year = int.Parse(ym.Value);
                    }
                }
            }
        }

        static void ReadPdf(string path, BookMetadata meta)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0) return;
            var chunks = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int headLen = (int)Math.Min(65536, fs.Length);
                var head = new byte[headLen];
                fs.Read(head, 0, headLen);
                chunks.Add(Encoding.GetEncoding("ISO-8859-1").GetString(head));
                if (fs.Length > 65536)
                {
                    int tailLen = (int)Math.Min(65536, fs.Length - headLen);
                    fs.Seek(fs.Length - tailLen, SeekOrigin.Begin);
                    var tail = new byte[tailLen];
                    fs.Read(tail, 0, tailLen);
                    chunks.Add(Encoding.GetEncoding("ISO-8859-1").GetString(tail));
                }
            }
            string all = string.Join("\n", chunks);
            string title = PdfInfoValue(all, "Title");
            if (title.Length >= 2 && !LooksJunkPdfTitle(title)) meta.Title = title;
            string author = PdfInfoValue(all, "Author");
            if (author.Length >= 2 && !IsJunkAuthor(author))
            {
                var parsed = AuthorParser.Parse(author, "").Where(a => !IsJunkAuthor(a)).ToList();
                if (parsed.Count > 0) meta.Authors = parsed;
            }
            string date = PdfInfoValue(all, "CreationDate");
            var dm = Regex.Match(date, @"D:(\d{4})");
            if (dm.Success)
            {
                int y;
                if (int.TryParse(dm.Groups[1].Value, out y) && y >= 1450 && y <= 2035 && !meta.Year.HasValue) meta.Year = y;
            }
            var doiM = Regex.Match(all, @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");
            if (doiM.Success) meta.Doi = doiM.Groups[1].Value.TrimEnd('.', ',', ';');

            // XMP fallback (<dc:title>, <dc:creator>)
            var xmpTitle = Regex.Match(all, @"<dc:title[^>]*>[\s\S]*?<rdf:li[^>]*>([^<]+)</rdf:li>", RegexOptions.IgnoreCase);
            if (xmpTitle.Success && (meta.Title.Length == 0 || LooksJunkPdfTitle(meta.Title)))
            {
                string xt = CleanPiece(System.Net.WebUtility.HtmlDecode(xmpTitle.Groups[1].Value));
                if (xt.Length >= 2 && !LooksJunkPdfTitle(xt)) meta.Title = xt;
            }
            var xmpAuthor = Regex.Match(all, @"<dc:creator[^>]*>[\s\S]*?<rdf:li[^>]*>([^<]+)</rdf:li>", RegexOptions.IgnoreCase);
            if (xmpAuthor.Success && meta.Authors.Count == 0)
            {
                var parsed = AuthorParser.Parse(System.Net.WebUtility.HtmlDecode(xmpAuthor.Groups[1].Value), "").Where(a => !IsJunkAuthor(a)).ToList();
                if (parsed.Count > 0) meta.Authors = parsed;
            }

            // euristică carte vs articol
            int pages = Relevance.PdfPagesInFile(path);
            meta.PageCount = pages;
            if (meta.Doi.Length > 0 || Regex.IsMatch(Path.GetFileName(path), @"\b(journal|article|vol\.|issue|doi|proceedings|et al\.)\b", RegexOptions.IgnoreCase))
                meta.IsArticle = true;
            else if (pages > 0 && pages <= 40 && meta.Isbn.Length == 0 &&
                     !Regex.IsMatch(meta.Title, @"\b(roman|book|volume|edition|manual|compendium|dictionary|encyclop)\b", RegexOptions.IgnoreCase))
                meta.IsArticle = true;
        }

        static bool LooksJunkPdfTitle(string t)
        {
            string l = t.Trim().ToLowerInvariant();
            return l.EndsWith(".pdf") || l.EndsWith(".docx") || l.EndsWith(".doc") || l.StartsWith("microsoft word") || l == "untitled" || l.StartsWith("slide ");
        }

        static string PdfInfoValue(string latin1, string key)
        {
            var m = Regex.Match(latin1, @"/" + key + @"\s*\(((?:\\.|[^\\()])*)\)");
            if (m.Success) return DecodePdfLiteral(m.Groups[1].Value);
            var h = Regex.Match(latin1, @"/" + key + @"\s*<([0-9A-Fa-f\s]+)>");
            if (h.Success) return DecodePdfHex(h.Groups[1].Value);
            return "";
        }

        static string DecodePdfLiteral(string raw)
        {
            var bytes = new List<byte>();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    char n = raw[++i];
                    if (n == 'n') bytes.Add((byte)'\n');
                    else if (n == 'r') bytes.Add((byte)'\r');
                    else if (n == 't') bytes.Add((byte)'\t');
                    else if (n >= '0' && n <= '7')
                    {
                        int oct = n - '0';
                        for (int k = 0; k < 2 && i + 1 < raw.Length && raw[i + 1] >= '0' && raw[i + 1] <= '7'; k++)
                            oct = oct * 8 + (raw[++i] - '0');
                        bytes.Add((byte)oct);
                    }
                    else bytes.Add((byte)n);
                }
                else bytes.Add((byte)c);
            }
            return CleanPiece(DecodePdfBytes(bytes.ToArray()));
        }

        static string DecodePdfHex(string hex)
        {
            string clean = Regex.Replace(hex, @"\s+", "");
            if (clean.Length < 2) return "";
            if (clean.Length % 2 == 1) clean += "0";
            var bytes = new byte[clean.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
            return CleanPiece(DecodePdfBytes(bytes));
        }

        static string DecodePdfBytes(byte[] b)
        {
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
                return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
                return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            return Encoding.UTF8.GetString(b);
        }

        static void ReadFb2(string path, BookMetadata meta)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var x = XDocument.Load(fs);
                var ti = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "title-info");
                if (ti == null) return;
                var bt = ti.Elements().FirstOrDefault(e => e.Name.LocalName == "book-title");
                if (bt != null && !string.IsNullOrWhiteSpace(bt.Value)) meta.Title = CleanPiece(bt.Value);
                var authors = new List<string>();
                foreach (var a in ti.Elements().Where(e => e.Name.LocalName == "author"))
                {
                    string fn = (a.Elements().FirstOrDefault(e => e.Name.LocalName == "first-name") != null ? a.Elements().FirstOrDefault(e => e.Name.LocalName == "first-name").Value : "").Trim();
                    string ln = (a.Elements().FirstOrDefault(e => e.Name.LocalName == "last-name") != null ? a.Elements().FirstOrDefault(e => e.Name.LocalName == "last-name").Value : "").Trim();
                    string full = (fn + " " + ln).Trim();
                    if (full.Length > 0 && !IsJunkAuthor(full)) authors.Add(full);
                }
                if (authors.Count > 0) meta.Authors = authors;
                var lg = ti.Elements().FirstOrDefault(e => e.Name.LocalName == "lang");
                if (lg != null) meta.Language = (lg.Value ?? "").Trim();
                var dt = ti.Elements().FirstOrDefault(e => e.Name.LocalName == "date");
                if (dt != null)
                {
                    var ym = Regex.Match(dt.Value ?? "", @"\b(1[4-9]\d\d|20\d\d)\b");
                    if (ym.Success) meta.Year = int.Parse(ym.Value);
                }
            }
        }

        public static string StripOrganizerTagsAndYears(string raw, ref bool isArticle, ref string venue, ref int? year)
        {
            string s = CleanPiece(raw);
            if (s.Length == 0) return "";
            string orig = s;
            while (s.Length > 0)
            {
                bool changed = false;
                var mCopy = Regex.Match(s, @"\]\s*\(\d{1,2}\)\s*$");
                if (mCopy.Success)
                {
                    s = s.Substring(0, mCopy.Index + 1).Trim();
                    changed = true;
                }
                var mArt = Regex.Match(s, @"\s*\[\s*Articol(?:\s*[·\-—]\s*([^\[\]]+))?\s*\]\s*$", RegexOptions.IgnoreCase);
                if (mArt.Success)
                {
                    isArticle = true;
                    string v = CleanPiece(mArt.Groups[1].Value);
                    if (string.IsNullOrWhiteSpace(venue) && v.Length > 0) venue = v;
                    s = s.Substring(0, mArt.Index).Trim();
                    changed = true;
                }
                var mType = Regex.Match(s, @"\s*\[\s*(?:Carte|Art\.?|Cărți|Articole)\s*\]\s*$", RegexOptions.IgnoreCase);
                if (mType.Success)
                {
                    string tag = Relevance.Fold(mType.Groups[0].Value);
                    if (tag.Contains("art")) isArticle = true;
                    s = s.Substring(0, mType.Index).Trim();
                    changed = true;
                }
                var mEd = Regex.Match(s, @"\s*\[\s*(?:var\.\s*[^\[\]]+|\d+\s*pag\.?|ed\.\s*[^\[\]]+|PDF|EPUB|DOCX|DOC|MOBI|AZW3|AZW|DJVU|FB2|TXT|RTF|ODT|CBZ|CBR|CHM|LIT)\s*\]\s*$", RegexOptions.IgnoreCase);
                if (mEd.Success)
                {
                    s = s.Substring(0, mEd.Index).Trim();
                    changed = true;
                }
                var mYr = Regex.Match(s, @"\s*\((\d{4})\)\s*$");
                if (mYr.Success)
                {
                    int y = int.Parse(mYr.Groups[1].Value);
                    if (y >= 1450 && y <= 2035)
                    {
                        if (!year.HasValue) year = y;
                        s = s.Substring(0, mYr.Index).Trim();
                        changed = true;
                    }
                }
                if (!changed) break;
            }
            return s.Length > 0 ? s : orig;
        }

        static readonly HashSet<string> StructuralFolderStop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "autor necunoscut", "unknown author", "carti", "articole", "books", "articles",
            "fara an", "manual", "aplicatie", "descarcat in browser", "convertit",
            "downloads", "download", "desktop", "documents", "documente",
            "books downloader", "book downloader", "alte", "vechi", "nou", "diverse",
            "arhiva", "cursuri", "scoala", "facultate", "backup", "locked", "temp", "tmp",
            "test", "old", "misc", "other"
        };

        public static string RecoverAuthorFromRelPath(string relPath, ref bool isArticle)
        {
            string dir = LibraryStore.SafeDirName((relPath ?? "").Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(dir)) return "";
            var segs = dir.Split(new[] { Path.DirectorySeparatorChar, '/' }, StringSplitOptions.RemoveEmptyEntries);
            string found = "";
            foreach (var rawSeg in segs)
            {
                string seg = CleanPiece(rawSeg);
                if (seg.Length == 0) continue;
                string folded = Relevance.Fold(seg);
                if (folded == "articole" || folded == "articles") { isArticle = true; continue; }
                if (folded.Length <= 1 || folded == "0-9" || folded == "0–9") continue;
                if (folded.StartsWith("_reorg_tmp_", StringComparison.Ordinal)) continue;
                if (SupportedExtensions.Contains("." + folded)) continue;
                if (Regex.IsMatch(folded, @"^\d{4}(?:\s*[–\-]\s*\d{4})?$")) continue;
                if (StructuralFolderStop.Contains(folded)) continue;
                if (IsJunkAuthor(seg) || IsNonBookAdminName(seg)) continue;

                if (seg.Contains(","))
                {
                    var parts = seg.Split(new[] { ',' }, 2);
                    string p0 = CleanPiece(parts[0]), p1 = CleanPiece(parts[1]);
                    if (Regex.Replace(Relevance.Fold(p0), @"[^a-z]", "").Length >= 2 &&
                        Regex.Replace(Relevance.Fold(p1), @"[^a-z]", "").Length >= 1)
                    {
                        found = seg;
                    }
                    continue;
                }

                var words = seg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length >= 1 && words.Length <= 4 &&
                    words.All(w => Regex.IsMatch(w, @"^[A-ZȘȚÂÎĂÉÈÜÖÄÁÍÓÚ][A-Za-zșțâîăȘȚÂÎĂéèüöäáíóú\.\-']*$")))
                {
                    found = seg;
                }
            }
            return found;
        }

        public static BookMetadata ParseFilename(string stem)
        {
            var meta = new BookMetadata();
            string s = (stem ?? "").Trim();
            if (s.Length == 0) return meta;
            s = Regex.Replace(s, @"\s*--\s*(?:Anna's Archive|Z-Library|libgen\.[a-z]+|[a-f0-9]{32})\b.*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*\((?:Z-Library|Anna's Archive|z-lib\.org)\)\s*", " ", RegexOptions.IgnoreCase).Trim();
            s = StripOrganizerTagsAndYears(s, ref meta.IsArticle, ref meta.Venue, ref meta.Year);

            if (s.Contains(" -- "))
            {
                var p = s.Split(new[] { " -- " }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
                if (p.Length >= 1) meta.Title = CleanPiece(p[0]);
                if (p.Length >= 2) meta.Authors = AuthorParser.Parse(p[1], "").Where(a => !IsJunkAuthor(a)).ToList();
                if (p.Length >= 3) meta.Venue = CleanPiece(p[2]);
                if (p.Length >= 4 && !meta.Year.HasValue)
                {
                    var y2 = Regex.Match(p[3], @"\b(1[4-9]\d\d|20\d\d)\b");
                    if (y2.Success) meta.Year = int.Parse(y2.Value);
                }
                return meta;
            }

            int dash = s.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 1 && dash < 70)
            {
                string left = s.Substring(0, dash).Trim();
                string right = s.Substring(dash + 3).Trim();
                var yLeft = Regex.Match(left, @"^(.+?)\s+(1[4-9]\d\d|20\d\d)$");
                if (yLeft.Success)
                {
                    left = yLeft.Groups[1].Value.Trim();
                    if (!meta.Year.HasValue) meta.Year = int.Parse(yLeft.Groups[2].Value);
                }
                left = Regex.Replace(left, @"\s+et\s+al\.?$", "", RegexOptions.IgnoreCase).Trim();
                if (left.Length > 0 && right.Length > 0)
                {
                    meta.Authors = AuthorParser.Parse(left, "").Where(a => !IsJunkAuthor(a)).ToList();
                    meta.Title = CleanPiece(right);
                    return meta;
                }
            }

            meta.Title = CleanPiece(s.Replace('_', ' '));
            return meta;
        }

        static string CleanPiece(string s)
        {
            return Regex.Replace((s ?? "").Replace('\r', ' ').Replace('\n', ' '), @"\s+", " ").Trim();
        }

        static readonly Regex NonBookAdminRx = new Regex(
            @"(?:^|[\s_\-\.\(\[])(?:factur[aăi]|invoice|chitan[tț][aăe]?|receipt|bon[\s_\-]*fiscal|extras[\s_\-]*(?:de[\s_\-]*)?cont|bank[\s_\-]*statement|adeverin[tț][aăe]?|cerere|declara[tț]i[ea]|contract(?:e|ul)?|act[e]?\s+de\s+proprietate|proces[\s_\-]*verbal|\bpv\b|comunicare\s+(?:pf|canonis|oficial)|notificare|soma[tț]ie|procur[aă]|[iî]mputernicire|buletin|carte\s+de\s+identitate|pa[sș]aport|certificat|diplom[aă]|\bcv\b|curriculum[\s_\-]*vitae|bilet[\s_\-]*avion|boarding[\s_\-]*pass|rezervare|voucher|poli[tț][aă]|asigurare|\brca\b|casco|talon|flutura[sș]|stat[\s_\-]*de[\s_\-]*plat[aă]|ordin[\s_\-]*de[\s_\-]*plat[aă]|deviz|ofert[aă][\s_\-]*de[\s_\-]*pre[tț]|garan[tț]i[ea]|manual[\s_\-]*de[\s_\-]*utilizare|user[\s_\-]*manual|datasheet|catalog[\s_\-]*produse|formular|camscanner|scan\d{3,}|img_\d+|download\s*\(\d+\))(?:$|[\s_\-\.\)\]])",
            RegexOptions.IgnoreCase);

        public static bool IsNonBookAdminName(string text)
        {
            string f = Relevance.Fold(text ?? "").Trim();
            if (f.Length == 0) return false;
            if (NonBookAdminRx.IsMatch(f)) return true;
            if (Regex.IsMatch(f, @"^(?:\d{1,3}|scan|img|doc|document|download)\s*(?:\(\d+\))?$")) return true;
            return false;
        }

        static readonly HashSet<string> JunkAuthorTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pc", "user", "utilizator", "admin", "administrator", "owner", "guest",
            "windows", "microsoft", "office", "word", "acrobat", "adobe", "calibre",
            "abbyy", "finereader", "scanner", "scan", "unknown", "necunoscut", "anonim",
            "anonymous", "author", "autor", "none", "null", "default", "desktop",
            "laptop", "home", "work", "lenovo", "asus", "acer", "dell", "hp",
            "toshiba", "samsung", "huawei", "me", "eu", "test"
        };

        public static bool IsJunkAuthor(string text)
        {
            string t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (t.Length == 0) return true;
            if (t.Contains("@") || t.Contains("://") || t.Contains("\\")) return true;
            string folded = Relevance.Fold(t);
            string lettersOnly = Regex.Replace(folded, @"[^a-z]", "");
            if (lettersOnly.Length <= 2) return true;
            if (JunkAuthorTokens.Contains(folded)) return true;
            if (Regex.IsMatch(folded, @"^(?:user|pc|admin|desktop|laptop|win)\s*\d+$")) return true;
            return false;
        }
    }

    public static class FileHasher
    {
        public static string Sha256(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
                {
                    var hash = sha.ComputeHash(fs);
                    var sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }
    }

    public class OrgPreset
    {
        public string Key, Name, Description, ExampleBook, ExampleArticle;
    }

    /// <summary>Modurile prestabilite de organizare a bibliotecii personale și calculul căilor sigure pe Windows.</summary>
    public static class LibraryOrganizer
    {
        public static readonly OrgPreset[] Presets =
        {
            new OrgPreset
            {
                Key = "none",
                Name = "Fără organizare (starea inițială)",
                Description = "Fișierele rămân exact cu numele și în locul lor inițial.",
                ExampleBook = "Mircea Eliade - Sacrul și profanul (1957).epub",
                ExampleArticle = "Eliade - Symbolism of the Centre (1952).pdf",
            },
            new OrgPreset
            {
                Key = "flat_named",
                Name = "Toate la un loc, ordonate prin denumire",
                Description = "Fără subfoldere: toate fișierele împreună, ordonate alfabetic după autor, cu [Carte] / [Articol · Revistă] în nume.",
                ExampleBook = "Eliade, Mircea - Sacrul și profanul (1957) [Carte].epub",
                ExampleArticle = "Eliade, Mircea - Symbolism of the Centre (1952) [Articol · Eranos].pdf",
            },
            new OrgPreset
            {
                Key = "by_type",
                Name = "Două foldere: Cărți și Articole",
                Description = "Împarte biblioteca în două foldere principale (Cărți și Articole), ordonate după autor.",
                ExampleBook = "Cărți\\Eliade, Mircea - Sacrul și profanul (1957).epub",
                ExampleArticle = "Articole\\Eliade, Mircea - Symbolism of the Centre (1952) — Eranos.pdf",
            },
            new OrgPreset
            {
                Key = "by_author",
                Name = "Un folder pentru fiecare autor",
                Description = "Cărțile și articolele aceluiași autor stau împreună în folderul lui.",
                ExampleBook = "Eliade, Mircea\\Sacrul și profanul (1957) [Carte].epub",
                ExampleArticle = "Eliade, Mircea\\Symbolism of the Centre (1952) [Articol · Eranos].pdf",
            },
            new OrgPreset
            {
                Key = "by_type_author",
                Name = "Tip → Autor (Cărți\\Autor, Articole\\Autor)",
                Description = "Întâi separare în Cărți și Articole, apoi câte un folder pentru fiecare autor.",
                ExampleBook = "Cărți\\Eliade, Mircea\\Sacrul și profanul (1957).epub",
                ExampleArticle = "Articole\\Eliade, Mircea\\Symbolism of the Centre (1952) — Eranos.pdf",
            },
            new OrgPreset
            {
                Key = "by_author_type",
                Name = "Autor → Tip (Autor\\Cărți, Autor\\Articole)",
                Description = "Dosar complet pe fiecare autor, separat în subfolderele Cărți și Articole.",
                ExampleBook = "Eliade, Mircea\\Cărți\\Sacrul și profanul (1957).epub",
                ExampleArticle = "Eliade, Mircea\\Articole\\Symbolism of the Centre (1952) — Eranos.pdf",
            },
            new OrgPreset
            {
                Key = "by_letter_author",
                Name = "Alfabetic (A–Z) → Autor",
                Description = "Pentru biblioteci mari: grupează autorii sub litera inițială a numelui.",
                ExampleBook = "E\\Eliade, Mircea\\Sacrul și profanul (1957) [Carte].epub",
                ExampleArticle = "E\\Eliade, Mircea\\Symbolism of the Centre (1952) [Articol · Eranos].pdf",
            },
            new OrgPreset
            {
                Key = "by_type_year",
                Name = "Tip → Deceniu (cronologic)",
                Description = "Grupează cărțile și articolele pe decenii (1960–1969, 2020–2029, Fără an).",
                ExampleBook = "Cărți\\1950–1959\\1957 - Eliade, Mircea - Sacrul și profanul.epub",
                ExampleArticle = "Articole\\1950–1959\\1952 - Eliade, Mircea - Symbolism of the Centre.pdf",
            },
            new OrgPreset
            {
                Key = "by_format",
                Name = "După format (EPUB, PDF, DJVU…)",
                Description = "Separat pe foldere de format, util pentru transfer pe e-reader.",
                ExampleBook = "EPUB\\Eliade, Mircea - Sacrul și profanul (1957) [Carte].epub",
                ExampleArticle = "PDF\\Eliade, Mircea - Symbolism of the Centre (1952) [Articol].pdf",
            },
        };

        public static OrgPreset Find(string key)
        {
            if (key == "custom")
            {
                return new OrgPreset
                {
                    Key = "custom",
                    Name = "Organizare personalizată",
                    Description = "Structură proprie de foldere, denumire și etichete definită de tine.",
                };
            }
            return Presets.FirstOrDefault(p => p.Key == key) ?? Presets[0];
        }

        public static string CustomSpecOverride;

        static CustomOrgSpec ResolveCustomSpec(string customSpecJson)
        {
            string raw = customSpecJson;
            if (raw == null) raw = CustomSpecOverride;
            if (raw == null)
            {
                try { raw = AppSettings.Load().LibraryCustomSpec; } catch { raw = ""; }
            }
            return CustomOrgSpec.Parse(raw);
        }

        static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static string SafeSegment(string raw, int maxLen)
        {
            string s = FileNames.Sanitize(raw);
            if (s.Length > maxLen) s = s.Substring(0, maxLen).Trim().TrimEnd('.');
            if (s.Length == 0) s = "fisier";
            if (ReservedNames.Contains(s)) s = "_" + s;
            return s;
        }

        public static string SafeExtension(LibraryEntry e)
        {
            string ext = Path.GetExtension(e.CurrentRelPath ?? "");
            if (string.IsNullOrEmpty(ext) && !string.IsNullOrEmpty(e.Format)) ext = "." + e.Format.TrimStart('.');
            return string.IsNullOrEmpty(ext) ? ".bin" : ext.ToLowerInvariant();
        }

        static string DecadeFolder(int? year)
        {
            if (!year.HasValue || year.Value < 1000) return "Fără an";
            int d = (year.Value / 10) * 10;
            return d + "–" + (d + 9);
        }

        static string LetterFolder(string authorKey)
        {
            string f = Relevance.Fold(authorKey ?? "");
            if (f.Length > 0 && f[0] >= 'a' && f[0] <= 'z') return char.ToUpperInvariant(f[0]).ToString();
            return "#";
        }

        static string TypeTag(LibraryEntry e, bool includeVenue)
        {
            if (!e.IsArticle) return "[Carte]";
            if (includeVenue && !string.IsNullOrWhiteSpace(e.Venue))
            {
                string v = SafeSegment(e.Venue, 36);
                return "[Articol · " + v + "]";
            }
            return "[Articol]";
        }

        public static string ComputeRelPath(LibraryEntry e, string mode, string rootFolder)
        {
            return ComputeRelPath(e, mode, rootFolder, null);
        }

        public static string ComputeRelPath(LibraryEntry e, string mode, string rootFolder, string customSpecJson)
        {
            if (mode == "none" || string.IsNullOrEmpty(mode))
                return string.IsNullOrEmpty(e.OriginalRelPath) ? e.CurrentRelPath : e.OriginalRelPath;

            if (mode == "custom")
                return ResolveCustomSpec(customSpecJson).Evaluate(e, rootFolder);

            string ext = SafeExtension(e);
            string author = SafeSegment(e.AuthorSortKey, 56);
            string typeFolder = e.IsArticle ? "Articole" : "Cărți";
            var yrParts = new List<string>();
            if (e.Year.HasValue) yrParts.Add(e.Year.Value.ToString(CultureInfo.InvariantCulture));
            if (e.PageCount > 0 && (e.MetaDetected || e.Year.HasValue)) yrParts.Add(e.PageCount.ToString(CultureInfo.InvariantCulture) + " pag.");
            string yr = yrParts.Count > 0 ? " (" + string.Join(", ", yrParts) + ")" : "";
            string ed = !string.IsNullOrWhiteSpace(e.EditionTag) ? " [" + SafeSegment(e.EditionTag, 28) + "]" : "";
            string venueTail = e.IsArticle && !string.IsNullOrWhiteSpace(e.Venue) ? " — " + SafeSegment(e.Venue, 36) : "";
            string titleBase = SafeSegment(e.DisplayName, 90);

            var dirs = new List<string>();
            string stem;
            switch (mode)
            {
                case "flat_named":
                    stem = author + " - " + titleBase + yr + ed + " " + TypeTag(e, true);
                    break;
                case "by_type":
                    dirs.Add(typeFolder);
                    stem = author + " - " + titleBase + yr + ed + venueTail;
                    break;
                case "by_author":
                    dirs.Add(author);
                    stem = titleBase + yr + ed + " " + TypeTag(e, true);
                    break;
                case "by_type_author":
                    dirs.Add(typeFolder);
                    dirs.Add(author);
                    stem = titleBase + yr + ed + venueTail;
                    break;
                case "by_author_type":
                    dirs.Add(author);
                    dirs.Add(typeFolder);
                    stem = titleBase + yr + ed + venueTail;
                    break;
                case "by_letter_author":
                    dirs.Add(LetterFolder(e.AuthorSortKey));
                    dirs.Add(author);
                    stem = titleBase + yr + ed + " " + TypeTag(e, true);
                    break;
                case "by_type_year":
                    dirs.Add(typeFolder);
                    dirs.Add(DecadeFolder(e.Year));
                    stem = (e.Year.HasValue ? e.Year.Value + " - " : "") + author + " - " + titleBase + ed;
                    break;
                case "by_format":
                    string fmt = SafeSegment((e.Format.Length > 0 ? e.Format : ext.TrimStart('.')).ToUpperInvariant(), 16);
                    dirs.Add(fmt);
                    stem = author + " - " + titleBase + yr + ed + " " + TypeTag(e, false);
                    break;
                default:
                    return string.IsNullOrEmpty(e.OriginalRelPath) ? e.CurrentRelPath : e.OriginalRelPath;
            }

            // limită sigură Windows MAX_PATH (<= 235 caractere cu tot cu folderul rădăcină)
            string dirRel = dirs.Count > 0 ? string.Join(Path.DirectorySeparatorChar.ToString(), dirs) : "";
            int rootLen = (rootFolder ?? "").Length + 1 + (dirRel.Length > 0 ? dirRel.Length + 1 : 0);
            int maxStem = Math.Max(24, 235 - rootLen - ext.Length);
            stem = SafeSegment(stem, maxStem);
            return dirRel.Length > 0 ? Path.Combine(dirRel, stem + ext) : (stem + ext);
        }

        public static List<LibraryEntry> SortEntries(IEnumerable<LibraryEntry> items, string mode)
        {
            var list = items.ToList();
            switch (mode)
            {
                case "flat_named":
                case "by_author":
                    return list.OrderBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.DisplayName))
                               .ThenBy(e => e.Year ?? 9999).ToList();
                case "by_type":
                case "by_type_author":
                    return list.OrderBy(e => e.IsArticle ? 1 : 0)
                               .ThenBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                case "by_author_type":
                    return list.OrderBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => e.IsArticle ? 1 : 0)
                               .ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                case "by_letter_author":
                    return list.OrderBy(e => LetterFolder(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                case "by_type_year":
                    return list.OrderBy(e => e.IsArticle ? 1 : 0)
                               .ThenBy(e => e.Year.HasValue ? 0 : 1)
                               .ThenByDescending(e => e.Year ?? 0)
                               .ThenBy(e => Relevance.Fold(e.AuthorSortKey)).ToList();
                case "by_format":
                    return list.OrderBy(e => (e.Format ?? "").ToUpperInvariant())
                               .ThenBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                case "custom":
                    return list.OrderBy(e => Relevance.Fold(LibraryStore.SafeDirName(e.CurrentRelPath)))
                               .ThenBy(e => Relevance.Fold(e.AuthorSortKey))
                               .ThenBy(e => Relevance.Fold(e.DisplayName))
                               .ThenBy(e => e.Year ?? 9999).ToList();
                default:
                    return list.OrderByDescending(e => e.AddedAtUtc ?? "").ToList();
            }
        }
    }

    /// <summary>Specificația personalizată de organizare (0–4 niveluri de foldere + șabloane de denumire).</summary>
    public sealed class CustomOrgSpec
    {
        public List<string> FolderLevels = new List<string> { "{Tip}", "{Autor}" };
        public string BookFileTemplate = "{Autor} - {Titlu} ({An}) {Editie}";
        public string ArticleFileTemplate = "{Autor} - {Titlu} ({An}) — {Revista}";
        public bool SeparateArticleTemplate = true;
        public int AuthorStyle; // 0 = Nume, Prenume; 1 = Prenume Nume; 2 = Nume, P.
        public int AuthorCount; // 0 = Primul; 1 = Primul + et al.; 2 = Toți (max 3)
        public string BooksFolderName = "Cărți";
        public string ArticlesFolderName = "Articole";
        public string UnknownAuthorName = "Autor necunoscut";
        public string UnknownYearName = "Fără an";
        public bool IncludeAutoEdition = true;
        public bool StripDiacritics;
        public bool SpacesAsUnderscores;

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 65536 }; }

        public string Serialize()
        {
            var d = new Dictionary<string, object>
            {
                { "levels", FolderLevels.Where(x => !string.IsNullOrWhiteSpace(x)).Take(4).ToArray() },
                { "book", BookFileTemplate ?? "" },
                { "art", ArticleFileTemplate ?? "" },
                { "sepArt", SeparateArticleTemplate },
                { "aStyle", AuthorStyle },
                { "aCount", AuthorCount },
                { "booksDir", BooksFolderName ?? "Cărți" },
                { "artsDir", ArticlesFolderName ?? "Articole" },
                { "unkAuth", UnknownAuthorName ?? "Autor necunoscut" },
                { "unkYear", UnknownYearName ?? "Fără an" },
                { "autoEd", IncludeAutoEdition },
                { "noDia", StripDiacritics },
                { "under", SpacesAsUnderscores },
            };
            return Json().Serialize(d).Replace("\r", "").Replace("\n", "");
        }

        public static CustomOrgSpec Parse(string json)
        {
            var s = new CustomOrgSpec();
            if (string.IsNullOrWhiteSpace(json)) return s;
            try
            {
                var d = Json().DeserializeObject(json) as Dictionary<string, object>;
                if (d == null) return s;
                var lvls = J.Strs(d, "levels").Where(x => !string.IsNullOrWhiteSpace(x)).Take(4).ToList();
                s.FolderLevels = lvls;
                string bk = J.Str(d, "book"); if (bk.Length > 0) s.BookFileTemplate = bk;
                string ar = J.Str(d, "art"); if (ar.Length > 0) s.ArticleFileTemplate = ar;
                object v;
                if (d.TryGetValue("sepArt", out v) && v is bool) s.SeparateArticleTemplate = (bool)v;
                if (d.TryGetValue("autoEd", out v) && v is bool) s.IncludeAutoEdition = (bool)v;
                if (d.TryGetValue("noDia", out v) && v is bool) s.StripDiacritics = (bool)v;
                if (d.TryGetValue("under", out v) && v is bool) s.SpacesAsUnderscores = (bool)v;
                int n;
                if (int.TryParse(J.Str(d, "aStyle"), out n)) s.AuthorStyle = Math.Max(0, Math.Min(2, n));
                if (int.TryParse(J.Str(d, "aCount"), out n)) s.AuthorCount = Math.Max(0, Math.Min(2, n));
                string bd = J.Str(d, "booksDir"); if (bd.Length > 0) s.BooksFolderName = bd;
                string ad = J.Str(d, "artsDir"); if (ad.Length > 0) s.ArticlesFolderName = ad;
                string ua = J.Str(d, "unkAuth"); if (ua.Length > 0) s.UnknownAuthorName = ua;
                string uy = J.Str(d, "unkYear"); if (uy.Length > 0) s.UnknownYearName = uy;
            }
            catch { }
            return s;
        }

        public static CustomOrgSpec FromPreset(string mode)
        {
            var s = new CustomOrgSpec();
            switch (mode)
            {
                case "flat_named":
                    s.FolderLevels = new List<string>();
                    s.BookFileTemplate = "{Autor} - {Titlu} ({An}) {Editie} [{Tip}]";
                    s.ArticleFileTemplate = "{Autor} - {Titlu} ({An}) {Editie} [{Tip} · {Revista}]";
                    break;
                case "by_type":
                    s.FolderLevels = new List<string> { "{Tip}" };
                    s.BookFileTemplate = "{Autor} - {Titlu} ({An}) {Editie}";
                    s.ArticleFileTemplate = "{Autor} - {Titlu} ({An}) {Editie} — {Revista}";
                    break;
                case "by_author":
                    s.FolderLevels = new List<string> { "{Autor}" };
                    s.BookFileTemplate = "{Titlu} ({An}) {Editie} [{Tip}]";
                    s.ArticleFileTemplate = "{Titlu} ({An}) {Editie} [{Tip} · {Revista}]";
                    break;
                case "by_author_type":
                    s.FolderLevels = new List<string> { "{Autor}", "{Tip}" };
                    s.BookFileTemplate = "{Titlu} ({An}) {Editie}";
                    s.ArticleFileTemplate = "{Titlu} ({An}) {Editie} — {Revista}";
                    break;
                case "by_letter_author":
                    s.FolderLevels = new List<string> { "{Initiala}", "{Autor}" };
                    s.BookFileTemplate = "{Titlu} ({An}) {Editie} [{Tip}]";
                    s.ArticleFileTemplate = "{Titlu} ({An}) {Editie} [{Tip} · {Revista}]";
                    break;
                case "by_type_year":
                    s.FolderLevels = new List<string> { "{Tip}", "{Deceniu}" };
                    s.BookFileTemplate = "{An} - {Autor} - {Titlu} {Editie}";
                    s.ArticleFileTemplate = "{An} - {Autor} - {Titlu} {Editie}";
                    break;
                case "by_format":
                    s.FolderLevels = new List<string> { "{Format}" };
                    s.BookFileTemplate = "{Autor} - {Titlu} ({An}) {Editie} [{Tip}]";
                    s.ArticleFileTemplate = "{Autor} - {Titlu} ({An}) {Editie} [{Tip}]";
                    break;
                default:
                    s.FolderLevels = new List<string> { "{Tip}", "{Autor}" };
                    s.BookFileTemplate = "{Titlu} ({An}) {Editie}";
                    s.ArticleFileTemplate = "{Titlu} ({An}) {Editie} — {Revista}";
                    break;
            }
            return s;
        }

        string FormatSingleAuthor(string raw, int style)
        {
            string sort = LibraryEntry.FormatAuthorSortKey(raw);
            if (sort == "Autor necunoscut") return UnknownAuthorName;
            if (style == 0) return sort;
            int comma = sort.IndexOf(',');
            string last = comma > 0 ? sort.Substring(0, comma).Trim() : sort;
            string first = comma > 0 ? sort.Substring(comma + 1).Trim() : "";
            if (style == 1) return first.Length > 0 ? (first + " " + last) : last;
            if (first.Length > 0)
            {
                var inits = string.Join(" ", first.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(w => char.ToUpperInvariant(w[0]) + "."));
                return last + ", " + inits;
            }
            return last;
        }

        string BuildAuthorToken(LibraryEntry e, int style)
        {
            if (!string.IsNullOrWhiteSpace(e.CanonicalAuthor))
            {
                string c = FormatSingleAuthor(e.CanonicalAuthor, style);
                if (e.Authors != null && e.Authors.Count > 1 && AuthorCount == 1) return c + " et al.";
                if (e.Authors != null && e.Authors.Count > 1 && AuthorCount == 2)
                {
                    var extras = e.Authors.Skip(1).Take(2).Select(a => FormatSingleAuthor(a, style));
                    return c + "; " + string.Join("; ", extras);
                }
                return c;
            }
            if (e.Authors == null || e.Authors.Count == 0) return UnknownAuthorName;
            if (AuthorCount == 0 || e.Authors.Count == 1) return FormatSingleAuthor(e.Authors[0], style);
            if (AuthorCount == 1) return FormatSingleAuthor(e.Authors[0], style) + " et al.";
            return string.Join("; ", e.Authors.Take(3).Select(a => FormatSingleAuthor(a, style)));
        }

        string ExpandTokens(string template, LibraryEntry e, string ext)
        {
            string author = BuildAuthorToken(e, AuthorStyle);
            string authorFirstLast = BuildAuthorToken(e, 1);
            string authorLastFirst = BuildAuthorToken(e, 0);
            string foldedAuth = Relevance.Fold(authorLastFirst);
            string initial = (foldedAuth.Length > 0 && foldedAuth[0] >= 'a' && foldedAuth[0] <= 'z')
                ? char.ToUpperInvariant(foldedAuth[0]).ToString() : "#";
            string yearStr = e.Year.HasValue ? e.Year.Value.ToString() : "";
            string decadeStr = e.Year.HasValue && e.Year.Value >= 1000
                ? ((e.Year.Value / 10) * 10) + "–" + ((e.Year.Value / 10) * 10 + 9)
                : UnknownYearName;
            string typeSingular = e.IsArticle ? "Articol" : "Carte";
            string typePlural = e.IsArticle ? (string.IsNullOrWhiteSpace(ArticlesFolderName) ? "Articole" : ArticlesFolderName)
                                            : (string.IsNullOrWhiteSpace(BooksFolderName) ? "Cărți" : BooksFolderName);
            string fmt = (e.Format.Length > 0 ? e.Format : ext.TrimStart('.')).ToUpperInvariant();
            string edStr = IncludeAutoEdition && !string.IsNullOrWhiteSpace(e.EditionTag) ? "[" + e.EditionTag + "]" : "";
            string origName = Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(e.OriginalRelPath) ? e.CurrentRelPath : e.OriginalRelPath);

            string res = template ?? "";
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "{Autor}", author },
                { "{AutorPrenumeNume}", authorFirstLast },
                { "{AutorNumePrenume}", authorLastFirst },
                { "{Initiala}", initial },
                { "{Titlu}", e.DisplayName },
                { "{An}", yearStr },
                { "{Pagini}", e.PageCount > 0 ? e.PageCount.ToString(CultureInfo.InvariantCulture) + " pag." : "" },
                { "{Deceniu}", decadeStr },
                { "{Editie}", edStr },
                { "{Tip}", typePlural },
                { "{TipSingular}", typeSingular },
                { "{Editura}", e.IsArticle ? "" : (e.Venue ?? "") },
                { "{Revista}", e.Venue ?? "" },
                { "{Format}", fmt },
                { "{Limba}", (e.Language ?? "").ToUpperInvariant() },
                { "{Origine}", e.OriginLabel },
                { "{Sursa}", e.Source ?? "" },
                { "{ISBN}", e.Isbn ?? "" },
                { "{DOI}", e.Doi ?? "" },
                { "{NumeOriginal}", origName },
            };
            foreach (var kv in map)
                res = Regex.Replace(res, Regex.Escape(kv.Key), kv.Value ?? "", RegexOptions.IgnoreCase);

            // Curățăm parantezele/separatoarele goale rezultate din câmpuri lipsă (ex.: (), [], " -  - ")
            res = Regex.Replace(res, @"\(\s*\)|\[\s*\]", " ");
            res = Regex.Replace(res, @"\[([^\[\]]*?)\s*[·—\-]\s*\]", "[$1]");
            res = Regex.Replace(res, @"\[\s*[·—\-]\s*([^\[\]]*?)\]", "[$1]");
            res = Regex.Replace(res, @"\[\s*\]", " ");
            res = Regex.Replace(res, @"\s+", " ").Trim();
            res = Regex.Replace(res, @"(?:\s*[—\-·]\s*){2,}", " - ");
            res = res.Trim(' ', '-', '—', '–', '·', '_');
            return res;
        }

        string ApplyTextStyle(string segment, int maxLen)
        {
            string s = segment ?? "";
            if (StripDiacritics) s = RemoveDiacriticsKeepCase(s);
            if (SpacesAsUnderscores) s = Regex.Replace(s.Trim(), @"\s+", "_");
            return LibraryOrganizer.SafeSegment(s, maxLen);
        }

        static string RemoveDiacriticsKeepCase(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string norm = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(norm.Length);
            for (int i = 0; i < norm.Length; i++)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(norm[i]) != UnicodeCategory.NonSpacingMark)
                    sb.Append(norm[i]);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        public string Evaluate(LibraryEntry e, string rootFolder)
        {
            string ext = LibraryOrganizer.SafeExtension(e);
            var dirs = new List<string>();
            if (FolderLevels != null)
            {
                foreach (var lvl in FolderLevels.Take(4))
                {
                    if (string.IsNullOrWhiteSpace(lvl)) continue;
                    string expanded = ExpandTokens(lvl, e, ext);
                    if (string.IsNullOrWhiteSpace(expanded)) continue;
                    dirs.Add(ApplyTextStyle(expanded, 56));
                }
            }
            string tpl = (e.IsArticle && SeparateArticleTemplate && !string.IsNullOrWhiteSpace(ArticleFileTemplate))
                ? ArticleFileTemplate
                : BookFileTemplate;
            if (string.IsNullOrWhiteSpace(tpl)) tpl = "{Autor} - {Titlu}";
            string stemRaw = ExpandTokens(tpl, e, ext);
            if (string.IsNullOrWhiteSpace(stemRaw)) stemRaw = e.DisplayName;

            string dirRel = dirs.Count > 0 ? string.Join(Path.DirectorySeparatorChar.ToString(), dirs) : "";
            int rootLen = (rootFolder ?? "").Length + 1 + (dirRel.Length > 0 ? dirRel.Length + 1 : 0);
            int maxStem = Math.Max(24, 235 - rootLen - ext.Length);
            string stem = ApplyTextStyle(stemRaw, maxStem);
            return dirRel.Length > 0 ? Path.Combine(dirRel, stem + ext) : (stem + ext);
        }
    }

    /// <summary>
    /// Curăță autorii eronați din metadate („pc”) și unifică variantele aceluiași autor/aceleiași lucrări
    /// (ex. „Virgil Gheorghiu” + „Constantin Virgil Gheorghiu” pe „Ora 25”) înainte de organizare.
    /// </summary>
    public static class LibraryAuthorCanonicalizer
    {
        static readonly object cacheLock = new object();
        static readonly Dictionary<string, string> onlineCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static bool onlineCacheLoaded;
        static string CachePath { get { return Path.Combine(AppSettings.Dir, "author-canon-cache.json"); } }

        public static string WorkKey(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            string s = Regex.Replace(title, @"\s*\[[^\]]*\]\s*", " ");
            s = Regex.Replace(s, @"\s*\(\s*(?:1[4-9]\d\d|20\d\d)\s*\)\s*", " ");
            s = Regex.Replace(s, @"\s*[:,;—–\-]\s*$", "");
            string f = Relevance.Fold(s);
            f = Regex.Replace(f, @"\b(?:ed(?:itia)?\.?\s*(?:a\s+)?[ivx\d]+(?:-a)?|edition|revazuta|adaugita|vol(?:um(?:ul)?)?\.?\s*[ivx\d]+)\b", " ");
            f = Regex.Replace(f, @"[^a-z0-9]+", " ").Trim();
            return f;
        }

        sealed class AuthorProfile
        {
            public string Raw = "";
            public string SortForm = "";
            public string SurnameFold = "";
            public List<string> GivenFolds = new List<string>();
            public List<string> AllTokens = new List<string>();
            public int Score;
        }

        static AuthorProfile ParseProfile(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || BookMetadataReader.IsJunkAuthor(raw)) return null;
            string sort = LibraryEntry.FormatAuthorSortKey(raw);
            if (sort == "Autor necunoscut" || BookMetadataReader.IsJunkAuthor(sort)) return null;
            int comma = sort.IndexOf(',');
            string last = comma > 0 ? sort.Substring(0, comma).Trim() : sort;
            string given = comma > 0 ? sort.Substring(comma + 1).Trim() : "";
            string lastFold = Regex.Replace(Relevance.Fold(last), @"[^a-z]", "");
            if (lastFold.Length < 2) return null;
            var gFolds = Regex.Replace(Relevance.Fold(given), @"[^a-z]+", " ")
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var allTok = Regex.Replace(Relevance.Fold(sort), @"[^a-z]+", " ")
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            int score = gFolds.Count(g => g.Length >= 3) * 100 + gFolds.Sum(g => g.Length) + last.Length;
            return new AuthorProfile
            {
                Raw = raw,
                SortForm = sort,
                SurnameFold = lastFold,
                GivenFolds = gFolds,
                AllTokens = allTok,
                Score = score,
            };
        }

        static bool AllTokensSubset(List<string> shorter, List<string> longer, int minFullMatches)
        {
            if (shorter.Count < 2 || shorter.Count > longer.Count) return false;
            var used = new bool[longer.Count];
            int fullMatches = 0;
            foreach (var s in shorter)
            {
                bool matched = false;
                for (int j = 0; j < longer.Count; j++)
                {
                    if (used[j]) continue;
                    if (TokenMatches(s, longer[j]))
                    {
                        used[j] = true;
                        matched = true;
                        if (s.Length >= 4 && longer[j].Length >= 4) fullMatches++;
                        break;
                    }
                }
                if (!matched) return false;
            }
            return fullMatches >= minFullMatches;
        }

        static int EditDistance(string a, string b)
        {
            if (a == b) return 0;
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        static bool TokenMatches(string tShort, string tLong)
        {
            if (tShort == tLong) return true;
            if (tShort.Length == 1 && tLong.StartsWith(tShort, StringComparison.Ordinal)) return true;
            if (tLong.Length == 1 && tShort.StartsWith(tLong, StringComparison.Ordinal)) return true;
            if (tShort.Length >= 5 && tLong.Length >= 5 && EditDistance(tShort, tLong) <= 1) return true;
            return false;
        }

        static bool GivenNamesCompatible(List<string> a, List<string> b, bool requireSharedFullName)
        {
            var shorter = a.Count <= b.Count ? a : b;
            var longer = a.Count <= b.Count ? b : a;
            if (shorter.Count == 0) return true;
            int fullMatches = 0;
            foreach (var s in shorter)
            {
                bool matched = false;
                foreach (var l in longer)
                {
                    if (TokenMatches(s, l))
                    {
                        matched = true;
                        if (s.Length >= 4 && l.Length >= 4) fullMatches++;
                        break;
                    }
                }
                if (!matched) return false;
            }
            return !requireSharedFullName || fullMatches >= 1;
        }

        static readonly HashSet<string> GenericTitleStop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cuprins", "introducere", "prefata", "postfata", "index", "bibliografie",
            "capitolul", "anexa", "untitled", "document"
        };

        public static bool Apply(IList<LibraryEntry> entries)
        {
            if (entries == null || entries.Count == 0) return false;
            bool changed = false;

            // 1. Eliminăm autorii fals-pozitivi („pc”, „admin”, „user” etc.), curățăm etichetele/anii din titlu și recuperăm autorii din nume sau folder
            foreach (var e in entries)
            {
                if (e.Authors != null)
                {
                    int before = e.Authors.Count;
                    e.Authors.RemoveAll(a => BookMetadataReader.IsJunkAuthor(a));
                    if (e.Authors.Count != before) changed = true;
                }
                if (!string.IsNullOrEmpty(e.CanonicalAuthor) && BookMetadataReader.IsJunkAuthor(e.CanonicalAuthor))
                {
                    e.CanonicalAuthor = "";
                    changed = true;
                }
                if (!string.IsNullOrEmpty(e.Title))
                {
                    bool art = e.IsArticle;
                    string venue = e.Venue ?? "";
                    int? yr = e.Year;
                    string cleanT = BookMetadataReader.StripOrganizerTagsAndYears(e.Title, ref art, ref venue, ref yr);
                    if (cleanT != e.Title && cleanT.Length > 0) { e.Title = cleanT; changed = true; }
                    if (art != e.IsArticle) { e.IsArticle = art; changed = true; }
                    if (!e.Year.HasValue && yr.HasValue) { e.Year = yr; changed = true; }
                    if (string.IsNullOrWhiteSpace(e.Venue) && !string.IsNullOrWhiteSpace(venue)) { e.Venue = venue; changed = true; }
                }
                if (e.Authors.Count == 0)
                {
                    string origName = Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(e.OriginalRelPath) ? e.CurrentRelPath : e.OriginalRelPath);
                    var fm = BookMetadataReader.ParseFilename(origName);
                    if (fm.Authors.Count == 0 && !string.IsNullOrEmpty(e.CurrentRelPath))
                        fm = BookMetadataReader.ParseFilename(Path.GetFileNameWithoutExtension(e.CurrentRelPath));
                    if (fm.Authors.Count > 0)
                    {
                        e.Authors = fm.Authors;
                        changed = true;
                    }
                    else
                    {
                        bool art = e.IsArticle;
                        string folderAuth = BookMetadataReader.RecoverAuthorFromRelPath(e.OriginalRelPath, ref art);
                        if (string.IsNullOrEmpty(folderAuth))
                            folderAuth = BookMetadataReader.RecoverAuthorFromRelPath(e.CurrentRelPath, ref art);
                        if (!string.IsNullOrEmpty(folderAuth))
                        {
                            e.Authors = new List<string> { folderAuth };
                            if (art && !e.IsArticle) e.IsArticle = true;
                            changed = true;
                        }
                    }
                }
            }

            // 2. Recuperăm autorul ascuns la începutul titlului (ex. „Gheorghiu, Constantin Virgil Chiralesa Ctrl”)
            var knownSorts = entries
                .SelectMany(x =>
                {
                    var list = new List<string>();
                    if (x.Authors.Count > 0) list.Add(LibraryEntry.FormatAuthorSortKey(x.Authors[0]));
                    if (!string.IsNullOrWhiteSpace(x.CanonicalAuthor)) list.Add(x.CanonicalAuthor);
                    return list;
                })
                .Where(s => s != "Autor necunoscut" && s.Contains(","))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(s => s.Length)
                .ToList();

            foreach (var e in entries)
            {
                if (e.Authors.Count > 0 || string.IsNullOrWhiteSpace(e.Title)) continue;
                string foldedTitle = Relevance.Fold(e.Title);
                string matched = knownSorts.FirstOrDefault(k =>
                {
                    string fk = Relevance.Fold(k);
                    return fk.Length >= 6 && foldedTitle.StartsWith(fk + " ", StringComparison.Ordinal);
                });
                if (matched != null)
                {
                    e.Authors = new List<string> { matched };
                    string rest = e.Title.Substring(matched.Length).Trim(' ', '-', '—', '–', ':');
                    if (rest.Length > 1) e.Title = rest;
                    changed = true;
                    continue;
                }
                // Caz fără alte cărți ale autorului: „Nume, Prenume1 [Prenume2] Titlu carte...”
                var mComma = Regex.Match(e.Title, @"^([A-ZȘȚÂÎĂ][a-zșțâîă\-]{2,},\s+[A-ZȘȚÂÎĂ][a-zșțâîă\-]{2,}(?:\s+[A-ZȘȚÂÎĂ][a-zșțâîă\-]{2,})?)\s+(.{3,})$");
                if (mComma.Success)
                {
                    string candidate = mComma.Groups[1].Value.Trim();
                    string candFold = Relevance.Fold(candidate);
                    int commaIdx = candFold.IndexOf(',');
                    string candSur = commaIdx > 0 ? candFold.Substring(0, commaIdx).Trim() : "";
                    // Dacă există un autor cunoscut cu același nume de familie și mai multe prenume, încercăm mai întâi fără ultimul cuvânt doar dacă acela e titlu
                    bool matchKnown = knownSorts.Any(k => Relevance.Fold(k) == candFold);
                    if (!matchKnown)
                    {
                        var mSingle = Regex.Match(e.Title, @"^([A-ZȘȚÂÎĂ][a-zșțâîă\-]{2,},\s+[A-ZȘȚÂÎĂ][a-zșțâîă\-]{2,})\s+(.{3,})$");
                        if (mSingle.Success)
                        {
                            string restAfterSingle = mSingle.Groups[2].Value.Trim();
                            string nextWord = Relevance.Fold(restAfterSingle.Split(' ')[0]);
                            bool nextIsKnownGiven = entries.Any(x =>
                            {
                                var xp = x.Authors.Count > 0 ? ParseProfile(x.Authors[0]) : null;
                                return xp != null && xp.SurnameFold == candSur && xp.GivenFolds.Contains(nextWord);
                            });
                            if (!nextIsKnownGiven)
                            {
                                e.Authors = new List<string> { mSingle.Groups[1].Value.Trim() };
                                e.Title = restAfterSingle.Trim(' ', '-', '—', '–', ':');
                                changed = true;
                                continue;
                            }
                        }
                    }
                    e.Authors = new List<string> { candidate };
                    e.Title = mComma.Groups[2].Value.Trim(' ', '-', '—', '–', ':');
                    changed = true;
                }
            }

            // 3. Construim profilurile și identificăm unificările deterministe + din cache online
            LoadOnlineCache();
            var profiles = new Dictionary<LibraryEntry, AuthorProfile>();
            var workSets = new Dictionary<string, List<AuthorProfile>>();
            foreach (var e in entries)
            {
                if (e.Authors.Count == 0) continue;
                var p = ParseProfile(e.Authors[0]);
                if (p == null) continue;
                profiles[e] = p;
                string wk = WorkKey(e.Title);
                if (wk.Length >= 3)
                {
                    List<AuthorProfile> lst;
                    if (!workSets.TryGetValue(wk, out lst)) workSets[wk] = lst = new List<AuthorProfile>();
                    lst.Add(p);
                }
            }

            var allProf = profiles.Values.ToList();
            foreach (var kv in profiles)
            {
                var entry = kv.Key;
                var cur = kv.Value;
                AuthorProfile best = cur;
                string wk = WorkKey(entry.Title);

                // 3a. Aceeași lucrare în bibliotecă cu nume de autor apropiat (ex. Ora 25: Virgil Gheorghiu / Gheorghiu Virgil / Constantin Virgil Gheorghiu)
                List<AuthorProfile> peers;
                if (wk.Length >= 3 && workSets.TryGetValue(wk, out peers))
                {
                    foreach (var p in peers)
                    {
                        bool surnameClose = p.SurnameFold == cur.SurnameFold ||
                                            (p.SurnameFold.Length >= 5 && cur.SurnameFold.Length >= 5 && EditDistance(p.SurnameFold, cur.SurnameFold) <= 2);
                        bool match = (surnameClose && GivenNamesCompatible(cur.GivenFolds, p.GivenFolds, false)) ||
                                     AllTokensSubset(cur.AllTokens, p.AllTokens, 1);
                        if (match && p.Score > best.Score)
                            best = p;
                    }
                }

                // 3b. Același autor oriunde în bibliotecă (inclusiv nume fără virgulă / inversat: „Gheorghiu Virgil” vs „Gheorghiu, Constantin Virgil”)
                foreach (var p in allProf)
                {
                    bool match = (p.SurnameFold == cur.SurnameFold && cur.SurnameFold.Length >= 4 && GivenNamesCompatible(cur.GivenFolds, p.GivenFolds, true)) ||
                                 AllTokensSubset(cur.AllTokens, p.AllTokens, 2);
                    if (match && p.Score > best.Score)
                        best = p;
                }

                // 3c. Confirmare din cache-ul online (dacă există pentru acea lucrare)
                string cachedCanon;
                if (wk.Length >= 4 && onlineCache.TryGetValue(wk + "|" + cur.SurnameFold, out cachedCanon) && !string.IsNullOrWhiteSpace(cachedCanon))
                {
                    var cp = ParseProfile(cachedCanon);
                    if (cp != null && cp.Score > best.Score) best = cp;
                }

                string targetCanon = best.SortForm;
                if (entry.CanonicalAuthor != targetCanon)
                {
                    entry.CanonicalAuthor = targetCanon;
                    changed = true;
                }

                // Vindecare prefix autor complet sau rest de prenume rămas la începutul titlului (ex. „Gheorghiu, Constantin Virgil Chiralesa Ctrl” sau „Virgil Chiralesa Ctrl” -> „Chiralesa Ctrl”)
                if (!string.IsNullOrWhiteSpace(entry.Title))
                {
                    string fCanon = Relevance.Fold(best.SortForm);
                    string fTitle = Relevance.Fold(entry.Title);
                    if (fCanon.Length >= 6 && fTitle.StartsWith(fCanon + " ", StringComparison.Ordinal))
                    {
                        string healedFull = entry.Title.Substring(best.SortForm.Length).Trim(' ', '-', '—', '–', ':');
                        if (healedFull.Length >= 3 && healedFull != entry.Title)
                        {
                            entry.Title = healedFull;
                            changed = true;
                        }
                    }
                    else if (best.GivenFolds.Count > 1)
                    {
                        string[] words = entry.Title.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (words.Length >= 2)
                        {
                            string w0 = Relevance.Fold(words[0]);
                            string origBase = Relevance.Fold(Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(entry.OriginalRelPath) ? entry.CurrentRelPath : entry.OriginalRelPath));
                            bool origStartsFull = origBase.StartsWith(fCanon + " ", StringComparison.Ordinal);
                            bool authMissingWord = entry.Authors.Count > 0 && !Relevance.Fold(entry.Authors[0]).Contains(w0);
                            if (w0.Length >= 3 && best.GivenFolds.Contains(w0) && (origStartsFull || authMissingWord))
                            {
                                string healed = string.Join(" ", words.Skip(1)).Trim(' ', '-', '—', '–', ':');
                                if (healed.Length >= 3 && healed != entry.Title)
                                {
                                    entry.Title = healed;
                                    changed = true;
                                }
                            }
                        }
                    }
                }
            }

            // 4. Propagăm autorul la exemplarele fără autor care au același titlu cu un exemplar cu autor (ex. „Ora 25” fără metadate)
            var canonByWork = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in entries.Where(x => !string.IsNullOrWhiteSpace(x.Title) && !string.IsNullOrWhiteSpace(x.CanonicalAuthor))
                                     .GroupBy(x => WorkKey(x.Title)))
            {
                if (g.Key.Length < 4 || GenericTitleStop.Contains(g.Key)) continue;
                var distinctCanons = g.Select(x => x.CanonicalAuthor).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctCanons.Count == 1)
                    canonByWork[g.Key] = distinctCanons[0];
            }

            foreach (var e in entries)
            {
                if (e.Authors.Count > 0 && e.AuthorSortKey != "Autor necunoscut") continue;
                string wk = WorkKey(e.Title);
                string canon;
                if (wk.Length >= 4 && canonByWork.TryGetValue(wk, out canon))
                {
                    e.Authors = new List<string> { canon };
                    e.CanonicalAuthor = canon;
                    changed = true;
                }
            }

            return changed;
        }

        static void LoadOnlineCache()
        {
            lock (cacheLock)
            {
                if (onlineCacheLoaded) return;
                onlineCacheLoaded = true;
                try
                {
                    if (!File.Exists(CachePath)) return;
                    var doc = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(CachePath, Encoding.UTF8)) as Dictionary<string, object>;
                    if (doc == null) return;
                    foreach (var kv in doc)
                        if (kv.Value is string) onlineCache[kv.Key] = (string)kv.Value;
                }
                catch { }
            }
        }

        static void SaveOnlineCache()
        {
            lock (cacheLock)
            {
                try
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    File.WriteAllText(CachePath, new JavaScriptSerializer().Serialize(onlineCache), Encoding.UTF8);
                }
                catch { }
            }
        }

        /// <summary>Verificare rapidă în fundal pe OpenLibrary doar pentru perechi cu același titlu și autori parțial similari.</summary>
        public static async Task VerifyAmbiguousOnlineAsync(IList<LibraryEntry> entries, CancellationToken ct)
        {
            if (entries == null || entries.Count < 2) return;
            LoadOnlineCache();
            var groups = entries.Where(e => e.Authors.Count > 0 && !string.IsNullOrWhiteSpace(e.Title))
                                .GroupBy(e => WorkKey(e.Title))
                                .Where(g => g.Key.Length >= 4 && g.Select(x => LibraryEntry.FormatAuthorSortKey(x.Authors[0])).Distinct().Count() > 1)
                                .Take(4)
                                .ToList();
            bool updated = false;
            foreach (var g in groups)
            {
                if (ct.IsCancellationRequested) break;
                var first = g.First();
                var p = ParseProfile(first.Authors[0]);
                if (p == null) continue;
                string key = g.Key + "|" + p.SurnameFold;
                if (onlineCache.ContainsKey(key)) continue;
                try
                {
                    string url = "https://openlibrary.org/search.json?title=" + Uri.EscapeDataString(first.Title) + "&limit=5";
                    var doc = await Api.GetJson(url, ct, 4, false, "Open Library").ConfigureAwait(false);
                    foreach (var d in J.Objs(doc, "docs"))
                    {
                        var auth = J.Strs(d, "author_name").FirstOrDefault(a => !BookMetadataReader.IsJunkAuthor(a));
                        var ap = ParseProfile(auth);
                        if (ap != null && (ap.SurnameFold == p.SurnameFold || EditDistance(ap.SurnameFold, p.SurnameFold) <= 2))
                        {
                            lock (cacheLock) onlineCache[key] = ap.SortForm;
                            updated = true;
                            break;
                        }
                    }
                }
                catch { }
            }
            if (updated) SaveOnlineCache();
        }
    }

    /// <summary>
    /// Atribuie etichete de ediție/variantă atunci când există mai multe exemplare diferite ale aceleiași cărți
    /// (formate diferite, dimensiuni diferite, număr diferit de pagini sau ani/edituri diferite).
    /// </summary>
    public static class LibraryEditionResolver
    {
        static string EditionWorkKey(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            string s = Regex.Replace(title, @"\s*\[[^\]]*\]\s*", " ");
            s = Regex.Replace(s, @"\s*\(\s*(?:1[4-9]\d\d|20\d\d)\s*\)\s*", " ");
            s = Regex.Replace(s, @"\s*[:,;—–\-]\s*$", "");
            string f = Relevance.Fold(s);
            f = Regex.Replace(f, @"\b(?:ed(?:itia)?\.?\s*(?:a\s+)?[ivx\d]+(?:-a)?|edition|revazuta|adaugita)\b", " ");
            f = Regex.Replace(f, @"[^a-z0-9]+", " ").Trim();
            return f;
        }

        public static bool AssignEditionTags(IList<LibraryEntry> entries, string rootFolder)
        {
            if (entries == null || entries.Count == 0) return false;
            bool changed = false;
            var groups = entries.GroupBy(e =>
                Relevance.Fold(e.AuthorSortKey) + "||" + EditionWorkKey(e.DisplayName));

            foreach (var g in groups)
            {
                var list = g.ToList();
                string workKey = EditionWorkKey(list[0].DisplayName);
                if (list.Count <= 1 || workKey.Length < 3)
                {
                    foreach (var e in list)
                        if (!string.IsNullOrEmpty(e.EditionTag)) { e.EditionTag = ""; changed = true; }
                    continue;
                }

                // Completăm numărul de pagini pentru PDF-urile din grup dacă lipsește
                foreach (var e in list)
                {
                    string ext = LibraryOrganizer.SafeExtension(e);
                    if (ext == ".pdf" && e.PageCount <= 0 && !string.IsNullOrEmpty(rootFolder))
                    {
                        string full = LibraryStore.FullPathOf(rootFolder, e);
                        if (File.Exists(full))
                        {
                            int pg = Relevance.PdfPagesInFile(full);
                            if (pg > 0) { e.PageCount = pg; changed = true; }
                        }
                    }
                }

                // Grupăm după format: dacă același format apare de mai multe ori pentru aceeași lucrare,
                // sau există diferențe explicite de ediție, le diferențiem clar în nume.
                var desired = new Dictionary<LibraryEntry, string>();
                foreach (var byFmt in list.GroupBy(e => LibraryOrganizer.SafeExtension(e)))
                {
                    var sameFmt = byFmt.ToList();
                    if (sameFmt.Count == 1)
                    {
                        string explicitOne = ExtractExplicitEdition(sameFmt[0]);
                        desired[sameFmt[0]] = explicitOne;
                        continue;
                    }

                    // Subgrup cu același format (ex. 2 PDF-uri ale aceleiași cărți): verificăm coliziuni pe An
                    foreach (var byYear in sameFmt.GroupBy(e => e.Year ?? 0))
                    {
                        var colList = byYear.ToList();
                        if (colList.Count == 1)
                        {
                            desired[colList[0]] = ExtractExplicitEdition(colList[0]);
                            continue;
                        }
                        // Aceeași lucrare, același format, același an (sau fără an): distingem prin ediție / editură / pagini / mărime
                        var expls = colList.Select(ExtractExplicitEdition).ToList();
                        bool explDistinct = expls.All(x => x.Length > 0) && expls.Distinct(StringComparer.OrdinalIgnoreCase).Count() == colList.Count;
                        bool venueDistinct = colList.All(x => !string.IsNullOrWhiteSpace(x.Venue)) &&
                                             colList.Select(x => Relevance.Fold(x.Venue)).Distinct().Count() == colList.Count;
                        bool pagesDistinct = colList.All(x => x.PageCount > 0) &&
                                             colList.Select(x => x.PageCount).Distinct().Count() == colList.Count;
                        bool sizeDistinct = colList.Select(x => FormatShortSize(x.FileSize)).Distinct().Count() == colList.Count;

                        for (int i = 0; i < colList.Count; i++)
                        {
                            var it = colList[i];
                            if (explDistinct) desired[it] = expls[i];
                            else if (venueDistinct) desired[it] = "ed. " + LibraryOrganizer.SafeSegment(it.Venue, 22);
                            else if (pagesDistinct) desired[it] = it.PageCount + " pag.";
                            else if (sizeDistinct && it.FileSize > 0) desired[it] = "var. " + FormatShortSize(it.FileSize);
                            else desired[it] = "var. " + (i + 1);
                        }
                    }
                }

                foreach (var e in list)
                {
                    string tag = desired.ContainsKey(e) ? desired[e] : "";
                    if ((e.EditionTag ?? "") != tag) { e.EditionTag = tag; changed = true; }
                }
            }
            return changed;
        }

        static string ExtractExplicitEdition(LibraryEntry e)
        {
            string src = (e.Title ?? "") + " " + Path.GetFileNameWithoutExtension(e.OriginalRelPath ?? "");
            var m = Regex.Match(src, @"\b(ed(?:i[tț]ia)?\.?\s*(?:a\s+)?[IVX\d]+(?:-a)?|\d+(?:st|nd|rd|th)\s+ed\.?|edi[tț]ie\s+rev[aă]zut[aă]|revised\s+ed(?:ition)?)\b", RegexOptions.IgnoreCase);
            return m.Success ? Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim() : "";
        }

        static string FormatShortSize(long bytes)
        {
            if (bytes <= 0) return "";
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return Math.Max(1, bytes / 1024L) + " KB";
        }
    }

    public class ReorgReport
    {
        public int MovedCount;
        public int UnchangedCount;
        public readonly List<string> SkippedLocked = new List<string>();
        public readonly List<string> Errors = new List<string>();
    }

    /// <summary>
    /// Baza de date a bibliotecii personale (%APPDATA%\BookDownloader\library.json) și motorul tranzacțional de reorganizare.
    /// </summary>
    public static class LibraryStore
    {
        static readonly object sync = new object();
        static readonly List<LibraryEntry> entries = new List<LibraryEntry>();
        static string rootFolder = "";
        static bool loaded;

        public static volatile bool WatcherPaused;

        static string StorePath { get { return Path.Combine(AppSettings.Dir, "library.json"); } }
        static string BackupPath { get { return Path.Combine(AppSettings.Dir, "library.json.bak"); } }
        static string JournalPath { get { return Path.Combine(AppSettings.Dir, "reorg-journal.json"); } }

        static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static string SafeDirName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetDirectoryName(path) ?? ""; } catch { return ""; }
        }

        public static void Load(string folder)
        {
            lock (sync)
            {
                rootFolder = Path.GetFullPath(string.IsNullOrWhiteSpace(folder) ? AppSettings.DefaultFolder() : folder);
                entries.Clear();
                loaded = true;
                try
                {
                    if (File.Exists(StorePath))
                    {
                        var root = Json().DeserializeObject(File.ReadAllText(StorePath, Encoding.UTF8)) as Dictionary<string, object>;
                        string savedRoot = J.Str(root, "root");
                        if (string.IsNullOrWhiteSpace(savedRoot) || string.Equals(Path.GetFullPath(savedRoot), rootFolder, StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var d in J.Objs(root, "entries"))
                            {
                                var e = LibraryEntry.FromDict(d);
                                if (e != null && !string.IsNullOrEmpty(e.CurrentRelPath)) entries.Add(e);
                            }
                        }
                    }
                }
                catch { }
            }
            RecoverInterruptedReorg(rootFolder);
            lock (sync)
            {
                bool dirty = false;
                if (Directory.Exists(rootFolder) && entries.RemoveAll(e => !File.Exists(FullPathOf(rootFolder, e))) > 0)
                    dirty = true;
                if (LibraryAuthorCanonicalizer.Apply(entries)) dirty = true;
                if (LibraryEditionResolver.AssignEditionTags(entries, rootFolder)) dirty = true;
                if (dirty) SaveLocked();
            }
        }

        public static List<LibraryEntry> Snapshot()
        {
            lock (sync) return entries.ToList();
        }

        public static LibraryEntry FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (sync) return entries.FirstOrDefault(e => e.Id == id);
        }

        public static LibraryEntry FindByRelPath(string relPath)
        {
            if (string.IsNullOrEmpty(relPath)) return null;
            lock (sync) return entries.FirstOrDefault(e => string.Equals(e.CurrentRelPath, relPath, StringComparison.OrdinalIgnoreCase));
        }

        public static string FullPathOf(string folder, LibraryEntry e)
        {
            return e == null || string.IsNullOrEmpty(e.CurrentRelPath) ? "" : Path.Combine(folder, e.CurrentRelPath);
        }

        public static string RelPathOf(string folder, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return "";
            string full = Path.GetFullPath(fullPath);
            if (string.IsNullOrWhiteSpace(folder)) return Path.GetFileName(full);
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full.Substring(root.Length);
            return Path.GetFileName(full);
        }

        /// <summary>
        /// Caută în bibliotecă o dublură EXACTĂ (aceeași dimensiune în octeți + același conținut SHA-256).
        /// Exemplare cu format diferit sau ediții cu dimensiuni diferite NU sunt considerate dubluri.
        /// </summary>
        public static LibraryEntry FindExactDuplicate(string folder, string candidatePath, long candidateSize, string precomputedSha = null)
        {
            if (candidateSize <= 0 || string.IsNullOrWhiteSpace(candidatePath)) return null;
            List<LibraryEntry> sizeMatches;
            lock (sync)
            {
                if (!loaded) Load(folder);
                sizeMatches = entries.Where(e =>
                {
                    if (e.FileSize == candidateSize) return true;
                    if (e.FileSize <= 0)
                    {
                        string f = FullPathOf(folder, e);
                        try
                        {
                            if (File.Exists(f))
                            {
                                e.FileSize = new FileInfo(f).Length;
                                return e.FileSize == candidateSize;
                            }
                        }
                        catch { }
                    }
                    return false;
                }).ToList();
            }
            if (sizeMatches.Count == 0) return null;

            string candSha = !string.IsNullOrEmpty(precomputedSha) ? precomputedSha : FileHasher.Sha256(candidatePath);
            if (string.IsNullOrEmpty(candSha)) return null;

            bool dirty = false;
            LibraryEntry hit = null;
            foreach (var e in sizeMatches)
            {
                string full = FullPathOf(folder, e);
                if (!File.Exists(full)) continue;
                if (string.IsNullOrEmpty(e.ContentHash))
                {
                    e.ContentHash = FileHasher.Sha256(full);
                    if (!string.IsNullOrEmpty(e.ContentHash)) dirty = true;
                }
                if (string.Equals(e.ContentHash, candSha, StringComparison.OrdinalIgnoreCase))
                {
                    hit = e;
                    break;
                }
            }
            if (dirty) Save();
            return hit;
        }

        public static string EnsureContentHash(string folder, LibraryEntry e)
        {
            if (e == null) return "";
            if (!string.IsNullOrEmpty(e.ContentHash)) return e.ContentHash;
            string full = FullPathOf(folder, e);
            if (!File.Exists(full)) return "";
            e.ContentHash = FileHasher.Sha256(full);
            return e.ContentHash;
        }

        static void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                var data = new Dictionary<string, object>
                {
                    { "version", 1 },
                    { "root", rootFolder },
                    { "entries", entries.Select(e => e.ToDict()).ToArray() }
                };
                string tmp = StorePath + ".tmp";
                File.WriteAllText(tmp, Json().Serialize(data), Encoding.UTF8);
                if (File.Exists(StorePath)) File.Replace(tmp, StorePath, BackupPath);
                else File.Move(tmp, StorePath);
            }
            catch { }
        }

        public static void Save()
        {
            lock (sync) SaveLocked();
        }

        public static void RemoveEntry(string id)
        {
            lock (sync)
            {
                entries.RemoveAll(e => e.Id == id);
                SaveLocked();
            }
        }

        public static LibraryEntry AddAndOrganize(string folder, LibraryEntry entry, string mode)
        {
            lock (sync)
            {
                if (!loaded) Load(folder);
                if (string.IsNullOrEmpty(entry.Id)) entry.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
                if (string.IsNullOrEmpty(entry.AddedAtUtc)) entry.AddedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(entry.OriginalRelPath)) entry.OriginalRelPath = entry.CurrentRelPath;
                if (string.IsNullOrEmpty(entry.Format))
                    entry.Format = Path.GetExtension(entry.CurrentRelPath).TrimStart('.').ToLowerInvariant();
                if (entry.FileSize <= 0)
                {
                    string full = FullPathOf(folder, entry);
                    try { if (File.Exists(full)) entry.FileSize = new FileInfo(full).Length; } catch { }
                }

                var existing = entries.FirstOrDefault(x => string.Equals(x.CurrentRelPath, entry.CurrentRelPath, StringComparison.OrdinalIgnoreCase));
                if (existing != null) return existing;

                entries.Add(entry);
                LibraryAuthorCanonicalizer.Apply(entries);
                var prevTags = entries.ToDictionary(x => x, x => x.EditionTag ?? "");
                LibraryEditionResolver.AssignEditionTags(entries, folder);
                if (!string.IsNullOrEmpty(mode) && mode != "none")
                {
                    OrganizeSingleLocked(folder, entry, mode);
                    // dacă o altă variantă/ediție a aceleiași cărți tocmai a primit etichetă de ediție, o actualizăm și pe ea
                    foreach (var sib in entries.ToList())
                    {
                        if (sib == entry) continue;
                        string oldTag;
                        if (prevTags.TryGetValue(sib, out oldTag) && oldTag != (sib.EditionTag ?? ""))
                        {
                            string sf = FullPathOf(folder, sib);
                            if (File.Exists(sf) && !IsFileLocked(sf))
                                OrganizeSingleLocked(folder, sib, mode);
                        }
                    }
                }
                SaveLocked();
                return entry;
            }
        }

        static void OrganizeSingleLocked(string folder, LibraryEntry entry, string mode)
        {
            string srcFull = FullPathOf(folder, entry);
            if (!File.Exists(srcFull)) return;
            string wantRel = LibraryOrganizer.ComputeRelPath(entry, mode, folder);
            string dstFull = UniqueTargetOnDisk(folder, wantRel, srcFull);
            if (string.Equals(srcFull, dstFull, StringComparison.Ordinal)) return;
            try
            {
                string dstDir = SafeDirName(dstFull);
                if (dstDir.Length > 0) Directory.CreateDirectory(dstDir);
                WatcherPaused = true;
                MoveFileSafe(srcFull, dstFull);
                entry.CurrentRelPath = RelPathOf(folder, dstFull);
                CleanupEmptyDirs(folder, SafeDirName(srcFull));
            }
            catch { }
            finally { WatcherPaused = false; }
        }

        public static void OrganizeSingle(string folder, LibraryEntry entry, string mode)
        {
            lock (sync)
            {
                if (entry == null) return;
                OrganizeSingleLocked(folder, entry, mode);
                SaveLocked();
            }
        }

        public static bool RenameEntryToSuggested(string folder, LibraryEntry entry, string mode, out string error)
        {
            error = "";
            lock (sync)
            {
                if (entry == null || string.IsNullOrEmpty(folder)) return false;
                string srcFull = FullPathOf(folder, entry);
                if (!File.Exists(srcFull)) { error = "Fișierul lipsește de pe disc."; return false; }
                if (IsFileLocked(srcFull)) { error = "Fișierul este deschis în alt program."; return false; }

                string beforeRel = entry.CurrentRelPath;
                if (!string.IsNullOrEmpty(mode) && mode != "none")
                {
                    OrganizeSingleLocked(folder, entry, mode);
                    SaveLocked();
                    return !string.Equals(beforeRel, entry.CurrentRelPath, StringComparison.OrdinalIgnoreCase);
                }

                string suggested = !string.IsNullOrWhiteSpace(entry.SuggestedFileName)
                    ? entry.SuggestedFileName
                    : MetadataDetector.FilenameFormatter.Format(entry.ToDetectedMetadata(folder), null);
                string ext = LibraryOrganizer.SafeExtension(entry);
                string dirRel = SafeDirName(entry.CurrentRelPath);
                string dirFull = string.IsNullOrEmpty(dirRel) ? Path.GetFullPath(folder) : Path.Combine(folder, dirRel);
                int rootLen = dirFull.Length + 1;
                int maxStem = Math.Max(24, 235 - rootLen - ext.Length);
                string stem = LibraryOrganizer.SafeSegment(Path.GetFileNameWithoutExtension(suggested), maxStem);
                string targetRel = string.IsNullOrEmpty(dirRel) ? (stem + ext) : Path.Combine(dirRel, stem + ext);
                string dstFull = UniqueTargetOnDisk(folder, targetRel, srcFull);
                if (string.Equals(srcFull, dstFull, StringComparison.Ordinal)) return false;
                try
                {
                    if (!string.IsNullOrEmpty(dirFull)) Directory.CreateDirectory(dirFull);
                    WatcherPaused = true;
                    MoveFileSafe(srcFull, dstFull);
                    entry.CurrentRelPath = RelPathOf(folder, dstFull);
                    SaveLocked();
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
                finally { WatcherPaused = false; }
            }
        }

        static string UniqueTargetOnDisk(string folder, string relPath, string currentFull)
        {
            string dst = Path.Combine(folder, relPath);
            if (string.Equals(dst, currentFull, StringComparison.OrdinalIgnoreCase)) return dst;
            if (!File.Exists(dst)) return dst;
            string dir = Path.GetDirectoryName(dst);
            string stem = Path.GetFileNameWithoutExtension(dst);
            string ext = Path.GetExtension(dst);
            for (int i = 2; i < 1000; i++)
            {
                string cand = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (string.Equals(cand, currentFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(cand)) return cand;
            }
            return Path.Combine(dir, stem + " " + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }

        static void MoveFileSafe(string src, string dst)
        {
            if (string.Equals(src, dst, StringComparison.Ordinal)) return;
            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            {
                string tmp = src + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".ren";
                File.Move(src, tmp);
                File.Move(tmp, dst);
                return;
            }
            File.Move(src, dst);
        }

        static bool IsFileLocked(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        class PlannedMove
        {
            public LibraryEntry Entry;
            public string SrcRel, DstRel, StagedRel;
        }

        /// <summary>
        /// Reorganizează sigur (în două faze cu staging temporar și jurnal) toate fișierele din bibliotecă după modul ales.
        /// Când mode == "none", restabilește fiecare fișier exact la OriginalRelPath și curăță folderele goale.
        /// </summary>
        public static bool NeedsReorganize(string folder, string mode)
        {
            if (string.IsNullOrEmpty(mode) || mode == "none" || string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return false;
            lock (sync)
            {
                if (!loaded) Load(folder);
                foreach (var e in entries)
                {
                    string full = FullPathOf(folder, e);
                    if (!File.Exists(full)) continue;
                    string want = LibraryOrganizer.ComputeRelPath(e, mode, folder);
                    if (!string.Equals(SafeDirName(e.CurrentRelPath), SafeDirName(want), StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (e.CurrentRelPath.IndexOf("[Carte] [Carte]", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    string curStem = Regex.Replace(Path.GetFileNameWithoutExtension(e.CurrentRelPath ?? ""), @"\s*\(\d+\)\s*$", "");
                    string wantStem = Path.GetFileNameWithoutExtension(want ?? "");
                    if (!string.Equals(curStem, wantStem, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public static bool ReapplyCanonicalAuthors(string folder, string mode, HashSet<string> busyFullPaths)
        {
            bool changed;
            lock (sync)
            {
                if (!loaded) Load(folder);
                changed = LibraryAuthorCanonicalizer.Apply(entries);
                if (LibraryEditionResolver.AssignEditionTags(entries, folder)) changed = true;
                if (changed) SaveLocked();
            }
            if ((changed || NeedsReorganize(folder, mode)) && !string.IsNullOrEmpty(mode) && mode != "none")
            {
                Reorganize(folder, mode, busyFullPaths);
                return true;
            }
            return changed;
        }

        public static ReorgReport Reorganize(string folder, string mode, HashSet<string> busyFullPaths)
        {
            var report = new ReorgReport();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return report;
            folder = Path.GetFullPath(folder);

            lock (sync)
            {
                if (!loaded) Load(folder);
                WatcherPaused = true;
                try
                {
                    var busy = new HashSet<string>(busyFullPaths ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
                    var trackedPaths = new HashSet<string>(entries.Select(e => e.CurrentRelPath), StringComparer.OrdinalIgnoreCase);
                    var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    // rezervăm fișierele care nu fac parte din bibliotecă (ca să nu suprascriem nimic)
                    foreach (var f in SafeEnumFiles(folder))
                    {
                        string rel = RelPathOf(folder, f);
                        if (rel.StartsWith("_reorg_tmp_", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!trackedPaths.Contains(rel)) reserved.Add(rel);
                    }

                    var activeEntries = new List<LibraryEntry>();
                    foreach (var e in entries)
                    {
                        string full = FullPathOf(folder, e);
                        if (!File.Exists(full)) continue;
                        if (busy.Contains(full)) { reserved.Add(e.CurrentRelPath); continue; }
                        if (IsFileLocked(full))
                        {
                            report.SkippedLocked.Add(Path.GetFileName(full));
                            reserved.Add(e.CurrentRelPath);
                            continue;
                        }
                        activeEntries.Add(e);
                    }

                    LibraryAuthorCanonicalizer.Apply(entries);
                    LibraryEditionResolver.AssignEditionTags(entries, folder);

                    // planificăm țintele unice
                    var planned = new List<PlannedMove>();
                    var targetSet = new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase);
                    foreach (var e in activeEntries)
                    {
                        string want = mode == "none"
                            ? (string.IsNullOrEmpty(e.OriginalRelPath) ? e.CurrentRelPath : e.OriginalRelPath)
                            : LibraryOrganizer.ComputeRelPath(e, mode, folder);

                        string finalRel = AllocateUniqueRel(want, targetSet);
                        targetSet.Add(finalRel);

                        if (string.Equals(e.CurrentRelPath, finalRel, StringComparison.Ordinal))
                        {
                            report.UnchangedCount++;
                            continue;
                        }
                        planned.Add(new PlannedMove { Entry = e, SrcRel = e.CurrentRelPath, DstRel = finalRel });
                    }

                    if (planned.Count == 0)
                    {
                        CleanupAllEmptyDirs(folder);
                        SaveLocked();
                        return report;
                    }

                    var srcAll = new HashSet<string>(planned.Select(m => m.SrcRel), StringComparer.OrdinalIgnoreCase);
                    string tmpDirName = "_reorg_tmp_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    string tmpDirFull = Path.Combine(folder, tmpDirName);
                    bool tmpCreated = false;

                    // faza 1: mutăm în zona temporară orice fișier a cărui țintă (sau destinația altuia) se suprapune cu un fișier existent
                    foreach (var m in planned)
                    {
                        if (srcAll.Contains(m.DstRel) || planned.Any(o => o != m && string.Equals(o.DstRel, m.SrcRel, StringComparison.OrdinalIgnoreCase)))
                        {
                            if (!tmpCreated) { Directory.CreateDirectory(tmpDirFull); tmpCreated = true; }
                            m.StagedRel = Path.Combine(tmpDirName, m.Entry.Id + Path.GetExtension(m.SrcRel));
                        }
                    }

                    WriteJournal(planned);

                    foreach (var m in planned)
                    {
                        if (m.StagedRel == null) continue;
                        string src = Path.Combine(folder, m.SrcRel);
                        string stg = Path.Combine(folder, m.StagedRel);
                        File.Move(src, stg);
                        m.Entry.CurrentRelPath = m.StagedRel;
                    }
                    SaveLocked();

                    // faza 2: mutăm fiecare fișier la destinația finală
                    foreach (var m in planned)
                    {
                        string from = Path.Combine(folder, m.StagedRel ?? m.SrcRel);
                        string to = Path.Combine(folder, m.DstRel);
                        try
                        {
                            string toDir = SafeDirName(to);
                            if (toDir.Length > 0) Directory.CreateDirectory(toDir);
                            MoveFileSafe(from, to);
                            m.Entry.CurrentRelPath = m.DstRel;
                            report.MovedCount++;
                        }
                        catch (Exception ex)
                        {
                            report.Errors.Add(Path.GetFileName(from) + ": " + ex.Message);
                        }
                    }

                    SaveLocked();
                    TryDeleteJournal();
                    if (tmpCreated) TryDeleteEmptyDirTree(tmpDirFull);
                    CleanupAllEmptyDirs(folder);
                }
                finally { WatcherPaused = false; }
            }
            return report;
        }

        static string AllocateUniqueRel(string rel, HashSet<string> used)
        {
            if (!used.Contains(rel)) return rel;
            string dir = SafeDirName(rel);
            string stem = Path.GetFileNameWithoutExtension(rel ?? "");
            string ext = Path.GetExtension(rel ?? "");
            for (int i = 2; i < 1000; i++)
            {
                string cand = dir.Length > 0 ? Path.Combine(dir, stem + " (" + i + ")" + ext) : (stem + " (" + i + ")" + ext);
                if (!used.Contains(cand)) return cand;
            }
            string uniq = stem + " " + Guid.NewGuid().ToString("N").Substring(0, 6) + ext;
            return dir.Length > 0 ? Path.Combine(dir, uniq) : uniq;
        }

        static void WriteJournal(List<PlannedMove> planned)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                var arr = planned.Select(m => new Dictionary<string, object>
                {
                    { "id", m.Entry.Id }, { "src", m.SrcRel }, { "stg", m.StagedRel ?? "" }, { "dst", m.DstRel }
                }).ToArray();
                File.WriteAllText(JournalPath, Json().Serialize(new Dictionary<string, object> { { "moves", arr } }), Encoding.UTF8);
            }
            catch { }
        }

        static void TryDeleteJournal()
        {
            try { if (File.Exists(JournalPath)) File.Delete(JournalPath); } catch { }
        }

        static void RecoverInterruptedReorg(string folder)
        {
            if (!File.Exists(JournalPath) || !Directory.Exists(folder)) return;
            lock (sync)
            {
                try
                {
                    var doc = Json().DeserializeObject(File.ReadAllText(JournalPath, Encoding.UTF8)) as Dictionary<string, object>;
                    foreach (var m in J.Objs(doc, "moves"))
                    {
                        string id = J.Str(m, "id"), stg = J.Str(m, "stg"), dst = J.Str(m, "dst");
                        if (stg.Length == 0 || dst.Length == 0) continue;
                        string stgFull = Path.Combine(folder, stg);
                        string dstFull = Path.Combine(folder, dst);
                        if (File.Exists(stgFull) && !File.Exists(dstFull))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(dstFull));
                            File.Move(stgFull, dstFull);
                            var e = entries.FirstOrDefault(x => x.Id == id);
                            if (e != null) e.CurrentRelPath = dst;
                        }
                    }
                    SaveLocked();
                }
                catch { }
                TryDeleteJournal();
                foreach (var d in Directory.GetDirectories(folder, "_reorg_tmp_*")) TryDeleteEmptyDirTree(d);
            }
        }

        public static List<LibraryEntry> ScanForManualFiles(string folder, HashSet<string> busyFullPaths, string activeMode)
        {
            var added = new List<LibraryEntry>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return added;
            folder = Path.GetFullPath(folder);
            var busy = new HashSet<string>(busyFullPaths ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);

            List<string> candidates = new List<string>();
            lock (sync)
            {
                if (!loaded) Load(folder);
                // eliminăm intrările ale căror fișiere au fost șterse de utilizator
                entries.RemoveAll(e => !File.Exists(FullPathOf(folder, e)));
                var known = new HashSet<string>(entries.Select(e => e.CurrentRelPath), StringComparer.OrdinalIgnoreCase);
                foreach (var f in SafeEnumFiles(folder))
                {
                    string rel = RelPathOf(folder, f);
                    if (rel.StartsWith("_reorg_tmp_", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".part" || ext == ".tmp" || ext == ".crdownload" || ext == ".opdownload" || ext == ".download") continue;
                    if (!BookMetadataReader.IsSupported(f)) continue;
                    if (busy.Contains(f)) continue;
                    if (known.Contains(rel)) continue;
                    candidates.Add(f);
                }
            }

            foreach (var f in candidates)
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (!fi.Exists || fi.Length < 512) continue;
                    if (IsFileLocked(f)) continue;
                    var buf = new byte[4096];
                    int n;
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = fs.Read(buf, 0, buf.Length);
                    string sniff = FileSafety.Sniff(buf, n);
                    if (sniff == "exe" || sniff == "script" || sniff == "html") continue;

                    var meta = BookMetadataReader.Extract(f);
                    string rel = RelPathOf(folder, f);
                    if (meta.Authors.Count == 0)
                    {
                        string folderAuth = BookMetadataReader.RecoverAuthorFromRelPath(rel, ref meta.IsArticle);
                        if (!string.IsNullOrEmpty(folderAuth)) meta.Authors = new List<string> { folderAuth };
                    }
                    var entry = new LibraryEntry
                    {
                        Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                        CurrentRelPath = rel,
                        OriginalRelPath = rel,
                        Origin = "manual",
                        Source = "Manual",
                        IsArticle = meta.IsArticle,
                        Title = meta.Title,
                        Authors = meta.Authors,
                        Year = meta.Year,
                        Venue = meta.Venue,
                        Language = meta.Language,
                        Format = Path.GetExtension(f).TrimStart('.').ToLowerInvariant(),
                        Doi = meta.Doi,
                        Isbn = meta.Isbn,
                        FileSize = fi.Length,
                        PageCount = meta.PageCount,
                        AddedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    };
                    var saved = AddAndOrganize(folder, entry, activeMode);
                    if (saved == entry) added.Add(entry);
                }
                catch { }
            }
            if (added.Count > 0) Save();
            return added;
        }

        static IEnumerable<string> SafeEnumFiles(string folder)
        {
            var stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] files = null;
                try { files = Directory.GetFiles(dir); } catch { }
                if (files != null) foreach (var f in files) yield return f;
                string[] subs = null;
                try { subs = Directory.GetDirectories(dir); } catch { }
                if (subs != null) foreach (var s in subs) stack.Push(s);
            }
        }

        static void CleanupEmptyDirs(string root, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            while (!string.IsNullOrEmpty(dir))
            {
                string cur = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(cur, rootFull, StringComparison.OrdinalIgnoreCase)) break;
                if (!cur.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) break;
                try
                {
                    if (Directory.Exists(cur) && Directory.GetFiles(cur).Length == 0 && Directory.GetDirectories(cur).Length == 0)
                        Directory.Delete(cur);
                    else break;
                }
                catch { break; }
                dir = Path.GetDirectoryName(cur);
            }
        }

        static void CleanupAllEmptyDirs(string root)
        {
            try
            {
                var dirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                    .OrderByDescending(d => d.Length).ToList();
                foreach (var d in dirs)
                {
                    try
                    {
                        if (Directory.Exists(d) && Directory.GetFiles(d).Length == 0 && Directory.GetDirectories(d).Length == 0)
                            Directory.Delete(d);
                    }
                    catch { }
                }
            }
            catch { }
        }

        static void TryDeleteEmptyDirTree(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                CleanupAllEmptyDirs(dir);
                if (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 0) Directory.Delete(dir);
            }
            catch { }
        }
    }

    /// <summary>Supraveghează folderul de descărcări al aplicației pentru fișiere adăugate manual din Explorer.</summary>
    public sealed class LibraryFolderWatcher : IDisposable
    {
        FileSystemWatcher watcher;
        System.Threading.Timer debounce;
        string folder = "";
        Func<HashSet<string>> getBusy;
        Func<string> getMode;
        Action<List<LibraryEntry>> onAdded;

        public void Start(string watchFolder, Func<HashSet<string>> busyPaths, Func<string> activeMode, Action<List<LibraryEntry>> addedCallback)
        {
            Stop();
            folder = watchFolder ?? "";
            getBusy = busyPaths;
            getMode = activeMode;
            onAdded = addedCallback;
            if (folder.Length == 0) return;
            try
            {
                Directory.CreateDirectory(folder);
                debounce = new System.Threading.Timer(_ => RunScan(), null, Timeout.Infinite, Timeout.Infinite);
                watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
                FileSystemEventHandler onEv = (s, e) => Trigger();
                RenamedEventHandler onRen = (s, e) => Trigger();
                watcher.Created += onEv;
                watcher.Changed += onEv;
                watcher.Renamed += onRen;
                watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        void Trigger()
        {
            if (LibraryStore.WatcherPaused) return;
            var t = debounce;
            if (t != null) try { t.Change(2000, Timeout.Infinite); } catch { }
        }

        public void RunScan()
        {
            if (LibraryStore.WatcherPaused || string.IsNullOrEmpty(folder)) return;
            try
            {
                var busy = getBusy != null ? getBusy() : new HashSet<string>();
                string mode = getMode != null ? getMode() : "none";
                var added = LibraryStore.ScanForManualFiles(folder, busy, mode);
                if (added.Count > 0 && onAdded != null) onAdded(added);
            }
            catch { }
        }

        public void Stop()
        {
            if (watcher != null) { try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { } watcher = null; }
            if (debounce != null) { try { debounce.Dispose(); } catch { } debounce = null; }
        }

        public void Dispose() { Stop(); }
    }
}
