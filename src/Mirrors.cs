using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    public class MirrorInfo
    {
        public string Service;
        public string Domain;
        public string Status = "NECUNOSCUT";
        public string Probe = "";
        public string Section = "";     // subsecțiunea de pe open-slum (ex. „Download servers”)
        public string Link;             // pagina deschisă la dublu-clic (implicit domeniul)
        public string Url { get { return Link ?? "https://" + Domain; } }
    }

    /// <summary>Un site sursă pe care open-slum nu îl urmărește (API-uri de cărți și articole).</summary>
    public class SourceSite
    {
        public string Service, Domain, UsedFor, Link, Expect;
        public Func<string> ProbeUrl;
        public bool AppUa;              // Crossref, Wikimedia și OpenAlex cer User-Agent de aplicație
        public bool PageClient;         // se cere ca o pagină web (ca în aplicație), nu ca API
        public int Category;            // 0 cărți, 1 articole, 2 căutare amplă

        public SourceSite(int category, string service, string domain, string usedFor, string link, Func<string> probeUrl, string expect, bool appUa)
        {
            Category = category; Service = service; Domain = domain; UsedFor = usedFor; Link = link; ProbeUrl = probeUrl; Expect = expect; AppUa = appUa;
        }
    }

    /// <summary>
    /// Ține listele de oglinzi LibGen și Sci-Hub. Stările vin de la open-slum.org
    /// (Shadow Library Uptime Monitor); aplicația încearcă oglinzile în ordinea stării.
    /// </summary>
    public static class Mirrors
    {
        public const string OpenSlumUrl = "https://open-slum.org/";
        public const string OpenSlumFallbackUrl = "https://open-slum.pages.dev/";

        public static readonly List<string> LibGen = new List<string>
        {
            "libgen.li", "libgen.gl", "libgen.la", "libgen.vg", "libgen.bz"
        };

        public static readonly List<string> SciHub = new List<string>
        {
            "sci-hub.ru", "sci-hub.st", "sci-hub.reatk.com", "sci-hub.su", "sci-hub.box",
            "sci-hub.red", "sci-hub.shop", "sci-hub.vg", "sci-hub.al"
        };

        // Celelalte servicii de pe open-slum.org. Listele se completează automat la actualizare.
        public static readonly List<string> Anna = new List<string> { "annas-archive.gl", "annas-archive.pk", "annas-archive.gd" };
        // Serverele de fișiere ale Anna's Archive: nu au pagină proprie, deci HTTP 403 „Link expired or invalid” e răspunsul normal.
        public static readonly List<string> AnnaFiles = new List<string> { "yqrii5.org", "wbsg8v.xyz" };
        public static readonly List<string> Randombook = new List<string> { "randombook.org", "libgen.pw", "libgen.me", "libgen.xyz" };
        public static readonly List<string> ZLib = new List<string> { "z-library.sk", "z-lib.sk", "1lib.sk", "z-lib.gl", "z-lib.gd", "go-to-library.sk", "library-access.sk" };
        public static readonly List<string> Welib = new List<string> { "welib.org" };
        public static readonly List<string> Motw = new List<string> { "library.memoryoftheworld.org" };
        public static readonly List<string> Liber3 = new List<string> { "liber3.eth.limo" };
        // Oglinzi noi descoperite automat de pe open-slum.org la actualizare
        public static readonly List<string> DynamicMirrors = new List<string>();
        public static string WorkingAnna, WorkingRandombook, WorkingMotw, WorkingDynamic;

        /// <summary>Celelalte site-uri de pe care aplicația caută sau descarcă (nu sunt pe open-slum).</summary>
        public static readonly List<SourceSite> Others = new List<SourceSite>
        {
            new SourceSite(0, "Internet Archive", "archive.org", "cărți: căutare + descărcare fișiere (API)", null,
                () => "https://archive.org/advancedsearch.php?q=title%3Atest&fl%5B%5D=identifier&rows=1&output=json", "\"docs\"", false),
            new SourceSite(0, "Project Gutenberg", "www.gutenberg.org", "cărți: domeniul public, EPUB și text", null,
                () => "https://www.gutenberg.org/ebooks/search.opds/?query=test", "<feed", false),
            new SourceSite(0, "Open Library", "openlibrary.org", "cărți: fișe + împrumut online (fișierele, pe archive.org)", null,
                () => "https://openlibrary.org/search.json?q=test&limit=1&fields=key", "\"docs\"", false),
            new SourceSite(0, "Wikisource", "wikisource.org", "cărți: texte transcrise (API, toate limbile)", "https://wikisource.org/",
                () => "https://en.wikisource.org/w/api.php?action=query&list=search&srsearch=test&srlimit=1&format=json", "\"search\"", true),
            new SourceSite(0, "Wikisource", "ws-export.wmcloud.org", "cărți: EPUB generat din Wikisource", null,
                () => "https://ws-export.wmcloud.org/", "Wikisource", true),
            new SourceSite(0, "Google Books", "www.googleapis.com", "cărți: fișe; fișier doar pentru domeniul public (API)", "https://books.google.com/",
                () => "https://www.googleapis.com/books/v1/volumes?q=test&maxResults=1" + (Discovery.GoogleBooksKey.Length > 0 ? "&key=" + Uri.EscapeDataString(Discovery.GoogleBooksKey) : ""),
                "\"kind\"", false),
            new SourceSite(1, "Crossref", "api.crossref.org", "articole + cărți academice: index DOI, metadate", "https://www.crossref.org/",
                () => "https://api.crossref.org/works?query=test&rows=1", "\"message\"", true),
            new SourceSite(1, "OpenAlex", "api.openalex.org", "articole: index + linkuri spre PDF-uri libere", "https://openalex.org/",
                () => "https://api.openalex.org/works?search=test&per-page=1" + (Discovery.OpenAlexKey.Length > 0 ? "&api_key=" + Uri.EscapeDataString(Discovery.OpenAlexKey) : ""),
                "\"results\"", true),
            new SourceSite(1, "CORE", "api.core.ac.uk", "articole: depozitele universităților, cu PDF", "https://core.ac.uk/",
                () => "https://api.core.ac.uk/v3/search/works/?q=test&limit=1", "\"results\"", false),
            new SourceSite(1, "DOAJ", "doaj.org", "articole: reviste cu acces liber", null,
                () => "https://doaj.org/api/search/articles/test?pageSize=1", "\"results\"", false),
            new SourceSite(1, "DOI", "doi.org", "articole: pagina editorului (PDF de pe pagină)", null,
                () => "https://doi.org/10.1000/182", null, false),
            new SourceSite(2, "Europeana", "api.europeana.eu", "căutare amplă: biblioteci și arhive europene", "https://www.europeana.eu/",
                () => "https://api.europeana.eu/record/v2/search.json?wskey=api2demo&rows=1&query=test", "\"items\"", false),
            new SourceSite(2, "DuckDuckGo", "html.duckduckgo.com", "căutare amplă: PDF-uri și pagini de pe web", "https://duckduckgo.com/",
                () => "https://html.duckduckgo.com/html/?q=test", "result__a", false) { PageClient = true },
        };

        static SourceSite Other(string domain)
        {
            return Others.FirstOrDefault(o => o.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Ce face aplicația cu un domeniu (coloana „Folosit pentru” din pagina Oglinzi).</summary>
        public static string UsedFor(string domain)
        {
            if (LibGen.Contains(domain)) return "cărți: căutare + linkuri de descărcare";
            if (SciHub.Contains(domain)) return "articole: PDF după DOI";
            if (Motw.Contains(domain)) return "cărți: căutare + descărcare directă (API)";
            if (Randombook.Contains(domain)) return "cărți: căutare + linkuri după MD5 (API)";
            if (AnnaFiles.Contains(domain)) return "cărți: serverele de fișiere ale Anna's Archive (403 „Link expired” e normal)";
            if (Anna.Contains(domain) || Welib.Contains(domain)) return "cărți: căutare + linkuri după MD5, dacă nu cere verificare; altfel browser";
            if (ZLib.Contains(domain)) return "cărți: doar în browser (cere cont)";
            if (Liber3.Contains(domain)) return "cărți: doar în browser (căutare Liber3 / IPFS)";
            if (DynamicMirrors.Contains(domain)) return "cărți: oglindă detectată automat (open-slum)";
            var o = Other(domain);
            if (o != null) return o.UsedFor;
            return LinkOnly;
        }

        public const string LinkOnly = "doar link (browser)";

        /// <summary>Ordinea grupurilor în pagina Oglinzi: 0 cărți, 1 articole, 2 căutare amplă, 3 doar link.</summary>
        public static int Category(string domain)
        {
            if (SciHub.Contains(domain)) return 1;
            var o = Other(domain);
            if (o != null) return o.Category;
            return UsedFor(domain) == LinkOnly ? 3 : 0;
        }

        /// <summary>Toate serviciile citite de pe open-slum (afișate în tabul „Oglinzi”).</summary>
        public static List<MirrorInfo> All = new List<MirrorInfo>();
        public static DateTime? LastUpdate;

        static readonly Dictionary<string, string> status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly object sync = new object();
        public static string WorkingLibGen;
        public static string WorkingSciHub;

        // rezultatul ultimului test din aplicație: 0 merge, 1 lent sau cu verificare, 4 nu merge
        static readonly Dictionary<string, int> probed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static int Rank(string domain)
        {
            string s;
            int p;
            lock (sync)
            {
                // Testul aplicației verifică exact ce folosește aplicația (căutarea, API-ul), deci are întâietate
                // față de open-slum, care uneori arată DOWN o oglindă care caută normal (ex. libgen.bz).
                if (probed.TryGetValue(domain, out p)) return p;
                if (!status.TryGetValue(domain, out s)) s = "UNKNOWN";
            }
            switch (s)
            {
                case "UP": return 0;
                case "PROTECTED": return 1;
                case "DEGRADED": return 2;
                case "COLLECTING": return 2;
                case "UNKNOWN": return 3;
                default: return 4; // DOWN
            }
        }

        static List<string> Ordered(List<string> list, string working)
        {
            List<string> copy;
            lock (sync) { copy = list.ToList(); }
            // Sortare stabilă: oglinda care a mers ultima dată e prima, apoi după starea de pe open-slum.
            var ordered = copy.Select((d, i) => new { d, i })
                .OrderBy(x => x.d == working ? -1 : Rank(x.d))
                .ThenBy(x => x.i)
                .Select(x => x.d).ToList();
            return ordered;
        }

        public static List<string> OrderedLibGen() { return Ordered(LibGen, WorkingLibGen); }
        public static List<string> OrderedSciHub() { return Ordered(SciHub, WorkingSciHub); }
        public static List<string> OrderedAnna() { return Ordered(Anna.Concat(Welib).ToList(), WorkingAnna); }
        public static List<string> OrderedRandombook() { return Ordered(Randombook, WorkingRandombook); }
        public static List<string> OrderedZLib() { return Ordered(ZLib, null); }
        public static List<string> OrderedMotw() { return Ordered(Motw, WorkingMotw); }
        public static List<string> OrderedLiber3() { return Ordered(Liber3, null); }
        public static List<string> OrderedDynamic() { return Ordered(DynamicMirrors, WorkingDynamic); }

        static bool IsNonBookMetaHost(string domain)
        {
            string d = (domain ?? "").ToLowerInvariant();
            if (d.Length == 0) return true;
            if (d.StartsWith("software.") || d.StartsWith("blog.") || d.StartsWith("forum.") || d.StartsWith("status.") || d.StartsWith("docs.") || d.StartsWith("wiki."))
                return true;
            return d.Contains("github.com") || d.Contains("fmhy.net") || d.Contains("open-slum.") || d.Contains("reddit.com") ||
                   d == "t.me" || d.Contains("telegram.") || d.Contains("wikipedia.org");
        }

        static void AddTo(List<string> list, string domain)
        {
            if (!list.Contains(domain, StringComparer.OrdinalIgnoreCase)) list.Add(domain.ToLowerInvariant());
        }

        /// <summary>Starea după testul aplicației, dacă a fost testată: „OK”, „SLOW” (lent/verificare), „FAIL”; altfel null.</summary>
        public static string ProbedState(string domain)
        {
            int p;
            lock (sync) { if (!probed.TryGetValue(domain, out p)) return null; }
            return p == 0 ? "OK" : p == 1 ? "SLOW" : "FAIL";
        }

        public static string StatusOf(string domain)
        {
            string s;
            lock (sync) { return status.TryGetValue(domain, out s) ? s : "—"; }
        }

        /// <summary>Descarcă pagina open-slum.org (cu fallback pe open-slum.pages.dev) și citește grupurile, domeniile și stările lor.</summary>
        public static async Task<List<MirrorInfo>> RefreshFromOpenSlum(CancellationToken ct)
        {
            List<MirrorInfo> found = null;
            Exception lastErr = null;
            foreach (string slumUrl in new[] { OpenSlumUrl, OpenSlumFallbackUrl })
            {
                try
                {
                    var r = await Http.GetText(slumUrl, ct);
                    if (!r.Ok) throw new Exception(r.Error ?? ("HTTP " + r.Status));
                    var parsed = Parse(r.Body);
                    if (parsed.Count == 0) throw new Exception("Pagina open-slum nu a putut fi citită (structura s-a schimbat?).");
                    found = parsed;
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { lastErr = ex; }
            }
            if (found == null) throw lastErr ?? new Exception("open-slum indisponibil");

            lock (sync)
            {
                foreach (var m in found) status[m.Domain] = m.Status;
                foreach (var m in found.Where(x => x.Service.IndexOf("Library Genesis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                   x.Service.IndexOf("LibGen", StringComparison.OrdinalIgnoreCase) >= 0))
                    if (!LibGen.Contains(m.Domain, StringComparer.OrdinalIgnoreCase)) LibGen.Add(m.Domain.ToLowerInvariant());
                foreach (var m in found.Where(x => x.Service.IndexOf("Sci-Hub", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                   !x.Domain.StartsWith("software.", StringComparison.OrdinalIgnoreCase)))
                    if (!SciHub.Contains(m.Domain, StringComparer.OrdinalIgnoreCase)) SciHub.Add(m.Domain.ToLowerInvariant());
                foreach (var m in found)
                {
                    string svc = m.Service.ToLowerInvariant(), d = m.Domain;
                    if (IsFileServers(m))
                    {
                        // nu sunt oglinzi de căutare: aplicația nu trebuie să caute pe ele
                        Anna.RemoveAll(x => x.Equals(d, StringComparison.OrdinalIgnoreCase));
                        if (svc.Contains("anna")) AddTo(AnnaFiles, d);
                        m.Service = m.Service + " (fișiere)";
                        continue;
                    }
                    if (svc.Contains("anna") && !d.StartsWith("software.")) AddTo(Anna, d);
                    else if (svc.Contains("randombook")) AddTo(Randombook, d);
                    else if (svc.Contains("z-library") || svc.Contains("zlibrary") || svc.Contains("z-lib")) AddTo(ZLib, d);
                    else if (d.Contains("welib")) AddTo(Welib, d);
                    else if (d.Contains("memoryoftheworld")) AddTo(Motw, d);
                    else if (d.Contains("liber3")) AddTo(Liber3, d);
                    else if (!LibGen.Contains(d, StringComparer.OrdinalIgnoreCase) &&
                             !SciHub.Contains(d, StringComparer.OrdinalIgnoreCase) &&
                             !AnnaFiles.Contains(d, StringComparer.OrdinalIgnoreCase) &&
                             Other(d) == null &&
                             !IsNonBookMetaHost(d))
                    {
                        AddTo(DynamicMirrors, d);
                    }
                }
                All = found;
                LastUpdate = DateTime.Now;
            }
            return found;
        }

        static bool IsFileServers(MirrorInfo m)
        {
            return m.Section.IndexOf("download", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static List<MirrorInfo> Parse(string html)
        {
            var list = new List<MirrorInfo>();
            var cards = Regex.Split(html, "<div class=\"site-card\">");
            for (int c = 1; c < cards.Length; c++)
            {
                string card = cards[c];
                var title = Regex.Match(card, "class=\"site-card-title\"[^>]*>([^<]+)<");
                string service = title.Success ? Html.Text(title.Groups[1].Value) : "?";
                // o carte poate avea subsecțiuni (ex. „Download servers” la Anna's Archive)
                var parts = Regex.Split(card, "<div class=\"domain-subsection\"");
                for (int p = 0; p < parts.Length; p++)
                {
                    string section = "";
                    if (p > 0)
                    {
                        var sub = Regex.Match(parts[p], "class=\"domain-subsection-title\"[^>]*>([^<]+)<");
                        section = sub.Success ? Html.Text(sub.Groups[1].Value).Trim() : "?";
                    }
                    var items = Regex.Split(parts[p], "<li class=\"domain-item-dense\">");
                    for (int i = 1; i < items.Length; i++)
                    {
                        string item = items[i];
                        var tag = Regex.Match(item, "<a[^>]*domain-link[^>]*>");
                        if (!tag.Success) continue;
                        string href = Html.Attr(tag.Value, "href");
                        string host = Http.HostOf(href ?? "");
                        if (string.IsNullOrEmpty(host)) continue;
                        var st = Regex.Match(item, "status-badge compact ([a-zA-Z]+)");
                        var mi = new MirrorInfo();
                        mi.Service = service;
                        mi.Domain = host.ToLowerInvariant();
                        mi.Status = st.Success ? st.Groups[1].Value.ToUpperInvariant() : "UNKNOWN";
                        mi.Section = section;
                        list.Add(mi);
                    }
                }
            }
            return list;
        }

        /// <summary>
        /// Testează un domeniu exact cum îl folosește aplicația: la LibGen o căutare, la Randombook și MotW
        /// API-ul, la celelalte surse o cerere mică la API. Nu ocolește verificările anti-bot.
        /// </summary>
        public static async Task<string> Probe(string domain, CancellationToken ct)
        {
            string url = "https://" + domain + "/", expect = null;
            bool appUa = false, fileServer = false;
            int slowMs = 8000;
            var other = Other(domain);
            if (other != null) { url = other.ProbeUrl(); expect = other.Expect; appUa = other.AppUa; slowMs = 15000; }
            else if (LibGen.Contains(domain)) { url += "index.php?req=test&res=25"; expect = "tablelibgen"; slowMs = 10000; }
            else if (Randombook.Contains(domain)) { url += "api/search/by-params?query=test&collection=libgen&from=0"; expect = "\"result\""; }
            else if (Motw.Contains(domain)) { url += "search/title/test"; expect = "\"_items\""; }
            else if (AnnaFiles.Contains(domain)) fileServer = true;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = other != null && !other.PageClient ? await Api.Get(url, ct, 30, appUa).ConfigureAwait(false)
                                  : await Http.GetText(url, ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            sw.Stop();
            long ms = sw.ElapsedMilliseconds;
            string time = ms >= 10000 ? (ms / 1000.0).ToString("0.#") + " s" : ms + " ms";
            int rank;
            string text;
            if (r.Error != null) { rank = 4; text = "eroare: " + r.Error; }
            else if (fileServer && r.Status == 403 && (r.Body ?? "").IndexOf("Link expired", StringComparison.OrdinalIgnoreCase) >= 0)
            { rank = 0; text = "OK, " + time + " (server de fișiere, 403 normal)"; }
            else if (r.Status == 429) { rank = 1; text = domain.Contains("googleapis") ? "limită: cere cheie API (429)" : "limită de cereri (429)"; }
            else if (Http.IsChallenge(r) || (r.Body ?? "").Contains("anomaly-modal")) { rank = 1; text = "verificare anti-bot (" + r.Status + ")"; }
            else if (!r.Ok) { rank = 4; text = "HTTP " + r.Status; }
            else if (expect != null && (r.Body ?? "").IndexOf(expect, StringComparison.Ordinal) < 0) { rank = 4; text = "răspuns neașteptat"; }
            else if (ms > slowMs) { rank = 1; text = "OK, dar lent: " + time; }
            else { rank = 0; text = "OK, " + time; }
            lock (sync) probed[domain] = rank;
            return text;
        }
    }
}
