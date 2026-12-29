using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataDetector
{
    /// <summary>Ce spune foaia de gardă JSTOR despre lucrare (titlu, autori, revistă, an…).</summary>
    public sealed class JstorInfo
    {
        public string Kind = "";           // modern | clasic | capitol | inceput (Early Journal Content, fără date)
        public string Title = "";
        public readonly List<string> Authors = new List<string>();
        public int? Year;
        public string Journal = "";
        public string Volume = "";
        public string Publisher = "";
        public string StableId = "";
        public string Doi = "";
        public bool FromOcr;
        /// <summary>Titlul vine din datele tipărite pe foaia de gardă (sigur), nu dedus din prima pagină a articolului.</summary>
        public bool TitleFromCover;
        public string AuthorSource = "Foaie JSTOR";
        public bool HasTitle { get { return !string.IsNullOrEmpty(Title); } }
        public bool IsChapter { get { return Kind == "capitol"; } }
    }

    /// <summary>
    /// Articolele descărcate de pe JSTOR au în față o pagină adăugată de JSTOR. Ea nu e pagina de titlu a lucrării: fie dă
    /// datele exacte (titlu, „Author(s):”, „Source:”), fie — la „Early Journal Content” — nu spune nimic despre articol.
    /// Aici o recunoaștem, îi citim datele și o scoatem din analiza obișnuită.
    /// </summary>
    public static class JstorCover
    {
        const RegexOptions Ic = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        // „J” din siglă lipsește des la OCR („STOR”); „jstor.org” apare și în note, deci cerem formulele fixe ale JSTOR
        static readonly Regex MarkerRx = new Regex(
            @"your\s+use\s+of\s+the\s+jstor|early\s+journal\s+content|jstor\s+is\s+(?:a\s+not|a\s+digital|an\s+independent)|collaborating\s+with\s+jstor|" +
            @"stable\s+url\s*:?\s*\S*jstor|[l1i]inks\.jstor\.org/sici|jstor'?s\s+terms\s+and\s+conditions|jstor\s+transmission", Ic);

        static readonly Regex EarlyRx = new Regex(@"early\s+journal\s+content", Ic);

        /// <summary>Rânduri puse de JSTOR pe fiecare pagină sau pe foaia de gardă; niciodată titlul lucrării.</summary>
        static readonly Regex BoilerplateRx = new Regex(
            @"^\W*(?:this\s+content\s+downloaded\s+(?:from|by)|all\s+use\s+subject\s+to|early\s+journal\s+content|your\s+use\s+of\s+the\s+jstor|" +
            @"jstor\s+is\s+a|https?://(?:www\.|about\.|[l1i]inks\.)?jstor\.org|stable\s+url\s*:|linked\s+references\s+are\s+available)", Ic);

        static readonly Regex LogoRx = new Regex(@"^\W*(?:J?\s?S\s?T\s?O\s?R\W?[A-Z®]?|J)\W*$");

        // OCR-ul și unele fonturi pierd o paranteză: „Author(s :”, „Reviewed work(s :”
        const string LAuthor = @"(?:Chapter\s+)?Author\s*[\(\[]?\s*s?\s*[\)\]]?\s*:";
        const string LReviewed = @"Reviewed\s+Works?\s*[\(\[]?\s*s?\s*[\)\]]?\s*:";
        const string LReviewBy = @"Review(?:ed)?\s+by\s*:";
        const string LSource = @"Source\s*:";
        const string LPublished = @"Published\s+by\s*:";
        const string LStable = @"Stable\s+URL\s*:";
        const string LAccessed = @"Accessed\s*:";
        const string LOther = @"(?:Chapter\s+Title|Book\s+Title|Book\s+Subtitle|Book\s+Author\s*[\(\[]?s?[\)\]]?|Book\s+Editor\s*[\(\[]?s?[\)\]]?)\s*:";
        const string LTail = @"(?:Your\s+use\s+of\s+the\s+JSTOR|JSTOR\s+is\s+a|REFERENCES\b|Linked\s+references|This\s+content\s+(?:downloaded|is\s+licensed)|\S+(?:\s+\S+){0,14}\s+(?:is|are)\s+collaborating\s+with\s+JSTOR)";
        static readonly string AnyLabel = "(?:" + string.Join("|", new[] { LAuthor, LReviewed, LReviewBy, LSource, LPublished, LStable, LAccessed, LOther, LTail }) + ")";

        // „The Philosophical Review, Vol. 48, No. 5. (Sep., 1939), pp. 472-491.”; în 2003 și „Noûs, Volume 13, Issue 4 (Nov., 1979), 455-476.”
        static readonly Regex ClassicSourceRx = new Regex(
            @"^(?<j>\p{Lu}.{2,140}?),\s*(?:[\p{L}\d\.]+\s+Ser(?:ies|\.)\s*,?\s*)?(?:Vol(?:ume)?|Bd|T|Tome|Jahrg)\.?\s*(?<v>[\dIVXLCivxlc]+).{0,120}?\(?[^()]{0,40}?(?<y>1[5-9]\d\d|20[0-3]\d)[^()]{0,24}(?:\)?\s*[,\.]?\s*pp?\.\s*[\divxlc]|\)\s*,\s*\d)", Ic | RegexOptions.Singleline);

        public static bool IsBoilerplate(string line)
        {
            return !string.IsNullOrEmpty(line) && (BoilerplateRx.IsMatch(line) || Regex.IsMatch(line, @"^\W*jstor(?:\s*\(organization\))?\W*$", Ic));
        }

        /// <summary>Recunoaște un document JSTOR, scoate foaia de gardă și rândurile JSTOR din paginile citite. null = nu e de pe JSTOR.</summary>
        public static JstorInfo Extract(DocumentExtract doc, Func<string, bool> isPerson, List<string> trace)
        {
            var cover = doc.Pages.FirstOrDefault(p => p.PageIndex <= 1 && !p.IsBackMatter && IsCover(p));
            // rândurile „This content downloaded from…” apar pe toate paginile și strică antetele recurente
            foreach (var p in doc.Pages)
                if (p != cover) p.Lines.RemoveAll(l => IsBoilerplate(l.Text));
            if (cover == null) return null;

            JstorInfo info;
            try { info = ParseCover(cover, isPerson); }
            catch (Exception ex) { info = new JstorInfo(); trace.Add("[JSTOR] Foaia de gardă nu a putut fi citită: " + ex.Message); }
            info.FromOcr = cover.Lines.Count(l => l.FromOcr) * 2 > cover.Lines.Count;
            doc.Pages.RemoveAll(p => p.PageIndex == cover.PageIndex);

            // ID-ul stabil: foaia de gardă, adresa de descărcare (archive.org/details/jstor-2178199) sau numele dat de JSTOR („2183681.pdf”)
            if (string.IsNullOrEmpty(info.StableId))
            {
                var um = Regex.Match(doc.SourceUrl ?? "", @"(?:jstor\.org/stable/(?:pdf/)?|/jstor-)(\d{4,10})\b", Ic);
                var nm = Regex.Match(Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(doc.OriginalFileName) ? doc.FileName ?? "" : doc.OriginalFileName), @"^(?:jstor[-_ ]?)?(\d{5,9})(?:\s*\(\d+\))?$", Ic);
                info.StableId = um.Success ? um.Groups[1].Value : nm.Success ? nm.Groups[1].Value : "";
            }
            if (string.IsNullOrEmpty(info.Doi) && Regex.IsMatch(info.StableId, @"^\d{4,10}$")) info.Doi = "10.2307/" + info.StableId;

            trace.Add("[JSTOR] Foaie de gardă (" + info.Kind + "): Titlu=\"" + info.Title + "\", Autori=\"" + string.Join(", ", info.Authors) + "\", An="
                + (info.Year.HasValue ? info.Year.Value.ToString(CultureInfo.InvariantCulture) : "?") + ", Revista=\"" + info.Journal + "\", ID=" + info.StableId);
            return info;
        }

        /// <summary>Documentul are în față foaia adăugată de JSTOR? (ajunge citită prima pagină)</summary>
        public static bool HasCover(DocumentExtract doc)
        {
            return doc != null && doc.Pages.Any(p => p.PageIndex <= 1 && !p.IsBackMatter && IsCover(p));
        }

        static bool IsCover(PageSample p)
        {
            if (p.Lines.Count < 4 || p.Lines.Count > 60) return false;
            string t = string.Join("\n", p.Lines.Select(l => l.Text));
            if (!MarkerRx.IsMatch(t)) return false;
            // o pagină obișnuită poate purta doar rândul de subsol JSTOR; foaia de gardă are formulele ei în corpul paginii
            return EarlyRx.IsMatch(t) || Regex.IsMatch(t, LStable, Ic) || Regex.IsMatch(t, @"your\s+use\s+of\s+the\s+jstor|[l1i]inks\.jstor\.org/sici", Ic);
        }

        static JstorInfo ParseCover(PageSample cover, Func<string, bool> isPerson)
        {
            var info = new JstorInfo();
            // OCR-ul întoarce uneori rândurile amestecate („Source: … (Jul.,” și abia peste 4 rânduri „1995), pp. 345-381”)
            // foile din 2003 au entități HTML nedecodate („No&ucirc;s”)
            foreach (var l in cover.Lines) if (l.Text.IndexOf('&') >= 0) l.Text = System.Net.WebUtility.HtmlDecode(l.Text);
            var lines = SortRows(cover.Lines).Where(l => !LogoRx.IsMatch(l.Text.Trim())).ToList();
            string flat = TextUtil.CollapseWs(string.Join(" ", lines.Select(l => l.Text)));

            var idM = Regex.Match(flat, @"jstor\s*\.\s*org\s*/\s*stable\s*/\s*(?:pdf/)?(?:(10\.\d{4,9}/[^\s\?]+)|([\w\.]+))", Ic);
            if (idM.Success)
            {
                if (idM.Groups[1].Success)
                {
                    info.Doi = idM.Groups[1].Value.TrimEnd('.', ',', ';');
                    var tail = Regex.Match(info.Doi, @"^10\.2307/(\d{4,10})$");
                    if (tail.Success) info.StableId = tail.Groups[1].Value;
                }
                else info.StableId = Regex.Match(idM.Groups[2].Value, @"^\d{4,10}|^j\.\w+").Value;
            }

            if (EarlyRx.IsMatch(flat) && !Regex.IsMatch(flat, LAuthor + "|" + LSource, Ic)) { info.Kind = "inceput"; return info; }

            string source = Field(flat, LSource), published = Field(flat, LPublished);
            string bookTitle = Field(flat, @"Book\s+Title\s*:");
            if (!string.IsNullOrEmpty(bookTitle) || Regex.IsMatch(flat, @"Chapter\s+Title\s*:", Ic))
            {
                info.Kind = "capitol";
                info.Title = CleanTitle(Field(flat, @"Chapter\s+Title\s*:"));
                AddAuthors(info, Field(flat, LAuthor), isPerson);
                if (info.Authors.Count == 0) AddAuthors(info, Field(flat, @"Book\s+Author\s*[\(\[]?s?[\)\]]?\s*:"), isPerson);
                info.Journal = CleanTitle(bookTitle);
                info.Year = LastYear(published);
                info.Publisher = Regex.Replace(published, @"\s*[\(;,]?\s*\(?(?:1[5-9]|20)\d\d\)?.*$", "").Trim();
                info.TitleFromCover = info.HasTitle;
                return info;
            }

            if (!string.IsNullOrEmpty(source) || Regex.IsMatch(flat, LAuthor, Ic))
            {
                info.Kind = "modern";
                ReadSource(info, source);
                info.Publisher = published;
                info.Title = CleanTitle(TitleBeforeLabels(lines, published + " " + source));
                AddAuthors(info, Field(flat, LAuthor), isPerson);
                string reviewed = Field(flat, LReviewed), reviewer = Field(flat, LReviewBy);
                if (info.Authors.Count == 0) AddAuthors(info, reviewer, isPerson);
                if ((!info.HasTitle || Regex.IsMatch(info.Title, @"^(?:Review|Book\s+Review|\W*untitled\W*|Review\s*:?\s*\W*untitled\W*)$", Ic)) && reviewed.Length > 3)
                    info.Title = "Review of " + CleanTitle(reviewed);
                info.TitleFromCover = info.HasTitle;
                return info;
            }

            // foaia veche: titlu / autor / „Revista, Vol. X, No. Y. (Luna, An), pp. …”
            // (întâi pe un singur rând: altfel autorul de deasupra s-ar lipi de numele revistei)
            for (int take = 1; take <= 3; take++)
            {
                for (int i = 1; i + take <= lines.Count && i <= 9; i++)
                {
                    string joined = TextUtil.CollapseWs(string.Join(" ", lines.Skip(i).Take(take).Select(l => l.Text)));
                    if (Regex.IsMatch(joined, LStable, Ic)) continue;
                    var sm = ClassicSourceRx.Match(joined);
                    if (!sm.Success) continue;
                    info.Kind = "clasic";
                    ReadSource(info, joined);
                    var head = lines.Take(i).Select(l => l.Text.Trim()).Where(t => t.Length > 0).ToList();
                    if (head.Count >= 2 && LooksLikeAuthors(head[head.Count - 1], isPerson))
                    {
                        AddAuthors(info, head[head.Count - 1], isPerson);
                        head.RemoveAt(head.Count - 1);
                    }
                    string t0 = CleanTitle(string.Join(" ", head));
                    var rev = Regex.Match(t0, @"^Review\s*:?\s*\W*untitled\W*\s*Reviewed\s+Works?\s*[\(\[]?s?[\)\]]?\s*:\s*(.+)$", Ic);
                    info.Title = rev.Success ? "Review of " + CleanTitle(rev.Groups[1].Value) : t0;
                    info.TitleFromCover = info.HasTitle;
                    return info;
                }
            }
            return info;
        }

        static List<TextLine> SortRows(List<TextLine> src)
        {
            // rânduri (aceeași înălțime pe pagină) de sus în jos, apoi de la stânga la dreapta; fără poziții păstrăm ordinea din fișier
            if (src.Count(l => l.Y > 0) * 2 < src.Count) return src.ToList();
            return src.OrderBy(l => l.Y).ThenBy(l => l.X).ToList();
        }

        /// <summary>Textul de după o etichetă, până la următoarea etichetă JSTOR.</summary>
        static string Field(string flat, string label)
        {
            var m = Regex.Match(flat, label + @"\s*(.*?)(?=\s*" + AnyLabel + @"|$)", Ic);
            return m.Success ? m.Groups[1].Value.Trim(' ', '.', ',', ';', ':') : "";
        }

        static string TitleBeforeLabels(List<TextLine> lines, string publisherAndSource)
        {
            var head = new List<TextLine>();
            string last = "";
            foreach (var l in lines)
            {
                var m = Regex.Match(l.Text, AnyLabel, Ic);
                if (m.Success) { last = l.Text.Substring(0, m.Index).Trim(); if (last.Length > 1) head.Add(new TextLine { Text = last, Y = l.Y, Height = l.Height, YRatio = l.YRatio }); break; }
                head.Add(l);
            }
            // primul rând e adesea societatea care editează revista („Mind Association”), despărțită de titlu printr-un spațiu mare
            string ps = Compact(publisherAndSource);
            while (head.Count >= 2)
            {
                string h = Compact(head[0].Text);
                bool named = h.Length >= 4 && ps.Contains(h);
                bool societyish = Regex.IsMatch(head[0].Text, @"(?:\b(?:Association|Society|Inc|Press|University|Institute|Foundation|Academy|Council|College|Trust|Committee|Verlag|GmbH|Ltd)\b\.?|Review|Journal)\s*$", Ic);
                double gap = head[1].YRatio - head[0].YRatio;
                double pitch = head.Count >= 3 ? head[2].YRatio - head[1].YRatio : 0.017;
                if (!named && !(societyish && gap > 0.03 && gap > pitch * 1.6)) break;
                head.RemoveAt(0);
            }
            return string.Join(" ", head.Select(l => l.Text.Trim()));
        }

        static string Compact(string s) { return Regex.Replace(TextUtil.Fold(s ?? ""), @"[^a-z0-9]", ""); }

        static void ReadSource(JstorInfo info, string source)
        {
            if (string.IsNullOrEmpty(source)) return;
            string s = TextUtil.CollapseWs(source);
            int pp = Regex.Match(s, @",?\s*\bpp?\.\s*[\divxlcS]|(?<=\d\d\d\d\s?\)),\s*\d", Ic).Index;
            string noPages = pp > 0 ? s.Substring(0, pp) : s;
            info.Year = LastYear(noPages);
            var vm = Regex.Match(noPages, @"\b(?:[Vv]ol(?:ume)?|Bd|T|Tome)\.?\s*([\dIVXLCivxlc]{1,7})\b", RegexOptions.CultureInvariant);
            if (vm.Success) info.Volume = vm.Groups[1].Value.ToUpperInvariant();
            info.Journal = Regex.Replace(noPages,
                @",\s*(?:(?:New|Old|First|Second|Third|Fourth|Fifth|Sixth|\d+(?:st|nd|rd|th))\s+Ser(?:ies|\.)|[Vv]ol(?:ume)?\b|No\b|Nos\b|Bd\b|T\.|Tome\b|\d+\.?\s*(?:e|re|er|ème|\.)?\s*(?:Ann[ée]e|Jahrg|H\.|Bd)|Ann[ée]e|Jahrg|Part\b|Supplement\b|Fasc|Issue\b|" +
                @"(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec|Spring|Summer|Autumn|Fall|Winter|Januar|Februar)[\p{L}\.]*|\(?\s*(?:1[5-9]|20)\d\d).*$", "", RegexOptions.CultureInvariant)
                .Trim(' ', ',', '.', '(');
        }

        static int? LastYear(string s)
        {
            int? y = null;
            foreach (Match m in Regex.Matches(s ?? "", @"(?<!\d)(1[5-9]\d\d|20[0-3]\d)(?!\d)")) y = int.Parse(m.Value, CultureInfo.InvariantCulture);
            return y;
        }

        static string CleanTitle(string t)
        {
            t = TextUtil.CollapseWs(t);
            // nota de subsol lipită de titlu („Fatalism1”, „… of Time*”)
            t = Regex.Replace(t, @"(?<=\p{L}{3})\s?[\*†‡]+$|(?<=\p{L}{4})[¹²³]$", "");
            return t.Trim(' ', ',', ';', ':', '.', '·', '|').Trim();
        }

        static IEnumerable<string> SplitAuthors(string raw)
        {
            string r = TextUtil.CollapseWs(raw);
            r = Regex.Replace(r, @"\s*,?\s+(?:et\s+al\.?|and\s+others)\s*$", "", Ic);
            foreach (var part in Regex.Split(r, @"\s*;\s*|\s*,?\s+(?:and|und|et|y|&)\s+|\s*,\s*(?!\s*(?:Jr|Sr|II|III|IV)\b)", Ic))
            {
                string p = Regex.Replace(part.Trim(' ', ',', '.', ';', ':'), @",?\s*\b(?:S\.\s?J|O\.\s?P|O\.\s?F\.\s?M|Ph\.?\s?D)\.?$", "").Trim();
                if (p.Length >= 2) yield return part.Trim(' ', ',', ';', ':');
            }
        }

        static bool LooksLikeAuthors(string line, Func<string, bool> isPerson)
        {
            if (line.Length > 140 || Regex.IsMatch(line, @"[\?!:]|\d")) return false;
            var parts = SplitAuthors(line).ToList();
            return parts.Count > 0 && parts.All(p => isPerson(p) || Regex.IsMatch(p, @"^(?:\p{Lu}\.\s*){1,3}(?:(?:de|von|van|du|da|la|le|der|den)\s+)*\p{Lu}[\p{L}'’\-]+$"));
        }

        static void AddAuthors(JstorInfo info, string raw, Func<string, bool> isPerson)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (var a in SplitAuthors(raw))
            {
                string n = TextUtil.CollapseWs(a);
                if (n.Length < 3 || n.Length > 60 || Regex.IsMatch(n, @"\d|jstor|https?:", Ic)) continue;
                if (!Regex.IsMatch(n, @"\p{Lu}")) continue;
                if (!info.Authors.Any(x => TextUtil.Fold(x) == TextUtil.Fold(n))) info.Authors.Add(n);
            }
        }

        // -----------------------------------------------------------------
        // „Early Journal Content”: foaia nu spune nimic, titlul e pe prima pagină a articolului
        // -----------------------------------------------------------------

        static readonly Regex MastheadRx = new Regex(
            @"^\W*(?:(?:NEW|SECOND|THIRD)\s+SERIES|VOL(?:UME|\.)?\s*[\dIVXLC]+|No\.?\s*\d+|NUMBER\s+\d+|WHOLE\s+N|\[?\d+\]?\W*$|(?:JANUARY|FEBRUARY|MARCH|APRIL|MAY|JUNE|JULY|AUGUST|SEPTEMBER|OCTOBER|NOVEMBER|DECEMBER)\b.{0,12}\d{4}|" +
            @"(?:THE\s+)?[\p{Lu}\s,&]{0,40}\b(?:JOURNAL|REVIEW|QUARTERLY|PROCEEDINGS|TRANSACTIONS|BULLETIN|MAGAZINE|MONTHLY|ANNALS|ARCHIV)\b)", RegexOptions.CultureInvariant);

        static double UpperRatio(string s)
        {
            int up = 0, let = 0;
            foreach (char c in s) if (char.IsLetter(c)) { let++; if (char.IsUpper(c)) up++; }
            return let == 0 ? 0 : (double)up / let;
        }

        /// <summary>Titlul (rândurile cu majuscule de deasupra textului) și autorul, din paginile articolului.</summary>
        public static void FillFromArticlePages(JstorInfo info, List<PageSample> pages, string lang, Func<string, bool> isPerson, List<string> trace)
        {
            var first = pages.Where(p => !p.IsBackMatter && p.Lines.Count >= 6).OrderBy(p => p.PageIndex).ThenBy(p => p.SubPage).FirstOrDefault();
            if (first != null && !info.HasTitle)
            {
                var block = new List<string>();
                string by = "";
                // titlu = rânduri cu majuscule sau scrise vizibil mai mare decât textul
                var body = first.Lines.Where(l => l.Text.Length >= 40).Select(l => l.Height).OrderBy(x => x).ToList();
                double bodyH = body.Count >= 5 ? body[body.Count / 2] : 0;
                foreach (var l in SortRows(first.Lines))
                {
                    string t = l.Text.Trim();
                    string letters = Regex.Replace(t, @"[^\p{L}]", "");
                    if (letters.Length < 3) { if (block.Count > 0 && letters.Length > 0) break; continue; }
                    var bm = Regex.Match(t, @"^\W*BY\s+(?<n>.{5,70}?)\W*$", Ic);
                    if (block.Count > 0 && bm.Success) { by = bm.Groups["n"].Value; break; }
                    bool upper = UpperRatio(t) >= 0.8 && t.Length <= 90;
                    bool heading = upper || (bodyH > 0 && l.Height >= bodyH * 1.12 && t.Length <= 80 && Regex.IsMatch(t, @"^\W*\p{Lu}|^(?:and|of|in|the|on)\b") && !t.EndsWith(".", StringComparison.Ordinal));
                    if (!heading) { if (block.Count > 0) break; continue; }
                    if (block.Count == 0 && MastheadRx.IsMatch(t)) continue;
                    if (block.Count > 0 && isPerson(TextUtil.NormalizeAuthorCase(t)) && !Regex.IsMatch(t, @"\b(?:THE|OF|AND|IN|ON|A)\b", Ic)) { by = t; break; }
                    block.Add(t);
                    if (block.Count >= 6) break;
                }
                string title = CleanTitle(Dehyphenate(block));
                title = Regex.Replace(title, @"^[IVX]{1,4}\s*[\.\-—–]+\s*", "");
                // OCR-ul cu dicționar românesc pune sedile pe majuscule englezești („FUNCȚION”)
                if (lang == "en") title = PlainLatin(title);
                if (TextUtil.ContentWords(title).Count >= 1 && title.Length >= 6)
                {
                    info.Title = UpperRatio(title) < 0.6 ? title : lang == "en" ? EnglishTitleCase(title) : TextUtil.NormalizeHeadingCase(title);
                    trace.Add("[JSTOR] Titlu de pe prima pagină a articolului: \"" + info.Title + "\"");
                }
                if (by.Length > 0 && info.Authors.Count == 0)
                {
                    AddAuthors(info, TextUtil.NormalizeAuthorCase(lang == "en" ? PlainLatin(by) : by), isPerson);
                    if (info.Authors.Count > 0) info.AuthorSource = "Prima pagină";
                }
            }
        }

        /// <summary>Revista din antetul paginilor interioare: „THE PHILOSOPHICAL REVIEW. [VOL. XXVIII.”</summary>
        public static void FillJournalFromHeaders(JstorInfo info, List<PageSample> pages)
        {
            if (info.Journal.Length > 0 || info.IsChapter) return;
            foreach (var p in pages.OrderBy(x => x.PageIndex))
                foreach (var l in p.Lines.Where(x => x.YRatio < 0.14))
                {
                    var m = Regex.Match(l.Text, @"(?:\bTHE\s+)?(?:[\p{Lu}&]{2,}\s+){0,5}(?:JOURNAL|REVIEW|QUARTERLY|BULLETIN|MAGAZINE|MONTHLY|ANNALS|MIND)\b(?:\s+(?:OF|FOR)(?:\s+[\p{Lu}&]{2,}){1,6})?", RegexOptions.CultureInvariant);
                    if (!m.Success || m.Value.Length < 6 || UpperRatio(l.Text) < 0.8) continue;
                    info.Journal = EnglishTitleCase(PlainLatin(m.Value));
                    return;
                }
        }

        /// <summary>Autorul din semnătura de la sfârșitul articolului: „JAMES L. MURSELL.” / „BROWN UNIVERSITY.”</summary>
        public static void FillAuthorFromSignature(JstorInfo info, List<PageSample> pages, string lang, Func<string, bool> isSurePerson, List<string> trace)
        {
            if (info.Authors.Count > 0) return;
            var back = pages.Where(p => p.IsBackMatter && p.Lines.Count > 0).OrderByDescending(p => p.PageIndex).ThenByDescending(p => p.SubPage);
            foreach (var p in back.Take(2))
            {
                var rows = SortRows(p.Lines);
                for (int i = rows.Count - 1; i >= 0; i--)
                {
                    string t = rows[i].Text.Trim().TrimEnd('.', ',');
                    if (rows[i].YRatio < 0.13 && rows.Count > 3 && i <= 1) continue;     // antetul paginii
                    if (t.Length < 6 || t.Length > 45 || UpperRatio(t) < 0.75 || Regex.IsMatch(t, @"\d")) continue;
                    if (Regex.IsMatch(t, @"\b(?:UNIVERSITY|COLLEGE|INSTITUTE|SCHOOL|SEMINARY|THEOLOGICAL|ACADEMY|LABORATORY|MUSEUM|LIBRARY|HOSPITAL|STATE|CITY|NEW|SAINT|REVIEW|JOURNAL|THE|OF|AND)\b")) continue;
                    string n = TextUtil.NormalizeAuthorCase(lang == "en" ? PlainLatin(t) : t);
                    if (!n.Contains(" ") || !isSurePerson(n)) continue;
                    AddAuthors(info, n, isSurePerson);
                    if (info.Authors.Count > 0) { info.AuthorSource = "Semnătura articolului"; trace.Add("[JSTOR] Autor din semnătura de la sfârșit: \"" + n + "\""); return; }
                }
            }
        }

        static string Dehyphenate(List<string> rows)
        {
            var sb = new StringBuilder();
            foreach (var r in rows)
            {
                if (sb.Length > 0 && sb[sb.Length - 1] == '-') sb.Length--;
                else if (sb.Length > 0) sb.Append(' ');
                sb.Append(r);
            }
            return sb.ToString();
        }

        /// <summary>„THE FUNCTION OF INTUITION” → „The Function of Intuition”.</summary>
        static string EnglishTitleCase(string s)
        {
            var words = TextUtil.CollapseWs(s).ToLowerInvariant().Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                bool small = Regex.IsMatch(words[i], @"^(?:a|an|the|and|or|but|nor|of|in|on|at|to|by|for|from|with|as|into|upon)$");
                if (small && i > 0 && !words[i - 1].EndsWith(":", StringComparison.Ordinal) && i < words.Length - 1) continue;
                if (Regex.IsMatch(words[i], @"^[ivx]{2,5}[\.,:]?$")) { words[i] = words[i].ToUpperInvariant(); continue; }
                words[i] = Regex.Replace(words[i], @"(?:^|(?<=[-–—]))(\W*)(\p{Ll})", m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
            }
            return string.Join(" ", words);
        }

        static string PlainLatin(string s)
        {
            const string from = "ȚțŢţȘșŞşĂăÎîÂâ", to = "TtTtSsSsAaIiAa";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) { int k = from.IndexOf(c); sb.Append(k >= 0 ? to[k] : c); }
            return sb.ToString();
        }

        /// <summary>Titlul găsit online descrie chiar acest articol? (DOI-ul e dedus din numărul JSTOR, deci îl verificăm.)</summary>
        public static bool Matches(OnlineBookHit hit, JstorInfo info, HashSet<string> docWords)
        {
            if (hit == null || string.IsNullOrEmpty(hit.Title)) return false;
            var hw = TextUtil.ContentWords(hit.Title).Distinct().ToList();
            if (hw.Count == 0) return false;
            if (info.HasTitle)
            {
                var iw = new HashSet<string>(TextUtil.ContentWords(info.Title), StringComparer.Ordinal);
                int common = hw.Count(w => iw.Contains(w));
                return common > 0 && common >= 0.5 * Math.Min(hw.Count, iw.Count);
            }
            return hw.Count(w => docWords.Contains(w)) >= Math.Max(1, (int)Math.Ceiling(hw.Count * 0.7));
        }
    }
}
