using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Customizator exhaustiv pentru modul de organizare a bibliotecii personale:
    /// până la 4 niveluri de foldere, șabloane separate Cărți/Articole cu jetoane inserabile,
    /// stil de autor, etichetare ediții, diacritice și previzualizare live pe cărțile reale.
    /// </summary>
    public sealed class OrgCustomForm : Form
    {
        public CustomOrgSpec ResultSpec { get; private set; }

        readonly CustomOrgSpec working;
        readonly List<DarkLevelInput> levelInputs = new List<DarkLevelInput>();
        InputBox txtBookTpl, txtArtTpl, txtBooksDir, txtArtsDir, txtUnkAuth, txtUnkYear;
        CheckBox chkSepArt, chkAutoEd, chkNoDia, chkUnderscore;
        DarkCombo cmbBasePreset, cmbAuthorStyle, cmbAuthorCount;
        Panel pnlTreePreview;
        TextBox txtPathsPreview;
        TextBox lastFocusedTemplateBox;
        bool suppressing;

        static readonly string[] LevelChoices =
        {
            "(niciunul)",
            "{Tip}",
            "{Autor}",
            "{Initiala}",
            "{Deceniu}",
            "{An}",
            "{Format}",
            "{Limba}",
            "{Editura}",
            "{Revista}",
            "{Origine}",
            "{Sursa}",
        };

        static int S(int px) { return Theme.S(px); }

        public OrgCustomForm(CustomOrgSpec initial)
        {
            working = initial != null ? CustomOrgSpec.Parse(initial.Serialize()) : new CustomOrgSpec();
            Text = "Organizare personalizată — configurator complet";

            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(S(1020), (int)(wa.Width * 0.92));
            int h = Math.Min(S(780), (int)(wa.Height * 0.94));
            ClientSize = new Size(w, h);
            MinimumSize = new Size(S(820), S(580));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowIcon = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            Padding = new Padding(S(16));
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);

            BuildUi();
            LoadSpecIntoControls(working);
            RefreshPreview();
        }

        void BuildUi()
        {
            // 1. Antet + încărcare rapidă dintr-un model prestabilit
            var top = new Panel { Dock = DockStyle.Top, Height = S(60), BackColor = Theme.Bg };
            var lblHead = new Label
            {
                Dock = DockStyle.Top, Height = S(24), Font = Theme.H2, ForeColor = Theme.Text, BackColor = Theme.Bg,
                Text = "Construiește exact structura bibliotecii tale", UseMnemonic = false
            };
            var topBar = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg, WrapContents = false, Padding = new Padding(0, S(4), 0, 0) };
            var lblBase = new Label { Text = "Pornește de la model:", AutoSize = true, ForeColor = Theme.TextSoft, Font = Theme.Small, Margin = new Padding(0, S(6), S(8), 0), UseMnemonic = false };
            cmbBasePreset = new DarkCombo { Width = S(270) };
            foreach (var p in LibraryOrganizer.Presets.Where(x => x.Key != "none"))
                cmbBasePreset.Items.Add(new PresetRef { Key = p.Key, Name = p.Name });
            cmbBasePreset.SelectedIndex = 3; // Tip -> Autor implicit
            var btnLoadBase = new NeonButton("Încarcă modelul", null, ButtonKind.Secondary) { Height = S(28), Margin = new Padding(S(8), 0, S(8), 0) };
            btnLoadBase.Click += (s, e) =>
            {
                var pr = cmbBasePreset.SelectedItem as PresetRef;
                if (pr == null) return;
                LoadSpecIntoControls(CustomOrgSpec.FromPreset(pr.Key));
                RefreshPreview();
            };
            var btnClearLevels = new NeonButton("Fără foldere (doar nume)", null, ButtonKind.Ghost) { Height = S(28), Margin = new Padding(0) };
            btnClearLevels.Click += (s, e) =>
            {
                suppressing = true;
                foreach (var li in levelInputs) li.Text = "(niciunul)";
                suppressing = false;
                RefreshPreview();
            };
            topBar.Controls.AddRange(new Control[] { lblBase, cmbBasePreset, btnLoadBase, btnClearLevels });
            top.Controls.Add(topBar);
            top.Controls.Add(lblHead);

            // 2. Butoane jos
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(10), 0, 0) };
            var btnSave = new NeonButton("Salvează și aplică organizarea", "\uE73E", ButtonKind.Primary) { Height = S(34), Margin = new Padding(0) };
            var btnCancel = new NeonButton("Anulează", null, ButtonKind.Secondary) { Height = S(34), Margin = new Padding(S(8), 0, S(8), 0) };
            btnSave.Click += (s, e) => { SyncControlsToSpec(); ResultSpec = CustomOrgSpec.Parse(working.Serialize()); DialogResult = DialogResult.OK; Close(); };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            AcceptButton = btnSave;
            CancelButton = btnCancel;
            bottom.Controls.AddRange(new Control[] { btnSave, btnCancel });

            // 3. Split stânga (configurare derulabilă) / dreapta (previzualizare live)
            var mainSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
            mainSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
            mainSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
            mainSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var leftScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg, Padding = new Padding(0, 0, S(10), 0) };
            Theme.DarkScrollbars(leftScroll);

            // --- Card A: Foldere (4 niveluri) ---
            var cFolders = new Card { Dock = DockStyle.Top, Height = S(206), Padding = new Padding(S(14), S(10), S(14), S(10)), Margin = new Padding(0, 0, 0, S(8)) };
            var tFolders = new Label { Dock = DockStyle.Top, Height = S(22), Font = Theme.UIBold, ForeColor = Theme.Text, BackColor = Theme.Surface, Text = "1. Ierarhia de foldere (0–4 niveluri — poți scrie și text liber + {jetoane})", UseMnemonic = false };
            var lvlGrid = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(118), ColumnCount = 2, RowCount = 4, BackColor = Theme.Surface, Padding = new Padding(0, S(4), 0, 0) };
            lvlGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(82)));
            lvlGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 4; i++)
            {
                lvlGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
                var l = new Label { Text = "Nivel " + (i + 1) + ":", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.Small, UseMnemonic = false };
                var li = new DarkLevelInput(LevelChoices) { Dock = DockStyle.Fill, Margin = new Padding(0, S(1), 0, S(2)) };
                li.ValueTextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
                levelInputs.Add(li);
                lvlGrid.Controls.Add(l, 0, i);
                lvlGrid.Controls.Add(li, 1, i);
            }
            var dirNamesRow = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 2, RowCount = 2, BackColor = Theme.Surface };
            dirNamesRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            dirNamesRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            dirNamesRow.RowStyles.Add(new RowStyle(SizeType.Absolute, S(18)));
            dirNamesRow.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));
            txtBooksDir = new InputBox(null, false) { Dock = DockStyle.Fill };
            txtArtsDir = new InputBox(null, false) { Dock = DockStyle.Fill };
            txtBooksDir.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            txtArtsDir.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            dirNamesRow.Controls.Add(new Label { Text = "Etichetă {Tip} cărți:", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, UseMnemonic = false }, 0, 0);
            dirNamesRow.Controls.Add(new Label { Text = "Etichetă {Tip} articole:", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, UseMnemonic = false }, 1, 0);
            dirNamesRow.Controls.Add(txtBooksDir, 0, 1);
            dirNamesRow.Controls.Add(txtArtsDir, 1, 1);
            cFolders.Controls.Add(dirNamesRow);
            cFolders.Controls.Add(lvlGrid);
            cFolders.Controls.Add(tFolders);

            // --- Card B: Șabloane denumire fișiere + jetoane ---
            var cFiles = new Card { Dock = DockStyle.Top, Height = S(244), Padding = new Padding(S(14), S(10), S(14), S(10)), Margin = new Padding(0, S(8), 0, S(8)) };
            var tFiles = new Label { Dock = DockStyle.Top, Height = S(22), Font = Theme.UIBold, ForeColor = Theme.Text, BackColor = Theme.Surface, Text = "2. Denumirea fișierelor și jetoane rapide", UseMnemonic = false };
            var lblBk = new Label { Dock = DockStyle.Top, Height = S(20), ForeColor = Theme.Muted, Font = Theme.Small, Text = "Șablon nume fișier pentru CĂRȚI (și implicit dacă articolele nu au șablon separat):", UseMnemonic = false };
            txtBookTpl = new InputBox(null, false) { Dock = DockStyle.Top, Height = S(32) };
            txtBookTpl.Box.GotFocus += (s, e) => lastFocusedTemplateBox = txtBookTpl.Box;
            txtBookTpl.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            lastFocusedTemplateBox = txtBookTpl.Box;

            chkSepArt = new CheckBox { Dock = DockStyle.Top, Height = S(24), Text = "Folosește șablon separat pentru ARTICOLE", ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Checked = true };
            chkSepArt.CheckedChanged += (s, e) => { txtArtTpl.Enabled = chkSepArt.Checked; if (!suppressing) RefreshPreview(); };
            txtArtTpl = new InputBox(null, false) { Dock = DockStyle.Top, Height = S(32) };
            txtArtTpl.Box.GotFocus += (s, e) => lastFocusedTemplateBox = txtArtTpl.Box;
            txtArtTpl.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };

            var tokenHint = new Label { Dock = DockStyle.Top, Height = S(20), ForeColor = Theme.Muted, Font = Theme.Small, Text = "Clic pe un jeton pentru a-l insera la cursor (câmpurile goale și parantezele se curăță automat):", UseMnemonic = false };
            var tokenWrap = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Surface, WrapContents = true, AutoScroll = false, Padding = new Padding(0, S(4), 0, 0) };
            var tokens = new[]
            {
                new[] { "+ Autor", "{Autor}" },
                new[] { "+ Titlu", "{Titlu}" },
                new[] { "+ (An)", "({An})" },
                new[] { "+ Ediție", "{Editie}" },
                new[] { "+ [Tip]", "[{TipSingular}]" },
                new[] { "+ Revistă", "{Revista}" },
                new[] { "+ Editură", "{Editura}" },
                new[] { "+ Format", "[{Format}]" },
                new[] { "+ Limbă", "[{Limba}]" },
                new[] { "+ Sursă", "{Sursa}" },
                new[] { "+ ISBN", "{ISBN}" },
                new[] { "+ DOI", "{DOI}" },
            };
            foreach (var tk in tokens)
            {
                string ins = tk[1];
                var b = new NeonButton(tk[0], null, ButtonKind.Ghost) { Height = S(25), Margin = new Padding(0, 0, S(5), S(5)) };
                b.Click += (s, e) => InsertToken(ins);
                tokenWrap.Controls.Add(b);
            }
            cFiles.Controls.Add(tokenWrap);
            cFiles.Controls.Add(tokenHint);
            cFiles.Controls.Add(txtArtTpl);
            cFiles.Controls.Add(chkSepArt);
            cFiles.Controls.Add(txtBookTpl);
            cFiles.Controls.Add(lblBk);
            cFiles.Controls.Add(tFiles);

            // --- Card C: Stil autor & opțiuni avansate ---
            var cOpts = new Card { Dock = DockStyle.Top, Height = S(194), Padding = new Padding(S(14), S(10), S(14), S(10)), Margin = new Padding(0, S(8), 0, 0) };
            var tOpts = new Label { Dock = DockStyle.Top, Height = S(22), Font = Theme.UIBold, ForeColor = Theme.Text, BackColor = Theme.Surface, Text = "3. Format autor și opțiuni de scriere pe disc", UseMnemonic = false };
            var optGrid = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(90), ColumnCount = 2, RowCount = 3, BackColor = Theme.Surface, Padding = new Padding(0, S(6), 0, 0) };
            optGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            optGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            optGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(30)));
            optGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(30)));
            optGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(28)));

            cmbAuthorStyle = new DarkCombo { Dock = DockStyle.Fill };
            cmbAuthorStyle.Items.AddRange(new object[] { "Autor: Nume, Prenume (Eliade, Mircea)", "Autor: Prenume Nume (Mircea Eliade)", "Autor: Nume, Inițială (Eliade, M.)" });
            cmbAuthorStyle.SelectedIndexChanged += (s, e) => { if (!suppressing) RefreshPreview(); };

            cmbAuthorCount = new DarkCombo { Dock = DockStyle.Fill };
            cmbAuthorCount.Items.AddRange(new object[] { "Autori: doar primul autor", "Autori: primul + et al.", "Autori: toți (max 3)" });
            cmbAuthorCount.SelectedIndexChanged += (s, e) => { if (!suppressing) RefreshPreview(); };

            txtUnkAuth = new InputBox(null, false) { Dock = DockStyle.Fill };
            txtUnkYear = new InputBox(null, false) { Dock = DockStyle.Fill };
            txtUnkAuth.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            txtUnkYear.Box.TextChanged += (s, e) => { if (!suppressing) RefreshPreview(); };

            optGrid.Controls.Add(cmbAuthorStyle, 0, 0);
            optGrid.Controls.Add(cmbAuthorCount, 1, 0);
            optGrid.Controls.Add(new Label { Text = "Text când lipsește autorul:", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false }, 0, 1);
            optGrid.Controls.Add(new Label { Text = "Folder când lipsește anul ({Deceniu}):", Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false }, 1, 1);
            optGrid.Controls.Add(txtUnkAuth, 0, 2);
            optGrid.Controls.Add(txtUnkYear, 1, 2);

            var chkWrap = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Surface, WrapContents = true, Padding = new Padding(0, S(6), 0, 0) };
            chkAutoEd = new CheckBox { Text = "Diferențiază automat edițiile multiple ({Editie})", AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Margin = new Padding(0, S(2), S(14), 0) };
            chkNoDia = new CheckBox { Text = "Elimină diacriticele (ă→a, ș→s)", AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Margin = new Padding(0, S(2), S(14), 0) };
            chkUnderscore = new CheckBox { Text = "Înlocuiește spațiile cu _", AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Margin = new Padding(0, S(2), 0, 0) };
            chkAutoEd.CheckedChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            chkNoDia.CheckedChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            chkUnderscore.CheckedChanged += (s, e) => { if (!suppressing) RefreshPreview(); };
            chkWrap.Controls.AddRange(new Control[] { chkAutoEd, chkNoDia, chkUnderscore });

            cOpts.Controls.Add(chkWrap);
            cOpts.Controls.Add(optGrid);
            cOpts.Controls.Add(tOpts);

            leftScroll.Controls.Add(cOpts);
            leftScroll.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(8), BackColor = Theme.Bg });
            leftScroll.Controls.Add(cFiles);
            leftScroll.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(8), BackColor = Theme.Bg });
            leftScroll.Controls.Add(cFolders);

            // --- Partea dreaptă: Previzualizare grafică + căi exacte ---
            var rightCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(14), S(12), S(14), S(12)) };
            var tPrev = new Label { Dock = DockStyle.Top, Height = S(24), Font = Theme.UIBold, ForeColor = Theme.Accent, BackColor = Theme.Surface, Text = "Previzualizare structură în timp real", UseMnemonic = false };
            pnlTreePreview = new PreviewBox { Dock = DockStyle.Top, Height = S(210) };
            pnlTreePreview.Paint += (s, e) =>
            {
                var rc = pnlTreePreview.ClientRectangle;
                using (var p = Theme.Round(new Rectangle(0, 0, rc.Width - 1, rc.Height - 1), S(8)))
                using (var b = new SolidBrush(Theme.Surface2))
                using (var pen = new Pen(Theme.Border, 1f))
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.FillPath(b, p);
                    e.Graphics.DrawPath(pen, p);
                }
                SyncControlsToSpec();
                OrgDiagramRenderer.Paint(e.Graphics, rc, "custom", 1f, true, working);
            };
            var lblPaths = new Label { Dock = DockStyle.Top, Height = S(24), ForeColor = Theme.Muted, Font = Theme.Small, Text = "Căi exacte rezultate pe cărțile tale / exemple:", TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false };
            var pathsHost = new DarkPreviewContainer { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(8), S(4), S(8)) };
            txtPathsPreview = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface2,
                ForeColor = Theme.TextSoft,
                Font = Theme.Mono
            };
            Theme.DarkScrollbars(txtPathsPreview);
            pathsHost.Controls.Add(txtPathsPreview);
            rightCard.Controls.Add(pathsHost);
            rightCard.Controls.Add(lblPaths);
            rightCard.Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(8), BackColor = Theme.Surface });
            rightCard.Controls.Add(pnlTreePreview);
            rightCard.Controls.Add(tPrev);

            mainSplit.Controls.Add(leftScroll, 0, 0);
            mainSplit.Controls.Add(rightCard, 1, 0);

            Controls.Add(mainSplit);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        void InsertToken(string tok)
        {
            var tb = lastFocusedTemplateBox ?? txtBookTpl.Box;
            string cur = tb.Text ?? "";
            int pos = Math.Max(0, Math.Min(cur.Length, tb.SelectionStart));
            bool needSpace = pos > 0 && cur[pos - 1] != ' ' && cur[pos - 1] != '-' && cur[pos - 1] != '_' && cur[pos - 1] != '\\';
            string add = (needSpace ? " " : "") + tok;
            tb.Text = cur.Substring(0, pos) + add + cur.Substring(pos + tb.SelectionLength);
            tb.SelectionStart = pos + add.Length;
            tb.SelectionLength = 0;
            tb.Focus();
        }

        void LoadSpecIntoControls(CustomOrgSpec spec)
        {
            suppressing = true;
            try
            {
                for (int i = 0; i < 4; i++)
                    levelInputs[i].Text = (spec.FolderLevels != null && i < spec.FolderLevels.Count && !string.IsNullOrWhiteSpace(spec.FolderLevels[i]))
                        ? spec.FolderLevels[i]
                        : "(niciunul)";
                txtBooksDir.Text = spec.BooksFolderName ?? "Cărți";
                txtArtsDir.Text = spec.ArticlesFolderName ?? "Articole";
                txtBookTpl.Text = spec.BookFileTemplate ?? "{Autor} - {Titlu} ({An}) {Editie}";
                txtArtTpl.Text = spec.ArticleFileTemplate ?? "{Autor} - {Titlu} ({An}) — {Revista}";
                chkSepArt.Checked = spec.SeparateArticleTemplate;
                txtArtTpl.Enabled = chkSepArt.Checked;
                cmbAuthorStyle.SelectedIndex = Math.Max(0, Math.Min(2, spec.AuthorStyle));
                cmbAuthorCount.SelectedIndex = Math.Max(0, Math.Min(2, spec.AuthorCount));
                txtUnkAuth.Text = spec.UnknownAuthorName ?? "Autor necunoscut";
                txtUnkYear.Text = spec.UnknownYearName ?? "Fără an";
                chkAutoEd.Checked = spec.IncludeAutoEdition;
                chkNoDia.Checked = spec.StripDiacritics;
                chkUnderscore.Checked = spec.SpacesAsUnderscores;
            }
            finally { suppressing = false; }
        }

        void SyncControlsToSpec()
        {
            working.FolderLevels = levelInputs
                .Select(c => (c.Text ?? "").Trim())
                .Where(t => t.Length > 0 && !t.Equals("(niciunul)", StringComparison.OrdinalIgnoreCase))
                .Take(4)
                .ToList();
            working.BooksFolderName = string.IsNullOrWhiteSpace(txtBooksDir.Text) ? "Cărți" : txtBooksDir.Text.Trim();
            working.ArticlesFolderName = string.IsNullOrWhiteSpace(txtArtsDir.Text) ? "Articole" : txtArtsDir.Text.Trim();
            working.BookFileTemplate = txtBookTpl.Text.Trim();
            working.ArticleFileTemplate = txtArtTpl.Text.Trim();
            working.SeparateArticleTemplate = chkSepArt.Checked;
            working.AuthorStyle = Math.Max(0, cmbAuthorStyle.SelectedIndex);
            working.AuthorCount = Math.Max(0, cmbAuthorCount.SelectedIndex);
            working.UnknownAuthorName = string.IsNullOrWhiteSpace(txtUnkAuth.Text) ? "Autor necunoscut" : txtUnkAuth.Text.Trim();
            working.UnknownYearName = string.IsNullOrWhiteSpace(txtUnkYear.Text) ? "Fără an" : txtUnkYear.Text.Trim();
            working.IncludeAutoEdition = chkAutoEd.Checked;
            working.StripDiacritics = chkNoDia.Checked;
            working.SpacesAsUnderscores = chkUnderscore.Checked;
        }

        void RefreshPreview()
        {
            SyncControlsToSpec();
            if (pnlTreePreview != null) pnlTreePreview.Invalidate();

            var samples = LibraryStore.Snapshot().Take(5).ToList();
            if (samples.Count == 0) samples = DefaultSamples();
            var lines = new List<string>();
            foreach (var e in samples)
                lines.Add((e.IsArticle ? "[Articol] " : "[Carte]   ") + working.Evaluate(e, "C:\\Biblioteca"));
            if (txtPathsPreview != null)
                txtPathsPreview.Text = string.Join(Environment.NewLine + Environment.NewLine, lines);
        }

        public static List<LibraryEntry> DefaultSamples()
        {
            return new List<LibraryEntry>
            {
                new LibraryEntry
                {
                    Title = "Sacrul și profanul", Authors = new List<string> { "Mircea Eliade" }, Year = 1957,
                    Format = "epub", Venue = "Humanitas", Language = "ro", CurrentRelPath = "sacrul.epub", OriginalRelPath = "sacrul.epub"
                },
                new LibraryEntry
                {
                    Title = "Ora 25", Authors = new List<string> { "Constantin Virgil Gheorghiu" }, CanonicalAuthor = "Gheorghiu, Constantin Virgil",
                    Year = 1991, Format = "pdf", EditionTag = "var. 2.5 MB", Language = "ro", CurrentRelPath = "ora25_a.pdf", OriginalRelPath = "ora25_a.pdf"
                },
                new LibraryEntry
                {
                    Title = "Ora 25", Authors = new List<string> { "Constantin Virgil Gheorghiu" }, CanonicalAuthor = "Gheorghiu, Constantin Virgil",
                    Year = 2014, Format = "epub", Language = "ro", CurrentRelPath = "ora25_b.epub", OriginalRelPath = "ora25_b.epub"
                },
                new LibraryEntry
                {
                    Title = "Symbolism of the Centre", Authors = new List<string> { "Mircea Eliade" }, Year = 1952, IsArticle = true,
                    Venue = "Eranos Jahrbuch", Format = "pdf", Language = "en", CurrentRelPath = "symbolism.pdf", OriginalRelPath = "symbolism.pdf"
                },
            };
        }

        sealed class PresetRef
        {
            public string Key, Name;
            public override string ToString() { return Name; }
        }

        sealed class PreviewBox : Panel
        {
            public PreviewBox()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Surface2;
            }
        }

        sealed class DarkPreviewContainer : Panel
        {
            public DarkPreviewContainer()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Surface2;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rc = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                using (var p = Theme.Round(rc, Theme.Sf(8)))
                using (var b = new SolidBrush(Theme.Surface2))
                using (var pen = new Pen(Theme.Border, 1f))
                {
                    g.FillPath(b, p);
                    g.DrawPath(pen, p);
                }
            }
        }

        /// <summary>Câmp întunecat cu editare liberă și listă derulantă de jetoane, fără margini albe native Windows.</summary>
        sealed class DarkLevelInput : Panel
        {
            public readonly TextBox Box;
            public event EventHandler ValueTextChanged;
            readonly string[] choices;
            readonly ContextMenuStrip menu;
            bool focused, hoverArrow;

            public DarkLevelInput(string[] items)
            {
                choices = items ?? new string[0];
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.Surface2;
                Box = new TextBox
                {
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.Surface2,
                    ForeColor = Theme.Text,
                    Font = Theme.UI
                };
                Box.GotFocus += (s, e) => { focused = true; Invalidate(); };
                Box.LostFocus += (s, e) => { focused = false; Invalidate(); };
                Box.TextChanged += (s, e) => { if (ValueTextChanged != null) ValueTextChanged(this, EventArgs.Empty); };
                Box.KeyDown += (s, e) =>
                {
                    if (e.Alt && e.KeyCode == Keys.Down) { e.Handled = true; ShowMenu(); }
                };
                Controls.Add(Box);
                Height = Theme.S(26);

                menu = new ContextMenuStrip
                {
                    Renderer = new DarkMenuRenderer(),
                    BackColor = Theme.Surface2,
                    ForeColor = Theme.Text,
                    Font = Theme.UI,
                    ShowImageMargin = false
                };
            }

            public override string Text
            {
                get { return Box.Text; }
                set { Box.Text = value ?? ""; }
            }

            void ShowMenu()
            {
                menu.Items.Clear();
                string cur = (Box.Text ?? "").Trim();
                foreach (var ch in choices)
                {
                    string val = ch;
                    bool active = string.Equals(cur, val, StringComparison.OrdinalIgnoreCase);
                    var mi = new ToolStripMenuItem((active ? "✓  " : "     ") + val)
                    {
                        ForeColor = active ? Theme.Accent : Theme.Text,
                        Padding = new Padding(Theme.S(6), Theme.S(3), Theme.S(10), Theme.S(3))
                    };
                    mi.Click += (s, e) =>
                    {
                        Box.Text = val;
                        Box.SelectionStart = Box.Text.Length;
                        Box.Focus();
                    };
                    menu.Items.Add(mi);
                }
                menu.MinimumSize = new Size(Width, 0);
                menu.Show(this, new Point(0, Height + 2));
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                if (Box == null) return;
                int arrowW = Theme.S(26);
                int h = Box.PreferredHeight;
                Box.SetBounds(Theme.S(10), Math.Max(1, (Height - h) / 2), Math.Max(10, Width - arrowW - Theme.S(12)), h);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool h = e.X >= Width - Theme.S(28);
                if (h != hoverArrow) { hoverArrow = h; Invalidate(); }
                Cursor = h ? Cursors.Hand : Cursors.IBeam;
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverArrow) { hoverArrow = false; Invalidate(); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                if (e.X >= Width - Theme.S(28)) ShowMenu();
                else Box.Focus();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                Color edge = focused ? Theme.Accent : hoverArrow ? Theme.Mix(Theme.Border, Theme.Accent, 0.5f) : Theme.Border;
                using (var p = Theme.Round(r, Theme.Sf(7)))
                using (var b = new SolidBrush(Theme.Surface2))
                using (var pen = new Pen(edge, focused ? 1.4f : 1f))
                {
                    g.FillPath(b, p);
                    g.DrawPath(pen, p);
                }
                int arrowW = Theme.S(26);
                var ar = new Rectangle(Width - arrowW, 0, arrowW, Height);
                TextRenderer.DrawText(g, "\uE70D", Theme.IconsSmall, ar, focused || hoverArrow ? Theme.Accent : Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) menu.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
