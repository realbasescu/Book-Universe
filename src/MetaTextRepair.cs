using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataDetector
{
    // =====================================================================
    // Vocabular local: dicționarele ortografice ale Windows-ului (ISpellChecker, Windows 8+).
    // Fără descărcări: folosește limbile instalate în sistem (ro-RO, en-US ...). Dacă API-ul lipsește,
    // corectura se bazează doar pe vocabularul documentului.
    // =====================================================================
    public static class SpellLexicon
    {
        [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpellCheckerFactory
        {
            IEnumString SupportedLanguages { get; }
            int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
            ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
        }

        [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpellChecker
        {
            string LanguageTag { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
            IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
            IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
        }

        [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumSpellingError
        {
            [PreserveSig] int Next(out ISpellingError value);
        }

        [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpellingError
        {
            uint StartIndex { get; }
            uint Length { get; }
            int CorrectiveAction { get; }
            string Replacement { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
        }

        [ComImport, Guid("00000101-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumString
        {
            [PreserveSig] int Next(int celt, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 0), Out] string[] rgelt, out int pceltFetched);
        }

        [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
        class SpellCheckerFactoryClass { }

        static readonly object sync = new object();
        static readonly Dictionary<string, bool> correctCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        static readonly Dictionary<string, List<string>> suggestCache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        static bool apiBroken;

        // obiectele COM se creează pe firul care le folosește (detecția rulează pe fire de fundal)
        [ThreadStatic] static Dictionary<string, ISpellChecker> threadCheckers;
        [ThreadStatic] static ISpellCheckerFactory threadFactory;

        /// <summary>Folderul cu dicționarele de rezervă descărcate (câte un subfolder pe limbă: „fr\\fr.aff” + „fr.dic”); null = fără.</summary>
        public static string ExtraDictionaryDir = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DICTS");

        // doar pentru teste: BOOKDOWNLOADER_NO_WINSPELL=1 face ca Windows să pară fără dicționare (se folosesc cele de rezervă)
        static readonly bool windowsOff = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_NO_WINSPELL") == "1";

        static readonly Dictionary<string, HunspellLite> hunspell = new Dictionary<string, HunspellLite>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Dicționarul de rezervă al limbii (Hunspell, descărcat la cerere), sau null.</summary>
        static HunspellLite Hun(string lang)
        {
            if (string.IsNullOrEmpty(lang) || (string.IsNullOrEmpty(ExtraDictionaryDir) && !BookDownloader.Platform.IsLinux)) return null;
            lock (hunspell)
            {
                HunspellLite h;
                if (hunspell.TryGetValue(lang, out h)) return h;
                h = null;
                try
                {
                    string dir = string.IsNullOrEmpty(ExtraDictionaryDir) ? null : Path.Combine(ExtraDictionaryDir, lang.ToLowerInvariant());
                    if (dir != null && Directory.Exists(dir))
                    {
                        var aff = Directory.GetFiles(dir, "*.aff").FirstOrDefault();
                        if (aff != null && File.Exists(Path.ChangeExtension(aff, ".dic")))
                            h = HunspellLite.Load(aff, Path.ChangeExtension(aff, ".dic"));
                    }
                    if (h == null && BookDownloader.Platform.IsLinux)
                    {
                        // Linux: dicționarul Hunspell al distribuției (de ex. pachetul hunspell-ro), dacă e instalat
                        string aff = SystemDictionary(lang);
                        if (aff != null) h = HunspellLite.Load(aff, Path.ChangeExtension(aff, ".dic"));
                    }
                }
                catch { h = null; }
                hunspell[lang] = h;
                return h;
            }
        }

        static readonly string[] SystemDictDirs = { "/usr/share/hunspell", "/usr/share/myspell", "/usr/share/myspell/dicts", "/usr/local/share/hunspell" };

        /// <summary>Linux: fișierul .aff al dicționarului Hunspell din distribuție pentru limbă (ro_RO.aff ...), sau null.</summary>
        public static string SystemDictionary(string lang)
        {
            if (!BookDownloader.Platform.IsLinux || string.IsNullOrEmpty(lang)) return null;
            string[] tags;
            var names = new List<string>();
            if (TagCandidates.TryGetValue(lang, out tags)) names.AddRange(tags.Select(t => t.Replace('-', '_')));
            names.Add(lang);
            foreach (var d in SystemDictDirs)
            {
                try
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (var n in names)
                    {
                        string aff = Path.Combine(d, n + ".aff");
                        if (File.Exists(aff) && File.Exists(Path.ChangeExtension(aff, ".dic"))) return aff;
                    }
                    var any = Directory.GetFiles(d, lang + "_*.aff").OrderBy(x => x, StringComparer.Ordinal)
                        .FirstOrDefault(x => File.Exists(Path.ChangeExtension(x, ".dic")));
                    if (any != null) return any;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Uită dicționarul de rezervă încărcat (după descărcare sau ștergere).</summary>
        public static void ForgetExtra(string lang)
        {
            lock (hunspell)
            {
                if (lang == null) hunspell.Clear(); else hunspell.Remove(lang);
            }
            lock (sync) { correctCache.Clear(); suggestCache.Clear(); }
        }

        /// <summary>Windows are dicționarul limbii (Setări → Limbă: „Tastare de bază”).</summary>
        public static bool WindowsHas(string lang)
        {
            return Checker(Tag(lang)) != null;
        }

        /// <summary>Există dicționarul de rezervă descărcat pentru limbă.</summary>
        public static bool ExtraHas(string lang)
        {
            return Hun(lang) != null;
        }

        /// <summary>Codurile limbilor cunoscute (ro, en, fr ...), în ordinea listei.</summary>
        public static IEnumerable<string> Languages { get { return TagCandidates.Keys; } }

        static ISpellChecker Checker(string tag)
        {
            if (apiBroken || windowsOff || BookDownloader.Platform.IsLinux || string.IsNullOrEmpty(tag)) return null;
            try
            {
                if (threadCheckers == null) threadCheckers = new Dictionary<string, ISpellChecker>(StringComparer.OrdinalIgnoreCase);
                ISpellChecker sc;
                if (threadCheckers.TryGetValue(tag, out sc)) return sc;
                if (threadFactory == null) threadFactory = (ISpellCheckerFactory)new SpellCheckerFactoryClass();
                sc = threadFactory.IsSupported(tag) != 0 ? threadFactory.CreateSpellChecker(tag) : null;
                if (sc != null) threadCheckers[tag] = sc;   // un dicționar lipsă se poate instala între timp
                return sc;
            }
            catch
            {
                apiBroken = true;   // Windows 7 sau API indisponibil: lucrăm fără dicționar
                return null;
            }
        }

        // dicționarele Windows posibile pentru fiecare limbă (prima instalată câștigă: „fr-FR”, altfel „fr-CA” ...)
        static readonly Dictionary<string, string[]> TagCandidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "ro", new[] { "ro-RO", "ro-MD" } }, { "en", new[] { "en-US", "en-GB", "en-AU", "en-CA", "en-IN" } },
            { "fr", new[] { "fr-FR", "fr-CA", "fr-BE", "fr-CH" } }, { "de", new[] { "de-DE", "de-AT", "de-CH" } },
            { "it", new[] { "it-IT", "it-CH" } }, { "es", new[] { "es-ES", "es-MX", "es-US" } }, { "pt", new[] { "pt-PT", "pt-BR" } },
            { "nl", new[] { "nl-NL", "nl-BE" } }, { "pl", new[] { "pl-PL" } }, { "hu", new[] { "hu-HU" } }, { "cs", new[] { "cs-CZ" } },
            { "sk", new[] { "sk-SK" } }, { "sv", new[] { "sv-SE" } }, { "da", new[] { "da-DK" } }, { "nb", new[] { "nb-NO" } },
            { "fi", new[] { "fi-FI" } }, { "el", new[] { "el-GR" } }, { "ru", new[] { "ru-RU" } }, { "uk", new[] { "uk-UA" } },
            { "bg", new[] { "bg-BG" } }, { "hr", new[] { "hr-HR" } }, { "sl", new[] { "sl-SI" } }, { "sr", new[] { "sr-Latn-RS", "sr-Cyrl-RS" } },
            { "tr", new[] { "tr-TR" } }, { "ca", new[] { "ca-ES" } }, { "lt", new[] { "lt-LT" } }, { "lv", new[] { "lv-LV" } }, { "et", new[] { "et-EE" } },
        };

        static readonly Dictionary<string, string> LangNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ro", "română" }, { "en", "engleză" }, { "fr", "franceză" }, { "de", "germană" }, { "it", "italiană" }, { "es", "spaniolă" },
            { "pt", "portugheză" }, { "nl", "neerlandeză" }, { "pl", "poloneză" }, { "hu", "maghiară" }, { "cs", "cehă" }, { "sk", "slovacă" },
            { "sv", "suedeză" }, { "da", "daneză" }, { "nb", "norvegiană" }, { "fi", "finlandeză" }, { "el", "greacă" }, { "ru", "rusă" },
            { "uk", "ucraineană" }, { "bg", "bulgară" }, { "hr", "croată" }, { "sl", "slovenă" }, { "sr", "sârbă" }, { "tr", "turcă" },
            { "ca", "catalană" }, { "lt", "lituaniană" }, { "lv", "letonă" }, { "et", "estonă" },
        };

        static readonly Dictionary<string, string> resolvedTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Eticheta dicționarului instalat pentru limbă (null = nu există dicționar în Windows pentru ea).</summary>
        static string Tag(string lang)
        {
            if (string.IsNullOrEmpty(lang)) return null;
            string[] cands;
            if (!TagCandidates.TryGetValue(lang, out cands)) return null;
            lock (resolvedTags)
            {
                string t;
                if (resolvedTags.TryGetValue(lang, out t)) return t;
            }
            string found = null;
            foreach (var c in cands) if (Checker(c) != null) { found = c; break; }
            lock (resolvedTags) resolvedTags[lang] = found;
            return found;
        }

        /// <summary>Eticheta Windows recomandată pentru limbă („fr” → „fr-FR”), sau null.</summary>
        public static string PreferredTag(string lang)
        {
            string[] c;
            return lang != null && TagCandidates.TryGetValue(lang, out c) ? c[0] : null;
        }

        /// <summary>Limba are dicționar Windows posibil (deci merită să-l recomandăm, dacă lipsește).</summary>
        public static bool KnownLanguage(string lang) { return !string.IsNullOrEmpty(lang) && TagCandidates.ContainsKey(lang); }

        public static string LanguageName(string lang)
        {
            string n;
            return lang != null && LangNames.TryGetValue(lang, out n) ? n : (lang ?? "");
        }

        static readonly HashSet<string> missingSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Notează limba unei lucrări analizate; dacă Windows nu are dicționar pentru ea, o reține pentru anunț.</summary>
        public static void NoteDocumentLanguage(string lang)
        {
            if (!KnownLanguage(lang) || apiBroken) return;
            try { if (Available(lang)) return; } catch { return; }
            if (apiBroken) return;   // API indisponibil (Windows 7): nu are sens să recomandăm limbi
            lock (missingSeen) missingSeen.Add(lang.ToLowerInvariant());
        }

        /// <summary>Limbile fără dicționar întâlnite de la ultimul apel (și le golește).</summary>
        public static List<string> TakeMissingLanguages()
        {
            lock (missingSeen)
            {
                var l = missingSeen.ToList();
                missingSeen.Clear();
                return l;
            }
        }

        /// <summary>Uită ce dicționare lipseau (utilizatorul poate adăuga o limbă în Windows fără să repornească aplicația).</summary>
        public static void Refresh()
        {
            lock (resolvedTags)
            {
                foreach (var k in resolvedTags.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) resolvedTags.Remove(k);
            }
            lock (hunspell)
            {
                foreach (var k in hunspell.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) hunspell.Remove(k);
            }
        }

        /// <summary>API-ul de dicționare al Windows funcționează (Windows 8 sau mai nou).</summary>
        public static bool ApiWorks()
        {
            Checker("en-US");
            return !apiBroken;
        }

        public static bool Available(string lang)
        {
            return Checker(Tag(lang)) != null || Hun(lang) != null;
        }

        /// <summary>null = nu există dicționar pentru limbă; altfel dacă cuvântul e scris corect.</summary>
        public static bool? IsCorrect(string lang, string word)
        {
            if (string.IsNullOrEmpty(word)) return null;
            var sc = Checker(Tag(lang));
            HunspellLite hs = sc == null ? Hun(lang) : null;
            if (sc == null && hs == null) return null;
            string key = lang + "|" + word;
            lock (sync)
            {
                bool cached;
                if (correctCache.TryGetValue(key, out cached)) return cached;
            }
            bool ok;
            try
            {
                if (hs != null) { lock (hs) ok = hs.Check(word); }
                else
                {
                    ISpellingError err;
                    ok = sc.Check(word).Next(out err) != 0;
                }
            }
            catch { return null; }
            lock (sync) { if (correctCache.Count > 50000) correctCache.Clear(); correctCache[key] = ok; }
            return ok;
        }

        public static List<string> Suggest(string lang, string word, int max)
        {
            var res = new List<string>();
            if (string.IsNullOrEmpty(word)) return res;
            var sc = Checker(Tag(lang));
            HunspellLite hs = sc == null ? Hun(lang) : null;
            if (sc == null && hs == null) return res;
            string key = lang + "|" + word;
            lock (sync)
            {
                List<string> cached;
                if (suggestCache.TryGetValue(key, out cached)) return cached.Take(max).ToList();
            }
            try
            {
                if (hs != null) { lock (hs) res.AddRange(hs.Suggest(word, 8)); }
                else
                {
                var en = sc.Suggest(word);
                var buf = new string[1];
                int n;
                while (res.Count < 8 && en.Next(1, buf, out n) == 0 && n == 1)
                    if (!string.IsNullOrEmpty(buf[0])) res.Add(buf[0]);
                }
            }
            catch { }
            lock (sync) { if (suggestCache.Count > 20000) suggestCache.Clear(); suggestCache[key] = res; }
            return res.Take(max).ToList();
        }
    }

    /// <summary>Vocabularul unui document: cuvintele din paginile citite (text nativ + OCR), cu frecvențe.</summary>
    public sealed class RepairContext
    {
        public string Lang = "";
        public readonly Dictionary<string, int> Words = new Dictionary<string, int>(StringComparer.Ordinal);       // formă mică → apariții
        public readonly Dictionary<string, string> BestByFold = new Dictionary<string, string>(StringComparer.Ordinal);   // fără diacritice → forma cea mai frecventă
        public readonly Dictionary<string, int> FoldCount = new Dictionary<string, int>(StringComparer.Ordinal);
        public readonly HashSet<string> CapitalizedNames = new HashSet<string>(StringComparer.Ordinal);       // cuvinte scrise mereu cu majusculă (nume proprii)

        public static RepairContext FromText(string text, string lang)
        {
            var ctx = new RepairContext { Lang = lang ?? "" };
            if (string.IsNullOrEmpty(text)) return ctx;
            var lowerSeen = new HashSet<string>(StringComparer.Ordinal);
            var capSeen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(TextUtil.FixRomanianCedilla(text), @"\p{L}[\p{L}\p{M}]*"))
            {
                string w = m.Value;
                if (w.Length < 2) continue;
                string low = w.ToLowerInvariant();
                int c;
                ctx.Words.TryGetValue(low, out c);
                ctx.Words[low] = c + 1;
                if (char.IsUpper(w[0]) && !(w.Length > 1 && char.IsUpper(w[1])))
                {
                    int k; capSeen.TryGetValue(low, out k); capSeen[low] = k + 1;
                }
                else if (char.IsLower(w[0])) lowerSeen.Add(low);
            }
            foreach (var kv in capSeen)
                if (kv.Value >= 2 && !lowerSeen.Contains(kv.Key)) ctx.CapitalizedNames.Add(kv.Key);
            foreach (var kv in ctx.Words)
            {
                string f = TextUtil.Fold(kv.Key);
                int fc; ctx.FoldCount.TryGetValue(f, out fc); ctx.FoldCount[f] = fc + kv.Value;
                string best;
                if (!ctx.BestByFold.TryGetValue(f, out best) || ctx.Words[best] < kv.Value) ctx.BestByFold[f] = kv.Key;
            }
            return ctx;
        }

        public int Count(string word)
        {
            int c;
            return Words.TryGetValue((word ?? "").ToLowerInvariant(), out c) ? c : 0;
        }
    }

    /// <summary>
    /// Corectarea titlurilor și numelor citite din pagini (OCR): caractere-gunoi (�, ◇, •), entități HTML,
    /// cuvinte rupte („Pr supo iile” → „Presupozițiile”), cuvinte lipite („Introductionto” → „Introduction to”),
    /// litere confundate („p:esent” → „present”), diacritice lipsă („Conditia” → „Condiția”).
    /// Folosește dicționarul local al Windows-ului și vocabularul documentului; nu face cereri pe internet.
    /// </summary>
    public static class MetaTextRepair
    {
        static readonly HashSet<string> FunctionWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "al", "ale", "ai", "o", "e", "i", "și", "si", "sau", "în", "in", "la", "cu", "de", "din", "pe", "pt", "un", "că", "ca",
            "lui", "lor", "ei", "nu", "se", "să", "sa", "spre", "sub", "prin", "fără", "fara", "dintre", "între", "intre", "despre", "pentru",
            "the", "of", "and", "to", "in", "on", "at", "by", "for", "an", "as", "or", "is", "it", "be", "we", "us", "my", "no", "so", "up",
            "from", "with", "into", "upon", "its", "his", "her", "our", "their", "this", "that", "der", "die", "das", "und", "le", "la", "les", "et", "du", "des",
            // franceză, germană, italiană, spaniolă, portugheză
            "au", "aux", "sur", "pour", "avec", "dans", "par", "une", "sans", "entre", "chez", "vers", "est", "qui", "que", "ou",
            "den", "dem", "des", "mit", "von", "für", "zur", "zum", "im", "ein", "eine", "einer", "über", "auf", "bei", "aus", "nach", "oder",
            "di", "del", "della", "dei", "delle", "degli", "dello", "il", "per", "con", "nel", "nella", "sul", "alla", "agli", "ed",
            "el", "los", "las", "por", "para", "una", "en", "y", "lo", "al", "sobre",
            "do", "da", "dos", "das", "em", "uma", "os", "as", "na", "no", "pelo", "pela", "com"
        };

        // cuvinte scurte care se lipesc des de vecini la OCR („paradoxesof”, „Introductionto”)
        static readonly HashSet<string> GlueWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "of", "to", "and", "the", "in", "on", "for", "with", "from", "de", "la", "și", "si", "în", "cu", "din", "pe", "al", "ale", "lui", "mai",
            "du", "des", "les", "et", "le", "sur", "pour", "und", "der", "von", "zur", "zum", "mit", "di", "del", "della", "il", "per", "el", "del", "los", "las", "por", "para", "do", "da", "dos", "em"
        };

        // cuvinte cu care un titlu nu se termină niciodată (titlu tăiat dintr-o frază)
        static readonly HashSet<string> DanglingEndWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "al", "ale", "ai", "lui", "și", "si", "sau", "în", "in", "la", "cu", "de", "din", "pe", "că", "care", "către", "catre", "fără", "pentru", "despre", "prin", "unei", "unui",
            "the", "of", "and", "to", "for", "with", "from", "by", "an", "into", "that", "which", "der", "die", "das", "und", "et", "les", "des", "du",
            "le", "au", "aux", "sur", "pour", "avec", "dans", "par", "une", "den", "dem", "mit", "von", "für", "zur", "zum", "einer", "eine",
            "di", "del", "della", "dei", "delle", "degli", "il", "per", "con", "nel", "nella", "y", "el", "los", "las", "por", "para", "dos", "uma", "em"
        };

        static readonly Regex RomanRx = new Regex(@"^(?=[IVXLCDM]+$)M{0,3}(CM|CD|D?C{0,3})(XC|XL|L?X{0,3})(IX|IV|V?I{0,3})$", RegexOptions.IgnoreCase);

        // ------------------------------------------------------------ 1. curățare la nivel de caracter

        /// <summary>Elimină caracterele care nu au ce căuta într-un titlu sau nume (�, simboluri, controale) și repară spațierea punctuației.</summary>
        public static string SanitizeChars(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s;
            if (t.IndexOf('&') >= 0)
            {
                try { t = System.Net.WebUtility.HtmlDecode(t); } catch { }
            }
            t = TextUtil.FixRomanianCedilla(t);
            try { t = t.Normalize(NormalizationForm.FormC); } catch { }
            // ligaturi tipografice
            t = t.Replace("\uFB01", "fi").Replace("\uFB02", "fl").Replace("\uFB00", "ff").Replace("\uFB03", "ffi").Replace("\uFB04", "ffl")
                 .Replace("\u00AD", "").Replace("\u200B", "").Replace("\u200C", "").Replace("\u200D", "").Replace("\uFEFF", "");
            var sb = new StringBuilder(t.Length);
            foreach (char ch in t)
            {
                if (char.IsLetterOrDigit(ch) || ch == ' ') { sb.Append(ch); continue; }
                if (char.IsWhiteSpace(ch)) { sb.Append(' '); continue; }
                var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark) { sb.Append(ch); continue; }
                if (".,:;!?'\"()[]-–—&/«»„”“’‘".IndexOf(ch) >= 0) { sb.Append(ch); continue; }
                if (ch == '\u2010' || ch == '\u2011' || ch == '\u2012') { sb.Append('-'); continue; }
                if (ch == '\u2026') { sb.Append("..."); continue; }
                if (ch == '`' || ch == '´') { sb.Append('\''); continue; }
                // orice altceva (�, ◇, ◆, •, ©, ®, |, ~, ^, *, #, simboluri, zona privată, controale) este gunoi OCR
                sb.Append(' ');
            }
            t = sb.ToString();
            t = Regex.Replace(t, @"\s+", " ");
            t = Regex.Replace(t, @"\s+([,.;:!?)\]”»])", "$1");
            t = Regex.Replace(t, @"([(\[„«])\s+", "$1");
            t = Regex.Replace(t, @"([,;])(?=\p{L})", "$1 ");
            t = Regex.Replace(t, @":(?=[\p{Lu}\d])", ": ");   // „p:esent” rămâne lipit: e o literă citită greșit, nu un subtitlu
            t = Regex.Replace(t, @"([,;:.])\1+", "$1");
            t = Regex.Replace(t, @"[,;]\s*([.:])", "$1");
            t = BalanceBrackets(t);
            t = t.Trim();
            // punctuație atârnată la capete
            t = Regex.Replace(t, @"^[\s,.;:!?)\]”»\-–—/&]+", "");
            t = Regex.Replace(t, @"[\s,;:(\[„«\-–—/&]+$", "");
            // ghilimele fără pereche la capete
            if (t.Length > 0 && "\"„”“".IndexOf(t[t.Length - 1]) >= 0 && CountQuotes(t) % 2 == 1) t = t.Substring(0, t.Length - 1).TrimEnd();
            if (t.Length > 0 && "\"„”“".IndexOf(t[0]) >= 0 && CountQuotes(t) % 2 == 1) t = t.Substring(1).TrimStart();
            return t.Trim();
        }

        static int CountQuotes(string t)
        {
            int n = 0;
            foreach (char c in t) if ("\"„”“".IndexOf(c) >= 0) n++;
            return n;
        }

        static string BalanceBrackets(string t)
        {
            foreach (var pair in new[] { "()", "[]" })
            {
                int open = t.Count(c => c == pair[0]), close = t.Count(c => c == pair[1]);
                if (open == close) continue;
                if (close > open)
                {
                    // eliminăm parantezele de închidere fără pereche (de la stânga)
                    var sb = new StringBuilder();
                    int depth = 0;
                    foreach (char c in t)
                    {
                        if (c == pair[0]) depth++;
                        else if (c == pair[1]) { if (depth == 0) continue; depth--; }
                        sb.Append(c);
                    }
                    t = sb.ToString();
                }
                else
                {
                    int lastOpen = t.LastIndexOf(pair[0]);
                    string tail = t.Substring(lastOpen + 1);
                    // „Hermeneutica (1981-1982” → închidem; „Titlu (” → scoatem
                    t = tail.Trim().Length > 0 ? t + pair[1] : t.Substring(0, lastOpen);
                }
            }
            return t;
        }

        // ------------------------------------------------------------ 2. vocabular

        static string[] LangsFor(RepairContext ctx)
        {
            string l = ctx != null ? ctx.Lang : "";
            if (l == "ro") return new[] { "ro", "en" };
            if (l == "en") return new[] { "en", "ro" };
            if (string.IsNullOrEmpty(l)) return new[] { "ro", "en" };
            // altă limbă: dicționarul ei (și engleza, pentru titlurile englezești din cărți străine);
            // fără dicționarul ei nu „corectăm” cuvintele cu dicționare străine — rămâne doar vocabularul cărții
            if (SpellLexicon.Available(l)) return new[] { l, "en" };
            return new string[0];
        }

        static bool AnyDictionary(RepairContext ctx)
        {
            foreach (var l in LangsFor(ctx)) if (SpellLexicon.Available(l)) return true;
            return false;
        }

        /// <summary>Limba titlului poate fi alta decât a textului (titlu englez în carte românească): verificăm în ambele.</summary>
        static bool DictKnows(string word, RepairContext ctx)
        {
            foreach (var l in LangsFor(ctx))
            {
                var ok = SpellLexicon.IsCorrect(l, word);
                if (ok == true) return true;
                // dicționarul e sensibil la majuscule pentru unele cuvinte („PLATON”): încercăm și forma mică / Titlu
                if (ok == false && word.Length > 1)
                {
                    string low = word.ToLowerInvariant();
                    if (low != word && SpellLexicon.IsCorrect(l, low) == true) return true;
                    string cap = char.ToUpperInvariant(low[0]) + low.Substring(1);
                    if (cap != word && SpellLexicon.IsCorrect(l, cap) == true) return true;
                }
            }
            return false;
        }

        static bool IsKnownWord(string w, RepairContext ctx, bool allowDocNames)
        {
            if (string.IsNullOrEmpty(w)) return true;
            if (Regex.IsMatch(w, @"^\d+$")) return true;
            if (RomanRx.IsMatch(w)) return true;
            if (w.Length == 1) return "aoeiyAOEIY".IndexOf(w[0]) >= 0 || char.IsUpper(w[0]);
            if (w.Length <= 6 && w == w.ToUpperInvariant() && Regex.IsMatch(w, @"^\p{Lu}+$") && !DictKnows(w, ctx))
                return w.Length <= 4;   // acronime scurte (PSB, CDU, UAIC)
            if (FunctionWords.Contains(w)) return true;
            if (DictKnows(w, ctx)) return true;
            if (w.Contains("-") || w.Contains("'") || w.Contains("’"))
            {
                var parts = Regex.Split(w, @"[-'’]").Where(p => p.Length > 0).ToList();
                if (parts.Count > 0 && parts.All(p => p.Length <= 2 || FunctionWords.Contains(p) || DictKnows(p, ctx) || Regex.IsMatch(p, @"^\d+$"))) return true;
            }
            if (ctx != null && w.Length >= 5 && ctx.Count(w) >= 3) return true;   // cuvânt real al cărții (apare de mai multe ori), chiar dacă lipsește din dicționar („athonit”)
            if (allowDocNames && ctx != null)
            {
                string low = w.ToLowerInvariant();
                // nume proprii: apar de mai multe ori în carte, mereu cu majusculă
                if (ctx.CapitalizedNames.Contains(low) && low.Length >= 3) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ 3. corectarea titlurilor

        sealed class Tok
        {
            public string Lead = "", Core = "", Trail = "";
            public bool Unknown;
            public override string ToString() { return Lead + Core + Trail; }
        }

        static List<Tok> Tokenize(string s)
        {
            var res = new List<Tok>();
            foreach (var raw in s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(raw, @"^([^\p{L}\p{N}]*)(.*?)([^\p{L}\p{N}]*)$");
                res.Add(new Tok { Lead = m.Groups[1].Value, Core = m.Groups[2].Value, Trail = m.Groups[3].Value });
            }
            return res;
        }

        static string ApplyCase(string pattern, string word)
        {
            if (string.IsNullOrEmpty(word) || string.IsNullOrEmpty(pattern)) return word;
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            bool allUpper = pattern.Length > 1 && pattern == pattern.ToUpper(ro) && Regex.IsMatch(pattern, @"\p{Lu}");
            if (allUpper) return word.ToUpper(ro);
            if (char.IsUpper(pattern[0])) return char.ToUpper(word[0], ro) + word.Substring(1);
            if (char.IsLower(pattern[0]) && !Regex.IsMatch(word.Substring(1), @"\p{Lu}")) return char.ToLower(word[0], ro) + word.Substring(1);
            return word;
        }

        static int Lev(string a, string b)
        {
            int n = a.Length, m = b.Length;
            if (n == 0) return m;
            if (m == 0) return n;
            var d = new int[m + 1];
            for (int j = 0; j <= m; j++) d[j] = j;
            for (int i = 1; i <= n; i++)
            {
                int prev = d[0];
                d[0] = i;
                for (int j = 1; j <= m; j++)
                {
                    int tmp = d[j];
                    d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                    prev = tmp;
                }
            }
            return d[m];
        }

        /// <summary>Fragmentele apar în ordine în cuvânt („pr”, „supo”, „iile” în „presupozitiile”).</summary>
        static bool FragmentsInOrder(IList<string> frags, string word)
        {
            string w = TextUtil.Fold(word);
            int pos = 0;
            for (int i = 0; i < frags.Count; i++)
            {
                string f = TextUtil.Fold(frags[i]);
                if (f.Length == 0) continue;
                int idx = i == 0 ? (w.StartsWith(f, StringComparison.Ordinal) ? 0 : -1) : w.IndexOf(f, pos, StringComparison.Ordinal);
                if (idx < 0) return false;
                pos = idx + f.Length;
            }
            return true;
        }

        static string BestSuggestion(string word, RepairContext ctx, Func<string, bool> accept)
        {
            string best = null;
            int bestScore = int.MinValue;
            int rank = 0;
            foreach (var l in LangsFor(ctx))
            {
                rank = 0;
                foreach (var sug in SpellLexicon.Suggest(l, word, 6))
                {
                    rank++;
                    if (sug.Contains(" ") && !accept(sug)) continue;
                    if (!accept(sug)) continue;
                    int score = 100 - rank * 5 + (l == LangsFor(ctx)[0] ? 10 : 0);
                    if (ctx != null)
                    {
                        int dc = ctx.Count(sug);
                        if (dc > 0) score += 25 + Math.Min(20, dc);
                    }
                    if (score > bestScore) { bestScore = score; best = sug; }
                }
            }
            return best;
        }

        /// <summary>Editura („EDITURA ŞTI N TIFICĂ” → „EDITURA ŞTIINŢIFICĂ”): aceleași reparații ca la titlu, fără schimbarea majusculelor.</summary>
        public static string RepairPublisher(string publisher, RepairContext ctx)
        {
            if (string.IsNullOrWhiteSpace(publisher)) return publisher ?? "";
            return RepairTitle(publisher, ctx, null, true);
        }

        /// <summary>Repară un titlu (sau subtitlu): caractere-gunoi, cuvinte rupte / lipite / greșite. trace primește ce s-a schimbat.</summary>
        public static string RepairTitle(string title, RepairContext ctx, List<string> trace)
        {
            return RepairTitle(title, ctx, trace, false);
        }

        static string RepairTitle(string title, RepairContext ctx, List<string> trace, bool keepCase)
        {
            // dicționarul ignoră cuvintele scrise numai cu majuscule („FA TALISM”, „EDITURA ŞTI N TIFICĂ”):
            // le reparăm cu litere mici și apoi le punem la loc majusculele
            string t = title ?? "";
            bool allCaps = t.Any(char.IsLetter) && !t.Any(char.IsLower) && Regex.Matches(t, @"\p{L}{2,}").Count >= 2;
            if (!allCaps) return RepairTitleCore(t, ctx, trace, keepCase);
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            string low = t.ToLower(ro);
            int fl = 0;
            while (fl < low.Length && !char.IsLetter(low[fl])) fl++;
            if (fl < low.Length) low = low.Substring(0, fl) + char.ToUpper(low[fl], ro) + low.Substring(fl + 1);
            return RepairTitleCore(low, ctx, trace, true).ToUpper(ro);
        }

        static string RepairTitleCore(string title, RepairContext ctx, List<string> trace, bool keepCase)
        {
            string original = title ?? "";
            string pre = original;
            // „Microsoft Word - Titlu_v2.docx” → „Titlu”
            pre = Regex.Replace(pre, @"^(?:Microsoft\s+(?:Word|PowerPoint|Excel)|Adobe\s+\w+|untitled|document\d*)\s*-\s*", "", RegexOptions.IgnoreCase);
            pre = Regex.Replace(pre, @"\.(?:docx?|pdf|odt|rtf|txt|indd|epub)$", "", RegexOptions.IgnoreCase);
            pre = Regex.Replace(pre, @"[\s_-]+v\d+(?:\.\d+)?$", "", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(pre, @"^[^\s_]+(?:_[^\s_]+){2,}$")) pre = pre.Replace('_', ' ');
            // virgulă izolată între spații într-un titlu scurt = pată OCR („Conditia , umana”)
            if (pre.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length <= 5) pre = Regex.Replace(pre, @"(?<=\p{L})\s+[,.]\s+(?=\p{Ll})", " ");
            string s = SanitizeChars(pre);
            if (s.Length == 0) return s;
            bool dict = AnyDictionary(ctx);
            var toks = Tokenize(s);

            // A. litere confundate cu semne/cifre în interiorul cuvântului („p:esent”, „alci6u.m”, „lohe•”, „Cri&on”)
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                string core = t.Core;
                if (core.Length < 3 || !Regex.IsMatch(core, @"\p{L}.*[^\p{L}\-'’].*\p{L}|\p{L}\d|\d\p{L}")) continue;
                if (Regex.IsMatch(core, @"^\d+(?:st|nd|rd|th|lea|a)$|^[IVXLC]+-lea$|^\d{3,4}\s*[-–]\s*\d{2,4}$", RegexOptions.IgnoreCase)) continue;
                if (Regex.IsMatch(core, @"^\d[\d\.\-–/]*\d$")) continue;   // „1981-1982”, „2.0”
                if (Regex.IsMatch(core, @"^[vV]?\d+(?:[.,]\d+)*$|\d{2,}|[()\[\]]")) continue;   // „v3.0”, „(348p)”, ani
                int letters = core.Count(char.IsLetter);
                if (letters < 3 || letters < (core.Length - letters) * 2) continue;
                if (!dict) continue;
                string fixedWord = RepairInnerJunk(core, ctx);
                if (fixedWord != null && fixedWord != core)
                {
                    if (trace != null) trace.Add("[Repair] „" + core + "” → „" + fixedWord + "” (semn/cifră în cuvânt)");
                    t.Core = fixedWord;
                }
            }

            if (dict)
            {
                for (int i = 0; i < toks.Count; i++)
                {
                    string c = toks[i].Core;
                    toks[i].Unknown = c.Length > 0 && Regex.IsMatch(c, @"\p{L}") && !IsKnownWord(c, ctx, true);
                }

                // B. cuvinte rupte de OCR în mai multe bucăți („Pr supo iile”, „Con ditia”, „mo lista”)
                for (int i = 0; i < toks.Count; i++)
                {
                    bool merged = false;
                    for (int len = Math.Min(4, toks.Count - i); len >= 2 && !merged; len--)
                    {
                        var win = toks.Skip(i).Take(len).ToList();
                        // fără punctuație între bucăți, doar litere
                        bool clean = true;
                        for (int k = 0; k < win.Count; k++)
                        {
                            if (!Regex.IsMatch(win[k].Core, @"^\p{L}+$")) { clean = false; break; }
                            if (k > 0 && win[k].Lead.Length > 0) { clean = false; break; }
                            if (k < win.Count - 1 && win[k].Trail.Length > 0) { clean = false; break; }
                        }
                        if (!clean) continue;
                        int unknown = win.Count(w => w.Unknown);
                        var fr0 = win.Select(w => w.Core).ToList();
                        string jl0 = fr0[0] + string.Concat(fr0.Skip(1).Select(f => f.ToLowerInvariant()));
                        // bucata „cunoscută” doar fiindcă se repetă ruptă în carte (antet: „Fa talism”), dar întregul e în dicționar
                        bool dictJoin = jl0.Length >= 5 && DictKnows(jl0, ctx) && win.Any(w => w.Core.Length >= 3 && !DictKnows(w.Core, ctx) && !FunctionWords.Contains(w.Core));
                        if (unknown == 0 && !dictJoin) continue;
                        // fiecare bucată e fie necunoscută, fie un fragment scurt (nu unim cuvinte întregi corecte)
                        // o consoană singură între bucăți („ști n tifică”) arată sigur un cuvânt rupt: acceptăm și bucăți mai lungi
                        bool loneConsonant = win.Skip(1).Any(w => w.Core.Length == 1 && "aeiouăâîAEIOUĂÂÎ".IndexOf(w.Core[0]) < 0);
                        if (!win.All(w => w.Unknown || (dictJoin && !DictKnows(w.Core, ctx)) || (w.Core.Length <= (loneConsonant ? 8 : 5) && !(FunctionWords.Contains(w.Core) && unknown < 2)))) continue;
                        var frags = win.Select(w => w.Core).ToList();
                        string joined = string.Concat(frags);
                        string joinedLow = frags[0] + string.Concat(frags.Skip(1).Select(f => f.ToLowerInvariant()));
                        string replacement = null;
                        if (IsKnownWord(joinedLow, ctx, false)) replacement = joinedLow;
                        else
                        {
                            int jl = TextUtil.Fold(joined).Length;
                            replacement = BestSuggestion(joinedLow, ctx, sug =>
                                !sug.Contains(" ") && FragmentsInOrder(frags, sug)
                                && TextUtil.Fold(sug).Length <= jl + Math.Max(3, jl / 2)
                                && TextUtil.Fold(sug).Length >= jl);
                            // vocabularul documentului: cuvântul întreg apare în carte
                            if (replacement == null && ctx != null)
                            {
                                string cand = null; int best = 0;
                                foreach (var kv in ctx.Words)
                                {
                                    if (kv.Value < 2 || kv.Key.Length < jl || kv.Key.Length > jl + Math.Max(3, jl / 2)) continue;
                                    if (kv.Value > best && FragmentsInOrder(frags, kv.Key) && IsKnownWord(kv.Key, ctx, false)) { best = kv.Value; cand = kv.Key; }
                                }
                                replacement = cand;
                            }
                        }
                        if (replacement != null)
                        {
                            string fixedWord = ApplyCase(frags[0] + (frags.Count > 1 && frags[1].Length > 0 && frags.Skip(1).All(f => f == f.ToUpperInvariant()) && frags[0] == frags[0].ToUpperInvariant() ? "X" : ""), replacement);
                            if (trace != null) trace.Add("[Repair] „" + string.Join(" ", frags) + "” → „" + fixedWord + "” (cuvânt rupt)");
                            var first = win[0];
                            first.Core = fixedWord;
                            first.Trail = win[win.Count - 1].Trail;
                            first.Unknown = false;
                            toks.RemoveRange(i + 1, len - 1);
                            merged = true;
                        }
                    }
                }

                // C0. diacritice lipsă, aceleași litere („Conditia” → „Condiția”) — înaintea tăierii cuvintelor lipite
                for (int i = 0; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (t.Core.Length < 3 || !Regex.IsMatch(t.Core, @"^\p{L}+$")) continue;
                    // și cuvintele „cunoscute” doar din textul cărții (scanat fără diacritice: „umana” → „umană”)
                    if (!t.Unknown && DictKnows(t.Core, ctx)) continue;
                    string d = AddDiacritics(t.Core, ctx);
                    if (d != null)
                    {
                        if (trace != null) trace.Add("[Repair] „" + t.Core + "” → „" + d + "” (diacritice)");
                        t.Core = d;
                        t.Unknown = false;
                    }
                }

                // C. cuvinte lipite („Introductionto”, „paradoxesof”, „andJeremy”, „BenthamLegislation”)
                for (int i = 0; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (!t.Unknown || t.Core.Length < 5 || !Regex.IsMatch(t.Core, @"^\p{L}+$")) continue;
                    string split = SplitGlued(t.Core, ctx);
                    if (split != null)
                    {
                        if (trace != null) trace.Add("[Repair] „" + t.Core + "” → „" + split + "” (cuvinte lipite)");
                        t.Core = split;
                        t.Unknown = false;
                    }
                }

                // D. un singur cuvânt greșit (litere lipsă / confundate, diacritice lipsă)
                for (int i = 0; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (!t.Unknown || t.Core.Length < 3 || !Regex.IsMatch(t.Core, @"^[\p{L}\-'’]+$")) continue;
                    string fixedWord = FixSingleWord(t.Core, i == 0, ctx);
                    if (fixedWord != null && fixedWord != t.Core)
                    {
                        if (trace != null) trace.Add("[Repair] „" + t.Core + "” → „" + fixedWord + "”");
                        t.Core = fixedWord;
                        t.Unknown = false;
                    }
                }
            }

            // E. diacritice: forma din carte („stiintei” → „științei”, „umana” → „umană”)
            if (ctx != null && (ctx.Lang == "ro" || ctx.Lang == ""))
            {
                foreach (var t in toks)
                {
                    if (t.Core.Length < 3 || !Regex.IsMatch(t.Core, @"^\p{L}+$") || Regex.IsMatch(t.Core, @"[ăâîșțĂÂÎȘȚ]")) continue;
                    string f = TextUtil.Fold(t.Core);
                    string best;
                    if (!ctx.BestByFold.TryGetValue(f, out best) || best == f || !Regex.IsMatch(best, @"[ăâîșț]")) continue;
                    int withDiac = ctx.Count(best), plain = ctx.Count(f);
                    bool plainValid = DictKnows(t.Core, ctx);
                    if ((!plainValid && withDiac >= 2 && withDiac >= plain * 3) || (plainValid && withDiac >= 5 && plain == 0))
                    {
                        string fixedWord = ApplyCase(t.Core, best);
                        if (trace != null) trace.Add("[Repair] „" + t.Core + "” → „" + fixedWord + "” (diacritice din text)");
                        t.Core = fixedWord;
                    }
                }
            }

            // F. numerale romane citite ca cifre / litere mici („Enneade 111 - v” → „Enneade III - V”, „vol. ii” → „vol. II”)
            for (int i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                if (i > 0 && Regex.IsMatch(t.Core, @"^[1lI]{2,3}$") && t.Core.Contains("1") && !Regex.IsMatch(toks[i - 1].Core, @"^\d+$"))
                {
                    t.Core = t.Core.Replace('1', 'I').Replace('l', 'I');
                    continue;
                }
                if (Regex.IsMatch(t.Core, @"^[ivxl]{1,4}$") && RomanRx.IsMatch(t.Core) && t.Core != "i")
                {
                    int pi = i - 1;
                    while (pi >= 0 && toks[pi].Core.Length == 0) pi--;
                    bool ctxRoman = (pi >= 0 && (RomanRx.IsMatch(toks[pi].Core) && toks[pi].Core == toks[pi].Core.ToUpperInvariant()
                                     || Regex.IsMatch(TextUtil.Fold(toks[pi].Core), @"^(?:vol|volumul|volume|tom|tomul|partea|part|opere|cartea|book|nr|editia)$")))
                                    || (i + 1 < toks.Count && RomanRx.IsMatch(toks[i + 1].Core) && toks[i + 1].Core == toks[i + 1].Core.ToUpperInvariant() && toks[i + 1].Core.Length > 0);
                    if (ctxRoman || (t.Core.Length >= 2 && !IsKnownWord(t.Core, ctx, false))) t.Core = t.Core.ToUpperInvariant();
                }
            }

            // G. nume proprii scrise cu literă mică („Viața lui david copperfield” → „... David Copperfield”), dacă în carte apar mereu cu majusculă
            if (ctx != null)
            {
                for (int i = 1; i < toks.Count; i++)
                {
                    var t = toks[i];
                    if (t.Core.Length < 3 || !Regex.IsMatch(t.Core, @"^\p{Ll}+$")) continue;
                    if (ctx.CapitalizedNames.Contains(t.Core) && ctx.Count(t.Core) >= 2 && !DictKnows(t.Core, ctx))
                        t.Core = char.ToUpperInvariant(t.Core[0]) + t.Core.Substring(1);
                }
            }

            // H. titlurile românești se scriu cu literă mică după primul cuvânt: „Eseuri De Teodicee” → „Eseuri de teodicee”
            if (!keepCase && ctx != null && ctx.Lang == "ro" && toks.Count >= 3)
            {
                int capWords = toks.Count(t => t.Core.Length > 1 && char.IsUpper(t.Core[0]) && !(t.Core.Length > 1 && char.IsUpper(t.Core[1])));
                if (capWords == toks.Count(t => t.Core.Length > 1 && Regex.IsMatch(t.Core, @"^\p{L}")))
                {
                    for (int i = 1; i < toks.Count; i++)
                    {
                        var t = toks[i];
                        if (t.Core.Length < 2 || toks[i - 1].Trail.Contains(":") || toks[i - 1].Trail.Contains(".")) continue;
                        string low = t.Core.ToLower(CultureInfo.GetCultureInfo("ro-RO"));
                        if (FunctionWords.Contains(low) || (SpellLexicon.IsCorrect("ro", low) == true && !(ctx.CapitalizedNames.Contains(low))))
                            t.Core = low;
                    }
                }
            }

            string result = string.Join(" ", toks.Select(t => t.ToString()).Where(x => x.Length > 0));
            result = SanitizeChars(result);
            // un titlu nu se termină cu o prepoziție / conjuncție (bucată de frază)
            for (int guard = 0; guard < 3; guard++)
            {
                var m = Regex.Match(result, @"^(.{3,}?)[\s,;:]+(\p{L}+)$");
                if (!m.Success || !DanglingEndWords.Contains(m.Groups[2].Value) || m.Groups[1].Value.Split(' ').Length < 2) break;
                result = SanitizeChars(m.Groups[1].Value);
            }
            return result.Length > 0 ? result : SanitizeChars(original);
        }

        static string RepairInnerJunk(string core, RepairContext ctx)
        {
            var cands = new List<string>();
            string stripped = Regex.Replace(core, @"[^\p{L}\-'’]", "");
            cands.Add(stripped);
            // cifre citite în locul literelor
            string digitMap = core.Replace('0', 'o').Replace('1', 'l').Replace('5', 's').Replace('6', 'b').Replace('8', 'B').Replace('4', 'a').Replace('3', 'e');
            cands.Add(Regex.Replace(digitMap, @"[^\p{L}\-'’]", ""));
            cands.Add(Regex.Replace(core.Replace('1', 'i').Replace('0', 'o'), @"[^\p{L}\-'’]", ""));
            // semnul înlocuiește o literă
            foreach (char rep in "rilentcaou")
                cands.Add(Regex.Replace(core, @"(?<=\p{L})[^\p{L}\-'’](?=\p{L})", rep.ToString()));
            foreach (var c in cands.Distinct())
                if (c.Length >= 2 && IsKnownWord(c, ctx, true)) return c;
            if (stripped.Length >= 3)
            {
                string sug = BestSuggestion(stripped, ctx, s => !s.Contains(" ") && Lev(TextUtil.Fold(s), TextUtil.Fold(stripped)) <= 2);
                if (sug != null) return ApplyCase(stripped, sug);
            }
            return stripped.Length >= 2 ? stripped : null;
        }

        static string SplitGlued(string w, RepairContext ctx)
        {
            // tranziție literă mică → majusculă („andJeremy”)
            var camel = Regex.Match(w, @"^(\p{Ll}{2,})(\p{Lu}\p{L}+)$|^(\p{Lu}\p{Ll}+)(\p{Lu}\p{Ll}{2,})$");
            if (camel.Success)
            {
                string a = camel.Groups[1].Success && camel.Groups[1].Value.Length > 0 ? camel.Groups[1].Value : camel.Groups[3].Value;
                string b = camel.Groups[2].Success && camel.Groups[2].Value.Length > 0 ? camel.Groups[2].Value : camel.Groups[4].Value;
                if (IsKnownWord(a, ctx, true) && IsKnownWord(b, ctx, true)) return a + " " + b;
            }
            // sugestia dicționarului cu spațiu („Introduction to”)
            foreach (var l in LangsFor(ctx))
                foreach (var sug in SpellLexicon.Suggest(l, w, 4))
                    if (sug.Contains(" ") && string.Equals(sug.Replace(" ", ""), w, StringComparison.OrdinalIgnoreCase)
                        && sug.Split(' ').All(x => x.Length >= 4 || GlueWords.Contains(x)))   // nu „Metaphysic a”
                        return ApplyCase(w, sug);
            // tăietura în două cuvinte cunoscute, de preferat cu un cuvânt de legătură
            string best = null;
            int bestScore = 0;
            for (int k = 2; k <= w.Length - 2; k++)
            {
                string a = w.Substring(0, k), b = w.Substring(k);
                bool aFn = GlueWords.Contains(a), bFn = GlueWords.Contains(b);
                if ((a.Length < 4 && !aFn) || (b.Length < 4 && !bFn)) continue;
                if (!IsKnownWord(a, ctx, false) || !IsKnownWord(b, ctx, false)) continue;
                int score = Math.Min(a.Length, b.Length) + (aFn || bFn ? 6 : 0);
                if (score > bestScore) { bestScore = score; best = a + " " + b; }
            }
            if (best == null)
            {
                string f = TextUtil.Fold(w);
                for (int k = 3; k <= f.Length - 3; k++)
                {
                    string a = f.Substring(0, k), b = f.Substring(k);
                    if (!(GlueWords.Contains(a) || GlueWords.Contains(b))) continue;
                    if (!DictKnows(a, ctx) || !DictKnows(b, ctx)) continue;
                    best = ApplyCase(w, a) + " " + b;
                    break;
                }
            }
            return best;
        }

        static int NonAsciiLetters(string s)
        {
            int n = 0;
            foreach (char c in s) if (c > 127 && char.IsLetter(c)) n++;
            return n;
        }

        /// <summary>Aceleași litere, cu diacriticele care lipsesc (niciodată nu scoate diacritice: „Noûs” rămâne „Noûs”).</summary>
        static string AddDiacritics(string w, RepairContext ctx)
        {
            string fw = TextUtil.Fold(w);
            int have = NonAsciiLetters(w);
            string diac = BestSuggestion(w, ctx, s => !s.Contains(" ") && s != w && TextUtil.Fold(s) == fw && NonAsciiLetters(s) >= Math.Max(1, have));
            if (diac != null) return ApplyCase(w, diac);
            if (ctx != null)
            {
                string bf;
                if (ctx.BestByFold.TryGetValue(fw, out bf) && bf != fw && ctx.Count(bf) >= 2 && NonAsciiLetters(bf) > have) return ApplyCase(w, bf);
            }
            return null;
        }

        static string FixSingleWord(string w, bool firstWord, RepairContext ctx)
        {
            string fw = TextUtil.Fold(w);
            bool capitalized = char.IsUpper(w[0]);
            string diacFix = AddDiacritics(w, ctx);
            if (diacFix != null) return diacFix;
            // cuvântul apare la fel și în altă parte a cărții: nu e o greșeală de scanare („athonit”, „Voco”)
            if (ctx != null && ctx.Count(w) >= 2) return null;
            // numele proprii (majusculă în interiorul titlului) se corectează doar cu dovadă din carte
            bool properInside = capitalized && !firstWord;
            // numele proprii (majusculă în interiorul titlului) nu se „corectează” fără dovadă din carte
            int maxDist = fw.Length >= 8 ? 2 : fw.Length >= 4 ? 1 : 0;
            if (maxDist == 0) return null;
            string sug = BestSuggestion(w, ctx, s =>
            {
                if (s.Contains(" ")) return false;
                string fs = TextUtil.Fold(s);
                int dist = Lev(fs, fw);
                if (dist == 0 || dist > maxDist) return false;   // dist 0 = doar diacritice (tratat separat, fără a le scoate)
                bool inDoc = ctx != null && ctx.Count(s) >= 1;
                // fără dovadă din carte schimbăm doar confuziile OCR tipice (altfel „athonit” ar deveni „athonite”, „Enneade” → „Eneade”)
                return inDoc || (!properInside && IsOcrConfusion(fw, fs));
            });
            return sug != null ? ApplyCase(w, sug) : null;
        }

        /// <summary>Diferența e o confuzie tipică OCR (rn/m, cl/d, li/h, l/i/1, c/e, u/n, v/y, ii/ü).</summary>
        static bool IsOcrConfusion(string a, string b)
        {
            if (a == b) return false;
            string[][] pairs =
            {
                new[] { "rn", "m" }, new[] { "cl", "d" }, new[] { "li", "h" }, new[] { "l", "i" }, new[] { "c", "e" }, new[] { "u", "n" },
                new[] { "v", "y" }, new[] { "ii", "u" }, new[] { "vv", "w" }, new[] { "o", "a" }, new[] { "t", "f" }, new[] { "h", "b" }, new[] { "in", "m" }, new[] { "ri", "n" }, new[] { "e", "o" }, new[] { "i", "t" }, new[] { "f", "l" }
            };
            foreach (var p in pairs)
            {
                if (a.Replace(p[0], p[1]) == b || b.Replace(p[0], p[1]) == a) return true;
                if (a.Replace(p[1], p[0]) == b || b.Replace(p[1], p[0]) == a) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ 4. titluri care sunt de fapt fraze

        /// <summary>Textul pare o frază din corpul cărții, nu un titlu („HANNAH ARENDT s-a născut în 1906 la ...”).</summary>
        public static bool LooksLikeProse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return true;
            string t = SanitizeChars(s);
            var words = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            string last = words[words.Length - 1].Trim(',', ';', ':', '.', '"', '„', '”');
            if (words.Length >= 4 && DanglingEndWords.Contains(last)) return true;
            string f = TextUtil.Fold(t);
            if (words.Length >= 7 && Regex.IsMatch(f, @"\b(?:s-a|s-au|a fost|au fost|este|sunt|era|erau|avea|aveau|poate|trebuie|was|were|has been|have been|is a|born)\b")) return true;
            if (words.Length >= 14)
            {
                int fn = words.Count(w => FunctionWords.Contains(w.Trim(',', ';', ':', '.')));
                int lowerStart = words.Count(w => w.Length > 0 && char.IsLower(w[0]));
                if (fn >= words.Length * 0.45 && lowerStart >= words.Length * 0.7) return true;
            }
            // începe cu ghilimele închise / bucată de citat („Nimicul", cărora ...)
            if (Regex.IsMatch(t, @"^\p{L}+[""”],\s+\p{Ll}")) return true;
            return false;
        }

        // ------------------------------------------------------------ 5. nume de persoane

        static readonly Regex RolePrefixRx = new Regex(
            @"^(?:(?:edited|introduced|selected|compiled|revised)(?:\s+(?:and|&)\s+\w+)*(?:\s+(?:with|and)\s+(?:an?\s+)?(?:introduction|notes|preface|commentary))*\s+by|editor(?:s)?|ed\.|eds\.|ediție\s+îngrijită\s+de|îngrijită\s+de|de)\s+",
            RegexOptions.IgnoreCase);

        static readonly Regex OrgWordsRx = new Regex(
            @"\b(?:jstor|organization|organisation|review|journal|press|university|universitatea|institute|institutul|society|societatea|academy|academia|editura|publishing|publishers|library|biblioteca|works|opere|vol|volume|volumul|collection|colecția|colectia|series|seria|department|catedra|facultatea|faculty|ministry|ministerul|association|asociația|foundation|fundația|center|centre|centrul|magazine|revista|newspaper|archive|arhiva|team|staff|anonymous|anonim|unknown|necunoscut)\b",
            RegexOptions.IgnoreCase);

        /// <summary>Curăță un nume de autor (caractere-gunoi, roluri „Editor”, „Translated ... by”) și îl repară cu vocabularul cărții.</summary>
        public static string RepairPersonName(string name, RepairContext ctx)
        {
            string s = SanitizeChars(name ?? "");
            s = RolePrefixRx.Replace(s, "").Trim();
            // apostrof rătăcit în interiorul numelui („V'lădutescu”), dar păstrăm O'Neil / D'Arcy
            s = Regex.Replace(s, @"(?<=\b\p{Lu})['’](?=\p{Ll})", "");
            s = Regex.Replace(s, @"(?<=\p{Ll})['’](?=\p{Ll})", "");
            s = Regex.Replace(s, @"\s+", " ").Trim(' ', ',', ';', ':', '-', '–', '—');
            if (ctx == null) return s;
            var parts = s.Split(' ');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i];
                if (p.Length < 4 || !Regex.IsMatch(p, @"^\p{Lu}\p{Ll}+$")) continue;
                string low = p.ToLowerInvariant();
                if (ctx.Count(low) >= 2) continue;   // forma apare deja în carte
                // forma corectă din carte: aceeași fără diacritice sau la o literă distanță, scrisă cu majusculă de mai multe ori
                string fp = TextUtil.Fold(p);
                string best = null; int bestCount = 1;
                foreach (var cand in ctx.CapitalizedNames)
                {
                    if (Math.Abs(cand.Length - low.Length) > 1) continue;
                    string fc = TextUtil.Fold(cand);
                    int dist = fc == fp ? 0 : Lev(fc, fp);
                    if (dist > 1 || (dist == 1 && fp.Length < 6)) continue;
                    int c = ctx.Count(cand);
                    if (c > bestCount) { bestCount = c; best = cand; }
                }
                if (best != null && bestCount >= 3) parts[i] = ApplyCase(p, best);
            }
            return string.Join(" ", parts);
        }

        /// <summary>Șirul nu e nume de persoană: organizație, titlu de lucrare sau cuvinte de dicționar („Philosophical Review”, „Colinde Sfintei Liturghii”).</summary>
        public static bool LooksLikeNonPerson(string name, Func<string, bool> isFirstName)
        {
            string s = SanitizeChars(name ?? "");
            if (s.Length == 0) return true;
            if (Regex.IsMatch(s, @"^(?:translated|translation|traducere|tradus|trad\.|translator|traducător)\b", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(TextUtil.Fold(s), @"^(?:sfantul|sf\.|cuviosul|fericitul|sfintitul)\s")) return false;
            if (OrgWordsRx.IsMatch(s)) return true;
            if (Regex.IsMatch(s, @"\d")) return true;
            var toks = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim('.', ',')).Where(t => t.Length > 0).ToList();
            if (toks.Count == 0) return true;
            if (toks.Count >= 2 && toks.Any(t => Regex.IsMatch(t, @"^\p{Ll}{3,}$") && !Regex.IsMatch(t, @"^(?:de|da|di|du|von|van|der|den|del|la|le|y|e|ibn|bin|al)$"))) return true;
            // articol hotărât românesc la final de cuvânt de dicționar („Banchetul”, „Apărarea”) => nu e nume
            int articled = toks.Count(t => t.Length >= 5 && Regex.IsMatch(TextUtil.Fold(t), @"(?:ul|ului|lor|area|irea|ele|ilor)$") && IsDictionaryCommonWord(t));
            if (articled >= 1 && toks.Count >= 2 && !toks.Any(t => isFirstName != null && isFirstName(t))) return true;
            if (toks.Count >= 2 && toks.All(t => t.Length >= 2 && IsDictionaryCommonWord(t)) && !toks.Any(t => isFirstName != null && isFirstName(t))) return true;
            return false;
        }

        /// <summary>Cuvânt comun (nu nume propriu): dicționarul îl acceptă scris cu literă mică.</summary>
        static bool IsDictionaryCommonWord(string w)
        {
            string low = w.ToLowerInvariant();
            if (low.Length < 2) return false;
            foreach (var l in new[] { "ro", "en" })
            {
                var lowerOk = SpellLexicon.IsCorrect(l, low);
                if (lowerOk == true) return true;
            }
            return false;
        }
    }
}
