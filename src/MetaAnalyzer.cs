using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataDetector
{
    public static class MetadataAnalyzer
    {
        sealed class Signal<T>
        {
            public T Value;
            public int Confidence;
            public string Source = "";
        }

        sealed class FilenameInfo
        {
            public string Title = "";
            public readonly List<string> Authors = new List<string>();
            public int? Year;
            public string Publisher = "";
            public string City = "";
            public string Edition = "";
            public string Isbn = "";
            public string DocumentTypeHint = "";
            public bool IsStructuredAnnas;
            public bool IsOpaqueSlug;
            public int Confidence;
        }

        sealed class CipInfo
        {
            public string Title = "";
            public readonly List<string> Authors = new List<string>();
            public readonly List<string> Translators = new List<string>();
            public readonly List<string> Editors = new List<string>();
            public int? Year;
            public string Publisher = "";
            public string City = "";
            public string Series = "";
            public string Cdu = "";
            public readonly List<string> Subjects = new List<string>();
            public string Isbn = "";
            public int PageIndex;
        }

        public static DetectedMetadata Analyze(DocumentExtract doc, OnlineLookup online, string filenameTemplate)
        {
            var sw = Stopwatch.StartNew();
            var res = new DetectedMetadata
            {
                FilePath = doc.FilePath,
                FileName = doc.FileName,
                Extension = doc.Extension,
                FileSizeBytes = doc.FileSize,
                FileDate = doc.FileDate,
                UsedOcr = doc.UsedOcr,
                PageCount = doc.ExactPageCount,
                PageCountConfidence = doc.PageCountConfidence,
                PageCountSource = string.IsNullOrEmpty(doc.PageCountSource) ? "necunoscut" : doc.PageCountSource
            };
            foreach (var d in doc.Diagnostics) res.Trace.Add("[Reader] " + d);
            if (doc.UsedOcr)
                res.Trace.Add("[OCR] Folosit pe pagini selectate (" + doc.OcrLanguage + "), extrase " + doc.Pages.Count + " zone/pagini.");

            // 0. Foaia de gardă JSTOR: îi citim datele și o scoatem din pagini (nu e pagina de titlu a lucrării)
            JstorInfo jstor = null;
            try { jstor = JstorCover.Extract(doc, s => IsPlausiblePersonName(s, true), res.Trace); }
            catch (Exception ex) { res.Trace.Add("[JSTOR] " + ex.Message); }

            // 1. Clasificarea rolului fiecărei pagini
            ClassifyPages(doc.Pages);
            foreach (var p in doc.Pages)
            {
                string tag = "Pag." + (p.PageIndex + 1)
                    + (p.SubPage == 1 ? "L" : p.SubPage == 2 ? "R" : "")
                    + (p.IsBackMatter ? "[spate]" : "")
                    + " [" + p.Role + (string.IsNullOrEmpty(p.RoleReason) ? "" : ": " + p.RoleReason) + ", " + p.Lines.Count + " linii]";
                res.ExtractedPagesSummary.Add(tag);
                res.Trace.Add("[Layout] " + tag);
            }

            // 2. Identificatori stricți (DOI + ISBN) din text, XMP, Info și nume fișier
            string allDocText = string.Join("\n", doc.Pages.SelectMany(p => p.Lines).Select(l => l.Text));
            res.Doi = ExtractDoi(allDocText, doc.Embedded, doc.FileName);
            if (!string.IsNullOrEmpty(res.Doi)) res.Trace.Add("[ID] DOI detectat: " + res.Doi);

            res.Isbn = ExtractBestIsbn(doc.Pages, doc.Embedded, doc.FileName);
            if (!string.IsNullOrEmpty(res.Isbn)) res.Trace.Add("[ID] ISBN validat: " + res.Isbn);

            // 3. Parsare nume fișier
            var fn = ParseFilename(doc.FileName);
            if (string.IsNullOrEmpty(res.Isbn) && !string.IsNullOrEmpty(fn.Isbn)) res.Isbn = fn.Isbn;
            res.Trace.Add("[Filename] Titlu=\"" + fn.Title + "\", Autori=\"" + string.Join(", ", fn.Authors) + "\", An="
                + (fn.Year.HasValue ? fn.Year.Value.ToString() : "?") + ", Struct=" + fn.IsStructuredAnnas + ", Slug=" + fn.IsOpaqueSlug);

            // 4. Evaluare metadate încorporate (XMP / Info / EPUB OPF / DOCX Core)
            EvaluateEmbeddedMeta(doc.Embedded, doc.FileName, res.Trace);

            // 5. Parsare bloc CIP (România / Internațional) din față și din spate
            var cip = ExtractCip(doc.Pages);
            if (cip != null)
            {
                if (!string.IsNullOrEmpty(cip.Isbn) && string.IsNullOrEmpty(res.Isbn)) res.Isbn = cip.Isbn;
                res.Trace.Add("[CIP pag." + (cip.PageIndex + 1) + "] Titlu=\"" + cip.Title + "\", Autori=\"" + string.Join(", ", cip.Authors)
                    + "\", An=" + (cip.Year.HasValue ? cip.Year.Value.ToString() : "?") + ", Editura=\"" + cip.Publisher + "\"");
            }

            // 5b. Early Journal Content: titlul și autorul din paginile articolului sau din numele original al fișierului
            if (jstor != null && (!jstor.HasTitle || jstor.Authors.Count == 0))
            {
                string jl = DetectLanguageCode(allDocText, doc.Embedded, null);
                JstorCover.FillFromArticlePages(jstor, doc.Pages, jl, s => IsPlausiblePersonName(s, true), res.Trace);
                if (!string.IsNullOrEmpty(doc.OriginalFileName))
                {
                    var ofn = ParseFilename(doc.OriginalFileName);
                    if (!jstor.HasTitle && !ofn.IsOpaqueSlug && IsGoodTitle(ofn.Title)) jstor.Title = ofn.Title;
                    if (jstor.Authors.Count == 0 && ofn.Authors.Count > 0) { jstor.Authors.AddRange(ofn.Authors); jstor.AuthorSource = "Nume original"; }
                    if (!jstor.Year.HasValue && ofn.Year.HasValue) jstor.Year = ofn.Year;
                }
                JstorCover.FillJournalFromHeaders(jstor, doc.Pages);
                JstorCover.FillAuthorFromSignature(jstor, doc.Pages, jl, s => IsPlausiblePersonName(s, false), res.Trace);
            }

            // 6. Căutare online autoritativă (DOI / ISBN / verificare candidat)
            OnlineBookHit onlineHit = null;
            if (online != null && jstor != null)
            {
                // DOI-ul articolelor JSTOR se deduce din numărul lor; îl păstrăm doar dacă răspunsul descrie chiar articolul
                string jd = !string.IsNullOrEmpty(jstor.Doi) ? jstor.Doi : res.Doi;
                if (!string.IsNullOrEmpty(jd) && !jstor.IsChapter)
                {
                    var hit = online.LookupByDoi(jd);
                    if (JstorCover.Matches(hit, jstor, new HashSet<string>(TextUtil.ContentWords(allDocText), StringComparer.Ordinal)))
                    {
                        onlineHit = hit;
                        res.Doi = jd;
                        res.Trace.Add("[Online DOI JSTOR] " + hit.Source + ": \"" + hit.Title + "\" | " + string.Join(", ", hit.Authors) + " (" + hit.Year + ")");
                    }
                    else res.Trace.Add("[Online DOI JSTOR] " + jd + (hit == null ? ": fără răspuns." : ": alt articol (\"" + hit.Title + "\"), ignorat."));
                }
            }
            else if (online != null)
            {
                if (!string.IsNullOrEmpty(res.Doi))
                {
                    onlineHit = online.LookupByDoi(res.Doi);
                    if (onlineHit != null)
                        res.Trace.Add("[Online DOI] " + onlineHit.Source + ": \"" + onlineHit.Title + "\" | " + string.Join(", ", onlineHit.Authors) + " (" + onlineHit.Year + ")");
                }
                if (onlineHit == null && !string.IsNullOrEmpty(res.Isbn))
                {
                    var isbnHits = online.LookupByIsbn(res.Isbn);
                    if (isbnHits.Count > 0)
                    {
                        onlineHit = isbnHits[0];
                        res.Trace.Add("[Online ISBN] " + onlineHit.Source + ": \"" + onlineHit.Title + "\" | " + string.Join(", ", onlineHit.Authors) + " (" + onlineHit.Year + ")");
                    }
                }
            }

            // 6b. Vocabularul local pentru corectura OCR: dicționarul Windows (ro/en) + cuvintele din paginile citite
            var repairCtx = RepairContext.FromText(allDocText, DetectLanguageCode(allDocText, doc.Embedded, null));
            SpellLexicon.NoteDocumentLanguage(repairCtx.Lang);
            if (cip != null)
            {
                cip.Title = RepairTitleSafe(cip.Title, repairCtx, res.Trace);
                CleanAuthorList(cip.Authors, repairCtx);
            }
            if (!string.IsNullOrEmpty(fn.Title)) fn.Title = RepairTitleSafe(fn.Title, repairCtx, null);
            CleanAuthorList(fn.Authors, repairCtx);

            // 7. Extragere candidați din layout-ul paginilor de titlu / copertă / articol
            var docWords = new HashSet<string>(TextUtil.ContentWords(allDocText), StringComparer.Ordinal);
            var fnWords = new HashSet<string>(TextUtil.ContentWords(Path.GetFileNameWithoutExtension(doc.FileName ?? "")), StringComparer.Ordinal);

            string layoutTitle = "";
            string layoutTitleSrc = "";
            int layoutTitleConf = 0;
            var layoutAuthors = new List<string>();
            string layoutAuthorSrc = "";
            int layoutAuthorConf = 0;
            ExtractLayoutTitleAndAuthor(doc.Pages, fn, doc.Embedded, out layoutTitle, out layoutTitleConf, out layoutTitleSrc,
                layoutAuthors, out layoutAuthorConf, out layoutAuthorSrc, res.Trace);

            string rhTitle = "";
            string rhTitleSrc = "";
            int rhTitleConf = 0;
            var rhAuthors = new List<string>();
            string rhAuthorSrc = "";
            int rhAuthorConf = 0;
            ExtractRunningHeaders(doc.Pages, out rhTitle, out rhTitleConf, out rhTitleSrc,
                rhAuthors, out rhAuthorConf, out rhAuthorSrc, res.Trace);

            // corectura OCR a candidaților înainte de verificarea online (căutarea găsește lucrarea după cuvinte reale)
            layoutTitle = RepairTitleSafe(layoutTitle, repairCtx, res.Trace);
            rhTitle = RepairTitleSafe(rhTitle, repairCtx, res.Trace);
            CleanAuthorList(layoutAuthors, repairCtx);
            CleanAuthorList(rhAuthors, repairCtx);

            // Verificare online pe bază de candidat (când lipsește ISBN/DOI și avem titlu + autor/doc)
            if (online != null && onlineHit == null && jstor == null)
            {
                string candT = !string.IsNullOrEmpty(layoutTitle) ? layoutTitle
                             : (cip != null && !string.IsNullOrEmpty(cip.Title)) ? cip.Title
                             : !string.IsNullOrEmpty(rhTitle) ? rhTitle
                             : (!string.IsNullOrEmpty(fn.Title) && !fn.IsOpaqueSlug) ? fn.Title : "";
                var candA = layoutAuthors.Count > 0 ? layoutAuthors
                          : (cip != null && cip.Authors.Count > 0) ? cip.Authors
                          : rhAuthors.Count > 0 ? rhAuthors
                          : fn.Authors;
                if (!string.IsNullOrEmpty(candT))
                {
                    var probe = online.VerifyCandidateOnline(candT, candA, docWords, fnWords);
                    if ((probe == null || !probe.VerifiedAgainstDoc) && !string.IsNullOrEmpty(fn.Title) && !fn.IsOpaqueSlug && TextUtil.Fold(fn.Title) != TextUtil.Fold(candT))
                    {
                        var probeFn = online.VerifyCandidateOnline(fn.Title, candA.Count > 0 ? candA : fn.Authors, docWords, fnWords);
                        if (probeFn != null && probeFn.VerifiedAgainstDoc) probe = probeFn;
                    }
                    if (probe != null && probe.VerifiedAgainstDoc)
                    {
                        onlineHit = probe;
                        res.Trace.Add("[Online Verificat] " + probe.Source + " (" + probe.VerifyReason + "): \"" + probe.Title + "\" | "
                            + string.Join(", ", probe.Authors) + " (" + probe.Year + ")");
                    }
                    else
                    {
                        res.Trace.Add("[Online Verificare] Niciun rezultat verificat cu prag strict pentru \"" + candT + "\".");
                    }
                }
            }

            if (onlineHit != null) res.UsedOnline = true;

            // 8. Extragere an și editură din pagina de copyright / colofon / copertă
            int? imprintYear = null;
            int imprintYearConf = 0;
            string imprintYearSrc = "";
            string imprintPublisher = "";
            ExtractImprintYear(doc.Pages, out imprintYear, out imprintYearConf, out imprintYearSrc, out imprintPublisher, res.Trace);

            // 9. Fuziunea semnalelor pentru TITLU
            var titleSignals = new List<Signal<string>>();
            if (cip != null && IsGoodTitle(cip.Title))
                titleSignals.Add(new Signal<string> { Value = cip.Title, Confidence = 95, Source = "CIP" });
            if (onlineHit != null && onlineHit.VerifiedAgainstDoc && IsGoodTitle(onlineHit.Title))
                titleSignals.Add(new Signal<string> { Value = onlineHit.Title, Confidence = onlineHit.QueryKind == "title_author" ? 89 : 95, Source = "Online:" + onlineHit.Source });
            foreach (var emb in doc.Embedded)
            {
                if (!emb.TitleLooksJunk && IsGoodTitle(emb.Title))
                {
                    string embCleanTitle = emb.Title;
                    // Format patristic românesc: "PSB 23 - Sfântul Ioan Gură de Aur, Omilii la Matei"
                    var psbM = Regex.Match(embCleanTitle, @"^(PSB\s*\d+)\s*[-–—]\s*([^,]{4,55}),\s*(.{3,160})$", RegexOptions.IgnoreCase);
                    if (psbM.Success)
                        embCleanTitle = TextUtil.CollapseWs(psbM.Groups[3].Value) + " (" + psbM.Groups[1].Value.ToUpperInvariant() + ")";
                    int c = emb.Source == "EpubOpf" ? 90 : emb.Source == "PdfXmp" ? 86 : 78;
                    embCleanTitle = RepairTitleSafe(embCleanTitle, repairCtx, null);
                    if (IsGoodTitle(embCleanTitle))
                        titleSignals.Add(new Signal<string> { Value = embCleanTitle, Confidence = c, Source = emb.Source });
                }
            }
            if (IsGoodTitle(layoutTitle))
                titleSignals.Add(new Signal<string> { Value = layoutTitle, Confidence = layoutTitleConf, Source = layoutTitleSrc });
            if (IsGoodTitle(rhTitle))
                titleSignals.Add(new Signal<string> { Value = rhTitle, Confidence = rhTitleConf, Source = rhTitleSrc });
            if (IsGoodTitle(fn.Title))
                titleSignals.Add(new Signal<string> { Value = fn.Title, Confidence = fn.IsStructuredAnnas ? 84 : (fn.IsOpaqueSlug ? 52 : 70), Source = "Nume fișier" });

            foreach (var ts in titleSignals) ts.Value = MetaTextRepair.SanitizeChars(ts.Value);
            var bestTitle = PickBestTitle(titleSignals, fn, onlineHit, cip, res.Trace);
            if (jstor != null)
            {
                // titlul tipărit pe foaia JSTOR e exact; la foile scanate (OCR) sau fără date preferăm forma verificată online
                bool preferOnline = onlineHit != null && IsGoodTitle(onlineHit.Title) && (!jstor.TitleFromCover || jstor.FromOcr);
                string jt = preferOnline ? onlineHit.Title : jstor.Title;
                if (IsGoodTitle(jt) || (jstor.TitleFromCover && jt.Length >= 3))
                {
                    bestTitle = new Signal<string>
                    {
                        Value = TextUtil.NormalizeHeadingCase(MetaTextRepair.SanitizeChars(jt)),
                        Confidence = preferOnline || jstor.TitleFromCover ? 97 : 86,
                        Source = preferOnline ? "Online:" + onlineHit.Source : jstor.TitleFromCover ? "Foaie JSTOR" : "Prima pagină (JSTOR)"
                    };
                    res.Trace.Add("[Fusion Title] JSTOR: \"" + bestTitle.Value + "\" (" + bestTitle.Source + ").");
                }
            }
            if (bestTitle != null)
            {
                res.Title = bestTitle.Value;
                res.TitleConfidence = bestTitle.Confidence;
                res.TitleSource = bestTitle.Source;
            }
            else
            {
                // nume de fișier fără sufixele puse de aplicație („ (2003, 4 pag.)”, „[Carte]”, „[Articol · …]”)
                string fbName = Path.GetFileNameWithoutExtension(doc.FileName ?? "Document");
                fbName = Regex.Replace(fbName, @"\s*\[(?:Carte|Articol)[^\]]*\]", "", RegexOptions.IgnoreCase);
                fbName = Regex.Replace(fbName, @"(?:\s*\((?:\d{4},\s*)?\d+\s*pag\.\))+", "");
                res.Title = MetaTextRepair.SanitizeChars(TextUtil.CollapseWs(fbName));
                res.TitleConfidence = 30;
                res.TitleSource = "Fallback nume fișier";
                res.Warnings.Add("Titlul nu a putut fi confirmat din pagini.");
            }

            // 10. Fuziunea semnalelor pentru AUTORI
            var authorSignals = new List<Signal<List<string>>>();
            if (cip != null && cip.Authors.Count > 0)
                authorSignals.Add(new Signal<List<string>> { Value = cip.Authors, Confidence = 96, Source = "CIP" });
            if (onlineHit != null && onlineHit.VerifiedAgainstDoc && onlineHit.Authors.Count > 0)
                authorSignals.Add(new Signal<List<string>> { Value = onlineHit.Authors.Select(a => NormalizeDisplayAuthor(a)).ToList(), Confidence = onlineHit.QueryKind == "title_author" ? 90 : 95, Source = "Online:" + onlineHit.Source });
            foreach (var emb in doc.Embedded)
            {
                if (!emb.AuthorLooksJunk && emb.Authors.Count > 0)
                {
                    var valid = emb.Authors.Where(a => IsPlausiblePersonName(a, true)).Select(a => NormalizeDisplayAuthor(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (valid.Count > 0)
                    {
                        int c = emb.Source == "EpubOpf" ? 90 : emb.Source == "PdfXmp" ? 86 : 76;
                        authorSignals.Add(new Signal<List<string>> { Value = valid, Confidence = c, Source = emb.Source });
                    }
                }
                else if (!emb.TitleLooksJunk && !string.IsNullOrEmpty(emb.Title))
                {
                    var psbM = Regex.Match(emb.Title, @"^(PSB\s*\d+)\s*[-–—]\s*([^,]{4,55}),\s*(.{3,160})$", RegexOptions.IgnoreCase);
                    if (psbM.Success && IsPlausiblePersonName(psbM.Groups[2].Value, true))
                        authorSignals.Add(new Signal<List<string>> { Value = new List<string> { NormalizeDisplayAuthor(psbM.Groups[2].Value) }, Confidence = 86, Source = emb.Source + ":Titlu" });
                }
            }
            if (layoutAuthors.Count > 0)
                authorSignals.Add(new Signal<List<string>> { Value = layoutAuthors, Confidence = layoutAuthorConf, Source = layoutAuthorSrc });
            if (rhAuthors.Count > 0)
                authorSignals.Add(new Signal<List<string>> { Value = rhAuthors, Confidence = rhAuthorConf, Source = rhAuthorSrc });
            if (fn.Authors.Count > 0)
                authorSignals.Add(new Signal<List<string>> { Value = fn.Authors, Confidence = fn.IsStructuredAnnas ? 84 : 74, Source = "Nume fișier" });

            foreach (var asg in authorSignals) { asg.Value = new List<string>(asg.Value); CleanAuthorList(asg.Value, repairCtx); }
            authorSignals.RemoveAll(a => a.Value.Count == 0);
            var bestAuth = PickBestAuthors(authorSignals, res.Title, res.Trace);
            if (jstor != null)
            {
                bool cover = jstor.TitleFromCover && jstor.Authors.Count > 0;
                var ja = cover || onlineHit == null || onlineHit.Authors.Count == 0 ? jstor.Authors : onlineHit.Authors;
                var names = ja.Select(a => NormalizeDisplayAuthor(a)).Where(a => a.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count > 0)
                    bestAuth = new Signal<List<string>>
                    {
                        Value = names,
                        Confidence = cover || ja != jstor.Authors ? 97 : 84,
                        Source = ja != jstor.Authors ? "Online:" + onlineHit.Source : cover ? "Foaie JSTOR" : jstor.AuthorSource
                    };
            }
            if (bestAuth != null)
            {
                res.Authors.AddRange(bestAuth.Value);
                res.AuthorConfidence = bestAuth.Confidence;
                res.AuthorSource = bestAuth.Source;
            }
            else
            {
                res.AuthorConfidence = 0;
                res.AuthorSource = "Nedetectat";
            }

            // Curățăm titlul dacă cumva include numele autorului la început ("Platon - Phaidon" sau "Karl Popper ...")
            res.Title = StripRedundantAuthorFromTitle(res.Title, res.Authors);
            // titlul scris digital pe foaia JSTOR nu are greșeli de scanare; corectura ar strica nume străine („Plotin” → „Plot”)
            if (jstor == null || jstor.FromOcr || !jstor.TitleFromCover)
                res.Title = RepairTitleSafe(res.Title, repairCtx, res.Trace);
            if (!string.IsNullOrEmpty(res.Title) && char.IsLower(res.Title[0]))
                res.Title = char.ToUpper(res.Title[0], CultureInfo.GetCultureInfo("ro-RO")) + res.Title.Substring(1);

            // 11. Fuziunea semnalelor pentru AN
            var yearSignals = new List<Signal<int?>>();
            if (cip != null && cip.Year.HasValue)
                yearSignals.Add(new Signal<int?> { Value = cip.Year, Confidence = 95, Source = "CIP" });
            if (imprintYear.HasValue)
                yearSignals.Add(new Signal<int?> { Value = imprintYear, Confidence = imprintYearConf, Source = imprintYearSrc });
            if (onlineHit != null && onlineHit.VerifiedAgainstDoc && onlineHit.Year.HasValue)
                yearSignals.Add(new Signal<int?> { Value = onlineHit.Year, Confidence = onlineHit.QueryKind == "title_author" ? 84 : 90, Source = "Online:" + onlineHit.Source });
            if (fn.Year.HasValue)
                yearSignals.Add(new Signal<int?> { Value = fn.Year, Confidence = fn.IsStructuredAnnas ? 86 : 78, Source = "Nume fișier" });
            foreach (var emb in doc.Embedded)
            {
                // Ignorăm anul /Info, XMP sau DOCX dacă e dintr-un scanner/browser sau document fără metadate de editură (2024-2026)
                bool suspectScanTimestamp = emb.Year.HasValue && (
                    IsScannerTool(emb.CreationTool)
                    || (emb.Year.Value >= 2024 && (emb.TitleLooksJunk || emb.AuthorLooksJunk)));
                if (emb.Year.HasValue && !suspectScanTimestamp)
                {
                    int c = emb.Source == "EpubOpf" ? 85 : emb.Source == "PdfXmp" ? 80 : 62;
                    yearSignals.Add(new Signal<int?> { Value = emb.Year, Confidence = c, Source = emb.Source });
                }
            }
            // data PDF-ului JSTOR e data descărcării, nu a apariției: fără an sigur mai bine lipsește
            if (jstor != null) yearSignals.RemoveAll(s => !s.Source.StartsWith("Online", StringComparison.Ordinal));
            if (jstor != null && jstor.Year.HasValue)
                yearSignals.Add(new Signal<int?> { Value = jstor.Year, Confidence = 97, Source = jstor.TitleFromCover ? "Foaie JSTOR" : "Nume original" });
            var bestYear = yearSignals.OrderByDescending(s => s.Confidence).FirstOrDefault();
            if (bestYear != null)
            {
                res.Year = bestYear.Value;
                res.YearConfidence = bestYear.Confidence;
                res.YearSource = bestYear.Source;
            }

            // 12. Număr de pagini (preferință strictă pentru fizic/WinRT/PDF, fallback online doar dacă lipsește)
            if (res.PageCount == 0 && onlineHit != null && onlineHit.PageCount > 0)
            {
                res.PageCount = onlineHit.PageCount;
                res.PageCountConfidence = 70;
                res.PageCountSource = "Online:" + onlineHit.Source;
            }

            string embPublisher = doc.Embedded.Where(e => !string.IsNullOrWhiteSpace(e.Publisher)).Select(e => e.Publisher.Trim()).FirstOrDefault() ?? "";
            res.Publisher = CleanPublisherString(FirstNonEmpty(
                cip != null ? cip.Publisher : "",
                imprintPublisher,
                onlineHit != null ? onlineHit.Publisher : "",
                fn.Publisher,
                embPublisher));
            bool bookHasIsbnPages = !string.IsNullOrEmpty(res.Isbn) && res.PageCount >= 80;
            if (jstor != null)
            {
                // la articole „editura” afișată e revista, ca la rezultatele Crossref
                string jp = FirstNonEmpty(jstor.Journal, onlineHit != null ? onlineHit.Publisher : "", jstor.Publisher);
                if (jp.Length > 0) res.Publisher = jp;
            }
            res.IsArticle = jstor != null ? !jstor.IsChapter : !bookHasIsbnPages && (!string.IsNullOrEmpty(res.Doi) || (onlineHit != null && onlineHit.IsArticle)
                || doc.Pages.Any(p => p.Role == PageRole.ArticleFirst));

            // 12b. Câmpuri bibliografice extinse (editură, oraș, traducător, editor, ediție, volum, serie, limbă, an original, CDU, subiecte, subtitlu, tip)
            ExtractRichBookFields(doc, res, cip, fn, onlineHit, allDocText);
            if (jstor != null)
            {
                if (jstor.Volume.Length > 0) res.Volume = jstor.Volume;
                res.OriginalYear = null;   // anii din note nu sunt „ediția originală” a articolului
                res.Edition = "";
                res.Translators.Clear();
                res.Editors.Clear();
                if (jstor.IsChapter) res.DocumentType = "Capitol / Extras";
            }
            try { res.Publisher = MetaTextRepair.RepairPublisher(res.Publisher, repairCtx); } catch { res.Publisher = MetaTextRepair.SanitizeChars(res.Publisher ?? ""); }

            // 13. Scor global de încredere și nume propus
            int minCore = Math.Min(res.TitleConfidence, res.PageCountConfidence);
            if (res.Authors.Count == 0)
            {
                // Disertații/documente fără autor sau lucrări anonime pot avea Medium dacă titlul e sigur
                res.OverallConfidence = res.TitleConfidence >= 82 && res.PageCount > 0 ? "Medium" : "NeedsReview";
            }
            else if (minCore >= 82 && res.AuthorConfidence >= 80 && (res.Year.HasValue || res.YearConfidence == 0))
            {
                res.OverallConfidence = (res.Year.HasValue && res.TitleConfidence >= 85 && res.AuthorConfidence >= 82) ? "High" : "Medium";
            }
            else if (res.TitleConfidence >= 70 && res.AuthorConfidence >= 70)
            {
                res.OverallConfidence = "Medium";
            }
            else if (res.TitleConfidence >= 50)
            {
                res.OverallConfidence = "Low";
            }
            else
            {
                res.OverallConfidence = "NeedsReview";
            }

            res.SuggestedFileName = FilenameFormatter.Format(res, filenameTemplate);
            sw.Stop();
            res.ElapsedMs = doc.ElapsedMs + sw.ElapsedMilliseconds;
            return res;
        }

        /// <summary>Corectura OCR a unui titlu; nu aruncă niciodată (în caz de eroare rămâne titlul curățat de caractere-gunoi).</summary>
        static string RepairTitleSafe(string title, RepairContext ctx, List<string> trace)
        {
            if (string.IsNullOrWhiteSpace(title)) return title ?? "";
            try { return MetaTextRepair.RepairTitle(title, ctx, trace); }
            catch { return MetaTextRepair.SanitizeChars(title); }
        }

        /// <summary>Curăță și repară numele, apoi scoate ce nu e persoană (organizații, titluri, traducători, cuvinte de dicționar).</summary>
        static void CleanAuthorList(List<string> authors, RepairContext ctx)
        {
            if (authors == null || authors.Count == 0) return;
            var outList = new List<string>();
            foreach (var a in authors)
            {
                string r;
                try
                {
                    if (MetaTextRepair.LooksLikeNonPerson(a, HasFirstNameMatch)) continue;
                    r = MetaTextRepair.RepairPersonName(a, ctx);
                    if (r.Length < 2 || MetaTextRepair.LooksLikeNonPerson(r, HasFirstNameMatch)) continue;
                }
                catch { r = a; }
                if (!outList.Any(x => string.Equals(TextUtil.Fold(x), TextUtil.Fold(r), StringComparison.Ordinal))) outList.Add(r);
            }
            authors.Clear();
            authors.AddRange(outList);
        }

        static string FirstNonEmpty(params string[] vals)
        {
            foreach (var v in vals) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            return "";
        }

        // =====================================================================
        // 1. Clasificarea rolului paginilor
        // =====================================================================

        static readonly Regex TocWordsRx = new Regex(@"^(?:cuprins|sumar|tabla\s+de\s+materii|contents|table\s+of\s+contents|ind[ei]ce)\b", RegexOptions.IgnoreCase);
        static readonly Regex CipHeaderRx = new Regex(@"(?:descrierea\s+c[il1]p|bibliotecii\s+na[tț]ionale|catalog[iu]ng[- ]in[- ]publication)", RegexOptions.IgnoreCase);

        static void ClassifyPages(List<PageSample> pages)
        {
            foreach (var p in pages)
            {
                if (p.Lines.Count == 0)
                {
                    p.Role = PageRole.Blank;
                    p.RoleReason = "fără text";
                    continue;
                }
                string full = string.Join("\n", p.Lines.Select(l => l.Text));
                string foldFull = TextUtil.Fold(full);

                if (CipHeaderRx.IsMatch(foldFull) || Regex.IsMatch(foldFull, @"\bisbn\b") && Regex.IsMatch(foldFull, @"(?:copyright|©|toate\s+drepturile|all\s+rights|printed\s+in|tiparit|editura)"))
                {
                    p.Role = PageRole.CopyrightCip;
                    p.RoleReason = CipHeaderRx.IsMatch(foldFull) ? "CIP" : "Copyright/ISBN";
                    continue;
                }

                int tocPageNumLines = p.Lines.Count(l => Regex.IsMatch(l.Text, @"\.{2,}\s*\d{1,4}\s*$") || Regex.IsMatch(l.Text, @"\s\d{1,4}\s*$"));
                bool hasTocTitle = p.Lines.Take(4).Any(l => TocWordsRx.IsMatch(TextUtil.Fold(l.Text)));
                if (hasTocTitle || (p.Lines.Count >= 6 && tocPageNumLines >= 4 && !p.IsBackMatter))
                {
                    p.Role = PageRole.Toc;
                    p.RoleReason = hasTocTitle ? "titlu Cuprins" : "linii cu numere de pagină";
                    continue;
                }

                if (p.PageIndex <= 1 && !p.IsBackMatter &&
                    (Regex.IsMatch(foldFull, @"\b(?:abstract|rezumat)\b") && (Regex.IsMatch(foldFull, @"\b(?:keywords|cuvinte[- ]cheie|10\.\d{4,9}/)\b") || p.Lines.Count >= 14)))
                {
                    p.Role = PageRole.ArticleFirst;
                    p.RoleReason = "Abstract/Rezumat";
                    continue;
                }

                int longProseLines = p.Lines.Count(l => l.Text.Length >= 68 && !l.Centered);
                int midProseLines = p.Lines.Count(l => l.Text.Length >= 36);
                int sentenceEndLines = p.Lines.Count(l => Regex.IsMatch(l.Text, @"[,\.;:?!\-]\s*$"));
                double avgLen = p.Lines.Average(l => (double)l.Text.Length);
                var sortedH = p.Lines.Select(l => l.Height).OrderBy(x => x).ToList();
                double medianH = sortedH[sortedH.Count / 2];
                double maxTopH = p.Lines.Where(l => l.YRatio <= 0.38).Select(l => l.Height).DefaultIfEmpty(0).Max();

                if ((p.Lines.Count >= 22 && longProseLines >= 8)
                    || (p.Lines.Count >= 28 && midProseLines >= 18 && sentenceEndLines >= 8)
                    || (p.Lines.Count >= 20 && midProseLines >= 12 && avgLen >= 28.0 && sentenceEndLines >= 6 && maxTopH < medianH * 1.9))
                {
                    p.Role = PageRole.BodyProse;
                    p.RoleReason = (longProseLines >= 8 ? longProseLines + " rânduri lungi" : midProseLines + " rânduri proză");
                    continue;
                }

                if (p.IsBackMatter)
                {
                    p.Role = Regex.IsMatch(foldFull, @"(?:tipar|imprimat|editura|colofon|bucuresti|iasi|cluj|isbn|bun\s+de\s+tipar)")
                        ? PageRole.CopyrightCip : PageRole.BodyProse;
                    continue;
                }

                if (p.Lines.Count <= 3 && p.PageIndex <= 3 && !Regex.IsMatch(foldFull, @"\b(?:editura|press|universit|bucuresti|london|new\s+york|oxford)\b"))
                {
                    p.Role = p.PageIndex == 0 ? PageRole.Cover : PageRole.HalfTitle;
                    p.RoleReason = p.Lines.Count + " linii";
                    continue;
                }

                p.Role = PageRole.TitlePage;
                p.RoleReason = "rară/titlu (" + p.Lines.Count + " linii)";
            }
        }

        // =====================================================================
        // 2. DOI & ISBN (cu reparare OCR controlată de checksum)
        // =====================================================================

        static string ExtractDoi(string text, List<EmbeddedMeta> embedded, string fileName)
        {
            foreach (var e in embedded)
                if (!string.IsNullOrWhiteSpace(e.Doi)) return e.Doi.Trim();
            var m = Regex.Match(text ?? "", @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");
            if (m.Success) return m.Groups[1].Value.TrimEnd('.', ',', ';', ')');
            m = Regex.Match(fileName ?? "", @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");
            return m.Success ? m.Groups[1].Value.TrimEnd('.', ',', ';', ')') : "";
        }

        static string ExtractBestIsbn(List<PageSample> pages, List<EmbeddedMeta> embedded, string fileName)
        {
            foreach (var e in embedded)
                if (!string.IsNullOrWhiteSpace(e.Isbn)) return e.Isbn;

            // Căutăm prioritar pe pagini de Copyright/CIP, apoi toate paginile, apoi numele fișierului
            var orderedPages = pages.OrderBy(p => p.Role == PageRole.CopyrightCip ? 0 : 1).ThenBy(p => p.PageIndex);
            foreach (var p in orderedPages)
            {
                string txt = string.Join("\n", p.Lines.Select(l => l.Text));
                string found = FindValidIsbnInText(txt, true);
                if (!string.IsNullOrEmpty(found)) return found;
            }
            string inFn = FindValidIsbnInText(fileName ?? "", false);
            return inFn;
        }

        static string FindValidIsbnInText(string text, bool allowOcrRepairAfterLabel)
        {
            if (string.IsNullOrEmpty(text)) return "";
            // 1. Etichetat explicit cu ISBN
            foreach (Match m in Regex.Matches(text, @"ISBN(?:-1[03])?[:\s]*([0-9XxOoIl\|\- ]{10,24})", RegexOptions.IgnoreCase))
            {
                string raw = m.Groups[1].Value;
                string direct = NormalizeIsbnCand(raw, false);
                if (TextUtil.IsValidIsbn13(direct) || TextUtil.IsValidIsbn10(direct)) return direct;
                if (allowOcrRepairAfterLabel)
                {
                    string rep = NormalizeIsbnCand(raw, true);
                    if (TextUtil.IsValidIsbn13(rep) || TextUtil.IsValidIsbn10(rep)) return rep;
                }
            }
            // 2. Neetichetat dar 978/979 exact
            foreach (Match m in Regex.Matches(text, @"\b(97[89][\- ]?(?:\d[\- ]?){10})\b"))
            {
                string d = Regex.Replace(m.Groups[1].Value, @"[\s\-]", "");
                if (TextUtil.IsValidIsbn13(d)) return d;
            }
            return "";
        }

        static string NormalizeIsbnCand(string raw, bool repairOcr)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '-' || c == ' ') continue;
                if (char.IsDigit(c)) sb.Append(c);
                else if (c == 'x' || c == 'X') sb.Append('X');
                else if (repairOcr)
                {
                    if (c == 'O' || c == 'o') sb.Append('0');
                    else if (c == 'I' || c == 'l' || c == '|') sb.Append('1');
                    else if (c == 'S' || c == 's') sb.Append('5');
                    else if (c == 'B') sb.Append('8');
                    else if (c == 'Z') sb.Append('2');
                }
            }
            string s = sb.ToString();
            if (s.Length > 13 && (s.StartsWith("978") || s.StartsWith("979"))) s = s.Substring(0, 13);
            else if (s.Length > 10 && !s.StartsWith("978") && !s.StartsWith("979")) s = s.Substring(0, 10);
            return s.ToUpperInvariant();
        }

        // =====================================================================
        // 3. Parser CIP (România BNR + Engleză LoC / BL)
        // =====================================================================

        static readonly Regex RoleNoiseRx = new Regex(
            @"\b(?:traducere|trad\.|tradus|translat(?:ed|or)|prefa[tț][aă]|postfa[tț][aă]|cuv[aâ]nt\s+[iî]nainte|studiu\s+introductiv|" +
            @"introducere\s+de|note\s+(?:de|[sș]i)|îngrijit|ed\.|edi[tț]ie|coordonator|coord\.|redactor|lector|corectur|tehnoredact|" +
            @"copert[aă]|design|ilustra[tț]|tipar|imprimat|copyright|toate\s+drepturile|all\s+rights\s+reserved|descrierea\s+cip|tipografia)\b",
            RegexOptions.IgnoreCase);

        static readonly Regex InstitutionOrCityRx = new Regex(
            @"\b(?:editura|press|publishing|publishers|verlag|editions|éditions|libr[aă]ria|colec[tț]ia|seria|biblioteca|" +
            @"universitatea|university|academia|institutul|ministerul|facultatea|departamentul|catedrala|mitropolia|patriarhia|" +
            @"bucure[sș]ti|cluj(?:-napoca)?|ia[sș]i|timi[sș]oara|bra[sș]ov|sibiu|craiova|constan[tț]a|oradea|chi[sș]in[aă]u|" +
            @"new\s+york|london|paris|berlin|oxford|cambridge|princeton|chicago|boston|münchen|munich|humanitas|polirom|nemira|paralela\s*45|art|trei)\b",
            RegexOptions.IgnoreCase);

        static CipInfo ExtractCip(List<PageSample> pages)
        {
            var ordered = pages.OrderBy(p => p.Role == PageRole.CopyrightCip ? 0 : (p.IsBackMatter ? 1 : 2)).ThenBy(p => p.PageIndex);
            foreach (var p in ordered)
            {
                for (int i = 0; i < p.Lines.Count; i++)
                {
                    string f = TextUtil.Fold(p.Lines[i].Text);
                    if (!CipHeaderRx.IsMatch(f)) continue;

                    var block = new List<string>();
                    for (int j = i + 1; j < Math.Min(p.Lines.Count, i + 15); j++)
                    {
                        string lt = p.Lines[j].Text.Trim();
                        if (lt.Length == 0) continue;
                        string fl = TextUtil.Fold(lt);
                        if (Regex.IsMatch(fl, @"^(?:subjects|classification|1\.|ddc\s+\d|lcc\s+|cdu\s+)")) break;
                        block.Add(lt);
                        if (Regex.IsMatch(fl, @"\bisbn\b") && block.Count >= 2)
                        {
                            // Mai luăm cel mult 1 linie dacă anul/prețul continuă
                            if (j + 1 < p.Lines.Count && p.Lines[j + 1].Text.Length < 40 && Regex.IsMatch(p.Lines[j + 1].Text, @"\d{4}"))
                                block.Add(p.Lines[j + 1].Text.Trim());
                            break;
                        }
                    }
                    if (block.Count == 0) continue;

                    var cip = new CipInfo { PageIndex = p.PageIndex };
                    string joinedAll = string.Join(" ", block);
                    cip.Isbn = FindValidIsbnInText(joinedAll, true);

                    // Variantă engleză (LoC): "Names: ..." / "Title: ..." / "Description: ... 2018"
                    if (Regex.IsMatch(joinedAll, @"\b(?:Names|Title)\s*:", RegexOptions.IgnoreCase))
                    {
                        var tm = Regex.Match(joinedAll, @"\bTitle\s*:\s*([^/|\n]{2,180}?)(?=\s+(?:Other titles|Description|Identifiers|Subjects|Classification|LCCN)\s*:|$)", RegexOptions.IgnoreCase);
                        if (tm.Success)
                        {
                            string rawCipTitle = tm.Groups[1].Value.Split('/')[0];
                            rawCipTitle = Regex.Replace(rawCipTitle.Trim(), @"^\[[^\]\)]{2,80}[\)\]]\s*", "");
                            cip.Title = TextUtil.NormalizeHeadingCase(CleanTitleString(rawCipTitle));
                        }
                        var nm = Regex.Match(joinedAll, @"\bNames\s*:\s*([^\n]{2,140}?)(?=\s+(?:Title|Description|Identifiers|Subjects)\s*:|$)", RegexOptions.IgnoreCase);
                        if (nm.Success) ExtractAuthorsFromCipString(nm.Groups[1].Value, cip.Authors);
                    }
                    else
                    {
                        // Variantă românească BNR:
                        // Linia 0: NUME, PRENUME sau NUME PRENUME majuscul urmat de linie cu " / "
                        int startIdx = 0;
                        string line0 = block[0];
                        var headM = Regex.Match(line0, @"^([\p{L}\-]{2,28},\s*[\p{L}\-\.\s]{2,45})(?:\s*\([^)]*\))?\s*$");
                        if (headM.Success && !InstitutionOrCityRx.IsMatch(TextUtil.Fold(line0)))
                        {
                            string rev = ReverseCommaName(headM.Groups[1].Value);
                            if (IsPlausiblePersonName(rev, true))
                            {
                                cip.Authors.Add(NormalizeDisplayAuthor(rev));
                                startIdx = 1;
                            }
                        }
                        else if (block.Count >= 2 && block[1].Contains(" / ") && !InstitutionOrCityRx.IsMatch(TextUtil.Fold(line0)))
                        {
                            string cand0 = ReorderSurnameFirstIfNeeded(line0);
                            if (IsPlausiblePersonName(cand0, false))
                            {
                                cip.Authors.Add(NormalizeDisplayAuthor(cand0));
                                startIdx = 1;
                            }
                        }

                        string body = string.Join(" ", block.Skip(startIdx));
                        // Format standard BNR: "Titlu / Autor1, Autor2 ; trad. ... - Oraș : Editura, An"
                        var slashM = Regex.Match(body, @"^(.{2,200}?)\s*/\s*([^;\r\n]{2,120})");
                        if (slashM.Success)
                        {
                            cip.Title = CleanTitleString(slashM.Groups[1].Value);
                            string afterSlash = slashM.Groups[2].Value;
                            // Oprim la " - Oraș :" dacă nu a fost ";"
                            afterSlash = Regex.Split(afterSlash, @"\s+[-–—]\s+")[0];
                            if (cip.Authors.Count == 0 && !RoleNoiseRx.IsMatch(afterSlash))
                                ExtractAuthorsFromCipString(afterSlash, cip.Authors);
                        }
                        else
                        {
                            // Uneori CIP nu are "/" sau OCR-ul l-a transformat în "!" sau "|"
                            var dashM = Regex.Match(body, @"^(.{2,180}?)\s+[-–—]\s+(?:Bucure[sș]ti|Cluj|Ia[sș]i|Timi[sș]oara|Sibiu|[A-Z][a-z]+)\s*:");
                            if (dashM.Success) cip.Title = CleanTitleString(dashM.Groups[1].Value);
                        }
                    }

                    // Traducător / coordonator din CIP ("; trad. ... de Nume Prenume")
                    var trM = Regex.Match(joinedAll, @";\s*(?:trad(?:\.|ucere)?(?:\s+din\s+[^:;]{2,35})?(?:\s+de)?|cu\s+note\s+de)\s+([^;\.\-–—\n]{3,90})", RegexOptions.IgnoreCase);
                    if (trM.Success) ExtractAuthorsFromCipString(trM.Groups[1].Value, cip.Translators);
                    var edM = Regex.Match(joinedAll, @";\s*(?:coord\.?|edi[tț]ie\s+îngrijit[aă]\s+de)\s+([^;\.\-–—\n]{3,90})", RegexOptions.IgnoreCase);
                    if (edM.Success) ExtractAuthorsFromCipString(edM.Groups[1].Value, cip.Editors);

                    // Colecție / serie din CIP "(Colecția ...)"
                    var serM = Regex.Match(joinedAll, @"\(((?:Colec[tț]ia|Seria|Biblioteca|Academica)[^)]{2,60})\)", RegexOptions.IgnoreCase);
                    if (serM.Success) cip.Series = TextUtil.CollapseWs(serM.Groups[1].Value.Split(';')[0]);

                    // CDU & Subiecte imediat după blocul CIP
                    for (int k = i + 1; k < Math.Min(p.Lines.Count, i + 19); k++)
                    {
                        string lt = p.Lines[k].Text.Trim();
                        var cduM = Regex.Match(lt, @"\bC[DZ]U\s+([0-9][0-9\.\(\):/=""\-]{1,25})", RegexOptions.IgnoreCase);
                        if (cduM.Success && string.IsNullOrEmpty(cip.Cdu)) cip.Cdu = cduM.Groups[1].Value.Trim();
                        var subjM = Regex.Match(lt, @"^(?:Subjects|1\.)\s*[:\s]\s*(.{3,120})$", RegexOptions.IgnoreCase);
                        if (subjM.Success)
                        {
                            foreach (var sj in subjM.Groups[1].Value.Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                string sc = TextUtil.CollapseWs(sj).Trim('.', ' ');
                                if (sc.Length >= 3 && sc.Length <= 60 && cip.Subjects.Count < 4) cip.Subjects.Add(sc);
                            }
                        }
                    }

                    // Editură, oraș & an din CIP ("Oraș : Editura, An")
                    var pubCityYr = Regex.Match(joinedAll, @"([A-ZĂÂÎȘȚ][A-Za-zĂÂÎȘȚăâîșț\-\s]{1,28}?)\s*:\s*([A-Za-z0-9\.\-\sșțâîăȘȚÂÎĂ&]{2,55}),\s*(1[89]\d\d|20\d\d)\b");
                    if (pubCityYr.Success)
                    {
                        string cityCand = TextUtil.CollapseWs(pubCityYr.Groups[1].Value);
                        if (cityCand.Split(' ').Length <= 3 && !Regex.IsMatch(cityCand, @"\d")) cip.City = cityCand;
                        cip.Publisher = CleanPublisherString(pubCityYr.Groups[2].Value);
                        cip.Year = int.Parse(pubCityYr.Groups[3].Value);
                    }
                    else
                    {
                        var pubYr = Regex.Match(joinedAll, @":\s*([A-Za-z0-9\.\-\sșțâîăȘȚÂÎĂ&]{2,55}),\s*(1[89]\d\d|20\d\d)\b");
                        if (pubYr.Success)
                        {
                            cip.Publisher = CleanPublisherString(pubYr.Groups[1].Value);
                            cip.Year = int.Parse(pubYr.Groups[2].Value);
                        }
                        else
                        {
                            var yrEnd = Regex.Match(joinedAll, @",\s*(1[89]\d\d|20\d\d)(?:\s*(?:ISBN|$))", RegexOptions.IgnoreCase);
                            if (yrEnd.Success) cip.Year = int.Parse(yrEnd.Groups[1].Value);
                        }
                    }

                    if (!string.IsNullOrEmpty(cip.Title) || cip.Authors.Count > 0 || cip.Year.HasValue)
                        return cip;
                }
            }
            return null;
        }

        static void ExtractAuthorsFromCipString(string raw, List<string> dest)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            // LoC: "Popper, Karl Raimund, 1902-1994, author." -> curățăm roluri și ani
            string cleaned = Regex.Replace(raw, @"\b\d{4}\s*[-–]\s*(?:\d{4})?\b", "");
            cleaned = Regex.Replace(cleaned, @",?\s*\b(?:author|editor|compiler|translator|author\s+of\s+introduction)\b\.?", "", RegexOptions.IgnoreCase);

            // Dacă e "Nume, Prenume" singular
            if (Regex.IsMatch(cleaned.Trim(), @"^[\p{L}\-]{2,25},\s*[\p{L}\-\.\s]{2,35}$"))
            {
                string rev = ReverseCommaName(cleaned);
                if (IsPlausiblePersonName(rev, true)) dest.Add(NormalizeDisplayAuthor(rev));
                return;
            }
            foreach (var part in Regex.Split(cleaned, @"\s*(?:;|,\s*(?=[A-Z][\p{L}\-]+\s+[A-Z])|\bși\b|\band\b)\s*"))
            {
                string p = part.Trim(' ', ',', '.', ';');
                if (p.Contains(",")) p = ReverseCommaName(p);
                if (IsPlausiblePersonName(p, true)) dest.Add(NormalizeDisplayAuthor(p));
            }
        }

        // =====================================================================
        // 4. Nume fișier & metadate încorporate
        // =====================================================================

        static FilenameInfo ParseFilename(string fileName)
        {
            var info = new FilenameInfo();
            string stem = Path.GetFileNameWithoutExtension(fileName ?? "");
            if (string.IsNullOrEmpty(stem)) return info;

            // A. Format Anna's Archive cu "--"
            if (stem.Contains(" -- "))
            {
                var parts = stem.Split(new[] { " -- " }, StringSplitOptions.None).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (parts.Count >= 2)
                {
                    info.IsStructuredAnnas = true;
                    foreach (var a in ParseStructuredAuthorField(parts[1])) info.Authors.Add(a);
                    for (int i = 2; i < parts.Count; i++)
                    {
                        string seg = parts[i];
                        if (!info.Year.HasValue)
                        {
                            var ym = Regex.Match(seg, @"\b(1[5-9]\d\d|20[0-3]\d)\b");
                            if (ym.Success) info.Year = int.Parse(ym.Value);
                        }
                        if (string.IsNullOrEmpty(info.Edition))
                        {
                            var edm = Regex.Match(seg, @"\b(?:(?:First|Second|Third|Revised|\d+(?:st|nd|rd|th))\s+edition|Edi[tț]ia[^,]{0,35})\b", RegexOptions.IgnoreCase);
                            if (edm.Success) info.Edition = TextUtil.CollapseWs(edm.Value);
                        }
                        if (string.IsNullOrEmpty(info.City))
                        {
                            var cm = Regex.Match(seg, @"\b(Bucure[sș]ti|Cluj(?:-Napoca)?|Ia[sș]i|New\s+York|London|Oxford|Cambridge|Paris|Berlin|Minneapolis|Chicago|Princeton)\b", RegexOptions.IgnoreCase);
                            if (cm.Success) info.City = TextUtil.CollapseWs(cm.Value);
                        }
                        if (Regex.IsMatch(seg, @"\b(?:isbn|97[89]\d+)\b", RegexOptions.IgnoreCase))
                        {
                            var im = FindValidIsbnInText(seg, false);
                            if (!string.IsNullOrEmpty(im) && string.IsNullOrEmpty(info.Isbn)) info.Isbn = im;
                        }
                        bool isHashOrMeta = Regex.IsMatch(seg, @"^(?:[0-9a-f]{12,}|Anna.?s.*|97[89]\d+|isbn\d*.*|\d{4})$", RegexOptions.IgnoreCase)
                            || (seg.Contains(",") && Regex.IsMatch(seg, @"\b(1[5-9]\d\d|20[0-3]\d)\s*$"));
                        if (!isHashOrMeta && i >= 2 && i <= 4)
                        {
                            if (string.IsNullOrEmpty(info.Publisher) || Regex.IsMatch(seg, @"\b(?:Press|Publish|Editura|Books|Norton|Penguin|Harvard|Oxford|Harper)\b", RegexOptions.IgnoreCase))
                                info.Publisher = CleanPublisherString(seg.Replace('_', ' '));
                        }
                    }

                    string p0 = Regex.Replace(parts[0], @"^\s*(?:\([^)]{1,30}\)\s*)+", "").Trim();
                    p0 = Regex.Replace(p0, @"[_\.]?(?:pdf|epub|djvu)$", "", RegexOptions.IgnoreCase).Trim();
                    // Dacă parts[1] nu a produs autor (ex: "page2pdf") sau parts[0] e format "Autor - (An) - Titlu"
                    var p0Dash = Regex.Split(TextUtil.CollapseWs(p0.Replace('_', ' ')), @"\s+[-–—]\s+");
                    if (info.Authors.Count == 0 && p0Dash.Length >= 2)
                    {
                        string candAuth = Regex.Replace(p0Dash[0].Trim(), @"(?<=\b[A-Z])\s+(?=[A-Z]\b)", ". ");
                        if (Regex.IsMatch(candAuth, @"\b[A-Z]\s+[A-Z][a-z]"))
                            candAuth = Regex.Replace(candAuth, @"\b([A-Z])\s+", "$1. ");
                        if (IsPlausiblePersonName(candAuth, false))
                        {
                            info.Authors.Add(NormalizeDisplayAuthor(candAuth));
                            var titleSegs = new List<string>();
                            foreach (var d in p0Dash.Skip(1))
                            {
                                var yOnly = Regex.Match(d.Trim(), @"^(1[5-9]\d\d|20[0-3]\d)$");
                                if (yOnly.Success) { if (!info.Year.HasValue) info.Year = int.Parse(yOnly.Value); }
                                else titleSegs.Add(d.Trim().Trim('\'', '"'));
                            }
                            info.Title = CleanTitleString(string.Join(" — ", titleSegs));
                        }
                    }
                    if (string.IsNullOrEmpty(info.Title))
                    {
                        if (!info.Year.HasValue)
                        {
                            var ym0 = Regex.Match(parts[0], @"\b(1[6-9]\d\d|20[0-3]\d)\b");
                            if (ym0.Success) info.Year = int.Parse(ym0.Value);
                        }
                        // Curățăm eventuale "(subcapitolul 16)" / "(1)" din parts[0]
                        string cleanP0 = Regex.Replace(p0, @"\s*\((?:subcapitol(?:ul)?\s+\d+|\d+)\)\s*$", "", RegexOptions.IgnoreCase).Trim();
                        info.Title = CleanTitleString(cleanP0.Replace('_', ':').Trim('\'', '"'));
                    }
                    // În Anna's Archive uneori inițiala mijlocie nu are punct: "Karl R Popper"
                    for (int ai = 0; ai < info.Authors.Count; ai++)
                    {
                        info.Authors[ai] = Regex.Replace(info.Authors[ai], @"(?<=\b\p{L}{2,}\s)([A-Z])(?=\s+\p{Lu}\p{Ll})", "$1.");
                    }
                    info.Confidence = 84;
                    return info;
                }
            }

            // B. Formate speciale: Z-Library, LibGen, fragmente ISBN e-book, extrase seminar
            string s = stem.Trim();
            s = Regex.Replace(s, @"\s*\((?:z-library\.sk|1lib\.sk|z-lib\.sk|libgen\.li|annas?-?archive)[^)]*\)\s*$", "", RegexOptions.IgnoreCase).Trim();
            s = Regex.Replace(s, @"[_\-]*libgen\.li$", "", RegexOptions.IgnoreCase).Trim();

            // LibGen: "Title{Author,_I_A}{4109709}"
            var libBrace = Regex.Match(s, @"^(.+?)\{([^}]{3,60})\}(?:\{\d+\})?\s*$");
            if (libBrace.Success)
            {
                string bt = TextUtil.CollapseWs(libBrace.Groups[1].Value.Replace('_', ' '));
                string ba = TextUtil.CollapseWs(libBrace.Groups[2].Value.Replace('_', ' '));
                if (ba.Contains(","))
                {
                    ba = ReverseCommaName(ba);
                    ba = Regex.Replace(ba, @"\b([A-Z])\s+([A-Z])\b", "$1. $2.");
                    if (Regex.IsMatch(ba, @"\b[A-Z]\.\s*[A-Z]$")) ba += ".";
                }
                if (IsPlausiblePersonName(ba, false)) info.Authors.Add(NormalizeDisplayAuthor(ba));
                info.Title = CleanTitleString(bt);
                info.Confidence = 76;
                return info;
            }

            // Fragment ISBN editură RO: "978-606-748-474-8_-_ebook_-_L1_-_Ion_C._Popescu_-_Quine_frg (1)"
            var isbnFragM = Regex.Match(s, @"^(97[89][\d\-]{10,16})[_\-\s]+ebook[_\-\s]+(?:[A-Z]\d+[_\-\s]+)?(.+?)(?:[_\-\s]frg(?:\s*\(\d+\))?)?$", RegexOptions.IgnoreCase);
            if (isbnFragM.Success)
            {
                string ic = Regex.Replace(isbnFragM.Groups[1].Value, @"[\s\-]", "");
                if (TextUtil.IsValidIsbn13(ic)) info.Isbn = ic;
                info.DocumentTypeHint = "Capitol / Extras";
                s = isbnFragM.Groups[2].Value.Trim();
            }
            if (Regex.IsMatch(s, @"(?:_frg|\(extras\)|\(subcapitol|\(cap\.|\bseminar(?:ul)?\s+\d+)", RegexOptions.IgnoreCase))
                info.DocumentTypeHint = "Capitol / Extras";

            // Extragem (An, Editură) gen LibGen "(2023, Cambridge_Scholars_Publishing)" înainte să curățăm parantezele finale
            var yrPubParen = Regex.Match(s, @"\((\s*1[5-9]\d\d|\s*20[0-3]\d)\s*,\s*([^)]{3,65})\)\s*$");
            if (yrPubParen.Success)
            {
                info.Year = int.Parse(yrPubParen.Groups[1].Value.Trim());
                info.Publisher = CleanPublisherString(yrPubParen.Groups[2].Value.Replace('_', ' '));
                s = s.Substring(0, yrPubParen.Index).Trim(' ', '_', '-');
            }

            // Curățare etichete paranteză inițiale, prefix numeric "03. ", "Text 1 - Saptamana 2 - "
            s = Regex.Replace(s, @"^\s*(?:\([^)]{1,30}\)\s*)+", "").Trim();
            s = Regex.Replace(s, @"^\s*\d{1,3}\s*[\.\)]\s*", "").Trim();
            s = Regex.Replace(s, @"^(?:seminar(?:ul)?\s*\d*\s*[-–—]\s*)?(?:text\s+[\d\.]+\s*[-–—]\s*)?(?:saptamana|săptămâna)\s+\d+\s*[-–—]\s*", "", RegexOptions.IgnoreCase).Trim();
            s = Regex.Replace(s, @"^seminar(?:ul)?\s*\d+\s*[-–—]\s*", "", RegexOptions.IgnoreCase).Trim();

            // Z-Library "(Quine, W. V. (Willard Van Orman))" sau "(Author)" la final
            var zlibAuth = Regex.Match(s, @"\(([A-ZĂÂÎȘȚ][^()]{3,45}(?:\([^()]{2,35}\))?)\)\s*$");
            if (zlibAuth.Success && !Regex.IsMatch(zlibAuth.Groups[1].Value, @"^(?:1[5-9]\d\d|20[0-3]\d|\d+|extras|rotated|ctrl|text)$", RegexOptions.IgnoreCase))
            {
                string candA = zlibAuth.Groups[1].Value;
                var innerFull = Regex.Match(candA, @"\(([^()]{3,35})\)\s*$");
                string expanded = candA;
                if (innerFull.Success && candA.Contains(","))
                {
                    string sur = candA.Split(',')[0].Trim();
                    expanded = innerFull.Groups[1].Value.Trim() + " " + sur;
                }
                else if (candA.Contains(",")) expanded = ReverseCommaName(candA);
                if (IsPlausiblePersonName(expanded, false))
                {
                    info.Authors.Add(NormalizeDisplayAuthor(expanded));
                    s = s.Substring(0, zlibAuth.Index).Trim();
                }
            }

            // Extragem an explicit din paranteze finale "(1983)" sau "- 1951 -"
            var yrParen = Regex.Match(s, @"\((\s*1[5-9]\d\d|\s*20[0-3]\d)\s*\)\s*$");
            if (yrParen.Success)
            {
                if (!info.Year.HasValue) info.Year = int.Parse(yrParen.Groups[1].Value.Trim());
                s = s.Substring(0, yrParen.Index).Trim();
            }
            else
            {
                var yrMid = Regex.Match(s, @"\s-\s*(1[5-9]\d\d|20[0-3]\d)\s*-\s*");
                if (yrMid.Success && !info.Year.HasValue) info.Year = int.Parse(yrMid.Groups[1].Value);
            }

            // Curățăm sufixe copy/scan "(1)", "_repaired", "_rotated", "-pdf-free", "-compressed", hash hex
            s = Regex.Replace(s, @"\s*\(\d{1,2}\)\s*$", "").Trim();
            s = Regex.Replace(s, @"[_\-][0-9a-fA-F]{16,}$", "").Trim();
            s = Regex.Replace(s, @"[_\-\s]+(?:pdf[-_\s]*free|compressed|enhanced|ctrl|text|repaired|rotated|frg)$", "", RegexOptions.IgnoreCase).Trim();
            s = Regex.Replace(s, @"\s*\(\d{1,2}\)\s*$", "").Trim();
            // Curățăm taguri de editor între cratime gen "-Idea Design & Print", "-Trei", "-Editura Ştiinţifică şi Enciclopedică"
            s = Regex.Replace(s, @"\s*-\s*(?:Editura\s+[^\(]+|Idea\s+Design\s*&\s*Print|Trei|Polirom|Humanitas|Academica)\s*$", "", RegexOptions.IgnoreCase).Trim();

            // Detectăm separare autor_titlu cu underscore înainte de a înlocui "_" (ex: "Berlin_Doua_concepte...", "Peter Sloterdijk_The...")
            if (!s.Contains(" - ") && s.Contains("_"))
            {
                var uSegs = s.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries);
                if (uSegs.Length >= 2)
                {
                    string seg0 = ReorderSurnameFirstIfNeeded(TextUtil.CollapseWs(uSegs[0]));
                    if (IsPlausiblePersonName(seg0, false))
                    {
                        info.Authors.Add(MononymAuthors.Contains(TextUtil.Fold(seg0)) ? ExpandMononymIfKnown(seg0) : NormalizeDisplayAuthor(seg0));
                        int titleStart = 1;
                        if (uSegs.Length >= 3 && IsPlausiblePersonName(TextUtil.CollapseWs(uSegs[1]), false))
                        {
                            info.Authors.Add(NormalizeDisplayAuthor(uSegs[1]));
                            titleStart = 2;
                        }
                        var restSegs = uSegs.Skip(titleStart).Select(x => TextUtil.CollapseWs(x)).Where(x => x.Length > 0).ToList();
                        bool phraseSegments = restSegs.Count > 1 && restSegs.Any(x => x.Contains(" "));
                        info.Title = CleanTitleString(string.Join(phraseSegments ? " — " : " ", restSegs));
                        info.Confidence = 74;
                        return info;
                    }
                }
            }

            string spaced = TextUtil.CollapseWs(s.Replace('_', ' '));
            // Dacă seamănă a slug URL ("rachels-introducere-in-etica", "psb 23", "2 cropped merged")
            if (Regex.IsMatch(stem, @"^[a-z0-9\-]+$") && stem.Contains("-"))
                info.IsOpaqueSlug = true;
            if (Regex.IsMatch(TextUtil.Fold(spaced), @"^(?:psb\s*\d+|camscanner|img|scan|\d+.*cropped|\d+)$"))
            {
                info.IsOpaqueSlug = true;
                return info;
            }

            // Format "AUTOR, TITLU" fără " - " (ex: "BONCIU MARIUS-TIBERIU, LUCRARE DE LICENȚĂ 2020") sau "TITLU, ..., AUTOR"
            if (!spaced.Contains(" - ") && spaced.Contains(", "))
            {
                int firstC = spaced.IndexOf(", ", StringComparison.Ordinal);
                string preC = ReorderSurnameFirstIfNeeded(spaced.Substring(0, firstC).Trim());
                if (IsPlausiblePersonName(preC, false))
                {
                    info.Authors.Add(NormalizeDisplayAuthor(preC));
                    string postC = Regex.Replace(spaced.Substring(firstC + 2), @"\s+\b(19\d\d|20[0-3]\d)\b\s*$", mYr => { if (!info.Year.HasValue) info.Year = int.Parse(mYr.Groups[1].Value); return ""; }).Trim();
                    info.Title = CleanTitleString(postC);
                    info.Confidence = 72;
                    return info;
                }
                int lastC = spaced.LastIndexOf(", ", StringComparison.Ordinal);
                string postLast = ReorderSurnameFirstIfNeeded(spaced.Substring(lastC + 2).Trim());
                if (IsPlausiblePersonName(postLast, false))
                {
                    info.Authors.Add(NormalizeDisplayAuthor(postLast));
                    info.Title = CleanTitleString(spaced.Substring(0, lastC));
                    info.Confidence = 70;
                    return info;
                }
            }

            // Verificăm separare "Autor - Titlu" (inclusiv "Karl Popper-Filosofie...", și cazurile "Autor - Titlu" unde Autor e la dreapta "Charles Dickens - Harold Bloom")
            var dashParts = Regex.Split(spaced, @"\s+[-–—]\s+");
            if (dashParts.Length < 2 && !info.IsOpaqueSlug && spaced.Contains("-"))
                dashParts = Regex.Split(spaced, @"\s*[-–—]\s*");
            if (dashParts.Length >= 2)
            {
                string left = ReorderSurnameFirstIfNeeded(dashParts[0].Trim(' ', ','));
                if (left.Contains(",")) left = ReverseCommaName(left);
                if (IsPlausiblePersonName(left, false))
                {
                    info.Authors.Add(MononymAuthors.Contains(TextUtil.Fold(left)) ? ExpandMononymIfKnown(left) : NormalizeDisplayAuthor(left));
                    string rest = string.Join(" — ", dashParts.Skip(1).Where(x => !Regex.IsMatch(x.Trim(), @"^(?:1[5-9]\d\d|20[0-3]\d)$")));
                    info.Title = CleanTitleString(rest);
                    info.Confidence = 74;
                    return info;
                }
                string right = dashParts[dashParts.Length - 1].Trim(' ', ',');
                if (right.Contains(",")) right = ReverseCommaName(right);
                if (IsPlausiblePersonName(right, false))
                {
                    info.Authors.Add(MononymAuthors.Contains(TextUtil.Fold(right)) ? ExpandMononymIfKnown(right) : NormalizeDisplayAuthor(right));
                    string restL = string.Join(" — ", dashParts.Take(dashParts.Length - 1));
                    info.Title = CleanTitleString(restL);
                    info.Confidence = 72;
                    return info;
                }
            }

            // "Title by Author" (ex: "On Learned Ignorance Book I by Nicholas of Cusa")
            var byTail = Regex.Match(spaced, @"^(.{5,120}?)\s+by\s+([A-Z][\p{L}\.\-\s]{3,45})$", RegexOptions.IgnoreCase);
            if (byTail.Success && IsPlausiblePersonName(byTail.Groups[2].Value.Trim(), false))
            {
                info.Authors.Add(NormalizeDisplayAuthor(byTail.Groups[2].Value));
                info.Title = CleanTitleString(byTail.Groups[1].Value);
                info.Confidence = 72;
                return info;
            }

            if (info.IsOpaqueSlug)
                spaced = TextUtil.CollapseWs(spaced.Replace('-', ' '));

            // Format "<Mononym>_<Titlu>" (ex: "Foucault_Hermeneutica_Subiectului_6_ianuarie_1982")
            var spacedWords = spaced.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (spacedWords.Length >= 3 && MononymAuthors.Contains(TextUtil.Fold(spacedWords[0])))
            {
                string canonical = ExpandMononymIfKnown(spacedWords[0]);
                info.Authors.Add(canonical);
                info.Title = CleanTitleString(string.Join(" ", spacedWords.Skip(1)));
                info.Confidence = 72;
                return info;
            }

            // Format "Titlu - Autor"
            info.Title = info.IsOpaqueSlug ? TextUtil.NormalizeHeadingCase(CleanTitleString(spaced)) : CleanTitleString(spaced);
            info.Confidence = info.IsOpaqueSlug ? 52 : 64;
            return info;
        }

        static List<string> ParseStructuredAuthorField(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var seg in raw.Split(new[] { ';', '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string s = Regex.Replace(seg, @"^(?:Professor\s+of\s+[A-Za-z]+\s+|Prof\.\s+|Dr\.\s+)", "", RegexOptions.IgnoreCase).Trim();
                s = Regex.Replace(s, @"(?<=\b\p{L}{2,}\s)([A-Z])(?=\s+\p{Lu}\p{Ll})", "$1.");
                if (s.Contains(",")) s = ReverseCommaName(s);
                if (IsPlausiblePersonName(s, true) && !list.Any(x => TextUtil.Fold(x) == TextUtil.Fold(s)))
                    list.Add(NormalizeDisplayAuthor(s));
            }
            return list;
        }

        static void EvaluateEmbeddedMeta(List<EmbeddedMeta> embedded, string fileName, List<string> trace)
        {
            string stemFold = TextUtil.Fold(Path.GetFileNameWithoutExtension(fileName ?? "").Replace('_', ' '));
            foreach (var e in embedded)
            {
                string t = e.Title ?? "";
                string tf = TextUtil.Fold(t);
                bool isInddDtp = Regex.IsMatch(t, @"\.indd\b|\bpaginare\b", RegexOptions.IgnoreCase);
                e.TitleLooksJunk = t.Length < 2
                    || isInddDtp
                    || Regex.IsMatch(t, @"\.(pdf|docx?|pptx?|xlsx?|txt)$", RegexOptions.IgnoreCase)
                    || Regex.IsMatch(tf, @"^(?:untitled|microsoft\s+word|layout\s*\d+|slide\s*\d+|presentation|document\d*|camscanner|page\s*\d+)$")
                    || tf == stemFold;

                e.AuthorLooksJunk = isInddDtp || e.Authors.Count == 0 || e.Authors.All(a =>
                    Regex.IsMatch(TextUtil.Fold(a), @"^(?:admin|user|owner|pc|hp|lenovo|asus|dell|acer|author|unknown|anonymous|maxai|adobe|word|scan|camscanner|un-?named|secretariat.*)$")
                    || !IsPlausiblePersonName(a, true));

                trace.Add("[" + e.Source + "] Titlu=\"" + e.Title + "\"" + (e.TitleLooksJunk ? " (junk)" : "")
                    + ", Autori=\"" + string.Join(", ", e.Authors) + "\"" + (e.AuthorLooksJunk ? " (junk)" : "")
                    + (e.Year.HasValue ? ", An=" + e.Year.Value : ""));
            }
        }

        // =====================================================================
        // 5. Extragere Titlu și Autor din layout-ul paginilor (fără Cuprins/Proză)
        // =====================================================================

        static void ExtractLayoutTitleAndAuthor(
            List<PageSample> pages,
            FilenameInfo fn,
            List<EmbeddedMeta> embedded,
            out string title,
            out int titleConf,
            out string titleSrc,
            List<string> authors,
            out int authorConf,
            out string authorSrc,
            List<string> trace)
        {
            title = "";
            titleConf = 0;
            titleSrc = "";
            authorConf = 0;
            authorSrc = "";

            // Prioritate pagini: TitlePage -> ArticleFirst -> HalfTitle -> Cover (niciodată Toc sau BodyProse)
            var candPages = pages
                .Where(p => !p.IsBackMatter && (p.Role == PageRole.TitlePage || p.Role == PageRole.ArticleFirst || p.Role == PageRole.HalfTitle || p.Role == PageRole.Cover))
                .OrderBy(p => p.Role == PageRole.TitlePage ? 0 : p.Role == PageRole.ArticleFirst ? 1 : p.Role == PageRole.HalfTitle ? 2 : 3)
                .ThenBy(p => p.PageIndex)
                .ToList();

            if (candPages.Count == 0) return;

            var authorCorrobWords = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in fn.Authors) foreach (var w in TextUtil.ContentWords(a)) authorCorrobWords.Add(w);
            var titleCorrobWords = new HashSet<string>(TextUtil.ContentWords(fn.Title), StringComparer.Ordinal);
            foreach (var e in embedded)
            {
                if (!e.TitleLooksJunk) foreach (var w in TextUtil.ContentWords(e.Title)) titleCorrobWords.Add(w);
                if (!e.AuthorLooksJunk) foreach (var a in e.Authors) foreach (var w in TextUtil.ContentWords(a)) authorCorrobWords.Add(w);
            }

            string bestAuthor = "";
            double bestAuthorScore = -1;
            int bestAuthorPage = -1;

            // Pasul A: Extragem mai întâi cel mai bun autor (inclusiv pe 2 rânduri verticale, ex: ADRIAN + LEMENI)
            foreach (var p in candPages)
            {
                if (p.Lines.Count == 0) continue;
                double maxH = p.Lines.Max(l => l.Height);
                bool hasRolePageBonus = p.Role == PageRole.TitlePage || p.Role == PageRole.ArticleFirst;

                for (int i = 0; i < p.Lines.Count; i++)
                {
                    var l = p.Lines[i];
                    string txt = CleanLineNoise(l.Text);
                    if (txt.Length < 2) continue;
                    string fl = TextUtil.Fold(txt);

                    if (IsBoilerplateOrNoiseLine(txt, fl)) continue;
                    if (i > 0 && RoleNoiseRx.IsMatch(TextUtil.Fold(p.Lines[i - 1].Text))) continue;

                    // Autor explicit ("de Nume Prenume", "by ...", "Author: ...")
                    var byM = Regex.Match(txt, @"^(?:de|by|par|von|autor(?:i)?\s*:)\s+(.{3,65})$", RegexOptions.IgnoreCase);
                    if (byM.Success)
                    {
                        string candA = CleanAuthorString(byM.Groups[1].Value);
                        if (IsPlausiblePersonName(candA, true))
                        {
                            double sc = 115 + (l.Centered ? 12 : 0) + (hasRolePageBonus ? 12 : 0) - p.PageIndex * 3;
                            if (sc > bestAuthorScore) { bestAuthorScore = sc; bestAuthor = candA; bestAuthorPage = p.PageIndex; }
                            continue;
                        }
                    }

                    // Autor pe 2 rânduri consecutive (ex: "ADRIAN" / "LEMENI" sau "Karl R." / "POPPER")
                    if (i + 1 < p.Lines.Count && l.YRatio <= 0.68)
                    {
                        var l2 = p.Lines[i + 1];
                        string txt2 = CleanLineNoise(l2.Text);
                        double dyA = l2.YRatio - l.YRatio;
                        if (dyA >= 0 && dyA <= 0.11 && txt.Length <= 28 && txt2.Length >= 3 && txt2.Length <= 28
                            && !Regex.IsMatch(txt, @"\s") && !Regex.IsMatch(txt2, @"\s")
                            && !IsBoilerplateOrNoiseLine(txt2, TextUtil.Fold(txt2)))
                        {
                            string joined2 = CleanAuthorString(txt + " " + txt2);
                            bool ev2 = HasStrongPersonEvidence(joined2, authorCorrobWords);
                            if (IsPlausiblePersonName(joined2, ev2))
                            {
                                double sc = 76 + (l.Centered ? 14 : 0) + (l.YRatio < 0.35 ? 12 : 0) + (hasRolePageBonus ? 12 : 0) + (ev2 ? 22 : 0) - p.PageIndex * 3;
                                if (sc > bestAuthorScore) { bestAuthorScore = sc; bestAuthor = joined2; bestAuthorPage = p.PageIndex; }
                            }
                        }
                    }

                    bool isDominantLargest = maxH >= 15 && l.Height >= maxH * 0.94 && p.Lines.Count(x => x.Height >= maxH * 0.94) <= 2;
                    string strippedName = CleanAuthorString(ReorderSurnameFirstIfNeeded(txt));
                    bool knownOrInitials = HasStrongPersonEvidence(strippedName, authorCorrobWords);

                    if ((!isDominantLargest || knownOrInitials) && l.YRatio <= 0.70 && IsPlausiblePersonName(strippedName, knownOrInitials))
                    {
                        double sc = 65
                            + (l.Centered ? 15 : 0)
                            + (l.YRatio < 0.35 ? 14 : 0)
                            + (hasRolePageBonus ? 12 : 0)
                            + (knownOrInitials ? 24 : 0)
                            + Math.Min(18, l.Height * 0.5)
                            - p.PageIndex * 3;
                        if (sc > bestAuthorScore) { bestAuthorScore = sc; bestAuthor = strippedName; bestAuthorPage = p.PageIndex; }
                    }
                }
            }

            string bestAuthorFold = TextUtil.Fold(bestAuthor);
            string bestTitle = "";
            double bestTitleScore = -1;
            int bestTitlePage = -1;

            // Pasul B: Extragem titlul folosind maxH non-autor (pentru ca un autor uriaș gen POPPER să nu strivească titlul)
            bool hasTitlePageInDoc = candPages.Any(cp => cp.Role == PageRole.TitlePage || cp.Role == PageRole.ArticleFirst);
            foreach (var p in candPages)
            {
                if (p.Lines.Count == 0) continue;
                var nonAuthorHeights = p.Lines
                    .Where(x => string.IsNullOrEmpty(bestAuthorFold) || TextUtil.Fold(CleanAuthorString(x.Text)) != bestAuthorFold)
                    .Select(x => x.Height).ToList();
                double maxH = nonAuthorHeights.Count > 0 ? nonAuthorHeights.Max() : p.Lines.Max(l => l.Height);
                bool hasRolePageBonus = p.Role == PageRole.TitlePage || p.Role == PageRole.ArticleFirst || (p.Role == PageRole.Cover && !hasTitlePageInDoc);

                for (int i = 0; i < p.Lines.Count; i++)
                {
                    var l = p.Lines[i];
                    string txt = CleanLineNoise(l.Text);
                    if (txt.Length < 2) continue;
                    string fl = TextUtil.Fold(txt);

                    if (IsBoilerplateOrNoiseLine(txt, fl)) continue;
                    if (i > 0 && RoleNoiseRx.IsMatch(TextUtil.Fold(p.Lines[i - 1].Text))) continue;
                    if (!string.IsNullOrEmpty(bestAuthorFold) && (fl == bestAuthorFold || bestAuthorFold.Contains(fl) && fl.Length >= 4)) continue;
                    if (IsPlausiblePersonName(CleanAuthorString(txt), HasStrongPersonEvidence(CleanAuthorString(txt), authorCorrobWords)) && LooksLikeOnlyPersonName(txt))
                        continue;

                    // Candidat de bloc titlu
                    if (txt.Length >= 3 && txt.Length <= 110 && l.YRatio <= 0.78 && !LooksLikeSeriesHeader(fl))
                    {
                        var parts = new List<string> { txt };
                        double h0 = l.Height;
                        int j = i + 1;
                        double maxDy = (h0 >= maxH * 0.65) ? 0.18 : 0.13;
                        while (j < p.Lines.Count && parts.Count < 4)
                        {
                            var nx = p.Lines[j];
                            string nxt = CleanLineNoise(nx.Text);
                            string nxf = TextUtil.Fold(nxt);
                            if (nxt.Length < 2 || nxt.Length > 110 || IsBoilerplateOrNoiseLine(nxt, nxf) || LooksLikeSeriesHeader(nxf)) break;
                            if (Regex.IsMatch(nxt, @"^(?:de|by|par|von|autor(?:i)?\s*:)\s+", RegexOptions.IgnoreCase)) break;
                            if (!string.IsNullOrEmpty(bestAuthorFold) && nxf == bestAuthorFold) break;
                            if (IsPlausiblePersonName(CleanAuthorString(nxt), HasStrongPersonEvidence(CleanAuthorString(nxt), authorCorrobWords))
                                && Math.Abs(nx.Height - h0) > Math.Max(3.0, h0 * 0.20)) break;

                            double dy = nx.YRatio - p.Lines[j - 1].YRatio;
                            if (dy >= 0 && dy <= maxDy && Math.Abs(nx.Height - h0) <= Math.Max(5.0, h0 * 0.28))
                            {
                                parts.Add(nxt);
                                j++;
                            }
                            else break;
                        }

                        string candT = CleanTitleString(string.Join(" ", parts));
                        if (IsGoodTitle(candT) && !LooksLikeOnlyPersonName(candT) && !LooksLikeSentenceProseTitle(candT))
                        {
                            double hRatio = maxH > 0 ? Math.Min(1.2, h0 / maxH) : 1.0;
                            double sc = hRatio * 55.0
                                + (hasRolePageBonus ? 18.0 : 0.0)
                                + (l.Centered ? 14.0 : 0.0)
                                + (l.YRatio <= 0.58 ? 10.0 : 0.0)
                                + (parts.Count > 1 ? 6.0 : 0.0)
                                - p.PageIndex * 3.5;
                            // Penalizare ușoară dacă începe cu literă mică și nu pare slug
                            if (char.IsLower(candT[0])) sc -= 24.0;
                            var tWords = TextUtil.ContentWords(candT);
                            if (tWords.Count > 0 && titleCorrobWords.Count > 0)
                            {
                                int match = tWords.Count(w => titleCorrobWords.Contains(w));
                                sc += (double)match / tWords.Count * 16.0;
                            }
                            if (sc > bestTitleScore) { bestTitleScore = sc; bestTitle = candT; bestTitlePage = p.PageIndex; }
                        }
                    }
                }
            }

            if (IsGoodTitle(bestTitle))
            {
                title = TextUtil.NormalizeHeadingCase(bestTitle);
                titleConf = bestTitleScore >= 85 ? 86 : 76;
                titleSrc = "Layout pag." + (bestTitlePage + 1);
                trace.Add("[LayoutTitle] \"" + title + "\" (scor=" + bestTitleScore.ToString("0.0", CultureInfo.InvariantCulture) + ", pag." + (bestTitlePage + 1) + ")");
            }
            if (!string.IsNullOrEmpty(bestAuthor))
            {
                authors.Add(NormalizeDisplayAuthor(bestAuthor));
                authorConf = bestAuthorScore >= 95 ? 86 : 77;
                authorSrc = "Layout pag." + (bestAuthorPage + 1);
                trace.Add("[LayoutAuthor] \"" + authors[0] + "\" (scor=" + bestAuthorScore.ToString("0.0", CultureInfo.InvariantCulture) + ", pag." + (bestAuthorPage + 1) + ")");
            }
        }

        static void ExtractRunningHeaders(
            List<PageSample> pages,
            out string rhTitle,
            out int rhTitleConf,
            out string rhTitleSrc,
            List<string> rhAuthors,
            out int rhAuthorConf,
            out string rhAuthorSrc,
            List<string> trace)
        {
            rhTitle = "";
            rhTitleConf = 0;
            rhTitleSrc = "";
            rhAuthorConf = 0;
            rhAuthorSrc = "";

            // Colectăm antetele recurente din banda de sus a paginilor (inclusiv pagini cu marje mari / decupate)
            var occs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var p in pages)
            {
                if (p.Lines.Count < 3) continue;
                double minY = p.Lines.Min(l => l.YRatio);
                double bandLimit = Math.Max(0.14, minY + 0.055);
                var topLines = p.Lines.Where(l => l.YRatio <= bandLimit).OrderBy(l => l.YRatio).Take(3);
                var seenOnPage = new HashSet<string>(StringComparer.Ordinal);

                foreach (var l in topLines)
                {
                    string h = CleanLineNoise(l.Text);
                    h = Regex.Replace(h, @"^\d{1,4}\s+", "");
                    h = Regex.Replace(h, @"\s+\d{1,4}$", "").Trim();
                    h = TextUtil.CollapseWs(h);
                    if (h.Length < 5 || h.Length > 80) continue;
                    string hf = TextUtil.Fold(h);
                    if (Regex.IsMatch(hf, @"^(?:cursuri|cuprins|sumar|note(?:\s+la\s+.*)?|capitol(?:ul)?|partea|prefata|introducere|bibliografie|rasuri)$"))
                        continue;
                    if (IsBoilerplateOrNoiseLine(h, hf)) continue;
                    if (Regex.IsMatch(h, @"[,\.;]\s*$") && h.Length > 45) continue;
                    if (!seenOnPage.Add(hf)) continue;

                    List<string> bucket;
                    if (!occs.TryGetValue(hf, out bucket))
                    {
                        bucket = new List<string>();
                        occs[hf] = bucket;
                    }
                    bucket.Add(h);
                }
            }

            foreach (var kv in occs.OrderByDescending(x => x.Value.Count))
            {
                if (kv.Value.Count < 2) continue;
                // Preferăm varianta fără caractere suspecte gen '-' ciudat sau cu diacritice corecte
                string rep = kv.Value.OrderBy(s => Regex.Matches(s, @"[^A-Za-z0-9ăâîșțĂÂÎȘȚ\s:\-'""]").Count).ThenByDescending(s => s.Length).First();
                string authCand = CleanAuthorString(rep);
                if (IsPlausiblePersonName(authCand, false))
                {
                    if (rhAuthors.Count == 0)
                    {
                        rhAuthors.Add(NormalizeDisplayAuthor(authCand));
                        rhAuthorConf = 86;
                        rhAuthorSrc = "Antet recurent (" + kv.Value.Count + "x)";
                        trace.Add("[RunningHeader Author] \"" + rhAuthors[0] + "\" (" + kv.Value.Count + " pagini)");
                    }
                }
                else if (string.IsNullOrEmpty(rhTitle) && !Regex.IsMatch(rep, @"^[A-Za-z]{2,14}\d{1,3}$") && IsGoodTitle(rep) && !LooksLikeSentenceProseTitle(rep))
                {
                    rhTitle = TextUtil.NormalizeHeadingCase(rep);
                    rhTitleConf = 83;
                    rhTitleSrc = "Antet recurent (" + kv.Value.Count + "x)";
                    trace.Add("[RunningHeader Title] \"" + rhTitle + "\" (" + kv.Value.Count + " pagini)");
                }
            }
        }

        static bool LooksLikeSentenceProseTitle(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return true;
            if (s.Length > 115 && Regex.Matches(s, @"\S+").Count > 15) return true;
            if (Regex.IsMatch(s, @"[!?]\s+\p{L}")) return true;
            if (Regex.IsMatch(s, @"\.\s+\p{Lu}\p{Ll}+")) return true;
            // Citate sau fraze de mijloc de frază care încep cu genitiv/conjuncție la literă mică
            if (Regex.IsMatch(s, @"^(?:acestui|acestei|pentru\s+că|într-un|într-o|care\s+se|pe\s+care|așa\s+cum)\b", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        static bool LooksLikeOnlyPersonName(string s)
        {
            return IsPlausiblePersonName(s, false) && Regex.Matches(s, @"\S+").Count <= 3;
        }

        static bool LooksLikeSeriesHeader(string foldLine)
        {
            return Regex.IsMatch(foldLine, @"^(?:colec[tț]ia|seria|biblioteca|opere(?:\s+complete)?|scriitorii|mari\s+ganditori|classics)\b");
        }

        static bool IsBoilerplateOrNoiseLine(string txt, string fl)
        {
            if (Regex.IsMatch(txt, @"^[\d\s\-–—\.\(\)/IVXLC]+$")) return true;
            if (RoleNoiseRx.IsMatch(fl)) return true;
            if (InstitutionOrCityRx.IsMatch(fl) && txt.Length <= 80) return true;
            if (Regex.IsMatch(fl, @"(?:https?://|file:///|www\.|@|\bisbn\b|\bissn\b|copyright|©|scan|camscanner|page\s+\d+|editura|tipografia)")) return true;
            if (Regex.IsMatch(fl, @"^(?:vol\.|volumul|tom(?:ul)?|partea|capitol(?:ul)?|cuprins|bibliografie|prefa[tț][aă]|introducere|postfa[tț][aă]|cuv[aâî]nt\s*[iî]nainte|cuvtnainte|nota\s+)")) return true;
            if (Regex.IsMatch(txt, @"^\d{1,2}/\d{1,2}/\d{4}\s*,")) return true;
            return false;
        }

        static string CleanLineNoise(string s)
        {
            string t = TextUtil.CollapseWs(s);
            t = Regex.Replace(t, @"^[\*•\-–—·\|]+\s*", "").Trim();
            return t;
        }

        // =====================================================================
        // 6. Extragere An & Editură din Copyright / Colofon
        // =====================================================================

        static void ExtractImprintYear(
            List<PageSample> pages,
            out int? year,
            out int yearConf,
            out string yearSrc,
            out string publisher,
            List<string> trace)
        {
            year = null;
            yearConf = 0;
            yearSrc = "";
            publisher = "";

            var candPages = pages
                .Where(p => p.Role == PageRole.CopyrightCip || p.Role == PageRole.TitlePage || p.IsBackMatter || p.Role == PageRole.Cover)
                .OrderBy(p => p.Role == PageRole.CopyrightCip ? 0 : (p.Role == PageRole.TitlePage ? 1 : 2))
                .ThenBy(p => p.PageIndex);

            foreach (var p in candPages)
            {
                string full = string.Join("\n", p.Lines.Select(l => l.Text));
                string foldFull = TextUtil.Fold(full);
                // Evităm notele de subsol / bibliografiile de la sfârșitul cărții să dea ani falși din citări (ex: "Humanitas, 2001, p. 245")
                if (p.IsBackMatter && p.Role != PageRole.CopyrightCip
                    && !Regex.IsMatch(foldFull, @"(?:bun\s+de\s+tipar|tiparit|tiraj|colofon|copyright|©|\bisbn\b)"))
                    continue;

                // Îndepărtăm intervalele biografice "1724-1804" și liniile cu ediția originală tradusă
                string sanitized = Regex.Replace(full, @"\b(1[4-9]\d\d|20\d\d)\s*[-–—]\s*(1[4-9]\d\d|20\d\d)\b", " ");
                sanitized = Regex.Replace(sanitized, @"(?:traducerea\s+a\s+fost\s+f[aă]cut[aă]\s+dup[aă]|titlul\s+original|original\s+(?:title|edition)|first\s+published|originally\s+published)[^\n]{0,160}", " ", RegexOptions.IgnoreCase);

                // "@" folosit frecvent de WinRT OCR în loc de "©" ("@ Idea Design & Print, Editură, 2007")
                var copyMatches = Regex.Matches(sanitized, @"(?:©|copyright|(?:^|\s)@)[^\n]{0,75}?\b(1[89]\d\d|20[0-3]\d)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                int maxCopy = 0;
                foreach (Match cm in copyMatches)
                {
                    int yv = int.Parse(cm.Groups[1].Value);
                    if (yv > maxCopy && yv <= DateTime.Now.Year + 1) maxCopy = yv;
                }

                // Dacă există și imprint românesc mai recent pe aceeași pagină (ex: trad. RO 2007 vs © original 1958), îl preferăm pe cel mai nou
                int bestEditionYr = maxCopy;
                string bestEditionSrc = maxCopy > 0 ? "Copyright pag." + (p.PageIndex + 1) : "";
                int bestEditionConf = maxCopy > 0 ? 90 : 0;

                var roImprintMatches = Regex.Matches(sanitized, @"(?:Bucure[sș]ti|Cluj(?:-Napoca)?|Ia[sș]i|Timi[sș]oara|Sibiu|Bra[sș]ov|Craiova|Oradea|Editura|Tip[aă]rit|Bun\s+de\s+tipar)[^;\n]{0,50}?\b(199\d|20[0-3]\d)\b", RegexOptions.IgnoreCase);
                foreach (Match rm in roImprintMatches)
                {
                    int ry = int.Parse(rm.Groups[1].Value);
                    if (ry <= DateTime.Now.Year + 1 && ry > bestEditionYr && (maxCopy == 0 || maxCopy < 1990))
                    {
                        bestEditionYr = ry;
                        bestEditionSrc = "Imprint RO pag." + (p.PageIndex + 1);
                        bestEditionConf = 89;
                    }
                }

                if (bestEditionYr > 0)
                {
                    year = bestEditionYr;
                    yearConf = bestEditionConf;
                    yearSrc = bestEditionSrc;
                    break;
                }

                var mCity = Regex.Match(sanitized, @"(?:Bucure[sș]ti|Cluj(?:-Napoca)?|Ia[sș]i|Timi[sș]oara|Sibiu|Bra[sș]ov|Craiova|Oradea|London|New\s+York|Oxford|Cambridge|Paris|Berlin|Princeton)\s*[,:\-–]?\s*(1[89]\d\d|20[0-3]\d)\b", RegexOptions.IgnoreCase);
                if (mCity.Success)
                {
                    year = int.Parse(mCity.Groups[1].Value);
                    yearConf = 86;
                    yearSrc = "Imprint pag." + (p.PageIndex + 1);
                    break;
                }

                var mPub = Regex.Match(sanitized, @"(?:Editura|Press|Editions|Published|Tip[aă]rit|Bun\s+de\s+tipar)[^;\n]{0,50}?\b(1[89]\d\d|20[0-3]\d)\b", RegexOptions.IgnoreCase);
                if (mPub.Success)
                {
                    year = int.Parse(mPub.Groups[1].Value);
                    yearConf = 84;
                    yearSrc = "Editura/Tipar pag." + (p.PageIndex + 1);
                    break;
                }

                foreach (var l in p.Lines)
                {
                    var ym = Regex.Match(l.Text.Trim(), @"^(1[89]\d\d|20[0-3]\d)$");
                    if (ym.Success && p.Role == PageRole.TitlePage)
                    {
                        year = int.Parse(ym.Groups[1].Value);
                        yearConf = 80;
                        yearSrc = "An izolat pag." + (p.PageIndex + 1);
                        break;
                    }
                }
                if (year.HasValue) break;
            }

            if (year.HasValue)
                trace.Add("[ImprintYear] " + year.Value + " (" + yearSrc + ")");
        }

        // =====================================================================
        // 7. Lexicon și Validare Strictă Nume Persoane (0 false positives!)
        // =====================================================================

        static readonly HashSet<string> CommonFirstNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Românești
            "ion", "ioan", "gheorghe", "vasile", "dumitru", "nicolae", "petre", "petru", "constantin", "alexandru",
            "mihai", "mihail", "andrei", "gabriel", "daniel", "marius", "tiberiu", "valentin", "sorin", "radu", "vlad", "bogdan",
            "cristian", "lucian", "mircea", "emil", "emilian", "octavian", "tudor", "marin", "adrian", "florin", "stefan",
            "cornel", "corneliu", "serban", "aurel", "aurelian", "viorel", "dan", "catalin", "george", "grigore", "traian",
            "doru", "virgil", "adelin", "dorian", "teodor", "nicu", "ovi", "ovidiu", "alex",
            "elena", "maria", "ana", "ioana", "irina", "carmen", "simona", "laura", "anca", "adriana", "monica", "raluca",
            // Internaționale / Filosofi / Cercetători
            "karl", "hannah", "michel", "friedrich", "immanuel", "bertrand", "willard", "gottfried", "ludwig", "martin",
            "paul", "rex", "klaus", "james", "john", "william", "robert", "david", "michael", "peter", "thomas", "charles",
            "richard", "joseph", "edward", "henry", "frank", "arthur", "bernard", "jean", "pierre", "henri", "jacques",
            "gilles", "hans", "walter", "ernst", "max", "jurgen", "theodor", "edmund", "alfred", "stephen", "alan", "simon",
            "isaiah", "alasdair", "hilary", "gregor", "lon", "joel", "harold", "neil", "nicholas", "ted", "stanley",
            "oswald", "erich", "svetlana", "vladimir", "albert", "rene", "baruch", "blaise", "jeroen", "jasper",
            "merrilee", "justin", "secretariat"
        };

        static readonly HashSet<string> MononymAuthors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "platon", "plato", "aristotel", "aristotle", "socrate", "socrates", "epictet", "epictetus", "seneca",
            "cicero", "plotin", "plotinus", "boethius", "abelard", "spinoza", "leibniz", "kant", "hegel",
            "nietzsche", "descartes", "locke", "hume", "berkeley", "pascal", "montaigne", "rousseau", "voltaire",
            "foucault", "arendt", "popper", "quine", "russell", "wittgenstein", "heidegger", "husserl", "schopenhauer",
            "mill", "berlin", "hobbes", "marx", "benjamin", "fromm", "spengler", "sloterdijk", "nozick",
            "macintyre", "rachels", "williams", "feinberg", "blackburn", "putnam", "hadot", "condorcet", "jankelevitch",
            "stoianovici", "solcan", "fuller", "bloom", "dickens"
        };

        static readonly HashSet<string> NegativeNameWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Cuvinte gramaticale / funcționale RO & EN (previn "Nu Sunt", "De Ce", "In Care", "Two Dogmas Of Empiricism")
            "nu", "sunt", "est", "este", "sunteti", "erau", "fost", "fi", "fie", "am", "ai", "are", "avem", "veti",
            "de", "la", "in", "cu", "pe", "din", "prin", "sub", "fara", "pentru", "despre", "catre", "spre", "dupa",
            "si", "sau", "ori", "dar", "ci", "ca", "sa", "se", "si-a", "un", "o", "unui", "unei", "cel", "cea", "cei", "cele",
            "acest", "aceasta", "acesti", "toate", "tot", "nimic", "ceva", "cine", "care", "cand", "unde", "cum", "cat",
            "the", "and", "or", "but", "not", "are", "is", "was", "were", "be", "been", "for", "with", "from", "into", "about",
            "of", "on", "at", "to", "by", "as", "an", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            // Substantive academice / documente / cărți
            "extras", "informare", "adeverinta", "comunicare", "cadastru", "receptie", "proces", "verbal", "stagiu", "contract",
            "cuprins", "sumar", "prefata", "postfata", "introducere", "concluzii", "bibliografie", "anexa", "index", "indice",
            "capitol", "capitolul", "sectiunea", "partea", "volum", "volumul", "tom", "tomul", "numarul", "pagina", "pagini",
            "lucrare", "disertatie", "teza", "referat", "seminar", "curs", "manual", "tratat", "compendiu", "dictionar",
            "istoria", "istorie", "history", "filosofia", "filosofie", "filozofia", "philosophy", "etica", "ethics", "logica",
            "metafizica", "estetica", "teologia", "liturghie", "utrenier", "vecernie", "buchet", "athonit", "membrul", "superior",
            "inferior", "anatomie", "fiziologie", "drept", "economie", "matematica", "fizica", "chimia", "biologia",
            "apararea", "conditia", "umana", "critica", "teoria", "principiile", "elemente", "eseuri", "dialoguri", "opere",
            "scrieri", "omilii", "omiliile", "dogmas", "empiricism", "papal", "primacy", "hermeneutica", "subiectului",
            "editie", "edition", "revizuita", "adaugita", "completa", "complete", "alese", "selected", "collected", "guide", "companion",
            "aparitie", "tipar", "coperta", "redactor", "traducere", "translator", "universitatea", "facultatea", "institutul",
            "bucuresti", "cluj", "iasi", "timisoara", "sibiu", "brasov", "oxford", "cambridge", "london", "new", "york", "paris"
        };

        static readonly Dictionary<string, string> CanonicalMononymMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "foucault", "Michel Foucault" },
            { "popper", "Karl Popper" },
            { "quine", "W. V. Quine" },
            { "arendt", "Hannah Arendt" },
            { "leibniz", "G. W. Leibniz" },
            { "nietzsche", "Friedrich Nietzsche" },
            { "kant", "Immanuel Kant" },
            { "hegel", "G. W. F. Hegel" },
            { "descartes", "René Descartes" },
            { "spinoza", "Baruch Spinoza" },
            { "locke", "John Locke" },
            { "hume", "David Hume" },
            { "russell", "Bertrand Russell" },
            { "wittgenstein", "Ludwig Wittgenstein" },
            { "heidegger", "Martin Heidegger" },
            { "husserl", "Edmund Husserl" },
            { "schopenhauer", "Arthur Schopenhauer" },
            { "rousseau", "Jean-Jacques Rousseau" },
            { "pascal", "Blaise Pascal" },
            { "mill", "John Stuart Mill" },
            { "berlin", "Isaiah Berlin" },
            { "hobbes", "Thomas Hobbes" },
            { "marx", "Karl Marx" },
            { "benjamin", "Walter Benjamin" },
            { "fromm", "Erich Fromm" },
            { "spengler", "Oswald Spengler" },
            { "sloterdijk", "Peter Sloterdijk" },
            { "nozick", "Robert Nozick" },
            { "macintyre", "Alasdair MacIntyre" },
            { "rachels", "James Rachels" },
            { "williams", "Bernard Williams" },
            { "feinberg", "Joel Feinberg" },
            { "blackburn", "Simon Blackburn" },
            { "putnam", "Hilary Putnam" },
            { "hadot", "Pierre Hadot" },
            { "condorcet", "Nicolas de Condorcet" },
            { "jankelevitch", "Vladimir Jankélévitch" },
            { "stoianovici", "Dragan Stoianovici" },
            { "solcan", "Mihail-Radu Solcan" },
            { "fuller", "Lon L. Fuller" }
        };

        static string ExpandMononymIfKnown(string s)
        {
            string t = TextUtil.Fold((s ?? "").Trim());
            string mapped;
            if (CanonicalMononymMap.TryGetValue(t, out mapped)) return mapped;
            return NormalizeDisplayAuthor(s);
        }

        static string ReorderSurnameFirstIfNeeded(string raw)
        {
            string s = TextUtil.CollapseWs(raw);
            if (string.IsNullOrEmpty(s) || s.Contains(",")) return s;
            var toks = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length != 2) return s;
            // Detectăm stil școlar/academic românesc integral majuscul: "BONCIU MARIUS-TIBERIU"
            bool allUpper = s == s.ToUpperInvariant() && Regex.IsMatch(s, @"[A-ZĂÂÎȘȚ]");
            if (!allUpper) return s;
            bool firstIsFirstName = HasFirstNameMatch(toks[0]);
            bool secondIsFirstName = HasFirstNameMatch(toks[1]);
            if (!firstIsFirstName && secondIsFirstName)
                return toks[1] + " " + toks[0];
            return s;
        }

        static bool HasFirstNameMatch(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            foreach (var sub in token.Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (CommonFirstNames.Contains(TextUtil.Fold(sub.Trim('.', ','))))
                    return true;
            }
            return false;
        }

        static bool HasStrongPersonEvidence(string candidate, HashSet<string> corroborationWords)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            var words = Regex.Matches(candidate, @"[\p{L}\-]+").Cast<Match>().Select(m => TextUtil.Fold(m.Value)).ToList();
            if (words.Count == 0) return false;
            if (words.Count == 1) return MononymAuthors.Contains(words[0]);
            if (Regex.IsMatch(candidate, @"\b[A-Z]\.\s*[A-Z]")) return true; // "G. W. Leibniz" sau "G.W.F. Hegel"
            if (HasFirstNameMatch(words[0]) || HasFirstNameMatch(words[1])) return true;
            if (MononymAuthors.Contains(words[words.Count - 1])) return true;
            if (corroborationWords != null && words.Any(w => w.Length >= 4 && corroborationWords.Contains(w))) return true;
            return false;
        }

        public static bool IsPlausiblePersonName(string raw, bool strictEvidenceOptional)
        {
            string s = CleanAuthorString(raw);
            if (s.Length < 4 || s.Length > 55) return false;
            if (Regex.IsMatch(s, @"\d")) return false;
            string sf = TextUtil.Fold(s);
            if (InstitutionOrCityRx.IsMatch(sf) || RoleNoiseRx.IsMatch(sf)) return false;

            // Permitem titluri patristice consacrate ("Sfântul Ioan Gură de Aur")
            if (Regex.IsMatch(sf, @"^(?:sfantul|sf\.|cuviosul)\s+[\p{L}\-\s]{4,45}$") && s.Split(' ').Length <= 6)
                return true;

            var tokens = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 1)
                return MononymAuthors.Contains(TextUtil.Fold(tokens[0]));
            if (tokens.Length < 2 || tokens.Length > 4) return false;

            int capitalNameWords = 0;
            int negHits = 0;
            bool hasFirstOrMono = false;
            foreach (var rawTok in tokens)
            {
                string tok = rawTok.Trim('.', ',');
                if (tok.Length == 0) return false;
                string tf = TextUtil.Fold(tok);
                if (NegativeNameWords.Contains(tf))
                {
                    // Particule nobiliare ("de", "von", "la") permise doar în interior, nu primul/ultimul cuvânt
                    if (Regex.IsMatch(tf, @"^(?:de|la|von|van|der|den|del|di|da)$") && rawTok != tokens[0] && rawTok != tokens[tokens.Length - 1])
                        continue;
                    negHits++;
                }
                if (HasFirstNameMatch(tok) || MononymAuthors.Contains(tf)) hasFirstOrMono = true;
                if (Regex.IsMatch(rawTok, @"^(?:[A-ZĂÂÎȘȚŞŢ]\.){1,4}$")) { capitalNameWords++; continue; }
                if (!Regex.IsMatch(tok, @"^[\p{Lu}][\p{L}\-']+$")) return false;
                if (tok.Length >= 2) capitalNameWords++;
            }

            if (negHits > 0 || capitalNameWords < 2) return false;
            if (!strictEvidenceOptional)
                return hasFirstOrMono || Regex.IsMatch(s, @"\b[A-Z]\.\s*[A-Z]");
            return true;
        }

        // =====================================================================
        // 8. Fuziune și curățare finală
        // =====================================================================

        static Signal<string> PickBestTitle(List<Signal<string>> signals, FilenameInfo fn, OnlineBookHit onlineHit, CipInfo cip, List<string> trace)
        {
            if (signals.Count == 0) return null;
            // Acordăm bonus dacă două surse independente (ex: Layout + Online, CIP + Nume fișier) confirmă același titlu
            for (int i = 0; i < signals.Count; i++)
            {
                var w1 = new HashSet<string>(TextUtil.ContentWords(signals[i].Value), StringComparer.Ordinal);
                if (w1.Count == 0) continue;
                int bonus = 0;
                for (int j = 0; j < signals.Count; j++)
                {
                    if (i == j) continue;
                    var w2 = TextUtil.ContentWords(signals[j].Value);
                    if (w2.Count == 0) continue;
                    int inter = w2.Count(w => w1.Contains(w));
                    if ((double)inter / Math.Max(w1.Count, w2.Count) >= 0.65) { bonus = 5; break; }
                }
                signals[i].Confidence = Math.Min(99, signals[i].Confidence + bonus);
            }
            var best = signals.OrderByDescending(s => s.Confidence).ThenByDescending(s => s.Value.Length).First();
            // Dacă un alt semnal (ex: Nume fișier) are exact aceleași cuvinte plus un cuvânt mic omis de OCR ("și") sau fără spațiu rupt ("Conditia" vs "Con ditia")
            string bestCompact = Regex.Replace(TextUtil.Fold(best.Value), @"[^a-z0-9]", "");
            var bestWords = TextUtil.ContentWords(best.Value);
            foreach (var alt in signals)
            {
                if (alt == best) continue;
                string altCompact = Regex.Replace(TextUtil.Fold(alt.Value), @"[^a-z0-9]", "");
                if (altCompact == bestCompact && alt.Value.Split(' ').Length != best.Value.Split(' ').Length)
                {
                    // Preferăm versiunea cu cuvinte curate (ex: "Condiția umană" vs "Con ditia", sau "Philosophy of logic" vs "Philosophy oflogic")
                    bool altBetter = !fn.IsOpaqueSlug && (alt.Source == "Nume fișier" || alt.Value.Split(' ').Length < best.Value.Split(' ').Length);
                    if (altBetter && Regex.Matches(alt.Value, @"\b[A-Za-z]{2,}\b").Count >= Regex.Matches(best.Value, @"\b[A-Za-z]{2,}\b").Count)
                    {
                        best = new Signal<string> { Value = RestoreDiacriticsFrom(alt.Value, best.Value), Confidence = best.Confidence, Source = best.Source + "+" + alt.Source };
                        break;
                    }
                }
                if (!fn.IsOpaqueSlug && alt.Source == "Nume fișier" && bestWords.Count >= 2)
                {
                    var altWords = TextUtil.ContentWords(alt.Value);
                    if (altWords.Count == bestWords.Count && bestWords.All(w => altWords.Contains(w)) && alt.Value.Split(' ').Length > best.Value.Split(' ').Length)
                    {
                        best = new Signal<string> { Value = RestoreDiacriticsFrom(alt.Value, best.Value), Confidence = best.Confidence, Source = best.Source + "+NumeFișier" };
                        break;
                    }
                }
            }
            best.Value = TextUtil.NormalizeHeadingCase(CleanTitleString(best.Value));
            trace.Add("[Fusion Title] Ales \"" + best.Value + "\" (" + best.Confidence + "% din " + best.Source + ") din " + signals.Count + " semnale.");
            return best;
        }

        static string RestoreDiacriticsFrom(string target, string donor)
        {
            var donorWords = (donor ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var tWords = (target ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tWords.Length; i++)
            {
                string tf = TextUtil.Fold(tWords[i]);
                foreach (var dw in donorWords)
                {
                    if (TextUtil.Fold(dw) == tf && dw != tWords[i] && Regex.IsMatch(dw, @"[ăâîșțĂÂÎȘȚ]"))
                    {
                        tWords[i] = char.IsUpper(tWords[i][0]) ? (char.ToUpper(dw[0]) + dw.Substring(1)) : dw.ToLowerInvariant();
                        break;
                    }
                }
            }
            return string.Join(" ", tWords);
        }

        static Signal<List<string>> PickBestAuthors(List<Signal<List<string>>> signals, string chosenTitle, List<string> trace)
        {
            if (signals.Count == 0) return null;
            string titleFold = TextUtil.Fold(chosenTitle);
            var valid = signals.Where(s => s.Value.Count > 0 && !s.Value.All(a => TextUtil.Fold(a) == titleFold)).ToList();
            if (valid.Count == 0) return null;

            // Dacă un semnal are doar un mononim (ex: "Popper") și un alt semnal are numele complet ("Karl Popper" / "Karl R. Popper"), preferăm forma completă!
            foreach (var sig in valid)
            {
                if (sig.Value.Count == 1 && !sig.Value[0].Contains(" "))
                {
                    string monoFold = TextUtil.Fold(sig.Value[0]);
                    var fuller = valid
                        .SelectMany(x => x.Value)
                        .Where(a => a.Contains(" ") && TextUtil.Fold(a).EndsWith(" " + monoFold))
                        .OrderByDescending(a => a.Length)
                        .FirstOrDefault();
                    if (!string.IsNullOrEmpty(fuller))
                        sig.Value[0] = fuller;
                }
            }

            var best = valid.OrderByDescending(s => s.Confidence).ThenByDescending(s => s.Value.Sum(x => x.Length)).First();
            // Dacă un alt semnal are exact același nume de familie și prenume din lexicon SAU diferă prin max 1 literă OCR (ex: "Adrian Nilă" vs "Adrian Niță")
            if (best.Value.Count == 1)
            {
                var bParts = best.Value[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (bParts.Length >= 2)
                {
                    string bFirst = TextUtil.Fold(bParts[0]);
                    string bLast = TextUtil.Fold(bParts[bParts.Length - 1]);
                    foreach (var sig in valid)
                    {
                        if (sig == best || sig.Value.Count != 1) continue;
                        var sParts = sig.Value[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (sParts.Length < 2) continue;
                        string sFirst = TextUtil.Fold(sParts[0]);
                        string sLast = TextUtil.Fold(sParts[sParts.Length - 1]);
                        if (sLast == bLast && !HasFirstNameMatch(bParts[0]) && HasFirstNameMatch(sParts[0]))
                        {
                            best = new Signal<List<string>> { Value = new List<string> { sig.Value[0] }, Confidence = best.Confidence, Source = best.Source + "+" + sig.Source };
                            break;
                        }
                        if (sFirst == bFirst && Math.Abs(sLast.Length - bLast.Length) <= 1 && sLast != bLast
                            && sig.Source.StartsWith("Layout", StringComparison.Ordinal) && Regex.IsMatch(sig.Value[0], @"[ăâîșțĂÂÎȘȚ]"))
                        {
                            best = new Signal<List<string>> { Value = new List<string> { sig.Value[0] }, Confidence = best.Confidence, Source = sig.Source + "+" + best.Source };
                            break;
                        }
                    }
                }
            }
            trace.Add("[Fusion Author] Ales \"" + string.Join(", ", best.Value) + "\" (" + best.Confidence + "% din " + best.Source + ").");
            return best;
        }

        static string StripRedundantAuthorFromTitle(string title, List<string> authors)
        {
            if (string.IsNullOrWhiteSpace(title) || authors == null || authors.Count == 0) return title;
            string t = title.Trim();
            foreach (var a in authors)
            {
                if (string.IsNullOrWhiteSpace(a)) continue;
                string rx1 = @"^" + Regex.Escape(a) + @"\s*[-–—:,]\s*";
                if (Regex.IsMatch(t, rx1, RegexOptions.IgnoreCase))
                    t = Regex.Replace(t, rx1, "", RegexOptions.IgnoreCase).Trim();
                // Și numele de familie la început sau final ("Leibniz, G. W. Eseuri...", "rachels Introducere...")
                string[] parts = a.Split(' ');
                string last = parts[parts.Length - 1];
                if (last.Length >= 4)
                {
                    string rxInit = @"^" + Regex.Escape(last) + @"(?:,\s*(?:[A-Z]\.\s*)+|\s+(?:[A-Z]\.\s*)+)?\s*[-–—:,\s]\s*";
                    if (Regex.IsMatch(t, rxInit, RegexOptions.IgnoreCase) && t.Length > last.Length + 6)
                        t = Regex.Replace(t, rxInit, "", RegexOptions.IgnoreCase).Trim();
                    string rx2 = @"\s*[-–—]\s*(?:" + Regex.Escape(a) + @"|" + Regex.Escape(last) + @")\s*$";
                    if (Regex.IsMatch(t, rx2, RegexOptions.IgnoreCase))
                        t = Regex.Replace(t, rx2, "", RegexOptions.IgnoreCase).Trim();
                }
            }
            return t.Length >= 2 ? t : title;
        }

        static bool IsGoodTitle(string t)
        {
            string c = CleanTitleString(t);
            if (c.Length < 3) return false;
            if (MetaTextRepair.LooksLikeProse(c)) return false;
            if (JstorCover.IsBoilerplate(c)) return false;
            // foaia de gardă JSTOR / date de revistă, nu titlul lucrării („Source: The Philosophical Review, Vol. 71, No. 1 ...”)
            if (Regex.IsMatch(c, @"^(?:Source|Author\(s\)|Reviewed works?\(s\)|Published by|Stable URL|Accessed|Your use of)\s*:", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(c, @"\bVol(?:ume)?\.?\s*\d+\s*,\s*(?:No|Nr|Issue)\.?\s*\d+", RegexOptions.IgnoreCase)) return false;
            // bucată dintr-o listă de lucrări („(1970), Life of the Mind (operă postumă, 1978)”)
            if (Regex.IsMatch(c, @"^\(\s*\d{4}\s*\)|\boper[ăa] postum[ăa]\b", RegexOptions.IgnoreCase)) return false;
            // Respingem zgomot OCR grafic, URL-uri/căi, erori tipografice și cuvinte fără vocale ("MRmnnoonM dt st...", "TJâF", "ct c cd")
            if (Regex.IsMatch(c, @"[=\[\]{}|<>~\\\*]|(?:file:///|C:/|C:\\|paginare\b|\.indd\b)", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(c, @"^[!:;*]|[0-9][A-ZĂÂÎȘȚ][a-z]|^\d+\.[A-ZĂÂÎȘȚ]")) return false;
            if (Regex.IsMatch(c, @"^(?:Bibliografie\s*:|cuv[aâî]nt\s*[iî]nainte$|cuvtnainte$)", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(c, @"\s+[-–—:]\s*$")) return false;
            if (c.Count(ch => ch == '!') >= 2) return false;
            string tf = TextUtil.Fold(c);
            string lettersOnly = Regex.Replace(tf, @"[^a-z]", "");
            if (lettersOnly.Length < 3) return false;
            int weirdChars = 0;
            foreach (char ch in c)
                if (!char.IsLetterOrDigit(ch) && " ,.;:?-–—()'„”\"/&+".IndexOf(ch) < 0) weirdChars++;
            if (weirdChars > Math.Max(1, c.Length / 8)) return false;
            var toks = c.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length == 1 && toks[0].Length <= 5 && Regex.IsMatch(toks[0], @"^[A-Z]{2,}.*[a-zăâîșț].*[A-Z]$")) return false;
            if (toks.Length == 1 && toks[0].Length <= 4 && !Regex.IsMatch(tf, @"[aeiouy]")) return false;

            int vowelless = 0, goodWords = 0, junkShortTokens = 0, singleCharToks = 0;
            foreach (var tok in toks)
            {
                if (tok.Length == 1 && char.IsLetter(tok[0])) singleCharToks++;
                if (tok.Length >= 7)
                {
                    int transitions = 0;
                    for (int k = 1; k < tok.Length; k++)
                    {
                        if (char.IsLetter(tok[k - 1]) && char.IsLetter(tok[k]) && char.IsLower(tok[k - 1]) && char.IsUpper(tok[k]))
                            transitions++;
                    }
                    if (transitions >= 3) return false;
                }
                string low = TextUtil.Fold(tok.Trim(',', '.', ';', ':', '(', ')'));
                if (low.Length >= 1 && low.Length <= 2 && Regex.IsMatch(low, @"^[a-z]+$")
                    && !Regex.IsMatch(low, @"^(?:a|e|i|o|u|in|la|de|cu|pe|si|sa|se|ce|un|al|ai|of|to|on|at|by|as|an|is|or|ii|iv|vi)$"))
                    junkShortTokens++;
                if (Regex.IsMatch(low, @"^[a-z]{2,}$") && !Regex.IsMatch(low, @"^[ivxlc]+$"))
                {
                    if (Regex.IsMatch(low, @"[aeiouy]")) goodWords++;
                    else vowelless++;
                }
            }
            if (goodWords == 0 || junkShortTokens >= 3) return false;
            if (toks.Length >= 5 && singleCharToks >= 3) return false; // kerning rupt gen "5.P ersp ectiva"
            if (toks.Length >= 4 && vowelless > toks.Length * 0.35) return false;
            if (Regex.IsMatch(tf, @"^(?:titlu\s+necunoscut|unknown(?:\s+title)?|untitled|document\s*\d*|doc\s*\d*|scan\s*\d*|cuprins|sumar|contents|prefata|introducere|camscanner|page\s*\d+|pag\s*\d+)$"))
                return false;
            if (Regex.IsMatch(c, @"^[0-9a-fA-F]{16,}$")) return false;
            return true;
        }

        static string CleanTitleString(string s)
        {
            string t = TextUtil.CollapseWs(s);
            t = Regex.Replace(t, @"^\[[^\]\)]{2,80}[\)\]]\s*", "");
            t = Regex.Replace(t, @"\s+:\s+", ": ");
            t = Regex.Replace(t, @"(?<=\p{L}\s)Ia(?=\s+\p{L})", "la");
            t = Regex.Replace(t, @"\s+", " ").Trim(' ', '/', ':', ';', '-', '–', '—', '.', '"', '„', '”');
            // Normalizăm subtitlu cu " - " sau "_"
            t = Regex.Replace(t, @"\s+_\s+", ": ");
            return t;
        }

        static string CleanAuthorString(string s)
        {
            string t = TextUtil.CollapseWs(s);
            t = Regex.Replace(t, @"^(?:pr\.|preot|prof\.|dr\.|acad\.|conf\.|lect\.|ierod\.|arhim\.)\s+", "", RegexOptions.IgnoreCase);
            // Eliminăm punctul OCR rătăcit după prenume complet ("Klaus. Schatz" -> "Klaus Schatz"), păstrând inițialele ("G. W.")
            t = Regex.Replace(t, @"(?<=\b\p{L}{2,})\.(?=\s+\p{Lu})", "");
            return t.Trim(' ', ',', '.', ':', ';', '-', '–', '—', '"', '„', '”');
        }

        static string NormalizeDisplayAuthor(string s)
        {
            string c = CleanAuthorString(s);
            if (c.Contains(",") && c.Split(',').Length == 2)
            {
                // Dacă e "Nume, Prenume" și niciuna din părți nu conține deja spațiu multiplu suspect
                string left = c.Split(',')[0].Trim();
                if (!left.Contains(" ")) c = ReverseCommaName(c);
            }
            return TextUtil.NormalizeAuthorCase(c);
        }

        static string ReverseCommaName(string s)
        {
            var p = s.Split(new[] { ',' }, 2);
            if (p.Length != 2) return s.Trim();
            return (p[1].Trim() + " " + p[0].Trim()).Trim();
        }

        static bool IsScannerTool(string tool)
        {
            string tf = TextUtil.Fold(tool);
            return Regex.IsMatch(tf, @"(?:camscanner|scanner|abbyy|naps2|pdf24|ilovepdf|smallpdf|acrobat\s+scan|office\s+lens|chrome|skia|quartz)");
        }

        // =====================================================================
        // 9. Câmpuri bibliografice extinse (pentru catalog & export XLSX)
        // =====================================================================

        static void ExtractRichBookFields(
            DocumentExtract doc,
            DetectedMetadata res,
            CipInfo cip,
            FilenameInfo fn,
            OnlineBookHit onlineHit,
            string allDocText)
        {
            string safeDocText = allDocText ?? "";

            // 1. Subtitlu din titlu (": " sau " — ") sau OnlineHit
            if (onlineHit != null && !string.IsNullOrWhiteSpace(onlineHit.Subtitle))
                res.Subtitle = TextUtil.CollapseWs(onlineHit.Subtitle);
            else if (!string.IsNullOrEmpty(res.Title))
            {
                int sepIdx = res.Title.IndexOf(": ", StringComparison.Ordinal);
                if (sepIdx <= 0) sepIdx = res.Title.IndexOf(" — ", StringComparison.Ordinal);
                if (sepIdx > 2 && sepIdx < res.Title.Length - 4)
                    res.Subtitle = res.Title.Substring(sepIdx + (res.Title[sepIdx] == ':' ? 2 : 3)).Trim();
            }

            // 2. Limbă (text extras -> Embedded -> Online)
            res.Language = DetectLanguageCode(safeDocText, doc.Embedded, onlineHit);

            // 3. Traducători
            if (cip != null && cip.Translators.Count > 0)
                foreach (var t in cip.Translators) AddUniqueName(res.Translators, t);
            if (res.Translators.Count == 0)
            {
                foreach (Match tm in Regex.Matches(safeDocText, @"(?:traducere|tradus[ăa]?|trad\.|translat(?:ed|ion))\s+(?:din\s+[\p{L}\-\.\s]{2,30}\s+)?(?:de|by)\s+([A-ZĂÂÎȘȚ][\p{L}\-\.]{2,25}\s+[A-ZĂÂÎȘȚ][\p{L}\-\.\s]{2,35})(?=[,\.;\n]|$|\s+(?:și|and)\s+)", RegexOptions.IgnoreCase))
                {
                    foreach (var part in Regex.Split(tm.Groups[1].Value, @"\s+(?:și|and)\s+|,\s*"))
                    {
                        string cand = CleanAuthorString(part);
                        if (IsPlausiblePersonName(cand, false)) AddUniqueName(res.Translators, NormalizeDisplayAuthor(cand));
                    }
                    if (res.Translators.Count >= 3) break;
                }
            }

            // 4. Coordonatori / Editori
            if (cip != null && cip.Editors.Count > 0)
                foreach (var e in cip.Editors) AddUniqueName(res.Editors, e);
            if (res.Editors.Count == 0)
            {
                foreach (Match em in Regex.Matches(safeDocText, @"(?:coordonator|coord\.|edi[tț]ie\s+[iî]ngrijit[aă]\s+de|edited\s+by)\s*[:\s]*([A-ZĂÂÎȘȚ][\p{L}\-\.]{2,25}\s+[A-ZĂÂÎȘȚ][\p{L}\-\.\s]{2,35})(?=[,\.;\n\)]|$)", RegexOptions.IgnoreCase))
                {
                    string cand = CleanAuthorString(em.Groups[1].Value);
                    if (IsPlausiblePersonName(cand, false)) AddUniqueName(res.Editors, NormalizeDisplayAuthor(cand));
                }
            }

            // 5. Oraș & fallback Editură din pagini front-matter doar pe linii de imprint/copertă (nu din note bibliografice)
            string pageCity = "";
            string pagePublisher = "";
            foreach (var p in doc.Pages.Where(x => !x.IsBackMatter && x.PageIndex <= 4 && (x.Role == PageRole.CopyrightCip || x.Role == PageRole.TitlePage || x.Role == PageRole.Cover)))
            {
                foreach (var l in p.Lines)
                {
                    bool imprintContext = p.Role == PageRole.CopyrightCip || l.YRatio >= 0.72
                        || Regex.IsMatch(l.Text, @"(?:editura|press|publishing|©|copyright|\bisbn\b|tipar)", RegexOptions.IgnoreCase);
                    if (!imprintContext) continue;
                    if (string.IsNullOrEmpty(pageCity))
                    {
                        var cm = Regex.Match(l.Text, @"\b(Bucure[sș]ti|Cluj(?:-Napoca)?|Ia[sș]i|Timi[sș]oara|Sibiu|Bra[sș]ov|Craiova|Oradea|New\s+York|London|Oxford|Cambridge|Paris|Princeton|Chicago|Boston|Minneapolis)\b");
                        if (cm.Success) pageCity = TextUtil.CollapseWs(cm.Value);
                    }
                    if (string.IsNullOrEmpty(res.Publisher) && string.IsNullOrEmpty(pagePublisher))
                    {
                        var pm = Regex.Match(l.Text, @"\b(Editura\s+[A-ZĂÂÎȘȚ][\p{L}0-9&\-\.\s]{2,50}|(?:Oxford|Cambridge|Harvard|Princeton|MIT)\s+University\s+Press|Routledge|Humanitas|Polirom|Nemira|Paralela\s*45|Idea\s+Design\s*&\s*Print)\b", RegexOptions.IgnoreCase);
                        if (pm.Success) pagePublisher = CleanPublisherString(pm.Groups[1].Value);
                    }
                }
            }
            res.City = FirstNonEmpty(cip != null ? cip.City : "", onlineHit != null ? onlineHit.City : "", fn.City, pageCity);
            if (string.IsNullOrEmpty(res.Publisher) && !string.IsNullOrEmpty(pagePublisher))
                res.Publisher = pagePublisher;

            // 6. An original (dacă ediție/traducere ulterioară menționează anul original)
            int? origCand = null;
            var origMatches = Regex.Matches(safeDocText, @"(?:(?:©|copyright)[^\n]{0,60}?|(?:traducerea\s+a\s+fost\s+f[aă]cut[aă]\s+dup[aă]|titlul\s+original|original\s+(?:title|edition)|first\s+published)[^\n]{0,120}?)\b(1[789]\d\d|20[0-2]\d)\b", RegexOptions.IgnoreCase);
            foreach (Match om in origMatches)
            {
                int oy = int.Parse(om.Groups[1].Value);
                if (res.Year.HasValue && oy < res.Year.Value - 1 && (!origCand.HasValue || oy < origCand.Value))
                    origCand = oy;
            }
            res.OriginalYear = origCand;

            // 7. Ediție
            string edCombined = (fn.Edition + "\n" + safeDocText);
            var edRx = Regex.Match(edCombined, @"\b(Edi[tț]ia\s+a\s+[IVX\d]+-a(?:\s+rev[aă]zut[aă](?:\s+[sș]i\s+ad[aă]ugit[aă])?)?|\d+(?:st|nd|rd|th)\s+edition|(?:Revised|First|Second|Third|Fourth)\s+Edition)\b", RegexOptions.IgnoreCase);
            if (edRx.Success) res.Edition = TextUtil.CollapseWs(edRx.Groups[1].Value);

            // 8. Volum
            string volSource = (res.Title + " " + doc.FileName + " " + (onlineHit != null ? onlineHit.Volume : ""));
            var volRx = Regex.Match(volSource, @"\b((?:Vol(?:umul)?\.?|Tom(?:ul)?\.?|Book|Part(?:ea)?)\s*[IVX]{1,5}\b|(?:Vol(?:umul)?\.?|Tom(?:ul)?\.?)\s*\d{1,2})\b", RegexOptions.IgnoreCase);
            if (volRx.Success) res.Volume = TextUtil.CollapseWs(volRx.Groups[1].Value);
            else if (onlineHit != null && !string.IsNullOrWhiteSpace(onlineHit.Volume)) res.Volume = onlineHit.Volume.Trim();

            // 9. Colecție / Serie
            var serPageM = Regex.Match(safeDocText, @"\b((?:Colec[tț]ia|Seria|Bollingen\s+Series|Library\s+of)\s+[A-ZĂÂÎȘȚ][\p{L}0-9\-\s]{2,40}|PSB\s*\d+)\b", RegexOptions.IgnoreCase);
            string fnPsb = "";
            var psbFnM = Regex.Match(doc.FileName ?? "", @"\b(PSB[\s\-]*\d+)\b", RegexOptions.IgnoreCase);
            if (psbFnM.Success) fnPsb = psbFnM.Groups[1].Value.ToUpperInvariant().Replace('-', ' ');
            res.Series = FirstNonEmpty(cip != null ? cip.Series : "", onlineHit != null ? onlineHit.Series : "", fnPsb, serPageM.Success ? TextUtil.CollapseWs(serPageM.Groups[1].Value) : "");

            // 10. ISSN
            var issnM = Regex.Match(safeDocText, @"\bISSN\s*[:#]?\s*(\d{4}-\d{3}[\dX])\b", RegexOptions.IgnoreCase);
            res.Issn = FirstNonEmpty(onlineHit != null ? onlineHit.Issn : "", issnM.Success ? issnM.Groups[1].Value.ToUpperInvariant() : "");

            // 11. CDU & Subiecte
            if (cip != null)
            {
                res.Cdu = cip.Cdu;
                foreach (var sj in cip.Subjects)
                    if (!res.Subjects.Contains(sj, StringComparer.OrdinalIgnoreCase) && res.Subjects.Count < 4) res.Subjects.Add(sj);
            }
            if (onlineHit != null)
                foreach (var sj in onlineHit.Subjects)
                    if (!res.Subjects.Contains(sj, StringComparer.OrdinalIgnoreCase) && res.Subjects.Count < 4) res.Subjects.Add(sj);
            foreach (var emb in doc.Embedded)
                if (!string.IsNullOrWhiteSpace(emb.Subject))
                    foreach (var sj in emb.Subject.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string sc = TextUtil.CollapseWs(sj);
                        if (sc.Length >= 3 && !res.Subjects.Contains(sc, StringComparer.OrdinalIgnoreCase) && res.Subjects.Count < 4)
                            res.Subjects.Add(sc);
                    }

            // 12. Tip document
            string fnFold = TextUtil.Fold(doc.FileName);
            string txtFold = TextUtil.Fold(safeDocText);
            if (res.IsArticle || Regex.IsMatch(fnFold, @"\b(?:journal|review)\b"))
                res.DocumentType = "Articol";
            else if (!string.IsNullOrEmpty(fn.DocumentTypeHint))
                res.DocumentType = fn.DocumentTypeHint;
            else if (Regex.IsMatch(fnFold, @"\b(?:disertat|licenta|teza|eseu)\b") || Regex.IsMatch(txtFold, @"\b(?:lucrare\s+de\s+(?:disertatie|licenta)|teza\s+de\s+doctorat)\b"))
                res.DocumentType = "Lucrare academică";
            else if (Regex.IsMatch(fnFold, @"\b(?:curs|syllabus|fisa\s+\d|gandire\s+critica)\b"))
                res.DocumentType = "Curs / Suport";
            else if (Regex.IsMatch(fnFold + " " + TextUtil.Fold(res.Title), @"\b(?:utrenier|liturghie|vecernie|psaltire|buchet\s+.*athonit|cantari)\b"))
                res.DocumentType = "Carte liturgică / Muzicală";
            else if (res.PageCount > 0 && res.PageCount <= 45 && !Regex.IsMatch(fnFold, @"\b(?:shortness\s+of\s+life|critique\s+of\s+utilitarianism|dogmas)\b"))
                res.DocumentType = "Capitol / Extras";
            else
                res.DocumentType = "Carte";
        }

        static void AddUniqueName(List<string> list, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string nf = TextUtil.Fold(name);
            if (!list.Any(x => TextUtil.Fold(x) == nf)) list.Add(name);
        }

        static string CleanPublisherString(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            string t = TextUtil.CollapseWs(s).Trim(' ', ',', '.', ';', ':', '-', '–', '—', '"');
            t = Regex.Replace(t, @"\s*,?\s*\b(?:1[5-9]\d\d|20[0-3]\d)\b.*$", "").Trim(' ', ',', '.', ';');
            string tf = TextUtil.Fold(t);
            if (Regex.IsMatch(tf, @"^(?:[0-9a-f]{12,}|anna.?s.*|\d+|editura\s+de\s+mai\s+sus|ed\.\s*(?:a\s+[ivx\d]|[a-z]\.))")) return "";
            if (t.Length > 75) t = t.Substring(0, 75).Trim();
            return t;
        }

        // cuvinte frecvente (fără diacritice, cum le lasă TextUtil.Fold), alese să nu se confunde între limbi
        static readonly Dictionary<string, string> OtherLanguageWords = new Dictionary<string, string>
        {
            { "it", @"\b(?:della|delle|degli|nella|nelle|sono|questo|questa|anche|perche|essere|editore|capitolo|introduzione)\b" },
            { "es", @"\b(?:los|las|por|para|esta|pero|como|sobre|tambien|desde|editorial|capitulo|introduccion)\b" },
            { "pt", @"\b(?:nao|uma|pelo|pela|sao|tambem|isso|editora|capitulo|introducao|voce|entre os)\b" },
            { "nl", @"\b(?:het|een|zijn|niet|voor|wordt|ook|uitgeverij|hoofdstuk|inleiding|deze|naar)\b" },
            { "pl", @"\b(?:sie|jest|oraz|przez|ktore|wydawnictwo|rozdzial|wstep|tylko|takze|jako)\b" },
            { "hu", @"\b(?:egy|hogy|nem|kiado|fejezet|bevezetes|vagy|csak|mint|ezt)\b" },
            { "cs", @"\b(?:jsou|neni|nebo|take|ktery|ktera|nakladatelstvi|kapitola|uvod|jako|jeho)\b" },
            { "sv", @"\b(?:och|att|som|inte|med|eller|kapitel|forlag|inledning|det ar)\b" },
            { "tr", @"\b(?:bir|ve|ile|icin|olarak|gibi|daha|yayinlari|bolum|giris)\b" },
        };

        internal static string DetectLanguageCode(string text, List<EmbeddedMeta> embedded, OnlineBookHit onlineHit)
        {
            string f = TextUtil.Fold(text ?? "");
            if (f.Length >= 40)
            {
                int roScore = Regex.Matches(f, @"\b(?:si|pentru|despre|care|este|sunt|sau|intr|prin|fara|catre|editura|bucuresti|capitolul|introducere)\b").Count;
                int roDiac = 0;
                foreach (char c in (text ?? "")) if ("ăâîșțĂÂÎȘȚ".IndexOf(c) >= 0) roDiac++;
                int enScore = Regex.Matches(f, @"\b(?:the|and|of|that|with|from|this|which|university|press|chapter|published|copyright)\b").Count;
                int frScore = Regex.Matches(f, @"\b(?:les|des|une|dans|pour|avec|sur|edition|paris|philosophie|histoire)\b").Count;
                int deScore = Regex.Matches(f, @"\b(?:und|der|die|das|ein|eine|mit|von|fur|verlag|philosophie)\b").Count;

                int roTotal = roScore * 2 + (roDiac >= 4 ? Math.Min(roDiac, 12) : 0);
                int enTotal = enScore * 2;
                if (roTotal >= 6 && roTotal >= enTotal) return "ro";
                if (enScore >= 3 && enTotal >= roTotal && enScore >= frScore && enScore >= deScore) return "en";
                if (frScore >= 3 && frScore > enScore && frScore >= deScore) return "fr";
                if (deScore >= 3 && deScore > enScore) return "de";
                // alte limbi cu dicționar în Windows: cuvintele cele mai frecvente ale fiecăreia
                string bestLang = null; int bestScore = 0;
                foreach (var kv in OtherLanguageWords)
                {
                    int sc = Regex.Matches(f, kv.Value).Count;
                    if (sc > bestScore) { bestScore = sc; bestLang = kv.Key; }
                }
                if (bestLang != null && bestScore >= 4 && bestScore > enScore && bestScore > frScore && bestScore > deScore) return bestLang;
            }
            // scrieri nelatine: greacă, chirilică
            string raw = text ?? "";
            if (raw.Length >= 40)
            {
                int greek = 0, cyr = 0, latin = 0, uk = 0, bg = 0;
                foreach (char c in raw)
                {
                    if (c >= '\u0370' && c <= '\u03FF' || c >= '\u1F00' && c <= '\u1FFF') greek++;
                    else if (c >= '\u0400' && c <= '\u04FF')
                    {
                        cyr++;
                        if ("іїєґІЇЄҐ".IndexOf(c) >= 0) uk++;
                        if (c == 'ъ' || c == 'Ъ') bg++;
                    }
                    else if (c < 0x250 && char.IsLetter(c)) latin++;
                }
                if (greek >= 30 && greek > latin) return "el";
                if (cyr >= 30 && cyr > latin)
                {
                    if (uk * 50 >= cyr) return "uk";
                    if (bg * 60 >= cyr && raw.IndexOf('ы') < 0) return "bg";
                    return "ru";
                }
            }

            string rawLang = FirstNonEmpty(
                onlineHit != null ? onlineHit.Language : "",
                embedded.Select(e => e.Language).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "");
            string lf = TextUtil.Fold(rawLang);
            if (lf.StartsWith("rum") || lf.StartsWith("ron") || lf == "ro" || lf.Contains("romanian")) return "ro";
            if (lf.StartsWith("eng") || lf == "en" || lf.StartsWith("en-") || lf.Contains("english")) return "en";
            if (lf.StartsWith("fre") || lf.StartsWith("fra") || lf == "fr" || lf.StartsWith("fr-")) return "fr";
            if (lf.StartsWith("ger") || lf.StartsWith("deu") || lf == "de" || lf.StartsWith("de-")) return "de";
            if (lf.StartsWith("ita") || lf == "it" || lf.StartsWith("it-")) return "it";
            if (lf.StartsWith("spa") || lf == "es" || lf.StartsWith("es-")) return "es";
            if (lf.StartsWith("por") || lf == "pt" || lf.StartsWith("pt-")) return "pt";
            if (lf.StartsWith("lat") || lf == "la") return "la";
            if (rawLang.Length > 2 && rawLang.Length <= 5 && rawLang[2] == '-') return rawLang.Substring(0, 2).ToLowerInvariant();
            return rawLang.Length >= 2 && rawLang.Length <= 5 ? rawLang.ToLowerInvariant() : "";
        }
    }
}
