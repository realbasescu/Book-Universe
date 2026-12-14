using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Comutator cu mai multe segmente (ex. Precis | Tematic | Avansat).</summary>
    public class Segmented : Control
    {
        public readonly List<string> Items = new List<string>();
        public readonly List<string> Hints = new List<string>();
        int selected, hover = -1;
        public event EventHandler SelectedChanged;
        readonly ToolTip tip = new ToolTip();

        public Segmented(params string[] items)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Items.AddRange(items);
            Font = Theme.UI;
            Height = Theme.S(34);
            Cursor = Cursors.Hand;
            TabStop = true;
            Fit();
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value < 0 || value >= Items.Count || value == selected) return;
                selected = value;
                Invalidate();
                var h = SelectedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        int SegWidth(int i) { return TextRenderer.MeasureText(Items[i], Theme.UIBold).Width + Theme.S(30); }

        public void Fit() { Width = Enumerable.Range(0, Items.Count).Sum(i => SegWidth(i)) + Theme.S(6); }

        /// <summary>La schimbarea temei se schimbă fontul: lățimea segmentelor se recalculează.</summary>
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            Fit();
            Invalidate();
        }

        Rectangle SegRect(int i)
        {
            int x = Theme.S(3);
            for (int k = 0; k < i; k++) x += SegWidth(k);
            return new Rectangle(x, Theme.S(3), SegWidth(i), Height - Theme.S(6));
        }

        int HitTest(Point p)
        {
            for (int i = 0; i < Items.Count; i++) if (SegRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hover)
            {
                hover = h;
                Invalidate();
                tip.SetToolTip(this, h >= 0 && h < Hints.Count ? Hints[h] : null);
            }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { int h = HitTest(e.Location); if (h >= 0) { Focus(); SelectedIndex = h; } base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left && selected > 0) SelectedIndex = selected - 1;
            else if (e.KeyCode == Keys.Right && selected < Items.Count - 1) SelectedIndex = selected + 1;
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(outer, Theme.Sf(9)))
            {
                using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                using (var p = new Pen(Focused ? Theme.Accent : Theme.Border)) g.DrawPath(p, path);
            }
            for (int i = 0; i < Items.Count; i++)
            {
                var r = SegRect(i);
                Color fg;
                if (i == selected)
                {
                    using (var path = Theme.Round(r, Theme.Sf(7)))
                    using (var b = Theme.AccentBrush(r, 1f)) g.FillPath(b, path);
                    fg = Theme.OnAccent;
                }
                else
                {
                    if (i == hover)
                        using (var path = Theme.Round(r, Theme.Sf(7)))
                        using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, path);
                    fg = i == hover ? Theme.Text : Theme.TextSoft;
                }
                TextRenderer.DrawText(g, Items[i], i == selected ? Theme.UIBold : Theme.UI, r, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
    }

    /// <summary>
    /// Listă derulantă cu bife: arată un rezumat („Surse: 6 din 8”) și, la clic, un meniu în care se bifează
    /// mai multe opțiuni; meniul rămâne deschis cât timp se bifează.
    /// </summary>
    public class CheckDropDown : Control
    {
        /// <summary>Separate = opțiune pusă sub o linie, în afara listei principale (nu o schimbă „Bifează tot” / ClearText).</summary>
        public class Option { public string Key, Text, Hint; public bool Checked, Separate; }
        public readonly List<Option> Options = new List<Option>();
        public string Caption = "";
        public Func<CheckDropDown, string> Summary;   // textul afișat; implicit „X din Y”
        public event EventHandler CheckedChanged;
        public string ClearText;                     // dacă e dat: un singur rând care debifează tot, în locul „Bifează tot / Debifează tot”
        public string EmptyText = "Nicio opțiune";
        public bool Dim;                             // rezumatul cu gri: filtrul nu restrânge nimic acum   // arătat în meniu când lista principală e goală
        readonly ContextMenuStrip menu;
        bool hover, open;
        int closedAt;          // Environment.TickCount la închiderea meniului
        bool closedByClick;    // meniul s-a închis la un clic în afara lui (de exemplu chiar pe acest control)

        public CheckDropDown(string caption, int width)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Caption = caption;
            Font = Theme.UI;
            Width = Theme.S(width);
            Height = Theme.S(28);
            Cursor = Cursors.Hand;
            TabStop = true;
            menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
            menu.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            menu.Closed += (s, e) =>
            {
                open = false;
                closedAt = Environment.TickCount;
                closedByClick = e.CloseReason == ToolStripDropDownCloseReason.AppClicked;
                Invalidate();
            };
        }

        public void Add(string key, string text, bool isChecked, string hint = null)
        {
            Options.Add(new Option { Key = key, Text = text, Checked = isChecked, Hint = hint });
        }

        public void AddSeparate(string key, string text, bool isChecked, string hint)
        {
            Options.Add(new Option { Key = key, Text = text, Checked = isChecked, Hint = hint, Separate = true });
        }

        public List<string> CheckedKeys { get { return Options.Where(o => o.Checked).Select(o => o.Key).ToList(); } }

        public void SetChecked(IEnumerable<string> keys)
        {
            var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            foreach (var o in Options) o.Checked = set.Contains(o.Key);
            Invalidate();
        }

        public string DisplayText
        {
            get
            {
                if (Summary != null) return Summary(this);
                int n = Options.Count(o => o.Checked);
                if (n == Options.Count) return "toate (" + n + ")";
                if (n == 0) return "niciuna";
                if (n <= 2) return string.Join(", ", Options.Where(o => o.Checked).Select(o => o.Text));
                return n + " din " + Options.Count;
            }
        }

        void Open()
        {
            menu.Items.Clear();
            menu.BackColor = Theme.Surface2;
            menu.ForeColor = Theme.Text;
            menu.Font = Theme.UI;
            menu.ShowItemToolTips = true;
            Action<bool, bool> setAll = (value, separateToo) =>
            {
                foreach (ToolStripItem it in menu.Items)
                {
                    var m = it as ToolStripMenuItem;
                    var o = m == null ? null : m.Tag as Option;
                    if (o != null && (separateToo || !o.Separate)) m.Checked = value;
                }
            };
            Action<Option> addItem = o =>
            {
                var opt = o;
                var mi = new ToolStripMenuItem(o.Text) { Checked = o.Checked, CheckOnClick = true, ForeColor = Theme.Text, ToolTipText = o.Hint, Tag = o, Padding = new Padding(Theme.S(2), Theme.S(3), Theme.S(8), Theme.S(3)) };
                mi.CheckedChanged += (s, e) =>
                {
                    opt.Checked = mi.Checked;
                    Invalidate();
                    var h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                };
                menu.Items.Add(mi);
            };
            var main = Options.Where(o => !o.Separate).ToList();
            foreach (var o in main) addItem(o);
            if (main.Count == 0) menu.Items.Add(new ToolStripMenuItem(EmptyText) { Enabled = false });
            var extra = Options.Where(o => o.Separate).ToList();
            if (extra.Count > 0 && main.Count > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (var o in extra) addItem(o);
            }
            menu.Items.Add(new ToolStripSeparator());
            if (main.Count > 0)
            {
                if (ClearText != null)
                {
                    var clear = new ToolStripMenuItem(ClearText) { ForeColor = Theme.TextSoft };
                    clear.Click += (s, e) => setAll(false, false);
                    menu.Items.Add(clear);
                }
                else
                {
                    var all = new ToolStripMenuItem("Bifează tot") { ForeColor = Theme.TextSoft };
                    all.Click += (s, e) => setAll(true, false);
                    var none = new ToolStripMenuItem("Debifează tot") { ForeColor = Theme.TextSoft };
                    none.Click += (s, e) => setAll(false, false);
                    menu.Items.Add(all);
                    menu.Items.Add(none);
                }
            }
            var done = new ToolStripMenuItem("Gata") { ForeColor = Theme.Accent };
            done.Click += (s, e) => menu.Close(ToolStripDropDownCloseReason.CloseCalled);
            menu.Items.Add(done);
            open = true;
            Invalidate();
            menu.Show(this, new Point(0, Height));
        }

        protected override void OnClick(EventArgs e)
        {
            Focus();
            // al doilea clic pe control închide meniul (Windows îl închide deja la apăsarea mouse-ului): nu-l redeschidem
            bool justClosed = closedByClick && unchecked(Environment.TickCount - closedAt) < 400 && ClientRectangle.Contains(PointToClient(MousePosition));
            closedByClick = false;
            if (open) menu.Close(ToolStripDropDownCloseReason.CloseCalled);
            else if (!justClosed) Open();
            base.OnClick(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { if (open) menu.Close(ToolStripDropDownCloseReason.CloseCalled); else Open(); }
            base.OnKeyDown(e);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            bool active = Focused || open;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            using (var b = new SolidBrush(hover && !active ? Theme.Mix(Theme.Surface2, Theme.Hover, 0.6f) : Theme.Surface2)) g.FillRectangle(b, r);
            int aw = SystemInformation.VerticalScrollBarWidth + Theme.S(4);
            TextRenderer.DrawText(g, DisplayText, Font, new Rectangle(Theme.S(8), 0, r.Width - aw - Theme.S(10), r.Height), Enabled && !Dim ? Theme.Text : Theme.TextSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "", Theme.IconsSmall, new Rectangle(r.Width - aw - 1, 1, aw, r.Height - 2), active || hover ? Theme.Accent : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using (var p = new Pen(active ? Theme.Accent : hover ? Theme.Mix(Theme.Border, Theme.Accent, 0.5f) : Theme.Border))
                g.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
        }
    }
}
