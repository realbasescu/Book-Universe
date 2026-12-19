using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace MetadataDetector
{
    public sealed class WinRtPdfOcrWorker : IDisposable
    {
        const string WorkerScript = @"
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = New-Object System.Text.UTF8Encoding $false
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

  $engines = @{}
  function Get-Eng([string]$tag) {
    if (-not $tag) { $tag = 'default' }
    if ($engines.ContainsKey($tag)) { return $engines[$tag] }
    if ($env:BOOKDOWNLOADER_NO_WINOCR -eq '1') { return $null }
    $e = $null
    if ($tag -ne 'default') {
      try { $e = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new($tag)) } catch {}
    }
    if (-not $e) {
      $langs = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages
      if ($tag -ne 'default') {
        $pref = $langs | Where-Object { $_.LanguageTag -like ($tag + '*') } | Select-Object -First 1
        if ($pref) { $e = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($pref) }
      }
      if (-not $e) { $e = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
      if (-not $e -and $langs.Count -gt 0) { $e = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($langs[0]) }
    }
    $engines[$tag] = $e
    return $e
  }

  $curPath = $null
  $curDoc = $null
  $openCount = 0
  function Open-Doc([string]$path) {
    if ($script:curPath -eq $path -and $script:curDoc -ne $null) { return $script:curDoc }
    if ($script:curDoc -ne $null) {
      if ($script:curDoc -is [IDisposable]) { try { $script:curDoc.Dispose() } catch {} }
    }
    $script:curDoc = $null
    $script:curPath = $null
    $script:openCount++
    if (($script:openCount % 10) -eq 0) { [GC]::Collect(); [GC]::WaitForPendingFinalizers() }
    $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($path)) ([Windows.Storage.StorageFile])
    $doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
    $script:curDoc = $doc
    $script:curPath = $path
    return $doc
  }

  'READY'
  [Console]::Out.Flush()

  while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { break }
    $line = $line.Trim()
    if ($line -eq 'QUIT') { break }
    if (-not $line) { continue }
    $parts = $line.Split('|', 4)
    $cmd = $parts[0]
    try {
      if ($cmd -eq 'LANGS') {
        if ($env:BOOKDOWNLOADER_NO_WINOCR -eq '1') { 'LANGS ' } else {
        'LANGS ' + ((@([Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages) | ForEach-Object { $_.LanguageTag }) -join ',') }
      }
      elseif ($cmd -eq 'RENDER' -and $parts.Length -ge 4) {
        $idxCsv = $parts[1]
        $outDir = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($parts[2]))
        $path = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($parts[3]))
        $doc = Open-Doc $path
        $pc = [int]$doc.PageCount
        'PAGECOUNT ' + $pc
        foreach ($tok in $idxCsv.Split(',')) {
          $i = 0
          if (-not [int]::TryParse($tok.Trim(), [ref]$i) -or $i -lt 0 -or $i -ge $pc) { continue }
          $page = $null; $ms = $null; $fs = $null
          try {
            $page = $doc.GetPage([uint32]$i)
            $sz = $page.Size
            $isWide = $sz.Width -gt ($sz.Height * 1.22)
            $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
            $opt.DestinationWidth = [uint32]$(if ($isWide) { 2400 } else { 1800 })
            $ms = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
            AwaitA ($page.RenderToStreamAsync($ms, $opt))
            $ms.Seek(0)
            $png = Join-Path $outDir ('p' + $i + '.png')
            $fs = [System.IO.File]::Create($png)
            [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($ms).CopyTo($fs)
            $fs.Close(); $fs = $null
            'IMG ' + $i + ' ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($png))
          } catch {
            'PAGEERR ' + $i + ' ' + $_.Exception.Message
          } finally {
            if ($fs) { try { $fs.Dispose() } catch {} }
            if ($ms) { try { $ms.Dispose() } catch {} }
            if ($page) { try { $page.Dispose() } catch {} }
          }
        }
      }
      elseif ($cmd -eq 'COUNT' -and $parts.Length -ge 2) {
        $path = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($parts[1]))
        $doc = Open-Doc $path
        'PAGECOUNT ' + [int]$doc.PageCount
      }
      elseif ($cmd -eq 'OCR' -and $parts.Length -ge 4) {
        $lang = $parts[1]
        $idxCsv = $parts[2]
        $path = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($parts[3]))
        $doc = Open-Doc $path
        $pc = [int]$doc.PageCount
        'PAGECOUNT ' + $pc
        $eng = Get-Eng $lang
        if (-not $eng) { 'ERR NO_OCR_ENGINE' }
        else {
          'LANG ' + $eng.RecognizerLanguage.LanguageTag
          $indices = @()
          foreach ($tok in $idxCsv.Split(',')) {
            $n = 0
            if ([int]::TryParse($tok.Trim(), [ref]$n) -and $n -ge 0 -and $n -lt $pc) {
              if ($indices -notcontains $n) { $indices += $n }
            }
          }
          foreach ($i in $indices) {
            $page = $null; $ms = $null; $bmp = $null
            try {
              $page = $doc.GetPage([uint32]$i)
              $sz = $page.Size
              $isWide = $sz.Width -gt ($sz.Height * 1.22)
              $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
              $opt.DestinationWidth = [uint32]$(if ($isWide) { 2400 } else { 1800 })
              $ms = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
              AwaitA ($page.RenderToStreamAsync($ms, $opt))
              $dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($ms)) ([Windows.Graphics.Imaging.BitmapDecoder])
              $bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
              $res = Await ($eng.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
              'PAGE ' + $i + ' ' + $bmp.PixelWidth + ' ' + $bmp.PixelHeight
              foreach ($l in $res.Lines) {
                $x1 = 1e9; $y1 = 1e9; $x2 = 0; $y2 = 0
                foreach ($wd in $l.Words) {
                  $r = $wd.BoundingRect
                  if ($r.X -lt $x1) { $x1 = $r.X }
                  if ($r.Y -lt $y1) { $y1 = $r.Y }
                  if ($r.X + $r.Width -gt $x2) { $x2 = $r.X + $r.Width }
                  if ($r.Y + $r.Height -gt $y2) { $y2 = $r.Y + $r.Height }
                }
                'L ' + [int]$x1 + ' ' + [int]$y1 + ' ' + [int]([Math]::Max(1, $x2 - $x1)) + ' ' + [int]([Math]::Max(1, $y2 - $y1)) + ""`t"" + $l.Text
              }
              'ENDPAGE ' + $i
            } catch {
              'PAGEERR ' + $i + ' ' + $_.Exception.Message
            } finally {
              if ($bmp) { try { $bmp.Dispose() } catch {} }
              if ($ms) { try { $ms.Dispose() } catch {} }
              if ($page) { try { $page.Dispose() } catch {} }
            }
          }
        }
      }
    } catch {
      'ERR ' + $_.Exception.Message
    }
    'ENDJOB'
    [Console]::Out.Flush()
  }
} catch {
  'FATAL ' + $_.Exception.Message
  [Console]::Out.Flush()
  exit 2
}
";

        readonly object gate = new object();
        Process proc;
        string scriptPath;
        bool dead;
        int jobsHandled;

        static string PowerShellExe
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"); }
        }

        void EnsureStarted()
        {
            if (dead) return;
            if (proc != null && !proc.HasExited) return;

            if (string.IsNullOrEmpty(scriptPath) || !File.Exists(scriptPath))
            {
                string dir = Path.Combine(Path.GetTempPath(), "MetadataDetector-Worker");
                Directory.CreateDirectory(dir);
                scriptPath = Path.Combine(dir, "ocr_worker_" + Process.GetCurrentProcess().Id + ".ps1");
                File.WriteAllText(scriptPath, WorkerScript, new UTF8Encoding(true));
            }

            var psi = new ProcessStartInfo
            {
                FileName = PowerShellExe,
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + scriptPath + "\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            proc = Process.Start(psi);
            string ready = ReadLineWithTimeout(15000);
            if (ready != "READY")
            {
                dead = true;
                KillProc();
            }
        }

        string ReadLineWithTimeout(int timeoutMs)
        {
            if (proc == null || proc.HasExited) return null;
            var task = proc.StandardOutput.ReadLineAsync();
            if (!task.Wait(timeoutMs))
                return null;
            return task.Result;
        }

        public int TryGetPdfPageCount(string pdfPath, out string error)
        {
            error = "";
            if (BookDownloader.Platform.IsLinux) return LinuxPdf.PageCount(pdfPath, out error);
            lock (gate)
            {
                try
                {
                    if (jobsHandled > 0 && (jobsHandled % 35) == 0) RestartWorker();
                    jobsHandled++;
                    EnsureStarted();
                    if (dead || proc == null || proc.HasExited) { error = "Worker indisponibil"; return 0; }
                    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(pdfPath));
                    proc.StandardInput.WriteLine("COUNT|" + b64);
                    proc.StandardInput.Flush();
                    int pc = 0;
                    while (true)
                    {
                        string l = ReadLineWithTimeout(12000);
                        if (l == null) { error = "Timeout WinRT COUNT"; RestartWorker(); break; }
                        if (l == "ENDJOB") break;
                        if (l.StartsWith("PAGECOUNT ", StringComparison.Ordinal))
                        {
                            int n;
                            if (int.TryParse(l.Substring(10).Trim(), out n)) pc = n;
                        }
                        else if (l.StartsWith("ERR ", StringComparison.Ordinal)) error = l.Substring(4);
                        else if (l.StartsWith("FATAL ", StringComparison.Ordinal)) { error = l.Substring(6); dead = true; break; }
                    }
                    return pc;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return 0;
                }
            }
        }

        public List<PageSample> OcrPdfPages(
            string pdfPath,
            IList<int> pageIndices,
            string langTag,
            out int exactPageCount,
            out string usedLang,
            out string error)
        {
            exactPageCount = 0;
            usedLang = langTag ?? "";
            error = "";
            var rawPages = new List<PageSample>();
            if (pageIndices == null || pageIndices.Count == 0) return rawPages;
            if (BookDownloader.Platform.IsLinux)
            {
                // pe Linux, OCR-ul „sistemului” e Tesseract (programul și limbile din distribuție sau descărcate de aplicație)
                string lang = (langTag ?? "ro").Split('-')[0].ToLowerInvariant();
                string tl = TesseractOcr.LangArg(lang, "en") ?? TesseractOcr.LangArg(TesseractOcr.InstalledLanguages().ToArray());
                if (tl == null) { error = "NO_OCR_ENGINE: Tesseract nu e instalat sau nu are nicio limbă"; exactPageCount = LinuxPdf.PageCount(pdfPath, out lang); return rawPages; }
                usedLang = "tesseract:" + tl;
                return TesseractPdfPages(pdfPath, pageIndices, tl, out exactPageCount, out error);
            }

            lock (gate)
            {
                try
                {
                    if (jobsHandled > 0 && (jobsHandled % 35) == 0) RestartWorker();
                    jobsHandled++;
                    EnsureStarted();
                    if (dead || proc == null || proc.HasExited) { error = "Worker OCR indisponibil"; return rawPages; }
                    string csv = string.Join(",", pageIndices.Distinct().Select(i => i.ToString(CultureInfo.InvariantCulture)));
                    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(pdfPath));
                    proc.StandardInput.WriteLine("OCR|" + (langTag ?? "ro-RO") + "|" + csv + "|" + b64);
                    proc.StandardInput.Flush();

                    PageSample cur = null;
                    int timeout = Math.Max(20000, pageIndices.Count * 12000);
                    while (true)
                    {
                        string l = ReadLineWithTimeout(timeout);
                        if (l == null) { error = "Timeout WinRT OCR"; RestartWorker(); break; }
                        if (l == "ENDJOB") break;
                        if (l.StartsWith("PAGECOUNT ", StringComparison.Ordinal))
                        {
                            int n;
                            if (int.TryParse(l.Substring(10).Trim(), out n)) exactPageCount = n;
                        }
                        else if (l.StartsWith("LANG ", StringComparison.Ordinal))
                        {
                            usedLang = l.Substring(5).Trim();
                        }
                        else if (l.StartsWith("PAGE ", StringComparison.Ordinal))
                        {
                            var parts = l.Substring(5).Split(' ');
                            int idx, pw, ph;
                            if (parts.Length >= 3 && int.TryParse(parts[0], out idx) && int.TryParse(parts[1], out pw) && int.TryParse(parts[2], out ph))
                                cur = new PageSample { PageIndex = idx, PageWidth = Math.Max(1, pw), PageHeight = Math.Max(1, ph) };
                        }
                        else if (l.StartsWith("L ", StringComparison.Ordinal) && cur != null)
                        {
                            int tab = l.IndexOf('\t');
                            if (tab < 0) continue;
                            var nums = l.Substring(2, tab - 2).Split(' ');
                            int x, y, w, h;
                            if (nums.Length < 4 || !int.TryParse(nums[0], out x) || !int.TryParse(nums[1], out y)
                                || !int.TryParse(nums[2], out w) || !int.TryParse(nums[3], out h)) continue;
                            string rawTxt = l.Substring(tab + 1)
                                .Replace('\u0142', 'l').Replace('\u0141', 'L')
                                .Replace('\u0155', 'r').Replace('\u0154', 'R')
                                .Replace('\u013A', 'l').Replace('\u0139', 'L')
                                .Replace('\u0144', 'n').Replace('\u0143', 'N');
                            string txt = TextUtil.CollapseWs(rawTxt);
                            if (txt.Length == 0) continue;
                            double mid = x + w / 2.0;
                            bool centered = w < cur.PageWidth * 0.72 && Math.Abs(mid - cur.PageWidth / 2.0) < cur.PageWidth * 0.16;
                            cur.Lines.Add(new TextLine
                            {
                                Text = txt,
                                X = x,
                                Y = y,
                                Width = w,
                                Height = Math.Max(6, h),
                                PageWidth = cur.PageWidth,
                                PageHeight = cur.PageHeight,
                                YRatio = (double)y / cur.PageHeight,
                                XCenterRatio = mid / cur.PageWidth,
                                Centered = centered,
                                Heading = centered && txt.Length <= 90,
                                FromOcr = true
                            });
                        }
                        else if (l.StartsWith("ENDPAGE ", StringComparison.Ordinal) && cur != null)
                        {
                            // Dacă pagina e dublă (landscape 2-up spread), o împărțim în stânga/dreapta
                            if (cur.PageWidth > cur.PageHeight * 1.22 && cur.Lines.Count > 0)
                            {
                                SplitTwoUpSpread(cur, rawPages);
                            }
                            else
                            {
                                rawPages.Add(cur);
                            }
                            cur = null;
                        }
                        else if (l.StartsWith("ERR ", StringComparison.Ordinal)) error = l.Substring(4);
                        else if (l.StartsWith("FATAL ", StringComparison.Ordinal)) { error = l.Substring(6); dead = true; break; }
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            return rawPages;
        }

        List<string> recognizerLangs;

        /// <summary>Limbile pentru care Windows are recunoaștere OCR instalată („ro-RO”, „en-US” ...); listă goală dacă nu se poate afla.</summary>
        public List<string> RecognizerLanguages()
        {
            lock (gate)
            {
                if (recognizerLangs != null) return recognizerLangs;
                var res = new List<string>();
                if (BookDownloader.Platform.IsLinux)
                {
                    foreach (var l in TesseractOcr.InstalledLanguages())
                    {
                        string tag = SpellLexicon.PreferredTag(l);
                        if (tag != null) res.Add(tag);
                    }
                    recognizerLangs = res;
                    return res;
                }
                try
                {
                    EnsureStarted();
                    if (dead || proc == null || proc.HasExited) return res;
                    proc.StandardInput.WriteLine("LANGS");
                    proc.StandardInput.Flush();
                    while (true)
                    {
                        string l = ReadLineWithTimeout(12000);
                        if (l == null) { RestartWorker(); return res; }
                        if (l == "ENDJOB") break;
                        if (l.StartsWith("LANGS", StringComparison.Ordinal))
                            res.AddRange(l.Substring(5).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries));
                        else if (l.StartsWith("FATAL ", StringComparison.Ordinal)) { dead = true; return res; }
                    }
                }
                catch { return res; }
                recognizerLangs = res;
                return res;
            }
        }

        /// <summary>Uită limbile OCR aflate (după instalarea unei limbi în Windows) și repornește procesul, care le-a reținut.</summary>
        public void ForgetLanguages()
        {
            lock (gate)
            {
                recognizerLangs = null;
                KillProc();
            }
        }

        /// <summary>Windows are OCR pentru limbă („fr” → există „fr-FR” sau „fr-CA” ...).</summary>
        public bool HasRecognizer(string lang)
        {
            if (string.IsNullOrEmpty(lang)) return false;
            foreach (var t in RecognizerLanguages())
                if (t.Equals(lang, StringComparison.OrdinalIgnoreCase) || t.StartsWith(lang + "-", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Recunoașterea OCR a Windows pentru limbă: eticheta completă („fr-FR”), sau null.</summary>
        public string RecognizerTag(string lang)
        {
            if (string.IsNullOrEmpty(lang)) return null;
            foreach (var t in RecognizerLanguages())
                if (t.Equals(lang, StringComparison.OrdinalIgnoreCase) || t.StartsWith(lang + "-", StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        /// <summary>Paginile PDF ca imagini PNG (pentru Tesseract): indice → fișier.</summary>
        public Dictionary<int, string> RenderPdfPages(string pdfPath, IList<int> pageIndices, string outDir, out int exactPageCount, out string error)
        {
            exactPageCount = 0;
            error = "";
            var res = new Dictionary<int, string>();
            if (pageIndices == null || pageIndices.Count == 0) return res;
            if (BookDownloader.Platform.IsLinux) return LinuxPdf.RenderPages(pdfPath, pageIndices, outDir, out exactPageCount, out error);
            lock (gate)
            {
                try
                {
                    if (jobsHandled > 0 && (jobsHandled % 35) == 0) RestartWorker();
                    jobsHandled++;
                    EnsureStarted();
                    if (dead || proc == null || proc.HasExited) { error = "Worker indisponibil"; return res; }
                    string csv = string.Join(",", pageIndices.Distinct().Select(i => i.ToString(CultureInfo.InvariantCulture)));
                    proc.StandardInput.WriteLine("RENDER|" + csv + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(outDir)) + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(pdfPath)));
                    proc.StandardInput.Flush();
                    int timeout = Math.Max(20000, pageIndices.Count * 10000);
                    while (true)
                    {
                        string l = ReadLineWithTimeout(timeout);
                        if (l == null) { error = "Timeout WinRT RENDER"; RestartWorker(); break; }
                        if (l == "ENDJOB") break;
                        if (l.StartsWith("PAGECOUNT ", StringComparison.Ordinal))
                        {
                            int n;
                            if (int.TryParse(l.Substring(10).Trim(), out n)) exactPageCount = n;
                        }
                        else if (l.StartsWith("IMG ", StringComparison.Ordinal))
                        {
                            var p = l.Substring(4).Split(' ');
                            int idx;
                            if (p.Length >= 2 && int.TryParse(p[0], out idx))
                                res[idx] = Encoding.UTF8.GetString(Convert.FromBase64String(p[1]));
                        }
                        else if (l.StartsWith("ERR ", StringComparison.Ordinal)) error = l.Substring(4);
                        else if (l.StartsWith("FATAL ", StringComparison.Ordinal)) { error = l.Substring(6); dead = true; break; }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            }
            return res;
        }

        /// <summary>OCR cu Tesseract (rezerva, pentru limbile fără OCR în Windows): aceleași pagini ca OcrPdfPages.</summary>
        public List<PageSample> TesseractPdfPages(string pdfPath, IList<int> pageIndices, string tessLangs, out int exactPageCount, out string error)
        {
            var pages = new List<PageSample>();
            exactPageCount = 0;
            error = "";
            string dir = Path.Combine(Path.GetTempPath(), "MetadataDetector-Worker", "tess-" + Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(dir);
                var imgs = RenderPdfPages(pdfPath, pageIndices, dir, out exactPageCount, out error);
                foreach (var kv in imgs.OrderBy(k => k.Key))
                {
                    string err;
                    var page = TesseractOcr.Recognize(kv.Value, tessLangs, kv.Key, out err);
                    if (page == null) { if (!string.IsNullOrEmpty(err)) error = err; continue; }
                    if (page.PageWidth > page.PageHeight * 1.22 && page.Lines.Count > 0) SplitTwoUpSpread(page, pages);
                    else pages.Add(page);
                }
            }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
            return pages;
        }

        /// <summary>Un rând OCR, cu aceleași măsuri ca rândurile din OCR-ul Windows.</summary>
        internal static TextLine MakeOcrLine(PageSample cur, int x, int y, int w, int h, string rawTxt)
        {
            string txt = TextUtil.CollapseWs(rawTxt ?? "");
            if (txt.Length == 0) return null;
            double mid = x + w / 2.0;
            bool centered = w < cur.PageWidth * 0.72 && Math.Abs(mid - cur.PageWidth / 2.0) < cur.PageWidth * 0.16;
            return new TextLine
            {
                Text = txt, X = x, Y = y, Width = w, Height = Math.Max(6, h),
                PageWidth = cur.PageWidth, PageHeight = cur.PageHeight,
                YRatio = (double)y / cur.PageHeight, XCenterRatio = mid / cur.PageWidth,
                Centered = centered, Heading = centered && txt.Length <= 90, FromOcr = true
            };
        }

        static void SplitTwoUpSpread(PageSample wide, List<PageSample> dest)
        {
            double halfW = wide.PageWidth / 2.0;
            var left = new PageSample { PageIndex = wide.PageIndex, SubPage = 1, PageWidth = (int)halfW, PageHeight = wide.PageHeight };
            var right = new PageSample { PageIndex = wide.PageIndex, SubPage = 2, PageWidth = wide.PageWidth - (int)halfW, PageHeight = wide.PageHeight };
            foreach (var l in wide.Lines)
            {
                double xEnd = l.X + l.Width;
                if (xEnd <= halfW * 1.04)
                {
                    double mid = l.X + l.Width / 2.0;
                    left.Lines.Add(new TextLine
                    {
                        Text = l.Text, X = l.X, Y = l.Y, Width = l.Width, Height = l.Height,
                        PageWidth = halfW, PageHeight = wide.PageHeight,
                        YRatio = l.YRatio, XCenterRatio = mid / halfW,
                        Centered = l.Width < halfW * 0.72 && Math.Abs(mid - halfW / 2.0) < halfW * 0.16,
                        Heading = l.Heading, FromOcr = l.FromOcr
                    });
                }
                else if (l.X >= halfW * 0.94)
                {
                    double nx = Math.Max(0, l.X - halfW);
                    double mid = nx + l.Width / 2.0;
                    right.Lines.Add(new TextLine
                    {
                        Text = l.Text, X = nx, Y = l.Y, Width = l.Width, Height = l.Height,
                        PageWidth = halfW, PageHeight = wide.PageHeight,
                        YRatio = l.YRatio, XCenterRatio = mid / halfW,
                        Centered = l.Width < halfW * 0.72 && Math.Abs(mid - halfW / 2.0) < halfW * 0.16,
                        Heading = l.Heading, FromOcr = l.FromOcr
                    });
                }
                else
                {
                    // Linie care trece peste cotor: o punem în stânga
                    left.Lines.Add(l);
                }
            }
            if (left.Lines.Count > 0) dest.Add(left);
            if (right.Lines.Count > 0) dest.Add(right);
            if (left.Lines.Count == 0 && right.Lines.Count == 0) dest.Add(wide);
        }

        void RestartWorker()
        {
            KillProc();
        }

        void KillProc()
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    try { proc.StandardInput.WriteLine("QUIT"); proc.StandardInput.Flush(); } catch { }
                    if (!proc.WaitForExit(1200)) proc.Kill();
                }
            }
            catch { }
            try { if (proc != null) proc.Dispose(); } catch { }
            proc = null;
        }

        public void Dispose()
        {
            lock (gate)
            {
                dead = true;
                KillProc();
                if (!string.IsNullOrEmpty(scriptPath))
                {
                    try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
                }
            }
        }
    }

    public static class DocumentReader
    {
        public static DocumentExtract Read(string path, OcrMode ocrMode, WinRtPdfOcrWorker ocrWorker, int frontCount, int backCount)
        {
            var sw = Stopwatch.StartNew();
            var doc = new DocumentExtract
            {
                FilePath = path ?? "",
                FileName = Path.GetFileName(path ?? ""),
                Extension = (Path.GetExtension(path ?? "") ?? "").ToLowerInvariant(),
            };
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                doc.Diagnostics.Add("Fișierul nu există: " + path);
                sw.Stop();
                doc.ElapsedMs = sw.ElapsedMilliseconds;
                return doc;
            }
            var fi = new FileInfo(path);
            doc.FileSize = fi.Length;
            doc.FileDate = fi.LastWriteTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            try
            {
                if (doc.Extension == ".pdf") ReadPdf(doc, path, ocrMode, ocrWorker, frontCount, backCount);
                else if (doc.Extension == ".epub") ReadEpub(doc, path);
                else if (doc.Extension == ".docx") ReadDocx(doc, path);
                else if (doc.Extension == ".fb2") ReadFb2(doc, path);
                else if (doc.Extension == ".djvu") ReadDjvu(doc, path);
                else if (doc.Extension == ".rtf") ReadRtf(doc, path);
                else if (doc.Extension == ".txt") ReadTxt(doc, path);
            }
            catch (Exception ex)
            {
                doc.Diagnostics.Add("Eroare la citire: " + ex.Message);
            }

            sw.Stop();
            doc.ElapsedMs = sw.ElapsedMilliseconds;
            return doc;
        }

        // =====================================================================
        // PDF (Info + XMP + text nativ + WinRT exact PageCount & OCR smart)
        // =====================================================================

        static void ReadPdf(DocumentExtract doc, string path, OcrMode ocrMode, WinRtPdfOcrWorker worker, int frontCount, int backCount)
        {
            byte[] data;
            string raw;
            LoadPdfBuffer(path, out data, out raw);

            var objs = ParsePdfObjects(data, raw);
            var catalog = FindCatalogAndPages(objs);

            // 1. Metadata încorporată: XMP și /Info
            var xmp = ExtractXmpMeta(data, raw, objs);
            if (xmp != null) doc.Embedded.Add(xmp);
            var info = ExtractPdfInfoMeta(raw, objs);
            if (info != null) doc.Embedded.Add(info);

            // 2. Număr exact de pagini: WinRT PdfDocument (~15 ms) -> C# /Pages /Count -> regex /Type /Page
            int totalPages = 0;
            if (ocrMode != OcrMode.Off && worker != null)
            {
                string err;
                int wpc = worker.TryGetPdfPageCount(path, out err);
                if (wpc > 0)
                {
                    totalPages = wpc;
                    doc.ExactPageCount = wpc;
                    doc.PageCountSource = "WinRT.PdfDocument";
                    doc.PageCountConfidence = 100;
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    doc.Diagnostics.Add("WinRT COUNT: " + err);
                }
            }

            if (totalPages == 0)
            {
                int cpc = catalog.TotalPages > 0 ? catalog.TotalPages : CountPdfPagesRegex(raw);
                if (cpc > 0)
                {
                    totalPages = cpc;
                    doc.ExactPageCount = cpc;
                    doc.PageCountSource = catalog.TotalPages > 0 ? "PDF /Pages /Count" : "PDF /Type /Page scan";
                    doc.PageCountConfidence = catalog.TotalPages > 0 ? 95 : 80;
                }
            }

            var targetFront = new List<int>();
            int maxFront = totalPages > 0 ? Math.Min(frontCount, totalPages) : frontCount;
            for (int i = 0; i < maxFront; i++) targetFront.Add(i);

            var targetBack = new List<int>();
            if (totalPages > frontCount && backCount > 0)
            {
                int bStart = Math.Max(frontCount, totalPages - backCount);
                for (int i = bStart; i < totalPages; i++) targetBack.Add(i);
            }
            var targetAll = targetFront.Concat(targetBack).Distinct().ToList();

            // 3. Text nativ C# (dacă nu e --ocr always)
            var nativeSamples = new Dictionary<int, PageSample>();
            bool pdfLikelyScanned = PdfHasFewFontsOrLargeImages(raw, catalog);
            if (ocrMode != OcrMode.Always && !pdfLikelyScanned)
            {
                ExtractNativePdfPages(objs, catalog, targetAll, nativeSamples);
            }
            else if (pdfLikelyScanned)
            {
                doc.Diagnostics.Add("PDF detectat ca scanat/imagini -> prioritate OCR.");
            }

            // Decidem ce pagini sunt coerente nativ și ce pagini au nevoie de OCR
            var ocrIndices = new List<int>();
            foreach (int idx in targetAll)
            {
                PageSample ns;
                bool hasNative = nativeSamples.TryGetValue(idx, out ns) && ns != null && IsCoherentNativeSample(ns);
                if (hasNative)
                {
                    ns.IsBackMatter = targetBack.Contains(idx);
                    doc.Pages.Add(ns);
                }
                else
                {
                    ocrIndices.Add(idx);
                    if (ns != null) doc.Diagnostics.Add("Pag." + (idx + 1) + " text nativ respins (" + ns.Lines.Count + " linii)");
                }
            }

            // 4. OCR doar pe paginile fără text coerent (de obicei coperta + paginile scanate + ultimele 2 pagini CIP)
            if (ocrMode != OcrMode.Off && worker != null && ocrIndices.Count > 0)
            {
                int wpc2;
                string usedLang, err;
                var ocrPages = worker.OcrPdfPages(path, ocrIndices, "ro-RO", out wpc2, out usedLang, out err);
                if (wpc2 > 0 && doc.ExactPageCount == 0)
                {
                    doc.ExactPageCount = wpc2;
                    doc.PageCountSource = "WinRT.PdfDocument";
                    doc.PageCountConfidence = 100;
                }
                if (!string.IsNullOrEmpty(err)) doc.Diagnostics.Add("WinRT OCR: " + err);

                // Windows fără nicio limbă OCR: rezerva Tesseract (dacă a fost descărcată)
                if (ocrPages.Count == 0 && (err ?? "").IndexOf("NO_OCR_ENGINE", StringComparison.Ordinal) >= 0)
                {
                    string tl = TesseractOcr.LangArg("ro", "en") ?? TesseractOcr.LangArg(TesseractOcr.InstalledLanguages().ToArray());
                    if (tl != null)
                    {
                        int wpcT;
                        string errT;
                        ocrPages = worker.TesseractPdfPages(path, ocrIndices, tl, out wpcT, out errT);
                        usedLang = "tesseract:" + tl;
                        doc.Diagnostics.Add("Windows nu are OCR: am folosit Tesseract (" + tl + ")" + (errT.Length > 0 ? " — " + errT : ""));
                        if (wpcT > 0 && doc.ExactPageCount == 0) { doc.ExactPageCount = wpcT; doc.PageCountSource = "WinRT.PdfDocument"; doc.PageCountConfidence = 100; }
                    }
                    else OcrSupport.NoteMissing("ro");
                }

                if (ocrPages.Count > 0)
                {
                    // Verificăm dacă documentul pare predominant englez și merită re-OCR cu en-GB pentru acuratețe maximă
                    if (ShouldRetryEnglishOcr(ocrPages, usedLang))
                    {
                        var frontOcrIdx = ocrIndices.Take(Math.Min(5, ocrIndices.Count)).ToList();
                        int wpc3;
                        string langEn, errEn;
                        var enPages = worker.OcrPdfPages(path, frontOcrIdx, "en-GB", out wpc3, out langEn, out errEn);
                        if (enPages.Count > 0)
                        {
                            doc.Diagnostics.Add("Re-OCR cu en-GB pentru claritate text englez (" + frontOcrIdx.Count + " pagini).");
                            ocrPages.RemoveAll(p => frontOcrIdx.Contains(p.PageIndex));
                            ocrPages.AddRange(enPages);
                            usedLang = langEn;
                        }
                    }
                    else
                    {
                        // o reîncercare: orice eroare de aici lasă rezultatul OCR inițial neatins
                        try { RedoOcrInDocumentLanguage(doc, worker, path, ocrIndices, ocrPages, ref usedLang); }
                        catch (Exception ex) { doc.Diagnostics.Add("Re-OCR în limba textului: " + ex.Message); }
                    }

                    doc.UsedOcr = true;
                    doc.OcrLanguage = usedLang;
                    foreach (var op in ocrPages)
                    {
                        op.IsBackMatter = targetBack.Contains(op.PageIndex);
                        doc.Pages.Add(op);
                    }
                }
            }

            doc.Pages.Sort((a, b) =>
            {
                int c = a.PageIndex.CompareTo(b.PageIndex);
                return c != 0 ? c : a.SubPage.CompareTo(b.SubPage);
            });
        }

        /// <summary>
        /// Textul citit e în altă limbă decât recunoașterea folosită (carte franceză, OCR românesc): refacem OCR-ul în limba lui,
        /// cu Windows dacă are limba, altfel cu Tesseract (rezerva descărcată); dacă nu există niciuna, limba ajunge în anunț.
        /// </summary>
        static void RedoOcrInDocumentLanguage(DocumentExtract doc, WinRtPdfOcrWorker worker, string path, List<int> ocrIndices, List<PageSample> ocrPages, ref string usedLang)
        {
            string all = string.Join(" ", ocrPages.SelectMany(p => p.Lines).Select(l => l.Text));
            if (all.Length < 60) return;
            string docLang = MetadataAnalyzer.DetectLanguageCode(all, new List<EmbeddedMeta>(), null);
            if (string.IsNullOrEmpty(docLang) || docLang == "en" || TesseractOcr.CodeFor(docLang) == null) return;   // engleza: ShouldRetryEnglishOcr
            string used = (usedLang ?? "").StartsWith("tesseract:", StringComparison.Ordinal)
                ? ((usedLang.Substring(10).Split('+')[0] == TesseractOcr.CodeFor(docLang)) ? docLang : "")
                : (usedLang ?? "").Split('-')[0].ToLowerInvariant();
            if (used == docLang) return;
            var redo = ocrIndices.Count <= 8 ? ocrIndices.ToList() : ocrIndices.Take(6).ToList();
            List<PageSample> again = null;
            string newLang = null;
            string winTag = worker.RecognizerTag(docLang);
            if (winTag != null)
            {
                int wpc;
                string l2, e2;
                again = worker.OcrPdfPages(path, redo, winTag, out wpc, out l2, out e2);
                newLang = l2;
            }
            else if (TesseractOcr.Has(docLang))
            {
                string tl = TesseractOcr.LangArg(docLang, "en");
                int wpc;
                string e2;
                again = worker.TesseractPdfPages(path, redo, tl, out wpc, out e2);
                newLang = "tesseract:" + tl;
                if (e2.Length > 0) doc.Diagnostics.Add("Tesseract: " + e2);
            }
            else
            {
                OcrSupport.NoteMissing(docLang);
                doc.Diagnostics.Add("Text în " + docLang + ", dar nu există OCR pentru această limbă (nici în Windows, nici Tesseract).");
                return;
            }
            if (again != null && again.Count > 0)
            {
                doc.Diagnostics.Add("Re-OCR în limba textului (" + docLang + ", " + newLang + ") pentru " + redo.Count + " pagini.");
                ocrPages.RemoveAll(p => redo.Contains(p.PageIndex));
                ocrPages.AddRange(again);
                usedLang = newLang;
            }
        }

        static bool ShouldRetryEnglishOcr(List<PageSample> ocrPages, string currentLang)
        {
            if (string.IsNullOrEmpty(currentLang) || currentLang.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                return false;
            string all = string.Join(" ", ocrPages.SelectMany(p => p.Lines).Select(l => l.Text));
            if (all.Length < 40) return false;
            // Dacă are diacritice românești autentice sau cuvinte românești specifice, păstrăm ro-RO
            if (Regex.IsMatch(all, @"\b(?:editura|bucure[sș]ti|cluj|ia[sș]i|traducere|descrierea\s+cip|bibliotecii|na[tț]ionale|universitatea|volumul|pagini)\b", RegexOptions.IgnoreCase))
                return false;
            int roChars = 0;
            foreach (char c in all) if ("ăâîșțĂÂÎȘȚşţ".IndexOf(c) >= 0) roChars++;
            int enHits = Regex.Matches(all, @"\b(?:the|and|of|university|press|oxford|cambridge|published|copyright|all\s+rights|chapter|introduction|philosophy|edition|mind|world|reason|truth|empiricism)\b", RegexOptions.IgnoreCase).Count;
            return enHits >= 2 && roChars <= 2;
        }

        static void LoadPdfBuffer(string path, out byte[] data, out string raw)
        {
            var fi = new FileInfo(path);
            if (fi.Length <= 28L * 1024 * 1024)
            {
                data = File.ReadAllBytes(path);
            }
            else
            {
                // Citim primele 12 MB + ultimele 2 MB (pentru xref/Info/Trailer la fișiere mari)
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int headLen = 12 * 1024 * 1024;
                    int tailLen = 2 * 1024 * 1024;
                    byte[] h = new byte[headLen];
                    int hr = ReadExactUpTo(fs, h, headLen);
                    fs.Seek(-Math.Min(tailLen, fs.Length - hr), SeekOrigin.End);
                    byte[] t = new byte[tailLen];
                    int tr = ReadExactUpTo(fs, t, tailLen);
                    data = new byte[hr + tr + 2];
                    Buffer.BlockCopy(h, 0, data, 0, hr);
                    data[hr] = (byte)'\n';
                    Buffer.BlockCopy(t, 0, data, hr + 1, tr);
                }
            }
            raw = Encoding.GetEncoding(28591).GetString(data);
        }

        static int ReadExactUpTo(Stream s, byte[] buf, int count)
        {
            int tot = 0;
            while (tot < count)
            {
                int r = s.Read(buf, tot, count - tot);
                if (r <= 0) break;
                tot += r;
            }
            return tot;
        }

        sealed class PdfObj
        {
            public int Id;
            public string Dict = "";
            public byte[] StreamData;
        }

        sealed class PdfCatalogInfo
        {
            public int RootPagesId;
            public int TotalPages;
            public readonly List<int> PageIds = new List<int>();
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

                int stIdx = body.IndexOf("stream", StringComparison.Ordinal);
                if (stIdx >= 0)
                {
                    po.Dict = body.Substring(0, stIdx);
                    int ds = stIdx + 6;
                    if (ds < body.Length && body[ds] == '\r') ds++;
                    if (ds < body.Length && body[ds] == '\n') ds++;
                    int de = body.LastIndexOf("endstream", StringComparison.Ordinal);
                    if (de > ds)
                    {
                        int absStart = start + ds;
                        int len = de - ds;
                        while (len > 0 && (data[absStart + len - 1] == '\n' || data[absStart + len - 1] == '\r')) len--;
                        if (len > 0 && len <= 4 * 1024 * 1024 && absStart + len <= data.Length)
                        {
                            var slice = new byte[len];
                            Buffer.BlockCopy(data, absStart, slice, 0, len);
                            if (po.Dict.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0)
                            {
                                bool isImage = po.Dict.IndexOf("/Subtype /Image", StringComparison.Ordinal) >= 0 || po.Dict.IndexOf("/Subtype/Image", StringComparison.Ordinal) >= 0;
                                if (!isImage) po.StreamData = InflateBytes(slice);
                            }
                            else
                            {
                                po.StreamData = slice;
                            }
                        }
                    }
                }
                else
                {
                    po.Dict = body;
                }
                objs[id] = po;

                // PDF 1.5+ /ObjStm: despachetăm obiectele comprimate dacă nu sunt imagini
                if (po.StreamData != null && po.Dict.IndexOf("/Type /ObjStm", StringComparison.Ordinal) >= 0 ||
                    (po.StreamData != null && po.Dict.IndexOf("/Type/ObjStm", StringComparison.Ordinal) >= 0))
                {
                    UnpackObjStm(po, objs);
                }
            }
            return objs;
        }

        static void UnpackObjStm(PdfObj stm, Dictionary<int, PdfObj> objs)
        {
            var mN = Regex.Match(stm.Dict, @"/N\s+(\d+)");
            var mFirst = Regex.Match(stm.Dict, @"/First\s+(\d+)");
            if (!mN.Success || !mFirst.Success) return;
            int n = int.Parse(mN.Groups[1].Value);
            int first = int.Parse(mFirst.Groups[1].Value);
            if (n <= 0 || n > 5000 || first <= 0 || first >= stm.StreamData.Length) return;

            string text = Encoding.GetEncoding(28591).GetString(stm.StreamData);
            string hdr = text.Substring(0, first);
            var nums = Regex.Matches(hdr, @"\d+").Cast<Match>().Select(m => int.Parse(m.Value)).ToList();
            if (nums.Count < n * 2) return;

            for (int i = 0; i < n; i++)
            {
                int oid = nums[i * 2];
                int off = first + nums[i * 2 + 1];
                int nextOff = i + 1 < n ? first + nums[(i + 1) * 2 + 1] : text.Length;
                if (off < 0 || off >= text.Length || nextOff <= off) continue;
                nextOff = Math.Min(nextOff, text.Length);
                if (!objs.ContainsKey(oid))
                    objs[oid] = new PdfObj { Id = oid, Dict = text.Substring(off, nextOff - off) };
            }
        }

        static PdfCatalogInfo FindCatalogAndPages(Dictionary<int, PdfObj> objs)
        {
            var info = new PdfCatalogInfo();
            // Găsim /Type /Catalog -> /Pages N 0 R
            int pagesId = 0;
            foreach (var kv in objs)
            {
                string d = kv.Value.Dict;
                if (Regex.IsMatch(d, @"/Type\s*/Catalog\b"))
                {
                    var pm = Regex.Match(d, @"/Pages\s+(\d+)\s+\d+\s+R");
                    if (pm.Success) { pagesId = int.Parse(pm.Groups[1].Value); break; }
                }
            }
            if (pagesId == 0)
            {
                // Fallback: cel mai mare nod /Type /Pages cu /Count
                int bestCount = 0;
                foreach (var kv in objs)
                {
                    string d = kv.Value.Dict;
                    if (Regex.IsMatch(d, @"/Type\s*/Pages\b"))
                    {
                        var cm = Regex.Match(d, @"/Count\s+(\d+)");
                        int c = cm.Success ? int.Parse(cm.Groups[1].Value) : 0;
                        if (c > bestCount) { bestCount = c; pagesId = kv.Key; }
                    }
                }
            }
            info.RootPagesId = pagesId;
            if (pagesId > 0 && objs.ContainsKey(pagesId))
            {
                var cm = Regex.Match(objs[pagesId].Dict, @"/Count\s+(\d+)");
                if (cm.Success) info.TotalPages = int.Parse(cm.Groups[1].Value);
                var visited = new HashSet<int>();
                WalkPageTree(pagesId, objs, info.PageIds, visited, 20000);
                if (info.TotalPages == 0 && info.PageIds.Count > 0) info.TotalPages = info.PageIds.Count;
            }
            if (info.PageIds.Count == 0)
            {
                foreach (var kv in objs.OrderBy(k => k.Key))
                {
                    if (Regex.IsMatch(kv.Value.Dict, @"/Type\s*/Page(?!s)\b"))
                        info.PageIds.Add(kv.Key);
                }
            }
            return info;
        }

        static void WalkPageTree(int nodeId, Dictionary<int, PdfObj> objs, List<int> leafIds, HashSet<int> visited, int limit)
        {
            if (leafIds.Count >= limit || !visited.Add(nodeId) || !objs.ContainsKey(nodeId)) return;
            string d = objs[nodeId].Dict;
            var kidsM = Regex.Match(d, @"/Kids\s*\[([^\]]+)\]");
            if (kidsM.Success)
            {
                foreach (Match km in Regex.Matches(kidsM.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
                {
                    WalkPageTree(int.Parse(km.Groups[1].Value), objs, leafIds, visited, limit);
                    if (leafIds.Count >= limit) return;
                }
                return;
            }
            if (Regex.IsMatch(d, @"/Type\s*/Page(?!s)\b"))
                leafIds.Add(nodeId);
        }

        static int CountPdfPagesRegex(string raw)
        {
            return Regex.Matches(raw, @"/Type\s*/Page(?!s)\b").Count;
        }

        static bool PdfHasFewFontsOrLargeImages(string raw, PdfCatalogInfo cat)
        {
            // Scanare rapidă: multe imagini (/Subtype /Image) și aproape zero fonturi (/Subtype /Type0|/TrueType|/Type1)
            int fontCount = Regex.Matches(raw, @"/Subtype\s*/(?:Type0|TrueType|Type1|CFF|CIDFontType2)\b").Count;
            int imgCount = Regex.Matches(raw, @"/Subtype\s*/Image\b").Count;
            if (fontCount == 0 && imgCount >= 1) return true;
            // Dacă are multe pagini dar fontCount foarte mic (ex: doar 1 watermark font pentru 100 de pagini scanate)
            if (cat.TotalPages >= 8 && imgCount >= cat.TotalPages / 2 && fontCount <= 2) return true;
            return false;
        }

        static EmbeddedMeta ExtractXmpMeta(byte[] data, string raw, Dictionary<int, PdfObj> objs)
        {
            string xmlText = null;
            int start = raw.IndexOf("<x:xmpmeta", StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                int end = raw.IndexOf("</x:xmpmeta>", start, StringComparison.OrdinalIgnoreCase);
                if (end > start && end - start < 512 * 1024)
                {
                    int byteLen = end - start + "</x:xmpmeta>".Length;
                    if (data != null && start + byteLen <= data.Length)
                        xmlText = Encoding.UTF8.GetString(data, start, byteLen);
                    else
                        xmlText = raw.Substring(start, byteLen);
                }
            }
            if (xmlText == null)
            {
                foreach (var kv in objs)
                {
                    if (kv.Value.StreamData == null) continue;
                    if (kv.Value.Dict.IndexOf("/Metadata", StringComparison.Ordinal) >= 0)
                    {
                        string s = Encoding.UTF8.GetString(kv.Value.StreamData);
                        if (s.IndexOf("xmpmeta", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("rdf:RDF", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            xmlText = s;
                            break;
                        }
                    }
                }
            }
            if (string.IsNullOrEmpty(xmlText)) return null;
            try
            {
                // Curățăm eventuale prefixe non-XML
                int xIdx = xmlText.IndexOf('<');
                int lIdx = xmlText.LastIndexOf('>');
                if (xIdx < 0 || lIdx <= xIdx) return null;
                xmlText = xmlText.Substring(xIdx, lIdx - xIdx + 1);
                var xdoc = XDocument.Parse(xmlText);
                var meta = new EmbeddedMeta { Source = "PdfXmp" };

                var titleEl = xdoc.Descendants().Where(e => e.Name.LocalName == "title").FirstOrDefault();
                if (titleEl != null)
                {
                    var li = titleEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "li");
                    string tv = TextUtil.CollapseWs(li != null ? li.Value : titleEl.Value);
                    if (tv.Length >= 2) meta.Title = tv;
                }
                var creatorEl = xdoc.Descendants().Where(e => e.Name.LocalName == "creator").FirstOrDefault();
                if (creatorEl != null)
                {
                    var lis = creatorEl.Descendants().Where(e => e.Name.LocalName == "li").Select(e => TextUtil.CollapseWs(e.Value)).Where(s => s.Length > 0).ToList();
                    if (lis.Count > 0) meta.Authors.AddRange(lis);
                    else if (!string.IsNullOrWhiteSpace(creatorEl.Value)) meta.Authors.Add(TextUtil.CollapseWs(creatorEl.Value));
                }
                var pubEl = xdoc.Descendants().Where(e => e.Name.LocalName == "publisher").FirstOrDefault();
                if (pubEl != null) meta.Publisher = TextUtil.CollapseWs(pubEl.Value);

                var doiEl = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "doi");
                if (doiEl != null) meta.Doi = TextUtil.CollapseWs(doiEl.Value);
                var isbnEl = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "isbn");
                if (isbnEl != null) meta.Isbn = TextUtil.CollapseWs(isbnEl.Value);

                var dateEl = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "date" || e.Name.LocalName == "coverDisplayDate");
                if (dateEl != null)
                {
                    var ym = Regex.Match(dateEl.Value ?? "", @"\b(1[89]\d\d|20\d\d)\b");
                    if (ym.Success) meta.Year = int.Parse(ym.Value);
                }
                var toolEl = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CreatorTool" || e.Name.LocalName == "Producer");
                if (toolEl != null) meta.CreationTool = TextUtil.CollapseWs(toolEl.Value);

                if (string.IsNullOrEmpty(meta.Title) && meta.Authors.Count == 0 && !meta.Year.HasValue && string.IsNullOrEmpty(meta.Doi) && string.IsNullOrEmpty(meta.Isbn))
                    return null;
                return meta;
            }
            catch { return null; }
        }

        static EmbeddedMeta ExtractPdfInfoMeta(string raw, Dictionary<int, PdfObj> objs)
        {
            string infoDict = null;
            var im = Regex.Match(raw, @"/Info\s+(\d+)\s+\d+\s+R");
            if (im.Success)
            {
                int iid = int.Parse(im.Groups[1].Value);
                PdfObj o;
                if (objs.TryGetValue(iid, out o)) infoDict = o.Dict;
            }
            if (infoDict == null)
            {
                foreach (var kv in objs)
                {
                    if (kv.Value.Dict.IndexOf("/Title", StringComparison.Ordinal) >= 0 &&
                        (kv.Value.Dict.IndexOf("/Author", StringComparison.Ordinal) >= 0 || kv.Value.Dict.IndexOf("/Producer", StringComparison.Ordinal) >= 0))
                    {
                        infoDict = kv.Value.Dict;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(infoDict)) return null;

            var meta = new EmbeddedMeta { Source = "PdfInfo" };
            meta.Title = DecodePdfDictValue(infoDict, "Title");
            string authRaw = DecodePdfDictValue(infoDict, "Author");
            if (!string.IsNullOrWhiteSpace(authRaw))
            {
                foreach (var p in authRaw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string c = TextUtil.CollapseWs(p);
                    if (c.Length >= 2) meta.Authors.Add(c);
                }
            }
            meta.CreationTool = DecodePdfDictValue(infoDict, "Creator") + " " + DecodePdfDictValue(infoDict, "Producer");
            string cdate = DecodePdfDictValue(infoDict, "CreationDate");
            var ym = Regex.Match(cdate, @"(?:D:)?(19\d\d|20\d\d)");
            if (ym.Success) meta.Year = int.Parse(ym.Groups[1].Value);

            string kw = DecodePdfDictValue(infoDict, "Keywords") + " " + DecodePdfDictValue(infoDict, "Subject");
            var dm = Regex.Match(kw, @"\b(10\.\d{4,9}/[-._;()/:A-Za-z0-9]+)\b");
            if (dm.Success) meta.Doi = dm.Groups[1].Value.TrimEnd('.', ',', ';');

            if (string.IsNullOrEmpty(meta.Title) && meta.Authors.Count == 0 && string.IsNullOrEmpty(meta.Doi))
                return null;
            return meta;
        }

        static string DecodePdfDictValue(string dict, string key)
        {
            var m = Regex.Match(dict, @"/" + Regex.Escape(key) + @"\s*(\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]+>)");
            if (!m.Success) return "";
            string tok = m.Groups[1].Value.Trim();
            return TextUtil.CollapseWs(DecodePdfRawToken(tok, null));
        }

        sealed class PdfFontMap
        {
            public readonly Dictionary<int, string> UnicodeMap = new Dictionary<int, string>();
            public int CodeBytes = 1;
            public readonly Dictionary<int, string> Diffs = new Dictionary<int, string>();
        }

        static void ExtractNativePdfPages(Dictionary<int, PdfObj> objs, PdfCatalogInfo catalog, List<int> indices, Dictionary<int, PageSample> dest)
        {
            if (catalog.PageIds.Count == 0) return;
            var fontCache = new Dictionary<int, PdfFontMap>();
            foreach (int idx in indices)
            {
                if (idx < 0 || idx >= catalog.PageIds.Count) continue;
                PdfObj po;
                if (!objs.TryGetValue(catalog.PageIds[idx], out po)) continue;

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
                if (contentBytes.Count == 0) continue;

                double pw, ph;
                ParseMediaBox(po, objs, out pw, out ph);
                var sample = ParsePdfContentLines(contentBytes, fontMaps, idx, pw, ph);
                dest[idx] = sample;
            }
        }

        static void ParseMediaBox(PdfObj page, Dictionary<int, PdfObj> objs, out double pw, out double ph)
        {
            pw = 595; ph = 842;
            string d = page.Dict;
            var mb = Regex.Match(d, @"/MediaBox\s*\[\s*([\-0-9.]+)\s+([\-0-9.]+)\s+([\-0-9.]+)\s+([\-0-9.]+)\s*\]");
            if (!mb.Success)
            {
                var pm = Regex.Match(d, @"/Parent\s+(\d+)\s+\d+\s+R");
                if (pm.Success && objs.ContainsKey(int.Parse(pm.Groups[1].Value)))
                    mb = Regex.Match(objs[int.Parse(pm.Groups[1].Value)].Dict, @"/MediaBox\s*\[\s*([\-0-9.]+)\s+([\-0-9.]+)\s+([\-0-9.]+)\s+([\-0-9.]+)\s*\]");
            }
            if (mb.Success)
            {
                double x0, y0, x1, y1;
                if (double.TryParse(mb.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x0) &&
                    double.TryParse(mb.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y0) &&
                    double.TryParse(mb.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x1) &&
                    double.TryParse(mb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y1))
                {
                    if (x1 - x0 > 50 && y1 - y0 > 50) { pw = x1 - x0; ph = y1 - y0; }
                }
            }
        }

        static Dictionary<string, int> ExtractPageFontRefs(PdfObj page, Dictionary<int, PdfObj> objs)
        {
            var res = new Dictionary<string, int>(StringComparer.Ordinal);
            string d = page.Dict;
            int guard = 0;
            while (guard++ < 3)
            {
                int fIdx = d.IndexOf("/Font", StringComparison.Ordinal);
                if (fIdx >= 0)
                {
                    var fmRef = Regex.Match(d.Substring(fIdx), @"^/Font\s+(\d+)\s+\d+\s+R");
                    string fontDictText = null;
                    if (fmRef.Success)
                    {
                        PdfObj fo;
                        if (objs.TryGetValue(int.Parse(fmRef.Groups[1].Value), out fo)) fontDictText = fo.Dict;
                    }
                    else
                    {
                        var fmInline = Regex.Match(d.Substring(fIdx), @"^/Font\s*<<([\s\S]{1,3000}?)>>");
                        if (fmInline.Success) fontDictText = fmInline.Groups[1].Value;
                    }
                    if (!string.IsNullOrEmpty(fontDictText))
                    {
                        foreach (Match m in Regex.Matches(fontDictText, @"/([A-Za-z0-9_\-\+]+)\s+(\d+)\s+\d+\s+R"))
                            res[m.Groups[1].Value] = int.Parse(m.Groups[2].Value);
                        if (res.Count > 0) return res;
                    }
                }
                var rm = Regex.Match(d, @"/Resources\s+(\d+)\s+\d+\s+R");
                if (rm.Success)
                {
                    PdfObj ro;
                    if (objs.TryGetValue(int.Parse(rm.Groups[1].Value), out ro)) { d = ro.Dict; continue; }
                }
                break;
            }
            return res;
        }

        static PdfFontMap BuildFontMap(int fontObjId, Dictionary<int, PdfObj> objs)
        {
            var map = new PdfFontMap();
            PdfObj fo;
            if (!objs.TryGetValue(fontObjId, out fo)) return map;
            var tu = Regex.Match(fo.Dict, @"/ToUnicode\s+(\d+)\s+\d+\s+R");
            if (tu.Success)
            {
                PdfObj co;
                if (objs.TryGetValue(int.Parse(tu.Groups[1].Value), out co) && co.StreamData != null)
                    ParseToUnicodeCMap(Encoding.GetEncoding(28591).GetString(co.StreamData), map);
            }
            var encM = Regex.Match(fo.Dict, @"/Encoding\s+(\d+)\s+\d+\s+R");
            if (encM.Success)
            {
                PdfObj eo;
                if (objs.TryGetValue(int.Parse(encM.Groups[1].Value), out eo)) ParseDifferences(eo.Dict, map.Diffs);
            }
            else if (fo.Dict.IndexOf("/Differences", StringComparison.Ordinal) >= 0)
            {
                ParseDifferences(fo.Dict, map.Diffs);
            }
            return map;
        }

        static void ParseToUnicodeCMap(string cmap, PdfFontMap map)
        {
            if (Regex.IsMatch(cmap, @"<0000>\s*<[0-9A-Fa-f]{4}>")) map.CodeBytes = 2;
            foreach (Match blk in Regex.Matches(cmap, @"beginbfchar([\s\S]*?)endbfchar"))
            {
                foreach (Match pair in Regex.Matches(blk.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
                {
                    int code;
                    if (int.TryParse(pair.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        if (pair.Groups[1].Value.Length >= 4) map.CodeBytes = 2;
                        map.UnicodeMap[code] = DecodeUtf16Hex(pair.Groups[2].Value);
                    }
                }
            }
            foreach (Match blk in Regex.Matches(cmap, @"beginbfrange([\s\S]*?)endbfrange"))
            {
                foreach (Match rng in Regex.Matches(blk.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
                {
                    int s, e, dst;
                    if (int.TryParse(rng.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out s) &&
                        int.TryParse(rng.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out e) &&
                        int.TryParse(rng.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out dst))
                    {
                        if (rng.Groups[1].Value.Length >= 4) map.CodeBytes = 2;
                        int span = Math.Min(256, e - s);
                        for (int k = 0; k <= span; k++)
                        {
                            int u = dst + k;
                            if (u > 0 && u <= 0xFFFF) map.UnicodeMap[s + k] = ((char)u).ToString();
                        }
                    }
                }
            }
        }

        static string DecodeUtf16Hex(string hex)
        {
            var sb = new StringBuilder();
            for (int i = 0; i + 3 < hex.Length; i += 4)
            {
                int cp;
                if (int.TryParse(hex.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp) && cp > 0)
                    sb.Append((char)cp);
            }
            return sb.ToString();
        }

        static void ParseDifferences(string dict, Dictionary<int, string> diffs)
        {
            var m = Regex.Match(dict, @"/Differences\s*\[([\s\S]{1,4000}?)\]");
            if (!m.Success) return;
            int code = 0;
            foreach (Match tk in Regex.Matches(m.Groups[1].Value, @"(\d+|/[A-Za-z0-9\._]+)"))
            {
                string v = tk.Value;
                if (v.StartsWith("/", StringComparison.Ordinal))
                {
                    string ch = GlyphToChar(v.Substring(1));
                    if (ch != null) diffs[code] = ch;
                    code++;
                }
                else
                {
                    int n;
                    if (int.TryParse(v, out n)) code = n;
                }
            }
        }

        static string GlyphToChar(string g)
        {
            switch (g)
            {
                case "space": return " ";
                case "abreve": return "ă"; case "Abreve": return "Ă";
                case "acircumflex": return "â"; case "Acircumflex": return "Â";
                case "icircumflex": return "î"; case "Icircumflex": return "Î";
                case "scedilla": case "scommaaccent": case "uni0219": return "ș";
                case "Scedilla": case "Scommaaccent": case "uni0218": return "Ș";
                case "tcedilla": case "tcommaaccent": case "uni021B": return "ț";
                case "Tcedilla": case "Tcommaaccent": case "uni021A": return "Ț";
                case "endash": case "emdash": case "hyphen": return "-";
                case "quotedblbase": case "quotedblleft": case "quotedblright": return "\"";
                case "quotesingle": case "quoteright": return "'";
                case "period": return "."; case "comma": return ","; case "colon": return ":";
                case "semicolon": return ";"; case "slash": return "/";
                case "parenleft": return "("; case "parenright": return ")";
            }
            if (g.Length == 1) return g;
            return null;
        }

        static List<byte[]> GetPageContentBytes(PdfObj page, Dictionary<int, PdfObj> objs)
        {
            var list = new List<byte[]>();
            var single = Regex.Match(page.Dict, @"/Contents\s+(\d+)\s+\d+\s+R");
            if (single.Success)
            {
                PdfObj co;
                if (objs.TryGetValue(int.Parse(single.Groups[1].Value), out co) && co.StreamData != null)
                    list.Add(co.StreamData);
                return list;
            }
            var arr = Regex.Match(page.Dict, @"/Contents\s*\[([^\]]+)\]");
            if (arr.Success)
            {
                foreach (Match rm in Regex.Matches(arr.Groups[1].Value, @"(\d+)\s+\d+\s+R"))
                {
                    PdfObj co;
                    if (objs.TryGetValue(int.Parse(rm.Groups[1].Value), out co) && co.StreamData != null)
                        list.Add(co.StreamData);
                }
            }
            return list;
        }

        sealed class RawPdfFrag
        {
            public string Text = "";
            public double X;
            public double Y;
            public double Size;
        }

        static PageSample ParsePdfContentLines(List<byte[]> streams, Dictionary<string, PdfFontMap> fonts, int pageIdx, double pw, double ph)
        {
            var sample = new PageSample { PageIndex = pageIdx, PageWidth = (int)pw, PageHeight = (int)ph };
            var frags = new List<RawPdfFrag>();
            string curFont = "";
            double curSize = 12;
            double tx = 0, ty = ph * 0.85, tmScale = 1.0;

            foreach (var bytes in streams)
            {
                string s = Encoding.GetEncoding(28591).GetString(bytes);
                var opRx = new Regex(
                    @"/([A-Za-z0-9_\-\+]+)\s+([\d\.]+)\s+Tf" +
                    @"|([\-0-9\.]+)\s+([\-0-9\.]+)\s+([\-0-9\.]+)\s+([\-0-9\.]+)\s+([\-0-9\.]+)\s+([\-0-9\.]+)\s+Tm" +
                    @"|([\-0-9\.]+)\s+([\-0-9\.]+)\s+(?:Td|TD)" +
                    @"|(\[(?:[^\[\]\\()<>]|\\.|\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]*>)*\]|\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]+>)\s*(Tj|TJ|'|"" )" +
                    @"|(?<=^|[\s\]\)>])(BT)(?=\s|$)",
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(2));

                try
                {
                    foreach (Match m in opRx.Matches(s))
                    {
                        if (m.Groups[1].Success)
                        {
                            curFont = m.Groups[1].Value;
                            double fs;
                            if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fs))
                                curSize = Math.Max(4, Math.Min(90, fs));
                        }
                        else if (m.Groups[3].Success)
                        {
                            double a, d, e, f;
                            double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out a);
                            double.TryParse(m.Groups[6].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                            double.TryParse(m.Groups[7].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out e);
                            double.TryParse(m.Groups[8].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
                            tx = e;
                            ty = f;
                            tmScale = Math.Max(0.5, Math.Max(Math.Abs(a), Math.Abs(d)));
                        }
                        else if (m.Groups[9].Success)
                        {
                            double dx, dy;
                            if (double.TryParse(m.Groups[9].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dx)) tx += dx;
                            if (double.TryParse(m.Groups[10].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dy)) ty += dy;
                        }
                        else if (m.Groups[11].Success)
                        {
                            PdfFontMap fm;
                            fonts.TryGetValue(curFont, out fm);
                            string txt = DecodePdfOpText(m.Groups[11].Value, fm);
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                double effSz = Math.Max(5, Math.Min(90, curSize * tmScale));
                                frags.Add(new RawPdfFrag { Text = txt, X = tx, Y = ty, Size = effSz });
                            }
                        }
                        else if (m.Groups[13].Success)
                        {
                            tx = 0;
                            ty = 0;
                            tmScale = 1.0;
                        }
                    }
                }
                catch (RegexMatchTimeoutException) { }
            }

            if (frags.Count == 0) return sample;
            // Grupăm fragmentele de pe același rând (Y similar în coordonate PDF bottom-up)
            var groups = new List<List<RawPdfFrag>>();
            foreach (var f in frags.OrderByDescending(x => x.Y).ThenBy(x => x.X))
            {
                var grp = groups.LastOrDefault();
                if (grp != null && Math.Abs(grp[0].Y - f.Y) <= Math.Max(3.5, grp[0].Size * 0.45))
                    grp.Add(f);
                else
                    groups.Add(new List<RawPdfFrag> { f });
            }

            foreach (var grp in groups)
            {
                var ordered = grp.OrderBy(x => x.X).ToList();
                var sb = new StringBuilder();
                double prevX = ordered[0].X;
                for (int i = 0; i < ordered.Count; i++)
                {
                    if (i > 0 && ordered[i].X - prevX > ordered[i].Size * 0.25)
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != ' ' && !ordered[i].Text.StartsWith(" ", StringComparison.Ordinal))
                            sb.Append(' ');
                    }
                    sb.Append(ordered[i].Text);
                    prevX = ordered[i].X + ordered[i].Text.Length * ordered[i].Size * 0.45;
                }
                string clean = TextUtil.CollapseWs(sb.ToString());
                if (clean.Length == 0) continue;
                double avgH = ordered.Max(x => x.Size);
                double topY = Math.Max(0, ph - ordered[0].Y);
                double estW = Math.Min(pw, clean.Length * avgH * 0.48);
                double midX = ordered[0].X + estW / 2.0;
                sample.Lines.Add(new TextLine
                {
                    Text = clean,
                    X = ordered[0].X,
                    Y = topY,
                    Width = estW,
                    Height = avgH,
                    PageWidth = pw,
                    PageHeight = ph,
                    YRatio = Math.Max(0.0, Math.Min(1.0, topY / ph)),
                    XCenterRatio = midX / pw,
                    Centered = estW < pw * 0.72 && Math.Abs(midX - pw / 2.0) < pw * 0.16,
                    Heading = avgH >= 15
                });
                if (sample.Lines.Count >= 65) break;
            }
            return sample;
        }

        static string DecodePdfOpText(string raw, PdfFontMap font)
        {
            if (raw.StartsWith("[", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                var rx = new Regex(@"(\((?:\\.|[^\\()])*\)|<[0-9A-Fa-f\s]+>|[\-0-9\.]+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                try
                {
                    foreach (Match m in rx.Matches(raw.Substring(1, raw.Length - 2)))
                    {
                        string v = m.Value;
                        if (v.StartsWith("(", StringComparison.Ordinal) || v.StartsWith("<", StringComparison.Ordinal))
                            sb.Append(DecodePdfRawToken(v, font));
                        else
                        {
                            double num;
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out num) && num <= -130)
                                sb.Append(' ');
                        }
                    }
                }
                catch (RegexMatchTimeoutException) { }
                return sb.ToString();
            }
            return DecodePdfRawToken(raw, font);
        }

        static string DecodePdfRawToken(string tok, PdfFontMap font)
        {
            var bytes = new List<byte>();
            if (tok.StartsWith("(", StringComparison.Ordinal) && tok.EndsWith(")", StringComparison.Ordinal))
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
            else if (tok.StartsWith("<", StringComparison.Ordinal) && tok.EndsWith(">", StringComparison.Ordinal))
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

        static bool IsCoherentNativeSample(PageSample s)
        {
            if (s == null || s.Lines.Count == 0) return false;
            string joined = string.Join(" ", s.Lines.Select(l => l.Text));
            int letters = 0, vowels = 0, bad = 0, noiseSymbols = 0;
            foreach (char c in joined)
            {
                if (char.IsLetter(c))
                {
                    letters++;
                    char f = char.ToLowerInvariant(c);
                    if ("aeiouyăâîáéíóúäöü".IndexOf(f) >= 0) vowels++;
                }
                else if (c == '\uFFFD' || (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
                    bad++;
                else if ("=;*€$#@~^{}|\\".IndexOf(c) >= 0)
                    noiseSymbols++;
            }
            if (letters < 14) return false;
            if (bad > Math.Max(1, joined.Length / 25)) return false;
            if (noiseSymbols > Math.Max(4, letters / 8)) return false;
            if ((double)vowels / letters < 0.22) return false;

            var tokens = Regex.Matches(joined, @"[\p{L}]{1,30}").Cast<Match>().Select(m => m.Value).ToList();
            if (tokens.Count == 0) return false;
            int singleCharTokens = tokens.Count(t => t.Length == 1);
            // Spațieri sparte gen "C u p r i n s" -> respingem textul nativ ca să ruleze OCR curat
            if (tokens.Count >= 6 && singleCharTokens > tokens.Count * 0.40) return false;

            // Respingem hărți ToUnicode corupte (multe cuvinte fără vocale gen "dt st sst dtsds" sau litere amestecate "iilltEEi")
            int goodVowelWords = 0, vowelless = 0, camelflips = 0;
            foreach (var tok in tokens)
            {
                if (tok.Length < 2) continue;
                bool hasV = false;
                int flips = 0;
                for (int i = 0; i < tok.Length; i++)
                {
                    char f = char.ToLowerInvariant(tok[i]);
                    if ("aeiouyăâîáéíóúäöü".IndexOf(f) >= 0) hasV = true;
                    if (i > 0 && char.IsLower(tok[i - 1]) && char.IsUpper(tok[i])) flips++;
                }
                if (hasV && flips <= 1) goodVowelWords++;
                if (!hasV && tok.Length >= 2) vowelless++;
                if (flips >= 2) camelflips++;
            }
            int multiCount = tokens.Count(t => t.Length >= 2);
            if (multiCount >= 6 && (double)vowelless / multiCount > 0.30) return false;
            if (multiCount >= 6 && (double)camelflips / multiCount > 0.20) return false;
            return goodVowelWords >= 4;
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
                        int n, total = 0;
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

        // =====================================================================
        // EPUB / DOCX / FB2 / DJVU / RTF / TXT
        // =====================================================================

        static void ReadEpub(DocumentExtract doc, string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var cont = zip.GetEntry("META-INF/container.xml");
                if (cont == null) return;
                string opfPath = null;
                using (var s = cont.Open())
                {
                    var rf = XDocument.Load(s).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
                    if (rf != null && rf.Attribute("full-path") != null) opfPath = rf.Attribute("full-path").Value;
                }
                if (string.IsNullOrEmpty(opfPath)) return;
                var opfEntry = zip.GetEntry(opfPath) ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals(opfPath, StringComparison.OrdinalIgnoreCase));
                if (opfEntry == null) return;
                string baseDir = opfPath.Contains("/") ? opfPath.Substring(0, opfPath.LastIndexOf('/') + 1) : "";
                XDocument opf;
                using (var s = opfEntry.Open()) opf = XDocument.Load(s);

                var emb = new EmbeddedMeta { Source = "EpubOpf" };
                var titleEl = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "title");
                if (titleEl != null) emb.Title = TextUtil.CollapseWs(titleEl.Value);
                foreach (var cr in opf.Descendants().Where(e => e.Name.LocalName == "creator"))
                {
                    var role = cr.Attributes().FirstOrDefault(a => a.Name.LocalName == "role");
                    if (role != null && !string.Equals(role.Value, "aut", StringComparison.OrdinalIgnoreCase)) continue;
                    string c = TextUtil.CollapseWs(cr.Value);
                    if (c.Length >= 2) emb.Authors.Add(c);
                }
                var pubEl = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "publisher");
                if (pubEl != null) emb.Publisher = TextUtil.CollapseWs(pubEl.Value);
                var langEl = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "language");
                if (langEl != null) emb.Language = TextUtil.CollapseWs(langEl.Value);
                var subjEls = opf.Descendants().Where(e => e.Name.LocalName == "subject").Select(e => TextUtil.CollapseWs(e.Value)).Where(s => s.Length >= 2).Take(4).ToList();
                if (subjEls.Count > 0) emb.Subject = string.Join("; ", subjEls);
                var dateEl = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "date");
                if (dateEl != null)
                {
                    var ym = Regex.Match(dateEl.Value ?? "", @"\b(1[89]\d\d|20\d\d)\b");
                    if (ym.Success) emb.Year = int.Parse(ym.Value);
                }
                foreach (var idEl in opf.Descendants().Where(e => e.Name.LocalName == "identifier"))
                {
                    string v = Regex.Replace(idEl.Value ?? "", @"[\s\-]", "");
                    if (TextUtil.IsValidIsbn13(v) || TextUtil.IsValidIsbn10(v)) { emb.Isbn = v.ToUpperInvariant(); break; }
                }

                var manifest = opf.Descendants().Where(x => x.Name.LocalName == "item")
                    .Where(x => x.Attribute("id") != null && x.Attribute("href") != null)
                    .GroupBy(x => (string)x.Attribute("id")).ToDictionary(g => g.Key, g => (string)g.First().Attribute("href"));
                var spine = opf.Descendants().Where(x => x.Name.LocalName == "itemref")
                    .Select(x => (string)x.Attribute("idref"))
                    .Where(id => id != null && manifest.ContainsKey(id))
                    .Select(id => manifest[id]).ToList();

                int frontTake = Math.Min(6, spine.Count);
                var pickSpine = new List<int>();
                for (int i = 0; i < frontTake; i++) pickSpine.Add(i);
                if (spine.Count > frontTake)
                {
                    for (int i = Math.Max(frontTake, spine.Count - 2); i < spine.Count; i++) pickSpine.Add(i);
                }

                int totalChars = 0;
                for (int i = 0; i < spine.Count; i++)
                {
                    string fullZip = ResolveZipHref(baseDir, spine[i]);
                    var item = zip.GetEntry(fullZip) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, fullZip, StringComparison.OrdinalIgnoreCase));
                    if (item == null) continue;
                    string html;
                    using (var sr = new StreamReader(item.Open(), Encoding.UTF8, true)) html = sr.ReadToEnd();
                    string plain = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " "));
                    totalChars += Regex.Replace(plain, @"\s+", " ").Trim().Length;
                    if (pickSpine.Contains(i))
                    {
                        var sample = HtmlBlockLines(html, i, i >= frontTake);
                        if (sample.Lines.Count > 0) doc.Pages.Add(sample);
                    }
                }
                int estPages = Math.Max(1, (int)Math.Round(totalChars / 1800.0));
                doc.ExactPageCount = estPages;
                doc.PageCountSource = "EPUB text (~1800 car./pag.)";
                doc.PageCountConfidence = 70;
                emb.PageCount = estPages;
                doc.Embedded.Add(emb);
            }
        }

        static string ResolveZipHref(string baseDir, string href)
        {
            string norm = Uri.UnescapeDataString((href ?? "").Split('#')[0]);
            var parts = new List<string>();
            foreach (var seg in (baseDir + norm).Split('/'))
            {
                if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (seg != "." && seg.Length > 0) parts.Add(seg);
            }
            return string.Join("/", parts);
        }

        static PageSample HtmlBlockLines(string html, int pageIdx, bool isBack)
        {
            var sample = new PageSample { PageIndex = pageIdx, IsBackMatter = isBack, PageWidth = 1000, PageHeight = 1400 };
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
                string txt = TextUtil.CollapseWs(WebUtility.HtmlDecode(Regex.Replace(inner, "<[^>]+>", " ")));
                if (txt.Length == 0 || txt.Length > 260) continue;
                double h = tag == "h1" ? 26 : tag == "h2" ? 21 : tag == "h3" ? 18 : 12;
                if (attrs.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0) h = Math.Max(h, 22);
                bool centered = attrs.IndexOf("center", StringComparison.OrdinalIgnoreCase) >= 0 || tag.StartsWith("h", StringComparison.Ordinal);
                sample.Lines.Add(new TextLine
                {
                    Text = txt, Height = h, PageWidth = 1000, PageHeight = 1400,
                    YRatio = Math.Min(0.95, 0.05 + idx * 0.03), XCenterRatio = centered ? 0.5 : 0.35,
                    Centered = centered, Heading = tag.StartsWith("h", StringComparison.Ordinal)
                });
                idx++;
                if (sample.Lines.Count >= 45) break;
            }
            return sample;
        }

        static void ReadDocx(DocumentExtract doc, string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var emb = new EmbeddedMeta { Source = "DocxCore" };
                var core = zip.GetEntry("docProps/core.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("docProps/core.xml", StringComparison.OrdinalIgnoreCase));
                if (core != null)
                {
                    using (var s = core.Open())
                    {
                        var x = XDocument.Load(s);
                        var t = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "title");
                        if (t != null) emb.Title = Regex.Replace(TextUtil.CollapseWs(t.Value), @"^Microsoft Word\s*-\s*", "", RegexOptions.IgnoreCase).Trim();
                        var cr = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "creator");
                        if (cr != null && !string.IsNullOrWhiteSpace(cr.Value)) emb.Authors.Add(TextUtil.CollapseWs(cr.Value));
                        var dt = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "created");
                        if (dt != null)
                        {
                            var ym = Regex.Match(dt.Value ?? "", @"\b(19\d\d|20\d\d)\b");
                            if (ym.Success) emb.Year = int.Parse(ym.Value);
                        }
                    }
                }
                var app = zip.GetEntry("docProps/app.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("docProps/app.xml", StringComparison.OrdinalIgnoreCase));
                if (app != null)
                {
                    using (var s = app.Open())
                    {
                        var x = XDocument.Load(s);
                        var pg = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "Pages");
                        int n;
                        if (pg != null && int.TryParse(pg.Value, out n) && n > 0)
                        {
                            doc.ExactPageCount = n;
                            doc.PageCountSource = "DOCX docProps/app.xml";
                            doc.PageCountConfidence = 95;
                            emb.PageCount = n;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(emb.Title) || emb.Authors.Count > 0 || emb.Year.HasValue) doc.Embedded.Add(emb);

                var mainDoc = zip.GetEntry("word/document.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase));
                if (mainDoc == null) return;
                using (var s = mainDoc.Open())
                {
                    var x = XDocument.Load(s);
                    var sample = new PageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
                    int idx = 0;
                    int totalDocChars = 0;
                    foreach (var p in x.Descendants().Where(e => e.Name.LocalName == "p"))
                    {
                        string txt = TextUtil.CollapseWs(string.Concat(p.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value)));
                        if (txt.Length == 0) continue;
                        totalDocChars += txt.Length + 1;
                        if (sample.Lines.Count < 45)
                        {
                            var pStyle = p.Descendants().FirstOrDefault(e => e.Name.LocalName == "pStyle");
                            string styleVal = pStyle != null ? (pStyle.Attributes().Select(a => a.Value).FirstOrDefault() ?? "") : "";
                            var jc = p.Descendants().FirstOrDefault(e => e.Name.LocalName == "jc");
                            string jcVal = jc != null ? (jc.Attributes().Select(a => a.Value).FirstOrDefault() ?? "") : "";
                            double sz = 12;
                            foreach (var szEl in p.Descendants().Where(e => e.Name.LocalName == "sz"))
                            {
                                var va = szEl.Attributes().FirstOrDefault();
                                double hp;
                                if (va != null && double.TryParse(va.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hp))
                                    sz = Math.Max(sz, hp / 2.0);
                            }
                            bool heading = styleVal.IndexOf("Title", StringComparison.OrdinalIgnoreCase) >= 0 || styleVal.IndexOf("Heading", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (styleVal.IndexOf("Title", StringComparison.OrdinalIgnoreCase) >= 0) sz = Math.Max(sz, 24);
                            sample.Lines.Add(new TextLine
                            {
                                Text = txt, Height = sz, PageWidth = 1000, PageHeight = 1400,
                                YRatio = Math.Min(0.95, 0.05 + (idx++) * 0.025),
                                Centered = string.Equals(jcVal, "center", StringComparison.OrdinalIgnoreCase) || heading,
                                Heading = heading
                            });
                        }
                    }
                    if (sample.Lines.Count > 0) doc.Pages.Add(sample);
                    if (doc.ExactPageCount == 0 && totalDocChars > 0)
                    {
                        doc.ExactPageCount = Math.Max(1, (int)Math.Round(totalDocChars / 1800.0));
                        doc.PageCountSource = "DOCX text (~1800 car./pag.)";
                        doc.PageCountConfidence = 72;
                    }
                }
            }
        }

        static void ReadFb2(DocumentExtract doc, string path)
        {
            var x = XDocument.Load(path);
            var emb = new EmbeddedMeta { Source = "Fb2" };
            var ti = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "title-info");
            if (ti != null)
            {
                var bt = ti.Descendants().FirstOrDefault(e => e.Name.LocalName == "book-title");
                if (bt != null) emb.Title = TextUtil.CollapseWs(bt.Value);
                foreach (var a in ti.Descendants().Where(e => e.Name.LocalName == "author"))
                {
                    string fn = string.Join(" ", new[] {
                        a.Descendants().FirstOrDefault(e => e.Name.LocalName == "first-name"),
                        a.Descendants().FirstOrDefault(e => e.Name.LocalName == "middle-name"),
                        a.Descendants().FirstOrDefault(e => e.Name.LocalName == "last-name")
                    }.Where(el => el != null).Select(el => el.Value.Trim()).Where(v => v.Length > 0));
                    if (fn.Length >= 2) emb.Authors.Add(fn);
                }
                var dt = ti.Descendants().FirstOrDefault(e => e.Name.LocalName == "date");
                if (dt != null)
                {
                    var ym = Regex.Match(dt.Value ?? "", @"\b(1[89]\d\d|20\d\d)\b");
                    if (ym.Success) emb.Year = int.Parse(ym.Value);
                }
            }
            doc.Embedded.Add(emb);
            int chars = string.Concat(x.Descendants().Where(e => e.Name.LocalName == "body").Select(e => e.Value)).Length;
            doc.ExactPageCount = Math.Max(1, (int)Math.Round(chars / 1800.0));
            doc.PageCountSource = "FB2 text (~1800 car./pag.)";
            doc.PageCountConfidence = 65;
        }

        static void ReadDjvu(DocumentExtract doc, string path)
        {
            byte[] buf = File.ReadAllBytes(path);
            if (buf.Length < 16) return;
            string raw = Encoding.GetEncoding(28591).GetString(buf, 0, Math.Min(buf.Length, 256 * 1024));
            // Număr de pagini din DIRM chunk (bytes big-endian după flags la offset +1 după size)
            int dirm = raw.IndexOf("DIRM", StringComparison.Ordinal);
            if (dirm >= 0 && dirm + 11 < buf.Length)
            {
                int count = (buf[dirm + 9] << 8) | buf[dirm + 10];
                if (count > 0 && count < 10000)
                {
                    doc.ExactPageCount = count;
                    doc.PageCountSource = "DJVU DIRM";
                    doc.PageCountConfidence = 95;
                }
            }
        }

        static void ReadRtf(DocumentExtract doc, string path)
        {
            string raw = File.ReadAllText(path, Encoding.ASCII);
            string plain = Regex.Replace(raw, @"\\'[0-9a-fA-F]{2}|\\[a-zA-Z]+-?\d*\s?|[{}\r\n]+", " ");
            plain = TextUtil.CollapseWs(plain);
            var sample = new PageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
            int idx = 0;
            foreach (var part in plain.Split(new[] { "  " }, StringSplitOptions.RemoveEmptyEntries))
            {
                sample.Lines.Add(new TextLine { Text = part.Trim(), Height = 12, YRatio = Math.Min(0.95, 0.05 + (idx++) * 0.03) });
                if (sample.Lines.Count >= 40) break;
            }
            if (sample.Lines.Count > 0) doc.Pages.Add(sample);
            doc.ExactPageCount = Math.Max(1, (int)Math.Round(plain.Length / 1800.0));
            doc.PageCountSource = "RTF text (~1800 car./pag.)";
            doc.PageCountConfidence = 60;
        }

        static void ReadTxt(DocumentExtract doc, string path)
        {
            string plain = File.ReadAllText(path, Encoding.UTF8);
            var sample = new PageSample { PageIndex = 0, PageWidth = 1000, PageHeight = 1400 };
            int idx = 0;
            foreach (var l in plain.Replace("\r\n", "\n").Split('\n'))
            {
                string s = TextUtil.CollapseWs(l);
                if (s.Length == 0) continue;
                sample.Lines.Add(new TextLine { Text = s, Height = 12, YRatio = Math.Min(0.95, 0.05 + (idx++) * 0.025) });
                if (sample.Lines.Count >= 45) break;
            }
            if (sample.Lines.Count > 0) doc.Pages.Add(sample);
            doc.ExactPageCount = Math.Max(1, (int)Math.Round(plain.Length / 1800.0));
            doc.PageCountSource = "TXT (~1800 car./pag.)";
            doc.PageCountConfidence = 60;
        }
    }
}
