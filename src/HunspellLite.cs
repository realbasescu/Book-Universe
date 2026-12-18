using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MetadataDetector
{
    /// <summary>
    /// Cititor minimal pentru dicționarele Hunspell (.aff + .dic), cele folosite de LibreOffice/Firefox.
    /// Folosit doar ca rezervă, când Windows nu are dicționarul limbii (Windows nu citește dicționare Hunspell puse de noi).
    /// Acoperă: prefixe/sufixe (și combinate), sufixe duble, FLAG long/num/UTF-8, AF, NEEDAFFIX, FORBIDDENWORD, ONLYINCOMPOUND,
    /// ICONV, IGNORE, REP, TRY; cuvintele compuse (germană, maghiară...) sunt acceptate îngăduitor, din părți cunoscute.
    /// Fișierele dicționarelor nu sunt modificate: sunt citite așa cum au fost publicate de autorii lor.
    /// </summary>
    public sealed class HunspellLite
    {
        sealed class Affix
        {
            public char Flag;
            public bool Cross;
            public string Strip = "", Add = "";
            public string Cont = "";
            public Cond Condition;
        }

        /// <summary>Condiția unui afix („[^aeiou]y”, „.”): o listă de mulțimi de litere, verificată la capătul tulpinii.</summary>
        sealed class Cond
        {
            readonly string[] sets;
            readonly bool[] neg;
            public readonly bool Any;

            public Cond(string s)
            {
                var ls = new List<string>();
                var ln = new List<bool>();
                if (string.IsNullOrEmpty(s) || s == ".") { Any = true; sets = new string[0]; neg = new bool[0]; return; }
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == '[')
                    {
                        int j = s.IndexOf(']', i + 1);
                        if (j < 0) j = s.Length;
                        string inner = s.Substring(i + 1, Math.Max(0, j - i - 1));
                        bool n = inner.StartsWith("^", StringComparison.Ordinal);
                        if (n) inner = inner.Substring(1);
                        ls.Add(inner);
                        ln.Add(n);
                        i = j;
                    }
                    else if (c == '.') { ls.Add(null); ln.Add(false); }
                    else { ls.Add(c.ToString()); ln.Add(false); }
                }
                sets = ls.ToArray();
                neg = ln.ToArray();
            }

            bool At(int k, char c)
            {
                if (sets[k] == null) return true;
                bool inSet = sets[k].IndexOf(c) >= 0;
                return neg[k] ? !inSet : inSet;
            }

            public bool MatchEnd(string w)
            {
                if (Any) return true;
                if (w.Length < sets.Length) return false;
                int off = w.Length - sets.Length;
                for (int k = 0; k < sets.Length; k++) if (!At(k, w[off + k])) return false;
                return true;
            }

            public bool MatchStart(string w)
            {
                if (Any) return true;
                if (w.Length < sets.Length) return false;
                for (int k = 0; k < sets.Length; k++) if (!At(k, w[k])) return false;
                return true;
            }
        }

        enum FlagMode { Char, Long, Num, Utf8 }

        FlagMode flagMode = FlagMode.Char;
        readonly Dictionary<string, char> flagIds = new Dictionary<string, char>(StringComparer.Ordinal);
        char nextFlag = (char)1;
        readonly List<string> aliases = new List<string>();   // AF: 1 → flagurile primei linii
        readonly Dictionary<string, string> words = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, List<Affix>> sfx = new Dictionary<string, List<Affix>>(StringComparer.Ordinal);
        readonly Dictionary<string, List<Affix>> pfx = new Dictionary<string, List<Affix>>(StringComparer.Ordinal);
        readonly Dictionary<string, Cond> condCache = new Dictionary<string, Cond>(StringComparer.Ordinal);
        readonly List<KeyValuePair<string, string>> rep = new List<KeyValuePair<string, string>>();
        readonly List<KeyValuePair<string, string>> iconv = new List<KeyValuePair<string, string>>();
        int maxSfx, maxPfx;
        char needAffix, forbidden, onlyInCompound;
        bool compounds;
        int compoundMin = 3;
        string ignoreChars = "";
        string tryChars = "";

        public int WordCount { get { return words.Count; } }

        // ------------------------------------------------------------------ încărcare

        public static HunspellLite Load(string affPath, string dicPath)
        {
            var h = new HunspellLite();
            Encoding enc = DetectEncoding(affPath);
            h.ReadAff(File.ReadAllLines(affPath, enc));
            h.ReadDic(dicPath, enc);
            return h;
        }

        static Encoding DetectEncoding(string affPath)
        {
            // „SET ...” e scris cu litere ASCII, deci poate fi citit în orice codificare
            string set = "";
            foreach (var line in File.ReadLines(affPath, Encoding.GetEncoding(28591)))
            {
                string t = line.Trim();
                if (t.StartsWith("SET ", StringComparison.Ordinal)) { set = t.Substring(4).Trim().ToUpperInvariant(); break; }
            }
            try
            {
                switch (set.Replace("ISO-", "ISO").Replace("ISO_", "ISO"))
                {
                    case "": case "UTF-8": case "UTF8": return new UTF8Encoding(false);
                    case "ISO8859-1": return Encoding.GetEncoding(28591);
                    case "ISO8859-2": return Encoding.GetEncoding(28592);
                    case "ISO8859-3": return Encoding.GetEncoding(28593);
                    case "ISO8859-4": return Encoding.GetEncoding(28594);
                    case "ISO8859-5": return Encoding.GetEncoding(28595);
                    case "ISO8859-7": return Encoding.GetEncoding(28597);
                    case "ISO8859-9": return Encoding.GetEncoding(28599);
                    case "ISO8859-13": return Encoding.GetEncoding(28603);
                    case "ISO8859-15": return Encoding.GetEncoding(28605);
                    case "KOI8-R": return Encoding.GetEncoding(20866);
                    case "KOI8-U": return Encoding.GetEncoding(21866);
                    case "MICROSOFT-CP1251": case "CP1251": return Encoding.GetEncoding(1251);
                }
            }
            catch { }
            return new UTF8Encoding(false);
        }

        char FlagId(string token)
        {
            char c;
            if (flagIds.TryGetValue(token, out c)) return c;
            c = nextFlag++;
            if (nextFlag == '\uFFFF') nextFlag = (char)1;   // nu se întâmplă la dicționarele reale
            flagIds[token] = c;
            return c;
        }

        /// <summary>Flagurile scrise într-un fișier → câte un caracter intern pentru fiecare.</summary>
        string ParseFlags(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int alias;
            if (aliases.Count > 0 && int.TryParse(s, out alias))
                return alias >= 1 && alias <= aliases.Count ? aliases[alias - 1] : "";
            return ParseFlagsRaw(s);
        }

        string ParseFlagsRaw(string s)
        {
            var sb = new StringBuilder();
            switch (flagMode)
            {
                case FlagMode.Long:
                    for (int i = 0; i + 1 < s.Length; i += 2) sb.Append(FlagId(s.Substring(i, 2)));
                    if (s.Length % 2 == 1) sb.Append(FlagId(s.Substring(s.Length - 1)));
                    break;
                case FlagMode.Num:
                    foreach (var p in s.Split(',')) { string t = p.Trim(); if (t.Length > 0) sb.Append(FlagId(t)); }
                    break;
                default:
                    for (int i = 0; i < s.Length; i++)
                    {
                        if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length) { sb.Append(FlagId(s.Substring(i, 2))); i++; }
                        else sb.Append(FlagId(s[i].ToString()));
                    }
                    break;
            }
            return sb.ToString();
        }

        char SingleFlag(string s)
        {
            string f = ParseFlagsRaw(s);
            return f.Length > 0 ? f[0] : '\0';
        }

        static string[] Fields(string line)
        {
            return line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        void ReadAff(string[] lines)
        {
            // FLAG trebuie citit înaintea celorlalte (unele fișiere îl pun după AF/afixe)
            foreach (var raw in lines)
            {
                var f = Fields(raw);
                if (f.Length >= 2 && f[0] == "FLAG")
                {
                    string m = f[1].ToUpperInvariant();
                    flagMode = m == "LONG" ? FlagMode.Long : m == "NUM" ? FlagMode.Num : m == "UTF-8" ? FlagMode.Utf8 : FlagMode.Char;
                }
            }
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || line[0] == '#') continue;
                var f = Fields(line);
                if (f.Length == 0) continue;
                switch (f[0])
                {
                    case "AF":
                        if (f.Length >= 2)
                        {
                            int n;
                            if (aliases.Count == 0 && int.TryParse(f[1], out n) && f.Length == 2)
                            {
                                for (int k = 1; k <= n && i + k < lines.Length; k++)
                                {
                                    var g = Fields(lines[i + k]);
                                    aliases.Add(g.Length >= 2 && g[0] == "AF" ? ParseFlagsRaw(g[1]) : "");
                                }
                                i += n;
                            }
                        }
                        break;
                    case "NEEDAFFIX": case "PSEUDOROOT": if (f.Length >= 2) needAffix = SingleFlag(f[1]); break;
                    case "FORBIDDENWORD": if (f.Length >= 2) forbidden = SingleFlag(f[1]); break;
                    case "ONLYINCOMPOUND": if (f.Length >= 2) onlyInCompound = SingleFlag(f[1]); break;
                    case "COMPOUNDFLAG": case "COMPOUNDBEGIN": compounds = true; break;   // COMPOUNDRULE (engleza: „1st”) nu face compuse din cuvinte
                    case "COMPOUNDMIN": { int n; if (f.Length >= 2 && int.TryParse(f[1], out n)) compoundMin = Math.Max(1, n); } break;
                    case "IGNORE": if (f.Length >= 2) ignoreChars = f[1]; break;
                    case "TRY": if (f.Length >= 2) tryChars = f[1]; break;
                    case "REP":
                        if (f.Length >= 3) rep.Add(new KeyValuePair<string, string>(f[1].Replace('_', ' '), f[2].Replace('_', ' ')));
                        break;
                    case "ICONV":
                        if (f.Length >= 3) iconv.Add(new KeyValuePair<string, string>(f[1], f[2]));
                        break;
                    case "PFX":
                    case "SFX":
                        {
                            int n;
                            if (f.Length < 4 || !int.TryParse(f[3], out n)) break;
                            bool isSfx = f[0] == "SFX";
                            char flag = SingleFlag(f[1]);
                            bool cross = f[2] == "Y";
                            for (int k = 1; k <= n && i + k < lines.Length; k++)
                            {
                                var g = Fields(lines[i + k]);
                                if (g.Length < 4 || g[0] != f[0]) continue;
                                var a = new Affix { Flag = flag, Cross = cross };
                                a.Strip = g[2] == "0" ? "" : g[2];
                                string add = g[3];
                                int slash = add.IndexOf('/');
                                if (slash >= 0) { a.Cont = ParseFlags(add.Substring(slash + 1)); add = add.Substring(0, slash); }
                                a.Add = add == "0" ? "" : add;
                                string cond = g.Length >= 5 ? g[4] : ".";
                                Cond c;
                                if (!condCache.TryGetValue(cond, out c)) { c = new Cond(cond); condCache[cond] = c; }
                                a.Condition = c;
                                var map = isSfx ? sfx : pfx;
                                List<Affix> list;
                                if (!map.TryGetValue(a.Add, out list)) { list = new List<Affix>(); map[a.Add] = list; }
                                list.Add(a);
                                if (isSfx) maxSfx = Math.Max(maxSfx, a.Add.Length); else maxPfx = Math.Max(maxPfx, a.Add.Length);
                            }
                            i += n;
                        }
                        break;
                }
            }
        }

        void ReadDic(string path, Encoding enc)
        {
            bool first = true;
            foreach (var raw in File.ReadLines(path, enc))
            {
                if (first)
                {
                    first = false;
                    int cnt;
                    if (int.TryParse(raw.Trim().TrimStart('\uFEFF'), out cnt)) continue;
                }
                if (raw.Length == 0 || raw[0] == '\t' || raw[0] == '#') continue;
                string line = raw;
                int tab = line.IndexOf('\t');
                if (tab >= 0) line = line.Substring(0, tab);
                string word, flags = "";
                int slash = -1;
                for (int i = 1; i < line.Length; i++)
                    if (line[i] == '/' && line[i - 1] != '\\') { slash = i; break; }
                if (slash > 0)
                {
                    word = line.Substring(0, slash);
                    string rest = line.Substring(slash + 1);
                    int sp = rest.IndexOf(' ');
                    flags = ParseFlags(sp >= 0 ? rest.Substring(0, sp) : rest);
                }
                else
                {
                    int sp = line.IndexOf(' ');
                    // „cuvânt po:substantiv”: câmpurile morfologice au „:”; altfel spațiul face parte din cuvânt (rar)
                    word = sp > 0 && line.IndexOf(':', sp) > sp ? line.Substring(0, sp) : line.TrimEnd();
                }
                word = word.Replace("\\/", "/").Trim();
                if (word.Length == 0) continue;
                if (ignoreChars.Length > 0) word = StripIgnored(word);
                string old;
                if (words.TryGetValue(word, out old))
                {
                    // omonime: o formă fără flaguri speciale bate o formă interzisă / doar-în-compuse
                    words[word] = Merge(old, flags);
                }
                else words[word] = flags;
            }
        }

        string Merge(string a, string b)
        {
            bool aSpecial = Has(a, forbidden) || Has(a, needAffix) || Has(a, onlyInCompound);
            bool bSpecial = Has(b, forbidden) || Has(b, needAffix) || Has(b, onlyInCompound);
            string all = a + b;
            if (!aSpecial || !bSpecial)
                foreach (char f in new[] { forbidden, needAffix, onlyInCompound })
                    if (f != '\0') all = all.Replace(f.ToString(), "");
            return all;
        }

        static bool Has(string flags, char f) { return f != '\0' && flags.IndexOf(f) >= 0; }

        string StripIgnored(string w)
        {
            var sb = new StringBuilder(w.Length);
            foreach (char c in w) if (ignoreChars.IndexOf(c) < 0) sb.Append(c);
            return sb.ToString();
        }

        // ------------------------------------------------------------------ verificare

        string Normalize(string w)
        {
            foreach (var kv in iconv) if (w.IndexOf(kv.Key, StringComparison.Ordinal) >= 0) w = w.Replace(kv.Key, kv.Value);
            if (ignoreChars.Length > 0) w = StripIgnored(w);
            return w;
        }

        /// <summary>Cuvânt de sine stătător: rădăcina din dicționar (fără flaguri care o opresc) sau rădăcină + afixe.</summary>
        bool CheckExact(string w, bool inCompound)
        {
            string fl;
            if (words.TryGetValue(w, out fl))
            {
                if (Has(fl, forbidden)) return false;
                if (!Has(fl, needAffix) && (inCompound || !Has(fl, onlyInCompound))) return true;
            }
            return SuffixCheck(w, '\0', null, 0, inCompound) || PrefixCheck(w, inCompound);
        }

        bool RootHas(string root, char flag, Affix cross, string affixCont, bool inCompound)
        {
            string fl;
            if (!words.TryGetValue(root, out fl)) return false;
            if (Has(fl, forbidden)) return false;
            if (!inCompound && Has(fl, onlyInCompound)) return false;
            if (!Has(fl, flag)) return false;
            if (cross != null && !Has(fl, cross.Flag) && !Has(affixCont, cross.Flag)) return false;
            return true;
        }

        /// <summary>w = rădăcină + sufix (sau + sufix interior + sufix exterior, dacă depth = 0).</summary>
        bool SuffixCheck(string w, char outerFlag, Affix cross, int depth, bool inCompound)
        {
            int max = Math.Min(maxSfx, w.Length - 1);
            for (int len = 0; len <= max; len++)
            {
                List<Affix> list;
                if (!sfx.TryGetValue(w.Substring(w.Length - len), out list)) continue;
                string head = w.Substring(0, w.Length - len);
                foreach (var a in list)
                {
                    if (outerFlag != '\0' && !Has(a.Cont, outerFlag)) continue;
                    if (cross != null && !a.Cross) continue;
                    if (!inCompound && Has(a.Cont, onlyInCompound)) continue;
                    string root = head + a.Strip;
                    if (root.Length == 0 || !a.Condition.MatchEnd(root)) continue;
                    if (RootHas(root, a.Flag, cross, a.Cont, inCompound)) return true;
                    if (depth == 0 && cross == null && SuffixCheck(root, a.Flag, null, 1, inCompound)) return true;
                }
            }
            return false;
        }

        bool PrefixCheck(string w, bool inCompound)
        {
            int max = Math.Min(maxPfx, w.Length - 1);
            for (int len = 0; len <= max; len++)
            {
                List<Affix> list;
                if (!pfx.TryGetValue(w.Substring(0, len), out list)) continue;
                string tail = w.Substring(len);
                foreach (var a in list)
                {
                    if (!inCompound && Has(a.Cont, onlyInCompound)) continue;
                    string root = a.Strip + tail;
                    if (root.Length == 0 || !a.Condition.MatchStart(root)) continue;
                    if (RootHas(root, a.Flag, null, a.Cont, inCompound)) return true;
                    if (a.Cross && SuffixCheck(root, '\0', a, 1, inCompound)) return true;
                }
            }
            return false;
        }

        bool CheckCased(string w, bool inCompound)
        {
            if (CheckExact(w, inCompound)) return true;
            if (w.Length == 0) return false;
            string low = w.ToLowerInvariant();
            bool firstUpper = char.IsUpper(w[0]);
            if (!firstUpper) return false;
            // „Filosofie” la început de propoziție, „FILOSOFIE” în titluri
            if (low != w && CheckExact(low, inCompound)) return true;
            string cap = char.ToUpperInvariant(low[0]) + low.Substring(1);
            return cap != w && CheckExact(cap, inCompound);
        }

        readonly Dictionary<string, bool> compoundCache = new Dictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>Compus din 2–3 părți cunoscute („Erkenntnistheorie”, cu „s” de legătură). Îngăduitor: doar ca să nu „corectăm” compusele.</summary>
        bool CompoundCheck(string w, int parts)
        {
            if (parts > 3 || w.Length < compoundMin * 2 || w.Length > 60) return false;
            bool cached;
            string key = parts + "|" + w;
            if (compoundCache.TryGetValue(key, out cached)) return cached;
            int min = Math.Max(3, compoundMin);
            bool ok = false;
            for (int i = min; i <= w.Length - min && !ok; i++)
            {
                string left = w.Substring(0, i), right = w.Substring(i);
                bool leftOk = Part(left) || (left.Length > min && (left[left.Length - 1] == 's' || left[left.Length - 1] == '-') && Part(left.Substring(0, left.Length - 1)));
                if (!leftOk) continue;
                if (right.StartsWith("-", StringComparison.Ordinal)) right = right.Substring(1);
                if (right.Length < min) continue;
                ok = Part(right) || CompoundCheck(right, parts + 1);
            }
            if (compoundCache.Count > 20000) compoundCache.Clear();
            compoundCache[key] = ok;
            return ok;
        }

        bool Part(string p)
        {
            if (p.Length < 2) return false;
            if (CheckCased(p, true)) return true;
            string cap = char.ToUpperInvariant(p[0]) + p.Substring(1);   // „Haus|tür”: în germană substantivele sunt cu majusculă
            return cap != p && CheckExact(cap, true);
        }

        public bool Check(string word)
        {
            if (string.IsNullOrEmpty(word)) return false;
            string w = Normalize(word.Trim());
            if (w.Length == 0) return false;
            if (CheckCased(w, false)) return true;
            // apostroful tipografic / drept („l’homme”)
            if (w.IndexOf('\u2019') >= 0 && CheckCased(w.Replace('\u2019', '\''), false)) return true;
            if (w.IndexOf('\'') >= 0 && CheckCased(w.Replace('\'', '\u2019'), false)) return true;
            if (compounds && !w.Substring(1).Any(char.IsUpper) && CompoundCheck(w, 1)) return true;   // nu „andJeremy”
            if (w.IndexOf('-') > 0)
            {
                var segs = w.Split('-');
                if (segs.All(s => s.Length > 0 && CheckCased(s, false))) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ sugestii

        bool QuickCheck(string w)
        {
            return w.Length > 0 && CheckCased(w, false);
        }

        static char Fold(char c)
        {
            string d = c.ToString().Normalize(NormalizationForm.FormD);
            return d.Length > 0 && d[0] < 0x300 ? d[0] : c;
        }

        static string ApplyCaseOf(string model, string s)
        {
            if (s.Length == 0 || model.Length == 0) return s;
            bool allUp = model.Length > 1 && model.All(c => !char.IsLetter(c) || char.IsUpper(c));
            if (allUp) return s.ToUpperInvariant();
            if (char.IsUpper(model[0]) && char.IsLower(s[0])) return char.ToUpperInvariant(s[0]) + s.Substring(1);
            return s;
        }

        /// <summary>Sugestiile, cele mai probabile întâi (REP, o literă schimbată / lipsă / în plus / inversată, două cuvinte).</summary>
        public List<string> Suggest(string word, int max)
        {
            var res = new List<string>();
            if (string.IsNullOrEmpty(word) || word.Length > 40) return res;
            string w = Normalize(word.Trim());
            var seen = new HashSet<string>(StringComparer.Ordinal) { w };
            Func<string, bool> add = cand =>
            {
                if (res.Count >= max || !seen.Add(cand)) return res.Count >= max;
                bool ok;
                int sp = cand.IndexOf(' ');
                if (sp > 0) ok = cand.Split(' ').All(p => p.Length > 0 && QuickCheck(p));
                else ok = QuickCheck(cand);
                if (ok) res.Add(ApplyCaseOf(word, cand));
                return res.Count >= max;
            };
            string low = w.ToLowerInvariant();
            string basis = w;
            bool allUp = w.Length > 1 && w.All(c => !char.IsLetter(c) || char.IsUpper(c));
            if (allUp) basis = char.ToUpperInvariant(low[0]) + low.Substring(1);

            // 1. tabelul REP al dicționarului (greșelile tipice ale limbii)
            foreach (var kv in rep)
            {
                if (kv.Key.Length == 0) continue;
                int idx = basis.IndexOf(kv.Key, StringComparison.Ordinal);
                while (idx >= 0)
                {
                    if (add(basis.Substring(0, idx) + kv.Value + basis.Substring(idx + kv.Key.Length))) return res;
                    idx = basis.IndexOf(kv.Key, idx + 1, StringComparison.Ordinal);
                }
            }
            // doar literele mici din TRY (majuscula se pune după poziție); fără cratimă / punct
            var tcb = new StringBuilder();
            foreach (char c in tryChars.Length > 0 ? tryChars : "eaiotnrslcudmpbgfvhzjkwyqx")
                if (char.IsLetter(c) && !char.IsUpper(c) && tcb.ToString().IndexOf(c) < 0) tcb.Append(c);
            string tc = tcb.ToString();
            // 2a. numele proprii scrise cu literă mică („bucurești” → „București”)
            if (char.IsLower(basis[0]) && add(char.ToUpperInvariant(basis[0]) + basis.Substring(1))) return res;
            // 2. o literă înlocuită (inclusiv diacriticele: „umana” → „umană”)
            for (int i = 0; i < basis.Length; i++)
                foreach (char c in tc)
                {
                    if (c == basis[i]) continue;
                    char cc = char.IsUpper(basis[i]) ? char.ToUpperInvariant(c) : c;
                    if (add(basis.Substring(0, i) + cc + basis.Substring(i + 1))) return res;
                }
            // 2b. până la trei diacritice greșite sau lipsă („Parințî” → „Părinți”, „phenomenologie” → „phénoménologie”)
            var family = new Dictionary<char, List<char>>();
            foreach (char c in tc)
            {
                char b = Fold(c);
                if (b == c) continue;
                List<char> l;
                if (!family.TryGetValue(b, out l)) { l = new List<char> { b }; family[b] = l; }
                l.Add(c);
            }
            var pos = new List<int>();
            for (int i = 0; i < basis.Length && pos.Count < 10; i++)
                if (family.ContainsKey(Fold(char.ToLowerInvariant(basis[i])))) pos.Add(i);
            Func<char[], int, char, bool> put = (arr, i, c) =>
            {
                char cur = arr[i];
                arr[i] = char.IsUpper(basis[i]) ? char.ToUpperInvariant(c) : c;
                return arr[i] != cur;
            };
            Func<int, List<char>> alts = i => family[Fold(char.ToLowerInvariant(basis[i]))].Where(c => c != char.ToLowerInvariant(basis[i])).ToList();
            var variants = new List<string>();   // cu 1–2 diacritice schimbate, pentru pasul 2c
            var multi = new List<string>();
            for (int x = 0; x < pos.Count; x++)
                foreach (char cx in alts(pos[x]))
                {
                    var a1 = basis.ToCharArray(); put(a1, pos[x], cx);
                    variants.Add(new string(a1));
                    for (int y = x + 1; y < pos.Count; y++)
                        foreach (char cy in alts(pos[y]))
                        {
                            var a2 = (char[])a1.Clone(); put(a2, pos[y], cy);
                            string v2 = new string(a2);
                            variants.Add(v2);
                            multi.Add(v2);
                            for (int z = y + 1; z < pos.Count && pos.Count <= 8; z++)
                                foreach (char cz in alts(pos[z]))
                                {
                                    var a3 = (char[])a2.Clone(); put(a3, pos[z], cz);
                                    multi.Add(new string(a3));
                                }
                        }
                }
            // OCR-ul pierde de obicei diacritice: întâi formele cu mai multe diacritice („Părinți” înaintea lui „Părinti”)
            foreach (var m in multi.Select((v, i) => new { v, i }).OrderByDescending(o => o.v.Count(ch => ch > 127)).ThenBy(o => o.i))
                if (add(m.v)) return res;
            // 2c. o literă greșită + diacritice („bisericestr” → „bisericești”, „sttintifica” → „științifica”): doar dacă nu am găsit nimic
            if (res.Count == 0 && basis.Length >= 5 && variants.Count <= 400)
                foreach (var v in variants)
                    for (int i = 0; i < v.Length; i++)
                        foreach (char c in tc)
                        {
                            if (c == char.ToLowerInvariant(v[i])) continue;
                            char cc = char.IsUpper(v[i]) ? char.ToUpperInvariant(c) : c;
                            if (add(v.Substring(0, i) + cc + v.Substring(i + 1))) return res;
                        }
            // 3. două litere inversate
            for (int i = 0; i + 1 < basis.Length; i++)
            {
                if (basis[i] == basis[i + 1]) continue;
                var arr = basis.ToCharArray();
                char t = arr[i]; arr[i] = arr[i + 1]; arr[i + 1] = t;
                if (add(new string(arr))) return res;
            }
            // 4. o literă în plus
            for (int i = 0; i < basis.Length && basis.Length > 2; i++)
                if (add(basis.Remove(i, 1))) return res;
            // 5. o literă lipsă
            for (int i = 0; i <= basis.Length; i++)
                foreach (char c in tc)
                    if (add(basis.Insert(i, c.ToString()))) return res;
            // 5b. două greșeli, dintre cele tipice OCR-ului: o literă lipsă + o vocală / diacritică lipsă sau greșită
            //     („Prsupoiile” → „Presupozițiile”, „Știntifică” → „Științifică”); doar dacă nu am găsit nimic altceva
            if (res.Count == 0 && basis.Length >= 6 && basis.Length <= 16)
            {
                string drop = new string(tc.Where(c => "aeiou".IndexOf(Fold(c)) >= 0 || Fold(c) != c).Distinct().ToArray());
                var firsts = new List<string>();
                for (int i = 0; i <= basis.Length; i++)
                    foreach (char c in tc) firsts.Add(basis.Insert(i, c.ToString()));
                firsts.AddRange(variants);
                foreach (var f1 in firsts)
                {
                    for (int i = 0; i <= f1.Length; i++)
                        foreach (char c in drop)
                            if (add(f1.Insert(i, c.ToString()))) return res;
                    for (int i = 0; i < f1.Length; i++)
                    {
                        List<char> fam;
                        char low1 = char.ToLowerInvariant(f1[i]);
                        if (!family.TryGetValue(Fold(low1), out fam)) continue;
                        foreach (char c in fam)
                        {
                            if (c == low1) continue;
                            char cc = char.IsUpper(f1[i]) ? char.ToUpperInvariant(c) : c;
                            if (add(f1.Substring(0, i) + cc + f1.Substring(i + 1))) return res;
                        }
                    }
                    if (res.Count > 0) return res;   // prima potrivire e cea mai probabilă; nu mai căutăm altele
                }
            }
            // 6. două cuvinte lipite („Introductionto”)
            for (int i = 1; i < basis.Length; i++)
                if (add(basis.Substring(0, i) + " " + basis.Substring(i))) return res;
            return res;
        }
    }
}
