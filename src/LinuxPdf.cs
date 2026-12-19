using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BookDownloader;

namespace MetadataDetector
{
    /// <summary>
    /// Linux: paginile PDF se desenează cu Poppler (pdftoppm, pdfinfo; licență GPL, din depozitele distribuției),
    /// în locul lui Windows.Data.Pdf. Aceleași dimensiuni ca pe Windows: 1800 px lățime (2400 la paginile duble).
    /// </summary>
    public static class LinuxPdf
    {
        public static string PdfToPpm { get { return Platform.Which("pdftoppm"); } }
        public static string PdfInfo { get { return Platform.Which("pdfinfo"); } }
        public static bool Available { get { return PdfToPpm != null && PdfInfo != null; } }

        static readonly Regex PagesRx = new Regex(@"^Pages:\s+(\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public static int PageCount(string pdf, out string error)
        {
            error = "";
            string exe = PdfInfo;
            if (exe == null) { error = "lipsește pdfinfo (pachetul poppler-utils)"; return 0; }
            string o;
            int code = Platform.Run(exe, Platform.Quote(pdf), out o, 30000);
            var m = PagesRx.Match(o ?? "");
            int n;
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
            error = "pdfinfo nu poate citi PDF-ul (cod " + code + "): " + Shorten(o);
            return 0;
        }

        static string Shorten(string s)
        {
            s = (s ?? "").Trim().Split('\n')[0].Trim();
            return s.Length > 160 ? s.Substring(0, 160) + "…" : s;
        }

        /// <summary>Desenează o pagină (index de la 0) ca PNG sau JPEG, cu lățimea dată. Întoarce calea fișierului sau null.</summary>
        public static string RenderPage(string pdf, int index, string outPrefix, int width, bool jpeg, out string error)
        {
            error = "";
            string exe = PdfToPpm;
            if (exe == null) { error = "lipsește pdftoppm (pachetul poppler-utils)"; return null; }
            string args = (jpeg ? "-jpeg -jpegopt quality=88" : "-png") + " -scale-to-x " + width + " -scale-to-y -1 -f " + (index + 1) + " -l " + (index + 1) +
                          " -singlefile " + Platform.Quote(pdf) + " " + Platform.Quote(outPrefix);
            string o;
            int code = Platform.Run(exe, args, out o, 120000);
            string file = outPrefix + (jpeg ? ".jpg" : ".png");
            if (code == 0 && File.Exists(file)) return file;
            error = "pdftoppm a eșuat la pagina " + (index + 1) + " (cod " + code + "): " + Shorten(o);
            return null;
        }

        /// <summary>Lățimea și înălțimea unei imagini PNG (din antet).</summary>
        public static bool PngSize(string file, out int w, out int h)
        {
            w = h = 0;
            try
            {
                var b = new byte[24];
                using (var fs = File.OpenRead(file)) if (fs.Read(b, 0, 24) < 24) return false;
                if (b[1] != 'P' || b[2] != 'N' || b[3] != 'G') return false;
                w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
                h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
                return w > 0 && h > 0;
            }
            catch { return false; }
        }

        /// <summary>O pagină ca PNG pentru OCR: 1800 px lățime, 2400 la paginile duble (ca pe Windows).</summary>
        public static string RenderForOcr(string pdf, int idx, string prefix, out string err)
        {
            string file = RenderPage(pdf, idx, prefix, 1800, false, out err);
            int w, h;
            if (file != null && PngSize(file, out w, out h) && w > h * 1.22)
                file = RenderPage(pdf, idx, prefix, 2400, false, out err) ?? file;
            return file;
        }

        /// <summary>Paginile cerute ca PNG (pentru Tesseract): indice → fișier.</summary>
        public static Dictionary<int, string> RenderPages(string pdf, IList<int> pageIndices, string outDir, out int exactPageCount, out string error)
        {
            var res = new Dictionary<int, string>();
            exactPageCount = PageCount(pdf, out error);
            if (exactPageCount <= 0) return res;
            Directory.CreateDirectory(outDir);
            foreach (int idx in pageIndices.Distinct().OrderBy(i => i))
            {
                if (idx < 0 || idx >= exactPageCount) continue;
                string err;
                string file = RenderForOcr(pdf, idx, Path.Combine(outDir, "p" + idx.ToString(CultureInfo.InvariantCulture)), out err);
                if (file != null) res[idx] = file;
                else if (err.Length > 0) error = err;
            }
            return res;
        }
    }
}
