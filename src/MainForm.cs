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
    public class MainForm : Form
    {
        // glife Segoe Fluent Icons / MDL2
        const string GSearch = "", GDownload = "", GLibrary = "", GArticle = "", GGlobe = "",
                     GSettings = "", GLink = "", GOpen = "", GFolder = "", GCancel = "",
                     GRefresh = "", GInfo = "", GCopy = "", GPulse = "", GClear = "",
                     GFile = "", GBook = "", GCheck = "", GWarn = "";

        readonly AppSettings settings;
        static int S(int v) { return Theme.S(v); }

        const string GPalette = "", GShop = "", GStore = "", GLog = "", GSpeed = "";

        Panel content;
        Panel pageBooks, pageStores, pageArticles, pageDownloads, pageMirrors, pageSettings;
        NavButton navBooks, navStores, navArticles, navDownloads, navMirrors, navSettings;
        NeonButton btnTheme;
        readonly List<ContextMenuStrip> menus = new List<ContextMenuStrip>();
        readonly List<Action> themeHooks = new List<Action>();   // controale cu culori derivate (amestecuri), recalculate la schimbarea temei
        StatusDot dotLibGen, dotSciHub, dotSlum;
        Label lblStatus;
        Card toast;
        Label toastTitle, toastText, toastIcon;
        System.Windows.Forms.Timer toastTimer;
        string toastFile;

        // Cărți
        InputBox txtQuery;
        DarkCombo cmbColumn, cmbTopic, cmbExt, cmbLang, cmbCount, cmbSources;
        LinkLabel lnkSuggest;
        string suggestQuery;
        NeonButton btnSearch;
        DarkListView lvBooks;
        Label lblResults, booksEmpty;
        List<Book> lastResults = new List<Book>();
        CancellationTokenSource searchCts;
        Panel detailBody;
        Label detailEmpty, dTitle, dAuthors, dMd5;
        Label dYear, dLang, dFormat, dSize, dPublisher;
        Panel dMetaRows;
        NeonButton dDownload, dLinks, dOpen, dCopy;

        // Articole
        InputBox txtDois, txtSciLog;
        NeonButton btnSciDownload, btnSciInfo, btnSciBrowser;

        // Descărcări
        DarkListView lvDownloads;
        Label downloadsEmpty;

        // Disponibilitate (librării, anticariate)
        InputBox txtStoreQuery;
        NeonButton btnStoreSearch;
        DarkListView lvStores;
        Label lblStoresSummary, storesEmpty;
        FlowLayoutPanel storeFilters;
        readonly List<ToggleSwitch> storeCats = new List<ToggleSwitch>();
        CancellationTokenSource storeCts;
        List<Store> storeCatalog;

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
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);

            SuspendLayout();
            content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            pageBooks = BuildBooksPage();
            pageStores = BuildStoresPage();
            pageArticles = BuildArticlesPage();
            pageDownloads = BuildDownloadsPage();
            pageMirrors = BuildMirrorsPage();
            pageSettings = BuildSettingsPage();
            content.Controls.AddRange(new Control[] { pageBooks, pageStores, pageArticles, pageDownloads, pageMirrors, pageSettings });

            var sidebar = BuildSidebar();
            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };
            var statusBar = BuildStatusBar();
            Stack(this, statusBar, sidebar, divider, content);
            BuildToast();
            ResumeLayout(true);

            ShowPage(pageBooks, navBooks);

            DownloadManager.MaxParallel = settings.MaxParallelDownloads;
            DownloadManager.VerifyMd5 = settings.VerifyMd5;
            DownloadManager.SwitchSlow = settings.SwitchSlowProviders;
            DownloadManager.Finished += item => BeginInvokeSafe(() => OnDownloadFinished(item));
            ProviderStats.Updated += () => BeginInvokeSafe(ScheduleProviderRefresh);
            Shown += async (s, e) =>
            {
                txtQuery.Box.Focus();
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

        void SetStatus(string text) { lblStatus.Text = text; }

        void BeginInvokeSafe(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }

        static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Nu am putut deschide: " + url + "\n" + ex.Message, "Book Downloader"); }
        }

        // ================================================================ meniu lateral, bară de stare, notificări
        Panel BuildSidebar()
        {
            var side = new Panel { Dock = DockStyle.Left, Width = S(236), BackColor = Theme.Sidebar };

            var brand = new Panel { Dock = DockStyle.Top, Height = S(96), BackColor = Theme.Sidebar };
            Bitmap logo = null;
            try { using (var ico = new Icon(Icon, S(40), S(40))) logo = ico.ToBitmap(); } catch { }
            brand.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int x = S(22), y = S(26);
                if (logo != null) g.DrawImage(logo, new Rectangle(x, y, S(40), S(40)));
                TextRenderer.DrawText(g, "Book Downloader", Theme.H2, new Point(x + S(50), y - S(1)), Theme.Text);
                TextRenderer.DrawText(g, Theme.Current.Tagline, Theme.SmallBold, new Rectangle(x + S(51), y + S(23), brand.Width - x - S(56), S(18)), Theme.Accent,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };

            navBooks = new NavButton("Cărți", GLibrary);
            navStores = new NavButton("Disponibilitate", GShop);
            navArticles = new NavButton("Articole", GArticle);
            navDownloads = new NavButton("Descărcări", GDownload);
            navMirrors = new NavButton("Oglinzi", GGlobe);
            navSettings = new NavButton("Setări", GSettings);
            navBooks.Click += (s, e) => ShowPage(pageBooks, navBooks);
            navStores.Click += (s, e) => ShowPage(pageStores, navStores);
            navArticles.Click += (s, e) => ShowPage(pageArticles, navArticles);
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
            var ver = Theme.MakeLabel("v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "  ·  Ctrl+1…6  ·  Ctrl+T", Theme.Small, Theme.Mix(Theme.Muted, Theme.Sidebar, 0.3f));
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
            btnUpdate = new NeonButton("Update disponibil", GDownload, ButtonKind.Primary) { Dock = DockStyle.Fill, Height = S(36) };
            btnUpdate.Click += (s, e) => PromptUpdate();
            updateRow.Controls.Add(btnUpdate);

            Stack(side, brand, navLabel, navBooks, navStores, navArticles, navDownloads, navMirrors, navSettings, bottom, themeRow, updateRow);
            return side;
        }

        Panel BuildStatusBar()
        {
            var bar = new Panel { Dock = DockStyle.Bottom, Height = S(28), BackColor = Theme.Sidebar };
            bar.Paint += (s, e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, bar.Width, 0); };
            lblStatus = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(14), 0, 0, 0), Text = "Gata.", UseMnemonic = false };
            bar.Controls.Add(lblStatus);
            return bar;
        }

        void BuildToast()
        {
            toast = new Card { Width = S(360), Height = S(78), Glow = true, Fill = Theme.Surface2, Visible = false, Padding = new Padding(S(14), S(12), S(14), S(10)), Cursor = Cursors.Hand };
            toast.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            toastIcon = new Label { Dock = DockStyle.Left, Width = S(34), Font = Theme.IconsLarge, ForeColor = Theme.Success, TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent };
            toastTitle = new Label { Dock = DockStyle.Top, Height = S(24), Font = Theme.UIBold, ForeColor = Theme.Text, BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
            toastText = new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Color.Transparent, UseMnemonic = false, AutoEllipsis = true };
            Stack(toast, toastIcon, toastTitle, toastText);
            EventHandler click = (s, e) => { toast.Visible = false; if (toastFile != null && File.Exists(toastFile)) OpenUrl(toastFile); else ShowPage(pageDownloads, navDownloads); };
            foreach (Control c in new Control[] { toast, toastIcon, toastTitle, toastText }) c.Click += click;
            Controls.Add(toast);
            toastTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); toast.Visible = false; };
        }

        void ShowToast(string glyph, Color color, string title, string text, string file)
        {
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
            foreach (Control c in content.Controls) c.Visible = c == page;
            foreach (var n in new[] { navBooks, navStores, navArticles, navDownloads, navMirrors, navSettings }) n.Active = n == nav;
            if (page == pageBooks) txtQuery.Box.Focus();
            else if (page == pageStores) txtStoreQuery.Box.Focus();
            else if (page == pageArticles) txtDois.Box.Focus();
            else if (page == pageMirrors) FillProviderList();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.D1: ShowPage(pageBooks, navBooks); return true;
                case Keys.Control | Keys.D2: ShowPage(pageStores, navStores); return true;
                case Keys.Control | Keys.D3: ShowPage(pageArticles, navArticles); return true;
                case Keys.Control | Keys.D4: ShowPage(pageDownloads, navDownloads); return true;
                case Keys.Control | Keys.D5: ShowPage(pageMirrors, navMirrors); return true;
                case Keys.Control | Keys.D6: ShowPage(pageSettings, navSettings); return true;
                case Keys.Control | Keys.T: CycleTheme(); return true;
                case Keys.Control | Keys.F:
                case Keys.Control | Keys.L:
                    ShowPage(pageBooks, navBooks); txtQuery.Box.SelectAll(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ================================================================ pagina Cărți
        Panel BuildBooksPage()
        {
            Panel header;
            var page = NewPage("Cărți", "Caută în Library Genesis, Memory of the World, Randombook, archive.org și Anna's Archive și descarcă de pe cel mai rapid server.", out header);

            // --- cardul de căutare
            var search = new Card { Dock = DockStyle.Top, Height = S(124), Glow = true, Padding = new Padding(S(16), S(16), S(16), S(12)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtQuery = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtQuery.Box.Font = Theme.Input;
            Theme.Cue(txtQuery.Box, "Ex.: Dune, Frank Herbert sau 9780441013593 …");
            txtQuery.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSearch(); } };
            btnSearch = new NeonButton("Caută", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnSearch.Fit();
            btnSearch.Click += (s, e) => DoSearch();
            Stack(row1, btnSearch, Gap(DockStyle.Right, 10), txtQuery);

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(0, S(8), 0, 0) };
            cmbColumn = Combo(LibGen.Columns.Select(c => c[0]), 96);
            cmbTopic = Combo(LibGen.Topics.Select(c => c[0]), 120);
            cmbExt = Combo(new[] { "Orice format", "pdf", "epub", "mobi", "azw3", "djvu", "fb2", "txt", "doc", "rtf" }, 100);
            cmbExt.SelectedIndexChanged += (s, e) => ShowResults();
            cmbLang = Combo(Languages.Options.Select(o => o[0]), 100);
            // filtrul de limbă se aplică pe rezultate; o căutare nouă cere mai multe rezultate, ca să rămână destule după filtrare
            cmbLang.SelectedIndexChanged += (s, e) => ShowResults();
            cmbCount = Combo(new[] { "25", "50", "100" }, 58);
            cmbSources = Combo(new[] { "doar LibGen", "+ MotW", "+ Randombook", "+ archive.org", "+ Anna's Archive" }, 122);
            foreach (var c in new[] { cmbColumn, cmbTopic, cmbExt, cmbLang, cmbCount, cmbSources }) c.Margin = new Padding(0, 0, S(8), 0);
            cmbSources.SelectedIndex = 3;
            AddFilter(row2, "Câmp", cmbColumn);
            AddFilter(row2, "Colecție", cmbTopic);
            AddFilter(row2, "Format", cmbExt);
            AddFilter(row2, "Limbă", cmbLang);
            AddFilter(row2, "Nr.", cmbCount);
            AddFilter(row2, "Surse", cmbSources);
            Stack(search, row1, row2);

            // --- detalii (dreapta)
            var detail = new Card { Dock = DockStyle.Right, Width = S(320), Padding = new Padding(S(20), S(18), S(20), S(18)) };
            BuildDetailCard(detail);

            // --- rezultate
            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblResults = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, Text = "Rezultate", UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            // „Ai vrut să scrii…?” / „caută exact ce am scris”
            lnkSuggest = new LinkLabel { Dock = DockStyle.Right, AutoSize = true, Font = Theme.UI, TextAlign = ContentAlignment.MiddleRight, Visible = false, BackColor = Theme.Surface,
                                         LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, VisitedLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, UseMnemonic = false,
                                         Padding = new Padding(0, S(7), 0, 0) };
            themeHooks.Add(() => { lnkSuggest.LinkColor = lnkSuggest.VisitedLinkColor = Theme.Accent; lnkSuggest.ActiveLinkColor = Theme.Accent2; lnkSuggest.BackColor = Theme.Surface; });
            lnkSuggest.LinkClicked += async (s, e) =>
            {
                if (suggestQuery == null) return;
                txtQuery.Text = suggestQuery;
                await DoSearchAsync(suggestQuery, false);
            };
            Stack(resBar, lnkSuggest, lblResults);
            lvBooks = new DarkListView { FillColumn = 0 };
            foreach (var c in new object[] { "Titlu", 300, "Autor(i)", 160, "An", 56, "Limbă", 74, "Mărime", 76, "Format", 78, "Sursă", 118 })
                if (c is string) lvBooks.Columns.Add((string)c); else lvBooks.Columns[lvBooks.Columns.Count - 1].Width = S((int)c);
            lvBooks.CustomCell = e =>
            {
                if (string.IsNullOrEmpty(e.SubItem.Text)) return false;
                if (e.ColumnIndex == 5) { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text.ToUpperInvariant(), FormatColor(e.SubItem.Text)); return true; }
                if (e.ColumnIndex == 6) { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, SourceColor(e.SubItem.Text)); return true; }
                return false;
            };
            lvBooks.DoubleClick += (s, e) => DownloadSelectedBooks();
            lvBooks.SelectedIndexChanged += (s, e) => UpdateBookInfo();
            lvBooks.ColumnClick += (s, e) => SortBooks(e.Column);
            lvBooks.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) DownloadSelectedBooks(); };
            lvBooks.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă", (Action)DownloadSelectedBooks },
                new object[] { "Arată linkurile de descărcare", (Action)ShowLinks },
                new object[] { "Deschide pagina de descărcare în browser", (Action)(() => OpenBookPage(true)) },
                new object[] { "Deschide detaliile în browser", (Action)(() => OpenBookPage(false)) },
                null,
                new object[] { "Verifică disponibilitatea în librării și anticariate", (Action)CheckSelectedInStores },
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
            Stack(body, detail, Gap(DockStyle.Right, 16), listCard);

            Stack(page, header, search, Gap(DockStyle.Top, 16), body);
            UpdateBookInfo();
            return page;
        }

        static DarkCombo Combo(IEnumerable<string> items, int width)
        {
            var c = new DarkCombo { Width = S(width), Margin = new Padding(0, 0, S(16), 0) };
            c.Items.AddRange(items.Cast<object>().ToArray());
            c.SelectedIndex = 0;
            c.DropDownWidth = Math.Max(c.Width, S(200));
            return c;
        }

        static void AddFilter(FlowLayoutPanel row, string caption, Control c)
        {
            var l = Caption(caption);
            l.Margin = new Padding(0, S(8), S(6), 0);
            row.Controls.Add(l);
            row.Controls.Add(c);
        }

        static Color SourceColor(string source)
        {
            switch (source)
            {
                case "Sci-Hub": return Theme.Accent2;
                case "MotW": case "Memory of the World": return Theme.Success;
                case "Randombook": return Theme.Warning;
                case "Anna's Archive": return Theme.Hex(0xFB7185);
                case "archive.org": case "Internet Archive": return Theme.Hex(0x60A5FA);
                default: return Theme.Accent;
            }
        }

        ContextMenuStrip DarkMenu(params object[][] items)
        {
            var m = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface2, ForeColor = Theme.Text, Font = Theme.UI, ShowImageMargin = false };
            menus.Add(m);
            foreach (var it in items)
            {
                if (it == null) { m.Items.Add(new ToolStripSeparator()); continue; }
                var action = (Action)it[1];
                var mi = new ToolStripMenuItem((string)it[0]) { ForeColor = Theme.Text, Padding = new Padding(S(4), S(3), S(4), S(3)) };
                mi.Click += (s, e) => action();
                m.Items.Add(mi);
            }
            return m;
        }

        static Color FormatColor(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case "pdf": return Theme.Hex(0xFB7185);
                case "epub": return Theme.Success;
                case "mobi": case "azw3": case "azw": return Theme.Warning;
                case "djvu": return Theme.Accent2;
                case "fb2": return Theme.Hex(0x60A5FA);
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
            Stack(emptyWrap, emptyIcon, detailEmpty);

            detailBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
            var tag = Caption("Detalii carte");
            var tagP = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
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
            dLinks.Click += (s, e) => ShowLinks();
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
            await DoSearchAsync(txtQuery.Text.Trim(), true);
        }

        /// <summary>Rezultatele unei căutări în toate sursele alese.</summary>
        class SearchRun
        {
            public List<Book> Books = new List<Book>();
            public List<string> Parts = new List<string>(), Errors = new List<string>();
            public string Mirror;
        }

        /// <summary>
        /// Caută în toate sursele alese, în paralel. onProgress primește rezultatele adunate până acum și sursele
        /// încă în așteptare, după fiecare sursă care termină: LibGen răspunde uneori în 20–30 s la căutări noi,
        /// iar rezultatele celorlalte surse nu trebuie să-l aștepte.
        /// </summary>
        async Task<SearchRun> SearchAllSources(string q, string columns, string topics, int count, int level, CancellationToken ct,
                                               Action<SearchRun, List<string>> onProgress)
        {
            // o sursă care nu răspunde nu ține căutarea pe loc: după limita ei e trecută la erori
            var lgTask = Capped(LibGen.Search(q, columns, topics, count, ct), 45, ct);
            var extra = new List<KeyValuePair<string, Task<List<Book>>>>();
            if (level >= 1) extra.Add(new KeyValuePair<string, Task<List<Book>>>("MotW", Capped(Sources.SearchMotw(q, columns, ct), 25, ct)));
            if (level >= 2) extra.Add(new KeyValuePair<string, Task<List<Book>>>("Randombook", Capped(Sources.SearchRandombook(q, topics, ct), 25, ct)));
            if (level >= 3) extra.Add(new KeyValuePair<string, Task<List<Book>>>("archive.org", Capped(Sources.SearchArchive(q, columns, count, ct), 25, ct)));
            if (level >= 4) extra.Add(new KeyValuePair<string, Task<List<Book>>>("Anna's", Capped(Sources.SearchAnna(q, ct), 30, ct)));

            var names = new Dictionary<Task, string> { { lgTask, "LibGen" } };
            foreach (var kv in extra) names[kv.Value] = kv.Key;
            var pending = names.Keys.ToList();

            // rezultatele surselor terminate; LibGen primele, apoi celelalte în ordinea fixă
            Func<SearchRun> build = () =>
            {
                var run = new SearchRun();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (lgTask.IsCompleted)
                {
                    if (lgTask.Status == TaskStatus.RanToCompletion)
                    {
                        run.Mirror = lgTask.Result.Mirror;
                        foreach (var b in lgTask.Result.Books) if (seen.Add(b.Id)) run.Books.Add(b);
                        run.Parts.Add("LibGen " + lgTask.Result.Books.Count);
                    }
                    else run.Errors.Add("LibGen: " + TaskError(lgTask));
                }
                foreach (var kv in extra)
                {
                    if (!kv.Value.IsCompleted) continue;
                    if (kv.Value.Status != TaskStatus.RanToCompletion) { run.Errors.Add(kv.Key + ": " + TaskError(kv.Value)); continue; }
                    if (kv.Value.Result == null) continue;
                    int added = 0;
                    foreach (var b in kv.Value.Result.Take(count)) if (seen.Add(b.Id)) { run.Books.Add(b); added++; }
                    run.Parts.Add(kv.Key + " " + added);
                }
                return run;
            };

            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                ct.ThrowIfCancellationRequested();
                if (pending.Count > 0 && onProgress != null) onProgress(build(), pending.Select(p => names[p]).ToList());
            }
            var final = build();
            if (final.Books.Count == 0 && final.Parts.Count == 0)
                throw new Exception(string.Join("\n", final.Errors));
            return final;
        }

        static async Task<T> Capped<T>(Task<T> task, int seconds, CancellationToken ct)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds), ct)) == task) return await task;
            ct.ThrowIfCancellationRequested();
            var ignore = task.ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new TimeoutException("nu a răspuns în " + seconds + " s");
        }

        /// <summary>Afișează rezultatele parțiale fără să piardă cartea selectată de utilizator.</summary>
        void ShowPartial(string q, SearchRun run, List<string> waiting)
        {
            if (run.Books.Count == 0)
            {
                lblResults.Text = "Se caută „" + q + "”  ·  se așteaptă " + string.Join(", ", waiting) + "…";
                return;
            }
            var selected = new HashSet<string>(SelectedBooks().Select(b => b.Id));
            lastResults = run.Books;
            ShowResults();
            if (selected.Count > 0)
                foreach (ListViewItem it in lvBooks.Items) it.Selected = selected.Contains(((Book)it.Tag).Id);
            lblResults.Text = (run.Books.Count > 0 ? run.Books.Count + " rezultate până acum pentru „" + q + "”" : "Se caută „" + q + "”") +
                              "  ·  se așteaptă " + string.Join(", ", waiting) + "…";
        }

        /// <param name="allowCorrection">Dacă nu e niciun rezultat, caută o variantă corectată („Liebniz” → „Leibniz”).</param>
        async Task DoSearchAsync(string q, bool allowCorrection)
        {
            if (q.Length == 0) { txtQuery.Box.Focus(); return; }
            if (searchCts != null) searchCts.Cancel();
            searchCts = new CancellationTokenSource();
            var ct = searchCts.Token;

            string columns = LibGen.Columns[cmbColumn.SelectedIndex][1];
            string topics = LibGen.Topics[cmbTopic.SelectedIndex][1];
            int count = new[] { 25, 50, 100 }[cmbCount.SelectedIndex];
            if (cmbLang.SelectedIndex > 0) count = 100;   // filtrul de limbă elimină o parte din rezultate
            int level = cmbSources.SelectedIndex;   // 0 LibGen, 1 +MotW, 2 +Randombook, 3 +archive.org, 4 +Anna's Archive

            btnSearch.Enabled = false;
            btnSearch.Text = "Caut…";
            UseWaitCursor = true;
            lnkSuggest.Visible = false;
            suggestQuery = null;
            lblResults.Text = "Se caută „" + q + "” …";
            if (!lvBooks.Visible) booksEmpty.Text = level == 0 ? "Se caută pe oglinzile LibGen…" : "Se caută pe LibGen și pe celelalte surse…";
            SetStatus("Caut „" + q + "”…");
            var sw = Stopwatch.StartNew();
            try
            {
                var run = await SearchAllSources(q, columns, topics, count, level, ct, (part, waiting) => ShowPartial(q, part, waiting));
                string shown = q, suggestion = null;
                if (run.Books.Count == 0 && allowCorrection)
                {
                    // niciun rezultat: poate termenul e scris greșit
                    lblResults.Text = "Niciun rezultat pentru „" + q + "”; caut o variantă corectată…";
                    suggestion = await Spelling.SuggestAsync(q, ct);
                    if (suggestion != null)
                    {
                        SetStatus("Caut „" + suggestion + "”…");
                        var sugg = suggestion;
                        var second = await SearchAllSources(suggestion, columns, topics, count, level, ct, (part, waiting) => ShowPartial(sugg, part, waiting));
                        if (second.Books.Count > 0) { run = second; shown = suggestion; }
                    }
                }
                if (ct.IsCancellationRequested) return;

                var selected = new HashSet<string>(SelectedBooks().Select(b => b.Id));
                lastResults = run.Books;
                ShowResults();
                if (selected.Count > 0)
                    foreach (ListViewItem it in lvBooks.Items) it.Selected = selected.Contains(((Book)it.Tag).Id);
                UpdateNetworkDots();
                string info = run.Books.Count + " rezultate" + (shown != q ? " pentru „" + shown + "”" : "") + "  ·  " + string.Join(", ", run.Parts) +
                              (run.Mirror != null ? "  ·  " + run.Mirror : "") + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                lblResults.Text = run.Books.Count == 0 ? "Niciun rezultat pentru „" + q + "”" : info;
                if (shown != q)
                {
                    // am căutat varianta corectată: utilizatorul poate reveni la ce a scris
                    lnkSuggest.Text = "Ai scris „" + q + "”: caută exact așa";
                    suggestQuery = q;
                    lnkSuggest.Visible = true;
                }
                else if (suggestion != null)
                {
                    lnkSuggest.Text = "Ai vrut să scrii „" + suggestion + "”?";
                    suggestQuery = suggestion;
                    lnkSuggest.Visible = true;
                }
                SetStatus((run.Books.Count == 0 ? "Niciun rezultat." : "Căutare terminată: " + info) + (run.Errors.Count > 0 ? "   (" + string.Join("; ", run.Errors) + ")" : ""));
                if (lvBooks.Items.Count > 0 && lvBooks.SelectedItems.Count == 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lblResults.Text = "Căutarea a eșuat";
                SetStatus("Căutarea a eșuat.");
                MessageBox.Show(this, ex.Message + "\n\nÎncearcă „Actualizează” în pagina Oglinzi.", "Căutare eșuată",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    btnSearch.Enabled = true;
                    btnSearch.Text = "Caută";
                    UseWaitCursor = false;
                }
            }
        }

        void ShowResults()
        {
            string ext = cmbExt.SelectedIndex <= 0 ? null : (string)cmbExt.SelectedItem;
            lvBooks.BeginUpdate();
            lvBooks.Items.Clear();
            int lang = cmbLang.SelectedIndex;
            foreach (var b in lastResults)
            {
                if (ext != null && !string.Equals(b.FileType, ext, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Languages.Matches(b.Language, lang)) continue;
                var it = new ListViewItem(new[]
                {
                    b.Title, b.AuthorsText, b.Year.HasValue ? b.Year.Value.ToString() : "", b.Language,
                    b.FileSize, b.FileType, ShortSource(b.Source)
                });
                it.Tag = b;
                lvBooks.Items.Add(it);
            }
            lvBooks.EndUpdate();
            lvBooks.Visible = lvBooks.Items.Count > 0;
            booksEmpty.Visible = !lvBooks.Visible;
            if (!lvBooks.Visible)
                booksEmpty.Text = lastResults.Count == 0 ? "Niciun rezultat.\nÎncearcă alt termen sau altă colecție."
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
                case 3: key = b => b.Language; break;
                case 4: key = b => ParseSize(b.FileSize); break;
                case 5: key = b => b.FileType; break;
                case 6: key = b => b.Source; break;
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
                dLang.Text = string.IsNullOrEmpty(b.Language) ? "—" : b.Language;
                dFormat.Text = string.IsNullOrEmpty(b.FileType) ? "—" : b.FileType.ToUpperInvariant();
                dFormat.ForeColor = FormatColor(b.FileType);
                dSize.Text = string.IsNullOrEmpty(b.FileSize) ? "—" : b.FileSize;
                dPublisher.Text = string.IsNullOrEmpty(b.Publisher) ? "—" : b.Publisher;
                dMd5.Text = (b.HasMd5 ? "MD5  " + b.Id : ShortSource(b.Source) + "  ·  ID " + b.Id) + "\nSursă: " + b.Source;
                dMetaRows.Visible = true;
                dDownload.Text = "Descarcă";
                dLinks.Enabled = dOpen.Enabled = dCopy.Enabled = true;
            }
            else
            {
                dTitle.Text = sel.Count + " cărți selectate";
                dAuthors.Text = string.Join(", ", sel.Select(b => b.FileType).Where(x => !string.IsNullOrEmpty(x)).Distinct().Select(x => x.ToUpperInvariant()));
                dMd5.Text = "Toate vor fi puse în coada de descărcare.";
                dMetaRows.Visible = false;
                dDownload.Text = "Descarcă toate (" + sel.Count + ")";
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
                if (url != null) OpenUrl(url);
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
                Resolve = async (it, ct) =>
                {
                    var links = await Sources.ResolveAll(b, ct).ConfigureAwait(false);
                    if (!alternative && links.BrowserPages.Count > 0) it.BrowserFallback = links.BrowserPages[0];
                    foreach (var n in links.Notes) it.Log(n);
                    return links.Urls;
                }
            };
        }

        void DownloadSelectedBooks()
        {
            var sel = SelectedBooks();
            if (sel.Count == 0) return;
            var pool = lastResults.ToList();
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
                };
                item.Sources.Add(MakeSource(book, false));
                // dacă fișierul cerut nu se poate lua de nicăieri, aplicația încearcă alte fișiere ale aceleiași cărți
                foreach (var alt in Sources.Equivalents(book, pool)) item.Sources.Add(MakeSource(alt, true));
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
            UseWaitCursor = true;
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
                SetStatus("Gata.");
            }
            catch (Exception ex)
            {
                SetStatus("Nu am găsit linkuri.");
                MessageBox.Show(this, ex.Message, "Linkuri", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { UseWaitCursor = false; }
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

        // ================================================================ pagina Disponibilitate (librării, anticariate)
        static readonly Dictionary<string, string> CatShort = new Dictionary<string, string>
        {
            { StoreCatalog.AntRo, "Anticariate RO" }, { StoreCatalog.LibRo, "Librării RO" }, { StoreCatalog.EdRo, "Edituri RO" },
            { StoreCatalog.NewWorld, "Carte nouă (străinătate)" }, { StoreCatalog.UsedWorld, "Anticariate (străinătate)" },
            { StoreCatalog.Digital, "Biblioteci digitale" },
        };

        static string CatName(string cat)
        {
            string s;
            return CatShort.TryGetValue(cat ?? "", out s) ? s : cat;
        }

        string storeQuery = "", storeLoadError;
        int storeSortCol = -1;
        bool storeSortAsc = true;

        Panel BuildStoresPage()
        {
            Panel header;
            var page = NewPage("Disponibilitate", "Verifică dacă o carte se găsește în anticariatele și librăriile din România, în marile librării din străinătate și în biblioteci digitale.", out header);

            var search = new Card { Dock = DockStyle.Top, Height = S(146), Glow = true, Padding = new Padding(S(16), S(16), S(16), S(8)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtStoreQuery = new InputBox(GShop, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtStoreQuery.Box.Font = Theme.Input;
            Theme.Cue(txtStoreQuery.Box, "Titlu și autor (ex.: Enigma Otiliei Călinescu) sau ISBN …");
            txtStoreQuery.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoStoreSearch(true); } };
            btnStoreSearch = new NeonButton("Verifică", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnStoreSearch.Fit();
            btnStoreSearch.Click += (s, e) => DoStoreSearch(false);
            Stack(row1, btnStoreSearch, Gap(DockStyle.Right, 10), txtStoreQuery);

            storeFilters = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(78), BackColor = Theme.Surface, WrapContents = true, Padding = new Padding(0, S(8), 0, 0) };
            var off = new HashSet<string>((settings.StoreCategories ?? "").Split(';').Where(x => x.Length > 0));
            foreach (var cat in StoreCatalog.Categories)
            {
                var t = new ToggleSwitch(CatName(cat)) { Checked = !off.Contains(cat), Tag = cat, Margin = new Padding(0, S(2), S(18), S(2)) };
                t.CheckedChanged += (s, e) => SaveStoreCategories();
                storeCats.Add(t);
                storeFilters.Controls.Add(t);
            }
            Stack(search, row1, storeFilters);

            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            var bEdit = new NeonButton("Editează lista de magazine", GStore, ButtonKind.Secondary);
            bEdit.Click += (s, e) => EditStoreList();
            var bReload = new NeonButton("Reîncarcă lista", GRefresh, ButtonKind.Ghost);
            bReload.Click += (s, e) =>
            {
                storeCatalog = null;
                UpdateStoreCount();
                SetStatus(storeLoadError ?? "Lista de magazine reîncărcată: " + Catalog().Count + " magazine.");
            };
            var bBlocked = new NeonButton("Deschide în browser magazinele blocate", GOpen, ButtonKind.Ghost);
            bBlocked.Click += (s, e) => OpenStoreResults(NeedsBrowser);
            tools.Controls.AddRange(new Control[] { bEdit, bReload, bBlocked });

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblStoresSummary = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            resBar.Controls.Add(lblStoresSummary);
            lvStores = new DarkListView { FillColumn = 3 };
            foreach (var c in new object[] { "Magazin", 175, "Categorie", 170, "Stare", 150, "Rezultat", 300, "Preț", 110, "Potriviri", 82 })
                if (c is string) lvStores.Columns.Add((string)c); else lvStores.Columns[lvStores.Columns.Count - 1].Width = S((int)c);
            lvStores.CustomCell = e =>
            {
                var r = e.Item.Tag as StoreResult;
                if (r == null || e.ColumnIndex != 2) return false;
                Color col;
                string t = StoreStatusText(r, out col);
                DarkListView.Pill(e.Graphics, e.Bounds, t, col);
                return true;
            };
            lvStores.DoubleClick += (s, e) => OpenSelectedStore(false);
            lvStores.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenSelectedStore(false); };
            lvStores.ColumnClick += (s, e) => SortStores(e.Column);
            lvStores.ContextMenuStrip = DarkMenu(
                new object[] { "Deschide rezultatul găsit", (Action)(() => OpenSelectedStore(false)) },
                new object[] { "Deschide pagina de căutare a magazinului", (Action)(() => OpenSelectedStore(true)) },
                new object[] { "Arată toate potrivirile", (Action)ShowStoreHits },
                null,
                new object[] { "Deschide în browser magazinele blocate și cele de verificat", (Action)(() => OpenStoreResults(NeedsBrowser)) },
                new object[] { "Deschide toate rezultatele disponibile", (Action)(() => OpenStoreResults(r => r.Available)) },
                new object[] { "Copiază lista (pentru Excel)", (Action)CopyStoreResults });
            storesEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Scrie titlul și autorul (sau ISBN-ul) și apasă Verifică.\nAplicația caută în paralel în toate magazinele din categoriile bifate.\n\n" +
                       "Site-urile cu verificare anti-bot apar ca „blocat” și se pot deschide în browser cu un clic."
            };
            Stack(listCard, resBar, storesEmpty, lvStores);
            lvStores.Visible = false;

            Stack(page, header, search, Gap(DockStyle.Top, 12), tools, Gap(DockStyle.Top, 10), listCard);
            UpdateStoreCount();
            return page;
        }

        List<Store> Catalog()
        {
            if (storeCatalog == null)
            {
                storeLoadError = null;
                try { storeCatalog = StoreCatalog.Load(); }
                catch (Exception ex) { storeCatalog = new List<Store>(); storeLoadError = "Nu am putut citi lista de magazine: " + ex.Message; }
            }
            return storeCatalog;
        }

        List<Store> ActiveStores()
        {
            var on = new HashSet<string>(storeCats.Where(t => t.Checked).Select(t => (string)t.Tag));
            return Catalog().Where(s => s.Enabled && (on.Contains(s.Category) || !StoreCatalog.Categories.Contains(s.Category))).ToList();
        }

        void SaveStoreCategories()
        {
            settings.StoreCategories = string.Join(";", storeCats.Where(t => !t.Checked).Select(t => (string)t.Tag));
            settings.Save();
            UpdateStoreCount();
        }

        void UpdateStoreCount()
        {
            if (storeCts != null) return;
            if (lvStores.Items.Count > 0 && storeQuery.Length > 0) return;   // rămâne rezumatul ultimei căutări
            lblStoresSummary.Text = storeLoadError ?? (ActiveStores().Count + " magazine în categoriile bifate  ·  " + Catalog().Count(s => s.Enabled) + " în listă");
        }

        static bool NeedsBrowser(StoreResult r)
        {
            return r.Status == StoreStatus.Blocked || r.Status == StoreStatus.BrowserOnly || r.Status == StoreStatus.Unverifiable;
        }

        static int StatusRank(StoreResult r)
        {
            if (r == null) return 9;
            switch (r.Status)
            {
                case StoreStatus.Found: return r.Available ? 0 : 1;
                case StoreStatus.Unverifiable: return 2;
                case StoreStatus.BrowserOnly: return 3;
                case StoreStatus.Blocked: return 4;
                case StoreStatus.NotFound: return 5;
                case StoreStatus.Error: return 6;
                default: return 7;
            }
        }

        static string StoreStatusText(StoreResult r, out Color c)
        {
            switch (r.Status)
            {
                case StoreStatus.Found:
                    if (r.Available) { c = Theme.Success; return "DISPONIBIL"; }
                    c = Theme.Warning; return "STOC EPUIZAT";
                case StoreStatus.NotFound: c = Theme.Muted; return "NU ARE";
                case StoreStatus.Blocked: c = Theme.Hex(0xFB923C); return "BLOCAT → BROWSER";
                case StoreStatus.Unverifiable: c = Theme.Accent2; return "DE VERIFICAT";
                case StoreStatus.BrowserOnly: c = Theme.Accent2; return "DOAR ÎN BROWSER";
                case StoreStatus.Error: c = Theme.Danger; return "EROARE";
                default: c = Theme.Accent; return "SE CAUTĂ…";
            }
        }

        async void DoStoreSearch(bool restart)
        {
            if (storeCts != null)
            {
                storeCts.Cancel();
                if (!restart) return;   // butonul „Oprește”
            }
            string q = txtStoreQuery.Text.Trim();
            if (q.Length == 0) { txtStoreQuery.Box.Focus(); return; }
            var stores = ActiveStores();
            if (stores.Count == 0) { SetStatus(storeLoadError ?? "Nicio categorie de magazine bifată."); return; }

            var cts = new CancellationTokenSource();
            storeCts = cts;
            storeQuery = q;
            btnStoreSearch.Text = "Oprește";
            btnStoreSearch.Glyph = GCancel;
            var rows = new Dictionary<Store, ListViewItem>();
            lvStores.BeginUpdate();
            lvStores.Items.Clear();
            foreach (var s in stores)
            {
                var it = new ListViewItem(new[] { s.Name, CatName(s.Category), "", "se caută…", "", "" }) { Tag = new StoreResult { Store = s } };
                it.ForeColor = Theme.Muted;
                rows[s] = it;
                lvStores.Items.Add(it);
            }
            lvStores.EndUpdate();
            lvStores.Visible = true;
            storesEmpty.Visible = false;
            lvStores.FitColumn();
            var sw = Stopwatch.StartNew();
            int done = 0;
            UpdateStoreSummary(stores.Count, done, sw, false);
            SetStatus("Verific „" + q + "” în " + stores.Count + " magazine…");
            try
            {
                await StoreSearch.SearchAll(q, stores, res => BeginInvokeSafe(() =>
                {
                    if (storeCts != cts) return;
                    ListViewItem it;
                    if (!rows.TryGetValue(res.Store, out it) || it.ListView == null) return;
                    it.Tag = res;
                    FillStoreRow(it, res);
                    done++;
                    UpdateStoreSummary(stores.Count, done, sw, false);
                }), cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetStatus("Verificarea a eșuat: " + ex.Message); }
            finally
            {
                // rezultatele încă în coadă se aplică înaintea acestui pas (aceeași coadă de mesaje)
                BeginInvokeSafe(() =>
                {
                    if (storeCts != cts) return;
                    storeCts = null;
                    btnStoreSearch.Text = "Verifică";
                    btnStoreSearch.Glyph = GSearch;
                    foreach (ListViewItem it in lvStores.Items)
                    {
                        var r = it.Tag as StoreResult;
                        if (r != null && r.Status == StoreStatus.Pending) { r.Message = "oprit"; it.SubItems[3].Text = "oprit"; }
                    }
                    storeSortCol = 2; storeSortAsc = false;
                    SortStores(2);
                    UpdateStoreSummary(stores.Count, done, sw, true);
                    var avail = lvStores.Items.Cast<ListViewItem>().Count(i => { var r = i.Tag as StoreResult; return r != null && r.Available; });
                    SetStatus(avail > 0 ? "„" + q + "” e disponibilă în " + avail + " magazine." : "Nu am găsit „" + q + "” în stoc în magazinele care se pot verifica automat.");
                });
            }
        }

        void FillStoreRow(ListViewItem it, StoreResult r)
        {
            var best = r.Best;
            Color c;
            it.SubItems[2].Text = StoreStatusText(r, out c);
            it.SubItems[3].Text = best != null ? best.Title + (r.Hits.Count > 1 ? "   (+" + (r.Hits.Count - 1) + ")" : "") : r.Message;
            it.SubItems[4].Text = best != null ? best.Price : "";
            it.SubItems[5].Text = r.Hits.Count > 0 ? r.Hits.Count.ToString() : "";
            it.ForeColor = r.Status == StoreStatus.Found ? Theme.Text : r.Status == StoreStatus.NotFound || r.Status == StoreStatus.Error ? Theme.Muted : Theme.TextSoft;
            if (it.ListView != null) lvStores.Invalidate(it.Bounds);
        }

        void UpdateStoreSummary(int total, int done, Stopwatch sw, bool finished)
        {
            var res = lvStores.Items.Cast<ListViewItem>().Select(i => i.Tag as StoreResult).Where(r => r != null).ToList();
            int avail = res.Count(r => r.Available), found = res.Count(r => r.Status == StoreStatus.Found);
            int manual = res.Count(r => r.Status == StoreStatus.Unverifiable || r.Status == StoreStatus.BrowserOnly);
            int blocked = res.Count(r => r.Status == StoreStatus.Blocked);
            string t = (finished ? "" : "Verific " + done + " / " + total + " …   ·   ") +
                       "Disponibilă în " + avail + (avail == 1 ? " magazin" : " magazine") +
                       (found > avail ? "  ·  " + (found - avail) + " fără stoc" : "") +
                       "  ·  " + manual + " de verificat manual  ·  " + blocked + " blocate (anti-bot)" +
                       (finished ? "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s" : "");
            lblStoresSummary.Text = t;
            lblStoresSummary.ForeColor = finished && avail > 0 ? Theme.Success : Theme.TextSoft;
        }

        void SortStores(int col)
        {
            if (col != storeSortCol || lvStores.Items.Count == 0) { storeSortCol = col; storeSortAsc = true; }
            else storeSortAsc = !storeSortAsc;
            var items = lvStores.Items.Cast<ListViewItem>().ToList();
            Func<ListViewItem, IComparable> key;
            switch (col)
            {
                case 2: key = i => StatusRank(i.Tag as StoreResult); break;
                case 4: key = i => PriceValue(i.SubItems[4].Text); break;
                case 5: key = i => { var r = i.Tag as StoreResult; return r == null ? 0 : r.Hits.Count; }; break;
                case 1: key = i => Array.IndexOf(StoreCatalog.Categories, ((StoreResult)i.Tag).Store.Category); break;
                default: key = i => i.SubItems[col].Text; break;
            }
            items = (storeSortAsc ? items.OrderBy(key) : items.OrderByDescending(key))
                    .ThenBy(i => { var r = i.Tag as StoreResult; return r == null ? 99 : Array.IndexOf(StoreCatalog.Categories, r.Store.Category); })
                    .ThenBy(i => i.SubItems[0].Text).ToList();
            lvStores.BeginUpdate();
            lvStores.Items.Clear();
            lvStores.Items.AddRange(items.ToArray());
            lvStores.EndUpdate();
        }

        static double PriceValue(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"\d+(?:[.,]\d{1,2})?");
            double v;
            return m.Success && double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : double.MaxValue;
        }

        List<StoreResult> SelectedStoreResults()
        {
            return lvStores.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as StoreResult).Where(r => r != null).ToList();
        }

        string StoreSearchPage(StoreResult r)
        {
            if (!string.IsNullOrEmpty(r.SearchUrl)) return r.SearchUrl;
            return r.Store.HasTemplate ? r.Store.Build(storeQuery) : r.Store.SearchUrl;
        }

        void OpenSelectedStore(bool searchPage)
        {
            foreach (var r in SelectedStoreResults().Take(8))
                OpenUrl(!searchPage && r.Best != null ? r.Best.Url : StoreSearchPage(r));
        }

        void OpenStoreResults(Func<StoreResult, bool> which)
        {
            var list = lvStores.Items.Cast<ListViewItem>().Select(i => i.Tag as StoreResult).Where(r => r != null && which(r)).ToList();
            if (list.Count == 0) { SetStatus(storeQuery.Length == 0 ? "Fă întâi o verificare." : "Niciun magazin de deschis."); return; }
            if (list.Count > 6 && MessageBox.Show(this, "Deschid " + Math.Min(list.Count, 25) + " file în browser?", "Disponibilitate",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var r in list.Take(25)) OpenUrl(r.Available && r.Best != null ? r.Best.Url : StoreSearchPage(r));
        }

        void ShowStoreHits()
        {
            var r = SelectedStoreResults().FirstOrDefault();
            if (r == null) return;
            var lines = new List<string>();
            lines.Add(r.Store.Name + "  (" + CatName(r.Store.Category) + ")  —  căutare: „" + storeQuery + "”");
            lines.Add("Pagina de căutare: " + StoreSearchPage(r));
            if (r.Message.Length > 0) lines.Add("Notă: " + r.Message);
            lines.Add("");
            if (r.Hits.Count == 0) lines.Add("Nicio potrivire găsită automat.");
            foreach (var h in r.Hits)
            {
                lines.Add("• " + h.Title + (h.Price.Length > 0 ? "  —  " + h.Price : "") +
                          (h.InStock == true ? "  —  în stoc" : h.InStock == false ? "  —  stoc epuizat" : "") +
                          (h.Detail.Length > 0 ? "  —  " + h.Detail : ""));
                lines.Add("   " + h.Url);
            }
            ShowTextDialog("Potriviri — " + r.Store.Name, string.Join(Environment.NewLine, lines));
        }

        void CopyStoreResults()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Magazin\tCategorie\tStare\tRezultat\tPreț\tLink");
            foreach (ListViewItem it in lvStores.Items)
            {
                var r = it.Tag as StoreResult;
                if (r == null) continue;
                sb.AppendLine(string.Join("\t", it.SubItems[0].Text, it.SubItems[1].Text, it.SubItems[2].Text, it.SubItems[3].Text, it.SubItems[4].Text,
                    r.Best != null ? r.Best.Url : StoreSearchPage(r)));
            }
            if (sb.Length > 0) { Clipboard.SetText(sb.ToString()); SetStatus("Lista a fost copiată în clipboard."); }
        }

        void CheckSelectedInStores()
        {
            var b = SelectedBooks().FirstOrDefault();
            if (b == null) return;
            // titlul fără subtitlu + numele de familie al autorului dau cele mai multe potriviri în magazine
            string title = System.Text.RegularExpressions.Regex.Replace(b.Title ?? "", @"\s*[:(\[].*$", "").Trim();
            if (title.Length < 3) title = b.Title ?? "";
            string author = b.Authors.Count > 0 ? b.Authors[0] : "";
            string surname = author.Contains(",") ? author.Split(',')[0].Trim()
                : author.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            txtStoreQuery.Text = (title + " " + surname).Trim();
            ShowPage(pageStores, navStores);
            DoStoreSearch(true);
        }

        void EditStoreList()
        {
            try
            {
                Catalog();
                if (!File.Exists(StoreCatalog.FilePath)) StoreCatalog.Write(Catalog());
                Process.Start("notepad.exe", "\"" + StoreCatalog.FilePath + "\"");
                SetStatus("Format: Categorie | Nume | URL de căutare cu {q} (sau doar adresa site-ului) | opțiuni. După salvare apasă „Reîncarcă lista”.");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Lista de magazine"); }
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
            syncingTheme = true;
            try { cmbTheme.SelectedIndex = Array.IndexOf(Theme.Palettes, Theme.Current); }
            finally { syncingTheme = false; }
            ResumeLayout(true);
            foreach (var lv in new[] { lvBooks, lvStores, lvDownloads, lvMirrors, lvProviders }) lv.FitColumn();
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

            foreach (Control ch in c.Controls) Retheme(ch, cm, oldFonts, newFonts);
            c.Invalidate();
        }

        // ================================================================ pagina Articole
        Panel BuildArticlesPage()
        {
            Panel header;
            var page = NewPage("Articole științifice", "Descarcă PDF-ul unui articol după DOI, prin oglinzile Sci-Hub.", out header);

            var input = new Card { Dock = DockStyle.Top, Height = S(262), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(14)) };
            var hint = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            var hl = Caption("Identificatori — câte unul pe linie: DOI, link doi.org, link de editură sau PMID");
            hint.Controls.Add(hl);
            txtDois = new InputBox(GArticle, true) { Dock = DockStyle.Top, Height = S(138) };
            txtDois.Box.Font = Theme.Mono;
            txtDois.Box.AcceptsReturn = true;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(50), BackColor = Theme.Surface, Padding = new Padding(0, S(14), 0, 0), WrapContents = false };
            btnSciDownload = new NeonButton("Descarcă PDF", GDownload, ButtonKind.Primary);
            btnSciDownload.Click += (s, e) => SciDownload();
            btnSciInfo = new NeonButton("Info articol (Crossref)", GInfo, ButtonKind.Secondary);
            btnSciInfo.Click += (s, e) => SciInfo();
            btnSciBrowser = new NeonButton("Deschide în browser", GOpen, ButtonKind.Secondary);
            btnSciBrowser.Click += (s, e) => SciBrowser();
            var exampleBtn = new NeonButton("Exemplu", null, ButtonKind.Ghost);
            exampleBtn.Click += (s, e) => { txtDois.Text = "10.1038/nature12373"; txtDois.Box.Focus(); };
            buttons.Controls.AddRange(new Control[] { btnSciDownload, btnSciInfo, btnSciBrowser, exampleBtn });
            Stack(input, hint, txtDois, buttons);

            var logCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(14), S(16), S(16)) };
            var logHead = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Surface };
            var ll = Caption("Jurnal");
            logHead.Controls.Add(ll);
            var clear = new NeonButton("Golește", GClear, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(28) };
            clear.Click += (s, e) => txtSciLog.Text = "";
            logHead.Controls.Add(clear);
            txtSciLog = new InputBox(null, true) { Dock = DockStyle.Fill };
            txtSciLog.Box.ReadOnly = true;
            txtSciLog.Box.Font = Theme.Mono;
            txtSciLog.Box.ForeColor = Theme.TextSoft;
            Stack(logCard, logHead, Gap(DockStyle.Top, 6), txtSciLog);

            Stack(page, header, input, Gap(DockStyle.Top, 16), logCard);
            return page;
        }

        List<string> SciIds()
        {
            return txtDois.Box.Lines.Select(SciHub.NormalizeId).Where(s => s.Length > 0).Distinct().ToList();
        }

        void SciLog(string line)
        {
            txtSciLog.Box.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "]  " + line + Environment.NewLine);
        }

        void SciDownload()
        {
            var ids = SciIds();
            if (ids.Count == 0) { txtDois.Box.Focus(); return; }
            foreach (var id0 in ids)
            {
                string id = id0;
                var item = new DownloadItem
                {
                    Name = SciHub.FileNameFor(id, null),
                    Source = "Sci-Hub",
                    Folder = settings.DownloadFolder,
                    ExpectPdf = true,
                };
                item.GetCandidates = async (it, ct) =>
                {
                    it.Detail = "Caut metadatele (Crossref)…"; it.Notify();
                    var meta = await SciHub.GetMeta(id, ct).ConfigureAwait(false);
                    if (meta != null)
                    {
                        it.Name = SciHub.FileNameFor(id, meta);
                        BeginInvokeSafe(() => SciLog(id + "  →  " + meta.Describe()));
                    }
                    it.Detail = "Caut PDF-ul pe Sci-Hub…"; it.Notify();
                    var res = await SciHub.Resolve(id, ct).ConfigureAwait(false);
                    it.BrowserFallback = res.BrowserFallback ?? res.PageUrl;
                    if (res.PdfUrl == null)
                    {
                        BeginInvokeSafe(() => SciLog(id + ": PDF negăsit. " + string.Join(" | ", res.Attempts)));
                        throw new Exception("PDF negăsit pe nicio oglindă Sci-Hub");
                    }
                    BeginInvokeSafe(() => SciLog(id + ": PDF găsit pe " + res.Mirror));
                    return new List<string> { res.PdfUrl };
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
            if (ids.Count == 0) { txtDois.Box.Focus(); return; }
            btnSciInfo.Enabled = false;
            try
            {
                foreach (var id in ids)
                {
                    if (!SciHub.IsDoi(id)) { SciLog(id + ": Crossref acceptă doar DOI."); continue; }
                    var meta = await SciHub.GetMeta(id, CancellationToken.None);
                    SciLog(id + ": " + (meta == null ? "nu am găsit metadate la Crossref." : meta.Describe()));
                }
            }
            finally { btnSciInfo.Enabled = true; }
        }

        void SciBrowser()
        {
            var ids = SciIds();
            if (ids.Count == 0) { txtDois.Box.Focus(); return; }
            string mirror = Mirrors.OrderedSciHub().First();
            foreach (var id in ids.Take(5)) OpenUrl("https://" + mirror + "/" + id);
        }

        // ================================================================ pagina Descărcări
        Panel BuildDownloadsPage()
        {
            Panel header;
            var page = NewPage("Descărcări", "Coada de descărcare. Fișierele se salvează în folderul ales în Setări.", out header);

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            var bOpen = new NeonButton("Deschide fișierul", GFile, ButtonKind.Primary);
            bOpen.Click += (s, e) => OpenSelectedFile();
            var bFolder = new NeonButton("Folderul", GFolder, ButtonKind.Secondary);
            bFolder.Click += (s, e) => OpenFolder();
            var bManual = new NeonButton("Descarcă manual din browser", GOpen, ButtonKind.Secondary);
            bManual.Click += (s, e) => { foreach (var d in SelectedDownloads().Where(x => x.BrowserFallback != null).Take(5)) OpenUrl(d.BrowserFallback); };
            var bCancel = new NeonButton("Anulează", GCancel, ButtonKind.Danger);
            bCancel.Click += (s, e) => { foreach (var d in SelectedDownloads()) d.Cts.Cancel(); };
            var bLog = new NeonButton("Jurnal", GLog, ButtonKind.Secondary);
            bLog.Click += (s, e) => ShowDownloadLog();
            var bClear = new NeonButton("Curăță terminate", GClear, ButtonKind.Ghost);
            bClear.Click += (s, e) =>
            {
                foreach (ListViewItem it in lvDownloads.Items.Cast<ListViewItem>().ToList())
                    if (((DownloadItem)it.Tag).Finished) lvDownloads.Items.Remove(it);
                UpdateDownloadsBadge();
            };
            toolbar.Controls.AddRange(new Control[] { bOpen, bFolder, bManual, bLog, bCancel, bClear });

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            lvDownloads = new DarkListView { FillColumn = 0 };
            foreach (var c in new object[] { "Fișier", 300, "Sursă", 95, "Mărime", 85, "Progres", 170, "Stare", 250 })
                if (c is string) lvDownloads.Columns.Add((string)c); else lvDownloads.Columns[lvDownloads.Columns.Count - 1].Width = S((int)c);
            lvDownloads.CustomCell = DrawDownloadCell;
            lvDownloads.DoubleClick += (s, e) => OpenSelectedFile();
            lvDownloads.ContextMenuStrip = DarkMenu(
                new object[] { "Deschide fișierul", (Action)OpenSelectedFile },
                new object[] { "Arată în folder", (Action)OpenFolder },
                new object[] { "Descarcă manual din browser", (Action)(() => { foreach (var d in SelectedDownloads().Where(x => x.BrowserFallback != null).Take(5)) OpenUrl(d.BrowserFallback); }) },
                new object[] { "Jurnalul descărcării (linkuri încercate, viteze)", (Action)ShowDownloadLog },
                null,
                new object[] { "Anulează", (Action)(() => { foreach (var d in SelectedDownloads()) d.Cts.Cancel(); }) });
            downloadsEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter,
                Text = "Nicio descărcare încă.\nCaută o carte sau lipește un DOI ca să începi."
            };
            Stack(listCard, downloadsEmpty, lvDownloads);
            lvDownloads.Visible = false;

            Stack(page, header, toolbar, Gap(DockStyle.Top, 14), listCard);
            return page;
        }

        bool DrawDownloadCell(DrawListViewSubItemEventArgs e)
        {
            var d = e.Item.Tag as DownloadItem;
            if (d == null) return false;
            var g = e.Graphics;
            if (e.ColumnIndex == 3)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float frac = d.State == DownloadState.Done ? 1f : d.Total > 0 ? Math.Min(1f, (float)d.Received / d.Total) : (d.State == DownloadState.Downloading ? 0.08f : 0f);
                var track = new RectangleF(e.Bounds.X + S(10), e.Bounds.Y + (e.Bounds.Height - S(6)) / 2f, Math.Max(10, e.Bounds.Width - S(70)), S(6));
                using (var path = Theme.Round(track, S(3))) using (var b = new SolidBrush(Theme.Surface2)) g.FillPath(b, path);
                if (frac > 0)
                {
                    var fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * frac), track.Height);
                    using (var path = Theme.Round(fill, S(3)))
                    {
                        Brush b = d.State == DownloadState.Done ? new SolidBrush(Theme.Success)
                            : d.State == DownloadState.Failed ? new SolidBrush(Theme.Danger)
                            : d.State == DownloadState.Canceled ? new SolidBrush(Theme.Muted)
                            : (Brush)Theme.AccentBrush(track, 1f);
                        using (b) g.FillPath(b, path);
                    }
                }
                string txt = d.ProgressText;
                if (txt.Length == 0 && d.State == DownloadState.Failed) txt = "—";
                TextRenderer.DrawText(g, txt, Theme.SmallBold, new Rectangle((int)track.Right + S(8), e.Bounds.Y, S(60), e.Bounds.Height), Theme.TextSoft,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                return true;
            }
            if (e.ColumnIndex == 4)
            {
                Color c; string glyph;
                switch (d.State)
                {
                    case DownloadState.Done: c = Theme.Success; glyph = GCheck; break;
                    case DownloadState.Failed: c = Theme.Danger; glyph = GWarn; break;
                    case DownloadState.Canceled: c = Theme.Muted; glyph = GCancel; break;
                    case DownloadState.Downloading: c = Theme.Accent; glyph = GDownload; break;
                    default: c = Theme.Warning; glyph = GPulse; break;
                }
                TextRenderer.DrawText(g, glyph, Theme.Icons, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, S(18), e.Bounds.Height), c,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, d.StateText, Theme.UI, new Rectangle(e.Bounds.X + S(34), e.Bounds.Y, e.Bounds.Width - S(38), e.Bounds.Height), c,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return true;
            }
            if (e.ColumnIndex == 1)
            {
                DarkListView.Pill(g, e.Bounds, d.Source, SourceColor(d.Source));
                return true;
            }
            return false;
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
            var lvi = new ListViewItem(new[] { item.Name, item.Source, "", "", item.StateText }) { Tag = item };
            item.Tag = lvi;
            lvDownloads.Items.Insert(0, lvi);
            lvDownloads.Visible = true;
            downloadsEmpty.Visible = false;
            item.Changed += d => BeginInvokeSafe(() => RefreshDownloadRow(d));
            DownloadManager.Enqueue(item);
            UpdateDownloadsBadge();
        }

        void RefreshDownloadRow(DownloadItem d)
        {
            var lvi = d.Tag as ListViewItem;
            if (lvi == null || lvi.ListView == null) return;
            lvi.SubItems[0].Text = d.FilePath != null ? Path.GetFileName(d.FilePath) : d.Name;
            lvi.SubItems[2].Text = d.Total > 0 ? DownloadItem.FormatSize(d.Total) : (d.State == DownloadState.Done ? DownloadItem.FormatSize(d.Received) : "");
            lvi.SubItems[3].Text = d.ProgressText;
            lvi.SubItems[4].Text = d.StateText;
            lvDownloads.Invalidate(lvi.Bounds);
            UpdateDownloadsBadge();
        }

        void UpdateDownloadsBadge()
        {
            int active = lvDownloads.Items.Cast<ListViewItem>().Count(i => !((DownloadItem)i.Tag).Finished);
            navDownloads.Badge = active > 0 ? active.ToString() : null;
            navDownloads.Invalidate();
            bool any = lvDownloads.Items.Count > 0;
            lvDownloads.Visible = any;
            downloadsEmpty.Visible = !any;
        }

        void OnDownloadFinished(DownloadItem d)
        {
            RefreshDownloadRow(d);
            if (d.State == DownloadState.Done)
            {
                SetStatus("Descărcat: " + Path.GetFileName(d.FilePath));
                ShowToast(GCheck, Theme.Success, "Descărcare terminată", Path.GetFileName(d.FilePath) + "  ·  clic pentru a deschide", d.FilePath);
            }
            else if (d.State == DownloadState.Failed)
            {
                SetStatus("Descărcarea a eșuat: " + d.Name);
                if (d.BrowserFallback != null && settings.OpenBrowserOnFailure) OpenUrl(d.BrowserFallback);
                else if (d.BrowserFallback != null)
                {
                    var r = MessageBox.Show(this,
                        "Descărcarea automată a eșuat pentru:\n" + d.Name + "\n\nMotiv: " + d.Detail +
                        "\n\nSite-ul poate fi suprasolicitat sau poate cere o verificare făcută de un om. Deschid pagina în browser ca să descarci manual?",
                        "Descărcare eșuată", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) OpenUrl(d.BrowserFallback);
                }
            }
        }

        List<DownloadItem> SelectedDownloads()
        {
            return lvDownloads.SelectedItems.Cast<ListViewItem>().Select(i => (DownloadItem)i.Tag).ToList();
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
                if (d != null) Process.Start("explorer.exe", "/select,\"" + d.FilePath + "\"");
                else
                {
                    Directory.CreateDirectory(settings.DownloadFolder);
                    Process.Start("explorer.exe", "\"" + settings.DownloadFolder + "\"");
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        // ================================================================ pagina Oglinzi
        Panel BuildMirrorsPage()
        {
            Panel header;
            var page = NewPage("Oglinzi și provideri", "Starea bibliotecilor de pe open-slum.org și vitezele de descărcare învățate de aplicație.", out header);

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            btnRefreshMirrors = new NeonButton("Actualizează de pe open-slum", GRefresh, ButtonKind.Primary);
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
                                           new object[] { "DEGRADED", Theme.Hex(0xFB923C), "probleme parțiale" }, new object[] { "DOWN", Theme.Danger, "căzut" } })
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
            foreach (var c in new object[] { "Serviciu", 160, "Domeniu", 190, "Stare (open-slum)", 150, "Test din aplicație", 210, "Folosit pentru", 200 })
                if (c is string) lvMirrors.Columns.Add((string)c); else lvMirrors.Columns[lvMirrors.Columns.Count - 1].Width = S((int)c);
            lvMirrors.CustomCell = e =>
            {
                if (e.ColumnIndex == 2 && e.SubItem.Text != "—") { DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, StatusColor(e.SubItem.Text)); return true; }
                if (e.ColumnIndex == 3 && e.SubItem.Text.Length > 0)
                {
                    string t = e.SubItem.Text;
                    Color c = t.StartsWith("OK") ? Theme.Success : t.Contains("anti-bot") ? Theme.Warning : Theme.Danger;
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
                Text = "Provideri de descărcare — vitezele învățate (cei mai rapizi și siguri sunt încercați primii)"
            };
            var provReset = new NeonButton("Uită statisticile", GClear, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(30) };
            provReset.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Șterg vitezele și reușitele memorate pentru toți providerii?", "Provideri", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ProviderStats.Reset();
            };
            Stack(provHead, provReset, provTitle);
            lvProviders = new DarkListView { FillColumn = 6 };
            foreach (var c in new object[] { "Server", 220, "Viteză medie", 105, "Maximă", 95, "Reușite", 75, "Eșecuri", 75, "Scor", 90, "Ultima eroare", 200 })
                if (c is string) lvProviders.Columns.Add((string)c); else lvProviders.Columns[lvProviders.Columns.Count - 1].Width = S((int)c);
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

        static Color StatusColor(string s)
        {
            switch (s)
            {
                case "UP": return Theme.Success;
                case "PROTECTED": return Theme.Warning;
                case "DEGRADED": case "COLLECTING": return Theme.Hex(0xFB923C);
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
            };
            foreach (var kv in known)
                foreach (var d in kv.Value)
                    if (!rows.Any(r => r.Domain == d)) rows.Add(new MirrorInfo { Service = kv.Key, Domain = d, Status = "—" });
            // întâi ce folosește aplicația, apoi restul
            return rows.OrderBy(r => Mirrors.UsedFor(r.Domain) == "doar link (browser)" ? 1 : 0).ToList();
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
                if (used == "doar link (browser)") it.ForeColor = Theme.Muted;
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
            dotLibGen.Set("LibGen", lg, Mirrors.WorkingLibGen == lg ? Theme.Success : StatusColor(Mirrors.StatusOf(lg)));
            dotSciHub.Set("Sci-Hub", sh, Mirrors.WorkingSciHub == sh ? Theme.Success : StatusColor(Mirrors.StatusOf(sh)));
            dotSlum.Set("SLUM", Mirrors.LastUpdate.HasValue ? "actualizat " + Mirrors.LastUpdate.Value.ToString("HH:mm") : "neactualizat",
                Mirrors.LastUpdate.HasValue ? Theme.Accent : Theme.Muted);
        }

        async Task RefreshMirrors(bool showErrors)
        {
            btnRefreshMirrors.Enabled = false;
            lblMirrorsInfo.Text = "Citesc open-slum.org…";
            try
            {
                var list = await Mirrors.RefreshFromOpenSlum(CancellationToken.None);
                lblMirrorsInfo.Text = "Actualizat la " + DateTime.Now.ToString("HH:mm") + "  ·  " + list.Count + " domenii";
                FillMirrorList();
            }
            catch (Exception ex)
            {
                lblMirrorsInfo.Text = "Nu am putut citi open-slum.org: " + ex.Message;
                dotSlum.Set("SLUM", "indisponibil", Theme.Danger);
                if (showErrors) MessageBox.Show(this, ex.Message, "open-slum.org", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { btnRefreshMirrors.Enabled = true; }
        }

        async Task ProbeMirrors()
        {
            btnProbeMirrors.Enabled = false;
            lblMirrorsInfo.Text = "Testez oglinzile…";
            try
            {
                var domains = Mirrors.LibGen.Concat(Mirrors.SciHub).Concat(Mirrors.Anna).Concat(Mirrors.Welib)
                                     .Concat(Mirrors.Randombook).Concat(Mirrors.Motw).Distinct().ToList();
                var tasks = domains.Select(async d =>
                {
                    string r = await Mirrors.Probe(d, CancellationToken.None);
                    probeResults[d] = r;
                }).ToList();
                await Task.WhenAll(tasks);
                FillMirrorList();
                lblMirrorsInfo.Text = "Test terminat la " + DateTime.Now.ToString("HH:mm");
            }
            finally { btnProbeMirrors.Enabled = true; }
        }

        // ================================================================ pagina Setări
        Panel BuildSettingsPage()
        {
            Panel header;
            var page = NewPage("Setări", "Unde se salvează fișierele și cum se comportă aplicația.", out header);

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
                settings.DownloadFolder = txtFolder.Text.Trim().Length > 0 ? txtFolder.Text.Trim() : AppSettings.DefaultFolder();
                txtFolder.Text = settings.DownloadFolder;
                settings.Save();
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
            var tk = Theme.MakeLabel("sau butonul din stânga jos  ·  Ctrl+T", Theme.Small, Theme.Muted);
            tk.Margin = new Padding(S(4), S(9), 0, 0);
            lookRow.Controls.AddRange(new Control[] { tl, cmbTheme, tk });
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
            var bStores = new NeonButton("Editează lista de librării și anticariate", GStore, ButtonKind.Secondary);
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
                Dock = DockStyle.Top, Height = S(170), ForeColor = Theme.TextSoft, BackColor = Theme.Surface, UseMnemonic = false,
                Text = "Book Downloader " + version + "\n\n" +
                       "Caută cărți pe Library Genesis, Memory of the World, Randombook și Anna's Archive și le descarcă de pe cel mai rapid server cunoscut, " +
                       "trecând automat la alt link dacă unul cade. Verifică disponibilitatea în librăriile și anticariatele din România și străinătate. " +
                       "Descarcă articole după DOI prin Sci-Hub. Oglinzile se aleg după stările de pe open-slum.org.\n\n" +
                       "Bazat pe ideea și logica proiectului open-source totallynotdavid/books (licență MIT). " +
                       "Respectă drepturile de autor și legislația din țara ta: descarcă doar ce ai dreptul să descarci.\n" +
                       "Setările sunt salvate în %APPDATA%\\BookDownloader."
            };
            var link = new LinkLabel { Text = "github.com/totallynotdavid/books", Dock = DockStyle.Top, Height = S(26), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, VisitedLinkColor = Theme.Accent, BackColor = Theme.Surface, LinkBehavior = LinkBehavior.HoverUnderline };
            link.LinkClicked += (s, e) => OpenUrl("https://github.com/totallynotdavid/books");
            Stack(cAbout, tAbout, about, link);

            // pagina de setări e mai înaltă decât fereastra minimă: o fac derulabilă
            var scroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true };
            var inner = new Panel { Dock = DockStyle.Top, BackColor = Theme.Bg, Height = S(170 + 14 + 112 + 14 + 236 + 14 + 150 + 14 + 250) };
            cAbout.Dock = DockStyle.Fill;
            Stack(inner, cDl, Gap(DockStyle.Top, 14), cLook, Gap(DockStyle.Top, 14), cBeh, Gap(DockStyle.Top, 14), cUpd, Gap(DockStyle.Top, 14), cAbout);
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
            using (var dlg = new FolderBrowserDialog { Description = "Alege folderul în care se salvează descărcările", SelectedPath = settings.DownloadFolder, ShowNewFolderButton = true })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    settings.DownloadFolder = dlg.SelectedPath;
                    txtFolder.Text = dlg.SelectedPath;
                    settings.Save();
                }
            }
        }

        // ================================================================ actualizări
        bool HasActiveDownloads()
        {
            return lvDownloads.Items.Cast<ListViewItem>().Any(i => !((DownloadItem)i.Tag).Finished);
        }

        void SetUpdateStatus(string text)
        {
            if (lblUpdate != null) lblUpdate.Text = text;
        }

        /// <summary>Verifică pe GitHub dacă există o versiune nouă. manual = apăsat din Setări (arată și rezultatul negativ).</summary>
        async Task CheckForUpdates(bool manual)
        {
            if (updating) return;
            btnCheckUpdate.Enabled = false;
            if (manual) SetUpdateStatus("Se verifică…");
            try
            {
                var info = await Updater.CheckAsync(Updater.CurrentVersion, CancellationToken.None);
                if (info == null)
                {
                    SetUpdateStatus("Ai ultima versiune (v" + Updater.CurrentVersion.ToString(3) + ").");
                    return;
                }
                pendingUpdate = info;
                btnUpdate.Text = "Update la v" + info.Version.ToString(3);
                updateRow.Visible = true;
                SetUpdateStatus("Versiune nouă disponibilă: v" + info.Version.ToString(3) + " (ai v" + Updater.CurrentVersion.ToString(3) + ").");
                SetStatus("Versiune nouă disponibilă: v" + info.Version.ToString(3) + ". Apasă „Update” din stânga jos.");
                if (manual) PromptUpdate();
            }
            catch (Exception ex)
            {
                if (manual) SetUpdateStatus("Nu am putut verifica: " + Http.Inner(ex).Message);
            }
            finally
            {
                btnCheckUpdate.Enabled = true;
            }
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
            btnUpdate.Enabled = false;
            btnCheckUpdate.Enabled = false;
            var progress = new Progress<double>(p =>
            {
                string t = "Se descarcă update-ul… " + (int)(p * 100) + "%";
                btnUpdate.Text = t;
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
                btnUpdate.Enabled = true;
                btnCheckUpdate.Enabled = true;
                btnUpdate.Text = "Update la v" + info.Version.ToString(3);
                SetUpdateStatus("Update-ul nu a reușit.");
                SetStatus("Update-ul nu a reușit: " + Http.Inner(ex).Message);
                if (MessageBox.Show(this, "Update-ul nu a reușit:\n" + Http.Inner(ex).Message +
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
            foreach (ListViewItem i in lvDownloads.Items) ((DownloadItem)i.Tag).Cts.Cancel();
            settings.Save();
            base.OnFormClosing(e);
        }
    }

    /// <summary>Meniu contextual în culorile temei.</summary>
    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Theme.Accent : Theme.Text;
            base.OnRenderItemText(e);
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
