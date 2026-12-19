using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;

namespace BookDownloader
{
    public enum ConvertEngine { BuiltIn, Calibre, DjVuLibre, WindowsOcr }

    /// <summary>Un format în care se poate converti un fișier și cine face conversia.</summary>
    public class ConvertOption
    {
        public string Ext;
        public string Label;
        public ConvertEngine Engine;
        public bool Available;      // programul care face conversia e pe calculator
        public string Hint;         // ce să aștepte utilizatorul de la rezultat
        /// <summary>Conversia are nevoie de Calibre (direct sau după recunoașterea textului).</summary>
        public bool NeedsCalibre { get { return Engine == ConvertEngine.Calibre || (Engine == ConvertEngine.WindowsOcr && !Converter.OcrDirect(Ext)); } }
        public override string ToString() { return Label; }
    }

    /// <summary>
    /// Convertorul dintre formatele de cărți. Motoarele:
    ///  • Calibre (ebook-convert.exe), dacă e instalat: aproape orice între EPUB, AZW3, MOBI, PDF, DOCX, FB2, TXT, RTF;
    ///  • DjVuLibre (ddjvu.exe), dacă e instalat: DJVU → PDF, cu paginile ca imagini;
    ///  • conversii integrate, fără nimic instalat: EPUB/FB2 → TXT, FB2/TXT → EPUB;
    ///  • PDF scanat (doar imagini) → DOCX/TXT/EPUB: recunoașterea textului (OCR) inclusă în Windows (vezi PdfOcr).
    /// Calibre se poate instala din aplicație (winget).
    /// </summary>
    public static class Converter
    {
        public static string CalibreOverride = "";   // calea aleasă de utilizator (de ex. Calibre portabil)

        public static string CalibrePage { get { return Platform.IsLinux ? "https://calibre-ebook.com/download_linux" : "https://calibre-ebook.com/download_windows"; } }
        public static string DjVuLibrePage { get { return Platform.IsLinux ? "https://djvu.sourceforge.net/" : "https://djvu.sourceforge.net/djvulibre-windows.html"; } }

        /// <summary>Numele programului de conversie al Calibre („ebook-convert.exe” pe Windows).</summary>
        public static string CalibreExe { get { return Platform.IsLinux ? "ebook-convert" : "ebook-convert.exe"; } }

        /// <summary>Linux: Calibre instalat de aplicație, fără drepturi de administrator (arhiva oficială, despachetată aici).</summary>
        public static string LocalCalibreDir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                string root = !string.IsNullOrEmpty(custom) ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
                return Path.Combine(root, "calibre");
            }
        }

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
            bool scanned = ext == "pdf" && IsScannedCached(path);
            bool ocr = scanned && PdfOcr.Available;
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
                else if (ocr)
                {
                    o.Engine = ConvertEngine.WindowsOcr;
                    o.Available = OcrDirect(to) || calibre;
                    long size = 0;
                    try { size = new FileInfo(path).Length; } catch { }
                    o.Hint = "PDF scanat (doar imaginile paginilor): textul se recunoaște cu " + (Platform.IsLinux ? "Tesseract OCR" : "OCR-ul din Windows") +
                             (PdfOcr.HasRomanian ? ", în limba română" : " (limba română pentru OCR nu e instalată: diacriticele pot lipsi)") +
                             ". Durează cam un minut la 300 de pagini; pot rămâne mici greșeli de recunoaștere" +
                             (OcrDirect(to) ? "." : ", apoi Calibre face " + to.ToUpperInvariant() + ".");
                }
                else if (BuiltIn(ext, to) && !calibre) { o.Engine = ConvertEngine.BuiltIn; o.Available = true; }
                else { o.Engine = ConvertEngine.Calibre; o.Available = calibre; }

                if (o.Hint == null && scanned && to != "pdf")
                    o.Hint = Platform.IsLinux
                        ? "PDF scanat (doar imaginile paginilor): fără Tesseract OCR și Poppler (se instalează din Setări → Limbi), rezultatul are doar imaginile paginilor, fără text editabil."
                        : "PDF scanat (doar imaginile paginilor): fără recunoașterea textului din Windows (Windows 10/11), rezultatul are doar imaginile paginilor, fără text editabil.";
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
            return e == ConvertEngine.Calibre ? "Calibre" : e == ConvertEngine.DjVuLibre ? "DjVuLibre" :
                   e == ConvertEngine.WindowsOcr ? (Platform.IsLinux ? "recunoașterea textului cu Tesseract (OCR)" : "recunoașterea textului din Windows (OCR)") : "convertorul integrat";
        }

        /// <summary>Formatele scrise direct din textul recunoscut (celelalte trec apoi prin Calibre).</summary>
        public static bool OcrDirect(string to) { return to == "docx" || to == "txt" || to == "epub"; }

        static string scanKey;
        static bool scanValue;

        internal static bool IsScannedPdf(string path) { return ExtOf(path) == "pdf" && IsScannedCached(path); }

        static bool IsScannedCached(string path)
        {
            string key;
            try { var fi = new FileInfo(path); key = fi.FullName + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks; }
            catch { return false; }
            if (key == scanKey) return scanValue;
            scanValue = PdfOcr.IsScanned(path);
            scanKey = key;
            return scanValue;
        }

        // ================================================================ găsirea programelor
        static IEnumerable<string> PathDirs() { return Platform.PathDirs(); }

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
            if (Platform.IsLinux)
            {
                var l = new List<string>();
                if (!string.IsNullOrEmpty(CalibreOverride))
                {
                    l.Add(CalibreOverride);
                    l.Add(SafeCombine(CalibreOverride, "ebook-convert"));
                }
                l.Add(Path.Combine(LocalCalibreDir, "ebook-convert"));
                l.Add("/opt/calibre/ebook-convert");
                foreach (var d in PathDirs()) l.Add(SafeCombine(d, "ebook-convert"));
                return FirstExisting(l.Where(x => x != null && Path.GetFileName(x) == "ebook-convert"));
            }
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
            if (Platform.IsLinux) return Platform.Which("ddjvu");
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

        /// <summary>Calibre se poate instala din aplicație: direct de pe GitHub (Windows 64 de biți) sau, ca rezervă, cu winget.</summary>
        public static bool CanInstallCalibre
        {
            get
            {
                if (Platform.IsLinux) return LinuxCalibreArch() != null || LinuxPackages.CanInstall;
                return Environment.Is64BitOperatingSystem || FindWinget() != null;
            }
        }

        /// <summary>Arhitectura pentru arhiva oficială Calibre pe Linux („x86_64”, „arm64”), sau null.</summary>
        static string LinuxCalibreArch()
        {
            string o;
            if (Platform.Run("uname", "-m", out o, 5000) != 0) return null;
            o = o.Trim();
            return o == "x86_64" ? "x86_64" : o == "aarch64" || o == "arm64" ? "arm64" : null;
        }

        /// <summary>Mesajul care apare după 20 s de așteptare, când lucrul merge mai departe în fundal.</summary>
        public const string PatienceInstall = "Așteptați. Instalarea poate dura 1-2 minute.";
        public const string PatienceConvert = "Așteptați. O carte mare se poate converti în 1-2 minute.";

        /// <summary>
        /// Arată „Detail” în rândul din Descărcări; după 20 s de la început adaugă îndemnul la răbdare
        /// (și îl adaugă singur, la 20 s, dacă textul nu s-a mai schimbat între timp).
        /// </summary>
        sealed class Patience : IDisposable
        {
            readonly DownloadItem item;
            readonly string hint;
            readonly DateTime start = DateTime.UtcNow;
            readonly Timer timer;
            string text;
            bool disposed;

            public Patience(DownloadItem item, string hint, string first)
            {
                this.item = item;
                this.hint = hint;
                Say(first);
                timer = new Timer(_ => { if (!disposed) Say(text); }, null, 20000, Timeout.Infinite);
            }

            public void Say(string t)
            {
                text = t;
                if (disposed) return;
                item.Detail = (DateTime.UtcNow - start).TotalSeconds >= 19.5 ? t + "  " + hint : t;
                item.Notify();
            }

            public void Dispose() { disposed = true; timer.Dispose(); }
        }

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
                    case ConvertEngine.WindowsOcr: await RunOcr(item, input, tmpOut, opt.Ext, work, ct).ConfigureAwait(false); break;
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

        /// <summary>PDF scanat → text recunoscut (OCR din Windows) → DOCX, TXT, EPUB (sau, prin Calibre, celelalte formate).</summary>
        static async Task RunOcr(DownloadItem item, string input, string output, string to, string work, CancellationToken ct)
        {
            string coverPath = Path.Combine(work, "coperta.jpg");
            bool wantCover = to != "txt";
            var pages = await PdfOcr.Recognize(input, work, item, OcrDirect(to) ? 92 : 75, wantCover ? coverPath : null, ct).ConfigureAwait(false);
            // prima pagină e coperta dacă are puțin text
            bool firstIsCover = pages.Count > 1 && pages[0].Index == 0 && pages[0].Lines.Sum(l => l.Text.Length) < 300;
            byte[] cover = null;
            int cw = 0, chh = 0;
            if (wantCover && firstIsCover && File.Exists(coverPath))
            {
                cover = File.ReadAllBytes(coverPath);
                if (!Docx.JpegSize(cover, out cw, out chh)) cover = null;
            }
            var paras = PdfOcr.Paragraphs(pages, cover != null);
            PdfOcr.CapitalizeStarts(paras, PdfOcr.HasRomanian);
            if (paras.Count == 0) throw new Exception("nu s-a recunoscut niciun text în paginile PDF-ului");
            item.Log("OCR: " + paras.Count + " paragrafe, " + paras.Sum(p => p.Text.Length) / 1000 + " mii de caractere");
            item.Detail = "Scriu " + to.ToUpperInvariant() + "…";
            item.Percent = Math.Max(item.Percent, OcrDirect(to) ? 94 : 77);
            item.Notify();

            // titlul și autorul din numele fișierului („Autor - Titlu (an).pdf”, cum le numește aplicația)
            string stem = Path.GetFileNameWithoutExtension(input);
            int dash = stem.IndexOf(" - ", StringComparison.Ordinal);
            string author = dash > 0 ? stem.Substring(0, dash).Trim() : "";
            string title = Regex.Replace(dash > 0 ? stem.Substring(dash + 3) : stem, @"\s*\(\d{4}\)\s*$", "").Trim();
            string lang = PdfOcr.HasRomanian ? "ro-RO" : "en-US";

            if (to == "docx") { Docx.Write(paras, title, author, lang, cover, cw, chh, output); return; }
            string txt = Path.Combine(work, FileNames.Sanitize(stem) + ".txt");
            File.WriteAllText(txt, PdfOcr.ToText(paras), new UTF8Encoding(true));
            if (to == "txt") { File.Copy(txt, output, true); return; }
            var book = TextToBook(txt);
            book.Lang = lang.Substring(0, 2);
            if (cover != null)
            {
                book.Images.Add(new EpubImage { Name = "coperta.jpg", MediaType = "image/jpeg", Data = cover });
                book.Cover = "coperta.jpg";
            }
            if (to == "epub") { Epub.Write(book, output); return; }
            string epub = Path.Combine(work, "ocr.epub");
            Epub.Write(book, epub);
            await RunCalibre(item, epub, output, ct).ConfigureAwait(false);
        }

        static async Task RunCalibre(DownloadItem item, string input, string output, CancellationToken ct)
        {
            string exe = FindCalibre();
            if (exe == null) throw new Exception("Calibre nu este instalat");
            var last = new List<string>();
            int code;
            using (new Patience(item, PatienceConvert, item.Detail))
            code = await RunProcess(exe, Quote(input) + " " + Quote(output), line =>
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
            string djvused = Path.Combine(Path.GetDirectoryName(exe), Platform.IsLinux ? "djvused" : "djvused.exe");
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

        /// <summary>
        /// Instalează Calibre: întâi direct, cu instalatorul oficial de pe GitHub (repede: ~300 MB într-un sfert de minut
        /// pe o conexiune bună, verificat cu SHA-256); dacă nu merge, cu winget. Windows cere permisiunea de administrator.
        /// </summary>
        public static async Task InstallCalibre(DownloadItem item, CancellationToken ct)
        {
            item.State = DownloadState.Downloading;
            item.Percent = -1;
            using (var say = new Patience(item, PatienceInstall, "Caut ultima versiune Calibre…"))
            {
                if (Platform.IsLinux) { await InstallCalibreLinux(item, say, ct).ConfigureAwait(false); return; }
                string direct = null;
                if (Environment.Is64BitOperatingSystem)
                {
                    try
                    {
                        await InstallCalibreDirect(item, say, ct).ConfigureAwait(false);
                        if (FindCalibre() != null) { item.Log("Calibre e instalat: " + FindCalibre()); return; }
                        direct = "instalatorul s-a încheiat, dar nu găsesc ebook-convert.exe";
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { direct = Http.Inner(ex).Message; }
                    if (direct != null && direct.StartsWith("!", StringComparison.Ordinal)) throw new Exception(direct.Substring(1));   // refuzat de utilizator
                    item.Log("Instalarea directă nu a mers: " + direct);
                }
                if (FindWinget() == null) throw new Exception(direct ?? "winget (App Installer) lipsește din Windows");
                await InstallCalibreWinget(item, say, ct).ConfigureAwait(false);
            }
        }

        static async Task InstallCalibreDirect(DownloadItem item, Patience say, CancellationToken ct)
        {
            // 1. ultima versiune și instalatorul MSI de 64 de biți
            string json;
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = Timeout.InfiniteTimeSpan })
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader");
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(20));
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/kovidgoyal/calibre/releases/latest");
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using (var resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
                var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json);
                var assets = root.ContainsKey("assets") ? root["assets"] as System.Collections.ArrayList : null;
                Dictionary<string, object> msi = null;
                if (assets != null)
                    foreach (var o in assets)
                    {
                        var a = o as Dictionary<string, object>;
                        if (a != null && Regex.IsMatch(Convert.ToString(a["name"]), @"^calibre-64bit-[\d.]+\.msi$", RegexOptions.IgnoreCase)) { msi = a; break; }
                    }
                if (msi == null) throw new Exception("nu găsesc instalatorul Calibre pe GitHub");
                string name = Convert.ToString(msi["name"]), url = Convert.ToString(msi["browser_download_url"]);
                string digest = msi.ContainsKey("digest") ? Convert.ToString(msi["digest"]) : "";
                string sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7).ToLowerInvariant() : null;
                long total = 0;
                long.TryParse(Convert.ToString(msi["size"]), out total);
                if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) throw new Exception("adresă neașteptată pentru instalator");

                // 2. descărcarea (cu progres și viteză), apoi verificarea SHA-256
                string dir = Path.Combine(Path.GetTempPath(), "BookDownloader-calibre");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, name);
                bool have = sha != null && File.Exists(file) && Sha256(file) == sha;
                if (!have)
                {
                    item.Log("Descarc " + name + " (" + DownloadItem.FormatSize(total) + ") de pe GitHub");
                    using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        if (total <= 0 && resp.Content.Headers.ContentLength.HasValue) total = resp.Content.Headers.ContentLength.Value;
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(file + ".part", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            var buf = new byte[1 << 16];
                            long got = 0, lastGot = 0;
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            long lastMs = 0;
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                got += n;
                                if (sw.ElapsedMilliseconds - lastMs >= 500)
                                {
                                    double speed = (got - lastGot) * 1000.0 / Math.Max(1, sw.ElapsedMilliseconds - lastMs);
                                    lastGot = got; lastMs = sw.ElapsedMilliseconds;
                                    if (total > 0) item.Percent = Math.Min(80, got * 80.0 / total);
                                    say.Say("Se descarcă Calibre de pe GitHub: " + DownloadItem.FormatSize(got) + (total > 0 ? " din " + DownloadItem.FormatSize(total) : "") +
                                            " (" + DownloadItem.FormatSize((long)speed) + "/s)…");
                                }
                            }
                        }
                    }
                    if (File.Exists(file)) File.Delete(file);
                    File.Move(file + ".part", file);
                    if (sha != null)
                    {
                        say.Say("Verific instalatorul (SHA-256)…");
                        string got = Sha256(file);
                        if (got != sha) { try { File.Delete(file); } catch { } throw new Exception("instalatorul descărcat nu are amprenta publicată (SHA-256)"); }
                        item.Log("SHA-256 verificat: " + sha);
                    }
                }

                if (DownloadOnly) { item.Log("Instalator pregătit: " + file); return; }

                // 3. instalarea, cu fereastra de progres a Windows (msiexec /passive); Windows cere permisiunea de administrator
                item.Percent = 82;
                say.Say("Se instalează Calibre… confirmă în fereastra Windows, dacă apare");
                item.Log("Instalez: msiexec /i " + name + " /passive");
                Process p;
                try
                {
                    p = Process.Start(new ProcessStartInfo("msiexec.exe", "/i " + Quote(file) + " /passive /norestart") { UseShellExecute = true, Verb = "runas" });
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    if (ex.NativeErrorCode == 1223) throw new Exception("!instalarea a fost anulată (Windows a cerut permisiunea și nu a primit-o)");
                    throw;
                }
                if (p == null) throw new Exception("msiexec nu a pornit");
                using (p)
                {
                    var done = new TaskCompletionSource<int>();
                    p.EnableRaisingEvents = true;
                    p.Exited += (s, e) => { try { done.TrySetResult(p.ExitCode); } catch { done.TrySetResult(-1); } };
                    if (p.HasExited) done.TrySetResult(p.ExitCode);
                    int code;
                    using (ct.Register(() => done.TrySetCanceled()))
                        code = await done.Task.ConfigureAwait(false);
                    item.Log("msiexec a ieșit cu codul " + code);
                    if (code == 1602) throw new Exception("!instalarea Calibre a fost anulată");
                    if (code != 0 && code != 3010 && code != 1641) throw new Exception("msiexec a eșuat (cod " + code + ")");
                }
                try { File.Delete(file); } catch { }
            }
        }

        /// <summary>Doar pentru teste: descarcă și verifică instalatorul, fără să-l ruleze.</summary>
        internal static bool DownloadOnly = false;

        static string Sha256(string file)
        {
            using (var h = SHA256.Create())
            using (var fs = File.OpenRead(file))
                return BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        static async Task InstallCalibreWinget(DownloadItem item, Patience say, CancellationToken ct)
        {
            string winget = FindWinget();
            item.Percent = -1;
            say.Say("Se instalează Calibre (winget)… confirmă în fereastra Windows, dacă apare");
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
                        if (a > 0 && b > 0) { item.Percent = Math.Min(95, a * 95 / b); say.Say("Se descarcă Calibre (winget)…"); }
                        return;
                    }
                    var p = pctRx.Match(l);
                    if (p.Success && !Regex.IsMatch(l, "[A-Za-z]{4,}")) { item.Percent = Math.Min(95, int.Parse(p.Groups[1].Value) * 0.95); item.Notify(); return; }
                    if (Regex.IsMatch(l, "^[\\s\\-\\\\|/█▒]+$")) return;   // animația din consolă
                    if (Regex.IsMatch(l, "install", RegexOptions.IgnoreCase) && item.Percent >= 0) { item.Percent = 97; say.Say("Se instalează Calibre…"); }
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

        internal static string Quote(string arg)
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

        internal static async Task<int> RunProcess(string exe, string args, Action<string> onLine, CancellationToken ct)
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

        static void KillTree(Process p) { Platform.KillTree(p); }

        /// <summary>
        /// Linux: întâi arhiva oficială Calibre de pe GitHub (verificată SHA-256), despachetată în folderul aplicației, fără drepturi de
        /// administrator; dacă nu merge (lipsesc biblioteci ale sistemului), pachetul „calibre” al distribuției, cu pkexec.
        /// </summary>
        static async Task InstallCalibreLinux(DownloadItem item, Patience say, CancellationToken ct)
        {
            string direct = null;
            string arch = LinuxCalibreArch();
            if (arch != null)
            {
                try
                {
                    await InstallCalibreTarball(item, say, arch, ct).ConfigureAwait(false);
                    string exe = Path.Combine(LocalCalibreDir, "ebook-convert");
                    string o = null;
                    if (File.Exists(exe) && Platform.Run(exe, "--version", out o, 60000) == 0) { item.Log("Calibre e instalat: " + exe); return; }
                    direct = "Calibre s-a despachetat, dar nu pornește (" + Shorten((o ?? "").Trim(), 160) + ")";
                    try { Directory.Delete(LocalCalibreDir, true); } catch { }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { direct = Http.Inner(ex).Message; }
                item.Log("Arhiva oficială Calibre nu a mers: " + direct);
            }
            if (!LinuxPackages.CanInstall) throw new Exception(direct ?? "nu știu cum să instalez Calibre pe această distribuție");
            item.Percent = -1;
            say.Say("Instalez Calibre din depozitele distribuției… introdu parola de administrator în fereastra sistemului");
            item.Log("Instalez pachetul: " + string.Join(" ", LinuxPackages.Packages("calibre")));
            string err = await LinuxPackages.Install(LinuxPackages.Packages("calibre"), line => item.Log(line), ct).ConfigureAwait(false);
            if (err != null) throw new Exception(err);
            if (FindCalibre() == null) throw new Exception("pachetul s-a instalat, dar nu găsesc ebook-convert");
            item.Log("Calibre e instalat: " + FindCalibre());
        }

        static async Task InstallCalibreTarball(DownloadItem item, Patience say, string arch, CancellationToken ct)
        {
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = Timeout.InfiniteTimeSpan })
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader");
                string json;
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(20));
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/kovidgoyal/calibre/releases/latest");
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using (var resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
                var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json);
                var assets = root.ContainsKey("assets") ? root["assets"] as System.Collections.ArrayList : null;
                Dictionary<string, object> txz = null;
                if (assets != null)
                    foreach (var o in assets)
                    {
                        var a = o as Dictionary<string, object>;
                        if (a != null && Regex.IsMatch(Convert.ToString(a["name"]), @"^calibre-[\d.]+-" + arch + @"\.txz$", RegexOptions.IgnoreCase)) { txz = a; break; }
                    }
                if (txz == null) throw new Exception("nu găsesc arhiva Calibre pentru Linux " + arch + " în ultima versiune");
                string name = Convert.ToString(txz["name"]), url = Convert.ToString(txz["browser_download_url"]);
                if (!url.StartsWith("https://github.com/kovidgoyal/calibre/releases/download/", StringComparison.OrdinalIgnoreCase)) throw new Exception("adresa arhivei Calibre nu e cea oficială");
                string digest = txz.ContainsKey("digest") ? Convert.ToString(txz["digest"]) : "";
                string sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7).ToLowerInvariant() : null;
                if (sha == null) throw new Exception("GitHub nu a trimis amprenta SHA-256 a arhivei Calibre");
                long total = txz.ContainsKey("size") ? Convert.ToInt64(txz["size"]) : 0;
                string tmpDir = Path.Combine(Path.GetTempPath(), "BookDownloader-calibre");
                Directory.CreateDirectory(tmpDir);
                string file = Path.Combine(tmpDir, name);
                try
                {
                    item.Log("Descarc " + name + " (" + DownloadItem.FormatSize(total) + ") de pe GitHub");
                    using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            var buf = new byte[1 << 16];
                            long got = 0, lastMs = 0;
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                got += n;
                                if (sw.ElapsedMilliseconds - lastMs >= 500)
                                {
                                    lastMs = sw.ElapsedMilliseconds;
                                    if (total > 0) item.Percent = Math.Min(80, got * 80.0 / total);
                                    say.Say("Se descarcă Calibre de pe GitHub: " + DownloadItem.FormatSize(got) + (total > 0 ? " din " + DownloadItem.FormatSize(total) : "") + "…");
                                }
                            }
                        }
                    }
                    say.Say("Verific arhiva (SHA-256)…");
                    if (Sha256(file) != sha) throw new Exception("arhiva descărcată nu are amprenta publicată (SHA-256)");
                    item.Log("SHA-256 verificat: " + sha);
                    item.Percent = 85;
                    say.Say("Despachetez Calibre…");
                    string dest = LocalCalibreDir, stage = dest + ".nou";
                    if (Directory.Exists(stage)) Directory.Delete(stage, true);
                    Directory.CreateDirectory(stage);
                    string o = null;
                    int code = await Task.Run(() => Platform.Run("tar", "-xJf " + Platform.Quote(file) + " -C " + Platform.Quote(stage), out o, 600000), ct).ConfigureAwait(false);
                    if (code != 0) { try { Directory.Delete(stage, true); } catch { } throw new Exception("arhiva nu s-a putut despacheta (tar, cod " + code + "): " + Shorten((o ?? "").Trim(), 160)); }
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    Directory.Move(stage, dest);
                }
                finally { try { if (File.Exists(file)) File.Delete(file); } catch { } }
            }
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
