using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>
    /// PDF-ul de pe pagina unui articol (pagina la care duce DOI-ul, un depozit instituțional, o revistă OJS):
    /// metadatele citation_pdf_url, linkurile de depozit (DSpace, EPrints, OJS), API-ul DSpace 7 (paginile lui sunt
    /// făcute în JavaScript) și, la nevoie, pagina randată de browserul intern ascuns.
    /// </summary>
    public static class LandingPdf
    {
        static readonly Regex[] Strong =
        {
            new Regex(@"<meta[^>]+name\s*=\s*[""'](?:citation_pdf_url|bepress_citation_pdf_url|eprints\.document_url)[""'][^>]*content\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase),
            new Regex(@"<meta[^>]+content\s*=\s*[""']([^""']+)[""'][^>]*name\s*=\s*[""'](?:citation_pdf_url|bepress_citation_pdf_url)[""']", RegexOptions.IgnoreCase),
            new Regex(@"<link[^>]+type\s*=\s*[""']application/pdf[""'][^>]*href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase),
            new Regex(@"<link[^>]+href\s*=\s*[""']([^""']+)[""'][^>]*type\s*=\s*[""']application/pdf[""']", RegexOptions.IgnoreCase),
            // DSpace clasic și DSpace 7 randat
            new Regex(@"href\s*=\s*[""']([^""']*/bitstream/(?:handle/)?[^""']+?\.pdf(?:\?[^""']*)?)[""']", RegexOptions.IgnoreCase),
            new Regex(@"href\s*=\s*[""']([^""']*/bitstreams/[0-9a-f-]{36}/download)[""']", RegexOptions.IgnoreCase),
            // OJS: /article/download/…
            new Regex(@"href\s*=\s*[""']([^""']*/article/download/[^""']+)[""']", RegexOptions.IgnoreCase),
        };

        static readonly Regex AnyPdf = new Regex(@"href\s*=\s*[""']([^""'#\s]+\.pdf(?:\?[^""'#\s]*)?)[""']", RegexOptions.IgnoreCase);
        static readonly Regex NotArticle = new Regex(@"guide|instruct|template|policy|politic|regulament|licen[cs]e|ethic|etic|author|autori|cover|poster|program|norme|formular", RegexOptions.IgnoreCase);

        /// <summary>Linkurile spre PDF găsite pe pagina articolului (cele mai sigure primele); lista e goală dacă nu e niciunul.</summary>
        public static Task<List<string>> Find(string url, CancellationToken ct) { return Find(url, ct, true, 25); }

        /// <param name="render">Paginile făcute în JavaScript se deschid în browserul intern (lent: până la 25 s, puține în paralel);
        /// verificarea din fundal a listei nu-l folosește, doar descărcarea.</param>
        public static async Task<List<string>> Find(string url, CancellationToken ct, bool render, int seconds)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(url)) return found;
            var r = await Http.GetText(url, ct, TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            string page = r.FinalUrl ?? url;
            if (r.Ok && LooksPdf(r)) { found.Add(page); return found; }
            if (r.Ok) found.AddRange(FromHtml(r.Body, page));

            // DSpace 7 (Angular): pagina nu are linkuri în HTML, dar API-ul REST dă fișierele
            if (found.Count == 0 && (r.Body ?? "").Contains("<ds-app"))
                found.AddRange(await DSpace7(page, ct).ConfigureAwait(false));

            // pagini făcute în JavaScript sau care cer verificare: browserul intern, dacă e disponibil
            if (found.Count == 0 && render && PageRenderer.Enabled && (!r.Ok || Http.IsChallenge(r) || Visible(r.Body).Length < 1500))
            {
                try
                {
                    var rr = await PageRenderer.Render(page, new[] { "pdf" }, ct, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
                    if (rr != null && rr.Body != null) found.AddRange(FromHtml(rr.Body, rr.FinalUrl ?? page));
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            return found.Distinct().ToList();
        }

        static bool LooksPdf(HttpResult r)
        {
            return (r.Body ?? "").StartsWith("%PDF");
        }

        static string Visible(string html)
        {
            return Regex.Replace(Regex.Replace(html ?? "", @"(?is)<script.*?</script>|<style.*?</style>", " "), "<[^>]+>", " ").Trim();
        }

        public static List<string> FromHtml(string html, string pageUrl)
        {
            var list = new List<string>();
            foreach (var rx in Strong)
                foreach (Match m in rx.Matches(html ?? ""))
                {
                    string abs = Html.Resolve(pageUrl, WebUtility.HtmlDecode(m.Groups[1].Value).Trim());
                    if (abs != null && !list.Contains(abs) && !NotArticle.IsMatch(FileName(abs))) list.Add(abs);
                }
            if (list.Count > 0) return list;
            // un singur PDF pe pagină (în afară de ghiduri, regulamente…): aproape sigur e articolul
            var any = AnyPdf.Matches(html ?? "").Cast<Match>()
                            .Select(m => Html.Resolve(pageUrl, WebUtility.HtmlDecode(m.Groups[1].Value)))
                            .Where(u => u != null && !NotArticle.IsMatch(FileName(u))).Distinct().ToList();
            if (any.Count == 1) list.Add(any[0]);
            return list;
        }

        static string FileName(string url)
        {
            try { return Uri.UnescapeDataString(new Uri(url).AbsolutePath.Split('/').Last()); } catch { return url; }
        }

        /// <summary>DSpace 7: /handle/123/456 sau /items/uuid → pachetul ORIGINAL → fișierele PDF.</summary>
        static async Task<List<string>> DSpace7(string page, CancellationToken ct)
        {
            var list = new List<string>();
            Uri u;
            if (!Uri.TryCreate(page, UriKind.Absolute, out u)) return list;
            string api = u.Scheme + "://" + u.Authority + "/server/api";
            string itemUrl = null;
            var h = Regex.Match(u.AbsolutePath, @"/handle/(\d+(?:\.\d+)*/\d+)");
            var it = Regex.Match(u.AbsolutePath, @"/(?:items|entities/[a-z]+)/([0-9a-f-]{36})", RegexOptions.IgnoreCase);
            if (it.Success) itemUrl = api + "/core/items/" + it.Groups[1].Value;
            else if (h.Success) itemUrl = api + "/pid/find?id=" + Uri.EscapeDataString(h.Groups[1].Value).Replace("%2F", "/");
            if (itemUrl == null) return list;
            try
            {
                var item = Api.Json((await Api.Get(itemUrl, ct, 20, false).ConfigureAwait(false)).Body) as Dictionary<string, object>;
                string bundles = J.Str(J.Obj(J.Obj(item, "_links"), "bundles"), "href");
                if (bundles.Length == 0) return list;
                var b = Api.Json((await Api.Get(bundles + "?embed=bitstreams", ct, 20, false).ConfigureAwait(false)).Body) as Dictionary<string, object>;
                foreach (var bundle in J.Objs(J.Obj(b, "_embedded"), "bundles"))
                {
                    if (J.Str(bundle, "name") != "ORIGINAL") continue;
                    foreach (var bs in J.Objs(J.Obj(J.Obj(J.Obj(bundle, "_embedded"), "bitstreams"), "_embedded"), "bitstreams"))
                    {
                        string name = J.Str(bs, "name");
                        string content = J.Str(J.Obj(J.Obj(bs, "_links"), "content"), "href");
                        if (content.Length > 0 && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) list.Add(content);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            return list;
        }
    }
}
