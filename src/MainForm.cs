using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    public partial class MainForm : Form
    {
        // glife Segoe Fluent Icons / MDL2
        const string GSearch = "", GDownload = "", GLibrary = "", GArticle = "", GGlobe = "",
                     GSettings = "", GLink = "", GOpen = "", GFolder = "", GCancel = "",
                     GRefresh = "", GInfo = "", GCopy = "", GPulse = "", GClear = "",
                     GFile = "", GBook = "", GCheck = "", GWarn = "";

        readonly AppSettings settings;
        static int S(int v) { return Theme.S(v); }

        const string GPalette = "", GShop = "", GStore = "", GLog = "", GSpeed = "";
        const string GConvert = "", GEye = "", GEyeOff = "", GSave = "";

        Panel content;
        Panel pageBooks, pageStores, pageArticles, pageBiblio, pageDownloads, pageMirrors, pageSettings;
        NavButton navBooks, navStores, navArticles, navBiblio, navDownloads, navMirrors, navSettings;
        NeonButton btnTheme;
        readonly List<ToolStripDropDownMenu> menus = new List<ToolStripDropDownMenu>();
        readonly List<Action> themeHooks = new List<Action>();   // controale cu culori derivate (amestecuri), recalculate la schimbarea temei
        StatusDot dotLibGen, dotSciHub, dotSlum;
        Card toast;
        Label toastTitle, toastText, toastIcon;
        System.Windows.Forms.Timer toastTimer;
        string toastFile;
        Action toastAction;

        // Cărți
        InputBox txtQuery;
        DarkCombo cmbColumn, cmbExt, cmbLang, cmbCount, cmbDeepDepth;
        CheckDropDown ddSources, ddTopicSources, ddTopicLangs, ddDeepLangs;
        Segmented segBooks;
        Label lblModeHint;
        Panel rowPrecise, rowTopic, rowDeep, authorGap;
        InputBox txtAuthor;
        LinkLabel lnkSuggest;
        NeonButton btnSearch;
        DarkListView lvBooks;
        Label lblResults, booksEmpty;
        CancellationTokenSource searchCts;
        Panel detailBody;
        Label detailEmpty, dTitle, dAuthors, dMd5;
        DetailPane bookPane;
        Label dYear, dLang, dFormat, dSize, dPublisher;
        Panel dMetaRows;
        NeonButton dDownload, dLinks, dOpen, dCopy;

        // Articole
        InputBox txtDois, txtSciLog;
        NeonButton btnSciDownload, btnSciInfo, btnSciBrowser;

        // Descărcări
        const int DlColTitle = 0, DlColFormat = 1, DlColKind = 2, DlColFolder = 3, DlColAdded = 4, DlColSize = 5, DlColState = 6;
        DarkListView lvDownloads;
        Label downloadsEmpty;
        ToolTip dlCellTip;
        ListViewItem dlTipItem;
        int dlTipCol = -1;
        string dlTipText;
        bool dlTipIsError;

        // Oglinzi
        DarkListView lvMirrors, lvProviders;
        NeonButton btnRefreshMirrors, btnProbeMirrors;
        Label lblMirrorsInfo;
        readonly Dictionary<string, string> probeResults = new Dictionary<string, string>();

        // Setări
        InputBox txtFolder;
        ToggleSwitch chkAutoMirrors, chkBrowserFallback, chkVerifyMd5, chkSwitchSlow;
        NumericUpDown numParallel;
        DarkCombo cmbTheme;
        NeonButton btnCustomTheme, btnDeleteTheme, btnNewTheme;

        // Actualizări
        Panel updateRow;
        NeonButton btnUpdate, btnCheckUpdate;
        ToggleSwitch chkAutoUpdates;
        Label lblUpdate;
        UpdateInfo pendingUpdate;
        bool updating, closingForUpdate;

        public MainForm(AppSettings settings)
        {
            this.settings = settings;
            Text = "Book Downloader";
            Font = Theme.UI;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(S(1280), S(800));
            MinimumSize = new Size(S(1020), S(640));
            RestoreWindowPlacement();
            Resize += (s, e) => { if (WindowState != FormWindowState.Minimized) wasMaximized = WindowState == FormWindowState.Maximized; };
            KeyPreview = true;
            // iconița ferestrei și a barei de activități urmează tema (cea din .exe e neutră)
            ApplyThemeIcon();
            HandleCreated += (s, e) => { Theme.DarkTitleBar(this); PageRenderer.Attach(this); };

            SuspendLayout();
            content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            pageBooks = BuildBooksPage();
            pageStores = BuildStoresPage();
            pageMap = BuildMapPage();
            pageArticles = BuildArticlesPage();
            pageBiblio = BuildBiblioPage();
            pageDownloads = BuildDownloadsPage();
            pageMirrors = BuildMirrorsPage();
            pageSettings = BuildSettingsPage();
            ConfirmSettingChanges(pageSettings);
            content.Controls.AddRange(new Control[] { pageBooks, pageStores, pageArticles, pageBiblio, pageMap, pageDownloads, pageMirrors, pageSettings });

            var sidebar = BuildSidebar();
            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };
            var bar = BuildStatusBar();
            Stack(this, bar, sidebar, divider, content);
            BuildToast();
            ResumeLayout(true);

            ShowPage(pageBooks, navBooks);

            DownloadManager.MaxParallel = settings.MaxParallelDownloads;
            DownloadManager.VerifyMd5 = settings.VerifyMd5;
            Discovery.GoogleBooksKey = settings.GoogleBooksKey ?? "";
            Discovery.OpenAlexKey = settings.OpenAlexKey ?? "";
            Converter.CalibreOverride = settings.CalibrePath ?? "";
            DownloadManager.SwitchSlow = settings.SwitchSlowProviders;
            DownloadManager.Finished += item => BeginInvokeSafe(() => OnDownloadFinished(item));
            ProviderStats.Updated += () => BeginInvokeSafe(ScheduleProviderRefresh);
            Shown += async (s, e) =>
            {
                txtQuery.Box.Focus();
                InitLibraryAndWatchers();
                FillMirrorList();
                if (settings.AutoCheckUpdates) { var _ = CheckForUpdates(false); }
                if (settings.AutoUpdateMirrors) await RefreshMirrors(false);
            };
        }

        // ================================================================ utilitare de layout
        /// <summary>Adaugă controalele astfel încât primul să fie cel mai exterior (ordinea de docking din WinForms).</summary>
        static void Stack(Control parent, params Control[] outerToInner)
        {
            for (int i = outerToInner.Length - 1; i >= 0; i--) parent.Controls.Add(outerToInner[i]);
        }

        static Panel Gap(DockStyle dock, int size)
        {
            var p = new Panel { Dock = dock, BackColor = Color.Transparent };
            if (dock == DockStyle.Left || dock == DockStyle.Right) p.Width = S(size); else p.Height = S(size);
            return p;
        }

        Panel NewPage(string title, string subtitle, out Panel header)
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(S(28), S(20), S(28), S(20)), Visible = false };
            header = new Panel { Dock = DockStyle.Top, Height = S(74), BackColor = Theme.Bg };
            var t = Theme.MakeLabel(title, Theme.H1, Theme.Text);
            t.Location = new Point(-S(2), 0);
            var sub = Theme.MakeLabel(subtitle, Theme.UI, Theme.Muted);
            sub.Location = new Point(0, S(40));
            header.Controls.Add(t);
            header.Controls.Add(sub);
            header.Paint += (s, e) =>
            {
                // mică linie neon sub titlu
                var r = new RectangleF(0, S(68), S(56), S(3));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Theme.Round(r, S(1)))
                using (var b = Theme.AccentBrush(r, 1f)) e.Graphics.FillPath(b, path);
            };
            return page;
        }

        // ================================================================ panoul de detalii din dreapta, care se poate ascunde
        /// <summary>
        /// Primul clic pe un rând arată detaliile în dreapta; încă un clic pe același rând (sau ✕) le ascunde, iar lista
        /// se lărgește (coloana titlului ia locul). Un clic pe alt rând, sau din nou pe același, le arată la loc.
        /// Dublu-clicul (descărcarea) nu ascunde panoul.
        /// </summary>
        sealed class DetailPane
        {
            public Control Pane, Gap;
            public ListViewItem Last;
            System.Windows.Forms.Timer pending;
            int scheduledAt, lastDouble = int.MinValue / 2;

            public bool Collapsed { get { return !Pane.Visible; } }

            public void Show()
            {
                Cancel();
                if (Pane.Visible) return;
                Pane.Visible = true;
                Gap.Visible = true;
            }

            public void Hide()
            {
                Cancel();
                if (!Pane.Visible) return;
                Pane.Visible = false;
                Gap.Visible = false;
            }

            public void DoubleClicked() { lastDouble = Environment.TickCount; Cancel(); }

            /// <summary>Ascunde după durata unui dublu-clic, dacă între timp nu a venit unul.</summary>
            public void HideSoon()
            {
                Cancel();
                scheduledAt = Environment.TickCount;
                pending = new System.Windows.Forms.Timer { Interval = SystemInformation.DoubleClickTime + 20 };
                pending.Tick += (s, e) =>
                {
                    bool dbl = lastDouble - scheduledAt >= -SystemInformation.DoubleClickTime;
                    Cancel();
                    if (!dbl) Hide();
                };
                pending.Start();
            }

            void Cancel()
            {
                if (pending == null) return;
                pending.Stop();
                pending.Dispose();
                pending = null;
            }
        }

        DetailPane MakeDetailPane(ListView lv, Control pane, Control gap)
        {
            var d = new DetailPane { Pane = pane, Gap = gap };
            lv.MouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left || (ModifierKeys & (Keys.Control | Keys.Shift)) != 0) return;
                var it = lv.GetItemAt(e.X, e.Y);
                if (it == null) return;
                if (d.Collapsed) { d.Show(); d.Last = it; return; }
                if (it == d.Last && lv.SelectedItems.Count == 1 && it.Selected) d.HideSoon();
                else d.Last = it;
            };
            lv.MouseDoubleClick += (s, e) => d.DoubleClicked();
            lv.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape && !d.Collapsed) { d.Hide(); e.Handled = true; } };
            return d;
        }

        /// <summary>Butonul mic ✕ din colțul panoului de detalii.</summary>
        Label CloseX(string tip, Action onClick)
        {
            var x = new Label
            {
                Dock = DockStyle.Right, Width = S(26), Text = GCancel, Font = Theme.IconsSmall, ForeColor = Theme.Muted, BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand, UseMnemonic = false, AccessibleName = tip, AccessibleRole = AccessibleRole.PushButton
            };
            x.MouseEnter += (s, e) => x.ForeColor = Theme.Accent;
            x.MouseLeave += (s, e) => x.ForeColor = Theme.Muted;
            x.Click += (s, e) => onClick();
            themeHooks.Add(() => x.ForeColor = Theme.Muted);
            closeTips.SetToolTip(x, tip);
            return x;
        }

        readonly ToolTip closeTips = new ToolTip();

        static Label Caption(string text)
        {
            var l = Theme.MakeLabel(text.ToUpperInvariant(), Theme.SmallBold, Theme.Muted);
            return l;
        }

        static Label Wrapped(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, AutoSize = false, Dock = DockStyle.Top, BackColor = Color.Transparent, UseMnemonic = false };
        }

        static void FitHeight(Label l, int extra)
        {
            int w = Math.Max(10, l.Width);
            l.Height = TextRenderer.MeasureText(l.Text ?? "", l.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(extra);
        }


        void BeginInvokeSafe(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }

        static void OpenUrl(string url)
        {
            try { Platform.Open(url); }
            catch (Exception ex) { MessageBox.Show("Nu am putut deschide: " + url + "\n" + ex.Message, "Book Downloader"); }
        }

        // ================================================================ meniu lateral, bară de stare, notificări
        Panel BuildSidebar()
        {
            var side = new Panel { Dock = DockStyle.Left, Width = S(236), BackColor = Theme.Sidebar };

            var brand = new Panel { Dock = DockStyle.Top, Height = S(96), BackColor = Theme.Sidebar };
            brand.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int x = S(22), y = S(26);
                if (brandLogo == null) try { brandLogo = AppIcon.Draw(S(40), Theme.IconColors()); } catch { }
                if (brandLogo != null) g.DrawImage(brandLogo, new Rectangle(x, y, S(40), S(40)));
                TextRenderer.DrawText(g, "Book Downloader", Theme.H2, new Point(x + S(50), y - S(1)), Theme.Text);
                TextRenderer.DrawText(g, Theme.Current.Tagline, Theme.SmallBold, new Rectangle(x + S(51), y + S(23), brand.Width - x - S(56), S(18)), Theme.Accent,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };

            navBooks = new NavButton("Cărți", GLibrary);
            navStores = new NavButton("Disponibilitate", GShop);
            navMap = new NavButton("Hartă", GMap);
            navArticles = new NavButton("Articole", GArticle);
            navBiblio = new NavButton("Bibliografie", GBiblio);
            navDownloads = new NavButton("Descărcări", GDownload);
            navMirrors = new NavButton("Oglinzi", GGlobe);
            navSettings = new NavButton("Setări", GSettings);
            navBooks.Click += (s, e) => ShowPage(pageBooks, navBooks);
            navStores.Click += (s, e) => ShowPage(pageStores, navStores);
            navMap.Click += (s, e) => ShowPage(pageMap, navMap);
            navArticles.Click += (s, e) => ShowPage(pageArticles, navArticles);
            navBiblio.Click += (s, e) => ShowPage(pageBiblio, navBiblio);
            navDownloads.Click += (s, e) => ShowPage(pageDownloads, navDownloads);
            navMirrors.Click += (s, e) => ShowPage(pageMirrors, navMirrors);
            navSettings.Click += (s, e) => ShowPage(pageSettings, navSettings);

            var navLabel = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Sidebar };
            var nl = Caption("Navigare"); nl.Location = new Point(S(24), S(8)); navLabel.Controls.Add(nl);

            // partea de jos: starea oglinzilor
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(150), BackColor = Theme.Sidebar, Padding = new Padding(0, S(12), 0, S(14)) };
            var sl = new Panel { Dock = DockStyle.Top, Height = S(28), BackColor = Theme.Sidebar };
            var slc = Caption("Stare rețea"); slc.Location = new Point(S(24), S(6)); sl.Controls.Add(slc);
            dotLibGen = new StatusDot(); dotLibGen.Set("LibGen", "—", Theme.Muted);
            dotSciHub = new StatusDot(); dotSciHub.Set("Sci-Hub", "—", Theme.Muted);
            dotSlum = new StatusDot(); dotSlum.Set("SLUM", "se încarcă…", Theme.Muted);
            var ver = Theme.MakeLabel("v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "  ·  Ctrl+1…8  ·  Ctrl+T", Theme.Small, Theme.Mix(Theme.Muted, Theme.Sidebar, 0.3f));
            themeHooks.Add(() => ver.ForeColor = Theme.Mix(Theme.Muted, Theme.Sidebar, 0.3f));
            var verP = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Sidebar };
            ver.Location = new Point(S(24), S(10)); verP.Controls.Add(ver);
            bottom.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, S(20), 0, bottom.Width - S(20), 0); };
            Stack(bottom, sl, dotLibGen, dotSciHub, dotSlum, verP);

            // butonul de schimbare a temei: trece prin Neon → Terminal → Academic
            var themeRow = new Panel { Dock = DockStyle.Bottom, Height = S(48), BackColor = Theme.Sidebar, Padding = new Padding(S(14), S(6), S(14), S(6)) };
            btnTheme = new NeonButton("Temă: " + Theme.Current.Name, GPalette, ButtonKind.Secondary) { Dock = DockStyle.Fill, Height = S(36) };
            btnTheme.Click += (s, e) => CycleTheme();
            themeRow.Controls.Add(btnTheme);

            // butonul de update: apare doar când pe GitHub există o versiune nouă
            updateRow = new Panel { Dock = DockStyle.Bottom, Height = S(48), BackColor = Theme.Sidebar, Padding = new Padding(S(14), S(6), S(14), S(6)), Visible = false };
            btnUpdate = new NeonButton("Actualizare disponibilă", GDownload, ButtonKind.Primary) { Dock = DockStyle.Fill, Height = S(36) };
            btnUpdate.Click += (s, e) => PromptUpdate();
            updateRow.Controls.Add(btnUpdate);

            Stack(side, brand, navLabel, navBooks, navStores, navArticles, navBiblio, navMap, navDownloads, navMirrors, navSettings, bottom, themeRow, updateRow);
            return side;
        }

        void BuildToast()
        {
            toast = new Card { Width = S(360), Height = S(78), Glow = true, Fill = Theme.Surface2, Visible = false, Padding = new Padding(S(14), S(12), S(14), S(10)), Cursor = Cursors.Hand };
            toast.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            toastIcon = new Label { Dock = DockStyle.Left, Width = S(34), Font = Theme.IconsLarge, ForeColor = Theme.Success, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent };
            toastTitle = new Label { Dock = DockStyle.Top, Height = S(24), Font = Theme.UIBold, ForeColor = Theme.Text, BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
            toastText = new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
            Stack(toast, toastIcon, toastTitle, toastText);
            EventHandler click = (s, e) =>
            {
                toast.Visible = false;
                if (toastAction != null) toastAction();
                else if (toastFile != null && File.Exists(toastFile)) OpenUrl(toastFile);
                else ShowPage(pageDownloads, navDownloads);
            };
            foreach (Control c in new Control[] { toast, toastIcon, toastTitle, toastText }) c.Click += click;
            Controls.Add(toast);
            toastTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); toast.Visible = false; };
        }

        /// <summary>Notificare care, la clic, face ce spune action (de ex. deschide pagina cu rezultatul).</summary>
        void ShowNotice(string glyph, Color color, string title, string text, Action action)
        {
            ShowToast(glyph, color, title, text, null);
            toastAction = action ?? (() => { });
        }

        void ShowToast(string glyph, Color color, string title, string text, string file)
        {
            toastAction = null;
            toastTimer.Interval = color == Theme.Danger || color == Theme.Warning ? 9000 : 5000;   // ce a mers prost rămâne mai mult pe ecran
            toastIcon.Text = glyph;
            toastIcon.ForeColor = color;
            toastTitle.Text = title;
            toastText.Text = text;
            toastFile = file;
            toast.Location = new Point(ClientSize.Width - toast.Width - S(22), ClientSize.Height - toast.Height - S(40));
            toast.Visible = true;
            toast.BringToFront();
            toastTimer.Stop();
            toastTimer.Start();
        }

        void ShowPage(Panel page, NavButton nav)
        {
            if (page == null) return;
            HideDownloadCellTip();
            foreach (Control c in content.Controls) c.Visible = c == page;
            foreach (var n in new[] { navBooks, navStores, navArticles, navBiblio, navMap, navDownloads, navMirrors, navSettings })
                if (n != null) n.Active = n == nav;
            if (page == pageBooks && txtQuery != null && txtQuery.Box != null && txtQuery.Box.CanFocus) txtQuery.Box.Focus();
            else if (page == pageStores && txtStoreQuery != null && txtStoreQuery.Box != null && txtStoreQuery.Box.CanFocus) txtStoreQuery.Box.Focus();
            else if (page == pageArticles)
            {
                var box = artMode == 0 ? (txtDois != null ? txtDois.Box : null) : (txtArtQuery != null ? txtArtQuery.Box : null);
                if (box != null && box.CanFocus) box.Focus();
            }
            else if (page == pageBiblio && txtBiblio != null && txtBiblio.Box != null && txtBiblio.Box.CanFocus) txtBiblio.Box.Focus();
            else if (page == pageMirrors) FillProviderList();
            else if (page == pageMap) EnsureMap();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.D1: ShowPage(pageBooks, navBooks); return true;
                case Keys.Control | Keys.D2: ShowPage(pageStores, navStores); return true;
                case Keys.Control | Keys.D3: ShowPage(pageArticles, navArticles); return true;
                case Keys.Control | Keys.D4: ShowPage(pageMap, navMap); return true;
                case Keys.Control | Keys.D5: ShowPage(pageDownloads, navDownloads); return true;
                case Keys.Control | Keys.D6: ShowPage(pageMirrors, navMirrors); return true;
                case Keys.Control | Keys.D7: ShowPage(pageSettings, navSettings); return true;
                case Keys.Control | Keys.D8: ShowPage(pageBiblio, navBiblio); return true;
                case Keys.Control | Keys.T: CycleTheme(); return true;
                case Keys.Control | Keys.F:
                case Keys.Control | Keys.L:
                    ShowPage(pageBooks, navBooks); txtQuery.Box.SelectAll(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ================================================================ pagina Cărți
        static readonly string[] BookModeHints =
        {
            "Titlu, autor, ISBN, serie sau editură, în bibliotecile online alese la „Surse”.",
            "Cărți despre o temă: căutarea se traduce automat în limbile alese și se verifică dacă există fișiere.",
            "Ultima soluție pentru o carte negăsită: caută titlul pe tot internetul, în mai multe limbi (1–5 minute).",
        };

        Panel BuildBooksPage()
        {
            Panel header;
            var page = NewPage("Cărți", "Caută și descarcă din bibliotecile online, descoperă cărți pe o temă sau caută pe tot internetul un titlu greu de găsit.", out header);

            // --- cardul de căutare
            var search = new Card { Dock = DockStyle.Top, Height = S(176), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(10)) };
            var row0 = new Panel { Dock = DockStyle.Top, Height = S(46), BackColor = Theme.Surface };
            segBooks = new Segmented("Căutare precisă", "Căutare tematică", "Căutare avansată") { Location = new Point(0, 0) };
            segBooks.Hints.AddRange(BookModeHints);
            lblModeHint = Theme.MakeLabel(BookModeHints[0], Theme.Small, Theme.Muted);
            lblModeHint.Location = new Point(segBooks.Width + S(14), S(9));
            segBooks.Resize += (s, e) => lblModeHint.Left = segBooks.Width + S(14);
            segBooks.SelectedChanged += (s, e) => SetBookMode(segBooks.SelectedIndex);
            row0.Controls.Add(segBooks);
            row0.Controls.Add(lblModeHint);

            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtQuery = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtQuery.Box.Font = Theme.Input;
            txtQuery.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSearch(); } };
            txtAuthor = new InputBox(null, false) { Dock = DockStyle.Right, Width = S(250), Height = S(40), Visible = false };
            txtAuthor.Box.Font = Theme.Input;
            Theme.Cue(txtAuthor.Box, "Autorul (opțional)");
            txtAuthor.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSearch(); } };
            authorGap = Gap(DockStyle.Right, 10);
            authorGap.Visible = false;
            btnSearch = new NeonButton("Caută", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnSearch.Fit();
            btnSearch.Click += (s, e) => { if (booksJobCts != null) StopBooksSearch(); else DoSearch(); };
            EscClears(txtQuery, ClearBooksPage);
            EscClears(txtAuthor, ClearBooksPage);
            Stack(row1, btnSearch, Gap(DockStyle.Right, 8), ClearButton(ClearBooksPage), Gap(DockStyle.Right, 10), txtAuthor, authorGap, txtQuery);

            // --- filtrele căutării precise
            rowPrecise = FilterRow();
            cmbColumn = Combo(LibGen.Columns.Select(c => c[0]), 96);
            cmbExt = Combo(new[] { "Orice format", "pdf", "epub", "mobi", "azw3", "djvu", "fb2", "txt", "doc", "rtf" }, 120);
            cmbExt.SelectedIndexChanged += (s, e) => ShowResults();
            cmbLang = Combo(Languages.Options.Select(o => o[0]), 120);
            // filtrul de limbă se aplică pe rezultate; o căutare nouă cere mai multe rezultate, ca să rămână destule după filtrare
            cmbLang.SelectedIndexChanged += (s, e) => ShowResults();
            cmbCount = Combo(new[] { "25", "50", "100" }, 58);
            ddSources = new CheckDropDown("Surse", 132);
            foreach (var src in BookSourceList) ddSources.Add(src[0], src[1], false, src[2]);
            ddSources.SetChecked((settings.BookSources ?? "").Split(','));
            ddSources.CheckedChanged += (s, e) => { settings.BookSources = string.Join(",", ddSources.CheckedKeys); settings.Save(); };
            AddFilter(rowPrecise, "Surse", ddSources);
            AddFilter(rowPrecise, "Câmp", cmbColumn);
            AddFilter(rowPrecise, "Format", cmbExt);
            AddFilter(rowPrecise, "Limbă", cmbLang);
            AddFilter(rowPrecise, "Rezultate", cmbCount);

            // --- filtrele căutării tematice
            rowTopic = FilterRow();
            ddTopicLangs = LangDropDown();
            ddTopicSources = new CheckDropDown("Cataloage", 150);
            foreach (var src in TopicSourceList) ddTopicSources.Add(src[0], src[1], true, src[2]);
            AddFilter(rowTopic, "Limbi", ddTopicLangs);
            AddFilter(rowTopic, "Cataloage", ddTopicSources);
            var topicNote = Theme.MakeLabel("Tema scrisă în română se caută și tradusă: în engleză, germană, franceză… după limbile bifate.", Theme.Small, Theme.Muted);
            topicNote.Margin = new Padding(S(4), S(9), 0, 0);
            rowTopic.Controls.Add(topicNote);

            // --- filtrele căutării avansate
            rowDeep = FilterRow();
            ddDeepLangs = LangDropDown();
            cmbDeepDepth = Combo(new[] { "Rapidă (1–2 min)", "Completă (până la 5 min)" }, 170);
            var bBrowser = new NeonButton("Caută și în browser", GOpen, ButtonKind.Ghost) { Height = S(28), Margin = new Padding(S(4), 0, 0, 0) };
            bBrowser.Click += (s, e) => OpenDeepInBrowser(false);
            var bLog = new NeonButton("Jurnalul căutării", GLog, ButtonKind.Ghost) { Height = S(28), Margin = new Padding(0) };
            bLog.Click += (s, e) => ShowTextDialog("Jurnalul căutării avansate", deepLog.Count == 0 ? "Nicio căutare avansată în această sesiune." : string.Join(Environment.NewLine, deepLog));
            AddFilter(rowDeep, "Limbi", ddDeepLangs);
            AddFilter(rowDeep, "Durată", cmbDeepDepth);
            rowDeep.Controls.Add(bBrowser);
            rowDeep.Controls.Add(bLog);
            Stack(search, row0, row1, rowPrecise, rowTopic, rowDeep);
            AutoHeight(search);

            // --- detalii (dreapta)
            var detail = new Card { Dock = DockStyle.Right, Width = S(320), Padding = new Padding(S(20), S(18), S(20), S(18)) };
            BuildDetailCard(detail);

            // --- rezultate
            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblResults = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, Text = "Rezultate", UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            // „Ai vrut să scrii…?” / „caută exact ce am scris” / „înapoi la rezultatele tematice”
            lnkSuggest = new LinkLabel { Dock = DockStyle.Right, AutoSize = true, Font = Theme.UI, TextAlign = ContentAlignment.MiddleRight, Visible = false, BackColor = Theme.Surface,
                                         LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, VisitedLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, UseMnemonic = false,
                                         Padding = new Padding(0, S(7), 0, 0) };
            themeHooks.Add(() => { lnkSuggest.LinkColor = lnkSuggest.VisitedLinkColor = Theme.Accent; lnkSuggest.ActiveLinkColor = Theme.Accent2; lnkSuggest.BackColor = Theme.Surface; });
            lnkSuggest.LinkClicked += async (s, e) =>
            {
                if (CurTab.Back != null) { GoBack(CurTab); return; }
                string sq = CurTab.LinkQuery;
                if (sq == null) return;
                txtQuery.Text = sq;
                await DoSearchAsync(sq, false);
            };
            Stack(resBar, lnkSuggest, lblResults);
            lvBooks = new DarkListView { FillColumn = 0 };
            lvBooks.AddColumn("Titlu", 300, 180, 760, DarkListView.ColKind.Text);
            lvBooks.AddColumn("Autor(i)", 150, 100, 230, DarkListView.ColKind.Text, 145);
            lvBooks.AddColumn("An", 52, 46, 66, DarkListView.ColKind.Text, 54);
            lvBooks.AddColumn("Limbă", 76, 64, 120, DarkListView.ColKind.Text, 84);
            lvBooks.AddColumn("Mărime", 72, 60, 96, DarkListView.ColKind.Text, 74);
            lvBooks.AddColumn("Format", 84, 70, 145, DarkListView.ColKind.Pill, 96, true);
            lvBooks.AddColumn("Disponibilitate", 124, 98, 155, DarkListView.ColKind.Text, 118);
            lvBooks.AddColumn("Sursă", 128, 92, 215, DarkListView.ColKind.Pill, 140);
            lvBooks.CustomCell = e =>
            {
                if (string.IsNullOrEmpty(e.SubItem.Text)) return false;
                if (e.ColumnIndex == 5) { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text.ToUpperInvariant(), FormatColor(e.SubItem.Text)); return true; }
                if (e.ColumnIndex == 7) { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, AccessColor((Book)e.Item.Tag)); return true; }
                if (e.ColumnIndex == 7) { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, SourceColor(((Book)e.Item.Tag).Source)); return true; }
                return false;
            };
            // dublu-clic pe format sau pe „descărcabil”: descarcă fișierul; în altă parte a rândului: deschide cartea în browser
            lvBooks.MouseDoubleClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                var hit = lvBooks.HitTest(e.Location);
                if (hit.Item == null) return;
                var b = (Book)hit.Item.Tag;
                int col = hit.SubItem == null ? -1 : hit.Item.SubItems.IndexOf(hit.SubItem);
                bool fileCell = (col == 5 && b.Access == BookAccess.File && !string.IsNullOrEmpty(hit.SubItem.Text)) ||
                                (col == 6 && (b.Access == BookAccess.File || hit.SubItem.Text.Contains("fișier")));
                if (fileCell)
                {
                    if (!hit.Item.Selected) { lvBooks.SelectedItems.Clear(); hit.Item.Selected = true; }
                    DownloadSelectedBooks();
                    return;
                }
                string url = BookPage(b, false);
                if (url != null) { BrowserWatch.TrackBook(b, url); OpenUrl(url); SetStatus("Deschis în browser: " + b.Title + "   (dublu-clic pe format sau pe „descărcabil” pornește descărcarea)"); }
                else SetStatus("Cartea nu are o pagină web. Folosește „Caută fișierele” din dreapta.");
            };
            lvBooks.SelectedIndexChanged += (s, e) => UpdateBookInfo();
            lvBooks.ColumnClick += (s, e) => SortBooks(e.Column);
            lvBooks.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) DownloadSelectedBooks(); };
            lvBooks.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă / caută fișierele", (Action)DownloadSelectedBooks },
                new object[] { "Arată linkurile de descărcare", (Action)ShowLinks },
                new object[] { "Deschide pagina de descărcare în browser", (Action)(() => OpenBookPage(true)) },
                new object[] { "Deschide fișa cărții în browser", (Action)(() => OpenBookPage(false)) },
                null,
                new object[] { "Verifică disponibilitatea în librării și anticariate", (Action)CheckSelectedInStores },
                new object[] { "Caută în bibliotecile publice (WorldCat)", (Action)SearchWorldCat },
                new object[] { "Caută pe tot internetul (căutare avansată)", (Action)DeepSearchSelected },
                null,
                new object[] { "Copiază titlul", (Action)(() => CopyBook(b => b.Title)) },
                new object[] { "Copiază MD5 / ID", (Action)(() => CopyBook(b => b.Id)) });
            booksEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Rezultatele apar aici.\nScrie un titlu, un autor sau un ISBN și apasă Enter."
            };
            Stack(listCard, resBar, booksEmpty, lvBooks);
            lvBooks.Visible = false;

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var gap = Gap(DockStyle.Right, 16);
            Stack(body, detail, gap, listCard);
            bookPane = MakeDetailPane(lvBooks, detail, gap);

            Stack(page, header, search, Gap(DockStyle.Top, 16), body);
            SetBookMode(0);
            UpdateBookInfo();
            return page;
        }

        /// <summary>Rând de filtre: trece pe mai multe linii când nu încape (eticheta rămâne lângă controlul ei).</summary>
        FlowLayoutPanel FilterRow()
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Surface,
                WrapContents = true, Padding = new Padding(0, S(10), 0, 0), Visible = false
            };
        }

        static void AddFilter(Panel row, string caption, Control c)
        {
            var pair = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0, 0, S(14), S(6)), Padding = new Padding(0) };
            var l = Caption(caption);
            l.Margin = new Padding(0, S(8), S(6), 0);
            c.Margin = new Padding(0);
            pair.Controls.Add(l);
            pair.Controls.Add(c);
            row.Controls.Add(pair);
        }

        /// <summary>Înălțimea cardului urmează rândurile vizibile (rândurile de filtre se pot rupe pe două linii).</summary>
        static void AutoHeight(Control card)
        {
            bool busy = false;
            card.Layout += (s, e) =>
            {
                if (busy || !card.Visible) return;
                busy = true;
                try
                {
                    int h = card.Padding.Vertical;
                    foreach (Control c in card.Controls)
                    {
                        if (!c.Visible || c.Dock != DockStyle.Top) continue;
                        var f = c as FlowLayoutPanel;
                        if (f != null && f.WrapContents) f.Height = WrappedHeight(f, card.ClientSize.Width - card.Padding.Horizontal);
                        h += c.Height;
                    }
                    if (h != card.Height) card.Height = h;
                }
                finally { busy = false; }
            };
            card.VisibleChanged += (s, e) => { if (card.Visible) card.PerformLayout(); };
        }

        /// <summary>Înălțimea unui rând care se rupe pe mai multe linii, la lățimea dată.</summary>
        static int WrappedHeight(FlowLayoutPanel f, int width)
        {
            int avail = width - f.Padding.Horizontal, x = 0, line = 0, total = 0;
            foreach (Control c in f.Controls)
            {
                if (!c.Visible) continue;
                var sz = c.AutoSize ? c.GetPreferredSize(Size.Empty) : c.Size;
                int w = sz.Width + c.Margin.Horizontal, h = sz.Height + c.Margin.Vertical;
                if (x > 0 && x + w > avail) { total += line; x = 0; line = 0; }
                x += w;
                line = Math.Max(line, h);
            }
            return total + line + f.Padding.Vertical;
        }

        /// <summary>Sursele căutării precise: cheie, nume, explicație.</summary>
        static readonly string[][] BookSourceList =
        {
            new[] { "LibGen", "Library Genesis", "Cea mai mare bibliotecă de cărți și articole" },
            new[] { "MotW", "Memory of the World", "Bibliotecă publică digitală, fișiere directe" },
            new[] { "Randombook", "Randombook", "Oglindă LibGen, cu linkuri proprii" },
            new[] { "archive.org", "Internet Archive", "Cărți scanate, descărcabile liber" },
            new[] { "Anna's", "Anna's Archive", "Cere adesea verificare anti-robot; atunci nu dă rezultate" },
            new[] { "Gutenberg", "Project Gutenberg", "Cărți din domeniul public (EPUB, text)" },
            new[] { "Open Library", "Open Library", "Cărți libere și cărți de împrumutat online" },
            new[] { "Wikisource", "Wikisource", "Texte transcrise, fără paginația originală" },
            new[] { "Google Books", "Google Books", "Fișe de carte; fișier doar pentru domeniul public" },
        };

        static readonly string[][] TopicSourceList =
        {
            new[] { "Crossref", "Crossref", "Cărți academice: monografii, volume colective" },
            new[] { "Google Books", "Google Books", "Relevanță foarte bună pe teme (are o limită zilnică)" },
            new[] { "Open Library", "Open Library", "Catalog mare, cu subiecte" },
            new[] { "archive.org", "Internet Archive", "Cărți scanate pe temă, multe descărcabile" },
            new[] { "LibGen", "Library Genesis", "Fișiere ale căror titluri conțin cuvintele temei" },
            new[] { "Gutenberg", "Project Gutenberg", "Clasici din domeniul public" },
        };

        CheckDropDown LangDropDown()
        {
            var dd = new CheckDropDown("Limbi", 150);
            var on = (settings.TopicLangs ?? "ro,en").Split(',');
            foreach (var l in Lang.All) dd.Add(l.Code, l.Name, on.Contains(l.Code));
            dd.Summary = d =>
            {
                var k = d.CheckedKeys;
                return k.Count == 0 ? "doar originalul" : k.Count > 5 ? k.Count + " limbi" : string.Join(", ", k.Select(x => x.ToUpperInvariant()));
            };
            dd.CheckedChanged += (s, e) =>
            {
                settings.TopicLangs = string.Join(",", dd.CheckedKeys);
                settings.Save();
                foreach (var other in new[] { ddTopicLangs, ddDeepLangs, ddArtLangs, ddArtDeepLangs }) if (other != null && other != dd) other.SetChecked(dd.CheckedKeys);
            };
            return dd;
        }

        int bookMode;

        void SetBookMode(int m)
        {
            if (m != bookMode && txtQuery != null)
            {
                // fiecare mod își păstrează căutarea și rezultatele până la o nouă căutare în el sau „Golește”
                CurTab.Query = txtQuery.Text;
                CurTab.Author = txtAuthor.Text;
                bookMode = m;
                txtQuery.Text = CurTab.Query;
                txtAuthor.Text = CurTab.Author;
                lblResults.Text = CurTab.Label;
                lnkSuggest.Text = CurTab.LinkText ?? "";
                lnkSuggest.Visible = CurTab.LinkText != null;
            }
            bookMode = m;
            rowPrecise.Visible = m == 0;
            rowTopic.Visible = m == 1;
            rowDeep.Visible = m == 2;
            txtAuthor.Visible = authorGap.Visible = m == 2;
            lblModeHint.Text = BookModeHints[m];
            string cue = m == 0 ? "Titlu, autor sau ISBN (ex.: Dune Frank Herbert, 9780441013593)"
                       : m == 1 ? "Tema, în orice limbă (ex.: filosofia limbajului, istoria Bizanțului)"
                       : "Titlul cărții, cât mai exact (ex.: Monadologia)";
            Theme.Cue(txtQuery.Box, cue);
            if (Platform.IsWindows && txtQuery.Box.IsHandleCreated) Theme.SendMessage(txtQuery.Box.Handle, 0x1501, (IntPtr)1, cue);
            if (!booksSearched)
                booksEmpty.Text = m == 0 ? "Rezultatele apar aici.\nScrie un titlu, un autor sau un ISBN și apasă Enter."
                                : m == 1 ? "Scrie o temă (ex.: „etica virtuții”) și apasă Enter.\nAplicația o traduce în limbile bifate, caută în cataloage și verifică ce cărți au fișiere."
                                : "Scrie titlul (și, opțional, autorul) unei cărți pe care n-ai găsit-o altundeva.\nAplicația caută în toate bibliotecile, apoi pe internet, în limbile bifate,\nși arată doar fișierele verificate (PDF, EPUB, DjVu, MOBI, FB2, TXT).";
            if (lvBooks != null)
            {
                ShowResults();
                if (!lvBooks.Visible && CurTab.Empty != null) booksEmpty.Text = CurTab.Empty;
            }
        }

        static readonly Dictionary<DarkCombo, int> comboMinWidth = new Dictionary<DarkCombo, int>();

        static DarkCombo Combo(IEnumerable<string> items, int width)
        {
            var c = new DarkCombo { Width = S(width), Margin = new Padding(0, 0, S(16), 0) };
            c.Items.AddRange(items.Cast<object>().ToArray());
            c.SelectedIndex = 0;
            comboMinWidth[c] = width;
            FitCombo(c);
            return c;
        }

        /// <summary>Lățimea listei: destul pentru textul ales (cu fontul temei curente), fără să depășească 240 px.</summary>
        static void FitCombo(DarkCombo c)
        {
            int min;
            if (!comboMinWidth.TryGetValue(c, out min)) return;
            int text = c.Items.Count == 0 ? 0 : c.Items.Cast<object>().Max(o => TextRenderer.MeasureText(Convert.ToString(o), c.Font).Width);
            c.Width = Math.Max(S(min), Math.Min(S(240), text + S(40)));
            c.DropDownWidth = Math.Max(c.Width, Math.Min(S(420), text + S(30)));
        }

        static Color SourceColor(string source)
        {
            switch (source)
            {
                case "Sci-Hub": return Theme.Accent2;
                case "MotW": case "Memory of the World": return Theme.Success;
                case "Randombook": return Theme.Warning;
                case "Anna's Archive": return Theme.Ink(0xFB7185);
                case "archive.org": case "Internet Archive": return Theme.Ink(0x60A5FA);
                case "Gutenberg": case "Wikisource": return Theme.Ink(0x4ADE80);
                case "Open Library": case "Google Books": case "Crossref": return Theme.Ink(0xC084FC);
                case "Europeana": return Theme.Ink(0xFACC15);
                case "Web": return Theme.Ink(0xFB923C);
                case "Convertor": return Theme.Ink(0x2DD4BF);
                case "CORE": case "DOAJ": case "OpenAlex": return Theme.Success;
                default: return Theme.Accent;
            }
        }

        ContextMenuStrip DarkMenu(params object[][] items)
        {
            var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI, ShowImageMargin = false };
            menus.Add(m);
            FillMenu(m, items);
            return m;
        }

        /// <summary>Un element { text, acțiune } sau { text, object[][] } (submeniu); null = linie despărțitoare.</summary>
        void FillMenu(ToolStripDropDownMenu m, object[][] items)
        {
            foreach (var it in items)
            {
                if (it == null) { m.Items.Add(new ToolStripSeparator()); continue; }
                var mi = new ToolStripMenuItem((string)it[0]) { ForeColor = Theme.Text, Padding = new Padding(S(4), S(3), S(4), S(3)) };
                var action = it[1] as Action;
                if (action != null) mi.Click += (s, e) => action();
                else
                {
                    var sub = new ToolStripDropDownMenu { Renderer = m.Renderer, BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI, ShowImageMargin = false };
                    menus.Add(sub);
                    FillMenu(sub, (object[][])it[1]);
                    mi.DropDown = sub;
                }
                m.Items.Add(mi);
            }
        }

        static Color FormatColor(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case "pdf": return Theme.Ink(0xFB7185);
                case "epub": return Theme.Success;
                case "mobi": case "azw3": case "azw": return Theme.Warning;
                case "djvu": return Theme.Accent2;
                case "fb2": return Theme.Ink(0x60A5FA);
                default: return Theme.Accent;
            }
        }

        void BuildDetailCard(Card detail)
        {
            detailEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter,
                Text = "Selectează o carte din listă\npentru detalii și descărcare.\n\nPoți selecta mai multe cu Ctrl sau Shift."
            };
            var emptyIcon = new Label { Dock = DockStyle.Top, Height = S(120), Font = Theme.IconsHuge, ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f), Text = GBook, TextAlign = ContentAlignment.BottomCenter, BackColor = Theme.Surface };
            themeHooks.Add(() => emptyIcon.ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f));
            var emptyWrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            var emptyTop = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            emptyTop.Controls.Add(CloseX("Ascunde panoul de detalii", () => bookPane.Hide()));
            Stack(emptyWrap, emptyTop, emptyIcon, detailEmpty);

            detailBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
            var tag = Caption("Detalii carte");
            var tagP = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            tagP.Controls.Add(CloseX("Ascunde detaliile (sau clic din nou pe carte)", () => bookPane.Hide()));
            tagP.Controls.Add(tag);
            dTitle = Wrapped("", Theme.Title, Theme.Text);
            dAuthors = Wrapped("", Theme.UI, Theme.Accent);
            dMetaRows = new Panel { Dock = DockStyle.Top, Height = S(5 * 30 + 8), BackColor = Theme.Surface, Padding = new Padding(0, S(8), 0, 0) };
            dPublisher = MetaRow("Editură");
            dSize = MetaRow("Mărime");
            dFormat = MetaRow("Format");
            dLang = MetaRow("Limbă");
            dYear = MetaRow("An");
            dMd5 = Wrapped("", Theme.Mono, Theme.Muted);

            dDownload = new NeonButton("Descarcă", GDownload, ButtonKind.Primary) { Dock = DockStyle.Top, Height = S(42) };
            dDownload.Click += (s, e) => DownloadSelectedBooks();
            dLinks = new NeonButton("Arată linkurile", GLink, ButtonKind.Secondary) { Dock = DockStyle.Top };
            dLinks.Click += (s, e) =>
            {
                var sel = SelectedBooks();
                if (sel.Count == 1 && sel[0].Variants != null) ShowVariants(sel[0]); else ShowLinks();
            };
            dOpen = new NeonButton("Deschide în browser", GOpen, ButtonKind.Secondary) { Dock = DockStyle.Top };
            dOpen.Click += (s, e) => OpenBookPage(true);
            dCopy = new NeonButton("Copiază MD5", GCopy, ButtonKind.Ghost) { Dock = DockStyle.Top };
            dCopy.Click += (s, e) => { CopyBook(b => b.Id); SetStatus("MD5 copiat în clipboard."); };
            var buttons = new Panel { Dock = DockStyle.Bottom, Height = S(42 + 8 + 36 + 8 + 36 + 4 + 36), BackColor = Theme.Surface };
            Stack(buttons, dDownload, Gap(DockStyle.Top, 8), dLinks, Gap(DockStyle.Top, 8), dOpen, Gap(DockStyle.Top, 4), dCopy);

            Stack(detailBody, tagP, dTitle, Gap(DockStyle.Top, 4), dAuthors, dMetaRows, Gap(DockStyle.Top, 6), dMd5, buttons);
            Stack(detail, detailBody, emptyWrap);
            detail.Resize += (s, e) => LayoutDetail();
        }

        Label MetaRow(string key)
        {
            var row = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Surface };
            var k = Caption(key);
            k.Location = new Point(0, S(8));
            var v = new Label { AutoSize = false, Location = new Point(S(84), S(4)), Height = S(22), Font = Theme.UI, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, AutoEllipsis = true, UseMnemonic = false };
            v.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            row.Controls.Add(k);
            row.Controls.Add(v);
            row.Resize += (s, e) => v.Width = Math.Max(10, row.Width - S(84));
            row.Paint += (s, e) => { using (var p = new Pen(Theme.Mix(Theme.Border, Theme.Surface, 0.4f))) e.Graphics.DrawLine(p, 0, row.Height - 1, row.Width, row.Height - 1); };
            dMetaRows.Controls.Add(row);
            return v;
        }

        void LayoutDetail()
        {
            FitHeight(dTitle, 4);
            FitHeight(dAuthors, 2);
            FitHeight(dMd5, 4);
        }

        async void DoSearch()
        {
            if (txtQuery.Text.Trim().Length > 0) booksSearched = true;
            if (bookMode == 1) { await DoTopicSearch(txtQuery.Text.Trim()); return; }
            if (bookMode == 2) { DoDeepSearch(); return; }
            CurTab.Back = null;
            await DoSearchAsync(txtQuery.Text.Trim(), true);
        }

        /// <summary>Căutarea precisă în sursele alese (BookSearch.SearchAll), cu limbile Wikisource din Setări.</summary>
        Task<SearchRun> SearchAllSources(string q, string columns, string topics, int count, ICollection<string> srcs, CancellationToken ct,
                                         Action<SearchRun, List<string>> onProgress)
        {
            var langs = (settings.TopicLangs ?? "ro,en").Split(',').ToList();
            // fără ConfigureAwait(false) în BookSearch: onProgress rulează pe firul interfeței, în ordine
            return BookSearch.SearchAll(q, columns, topics, count, srcs, langs, ct, onProgress);
        }

        static async Task<T> Capped<T>(Task<T> task, int seconds, CancellationToken ct)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds), ct)) == task) return await task;
            ct.ThrowIfCancellationRequested();
            var ignore = task.ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new TimeoutException("nu a răspuns în " + seconds + " s");
        }

        /// <summary>Afișează rezultatele parțiale fără să piardă cartea selectată de utilizator.</summary>
        void ShowPartial(BookTab tab, string q, SearchRun run, List<string> waiting)
        {
            if (run.Books.Count == 0)
            {
                TabLabel(tab, "Se caută „" + q + "”  ·  se așteaptă " + string.Join(", ", waiting) + "…");
                return;
            }
            TabBooks(tab, Relevance.Group(run.Books));
            TabLabel(tab, (run.Books.Count > 0 ? run.Books.Count + " rezultate până acum pentru „" + q + "”" : "Se caută „" + q + "”") +
                              "  ·  se așteaptă " + string.Join(", ", waiting) + "…");
        }

        /// <param name="allowCorrection">Dacă nu e niciun rezultat, caută o variantă corectată („Liebniz” → „Leibniz”).</param>
        async Task DoSearchAsync(string q, bool allowCorrection)
        {
            if (q.Length == 0) { Nudge(txtQuery, "Scrie ce cauți: titlul, autorul sau ISBN-ul."); return; }
            if (searchCts != null) searchCts.Cancel();
            var cts = new CancellationTokenSource();
            searchCts = cts;
            var ct = cts.Token;

            string columns = LibGen.Columns[cmbColumn.SelectedIndex][1];
            string topics = LibGen.AllTopics;   // căutare generală în toate colecțiile LibGen
            int count = new[] { 25, 50, 100 }[cmbCount.SelectedIndex];
            if (cmbLang.SelectedIndex > 0) count = 100;   // filtrul de limbă elimină o parte din rezultate
            var srcs = ddSources.CheckedKeys;

            var tab = CurTab;
            if (lvBooks != null) lvBooks.ResetUserWidths();
            BooksBusy(cts, "Caut „" + q + "”");
            TabLink(tab, null, null);
            TabLabel(tab, "Se caută „" + q + "” …");
            if (!lvBooks.Visible) TabEmpty(tab, "Se caută în " + srcs.Count + (srcs.Count == 1 ? " sursă…" : " surse…"));
            SetStatus("Caut „" + q + "”…");
            var sw = Stopwatch.StartNew();
            try
            {
                var run = await SearchAllSources(q, columns, topics, count, srcs, ct, (part, waiting) => ShowPartial(tab, q, part, waiting));
                string shown = q, suggestion = null;
                if (run.Books.Count == 0 && allowCorrection)
                {
                    // niciun rezultat: poate termenul e scris greșit
                    TabLabel(tab, "Niciun rezultat pentru „" + q + "”; caut o variantă corectată…");
                    suggestion = await Spelling.SuggestAsync(q, ct);
                    if (suggestion != null)
                    {
                        SetStatus("Caut „" + suggestion + "”…");
                        var sugg = suggestion;
                        var second = await SearchAllSources(suggestion, columns, topics, count, srcs, ct, (part, waiting) => ShowPartial(tab, sugg, part, waiting));
                        if (second.Books.Count > 0) { run = second; shown = suggestion; }
                    }
                }
                if (ct.IsCancellationRequested) return;

                var rows = Relevance.Group(run.Books);   // aceeași carte din mai multe surse: un rând cu variante
                TabBooks(tab, rows);
                UpdateNetworkDots();
                string info = rows.Count + (rows.Count == 1 ? " carte" : " cărți") + (rows.Count != run.Books.Count ? " (" + run.Books.Count + " rezultate)" : "") + (shown != q ? " pentru „" + shown + "”" : "") + "  ·  " + string.Join(", ", run.Parts) +
                              (run.Mirror != null ? "  ·  " + run.Mirror : "") + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                TabLabel(tab, run.Books.Count == 0 ? "Niciun rezultat pentru „" + q + "”" : info);
                // am căutat varianta corectată: utilizatorul poate reveni la ce a scris
                if (shown != q) TabLink(tab, "Ai scris „" + q + "”: caută exact așa", q);
                else if (suggestion != null) TabLink(tab, "Ai vrut să scrii „" + suggestion + "”?", suggestion);
                SetStatus((run.Books.Count == 0 ? "Niciun rezultat." : "Căutare terminată: " + info) + (run.Errors.Count > 0 ? "   (" + string.Join("; ", run.Errors) + ")" : ""));
                if (tab == CurTab && lvBooks.Items.Count > 0 && lvBooks.SelectedItems.Count == 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                TabLabel(tab, "Căutarea a eșuat");
                SetStatus("Căutarea a eșuat.");
                MessageBox.Show(this, ex.Message + "\n\nVerifică conexiunea sau apasă „Actualizează” în pagina Oglinzi.", "Căutare eșuată",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { tab.Empty = null; BooksIdle(cts); }
        }

        void ShowResults()
        {
            string ext = cmbExt.SelectedIndex <= 0 || bookMode != 0 ? null : (string)cmbExt.SelectedItem;
            lvBooks.BeginUpdate();
            lvBooks.Items.Clear();
            int lang = bookMode != 0 ? 0 : cmbLang.SelectedIndex;
            for (int ri = 0; ri < lastResults.Count; ri++)
            {
                var b0 = lastResults[ri];
                // un rând poate avea mai multe variante (aceeași carte din mai multe surse): filtrele aleg varianta potrivită
                Func<Book, bool> ok = v => (ext == null || string.Equals(v.FileType, ext, StringComparison.OrdinalIgnoreCase)) &&
                                           Languages.Matches(string.IsNullOrEmpty(v.Language) ? TopicFilter.Guess(v.Title) ?? "" : v.Language, lang);
                var b = ok(b0) ? b0 : b0.Variants == null ? null : b0.Variants.FirstOrDefault(ok);
                if (b == null) continue;
                if (b != b0) { b.Variants = b0.Variants; b0.Variants = null; lastResults[ri] = b; }   // varianta potrivită devine rândul afișat
                var srcs = Relevance.SourcesOf(b).Select(ShortSource).ToList();
                var fmts = Relevance.FormatsOf(b);
                var it = new ListViewItem(new[]
                {
                    b.Title, b.AuthorsText, b.Year.HasValue ? b.Year.Value.ToString() : "", Languages.DisplayFor(b.Language, b.Title, false),
                    b.FileSize, fmts.Count > 1 ? string.Join(", ", fmts) : b.FileType, AccessText(b), string.Join(", ", srcs)
                });
                it.Tag = b;
                lvBooks.Items.Add(it);
            }
            lvBooks.EndUpdate();
            lvBooks.Visible = lvBooks.Items.Count > 0;
            booksEmpty.Visible = !lvBooks.Visible;
            if (!lvBooks.Visible && booksSearched)
                booksEmpty.Text = lastResults.Count == 0 ? "Niciun rezultat.\nÎncearcă alt termen sau alt câmp (ex. Oriunde)."
                                : "Niciun rezultat în formatul sau limba aleasă.\nAlege „Orice format” / „Orice limbă”.";
            lvBooks.FitColumn();
            UpdateBookInfo();
        }

        int sortColumn = -1;
        bool sortAsc = true;
        void SortBooks(int col)
        {
            sortAsc = col == sortColumn ? !sortAsc : true;
            sortColumn = col;
            Func<Book, IComparable> key;
            switch (col)
            {
                case 1: key = b => b.AuthorsText; break;
                case 2: key = b => b.Year ?? 0; break;
                case 3: key = b => Languages.DisplayFor(b.Language, b.Title, false); break;
                case 4: key = b => ParseSize(b.FileSize); break;
                case 5: key = b => b.FileType; break;
                case 6: key = b => AccessText(b); break;
                case 7: key = b => b.Source; break;
                default: key = b => b.Title; break;
            }
            lastResults = (sortAsc ? lastResults.OrderBy(key) : lastResults.OrderByDescending(key)).ToList();
            ShowResults();
        }

        static double ParseSize(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"([\d.,]+)\s*(B|KB|kB|MB|GB)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            double v;
            double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v);
            switch (m.Groups[2].Value.ToUpperInvariant()) { case "GB": return v * 1e9; case "MB": return v * 1e6; case "KB": return v * 1e3; default: return v; }
        }

        List<Book> SelectedBooks()
        {
            return lvBooks.SelectedItems.Cast<ListViewItem>().Select(i => (Book)i.Tag).ToList();
        }

        void UpdateBookInfo()
        {
            var sel = SelectedBooks();
            detailBody.Visible = sel.Count > 0;
            detailEmpty.Parent.Visible = sel.Count == 0;
            if (sel.Count == 0) return;

            if (sel.Count == 1)
            {
                var b = sel[0];
                dTitle.Text = b.Title;
                dAuthors.Text = b.Authors.Count > 0 ? b.AuthorsText : "Autor necunoscut";
                dYear.Text = b.Year.HasValue ? b.Year.Value.ToString() : "—";
                string dl = Languages.DisplayFor(b.Language, b.Title, true);
                dLang.Text = dl.Length > 0 ? dl : "—";
                dFormat.Text = string.IsNullOrEmpty(b.FileType) ? "—" : b.FileType.ToUpperInvariant();
                dFormat.ForeColor = FormatColor(b.FileType);
                dSize.Text = string.IsNullOrEmpty(b.FileSize) ? "—" : b.FileSize;
                dPublisher.Text = string.IsNullOrEmpty(b.Publisher) ? "—" : b.Publisher;
                bool file = b.Access == BookAccess.File;
                dMd5.Text = (b.HasMd5 ? "MD5  " + b.Id : "Sursă: " + (b.Source == "Web" ? b.Mirror : b.Source)) +
                            (b.Note.Length > 0 ? "\n" + b.Note : "") +
                            (!file ? "\nDisponibilitate: " + AccessText(b) : "") +
                            (b.StrictWeb ? "\nFișier de pe un site necunoscut: se acceptă doar dacă e o carte și e scanat cu " + FileSafety.ScanPhrase + "." : "") +
                            (b.Variants != null ? "\n\nSurse (" + b.Variants.Count + "):\n" + string.Join("\n", b.Variants.Select(v => "• " + Relevance.VariantText(v))) : "");
                dMetaRows.Visible = true;
                dDownload.Text = file ? "Descarcă" : b.Access == BookAccess.Page ? "Deschide pagina" : b.Files != null && b.Files.Count > 0 ? "Arată fișierele (" + b.Files.Count + ")" : "Caută fișierele";
                dLinks.Text = b.Variants != null ? "Alege sursa (" + b.Variants.Count + ")" : "Arată linkurile";
                dLinks.Enabled = file || b.Variants != null;
                dOpen.Enabled = dCopy.Enabled = true;
            }
            else
            {
                dTitle.Text = sel.Count + " cărți selectate";
                dAuthors.Text = string.Join(", ", sel.Select(b => b.FileType).Where(x => !string.IsNullOrEmpty(x)).Distinct().Select(x => x.ToUpperInvariant()));
                dMd5.Text = "Toate vor fi puse în coada de descărcare.";
                dMetaRows.Visible = false;
                dDownload.Text = "Descarcă toate (" + sel.Count + ")";
                dLinks.Text = "Arată linkurile";
                dLinks.Enabled = false;
                dOpen.Enabled = dCopy.Enabled = true;
            }
            LayoutDetail();
        }

        void CopyBook(Func<Book, string> f)
        {
            var sel = SelectedBooks();
            if (sel.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, sel.Select(f)));
        }

        static string ShortSource(string source)
        {
            return source == "Memory of the World" ? "MotW" : source == Sources.ArchiveSource ? "archive.org" : source ?? "";
        }

        static string TaskError(Task t)
        {
            if (t.IsCanceled) return "anulat";
            if (t.Exception != null) return t.Exception.GetBaseException().Message;
            return "?";
        }

        static string BookPage(Book b, bool downloadPage)
        {
            if (b.Source == "Web" || b.Access != BookAccess.File || b.Source == "Gutenberg" || b.Source == "Wikisource" || b.Source == "Google Books" || b.Source == "Europeana")
                return downloadPage && b.Access == BookAccess.File && b.DirectUrls.Count > 0 && b.Source != "Web" ? b.DirectUrls[0] : (b.InfoUrl ?? (b.DirectUrls.Count > 0 ? b.DirectUrls[0] : null));
            if (b.Source == "LibGen" || (b.HasMd5 && b.Source != "Anna's Archive" && b.Source != "Randombook"))
            {
                string mirror = b.Source == "LibGen" && b.Mirror != null ? b.Mirror : Mirrors.OrderedLibGen().First();
                return "https://" + mirror + (downloadPage ? "/ads.php?md5=" : "/file.php?md5=") + b.Id;
            }
            if (b.Source == "Anna's Archive") return "https://" + (b.Mirror ?? Mirrors.OrderedAnna().First()) + "/md5/" + b.Id;
            if (b.Source == "Randombook") return "https://" + (b.Mirror ?? Mirrors.OrderedRandombook().First()) + "/book/" + b.Id;
            if (b.Source == Sources.ArchiveSource && b.Id.StartsWith("ia:")) return "https://archive.org/details/" + b.Id.Substring(3);
            if (b.DirectUrls.Count > 0 && downloadPage) return b.DirectUrls[0];
            var p = Sources.BrowserPagesFor(b);
            return p.Count > 0 ? p[0] : null;
        }

        void OpenBookPage(bool downloadPage)
        {
            foreach (var b in SelectedBooks().Take(5))
            {
                string url = BookPage(b, downloadPage);
                if (url != null) { BrowserWatch.TrackBook(b, url); OpenUrl(url); }
            }
        }

        /// <summary>O sursă de descărcare pentru un fișier: linkurile se adună de la toate serviciile în momentul descărcării.</summary>
        static DownloadSource MakeSource(Book b, bool alternative)
        {
            return new DownloadSource
            {
                Label = ShortSource(b.Source) + " · " + (b.FileType ?? "").ToUpperInvariant() + (b.HasMd5 ? " · " + b.Id.Substring(0, 8) : ""),
                Md5 = b.HasMd5 ? b.Id.ToLowerInvariant() : null,
                FileName = b.SuggestedFileName(),
                IsAlternative = alternative,
                SizeHint = DownloadItem.ParseSize(b.FileSize),
                Resolve = async (it, ct) =>
                {
                    var links = await Sources.ResolveAll(b, ct).ConfigureAwait(false);
                    if (!alternative && links.BrowserPages.Count > 0) it.BrowserFallback = links.BrowserPages[0];
                    foreach (var n in links.Notes) it.Log(n);
                    return links.Urls;
                }
            };
        }

        void DownloadSelectedBooks() { DownloadBooks(SelectedBooks(), lastResults); }

        /// <summary>Descarcă fișierele cărților; results = lista din care vin (rezervele: aceeași carte din alte surse).</summary>
        void DownloadBooks(List<Book> all, List<Book> results)
        {
            if (all.Count == 0) return;
            var sel = all.Where(b => b.Access == BookAccess.File).ToList();
            if (sel.Count == 0) { ShowPage(pageBooks, navBooks); ActOnCatalogBook(all[0]); return; }
            // rezervele: aceeași carte din alte surse (variantele rândurilor și celelalte rezultate)
            var pool = results.SelectMany(b => b.Variants ?? new List<Book> { b }).Where(b => b.Access == BookAccess.File).Distinct().ToList();
            foreach (var b in sel)
            {
                var book = b;
                var item = new DownloadItem
                {
                    Name = book.SuggestedFileName(),
                    Source = ShortSource(book.Source),
                    Folder = settings.DownloadFolder,
                    ExpectedMd5 = book.HasMd5 ? book.Id.ToLowerInvariant() : null,
                    BrowserFallback = BookPage(book, true),
                    StrictBook = book.StrictWeb,
                    IsBook = true,
                    Meta = new LibraryEntry
                    {
                        IsArticle = false,
                        Title = book.Title ?? "",
                        Authors = (book.Authors ?? new List<string>()).ToList(),
                        Year = book.Year,
                        Venue = book.Publisher ?? "",
                        Language = book.Language ?? "",
                        Isbn = book.Isbn ?? "",
                        Md5 = book.HasMd5 ? book.Id.ToLowerInvariant() : "",
                        Origin = "app",
                        Source = ShortSource(book.Source),
                        BrowserUrl = BookPage(book, true) ?? "",
                    },
                };
                item.Sources.Add(MakeSource(book, false));
                // dacă fișierul cerut nu se poate lua de nicăieri, aplicația încearcă alte fișiere ale aceleiași cărți
                if (!book.StrictWeb) foreach (var alt in Sources.Equivalents(book, pool).Where(x => !x.StrictWeb)) item.Sources.Add(MakeSource(alt, true));
                AddDownload(item);
            }
            ShowToast(GDownload, Theme.Accent, sel.Count == 1 ? "Descărcare pornită" : sel.Count + " descărcări pornite",
                sel.Count == 1 ? sel[0].Title : "Urmărește progresul în pagina Descărcări.", null);
            SetStatus(sel.Count == 1 ? "Descărcare pornită: " + sel[0].Title : sel.Count + " descărcări pornite.");
        }

        async void ShowLinks()
        {
            var sel = SelectedBooks();
            if (sel.Count == 0) return;
            var b = sel[0];
            SetStatus("Caut linkurile pentru „" + b.Title + "”…");
            var job = BeginJob("Caut linkurile pentru „" + b.Title + "”", navBooks, dLinks);
            try
            {
                var links = await Sources.ResolveAll(b, CancellationToken.None);
                var ordered = ProviderStats.Order(links.Urls);
                var lines = new List<string>();
                lines.Add(b.Title + " — " + b.AuthorsText);
                lines.Add((b.HasMd5 ? "MD5: " : "ID: ") + b.Id + "   ·   sursă: " + b.Source);
                lines.Add("");
                lines.Add("Linkuri directe (" + ordered.Count + "), în ordinea în care le-ar încerca aplicația (viteze învățate):");
                foreach (var u in ordered)
                {
                    string host = ProviderStats.ResolveHost(Http.HostOf(u));
                    lines.Add("  [" + ProviderStats.FormatSpeed(ProviderStats.ExpectedSpeed(host)) + "]  " + u);
                }
                if (ordered.Count == 0) lines.Add("  (niciunul acum — vezi paginile de mai jos)");
                lines.Add("");
                lines.Add("Pagini pentru descărcare manuală din browser:");
                foreach (var p in links.BrowserPages.Distinct()) lines.Add("  " + p);
                if (links.Notes.Count > 0) { lines.Add(""); lines.Add("Surse interogate:"); foreach (var n in links.Notes) lines.Add("  " + n); }
                ShowTextDialog("Linkuri de descărcare", string.Join(Environment.NewLine, lines));
                SetStatus(ordered.Count + (ordered.Count == 1 ? " link direct găsit" : " linkuri directe găsite") + " pentru „" + b.Title + "”.", ordered.Count > 0 ? Tone.Success : Tone.Warning);
            }
            catch (Exception ex)
            {
                SetStatus("Nu am găsit linkuri: " + Http.Inner(ex).Message, Tone.Error);
                MessageBox.Show(this, ex.Message, "Linkuri", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { EndJob(job); }
        }

        void ShowTextDialog(string title, string text)
        {
            using (var f = new Form { Text = title, Size = new Size(S(820), S(460)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, ShowIcon = false, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(16)) })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);
                var tb = new InputBox(null, true) { Dock = DockStyle.Fill };
                tb.Box.ReadOnly = true;
                tb.Box.WordWrap = false;
                tb.Box.ScrollBars = ScrollBars.Both;
                tb.Box.Font = Theme.Mono;
                tb.Text = text;
                var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(52), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, S(14), 0, 0), BackColor = Theme.Bg };
                var close = new NeonButton("Închide", null, ButtonKind.Secondary) { Margin = new Padding(0) };
                close.Click += (s, e) => f.Close();
                var copy = new NeonButton("Copiază tot", GCopy, ButtonKind.Primary);
                copy.Click += (s, e) => Clipboard.SetText(text);
                panel.Controls.Add(close);
                panel.Controls.Add(copy);
                Stack(f, panel, tb);
                f.CancelButton = close;
                f.ShowDialog(this);
            }
        }

        // ================================================================ teme
        bool syncingTheme;

        void CycleTheme()
        {
            int i = Array.IndexOf(Theme.Palettes, Theme.Current);
            ApplyTheme(Theme.Palettes[(i + 1) % Theme.Palettes.Length].Key);
        }

        /// <summary>
        /// Schimbă tema din mers: fiecare culoare și font al temei vechi e înlocuit cu cel din aceeași poziție a temei noi,
        /// în tot arborele de controale; ce se desenează manual citește oricum culorile curente.
        /// </summary>
        Bitmap brandLogo;
        Icon windowIcon;

        /// <summary>
        /// Iconița ferestrei (și a barei de activități) e mereu cea închisă la culoare, aceeași ca pe desktop;
        /// sigla din meniul lateral ia culorile temei curente.
        /// </summary>
        void ApplyThemeIcon()
        {
            try
            {
                if (windowIcon == null) Icon = windowIcon = AppIcon.MakeIcon(AppIcon.Dark());
                if (brandLogo != null) { brandLogo.Dispose(); brandLogo = null; }
            }
            catch { try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } }
        }

        void ApplyTheme(string key)
        {
            var next = Theme.Find(key);
            if (next == Theme.Current) return;
            var oldColors = Theme.ColorSlots();
            var oldFonts = Theme.FontSlots();
            Theme.Apply(next.Key, true);
            var newColors = Theme.ColorSlots();
            var newFonts = Theme.FontSlots();
            var cmap = new Dictionary<int, Color>();
            for (int i = 0; i < oldColors.Length; i++)
                if (!cmap.ContainsKey(oldColors[i].ToArgb())) cmap[oldColors[i].ToArgb()] = newColors[i];

            SuspendLayout();
            Retheme(this, cmap, oldFonts, newFonts);
            foreach (var m in menus)
            {
                m.BackColor = MapColor(m.BackColor, cmap);
                m.ForeColor = MapColor(m.ForeColor, cmap);
                m.Font = MapFont(m.Font, oldFonts, newFonts);
                foreach (ToolStripItem it in m.Items) { it.ForeColor = MapColor(it.ForeColor, cmap); it.Font = MapFont(it.Font, oldFonts, newFonts); }
            }
            foreach (var h in themeHooks) { try { h(); } catch { } }
            btnTheme.Text = "Temă: " + Theme.Current.Name;
            FillThemeCombo();
            ApplyThemeIcon();
            ResumeLayout(true);
            foreach (var lv in new[] { lvBooks, lvStores, lvArticles, lvBiblio, bdEditions, lvDownloads, lvMirrors, lvProviders }) if (lv != null) lv.FitColumn();
            Theme.DarkTitleBar(this);
            Invalidate(true);
            settings.Theme = Theme.Current.Key;
            settings.Save();
            SetStatus("Temă: " + Theme.Current.Name + " — " + Theme.Current.Description + ".");
        }

        static Color MapColor(Color c, Dictionary<int, Color> map)
        {
            Color n;
            return map.TryGetValue(c.ToArgb(), out n) ? n : c;
        }

        static Font MapFont(Font f, Font[] olds, Font[] news)
        {
            if (f == null) return f;
            for (int i = 0; i < olds.Length; i++) if (ReferenceEquals(f, olds[i])) return news[i];
            for (int i = 0; i < olds.Length; i++) if (f.Equals(olds[i])) return news[i];
            return f;
        }

        static void Retheme(Control c, Dictionary<int, Color> cm, Font[] oldFonts, Font[] newFonts)
        {
            var bc = MapColor(c.BackColor, cm);
            if (bc != c.BackColor) { try { c.BackColor = bc; } catch { } }
            var fc = MapColor(c.ForeColor, cm);
            if (fc != c.ForeColor) c.ForeColor = fc;
            var f = MapFont(c.Font, oldFonts, newFonts);
            if (!ReferenceEquals(f, c.Font)) c.Font = f;

            var card = c as Card;
            if (card != null) { card.Fill = MapColor(card.Fill, cm); card.Edge = MapColor(card.Edge, cm); }
            var dot = c as StatusDot;
            if (dot != null) dot.DotColor = MapColor(dot.DotColor, cm);
            var link = c as LinkLabel;
            if (link != null)
            {
                link.LinkColor = MapColor(link.LinkColor, cm);
                link.ActiveLinkColor = MapColor(link.ActiveLinkColor, cm);
                link.VisitedLinkColor = MapColor(link.VisitedLinkColor, cm);
            }
            var lv = c as ListView;
            if (lv != null)
                foreach (ListViewItem it in lv.Items) it.ForeColor = MapColor(it.ForeColor, cm);
            var btn = c as NeonButton;
            if (btn != null && (btn.Dock == DockStyle.None || btn.Dock == DockStyle.Left || btn.Dock == DockStyle.Right)) btn.Fit();
            var tg = c as ToggleSwitch;
            if (tg != null && tg.Dock == DockStyle.None) tg.Fit();
            var dc = c as DarkCombo;
            if (dc != null) FitCombo(dc);

            foreach (Control ch in c.Controls) Retheme(ch, cm, oldFonts, newFonts);
            c.Invalidate();
        }

        // ================================================================ pagina Articole (după DOI; restul în MainForm.Articles.cs)
        List<string> SciIds()
        {
            return txtDois.Box.Lines.Select(SciHub.NormalizeId).Where(s => s.Length > 0).Distinct().ToList();
        }

        void SciLog(string line)
        {
            txtSciLog.Box.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "]  " + line + Environment.NewLine);
        }

        /// <summary>
        /// După DOI: Sci-Hub nu are cărțile noi și nici lucrările de după 2021. Atunci lucrarea se caută după titlu și autor
        /// în LibGen, Randombook și Anna's Archive, iar linkurile fișierului găsit se adaugă la descărcare.
        /// </summary>
        static async Task<List<string>> LibraryFiles(DownloadItem it, string title, IList<string> authors, CancellationToken ct)
        {
            var urls = new List<string>();
            if (string.IsNullOrWhiteSpace(title)) return urls;
            it.Detail = "Sci-Hub nu are lucrarea: o caut în LibGen, Randombook și Anna's Archive…"; it.Notify();
            List<Book> books;
            try { books = await Sources.FindByTitle(title, authors, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { it.Log("Biblioteci: " + Http.Inner(ex).Message); return urls; }
            if (books.Count == 0) { it.Log("Biblioteci: lucrarea nu e nici în LibGen, Randombook sau Anna's Archive."); return urls; }
            var pick = books.Where(b => string.Equals(b.FileType, "pdf", StringComparison.OrdinalIgnoreCase)).ToList();
            if (pick.Count == 0)
            {
                // doar EPUB / DJVU: se descarcă așa, cu extensia potrivită
                pick = books.Where(b => !string.IsNullOrEmpty(b.FileType)).Take(1).ToList();
                if (pick.Count == 0) return urls;
                it.ExpectPdf = false;
                it.Name = System.IO.Path.ChangeExtension(it.Name, pick[0].FileType.ToLowerInvariant());
            }
            it.Log("Biblioteci: găsită „" + pick[0].Title + "” (" + pick[0].Source + ", " + pick[0].FileType + ")");
            foreach (var b in pick.Take(3))
            {
                var links = await Sources.ResolveAll(b, ct).ConfigureAwait(false);
                foreach (var n in links.Notes) it.Log(n);
                foreach (var u in links.Urls) if (!urls.Contains(u)) urls.Add(u);
                if (links.BrowserPages.Count > 0 && it.BrowserFallback == null) it.BrowserFallback = links.BrowserPages[0];
            }
            if (urls.Count > 0) { it.Source = ShortSource(pick[0].Source); it.Notify(); }
            return urls;
        }

        void SciDownload()
        {
            var ids = SciIds();
            if (ids.Count == 0) { Nudge(txtDois, "Scrie unul sau mai multe DOI-uri (câte unul pe rând)."); return; }
            foreach (var id0 in ids)
            {
                string id = id0;
                var item = new DownloadItem
                {
                    Name = SciHub.FileNameFor(id, null),
                    Source = "Sci-Hub",
                    Folder = settings.DownloadFolder,
                    ExpectPdf = true,
                    Meta = new LibraryEntry
                    {
                        IsArticle = true,
                        Title = id,
                        Doi = SciHub.IsDoi(id) ? id : "",
                        Origin = "app",
                        Source = "Sci-Hub",
                    },
                };
                item.GetCandidates = async (it, ct) =>
                {
                    it.Detail = "Caut metadatele (Crossref)…"; it.Notify();
                    var meta = await SciHub.GetMeta(id, ct).ConfigureAwait(false);
                    if (meta != null)
                    {
                        it.Name = SciHub.FileNameFor(id, meta);
                        if (it.Meta != null)
                        {
                            it.Meta.Title = meta.Title ?? it.Meta.Title;
                            it.Meta.Authors = (meta.Authors ?? new List<string>()).ToList();
                            it.Meta.Year = meta.Year;
                            it.Meta.Venue = meta.Journal ?? "";
                        }
                        BeginInvokeSafe(() => SciLog(id + "  →  " + meta.Describe()));
                    }
                    // întâi PDF-ul liber de pe pagina articolului (revistă, depozitul universității), apoi Sci-Hub
                    var urls = new List<string>();
                    string landing = SciHub.IsDoi(id) ? "https://doi.org/" + id : id.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? id : null;
                    if (landing != null)
                    {
                        it.Detail = "Caut PDF-ul liber pe pagina articolului…"; it.Notify();
                        try { urls.AddRange(await LandingPdf.Find(landing, ct).ConfigureAwait(false)); }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                        if (urls.Count > 0) { string host = Http.HostOf(urls[0]); BeginInvokeSafe(() => SciLog(id + ": PDF liber pe pagina articolului (" + host + ")")); }
                    }
                    it.Detail = "Caut PDF-ul pe Sci-Hub…"; it.Notify();
                    var res = await SciHub.Resolve(id, ct).ConfigureAwait(false);
                    it.BrowserFallback = res.BrowserFallback ?? res.PageUrl ?? landing;
                    if (res.PdfUrl != null) { urls.Add(res.PdfUrl); BeginInvokeSafe(() => SciLog(id + ": PDF găsit pe " + res.Mirror)); }
                    else
                    {
                        BeginInvokeSafe(() => SciLog(id + ": nu e pe Sci-Hub (" + string.Join(" | ", res.Attempts.Take(3)) + "); caut după titlu în biblioteci…"));
                        var lib = meta != null ? await LibraryFiles(it, meta.Title, meta.Authors, ct).ConfigureAwait(false) : new List<string>();
                        if (lib.Count > 0) BeginInvokeSafe(() => SciLog(id + ": găsită în biblioteci (" + it.Source + "), " + lib.Count + " linkuri"));
                        urls.AddRange(lib.Where(u => !urls.Contains(u)));
                    }
                    if (urls.Count == 0)
                    {
                        BeginInvokeSafe(() => SciLog(id + ": PDF negăsit. " + string.Join(" | ", res.Attempts)));
                        throw new Exception("lucrarea nu e liberă pe pagina ei, nu e pe Sci-Hub și nu am găsit-o în LibGen, Randombook sau Anna's Archive");
                    }
                    return urls;
                };
                AddDownload(item);
                SciLog(id + ": adăugat în Descărcări.");
            }
            ShowToast(GDownload, Theme.Accent, ids.Count + " articol(e) în coadă", "Urmărește progresul în pagina Descărcări.", null);
            SetStatus(ids.Count + " articol(e) în coada de descărcare.");
        }

        async void SciInfo()
        {
            var ids = SciIds();
            if (ids.Count == 0) { Nudge(txtDois, "Scrie unul sau mai multe DOI-uri (câte unul pe rând)."); return; }
            var job = BeginJob("Caut metadatele la Crossref", navArticles, btnSciInfo);
            try
            {
                foreach (var id in ids)
                {
                    if (!SciHub.IsDoi(id)) { SciLog(id + ": Crossref acceptă doar DOI."); continue; }
                    var meta = await SciHub.GetMeta(id, CancellationToken.None);
                    SciLog(id + ": " + (meta == null ? "nu am găsit metadate la Crossref." : meta.Describe()));
                }
            }
            finally { EndJob(job); }
        }

        void SciBrowser()
        {
            var ids = SciIds();
            if (ids.Count == 0) { Nudge(txtDois, "Scrie unul sau mai multe DOI-uri (câte unul pe rând)."); return; }
            string mirror = Mirrors.OrderedSciHub().First();
            foreach (var id in ids.Take(5))
            {
                string url = "https://" + mirror + "/" + id;
                BrowserWatch.TrackOpened(new OpenedWork { Title = id, Doi = SciHub.IsDoi(id) ? id : "", IsArticle = true, Source = "Sci-Hub", Url = url });
                OpenUrl(url);
            }
        }

        // ================================================================ pagina Descărcări (bibliotecă personală + coadă)
        Panel BuildDownloadsPage()
        {
            Panel header;
            var page = NewPage("Descărcări", "Biblioteca ta personală și coada de descărcare. Fișierele din aplicație, browser sau adăugate manual apar automat aici.", out header);

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            var bOpen = new NeonButton("Deschide fișierul", GFile, ButtonKind.Primary);
            bOpen.Click += (s, e) => OpenSelectedFile();
            var bFolder = new NeonButton("Deschide folderul", GFolder, ButtonKind.Secondary);
            bFolder.Click += (s, e) => OpenFolder();
            var bConvert = new NeonButton("Convertește", GConvert, ButtonKind.Secondary);
            bConvert.Click += (s, e) => ConvertSelected();
            var bManual = new NeonButton("Descarcă manual din browser", GOpen, ButtonKind.Secondary);
            bManual.Click += (s, e) => OpenSelectedManualBrowser();
            var bCancel = new NeonButton("Anulează", GCancel, ButtonKind.Danger);
            bCancel.Click += (s, e) => { foreach (var d in SelectedDownloads()) if (d.Cts != null) d.Cts.Cancel(); };
            var bLog = new NeonButton("Jurnal", GLog, ButtonKind.Secondary);
            bLog.Click += (s, e) => ShowDownloadLog();
            var bClear = new NeonButton("Curăță eșuate/anulate", GClear, ButtonKind.Ghost);
            bClear.Click += (s, e) =>
            {
                sessionQueue.RemoveAll(d => d.Finished && (d.State != DownloadState.Done || string.IsNullOrEmpty(d.LibraryEntryId)));
                RebuildLibraryList();
            };
            toolbar.Controls.AddRange(new Control[] { bOpen, bFolder, bConvert, bManual, bLog, bCancel, bClear });
            toolbar.WrapContents = true;
            toolbar.AutoSize = true;
            toolbar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            foreach (Control c in toolbar.Controls) c.Margin = new Padding(0, 0, S(8), S(6));

            var libBar = BuildLibraryBar();

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            lvDownloads = new DarkListView { FillColumn = 0 };
            lvDownloads.AddColumn("Lucrare / Fișier", 280, 180, 780, DarkListView.ColKind.Text);
            lvDownloads.AddColumn("Format", 64, 56, 86, DarkListView.ColKind.SmallPill, 68);
            lvDownloads.AddColumn("Tip", 44, 44, 44, DarkListView.ColKind.FixedIcon, 44);
            lvDownloads.AddColumn("Folder", 140, 88, 240, DarkListView.ColKind.Text, 140);
            lvDownloads.AddColumn("Adăugat", 108, 84, 145, DarkListView.ColKind.Text, 112);
            lvDownloads.AddColumn("Mărime", 82, 66, 105, DarkListView.ColKind.Text, 84);
            lvDownloads.AddColumn("Stare", 142, 112, 185, DarkListView.ColKind.Progress, 144);
            lvDownloads.CustomCell = DrawDownloadCell;
            lvDownloads.CustomRowBack = DownloadRowBack;
            lvDownloads.PostDrawSubItem = DrawDownloadGroupChrome;
            lvDownloads.DoubleClick += (s, e) => OpenSelectedFile();
            lvDownloads.ColumnClick += (s, e) => SortLibrary(e.Column);
            dlCellTip = new ToolTip { OwnerDraw = true, ShowAlways = true, UseFading = true, UseAnimation = true };
            dlCellTip.Popup += (s, e) => { e.ToolTipSize = MeasureDownloadTip(dlTipText ?? ""); };
            dlCellTip.Draw += (s, e) =>
            {
                var g = e.Graphics;
                using (var b = new SolidBrush(Theme.Surface2)) g.FillRectangle(b, e.Bounds);
                Color borderCol = dlTipIsError ? Color.FromArgb(165, Theme.Danger) : Theme.Border;
                using (var p = new Pen(borderCol)) g.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                int leftPad = S(9);
                if (dlTipIsError)
                {
                    using (var sb = new SolidBrush(Theme.Danger)) g.FillRectangle(sb, 1, 1, S(3), Math.Max(1, e.Bounds.Height - 2));
                    leftPad = S(13);
                }
                var tr = new Rectangle(leftPad, S(6), Math.Max(1, e.Bounds.Width - leftPad - S(9)), Math.Max(1, e.Bounds.Height - S(12)));
                TextRenderer.DrawText(g, e.ToolTipText ?? "", Theme.Small, tr, Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            };
            lvDownloads.MouseMove += (s, e) =>
            {
                var hit = lvDownloads.HitTest(e.Location);
                int col = (hit.Item != null && hit.SubItem != null) ? hit.Item.SubItems.IndexOf(hit.SubItem) : -1;
                bool isErr;
                string tip = GetDownloadCellToolTip(hit.Item, col, out isErr);
                if (hit.Item == dlTipItem && col == dlTipCol && string.Equals(tip, dlTipText, StringComparison.Ordinal))
                    return;
                HideDownloadCellTip();
                if (string.IsNullOrEmpty(tip) || hit.SubItem == null) return;
                dlTipItem = hit.Item;
                dlTipCol = col;
                dlTipText = tip;
                dlTipIsError = isErr;
                Size sz = MeasureDownloadTip(tip);
                var sb = hit.SubItem.Bounds;
                int tx = Math.Min(sb.Left, lvDownloads.ClientSize.Width - sz.Width - S(8));
                if (tx < S(8)) tx = S(8);
                int ty = sb.Bottom + S(4);
                if (ty + sz.Height > lvDownloads.ClientSize.Height - S(4))
                    ty = Math.Max(S(4), sb.Top - sz.Height - S(4));
                dlCellTip.Show(tip, lvDownloads, new Point(tx, ty), 15000);
            };
            lvDownloads.MouseLeave += (s, e) => HideDownloadCellTip();
            lvDownloads.MouseDown += (s, e) =>
            {
                HideDownloadCellTip();
                if (e.Button != MouseButtons.Left) return;
                var hit = lvDownloads.GetItemAt(e.X, e.Y);
                var hdr = hit != null ? hit.Tag as DlGroupHeader : null;
                if (hdr != null) BeginInvoke((Action)(() => ToggleDownloadGroup(hdr)));
            };
            // anteturile de grup nu se selectează (nu sunt fișiere)
            lvDownloads.ItemSelectionChanged += (s, e) =>
            {
                if (e.IsSelected && e.Item != null && e.Item.Tag is DlGroupHeader) e.Item.Selected = false;
            };
            lvDownloads.MouseWheel += (s, e) => HideDownloadCellTip();
            lvDownloads.ContextMenuStrip = DarkMenu(
                new object[] { "Deschide fișierul", (Action)OpenSelectedFile },
                new object[] { "Arată în folder", (Action)OpenFolder },
                SendMenu(),
                new object[] { "Convertește în alt format…", (Action)ConvertSelected },
                new object[] { "Detectează metadate (primele pagini + OCR)…", (Action)(() => OpenMetadataDetectDialog(true)) },
                new object[] { "Editează detalii (titlu, autor, tip, an…)", (Action)EditSelectedLibraryEntry },
                new object[] { "Exportă biblioteca în Excel (.xlsx)…", (Action)ExportLibraryToXlsx },
                new object[] { "Descarcă manual din browser", (Action)OpenSelectedManualBrowser },
                new object[] { "Jurnalul descărcării (linkuri încercate, viteze)", (Action)ShowDownloadLog },
                null,
                new object[] { "Restrânge toate grupurile", (Action)(() => SetAllDownloadGroups(true)) },
                new object[] { "Extinde toate grupurile", (Action)(() => SetAllDownloadGroups(false)) },
                null,
                new object[] { "Anulează", (Action)(() => { foreach (var d in SelectedDownloads()) if (d.Cts != null) d.Cts.Cancel(); }) },
                new object[] { "Șterge fișierul de pe disc…", (Action)DeleteSelectedLibraryFiles });
            downloadsEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter,
                Text = "Nicio lucrare încă.\nDescarcă o carte, deschide una în browser sau copiază un fișier în folderul de descărcări."
            };
            Stack(listCard, downloadsEmpty, lvDownloads);
            lvDownloads.Visible = false;

            // animația barelor fără procent (server care nu spune mărimea fișierului, conversie la început)
            var anim = new System.Windows.Forms.Timer { Interval = 40 };
            anim.Tick += (s, e) =>
            {
                if (!lvDownloads.Visible || !lvDownloads.IsHandleCreated || WindowState == FormWindowState.Minimized) return;
                foreach (ListViewItem it in lvDownloads.Items)
                {
                    var d = it.Tag as DownloadItem;
                    if (d != null && (d.Indeterminate || d.State == DownloadState.Resolving) && it.SubItems.Count > DlColState)
                        lvDownloads.Invalidate(it.SubItems[DlColState].Bounds);
                }
            };
            anim.Start();

            Stack(page, header, toolbar, Gap(DockStyle.Top, 8), libBar, Gap(DockStyle.Top, 12), listCard);
            return page;
        }

        void OpenSelectedManualBrowser()
        {
            foreach (var d in SelectedDownloads().Where(x => x.BrowserFallback != null).Take(5))
            {
                TrackFromDownloadItem(d, d.BrowserFallback);
                OpenUrl(d.BrowserFallback);
            }
        }

        static void TrackFromDownloadItem(DownloadItem d, string url)
        {
            if (d == null || string.IsNullOrEmpty(url)) return;
            var w = new OpenedWork
            {
                Title = d.Meta != null && !string.IsNullOrEmpty(d.Meta.Title) ? d.Meta.Title : Path.GetFileNameWithoutExtension(d.Name ?? ""),
                Authors = d.Meta != null && d.Meta.Authors != null ? d.Meta.Authors.ToList() : new List<string>(),
                Year = d.Meta != null ? d.Meta.Year : null,
                IsArticle = d.Meta != null ? d.Meta.IsArticle : !d.IsBook,
                Venue = d.Meta != null ? d.Meta.Venue : "",
                Language = d.Meta != null ? d.Meta.Language : "",
                Md5 = d.ExpectedMd5 ?? "",
                Doi = d.Meta != null ? d.Meta.Doi : "",
                Isbn = d.Meta != null ? d.Meta.Isbn : "",
                Source = d.Source ?? "",
                Url = url,
            };
            BrowserWatch.TrackOpened(w);
        }

        static Color FormatBadgeColor(string fmt)
        {
            switch ((fmt ?? "").ToUpperInvariant())
            {
                case "PDF": return Theme.Ink(0xF87171);
                case "EPUB": return Theme.Ink(0x2DD4BF);
                case "DJVU": return Theme.Accent2;
                case "MOBI":
                case "AZW3":
                case "AZW": return Theme.Warning;
                case "FB2": return Theme.Ink(0x38BDF8);
                default: return Theme.TextSoft;
            }
        }

        Size MeasureDownloadTip(string text)
        {
            int padX = dlTipIsError ? S(24) : S(20);
            Size ts = TextRenderer.MeasureText(text ?? "", Theme.Small, new Size(S(320), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return new Size(Math.Max(S(60), ts.Width + padX), Math.Max(S(24), ts.Height + S(12)));
        }

        void HideDownloadCellTip()
        {
            dlTipItem = null;
            dlTipCol = -1;
            dlTipText = null;
            dlTipIsError = false;
            if (dlCellTip != null && lvDownloads != null && lvDownloads.IsHandleCreated)
            {
                try { dlCellTip.Hide(lvDownloads); } catch { }
            }
        }

        string GetDownloadCellToolTip(ListViewItem item, int col, out bool isError)
        {
            isError = false;
            if (item == null) return null;
            var d = item.Tag as DownloadItem;
            if (d == null) return null;
            if (col == DlColState)
            {
                switch (d.State)
                {
                    case DownloadState.Failed:
                        isError = true;
                        return string.IsNullOrWhiteSpace(d.Detail) ? "Descărcarea a eșuat." : "Nu s-a descărcat: " + d.Detail;
                    case DownloadState.Canceled:
                        return "Descărcare anulată.";
                    case DownloadState.Queued:
                        return "În așteptare…";
                    case DownloadState.Resolving:
                        return string.IsNullOrWhiteSpace(d.Detail) ? "Se pregătește descărcarea…" : d.Detail;
                    case DownloadState.Downloading:
                        return d.StateText;
                    default:
                        return null;
                }
            }
            if (col == DlColKind && item.SubItems.Count > DlColKind)
            {
                string kind = item.SubItems[DlColKind].Text;
                if (kind == "carte") return "Carte";
                if (kind == "articol") return "Articol";
            }
            return null;
        }

        bool DrawDownloadCell(DrawListViewSubItemEventArgs e)
        {
            var hdr = e.Item.Tag as DlGroupHeader;
            if (hdr != null) { DrawDownloadGroupHeader(e, hdr); return true; }
            var d = e.Item.Tag as DownloadItem;
            if (d == null) return false;
            var g = e.Graphics;
            FolderGroupVisual gv;
            if (e.ColumnIndex == DlColTitle && dlFolderGroups.TryGetValue(e.Item, out gv))
            {
                // rândul unei lucrări din grup: linie de ghidaj în culoarea grupului + titlul indentat
                int gx = e.Bounds.X + S(22);
                using (var p = new Pen(Color.FromArgb(150, gv.GroupColor), S(2)))
                    g.DrawLine(p, gx, e.Bounds.Top, gx, gv.IsLastInGroup ? e.Bounds.Top + e.Bounds.Height / 2 : e.Bounds.Bottom);
                using (var p = new Pen(Color.FromArgb(150, gv.GroupColor), S(2)))
                    g.DrawLine(p, gx, e.Bounds.Top + e.Bounds.Height / 2, gx + S(8), e.Bounds.Top + e.Bounds.Height / 2);
                Color fg = e.Item.Selected ? Theme.Text : Theme.Text;
                string title = e.SubItem != null ? e.SubItem.Text : "";
                // titlul în alb, anul / paginile în gri
                // „Opere VI (1989, 504 pag.)  [var. 53.8 MB]” → titlul + coada gri „(1989, 504 pag.) [var. 53.8 MB]”
                string main = title, tail = "";
                var mt = System.Text.RegularExpressions.Regex.Match(title, @"^(.+?)\s+(\((?:\d{4}|\d+ pag)[^()]*\)(?:\s*\[[^\[\]]*\])*)\s*$");
                if (mt.Success) { main = mt.Groups[1].Value; tail = System.Text.RegularExpressions.Regex.Replace(mt.Groups[2].Value, @"\s+", " "); }
                var tr = new Rectangle(gx + S(14), e.Bounds.Y, Math.Max(10, e.Bounds.Right - gx - S(18)), e.Bounds.Height);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                int mw = TextRenderer.MeasureText(g, main, Theme.UI, new Size(tr.Width, tr.Height), flags | TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, main, Theme.UI, tr, fg, flags);
                if (tail.Length > 0 && mw + S(40) < tr.Width)
                {
                    var r2 = new Rectangle(tr.X + mw + S(2), tr.Y, tr.Width - mw - S(2), tr.Height);
                    TextRenderer.DrawText(g, tail.Trim(), Theme.Small, r2, Theme.Muted, flags);
                }
                return true;
            }
            if (e.ColumnIndex == DlColFormat)
            {
                string fmt = e.SubItem.Text;
                if (string.IsNullOrEmpty(fmt) || fmt == "—") return false;
                DarkListView.SmallPill(g, e.Bounds, fmt, FormatBadgeColor(fmt));
                return true;
            }
            if (e.ColumnIndex == DlColKind)
            {
                string kind = e.SubItem.Text;
                if (string.IsNullOrEmpty(kind)) return true;
                bool isArt = kind == "articol";
                Color col = isArt ? Theme.Ink(0x60A5FA) : Theme.Accent;
                string glyph = isArt ? GArticle : GBook;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int sz = S(20);
                var box = new RectangleF(e.Bounds.X + (e.Bounds.Width - sz) / 2f, e.Bounds.Y + (e.Bounds.Height - sz) / 2f, sz, sz);
                using (var path = Theme.Round(box, Theme.Sf(5)))
                using (var b = new SolidBrush(Color.FromArgb(26, col)))
                using (var p = new Pen(Color.FromArgb(80, col)))
                {
                    g.FillPath(b, path);
                    g.DrawPath(p, path);
                }
                TextRenderer.DrawText(g, glyph, Theme.Icons, Rectangle.Round(box), col,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                return true;
            }
            if (e.ColumnIndex == DlColFolder && e.SubItem != null && e.SubItem.Text != "—")
            {
                FolderGroupVisual fgv;
                if (dlFolderGroups.TryGetValue(e.Item, out fgv))
                {
                    var r = new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, e.Bounds.Width - S(14), e.Bounds.Height);
                    TextRenderer.DrawText(g, e.SubItem.Text, Theme.Small, r, Theme.Muted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    return true;
                }
            }
            if (e.ColumnIndex == DlColState)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                double frac = d.Fraction;
                string txt = "";
                Color txtCol = Theme.TextSoft;
                bool showX = false, showPulse = false;
                Color xCol = Theme.Danger, pulseCol = Theme.Muted;
                switch (d.State)
                {
                    case DownloadState.Done:
                        txt = "100%";
                        break;
                    case DownloadState.Downloading:
                        txt = d.ProgressText;
                        break;
                    case DownloadState.Resolving:
                        showPulse = true;
                        pulseCol = Theme.Warning;
                        txt = d.ProgressText;
                        txtCol = Theme.Warning;
                        break;
                    case DownloadState.Queued:
                        showPulse = true;
                        pulseCol = Theme.Muted;
                        break;
                    case DownloadState.Failed:
                        showX = true;
                        xCol = Theme.Danger;
                        if (frac > 0) { txt = ((int)(frac * 100)) + "%"; txtCol = Theme.Danger; }
                        break;
                    case DownloadState.Canceled:
                        showX = true;
                        xCol = Theme.Muted;
                        if (frac > 0) { txt = ((int)(frac * 100)) + "%"; txtCol = Theme.Muted; }
                        break;
                }

                int pad = S(10), gap = S(7);
                int badgeW = (showX || showPulse) ? S(16) : 0;
                int tw = txt.Length > 0 ? TextRenderer.MeasureText(g, txt, Theme.SmallBold, Size.Empty, TextFormatFlags.NoPadding).Width : 0;
                int rightW = tw + (tw > 0 && badgeW > 0 ? S(5) : 0) + badgeW;
                if (txt.Length > 0 && txt.Contains(" · ") && e.Bounds.Width - 2 * pad - gap - rightW < S(44))
                {
                    txt = txt.Substring(0, txt.IndexOf(" · "));
                    tw = TextRenderer.MeasureText(g, txt, Theme.SmallBold, Size.Empty, TextFormatFlags.NoPadding).Width;
                    rightW = tw + (tw > 0 && badgeW > 0 ? S(5) : 0) + badgeW;
                }

                float trackW = Math.Max(S(20), e.Bounds.Width - 2 * pad - (rightW > 0 ? rightW + gap : 0));
                var track = new RectangleF(e.Bounds.X + pad, e.Bounds.Y + (e.Bounds.Height - S(6)) / 2f, trackW, S(6));
                using (var path = Theme.Round(track, S(3)))
                {
                    using (var b = new SolidBrush(Theme.Mix(Theme.Surface2, Theme.Border, 0.5f))) g.FillPath(b, path);
                    if (d.State == DownloadState.Failed)
                        using (var p = new Pen(Color.FromArgb(140, Theme.Danger))) g.DrawPath(p, path);
                }

                if (d.Indeterminate || (d.State == DownloadState.Resolving && frac < 0))
                {
                    float seg = track.Width * 0.3f;
                    float t = (Environment.TickCount % 1400) / 1400f;
                    float x = track.X - seg + (track.Width + seg) * t;
                    var clip = g.Clip;
                    g.SetClip(track);
                    var r = new RectangleF(x, track.Y, seg, track.Height);
                    using (var path = Theme.Round(r, S(3)))
                    {
                        Brush b = d.State == DownloadState.Resolving ? (Brush)new SolidBrush(Theme.Warning) : Theme.AccentBrush(track, 1f);
                        using (b) g.FillPath(b, path);
                    }
                    g.Clip = clip;
                }
                else if (frac > 0)
                {
                    var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * (float)frac), track.Height);
                    using (var path = Theme.Round(fill, S(3)))
                    {
                        Brush b = d.State == DownloadState.Done ? new SolidBrush(Theme.Success)
                            : d.State == DownloadState.Failed ? new SolidBrush(Theme.Danger)
                            : d.State == DownloadState.Canceled ? new SolidBrush(Theme.Muted)
                            : d.State == DownloadState.Resolving ? new SolidBrush(Theme.Warning)
                            : (Brush)Theme.AccentBrush(track, 1f);
                        using (b) g.FillPath(b, path);
                    }
                }

                int rx = (int)track.Right + gap;
                if (tw > 0)
                {
                    TextRenderer.DrawText(g, txt, Theme.SmallBold, new Rectangle(rx, e.Bounds.Y, tw + S(2), e.Bounds.Height), txtCol,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                    rx += tw + S(5);
                }
                if (showX)
                {
                    int bsz = S(16);
                    var br = new RectangleF(rx, e.Bounds.Y + (e.Bounds.Height - bsz) / 2f, bsz, bsz);
                    using (var b = new SolidBrush(Color.FromArgb(d.State == DownloadState.Failed ? 36 : 30, xCol)))
                    using (var p = new Pen(Color.FromArgb(d.State == DownloadState.Failed ? 120 : 100, xCol)))
                    {
                        g.FillEllipse(b, br);
                        g.DrawEllipse(p, br);
                    }
                    float m = Theme.Sf(4.6f);
                    using (var xp = new Pen(xCol, Theme.Sf(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(xp, br.Left + m, br.Top + m, br.Right - m, br.Bottom - m);
                        g.DrawLine(xp, br.Right - m, br.Top + m, br.Left + m, br.Bottom - m);
                    }
                }
                else if (showPulse)
                {
                    TextRenderer.DrawText(g, GPulse, Theme.Icons, new Rectangle(rx, e.Bounds.Y, S(16), e.Bounds.Height), pulseCol,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
                return true;
            }
            return false;
        }

        Color? DownloadRowBack(DrawListViewSubItemEventArgs e)
        {
            var hdr = e.Item.Tag as DlGroupHeader;
            if (hdr != null) return Theme.Mix(Theme.Surface2, hdr.Color, 0.10f);
            FolderGroupVisual v;
            if (!dlFolderGroups.TryGetValue(e.Item, out v)) return null;
            return e.ItemIndex % 2 == 0 ? Theme.Surface : Theme.Mix(Theme.Surface, v.GroupColor, 0.025f);
        }

        void DrawDownloadGroupChrome(DrawListViewSubItemEventArgs e) { }

        /// <summary>
        /// Antetul unui grup: săgeată (restrânge / extinde), inițialele autorului într-un cerc colorat, numele cu litere mari
        /// și numărul de lucrări. Se desenează în fiecare coloană cu aceleași coordonate ale rândului, ca să pară un singur bloc.
        /// </summary>
        void DrawDownloadGroupHeader(DrawListViewSubItemEventArgs e, DlGroupHeader hdr)
        {
            var g = e.Graphics;
            var row = e.Item.Bounds;
            var oldClip = g.Clip;
            g.SetClip(e.Bounds);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color col = hdr.Color;
            int x = row.X + S(10);
            int cy = row.Y + row.Height / 2;

            // linie de separare deasupra și bara de accent la stânga
            using (var p = new Pen(Color.FromArgb(90, col))) g.DrawLine(p, row.Left, row.Top, row.Right, row.Top);
            using (var b = new SolidBrush(col)) g.FillRectangle(b, row.X, row.Y + S(3), S(3), row.Height - S(6));

            // săgeata
            TextRenderer.DrawText(g, hdr.Collapsed ? "▸" : "▾", Theme.UIBold, new Rectangle(x, row.Y, S(16), row.Height), Theme.Mix(Theme.Text, col, 0.5f),
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            x += S(20);

            // avatar cu inițiale (sau iconița de folder)
            int av = S(22);
            var ar = new RectangleF(x, cy - av / 2f, av, av);
            using (var b = new SolidBrush(Color.FromArgb(60, col))) g.FillEllipse(b, ar);
            using (var p = new Pen(Color.FromArgb(170, col), Theme.Sf(1.2f))) g.DrawEllipse(p, ar);
            string ini = hdr.Mode == "folder" ? GFolder : GroupInitials(hdr.Title);
            TextRenderer.DrawText(g, ini, hdr.Mode == "folder" ? Theme.IconsSmall : Theme.TinyBold, Rectangle.Round(ar), Theme.Mix(Theme.Text, col, 0.35f),
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            x += av + S(10);

            // numele + numărul de lucrări
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            string name = hdr.Title;
            int nw = TextRenderer.MeasureText(g, name, Theme.UIBold, Size.Empty, flags).Width;
            int maxName = Math.Max(S(80), row.Right - x - S(220));
            if (nw > maxName) nw = maxName;
            TextRenderer.DrawText(g, name, Theme.UIBold, new Rectangle(x, row.Y, nw + S(2), row.Height), Theme.Text, flags | TextFormatFlags.EndEllipsis);
            x += nw + S(12);
            int arts = hdr.Count - hdr.Books;
            string info = hdr.Count == 1 ? "1 lucrare" : hdr.Count + " lucrări";
            if (hdr.Books > 0 && arts > 0) info += "  ·  " + hdr.Books + (hdr.Books == 1 ? " carte" : " cărți") + ", " + arts + (arts == 1 ? " articol" : " articole");
            else if (arts > 0 && hdr.Books == 0) info += arts == 1 ? "  ·  articol" : "  ·  articole";
            // pastilă cu numărul
            int iw = TextRenderer.MeasureText(g, info, Theme.SmallBold, Size.Empty, flags).Width + S(16);
            var pr = new RectangleF(x, cy - S(10), iw, S(20));
            using (var path = Theme.Round(pr, S(10)))
            using (var b = new SolidBrush(Color.FromArgb(34, col)))
                g.FillPath(b, path);
            TextRenderer.DrawText(g, info, Theme.SmallBold, Rectangle.Round(new RectangleF(pr.X + S(8), pr.Y, pr.Width - S(8), pr.Height)), Theme.Mix(Theme.TextSoft, col, 0.45f), flags);
            g.Clip = oldClip;
        }

        static string GroupInitials(string name)
        {
            var parts = (name ?? "").Split(new[] { ' ', '-', '.' }, StringSplitOptions.RemoveEmptyEntries).Where(p => char.IsLetter(p[0])).ToList();
            if (parts.Count == 0) return "?";
            if (parts.Count == 1) return parts[0].Substring(0, Math.Min(2, parts[0].Length)).ToUpperInvariant();
            return (parts[0].Substring(0, 1) + parts[parts.Count - 1].Substring(0, 1)).ToUpperInvariant();
        }

        void ShowDownloadLog()
        {
            var d = SelectedDownloads().FirstOrDefault();
            if (d == null) { SetStatus("Selectează o descărcare ca să-i vezi jurnalul."); return; }
            string log = d.LogText();
            ShowTextDialog("Jurnal — " + d.Name, string.IsNullOrEmpty(log) ? "(încă nimic)" : log);
        }

        void AddDownload(DownloadItem item)
        {
            AddDownloadRow(item);
            DownloadManager.Enqueue(item);
        }

        /// <summary>Un rând nou în lista din Descărcări (descărcare sau conversie), actualizat la fiecare schimbare.</summary>
        void AddDownloadRow(DownloadItem item)
        {
            var lvi = MakeDownloadListViewItem(item);
            sessionQueue.Insert(0, item);
            item.Tag = lvi;
            lvDownloads.Items.Insert(0, lvi);
            RebuildDownloadFolderVisuals();
            lvDownloads.Visible = true;
            downloadsEmpty.Visible = false;
            item.Changed += d => BeginInvokeSafe(() => RefreshDownloadRow(d));
            UpdateDownloadsBadge();
        }

        void RefreshDownloadRow(DownloadItem d)
        {
            var lvi = d.Tag as ListViewItem;
            if (lvi == null || lvi.ListView == null) return;
            var fresh = MakeDownloadListViewItem(d);
            for (int i = 0; i < Math.Min(lvi.SubItems.Count, fresh.SubItems.Count); i++)
                lvi.SubItems[i].Text = fresh.SubItems[i].Text;
            lvi.ToolTipText = fresh.ToolTipText;
            if (dlTipItem == lvi)
            {
                bool isErr;
                string nextTip = GetDownloadCellToolTip(lvi, dlTipCol, out isErr);
                if (!string.Equals(nextTip, dlTipText, StringComparison.Ordinal) || isErr != dlTipIsError)
                    HideDownloadCellTip();
            }
            lvDownloads.Invalidate(lvi.Bounds);
            UpdateDownloadsBadge();
        }

        void UpdateDownloadsBadge()
        {
            int active = lvDownloads.Items.Cast<ListViewItem>().Select(i => i.Tag as DownloadItem).Count(d => d != null && !d.Finished);
            navDownloads.Badge = active > 0 ? active.ToString() : null;
            navDownloads.Invalidate();
            bool any = lvDownloads.Items.Count > 0;
            lvDownloads.Visible = any;
            downloadsEmpty.Visible = !any;
        }

        void OnDownloadFinished(DownloadItem d)
        {
            if (d.State == DownloadState.Done)
            {
                RegisterFinishedDownload(d, false);
                RebuildLibraryList();
                SetStatus("Descărcat: " + Path.GetFileName(d.FilePath));
                ShowToast(GCheck, Theme.Success, "Descărcare terminată", Path.GetFileName(d.FilePath) + "  ·  clic pentru a deschide", d.FilePath);
            }
            else
            {
                RefreshDownloadRow(d);
                if (d.State == DownloadState.Failed)
                {
                    SetStatus("Descărcarea a eșuat: " + d.Name);
                    if (d.BrowserFallback != null && settings.OpenBrowserOnFailure)
                    {
                        TrackFromDownloadItem(d, d.BrowserFallback);
                        OpenUrl(d.BrowserFallback);
                    }
                    else if (d.BrowserFallback != null)
                    {
                        var r = MessageBox.Show(this,
                            "Descărcarea automată a eșuat pentru:\n" + d.Name + "\n\nMotiv: " + d.Detail +
                            "\n\nSite-ul poate fi suprasolicitat sau poate cere o verificare făcută de un om. Deschid pagina în browser ca să descarci manual?",
                            "Descărcare eșuată", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (r == DialogResult.Yes) { TrackFromDownloadItem(d, d.BrowserFallback); OpenUrl(d.BrowserFallback); }
                    }
                }
            }
        }

        List<DownloadItem> SelectedDownloads()
        {
            return lvDownloads.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as DownloadItem).Where(d => d != null).ToList();
        }

        void OpenSelectedFile()
        {
            var d = SelectedDownloads().FirstOrDefault(x => x.FilePath != null && File.Exists(x.FilePath));
            if (d != null) OpenUrl(d.FilePath);
            else if (SelectedDownloads().Count > 0) OpenFolder();
        }

        void OpenFolder()
        {
            var d = SelectedDownloads().FirstOrDefault(x => x.FilePath != null && File.Exists(x.FilePath));
            try
            {
                if (d != null) Platform.Reveal(d.FilePath);
                else
                {
                    Directory.CreateDirectory(settings.DownloadFolder);
                    Platform.OpenFolder(settings.DownloadFolder);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        // ================================================================ pagina Oglinzi
        Panel BuildMirrorsPage()
        {
            Panel header;
            var page = NewPage("Oglinzi și servere", "Site-urile de pe care aplicația caută și descarcă cărți și articole: starea după open-slum.org, testul aplicației (are întâietate) și viteza serverelor.", out header);

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            btnRefreshMirrors = new NeonButton("Actualizează stările", GRefresh, ButtonKind.Primary);
            btnRefreshMirrors.Click += async (s, e) => await RefreshMirrors(true);
            btnProbeMirrors = new NeonButton("Testează toate oglinzile folosite", GPulse, ButtonKind.Secondary);
            btnProbeMirrors.Click += async (s, e) => await ProbeMirrors();
            lblMirrorsInfo = Theme.MakeLabel("Stările nu au fost încă citite.", Theme.Small, Theme.Muted);
            lblMirrorsInfo.Margin = new Padding(S(6), S(11), 0, 0);
            toolbar.Controls.AddRange(new Control[] { btnRefreshMirrors, btnProbeMirrors, lblMirrorsInfo });

            var legend = new Panel { Dock = DockStyle.Bottom, Height = S(40), BackColor = Theme.Bg };
            legend.Paint += (s, e) =>
            {
                int x = 0;
                foreach (var it in new[] { new object[] { "UP", Theme.Success, "funcționează" }, new object[] { "PROTECTED", Theme.Warning, "merge, cu verificare anti-bot" },
                                           new object[] { "DEGRADED", Theme.Ink(0xFB923C), "probleme parțiale" }, new object[] { "DOWN", Theme.Danger, "căzut" } })
                {
                    var cell = new Rectangle(x - S(10), S(10), S(300), S(26));
                    DarkListView.Pill(e.Graphics, cell, (string)it[0], (Color)it[1]);
                    int pw = TextRenderer.MeasureText((string)it[0], Theme.SmallBold).Width + S(22);
                    TextRenderer.DrawText(e.Graphics, (string)it[2], Theme.Small, new Point(x + pw + S(6), S(15)), Theme.Muted);
                    x += pw + S(14) + TextRenderer.MeasureText((string)it[2], Theme.Small).Width + S(22);
                }
            };

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            lvMirrors = new DarkListView { FillColumn = 4 };
            lvMirrors.AddColumn("Serviciu", 155, 110, 215, DarkListView.ColKind.Text, 155);
            lvMirrors.AddColumn("Domeniu", 185, 120, 260, DarkListView.ColKind.Text, 185);
            lvMirrors.AddColumn("Stare (open-slum)", 145, 115, 175, DarkListView.ColKind.Pill, 145);
            lvMirrors.AddColumn("Test din aplicație", 195, 115, 280, DarkListView.ColKind.Text, 185);
            lvMirrors.AddColumn("Folosit pentru", 200, 150, 640, DarkListView.ColKind.Text);
            lvMirrors.CustomCell = e =>
            {
                if (e.ColumnIndex == 2 && e.SubItem.Text != "—") { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, StatusColor(e.SubItem.Text)); return true; }
                if (e.ColumnIndex == 3 && e.SubItem.Text.Length > 0)
                {
                    string t = e.SubItem.Text;
                    Color c = t.StartsWith("OK, dar") || t.Contains("anti-bot") || t.Contains("limită") ? Theme.Warning : t.StartsWith("OK") ? Theme.Success : Theme.Danger;
                    TextRenderer.DrawText(e.Graphics, t, Theme.UI, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, e.Bounds.Width - S(14), e.Bounds.Height), c,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    return true;
                }
                return false;
            };
            lvMirrors.DoubleClick += (s, e) =>
            {
                if (lvMirrors.SelectedItems.Count == 0) return;
                var m = (MirrorInfo)lvMirrors.SelectedItems[0].Tag;
                OpenUrl(string.IsNullOrEmpty(m.Url) ? "https://" + m.Domain + "/" : m.Url);
            };
            listCard.Controls.Add(lvMirrors);

            // --- vitezele învățate ale providerilor (serverele de pe care s-a descărcat efectiv)
            var provCard = new Card { Dock = DockStyle.Bottom, Height = S(250), Padding = new Padding(S(2), S(8), S(2), S(8)) };
            var provHead = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(10), S(6)) };
            var provTitle = new Label
            {
                Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
                Text = "Servere de descărcare — viteze măsurate (cele mai rapide și mai sigure sunt încercate primele)"
            };
            var provReset = new NeonButton("Șterge statisticile", GClear, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(30) };
            provReset.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Șterg vitezele și reușitele memorate pentru toate serverele?", "Servere de descărcare", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ProviderStats.Reset();
            };
            Stack(provHead, provReset, provTitle);
            lvProviders = new DarkListView { FillColumn = 6 };
            lvProviders.AddColumn("Server", 210, 125, 280, DarkListView.ColKind.Text, 200);
            lvProviders.AddColumn("Viteză medie", 105, 88, 135, DarkListView.ColKind.Text, 108);
            lvProviders.AddColumn("Maximă", 92, 72, 120, DarkListView.ColKind.Text, 94);
            lvProviders.AddColumn("Reușite", 74, 62, 90, DarkListView.ColKind.Text, 74);
            lvProviders.AddColumn("Eșecuri", 72, 62, 90, DarkListView.ColKind.Text, 72);
            lvProviders.AddColumn("Scor", 88, 68, 115, DarkListView.ColKind.Text, 88);
            lvProviders.AddColumn("Ultima eroare", 200, 140, 640, DarkListView.ColKind.Text);
            lvProviders.CustomCell = e =>
            {
                if (e.ColumnIndex != 1 || e.Item.Tag == null) return false;
                var st = (ProviderStat)e.Item.Tag;
                double best = providerMax;
                var bar = new RectangleF(e.Bounds.X + S(10), e.Bounds.Bottom - S(7), (float)((e.Bounds.Width - S(20)) * Math.Min(1, st.Speed / best)), S(3));
                using (var b = Theme.AccentBrush(new RectangleF(e.Bounds.X + S(10), bar.Y, e.Bounds.Width - S(20), bar.Height), 0.9f)) if (bar.Width > 0) e.Graphics.FillRectangle(b, bar);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Theme.UIBold, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y - S(3), e.Bounds.Width - S(14), e.Bounds.Height),
                    st.Speed > 0 ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                return true;
            };
            var provEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Încă nicio descărcare măsurată.\nDupă primele descărcări, aici apar serverele și vitezele lor."
            };
            lvProviders.Tag = provEmpty;
            Stack(provCard, provHead, provEmpty, lvProviders);

            Stack(page, header, toolbar, Gap(DockStyle.Top, 14), legend, provCard, Gap(DockStyle.Bottom, 14), listCard);
            return page;
        }

        System.Windows.Forms.Timer providerTimer;
        double providerMax = 1;

        /// <summary>Statisticile se schimbă des în timpul descărcărilor: reîmprospătez lista cel mult o dată la 2 secunde.</summary>
        void ScheduleProviderRefresh()
        {
            if (providerTimer == null)
            {
                providerTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                providerTimer.Tick += (s, e) => { providerTimer.Stop(); if (pageMirrors.Visible) FillProviderList(); };
            }
            if (!providerTimer.Enabled) providerTimer.Start();
        }

        void FillProviderList()
        {
            if (lvProviders == null) return;
            var stats = ProviderStats.Snapshot();
            providerMax = Math.Max(1, stats.Select(x => x.Speed).DefaultIfEmpty(1).Max());
            lvProviders.BeginUpdate();
            lvProviders.Items.Clear();
            foreach (var st in stats)
            {
                string err = st.LastFail > st.LastOk && st.LastError.Length > 0
                    ? st.LastError + "  (" + st.LastFail.ToString("dd.MM HH:mm") + ")" : (st.LastError.Length > 0 ? "anterior: " + st.LastError : "");
                var it = new ListViewItem(new[]
                {
                    st.Host, ProviderStats.FormatSpeed(st.Speed), ProviderStats.FormatSpeed(st.BestSpeed), st.Ok.ToString(), st.Fail.ToString(),
                    ProviderStats.FormatSpeed(ProviderStats.Score(st.Host)), err
                }) { Tag = st };
                if (st.Ok == 0 && st.Fail > 0) it.ForeColor = Theme.Muted;
                lvProviders.Items.Add(it);
            }
            lvProviders.EndUpdate();
            var empty = (Label)lvProviders.Tag;
            lvProviders.Visible = stats.Count > 0;
            empty.Visible = stats.Count == 0;
            lvProviders.FitColumn();
        }

        /// <summary>Culoarea unei oglinzi: după testul aplicației, dacă există, altfel după open-slum.</summary>
        static Color HealthColor(string domain)
        {
            switch (Mirrors.ProbedState(domain))
            {
                case "OK": return Theme.Success;
                case "SLOW": return Theme.Warning;
                case "FAIL": return Theme.Danger;
                default: return StatusColor(Mirrors.StatusOf(domain));
            }
        }

        static Color StatusColor(string s)
        {
            switch (s)
            {
                case "UP": return Theme.Success;
                case "PROTECTED": return Theme.Warning;
                case "DEGRADED": case "COLLECTING": return Theme.Ink(0xFB923C);
                case "DOWN": return Theme.Danger;
                default: return Theme.Muted;
            }
        }

        List<MirrorInfo> MirrorRows()
        {
            var rows = Mirrors.All.ToList();
            var known = new[]
            {
                new KeyValuePair<string, List<string>>("Library Genesis", Mirrors.LibGen), new KeyValuePair<string, List<string>>("Sci-Hub", Mirrors.SciHub),
                new KeyValuePair<string, List<string>>("Anna's Archive", Mirrors.Anna), new KeyValuePair<string, List<string>>("Randombook", Mirrors.Randombook),
                new KeyValuePair<string, List<string>>("Memory of the World", Mirrors.Motw), new KeyValuePair<string, List<string>>("Welib", Mirrors.Welib),
                new KeyValuePair<string, List<string>>("Z-Library", Mirrors.ZLib),
                new KeyValuePair<string, List<string>>("Liber3", Mirrors.Liber3),
                new KeyValuePair<string, List<string>>("Anna's Archive (fișiere)", Mirrors.AnnaFiles),
            };
            foreach (var kv in known)
                foreach (var d in kv.Value)
                    if (!rows.Any(r => r.Domain == d)) rows.Add(new MirrorInfo { Service = kv.Key, Domain = d, Status = "—" });
            // sursele pe care open-slum nu le urmărește (API-uri de cărți și articole)
            foreach (var o in Mirrors.Others)
                if (!rows.Any(r => r.Domain == o.Domain)) rows.Add(new MirrorInfo { Service = o.Service, Domain = o.Domain, Status = "—", Link = o.Link });
            // cărți, apoi articole, apoi căutarea amplă; la sfârșit ce aplicația doar deschide în browser
            return rows.Select((r, i) => new { r, i }).OrderBy(x => Mirrors.Category(x.r.Domain)).ThenBy(x => x.i).Select(x => x.r).ToList();
        }

        void FillMirrorList()
        {
            lvMirrors.BeginUpdate();
            lvMirrors.Items.Clear();
            foreach (var m in MirrorRows())
            {
                string used = Mirrors.UsedFor(m.Domain);
                string probe;
                probeResults.TryGetValue(m.Domain, out probe);
                var it = new ListViewItem(new[] { m.Service, m.Domain, m.Status, probe ?? "", used }) { Tag = m };
                if (used == Mirrors.LinkOnly) it.ForeColor = Theme.Muted;
                lvMirrors.Items.Add(it);
            }
            lvMirrors.EndUpdate();
            lvMirrors.FitColumn();
            UpdateNetworkDots();
        }

        void UpdateNetworkDots()
        {
            string lg = Mirrors.OrderedLibGen().First();
            string sh = Mirrors.OrderedSciHub().First();
            dotLibGen.Set("LibGen", lg, Mirrors.WorkingLibGen == lg ? Theme.Success : HealthColor(lg));
            dotSciHub.Set("Sci-Hub", sh, Mirrors.WorkingSciHub == sh ? Theme.Success : HealthColor(sh));
            dotSlum.Set("SLUM", Mirrors.LastUpdate.HasValue ? "actualizat " + Mirrors.LastUpdate.Value.ToString("HH:mm") : "neactualizat",
                Mirrors.LastUpdate.HasValue ? Theme.Accent : Theme.Muted);
        }

        async Task RefreshMirrors(bool showErrors)
        {
            if (btnRefreshMirrors.Busy) return;
            lblMirrorsInfo.Text = "Citesc open-slum.org…";
            var job = BeginJob("Actualizez lista de oglinzi", navMirrors, btnRefreshMirrors);
            try
            {
                var list = await Mirrors.RefreshFromOpenSlum(CancellationToken.None);
                lblMirrorsInfo.Text = "Actualizat la " + DateTime.Now.ToString("HH:mm") + "  ·  " + list.Count + " domenii";
                FillMirrorList();
                if (showErrors) SetStatus("Lista de oglinzi a fost actualizată: " + list.Count + " domenii.", Tone.Success);
            }
            catch (Exception ex)
            {
                lblMirrorsInfo.Text = "Nu am putut citi open-slum.org: " + ex.Message;
                dotSlum.Set("SLUM", "indisponibil", Theme.Danger);
                SetStatus("Nu am putut actualiza oglinzile (open-slum.org): " + Http.Inner(ex).Message + ". Folosesc lista salvată.", Tone.Error);
                if (showErrors) MessageBox.Show(this, ex.Message, "open-slum.org", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { EndJob(job); }
        }

        async Task ProbeMirrors()
        {
            if (btnProbeMirrors.Busy) return;
            lblMirrorsInfo.Text = "Testez oglinzile…";
            var job = BeginJob("Testez oglinzile", navMirrors, btnProbeMirrors);
            try
            {
                var domains = Mirrors.LibGen.Concat(Mirrors.SciHub).Concat(Mirrors.Anna).Concat(Mirrors.Welib).Concat(Mirrors.AnnaFiles)
                                     .Concat(Mirrors.Randombook).Concat(Mirrors.Motw).Concat(Mirrors.Others.Select(o => o.Domain)).Distinct().ToList();
                var tasks = domains.Select(async d =>
                {
                    string r = await Mirrors.Probe(d, CancellationToken.None);
                    probeResults[d] = r;
                }).ToList();
                await Task.WhenAll(tasks);
                FillMirrorList();
                lblMirrorsInfo.Text = "Test terminat la " + DateTime.Now.ToString("HH:mm");
                SetStatus("Testul oglinzilor s-a terminat: " + probeResults.Count + " domenii verificate.", Tone.Success);
                NotifyDone(navMirrors, Tone.Success, "Testul oglinzilor s-a terminat", probeResults.Count + " domenii verificate  ·  clic pentru rezultate");
            }
            finally { EndJob(job); }
        }

        // ================================================================ pagina Setări
        Panel BuildSettingsPage()
        {
            Panel header;
            var page = NewPage("Setări", "Descărcări, aspect, comportament, chei API și actualizări.", out header);

            // --- descărcări
            var cDl = new Card { Dock = DockStyle.Top, Height = S(170), Padding = new Padding(S(20), S(16), S(20), S(16)) };
            var tDl = SectionTitle(GDownload, "Descărcări");
            var folderCap = new Panel { Dock = DockStyle.Top, Height = S(24), BackColor = Theme.Surface };
            folderCap.Controls.Add(Caption("Folder descărcări"));
            var folderRow = new Panel { Dock = DockStyle.Top, Height = S(38), BackColor = Theme.Surface };
            txtFolder = new InputBox(GFolder, false) { Dock = DockStyle.Fill };
            txtFolder.Text = settings.DownloadFolder;
            txtFolder.Box.Leave += (s, e) =>
            {
                string next = txtFolder.Text.Trim().Length > 0 ? txtFolder.Text.Trim() : AppSettings.DefaultFolder();
                bool changed = !string.Equals(next, settings.DownloadFolder, StringComparison.OrdinalIgnoreCase);
                settings.DownloadFolder = next;
                txtFolder.Text = settings.DownloadFolder;
                settings.Save();
                if (changed) InitLibraryAndWatchers();
            };
            var bChoose = new NeonButton("Alege…", null, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(38) };
            bChoose.Click += (s, e) => ChooseFolder();
            var bOpen = new NeonButton("Deschide", GFolder, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(38) };
            bOpen.Click += (s, e) => { Directory.CreateDirectory(settings.DownloadFolder); OpenUrl(settings.DownloadFolder); };
            Stack(folderRow, bOpen, Gap(DockStyle.Right, 8), bChoose, Gap(DockStyle.Right, 10), txtFolder);
            var parRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0), WrapContents = false };
            var pl = Caption("Descărcări simultane"); pl.Margin = new Padding(0, S(6), S(12), 0);
            numParallel = new NumericUpDown { Minimum = 1, Maximum = 10, Value = settings.MaxParallelDownloads, Width = S(64), BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.UI };
            numParallel.ValueChanged += (s, e) => { settings.MaxParallelDownloads = (int)numParallel.Value; DownloadManager.MaxParallel = settings.MaxParallelDownloads; settings.Save(); };
            parRow.Controls.Add(pl);
            parRow.Controls.Add(numParallel);
            Stack(cDl, tDl, folderCap, folderRow, parRow);

            // --- aspect
            var cLook = new Card { Dock = DockStyle.Top, Height = S(112), Padding = new Padding(S(20), S(16), S(20), S(12)) };
            var tLook = SectionTitle(GPalette, "Aspect");
            var lookRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(0, S(4), 0, 0) };
            var tl = Caption("Temă"); tl.Margin = new Padding(0, S(8), S(12), 0);
            cmbTheme = Combo(Theme.Palettes.Select(p => p.Name + "  —  " + p.Description), 360);
            cmbTheme.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Palettes, Theme.Current));
            cmbTheme.SelectedIndexChanged += (s, e) => { if (!syncingTheme && cmbTheme.SelectedIndex >= 0) ApplyTheme(Theme.Palettes[cmbTheme.SelectedIndex].Key); };
            var bCustom = new NeonButton("Personalizează…", GPalette, ButtonKind.Secondary) { Height = S(30), Margin = new Padding(0, 0, S(8), 0) };
            bCustom.Click += (s, e) => EditCustomTheme();
            btnCustomTheme = bCustom;
            var bNew = new NeonButton("Temă nouă…", null, ButtonKind.Ghost) { Height = S(30), Margin = new Padding(0, 0, S(8), 0) };
            bNew.Click += (s, e) => { if (Theme.IsCustom(Theme.Current.Key)) ApplyTheme(Theme.Palettes[0].Key); EditCustomTheme(); };
            closeTips.SetToolTip(bNew, "Creează încă o temă personalizată, pornind de la tema Academic");
            btnDeleteTheme = new NeonButton("Șterge tema", GClear, ButtonKind.Danger) { Height = S(30), Margin = new Padding(0, 0, S(12), 0) };
            btnDeleteTheme.Click += (s, e) => DeleteCustomTheme();
            closeTips.SetToolTip(cmbTheme, "Ctrl+T trece la tema următoare");
            lookRow.Controls.AddRange(new Control[] { tl, cmbTheme, bCustom, bNew, btnDeleteTheme });
            btnDeleteTheme.Visible = Theme.IsCustom(Theme.Current.Key);
            btnNewTheme = bNew;
            bNew.Visible = Theme.IsCustom(Theme.Current.Key);   // pe o temă inclusă, „Personalizează…” creează deja una nouă
            if (Theme.IsCustom(Theme.Current.Key)) { bCustom.Text = "Modifică…"; bCustom.Fit(); }
            Stack(cLook, tLook, lookRow);

            // --- comportament
            var cBeh = new Card { Dock = DockStyle.Top, Height = S(236), Padding = new Padding(S(20), S(16), S(20), S(12)) };
            var tBeh = SectionTitle(GGlobe, "Oglinzi și comportament");
            chkAutoMirrors = new ToggleSwitch("Actualizează stările oglinzilor de pe open-slum.org la pornire") { Dock = DockStyle.Top, Checked = settings.AutoUpdateMirrors };
            chkAutoMirrors.CheckedChanged += (s, e) => { settings.AutoUpdateMirrors = chkAutoMirrors.Checked; settings.Save(); };
            chkBrowserFallback = new ToggleSwitch("Când descărcarea automată eșuează, deschide pagina în browser fără să mai întreb") { Dock = DockStyle.Top, Checked = settings.OpenBrowserOnFailure };
            chkBrowserFallback.CheckedChanged += (s, e) => { settings.OpenBrowserOnFailure = chkBrowserFallback.Checked; settings.Save(); };
            chkVerifyMd5 = new ToggleSwitch("Verifică MD5-ul fișierelor descărcate (un fișier greșit e respins și se încearcă alt link)") { Dock = DockStyle.Top, Checked = settings.VerifyMd5 };
            chkVerifyMd5.CheckedChanged += (s, e) => { settings.VerifyMd5 = DownloadManager.VerifyMd5 = chkVerifyMd5.Checked; settings.Save(); };
            chkSwitchSlow = new ToggleSwitch("Trece pe un server mai rapid dacă cel curent e mult mai lent decât cele cunoscute (continuă de unde a rămas)") { Dock = DockStyle.Top, Checked = settings.SwitchSlowProviders };
            chkSwitchSlow.CheckedChanged += (s, e) => { settings.SwitchSlowProviders = DownloadManager.SwitchSlow = chkSwitchSlow.Checked; settings.Save(); };
            var storesRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(0, S(8), 0, 0) };
            var bStores = new NeonButton("Editează lista de magazine", GStore, ButtonKind.Secondary);
            bStores.Click += (s, e) => EditStoreList();
            var bData = new NeonButton("Folderul cu setări și statistici", GFolder, ButtonKind.Ghost);
            bData.Click += (s, e) => { Directory.CreateDirectory(AppSettings.Dir); OpenUrl(AppSettings.Dir); };
            storesRow.Controls.AddRange(new Control[] { bStores, bData });
            Stack(cBeh, tBeh, chkAutoMirrors, chkBrowserFallback, chkVerifyMd5, chkSwitchSlow, storesRow);

            // --- actualizări
            var cUpd = new Card { Dock = DockStyle.Top, Height = S(150), Padding = new Padding(S(20), S(16), S(20), S(12)) };
            var tUpd = SectionTitle(GRefresh, "Actualizări");
            chkAutoUpdates = new ToggleSwitch("Verifică la pornire dacă există o versiune nouă (pe GitHub)") { Dock = DockStyle.Top, Checked = settings.AutoCheckUpdates };
            chkAutoUpdates.CheckedChanged += (s, e) => { settings.AutoCheckUpdates = chkAutoUpdates.Checked; settings.Save(); };
            var updRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(48), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(0, S(8), 0, 0) };
            btnCheckUpdate = new NeonButton("Verifică acum", GRefresh, ButtonKind.Secondary);
            btnCheckUpdate.Click += async (s, e) => await CheckForUpdates(true);
            var bReleases = new NeonButton("Toate versiunile", GLink, ButtonKind.Ghost);
            bReleases.Click += (s, e) => OpenUrl(Updater.ReleasesPage);
            lblUpdate = Theme.MakeLabel("Versiunea instalată: v" + Updater.CurrentVersion.ToString(3), Theme.Small, Theme.Muted);
            lblUpdate.Margin = new Padding(S(6), S(10), 0, 0);
            updRow.Controls.AddRange(new Control[] { btnCheckUpdate, bReleases, lblUpdate });
            Stack(cUpd, tUpd, chkAutoUpdates, updRow);

            // --- despre
            var cAbout = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(20), S(16), S(20), S(16)) };
            var tAbout = SectionTitle(GInfo, "Despre");
            string version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            var about = new Label
            {
                Dock = DockStyle.Top, Height = S(210), ForeColor = Theme.TextSoft, BackColor = Theme.Surface, UseMnemonic = false,
                Text = "Book Downloader " + version + "\n\n" +
                       "Caută cărți în bibliotecile online (Library Genesis, Memory of the World, Internet Archive, Project Gutenberg, Open Library, Wikisource și altele) " +
                       "și le descarcă de pe cel mai rapid server cunoscut, trecând automat la alt link dacă unul cade. Caută cărți și articole pe o temă, în mai multe limbi, " +
                       "iar la nevoie caută un titlu pe tot internetul; fișierele de pe site-uri necunoscute sunt acceptate doar dacă sunt cărți și sunt scanate cu " + FileSafety.ScanPhrase + ". " +
                       "Verifică disponibilitatea în librăriile și anticariatele din România și din străinătate.\n\n" +
                       "Bazat pe ideea și logica proiectului open-source totallynotdavid/books (licență MIT). " +
                       "Respectă drepturile de autor și legislația din țara ta: descarcă doar ce ai dreptul să descarci.\n" +
                       "Setările sunt salvate în " + (Platform.IsLinux ? AppSettings.Dir.Replace(Platform.Home, "~") : "%APPDATA%\\BookDownloader") + "."
            };
            var link = new LinkLabel { Text = "github.com/totallynotdavid/books", Dock = DockStyle.Top, Height = S(26), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, VisitedLinkColor = Theme.Accent, BackColor = Theme.Surface, LinkBehavior = LinkBehavior.HoverUnderline };
            link.LinkClicked += (s, e) => OpenUrl("https://github.com/totallynotdavid/books");
            Stack(cAbout, tAbout, about, link);

            // pagina de setări e mai înaltă decât fereastra minimă: o fac derulabilă
            var cLib = BuildLibrarySettingsCard();
            var cLang = BuildLanguagesSettingsCard();
            var scroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true };
            var inner = new Panel { Dock = DockStyle.Top, BackColor = Theme.Bg, Height = S(170 + 14 + 440 + 14 + 150 + 14 + 112 + 14 + 236 + 14 + 214 + 14 + 150 + 14 + 290) };
            cAbout.Dock = DockStyle.Fill;
            Stack(inner, cDl, Gap(DockStyle.Top, 14), cLib, Gap(DockStyle.Top, 14), cLang, Gap(DockStyle.Top, 14), cLook, Gap(DockStyle.Top, 14), cBeh, Gap(DockStyle.Top, 14), BuildApiKeysCard(), Gap(DockStyle.Top, 14), cUpd, Gap(DockStyle.Top, 14), cAbout);
            scroll.Controls.Add(inner);
            Theme.DarkScrollbars(scroll);
            Stack(page, header, scroll);
            return page;
        }

        static Panel SectionTitle(string glyph, string text)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Surface };
            p.Paint += (s, e) =>
            {
                TextRenderer.DrawText(e.Graphics, glyph, Theme.IconsLarge, new Rectangle(0, 0, S(24), S(28)), Theme.Accent,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, text, Theme.H2, new Rectangle(S(32), 0, p.Width - S(32), S(28)), Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            };
            return p;
        }

        void ChooseFolder()
        {
            string path = FolderPicker.Pick(this, "Alege folderul în care se salvează descărcările", settings.DownloadFolder);
            if (string.IsNullOrEmpty(path)) return;
            settings.DownloadFolder = path;
            txtFolder.Text = path;
            settings.Save();
            InitLibraryAndWatchers();
        }

        // ================================================================ actualizări
        bool HasActiveDownloads()
        {
            return lvDownloads.Items.Cast<ListViewItem>().Select(i => i.Tag as DownloadItem).Any(d => d != null && !d.Finished);
        }

        void SetUpdateStatus(string text)
        {
            if (lblUpdate != null) lblUpdate.Text = text;
        }

        /// <summary>Verifică pe GitHub dacă există o versiune nouă. manual = apăsat din Setări (arată și rezultatul negativ).</summary>
        async Task CheckForUpdates(bool manual)
        {
            if (updating || btnCheckUpdate.Busy) return;
            if (manual) SetUpdateStatus("Se verifică…");
            var job = BeginJob("Verific dacă există o versiune nouă", manual ? navSettings : null, btnCheckUpdate);
            try
            {
                var info = await Updater.CheckAsync(Updater.CurrentVersion, CancellationToken.None);
                if (info == null)
                {
                    SetUpdateStatus("Ai ultima versiune (v" + Updater.CurrentVersion.ToString(3) + ").");
                    if (manual) SetStatus("Ai ultima versiune (v" + Updater.CurrentVersion.ToString(3) + ").", Tone.Success);
                    return;
                }
                pendingUpdate = info;
                btnUpdate.Text = "Actualizează la v" + info.Version.ToString(3);
                updateRow.Visible = true;
                SetUpdateStatus("Versiune nouă disponibilă: v" + info.Version.ToString(3) + " (ai v" + Updater.CurrentVersion.ToString(3) + ").");
                SetStatus("Versiune nouă disponibilă: v" + info.Version.ToString(3) + ". Apasă „Update” din stânga jos.");
                if (manual) PromptUpdate();
            }
            catch (Exception ex)
            {
                if (manual)
                {
                    SetUpdateStatus("Nu am putut verifica: " + Http.Inner(ex).Message);
                    SetStatus("Nu am putut verifica actualizările: " + Http.Inner(ex).Message, Tone.Error);
                }
            }
            finally { EndJob(job); }
        }

        void PromptUpdate()
        {
            if (pendingUpdate == null || updating) return;
            var info = pendingUpdate;
            string notes = (info.Notes ?? "").Trim();
            // fără rândul cu hash-ul, care nu spune nimic utilizatorului
            notes = System.Text.RegularExpressions.Regex.Replace(notes, @"(?im)^.*SHA-?256.*$", "").Trim();
            if (notes.Length > 1200) notes = notes.Substring(0, 1200) + "…";
            string msg = "Este disponibilă versiunea " + info.Version.ToString(3) + " (ai " + Updater.CurrentVersion.ToString(3) + ").\n\n" +
                         (notes.Length > 0 ? "Ce e nou:\n" + notes + "\n\n" : "") +
                         "O descarc și o instalez acum? Aplicația se închide și pornește din nou după instalare.";
            if (HasActiveDownloads()) msg += "\n\nAtenție: descărcările în curs vor fi anulate.";
            if (MessageBox.Show(this, msg, "Book Downloader – update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                InstallUpdate(info);
        }

        async void InstallUpdate(UpdateInfo info)
        {
            updating = true;
            btnCheckUpdate.Enabled = false;
            var job = BeginJob("Descarc actualizarea", null, btnUpdate);
            var progress = new Progress<double>(p =>
            {
                string t = "Se descarcă update-ul… " + (int)(p * 100) + "%";
                btnUpdate.Text = t;
                RenameJob(job, "Descarc actualizarea: " + (int)(p * 100) + "%");
                SetUpdateStatus(t);
                SetStatus(t);
            });
            try
            {
                string path = await Updater.DownloadAsync(info, progress, CancellationToken.None);
                btnUpdate.Text = "Se instalează…";
                SetStatus("Se instalează v" + info.Version.ToString(3) + "…");
                Updater.StartInstaller(path);
                closingForUpdate = true;
                Close();
            }
            catch (Exception ex)
            {
                updating = false;
                EndJob(job);
                btnCheckUpdate.Enabled = true;
                btnUpdate.Text = "Actualizează la v" + info.Version.ToString(3);
                SetUpdateStatus("Actualizarea nu a reușit.");
                SetStatus("Actualizarea nu a reușit: " + Http.Inner(ex).Message);
                if (MessageBox.Show(this, "Actualizarea nu a reușit:\n" + Http.Inner(ex).Message +
                        "\n\nDeschid pagina versiunii, ca să descarci installerul manual?", "Book Downloader – update",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    OpenUrl(string.IsNullOrEmpty(info.PageUrl) ? Updater.ReleasesPage : info.PageUrl);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            bool active = HasActiveDownloads();
            if (active && !closingForUpdate && MessageBox.Show(this, "Mai sunt descărcări în curs. Închizi oricum? (vor fi anulate)", "Book Downloader",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            libraryWatcher.Dispose();
            browserWatch.Dispose();
            if (dlCellTip != null) dlCellTip.Dispose();
            foreach (ListViewItem i in lvDownloads.Items) { var dd = i.Tag as DownloadItem; if (dd != null && dd.Cts != null) dd.Cts.Cancel(); }
            SaveWindowPlacement();
            settings.Save();
            base.OnFormClosing(e);
        }

        // ================================================================ poziția și mărimea ferestrei
        bool wasMaximized;

        /// <summary>Redeschide fereastra unde și cât de mare a fost la ultima închidere, dacă locul acela e încă pe un ecran.</summary>
        void RestoreWindowPlacement()
        {
            var p = (settings.WindowBounds ?? "").Split(',');
            int x, y, w, h;
            if (p.Length != 4 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y) || !int.TryParse(p[2], out w) || !int.TryParse(p[3], out h)) return;
            var r = new Rectangle(x, y, Math.Max(w, MinimumSize.Width), Math.Max(h, MinimumSize.Height));
            // bara de titlu trebuie să fie pe un ecran conectat acum (un monitor scos nu lasă fereastra în afara ecranului)
            var titleBar = new Rectangle(r.X + S(40), r.Y, Math.Max(1, r.Width - S(80)), S(30));
            if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(titleBar))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            if (settings.WindowMaximized) { WindowState = FormWindowState.Maximized; wasMaximized = true; }
        }

        void SaveWindowPlacement()
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (b.Width <= 0 || b.Height <= 0) return;
            settings.WindowBounds = b.X + "," + b.Y + "," + b.Width + "," + b.Height;
            settings.WindowMaximized = WindowState == FormWindowState.Maximized || (WindowState == FormWindowState.Minimized && wasMaximized);
        }
    }

    /// <summary>Meniu contextual în culorile temei.</summary>
    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled)
            {
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, Theme.Muted, e.TextFormat);
                return;
            }
            e.TextColor = e.Item.Selected ? Theme.Accent : Theme.Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item != null && e.Item.Selected ? Theme.Accent : Theme.Muted;
            base.OnRenderArrow(e);
        }

        class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Surface2; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemBorder { get { return Theme.Selection; } }
            public override Color MenuItemSelected { get { return Theme.Selection; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Surface2; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Surface2; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Surface2; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Surface2; } }
        }
    }
}
