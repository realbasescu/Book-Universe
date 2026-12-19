using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace BookDownloader
{
    /// <summary>
    /// Siguranța fișierelor descărcate: recunoaște tipul real după primii octeți (nu după nume), respinge
    /// programele și scripturile, marchează fișierele ca venite de pe internet (Windows le tratează cu prudență)
    /// și, pentru fișierele găsite pe site-uri necunoscute, le scanează cu Microsoft Defender.
    /// </summary>
    public static class FileSafety
    {
        /// <summary>Formatele de carte acceptate pentru fișierele găsite pe web.</summary>
        public static readonly string[] BookTypes = { "pdf", "epub", "djvu", "mobi", "fb2", "txt" };

        /// <summary>Tipul real al fișierului după primii octeți: pdf, epub, djvu, mobi, fb2, txt, html, exe, zip, ole, rar, 7z, script sau null.</summary>
        public static string Sniff(byte[] b, int len)
        {
            if (len <= 0) return null;
            Func<int, string, bool> at = (off, sig) =>
            {
                if (off + sig.Length > len) return false;
                for (int i = 0; i < sig.Length; i++) if (b[off + i] != (byte)sig[i]) return false;
                return true;
            };
            string head = Encoding.ASCII.GetString(b, 0, Math.Min(len, 1024));
            if (at(0, "MZ")) return "exe";
            if (at(0, "%PDF") || (len > 8 && head.IndexOf("%PDF-", StringComparison.Ordinal) >= 0 && head.IndexOf("%PDF-", StringComparison.Ordinal) < 1024)) return "pdf";
            if (at(0, "AT&TFORM")) return "djvu";
            if (at(60, "BOOKMOBI") || at(60, "TEXtREAd")) return "mobi";
            if (at(0, "PK\x03\x04"))
                return head.Contains("mimetypeapplication/epub+zip") ? "epub" : "zip";
            if (at(0, "\xD0\xCF\x11\xE0")) return "ole";            // .doc, .xls, .msi: pot conține macro-uri
            if (at(0, "Rar!")) return "rar";
            if (at(0, "7z\xBC\xAF")) return "7z";
            if (at(0, "ITSF")) return "chm";
            if (at(0, "{\\rtf")) return "rtf";
            string t = head.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').ToLowerInvariant();
            if (t.StartsWith("<?xml") && head.Contains("FictionBook")) return "fb2";
            if (t.StartsWith("<!doctype html") || t.StartsWith("<html") || t.StartsWith("<head") || t.StartsWith("<body")) return "html";
            if (t.StartsWith("#!") || t.StartsWith("@echo") || t.StartsWith("<script") || t.StartsWith("<?php") || t.StartsWith("<job") || t.StartsWith("<hta")) return "script";
            // text: fără octeți nuli și aproape numai caractere tipăribile
            int bad = 0, n = Math.Min(len, 4096);
            for (int i = 0; i < n; i++) { byte c = b[i]; if (c == 0) return null; if (c < 9 || (c > 13 && c < 32)) bad++; }
            return bad * 50 < n ? "txt" : null;
        }

        /// <summary>
        /// null = fișierul poate fi păstrat; altfel motivul respingerii. strict = fișier de pe un site necunoscut:
        /// se acceptă doar formatele de carte.
        /// </summary>
        public static string Check(byte[] b, int len, bool strict)
        {
            string type = Sniff(b, len);
            if (type == "exe" || type == "script") return "fișierul primit este un program sau un script, nu o carte (respins)";
            if (!strict) return null;
            if (type == null) return "format necunoscut (respins: se acceptă doar PDF, EPUB, DjVu, MOBI, FB2, TXT)";
            if (!BookTypes.Contains(type)) return "fișier " + type.ToUpperInvariant() + " (respins: se acceptă doar PDF, EPUB, DjVu, MOBI, FB2, TXT)";
            return null;
        }

        // ------------------------------------------------------------------ „Mark of the Web”
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        /// <summary>
        /// Marchează fișierul ca descărcat de pe internet (fluxul Zone.Identifier, ca browserele): Windows și
        /// cititoarele de PDF îl deschid apoi cu restricțiile pentru fișiere din afara calculatorului.
        /// </summary>
        public static void MarkFromInternet(string path, string url)
        {
            if (Platform.IsLinux)
            {
                // pe Linux, browserele păstrează sursa în atributul extins „user.xdg.origin.url” (specificația freedesktop)
                string src = "";
                try { src = new Uri(url).GetLeftPart(UriPartial.Path); } catch { }
                if (src.Length > 0) Platform.SetXattr(path, "user.xdg.origin.url", src);
                return;
            }
            try
            {
                string full = Path.GetFullPath(path);
                using (var h = CreateFile(@"\\?\" + full + ":Zone.Identifier", 0x40000000 /*GENERIC_WRITE*/, 0, IntPtr.Zero, 2 /*CREATE_ALWAYS*/, 0x80, IntPtr.Zero))
                {
                    if (h.IsInvalid) return;
                    using (var fs = new FileStream(h, FileAccess.Write))
                    {
                        string host = "";
                        try { host = new Uri(url).GetLeftPart(UriPartial.Path); } catch { }
                        var data = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n" + (host.Length > 0 ? "HostUrl=" + host + "\r\n" : ""));
                        fs.Write(data, 0, data.Length);
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ Microsoft Defender (Linux: ClamAV, dacă e instalat)
        /// <summary>Antivirusul cu care se scanează fișierele de pe site-uri necunoscute.</summary>
        public static string ScannerName { get { return Platform.IsLinux ? "ClamAV" : "Microsoft Defender"; } }

        /// <summary>Pentru texte: „scanate cu …”.</summary>
        public static string ScanPhrase { get { return Platform.IsLinux ? "ClamAV (dacă e instalat)" : "Microsoft Defender"; } }

        public static bool ScannerInstalled { get { return DefenderPath() != null; } }

        static string DefenderPath()
        {
            if (Platform.IsLinux) return Platform.Which("clamdscan") ?? Platform.Which("clamscan");

            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string p = Path.Combine(root, "Windows Defender", "MpCmdRun.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        /// <summary>
        /// Scanează fișierul cu Microsoft Defender. Rezultat: true = curat, false = amenințare găsită,
        /// null = scanarea nu a fost posibilă (Defender lipsește sau e înlocuit de alt antivirus).
        /// </summary>
        public static async Task<bool?> ScanAsync(string path, CancellationToken ct)
        {
            string exe = DefenderPath();
            if (exe == null) return null;
            return await Task.Run(() =>
            {
                try
                {
                    var psi = Platform.IsLinux
                        ? new ProcessStartInfo(exe, (exe.EndsWith("clamdscan", StringComparison.Ordinal) ? "--fdpass " : "") + "--no-summary " + Platform.Quote(path))
                        : new ProcessStartInfo(exe, "-Scan -ScanType 3 -File \"" + path + "\" -DisableRemediation")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (var p = Process.Start(psi))
                    {
                        p.StandardOutput.ReadToEnd();
                        if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } return (bool?)null; }
                        if (p.ExitCode == 0) return true;
                        if (p.ExitCode == (Platform.IsLinux ? 1 : 2)) return false;
                        return (bool?)null;
                    }
                }
                catch { return (bool?)null; }
            }, ct).ConfigureAwait(false);
        }

        /// <summary>Extensia potrivită tipului real (pentru fișierele găsite pe web, al căror nume poate minți).</summary>
        public static string ExtensionFor(string path)
        {
            try
            {
                var buf = new byte[4096];
                int n;
                using (var fs = File.OpenRead(path)) n = fs.Read(buf, 0, buf.Length);
                string t = Sniff(buf, n);
                return t != null && BookTypes.Contains(t) ? t : null;
            }
            catch { return null; }
        }
    }
}
