using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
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
        NeonButton btnMapRefresh;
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
            var tips = new ToolTip();
            tips.SetToolTip(btnMapRefresh, "Descarcă din nou librăriile și anticariatele din OpenStreetMap. Când serverele sunt aglomerate poate dura câteva minute; un nou clic oprește descărcarea.");
            tips.SetToolTip(bAdd, "Adaugă un anticariat sau o librărie care lipsește. Poți face asta și din clic-dreapta pe hartă, exact în locul lui.");
            tips.SetToolTip(bGoogle, "Deschide în browser Google Maps cu anticariatele din orașul afișat pe hartă (cu toată țara pe ecran: din București). Acolo apar și cele care lipsesc din OpenStreetMap.");
            tools.Controls.AddRange(new Control[] { btnMapRefresh, bAdd, bGoogle });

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
    }
}
