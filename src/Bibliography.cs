using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>O lucrare din bibliografia unui autor: o carte (cu toate exemplarele găsite) sau un articol (din toate indexurile).</summary>
    public class Work
    {
        public string Title = "";
        public bool IsArticle;
        public List<string> Authors = new List<string>();
        public int? Year;
        public Book Book;                                   // cartea (rândul grupat, cu Variants)
        public List<Article> Articles = new List<Article>(); // același articol din mai multe indexuri
        public List<string> Languages = new List<string>(), Formats = new List<string>(), Sources = new List<string>();
        public int Copies;                                   // câte exemplare (fișiere, fișe, înregistrări)
        public string Venue = "";                            // revista (articole) sau editura (cărți)
    }

    /// <summary>
    /// Bibliografia unui autor: toate cărțile (aceleași 9 surse ca la Cărți, după autor) și articolele lui (Crossref, OpenAlex,
    /// CORE, DOAJ, după autor), doar cele în care el chiar e autor (Relevance.AuthorMatch: prenumele trebuie să se potrivească,
    /// inițiala e acceptată), grupate pe lucrări. Aceeași logică ca pe Android (Bibliography.kt).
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
        }

        /// <summary>
        /// Caută opera autorului. onProgress primește lista de lucrări de până acum (pe firul apelantului, dacă are context).
        /// </summary>
        public static async Task<Run> Collect(string author, bool books, bool articles, IList<string> wsLangs, CancellationToken ct, Action<Run> onProgress)
        {
            var run = new Run { BooksDone = !books, ArticlesDone = !articles };
            List<Book> bookList = new List<Book>();
            List<Article> artList = new List<Article>();
            Action update = () =>
            {
                run.Works = Build(bookList, artList, author);
                run.Books = run.Works.Count(w => !w.IsArticle);
                run.Articles = run.Works.Count(w => w.IsArticle);
                if (onProgress != null) onProgress(run);
            };

            Task<SearchRun> bookTask = null;
            if (books)
                bookTask = BookSearch.SearchAll(author, "a", LibGen.AllTopics, BookCount, BookSources, wsLangs, ct, (part, waiting) =>
                {
                    bookList = part.Books;
                    update();
                });
            Task<List<Article>> artTask = articles ? Task.Run(() => ArticlesOf(author, run.Errors, ct), ct) : null;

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
                update();
            }
            return run;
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
                    // Crossref răspunde la o cerere pe secundă: are mai mult timp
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

        /// <summary>Cărțile și articolele, grupate pe lucrări; cele mai noi primele, cele fără an la sfârșit.</summary>
        public static List<Work> Build(List<Book> books, List<Article> articles, string author)
        {
            var works = new List<Work>();
            foreach (var b in Relevance.Group(Relevance.Rank(books ?? new List<Book>(), author, "a")))
            {
                var vs = b.Variants ?? new List<Book> { b };
                works.Add(new Work
                {
                    Title = b.Title ?? "",
                    Authors = b.Authors,
                    Year = vs.Where(v => v.Year.HasValue && v.Year > 0).Select(v => v.Year).Min(),
                    Book = b,
                    Languages = vs.Select(v => Languages.Display(v.Language)).Where(l => l.Length > 0).SelectMany(l => l.Split(new[] { ", " }, StringSplitOptions.None)).Distinct().ToList(),
                    Formats = vs.Select(FormatOf).Where(f => f.Length > 0).Distinct().ToList(),
                    Sources = Relevance.SourcesOf(b),
                    Copies = vs.Count,
                    Venue = vs.Select(v => v.Publisher).FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? "",
                });
            }
            // același articol din mai multe indexuri: după DOI, iar fără DOI (sau cu DOI diferit) după titlu
            var byTitle = new Dictionary<string, Work>();
            var byDoi = new Dictionary<string, Work>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in articles ?? new List<Article>())
            {
                string k = string.Join(" ", Relevance.Words(Relevance.MainTitle(a.Title)));
                Work w = null;
                if (a.Doi.Length > 0) byDoi.TryGetValue(a.Doi, out w);
                if (w == null && k.Length > 0) byTitle.TryGetValue(k, out w);
                if (w == null)
                {
                    w = new Work { Title = a.Title, IsArticle = true, Authors = a.Authors, Venue = a.Venue ?? "" };
                    works.Add(w);
                }
                if (k.Length > 0 && !byTitle.ContainsKey(k)) byTitle[k] = w;
                if (a.Doi.Length > 0 && !byDoi.ContainsKey(a.Doi)) byDoi[a.Doi] = w;
                w.Articles.Add(a);
                w.Copies = w.Articles.Count;
                if (a.Year.HasValue && (!w.Year.HasValue || a.Year < w.Year)) w.Year = a.Year;
                string lang = Languages.Display(a.Language);
                foreach (var l in lang.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)) if (!w.Languages.Contains(l)) w.Languages.Add(l);
                string f = !string.IsNullOrEmpty(a.OaUrl) ? "pdf" : a.Doi.Length > 0 ? "doi" : "pagină";
                if (!w.Formats.Contains(f)) w.Formats.Add(f);
                if (w.Formats.Contains("pdf")) w.Formats.RemoveAll(x => x != "pdf");
                else if (w.Formats.Contains("doi")) w.Formats.Remove("pagină");
                if (!w.Sources.Contains(a.Source)) w.Sources.Add(a.Source);
                if (w.Venue.Length == 0) w.Venue = a.Venue ?? "";
            }
            return works.Select((w, i) => new { w, i })
                        .OrderBy(x => x.w.Year.HasValue ? 0 : 1).ThenByDescending(x => x.w.Year ?? 0).ThenBy(x => x.i)
                        .Select(x => x.w).ToList();
        }

        /// <summary>Formatul unui exemplar: fișierul (pdf, epub…), „fișă” (catalog, fără fișier), „online” (de citit pe site).</summary>
        static string FormatOf(Book v)
        {
            if (v.Access == BookAccess.File && !string.IsNullOrEmpty(v.FileType)) return v.FileType.ToLowerInvariant();
            if (v.Access == BookAccess.Preview) return "previzualizare";
            if (v.Access == BookAccess.Catalog) return "fișă";
            if (v.Access == BookAccess.Borrow) return "împrumut";
            return "online";
        }
    }
}
