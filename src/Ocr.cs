using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    public class OcrLine { public int X, Y, W, H; public string Text; public int Right { get { return X + W; } } }
    public class OcrPage { public int Index, Width, Height; public List<OcrLine> Lines = new List<OcrLine>(); }
    public class OcrPara { public string Text; public bool Center, Heading; }

    /// <summary>
    /// Recunoașterea textului (OCR) din PDF-urile scanate, cu motorul inclus în Windows 10/11 (Windows.Media.Ocr):
    /// nimic de descărcat, iar limba română e de obicei deja instalată. Paginile se desenează cu Windows.Data.Pdf,
    /// în câteva procese PowerShell în paralel; din rândurile recunoscute se refac paragrafele cărții.
    /// </summary>
    public static class PdfOcr
    {
        // ------------------------------------------------------------------ ce e disponibil
        static string OcrDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "OCR"); } }

        static string PowerShellExe
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"); }
        }

        /// <summary>Limbile pentru care Windows are OCR (folderele din %WINDIR%\OCR, ex. „ro-ro”).</summary>
        public static string[] Languages()
        {
            if (Platform.IsLinux)
                return MetadataDetector.TesseractOcr.InstalledLanguages().Select(l => (MetadataDetector.SpellLexicon.PreferredTag(l) ?? l).ToLowerInvariant()).ToArray();
            try { return Directory.Exists(OcrDir) ? Directory.GetDirectories(OcrDir).Select(d => Path.GetFileName(d).ToLowerInvariant()).ToArray() : new string[0]; }
            catch { return new string[0]; }
        }

        public static bool Available
        {
            get
            {
                if (Platform.IsLinux) return MetadataDetector.LinuxPdf.Available && MetadataDetector.TesseractOcr.Installed && Languages().Length > 0;
                return Environment.OSVersion.Version.Major >= 10 && File.Exists(PowerShellExe) && Languages().Length > 0;
            }
        }

        public static bool HasRomanian { get { return Languages().Any(l => l.StartsWith("ro", StringComparison.Ordinal)); } }

        /// <summary>Limba OCR-ului: româna dacă e instalată, altfel o limbă cu alfabet latin, altfel ce are Windows.</summary>
        static string PickLanguage()
        {
            var langs = Languages();
            return langs.FirstOrDefault(l => l.StartsWith("ro", StringComparison.Ordinal))
                ?? langs.FirstOrDefault(l => l.StartsWith("en", StringComparison.Ordinal))
                ?? langs.FirstOrDefault(l => new[] { "fr", "it", "es", "de", "pt", "pl", "hu", "cs", "nl" }.Any(p => l.StartsWith(p, StringComparison.Ordinal)))
                ?? langs.FirstOrDefault() ?? "";
        }

        /// <summary>Comanda (cu drepturi de administrator) care adaugă limba română la OCR-ul din Windows (câțiva MB).</summary>
        public const string RomanianCapability = "Language.OCR~~~ro-RO~0.0.1.0";

        // ------------------------------------------------------------------ PDF scanat?
        static readonly Regex FontRx = new Regex(@"/Font\b|/BaseFont\b", RegexOptions.CultureInvariant);

        /// <summary>
        /// PDF-ul nu are text (doar imaginile paginilor scanate): nu are niciun font, nici în obiectele comprimate.
        /// La un PDF care nu se poate citi, răspunsul e „nu” (conversia obișnuită rămâne neschimbată).
        /// </summary>
        public static bool IsScanned(string pdf)
        {
            try
            {
                byte[] data = File.ReadAllBytes(pdf);
                string raw = Encoding.GetEncoding(28591).GetString(data);   // octet = caracter
                if (FontRx.IsMatch(raw)) return false;
                if (raw.IndexOf("/Image", StringComparison.Ordinal) < 0) return false;
                // fonturile pot sta în fluxuri de obiecte comprimate (/ObjStm)
                foreach (Match m in Regex.Matches(raw, @"/Type\s*/ObjStm[^>]*?>>\s*stream\r?\n", RegexOptions.CultureInvariant))
                {
                    int start = m.Index + m.Length;
                    int end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
                    if (end < 0 || end - start > 20000000) continue;
                    string text = Inflate(data, start, end - start);
                    if (text != null && FontRx.IsMatch(text)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        static string Inflate(byte[] data, int start, int length)
        {
            try
            {
                if (length < 3) return null;
                using (var ms = new MemoryStream(data, start + 2, length - 2))   // fără antetul zlib
                using (var z = new DeflateStream(ms, CompressionMode.Decompress))
                using (var r = new StreamReader(z, Encoding.GetEncoding(28591)))
                {
                    var buf = new char[4000000];
                    int n = r.ReadBlock(buf, 0, buf.Length);
                    return new string(buf, 0, n);
                }
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ recunoașterea
        const string Script = @"param([string]$pdf, [int]$first = 0, [int]$last = -1, [string]$lang = '', [string]$cover = '', [switch]$count)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
try {
  Add-Type -AssemblyName System.Runtime.WindowsRuntime
  $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
  $null = [Windows.Data.Pdf.PdfDocument, Windows.Foundation, ContentType = WindowsRuntime]
  $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
  $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
  $null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
  $null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
  $null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]
  $ext = [System.WindowsRuntimeSystemExtensions].GetMethods()
  $asOp = $ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
  $asAct = $ext | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1
  function Await($op, [type]$t) { $task = $asOp.MakeGenericMethod($t).Invoke($null, @($op)); $null = $task.Wait(-1); $task.Result }
  function AwaitA($op) { $task = $asAct.Invoke($null, @($op)); $null = $task.Wait(-1) }
  $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($pdf)) ([Windows.Storage.StorageFile])
  $doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
  if ($count) { 'COUNT ' + $doc.PageCount; exit 0 }
  if ($cover) {
    $page = $doc.GetPage(0)
    $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
    $opt.DestinationWidth = [uint32]900
    $opt.BitmapEncoderId = [Windows.Graphics.Imaging.BitmapEncoder]::JpegEncoderId
    $ms = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
    AwaitA ($page.RenderToStreamAsync($ms, $opt))
    $rd = New-Object Windows.Storage.Streams.DataReader ($ms.GetInputStreamAt(0))
    $n = Await ($rd.LoadAsync([uint32]$ms.Size)) ([uint32])
    $bytes = New-Object byte[] $n
    $rd.ReadBytes($bytes)
    [IO.File]::WriteAllBytes($cover, $bytes)
    'COVER'
    exit 0
  }
  $eng = $null
  if ($lang) { $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($lang)) }
  if (-not $eng) { $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
  if (-not $eng) { 'ERR Windows nu are nicio limbă instalată pentru recunoașterea textului'; exit 3 }
  'LANG ' + $eng.RecognizerLanguage.LanguageTag
  if ($last -lt 0 -or $last -ge $doc.PageCount) { $last = $doc.PageCount - 1 }
  for ($i = $first; $i -le $last; $i++) {
    $page = $doc.GetPage($i)
    $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
    $w = [Math]::Max(1400, [Math]::Min(2200, [int]($page.Size.Width * 3)))
    $opt.DestinationWidth = [uint32]$w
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
    }
    'END ' + $i
    $bmp.Dispose(); $ms.Dispose(); $page.Dispose()
  }
} catch { 'ERR ' + $_.Exception.Message; exit 2 }
";

        static async Task<List<string>> RunScript(string script, string args, Action<string> onLine, CancellationToken ct)
        {
            var errors = new List<string>();
            int code = await Converter.RunProcess(PowerShellExe, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Converter.Quote(script) + " " + args, line =>
            {
                if (line.StartsWith("ERR ", StringComparison.Ordinal)) lock (errors) errors.Add(line.Substring(4).Trim());
                else onLine(line);
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (code != 0 && errors.Count == 0) errors.Add("PowerShell a ieșit cu codul " + code);
            return errors;
        }

        /// <summary>
        /// Recunoaște textul tuturor paginilor (în paralel). Progresul merge în rândul din Descărcări, între 0 și „upTo” %.
        /// Dacă „coverJpg” nu e null, prima pagină se salvează și ca imagine (coperta).
        /// </summary>
        public static async Task<List<OcrPage>> Recognize(string pdf, string work, DownloadItem item, double upTo, string coverJpg, CancellationToken ct)
        {
            if (Platform.IsLinux) return await RecognizeLinux(pdf, work, item, upTo, coverJpg, ct).ConfigureAwait(false);
            string script = Path.Combine(work, "ocr.ps1");
            File.WriteAllText(script, Script, new UTF8Encoding(true));   // cu BOM: PowerShell 5 citește diacriticele corect

            int count = 0;
            var errs = await RunScript(script, "-count -pdf " + Converter.Quote(pdf), l =>
            {
                if (l.StartsWith("COUNT ", StringComparison.Ordinal)) int.TryParse(l.Substring(6).Trim(), out count);
            }, ct).ConfigureAwait(false);
            if (count <= 0) throw new Exception("Windows nu poate deschide PDF-ul" + (errs.Count > 0 ? ": " + errs[0] : ""));
            item.Log("OCR (Windows): " + count + " pagini");

            Task coverTask = coverJpg == null ? (Task)Task.FromResult(0)
                : RunScript(script, "-pdf " + Converter.Quote(pdf) + " -cover " + Converter.Quote(coverJpg), l => { }, ct);

            string lang = PickLanguage();
            int workers = Math.Max(1, Math.Min(Math.Min(6, Environment.ProcessorCount / 2), (count + 9) / 10));
            var pages = new OcrPage[count];
            int done = 0;
            string usedLang = null;
            var tasks = new List<Task<List<string>>>();
            for (int w = 0; w < workers; w++)
            {
                int first = (int)((long)count * w / workers), last = (int)((long)count * (w + 1) / workers) - 1;
                if (last < first) continue;
                OcrPage cur = null;
                tasks.Add(RunScript(script, "-pdf " + Converter.Quote(pdf) + " -first " + first + " -last " + last + (lang.Length > 0 ? " -lang " + lang : ""), l =>
                {
                    if (l.StartsWith("L ", StringComparison.Ordinal) && cur != null)
                    {
                        int tab = l.IndexOf('\t');
                        if (tab < 0) return;
                        var n = l.Substring(2, tab - 2).Split(' ');
                        int x, y, ww, h;
                        if (n.Length < 4 || !int.TryParse(n[0], out x) || !int.TryParse(n[1], out y) || !int.TryParse(n[2], out ww) || !int.TryParse(n[3], out h)) return;
                        string text = l.Substring(tab + 1).Trim();
                        if (text.Length > 0) cur.Lines.Add(new OcrLine { X = x, Y = y, W = ww, H = h, Text = text });
                    }
                    else if (l.StartsWith("PAGE ", StringComparison.Ordinal))
                    {
                        var n = l.Substring(5).Split(' ');
                        int i, pw, ph;
                        if (n.Length >= 3 && int.TryParse(n[0], out i) && int.TryParse(n[1], out pw) && int.TryParse(n[2], out ph) && i >= 0 && i < count)
                            cur = new OcrPage { Index = i, Width = pw, Height = ph };
                    }
                    else if (l.StartsWith("END ", StringComparison.Ordinal) && cur != null)
                    {
                        pages[cur.Index] = cur;
                        cur = null;
                        int d = Interlocked.Increment(ref done);
                        item.Percent = Math.Min(upTo, d * upTo / count);
                        item.Detail = "Recunosc textul paginilor scanate (OCR): " + d + " din " + count + "…";
                        item.Notify();
                    }
                    else if (l.StartsWith("LANG ", StringComparison.Ordinal)) usedLang = l.Substring(5).Trim();
                }, ct));
            }
            var all = await Task.WhenAll(tasks).ConfigureAwait(false);
            try { await coverTask.ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { }
            ct.ThrowIfCancellationRequested();
            if (usedLang != null) item.Log("OCR: limba " + usedLang);
            var missing = pages.Count(p => p == null);
            if (missing == count)
                throw new Exception("recunoașterea textului a eșuat" + (all.SelectMany(x => x).Any() ? ": " + all.SelectMany(x => x).First() : ""));
            if (missing > 0) item.Log("OCR: " + missing + " pagini nu s-au putut citi");
            return pages.Where(p => p != null).ToList();
        }

        /// <summary>
        /// Linux: paginile se desenează cu Poppler (pdftoppm) și se recunosc cu Tesseract, câteva în paralel;
        /// rezultatul are aceeași formă ca pe Windows (rânduri cu poziții), deci paragrafele se refac la fel.
        /// </summary>
        static async Task<List<OcrPage>> RecognizeLinux(string pdf, string work, DownloadItem item, double upTo, string coverJpg, CancellationToken ct)
        {
            string err;
            int count = MetadataDetector.LinuxPdf.PageCount(pdf, out err);
            if (count <= 0) throw new Exception("Poppler nu poate deschide PDF-ul" + (err.Length > 0 ? ": " + err : ""));
            string langs = MetadataDetector.TesseractOcr.LangArg("ro", "en") ?? MetadataDetector.TesseractOcr.LangArg(MetadataDetector.TesseractOcr.InstalledLanguages().ToArray());
            if (langs == null) throw new Exception("Tesseract nu are nicio limbă instalată");
            item.Log("OCR (Tesseract, " + langs + "): " + count + " pagini");
            string dir = Path.Combine(work, "ocr-pagini");
            Directory.CreateDirectory(dir);
            if (coverJpg != null)
            {
                string e2;
                string c = MetadataDetector.LinuxPdf.RenderPage(pdf, 0, Path.Combine(dir, "coperta"), 900, true, out e2);
                if (c != null) { try { if (File.Exists(coverJpg)) File.Delete(coverJpg); File.Move(c, coverJpg); } catch { } }
            }
            int workers = Math.Max(1, Math.Min(Math.Min(6, Environment.ProcessorCount / 2), (count + 9) / 10));
            var pages = new OcrPage[count];
            int done = 0, next = -1;
            string firstError = null;
            var tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
                tasks.Add(Task.Run(() =>
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int i = Interlocked.Increment(ref next);
                        if (i >= count) return;
                        string e;
                        string img = MetadataDetector.LinuxPdf.RenderForOcr(pdf, i, Path.Combine(dir, "p" + i), out e);
                        if (img != null)
                        {
                            var sample = MetadataDetector.TesseractOcr.Recognize(img, langs, i, out e);
                            try { File.Delete(img); } catch { }
                            if (sample != null)
                            {
                                var pg = new OcrPage { Index = i, Width = sample.PageWidth, Height = sample.PageHeight };
                                foreach (var l in sample.Lines)
                                    if (!string.IsNullOrEmpty(l.Text)) pg.Lines.Add(new OcrLine { X = (int)l.X, Y = (int)l.Y, W = (int)l.Width, H = (int)l.Height, Text = l.Text });
                                pages[i] = pg;
                            }
                        }
                        if (pages[i] == null && !string.IsNullOrEmpty(e)) Interlocked.CompareExchange(ref firstError, e, null);
                        int d = Interlocked.Increment(ref done);
                        item.Percent = Math.Min(upTo, d * upTo / pages.Length);
                        item.Detail = "Recunosc textul paginilor scanate (OCR): " + d + " din " + pages.Length + "…";
                        item.Notify();
                    }
                }, ct));
            await Task.WhenAll(tasks).ConfigureAwait(false);
            try { Directory.Delete(dir, true); } catch { }
            ct.ThrowIfCancellationRequested();
            int missing = pages.Count(p => p == null);
            if (missing == pages.Length) throw new Exception("recunoașterea textului a eșuat" + (firstError != null ? ": " + firstError : ""));
            if (missing > 0) item.Log("OCR: " + missing + " pagini nu s-au putut citi");
            return pages.Where(p => p != null).ToList();
        }

        // ------------------------------------------------------------------ din rânduri, paragrafe
        static readonly Regex OnlyNumber = new Regex(@"^[\s\-–—.·•*]*([0-9]{1,4}|[ivxlcdm]{1,7})[\s\-–—.·•*]*$", RegexOptions.IgnoreCase);
        static readonly Regex DialogStart = new Regex(@"^[\-–—―]\s");
        static readonly HashSet<string> KeepHyphenBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "într", "dintr", "printr", "pentru", "despre", "după", "către", "sub", "ce", "de", "nu", "cu", "să", "sa", "se", "te", "ne", "le", "vă", "va", "mi", "ți", "ţi", "și", "şi", "îi", "îl", "o" };

        static double Pct(List<int> v, double p)
        {
            if (v.Count == 0) return 0;
            v.Sort();
            return v[Math.Max(0, Math.Min(v.Count - 1, (int)Math.Round((v.Count - 1) * p)))];
        }

        static string Norm(string s) { return Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}]", ""); }

        /// <summary>Paragrafele cărții: fără antete repetate și numere de pagină, cu rândurile unite și despărțirile în silabe refăcute.</summary>
        public static List<OcrPara> Paragraphs(List<OcrPage> pages, bool skipFirstPage)
        {
            // 1. antetele (titlul cărții sau al capitolului, repetat sus pe pagini) și numerele de pagină
            var headerCount = new Dictionary<string, int>();
            foreach (var p in pages)
                foreach (var l in p.Lines.Where(l => l.Y < p.Height * 0.09 || l.Y > p.Height * 0.92))
                {
                    string k = Norm(l.Text);
                    if (k.Length < 3) continue;
                    int c; headerCount.TryGetValue(k, out c); headerCount[k] = c + 1;
                }
            int repeat = Math.Max(3, pages.Count / 12);

            var paras = new List<OcrPara>();
            OcrPara cur = null;
            OcrLine prev = null;
            double prevRightLimit = 0, prevPitch = 0;
            foreach (var p in pages.OrderBy(x => x.Index))
            {
                if (skipFirstPage && p.Index == 0) continue;
                var lines = p.Lines.OrderBy(l => l.Y).ThenBy(l => l.X).Where(l =>
                {
                    bool edge = l.Y < p.Height * 0.09 || l.Y > p.Height * 0.92;
                    if (!edge) return true;
                    if (OnlyNumber.IsMatch(l.Text)) return false;
                    int c;
                    return !(headerCount.TryGetValue(Norm(l.Text), out c) && c >= repeat);
                }).ToList();
                if (lines.Count == 0) continue;

                // marginile textului pe pagina aceasta (paginile pare și impare sunt deplasate)
                var wide = lines.Where(l => l.W > p.Width * 0.45).ToList();
                double left = wide.Count >= 3 ? Pct(wide.Select(l => l.X).ToList(), 0.2) : lines.Min(l => l.X);
                double right = wide.Count >= 3 ? Pct(wide.Select(l => l.Right).ToList(), 0.8) : lines.Max(l => l.Right);
                double body = Math.Max(1, right - left);
                var gaps = new List<int>();
                for (int i = 1; i < lines.Count; i++) gaps.Add(lines[i].Y - lines[i - 1].Y);
                double pitch = gaps.Count >= 3 ? Pct(gaps.Where(g => g > 0).ToList(), 0.5) : (prevPitch > 0 ? prevPitch : lines.Average(l => l.H) * 1.5);

                for (int i = 0; i < lines.Count; i++)
                {
                    var l = lines[i];
                    double mid = l.X + l.W / 2.0, center = left + body / 2;
                    bool centered = l.W < body * 0.7 && Math.Abs(mid - center) < body * 0.08 && l.X > left + body * 0.06;
                    bool indented = !centered && l.X > left + p.Width * 0.02;
                    bool gap = i > 0 && l.Y - lines[i - 1].Y > pitch * 1.7;
                    bool prevShort = prev != null && prev.Right < prevRightLimit - body * 0.1;
                    bool newPara = cur == null || centered || cur.Center || indented || gap || DialogStart.IsMatch(l.Text) || prevShort;
                    // cuvânt despărțit la capăt de rând sau propoziție neterminată, continuată cu literă mică: același paragraf
                    if (newPara && cur != null && !cur.Center && !centered && !gap && l.Text.Length > 0 && char.IsLower(l.Text[0]) &&
                        Regex.IsMatch(cur.Text, @"[\p{L},;-]$")) newPara = false;

                    string text = FixOcr(l.Text);
                    if (newPara)
                    {
                        cur = new OcrPara { Text = text, Center = centered };
                        paras.Add(cur);
                    }
                    else cur.Text = Join(cur.Text, text);
                    prev = l;
                    prevRightLimit = right;
                }
                prevPitch = pitch;
            }
            foreach (var para in paras)
            {
                para.Text = Regex.Replace(para.Text, @"\s{2,}", " ").Trim();
                // „Ia” în mijlocul propoziției e aproape mereu „la” citit greșit (pe tot paragraful: poate fi la capăt de rând)
                para.Text = Regex.Replace(para.Text, @"(?<=[\p{Ll}\d,;:»«”—–] )Ia(?= [\p{L}\d«„])", "la");
                para.Heading = para.Center && para.Text.Length <= 80;
            }
            return paras.Where(x => x.Text.Length > 0).ToList();
        }

        static string Join(string a, string b)
        {
            if (a.EndsWith("-", StringComparison.Ordinal) && a.Length > 1 && char.IsLetter(a[a.Length - 2]) && b.Length > 0 && char.IsLower(b[0]))
            {
                var mBefore = Regex.Match(a, @"(\p{L}+)-$");
                var mAfter = Regex.Match(b, @"^(\p{L}+)");
                string before = mBefore.Success ? mBefore.Groups[1].Value : "", after = mAfter.Success ? mAfter.Groups[1].Value : "";
                // „s-a”, „într-un”, „dându-i”: cratima rămâne; „nas-cut”: e despărțire în silabe
                bool keep = before.Length <= 1 || KeepHyphenBefore.Contains(before) ||
                            Regex.IsMatch(after, @"^(i|l|o|le|mi|ți|ţi|și|şi|ne|vă|va|se|te|un|o|am|ai|au|ar|aș|aş|ați|aţi|mă|lui|lor)$", RegexOptions.IgnoreCase);
                return keep ? a + b : a.Substring(0, a.Length - 1) + b;
            }
            return a + " " + b;
        }

        /// <summary>Greșeli tipice ale OCR-ului pe textul românesc.</summary>
        static string FixOcr(string s)
        {
            s = Regex.Replace(s, @"\s+([,.;:!?])(?=\s|$)", "$1");
            return s;
        }

        public static string ToText(List<OcrPara> paras)
        {
            var sb = new StringBuilder();
            foreach (var p in paras) sb.Append(p.Text).Append("\r\n\r\n");
            return sb.ToString();
        }

        static readonly Regex MidCaps = new Regex(@"(?<=[\p{Ll},;] )(ȘI|ŞI|Și|Şi|ZIS|In|Cînd|Când|Cîte|Cât|Cît)(?=[ ,.;:!?])");

        /// <summary>
        /// Corecturile de la sfârșit: „la” de la începutul unui paragraf (sau după punct) se scrie cu majusculă; la textul
        /// românesc, literele pe care OCR-ul le încurcă des („ł” în loc de „i”, „sâ” în loc de „să”, „ZIS” în mijlocul propoziției).
        /// </summary>
        public static void CapitalizeStarts(List<OcrPara> paras, bool romanian)
        {
            foreach (var p in paras)
            {
                if (romanian)
                {
                    p.Text = p.Text.Replace('ł', 'i').Replace('Ł', 'I');
                    p.Text = Regex.Replace(p.Text, @"\b(s|c|m|v)â\b", m => m.Groups[1].Value + "ă");
                    p.Text = MidCaps.Replace(p.Text, m =>
                    {
                        string w = m.Value;
                        if (w == "In") return "în";
                        return w.ToLowerInvariant();
                    });
                }
                if (p.Text.StartsWith("la ", StringComparison.Ordinal)) p.Text = "La" + p.Text.Substring(2);
                p.Text = Regex.Replace(p.Text, @"(?<=[.!?…] )la(?= )", "La");
            }
        }
    }

    /// <summary>Un document Word (.docx) simplu: copertă (opțional), titluri centrate și paragrafe justificate.</summary>
    public static class Docx
    {
        static string X(string s)
        {
            var sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '"') sb.Append("&quot;");
                else if (c < 0x20 && c != '\t') continue;
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static void Write(List<OcrPara> paras, string title, string author, string lang, byte[] coverJpg, int coverW, int coverH, string path)
        {
            var utf8 = new UTF8Encoding(false);
            var body = new StringBuilder();
            if (coverJpg != null && coverW > 0 && coverH > 0)
            {
                // coperta pe toată pagina, cu proporțiile ei (EMU: 914400 pe inch; pagina utilă are ~6 x 9 inch)
                long maxW = 914400L * 6, maxH = 914400L * 9;
                long w = maxW, h = (long)(maxW * (double)coverH / coverW);
                if (h > maxH) { h = maxH; w = (long)(maxH * (double)coverW / coverH); }
                body.Append("<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">")
                    .Append("<wp:extent cx=\"" + w + "\" cy=\"" + h + "\"/><wp:docPr id=\"1\" name=\"Coperta\"/>")
                    .Append("<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">")
                    .Append("<pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:nvPicPr><pic:cNvPr id=\"1\" name=\"coperta.jpg\"/><pic:cNvPicPr/></pic:nvPicPr>")
                    .Append("<pic:blipFill><a:blip r:embed=\"rIdCover\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>")
                    .Append("<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + w + "\" cy=\"" + h + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>")
                    .Append("</a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>")
                    .Append("<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>");
            }
            foreach (var p in paras)
            {
                string style = p.Heading ? "Heading1" : p.Center ? "Centrat" : null;
                body.Append("<w:p>");
                if (style != null) body.Append("<w:pPr><w:pStyle w:val=\"" + style + "\"/></w:pPr>");
                body.Append("<w:r><w:t xml:space=\"preserve\">").Append(X(p.Text)).Append("</w:t></w:r></w:p>");
            }
            string doc = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
                "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"><w:body>" + body +
                "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1418\" w:right=\"1418\" w:bottom=\"1418\" w:left=\"1418\" w:header=\"709\" w:footer=\"709\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";
            string l = X(string.IsNullOrEmpty(lang) ? "ro-RO" : lang);
            string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">" +
                "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Georgia\" w:hAnsi=\"Georgia\" w:cs=\"Georgia\"/><w:sz w:val=\"24\"/><w:lang w:val=\"" + l + "\"/></w:rPr></w:rPrDefault>" +
                "<w:pPrDefault><w:pPr><w:spacing w:after=\"0\" w:line=\"300\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
                "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:pPr><w:ind w:firstLine=\"425\"/><w:jc w:val=\"both\"/></w:pPr></w:style>" +
                "<w:style w:type=\"paragraph\" w:styleId=\"Centrat\"><w:name w:val=\"Centrat\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:before=\"120\" w:after=\"120\"/><w:ind w:firstLine=\"0\"/><w:jc w:val=\"center\"/></w:pPr></w:style>" +
                "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:pPr><w:keepNext/><w:spacing w:before=\"360\" w:after=\"240\"/><w:ind w:firstLine=\"0\"/><w:jc w:val=\"center\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"30\"/></w:rPr></w:style>" +
                "</w:styles>";
            string types = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>" +
                "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
                "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/></Types>";
            string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>";
            string docRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rIdStyles\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                (coverJpg != null ? "<Relationship Id=\"rIdCover\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/coperta.jpg\"/>" : "") + "</Relationships>";
            string core = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
                "<dc:title>" + X(title ?? "") + "</dc:title><dc:creator>" + X(author ?? "") + "</dc:creator><dc:language>" + l + "</dc:language></cp:coreProperties>";
            using (var fs = File.Create(path))
            using (var z = new ZipWriter(fs))
            {
                z.Add("[Content_Types].xml", utf8.GetBytes(types), true);
                z.Add("_rels/.rels", utf8.GetBytes(rels), true);
                z.Add("word/document.xml", utf8.GetBytes(doc), true);
                z.Add("word/styles.xml", utf8.GetBytes(styles), true);
                z.Add("word/_rels/document.xml.rels", utf8.GetBytes(docRels), true);
                z.Add("docProps/core.xml", utf8.GetBytes(core), true);
                if (coverJpg != null) z.Add("word/media/coperta.jpg", coverJpg, false);
            }
        }

        /// <summary>Lățimea și înălțimea unei imagini JPEG (din antetul SOF).</summary>
        public static bool JpegSize(byte[] d, out int w, out int h)
        {
            w = h = 0;
            int i = 2;
            while (d != null && i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                byte m = d[i + 1];
                int len = (d[i + 2] << 8) | d[i + 3];
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    h = (d[i + 5] << 8) | d[i + 6];
                    w = (d[i + 7] << 8) | d[i + 8];
                    return w > 0 && h > 0;
                }
                i += 2 + len;
            }
            return false;
        }
    }
}
