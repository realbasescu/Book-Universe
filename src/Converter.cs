using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    public enum ConvertEngine { BuiltIn, Calibre, DjVuLibre }

    /// <summary>Un format în care se poate converti un fișier și cine face conversia.</summary>
    public class ConvertOption
    {
        public string Ext;
        public string Label;
        public ConvertEngine Engine;
        public bool Available;      // programul care face conversia e pe calculator
        public string Hint;         // ce să aștepte utilizatorul de la rezultat
        public override string ToString() { return Label; }
    }

    /// <summary>
    /// Convertorul dintre formatele de cărți. Motoarele:
    ///  • Calibre (ebook-convert.exe), dacă e instalat: aproape orice între EPUB, AZW3, MOBI, PDF, DOCX, FB2, TXT, RTF;
    ///  • DjVuLibre (ddjvu.exe), dacă e instalat: DJVU → PDF, cu paginile ca imagini;
    ///  • conversii integrate, fără nimic instalat: EPUB/FB2 → TXT, FB2/TXT → EPUB.
    /// Calibre se poate instala din aplicație (winget).
    /// </summary>
    public static class Converter
    {
        public static string CalibreOverride = "";   // calea aleasă de utilizator (de ex. Calibre portabil)

        public const string CalibrePage = "https://calibre-ebook.com/download_windows";
        public const string DjVuLibrePage = "https://djvu.sourceforge.net/djvulibre-windows.html";

        static readonly string[] Outputs = { "epub", "azw3", "mobi", "pdf", "docx", "fb2", "txt", "rtf" };
        static readonly string[] CalibreInputs = { "epub", "mobi", "azw", "azw3", "azw4", "prc", "pdb", "fb2", "pdf", "txt", "txtz", "docx", "odt", "rtf",
                                                   "html", "htm", "xhtml", "htmlz", "lit", "lrf", "chm", "cbz", "cbr", "cb7", "djvu", "snb", "tcr", "pml", "rb" };

        static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            { "epub", "cititoare de e-book, telefoane, Apple Books" },
            { "azw3", "Kindle (modelele noi)" },
            { "mobi", "Kindle (și modelele vechi)" },
            { "pdf", "pagini fixe, bun de printat" },
            { "docx", "Word, editabil" },
            { "fb2", "FictionBook, cititoare de e-book" },
            { "txt", "doar textul" },
            { "rtf", "text cu formatare simplă" },
        };

        public static string ExtOf(string path)
        {
            return (Path.GetExtension(path) ?? "").TrimStart('.').ToLowerInvariant();
        }

        static bool BuiltIn(string from, string to)
        {
            return (from == "epub" && to == "txt") || (from == "fb2" && to == "txt") || (from == "fb2" && to == "epub") || (from == "txt" && to == "epub");
        }

        /// <summary>Fișierul e de un tip pe care convertorul îl poate citi (cu sau fără Calibre).</summary>
        public static bool CanRead(string path)
        {
            string ext = ExtOf(path);
            return CalibreInputs.Contains(ext);
        }

        /// <summary>Formatele în care se poate converti fișierul, cu motorul ales pentru fiecare.</summary>
        public static List<ConvertOption> OptionsFor(string path)
        {
            string ext = ExtOf(path);
            bool calibre = FindCalibre() != null;
            var list = new List<ConvertOption>();
            if (!CalibreInputs.Contains(ext)) return list;
            foreach (var to in Outputs)
            {
                if (to == ext || (ext == "azw" && to == "azw3")) continue;
                var o = new ConvertOption { Ext = to, Label = to.ToUpperInvariant() + "  —  " + Descriptions[to] };
                if (ext == "djvu")
                {
                    if (to == "pdf") { o.Engine = ConvertEngine.DjVuLibre; o.Available = FindDdjvu() != null; o.Hint = "Paginile trec în PDF ca imagini, exact ca în original."; }
                    else if (to == "txt" || to == "epub") { o.Engine = ConvertEngine.Calibre; o.Available = calibre; o.Hint = "Se ia doar stratul de text al DJVU-ului; o carte scanată fără text recunoscut (OCR) dă un fișier gol."; }
                    else continue;
                }
                else if (BuiltIn(ext, to) && !calibre) { o.Engine = ConvertEngine.BuiltIn; o.Available = true; }
                else { o.Engine = ConvertEngine.Calibre; o.Available = calibre; }

                if (o.Hint == null && ext == "pdf" && to != "pdf")
                    o.Hint = "Din PDF, textul se reașază pe ecran, dar așezarea (coloane, note, antete) poate avea scăpări; un PDF scanat (doar imagini) nu are text de convertit.";
                if (o.Hint == null && o.Engine == ConvertEngine.BuiltIn)
                    o.Hint = to == "txt" ? "Conversie integrată: se păstrează doar textul, pe paragrafe." : "Conversie integrată: capitole, paragrafe, imagini și note. Cu Calibre instalat, rezultatul e și mai fidel.";
                list.Add(o);
            }
            // întâi cele care merg acum
            return list.OrderBy(x => x.Available ? 0 : 1).ThenBy(x => Array.IndexOf(Outputs, x.Ext)).ToList();
        }

        public static string EngineName(ConvertEngine e)
        {
            return e == ConvertEngine.Calibre ? "Calibre" : e == ConvertEngine.DjVuLibre ? "DjVuLibre" : "convertorul integrat";
        }

        // ================================================================ găsirea programelor
        static IEnumerable<string> PathDirs()
        {
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if (d.Trim().Length > 0) yield return d.Trim().Trim('"');
        }

        static string FirstExisting(IEnumerable<string> candidates)
        {
            foreach (var c in candidates)
            {
                try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c; }
                catch { }
            }
            return null;
        }

        static IEnumerable<string> ProgramRoots()
        {
            foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string r = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(r)) yield return r;
            }
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        }

        static string SafeCombine(string a, string b)
        {
            try { return Path.Combine(a, b); } catch { return null; }
        }

        public static string FindCalibre()
        {
            var c = new List<string>();
            if (!string.IsNullOrEmpty(CalibreOverride))
            {
                c.Add(CalibreOverride);
                c.Add(SafeCombine(CalibreOverride, "ebook-convert.exe"));
                c.Add(SafeCombine(CalibreOverride, Path.Combine("Calibre", "ebook-convert.exe")));   // folderul „Calibre Portable”
            }
            foreach (var r in ProgramRoots()) c.Add(SafeCombine(r, Path.Combine("Calibre2", "ebook-convert.exe")));
            foreach (var d in PathDirs()) c.Add(SafeCombine(d, "ebook-convert.exe"));
            return FirstExisting(c.Where(x => x != null && x.EndsWith("ebook-convert.exe", StringComparison.OrdinalIgnoreCase)));
        }

        public static string FindDdjvu()
        {
            var c = new List<string>();
            foreach (var r in ProgramRoots()) c.Add(SafeCombine(r, Path.Combine("DjVuLibre", "ddjvu.exe")));
            foreach (var d in PathDirs()) c.Add(SafeCombine(d, "ddjvu.exe"));
            return FirstExisting(c);
        }

        static string FindWinget()
        {
            var c = new List<string>();
            c.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe"));
            foreach (var d in PathDirs()) c.Add(SafeCombine(d, "winget.exe"));
            return FirstExisting(c);
        }

        public static bool CanInstallCalibre { get { return FindWinget() != null; } }

        // ================================================================ conversia
        /// <summary>Convertește fișierul; rândul din Descărcări (item) arată progresul. Fișierul nou ajunge lângă original.</summary>
        public static async Task Run(DownloadItem item, string input, ConvertOption opt, CancellationToken ct)
        {
            string work = Path.Combine(Path.GetTempPath(), "BookDownloader-convert", item.Key);
            try
            {
                Directory.CreateDirectory(work);
                string tmpOut = Path.Combine(work, "carte." + opt.Ext);
                item.State = DownloadState.Downloading;
                item.Percent = -1;
                item.Detail = "Se convertește în " + opt.Ext.ToUpperInvariant() + " cu " + EngineName(opt.Engine) + "…";
                item.Log("Conversie: " + Path.GetFileName(input) + " → " + opt.Ext.ToUpperInvariant() + " (" + EngineName(opt.Engine) + ")");
                item.Notify();

                switch (opt.Engine)
                {
                    case ConvertEngine.Calibre: await RunCalibre(item, input, tmpOut, ct).ConfigureAwait(false); break;
                    case ConvertEngine.DjVuLibre: await RunDdjvu(item, input, tmpOut, ct).ConfigureAwait(false); break;
                    default: await Task.Run(() => RunBuiltIn(item, input, tmpOut, opt.Ext), ct).ConfigureAwait(false); break;
                }
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0) throw new Exception("convertorul nu a produs niciun fișier");

                string target = FileNames.Unique(Path.GetDirectoryName(input), Path.GetFileNameWithoutExtension(input) + "." + opt.Ext);
                File.Move(tmpOut, target);
                item.FilePath = target;
                item.Name = Path.GetFileName(target);
                item.Percent = 100;
                item.State = DownloadState.Done;
                item.Log("Salvat: " + target);
            }
            catch (OperationCanceledException)
            {
                item.State = DownloadState.Canceled;
                item.Log("Anulat.");
            }
            catch (Exception ex)
            {
                item.State = ct.IsCancellationRequested ? DownloadState.Canceled : DownloadState.Failed;
                item.Detail = Http.Inner(ex).Message;
                item.Log("Eșuat: " + item.Detail);
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
            item.Notify();
        }

        static readonly Regex PercentLine = new Regex(@"^\s*(\d{1,3})%\s*(.*)$");

        static async Task RunCalibre(DownloadItem item, string input, string output, CancellationToken ct)
        {
            string exe = FindCalibre();
            if (exe == null) throw new Exception("Calibre nu este instalat");
            var last = new List<string>();
            int code = await RunProcess(exe, Quote(input) + " " + Quote(output), line =>
            {
                var m = PercentLine.Match(line);
                if (m.Success)
                {
                    item.Percent = Math.Min(99, int.Parse(m.Groups[1].Value));
                    item.Notify();
                }
                item.Log(line);
                lock (last) { last.Add(line); if (last.Count > 12) last.RemoveAt(0); }
            }, ct).ConfigureAwait(false);
            if (code != 0)
            {
                string why;
                lock (last) why = last.LastOrDefault(l => l.Trim().Length > 0) ?? "";
                throw new Exception("Calibre a eșuat (cod " + code + ")" + (why.Length > 0 ? ": " + Shorten(why.Trim(), 180) : ""));
            }
        }

        static async Task RunDdjvu(DownloadItem item, string input, string output, CancellationToken ct)
        {
            string exe = FindDdjvu();
            if (exe == null) throw new Exception("DjVuLibre nu este instalat");
            // numărul de pagini (djvused vine cu DjVuLibre), ca bara să aibă procent
            int pages = 0;
            string djvused = Path.Combine(Path.GetDirectoryName(exe), "djvused.exe");
            if (File.Exists(djvused))
            {
                var outp = new StringBuilder();
                try
                {
                    await RunProcess(djvused, "-e n " + Quote(input), l => { lock (outp) outp.AppendLine(l); }, ct).ConfigureAwait(false);
                    int.TryParse(outp.ToString().Trim(), out pages);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            var pageRx = new Regex(@"page\s+(\d+)", RegexOptions.IgnoreCase);
            var last = new List<string>();
            int code = await RunProcess(exe, "-format=pdf -quality=85 -verbose " + Quote(input) + " " + Quote(output), line =>
            {
                var m = pageRx.Match(line);
                int p;
                if (m.Success && pages > 0 && int.TryParse(m.Groups[1].Value, out p))
                {
                    item.Percent = Math.Min(99, p * 100.0 / pages);
                    item.Notify();
                }
                lock (last) { last.Add(line); if (last.Count > 8) last.RemoveAt(0); }
            }, ct).ConfigureAwait(false);
            if (code != 0)
            {
                string why;
                lock (last) why = last.LastOrDefault(l => l.Trim().Length > 0) ?? "";
                throw new Exception("DjVuLibre a eșuat (cod " + code + ")" + (why.Length > 0 ? ": " + Shorten(why.Trim(), 180) : ""));
            }
        }

        /// <summary>Instalează Calibre cu winget (Windows cere permisiunea de administrator).</summary>
        public static async Task InstallCalibre(DownloadItem item, CancellationToken ct)
        {
            string winget = FindWinget();
            if (winget == null) throw new Exception("winget (App Installer) lipsește din Windows");
            item.State = DownloadState.Downloading;
            item.Percent = -1;
            item.Detail = "Se instalează Calibre (winget)… confirmă în fereastra Windows, dacă apare";
            item.Notify();
            var sizeRx = new Regex(@"([\d.,]+)\s*(KB|MB|GB)\s*/\s*([\d.,]+)\s*(KB|MB|GB)", RegexOptions.IgnoreCase);
            var pctRx = new Regex(@"(\d{1,3})\s*%");
            var last = new List<string>();
            int code = await RunProcess(winget,
                "install --id calibre.calibre --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                line =>
                {
                    string l = line.Trim();
                    if (l.Length == 0) return;
                    var m = sizeRx.Match(l);
                    if (m.Success)
                    {
                        double a = DownloadItem.ParseSize(m.Groups[1].Value + " " + m.Groups[2].Value), b = DownloadItem.ParseSize(m.Groups[3].Value + " " + m.Groups[4].Value);
                        if (a > 0 && b > 0) { item.Percent = Math.Min(95, a * 95 / b); item.Detail = "Se descarcă Calibre…"; item.Notify(); }
                        return;
                    }
                    var p = pctRx.Match(l);
                    if (p.Success && !Regex.IsMatch(l, "[A-Za-z]{4,}")) { item.Percent = Math.Min(95, int.Parse(p.Groups[1].Value) * 0.95); item.Notify(); return; }
                    if (Regex.IsMatch(l, "^[\\s\\-\\\\|/█▒]+$")) return;   // animația din consolă
                    if (Regex.IsMatch(l, "install", RegexOptions.IgnoreCase) && item.Percent >= 0) { item.Detail = "Se instalează Calibre…"; item.Percent = 97; item.Notify(); }
                    item.Log(l);
                    lock (last) { last.Add(l); if (last.Count > 6) last.RemoveAt(0); }
                }, ct).ConfigureAwait(false);
            if (FindCalibre() != null)
            {
                item.Log("Calibre e instalat: " + FindCalibre());
                return;
            }
            string why;
            lock (last) why = last.LastOrDefault() ?? "";
            throw new Exception(code == 0 ? "Calibre pare instalat, dar nu găsesc ebook-convert.exe"
                : "instalarea a eșuat (cod 0x" + code.ToString("X8") + ")" + (why.Length > 0 ? ": " + Shorten(why, 160) : ""));
        }

        static string Shorten(string s, int max) { return s.Length <= max ? s : s.Substring(0, max) + "…"; }

        static string Quote(string arg)
        {
            // regulile Windows: ghilimelele din interior se dublează cu backslash, iar backslash-urile de la capăt se dublează
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char ch in arg)
            {
                if (ch == '\\') { slashes++; continue; }
                if (ch == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes); slashes = 0; sb.Append(ch);
            }
            sb.Append('\\', slashes * 2);
            return sb.Append('"').ToString();
        }

        static async Task<int> RunProcess(string exe, string args, Action<string> onLine, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            var tcs = new TaskCompletionSource<int>();
            using (var p = new Process { StartInfo = psi, EnableRaisingEvents = true })
            {
                DataReceivedEventHandler h = (s, e) => { if (e.Data != null) { try { onLine(e.Data); } catch { } } };
                p.OutputDataReceived += h;
                p.ErrorDataReceived += h;
                p.Exited += (s, e) => { try { p.WaitForExit(); tcs.TrySetResult(p.ExitCode); } catch (Exception ex) { tcs.TrySetException(ex); } };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                using (ct.Register(() => { KillTree(p); tcs.TrySetCanceled(); }))
                    return await tcs.Task.ConfigureAwait(false);
            }
        }

        static void KillTree(Process p)
        {
            try
            {
                if (p.HasExited) return;
                using (var k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true }))
                    k.WaitForExit(5000);
            }
            catch { try { p.Kill(); } catch { } }
        }

        // ================================================================ conversiile integrate
        static void RunBuiltIn(DownloadItem item, string input, string output, string to)
        {
            string from = ExtOf(input);
            item.Percent = 10; item.Notify();
            if (from == "epub" && to == "txt") File.WriteAllText(output, EpubToText(input), new UTF8Encoding(true));
            else if (from == "fb2" && to == "txt") File.WriteAllText(output, Fb2ToText(LoadXml(input)), new UTF8Encoding(true));
            else if (from == "fb2" && to == "epub") Epub.Write(Fb2ToBook(LoadXml(input), input), output);
            else if (from == "txt" && to == "epub") Epub.Write(TextToBook(input), output);
            else throw new Exception("conversia " + from.ToUpperInvariant() + " → " + to.ToUpperInvariant() + " cere Calibre");
            item.Percent = 100; item.Notify();
        }

        static XDocument LoadXml(string path)
        {
            using (var fs = File.OpenRead(path))
                return XDocument.Load(fs);
        }

        // ---------------------------------------------------------------- EPUB → TXT
        static string ZipPath(string baseDir, string href)
        {
            href = Uri.UnescapeDataString(href.Split('#')[0]);
            var parts = new List<string>();
            foreach (var p in (baseDir + href).Split('/'))
            {
                if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (p != "." && p.Length > 0) parts.Add(p);
            }
            return string.Join("/", parts);
        }

        static ZipArchiveEntry Entry(ZipArchive zip, string path)
        {
            return zip.GetEntry(path) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, path, StringComparison.OrdinalIgnoreCase));
        }

        static string ReadEntry(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var r = new StreamReader(s, Encoding.UTF8, true))
                return r.ReadToEnd();
        }

        static string EpubToText(string path)
        {
            using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
            {
                var container = Entry(zip, "META-INF/container.xml");
                if (container == null) throw new Exception("EPUB invalid (lipsește META-INF/container.xml)");
                var cdoc = XDocument.Parse(ReadEntry(container));
                var root = cdoc.Descendants().FirstOrDefault(x => x.Name.LocalName == "rootfile");
                string opfPath = root != null ? (string)root.Attribute("full-path") : null;
                var opfEntry = opfPath != null ? Entry(zip, opfPath) : null;
                if (opfEntry == null) throw new Exception("EPUB invalid (lipsește fișierul OPF)");
                string baseDir = opfPath.Contains("/") ? opfPath.Substring(0, opfPath.LastIndexOf('/') + 1) : "";
                var opf = XDocument.Parse(ReadEntry(opfEntry));
                var manifest = opf.Descendants().Where(x => x.Name.LocalName == "item")
                    .Where(x => x.Attribute("id") != null && x.Attribute("href") != null)
                    .GroupBy(x => (string)x.Attribute("id")).ToDictionary(g => g.Key, g => (string)g.First().Attribute("href"));
                var spine = opf.Descendants().Where(x => x.Name.LocalName == "itemref").Select(x => (string)x.Attribute("idref"))
                    .Where(id => id != null && manifest.ContainsKey(id)).Select(id => manifest[id]).ToList();

                var sb = new StringBuilder();
                var title = opf.Descendants().FirstOrDefault(x => x.Name.LocalName == "title");
                var creator = opf.Descendants().FirstOrDefault(x => x.Name.LocalName == "creator");
                if (title != null) sb.AppendLine(title.Value.Trim());
                if (creator != null) sb.AppendLine(creator.Value.Trim());
                if (sb.Length > 0) sb.AppendLine().AppendLine();
                foreach (var href in spine)
                {
                    var e = Entry(zip, ZipPath(baseDir, href));
                    if (e == null) continue;
                    string t = HtmlToText(ReadEntry(e));
                    if (t.Length == 0) continue;
                    sb.AppendLine(t).AppendLine().AppendLine();
                }
                return sb.ToString().TrimEnd() + Environment.NewLine;
            }
        }

        static readonly Regex Blocks = new Regex(@"</?(p|div|h[1-6]|li|tr|blockquote|section|article|pre|table|ul|ol|dd|dt|hr|figure|aside)\b[^>]*>", RegexOptions.IgnoreCase);

        static string HtmlToText(string html)
        {
            html = Regex.Replace(html, @"<(head|script|style)\b.*?</\1\s*>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<!--.*?-->", " ", RegexOptions.Singleline);
            html = Regex.Replace(html, @"\s+", " ");
            html = Regex.Replace(html, @"<br\b[^>]*>", "\n", RegexOptions.IgnoreCase);
            html = Blocks.Replace(html, "\n\n");
            html = Regex.Replace(html, "<[^>]+>", "");
            html = WebUtility.HtmlDecode(html);
            var lines = html.Split('\n').Select(l => Regex.Replace(l, @"[ \t ]+", " ").Trim());
            string t = string.Join("\n", lines);
            t = Regex.Replace(t, @"\n{3,}", "\n\n").Trim();
            return t.Replace("\n", Environment.NewLine);
        }

        // ---------------------------------------------------------------- FB2
        static IEnumerable<XElement> Kids(XElement e, string name) { return e.Elements().Where(x => x.Name.LocalName == name); }
        static XElement Kid(XElement e, string name) { return e == null ? null : e.Elements().FirstOrDefault(x => x.Name.LocalName == name); }
        static XElement Walk(XElement e, params string[] names) { foreach (var n in names) e = Kid(e, n); return e; }

        static string Href(XElement e)
        {
            var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == "href");
            return a != null ? a.Value : null;
        }

        static string Fb2ToText(XDocument doc)
        {
            var sb = new StringBuilder();
            var fb = doc.Root;
            var ti = Walk(fb, "description", "title-info");
            var bt = Kid(ti, "book-title");
            if (bt != null) sb.AppendLine(bt.Value.Trim()).AppendLine();
            foreach (var body in Kids(fb, "body")) { TextOf(body, sb); sb.AppendLine(); }
            return Regex.Replace(sb.ToString(), @"(\r?\n){3,}", Environment.NewLine + Environment.NewLine).Trim() + Environment.NewLine;
        }

        static void TextOf(XElement e, StringBuilder sb)
        {
            foreach (var c in e.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "p": case "v": case "subtitle": case "text-author": case "date":
                        sb.AppendLine(Regex.Replace(c.Value, @"\s+", " ").Trim()); if (c.Name.LocalName != "v") sb.AppendLine(); break;
                    case "empty-line": sb.AppendLine(); break;
                    case "title": TextOf(c, sb); sb.AppendLine(); break;
                    case "binary": case "image": break;
                    case "table":
                        foreach (var tr in c.Elements()) sb.AppendLine(string.Join("\t", tr.Elements().Select(td => Regex.Replace(td.Value, @"\s+", " ").Trim())));
                        sb.AppendLine(); break;
                    case "stanza": TextOf(c, sb); sb.AppendLine(); break;
                    default: TextOf(c, sb); break;
                }
            }
        }

        static string Esc(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        static string SafeId(string id)
        {
            string s = Regex.Replace(id ?? "", @"[^A-Za-z0-9._-]", "_");
            return s.Length == 0 || !char.IsLetter(s[0]) ? "x" + s : s;
        }

        class Fb2Context
        {
            public Dictionary<string, string> Images = new Dictionary<string, string>();   // id FB2 → fișier
            public HashSet<string> NoteIds = new HashSet<string>();
            public string NotesFile = "notes.xhtml";
        }

        static EpubBook Fb2ToBook(XDocument doc, string input)
        {
            var fb = doc.Root;
            var book = new EpubBook();
            var ti = Walk(fb, "description", "title-info");
            var bt = Kid(ti, "book-title");
            book.Title = bt != null && bt.Value.Trim().Length > 0 ? bt.Value.Trim() : System.IO.Path.GetFileNameWithoutExtension(input);
            book.Author = string.Join(", ", Kids(ti, "author").Select(a => string.Join(" ",
                new[] { "first-name", "middle-name", "last-name" }.Select(n => Kid(a, n)).Where(x => x != null).Select(x => x.Value.Trim()).Where(x => x.Length > 0)))
                .Where(x => x.Length > 0));
            var lang = Kid(ti, "lang");
            if (lang != null && lang.Value.Trim().Length > 0) book.Lang = lang.Value.Trim();

            var ctx = new Fb2Context();
            foreach (var bin in Kids(fb, "binary"))
            {
                string id = (string)bin.Attribute("id");
                string type = ((string)bin.Attribute("content-type") ?? "image/jpeg").ToLowerInvariant();
                if (id == null) continue;
                byte[] data;
                try { data = Convert.FromBase64String(bin.Value); } catch { continue; }
                string ext = type.Contains("png") ? ".png" : type.Contains("gif") ? ".gif" : ".jpg";
                string name = "images/" + SafeId(System.IO.Path.GetFileNameWithoutExtension(id)) + ext;
                while (book.Images.Any(x => x.Name == name)) name = "images/" + SafeId(id) + "_" + book.Images.Count + ext;
                book.Images.Add(new EpubImage { Name = name, MediaType = ext == ".png" ? "image/png" : ext == ".gif" ? "image/gif" : "image/jpeg", Data = data });
                ctx.Images[id] = name;
            }
            var cover = Walk(ti, "coverpage", "image");
            if (cover != null)
            {
                string h = (Href(cover) ?? "").TrimStart('#');
                if (ctx.Images.ContainsKey(h)) book.Cover = ctx.Images[h];
            }

            var bodies = Kids(fb, "body").ToList();
            var notes = bodies.Where(b => (string)b.Attribute("name") != null).ToList();
            var main = bodies.Except(notes).ToList();
            foreach (var nb in notes)
                foreach (var s in nb.Descendants().Where(x => x.Name.LocalName == "section" && x.Attribute("id") != null))
                    ctx.NoteIds.Add((string)s.Attribute("id"));

            foreach (var body in main)
            {
                var sb = new StringBuilder();
                // titlul și epigraful cărții, înaintea primei secțiuni
                foreach (var c in body.Elements().Where(x => x.Name.LocalName != "section")) Block(c, sb, ctx, 1);
                if (sb.Length > 0) book.Chapters.Add(new EpubChapter { Title = book.Chapters.Count == 0 ? book.Title : null, Body = sb.ToString() });
                var sections = Kids(body, "section").ToList();
                foreach (var sec in sections)
                {
                    var s2 = new StringBuilder();
                    Section(sec, s2, ctx, 1);
                    var t = Kid(sec, "title");
                    book.Chapters.Add(new EpubChapter { Title = t != null ? Regex.Replace(t.Value, @"\s+", " ").Trim() : null, Body = s2.ToString() });
                }
            }
            if (notes.Count > 0)
            {
                var sb = new StringBuilder();
                foreach (var nb in notes) foreach (var c in nb.Elements()) Block(c, sb, ctx, 1);
                book.Chapters.Add(new EpubChapter { Title = "Note", Body = sb.ToString(), FileName = ctx.NotesFile });
            }
            if (book.Chapters.Count == 0) throw new Exception("FB2 fără conținut");
            if (book.Chapters[0].Title == null) book.Chapters[0].Title = book.Title;
            return book;
        }

        static void Section(XElement sec, StringBuilder sb, Fb2Context ctx, int level)
        {
            string id = (string)sec.Attribute("id");
            sb.Append(id != null ? "<section id=\"" + Esc(SafeId(id)) + "\">" : "<section>");
            foreach (var c in sec.Elements())
            {
                if (c.Name.LocalName == "section") Section(c, sb, ctx, level + 1);
                else Block(c, sb, ctx, level);
            }
            sb.Append("</section>\n");
        }

        static void Block(XElement c, StringBuilder sb, Fb2Context ctx, int level)
        {
            switch (c.Name.LocalName)
            {
                case "title":
                    int h = Math.Min(6, level);
                    sb.Append("<h" + h + ">");
                    sb.Append(string.Join("<br/>", Kids(c, "p").Select(p => Inline(p, ctx))));
                    sb.Append("</h" + h + ">\n");
                    break;
                case "subtitle": sb.Append("<p class=\"subtitle\">" + Inline(c, ctx) + "</p>\n"); break;
                case "p": sb.Append("<p>" + Inline(c, ctx) + "</p>\n"); break;
                case "empty-line": sb.Append("<p class=\"empty\">&#160;</p>\n"); break;
                case "text-author": sb.Append("<p class=\"author\">" + Inline(c, ctx) + "</p>\n"); break;
                case "date": sb.Append("<p class=\"date\">" + Inline(c, ctx) + "</p>\n"); break;
                case "v": sb.Append("<p class=\"v\">" + Inline(c, ctx) + "</p>\n"); break;
                case "epigraph": sb.Append("<blockquote class=\"epigraph\">"); foreach (var x in c.Elements()) Block(x, sb, ctx, level); sb.Append("</blockquote>\n"); break;
                case "cite": sb.Append("<blockquote>"); foreach (var x in c.Elements()) Block(x, sb, ctx, level); sb.Append("</blockquote>\n"); break;
                case "poem": sb.Append("<div class=\"poem\">"); foreach (var x in c.Elements()) Block(x, sb, ctx, level + 1); sb.Append("</div>\n"); break;
                case "stanza": sb.Append("<div class=\"stanza\">"); foreach (var x in c.Elements()) Block(x, sb, ctx, level + 1); sb.Append("</div>\n"); break;
                case "image":
                    string src = (Href(c) ?? "").TrimStart('#');
                    if (ctx.Images.ContainsKey(src)) sb.Append("<div class=\"img\"><img src=\"" + Esc(ctx.Images[src]) + "\" alt=\"\"/></div>\n");
                    break;
                case "table":
                    sb.Append("<table>");
                    foreach (var tr in Kids(c, "tr"))
                    {
                        sb.Append("<tr>");
                        foreach (var td in tr.Elements()) { string tag = td.Name.LocalName == "th" ? "th" : "td"; sb.Append("<" + tag + ">" + Inline(td, ctx) + "</" + tag + ">"); }
                        sb.Append("</tr>");
                    }
                    sb.Append("</table>\n");
                    break;
                case "section": Section(c, sb, ctx, level + 1); break;
                case "annotation": foreach (var x in c.Elements()) Block(x, sb, ctx, level); break;
            }
        }

        static string Inline(XElement e, Fb2Context ctx)
        {
            var sb = new StringBuilder();
            foreach (var n in e.Nodes())
            {
                var t = n as XText;
                if (t != null) { sb.Append(Esc(t.Value)); continue; }
                var x = n as XElement;
                if (x == null) continue;
                string inner = Inline(x, ctx);
                switch (x.Name.LocalName)
                {
                    case "emphasis": sb.Append("<em>" + inner + "</em>"); break;
                    case "strong": sb.Append("<strong>" + inner + "</strong>"); break;
                    case "strikethrough": sb.Append("<del>" + inner + "</del>"); break;
                    case "sub": sb.Append("<sub>" + inner + "</sub>"); break;
                    case "sup": sb.Append("<sup>" + inner + "</sup>"); break;
                    case "code": sb.Append("<code>" + inner + "</code>"); break;
                    case "a":
                        string href = Href(x) ?? "";
                        if (href.StartsWith("#") && ctx.NoteIds.Contains(href.Substring(1)))
                            sb.Append("<a href=\"" + ctx.NotesFile + "#" + Esc(SafeId(href.Substring(1))) + "\"><sup>" + inner + "</sup></a>");
                        else if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            sb.Append("<a href=\"" + Esc(href) + "\">" + inner + "</a>");
                        else sb.Append(inner);
                        break;
                    case "image":
                        string src = (Href(x) ?? "").TrimStart('#');
                        if (ctx.Images.ContainsKey(src)) sb.Append("<img src=\"" + Esc(ctx.Images[src]) + "\" alt=\"\"/>");
                        break;
                    default: sb.Append(inner); break;
                }
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- TXT → EPUB
        static readonly Regex ChapterLine = new Regex(@"^\s*((capitolul|capitol|chapter|partea|part|cartea|book|prolog|epilog|prologue|epilogue|introducere|cuvânt înainte)\b.{0,70}|[IVXLC]{1,7}\.?|\d{1,3}\.?)\s*$",
            RegexOptions.IgnoreCase);

        static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
                return new StreamReader(new MemoryStream(bytes), true).ReadToEnd();
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
            catch (DecoderFallbackException) { return Encoding.Default.GetString(bytes); }   // fișier vechi, în codarea Windows locală
        }

        static EpubBook TextToBook(string input)
        {
            string text = ReadText(input).Replace("\r\n", "\n").Replace('\r', '\n');
            var book = new EpubBook();
            // „Autor - Titlu (an).txt”, cum le numește aplicația
            string stem = System.IO.Path.GetFileNameWithoutExtension(input);
            int dash = stem.IndexOf(" - ", StringComparison.Ordinal);
            book.Author = dash > 0 ? stem.Substring(0, dash).Trim() : "";
            book.Title = Regex.Replace(dash > 0 ? stem.Substring(dash + 3) : stem, @"\s*\(\d{4}\)\s*$", "").Trim();

            var lines = text.Split('\n');
            bool blankSeparated = lines.Count(l => l.Trim().Length == 0) > lines.Length / 20;
            var paras = new List<string>();
            if (blankSeparated)
            {
                var cur = new List<string>();
                foreach (var l in lines.Concat(new[] { "" }))
                {
                    if (l.Trim().Length == 0) { if (cur.Count > 0) { paras.Add(JoinLines(cur)); cur.Clear(); } }
                    else cur.Add(l);
                }
            }
            else paras.AddRange(lines.Where(l => l.Trim().Length > 0).Select(l => Esc(l.Trim())));

            EpubChapter ch = null;
            int inChapter = 0;
            foreach (var p in paras)
            {
                string plain = WebUtility.HtmlDecode(Regex.Replace(p, "<[^>]+>", " ")).Trim();
                bool heading = plain.Length < 80 && ChapterLine.IsMatch(plain);
                if (heading || ch == null || inChapter >= 400)
                {
                    ch = new EpubChapter { Title = heading ? plain : (book.Chapters.Count == 0 ? book.Title : null), Body = "" };
                    book.Chapters.Add(ch);
                    inChapter = 0;
                    if (heading) { ch.Body += "<h2>" + p + "</h2>\n"; continue; }
                }
                ch.Body += "<p>" + p + "</p>\n";
                inChapter++;
            }
            if (book.Chapters.Count == 0) book.Chapters.Add(new EpubChapter { Title = book.Title, Body = "<p>&#160;</p>" });
            return book;
        }

        /// <summary>Rândurile unui paragraf: textul tăiat la lățime fixă se unește, versurile rămân pe rânduri.</summary>
        static string JoinLines(List<string> lines)
        {
            if (lines.Count == 1) return Esc(lines[0].Trim());
            var lens = lines.Select(l => l.Trim().Length).OrderBy(x => x).ToList();
            bool wrapped = lens[lens.Count / 2] >= 50;
            return wrapped ? Esc(Regex.Replace(string.Join(" ", lines.Select(l => l.Trim())), @"\s+", " "))
                           : string.Join("<br/>", lines.Select(l => Esc(l.Trim())));
        }
    }

    // ==================================================================== scrierea unui EPUB 3 (compatibil și EPUB 2)
    public class EpubChapter { public string Title, Body, FileName; }
    public class EpubImage { public string Name, MediaType; public byte[] Data; }

    public class EpubBook
    {
        public string Title = "", Author = "", Lang = "ro", Cover;
        public List<EpubChapter> Chapters = new List<EpubChapter>();
        public List<EpubImage> Images = new List<EpubImage>();
    }

    public static class Epub
    {
        const string Css = "body{margin:0 4%;line-height:1.45;font-family:serif}p{margin:0;text-indent:1.4em;text-align:justify}" +
                           "h1,h2,h3,h4,h5,h6{text-align:center;text-indent:0;margin:1.2em 0 .8em;page-break-after:avoid}" +
                           "p.subtitle{text-align:center;text-indent:0;font-weight:bold;margin:.8em 0}p.empty{text-indent:0}" +
                           "blockquote{margin:1em 8%;font-style:italic}p.author,p.date{text-align:right;text-indent:0;font-style:italic}" +
                           ".poem{margin:1em 10%}.stanza{margin:0 0 .8em}p.v{text-indent:0;text-align:left}" +
                           ".img{text-align:center;margin:1em 0;text-indent:0}img{max-width:100%}table{border-collapse:collapse;margin:1em auto}td,th{border:1px solid #888;padding:.2em .4em}";

        static string X(string s) { return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;"); }

        static string Page(string title, string lang, string body)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!DOCTYPE html>\n" +
                   "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" xml:lang=\"" + X(lang) + "\" lang=\"" + X(lang) + "\">\n" +
                   "<head><meta charset=\"utf-8\"/><title>" + X(title) + "</title><link rel=\"stylesheet\" type=\"text/css\" href=\"style.css\"/></head>\n<body>\n" +
                   body + "\n</body>\n</html>\n";
        }

        public static void Write(EpubBook b, string path)
        {
            string uid = "urn:uuid:" + Guid.NewGuid();
            for (int i = 0; i < b.Chapters.Count; i++)
                if (b.Chapters[i].FileName == null) b.Chapters[i].FileName = "ch" + (i + 1).ToString("000") + ".xhtml";

            var files = new List<KeyValuePair<string, byte[]>>();
            Action<string, string> addText = (name, text) => files.Add(new KeyValuePair<string, byte[]>(name, new UTF8Encoding(false).GetBytes(text)));

            addText("META-INF/container.xml", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">" +
                    "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>\n");
            addText("OEBPS/style.css", Css);
            if (b.Cover != null)
                addText("OEBPS/cover.xhtml", Page(b.Title, b.Lang, "<div class=\"img\" style=\"margin:0\"><img src=\"" + X(b.Cover) + "\" alt=\"" + X(b.Title) + "\"/></div>"));
            foreach (var c in b.Chapters) addText("OEBPS/" + c.FileName, Page(c.Title ?? b.Title, b.Lang, c.Body));

            var toc = b.Chapters.Where(c => !string.IsNullOrEmpty(c.Title)).ToList();
            if (toc.Count == 0) toc.Add(b.Chapters[0]);
            var nav = new StringBuilder("<nav epub:type=\"toc\" id=\"toc\"><h1>Cuprins</h1><ol>");
            foreach (var c in toc) nav.Append("<li><a href=\"" + c.FileName + "\">" + X(c.Title ?? b.Title) + "</a></li>");
            nav.Append("</ol></nav>");
            addText("OEBPS/nav.xhtml", Page("Cuprins", b.Lang, nav.ToString()));

            var ncx = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\">" +
                "<head><meta name=\"dtb:uid\" content=\"" + X(uid) + "\"/></head><docTitle><text>" + X(b.Title) + "</text></docTitle><navMap>");
            for (int i = 0; i < toc.Count; i++)
                ncx.Append("<navPoint id=\"np" + (i + 1) + "\" playOrder=\"" + (i + 1) + "\"><navLabel><text>" + X(toc[i].Title ?? b.Title) + "</text></navLabel><content src=\"" + toc[i].FileName + "\"/></navPoint>");
            ncx.Append("</navMap></ncx>\n");
            addText("OEBPS/toc.ncx", ncx.ToString());

            var opf = new StringBuilder();
            opf.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"uid\" xml:lang=\"" + X(b.Lang) + "\">\n");
            opf.Append("<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:identifier id=\"uid\">" + X(uid) + "</dc:identifier><dc:title>" + X(b.Title) + "</dc:title>");
            if (!string.IsNullOrEmpty(b.Author)) opf.Append("<dc:creator>" + X(b.Author) + "</dc:creator>");
            opf.Append("<dc:language>" + X(b.Lang) + "</dc:language><meta property=\"dcterms:modified\">" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "</meta>");
            if (b.Cover != null) opf.Append("<meta name=\"cover\" content=\"cover-image\"/>");
            opf.Append("</metadata>\n<manifest>");
            opf.Append("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>");
            opf.Append("<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>");
            opf.Append("<item id=\"css\" href=\"style.css\" media-type=\"text/css\"/>");
            if (b.Cover != null) opf.Append("<item id=\"cover\" href=\"cover.xhtml\" media-type=\"application/xhtml+xml\"/>");
            for (int i = 0; i < b.Images.Count; i++)
                opf.Append("<item id=\"" + (b.Images[i].Name == b.Cover ? "cover-image" : "img" + i) + "\" href=\"" + X(b.Images[i].Name) + "\" media-type=\"" + b.Images[i].MediaType + "\"" +
                           (b.Images[i].Name == b.Cover ? " properties=\"cover-image\"" : "") + "/>");
            for (int i = 0; i < b.Chapters.Count; i++)
                opf.Append("<item id=\"c" + i + "\" href=\"" + b.Chapters[i].FileName + "\" media-type=\"application/xhtml+xml\"/>");
            opf.Append("</manifest>\n<spine toc=\"ncx\">");
            if (b.Cover != null) opf.Append("<itemref idref=\"cover\" linear=\"no\"/>");
            for (int i = 0; i < b.Chapters.Count; i++) opf.Append("<itemref idref=\"c" + i + "\"/>");
            opf.Append("</spine>\n</package>\n");
            addText("OEBPS/content.opf", opf.ToString());
            foreach (var img in b.Images) files.Add(new KeyValuePair<string, byte[]>("OEBPS/" + img.Name, img.Data));

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipWriter(fs))
            {
                // „mimetype” primul și necomprimat, cum cere standardul EPUB
                zip.Add("mimetype", Encoding.ASCII.GetBytes("application/epub+zip"), false);
                foreach (var f in files) zip.Add(f.Key, f.Value, !f.Key.EndsWith(".jpg") && !f.Key.EndsWith(".png") && !f.Key.EndsWith(".gif"));
            }
        }
    }

    /// <summary>Un scriitor ZIP minimal: ZipArchive din .NET Framework nu poate lăsa un fișier necomprimat (metoda 0), cum cere EPUB.</summary>
    class ZipWriter : IDisposable
    {
        readonly Stream s;
        readonly List<Tuple<string, uint, uint, uint, ushort, uint>> central = new List<Tuple<string, uint, uint, uint, ushort, uint>>();
        readonly ushort time, date;
        static uint[] crcTable;

        public ZipWriter(Stream output)
        {
            s = output;
            var now = DateTime.Now;
            time = (ushort)((now.Hour << 11) | (now.Minute << 5) | (now.Second / 2));
            date = (ushort)(((now.Year - 1980) << 9) | (now.Month << 5) | now.Day);
        }

        static uint Crc32(byte[] data)
        {
            if (crcTable == null)
            {
                var t = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    t[n] = c;
                }
                crcTable = t;
            }
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        void U16(int v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); }
        void U32(uint v) { U16((int)(v & 0xFFFF)); U16((int)(v >> 16)); }

        public void Add(string name, byte[] data, bool compress)
        {
            uint crc = Crc32(data);
            byte[] payload = data;
            if (compress)
            {
                var ms = new MemoryStream();
                using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(data, 0, data.Length);
                payload = ms.ToArray();
                if (payload.Length >= data.Length) { payload = data; compress = false; }
            }
            ushort method = (ushort)(compress ? 8 : 0);
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            uint offset = (uint)s.Position;
            U32(0x04034b50); U16(20); U16(0x0800); U16(method); U16(time); U16(date);
            U32(crc); U32((uint)payload.Length); U32((uint)data.Length); U16(nameBytes.Length); U16(0);
            s.Write(nameBytes, 0, nameBytes.Length);
            s.Write(payload, 0, payload.Length);
            central.Add(Tuple.Create(name, crc, (uint)payload.Length, (uint)data.Length, method, offset));
        }

        public void Dispose()
        {
            uint start = (uint)s.Position;
            foreach (var e in central)
            {
                byte[] nameBytes = Encoding.UTF8.GetBytes(e.Item1);
                U32(0x02014b50); U16(20); U16(20); U16(0x0800); U16(e.Item5); U16(time); U16(date);
                U32(e.Item2); U32(e.Item3); U32(e.Item4); U16(nameBytes.Length); U16(0); U16(0); U16(0); U16(0); U32(0); U32(e.Item6);
                s.Write(nameBytes, 0, nameBytes.Length);
            }
            uint size = (uint)s.Position - start;
            U32(0x06054b50); U16(0); U16(0); U16(central.Count); U16(central.Count); U32(size); U32(start); U16(0);
            s.Flush();
        }
    }
}
