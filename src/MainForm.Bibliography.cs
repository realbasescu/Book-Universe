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
    /// Pagina Bibliografie: toată opera unui autor (cărți și articole), câte un rând pe lucrare, cu limbile, formatele și sursele
    /// ei. Căutarea e cea din Bibliography (aceeași ca pe Android); descărcarea folosește mecanismele paginilor Cărți și Articole.
    /// </summary>
    public partial class MainForm
    {
        const string GBiblio = "";
        InputBox txtBiblio;
        DarkCombo cmbBiblioWhat, cmbBiblioShow;
        NeonButton btnBiblio;
        DarkListView lvBiblio;
        Label lblBiblio, biblioEmpty;
        CancellationTokenSource biblioCts;
        object biblioJob;
        Bibliography.Run biblioRun;
        string biblioAuthor = "";
        int biblioSortCol = -1;
        bool biblioSortAsc = true;
        const string BiblioEmptyText = "Scrie numele unui autor și apasă Caută.\nApar cărțile și articolele lui, câte un rând pe lucrare, cu limbile, formatele și sursele ei.\n\n" +
                                       "„Oana Șerban” găsește doar autorii cu acest prenume (și „O. Șerban”); „Șerban” singur îi găsește pe toți.";

        Panel BuildBiblioPage()
        {
            Panel header;
            var page = NewPage("Bibliografie", "Toată opera unui autor: cărțile și articolele lui, cu limbile, formatele și sursele fiecărei lucrări.", out header);

            var search = new Card { Dock = DockStyle.Top, Height = S(112), Glow = true, Padding = new Padding(S(16), S(14), S(16), S(10)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtBiblio = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtBiblio.Box.Font = Theme.Input;
            Theme.Cue(txtBiblio.Box, "Numele autorului, de ex. Mircea Eliade");
            txtBiblio.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SearchBiblio(); } };
            btnBiblio = new NeonButton("Caută", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnBiblio.Fit();
            btnBiblio.Click += (s, e) =>
            {
                if (biblioCts != null) { biblioCts.Cancel(); SetStatus("Căutarea bibliografiei a fost oprită."); }
                else SearchBiblio();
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

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblBiblio = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, Text = "Lucrări", UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            resBar.Controls.Add(lblBiblio);
            var infoBar = new Panel { Dock = DockStyle.Bottom, Height = S(44), BackColor = Theme.Surface, Padding = new Padding(S(14), S(6), S(14), 0) };
            infoBar.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true,
                Text = "Dublu clic: descarcă lucrarea (cartea din cea mai bună sursă, articolul ca PDF). Clic dreapta: alege sursa sau deschide lucrarea în Cărți / Articole."
            });
            lvBiblio = new DarkListView { FillColumn = 0 };
            foreach (var c in new object[] { "Lucrare", 330, "An", 56, "Tip", 72, "Limbi", 130, "Formate", 150, "Surse", 220 })
                if (c is string) lvBiblio.Columns.Add((string)c); else lvBiblio.Columns[lvBiblio.Columns.Count - 1].Width = S((int)c);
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
            lvBiblio.DoubleClick += (s, e) => DownloadSelectedWorks();
            lvBiblio.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) DownloadSelectedWorks(); };
            lvBiblio.ColumnClick += (s, e) => SortBiblio(e.Column);
            lvBiblio.ContextMenuStrip = DarkMenu(
                new object[] { "Descarcă", (Action)DownloadSelectedWorks },
                new object[] { "Alege sursa (toate exemplarele)", (Action)OpenSelectedWork },
                null,
                new object[] { "Caută titlul în Cărți", (Action)(() => { var w = SelectedWorks().FirstOrDefault(); if (w != null) SearchTitleIn(w, false); }) },
                new object[] { "Caută titlul în Articole", (Action)(() => { var w = SelectedWorks().FirstOrDefault(); if (w != null) SearchTitleIn(w, true); }) },
                new object[] { "Copiază lista (titlu, an, limbi, formate, surse)", (Action)CopyBiblio });
            biblioEmpty = new Label { Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false, Text = BiblioEmptyText };
            Stack(listCard, resBar, infoBar, biblioEmpty, lvBiblio);
            lvBiblio.Visible = false;

            Stack(page, header, search, Gap(DockStyle.Top, 12), listCard);
            return page;
        }

        void ClearBiblio()
        {
            if (biblioCts != null) biblioCts.Cancel();
            txtBiblio.Text = "";
            biblioRun = null;
            biblioAuthor = "";
            lvBiblio.Items.Clear();
            lvBiblio.Visible = false;
            biblioEmpty.Visible = true;
            biblioEmpty.Text = BiblioEmptyText;
            lblBiblio.Text = "Lucrări";
            txtBiblio.Box.Focus();
        }

        async void SearchBiblio()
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
            if (biblioJob != null) EndJob(biblioJob);
            biblioJob = BeginJob("Caut bibliografia lui „" + q + "”", navBiblio, btnBiblio);
            btnBiblio.Text = "Oprește";
            lvBiblio.Items.Clear();
            lvBiblio.Visible = false;
            biblioEmpty.Visible = true;
            biblioEmpty.Text = "Caut cărțile și articolele lui „" + q + "” în toate sursele…\n(cărțile: aceleași 9 surse ca la Cărți; articolele: Crossref, OpenAlex, CORE, DOAJ)";
            lblBiblio.Text = "Caut…";
            var sw = Stopwatch.StartNew();
            try
            {
                var langs = (settings.TopicLangs ?? "ro,en").Split(',').ToList();
                var run = await Bibliography.Collect(q, what != 2, what != 1, langs, ct, part =>
                {
                    BeginInvokeSafe(() =>
                    {
                        if (biblioCts != cts) return;
                        biblioRun = part;
                        ShowBiblio();
                        lblBiblio.Text = BiblioSummary(part) + "  ·  caut în continuare" + (part.BooksDone ? " articolele" : part.ArticlesDone ? " cărțile" : "") + "…";
                    });
                });
                if (biblioCts != cts) return;
                biblioRun = run;
                ShowBiblio();
                lblBiblio.Text = run.Works.Count == 0 ? "Nicio lucrare găsită pentru „" + q + "”" : BiblioSummary(run) + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                if (run.Works.Count == 0) biblioEmpty.Text = "Nicio lucrare a lui „" + q + "”.\nVerifică numele (cu sau fără diacritice, prenumele întreg) sau caută doar numele de familie.";
                SetStatus((run.Works.Count == 0 ? "Niciun rezultat." : "Gata: " + run.Works.Count + " lucrări.") +
                          (run.Errors.Count > 0 ? "   (indisponibile: " + string.Join("; ", run.Errors.Take(4)) + ")" : ""));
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
            if (w.IsArticle) return w.Articles.Any(a => !string.IsNullOrEmpty(a.OaUrl) || a.Doi.Length > 0);
            return (w.Book.Variants ?? new List<Book> { w.Book }).Any(v => v.Access == BookAccess.File);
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
                it.ToolTipText = (w.Authors.Count > 0 ? string.Join(", ", w.Authors.Take(4)) : "") + (w.Copies > 1 ? "\n" + w.Copies + " exemplare: clic dreapta → Alege sursa" : "");
                lvBiblio.Items.Add(it);
                if (w == sel) it.Selected = true;
            }
            lvBiblio.EndUpdate();
            lvBiblio.Visible = lvBiblio.Items.Count > 0;
            biblioEmpty.Visible = !lvBiblio.Visible;
            if (lvBiblio.Visible) lvBiblio.FitColumn();
            if (biblioRun != null && biblioRun.Works.Count > 0 && list.Count == 0) { biblioEmpty.Text = "Nicio lucrare descărcabilă. Alege „Toate lucrările” la „Arată”."; }
        }

        List<Work> SelectedWorks()
        {
            return lvBiblio == null ? new List<Work>() : lvBiblio.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as Work).Where(w => w != null).ToList();
        }

        /// <summary>Descarcă lucrările: o carte din cea mai bună sursă (cu celelalte ca rezervă), un articol ca PDF (liber, apoi DOI).</summary>
        void DownloadSelectedWorks()
        {
            var sel = SelectedWorks();
            if (sel.Count == 0) return;
            var books = sel.Where(w => !w.IsArticle).Select(w => w.Book).ToList();
            var arts = sel.Where(w => w.IsArticle).Select(w => w.Articles.OrderBy(a => string.IsNullOrEmpty(a.OaUrl) ? 1 : 0).ThenBy(a => a.Doi.Length > 0 ? 0 : 1).First()).ToList();
            if (books.Count > 0)
            {
                var pool = biblioRun != null ? biblioRun.Works.Where(w => !w.IsArticle).Select(w => w.Book).ToList() : books;
                // la o carte fără fișier (doar fișă), se caută fișierele în pagina Cărți
                DownloadBooks(books.Select(b => (b.Variants ?? new List<Book> { b }).FirstOrDefault(v => v.Access == BookAccess.File) ?? b).ToList(), pool);
            }
            if (arts.Count > 0) DownloadArticles(arts);
        }

        /// <summary>Toate exemplarele lucrării, în pagina Cărți (de unde se alege sursa) sau în pagina Articole.</summary>
        void OpenSelectedWork()
        {
            var w = SelectedWorks().FirstOrDefault();
            if (w == null) return;
            if (w.IsArticle)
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
            ShowPage(pageBooks, navBooks);
            var vs = (w.Book.Variants ?? new List<Book> { w.Book }).Select(v => v.Copy()).ToList();
            ShowFilesView(w.Book, vs, vs.Count + (vs.Count == 1 ? " exemplar" : " exemplare") + " pentru „" + ShortTitle(w.Title) + "” (din Bibliografie)");
        }

        void SearchTitleIn(Work w, bool articles)
        {
            if (articles)
            {
                ShowPage(pageArticles, navArticles);
                segArticles.SelectedIndex = 1;
                cmbArtField.SelectedIndex = 1;
                txtArtQuery.Text = Relevance.MainTitle(w.Title);
                SearchArticles();
            }
            else
            {
                // căutarea precisă, după titlu: toate edițiile și traducerile cu acest titlu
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
