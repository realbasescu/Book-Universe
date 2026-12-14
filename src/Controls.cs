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
        public bool Dim;                             // rezumatul cu gri: filtrul nu restrânge nimic acum
        public int Columns = 1;                      // > 1: panou cu bife pe coloane în locul meniului (liste lungi, ca orașele)
        public Func<string, string> GroupOf;         // grupul unei opțiuni (de ex. regiunea orașului): butoane care bifează tot grupul
        public IList<string> GroupOrder;             // ordinea butoanelor de grup
        ToolStripDropDown grid;   // arătat în meniu când lista principală e goală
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
            if (Columns > 1) { OpenGrid(); return; }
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
            if (open) CloseDrop();
            else if (!justClosed) Open();
            base.OnClick(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { if (open) CloseDrop(); else Open(); }
            base.OnKeyDown(e);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        void CloseDrop()
        {
            if (grid != null && grid.Visible) grid.Close(ToolStripDropDownCloseReason.CloseCalled);
            else menu.Close(ToolStripDropDownCloseReason.CloseCalled);
        }

        void Changed()
        {
            Invalidate();
            var h = CheckedChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>
        /// Panoul pe coloane: sus butoanele „Toate” și grupurile (regiunile), apoi bifele pe coloane (ordonate pe coloană),
        /// sub o linie opțiunile separate, jos „ClearText” și „Gata”.
        /// </summary>
        void OpenGrid()
        {
            int pad = Theme.S(12), colW = Theme.S(215), rowH = Theme.S(27);
            var main = Options.Where(o => !o.Separate).ToList();
            var extra = Options.Where(o => o.Separate).ToList();
            int width = Columns * colW;
            var panel = new Panel { BackColor = Theme.Surface2, Font = Theme.UI };
            var tip = new ToolTip { InitialDelay = 350, AutoPopDelay = 30000, ReshowDelay = 100 };
            panel.Disposed += (s, e) => tip.Dispose();
            var rows = new List<CheckRow>();
            var chips = new List<Chip>();
            Action refresh = () => { foreach (var r in rows) r.Invalidate(); foreach (var c in chips) c.Invalidate(); };
            int y = pad;

            if (main.Count == 0)
            {
                var l = new Label { Text = EmptyText, ForeColor = Theme.Muted, BackColor = Theme.Surface2, Location = new Point(pad, y), Size = new Size(width, Theme.S(44)), UseMnemonic = false };
                panel.Controls.Add(l);
                y += l.Height + Theme.S(6);
            }
            else
            {
                // „Toate” și grupurile: un clic bifează tot grupul; încă un clic (când e bifat tot) îl debifează
                var groups = new List<KeyValuePair<string, List<Option>>>();
                groups.Add(new KeyValuePair<string, List<Option>>("Toate", main));
                if (GroupOf != null)
                {
                    var keys = main.Select(o => GroupOf(o.Key)).Distinct().ToList();
                    if (GroupOrder != null) keys = keys.OrderBy(k => { int i = GroupOrder.IndexOf(k); return i < 0 ? 999 : i; }).ToList();
                    if (keys.Count > 1)
                        foreach (var k in keys) { var kk = k; groups.Add(new KeyValuePair<string, List<Option>>(k, main.Where(o => GroupOf(o.Key) == kk).ToList())); }
                }
                int x = pad;
                foreach (var gr in groups)
                {
                    var members = gr.Value;
                    var chip = new Chip { Text = gr.Key, Font = Theme.Small };
                    chip.IsOn = () => members.All(o => o.Checked);
                    chip.Size = new Size(TextRenderer.MeasureText(gr.Key, Theme.Small).Width + Theme.S(18), Theme.S(24));
                    if (x + chip.Width > pad + width) { x = pad; y += chip.Height + Theme.S(6); }
                    chip.Location = new Point(x, y);
                    x += chip.Width + Theme.S(6);
                    chip.Click += (s, e) =>
                    {
                        bool on = !members.All(o => o.Checked);
                        foreach (var o in members) o.Checked = on;
                        refresh();
                        Changed();
                    };
                    tip.SetToolTip(chip, gr.Key == "Toate" ? "Bifează toate (încă un clic le debifează)" : "Bifează toate orașele din " + gr.Key + " (încă un clic le debifează)");
                    chips.Add(chip);
                    panel.Controls.Add(chip);
                }
                y += Theme.S(24) + Theme.S(10);
                panel.Controls.Add(new Panel { BackColor = Theme.Border, Location = new Point(pad, y - Theme.S(5)), Size = new Size(width, 1) });

                // bifele, pe coloane
                int perCol = (main.Count + Columns - 1) / Columns;
                for (int i = 0; i < main.Count; i++)
                {
                    var o = main[i];
                    var row = new CheckRow(o) { Location = new Point(pad + (i / perCol) * colW, y + (i % perCol) * rowH), Size = new Size(colW - Theme.S(6), rowH) };
                    row.Click += (s, e) => { o.Checked = !o.Checked; refresh(); Changed(); };
                    if (!string.IsNullOrEmpty(o.Hint)) tip.SetToolTip(row, o.Hint);
                    rows.Add(row);
                    panel.Controls.Add(row);
                }
                y += perCol * rowH + Theme.S(6);
            }

            if (extra.Count > 0 && main.Count > 0)
            {
                panel.Controls.Add(new Panel { BackColor = Theme.Border, Location = new Point(pad, y), Size = new Size(width, 1) });
                y += Theme.S(6);
                foreach (var o in extra)
                {
                    var oo = o;
                    var row = new CheckRow(o) { Location = new Point(pad, y), Size = new Size(width, rowH) };
                    row.Click += (s, e) => { oo.Checked = !oo.Checked; refresh(); Changed(); };
                    if (!string.IsNullOrEmpty(o.Hint)) tip.SetToolTip(row, o.Hint);
                    rows.Add(row);
                    panel.Controls.Add(row);
                    y += rowH;
                }
                y += Theme.S(4);
            }

            // jos: golește filtrul (stânga) și Gata (dreapta)
            panel.Controls.Add(new Panel { BackColor = Theme.Border, Location = new Point(pad, y), Size = new Size(width, 1) });
            y += Theme.S(8);
            if (main.Count > 0 && ClearText != null)
            {
                var clear = new Chip { Text = ClearText, Font = Theme.UI, Plain = true };
                clear.Size = new Size(TextRenderer.MeasureText(ClearText, Theme.UI).Width + Theme.S(18), Theme.S(28));
                clear.Location = new Point(pad - Theme.S(6), y);
                clear.Click += (s, e) => { foreach (var o in main) o.Checked = false; refresh(); Changed(); };
                panel.Controls.Add(clear);
            }
            var done = new Chip { Text = "Gata", Font = Theme.UIBold, Accent = true };
            done.Size = new Size(TextRenderer.MeasureText("Gata", Theme.UIBold).Width + Theme.S(30), Theme.S(28));
            done.Location = new Point(pad + width - done.Width, y);
            done.Click += (s, e) => grid.Close(ToolStripDropDownCloseReason.CloseCalled);
            panel.Controls.Add(done);
            y += Theme.S(28) + pad;
            panel.Size = new Size(width + 2 * pad, y);

            if (grid != null) grid.Dispose();
            grid = new ToolStripDropDown { Padding = Padding.Empty, DropShadowEnabled = true, BackColor = Theme.Border };
            var host = new ToolStripControlHost(panel) { Margin = new Padding(1), Padding = Padding.Empty, AutoSize = false, Size = panel.Size };
            grid.Items.Add(host);
            grid.Closed += (s, e) =>
            {
                open = false;
                closedAt = Environment.TickCount;
                closedByClick = e.CloseReason == ToolStripDropDownCloseReason.AppClicked;
                Invalidate();
            };
            open = true;
            Invalidate();
            grid.Show(this, new Point(0, Height));
        }

        /// <summary>Un rând cu bifă din panoul pe coloane.</summary>
        class CheckRow : Control
        {
            readonly Option opt;
            bool hover;
            public CheckRow(Option o)
            {
                opt = o;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
                Font = Theme.UI;
            }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(hover ? Theme.Mix(Theme.Surface2, Theme.Hover, 0.8f) : Theme.Surface2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float d = Theme.Sf(15);
                var box = new RectangleF(Theme.Sf(6), (Height - d) / 2f, d, d);
                using (var path = Theme.Round(box, Theme.Sf(3)))
                {
                    if (opt.Checked) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
                    else using (var p = new Pen(hover ? Theme.Accent : Theme.Muted, 1.3f)) g.DrawPath(p, path);
                }
                if (opt.Checked)
                    using (var p = new Pen(Theme.OnAccent, Theme.Sf(1.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(p, new[] { new PointF(box.X + d * 0.24f, box.Y + d * 0.52f), new PointF(box.X + d * 0.43f, box.Y + d * 0.72f), new PointF(box.X + d * 0.78f, box.Y + d * 0.3f) });
                TextRenderer.DrawText(g, opt.Text, Font, new Rectangle(Theme.S(28), 0, Width - Theme.S(30), Height), opt.Checked ? Theme.Text : Theme.TextSoft,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        /// <summary>Buton mic rotunjit („Toate”, o regiune, „Gata”); IsOn = arată ca bifat.</summary>
        class Chip : Control
        {
            public Func<bool> IsOn;
            public bool Plain, Accent;
            bool hover;
            public Chip()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand;
            }
            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Theme.Surface2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool on = IsOn != null && IsOn();
                var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                Color fg;
                using (var path = Theme.Round(r, Height / 2f))
                {
                    if (Accent)
                    {
                        using (var b = Theme.AccentBrush(r, 1f)) g.FillPath(b, path);
                        if (hover) using (var w = new SolidBrush(Color.FromArgb(30, Color.White))) g.FillPath(w, path);
                        fg = Theme.OnAccent;
                    }
                    else if (Plain)
                    {
                        if (hover) using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, path);
                        fg = hover ? Theme.Accent : Theme.TextSoft;
                    }
                    else
                    {
                        using (var b = new SolidBrush(on ? Color.FromArgb(60, Theme.Accent) : hover ? Theme.Hover : Theme.Surface)) g.FillPath(b, path);
                        using (var p = new Pen(on || hover ? Theme.Accent : Theme.Border)) g.DrawPath(p, path);
                        fg = on ? Theme.Text : Theme.TextSoft;
                    }
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            }
        }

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
