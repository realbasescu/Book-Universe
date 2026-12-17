using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>O limbă în care se poate traduce o căutare.</summary>
    public class Lang
    {
        public string Code, Name, Region, Download, Iso3;
        public Lang(string code, string name, string iso3, string region, string download)
        { Code = code; Name = name; Iso3 = iso3; Region = region; Download = download; }

        /// <summary>Limbile de circulație (în ordinea din meniu). Download = cuvântul folosit pe site-urile din acea limbă.</summary>
        public static readonly Lang[] All =
        {
            new Lang("ro", "Română", "rum", "ro-ro", "descarca"),
            new Lang("en", "Engleză", "eng", "us-en", "download"),
            new Lang("de", "Germană", "ger", "de-de", "herunterladen"),
            new Lang("fr", "Franceză", "fre", "fr-fr", "télécharger"),
            new Lang("it", "Italiană", "ita", "it-it", "scaricare"),
            new Lang("es", "Spaniolă", "spa", "es-es", "descargar"),
            new Lang("pt", "Portugheză", "por", "pt-pt", "baixar"),
            new Lang("ru", "Rusă", "rus", "ru-ru", "скачать"),
            new Lang("pl", "Polonă", "pol", "pl-pl", "pobierz"),
            new Lang("hu", "Maghiară", "hun", "hu-hu", "letöltés"),
            new Lang("nl", "Olandeză", "dut", "nl-nl", "downloaden"),
            new Lang("cs", "Cehă", "cze", "cz-cs", "stáhnout"),
            new Lang("uk", "Ucraineană", "ukr", "ua-uk", "завантажити"),
            new Lang("el", "Greacă", "gre", "gr-el", "κατέβασμα"),
            new Lang("tr", "Turcă", "tur", "tr-tr", "indir"),
            new Lang("sv", "Suedeză", "swe", "se-sv", "ladda ner"),
            new Lang("la", "Latină", "lat", "", "pdf"),
        };

        public static Lang Find(string code)
        {
            return All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Filtrul rezultatelor tematice: limba (cea declarată de catalog sau, lipsind, ghicită din titlu) trebuie să fie
    /// una dintre limbile alese, iar titlul trebuie să conțină cuvintele temei (măcar jumătate) în una dintre formulări.
    /// </summary>
    public static class TopicFilter
    {
        static readonly Dictionary<string, string[]> Stop = new Dictionary<string, string[]>
        {
            { "ro", new[] { "si", "in", "de", "la", "cu", "pe", "din", "pentru", "a", "al", "ale", "ai", "o", "un", "una", "unei", "unui", "despre", "sau", "ca", "care", "ce", "este", "sunt", "lui", "lor", "intre", "prin", "spre", "fara", "asupra", "dupa", "catre", "le", "isi", "se" } },
            { "en", new[] { "the", "of", "and", "in", "on", "for", "to", "a", "an", "with", "by", "from", "about", "at", "as", "is", "are", "into", "its", "their", "how", "what", "why", "or" } },
            { "de", new[] { "der", "die", "das", "und", "in", "im", "von", "zu", "zur", "zum", "mit", "fur", "auf", "den", "dem", "des", "ein", "eine", "einer", "uber", "oder" } },
            { "fr", new[] { "le", "la", "les", "de", "des", "du", "et", "en", "un", "une", "pour", "dans", "sur", "par", "avec", "au", "aux", "l", "d", "ou" } },
            { "es", new[] { "el", "la", "los", "las", "de", "del", "y", "en", "un", "una", "para", "por", "con", "sobre", "o" } },
            { "it", new[] { "il", "lo", "la", "i", "gli", "le", "di", "del", "della", "e", "in", "un", "una", "per", "con", "su", "da", "o" } },
            { "pt", new[] { "o", "a", "os", "as", "de", "do", "da", "dos", "das", "e", "em", "um", "uma", "para", "por", "com", "sobre" } },
        };

        // cuvinte care apar aproape numai într-o limbă (pentru titlurile fără limbă declarată)
        static readonly Dictionary<string, string[]> Marks = new Dictionary<string, string[]>
        {
            { "ro", new[] { "si", "din", "pentru", "despre", "unei", "unui", "lui", "catre", "asupra", "intre", "sau", "este", "sunt" } },
            { "en", new[] { "the", "of", "and", "for", "with", "from", "how", "what", "why", "is", "are", "its", "their", "an" } },
            { "fr", new[] { "le", "les", "des", "du", "et", "une", "pour", "dans", "sur", "avec", "aux", "nous", "vous", "est", "qui", "que", "au", "comment", "pourquoi", "quand", "sommes", "sont", "etre", "notre", "nos", "leur", "leurs", "ces", "cette", "pas", "ou", "malgre", "chez", "selon", "entre", "sans", "tout", "tous" } },
            { "de", new[] { "der", "die", "das", "und", "fur", "mit", "von", "zur", "zum", "uber", "ein", "eine", "im", "ist", "wie" } },
            { "es", new[] { "el", "los", "las", "del", "y", "para", "por", "como", "una", "sobre" } },
            { "it", new[] { "il", "della", "delle", "degli", "gli", "per", "nel", "nella", "di", "dei" } },
            { "pt", new[] { "do", "da", "dos", "das", "em", "com", "uma", "pelo", "pela", "nao", "ao", "aos" } },
        };

        /// <summary>Codul limbii („en”, „fr”…) din ce scrie catalogul: „eng”, „French”, „fre, eng”, „en-US”.</summary>
        public static List<string> Codes(string raw)
        {
            // „mul” (mai multe limbi) nu decide nimic: rămâne titlul
            return Languages.Codes(raw).Where(c => c != "mul").ToList();
        }

        static string[] Words(string s) { return Regex.Split(StoreSearch.Fold(s ?? ""), @"[^a-z0-9]+").Where(w => w.Length > 0).ToArray(); }

        static readonly Regex RoEnding = new Regex(@"(?:ului|ilor|elor|iunea|iunii|tatea|tatii|urile|urilor|ismul)$");

        /// <summary>Limba unui titlu, din cuvintele și literele lui; null când nu e clar.</summary>
        public static string Guess(string title) { return Guess(title, null); }

        /// <param name="ignore">Cuvintele temei („nous”), care nu spun nimic despre limba titlului.</param>
        public static string Guess(string title, ICollection<string> ignore)
        {
            string t = title ?? "";
            // ce e între paranteze e adesea traducerea titlului („Sobre los fundamentos… (On the Foundations…)”)
            string bare = Regex.Replace(t, @"\([^)]*\)|\[[^\]]*\]", " ");
            if (Regex.IsMatch(bare, @"\p{L}{3}")) t = bare;
            if (Regex.IsMatch(t, "[ășşțţĂȘŞȚŢ]")) return "ro";   // â și î apar și în franceză
            if (Regex.IsMatch(t, "[äöüßÄÖÜ]")) return "de";
            if (Regex.IsMatch(t, "[ñ¿¡]")) return "es";
            if (Regex.IsMatch(t, "[ãõÃÕ]")) return "pt";
            if (Regex.IsMatch(t, "[èêœÈÊŒëïÿ]")) return "fr";
            var words = Words(t.Replace("’", "'").Replace("'", " ")).Where(w => ignore == null || !ignore.Contains(w)).ToArray();
            var score = Marks.ToDictionary(kv => kv.Key, kv => words.Count(w => kv.Value.Contains(w)));
            // é/à/ô… nu apar în română și engleză: un vot pentru limbile care le folosesc
            if (Regex.IsMatch(t, "[éÉàÀôÔûÛù]")) { score["fr"] += 1; if (Regex.IsMatch(t, "[éÉ]")) { score["es"] += 1; } }
            if (Regex.IsMatch(t, "[çÇ]")) { score["fr"] += 1; score["pt"] += 1; }
            if (Regex.IsMatch(t, "[íóúáÍÓÚÁ]")) { score["es"] += 1; score["pt"] += 1; }
            if (Regex.IsMatch(t, "[ìòÌÒ]")) score["it"] += 1;
            // titlurile românești scrise fără diacritice („Ascensiunea si posteritatea”): terminațiile articolului hotărât
            score["ro"] += words.Count(w => w.Length >= 7 && RoEnding.IsMatch(w));
            var best = score.OrderByDescending(kv => kv.Value).ToList();
            if (best[0].Value >= 1 && best[0].Value > best[1].Value && (best[0].Value >= 2 || words.Length <= 6)) return best[0].Key;
            return null;
        }

        /// <summary>Cartea (sau articolul) e într-una din limbile alese? Necunoscut = da.</summary>
        public static bool LangOk(string declared, string title, IList<string> langs) { return LangOk(declared, title, langs, null); }

        public static bool LangOk(string declared, string title, IList<string> langs, ICollection<string> ignore)
        {
            if (langs == null || langs.Count == 0) return true;
            var codes = Codes(declared);
            string g = Guess(title, ignore);
            // o revistă cu mai multe limbi („EN, FR”): decide limba titlului, dacă e una dintre ele
            if (codes.Count > 1 && g != null && codes.Contains(g)) return langs.Contains(g);
            if (codes.Count > 0) return codes.Any(langs.Contains);
            if (g != null) return langs.Contains(g);
            return !ForeignLetters(title, langs);
        }

        /// <summary>Cuvintele temei dintr-o formulare (fără cuvintele de legătură ale limbii ei).</summary>
        public static List<string> Terms(TopicQuery v)
        {
            string[] stop;
            var all = Stop.Values.SelectMany(x => x).ToArray();
            if (!Stop.TryGetValue(v.Lang ?? "", out stop)) stop = all;
            return Words(v.Text).Where(w => w.Length >= 2 && !stop.Contains(w)).Distinct().ToList();
        }

        // cuvântul apare ca început de cuvânt („neurostiint” se potrivește cu „neurostiintelor”)
        static bool Has(string[] words, string term)
        {
            string stem = term.Length >= 7 ? term.Substring(0, Math.Max(5, term.Length - 3)) : term;
            return words.Any(w => term.Length >= 5 ? w.StartsWith(stem) : w == term);
        }

        /// <summary>Partea din cuvintele temei care apare în titlu (cea mai bună dintre formulări).</summary>
        public static double Score(string title, List<List<string>> variants)
        {
            return Score(title, variants, false);
        }

        /// <param name="weighted">Cuvintele lungi (specifice: „neuroștiințe”) cântăresc mai mult decât cele scurte („nous”).</param>
        public static double Score(string title, List<List<string>> variants, bool weighted)
        {
            var words = Words(title);
            double best = 0;
            foreach (var terms in variants)
            {
                if (terms.Count == 0) continue;
                double s = weighted ? terms.Where(t => Has(words, t)).Sum(t => (double)t.Length) / terms.Sum(t => (double)t.Length)
                                    : terms.Count(t => Has(words, t)) / (double)terms.Count;
                if (s > best) best = s;
            }
            return best;
        }

        // literele cu diacritice ale fiecărei limbi; o literă care nu e a niciuneia dintre limbile alese arată altă limbă
        static readonly Dictionary<string, string> Letters = new Dictionary<string, string>
        {
            { "ro", "ăâîșşțţ" }, { "en", "" }, { "fr", "éèêëàâùûüôîïçœæÿ" }, { "es", "áéíóúñü" }, { "pt", "áâãàéêíóôõúç" },
            { "it", "àèéìíòóùú" }, { "de", "äöüß" }, { "hu", "áéíóöőúüű" }, { "pl", "ąćęłńóśźż" }, { "cs", "áčďéěíňóřšťúůýž" },
            { "nl", "éëïöü" }, { "sv", "åäö" }, { "tr", "çğıöşü" }, { "la", "" }, { "ru", "" }, { "uk", "" }, { "el", "" },
        };

        static bool ForeignLetters(string title, IList<string> langs)
        {
            string allowed = string.Concat(langs.Select(l => { string v; return Letters.TryGetValue(l, out v) ? v : ""; }));
            foreach (char ch in (title ?? "").ToLowerInvariant())
            {
                if (ch < 0xC0 || !char.IsLetter(ch)) continue;
                if (ch >= 0x370) return !langs.Any(l => l == "ru" || l == "uk" || l == "el");   // chirilică, greacă
                if (allowed.IndexOf(ch) < 0) return true;
            }
            return false;
        }

        /// <summary>Toate cuvintele temei la o temă de unul sau două cuvinte, două treimi la 3–4 cuvinte, jumătate la mai multe.</summary>
        public static bool Relevant(double score, List<List<string>> variants)
        {
            int n = variants.Where(v => v.Count > 0).Select(v => v.Count).DefaultIfEmpty(1).Min();
            return n <= 2 ? score >= 0.99 : n <= 4 ? score >= 0.66 : score >= 0.5 - 1e-9;
        }

        /// <summary>Articolele: la temă, doar cele pe temă; la titlu și autor, doar filtrul de limbă.</summary>
        public static List<Article> Apply(List<Article> list, List<TopicQuery> variants, IList<string> langs, bool topic)
        {
            var terms = variants.Select(Terms).ToList();
            var ignore = new HashSet<string>(terms.SelectMany(x => x));
            return list.Select((a, i) => new { a, i, s = topic ? Score(a.Title + " " + a.Abstract, terms) : 1 })
                       .Where(x => (!topic || Relevant(x.s, terms)) && LangOk(x.a.Language, x.a.Title, langs, ignore))
                       .OrderByDescending(x => x.s >= 0.99 ? 1 : 0).ThenBy(x => x.i).Select(x => x.a).ToList();
        }

        /// <summary>Păstrează doar cărțile pe temă și în limbile alese; cele care conțin toate cuvintele temei vin primele.</summary>
        public static List<Book> Apply(List<Book> books, List<TopicQuery> variants, IList<string> langs)
        {
            bool partial;
            return Apply(books, variants, langs, out partial);
        }

        /// <param name="partial">Nicio carte n-a avut toate cuvintele temei: lista are cărțile cu o parte din ele (măcar jumătate).</param>
        public static List<Book> Apply(List<Book> books, List<TopicQuery> variants, IList<string> langs, out bool partial)
        {
            var terms = variants.Select(Terms).ToList();
            var ignore = new HashSet<string>(terms.SelectMany(x => x));
            var scored = books.Select((b, i) => new { b, i, s = Score(b.Title, terms), w = Score(b.Title, terms, true) })
                              .Where(x => LangOk(x.b.Language, x.b.Title, langs, ignore)).ToList();
            var strict = scored.Where(x => Relevant(x.s, terms)).ToList();
            partial = strict.Count == 0;
            // nicio carte cu toată tema: cele cu partea ei cea mai specifică (cuvintele lungi), nu cu un cuvânt scurt și comun
            if (partial) strict = scored.Where(x => x.w >= 0.6).ToList();
            return strict.OrderByDescending(x => x.w).ThenBy(x => x.i).Select(x => x.b).ToList();
        }
    }

    /// <summary>O formulare a căutării într-o limbă.</summary>
    public class TopicQuery
    {
        public string Lang, Text;
        public bool Original;   // textul scris de utilizator, netradus
        public override string ToString() { return Lang + ": " + Text; }
    }

    /// <summary>Traducere automată rapidă (Google Translate, cu MyMemory ca rezervă), cu memorie în sesiune.</summary>
    public static class Translator
    {
        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        static readonly Dictionary<string, string> detected = new Dictionary<string, string>();

        /// <summary>Traduce textul în limba cerută; null dacă nu se poate. Limba sursei se detectează.</summary>
        public static async Task<string> To(string text, string target, CancellationToken ct)
        {
            string key = target + "|" + text;
            lock (cache) { string c; if (cache.TryGetValue(key, out c)) return c; }
            string result = null;
            try
            {
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + target + "&dt=t&q=" + Uri.EscapeDataString(text);
                var r = await Api.Get(url, ct, 8, false).ConfigureAwait(false);
                if (r.Ok)
                {
                    var root = Api.Json(r.Body) as object[];
                    if (root != null && root.Length > 0 && root[0] is object[])
                    {
                        var sb = new StringBuilder();
                        foreach (var seg in (object[])root[0])
                        {
                            var a = seg as object[];
                            if (a != null && a.Length > 0 && a[0] != null) sb.Append(Convert.ToString(a[0], CultureInfo.InvariantCulture));
                        }
                        result = sb.ToString().Trim();
                        if (root.Length > 2 && root[2] is string) lock (detected) detected[text] = (string)root[2];
                    }
                }
            }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
            catch { }
            if (string.IsNullOrEmpty(result))
            {
                try
                {
                    string src = SourceLang(text) ?? "ro";
                    if (src == target) return text;
                    var r = await Api.Get("https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text) + "&langpair=" + src + "|" + target, ct, 8, false).ConfigureAwait(false);
                    var d = Api.Json(r.Body) as Dictionary<string, object>;
                    string t = J.Str(J.Obj(d, "responseData"), "translatedText");
                    if (t.Length > 0 && !t.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)) result = System.Net.WebUtility.HtmlDecode(t);
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
            }
            if (!string.IsNullOrEmpty(result)) lock (cache) cache[key] = result;
            return string.IsNullOrEmpty(result) ? null : result;
        }

        /// <summary>Traduce în engleză un lot de titluri (în grupuri de până la 20, cu memorare în sesiune). Întoarce titlu → (traducere, limbă detectată).</summary>
        public static async Task<Dictionary<string, KeyValuePair<string, string>>> BatchToEn(IList<string> texts, CancellationToken ct)
        {
            var res = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
            var todo = new List<string>();
            foreach (var raw in texts ?? new string[0])
            {
                string t = (raw ?? "").Trim();
                if (t.Length == 0 || res.ContainsKey(t)) continue;
                string cached, lang;
                lock (cache) cache.TryGetValue("en|" + t, out cached);
                lock (detected) detected.TryGetValue(t, out lang);
                if (!string.IsNullOrEmpty(cached)) { res[t] = new KeyValuePair<string, string>(cached, lang ?? ""); continue; }
                res[t] = new KeyValuePair<string, string>(t, lang ?? "");
                todo.Add(t);
            }
            if (todo.Count == 0) return res;

            // grupăm câte cel mult 20 de titluri (și sub 1400 de caractere), separate prin linie nouă
            var batches = new List<List<string>>();
            var cur = new List<string>();
            int curLen = 0;
            foreach (var t in todo)
            {
                string clean = t.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (cur.Count >= 20 || (cur.Count > 0 && curLen + clean.Length + 1 > 1400))
                {
                    batches.Add(cur);
                    cur = new List<string>();
                    curLen = 0;
                }
                cur.Add(t);
                curLen += clean.Length + 1;
            }
            if (cur.Count > 0) batches.Add(cur);

            var fallback = new List<string>();
            using (var gate = new SemaphoreSlim(4))
            {
                var tasks = batches.Select(async b =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        string joined = string.Join("\n", b.Select(x => x.Replace('\r', ' ').Replace('\n', ' ').Trim()));
                        string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=en&dt=t&q=" + Uri.EscapeDataString(joined);
                        var r = await Api.Get(url, ct, 8, false).ConfigureAwait(false);
                        if (r.Ok)
                        {
                            var root = Api.Json(r.Body) as object[];
                            if (root != null && root.Length > 0 && root[0] is object[])
                            {
                                var sb = new StringBuilder();
                                foreach (var seg in (object[])root[0])
                                {
                                    var a = seg as object[];
                                    if (a != null && a.Length > 0 && a[0] != null) sb.Append(Convert.ToString(a[0], CultureInfo.InvariantCulture));
                                }
                                string[] lines = sb.ToString().Split(new[] { '\n' }, StringSplitOptions.None);
                                string batchLang = root.Length > 2 && root[2] is string ? (string)root[2] : "";
                                if (lines.Length == b.Count)
                                {
                                    for (int i = 0; i < b.Count; i++)
                                    {
                                        string orig = b[i];
                                        string tr = lines[i].Trim();
                                        if (tr.Length == 0) tr = orig;
                                        string g = TopicFilter.Guess(orig) ?? (b.Count == 1 ? batchLang : "");
                                        lock (cache) cache["en|" + orig] = tr;
                                        if (!string.IsNullOrEmpty(g)) lock (detected) detected[orig] = g;
                                        lock (res) res[orig] = new KeyValuePair<string, string>(tr, g);
                                    }
                                    return;
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                    finally { gate.Release(); }
                    lock (fallback) fallback.AddRange(b);
                }).ToList();
                try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { }
            }

            if (fallback.Count > 0)
            {
                using (var gate = new SemaphoreSlim(6))
                {
                    var tasks = fallback.Select(async orig =>
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            string tr = await To(orig, "en", ct).ConfigureAwait(false);
                            string lang = SourceLang(orig) ?? TopicFilter.Guess(orig) ?? "";
                            if (!string.IsNullOrEmpty(tr)) lock (res) res[orig] = new KeyValuePair<string, string>(tr, lang);
                        }
                        catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                        catch { }
                        finally { gate.Release(); }
                    }).ToList();
                    try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { }
                }
            }
            return res;
        }

        /// <summary>Limba textului, dacă a fost detectată la o traducere anterioară.</summary>
        public static string SourceLang(string text)
        {
            lock (detected) { string l; return detected.TryGetValue(text, out l) ? l : null; }
        }

        /// <summary>
        /// Formulările căutării în toate limbile alese: textul original (în limba lui) plus traducerile.
        /// Traducerile care ies identice cu originalul (nume proprii) nu se repetă.
        /// </summary>
        public static async Task<List<TopicQuery>> Expand(string text, IList<string> langs, CancellationToken ct)
        {
            var list = new List<TopicQuery>();
            var tasks = langs.Distinct().Select(l => new KeyValuePair<string, Task<string>>(l, To(text, l, ct))).ToList();
            try { await Task.WhenAll(tasks.Select(t => t.Value)).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { }
            string src = SourceLang(text) ?? "";
            // textul scris de utilizator se caută în limba lui doar dacă e una dintre cele alese (altfel, de ex. „nous în
            // neuroștiințe” recunoscut drept franceză, ar aduce cărți franțuzești); de obicei e româna
            string own = langs.Contains(src) ? src : langs.Contains("ro") ? "ro" : langs.FirstOrDefault() ?? "ro";
            list.Add(new TopicQuery { Lang = own, Text = text, Original = true });
            foreach (var t in tasks)
            {
                if (t.Value.Status != TaskStatus.RanToCompletion || t.Value.Result == null) continue;
                string tr = t.Value.Result;
                if (list.Any(x => string.Equals(StoreSearch.Fold(x.Text), StoreSearch.Fold(tr), StringComparison.Ordinal))) continue;
                list.Add(new TopicQuery { Lang = t.Key, Text = tr });
            }
            return list;
        }
    }

    /// <summary>Cereri către API-uri publice (cu User-Agent de aplicație: Wikimedia și Crossref îl cer).</summary>
    public static class Api
    {
        static readonly HttpClient app = Make(true), browser = Make(false);

        static HttpClient Make(bool appUa)
        {
            var h = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate };
            var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(60) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", appUa
                ? "BookDownloader/" + Updater.CurrentVersion.ToString(3) + " (" + Updater.ReleasesPage.Replace("/releases", "") + ")"
                : Http.UserAgent);
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, application/atom+xml, text/xml, */*;q=0.8");
            return c;
        }

        public static async Task<HttpResult> Get(string url, CancellationToken ct, int seconds, bool appUa)
        {
            var r = new HttpResult();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    using (var resp = await (appUa ? app : browser).GetAsync(url, cts.Token).ConfigureAwait(false))
                    {
                        r.Status = (int)resp.StatusCode;
                        r.FinalUrl = resp.RequestMessage.RequestUri.ToString();
                        r.Body = Encoding.UTF8.GetString(await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; r.Error = "timp expirat"; }
                catch (Exception ex) { r.Error = Http.Inner(ex).Message; }
            }
            return r;
        }

        public static object Json(string body)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(body ?? "");
        }

        /// <summary>Cere JSON; aruncă o excepție cu un mesaj scurt la eroare (sursa apare la „erori”).</summary>
        public static async Task<Dictionary<string, object>> GetJson(string url, CancellationToken ct, int seconds, bool appUa, string name)
        {
            var r = await Get(url, ct, seconds, appUa).ConfigureAwait(false);
            // Google Books nu mai dă nimic fără cheie (cota zilnică fără cheie e 0, nu doar consumată)
            if (r.Status == 429 && name == "Google Books" && Regex.IsMatch(r.Body ?? "", @"""quota_limit_value""\s*:\s*""0"""))
                throw new Exception("Google Books: serviciul cere acum o cheie API gratuită (Setări → chei API)");
            if (r.Status == 429) throw new Exception(name + (name == "OpenAlex" || name == "Google Books" ? ": limita zilnică de cereri fără cheie e atinsă (Setări → chei API)" : ": prea multe cereri; încearcă din nou peste un minut"));
            if (!r.Ok) throw new Exception(name + ": " + (r.Error ?? "HTTP " + r.Status));
            var d = Json(r.Body) as Dictionary<string, object>;
            if (d == null) throw new Exception(name + ": răspuns neașteptat");
            return d;
        }
    }

    /// <summary>Utilitare pentru JSON (JavaScriptSerializer).</summary>
    public static class J
    {
        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            var arr = v as object[];
            if (arr != null) return string.Join(" ", arr.Where(x => x != null && !(x is Dictionary<string, object>)).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)));
            if (v is Dictionary<string, object>) return "";
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        public static IEnumerable<object> Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return new object[0];
            var arr = v as object[];
            if (arr != null) return arr;
            var al = v as ArrayList;
            if (al != null) return al.Cast<object>();
            return new[] { v };
        }

        public static IEnumerable<Dictionary<string, object>> Objs(Dictionary<string, object> d, string key)
        {
            return Arr(d, key).OfType<Dictionary<string, object>>();
        }

        public static IEnumerable<string> Strs(Dictionary<string, object> d, string key)
        {
            return Arr(d, key).Where(x => x != null && !(x is Dictionary<string, object>)).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Un articol găsit la căutare.</summary>
    public class Article
    {
        public string Doi = "", Title = "", Venue = "", Language = "", Source = "", OaUrl, PageUrl, Note = "", Abstract = "", Publisher = "", DocType = "";
        public List<string> Authors = new List<string>();
        public int? Year;
        public int Citations = -1;
        public int Rank;
        public bool Verified;      // PDF verificat (căutarea avansată sau verificarea din fundal)
        public string Check;       // starea verificării din fundal („verific PDF…”)
        public string AuthorsText { get { return Authors.Count > 3 ? string.Join(", ", Authors.Take(3)) + " et al." : string.Join(", ", Authors); } }
        public string Key { get { return Doi.Length > 0 ? "doi:" + Doi.ToLowerInvariant() : "t:" + Discovery.Norm(Title); } }
    }

    /// <summary>
    /// Căutarea tematică și bibliotecile digitale: cataloage care știu ce cărți există pe o temă (Crossref,
    /// Google Books, Open Library, archive.org), biblioteci cu fișiere libere (Gutenberg, Wikisource) și
    /// indexuri de articole (Crossref, CORE, DOAJ, OpenAlex).
    /// </summary>
    public static class Discovery
    {
        public static string GoogleBooksKey = "", OpenAlexKey = "";

        public static string Norm(string s)
        {
            s = StoreSearch.Fold(s ?? "");
            s = Regex.Replace(s, @"\(.*?\)|\[.*?\]", " ");
            s = Regex.Replace(s, @"[^a-z0-9 ]", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static int? Year(string s)
        {
            var m = Regex.Match(s ?? "", @"\b(1[4-9]\d\d|20\d\d)\b");
            return m.Success ? int.Parse(m.Value) : (int?)null;
        }

        static string Clean(string s) { return Regex.Replace(Html.Text(s ?? ""), @"\s+", " ").Trim(); }

        // ------------------------------------------------------------------ cărți: cataloage
        // ------------------------------------------------------------------ Crossref: o cerere pe rând
        // Fără cont, Crossref primește o singură cerere odată și cel mult una pe secundă (antetele x-concurrency-limit: 1,
        // x-rate-limit-limit: 1). Căutarea tematică întreabă în mai multe limbi deodată, așa că cererile stau la rând aici;
        // un răspuns 429 („prea multe cereri”) se reîncearcă după pauza cerută. Ce nu încape în timpul dat merge la rezervă (OpenAlex).
        static readonly SemaphoreSlim crossrefGate = new SemaphoreSlim(1);
        static DateTime crossrefNext = DateTime.MinValue;

        /// <summary>O cerere către api.crossref.org, la rând cu celelalte. maxWait: cât poate sta la coadă cu totul.</summary>
        public static async Task<HttpResult> CrossrefGet(string url, CancellationToken ct, TimeSpan maxWait)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            HttpResult r = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var left = maxWait - sw.Elapsed;
                if (left <= TimeSpan.Zero || !await crossrefGate.WaitAsync(left, ct).ConfigureAwait(false))
                    return new HttpResult { Status = 429, Error = "prea multe cereri la rând (Crossref răspunde la una pe secundă)" };
                try
                {
                    var wait = crossrefNext - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
                    r = await Api.Get(url, ct, 20, true).ConfigureAwait(false);
                    crossrefNext = DateTime.UtcNow.AddMilliseconds(r.Status == 429 ? 2500 : 1050);
                }
                finally { crossrefGate.Release(); }
                if (r.Status != 429 && !(r.Status >= 500 && attempt == 0)) return r;
            }
            return r;
        }

        static async Task<Dictionary<string, object>> CrossrefJson(string url, CancellationToken ct, TimeSpan maxWait)
        {
            var r = await CrossrefGet(url, ct, maxWait).ConfigureAwait(false);
            if (r.Status == 429) throw new Exception("Crossref: " + (r.Error ?? "prea multe cereri; încearcă din nou peste un minut"));
            if (!r.Ok) throw new Exception("Crossref: " + (r.Error ?? "HTTP " + r.Status));
            var d = Api.Json(r.Body) as Dictionary<string, object>;
            if (d == null) throw new Exception("Crossref: răspuns neașteptat");
            return d;
        }

        /// <summary>Spune dacă ultima căutare a folosit rezerva OpenAlex în locul Crossref (pentru bara de stare).</summary>
        public static volatile bool CrossrefFellBack;

        /// <summary>
        /// Cărți academice (Crossref: cărți, monografii, volume colective) pe o temă. Când Crossref nu răspunde
        /// (limita de cereri, server căzut), aceleași cărți se caută în OpenAlex, care preia datele Crossref.
        /// </summary>
        public static async Task<List<Book>> CrossrefBooks(string q, int rows, CancellationToken ct)
        {
            Exception first;
            try { return await CrossrefBooksOnly(q, rows, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; first = new Exception("Crossref: timp expirat"); }
            catch (Exception ex) { first = ex; }
            try
            {
                var alt = await OpenAlexBooks(q, rows, ct).ConfigureAwait(false);
                CrossrefFellBack = true;
                return alt;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex2) { throw new Exception(first.Message + "; rezerva OpenAlex: " + Regex.Replace(ex2.Message, @"^OpenAlex:\s*", "")); }
        }

        /// <summary>Cărți academice din OpenAlex (rezerva pentru Crossref): cărți, monografii, volume, cu DOI și limbă.</summary>
        public static async Task<List<Book>> OpenAlexBooks(string q, int rows, CancellationToken ct)
        {
            string url = "https://api.openalex.org/works?per-page=" + Math.Min(50, rows) + "&search=" + Uri.EscapeDataString(q) +
                         "&filter=" + Uri.EscapeDataString("type:book") +
                         "&select=id,doi,display_name,publication_year,language,authorships,primary_location,ids" +
                         (OpenAlexKey.Length > 0 ? "&api_key=" + Uri.EscapeDataString(OpenAlexKey) : "");
            var root = await Api.GetJson(url, ct, 15, true, "OpenAlex").ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            foreach (var it in J.Objs(root, "results"))
            {
                string title = Clean(J.Str(it, "display_name"));
                if (title.Length == 0) continue;
                string doi = Regex.Replace(J.Str(it, "doi"), @"^https?://doi\.org/", "");
                var src = J.Obj(J.Obj(it, "primary_location"), "source");
                var b = new Book
                {
                    Id = doi.Length > 0 ? "doi:" + doi : "oa:" + J.Str(it, "id"), Title = title, Source = "Crossref", Note = "prin OpenAlex (rezerva pentru Crossref)",
                    Publisher = J.Str(src, "host_organization_name"), Language = J.Str(it, "language"),
                    Access = BookAccess.Catalog, InfoUrl = doi.Length > 0 ? "https://doi.org/" + doi : J.Str(it, "id"), Rank = rank++, FileType = "",
                    Year = Year(J.Str(it, "publication_year"))
                };
                foreach (var au in J.Objs(it, "authorships").Take(4)) b.Authors.Add(J.Str(J.Obj(au, "author"), "display_name"));
                books.Add(b);
            }
            return books;
        }

        static async Task<List<Book>> CrossrefBooksOnly(string q, int rows, CancellationToken ct)
        {
            string url = "https://api.crossref.org/works?query.bibliographic=" + Uri.EscapeDataString(q) + "&rows=" + rows +
                         "&filter=type:book,type:monograph,type:edited-book,type:reference-book";   // fără select: „language” nu se poate cere prin select, dar vine în înregistrarea întreagă
            var root = await CrossrefJson(url, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            foreach (var it in J.Objs(J.Obj(root, "message"), "items"))
            {
                string title = Clean(J.Strs(it, "title").FirstOrDefault());
                if (title.Length == 0) continue;
                string sub = Clean(J.Strs(it, "subtitle").FirstOrDefault());
                var b = new Book
                {
                    Id = "doi:" + J.Str(it, "DOI"), Title = sub.Length > 0 && !title.Contains(sub) ? title + ": " + sub : title,
                    Publisher = J.Str(it, "publisher"), Language = J.Str(it, "language"), Source = "Crossref",
                    Access = BookAccess.Catalog, InfoUrl = "https://doi.org/" + J.Str(it, "DOI"), Rank = rank++, FileType = ""
                };
                foreach (var a in J.Objs(it, "author").Concat(J.Objs(it, "editor")).Take(4))
                    b.Authors.Add((J.Str(a, "given") + " " + J.Str(a, "family")).Trim());
                var parts = J.Arr(J.Obj(it, "published"), "date-parts").FirstOrDefault() as object[];
                if (parts != null && parts.Length > 0) b.Year = Year(Convert.ToString(parts[0]));
                b.Isbn = J.Strs(it, "ISBN").FirstOrDefault() ?? "";
                books.Add(b);
            }
            return books;
        }

        /// <summary>Cărți de pe archive.org pe o temă (subiect, titlu, descriere): cele libere se descarcă, celelalte se împrumută.</summary>
        public static async Task<List<Book>> ArchiveTopic(string q, int rows, CancellationToken ct)
        {
            string t = Regex.Replace(q, @"[^\p{L}\p{N}\s'\-]", " ").Trim();
            if (t.Length == 0) return new List<Book>();
            string terms = "(" + t + ")";
            string lucene = "(subject:" + terms + " OR title:" + terms + " OR description:" + terms + ") AND mediatype:texts";
            string url = "https://archive.org/advancedsearch.php?q=" + Uri.EscapeDataString(lucene) +
                         "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=year&fl%5B%5D=language&fl%5B%5D=format&fl%5B%5D=publisher&fl%5B%5D=access-restricted-item" +
                         "&rows=" + rows + "&output=json";
            var root = await Api.GetJson(url, ct, 15, false, "archive.org").ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            foreach (var d in J.Objs(J.Obj(root, "response"), "docs"))
            {
                var formats = J.Strs(d, "format").ToList();
                string type = formats.Any(f => f == "Text PDF" || f == "PDF") ? "pdf" : formats.Contains("EPUB") ? "epub" : formats.Contains("DjVu") ? "djvu" : "";
                bool restricted = J.Str(d, "access-restricted-item") == "true";
                var b = new Book
                {
                    Id = "ia:" + J.Str(d, "identifier"), Title = Clean(J.Str(d, "title")), Source = Sources.ArchiveSource, Mirror = "archive.org",
                    Language = J.Str(d, "language"), Publisher = J.Str(d, "publisher"), FileType = restricted ? "" : type, Rank = rank++,
                    Access = restricted ? BookAccess.Borrow : type.Length > 0 ? BookAccess.File : BookAccess.Catalog,
                    InfoUrl = "https://archive.org/details/" + J.Str(d, "identifier")
                };
                foreach (var a in J.Strs(d, "creator").Take(3)) b.Authors.Add(Regex.Replace(a, @",?\s*\d{4}\s*-\s*(\d{4})?\.?\s*$", "").Trim());
                b.Year = Year(J.Str(d, "year"));
                if (b.Title.Length > 0) books.Add(b);
            }
            return books;
        }

        /// <summary>Google Books: relevanță foarte bună pe teme; cărțile din domeniul public au fișier.</summary>
        public static async Task<List<Book>> GoogleBooks(string q, string lang, int rows, CancellationToken ct)
        {
            string url = "https://www.googleapis.com/books/v1/volumes?q=" + Uri.EscapeDataString(q) + "&maxResults=" + Math.Min(40, rows) + "&printType=books" +
                         (string.IsNullOrEmpty(lang) ? "" : "&langRestrict=" + lang) + (GoogleBooksKey.Length > 0 ? "&key=" + Uri.EscapeDataString(GoogleBooksKey) : "");
            var root = await Api.GetJson(url, ct, 12, false, "Google Books").ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            foreach (var it in J.Objs(root, "items"))
            {
                var v = J.Obj(it, "volumeInfo");
                var acc = J.Obj(it, "accessInfo");
                string title = Clean(J.Str(v, "title"));
                if (title.Length == 0) continue;
                string sub = Clean(J.Str(v, "subtitle"));
                var b = new Book
                {
                    Id = "gb:" + J.Str(it, "id"), Title = sub.Length > 0 ? title + ": " + sub : title, Publisher = J.Str(v, "publisher"),
                    Language = J.Str(v, "language"), Source = "Google Books", Rank = rank++, FileType = "", Access = BookAccess.Catalog,
                    InfoUrl = J.Str(v, "infoLink").Length > 0 ? J.Str(v, "infoLink") : "https://books.google.com/books?id=" + J.Str(it, "id"),
                    Year = Year(J.Str(v, "publishedDate"))
                };
                b.Authors.AddRange(J.Strs(v, "authors").Take(4));
                foreach (var id in J.Objs(v, "industryIdentifiers"))
                    if (J.Str(id, "type") == "ISBN_13" || (b.Isbn.Length == 0 && J.Str(id, "type") == "ISBN_10")) b.Isbn = J.Str(id, "identifier");
                if (J.Str(acc, "viewability") == "ALL_PAGES" || J.Str(acc, "publicDomain") == "True")
                {
                    b.Access = BookAccess.Free;
                    string pdf = J.Str(J.Obj(acc, "pdf"), "downloadLink"), epub = J.Str(J.Obj(acc, "epub"), "downloadLink");
                    if (pdf.Length > 0) { b.DirectUrls.Add(pdf); b.FileType = "pdf"; b.Access = BookAccess.File; }
                    else if (epub.Length > 0) { b.DirectUrls.Add(epub); b.FileType = "epub"; b.Access = BookAccess.File; }
                }
                books.Add(b);
            }
            return books;
        }

        /// <summary>Open Library: fișe de carte; cele „public” se descarcă de pe archive.org, cele „borrowable” se împrumută.</summary>
        public static async Task<List<Book>> OpenLibrary(string q, string field, string lang3, int rows, CancellationToken ct)
        {
            string param = field == "t" ? "title" : field == "a" ? "author" : field == "i" ? "isbn" : "q";
            string url = "https://openlibrary.org/search.json?" + param + "=" + Uri.EscapeDataString(q) + "&limit=" + rows +
                         (string.IsNullOrEmpty(lang3) ? "" : "&language=" + lang3) +
                         "&fields=key,title,subtitle,author_name,first_publish_year,language,ebook_access,ia,isbn,publisher";
            var root = await Api.GetJson(url, ct, 15, true, "Open Library").ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            foreach (var d in J.Objs(root, "docs"))
            {
                string title = Clean(J.Str(d, "title"));
                if (title.Length == 0) continue;
                string access = J.Str(d, "ebook_access");
                string ia = J.Strs(d, "ia").FirstOrDefault();
                var b = new Book
                {
                    Title = title, Source = "Open Library", Rank = rank++, FileType = "", InfoUrl = "https://openlibrary.org" + J.Str(d, "key"),
                    Language = string.Join(", ", J.Strs(d, "language").Take(3)), Publisher = J.Strs(d, "publisher").FirstOrDefault() ?? "",
                    Year = Year(J.Str(d, "first_publish_year")), Isbn = J.Strs(d, "isbn").FirstOrDefault() ?? "",
                    WorkId = J.Str(d, "key"), Isbns = J.Strs(d, "isbn").Take(8).ToList()
                };
                b.Authors.AddRange(J.Strs(d, "author_name").Take(3));
                if (access == "public" && !string.IsNullOrEmpty(ia))
                {
                    // fișierul liber stă pe archive.org
                    b.Id = "ia:" + ia; b.Source = Sources.ArchiveSource; b.Mirror = "archive.org"; b.FileType = "pdf"; b.Access = BookAccess.File;
                    b.Note = "prin Open Library";
                }
                else
                {
                    b.Id = "ol:" + J.Str(d, "key");
                    b.Access = access == "borrowable" || access == "printdisabled" ? BookAccess.Borrow : BookAccess.Catalog;
                }
                books.Add(b);
            }
            return books;
        }

        // ------------------------------------------------------------------ cărți: biblioteci digitale cu fișiere
        /// <summary>Project Gutenberg (catalogul OPDS oficial): cărți din domeniul public, EPUB și text.</summary>
        public static async Task<List<Book>> Gutenberg(string q, string field, CancellationToken ct)
        {
            if (field == "i" || field == "p" || field == "s") return new List<Book>();
            var r = await Api.Get("https://www.gutenberg.org/ebooks/search.opds/?query=" + Uri.EscapeDataString(q), ct, 15, false).ConfigureAwait(false);
            if (!r.Ok) throw new Exception("Gutenberg: " + (r.Error ?? "HTTP " + r.Status));
            var books = new List<Book>();
            int rank = 0;
            foreach (Match m in Regex.Matches(r.Body, @"<entry>([\s\S]*?)</entry>"))
            {
                var id = Regex.Match(m.Groups[1].Value, @"<id>[^<]*/ebooks/(\d+)\.opds</id>");
                if (!id.Success) continue;
                string rawTitle = Html.Text(Regex.Match(m.Groups[1].Value, @"<title>([\s\S]*?)</title>").Groups[1].Value);
                string author = Html.Text(Regex.Match(m.Groups[1].Value, @"<content[^>]*>([\s\S]*?)</content>").Groups[1].Value);
                var lm = Regex.Match(rawTitle, @"\s*\(([A-Z][a-z]+)\)\s*$");
                string title = lm.Success ? rawTitle.Substring(0, lm.Index).Trim() : rawTitle.Trim();
                string n = id.Groups[1].Value;
                foreach (var fmt in new[] { "epub", "txt" })
                {
                    var b = new Book
                    {
                        Id = "pg:" + n + ":" + fmt, Title = title, Source = "Gutenberg", Mirror = "gutenberg.org", FileType = fmt, Rank = rank,
                        Language = lm.Success ? lm.Groups[1].Value : "English", InfoUrl = "https://www.gutenberg.org/ebooks/" + n,
                        Note = "domeniu public"
                    };
                    if (author.Length > 0) b.Authors.Add(Regex.Replace(author, @"^Freiherr von\s+", ""));
                    b.DirectUrls.Add(fmt == "epub" ? "https://www.gutenberg.org/ebooks/" + n + ".epub3.images" : "https://www.gutenberg.org/cache/epub/" + n + "/pg" + n + ".txt");
                    if (fmt == "epub") b.DirectUrls.Add("https://www.gutenberg.org/ebooks/" + n + ".epub.noimages");
                    books.Add(b);
                }
                rank++;
            }
            return books;
        }

        /// <summary>
        /// Wikisource: texte transcrise (fără paginația ediției tipărite), exportate ca EPUB. Utile când nu există
        /// o scanare, dar nu pentru citări cu număr de pagină.
        /// </summary>
        public static async Task<List<Book>> Wikisource(string q, string lang, bool titleOnly, int rows, CancellationToken ct)
        {
            string url = "https://" + lang + ".wikisource.org/w/api.php?action=query&list=search&srnamespace=0&srlimit=" + rows +
                         "&srprop=snippet&format=json&srsearch=" + Uri.EscapeDataString(titleOnly ? "intitle:" + q : q);
            var root = await Api.GetJson(url, ct, 12, true, "Wikisource").ConfigureAwait(false);
            var books = new List<Book>();
            int rank = 0;
            var seen = new HashSet<string>();
            foreach (var it in J.Objs(J.Obj(root, "query"), "search"))
            {
                string title = J.Str(it, "title");
                string work = title.Split('/')[0];   // capitolele (Opera/Capitol) duc la opera întreagă
                if (!seen.Add(work)) continue;
                string page = Uri.EscapeDataString(work.Replace(' ', '_'));
                var b = new Book
                {
                    Id = "ws:" + lang + ":" + work, Title = work, Source = "Wikisource", Mirror = lang + ".wikisource.org", FileType = "epub", Rank = rank++,
                    Language = lang, InfoUrl = "https://" + lang + ".wikisource.org/wiki/" + page,
                    Note = "text transcris, fără paginația originală"
                };
                b.DirectUrls.Add("https://ws-export.wmcloud.org/?lang=" + lang + "&page=" + page + "&format=epub");
                books.Add(b);
            }
            return books;
        }

        // ------------------------------------------------------------------ articole
        /// <summary>Articole din Crossref; când Crossref nu răspunde (limita de cereri), aceleași căutări merg la OpenAlex.</summary>
        public static async Task<List<Article>> CrossrefArticles(string q, int mode, int rows, CancellationToken ct)
        {
            Exception first;
            try { return await CrossrefArticlesOnly(q, mode, rows, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; first = new Exception("Crossref: timp expirat"); }
            catch (Exception ex) { first = ex; }
            try
            {
                var alt = await OpenAlexArticles(q, mode, null, rows, ct).ConfigureAwait(false);
                foreach (var a in alt) { a.Source = "Crossref"; a.Note = (a.Note.Length > 0 ? a.Note + " · " : "") + "prin OpenAlex (rezerva pentru Crossref)"; }
                CrossrefFellBack = true;
                return alt;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex2) { throw new Exception(first.Message + "; rezerva OpenAlex: " + Regex.Replace(ex2.Message, @"^OpenAlex:\s*", "")); }
        }

        static async Task<List<Article>> CrossrefArticlesOnly(string q, int mode, int rows, CancellationToken ct)
        {
            string param = mode == 2 ? "query.author" : "query.bibliographic";
            string url = "https://api.crossref.org/works?" + param + "=" + Uri.EscapeDataString(q) + "&rows=" + rows +
                         "&filter=type:journal-article,type:proceedings-article,type:book-chapter,type:posted-content" +
                         "&select=DOI,title,author,published,container-title,is-referenced-by-count,URL,abstract,publisher";   // „language” nu e permis în select (HTTP 400)
            var root = await CrossrefJson(url, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            var list = new List<Article>();
            int rank = 0;
            foreach (var it in J.Objs(J.Obj(root, "message"), "items"))
            {
                var a = new Article
                {
                    Doi = J.Str(it, "DOI"), Title = Clean(J.Strs(it, "title").FirstOrDefault()), Venue = Clean(J.Strs(it, "container-title").FirstOrDefault()),
                    Language = J.Str(it, "language"), Source = "Crossref", Rank = rank++, PageUrl = "https://doi.org/" + J.Str(it, "DOI"),
                    Abstract = AbstractText(J.Str(it, "abstract")), Publisher = Clean(J.Str(it, "publisher"))
                };
                int c;
                if (int.TryParse(J.Str(it, "is-referenced-by-count"), out c)) a.Citations = c;
                foreach (var au in J.Objs(it, "author").Take(8)) a.Authors.Add((J.Str(au, "given") + " " + J.Str(au, "family")).Trim());
                var parts = J.Arr(J.Obj(it, "published"), "date-parts").FirstOrDefault() as object[];
                if (parts != null && parts.Length > 0) a.Year = Year(Convert.ToString(parts[0]));
                if (a.Title.Length > 0) list.Add(a);
            }
            if (mode == 1) list = list.Where(a => TitleHas(a.Title, q)).ToList();
            return list;
        }

        /// <summary>CORE: depozitele universităților (articole, teze), cu PDF liber când există.</summary>
        public static async Task<List<Article>> CoreArticles(string q, int mode, int rows, CancellationToken ct)
        {
            string query = mode == 1 ? "title:\"" + q + "\"" : mode == 2 ? "authors:\"" + q + "\"" : q;
            var root = await Api.GetJson("https://api.core.ac.uk/v3/search/works/?q=" + Uri.EscapeDataString(query) + "&limit=" + rows, ct, 35, false, "CORE").ConfigureAwait(false);
            var list = new List<Article>();
            int rank = 0;
            foreach (var it in J.Objs(root, "results"))
            {
                var a = new Article
                {
                    Doi = J.Str(it, "doi"), Title = Clean(J.Str(it, "title")), Venue = J.Str(it, "publisher"), Source = "CORE", Rank = rank++,
                    Language = J.Str(J.Obj(it, "language"), "code"), Year = Year(J.Str(it, "yearPublished")), Abstract = AbstractText(J.Str(it, "abstract")),
                    DocType = J.Str(it, "documentType")
                };
                foreach (var au in J.Objs(it, "authors").Take(8)) a.Authors.Add(J.Str(au, "name"));
                string dl = J.Str(it, "downloadUrl");
                if (dl.Length > 0) a.OaUrl = dl;
                foreach (var l in J.Objs(it, "links")) if (J.Str(l, "type") == "display" && a.PageUrl == null) a.PageUrl = J.Str(l, "url");
                if (a.PageUrl == null && a.Doi.Length > 0) a.PageUrl = "https://doi.org/" + a.Doi;
                if (a.Title.Length > 0) list.Add(a);
            }
            return list;
        }

        /// <summary>DOAJ: articole din reviste cu acces deschis.</summary>
        public static async Task<List<Article>> DoajArticles(string q, int mode, int rows, CancellationToken ct)
        {
            string query = mode == 1 ? "bibjson.title:\"" + q + "\"" : mode == 2 ? "bibjson.author.name:\"" + q + "\"" : q;
            var root = await Api.GetJson("https://doaj.org/api/search/articles/" + Uri.EscapeDataString(query) + "?pageSize=" + rows, ct, 15, false, "DOAJ").ConfigureAwait(false);
            var list = new List<Article>();
            int rank = 0;
            foreach (var it in J.Objs(root, "results"))
            {
                var bj = J.Obj(it, "bibjson");
                var a = new Article
                {
                    Title = Clean(J.Str(bj, "title")), Venue = J.Str(J.Obj(bj, "journal"), "title"), Source = "DOAJ", Rank = rank++, Year = Year(J.Str(bj, "year")),
                    Language = string.Join(", ", J.Strs(J.Obj(bj, "journal"), "language")), Abstract = AbstractText(J.Str(bj, "abstract")),
                    Publisher = Clean(J.Str(J.Obj(J.Obj(bj, "journal"), "publisher"), "name"))
                };
                foreach (var id in J.Objs(bj, "identifier")) if (J.Str(id, "type").ToLowerInvariant() == "doi") a.Doi = J.Str(id, "id");
                foreach (var au in J.Objs(bj, "author").Take(8)) a.Authors.Add(J.Str(au, "name"));
                foreach (var l in J.Objs(bj, "link"))
                    if (J.Str(l, "type") == "fulltext") { a.PageUrl = J.Str(l, "url"); if (J.Str(l, "content_type").ToLowerInvariant().Contains("pdf")) a.OaUrl = a.PageUrl; }
                if (a.Title.Length > 0) list.Add(a);
            }
            return list;
        }

        /// <summary>OpenAlex (peste 250 de milioane de lucrări). Fără cheie are o limită zilnică comună; cu cheie gratuită merge sigur.</summary>
        public static async Task<List<Article>> OpenAlexArticles(string q, int mode, string lang, int rows, CancellationToken ct)
        {
            var filters = new List<string>();
            if (mode == 1) filters.Add("title.search:" + q.Replace(",", " "));
            if (mode == 2) filters.Add("raw_author_name.search:" + q.Replace(",", " "));
            if (!string.IsNullOrEmpty(lang)) filters.Add("language:" + lang);
            string url = "https://api.openalex.org/works?per-page=" + rows + (mode == 0 ? "&search=" + Uri.EscapeDataString(q) : "") +
                         (filters.Count > 0 ? "&filter=" + Uri.EscapeDataString(string.Join(",", filters)) : "") +
                         (OpenAlexKey.Length > 0 ? "&api_key=" + Uri.EscapeDataString(OpenAlexKey) : "");
            var root = await Api.GetJson(url, ct, 15, true, "OpenAlex").ConfigureAwait(false);
            var list = new List<Article>();
            int rank = 0;
            foreach (var it in J.Objs(root, "results"))
            {
                var a = new Article
                {
                    Doi = Regex.Replace(J.Str(it, "doi"), @"^https?://doi\.org/", ""), Title = Clean(J.Str(it, "display_name")), Source = "OpenAlex", Rank = rank++,
                    Language = J.Str(it, "language"), Year = Year(J.Str(it, "publication_year")), DocType = J.Str(it, "type")
                };
                int c;
                if (int.TryParse(J.Str(it, "cited_by_count"), out c)) a.Citations = c;
                a.Venue = J.Str(J.Obj(J.Obj(it, "primary_location"), "source"), "display_name");
                a.Abstract = InvertedAbstract(J.Obj(it, "abstract_inverted_index"));
                foreach (var au in J.Objs(it, "authorships").Take(8)) a.Authors.Add(J.Str(J.Obj(au, "author"), "display_name"));
                string pdf = J.Str(J.Obj(it, "best_oa_location"), "pdf_url");
                if (pdf.Length > 0) a.OaUrl = pdf;
                a.PageUrl = a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : J.Str(J.Obj(it, "open_access"), "oa_url");
                if (a.Title.Length > 0) list.Add(a);
            }
            return list;
        }

        /// <summary>Rezumatul în text simplu (Crossref îl dă în JATS XML: &lt;jats:p&gt;…).</summary>
        public static string AbstractText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string t = Regex.Replace(raw, @"<jats:title>\s*(abstract|rezumat|résumé|resumen|zusammenfassung)\s*</jats:title>", " ", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"</(jats:)?p>", "\n");
            t = System.Net.WebUtility.HtmlDecode(Regex.Replace(t, "<[^>]+>", " "));
            t = Regex.Replace(Regex.Replace(t, @"[ \t\r]+", " "), @"\s*\n\s*", "\n").Trim();
            return t.Length > 4000 ? t.Substring(0, 4000) + "…" : t;
        }

        /// <summary>OpenAlex dă rezumatul ca index inversat (cuvânt → pozițiile lui).</summary>
        static string InvertedAbstract(Dictionary<string, object> idx)
        {
            if (idx == null || idx.Count == 0) return "";
            var words = new SortedDictionary<int, string>();
            foreach (var kv in idx)
            {
                var pos = kv.Value as object[];
                if (pos == null) continue;
                foreach (var p in pos) { int i; if (int.TryParse(Convert.ToString(p, CultureInfo.InvariantCulture), out i)) words[i] = kv.Key; }
            }
            return AbstractText(string.Join(" ", words.Values));
        }

        static bool TitleHas(string title, string q)
        {
            var toks = StoreSearch.Tokens(q);
            string f = StoreSearch.Fold(title);
            return toks.Count == 0 || toks.Count(t => StoreSearch.HasTerm(f, t)) >= Math.Max(1, (int)Math.Ceiling(toks.Count * 0.75));
        }

        // ------------------------------------------------------------------ amestecarea rezultatelor
        /// <summary>
        /// Amestecă listele (deja ordonate după relevanță) prin alternare: primele rezultate ale fiecărei surse și
        /// limbi apar sus. Cărțile repetate (titlu + autor) se unesc; fișierele rămân separate.
        /// </summary>
        public static List<Book> Interleave(IList<List<Book>> lists, int max)
        {
            var result = new List<Book>();
            var keys = new Dictionary<string, Book>();
            int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
            for (int i = 0; i < longest && result.Count < max; i++)
                foreach (var l in lists)
                {
                    if (i >= l.Count) continue;
                    var b = l[i];
                    string key = WorkKey(b);
                    Book prev;
                    if (keys.TryGetValue(key, out prev))
                    {
                        // aceeași carte din alt catalog: păstrez varianta cu acces mai bun
                        if (AccessRank(b) < AccessRank(prev) && b.Access != BookAccess.File) { int at = result.IndexOf(prev); if (at >= 0) result[at] = b; keys[key] = b; }
                        if (b.Isbn.Length > 0 && prev.Isbn.Length == 0) prev.Isbn = b.Isbn;
                        if (b.Access != BookAccess.File) continue;
                    }
                    else keys[key] = b;
                    if (!result.Contains(b) && !result.Any(x => x.Id == b.Id && x.Source == b.Source)) result.Add(b);
                }
            return result;
        }

        public static string WorkKey(Book b)
        {
            string t = Norm(Regex.Replace(b.Title ?? "", @"\s*[:;].*$", ""));
            string a = b.Authors.Count > 0 ? Norm(b.Authors[0]).Split(' ').Where(x => x.Length > 2).OrderByDescending(x => x.Length).FirstOrDefault() ?? "" : "";
            return t + "|" + a + (b.Access == BookAccess.File ? "|" + b.Id : "");
        }

        static int AccessRank(Book b)
        {
            switch (b.Access) { case BookAccess.File: return 0; case BookAccess.Free: return 1; case BookAccess.Borrow: return 2; default: return 3; }
        }
    }
}
