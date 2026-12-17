using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataDetector
{
    static class Program
    {
        static readonly HashSet<string> SupportedExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".epub", ".docx", ".fb2", ".djvu", ".rtf", ".txt"
        };

        static readonly Regex AdminDocRx = new Regex(
            @"(?:adeverin[tț]|comunicare\s+pf|acte\s+de\s+proprietate|cadastru|extras\s+informare|recep[tț]ie|stagiu\s+canon|certificat|factur[aă]|contract)",
            RegexOptions.IgnoreCase);

        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length == 0)
            {
                PrintHelp();
                return 0;
            }

            string cmd = args[0].ToLowerInvariant();
            string target = "";
            string listFile = "";
            string reportPath = "";
            string jsonPath = "";
            string xlsxPath = "";
            string outGt = "";
            string template = "";
            OcrMode ocr = OcrMode.Auto;
            bool useOnline = true;
            bool excludeAdmin = false;
            int limit = 0;

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--ocr" && i + 1 < args.Length)
                {
                    string v = args[++i].ToLowerInvariant();
                    ocr = v == "always" ? OcrMode.Always : v == "off" ? OcrMode.Off : OcrMode.Auto;
                }
                else if (a == "--online") useOnline = true;
                else if (a == "--offline") useOnline = false;
                else if (a == "--exclude-admin") excludeAdmin = true;
                else if (a == "--limit" && i + 1 < args.Length) int.TryParse(args[++i], out limit);
                else if (a == "--report" && i + 1 < args.Length) reportPath = args[++i];
                else if (a == "--json" && i + 1 < args.Length) jsonPath = args[++i];
                else if (a == "--xlsx" && i + 1 < args.Length) xlsxPath = args[++i];
                else if (a == "--list" && i + 1 < args.Length) listFile = args[++i];
                else if (a == "--out" && i + 1 < args.Length) outGt = args[++i];
                else if (a == "--template" && i + 1 < args.Length) template = args[++i];
                else if (!a.StartsWith("--", StringComparison.Ordinal) && string.IsNullOrEmpty(target)) target = a;
            }

            string exeDir = Path.GetDirectoryName(typeof(Program).Assembly.Location) ?? Environment.CurrentDirectory;
            string cacheDir = Path.Combine(exeDir, ".cache");

            using (var worker = new WinRtPdfOcrWorker())
            {
                var online = useOnline ? new OnlineLookup(cacheDir) : null;
                try
                {
                    if (cmd == "inspect")
                    {
                        if (string.IsNullOrEmpty(target) || !File.Exists(target))
                        {
                            Console.Error.WriteLine("Fișier inexistent: " + target);
                            return 2;
                        }
                        return RunInspect(target, ocr, online, worker, template);
                    }
                    if (cmd == "analyze")
                    {
                        var files = CollectFiles(target, listFile, excludeAdmin, limit);
                        if (files.Count == 0)
                        {
                            Console.Error.WriteLine("Niciun document găsit.");
                            return 2;
                        }
                        return RunAnalyze(files, ocr, online, worker, reportPath, jsonPath, xlsxPath, template);
                    }
                    if (cmd == "eval")
                    {
                        if (string.IsNullOrEmpty(target) || !File.Exists(target))
                        {
                            Console.Error.WriteLine("Fișier ground truth inexistent: " + target);
                            return 2;
                        }
                        return RunEval(target, ocr, online, worker, reportPath, xlsxPath, template);
                    }
                    if (cmd == "init-gt")
                    {
                        var files = CollectFiles(target, listFile, excludeAdmin, limit > 0 ? limit : 20);
                        string dst = string.IsNullOrEmpty(outGt) ? Path.Combine(exeDir, "ground_truth.template.json") : outGt;
                        return RunInitGt(files, dst, ocr, online, worker, template);
                    }
                    PrintHelp();
                    return 1;
                }
                finally
                {
                    if (online != null) online.SaveCache();
                }
            }
        }

        static void PrintHelp()
        {
            Console.WriteLine("MetadataDetector - Test harness separat pentru Titlu / Autor / An / Pagini");
            Console.WriteLine("Comenzi:");
            Console.WriteLine("  inspect <fisier> [--ocr auto|always|off] [--online|--offline]");
            Console.WriteLine("  analyze [<folder|fisier>] [--list lista.txt] [--limit N] [--exclude-admin] [--ocr auto|always|off] [--online|--offline] [--report report.html] [--json out.json] [--xlsx out.xlsx]");
            Console.WriteLine("  eval <ground_truth.json> [--ocr auto|always|off] [--online|--offline] [--report report.html] [--xlsx out.xlsx]");
            Console.WriteLine("  init-gt [<folder>] [--list lista.txt] --out ground_truth.json [--limit N]");
        }

        static List<string> CollectFiles(string target, string listFile, bool excludeAdmin, int limit)
        {
            var files = new List<string>();
            if (!string.IsNullOrEmpty(listFile) && File.Exists(listFile))
            {
                foreach (var l in File.ReadAllLines(listFile, Encoding.UTF8))
                {
                    string p = l.Trim().Trim('"');
                    if (p.Length > 0 && File.Exists(p) && SupportedExt.Contains(Path.GetExtension(p)))
                        files.Add(Path.GetFullPath(p));
                }
            }
            else if (!string.IsNullOrEmpty(target))
            {
                if (File.Exists(target))
                    files.Add(Path.GetFullPath(target));
                else if (Directory.Exists(target))
                {
                    foreach (var f in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
                    {
                        if (!SupportedExt.Contains(Path.GetExtension(f))) continue;
                        if (excludeAdmin && AdminDocRx.IsMatch(Path.GetFileName(f))) continue;
                        files.Add(f);
                    }
                }
            }
            files = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (limit > 0 && files.Count > limit) files = files.Take(limit).ToList();
            return files;
        }

        static int RunInspect(string file, OcrMode ocr, OnlineLookup online, WinRtPdfOcrWorker worker, string template)
        {
            var doc = DocumentReader.Read(file, ocr, worker, 8, 2);
            var res = MetadataAnalyzer.Analyze(doc, online, template);

            Console.WriteLine("========================================================================");
            Console.WriteLine("FISIER:      " + res.FileName);
            Console.WriteLine("TITLU:       " + res.Title + "   [" + res.TitleConfidence + "% · " + res.TitleSource + "]");
            Console.WriteLine("AUTOR(I):    " + (res.Authors.Count > 0 ? res.AuthorsText : "(lipsa)") + "   [" + res.AuthorConfidence + "% · " + res.AuthorSource + "]");
            Console.WriteLine("AN:          " + (res.Year.HasValue ? res.Year.Value.ToString() : "(lipsa)") + "   [" + res.YearConfidence + "% · " + res.YearSource + "]");
            Console.WriteLine("PAGINI:      " + res.PageCount + "   [" + res.PageCountConfidence + "% · " + res.PageCountSource + "]");
            Console.WriteLine("ISBN / DOI:  " + (string.IsNullOrEmpty(res.Isbn) ? "-" : res.Isbn) + " / " + (string.IsNullOrEmpty(res.Doi) ? "-" : res.Doi) + (string.IsNullOrEmpty(res.Issn) ? "" : " | ISSN: " + res.Issn));
            Console.WriteLine("EDITURA/ORAS:" + (string.IsNullOrEmpty(res.Publisher) ? " -" : " " + res.Publisher) + (string.IsNullOrEmpty(res.City) ? "" : " (" + res.City + ")"));
            Console.WriteLine("EXTRA META:  Limba=" + (string.IsNullOrEmpty(res.Language) ? "-" : res.Language)
                + " | Tip=" + res.DocumentType
                + (res.OriginalYear.HasValue ? " | AnOrig=" + res.OriginalYear.Value : "")
                + (string.IsNullOrEmpty(res.Edition) ? "" : " | Ed=" + res.Edition)
                + (string.IsNullOrEmpty(res.Volume) ? "" : " | Vol=" + res.Volume)
                + (string.IsNullOrEmpty(res.Series) ? "" : " | Serie=" + res.Series)
                + (string.IsNullOrEmpty(res.TranslatorsText) ? "" : " | Trad=" + res.TranslatorsText)
                + (string.IsNullOrEmpty(res.EditorsText) ? "" : " | Coord=" + res.EditorsText));
            Console.WriteLine("INCREDERE:   " + res.OverallConfidence + "  |  OCR=" + res.UsedOcr + "  |  Online=" + res.UsedOnline + "  |  " + res.ElapsedMs + " ms");
            Console.WriteLine("NUME PROPUS: " + res.SuggestedFileName);
            Console.WriteLine("------------------------------------------------------------------------");
            Console.WriteLine("TRACE:");
            foreach (var t in res.Trace) Console.WriteLine("  " + t);
            Console.WriteLine("------------------------------------------------------------------------");
            Console.WriteLine("PAGINI EXTRASE:");
            foreach (var p in doc.Pages)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  [Pag.{0}{1}{2}] Role={3} ({4}) {5}x{6}",
                    p.PageIndex + 1,
                    p.SubPage == 1 ? "L" : p.SubPage == 2 ? "R" : "",
                    p.IsBackMatter ? " sp" : "",
                    p.Role, p.RoleReason, p.PageWidth, p.PageHeight));
                foreach (var l in p.Lines.Take(28))
                {
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "    y={0:0.00} h={1,4:0} {2} | {3}",
                        l.YRatio, l.Height, l.Centered ? "C" : " ", l.Text));
                }
            }
            return 0;
        }

        static int RunAnalyze(List<string> files, OcrMode ocr, OnlineLookup online, WinRtPdfOcrWorker worker, string reportPath, string jsonPath, string xlsxPath, string template)
        {
            var results = new List<DetectedMetadata>();
            var pageSnapshots = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var swAll = Stopwatch.StartNew();

            for (int i = 0; i < files.Count; i++)
            {
                string f = files[i];
                var doc = DocumentReader.Read(f, ocr, worker, 8, 2);
                var res = MetadataAnalyzer.Analyze(doc, online, template);
                results.Add(res);
                pageSnapshots[res.FilePath] = BuildPagePreviewLines(doc);

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "[{0}/{1}] {2} ({3}ms{4}) => T=\"{5}\" | A=\"{6}\" | Y={7} | P={8} -> {9}",
                    i + 1, files.Count, res.OverallConfidence.PadRight(6), res.ElapsedMs,
                    res.UsedOcr ? "+OCR" : "",
                    Trunc(res.Title, 44), Trunc(res.AuthorsText, 24),
                    res.Year.HasValue ? res.Year.Value.ToString() : "-",
                    res.PageCount > 0 ? res.PageCount.ToString() : "-",
                    Trunc(res.SuggestedFileName, 60)));
            }
            swAll.Stop();
            if (online != null) online.SaveCache();

            int hi = results.Count(r => r.OverallConfidence == "High");
            int med = results.Count(r => r.OverallConfidence == "Medium");
            int low = results.Count(r => r.OverallConfidence == "Low");
            int rev = results.Count(r => r.OverallConfidence == "NeedsReview");
            Console.WriteLine("------------------------------------------------------------------------");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "Total: {0} | High={1}, Medium={2}, Low={3}, NeedsReview={4} | OCR={5} | Durata={6:0.1}s",
                results.Count, hi, med, low, rev, results.Count(r => r.UsedOcr), swAll.Elapsed.TotalSeconds));

            if (!string.IsNullOrEmpty(jsonPath))
            {
                File.WriteAllText(jsonPath, JsonUtil.Serialize(results), new UTF8Encoding(false));
                Console.WriteLine("JSON: " + jsonPath);
            }
            if (!string.IsNullOrEmpty(xlsxPath))
            {
                XlsxExporter.Export(xlsxPath, results);
                Console.WriteLine("XLSX: " + xlsxPath);
            }
            if (!string.IsNullOrEmpty(reportPath))
            {
                WriteHtmlReport(reportPath, results, pageSnapshots, null);
                Console.WriteLine("HTML: " + reportPath);
            }
            return 0;
        }

        static List<string> BuildPagePreviewLines(DocumentExtract doc)
        {
            var list = new List<string>();
            foreach (var p in doc.Pages.Take(6))
            {
                list.Add("=== Pag." + (p.PageIndex + 1) + (p.SubPage == 1 ? "L" : p.SubPage == 2 ? "R" : "")
                    + (p.IsBackMatter ? " [spate]" : "") + " (" + p.Role + ") ===");
                foreach (var l in p.Lines.Take(16))
                    list.Add(string.Format(CultureInfo.InvariantCulture, "[y={0:0.00} h={1:0}{2}] {3}", l.YRatio, l.Height, l.Centered ? " C" : "", l.Text));
            }
            return list;
        }

        static int RunInitGt(List<string> files, string dst, OcrMode ocr, OnlineLookup online, WinRtPdfOcrWorker worker, string template)
        {
            var items = new List<Dictionary<string, object>>();
            foreach (var f in files)
            {
                var doc = DocumentReader.Read(f, ocr, worker, 8, 2);
                var res = MetadataAnalyzer.Analyze(doc, online, template);
                items.Add(new Dictionary<string, object>
                {
                    { "path", res.FilePath },
                    { "title", res.Title },
                    { "authors", res.Authors.ToArray() },
                    { "year", res.Year.HasValue ? (object)res.Year.Value : null },
                    { "pages", res.PageCount }
                });
            }
            var root = new Dictionary<string, object> { { "items", items.ToArray() } };
            File.WriteAllText(dst, JsonUtil.Serialize(root), new UTF8Encoding(false));
            Console.WriteLine("Scris " + items.Count + " intrari in " + dst);
            return 0;
        }

        static int RunEval(string gtPath, OcrMode ocr, OnlineLookup online, WinRtPdfOcrWorker worker, string reportPath, string xlsxPath, string template)
        {
            var root = JsonUtil.ParseObj(File.ReadAllText(gtPath, Encoding.UTF8));
            var items = JsonUtil.Objs(root, "items");
            if (items.Count == 0)
            {
                Console.Error.WriteLine("Nicio intrare in ground_truth.json");
                return 2;
            }

            int titleOk = 0, authorOk = 0, yearOk = 0, yearTot = 0, pagesOk = 0, pagesTot = 0, allOk = 0;
            var results = new List<DetectedMetadata>();
            var pageSnapshots = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var evalNotes = new List<string>();

            foreach (var it in items)
            {
                string path = JsonUtil.Str(it, "path");
                string expTitle = JsonUtil.Str(it, "title");
                var expAuthors = JsonUtil.Strs(it, "authors");
                int expYear = JsonUtil.Int(it, "year");
                int expPages = JsonUtil.Int(it, "pages");

                if (!File.Exists(path))
                {
                    Console.WriteLine("SKIP lipsa: " + path);
                    continue;
                }

                var doc = DocumentReader.Read(path, ocr, worker, 8, 2);
                var res = MetadataAnalyzer.Analyze(doc, online, template);
                results.Add(res);
                pageSnapshots[res.FilePath] = BuildPagePreviewLines(doc);

                bool tMatch = TitlesMatch(expTitle, res.Title);
                bool aMatch = AuthorsMatch(expAuthors, res.Authors);
                bool yMatch = expYear <= 0 || (res.Year.HasValue && Math.Abs(res.Year.Value - expYear) <= 1);
                bool pMatch = expPages <= 0 || res.PageCount == expPages;

                if (tMatch) titleOk++;
                if (aMatch) authorOk++;
                if (expYear > 0) { yearTot++; if (yMatch) yearOk++; }
                if (expPages > 0) { pagesTot++; if (pMatch) pagesOk++; }
                if (tMatch && aMatch && yMatch && pMatch) allOk++;

                string status = (tMatch && aMatch && yMatch && pMatch) ? "PASS" : "FAIL";
                string note = status + " " + Path.GetFileName(path)
                    + (!tMatch ? " [T: asteptat=\"" + expTitle + "\" vs obtinut=\"" + res.Title + "\"]" : "")
                    + (!aMatch ? " [A: asteptat=\"" + string.Join(", ", expAuthors) + "\" vs obtinut=\"" + res.AuthorsText + "\"]" : "")
                    + (!yMatch ? " [An: asteptat=" + expYear + " vs obtinut=" + res.Year + "]" : "")
                    + (!pMatch ? " [Pag: asteptat=" + expPages + " vs obtinut=" + res.PageCount + "]" : "");
                evalNotes.Add(note);
                Console.WriteLine(note);
            }

            int n = results.Count;
            Console.WriteLine("------------------------------------------------------------------------");
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "EVAL ({0} documente): ToateOK={1}/{0} | Titlu={2}/{0} | Autor={3}/{0} | An={4}/{5} | Pagini={6}/{7}",
                n, allOk, titleOk, authorOk, yearOk, yearTot, pagesOk, pagesTot));

            if (!string.IsNullOrEmpty(xlsxPath))
            {
                XlsxExporter.Export(xlsxPath, results);
                Console.WriteLine("XLSX: " + xlsxPath);
            }
            if (!string.IsNullOrEmpty(reportPath))
            {
                WriteHtmlReport(reportPath, results, pageSnapshots, evalNotes);
                Console.WriteLine("HTML: " + reportPath);
            }
            return allOk == n ? 0 : 1;
        }

        static bool TitlesMatch(string expected, string actual)
        {
            var w1 = TextUtil.ContentWords(expected).Distinct().ToList();
            var w2 = new HashSet<string>(TextUtil.ContentWords(actual), StringComparer.Ordinal);
            if (w1.Count == 0) return w2.Count == 0;
            int inter = w1.Count(w => w2.Contains(w));
            double recall = (double)inter / w1.Count;
            return recall >= 0.80;
        }

        static bool AuthorsMatch(List<string> expected, List<string> actual)
        {
            if (expected.Count == 0) return actual.Count == 0;
            if (actual.Count == 0) return false;
            var actualWords = new HashSet<string>(TextUtil.ContentWords(string.Join(" ", actual)), StringComparer.Ordinal);
            foreach (var a in expected)
            {
                var aw = TextUtil.ContentWords(a);
                if (aw.Count == 0) continue;
                string surname = aw[aw.Count - 1];
                if (!actualWords.Contains(surname)) return false;
            }
            return true;
        }

        static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        static void WriteHtmlReport(string path, List<DetectedMetadata> results, Dictionary<string, List<string>> pages, List<string> evalNotes)
        {
            int hi = results.Count(r => r.OverallConfidence == "High");
            int med = results.Count(r => r.OverallConfidence == "Medium");
            int low = results.Count(r => r.OverallConfidence == "Low");
            int rev = results.Count(r => r.OverallConfidence == "NeedsReview");
            int ocrCnt = results.Count(r => r.UsedOcr);
            double avgMs = results.Count > 0 ? results.Average(r => (double)r.ElapsedMs) : 0;

            var rows = new List<object>();
            foreach (var r in results)
            {
                List<string> pg;
                if (!pages.TryGetValue(r.FilePath, out pg)) pg = new List<string>();
                rows.Add(new
                {
                    file = r.FileName,
                    path = r.FilePath,
                    title = r.Title,
                    titleConf = r.TitleConfidence,
                    titleSrc = r.TitleSource,
                    authors = r.AuthorsText,
                    authorConf = r.AuthorConfidence,
                    authorSrc = r.AuthorSource,
                    year = r.Year.HasValue ? r.Year.Value.ToString() : "",
                    yearConf = r.YearConfidence,
                    yearSrc = r.YearSource,
                    pages = r.PageCount,
                    pagesConf = r.PageCountConfidence,
                    pagesSrc = r.PageCountSource,
                    conf = r.OverallConfidence,
                    suggested = r.SuggestedFileName,
                    ocr = r.UsedOcr,
                    online = r.UsedOnline,
                    ms = r.ElapsedMs,
                    isbn = r.Isbn,
                    doi = r.Doi,
                    issn = r.Issn,
                    publisher = r.Publisher,
                    city = r.City,
                    translators = r.TranslatorsText,
                    editors = r.EditorsText,
                    edition = r.Edition,
                    volume = r.Volume,
                    series = r.Series,
                    origYear = r.OriginalYear.HasValue ? r.OriginalYear.Value.ToString() : "",
                    lang = r.Language,
                    docType = r.DocumentType,
                    cdu = r.Cdu,
                    subjects = r.SubjectsText,
                    sizeMb = r.FileSizeMB,
                    fileDate = r.FileDate,
                    trace = r.Trace,
                    preview = pg
                });
            }

            string dataJson = JsonUtil.Serialize(new { rows = rows, eval = evalNotes ?? new List<string>() });
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang=\"ro\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>MetadataDetector - Raport Analiză</title><style>");
            sb.AppendLine(":root{--bg:#0b1020;--sf:#12192e;--sf2:#1a2340;--bd:#283558;--tx:#e7ecf7;--mt:#8b99b8;--ac:#22d3ee;--ok:#22c55e;--wn:#f59e0b;--bdg:#ef4444}");
            sb.AppendLine("*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--tx);font:13.5px/1.45 'Segoe UI',sans-serif;padding:20px}");
            sb.AppendLine("h1{margin:0 0 6px;font-size:21px}.sub{color:var(--mt);margin-bottom:16px}");
            sb.AppendLine(".kpis{display:flex;gap:10px;flex-wrap:wrap;margin-bottom:16px}.kpi{background:var(--sf);border:1px solid var(--bd);border-radius:10px;padding:10px 14px;min-width:120px}");
            sb.AppendLine(".kpi b{display:block;font-size:20px}.kpi span{color:var(--mt);font-size:12px}");
            sb.AppendLine(".bar{display:flex;gap:8px;flex-wrap:wrap;margin-bottom:12px;align-items:center}");
            sb.AppendLine("input,button{background:var(--sf2);border:1px solid var(--bd);color:var(--tx);border-radius:8px;padding:7px 11px;font:inherit}");
            sb.AppendLine("button{cursor:pointer}button.on{border-color:var(--ac);background:rgba(34,211,238,.14)}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;background:var(--sf);border:1px solid var(--bd);border-radius:10px;overflow:hidden}");
            sb.AppendLine("th,td{padding:9px 10px;border-bottom:1px solid var(--bd);text-align:left;vertical-align:top}");
            sb.AppendLine("th{background:var(--sf2);font-size:12px;color:var(--mt);text-transform:uppercase}");
            sb.AppendLine("tr.row:hover{background:var(--sf2);cursor:pointer}");
            sb.AppendLine(".pill{display:inline-block;padding:2px 8px;border-radius:99px;font-size:11px;font-weight:600}");
            sb.AppendLine(".High{background:rgba(34,197,94,.18);color:var(--ok)}.Medium{background:rgba(34,211,238,.16);color:var(--ac)}");
            sb.AppendLine(".Low,.NeedsReview{background:rgba(245,158,11,.18);color:var(--wn)}");
            sb.AppendLine(".meta{color:var(--mt);font-size:11.5px;margin-top:2px}");
            sb.AppendLine("#drawer{position:fixed;right:16px;top:16px;bottom:16px;width:540px;max-width:94vw;background:var(--sf);border:1px solid var(--bd);border-radius:12px;padding:16px;overflow:auto;display:none;box-shadow:0 12px 40px rgba(0,0,0,.6);z-index:50}");
            sb.AppendLine("pre{background:var(--bg);border:1px solid var(--bd);border-radius:8px;padding:10px;white-space:pre-wrap;font:12px Consolas,monospace;color:#cdd6ec;max-height:300px;overflow:auto}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h1>MetadataDetector — Raport de testare</h1>");
            sb.AppendLine("<div class=\"sub\">Identificare Titlu, Autor, An, Număr de pagini + Denumire propusă</div>");
            sb.AppendLine("<div class=\"kpis\">");
            sb.AppendLine("<div class=\"kpi\"><b>" + results.Count + "</b><span>Documente</span></div>");
            sb.AppendLine("<div class=\"kpi\"><b style=\"color:var(--ok)\">" + hi + "</b><span>High</span></div>");
            sb.AppendLine("<div class=\"kpi\"><b style=\"color:var(--ac)\">" + med + "</b><span>Medium</span></div>");
            sb.AppendLine("<div class=\"kpi\"><b style=\"color:var(--wn)\">" + (low + rev) + "</b><span>Low / Review</span></div>");
            sb.AppendLine("<div class=\"kpi\"><b>" + ocrCnt + "</b><span>Cu OCR</span></div>");
            sb.AppendLine("<div class=\"kpi\"><b>" + avgMs.ToString("0", CultureInfo.InvariantCulture) + " ms</b><span>Medie / fișier</span></div>");
            sb.AppendLine("</div>");
            sb.AppendLine("<div class=\"bar\"><input id=\"q\" placeholder=\"Caută fișier, titlu, autor...\" style=\"min-width:260px\">");
            sb.AppendLine("<button class=\"on\" onclick=\"setF('',this)\">Toate</button>");
            sb.AppendLine("<button onclick=\"setF('High',this)\">High</button>");
            sb.AppendLine("<button onclick=\"setF('Medium',this)\">Medium</button>");
            sb.AppendLine("<button onclick=\"setF('Low',this)\">Low / Review</button></div>");
            sb.AppendLine("<table><thead><tr><th>Fișier original</th><th>Autor</th><th>Titlu</th><th>An</th><th>Pag.</th><th>Editură / Oraș</th><th>Meta extra</th><th>Nume propus</th><th>Status</th></tr></thead><tbody id=\"tb\"></tbody></table>");
            sb.AppendLine("<div id=\"drawer\"></div>");
            sb.AppendLine("<script>var D=" + dataJson + ";var fl='';");
            sb.AppendLine("function esc(s){return String(s||'').replace(/[&<>\"']/g,function(c){return{'&':'&amp;','<':'&lt;','>':'&gt;','\"':'&quot;',\"'\":'&#39;'}[c]})}");
            sb.AppendLine("function setF(v,b){fl=v;document.querySelectorAll('.bar button').forEach(function(x){x.classList.remove('on')});b.classList.add('on');draw()}");
            sb.AppendLine("function openRow(i){var r=D.rows[i],d=document.getElementById('drawer');d.style.display='block';");
            sb.AppendLine("d.innerHTML='<div style=\"display:flex;justify-content:space-between;align-items:center\"><b style=\"font-size:16px\">'+esc(r.file)+'</b><button onclick=\"document.getElementById(\\'drawer\\').style.display=\\'none\\'\">Închide</button></div>'+");
            sb.AppendLine("'<p><b>Nume propus:</b> '+esc(r.suggested)+'</p><p><b>Autor:</b> '+esc(r.authors||'-')+' <span class=\"meta\">('+r.authorConf+'% '+esc(r.authorSrc)+')</span><br><b>Titlu:</b> '+esc(r.title)+' <span class=\"meta\">('+r.titleConf+'% '+esc(r.titleSrc)+')</span><br><b>An:</b> '+esc(r.year||'-')+(r.origYear?' (orig. '+esc(r.origYear)+')':'')+' <span class=\"meta\">('+r.yearConf+'% '+esc(r.yearSrc)+')</span> · <b>Pagini:</b> '+r.pages+' <span class=\"meta\">('+esc(r.pagesSrc)+')</span><br><b>Editură:</b> '+esc(r.publisher||'-')+(r.city?' ('+esc(r.city)+')':'')+' · <b>Limbă:</b> '+esc(r.lang||'-')+' · <b>Tip:</b> '+esc(r.docType)+'<br><b>Traducător:</b> '+esc(r.translators||'-')+' · <b>Coord.:</b> '+esc(r.editors||'-')+'<br><b>Ediție/Vol/Serie:</b> '+esc([r.edition,r.volume,r.series].filter(Boolean).join(' · ')||'-')+'<br><b>ISBN:</b> '+esc(r.isbn||'-')+' · <b>DOI:</b> '+esc(r.doi||'-')+' · <b>ISSN:</b> '+esc(r.issn||'-')+'<br><b>CDU/Subiecte:</b> '+esc([r.cdu,r.subjects].filter(Boolean).join(' | ')||'-')+'</p>'+");
            sb.AppendLine("'<b>Trace decizie:</b><pre>'+esc((r.trace||[]).join('\\n'))+'</pre><b>Linii extrase din paginile cheie:</b><pre>'+esc((r.preview||[]).join('\\n'))+'</pre>';}");
            sb.AppendLine("function draw(){var q=(document.getElementById('q').value||'').toLowerCase(),h='';");
            sb.AppendLine("D.rows.forEach(function(r,i){if(fl&&(fl==='Low'?(r.conf!=='Low'&&r.conf!=='NeedsReview'):r.conf!==fl))return;");
            sb.AppendLine("if(q&&(r.file+' '+r.title+' '+r.authors+' '+r.publisher+' '+r.translators+' '+r.suggested).toLowerCase().indexOf(q)<0)return;");
            sb.AppendLine("var extra=[r.lang,r.docType,r.translators?('trad. '+r.translators):''].filter(Boolean).join(' · ');");
            sb.AppendLine("h+='<tr class=\"row\" onclick=\"openRow('+i+')\"><td>'+esc(r.file)+'<div class=\"meta\">'+r.ms+'ms · '+r.sizeMb+'MB'+(r.ocr?' · OCR':'')+(r.online?' · Online':'')+'</div></td>'+");
            sb.AppendLine("'<td>'+esc(r.authors||'-')+'<div class=\"meta\">'+esc(r.authorSrc)+'</div></td>'+");
            sb.AppendLine("'<td>'+esc(r.title)+'<div class=\"meta\">'+esc(r.titleSrc)+'</div></td>'+");
            sb.AppendLine("'<td>'+esc(r.year||'-')+(r.origYear?'<div class=\"meta\">orig '+esc(r.origYear)+'</div>':'')+'</td><td>'+r.pages+'</td>'+");
            sb.AppendLine("'<td>'+esc(r.publisher||'-')+(r.city?'<div class=\"meta\">'+esc(r.city)+'</div>':'')+'</td>'+");
            sb.AppendLine("'<td>'+esc(extra)+'<div class=\"meta\">'+esc(r.isbn||r.doi||'')+'</div></td>'+");
            sb.AppendLine("'<td><b>'+esc(r.suggested)+'</b></td>'+");
            sb.AppendLine("'<td><span class=\"pill '+r.conf+'\">'+r.conf+'</span></td></tr>';});document.getElementById('tb').innerHTML=h;}");
            sb.AppendLine("document.getElementById('q').addEventListener('input',draw);draw();");
            sb.AppendLine("</script></body></html>");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
