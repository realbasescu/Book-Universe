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
            if (f.IsHandleCreated) Apply(f); else f.HandleCreated += (s, e) => Apply(f);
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
        public static void Apply()
        {
            try
            {
                var kc = typeof(Color).Assembly.GetType("System.Drawing.KnownColors");
                var upd = kc == null ? null : kc.GetMethod("Update", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (upd == null) return;
                Action<KnownColor, Color> set = (k, c) => upd.Invoke(null, new object[] { (int)k, c.ToArgb() });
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
}
