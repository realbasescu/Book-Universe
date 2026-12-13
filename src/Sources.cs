using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>
    /// Celelalte biblioteci de pe open-slum.org, folosite pe lângă LibGen:
    ///  • Memory of the World: căutare prin API JSON, fișiere directe;
    ///  • Randombook (libgen.pw/.me/.xyz): căutare și linkuri de descărcare după MD5, prin API;
    ///  • Anna's Archive și welib: căutare și linkuri după MD5, doar dacă site-ul răspunde fără verificare anti-bot;
    ///  • Z-Library: cere cont, deci doar linkuri pentru browser.
    /// Oglinzile fiecărui serviciu se încearcă în ordinea stării de pe open-slum.
    /// </summary>
    public static class Sources
    {
        public static readonly string[] SearchSources = { "LibGen", "Memory of the World", "Randombook", "Anna's Archive", "Internet Archive" };

        static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(20);

        static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : "";
        }

        static IEnumerable<object> Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return new object[0];
            var e = v as IEnumerable;
            if (e == null || v is string) return new[] { v };
            return e.Cast<object>();
        }

        // ------------------------------------------------------------------ Memory of the World
        public static async Task<List<Book>> SearchMotw(string query, string column, CancellationToken ct)
        {
            string field = column == "a" ? "authors" : column == "t" ? "title" : column.Contains(",") ? "all" : null;
            if (field == null) return new List<Book>();   // ISBN, serie, editură: API-ul nu le are
            foreach (var domain in Mirrors.OrderedMotw())
            {
                var r = await Http.GetText("https://" + domain + "/search/" + field + "/" + Uri.EscapeDataString(query.Trim()), ct, ApiTimeout).ConfigureAwait(false);
                if (!r.Ok || Http.IsChallenge(r)) continue;
                var books = new List<Book>();
                try
                {
                    var root = Json().DeserializeObject(r.Body) as Dictionary<string, object>;
                    foreach (var o in Arr(root, "_items"))
                    {
                        var it = o as Dictionary<string, object>;
                        if (it == null) continue;
                        string baseUrl = Str(it, "baseurl").TrimEnd('/');
                        foreach (var fo in Arr(it, "formats"))
                        {
                            var f = fo as Dictionary<string, object>;
                            if (f == null) continue;
                            var b = new Book
                            {
                                Id = Str(it, "_id") + ":" + Str(f, "format"),
                                Title = Html.Text(Str(it, "title")),
                                Publisher = Str(it, "publisher"),
                                FileType = Str(f, "format").ToLowerInvariant(),
                                Source = "Memory of the World",
                                Mirror = domain,
                            };
                            foreach (var a in Arr(it, "authors")) b.Authors.Add(Convert.ToString(a));
                            var y = Regex.Match(Str(it, "pubdate"), @"^\d{4}");
                            if (y.Success && y.Value != "0101") b.Year = int.Parse(y.Value);
                            var langs = Arr(it, "languages").Select(Convert.ToString).ToList();
                            b.Language = string.Join(", ", langs);
                            long size;
                            if (long.TryParse(Str(f, "size"), out size)) b.FileSize = DownloadItem.FormatSize(size);
                            foreach (var idObj in Arr(it, "identifiers"))
                            {
                                var idd = idObj as Dictionary<string, object>;
                                if (idd != null && Str(idd, "scheme") == "isbn") b.Isbn = Str(idd, "code");
                            }
                            string path = Str(f, "dir_path") + Str(f, "file_name");
                            string url = "https://" + domain + baseUrl + "/" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
                            b.DirectUrls.Add(url);
                            if (b.Title.Length > 0) books.Add(b);
                        }
                    }
                }
                catch { continue; }
                Mirrors.WorkingMotw = domain;
                return books;
            }
            throw new Exception("Memory of the World nu răspunde");
        }

        // ------------------------------------------------------------------ Randombook
        public static async Task<List<Book>> SearchRandombook(string query, string topics, CancellationToken ct)
        {
            var collections = new List<string>();
            if (topics.Contains("l")) collections.Add("libgen");
            if (topics.Contains("f")) collections.Add("fiction");
            if (collections.Count == 0) return new List<Book>();
            Exception last = null;
            foreach (var domain in Mirrors.OrderedRandombook())
            {
                try
                {
                    var books = new List<Book>();
                    foreach (var coll in collections)
                    {
                        var r = await Http.GetText("https://" + domain + "/api/search/by-params?query=" + Uri.EscapeDataString(query.Trim()) +
                                                   "&collection=" + coll + "&from=0", ct, ApiTimeout).ConfigureAwait(false);
                        if (!r.Ok || Http.IsChallenge(r)) throw new Exception(domain + ": " + (r.Error ?? "HTTP " + r.Status));
                        var root = Json().DeserializeObject(r.Body) as Dictionary<string, object>;
                        foreach (var o in Arr(root, "books"))
                        {
                            var it = o as Dictionary<string, object>;
                            if (it == null) continue;
                            // id-ul Randombook e numeric; API-ul de linkuri îl acceptă la fel ca pe un MD5
                            string id = (Str(it, "md5").Length == 32 ? Str(it, "md5") : Str(it, "id")).ToLowerInvariant();
                            var b = new Book
                            {
                                Id = id, Title = Html.Text(Str(it, "title")), FileType = Str(it, "fileExtension").ToLowerInvariant(),
                                Language = Str(it, "language"), Publisher = Str(it, "publisher"), Source = "Randombook", Mirror = domain
                            };
                            foreach (var a in Arr(it, "author")) b.Authors.Add(Convert.ToString(a));
                            long size;
                            if (long.TryParse(Str(it, "fileSize"), out size)) b.FileSize = DownloadItem.FormatSize(size);
                            int year;
                            if (int.TryParse(Str(it, "year"), out year) && year > 0) b.Year = year;
                            if (b.Title.Length > 0 && id.Length > 0) books.Add(b);
                        }
                    }
                    Mirrors.WorkingRandombook = domain;
                    return books;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { last = ex; }
            }
            throw new Exception("Randombook nu răspunde" + (last != null ? " (" + last.Message + ")" : ""));
        }

        /// <summary>
        /// Linkurile de descărcare Randombook pentru un MD5 (sau id Randombook). API-ul dă linkuri „?l=…” către
        /// oglinzile sale; fiecare se decodează prin POST /api/decrypt în /api/download?id=…
        /// </summary>
        public static async Task<List<string>> RandombookLinks(string id, CancellationToken ct)
        {
            foreach (var domain in Mirrors.OrderedRandombook())
            {
                var r = await Http.GetText("https://" + domain + "/api/download/links-by-id?id=" + Uri.EscapeDataString(id), ct, ApiTimeout).ConfigureAwait(false);
                if (!r.Ok || Http.IsChallenge(r)) continue;
                var raw = new List<string>();
                try
                {
                    var root = Json().DeserializeObject(r.Body) as Dictionary<string, object>;
                    var result = root != null && root.ContainsKey("result") ? root["result"] as Dictionary<string, object> : null;
                    foreach (var o in Arr(result, "links")) raw.Add(Convert.ToString(o));
                }
                catch { continue; }
                Mirrors.WorkingRandombook = domain;
                var decoded = await Task.WhenAll(raw.Where(u => u.Contains("?l=")).Select(async u =>
                {
                    try
                    {
                        var uri = new Uri(u);
                        string l = Regex.Match(uri.Query, @"[?&]l=([^&]+)").Groups[1].Value;
                        var d = await Http.PostText("https://" + uri.Host + "/api/decrypt?l=" + l, ct, ApiTimeout).ConfigureAwait(false);
                        if (!d.Ok) return null;
                        var js = Json().DeserializeObject(d.Body) as Dictionary<string, object>;
                        string link = Str(js, "downloadLink");
                        return link.Length == 0 ? null : Html.Resolve("https://" + uri.Host + "/", link);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { return null; }
                })).ConfigureAwait(false);
                // linkurile directe (fără „?l=”) care nu sunt pagini de prezentare
                var urls = decoded.Where(x => x != null).ToList();
                urls.AddRange(raw.Where(u => !u.Contains("?l=") && !u.Contains("/md5/")));
                return urls.Distinct().ToList();
            }
            return new List<string>();
        }

        // ------------------------------------------------------------------ Anna's Archive / welib
        static readonly Regex AnnaResult = new Regex("<a[^>]+href=\"/md5/([a-f0-9]{32})\"[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

        public static async Task<List<Book>> SearchAnna(string query, CancellationToken ct)
        {
            var failures = new List<string>();
            foreach (var domain in Mirrors.OrderedAnna())
            {
                var r = await Http.GetText("https://" + domain + "/search?q=" + Uri.EscapeDataString(query.Trim()), ct, ApiTimeout).ConfigureAwait(false);
                if (r.Error != null) { failures.Add(domain + ": " + r.Error); continue; }
                if (!r.Ok || Http.IsChallenge(r)) { failures.Add(domain + ": verificare anti-bot"); continue; }
                var books = new List<Book>();
                var seen = new HashSet<string>();
                foreach (Match m in AnnaResult.Matches(r.Body))
                {
                    string md5 = m.Groups[1].Value.ToLowerInvariant();
                    string inner = m.Groups[2].Value;
                    var h3 = Regex.Match(inner, "<h3[^>]*>(.*?)</h3>", RegexOptions.Singleline);
                    string title = Html.Text(h3.Success ? h3.Groups[1].Value : inner);
                    if (title.Length == 0 || !seen.Add(md5)) continue;
                    var b = new Book { Id = md5, Title = title, Source = "Anna's Archive", Mirror = domain };
                    var meta = Regex.Match(Html.Text(inner), @"\b(pdf|epub|mobi|azw3|djvu|fb2|cbz|cbr|txt|doc|rtf)\b", RegexOptions.IgnoreCase);
                    if (meta.Success) b.FileType = meta.Value.ToLowerInvariant();
                    var size = Regex.Match(Html.Text(inner), @"\d+(?:\.\d+)?\s?(?:KB|MB|GB)", RegexOptions.IgnoreCase);
                    if (size.Success) b.FileSize = size.Value;
                    var italic = Regex.Match(inner, "<div[^>]*italic[^>]*>(.*?)</div>", RegexOptions.Singleline);
                    if (italic.Success) b.Authors.Add(Html.Text(italic.Groups[1].Value));
                    books.Add(b);
                }
                Mirrors.WorkingAnna = domain;
                return books;
            }
            throw new Exception("Anna's Archive / welib cer verificare anti-bot sau nu răspund (" + string.Join("; ", failures.Take(3)) + ")");
        }

        /// <summary>Linkurile externe de pe pagina /md5/ a Anna's Archive (când pagina se poate citi fără verificare).</summary>
        public static async Task<List<string>> AnnaLinks(string md5, CancellationToken ct)
        {
            foreach (var domain in Mirrors.OrderedAnna().Take(4))
            {
                string page = "https://" + domain + "/md5/" + md5;
                var r = await Http.GetText(page, ct, ApiTimeout).ConfigureAwait(false);
                if (!r.Ok || Http.IsChallenge(r)) continue;
                var urls = new List<string>();
                foreach (Match m in Regex.Matches(r.Body, "href=\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                    if (href.Contains("/slow_download/") || href.Contains("/fast_download/")) continue;  // cer verificare/cont
                    bool useful = href.Contains("/ipfs/") || href.Contains("get.php?md5=") || href.Contains("/main/" + md5)
                                  || Regex.IsMatch(href, @"\.(pdf|epub|mobi|azw3|djvu|fb2)(\?|$)", RegexOptions.IgnoreCase);
                    if (!useful) continue;
                    string abs = Html.Resolve(page, href);
                    if (abs != null && abs.StartsWith("http") && !urls.Contains(abs)) urls.Add(abs);
                }
                Mirrors.WorkingAnna = domain;
                return urls;
            }
            return new List<string>();
        }

        // ------------------------------------------------------------------ Internet Archive (archive.org)
        public const string ArchiveSource = "Internet Archive";

        /// <summary>
        /// Cărți de pe archive.org care se pot descărca liber (fără cele „de împrumutat”, care cer cont).
        /// Fișierul exact (PDF/EPUB/DjVu) se alege la descărcare, din lista fișierelor documentului.
        /// </summary>
        public static async Task<List<Book>> SearchArchive(string query, string column, int rows, CancellationToken ct)
        {
            string q = Regex.Replace(query.Trim(), @"[^\p{L}\p{N}\s'\-]", " ").Trim();
            if (q.Length == 0) return new List<Book>();
            string terms = "(" + q + ")";
            string field = column == "t" || column == "s" ? "title:" + terms : column == "a" ? "creator:" + terms
                         : column == "i" ? "isbn:" + terms : column == "p" ? "publisher:" + terms : terms;
            string lucene = field + " AND mediatype:texts AND NOT access-restricted-item:true";
            string url = "https://archive.org/advancedsearch.php?q=" + Uri.EscapeDataString(lucene) +
                         "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=year&fl%5B%5D=language&fl%5B%5D=format&fl%5B%5D=publisher" +
                         "&rows=" + rows + "&output=json";
            var r = await Http.GetText(url, ct, ApiTimeout).ConfigureAwait(false);
            if (!r.Ok) throw new Exception("archive.org nu răspunde (" + (r.Error ?? "HTTP " + r.Status) + ")");
            var root = Json().DeserializeObject(r.Body) as Dictionary<string, object>;
            var resp = root != null && root.ContainsKey("response") ? root["response"] as Dictionary<string, object> : null;
            var books = new List<Book>();
            foreach (var o in Arr(resp, "docs"))
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                var formats = Arr(d, "format").Select(x => Convert.ToString(x)).ToList();
                string type = formats.Any(f => f == "Text PDF" || f == "PDF") ? "pdf" : formats.Contains("EPUB") ? "epub"
                            : formats.Any(f => f == "DjVu") ? "djvu" : null;
                if (type == null) continue;   // fără fișier de carte (doar scanări brute / metadate)
                var b = new Book
                {
                    Id = "ia:" + Str(d, "identifier"), Title = Html.Text(string.Join(" ", Arr(d, "title").Select(Convert.ToString))),
                    FileType = type, Source = ArchiveSource, Mirror = "archive.org",
                    Language = string.Join(", ", Arr(d, "language").Select(Convert.ToString)),
                    Publisher = string.Join(", ", Arr(d, "publisher").Select(Convert.ToString)),
                };
                // fără datele de viață („Leibniz, Gottfried Wilhelm, Freiherr von, 1646-1716”) și doar primii trei
                foreach (var a in Arr(d, "creator").Take(3))
                    b.Authors.Add(Regex.Replace(Convert.ToString(a), @",?\s*\d{4}\s*-\s*(\d{4})?\.?\s*$", "").Trim());
                var y = Regex.Match(Str(d, "year"), @"\d{4}");
                if (y.Success) b.Year = int.Parse(y.Value);
                if (b.Title.Length > 0) books.Add(b);
            }
            return books;
        }

        /// <summary>Linkul direct al fișierului (PDF/EPUB/DjVu) dintr-un document archive.org.</summary>
        public static async Task<List<string>> ArchiveLinks(Book book, CancellationToken ct)
        {
            string id = book.Id.Substring(3);
            var r = await Http.GetText("https://archive.org/metadata/" + Uri.EscapeDataString(id) + "/files", ct, ApiTimeout).ConfigureAwait(false);
            if (!r.Ok) return new List<string>();
            var root = Json().DeserializeObject(r.Body) as Dictionary<string, object>;
            string ext = "." + (book.FileType ?? "pdf");
            var files = Arr(root, "result").OfType<Dictionary<string, object>>()
                .Where(f => Str(f, "name").EndsWith(ext, StringComparison.OrdinalIgnoreCase) && Str(f, "private") != "true")
                // „Text PDF” e scanarea cu text recunoscut; restul (ex. *_bw.pdf) sunt variante
                .OrderBy(f => Str(f, "format") == "Text PDF" || Str(f, "format") == "EPUB" || Str(f, "format") == "DjVu" ? 0 : 1)
                .ThenBy(f => Str(f, "source") == "original" ? 0 : 1)
                .Select(f => "https://archive.org/download/" + Uri.EscapeDataString(id) + "/" +
                             string.Join("/", Str(f, "name").Split('/').Select(Uri.EscapeDataString)))
                .ToList();
            return files;
        }

        // ------------------------------------------------------------------ toate linkurile pentru o carte
        public class BookLinks
        {
            public List<string> Urls = new List<string>();
            public List<string> BrowserPages = new List<string>();   // pagini de deschis manual, cea mai bună prima
            public List<string> Notes = new List<string>();
        }

        /// <summary>
        /// Adună linkurile de descărcare pentru o carte de la toate sursele, în paralel. Ordinea finală o decide
        /// DownloadManager după vitezele învățate.
        /// </summary>
        public static async Task<BookLinks> ResolveAll(Book book, CancellationToken ct)
        {
            var res = new BookLinks();
            res.Urls.AddRange(book.DirectUrls);
            if (!book.HasMd5)
            {
                if (book.Source == ArchiveSource)
                {
                    var ia = await SafeRun(() => ArchiveLinks(book, ct)).ConfigureAwait(false);
                    if (ia != null) res.Urls.AddRange(ia);
                    res.Notes.Add("archive.org: " + (ia == null ? "eroare" : ia.Count + " fișiere"));
                }
                if (book.Source == "Randombook")
                {
                    var rb = await SafeRun(() => RandombookLinks(book.Id, ct)).ConfigureAwait(false);
                    if (rb != null) res.Urls.AddRange(rb);
                    res.BrowserPages.Add("https://" + Mirrors.OrderedRandombook().First() + "/book/" + book.Id);
                }
                if (book.InfoUrl != null) res.BrowserPages.Add(book.InfoUrl);
                if (book.Source != "Web") res.BrowserPages.AddRange(BrowserPagesFor(book));
                return res;
            }

            var lgTask = SafeRun(() => LibGen.GetAllDownloadLinks(book, ct));
            var rbTask = SafeRun(() => RandombookLinks(book.Id, ct));
            var aaTask = SafeRun(() => AnnaLinks(book.Id, ct));
            await Task.WhenAll(lgTask, rbTask, aaTask).ConfigureAwait(false);

            if (lgTask.Result != null)
                foreach (var l in lgTask.Result)
                {
                    foreach (var u in l.All()) if (!res.Urls.Contains(u)) res.Urls.Add(u);
                    if (res.BrowserPages.Count == 0) res.BrowserPages.Add(l.AdsPage);
                }
            res.Notes.Add("LibGen: " + (lgTask.Result == null ? "eroare" : lgTask.Result.Count + " oglinzi cu linkuri"));
            if (rbTask.Result != null) foreach (var u in rbTask.Result) if (!res.Urls.Contains(u)) res.Urls.Add(u);
            res.Notes.Add("Randombook: " + (rbTask.Result == null ? "eroare" : rbTask.Result.Count + " linkuri"));
            if (aaTask.Result != null) foreach (var u in aaTask.Result) if (!res.Urls.Contains(u)) res.Urls.Add(u);
            res.Notes.Add("Anna's Archive: " + (aaTask.Result == null || aaTask.Result.Count == 0 ? "indisponibil fără browser" : aaTask.Result.Count + " linkuri"));

            res.BrowserPages.AddRange(BrowserPagesFor(book));
            return res;
        }

        /// <summary>Paginile cărții pe toate serviciile, pentru descărcare manuală din browser.</summary>
        public static List<string> BrowserPagesFor(Book book)
        {
            var pages = new List<string>();
            if (book.Source == ArchiveSource && book.Id.StartsWith("ia:")) pages.Add("https://archive.org/details/" + book.Id.Substring(3));
            if (book.HasMd5)
            {
                pages.Add("https://" + (book.Source == "LibGen" && book.Mirror != null ? book.Mirror : Mirrors.OrderedLibGen().First()) + "/ads.php?md5=" + book.Id);
                pages.Add("https://" + Mirrors.OrderedAnna().First() + "/md5/" + book.Id);
                pages.Add("https://" + Mirrors.OrderedRandombook().First() + "/book/" + book.Id);
            }
            string q = Uri.EscapeDataString((book.Title + " " + (book.Authors.Count > 0 ? book.Authors[0] : "")).Trim());
            pages.Add("https://" + Mirrors.OrderedZLib().First() + "/s/" + q);
            return pages;
        }

        static async Task<T> SafeRun<T>(Func<Task<T>> f) where T : class
        {
            try { return await f().ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        // ------------------------------------------------------------------ alte fișiere ale aceleiași cărți
        static string Norm(string s)
        {
            s = StoreSearch.Fold(s ?? "");
            s = Regex.Replace(s, @"\(.*?\)|\[.*?\]", " ");
            s = Regex.Replace(s, @"[^a-z0-9 ]", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static string Surname(Book b)
        {
            if (b.Authors.Count == 0) return "";
            var parts = Norm(b.Authors[0]).Split(' ').Where(p => p.Length > 1).ToList();
            return parts.Count == 0 ? "" : parts.OrderByDescending(p => p.Length).First();
        }

        /// <summary>
        /// Fișiere din aceleași rezultate care sunt aceeași carte (titlu și autor la fel), de preferat în același format.
        /// Se folosesc doar dacă fișierul cerut nu se poate descărca de nicăieri.
        /// </summary>
        public static List<Book> Equivalents(Book book, IEnumerable<Book> pool)
        {
            string t = Norm(book.Title), a = Surname(book);
            if (t.Length < 3) return new List<Book>();
            return pool.Where(x => x != book && x.Id != book.Id && Norm(x.Title) == t
                                   && (a.Length == 0 || Norm(x.AuthorsText).Contains(a)))
                       .OrderBy(x => string.Equals(x.FileType, book.FileType, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                       .ThenBy(x => x.Source == "LibGen" ? 0 : 1)
                       .Take(4).ToList();
        }
    }
}
