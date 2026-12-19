using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MetadataDetector;

namespace BookDownloader
{
    /// <summary>
    /// Componentele de limbă pentru detectarea datelor cărților.
    /// Recomandat: limbile instalate în Windows (dicționar = „Tastare de bază”, OCR = „Recunoaștere optică a caracterelor”; componente Microsoft).
    /// Rezervă, la cererea utilizatorului: dicționare Hunspell (LibreOffice, licențe libere, copiate nemodificate în release-ul „dictionare-…”)
    /// și Tesseract OCR (Apache 2.0) cu fișierele de limbă tessdata_fast (Apache 2.0), descărcate din sursele oficiale.
    /// Fiecare fișier e verificat cu amprenta lui (SHA-256 / SHA-1 git) înainte de folosire.
    /// </summary>
    public static class LanguagePacks
    {
        public sealed class Pack
        {
            public readonly string File, Hash;
            public readonly long Size;
            public Pack(string file, long size, string hash) { File = file; Size = size; Hash = hash; }
        }

        // release-ul cu dicționarele (fișiere nemodificate din https://github.com/LibreOffice/dictionaries, commit 79195b0)
        public const string DictTag = "dictionare-2026-12-19";
        public const string DictSource = "https://github.com/LibreOffice/dictionaries/tree/79195b017e6d70151337856c59e7d13d311d6630";

        // Tesseract: instalatorul oficial pentru Windows (construit de UB Mannheim, publicat de proiectul tesseract-ocr)
        public const string TessVersion = "5.5.3";
        public const string TessUrl = "https://github.com/tesseract-ocr/tesseract/releases/download/5.5.3/tesseract-ocr-w64-setup-5.5.3.20260724.exe";
        public const long TessSize = 26573224;
        public const string TessSha256 = "bee9e3434bd94fd65387d9be28cd467a41f61b1275383b55b0f59a1331270ae4";
        public const string TessDataCommit = "87416418657359cb625c412a48b6e1d6d41c29bd";
        public const string TessDataLicenseSha1 = "d645695673349e3947e8e5ae42332d0ac3164cd7";

        static readonly Dictionary<string, Pack> Dicts = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase)
        {
            { "bg", new Pack("dictionar-bg.zip", 349709, "f9a20ef6fc2c1783b6c8d7a7e6e6ef85bc67da5f0775750c352e288920af3681") },
            { "ca", new Pack("dictionar-ca.zip", 803982, "efc61c65d4165bd5552088830af460a2b106f3695404ba7742d5326f2ccb1a5a") },
            { "cs", new Pack("dictionar-cs.zip", 1037620, "6316ac0f23d78ebaeed1402bfb53192feeaa44ad0ae7c0b41c03ce100428faba") },
            { "da", new Pack("dictionar-da.zip", 966183, "c4bd9979124d7ad5efe71fc3e91db3124361402e2df13048afc3374a91111dc2") },
            { "de", new Pack("dictionar-de.zip", 1317697, "fb047b327566d705c71b15a9a432cd74184ab9f83f16f8db3e579b7469fa50ea") },
            { "el", new Pack("dictionar-el.zip", 2178788, "eb554819799c9aff70c9ebe85640058291bd303c83bc78d8637697dced427f94") },
            { "en", new Pack("dictionar-en.zip", 253993, "c5748030f006241fd9e33418febccd7df7b067ba669322e8f05f158f482779c6") },
            { "es", new Pack("dictionar-es.zip", 318460, "5e21262a536388af7d5b4f799a2a0e9df5b4dbf51e021eef7633c792483b65e7") },
            { "et", new Pack("dictionar-et.zip", 930571, "2353de16d72a8be960bce0387aeb9d1286d67e9ebdcb0acdc0bc60a7fd2098aa") },
            { "fr", new Pack("dictionar-fr.zip", 389766, "a0c38e7737f5fc41c8b8387fed36f83644baa25385fe7327d9b8c1aa4c4da99f") },
            { "hr", new Pack("dictionar-hr.zip", 272031, "0bc48e13bb97aeead8789671177142a8284a4d1ed3ff3125ba0dc9c4c7dac23e") },
            { "hu", new Pack("dictionar-hu.zip", 905132, "7be89aa2586f43cf9a64708ee87c511abdbc9fdf88e9bbb84861e77da11162a2") },
            { "it", new Pack("dictionar-it.zip", 419562, "dc69ca6ea26320cde05d370df46e8b5ea3ea01b3a5aeea960447362d913830c3") },
            { "lt", new Pack("dictionar-lt.zip", 377857, "7b83c70063a15a6812d6d98bdf675583f36c69a70d511d1d79364be2c292f715") },
            { "lv", new Pack("dictionar-lv.zip", 411987, "8ce2e2fd84dd7547b9759478ca3581da4cd764faacb047437ab897a70de26ea8") },
            { "nb", new Pack("dictionar-nb.zip", 2059209, "717ecbbb559fe4957f43c3a83bdf4a03e265afe78f470890af60eae835cc0889") },
            { "nl", new Pack("dictionar-nl.zip", 884695, "928b2ab9db831f07536b164999e8285e397fc4b495587861dba86fa1c6aab340") },
            { "pl", new Pack("dictionar-pl.zip", 1354363, "fa2ce79d0fd3fc77e9e94c4e111398d6e6fd415abbcc5eb1a48f084f1980ecf1") },
            { "pt", new Pack("dictionar-pt.zip", 282324, "ad884273616ff10e7d768855d4029682956bce048113ad807f95842198b26b2d") },
            { "ro", new Pack("dictionar-ro.zip", 670170, "3b9cfe75d22e9ad5be6f8b6de2a1ee5d620f2457b38b792190a9a41f6f96130e") },
            { "ru", new Pack("dictionar-ru.zip", 648955, "5d86f94f935918870bd9b2c1e3976a9ad0f7e693fc0295f276c38806b3b8e49d") },
            { "sk", new Pack("dictionar-sk.zip", 715997, "edd79a094b082778464f7ab9a7d9752f7d3fe857c605b2b37aed48f3beaa9fcc") },
            { "sl", new Pack("dictionar-sl.zip", 1229707, "32b7e2973c83ec0f3d90c63f20b69bba518ef622b3b46f1af51b0ad21021884e") },
            { "sr", new Pack("dictionar-sr.zip", 1064528, "c48a09a6ec8a6a407ac98e0cf2bc391fcc1c0ebbfebbf5da375b686e098eae33") },
            { "sv", new Pack("dictionar-sv.zip", 1285601, "a4ac2954a7497893610f6565a3dcb831496535640b9000c4cc4c73fcea7a1f37") },
            { "uk", new Pack("dictionar-uk.zip", 1601319, "16a715903dbbb1f5b8ceaea79c62aa2ce7349a33eb9b01c0cbf7b0abd13dd77c") },
        };
        static readonly Dictionary<string, Pack> TessData = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase)
        {
            { "ro", new Pack("ron.traineddata", 2376323, "04cd2bc7b471431354e9446e973f3472f442e189") },
            { "en", new Pack("eng.traineddata", 4113088, "bbef4675053b5b468cdb477053e28b1c698ba08e") },
            { "fr", new Pack("fra.traineddata", 1130365, "d9e2b2160be0d1ca3b8f1bf2730fae476ef3b4a6") },
            { "de", new Pack("deu.traineddata", 1525436, "97ed7b2b60f2771c07040660ef0f6daf596dc7bf") },
            { "it", new Pack("ita.traineddata", 2701314, "edbffbe0e51892b240630b5eeabededa7e7c9c4f") },
            { "es", new Pack("spa.traineddata", 2294433, "72e901f13ca52cfe34cf239a368b9ed3c0ddaf26") },
            { "pt", new Pack("por.traineddata", 1982756, "e9f373e95c66b4bf557c263721ef31f78e5bc301") },
            { "nl", new Pack("nld.traineddata", 6050296, "53ce95a9c2488a9a0228939944a184157373d0ae") },
            { "pl", new Pack("pol.traineddata", 4765518, "2382f568f0ce0c4c0a7f4380a291255514e5e97f") },
            { "hu", new Pack("hun.traineddata", 5296273, "5d24fa8e922d6b57853dcb0cc490060c76643cab") },
            { "cs", new Pack("ces.traineddata", 3795684, "dd6fc79a62f9fcd1c7c6da06b31bb4fdb10dc173") },
            { "sk", new Pack("slk.traineddata", 4427661, "ca99e3e82f69a0e16b48cdfec3c4e706758269f2") },
            { "sv", new Pack("swe.traineddata", 4167034, "684e1fa66e4a55b983febf5f9ed04f26ad946e59") },
            { "da", new Pack("dan.traineddata", 2580059, "85501b582937493f9ae6a64ccd0a6bb0a2ea33d5") },
            { "nb", new Pack("nor.traineddata", 3610079, "9209df2c9904c127437c07e16c287cdefd024e7c") },
            { "fi", new Pack("fin.traineddata", 7865732, "73f92402f1891b9066e0e145f245145a2402105c") },
            { "el", new Pack("ell.traineddata", 1419514, "ed98ae1a88d84414da316e6eeab3232f2c68639b") },
            { "ru", new Pack("rus.traineddata", 3861738, "b146cb2263acbc6383f8e92ea0ce759537687bb8") },
            { "uk", new Pack("ukr.traineddata", 3825102, "d02cf90b2911a3da66dac6ae380bcefb18dd7663") },
            { "bg", new Pack("bul.traineddata", 1675212, "1e65588d127d918ef3ba95b785b446f15827d60f") },
            { "hr", new Pack("hrv.traineddata", 4103348, "6dd4f8638a58eb0663e8f9a80a355c505dcf01a6") },
            { "sl", new Pack("slv.traineddata", 3003829, "835954e891897d3c8b63db48cb5c2712ef2e6b11") },
            { "sr", new Pack("srp_latn.traineddata", 3281787, "5f81e591adad58a179a2d371aacccaf0801f93a2") },
            { "tr", new Pack("tur.traineddata", 4550554, "1f0b331ef29f50ceb7c44da58e38c7ec42314d0a") },
            { "ca", new Pack("cat.traineddata", 1146012, "3fcd350dd2bb76503de90249111fff4e3c6aa0f0") },
            { "lt", new Pack("lit.traineddata", 3154896, "af9e2b3cd6a65650206b7d89f1b93b51683b9692") },
            { "lv", new Pack("lav.traineddata", 2717247, "71d925c8b6c73980157fd0128412b46e6e8396b5") },
            { "et", new Pack("est.traineddata", 4458101, "a2b52c3388358e6dfc4eb8d64d8fc6afbb3630ea") },
            { "la", new Pack("lat.traineddata", 3187463, "30dab6a24339f262d1eb21a3ee272d16c46aeba3") },
        };


        static readonly HttpClient client = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
            c.Timeout = TimeSpan.FromMinutes(20);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader/" + Updater.CurrentVersion.ToString(3) + " (+https://github.com/" + Updater.Repo + ")");
            return c;
        }

        public static string Root
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                string root = !string.IsNullOrEmpty(custom) ? custom
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
                return Path.Combine(root, "limbi");
            }
        }

        public static string DictDir { get { return Path.Combine(Root, "dictionare"); } }
        public static string TessDir { get { return Path.Combine(Root, "tesseract"); } }

        /// <summary>La pornire: detectarea află unde sunt rezervele.</summary>
        public static void Init()
        {
            SpellLexicon.ExtraDictionaryDir = DictDir;
            TesseractOcr.InstallDir = TessDir;
        }

        public static bool HasDictPack(string lang) { return lang != null && Dicts.ContainsKey(lang); }
        public static bool HasTessPack(string lang) { return lang != null && TessData.ContainsKey(lang); }
        public static long DictSize(string lang) { Pack p; return Dicts.TryGetValue(lang, out p) ? p.Size : 0; }
        public static long TessDataSize(string lang) { Pack p; return TessData.TryGetValue(lang, out p) ? p.Size : 0; }

        public static bool DictInstalled(string lang)
        {
            try
            {
                string d = Path.Combine(DictDir, lang);
                return Directory.Exists(d) && Directory.GetFiles(d, "*.aff").Length > 0;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ descărcare

        static async Task Download(string url, string dest, long expected, Action<long, long> progress, CancellationToken ct)
        {
            using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? expected;
                using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[1 << 16];
                    long got = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                        got += n;
                        if (progress != null) progress(got, total);
                        if (expected > 0 && got > expected + 1024 * 1024) throw new Exception("fișierul descărcat e mai mare decât cel publicat");
                    }
                }
            }
        }

        static string Sha256(string file)
        {
            using (var h = SHA256.Create())
            using (var s = System.IO.File.OpenRead(file))
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Amprenta git a unui fișier („blob &lt;mărime&gt;\0” + conținut), cea afișată de GitHub pentru fiecare fișier din depozit.</summary>
        static string GitBlobSha1(string file)
        {
            long len = new FileInfo(file).Length;
            using (var h = SHA1.Create())
            using (var s = System.IO.File.OpenRead(file))
            {
                var head = Encoding.ASCII.GetBytes("blob " + len + "\0");
                h.TransformBlock(head, 0, head.Length, null, 0);
                var buf = new byte[1 << 16];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) h.TransformBlock(buf, 0, n, null, 0);
                h.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(h.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        static string TempDir()
        {
            string d = Path.Combine(Path.GetTempPath(), "BookDownloader-limbi");
            Directory.CreateDirectory(d);
            return d;
        }

        /// <summary>Dicționarul de rezervă al limbii: arhiva din release-ul aplicației, verificată, despachetată în DictDir\limbă.</summary>
        public static async Task DownloadDictionary(string lang, Action<long, long> progress, CancellationToken ct)
        {
            Pack p;
            if (!Dicts.TryGetValue(lang, out p)) throw new Exception("nu există dicționar de rezervă pentru " + SpellLexicon.LanguageName(lang));
            string tmp = Path.Combine(TempDir(), p.File + ".part");
            string url = "https://github.com/" + Updater.Repo + "/releases/download/" + DictTag + "/" + p.File;
            try
            {
                await Download(url, tmp, p.Size, progress, ct).ConfigureAwait(false);
                if (Sha256(tmp) != p.Hash) throw new Exception("arhiva dicționarului nu are amprenta publicată (SHA-256)");
                string dest = Path.Combine(DictDir, lang), stage = dest + ".nou";
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                Directory.CreateDirectory(stage);
                using (var z = new ZipArchive(System.IO.File.OpenRead(tmp), ZipArchiveMode.Read))
                {
                    string full = Path.GetFullPath(stage) + Path.DirectorySeparatorChar;
                    foreach (var e in z.Entries)
                    {
                        if (string.IsNullOrEmpty(e.Name)) continue;
                        string target = Path.GetFullPath(Path.Combine(stage, e.FullName));
                        if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;   // nicio cale în afara folderului
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using (var src = e.Open())
                        using (var dst = System.IO.File.Create(target)) src.CopyTo(dst);
                    }
                }
                SpellLexicon.ForgetExtra(lang);
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                Directory.Move(stage, dest);
                SpellLexicon.ForgetExtra(lang);
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            }
        }

        public static void DeleteDictionary(string lang)
        {
            SpellLexicon.ForgetExtra(lang);
            string d = Path.Combine(DictDir, lang);
            if (Directory.Exists(d)) Directory.Delete(d, true);
        }

        /// <summary>
        /// Tesseract: instalatorul oficial (verificat SHA-256), rulat fără întrebări în folderul aplicației, pentru utilizatorul curent
        /// (nu cere drepturi de administrator și nu schimbă nimic în restul sistemului; are dezinstalare proprie).
        /// </summary>
        public static async Task InstallTesseract(Action<long, long> progress, Action<string> say, CancellationToken ct)
        {
            if (Platform.IsLinux)
            {
                if (TesseractOcr.Installed && MetadataDetector.LinuxPdf.Available) return;
                if (say != null) say("Instalez Tesseract OCR și Poppler din depozitele distribuției (sistemul cere parola de administrator)…");
                string err = await InstallLinuxOcr(new string[0], null, ct).ConfigureAwait(false);
                if (err != null) throw new Exception(err);
                return;
            }
            if (TesseractOcr.Installed) return;
            string tmp = Path.Combine(TempDir(), "tesseract-ocr-w64-setup-" + TessVersion + ".exe");
            try
            {
                if (!(System.IO.File.Exists(tmp) && Sha256(tmp) == TessSha256))
                {
                    await Download(TessUrl, tmp + ".part", TessSize, progress, ct).ConfigureAwait(false);
                    if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp);
                    System.IO.File.Move(tmp + ".part", tmp);
                    if (Sha256(tmp) != TessSha256) throw new Exception("instalatorul Tesseract nu are amprenta publicată (SHA-256)");
                }
                if (say != null) say("Instalez Tesseract OCR " + TessVersion + "…");
                Directory.CreateDirectory(Root);
                var psi = new ProcessStartInfo(tmp, "/S /D=" + TessDir) { UseShellExecute = false, CreateNoWindow = true };
                psi.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";   // instalare doar pentru utilizatorul curent, fără fereastra de administrator
                using (var p = Process.Start(psi))
                {
                    await Task.Run(() => p.WaitForExit(), ct).ConfigureAwait(false);
                    if (p.ExitCode != 0) throw new Exception("instalatorul Tesseract a ieșit cu codul " + p.ExitCode);
                }
                if (!TesseractOcr.Installed) throw new Exception("Tesseract nu s-a instalat (lipsește tesseract.exe)");
                await DownloadTessDataLicense(ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
                try { if (System.IO.File.Exists(tmp + ".part")) System.IO.File.Delete(tmp + ".part"); } catch { }
            }
        }

        /// <summary>
        /// Linux: Tesseract OCR și Poppler (pdftoppm) din depozitele distribuției, plus limbile cerute care au pachet în distribuție
        /// (celelalte se descarcă apoi din tessdata_fast, fără drepturi de administrator). Întoarce null dacă a mers.
        /// </summary>
        public static async Task<string> InstallLinuxOcr(IEnumerable<string> langs, Action<string> onLine, CancellationToken ct)
        {
            var pkgs = new List<string>();
            if (!TesseractOcr.Installed) pkgs.AddRange(LinuxPackages.Packages("tesseract"));
            if (!MetadataDetector.LinuxPdf.Available) pkgs.AddRange(LinuxPackages.Packages("poppler"));
            foreach (var l in langs ?? new string[0])
            {
                if (TesseractOcr.Has(l)) continue;
                string pkg = LinuxPackages.TessLanguagePackage(TesseractOcr.CodeFor(l));
                if (pkg != null && await Task.Run(() => LinuxPackages.Exists(pkg)).ConfigureAwait(false)) pkgs.Add(pkg);
            }
            if (pkgs.Count > 0)
            {
                string err = await LinuxPackages.Install(pkgs, onLine, ct).ConfigureAwait(false);
                TesseractOcr.Refresh();
                if (err != null) return err;
            }
            if (!TesseractOcr.Installed) return "Tesseract nu s-a instalat. Din terminal: " + (LinuxPackages.TerminalCommand(LinuxPackages.Packages("tesseract").Concat(LinuxPackages.Packages("poppler"))) ?? "instalează pachetele tesseract și poppler");
            // limbile fără pachet în distribuție: fișierele oficiale tessdata_fast, în folderul aplicației
            foreach (var l in langs ?? new string[0])
            {
                if (TesseractOcr.Has(l) || !HasTessPack(l)) continue;
                try { await DownloadTessLanguage(l, null, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { return "limba " + SpellLexicon.LanguageName(l) + " pentru Tesseract: " + ex.Message; }
            }
            return null;
        }

        static async Task DownloadTessDataLicense(CancellationToken ct)
        {
            if (Platform.IsLinux) Directory.CreateDirectory(TesseractOcr.DataDir);
            string dest = Path.Combine(TesseractOcr.DataDir, "LICENSE-tessdata_fast.txt");
            if (System.IO.File.Exists(dest)) return;
            string tmp = dest + ".part";
            await Download("https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/" + TessDataCommit + "/LICENSE", tmp, 0, null, ct).ConfigureAwait(false);
            if (GitBlobSha1(tmp) != TessDataLicenseSha1) { System.IO.File.Delete(tmp); throw new Exception("licența tessdata_fast nu are amprenta publicată"); }
            if (System.IO.File.Exists(dest)) System.IO.File.Delete(dest);
            System.IO.File.Move(tmp, dest);
        }

        /// <summary>Fișierul de limbă Tesseract (tessdata_fast, Apache 2.0), din depozitul oficial, verificat cu amprenta git.</summary>
        public static async Task DownloadTessLanguage(string lang, Action<long, long> progress, CancellationToken ct)
        {
            Pack p;
            if (!TessData.TryGetValue(lang, out p)) throw new Exception("Tesseract nu are limba " + SpellLexicon.LanguageName(lang));
            if (!TesseractOcr.Installed) throw new Exception("Tesseract nu e instalat");
            if (Platform.IsLinux) Directory.CreateDirectory(TesseractOcr.DataDir);
            string dest = Path.Combine(TesseractOcr.DataDir, p.File);
            if (System.IO.File.Exists(dest) && new FileInfo(dest).Length == p.Size) return;
            string tmp = dest + ".part";
            try
            {
                await Download("https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/" + TessDataCommit + "/" + p.File, tmp, p.Size, progress, ct).ConfigureAwait(false);
                if (GitBlobSha1(tmp) != p.Hash) throw new Exception("fișierul de limbă Tesseract nu are amprenta publicată");
                if (System.IO.File.Exists(dest)) System.IO.File.Delete(dest);
                System.IO.File.Move(tmp, dest);
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            }
            await DownloadTessDataLicense(ct).ConfigureAwait(false);
        }

        /// <summary>Dezinstalează Tesseract cu dezinstalatorul lui (scoate și scurtăturile din meniul Start), apoi șterge folderul.</summary>
        public static async Task UninstallTesseract()
        {
            if (Platform.IsLinux)
            {
                // programul e al distribuției: se șterg doar limbile descărcate de aplicație
                try { if (Directory.Exists(TessDir)) Directory.Delete(TessDir, true); } catch { }
                TesseractOcr.Refresh();
                return;
            }
            string un = Path.Combine(TessDir, "tesseract-uninstall.exe");
            if (System.IO.File.Exists(un))
            {
                try
                {
                    var psi = new ProcessStartInfo(un, "/S") { UseShellExecute = false, CreateNoWindow = true };
                    psi.EnvironmentVariables["__COMPAT_LAYER"] = "RunAsInvoker";
                    using (var p = Process.Start(psi)) await Task.Run(() => p.WaitForExit(60000)).ConfigureAwait(false);
                }
                catch { }
                // dezinstalatorul NSIS se copiază în Temp și lucrează de acolo: îi lăsăm câteva secunde
                for (int i = 0; i < 20 && System.IO.File.Exists(Path.Combine(TessDir, "tesseract.exe")); i++) await Task.Delay(500).ConfigureAwait(false);
            }
            try { if (Directory.Exists(TessDir)) Directory.Delete(TessDir, true); } catch { }
        }

        public static long TessDiskSize()
        {
            try { return Directory.Exists(TessDir) ? new DirectoryInfo(TessDir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
            catch { return 0; }
        }

        // ------------------------------------------------------------------ varianta recomandată: limbile Windows

        const string WinScript = @"param([string]$Tags, [string]$Result)
$ErrorActionPreference = 'Continue'
try { $Host.UI.RawUI.WindowTitle = 'Book Downloader - limbi Windows' } catch {}
$log = New-Object System.Collections.Generic.List[string]
Write-Host 'Book Downloader: instalez componentele de limbă Microsoft (dicționar și recunoaștere OCR).' -ForegroundColor Cyan
Write-Host 'Se descarcă prin Windows Update și poate dura câteva minute. Nu închide fereastra.'
Write-Host ''
foreach ($t in $Tags.Split(',')) {
  foreach ($kind in @('Basic', 'OCR')) {
    $name = 'Language.' + $kind + '~~~' + $t + '~0.0.1.0'
    $what = if ($kind -eq 'Basic') { 'dicționar' } else { 'OCR' }
    try {
      $cap = Get-WindowsCapability -Online -Name $name -ErrorAction Stop | Select-Object -First 1
      if (-not $cap -or -not $cap.Name -or $cap.State -eq $null) { $log.Add($t + '|' + $kind + '|absent'); Write-Host ('  ' + $t + ' ' + $what + ': Windows nu are această componentă'); continue }
      if ([string]$cap.State -eq 'Installed') { $log.Add($t + '|' + $kind + '|ok'); Write-Host ('  ' + $t + ' ' + $what + ': era deja instalat'); continue }
      Write-Host ('  ' + $t + ' ' + $what + ': se instalează...')
      $r = Add-WindowsCapability -Online -Name $name -ErrorAction Stop
      $log.Add($t + '|' + $kind + '|installed' + $(if ($r.RestartNeeded) { '|restart' } else { '' }))
      Write-Host ('  ' + $t + ' ' + $what + ': instalat') -ForegroundColor Green
    } catch {
      $m = ($_.Exception.Message -replace '\s+', ' ')
      $log.Add($t + '|' + $kind + '|error|' + $m)
      Write-Host ('  ' + $t + ' ' + $what + ': nu s-a putut instala (' + $m + ')') -ForegroundColor Yellow
    }
  }
}
try { [IO.File]::WriteAllLines($Result, $log, (New-Object Text.UTF8Encoding $false)) } catch {}
Write-Host ''
Write-Host 'Gata. Fereastra se închide singură.' -ForegroundColor Cyan
Start-Sleep -Seconds 5
";

        /// <summary>Rezultatul instalării unei componente Windows: etichetă, „Basic”/„OCR”, stare („ok”, „installed”, „absent”, „error”), detalii.</summary>
        public sealed class WinResult { public string Tag, Kind, State, Detail; public bool Restart; }

        /// <summary>
        /// Instalează limbile în Windows (componentele Microsoft „Tastare de bază” și „OCR”, din Windows Update), cu permisiunea de administrator
        /// cerută de Windows. Întoarce null dacă permisiunea a fost refuzată.
        /// </summary>
        public static async Task<List<WinResult>> InstallWindowsLanguages(IEnumerable<string> tags)
        {
            string dir = TempDir();
            string script = Path.Combine(dir, "limbi-windows.ps1");
            string result = Path.Combine(dir, "limbi-windows-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            System.IO.File.WriteAllText(script, WinScript, new UTF8Encoding(true));
            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var psi = new ProcessStartInfo(ps, "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Tags \"" + string.Join(",", tags) + "\" -Result \"" + result + "\"")
            { UseShellExecute = true, Verb = "runas" };
            Process p;
            try { p = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return null;   // utilizatorul a refuzat în fereastra Windows
                throw;
            }
            if (p != null) using (p) await Task.Run(() => p.WaitForExit()).ConfigureAwait(false);
            var res = new List<WinResult>();
            try
            {
                if (System.IO.File.Exists(result))
                {
                    foreach (var line in System.IO.File.ReadAllLines(result, Encoding.UTF8))
                    {
                        var f = line.Split(new[] { '|' }, 4);
                        if (f.Length < 3) continue;
                        res.Add(new WinResult { Tag = f[0], Kind = f[1], State = f[2], Restart = f.Length > 3 && f[3] == "restart", Detail = f.Length > 3 && f[3] != "restart" ? f[3] : "" });
                    }
                    System.IO.File.Delete(result);
                }
            }
            catch { }
            try { System.IO.File.Delete(script); } catch { }
            return res;
        }
    }
}
