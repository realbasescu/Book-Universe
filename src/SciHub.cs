using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    public class ArticleMeta
    {
        public string Title = "";
        public List<string> Authors = new List<string>();
        public string Journal = "";
        public int? Year;

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(Title.Length > 0 ? Title : "(fără titlu)");
            if (Authors.Count > 0) sb.Append(" — ").Append(string.Join(", ", Authors.Take(4))).Append(Authors.Count > 4 ? " et al." : "");
            if (Journal.Length > 0) sb.Append(" · ").Append(Journal);
            if (Year.HasValue) sb.Append(" (").Append(Year.Value).Append(")");
            return sb.ToString();
        }
    }

    public class SciHubResult
    {
        public string PdfUrl;
        public string Mirror;
        public string PageUrl;            // pagina articolului pe oglinda folosită
        public string BrowserFallback;    // prima oglindă care a cerut verificare umană
        public List<string> Attempts = new List<string>();
    }

    /// <summary>Articole științifice: caută PDF-ul unui DOI pe oglinzile Sci-Hub.</summary>
    public static class SciHub
    {
        /// <summary>Acceptă DOI simplu, „doi:…”, linkuri doi.org, linkuri de editură sau PMID.</summary>
        public static string NormalizeId(string input)
        {
            string s = (input ?? "").Trim().Trim('"', '\'', '<', '>');
            s = Regex.Replace(s, @"^(https?://)?(dx\.)?doi\.org/", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^doi:\s*", "", RegexOptions.IgnoreCase);
            if (s.StartsWith("10.") || Regex.IsMatch(s, @"^\d+$") || s.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return s;
            var m = Regex.Match(s, @"10\.\d{4,9}/\S+");
            return m.Success ? m.Value.TrimEnd('.', ',', ';') : s;
        }

        public static bool IsDoi(string id) { return Regex.IsMatch(id ?? "", @"^10\.\d{4,9}/\S+$"); }

        public static async Task<SciHubResult> Resolve(string id, CancellationToken ct)
        {
            var res = new SciHubResult();
            foreach (string mirror in Mirrors.OrderedSciHub())
            {
                ct.ThrowIfCancellationRequested();
                string page = "https://" + mirror + "/" + id;
                var r = await Http.GetText(page, ct);
                if (r.Error != null) { res.Attempts.Add(mirror + ": " + r.Error); continue; }
                if (Http.IsChallenge(r))
                {
                    res.Attempts.Add(mirror + ": cere verificare anti-robot (se poate deschide în browser)");
                    if (res.BrowserFallback == null) res.BrowserFallback = page;
                    continue;
                }
                if (!r.Ok) { res.Attempts.Add(mirror + ": HTTP " + r.Status); continue; }

                string pdf = FindPdf(r.Body, r.FinalUrl ?? page);
                if (pdf != null)
                {
                    res.PdfUrl = pdf;
                    res.Mirror = mirror;
                    res.PageUrl = page;
                    Mirrors.WorkingSciHub = mirror;
                    return res;
                }
                res.Attempts.Add(mirror + ": articolul nu este disponibil aici");
                if (res.BrowserFallback == null) res.BrowserFallback = page;
            }
            return res;
        }

        static string FindPdf(string html, string pageUrl)
        {
            var patterns = new[]
            {
                "<object[^>]*\\bdata\\s*=\\s*[\"']([^\"']+)[\"']",
                "<embed[^>]*\\bsrc\\s*=\\s*[\"']([^\"']+)[\"']",
                "<iframe[^>]*\\bsrc\\s*=\\s*[\"']([^\"']+\\.pdf[^\"']*)[\"']",
                "citation_pdf_url\"\\s*content\\s*=\\s*\"([^\"]+)\"",
                "[\"'](/(?:storage|downloads|tree)/[^\"'#]+\\.pdf)",
                "[\"']((?:https?:)?//[^\"'#\\s]+\\.pdf)",
            };
            foreach (var p in patterns)
            {
                var m = Regex.Match(html, p, RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string href = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
                int hash = href.IndexOf('#');
                if (hash >= 0) href = href.Substring(0, hash);
                if (href.Length == 0) continue;
                string abs = Html.Resolve(pageUrl, href);
                if (abs != null) return abs;
            }
            return null;
        }

        /// <summary>Metadate de la Crossref (api.crossref.org), folosite pentru numele fișierului.</summary>
        public static async Task<ArticleMeta> GetMeta(string doi, CancellationToken ct)
        {
            if (!IsDoi(doi)) return null;
            var r = await Discovery.CrossrefGet("https://api.crossref.org/works/" + Uri.EscapeDataString(doi), ct, TimeSpan.FromSeconds(30));
            if (!r.Ok) return null;
            try
            {
                var js = new JavaScriptSerializer();
                js.MaxJsonLength = int.MaxValue;
                var root = js.DeserializeObject(r.Body) as Dictionary<string, object>;
                var msg = root != null && root.ContainsKey("message") ? root["message"] as Dictionary<string, object> : null;
                if (msg == null) return null;
                var meta = new ArticleMeta();
                meta.Title = First(msg, "title");
                meta.Journal = First(msg, "container-title");
                // la unele cărți (monografii, volume colective) Crossref trece autorul doar ca „editor”
                string who = msg.ContainsKey("author") && msg["author"] is IEnumerable ? "author" : msg.ContainsKey("editor") && msg["editor"] is IEnumerable ? "editor" : null;
                if (who != null)
                {
                    foreach (var a in (IEnumerable)msg[who])
                    {
                        var ad = a as Dictionary<string, object>;
                        if (ad == null) continue;
                        string family = ad.ContainsKey("family") ? Convert.ToString(ad["family"]) : "";
                        string given = ad.ContainsKey("given") ? Convert.ToString(ad["given"]) : "";
                        string name = ad.ContainsKey("name") ? Convert.ToString(ad["name"]) : "";
                        string full = (given + " " + family).Trim();
                        if (full.Length == 0) full = name;
                        if (full.Length > 0) meta.Authors.Add(full);
                    }
                }
                foreach (var key in new[] { "published-print", "published-online", "issued", "created" })
                {
                    if (!msg.ContainsKey(key)) continue;
                    var d = msg[key] as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("date-parts")) continue;
                    var parts = d["date-parts"] as object[];
                    if (parts == null || parts.Length == 0) continue;
                    var first = parts[0] as object[];
                    if (first == null || first.Length == 0 || first[0] == null) continue;
                    meta.Year = Convert.ToInt32(first[0]);
                    break;
                }
                return meta;
            }
            catch { return null; }
        }

        static string First(Dictionary<string, object> d, string key)
        {
            if (!d.ContainsKey(key)) return "";
            var arr = d[key] as object[];
            if (arr != null) return arr.Length > 0 ? Html.Text(Convert.ToString(arr[0])) : "";
            return Html.Text(Convert.ToString(d[key]));
        }

        public static string FileNameFor(string id, ArticleMeta meta)
        {
            if (meta != null && meta.Title.Length > 0)
            {
                var sb = new StringBuilder();
                if (meta.Authors.Count > 0)
                {
                    string a = meta.Authors[0];
                    int sp = a.LastIndexOf(' ');
                    sb.Append(sp > 0 ? a.Substring(sp + 1) : a);
                    if (meta.Authors.Count > 1) sb.Append(" et al.");
                    sb.Append(" ");
                }
                if (meta.Year.HasValue) sb.Append(meta.Year.Value).Append(" ");
                sb.Append("- ").Append(meta.Title);
                return FileNames.Sanitize(sb.ToString()) + ".pdf";
            }
            return FileNames.Sanitize(id.Replace('/', '_')) + ".pdf";
        }
    }
}
