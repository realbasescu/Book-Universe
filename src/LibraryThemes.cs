using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BookDownloader
{
    /// <summary>
    /// Căutare tematică în biblioteca personală: fiecare lucrare primește teme din subiectele detectate (CIP / online),
    /// clasa CDU, titlu, subtitlu, serie și revistă, pe baza unui tezaur român–englez. O căutare liberă („etică”,
    /// „conștiință”, „time”) se extinde la toate cuvintele temei, deci găsește și „morală”, „utilitarism”, „ethics” etc.
    /// </summary>
    public static class LibraryThemes
    {
        public sealed class Theme
        {
            public string Name;
            public string[] Stems;   // prefixe fără diacritice, litere mici
        }

        public static readonly Theme[] All =
        {
            T("Etică și morală", "etic", "ethic", "moral", "moravur", "virtut", "virtue", "utilitar", "deontolog", "datori", "altruis", "binele", "good life", "fericir", "happiness", "vinovat", "responsabil", "dignit", "demnit", "idealism"),
            T("Filosofie politică și drept", "politic", "justit", "justice", "libertat", "liberty", "freedom", "drept", "rights", "democra", "liberal", "egalit", "equality", "statul", "state", "contract social", "guvern", "societat", "society", "putere", "power", "conditia umana", "human condition"),
            T("Metafizică și ontologie", "metafiz", "metaphys", "ontolog", "substant", "substance", "fiint", "being", "esent", "essence", "existent", "existence", "cauzal", "causa", "realitat", "reality", "lume", "world", "nimic", "nothing", "absolut", "teodice"),
            T("Filosofia timpului", "timp", "time", "temporal", "durat", "duration", "etern", "eternit", "time travel", "calatori in timp", "spatiu-timp", "space-time", "spacetime", "prezent", "trecut", "viitor", "future", "past"),
            T("Teoria cunoașterii (epistemologie)", "cunoast", "knowledge", "epistem", "adevar", "truth", "demonstrat", "proof", "scepti", "skeptic", "justific", "empiris", "empiric", "rationalis", "intelect", "understanding", "certitud", "certainty", "presupozit", "presupposit", "intuiti", "intuition"),
            T("Logică și gândire critică", "logic", "argument", "gandire critic", "critical thinking", "rationament", "reasoning", "silogism", "syllogism", "deduct", "induct", "falaci", "fallac", "dovad"),
            T("Filosofia minții și conștiință", "minte", "mintea", "mind", "constiint", "conscious", "cogniti", "cognition", "percept", "neuro", "creier", "brain", "self", "sinele", "eul", "suflet", "soul", "computation", "intention"),
            T("Filosofia limbajului", "limbaj", "language", "semant", "semnificat", "meaning", "sens", "referint", "reference", "naming", "numire", "words", "cuvant", "speech act", "act de vorbire", "pragmatic"),
            T("Filosofie antică (greacă și latină)", "antic", "antiq", "grec", "greek", "elen", "plato", "aristot", "socrat", "plotin", "stoic", "epictet", "seneca", "presocrat", "phaidon", "phaedo", "dialog", "enneade", "metafizica", "apararea", "republica", "banchet", "symposium", "criton"),
            T("Filosofie medievală și scolastică", "medieval", "scolast", "scholast", "aquin", "toma", "augustin", "boethius", "boetiu", "anselm", "patrist"),
            T("Filosofie modernă", "modern", "descartes", "cartezian", "cartesian", "leibniz", "spinoza", "kant", "locke", "hume", "berkeley", "iluminis", "enlightenment", "meditat", "monad", "rationalis", "intelectului omenesc", "critica ratiunii"),
            T("Fenomenologie și hermeneutică", "fenomenolog", "phenomenolog", "hermeneut", "husserl", "heidegger", "gadamer", "existential", "sartre", "interpretar", "interpretation", "subiect", "subject"),
            T("Estetică și artă", "estetic", "aesthetic", "arta", "artei", "art ", "of art", "frumos", "beauty", "muzic", "music", "pictur", "painting", "poetic", "sublim"),
            T("Religie și teologie", "teolog", "theolog", "relig", "biseric", "church", "papal", "papa", "ortodox", "catolic", "liturgh", "liturg", "sfant", "sfinti", "saint", "patrist", "crestin", "christian", "dumnezeu", "god", "rugaciun", "prayer", "colind", "athonit", "psaltic", "scriptur", "biblie", "bible", "evanghel", "gospel", "parinti", "fathers"),
            T("Știință și filosofia științei", "stiint", "science", "scientific", "fizic", "physics", "matemat", "mathemat", "einstein", "popper", "falsific", "metoda", "method", "teorie", "theory", "experiment", "probabil", "biolog", "evolut"),
            T("Psihologie, media și tehnologie", "psiholog", "psycholog", "media", "internet", "televiz", "television", "smartphone", "attention", "atenti", "technolog", "tehnolog", "digital", "well-being", "mental health", "sanatate mintal", "comportament", "behavio", "amusing", "shallows"),
            T("Literatură, roman și poezie", "roman", "novel", "literatur", "literary", "poezi", "poetry", "poem", "dickens", "proza", "fiction", "povest", "story", "stories", "nuvel", "teatru", "drama", "critica literar", "copperfield", "otiliei", "exhalation"),
            T("Istorie și biografie", "istor", "history", "histor", "secol", "century", "razboi", "war", "biograf", "biography", "autobiograf", "viata lui", "life of", "memori", "cronic", "chronicle"),
            T("Educație și studii academice", "curs", "course", "manual", "textbook", "introducere", "introduction", "companion", "anthology", "antologie", "disertat", "dissertation", "lucrare de licenta", "teza", "thesis", "seminar", "lectures", "prelegeri"),
            T("Consiliere și filosofie practică", "consiliere", "counsel", "intelepciun", "wisdom", "way of life", "mod de viata", "exercitii spirituale", "spiritual exercises", "terapie", "therapy", "arta de a trai", "art of living"),
        };

        static Theme T(string name, params string[] stems) { return new Theme { Name = name, Stems = stems }; }

        /// <summary>Clasele CDU principale (Clasificarea Zecimală Universală), după prima cifră / prefix.</summary>
        static readonly KeyValuePair<string, string>[] CduClasses =
        {
            new KeyValuePair<string, string>("16", "logică logic"),
            new KeyValuePair<string, string>("17", "etică morală ethics"),
            new KeyValuePair<string, string>("11", "metafizică ontologie metaphysics"),
            new KeyValuePair<string, string>("13", "filosofia minții spirit mind"),
            new KeyValuePair<string, string>("14", "sisteme filosofice philosophy"),
            new KeyValuePair<string, string>("15", "psihologie psychology"),
            new KeyValuePair<string, string>("1", "filosofie philosophy"),
            new KeyValuePair<string, string>("2", "religie teologie religion"),
            new KeyValuePair<string, string>("32", "politică politics"),
            new KeyValuePair<string, string>("34", "drept law"),
            new KeyValuePair<string, string>("3", "științe sociale society"),
            new KeyValuePair<string, string>("5", "științe naturale matematică science"),
            new KeyValuePair<string, string>("6", "științe aplicate tehnologie technology"),
            new KeyValuePair<string, string>("7", "artă estetică muzică art"),
            new KeyValuePair<string, string>("82", "literatură literature"),
            new KeyValuePair<string, string>("8", "limbă lingvistică literatură language"),
            new KeyValuePair<string, string>("9", "istorie geografie biografie history"),
        };

        static string Fold(string s) { return Relevance.Fold(s ?? ""); }

        /// <summary>Textul tematic al unei lucrări (subiectele contează dublu).</summary>
        public static string Haystack(LibraryEntry e)
        {
            var parts = new List<string>
            {
                e.Title, e.Subtitle, e.Series, e.Venue, e.DocumentType,
                string.Join(" ", e.Subjects ?? new List<string>()), string.Join(" ", e.Subjects ?? new List<string>()),
                e.AuthorsText
            };
            string cdu = (e.Cdu ?? "").Trim();
            if (cdu.Length > 0)
            {
                foreach (var kv in CduClasses)
                    if (cdu.StartsWith(kv.Key, StringComparison.Ordinal)) { parts.Add(kv.Value); break; }
            }
            return " " + Fold(string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)))) + " ";
        }

        static bool HasStem(string hay, string stem)
        {
            // potrivire la început de cuvânt: „etic” găsește „etica”, „etice”, dar nu „genetic”
            if (stem.Contains(" ")) return hay.Contains(" " + stem);
            int idx = 0;
            while ((idx = hay.IndexOf(stem, idx, StringComparison.Ordinal)) >= 0)
            {
                if (idx == 0 || !char.IsLetterOrDigit(hay[idx - 1])) return true;
                idx += stem.Length;
            }
            return false;
        }

        public static int ScoreTheme(string hay, Theme t)
        {
            int score = 0;
            foreach (var st in t.Stems)
                if (HasStem(hay, st)) score++;
            return score;
        }

        /// <summary>Temele unei lucrări (cele cu cel puțin o potrivire), cele mai puternice primele.</summary>
        public static List<Theme> ThemesOf(LibraryEntry e)
        {
            string hay = Haystack(e);
            return All.Select(t => new { t, s = ScoreTheme(hay, t) }).Where(x => x.s > 0).OrderByDescending(x => x.s).Select(x => x.t).ToList();
        }

        static string Stem(string w)
        {
            string f = Fold(w);
            // tăiem terminațiile frecvente (ro / en) ca „conștiința” să găsească „conștiinței”, „ethics” → „ethic”
            foreach (var suf in new[] { "ilor", "elor", "ului", "iile", "ia", "ii", "ie", "ea", "ei", "ul", "le", "lui", "ism", "ist", "ice", "ica", "ics", "ies", "es", "s", "e", "a", "i" })
                if (f.Length - suf.Length >= 4 && f.EndsWith(suf, StringComparison.Ordinal)) return f.Substring(0, f.Length - suf.Length);
            return f;
        }

        /// <summary>
        /// Scorul tematic al unei lucrări pentru o căutare liberă. Cuvintele căutării se extind la temele în care apar
        /// (ex.: „morală” → tema „Etică și morală” → „ethic”, „utilitar”, „virtut”…). 0 = nu se potrivește.
        /// </summary>
        public static int ScoreQuery(LibraryEntry e, string query, out string matchedTheme)
        {
            matchedTheme = null;
            string hay = Haystack(e);
            var words = Regex.Matches(Fold(query), @"[\p{L}\d\-]{3,}").Cast<Match>().Select(m => m.Value).ToList();
            if (words.Count == 0) return 0;
            int total = 0;
            foreach (var w in words)
            {
                string st = Stem(w);
                int best = HasStem(hay, st) ? 6 : 0;
                foreach (var t in All)
                {
                    bool queryInTheme = Fold(t.Name).Split(' ').Any(n => n.Length >= 4 && (n.StartsWith(st, StringComparison.Ordinal) || st.StartsWith(Stem(n), StringComparison.Ordinal)))
                                        || t.Stems.Any(s => s.Length >= 4 && (st.StartsWith(s, StringComparison.Ordinal) || (s.StartsWith(st, StringComparison.Ordinal) && st.Length >= 4)));
                    if (!queryInTheme) continue;
                    int s2 = ScoreTheme(hay, t);
                    if (s2 > 0 && 2 + s2 > best) { best = 2 + s2; matchedTheme = t.Name; }
                }
                if (best == 0) return 0;   // fiecare cuvânt al căutării trebuie să se regăsească (direct sau prin temă)
                total += best;
            }
            return total;
        }
    }
}
