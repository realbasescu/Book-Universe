using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BookDownloader
{
    /// <summary>
    /// Relevanța rezultatelor, aceeași în aplicația pentru Windows și în cea pentru Android (Relevance.kt):
    /// un rezultat rămâne doar dacă are cuvintele căutate în câmpul ales (titlu, autor, editură…), autorii se
    /// potrivesc cu prenume sau cu inițiala prenumelui, aceeași carte venită din mai multe surse devine un singur
    /// rând cu variante, iar fișierele care sunt doar fragmente de previzualizare se recunosc.
    /// </summary>
    public static class Relevance
    {
        // cuvinte de legătură care nu trebuie să existe neapărat în titlu
        static readonly HashSet<string> Stop = new HashSet<string>
        {
            "a", "an", "the", "of", "and", "or", "in", "on", "to", "for", "with", "by", "at", "from",
            "de", "la", "si", "din", "cu", "pe", "un", "o", "al", "ale", "ai", "lui", "despre", "pentru", "sau", "prin", "ca", "ce",
            "le", "les", "des", "du", "et", "en", "une", "der", "die", "das", "und", "von", "zu", "im", "il", "lo", "gli", "di", "e",
            "del", "della", "el", "los", "las", "y", "van", "vol"
        };

        public static string Fold(string s)
        {
            string f = StoreSearch.Fold(s ?? "");
            return f.Replace('œ', 'o').Replace('đ', 'd').Replace('ı', 'i');
        }

        public static List<string> Words(string s)
        {
            return Regex.Split(Fold(s), @"[^a-z0-9]+").Where(w => w.Length > 0).ToList();
        }

        /// <summary>Cuvintele care trebuie găsite: fără cuvintele de legătură (dacă rămâne ceva) și fără litere izolate.</summary>
        public static List<string> Required(string q)
        {
            var w = Words(q).Where(x => x.Length > 1 || char.IsDigit(x[0])).Distinct().ToList();
            var strong = w.Where(x => !Stop.Contains(x)).ToList();
            return strong.Count > 0 ? strong : w;
        }

        /// <summary>Același cuvânt, cu altă terminație: „fericită” ~ „fericirea”, „moartea” ~ „moarte”, „Leibniz” ~ „Leibnizian”.</summary>
        public static bool WordMatch(string t, string w)
        {
            if (t == w) return true;
            if (char.IsDigit(t[0]) || char.IsDigit(w[0])) return false;
            int max = Math.Max(t.Length, w.Length), min = Math.Min(t.Length, w.Length);
            if (min < 4) return false;
            int cp = 0;
            while (cp < min && t[cp] == w[cp]) cp++;
            return cp >= Math.Max(4, max - 3);
        }

        static bool AllIn(List<string> req, List<string> words)
        {
            if (req.Count == 0) return false;
            foreach (var t in req) if (!words.Any(w => WordMatch(t, w))) return false;
            return true;
        }

        /// <summary>Titlul fără subtitlu („Moartea fericită: roman” → „Moartea fericită”).</summary>
        public static string MainTitle(string t)
        {
            t = t ?? "";
            var m = Regex.Match(t, @"^(.+?)(?:\s*[:;—–]\s|\s+-\s|\s*\(|\s*\[|\s*/\s)");
            return (m.Success && m.Groups[1].Value.Trim().Length >= 2 ? m.Groups[1].Value : t).Trim();
        }

        /// <summary>3 = titlul este exact cel căutat; 2 = îl conține ca expresie; 1 = are toate cuvintele; 0 = nu se potrivește.</summary>
        public static int TitleScore(string title, string q)
        {
            string fq = string.Join(" ", Words(q));
            if (fq.Length == 0) return 0;
            string ft = string.Join(" ", Words(title)), fm = string.Join(" ", Words(MainTitle(title)));
            if (ft == fq || fm == fq) return 3;
            if ((" " + ft + " ").Contains(" " + fq + " ")) return 2;
            return AllIn(Required(q), Words(title)) ? 1 : 0;
        }

        /// <summary>
        /// Un nume de autor se potrivește cu căutarea dacă are toate cuvintele ei: „Oana Șerban” găsește „Șerban, Oana”,
        /// „Oana-Maria Șerban” și „O. Șerban” (inițiala prenumelui), nu și „Octavian Șerban”; „Șerban” găsește toți Șerbanii.
        /// 2 = toate cuvintele întregi; 1 = un prenume doar prin inițială; 0 = nu se potrivește.
        /// </summary>
        public static int AuthorMatch(string name, string q)
        {
            var all = Words(q);
            var qw = all.Where(x => x.Length == 1 || !Stop.Contains(x)).ToList();
            if (qw.Count == 0) qw = all;
            var aw = Words(name);
            if (qw.Count == 0 || aw.Count == 0) return 0;
            bool full = false, viaInitial = false;
            foreach (var t in qw)
            {
                if (t.Length == 1)
                {
                    // inițială în căutare („O. Șerban”): orice prenume cu aceeași literă
                    if (!aw.Any(w => w[0] == t[0])) return 0;
                    viaInitial = true;
                    continue;
                }
                if (aw.Any(w => w == t || (w.Length >= 5 && t.Length >= 5 && WordMatch(t, w) && Math.Abs(w.Length - t.Length) <= 2))) { full = true; continue; }
                // inițiala prenumelui în numele autorului („O. Șerban” când se caută „Oana Șerban”)
                if (aw.Any(w => w.Length == 1 && w[0] == t[0])) { viaInitial = true; continue; }
                return 0;
            }
            if (!full) return 0;
            return viaInitial ? 1 : 2;
        }

        public static int AuthorsScore(IEnumerable<string> authors, string q)
        {
            int best = 0;
            foreach (var a in authors ?? Enumerable.Empty<string>()) best = Math.Max(best, AuthorMatch(a, q));
            return best;
        }

        /// <summary>Cât de bine se potrivește o carte cu căutarea în câmpul ales (t, a, s, y, p, i sau „q”/mai multe = oriunde).</summary>
        public static int BookScore(Book b, string q, string field)
        {
            switch (field)
            {
                case "t": return TitleScore(b.Title, q);
                case "a": return AuthorsScore(b.Authors, q) > 0 ? 1 + AuthorsScore(b.Authors, q) : 0;
                case "p":
                    if (string.IsNullOrEmpty(b.Publisher)) return 1;   // sursa nu spune editura: nu pot judeca
                    return AllIn(Required(q), Words(b.Publisher)) ? 2 : 0;
                case "i":
                {
                    string d = Regex.Replace(q, @"[^0-9Xx]", "").ToUpperInvariant(), bi = Regex.Replace(b.Isbn ?? "", @"[^0-9Xx;,]", "").ToUpperInvariant();
                    return bi.Length == 0 || bi.Contains(d) || Isbn10To13(d).Length > 0 && bi.Contains(Isbn10To13(d)) ? 2 : 1;
                }
                case "y": return b.Year.HasValue && q.Trim() == b.Year.Value.ToString() ? 2 : (b.Year.HasValue ? 0 : 1);
                case "s": return 1;   // seria nu vine de la toate sursele: rămâne ordinea sursei
                default:
                {
                    int ts = TitleScore(b.Title, q);
                    if (ts >= 2) return ts + 1;
                    var words = Words(b.Title + " " + string.Join(" ", b.Authors) + " " + b.Publisher + " " + (b.Year.HasValue ? b.Year.Value.ToString() : "") + " " + b.Isbn);
                    return AllIn(Required(q), words) ? 1 : 0;
                }
            }
        }

        static string Isbn10To13(string d)
        {
            if (d.Length != 10) return "";
            string s = "978" + d.Substring(0, 9);
            int sum = 0;
            for (int i = 0; i < 12; i++) sum += (s[i] - '0') * (i % 2 == 0 ? 1 : 3);
            return s + ((10 - sum % 10) % 10);
        }

        /// <summary>Alternare între surse (primele rezultate ale fiecăreia sus); același fișier (sursă și id, sau MD5) o singură dată.</summary>
        public static List<Book> Interleave(IList<List<Book>> lists)
        {
            var res = new List<Book>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
            for (int i = 0; i < longest; i++)
                foreach (var l in lists)
                {
                    if (i >= l.Count) continue;
                    var b = l[i];
                    if (seen.Add(b.HasMd5 ? "md5:" + b.Id : b.Source + "|" + b.Id)) res.Add(b);
                }
            return res;
        }

        /// <summary>
        /// Articolele, după modul căutării: 1 = titlu (toate cuvintele în titlu, titlul exact sus), 2 = autor (un autor cu numele
        /// căutat, cu prenume sau inițială), 0 = temă (neschimbat: filtrul temei îl face TopicFilter).
        /// </summary>
        public static List<Article> RankArticles(List<Article> list, string q, int mode)
        {
            if (mode != 1 && mode != 2) return list;
            return list.Select((a, i) => new { a, i, s = mode == 1 ? TitleScore(a.Title, q) : AuthorsScore(a.Authors, q) })
                       .Where(x => x.s > 0).OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.a).ToList();
        }

        public static int AccessTier(string access)
        {
            switch (access)
            {
                case BookAccess.File: return 0;
                case BookAccess.Free: return 1;
                case BookAccess.Borrow: return 2;
                case BookAccess.Page: return 3;
                case BookAccess.Catalog: return 4;
                default: return 5;   // previzualizare
            }
        }

        /// <summary>
        /// Căutarea precisă: rămân doar rezultatele care se potrivesc cu câmpul ales, cele mai potrivite sus
        /// (titlul exact, apoi expresia, apoi toate cuvintele), iar la potrivire egală întâi cele descărcabile.
        /// </summary>
        public static List<Book> Rank(List<Book> books, string q, string field)
        {
            var scored = books.Select((b, i) => new { b, i, s = BookScore(b, q, field) }).Where(x => x.s > 0).ToList();
            return scored.OrderByDescending(x => x.s).ThenBy(x => AccessTier(x.b.Access)).ThenBy(x => x.i).Select(x => x.b).ToList();
        }

        /// <summary>
        /// Căutarea tematică după titlul unei opere („Moartea fericită”): dacă tema este exact titlul unei cărți cu
        /// autor cunoscut, traducerile temei („Happy Death”) aduc și cărți fără legătură („Happy Death Day”); rămân doar
        /// cărțile acelui autor și cele care au în titlu chiar expresia căutată.
        /// </summary>
        public static List<Book> WorkFilter(List<Book> books, string q)
        {
            if (Required(q).Count < 2) return books;
            var exact = books.Where(b => b.Authors.Count > 0 && TitleScore(b.Title, q) == 3).ToList();
            if (exact.Count == 0) return books;
            var surnames = new HashSet<string>(exact.SelectMany(b => b.Authors.Select(Surname)).Where(s => s.Length >= 3));
            if (surnames.Count == 0 || surnames.Count > 2) return books;   // mai mulți autori cu același titlu: e o temă, nu o operă
            return books.Where(b => TitleScore(b.Title, q) >= 2 || b.Authors.Any(a => Words(a).Any(w => surnames.Contains(w)))).ToList();
        }

        /// <summary>Numele de familie (folded): „Camus, Albert” → camus, „Albert Camus” → camus.</summary>
        public static string Surname(string author)
        {
            if (string.IsNullOrEmpty(author)) return "";
            string a = author.Split(';', '&')[0];
            if (a.Contains(","))
            {
                var w0 = Words(a.Split(',')[0]);
                return w0.Count > 0 ? w0.OrderByDescending(x => x.Length).First() : "";
            }
            var w = Words(a).Where(x => x.Length > 1).ToList();
            return w.Count > 0 ? w[w.Count - 1] : "";
        }

        static string GroupTitle(Book b) { return string.Join(" ", Words(MainTitle(b.Title))); }

        static bool SameAuthors(Book a, Book b)
        {
            if (a.Authors.Count == 0 || b.Authors.Count == 0) return true;
            var sa = new HashSet<string>(a.Authors.SelectMany(Words).Where(x => x.Length >= 3));
            return b.Authors.SelectMany(Words).Any(x => x.Length >= 3 && sa.Contains(x));
        }

        /// <summary>
        /// Aceeași carte din mai multe surse (același titlu fără subtitlu și un autor comun) devine un singur rând:
        /// varianta cea mai ușor de obținut (fișier, apoi online…) e afișată, iar toate variantele stau în Variants.
        /// </summary>
        public static List<Book> Group(List<Book> books)
        {
            // un rând deja grupat se desface în variantele lui; fiecare fișier (sursă și id) o singură dată
            var flat = new List<Book>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b0 in books)
                foreach (var b in b0.Variants != null && b0.Variants.Count > 0 ? b0.Variants : new List<Book> { b0 })
                    if (seen.Add(b.Source + "|" + b.Id)) flat.Add(b);
            foreach (var b in flat) b.Variants = null;

            var groups = new List<List<Book>>();
            var byTitle = new Dictionary<string, List<List<Book>>>();
            foreach (var b in flat)
            {
                string k = GroupTitle(b);
                if (k.Length == 0) { groups.Add(new List<Book> { b }); continue; }
                List<List<Book>> cands;
                if (!byTitle.TryGetValue(k, out cands)) byTitle[k] = cands = new List<List<Book>>();
                var g = cands.FirstOrDefault(x => x.Any(y => SameAuthors(y, b)));
                if (g == null) { g = new List<Book>(); cands.Add(g); groups.Add(g); }
                g.Add(b);
            }
            var res = new List<Book>();
            foreach (var g in groups)
            {
                var ordered = g.Select((b, i) => new { b, i }).OrderBy(x => AccessTier(x.b.Access)).ThenBy(x => x.i).Select(x => x.b).ToList();
                var rep = ordered[0];
                rep.Variants = ordered.Count > 1 ? ordered : null;
                res.Add(rep);
            }
            return res;
        }

        /// <summary>Sursele unui rând (cu variante): „LibGen, Anna's Archive, Google Books”.</summary>
        public static List<string> SourcesOf(Book b)
        {
            return (b.Variants ?? new List<Book> { b }).Select(v => v.Source == "Web" ? (v.Mirror ?? "Web") : v.Source).Distinct().ToList();
        }

        /// <summary>Formatele descărcabile ale unui rând (cu variante).</summary>
        public static List<string> FormatsOf(Book b)
        {
            return (b.Variants ?? new List<Book> { b }).Where(v => v.Access == BookAccess.File && !string.IsNullOrEmpty(v.FileType))
                .Select(v => v.FileType.ToLowerInvariant()).Distinct().ToList();
        }

        /// <summary>Ce diferă între variante (format, mărime, an, editură, limbă), pentru alegerea sursei.</summary>
        public static string VariantText(Book v)
        {
            var p = new List<string>();
            p.Add(v.Source == "Web" ? (v.Mirror ?? "Web") : v.Source);
            if (!string.IsNullOrEmpty(v.FileType)) p.Add(v.FileType.ToUpperInvariant());
            if (!string.IsNullOrEmpty(v.FileSize)) p.Add(v.FileSize);
            if (v.Year.HasValue) p.Add(v.Year.Value.ToString());
            if (!string.IsNullOrEmpty(v.Publisher)) p.Add(v.Publisher);
            if (!string.IsNullOrEmpty(v.Language)) p.Add(v.Language);
            if (v.Access != BookAccess.File) p.Add(v.Access);
            return string.Join(" · ", p);
        }

        // ------------------------------------------------------------------ previzualizări (fragmente, nu cartea întreagă)

        static readonly Regex PreviewMarker = new Regex(
            @"(?:^|[^a-z])(?:sample|samples|preview|excerpt|extract|leseprobe|fragment|fragmente|extras|teaser|look-?inside|probeseiten|front-?matter|anteprima|extrait|primul-capitol|first-chapter|chapter-?1)(?:[^a-z]|$)");

        /// <summary>Linkul sau numele fișierului spune că e un fragment („…-sample.pdf”, „leseprobe”, „fragment”).</summary>
        public static bool PreviewName(string urlOrName)
        {
            if (string.IsNullOrEmpty(urlOrName)) return false;
            string s = urlOrName;
            try { var u = new Uri(urlOrName); s = Uri.UnescapeDataString(u.AbsolutePath + " " + u.Query); } catch { }
            return PreviewMarker.IsMatch(Fold(s).Replace('_', '-'));
        }

        /// <summary>Numărul de pagini al unui PDF din primii octeți (antetul /Linearized /N sau /Type /Pages /Count); -1 dacă nu se vede.</summary>
        public static int PdfPagesFromHead(string latin1)
        {
            if (string.IsNullOrEmpty(latin1)) return -1;
            var m = Regex.Match(latin1, @"/Linearized[^>]{0,200}?/N\s+(\d+)");
            if (m.Success) return int.Parse(m.Groups[1].Value);
            int best = -1;
            foreach (Match c in Regex.Matches(latin1, @"/Type\s*/Pages\b[^>]{0,300}?/Count\s+(\d+)|/Count\s+(\d+)[^>]{0,300}?/Type\s*/Pages\b"))
            {
                int n = int.Parse(c.Groups[1].Success && c.Groups[1].Value.Length > 0 ? c.Groups[1].Value : c.Groups[2].Value);
                if (n > best) best = n;
            }
            return best;
        }

        /// <summary>Numărul de pagini al unui PDF întreg (obiectele /Type /Page); -1 dacă nu se poate citi.</summary>
        public static int PdfPagesInFile(string path)
        {
            try
            {
                var fi = new System.IO.FileInfo(path);
                if (!fi.Exists || fi.Length > 60L * 1024 * 1024) return -1;
                string s = System.Text.Encoding.GetEncoding("ISO-8859-1").GetString(System.IO.File.ReadAllBytes(path));
                int head = PdfPagesFromHead(s.Length > 4096 ? s.Substring(0, 4096) : s);
                int count = Regex.Matches(s, @"/Type\s*/Page(?![a-zA-Z])").Count;
                int tree = PdfPagesFromHead(s);
                int n = Math.Max(count, Math.Max(head, tree));
                return n > 0 ? n : -1;
            }
            catch { return -1; }
        }

        /// <summary>Pragul sub care un PDF de carte e de fapt o previzualizare.</summary>
        public const int PreviewMaxPages = 30;

        /// <summary>
        /// Un fișier „de carte” care e de fapt o previzualizare: numele o spune, PDF-ul are cel mult 30 de pagini sau e
        /// prea mic pentru o carte (PDF sub 80 KB, EPUB sub 25 KB).
        /// </summary>
        public static bool LooksLikePreview(string type, long size, int pages, string url)
        {
            if (PreviewName(url)) return true;
            type = (type ?? "").ToLowerInvariant();
            if (type == "pdf" && pages > 0 && pages <= PreviewMaxPages) return true;
            if (type == "pdf" && size > 0 && size < 80 * 1024) return true;
            if (type == "epub" && size > 0 && size < 25 * 1024) return true;
            return false;
        }
    }
}
