using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MetadataDetector
{
    public enum PageRole
    {
        Unknown = 0,
        Blank = 1,
        Cover = 2,
        HalfTitle = 3,
        TitlePage = 4,
        CopyrightCip = 5,
        Toc = 6,
        ArticleFirst = 7,
        BodyProse = 8
    }

    public enum OcrMode
    {
        Auto = 0,
        Always = 1,
        Off = 2
    }

    public sealed class TextLine
    {
        public string Text = "";
        public double X;
        public double Y;
        public double Width;
        public double Height;
        public double PageWidth;
        public double PageHeight;
        public double YRatio;
        public double XCenterRatio;
        public bool Centered;
        public bool Heading;
        public bool FromOcr;
    }

    public sealed class PageSample
    {
        public int PageIndex;        // 0-based physical page index
        public int SubPage;          // 0 = full page, 1 = left half of 2-up spread, 2 = right half
        public bool IsBackMatter;
        public int PageWidth;
        public int PageHeight;
        public PageRole Role = PageRole.Unknown;
        public string RoleReason = "";
        public readonly List<TextLine> Lines = new List<TextLine>();
    }

    public sealed class EmbeddedMeta
    {
        public string Title = "";
        public readonly List<string> Authors = new List<string>();
        public int? Year;
        public string Publisher = "";
        public string City = "";
        public string Edition = "";
        public string Series = "";
        public string Subject = "";
        public string Isbn = "";
        public string Doi = "";
        public string Language = "";
        public int PageCount;
        public string Source = "";
        public string CreationTool = "";
        public bool TitleLooksJunk;
        public bool AuthorLooksJunk;
    }

    public sealed class DocumentExtract
    {
        public string FilePath = "";
        public string FileName = "";
        public string Extension = "";
        public long FileSize;
        public string FileDate = "";
        /// <summary>Numele cu care a fost descărcat fișierul și adresa lui, dacă le știm (folosite doar la documentele JSTOR).</summary>
        public string OriginalFileName = "";
        public string SourceUrl = "";
        public int ExactPageCount;
        public string PageCountSource = "";
        public int PageCountConfidence;
        public readonly List<EmbeddedMeta> Embedded = new List<EmbeddedMeta>();
        public readonly List<PageSample> Pages = new List<PageSample>();
        public bool UsedOcr;
        public string OcrLanguage = "";
        public long ElapsedMs;
        public readonly List<string> Diagnostics = new List<string>();
    }

    public sealed class OnlineBookHit
    {
        public string Source = "";      // Crossref | OpenLibrary | GoogleBooks
        public string QueryKind = "";   // doi | isbn | title_author
        public string Title = "";
        public string Subtitle = "";
        public readonly List<string> Authors = new List<string>();
        public int? Year;
        public string Publisher = "";
        public string City = "";
        public string Language = "";
        public string Edition = "";
        public string Volume = "";
        public string Series = "";
        public string Issn = "";
        public string Isbn = "";
        public string Doi = "";
        public readonly List<string> Subjects = new List<string>();
        public int PageCount;
        public bool IsArticle;
        public double VerifyScore;
        public bool VerifiedAgainstDoc;
        public string VerifyReason = "";
    }

    public sealed class DetectedMetadata
    {
        public string FilePath = "";
        public string FileName = "";
        public string Extension = "";

        public string Title = "";
        public string Subtitle = "";
        public readonly List<string> Authors = new List<string>();
        public readonly List<string> Translators = new List<string>();
        public readonly List<string> Editors = new List<string>();
        public int? Year;
        public int? OriginalYear;
        public int PageCount;
        public string Publisher = "";
        public string City = "";
        public string Edition = "";
        public string Volume = "";
        public string Series = "";
        public string Isbn = "";
        public string Doi = "";
        public string Issn = "";
        public string Cdu = "";
        public readonly List<string> Subjects = new List<string>();
        public string Language = "";
        public string DocumentType = "Carte";
        public bool IsArticle;
        public long FileSizeBytes;
        public string FileDate = "";

        public int TitleConfidence;
        public string TitleSource = "";
        public int AuthorConfidence;
        public string AuthorSource = "";
        public int YearConfidence;
        public string YearSource = "";
        public int PageCountConfidence;
        public string PageCountSource = "";

        public string OverallConfidence = "NeedsReview"; // High | Medium | Low | NeedsReview
        public string SuggestedFileName = "";

        public bool UsedOcr;
        public bool UsedOnline;
        public long ElapsedMs;
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Trace = new List<string>();
        public readonly List<string> ExtractedPagesSummary = new List<string>();

        public string AuthorsText
        {
            get { return Authors == null || Authors.Count == 0 ? "" : string.Join(", ", Authors); }
        }

        public string TranslatorsText
        {
            get { return Translators == null || Translators.Count == 0 ? "" : string.Join(", ", Translators); }
        }

        public string EditorsText
        {
            get { return Editors == null || Editors.Count == 0 ? "" : string.Join(", ", Editors); }
        }

        public string SubjectsText
        {
            get { return Subjects == null || Subjects.Count == 0 ? "" : string.Join("; ", Subjects); }
        }

        public double FileSizeMB
        {
            get { return Math.Round(FileSizeBytes / (1024.0 * 1024.0), 2); }
        }
    }

    public static class FilenameFormatter
    {
        public static string Format(DetectedMetadata m, string template)
        {
            if (m == null) return "";
            string ext = string.IsNullOrEmpty(m.Extension) ? ".pdf" : m.Extension;
            if (!ext.StartsWith(".", StringComparison.Ordinal)) ext = "." + ext;

            string author = m.Authors != null && m.Authors.Count > 0 ? string.Join(", ", m.Authors) : "";
            string title = !string.IsNullOrWhiteSpace(m.Title)
                ? m.Title.Trim()
                : CleanFallbackStem(Path.GetFileNameWithoutExtension(m.FileName ?? "Document"));

            var metaParts = new List<string>();
            if (m.Year.HasValue && m.Year.Value >= 1450 && m.Year.Value <= 2035)
                metaParts.Add(m.Year.Value.ToString(CultureInfo.InvariantCulture));
            if (m.PageCount > 0)
                metaParts.Add(m.PageCount.ToString(CultureInfo.InvariantCulture) + " pag.");

            string suffix = metaParts.Count > 0 ? " (" + string.Join(", ", metaParts) + ")" : "";
            string core;
            if (!string.IsNullOrWhiteSpace(template))
            {
                core = template
                    .Replace("{author}", author)
                    .Replace("{title}", title)
                    .Replace("{year}", m.Year.HasValue ? m.Year.Value.ToString(CultureInfo.InvariantCulture) : "")
                    .Replace("{pages}", m.PageCount > 0 ? m.PageCount.ToString(CultureInfo.InvariantCulture) + " pag." : "");
                core = Regex.Replace(core, @"\(\s*,?\s*\)", "");
                core = Regex.Replace(core, @"\s{2,}", " ").Trim(' ', '-', '—', ',');
            }
            else
            {
                core = string.IsNullOrWhiteSpace(author)
                    ? (title + suffix)
                    : (author + " - " + title + suffix);
            }

            string clean = SanitizeStem(core, ext, 180);
            return clean + ext;
        }

        static string CleanFallbackStem(string s)
        {
            string t = Regex.Replace(s ?? "", @"[_\s]+", " ").Trim();
            return t.Length == 0 ? "Document" : t;
        }

        public static string SanitizeStem(string name, string ext, int maxTotalStem)
        {
            if (string.IsNullOrWhiteSpace(name)) name = "Document";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                if (c == ':' || c == '/' || c == '\\') sb.Append(" - ");
                else if (invalid.Contains(c)) sb.Append(' ');
                else sb.Append(c);
            }
            string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            int maxLen = Math.Max(20, maxTotalStem - (ext != null ? ext.Length : 4));
            if (s.Length > maxLen)
            {
                // Păstrăm paranteza finală (An, N pag.) dacă încape
                int pIdx = s.LastIndexOf(" (", StringComparison.Ordinal);
                if (pIdx > 24 && s.EndsWith(")", StringComparison.Ordinal) && s.Length - pIdx <= 28)
                {
                    string tail = s.Substring(pIdx);
                    int headMax = Math.Max(16, maxLen - tail.Length);
                    s = s.Substring(0, headMax).Trim().TrimEnd('-', ',', ' ', '.') + tail;
                }
                else
                {
                    s = s.Substring(0, maxLen).Trim().TrimEnd('-', ',', ' ', '.');
                }
            }
            return s.Length == 0 ? "Document" : s;
        }
    }

    public static class TextUtil
    {
        static readonly HashSet<string> RoSmallWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "si", "sau", "ori", "in", "la", "cu", "de", "din", "pe", "sub", "spre", "pentru", "despre",
            "prin", "dupa", "catre", "fara", "a", "al", "ale", "ai", "lui", "ei", "lor", "un", "o", "unei", "unui",
            "the", "and", "or", "of", "in", "on", "at", "to", "for", "with", "by", "from", "into", "as", "an"
        };

        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // Normalizare cedilă -> virgulă pentru ș/ț plus diacritice NFD
            string decomp = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomp.Length);
            for (int i = 0; i < decomp.Length; i++)
            {
                char c = decomp[i];
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        }

        public static string FixRomanianCedilla(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\u015F', '\u0219').Replace('\u015E', '\u0218')
                    .Replace('\u0163', '\u021B').Replace('\u0162', '\u021A');
        }

        public static string CollapseWs(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Regex.Replace(FixRomanianCedilla(s), @"\s+", " ").Trim();
        }

        public static List<string> ContentWords(string s)
        {
            string f = Fold(s);
            var res = new List<string>();
            foreach (Match m in Regex.Matches(f, @"[a-z0-9]{2,}"))
            {
                string w = m.Value;
                if (w.Length <= 2 && RoSmallWords.Contains(w)) continue;
                res.Add(w);
            }
            return res;
        }

        public static string NormalizeHeadingCase(string t)
        {
            string s = CollapseWs(t);
            if (s.Length == 0) return "";
            s = Regex.Replace(s, @"\s+:\s+", ": ");
            s = Regex.Replace(s, @"\s+;\s+", "; ");
            s = Regex.Replace(s, @"(?<=\p{L}\s)Ia(?=\s+\p{L})", "la");
            bool hasLetters = Regex.IsMatch(s, @"\p{L}");
            if (!hasLetters) return s;
            // Convertim doar dacă textul e aproape integral majuscule
            int upper = 0, lower = 0;
            foreach (char c in s)
            {
                if (char.IsUpper(c)) upper++;
                else if (char.IsLower(c)) lower++;
            }
            if (lower > 0 && upper < lower * 2) return s;
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            var words = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (Regex.IsMatch(w, @"^[IVXLC]{1,7}[\.,:;]?$")) continue;
                if (Regex.IsMatch(w, @"^(?:UNESCO|NATO|UE|SUA|BNR|ISBN|ISSN|PSB|CIP|SSR|UAIC)$", RegexOptions.IgnoreCase))
                {
                    words[i] = w.ToUpperInvariant();
                    continue;
                }
                string low = w.ToLower(ro);
                if (i == 0 || (i > 0 && words[i - 1].EndsWith(":")))
                    words[i] = CapitalizeFirst(low, ro);
                else if (!RoSmallWords.Contains(Fold(low.Trim(',', '.', ';', ':'))) && low.Length >= 1)
                    words[i] = i == 0 ? CapitalizeFirst(low, ro) : low;
                else
                    words[i] = low;
            }
            return string.Join(" ", words);
        }

        static string CapitalizeFirst(string w, CultureInfo ci)
        {
            if (string.IsNullOrEmpty(w)) return w;
            int idx = 0;
            while (idx < w.Length && !char.IsLetter(w[idx])) idx++;
            if (idx >= w.Length) return w;
            return w.Substring(0, idx) + char.ToUpper(w[idx], ci) + w.Substring(idx + 1);
        }

        public static string NormalizeAuthorCase(string a)
        {
            string t = CollapseWs(a).Trim(' ', ',', '.', ';', ':', '-', '–', '—');
            if (t.Length == 0) return "";
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            var parts = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string w = parts[i];
                if (Regex.IsMatch(w, @"^(?:[A-Za-z]\.){1,3}$"))
                {
                    parts[i] = w.ToUpperInvariant();
                    continue;
                }
                string f = Fold(w);
                if (Regex.IsMatch(f, @"^(?:de|la|von|van|der|den|del|di|da|du|des|le)$") && i > 0)
                {
                    parts[i] = w.ToLowerInvariant();
                    continue;
                }
                bool allUpOrLow = w == w.ToUpperInvariant() || w == w.ToLowerInvariant();
                if (allUpOrLow)
                {
                    // Gestionează și cratima: POPESCU-NEGRU -> Popescu-Negru
                    var subs = w.Split('-');
                    for (int k = 0; k < subs.Length; k++)
                        subs[k] = CapitalizeFirst(subs[k].ToLower(ro), ro);
                    parts[i] = string.Join("-", subs);
                }
            }
            return string.Join(" ", parts);
        }

        public static bool IsValidIsbn13(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 13) return false;
            if (!s.StartsWith("978") && !s.StartsWith("979")) return false;
            int sum = 0;
            for (int i = 0; i < 12; i++)
            {
                if (!char.IsDigit(s[i])) return false;
                sum += (s[i] - '0') * (i % 2 == 0 ? 1 : 3);
            }
            int chk = (10 - (sum % 10)) % 10;
            return s[12] == (char)('0' + chk);
        }

        public static bool IsValidIsbn10(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 10) return false;
            int sum = 0;
            for (int i = 0; i < 9; i++)
            {
                if (!char.IsDigit(s[i])) return false;
                sum += (s[i] - '0') * (10 - i);
            }
            int last = s[9] == 'X' || s[9] == 'x' ? 10 : (char.IsDigit(s[9]) ? s[9] - '0' : -1);
            if (last < 0) return false;
            return (sum + last) % 11 == 0;
        }
    }

    public static class JsonUtil
    {
        static JavaScriptSerializer MakeSer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        }

        public static Dictionary<string, object> ParseObj(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return MakeSer().DeserializeObject(json) as Dictionary<string, object>; }
            catch { return null; }
        }

        public static string Serialize(object o)
        {
            return MakeSer().Serialize(o);
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            return v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        }

        public static int Int(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            int n;
            if (v is int) return (int)v;
            if (int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out n)) return n;
            return 0;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static List<Dictionary<string, object>> Objs(Dictionary<string, object> d, string key)
        {
            var list = new List<Dictionary<string, object>>();
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return list;
            var arr = v as IEnumerable;
            if (arr == null || v is string) return list;
            foreach (var item in arr)
            {
                var sub = item as Dictionary<string, object>;
                if (sub != null) list.Add(sub);
            }
            return list;
        }

        public static List<string> Strs(Dictionary<string, object> d, string key)
        {
            var list = new List<string>();
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return list;
            if (v is string)
            {
                string s = ((string)v).Trim();
                if (s.Length > 0) list.Add(s);
                return list;
            }
            var arr = v as IEnumerable;
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    if (item == null) continue;
                    string s = Convert.ToString(item, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
                }
            }
            return list;
        }
    }
}
