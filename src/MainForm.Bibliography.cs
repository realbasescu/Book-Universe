using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Pagina Bibliografie: toată opera unui autor (cărți și articole), câte un rând pe lucrare (cu traducerile
    /// grupate în aceeași lucrare), detalii în dreapta, deschidere în browser și descărcare.
    /// </summary>
    public partial class MainForm
    {
        const string GBiblio = "";
        InputBox txtBiblio;
        DarkCombo cmbBiblioWhat, cmbBiblioShow;
        NeonButton btnBiblio;
        DarkListView lvBiblio, bdEditions;
        Label lblBiblio, biblioEmpty;
        LinkLabel lnkBiblioSuggest;
        DetailPane biblioPane;
        Panel biblioDetailBody, biblioMetaRows, biblioDetailScroll;
        Label biblioDetailEmpty, bdTitle, bdAuthors, bdExtra;
        Label bdType, bdYear, bdVenue, bdLangs, bdFormats, bdIds;
        NeonButton bdDownload, bdOpen, bdSources;
        CancellationTokenSource biblioCts;
        object biblioJob;
        Bibliography.Run biblioRun;
        string biblioAuthor = "";
        int biblioSortCol = -1;
        bool biblioSortAsc = true;
        const string BiblioEmptyText = "Scrie numele unui autor și apasă Caută.\nApar cărțile și articolele lui, câte un rând pe lucrare (traducerile aceleiași lucrări sunt grupate împreună).\n\n" +
                                       "„Oana Șerban” găsește doar autorii cu acest prenume (și „O. Șerban”); „Șerban” singur îi găsește pe toți.";

        Panel BuildBiblioPage()
        {
            Panel header;
            var page = NewPage("Bibliografie", "Toată opera unui autor: cărțile și articolele lui, cu traducerile grupate pe lucrări, detalii și descărcare.", out header);

            var search = new Card { Dock = DockStyle.Top, Height = S(112), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(10)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtBiblio = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtBiblio.Box.Font = Theme.Input;
            Theme.Cue(txtBiblio.Box, "Numele autorului, de ex. Mircea Eliade");
            txtBiblio.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SearchBiblio(true); } };
            btnBiblio = new NeonButton("Caută", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnBiblio.Fit();
            btnBiblio.Click += (s, e) =>
            {
                if (biblioCts != null) { biblioCts.Cancel(); SetStatus("Căutarea bibliografiei a fost oprită."); }
                else SearchBiblio(true);
            };
            EscClears(txtBiblio, ClearBiblio);
            Stack(row1, btnBiblio, Gap(DockStyle.Right, 8), ClearButton(ClearBiblio), Gap(DockStyle.Right, 10), txtBiblio);

            var row2 = FilterRow();
            cmbBiblioWhat = Combo(new[] { "Cărți și articole", "Doar cărți", "Doar articole" }, 150);
            cmbBiblioShow = Combo(new[] { "Toate lucrările", "Doar cele descărcabile" }, 180);
            cmbBiblioShow.SelectedIndexChanged += (s, e) => ShowBiblio();
            AddFilter(row2, "Caută", cmbBiblioWhat);
            AddFilter(row2, "Arată", cmbBiblioShow);
            row2.Visible = true;
            Stack(search, row1, row2);
            AutoHeight(search);

            // --- detalii (dreapta)
            var detail = new Card { Dock = DockStyle.Right, Width = S(360), Padding = new Padding(S(20), S(18), S(20), S(18)) };
            BuildBiblioDetail(detail);

            // --- lista de lucrări
            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblBiblio = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, Text = "Lucrări", UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            lnkBiblioSuggest = new LinkLabel
            {
                Dock = DockStyle.Right, AutoSize = true, Font = Theme.UI, TextAlign = ContentAlignment.MiddleRight, Visible = false, BackColor = Theme.Surface,
                LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, VisitedLinkColor = Theme.Accent, LinkBehavior = LinkBehavior.HoverUnderline, UseMnemonic = false,
                Padding = new Padding(0, S(7), 0, 0)
            };
            themeHooks.Add(() => { lnkBiblioSuggest.LinkColor = lnkBiblioSuggest.VisitedLinkColor = Theme.Accent; lnkBiblioSuggest.ActiveLinkColor = Theme.Accent2; lnkBiblioSuggest.BackColor = Theme.Surface; });
            lnkBiblioSuggest.LinkClicked += (s, e) =>
            {
                string exact = lnkBiblioSuggest.Tag as string;
                if (string.IsNullOrEmpty(exact)) return;
                txtBiblio.Text = exact;
                SearchBiblio(false);
            };
            Stack(resBar, lnkBiblioSuggest, lblBiblio);

            var infoBar = new Panel { Dock = DockStyle.Bottom, Height = S(44), BackColor = Theme.Surface, Padding = new Padding(S(14), S(6), S(14), 0) };
            infoBar.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true,
                Text = "Clic pe o lucrare: detalii, traduceri și ediții în dreapta. Dublu clic: descarcă lucrarea. Clic dreapta: deschide în browser sau alege sursa."
            });
            lvBiblio = new DarkListView { FillColumn = 0 };
            lvBiblio.AddColumn("Lucrare", 320, 185, 760, DarkListView.ColKind.Text);
            lvBiblio.AddColumn("An", 54, 46, 68, DarkListView.ColKind.Text, 56);
            lvBiblio.AddColumn("Tip", 82, 74, 100, DarkListView.ColKind.Pill, 86);
            lvBiblio.AddColumn("Limbi", 115, 74, 170, DarkListView.ColKind.Text, 110);
            lvBiblio.AddColumn("Formate", 120, 82, 185, DarkListView.ColKind.Pill, 124);
            lvBiblio.AddColumn("Surse", 175, 105, 250, DarkListView.ColKind.Text, 160);
            lvBiblio.CustomCell = e =>
            {
                var w = e.Item.Tag as Work;
                if (w == null) return false;
                if (e.ColumnIndex == 2) { DarkListView.Pill(e.Graphics, e.Bounds, w.IsArticle ? "articol" : "carte", w.IsArticle ? Theme.Accent2 : Theme.Accent); return true; }
                if (e.ColumnIndex == 4 && w.Formats.Count > 0)
                {
                    string f = w.Formats[0];
                    DarkListView.Pill(e.Graphics, e.Bounds, string.Join(", ", w.Formats), f == "fișă" || f == "doi" || f == "pagină" || f == "online" || f == "împrumut" || f == "previzualizare" ? Theme.Muted : FormatColor(f));
                    return true;
                }
                return false;
            };
            lvBiblio.SelectedIndexChanged += (s, e) => UpdateBiblioInfo();
            lvBiblio.DoubleClick += (s, e) => DownloadSelectedWorks();
            lvBiblio.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) DownloadSelectedWorks(); };
            lvBiblio.ColumnClick += (s, e) => SortBiblio(e.Column);
            lvBiblio.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă", (Action)DownloadSelectedWorks },
                new object[] { "Deschide linkul în browser", (Action)(() => OpenSelectedWorkInBrowser(null)) },
                new object[] { "Alege sursa (toate exemplarele)", (Action)OpenSelectedWork },
                null,
                new object[] { "Caută titlul în Cărți", (Action)(() => { var w = SelectedWorks().FirstOrDefault(); if (w != null) SearchTitleIn(w, false); }) },
                new object[] { "Caută titlul în Articole", (Action)(() => { var w = SelectedWorks().FirstOrDefault(); if (w != null) SearchTitleIn(w, true); }) },
                new object[] { "Copiază lista (titlu, an, limbi, formate, surse)", (Action)CopyBiblio });
            biblioEmpty = new Label { Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false, Text = BiblioEmptyText };
            Stack(listCard, resBar, infoBar, biblioEmpty, lvBiblio);
            lvBiblio.Visible = false;

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var gap = Gap(DockStyle.Right, 16);
            Stack(body, detail, gap, listCard);
            biblioPane = MakeDetailPane(lvBiblio, detail, gap);

            Stack(page, header, search, Gap(DockStyle.Top, 12), body);
            UpdateBiblioInfo();
            return page;
        }

        // ------------------------------------------------------------------ detaliile lucrării (dreapta)
        void BuildBiblioDetail(Card detail)
        {
            biblioDetailEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Selectează o lucrare din listă\npentru detalii, traduceri,\ndeschidere în browser și descărcare."
            };
            var emptyIcon = new Label { Dock = DockStyle.Top, Height = S(120), Font = Theme.IconsHuge, ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f), Text = GBiblio, TextAlign = ContentAlignment.BottomCenter, BackColor = Theme.Surface };
            themeHooks.Add(() => emptyIcon.ForeColor = Theme.Mix(Theme.Accent, Theme.Surface, 0.35f));
            var emptyWrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            var emptyTop = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            emptyTop.Controls.Add(CloseX("Ascunde panoul de detalii", () => biblioPane.Hide()));
            Stack(emptyWrap, emptyTop, emptyIcon, biblioDetailEmpty);

            biblioDetailBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Visible = false };
            var tagP = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            tagP.Controls.Add(CloseX("Ascunde detaliile (sau clic din nou pe lucrare)", () => biblioPane.Hide()));
            tagP.Controls.Add(Caption("Detalii lucrare"));

            bdTitle = Wrapped("", Theme.Title, Theme.Text);
            bdAuthors = Wrapped("", Theme.UI, Theme.Accent);
            biblioMetaRows = new Panel { Dock = DockStyle.Top, Height = S(6 * 30 + 8), BackColor = Theme.Surface, Padding = new Padding(0, S(8), 0, 0) };
            bdIds = BiblioMetaRow("DOI / ISBN");
            bdFormats = BiblioMetaRow("Formate");
            bdLangs = BiblioMetaRow("Limbi");
            bdVenue = BiblioMetaRow("Editură / Rev.");
            bdYear = BiblioMetaRow("An");
            bdType = BiblioMetaRow("Tip");

            var edHead = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface, Padding = new Padding(0, S(8), 0, 0) };
            edHead.Controls.Add(Caption("Ediții și traduceri (clic pentru selecție)"));
            bdEditions = new DarkListView { Dock = DockStyle.Top, Height = S(168), MultiSelect = false, FillColumn = 0 };
            bdEditions.AddColumn("Titlu / Sursă", 150, 110, 360, DarkListView.ColKind.Text);
            bdEditions.AddColumn("Limbă", 60, 48, 84, DarkListView.ColKind.Text, 62);
            bdEditions.AddColumn("Format", 54, 46, 74, DarkListView.ColKind.Text, 56);
            bdEditions.AddColumn("An", 44, 40, 54, DarkListView.ColKind.Text, 46);
            bdEditions.DoubleClick += (s, e) => DownloadSelectedEditionOrWork();
            bdEditions.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă ediția selectată", (Action)DownloadSelectedEditionOrWork },
                new object[] { "Deschide ediția în browser", (Action)(() => OpenSelectedWorkInBrowser(SelectedEdition())) });

            bdExtra = new Label { Dock = DockStyle.Top, AutoSize = false, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Surface, UseMnemonic = false, Padding = new Padding(0, S(8), 0, 0) };

            bdDownload = new NeonButton("Descarcă", GDownload, ButtonKind.Primary) { Dock = DockStyle.Top, Height = S(42) };
            bdDownload.Click += (s, e) => DownloadSelectedEditionOrWork();
            bdOpen = new NeonButton("Deschide în browser", GOpen, ButtonKind.Secondary) { Dock = DockStyle.Top };
            bdOpen.Click += (s, e) => OpenSelectedWorkInBrowser(SelectedEdition());
            bdSources = new NeonButton("Alege sursa în Cărți / Articole", GLink, ButtonKind.Ghost) { Dock = DockStyle.Top };
            bdSources.Click += (s, e) => OpenSelectedWork();
            var buttons = new Panel { Dock = DockStyle.Bottom, Height = S(10 + 42 + 8 + 36 + 6 + 34), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0) };
            Stack(buttons, bdDownload, Gap(DockStyle.Top, 8), bdOpen, Gap(DockStyle.Top, 6), bdSources);

            biblioDetailScroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, AutoScroll = true };
            Stack(biblioDetailScroll, bdTitle, Gap(DockStyle.Top, 4), bdAuthors, biblioMetaRows, edHead, bdEditions, bdExtra);
            Stack(biblioDetailBody, tagP, buttons, biblioDetailScroll);
            Stack(detail, biblioDetailBody, emptyWrap);
            detail.Resize += (s, e) => LayoutBiblioDetail();
        }

        Label BiblioMetaRow(string key)
        {
            var row = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Surface };
            var k = Caption(key);
            k.Location = new Point(0, S(8));
            var v = new Label { AutoSize = false, Location = new Point(S(96), S(4)), Height = S(22), Font = Theme.UI, ForeColor = Theme.TextSoft, BackColor = Theme.Surface, AutoEllipsis = true, UseMnemonic = false };
            v.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            row.Controls.Add(k);
            row.Controls.Add(v);
            row.Resize += (s, e) => v.Width = Math.Max(10, row.Width - S(96));
            row.Paint += (s, e) => { using (var p = new Pen(Theme.Mix(Theme.Border, Theme.Surface, 0.4f))) e.Graphics.DrawLine(p, 0, row.Height - 1, row.Width, row.Height - 1); };
            biblioMetaRows.Controls.Add(row);
            return v;
        }

        void LayoutBiblioDetail()
        {
            if (biblioDetailScroll == null) return;
            int w = biblioDetailScroll.ClientSize.Width;
            foreach (var l in new[] { bdTitle, bdAuthors, bdExtra }) l.Width = w;
            FitHeight(bdTitle, 4);
            FitHeight(bdAuthors, 2);
            FitHeight(bdExtra, 8);
            if (bdEditions != null && bdEditions.Visible) bdEditions.FitColumns(false);
        }

        object SelectedEdition()
        {
            if (bdEditions == null || bdEditions.SelectedItems.Count == 0) return null;
            return bdEditions.SelectedItems[0].Tag;
        }

        void UpdateBiblioInfo()
        {
            if (biblioDetailBody == null) return;
            var sel = SelectedWorks();
            biblioDetailBody.Visible = sel.Count > 0;
            biblioDetailEmpty.Parent.Visible = sel.Count == 0;
            if (sel.Count == 0) return;

            if (sel.Count == 1)
            {
                var w = sel[0];
                bdTitle.Text = w.Title;
                bdAuthors.Text = w.Authors.Count > 0 ? string.Join(", ", w.Authors.Take(6)) + (w.Authors.Count > 6 ? " et al." : "") : biblioAuthor;
                bdType.Text = w.IsArticle ? "Articol" : "Carte";
                bdType.ForeColor = w.IsArticle ? Theme.Accent2 : Theme.Accent;
                bdYear.Text = w.Year.HasValue ? (w.MaxYear.HasValue ? w.Year.Value + " – " + w.MaxYear.Value : w.Year.Value.ToString()) : "—";
                bdVenue.Text = w.Venue.Length > 0 ? w.Venue : "—";
                bdLangs.Text = w.Languages.Count > 0 ? string.Join(", ", w.Languages) : "—";
                bdFormats.Text = w.Formats.Count > 0 ? string.Join(", ", w.Formats).ToUpperInvariant() : "—";
                string ids = string.Join(" · ", new[] { w.Doi.Length > 0 ? "DOI " + w.Doi : "", w.Isbn.Length > 0 ? "ISBN " + w.Isbn : "" }.Where(x => x.Length > 0));
                bdIds.Text = ids.Length > 0 ? ids : "—";

                bdEditions.BeginUpdate();
                bdEditions.Items.Clear();
                foreach (var b in w.Books)
                {
                    string lang = Languages.DisplayFor(b.Language, b.Title, false);
                    string fmt = Bibliography.FormatOf(b).ToUpperInvariant();
                    string label = b.Title + " · " + ShortSource(b.Source);
                    var it = new ListViewItem(new[] { label, lang.Length > 0 ? lang : "—", fmt, b.Year.HasValue ? b.Year.Value.ToString() : "—" }) { Tag = b };
                    bdEditions.Items.Add(it);
                }
                foreach (var a in w.Articles)
                {
                    string lang = Languages.DisplayFor(a.Language, a.Title, false);
                    string fmt = !string.IsNullOrEmpty(a.OaUrl) ? "PDF" : a.Doi.Length > 0 ? "DOI" : "pagină";
                    string label = a.Title + " · " + a.Source;
                    var it = new ListViewItem(new[] { label, lang.Length > 0 ? lang : "—", fmt, a.Year.HasValue ? a.Year.Value.ToString() : "—" }) { Tag = a };
                    bdEditions.Items.Add(it);
                }
                bdEditions.EndUpdate();
                bdEditions.Visible = bdEditions.Items.Count > 0;
                bdEditions.Height = S(Math.Min(210, Math.Max(92, 34 + bdEditions.Items.Count * 28)));
                if (bdEditions.Visible) { bdEditions.ResetUserWidths(); bdEditions.FitColumn(); }

                var extra = new List<string>();
                if (w.AlternateTitles.Count > 0) extra.Add("Alte titluri / traduceri:\n• " + string.Join("\n• ", w.AlternateTitles.Take(6)));
                if (w.Abstract.Length > 0) extra.Add("Rezumat:\n" + w.Abstract);
                bdExtra.Text = string.Join("\n\n", extra);
                biblioMetaRows.Visible = true;

                bool canDl = Downloadable(w);
                bdDownload.Text = canDl ? "Descarcă" : "Caută fișierele";
                bdDownload.Enabled = true;
                bdOpen.Enabled = WorkBrowserUrl(w, null) != null;
                bdSources.Visible = true;
                bdSources.Text = w.IsArticle ? "Deschide în Articole" : "Alege sursa în Cărți (" + Math.Max(1, w.Books.Count) + ")";
            }
            else
            {
                bdTitle.Text = sel.Count + " lucrări selectate";
                bdAuthors.Text = sel.Count(Downloadable) + " descărcabile";
                biblioMetaRows.Visible = false;
                bdEditions.Visible = false;
                bdExtra.Text = "Toate vor fi puse în coada de descărcare.";
                bdDownload.Text = "Descarcă toate (" + sel.Count + ")";
                bdDownload.Enabled = true;
                bdOpen.Enabled = sel.Any(x => WorkBrowserUrl(x, null) != null);
                bdSources.Visible = false;
            }
            LayoutBiblioDetail();
            biblioDetailScroll.AutoScrollPosition = new Point(0, 0);
        }

        void ClearBiblio()
        {
            if (biblioCts != null) biblioCts.Cancel();
            txtBiblio.Text = "";
            biblioRun = null;
            biblioAuthor = "";
            lnkBiblioSuggest.Visible = false;
            lnkBiblioSuggest.Tag = null;
            lvBiblio.Items.Clear();
            lvBiblio.Visible = false;
            biblioEmpty.Visible = true;
            biblioEmpty.Text = BiblioEmptyText;
            lblBiblio.Text = "Lucrări";
            UpdateBiblioInfo();
            txtBiblio.Box.Focus();
        }

        async void SearchBiblio(bool allowCorrection)
        {
            string q = txtBiblio.Text.Trim();
            if (q.Length == 0) { Nudge(txtBiblio, "Scrie numele autorului."); return; }
            if (biblioCts != null) biblioCts.Cancel();
            var cts = new CancellationTokenSource();
            biblioCts = cts;
            var ct = cts.Token;
            int what = cmbBiblioWhat.SelectedIndex;
            biblioAuthor = q;
            biblioRun = null;
            biblioSortCol = -1;
            lnkBiblioSuggest.Visible = false;
            lnkBiblioSuggest.Tag = null;
            if (biblioJob != null) EndJob(biblioJob);
            biblioJob = BeginJob("Caut bibliografia lui „" + q + "”", navBiblio, btnBiblio);
            btnBiblio.Text = "Oprește";
            if (lvBiblio != null) lvBiblio.ResetUserWidths();
            lvBiblio.Items.Clear();
            lvBiblio.Visible = false;
            biblioEmpty.Visible = true;
            biblioEmpty.Text = "Caut cărțile și articolele lui „" + q + "” în toate sursele…\n(cărțile: aceleași 9 surse ca la Cărți; articolele: Crossref, OpenAlex, CORE, DOAJ)";
            lblBiblio.Text = "Caut…";
            UpdateBiblioInfo();
            var sw = Stopwatch.StartNew();
            try
            {
                var langs = (settings.TopicLangs ?? "ro,en").Split(',').ToList();
                var run = await Bibliography.Collect(q, what != 2, what != 1, langs, allowCorrection, ct, part =>
                {
                    BeginInvokeSafe(() =>
                    {
                        if (biblioCts != cts) return;
                        biblioRun = part;
                        if (!string.IsNullOrEmpty(part.CorrectedAuthor))
                        {
                            biblioAuthor = part.CorrectedAuthor;
                            lnkBiblioSuggest.Text = "Am căutat „" + part.CorrectedAuthor + "” · caută exact „" + q + "”";
                            lnkBiblioSuggest.Tag = q;
                            lnkBiblioSuggest.Visible = true;
                        }
                        ShowBiblio();
                        lblBiblio.Text = BiblioSummary(part) + "  ·  caut în continuare" + (part.BooksDone ? " articolele" : part.ArticlesDone ? " cărțile" : "") + "…";
                    });
                });
                if (biblioCts != cts) return;
                biblioRun = run;
                if (!string.IsNullOrEmpty(run.CorrectedAuthor))
                {
                    biblioAuthor = run.CorrectedAuthor;
                    lnkBiblioSuggest.Text = "Am căutat „" + run.CorrectedAuthor + "” · caută exact „" + q + "”";
                    lnkBiblioSuggest.Tag = q;
                    lnkBiblioSuggest.Visible = true;
                }
                ShowBiblio();
                lblBiblio.Text = run.Works.Count == 0 ? "Nicio lucrare găsită pentru „" + biblioAuthor + "”" : BiblioSummary(run) + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                if (run.Works.Count == 0) biblioEmpty.Text = "Nicio lucrare a lui „" + biblioAuthor + "”.\nVerifică numele (cu sau fără diacritice, prenumele întreg) sau caută doar numele de familie.";
                SetStatus((run.Works.Count == 0 ? "Niciun rezultat." : "Gata: " + run.Works.Count + " lucrări.") +
                          (run.Errors.Count > 0 ? "   (indisponibile: " + string.Join("; ", run.Errors.Take(4)) + ")" : ""));
                if (lvBiblio.Items.Count > 0 && lvBiblio.SelectedItems.Count == 0) lvBiblio.Items[0].Selected = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { lblBiblio.Text = "Căutarea a eșuat"; SetStatus("Căutarea bibliografiei a eșuat: " + Http.Inner(ex).Message, Tone.Error); }
            finally
            {
                if (biblioCts == cts)
                {
                    biblioCts = null;
                    EndJob(biblioJob);
                    biblioJob = null;
                    btnBiblio.Text = "Caută";
                }
            }
        }

        static string BiblioSummary(Bibliography.Run run)
        {
            var langs = run.Works.SelectMany(w => w.Languages).GroupBy(l => l).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(5).ToList();
            return run.Works.Count + " lucrări: " + run.Books + " cărți, " + run.Articles + " articole" + (langs.Count > 0 ? "  ·  " + string.Join(", ", langs) : "");
        }

        static bool Downloadable(Work w)
        {
            if (w.Books.Any(v => v.Access == BookAccess.File)) return true;
            return w.Articles.Any(a => !string.IsNullOrEmpty(a.OaUrl) || a.Doi.Length > 0);
        }

        List<Work> VisibleWorks()
        {
            if (biblioRun == null) return new List<Work>();
            var list = biblioRun.Works.Where(w => cmbBiblioShow.SelectedIndex == 0 || Downloadable(w)).ToList();
            if (biblioSortCol < 0) return list;
            Func<Work, IComparable> key;
            switch (biblioSortCol)
            {
                case 1: key = w => w.Year ?? (biblioSortAsc ? int.MaxValue : int.MinValue); break;
                case 2: key = w => w.IsArticle ? 1 : 0; break;
                case 3: key = w => string.Join(", ", w.Languages); break;
                case 4: key = w => string.Join(", ", w.Formats); break;
                case 5: key = w => w.Sources.Count; break;
                default: key = w => Relevance.Fold(w.Title); break;
            }
            return (biblioSortAsc ? list.OrderBy(key) : list.OrderByDescending(key)).ToList();
        }

        void SortBiblio(int col)
        {
            if (biblioSortCol == col) biblioSortAsc = !biblioSortAsc;
            else { biblioSortCol = col; biblioSortAsc = col != 1 && col != 5; }
            ShowBiblio();
        }

        void ShowBiblio()
        {
            var sel = SelectedWorks().FirstOrDefault();
            var list = VisibleWorks();
            lvBiblio.BeginUpdate();
            lvBiblio.Items.Clear();
            foreach (var w in list)
            {
                string title = w.Title + (w.Venue.Length > 0 && w.IsArticle ? "  —  " + w.Venue : "");
                var it = new ListViewItem(title) { Tag = w };
                it.SubItems.Add(w.Year.HasValue ? w.Year.Value.ToString() : "—");
                it.SubItems.Add(w.IsArticle ? "articol" : "carte");
                it.SubItems.Add(w.Languages.Count > 0 ? string.Join(", ", w.Languages) : "—");
                it.SubItems.Add(w.Formats.Count > 0 ? string.Join(", ", w.Formats) : "—");
                it.SubItems.Add(string.Join(", ", w.Sources.Select(ShortSource)) + (w.Copies > 1 ? "  (" + w.Copies + ")" : ""));
                it.ToolTipText = (w.Authors.Count > 0 ? string.Join(", ", w.Authors.Take(4)) : "") + (w.Copies > 1 ? "\n" + w.Copies + " exemplare/traduceri" : "");
                lvBiblio.Items.Add(it);
                if (w == sel) it.Selected = true;
            }
            lvBiblio.EndUpdate();
            lvBiblio.Visible = lvBiblio.Items.Count > 0;
            biblioEmpty.Visible = !lvBiblio.Visible;
            if (lvBiblio.Visible) lvBiblio.FitColumn();
            if (biblioRun != null && biblioRun.Works.Count > 0 && list.Count == 0) { biblioEmpty.Text = "Nicio lucrare descărcabilă. Alege „Toate lucrările” la „Arată”."; }
            UpdateBiblioInfo();
        }

        List<Work> SelectedWorks()
        {
            return lvBiblio == null ? new List<Work>() : lvBiblio.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as Work).Where(w => w != null).ToList();
        }

        void DownloadSelectedEditionOrWork()
        {
            var ed = SelectedEdition();
            if (ed is Book)
            {
                var b = (Book)ed;
                var w = SelectedWorks().FirstOrDefault();
                var pool = biblioRun != null ? biblioRun.Works.SelectMany(x => x.Books).ToList() : (w != null ? w.Books : new List<Book> { b });
                DownloadBooks(new List<Book> { b }, pool);
                return;
            }
            if (ed is Article)
            {
                DownloadArticles(new List<Article> { (Article)ed });
                return;
            }
            DownloadSelectedWorks();
        }

        /// <summary>Descarcă lucrările: o carte din cea mai bună sursă (cu celelalte ca rezervă), un articol ca PDF (liber, apoi DOI).</summary>
        void DownloadSelectedWorks()
        {
            var sel = SelectedWorks();
            if (sel.Count == 0) return;
            var books = new List<Book>();
            var arts = new List<Article>();
            foreach (var w in sel)
            {
                var fileBook = w.Books.FirstOrDefault(v => v.Access == BookAccess.File);
                if (fileBook != null) books.Add(fileBook);
                else if (w.Articles.Any(a => !string.IsNullOrEmpty(a.OaUrl) || a.Doi.Length > 0))
                    arts.Add(w.Articles.OrderBy(a => string.IsNullOrEmpty(a.OaUrl) ? 1 : 0).ThenBy(a => a.Doi.Length > 0 ? 0 : 1).First());
                else if (w.Book != null) books.Add(w.Book);
                else if (w.Articles.Count > 0) arts.Add(w.Articles[0]);
            }
            if (books.Count > 0)
            {
                var pool = biblioRun != null ? biblioRun.Works.SelectMany(w => w.Books).ToList() : books;
                DownloadBooks(books, pool);
            }
            if (arts.Count > 0) DownloadArticles(arts);
        }

        static string WorkBrowserUrl(Work w, object edition)
        {
            if (edition is Book) return BookPage((Book)edition, true) ?? BookPage((Book)edition, false);
            if (edition is Article)
            {
                var a = (Article)edition;
                return a.PageUrl ?? a.OaUrl ?? (a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : null);
            }
            if (w == null) return null;
            foreach (var b in w.Books)
            {
                string u = BookPage(b, true) ?? BookPage(b, false);
                if (u != null) return u;
            }
            foreach (var a in w.Articles)
            {
                string u = a.PageUrl ?? a.OaUrl ?? (a.Doi.Length > 0 ? "https://doi.org/" + a.Doi : null);
                if (u != null) return u;
            }
            return null;
        }

        void OpenSelectedWorkInBrowser(object edition)
        {
            var sel = SelectedWorks();
            if (sel.Count == 0) return;
            int opened = 0;
            foreach (var w in sel.Take(5))
            {
                string url = WorkBrowserUrl(w, sel.Count == 1 ? edition : null);
                if (url == null) continue;
                BrowserWatch.TrackWork(w, url);
                OpenUrl(url);
                opened++;
            }
            if (opened == 0) SetStatus("Lucrarea selectată nu are un link web.", Tone.Warning);
            else SetStatus(opened == 1 ? "Deschis în browser: " + sel[0].Title : opened + " lucrări deschise în browser.");
        }

        /// <summary>Toate exemplarele lucrării, în pagina Cărți (de unde se alege sursa) sau în pagina Articole.</summary>
        void OpenSelectedWork()
        {
            var w = SelectedWorks().FirstOrDefault();
            if (w == null) return;
            if (w.Books.Count == 0 && w.Articles.Count > 0)
            {
                ShowPage(pageArticles, navArticles);
                if (artMode == 0) segArticles.SelectedIndex = 1;
                artResults = w.Articles.ToList();
                artSortCol = -1;
                ShowArticles();
                lblArtResults.Text = w.Articles.Count + (w.Articles.Count == 1 ? " înregistrare" : " înregistrări") + " pentru „" + ShortTitle(w.Title) + "” (din Bibliografie)";
                if (lvArticles.Items.Count > 0) { lvArticles.Items[0].Selected = true; lvArticles.Focus(); }
                StartArticleChecks(artResults);
                return;
            }
            if (w.Books.Count > 0)
            {
                ShowPage(pageBooks, navBooks);
                var vs = w.Books.Select(v => v.Copy()).ToList();
                ShowFilesView(w.Book ?? vs[0], vs, vs.Count + (vs.Count == 1 ? " exemplar" : " exemplare") + " pentru „" + ShortTitle(w.Title) + "” (din Bibliografie)");
            }
        }

        void SearchTitleIn(Work w, bool articles)
        {
            if (articles)
            {
                ShowPage(pageArticles, navArticles);
                segArticles.SelectedIndex = 1;
                cmbArtField.SelectedIndex = 1;
                txtArtQuery.Text = Bibliography.MainTitleLoose(w.Title);
                SearchArticles();
            }
            else
            {
                ShowPage(pageBooks, navBooks);
                segBooks.SelectedIndex = 0;
                txtQuery.Text = ShortTitle(w.Title);
                cmbColumn.SelectedIndex = 0;
                DoSearch();
            }
        }

        void CopyBiblio()
        {
            var list = VisibleWorks();
            if (list.Count == 0) return;
            var lines = list.Select(w => string.Join("\t", w.Title, w.Year.HasValue ? w.Year.Value.ToString() : "", w.IsArticle ? "articol" : "carte",
                                                    string.Join(", ", w.Languages), string.Join(", ", w.Formats), string.Join(", ", w.Sources)));
            Clipboard.SetText("Bibliografie: " + biblioAuthor + Environment.NewLine + string.Join(Environment.NewLine, lines));
            SetStatus("Am copiat " + list.Count + " lucrări.");
        }
    }
}
