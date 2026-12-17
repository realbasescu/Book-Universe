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
                        if (root == null) throw new Exception(domain + ": răspuns neașteptat");
                        // API-ul pune cărțile în „result.books” (versiunile vechi: direct în „books”)
                        var holder = root.ContainsKey("result") && root["result"] is Dictionary<string, object> ? (Dictionary<string, object>)root["result"] : root;
                        if (!holder.ContainsKey("books")) throw new Exception(domain + ": răspuns fără listă de cărți");
                        foreach (var o in Arr(holder, "books"))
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
        /// <summary>
        /// Căutarea în Anna's Archive. Site-ul trece de obicei vizitatorii printr-o verificare automată (DDoS-Guard,
        /// „Checking your browser…”), pe care un browser adevărat o trece singur în câteva secunde: atunci pagina se
        /// încarcă în browserul intern, ca în Edge. O verificare care cere omului să rezolve ceva nu se ocolește.
        /// </summary>
        public static async Task<List<Book>> SearchAnna(string query, CancellationToken ct)
        {
            var failures = new List<string>();
            var tokens = StoreSearch.Tokens(query);
            // după ISBN: numărul nu apare în titlu, deci rândurile nu se filtrează după cuvinte (Anna's caută ISBN-ul exact)
            var filter = StoreSearch.IsIsbn(query) ? new List<string>() : tokens;
            int rendered = 0;
            foreach (var domain in Mirrors.OrderedAnna())
            {
                string url = "https://" + domain + "/search?q=" + Uri.EscapeDataString(query.Trim());
                var r = await Http.GetText(url, ct, ApiTimeout).ConfigureAwait(false);
                List<Book> books = r.Error == null && r.Ok && !Http.IsChallenge(r) ? ParseAnna(r.Body, domain, filter) : null;
                if (books == null && r.Error == null && PageRenderer.Enabled && rendered < 2)
                {
                    rendered++;
                    var rr = await PageRenderer.Render(url, tokens, ct, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
                    if (rr.Error == null && rr.Ok) books = ParseAnna(rr.Body, domain, filter);
                    if (books == null) { failures.Add(domain + ": " + (rr.Error ?? "verificare anti-bot (și în browserul intern)")); continue; }
                }
                if (books == null) { failures.Add(domain + ": " + (r.Error ?? (Http.IsChallenge(r) || !r.Ok ? "verificare anti-bot" : "pagină de rezultate necunoscută"))); continue; }
                Mirrors.WorkingAnna = domain;
                return books;
            }
            throw new Exception("Anna's Archive / welib cer verificare anti-bot sau nu răspund (" + string.Join("; ", failures.Take(3)) + ")");
        }

        static readonly Regex AnnaRow = new Regex(@"<div class=""flex\s+pt-3 pb-3 border-b[^""]*"">", RegexOptions.IgnoreCase);
        static readonly Regex AnnaTitle = new Regex(@"<a href=""/md5/([a-f0-9]{32})""[^>]*\bjs-vim-focus\b[^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase);

        /// <summary>
        /// Rezultatele din pagina de căutare Anna's Archive (fiecare rând: titlu, autor, editură și linia „Italian [it] · PDF · 11.1MB · 2001”).
        /// null = pagina nu e o pagină de rezultate (verificare, eroare). Banda cu descărcările recente de sus nu se ia în seamă,
        /// iar rezultatele fără cuvintele căutate în titlu, autor sau numele fișierului (potriviri doar în descriere) se lasă deoparte.
        /// </summary>
        public static List<Book> ParseAnna(string html, string domain, List<string> tokens)
        {
            if (string.IsNullOrEmpty(html)) return null;
            html = Regex.Replace(html, @"<!--[\s\S]*?-->", " ");
            var starts = AnnaRow.Matches(html).Cast<Match>().Select(m => m.Index).ToList();
            if (starts.Count == 0)
            {
                // fără rânduri: o pagină de rezultate goală are totuși lista (sau mesajul „nimic găsit”)
                bool resultsPage = html.Contains("js-aarecord-list-outer") || Regex.IsMatch(html, @"No files found|Nu s-au găsit fișiere|0 results", RegexOptions.IgnoreCase);
                if (!resultsPage) return null;
                // pagina are rezultate, dar în altă formă: rândurile încep la linkul titlului
                starts = AnnaTitle.Matches(html).Cast<Match>().Select(m => m.Index).ToList();
            }
            var books = new List<Book>();
            var seen = new HashSet<string>();
            for (int i = 0; i < starts.Count; i++)
            {
                int end = i + 1 < starts.Count ? starts[i + 1] : Math.Min(html.Length, starts[i] + 12000);
                string row = html.Substring(starts[i], end - starts[i]);
                var tm = AnnaTitle.Match(row);
                if (!tm.Success) continue;
                string md5 = tm.Groups[1].Value.ToLowerInvariant();
                string title = Html.Text(tm.Groups[2].Value).Trim();
                if (title.Length == 0 || !seen.Add(md5)) continue;
                var b = new Book { Id = md5, Title = title, Source = "Anna's Archive", Mirror = domain };
                var au = Regex.Match(row, @"<a[^>]*>\s*<span class=""[^""]*mdi--user-edit[^""]*""[^>]*></span>([\s\S]*?)</a>");
                if (au.Success) { string a = Html.Text(au.Groups[1].Value).Trim(); if (a.Length > 0 && !a.Equals("Author Unknown", StringComparison.OrdinalIgnoreCase)) b.Authors.Add(a); }
                var pub = Regex.Match(row, @"<a[^>]*>\s*<span class=""[^""]*mdi--company[^""]*""[^>]*></span>([\s\S]*?)</a>");
                if (pub.Success) b.Publisher = Html.Text(pub.Groups[1].Value).Trim();
                string path = Html.Text(Regex.Match(row, @"<div class=""[^""]*font-mono[^""]*"">([\s\S]*?)</div>").Groups[1].Value);
                var meta = Regex.Match(row, @"<div class=""[^""]*font-semibold text-sm[^""]*"">([\s\S]*?)(?:<a\b|</div>)");
                string line = meta.Success ? Html.Text(meta.Groups[1].Value) : "";
                var codes = Regex.Matches(line, @"\[([a-z]{2,3})(?:-[A-Za-z]+)?\]").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
                b.Language = string.Join(", ", codes);
                foreach (var part in line.Split('·').Select(x => x.Trim()))
                {
                    if (Regex.IsMatch(part, @"^(pdf|epub|mobi|azw3|djvu|fb2|cbz|cbr|txt|doc|docx|rtf|chm|lit)$", RegexOptions.IgnoreCase)) b.FileType = part.ToLowerInvariant();
                    else if (Regex.IsMatch(part, @"^\d+(?:\.\d+)?\s?(?:KB|MB|GB)$", RegexOptions.IgnoreCase)) b.FileSize = part;
                    else if (Regex.IsMatch(part, @"^(1[4-9]|20)\d\d$")) b.Year = int.Parse(part);
                }
                if (tokens.Count > 0)
                {
                    string f = StoreSearch.Fold(title + " " + b.AuthorsText + " " + b.Publisher + " " + path);
                    int n = tokens.Count(t => StoreSearch.HasTerm(f, t));
                    if (n < Math.Max(1, (int)Math.Ceiling(tokens.Count * 0.5))) continue;
                }
                books.Add(b);
            }
            return books;
        }

        /// <summary>Linkurile externe de pe pagina /md5/ a Anna's Archive (când pagina se poate citi fără verificare).</summary>
        public static async Task<List<string>> AnnaLinks(string md5, CancellationToken ct)
        {
            bool triedRender = false;
            foreach (var domain in Mirrors.OrderedAnna().Take(4))
            {
                string page = "https://" + domain + "/md5/" + md5;
                var r = await Http.GetText(page, ct, ApiTimeout).ConfigureAwait(false);
                if (r.Error == null && (!r.Ok || Http.IsChallenge(r)) && PageRenderer.Enabled && !triedRender)
                {
                    // verificarea automată „Checking your browser…” trece singură în browserul intern
                    triedRender = true;
                    var rr = await PageRenderer.Render(page, new[] { md5.Substring(0, 8) }, ct, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
                    if (rr.Error == null && rr.Ok && rr.Body.Contains(md5)) r = rr;
                }
                if (!r.Ok || (Http.IsChallenge(r) && !r.Body.Contains("/md5/" + md5))) continue;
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
                if (urls.Count == 0)
                    urls.AddRange(ExtractGenericDownloadLinks(r.Body, page, md5));
                Mirrors.WorkingAnna = domain;
                return urls;
            }
            return new List<string>();
        }

        // ------------------------------------------------------------------ extractor generic pentru oglinzi noi de pe open-slum.org

        static readonly Regex GenericLinkRx = new Regex(@"<a\b[^>]*href\s*=\s*[""']([^""']+)[""'][^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase);
        static readonly Regex GenericFormRx = new Regex(@"<form\b[^>]*action\s*=\s*[""']([^""']+)[""'][^>]*>", RegexOptions.IgnoreCase);
        static readonly Regex GenericMetaRefreshRx = new Regex(@"http-equiv\s*=\s*[""']refresh[""'][^>]*url\s*=\s*([^""';\s>]+)", RegexOptions.IgnoreCase);
        static readonly Regex GenericDataAttrRx = new Regex(@"data-(?:url|download|href)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
        static readonly Regex GenericJsonUrlRx = new Regex(@"""(?:downloadLink|download_url|direct_url|file_url)""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
        static readonly Regex GenericIpfsCidRx = new Regex(@"""ipfs_cid""\s*:\s*""([a-zA-Z0-9]{40,})""", RegexOptions.IgnoreCase);

        static int ScoreGenericCandidate(string absUrl, string anchorText, string md5)
        {
            if (string.IsNullOrEmpty(absUrl) || !absUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return -1;
            string low = absUrl.ToLowerInvariant();
            if (low.Contains("/slow_download/") || low.Contains("/fast_download/") || low.Contains("login") ||
                low.Contains("register") || low.Contains("signup") || low.Contains("donate") || low.Contains("account") ||
                low.Contains("javascript:") || low.StartsWith("magnet:") || low.Contains(".torrent"))
                return -1;
            if (Regex.IsMatch(low, @"\.(?:css|js|png|jpe?g|gif|svg|ico|woff2?|webp)(\?|$)")) return -1;

            int score = 0;
            if (Regex.IsMatch(low, @"\.(?:pdf|epub|mobi|azw3?|djvu|fb2|cb[zr]|chm|lit)(\?|$)")) score += 80;
            if (low.Contains("/get.php") || low.Contains("get.php?")) score += 75;
            if (low.Contains("/ipfs/") || low.Contains("cloudflare-ipfs") || low.Contains("dweb.link")) score += 70;
            if (low.Contains("/download") || low.Contains("/dl/") || low.Contains("/file/")) score += 55;
            if (!string.IsNullOrEmpty(md5) && low.Contains("/main/" + md5.ToLowerInvariant())) score += 60;
            string text = Regex.Replace(Html.Text(anchorText ?? ""), @"\s+", " ").Trim().ToLowerInvariant();
            if (Regex.IsMatch(text, @"\b(get|download|descarc[aă]|cloudflare|ipfs|direct|mirror\s*\d*)\b")) score += 45;
            if (score > 0 && !string.IsNullOrEmpty(md5) && low.Contains(md5.ToLowerInvariant())) score += 15;
            return score;
        }

        /// <summary>Extrage și ierarhizează linkuri probabile de descărcare de pe o oglindă web necunoscută dinainte.</summary>
        public static List<string> ExtractGenericDownloadLinks(string html, string pageUrl, string md5)
        {
            if (string.IsNullOrEmpty(html)) return new List<string>();
            var scored = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, int> consider = (raw, label, bonus) =>
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string decoded = WebUtility.HtmlDecode(raw).Replace("\\/", "/");
                string abs = Html.Resolve(pageUrl, decoded);
                if (abs == null) return;
                int s = ScoreGenericCandidate(abs, label, md5);
                if (s <= 0) return;
                s += bonus;
                int prev;
                if (!scored.TryGetValue(abs, out prev) || s > prev) scored[abs] = s;
            };

            foreach (Match m in GenericLinkRx.Matches(html)) consider(m.Groups[1].Value, m.Groups[2].Value, 0);
            foreach (Match m in GenericFormRx.Matches(html)) consider(m.Groups[1].Value, "download", 10);
            foreach (Match m in GenericMetaRefreshRx.Matches(html)) consider(m.Groups[1].Value, "download", 20);
            foreach (Match m in GenericDataAttrRx.Matches(html)) consider(m.Groups[1].Value, "download", 10);
            foreach (Match m in GenericJsonUrlRx.Matches(html)) consider(m.Groups[1].Value, "download", 25);
            foreach (Match m in GenericIpfsCidRx.Matches(html)) consider("https://ipfs.io/ipfs/" + m.Groups[1].Value, "ipfs", 20);

            return scored.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(12).ToList();
        }

        /// <summary>Încearcă oglinzi noi apărute pe open-slum.org pentru a detecta automat linkuri de descărcare.</summary>
        public static async Task<List<string>> DynamicMirrorLinks(string md5, CancellationToken ct)
        {
            var urls = new List<string>();
            if (string.IsNullOrEmpty(md5)) return urls;
            var dyn = Mirrors.OrderedDynamic();
            if (dyn.Count == 0) return urls;

            string[] templates = { "/md5/{0}", "/ads.php?md5={0}", "/book/{0}" };
            foreach (var domain in dyn.Take(4))
            {
                if (Mirrors.StatusOf(domain) == "DOWN") continue;
                foreach (var tpl in templates)
                {
                    ct.ThrowIfCancellationRequested();
                    string page = "https://" + domain + string.Format(tpl, Uri.EscapeDataString(md5));
                    var r = await Http.GetText(page, ct, ApiTimeout).ConfigureAwait(false);
                    if (!r.Ok || Http.IsChallenge(r)) continue;
                    var found = ExtractGenericDownloadLinks(r.Body, page, md5);
                    foreach (var u in found) if (!urls.Contains(u)) urls.Add(u);
                    if (urls.Count > 0)
                    {
                        Mirrors.WorkingDynamic = domain;
                        return urls;
                    }
                }
            }
            return urls;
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
            var dynTask = SafeRun(() => DynamicMirrorLinks(book.Id, ct));
            await Task.WhenAll(lgTask, rbTask, aaTask, dynTask).ConfigureAwait(false);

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
            if (dynTask.Result != null && dynTask.Result.Count > 0)
            {
                foreach (var u in dynTask.Result) if (!res.Urls.Contains(u)) res.Urls.Add(u);
                res.Notes.Add("Oglinzi noi (open-slum): " + dynTask.Result.Count + " linkuri");
            }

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
                foreach (var d in Mirrors.OrderedDynamic().Where(x => Mirrors.StatusOf(x) != "DOWN").Take(2))
                    pages.Add("https://" + d + "/md5/" + book.Id);
            }
            string q = Uri.EscapeDataString((book.Title + " " + (book.Authors.Count > 0 ? book.Authors[0] : "")).Trim());
            pages.Add("https://" + Mirrors.OrderedZLib().First() + "/s/" + q);
            string liber = Mirrors.OrderedLiber3().FirstOrDefault(x => Mirrors.StatusOf(x) != "DOWN");
            if (liber != null) pages.Add("https://" + liber + "/#/search?q=" + q);
            return pages;
        }

        // ------------------------------------------------------------------ un DOI care nu e pe Sci-Hub
        /// <summary>
        /// Sci-Hub nu are cărțile noi și nici lucrările apărute după 2021. Pentru un DOI de felul acesta, titlul (cu numele
        /// autorului) se caută în LibGen, Randombook și Anna's Archive; se păstrează doar fișierele aceleiași lucrări:
        /// titlu aproape identic (nu „Ghid pentru…” sau „Studii despre…”) și, când e cunoscut, același autor.
        /// </summary>
        public static async Task<List<Book>> FindByTitle(string title, IList<string> authors, CancellationToken ct)
        {
            var res = new List<Book>();
            string main = Regex.Replace(title ?? "", @"\s*(?:[:—–]|\s-\s).*$", "").Trim();   // fără subtitlu
            var want = StoreSearch.Tokens(main);
            if (want.Count == 0) return res;
            string surname = authors != null && authors.Count > 0 ? StoreSearch.Fold(DeepSearch.Surname(authors[0])) : "";
            string q = (main + " " + (authors != null && authors.Count > 0 ? DeepSearch.Surname(authors[0]) : "")).Trim();
            var lg = SafeRun(async () => (await LibGen.Search(main, "t", "l", 50, ct).ConfigureAwait(false)).Books);
            var rb = SafeRun(() => SearchRandombook(q, "l", ct));
            var aa = SafeRun(() => SearchAnna(q, ct));
            await Task.WhenAll(lg, rb, aa).ConfigureAwait(false);
            foreach (var list in new[] { lg.Result, rb.Result, aa.Result })
            {
                if (list == null) continue;
                foreach (var b in list)
                {
                    if (!b.HasMd5 && b.Source != "Randombook") continue;
                    string bt = StoreSearch.Fold(Regex.Replace(b.Title ?? "", @"\s*(?:[:—–]|\s-\s).*$", ""));
                    var have = StoreSearch.Tokens(bt);
                    int a1 = want.Count(t => StoreSearch.HasTerm(bt, t));
                    int a2 = have.Count(t => StoreSearch.HasTerm(StoreSearch.Fold(main), t));
                    // toate cuvintele titlului căutat și (aproape) niciun cuvânt în plus în titlul găsit
                    if (a1 < want.Count || a2 < have.Count - 1) continue;
                    if (surname.Length > 0 && b.Authors.Count > 0 && !StoreSearch.HasTerm(StoreSearch.Fold(b.AuthorsText), surname)) continue;
                    if (!res.Any(x => x.HasMd5 && b.HasMd5 && string.Equals(x.Id, b.Id, StringComparison.OrdinalIgnoreCase))) res.Add(b);
                }
            }
            // întâi PDF-urile, apoi cele cu MD5 (linkuri de la toate oglinzile)
            return res.OrderBy(b => string.Equals(b.FileType, "pdf", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(b => b.HasMd5 ? 0 : 1).ToList();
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
