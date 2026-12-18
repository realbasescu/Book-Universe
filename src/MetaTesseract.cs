using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MetadataDetector
{
    /// <summary>
    /// Tesseract OCR (https://github.com/tesseract-ocr/tesseract, licență Apache 2.0): rezerva pentru limbile fără OCR în Windows.
    /// Programul și fișierele de limbă (tessdata_fast, Apache 2.0) se descarcă doar la cererea utilizatorului, din sursele oficiale.
    /// </summary>
    public static class TesseractOcr
    {
        /// <summary>Folderul în care e instalat Tesseract (tesseract.exe + tessdata); null = nu e folosit.</summary>
        public static string InstallDir = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_TESSERACT");

        // codul ISO al limbii → numele fișierului de limbă al Tesseract
        static readonly Dictionary<string, string> Codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ro", "ron" }, { "en", "eng" }, { "fr", "fra" }, { "de", "deu" }, { "it", "ita" }, { "es", "spa" }, { "pt", "por" },
            { "nl", "nld" }, { "pl", "pol" }, { "hu", "hun" }, { "cs", "ces" }, { "sk", "slk" }, { "sv", "swe" }, { "da", "dan" },
            { "nb", "nor" }, { "fi", "fin" }, { "el", "ell" }, { "ru", "rus" }, { "uk", "ukr" }, { "bg", "bul" }, { "hr", "hrv" },
            { "sl", "slv" }, { "sr", "srp_latn" }, { "tr", "tur" }, { "ca", "cat" }, { "lt", "lit" }, { "lv", "lav" }, { "et", "est" },
            { "la", "lat" },
        };

        public static string CodeFor(string lang)
        {
            string c;
            return lang != null && Codes.TryGetValue(lang, out c) ? c : null;
        }

        public static IEnumerable<string> KnownLanguages { get { return Codes.Keys; } }

        public static string Exe
        {
            get { return string.IsNullOrEmpty(InstallDir) ? null : Path.Combine(InstallDir, "tesseract.exe"); }
        }

        public static string DataDir
        {
            get { return string.IsNullOrEmpty(InstallDir) ? null : Path.Combine(InstallDir, "tessdata"); }
        }

        public static bool Installed
        {
            get { try { return Exe != null && File.Exists(Exe); } catch { return false; } }
        }

        /// <summary>Tesseract poate citi limba (programul + fișierul limbii sunt pe disc).</summary>
        public static bool Has(string lang)
        {
            string c = CodeFor(lang);
            if (c == null || !Installed) return false;
            try { return File.Exists(Path.Combine(DataDir, c + ".traineddata")); } catch { return false; }
        }

        /// <summary>Limbile pe care Tesseract le are acum (coduri ISO).</summary>
        public static List<string> InstalledLanguages()
        {
            var res = new List<string>();
            if (!Installed) return res;
            foreach (var kv in Codes)
                try { if (File.Exists(Path.Combine(DataDir, kv.Value + ".traineddata"))) res.Add(kv.Key); } catch { }
            return res;
        }

        /// <summary>„fra+eng” pentru limbile cerute care există pe disc (prima e cea principală), sau null.</summary>
        public static string LangArg(params string[] langs)
        {
            var codes = new List<string>();
            foreach (var l in langs)
            {
                if (!Has(l)) continue;
                string c = CodeFor(l);
                if (!codes.Contains(c)) codes.Add(c);
            }
            return codes.Count == 0 ? null : string.Join("+", codes.Take(3));
        }

        /// <summary>OCR pe o imagine: o pagină cu rândurile găsite (coordonate în pixeli), sau null.</summary>
        public static PageSample Recognize(string imagePath, string tessLangs, int pageIndex, out string error)
        {
            error = "";
            if (!Installed) { error = "Tesseract nu e instalat"; return null; }
            if (string.IsNullOrEmpty(tessLangs)) { error = "Tesseract nu are limba cerută"; return null; }
            string tsv;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Exe,
                    Arguments = "\"" + imagePath + "\" stdout -l " + tessLangs + " --psm 3 --tessdata-dir \"" + DataDir + "\" tsv",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = InstallDir
                };
                psi.EnvironmentVariables["OMP_THREAD_LIMIT"] = "2";   // să nu ocupe tot procesorul
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(90000))
                    {
                        try { p.Kill(); } catch { }
                        error = "Timeout Tesseract";
                        return null;
                    }
                    tsv = outTask.Result;
                    if (p.ExitCode != 0)
                    {
                        string e = (errTask.Result ?? "").Trim();
                        error = "Tesseract a ieșit cu codul " + p.ExitCode + (e.Length > 0 ? ": " + e.Split('\n')[0].Trim() : "");
                        return null;
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
            return ParseTsv(tsv, pageIndex);
        }

        /// <summary>Ieșirea „tsv” a Tesseract: nivel 1 = pagina, 4 = rândul, 5 = cuvântul.</summary>
        internal static PageSample ParseTsv(string tsv, int pageIndex)
        {
            var page = new PageSample { PageIndex = pageIndex, PageWidth = 1, PageHeight = 1 };
            var lines = new List<KeyValuePair<string, int[]>>();
            var words = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var raw in (tsv ?? "").Split('\n'))
            {
                var f = raw.TrimEnd('\r').Split('\t');
                if (f.Length < 12) continue;
                int level;
                if (!int.TryParse(f[0], out level)) continue;   // antetul
                int left, top, width, height;
                if (!int.TryParse(f[6], out left) || !int.TryParse(f[7], out top) || !int.TryParse(f[8], out width) || !int.TryParse(f[9], out height)) continue;
                string key = f[2] + "." + f[3] + "." + f[4];
                if (level == 1) { page.PageWidth = Math.Max(1, width); page.PageHeight = Math.Max(1, height); }
                else if (level == 4) lines.Add(new KeyValuePair<string, int[]>(key, new[] { left, top, width, height }));
                else if (level == 5)
                {
                    double conf;
                    double.TryParse(f[10], NumberStyles.Float, CultureInfo.InvariantCulture, out conf);
                    string text = f[11].Trim();
                    if (text.Length == 0 || conf < 0) continue;
                    List<string> l;
                    if (!words.TryGetValue(key, out l)) { l = new List<string>(); words[key] = l; }
                    l.Add(text);
                }
            }
            foreach (var kv in lines)
            {
                List<string> ws;
                if (!words.TryGetValue(kv.Key, out ws)) continue;
                var b = kv.Value;
                var tl = WinRtPdfOcrWorker.MakeOcrLine(page, b[0], b[1], Math.Max(1, b[2]), Math.Max(1, b[3]), string.Join(" ", ws));
                if (tl != null) page.Lines.Add(tl);
            }
            return page;
        }
    }

    /// <summary>Limbile întâlnite în lucrări scanate pentru care nu există OCR (nici în Windows, nici în Tesseract): pentru anunț.</summary>
    public static class OcrSupport
    {
        static readonly HashSet<string> missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void NoteMissing(string lang)
        {
            if (string.IsNullOrEmpty(lang) || TesseractOcr.CodeFor(lang) == null) return;
            lock (missing) missing.Add(lang.ToLowerInvariant());
        }

        public static List<string> TakeMissing()
        {
            lock (missing)
            {
                var l = missing.ToList();
                missing.Clear();
                return l;
            }
        }
    }
}
