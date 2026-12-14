using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Tema personalizată: culori, fonturi, mărimi, stilul accentelor, colțuri și margini, cu previzualizare.</summary>
    public partial class MainForm
    {
        static readonly string[] SizeNames = { "Mic", "Normal", "Mare", "Foarte mare" };
        static readonly float[] SizeValues = { 9f, 9.75f, 10.5f, 11.5f };
        static readonly string[] HeadNames = { "Mici", "Normale", "Mari", "Foarte mari" };
        static readonly float[] HeadValues = { 0.88f, 1f, 1.15f, 1.3f };
        static readonly string[] RadiusNames = { "Drepte", "Puțin rotunjite", "Rotunjite", "Foarte rotunjite" };
        static readonly float[] RadiusValues = { 0.2f, 0.6f, 1f, 1.6f };
        static readonly string[] BorderNames = { "Subtile", "Normale", "Pronunțate" };
        static readonly string[] AccentStyleNames = { "Gradient (două culori)", "Culoare plină (o culoare)" };

        static int NearestIndex(float[] values, float v)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++) if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v)) best = i;
            return best;
        }

        /// <summary>
        /// Editorul temei personalizate. Pornit de pe o temă personalizată, o modifică pe aceea; pornit de pe o temă
        /// inclusă, creează o temă personalizată nouă (pot fi mai multe, fiecare cu numele ei).
        /// </summary>
        void EditCustomTheme()
        {
            string prevKey = Theme.Current.Key;
            var saved = CustomSpec.ParseAll(settings.CustomTheme);
            bool editing = Theme.IsCustom(prevKey);
            string key = editing ? prevKey : Theme.NextCustomKey();
            var prevCustom = saved.FirstOrDefault(x => x.Key == key);
            var spec = editing && prevCustom != null ? prevCustom.Clone() : CustomSpec.FromPalette(Theme.Current);
            spec.Key = key;
            if (string.IsNullOrWhiteSpace(spec.Name))
                spec.Name = key == Theme.CustomKey ? "Personalizată" : "Personalizată " + key.Substring(Theme.CustomKey.Length + 1);
            bool previewing = false;   // tema din dialog e aplicată acum în toată aplicația

            Action restore = () =>
            {
                if (prevCustom != null) Theme.SetCustom(prevCustom); else Theme.RemoveCustom(key);
                ApplyTheme(Theme.Find(prevKey).Key);
            };

            using (var f = new Form { Text = editing ? "Modifică tema „" + spec.Name + "”" : "Temă personalizată nouă", ClientSize = new Size(S(940), S(680)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(20), S(14), S(20), S(14)) })
            using (var tip = new ToolTip { AutoPopDelay = 15000 })
            using (var applyTimer = new Timer { Interval = 350 })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);

                // ---------------------------------------------------- dreapta: previzualizarea, mereu la zi
                var right = new Panel { Dock = DockStyle.Right, Width = S(360), BackColor = Theme.Bg, Padding = new Padding(S(16), 0, 0, 0) };
                var prevTitle = new Label { Dock = DockStyle.Top, Height = S(28), Text = "Previzualizare", Font = Theme.UIBold, ForeColor = Theme.Accent, BackColor = Theme.Bg, UseMnemonic = false };
                var prevNote = new Label { Dock = DockStyle.Top, Height = S(40), Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Bg, UseMnemonic = false,
                                           Text = "Se actualizează pe loc. „Aplică în aplicație” arată tema pe toată fereastra." };
                var preview = new ThemePreview { Dock = DockStyle.Top, Height = S(360), Spec = spec };
                var contrast = new Label { Dock = DockStyle.Top, Height = S(64), ForeColor = Theme.Muted, Font = Theme.Small, BackColor = Theme.Bg, UseMnemonic = false, Padding = new Padding(0, S(10), 0, 0) };
                Stack(right, prevTitle, prevNote, preview, contrast);

                // ---------------------------------------------------- stânga: opțiunile, pe secțiuni
                var left = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
                Theme.DarkScrollbars(left);
                var grid = new TableLayoutPanel { Location = new Point(0, 0), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, BackColor = Theme.Bg };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(176)));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                left.Controls.Add(grid);

                Action<string, string> section = (title, note) =>
                {
                    var h = new Label { Text = title.ToUpperInvariant(), AutoSize = true, Font = Theme.SmallBold, ForeColor = Theme.Accent, BackColor = Theme.Bg, UseMnemonic = false,
                                        Margin = new Padding(0, grid.Controls.Count == 0 ? 0 : S(18), 0, S(2)) };
                    grid.Controls.Add(h);
                    grid.SetColumnSpan(h, 2);
                    if (note == null) return;
                    var n = new Label { Text = note, AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Bg, UseMnemonic = false,
                                        MaximumSize = new Size(S(500), 0), Margin = new Padding(0, 0, 0, S(6)) };
                    grid.Controls.Add(n);
                    grid.SetColumnSpan(n, 2);
                };
                Action<string, Control, string> row = (cap, c, hint) =>
                {
                    var l = new Label { Text = cap, AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Bg, Margin = new Padding(0, S(9), S(8), S(4)), UseMnemonic = false };
                    c.Margin = new Padding(0, S(3), 0, S(3));
                    if (hint != null) { tip.SetToolTip(l, hint); tip.SetToolTip(c, hint); }
                    grid.Controls.Add(l);
                    grid.Controls.Add(c);
                };

                Action changed = null;   // completat mai jos: contrast, previzualizare, aplicare în aplicație
                var swatches = new List<Action>();
                Func<Func<int>, Action<int>, Func<string>, Button> swatch = (get, set, note) =>
                {
                    var b = new Button { Width = S(250), Height = S(32), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                    b.FlatAppearance.BorderColor = Theme.Border;
                    Action paint = () =>
                    {
                        var c = Theme.Hex(get());
                        b.BackColor = c;
                        b.ForeColor = Theme.Luma(c) > 0.5 ? Color.Black : Color.White;
                        b.Text = "  #" + get().ToString("X6") + (note == null ? "" : note());
                    };
                    paint();
                    b.Click += (s, e) =>
                    {
                        using (var cd = new ColorDialog { Color = Theme.Hex(get()), FullOpen = true, AnyColor = true })
                            if (cd.ShowDialog(f) == DialogResult.OK) { set((cd.Color.R << 16) | (cd.Color.G << 8) | cd.Color.B); paint(); changed(); }
                    };
                    swatches.Add(paint);
                    return b;
                };

                // 1. punctul de plecare
                section("Punct de plecare", "Alegerea unei teme completează toate opțiunile de mai jos cu valorile ei; apoi schimbi doar ce vrei.");
                var builtIn = Theme.Palettes.Where(p => !Theme.IsCustom(p.Key)).ToList();
                var cmbBase = new DarkCombo { Width = S(250) };
                cmbBase.Items.AddRange(builtIn.Select(p => (object)(p.Name + "  —  " + p.Description)).ToArray());
                cmbBase.DropDownWidth = S(420);
                cmbBase.SelectedIndex = Math.Max(0, builtIn.FindIndex(p => p.Key == spec.Base));
                row("Tema de pornire", cmbBase, null);
                var txtName = new InputBox(null, false) { Width = S(250), Height = S(34) };
                txtName.Text = spec.Name;
                row("Numele temei", txtName, "Așa apare tema în listă și pe butonul din stânga jos.");
                // o temă de pornire nouă schimbă culorile, nu și numele sau locul temei în listă
                Func<Palette, CustomSpec> rebase = p => { var c = CustomSpec.FromPalette(p); c.Key = key; c.Name = spec.Name; return c; };

                // 2. culori
                section("Culori", "Clic pe o culoare pentru a o schimba. Restul nuanțelor (hover, selecție, text secundar) se calculează automat din ele.");
                row("Fundal", swatch(() => spec.Bg, v => spec.Bg = v, null), "Fundalul ferestrei, în spatele cardurilor.");
                // un clic pe culoare când e „Automat” trece pe culoarea aleasă
                var sbSwatch = swatch(() => spec.Sidebar >= 0 ? spec.Sidebar : Theme.BuildCustom(spec).Sidebar, v => spec.Sidebar = v, () => spec.Sidebar < 0 ? "  (automat)" : "");
                var tSbAuto = new ToggleSwitch("Automat") { Margin = new Padding(S(12), S(4), 0, 0) };
                var sbRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.Bg };
                sbSwatch.Margin = new Padding(0);
                sbSwatch.Width = S(150);
                sbRow.Controls.Add(sbSwatch);
                sbRow.Controls.Add(tSbAuto);
                row("Bara laterală", sbRow, "Coloana din stânga, cu meniul. „Automat” o face puțin mai închisă decât fundalul.");
                row("Carduri și liste", swatch(() => spec.Surface, v => spec.Surface = v, null), "Cardurile, listele de rezultate și câmpurile de căutare.");
                row("Text", swatch(() => spec.Text, v => spec.Text = v, null), "Culoarea textului principal.");
                row("Culoare principală", swatch(() => spec.Accent, v => spec.Accent = v, null), "Butoanele principale, linkurile, elementul selectat din meniu.");
                var acc2 = swatch(() => spec.Accent2, v => spec.Accent2 = v, () => spec.Flat ? "  (nefolosită la culoare plină)" : "");
                row("Culoare secundară", acc2, "A doua culoare a gradientului (nu se folosește la „Culoare plină”).");
                var cmbBorder = new DarkCombo { Width = S(250) };
                cmbBorder.Items.AddRange(BorderNames.Cast<object>().ToArray());
                row("Margini", cmbBorder, "Cât de vizibile sunt marginile cardurilor, câmpurilor și listelor.");

                // 3. text
                section("Text", null);
                var families = new InstalledFontCollection().Families.Select(x => x.Name).ToList();
                var cmbFont = new DarkCombo { Width = S(250), DropDownHeight = S(320) };
                cmbFont.Items.AddRange(families.Cast<object>().ToArray());
                var cmbHead = new DarkCombo { Width = S(250), DropDownHeight = S(320) };
                cmbHead.Items.Add("La fel ca textul (îngroșat)");
                cmbHead.Items.AddRange(families.Cast<object>().ToArray());
                var cmbSize = new DarkCombo { Width = S(250) };
                cmbSize.Items.AddRange(SizeNames.Cast<object>().ToArray());
                var cmbHeadSize = new DarkCombo { Width = S(250) };
                cmbHeadSize.Items.AddRange(HeadNames.Cast<object>().ToArray());
                var txtTag = new InputBox(null, false) { Width = S(250), Height = S(34) };
                Theme.Cue(txtTag.Box, "gol = „T E M A   T A”");
                row("Font", cmbFont, "Fontul pentru meniuri, liste și câmpuri.");
                row("Mărimea textului", cmbSize, null);
                row("Font pentru titluri", cmbHead, "Fontul titlurilor de pagină și de card (ex. Georgia pentru un aspect clasic).");
                row("Mărimea titlurilor", cmbHeadSize, null);
                row("Text sub numele aplicației", txtTag, "Rândul mic, colorat, de sub „Book Downloader”, în stânga sus.");

                // 4. formă
                section("Formă", null);
                var cmbAccentStyle = new DarkCombo { Width = S(250) };
                cmbAccentStyle.Items.AddRange(AccentStyleNames.Cast<object>().ToArray());
                var cmbRadius = new DarkCombo { Width = S(250) };
                cmbRadius.Items.AddRange(RadiusNames.Cast<object>().ToArray());
                row("Butoane și accente", cmbAccentStyle, "Gradient între cele două culori sau o singură culoare, plină.");
                row("Colțuri", cmbRadius, "Colțurile cardurilor, butoanelor și câmpurilor.");

                bool loading = false;
                Action updateContrast = () =>
                {
                    double ct = Contrast(Theme.Hex(spec.Text), Theme.Hex(spec.Surface));
                    double ca = Contrast(Theme.Hex(spec.Accent), Theme.Hex(spec.Surface));
                    contrast.Text = "Contrastul textului: " + ct.ToString("0.0") + ":1 " + (ct >= 7 ? "(foarte bun)" : ct >= 4.5 ? "(bun)" : "(prea mic: textul se citește greu)") +
                                    "\nContrastul culorii principale: " + ca.ToString("0.0") + ":1 " + (ca >= 3 ? "(bun)" : "(prea mic)");
                    contrast.ForeColor = ct < 4.5 || ca < 3 ? Theme.Warning : Theme.Muted;
                };
                Action load = () =>
                {
                    loading = true;
                    tSbAuto.Checked = spec.Sidebar < 0;
                    foreach (var p in swatches) p();
                    cmbBorder.SelectedIndex = Math.Max(0, Math.Min(2, spec.Border));
                    cmbFont.SelectedIndex = Math.Max(0, families.FindIndex(x => string.Equals(x, spec.Font, StringComparison.OrdinalIgnoreCase)));
                    int hi = families.FindIndex(x => string.Equals(x, spec.HeadFont, StringComparison.OrdinalIgnoreCase));
                    cmbHead.SelectedIndex = spec.HeadFont.Length == 0 || hi < 0 ? 0 : hi + 1;
                    cmbSize.SelectedIndex = NearestIndex(SizeValues, spec.Size);
                    cmbHeadSize.SelectedIndex = NearestIndex(HeadValues, spec.HeadScale);
                    txtTag.Text = spec.Tagline ?? "";
                    cmbAccentStyle.SelectedIndex = spec.Flat ? 1 : 0;
                    cmbRadius.SelectedIndex = NearestIndex(RadiusValues, spec.Radius);
                    loading = false;
                    changed();
                };
                changed = () =>
                {
                    if (loading) return;
                    // o culoare aleasă pentru bara laterală oprește „Automat”
                    if (tSbAuto.Checked != (spec.Sidebar < 0)) { loading = true; tSbAuto.Checked = spec.Sidebar < 0; loading = false; }
                    updateContrast();
                    preview.Spec = spec;
                    preview.Invalidate();
                    if (previewing) { applyTimer.Stop(); applyTimer.Start(); }
                };
                applyTimer.Tick += (s, e) => { applyTimer.Stop(); if (previewing) ApplyCustomTheme(spec.Clone(), false); };

                cmbBase.SelectedIndexChanged += (s, e) =>
                {
                    if (loading) return;
                    spec = rebase(builtIn[cmbBase.SelectedIndex]);
                    load();
                };
                tSbAuto.CheckedChanged += (s, e) =>
                {
                    if (loading) return;
                    spec.Sidebar = tSbAuto.Checked ? -1 : Theme.BuildCustom(spec).Sidebar;
                    foreach (var p in swatches) p();
                    changed();
                };
                cmbBorder.SelectedIndexChanged += (s, e) => { if (!loading) { spec.Border = cmbBorder.SelectedIndex; changed(); } };
                cmbFont.SelectedIndexChanged += (s, e) => { if (!loading && cmbFont.SelectedIndex >= 0) { spec.Font = families[cmbFont.SelectedIndex]; changed(); } };
                cmbHead.SelectedIndexChanged += (s, e) => { if (!loading) { spec.HeadFont = cmbHead.SelectedIndex <= 0 ? "" : families[cmbHead.SelectedIndex - 1]; changed(); } };
                cmbSize.SelectedIndexChanged += (s, e) => { if (!loading && cmbSize.SelectedIndex >= 0) { spec.Size = SizeValues[cmbSize.SelectedIndex]; changed(); } };
                cmbHeadSize.SelectedIndexChanged += (s, e) => { if (!loading && cmbHeadSize.SelectedIndex >= 0) { spec.HeadScale = HeadValues[cmbHeadSize.SelectedIndex]; changed(); } };
                txtTag.Box.TextChanged += (s, e) => { if (!loading) { spec.Tagline = txtTag.Text.Trim(); changed(); } };
                txtName.Box.TextChanged += (s, e) => { spec.Name = txtName.Text.Trim(); };
                cmbAccentStyle.SelectedIndexChanged += (s, e) =>
                {
                    if (loading) return;
                    spec.Flat = cmbAccentStyle.SelectedIndex == 1;
                    foreach (var p in swatches) p();
                    changed();
                };
                cmbRadius.SelectedIndexChanged += (s, e) => { if (!loading && cmbRadius.SelectedIndex >= 0) { spec.Radius = RadiusValues[cmbRadius.SelectedIndex]; changed(); } };
                load();

                // ---------------------------------------------------- butoanele de jos
                var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(56), BackColor = Theme.Bg, Padding = new Padding(0, S(12), 0, 0) };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.Bg };
                var save = new NeonButton("Salvează", GCheck, ButtonKind.Primary) { Margin = new Padding(0) };
                save.Click += (s, e) => { f.DialogResult = DialogResult.OK; f.Close(); };
                var cancel = new NeonButton("Anulează", null, ButtonKind.Secondary);
                cancel.Click += (s, e) => f.Close();
                var apply = new NeonButton("Aplică în aplicație", GPalette, ButtonKind.Secondary);
                tip.SetToolTip(apply, "Arată tema pe toată fereastra aplicației. Apasă din nou ca să revii la aspectul inițial.");
                apply.Click += (s, e) =>
                {
                    applyTimer.Stop();
                    if (!previewing)
                    {
                        ApplyCustomTheme(spec.Clone(), false);
                        previewing = true;
                        apply.Text = "Revino la aspectul inițial";
                        apply.Glyph = GRefresh;
                    }
                    else
                    {
                        restore();
                        previewing = false;
                        apply.Text = "Aplică în aplicație";
                        apply.Glyph = GPalette;
                    }
                    apply.Fit();
                    f.Invalidate(true);
                };
                buttons.Controls.AddRange(new Control[] { save, cancel, apply });
                var reset = new NeonButton("Reia valorile temei de pornire", GRefresh, ButtonKind.Ghost) { Dock = DockStyle.Left };
                tip.SetToolTip(reset, "Anulează modificările făcute aici și pornește din nou de la tema aleasă sus.");
                reset.Click += (s, e) => { spec = rebase(builtIn[Math.Max(0, cmbBase.SelectedIndex)]); load(); };
                bottom.Controls.Add(buttons);
                bottom.Controls.Add(reset);

                Stack(f, bottom, right, left);
                // tabelul ocupă lățimea zonei din stânga (fără bara de derulare orizontală)
                // doar derulare verticală: tabelul încape în lățimea zonei
                f.Shown += (s, e) => { left.HorizontalScroll.Maximum = 0; left.AutoScrollMinSize = new Size(0, grid.Height); };
                f.CancelButton = cancel;

                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    ApplyCustomTheme(spec, true);
                    return;
                }
            }
            if (previewing) restore();   // anulat după „Aplică în aplicație”: revine tema de dinainte
        }

        void ApplyCustomTheme(CustomSpec spec, bool save)
        {
            if (string.IsNullOrWhiteSpace(spec.Name)) spec.Name = "Personalizată";
            Theme.SetCustom(spec);
            ApplyTheme(spec.Key);
            if (save)
            {
                var all = CustomSpec.ParseAll(settings.CustomTheme);
                int i = all.FindIndex(x => x.Key == spec.Key);
                if (i >= 0) all[i] = spec.Clone(); else all.Add(spec.Clone());
                settings.CustomTheme = CustomSpec.JoinAll(all);
                settings.Theme = spec.Key;
                settings.Save();
                FillThemeCombo();
            }
        }

        /// <summary>Șterge tema personalizată aleasă acum (după confirmare) și trece pe tema Academic.</summary>
        void DeleteCustomTheme()
        {
            var p = Theme.Current;
            if (p == null || !Theme.IsCustom(p.Key)) return;
            if (MessageBox.Show(this, "Ștergi tema personalizată „" + p.Name + "”?\n\nNu se poate recupera; celelalte teme rămân.", "Șterge tema",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            settings.CustomTheme = CustomSpec.JoinAll(CustomSpec.ParseAll(settings.CustomTheme).Where(x => x.Key != p.Key));
            ApplyTheme(Theme.Palettes[0].Key);
            Theme.RemoveCustom(p.Key);
            FillThemeCombo();
            settings.Save();
            SetStatus("Tema „" + p.Name + "” a fost ștearsă.");
        }

        static double Contrast(Color a, Color b)
        {
            Func<Color, double> lum = c =>
            {
                Func<int, double> ch = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
                return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
            };
            double la = lum(a), lb = lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>Lista temelor din Setări, refăcută când apare tema personalizată.</summary>
        void FillThemeCombo()
        {
            syncingTheme = true;
            try
            {
                cmbTheme.Items.Clear();
                cmbTheme.Items.AddRange(Theme.Palettes.Select(p => (object)(p.Name + "  —  " + p.Description)).ToArray());
                cmbTheme.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Palettes, Theme.Current));
            }
            finally { syncingTheme = false; }
            if (btnDeleteTheme != null)
            {
                btnDeleteTheme.Visible = Theme.IsCustom(Theme.Current.Key);
                if (btnNewTheme != null) btnNewTheme.Visible = btnDeleteTheme.Visible;
                closeTips.SetToolTip(btnDeleteTheme, "Șterge tema „" + Theme.Current.Name + "”");
            }
            if (btnCustomTheme != null)
            {
                btnCustomTheme.Text = Theme.IsCustom(Theme.Current.Key) ? "Modifică…" : "Personalizează…";
                btnCustomTheme.Fit();
            }
        }

        // ------------------------------------------------------------------ chei API (Setări)
        Card BuildApiKeysCard()
        {
            var card = new Card { Dock = DockStyle.Top, Height = S(214), Padding = new Padding(S(20), S(16), S(20), S(12)) };
            var title = SectionTitle(GLink, "Chei API (opțional)");
            var note = new Label
            {
                Dock = DockStyle.Top, Height = S(40), ForeColor = Theme.Muted, Font = Theme.Small, BackColor = Theme.Surface, UseMnemonic = false,
                Text = "Google Books și OpenAlex au o limită zilnică de interogări fără cheie, comună pentru toți utilizatorii. Cu o cheie gratuită, proprie, căutarea tematică nu mai e limitată."
            };
            var tips = new ToolTip();
            // „Obține o cheie” doar cât câmpul e gol; cu o cheie scrisă: butonul ochi (arată/ascunde) și „Salvează” → „Salvată”
            Func<string, Func<string>, string, Action<string>, Panel> keyRow = (cap, current, url, save) =>
            {
                var r = new Panel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface, Padding = new Padding(0, S(4), 0, S(4)) };
                var l = new Label { Text = cap, Dock = DockStyle.Left, Width = S(130), ForeColor = Theme.TextSoft, BackColor = Theme.Surface, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                var box = new InputBox(null, false) { Dock = DockStyle.Fill };
                box.Text = current() ?? "";
                box.Box.UseSystemPasswordChar = true;
                Theme.Cue(box.Box, "lipește cheia aici");
                var get = new NeonButton("Obține o cheie", GOpen, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(34) };
                get.Click += (s, e) => OpenUrl(url);
                var eye = new NeonButton("", GEye, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(34) };
                tips.SetToolTip(eye, "Arată cheia");
                var saveBtn = new NeonButton("Salvează", GSave, ButtonKind.Primary) { Dock = DockStyle.Right, Height = S(34) };
                Action update = () =>
                {
                    string t = box.Text.Trim(), saved = current() ?? "";
                    bool has = t.Length > 0, dirty = t != saved;
                    get.Visible = !has;
                    eye.Visible = has;
                    saveBtn.Visible = has || dirty;   // câmp golit: „Salvează” confirmă ștergerea cheii
                    saveBtn.Kind = dirty ? ButtonKind.Primary : ButtonKind.Ghost;
                    saveBtn.Font = dirty ? Theme.UIBold : Theme.UI;
                    saveBtn.Text = dirty ? (has ? "Salvează" : "Șterge cheia") : "Salvată";
                    saveBtn.Glyph = dirty ? (has ? GSave : GClear) : GCheck;
                    saveBtn.TextColor = dirty ? Color.Empty : Theme.Success;
                    saveBtn.Cursor = dirty ? Cursors.Hand : Cursors.Default;
                    saveBtn.Fit();
                    saveBtn.Invalidate();
                };
                Action commit = () =>
                {
                    string t = box.Text.Trim();
                    if (t == (current() ?? "")) return;
                    save(t);
                    if (box.Text != t) box.Text = t;
                    update();
                    SetStatus(t.Length > 0 ? "Cheia " + cap + " a fost salvată." : "Cheia " + cap + " a fost ștearsă.");
                };
                saveBtn.Click += (s, e) => commit();
                eye.Click += (s, e) =>
                {
                    bool show = box.Box.UseSystemPasswordChar;
                    box.Box.UseSystemPasswordChar = !show;
                    eye.Glyph = show ? GEyeOff : GEye;
                    tips.SetToolTip(eye, show ? "Ascunde cheia" : "Arată cheia");
                };
                box.Box.TextChanged += (s, e) => update();
                box.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commit(); } };
                Stack(r, l, get, saveBtn, Gap(DockStyle.Right, 6), eye, Gap(DockStyle.Right, 8), box);
                update();
                return r;
            };
            var gb = keyRow("Google Books", () => settings.GoogleBooksKey, "https://console.cloud.google.com/apis/library/books.googleapis.com", v =>
            {
                settings.GoogleBooksKey = Discovery.GoogleBooksKey = v;
                settings.Save();
            });
            var oa = keyRow("OpenAlex", () => settings.OpenAlexKey, "https://openalex.org/settings/api", v =>
            {
                settings.OpenAlexKey = Discovery.OpenAlexKey = v;
                settings.Save();
            });
            Stack(card, title, note, gb, oa);
            return card;
        }
    }

    /// <summary>O miniatură a aplicației desenată cu tema din editor (bara laterală, titlu, căutare, rezultate).</summary>
    class ThemePreview : Control
    {
        public CustomSpec Spec;

        public ThemePreview()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        static GraphicsPath RoundPath(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Font MakeFont(string name, float size, FontStyle style)
        {
            try
            {
                var f = new Font(name, size, style);
                if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
                f.Dispose();
            }
            catch { }
            return new Font("Segoe UI", size, style);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            if (Spec == null) return;
            var p = Theme.BuildCustom(Spec);
            Func<int, Color> C = Theme.Hex;
            Func<int, float> S = v => Theme.S(v);
            float rr = Spec.Radius;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Action<RectangleF, float, Color, Color> box = (r, radius, fill, border) =>
            {
                using (var path = RoundPath(r, radius))
                {
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    if (border != Color.Empty) using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
                }
            };
            Action<string, Font, Color, float, float> text = (t, font, color, x, y) => TextRenderer.DrawText(g, t, font, new Point((int)x, (int)y), color, TextFormatFlags.NoPrefix);

            float uiSize = Math.Max(7.5f, Spec.Size - 1.25f);
            using (var ui = MakeFont(Spec.Font, uiSize, FontStyle.Regular))
            using (var uiBold = MakeFont(Spec.Font, uiSize, FontStyle.Bold))
            using (var small = MakeFont(Spec.Font, Math.Max(6.5f, uiSize - 1.5f), FontStyle.Bold))
            using (var head = Spec.HeadFont.Length > 0 ? MakeFont(Spec.HeadFont, 14f * Spec.HeadScale, FontStyle.Regular) : MakeFont(Spec.Font, 13f * Spec.HeadScale, FontStyle.Bold))
            {
                var all = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                box(all, S(10) * rr, C(p.Bg), C(p.Border));

                // bara laterală
                float sw = Width * 0.31f;
                using (var clip = RoundPath(all, S(10) * rr))
                {
                    g.SetClip(clip);
                    using (var b = new SolidBrush(C(p.Sidebar))) g.FillRectangle(b, 0, 0, sw, Height);
                    g.ResetClip();
                }
                TextRenderer.DrawText(g, "Book Downloader", small, new Rectangle((int)S(10), (int)S(14), (int)(sw - S(14)), (int)S(18)), C(p.Text), TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, p.Tagline, small, new Rectangle((int)S(10), (int)S(33), (int)(sw - S(14)), (int)S(18)), C(p.Accent), TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                string[] nav = { "Cărți", "Articole", "Descărcări", "Setări" };
                for (int i = 0; i < nav.Length; i++)
                {
                    float y = S(62) + i * S(30);
                    if (i == 0)
                    {
                        box(new RectangleF(S(6), y - S(4), sw - S(12), S(26)), S(6) * rr, C(p.Selection), Color.Empty);
                        using (var b = new SolidBrush(C(p.Accent))) g.FillRectangle(b, S(6), y, S(3), S(18));
                    }
                    text(nav[i], ui, i == 0 ? C(p.Text) : C(p.TextSoft), S(16), y);
                }

                // pagina
                float x0 = sw + S(12), w = Width - x0 - S(12);
                text("Cărți", head, C(p.Text), x0, S(10));
                text("Caută și descarcă", ui, C(p.Muted), x0, S(10) + head.Height + S(2));

                float cy = S(68) + head.Height;
                var card = new RectangleF(x0, cy, w, Height - cy - S(12));
                box(card, S(10) * rr, C(p.Surface), C(p.Border));

                // câmpul de căutare și butonul principal
                float bw = S(64), ih = S(28);
                var input = new RectangleF(card.X + S(10), card.Y + S(12), card.Width - bw - S(28), ih);
                box(input, S(7) * rr, C(p.Surface2), C(p.Border));
                text("Titlu sau autor", ui, C(p.Muted), input.X + S(8), input.Y + S(5));
                var btn = new RectangleF(input.Right + S(8), input.Y, bw, ih);
                using (var path = RoundPath(btn, S(7) * rr))
                using (var lg = new LinearGradientBrush(btn, C(p.Accent), C(p.Accent2), LinearGradientMode.Horizontal))
                    g.FillPath(lg, path);
                var bsz = TextRenderer.MeasureText("Caută", uiBold);
                text("Caută", uiBold, C(p.OnAccent), btn.X + (btn.Width - bsz.Width) / 2, btn.Y + (btn.Height - bsz.Height) / 2);

                // rezultatele
                string[] titles = { "Moby Dick", "Amintiri din copilărie", "Ion", "Enigma Otiliei" };
                string[] formats = { "EPUB", "PDF", "MOBI", "DJVU" };
                int[] colors = { p.Success, p.Danger, p.Warning, p.Accent };
                float ry = input.Bottom + S(14), rh = S(30);
                using (var pen = new Pen(C(p.Border))) g.DrawLine(pen, card.X + S(1), ry - S(4), card.Right - S(1), ry - S(4));
                for (int i = 0; i < titles.Length && ry + rh <= card.Bottom - S(4); i++, ry += rh)
                {
                    var r = new RectangleF(card.X + S(1), ry, card.Width - S(2), rh);
                    if (i == 1)
                    {
                        using (var b = new SolidBrush(C(p.Selection))) g.FillRectangle(b, r);
                        using (var b = new SolidBrush(C(p.Accent))) g.FillRectangle(b, r.X, r.Y, S(3), r.Height);
                    }
                    else if (i % 2 == 0) using (var b = new SolidBrush(C(p.SurfaceAlt))) g.FillRectangle(b, r);
                    text(titles[i], ui, C(p.Text), r.X + S(10), r.Y + S(7));
                    var col = C(colors[i]);
                    var pz = TextRenderer.MeasureText(formats[i], small);
                    var pill = new RectangleF(r.Right - pz.Width - S(22), r.Y + S(6), pz.Width + S(12), rh - S(12));
                    box(pill, pill.Height / 2, Color.FromArgb(48, col), Color.FromArgb(140, col));
                    text(formats[i], small, col, pill.X + S(6), pill.Y + (pill.Height - pz.Height) / 2);
                }
            }
        }
    }
}
