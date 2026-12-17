using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    public class Book
    {
        public string Id;          // MD5, 32 caractere hex
        public string Title;
        public List<string> Authors = new List<string>();
        public string Publisher = "";
        public int? Year;
        public string Language = "";
        public string FileSize = "";
        public string FileType = "";
        public string Mirror;      // oglinda de pe care a venit rezultatul
        public string Source = "LibGen";               // LibGen, Memory of the World, Randombook, Anna's Archive
        public List<string> DirectUrls = new List<string>();   // linkuri directe cunoscute din căutare (ex. Memory of the World)
        public string Isbn = "";
        // Căutarea tematică și cea avansată aduc și cărți fără fișier (doar fișa din catalog) sau pagini web.
        public string Access = BookAccess.File;   // vezi BookAccess
        public string InfoUrl;                    // pagina cărții (catalog, bibliotecă digitală, pagină web)
        public string Note = "";                  // ex. „text, fără paginație” sau „verificat: PDF, 2,1 MB”
        public string FileCheck;                  // pentru fișele din catalog: rezultatul căutării de fișiere
        public List<Book> Files;                  // fișierele găsite pentru o fișă din catalog
        public bool StrictWeb;                    // fișier găsit pe web: se acceptă doar formate de carte, cu scanare antivirus
        public int Rank;                          // ordinea relevanței la sursă
        public List<Book> Variants;               // aceeași carte din mai multe surse (Relevance.Group): toate variantele, cea afișată prima
        public int Pages = -1;                    // numărul de pagini, când se știe (PDF verificat, catalog)
        public string WorkId = "";                // identificatorul operei (de ex. /works/OL...W din Open Library)
        public List<string> Isbns = new List<string>();

        public string AuthorsText { get { return string.Join(", ", Authors); } }

        /// <summary>O copie a rezultatului, fără variante (pentru lista de variante a unui rând grupat).</summary>
        public Book Copy() { var c = (Book)MemberwiseClone(); c.Variants = null; return c; }

        /// <summary>Id-ul e un MD5 (LibGen, Anna's Archive, Randombook): se pot cere linkuri de la toate oglinzile.</summary>
        public bool HasMd5 { get { return Id != null && Regex.IsMatch(Id, "^[a-f0-9]{32}$"); } }

        public string SuggestedFileName()
        {
            var sb = new StringBuilder();
            if (Authors.Count > 0) sb.Append(Authors[0]).Append(" - ");
            sb.Append(Title);
            if (Year.HasValue) sb.Append(" (").Append(Year.Value).Append(")");
            string ext = string.IsNullOrEmpty(FileType) ? "bin" : FileType.ToLowerInvariant();
            return FileNames.Sanitize(sb.ToString()) + "." + ext;
        }
    }

    /// <summary>Cum se poate obține o carte din rezultate.</summary>
    public static class BookAccess
    {
        public const string File = "fișier";            // se descarcă direct
        public const string Free = "liber online";      // bibliotecă digitală, domeniu public
        public const string Borrow = "împrumut online"; // Open Library / archive.org, cere cont
        public const string Catalog = "doar fișă";      // există cartea, fișierul trebuie căutat
        public const string Page = "pagină web";        // pagină găsită pe web, de verificat în browser
        public const string Preview = "previzualizare"; // doar un fragment (câteva pagini), nu cartea întreagă
    }

    public class SearchOutcome
    {
        public List<Book> Books = new List<Book>();
        public string Mirror;
        public List<string> Failures = new List<string>();
    }

    public class DownloadLinks
    {
        public string Mirror;
        public string AdsPage;          // pagina cu butonul GET (pentru browser)
        public string GetPhp;           // link libgen get.php (cheia expiră)
        public List<string> Ipfs = new List<string>();
        public List<string> All()
        {
            var l = new List<string>();
            if (GetPhp != null) l.Add(GetPhp);
            l.AddRange(Ipfs);
            return l;
        }
    }

    /// <summary>Căutare și linkuri de descărcare de pe LibGen (port al searchBooks / getDownloadUrls).</summary>
    public static class LibGen
    {
        public static readonly string[][] Columns =
        {
            new[] { "Titlu", "t" },
            new[] { "Autor", "a" },
            new[] { "ISBN", "i" },
            new[] { "Serie", "s" },
            new[] { "Editură", "p" },
            new[] { "Oriunde", "t,a,s,y,p,i" },
        };

        public static readonly string[][] Topics =
        {
            new[] { "Non-ficțiune (LibGen)", "l" },
            new[] { "Ficțiune", "f" },
            new[] { "Ficțiune rusă", "r" },
            new[] { "Benzi desenate", "c" },
            new[] { "Reviste", "m" },
            new[] { "Toate colecțiile", "l,f,r,c,m" },
        };

        // Coloanele tabelului #tablelibgen din index.php (vizualizarea „files”).
        const int ColTitle = 0, ColAuthors = 1, ColPublisher = 2, ColYear = 3, ColLanguage = 4,
                  ColSize = 6, ColExt = 7, ColMirrors = 8;

        public static string BuildQuery(string query, string columns, string topics, int results)
        {
            var sb = new StringBuilder();
            sb.Append("index.php?req=").Append(Uri.EscapeDataString(query.Trim()));
            foreach (var c in columns.Split(',')) sb.Append("&columns%5B%5D=").Append(c);
            sb.Append("&objects%5B%5D=f");
            foreach (var t in topics.Split(',')) sb.Append("&topics%5B%5D=").Append(t);
            sb.Append("&res=").Append(results);
            return sb.ToString();
        }

        static readonly TimeSpan HedgeDelay = TimeSpan.FromSeconds(6);
        /// <summary>Rândurile unei pagini de rezultate LibGen.</summary>
        public const int PageSize = 25;

        /// <summary>Toate colecțiile LibGen (non-ficțiune, ficțiune, ficțiune rusă, benzi desenate, reviste): căutarea generală.</summary>
        public const string AllTopics = "l,f,r,c,m";

        public static async Task<SearchOutcome> Search(string query, string columns, string topics, int results,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Scrie ceva de căutat.");
            var outcome = new SearchOutcome();
            string path = BuildQuery(query, columns, topics, results);

            // Oglinzile se încearcă în ordine, dar una care nu răspunde nu blochează căutarea 30 de secunde:
            // dacă nu a răspuns în HedgeDelay, pornește și următoarea, în paralel; câștigă primul răspuns bun.
            var mirrors = Mirrors.OrderedLibGen();
            using (var all = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var running = new Dictionary<Task<HttpResult>, string>();
                int next = 0;
                Action startNext = () =>
                {
                    string m = mirrors[next++];
                    running[Http.GetText("https://" + m + "/" + path, all.Token)] = m;
                };
                startNext();
                while (running.Count > 0)
                {
                    var delay = next < mirrors.Count ? Task.Delay(HedgeDelay, all.Token) : Task.Delay(Timeout.Infinite, all.Token);
                    var done = await Task.WhenAny(running.Keys.Cast<Task>().Concat(new[] { delay })).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (done == delay) { startNext(); continue; }
                    var task = (Task<HttpResult>)done;
                    string mirror = running[task];
                    running.Remove(task);
                    HttpResult r;
                    try { r = task.Result; }
                    catch (AggregateException ex) { r = new HttpResult { Error = Http.Inner(ex).Message }; }
                    string fail = r.Error ?? (Http.IsChallenge(r) ? "verificare anti-bot" : !r.Ok ? "HTTP " + r.Status
                                  : !r.Body.Contains("tablelibgen") && !r.Body.Contains("index.php") ? "pagină neașteptată" : null);
                    if (fail != null)
                    {
                        outcome.Failures.Add(mirror + ": " + fail);
                        if (next < mirrors.Count) startNext();   // a căzut: următoarea pornește imediat
                        continue;
                    }
                    all.Cancel();   // oprește cererile rămase
                    outcome.Books = ParseSearchResults(r.Body);
                    // LibGen trimite 25 de rânduri pe pagină oricât ar cere „res”: pentru 50 sau 100 se cer și paginile următoare
                    if (outcome.Books.Count >= PageSize && results > PageSize)
                    {
                        var more = Enumerable.Range(2, (results + PageSize - 1) / PageSize - 1)
                            .Select(pg => Http.GetText("https://" + mirror + "/" + path + "&page=" + pg, ct)).ToList();
                        try { await Task.WhenAll(more).ConfigureAwait(false); } catch { }
                        var ids = new HashSet<string>(outcome.Books.Select(x => x.Id));
                        foreach (var t in more)
                        {
                            if (t.Status != TaskStatus.RanToCompletion || !t.Result.Ok) continue;
                            foreach (var b in ParseSearchResults(t.Result.Body)) if (ids.Add(b.Id)) outcome.Books.Add(b);
                        }
                    }
                    foreach (var b in outcome.Books) b.Mirror = mirror;
                    outcome.Mirror = mirror;
                    Mirrors.WorkingLibGen = mirror;
                    return outcome;
                }
            }
            throw new Exception("Nicio oglindă LibGen nu a răspuns:\n" + string.Join("\n", outcome.Failures));
        }

        static readonly Regex RowRx = new Regex(@"<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        static readonly Regex CellRx = new Regex(@"<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        static readonly Regex Md5Rx = new Regex(@"ads\.php\?md5=([a-fA-F0-9]{32})");
        // Atributul title al linkului conține „<br>”, deci pornim de la href (care vine ultimul).
        static readonly Regex TitleRx = new Regex("href=\"edition\\.php[^\"]*\"[^>]*>(.*?)</a>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        static readonly Regex ItalicRx = new Regex(@"<i\b[^>]*>.*?</i>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

        public static List<Book> ParseSearchResults(string html)
        {
            var books = new List<Book>();
            var seen = new HashSet<string>();
            int t = html.IndexOf("id=\"tablelibgen\"", StringComparison.Ordinal);
            if (t < 0) return books;
            int tb = html.IndexOf("<tbody", t, StringComparison.OrdinalIgnoreCase);
            if (tb < 0) return books;
            int end = html.IndexOf("</table>", tb, StringComparison.OrdinalIgnoreCase);
            string body = end > 0 ? html.Substring(tb, end - tb) : html.Substring(tb);

            foreach (Match row in RowRx.Matches(body))
            {
                var cells = CellRx.Matches(row.Groups[1].Value).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
                if (cells.Count <= ColMirrors) continue;
                var book = ParseRow(cells);
                if (book != null && seen.Add(book.Id)) books.Add(book);
            }
            return books;
        }

        static Book ParseRow(List<string> cells)
        {
            var md5 = Md5Rx.Match(cells[ColMirrors]);
            // Titlul e primul link „edition.php”; <i> din el conține ediția/volumul, care nu face parte din titlu.
            var tm = TitleRx.Match(cells[ColTitle]);
            if (!md5.Success || !tm.Success) return null;
            string title = Html.Text(ItalicRx.Replace(tm.Groups[1].Value, ""));
            if (title.Length == 0) return null;

            var b = new Book();
            b.Id = md5.Groups[1].Value.ToLowerInvariant();
            b.Title = title;
            b.Publisher = Html.Text(cells[ColPublisher]);
            b.Authors = AuthorParser.Parse(Html.Text(cells[ColAuthors]), b.Publisher);
            var y = Regex.Match(Html.Text(cells[ColYear]), @"\b\d{4}\b");
            if (y.Success) b.Year = int.Parse(y.Value);
            b.Language = Html.Text(cells[ColLanguage]);
            b.FileSize = Html.Text(cells[ColSize]);
            b.FileType = Html.Text(cells[ColExt]).ToLowerInvariant();
            return b;
        }

        /// <summary>
        /// Linkurile de descărcare pentru o carte. Linkul get.php are o cheie care expiră,
        /// deci se cere chiar înainte de descărcare.
        /// </summary>
        /// <summary>
        /// Linkurile de pe toate oglinzile LibGen, cerute în paralel. Fiecare oglindă dă o cheie get.php proprie;
        /// adesea duc la același server de fișiere, dar dacă unul cade, celelalte rămân în listă.
        /// </summary>
        public static async Task<List<DownloadLinks>> GetAllDownloadLinks(Book book, CancellationToken ct)
        {
            var order = Mirrors.OrderedLibGen();
            if (book.Mirror != null && order.Remove(book.Mirror)) order.Insert(0, book.Mirror);
            var tasks = order.Select(async mirror =>
            {
                string md5 = Uri.EscapeDataString(book.Id);
                string adsUrl = "https://" + mirror + "/ads.php?md5=" + md5;
                string fileUrl = "https://" + mirror + "/file.php?md5=" + md5;
                var ads = await Http.GetText(adsUrl, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                var file = await Http.GetText(fileUrl, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                var links = new DownloadLinks { Mirror = mirror, AdsPage = adsUrl };
                if (ads.Ok && !Http.IsChallenge(ads)) links.GetPhp = ParseGetPhpUrl(ads.Body, adsUrl);
                if (file.Ok && !Http.IsChallenge(file)) links.Ipfs = ParseIpfsUrls(file.Body);
                return links;
            }).ToList();
            var all = await Task.WhenAll(tasks).ConfigureAwait(false);
            return all.Where(l => l.All().Count > 0).ToList();
        }

        public static async Task<DownloadLinks> GetDownloadLinks(Book book, CancellationToken ct)
        {
            var failures = new List<string>();
            var order = Mirrors.OrderedLibGen();
            if (book.Mirror != null) { order.Remove(book.Mirror); order.Insert(0, book.Mirror); }

            foreach (string mirror in order)
            {
                ct.ThrowIfCancellationRequested();
                string md5 = Uri.EscapeDataString(book.Id);
                string adsUrl = "https://" + mirror + "/ads.php?md5=" + md5;
                string fileUrl = "https://" + mirror + "/file.php?md5=" + md5;
                var adsTask = Http.GetText(adsUrl, ct);
                var fileTask = Http.GetText(fileUrl, ct);
                await Task.WhenAll(adsTask, fileTask);
                var ads = adsTask.Result;
                var file = fileTask.Result;

                var links = new DownloadLinks();
                links.Mirror = mirror;
                links.AdsPage = adsUrl;
                if (ads.Ok && !Http.IsChallenge(ads)) links.GetPhp = ParseGetPhpUrl(ads.Body, adsUrl);
                if (file.Ok && !Http.IsChallenge(file)) links.Ipfs = ParseIpfsUrls(file.Body);

                if (links.All().Count > 0) return links;
                failures.Add(mirror + ": " + (ads.Error ?? ("HTTP " + ads.Status)));
            }
            throw new Exception("Nu am găsit linkuri de descărcare:\n" + string.Join("\n", failures));
        }

        public static string ParseGetPhpUrl(string html, string pageUrl)
        {
            foreach (Match m in Regex.Matches(html, "<a\\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string href = Html.Attr(m.Value, "href");
                if (href != null && href.Contains("get.php")) return Html.Resolve(pageUrl, href);
            }
            return null;
        }

        /// <summary>Gateway-urile IPFS de pe file.php; IPFS.io primul, ca în proiectul original.</summary>
        public static List<string> ParseIpfsUrls(string html)
        {
            var result = new List<string>();
            foreach (Match m in Regex.Matches(html, "<a\\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string title = Html.Attr(m.Value, "title") ?? "";
                string href = Html.Attr(m.Value, "href");
                if (href == null || !href.Contains("/ipfs/") || !title.ToLowerInvariant().Contains("ipfs")) continue;
                if (href.Contains("localhost") || href.Contains("127.0.0.1") || href.Contains("cloudflare-ipfs.com")) continue;
                string abs;
                try { abs = new Uri(href).AbsoluteUri; } catch { continue; }
                if (title == "IPFS.io") result.Insert(0, abs);
                else if (!result.Contains(abs)) result.Add(abs);
            }
            return result;
        }
    }
}
