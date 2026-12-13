using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Tema personalizată: cinci culori, fontul, mărimea textului, butoane plate și colțuri drepte.</summary>
    public partial class MainForm
    {
        static readonly string[] SizeNames = { "Mic", "Normal", "Mare", "Foarte mare" };
        static readonly float[] SizeValues = { 9f, 9.75f, 10.5f, 11.5f };

        void EditCustomTheme()
        {
            string prevKey = Theme.Current.Key;
            var prevCustom = CustomSpec.Parse(settings.CustomTheme);
            var spec = Theme.Current.Key == Theme.CustomKey && prevCustom != null ? prevCustom : CustomSpec.FromPalette(Theme.Current);
            bool previewed = false;

            using (var f = new Form { Text = "Personalizează tema", Size = new Size(S(620), S(610)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(18)) })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);
                var grid = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(440), ColumnCount = 2, BackColor = Theme.Bg };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(170)));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Action<string, Control> row = (cap, c) =>
                {
                    var l = new Label { Text = cap, AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Bg, Margin = new Padding(0, S(8), S(8), S(4)), UseMnemonic = false };
                    c.Margin = new Padding(0, S(3), 0, S(3));
                    grid.Controls.Add(l);
                    grid.Controls.Add(c);
                };

                var builtIn = Theme.Palettes.Where(p => p.Key != Theme.CustomKey).ToList();
                var cmbBase = new DarkCombo { Width = S(250) };
                cmbBase.Items.AddRange(builtIn.Select(p => (object)p.Name).ToArray());
                cmbBase.SelectedIndex = Math.Max(0, builtIn.FindIndex(p => p.Key == spec.Base));
                row("Pornește de la tema", cmbBase);

                var swatches = new List<KeyValuePair<Button, Func<int>>>();
                Func<string, Func<int>, Action<int>, Button> swatch = (cap, get, set) =>
                {
                    var b = new Button { Width = S(250), Height = S(30), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                    b.FlatAppearance.BorderColor = Theme.Border;
                    Action paint = () =>
                    {
                        var c = Theme.Hex(get());
                        b.BackColor = c;
                        b.ForeColor = Theme.Luma(c) > 0.5 ? Color.Black : Color.White;
                        b.Text = "  #" + get().ToString("X6");
                    };
                    paint();
                    b.Click += (s, e) =>
                    {
                        using (var cd = new ColorDialog { Color = Theme.Hex(get()), FullOpen = true, AnyColor = true })
                            if (cd.ShowDialog(f) == DialogResult.OK) { set((cd.Color.R << 16) | (cd.Color.G << 8) | cd.Color.B); paint(); }
                    };
                    b.Tag = paint;
                    swatches.Add(new KeyValuePair<Button, Func<int>>(b, get));
                    row(cap, b);
                    return b;
                };
                swatch("Fundal", () => spec.Bg, v => spec.Bg = v);
                swatch("Carduri și liste", () => spec.Surface, v => spec.Surface = v);
                swatch("Text", () => spec.Text, v => spec.Text = v);
                swatch("Culoare principală", () => spec.Accent, v => spec.Accent = v);
                swatch("Culoare secundară", () => spec.Accent2, v => spec.Accent2 = v);

                var families = new InstalledFontCollection().Families.Select(x => x.Name).ToList();
                var cmbFont = new DarkCombo { Width = S(250), DropDownHeight = S(320) };
                cmbFont.Items.AddRange(families.Cast<object>().ToArray());
                var cmbHead = new DarkCombo { Width = S(250), DropDownHeight = S(320) };
                cmbHead.Items.Add("La fel ca textul");
                cmbHead.Items.AddRange(families.Cast<object>().ToArray());
                var cmbSize = new DarkCombo { Width = S(250) };
                cmbSize.Items.AddRange(SizeNames.Cast<object>().ToArray());
                row("Font", cmbFont);
                row("Font pentru titluri", cmbHead);
                row("Mărimea textului", cmbSize);

                var tFlat = new ToggleSwitch("Butoane plate, fără gradient");
                var tSquare = new ToggleSwitch("Colțuri drepte");
                // unul sub altul: cu un font lat (ex. tema Terminal) nu încap pe același rând
                var toggles = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Bg, WrapContents = false, FlowDirection = FlowDirection.TopDown };
                tFlat.Margin = new Padding(0, 0, 0, S(8));
                toggles.Controls.Add(tFlat);
                toggles.Controls.Add(tSquare);
                row("Stil", toggles);

                var contrast = new Label { Dock = DockStyle.Top, Height = S(40), ForeColor = Theme.Muted, Font = Theme.Small, BackColor = Theme.Bg, UseMnemonic = false };

                bool loading = false;
                Action updateContrast = () =>
                {
                    double ct = Contrast(Theme.Hex(spec.Text), Theme.Hex(spec.Surface));
                    double ca = Contrast(Theme.Hex(spec.Accent), Theme.Hex(spec.Surface));
                    contrast.Text = "Contrast text: " + ct.ToString("0.0") + ":1 " + (ct >= 7 ? "(foarte bun)" : ct >= 4.5 ? "(bun)" : "(prea mic: textul se citește greu)") +
                                    "   ·   culoare principală: " + ca.ToString("0.0") + ":1 " + (ca >= 3 ? "(bun)" : "(prea mic)");
                    contrast.ForeColor = ct < 4.5 || ca < 3 ? Theme.Warning : Theme.Muted;
                };
                Action load = () =>
                {
                    loading = true;
                    foreach (var sw in swatches) ((Action)sw.Key.Tag)();
                    cmbFont.SelectedIndex = Math.Max(0, families.FindIndex(x => string.Equals(x, spec.Font, StringComparison.OrdinalIgnoreCase)));
                    int hi = families.FindIndex(x => string.Equals(x, spec.HeadFont, StringComparison.OrdinalIgnoreCase));
                    cmbHead.SelectedIndex = spec.HeadFont.Length == 0 || hi < 0 ? 0 : hi + 1;
                    int si = Array.FindIndex(SizeValues, v => Math.Abs(v - spec.Size) < 0.2f);
                    cmbSize.SelectedIndex = si < 0 ? 1 : si;
                    tFlat.Checked = spec.Flat;
                    tSquare.Checked = spec.Square;
                    updateContrast();
                    loading = false;
                };
                load();
                foreach (var sw in swatches) sw.Key.Click += (s, e) => updateContrast();
                cmbBase.SelectedIndexChanged += (s, e) =>
                {
                    if (loading) return;
                    spec = CustomSpec.FromPalette(builtIn[cmbBase.SelectedIndex]);
                    load();
                };
                cmbFont.SelectedIndexChanged += (s, e) => { if (!loading && cmbFont.SelectedIndex >= 0) spec.Font = families[cmbFont.SelectedIndex]; };
                cmbHead.SelectedIndexChanged += (s, e) => { if (!loading) spec.HeadFont = cmbHead.SelectedIndex <= 0 ? "" : families[cmbHead.SelectedIndex - 1]; };
                cmbSize.SelectedIndexChanged += (s, e) => { if (!loading && cmbSize.SelectedIndex >= 0) spec.Size = SizeValues[cmbSize.SelectedIndex]; };
                tFlat.CheckedChanged += (s, e) => { if (!loading) spec.Flat = tFlat.Checked; };
                tSquare.CheckedChanged += (s, e) => { if (!loading) spec.Square = tSquare.Checked; };

                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
                var save = new NeonButton("Salvează", null, ButtonKind.Primary) { Margin = new Padding(0) };
                save.Click += (s, e) => { f.DialogResult = DialogResult.OK; f.Close(); };
                var cancel = new NeonButton("Anulează", null, ButtonKind.Secondary);
                cancel.Click += (s, e) => f.Close();
                var preview = new NeonButton("Previzualizează", GPalette, ButtonKind.Ghost);
                preview.Click += (s, e) => { ApplyCustomTheme(spec, false); previewed = true; };
                buttons.Controls.AddRange(new Control[] { save, cancel, preview });
                Stack(f, grid, contrast, buttons);
                f.CancelButton = cancel;

                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    ApplyCustomTheme(spec, true);
                    return;
                }
            }
            if (!previewed) return;
            // anulat după previzualizare: revine tema de dinainte
            if (prevCustom != null) Theme.SetCustom(prevCustom);
            ApplyTheme(prevKey == Theme.CustomKey && prevCustom == null ? Theme.Palettes[0].Key : prevKey);
        }

        void ApplyCustomTheme(CustomSpec spec, bool save)
        {
            Theme.SetCustom(spec);
            ApplyTheme(Theme.CustomKey);
            if (save)
            {
                settings.CustomTheme = spec.ToString();
                settings.Theme = Theme.CustomKey;
                settings.Save();
            }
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
            Func<string, string, string, Action<string>, Panel> keyRow = (cap, value, url, save) =>
            {
                var r = new Panel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface, Padding = new Padding(0, S(4), 0, S(4)) };
                var l = new Label { Text = cap, Dock = DockStyle.Left, Width = S(130), ForeColor = Theme.TextSoft, BackColor = Theme.Surface, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                var box = new InputBox(null, false) { Dock = DockStyle.Fill };
                box.Text = value ?? "";
                box.Box.UseSystemPasswordChar = true;
                Theme.Cue(box.Box, "lipește cheia aici");
                // se salvează imediat ce cheia e lipită sau scrisă, nu doar la ieșirea din câmp
                box.Box.TextChanged += (s, e) => save(box.Text.Trim());
                var get = new NeonButton("Obține o cheie", GOpen, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(34) };
                get.Click += (s, e) => OpenUrl(url);
                Stack(r, l, get, Gap(DockStyle.Right, 8), box);
                return r;
            };
            var gb = keyRow("Google Books", settings.GoogleBooksKey, "https://console.cloud.google.com/apis/library/books.googleapis.com", v =>
            {
                settings.GoogleBooksKey = Discovery.GoogleBooksKey = v;
                settings.Save();
            });
            var oa = keyRow("OpenAlex", settings.OpenAlexKey, "https://openalex.org/settings/api", v =>
            {
                settings.OpenAlexKey = Discovery.OpenAlexKey = v;
                settings.Save();
            });
            Stack(card, title, note, gb, oa);
            return card;
        }
    }
}
