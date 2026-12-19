using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>
    /// Diferențele dintre Windows și Linux. Versiunea pentru Linux se compilează cu Mono și simbolul LINUX (build-linux.sh);
    /// pe Windows nimic de aici nu schimbă comportamentul (IsLinux = false).
    /// </summary>
    public static class Platform
    {
#if LINUX
        public static readonly bool IsLinux = true;
#else
        public static readonly bool IsLinux = false;
#endif
        public static bool IsWindows { get { return !IsLinux; } }

        /// <summary>Numele sistemului, pentru texte („Windows” / „Linux”).</summary>
        public static string OsName { get { return IsLinux ? "Linux" : "Windows"; } }

        // ------------------------------------------------------------------ programe din PATH

        public static IEnumerable<string> PathDirs()
        {
            char sep = IsLinux ? ':' : ';';
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(sep))
                if (d.Trim().Length > 0) yield return d.Trim().Trim('"');
            if (IsLinux)
                foreach (var d in new[] { "/usr/local/bin", "/usr/bin", "/bin", "/usr/local/sbin", "/usr/sbin", "/snap/bin", "/var/lib/flatpak/exports/bin" })
                    yield return d;
        }

        /// <summary>Calea completă a unui program din PATH (Linux: fișier executabil), sau null.</summary>
        public static string Which(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.IndexOf('/') >= 0) return File.Exists(name) ? name : null;
            foreach (var d in PathDirs())
            {
                try
                {
                    string p = Path.Combine(d, name);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        // ------------------------------------------------------------------ deschiderea fișierelor, folderelor și adreselor

        /// <summary>Deschide o adresă, un fișier sau un folder cu programul implicit (Linux: xdg-open).</summary>
        public static void Open(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            if (IsLinux)
            {
                string opener = Which("xdg-open") ?? Which("gio") ?? Which("kde-open5") ?? Which("gnome-open");
                if (opener == null) throw new Exception("nu găsesc xdg-open (pachetul xdg-utils)");
                string args = Path.GetFileName(opener) == "gio" ? "open " + Quote(target) : Quote(target);
                StartDetached(opener, args);
                return;
            }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }

        /// <summary>Deschide folderul în managerul de fișiere.</summary>
        public static void OpenFolder(string dir)
        {
            if (IsLinux) { Open(dir); return; }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        /// <summary>Arată fișierul selectat în managerul de fișiere (Linux: FileManager1.ShowItems prin D-Bus, altfel folderul lui).</summary>
        public static void Reveal(string file)
        {
            if (!IsLinux) { Process.Start("explorer.exe", "/select,\"" + file + "\""); return; }
            string dbus = Which("dbus-send");
            if (dbus != null && File.Exists(file))
            {
                try
                {
                    string uri = new Uri(Path.GetFullPath(file)).AbsoluteUri;
                    var psi = new ProcessStartInfo(dbus, "--session --print-reply --dest=org.freedesktop.FileManager1 --type=method_call " +
                        "/org/freedesktop/FileManager1 org.freedesktop.FileManager1.ShowItems array:string:" + Quote(uri) + " string:\"\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (var p = Process.Start(psi))
                    {
                        p.StandardOutput.ReadToEnd();
                        if (p.WaitForExit(4000) && p.ExitCode == 0) return;
                    }
                }
                catch { }
            }
            OpenFolder(Directory.Exists(file) ? file : Path.GetDirectoryName(file));
        }

        /// <summary>Deschide un fișier text în editorul implicit.</summary>
        public static void OpenTextFile(string path)
        {
            if (IsLinux) { Open(path); return; }
            Process.Start("notepad.exe", "\"" + path + "\"");
        }

        static void StartDetached(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            var p = Process.Start(psi);
            if (p == null) return;
            // ieșirea se citește în fundal, ca programul pornit să nu se blocheze; procesul nu se așteaptă
            p.OutputDataReceived += (s, e) => { };
            p.ErrorDataReceived += (s, e) => { };
            try { p.BeginOutputReadLine(); p.BeginErrorReadLine(); } catch { }
        }

        /// <summary>Un argument pentru linia de comandă (ghilimele doar când e nevoie).</summary>
        public static string Quote(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\'', '\\', '$', '`' }) < 0) return arg;
            if (!IsLinux) return "\"" + arg.Replace("\"", "\\\"") + "\"";
            var sb = new StringBuilder("\"");
            foreach (char c in arg)
            {
                if (c == '"' || c == '\\' || c == '$' || c == '`') sb.Append('\\');
                sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------------ folderele utilizatorului (XDG)

        static Dictionary<string, string> userDirs;

        /// <summary>Folderul XDG al utilizatorului („DOWNLOAD”, „DOCUMENTS”, „DESKTOP”), din ~/.config/user-dirs.dirs, sau null.</summary>
        public static string XdgUserDir(string key)
        {
            if (!IsLinux) return null;
            if (userDirs == null)
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string home = Home;
                    string cfg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                    if (string.IsNullOrEmpty(cfg)) cfg = Path.Combine(home, ".config");
                    string file = Path.Combine(cfg, "user-dirs.dirs");
                    if (File.Exists(file))
                        foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
                        {
                            var m = Regex.Match(line, "^\\s*XDG_([A-Z]+)_DIR\\s*=\\s*\"(.*)\"\\s*$");
                            if (!m.Success) continue;
                            string v = m.Groups[2].Value.Replace("$HOME", home).Replace("\\\"", "\"");
                            if (v.TrimEnd('/') == home.TrimEnd('/')) continue;   // „dezactivat”: XDG pune folderul acasă
                            d[m.Groups[1].Value] = v;
                        }
                }
                catch { }
                userDirs = d;
            }
            string r;
            return userDirs.TryGetValue(key, out r) ? r : null;
        }

        public static string Home
        {
            get
            {
                string h = Environment.GetEnvironmentVariable("HOME");
                return !string.IsNullOrEmpty(h) ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
        }

        public static string DownloadsDir
        {
            get
            {
                string x = XdgUserDir("DOWNLOAD");
                if (!string.IsNullOrEmpty(x) && Directory.Exists(x)) return x;
                return Path.Combine(Home, "Downloads");
            }
        }

        public static string DocumentsDir
        {
            get
            {
                string x = XdgUserDir("DOCUMENTS");
                if (!string.IsNullOrEmpty(x)) return x;
                return Path.Combine(Home, "Documents");
            }
        }

        public static string DesktopDir
        {
            get
            {
                string x = XdgUserDir("DESKTOP");
                if (!string.IsNullOrEmpty(x)) return x;
                return Path.Combine(Home, "Desktop");
            }
        }

        // ------------------------------------------------------------------ atribute extinse (xattr): sursa fișierelor descărcate

        [DllImport("libc", SetLastError = true, EntryPoint = "getxattr")]
        static extern IntPtr sys_getxattr(string path, string name, byte[] value, UIntPtr size);

        [DllImport("libc", SetLastError = true, EntryPoint = "setxattr")]
        static extern int sys_setxattr(string path, string name, byte[] value, UIntPtr size, int flags);

        /// <summary>Atributul extins (de ex. „user.xdg.origin.url”, pus de Chrome și Firefox pe Linux), sau "".</summary>
        public static string GetXattr(string path, string name)
        {
            if (!IsLinux) return "";
            try
            {
                var buf = new byte[8192];
                long n = sys_getxattr(path, name, buf, (UIntPtr)buf.Length).ToInt64();
                if (n <= 0) return "";
                return Encoding.UTF8.GetString(buf, 0, (int)n).TrimEnd('\0');
            }
            catch { return ""; }
        }

        public static bool SetXattr(string path, string name, string value)
        {
            if (!IsLinux) return false;
            try
            {
                var b = Encoding.UTF8.GetBytes(value ?? "");
                return sys_setxattr(path, name, b, (UIntPtr)b.Length, 0) == 0;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ procese

        /// <summary>Rulează un program și întoarce codul de ieșire (−1 = nu a pornit / a depășit timpul); ieșirea în „output”.</summary>
        public static int Run(string exe, string args, out string output, int timeoutMs)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(exe, args ?? "")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                psi.EnvironmentVariables["LC_ALL"] = "C.UTF-8";
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    var e = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -1; }
                    p.WaitForExit();
                    output = o.Result + e.Result;
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        /// <summary>Oprește un proces și copiii lui (Linux: SIGTERM, apoi SIGKILL; Windows: taskkill /T).</summary>
        public static void KillTree(Process p)
        {
            try
            {
                if (p.HasExited) return;
                if (IsLinux)
                {
                    string pkill = Which("pkill");
                    string o;
                    if (pkill != null) Run(pkill, "-TERM -P " + p.Id, out o, 3000);
                    try { p.Kill(); } catch { }
                    if (pkill != null) Run(pkill, "-KILL -P " + p.Id, out o, 3000);
                    return;
                }
                using (var k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true }))
                    k.WaitForExit(5000);
            }
            catch { try { p.Kill(); } catch { } }
        }

        /// <summary>Distribuția Linux („Ubuntu 24.04.1 LTS”), din /etc/os-release.</summary>
        public static string DistroName
        {
            get
            {
                try
                {
                    foreach (var l in File.ReadAllLines("/etc/os-release"))
                        if (l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) return l.Substring(12).Trim('"');
                }
                catch { }
                return "Linux";
            }
        }
    }

    /// <summary>
    /// Programele ajutătoare pe Linux (Tesseract, Poppler, DjVuLibre, Calibre) se instalează din depozitele distribuției,
    /// cu managerul ei de pachete (apt, dnf, pacman, zypper); parola de administrator o cere sistemul (pkexec), nu aplicația.
    /// </summary>
    public static class LinuxPackages
    {
        public enum Manager { None, Apt, Dnf, Pacman, Zypper }

        static Manager? detected;

        public static Manager Detect()
        {
            if (detected.HasValue) return detected.Value;
            Manager m = Manager.None;
            if (Platform.Which("apt-get") != null) m = Manager.Apt;
            else if (Platform.Which("dnf") != null || Platform.Which("dnf5") != null) m = Manager.Dnf;
            else if (Platform.Which("pacman") != null) m = Manager.Pacman;
            else if (Platform.Which("zypper") != null) m = Manager.Zypper;
            detected = m;
            return m;
        }

        /// <summary>Pachetele unei componente („tesseract”, „poppler”, „djvulibre”, „calibre”, „hunspell”) pentru distribuția curentă.</summary>
        public static List<string> Packages(string component)
        {
            var m = Detect();
            var r = new List<string>();
            switch (component)
            {
                case "tesseract":
                    r.Add(m == Manager.Apt ? "tesseract-ocr" : m == Manager.Zypper ? "tesseract-ocr" : "tesseract");
                    if (m == Manager.Pacman) r.Add("tesseract-data-eng");
                    if (m == Manager.Zypper) r.Add("tesseract-ocr-traineddata-english");
                    break;
                case "poppler": r.Add(m == Manager.Pacman ? "poppler" : m == Manager.Zypper ? "poppler-tools" : "poppler-utils"); break;
                case "djvulibre": r.Add(m == Manager.Apt ? "djvulibre-bin" : "djvulibre"); break;
                case "calibre": r.Add("calibre"); break;
                case "zenity": r.Add("zenity"); break;
            }
            return r;
        }

        /// <summary>Pachetul cu limba Tesseract (cod Tesseract: „ron”, „srp_latn” ...) sau null dacă distribuția nu-l are sub un nume știut.</summary>
        public static string TessLanguagePackage(string tessCode)
        {
            if (string.IsNullOrEmpty(tessCode)) return null;
            switch (Detect())
            {
                case Manager.Apt: return "tesseract-ocr-" + tessCode.Replace('_', '-');
                case Manager.Dnf: return "tesseract-langpack-" + tessCode;
                case Manager.Pacman: return "tesseract-data-" + tessCode;
                default: return null;
            }
        }

        /// <summary>Pachetul există în depozitele știute (doar apt se poate întreba repede; la celelalte, „da”).</summary>
        public static bool Exists(string pkg)
        {
            if (Detect() != Manager.Apt) return true;
            string o;
            return Platform.Run(Platform.Which("apt-cache") ?? "apt-cache", "show --no-all-versions " + pkg, out o, 15000) == 0 && o.Contains("Package:");
        }

        public static bool Installed(string pkg)
        {
            string o;
            switch (Detect())
            {
                case Manager.Apt: return Platform.Run("dpkg-query", "-W -f=${Status} " + pkg, out o, 10000) == 0 && o.Contains("install ok installed");
                case Manager.Dnf: case Manager.Zypper: return Platform.Run("rpm", "-q " + pkg, out o, 10000) == 0;
                case Manager.Pacman: return Platform.Run("pacman", "-Q " + pkg, out o, 10000) == 0;
                default: return false;
            }
        }

        static string InstallArgs(IEnumerable<string> pkgs)
        {
            string list = string.Join(" ", pkgs);
            switch (Detect())
            {
                case Manager.Apt: return "apt-get install -y " + list;
                case Manager.Dnf: return (Platform.Which("dnf") != null ? "dnf" : "dnf5") + " install -y " + list;
                case Manager.Pacman: return "pacman -S --needed --noconfirm " + list;
                case Manager.Zypper: return "zypper --non-interactive install " + list;
                default: return null;
            }
        }

        /// <summary>Comanda de dat în terminal (pentru cine preferă să instaleze singur).</summary>
        public static string TerminalCommand(IEnumerable<string> pkgs)
        {
            string a = InstallArgs(pkgs);
            if (a == null) return null;
            if (Detect() == Manager.Apt) return "sudo apt install " + string.Join(" ", pkgs);
            return "sudo " + a;
        }

        public static bool CanInstall { get { return Detect() != Manager.None && Platform.Which("pkexec") != null; } }

        /// <summary>
        /// Instalează pachetele cu managerul distribuției, prin pkexec (sistemul cere parola de administrator, într-o fereastră a lui).
        /// Întoarce null dacă a mers, altfel ce s-a întâmplat.
        /// </summary>
        public static async Task<string> Install(IEnumerable<string> packages, Action<string> onLine, CancellationToken ct)
        {
            var pkgs = packages.Where(p => !string.IsNullOrEmpty(p)).Distinct().ToList();
            if (pkgs.Count == 0) return null;
            string args = InstallArgs(pkgs);
            if (args == null) return "nu recunosc managerul de pachete al acestei distribuții; instalează din magazinul de aplicații: " + string.Join(", ", pkgs);
            string pkexec = Platform.Which("pkexec");
            if (pkexec == null) return "lipsește pkexec (polkit). Instalează din terminal: " + TerminalCommand(pkgs);
            string cmd = Detect() == Manager.Apt ? "env DEBIAN_FRONTEND=noninteractive " + args : args;
            var last = new List<string>();
            int code;
            try
            {
                code = await Converter.RunProcess(pkexec, cmd, line =>
                {
                    lock (last) { last.Add(line); if (last.Count > 6) last.RemoveAt(0); }
                    if (onLine != null) onLine(line);
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return ex.Message; }
            if (code == 0) return null;
            if (code == 126) return "instalarea a fost anulată (parola de administrator nu a fost dată)";
            if (code == 127) return "sistemul nu a permis instalarea (nu ai drepturi de administrator?). Din terminal: " + TerminalCommand(pkgs);
            string why;
            lock (last) why = last.LastOrDefault(l => l.Trim().Length > 0) ?? "";
            return "managerul de pachete a ieșit cu codul " + code + (why.Length > 0 ? ": " + why.Trim() : "");
        }
    }
}
