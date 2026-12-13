using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BookDownloader
{
    /// <summary>
    /// Transformă textul liber din coloana „Author(s)” a LibGen într-o listă de nume.
    /// Port în C# al src/parsers/authors/ din totallynotdavid/books (licență MIT).
    /// </summary>
    public static class AuthorParser
    {
        const string L = "a-zа-яёA-ZА-ЯЁ";
        const string U = "A-ZА-ЯЁ";

        static readonly Regex NameSuffix = new Regex(@"^(?:jr|sr|ii|iii|iv|esq|phd|md)\.?$", RegexOptions.IgnoreCase);
        static readonly Regex NameTitle = new Regex(@"^(?:st|dr|prof|sir|rev|fr)\.?$", RegexOptions.IgnoreCase);
        static readonly Regex AndSplit = new Regex(@"\s+(?:and|&)\s+");
        static readonly Regex PeriodDetect = new Regex("([" + L + "]{3,})\\.\\s*(?=[" + U + "]|$)");
        static readonly Regex PeriodSplit = new Regex("([" + L + "]{3,})\\.\\s+");
        static readonly Regex TrailingPeriod = new Regex("([" + L + "]{3,})\\.\\s*$", RegexOptions.IgnoreCase);

        static readonly Dictionary<string, string> Abbreviations = new Dictionary<string, string>
        {
            { "coll.", "Collection" }, { "coll", "Collection" },
            { "ed.", "Editor" }, { "ed", "Editor" },
            { "eds.", "Editors" }, { "eds", "Editors" },
            { "comp.", "Compiler" }, { "comp", "Compiler" },
            { "trans.", "Translator" }, { "trans", "Translator" },
        };

        static readonly HashSet<string> BibliographicTerms =
            new HashSet<string>(new[] { "Collection", "Editor", "Editors", "Compiler", "Translator" });

        public static List<string> Parse(string authorText, string publisherFallback)
        {
            if (string.IsNullOrWhiteSpace(authorText)) return new List<string>();
            var processed = SplitAuthors(RemoveBrackets(authorText))
                .Select(ApplyTransforms)
                .Where(a => a.Length > 0)
                .ToList();
            return ApplyPublisherFallback(processed, publisherFallback);
        }

        static bool IsNameSuffix(string t) { return NameSuffix.IsMatch(t); }
        static bool IsNameTitle(string t) { return NameTitle.IsMatch(t); }

        static List<string> Clean(IEnumerable<string> parts)
        {
            return parts.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        // ---- strategii de separare (strategies.ts) ----
        static List<string> SplitAuthors(string text)
        {
            // 1. punct și virgulă
            if (text.Contains(";")) return Clean(text.Split(';'));

            // 2. nume separate prin punct
            if (!(text.Contains(" & ") || text.Contains(" and ")))
            {
                int count = PeriodDetect.Matches(text).Cast<Match>().Count(m => !IsNameTitle(m.Groups[1].Value));
                if (count >= 2)
                {
                    var parts = new List<string>();
                    int start = 0;
                    foreach (Match m in PeriodSplit.Matches(text))
                    {
                        if (IsNameTitle(m.Groups[1].Value)) continue;
                        int end = m.Index + m.Groups[1].Length;
                        if (end >= start) parts.Add(text.Substring(start, end - start));
                        start = m.Index + m.Length;
                    }
                    parts.Add(text.Substring(Math.Min(start, text.Length)));
                    return Clean(parts);
                }
            }

            // 3. virgulă + „and”
            if (text.Contains(",") && (text.Contains(", and ") || text.Contains(", & ")))
            {
                return Clean(text.Split(',').SelectMany(seg =>
                    (seg.Contains(" and ") || seg.Contains(" & ")) ? AndSplit.Split(seg) : new[] { seg }));
            }

            // 4. „and” / „&”
            if (text.Contains(" and ") || text.Contains(" & ")) return Clean(AndSplit.Split(text));

            // 5. virgulă
            if (text.Contains(","))
            {
                var parts = text.Split(',').Select(p => p.Trim()).ToList();
                if (parts.Count == 3)
                {
                    string last = parts[0], first = parts[1], third = parts[2];
                    if (last.Length == 0 || first.Length == 0 || third.Length == 0) return parts;
                    if (IsNameSuffix(third) || IsNameTitle(third)) return new List<string> { text };
                    return new List<string> { first + " " + last, third };
                }
                if (parts.Count == 2)
                {
                    int w0 = Regex.Split(parts[0], @"\s+").Length;
                    int w1 = Regex.Split(parts[1], @"\s+").Length;
                    if (w0 <= 3 && w1 <= 2) return new List<string> { text };
                }
                return parts;
            }

            return new List<string> { text };
        }

        // ---- transformări (transforms.ts) ----
        static string RemoveBrackets(string t) { return Regex.Replace(t, @"\s*\[.*?\]\s*", " ").Trim(); }
        static string RemoveParentheses(string t) { return Regex.Replace(t, @"\s*\(.*?\)\s*", " ").Trim(); }

        static string RemovePrefixes(string t)
        {
            t = Regex.Replace(t, @"^(By|Illustrated\s+By)\s+", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"^(Составитель\s*-|Русский\sТекст\s*-|Иллюстрации\s*-)\s*", "", RegexOptions.IgnoreCase);
            return t.Trim();
        }

        static string ExpandAbbreviations(string t)
        {
            string v;
            return Abbreviations.TryGetValue(t.ToLowerInvariant().Trim(), out v) ? v : t;
        }

        static string RemoveTrailingPeriod(string t) { return TrailingPeriod.Replace(t, "$1"); }

        static string ReverseLastNameFirst(string t)
        {
            if (!t.Contains(",")) return t;
            var parts = t.Split(',').Select(p => p.Trim()).ToList();
            if (parts.Any(p => p.Length == 0)) return t;
            if (parts.Count == 2) return parts[1] + " " + parts[0];
            if (parts.Count == 3)
            {
                if (IsNameSuffix(parts[2])) return parts[1] + " " + parts[0] + " " + parts[2];
                if (IsNameTitle(parts[2])) return parts[2] + " " + parts[1] + " " + parts[0];
            }
            return t;
        }

        static string CapitalizeWords(string t)
        {
            if (Regex.IsMatch(t, @"^https?://", RegexOptions.IgnoreCase)) return t;
            var words = Regex.Split(t, @"\s+");
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (i > 0 && i == words.Length - 1 && Regex.IsMatch(w, "^(?:ii|iii|iv)$", RegexOptions.IgnoreCase))
                {
                    words[i] = w.ToUpperInvariant();
                    continue;
                }
                if (w.Length == 0 || w.Contains(".")) continue;
                // Majusculele amestecate sunt intenționate (McNelly, DeVito).
                if (w != w.ToLowerInvariant() && w != w.ToUpperInvariant()) continue;
                words[i] = Regex.Replace(w.ToLowerInvariant(), "(^|['-])(.)",
                    m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
            }
            return string.Join(" ", words);
        }

        static string ApplyTransforms(string t)
        {
            t = RemoveBrackets(t);
            t = RemoveParentheses(t);
            t = RemovePrefixes(t);
            t = ExpandAbbreviations(t);
            t = RemoveTrailingPeriod(t);
            t = ReverseLastNameFirst(t);
            t = CapitalizeWords(t);
            return t.Trim();
        }

        // ---- cazuri speciale (special-cases.ts) ----
        static List<string> ApplyPublisherFallback(List<string> authors, string publisherFallback)
        {
            string publisher = Regex.Replace(publisherFallback ?? "", @",?\s*\d{4}.*$", "").Trim();
            if (publisher.Length == 0) return authors;
            var mapped = authors.Select(a => BibliographicTerms.Contains(a) ? publisher : a).ToList();
            var result = new List<string>();
            for (int i = 0; i < mapped.Count; i++)
            {
                if (mapped[i] != publisher || mapped.IndexOf(mapped[i]) == i) result.Add(mapped[i]);
            }
            return result;
        }
    }
}
