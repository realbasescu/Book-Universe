using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    /// <summary>O librărie sau un anticariat de pe hartă.</summary>
    public class MapPlace
    {
        public string Id = "", Name = "", Kind = "librarie";   // Kind: anticariat | librarie
        public double Lat, Lon;
        public string Street = "", City = "", Postcode = "", Phone = "", Website = "", Email = "", Hours = "", Facebook = "", Note = "";
        public string Source = "osm";     // osm (OpenStreetMap), catalog (lista de magazine), user (adăugat de utilizator)
        public string OsmRef = "";        // node/123, way/456 (pentru „Corectează pe OpenStreetMap”)
        public string StoreName = "";     // magazinul din lista aplicației cu care se potrivește
        public string SourceUrl = "";     // pagina magazinului de unde sunt luate adresa și programul
        public bool Approx;               // poziție aproximativă (centrul localității)
        public bool Unnamed;              // OpenStreetMap nu are numele locului

        public MapPlace Clone() { return (MapPlace)MemberwiseClone(); }
    }

    public class MapTown
    {
        public string Name;
        public double Lat, Lon;
        public int Population;
        public bool City;
    }

    /// <summary>
    /// Librăriile și anticariatele de pe hartă: datele libere din OpenStreetMap (un instantaneu inclus în aplicație,
    /// care se poate actualiza din Overpass API), magazinele din lista aplicației care au adresă (geocodate cu Nominatim)
    /// și locurile adăugate de utilizator.
    /// </summary>
    public static class Bookshops
    {
        const string UserAgentBase = "BookDownloader (desktop app; https://github.com/" + Updater.Repo + ")";

        public const string OverpassQuery =
            "[out:json][timeout:80];area[\"ISO3166-1\"=\"RO\"][admin_level=2]->.a;(" +
            "nwr[\"shop\"=\"books\"](area.a);" +
            "nwr[\"shop\"=\"second_hand\"][\"name\"~\"anticariat|carti|cărți|carte|book\",i](area.a);" +
            "nwr[\"shop\"=\"antiques\"][\"name\"~\"anticariat|carti|cărți|carte|book\",i](area.a);" +
            ");out center tags;node[\"place\"~\"^(city|town)$\"](area.a);out;";

        static readonly string[] OverpassServers =
        {
            "https://overpass-api.de/api/interpreter",
            "https://overpass.private.coffee/api/interpreter",
            "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
        };

        /// <summary>Copia de rezervă: instantaneul din depozitul aplicației, când toate serverele Overpass sunt ocupate.</summary>
        static readonly string BackupSnapshotUrl = "https://raw.githubusercontent.com/" + Updater.Repo + "/main/assets/map/bookshops-osm.json";

        static string OsmCachePath { get { return Path.Combine(AppSettings.Dir, "bookshops-osm.json"); } }
        static string UserPath { get { return Path.Combine(AppSettings.Dir, "bookshops-user.txt"); } }
        static string GeoCachePath { get { return Path.Combine(AppSettings.Dir, "geocode-cache.txt"); } }

        /// <summary>Data datelor OpenStreetMap folosite (din răspunsul Overpass).</summary>
        public static DateTime OsmDate = DateTime.MinValue;

        // ------------------------------------------------------------------ resurse incluse în exe

        public static byte[] Resource(string name)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var s = asm.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream()) { s.CopyTo(ms); return ms.ToArray(); }
            }
        }

        // ------------------------------------------------------------------ OpenStreetMap

        /// <summary>Locurile din OpenStreetMap: din copia actualizată de utilizator sau din instantaneul inclus în aplicație.</summary>
        public static List<MapPlace> LoadOsm(out List<MapTown> towns)
        {
            towns = new List<MapTown>();
            try
            {
                if (File.Exists(OsmCachePath))
                {
                    var list = ParseOsm(File.ReadAllText(OsmCachePath, Encoding.UTF8), towns);
                    if (list.Count > 0) return list;
                    towns.Clear();
                }
            }
            catch { towns.Clear(); }
            try
            {
                var bytes = Resource("bookshops-osm.json");
                if (bytes != null) return ParseOsm(Encoding.UTF8.GetString(bytes), towns);
            }
            catch { }
            return new List<MapPlace>();
        }

        static readonly Regex AntiqRx = new Regex(@"anticar|antikv|antiqu|second[- ]?hand|carte veche|carti vechi|used book|buchantiquariat|antikvar", RegexOptions.IgnoreCase);

        static List<MapPlace> ParseOsm(string json, List<MapTown> towns)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            var places = new List<MapPlace>();
            if (root == null) return places;
            OsmDate = DateTime.MinValue;
            object stamp;
            string ts = null;
            if (root.TryGetValue("timestamp", out stamp)) ts = stamp as string;
            else if (root.TryGetValue("osm3s", out stamp) && stamp is Dictionary<string, object>)
            {
                object t;
                if (((Dictionary<string, object>)stamp).TryGetValue("timestamp_osm_base", out t)) ts = t as string;
            }
            DateTime d;
            if (ts != null && DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d)) OsmDate = d;

            object els;
            if (!root.TryGetValue("elements", out els) || !(els is object[])) return places;
            foreach (var o in (object[])els)
            {
                var e = o as Dictionary<string, object>;
                if (e == null) continue;
                var tags = e.ContainsKey("tags") ? e["tags"] as Dictionary<string, object> : null;
                if (tags == null) continue;
                double lat, lon;
                if (!Coord(e, out lat, out lon)) continue;
                string place = Tag(tags, "place");
                if (place.Length > 0)
                {
                    int pop;
                    int.TryParse(Tag(tags, "population").Replace(".", "").Replace(" ", ""), out pop);
                    string n = Tag(tags, "name");
                    if (n.Length > 0) towns.Add(new MapTown { Name = n, Lat = lat, Lon = lon, Population = pop, City = place == "city" });
                    continue;
                }
                string shop = Tag(tags, "shop");
                if (shop.Length == 0) continue;
                var p = new MapPlace { Lat = lat, Lon = lon, Source = "osm" };
                string type = Convert.ToString(e.ContainsKey("type") ? e["type"] : "n");
                string id = Convert.ToString(e.ContainsKey("id") ? e["id"] : "0", CultureInfo.InvariantCulture);
                type = type.StartsWith("w") ? "way" : type.StartsWith("r") ? "relation" : "node";
                p.OsmRef = type + "/" + id;
                p.Id = "o" + type[0] + id;
                p.Name = First(tags, "name", "name:ro", "brand", "operator");
                string all = p.Name + " " + Tag(tags, "description") + " " + Tag(tags, "books") + " " + Tag(tags, "second_hand") + " " + Tag(tags, "old_name");
                bool antiq = shop == "second_hand" || shop == "antiques" || AntiqRx.IsMatch(StoreSearch.Fold(all));
                p.Kind = antiq ? "anticariat" : "librarie";
                if (p.Name.Length == 0) { p.Name = antiq ? "Anticariat" : "Librărie"; p.Unnamed = true; }
                string street = Tag(tags, "addr:street"), nr = Tag(tags, "addr:housenumber");
                if (street.Length == 0) street = Tag(tags, "addr:place");
                p.Street = (street + (nr.Length > 0 ? " " + nr : "")).Trim();
                p.City = Tag(tags, "addr:city");
                p.Postcode = Tag(tags, "addr:postcode");
                p.Phone = First(tags, "phone", "contact:phone", "contact:mobile");
                p.Website = NormalizeUrl(First(tags, "website", "contact:website", "url"));
                if (!Regex.IsMatch(p.Website, @"^https?://[^/\s]+\.[a-z]{2,}", RegexOptions.IgnoreCase)) p.Website = "";
                p.Facebook = FacebookUrl(Tag(tags, "contact:facebook"));
                p.Email = First(tags, "email", "contact:email");
                p.Hours = Tag(tags, "opening_hours");
                p.Note = Tag(tags, "description");
                places.Add(p);
            }
            // localitatea, unde OpenStreetMap n-o are: cel mai apropiat oraș, până la 15 km
            foreach (var p in places.Where(x => x.City.Length == 0))
            {
                MapTown best = null;
                double bd = 15;
                foreach (var t in towns)
                {
                    double km = Km(p.Lat, p.Lon, t.Lat, t.Lon);
                    if (km < bd) { bd = km; best = t; }
                }
                if (best != null) p.City = best.Name;
            }
            return places;
        }

        static bool Coord(Dictionary<string, object> e, out double lat, out double lon)
        {
            lat = lon = 0;
            var src = e;
            if (!e.ContainsKey("lat") && e.ContainsKey("center")) src = e["center"] as Dictionary<string, object>;
            if (src == null || !src.ContainsKey("lat") || !src.ContainsKey("lon")) return false;
            lat = Convert.ToDouble(src["lat"], CultureInfo.InvariantCulture);
            lon = Convert.ToDouble(src["lon"], CultureInfo.InvariantCulture);
            return true;
        }

        static string Tag(Dictionary<string, object> tags, string k)
        {
            object v;
            return tags.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture).Trim() : "";
        }

        static string First(Dictionary<string, object> tags, params string[] keys)
        {
            foreach (var k in keys) { string v = Tag(tags, k); if (v.Length > 0) return v.Split(';')[0].Trim(); }
            return "";
        }

        /// <summary>Pagina de Facebook: adresa completă sau doar numele paginii („LibrariaDorianGray”).</summary>
        static string FacebookUrl(string v)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0) return "";
            if (Regex.IsMatch(v, @"^(https?://)?([a-z0-9-]+\.)?(facebook|fb)\.com/", RegexOptions.IgnoreCase)) return NormalizeUrl(v);
            v = v.TrimStart('@');
            return Regex.IsMatch(v, @"^[A-Za-z0-9.\-]{3,}$") && !v.Contains("..") ? "https://www.facebook.com/" + v : "";
        }

        /// <summary>
        /// Site-urile verificate (pe paginile lor, decembrie 2026) ale locurilor din OpenStreetMap care nu au unul acolo:
        /// fragment din nume (fără diacritice) | oraș | site | tip (gol = cel din OpenStreetMap).
        /// </summary>
        static readonly string[][] KnownSites =
        {
            new[] { "galeriile cismigiu", "bucuresti", "https://galeriile-cismigiu.ro/", "anticariat" },
            new[] { "anticariat academic", "cluj-napoca", "https://anticariat-academic.ro/", "anticariat" },
            new[] { "radivon", "brasov", "https://anticariatradivon.ro/", "anticariat" },
            new[] { "antic exlibris", "bucuresti", "", "anticariat" },
            new[] { "bookstory", "cluj-napoca", "https://bookstory.ro/", "" },
            new[] { "cartea de nisip", "timisoara", "https://librariacarteadenisip.ro/", "" },
            new[] { "compas", "satu mare", "https://librariacompas.ro/", "" },
            new[] { "viata crestina", "cluj-napoca", "https://viata-crestina.ro/", "" },
            new[] { "agir", "bucuresti", "https://agir.ro/librarie/", "" },
            new[] { "cu dichis", "popesti-leordeni", "https://librariacudichis.ro/", "" },
            new[] { "pauline", "bucuresti", "https://pauline.ro/", "" },
            new[] { "libmag", "bucuresti", "https://libmag.ro/", "" },
            new[] { "universitaria", "constanta", "https://librariauniversitaria.ro/", "" },
            new[] { "bookcity", "alba iulia", "https://bookcity.ro/", "" },
            new[] { "bookcity", "iasi", "https://bookcity.ro/", "" },
            new[] { "koinonia", "cluj-napoca", "https://koinonia.ro/", "" },
            new[] { "koffer", "cluj-napoca", "https://koinonia.ro/", "" },
            new[] { "librarul cu papion", "timisoara", "https://librarulcupapion.ro/", "" },
            new[] { "tritonic", "bucuresti", "https://tritonic.ro/", "" },
        };

        static void ApplyKnownSites(List<MapPlace> list)
        {
            foreach (var p in list)
            {
                if (p.Source == "user") continue;
                string n = StoreSearch.Fold(p.Name).Replace("-", " "), c = StoreSearch.Fold(p.City);
                foreach (var k in KnownSites)
                {
                    if (c != k[1] || !WordIn(n, k[0])) continue;
                    if (p.Website.Length == 0 && k[2].Length > 0) p.Website = k[2];
                    if (k[3].Length > 0) p.Kind = k[3];
                    break;
                }
                if (p.Name == "Anthony Frost English Bookshop" && p.Facebook.Length == 0) p.Facebook = "https://www.facebook.com/anthonyrfrost";
            }
        }

        static string NormalizeUrl(string u)
        {
            u = (u ?? "").Trim();
            if (u.Length == 0) return "";
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) u = "https://" + u.TrimStart('/');
            return u;
        }

        public static double Km(double lat1, double lon1, double lat2, double lon2)
        {
            double r = Math.PI / 180, dLat = (lat2 - lat1) * r, dLon = (lon2 - lon1) * r;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(lat1 * r) * Math.Cos(lat2 * r) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 6371 * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        static HttpClient NewClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            string ver = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgentBase.Replace("BookDownloader ", "BookDownloader/" + ver + " "));
            return c;
        }

        /// <summary>
        /// Descarcă din nou librăriile și anticariatele din OpenStreetMap (Overpass API); dacă toate serverele sunt ocupate,
        /// ia copia de rezervă din depozitul aplicației, când e mai nouă. Întoarce numărul de locuri.
        /// </summary>
        public static async Task<int> RefreshOsm(CancellationToken ct, Action<string> progress)
        {
            Exception last = null;
            DateTime had = OsmDate;
            using (var c = NewClient(TimeSpan.FromSeconds(90)))
            {
                // fiecare server o singură dată: un server ocupat (429, 504) răspunde repede, deci se trece la următorul
                for (int i = 0; i < OverpassServers.Length; i++)
                {
                    string server = OverpassServers[i];
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) progress("serverul " + (i + 1) + " din " + OverpassServers.Length + " (" + new Uri(server).Host + ")");
                    try
                    {
                        var body = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("data", OverpassQuery) });
                        using (var resp = await c.PostAsync(server, body, ct))
                        {
                            string text = await resp.Content.ReadAsStringAsync();
                            if (!resp.IsSuccessStatusCode || !text.TrimStart().StartsWith("{"))
                                throw new Exception("serverele OpenStreetMap (Overpass) sunt ocupate" + (resp.IsSuccessStatusCode ? "" : " (" + (int)resp.StatusCode + ")"));
                            return SaveSnapshot(text);
                        }
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; last = new Exception("serverele OpenStreetMap (Overpass) nu au răspuns la timp"); }
                    catch (Exception ex) { last = ex; }
                    if (i < OverpassServers.Length - 1) await Task.Delay(TimeSpan.FromSeconds(2), ct);
                }

                // copia de rezervă, actualizată odată cu aplicația
                if (progress != null) progress("copia de rezervă de pe GitHub");
                try
                {
                    using (var resp = await c.GetAsync(BackupSnapshotUrl, ct))
                    {
                        string text = resp.IsSuccessStatusCode ? await resp.Content.ReadAsStringAsync() : "";
                        if (text.TrimStart().StartsWith("{"))
                        {
                            var towns = new List<MapTown>();
                            ParseOsm(text, towns);
                            DateTime backup = OsmDate;
                            OsmDate = had;
                            if (backup > had) return SaveSnapshot(text);
                            last = new Exception((last != null ? last.Message : "serverele OpenStreetMap sunt ocupate") + ", iar copia de rezervă nu e mai nouă decât datele tale");
                        }
                    }
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { OsmDate = had; }
            }
            throw last ?? new Exception("OpenStreetMap nu răspunde.");
        }

        static int SaveSnapshot(string text)
        {
            var towns = new List<MapTown>();
            var places = ParseOsm(text, towns);
            if (places.Count < 50) throw new Exception("răspuns incomplet de la OpenStreetMap (" + places.Count + " locuri)");
            Directory.CreateDirectory(AppSettings.Dir);
            string tmp = OsmCachePath + ".tmp";
            File.WriteAllText(tmp, text, Encoding.UTF8);
            if (File.Exists(OsmCachePath)) File.Delete(OsmCachePath);
            File.Move(tmp, OsmCachePath);
            return places.Count;
        }

        // ------------------------------------------------------------------ geocodare (Nominatim), pentru adresele din lista de magazine

        // adresele magazinelor implicite, geocodate cu Nominatim (OpenStreetMap), ca prima deschidere a hărții să nu aștepte
        // coordonatele verificate pe Google Maps (decembrie 2026); au întâietate față de geocode-cache.txt
        static readonly string[] GeoSeed =
        {
            "str. mașina de pâine 49-51, bucurești|44.4551108|26.1262425",
            "str. doamnei 27-29, bucurești|44.4337613|26.1025694",
            "bd. gheorghe magheru 18, bucurești|44.4430943|26.0988338",
            "bd. gheorghe șincai 1-1a, bucurești|44.4147582|26.1048496",
            "piața unirii 25, cluj-napoca|46.7708290|23.5893808",
            "str. academiei 4-6, bucurești|44.4343204|26.0997418",
            "str. zborului 5, iași|47.1599790|27.6290870",
            "str. bariera vâlcii 259, craiova|44.3506294|23.8169478",
            "mogoșești, jud. iași|47.0252514|27.5079336",
            "str. andrei șaguna, sibiu|45.7934452|24.1447113",
            "str. alexandru lăpușneanu 11, iași|47.1676394|27.5785076",
            "str. iacob negruzzi 37, bucurești|44.4504995|26.0751685",
            "șos. mihai bravu 2, bucurești|44.4483678|26.1245842",
            "bd. iancu de hunedoara 64, bucurești|44.4527515|26.0983538",
            "piața victoriei 8, timișoara|45.7517793|21.2242825",
            "piața unirii 2, iași|47.1665950|27.5796242",
            "str. râpei 21, mogoșești, jud. iași|47.0252514|27.5079336",
            "bd. timișoara 101, bucurești|44.423326|25.998853",
            "str. bibescu vodă 19, bucurești|44.4253212|26.1025319",
            "str. mureșenilor 14, brașov|45.6438332|25.5893664",
            "bd. regina elisabeta 16, bucurești|44.4352632|26.0993710",
            "str. doamnei 23, bucurești|44.4335046|26.1021653",
            "bd. nicolae bălcescu 18, bucurești|44.4381363|26.1013558",
            "bd. carol i 40-42, bucurești|44.4368545|26.1106120",
            "str. luigi cazzavillan 12, bucurești|44.4412131|26.0878090",
            "str. alexandru lăpușneanu, iași|47.1677500|27.5783800|~",
            "pietonalul lăpușneanu, iași|47.1674800|27.5786800|~",
            "bd. eroilor 18, cluj-napoca|46.7695785|23.5938946",
            "iulius mall, cluj-napoca|46.7717863|23.6261591",
            "vivo, str. avram iancu 492-500, florești|46.7500111|23.5339756",
            "shopping city, timișoara|45.7257920|21.1986526",
            "str. nicolae bălcescu 10, galați|45.4353556|28.0535982",
        };

        // ------------------------------------------------------------------ magazine verificate pe site-urile lor

        class ShopFact
        {
            public string Store = "", Name, Kind = "anticariat", Address, Hours = "", Phone = "", Website = "", Note = "", Source;
        }

        static ShopFact TC(string name, string address)
        {
            return new ShopFact
            {
                Store = "Târgul Cărții", Name = name, Address = address, Hours = "Mo-Fr 09:00-21:00; Sa 10:00-21:00; Su 10:00-20:00",
                Website = "https://www.targulcartii.ro/", Source = "https://www.targulcartii.ro/magazine-anticariat"
            };
        }

        /// <summary>
        /// Adresele, programul și telefoanele luate de pe site-urile magazinelor (decembrie 2026), nu din Google Maps:
        /// fiecare are pagina sursă, afișată în card.
        /// </summary>
        static readonly ShopFact[] Facts =
        {
            TC("Târgul Cărții Doamnei", "Str. Doamnei 27-29, București"),
            TC("Târgul Cărții Magheru", "Bd. Gheorghe Magheru 18, București"),
            TC("Târgul Cărții Tineretului", "Bd. Gheorghe Șincai 1-1A, București"),
            TC("Târgul Cărții Obor", "Șos. Mihai Bravu 2, București"),
            TC("Târgul Cărții Perla", "Bd. Iancu de Hunedoara 64, București"),
            TC("Târgul Cărții Timișoara", "Piața Victoriei 8, Timișoara"),
            TC("Târgul Cărții Cluj-Napoca", "Piața Unirii 25, Cluj-Napoca"),
            TC("Târgul Cărții Iași", "Piața Unirii 2, Iași"),
            new ShopFact { Store = "Anticariat Unu", Name = "Anticariat Unu", Address = "Str. Academiei 4-6, București", Hours = "Mo-Fr 09:00-20:00; Sa 10:00-16:00; Su off",
                           Phone = "0765 217 487", Website = "https://www.anticariat-unu.ro/", Source = "https://cumparvandcarti.ro/contacteaza-ne/" },
            new ShopFact { Store = "PrintreCarti", Name = "PrintreCarti", Address = "Str. Mașina de Pâine 49-51, București", Hours = "Mo-Fr 10:00-18:00", Phone = "021 555 2102",
                           Note = "Etajul 1; aici se ridică și comenzile online.", Website = "https://www.printrecarti.ro/", Source = "https://www.printrecarti.ro/contact.html" },
            new ShopFact { Store = "Anticariat Doamnei", Name = "Anticariat Doamnei", Address = "Bd. Timișoara 101, București (Târgul Valea Cascadelor)", Hours = "Mo-Su 11:00-22:00",
                           Phone = "0744 504 276", Note = "În Târgul Valea Cascadelor – Bazarul cu Amintiri. Pe site, firma are adresa Str. Ion Manolescu 3-5.",
                           Website = "https://www.anticariat-doamnei.com/", Source = "https://www.anticariat-doamnei.com/despre-noi" },
            new ShopFact { Name = "Antic Exlibris", Address = "Str. Doamnei 23, București", Hours = "Mo-Su 10:00-20:00", Phone = "031 805 21 66",
                           Note = "Mai ales cărți în limba engleză.", Website = "https://www.anticexlibris.ro/", Source = "https://www.anticexlibris.ro/contact" },
            new ShopFact { Store = "Anticariat Logos (Iași)", Name = "Anticariat Logos", Address = "Str. Zborului 5, Iași", Website = "https://anticariatlogos.ro/", Source = "https://anticariatlogos.ro/" },
            new ShopFact { Store = "Anticariat Albert", Name = "Anticariat Albert", Address = "Str. Alexandru Lăpușneanu 11, Iași", Note = "Vizite după programare telefonică.",
                           Website = "https://anticariatalbert.com/", Source = "https://anticariatalbert.com/pages/contact" },
            new ShopFact { Store = "Anticariat Ursu (Iași)", Name = "Anticariat Ursu", Address = "Str. Râpei 21, Mogoșești, jud. Iași", Website = "https://anticariat-ursu.ro/",
                           Source = "https://anticariat-ursu.ro/contacteaza-ne" },
            new ShopFact { Store = "Anticariatonline.ro", Name = "Anticariatonline.ro", Address = "Str. Bariera Vâlcii 259, Craiova", Hours = "Mo-Fr 09:00-17:00", Phone = "0351 405 223",
                           Note = "Pe site e adresa poștală; programul e al telefonului de comenzi.", Website = "https://www.anticariatonline.ro/", Source = "https://www.anticariatonline.ro/contact" },
            new ShopFact { Name = "Anticariat Sala Dalles", Address = "Bd. Nicolae Bălcescu 18, București", Phone = "0792 529 355; 0762 283 969",
                           Note = "La intrarea în Sala Dalles.", Website = "https://www.anticariatdalles.ro/", Source = "https://www.anticariatdalles.ro/cumparam-carti" },
            new ShopFact { Name = "Anticariat Prăvălia nr. 2", Address = "Bd. Carol I 40-42, București", Phone = "0786 300 000", Note = "Magazin de vechituri, cu cărți.",
                           Source = "https://www.facebook.com/people/Magazin-de-Vechituri-Pravalia-Doi/61556014294871/" },
            new ShopFact { Name = "Anticariat Sigma", Address = "Str. Luigi Cazzavillan 12, București", Note = "Adresa e din fișa firmei pe ghidul.ro; verifică înainte să mergi.",
                           Source = "https://www.ghidul.ro/anticariatsigma/" },
            new ShopFact { Name = "Anticariat Odin", Address = "Str. Alexandru Lăpușneanu, Iași", Hours = "Mo-Fr 10:00-18:00", Phone = "0764 053 433",
                           Website = "https://anticariat-odin.ro/", Source = "https://anticariat-odin.ro/contact" },
            new ShopFact { Name = "Anticariat ABC", Address = "Pietonalul Lăpușneanu, Iași", Phone = "0752 004 929",
                           Note = "Are același telefon ca Anticariat Agora (anticariatagora.ro).",
                           Website = "https://anticariat.weebly.com/", Source = "https://anticariat.weebly.com/contact.html" },
            new ShopFact { Name = "Anticariat Hašek", Address = "Bd. Eroilor 18, Cluj-Napoca", Phone = "0729 926 543",
                           Website = "https://anticariathasek.com/", Source = "https://anticariathasek.com/contact/" },
            new ShopFact { Name = "Anticariat Socrate (Iulius Mall)", Address = "Iulius Mall, Cluj-Napoca", Phone = "0742 361 205; 0757 045 041",
                           Source = "https://www.facebook.com/AnticariatSocrate/" },
            new ShopFact { Name = "Anticariat Socrate (VIVO)", Address = "VIVO, Str. Avram Iancu 492-500, Florești", Phone = "0757 045 041",
                           Source = "https://www.facebook.com/AnticariatSocrate/" },
            new ShopFact { Name = "Anticariatul Queen", Address = "Shopping City, Timișoara", Source = "https://www.facebook.com/anticariatqueentimisoara/" },
            new ShopFact { Name = "Anticariat Cronos", Address = "Str. Nicolae Bălcescu 10, Galați", Hours = "Mo-Fr 09:00-17:00", Phone = "0751 167 540",
                           Note = "Și antichități, tablouri.", Website = "https://anticariat-cronos.ro/", Source = "https://anticariat-cronos.ro/" },
            new ShopFact { Store = "Librăria Sophia", Name = "Librăria Sophia", Kind = "librarie", Address = "Str. Bibescu Vodă 19, București", Note = "Carte ortodoxă.",
                           Website = "https://www.librariasophia.ro/", Source = "https://www.librariasophia.ro/" },
            new ShopFact { Store = "Libris", Name = "Librăria Ștefan Octavian Iosif", Kind = "librarie", Address = "Str. Mureșenilor 14, Brașov",
                           Note = "Librăria Libris din Brașov; la aceeași adresă e și sediul libris.ro.", Website = "https://www.libris.ro/", Source = "https://www.libris.ro/" },
            new ShopFact { Store = "Librăria Eminescu", Name = "Librăria Mihai Eminescu", Kind = "librarie", Address = "Bd. Regina Elisabeta 16, București", Hours = "Mo-Fr 10:30-18:00",
                           Website = "https://www.librariaeminescu.ro/", Source = "https://librariaeminescu.ro/contact/" },
        };

        static Dictionary<string, double[]> geoCache;
        static readonly SemaphoreSlim geoGate = new SemaphoreSlim(1, 1);
        static DateTime lastGeo = DateTime.MinValue;

        static string GeoKey(string address)
        {
            string a = Regex.Replace(address ?? "", @"\([^)]*\)", " ");
            return Regex.Replace(a, @"\s+", " ").Trim().TrimEnd(',', ';').Trim().ToLowerInvariant();
        }

        static Dictionary<string, double[]> GeoCache()
        {
            if (geoCache != null) return geoCache;
            var c = new Dictionary<string, double[]>();
            var lines = new List<string>();
            try { if (File.Exists(GeoCachePath)) lines.AddRange(File.ReadAllLines(GeoCachePath, Encoding.UTF8)); } catch { }
            lines.AddRange(GeoSeed);   // coordonatele verificate înlocuiesc geocodările mai vechi din cache
            foreach (var l in lines)
            {
                var p = l.Split('|');
                double lat, lon;
                if (p.Length < 3 || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                    !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) continue;
                c[GeoKey(p[0])] = new[] { lat, lon, p.Length > 3 && p[3] == "~" ? 1.0 : 0.0 };
            }
            return geoCache = c;
        }

        /// <summary>Coordonatele unei adrese deja geocodate (lat, lon, 1 = aproximativ), sau null.</summary>
        public static double[] Cached(string address)
        {
            double[] v;
            return GeoCache().TryGetValue(GeoKey(address), out v) ? v : null;
        }

        static string Expand(string s)
        {
            s = Regex.Replace(s, @"\bStr\.\s*", "Strada ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bBd\.\s*|\bB-dul\s*|\bBdul\.?\s*", "Bulevardul ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bCal\.\s*", "Calea ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bPţa\.?\s*|\bPța\.?\s*|\bP-ța\s*", "Piața ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bjud\.\s*", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        /// <summary>Geocodează o adresă „stradă nr, oraș” cu Nominatim: întâi orașul, apoi strada în interiorul lui (cel mult o cerere pe secundă).</summary>
        public static async Task<double[]> Geocode(string address, CancellationToken ct)
        {
            var hit = Cached(address);
            if (hit != null) return hit;
            string clean = Expand(Regex.Replace(address ?? "", @"\([^)]*\)", " "));
            var parts = clean.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (parts.Count == 0) return null;
            string city = parts.Count > 1 ? parts[parts.Count - 1] : "";
            string street = parts.Count > 1 ? string.Join(", ", parts.Take(parts.Count - 1)) : parts[0];
            double[] result = null;
            using (var c = NewClient(TimeSpan.FromSeconds(30)))
            {
                double[] box = null;
                if (city.Length > 0)
                {
                    var cr = await Nominatim(c, "q=" + Uri.EscapeDataString(city), ct);
                    if (cr != null) box = cr;
                }
                string q = "q=" + Uri.EscapeDataString(street + (box == null && city.Length > 0 ? ", " + city : ""));
                if (box != null)
                    q += "&viewbox=" + string.Join(",", new[] { box[4], box[3], box[5], box[2] }.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "&bounded=1";
                var sr = await Nominatim(c, q, ct);
                if (sr != null) result = new[] { sr[0], sr[1], 0.0 };
                else if (box != null) result = new[] { box[0], box[1], 1.0 };   // strada nu s-a găsit: centrul orașului
            }
            if (result != null)
            {
                GeoCache()[GeoKey(address)] = result;
                try
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    File.AppendAllText(GeoCachePath, GeoKey(address) + "|" + result[0].ToString(CultureInfo.InvariantCulture) + "|" +
                        result[1].ToString(CultureInfo.InvariantCulture) + (result[2] > 0 ? "|~" : "") + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
            return result;
        }

        /// <summary>Adresa de la un punct de pe hartă (Nominatim reverse).</summary>
        public class ReverseAddress
        {
            public string Street = "", City = "", Postcode = "", ShopName = "", ShopKind = "";
        }

        /// <summary>Strada, numărul și localitatea de la coordonatele date; numele magazinului, dacă OpenStreetMap are unul chiar acolo.</summary>
        public static async Task<ReverseAddress> ReverseGeocode(double lat, double lon, CancellationToken ct)
        {
            using (var c = NewClient(TimeSpan.FromSeconds(15)))
            {
                await geoGate.WaitAsync(ct);
                string text;
                try
                {
                    var wait = lastGeo.AddMilliseconds(1100) - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                    lastGeo = DateTime.UtcNow;
                    string url = "https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=18&addressdetails=1&accept-language=ro&lat=" +
                                 lat.ToString("0.000000", CultureInfo.InvariantCulture) + "&lon=" + lon.ToString("0.000000", CultureInfo.InvariantCulture);
                    using (var resp = await c.GetAsync(url, ct))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        text = await resp.Content.ReadAsStringAsync();
                    }
                }
                finally { geoGate.Release(); }
                var r = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
                if (r == null || !r.ContainsKey("address")) return null;
                var a = r["address"] as Dictionary<string, object>;
                if (a == null) return null;
                var res = new ReverseAddress();
                string road = First(a, "road", "pedestrian", "footway", "square", "place", "neighbourhood", "suburb");
                string nr = Tag(a, "house_number");
                res.Street = (road + (nr.Length > 0 && road.Length > 0 ? " " + nr : "")).Trim();
                res.City = First(a, "city", "town", "municipality", "village", "hamlet");
                res.Postcode = Tag(a, "postcode");
                string cat = r.ContainsKey("category") ? Convert.ToString(r["category"], CultureInfo.InvariantCulture) : "";
                string type = r.ContainsKey("type") ? Convert.ToString(r["type"], CultureInfo.InvariantCulture) : "";
                string name = r.ContainsKey("name") ? Convert.ToString(r["name"], CultureInfo.InvariantCulture) : "";
                if (cat == "shop" && !string.IsNullOrEmpty(name) &&
                    (type == "books" || type == "second_hand" || type == "antiques" || AntiqRx.IsMatch(StoreSearch.Fold(name))))
                {
                    res.ShopName = name.Trim();
                    res.ShopKind = type == "books" && !AntiqRx.IsMatch(StoreSearch.Fold(name)) ? "librarie" : "anticariat";
                }
                return res;
            }
        }

        /// <summary>Un rezultat Nominatim: lat, lon, sud, nord, vest, est (sau null).</summary>
        static async Task<double[]> Nominatim(HttpClient c, string query, CancellationToken ct)
        {
            await geoGate.WaitAsync(ct);
            try
            {
                var wait = lastGeo.AddMilliseconds(1100) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                lastGeo = DateTime.UtcNow;
                string url = "https://nominatim.openstreetmap.org/search?format=json&limit=1&countrycodes=ro&accept-language=ro&" + query;
                string text = await c.GetStringAsync(url);
                var arr = new JavaScriptSerializer().DeserializeObject(text) as object[];
                if (arr == null || arr.Length == 0) return null;
                var r = arr[0] as Dictionary<string, object>;
                if (r == null) return null;
                Func<object, double> num = v => double.Parse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                var bb = r.ContainsKey("boundingbox") ? r["boundingbox"] as object[] : null;
                double lat = num(r["lat"]), lon = num(r["lon"]);
                if (bb != null && bb.Length == 4) return new[] { lat, lon, num(bb[0]), num(bb[1]), num(bb[2]), num(bb[3]) };
                return new[] { lat, lon, lat - 0.05, lat + 0.05, lon - 0.07, lon + 0.07 };
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
            finally { geoGate.Release(); }
        }

        // ------------------------------------------------------------------ magazinele din lista aplicației

        static readonly Regex Generic = new Regex(@"\b(librari[ai]|librariile|libraria|anticariat(ul)?|editura|carti?|online|ro)\b|\([^)]*\)|[^\p{L}\p{N} ]", RegexOptions.IgnoreCase);

        /// <summary>Cuvântul distinctiv al numelui unui magazin („Librăriile Humanitas” → „humanitas”), pentru potrivirea cu locurile din hartă.</summary>
        static string StoreKey(Store s)
        {
            string n = Regex.Replace(Generic.Replace(StoreSearch.Fold(s.Name), " "), @"\s+", " ").Trim();
            return n.Length >= 3 && n != "all" && n != "rao" && n != "art" && n != "trei" ? n : "";
        }

        /// <summary>Partea distinctivă a unui nume: fără „librăria”, „anticariat”, numere și semne („Librăria CLB nr. 87” → „clb”).</summary>
        static string NameKey(string name)
        {
            string n = Generic.Replace(StoreSearch.Fold(name ?? ""), " ");
            return string.Join(" ", n.Split(' ').Where(w => w.Length > 0 && w != "nr" && !w.All(char.IsDigit)));
        }

        /// <summary>
        /// Numele unui loc începe cu numele magazinului (fără spații: „Printre Cărți” = „PrintreCarti”; „Cărturești Carusel” = „Cărturești”)
        /// sau, pentru nume lungi, se termină cu el („Verso Cărturești”). Nu se potrivesc „Anticariat Ex-libris” sau „Sedcom Libris” cu Libris.
        /// </summary>
        static bool SameName(string placeName, string key)
        {
            string ck = (key ?? "").Replace(" ", "");
            if (ck.Length < 3) return false;
            foreach (var words in new[] { NameKey(placeName).Split(' '), Regex.Replace(StoreSearch.Fold(placeName ?? ""), @"[^\p{L}\p{N}]+", " ").Trim().Split(' ') })
            {
                string acc = "";
                foreach (var w in words) { acc += w; if (acc == ck) return true; if (acc.Length >= ck.Length) break; }
                if (ck.Length >= 8)
                {
                    acc = "";
                    for (int i = words.Length - 1; i >= 0; i--) { acc = words[i] + acc; if (acc == ck) return true; if (acc.Length >= ck.Length) break; }
                }
            }
            return false;
        }

        static bool SharesDistinctiveWord(string a, string b)
        {
            var wa = NameKey(a).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4).ToList();
            var wb = new HashSet<string>(NameKey(b).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 4));
            return wa.Any(wb.Contains);
        }

        /// <summary>
        /// Locuri din OpenStreetMap care dublează altele (verificate pe Google Maps): „Anticariat "Antic Exlibris"” stă de fapt
        /// pe Anticariat Unu (Str. Academiei 4-6); Antic Exlibris e doar pe Str. Doamnei 23.
        /// </summary>
        static readonly HashSet<string> OsmDuplicates = new HashSet<string> { "node/1814904281" };

        /// <summary>Același loc pus de două ori în OpenStreetMap (același nume, la mai puțin de 60 m): rămâne cel cu mai multe date.</summary>
        static void RemoveOsmDuplicates(List<MapPlace> list)
        {
            list.RemoveAll(p => OsmDuplicates.Contains(p.OsmRef));
            var drop = new HashSet<MapPlace>();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    var a = list[i]; var b = list[j];
                    if (drop.Contains(a) || drop.Contains(b) || a.Source != "osm" || b.Source != "osm" || a.Unnamed || b.Unnamed) continue;
                    string ka = NameKey(a.Name);
                    if (ka.Length < 3 || ka.Replace(" ", "") != NameKey(b.Name).Replace(" ", "") || Km(a.Lat, a.Lon, b.Lat, b.Lon) > 0.15) continue;
                    drop.Add(Richness(a) >= Richness(b) ? b : a);
                }
            list.RemoveAll(drop.Contains);
        }

        static int Richness(MapPlace p)
        {
            return new[] { p.Street, p.Website, p.Phone, p.Hours, p.Email, p.Facebook }.Count(x => !string.IsNullOrEmpty(x));
        }

        static bool WordIn(string text, string word)
        {
            return word.Length > 0 && Regex.IsMatch(" " + text + " ", @"[^\p{L}\p{N}]" + Regex.Escape(word) + @"[^\p{L}\p{N}]");
        }

        static string SiteOf(Store s)
        {
            try { var u = new Uri(s.Build("x")); return u.Scheme + "://" + u.Host + "/"; } catch { return ""; }
        }

        /// <summary>
        /// Leagă locurile OpenStreetMap de magazinele din listă (după nume și oraș), adaugă magazinele din listă care au adresă
        /// geocodată și locurile utilizatorului. Întoarce și adresele care încă trebuie geocodate.
        /// </summary>
        public static List<MapPlace> Merge(List<MapPlace> osm, List<Store> catalog, List<MapPlace> user, List<string> toGeocode)
        {
            var list = new List<MapPlace>(osm);
            RemoveOsmDuplicates(list);
            var local = (catalog ?? new List<Store>()).Where(s => s.Enabled && s.Kind != "browser" && (s.Category == StoreCatalog.AntRo || s.Category == StoreCatalog.LibRo)).ToList();

            // lanțurile de librării (Cărturești, Humanitas, Diverta…): site-ul din listă, unde OpenStreetMap nu are unul
            foreach (var s in local)
            {
                string key = StoreKey(s);
                if (key.Length == 0) continue;
                var cities = s.Cities.Select(StoreSearch.Fold).ToList();
                foreach (var p in list)
                {
                    if (p.StoreName.Length > 0 || !SameName(p.Name, key)) continue;
                    if (cities.Count > 0 && !cities.Contains(StoreSearch.Fold(p.City))) continue;
                    p.StoreName = s.Name;
                    if (p.Website.Length == 0) p.Website = SiteOf(s);
                    if (s.Category == StoreCatalog.AntRo) p.Kind = "anticariat";
                }
            }

            // magazinele verificate pe site-urile lor: completează locul din OpenStreetMap de la aceeași adresă sau se adaugă
            int n = 0;
            foreach (var f in Facts)
            {
                var c = Cached(f.Address);
                if (c == null) { if (toGeocode != null && !toGeocode.Contains(f.Address)) toGeocode.Add(f.Address); continue; }
                string fkey = Regex.Replace(Generic.Replace(StoreSearch.Fold(f.Store.Length > 0 ? f.Store : f.Name), " "), @"\s+", " ").Trim();
                var same = list.Where(p => p.Source == "osm" && Km(p.Lat, p.Lon, c[0], c[1]) < 0.2)
                               .OrderBy(p => Km(p.Lat, p.Lon, c[0], c[1]))
                               .FirstOrDefault(p => SameName(p.Name, fkey) || SameName(p.Name, NameKey(f.Name)));
                if (same == null)
                    same = list.Where(p => p.Source == "osm" && Km(p.Lat, p.Lon, c[0], c[1]) < 0.03)
                               .OrderBy(p => Km(p.Lat, p.Lon, c[0], c[1]))
                               .FirstOrDefault(p => p.Unnamed || SharesDistinctiveWord(p.Name, f.Name));
                if (same == null)
                {
                    same = new MapPlace { Id = "s" + (++n), Name = f.Name, Lat = c[0], Lon = c[1], Approx = c[2] > 0, Source = "site" };
                    list.Add(same);
                }
                same.Kind = f.Kind;
                // numele filialei (Târgul Cărții Perla) în locul celui al lanțului, doar dacă îl continuă
                if (same.Unnamed || same.Source == "site" || StoreSearch.Fold(f.Name).StartsWith(StoreSearch.Fold(same.Name) + " "))
                { same.Name = f.Name; same.Unnamed = false; }
                if (same.Street.Length == 0 || same.Source == "site") { same.Street = StreetOf(f.Address); same.City = CityOf(f.Address, null); }
                if (same.Website.Length == 0) same.Website = f.Website;
                if (f.Hours.Length > 0) same.Hours = f.Hours;
                if (f.Phone.Length > 0) same.Phone = f.Phone;
                if (f.Note.Length > 0) same.Note = f.Note;
                same.SourceUrl = f.Source;
                if (same.Facebook.Length == 0 && f.Source.IndexOf("facebook.com", StringComparison.OrdinalIgnoreCase) >= 0) same.Facebook = f.Source;
                if (f.Store.Length > 0) same.StoreName = f.Store;
            }

            // magazinele din listă cu adresă: un loc pe fiecare adresă (dacă nu e deja pe hartă, la mai puțin de 150 m)
            foreach (var s in local)
            {
                foreach (var addr in s.Addresses)
                {
                    var c = Cached(addr);
                    if (c == null) { if (toGeocode != null && !toGeocode.Contains(addr)) toGeocode.Add(addr); continue; }
                    var near = list.Where(p => p.Source != "user" && Km(p.Lat, p.Lon, c[0], c[1]) < 0.15)
                                   .OrderBy(p => Km(p.Lat, p.Lon, c[0], c[1])).ToList();
                    string key = StoreKey(s);
                    var same = near.FirstOrDefault(p => p.StoreName == s.Name || SameName(p.Name, key));
                    if (same != null)
                    {
                        same.StoreName = s.Name;
                        if (same.Website.Length == 0) same.Website = SiteOf(s);
                        if (s.Category == StoreCatalog.AntRo) same.Kind = "anticariat";
                        if (same.Street.Length == 0) same.Street = StreetOf(addr);
                        continue;
                    }
                    // aceeași adresă ca un magazin deja pus (ex. „Cumpăr și vând cărți” e site-ul Anticariatului Unu): fără al doilea semn în același punct
                    if (near.Any(p => p.Source != "osm" && Km(p.Lat, p.Lon, c[0], c[1]) < 0.025)) continue;
                    list.Add(new MapPlace
                    {
                        Id = "c" + (++n), Name = s.Name, Kind = s.Category == StoreCatalog.AntRo ? "anticariat" : "librarie",
                        Lat = c[0], Lon = c[1], Approx = c[2] > 0, Street = StreetOf(addr), City = CityOf(addr, s),
                        Website = SiteOf(s), Source = "catalog", StoreName = s.Name
                    });
                }
            }
            ApplyKnownSites(list);
            if (user != null) list.AddRange(user);
            return list;
        }

        static string StreetOf(string addr)
        {
            string a = Regex.Replace(addr, @"\([^)]*\)", " ").Trim();
            int i = a.LastIndexOf(',');
            return (i > 0 ? a.Substring(0, i) : a).Trim();
        }

        static string CityOf(string addr, Store s)
        {
            string a = Regex.Replace(addr, @"\([^)]*\)", " ").Trim();
            int i = a.LastIndexOf(',');
            string c = i > 0 ? a.Substring(i + 1).Trim() : "";
            if (c.Length == 0 && s != null && s.Cities.Count > 0) c = s.Cities[0];
            return Regex.Replace(c, @"^jud\.\s*", "", RegexOptions.IgnoreCase);
        }

        // ------------------------------------------------------------------ locurile adăugate de utilizator

        /// <summary>Format: Tip | Nume | lat | lon | Stradă | Oraș | Site | Telefon | Program | Notă</summary>
        public static List<MapPlace> LoadUser()
        {
            var list = new List<MapPlace>();
            try
            {
                if (!File.Exists(UserPath)) return list;
                int i = 0;
                foreach (var raw in File.ReadAllLines(UserPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var p = line.Split('|').Select(x => x.Trim()).ToArray();
                    double lat, lon;
                    if (p.Length < 4 || !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                        !double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) continue;
                    Func<int, string> at = k => p.Length > k ? p[k] : "";
                    list.Add(new MapPlace
                    {
                        Id = "u" + (++i), Kind = StoreSearch.Fold(p[0]).StartsWith("anti") ? "anticariat" : "librarie", Name = p[1], Lat = lat, Lon = lon,
                        Street = at(4), City = at(5), Website = NormalizeUrl(at(6)), Phone = at(7), Hours = at(8), Note = at(9), Source = "user"
                    });
                }
            }
            catch { }
            return list;
        }

        public static void SaveUser(List<MapPlace> list)
        {
            Directory.CreateDirectory(AppSettings.Dir);
            Func<string, string> c = v => (v ?? "").Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
            var sb = new StringBuilder();
            sb.AppendLine("# Librăriile și anticariatele adăugate de tine pe hartă (pagina Hartă din Book Downloader).");
            sb.AppendLine("# O linie pe loc:  Tip (anticariat/librărie) | Nume | latitudine | longitudine | Stradă | Oraș | Site | Telefon | Program | Notă");
            foreach (var p in list)
                sb.AppendLine(string.Join(" | ", new[]
                {
                    p.Kind == "anticariat" ? "anticariat" : "librărie", c(p.Name),
                    p.Lat.ToString("0.0000000", CultureInfo.InvariantCulture), p.Lon.ToString("0.0000000", CultureInfo.InvariantCulture),
                    c(p.Street), c(p.City), c(p.Website), c(p.Phone), c(p.Hours), c(p.Note)
                }));
            File.WriteAllText(UserPath, sb.ToString(), Encoding.UTF8);
        }

        // ------------------------------------------------------------------ pentru pagina hărții

        public static string ToJson(List<MapPlace> places, List<MapTown> towns)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Func<double, double> r6 = v => Math.Round(v, 6);
            var ps = places.Select(p => new Dictionary<string, object>
            {
                { "id", p.Id }, { "n", p.Name }, { "k", p.Kind == "anticariat" ? "a" : "l" }, { "lat", r6(p.Lat) }, { "lon", r6(p.Lon) },
                { "st", p.Street }, { "city", p.City }, { "pc", p.Postcode }, { "ph", p.Phone }, { "web", p.Website }, { "fb", p.Facebook },
                { "em", p.Email }, { "h", p.Hours }, { "note", p.Note }, { "src", p.Source }, { "osm", p.OsmRef }, { "store", p.StoreName }, { "srcUrl", p.SourceUrl },
                { "approx", p.Approx }, { "unnamed", p.Unnamed },
            }).ToList();
            var ts = towns.Select(t => new Dictionary<string, object> { { "n", t.Name }, { "lat", r6(t.Lat) }, { "lon", r6(t.Lon) }, { "p", t.Population }, { "c", t.City } }).ToList();
            return ser.Serialize(new Dictionary<string, object>
            {
                { "type", "data" }, { "places", ps }, { "towns", ts },
                { "osmDate", OsmDate > DateTime.MinValue ? OsmDate.ToLocalTime().ToString("d MMMM yyyy", new CultureInfo("ro-RO")) : "" },
            });
        }
    }
}
