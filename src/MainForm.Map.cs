using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Pagina Hartă: librăriile și anticariatele din România pe o hartă OpenStreetMap (Leaflet într-un WebView2),
    /// cu un card la clic și legături spre Google Maps. Datele: OpenStreetMap, lista de magazine a aplicației și locurile adăugate de utilizator.
    /// </summary>
    public partial class MainForm
    {
        const string GMap = "";

        Panel pageMap;
        NavButton navMap;
        MapView mapView;
        NeonButton btnMapRefresh, btnMapVector;
        List<MapPlace> mapOsm, mapUser;
        List<MapTown> mapTowns;
        string mapLastJson;
        bool mapGeocoding, mapRefreshing;

        Panel BuildMapPage()
        {
            Panel header;
            var page = NewPage("Hartă", "Librăriile și anticariatele din România. Clic pe un loc pentru detalii; fiecare se deschide și în Google Maps.", out header);

            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(40), BackColor = Theme.Bg, WrapContents = false };
            btnMapRefresh = new NeonButton("Actualizează din OpenStreetMap", GRefresh, ButtonKind.Ghost);
            btnMapRefresh.Click += (s, e) => RefreshMapData();
            var bAdd = new NeonButton("Adaugă un loc", GStore, ButtonKind.Ghost);
            bAdd.Click += (s, e) =>
            {
                double lat, lon, zoom;
                MapCenter(out lat, out lon, out zoom);
                EditMapPlace(null, lat, lon);
            };
            var bGoogle = new NeonButton("Caută anticariate pe Google Maps", GOpen, ButtonKind.Ghost);
            bGoogle.Click += (s, e) =>
            {
                double lat, lon, zoom;
                MapCenter(out lat, out lon, out zoom);
                int z = (int)Math.Round(Math.Max(13, Math.Min(17, zoom)));
                if (zoom < 10) { lat = 44.4355; lon = 26.1025; z = 13; }   // toată țara pe ecran: București
                OpenUrl("https://www.google.com/maps/search/anticariat/@" + lat.ToString("0.00000", CultureInfo.InvariantCulture) + "," +
                        lon.ToString("0.00000", CultureInfo.InvariantCulture) + "," + z + "z");
            };
            btnMapVector = new NeonButton("Descarcă hartă offline", GMap, ButtonKind.Ghost);
            btnMapVector.Click += (s, e) => MapVectorButton();
            btnMapVector.ContextMenuStrip = DarkMenu(new object[] { "Șterge harta offline…", (Action)DeleteVectorMap });
            var tips = new ToolTip();
            tips.SetToolTip(btnMapVector, "Harta offline (nu este inclusă în kitul de instalare): străzile din toate localitățile cu librării și, în jurul fiecărei librării, " +
                                          "clădirile și magazinele. Se descarcă o singură dată de pe GitHub și merge fără internet; locațiile adăugate manual se păstrează la fiecare actualizare.");
            tips.SetToolTip(btnMapRefresh, "Descarcă din nou librăriile și anticariatele din OpenStreetMap. Când serverele sunt aglomerate poate dura câteva minute; un nou clic oprește descărcarea.");
            tips.SetToolTip(bAdd, "Adaugă un anticariat sau o librărie care lipsește. Poți face asta și din clic-dreapta pe hartă, exact în locul lui.");
            tips.SetToolTip(bGoogle, "Deschide în browser Google Maps cu anticariatele din orașul afișat pe hartă (cu toată țara pe ecran: din București). Acolo apar și cele care lipsesc din OpenStreetMap.");
            tools.Controls.AddRange(new Control[] { btnMapRefresh, bAdd, bGoogle, btnMapVector });
            UpdateMapButton();

            var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Border, Padding = new Padding(1) };
            mapView = new MapView { Dock = DockStyle.Fill };
            mapView.OpenExternal += url => OpenUrl(url);
            mapView.Message += OnMapMessage;
            frame.Controls.Add(mapView);
            Stack(page, header, tools, Gap(DockStyle.Top, 10), frame);
            themeHooks.Add(() => { if (mapView.Ready) mapView.SendTheme(); });
            return page;
        }

        /// <summary>La afișarea paginii: pornește harta (prima dată) sau îi trimite datele schimbate între timp.</summary>
        void EnsureMap()
        {
            mapView.Start();
            if (mapView.Error != null) { SetStatus(mapView.Error); return; }
            if (mapView.Ready) SendMapData();
            else SetStatus("Se încarcă harta…");
        }

        void MapCenter(out double lat, out double lon, out double zoom)
        {
            lat = 45.94; lon = 24.97; zoom = 7;
            var p = (settings.MapView ?? "").Split(',');
            double a, b, z;
            if (p.Length == 3 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) &&
                double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) { lat = a; lon = b; zoom = z; }
        }

        void OnMapMessage(Dictionary<string, object> m)
        {
            Func<string, string> str = k => { object v; return m.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; };
            Func<string, double> num = k => { double d; return double.TryParse(str(k), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN; };
            switch (str("type"))
            {
                case "ready":
                    mapView.SendTheme();
                    double lat, lon, zoom;
                    MapCenter(out lat, out lon, out zoom);
                    if ((settings.MapView ?? "").Length > 0)
                        mapView.Post(new Dictionary<string, object> { { "type", "view" }, { "lat", lat }, { "lon", lon }, { "zoom", zoom } });
                    var f = (settings.MapFilters ?? "a,l").Split(',');
                    mapView.Post(new Dictionary<string, object> { { "type", "filters" }, { "a", f.Contains("a") }, { "l", f.Contains("l") }, { "site", f.Contains("site") } });
                    mapLastJson = null;
                    SendMapData();
                    SendVectorState();
                    if (mapAvail != null) mapView.Post(mapAvail);
                    break;
                case "mapDownload":
                    DownloadVectorMap();
                    break;
                case "mapDownloadStop":
                    if (mapDlCts != null) mapDlCts.Cancel();
                    break;
                case "mapLater":
                    mapDlLater = true;
                    break;
                case "availOff":
                    mapAvail = null;
                    break;
                case "availClearFocus":
                    ClearCtrlSelectedStores();
                    break;
                case "open":
                    string url = str("url");
                    if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) OpenUrl(url);
                    break;
                case "view":
                    if (!double.IsNaN(num("lat")) && !double.IsNaN(num("zoom")))
                    {
                        settings.MapView = num("lat").ToString("0.00000", CultureInfo.InvariantCulture) + "," + num("lon").ToString("0.00000", CultureInfo.InvariantCulture) + "," +
                                           num("zoom").ToString("0.#", CultureInfo.InvariantCulture);
                        settings.Save();
                    }
                    break;
                case "filters":
                    var on = new List<string>();
                    if (str("a") == "True") on.Add("a");
                    if (str("l") == "True") on.Add("l");
                    if (str("site") == "True") on.Add("site");
                    settings.MapFilters = string.Join(",", on);
                    settings.Save();
                    break;
                case "copy":
                    try { Clipboard.SetText(str("text")); } catch { }
                    break;
                case "cancelRefresh":
                    if (mapRefreshCts != null) mapRefreshCts.Cancel();
                    break;
                case "add":
                    EditMapPlace(null, num("lat"), num("lon"));
                    break;
                case "edit":
                    var pe = (mapUser ?? new List<MapPlace>()).FirstOrDefault(p => p.Id == str("id"));
                    if (pe != null) EditMapPlace(pe, pe.Lat, pe.Lon);
                    break;
                case "delete":
                    var pd = (mapUser ?? new List<MapPlace>()).FirstOrDefault(p => p.Id == str("id"));
                    if (pd == null) break;
                    if (MessageBox.Show(this, "Șterg „" + pd.Name + "” de pe hartă?", "Hartă", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) break;
                    mapUser.Remove(pd);
                    SaveMapUser("„" + pd.Name + "” a fost șters de pe hartă.");
                    break;
            }
        }

        void SendMapData()
        {
            try
            {
                if (mapOsm == null) mapOsm = Bookshops.LoadOsm(out mapTowns);
                if (mapUser == null) mapUser = Bookshops.LoadUser();
                var todo = new List<string>();
                var all = Bookshops.Merge(mapOsm.Select(p => p.Clone()).ToList(), Catalog(), mapUser, todo);
                string json = Bookshops.ToJson(all, mapTowns);
                if (json != mapLastJson)
                {
                    mapLastJson = json;
                    mapView.Post(json);
                }
                int anti = all.Count(p => p.Kind == "anticariat"), site = all.Count(p => p.Website.Length > 0);
                if (!mapRefreshing)
                    SetStatus("Hartă: " + all.Count + " locuri (" + anti + " anticariate, " + (all.Count - anti) + " librării; " + site + " cu site)" +
                              (Bookshops.OsmDate > DateTime.MinValue ? "  ·  date OpenStreetMap din " + Bookshops.OsmDate.ToLocalTime().ToString("d MMMM yyyy", new CultureInfo("ro-RO")) : "") + ".");
                if (todo.Count > 0 && !mapGeocoding) GeocodeMapAddresses(todo);
            }
            catch (Exception ex) { SetStatus("Harta: " + ex.Message); }
        }

        /// <summary>Adresele noi din lista de magazine: geocodate pe rând (Nominatim), apoi puse pe hartă.</summary>
        async void GeocodeMapAddresses(List<string> todo)
        {
            mapGeocoding = true;
            int found = 0;
            var job = BeginJob("Caut pe hartă " + todo.Count + (todo.Count == 1 ? " adresă nouă" : " adrese noi"), navMap, null);
            try
            {
                foreach (var a in todo)
                {
                    var r = await Bookshops.Geocode(a, CancellationToken.None);
                    if (r != null) found++;
                }
            }
            catch { }
            finally { mapGeocoding = false; EndJob(job); }
            if (found > 0 && pageMap.Visible) SendMapData();
        }

        CancellationTokenSource mapRefreshCts;

        /// <summary>
        /// Descarcă din nou datele din OpenStreetMap. Cât durează, butonul și banda de pe hartă arată serverul și secundele scurse;
        /// un nou clic pe buton (sau „Oprește” de pe hartă) oprește descărcarea.
        /// </summary>
        async void RefreshMapData()
        {
            if (mapRefreshing)
            {
                if (mapRefreshCts != null) mapRefreshCts.Cancel();
                return;
            }
            mapRefreshing = true;
            var cts = mapRefreshCts = new CancellationTokenSource();
            var job = BeginJob("Actualizez harta din OpenStreetMap", navMap, btnMapRefresh);
            var started = DateTime.Now;
            string step = "mă conectez";
            Action show = () =>
            {
                int sec = (int)(DateTime.Now - started).TotalSeconds;
                btnMapRefresh.Text = "Se descarcă… " + sec + " s · clic ca să oprești";
                string text = "Descarc din OpenStreetMap: " + step + " · " + sec + " s";
                RenameJob(job, "Actualizez harta: " + sec + " s");
                SetStatus(text + ". Poate dura câteva minute când serverele sunt aglomerate…");
                if (mapView != null) mapView.Post(new Dictionary<string, object> { { "type", "busy" }, { "text", text } });
            };
            var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) => show();
            timer.Start();
            show();
            string done = null;
            Tone tone = Tone.Success;
            try
            {
                int n = await Bookshops.RefreshOsm(cts.Token, st => BeginInvokeSafe(() => { step = st; show(); }));
                mapOsm = null;
                mapRefreshing = false;
                InvalidateStoreCities();
                SendMapData();
                done = "Harta a fost actualizată din OpenStreetMap: " + n + " librării și anticariate.";
            }
            catch (OperationCanceledException)
            {
                done = "Ai oprit actualizarea hărții. Rămân datele de până acum.";
                tone = Tone.Info;
            }
            catch (Exception ex)
            {
                done = "Actualizarea hărții nu a reușit: " + ex.Message + ". Rămân datele de până acum; încearcă mai târziu.";
                tone = Tone.Error;
            }
            finally
            {
                timer.Stop();
                timer.Dispose();
                mapRefreshing = false;
                mapRefreshCts = null;
                cts.Dispose();
                btnMapRefresh.Text = "Actualizează din OpenStreetMap";
                EndJob(job);
            }
            SetStatus(done, tone);
            if (tone != Tone.Info) NotifyDone(navMap, tone, tone == Tone.Success ? "Harta a fost actualizată" : "Harta nu s-a actualizat", done);
            if (mapView != null)
            {
                mapView.Post(new Dictionary<string, object> { { "type", "busy" }, { "text", "" } });
                mapView.Post(new Dictionary<string, object> { { "type", "toast" }, { "text", done } });
            }
        }

        /// <summary>
        /// Magazinele din lista de la Disponibilitate care au locuri pe hartă (OpenStreetMap și adresele verificate pe site-uri):
        /// numele magazinului → locurile lui cu localitatea știută. Pentru filtrul „Locație”.
        /// </summary>
        Dictionary<string, List<MapPlace>> MapShopsByStore()
        {
            var d = new Dictionary<string, List<MapPlace>>();
            try
            {
                if (mapOsm == null) mapOsm = Bookshops.LoadOsm(out mapTowns);
                foreach (var p in Bookshops.Merge(mapOsm.Select(x => x.Clone()).ToList(), Catalog(), null, null))
                {
                    if (p.StoreName.Length == 0 || p.City.Trim().Length == 0) continue;
                    List<MapPlace> l;
                    if (!d.TryGetValue(p.StoreName, out l)) d[p.StoreName] = l = new List<MapPlace>();
                    l.Add(p);
                }
            }
            catch { }
            return d;
        }

        /// <summary>Orașele unui magazin: cele din listă, plus cele în care harta îi arată magazine.</summary>
        static List<string> StoreCitiesWithMap(Store s, Dictionary<string, List<MapPlace>> map)
        {
            var res = s.Cities.Select(Locations.Canonical).ToList();
            List<MapPlace> l;
            if (map != null && map.TryGetValue(s.Name, out l))
                foreach (var c in l.Select(p => Locations.Canonical(p.City)))
                    if (!res.Any(x => StoreSearch.Fold(x) == StoreSearch.Fold(c))) res.Add(c);
            return res.GroupBy(StoreSearch.Fold).Select(g => g.First()).ToList();
        }

        void SaveMapUser(string status)
        {
            try
            {
                Bookshops.SaveUser(mapUser);
                mapUser = Bookshops.LoadUser();   // id-urile se renumerotează la citire
                SendMapData();
                SetStatus(status);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Hartă"); }
        }

        /// <summary>Adaugă (place == null) sau editează un loc al utilizatorului.</summary>
        void EditMapPlace(MapPlace place, double lat, double lon)
        {
            if (double.IsNaN(lat) || double.IsNaN(lon)) return;
            bool isNew = place == null;
            if (mapUser == null) mapUser = Bookshops.LoadUser();
            string nearCity = "";
            if (isNew && mapTowns != null)
            {
                var t = mapTowns.OrderBy(x => Bookshops.Km(lat, lon, x.Lat, x.Lon)).FirstOrDefault();
                if (t != null && Bookshops.Km(lat, lon, t.Lat, t.Lon) < 15) nearCity = t.Name;
            }
            using (var f = new Form { Text = isNew ? "Adaugă un loc pe hartă" : "Editează locul", Size = new Size(S(540), S(isNew ? 580 : 560)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(16)) })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);
                var intro = new Label
                {
                    Dock = DockStyle.Top, Height = S(isNew ? 60 : 40), BackColor = Theme.Bg, ForeColor = Theme.TextSoft, UseMnemonic = false,
                    Text = "Locul apare pe hartă la coordonatele " + lat.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.00000", CultureInfo.InvariantCulture) +
                           (isNew ? ".\nPentru altă poziție: clic-dreapta pe hartă, exact în locul lui → „Adaugă…”." : ".")
                };
                var kind = Combo(new[] { "Anticariat", "Librărie" }, 160);
                kind.SelectedIndex = place != null && place.Kind != "anticariat" ? 1 : 0;
                Func<string, string, string, Control[]> field = (cap, value, cue) =>
                {
                    var l = new Label { Text = cap, Dock = DockStyle.Top, Height = S(24), ForeColor = Theme.TextSoft, BackColor = Theme.Bg, TextAlign = ContentAlignment.BottomLeft, UseMnemonic = false };
                    var b = new InputBox(null, false) { Dock = DockStyle.Top, Height = S(36) };
                    b.Text = value ?? "";
                    if (cue != null) Theme.Cue(b.Box, cue);
                    return new Control[] { l, b };
                };
                var fName = field("Nume", place != null ? place.Name : "", "ex.: Anticariat Odin");
                var fStreet = field("Stradă și număr", place != null ? place.Street : "", "ex.: Strada Alexandru Lăpușneanu 17");
                var fCity = field("Localitate", place != null ? place.City : nearCity, null);
                var fWeb = field("Site (opțional)", place != null ? place.Website : "", "ex.: https://anticariat-exemplu.ro");
                var fPhone = field("Telefon (opțional)", place != null ? place.Phone : "", null);
                var fNote = field("Program sau notă (opțional)", place != null ? (place.Hours + (place.Hours.Length > 0 && place.Note.Length > 0 ? " · " : "") + place.Note) : "", "ex.: Lu–Vi 10–18");
                var kindRow = new Panel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Bg };
                var kl = new Label { Text = "Tip", Dock = DockStyle.Left, Width = S(60), ForeColor = Theme.TextSoft, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                kind.Dock = DockStyle.Left;
                kindRow.Controls.Add(kind);
                kindRow.Controls.Add(kl);
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
                var ok = new NeonButton(isNew ? "Adaugă" : "Salvează", null, ButtonKind.Primary) { Margin = new Padding(0) };
                var cancel = new NeonButton("Anulează", null, ButtonKind.Secondary);
                cancel.Click += (s, e) => f.Close();
                ok.Click += (s, e) =>
                {
                    if (((InputBox)fName[1]).Text.Trim().Length == 0) { ((InputBox)fName[1]).Box.Focus(); SetStatus("Scrie numele locului."); return; }
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                buttons.Controls.AddRange(new Control[] { ok, cancel });
                var controls = new List<Control> { intro, Gap(DockStyle.Top, 4), kindRow };
                foreach (var fc in new[] { fName, fStreet, fCity, fWeb, fPhone, fNote }) controls.AddRange(fc);
                controls.Add(buttons);
                Stack(f, controls.ToArray());
                f.CancelButton = cancel;
                var cts = new CancellationTokenSource();
                if (isNew)
                {
                    // adresa locului din clic: strada, numărul și localitatea din OpenStreetMap (Nominatim), cât timp nu le-ai scris tu
                    f.FormClosed += (s, e) => cts.Cancel();
                    f.Shown += async (s, e) =>
                    {
                        var nameBox = (InputBox)fName[1];
                        var streetBox = (InputBox)fStreet[1];
                        var cityBox = (InputBox)fCity[1];
                        string baseText = intro.Text;
                        intro.Text = baseText + "\nCaut adresa acestui loc în OpenStreetMap…";
                        Bookshops.ReverseAddress ra = null;
                        try { ra = await Bookshops.ReverseGeocode(lat, lon, cts.Token); } catch { }
                        if (f.IsDisposed || cts.IsCancellationRequested) return;
                        if (ra == null || (ra.Street.Length == 0 && ra.City.Length == 0))
                        {
                            intro.Text = baseText + "\nAdresa nu s-a putut afla automat (fără internet?); scrie-o tu.";
                            return;
                        }
                        if (streetBox.Text.Trim().Length == 0) streetBox.Text = ra.Street;
                        if (ra.City.Length > 0 && (cityBox.Text.Trim().Length == 0 || cityBox.Text == nearCity)) cityBox.Text = ra.City;
                        if (ra.ShopName.Length > 0 && nameBox.Text.Trim().Length == 0)
                        {
                            nameBox.Text = ra.ShopName;
                            kind.SelectedIndex = ra.ShopKind == "librarie" ? 1 : 0;
                        }
                        intro.Text = baseText + "\nAdresa e completată din OpenStreetMap" + (ra.ShopName.Length > 0 ? ", cu numele magazinului de acolo" : "") +
                                     "; verifică numărul.";
                    };
                }
                if (f.ShowDialog(this) != DialogResult.OK) return;
                if (isNew) { place = new MapPlace { Source = "user", Lat = lat, Lon = lon }; mapUser.Add(place); }
                place.Kind = kind.SelectedIndex == 0 ? "anticariat" : "librarie";
                place.Name = ((InputBox)fName[1]).Text.Trim();
                place.Street = ((InputBox)fStreet[1]).Text.Trim();
                place.City = ((InputBox)fCity[1]).Text.Trim();
                string web = ((InputBox)fWeb[1]).Text.Trim();
                place.Website = web.Length > 0 && !web.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "https://" + web : web;
                place.Phone = ((InputBox)fPhone[1]).Text.Trim();
                place.Hours = "";
                place.Note = ((InputBox)fNote[1]).Text.Trim();
            }
            string name = place.Name;
            SaveMapUser(isNew ? "„" + name + "” a fost adăugat pe hartă." : "„" + name + "” a fost actualizat.");
            var added = mapUser.LastOrDefault(p => p.Name == name);
            if (isNew && added != null) mapView.Post(new Dictionary<string, object> { { "type", "focus" }, { "id", added.Id } });
        }
    
        // ------------------------------------------------------------------ harta detaliată (descărcată la cerere)

        MapRelease mapRelease;            // ultima hartă publicată pe GitHub (aflată o dată pe sesiune)
        bool mapReleaseChecked, mapDlLater;
        CancellationTokenSource mapDlCts;

        static string MegaBytes(long bytes)
        {
            return (bytes / 1048576.0).ToString(bytes < 10 * 1048576L ? "0.0" : "0", new CultureInfo("ro-RO")) + " MB";
        }

        static string MapDateOf(string tag)
        {
            DateTime d;
            string t = (tag ?? "").Replace(VectorMap.TagPrefix, "");
            return DateTime.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                ? d.ToString("d MMMM yyyy", new CultureInfo("ro-RO")) : t;
        }

        bool MapUpdateAvailable
        {
            get { return mapRelease != null && VectorMap.Installed && string.CompareOrdinal(mapRelease.Tag, VectorMap.InstalledTag) > 0; }
        }

        void UpdateMapButton()
        {
            if (btnMapVector == null) return;
            btnMapVector.Text = mapDlCts != null ? "Oprește descărcarea hărții"
                              : !VectorMap.Installed ? "Descarcă hartă offline"
                              : "Actualizează hartă";
            btnMapVector.Fit();
        }

        /// <summary>Spune paginii dacă are harta offline; o dată pe sesiune caută pe GitHub o versiune (mai nouă).</summary>
        void SendVectorState()
        {
            if (VectorMap.Installed) mapView.Post(new Dictionary<string, object> { { "type", "vector" }, { "base", VectorMap.Base }, { "ver", VectorMap.InstalledTag } });
            CheckMapRelease();
        }

        async void CheckMapRelease()
        {
            if (!mapReleaseChecked)
            {
                mapReleaseChecked = true;
                try { mapRelease = await VectorMap.FindAsync(CancellationToken.None); } catch { mapRelease = null; }
            }
            OfferMap();
        }

        /// <summary>Oferta de pe hartă: descărcarea (prima dată) sau actualizarea hărții offline.</summary>
        void OfferMap()
        {
            UpdateMapButton();
            if (mapDlCts != null || mapView == null) return;
            bool installed = VectorMap.Installed, newer = MapUpdateAvailable;
            if ((installed && !newer) || mapDlLater) { mapView.Post(new Dictionary<string, object> { { "type", "mapdl" }, { "state", "hide" } }); return; }
            var m = new Dictionary<string, object> { { "type", "mapdl" }, { "state", mapRelease == null ? "error" : "offer" } };
            if (newer)
            {
                m["title"] = "E disponibilă o hartă offline mai nouă";
                m["text"] = "Din " + MapDateOf(mapRelease.Tag) + ". Locațiile adăugate manual de tine se păstrează.";
            }
            else
            {
                m["title"] = "Descarcă hartă offline";
                m["text"] = mapRelease == null
                    ? "Nu o găsesc acum pe pagina GitHub a aplicației (fără internet?)."
                    : "Străzile din toate localitățile cu librării și, în jurul fiecărei librării, clădirile, magazinele și numerele de casă. " +
                      "Generată din OpenStreetMap; se descarcă o singură dată și merge fără internet.";
            }
            if (mapRelease != null && mapRelease.Size > 0) m["size"] = MegaBytes(mapRelease.Size);
            mapView.Post(m);
        }

        async void MapVectorButton()
        {
            if (mapDlCts != null) { mapDlCts.Cancel(); return; }
            if (!VectorMap.Installed) { mapDlLater = false; DownloadVectorMap(); return; }
            SetStatus("Verific pe GitHub dacă există o versiune mai nouă a hărții offline…");
            try
            {
                mapRelease = await VectorMap.FindAsync(CancellationToken.None);
                mapReleaseChecked = true;
            }
            catch (Exception ex)
            {
                SetStatus("Nu am putut verifica actualizarea hărții offline: " + ex.Message, Tone.Error);
                MessageBox.Show(this, "Nu am putut verifica acum pe GitHub:\n" + ex.Message, "Hartă offline", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MapUpdateAvailable)
            {
                mapDlLater = false;
                DownloadVectorMap();
                return;
            }
            string verInfo = VectorMap.InstalledTag.Length > 0 ? "din " + MapDateOf(VectorMap.InstalledTag) + ", " : "";
            SetStatus("Ai deja ultima versiune a hărții offline.");
            MessageBox.Show(this,
                "Ai deja ultima versiune a hărții offline (" + verInfo + MegaBytes(VectorMap.InstalledSize) + ").\n\n" +
                "Locațiile adăugate manual de tine sunt salvate separat și se păstrează local la fiecare actualizare.",
                "Hartă offline", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void DeleteVectorMap()
        {
            if (!VectorMap.Installed) return;
            string info = "Harta offline " + (VectorMap.InstalledTag.Length > 0 ? "din " + MapDateOf(VectorMap.InstalledTag) + " " : "") +
                          "ocupă " + MegaBytes(VectorMap.InstalledSize) + ".\n\nO ștergi de pe calculator? O poți descărca din nou oricând (locațiile adăugate manual NU se șterg).";
            if (MessageBox.Show(this, info, "Hartă offline", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            VectorMap.Delete();
            mapView.Post(new Dictionary<string, object> { { "type", "vectorOff" } });
            mapDlLater = false;
            OfferMap();
            SetStatus("Harta offline a fost ștearsă.");
        }

        async void DownloadVectorMap()
        {
            if (mapDlCts != null) return;
            var cts = mapDlCts = new CancellationTokenSource();
            var job = BeginJob("Descarc harta offline", navMap, btnMapVector);
            UpdateMapButton();
            Action<string, double> progress = (text, pct) => mapView.Post(new Dictionary<string, object>
                { { "type", "mapdl" }, { "state", "progress" }, { "title", "Descarc harta offline…" }, { "text", text }, { "pct", pct } });
            try
            {
                progress("Caut harta pe GitHub…", 0);
                if (mapRelease == null || !mapReleaseChecked) { mapReleaseChecked = true; mapRelease = await VectorMap.FindAsync(cts.Token); }
                if (mapRelease == null) throw new Exception("harta nu e publicată (încă) pe pagina GitHub a aplicației.");
                var r = mapRelease;
                await VectorMap.DownloadAsync(r, (done, total) => BeginInvokeSafe(() =>
                {
                    if (mapDlCts != cts) return;
                    string t = MegaBytes(done) + (total > 0 ? " din " + MegaBytes(total) : "");
                    progress(t, total > 0 ? 100.0 * done / total : 0);
                    RenameJob(job, "Descarc harta offline: " + t);
                }), cts.Token);
                mapView.Post(new Dictionary<string, object> { { "type", "mapdl" }, { "state", "hide" } });
                mapView.Post(new Dictionary<string, object> { { "type", "vector" }, { "base", VectorMap.Base }, { "ver", r.Tag } });
                SetStatus("Harta offline a fost descărcată (" + MegaBytes(VectorMap.InstalledSize) + ", date din " + MapDateOf(r.Tag) + ").", Tone.Success);
            }
            catch (OperationCanceledException)
            {
                SetStatus("Descărcarea hărții offline a fost oprită.");
                mapDlCts = null;
                OfferMap();
            }
            catch (Exception ex)
            {
                string msg = ex is HttpRequestException ? "nu mă pot conecta la GitHub (" + ex.Message + ")" : ex.Message;
                SetStatus("Harta offline nu s-a descărcat: " + msg, Tone.Error);
                mapView.Post(new Dictionary<string, object> { { "type", "mapdl" }, { "state", "error" }, { "title", "Harta offline nu s-a descărcat" }, { "text", msg } });
            }
            finally
            {
                if (mapDlCts == cts) mapDlCts = null;
                EndJob(job);
                cts.Dispose();
                UpdateMapButton();
            }
        }

        // ------------------------------------------------------------------ cartea de la Disponibilitate, pe hartă

        Dictionary<string, object> mapAvail;   // ultimul mesaj „avail”, retrimis când harta e gata

        /// <summary>
        /// Magazinele în care s-a găsit cartea (în stoc sau cu stoc nespecificat), pentru hartă: locurile lor apar cu verde.
        /// focus: magazinul ales (harta se duce exact la acel loc și estompează celelalte locuri disponibile până se închide cardul).
        /// priceStores: magazinele selectate cu Ctrl+Click stânga, cărora li se afișează numele + prețul deasupra pe hartă și panoul multi-magazin în dreapta.
        /// </summary>
        void SendAvailToMap(string focus, bool show, ICollection<string> priceStores = null)
        {
            var stores = new Dictionary<string, object>();
            foreach (ListViewItem it in lvStores.Items)
            {
                var r = RowResult(it);
                if (r == null || !(r.Available || r.StockUnknown)) continue;
                var b = r.Best;
                stores[r.Store.Name] = new Dictionary<string, object>
                {
                    { "title", b != null ? b.Title : "" },
                    { "author", b != null ? b.Author : "" },
                    { "price", b != null ? b.Price : "" },
                    { "url", b != null ? b.Url : StoreSearchPage(r) },
                    { "stock", r.Available },
                    { "kind", r.KindText ?? "" },
                    { "hits", r.Hits.Count },
                    { "cat", CatName(r.Store.Category) },
                    { "city", r.Store.City ?? "" }
                };
            }
            var prices = priceStores != null ? priceStores.Where(s => stores.ContainsKey(s)).ToArray() : new string[0];
            mapAvail = new Dictionary<string, object>
            {
                { "type", "avail" },
                { "title", lastStoreQuery.Text.Length > 0 ? lastStoreQuery.Describe() : storeQuery },
                { "stores", stores },
                { "priceStores", prices }
            };
            if (focus != null) mapAvail["focus"] = focus;
            if (mapView != null && (show || mapView.Ready)) mapView.Post(mapAvail);
            if (show) ShowPage(pageMap, navMap);
            mapAvail.Remove("focus");
        }

        /// <summary>„Arată pe hartă unde se află” (clic-dreapta): focalizează magazinul sau grupul de magazine selectate cu Ctrl.</summary>
        void ShowFocusedStoreOnMap()
        {
            var shops = MapShopsByStore();
            var selectedAvail = SelectedStoreResults().Where(r => r.Available || r.StockUnknown).ToList();
            var any = lvStores.Items.Cast<ListViewItem>().Select(RowResult).Where(r => r != null && (r.Available || r.StockUnknown)).ToList();
            if (any.Count == 0) { SetStatus("Cartea nu a fost găsită încă în niciun magazin: nu am ce arăta pe hartă.", Tone.Warning); return; }
            if (!any.Any(r => shops.ContainsKey(r.Store.Name)))
            {
                SetStatus("Niciunul dintre magazinele în care e cartea nu are adrese pe hartă (sunt doar online).", Tone.Warning);
                return;
            }
            if (ctrlSelectedStores.Count >= 1 && (ctrlSelectedStores.Count >= 2 || selectedAvail.Count >= 1))
            {
                SendAvailToMap(null, true, ctrlSelectedStores);
                return;
            }
            var sel = selectedAvail.FirstOrDefault();
            if (sel != null && !shops.ContainsKey(sel.Store.Name))
                SetStatus("„" + sel.Store.Name + "” nu are adrese pe hartă; arăt celelalte magazine cu cartea.", Tone.Info);
            string focus = sel != null && shops.ContainsKey(sel.Store.Name) ? sel.Store.Name : null;
            SendAvailToMap(focus, true, ctrlSelectedStores);
        }

        /// <summary>„Vezi pe hartă”: magazinele disponibile + numele și prețurile celor selectate cu Ctrl+Click stânga.</summary>
        void ShowStoresOnMap()
        {
            var shops = MapShopsByStore();
            var any = lvStores.Items.Cast<ListViewItem>().Select(RowResult).Where(r => r != null && (r.Available || r.StockUnknown)).ToList();
            if (any.Count == 0) { SetStatus("Cartea nu a fost găsită încă în niciun magazin: nu am ce arăta pe hartă.", Tone.Warning); return; }
            if (!any.Any(r => shops.ContainsKey(r.Store.Name)))
            {
                SetStatus("Niciunul dintre magazinele în care e cartea nu are adrese pe hartă (sunt doar online).", Tone.Warning);
                return;
            }
            if (ctrlSelectedStores.Count > 0)
            {
                SendAvailToMap(null, true, ctrlSelectedStores);
                return;
            }
            var sel = SelectedStoreResults().FirstOrDefault(r => r.Available || r.StockUnknown);
            if (sel != null && !shops.ContainsKey(sel.Store.Name))
                SetStatus("„" + sel.Store.Name + "” nu are adrese pe hartă; arăt celelalte magazine cu cartea.", Tone.Info);
            SendAvailToMap(sel != null && shops.ContainsKey(sel.Store.Name) ? sel.Store.Name : null, true, null);
        }
    }
}
