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
        public string Url { get { return "https://" + Domain; } }
    }

    /// <summary>
    /// Ține listele de oglinzi LibGen și Sci-Hub. Stările vin de la open-slum.org
    /// (Shadow Library Uptime Monitor); aplicația încearcă oglinzile în ordinea stării.
    /// </summary>
    public static class Mirrors
    {
        public const string OpenSlumUrl = "https://open-slum.org/";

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
        public static readonly List<string> Anna = new List<string> { "annas-archive.gl", "annas-archive.pk", "annas-archive.gd", "yqrii5.org", "wbsg8v.xyz" };
        public static readonly List<string> Randombook = new List<string> { "randombook.org", "libgen.pw", "libgen.me", "libgen.xyz" };
        public static readonly List<string> ZLib = new List<string> { "z-library.sk", "z-lib.sk", "1lib.sk", "z-lib.gl", "z-lib.gd", "go-to-library.sk", "library-access.sk" };
        public static readonly List<string> Welib = new List<string> { "welib.org" };
        public static readonly List<string> Motw = new List<string> { "library.memoryoftheworld.org" };
        public static string WorkingAnna, WorkingRandombook, WorkingMotw;

        /// <summary>Ce face aplicația cu un domeniu (coloana „Folosit pentru” din pagina Oglinzi).</summary>
        public static string UsedFor(string domain)
        {
            if (LibGen.Contains(domain)) return "căutare + linkuri de descărcare cărți";
            if (SciHub.Contains(domain)) return "descărcare articole";
            if (Motw.Contains(domain)) return "căutare + descărcare directă (API)";
            if (Randombook.Contains(domain)) return "linkuri de descărcare după MD5 (API)";
            if (Anna.Contains(domain) || Welib.Contains(domain)) return "căutare + linkuri după MD5, dacă nu cere verificare; altfel browser";
            if (ZLib.Contains(domain)) return "browser (cere cont)";
            return "doar link (browser)";
        }

        /// <summary>Toate serviciile citite de pe open-slum (afișate în tabul „Oglinzi”).</summary>
        public static List<MirrorInfo> All = new List<MirrorInfo>();
        public static DateTime? LastUpdate;

        static readonly Dictionary<string, string> status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly object sync = new object();
        public static string WorkingLibGen;
        public static string WorkingSciHub;

        static int Rank(string domain)
        {
            string s;
            lock (sync) { if (!status.TryGetValue(domain, out s)) s = "UNKNOWN"; }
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

        static void AddTo(List<string> list, string domain)
        {
            if (!list.Contains(domain, StringComparer.OrdinalIgnoreCase)) list.Add(domain.ToLowerInvariant());
        }

        public static string StatusOf(string domain)
        {
            string s;
            lock (sync) { return status.TryGetValue(domain, out s) ? s : "—"; }
        }

        /// <summary>Descarcă pagina open-slum.org și citește grupurile, domeniile și stările lor.</summary>
        public static async Task<List<MirrorInfo>> RefreshFromOpenSlum(CancellationToken ct)
        {
            var r = await Http.GetText(OpenSlumUrl, ct);
            if (!r.Ok) throw new Exception(r.Error ?? ("HTTP " + r.Status));
            var found = Parse(r.Body);
            if (found.Count == 0) throw new Exception("Pagina open-slum.org nu a putut fi citită (structura s-a schimbat?).");

            lock (sync)
            {
                foreach (var m in found) status[m.Domain] = m.Status;
                foreach (var m in found.Where(x => x.Service.IndexOf("Library Genesis", StringComparison.OrdinalIgnoreCase) >= 0))
                    if (!LibGen.Contains(m.Domain, StringComparer.OrdinalIgnoreCase)) LibGen.Add(m.Domain.ToLowerInvariant());
                foreach (var m in found.Where(x => x.Service.IndexOf("Sci-Hub", StringComparison.OrdinalIgnoreCase) >= 0
                                                   && x.Domain.StartsWith("sci-hub.", StringComparison.OrdinalIgnoreCase)))
                    if (!SciHub.Contains(m.Domain, StringComparer.OrdinalIgnoreCase)) SciHub.Add(m.Domain.ToLowerInvariant());
                foreach (var m in found)
                {
                    string svc = m.Service.ToLowerInvariant(), d = m.Domain;
                    if (svc.Contains("anna") && !d.StartsWith("software.")) AddTo(Anna, d);
                    else if (svc.Contains("randombook")) AddTo(Randombook, d);
                    else if (svc.Contains("z-library") || svc.Contains("zlibrary")) AddTo(ZLib, d);
                    else if (d.Contains("welib")) AddTo(Welib, d);
                    else if (d.Contains("memoryoftheworld")) AddTo(Motw, d);
                }
                All = found;
                LastUpdate = DateTime.Now;
            }
            return found;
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
                var items = Regex.Split(card, "<li class=\"domain-item-dense\">");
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
                    list.Add(mi);
                }
            }
            return list;
        }

        /// <summary>Verifică rapid dacă o oglindă răspunde (fără a ocoli verificările anti-bot).</summary>
        public static async Task<string> Probe(string domain, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = await Http.GetText("https://" + domain + "/", ct);
            sw.Stop();
            if (r.Error != null) return "eroare: " + r.Error;
            if (Http.IsChallenge(r)) return "verificare anti-bot (" + r.Status + ")";
            if (!r.Ok) return "HTTP " + r.Status;
            return "OK, " + sw.ElapsedMilliseconds + " ms";
        }
    }
}
