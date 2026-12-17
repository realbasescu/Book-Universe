using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace BookDownloader
{
    public sealed class FirstPageLine
    {
        public string Text = "";
        public double HeightScore;
        public double YRatio;
        public bool Centered;
        public bool Heading;
    }

    public sealed class FirstPageSample
    {
        public int PageIndex;
        public int PageWidth;
        public int PageHeight;
        public readonly List<FirstPageLine> Lines = new List<FirstPageLine>();
    }

    public sealed class FirstPagesResult
    {
        public string Title = "";
        public List<string> Authors = new List<string>();
        public int? Year;
        public string Venue = "";
        public string Isbn = "";
        public string Doi = "";
        public bool IsArticle;
        public bool UsedOcr;
        public bool FoundAny { get { return !string.IsNullOrWhiteSpace(Title) || Authors.Count > 0; } }
    }

    /// <summary>
    /// Identifică titlul, autorii, anul, ISBN-ul și DOI-ul citind doar primele pagini ale documentelor:
    /// întâi rapid în C# (PDF cu text, EPUB, DOCX, FB2, RTF, TXT, DJVU), iar pentru PDF-urile scanate
    /// sau fără text lizibil folosește OCR-ul din Windows (batch) doar pe primele 5–6 pagini.
    /// </summary>
    public static class FirstPagesIdentifier
    {
        static readonly Regex UnknownTitleWordsRx = new Regex(
            @"^(?:titlu\s+necunoscut|unknown(?:\s+title)?|untitled|f[aă]r[aă]\s+titlu|document|doc|carte|book|articol|article|scan(?:ned)?|fi[sș]ier|file|page|pag|nou|new(?:\s+document)?|no\s+title)(?:[\s_\-]*\d+)*$",
            RegexOptions.IgnoreCase);

        static readonly Regex PoorTitlePrefixRx = new Regex(
            @"^(?:img|dsc|scan|camscanner|whatsapp|b-ok|libgen|z-lib|download|microsoft\s+word)\b",
            RegexOptions.IgnoreCase);

        public static bool NeedsAuthor(IList<string> authors, string canonicalAuthor)
        {
            bool canonMissing = string.IsNullOrWhiteSpace(canonicalAuthor)
                || string.Equals(canonicalAuthor.Trim(), "Autor necunoscut", StringComparison.OrdinalIgnoreCase)
                || BookMetadataReader.IsJunkAuthor(canonicalAuthor);
            if (!canonMissing) return false;
            if (authors == null || authors.Count == 0) return true;
            for (int i = 0; i < authors.Count; i++)
            {
                string a = authors[i];
                if (!string.IsNullOrWhiteSpace(a)
                    && !string.Equals(a.Trim(), "Autor necunoscut", StringComparison.OrdinalIgnoreCase)
                    && !BookMetadataReader.IsJunkAuthor(a))
                    return false;
            }
            return true;
        }

        public static bool IsUnknownOrPoorTitle(string title, string filePath)
        {
            string t = Regex.Replace(title ?? "", @"\s+", " ").Trim();
            if (t.Length == 0) return true;
            string lettersOnly = Regex.Replace(Relevance.Fold(t), @"[^a-z]", "");
            if (lettersOnly.Length < 3) return true;
            if (UnknownTitleWordsRx.IsMatch(Relevance.Fold(t))) return true;
            if (Regex.IsMatch(t, @"^[0-9a-fA-F]{16,64}$")) return true;
            if (Regex.IsMatch(t, @"^[\d\s\-_\.\(\)]+$")) return true;
            if (PoorTitlePrefixRx.IsMatch(t)) return true;
            if (Regex.IsMatch(t, @"^10\.\d{4,9}/\S+$")) return true;
            if (!string.IsNullOrEmpty(filePath))
            {
                string stem = Path.GetFileNameWithoutExtension(filePath);
                if (!string.IsNullOrEmpty(stem) && string.Equals(Relevance.Fold(t), Relevance.Fold(stem.Replace('_', ' ')), StringComparison.Ordinal)
                    && (Regex.IsMatch(stem, @"^\d{4,}$") || Regex.IsMatch(stem, @"^[0-9a-fA-F]{12,}$") || PoorTitlePrefixRx.IsMatch(stem)))
                    return true;
            }
            return false;
        }

        /// <summary>Îmbogățire rapidă (<20 ms, fără subprocess OCR) folosită la scanarea bibliotecii sau PC-ului.</summary>
        public static void EnrichFast(string path, BookMetadata meta)
        {
            if (meta == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            bool needAuth = NeedsAuthor(meta.Authors, "");
            bool needTitle = IsUnknownOrPoorTitle(meta.Title, path);
            if (!needAuth && !needTitle) return;
            try
            {
                var pages = ExtractFastPages(path, 6);
                if (pages.Count == 0) return;
                var res = AnalyzePages(pages, path);
                if (needTitle && !string.IsNullOrWhiteSpace(res.Title) && !IsUnknownOrPoorTitle(res.Title, null))
                    meta.Title = res.Title;
                if (needAuth && res.Authors.Count > 0)
                    meta.Authors = res.Authors.ToList();
                if (!meta.Year.HasValue && res.Year.HasValue) meta.Year = res.Year;
                if (string.IsNullOrWhiteSpace(meta.Venue) && !string.IsNullOrWhiteSpace(res.Venue)) meta.Venue = res.Venue;
                if (string.IsNullOrWhiteSpace(meta.Isbn) && !string.IsNullOrWhiteSpace(res.Isbn)) meta.Isbn = res.Isbn;
                if (string.IsNullOrWhiteSpace(meta.Doi) && !string.IsNullOrWhiteSpace(res.Doi)) meta.Doi = res.Doi;
                if (res.IsArticle && !meta.IsArticle) meta.IsArticle = true;
            }
            catch { }
        }

        /// <summary>Identifică metadatele din primele pagini pentru o listă de fișiere (cu OCR pe primele pagini la PDF-urile scanate).</summary>
        public static async Task<Dictionary<string, FirstPagesResult>> IdentifyBatchAsync(
            IList<string> paths,
            bool allowOcr,
            bool allowOnlineVerify,
            Action<int, int, string> onProgress,
            CancellationToken ct)
        {
            var results = new Dictionary<string, FirstPagesResult>(StringComparer.OrdinalIgnoreCase);
            if (paths == null || paths.Count == 0) return results;

            var unique = paths.Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                              .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int total = unique.Count;
            int done = 0;

            var needOcr = new List<string>();
            var djvuOcr = new List<string>();

            // Etapa A: extragere rapidă din textul nativ al primelor pagini
            for (int i = 0; i < unique.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string path = unique[i];
                string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                FirstPagesResult res = null;
                try
                {
                    var pages = await Task.Run(() => ExtractFastPages(path, 6), ct).ConfigureAwait(false);
                    if (pages.Count > 0) res = AnalyzePages(pages, path);
                }
                catch (OperationCanceledException) { throw; }
                catch { }

                if (res != null && !IsUnknownOrPoorTitle(res.Title, path) && !NeedsAuthor(res.Authors, ""))
                {
                    results[path] = res;
                    done++;
                    if (onProgress != null) onProgress(done, total, Path.GetFileName(path));
                }
                else
                {
                    if (res != null) results[path] = res;
                    if (allowOcr && ext == ".pdf" && PdfOcr.Available) needOcr.Add(path);
                    else if (allowOcr && ext == ".djvu" && PdfOcr.Available && Converter.FindDdjvu() != null) djvuOcr.Add(path);
                    else
                    {
                        done++;
                        if (onProgress != null) onProgress(done, total, Path.GetFileName(path));
                    }
                }
            }

            // Conversie temporară primele 5 pagini DJVU -> PDF pentru OCR (dacă există DjVuLibre)
            var tempDjvuMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string djvuWorkDir = null;
            if (djvuOcr.Count > 0)
            {
                djvuWorkDir = Path.Combine(Path.GetTempPath(), "BookDownloader-fp-djvu-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(djvuWorkDir);
                string ddjvu = Converter.FindDdjvu();
                for (int i = 0; i < djvuOcr.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string src = djvuOcr[i];
                    string tmpPdf = Path.Combine(djvuWorkDir, "d" + i + ".pdf");
                    try
                    {
                        int code = await Converter.RunProcess(ddjvu, "-format=pdf -page=1-5 " + Converter.Quote(src) + " " + Converter.Quote(tmpPdf), l => { }, ct).ConfigureAwait(false);
                        if (code == 0 && File.Exists(tmpPdf) && new FileInfo(tmpPdf).Length > 0)
                        {
                            tempDjvuMap[tmpPdf] = src;
                            needOcr.Add(tmpPdf);
                        }
                        else
                        {
                            done++;
                            if (onProgress != null) onProgress(done, total, Path.GetFileName(src));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        done++;
                        if (onProgress != null) onProgress(done, total, Path.GetFileName(src));
                    }
                }
            }

            // Etapa B: OCR în lot doar pe primele 5-6 pagini ale documentelor fără text lizibil
            try
            {
                if (needOcr.Count > 0)
                {
                    var ocrPages = await RecognizeFirstPagesBatchAsync(needOcr, 6, (curPath) =>
                    {
                        string orig = tempDjvuMap.ContainsKey(curPath) ? tempDjvuMap[curPath] : curPath;
                        int d = Interlocked.Increment(ref done);
                        if (onProgress != null) onProgress(Math.Min(d, total), total, Path.GetFileName(orig));
                    }, ct).ConfigureAwait(false);

                    foreach (var kv in ocrPages)
                    {
                        string origPath = tempDjvuMap.ContainsKey(kv.Key) ? tempDjvuMap[kv.Key] : kv.Key;
                        if (kv.Value == null || kv.Value.Count == 0) continue;
                        var ocrRes = AnalyzePages(kv.Value, origPath);
                        ocrRes.UsedOcr = true;
                        FirstPagesResult prev;
                        if (results.TryGetValue(origPath, out prev) && prev != null)
                            MergeResults(ocrRes, prev);
                        results[origPath] = ocrRes;
                    }
                }
            }
            finally
            {
                if (djvuWorkDir != null) { try { Directory.Delete(djvuWorkDir, true); } catch { } }
            }

            // Etapa C: confirmare rapidă online (Crossref pentru DOI, OpenLibrary pentru ISBN) dacă mai lipsește ceva
            if (allowOnlineVerify)
            {
                foreach (var kv in results.ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    var r = kv.Value;
                    if (r == null) continue;
                    bool missT = IsUnknownOrPoorTitle(r.Title, kv.Key);
                    bool missA = NeedsAuthor(r.Authors, "");
                    if (!missT && !missA) continue;
                    await TryEnrichOnlineAsync(r, ct).ConfigureAwait(false);
                }
            }

            return results;
        }

        static void MergeResults(FirstPagesResult primary, FirstPagesResult fallback)
        {
            if (IsUnknownOrPoorTitle(primary.Title, null) && !IsUnknownOrPoorTitle(fallback.Title, null))
                primary.Title = fallback.Title;
            if (primary.Authors.Count == 0 && fallback.Authors.Count > 0)
                primary.Authors = fallback.Authors.ToList();
            if (!primary.Year.HasValue && fallback.Year.HasValue) primary.Year = fallback.Year;
            if (string.IsNullOrWhiteSpace(primary.Venue) && !string.IsNullOrWhiteSpace(fallback.Venue)) primary.Venue = fallback.Venue;
            if (string.IsNullOrWhiteSpace(primary.Isbn) && !string.IsNullOrWhiteSpace(fallback.Isbn)) primary.Isbn = fallback.Isbn;
            if (string.IsNullOrWhiteSpace(primary.Doi) && !string.IsNullOrWhiteSpace(fallback.Doi)) primary.Doi = fallback.Doi;
            if (fallback.IsArticle && !primary.IsArticle) primary.IsArticle = true;
        }

        static async Task TryEnrichOnlineAsync(FirstPagesResult r, CancellationToken ct)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(r.Doi))
                {
                    var am = await SciHub.GetMeta(r.Doi, ct).ConfigureAwait(false);
                    if (am != null)
                    {
                        if (IsUnknownOrPoorTitle(r.Title, null) && !string.IsNullOrWhiteSpace(am.Title)) r.Title = am.Title;
                        if (r.Authors.Count == 0 && am.Authors != null && am.Authors.Count > 0)
                            r.Authors = am.Authors.Where(a => !BookMetadataReader.IsJunkAuthor(a)).ToList();
                        if (!r.Year.HasValue && am.Year.HasValue) r.Year = am.Year;
                        if (string.IsNullOrWhiteSpace(r.Venue) && !string.IsNullOrWhiteSpace(am.Journal)) r.Venue = am.Journal;
                        r.IsArticle = true;
                    }
                }
                if ((IsUnknownOrPoorTitle(r.Title, null) || r.Authors.Count == 0) && !string.IsNullOrWhiteSpace(r.Isbn))
                {
                    string url = "https://openlibrary.org/search.json?isbn=" + Uri.EscapeDataString(r.Isbn) + "&limit=2";
                    var doc = await Api.GetJson(url, ct, 4, false, "Open Library").ConfigureAwait(false);
                    foreach (var d in J.Objs(doc, "docs"))
                    {
                        string t = J.Str(d, "title");
                        var auths = J.Strs(d, "author_name").Where(a => !BookMetadataReader.IsJunkAuthor(a)).ToList();
                        if (IsUnknownOrPoorTitle(r.Title, null) && !string.IsNullOrWhiteSpace(t)) r.Title = t.Trim();
                        if (r.Authors.Count == 0 && auths.Count > 0) r.Authors = auths;
                        if (!r.Year.HasValue)
                        {
                            int y;
                            if (int.TryParse(J.Str(d, "first_publish_year"), out y) && y >= 1450 && y <= 2035) r.Year = y;
                        }
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        // =====================================================================
        // Etapa A: Extragere rapidă a primelor pagini fără procese externe
        // =====================================================================

        public static List<FirstPageSample> ExtractFastPages(string path, int maxPages)
        {
            var pages = new List<FirstPageSample>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return pages;
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            try
            {
                if (ext == ".pdf") return ExtractFastPdfPages(path, maxPages);
                if (ext == ".epub") return ExtractEpubPages(path);
                if (ext == ".docx") return ExtractDocxPages(path);
                if (ext == ".fb2") return ExtractFb2Pages(path);
                if (ext == ".txt") return ExtractTxtPages(path);
                if (ext == ".rtf") return ExtractRtfPages(path);
                if (ext == ".djvu") return ExtractDjvuFastPages(path);
            }
            catch { }
            return pages;
        }

        static List<FirstPageSample> ExtractEpubPages(string path)
        {
            var pages = new List<FirstPageSample>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var cont = zip.GetEntry("META-INF/container.xml");
                if (cont == null) return pages;
                string opfPath = null;
                using (var s = cont.Open())
                {
                    var x = XDocument.Load(s);
                    var rf = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
                    if (rf != null && rf.Attribute("full-path") != null) opfPath = rf.Attribute("full-path").Value;
                }
                if (string.IsNullOrEmpty(opfPath)) return pages;
                var opfEntry = zip.GetEntry(opfPath) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(opfPath, StringComparison.OrdinalIgnoreCase));
                if (opfEntry == null) return pages;
                string baseDir = opfPath.Contains("/") ? opfPath.Substring(0, opfPath.LastIndexOf('/') + 1) : "";
                XDocument opf;
                using (var s = opfEntry.Open()) opf = XDocument.Load(s);
                var manifest = opf.Descendants().Where(x => x.Name.LocalName == "item")
                    .Where(x => x.Attribute("id") != null && x.Attribute("href") != null)
                    .GroupBy(x => (string)x.Attribute("id")).ToDictionary(g => g.Key, g => (string)g.First().Attribute("href"));
                var spine = opf.Descendants().Where(x => x.Name.LocalName == "itemref")
                    .Select(x => (string)x.Attribute("idref"))
                    .Where(id => id != null && manifest.ContainsKey(id))
                    .Select(id => manifest[id]).Take(4).ToList();

                int pIdx = 0;
                foreach (var href in spine)
                {
                    string norm = Uri.UnescapeDataString(href.Split('#')[0]);
                    var parts = new List<string>();
                    foreach (var seg in (baseDir + norm).Split('/'))
                    {
                        if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                        else if (seg != "." && seg.Length > 0) parts.Add(seg);
                    }
                    string fullZip = string.Join("/", parts);
                    var item = zip.GetEntry(fullZip) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, fullZip, StringComparison.OrdinalIgnoreCase));
                    if (item == null) continue;
                    string html;
                    using (var sr = new StreamReader(item.Open(), Encoding.UTF8, true)) html = sr.ReadToEnd();
                    var sample = HtmlBlockLines(html, pIdx++);
                    if (sample.Lines.Count > 0) pages.Add(sample);
                    if (pages.Sum(p => p.Lines.Count) >= 55) break;
                }
            }
            return pages;
        }

        static FirstPageSample HtmlBlockLines(string html, int pageIdx)
        {
            var sample = new FirstPageSample { PageIndex = pageIdx, PageWidth = 1000, PageHeight = 1400 };
            if (string.IsNullOrEmpty(html)) return sample;
            string clean = Regex.Replace(html, @"<(head|script|style)\b.*?</\1\s*>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var rx = new Regex(@"<(h[1-3]|p|div|li|span|td|blockquote|title)\b([^>]*)>([\s\S]*?)</\1>", RegexOptions.IgnoreCase);
            int idx = 0;
            foreach (Match m in rx.Matches(clean))
            {
                string tag = m.Groups[1].Value.ToLowerInvariant();
                string attrs = m.Groups[2].Value;
                string inner = m.Groups[3].Value;
                if (tag == "div" && Regex.IsMatch(inner, @"<(p|h[1-3]|div)\b", RegexOptions.IgnoreCase)) continue;
                string txt = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(inner, "<[^>]+>", " ")), @"\s+", " ").Trim();
                if (txt.Length == 0 || txt.Length > 260) continue;
                double h = tag == "h1" ? 26 : tag == "h2" ? 21 : tag == "h3" ? 18 : 12;
                if (attrs.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0) h = Math.Max(h, 22);
                bool centered = attrs.IndexOf("center", StringComparison.OrdinalIgnoreCase) >= 0 || tag.StartsWith("h");
                sample.Lines.Add(new FirstPageLine
                {
                    Text = txt,
                    HeightScore = h,
                    YRatio = Math.Min(0.95, 0.05 + idx * 0.03),
                    Centered = centered,
                    Heading = tag.StartsWith("h")
                });
                idx++;
                if (sample.Lines.Count >= 45) break;
            }
            if (sample.Lines.Count == 0)
            {
                string plain = Html.Text(clean);
                int i = 0;
                foreach (var l in plain.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string s = l.Trim();
                    if (s.Length == 0) continue;
                    sample.Lines.Add(new FirstPageLine { Text = s, HeightScore = 12, YRatio = Math.Min(0.95, 0.05 + (i++) * 0.03) });
                    if (sample.Lines.Count >= 45) break;
                }
            }
            return sample;
        }

        static List<FirstPageSample> ExtractDocxPages(string path)
        {
            var pages = new List<FirstPageSample>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var doc = zip.GetEntry("word/document.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase));
                if (doc == null) return pages;
                XDocument x;
                using (var s = doc.Open()) x = XDocument.Load(s);
                var sample = new FirstPageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
                int idx = 0;
                foreach (var p in x.Descendants().Where(e => e.Name.LocalName == "p"))
                {
                    string txt = Regex.Replace(string.Concat(p.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value)), @"\s+", " ").Trim();
                    if (txt.Length == 0) continue;
                    var pStyle = p.Descendants().FirstOrDefault(e => e.Name.LocalName == "pStyle");
                    string styleVal = pStyle != null && pStyle.Attribute(XName.Get("val", pStyle.Name.NamespaceName)) != null
                        ? pStyle.Attribute(XName.Get("val", pStyle.Name.NamespaceName)).Value
                        : "";
                    var jc = p.Descendants().FirstOrDefault(e => e.Name.LocalName == "jc");
                    string jcVal = jc != null ? jc.Attributes().Select(a => a.Value).FirstOrDefault() ?? "" : "";
                    double sz = 12;
                    foreach (var szEl in p.Descendants().Where(e => e.Name.LocalName == "sz"))
                    {
                        var valAttr = szEl.Attributes().FirstOrDefault();
                        double hp;
                        if (valAttr != null && double.TryParse(valAttr.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hp))
                            sz = Math.Max(sz, hp / 2.0);
                    }
                    bool heading = styleVal.IndexOf("Title", StringComparison.OrdinalIgnoreCase) >= 0
                                || styleVal.IndexOf("Heading", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (styleVal.IndexOf("Title", StringComparison.OrdinalIgnoreCase) >= 0) sz = Math.Max(sz, 24);
                    sample.Lines.Add(new FirstPageLine
                    {
                        Text = txt,
                        HeightScore = sz,
                        YRatio = Math.Min(0.95, 0.05 + idx * 0.025),
                        Centered = string.Equals(jcVal, "center", StringComparison.OrdinalIgnoreCase) || heading,
                        Heading = heading
                    });
                    idx++;
                    if (sample.Lines.Count >= 45) break;
                }
                if (sample.Lines.Count > 0) pages.Add(sample);
            }
            return pages;
        }

        static List<FirstPageSample> ExtractFb2Pages(string path)
        {
            var pages = new List<FirstPageSample>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var x = XDocument.Load(fs);
                var body = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "body");
                if (body == null) return pages;
                var sample = new FirstPageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
                int idx = 0;
                foreach (var el in body.Descendants().Where(e => e.Name.LocalName == "p" || e.Name.LocalName == "subtitle" || e.Name.LocalName == "text-author"))
                {
                    string txt = Regex.Replace(el.Value ?? "", @"\s+", " ").Trim();
                    if (txt.Length == 0) continue;
                    bool isTitle = el.Parent != null && el.Parent.Name.LocalName == "title";
                    sample.Lines.Add(new FirstPageLine
                    {
                        Text = txt,
                        HeightScore = isTitle ? 20 : 12,
                        YRatio = Math.Min(0.95, 0.05 + (idx++) * 0.03),
                        Centered = isTitle || el.Name.LocalName == "subtitle",
                        Heading = isTitle
                    });
                    if (sample.Lines.Count >= 35) break;
                }
                if (sample.Lines.Count > 0) pages.Add(sample);
            }
            return pages;
        }

        static List<FirstPageSample> ExtractTxtPages(string path)
        {
            var pages = new List<FirstPageSample>();
            byte[] buf = ReadPrefixBytes(path, 12288);
            if (buf.Length == 0) return pages;
            string text = DecodeTextBuffer(buf);
            var sample = new FirstPageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
            int idx = 0;
            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string s = Regex.Replace(raw, @"\s+", " ").Trim();
                if (s.Length == 0) continue;
                sample.Lines.Add(new FirstPageLine { Text = s, HeightScore = 12, YRatio = Math.Min(0.95, 0.04 + (idx++) * 0.02) });
                if (sample.Lines.Count >= 50) break;
            }
            if (sample.Lines.Count > 0) pages.Add(sample);
            return pages;
        }

        static List<FirstPageSample> ExtractRtfPages(string path)
        {
            var pages = new List<FirstPageSample>();
            byte[] buf = ReadPrefixBytes(path, 32768);
            if (buf.Length == 0) return pages;
            string rtf = Encoding.ASCII.GetString(buf);
            string plain = StripRtf(rtf);
            var sample = new FirstPageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
            int idx = 0;
            foreach (var raw in plain.Split('\n'))
            {
                string s = Regex.Replace(raw, @"\s+", " ").Trim();
                if (s.Length == 0) continue;
                sample.Lines.Add(new FirstPageLine { Text = s, HeightScore = 12, YRatio = Math.Min(0.95, 0.04 + (idx++) * 0.02) });
                if (sample.Lines.Count >= 50) break;
            }
            if (sample.Lines.Count > 0) pages.Add(sample);
            return pages;
        }

        static string StripRtf(string rtf)
        {
            if (string.IsNullOrEmpty(rtf)) return "";
            var sb = new StringBuilder();
            var skipDepths = new Stack<int>();
            int depth = 0;
            Encoding cp1250;
            try { cp1250 = Encoding.GetEncoding(1250); } catch { cp1250 = Encoding.Default; }
            for (int i = 0; i < rtf.Length; i++)
            {
                char c = rtf[i];
                if (c == '{')
                {
                    depth++;
                    string look = rtf.Substring(i + 1, Math.Min(24, rtf.Length - i - 1));
                    if (Regex.IsMatch(look, @"^(?:\\\*)?\\(?:fonttbl|colortbl|stylesheet|info|pict|object|header|footer|fldinst)\b"))
                        skipDepths.Push(depth);
                    continue;
                }
                if (c == '}')
                {
                    if (skipDepths.Count > 0 && skipDepths.Peek() == depth) skipDepths.Pop();
                    depth = Math.Max(0, depth - 1);
                    continue;
                }
                if (skipDepths.Count > 0) continue;
                if (c == '\r' || c == '\n') continue;
                if (c == '\\' && i + 1 < rtf.Length)
                {
                    char n = rtf[i + 1];
                    if (n == '\\' || n == '{' || n == '}') { sb.Append(n); i++; continue; }
                    if (n == '~') { sb.Append(' '); i++; continue; }
                    if (n == '\'' && i + 3 < rtf.Length)
                    {
                        byte b;
                        if (byte.TryParse(rtf.Substring(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
                            sb.Append(cp1250.GetString(new[] { b }));
                        i += 3;
                        continue;
                    }
                    if (n == 'u' && i + 2 < rtf.Length && (rtf[i + 2] == '-' || char.IsDigit(rtf[i + 2])))
                    {
                        int j = i + 2;
                        if (rtf[j] == '-') j++;
                        while (j < rtf.Length && char.IsDigit(rtf[j])) j++;
                        int code;
                        if (int.TryParse(rtf.Substring(i + 2, j - i - 2), out code))
                        {
                            if (code < 0) code += 65536;
                            if (code > 0 && code < 65535) sb.Append((char)code);
                        }
                        if (j < rtf.Length && rtf[j] == ' ') j++;
                        if (j < rtf.Length && rtf[j] == '?') j++;
                        i = j - 1;
                        continue;
                    }
                    int k = i + 1;
                    while (k < rtf.Length && char.IsLetter(rtf[k])) k++;
                    string word = rtf.Substring(i + 1, k - i - 1);
                    while (k < rtf.Length && (rtf[k] == '-' || char.IsDigit(rtf[k]))) k++;
                    if (k < rtf.Length && rtf[k] == ' ') k++;
                    if (word == "par" || word == "line") sb.Append('\n');
                    else if (word == "tab") sb.Append(' ');
                    i = k - 1;
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static List<FirstPageSample> ExtractDjvuFastPages(string path)
        {
            var pages = new List<FirstPageSample>();
            byte[] buf = ReadPrefixBytes(path, 512 * 1024);
            if (buf.Length < 16) return pages;
            string raw = Encoding.GetEncoding(28591).GetString(buf);
            var sample = new FirstPageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
            int idx = 0;
            // Căutăm bucăți IFF necomprimate (ANTa / TXTa) în primele 512 KB
            foreach (var tag in new[] { "ANTa", "TXTa" })
            {
                int pos = 0;
                while ((pos = raw.IndexOf(tag, pos, StringComparison.Ordinal)) >= 0 && pos + 8 < buf.Length)
                {
                    int len = (buf[pos + 4] << 24) | (buf[pos + 5] << 16) | (buf[pos + 6] << 8) | buf[pos + 7];
                    pos += 8;
                    if (len <= 0 || len > 131072 || pos + len > buf.Length) continue;
                    string txt = Encoding.UTF8.GetString(buf, pos, len);
                    if (tag == "ANTa")
                    {
                        var tm = Regex.Match(txt, @"\(\s*title\s+""([^""]+)""", RegexOptions.IgnoreCase);
                        if (tm.Success) sample.Lines.Add(new FirstPageLine { Text = tm.Groups[1].Value.Trim(), HeightScore = 22, YRatio = 0.15, Centered = true, Heading = true });
                        var am = Regex.Match(txt, @"\(\s*author\s+""([^""]+)""", RegexOptions.IgnoreCase);
                        if (am.Success) sample.Lines.Add(new FirstPageLine { Text = am.Groups[1].Value.Trim(), HeightScore = 18, YRatio = 0.25, Centered = true });
                    }
                    else
                    {
                        foreach (var l in txt.Split(new[] { '\r', '\n', '\0' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string clean = Regex.Replace(l, @"\s+", " ").Trim();
                            if (clean.Length >= 2) sample.Lines.Add(new FirstPageLine { Text = clean, HeightScore = 12, YRatio = Math.Min(0.95, 0.1 + (idx++) * 0.03) });
                            if (sample.Lines.Count >= 40) break;
                        }
                    }
                    pos += len;
                }
            }
            if (sample.Lines.Count > 0) pages.Add(sample);
            return pages;
        }

        // ---- Parser PDF pur C# pentru primele pagini ----

        sealed class PdfFontMap
        {
            public Dictionary<int, string> UnicodeMap = new Dictionary<int, string>();
            public int CodeBytes = 1;
            public Dictionary<int, string> Diffs = new Dictionary<int, string>();
        }

        sealed class PdfObj
        {
            public int Id;
            public string Dict = "";
            public byte[] StreamData;
        }

        static List<FirstPageSample> ExtractFastPdfPages(string path, int maxPages)
        {
            var pages = new List<FirstPageSample>();
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 64) return pages;

            // PDF-ul e pur scanat (doar imagini, fără fonturi)? Nu pierdem timp să-l parsam în C#, îl dăm direct la OCR
            if (PdfOcr.IsScanned(path)) return pages;

            byte[] data;
            if (fi.Length <= 24L * 1024 * 1024)
            {
                data = File.ReadAllBytes(path);
            }
            else
            {
                // Fișier foarte mare cu text: citim primele 8 MB (unde se află paginile de început și fonturile lor)
                data = ReadPrefixBytes(path, 8 * 1024 * 1024);
            }

            string raw = Encoding.GetEncoding(28591).GetString(data);
            var objs = ParsePdfObjects(data, raw);
            if (objs.Count == 0) return pages;

            var pageObjs = FindFirstPdfPageObjects(objs, maxPages);
            var fontCache = new Dictionary<int, PdfFontMap>();

            int pIdx = 0;
            foreach (var po in pageObjs)
            {
                var fontRefs = ExtractPageFontRefs(po, objs);
                var fontMaps = new Dictionary<string, PdfFontMap>(StringComparer.Ordinal);
                foreach (var kv in fontRefs)
                {
                    PdfFontMap fm;
                    if (!fontCache.TryGetValue(kv.Value, out fm))
                    {
                        fm = BuildFontMap(kv.Value, objs);
                        fontCache[kv.Value] = fm;
                    }
                    fontMaps[kv.Key] = fm;
                }

                var contentBytes = GetPageContentBytes(po, objs);
                if (contentBytes.Count == 0) { pIdx++; continue; }

                var sample = ParsePdfContentLines(contentBytes, fontMaps, pIdx);
                if (sample.Lines.Count > 0 && IsLegiblePage(sample))
                    pages.Add(sample);
                pIdx++;
                if (pages.Count >= maxPages) break;
            }
            return pages;
        }

        static Dictionary<int, PdfObj> ParsePdfObjects(byte[] data, string raw)
        {
            var objs = new Dictionary<int, PdfObj>();
            var objRx = new Regex(@"(?:^|[\r\n\s])(\d+)\s+\d+\s+obj\b", RegexOptions.CultureInvariant);
            var matches = objRx.Matches(raw);
            for (int i = 0; i < matches.Count; i++)
            {
                int id;
                if (!int.TryParse(matches[i].Groups[1].Value, out id)) continue;
                int start = matches[i].Index + matches[i].Length;
                int nextStart = i + 1 < matches.Count ? matches[i + 1].Index : raw.Length;
                int endObj = raw.IndexOf("endobj", start, Math.Min(nextStart - start, raw.Length - start), StringComparison.Ordinal);
                if (endObj < 0) endObj = nextStart;
                string body = raw.Substring(start, endObj - start);
                var po = new PdfObj { Id = id };
                int streamPos = body.IndexOf("stream", StringComparison.Ordinal);
                if (streamPos >= 0)
                {
                    po.Dict = body.Substring(0, streamPos);
                    int sStart = streamPos + 6;
                    if (sStart < body.Length && body[sStart] == '\r') sStart++;
                    if (sStart < body.Length && body[sStart] == '\n') sStart++;
                    int endStream = body.LastIndexOf("endstream", StringComparison.Ordinal);
                    if (endStream > sStart)
                    {
                        int absStart = start + sStart;
                        int len = Math.Min(endStream - sStart, data.Length - absStart);
                        if (len > 0)
                        {
                            byte[] slice = new byte[len];
                            Buffer.BlockCopy(data, absStart, slice, 0, len);
                            if (po.Dict.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0)
                                po.StreamData = InflateBytes(slice) ?? slice;
                            else
                                po.StreamData = slice;
                        }
                    }
                }
                else
                {
                    po.Dict = body;
                }
                objs[id] = po;
            }

            // Despachetăm /Type /ObjStm (obiecte comprimate din PDF 1.5+)
            foreach (var stm in objs.Values.Where(o => o.StreamData != null && Regex.IsMatch(o.Dict, @"/Type\s*/ObjStm\b")).ToList())
            {
                try
                {
                    var nm = Regex.Match(stm.Dict, @"/N\s+(\d+)");
                    var fm = Regex.Match(stm.Dict, @"/First\s+(\d+)");
                    if (!nm.Success || !fm.Success) continue;
                    int n = int.Parse(nm.Groups[1].Value);
                    int first = int.Parse(fm.Groups[1].Value);
                    if (first <= 0 || first >= stm.StreamData.Length || n <= 0 || n > 2000) continue;
                    string hdr = Encoding.GetEncoding(28591).GetString(stm.StreamData, 0, first);
                    var nums = Regex.Matches(hdr, @"\d+").Cast<Match>().Select(m => int.Parse(m.Value)).ToList();
                    string payload = Encoding.GetEncoding(28591).GetString(stm.StreamData, first, stm.StreamData.Length - first);
                    for (int i = 0; i < n && i * 2 + 1 < nums.Count; i++)
                    {
                        int oid = nums[i * 2];
                        int off = nums[i * 2 + 1];
                        int end = (i + 1 < n && (i + 1) * 2 + 1 < nums.Count) ? nums[(i + 1) * 2 + 1] : payload.Length;
                        if (off < 0 || end <= off || end > payload.Length) continue;
                        if (!objs.ContainsKey(oid))
                            objs[oid] = new PdfObj { Id = oid, Dict = payload.Substring(off, end - off) };
                    }
                }
                catch { }
            }
            return objs;
        }

        static List<PdfObj> FindFirstPdfPageObjects(Dictionary<int, PdfObj> objs, int maxPages)
        {
            var list = new List<PdfObj>();
            var visited = new HashSet<int>();
            // Încercăm arborele /Pages (Root -> Pages -> Kids) pentru ordinea exactă a paginilor
            var rootCatalog = objs.Values.FirstOrDefault(o => Regex.IsMatch(o.Dict, @"/Type\s*/Catalog\b"));
            if (rootCatalog != null)
            {
                var pm = Regex.Match(rootCatalog.Dict, @"/Pages\s+(\d+)\s+\d+\s+R");
                if (pm.Success)
                {
                    int pagesId = int.Parse(pm.Groups[1].Value);
                    WalkPagesTree(pagesId, objs, list, visited, maxPages);
                }
            }
            if (list.Count == 0)
            {
                foreach (var o in objs.Values.OrderBy(x => x.Id))
                {
                    if (Regex.IsMatch(o.Dict, @"/Type\s*/Page\b(?!s)"))
                    {
                        list.Add(o);
                        if (list.Count >= maxPages) break;
                    }
                }
            }
            return list;
        }

        static void WalkPagesTree(int nodeId, Dictionary<int, PdfObj> objs, List<PdfObj> outPages, HashSet<int> visited, int maxPages)
        {
            if (outPages.Count >= maxPages || !visited.Add(nodeId)) return;
            PdfObj o;
            if (!objs.TryGetValue(nodeId, out o)) return;
            if (Regex.IsMatch(o.Dict, @"/Type\s*/Page\b(?!s)"))
            {
                outPages.Add(o);
                return;
            }
            var km = Regex.Match(o.Dict, @"/Kids\s*\[([^\]]*)\]", RegexOptions.Singleline);
            if (!km.Success) return;
            foreach (Match rm in Regex.Matches(km.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
            {
                WalkPagesTree(int.Parse(rm.Groups[1].Value), objs, outPages, visited, maxPages);
                if (outPages.Count >= maxPages) return;
            }
        }

        static Dictionary<string, int> ExtractPageFontRefs(PdfObj page, Dictionary<int, PdfObj> objs)
        {
            var refs = new Dictionary<string, int>(StringComparer.Ordinal);
            var visited = new HashSet<int>();
            var stack = new Stack<PdfObj>();
            stack.Push(page);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (!visited.Add(cur.Id)) continue;
                CollectFontRefsFromDict(cur.Dict, objs, refs);
                var rm = Regex.Match(cur.Dict, @"/Resources\s+(\d+)\s+\d+\s+R");
                if (rm.Success)
                {
                    PdfObj resObj;
                    if (objs.TryGetValue(int.Parse(rm.Groups[1].Value), out resObj))
                        CollectFontRefsFromDict(resObj.Dict, objs, refs);
                }
                var parM = Regex.Match(cur.Dict, @"/Parent\s+(\d+)\s+\d+\s+R");
                if (parM.Success)
                {
                    PdfObj parObj;
                    if (objs.TryGetValue(int.Parse(parM.Groups[1].Value), out parObj))
                        stack.Push(parObj);
                }
            }
            return refs;
        }

        static void CollectFontRefsFromDict(string dict, Dictionary<int, PdfObj> objs, Dictionary<string, int> refs)
        {
            var fm = Regex.Match(dict, @"/Font\s+(\d+)\s+\d+\s+R");
            if (fm.Success)
            {
                PdfObj fObj;
                if (objs.TryGetValue(int.Parse(fm.Groups[1].Value), out fObj))
                    ParseFontEntries(fObj.Dict, refs);
            }
            var inlineFm = Regex.Match(dict, @"/Font\s*<<([\s\S]*?)>>");
            if (inlineFm.Success)
                ParseFontEntries(inlineFm.Groups[1].Value, refs);
        }

        static void ParseFontEntries(string text, Dictionary<string, int> refs)
        {
            foreach (Match m in Regex.Matches(text, @"/([A-Za-z0-9_+.\-]+)\s+(\d+)\s+\d+\s+R"))
            {
                string key = m.Groups[1].Value;
                if (!refs.ContainsKey(key)) refs[key] = int.Parse(m.Groups[2].Value);
            }
        }

        static PdfFontMap BuildFontMap(int fontObjId, Dictionary<int, PdfObj> objs)
        {
            var map = new PdfFontMap();
            PdfObj fo;
            if (!objs.TryGetValue(fontObjId, out fo)) return map;

            // ToUnicode CMap
            var tuM = Regex.Match(fo.Dict, @"/ToUnicode\s+(\d+)\s+\d+\s+R");
            if (tuM.Success)
            {
                PdfObj tuObj;
                if (objs.TryGetValue(int.Parse(tuM.Groups[1].Value), out tuObj) && tuObj.StreamData != null)
                    ParseToUnicodeCMap(Encoding.GetEncoding(28591).GetString(tuObj.StreamData), map);
            }

            // DescendantFonts pentru fonturi CID (Type0) dacă lipsește ToUnicode direct
            if (fo.Dict.IndexOf("/Identity-H", StringComparison.Ordinal) >= 0 || fo.Dict.IndexOf("/Type0", StringComparison.Ordinal) >= 0)
                map.CodeBytes = Math.Max(map.CodeBytes, 2);

            // Encoding Differences
            var encRef = Regex.Match(fo.Dict, @"/Encoding\s+(\d+)\s+\d+\s+R");
            string encDict = fo.Dict;
            if (encRef.Success)
            {
                PdfObj eo;
                if (objs.TryGetValue(int.Parse(encRef.Groups[1].Value), out eo)) encDict = eo.Dict;
            }
            var diffM = Regex.Match(encDict, @"/Differences\s*\[([\s\S]*?)\]");
            if (diffM.Success)
            {
                int curCode = 0;
                foreach (Match tok in Regex.Matches(diffM.Groups[1].Value, @"(\d+)|/([A-Za-z0-9_.\-]+)"))
                {
                    if (tok.Groups[1].Success) int.TryParse(tok.Groups[1].Value, out curCode);
                    else if (tok.Groups[2].Success)
                    {
                        string glyph = tok.Groups[2].Value;
                        string ch = GlyphNameToUnicode(glyph);
                        if (ch != null) map.Diffs[curCode] = ch;
                        curCode++;
                    }
                }
            }
            return map;
        }

        static void ParseToUnicodeCMap(string cmap, PdfFontMap map)
        {
            if (string.IsNullOrEmpty(cmap)) return;
            foreach (Match blk in Regex.Matches(cmap, @"beginbfchar\s*([\s\S]*?)\s*endbfchar"))
            {
                foreach (Match m in Regex.Matches(blk.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
                {
                    string srcHex = m.Groups[1].Value;
                    if (srcHex.Length >= 4) map.CodeBytes = 2;
                    int code;
                    if (int.TryParse(srcHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        map.UnicodeMap[code] = DecodeUtf16Hex(m.Groups[2].Value);
                }
            }
            foreach (Match blk in Regex.Matches(cmap, @"beginbfrange\s*([\s\S]*?)\s*endbfrange"))
            {
                foreach (Match m in Regex.Matches(blk.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:<([0-9A-Fa-f]+)>|\[([^\]]*)\])"))
                {
                    if (m.Groups[1].Value.Length >= 4) map.CodeBytes = 2;
                    int lo, hi;
                    if (!int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lo)) continue;
                    if (!int.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hi)) continue;
                    if (hi - lo > 512) continue;
                    if (m.Groups[3].Success)
                    {
                        int dst;
                        if (int.TryParse(m.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out dst))
                        {
                            for (int c = lo; c <= hi; c++)
                                map.UnicodeMap[c] = char.ConvertFromUtf32(dst + (c - lo));
                        }
                    }
                    else if (m.Groups[4].Success)
                    {
                        var arr = Regex.Matches(m.Groups[4].Value, @"<([0-9A-Fa-f]+)>");
                        for (int idx = 0; idx < arr.Count && lo + idx <= hi; idx++)
                            map.UnicodeMap[lo + idx] = DecodeUtf16Hex(arr[idx].Groups[1].Value);
                    }
                }
            }
        }

        static string DecodeUtf16Hex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "";
            if (hex.Length % 2 == 1) hex = "0" + hex;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            if (bytes.Length >= 2) return Encoding.BigEndianUnicode.GetString(bytes);
            return ((char)bytes[0]).ToString();
        }

        static string GlyphNameToUnicode(string g)
        {
            switch (g)
            {
                case "abreve": return "ă"; case "Abreve": return "Ă";
                case "acircumflex": return "â"; case "Acircumflex": return "Â";
                case "icircumflex": return "î"; case "Icircumflex": return "Î";
                case "scommaaccent": case "scedilla": return "ș";
                case "Scommaaccent": case "Scedilla": return "Ș";
                case "tcommaaccent": case "tcedilla": return "ț";
                case "Tcommaaccent": case "Tcedilla": return "Ț";
                case "fi": return "fi"; case "fl": return "fl"; case "ff": return "ff"; case "ffi": return "ffi";
                case "endash": return "–"; case "emdash": return "—"; case "hyphen": return "-";
                case "quotedblleft": case "quotedblright": case "quotedblbase": return "\"";
                case "quoteleft": case "quoteright": case "quotesingle": return "'";
                case "guillemotleft": return "«"; case "guillemotright": return "»";
                case "space": return " "; case "period": return "."; case "comma": return ",";
                case "colon": return ":"; case "semicolon": return ";"; case "slash": return "/";
            }
            if (g.Length == 1) return g;
            if (g.StartsWith("uni", StringComparison.Ordinal) && g.Length == 7)
            {
                int cp;
                if (int.TryParse(g.Substring(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp))
                    return ((char)cp).ToString();
            }
            return null;
        }

        static List<byte[]> GetPageContentBytes(PdfObj page, Dictionary<int, PdfObj> objs)
        {
            var list = new List<byte[]>();
            var arrM = Regex.Match(page.Dict, @"/Contents\s*\[([^\]]*)\]", RegexOptions.Singleline);
            if (arrM.Success)
            {
                foreach (Match rm in Regex.Matches(arrM.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
                {
                    PdfObj co;
                    if (objs.TryGetValue(int.Parse(rm.Groups[1].Value), out co) && co.StreamData != null)
                        list.Add(co.StreamData);
                }
                return list;
            }
            var singleM = Regex.Match(page.Dict, @"/Contents\s+(\d+)\s+\d+\s+R");
            if (singleM.Success)
            {
                PdfObj co;
                if (objs.TryGetValue(int.Parse(singleM.Groups[1].Value), out co) && co.StreamData != null)
                    list.Add(co.StreamData);
            }
            return list;
        }

        static FirstPageSample ParsePdfContentLines(List<byte[]> streams, Dictionary<string, PdfFontMap> fonts, int pageIndex)
        {
            var sample = new FirstPageSample { PageIndex = pageIndex, PageWidth = 600, PageHeight = 850 };
            var sbAll = new StringBuilder();
            foreach (var b in streams)
            {
                sbAll.Append(Encoding.GetEncoding(28591).GetString(b)).Append('\n');
            }
            string content = sbAll.ToString();
            var rawLines = new List<Tuple<double, double, double, string>>(); // y, x, fontSize, text

            var btRx = new Regex(@"BT\b([\s\S]*?)ET\b", RegexOptions.CultureInvariant);
            foreach (Match bm in btRx.Matches(content))
            {
                string block = bm.Groups[1].Value;
                double curX = 0, curY = 700, curSize = 11, curScale = 1, leading = 14;
                PdfFontMap curFont = null;
                var lineBuf = new StringBuilder();
                double lineX = 0, lineY = curY, lineSize = curSize;

                Action flush = () =>
                {
                    string s = Regex.Replace(lineBuf.ToString(), @"\s+", " ").Trim();
                    if (s.Length > 0) rawLines.Add(Tuple.Create(lineY, lineX, lineSize, s));
                    lineBuf.Length = 0;
                };

                // Tokenizare ușoară pe operatori PDF în interiorul BT..ET
                var opRx = new Regex(
                    @"(\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]*>|\[(?:[^\[\]]|\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]*>)*\]|/[A-Za-z0-9_+.\-]+|-?\d+(?:\.\d+)?|\b(?:Tf|Tm|Td|TD|T\*|TL|Tj|TJ|'|\"")\b)",
                    RegexOptions.CultureInvariant);
                var args = new List<string>();
                foreach (Match tm in opRx.Matches(block))
                {
                    string tok = tm.Value;
                    if (tok == "Tf")
                    {
                        if (args.Count >= 2)
                        {
                            string fn = args[args.Count - 2].TrimStart('/');
                            double sz;
                            if (double.TryParse(args[args.Count - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out sz) && sz > 0)
                                curSize = sz;
                            fonts.TryGetValue(fn, out curFont);
                        }
                        args.Clear();
                    }
                    else if (tok == "TL")
                    {
                        double l;
                        if (args.Count >= 1 && double.TryParse(args[args.Count - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out l))
                            leading = Math.Abs(l);
                        args.Clear();
                    }
                    else if (tok == "Tm")
                    {
                        if (args.Count >= 6)
                        {
                            double a, b, c, d, tx, ty;
                            if (double.TryParse(args[args.Count - 6], NumberStyles.Float, CultureInfo.InvariantCulture, out a)
                                && double.TryParse(args[args.Count - 5], NumberStyles.Float, CultureInfo.InvariantCulture, out b)
                                && double.TryParse(args[args.Count - 4], NumberStyles.Float, CultureInfo.InvariantCulture, out c)
                                && double.TryParse(args[args.Count - 3], NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                                && double.TryParse(args[args.Count - 2], NumberStyles.Float, CultureInfo.InvariantCulture, out tx)
                                && double.TryParse(args[args.Count - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out ty))
                            {
                                double sc = Math.Sqrt(c * c + d * d);
                                if (sc > 0.05) curScale = sc;
                                if (Math.Abs(ty - curY) > Math.Max(2.0, curSize * curScale * 0.4))
                                    flush();
                                else if (lineBuf.Length > 0 && tx - curX > Math.Max(2.0, curSize * curScale * 0.25))
                                    lineBuf.Append(' ');
                                curX = tx; curY = ty;
                                if (lineBuf.Length == 0) { lineX = curX; lineY = curY; lineSize = curSize * curScale; }
                            }
                        }
                        args.Clear();
                    }
                    else if (tok == "Td" || tok == "TD")
                    {
                        if (args.Count >= 2)
                        {
                            double dx, dy;
                            if (double.TryParse(args[args.Count - 2], NumberStyles.Float, CultureInfo.InvariantCulture, out dx)
                                && double.TryParse(args[args.Count - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out dy))
                            {
                                if (tok == "TD" && dy != 0) leading = Math.Abs(dy);
                                if (Math.Abs(dy) > 1.5) flush();
                                else if (lineBuf.Length > 0 && Math.Abs(dx) > 1.5) lineBuf.Append(' ');
                                curX += dx; curY += dy;
                                if (lineBuf.Length == 0) { lineX = curX; lineY = curY; lineSize = curSize * curScale; }
                            }
                        }
                        args.Clear();
                    }
                    else if (tok == "T*")
                    {
                        flush();
                        curY -= leading;
                        lineY = curY; lineSize = curSize * curScale;
                        args.Clear();
                    }
                    else if (tok == "Tj" || tok == "'" || tok == "\"")
                    {
                        if (tok != "Tj") { flush(); curY -= leading; lineY = curY; }
                        if (args.Count >= 1)
                        {
                            string s = DecodePdfTextOperand(args[args.Count - 1], curFont);
                            if (lineBuf.Length == 0) { lineX = curX; lineY = curY; lineSize = curSize * curScale; }
                            lineBuf.Append(s);
                        }
                        args.Clear();
                    }
                    else if (tok == "TJ")
                    {
                        if (args.Count >= 1)
                        {
                            string arr = args[args.Count - 1];
                            if (lineBuf.Length == 0) { lineX = curX; lineY = curY; lineSize = curSize * curScale; }
                            foreach (Match item in Regex.Matches(arr, @"(\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]*>|-?\d+(?:\.\d+)?)"))
                            {
                                string iv = item.Value;
                                if (iv.StartsWith("(") || iv.StartsWith("<"))
                                    lineBuf.Append(DecodePdfTextOperand(iv, curFont));
                                else
                                {
                                    double kern;
                                    if (double.TryParse(iv, NumberStyles.Float, CultureInfo.InvariantCulture, out kern) && kern < -180)
                                        lineBuf.Append(' ');
                                }
                            }
                        }
                        args.Clear();
                    }
                    else
                    {
                        args.Add(tok);
                        if (args.Count > 12) args.RemoveAt(0);
                    }
                }
                flush();
            }

            if (rawLines.Count == 0) return sample;

            // Grupăm fragmentele aflate pe același Y (~±3 pt), sortate de sus în jos (Y descrescător în PDF)
            var merged = new List<FirstPageLine>();
            foreach (var grp in rawLines.OrderByDescending(x => x.Item1).ThenBy(x => x.Item2))
            {
                if (merged.Count > 0 && Math.Abs(merged[merged.Count - 1].YRatio - grp.Item1) <= Math.Max(3.0, grp.Item3 * 0.35))
                {
                    var prev = merged[merged.Count - 1];
                    if (!prev.Text.EndsWith(" ", StringComparison.Ordinal) && !grp.Item4.StartsWith(" ", StringComparison.Ordinal))
                        prev.Text += " ";
                    prev.Text += grp.Item4;
                    prev.HeightScore = Math.Max(prev.HeightScore, grp.Item3);
                }
                else
                {
                    merged.Add(new FirstPageLine
                    {
                        Text = grp.Item4,
                        HeightScore = grp.Item3,
                        YRatio = grp.Item1, // temporar Y brut, normalizăm mai jos
                        Centered = grp.Item2 > 110 && grp.Item2 < 400 && grp.Item4.Length < 65
                    });
                }
            }

            double maxY = merged.Max(l => l.YRatio), minY = merged.Min(l => l.YRatio);
            double span = Math.Max(100.0, maxY - minY);
            foreach (var l in merged)
            {
                l.Text = Regex.Replace(l.Text, @"\s+", " ").Trim();
                l.YRatio = Math.Max(0.0, Math.Min(1.0, (maxY - l.YRatio) / span));
                l.Heading = l.HeightScore >= 14.5;
                if (l.Text.Length > 0) sample.Lines.Add(l);
                if (sample.Lines.Count >= 60) break;
            }
            return sample;
        }

        static string DecodePdfTextOperand(string tok, PdfFontMap font)
        {
            var bytes = new List<byte>();
            if (tok.StartsWith("(") && tok.EndsWith(")"))
            {
                string raw = tok.Substring(1, tok.Length - 2);
                for (int i = 0; i < raw.Length; i++)
                {
                    char c = raw[i];
                    if (c == '\\' && i + 1 < raw.Length)
                    {
                        char n = raw[++i];
                        if (n == 'n') bytes.Add((byte)'\n');
                        else if (n == 'r') bytes.Add((byte)'\r');
                        else if (n == 't') bytes.Add((byte)'\t');
                        else if (n == 'b' || n == 'f') bytes.Add((byte)' ');
                        else if (n >= '0' && n <= '7')
                        {
                            int oct = n - '0';
                            for (int k = 0; k < 2 && i + 1 < raw.Length && raw[i + 1] >= '0' && raw[i + 1] <= '7'; k++)
                                oct = oct * 8 + (raw[++i] - '0');
                            bytes.Add((byte)oct);
                        }
                        else if (n == '\r' || n == '\n') { if (n == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n') i++; }
                        else bytes.Add((byte)n);
                    }
                    else bytes.Add((byte)c);
                }
            }
            else if (tok.StartsWith("<") && tok.EndsWith(">"))
            {
                string hex = Regex.Replace(tok.Substring(1, tok.Length - 2), @"\s+", "");
                if (hex.Length % 2 == 1) hex += "0";
                for (int i = 0; i + 1 < hex.Length; i += 2)
                {
                    byte b;
                    if (byte.TryParse(hex.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
                        bytes.Add(b);
                }
            }
            if (bytes.Count == 0) return "";

            if (font != null && (font.UnicodeMap.Count > 0 || font.Diffs.Count > 0))
            {
                var sb = new StringBuilder();
                int step = font.CodeBytes == 2 ? 2 : 1;
                for (int i = 0; i < bytes.Count; i += step)
                {
                    int code = step == 2 && i + 1 < bytes.Count ? (bytes[i] << 8) | bytes[i + 1] : bytes[i];
                    string mapped;
                    if (font.UnicodeMap.TryGetValue(code, out mapped) || font.Diffs.TryGetValue(code, out mapped))
                        sb.Append(mapped);
                    else if (code >= 32 && code < 127)
                        sb.Append((char)code);
                    else if (step == 1 && code >= 160 && code <= 255)
                        sb.Append(Encoding.GetEncoding(1250).GetString(new[] { (byte)code }));
                }
                return sb.ToString();
            }

            if (bytes.Count >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes.ToArray(), 2, bytes.Count - 2);
            try { return Encoding.GetEncoding(1250).GetString(bytes.ToArray()); }
            catch { return Encoding.GetEncoding(28591).GetString(bytes.ToArray()); }
        }

        static bool IsLegiblePage(FirstPageSample s)
        {
            string joined = string.Join(" ", s.Lines.Select(l => l.Text));
            int letters = 0, bad = 0;
            foreach (char c in joined)
            {
                if (char.IsLetter(c)) letters++;
                else if (c == '\uFFFD' || (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')) bad++;
            }
            if (letters < 12) return false;
            return bad <= Math.Max(2, joined.Length / 8);
        }

        static byte[] InflateBytes(byte[] slice)
        {
            if (slice == null || slice.Length < 4) return null;
            foreach (int skip in new[] { 2, 0 })
            {
                try
                {
                    if (slice.Length <= skip) continue;
                    using (var ms = new MemoryStream(slice, skip, slice.Length - skip))
                    using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                    using (var outMs = new MemoryStream())
                    {
                        var buf = new byte[16384];
                        int n;
                        int total = 0;
                        while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                        {
                            outMs.Write(buf, 0, n);
                            total += n;
                            if (total > 2 * 1024 * 1024) break;
                        }
                        if (outMs.Length > 0) return outMs.ToArray();
                    }
                }
                catch { }
            }
            return null;
        }

        static byte[] ReadPrefixBytes(string path, int maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int n = (int)Math.Min(maxBytes, fs.Length);
                var buf = new byte[n];
                int read = 0;
                while (read < n)
                {
                    int r = fs.Read(buf, read, n - read);
                    if (r <= 0) break;
                    read += r;
                }
                return read == n ? buf : buf.Take(read).ToArray();
            }
        }

        static string DecodeTextBuffer(byte[] bytes)
        {
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
                return new StreamReader(new MemoryStream(bytes), true).ReadToEnd();
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch { return Encoding.Default.GetString(bytes); }
        }

        // =====================================================================
        // Etapa B: OCR în lot (Windows.Media.Ocr) DOAR pe primele pagini
        // =====================================================================

        const string BatchOcrScript = @"param([string]$listFile, [int]$maxPages = 6, [string]$lang = '')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
try {
  Add-Type -AssemblyName System.Runtime.WindowsRuntime
  $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
  $null = [Windows.Data.Pdf.PdfDocument, Windows.Foundation, ContentType = WindowsRuntime]
  $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
  $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
  $null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
  $null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]
  $ext = [System.WindowsRuntimeSystemExtensions].GetMethods()
  $asOp = $ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
  $asAct = $ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1
  function Await($op, [type]$t) { $task = $asOp.MakeGenericMethod($t).Invoke($null, @($op)); $null = $task.Wait(-1); $task.Result }
  function AwaitA($op) { $task = $asAct.Invoke($null, @($op)); $null = $task.Wait(-1) }
  $eng = $null
  if ($lang) { $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($lang)) }
  if (-not $eng) { $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
  if (-not $eng) { 'ERR Windows nu are nicio limbă OCR instalată'; exit 3 }
  $paths = [IO.File]::ReadAllLines($listFile, [Text.Encoding]::UTF8)
  foreach ($pdf in $paths) {
    if ([string]::IsNullOrWhiteSpace($pdf)) { continue }
    'FILE ' + $pdf
    try {
      $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($pdf)) ([Windows.Storage.StorageFile])
      $doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
      $limit = [Math]::Min([int]$doc.PageCount, $maxPages)
      $linesSoFar = 0
      for ($i = 0; $i -lt $limit; $i++) {
        $page = $doc.GetPage($i)
        $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
        $opt.DestinationWidth = [uint32]1500
        $ms = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
        AwaitA ($page.RenderToStreamAsync($ms, $opt))
        $dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($ms)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        $res = Await ($eng.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
        'PAGE ' + $i + ' ' + $bmp.PixelWidth + ' ' + $bmp.PixelHeight
        foreach ($l in $res.Lines) {
          $x1 = 1e9; $y1 = 1e9; $x2 = 0; $y2 = 0
          foreach ($wd in $l.Words) { $r = $wd.BoundingRect; if ($r.X -lt $x1) { $x1 = $r.X }; if ($r.Y -lt $y1) { $y1 = $r.Y }; if ($r.X + $r.Width -gt $x2) { $x2 = $r.X + $r.Width }; if ($r.Y + $r.Height -gt $y2) { $y2 = $r.Y + $r.Height } }
          'L ' + [int]$x1 + ' ' + [int]$y1 + ' ' + [int]($x2 - $x1) + ' ' + [int]($y2 - $y1) + ""`t"" + $l.Text
          $linesSoFar++
        }
        'ENDPAGE ' + $i
        $bmp.Dispose(); $ms.Dispose(); $page.Dispose()
      }
    } catch {
      'WARN ' + $_.Exception.Message
    }
    'ENDFILE ' + $pdf
  }
} catch { 'ERR ' + $_.Exception.Message; exit 2 }
";

        static string PowerShellExe
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"); }
        }

        static string PickOcrLang()
        {
            var langs = PdfOcr.Languages();
            return langs.FirstOrDefault(l => l.StartsWith("ro", StringComparison.Ordinal))
                ?? langs.FirstOrDefault(l => l.StartsWith("en", StringComparison.Ordinal))
                ?? langs.FirstOrDefault() ?? "";
        }

        public static async Task<Dictionary<string, List<FirstPageSample>>> RecognizeFirstPagesBatchAsync(
            IList<string> pdfPaths,
            int maxPages,
            Action<string> onFileDone,
            CancellationToken ct)
        {
            var output = new Dictionary<string, List<FirstPageSample>>(StringComparer.OrdinalIgnoreCase);
            if (pdfPaths == null || pdfPaths.Count == 0 || !PdfOcr.Available) return output;

            string work = Path.Combine(Path.GetTempPath(), "BookDownloader-fp-ocr-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                string scriptPath = Path.Combine(work, "fp_ocr.ps1");
                File.WriteAllText(scriptPath, BatchOcrScript, new UTF8Encoding(true));
                string lang = PickOcrLang();

                int workers = Math.Max(1, Math.Min(2, pdfPaths.Count));
                var buckets = new List<string>[workers];
                for (int w = 0; w < workers; w++) buckets[w] = new List<string>();
                for (int i = 0; i < pdfPaths.Count; i++) buckets[i % workers].Add(pdfPaths[i]);

                var tasks = new List<Task>();
                for (int w = 0; w < workers; w++)
                {
                    if (buckets[w].Count == 0) continue;
                    string listFile = Path.Combine(work, "list_" + w + ".txt");
                    File.WriteAllLines(listFile, buckets[w], new UTF8Encoding(false));

                    string curFile = null;
                    FirstPageSample curPage = null;
                    var curList = new List<FirstPageSample>();

                    string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Converter.Quote(scriptPath)
                                + " -listFile " + Converter.Quote(listFile) + " -maxPages " + maxPages
                                + (lang.Length > 0 ? " -lang " + lang : "");

                    tasks.Add(Converter.RunProcess(PowerShellExe, args, line =>
                    {
                        if (line.StartsWith("FILE ", StringComparison.Ordinal))
                        {
                            curFile = line.Substring(5).Trim();
                            curList = new List<FirstPageSample>();
                            curPage = null;
                        }
                        else if (line.StartsWith("PAGE ", StringComparison.Ordinal) && curFile != null)
                        {
                            var p = line.Substring(5).Split(' ');
                            int idx, pw, ph;
                            if (p.Length >= 3 && int.TryParse(p[0], out idx) && int.TryParse(p[1], out pw) && int.TryParse(p[2], out ph))
                                curPage = new FirstPageSample { PageIndex = idx, PageWidth = Math.Max(1, pw), PageHeight = Math.Max(1, ph) };
                        }
                        else if (line.StartsWith("L ", StringComparison.Ordinal) && curPage != null)
                        {
                            int tab = line.IndexOf('\t');
                            if (tab < 0) return;
                            var n = line.Substring(2, tab - 2).Split(' ');
                            int x, y, ww, hh;
                            if (n.Length < 4 || !int.TryParse(n[0], out x) || !int.TryParse(n[1], out y) || !int.TryParse(n[2], out ww) || !int.TryParse(n[3], out hh)) return;
                            string txt = Regex.Replace(line.Substring(tab + 1), @"\s+", " ").Trim();
                            if (txt.Length == 0) return;
                            double mid = x + ww / 2.0;
                            bool centered = ww < curPage.PageWidth * 0.72 && Math.Abs(mid - curPage.PageWidth / 2.0) < curPage.PageWidth * 0.14;
                            curPage.Lines.Add(new FirstPageLine
                            {
                                Text = txt,
                                HeightScore = Math.Max(6, hh),
                                YRatio = (double)y / curPage.PageHeight,
                                Centered = centered,
                                Heading = centered && txt.Length <= 85
                            });
                        }
                        else if (line.StartsWith("ENDPAGE ", StringComparison.Ordinal) && curPage != null)
                        {
                            if (curPage.Lines.Count > 0) curList.Add(curPage);
                            curPage = null;
                        }
                        else if (line.StartsWith("ENDFILE ", StringComparison.Ordinal) && curFile != null)
                        {
                            lock (output) output[curFile] = curList;
                            string donePath = curFile;
                            curFile = null;
                            curPage = null;
                            if (onFileDone != null) onFileDone(donePath);
                        }
                    }, ct));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
            return output;
        }

        // =====================================================================
        // Etapa C: Parsare inteligentă CIP + layout pagină de titlu / articol
        // =====================================================================

        static readonly Regex RoleNoiseRx = new Regex(
            @"(?:traducere|trad\.|translat(?:ed|or)|prefa[tț][aă]|postfa[tț][aă]|cuv[aâ]nt\s+[iî]nainte|introducere\s+de|note\s+(?:de|și)|redactor|lector|corectur|tehnoredact|copert[aă]|design|ilustra[tț]|director|coordonator\s+de\s+colec|tipar|imprimat|copyright|toate\s+drepturile|all\s+rights\s+reserved|descrierea\s+cip|cataloging[- ]in[- ]publication|\bisbn\b|\bissn\b|tipografia|tip[aă]rit\s+la)",
            RegexOptions.IgnoreCase);

        static readonly Regex PublisherOrPlaceRx = new Regex(
            @"\b(?:editura|press|publishing|publishers|verlag|editions|éditions|libr[aă]ria|colec[tț]ia|seria|biblioteca|universitatea|university|academia|institutul|ministerul|facultatea|departamentul|s\.r\.l\.|s\.a\.|bucure[sș]ti|cluj(?:-napoca)?|ia[sș]i|timi[sș]oara|bra[sș]ov|sibiu|craiova|constan[tț]a|oradea|chi[sș]in[aă]u|new\s+york|london|paris|berlin|oxford|cambridge)\b",
            RegexOptions.IgnoreCase);

        static readonly Regex CipStartRx = new Regex(
            @"descrierea\s+cip\s+a\s+bibliotecii\s+na[tț]ionale|cataloging[- ]in[- ]publication\s+data",
            RegexOptions.IgnoreCase);

        static readonly Regex IsbnCandidateRx = new Regex(
            @"(?:ISBN(?:-1[03])?[:\s]*)?((?:97[89][\- ]?)?(?:\d[\- ]?){9}[\dXx])\b",
            RegexOptions.IgnoreCase);

        static readonly Regex DoiCandidateRx = new Regex(
            @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b",
            RegexOptions.IgnoreCase);

        public static FirstPagesResult AnalyzePages(IList<FirstPageSample> pages, string filePath)
        {
            var res = new FirstPagesResult();
            if (pages == null || pages.Count == 0) return res;

            string allText = string.Join("\n", pages.SelectMany(p => p.Lines).Select(l => l.Text));

            // 1. Extragere DOI și ISBN validate
            var doiM = DoiCandidateRx.Match(allText);
            if (doiM.Success) res.Doi = doiM.Groups[1].Value.TrimEnd('.', ',', ';', ')');
            res.Isbn = ExtractValidIsbn(allText);

            // 2. Parsare bloc CIP (România / internațional) — prioritatea cea mai mare
            ParseCipBlock(pages, res);

            // 3. Detectare articol științific (Abstract / Rezumat / DOI pe prima pagină)
            var firstPageText = string.Join("\n", pages[0].Lines.Select(l => l.Text));
            bool looksArticle = res.Doi.Length > 0
                || Regex.IsMatch(firstPageText, @"\b(?:abstract|rezumat|keywords|cuvinte[- ]cheie)\b", RegexOptions.IgnoreCase);
            if (looksArticle && (!res.FoundAny || IsUnknownOrPoorTitle(res.Title, null) || res.Authors.Count == 0))
                ParseArticleFirstPage(pages[0], res);

            // 4. Analiza paginii de titlu / coperții (paginile rarefiate, fără blocuri dense de proză)
            if (IsUnknownOrPoorTitle(res.Title, null) || res.Authors.Count == 0)
                ParseBookTitlePages(pages, res);

            // Curățare finală
            if (!string.IsNullOrWhiteSpace(res.Title))
            {
                res.Title = NormalizeHeadingCase(CleanTitle(res.Title));
                if (IsUnknownOrPoorTitle(res.Title, filePath)) res.Title = "";
            }
            if (res.Authors.Count > 0)
            {
                res.Authors = res.Authors
                    .Select(a => NormalizeAuthorCase(a))
                    .Where(a => !string.IsNullOrWhiteSpace(a) && !BookMetadataReader.IsJunkAuthor(a) && !IsInstitutionOrRole(a))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            return res;
        }

        static string ExtractValidIsbn(string text)
        {
            foreach (Match m in IsbnCandidateRx.Matches(text))
            {
                string raw = Regex.Replace(m.Groups[1].Value, @"[\s\-]", "").ToUpperInvariant();
                if (raw.Length == 13 && IsValidIsbn13(raw)) return raw;
                if (raw.Length == 10 && IsValidIsbn10(raw)) return raw;
            }
            return "";
        }

        static bool IsValidIsbn13(string s)
        {
            if (s.Length != 13 || (!s.StartsWith("978") && !s.StartsWith("979"))) return false;
            int sum = 0;
            for (int i = 0; i < 12; i++)
            {
                if (!char.IsDigit(s[i])) return false;
                sum += (s[i] - '0') * (i % 2 == 0 ? 1 : 3);
            }
            int chk = (10 - (sum % 10)) % 10;
            return s[12] == (char)('0' + chk);
        }

        static bool IsValidIsbn10(string s)
        {
            if (s.Length != 10) return false;
            int sum = 0;
            for (int i = 0; i < 9; i++)
            {
                if (!char.IsDigit(s[i])) return false;
                sum += (s[i] - '0') * (10 - i);
            }
            int last = s[9] == 'X' ? 10 : (char.IsDigit(s[9]) ? s[9] - '0' : -1);
            if (last < 0) return false;
            return (sum + last) % 11 == 0;
        }

        static void ParseCipBlock(IList<FirstPageSample> pages, FirstPagesResult res)
        {
            foreach (var p in pages)
            {
                for (int i = 0; i < p.Lines.Count; i++)
                {
                    if (!CipStartRx.IsMatch(p.Lines[i].Text)) continue;
                    var blockLines = new List<string>();
                    for (int j = i + 1; j < Math.Min(p.Lines.Count, i + 12); j++)
                    {
                        string lt = p.Lines[j].Text.Trim();
                        if (lt.Length == 0) continue;
                        if (Regex.IsMatch(lt, @"^ISBN\b", RegexOptions.IgnoreCase) && blockLines.Count > 0)
                        {
                            var ym = Regex.Match(lt, @"\b(1[89]\d\d|20\d\d)\b");
                            if (ym.Success && !res.Year.HasValue) res.Year = int.Parse(ym.Value);
                            break;
                        }
                        blockLines.Add(lt);
                    }
                    if (blockLines.Count == 0) continue;

                    // În CIP-ul românesc: prima linie poate fi „NUME, PRENUME” (ex: CĂLINESCU, GEORGE)
                    int startIdx = 0;
                    string first = blockLines[0];
                    var headAuthor = Regex.Match(first, @"^([\p{Lu}][\p{L}\-]{1,30},\s*[\p{Lu}][\p{L}\-\s\.]{1,45})$");
                    if (headAuthor.Success && !IsInstitutionOrRole(first))
                    {
                        string reversed = ReverseCommaName(first);
                        if (!BookMetadataReader.IsJunkAuthor(reversed))
                            res.Authors.Add(reversed);
                        startIdx = 1;
                    }

                    string joined = string.Join(" ", blockLines.Skip(startIdx));
                    // Format: „Titlu [: subtitlu] / Autor1, Autor2 ; trad. ... - Oraș : Editura, An”
                    var cipEntry = Regex.Match(joined, @"^(.{2,180}?)\s*/\s*([^;—\-]{2,120})");
                    if (cipEntry.Success)
                    {
                        string candTitle = CleanTitle(cipEntry.Groups[1].Value);
                        if (!IsUnknownOrPoorTitle(candTitle, null))
                            res.Title = candTitle;
                        string rawAuth = cipEntry.Groups[2].Value.Trim();
                        if (res.Authors.Count == 0 && !RoleNoiseRx.IsMatch(rawAuth) && !IsInstitutionOrRole(rawAuth))
                        {
                            foreach (var a in AuthorParser.Parse(rawAuth, ""))
                                if (!BookMetadataReader.IsJunkAuthor(a) && !IsInstitutionOrRole(a))
                                    res.Authors.Add(a);
                        }
                    }
                    else
                    {
                        // Format englez CIP („Title:” / „Names:”)
                        var tm = Regex.Match(joined, @"\bTitle\s*:\s*([^/\n]{2,160})", RegexOptions.IgnoreCase);
                        if (tm.Success && string.IsNullOrEmpty(res.Title)) res.Title = CleanTitle(tm.Groups[1].Value);
                        var nm = Regex.Match(joined, @"\bNames\s*:\s*([^;\.\n]{2,120})", RegexOptions.IgnoreCase);
                        if (nm.Success && res.Authors.Count == 0)
                        {
                            foreach (var a in AuthorParser.Parse(nm.Groups[1].Value, ""))
                                if (!BookMetadataReader.IsJunkAuthor(a) && !IsInstitutionOrRole(a)) res.Authors.Add(a);
                        }
                    }

                    var pubYr = Regex.Match(joined, @":\s*([^,:\d]{2,50}),\s*(1[89]\d\d|20\d\d)\b");
                    if (pubYr.Success)
                    {
                        if (string.IsNullOrEmpty(res.Venue)) res.Venue = pubYr.Groups[1].Value.Trim();
                        if (!res.Year.HasValue) res.Year = int.Parse(pubYr.Groups[2].Value);
                    }
                    else
                    {
                        var ym = Regex.Match(joined, @"\b(1[89]\d\d|20\d\d)\b");
                        if (ym.Success && !res.Year.HasValue) res.Year = int.Parse(ym.Value);
                    }
                    if (res.FoundAny) return;
                }
            }
        }

        static void ParseArticleFirstPage(FirstPageSample p0, FirstPagesResult res)
        {
            int absIdx = p0.Lines.FindIndex(l => Regex.IsMatch(l.Text, @"^(?:abstract|rezumat)\b", RegexOptions.IgnoreCase));
            int limit = absIdx > 0 ? absIdx : Math.Min(p0.Lines.Count, 18);
            var topLines = new List<FirstPageLine>();
            for (int i = 0; i < limit; i++)
            {
                var l = p0.Lines[i];
                if (i == 0 && Regex.IsMatch(l.Text, @"\b(?:journal|revist|vol\.|no\.|nr\.|issn|proceedings|annals|acta|available\s+online)\b", RegexOptions.IgnoreCase))
                    continue;
                if (RoleNoiseRx.IsMatch(l.Text)) continue;
                topLines.Add(l);
            }
            if (topLines.Count == 0) return;

            var titleCandidates = topLines.Where(l => !LooksLikePersonNameLine(l.Text) && !IsInstitutionOrRole(l.Text) && l.Text.Length >= 8).ToList();
            if (titleCandidates.Count > 0)
            {
                double maxH = titleCandidates.Max(l => l.HeightScore);
                var picked = titleCandidates.Where(l => l.HeightScore >= maxH * 0.85).Take(3).Select(l => l.Text);
                string cand = CleanTitle(string.Join(" ", picked));
                if (!IsUnknownOrPoorTitle(cand, null) && IsUnknownOrPoorTitle(res.Title, null))
                    res.Title = cand;
            }

            if (res.Authors.Count == 0)
            {
                foreach (var l in topLines)
                {
                    if (IsInstitutionOrRole(l.Text) || l.Text.Contains("@")) continue;
                    string stripped = Regex.Replace(l.Text, @"[\d\*†‡§]+(?=\s|,|$)", "").Trim(' ', ',', ';');
                    if (LooksLikeAuthorListLine(stripped))
                    {
                        foreach (var a in AuthorParser.Parse(stripped, ""))
                            if (!BookMetadataReader.IsJunkAuthor(a) && !IsInstitutionOrRole(a)) res.Authors.Add(a);
                        if (res.Authors.Count > 0) break;
                    }
                }
            }
            res.IsArticle = true;
        }

        static void ParseBookTitlePages(IList<FirstPageSample> pages, FirstPagesResult res)
        {
            // Păstrăm doar paginile de început care arată a copertă / pagină de gardă / pagină de titlu (nu text dens)
            var titlePages = pages.Where(p => p.PageIndex <= 4 && p.Lines.Count > 0 && p.Lines.Count <= 26 && p.Lines.Count(l => l.Text.Length > 75) <= 4).ToList();
            if (titlePages.Count == 0) titlePages = pages.Take(2).ToList();

            string bestAuthor = "";
            double bestAuthorScore = -1;
            string bestTitle = "";
            double bestTitleScore = -1;

            foreach (var p in titlePages)
            {
                double maxH = p.Lines.Max(l => l.HeightScore);
                for (int i = 0; i < p.Lines.Count; i++)
                {
                    var l = p.Lines[i];
                    string txt = l.Text.Trim();
                    if (txt.Length < 3) continue;
                    if (RoleNoiseRx.IsMatch(txt)) continue;
                    if (i > 0 && RoleNoiseRx.IsMatch(p.Lines[i - 1].Text)) continue; // linia imediat următoare unei etichete („Traducere de:” -> nume traducător)

                    // An și editură (opțional)
                    if (!res.Year.HasValue)
                    {
                        var ym = Regex.Match(txt, @"^\s*(?:[A-Za-zșțâîăȘȚÂÎĂ\-\s]+,?\s*)?(1[89]\d\d|20\d\d)\s*$");
                        if (ym.Success) res.Year = int.Parse(ym.Groups[1].Value);
                    }
                    if (string.IsNullOrEmpty(res.Venue) && Regex.IsMatch(txt, @"\b(editura|press|publishing|editions)\b", RegexOptions.IgnoreCase) && txt.Length <= 60)
                        res.Venue = txt;

                    if (IsInstitutionOrRole(txt)) continue;

                    // Verificare autor explicit („de ...”, „by ...”)
                    var byM = Regex.Match(txt, @"^(?:de|by|par|von)\s+(.{4,55})$", RegexOptions.IgnoreCase);
                    if (byM.Success && LooksLikePersonNameLine(byM.Groups[1].Value))
                    {
                        double sc = 120 + (l.Centered ? 15 : 0) - p.PageIndex * 4;
                        if (sc > bestAuthorScore) { bestAuthorScore = sc; bestAuthor = byM.Groups[1].Value.Trim(); }
                        continue;
                    }

                    // Linie candidat de autor (2-4 cuvinte de nume propriu, în jumătatea de sus)
                    bool isTopLargest = maxH >= 16 && l.HeightScore >= maxH * 0.96 && p.Lines.Count(x => x.HeightScore >= maxH * 0.96) == 1;
                    if (res.Authors.Count == 0 && !isTopLargest && LooksLikePersonNameLine(txt) && l.YRatio <= 0.65)
                    {
                        double sc = 70 + (l.Centered ? 15 : 0) + (l.YRatio < 0.35 ? 12 : 0) + Math.Min(25, l.HeightScore) - p.PageIndex * 3;
                        if (sc > bestAuthorScore) { bestAuthorScore = sc; bestAuthor = txt; }
                        continue;
                    }

                    // Bloc candidat de titlu (unim linii consecutive cu font apropiat)
                    if (txt.Length >= 3 && txt.Length <= 140 && !Regex.IsMatch(txt, @"^(?:vol\.|capitol|partea|cuprins|prefa[tț][aă]|introducere)\b", RegexOptions.IgnoreCase))
                    {
                        var titleParts = new List<string> { txt };
                        double h0 = l.HeightScore;
                        int j = i + 1;
                        while (j < p.Lines.Count && titleParts.Count < 3)
                        {
                            var nx = p.Lines[j];
                            if (RoleNoiseRx.IsMatch(nx.Text) || IsInstitutionOrRole(nx.Text) || LooksLikePersonNameLine(nx.Text)) break;
                            if (Math.Abs(nx.HeightScore - h0) <= Math.Max(3.0, h0 * 0.22) && Math.Abs(nx.YRatio - p.Lines[j - 1].YRatio) <= 0.14)
                            {
                                titleParts.Add(nx.Text.Trim());
                                j++;
                            }
                            else break;
                        }
                        string candT = CleanTitle(string.Join(" ", titleParts));
                        if (!IsUnknownOrPoorTitle(candT, null))
                        {
                            double sc = (h0 / Math.Max(1.0, maxH)) * 60.0 + (l.Centered ? 18 : 0) + (l.YRatio <= 0.6 ? 12 : 0) + (titleParts.Count > 1 ? 8 : 0) - p.PageIndex * 4;
                            if (sc > bestTitleScore) { bestTitleScore = sc; bestTitle = candT; }
                        }
                    }
                }
            }

            if (IsUnknownOrPoorTitle(res.Title, null) && !string.IsNullOrWhiteSpace(bestTitle))
                res.Title = bestTitle;
            if (res.Authors.Count == 0 && !string.IsNullOrWhiteSpace(bestAuthor))
            {
                foreach (var a in AuthorParser.Parse(bestAuthor, ""))
                    if (!BookMetadataReader.IsJunkAuthor(a) && !IsInstitutionOrRole(a)) res.Authors.Add(a);
            }
        }

        static bool IsInstitutionOrRole(string s)
        {
            return RoleNoiseRx.IsMatch(s ?? "") || PublisherOrPlaceRx.IsMatch(s ?? "");
        }

        static readonly HashSet<string> NonPersonTitleWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "istoria", "istorie", "history", "filozofia", "filozofiei", "filosofia", "filosofiei", "filosofie", "filozofie", "philosophy",
            "literatura", "literaturii", "literature", "teoria", "teorie", "theory", "introducere", "introduction",
            "principiile", "principii", "principles", "elemente", "elements", "tratat", "treatise",
            "curs", "manual", "compendiu", "compendium", "dictionar", "dictionary", "enciclopedie", "encyclopedia",
            "antologie", "anthology", "povestiri", "nuvele", "poezii", "poeme", "romanul", "roman", "opere", "complete", "alese",
            "critica", "critique", "logica", "logic", "etica", "ethics", "estetica", "metafizica", "psihologia", "sociologia",
            "economia", "dreptul", "medicina", "matematica", "fizica", "chimia", "biologia", "geografia", "gramatica",
            "studii", "studies", "eseuri", "essays", "articole", "articles", "scrieri", "works",
            "moderne", "modern", "moderna", "contemporane", "contemporan", "generale", "general", "fundamentale",
            "universale", "universal", "romane", "romana", "romanesc", "romaneasca", "romani", "volumul", "partea", "capitolul",
            "cuprins", "prefata", "postfata", "anexa", "bibliografie", "the", "and", "for", "with", "from", "into", "about"
        };

        static bool LooksLikePersonNameLine(string s)
        {
            string t = Regex.Replace(s ?? "", @"\s+", " ").Trim(' ', ',', '.', ':', ';', '-', '–');
            if (t.Length < 4 || t.Length > 55) return false;
            if (Regex.IsMatch(t, @"\d")) return false;
            if (IsInstitutionOrRole(t)) return false;
            var words = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2 || words.Length > 4) return false;
            int valid = 0;
            foreach (var raw in words)
            {
                string w = raw.Trim('.', ',');
                if (w.Length == 0) return false;
                string wf = Relevance.Fold(w);
                if (NonPersonTitleWords.Contains(wf)) return false;
                if (Regex.IsMatch(w, @"^(?:de|la|von|van|der|den|del|di|da)$", RegexOptions.IgnoreCase)) continue;
                if (!Regex.IsMatch(w, @"^[\p{Lu}][\p{L}\-']*\.?$")) return false;
                if (w.Length >= 2) valid++;
            }
            return valid >= 2;
        }

        static bool LooksLikeAuthorListLine(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length > 160) return false;
            var parts = s.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return LooksLikePersonNameLine(parts[0]);
            int ok = 0;
            foreach (var p in parts)
            {
                if (LooksLikePersonNameLine(p)) ok++;
                else return false;
            }
            return ok >= 1;
        }

        static string ReverseCommaName(string s)
        {
            var p = s.Split(new[] { ',' }, 2);
            if (p.Length != 2) return s.Trim();
            return (p[1].Trim() + " " + p[0].Trim()).Trim();
        }

        static string CleanTitle(string s)
        {
            string t = Regex.Replace(s ?? "", @"\s+", " ").Trim();
            t = t.Trim(' ', '/', ':', ';', '-', '–', '—', '.', '"', '„', '”');
            return t;
        }

        static string NormalizeAuthorCase(string a)
        {
            string t = Regex.Replace(a ?? "", @"\s+", " ").Trim();
            if (t.Length == 0) return "";
            if (t == t.ToUpperInvariant() || t == t.ToLowerInvariant())
                return CultureInfo.GetCultureInfo("ro-RO").TextInfo.ToTitleCase(t.ToLower(CultureInfo.GetCultureInfo("ro-RO")));
            return t;
        }

        static string NormalizeHeadingCase(string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return "";
            bool allCaps = t == t.ToUpperInvariant() && Regex.IsMatch(t, @"\p{L}");
            if (!allCaps) return t;
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            var words = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (Regex.IsMatch(w, @"^[IVXLC]{1,6}[\.,:;]?$")) continue;
                string low = w.ToLower(ro);
                if (i == 0) words[i] = char.ToUpper(low[0], ro) + low.Substring(1);
                else words[i] = low;
            }
            return string.Join(" ", words);
        }
    }
}
