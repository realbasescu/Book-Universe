using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Textul-indiciu gri din câmpurile goale („Titlu, autor sau ISBN…”). Pe Windows îl desenează controlul nativ (EM_SETCUEBANNER);
    /// în Mono nu există, așa că o etichetă stă peste câmp cât timp e gol și nu are cursorul.
    /// </summary>
    public static class LinuxCue
    {
        static readonly Dictionary<TextBox, Label> cues = new Dictionary<TextBox, Label>();

        public static void Set(TextBox t, string text)
        {
            Label l;
            if (cues.TryGetValue(t, out l)) { l.Text = text; Update(t, l); return; }
            l = new Label
            {
                Text = text, AutoSize = false, UseMnemonic = false, AutoEllipsis = true, Cursor = Cursors.IBeam,
                TextAlign = t.Multiline ? ContentAlignment.TopLeft : ContentAlignment.MiddleLeft, Padding = new Padding(0), Margin = new Padding(0)
            };
            cues[t] = l;
            l.Click += (s, e) => { try { t.Focus(); } catch { } };
            EventHandler upd = (s, e) => Update(t, l);
            t.TextChanged += upd; t.GotFocus += upd; t.LostFocus += upd; t.VisibleChanged += upd;
            t.LocationChanged += upd; t.SizeChanged += upd; t.FontChanged += upd; t.BackColorChanged += upd;
            t.ParentChanged += (s, e) => Attach(t, l);
            Action themed = () => Update(t, l);
            Theme.Changed += themed;
            t.Disposed += (s, e) => { Theme.Changed -= themed; cues.Remove(t); try { l.Dispose(); } catch { } };
            Attach(t, l);
        }

        static void Attach(TextBox t, Label l)
        {
            if (t.Parent == null) return;
            if (l.Parent != t.Parent)
            {
                if (l.Parent != null) l.Parent.Controls.Remove(l);
                t.Parent.Controls.Add(l);
            }
            Update(t, l);
        }

        static void Update(TextBox t, Label l)
        {
            if (l.IsDisposed) return;
            l.Font = t.Font;
            l.BackColor = t.BackColor;
            l.ForeColor = Theme.Muted;
            l.Bounds = t.Bounds;
            bool show = t.Visible && t.TextLength == 0 && !t.Focused && !string.IsNullOrEmpty(l.Text);
            l.Visible = show;
            if (show) l.BringToFront();
        }
    }

    /// <summary>
    /// Ferestrele de alegere a fișierelor și folderelor ale desktopului Linux (GNOME/GTK prin zenity, KDE prin kdialog).
    /// Dacă niciunul nu e instalat, se folosesc ferestrele Mono (false = nu s-a putut, folosește rezerva).
    /// </summary>
    public static class LinuxDialogs
    {
        static string Tool()
        {
            if (!Platform.IsLinux) return null;
            bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").IndexOf("KDE", StringComparison.OrdinalIgnoreCase) >= 0;
            string z = Platform.Which("zenity"), k = Platform.Which("kdialog");
            return kde ? (k ?? z) : (z ?? k);
        }

        static bool IsKdialog(string tool) { return tool != null && Path.GetFileName(tool) == "kdialog"; }

        /// <summary>Rulează dialogul fără să blocheze desenarea ferestrei aplicației; null = anulat.</summary>
        static bool RunDialog(string tool, string args, out string result)
        {
            result = null;
            try
            {
                var psi = new ProcessStartInfo(tool, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    while (!p.WaitForExit(40)) Application.DoEvents();
                    p.WaitForExit();
                    if (p.ExitCode == 0)
                    {
                        string r = (o.Result ?? "").Trim('\r', '\n');
                        result = r.Length > 0 ? r : null;
                        return true;
                    }
                    return p.ExitCode == 1;   // 1 = anulat de utilizator; altă valoare = eroare, deci rezerva
                }
            }
            catch { return false; }
        }

        public static bool PickFolder(string title, string start, out string result)
        {
            result = null;
            string t = Tool();
            if (t == null) return false;
            string dir = !string.IsNullOrEmpty(start) && Directory.Exists(start) ? start : Platform.Home;
            string args = IsKdialog(t)
                ? "--title " + Platform.Quote(title) + " --getexistingdirectory " + Platform.Quote(dir)
                : "--file-selection --directory --title=" + Platform.Quote(title) + " --filename=" + Platform.Quote(dir.TrimEnd('/') + "/");
            return RunDialog(t, args, out result);
        }

        /// <summary>Filtrul WinForms („Cărți|*.epub;*.pdf|Toate|*.*”) în perechi (nume, modele).</summary>
        static List<KeyValuePair<string, string[]>> Filters(string filter)
        {
            var res = new List<KeyValuePair<string, string[]>>();
            var parts = (filter ?? "").Split('|');
            for (int i = 0; i + 1 < parts.Length; i += 2)
            {
                var pats = parts[i + 1].Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => x == "*.*" ? "*" : x).ToList();
                // pe Linux numele fișierelor țin cont de litere mari: „*.PDF” trebuie și el
                foreach (var p in pats.ToList()) if (p.StartsWith("*.", StringComparison.Ordinal) && p.ToUpperInvariant() != p) pats.Add(p.ToUpperInvariant());
                res.Add(new KeyValuePair<string, string[]>(parts[i].Trim(), pats.ToArray()));
            }
            return res;
        }

        public static bool OpenFile(string title, string filter, string start, out string result)
        {
            result = null;
            string t = Tool();
            if (t == null) return false;
            string dir = !string.IsNullOrEmpty(start) && Directory.Exists(start) ? start : Platform.Home;
            var f = Filters(filter);
            string args;
            if (IsKdialog(t))
                args = "--title " + Platform.Quote(title) + " --getopenfilename " + Platform.Quote(dir) + " " +
                       Platform.Quote(string.Join("\n", f.Select(x => string.Join(" ", x.Value) + "|" + x.Key)));
            else
                args = "--file-selection --title=" + Platform.Quote(title) + " --filename=" + Platform.Quote(dir.TrimEnd('/') + "/") +
                       string.Concat(f.Select(x => " --file-filter=" + Platform.Quote(x.Key + " | " + string.Join(" ", x.Value))));
            return RunDialog(t, args, out result);
        }

        public static bool SaveFile(string title, string filter, string fileName, out string result)
        {
            result = null;
            string t = Tool();
            if (t == null) return false;
            string start = Path.Combine(Platform.DocumentsDir, fileName ?? "");
            if (!Directory.Exists(Platform.DocumentsDir)) start = Path.Combine(Platform.Home, fileName ?? "");
            var f = Filters(filter);
            string args;
            if (IsKdialog(t))
                args = "--title " + Platform.Quote(title) + " --getsavefilename " + Platform.Quote(start) + " " +
                       Platform.Quote(string.Join("\n", f.Select(x => string.Join(" ", x.Value) + "|" + x.Key)));
            else
                args = "--file-selection --save --confirm-overwrite --title=" + Platform.Quote(title) + " --filename=" + Platform.Quote(start) +
                       string.Concat(f.Select(x => " --file-filter=" + Platform.Quote(x.Key + " | " + string.Join(" ", x.Value))));
            return RunDialog(t, args, out result);
        }
    }

    /// <summary>
    /// Clasa ferestrei X11 (WM_CLASS): Mono nu o pune, iar fără ea meniul și bara de activități nu leagă fereastra
    /// de scurtătura book-downloader.desktop (apare cu iconiță generică, separat de scurtătură).
    /// </summary>
    public static class LinuxWindow
    {
        public const string ResName = "book-downloader", ResClass = "BookDownloader";

        [StructLayout(LayoutKind.Sequential)]
        struct XClassHint { public IntPtr res_name, res_class; }

        [DllImport("libX11.so.6")] static extern int XSetClassHint(IntPtr display, IntPtr w, ref XClassHint hint);
        [DllImport("libX11.so.6")] static extern int XFlush(IntPtr display);

        public static void SetClass(Form f)
        {
            if (!Platform.IsLinux || f == null) return;
            if (f.IsHandleCreated) Apply(f); else f.HandleCreated += (s, e) => { LinuxMonoColors.Apply(); Apply(f); };
        }

        static void Apply(Form f)
        {
            try
            {
                var asm = typeof(Form).Assembly;
                var x11 = asm.GetType("System.Windows.Forms.XplatUIX11");
                var hwndType = asm.GetType("System.Windows.Forms.Hwnd");
                if (x11 == null || hwndType == null) return;
                var dispField = x11.GetField("DisplayHandle", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (dispField == null) return;
                IntPtr display = (IntPtr)dispField.GetValue(null);
                var hwnd = hwndType.GetMethod("ObjectFromHandle", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { f.Handle });
                if (display == IntPtr.Zero || hwnd == null) return;
                var hint = new XClassHint { res_name = Marshal.StringToHGlobalAnsi(ResName), res_class = Marshal.StringToHGlobalAnsi(ResClass) };
                try
                {
                    foreach (var name in new[] { "whole_window", "client_window" })
                    {
                        var fld = hwndType.GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                        if (fld == null) continue;
                        IntPtr w = (IntPtr)fld.GetValue(hwnd);
                        if (w != IntPtr.Zero) XSetClassHint(display, w, ref hint);
                    }
                    XFlush(display);
                }
                finally { Marshal.FreeHGlobal(hint.res_name); Marshal.FreeHGlobal(hint.res_class); }
            }
            catch { }
        }
    }

    /// <summary>
    /// Culorile sistemului pentru Mono: barele de derulare, casetele de mesaje și controalele fără culori proprii
    /// le iau din SystemColors (pe Windows le desenează sistemul, cu tema întunecată). Le punem culorile temei.
    /// </summary>
    public static class LinuxMonoColors
    {
        static FieldInfo vScroll;

        /// <summary>În Mono, ClientSize-ul unei liste include și bara de derulare verticală (pe Windows nu): lățimea ei, dacă se vede.</summary>
        public static int VerticalScrollWidth(ListView lv)
        {
            try
            {
                if (vScroll == null) vScroll = typeof(ListView).GetField("v_scroll", BindingFlags.NonPublic | BindingFlags.Instance);
                var sb = vScroll == null ? null : vScroll.GetValue(lv) as Control;
                return sb != null && sb.Visible ? sb.Width : 0;
            }
            catch { return 0; }
        }

        /// <summary>Cum s-au schimbat culorile (pentru teste).</summary>
        public static string Method = "—";
        static Action<KnownColor, Color> setter;

        static Action<KnownColor, Color> FindSetter()
        {
            var asm = typeof(Color).Assembly;
            SystemColors.Control.ToArgb();   // tabelele se creează la prima folosire
            foreach (var tn in new[] { "System.Drawing.KnownColors", "System.Drawing.KnownColorTable" })
            {
                var t = asm.GetType(tn);
                if (t == null) continue;
                var flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                // Mono vechi: KnownColors.Update(int knownColor, int argb), pe care îl folosește și tema din Windows Forms
                foreach (var m in t.GetMethods(flags))
                {
                    var ps = m.GetParameters();
                    if (!m.Name.StartsWith("Update", StringComparison.Ordinal) || ps.Length != 2 || ps[0].ParameterType != typeof(int) || ps[1].ParameterType != typeof(int)) continue;
                    var mm = m;
                    Method = tn + "." + m.Name;
                    return (k, c) => mm.Invoke(null, new object[] { (int)k, c.ToArgb() });
                }
                // altfel: tabelul static cu valorile ARGB ale culorilor cunoscute
                foreach (var f in t.GetFields(flags))
                {
                    string fn = f.Name.ToLowerInvariant();
                    if (!(fn.Contains("argb") || fn.Contains("color")) || fn.Contains("kind") || fn.Contains("name")) continue;
                    var arr = f.GetValue(null) as Array;
                    if (arr == null || arr.Length <= (int)KnownColor.WindowText) continue;
                    if (f.FieldType == typeof(uint[])) { var a = (uint[])arr; Method = tn + "." + f.Name; return (k, c) => a[(int)k] = (uint)c.ToArgb(); }
                    if (f.FieldType == typeof(int[])) { var a = (int[])arr; Method = tn + "." + f.Name; return (k, c) => a[(int)k] = c.ToArgb(); }
                }
            }
            return null;
        }

        public static void Apply()
        {
            try
            {
                // motorul de teme al lui Mono își pune culorile la prima folosire: îl pornim înainte, ca să nu le suprascrie pe ale noastre
                var te = typeof(Form).Assembly.GetType("System.Windows.Forms.ThemeEngine");
                var cur = te == null ? null : te.GetProperty("Current", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (cur != null) cur.GetValue(null, null);
                if (setter == null) setter = FindSetter();
                if (setter == null) return;
                var set = setter;
                set(KnownColor.ScrollBar, Theme.Bg);
                set(KnownColor.Control, Theme.Surface2);
                set(KnownColor.ButtonFace, Theme.Surface2);
                set(KnownColor.ControlLight, Theme.Mix(Theme.Surface2, Theme.Text, 0.12f));
                set(KnownColor.ControlLightLight, Theme.Mix(Theme.Surface2, Theme.Text, 0.22f));
                set(KnownColor.ButtonHighlight, Theme.Mix(Theme.Surface2, Theme.Text, 0.22f));
                set(KnownColor.ControlDark, Theme.Border);
                set(KnownColor.ButtonShadow, Theme.Border);
                set(KnownColor.ControlDarkDark, Theme.Mix(Theme.Bg, Color.Black, 0.3f));
                set(KnownColor.ControlText, Theme.Text);
                set(KnownColor.Window, Theme.Surface);
                set(KnownColor.WindowText, Theme.Text);
                set(KnownColor.Highlight, Theme.Selection);
                set(KnownColor.HighlightText, Theme.Text);
                set(KnownColor.GrayText, Theme.Muted);
                set(KnownColor.Info, Theme.Surface2);
                set(KnownColor.InfoText, Theme.Text);
                set(KnownColor.Menu, Theme.Surface);
                set(KnownColor.MenuText, Theme.Text);
            }
            catch { }
        }
    }

    /// <summary>
    /// Tastarea diacriticelor în Mono: fără XIM, Mono transformă tastele doar în caractere Latin-1/ASCII, așa că ă, ș, ț
    /// (și altele din afara Latin-1) nu ajung în câmpuri; cu XIM, unele versiuni Mono cad. Pentru tastele care dau un
    /// caracter non-ASCII, citim caracterul din aranjamentul tastaturii X11 (XKB) și îl trimitem noi câmpului.
    /// </summary>
    public sealed class LinuxKeyboard : IMessageFilter
    {
        const int WM_KEYDOWN = 0x100, WM_CHAR = 0x102;
        const string Latin2 = "\u0104\u02D8\u0141\u00A4\u013D\u015A\u00A7\u00A8\u0160\u015E\u0164\u0179\u00AD\u017D\u017B\u00B0\u0105\u02DB\u0142\u00B4\u013E\u015B\u02C7\u00B8\u0161\u015F\u0165\u017A\u02DD\u017E\u017C\u0154\u00C1\u00C2\u0102\u00C4\u0139\u0106\u00C7\u010C\u00C9\u0118\u00CB\u011A\u00CD\u00CE\u010E\u0110\u0143\u0147\u00D3\u00D4\u0150\u00D6\u00D7\u0158\u016E\u00DA\u0170\u00DC\u00DD\u0162\u00DF\u0155\u00E1\u00E2\u0103\u00E4\u013A\u0107\u00E7\u010D\u00E9\u0119\u00EB\u011B\u00ED\u00EE\u010F\u0111\u0144\u0148\u00F3\u00F4\u0151\u00F6\u00F7\u0159\u016F\u00FA\u0171\u00FC\u00FD\u0163\u02D9";

        [StructLayout(LayoutKind.Sequential)]
        struct XkbStateRec
        {
            public byte group, locked_group;
            public short base_group, latched_group;
            public byte mods, base_mods, latched_mods, locked_mods, compat_state, grab_mods, compat_grab_mods, lookup_mods, compat_lookup_mods;
            public ushort ptr_buttons;
        }

        [DllImport("libX11.so.6")] static extern int XkbGetState(IntPtr display, uint deviceSpec, out XkbStateRec state);
        [DllImport("libX11.so.6")] static extern IntPtr XkbKeycodeToKeysym(IntPtr display, uint keycode, int group, int level);

        IntPtr display;
        object xlock;
        int[] keyc2scan, keyc2vkey;
        MethodInfo wndProc;
        static LinuxKeyboard installed;

        /// <summary>Câte caractere a introdus filtrul (pentru teste).</summary>
        public static int Inserted;
        /// <summary>BOOKDOWNLOADER_KEYDEBUG=1: scrie în consolă ce face filtrul (pentru teste).</summary>
        static readonly bool debug = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_KEYDEBUG") == "1";
        static void Log(string s) { if (debug) Console.WriteLine("[tastatură] " + s); }

        public static void Install()
        {
            if (!Platform.IsLinux || installed != null || Environment.GetEnvironmentVariable("BOOKDOWNLOADER_NO_KEYFIX") == "1") return;
            var k = new LinuxKeyboard();
            if (!k.Init()) { Log("filtrul nu a pornit"); return; }
            Log("filtrul a pornit");
            installed = k;
            Application.AddMessageFilter(k);
        }

        bool Init()
        {
            try
            {
                var asm = typeof(Form).Assembly;
                var x11 = asm.GetType("System.Windows.Forms.XplatUIX11");
                if (x11 == null) return false;
                var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                var disp = x11.GetField("DisplayHandle", flags);
                var lk = x11.GetField("XlibLock", flags);
                object inst = null;
                var gi = x11.GetMethod("GetInstance", flags);
                if (gi != null) inst = gi.Invoke(null, null);
                if (inst == null) { var f = x11.GetField("Instance", flags); if (f != null) inst = f.GetValue(null); }
                if (inst == null || disp == null) return false;
                display = (IntPtr)disp.GetValue(null);
                xlock = lk != null ? lk.GetValue(null) : new object();
                var kbField = x11.GetField("Keyboard", BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var kb = kbField == null ? null : kbField.GetValue(kbField.IsStatic ? null : inst);
                Log("display=" + display + " keyboard=" + (kb == null ? "—" : kb.GetType().Name));
                if (kb == null || display == IntPtr.Zero) return false;
                var kt = kb.GetType();
                keyc2scan = kt.GetField("keyc2scan", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).GetValue(kb) as int[];
                keyc2vkey = kt.GetField("keyc2vkey", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).GetValue(kb) as int[];
                wndProc = typeof(Control).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic);
                return keyc2scan != null && keyc2vkey != null && wndProc != null;
            }
            catch (Exception ex) { Log("init: " + ex.Message); return false; }
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_KEYDOWN) return false;
            try
            {
                var mk = Control.ModifierKeys;
                int vkey = (int)(long)m.WParam;
                int scan = (int)(((long)m.LParam >> 16) & 0xFF);
                int keycode = -1;
                for (int k = 8; k < keyc2scan.Length && k < 256; k++)
                {
                    if ((keyc2scan[k] & 0xFF) != scan || scan == 0) continue;
                    if (keycode < 0) keycode = k;
                    if (k < keyc2vkey.Length && keyc2vkey[k] == vkey) { keycode = k; break; }
                }
                if (keycode < 0) { Log("vkey=" + vkey + " scan=" + scan + ": tastă necunoscută"); return false; }

                XkbStateRec st;
                long sym;
                lock (xlock)
                {
                    if (XkbGetState(display, 0x100, out st) != 0) return false;
                    bool level3 = (st.mods & 0x80) != 0;   // AltGr (ISO_Level3_Shift → Mod5)
                    bool shift = (mk & Keys.Shift) != 0;
                    if ((mk & (Keys.Control | Keys.Alt)) != 0 && !level3) return false;   // scurtături (Ctrl+…, Alt+…)
                    int level = (shift ? 1 : 0) + (level3 ? 2 : 0);
                    sym = (long)XkbKeycodeToKeysym(display, (uint)keycode, st.group, level);
                    if (sym == 0 && level > 0) sym = (long)XkbKeycodeToKeysym(display, (uint)keycode, st.group, level & 2);
                }
                char ch = KeysymToChar(sym);
                Log("vkey=" + vkey + " scan=" + scan + " keycode=" + keycode + " grup=" + st.group + " mods=" + st.mods + " keysym=0x" + sym.ToString("X") + " → U+" + ((int)ch).ToString("X4"));
                if (ch < 0x80) return false;   // ASCII: Mono se descurcă singur
                bool caps = (st.locked_mods & 0x02) != 0;
                if (caps && char.IsLetter(ch)) ch = (mk & Keys.Shift) != 0 ? char.ToLowerInvariant(ch) : char.ToUpperInvariant(ch);

                var c = Control.FromHandle(m.HWnd) ?? Control.FromChildHandle(m.HWnd);
                if (c == null) return false;
                var msg = Message.Create(m.HWnd, WM_CHAR, (IntPtr)ch, m.LParam);
                wndProc.Invoke(c, new object[] { msg });
                Inserted++;
                return true;   // Mono nu mai traduce tasta (nu ar ieși caracterul bun, iar așa nu apare de două ori)
            }
            catch (Exception ex) { Log("eroare: " + ex.Message); return false; }
        }

        static char KeysymToChar(long sym)
        {
            if (sym <= 0) return '\0';
            if ((sym & 0xFF000000L) == 0x01000000L) { long u = sym & 0xFFFFFF; return u < 0x10000 ? (char)u : '\0'; }
            if ((sym >= 0x20 && sym <= 0x7E) || (sym >= 0xA0 && sym <= 0xFF)) return (char)sym;
            if (sym >= 0x1A1 && sym <= 0x1FF) return Latin2[(int)sym - 0x1A1];
            if (sym == 0x13BC) return '\u0152';
            if (sym == 0x13BD) return '\u0153';
            if (sym == 0x13BE) return '\u0178';
            if (sym == 0x20AC) return '\u20AC';
            return '\0';
        }
    }
}
