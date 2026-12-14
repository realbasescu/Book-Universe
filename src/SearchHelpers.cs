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
            var want = Codes(Options[option][0]);
            return want.Count > 0 && Codes(language).Contains(want[0]);
        }

        // ------------------------------------------------------------------ numele limbilor
        // Fiecare rând: codul ISO 639-1, numele în română, apoi toate formele în care îl scriu sursele:
        // coduri ISO 639-2/3 („ita”, „spa”, „fre”/„fra”), numele în engleză, în limba respectivă și în alte limbi mari.
        static readonly string[][] Table =
        {
            new[] { "ro", "Română", "rum", "ron", "mol", "romanian", "romana", "rumanisch", "roumain", "rumeno", "rumano", "moldavian", "moldovan", "moldoveneasca", "румынский" },
            new[] { "en", "Engleză", "eng", "english", "engleza", "englisch", "anglais", "inglese", "ingles", "английский" },
            new[] { "de", "Germană", "ger", "deu", "gmh", "goh", "german", "germana", "deutsch", "allemand", "tedesco", "aleman", "alemao", "немецкий" },
            new[] { "fr", "Franceză", "fre", "fra", "frm", "fro", "french", "franceza", "francais", "franzosisch", "francese", "frances", "французский" },
            new[] { "it", "Italiană", "ita", "italian", "italiana", "italiano", "italien", "italienisch", "итальянский" },
            new[] { "es", "Spaniolă", "spa", "spanish", "spaniola", "espanol", "castellano", "castilian", "espagnol", "spanisch", "spagnolo", "espanhol", "испанский" },
            new[] { "pt", "Portugheză", "por", "portuguese", "portugheza", "portugues", "portugais", "portugiesisch", "portoghese", "португальский" },
            new[] { "ru", "Rusă", "rus", "russian", "rusa", "русский", "russe", "russisch", "russo", "ruso" },
            new[] { "pl", "Polonă", "pol", "polish", "polona", "polski", "polonais", "polnisch", "polacco", "polaco" },
            new[] { "hu", "Maghiară", "hun", "hungarian", "maghiara", "magyar", "hongrois", "ungarisch", "ungherese", "hungaro" },
            new[] { "nl", "Olandeză", "dut", "nld", "dutch", "olandeza", "nederlands", "flemish", "neerlandais", "niederlandisch", "olandese", "holandes" },
            new[] { "cs", "Cehă", "cze", "ces", "czech", "ceha", "cestina", "tcheque", "tschechisch", "ceco", "checo" },
            new[] { "sk", "Slovacă", "slo", "slk", "slovak", "slovaca", "slovencina" },
            new[] { "uk", "Ucraineană", "ukr", "ukrainian", "ucraineana", "украинский", "українська" },
            new[] { "el", "Greacă", "gre", "ell", "grc", "greek", "greaca", "ancient greek", "modern greek", "ελληνικα", "grec", "griechisch", "greco", "griego" },
            new[] { "tr", "Turcă", "tur", "ota", "turkish", "turca", "turkce", "turc", "turkisch", "turco" },
            new[] { "sv", "Suedeză", "swe", "swedish", "suedeza", "svenska", "suedois", "schwedisch", "svedese", "sueco" },
            new[] { "la", "Latină", "lat", "latin", "latina", "latein", "latino" },
            new[] { "no", "Norvegiană", "nor", "nob", "nno", "nb", "nn", "norwegian", "norvegiana", "norsk", "bokmal", "nynorsk" },
            new[] { "da", "Daneză", "dan", "danish", "daneza", "dansk", "danois", "danisch" },
            new[] { "fi", "Finlandeză", "fin", "finnish", "finlandeza", "suomi", "finnois", "finnisch" },
            new[] { "bg", "Bulgară", "bul", "bulgarian", "bulgara", "български", "bulgare", "bulgarisch" },
            new[] { "sr", "Sârbă", "srp", "scc", "serbian", "sarba", "srpski", "српски" },
            new[] { "hr", "Croată", "hrv", "scr", "croatian", "croata", "hrvatski" },
            new[] { "sh", "Sârbo-croată", "hbs", "serbo-croatian", "sarbo-croata" },
            new[] { "bs", "Bosniacă", "bos", "bosnian", "bosniaca" },
            new[] { "sl", "Slovenă", "slv", "slovenian", "slovene", "slovena", "slovenscina" },
            new[] { "mk", "Macedoneană", "mac", "mkd", "macedonian", "macedoneana" },
            new[] { "sq", "Albaneză", "alb", "sqi", "albanian", "albaneza", "shqip" },
            new[] { "be", "Belarusă", "bel", "belarusian", "byelorussian", "belarusa" },
            new[] { "lt", "Lituaniană", "lit", "lithuanian", "lituaniana", "lietuviu" },
            new[] { "lv", "Letonă", "lav", "latvian", "letona", "latviesu" },
            new[] { "et", "Estonă", "est", "estonian", "estona", "eesti" },
            new[] { "is", "Islandeză", "ice", "isl", "icelandic", "islandeza", "islenska" },
            new[] { "ga", "Irlandeză", "gle", "irish", "irlandeza", "gaeilge" },
            new[] { "cy", "Galeză", "wel", "cym", "welsh", "galeza", "cymraeg" },
            new[] { "ca", "Catalană", "cat", "catalan", "catalana" },
            new[] { "eu", "Bască", "baq", "eus", "basque", "basca", "euskara" },
            new[] { "gl", "Galiciană", "glg", "galician", "galiciana", "galego" },
            new[] { "eo", "Esperanto", "epo", "esperanto" },
            new[] { "ja", "Japoneză", "jpn", "japanese", "japoneza", "日本語" },
            new[] { "zh", "Chineză", "chi", "zho", "chinese", "chineza", "mandarin", "中文" },
            new[] { "ko", "Coreeană", "kor", "korean", "coreeana", "한국어" },
            new[] { "ar", "Arabă", "ara", "arabic", "araba", "العربية" },
            new[] { "he", "Ebraică", "heb", "iw", "hebrew", "ebraica", "עברית" },
            new[] { "yi", "Idiș", "yid", "yiddish", "idis" },
            new[] { "fa", "Persană", "per", "fas", "persian", "farsi", "persana" },
            new[] { "hi", "Hindi", "hin", "hindi" },
            new[] { "sa", "Sanscrită", "san", "sanskrit", "sanscrita" },
            new[] { "hy", "Armeană", "arm", "hye", "armenian", "armeana" },
            new[] { "ka", "Georgiană", "geo", "kat", "georgian", "georgiana" },
            new[] { "az", "Azeră", "aze", "azerbaijani", "azera" },
            new[] { "kk", "Kazahă", "kaz", "kazakh", "kazaha" },
            new[] { "id", "Indoneziană", "ind", "indonesian", "indoneziana", "bahasa indonesia" },
            new[] { "ms", "Malaeză", "may", "msa", "malay", "malaeza" },
            new[] { "vi", "Vietnameză", "vie", "vietnamese", "vietnameza" },
            new[] { "th", "Thailandeză", "tha", "thai", "thailandeza" },
            new[] { "bn", "Bengaleză", "ben", "bengali", "bengaleza" },
            new[] { "ur", "Urdu", "urd", "urdu" },
            new[] { "ta", "Tamilă", "tam", "tamil", "tamila" },
            new[] { "af", "Afrikaans", "afr", "afrikaans" },
            new[] { "sw", "Swahili", "swa", "swahili" },
            new[] { "cu", "Slavonă", "chu", "church slavic", "church slavonic", "old church slavonic", "slavona" },
            new[] { "mul", "Mai multe limbi", "multiple languages", "multilingual", "multilingv", "polyglot" },
        };

        // valori care nu spun nimic despre limbă („und” = nedeterminată, „zxx” = fără conținut lingvistic)
        static readonly HashSet<string> Unknown = new HashSet<string> { "und", "zxx", "unknown", "undetermined", "n/a", "na", "none", "null", "-", "?", "nedeterminata", "modern", "ancient", "old", "middle" };

        static Dictionary<string, string[]> index;

        static Dictionary<string, string[]> Index
        {
            get
            {
                if (index != null) return index;
                var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
                foreach (var row in Table)
                {
                    if (!d.ContainsKey(row[0])) d[row[0]] = row;
                    for (int i = 1; i < row.Length; i++) { string k = StoreSearch.Fold(row[i]); if (!d.ContainsKey(k)) d[k] = row; }
                }
                return index = d;
            }
        }

        static string[] Lookup(string part)
        {
            string t = StoreSearch.Fold(part).Trim().Trim('.', '"', '\'', '[', ']');
            if (t.Length == 0 || Unknown.Contains(t)) return null;
            string[] row;
            if (Index.TryGetValue(t, out row)) return row;
            // „en-US”, „pt_BR”, „zh-Hant”
            var m = Regex.Match(t, @"^([a-z]{2,3})[-_][a-z0-9]{2,8}$");
            if (m.Success && Index.TryGetValue(m.Groups[1].Value, out row)) return row;
            // „Spanish language”, „limba română”, „in italiano”
            string w = Regex.Replace(t, @"^(?:limba|in|en|the)\s+|\s+(?:language|lang|sprache|langue)$", "");
            if (w != t && Index.TryGetValue(w, out row)) return row;
            return null;
        }

        static IEnumerable<string> Parts(string raw)
        {
            // „Greek, Modern (1453-)”, „Spanish; Castilian”, „fre, eng”, „en|ro”, „ita / lat”
            string s = Regex.Replace(raw ?? "", @"\([^)]*\)|\[[^\]]*\]", " ");
            return Regex.Split(s, @"\s*(?:[,;/|+&]|\band\b|\bși\b|\bsi\b)\s*").Select(p => p.Trim()).Where(p => p.Length > 0);
        }

        /// <summary>Codurile ISO 639-1 ale limbilor dintr-un text de catalog („ita”, „Spanish”, „fre, eng”, „en-US”, „română”).</summary>
        public static List<string> Codes(string raw)
        {
            var list = new List<string>();
            foreach (var p in Parts(raw))
            {
                var row = Lookup(p);
                if (row != null && !list.Contains(row[0])) list.Add(row[0]);
            }
            return list;
        }

        /// <summary>Numele în română al limbii cu codul dat („it” → „Italiană”), sau null.</summary>
        public static string Name(string code)
        {
            var row = Lookup(code ?? "");
            return row != null ? row[1] : null;
        }

        /// <summary>
        /// Limba (limbile) scrisă complet, în română: „spa” → „Spaniolă”, „ita” → „Italiană”, „Italian” → „Italiană”,
        /// „fre, eng” → „Franceză, Engleză”. O valoare necunoscută rămâne cum e (cu majusculă); „und” devine gol.
        /// </summary>
        public static string Display(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var names = new List<string>();
            foreach (var p in Parts(raw))
            {
                var row = Lookup(p);
                string n;
                if (row != null) n = row[1];
                else
                {
                    string f = StoreSearch.Fold(p).Trim();
                    if (f.Length == 0 || Unknown.Contains(f)) continue;
                    n = p.Length <= 3 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p.Substring(1);
                }
                if (!names.Contains(n)) names.Add(n);
            }
            return string.Join(", ", names);
        }

        /// <summary>Limba unei cărți pentru afișare: cea declarată de sursă sau, lipsind, ghicită din titlu (marcată așa).</summary>
        public static string DisplayFor(string declared, string title, bool mark)
        {
            string d = Display(declared);
            if (d.Length > 0) return d;
            string g = TopicFilter.Guess(title);
            if (g == null) return "";
            string n = Name(g) ?? g;
            return mark ? n + " (după titlu)" : n;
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
