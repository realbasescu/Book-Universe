using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>Filtrul de limbă din pagina Cărți: recunoaște limba scrisă în orice formă (English, eng, en, engleză…).</summary>
    public static class Languages
    {
        // nume afișat, apoi toate formele în care apare limba în rezultatele surselor
        public static readonly string[][] Options =
        {
            new[] { "Orice limbă" },
            new[] { "Română", "romanian", "română", "romana", "rum", "ron", "ro", "moldavian" },
            new[] { "Engleză", "english", "eng", "en" },
            new[] { "Germană", "german", "deutsch", "ger", "deu", "de" },
            new[] { "Franceză", "french", "français", "francais", "fre", "fra", "fr" },
            new[] { "Italiană", "italian", "italiano", "ita", "it" },
            new[] { "Spaniolă", "spanish", "español", "espanol", "spa", "es" },
            new[] { "Rusă", "russian", "русский", "rus", "ru" },
            new[] { "Maghiară", "hungarian", "magyar", "hun", "hu" },
            new[] { "Latină", "latin", "lat", "la" },
            new[] { "Greacă", "greek", "ancient greek", "gre", "ell", "grc", "el" },
        };

        /// <summary>Cartea e în limba aleasă (index în Options; 0 = orice limbă). Cărțile fără limbă cunoscută nu trec filtrul.</summary>
        public static bool Matches(string language, int option)
        {
            if (option <= 0 || option >= Options.Length) return true;
            if (string.IsNullOrWhiteSpace(language)) return false;
            var forms = Options[option];
            foreach (var part in Regex.Split(language.ToLowerInvariant(), @"[,;/|]+"))
            {
                string p = part.Trim();
                for (int i = 1; i < forms.Length; i++) if (p == forms[i]) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Sugestii pentru termeni scriși greșit („Liebniz” → „Leibniz”), din căutarea Wikipedia, care știe numele
    /// autorilor și titlurile. Se cere doar când o căutare nu are niciun rezultat.
    /// </summary>
    public static class Spelling
    {
        static readonly HttpClient client = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            // Wikimedia cere un User-Agent care identifică aplicația
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader/" + Updater.CurrentVersion.ToString(3) + " (" + Updater.ReleasesPage.Replace("/releases", "") + ")");
            return c;
        }

        /// <summary>Varianta corectată a căutării sau null dacă nu e nicio sugestie.</summary>
        public static async Task<string> SuggestAsync(string query, CancellationToken ct)
        {
            string q = (query ?? "").Trim();
            if (q.Length < 3 || StoreSearch.IsIsbn(q)) return null;
            foreach (var lang in new[] { "en", "ro" })
            {
                try
                {
                    string url = "https://" + lang + ".wikipedia.org/w/api.php?action=query&list=search&srsearch=" + Uri.EscapeDataString(q) +
                                 "&srinfo=suggestion&srprop=&srlimit=1&format=json";
                    using (var resp = await client.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) continue;
                        var root = new JavaScriptSerializer().DeserializeObject(await resp.Content.ReadAsStringAsync().ConfigureAwait(false)) as Dictionary<string, object>;
                        object query_, info, sugg;
                        if (root == null || !root.TryGetValue("query", out query_)) continue;
                        var qd = query_ as Dictionary<string, object>;
                        if (qd == null || !qd.TryGetValue("searchinfo", out info)) continue;
                        var id = info as Dictionary<string, object>;
                        if (id == null || !id.TryGetValue("suggestion", out sugg) || sugg == null) continue;
                        string s = MatchCase(q, Convert.ToString(sugg));
                        if (s.Length > 0 && !string.Equals(StoreSearch.Fold(s), StoreSearch.Fold(q), StringComparison.Ordinal)) return s;
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
            }
            return null;
        }

        /// <summary>Păstrează majusculele din textul scris de utilizator („Liebniz” → „Leibniz”, nu „leibniz”).</summary>
        static string MatchCase(string original, string suggestion)
        {
            var ow = original.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var sw = suggestion.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < sw.Length; i++)
            {
                string o = i < ow.Length ? ow[i] : "";
                if (o.Length > 0 && char.IsUpper(o[0]) && sw[i].Length > 0)
                    sw[i] = (o.All(c => !char.IsLetter(c) || char.IsUpper(c)) && o.Length > 1) ? sw[i].ToUpperInvariant()
                          : char.ToUpperInvariant(sw[i][0]) + sw[i].Substring(1);
            }
            return string.Join(" ", sw);
        }
    }
}
