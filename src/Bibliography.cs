using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>O lucrare din bibliografia unui autor: o carte (cu toate edițiile/traducerile) sau un articol (din toate indexurile).</summary>
    public class Work
    {
        public string Title = "";
        public bool IsArticle;
        public List<string> Authors = new List<string>();
        public int? Year, MaxYear;
        public Book Book;                                   // cartea reprezentativă (cu Variants)
        public List<Book> Books = new List<Book>();         // toate exemplarele/edițiile/traducerile de carte
        public List<Article> Articles = new List<Article>(); // același articol/înregistrare din mai multe indexuri
        public List<string> AlternateTitles = new List<string>(); // titluri din traduceri/ediții diferite de titlul principal
        public List<string> Languages = new List<string>(), Formats = new List<string>(), Sources = new List<string>();
        public int Copies;                                   // câte exemplare/înregistrări cu totul
        public string Venue = "";                            // revista (articole) sau editura (cărți)
        public string Doi = "";
        public string Isbn = "";
        public string Abstract = "";
    }

    /// <summary>
    /// Bibliografia unui autor: toate cărțile (9 surse) și articolele lui (Crossref, OpenAlex, CORE, DOAJ),
    /// grupate pe lucrări (inclusiv traducerile aceleiași lucrări în alte limbi). Aceeași logică ca pe Android (Bibliography.kt).
    /// </summary>
    public static class Bibliography
    {
        public static readonly string[] BookSources = { "LibGen", "MotW", "Randombook", "archive.org", "Anna's", "Gutenberg", "Open Library", "Wikisource", "Google Books" };
        public static readonly string[] ArticleSources = { "Crossref", "OpenAlex", "CORE", "DOAJ" };
        public const int BookCount = 100, ArticleRows = 50;

        public class Run
        {
            public List<Work> Works = new List<Work>();
            public int Books, Articles;
            public List<string> Errors = new List<string>();
            public bool BooksDone, ArticlesDone;
            public string CorrectedAuthor = "";
        }

        public static Task<Run> Collect(string author, bool books, bool articles, IList<string> wsLangs, CancellationToken ct, Action<Run> onProgress)
        {
            return Collect(author, books, articles, wsLangs, true, ct, onProgress);
        }

        /// <summary>
        /// Caută opera autorului. onProgress primește lista de lucrări de până acum.
        /// allowCorrection: corectează greșelile mici de scriere din numele autorului (ex. „Marshal McLuhan” → „Marshall McLuhan”).
        /// </summary>
        public static async Task<Run> Collect(string author, bool books, bool articles, IList<string> wsLangs, bool allowCorrection, CancellationToken ct, Action<Run> onProgress)
        {
            string queryAuthor = (author ?? "").Trim();
            string corrected = "";
            if (allowCorrection && Relevance.Words(queryAuthor).Count >= 2)
            {
                try
                {
                    using (var sc = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        sc.CancelAfter(3000);
                        string sugg = await Spelling.SuggestAsync(queryAuthor, sc.Token).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(sugg) && CloseAuthorSpelling(queryAuthor, sugg))
                        {
                            corrected = sugg;
                            queryAuthor = sugg;
                        }
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
            }

            var run = new Run { BooksDone = !books, ArticlesDone = !articles, CorrectedAuthor = corrected };
            List<Book> bookList = new List<Book>();
            List<Article> artList = new List<Article>();
            Action updateSync = () =>
            {
                run.Works = Build(bookList, artList, queryAuthor);
                run.Books = run.Works.Count(w => !w.IsArticle);
                run.Articles = run.Works.Count(w => w.IsArticle);
                if (onProgress != null) onProgress(run);
            };

            Task<SearchRun> bookTask = null;
            if (books)
                bookTask = BookSearch.SearchAll(queryAuthor, "a", LibGen.AllTopics, BookCount, BookSources, wsLangs, ct, (part, waiting) =>
                {
                    bookList = part.Books;
                    updateSync();
                });
            Task<List<Article>> artTask = articles ? Task.Run(() => ArticlesOf(queryAuthor, run.Errors, ct), ct) : null;

            var pending = new List<Task>();
            if (bookTask != null) pending.Add(bookTask);
            if (artTask != null) pending.Add(artTask);
            while (pending.Count > 0)
            {
                var t = await Task.WhenAny(pending);
                pending.Remove(t);
                ct.ThrowIfCancellationRequested();
                if (t == bookTask)
                {
                    run.BooksDone = true;
                    try { var r = await bookTask; bookList = r.Books; run.Errors.AddRange(r.Errors); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { run.Errors.Add("cărți: " + Http.Inner(ex).Message); }
                }
                else
                {
                    run.ArticlesDone = true;
                    try { artList = await artTask; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { run.Errors.Add("articole: " + Http.Inner(ex).Message); }
                }
                updateSync();
            }

            run.Works = await BuildAsync(bookList, artList, queryAuthor, ct).ConfigureAwait(false);
            run.Books = run.Works.Count(w => !w.IsArticle);
            run.Articles = run.Works.Count(w => w.IsArticle);
            return run;
        }

        static bool CloseAuthorSpelling(string a, string b)
        {
            var wa = Relevance.Words(a);
            var wb = Relevance.Words(b);
            if (wa.Count != wb.Count || wa.Count == 0) return false;
            int diffs = 0;
            for (int i = 0; i < wa.Count; i++)
            {
                int d = Levenshtein(wa[i], wb[i]);
                if (d > 2) return false;
                diffs += d;
            }
            return diffs > 0 && diffs <= 3;
        }

        /// <summary>Articolele autorului din cele 4 indexuri, combinate fără dubluri, doar cele în care el chiar e autor.</summary>
        static async Task<List<Article>> ArticlesOf(string author, List<string> errors, CancellationToken ct)
        {
            var jobs = new List<KeyValuePair<string, Task<List<Article>>>>
            {
                Job("Crossref", () => Discovery.CrossrefArticles(author, 2, ArticleRows, ct)),
                Job("OpenAlex", () => Discovery.OpenAlexArticles(author, 2, null, ArticleRows, ct)),
                Job("CORE", () => Discovery.CoreArticles(author, 2, ArticleRows - 10, ct)),
                Job("DOAJ", () => Discovery.DoajArticles(author, 2, ArticleRows - 10, ct)),
            };
            var lists = new List<List<Article>>();
            foreach (var j in jobs)
            {
                try
                {
                    var t = j.Value;
                    if (await Task.WhenAny(t, Task.Delay(j.Key == "Crossref" ? 50000 : 25000, ct)).ConfigureAwait(false) != t) throw new TimeoutException("timp expirat");
                    lists.Add(await t.ConfigureAwait(false));
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; lock (errors) errors.Add(j.Key + ": timp expirat"); }
                catch (Exception ex) { lock (errors) errors.Add(j.Key + ": " + Http.Inner(ex).Message); }
            }
            return Relevance.RankArticles(MergeArticles(lists), author, 2);
        }

        static KeyValuePair<string, Task<List<Article>>> Job(string name, Func<Task<List<Article>>> f)
        {
            Task<List<Article>> t;
            try { t = f(); }
            catch (Exception ex) { var tcs = new TaskCompletionSource<List<Article>>(); tcs.SetException(ex); t = tcs.Task; }
            return new KeyValuePair<string, Task<List<Article>>>(name, t);
        }

        /// <summary>Listele indexurilor, pe rând (câte unul din fiecare); dublurile rămân, Build le pune în aceeași lucrare.</summary>
        public static List<Article> MergeArticles(IList<List<Article>> lists)
        {
            var res = new List<Article>();
            int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
            for (int i = 0; i < longest; i++)
                foreach (var l in lists)
                    if (i < l.Count) res.Add(l[i]);
            for (int i = 0; i < res.Count; i++) res[i].Rank = i;
            return res;
        }

        // ------------------------------------------------------------------ curățare titluri și grupare între limbi

        static readonly HashSet<string> StopWords = new HashSet<string>
        {
            "a", "an", "the", "of", "and", "or", "in", "on", "to", "for", "with", "by", "at", "from", "into", "as",
            "de", "la", "si", "din", "cu", "pe", "un", "o", "al", "ale", "ai", "lui", "despre", "pentru", "sau", "prin", "ca", "ce", "sa",
            "le", "les", "des", "du", "et", "en", "une", "pour", "sur", "dans", "par", "avec",
            "der", "die", "das", "ein", "eine", "und", "von", "zu", "im", "mit", "uber",
            "il", "lo", "gli", "di", "della", "del", "e", "nel", "nella", "sul", "con",
            "el", "los", "las", "y", "sobre", "para", "por", "uma", "dos", "das", "os", "as"
        };

        static readonly HashSet<string> GenericAcademicWords = new HashSet<string>
        {
            "media", "history", "philosophy", "essay", "essays", "study", "studies", "introduction",
            "selected", "works", "work", "complete", "collected", "volume", "book", "theory", "new",
            "science", "art", "culture", "society", "modern", "world", "life", "man", "men"
        };

        static readonly Dictionary<string, string> EnSynonyms = new Dictionary<string, string>
        {
            { "human", "man" }, { "mankind", "man" }, { "men", "man" }, { "humankind", "man" }, { "people", "man" },
            { "medium", "media" }, { "means", "media" },
            { "understanding", "understand" }, { "comprehend", "understand" }, { "comprehension", "understand" }, { "comprehending", "understand" },
            { "law", "law" }, { "laws", "law" },
            { "galaxia", "galaxy" }, { "gutemberg", "gutenberg" },
            { "myth", "myth" }, { "myths", "myth" },
            { "sacred", "sacred" }, { "holy", "sacred" },
            { "profane", "profane" }, { "secular", "profane" },
            { "extension", "extension" }, { "extensions", "extension" }, { "prolongation", "extension" }, { "prolongations", "extension" },
            { "technological", "technology" },
            { "massage", "massage" }, { "message", "massage" },
        };

        /// <summary>Curăță semnele de catalog de la finalul titlului („Understanding media :the extensions of man /” → „Understanding media: the extensions of man”).</summary>
        public static string CleanTitle(string raw)
        {
            string t = (raw ?? "").Trim();
            if (t.Length == 0) return "";
            t = Regex.Replace(t, @"\s*/\s*(?:by|de|von|par|di)\b[^/]*$", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s*\[(?:excerpts?|electronic resource|microform|text|resurs[aă] electronic[aă])\]\s*", " ", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s*/\s*$", "");
            t = Regex.Replace(t, @"\.\s*:\s*", ": ");
            t = Regex.Replace(t, @"\s*:\s*", ": ");
            t = Regex.Replace(t, @"\s+", " ").Trim().TrimEnd('.', ',', ';', '/').Trim();
            return t;
        }

        /// <summary>Titlul principal fără subtitlu (desparte și după „:cuvânt” fără spațiu).</summary>
        public static string MainTitleLoose(string t)
        {
            string s = CleanTitle(t);
            var m = Regex.Match(s, @"^(.+?)(?:\s*[:;—–]\s*|\s+-\s|\s*\(|\s*\[|\s*/\s)");
            return (m.Success && m.Groups[1].Value.Trim().Length >= 2 ? m.Groups[1].Value : s).Trim();
        }

        static string VolumeTag(string t)
        {
            var m = Regex.Match(Relevance.Fold(t ?? ""), @"\b(?:vol(?:ume)?|tom(?:e|ul)?|part(?:ea)?|book|band|carte[a]?)\s*\.?\s*(\d+|i{1,3}|iv|v|vi{0,3}|ix|x)\b");
            if (!m.Success) return "";
            string v = m.Groups[1].Value;
            switch (v)
            {
                case "i": return "1"; case "ii": return "2"; case "iii": return "3"; case "iv": return "4"; case "v": return "5";
                case "vi": return "6"; case "vii": return "7"; case "viii": return "8"; case "ix": return "9"; case "x": return "10";
                default: return v;
            }
        }

        static string DerivativeTag(string t)
        {
            string f = Relevance.Fold(t ?? "");
            if (Regex.IsMatch(f, @"\b(interview|intervista|entretien|interviu|gesprach)\b")) return "interview";
            if (Regex.IsMatch(f, @"\b(book review|review of|recenzie|compte rendu|rezension)\b")) return "review";
            if (Regex.IsMatch(f, @"\b(preface to|foreword to|introduction to|prefata|introducere la|commentary on)\b")) return "intro";
            return "";
        }

        static List<string> ContentWords(string text, bool canonicalEn)
        {
            var raw = Relevance.Words(text);
            var res = new List<string>();
            foreach (var w0 in raw)
            {
                if (w0.Length <= 1 && !char.IsDigit(w0[0])) continue;
                if (StopWords.Contains(w0)) continue;
                string w = w0;
                if (canonicalEn)
                {
                    string mapped;
                    if (EnSynonyms.TryGetValue(w, out mapped)) w = mapped;
                    else if (w.Length >= 5 && w.EndsWith("s") && !w.EndsWith("ss") && !w.EndsWith("us") && !w.EndsWith("is"))
                        w = w.Substring(0, w.Length - 1);
                }
                if (!res.Contains(w)) res.Add(w);
            }
            return res.Count > 0 ? res : raw;
        }

        static int Levenshtein(string a, string b)
        {
            int n = a.Length, m = b.Length;
            if (n == 0) return m;
            if (m == 0) return n;
            var d = new int[m + 1];
            for (int j = 0; j <= m; j++) d[j] = j;
            for (int i = 1; i <= n; i++)
            {
                int prev = d[0];
                d[0] = i;
                for (int j = 1; j <= m; j++)
                {
                    int cur = d[j];
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + cost);
                    prev = cur;
                }
            }
            return d[m];
        }

        static bool WordFuzzyMatch(string a, string b)
        {
            if (a == b) return true;
            if (a.Length >= 5 && b.Length >= 5 && Levenshtein(a, b) <= 1) return true;
            return Relevance.WordMatch(a, b);
        }

        static double DiceFuzzy(List<string> a, List<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0;
            int matches = 0;
            var used = new bool[b.Count];
            foreach (var x in a)
            {
                for (int j = 0; j < b.Count; j++)
                {
                    if (!used[j] && WordFuzzyMatch(x, b[j])) { used[j] = true; matches++; break; }
                }
            }
            return (2.0 * matches) / (a.Count + b.Count);
        }

        static bool SameLanguageTitlesMatch(string t1, string t2)
        {
            var w1 = ContentWords(MainTitleLoose(t1), false);
            var w2 = ContentWords(MainTitleLoose(t2), false);
            if (w1.Count == 0 || w2.Count == 0) return false;
            if (w1.Count == 1 && w2.Count == 1)
                return w1[0].Length >= 5 && w2[0].Length >= 5 && WordFuzzyMatch(w1[0], w2[0]);
            double d = DiceFuzzy(w1, w2);
            if (d >= 0.80 && Math.Min(w1.Count, w2.Count) >= 2) return true;
            var f1 = ContentWords(CleanTitle(t1), false);
            var f2 = ContentWords(CleanTitle(t2), false);
            return Math.Min(f1.Count, f2.Count) >= 3 && DiceFuzzy(f1, f2) >= 0.85;
        }

        static bool CrossLanguageTitlesMatch(string en1, string en2)
        {
            string m1 = MainTitleLoose(en1), m2 = MainTitleLoose(en2);
            var mw1 = ContentWords(m1, true);
            var mw2 = ContentWords(m2, true);
            if (mw1.Count == 0 || mw2.Count == 0) return false;
            if (mw1.Count == 1 && mw2.Count == 1)
                return mw1[0].Length >= 6 && mw2[0].Length >= 6 && WordFuzzyMatch(mw1[0], mw2[0]);

            double md = DiceFuzzy(mw1, mw2);
            if (Math.Min(mw1.Count, mw2.Count) >= 2 && md >= 0.72) return true;

            var fw1 = ContentWords(CleanTitle(en1), true);
            var fw2 = ContentWords(CleanTitle(en2), true);
            int shared = 0;
            bool hasSpecific = false;
            var used = new bool[fw2.Count];
            foreach (var x in fw1)
            {
                for (int j = 0; j < fw2.Count; j++)
                {
                    if (!used[j] && WordFuzzyMatch(x, fw2[j]))
                    {
                        used[j] = true;
                        shared++;
                        if (x.Length >= 6 && !GenericAcademicWords.Contains(x)) hasSpecific = true;
                        break;
                    }
                }
            }
            int minLen = Math.Min(fw1.Count, fw2.Count);
            return shared >= 2 && hasSpecific && minLen > 0 && ((double)shared / minLen) >= 0.50;
        }

        class ItemRec
        {
            public Book Book;
            public Article Article;
            public string RawTitle = "";
            public string CleanedTitle = "";
            public string Vol = "";
            public string Deriv = "";
            public string Doi = "";
            public string WorkId = "";
            public List<string> Isbns = new List<string>();
            public string RawLang = "";
            public string EnTitle = "";
            public string DetectedLang = "";
            public int? Year;
            public bool IsBookLike;
            public int Order;
        }

        static bool IsBookLikeArticle(Article a)
        {
            string dt = (a.DocType ?? "").ToLowerInvariant();
            if (dt.Contains("book") || dt.Contains("monograph")) return true;
            if (a.Source == "CORE")
            {
                string t = a.Title ?? "";
                string v = (a.Venue ?? "").ToLowerInvariant();
                if (t.Contains("/") || t.Contains(" :") || v.Contains("press") || v.Contains("ediciones") || v.Contains("editions") || v.Contains("university") || v.Contains("biblio"))
                    return true;
            }
            return false;
        }

        static List<string> NormalizeIsbns(IEnumerable<string> raw)
        {
            var set = new List<string>();
            foreach (var s in raw)
            {
                string d = Regex.Replace(s ?? "", @"[^0-9Xx]", "").ToUpperInvariant();
                if (d.Length == 10 || d.Length == 13)
                {
                    if (!set.Contains(d)) set.Add(d);
                    if (d.Length == 13 && d.StartsWith("978"))
                    {
                        string core9 = d.Substring(3, 9);
                        if (!set.Contains(core9)) set.Add(core9);
                    }
                    else if (d.Length == 10)
                    {
                        string core9 = d.Substring(0, 9);
                        if (!set.Contains(core9)) set.Add(core9);
                    }
                }
            }
            return set;
        }

        static List<ItemRec> CollectItems(List<Book> books, List<Article> articles, string author)
        {
            var items = new List<ItemRec>();
            int ord = 0;
            var flatBooks = new List<Book>();
            var seenBook = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b0 in Relevance.Rank(books ?? new List<Book>(), author, "a"))
            {
                var vs = b0.Variants != null && b0.Variants.Count > 0 ? b0.Variants : new List<Book> { b0 };
                foreach (var v in vs)
                {
                    if (seenBook.Add(v.Source + "|" + v.Id)) flatBooks.Add(v);
                }
            }
            foreach (var b in flatBooks)
            {
                string doi = (b.Id != null && b.Id.StartsWith("doi:", StringComparison.OrdinalIgnoreCase)) ? b.Id.Substring(4) : "";
                var isbns = new List<string>();
                if (!string.IsNullOrEmpty(b.Isbn)) isbns.Add(b.Isbn);
                if (b.Isbns != null) isbns.AddRange(b.Isbns);
                items.Add(new ItemRec
                {
                    Book = b, RawTitle = b.Title ?? "", CleanedTitle = CleanTitle(b.Title),
                    Vol = VolumeTag(b.Title), Deriv = DerivativeTag(b.Title),
                    Doi = doi, WorkId = b.WorkId ?? "", Isbns = NormalizeIsbns(isbns),
                    RawLang = b.Language ?? "", Year = b.Year.HasValue && b.Year > 0 ? b.Year : null,
                    IsBookLike = true, Order = ord++
                });
            }
            foreach (var a in articles ?? new List<Article>())
            {
                items.Add(new ItemRec
                {
                    Article = a, RawTitle = a.Title ?? "", CleanedTitle = CleanTitle(a.Title),
                    Vol = VolumeTag(a.Title), Deriv = DerivativeTag(a.Title),
                    Doi = a.Doi ?? "", RawLang = a.Language ?? "",
                    Year = a.Year.HasValue && a.Year > 0 ? a.Year : null,
                    IsBookLike = IsBookLikeArticle(a), Order = ord++
                });
            }
            return items;
        }

        static List<List<ItemRec>> ClusterSameLanguage(List<ItemRec> items)
        {
            var groups = new List<List<ItemRec>>();
            var byDoi = new Dictionary<string, List<ItemRec>>(StringComparer.OrdinalIgnoreCase);
            var byWorkId = new Dictionary<string, List<ItemRec>>(StringComparer.OrdinalIgnoreCase);
            var byIsbn = new Dictionary<string, List<ItemRec>>(StringComparer.OrdinalIgnoreCase);

            foreach (var it in items)
            {
                List<ItemRec> g = null;
                if (it.Doi.Length > 0) byDoi.TryGetValue(it.Doi, out g);
                if (g == null && it.WorkId.Length > 0) byWorkId.TryGetValue(it.WorkId, out g);
                if (g == null)
                    foreach (var isbn in it.Isbns)
                        if (byIsbn.TryGetValue(isbn, out g)) break;
                if (g == null && it.CleanedTitle.Length > 0)
                {
                    foreach (var cand in groups)
                    {
                        var rep = cand[0];
                        if (rep.Vol != it.Vol || rep.Deriv != it.Deriv) continue;
                        if (cand.Any(x => SameLanguageTitlesMatch(x.CleanedTitle, it.CleanedTitle))) { g = cand; break; }
                    }
                }
                if (g == null) { g = new List<ItemRec>(); groups.Add(g); }
                g.Add(it);
                if (it.Doi.Length > 0 && !byDoi.ContainsKey(it.Doi)) byDoi[it.Doi] = g;
                if (it.WorkId.Length > 0 && !byWorkId.ContainsKey(it.WorkId)) byWorkId[it.WorkId] = g;
                foreach (var isbn in it.Isbns) if (!byIsbn.ContainsKey(isbn)) byIsbn[isbn] = g;
            }
            return groups;
        }

        /// <summary>Construcție rapidă sincronă (folosită la actualizările parțiale cât timp sursele încă răspund).</summary>
        public static List<Work> Build(List<Book> books, List<Article> articles, string author)
        {
            var items = CollectItems(books, articles, author);
            var groups = ClusterSameLanguage(items);
            return FinalizeWorks(groups);
        }

        /// <summary>Construcție completă cu traducerea în engleză a titlurilor din alte limbi, pentru gruparea traducerilor.</summary>
        public static async Task<List<Work>> BuildAsync(List<Book> books, List<Article> articles, string author, CancellationToken ct)
        {
            var items = CollectItems(books, articles, author);
            var groups = ClusterSameLanguage(items);

            // colectăm titlurile care nu par englezești (sau au limbă necunoscută) pentru traducere în lot
            var toTranslate = new List<string>();
            foreach (var g in groups)
            {
                var rep = PickCleanestItem(g);
                string title = rep.CleanedTitle;
                if (title.Length == 0) continue;
                var codes = Languages.Codes(rep.RawLang);
                string guess = TopicFilter.Guess(title);
                bool isEnglish = (codes.Count == 1 && codes[0] == "en") || (codes.Count == 0 && guess == "en");
                if (!isEnglish) toTranslate.Add(title);
            }

            if (toTranslate.Count > 0)
            {
                var tr = await Translator.BatchToEn(toTranslate, ct).ConfigureAwait(false);
                foreach (var g in groups)
                {
                    var rep = PickCleanestItem(g);
                    KeyValuePair<string, string> kv;
                    if (tr.TryGetValue(rep.CleanedTitle, out kv))
                    {
                        foreach (var it in g)
                        {
                            if (string.IsNullOrEmpty(it.EnTitle)) it.EnTitle = kv.Key;
                            if (string.IsNullOrEmpty(it.DetectedLang) && !string.IsNullOrEmpty(kv.Value)) it.DetectedLang = kv.Value;
                        }
                    }
                }
            }
            foreach (var g in groups)
                foreach (var it in g)
                    if (string.IsNullOrEmpty(it.EnTitle)) it.EnTitle = it.CleanedTitle;

            // etapă între limbi: unim grupurile ale căror titluri traduse în engleză desemnează aceeași lucrare
            var merged = new List<List<ItemRec>>();
            foreach (var g in groups)
            {
                var rep = PickCleanestItem(g);
                List<ItemRec> target = null;
                foreach (var m in merged)
                {
                    var mrep = PickCleanestItem(m);
                    if (mrep.Vol != rep.Vol || mrep.Deriv != rep.Deriv) continue;
                    if (CrossLanguageTitlesMatch(mrep.EnTitle, rep.EnTitle)) { target = m; break; }
                }
                if (target == null) merged.Add(g);
                else target.AddRange(g);
            }

            return FinalizeWorks(merged);
        }

        static ItemRec PickCleanestItem(List<ItemRec> g)
        {
            return g.OrderByDescending(x => ScoreTitleCandidate(x, g.Min(y => y.Year) ?? 9999, "")).First();
        }

        static int ScoreTitleCandidate(ItemRec it, int earliestYear, string dominantLang)
        {
            int s = 0;
            if (it.Book != null) s += 40;
            else if (it.IsBookLike) s += 15;
            if (it.Year.HasValue && earliestYear < 9999 && Math.Abs(it.Year.Value - earliestYear) <= 2) s += 25;
            string lang = FirstLangCode(it);
            if (dominantLang.Length > 0 && lang == dominantLang) s += 20;
            if (lang == "ro") s += 15;
            else if (lang == "en") s += 12;
            else if (lang == "fr" || lang == "de" || lang == "it" || lang == "es") s += 5;

            string raw = it.RawTitle ?? "";
            string fold = Relevance.Fold(raw);
            if (fold.Contains("[excerpt") || fold.Contains("traduc") || fold.Contains("translat")) s -= 25;
            if (raw.EndsWith("/")) s -= 15;
            if (raw.Length > 110) s -= 15;
            if (raw.Length >= 8 && raw == raw.ToUpperInvariant()) s -= 20;
            if (it.Book != null && it.Book.Access == BookAccess.File) s += 8;
            return s;
        }

        static string FirstLangCode(ItemRec it)
        {
            var codes = Languages.Codes(it.RawLang);
            if (codes.Count > 0) return codes[0];
            if (!string.IsNullOrEmpty(it.DetectedLang)) return it.DetectedLang;
            return TopicFilter.Guess(it.CleanedTitle) ?? "";
        }

        static List<Work> FinalizeWorks(List<List<ItemRec>> groups)
        {
            // limba dominantă a autorului, dedusă din edițiile cele mai timpurii ale fiecărei lucrări
            var langCounts = new Dictionary<string, int>();
            foreach (var g in groups)
            {
                var early = g.OrderBy(x => x.Year ?? 9999).First();
                string lc = FirstLangCode(early);
                if (lc.Length > 0) langCounts[lc] = (langCounts.ContainsKey(lc) ? langCounts[lc] : 0) + 1;
            }
            string dominantLang = langCounts.Count > 0 ? langCounts.OrderByDescending(kv => kv.Value).First().Key : "";

            var works = new List<Work>();
            foreach (var g in groups)
            {
                int earliestYear = g.Where(x => x.Year.HasValue).Select(x => x.Year.Value).DefaultIfEmpty(9999).Min();
                var canonical = g.OrderByDescending(x => ScoreTitleCandidate(x, earliestYear, dominantLang)).First();
                var rawBooks = g.Where(x => x.Book != null).Select(x => x.Book).ToList();
                var orderedBooks = rawBooks.Select((b, i) => new { b, i })
                    .OrderBy(x => Relevance.AccessTier(x.b.Access)).ThenBy(x => x.i).Select(x => x.b).ToList();
                var articles = g.Where(x => x.Article != null).Select(x => x.Article).ToList();

                Book repBook = null;
                if (orderedBooks.Count > 0)
                {
                    repBook = orderedBooks[0].Copy();
                    repBook.Variants = orderedBooks.Count > 1 ? orderedBooks : null;
                }

                bool anyBook = orderedBooks.Count > 0 || g.Any(x => x.IsBookLike);
                var w = new Work
                {
                    Title = canonical.CleanedTitle.Length > 0 ? canonical.CleanedTitle : canonical.RawTitle,
                    IsArticle = !anyBook,
                    Book = repBook,
                    Books = orderedBooks,
                    Articles = articles,
                    Copies = orderedBooks.Count + articles.Count,
                };

                var years = g.Where(x => x.Year.HasValue && x.Year.Value > 0).Select(x => x.Year.Value).ToList();
                if (years.Count > 0)
                {
                    w.Year = years.Min();
                    int maxY = years.Max();
                    if (maxY > w.Year.Value) w.MaxYear = maxY;
                }

                // autori
                var bestAuthors = orderedBooks.Select(b => b.Authors).FirstOrDefault(a => a != null && a.Count > 0)
                                  ?? articles.Select(a => a.Authors).FirstOrDefault(a => a != null && a.Count > 0)
                                  ?? new List<string>();
                w.Authors = bestAuthors.ToList();

                // limbi, formate, surse, editură/revistă, DOI/ISBN/rezumat
                var seenAlt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string canonFold = Relevance.Fold(w.Title);
                seenAlt.Add(canonFold);

                foreach (var it in g)
                {
                    string rawL = it.RawLang;
                    if (string.IsNullOrWhiteSpace(rawL) && !string.IsNullOrEmpty(it.DetectedLang)) rawL = it.DetectedLang;
                    string disp = Languages.DisplayFor(rawL, it.CleanedTitle, false);
                    foreach (var l in disp.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
                        if (!w.Languages.Contains(l)) w.Languages.Add(l);

                    if (it.Book != null)
                    {
                        string f = FormatOf(it.Book);
                        if (f.Length > 0 && !w.Formats.Contains(f)) w.Formats.Add(f);
                        string src = it.Book.Source == "Web" ? (it.Book.Mirror ?? "Web") : it.Book.Source;
                        if (!string.IsNullOrEmpty(src) && !w.Sources.Contains(src)) w.Sources.Add(src);
                        if (w.Venue.Length == 0 && !string.IsNullOrEmpty(it.Book.Publisher)) w.Venue = it.Book.Publisher;
                        if (w.Isbn.Length == 0 && !string.IsNullOrEmpty(it.Book.Isbn)) w.Isbn = it.Book.Isbn;
                    }
                    else if (it.Article != null)
                    {
                        var a = it.Article;
                        string f = !string.IsNullOrEmpty(a.OaUrl) ? "pdf" : a.Doi.Length > 0 ? "doi" : "pagină";
                        if (!w.Formats.Contains(f)) w.Formats.Add(f);
                        if (!string.IsNullOrEmpty(a.Source) && !w.Sources.Contains(a.Source)) w.Sources.Add(a.Source);
                        if (w.Venue.Length == 0 && !string.IsNullOrEmpty(a.Venue)) w.Venue = a.Venue;
                        if (w.Doi.Length == 0 && !string.IsNullOrEmpty(a.Doi)) w.Doi = a.Doi;
                        if (w.Abstract.Length == 0 && !string.IsNullOrEmpty(a.Abstract)) w.Abstract = a.Abstract;
                    }

                    string alt = it.CleanedTitle;
                    string altFold = Relevance.Fold(alt);
                    if (alt.Length > 0 && seenAlt.Add(altFold))
                    {
                        string tag = disp.Length > 0 ? " (" + disp + ")" : "";
                        w.AlternateTitles.Add(alt + tag);
                    }
                }

                // pentru articole pure fără fișier de carte: „pdf” înlocuiește „doi”/„pagină”
                if (w.IsArticle)
                {
                    if (w.Formats.Contains("pdf")) w.Formats.RemoveAll(x => x != "pdf");
                    else if (w.Formats.Contains("doi")) w.Formats.Remove("pagină");
                }
                else
                {
                    // dacă are fișiere reale de carte, nu aglomerăm formatele cu „pagină” de la cataloage
                    if (w.Formats.Any(x => x != "fișă" && x != "pagină" && x != "doi" && x != "online" && x != "împrumut" && x != "previzualizare"))
                        w.Formats.RemoveAll(x => x == "pagină" || x == "doi");
                }

                works.Add(w);
            }

            return works.Select((w, i) => new { w, i })
                        .OrderBy(x => x.w.Year.HasValue ? 0 : 1).ThenByDescending(x => x.w.Year ?? 0).ThenBy(x => x.i)
                        .Select(x => x.w).ToList();
        }

        /// <summary>Formatul unui exemplar: fișierul (pdf, epub…), „fișă” (catalog, fără fișier), „online” (de citit pe site).</summary>
        public static string FormatOf(Book v)
        {
            if (v.Access == BookAccess.File && !string.IsNullOrEmpty(v.FileType)) return v.FileType.ToLowerInvariant();
            if (v.Access == BookAccess.Preview) return "previzualizare";
            if (v.Access == BookAccess.Catalog) return "fișă";
            if (v.Access == BookAccess.Borrow) return "împrumut";
            return "online";
        }
    }
}
