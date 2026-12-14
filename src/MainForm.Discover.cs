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
        List<Book> backResults;          // rezultatele la care duce „Înapoi”
        string backLabel;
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
                default: return "doar fișă";
            }
        }

        static Color AccessColor(Book b)
        {
            string t = AccessText(b);
            if (t == "descărcabil" || t == "fișier verificat" || Regex.IsMatch(t, @"^\d+ fișier")) return Theme.Success;
            if (t == "fișier probabil") return Theme.Warning;
            if (t == "liber online" || t == "pagină web") return Theme.Accent;
            if (t == "împrumut online") return Theme.Hex(0xFB923C);
            if (t.StartsWith("caut")) return Theme.Accent2;
            return Theme.Muted;
        }

        void RefreshBookRow(Book b)
        {
            foreach (ListViewItem it in lvBooks.Items)
                if (it.Tag == b)
                {
                    it.SubItems[6].Text = AccessText(b);
                    lvBooks.Invalidate(it.Bounds);
                    if (it.Selected) UpdateBookInfo();
                    break;
                }
        }

        void ShowKeepingSelection(List<Book> books)
        {
            var selected = new HashSet<Book>(SelectedBooks());
            lastResults = books;
            ShowResults();
            if (selected.Count > 0)
                foreach (ListViewItem it in lvBooks.Items) it.Selected = selected.Contains((Book)it.Tag);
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
            backResults = null;
            lnkSuggest.Visible = false;
            BooksBusy(cts, "Căutare tematică: „" + q + "”");
            lblResults.Text = "Traduc tema în limbile alese…";
            SetStatus("Căutare tematică: „" + q + "”…");
            if (!lvBooks.Visible) booksEmpty.Text = "Se traduce tema și se caută în cataloage…";
            var sw = Stopwatch.StartNew();
            try
            {
                var variants = await Translator.Expand(q, ddTopicLangs.CheckedKeys, ct);
                ct.ThrowIfCancellationRequested();
                string forms = string.Join("  ·  ", variants.Select(v => v.Text));
                lblResults.Text = "Caut: " + forms;

                // un loc fix pentru fiecare (formulare, catalog), ca ordinea să nu depindă de cine răspunde primul
                var jobs = new List<KeyValuePair<string, Func<Task<List<Book>>>>>();
                foreach (var v in variants)
                {
                    var vv = v;
                    var lang = Lang.Find(v.Lang);
                    if (srcs.Contains("Crossref")) jobs.Add(Job("Crossref", () => Discovery.CrossrefBooks(vv.Text, 20, ct)));
                    if (srcs.Contains("Google Books")) jobs.Add(Job("Google Books", () => Discovery.GoogleBooks(vv.Text, lang != null && lang.Code != "la" ? lang.Code : null, 20, ct)));
                    if (srcs.Contains("Open Library")) jobs.Add(Job("Open Library", () => Discovery.OpenLibrary(vv.Text, "q", lang != null ? lang.Iso3 : null, 20, ct)));
                    if (srcs.Contains("archive.org")) jobs.Add(Job("archive.org", () => Discovery.ArchiveTopic(vv.Text, 20, ct)));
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
                        try { res = await Capped(job.Value(), job.Key == "LibGen" ? 40 : 20, ct).ConfigureAwait(false); }
                        catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; err = "timp expirat"; }
                        catch (Exception ex) { err = Http.Inner(ex).Message; }
                        BeginInvokeSafe(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            if (res == null) { if (!errors.Any(e => e.StartsWith(job.Key))) errors.Add(job.Key + ": " + err); return; }
                            slots[idx] = res;
                            int n; counts.TryGetValue(job.Key, out n); counts[job.Key] = n + res.Count;
                            ShowKeepingSelection(Discovery.Interleave(slots.Where(x => x != null).ToList(), 400));
                            lblResults.Text = lastResults.Count + " cărți până acum  ·  " + forms;
                        });
                    }));
                }
                await Task.WhenAll(tasks);
                await Task.Delay(50);   // rezultatele trimise cu BeginInvoke se aplică înainte de rezumat
                ct.ThrowIfCancellationRequested();
                var final = Discovery.Interleave(slots.Where(x => x != null).ToList(), 400);
                ShowKeepingSelection(final);
                string info = final.Count + " cărți despre „" + q + "”  ·  " + string.Join(", ", counts.Where(kv => kv.Value > 0).Select(kv => kv.Key + " " + kv.Value)) +
                              "  ·  " + variants.Count + (variants.Count == 1 ? " limbă" : " limbi") + "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s";
                lblResults.Text = final.Count == 0 ? "Nicio carte găsită pentru „" + q + "”" : info;
                if (final.Count == 0) booksEmpty.Text = "Niciun rezultat.\nÎncearcă o formulare mai generală sau bifează mai multe limbi și cataloage.";
                SetStatus((final.Count == 0 ? "Niciun rezultat." : "Gata. Pentru fișele fără fișier verific acum dacă există fișiere pe LibGen.") +
                          (errors.Count > 0 ? "   (indisponibile: " + string.Join("; ", errors) + ")" : ""));
                if (lvBooks.Items.Count > 0 && lvBooks.SelectedItems.Count == 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
                StartFileChecks(final.Where(b => b.Access != BookAccess.File && b.Access != BookAccess.Page).Take(15).ToList());
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lblResults.Text = "Căutarea tematică a eșuat";
                SetStatus("Căutarea tematică a eșuat: " + Http.Inner(ex).Message);
            }
            finally { BooksIdle(cts); }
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
                int n = titleTok.Count(t => ft.Contains(t));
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
            if (b.Access == BookAccess.Page) { if (b.InfoUrl != null) OpenUrl(b.InfoUrl); return; }
            FindFilesFor(b);
        }

        void RememberBack()
        {
            if (backResults != null) return;
            backResults = lastResults;
            backLabel = lblResults.Text;
        }

        void ShowFilesView(Book b, List<Book> files)
        {
            RememberBack();
            lastResults = files.ToList();
            ShowResults();
            lblResults.Text = files.Count + (files.Count == 1 ? " fișier" : " fișiere") + " pentru „" + ShortTitle(b.Title) + "”";
            lnkSuggest.Text = "← Înapoi la rezultatele anterioare";
            lnkSuggest.Visible = true;
            if (lvBooks.Items.Count > 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
        }

        void GoBack()
        {
            if (backResults == null) return;
            lastResults = backResults;
            backResults = null;
            lnkSuggest.Visible = false;
            ShowResults();
            lblResults.Text = backLabel ?? "Rezultate";
        }

        /// <summary>Caută fișierele unei cărți din catalog în toate sursele bifate.</summary>
        async void FindFilesFor(Book b)
        {
            if (searchCts != null) searchCts.Cancel();
            var cts = new CancellationTokenSource();
            searchCts = cts;
            var ct = cts.Token;
            RememberBack();
            string title = ShortTitle(b.Title);
            string q = (title + " " + DeepSearch.Surname(b.Authors.FirstOrDefault())).Trim();
            lnkSuggest.Text = "← Înapoi la rezultatele anterioare";
            lnkSuggest.Visible = true;
            lblResults.Text = "Caut fișierele pentru „" + title + "”…";
            BooksBusy(cts, "Caut fișierele pentru „" + title + "”");
            var tok = StoreSearch.Tokens(title);
            Func<List<Book>, List<Book>> relevant = list => list.Where(x =>
            {
                if (x.Access != BookAccess.File) return false;   // doar rezultate cu fișier, nu alte fișe de catalog
                string f = StoreSearch.Fold(x.Title);
                return tok.Count(t => f.Contains(t)) >= Math.Max(1, (int)Math.Ceiling(tok.Count * 0.7));
            }).ToList();
            try
            {
                var srcs = ddSources.CheckedKeys.Where(k => k != "Google Books").ToList();
                if (srcs.Count == 0) srcs = BookSourceList.Select(x => x[0]).ToList();
                var run = await SearchAllSources(q, "t,a,s,y,p,i", "l,f", 50, srcs, ct, (part, waiting) =>
                {
                    lastResults = relevant(part.Books);
                    ShowResults();
                });
                ct.ThrowIfCancellationRequested();
                var files = relevant(run.Books);
                if (files.Count == 0)
                {
                    // nu golim lista: revenim la rezultatele de dinainte și spunem ce s-a întâmplat
                    GoBack();
                    foreach (ListViewItem it in lvBooks.Items) if (((Book)it.Tag).Id == b.Id) { it.Selected = true; it.EnsureVisible(); break; }
                    SetStatus("Niciun fișier pentru „" + title + "” în bibliotecile online. Încearcă „Caută pe tot internetul” (clic-dreapta) sau pagina Disponibilitate.");
                    ShowNotice(GSearch, Theme.Warning, "Niciun fișier în bibliotecile online", "„" + title + "”: încearcă „Caută pe tot internetul” din meniul clic-dreapta.", () => ShowPage(pageBooks, navBooks));
                    return;
                }
                lastResults = files;
                ShowResults();
                lblResults.Text = files.Count == 0 ? "Niciun fișier pentru „" + title + "” în bibliotecile online"
                                : files.Count + (files.Count == 1 ? " fișier" : " fișiere") + " pentru „" + title + "”";
                SetStatus(files.Count == 0 ? "Niciun fișier găsit. Încearcă „Căutare avansată pe internet” din meniul clic-dreapta sau verifică disponibilitatea în librării." : "Gata.");
                if (files.Count == 0) booksEmpty.Text = "Cartea nu are fișiere în bibliotecile online.\nPoți încerca „Căutare avansată” (caută pe tot internetul) sau pagina Disponibilitate.";
                if (lvBooks.Items.Count > 0) { lvBooks.Items[0].Selected = true; lvBooks.Focus(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { lblResults.Text = "Căutarea fișierelor a eșuat"; SetStatus(Http.Inner(ex).Message); }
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
            foreach (var u in urls) OpenUrl(u);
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
            backResults = null;
            lnkSuggest.Visible = false;
            deepLog.Clear();
            Action<string> log = line => deepLog.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            log("Căutare avansată: „" + req.Title + "”" + (req.Author.Length > 0 ? " de " + req.Author : "") + "  ·  limbi: " +
                (req.Langs.Count == 0 ? "doar originalul" : string.Join(", ", req.Langs)) + "  ·  " + (req.Thorough ? "completă" : "rapidă"));
            BooksBusy(cts, "Căutare avansată: „" + req.Title + "”");
            lastResults = new List<Book>();
            ShowResults();
            booksEmpty.Text = "Caut în toate bibliotecile, apoi pe internet…\nRezultatele verificate apar aici pe măsură ce sunt găsite.";
            var sw = Stopwatch.StartNew();
            var precise = new List<Book>();
            var web = new List<Book>();
            var prog = new DeepSearch.Progress();
            Action refresh = () =>
            {
                if (deepCts != cts) return;
                ShowKeepingSelection(precise.Concat(web).ToList());
                lblResults.Text = "Căutare avansată  ·  " + precise.Count + " în biblioteci, " + web.Count + " de pe internet  ·  " + prog.Queries + " interogări, " +
                                  prog.Pages + " pagini și " + prog.Files + " fișiere verificate  ·  " + sw.Elapsed.ToString(@"m\:ss");
            };
            SetStatus("Căutare avansată pentru „" + req.Title + "”. Poate dura câteva minute; o poți opri oricând.");
            var titleTok = StoreSearch.Tokens(req.Title);
            Func<List<Book>, List<Book>> relevant = list => list.Where(x =>
            {
                string f = StoreSearch.Fold(x.Title);
                return titleTok.Count(t => f.Contains(t)) >= Math.Max(1, (int)Math.Ceiling(titleTok.Count * 0.7));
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
                lblResults.Text = (precise.Count + web.Count) + " rezultate pentru „" + req.Title + "”  ·  " + precise.Count + " în biblioteci, " + web.Count +
                                  " de pe internet (" + verified + " verificate)  ·  " + sw.Elapsed.ToString(@"m\:ss");
                log("Gata: " + precise.Count + " în biblioteci, " + web.Count + " de pe internet.");
                if (precise.Count + web.Count == 0)
                {
                    booksEmpty.Text = "Nu am găsit nicio copie verificată.\nPoți deschide aceleași căutări în browser (Google, Yandex, Bing) cu butonul „Caută și în browser”.";
                    SetStatus("Nicio copie verificată. Vezi „Jurnalul căutării” pentru detalii.");
                    NotifyDone(navBooks, Tone.Warning, "Căutarea avansată s-a terminat", "Nicio copie verificată pentru „" + req.Title + "”.");
                }
                else
                {
                    SetStatus("Căutarea avansată s-a terminat. Fișierele de pe internet sunt verificate la descărcare și scanate cu Microsoft Defender.");
                    NotifyDone(navBooks, Tone.Success, "Căutarea avansată s-a terminat", (precise.Count + web.Count) + " rezultate pentru „" + req.Title + "”  ·  clic pentru a le vedea");
                }
            }
            catch (OperationCanceledException) { log("Oprită de utilizator."); lblResults.Text = "Căutarea avansată a fost oprită  ·  " + (precise.Count + web.Count) + " rezultate"; }
            catch (Exception ex) { log("Eroare: " + Http.Inner(ex).Message); SetStatus("Căutarea avansată a eșuat: " + Http.Inner(ex).Message); }
            finally
            {
                if (deepCts == cts) deepCts = null;
                BooksIdle(cts);
            }
        }
    }
}
