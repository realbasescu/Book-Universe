using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BookDownloader
{
    public enum StoreStatus { Pending, Found, NotFound, Blocked, Unverifiable, Error, BrowserOnly }

    /// <summary>Un magazin (librărie, anticariat, bibliotecă) în care se poate verifica disponibilitatea.</summary>
    public class Store
    {
        public string Category, Name, SearchUrl;   // SearchUrl: cu {q}, {q+} (spații → +) sau {q-} (spații → -); fără {q} = se detectează formularul
        public string Kind = "";                   // "" (pagină HTML), shopify, openlibrary, archive, gutendex, browser
        public bool Enabled = true;
        public string City = "";                   // orașul (orașele, separate prin virgulă) magazinului fizic; gol = online, toată țara
        public string Address = "";                // adresa (adresele, separate prin „;”) magazinului fizic, ex. „Str. Zborului 5, Iași”

        public List<string> Cities
        {
            get { return (City ?? "").Split(',').Select(c => c.Trim()).Where(c => c.Length > 0).ToList(); }
        }

        public List<string> Addresses
        {
            get { return (Address ?? "").Split(';').Select(a => a.Trim()).Where(a => a.Length > 0).ToList(); }
        }

        public string Domain { get { return Http.HostOf(SearchUrl.Replace("{q}", "x").Replace("{q+}", "x").Replace("{q-}", "x")); } }
        public bool HasTemplate { get { return SearchUrl.Contains("{q"); } }

        public string Build(string query)
        {
            string q = query.Trim();
            string plus = string.Join("+", q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
            string dash = string.Join("-", StoreSearch.Fold(q).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
            return SearchUrl.Replace("{q+}", plus).Replace("{q-}", dash).Replace("{q}", Uri.EscapeDataString(q));
        }
    }

    public class StoreHit
    {
        public string Title = "", Url = "", Price = "", Detail = "";
        public string Author = "";       // autorul afișat lângă produs (dacă se poate citi)
        public string Kind = "";         // fizic, ebook, fizic+ebook, audio
        public string Context = "";      // textul din jurul produsului (pentru filtrul „doar autor”)
        public bool? InStock;
        public double Score;
        public bool TitleMatch = true;   // termenul căutat e în titlul produsului (nu doar în textul din jur)
    }

    public class StoreResult
    {
        public Store Store;
        public StoreStatus Status = StoreStatus.Pending;
        public List<StoreHit> Hits = new List<StoreHit>();
        public string Message = "";
        public string SearchUrl;
        public long Ms;

        public StoreHit Best
        {
            get
            {
                return Hits.OrderByDescending(h => h.InStock == true ? 2 : h.InStock == null ? 1 : 0).ThenByDescending(h => h.Score)
                           .ThenBy(h => h.Price.Length == 0 ? 1 : 0).FirstOrDefault();
            }
        }

        /// <summary>Măcar o potrivire e sigur în stoc (prețul afișat sau o mențiune „în stoc”).</summary>
        public bool Available { get { return Status == StoreStatus.Found && Hits.Any(h => h.InStock == true); } }

        /// <summary>Cartea apare, dar pagina nu spune nimic despre stoc: nu o dăm drept disponibilă.</summary>
        public bool StockUnknown { get { return Status == StoreStatus.Found && !Available && Hits.Any(h => !h.InStock.HasValue); } }

        /// <summary>Tipurile cărților găsite: „Fizic”, „Ebook”, „Fizic, ebook”, „Audio”.</summary>
        public string KindText
        {
            get
            {
                var hits = Hits.Where(h => h.InStock != false).ToList();
                if (hits.Count == 0) hits = Hits;
                bool phys = hits.Any(h => h.Kind.Contains("fizic")), eb = hits.Any(h => h.Kind.Contains("ebook")), au = hits.Any(h => h.Kind == "audio");
                var parts = new List<string>();
                if (phys) parts.Add("Fizic");
                if (eb) parts.Add(parts.Count > 0 ? "ebook" : "Ebook");
                if (au) parts.Add(parts.Count > 0 ? "audio" : "Audio");
                return string.Join(", ", parts);
            }
        }

        /// <summary>Rezultatul văzut prin filtrul de tip (0 toate, 1 doar fizic, 2 doar ebook).</summary>
        public StoreResult View(int kind)
        {
            if (kind == 0 || Status != StoreStatus.Found) return this;
            var hits = Hits.Where(h => kind == 1 ? (h.Kind.Contains("fizic") || h.Kind.Length == 0) : h.Kind.Contains("ebook")).ToList();
            if (hits.Count == Hits.Count) return this;
            var v = new StoreResult { Store = Store, Status = hits.Count > 0 ? StoreStatus.Found : StoreStatus.NotFound, Hits = hits, SearchUrl = SearchUrl, Ms = Ms };
            v.Message = hits.Count > 0 ? hits.Count + (hits.Count == 1 ? " potrivire" : " potriviri") : (kind == 1 ? "are doar ediția electronică" : "are doar ediția tipărită");
            return v;
        }
    }

    /// <summary>Ce caută utilizatorul în magazine și cum se potrivesc rezultatele.</summary>
    public class StoreQuery
    {
        public const int TitleAndAuthor = 0, TitleOnly = 1, AuthorOnly = 2, Anywhere = 3;
        public int Mode = Anywhere;
        public string Title = "", Author = "";

        /// <summary>Textul trimis motorului de căutare al magazinului.</summary>
        public string Text
        {
            get
            {
                if (Mode == AuthorOnly) return Author.Trim();
                if (Mode == TitleOnly) return Title.Trim();
                return (Title + " " + Author).Trim();
            }
        }

        public string Describe()
        {
            switch (Mode)
            {
                case TitleOnly: return "titlul „" + Title.Trim() + "”";
                case AuthorOnly: return "autorul „" + Author.Trim() + "”";
                case TitleAndAuthor: return "„" + Title.Trim() + "”" + (Author.Trim().Length > 0 ? " de " + Author.Trim() : "");
                default: return "„" + Text + "”";
            }
        }
    }

    /// <summary>
    /// Lista de magazine. Se păstrează în %APPDATA%\BookDownloader\stores.txt, ca să poată fi completată
    /// (o linie pe magazin: Categorie | Nume | URL de căutare cu {q} sau doar adresa site-ului | opțiuni).
    /// </summary>
    public static class StoreCatalog
    {
        public const string AntRo = "Anticariate și second-hand (RO)";
        public const string LibRo = "Librării (RO)";
        public const string EdRo = "Edituri (RO)";
        public const string NewWorld = "Carte nouă (străinătate)";
        public const string UsedWorld = "Anticariate (străinătate)";
        public static readonly string[] Categories = { AntRo, LibRo, EdRo, NewWorld, UsedWorld };
        /// <summary>Categoriile cu magazine fizice din România, pentru care contează orașul.</summary>
        public static readonly string[] LocalCategories = { AntRo, LibRo, EdRo };

        const int CatalogVersion = 9;
        // bibliotecile digitale s-au mutat în pagina Cărți (versiunea 2 a listei); versiunea 3: orașele și adresele anticariatelor;
        // versiunea 5: scoase Bookhub (blog cultural, nu librărie) și căutarea Google (o face butonul „Caută pe Google”);
        // versiunea 6: adresele de căutare noi (Libris, CLB, Cartepedia, Librex, Polirom, Humanitas, Vremea, Maremagnum, B&N), Decitre s-a închis
        static readonly string[] Removed = { "Open Library", "Internet Archive", "Project Gutenberg", "Google Books", "WorldCat (biblioteci)",
                                             "Bookhub", "Google: „anticariat”", "Decitre" };
        public static string FilePath { get { return Path.Combine(AppSettings.Dir, "stores.txt"); } }

        static readonly string[] Defaults =
        {
            // ---- anticariate și second-hand, România
            // orașele și adresele magazinelor fizice: după Google Maps (decembrie 2026)
            AntRo + "|PrintreCarti|https://www.printrecarti.ro/?cauta={q}||București|Str. Mașina de Pâine 49-51, București",
            AntRo + "|Târgul Cărții|https://www.targulcartii.ro/cauta/{q-}||București, Cluj-Napoca, Timișoara, Iași|Str. Doamnei 27-29, București; Bd. Gheorghe Magheru 18, București; Bd. Gheorghe Șincai 1-1A, București; Șos. Mihai Bravu 2, București; Bd. Iancu de Hunedoara 64, București; Piața Victoriei 8, Timișoara; Piața Unirii 25, Cluj-Napoca; Piața Unirii 2, Iași",
            AntRo + "|Anticariat Unu|https://www.anticariat-unu.ro/cautare?keyword={q}||București|Str. Academiei 4-6, București",
            AntRo + "|Anticariat Logos (Iași)|https://anticariatlogos.ro/index.php?controller=search&s={q}||Iași|Str. Zborului 5, Iași",
            AntRo + "|Anticariat Arhaic|https://anticariatarhaic.ro/?s={q}&post_type=product|",
            AntRo + "|Anticariatonline.ro|https://www.anticariatonline.ro/cautare/{q}||Craiova|Str. Bariera Vâlcii 259, Craiova",
            AntRo + "|Anticariat Ursu (Iași)|https://anticariat-ursu.ro/index.php?route=product/search&search={q}||Iași|Mogoșești, jud. Iași (lângă Iași)",
            AntRo + "|Anticariat.org|https://www.anticariat.org/advanced_search_result.php?keywords={q}||Sibiu|Str. Andrei Șaguna, Sibiu",
            AntRo + "|Cărți Online (anticariat)|https://www.carti-online.ro/?s={q}&post_type=product||Sibiu|Str. Andrei Șaguna, Sibiu",
            AntRo + "|Anticariat Albert|https://anticariatalbert.com/search/suggest.json?q={q}&resources%5Btype%5D=product&resources%5Blimit%5D=10|shopify|Iași|Str. Alexandru Lăpușneanu 11, Iași",
            AntRo + "|Anticariat Doamnei|https://www.anticariat-doamnei.com/||București|Bd. Timișoara 101, București (Târgul Valea Cascadelor)",
            AntRo + "|Cartea de citit|https://www.carteadecitit.ro/?s={q}&post_type=product|",
            AntRo + "|Cumpăr și vând cărți|https://cumparvandcarti.ro/?s={q}&post_type=product||București|Str. Academiei 4-6, București (la Anticariat Unu)",
            AntRo + "|OLX — cărți|https://www.olx.ro/oferte/q-{q-}/|",
            AntRo + "|Okazii|https://www.okazii.ro/cautare/{q+}.html|",
            // ---- librării, România
            LibRo + "|Libris|https://www.libris.ro/search?iv.q={q}||Brașov|Str. Mureșenilor 14, Brașov",
            LibRo + "|Cărturești|https://carturesti.ro/product/search/{q}|",
            LibRo + "|Elefant|https://www.elefant.ro/search?SearchTerm={q}|",
            LibRo + "|eMAG (cărți)|https://www.emag.ro/search/{q}|",
            LibRo + "|Librex|https://www.librex.ro/search/{q+}/?q={q+}|",
            LibRo + "|Bookzone|https://bookzone.ro/cautare?term={q}|",
            LibRo + "|Books Express (carte străină)|https://www.books-express.ro/search?q={q}|",
            LibRo + "|Okian (carte străină)|https://okian.ro/catalogsearch/result/?q={q}|",
            LibRo + "|Libristo|https://www.libristo.ro/ro/cautare?t={q}|",
            LibRo + "|Cartepedia|https://www.cartepedia.ro/f/search/{q}|",
            LibRo + "|Librăria Delfin|https://www.librariadelfin.ro/cauta?q={q}|",
            LibRo + "|LibrăriaOnline.ro|https://www.librariaonline.ro/advanced_search_result.html?keywords={q}||București|Str. Iacob Negruzzi 37, București",
            LibRo + "|Librarie.net|https://www.librarie.net/cautare-rezultate.php?t={q}|",
            LibRo + "|Librăria Sophia|https://www.librariasophia.ro/?filters.q={q}||București|Str. Bibescu Vodă 19, București",
            LibRo + "|BookNation|https://www.booknation.ro/cauta?q={q}|",
            LibRo + "|CLB|https://www.clb.ro/toate-produsele?fts_fts={q}&ord=200|",
            LibRo + "|Diverta|https://diverta.ro/?q={q}&dispatch=search.results&match=all&pname=Y&pkeywords=Y&search_performed=Y|",
            LibRo + "|Librăria Eminescu|https://www.librariaeminescu.ro/?s={q}&post_type=product||București|Bd. Regina Elisabeta 16, București",
            LibRo + "|Librăriile Humanitas|https://www.libhumanitas.ro/catalogsearch/result/?q={q}|",
            LibRo + "|Paideia|https://www.paideia.ro/en/search?search_query={q}&controller=search||București",
            LibRo + "|Cartier (Chișinău)|https://www.cartier.md/?s={q}&post_type=product||Chișinău",
            // ---- edituri, România
            EdRo + "|Humanitas|https://humanitas.ro/search/{q}|",
            EdRo + "|Polirom|https://polirom.ro/module/iqitsearch/searchiqit?s={q}|",
            EdRo + "|Nemira|https://nemira.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Litera|https://www.litera.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Editura Trei|https://www.edituratrei.ro/cautare?q={q}|",
            EdRo + "|RAO|https://www.raobooks.com/?s={q}|",
            EdRo + "|Corint|https://www.corint.ro/?s={q}&post_type=product|",
            EdRo + "|Curtea Veche|https://www.curteaveche.ro/?s={q}&post_type=product|",
            EdRo + "|Paralela 45|https://www.edituraparalela45.ro/catalogsearch/result/?q={q}|",
            EdRo + "|ALL|https://www.all.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Vremea|https://www.edituravremea.ro/colectii1?search=true&keyword={q}&limitstart=0&option=com_virtuemart&view=category&virtuemart_category_id=0|",
            EdRo + "|Cartea Românească|https://www.cartearomaneasca.ro/info/search/{q}|",
            EdRo + "|Grupul Editorial Art|https://www.editura-art.ro/info/search/{q}|",
            // ---- carte nouă, străinătate
            NewWorld + "|Amazon.com|https://www.amazon.com/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.de|https://www.amazon.de/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.co.uk|https://www.amazon.co.uk/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.fr|https://www.amazon.fr/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.it|https://www.amazon.it/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.es|https://www.amazon.es/s?k={q+}&i=stripbooks|",
            NewWorld + "|Barnes & Noble|https://www.barnesandnoble.com/search?q={q}|",
            NewWorld + "|Waterstones|https://www.waterstones.com/books/search/term/{q+}|",
            NewWorld + "|Blackwell's|https://blackwells.co.uk/bookshop/search/?keyword={q}|",
            NewWorld + "|Foyles|https://www.foyles.co.uk/search?term={q}|",
            NewWorld + "|Bookshop.org|https://bookshop.org/search?keywords={q}|",
            NewWorld + "|Hugendubel|https://www.hugendubel.de/de/search?q={q}|",
            NewWorld + "|Thalia|https://www.thalia.de/suche?sq={q}|",
            NewWorld + "|Fnac|https://www.fnac.com/SearchResult/ResultList.aspx?Search={q}|",
            NewWorld + "|IBS.it|https://www.ibs.it/search/?ts=as&query={q}|",
            NewWorld + "|laFeltrinelli|https://www.lafeltrinelli.it/search/?ts=as&query={q}|",
            NewWorld + "|Casa del Libro|https://www.casadellibro.com/?q={q}|",
            NewWorld + "|bol.com|https://www.bol.com/nl/nl/s/?searchtext={q}|",
            NewWorld + "|Kobo (e-book)|https://www.kobo.com/ww/en/search?query={q}|",
            // ---- anticariate și carte folosită, străinătate
            UsedWorld + "|AbeBooks|https://www.abebooks.com/servlet/SearchResults?kn={q}|",
            UsedWorld + "|ZVAB|https://www.zvab.com/servlet/SearchResults?kn={q}|",
            UsedWorld + "|IberLibro|https://www.iberlibro.com/servlet/SearchResults?kn={q}|",
            UsedWorld + "|AbeBooks.fr|https://www.abebooks.fr/servlet/SearchResults?kn={q}|",
            UsedWorld + "|Booklooker|https://www.booklooker.de/B%C3%BCcher/Angebote/titel={q}|",
            UsedWorld + "|World of Books|https://www.wob.com/en-gb/search?q={q}|",
            UsedWorld + "|Biblio.com|https://www.biblio.com/search.php?keyisbn={q}|",
            UsedWorld + "|Alibris|https://www.alibris.com/booksearch?keyword={q}|",
            UsedWorld + "|Better World Books|https://www.betterworldbooks.com/search/results?q={q}|",
            UsedWorld + "|eBay (cărți)|https://www.ebay.com/sch/i.html?_nkw={q+}&_sacat=267|",
            UsedWorld + "|Maremagnum|https://www.maremagnum.com/en/risultati-ricerca/?free_search={q}|",
            UsedWorld + "|BookFinder (comparator)|https://www.bookfinder.com/search/?keywords={q}&mode=basic&st=sr&ac=qr|browser",
            UsedWorld + "|viaLibri (meta-căutare)|https://www.vialibri.net/searches?all_text={q}|browser",
        };

        public static List<Store> Parse(IEnumerable<string> lines)
        {
            var list = new List<Store>();
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var p = line.Split('|').Select(x => x.Trim()).ToArray();
                if (p.Length < 3 || p[2].Length == 0) continue;
                string url = p[2];
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
                var opts = p.Length > 3 ? p[3].ToLowerInvariant() : "";
                var s = new Store { Category = p[0], Name = p[1], SearchUrl = url, City = p.Length > 4 ? p[4] : "", Address = p.Length > 5 ? p[5] : "" };
                foreach (var o in opts.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (o == "off" || o == "oprit") s.Enabled = false;
                    else s.Kind = o;
                }
                list.Add(s);
            }
            return list;
        }

        static string Line(Store s)
        {
            string opts = s.Kind + (s.Enabled ? "" : (s.Kind.Length > 0 ? "," : "") + "off");
            string city = (s.City ?? "").Trim(), addr = (s.Address ?? "").Trim();
            return s.Category + " | " + s.Name + " | " + s.SearchUrl + " | " + opts +
                   (city.Length > 0 || addr.Length > 0 ? " | " + city : "") + (addr.Length > 0 ? " | " + addr : "");
        }

        /// <summary>
        /// La trecerea la o versiune nouă a listei: orașele și adresele implicite (luate de pe Google Maps) completează
        /// ce lipsește. Orașele scrise de utilizator rămân, doar se adaugă cele noi ale magazinului.
        /// </summary>
        static void MergeLocation(Store old, Store d)
        {
            if (d.City.Length > 0)
            {
                var cities = old.Cities;
                foreach (var c in d.Cities)
                    if (!cities.Any(x => StoreSearch.Fold(x) == StoreSearch.Fold(c))) cities.Add(c);
                old.City = string.Join(", ", cities);
            }
            // adresa scrisă de utilizator rămâne; dacă e doar o parte din adresele implicite (o listă mai veche), se ia cea nouă
            var mine = old.Addresses.Select(StoreSearch.Fold).ToList();
            var defaults = d.Addresses.Select(StoreSearch.Fold).ToList();
            if (mine.Count == 0 || (d.Address.Length > 0 && (mine.All(defaults.Contains) || (mine.Count == 1 && mine[0] == "str. ion minulescu 36, bucuresti"))))
                old.Address = d.Address;
        }

        /// <summary>Citește lista; la prima pornire (sau după o versiune nouă a aplicației) adaugă magazinele implicite.</summary>
        public static List<Store> Load()
        {
            var defaults = Parse(Defaults);
            try
            {
                if (!File.Exists(FilePath)) { Write(defaults); return defaults; }
                var lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                var list = Parse(lines);
                int version = 0;
                var vm = lines.Select(l => Regex.Match(l, @"^#\s*catalog-version:\s*(\d+)")).FirstOrDefault(m => m.Success);
                if (vm != null) int.TryParse(vm.Groups[1].Value, out version);
                if (version < CatalogVersion)
                {
                    // versiune nouă: magazinele implicite primesc adresele actualizate (rămân dezactivate cele oprite de utilizator),
                    // cele noi se adaugă, cele adăugate de utilizator rămân neatinse
                    foreach (var d in defaults)
                    {
                        var old = list.FirstOrDefault(x => string.Equals(x.Name, d.Name, StringComparison.OrdinalIgnoreCase));
                        if (old == null) list.Add(d);
                        else { old.SearchUrl = d.SearchUrl; old.Kind = d.Kind; old.Category = d.Category; MergeLocation(old, d); }
                    }
                    list.RemoveAll(x => Removed.Contains(x.Name, StringComparer.OrdinalIgnoreCase));
                    list = SortByCategory(list);
                    Write(list);
                }
                return list.Count > 0 ? list : defaults;
            }
            catch { return defaults; }
        }

        static List<Store> SortByCategory(List<Store> list)
        {
            return list.Select((s, i) => new { Store = s, Index = i })
                       .OrderBy(x =>
                       {
                           int idx = Array.IndexOf(Categories, x.Store.Category);
                           return idx >= 0 ? idx : 999;
                       })
                       .ThenBy(x => x.Store.Category ?? "", StringComparer.OrdinalIgnoreCase)
                       .ThenBy(x => x.Index)
                       .Select(x => x.Store)
                       .ToList();
        }

        public static void Write(List<Store> list)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                list = SortByCategory(list);
                var sb = new StringBuilder();
                sb.AppendLine("# catalog-version: " + CatalogVersion);
                sb.AppendLine("# Magazinele în care Book Downloader verifică disponibilitatea unei cărți.");
                sb.AppendLine("# O linie pe magazin:  Categorie | Nume | URL de căutare | opțiuni | Oraș | Adresă");
                sb.AppendLine("#   Oraș: localitatea magazinului fizic (mai multe, separate prin virgulă); gol = magazin online, livrează în toată țara.");
                sb.AppendLine("#   Adresă: strada și orașul magazinului fizic (mai multe, separate prin punct și virgulă); se poate lăsa goală.");
                sb.AppendLine("#   URL: {q} = textul căutat; {q+} = cuvinte unite cu +; {q-} = cuvinte unite cu -.");
                sb.AppendLine("#   Poți scrie doar adresa site-ului (ex. https://anticariatul-meu.ro/): aplicația îi găsește singură formularul de căutare.");
                sb.AppendLine("#   Opțiuni: off (dezactivat), browser (doar deschide căutarea în browser), shopify, openlibrary, archive, gutendex.");
                sb.AppendLine("#   Categoriile pot fi oricare; cele noi apar ca filtre în pagina Disponibilitate.");
                string cat = null;
                foreach (var s in list)
                {
                    if (s.Category != cat) { sb.AppendLine(); sb.AppendLine("# ---- " + s.Category); cat = s.Category; }
                    sb.AppendLine(Line(s));
                }
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }
    }

    /// <summary>
    /// Caută o carte în toate magazinele, în paralel, și interpretează paginile de rezultate fără reguli
    /// scrise pentru fiecare site: date structurate (JSON-LD), apoi linkurile de produs al căror text se
    /// potrivește cu căutarea, cu prețul și stocul din apropiere. Site-urile cu verificare anti-bot nu sunt
    /// ocolite: sunt marcate „protejat” și se pot deschide în browser.
    /// </summary>
    public static class StoreSearch
    {
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);
        static readonly Dictionary<string, string> discovered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string DiscoveredPath { get { return Path.Combine(AppSettings.Dir, "stores-discovered.tsv"); } }
        static bool discoveredLoaded;

        // ------------------------------------------------------------------ text
        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().Replace('ß', 's').Replace('ł', 'l').Replace('ø', 'o').Replace('æ', 'a');
        }

        static readonly HashSet<string> Stop = new HashSet<string>
        {
            "de", "si", "la", "a", "al", "ale", "un", "o", "cu", "pe", "din", "in", "si", "sau", "the", "of", "and", "an", "to", "for",
            "der", "die", "das", "und", "le", "les", "des", "du", "et", "el", "los", "las", "il", "lo", "di", "e", "y", "von", "van", "vol"
        };

        public static List<string> Tokens(string query)
        {
            return Regex.Split(Fold(query), @"[^a-z0-9]+").Where(t => t.Length > 0 && (t.Length > 1 || char.IsDigit(t[0])) && !Stop.Contains(t))
                        .Distinct().ToList();
        }

        public static bool IsIsbn(string q)
        {
            string d = Regex.Replace(q ?? "", @"[\s-]", "");
            return Regex.IsMatch(d, @"^(97[89])?\d{9}[\dXx]$");
        }

        static double MatchScore(List<string> tokens, string folded)
        {
            if (tokens.Count == 0) return 0;
            int n = 0;
            foreach (var t in tokens) if (ContainsWord(folded, t)) n++;
            return (double)n / tokens.Count;
        }

        static bool ContainsWord(string folded, string token)
        {
            return ContainsWord(folded, token, false);
        }

        // cuvinte după care termenul căutat e doar repetat de pagină („Rezultate pentru: X”, „Search instead for X”)
        static readonly Regex EchoBefore = new Regex(
            @"(?<![a-z0-9])(?:rezultat\w*|cautat\w*|cautare\w*|cauta|cautati|search\w*|results?|showing|suche\w*|gesucht|ergebnis\w*|treffer|recherche\w*|resultat\w*|ricerca|risultat\w*|busqueda|resultados?|zoek\w*|keywords?|termen\w*|pentru|dupa|for|nach|pour|per|para|instead|vrut|mean|meinten|vouliez|intendevi|quisiste)" +
            @"[^a-z0-9]{0,6}(?:[a-z0-9]+[^a-z0-9]{1,3})?$");

        /// <summary>Caută cuvântul ca întreg (cu sufixe scurte) sau într-o formă apropiată; noEcho = ignoră aparițiile care sunt doar ecoul căutării.</summary>
        static bool ContainsWord(string folded, string token, bool noEcho)
        {
            return ExactWord(folded, token, noEcho) || SimilarWord(folded, token, noEcho);
        }

        /// <summary>Cuvântul ca întreg, cu sufixe scurte (eminescu → eminescu's, herbert → herberts, carte → cartea).</summary>
        static bool ExactWord(string folded, string token, bool noEcho)
        {
            int i = 0;
            while ((i = folded.IndexOf(token, i, StringComparison.Ordinal)) >= 0)
            {
                bool startOk = i == 0 || !char.IsLetterOrDigit(folded[i - 1]);
                int end = i + token.Length;
                int extra = 0;
                while (end + extra < folded.Length && char.IsLetter(folded[end + extra])) extra++;
                if (startOk && extra <= 2 && (!noEcho || !IsEcho(folded, i))) return true;
                i = end;
            }
            return false;
        }

        static bool IsEcho(string folded, int i)
        {
            int from = Math.Max(0, i - 40);
            return EchoBefore.IsMatch(folded.Substring(from, i - from));
        }

        static readonly Regex WordRx = new Regex(@"[\p{L}\p{N}]+");

        /// <summary>
        /// Același cuvânt cu altă terminație: o altă formă gramaticală sau aceeași operă în altă limbă
        /// („monadologia” – „Monadologie”, „istoria” – „istorii”, „Leibniz” – „Leibnitz”, „Eminescu” – „Eminescului”).
        /// Doar pentru cuvinte lungi (cel puțin 6 litere), cu rădăcina comună de cel puțin 6 litere și terminații scurte,
        /// ca „romania” să nu se potrivească cu „romantic” și nici „povestea” cu „povestiri”.
        /// </summary>
        public static bool SimilarWords(string w, string t)
        {
            if (t.Length < 6 || w.Length < 5 || w == t) return w == t;
            if (!t.All(char.IsLetter) || !w.All(char.IsLetter)) return false;
            int l = 0, max = Math.Min(w.Length, t.Length);
            while (l < max && w[l] == t[l]) l++;
            int tw = w.Length - l, tt = t.Length - l;
            return l >= Math.Max(6, t.Length - 2) && tw <= 3 && tt <= 2 && tw + tt <= 4;
        }

        static bool SimilarWord(string folded, string token, bool noEcho)
        {
            if (token.Length < 6 || folded.Length < 5) return false;
            string stem = token.Substring(0, 6);
            if (folded.IndexOf(stem, StringComparison.Ordinal) < 0) return false;
            foreach (Match m in WordRx.Matches(folded))
                if (SimilarWords(m.Value, token) && (!noEcho || !IsEcho(folded, m.Index))) return true;
            return false;
        }

        /// <summary>Textul (deja trecut prin Fold) conține termenul: ca parte dintr-un cuvânt, ca întreg sau într-o formă apropiată.</summary>
        public static bool HasTerm(string folded, string token)
        {
            return folded.Contains(token) || SimilarWord(folded, token, false);
        }

        // ------------------------------------------------------------------ căutare
        public static async Task SearchAll(StoreQuery query, IList<Store> stores, Action<StoreResult> onResult, CancellationToken ct)
        {
            LoadDiscovered();
            var gate = new SemaphoreSlim(12);
            var tasks = stores.Select(async s =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                StoreResult r;
                // fiecare magazin are cel mult un minut (inclusiv așteptarea la browserul intern)
                try { using (var one = CancellationTokenSource.CreateLinkedTokenSource(ct)) { one.CancelAfter(TimeSpan.FromSeconds(60)); r = await SearchOne(s, query, one.Token).ConfigureAwait(false); } }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; r = new StoreResult { Store = s, Status = StoreStatus.Error, Message = "timp expirat" }; }
                catch (Exception ex) { r = new StoreResult { Store = s, Status = StoreStatus.Error, Message = Http.Inner(ex).Message }; }
                finally { gate.Release(); }
                onResult(r);
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        public static async Task<StoreResult> SearchOne(Store store, StoreQuery sq, CancellationToken ct)
        {
            // fără diacriticele românești: multe magazine le strică în adresă („adev?r ?i demonstra?ie”),
            // iar titlurile lor sunt oricum scrise de obicei fără ele
            string query = RomanianAscii(sq.Text);
            var res = new StoreResult { Store = store };
            var sw = Stopwatch.StartNew();
            var tokens = Tokens(query);
            bool isbn = IsIsbn(query);
            if (isbn) tokens = new List<string> { Regex.Replace(query, @"[\s-]", "").ToLowerInvariant() };

            string template = store.HasTemplate ? store.SearchUrl : null;
            if (template == null)
            {
                lock (discovered) discovered.TryGetValue(store.Domain, out template);
                if (template == null)
                {
                    template = await Discover(store.SearchUrl, ct).ConfigureAwait(false);
                    if (template == null)
                    {
                        res.Status = store.Kind == "browser" ? StoreStatus.BrowserOnly : StoreStatus.Unverifiable;
                        res.Message = "nu am găsit formularul de căutare al site-ului";
                        res.SearchUrl = store.SearchUrl;
                        res.Ms = sw.ElapsedMilliseconds;
                        return res;
                    }
                    Remember(store.Domain, template);
                }
            }
            // politețe față de site-uri: după o verificare anti-bot sau un server căzut nu mai trimitem cereri o vreme
            string pause = StoreEtiquette.PauseReason(store.Domain);
            if (pause != null)
            {
                var eff0 = new Store { Category = store.Category, Name = store.Name, SearchUrl = template, Kind = store.Kind };
                res.SearchUrl = eff0.Build(query);
                res.Status = StoreEtiquette.IsBlocked(store.Domain) ? StoreStatus.Blocked : StoreStatus.Error;
                res.Message = pause;
                res.Ms = sw.ElapsedMilliseconds;
                return res;
            }
            var eff = new Store { Category = store.Category, Name = store.Name, SearchUrl = template, Kind = store.Kind };
            res.SearchUrl = eff.Build(query);
            if (store.Kind == "shopify") res.SearchUrl = "https://" + store.Domain + "/search?q=" + Uri.EscapeDataString(query) + "&type=product";
            if (store.Kind == "openlibrary") res.SearchUrl = "https://openlibrary.org/search?q=" + Uri.EscapeDataString(query);
            if (store.Kind == "archive") res.SearchUrl = "https://archive.org/search?query=" + Uri.EscapeDataString(query);
            if (store.Kind == "gutendex") res.SearchUrl = "https://www.gutenberg.org/ebooks/search/?query=" + Uri.EscapeDataString(query);

            string fetchUrl = eff.Build(query);
            // paginile HTML (nu API-urile JSON) se pot încărca și în browserul intern, când cererea simplă nu ajunge
            bool canRender = PageRenderer.Enabled && (store.Kind.Length == 0 || store.Kind == "browser");
            bool rendered = false;
            HttpResult r;
            // O singură verificare pe link: fără reîncercări după erori, fără redescoperirea formularului la 404.
            // Dacă data trecută site-ul a avut nevoie de browserul intern, mergem direct acolo (o singură cerere).
            if (store.Kind == "browser" || (canRender && StoreEtiquette.PrefersRender(store.Domain)))
            {
                if (!canRender)
                {
                    res.Status = StoreStatus.BrowserOnly;
                    res.Message = "se verifică doar în browser";
                    res.Ms = sw.ElapsedMilliseconds;
                    return res;
                }
                r = await Render(fetchUrl, tokens, ct).ConfigureAwait(false);
                rendered = true;
            }
            else
            {
                r = await Http.GetText(fetchUrl, ct, Timeout).ConfigureAwait(false);
                // 403 / verificare JavaScript (ex. Cloudflare): browserul intern o trece ca un om, o singură dată;
                // 429 („prea multe cereri”) și erorile de rețea nu se repetă deloc
                if (canRender && r.Error == null && Refused(r) && r.Status != 429)
                {
                    StoreEtiquette.NoteRender(store.Domain);
                    var rr = await Render(fetchUrl, tokens, ct).ConfigureAwait(false);
                    if (rr.Error == null) { r = rr; rendered = true; }
                }
            }

            while (true)
            {
                res.Ms = sw.ElapsedMilliseconds;
                if (r.Error != null)
                {
                    StoreEtiquette.NoteDown(store.Domain);
                    res.Status = StoreStatus.Error;
                    res.Message = r.Error + " (nu reîncerc automat; poți deschide site-ul în browser)";
                    return res;
                }
                if (r.Status == 404 && !SoftNotFound(r) && !(rendered ? RenderedChallenge(r) : Refused(r)))
                {
                    if (!store.HasTemplate) StoreEtiquette.ForgetTemplate(store.Domain, Forget);
                    res.Status = StoreStatus.Error;
                    res.Message = "adresa de căutare a magazinului nu mai există (404); deschide site-ul";
                    return res;
                }
                if (rendered ? RenderedChallenge(r) : Refused(r))
                {
                    StoreEtiquette.NoteBlocked(store.Domain, r.Status == 429 ? 24 : 12);
                    res.Status = StoreStatus.Blocked;
                    res.Message = rendered ? "site-ul cere verificarea „nu sunt robot”; deschide în browser"
                                : r.Status == 429 ? "prea multe cereri (429); deschide în browser"
                                : r.Status == 404 ? "site-ul refuză cererile automate; deschide în browser"
                                : "protejat de verificare anti-bot; deschide în browser";
                    return res;
                }
                if (!r.Ok && !SoftNotFound(r))
                {
                    if (r.Status >= 500) StoreEtiquette.NoteDown(store.Domain);
                    res.Status = StoreStatus.Error;
                    res.Message = r.Status >= 500 ? "site-ul nu răspunde acum (HTTP " + r.Status + "); încearcă mai târziu" : "HTTP " + r.Status;
                    return res;
                }

                string baseUrl = r.FinalUrl ?? fetchUrl;
                try
                {
                    switch (store.Kind)
                    {
                        case "shopify": res.Hits = ParseShopify(r.Body, "https://" + store.Domain, tokens); break;
                        case "openlibrary": res.Hits = ParseOpenLibrary(r.Body, tokens); break;
                        case "archive": res.Hits = ParseArchive(r.Body, tokens); break;
                        case "gutendex": res.Hits = ParseGutendex(r.Body, tokens); break;
                        default: res.Hits = ParseHtml(r.Body, baseUrl, tokens, isbn); break;
                    }
                }
                catch (Exception ex) { res.Status = StoreStatus.Error; res.Message = "nu am putut citi răspunsul: " + ex.Message; return res; }

                bool html = store.Kind.Length == 0 || store.Kind == "browser";
                // pagina spune explicit că nu a găsit nimic: rămân doar produsele cu termenul în titlu
                // (unele site-uri propun totuși cărți asemănătoare), nu cele potrivite doar după textul din jur
                if (res.Hits.Count > 0 && html && NoResults(r.Body)) res.Hits = res.Hits.Where(h => h.TitleMatch).ToList();
                int raw = res.Hits.Count;
                foreach (var h in res.Hits) if (h.Kind.Length == 0) h.Kind = DefaultKind(store, h);
                if (!isbn) res.Hits = ApplyMode(res.Hits, sq);
                res.Hits = res.Hits.OrderByDescending(h => h.Score).Take(sq.Mode == StoreQuery.AuthorOnly ? 30 : 15).ToList();
                if (res.Hits.Count == 0 && raw > 0)
                {
                    res.Status = StoreStatus.NotFound;
                    res.Message = sq.Mode == StoreQuery.AuthorOnly ? "are cărți despre „" + sq.Author.Trim() + "”, dar nu scrise de el"
                                : sq.Mode == StoreQuery.TitleOnly ? "termenul apare doar la autor sau în descriere, nu în titlu"
                                : "rezultatele nu se potrivesc cu titlul și autorul";
                    return res;
                }
                if (res.Hits.Count > 0)
                {
                    res.Status = StoreStatus.Found;
                    int inStock = res.Hits.Count(h => h.InStock == true), outStock = res.Hits.Count(h => h.InStock == false);
                    res.Message = res.Hits.Count + (res.Hits.Count == 1 ? " potrivire" : " potriviri") +
                                  (inStock > 0 ? ", " + inStock + " în stoc" : "") + (outStock > 0 ? ", " + outStock + " epuizate" : "");
                }
                else if (!html || NoResults(r.Body))
                {
                    res.Status = StoreStatus.NotFound;
                    res.Message = "nu are cartea";
                }
                else if (LooksDynamic(r.Body) || PriceCount(r.Body) < 3 || !MentionsQuery(r.Body, tokens))
                {
                    // (o pagină de rezultate randată pe server repetă de obicei termenii căutați; dacă nu apar deloc,
                    //  rezultatele sunt aduse ulterior prin JavaScript și „nu are” ar fi o concluzie greșită)
                    if (canRender && !rendered)
                    {
                        // rezultatele vin prin JavaScript: de acum înainte site-ul se verifică direct în browserul intern
                        StoreEtiquette.NoteRender(store.Domain);
                        var rr = await Render(fetchUrl, tokens, ct).ConfigureAwait(false);
                        if (rr.Error == null) { r = rr; rendered = true; continue; }
                    }
                    if (rendered && (EchoesQuery(r.Body, tokens) || PriceCount(r.Body) >= 3 && MentionsQuery(r.Body, tokens)))
                    {
                        // pagina randată complet repetă căutarea (sau arată alte produse), dar nu are cartea
                        res.Status = StoreStatus.NotFound;
                        res.Message = "nicio potrivire în pagina de rezultate";
                    }
                    else
                    {
                        res.Status = StoreStatus.Unverifiable;
                        res.Message = rendered && VisibleText(r.Body).Length < 400 ? "site-ul nu afișează nimic (poate e în lucru); verifică în browser"
                                    : rendered ? "pagina nu arată rezultatele în formă de listă; verifică în browser"
                                               : "rezultatele se încarcă prin JavaScript; verifică în browser";
                    }
                }
                else
                {
                    res.Status = StoreStatus.NotFound;
                    res.Message = "nicio potrivire în pagina de rezultate";
                }
                if (rendered && res.Message.Length > 0 && res.Status != StoreStatus.Unverifiable) res.Message += " (browser intern)";
                return res;
            }
        }

        /// <summary>
        /// Unele magazine (Librăria Delfin) răspund cu 404 la o căutare fără rezultate, dar cu pagina întreagă și mesajul
        /// „Căutarea nu a dat niciun rezultat”: e un „nu are”, nu o eroare.
        /// </summary>
        static bool SoftNotFound(HttpResult r)
        {
            return r.Error == null && (r.Status == 404 || r.Status == 410) && (r.Body ?? "").Length > 5000 && NoResults(r.Body);
        }

        static string RomanianAscii(string q)
        {
            var sb = new StringBuilder(q.Length);
            foreach (char ch in q)
            {
                switch (ch)
                {
                    case 'ă': case 'â': sb.Append('a'); break;
                    case 'Ă': case 'Â': sb.Append('A'); break;
                    case 'î': sb.Append('i'); break;
                    case 'Î': sb.Append('I'); break;
                    case 'ș': case 'ş': sb.Append('s'); break;
                    case 'Ș': case 'Ş': sb.Append('S'); break;
                    case 'ț': case 'ţ': sb.Append('t'); break;
                    case 'Ț': case 'Ţ': sb.Append('T'); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        static void Forget(string domain)
        {
            lock (discovered)
            {
                if (!discovered.Remove(domain)) return;
                try { File.WriteAllLines(DiscoveredPath, discovered.Select(kv => kv.Key + "\t" + kv.Value), Encoding.UTF8); } catch { }
            }
        }

        static Task<HttpResult> Render(string url, List<string> tokens, CancellationToken ct)
        {
            return PageRenderer.Render(url, tokens, ct, TimeSpan.FromSeconds(20));
        }

        /// <summary>Răspuns de blocare la o cerere simplă: verificare anti-bot, 403/429/503 sau un „Not Found” de câțiva octeți (Akamai).</summary>
        static bool Refused(HttpResult r)
        {
            if (r.Error != null) return false;
            return Http.IsChallenge(r) || r.Status == 403 || r.Status == 429 || r.Status == 202 || r.Status == 503 ||
                   (r.Status == 404 && r.Body != null && r.Body.Length < 600);
        }

        /// <summary>În browserul intern, doar o pagină care rămâne la verificare (nu un cod HTTP vechi) înseamnă blocaj.</summary>
        static bool RenderedChallenge(HttpResult r)
        {
            if (r.Error != null) return false;
            string b = r.Body ?? "";
            if (Http.IsChallenge(r)) return true;
            if (r.Status == 403 || r.Status == 429 || r.Status == 503 || r.Status == 401) return VisibleText(b).Length < 1500;
            if (r.Status == 404 && b.Length < 600) return true;   // „Not Found” de câțiva octeți: filtru anti-bot (Akamai)
            return Regex.IsMatch(b, "captcha-delivery|px-captcha|g-recaptcha|h-captcha|cf-turnstile|challenges\\.cloudflare\\.com", RegexOptions.IgnoreCase) && VisibleText(b).Length < 1500;
        }

        static readonly string[] NoResultPhrases =
        {
            // fără „0 produse” / „niciun produs” / „no products”: apar și în coșul de cumpărături gol
            "nu am gasit", "nu a fost gasit", "nu au fost gasite", "nu s-au gasit", "nu s-a gasit", "niciun rezultat", "nici un rezultat",
            "am gasit 0 rezultate", "nu exista produse", "nu exista rezultate", "nu exista carti", "nu exista nicio carte", "cautarea nu a returnat",
            "nu corespunde niciun", "nu a returnat niciun", "0 rezultate pentru", "your search returned no", "no products were found",
            "nu am putut gasi", "no results", "nothing found", "did not match any", "no matches", "we couldn't find",
            "we could not find", "keine ergebnisse", "keine treffer", "nichts gefunden", "aucun resultat", "aucun produit", "nessun risultato",
            "sin resultados", "no se han encontrado", "geen resultaten", "nothing matches", "momentan nu sunt produse", "nu sunt produse in aceasta",
            "nu a fost gasita nici o inregistrare", "nici o inregistrare", "nu exista produse care sa corespunda"
        };

        static string VisibleText(string html)
        {
            string t = Regex.Replace(html, @"<(script|style|noscript|svg)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
            return Fold(Html.Text(t));
        }

        // „0 rezultate”, „Rezultate: 0”, „Search for X 0 results”
        static readonly Regex ZeroResults = new Regex(@"(?<![\d.,])0\s+(?:results?|rezultate|resultados|risultati|resultats|ergebnisse|treffer)\b|\b(?:rezultate|results|resultados|risultati|resultats|treffer)\s*:\s*0(?![\d.,])");

        static bool NoResults(string html)
        {
            string t = VisibleText(html);
            return NoResultPhrases.Any(p => t.Contains(p)) || ZeroResults.IsMatch(t);
        }

        /// <summary>Textul vizibil conține toți termenii căutați (pagina de rezultate repetă căutarea).</summary>
        static bool EchoesQuery(string html, List<string> tokens)
        {
            if (tokens.Count == 0) return false;
            string t = VisibleText(html);
            return tokens.All(x => HasTerm(t, x));
        }

        static bool MentionsQuery(string html, List<string> tokens)
        {
            if (tokens.Count == 0) return true;
            string folded = Fold(html);
            return tokens.Any(t => HasTerm(folded, t));
        }

        static int PriceCount(string html)
        {
            string t = Html.Text(Regex.Replace(html, @"<(script|style|noscript|svg)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase));
            return PriceRx.Matches(t).Cast<Match>().Count(m => Regex.IsMatch(m.Value, "[1-9]"));
        }

        static bool LooksDynamic(string html)
        {
            string t = VisibleText(html);
            return t.Length < 1500 || Regex.IsMatch(html, "id=\"(__next|__nuxt|app|root)\"|ng-app|data-reactroot|algolia|instantsearch|searchanise|doofinder|klevu|luigisbox|typesense", RegexOptions.IgnoreCase);
        }

        // ------------------------------------------------------------------ detectarea formularului de căutare
        static void LoadDiscovered()
        {
            lock (discovered)
            {
                if (discoveredLoaded) return;
                discoveredLoaded = true;
                try
                {
                    if (!File.Exists(DiscoveredPath)) return;
                    foreach (var l in File.ReadAllLines(DiscoveredPath, Encoding.UTF8))
                    {
                        var p = l.Split('\t');
                        if (p.Length == 2 && p[1].Contains("{q}")) discovered[p[0]] = p[1];
                    }
                }
                catch { }
            }
        }

        static void Remember(string domain, string template)
        {
            lock (discovered)
            {
                discovered[domain] = template;
                try
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    File.WriteAllLines(DiscoveredPath, discovered.Select(kv => kv.Key + "\t" + kv.Value), Encoding.UTF8);
                }
                catch { }
            }
        }

        static readonly Regex FormRx = new Regex(@"<form\b([^>]*)>([\s\S]*?)</form>", RegexOptions.IgnoreCase);
        static readonly Regex InputRx = new Regex(@"<input\b[^>]*>", RegexOptions.IgnoreCase);
        static readonly Regex QueryNameRx = new Regex(@"^(q|s|search|query|keyword|keywords|term|searchterm|search_query|text|cauta|cautare|k|kw|fts|string|w|sq|search_text|filter_name|qs)$", RegexOptions.IgnoreCase);

        /// <summary>Citește prima pagină a site-ului și construiește URL-ul de căutare din formularul ei (metoda GET).</summary>
        public static async Task<string> Discover(string siteUrl, CancellationToken ct)
        {
            var r = await Http.GetText(siteUrl, ct, Timeout).ConfigureAwait(false);
            string found = r.Ok && !Http.IsChallenge(r) ? FormTemplate(r.Body, r.FinalUrl ?? siteUrl) : null;
            if (found == null && PageRenderer.Enabled)
            {
                // formularul poate fi construit de JavaScript, sau prima pagină e în spatele verificării automate
                var rr = await PageRenderer.Render(siteUrl, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                if (rr.Ok && !Http.IsChallenge(rr)) { r = rr; found = FormTemplate(rr.Body, rr.FinalUrl ?? siteUrl); }
            }
            if (found == null && r.Ok) found = PlatformTemplate(r.Body, r.FinalUrl ?? siteUrl);
            return found;
        }

        /// <summary>Adresa de căutare obișnuită a platformei pe care e făcut magazinul (WooCommerce, Shopify, PrestaShop, OpenCart, Magento).</summary>
        static string PlatformTemplate(string html, string page)
        {
            string root;
            try { var u = new Uri(page); root = u.Scheme + "://" + u.Authority + "/"; } catch { return null; }
            if (Regex.IsMatch(html, @"woocommerce|wc-block|/wp-content/plugins/woocommerce", RegexOptions.IgnoreCase)) return root + "?s={q}&post_type=product";
            if (Regex.IsMatch(html, @"cdn\.shopify\.com|Shopify\.theme", RegexOptions.IgnoreCase)) return root + "search?q={q}&type=product";
            if (Regex.IsMatch(html, @"prestashop", RegexOptions.IgnoreCase)) return root + "index.php?controller=search&s={q}";
            if (Regex.IsMatch(html, @"route=common/home|catalog/view/theme", RegexOptions.IgnoreCase)) return root + "index.php?route=product/search&search={q}";
            if (Regex.IsMatch(html, @"Magento_|mage/cookies|/static/version\d+/frontend/", RegexOptions.IgnoreCase)) return root + "catalogsearch/result/?q={q}";
            if (Regex.IsMatch(html, @"/wp-content/|/wp-includes/", RegexOptions.IgnoreCase)) return root + "?s={q}";
            return null;
        }

        /// <summary>Șablonul de căutare din formularul GET al paginii (sau null).</summary>
        static string FormTemplate(string body, string page)
        {
            string best = null;
            int bestScore = -1;
            foreach (Match fm in FormRx.Matches(body))
            {
                string attrs = fm.Groups[1].Value, inner = fm.Groups[2].Value;
                string method = Html.Attr("<x " + attrs + ">", "method") ?? "get";
                if (!method.Equals("get", StringComparison.OrdinalIgnoreCase)) continue;
                string action = Html.Attr("<x " + attrs + ">", "action");
                string qname = null;
                int score = 0;
                var hidden = new List<string>();
                foreach (Match im in InputRx.Matches(inner))
                {
                    string tag = im.Value;
                    string name = Html.Attr(tag, "name");
                    string type = (Html.Attr(tag, "type") ?? "text").ToLowerInvariant();
                    if (string.IsNullOrEmpty(name)) continue;
                    if (type == "hidden")
                    {
                        hidden.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(Html.Attr(tag, "value") ?? ""));
                        continue;
                    }
                    if (qname != null || (type != "text" && type != "search")) continue;
                    string ph = Fold(Html.Attr(tag, "placeholder") ?? "");
                    int sc = (type == "search" ? 3 : 0) + (QueryNameRx.IsMatch(name) ? 3 : 0) +
                             (Regex.IsMatch(ph, "caut|search|such|cherch|busca|cerca|titlu|carte|autor") ? 2 : 0);
                    if (sc >= 2) { qname = name; score = sc; }
                }
                if (qname == null) continue;
                if (action != null && Regex.IsMatch(action, "login|cont|account|newsletter|subscribe", RegexOptions.IgnoreCase)) continue;
                string target = Html.Resolve(page, string.IsNullOrEmpty(action) ? page : action);
                if (target == null) continue;
                target = target.Split('#')[0];
                string tpl = target + (target.Contains("?") ? "&" : "?") + Uri.EscapeDataString(qname) + "={q}" +
                             (hidden.Count > 0 ? "&" + string.Join("&", hidden.Where(h => !h.StartsWith("form_key") && !h.Contains("token"))) : "");
                tpl = tpl.TrimEnd('&');
                if (score > bestScore) { bestScore = score; best = tpl; }
            }
            return best;
        }

        // ------------------------------------------------------------------ interpretarea paginilor HTML
        static readonly string[] SkipHref = { "javascript:", "mailto:", "tel:", "#" };
        // aplicat doar pe calea URL-ului (fără query: multe linkuri de produs păstrează termenii căutării în query)
        static readonly Regex NavHref = new Regex(@"/search|/cauta|/cautare|/catalogsearch|/tag/|/tags/|/autor|/author|/autori|/categor|/category|/collections?/?$|/login|/cont(/|$)|/account|/cart(/|$)|/basket|/cos(/|$)|cos-adauga|add-to-cart|addtocart|add_to_cart|adauga-in-cos|wishlist|favorit|/compare|/blog/|/sspa/|/gp/help|/customer-reviews",
                                                     RegexOptions.IgnoreCase);
        static readonly Regex GenericText = new Regex(@"^(adauga|adaugă|cos|coș|cumpara|cumpără|detalii|vezi|mai mult|citeste|add to (cart|basket)|buy|details|view|more|in den warenkorb|ajouter|aggiungi|comprar|anadir)\b",
                                                      RegexOptions.IgnoreCase);
        static readonly Regex PriceRx = new Regex(
            // „45 99 lei”: zecimalele scrise ca exponent (<sup>99</sup>), ca la eMAG
            // (și „10.<span>00</span> Lei” → „10. 00 Lei”, „596<sup>,00</sup> Lei” → „596 , 00 Lei”)
            @"(?:(?<n3>\d{1,3}(?:\.\d{3})*)(?:\s?[.,]\s|\s[.,]?\s?)(?<d3>\d{2})\s?(?<c3>lei|ron)(?![a-z]))" +
            @"|(?:(?<c>€|£|\$|US\$|EUR|USD|GBP|RON|CHF)\s?(?<n>\d{1,3}(?:[.,\s]\d{3})*(?:[.,]\d{2})|\d+(?:[.,]\d{2})?))" +
            @"|(?:(?<n2>\d{1,3}(?:[.\s]\d{3})*(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)\s?(?<c2>lei|ron|€|eur|£|\$|usd|gbp|chf|zł|kč)(?![a-z]))",
            RegexOptions.IgnoreCase);
        static readonly Regex OutRx = new Regex(@"stoc epuizat|epuizat|lips[aă] (din )?stoc|indisponibil|nu (mai )?este (in|în) stoc|nu e in stoc|nu (mai )?este disponibil|nu mai avem|\bv[aâ]ndut[aă]?\b|" +
                                                @"\bsto[ck]\s*:?\s*0(?![\d.,])|\b0\s*(?:buc\b|bucăți|bucati|exemplare|ex\.)|cantitate\s*(?:disponibil[aă]\s*)?:?\s*0(?![\d.,])|\b0 (?:in|în|on) (?:stoc|stock)|" +
                                                @"out of stock|sold out|currently unavailable|nicht (mehr )?verfügbar|ausverkauft|vergriffen|indisponible|épuisé|esaurito|non disponibile|agotado|no disponible",
                                                RegexOptions.IgnoreCase);
        // „disponibil” doar ca întreg („Disponibilitate” din filtrele paginii nu înseamnă că produsul e în stoc)
        static readonly Regex InRx = new Regex(@"\b(?:in stoc|în stoc|stoc limitat|stoc furnizor|disponibil[aă]?|livrare in|livrare în|in stock|add to cart|adauga in cos|adaugă în coș|adauga in co|auf lager|sofort lieferbar|en stock|disponibile|disponible)\b", RegexOptions.IgnoreCase);

        class Anchor { public int Start, End; public string Href, Text, Extra = "", Before = ""; public double Score; public string Window; public bool InAnchor; public string Author = "", Own = "", KindText = ""; }

        // texte de interfață care apar lipite de titluri: insigne, butoane
        static readonly Regex Badge = new Regex(@"^(?:-?\d{1,2}\s?%|sponsored ad\s?–|sponsored|sponsorizat|vezi detalii|detalii|nou|new|reducere|xmas deals|black friday|lips[aă] stoc|stoc epuizat|epuizat|top|bestseller|promo(?:tie)?|ofert[aă])(?=\s|$)\s*", RegexOptions.IgnoreCase);

        static readonly Regex ImageCaption = new Regex(@"^(?:copert[aă]\s+(?:produs|c[aă]r[tț]ii)|imagine(?:a)?\s+(?:produs(?:ului)?|c[aă]r[tț]ii)|fotografia produsului|product image|cover(?: image)?(?: of)?)\s*[:\-–]?\s*|\s*(?:fotografia produsului|detalii carte|vezi detalii|product image)$", RegexOptions.IgnoreCase);

        static string TitleOf(string t)
        {
            t = Regex.Replace(t ?? "", @"\s+", " ").Trim();
            string prev;
            do { prev = t; t = Badge.Replace(t, "").Trim(); } while (t != prev && t.Length > 0);
            // textul alternativ al imaginii: „Copertă produs X”, „Coperta cărții 'X'”, „X fotografia produsului”, „X Detalii carte”
            t = ImageCaption.Replace(t, "").Trim().Trim('\'', '"', '„', '”').Trim();
            t = Regex.Replace(t, @"\s*\b(?:copert[aă] produs|fotografia produsului|detalii carte)\b\s*", " ", RegexOptions.IgnoreCase).Trim();
            // „Titlu Titlu”: același text repetat (text + atribut title/alt)
            int half = t.Length / 2;
            if (t.Length > 8 && t.Length % 2 == 1 && t[half] == ' ' && t.Substring(0, half) == t.Substring(half + 1)) t = t.Substring(0, half);
            return t;
        }

        public static List<StoreHit> ParseHtml(string html, string baseUrl, List<string> tokens, bool isbn)
        {
            var hits = new List<StoreHit>();
            if (tokens.Count == 0) return hits;
            hits.AddRange(ParseJsonLd(html, baseUrl, tokens));
            // titluri care doar repetă căutarea (<h1>Liebniz</h1>, <strong>„Liebniz”</strong>): le golesc,
            // ca să nu se lipească de linkurile din jur
            string echo = string.Join(@"[\s\-,.]+", tokens.Select(Regex.Escape));
            html = Regex.Replace(html, @"(<(h[1-6]|strong|b|em|mark|title)\b[^>]*>)(?:\s*<[^>/][^>]*>)*\s*[""„“”'«»]?\s*" + echo + @"\s*[""„“”'«»]?\s*(?:</[^>]+>\s*)*?(</\2>)", "$1$3", RegexOptions.IgnoreCase);

            string baseHost = RootDomain(Http.HostOf(baseUrl));
            string searchPath = "";
            try { searchPath = new Uri(baseUrl).AbsolutePath; } catch { }
            string searchPathNorm = NormPath(searchPath);
            var anchors = new List<Anchor>();
            int pos = 0;
            while (true)
            {
                int a = IndexOfTag(html, "<a", pos);
                if (a < 0) break;
                int gt = html.IndexOf('>', a);
                if (gt < 0) break;
                int close = html.IndexOf("</a>", gt, StringComparison.OrdinalIgnoreCase);
                pos = gt + 1;
                if (close < 0 || close - gt > 3000) continue;
                string tag = html.Substring(a, gt - a + 1);
                string href = Html.Attr(tag, "href");
                if (string.IsNullOrEmpty(href) || SkipHref.Any(x => href.StartsWith(x, StringComparison.OrdinalIgnoreCase))) continue;
                string inner = html.Substring(gt + 1, close - gt - 1);
                string text = Html.Text(inner);
                string extra = (Html.Attr(tag, "title") ?? "") + " " + string.Join(" ", Regex.Matches(inner, @"\balt\s*=\s*""([^""]*)""").Cast<Match>().Select(m => m.Groups[1].Value));
                if (text.Length == 0) text = WebUtility.HtmlDecode(extra).Trim();
                if (text.Length == 0 || text.Length > 400) continue;
                string abs = Html.Resolve(baseUrl, href);
                if (abs == null || !abs.StartsWith("http")) continue;
                if (RootDomain(Http.HostOf(abs)) != baseHost) continue;
                var uri = new Uri(abs);
                string path = uri.AbsolutePath;
                if ((path == "/" && uri.Query.Length == 0) || NavHref.IsMatch(path)) continue;
                // aceeași pagină de căutare (paginare, sortare, „ai vrut să scrii…”): conține chiar termenii căutați
                if (path == searchPath && uri.Query.Length > 0 && tokens.Any(t => Fold(Uri.UnescapeDataString(uri.Query)).Contains(t))) continue;
                if (searchPathNorm.Length > 1 && NormPath(path) == searchPathNorm) continue;   // căutarea pusă în cale (/cauta/x, /titel=x)
                anchors.Add(new Anchor { Start = a, End = close + 4, Href = abs.Split('#')[0], Text = text, Extra = WebUtility.HtmlDecode(extra).Trim() });
            }

            // ferestrele: textul de după fiecare link, până la următorul link de produs
            var candidates = new List<Anchor>();
            for (int i = 0; i < anchors.Count; i++)
            {
                var an = anchors[i];
                if (EchoText.IsMatch(Fold(an.Text).Trim())) continue;   // „Search instead for X”, „Ai vrut să scrii…”
                string ft = Fold(an.Text + " " + an.Extra);
                int hasInAnchor = tokens.Count(t => ContainsWord(ft, t, true));
                if (hasInAnchor == 0 && tokens.Count > 1 && !isbn) continue;   // cel puțin un cuvânt căutat trebuie să fie în link
                bool generic = GenericText.IsMatch(Fold(an.Text).Trim());
                if (generic) continue;
                int end = Math.Min(html.Length, an.End + 8000);
                int lookStart = an.End;
                string winHtml = html.Substring(lookStart, end - lookStart);
                string after = Html.Text(Regex.Replace(winHtml, @"<(script|style)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase));
                if (after.Length > 600) after = after.Substring(0, 600);
                // textul „propriu” al linkului: doar până la linkurile vecine. Într-un meniu, între linkuri nu e nimic,
                // așa că un titlu repetat de pagină („Rezultate pentru X”) nu se lipește de „Contact” sau „Shop”.
                int prevEnd = i > 0 ? anchors[i - 1].End : Math.Max(0, an.Start - 700);
                int nextStart = i + 1 < anchors.Count ? anchors[i + 1].Start : end;
                string ownBefore = BlockText(html, Math.Max(prevEnd, an.Start - 700), an.Start);
                string ownAfter = BlockText(html, an.End, Math.Min(Math.Max(nextStart, an.End), an.End + 3000));
                if (ownBefore.Length > 200) ownBefore = ownBefore.Substring(ownBefore.Length - 200);
                if (ownAfter.Length > 300) ownAfter = ownAfter.Substring(0, 300);
                string own = Fold(an.Text + " " + an.Extra + " " + ownBefore + " " + ownAfter);
                double score = tokens.Count(t => ContainsWord(own, t, true)) / (double)tokens.Count;
                // fără cuvântul căutat în link, potrivirea vine din text (de ex. autorul scris sub titlu):
                // o acceptăm doar dacă lângă link e un preț sau o mențiune de stoc, adică arată ca un produs
                // prețul poate veni după linkuri scurte (editură, autor, „Adaugă în coș”): caut până la următorul produs
                int nextProduct = end;
                for (int j = i + 1; j < anchors.Count; j++)
                    if (anchors[j].Href != an.Href && anchors[j].Text.Length >= 15) { nextProduct = anchors[j].Start; break; }
                string productWin = BlockText(html, an.End, Math.Min(Math.Max(nextProduct, an.End), an.End + 3000));
                if (productWin.Length > 400) productWin = productWin.Substring(0, 400);
                bool productLike = PriceRx.IsMatch(productWin) || InRx.IsMatch(productWin) || OutRx.IsMatch(productWin);
                bool ok;
                if (isbn) ok = own.Replace("-", "").Contains(tokens[0]) && an.Text.Length >= 3 && (hasInAnchor > 0 || productLike);
                else if (tokens.Count == 1) ok = hasInAnchor == 1 || (score >= 1 && productLike && an.Text.Length >= 3 && an.Text.Length <= 150);
                else ok = hasInAnchor >= 1 && score >= (tokens.Count <= 2 ? 0.99 : 0.66) && (hasInAnchor >= tokens.Count || productLike);
                if (!ok) continue;
                an.Score = score + (hasInAnchor > 0 ? 0.2 * hasInAnchor / tokens.Count : 0);
                // cuvintele găsite doar într-o formă apropiată („Monadologie” pentru „monadologia”) trec după potrivirile exacte
                int approx = tokens.Count(t => !ExactWord(own, t, true) && SimilarWord(own, t, true));
                if (approx > 0) an.Score -= 0.15 * approx / tokens.Count;
                an.InAnchor = hasInAnchor > 0;
                an.Window = after;
                int blockStart = Math.Max(prevEnd, an.Start - 700), blockEnd = Math.Min(Math.Max(nextProduct, an.End), an.End + 3000);
                an.Author = ExtractAuthor(html.Substring(blockStart, Math.Max(0, blockEnd - blockStart)), productWin);
                an.Own = own;
                an.KindText = an.Text + " " + an.Extra + " " + productWin + " " + an.Href;
                candidates.Add(an);
            }

            foreach (var group in candidates.GroupBy(c => c.Href.TrimEnd('/')))
            {
                var best = group.OrderByDescending(c => c.Score).ThenByDescending(c => Math.Min(c.Text.Length, 160)).First();
                string title = group.Select(c => TitleOf(c.Text)).Where(t => t.Length > 0 && t.Length <= 220)
                                    .OrderByDescending(t => tokens.Count(tok => ContainsWord(Fold(t), tok)))
                                    .ThenByDescending(t => t.Length).FirstOrDefault() ?? TitleOf(best.Text);
                var hit = new StoreHit { Title = Clean(title), Url = best.Href, Score = best.Score, TitleMatch = group.Any(c => c.InAnchor) };
                hit.Author = group.Select(c => c.Author).FirstOrDefault(a => a.Length > 0) ?? "";
                hit.Context = best.Own;
                hit.Kind = DetectKind(string.Join(" ", group.Select(c => c.KindText)));
                // prețul: în textul de după link (până la următorul produs)
                var nextStart = anchors.Where(x => x.Start > best.End && candidates.Contains(x) && x.Href != best.Href).Select(x => x.Start).DefaultIfEmpty(-1).First();
                string localWin = best.Window;
                if (nextStart > 0)
                {
                    int len = Math.Min(localWin.Length, Math.Max(40, Html.Text(html.Substring(best.End, Math.Min(nextStart - best.End, 8000))).Length));
                    localWin = localWin.Substring(0, len);
                }
                var pm = PriceRx.Match(localWin);
                if (pm.Success) hit.Price = NormalizePrice(pm);
                // cardul produsului: insignele („Epuizat”, „În stoc”) stau adesea înaintea linkului, deasupra imaginii
                var first = group.OrderBy(c => c.Start).First();
                string cardHtml;
                string card = CardText(html, first, candidates, out cardHtml) ?? "";
                var cp = card.Length > 0 ? PriceRx.Match(card) : Match.Empty;
                // „PRP: 21,99 Lei  18,69 Lei”: prețul de vânzare e cel de după prețul recomandat
                if (cp.Success && Regex.IsMatch(card.Substring(Math.Max(0, cp.Index - 12), Math.Min(12, cp.Index)), @"\b(?:PRP|pre[tț] vechi|pre[tț] recomandat|RRP)\s*:?\s*$", RegexOptions.IgnoreCase))
                {
                    var next = cp.NextMatch();
                    if (next.Success) cp = next;
                }
                bool cardOut = OutRx.IsMatch(card) || SoldOutImage.IsMatch(cardHtml ?? "");
                if (cardOut || cp.Success || InRx.IsMatch(card))
                {
                    // cardul spune singur prețul și stocul: îl credem pe el, nu textul de după link
                    // (la un singur rezultat, acela ajunge până în subsolul paginii: „Cărți sub 5 lei”)
                    hit.Price = cp.Success ? NormalizePrice(cp) : "";
                    if (cardOut || group.Any(c => OutRx.IsMatch(c.Text))) hit.InStock = false;
                    else hit.InStock = true;
                }
                else if (OutRx.IsMatch(localWin) || group.Any(c => OutRx.IsMatch(c.Text))) hit.InStock = false;
                else if (InRx.IsMatch(localWin) || hit.Price.Length > 0) hit.InStock = true;
                if (!hits.Any(h => SameUrl(h.Url, hit.Url))) hits.Add(hit);
                else
                {
                    var h = hits.First(x => SameUrl(x.Url, hit.Url));
                    if (h.Price.Length == 0) h.Price = hit.Price;
                    if (!h.InStock.HasValue) h.InStock = hit.InStock;
                }
            }
            return hits;
        }

        // linkuri care doar repetă căutarea sau propun alt termen
        static readonly Regex EchoText = new Regex(@"^(search instead for|did you mean|showing results for|ai vrut sa|cauta in schimb|cautati in schimb|meinten sie|stattdessen suchen|vouliez-vous|rechercher plutot|forse cercavi|quisiste decir|buscar en su lugar)\b");

        static readonly Regex CardOpen = new Regex(@"<(div|li|article|section|tr)\b[^>]*\bclass\s*=\s*[""'][^""']*\b(?:product|produs|item|card)[^""']*[""']", RegexOptions.IgnoreCase);
        // insigna de stoc doar ca imagine: <img src="…/nueste.png">, „sold-out.svg”, alt="Stoc epuizat"
        static readonly Regex SoldOutImage = new Regex(@"<img\b[^>]*\b(?:src|alt|title)\s*=\s*[""'][^""']*(?:sold[-_ ]?out|out[-_ ]?of[-_ ]?stock|epuizat|nueste|nu[-_ ]este[-_ ]in[-_ ]stoc|indisponibil)", RegexOptions.IgnoreCase);

        /// <summary>
        /// Textul cardului de produs în care stă linkul: cel mai larg element cu clasă de tip „product/item/card” care conține
        /// linkul și niciun alt produs. Null dacă pagina nu are carduri recunoscute.
        /// </summary>
        /// <param name="products">linkurile care arată ca rezultate (nu autorul, editura sau „Adaugă în coș” din același card)</param>
        static string CardText(string html, Anchor an, List<Anchor> products, out string cardHtml)
        {
            cardHtml = null;
            int from = Math.Max(0, an.Start - 2500);
            var ms = CardOpen.Matches(html.Substring(from, an.Start - from));
            string best = null;
            for (int k = ms.Count - 1; k >= 0; k--)
            {
                int start = from + ms[k].Index;
                int end = ElementEnd(html, start, ms[k].Groups[1].Value, start + 8000);
                if (end < 0 || end < an.End) continue;   // închis înaintea linkului (de ex. „product-badges”)
                bool other = products.Any(x => x.Start >= start && x.End <= end &&
                                              !string.Equals(x.Href.TrimEnd('/'), an.Href.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                if (other) break;                         // am ajuns la lista de produse
                string visible = StripHidden(html.Substring(start, end - start));
                string t = BlockText(visible, 0, visible.Length);
                if (t.Length > 1500) break;
                best = t;
                cardHtml = visible;
            }
            return best;
        }

        static readonly Regex HiddenOpen = new Regex(@"<(div|span|p|li|section)\b[^>]*(?:\bclass\s*=\s*[""'](?:[^""']*\s)?(?:hidden|d-none|is-hidden|hide)(?:\s[^""']*)?[""']|\bstyle\s*=\s*[""'][^""']*display\s*:\s*none|\shidden(?=[\s>]))[^>]*>", RegexOptions.IgnoreCase);

        /// <summary>Scoate elementele ascunse (class="hidden", display:none): de ex. varianta „Stoc epuizat” a cardului, afișată doar la nevoie.</summary>
        static string StripHidden(string html)
        {
            for (int guard = 0; guard < 50; guard++)
            {
                var m = HiddenOpen.Match(html);
                if (!m.Success) break;
                int end = ElementEnd(html, m.Index, m.Groups[1].Value, html.Length);
                if (end < 0) break;
                int close = html.IndexOf('>', end);
                html = html.Remove(m.Index, (close < 0 ? html.Length : close + 1) - m.Index);
            }
            return html;
        }

        /// <summary>Poziția etichetei de închidere a elementului care începe la start (sau -1).</summary>
        static int ElementEnd(string html, int start, string tag, int limit)
        {
            limit = Math.Min(limit, html.Length);
            var rx = new Regex("<(/?)" + tag + @"\b", RegexOptions.IgnoreCase);
            int depth = 0;
            foreach (Match m in rx.Matches(html.Substring(start, limit - start)))
            {
                if (m.Groups[1].Value.Length == 0) depth++;
                else if (--depth == 0) return start + m.Index;
            }
            return -1;
        }

        static string BlockText(string html, int start, int end)
        {
            if (end <= start) return "";
            return Html.Text(Regex.Replace(html.Substring(start, end - start), @"<(script|style)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase));
        }

        static string NormPath(string path)
        {
            try { return Fold(Uri.UnescapeDataString((path ?? "").Replace('+', ' '))).TrimEnd('/'); }
            catch { return path ?? ""; }
        }

        static int IndexOfTag(string html, string tag, int from)
        {
            while (true)
            {
                int i = html.IndexOf(tag, from, StringComparison.OrdinalIgnoreCase);
                if (i < 0 || i + tag.Length >= html.Length) return -1;
                char c = html[i + tag.Length];
                if (c == ' ' || c == '\n' || c == '\r' || c == '\t') return i;
                from = i + tag.Length;
            }
        }

        static string Clean(string t)
        {
            t = Regex.Replace(t ?? "", @"\s+", " ").Trim();
            return t.Length > 200 ? t.Substring(0, 197) + "…" : t;
        }

        static bool SameUrl(string a, string b) { return string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase); }

        static string RootDomain(string host)
        {
            var p = host.ToLowerInvariant().Split('.');
            if (p.Length <= 2) return host.ToLowerInvariant();
            string last2 = p[p.Length - 2] + "." + p[p.Length - 1];
            // co.uk, com.ro, com.au …
            if (p[p.Length - 2].Length <= 3 && (p[p.Length - 2] == "co" || p[p.Length - 2] == "com" || p[p.Length - 2] == "org"))
                return p[p.Length - 3] + "." + last2;
            return last2;
        }

        static string NormalizePrice(Match m)
        {
            if (m.Groups["n3"].Success) return m.Groups["n3"].Value + "," + m.Groups["d3"].Value + " lei";
            string n = m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["n2"].Value;
            string c = m.Groups["c"].Success ? m.Groups["c"].Value : m.Groups["c2"].Value;
            string cl = c.ToLowerInvariant();
            if (cl == "lei" || cl == "ron") c = "lei";
            return (n.Trim() + " " + c).Trim();
        }

        // ------------------------------------------------------------------ autor, tip (fizic / ebook), filtrul după titlu sau autor
        static readonly Regex AuthorElem = new Regex(@"<(\w+)\b[^>]*\b(?:class|itemprop|id)\s*=\s*[""'][^""']*(?:author|autor|brand|manufacturer|creator|contributor|writer|scriitor|verfasser|auteur|autore)[^""']*[""'][^>]*>([\s\S]{0,400}?)</\1>", RegexOptions.IgnoreCase);
        static readonly Regex AuthorLink = new Regex(@"<a\b[^>]*href\s*=\s*[""'][^""']*(?:/autori?/|/autor-|/authors?/|/author-|/contributors?/|/scriitori?/|/autoren/|/auteurs?/|[?&](?:autor|author|manufacturer_id|brand)=)[^""']*[""'][^>]*>([\s\S]{0,200}?)</a>", RegexOptions.IgnoreCase);
        static readonly Regex AuthorLabel = new Regex(@"(?:^|[\s|•·,;(])(?:autor(?:i|ul)?|author(?:s)?|de|by|von|par|di|por|scris de|written by)\s*:?\s+([A-ZĂÂÎȘŞȚŢÄÖÜÉÈ][\w.\-' ăâîșşțţäöüéèáíóúñ]{2,60}?)(?=\s*(?:$|[|•·;(\n]|\d|lei|ron|€|\$|editura|publisher|isbn|an |pret|preț))", RegexOptions.None);

        /// <summary>Autorul afișat lângă produs: elemente marcate „author”, linkuri spre pagina autorului sau „Autor: …”.</summary>
        static string ExtractAuthor(string blockHtml, string blockText)
        {
            var found = new List<string>();
            foreach (Match m in AuthorElem.Matches(blockHtml))
            {
                string t = Html.Text(m.Groups[2].Value).Trim();
                t = Regex.Replace(t, @"^(autor(i|ul)?|author(s)?|de|by|von|par)\s*:?\s*", "", RegexOptions.IgnoreCase).Trim();
                if (t.Length >= 3 && t.Length <= 80) found.Add(t);
            }
            foreach (Match m in AuthorLink.Matches(blockHtml))
            {
                string t = Html.Text(m.Groups[1].Value).Trim();
                if (t.Length >= 3 && t.Length <= 80) found.Add(t);
            }
            if (found.Count == 0)
            {
                var m = AuthorLabel.Match(blockText ?? "");
                if (m.Success) found.Add(m.Groups[1].Value.Trim());
            }
            return string.Join(", ", found.Distinct().Take(3));
        }

        static readonly Regex EbookRx = new Regex(@"\b(?:e-?books?|epub|kindle|carte electronic[aă]|carte digital[aă]|format (?:electronic|digital)|e-?carte|digitale ausgabe|livre num[ée]rique|libro digitale|libro electr[oó]nico|pdf)\b", RegexOptions.IgnoreCase);
        static readonly Regex AudioRx = new Regex(@"\b(?:audiobook|audio ?book|carte audio|audiocarte|h[öo]rbuch|livre audio|audiolibro|audible)\b", RegexOptions.IgnoreCase);
        static readonly Regex PhysRx = new Regex(@"\b(?:paperback|hardcover|hardback|softcover|bro[sș]at[aă]?|cartonat[aă]?|copert[aă]|taschenbuch|gebunden|broch[ée]|reli[ée]|tapa (?:blanda|dura)|copertina|mass market)\b", RegexOptions.IgnoreCase);

        static string DetectKind(string text)
        {
            bool eb = EbookRx.IsMatch(text ?? ""), ph = PhysRx.IsMatch(text ?? ""), au = AudioRx.IsMatch(text ?? "");
            if (eb && ph) return "fizic+ebook";
            if (eb) return "ebook";
            if (au && !ph) return "audio";
            if (ph) return "fizic";
            return "";
        }

        /// <summary>Tipul implicit: magazinele de e-book vând e-book, anticariatele și librăriile vând cărți tipărite.</summary>
        static string DefaultKind(Store store, StoreHit h)
        {
            string n = Fold(store.Name + " " + store.Domain);
            if (n.Contains("kobo") || n.Contains("e-book") || n.Contains("ebook")) return "ebook";
            return "fizic";
        }

        static readonly HashSet<string> TitleWords = new HashSet<string> { "si", "sau", "despre", "pentru", "istoria", "opere", "the", "of", "and", "on", "in", "la", "de", "din", "cu", "und", "der", "die", "das", "et", "le", "la", "les", "il", "vol", "volumul", "editia", "carte" };

        /// <summary>Părțile unui titlu de forma „Titlu - Autor” / „AUTOR - TITLU” / „Titlu de Autor”.</summary>
        static string[] Sides(string title)
        {
            var m = Regex.Match(title ?? "", @"^(.+?)\s+(?:[-–—/|]|de|by|von|par)\s+(.+)$");
            return m.Success ? new[] { m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim() } : null;
        }

        /// <summary>Arată ca un nume de persoană: puține cuvinte, cu majusculă, fără cuvinte de titlu.</summary>
        static bool NameLike(string s)
        {
            var words = Regex.Split(s ?? "", @"[\s,]+").Where(w => w.Length > 0).ToList();
            if (words.Count == 0 || words.Count > 5) return false;
            foreach (var w in words)
            {
                if (TitleWords.Contains(Fold(w))) return false;
                if (!char.IsUpper(w[0]) && !char.IsDigit(w[0])) return false;
            }
            return true;
        }

        static bool HasAll(string text, List<string> tokens)
        {
            if (tokens.Count == 0) return true;
            string f = Fold(text);
            int n = tokens.Count(t => ContainsWord(f, t));
            return tokens.Count >= 4 ? n >= Math.Ceiling(tokens.Count * 0.8) : n == tokens.Count;
        }

        /// <summary>
        /// Ca HasAll, dar pentru titlu: cel mult un cuvânt (sau jumătate, la titluri lungi) poate fi doar asemănător
        /// („copilăria” pentru „copilărie”); altfel „Cartea amintirilor — din copilăria…” ar trece drept „Amintiri din copilărie”.
        /// </summary>
        static bool HasTitle(string text, List<string> tokens)
        {
            if (!HasAll(text, tokens)) return false;
            string f = Fold(text);
            int fuzzy = tokens.Count(t => !ExactWord(f, t, false) && SimilarWord(f, t, false));
            return fuzzy <= (tokens.Count <= 2 ? 1 : tokens.Count / 2);
        }

        /// <summary>Partea din titlu care e chiar titlul (fără autorul scris în el, când se poate deosebi).</summary>
        static string TitlePart(StoreHit h)
        {
            string t = Regex.Replace(h.Title ?? "", @"\s+—\s+.*$", "");   // JSON-LD: „Titlu — Autor”
            var sides = Sides(t);
            if (sides == null) return t;
            bool l = NameLike(sides[0]), r = NameLike(sides[1]);
            string authorF = Fold(h.Author);
            if (l && r && authorF.Length > 0)
            {
                if (authorF.Contains(Fold(sides[0])) || Fold(sides[0]).Contains(authorF)) return sides[1];
                if (authorF.Contains(Fold(sides[1])) || Fold(sides[1]).Contains(authorF)) return sides[0];
                return t;
            }
            if (l && !r) return sides[1];
            if (r && !l) return sides[0];
            return t;
        }

        /// <summary>Filtrul „doar titlu” / „doar autor” / „titlu și autor”: păstrează doar produsele care se potrivesc cu adevărat.</summary>
        static List<StoreHit> ApplyMode(List<StoreHit> hits, StoreQuery q)
        {
            if (q.Mode == StoreQuery.Anywhere) return hits;
            var tt = Tokens(q.Title);
            var at = Tokens(q.Author);
            // unele magazine (Librăria Eminescu) nu afișează deloc autorii în listă: atunci autorul nu poate fi verificat
            bool noAuthors = at.Count > 0 && hits.Count > 0 && hits.All(x => x.Author.Length == 0);
            return hits.Where(h =>
            {
                string titlePart = TitlePart(h);
                bool authorOk;
                if (at.Count == 0) authorOk = true;
                else if (HasAll(h.Author, at)) authorOk = true;
                else
                {
                    var sides = Sides(Regex.Replace(h.Title ?? "", @"\s+—\s+", " - "));
                    bool inNameSide = sides != null && sides.Any(sd => NameLike(sd) && HasAll(sd, at) && Fold(sd) != Fold(titlePart));
                    bool inTitle = HasAll(h.Title, at);
                    authorOk = inNameSide || (h.Author.Length == 0 && !inTitle && HasAll(h.Context, at));
                }
                if (q.Mode == StoreQuery.AuthorOnly) return authorOk;
                bool titleOk = HasTitle(titlePart, tt);
                if (q.Mode == StoreQuery.TitleOnly) return titleOk;
                if (titleOk && !authorOk && !HasAll(h.Title + " " + h.Context, at) && noAuthors &&
                    Fold(titlePart).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length <= tt.Count + 4)
                {
                    if (h.Detail.IndexOf("autorul", StringComparison.Ordinal) < 0)
                        h.Detail = (h.Detail.Length > 0 ? h.Detail + "; " : "") + "magazinul nu afișează autorul; verifică pe pagina cărții";
                    return true;
                }
                return titleOk && (authorOk || HasAll(h.Title + " " + h.Context, at));
            }).ToList();
        }

        // ------------------------------------------------------------------ JSON-LD (schema.org Product / Book)
        static List<StoreHit> ParseJsonLd(string html, string baseUrl, List<string> tokens)
        {
            var hits = new List<StoreHit>();
            foreach (Match m in Regex.Matches(html, @"<script[^>]+application/ld\+json[^>]*>([\s\S]*?)</script>", RegexOptions.IgnoreCase))
            {
                object root;
                try { root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(m.Groups[1].Value.Trim()); }
                catch { continue; }
                Walk(root, baseUrl, tokens, hits, 0);
            }
            return hits;
        }

        static string S(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return "";
            var dd = v as Dictionary<string, object>;
            if (dd != null) return S(dd, "name");
            var arr = v as object[];
            if (arr != null) return string.Join(", ", arr.Select(x => x is Dictionary<string, object> ? S((Dictionary<string, object>)x, "name") : Convert.ToString(x, CultureInfo.InvariantCulture)));
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        static void Walk(object node, string baseUrl, List<string> tokens, List<StoreHit> hits, int depth)
        {
            if (node == null || depth > 8) return;
            var arr = node as object[];
            if (arr != null) { foreach (var x in arr) Walk(x, baseUrl, tokens, hits, depth + 1); return; }
            var d = node as Dictionary<string, object>;
            if (d == null) return;
            string type = S(d, "@type");
            if (Regex.IsMatch(type, @"\b(Product|Book|IndividualProduct)\b") && S(d, "name").Length > 0)
            {
                string name = Html.Text(S(d, "name"));
                string author = S(d, "author") + " " + S(d, "brand");
                double score = MatchScore(tokens, Fold(name + " " + author + " " + S(d, "isbn") + " " + S(d, "gtin13")));
                if (score >= (tokens.Count <= 2 ? 0.99 : 0.66))
                {
                    var hit = new StoreHit { Title = Clean(name + (author.Trim().Length > 0 ? " — " + author.Trim() : "")), Score = score + 0.3, Author = S(d, "author").Trim() };
                    string fmt = S(d, "bookFormat");
                    hit.Kind = fmt.Contains("EBook") ? "ebook" : fmt.Contains("Audiobook") ? "audio" : fmt.Contains("Paperback") || fmt.Contains("Hardcover") ? "fizic" : DetectKind(name);
                    hit.Url = Html.Resolve(baseUrl, S(d, "url")) ?? "";
                    object offers;
                    if (d.TryGetValue("offers", out offers))
                    {
                        var od = offers as Dictionary<string, object> ?? (offers is object[] && ((object[])offers).Length > 0 ? ((object[])offers)[0] as Dictionary<string, object> : null);
                        if (od != null)
                        {
                            string price = S(od, "price");
                            if (price.Length == 0) price = S(od, "lowPrice");
                            if (price.Length > 0) hit.Price = price + " " + S(od, "priceCurrency").Replace("RON", "lei");
                            string av = S(od, "availability");
                            if (av.Contains("OutOfStock") || av.Contains("SoldOut") || av.Contains("Discontinued")) hit.InStock = false;
                            else if (av.Contains("InStock") || av.Contains("LimitedAvailability") || av.Contains("PreOrder")) hit.InStock = true;
                            if (hit.Url.Length == 0) hit.Url = Html.Resolve(baseUrl, S(od, "url")) ?? "";
                        }
                    }
                    if (hit.Url.Length > 0 && !hits.Any(h => SameUrl(h.Url, hit.Url))) hits.Add(hit);
                }
            }
            foreach (var kv in d)
                if (kv.Value is object[] || kv.Value is Dictionary<string, object>) Walk(kv.Value, baseUrl, tokens, hits, depth + 1);
        }

        // ------------------------------------------------------------------ API-uri
        static object JsonRoot(string body) { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(body); }

        static IEnumerable<Dictionary<string, object>> Items(object node, params string[] path)
        {
            foreach (var p in path)
            {
                var d = node as Dictionary<string, object>;
                if (d == null || !d.TryGetValue(p, out node)) return new Dictionary<string, object>[0];
            }
            var arr = node as object[];
            return arr == null ? new Dictionary<string, object>[0] : arr.OfType<Dictionary<string, object>>();
        }

        static List<StoreHit> ParseShopify(string body, string site, List<string> tokens)
        {
            var hits = new List<StoreHit>();
            foreach (var p in Items(JsonRoot(body), "resources", "results", "products"))
            {
                string title = S(p, "title");
                double score = MatchScore(tokens, Fold(title + " " + S(p, "vendor") + " " + Html.Text(S(p, "body"))));
                if (score < 0.66) continue;
                var h = new StoreHit { Title = Clean(title), Url = Html.Resolve(site, S(p, "url").Split('?')[0]) ?? site, Score = score, Author = S(p, "vendor") };
                string price = S(p, "price");
                if (price.Length > 0) h.Price = price + " lei";
                string av = S(p, "available");
                if (av.Length > 0) h.InStock = av.Equals("true", StringComparison.OrdinalIgnoreCase);
                hits.Add(h);
            }
            return hits;
        }

        static List<StoreHit> ParseOpenLibrary(string body, List<string> tokens)
        {
            var hits = new List<StoreHit>();
            foreach (var doc in Items(JsonRoot(body), "docs"))
            {
                string title = S(doc, "title"), authors = S(doc, "author_name");
                double score = MatchScore(tokens, Fold(title + " " + authors));
                if (score < 0.66) continue;
                string access = S(doc, "ebook_access");
                var h = new StoreHit
                {
                    Title = Clean(title + (authors.Length > 0 ? " — " + authors : "") + (S(doc, "first_publish_year").Length > 0 ? " (" + S(doc, "first_publish_year") + ")" : "")),
                    Url = "https://openlibrary.org" + S(doc, "key"), Score = score,
                    InStock = access == "public" || access == "borrowable",
                    Price = access == "public" ? "gratuit" : access == "borrowable" ? "împrumut" : "",
                    Detail = access == "public" ? "carte electronică liberă" : access == "borrowable" ? "se poate împrumuta online" : "doar fișa cărții"
                };
                hits.Add(h);
            }
            return hits;
        }

        static List<StoreHit> ParseArchive(string body, List<string> tokens)
        {
            var hits = new List<StoreHit>();
            foreach (var doc in Items(JsonRoot(body), "response", "docs"))
            {
                string title = S(doc, "title"), creator = S(doc, "creator");
                double score = MatchScore(tokens, Fold(title + " " + creator));
                if (score < 0.66) continue;
                hits.Add(new StoreHit
                {
                    Title = Clean(title + (creator.Length > 0 ? " — " + creator : "") + (S(doc, "year").Length > 0 ? " (" + S(doc, "year") + ")" : "")),
                    Url = "https://archive.org/details/" + S(doc, "identifier"), Score = score, InStock = true, Price = "online",
                    Detail = "citire / împrumut / descărcare, după drepturi"
                });
            }
            return hits;
        }

        static List<StoreHit> ParseGutendex(string body, List<string> tokens)
        {
            var hits = new List<StoreHit>();
            foreach (var doc in Items(JsonRoot(body), "results"))
            {
                string title = S(doc, "title"), authors = S(doc, "authors");
                double score = MatchScore(tokens, Fold(title + " " + authors));
                if (score < 0.66) continue;
                hits.Add(new StoreHit
                {
                    Title = Clean(title + (authors.Length > 0 ? " — " + authors : "")), Url = "https://www.gutenberg.org/ebooks/" + S(doc, "id"),
                    Score = score, InStock = true, Price = "gratuit", Detail = "domeniu public"
                });
            }
            return hits;
        }
    }

    /// <summary>
    /// Bunele maniere față de magazine (ca aplicația să nu pară un robot și să nu fie blocată):
    /// ține minte, pe domeniu, dacă site-ul trebuie citit direct în browserul intern (o singură cerere data viitoare),
    /// dacă a cerut verificare anti-bot (pauză 12–24 h) sau nu a răspuns (pauză 30 min). Se păstrează între porniri.
    /// </summary>
    public static class StoreEtiquette
    {
        sealed class Info { public bool Render; public DateTime BlockedUntil; public DateTime DownUntil; }

        static readonly Dictionary<string, Info> map = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
        static bool loaded;
        static string FilePath { get { return Path.Combine(AppSettings.Dir, "stores-etiquette.tsv"); } }

        static Info Get(string domain, bool create)
        {
            lock (map)
            {
                Load();
                Info i;
                if (!map.TryGetValue(domain ?? "", out i) && create) { i = new Info(); map[domain ?? ""] = i; }
                return i;
            }
        }

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var p = line.TrimStart('\uFEFF').Split('\t');
                    if (p.Length < 4 || p[0].Length == 0) continue;
                    long b, d;
                    long.TryParse(p[2], out b);
                    long.TryParse(p[3], out d);
                    map[p[0]] = new Info
                    {
                        Render = p[1] == "1",
                        BlockedUntil = b > 0 ? new DateTime(b, DateTimeKind.Utc) : DateTime.MinValue,
                        DownUntil = d > 0 ? new DateTime(d, DateTimeKind.Utc) : DateTime.MinValue
                    };
                }
            }
            catch { }
        }

        static void Save()
        {
            lock (map)
            {
                try
                {
                    Directory.CreateDirectory(AppSettings.Dir);
                    File.WriteAllLines(FilePath, map.Select(kv => kv.Key + "\t" + (kv.Value.Render ? "1" : "0") + "\t" + kv.Value.BlockedUntil.Ticks + "\t" + kv.Value.DownUntil.Ticks), new UTF8Encoding(false));
                }
                catch { }
            }
        }

        public static bool PrefersRender(string domain) { var i = Get(domain, false); return i != null && i.Render; }
        public static void NoteRender(string domain) { var i = Get(domain, true); if (!i.Render) { i.Render = true; Save(); } }
        public static void NoteBlocked(string domain, int hours) { var i = Get(domain, true); i.BlockedUntil = DateTime.UtcNow.AddHours(hours); Save(); }
        public static void NoteDown(string domain) { var i = Get(domain, true); i.DownUntil = DateTime.UtcNow.AddMinutes(30); Save(); }
        public static bool IsBlocked(string domain) { var i = Get(domain, false); return i != null && i.BlockedUntil > DateTime.UtcNow; }
        public static void ForgetTemplate(string domain, Action<string> forget) { if (forget != null) forget(domain); }

        /// <summary>Motivul pentru care nu trimitem acum nicio cerere către site (null = putem verifica).</summary>
        public static string PauseReason(string domain)
        {
            var i = Get(domain, false);
            if (i == null) return null;
            var now = DateTime.UtcNow;
            if (i.BlockedUntil > now)
                return "a cerut recent verificarea „nu sunt robot”: fără cereri automate până la " + i.BlockedUntil.ToLocalTime().ToString("dd.MM HH:mm") + "; deschide în browser";
            if (i.DownUntil > now)
                return "nu a răspuns recent: următoarea verificare după " + i.DownUntil.ToLocalTime().ToString("HH:mm") + "; poți deschide site-ul în browser";
            return null;
        }

        /// <summary>Șterge pauzele (butonul „Reîncarcă” cu Shift, sau din Setări).</summary>
        public static void ClearPauses()
        {
            lock (map) { Load(); foreach (var i in map.Values) { i.BlockedUntil = DateTime.MinValue; i.DownUntil = DateTime.MinValue; } }
            Save();
        }
    }
}
