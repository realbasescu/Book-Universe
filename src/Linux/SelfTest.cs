#if LINUX
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MetadataDetector;

[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace BookDownloader
{
    /// <summary>
    /// Verificări pentru versiunea Linux (folosite la build și de oricine vrea să vadă ce merge pe calculatorul lui):
    ///   book-downloader --selftest DIR   verifică OCR, dicționarele, conversiile, harta, browserul intern, scanarea etc.
    ///   book-downloader --tour DIR       deschide aplicația, trece prin toate paginile și salvează capturi de ecran
    /// Nu caută și nu descarcă nimic din biblioteci sau magazine.
    /// </summary>
    public static class LinuxSelfTest
    {
        /// <summary>Versiunea Windows din care e făcută această versiune Linux.</summary>
        public const string BasedOnWindows = "1.9.0";

        public static bool Handle(string[] args)
        {
            if (args == null || args.Length == 0) return false;
            string mode = args[0];
            if (mode != "--selftest" && mode != "--tour" && mode != "--version" && mode != "--install-calibre" && mode != "--typing") return false;
            if (mode == "--typing")
            {
                // tastarea diacriticelor: X11 (aranjamentul tastaturii) → Mono → TextBox
                Theme.Init();
                var f = new Form { Text = "Book Downloader – test tastare", Size = new Size(700, 200), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
                LinuxKeyboard.Install();
                var tb = new TextBox { Dock = DockStyle.Top, Font = new Font(FontFamily.GenericSansSerif, 14f) };
                f.Controls.Add(tb);
                string result = null;
                f.Shown += async (s, e) =>
                {
                    result = await TypeInto(tb);
                    f.Close();
                };
                Application.Run(f);
                Console.WriteLine("XIM=" + (Environment.GetEnvironmentVariable("MONO_WINFORMS_XIM_STYLE") ?? "(implicit)") + " · " + result);
                Environment.ExitCode = result != null && result.StartsWith("OK", StringComparison.Ordinal) ? 0 : 1;
                return true;
            }
            if (mode == "--install-calibre")
            {
                // instalarea Calibre exact ca din aplicație (arhiva oficială în ~/.local/share/BookDownloader/calibre)
                Http.Init();
                var item = new DownloadItem { Name = "Calibre", IsConversion = true };
                string err = null;
                try { Converter.InstallCalibre(item, CancellationToken.None).GetAwaiter().GetResult(); }
                catch (Exception ex) { err = Http.Inner(ex).Message; }
                Console.WriteLine(item.LogText());
                Console.WriteLine(err == null ? "Calibre: " + Converter.FindCalibre() : "EROARE: " + err);
                Environment.ExitCode = err == null && Converter.FindCalibre() != null ? 0 : 1;
                return true;
            }
            if (mode == "--version")
            {
                Console.WriteLine("Book Downloader pentru Linux " + Updater.CurrentVersion.ToString(3) + " (din versiunea Windows " + BasedOnWindows + ")");
                return true;
            }
            string dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "bookdownloader-test");
            Directory.CreateDirectory(dir);
            if (mode == "--selftest") { Environment.ExitCode = RunSelfTest(dir, args.Contains("--net")); return true; }
            Environment.ExitCode = RunTour(dir);
            return true;
        }

        // ================================================================== verificările
        sealed class Report
        {
            readonly StringBuilder sb = new StringBuilder();
            public int Failed;
            readonly string file;
            public Report(string file) { this.file = file; }
            public void Line(string s) { Console.WriteLine(s); sb.AppendLine(s); File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false)); }
            public void Check(string name, Func<string> test, bool critical = true)
            {
                var sw = Stopwatch.StartNew();
                string r;
                try { r = test(); }
                catch (Exception ex) { r = "FAIL " + ex.GetType().Name + ": " + ex.Message + " @ " + (ex.StackTrace ?? "").Split('\n').FirstOrDefault(); }
                if (r == null) r = "OK";
                if (r.StartsWith("FAIL", StringComparison.Ordinal) && critical) Failed++;
                Line(string.Format("[{0}] {1} ({2} ms){3}", r.StartsWith("FAIL") ? (critical ? "FAIL" : "WARN") : r.StartsWith("SKIP") ? "SKIP" : "OK", name,
                    sw.ElapsedMilliseconds, r == "OK" ? "" : " — " + r));
            }
        }

        static string Fail(string why) { return "FAIL " + why; }

        static int RunSelfTest(string dir, bool net)
        {
            var rep = new Report(Path.Combine(dir, "selftest.txt"));
            Environment.SetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER", null);
            rep.Line("Book Downloader " + Updater.CurrentVersion.ToString(3) + " (Linux) — " + Platform.DistroName);
            var mono = Type.GetType("Mono.Runtime");
            string monoVer = mono != null ? System.Convert.ToString(mono.GetMethod("GetDisplayName", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null)) : "?";
            rep.Line("Mono " + monoVer + " · " + Environment.OSVersion + " · manager de pachete: " + LinuxPackages.Detect());
            rep.Line("Folderul Descărcări: " + Platform.DownloadsDir + " · date: " + AppSettings.Dir);
            foreach (var t in new[] { "tesseract", "pdftoppm", "pdfinfo", "ebook-convert", "ddjvu", "zenity", "kdialog", "xdg-open", "pkexec", "clamscan" })
                rep.Line("  " + t + ": " + (Platform.Which(t) ?? "—"));
            rep.Line("  browser intern: " + (PageRenderer.Browser ?? "—") + " · Calibre: " + (Converter.FindCalibre() ?? "—"));

            Http.Init();
            LanguagePacks.Init();
            Theme.Init();
            rep.Check("Fonturi", () =>
            {
                rep.Line("    UI: " + Theme.UI.Name + " · titluri: " + Theme.H1.Name + " · mono: " + Theme.Mono.Name + " · iconițe: " + Theme.Icons.Name);
                LinuxMonoColors.Apply();
                rep.Line("    culori Mono: Control=" + SystemColors.Control.ToArgb().ToString("X8") + " ScrollBar=" + SystemColors.ScrollBar.ToArgb().ToString("X8") +
                    " (tema: " + Theme.Surface2.ToArgb().ToString("X8") + ", " + Theme.Bg.ToArgb().ToString("X8") + ") prin " + LinuxMonoColors.Method);
                return Theme.Icons.Name == "Book Downloader Icons" ? null : Fail("fontul de iconițe nu e instalat (" + Theme.Icons.Name + ")");
            });

            string pdf = Path.Combine(dir, "Enigma Otiliei - scanat.pdf");
            rep.Check("PDF scanat de test (System.Drawing / libgdiplus)", () => { MakeScannedPdf(pdf); return File.Exists(pdf) ? null : Fail("nu s-a creat"); });
            rep.Check("PdfOcr.IsScanned", () => PdfOcr.IsScanned(pdf) ? null : Fail("PDF-ul nu pare scanat"));
            rep.Check("Poppler: număr de pagini", () => { string e; int n = LinuxPdf.PageCount(pdf, out e); return n == 2 ? null : Fail(n + " pagini " + e); });
            rep.Check("Poppler: desenarea paginilor", () =>
            {
                string e;
                int pc;
                var imgs = LinuxPdf.RenderPages(pdf, new[] { 0, 1 }, Path.Combine(dir, "pagini"), out pc, out e);
                int w, h;
                return imgs.Count == 2 && LinuxPdf.PngSize(imgs[0], out w, out h) && w == 1800 ? null : Fail(imgs.Count + " imagini " + e);
            });
            rep.Check("Tesseract: limbi", () =>
            {
                var l = TesseractOcr.InstalledLanguages();
                rep.Line("    Tesseract: " + (TesseractOcr.Exe ?? "—") + " · limbi: " + string.Join(", ", l));
                return l.Contains("ro") && l.Contains("en") ? null : Fail("lipsesc ro/en");
            });
            rep.Check("PdfOcr.Available + HasRomanian", () => PdfOcr.Available && PdfOcr.HasRomanian ? null : Fail("Available=" + PdfOcr.Available + " ro=" + PdfOcr.HasRomanian));

            rep.Check("Conversie OCR: PDF scanat → DOCX", () => { string o; return Convert(pdf, "docx", ConvertEngine.WindowsOcr, dir, out o) ?? CheckZip(o, "word/document.xml", "apostoli"); });
            rep.Check("Conversie OCR: PDF scanat → EPUB", () => { string o; return Convert(pdf, "epub", ConvertEngine.WindowsOcr, dir, out o) ?? CheckZip(o, null, "apostoli"); });
            rep.Check("Conversie OCR: PDF scanat → TXT (diacritice)", () =>
            {
                string o;
                var r = Convert(pdf, "txt", ConvertEngine.WindowsOcr, dir, out o);
                if (r != null) return r;
                string t = File.ReadAllText(o);
                rep.Line("    text: " + t.Replace("\n", " ⏎ ").Substring(0, Math.Min(240, t.Length)));
                string lt = t.ToLowerInvariant();
                return lt.Contains("călinescu") && lt.Contains("bucurești") && lt.Contains("sfinții") && lt.Contains("seară") ? null : Fail("lipsesc diacriticele / cuvintele așteptate");
            });

            if (SpellLexicon.SystemDictionary("ro") == null && !LanguagePacks.DictInstalled("ro"))
                rep.Check("Dicționar ro descărcat (distribuția nu are hunspell-ro; ca „Instalează din sistem”)", () =>
                {
                    LanguagePacks.DownloadDictionary("ro", null, CancellationToken.None).Wait();
                    return LanguagePacks.DictInstalled("ro") ? null : Fail("nu s-a descărcat");
                });
            rep.Check("Detectarea datelor cărții (OCR + analiză)", () =>
            {
                using (var w = new WinRtPdfOcrWorker())
                {
                    var doc = DocumentReader.Read(pdf, OcrMode.Auto, w, 3, 2);
                    var md = MetadataAnalyzer.Analyze(doc, null, "");
                    rep.Line("    titlu: " + md.Title + " · autori: " + string.Join("; ", md.Authors) + " · an: " + md.Year + " · limba OCR: " + doc.OcrLanguage);
                    return md.Title.IndexOf("Enigma", StringComparison.OrdinalIgnoreCase) >= 0 ? null : Fail("titlul nu a fost găsit");
                }
            });

            rep.Check("Dicționar Hunspell ro (din sistem sau descărcat)", () =>
            {
                string aff = SpellLexicon.SystemDictionary("ro");
                rep.Line("    " + (aff ?? "descărcat: " + LanguagePacks.DictInstalled("ro")));
                if (aff == null && !LanguagePacks.DictInstalled("ro")) return Fail("lipsește dicționarul ro");
                return SpellLexicon.IsCorrect("ro", "carte") == true && SpellLexicon.IsCorrect("ro", "cartee") == false ? null : Fail("verificarea cuvintelor nu merge");
            });

            if (net)
            {
                rep.Check("HTTPS (TLS) către GitHub", () =>
                {
                    using (var c = new HttpClient())
                    {
                        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader-selftest");
                        var r = c.SendAsync(Http.GitHubApi("https://api.github.com/repos/" + Updater.Repo)).Result;
                        return r.IsSuccessStatusCode ? null : Fail("HTTP " + (int)r.StatusCode);
                    }
                });
                rep.Check("Dicționar de rezervă descărcat (it, release-ul aplicației)", () =>
                {
                    LanguagePacks.DownloadDictionary("it", null, CancellationToken.None).Wait();
                    return LanguagePacks.DictInstalled("it") && SpellLexicon.IsCorrect("it", "libro") == true ? null : Fail("nu se folosește");
                });
                rep.Check("Limbă Tesseract descărcată (fr, tessdata_fast)", () =>
                {
                    LanguagePacks.DownloadTessLanguage("fr", null, CancellationToken.None).Wait();
                    TesseractOcr.Refresh();
                    return TesseractOcr.Has("fr") && !TesseractOcr.FromSystem("fr") ? null : Fail("nu se vede");
                });
                rep.Check("Verificarea actualizărilor (release-uri linux-v*)", () =>
                {
                    var u = Updater.CheckAsync(new Version(0, 0, 1), CancellationToken.None).Result;
                    rep.Line("    " + (u == null ? "niciun release Linux încă" : "ultima: " + u.Tag + " · " + u.InstallerName + " · sha " + u.Sha256));
                    return null;
                });
            }

            // conversii fără OCR
            string txt = Path.Combine(dir, "Text de test.txt");
            File.WriteAllText(txt, "Capitolul 1\n\nAcesta este un text de test, cu diacritice: ăâîșț ĂÂÎȘȚ.\n\nCapitolul 2\n\nAl doilea paragraf.\n", new UTF8Encoding(false));
            rep.Check("Conversie integrată TXT → EPUB", () => { string o; return Convert(txt, "epub", ConvertEngine.BuiltIn, dir, out o) ?? CheckZip(o, "META-INF/container.xml", "diacritice"); });
            string epub = Path.Combine(dir, "Text de test.epub");
            if (Converter.FindCalibre() != null)
            {
                rep.Check("Calibre: EPUB → MOBI", () => { string o; return Convert(epub, "mobi", ConvertEngine.Calibre, dir, out o) ?? (new FileInfo(o).Length > 1000 ? null : Fail("fișier gol")); });
                rep.Check("Calibre: EPUB → PDF", () => { string o; return Convert(epub, "pdf", ConvertEngine.Calibre, dir, out o) ?? (File.ReadAllText(o).StartsWith("%PDF") ? null : Fail("nu e PDF")); });
            }
            else rep.Line("[SKIP] Calibre nu e instalat");
            string djvu = Path.Combine(dir, "test.djvu");
            if (File.Exists(djvu) && Converter.FindDdjvu() != null)
                rep.Check("DjVuLibre: DJVU → PDF", () => { string o, e; return Convert(djvu, "pdf", ConvertEngine.DjVuLibre, dir, out o) ?? (LinuxPdf.PageCount(o, out e) >= 1 ? null : Fail("PDF ilizibil " + e)); });
            else rep.Line("[SKIP] DjVuLibre sau test.djvu lipsește");

            rep.Check("Scanarea calculatorului (PcScanner)", () =>
            {
                var res = PcScanner.Scan(new[] { dir }, Path.Combine(dir, "nimic"), true, false, (a, b, c) => { }, CancellationToken.None);
                rep.Line("    găsite: " + string.Join(", ", res.Select(r => Path.GetFileName(r.FullPath))));
                return res.Count >= 2 ? null : Fail(res.Count + " fișiere");
            });

            rep.Check("Export Excel (.xlsx)", () =>
            {
                string x = Path.Combine(dir, "biblioteca.xlsx");
                var md = new DetectedMetadata { Title = "Enigma Otiliei", FileName = "a.pdf", Extension = "pdf" };
                md.Authors.Add("George Călinescu");
                XlsxExporter.Export(x, new List<DetectedMetadata> { md });
                return CheckZip(x, "xl/workbook.xml", null);
            });

            rep.Check("Sursa descărcării în xattr (user.xdg.origin.url)", () =>
            {
                string f = Path.Combine(Platform.Home, ".bookdownloader-xattr-test");
                File.WriteAllText(f, "x");
                FileSafety.MarkFromInternet(f, "https://example.org/carte.pdf?x=1");
                string v = Platform.GetXattr(f, "user.xdg.origin.url");
                File.Delete(f);
                return v == "https://example.org/carte.pdf" ? null : Fail("citit: „" + v + "”");
            }, false);

            rep.Check("Sniff: tipul real al fișierelor", () =>
                FileSafety.ExtensionFor(pdf) == "pdf" && FileSafety.ExtensionFor(epub) == "epub" ? null : Fail("greșit"));

            rep.Check("Trimiterea pe telefon: legătură criptată, cod, fișier identic", () => CheckTransfer(pdf, dir));
            rep.Check("Trimiterea cu cod QR: pagina și descărcarea", () =>
            {
                using (var sv = new ShareServer(new List<TransferFile> { TransferFile.From(pdf, new Dictionary<string, object> { { "title", "Enigma Otiliei" } }) }))
                using (var wc = new WebClient { Encoding = Encoding.UTF8, Proxy = null })
                {
                    string html = wc.DownloadString(sv.Url("127.0.0.1"));
                    var m = System.Text.RegularExpressions.Regex.Match(html, "href=\"([^\"]+)\"");
                    if (!m.Success || !html.Contains("Enigma Otiliei")) return Fail("pagina nu are linkul");
                    rep.Line("    adrese locale: " + string.Join(", ", ShareServer.LocalAddresses().Select(a => a.Key + " (" + a.Value + ")")));
                    return wc.DownloadData("http://127.0.0.1:" + sv.Port + m.Groups[1].Value).SequenceEqual(File.ReadAllBytes(pdf)) ? null : Fail("fișierul descărcat diferă");
                }
            });
            rep.Line("  trimitere Bluetooth: " + (new[] { "bluetooth-sendto", "blueman-sendto", "bluedevil-sendfile" }.Select(Platform.Which).FirstOrDefault(x => x != null) ?? "—") + " · e-mail: " + (Platform.Which("xdg-email") ?? "—"));

            // ---- partea grafică: harta și browserul intern au nevoie de bucla de mesaje
            RunUi(rep, dir, net);
            rep.Line(rep.Failed == 0 ? "REZULTAT: totul a mers" : "REZULTAT: " + rep.Failed + " verificări au eșuat");
            return rep.Failed == 0 ? 0 : 1;
        }

        static void RunUi(Report rep, string dir, bool net)
        {
            Environment.SetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER", "1");
            var form = new Form { Text = "selftest", Size = new Size(900, 600), ShowInTaskbar = false };
            var map = new MapView { Dock = DockStyle.Fill };
            form.Controls.Add(map);
            var got = new List<string>();
            map.Message += m => { object t; lock (got) got.Add(m.TryGetValue("type", out t) ? System.Convert.ToString(t) : "?"); };
            form.Shown += async (s, e) =>
            {
                await Task.Delay(300);
                rep.Check("Harta: serverul local și pagina", () =>
                {
                    map.Start();
                    if (map.Error != null) return Fail(map.Error);
                    using (var c = new HttpClient())
                    {
                        string html = c.GetStringAsync(map.Url).Result;
                        if (!html.Contains("window.chrome.webview")) return Fail("lipsește legătura cu aplicația");
                        if (!html.Contains("osm/{z}/{x}/{y}.png")) return Fail("plăcile nu trec prin aplicație");
                        var root = map.Url.Substring(0, map.Url.LastIndexOf('/') + 1);
                        foreach (var a in new[] { "leaflet.js", "maplibre-gl.js", "leaflet.css", "icons.ttf" })
                            if (!c.GetAsync(root + a).Result.IsSuccessStatusCode) return Fail(a + " lipsește");
                        var bad = c.GetAsync(map.Url.Replace(root, root.Substring(0, root.Length - 5) + "zzzz/")).Result;
                        if ((int)bad.StatusCode != 404) return Fail("adresa fără cod secret răspunde " + (int)bad.StatusCode);
                    }
                    return null;
                });
                // mesajele: pagina → aplicație → pagina
                string pollResult = null;
                try
                {
                    var root = map.Url.Substring(0, map.Url.LastIndexOf('/') + 1);
                    using (var c = new HttpClient())
                    {
                        await c.PostAsync(root + "msg?c=test", new StringContent("{\"type\":\"ready\"}", Encoding.UTF8, "application/json"));
                        await Task.Delay(400);
                        map.Post(new Dictionary<string, object> { { "type", "toast" }, { "text", "salut" } });
                        pollResult = await c.GetStringAsync(root + "poll?c=test");
                    }
                }
                catch (Exception ex) { pollResult = "eroare: " + ex.Message; }
                rep.Check("Harta: mesaje în ambele sensuri", () =>
                {
                    lock (got) if (!got.Contains("ready")) return Fail("aplicația nu a primit „ready”");
                    return pollResult != null && pollResult.Contains("salut") ? null : Fail("pagina nu a primit mesajul: " + pollResult);
                });

                if (PageRenderer.Browser != null)
                {
                    PageRenderer.Attach(form);
                    Environment.SetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER", null);
                    string page = Path.Combine(dir, "js.html");
                    File.WriteAllText(page, "<html><body><div id=x>static</div><script>setTimeout(function(){document.getElementById('x').textContent='GENERAT-DE-JS';},300)</script></body></html>");
                    HttpResult r = null;
                    try { r = await PageRenderer.Render(new Uri(page).AbsoluteUri, new[] { "generat" }, CancellationToken.None, TimeSpan.FromSeconds(30)); }
                    catch (Exception ex) { r = new HttpResult { Error = ex.Message }; }
                    rep.Check("Browserul intern (" + Path.GetFileName(PageRenderer.Browser) + " headless)", () =>
                        r.Ok && r.Body.Contains("GENERAT-DE-JS") ? null : Fail(r.Error ?? "conținutul JS lipsește"), false);
                    if (net)
                    {
                        // harta completă, desenată de Chromium: pagina, datele librăriilor și câteva plăci OpenStreetMap
                        string shot = Path.Combine(dir, "harta-chromium.png");
                        string o = "";
                        int code = await Task.Run(() => Platform.Run(PageRenderer.Browser, "--headless=new --disable-gpu --no-first-run --hide-scrollbars --window-size=1280,860 " +
                            "--user-data-dir=" + Platform.Quote(Path.Combine(dir, "chromium-harta")) + " --timeout=30000 --screenshot=" + Platform.Quote(shot) + " " + Platform.Quote(map.Url), out o, 90000));
                        rep.Check("Harta desenată în browser (captură)", () => File.Exists(shot) ? null : Fail("cod " + code + ": " + o.Trim().Split('\n').LastOrDefault()), false);
                    }
                }
                else rep.Line("[SKIP] Niciun Chromium/Chrome: browserul intern e oprit (aplicația merge cu cereri simple)");
                form.Close();
            };
            Application.Run(form);
        }

        static string Convert(string input, string to, ConvertEngine engine, string dir, out string output)
        {
            output = Path.Combine(Path.GetDirectoryName(input), Path.GetFileNameWithoutExtension(input) + "." + to);
            if (File.Exists(output)) File.Delete(output);
            var item = new DownloadItem { Name = Path.GetFileName(output), Folder = Path.GetDirectoryName(input), IsConversion = true, Target = to.ToUpperInvariant() };
            var opt = new ConvertOption { Ext = to, Engine = engine, Available = true };
            Converter.Run(item, input, opt, CancellationToken.None).Wait();
            if (item.FilePath != null && File.Exists(item.FilePath)) output = item.FilePath;
            if (!File.Exists(output)) return Fail("rezultatul lipsește (" + item.State + ": " + item.Detail + ")");
            return null;
        }

        /// <summary>Tastează cu xdotool (ca de la tastatură) în câmp și compară ce a ajuns în el.</summary>
        static async Task<string> TypeInto(TextBox box)
        {
            const string want = "Călinescu șțâîă ȘȚ";
            box.Focus();
            box.Text = "";
            await Task.Delay(500);
            string o = null;
            // BOOKDOWNLOADER_TYPE_CMD: comanda care apasă tastele (ex. tastele fizice cu XTest, pe aranjamentul românesc)
            string cmd = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_TYPE_CMD");
            int code = await Task.Run(() => string.IsNullOrEmpty(cmd)
                ? Platform.Run("xdotool", "type --delay 120 " + Platform.Quote(want), out o, 40000)
                : Platform.Run("sh", "-c " + Platform.Quote(cmd), out o, 40000));
            await Task.Delay(1000);
            Application.DoEvents();
            string got = box.Text;
            if (got == want) return "OK (" + got + ", filtru: " + LinuxKeyboard.Inserted + ")";
            return "DIFERIT (filtru: " + LinuxKeyboard.Inserted + ") — primit „" + got + "” [" + string.Join(" ", got.Select(c => ((int)c).ToString("X4"))) + "] tastare: cod " + code + " " + (o ?? "").Trim();
        }

        static string CheckZip(string file, string entry, string mustContain)
        {
            using (var z = new ZipArchive(File.OpenRead(file), ZipArchiveMode.Read))
            {
                if (entry != null && z.GetEntry(entry) == null) return Fail("lipsește " + entry);
                if (mustContain == null) return null;
                foreach (var e in z.Entries)
                {
                    if (!(e.FullName.EndsWith(".xml") || e.FullName.EndsWith("html") || e.FullName.EndsWith(".txt"))) continue;
                    using (var r = new StreamReader(e.Open(), Encoding.UTF8))
                        if (r.ReadToEnd().ToLowerInvariant().Contains(mustContain.ToLowerInvariant())) return null;
                }
                return Fail("textul „" + mustContain + "” lipsește");
            }
        }

        /// <summary>Un PDF ca de la scaner: două pagini care sunt doar imagini JPEG (fără text), cu text românesc.</summary>
        static void MakeScannedPdf(string path)
        {
            var pages = new List<byte[]>();
            var texts = new[]
            {
                new[] { "GEORGE CĂLINESCU", "", "ENIGMA OTILIEI", "", "roman", "", "", "", "EDITURA MINERVA", "București, 1985" },
                new[] { "CAPITOLUL I", "", "Într-o seară de la începutul lui iulie", "1909, cu puțin înainte de ora zece, un", "tânăr de vreo optsprezece ani, îmbrăcat în", "uniformă de licean, intră în strada Antim,", "venind dinspre strada Sfinții Apostoli, cu", "un soi de geamantan în mână, nu prea mare,", "dar desigur foarte greu, fiindcă, atunci când", "obosea, îl trecea dintr-o mână într-alta." }
            };
            foreach (var lines in texts)
            {
                using (var bmp = new Bitmap(1275, 1650))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(250, 248, 240));
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    using (var big = new Font(PickSerif(), 30f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var body = new Font(PickSerif(), 34f, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        float y = 220;
                        for (int i = 0; i < lines.Length; i++)
                        {
                            var f = lines == texts[0] && (i == 2) ? new Font(PickSerif(), 64f, FontStyle.Bold, GraphicsUnit.Pixel) : (lines == texts[0] ? big : body);
                            var sz = g.MeasureString(lines[i], f);
                            float x = lines == texts[0] ? (bmp.Width - sz.Width) / 2 : 150;
                            g.DrawString(lines[i], f, Brushes.Black, x, y);
                            y += Math.Max(sz.Height, 40) + 14;
                            if (f != big && f != body) f.Dispose();
                        }
                    }
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Jpeg);
                        pages.Add(ms.ToArray());
                    }
                }
            }
            // PDF minimal: catalog, pagini, câte o imagine pe pagină
            var objs = new List<byte[]>();
            Func<string, byte[]> A = s => Encoding.ASCII.GetBytes(s);
            int n = pages.Count;
            objs.Add(A("<< /Type /Catalog /Pages 2 0 R >>"));
            objs.Add(A("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(i => (3 + i * 3) + " 0 R")) + "] /Count " + n + " >>"));
            for (int i = 0; i < n; i++)
            {
                int pg = 3 + i * 3, im = pg + 1, ct = pg + 2;
                objs.Add(A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im0 " + im + " 0 R >> >> /Contents " + ct + " 0 R >>"));
                var jpg = pages[i];
                var head = A("<< /Type /XObject /Subtype /Image /Width 1275 /Height 1650 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpg.Length + " >>\nstream\n");
                objs.Add(head.Concat(jpg).Concat(A("\nendstream")).ToArray());
                var cs = "q 612 0 0 792 0 0 cm /Im0 Do Q";
                objs.Add(A("<< /Length " + cs.Length + " >>\nstream\n" + cs + "\nendstream"));
            }
            using (var fs = File.Create(path))
            {
                var offsets = new List<long>();
                Action<byte[]> W = b => fs.Write(b, 0, b.Length);
                W(A("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n"));
                for (int i = 0; i < objs.Count; i++)
                {
                    offsets.Add(fs.Position);
                    W(A((i + 1) + " 0 obj\n")); W(objs[i]); W(A("\nendobj\n"));
                }
                long xref = fs.Position;
                var sb = new StringBuilder("xref\n0 " + (objs.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var o in offsets) sb.Append(o.ToString("D10") + " 00000 n \n");
                sb.Append("trailer\n<< /Size " + (objs.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                W(A(sb.ToString()));
            }
        }

        static string PickSerif()
        {
            foreach (var n in new[] { "DejaVu Serif", "Noto Serif", "Liberation Serif", "FreeSerif" })
                using (var f = new Font(n, 10f)) if (f.Name == n) return n;
            return FontFamily.GenericSerif.Name;
        }

        // ================================================================== turul cu capturi de ecran
        /// <summary>Trimite un fișier prin protocolul telefonului către un receptor din același proces, prin rețeaua locală.</summary>
        static string CheckTransfer(string file, string dir)
        {
            var pc = new TransferPeers(Path.Combine(dir, "peers-pc.json"));
            var phone = new TransferPeers(Path.Combine(dir, "peers-telefon.json"));
            var li = new TcpListener(IPAddress.Loopback, 0);
            li.Start();
            string phoneCode = null, pcCode = null;
            var got = new MemoryStream();
            var recv = Task.Run(() =>
            {
                using (var c = li.AcceptTcpClient())
                using (var l = new SecureLink(c.GetStream(), false))
                {
                    l.Handshake(phone.MyId, "Telefon", 0, 0, id => "");
                    phoneCode = l.Code;
                    l.Say(SecureLink.READY, new byte[0]);
                    while (true)
                    {
                        var f = l.Hear();
                        if (f.Key == SecureLink.FINISH) return;
                        if (f.Key == SecureLink.PIECE) got.Write(f.Value, 0, f.Value.Length);
                        if (f.Key == SecureLink.END) l.Say(SecureLink.DONE, new byte[0]);
                    }
                }
            });
            try
            {
                new PhoneSender { ConfirmCode = (n, c) => { pcCode = c; return true; } }.Send(PhoneFinder.Connect("127.0.0.1", ((IPEndPoint)li.LocalEndpoint).Port, 3000),
                    new FoundPhone { Name = "Telefon", Host = "127.0.0.1" }, new List<TransferFile> { TransferFile.From(file, null) }, pc, "Linux", CancellationToken.None);
                recv.Wait(10000);
            }
            finally { li.Stop(); }
            if (phoneCode == null || phoneCode != pcCode) return Fail("coduri diferite: " + phoneCode + " / " + pcCode);
            return got.ToArray().SequenceEqual(File.ReadAllBytes(file)) ? null : Fail("fișierul primit diferă");
        }

        static int RunTour(string dir)
        {
            Environment.SetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER", "1");
            Http.Init();
            LanguagePacks.Init();
            var settings = AppSettings.Load();
            settings.AutoUpdateMirrors = false;   // fără cereri către open-slum.org și oglinzi în teste
            Theme.Init();
            Theme.Apply(settings.Theme, false);
            ProviderStats.Load();
            var log = new StringBuilder();
            Action<string> say = s => { Console.WriteLine(s); log.AppendLine(s); File.WriteAllText(Path.Combine(dir, "tour.txt"), log.ToString()); };
            int errors = 0;
            Application.ThreadException += (s, e) => { errors++; say("EXCEPȚIE: " + e.Exception); };
            var main = new MainForm(settings) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(1360, 860) };
            var t = typeof(MainForm);
            Func<string, object> field = n => { var f = t.GetField(n, BindingFlags.NonPublic | BindingFlags.Instance); return f == null ? null : f.GetValue(main); };
            var showPage = t.GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance);
            LinuxWindow.SetClass(main);
            LinuxKeyboard.Install();
            int shot = 0;
            Func<string, Task> capture = async name =>
            {
                await Task.Delay(1200);
                Application.DoEvents();
                string file = Path.Combine(dir, (++shot).ToString("D2") + "-" + name + ".png");
                string imp = Platform.Which("import");
                string o;
                if (imp == null || Platform.Run(imp, "-window root " + Platform.Quote(file), out o, 20000) != 0)
                {
                    var f = Form.ActiveForm ?? main;
                    using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(file, ImageFormat.Png); }
                }
                say("captură: " + Path.GetFileName(file));
            };
            // dialog modal: se capturează și se închide singur
            Action<string, Action> dialog = (name, open) =>
            {
                var timer = new System.Windows.Forms.Timer { Interval = 1800 };
                timer.Tick += async (s, e) =>
                {
                    timer.Stop();
                    await capture(name);
                    var top = Application.OpenForms.Cast<Form>().LastOrDefault(x => x != main && x.Visible);
                    if (top != null) top.Close();
                    timer.Dispose();
                };
                timer.Start();
                try { open(); } catch (Exception ex) { errors++; say("EROARE dialog " + name + ": " + ex.Message); }
            };
            main.Shown += async (s, e) =>
            {
                try
                {
                    var pages = new[] { "Books", "Stores", "Map", "Articles", "Biblio", "Downloads", "Mirrors", "Settings" };
                    foreach (var p in pages)
                    {
                        var page = field("page" + p);
                        var nav = field("nav" + p);
                        showPage.Invoke(main, new[] { page, nav });
                        await capture(p.ToLowerInvariant());
                        if (p == "Books" && Platform.Which("xdotool") != null)
                        {
                            // tastarea diacriticelor de la tastatură (X11 → Mono → TextBox)
                            var q = field("txtQuery") as InputBox;
                            if (q != null)
                            {
                                say("tastare: " + await TypeInto(q.Box));
                                await capture("tastare");
                                q.Box.Text = "";
                            }
                            string wins;
                            if (Platform.Run("sh", "-c " + Platform.Quote("for w in $(xdotool search --name 'Book Downloader'); do xprop -id $w WM_CLASS; done"), out wins, 10000) == 0)
                                say("WM_CLASS: " + (wins ?? "").Trim().Replace("\n", " | "));
                        }
                        if (p == "Settings")
                        {
                            // pagina de setări e lungă: capturăm și partea de jos
                            var panel = page as ScrollableControl;
                            if (panel != null) foreach (Control c in panel.Controls) if (c is ScrollableControl) ((ScrollableControl)c).AutoScrollPosition = new Point(0, 4000);
                            await capture("settings-jos");
                        }
                    }
                    dialog("limbi", () => t.GetMethod("OpenLanguagesDialog", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(main, new object[] { new[] { "ro" } }));
                    await Task.Delay(2500);
                    string pdf = Directory.GetFiles(dir, "*.pdf").FirstOrDefault() ?? Directory.GetFiles(Path.GetDirectoryName(dir.TrimEnd('/')) ?? dir, "*.pdf", SearchOption.AllDirectories).FirstOrDefault();
                    if (pdf != null) dialog("converteste", () => t.GetMethod("ShowConvertDialog", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(main, new object[] { pdf }));
                    await Task.Delay(2500);
                    if (pdf != null)
                    {
                        // ferestrele de trimitere din meniul click-dreapta
                        var one = new List<TransferFile> { TransferFile.From(pdf, null) };
                        dialog("trimite-telefon", () => t.GetMethod("SendToPhoneApp", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(main, new object[] { one }));
                        await Task.Delay(1500);
                        dialog("trimite-qr", () => t.GetMethod("SendByQr", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(main, new object[] { one }));
                        await Task.Delay(1500);
                    }
                    // alte teme
                    // ca butonul „Temă” din aplicație (recolorează și controalele existente)
                    var applyTheme = t.GetMethod("ApplyTheme", BindingFlags.NonPublic | BindingFlags.Instance);
                    string firstTheme = Theme.Current.Key;
                    foreach (var key in new[] { "scihub", "neon", "terminal" })
                    {
                        applyTheme.Invoke(main, new object[] { key });
                        showPage.Invoke(main, new[] { field("pageBooks"), field("navBooks") });
                        await capture("tema-" + key);
                    }
                    applyTheme.Invoke(main, new object[] { firstTheme });
                    var map = field("mapView") as MapView;
                    say("harta: " + (map != null ? (map.Url ?? "nepornită") + (map.Error != null ? " eroare " + map.Error : "") : "—"));
                }
                catch (Exception ex) { errors++; say("EROARE tur: " + ex); }
                say(errors == 0 ? "TUR: fără erori" : "TUR: " + errors + " erori");
                main.Close();
            };
            Application.Run(main);
            string crash = Path.Combine(AppSettings.Dir, "crash.log");
            if (File.Exists(crash)) { say("crash.log:\n" + File.ReadAllText(crash)); errors++; }
            return errors == 0 ? 0 : 1;
        }
    }
}
#endif
