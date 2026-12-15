using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Pagina Disponibilitate: librării, anticariate și edituri, cu filtre pe locație, mod de căutare și tipul ediției.</summary>
    public partial class MainForm
    {
        InputBox txtStoreQuery, txtStoreAuthor;
        NeonButton btnStoreSearch;
        DarkCombo cmbStoreMode, cmbStoreKind;
        CheckDropDown ddStoreCats, ddStoreCities;
        const string OnlineKey = "\u0001online";
        Dictionary<string, List<MapPlace>> storeMapCache;   // magazinul din listă → locurile lui de pe Hartă
        Dictionary<Store, List<string>> storeCityCache;     // magazinul → orașele lui (lista + Harta)
        Label lblStoreModeHint;
        DarkListView lvStores;
        Label lblStoresSummary, storesEmpty;
        CancellationTokenSource storeCts;
        List<Store> storeCatalog;

        static readonly Dictionary<string, string> CatShort = new Dictionary<string, string>
        {
            { StoreCatalog.AntRo, "Anticariate RO" }, { StoreCatalog.LibRo, "Librării RO" }, { StoreCatalog.EdRo, "Edituri RO" },
            { StoreCatalog.NewWorld, "Carte nouă (străinătate)" }, { StoreCatalog.UsedWorld, "Anticariate (străinătate)" },
        };

        static readonly string[] StoreModeNames = { "Titlu și autor", "Doar titlu", "Doar autor", "Oriunde (căutare largă)" };
        static readonly string[] StoreModeHints =
        {
            "Cartea trebuie să aibă titlul și autorul căutate.",
            "Orice ediție cu acest titlu, indiferent de autor.",
            "Toate cărțile autorului, în fiecare magazin.",
            "Orice produs care menționează cuvintele; util pentru o temă (ex.: „Leibniz”).",
        };

        static string CatName(string cat)
        {
            string s;
            return CatShort.TryGetValue(cat ?? "", out s) ? s : cat;
        }

        StoreQuery lastStoreQuery = new StoreQuery();
        string storeQuery = "", storeLoadError;
        int storeSortCol = -1;
        bool storeSortAsc = true;

        int StoreKind { get { return cmbStoreKind == null ? 0 : cmbStoreKind.SelectedIndex; } }

        /// <summary>Rezultatul unui rând, văzut prin filtrul „Ediție” (tipărită / electronică).</summary>
        StoreResult RowResult(ListViewItem it)
        {
            var r = it.Tag as StoreResult;
            return r == null ? null : r.View(StoreKind);
        }

        Panel BuildStoresPage()
        {
            Panel header;
            var page = NewPage("Disponibilitate", "Verifică dacă o carte se găsește în anticariatele, librăriile și editurile din România sau în marile librării din străinătate.", out header);

            var search = new Card { Dock = DockStyle.Top, Height = S(150), Glow = true, Padding = new Padding(S(16), S(16), S(16), S(8)) };
            var row1 = new Panel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Surface };
            txtStoreQuery = new InputBox(GShop, false) { Dock = DockStyle.Fill, Height = S(40) };
            txtStoreQuery.Box.Font = Theme.Input;
            Theme.Cue(txtStoreQuery.Box, "Titlul cărții sau ISBN (ex.: Enigma Otiliei)");
            txtStoreQuery.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoStoreSearch(true); } };
            txtStoreAuthor = new InputBox(null, false) { Dock = DockStyle.Right, Width = S(250), Height = S(40) };
            txtStoreAuthor.Box.Font = Theme.Input;
            Theme.Cue(txtStoreAuthor.Box, "Autorul (ex.: Călinescu)");
            txtStoreAuthor.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoStoreSearch(true); } };
            btnStoreSearch = new NeonButton("Verifică", GSearch, ButtonKind.Primary) { Dock = DockStyle.Right, ExtraWidth = S(16) };
            btnStoreSearch.Fit();
            btnStoreSearch.Click += (s, e) => DoStoreSearch(false);
            EscClears(txtStoreQuery, ClearStoresPage);
            EscClears(txtStoreAuthor, ClearStoresPage);
            Stack(row1, btnStoreSearch, Gap(DockStyle.Right, 8), ClearButton(ClearStoresPage), Gap(DockStyle.Right, 10), txtStoreAuthor, Gap(DockStyle.Right, 10), txtStoreQuery);

            var row2 = FilterRow();
            row2.Visible = true;
            cmbStoreMode = Combo(StoreModeNames, 190);
            cmbStoreMode.SelectedIndex = Math.Max(0, Math.Min(3, settings.StoreMode));
            cmbStoreMode.SelectedIndexChanged += (s, e) =>
            {
                settings.StoreMode = cmbStoreMode.SelectedIndex;
                settings.Save();
                UpdateStoreModeHint();
            };
            cmbStoreKind = Combo(new[] { "Tipărită și electronică", "Doar tipărită", "Doar electronică (ebook)" }, 180);
            cmbStoreKind.SelectedIndex = Math.Max(0, Math.Min(2, settings.StoreKind));
            cmbStoreKind.SelectedIndexChanged += (s, e) =>
            {
                settings.StoreKind = cmbStoreKind.SelectedIndex;
                settings.Save();
                RefreshStoreRows();
            };
            ddStoreCats = new CheckDropDown("Magazine", 170);
            var off = new HashSet<string>((settings.StoreCategories ?? "").Split(';').Where(x => x.Length > 0));
            foreach (var cat in StoreCatalog.Categories)
            {
                int n = Catalog().Count(x => x.Enabled && x.Category == cat);
                ddStoreCats.Add(cat, CatName(cat) + "   (" + n + ")", !off.Contains(cat), cat + ": " + n + (n == 1 ? " magazin" : " magazine") + " în listă");
            }
            ddStoreCats.Summary = d => d.CheckedKeys.Count == StoreCatalog.Categories.Length ? "Toate categoriile"
                : d.CheckedKeys.Count == 0 ? "Niciuna" : string.Join(", ", d.CheckedKeys.Select(CatName).Take(2)) + (d.CheckedKeys.Count > 2 ? " +" + (d.CheckedKeys.Count - 2) : "");
            ddStoreCats.CheckedChanged += (s, e) => SaveStoreCategories();
            ddStoreCities = new CheckDropDown("Locație", 190)
            {
                ClearText = "Toată țara (fără filtru)",
                Columns = 2,
                GroupOf = Locations.RegionOf,
                GroupOrder = Locations.Regions.Select(r => r.Key).Concat(new[] { Locations.Other }).ToList(),
                EmptyText = "Locația se aplică doar magazinelor din România: bifează la Categorii anticariatele, librăriile sau editurile RO.",
                Summary = d => LocationSummary()
            };
            ddStoreCities.CheckedChanged += (s, e) => SaveStoreCities();
            AddFilter(row2, "Caută după", cmbStoreMode);
            AddFilter(row2, "Ediție", cmbStoreKind);
            AddFilter(row2, "Categorii", ddStoreCats);
            AddFilter(row2, "Locație", ddStoreCities);
            FillLocationOptions();

            var row3 = new Panel { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Surface };
            lblStoreModeHint = new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Surface, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            row3.Controls.Add(lblStoreModeHint);
            UpdateStoreModeHint();
            Stack(search, row1, row2, row3);
            AutoHeight(search);

            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            var bGoogle = new NeonButton("Caută pe Google", GSearch, ButtonKind.Secondary);
            bGoogle.Click += (s, e) => SearchStoresOnGoogle();
            var bBlocked = new NeonButton("Deschide magazinele blocate", GOpen, ButtonKind.Ghost);
            bBlocked.Click += (s, e) => OpenStoreResults(NeedsBrowser);
            var bEdit = new NeonButton("Editează lista de magazine", GStore, ButtonKind.Ghost);
            bEdit.Click += (s, e) => EditStoreList();
            var bReload = new NeonButton("Reîncarcă lista", GRefresh, ButtonKind.Ghost);
            bReload.Click += (s, e) =>
            {
                storeCatalog = null;
                InvalidateStoreCities();
                UpdateStoreCount();
                SetStatus(storeLoadError ?? "Lista de magazine a fost reîncărcată: " + Catalog().Count + " magazine.");
            };
            tools.Controls.AddRange(new Control[] { bGoogle, bBlocked, bEdit, bReload });

            var listCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(10), S(2), S(10)) };
            var resBar = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Padding = new Padding(S(14), 0, S(14), S(6)) };
            lblStoresSummary = new Label { Dock = DockStyle.Fill, Font = Theme.UIBold, ForeColor = Theme.TextSoft, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, BackColor = Theme.Surface, AutoEllipsis = true };
            var bOnMap = new NeonButton("Vezi pe hartă", GMap, ButtonKind.Ghost) { Dock = DockStyle.Right, Margin = new Padding(0) };
            bOnMap.Click += (s, e) => ShowStoresOnMap();
            new ToolTip().SetToolTip(bOnMap, "Arată pe hartă, cu verde, librăriile și anticariatele în care s-a găsit cartea (cu rândul selectat: doar acel magazin).");
            resBar.Height = S(40);
            resBar.Controls.Add(lblStoresSummary);
            resBar.Controls.Add(bOnMap);
            lvStores = new DarkListView { FillColumn = 5 };
            foreach (var c in new object[] { "Magazin", 170, "Oraș", 110, "Categorie", 140, "Stare", 150, "Ediție", 100, "Rezultat", 280, "Preț", 100, "Potriviri", 76 })
                if (c is string) lvStores.Columns.Add((string)c); else lvStores.Columns[lvStores.Columns.Count - 1].Width = S((int)c);
            lvStores.CustomCell = e =>
            {
                var r = RowResult(e.Item);
                if (r == null) return false;
                if (e.ColumnIndex == 3)
                {
                    Color col;
                    string t = StoreStatusText(r, out col);
                    DarkListView.Pill(e.Graphics, e.Bounds, t, col);
                    return true;
                }
                if (e.ColumnIndex == 4 && r.Status == StoreStatus.Found && r.KindText.Length > 0)
                {
                    string k = r.KindText;
                    DarkListView.Pill(e.Graphics, e.Bounds, k, k.StartsWith("Ebook") ? Theme.Accent : k.StartsWith("Audio") ? Theme.Accent2 : Theme.Ink(0x60A5FA));
                    return true;
                }
                return false;
            };
            lvStores.DoubleClick += (s, e) => OpenSelectedStore(false);
            lvStores.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenSelectedStore(false); };
            lvStores.ColumnClick += (s, e) => SortStores(e.Column);
            lvStores.ContextMenuStrip = DarkMenu(
                new object[] { "Deschide rezultatul găsit", (Action)(() => OpenSelectedStore(false)) },
                new object[] { "Deschide pagina de căutare a magazinului", (Action)(() => OpenSelectedStore(true)) },
                new object[] { "Arată toate potrivirile", (Action)ShowStoreHits },
                new object[] { "Vezi pe hartă unde se află", (Action)ShowStoresOnMap },
                null,
                new object[] { "Orașul și adresa magazinului…", (Action)SetSelectedStoreCity },
                null,
                new object[] { "Deschide magazinele blocate și pe cele de verificat", (Action)(() => OpenStoreResults(NeedsBrowser)) },
                new object[] { "Deschide toate rezultatele disponibile (și cele cu stoc necunoscut)", (Action)(() => OpenStoreResults(r => r.Available || r.StockUnknown)) },
                new object[] { "Copiază lista (pentru Excel)", (Action)CopyStoreResults });
            storesEmpty = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Scrie titlul și autorul (sau ISBN-ul) și apasă Verifică.\nAplicația caută în paralel în toate magazinele din categoriile și locațiile alese.\n\n" +
                       "Site-urile cu verificare anti-robot apar ca „blocat” și se pot deschide în browser cu un clic."
            };
            Stack(listCard, resBar, storesEmpty, lvStores);
            lvStores.Visible = false;
            storesEmptyDefault = storesEmpty.Text;

            Stack(page, header, search, Gap(DockStyle.Top, 12), tools, Gap(DockStyle.Top, 10), listCard);
            UpdateStoreCount();
            return page;
        }

        void UpdateStoreModeHint()
        {
            int m = cmbStoreMode.SelectedIndex;
            lblStoreModeHint.Text = StoreModeHints[Math.Max(0, m)];
            Theme.Cue(txtStoreQuery.Box, m == StoreQuery.AuthorOnly ? "Titlul (nu se folosește la „Doar autor”)" : "Titlul cărții sau ISBN (ex.: Enigma Otiliei)");
            Theme.Cue(txtStoreAuthor.Box, m == StoreQuery.TitleOnly ? "Autorul (nu se folosește la „Doar titlu”)" : "Autorul (ex.: Călinescu)");
            txtStoreQuery.Invalidate(true);
            txtStoreAuthor.Invalidate(true);
        }

        // ------------------------------------------------------------------ lista de magazine și filtrele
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

        List<string> ChosenCities()
        {
            return (settings.StoreCities ?? "").Split(';').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        }

        /// <summary>
        /// Magazinul e în orașele alese: după orașele din listă sau după magazinele lui de pe Hartă (lanțurile de librării).
        /// Cele fără oraș în listă vând și online, în toată țara: intră și când e bifat „Și magazinele online”.
        /// </summary>
        bool InChosenLocation(Store s, HashSet<string> cities)
        {
            if (cities.Count == 0 || !StoreCatalog.LocalCategories.Contains(s.Category)) return true;
            if (StoreCities(s).Any(c => cities.Contains(StoreSearch.Fold(c)))) return true;
            return s.Cities.Count == 0 && settings.StoreIncludeOnline;
        }

        List<Store> ActiveStores()
        {
            var on = new HashSet<string>(ddStoreCats.CheckedKeys);
            var cities = new HashSet<string>(EffectiveCities().Select(StoreSearch.Fold));
            return Catalog().Where(s => s.Enabled && (on.Contains(s.Category) || !StoreCatalog.Categories.Contains(s.Category)) && InChosenLocation(s, cities)).ToList();
        }

        void SaveStoreCategories()
        {
            var on = ddStoreCats.CheckedKeys;
            settings.StoreCategories = string.Join(";", StoreCatalog.Categories.Where(c => !on.Contains(c)));
            settings.Save();
            FillLocationOptions();   // orașele depind de categoriile bifate
            UpdateStoreCount();
        }

        // ------------------------------------------------------------------ locația (depinde de categoriile bifate)
        void InvalidateStoreCities()
        {
            storeMapCache = null;
            storeCityCache = null;
            if (ddStoreCities != null) FillLocationOptions();
        }

        /// <summary>Orașele magazinului: cele din listă plus cele în care Harta îi arată magazine.</summary>
        List<string> StoreCities(Store s)
        {
            if (storeMapCache == null) storeMapCache = MapShopsByStore();
            if (storeCityCache == null) storeCityCache = new Dictionary<Store, List<string>>();
            List<string> l;
            if (!storeCityCache.TryGetValue(s, out l)) storeCityCache[s] = l = StoreCitiesWithMap(s, storeMapCache);
            return l;
        }

        /// <summary>„Magazin — adresele din oraș” pentru indiciul unui oraș din listă.</summary>
        string StoreLineIn(Store s, string city)
        {
            string fc = StoreSearch.Fold(city);
            var here = s.Addresses.Where(a => StoreSearch.Fold(a).Contains(fc)).ToList();
            if (here.Count == 0 && s.Cities.Count == 1 && StoreSearch.Fold(Locations.Canonical(s.Cities[0])) == fc) here = s.Addresses;
            List<MapPlace> onMap;
            if (here.Count == 0 && storeMapCache != null && storeMapCache.TryGetValue(s.Name, out onMap))
                foreach (var p in onMap.Where(p => StoreSearch.Fold(Locations.Canonical(p.City)) == fc && p.Street.Length > 0))
                    if (!here.Any(a => StoreSearch.Fold(a).Contains(StoreSearch.Fold(p.Street)))) here.Add(p.Street);
            return s.Name + (here.Count > 0 ? " — " + string.Join("; ", here.Take(3)) + (here.Count > 3 ? " și încă " + (here.Count - 3) : "") : "");
        }

        bool LocalCategoryChecked { get { return ddStoreCats.CheckedKeys.Any(c => StoreCatalog.LocalCategories.Contains(c)); } }

        /// <summary>Lista „Locație”: doar orașele în care au magazine categoriile bifate, cu numărul lor.</summary>
        void FillLocationOptions()
        {
            var on = new HashSet<string>(ddStoreCats.CheckedKeys);
            var local = Catalog().Where(s => s.Enabled && on.Contains(s.Category) && StoreCatalog.LocalCategories.Contains(s.Category)).ToList();
            var chosen = new HashSet<string>(ChosenCities().Select(StoreSearch.Fold));
            var lines = new Dictionary<string, List<string>>();
            int online = 0;
            foreach (var s in local)
            {
                if (s.Cities.Count == 0) online++;
                foreach (var c in StoreCities(s))
                {
                    List<string> l;
                    if (!lines.TryGetValue(c, out l)) lines[c] = l = new List<string>();
                    l.Add(StoreLineIn(s, c));
                }
            }
            var ro = StringComparer.Create(new System.Globalization.CultureInfo("ro-RO"), true);
            ddStoreCities.Options.Clear();
            foreach (var c in lines.Keys.OrderBy(c => c, ro))
            {
                var l = lines[c].OrderBy(x => x, ro).ToList();
                ddStoreCities.Add(c, c + "   (" + l.Count + ")", chosen.Contains(StoreSearch.Fold(c)),
                    string.Join("\n", l.Take(18)) + (l.Count > 18 ? "\n… și încă " + (l.Count - 18) : ""));
            }
            if (lines.Count > 0 && online > 0)
                ddStoreCities.AddSeparate(OnlineKey, "Și magazinele online (" + online + ")", settings.StoreIncludeOnline,
                    "Când alegi un oraș, adaugă și magazinele fără magazin fizic, care trimit cartea prin curier în toată țara.");
            ddStoreCities.Dim = !LocalCategoryChecked;
            ddStoreCities.Invalidate();
        }

        /// <summary>Orașele alese care apar acum în listă (cele ascunse de categoriile debifate nu se aplică).</summary>
        List<string> EffectiveCities()
        {
            if (ddStoreCities == null) return new List<string>();
            return ddStoreCities.Options.Where(o => !o.Separate && o.Checked).Select(o => o.Key).ToList();
        }

        string LocationSummary()
        {
            if (!LocalCategoryChecked) return "nu se aplică";
            var cities = EffectiveCities();
            if (cities.Count == 0) return "Toată țara";
            int all = ddStoreCities.Options.Count(o => !o.Separate);
            string t = cities.Count == 1 ? cities[0] : cities.Count == all ? "Toate orașele" : cities.Count + " orașe";
            var onl = ddStoreCities.Options.FirstOrDefault(o => o.Key == OnlineKey);
            return t + (onl != null && onl.Checked ? " + online" : "");
        }

        void SaveStoreCities()
        {
            settings.StoreCities = string.Join(";", EffectiveCities());
            var onl = ddStoreCities.Options.FirstOrDefault(o => o.Key == OnlineKey);
            if (onl != null) settings.StoreIncludeOnline = onl.Checked;
            settings.Save();
            if (storeCts == null && lvStores.Items.Count > 0) storeQuery = "";   // rezumatul arată din nou numărul de magazine
            UpdateStoreCount();
        }

        void UpdateStoreCount()
        {
            if (storeCts != null) return;
            if (lvStores.Items.Count > 0 && storeQuery.Length > 0) return;   // rămâne rezumatul ultimei căutări
            lblStoresSummary.Text = storeLoadError ?? (ActiveStores().Count + " magazine corespund filtrelor  ·  " + Catalog().Count(s => s.Enabled) + " în listă");
        }

        void SetSelectedStoreCity()
        {
            var r = SelectedStoreResults().FirstOrDefault();
            if (r == null) return;
            var store = r.Store;
            using (var f = new Form { Text = "Orașul și adresa magazinului", Size = new Size(S(520), S(330)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(16)) })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);
                var lbl = new Label { Dock = DockStyle.Top, Height = S(46), BackColor = Theme.Bg, ForeColor = Theme.TextSoft, UseMnemonic = false,
                    Text = "Orașul (orașele, separate prin virgulă) în care „" + store.Name + "” are magazin fizic.\nLasă gol pentru un magazin doar online." };
                var lblAddr = new Label { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Bg, ForeColor = Theme.TextSoft, UseMnemonic = false, TextAlign = ContentAlignment.BottomLeft,
                    Text = "Adresa (mai multe, separate prin punct și virgulă) — opțional:" };
                var addr = new InputBox(null, false) { Dock = DockStyle.Top, Height = S(38) };
                addr.Text = store.Address ?? "";
                var box = new InputBox(null, false) { Dock = DockStyle.Top, Height = S(38) };
                box.Text = store.City ?? "";
                box.Box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                box.Box.AutoCompleteSource = AutoCompleteSource.CustomSource;
                var ac = new AutoCompleteStringCollection();
                ac.AddRange(Locations.AllCities.ToArray());
                box.Box.AutoCompleteCustomSource = ac;
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
                var ok = new NeonButton("Salvează", null, ButtonKind.Primary) { Margin = new Padding(0) };
                ok.Click += (s, e) => { f.DialogResult = DialogResult.OK; f.Close(); };
                var cancel = new NeonButton("Anulează", null, ButtonKind.Secondary);
                cancel.Click += (s, e) => f.Close();
                buttons.Controls.AddRange(new Control[] { ok, cancel });
                Stack(f, lbl, Gap(DockStyle.Top, 6), box, Gap(DockStyle.Top, 6), lblAddr, Gap(DockStyle.Top, 4), addr, buttons);
                f.CancelButton = cancel;
                KeyEventHandler enter = (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; f.Close(); } };
                box.Box.KeyDown += enter;
                addr.Box.KeyDown += enter;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                store.City = string.Join(", ", box.Text.Replace("|", " ").Split(',').Select(c => Locations.Canonical(c)).Where(c => c.Length > 0));
                store.Address = string.Join("; ", addr.Text.Replace("|", " ").Split(';').Select(a => a.Trim()).Where(a => a.Length > 0));
            }
            try
            {
                StoreCatalog.Write(Catalog());
                foreach (ListViewItem it in lvStores.Items)
                {
                    var rr = it.Tag as StoreResult;
                    if (rr != null && rr.Store == store) { it.SubItems[1].Text = CityText(store); lvStores.Invalidate(it.Bounds); }
                }
                InvalidateStoreCities();
                SetStatus("„" + store.Name + "”: " + (store.City.Length > 0 ? store.City : "doar online") + (store.Address.Length > 0 ? "  ·  " + store.Address : "") + ".");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Lista de magazine"); }
        }

        /// <summary>Coloana „Oraș”: cu un oraș ales, orașele alese în care magazinul are magazin; altfel orașele din listă sau „online”.</summary>
        string CityText(Store s)
        {
            if (!StoreCatalog.LocalCategories.Contains(s.Category)) return "";
            var chosen = new HashSet<string>(EffectiveCities().Select(StoreSearch.Fold));
            if (chosen.Count > 0)
            {
                var hit = StoreCities(s).Where(c => chosen.Contains(StoreSearch.Fold(c))).ToList();
                if (hit.Count > 0) return string.Join(", ", hit);
            }
            return s.Cities.Count == 0 ? "online" : string.Join(", ", s.Cities);
        }

        void SearchStoresOnGoogle()
        {
            var q = StoreQueryFromForm();
            if (q.Text.Length == 0) { Nudge(txtStoreQuery, "Scrie titlul sau autorul cărții."); return; }
            string terms = (q.Mode == StoreQuery.AuthorOnly ? "" : q.Title.Trim().Length > 0 ? "\"" + q.Title.Trim() + "\" " : "") +
                           (q.Mode == StoreQuery.TitleOnly ? "" : q.Author.Trim());
            var cities = EffectiveCities();
            string where = cities.Count > 0 ? " " + (cities.Count == 1 ? cities[0] : "(" + string.Join(" OR ", cities.Take(6)) + ")") : "";
            string kind = StoreKind == 2 ? " ebook" : " (anticariat OR librărie)";
            OpenUrl("https://www.google.com/search?q=" + Uri.EscapeDataString(terms.Trim() + kind + where));
        }

        // ------------------------------------------------------------------ stări
        static bool NeedsBrowser(StoreResult r)
        {
            return r.Status == StoreStatus.Blocked || r.Status == StoreStatus.BrowserOnly || r.Status == StoreStatus.Unverifiable;
        }

        static int StatusRank(StoreResult r)
        {
            if (r == null) return 9;
            switch (r.Status)
            {
                case StoreStatus.Found: return r.Available ? 0 : r.StockUnknown ? 1 : 2;
                case StoreStatus.Unverifiable: return 3;
                case StoreStatus.BrowserOnly: return 4;
                case StoreStatus.Blocked: return 5;
                case StoreStatus.NotFound: return 6;
                case StoreStatus.Error: return 7;
                default: return 8;
            }
        }

        static string StoreStatusText(StoreResult r, out Color c)
        {
            switch (r.Status)
            {
                case StoreStatus.Found:
                    if (r.Available) { c = Theme.Success; return "DISPONIBIL"; }
                    if (r.StockUnknown) { c = Theme.Ink(0x2DD4BF); return "STOC NECUNOSCUT"; }
                    c = Theme.Warning; return "STOC EPUIZAT";
                case StoreStatus.NotFound: c = Theme.Muted; return "NU ARE";
                case StoreStatus.Blocked: c = Theme.Ink(0xFB923C); return "BLOCAT → BROWSER";
                case StoreStatus.Unverifiable: c = Theme.Accent2; return "DE VERIFICAT";
                case StoreStatus.BrowserOnly: c = Theme.Accent2; return "DOAR ÎN BROWSER";
                case StoreStatus.Error: c = Theme.Danger; return "EROARE";
                default: c = Theme.Accent; return "SE CAUTĂ…";
            }
        }

        // ------------------------------------------------------------------ căutarea
        StoreQuery StoreQueryFromForm()
        {
            var q = new StoreQuery { Mode = cmbStoreMode.SelectedIndex, Title = txtStoreQuery.Text.Trim(), Author = txtStoreAuthor.Text.Trim() };
            if (StoreSearch.IsIsbn(q.Title)) { q.Mode = StoreQuery.Anywhere; q.Author = ""; }
            else if (q.Mode == StoreQuery.AuthorOnly && q.Author.Length == 0) { q.Author = q.Title; q.Title = ""; }
            else if (q.Mode == StoreQuery.TitleOnly && q.Title.Length == 0) { q.Title = q.Author; q.Author = ""; }
            else if (q.Mode == StoreQuery.TitleAndAuthor && q.Author.Length == 0) q.Mode = StoreQuery.TitleOnly;
            else if (q.Mode == StoreQuery.TitleAndAuthor && q.Title.Length == 0) q.Mode = StoreQuery.AuthorOnly;
            if (q.Mode == StoreQuery.AuthorOnly) q.Title = "";
            if (q.Mode == StoreQuery.TitleOnly) q.Author = "";
            return q;
        }

        async void DoStoreSearch(bool restart)
        {
            if (storeCts != null)
            {
                storeCts.Cancel();
                if (!restart) return;   // butonul „Oprește”
            }
            var query = StoreQueryFromForm();
            if (query.Text.Length == 0) { Nudge(txtStoreQuery, "Scrie titlul cărții, autorul sau ISBN-ul."); return; }
            var stores = ActiveStores();
            if (stores.Count == 0)
            {
                SetStatus(storeLoadError ?? "Niciun magazin nu corespunde filtrelor: bifează mai multe categorii sau alege „Toată țara” la Locație.", storeLoadError != null ? Tone.Error : Tone.Warning);
                return;
            }

            var cts = new CancellationTokenSource();
            storeCts = cts;
            lastStoreQuery = query;
            storeQuery = query.Text;
            btnStoreSearch.Text = "Oprește";
            var job = BeginJob("Verific în " + stores.Count + " magazine", navStores, btnStoreSearch);
            var rows = new Dictionary<Store, ListViewItem>();
            lvStores.BeginUpdate();
            lvStores.Items.Clear();
            foreach (var s in stores)
            {
                var it = new ListViewItem(new[] { s.Name, CityText(s), CatName(s.Category), "", "", "se caută…", "", "" }) { Tag = new StoreResult { Store = s } };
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
            SetStatus("Verific " + query.Describe() + " în " + stores.Count + " magazine…");
            try
            {
                await StoreSearch.SearchAll(query, stores, res => BeginInvokeSafe(() =>
                {
                    if (storeCts != cts) return;
                    ListViewItem it;
                    if (!rows.TryGetValue(res.Store, out it) || it.ListView == null) return;
                    it.Tag = res;
                    FillStoreRow(it);
                    done++;
                    UpdateStoreSummary(stores.Count, done, sw, false);
                    RenameJob(job, "Verific în magazine: " + done + " / " + stores.Count);
                }), cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetStatus("Verificarea a eșuat: " + ex.Message); }
            finally
            {
                // rezultatele încă în coadă se aplică înaintea acestui pas (aceeași coadă de mesaje)
                BeginInvokeSafe(() =>
                {
                    EndJob(job);
                    if (storeCts != cts) return;
                    storeCts = null;
                    btnStoreSearch.Text = "Verifică";
                    btnStoreSearch.Glyph = GSearch;
                    foreach (ListViewItem it in lvStores.Items)
                    {
                        var r = it.Tag as StoreResult;
                        if (r != null && r.Status == StoreStatus.Pending) { r.Message = "oprit"; it.SubItems[5].Text = "oprit"; }
                    }
                    storeSortCol = 3; storeSortAsc = false;
                    SortStores(3);
                    SendAvailToMap(null, false);   // harta: cu verde, locurile magazinelor cu cartea
                    UpdateStoreSummary(stores.Count, done, sw, true);
                    int avail = lvStores.Items.Cast<ListViewItem>().Count(i => { var r = RowResult(i); return r != null && r.Available; });
                    int unknownN = lvStores.Items.Cast<ListViewItem>().Count(i => { var r = RowResult(i); return r != null && r.StockUnknown; });
                    bool stopped = cts.IsCancellationRequested;
                    string msg = stopped ? "Verificarea a fost oprită după " + done + " din " + stores.Count + " magazine" + (avail > 0 ? "; disponibilă în " + avail + "." : ".")
                               : avail > 0 ? "Am găsit " + query.Describe() + " în " + avail + (avail == 1 ? " magazin." : " magazine.")
                               : unknownN > 0 ? "Am găsit " + query.Describe() + " în " + unknownN + (unknownN == 1 ? " magazin" : " magazine") + ", dar pagina nu spune dacă e în stoc: verifică pe site."
                               : "Nu am găsit " + query.Describe() + " în stoc în magazinele care se pot verifica automat.";
                    SetStatus(msg, stopped ? Tone.Info : avail > 0 ? Tone.Success : Tone.Warning);
                    if (!stopped)
                        NotifyDone(navStores, avail > 0 ? Tone.Success : Tone.Warning, avail > 0 ? "Disponibilă în " + avail + (avail == 1 ? " magazin" : " magazine") : "Nu e în stoc",
                            query.Describe() + "  ·  clic pentru rezultate");
                });
            }
        }

        void FillStoreRow(ListViewItem it)
        {
            var r = RowResult(it);
            if (r == null) return;
            var best = r.Best;
            Color c;
            it.SubItems[3].Text = StoreStatusText(r, out c);
            it.SubItems[4].Text = r.Status == StoreStatus.Found ? r.KindText : "";
            it.SubItems[5].Text = best != null ? best.Title + (best.Author.Length > 0 && !StoreSearch.Fold(best.Title).Contains(StoreSearch.Fold(best.Author)) ? "  —  " + best.Author : "") +
                                                 (r.Hits.Count > 1 ? "   (+" + (r.Hits.Count - 1) + ")" : "") : r.Message;
            it.SubItems[6].Text = best != null ? best.Price : "";
            it.SubItems[7].Text = r.Hits.Count > 0 ? r.Hits.Count.ToString() : "";
            it.ForeColor = r.Status == StoreStatus.Found ? Theme.Text : r.Status == StoreStatus.NotFound || r.Status == StoreStatus.Error ? Theme.Muted : Theme.TextSoft;
            if (it.ListView != null) lvStores.Invalidate(it.Bounds);
        }

        void RefreshStoreRows()
        {
            if (lvStores.Items.Count == 0) return;
            lvStores.BeginUpdate();
            foreach (ListViewItem it in lvStores.Items)
                if (((StoreResult)it.Tag).Status != StoreStatus.Pending) FillStoreRow(it);
            lvStores.EndUpdate();
            if (storeCts == null)
            {
                int n = lvStores.Items.Count;
                UpdateStoreSummary(n, n, null, true);
            }
        }

        void UpdateStoreSummary(int total, int done, Stopwatch sw, bool finished)
        {
            var res = lvStores.Items.Cast<ListViewItem>().Select(RowResult).Where(r => r != null).ToList();
            int avail = res.Count(r => r.Available), found = res.Count(r => r.Status == StoreStatus.Found), unknown = res.Count(r => r.StockUnknown);
            int manual = res.Count(r => r.Status == StoreStatus.Unverifiable || r.Status == StoreStatus.BrowserOnly);
            int blocked = res.Count(r => r.Status == StoreStatus.Blocked);
            string t = (finished ? "" : "Verific " + done + " / " + total + " …   ·   ") +
                       "Disponibilă în " + avail + (avail == 1 ? " magazin" : " magazine") +
                       (unknown > 0 ? "  ·  " + unknown + " cu stoc necunoscut" : "") +
                       (found - avail - unknown > 0 ? "  ·  " + (found - avail - unknown) + " fără stoc" : "") +
                       "  ·  " + manual + " de verificat manual  ·  " + blocked + " blocate (anti-robot)" +
                       (finished && sw != null ? "  ·  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s" : "");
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
                case 3: key = i => StatusRank(RowResult(i)); break;
                case 6: key = i => PriceValue(i.SubItems[6].Text); break;
                case 7: key = i => { var r = RowResult(i); return r == null ? 0 : r.Hits.Count; }; break;
                case 2: key = i => Array.IndexOf(StoreCatalog.Categories, ((StoreResult)i.Tag).Store.Category); break;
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
            var m = Regex.Match(s ?? "", @"\d+(?:[.,]\d{1,2})?");
            double v;
            return m.Success && double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : double.MaxValue;
        }

        List<StoreResult> SelectedStoreResults()
        {
            return lvStores.SelectedItems.Cast<ListViewItem>().Select(RowResult).Where(r => r != null).ToList();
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
            var list = lvStores.Items.Cast<ListViewItem>().Select(RowResult).Where(r => r != null && which(r)).ToList();
            if (list.Count == 0)
            {
                if (storeQuery.Length == 0) Nudge(txtStoreQuery, "Fă întâi o verificare: scrie cartea și apasă Verifică.");
                else SetStatus("Niciun magazin de deschis.", Tone.Warning);
                return;
            }
            if (list.Count > 6 && MessageBox.Show(this, "Deschid " + Math.Min(list.Count, 25) + " file în browser?", "Disponibilitate",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var r in list.Take(25)) OpenUrl((r.Available || r.StockUnknown) && r.Best != null ? r.Best.Url : StoreSearchPage(r));
        }

        void ShowStoreHits()
        {
            var r = SelectedStoreResults().FirstOrDefault();
            if (r == null) return;
            var lines = new List<string>();
            lines.Add(r.Store.Name + "  (" + CatName(r.Store.Category) + (r.Store.City.Length > 0 ? ", " + r.Store.City : "") + ")  —  căutare: " + lastStoreQuery.Describe());
            if (r.Store.Addresses.Count > 0) lines.Add("Adresă: " + string.Join("; ", r.Store.Addresses));
            lines.Add("Pagina de căutare: " + StoreSearchPage(r));
            if (r.Message.Length > 0) lines.Add("Notă: " + r.Message);
            lines.Add("");
            if (r.Hits.Count == 0) lines.Add("Nicio potrivire găsită automat.");
            foreach (var h in r.Hits)
            {
                lines.Add("• " + h.Title + (h.Author.Length > 0 ? "  —  " + h.Author : "") + (h.Kind.Length > 0 ? "  [" + h.Kind + "]" : "") +
                          (h.Price.Length > 0 ? "  —  " + h.Price : "") +
                          (h.InStock == true ? "  —  în stoc" : h.InStock == false ? "  —  stoc epuizat" : "") +
                          (h.Detail.Length > 0 ? "  —  " + h.Detail : ""));
                lines.Add("   " + h.Url);
            }
            ShowTextDialog("Potriviri — " + r.Store.Name, string.Join(Environment.NewLine, lines));
        }

        void CopyStoreResults()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Magazin\tOraș\tCategorie\tStare\tEdiție\tRezultat\tPreț\tLink");
            foreach (ListViewItem it in lvStores.Items)
            {
                var r = RowResult(it);
                if (r == null) continue;
                sb.AppendLine(string.Join("\t", it.SubItems[0].Text, it.SubItems[1].Text, it.SubItems[2].Text, it.SubItems[3].Text, it.SubItems[4].Text,
                    it.SubItems[5].Text, it.SubItems[6].Text, r.Best != null ? r.Best.Url : StoreSearchPage(r)));
            }
            if (sb.Length > 0) { Clipboard.SetText(sb.ToString()); SetStatus("Lista a fost copiată în clipboard."); }
        }

        void CheckSelectedInStores()
        {
            var b = SelectedBooks().FirstOrDefault();
            if (b == null) return;
            // titlul fără subtitlu + numele de familie al autorului dau cele mai multe potriviri în magazine
            string title = Regex.Replace(b.Title ?? "", @"\s*[:(\[].*$", "").Trim();
            if (title.Length < 3) title = b.Title ?? "";
            txtStoreQuery.Text = title;
            txtStoreAuthor.Text = DeepSearch.Surname(b.Authors.FirstOrDefault());
            cmbStoreMode.SelectedIndex = txtStoreAuthor.Text.Length > 0 ? StoreQuery.TitleAndAuthor : StoreQuery.TitleOnly;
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
                SetStatus("Format: Categorie | Nume | URL de căutare cu {q} (sau doar adresa site-ului) | opțiuni | Oraș | Adresă. După salvare apasă „Reîncarcă lista”.");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Lista de magazine"); }
        }
    }
}
