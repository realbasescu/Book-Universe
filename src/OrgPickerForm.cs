using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Desenează schema vizuală (cu animație lină la hover/selecție) pentru fiecare dintre cele 9 moduri de organizare.
    /// </summary>
    public static class OrgDiagramRenderer
    {
        sealed class NodeLine
        {
            public int Depth;
            public bool IsFolder;
            public string Label;
            public string Badge;
            public bool IsArticle;
            public float UnorgYOffset;
        }

        static List<NodeLine> NodesFor(string key, CustomOrgSpec customSpec)
        {
            if (key == "custom")
                return NodesForCustom(customSpec ?? CustomOrgSpec.Parse(LibraryOrganizer.CustomSpecOverride));
            var list = new List<NodeLine>();
            switch (key)
            {
                case "none":
                    list.Add(new NodeLine { Depth = 0, Label = "Mircea Eliade - Sacrul si profanul (1957)", Badge = "EPUB" });
                    list.Add(new NodeLine { Depth = 0, Label = "Eliade - Symbolism of the Centre", Badge = "PDF", IsArticle = true });
                    list.Add(new NodeLine { Depth = 0, Label = "Understanding_Media_McLuhan", Badge = "PDF" });
                    break;
                case "flat_named":
                    list.Add(new NodeLine { Depth = 0, Label = "Eliade, Mircea - Sacrul și... [Carte]", Badge = "EPUB", UnorgYOffset = 8 });
                    list.Add(new NodeLine { Depth = 0, Label = "Eliade, Mircea - Symbolism... [Articol]", Badge = "PDF", IsArticle = true, UnorgYOffset = -4 });
                    list.Add(new NodeLine { Depth = 0, Label = "McLuhan, M. - Understanding... [Carte]", Badge = "PDF", UnorgYOffset = 4 });
                    break;
                case "by_type":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Cărți" });
                    list.Add(new NodeLine { Depth = 1, Label = "Eliade, Mircea - Sacrul...", Badge = "EPUB", UnorgYOffset = 6 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Articole" });
                    list.Add(new NodeLine { Depth = 1, Label = "Eliade, Mircea - Symbolism...", Badge = "PDF", IsArticle = true, UnorgYOffset = -6 });
                    break;
                case "by_author":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Eliade, Mircea" });
                    list.Add(new NodeLine { Depth = 1, Label = "Sacrul și profanul [Carte]", Badge = "EPUB", UnorgYOffset = 6 });
                    list.Add(new NodeLine { Depth = 1, Label = "Symbolism... [Articol · Eranos]", Badge = "PDF", IsArticle = true, UnorgYOffset = -4 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "McLuhan, Marshall" });
                    list.Add(new NodeLine { Depth = 1, Label = "Understanding Media [Carte]", Badge = "PDF", UnorgYOffset = 4 });
                    break;
                case "by_type_author":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Cărți" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "Eliade, Mircea" });
                    list.Add(new NodeLine { Depth = 2, Label = "Sacrul și profanul (1957)", Badge = "EPUB", UnorgYOffset = 5 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Articole" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "Eliade, Mircea" });
                    list.Add(new NodeLine { Depth = 2, Label = "Symbolism of the Centre", Badge = "PDF", IsArticle = true, UnorgYOffset = -5 });
                    break;
                case "by_author_type":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Eliade, Mircea" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "Cărți" });
                    list.Add(new NodeLine { Depth = 2, Label = "Sacrul și profanul (1957)", Badge = "EPUB", UnorgYOffset = 5 });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "Articole" });
                    list.Add(new NodeLine { Depth = 2, Label = "Symbolism of the Centre", Badge = "PDF", IsArticle = true, UnorgYOffset = -5 });
                    break;
                case "by_letter_author":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "E" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "Eliade, Mircea" });
                    list.Add(new NodeLine { Depth = 2, Label = "Sacrul și profanul [Carte]", Badge = "EPUB", UnorgYOffset = 4 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "M" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "McLuhan, Marshall" });
                    list.Add(new NodeLine { Depth = 2, Label = "Understanding Media [Carte]", Badge = "PDF", UnorgYOffset = -4 });
                    break;
                case "by_type_year":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Cărți" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "1950–1959" });
                    list.Add(new NodeLine { Depth = 2, Label = "1957 - Eliade - Sacrul...", Badge = "EPUB", UnorgYOffset = 5 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "Articole" });
                    list.Add(new NodeLine { Depth = 1, IsFolder = true, Label = "1950–1959" });
                    list.Add(new NodeLine { Depth = 2, Label = "1952 - Eliade - Symbolism...", Badge = "PDF", IsArticle = true, UnorgYOffset = -5 });
                    break;
                case "by_format":
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "EPUB" });
                    list.Add(new NodeLine { Depth = 1, Label = "Eliade, M. - Sacrul... [Carte]", Badge = "EPUB", UnorgYOffset = 5 });
                    list.Add(new NodeLine { Depth = 0, IsFolder = true, Label = "PDF" });
                    list.Add(new NodeLine { Depth = 1, Label = "Eliade, M. - Symbolism... [Art.]", Badge = "PDF", IsArticle = true, UnorgYOffset = -5 });
                    break;
            }
            return list;
        }

        static List<NodeLine> NodesForCustom(CustomOrgSpec spec)
        {
            var list = new List<NodeLine>();
            var samples = OrgCustomForm.DefaultSamples().Take(3).ToList();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sample in samples)
            {
                string rel = spec.Evaluate(sample, "C:\\Biblioteca");
                var parts = rel.Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                for (int d = 0; d < parts.Length - 1; d++)
                {
                    string prefix = string.Join("\\", parts.Take(d + 1));
                    if (seenDirs.Add(prefix))
                        list.Add(new NodeLine { Depth = d, IsFolder = true, Label = parts[d] });
                }
                string fileName = Path.GetFileNameWithoutExtension(parts[parts.Length - 1]);
                list.Add(new NodeLine
                {
                    Depth = Math.Max(0, parts.Length - 1),
                    Label = fileName,
                    Badge = (sample.Format ?? "PDF").ToUpperInvariant(),
                    IsArticle = sample.IsArticle,
                    UnorgYOffset = sample.IsArticle ? -4 : 4,
                });
            }
            return list;
        }

        public static void Paint(Graphics g, Rectangle bounds, string key, float animT, bool active)
        {
            Paint(g, bounds, key, animT, active, null);
        }

        public static void Paint(Graphics g, Rectangle bounds, string key, float animT, bool active, CustomOrgSpec customSpec)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var nodes = NodesFor(key, customSpec);
            if (nodes.Count == 0) return;

            int rowH = Math.Min(Theme.S(21), Math.Max(Theme.S(16), (bounds.Height - Theme.S(8)) / Math.Max(1, nodes.Count)));
            int y = bounds.Y + Theme.S(4);
            int indent = Theme.S(14);
            Color folderCol = Theme.Warning;
            Color bookCol = Theme.Ink(0x2DD4BF);
            Color artCol = Theme.Ink(0xF87171);

            var prevClip = g.Clip;
            g.SetClip(new Rectangle(bounds.X + 1, bounds.Y + 1, Math.Max(1, bounds.Width - 2), Math.Max(1, bounds.Height - 2)));
            using (var badgeFont = new Font(Theme.SmallBold.FontFamily, 6.8f, FontStyle.Bold))
            {
                for (int i = 0; i < nodes.Count && y + rowH <= bounds.Bottom + 2; i++)
                {
                    var n = nodes[i];
                    float ease = 1f - (1f - animT) * (1f - animT);
                    int shiftX = n.IsFolder ? 0 : (int)Math.Round((1f - ease) * (-n.Depth * indent * 0.55f));
                    int shiftY = n.IsFolder ? 0 : (int)Math.Round((1f - ease) * n.UnorgYOffset * (rowH / 20f));
                    int x = Math.Max(bounds.X + Theme.S(4), bounds.X + Theme.S(6) + n.Depth * indent + shiftX);
                    int ry = Math.Max(bounds.Y + 2, Math.Min(bounds.Bottom - rowH - 1, y + shiftY));

                    // linia de arbore verticală/orizontală pentru elementele din foldere
                    if (n.Depth > 0)
                    {
                        int px = bounds.X + Theme.S(6) + (n.Depth - 1) * indent + Theme.S(5);
                        Color lineCol = Color.FromArgb((int)(85 + 90 * ease), Theme.Border);
                        using (var pen = new Pen(lineCol, 1f))
                        {
                            g.DrawLine(pen, px, ry + Theme.S(2), px, ry + rowH / 2);
                            g.DrawLine(pen, px, ry + rowH / 2, x - Theme.S(3), ry + rowH / 2);
                        }
                    }

                    if (n.IsFolder)
                    {
                        int alpha = key == "none" ? 130 : (int)(160 + 95 * ease);
                        int fy = ry + (rowH - Theme.S(11)) / 2;
                        using (var fb = new SolidBrush(Color.FromArgb(alpha, folderCol)))
                        {
                            g.FillRectangle(fb, x, fy, Theme.S(6), Theme.S(3));
                            g.FillRectangle(fb, x, fy + Theme.S(2), Theme.S(12), Theme.S(8));
                        }
                        var tr = new Rectangle(x + Theme.S(16), ry, bounds.Right - x - Theme.S(18), rowH);
                        TextRenderer.DrawText(g, n.Label, Theme.SmallBold, tr, active ? Theme.Text : Theme.TextSoft,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }
                    else
                    {
                        Color bCol = n.IsArticle ? artCol : bookCol;
                        int bw = Theme.S(34);
                        var br = new Rectangle(x, ry + (rowH - Theme.S(14)) / 2, bw, Theme.S(14));
                        using (var path = Theme.Round(br, Theme.S(4)))
                        using (var fill = new SolidBrush(Color.FromArgb(40, bCol)))
                        using (var pen = new Pen(Color.FromArgb(145, bCol), 1f))
                        {
                            g.FillPath(fill, path);
                            g.DrawPath(pen, path);
                        }
                        TextRenderer.DrawText(g, n.Badge, badgeFont, br, bCol,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);

                        var tr = new Rectangle(br.Right + Theme.S(5), ry, Math.Max(20, bounds.Right - br.Right - Theme.S(7)), rowH);
                        TextRenderer.DrawText(g, n.Label, Theme.Small, tr, Theme.TextSoft,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }

                    y += rowH;
                }
            }
            g.Clip = prevClip;
        }
    }

    /// <summary>Mini-previzualizare vizuală încorporată în Setări pentru modul activ de organizare.</summary>
    public sealed class OrgPreviewMini : Control
    {
        string modeKey = "none";
        CustomOrgSpec customSpec;
        float anim = 1f;
        readonly Timer timer;

        public OrgPreviewMini()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface2;
            timer = new Timer { Interval = 33 };
            timer.Tick += (s, e) =>
            {
                anim = Math.Min(1f, anim + 0.08f);
                Invalidate();
                if (anim >= 1f) timer.Stop();
            };
        }

        public void SetMode(string key, CustomOrgSpec custom = null)
        {
            bool customChanged = key == "custom" && custom != null;
            if (modeKey == key && !customChanged) return;
            modeKey = key ?? "none";
            customSpec = custom;
            anim = 0f;
            timer.Start();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Surface);
            var rc = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = Theme.Round(rc, Theme.S(8)))
            using (var b = new SolidBrush(Theme.Surface2))
            using (var pen = new Pen(Theme.Border, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            var inner = new Rectangle(Theme.S(8), Theme.S(4), Width - Theme.S(16), Height - Theme.S(8));
            OrgDiagramRenderer.Paint(g, inner, modeKey, anim, true, customSpec);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Card vizual interactiv cu animație pentru un mod de organizare a bibliotecii.</summary>
    sealed class OrgPresetCard : Control
    {
        public readonly OrgPreset Preset;
        bool selected;
        bool hovered;
        float animT;
        readonly Timer timer;

        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; UpdateAnim(); Invalidate(); } }
        }

        public OrgPresetCard(OrgPreset preset, bool isSelected)
        {
            Preset = preset;
            selected = isSelected;
            animT = isSelected ? 1f : 0f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            timer = new Timer { Interval = 33 };
            timer.Tick += (s, e) =>
            {
                float target = (selected || hovered) ? 1f : 0.35f;
                float step = 0.11f;
                if (Math.Abs(animT - target) <= step) { animT = target; timer.Stop(); }
                else animT += animT < target ? step : -step;
                Invalidate();
            };
            animT = isSelected ? 1f : 0.35f;
        }

        void UpdateAnim() { timer.Start(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; UpdateAnim(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; UpdateAnim(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            var rc = new Rectangle(1, 1, Width - 3, Height - 3);
            Color fillCol = selected ? Theme.Mix(Theme.Surface, Theme.Accent, 0.12f)
                          : hovered ? Theme.Mix(Theme.Surface, Theme.Hover, 0.6f)
                          : Theme.Surface;
            Color borderCol = selected ? Theme.Accent : hovered ? Theme.TextSoft : Theme.Border;

            using (var p = Theme.Round(rc, Theme.S(10)))
            using (var fill = new SolidBrush(fillCol))
            using (var pen = new Pen(borderCol, selected ? 1.8f : 1f))
            {
                g.FillPath(fill, p);
                g.DrawPath(pen, p);
            }

            int pad = Theme.S(11);
            int innerW = Math.Max(40, Width - pad * 2);
            int titleW = Math.Max(40, innerW - Theme.S(18));
            var titleFlags = TextFormatFlags.Top | TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int titleH = Math.Max(Theme.S(19), TextRenderer.MeasureText(g, Preset.Name, Theme.UIBold, new Size(titleW, Theme.S(44)), titleFlags).Height);
            var titleRc = new Rectangle(pad, Theme.S(8), titleW, titleH);
            TextRenderer.DrawText(g, Preset.Name, Theme.UIBold, titleRc, selected ? Theme.Accent : Theme.Text, titleFlags);

            if (selected)
            {
                var dot = new Rectangle(Width - pad - Theme.S(11), Theme.S(11), Theme.S(11), Theme.S(11));
                using (var ab = new SolidBrush(Theme.Accent)) g.FillEllipse(ab, dot);
            }

            var descFlags = TextFormatFlags.Top | TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int descY = titleRc.Bottom + Theme.S(3);
            int descH = Math.Max(Theme.S(30), TextRenderer.MeasureText(g, Preset.Description, Theme.Small, new Size(innerW, Theme.S(64)), descFlags).Height + Theme.S(2));
            var descRc = new Rectangle(pad, descY, innerW, descH);
            TextRenderer.DrawText(g, Preset.Description, Theme.Small, descRc, Theme.Muted, descFlags);

            int diagY = descRc.Bottom + Theme.S(6);
            int diagH = Math.Max(Theme.S(48), Height - diagY - Theme.S(9));
            var diagBox = new Rectangle(pad, diagY, innerW, diagH);
            using (var dp = Theme.Round(diagBox, Theme.S(7)))
            using (var db = new SolidBrush(Theme.Surface2))
            using (var dpen = new Pen(Color.FromArgb(90, Theme.Border), 1f))
            {
                g.FillPath(db, dp);
                g.DrawPath(dpen, dp);
            }
            OrgDiagramRenderer.Paint(g, diagBox, Preset.Key, animT, selected || hovered);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Fereastră vizuală 3×3 cu animații pentru alegerea modului de organizare a bibliotecii personale.</summary>
    public sealed class OrgPickerForm : Form
    {
        public string SelectedMode { get; private set; }
        public string CustomSpecJson { get; private set; }
        readonly List<OrgPresetCard> cards = new List<OrgPresetCard>();

        static int S(int px) { return Theme.S(px); }

        public OrgPickerForm(string currentMode, string currentCustomJson = null)
        {
            SelectedMode = string.IsNullOrEmpty(currentMode) ? "none" : currentMode;
            CustomSpecJson = currentCustomJson ?? "";
            Text = "Alege modul de organizare a bibliotecii";
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(S(1120), (int)(wa.Width * 0.92)), Math.Min(S(790), (int)(wa.Height * 0.92)));
            MinimumSize = new Size(S(880), S(640));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowIcon = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            Padding = new Padding(S(18));
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);

            var top = new Panel { Dock = DockStyle.Top, Height = S(52), BackColor = Theme.Bg };
            var lblTitle = new Label
            {
                Dock = DockStyle.Top, Height = S(26), Font = Theme.H2, ForeColor = Theme.Text, BackColor = Theme.Bg,
                Text = "Cum vrei să fie organizate cărțile și articolele?", UseMnemonic = false
            };
            var lblSub = new Label
            {
                Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Bg,
                Text = (SelectedMode == "custom" ? "Mod activ: Organizare personalizată. " : "") +
                       "Treci cu mouse-ul sau dă clic pe un card, ori apasă „Personalizează…” pentru structură proprie.",
                UseMnemonic = false
            };
            top.Controls.Add(lblSub);
            top.Controls.Add(lblTitle);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 3,
                BackColor = Theme.Bg,
                Padding = new Padding(0, S(6), 0, S(8))
            };
            for (int c = 0; c < 3; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            for (int r = 0; r < 3; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333f));

            for (int i = 0; i < LibraryOrganizer.Presets.Length && i < 9; i++)
            {
                var p = LibraryOrganizer.Presets[i];
                var card = new OrgPresetCard(p, p.Key == SelectedMode)
                {
                    Dock = DockStyle.Fill,
                    Margin = new Padding(S(5))
                };
                card.Click += (s, e) => SelectCard(card);
                card.DoubleClick += (s, e) =>
                {
                    SelectCard(card);
                    DialogResult = DialogResult.OK;
                    Close();
                };
                cards.Add(card);
                grid.Controls.Add(card, i % 3, i / 3);
            }

            var bottom = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = S(46),
                FlowDirection = FlowDirection.RightToLeft,
                BackColor = Theme.Bg,
                Padding = new Padding(0, S(8), 0, 0)
            };
            var btnApply = new NeonButton("Aplică organizarea aleasă", "\uE73E", ButtonKind.Primary) { Height = S(34), Margin = new Padding(0) };
            var btnCustom = new NeonButton("Personalizează…", "\uE713", ButtonKind.Secondary) { Height = S(34), Margin = new Padding(0, 0, S(8), 0) };
            var btnCancel = new NeonButton("Anulează", null, ButtonKind.Secondary) { Height = S(34), Margin = new Padding(0, 0, S(8), 0) };
            var btnRevert = new NeonButton("Revino la starea inițială", "\uE72C", ButtonKind.Ghost) { Height = S(34), Margin = new Padding(0, 0, S(8), 0) };
            btnRevert.Visible = currentMode != "none";

            btnApply.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            btnCustom.Click += (s, e) =>
            {
                var seed = (SelectedMode == "custom" || !string.IsNullOrWhiteSpace(CustomSpecJson))
                    ? CustomOrgSpec.Parse(CustomSpecJson)
                    : CustomOrgSpec.FromPreset(SelectedMode);
                using (var dlg = new OrgCustomForm(seed))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ResultSpec != null)
                    {
                        CustomSpecJson = dlg.ResultSpec.Serialize();
                        SelectedMode = "custom";
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                }
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            btnRevert.Click += (s, e) => { SelectedMode = "none"; DialogResult = DialogResult.OK; Close(); };

            AcceptButton = btnApply;
            CancelButton = btnCancel;
            bottom.Controls.AddRange(new Control[] { btnApply, btnCustom, btnCancel, btnRevert });

            Controls.Add(grid);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        void SelectCard(OrgPresetCard picked)
        {
            SelectedMode = picked.Preset.Key;
            foreach (var c in cards) c.Selected = (c == picked);
        }
    }
}
