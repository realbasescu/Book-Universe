using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>Ce caută căutarea avansată.</summary>
    public class DeepRequest
    {
        public string Title = "", Author = "", Isbn = "", Doi = "";
        public List<string> Langs = new List<string> { "ro", "en" };
        public bool Article;     // articol (PDF) în loc de carte
        public bool Thorough;    // căutare completă (câteva minute) în loc de cea rapidă
    }

    /// <summary>
    /// Căutarea avansată, ultima soluție când o carte sau un articol nu apare în bibliotecile obișnuite:
    /// textul integral al cărților de pe archive.org, Europeana, apoi web-ul (DuckDuckGo) în toate limbile alese,
    /// inclusiv directoare publice cu fișiere („Index of”). Fiecare rezultat e verificat înainte de a fi arătat:
    /// fișierul trebuie să fie chiar o carte (PDF, EPUB, DjVu, MOBI, FB2, TXT, după primii octeți) și numele,
    /// titlul din PDF sau pagina lui trebuie să conțină titlul (și autorul) căutat. Programele, arhivele și
    /// documentele Office sunt respinse, iar fișierele descărcate de aici sunt scanate cu Microsoft Defender.
    /// </summary>
    public static class DeepSearch
    {
        public class Progress
        {
            public int Queries, Pages, Files, Found;
            public string Stage = "";
        }

        static readonly string[] SkipHosts =
        {
            "google.", "bing.com", "duckduckgo.com", "yandex.", "facebook.com", "twitter.com", "x.com", "instagram.com", "pinterest.", "youtube.com",
            "tiktok.com", "amazon.", "goodreads.com", "wikipedia.org", "wikidata.org", "reddit.com", "quora.com", "linkedin.com", "scribd.com",
            "academia.edu", "researchgate.net", "dokumen.pub", "studocu.com", "coursehero.com", "pdfcoffee.com", "vdoc.pub", "ebin.pub", "epdf.pub"
        };

        static readonly Regex FileExt = new Regex(@"\.(pdf|epub|djvu|djv|mobi|azw3?|fb2|txt)(?:$|[?#])", RegexOptions.IgnoreCase);
        static readonly Regex SpamRx = new Regex(@"create (?:a )?free account|sign up to download|register to download|start (?:your )?free trial|download (?:the )?ebook for free after|unlimited downloads|members only", RegexOptions.IgnoreCase);

        /// <summary>Interogările pregătite pentru browser (Google, Yandex, Bing), când motorul integrat cere verificare.</summary>
        public static List<string> BrowserQueries(DeepRequest r)
        {
            string a = Surname(r.Author);
            string t = "\"" + r.Title.Trim() + "\"" + (a.Length > 0 ? " " + a : "");
            var list = new List<string>
            {
                "https://www.google.com/search?q=" + Uri.EscapeDataString(t + " filetype:pdf"),
                "https://www.google.com/search?q=" + Uri.EscapeDataString(t + " (epub OR djvu OR mobi OR fb2)"),
                "https://yandex.com/search/?text=" + Uri.EscapeDataString(t + " pdf"),
                "https://www.bing.com/search?q=" + Uri.EscapeDataString(t + " pdf"),
            };
            if (r.Article) list.Insert(1, "https://scholar.google.com/scholar?q=" + Uri.EscapeDataString("\"" + r.Title.Trim() + "\""));
            else list.Add("https://www.google.com/search?q=" + Uri.EscapeDataString("intitle:\"index of\" \"" + r.Title.Trim() + "\""));
            return list;
        }

        public static string Surname(string author)
        {
            if (string.IsNullOrWhiteSpace(author)) return "";
            string a = author.Split(new[] { ';', '&' })[0].Trim();
            if (a.Contains(",")) return a.Split(',')[0].Trim();
            return a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        }

        // ------------------------------------------------------------------ pornire
        public static async Task Run(DeepRequest r, Action<Book> onHit, Action<string> log, Action<Progress> onProgress, CancellationToken ct)
        {
            var prog = new Progress();
            var seenUrls = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var seenFiles = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var sw = Stopwatch.StartNew();
            int budget = r.Thorough ? 330 : 100;   // secunde
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(budget));
                var lct = limit.Token;
                Action report = () => { if (onProgress != null) onProgress(prog); };

                // 1. formulările titlului în limbile alese
                prog.Stage = "traduc titlul";
                report();
                var variants = new List<TopicQuery> { new TopicQuery { Lang = "", Text = r.Title.Trim(), Original = true } };
                try
                {
                    var exp = await Translator.Expand(r.Title.Trim(), r.Langs, lct).ConfigureAwait(false);
                    foreach (var e in exp) if (!e.Original) variants.Add(e);
                    variants[0].Lang = exp[0].Lang;
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
                if (variants.Count > 1) log("Titlul în limbile alese: " + string.Join(" · ", variants.Select(v => (v.Lang.Length > 0 ? v.Lang + ": " : "") + v.Text)));

                var verify = new SemaphoreSlim(r.Thorough ? 6 : 4);
                var pending = new List<Task>();
                Action<WebResult> enqueue = wr =>
                {
                    if (!seenUrls.TryAdd(Canon(wr.Url), true)) return;
                    if (SkipHosts.Any(h => Http.HostOf(wr.Url).Contains(h))) return;
                    lock (pending) pending.Add(Task.Run(async () =>
                    {
                        await verify.WaitAsync(lct).ConfigureAwait(false);
                        try { await Verify(r, wr, variants, seenFiles, onHit, prog, report, lct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { Debug.WriteLine(ex.Message); }
                        finally { verify.Release(); }
                    }));
                };

                // 2. biblioteci care caută și în textul cărților (nu doar în titlu)
                var libs = new List<Task>();
                if (!r.Article)
                {
                    libs.Add(Safe(() => ArchiveFullText(r, onHit, log, lct)));
                    libs.Add(Safe(() => Europeana(r, onHit, log, lct)));
                }
                else libs.Add(Safe(() => ArticleLocations(r, onHit, enqueue, log, lct)));

                // 3. web-ul
                prog.Stage = "caut pe web";
                report();
                try { await WebPhase(r, variants, enqueue, log, prog, report, lct).ConfigureAwait(false); }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }

                prog.Stage = "verific rezultatele";
                report();
                try { await Task.WhenAll(libs).ConfigureAwait(false); } catch { }
                while (true)
                {
                    Task[] snapshot;
                    lock (pending) snapshot = pending.Where(t => !t.IsCompleted).ToArray();
                    if (snapshot.Length == 0) break;
                    try { await Task.WhenAny(Task.WhenAll(snapshot), Task.Delay(Timeout.Infinite, lct)).ConfigureAwait(false); }
                    catch { }
                    if (lct.IsCancellationRequested) break;
                }
                ct.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested) log("Timpul alocat (" + budget / 60 + " min) s-a terminat; rezultatele de mai sus sunt cele verificate până acum.");
                prog.Stage = "gata";
                report();
            }
        }

        static async Task Safe(Func<Task> f)
        {
            try { await f().ConfigureAwait(false); }
            catch { }
        }

        static string Canon(string url) { return Regex.Replace(url ?? "", @"^https?://(www\.)?", "").TrimEnd('/'); }

        // ------------------------------------------------------------------ surse specializate
        static async Task ArchiveFullText(DeepRequest r, Action<Book> onHit, Action<string> log, CancellationToken ct)
        {
            string a = Surname(r.Author);
            string q = "\"" + r.Title.Trim() + "\"" + (a.Length > 0 ? " " + a : "");
            var res = await Api.Get("https://archive.org/services/search/beta/page_production/?service_backend=fts&hits_per_page=40&page=1&user_query=" + Uri.EscapeDataString(q), ct, 25, false).ConfigureAwait(false);
            if (!res.Ok) { log("archive.org (text integral): " + (res.Error ?? "HTTP " + res.Status)); return; }
            var root = Api.Json(res.Body) as Dictionary<string, object>;
            var hits = J.Obj(J.Obj(J.Obj(root, "response"), "body"), "hits");
            var seen = new HashSet<string>();
            var titleTok = StoreSearch.Tokens(r.Title);
            int n = 0;
            var found = new List<Book>();
            foreach (var h in J.Objs(hits, "hits"))
            {
                var f = J.Obj(h, "fields");
                string id = J.Str(f, "identifier");
                if (id.Length == 0 || !seen.Add(id)) continue;
                string title = Regex.Replace(J.Str(f, "title"), @"\s+-\s+Our Digital Library$", "");
                // textul cărții conține titlul căutat; dacă îl are și în titlu, e chiar cartea, altfel e o carte care o citează
                bool same = Frac(titleTok, title) >= 0.7;
                var b = new Book
                {
                    Id = "ia:" + id, Title = title, Source = Sources.ArchiveSource, Mirror = "archive.org", FileType = "pdf",
                    InfoUrl = "https://archive.org/details/" + id, Access = BookAccess.File, Rank = n++,
                    Note = same ? "archive.org, găsit în textul integral" : "o carte care conține textul căutat (posibil o ediție sau o antologie)"
                };
                var y = Regex.Match(J.Str(f, "year"), @"\d{4}");
                if (y.Success) b.Year = int.Parse(y.Value);
                b.Language = string.Join(", ", J.Strs(f, "language"));
                b.Authors.AddRange(J.Strs(f, "creator").Take(2));
                found.Add(b);
            }
            // căutarea în text nu dă limba, formatele și editura: le iau din metadatele fiecărui document, dintr-o singură cerere
            await ArchiveMetadata(found, ct).ConfigureAwait(false);
            foreach (var b in found) onHit(b);
            log("archive.org (căutare în textul cărților): " + seen.Count + " documente");
        }

        /// <summary>Completează limba, editura și formatul real (PDF, EPUB, DjVu) ale cărților de pe archive.org.</summary>
        public static async Task ArchiveMetadata(List<Book> books, CancellationToken ct)
        {
            var ids = books.Where(b => b.Id != null && b.Id.StartsWith("ia:")).Select(b => b.Id.Substring(3)).Distinct().ToList();
            for (int i = 0; i < ids.Count; i += 50)
            {
                var chunk = ids.Skip(i).Take(50).ToList();
                string q = "identifier:(" + string.Join(" OR ", chunk.Select(x => "\"" + x.Replace("\"", "") + "\"")) + ")";
                try
                {
                    var res = await Api.Get("https://archive.org/advancedsearch.php?q=" + Uri.EscapeDataString(q) +
                                            "&fl%5B%5D=identifier&fl%5B%5D=language&fl%5B%5D=publisher&fl%5B%5D=format&fl%5B%5D=access-restricted-item&rows=" + chunk.Count + "&output=json",
                                            ct, 20, false).ConfigureAwait(false);
                    if (!res.Ok) continue;
                    var docs = J.Objs(J.Obj(Api.Json(res.Body) as Dictionary<string, object>, "response"), "docs");
                    foreach (var d in docs)
                    {
                        string id = J.Str(d, "identifier");
                        foreach (var b in books.Where(x => x.Id == "ia:" + id))
                        {
                            string lang = string.Join(", ", J.Strs(d, "language"));
                            if (lang.Length > 0) b.Language = lang;
                            if (string.IsNullOrEmpty(b.Publisher)) b.Publisher = J.Strs(d, "publisher").FirstOrDefault() ?? "";
                            var formats = J.Strs(d, "format").ToList();
                            bool restricted = J.Str(d, "access-restricted-item") == "true";
                            string type = formats.Any(x => x == "Text PDF" || x == "PDF") ? "pdf" : formats.Contains("EPUB") ? "epub" : formats.Contains("DjVu") ? "djvu" : "";
                            if (restricted) { b.Access = BookAccess.Borrow; b.FileType = ""; }
                            else if (type.Length > 0) b.FileType = type;
                            else if (formats.Count > 0) { b.Access = BookAccess.Page; b.FileType = ""; }   // doar imagini sau text brut: se citește pe site
                        }
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
            }
        }

        static async Task Europeana(DeepRequest r, Action<Book> onHit, Action<string> log, CancellationToken ct)
        {
            string q = "\"" + r.Title.Trim() + "\"" + (Surname(r.Author).Length > 0 ? " " + Surname(r.Author) : "");
            var res = await Api.Get("https://api.europeana.eu/record/v2/search.json?wskey=api2demo&rows=20&qf=TYPE:TEXT&query=" + Uri.EscapeDataString(q), ct, 20, false).ConfigureAwait(false);
            if (!res.Ok) { log("Europeana: " + (res.Error ?? "HTTP " + res.Status)); return; }
            var root = Api.Json(res.Body) as Dictionary<string, object>;
            int n = 0;
            var tok = StoreSearch.Tokens(r.Title);
            foreach (var it in J.Objs(root, "items"))
            {
                string title = J.Strs(it, "title").FirstOrDefault() ?? "";
                if (Frac(tok, title) < 0.6) continue;
                string page = J.Strs(it, "edmIsShownAt").FirstOrDefault() ?? Regex.Replace(J.Str(it, "guid"), @"\?.*$", "");
                string file = J.Strs(it, "edmIsShownBy").FirstOrDefault();
                var b = new Book
                {
                    Id = "eu:" + J.Str(it, "id"), Title = title.TrimEnd(' ', '/'), Source = "Europeana", Mirror = Http.HostOf(page), Rank = n++,
                    Language = string.Join(", ", J.Strs(it, "dcLanguage")), InfoUrl = page, Access = BookAccess.Page, FileType = "",
                    Note = "bibliotecă europeană: " + (J.Strs(it, "dataProvider").FirstOrDefault() ?? "")
                };
                b.Authors.AddRange(J.Strs(it, "dcCreator").Where(x => !x.StartsWith("http") && !x.StartsWith("#")).Distinct().Take(2));   // „#agentOf:…” = trimitere internă, nu nume
                var y = Regex.Match(J.Strs(it, "year").FirstOrDefault() ?? "", @"\d{4}");
                if (y.Success) b.Year = int.Parse(y.Value);
                if (file != null && FileExt.IsMatch(file)) { b.DirectUrls.Add(file); b.StrictWeb = true; b.Access = BookAccess.File; b.FileType = FileExt.Match(file).Groups[1].Value.ToLowerInvariant(); }
                onHit(b);
            }
            log("Europeana: " + n + " rezultate");
        }

        /// <summary>Articole: toate locațiile cu acces deschis cunoscute (CORE, DOAJ, OpenAlex) pentru titlul sau DOI-ul cerut.</summary>
        static async Task ArticleLocations(DeepRequest r, Action<Book> onHit, Action<WebResult> enqueue, Action<string> log, CancellationToken ct)
        {
            var tasks = new[]
            {
                Discovery.CoreArticles(r.Doi.Length > 0 ? "doi:\"" + r.Doi + "\"" : r.Title, r.Doi.Length > 0 ? 0 : 1, 10, ct),
                Discovery.OpenAlexArticles(r.Title, 1, null, 10, ct),
                Discovery.DoajArticles(r.Title, 1, 10, ct),
            };
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
            var tok = StoreSearch.Tokens(r.Title);
            int n = 0;
            foreach (var t in tasks.Where(t => t.Status == TaskStatus.RanToCompletion))
                foreach (var a in t.Result)
                {
                    if (Frac(tok, a.Title) < 0.75 && !(r.Doi.Length > 0 && string.Equals(a.Doi, r.Doi, StringComparison.OrdinalIgnoreCase))) continue;
                    if (a.OaUrl != null) { enqueue(new WebResult { Url = a.OaUrl, Title = a.Title, Engine = a.Source }); n++; }
                    if (a.PageUrl != null) enqueue(new WebResult { Url = a.PageUrl, Title = a.Title, Engine = a.Source });
                }
            log("Depozite cu acces deschis (CORE, OpenAlex, DOAJ): " + n + " linkuri PDF de verificat");
        }

        // ------------------------------------------------------------------ web
        public class WebResult { public string Url, Title = "", Snippet = "", Engine = "", Lang = ""; }

        static async Task WebPhase(DeepRequest r, List<TopicQuery> variants, Action<WebResult> enqueue, Action<string> log, Progress prog, Action report, CancellationToken ct)
        {
            string a = Surname(r.Author);
            var queries = new List<KeyValuePair<string, string>>();   // (interogare, limbă)
            Action<string, string> add = (q, l) => { if (!queries.Any(x => x.Key == q)) queries.Add(new KeyValuePair<string, string>(q, l)); };
            foreach (var v in variants)
            {
                string t = "\"" + v.Text + "\"" + (a.Length > 0 ? " " + a : "");
                var lang = Lang.Find(v.Lang);
                if (r.Article)
                {
                    add(t + " filetype:pdf", v.Lang);
                    if (v.Original) add("\"" + v.Text + "\" pdf", v.Lang);
                    continue;
                }
                add(t + " filetype:pdf", v.Lang);
                add(t + " epub OR djvu OR mobi OR fb2", v.Lang);
                if (lang != null && lang.Download != "pdf") add(t + " pdf " + lang.Download, v.Lang);
                if (r.Thorough)
                {
                    add("intitle:\"index of\" \"" + v.Text + "\"", v.Lang);
                    add(t + " djvu", v.Lang);
                    add(t + " txt", v.Lang);
                }
            }
            if (r.Isbn.Length > 0) add(r.Isbn + " pdf", "");
            int max = r.Thorough ? 30 : 10;
            queries = queries.Take(max).ToList();
            log("Pe web: " + queries.Count + " interogări, pe rând (motorul de căutare blochează cererile prea dese).");

            for (int i = 0; i < queries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i > 0) await Task.Delay(TimeSpan.FromSeconds(r.Thorough ? 4.5 : 3.5), ct).ConfigureAwait(false);
                var res = await DuckDuckGo(queries[i].Key, queries[i].Value, ct).ConfigureAwait(false);
                prog.Queries++;
                report();
                if (res == null)
                {
                    log("DuckDuckGo a cerut o verificare anti-robot după " + i + " interogări; aplicația nu o ocolește. " +
                        "Celelalte căutări se pot deschide în browser (butonul „Caută și în browser”).");
                    return;
                }
                foreach (var w in res) enqueue(w);
            }
        }

        /// <summary>Rezultatele DuckDuckGo (versiunea HTML). null = motorul cere verificare anti-robot.</summary>
        static async Task<List<WebResult>> DuckDuckGo(string q, string lang, CancellationToken ct)
        {
            var l = Lang.Find(lang);
            string url = "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(q) + (l != null && l.Region.Length > 0 ? "&kl=" + l.Region : "");
            var res = await Http.GetText(url, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            if (res.Status == 202 || res.Status == 403 || res.Status == 429 || (res.Body ?? "").Contains("anomaly-modal")) return null;
            var list = new List<WebResult>();
            if (!res.Ok) return list;
            foreach (Match m in Regex.Matches(res.Body, @"<a[^>]*class=""result__a""[^>]*href=""([^""]+)""[^>]*>([\s\S]*?)</a>[\s\S]*?(?:class=""result__snippet""[^>]*>([\s\S]*?)</a>|</div>\s*</div>)"))
            {
                string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                var u = Regex.Match(href, @"[?&]uddg=([^&]+)");
                string target = u.Success ? Uri.UnescapeDataString(u.Groups[1].Value) : href;
                if (target.StartsWith("//")) target = "https:" + target;
                if (!target.StartsWith("http")) continue;
                if (target.Contains("duckduckgo.com/y.js")) continue;   // reclame
                list.Add(new WebResult { Url = target, Title = Html.Text(m.Groups[2].Value), Snippet = Html.Text(m.Groups[3].Value), Engine = "DuckDuckGo", Lang = lang });
            }
            return list;
        }

        // ------------------------------------------------------------------ verificare
        static double Frac(List<string> tokens, string text)
        {
            if (tokens.Count == 0) return 1;
            string f = StoreSearch.Fold(text ?? "").Replace('_', ' ').Replace('-', ' ').Replace('.', ' ').Replace('+', ' ');
            int n = tokens.Count(t => Regex.IsMatch(f, @"(?<![a-z0-9])" + Regex.Escape(t)) || StoreSearch.HasTerm(f, t) && StoreSearch.Tokens(f).Any(w => StoreSearch.SimilarWords(w, t)));
            return (double)n / tokens.Count;
        }

        /// <summary>Cea mai bună potrivire a titlului cu oricare dintre formulările lui (în orice limbă).</summary>
        static double TitleMatch(List<TopicQuery> variants, string text)
        {
            return variants.Select(v => Frac(StoreSearch.Tokens(v.Text), text)).DefaultIfEmpty(0).Max();
        }

        static async Task Verify(DeepRequest r, WebResult wr, List<TopicQuery> variants, ConcurrentDictionary<string, bool> seenFiles,
                                 Action<Book> onHit, Progress prog, Action report, CancellationToken ct)
        {
            var authorTok = StoreSearch.Tokens(Surname(r.Author));
            string fileName = "";
            try { fileName = Uri.UnescapeDataString(new Uri(wr.Url).AbsolutePath.Split('/').Last()); } catch { }

            if (FileExt.IsMatch(wr.Url))
            {
                var probe = await Probe(wr.Url, ct).ConfigureAwait(false);
                prog.Files++;
                report();
                if (probe == null) return;
                if (probe.Type == "html") { await VerifyPage(r, wr, variants, seenFiles, onHit, prog, report, ct, probe.FinalUrl).ConfigureAwait(false); return; }
                Accept(r, wr.Url, wr.Url, fileName + " " + wr.Title + " " + probe.PdfTitle, wr.Title + " " + wr.Snippet, probe, variants, authorTok, seenFiles, onHit, prog, wr.Engine);
                return;
            }
            await VerifyPage(r, wr, variants, seenFiles, onHit, prog, report, ct, null).ConfigureAwait(false);
        }

        static async Task VerifyPage(DeepRequest r, WebResult wr, List<TopicQuery> variants, ConcurrentDictionary<string, bool> seenFiles,
                                     Action<Book> onHit, Progress prog, Action report, CancellationToken ct, string finalUrl)
        {
            var authorTok = StoreSearch.Tokens(Surname(r.Author));
            var page = await Http.GetText(finalUrl ?? wr.Url, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            prog.Pages++;
            report();
            if (!page.Ok || Http.IsChallenge(page) || page.Body.Length > 4000000) return;
            string body = page.Body;
            string pageUrl = page.FinalUrl ?? wr.Url;
            string pageTitle = Html.Text(Regex.Match(body, @"<title[^>]*>([\s\S]*?)</title>", RegexOptions.IgnoreCase).Groups[1].Value);
            string h1 = Html.Text(Regex.Match(body, @"<h1[^>]*>([\s\S]*?)</h1>", RegexOptions.IgnoreCase).Groups[1].Value);
            string text = Html.Text(Regex.Replace(body, @"<(script|style)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase));
            if (text.Length > 200000) text = text.Substring(0, 200000);
            bool directory = Regex.IsMatch(pageTitle, @"^\s*index of\b", RegexOptions.IgnoreCase);
            double pageMatch = Math.Max(TitleMatch(variants, pageTitle + " " + h1), TitleMatch(variants, wr.Title));
            bool authorOnPage = authorTok.Count == 0 || Frac(authorTok, text) >= 1;
            if (!directory && SpamRx.IsMatch(text)) return;   // site-uri care cer cont / abonament pentru „descărcare”

            // linkurile spre fișiere de carte din pagină
            var links = new List<KeyValuePair<string, string>>();   // (url, text)
            foreach (Match m in Regex.Matches(body, @"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*>([\s\S]{0,300}?)</a>", RegexOptions.IgnoreCase))
            {
                string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (!FileExt.IsMatch(href)) continue;
                string abs = Html.Resolve(pageUrl, href);
                if (abs == null || !abs.StartsWith("http")) continue;
                if (!links.Any(l => l.Key == abs)) links.Add(new KeyValuePair<string, string>(abs, Html.Text(m.Groups[2].Value)));
            }
            var scored = links.Select(l =>
            {
                string name = "";
                try { name = Uri.UnescapeDataString(new Uri(l.Key).AbsolutePath.Split('/').Last()); } catch { }
                return new { Url = l.Key, Text = l.Value, Name = name, Score = TitleMatch(variants, name + " " + l.Value) };
            }).ToList();
            // o pagină dedicată cărții (titlul ei e chiar titlul căutat) poate avea linkuri cu nume generice („download.pdf”)
            bool dedicated = !directory && pageMatch >= 0.8 && authorOnPage && links.Count <= 6;
            var chosen = scored.Where(x => x.Score >= 0.6 || (dedicated && x.Score >= 0)).OrderByDescending(x => x.Score).Take(3).ToList();
            foreach (var c in chosen)
            {
                if (ct.IsCancellationRequested) return;
                var probe = await Probe(c.Url, ct).ConfigureAwait(false);
                prog.Files++;
                report();
                if (probe == null || probe.Type == "html") continue;
                string nameText = c.Name + " " + c.Text + " " + probe.PdfTitle + (dedicated ? " " + pageTitle + " " + h1 : "");
                Accept(r, c.Url, pageUrl, nameText, text.Length > 3000 ? text.Substring(0, 3000) : text, probe, variants, authorTok, seenFiles, onHit, prog, wr.Engine);
            }
            // pagina în sine (citire online, bibliotecă digitală) când e chiar despre carte, dar nu are fișier direct
            if (chosen.Count == 0 && !directory && pageMatch >= 0.85 && authorOnPage && Regex.IsMatch(text, @"\b(read online|citeste online|citește online|full text|text integral|volltext|texte intégral|digitalizat|digitised|digitized|scan|facsimil)", RegexOptions.IgnoreCase))
            {
                if (!seenFiles.TryAdd("page:" + Canon(pageUrl), true)) return;
                var b = new Book
                {
                    Id = "web:" + Canon(pageUrl), Title = pageTitle.Length > 0 ? pageTitle : wr.Title, Source = "Web", Mirror = Http.HostOf(pageUrl),
                    InfoUrl = pageUrl, Access = BookAccess.Page, FileType = "", Note = "pagină cu textul cărții (fără fișier descărcabil); de verificat în browser"
                };
                if (r.Author.Length > 0) b.Authors.Add(r.Author);
                prog.Found++;
                onHit(b);
            }
        }

        static void Accept(DeepRequest r, string fileUrl, string pageUrl, string nameText, string context, ProbeResult probe, List<TopicQuery> variants,
                           List<string> authorTok, ConcurrentDictionary<string, bool> seenFiles, Action<Book> onHit, Progress prog, string engine)
        {
            if (!FileSafety.BookTypes.Contains(probe.Type)) return;
            if (r.Article && probe.Type != "pdf") return;
            double tm = TitleMatch(variants, nameText);
            bool author = authorTok.Count == 0 || Frac(authorTok, nameText + " " + context) >= 1;
            double need = probe.Type == "txt" ? 0.85 : 0.6;
            if (tm < need || !author) return;
            if (probe.Size > 0 && probe.Size < (probe.Type == "txt" ? 20000 : r.Article ? 30000 : 60000)) return;   // prea mic pentru o carte / un articol
            string key = probe.Size > 0 ? Http.HostOf(fileUrl) + "|" + probe.Size : Canon(fileUrl);
            if (!seenFiles.TryAdd(key, true) || !seenFiles.TryAdd(Canon(fileUrl), true)) return;
            bool sure = tm >= 0.85 && (authorTok.Count == 0 || Frac(authorTok, nameText) >= 1 || probe.PdfTitle.Length > 0);
            string name = "";
            try { name = Uri.UnescapeDataString(new Uri(fileUrl).AbsolutePath.Split('/').Last()); } catch { }
            string title = probe.PdfTitle.Length > 3 && TitleMatch(variants, probe.PdfTitle) >= 0.6 ? probe.PdfTitle
                         : Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(name), @"[_+]+", " ").Trim();
            if (title.Length < 3) title = r.Title;
            var b = new Book
            {
                Id = "web:" + Canon(fileUrl), Title = title, Source = "Web", Mirror = Http.HostOf(fileUrl), FileType = probe.Type,
                FileSize = probe.Size > 0 ? DownloadItem.FormatSize(probe.Size) : "", InfoUrl = pageUrl, Access = BookAccess.File, StrictWeb = true,
                Note = (sure ? "verificat" : "probabil") + ": " + probe.Type.ToUpperInvariant() + (probe.Size > 0 ? ", " + DownloadItem.FormatSize(probe.Size) : "") +
                       (probe.Type == "txt" ? " (text simplu, fără paginație)" : "") + " · găsit prin " + engine
            };
            if (r.Author.Length > 0) b.Authors.Add(r.Author);
            b.DirectUrls.Add(fileUrl);
            b.Pages = probe.Pages;
            // doar un fragment (previzualizarea editurii, „sample”, câteva pagini): nu „descărcabil”, ci separat
            if (!r.Article && Relevance.LooksLikePreview(probe.Type, probe.Size, probe.Pages, fileUrl))
            {
                b.Access = BookAccess.Preview;
                b.Note = "previzualizare (fragment" + (probe.Pages > 0 ? ", " + probe.Pages + " pagini" : "") + "), nu cartea întreagă · găsit prin " + engine;
            }
            prog.Found++;
            onHit(b);
        }

        // ------------------------------------------------------------------ verificarea unui fișier (primii 64 KB)
        public class ProbeResult { public string Type, PdfTitle = "", FinalUrl; public long Size = -1; public int Pages = -1; }

        /// <summary>Citește primii 64 KB ai unui link și spune ce fel de fișier e (pdf, epub…, „html”), sau null la eroare.</summary>
        public static Task<ProbeResult> Probe(string url, CancellationToken ct) { return Probe(url, ct, 20); }

        public static async Task<ProbeResult> Probe(string url, CancellationToken ct, int seconds)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(0, 65535);
                    using (var resp = await Http.FileClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        var pr = new ProbeResult { FinalUrl = resp.RequestMessage.RequestUri.AbsoluteUri };
                        if (resp.Content.Headers.ContentRange != null && resp.Content.Headers.ContentRange.Length.HasValue) pr.Size = resp.Content.Headers.ContentRange.Length.Value;
                        else if (resp.StatusCode == HttpStatusCode.OK && resp.Content.Headers.ContentLength.HasValue) pr.Size = resp.Content.Headers.ContentLength.Value;
                        var buf = new byte[65536];
                        int len = 0;
                        using (var s = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            while (len < buf.Length)
                            {
                                int n = await s.ReadAsync(buf, len, buf.Length - len, cts.Token).ConfigureAwait(false);
                                if (n <= 0) break;
                                len += n;
                            }
                        }
                        pr.Type = FileSafety.Sniff(buf, len);
                        if (pr.Type == null) return null;
                        if (pr.Type == "pdf")
                        {
                            string head = Encoding.GetEncoding("ISO-8859-1").GetString(buf, 0, len);
                            pr.Pages = Relevance.PdfPagesFromHead(head);
                            var t = Regex.Match(head, @"/Title\s*\(((?:[^()\\]|\\.){3,200})\)");
                            if (t.Success && !t.Groups[1].Value.StartsWith("þÿ")) pr.PdfTitle = Regex.Replace(t.Groups[1].Value, @"\\(.)", "$1");
                            var x = Regex.Match(Encoding.UTF8.GetString(buf, 0, len), @"<dc:title>[\s\S]*?<rdf:li[^>]*>([\s\S]{1,300}?)</rdf:li>");
                            if (x.Success) pr.PdfTitle = (pr.PdfTitle + " " + Html.Text(x.Groups[1].Value)).Trim();
                        }
                        return pr;
                    }
                }
                catch { return null; }
            }
        }
    }
}
