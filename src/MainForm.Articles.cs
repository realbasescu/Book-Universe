using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Pagina Articole: descărcare după DOI, căutare de articole (temă, titlu, autor) și căutare avansată pe internet.</summary>
    public partial class MainForm
    {
        Segmented segArticles;
        Label lblArtModeHint, lblArtResults, lblArtInfo, artEmpty;
        Panel artDoiView, artSearchView, rowArtSearch, rowArtDeep;
        InputBox txtArtQuery, txtArtAuthor;
        Panel artAuthorGap;
        NeonButton btnArtSearch;
        DarkCombo cmbArtField, cmbArtDeepDepth;
        CheckDropDown ddArtLangs, ddArtSources, ddArtDeepLangs;
        ToggleSwitch tglArtOpenOnly;
        DarkListView lvArticles;
        Panel artDetailBody, artMetaRows;
        DetailPane artPane;
        Label artDetailEmpty, adTitle, adAuthors, adYear, adVenue, adLang, adCites, adDoi, adAccess, adAbstract;
        NeonButton adDownload, adOpen;
        List<Article> artResults = new List<Article>();
        CancellationTokenSource artCts, artDeepCts;
        object artJob;
        int artMode, artSortCol = -1;
        bool artSortAsc = true;

        static readonly string[] ArtModeHints =
        {
            "Descarcă PDF-ul după DOI, link doi.org, link de editură sau PMID (Sci-Hub și surse cu acces liber).",
            "Articole despre o temă, după titlu sau după autor, în indexurile academice; tema se traduce în limbile alese.",
            "Ultima soluție pentru un articol negăsit: caută PDF-ul pe tot internetul (1–5 minute).",
        };

        static readonly string[][] ArticleSourceList =
        {
            new[] { "Crossref", "Crossref", "Indexul DOI: aproape toate revistele" },
            new[] { "OpenAlex", "OpenAlex", "Index academic mare, cu linkuri spre PDF-uri libere (are o limită zilnică)" },
            new[] { "CORE", "CORE", "Depozitele universităților: articole și teze, cu PDF" },
            new[] { "DOAJ", "DOAJ", "Reviste cu acces liber" },
        };

        Panel BuildArticlesPage()
        {
            Panel header;
            var page = NewPage("Articole științifice", "Descarcă un articol după DOI, caută articole pe o temă sau caută pe tot internetul PDF-ul unui articol greu de găsit.", out header);

            var modeRow = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg };
            segArticles = new Segmented("După DOI", "Căutare articole", "Căutare avansată") { Location = new Point(0, 0) };
            segArticles.Hints.AddRange(ArtModeHints);
            lblArtModeHint = Theme.MakeLabel(ArtModeHints[0], Theme.Small, Theme.Muted);
            lblArtModeHint.BackColor = Theme.Bg;
            lblArtModeHint.Location = new Point(segArticles.Width + S(14), S(9));
            segArticles.Resize += (s, e) => lblArtModeHint.Left = segArticles.Width + S(14);
            segArticles.SelectedChanged += (s, e) => SetArticleMode(segArticles.SelectedIndex);
            modeRow.Controls.Add(segArticles);
            modeRow.Controls.Add(lblArtModeHint);

            artDoiView = BuildDoiView();
            artSearchView = BuildArticleSearchView();
            artSearchView.Visible = false;
            var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            host.Controls.Add(artSearchView);
            host.Controls.Add(artDoiView);

            Stack(page, header, modeRow, Gap(DockStyle.Top, 8), host);
            return page;
        }

        Panel BuildDoiView()
        {
            var view = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var input = new Card { Dock = DockStyle.Top, Height = S(262), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(14)) };
            var hint = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            hint.Controls.Add(Caption("Identificatori, câte unul pe linie: DOI, link doi.org, link de editură sau PMID"));
            txtDois = new InputBox(GArticle, true) { Dock = DockStyle.Top, Height = S(138) };
            txtDois.Box.Font = Theme.Mono;
            txtDois.Box.AcceptsReturn = true;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(50), BackColor = Theme.Surface, Padding = new Padding(0, S(14), 0, 0), WrapContents = false };
            btnSciDownload = new NeonButton("Descarcă PDF", GDownload, ButtonKind.Primary);
            btnSciDownload.Click += (s, e) => SciDownload();
            btnSciInfo = new NeonButton("Detalii articol", GInfo, ButtonKind.Secondary);
            btnSciInfo.Click += (s, e) => SciInfo();
            btnSciBrowser = new NeonButton("Deschide în browser", GOpen, ButtonKind.Secondary);
            btnSciBrowser.Click += (s, e) => SciBrowser();
            var exampleBtn = new NeonButton("Exemplu", null, ButtonKind.Ghost);
            exampleBtn.Click += (s, e) => { txtDois.Text = "10.1038/nature12373"; txtDois.Box.Focus(); };
            var clearDois = ClearButton(ClearArticlesPage);
            clearDois.Dock = DockStyle.None;
            buttons.Controls.AddRange(new Control[] { btnSciDownload, btnSciInfo, btnSciBrowser, clearDois, exampleBtn });
            Stack(input, hint, txtDois, buttons);

            var logCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(14), S(16), S(16)) };
            var logHead = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Surface };
            logHead.Controls.Add(Caption("Jurnal"));
            var clear = new NeonButton("Șterge jurnalul", GClear, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(28) };
            clear.Click += (s, e) => txtSciLog.Text = "";
            logHead.Controls.Add(clear);
            txtSciLog = new InputBox(null, true) { Dock = DockStyle.Fill };
            txtSciLog.Box.ReadOnly = true;
            txtSciLog.Box.Font = Theme.Mono;
            txtSciLog.Box.ForeColor = Theme.TextSoft;
            Stack(logCard, logHead, Gap(DockStyle.Top, 6), txtSciLog);
            Stack(view, input, Gap(DockStyle.Top, 16), logCard);
            return view;
        }

        Panel BuildArticleSearchView()
        {
            var view = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var search = new Card { Dock = DockStyle.Top, Height = S(112), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(10)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtArtQuery = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtArtQuery.Box.Font = Theme.Input;
            txtArtQuery.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoArticleSearch(); } };
            txtArtAuthor = new InputBox(null, false) { Dock = DockStyle.Right, Width = S(250), Height = S(40), Visible = false };
            txtArtAuthor.Box.Font = Theme.Input;
            Theme.Cue(txtArtAuthor.Box, "Autorul (opțional)");
            txtArtAuthor.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoArticleSearch(); } };
            artAuthorGap = Gap(DockStyle.Right, 10);
            artAuthorGap.Visible = false;
            btnArtSearch = new NeonButton("Caută", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnArtSearch.Fit();
            btnArtSearch.Click += (s, e) =>
            {
                if (artCts != null && artDeepCts == null) { artCts.Cancel(); SetStatus("Căutarea articolelor a fost oprită."); }
                else DoArticleSearch();
            };
            EscClears(txtArtQuery, ClearArticlesPage);
            EscClears(txtArtAuthor, ClearArticlesPage);
            Stack(row1, btnArtSearch, Gap(DockStyle.Right, 8), ClearButton(ClearArticlesPage), Gap(DockStyle.Right, 10), txtArtAuthor, artAuthorGap, txtArtQuery);

            rowArtSearch = FilterRow();
            cmbArtField = Combo(new[] { "Temă", "Titlu", "Autor" }, 90);
            cmbArtField.SelectedIndexChanged += (s, e) => UpdateArticleCue();
            ddArtLangs = LangDropDown();
            ddArtSources = new CheckDropDown("Surse", 150);
            foreach (var src in ArticleSourceList) ddArtSources.Add(src[0], src[1], true, src[2]);
            tglArtOpenOnly = new ToggleSwitch("Doar cu PDF liber") { Margin = new Padding(S(4), S(4), 0, 0) };
            tglArtOpenOnly.CheckedChanged += (s, e) => ShowArticles();
            AddFilter(rowArtSearch, "Caută în", cmbArtField);
            AddFilter(rowArtSearch, "Limbi", ddArtLangs);
            AddFilter(rowArtSearch, "Surse", ddArtSources);
            rowArtSearch.Controls.Add(tglArtOpenOnly);
            rowArtSearch.Visible = true;

            rowArtDeep = FilterRow();
            ddArtDeepLangs = LangDropDown();
            cmbArtDeepDepth = Combo(new[] { "Rapidă (1–2 min)", "Completă (până la 5 min)" }, 170);
            var bBrowser = new NeonButton("Caută și în browser", GOpen, ButtonKind.Ghost) { Height = S(28), Margin = new Padding(S(4), 0, 0, 0) };
            bBrowser.Click += (s, e) => OpenDeepInBrowser(true);
            var bLog = new NeonButton("Jurnalul căutării", GLog, ButtonKind.Ghost) { Height = S(28), Margin = new Padding(0) };
            bLog.Click += (s, e) => ShowTextDialog("Jurnalul căutării avansate", deepLog.Count == 0 ? "Nicio căutare avansată în această sesiune." : string.Join(Environment.NewLine, deepLog));
            AddFilter(rowArtDeep, "Limbi", ddArtDeepLangs);
            AddFilter(rowArtDeep, "Durată", cmbArtDeepDepth);
            rowArtDeep.Controls.Add(bBrowser);
            rowArtDeep.Controls.Add(bLog);
            Stack(search, row1, rowArtSearch, rowArtDeep);
            AutoHeight(search);

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblArtResults = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, Text = "Rezultate", UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            resBar.Controls.Add(lblArtResults);
            var infoBar = new Panel { Dock = DockStyle.Bottom, Height = S(44), BackColor = Theme.Surface, Padding = new Padding(S(14), S(6), S(14), 0) };
            lblArtInfo = new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true,
                Text = "Dublu clic pe un articol îl descarcă: întâi PDF-ul liber, apoi prin DOI (Sci-Hub). Clic dreapta pentru mai multe opțiuni." };
            infoBar.Controls.Add(lblArtInfo);
            lvArticles = new DarkListView { FillColumn = 0 };
            lvArticles.AddColumn("Titlu", 340, 185, 780, DarkListView.ColKind.Text);
            lvArticles.AddColumn("Autori", 170, 95, 240, DarkListView.ColKind.Text, 145);
            lvArticles.AddColumn("An", 52, 46, 64, DarkListView.ColKind.Text, 54);
            lvArticles.AddColumn("Revistă", 160, 95, 230, DarkListView.ColKind.Text, 140);
            lvArticles.AddColumn("Citări", 64, 56, 84, DarkListView.ColKind.Text, 66);
            lvArticles.AddColumn("Acces", 120, 92, 175, DarkListView.ColKind.Pill, 126);
            lvArticles.AddColumn("Sursă", 102, 82, 180, DarkListView.ColKind.Pill, 112);
            lvArticles.MeasureCellText = (it, col) =>
            {
                var a = it.Tag as Article;
                if (a != null && col == 5) return ArticleAccess(a);
                if (a != null && col == 6) return a.Source == "Web" ? Http.HostOf(a.OaUrl ?? a.PageUrl ?? "") : a.Source;
                return col < it.SubItems.Count ? it.SubItems[col].Text : "";
            };
            lvArticles.CustomCell = e =>
            {
                var a = e.Item.Tag as Article;
                if (a == null) return false;
                if (e.ColumnIndex == 5) { DarkListView.Pill(e.Graphics, e.Bounds, ArticleAccess(a), ArticleAccessColor(a)); return true; }
                if (e.ColumnIndex == 6) { DarkListView.Pill(e.Graphics, e.Bounds, a.Source == "Web" ? Http.HostOf(a.OaUrl ?? a.PageUrl ?? "") : a.Source, SourceColor(a.Source)); return true; }
                return false;
            };
            lvArticles.DoubleClick += (s, e) => DownloadSelectedArticles();
            lvArticles.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) DownloadSelectedArticles(); };
            lvArticles.SelectedIndexChanged += (s, e) => UpdateArticleInfo();
            lvArticles.ColumnClick += (s, e) => SortArticles(e.Column);
            lvArticles.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă PDF", (Action)DownloadSelectedArticles },
                new object[] { "Deschide pagina articolului", (Action)(() => { foreach (var a in SelectedArticles().Take(5)) { string u = a.PageUrl ?? a.OaUrl; if (u != null) { BrowserWatch.TrackArticle(a, u); OpenUrl(u); } } }) },
                new object[] { "Copiază DOI-ul", (Action)(() => { var d = string.Join(Environment.NewLine, SelectedArticles().Where(a => a.Doi.Length > 0).Select(a => a.Doi)); if (d.Length > 0) Clipboard.SetText(d); }) },
                new object[] { "Copiază referința", (Action)CopyArticleReference },
                null,
                new object[] { "Caută pe tot internetul (căutare avansată)", (Action)DeepSearchSelectedArticle });
            artEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Scrie o temă, un titlu sau un autor și apasă Caută.\nO temă scrisă în română se caută și tradusă, în limbile bifate."
            };
            Stack(listCard, resBar, infoBar, artEmpty, lvArticles);
            lvArticles.Visible = false;
            artEmptyDefault = artEmpty.Text;
            artInfoDefault = lblArtInfo.Text;
            var detail = new Card { Dock = DockStyle.Right, Width = S(340), Padding = new Padding(S(20), S(18), S(20), S(18)) };
            BuildArticleDetail(detail);
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var gap = Gap(DockStyle.Right, 16);
            Stack(body, detail, gap, listCard);
            artPane = MakeDetailPane(lvArticles, detail, gap);
            Stack(view, search, Gap(DockStyle.Top, 12), body);
            UpdateArticleCue();
            return view;
        }

        // ------------------------------------------------------------------ detaliile articolului (dreapta)
        void BuildArticleDetail(Card detail)
        {
            artDetailEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Selectează un articol din listă\npentru detalii și descărcare.\n\nPoți selecta mai multe cu Ctrl sau Shift."
            };
            var emptyIcon = new Label { Dock = DockStyle.Top, Height = S(120), Font = Theme.IconsHuge, ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f), Text = GArticle, TextAlign = ContentAlignment.BottomCenter, BackColor = Theme.Surface };
            themeHooks.Add(() => emptyIcon.ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f));
            var emptyWrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            var emptyTop = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            emptyTop.Controls.Add(CloseX("Ascunde panoul de detalii", () => artPane.Hide()));
            Stack(emptyWrap, emptyTop, emptyIcon, artDetailEmpty);

            artDetailBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
            var tagP = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            tagP.Controls.Add(CloseX("Ascunde detaliile (sau clic din nou pe articol)", () => artPane.Hide()));
            tagP.Controls.Add(Caption("Detalii articol"));
            adTitle = Wrapped("", Theme.Title, Theme.Text);
            adAuthors = Wrapped("", Theme.UI, Theme.Accent);
            artMetaRows = new Panel { Dock = DockStyle.Top, Height = S(6 * 30 + 8), BackColor = Theme.Surface, Padding = new Padding(0, S(8), 0, 0) };
            // de jos în sus: rândurile se adaugă cu Dock = Top
            adAccess = ArtMetaRow("Acces");
            adDoi = ArtMetaRow("DOI");
            adCites = ArtMetaRow("Citări");
            adLang = ArtMetaRow("Limbă");
            adVenue = ArtMetaRow("Revistă");
            adYear = ArtMetaRow("An");
            var absHead = new Panel { Dock = DockStyle.Top, Height = S(28), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0) };
            absHead.Controls.Add(Caption("Rezumat"));
            adAbstract = new Label { Dock = DockStyle.Top, AutoSize = false, Font = Theme.Small, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, UseMnemonic = false };

            adDownload = new NeonButton("Descarcă PDF", GDownload, ButtonKind.Primary) { Dock = DockStyle.Top, Height = S(42) };
            adDownload.Click += (s, e) => DownloadSelectedArticles();
            adOpen = new NeonButton("Deschide pagina articolului", GOpen, ButtonKind.Secondary) { Dock = DockStyle.Top };
            adOpen.Click += (s, e) => { foreach (var a in SelectedArticles().Take(5)) { string u = a.PageUrl ?? a.OaUrl; if (u != null) { BrowserWatch.TrackArticle(a, u); OpenUrl(u); } } };
            // „Copiază DOI-ul” și „Copiază referința” rămân în meniul clic-dreapta; aici, doar acțiunile principale
            var buttons = new Panel { Dock = DockStyle.Bottom, Height = S(10 + 42 + 8 + 36), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0) };
            Stack(buttons, adDownload, Gap(DockStyle.Top, 8), adOpen);

            // titlul, metadatele și rezumatul se derulează când fereastra e mică
            artDetailScroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, AutoScroll = true };
            Stack(artDetailScroll, adTitle, Gap(DockStyle.Top, 4), adAuthors, artMetaRows, absHead, adAbstract);
            Stack(artDetailBody, tagP, buttons, artDetailScroll);
            Stack(detail, artDetailBody, emptyWrap);
            detail.Resize += (s, e) => LayoutArticleDetail();
        }

        Panel artDetailScroll;

        void LayoutArticleDetail()
        {
            if (artDetailScroll == null) return;
            int w = artDetailScroll.ClientSize.Width;
            foreach (var l in new[] { adTitle, adAuthors, adAbstract }) l.Width = w;
            FitHeight(adTitle, 4);
            FitHeight(adAuthors, 2);
            FitHeight(adAbstract, 6);
        }

        Label ArtMetaRow(string key)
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
            artMetaRows.Controls.Add(row);
            return v;
        }

        /// <summary>Numele limbii („en” → Engleză), din ce declară sursa sau, lipsind, ghicită din titlu.</summary>
        static string ArticleLanguage(Article a)
        {
            string d = Languages.DisplayFor(a.Language, a.Title, true);
            return d.Length > 0 ? d : "—";
        }

        void SetArticleMode(int m)
        {
            artMode = m;
            lblArtModeHint.Text = ArtModeHints[m];
            artDoiView.Visible = m == 0;
            artSearchView.Visible = m != 0;
            rowArtSearch.Visible = m == 1;
            rowArtDeep.Visible = m == 2;
            txtArtAuthor.Visible = artAuthorGap.Visible = m == 2;
            UpdateArticleCue();
            if (m == 0) txtDois.Box.Focus(); else txtArtQuery.Box.Focus();
        }

        void UpdateArticleCue()
        {
            string cue = artMode == 2 ? "Titlul articolului sau DOI-ul"
                       : cmbArtField.SelectedIndex == 2 ? "Numele autorului (ex.: Mircea Eliade)"
                       : cmbArtField.SelectedIndex == 1 ? "Titlul articolului, sau o parte din el"
                       : "Tema, în orice limbă (ex.: neuroplasticitate, istoria tiparului)";
            Theme.Cue(txtArtQuery.Box, cue);
            txtArtQuery.Invalidate(true);
        }

        // ------------------------------------------------------------------ afișare
        static string ArticleAccess(Article a)
        {
            if (a.Check != null) return a.Check;
            if (a.Source == "Web") return a.Verified ? "PDF verificat" : "PDF probabil";
            if (!string.IsNullOrEmpty(a.OaUrl)) return a.Verified ? "PDF verificat" : "PDF liber";
            if (a.Doi.Length > 0) return "prin DOI";
            return "doar fișă";
        }

        static Color ArticleAccessColor(Article a)
        {
            string t = ArticleAccess(a);
            if (t == "PDF liber" || t == "PDF verificat") return Theme.Success;
            if (t == "PDF probabil" || t.StartsWith("verific")) return Theme.Warning;
            if (t == "prin DOI") return Theme.Accent;
            return Theme.Muted;
        }

        List<Article> SelectedArticles()
        {
            return lvArticles.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as Article).Where(a => a != null).ToList();
        }

        void ShowArticles()
        {
            var sel = new HashSet<Article>(SelectedArticles());
            var list = tglArtOpenOnly.Checked && artMode == 1 ? artResults.Where(a => !string.IsNullOrEmpty(a.OaUrl)).ToList() : artResults;
            lvArticles.BeginUpdate();
            lvArticles.Items.Clear();
            foreach (var a in list)
            {
                var it = new ListViewItem(new[]
                {
                    a.Title, a.AuthorsText, a.Year.HasValue ? a.Year.ToString() : "", a.Venue, a.Citations >= 0 ? a.Citations.ToString() : "", ArticleAccess(a), a.Source
                }) { Tag = a, Selected = sel.Contains(a) };
                if (a.Doi.Length == 0 && string.IsNullOrEmpty(a.OaUrl)) it.ForeColor = Theme.Muted;
                lvArticles.Items.Add(it);
            }
            lvArticles.EndUpdate();
            lvArticles.Visible = lvArticles.Items.Count > 0;
            artEmpty.Visible = !lvArticles.Visible;
            if (lvArticles.Visible) lvArticles.FitColumn();
            UpdateArticleInfo();
        }

        void UpdateArticleInfo()
        {
            if (artDetailBody == null) return;
            var sel = SelectedArticles();
            artDetailBody.Visible = sel.Count > 0;
            artDetailEmpty.Parent.Visible = sel.Count == 0;
            if (sel.Count == 0) return;
            if (sel.Count == 1)
            {
                var a = sel[0];
                adTitle.Text = a.Title;
                adAuthors.Text = a.Authors.Count == 0 ? "Autor necunoscut" : a.Authors.Count > 8 ? string.Join(", ", a.Authors.Take(8)) + " et al." : string.Join(", ", a.Authors);
                adYear.Text = a.Year.HasValue ? a.Year.ToString() : "—";
                adVenue.Text = a.Venue.Length > 0 ? a.Venue : a.Publisher.Length > 0 ? a.Publisher : "—";
                adLang.Text = ArticleLanguage(a);
                adCites.Text = a.Citations >= 0 ? a.Citations.ToString() : "—";
                adDoi.Text = a.Doi.Length > 0 ? a.Doi : "—";
                adAccess.Text = ArticleAccess(a) + (!string.IsNullOrEmpty(a.OaUrl) ? " · " + Http.HostOf(a.OaUrl) : a.Source == "Web" ? "" : a.Doi.Length > 0 ? " (Sci-Hub)" : "");
                adAccess.ForeColor = ArticleAccessColor(a);
                var extra = new List<string>();
                if (a.Note.Length > 0) extra.Add(a.Note);
                extra.Add("Sursă: " + (a.Source == "Web" ? Http.HostOf(a.OaUrl ?? a.PageUrl ?? "") : a.Source) + (a.Venue.Length > 0 && a.Publisher.Length > 0 ? " · editor: " + a.Publisher : ""));
                adAbstract.Text = (a.Abstract.Length > 0 ? a.Abstract : "Sursa nu oferă rezumatul. Îl găsești pe pagina articolului.") + "\n\n" + string.Join("\n", extra);
                artMetaRows.Visible = true;
                bool can = a.Doi.Length > 0 || !string.IsNullOrEmpty(a.OaUrl);
                adDownload.Text = can ? "Descarcă PDF" : "Deschide pagina";
                adDownload.Enabled = can || a.PageUrl != null;
                adOpen.Enabled = a.PageUrl != null || a.OaUrl != null;
            }
            else
            {
                adTitle.Text = sel.Count + " articole selectate";
                adAuthors.Text = sel.Count(a => a.Doi.Length > 0 || !string.IsNullOrEmpty(a.OaUrl)) + " se pot descărca (PDF liber sau prin DOI)";
                artMetaRows.Visible = false;
                adAbstract.Text = "Toate vor fi puse în coada de descărcare.";
                adDownload.Text = "Descarcă toate (" + sel.Count + ")";
                adDownload.Enabled = adOpen.Enabled = true;
            }
            LayoutArticleDetail();
            artDetailScroll.AutoScrollPosition = new Point(0, 0);
        }

        void SortArticles(int col)
        {
            if (col != artSortCol) { artSortCol = col; artSortAsc = col == 0 || col == 1 || col == 3; }
            else artSortAsc = !artSortAsc;
            Func<Article, IComparable> key;
            switch (col)
            {
                case 2: key = a => a.Year ?? 0; break;
                case 4: key = a => a.Citations; break;
                case 5: key = a => ArticleAccess(a) == "PDF liber" || ArticleAccess(a) == "PDF verificat" ? 0 : ArticleAccess(a) == "prin DOI" ? 1 : 2; break;
                case 6: key = a => a.Source; break;
                case 1: key = a => a.AuthorsText; break;
                case 3: key = a => a.Venue; break;
                default: key = a => a.Title; break;
            }
            artResults = (artSortAsc ? artResults.OrderBy(key) : artResults.OrderByDescending(key)).ThenBy(a => a.Rank).ToList();
            ShowArticles();
        }

        /// <summary>Combină listele surselor, pe rând (câte unul din fiecare), fără dubluri; dublurile își dau linkul liber.</summary>
        static List<Article> InterleaveArticles(IList<List<Article>> lists, int max)
        {
            var result = new List<Article>();
            var byKey = new Dictionary<string, Article>();
            int longest = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
            for (int i = 0; i < longest && result.Count < max; i++)
                foreach (var l in lists)
                {
                    if (i >= l.Count) continue;
                    var a = l[i];
                    Article prev;
                    string key = a.Key;
                    if (byKey.TryGetValue(key, out prev))
                    {
                        if (string.IsNullOrEmpty(prev.OaUrl) && !string.IsNullOrEmpty(a.OaUrl)) prev.OaUrl = a.OaUrl;
                        if (prev.Citations < a.Citations) prev.Citations = a.Citations;
                        if (prev.Doi.Length == 0) prev.Doi = a.Doi;
                        continue;
                    }
                    byKey[key] = a;
                    result.Add(a);
                    if (result.Count >= max) break;
                }
            for (int i = 0; i < result.Count; i++) result[i].Rank = i;
            return result;
        }

        // ------------------------------------------------------------------ căutare
        void DoArticleSearch()
        {
            if (artMode == 2) DoArticleDeepSearch();
            else SearchArticles();
        }

        async void SearchArticles()
        {
            string q = txtArtQuery.Text.Trim();
            if (q.Length == 0) { Nudge(txtArtQuery, "Scrie tema, titlul articolului sau autorul."); return; }
            if (SciHub.IsDoi(SciHub.NormalizeId(q)))
            {
                txtDois.Text = SciHub.NormalizeId(q);
                segArticles.SelectedIndex = 0;
                SetStatus("Am recunoscut un DOI: îl poți descărca direct.");
                return;
            }
            var srcs = ddArtSources.CheckedKeys;
            if (srcs.Count == 0) { SetStatus("Bifează cel puțin o sursă în lista „Surse”.", Tone.Warning); return; }
            if (artCts != null) artCts.Cancel();
            if (artCheckCts != null) artCheckCts.Cancel();
            var cts = new CancellationTokenSource();
            artCts = cts;
            var ct = cts.Token;
            if (lvArticles != null) lvArticles.ResetUserWidths();
            int field = cmbArtField.SelectedIndex;   // 0 temă, 1 titlu, 2 autor
            if (artJob != null) EndJob(artJob);
            artJob = BeginJob("Caut articole: „" + q + "”", navArticles, btnArtSearch);
            btnArtSearch.Text = "Oprește";
            lblArtResults.Text = field == 0 ? "Traduc tema în limbile alese…" : "Caut…";
            Discovery.CrossrefFellBack = false;
            var sw = Stopwatch.StartNew();
            try
            {
                var langs = ddArtLangs.CheckedKeys.ToList();
                var variants = field == 0 ? await Translator.Expand(q, langs, ct) : new List<TopicQuery> { new TopicQuery { Text = q, Lang = "", Original = true } };
                ct.ThrowIfCancellationRequested();
                string forms = string.Join("  ·  ", variants.Select(v => v.Text));
                var jobs = new List<KeyValuePair<string, Func<Task<List<Article>>>>>();
                // câte rezultate de la fiecare sursă: ca pe Android (40, CORE și DOAJ 30; cu mai multe limbi 25 și 15)
                int rows = variants.Count > 1 ? 25 : 40;
                foreach (var v in variants)
                {
                    var vv = v;
                    string lang = field == 0 && !vv.Original && vv.Lang != "la" ? vv.Lang : null;
                    if (srcs.Contains("Crossref")) jobs.Add(AJob("Crossref", () => Discovery.CrossrefArticles(vv.Text, field, rows, ct)));
                    if (srcs.Contains("OpenAlex")) jobs.Add(AJob("OpenAlex", () => Discovery.OpenAlexArticles(vv.Text, field, lang, rows, ct)));
                    if (srcs.Contains("CORE")) jobs.Add(AJob("CORE", () => Discovery.CoreArticles(vv.Text, field, rows - 10, ct)));
                    if (srcs.Contains("DOAJ")) jobs.Add(AJob("DOAJ", () => Discovery.DoajArticles(vv.Text, field, rows - 10, ct)));
                }
                var slots = new List<Article>[jobs.Count];
                var errors = new List<string>();
                var counts = new Dictionary<string, int>();
                var tasks = new List<Task>();
                for (int i = 0; i < jobs.Count; i++)
                {
                    int idx = i;
                    var job = jobs[i];
                    tasks.Add(Task.Run(async () =>
                    {
                        List<Article> res = null;
                        string err = null;
                        try
                        {
                            var t = job.Value();
                            // Crossref răspunde la o cerere pe secundă: cererile lui stau la rând, apoi trec la rezerva OpenAlex
                            if (await Task.WhenAny(t, Task.Delay(job.Key == "Crossref" ? 50000 : 25000, ct)).ConfigureAwait(false) != t) throw new TimeoutException("timp expirat");
                            res = await t.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; err = "timp expirat"; }
                        catch (Exception ex) { err = Http.Inner(ex).Message; }
                        BeginInvokeSafe(() =>
                        {
                            if (artCts != cts) return;
                            if (res == null) { if (!errors.Any(e => e.StartsWith(job.Key))) errors.Add(job.Key + ": " + err); return; }
                            slots[idx] = res;
                            int n; counts.TryGetValue(job.Key, out n); counts[job.Key] = n + res.Count;
                            artResults = Relevance.RankArticles(TopicFilter.Apply(InterleaveArticles(slots.Where(x => x != null).ToList(), 400), variants, langs, field == 0), q, field);
                            artSortCol = -1;
                            ShowArticles();
                            lblArtResults.Text = artResults.Count + " articole până acum  ·  " + forms;
                        });
                    }));
                }
                await Task.WhenAll(tasks);
                await Task.Delay(50);
                if (artCts != cts) return;
                var all = InterleaveArticles(slots.Where(x => x != null).ToList(), 400);
                // la titlu: toate cuvintele în titlu; la autor: un autor cu numele căutat („Oana Șerban”, nu orice Șerban)
                artResults = Relevance.RankArticles(TopicFilter.Apply(all, variants, langs, field == 0), q, field);
                int hidden = all.Count - artResults.Count;
                ShowArticles();
                int free = artResults.Count(a => !string.IsNullOrEmpty(a.OaUrl));
                lblArtResults.Text = artResults.Count == 0 ? "Niciun articol găsit pentru „" + q + "”"
                    : artResults.Count + " articole  ·  " + free + " cu PDF liber  ·  " + string.Join(", ", artResults.GroupBy(a => a.Source).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count())) +
                      (variants.Count > 1 ? "  ·  " + variants.Count + " limbi" : "") +
                      (hidden > 0 ? "  ·  " + hidden + " ascunse (" + (field == 0 ? "altă temă sau altă limbă" : field == 2 ? "alt autor sau altă limbă" : "alt titlu sau altă limbă") + ")" : "") + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                if (artResults.Count == 0) artEmpty.Text = "Niciun rezultat.\nÎncearcă o formulare mai generală, alte limbi sau alte surse.";
                SetStatus((artResults.Count == 0 ? "Niciun rezultat." : "Gata.") + (Discovery.CrossrefFellBack ? "  Crossref a fost ocupat: o parte din căutări au mers la rezerva lui, OpenAlex." : "") +
                          (errors.Count > 0 ? "   (indisponibile: " + string.Join("; ", errors) + ")" : ""));
                if (lvArticles.Items.Count > 0 && lvArticles.SelectedItems.Count == 0) { lvArticles.Items[0].Selected = true; lvArticles.Focus(); }
                StartArticleChecks(artResults.Take(60).ToList());
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { lblArtResults.Text = "Căutarea a eșuat"; SetStatus("Căutarea articolelor a eșuat: " + Http.Inner(ex).Message); }
            finally
            {
                if (artCts == cts)
                {
                    artCts = null;
                    EndJob(artJob);
                    artJob = null;
                    btnArtSearch.Text = "Caută";
                }
            }
        }

        CancellationTokenSource artCheckCts;

        /// <summary>
        /// Verifică în fundal ce scrie în coloana „Acces”: linkul „PDF liber” chiar duce la un PDF (altfel se caută PDF-ul pe
        /// pagina lui sau linkul se scoate), iar pentru articolele doar cu DOI se caută un PDF liber pe pagina articolului.
        /// </summary>
        void StartArticleChecks(List<Article> list)
        {
            if (artCheckCts != null) artCheckCts.Cancel();
            var todo = list.Where(a => a.Source != "Web" && !a.Verified && (!string.IsNullOrEmpty(a.OaUrl) || a.Doi.Length > 0)).Take(40).ToList();
            if (todo.Count == 0) return;
            var cts = new CancellationTokenSource();
            artCheckCts = cts;
            var ct = cts.Token;
            // 8 în paralel (cererile merg la servere diferite), fără browserul intern și cu limite scurte: verificarea
            // e doar o indicație; descărcarea încearcă oricum tot (inclusiv paginile JavaScript, prin browserul intern)
            var gate = new SemaphoreSlim(8);
            int left = todo.Count;
            var job = BeginJob("Verific PDF-urile pentru " + todo.Count + " articole", navArticles, null);
            foreach (var a0 in todo)
            {
                var a = a0;
                a.Check = "verific PDF…";
                Task.Run(async () =>
                {
                    string pdf = null;
                    bool hadOa = !string.IsNullOrEmpty(a.OaUrl);
                    long size = -1;
                    try
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            var tried = new HashSet<string>();
                            // candidații de pe o pagină se încearcă în paralel; câștigă primul din listă care e chiar un PDF
                            Func<IEnumerable<string>, Task<bool>> tryAll = async urls =>
                            {
                                var cand = urls.Where(u => u != null && tried.Add(u)).Take(3).ToList();
                                if (pdf != null || cand.Count == 0) return pdf != null;
                                var probes = cand.Select(u => DeepSearch.Probe(u, ct, 10)).ToList();
                                try { await Task.WhenAll(probes).ConfigureAwait(false); } catch { }
                                for (int k = 0; k < cand.Count; k++)
                                    if (probes[k].Status == TaskStatus.RanToCompletion && probes[k].Result != null && probes[k].Result.Type == "pdf")
                                    { pdf = cand[k]; size = probes[k].Result.Size; break; }
                                return pdf != null;
                            };
                            // 1) linkul liber dat de sursă; 2) dacă e o pagină, PDF-ul de pe ea; 3) PDF-ul de pe pagina articolului (DOI)
                            if (hadOa && !await tryAll(new[] { a.OaUrl }).ConfigureAwait(false))
                                await tryAll(await LandingPdf.Find(a.OaUrl, ct, false, 12).ConfigureAwait(false)).ConfigureAwait(false);
                            string landing = a.PageUrl ?? (a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : null);
                            if (pdf == null && landing != null && landing != a.OaUrl)
                                await tryAll(await LandingPdf.Find(landing, ct, false, 12).ConfigureAwait(false)).ConfigureAwait(false);
                        }
                        finally { gate.Release(); }
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                    BeginInvokeSafe(() =>
                    {
                        a.Check = null;
                        if (!ct.IsCancellationRequested)
                        {
                            if (pdf != null)
                            {
                                a.OaUrl = pdf;
                                a.Verified = true;
                                a.Note = "PDF verificat" + (size > 0 ? ", " + DownloadItem.FormatSize(size) : "") + " pe " + Http.HostOf(pdf);
                            }
                            else if (hadOa)
                            {
                                a.OaUrl = null;   // linkul „liber” nu duce la un PDF: nu-l mai prezentăm ca descărcabil
                                a.Note = "linkul liber oferit de sursă nu duce la un PDF";
                            }
                        }
                        RefreshArticleRow(a);
                        if (--left == 0) EndJob(job);
                    });
                });
            }
            RefreshArticleRows();
        }

        void RefreshArticleRows()
        {
            foreach (ListViewItem it in lvArticles.Items) { var a = it.Tag as Article; if (a != null) it.SubItems[5].Text = ArticleAccess(a); }
            if (lvArticles.Visible) lvArticles.FitColumn();
            else lvArticles.Invalidate();
        }

        void RefreshArticleRow(Article a)
        {
            foreach (ListViewItem it in lvArticles.Items)
                if (it.Tag == a)
                {
                    it.SubItems[5].Text = ArticleAccess(a);
                    it.ForeColor = a.Doi.Length == 0 && string.IsNullOrEmpty(a.OaUrl) ? Theme.Muted : lvArticles.ForeColor;
                    lvArticles.Invalidate(it.Bounds);
                    if (it.Selected) UpdateArticleInfo();
                    break;
                }
        }

        static KeyValuePair<string, Func<Task<List<Article>>>> AJob(string name, Func<Task<List<Article>>> f)
        {
            return new KeyValuePair<string, Func<Task<List<Article>>>>(name, f);
        }

        // ------------------------------------------------------------------ descărcare
        void DownloadSelectedArticles() { DownloadArticles(SelectedArticles()); }

        void DownloadArticles(List<Article> sel)
        {
            if (sel.Count == 0) return;
            int queued = 0;
            foreach (var a0 in sel)
            {
                var a = a0;
                if (string.IsNullOrEmpty(a.OaUrl) && a.Doi.Length == 0)
                {
                    if (sel.Count == 1 && a.PageUrl != null) { BrowserWatch.TrackArticle(a, a.PageUrl); OpenUrl(a.PageUrl); }
                    continue;
                }
                var item = new DownloadItem
                {
                    Name = ArticleFileName(a),
                    Source = a.Source == "Web" ? "Web" : !string.IsNullOrEmpty(a.OaUrl) ? a.Source : "Sci-Hub",
                    Folder = settings.DownloadFolder,
                    ExpectPdf = true,
                    StrictBook = true,     // link liber de pe un site oarecare: doar PDF, scanat antivirus
                    BrowserFallback = a.PageUrl ?? a.OaUrl,
                    Meta = new LibraryEntry
                    {
                        IsArticle = true,
                        Title = a.Title ?? "",
                        Authors = (a.Authors ?? new List<string>()).ToList(),
                        Year = a.Year,
                        Venue = a.Venue ?? "",
                        Language = a.Language ?? "",
                        Doi = a.Doi ?? "",
                        Origin = "app",
                        Source = a.Source == "Web" ? "Web" : !string.IsNullOrEmpty(a.OaUrl) ? a.Source : "Sci-Hub",
                        BrowserUrl = a.PageUrl ?? a.OaUrl ?? "",
                    },
                };
                item.GetCandidates = async (it, ct) =>
                {
                    var urls = new List<string>();
                    if (!string.IsNullOrEmpty(a.OaUrl)) urls.Add(a.OaUrl);
                    // PDF-ul liber de pe pagina articolului (revista, depozitul universității), înainte de Sci-Hub
                    string landing = a.PageUrl ?? (a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : null);
                    if (!a.Verified && landing != null)
                    {
                        it.Detail = "Caut PDF-ul pe pagina articolului…"; it.Notify();
                        try { foreach (var u in await LandingPdf.Find(landing, ct).ConfigureAwait(false)) if (!urls.Contains(u)) urls.Add(u); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { it.Log("Pagina articolului: " + Http.Inner(ex).Message); }
                    }
                    if (a.Doi.Length > 0)
                    {
                        it.Detail = "Caut PDF-ul după DOI…"; it.Notify();
                        try
                        {
                            var res = await SciHub.Resolve(a.Doi, ct).ConfigureAwait(false);
                            if (res.PdfUrl != null) urls.Add(res.PdfUrl);
                            if (it.BrowserFallback == null) it.BrowserFallback = res.BrowserFallback ?? res.PageUrl;
                            if (res.PdfUrl == null)
                            {
                                it.Log("Sci-Hub: " + (res.Attempts.Count > 0 ? string.Join(" | ", res.Attempts.Take(3)) : "nicio oglindă"));
                                foreach (var u in await LibraryFiles(it, a.Title, a.Authors, ct).ConfigureAwait(false)) if (!urls.Contains(u)) urls.Add(u);
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { it.Log("Sci-Hub: " + Http.Inner(ex).Message); }
                    }
                    if (urls.Count == 0) throw new Exception("niciun PDF găsit (nici liber, nici pe pagina articolului, nici după DOI, nici în LibGen, Randombook sau Anna's Archive)");
                    return urls;
                };
                AddDownload(item);
                queued++;
            }
            if (queued > 0)
            {
                ShowToast(GDownload, Theme.Accent, queued + (queued == 1 ? " articol în coadă" : " articole în coadă"), "Urmărește progresul în pagina Descărcări.", null);
                SetStatus(queued + (queued == 1 ? " articol adăugat" : " articole adăugate") + " în coada de descărcare.");
            }
            else SetStatus("Articolul ales nu are nici PDF liber, nici DOI. Încearcă „Caută pe tot internetul” din meniul clic-dreapta.");
        }

        static string ArticleFileName(Article a)
        {
            string author = a.Authors.Count > 0 ? DeepSearch.Surname(a.Authors[0]) : "";
            string title = a.Title.Length > 120 ? a.Title.Substring(0, 120) : a.Title;
            string name = (author.Length > 0 ? author + " - " : "") + title + (a.Year.HasValue ? " (" + a.Year + ")" : "");
            foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
            return Regex.Replace(name, @"\s+", " ").Trim() + ".pdf";
        }

        void CopyArticleReference()
        {
            var lines = SelectedArticles().Select(a =>
                (a.Authors.Count > 0 ? string.Join(", ", a.Authors.Take(6)) + (a.Authors.Count > 6 ? " et al." : "") + ". " : "") +
                (a.Year.HasValue ? "(" + a.Year + "). " : "") + a.Title + ". " + (a.Venue.Length > 0 ? a.Venue + ". " : "") +
                (a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : a.PageUrl ?? "")).ToList();
            if (lines.Count == 0) return;
            Clipboard.SetText(string.Join(Environment.NewLine, lines));
            SetStatus(lines.Count == 1 ? "Referința a fost copiată." : lines.Count + " referințe copiate.");
        }

        // ------------------------------------------------------------------ căutarea avansată
        DeepRequest ArticleDeepRequest()
        {
            string q = txtArtQuery.Text.Trim();
            var r = new DeepRequest { Title = q, Author = txtArtAuthor.Text.Trim(), Langs = ddArtDeepLangs.CheckedKeys, Thorough = cmbArtDeepDepth.SelectedIndex == 1, Article = true };
            string id = SciHub.NormalizeId(q);
            if (SciHub.IsDoi(id)) r.Doi = id;
            return r;
        }

        void DeepSearchSelectedArticle()
        {
            var a = SelectedArticles().FirstOrDefault();
            if (a == null) return;
            txtArtQuery.Text = a.Title;
            txtArtAuthor.Text = a.Authors.Count > 0 ? a.Authors[0] : "";
            segArticles.SelectedIndex = 2;
            DoArticleDeepSearch();
        }

        static Article ArticleFromHit(Book b)
        {
            var a = new Article
            {
                Title = b.Title ?? "", Source = b.Source, OaUrl = b.DirectUrls.FirstOrDefault(), PageUrl = b.InfoUrl, Note = b.Note, Year = b.Year,
                Verified = b.Note.StartsWith("verificat"), Language = b.Language ?? ""
            };
            if (b.Id != null && b.Id.StartsWith("doi:")) a.Doi = b.Id.Substring(4);
            a.Authors.AddRange(b.Authors);
            return a;
        }

        async void DoArticleDeepSearch()
        {
            if (artDeepCts != null) { artDeepCts.Cancel(); SetStatus("Căutarea avansată a fost oprită."); return; }
            var req = ArticleDeepRequest();
            if (req.Title.Length == 0) { Nudge(txtArtQuery, "Scrie titlul articolului pe care îl cauți pe internet."); return; }
            if (artCts != null) artCts.Cancel();
            var cts = new CancellationTokenSource();
            artDeepCts = cts;
            var ct = cts.Token;
            deepLog.Clear();
            Action<string> log = line => deepLog.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            log("Căutare avansată de articol: „" + req.Title + "”" + (req.Author.Length > 0 ? " de " + req.Author : "") + "  ·  limbi: " +
                (req.Langs.Count == 0 ? "doar originalul" : string.Join(", ", req.Langs)) + "  ·  " + (req.Thorough ? "completă" : "rapidă"));
            if (artJob != null) EndJob(artJob);
            artJob = BeginJob("Căutare avansată de articol: „" + req.Title + "”", navArticles, btnArtSearch);
            btnArtSearch.Text = "Oprește";
            btnArtSearch.Enabled = true;
            if (lvArticles != null) lvArticles.ResetUserWidths();
            artResults = new List<Article>();
            ShowArticles();
            artEmpty.Text = "Caut în indexurile academice, apoi pe internet…\nPDF-urile verificate apar aici pe măsură ce sunt găsite.";
            var sw = Stopwatch.StartNew();
            var prog = new DeepSearch.Progress();
            var seen = new HashSet<string>();
            Action label = () =>
            {
                if (artDeepCts != cts) return;
                lblArtResults.Text = "Căutare avansată  ·  " + artResults.Count + " rezultate  ·  " + prog.Queries + " interogări, " + prog.Pages + " pagini și " +
                                     prog.Files + " fișiere verificate  ·  " + sw.Elapsed.ToString(@"m\:ss");
            };
            Action refresh = () =>
            {
                if (artDeepCts != cts) return;
                ShowArticles();
                label();
            };
            // cronometrul curge secundă cu secundă, nu doar când se termină o etapă
            var clock = new System.Windows.Forms.Timer { Interval = 1000 };
            clock.Tick += (s, e) => label();
            clock.Start();
            SetStatus("Căutare avansată pentru „" + req.Title + "”. Poate dura câteva minute; o poți opri oricând.");
            try
            {
                await DeepSearch.Run(req,
                    b => BeginInvokeSafe(() =>
                    {
                        if (artDeepCts != cts || !seen.Add(b.Id ?? b.Title)) return;
                        var a = ArticleFromHit(b);
                        a.Rank = artResults.Count;
                        artResults.Add(a);
                        refresh();
                    }),
                    line => BeginInvokeSafe(() => log(line)),
                    p => BeginInvokeSafe(() => { prog = p; refresh(); }), ct);
                await Task.Delay(50);
                refresh();
                int verified = artResults.Count(a => a.Verified || (!string.IsNullOrEmpty(a.OaUrl) && a.Source != "Web"));
                lblArtResults.Text = artResults.Count + " rezultate pentru „" + req.Title + "”  ·  " + verified + " cu PDF  ·  " + sw.Elapsed.ToString(@"m\:ss");
                log("Gata: " + artResults.Count + " rezultate.");
                if (artResults.Count == 0)
                {
                    artEmpty.Text = "Nu am găsit niciun PDF verificat.\nPoți deschide aceleași căutări în browser (Google Scholar, Google, Yandex) cu butonul „Caută și în browser”.";
                    SetStatus("Niciun PDF verificat. Vezi „Jurnalul căutării” pentru detalii.");
                }
                else SetStatus("Căutarea avansată s-a terminat. Fișierele de pe internet sunt verificate la descărcare și scanate cu " + FileSafety.ScanPhrase + ".");
            }
            catch (OperationCanceledException) { log("Oprită de utilizator."); lblArtResults.Text = "Căutarea avansată a fost oprită  ·  " + artResults.Count + " rezultate"; }
            catch (Exception ex) { log("Eroare: " + Http.Inner(ex).Message); SetStatus("Căutarea avansată a eșuat: " + Http.Inner(ex).Message); }
            finally
            {
                clock.Stop();
                clock.Dispose();
                if (artDeepCts == cts)
                {
                    artDeepCts = null;
                    EndJob(artJob);
                    artJob = null;
                    btnArtSearch.Text = "Caută";
                    btnArtSearch.Enabled = true;
                }
            }
        }
    }
}
