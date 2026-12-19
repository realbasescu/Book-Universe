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
    /// <summary>Pagina Cărți: căutarea tematică, căutarea avansată și fișele din catalog (cărți fără fișier).</summary>
    public partial class MainForm
    {
        /// <summary>Starea unui mod al paginii Cărți (precisă, tematică, avansată): fiecare își păstrează căutarea și rezultatele.</summary>
        class BookTab
        {
            public List<Book> Results = new List<Book>();
            public List<Book> Back;                  // rezultatele la care duce „Înapoi”
            public string BackLabel, BackLinkText, BackLinkQuery;
            public string Label = "Rezultate", Empty, Query = "", Author = "";
            public string LinkText, LinkQuery;       // „Ai vrut să scrii…?”, „← Înapoi…”
            public bool Searched;                    // până la prima căutare rămâne textul de bun venit
        }

        readonly BookTab[] bookTabs = { new BookTab(), new BookTab(), new BookTab() };
        BookTab CurTab { get { return bookTabs[bookMode]; } }
        List<Book> lastResults { get { return CurTab.Results; } set { CurTab.Results = value; } }
        bool booksSearched { get { return CurTab.Searched; } set { CurTab.Searched = value; } }

        /// <summary>Rezultatele unui mod; dacă e cel afișat, lista se actualizează păstrând selecția.</summary>
        void TabBooks(BookTab tab, List<Book> books)
        {
            if (tab != CurTab) { tab.Results = books; return; }
            ShowKeepingSelection(books);
        }

        void TabLabel(BookTab tab, string text)
        {
            tab.Label = text;
            if (tab == CurTab) lblResults.Text = text;
        }

        void TabEmpty(BookTab tab, string text)
        {
            tab.Empty = text;
            if (tab == CurTab) booksEmpty.Text = text;
        }

        void TabLink(BookTab tab, string text, string query)
        {
            tab.LinkText = text;
            tab.LinkQuery = query;
            if (tab != CurTab) return;
            if (text != null) lnkSuggest.Text = text;
            lnkSuggest.Visible = text != null;
        }
        CancellationTokenSource fileCheckCts, deepCts;
        readonly List<string> deepLog = new List<string>();

        // ------------------------------------------------------------------ coloana „Disponibilitate”
        static string AccessText(Book b)
        {
            if (b.FileCheck != null) return b.FileCheck;
            switch (b.Access)
            {
                case BookAccess.File:
                    if (b.Source == "Web") return b.Note.StartsWith("verificat") ? "fișier verificat" : "fișier probabil";
                    return "descărcabil";
                case BookAccess.Free: return "liber online";
                case BookAccess.Borrow: return "împrumut online";
                case BookAccess.Page: return "pagină web";
                case BookAccess.Preview: return "previzualizare";
                default: return "doar fișă";
            }
        }

        static Color AccessColor(Book b)
        {
            string t = AccessText(b);
            if (t == "descărcabil" || t == "fișier verificat" || Regex.IsMatch(t, @"^\d+ fișier")) return Theme.Success;
            if (t == "fișier probabil" || t == "previzualizare") return Theme.Warning;
            if (t == "liber online" || t == "pagină web") return Theme.Accent;
            if (t == "împrumut online") return Theme.Ink(0xFB923C);
            if (t.StartsWith("caut")) return Theme.Accent2;
            return Theme.Muted;
        }

        void RefreshBookRow(Book b)
        {
            foreach (ListViewItem it in lvBooks.Items)
                if (it.Tag == b)
                {
                    it.SubItems[3].Text = Languages.DisplayFor(b.Language, b.Title, false);
                    it.SubItems[4].Text = b.FileSize;
                    it.SubItems[5].Text = b.FileType;
                    it.SubItems[6].Text = AccessText(b);
                    lvBooks.Invalidate(it.Bounds);
                    if (it.Selected) UpdateBookInfo();
                    break;
                }
        }

        void ShowKeepingSelection(List<Book> books)
        {
            var selected = new HashSet<Book>(SelectedBooks());
            var ids = new HashSet<string>(selected.Where(b => b.Id != null).Select(b => b.Id));
            lastResults = books;
            ShowResults();
            if (selected.Count > 0)
                foreach (ListViewItem it in lvBooks.Items) { var b = (Book)it.Tag; it.Selected = selected.Contains(b) || (b.Id != null && ids.Contains(b.Id)); }
        }

        // ------------------------------------------------------------------ butonul „Caută” / „Oprește” al paginii Cărți
        object booksJob;
        CancellationTokenSource booksJobCts;

        /// <summary>O căutare pornește: butonul se rotește și devine „Oprește”, pagina Cărți din meniu arată că lucrează.</summary>
        void BooksBusy(CancellationTokenSource cts, string name)
        {
            if (booksJob != null) EndJob(booksJob);
            booksJobCts = cts;
            booksJob = BeginJob(name, navBooks, btnSearch);
            btnSearch.Text = "Oprește";
            btnSearch.Enabled = true;
        }

        /// <summary>Căutarea cts s-a terminat (dacă între timp a pornit alta, nu schimbă nimic).</summary>
        void BooksIdle(CancellationTokenSource cts)
        {
            if (booksJobCts != cts || cts == null) return;
            EndJob(booksJob);
            booksJob = null;
            booksJobCts = null;
            btnSearch.Text = "Caută";
            btnSearch.Glyph = GSearch;
            btnSearch.Enabled = true;
        }

        void StopBooksSearch()
        {
            var c = booksJobCts;
            if (c == null) return;
            c.Cancel();
            if (deepCts == c) deepCts = null;
            BooksIdle(c);
            SetStatus("Căutarea a fost oprită. Rezultatele găsite până acum rămân în listă.", Tone.Info);
        }

        // ------------------------------------------------------------------ căutarea tematică
        async Task DoTopicSearch(string q)
        {
            if (q.Length == 0) { Nudge(txtQuery, "Scrie tema pe care o cauți (ex.: filosofia lui Leibniz)."); return; }
            var srcs = ddTopicSources.CheckedKeys;
            if (srcs.Count == 0) { SetStatus("Bifează cel puțin un catalog în lista „Cataloage”.", Tone.Warning); return; }
            if (searchCts != null) searchCts.Cancel();
            if (fileCheckCts != null) fileCheckCts.Cancel();
            if (deepCts != null) deepCts.Cancel();
            var cts = new CancellationTokenSource();
            searchCts = cts;
            var ct = cts.Token;
            var tab = CurTab;
            if (lvBooks != null) lvBooks.ResetUserWidths();
            tab.Back = null;
            TabLink(tab, null, null);
            BooksBusy(cts, "Căutare tematică: „" + q + "”");
            TabLabel(tab, "Traduc tema în limbile alese…");
            SetStatus("Căutare tematică: „" + q + "”…");
            TabBooks(tab, new List<Book>());
            TabEmpty(tab, "Se traduce tema și se caută în cataloage…");
            Discovery.CrossrefFellBack = false;
            var sw = Stopwatch.StartNew();
            try
            {
                var langs = ddTopicLangs.CheckedKeys.ToList();
                var variants = await Translator.Expand(q, langs, ct);
                ct.ThrowIfCancellationRequested();
                string forms = string.Join("  ·  ", variants.Select(v => v.Text));
                TabLabel(tab, "Caut: " + forms);

                // un loc fix pentru fiecare (formulare, catalog), ca ordinea să nu depindă de cine răspunde primul
                var jobs = new List<KeyValuePair<string, Func<Task<List<Book>>>>>();
                foreach (var v in variants)
                {
                    var vv = v;
                    var lang = Lang.Find(v.Lang);
                    if (srcs.Contains("Crossref")) jobs.Add(Job("Crossref", () => Discovery.CrossrefBooks(vv.Text, 40, ct)));
                    if (srcs.Contains("Google Books")) jobs.Add(Job("Google Books", () => Discovery.GoogleBooks(vv.Text, lang != null && lang.Code != "la" ? lang.Code : null, 40, ct)));
                    if (srcs.Contains("Open Library")) jobs.Add(Job("Open Library", () => Discovery.OpenLibrary(vv.Text, "q", lang != null ? lang.Iso3 : null, 20, ct)));
                    if (srcs.Contains("archive.org")) jobs.Add(Job("archive.org", () => Discovery.ArchiveTopic(vv.Text, 40, ct)));
                    if (srcs.Contains("LibGen")) jobs.Add(Job("LibGen", async () => (await LibGen.Search(vv.Text, "t", "l,f", 25, ct)).Books));
                    if (srcs.Contains("Gutenberg") && (vv.Original || vv.Lang == "en")) jobs.Add(Job("Gutenberg", async () => (await Discovery.Gutenberg(vv.Text, "q", ct)).Where(b => b.FileType == "epub").ToList()));
                }
                var slots = new List<Book>[jobs.Count];
                var errors = new List<string>();
                var counts = new Dictionary<string, int>();
                var tasks = new List<Task>();
                for (int i = 0; i < jobs.Count; i++)
                {
                    int idx = i;
                    var job = jobs[i];
                    tasks.Add(Task.Run(async () =>
                    {
                        List<Book> res = null;
                        string err = null;
                        // Crossref răspunde la o cerere pe secundă: cererile lui stau la rând, apoi trec la rezerva OpenAlex
                        try { res = await Capped(job.Value(), job.Key == "LibGen" ? 40 : job.Key == "Crossref" ? 50 : 20, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; err = "timp expirat"; }
                        catch (Exception ex) { err = Http.Inner(ex).Message; }
                        BeginInvokeSafe(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            if (res == null) { if (!errors.Any(e => e.StartsWith(job.Key))) errors.Add(job.Key + ": " + err); return; }
                            slots[idx] = res;
                            int n; counts.TryGetValue(job.Key, out n); counts[job.Key] = n + res.Count;
                            var now = Relevance.Group(Relevance.WorkFilter(TopicFilter.Apply(Discovery.Interleave(slots.Where(x => x != null).ToList(), 400), variants, langs), q));
                            TabBooks(tab, now);
                            TabLabel(tab, now.Count + " cărți până acum  ·  " + forms);
                        });
                    }));
                }
                await Task.WhenAll(tasks);
                await Task.Delay(50);   // rezultatele trimise cu BeginInvoke se aplică înainte de rezumat
                ct.ThrowIfCancellationRequested();
                var all = Discovery.Interleave(slots.Where(x => x != null).ToList(), 400);
                bool partial;
                // tema e chiar titlul unei opere („Moartea fericită”): doar opera, traducerile ei și cărțile care au expresia în titlu
                var kept = Relevance.WorkFilter(TopicFilter.Apply(all, variants, langs, out partial), q);
                int dropped = all.Count - kept.Count;
                var final = Relevance.Group(kept);
                TabBooks(tab, final);
                string info = final.Count + (partial ? " cărți cu o parte din cuvintele temei „" + q + "” (niciuna nu le are pe toate)  ·  " : " cărți despre „" + q + "”  ·  ") + string.Join(", ", final.GroupBy(b => b.Source).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count())) +
                              "  ·  " + variants.Count + (variants.Count == 1 ? " limbă" : " limbi") +
                              (dropped > 0 ? "  ·  " + dropped + " ascunse (altă temă sau altă limbă)" : "") + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                TabLabel(tab, final.Count == 0 ? "Nicio carte găsită pentru „" + q + "”" : info);
                TabEmpty(tab, final.Count == 0 ? (dropped > 0 ? "Niciun rezultat pe temă în limbile alese (" + dropped + " cărți ascunse: altă temă sau altă limbă).\nÎncearcă o formulare mai generală sau bifează mai multe limbi." : "Niciun rezultat.\nÎncearcă o formulare mai generală sau bifează mai multe limbi și cataloage.") : null);
                SetStatus((final.Count == 0 ? "Niciun rezultat." : "Gata. Pentru fișele fără fișier verific acum dacă există fișiere pe LibGen.") +
                          (Discovery.CrossrefFellBack ? "  Crossref a fost ocupat: o parte din căutări au mers la rezerva lui, OpenAlex." : "") +
                          (errors.Count > 0 ? "   (indisponibile: " + string.Join("; ", errors) + ")" : ""));
                if (tab == CurTab && lvBooks.Items.Count > 0 && lvBooks.SelectedItems.Count == 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
                StartFileChecks(final.Where(b => b.Access != BookAccess.File && b.Access != BookAccess.Page).Take(15).ToList());
                VerifyDirectFiles(final.Where(b => b.Source == "Google Books" && b.Access == BookAccess.File && b.DirectUrls.Count > 0).Take(15).ToList(), ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                TabLabel(tab, "Căutarea tematică a eșuat");
                SetStatus("Căutarea tematică a eșuat: " + Http.Inner(ex).Message);
            }
            finally { if (tab.Empty != null && tab.Empty.StartsWith("Se traduce")) tab.Empty = null; BooksIdle(cts); }
        }

        /// <summary>
        /// „Descărcabil” trebuie să fie adevărat: linkurile directe (Google Books dă linkuri care uneori duc la o pagină de
        /// verificare sau de citire) se încearcă în fundal; cele care nu dau un fișier de carte devin „liber online”.
        /// </summary>
        void VerifyDirectFiles(List<Book> books, CancellationToken ct)
        {
            foreach (var b0 in books)
            {
                var b = b0;
                string url = b.DirectUrls[0];
                Task.Run(async () =>
                {
                    DeepSearch.ProbeResult p = null;
                    try { p = await DeepSearch.Probe(url, ct).ConfigureAwait(false); } catch { }
                    if (ct.IsCancellationRequested) return;
                    BeginInvokeSafe(() =>
                    {
                        if (p != null && FileSafety.BookTypes.Contains(p.Type) && Relevance.LooksLikePreview(p.Type, p.Size, p.Pages, url))
                        {
                            // Google Books dă uneori doar câteva pagini: previzualizare, nu carte
                            b.Access = BookAccess.Preview;
                            b.Pages = p.Pages;
                            b.Note = "previzualizare: " + (p.Pages > 0 ? p.Pages + " pagini" : "fragment") + ", nu cartea întreagă";
                        }
                        else if (p != null && FileSafety.BookTypes.Contains(p.Type))
                        {
                            b.Note = "verificat: " + p.Type.ToUpperInvariant() + (p.Size > 0 ? ", " + DownloadItem.FormatSize(p.Size) : "");
                            if (p.Size > 0) b.FileSize = DownloadItem.FormatSize(p.Size);
                        }
                        else
                        {
                            b.DirectUrls.Clear();
                            b.FileType = "";
                            b.Access = BookAccess.Free;
                            b.Note = "Google Books nu oferă fișierul spre descărcare directă; se poate citi online";
                        }
                        RefreshBookRow(b);
                    });
                });
            }
        }

        static KeyValuePair<string, Func<Task<List<Book>>>> Job(string name, Func<Task<List<Book>>> f)
        {
            return new KeyValuePair<string, Func<Task<List<Book>>>>(name, f);
        }

        /// <summary>Pentru fișele din catalog (fără fișier) verifică, în fundal, dacă LibGen are cartea.</summary>
        void StartFileChecks(List<Book> books)
        {
            if (fileCheckCts != null) fileCheckCts.Cancel();
            if (books.Count == 0) return;
            var cts = new CancellationTokenSource();
            fileCheckCts = cts;
            var gate = new SemaphoreSlim(3);
            // o operație vizibilă cât timp se verifică fișele; se încheie după ultima
            var job = BeginJob("Verific fișierele pentru " + books.Count + (books.Count == 1 ? " fișă" : " fișe"), navBooks, null);
            int left = books.Count;
            Action doneOne = () => { if (--left == 0) EndJob(job); };
            foreach (var b in books)
            {
                var book = b;
                book.FileCheck = "caut fișiere…";
                RefreshBookRow(book);
                Task.Run(async () =>
                {
                    try
                    {
                        await gate.WaitAsync(cts.Token).ConfigureAwait(false);
                        try
                        {
                            var files = await FindFiles(book, cts.Token).ConfigureAwait(false);
                            BeginInvokeSafe(() =>
                            {
                                book.Files = files;
                                book.FileCheck = files.Count > 0
                                    ? files.Count + (files.Count == 1 ? " fișier" : " fișiere") + " (" + string.Join(", ", files.Select(f => f.FileType).Where(x => x.Length > 0).Distinct().Take(3)) + ")"
                                    : null;
                                if (files.Count == 0 && book.Access == BookAccess.Catalog) book.FileCheck = "fără fișier";
                                RefreshBookRow(book);
                                doneOne();
                            });
                        }
                        finally { gate.Release(); }
                    }
                    catch (OperationCanceledException) { BeginInvokeSafe(() => { if (book.FileCheck == "caut fișiere…") { book.FileCheck = null; RefreshBookRow(book); } doneOne(); }); }
                    catch { BeginInvokeSafe(() => { book.FileCheck = null; RefreshBookRow(book); doneOne(); }); }
                });
            }
        }

        static string ShortTitle(string title)
        {
            string t = Regex.Replace(title ?? "", @"\s*[:;(\[].*$", "").Trim();
            return t.Length < 3 ? (title ?? "").Trim() : t;
        }

        /// <summary>Fișierele LibGen ale unei cărți din catalog: după ISBN, apoi după titlu, filtrate după autor.</summary>
        static async Task<List<Book>> FindFiles(Book b, CancellationToken ct)
        {
            string surname = StoreSearch.Fold(DeepSearch.Surname(b.Authors.FirstOrDefault()));
            var titleTok = StoreSearch.Tokens(ShortTitle(b.Title));
            Func<Book, bool> same = x =>
            {
                string ft = StoreSearch.Fold(x.Title);
                int n = titleTok.Count(t => StoreSearch.HasTerm(ft, t));
                return n >= Math.Max(1, (int)Math.Ceiling(titleTok.Count * 0.8)) && (surname.Length < 3 || StoreSearch.Fold(x.AuthorsText).Contains(surname));
            };
            var found = new List<Book>();
            string isbn = Regex.Replace(b.Isbn ?? "", @"[^\dXx]", "");
            if (isbn.Length == 10 || isbn.Length == 13)
            {
                try { found = (await LibGen.Search(isbn, "i", "l,f", 25, ct).ConfigureAwait(false)).Books; } catch (OperationCanceledException) { throw; } catch { }
            }
            if (found.Count == 0 && titleTok.Count > 0)
            {
                var r = await LibGen.Search(ShortTitle(b.Title), "t", "l,f", 50, ct).ConfigureAwait(false);
                found = r.Books.Where(same).ToList();
            }
            return found;
        }

        // ------------------------------------------------------------------ fișele din catalog
        void ActOnCatalogBook(Book b)
        {
            if (b.Files != null && b.Files.Count > 0) { ShowFilesView(b, b.Files); return; }
            if (b.Access == BookAccess.Page) { if (b.InfoUrl != null) { BrowserWatch.TrackBook(b, b.InfoUrl); OpenUrl(b.InfoUrl); } return; }
            FindFilesFor(b);
        }

        const string BackText = "← Înapoi la rezultatele anterioare";

        void RememberBack(BookTab tab)
        {
            if (tab.Back != null) return;
            tab.Back = tab.Results;
            tab.BackLabel = tab.Label;
            tab.BackLinkText = tab.LinkText;
            tab.BackLinkQuery = tab.LinkQuery;
        }

        /// <summary>Variantele unui rând (aceeași carte din mai multe surse), fiecare cu formatul, mărimea, anul, editura și sursa ei.</summary>
        void ShowVariants(Book b)
        {
            // copii fără variante: rândul grupat rămâne neschimbat în lista la care se revine
            var vs = b.Variants.Select(v => v.Copy()).ToList();
            ShowFilesView(b, vs, vs.Count + " surse pentru „" + ShortTitle(b.Title) + "”: alege varianta de descărcat");
        }

        void ShowFilesView(Book b, List<Book> files) { ShowFilesView(b, files, null); }

        void ShowFilesView(Book b, List<Book> files, string label)
        {
            var tab = CurTab;
            RememberBack(tab);
            lastResults = files.ToList();
            ShowResults();
            TabLabel(tab, label ?? files.Count + (files.Count == 1 ? " fișier" : " fișiere") + " pentru „" + ShortTitle(b.Title) + "”");
            TabLink(tab, BackText, null);
            if (lvBooks.Items.Count > 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
        }

        void GoBack(BookTab tab)
        {
            if (tab.Back == null) return;
            var back = tab.Back;
            tab.Back = null;
            TabLink(tab, tab.BackLinkText, tab.BackLinkQuery);
            if (tab == CurTab) { lastResults = back; ShowResults(); } else tab.Results = back;
            TabLabel(tab, tab.BackLabel ?? "Rezultate");
        }

        /// <summary>Caută fișierele unei cărți din catalog în toate sursele bifate.</summary>
        async void FindFilesFor(Book b)
        {
            if (searchCts != null) searchCts.Cancel();
            var cts = new CancellationTokenSource();
            searchCts = cts;
            var ct = cts.Token;
            var tab = CurTab;
            RememberBack(tab);
            string title = ShortTitle(b.Title);
            string q = (title + " " + DeepSearch.Surname(b.Authors.FirstOrDefault())).Trim();
            TabLink(tab, BackText, null);
            TabLabel(tab, "Caut fișierele pentru „" + title + "”…");
            BooksBusy(cts, "Caut fișierele pentru „" + title + "”");
            var tok = StoreSearch.Tokens(title);
            Func<List<Book>, List<Book>> relevant = list => list.Where(x =>
            {
                if (x.Access != BookAccess.File) return false;   // doar rezultate cu fișier, nu alte fișe de catalog
                string f = StoreSearch.Fold(x.Title);
                return tok.Count(t => StoreSearch.HasTerm(f, t)) >= Math.Max(1, (int)Math.Ceiling(tok.Count * 0.7));
            }).ToList();
            try
            {
                var srcs = ddSources.CheckedKeys.Where(k => k != "Google Books").ToList();
                if (srcs.Count == 0) srcs = BookSourceList.Select(x => x[0]).ToList();
                var run = await SearchAllSources(q, "t,a,s,y,p,i", "l,f", 50, srcs, ct, (part, waiting) =>
                {
                    TabBooks(tab, relevant(part.Books));
                });
                ct.ThrowIfCancellationRequested();
                var files = relevant(run.Books);
                if (files.Count == 0)
                {
                    // nu golim lista: revenim la rezultatele de dinainte și spunem ce s-a întâmplat
                    GoBack(tab);
                    if (tab == CurTab) foreach (ListViewItem it in lvBooks.Items) if (((Book)it.Tag).Id == b.Id) { it.Selected = true; it.EnsureVisible(); break; }
                    SetStatus("Niciun fișier pentru „" + title + "” în bibliotecile online. Încearcă „Caută pe tot internetul” (clic-dreapta) sau pagina Disponibilitate.");
                    ShowNotice(GSearch, Theme.Warning, "Niciun fișier în bibliotecile online", "„" + title + "”: încearcă „Caută pe tot internetul” din meniul clic-dreapta.", () => ShowPage(pageBooks, navBooks));
                    return;
                }
                TabBooks(tab, files);
                TabLabel(tab, files.Count + (files.Count == 1 ? " fișier" : " fișiere") + " pentru „" + title + "”");
                SetStatus(files.Count == 0 ? "Niciun fișier găsit. Încearcă „Căutare avansată pe internet” din meniul clic-dreapta sau verifică disponibilitatea în librării." : "Gata.");
                if (tab == CurTab && lvBooks.Items.Count > 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { TabLabel(tab, "Căutarea fișierelor a eșuat"); SetStatus(Http.Inner(ex).Message); }
            finally { BooksIdle(cts); }
        }

        void SearchWorldCat()
        {
            var b = SelectedBooks().FirstOrDefault();
            if (b == null) return;
            OpenUrl("https://search.worldcat.org/search?q=" + Uri.EscapeDataString((ShortTitle(b.Title) + " " + DeepSearch.Surname(b.Authors.FirstOrDefault())).Trim()));
        }

        void DeepSearchSelected()
        {
            var b = SelectedBooks().FirstOrDefault();
            if (b == null) return;
            txtQuery.Text = ShortTitle(b.Title);
            txtAuthor.Text = b.Authors.FirstOrDefault() ?? "";
            segBooks.SelectedIndex = 2;
            DoDeepSearch();
        }

        // ------------------------------------------------------------------ căutarea avansată
        DeepRequest DeepRequestFromForm()
        {
            var r = new DeepRequest { Title = txtQuery.Text.Trim(), Author = txtAuthor.Text.Trim(), Langs = ddDeepLangs.CheckedKeys, Thorough = cmbDeepDepth.SelectedIndex == 1 };
            if (StoreSearch.IsIsbn(r.Title)) r.Isbn = Regex.Replace(r.Title, @"[\s-]", "");
            return r;
        }

        void OpenDeepInBrowser(bool fromArticles)
        {
            var r = fromArticles ? ArticleDeepRequest() : DeepRequestFromForm();
            if (r.Title.Length == 0) { SetStatus("Scrie întâi titlul."); return; }
            var urls = DeepSearch.BrowserQueries(r);
            if (MessageBox.Show(this, "Deschid " + urls.Count + " căutări în browser (Google, Yandex, Bing)?\n\nAcolo poți trece singur de verificările anti-robot pe care aplicația nu le ocolește.",
                    "Caută și în browser", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var u in urls)
            {
                BrowserWatch.TrackOpened(new OpenedWork
                {
                    Title = r.Title,
                    Authors = string.IsNullOrEmpty(r.Author) ? new List<string>() : new List<string> { r.Author },
                    IsArticle = r.Article,
                    Isbn = r.Isbn ?? "",
                    Doi = r.Doi ?? "",
                    Source = "Browser",
                    Url = u,
                });
                OpenUrl(u);
            }
        }

        async void DoDeepSearch()
        {
            if (deepCts != null) { StopBooksSearch(); return; }
            var req = DeepRequestFromForm();
            if (req.Title.Length == 0) { Nudge(txtQuery, "Scrie titlul cărții pe care o cauți pe internet."); return; }
            if (searchCts != null) searchCts.Cancel();
            if (fileCheckCts != null) fileCheckCts.Cancel();
            var cts = new CancellationTokenSource();
            deepCts = cts;
            var ct = cts.Token;
            var tab = CurTab;
            if (lvBooks != null) lvBooks.ResetUserWidths();
            tab.Back = null;
            TabLink(tab, null, null);
            deepLog.Clear();
            Action<string> log = line => deepLog.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            log("Căutare avansată: „" + req.Title + "”" + (req.Author.Length > 0 ? " de " + req.Author : "") + "  ·  limbi: " +
                (req.Langs.Count == 0 ? "doar originalul" : string.Join(", ", req.Langs)) + "  ·  " + (req.Thorough ? "completă" : "rapidă"));
            BooksBusy(cts, "Căutare avansată: „" + req.Title + "”");
            TabBooks(tab, new List<Book>());
            const string searching = "Caut în toate bibliotecile, apoi pe internet…\nRezultatele verificate apar aici pe măsură ce sunt găsite.";
            TabEmpty(tab, searching);
            var sw = Stopwatch.StartNew();
            var precise = new List<Book>();
            var web = new List<Book>();
            var prog = new DeepSearch.Progress();
            Action label = () =>
            {
                if (deepCts != cts) return;
                TabLabel(tab, "Căutare avansată  ·  " + precise.Count + " în biblioteci, " + web.Count + " de pe internet  ·  " + prog.Queries + " interogări, " +
                              prog.Pages + " pagini și " + prog.Files + " fișiere verificate  ·  " + sw.Elapsed.ToString(@"m\:ss"));
            };
            Action refresh = () =>
            {
                if (deepCts != cts) return;
                TabBooks(tab, precise.Concat(web).ToList());
                label();
            };
            // cronometrul curge secundă cu secundă, nu doar când se termină o etapă
            var clock = new System.Windows.Forms.Timer { Interval = 1000 };
            clock.Tick += (s, e) => label();
            clock.Start();
            SetStatus("Căutare avansată pentru „" + req.Title + "”. Poate dura câteva minute; o poți opri oricând.");
            var titleTok = StoreSearch.Tokens(req.Title);
            Func<List<Book>, List<Book>> relevant = list => list.Where(x =>
            {
                string f = StoreSearch.Fold(x.Title);
                return titleTok.Count(t => StoreSearch.HasTerm(f, t)) >= Math.Max(1, (int)Math.Ceiling(titleTok.Count * 0.7));
            }).ToList();
            try
            {
                string q = (req.Title + " " + DeepSearch.Surname(req.Author)).Trim();
                var allSrcs = BookSourceList.Select(x => x[0]).ToList();
                var libTask = SearchAllSources(q, "t,a,s,y,p,i", "l,f,r,c,m", 50, allSrcs, ct, (part, waiting) => { precise = relevant(part.Books); refresh(); });
                var webTask = DeepSearch.Run(req,
                    b => BeginInvokeSafe(() => { if (deepCts == cts && !web.Any(x => x.Id == b.Id)) { web.Add(b); refresh(); } }),
                    line => BeginInvokeSafe(() => log(line)),
                    p => BeginInvokeSafe(() => { prog = p; refresh(); }), ct);
                try
                {
                    var run = await libTask;
                    precise = relevant(run.Books);
                    log("Biblioteci online: " + string.Join(", ", run.Parts) + (run.Errors.Count > 0 ? "  (" + string.Join("; ", run.Errors) + ")" : ""));
                    refresh();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { log("Biblioteci online: " + Http.Inner(ex).Message); }
                await webTask;
                await Task.Delay(50);
                refresh();
                int verified = web.Count(b => b.Note.StartsWith("verificat"));
                TabLabel(tab, (precise.Count + web.Count) + " rezultate pentru „" + req.Title + "”  ·  " + precise.Count + " în biblioteci, " + web.Count +
                              " de pe internet (" + verified + " verificate)  ·  " + sw.Elapsed.ToString(@"m\:ss"));
                log("Gata: " + precise.Count + " în biblioteci, " + web.Count + " de pe internet.");
                if (precise.Count + web.Count == 0)
                {
                    TabEmpty(tab, "Nu am găsit nicio copie verificată.\nPoți deschide aceleași căutări în browser (Google, Yandex, Bing) cu butonul „Caută și în browser”.");
                    SetStatus("Nicio copie verificată. Vezi „Jurnalul căutării” pentru detalii.");
                    NotifyDone(navBooks, Tone.Warning, "Căutarea avansată s-a terminat", "Nicio copie verificată pentru „" + req.Title + "”.");
                }
                else
                {
                    SetStatus("Căutarea avansată s-a terminat. Fișierele de pe internet sunt verificate la descărcare și scanate cu " + FileSafety.ScanPhrase + ".");
                    NotifyDone(navBooks, Tone.Success, "Căutarea avansată s-a terminat", (precise.Count + web.Count) + " rezultate pentru „" + req.Title + "”  ·  clic pentru a le vedea");
                }
            }
            catch (OperationCanceledException) { log("Oprită de utilizator."); TabLabel(tab, "Căutarea avansată a fost oprită  ·  " + (precise.Count + web.Count) + " rezultate"); }
            catch (Exception ex) { log("Eroare: " + Http.Inner(ex).Message); SetStatus("Căutarea avansată a eșuat: " + Http.Inner(ex).Message); }
            finally
            {
                clock.Stop();
                clock.Dispose();
                if (tab.Empty == searching) tab.Empty = null;
                if (deepCts == cts) deepCts = null;
                BooksIdle(cts);
            }
        }
    }
}
