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
                return Hits.OrderByDescending(h => h.InStock == false ? 0 : 1).ThenByDescending(h => h.Score)
                           .ThenBy(h => h.Price.Length == 0 ? 1 : 0).FirstOrDefault();
            }
        }

        public bool Available { get { return Status == StoreStatus.Found && Hits.Any(h => h.InStock != false); } }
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
        public const string Digital = "Biblioteci digitale";
        public static readonly string[] Categories = { AntRo, LibRo, EdRo, NewWorld, UsedWorld, Digital };

        const int CatalogVersion = 1;
        public static string FilePath { get { return Path.Combine(AppSettings.Dir, "stores.txt"); } }

        static readonly string[] Defaults =
        {
            // ---- anticariate și second-hand, România
            AntRo + "|PrintreCarti|https://www.printrecarti.ro/?cauta={q}|",
            AntRo + "|Târgul Cărții|https://www.targulcartii.ro/cauta/{q-}|",
            AntRo + "|Anticariat Unu|https://www.anticariat-unu.ro/cautare?keyword={q}|",
            AntRo + "|Anticariat Logos (Iași)|https://anticariatlogos.ro/index.php?controller=search&s={q}|",
            AntRo + "|Anticariat Arhaic|https://anticariatarhaic.ro/?s={q}&post_type=product|",
            AntRo + "|Anticariatonline.ro|https://www.anticariatonline.ro/cautare/{q}|",
            AntRo + "|Anticariat Ursu (Iași)|https://anticariat-ursu.ro/index.php?route=product/search&search={q}|",
            AntRo + "|Anticariat.org|https://www.anticariat.org/advanced_search_result.php?keywords={q}|",
            AntRo + "|Cărți Online (anticariat)|https://www.carti-online.ro/?s={q}&post_type=product|",
            AntRo + "|Anticariat Albert|https://anticariatalbert.com/search/suggest.json?q={q}&resources%5Btype%5D=product&resources%5Blimit%5D=10|shopify",
            AntRo + "|Anticariat Doamnei|https://www.anticariat-doamnei.com/|",
            AntRo + "|Cartea de citit|https://www.carteadecitit.ro/?s={q}&post_type=product|",
            AntRo + "|Cumpăr și vând cărți|https://cumparvandcarti.ro/?s={q}&post_type=product|",
            AntRo + "|LibrăriaOnline.ro|https://www.librariaonline.ro/advanced_search_result.html?keywords={q}|",
            AntRo + "|Librarie.net|https://www.librarie.net/cautare-rezultate.php?t={q}|",
            AntRo + "|OLX — cărți|https://www.olx.ro/oferte/q-{q-}/|",
            AntRo + "|Okazii|https://www.okazii.ro/cautare/{q+}.html|",
            // ---- librării, România
            LibRo + "|Libris|https://www.libris.ro/search?q={q}|",
            LibRo + "|Cărturești|https://carturesti.ro/product/search/{q}|",
            LibRo + "|Elefant|https://www.elefant.ro/search?SearchTerm={q}|",
            LibRo + "|eMAG (cărți)|https://www.emag.ro/search/{q}|",
            LibRo + "|Librex|https://www.librex.ro/search/{q}/|",
            LibRo + "|Bookzone|https://bookzone.ro/cautare?term={q}|",
            LibRo + "|Books Express (carte străină)|https://www.books-express.ro/search?q={q}|",
            LibRo + "|Okian (carte străină)|https://okian.ro/catalogsearch/result/?q={q}|",
            LibRo + "|Libristo|https://www.libristo.ro/ro/cautare?t={q}|",
            LibRo + "|Cartepedia|https://www.cartepedia.ro/cautare?q={q}|",
            LibRo + "|Librăria Delfin|https://www.librariadelfin.ro/cauta?q={q}|",
            LibRo + "|Librăria Sophia|https://www.librariasophia.ro/?filters.q={q}|",
            LibRo + "|BookNation|https://www.booknation.ro/cauta?q={q}|",
            LibRo + "|CLB|https://www.clb.ro/cauta/{q}|",
            LibRo + "|Diverta|https://diverta.ro/?q={q}&dispatch=search.results&match=all&pname=Y&pkeywords=Y&search_performed=Y|",
            LibRo + "|Librăria Eminescu|https://www.librariaeminescu.ro/?s={q}&post_type=product|",
            LibRo + "|Bookhub|https://www.bookhub.ro/?s={q}&post_type=product|",
            LibRo + "|Librăriile Humanitas|https://www.libhumanitas.ro/cautare?q={q}|",
            LibRo + "|Paideia|https://www.paideia.ro/en/search?search_query={q}&controller=search|",
            LibRo + "|Cartier (Chișinău)|https://www.cartier.md/?s={q}&post_type=product|",
            // ---- edituri, România
            EdRo + "|Humanitas|https://humanitas.ro/search/{q}|",
            EdRo + "|Polirom|https://polirom.ro/cautare?q={q}|",
            EdRo + "|Nemira|https://nemira.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Litera|https://www.litera.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Editura Trei|https://www.edituratrei.ro/cautare?q={q}|",
            EdRo + "|RAO|https://www.raobooks.com/?s={q}|",
            EdRo + "|Corint|https://www.corint.ro/?s={q}&post_type=product|",
            EdRo + "|Curtea Veche|https://www.curteaveche.ro/?s={q}&post_type=product|",
            EdRo + "|Paralela 45|https://www.edituraparalela45.ro/catalogsearch/result/?q={q}|",
            EdRo + "|ALL|https://www.all.ro/catalogsearch/result/?q={q}|",
            EdRo + "|Vremea|https://www.vremea.ro/?s={q}&post_type=product|",
            EdRo + "|Cartea Românească|https://www.cartearomaneasca.ro/|",
            EdRo + "|Grupul Editorial Art|https://www.editura-art.ro/|",
            // ---- carte nouă, străinătate
            NewWorld + "|Amazon.com|https://www.amazon.com/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.de|https://www.amazon.de/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.co.uk|https://www.amazon.co.uk/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.fr|https://www.amazon.fr/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.it|https://www.amazon.it/s?k={q+}&i=stripbooks|",
            NewWorld + "|Amazon.es|https://www.amazon.es/s?k={q+}&i=stripbooks|",
            NewWorld + "|Barnes & Noble|https://www.barnesandnoble.com/s/{q+}|",
            NewWorld + "|Waterstones|https://www.waterstones.com/books/search/term/{q+}|",
            NewWorld + "|Blackwell's|https://blackwells.co.uk/bookshop/search/?keyword={q}|",
            NewWorld + "|Foyles|https://www.foyles.co.uk/search?term={q}|",
            NewWorld + "|Bookshop.org|https://bookshop.org/search?keywords={q}|",
            NewWorld + "|Hugendubel|https://www.hugendubel.de/de/search?q={q}|",
            NewWorld + "|Thalia|https://www.thalia.de/suche?sq={q}|",
            NewWorld + "|Fnac|https://www.fnac.com/SearchResult/ResultList.aspx?Search={q}|",
            NewWorld + "|Decitre|https://www.decitre.fr/rechercher/result?q={q}|",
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
            UsedWorld + "|Maremagnum|https://www.maremagnum.com/it/search/?q={q}|",
            UsedWorld + "|BookFinder (comparator)|https://www.bookfinder.com/search/?keywords={q}&mode=basic&st=sr&ac=qr|browser",
            UsedWorld + "|viaLibri (meta-căutare)|https://www.vialibri.net/searches?all_text={q}|browser",
            // ---- biblioteci digitale
            Digital + "|Open Library|https://openlibrary.org/search.json?q={q}&limit=12&fields=key,title,author_name,first_publish_year,ebook_access,has_fulltext|openlibrary",
            Digital + "|Internet Archive|https://archive.org/advancedsearch.php?q={q}+AND+mediatype%3Atexts&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator&fl%5B%5D=year&rows=12&output=json|archive",
            Digital + "|Project Gutenberg|https://gutendex.com/books?search={q}|gutendex",
            Digital + "|Google Books|https://www.google.com/search?tbm=bks&q={q}|browser",
            Digital + "|WorldCat (biblioteci)|https://search.worldcat.org/search?q={q}|browser",
            Digital + "|Google: „anticariat”|https://www.google.com/search?q=%22{q}%22+anticariat|browser",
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
                var s = new Store { Category = p[0], Name = p[1], SearchUrl = url };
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
            return s.Category + " | " + s.Name + " | " + s.SearchUrl + " | " + opts;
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
                        else { old.SearchUrl = d.SearchUrl; old.Kind = d.Kind; old.Category = d.Category; }
                    }
                    Write(list);
                }
                return list.Count > 0 ? list : defaults;
            }
            catch { return defaults; }
        }

        public static void Write(List<Store> list)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Dir);
                var sb = new StringBuilder();
                sb.AppendLine("# catalog-version: " + CatalogVersion);
                sb.AppendLine("# Magazinele în care Book Downloader verifică disponibilitatea unei cărți.");
                sb.AppendLine("# O linie pe magazin:  Categorie | Nume | URL de căutare | opțiuni");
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

        /// <summary>Caută cuvântul ca întreg (cu sufixe scurte); noEcho = ignoră aparițiile care sunt doar ecoul căutării.</summary>
        static bool ContainsWord(string folded, string token, bool noEcho)
        {
            int i = 0;
            while ((i = folded.IndexOf(token, i, StringComparison.Ordinal)) >= 0)
            {
                bool startOk = i == 0 || !char.IsLetterOrDigit(folded[i - 1]);
                // permitem sufixe scurte (eminescu → eminescu's, herbert → herberts, carte → cartea)
                int end = i + token.Length;
                int extra = 0;
                while (end + extra < folded.Length && char.IsLetter(folded[end + extra])) extra++;
                if (startOk && extra <= 2)
                {
                    if (!noEcho) return true;
                    int from = Math.Max(0, i - 40);
                    if (!EchoBefore.IsMatch(folded.Substring(from, i - from))) return true;
                }
                i = end;
            }
            return false;
        }

        // ------------------------------------------------------------------ căutare
        public static async Task SearchAll(string query, IList<Store> stores, Action<StoreResult> onResult, CancellationToken ct)
        {
            LoadDiscovered();
            var gate = new SemaphoreSlim(12);
            var tasks = stores.Select(async s =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                StoreResult r;
                try { r = await SearchOne(s, query, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; r = new StoreResult { Store = s, Status = StoreStatus.Error, Message = "timp expirat" }; }
                catch (Exception ex) { r = new StoreResult { Store = s, Status = StoreStatus.Error, Message = Http.Inner(ex).Message }; }
                finally { gate.Release(); }
                onResult(r);
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        public static async Task<StoreResult> SearchOne(Store store, string query, CancellationToken ct)
        {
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
            var eff = new Store { Category = store.Category, Name = store.Name, SearchUrl = template, Kind = store.Kind };
            res.SearchUrl = eff.Build(query);
            if (store.Kind == "shopify") res.SearchUrl = "https://" + store.Domain + "/search?q=" + Uri.EscapeDataString(query) + "&type=product";
            if (store.Kind == "openlibrary") res.SearchUrl = "https://openlibrary.org/search?q=" + Uri.EscapeDataString(query);
            if (store.Kind == "archive") res.SearchUrl = "https://archive.org/search?query=" + Uri.EscapeDataString(query);
            if (store.Kind == "gutendex") res.SearchUrl = "https://www.gutenberg.org/ebooks/search/?query=" + Uri.EscapeDataString(query);

            if (store.Kind == "browser")
            {
                res.Status = StoreStatus.BrowserOnly;
                res.Message = "se verifică doar în browser";
                res.Ms = sw.ElapsedMilliseconds;
                return res;
            }

            string fetchUrl = eff.Build(query);
            var r = await Http.GetText(fetchUrl, ct, Timeout).ConfigureAwait(false);
            if (r.Status == 404 && r.Body != null && r.Body.Length < 600 && store.HasTemplate)
            {
                // un „Not Found” de câțiva octeți la o adresă de căutare validă = filtru anti-bot (ex. Akamai)
                res.Ms = sw.ElapsedMilliseconds;
                res.Status = StoreStatus.Blocked;
                res.Message = "site-ul refuză cererile automate; deschide în browser";
                return res;
            }
            if (r.Status == 404 && store.HasTemplate)
            {
                // adresa de căutare s-a schimbat: încercăm formularul de pe prima pagină
                string t2 = await Discover("https://" + store.Domain + "/", ct).ConfigureAwait(false);
                if (t2 != null && t2 != template)
                {
                    Remember(store.Domain, t2);
                    eff.SearchUrl = t2;
                    res.SearchUrl = fetchUrl = eff.Build(query);
                    r = await Http.GetText(fetchUrl, ct, Timeout).ConfigureAwait(false);
                }
            }
            res.Ms = sw.ElapsedMilliseconds;
            if (r.Error != null) { res.Status = StoreStatus.Error; res.Message = r.Error; return res; }
            if (Http.IsChallenge(r) || r.Status == 403 || r.Status == 429 || r.Status == 202 || r.Status == 503)
            {
                res.Status = StoreStatus.Blocked;
                res.Message = r.Status == 429 ? "prea multe cereri (429); deschide în browser" : "protejat de verificare anti-bot; deschide în browser";
                return res;
            }
            if (!r.Ok) { res.Status = StoreStatus.Error; res.Message = "HTTP " + r.Status; return res; }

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

            // pagina spune explicit că nu a găsit nimic: rămân doar produsele cu termenul în titlu
            // (unele site-uri propun totuși cărți asemănătoare), nu cele potrivite doar după textul din jur
            if (res.Hits.Count > 0 && store.Kind.Length == 0 && NoResults(r.Body)) res.Hits = res.Hits.Where(h => h.TitleMatch).ToList();
            res.Hits = res.Hits.OrderByDescending(h => h.Score).Take(15).ToList();
            if (res.Hits.Count > 0)
            {
                res.Status = StoreStatus.Found;
                int inStock = res.Hits.Count(h => h.InStock == true), outStock = res.Hits.Count(h => h.InStock == false);
                res.Message = res.Hits.Count + (res.Hits.Count == 1 ? " potrivire" : " potriviri") +
                              (inStock > 0 ? ", " + inStock + " în stoc" : "") + (outStock > 0 ? ", " + outStock + " epuizate" : "");
            }
            else if (store.Kind.Length > 0 || NoResults(r.Body))
            {
                res.Status = StoreStatus.NotFound;
                res.Message = "nu are cartea";
            }
            else if (LooksDynamic(r.Body) || PriceCount(r.Body) < 3 || !MentionsQuery(r.Body, tokens))
            {
                // (o pagină de rezultate randată pe server repetă de obicei termenii căutați; dacă nu apar deloc,
                //  rezultatele sunt aduse ulterior prin JavaScript și „nu are” ar fi o concluzie greșită)
                // nicio carte afișată în pagină (nici altele): rezultatele vin probabil din JavaScript
                res.Status = StoreStatus.Unverifiable;
                res.Message = "rezultatele se încarcă prin JavaScript; verifică în browser";
            }
            else
            {
                res.Status = StoreStatus.NotFound;
                res.Message = "nicio potrivire în pagina de rezultate";
            }
            return res;
        }

        static readonly string[] NoResultPhrases =
        {
            // fără „0 produse” / „niciun produs” / „no products”: apar și în coșul de cumpărături gol
            "nu am gasit", "nu a fost gasit", "nu au fost gasite", "nu s-au gasit", "nu s-a gasit", "niciun rezultat", "nici un rezultat",
            "am gasit 0 rezultate", "nu exista produse", "nu exista rezultate", "nu exista carti", "nu exista nicio carte", "cautarea nu a returnat",
            "nu corespunde niciun", "nu a returnat niciun", "0 rezultate pentru", "your search returned no", "no products were found",
            "nu am putut gasi", "no results", "nothing found", "did not match any", "no matches", "we couldn't find",
            "we could not find", "keine ergebnisse", "keine treffer", "nichts gefunden", "aucun resultat", "aucun produit", "nessun risultato",
            "sin resultados", "no se han encontrado", "geen resultaten", "nothing matches"
        };

        static string VisibleText(string html)
        {
            string t = Regex.Replace(html, @"<(script|style|noscript|svg)\b[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
            return Fold(Html.Text(t));
        }

        static bool NoResults(string html)
        {
            string t = VisibleText(html);
            return NoResultPhrases.Any(p => t.Contains(p));
        }

        static bool MentionsQuery(string html, List<string> tokens)
        {
            if (tokens.Count == 0) return true;
            string folded = Fold(html);
            return tokens.Any(t => folded.Contains(t));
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
            if (!r.Ok || Http.IsChallenge(r)) return null;
            string page = r.FinalUrl ?? siteUrl;
            string best = null;
            int bestScore = -1;
            foreach (Match fm in FormRx.Matches(r.Body))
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
            // (și „10.<span>00</span> Lei” → „10. 00 Lei”)
            @"(?:(?<n3>\d{1,3}(?:\.\d{3})*)[.,]?\s(?<d3>\d{2})\s?(?<c3>lei|ron)(?![a-z]))" +
            @"|(?:(?<c>€|£|\$|US\$|EUR|USD|GBP|RON|CHF)\s?(?<n>\d{1,3}(?:[.,\s]\d{3})*(?:[.,]\d{2})|\d+(?:[.,]\d{2})?))" +
            @"|(?:(?<n2>\d{1,3}(?:[.\s]\d{3})*(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)\s?(?<c2>lei|ron|€|eur|£|\$|usd|gbp|chf|zł|kč)(?![a-z]))",
            RegexOptions.IgnoreCase);
        static readonly Regex OutRx = new Regex(@"stoc epuizat|epuizat|lips[aă] (din )?stoc|indisponibil|nu (mai )?este (in|în) stoc|nu e in stoc|nu (mai )?este disponibil|nu mai avem|\bv[aâ]ndut[aă]?\b|" +
                                                @"\bsto[ck]\s*:?\s*0(?![\d.,])|\b0\s*(?:buc\b|bucăți|bucati|exemplare|ex\.)|cantitate\s*(?:disponibil[aă]\s*)?:?\s*0(?![\d.,])|\b0 (?:in|în|on) (?:stoc|stock)|" +
                                                @"out of stock|sold out|currently unavailable|nicht (mehr )?verfügbar|ausverkauft|vergriffen|indisponible|épuisé|esaurito|non disponibile|agotado|no disponible",
                                                RegexOptions.IgnoreCase);
        // „disponibil” doar ca întreg („Disponibilitate” din filtrele paginii nu înseamnă că produsul e în stoc)
        static readonly Regex InRx = new Regex(@"\b(?:in stoc|în stoc|stoc limitat|stoc furnizor|disponibil[aă]?|livrare in|livrare în|in stock|add to cart|adauga in cos|adaugă în coș|adauga in co|auf lager|sofort lieferbar|en stock|disponibile|disponible)\b", RegexOptions.IgnoreCase);

        class Anchor { public int Start, End; public string Href, Text, Extra = "", Before = ""; public double Score; public string Window; public bool InAnchor; }

        // texte de interfață care apar lipite de titluri: insigne, butoane
        static readonly Regex Badge = new Regex(@"^(?:-?\d{1,2}\s?%|sponsored ad\s?–|sponsored|sponsorizat|vezi detalii|detalii|nou|new|reducere|xmas deals|black friday|lips[aă] stoc|stoc epuizat|epuizat|top|bestseller|promo(?:tie)?|ofert[aă])(?=\s|$)\s*", RegexOptions.IgnoreCase);

        static string TitleOf(string t)
        {
            t = Regex.Replace(t ?? "", @"\s+", " ").Trim();
            string prev;
            do { prev = t; t = Badge.Replace(t, "").Trim(); } while (t != prev && t.Length > 0);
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
                an.InAnchor = hasInAnchor > 0;
                an.Window = after;
                candidates.Add(an);
            }

            foreach (var group in candidates.GroupBy(c => c.Href.TrimEnd('/')))
            {
                var best = group.OrderByDescending(c => c.Score).ThenByDescending(c => Math.Min(c.Text.Length, 160)).First();
                string title = group.Select(c => TitleOf(c.Text)).Where(t => t.Length > 0 && t.Length <= 220)
                                    .OrderByDescending(t => tokens.Count(tok => ContainsWord(Fold(t), tok)))
                                    .ThenByDescending(t => t.Length).FirstOrDefault() ?? TitleOf(best.Text);
                var hit = new StoreHit { Title = Clean(title), Url = best.Href, Score = best.Score, TitleMatch = group.Any(c => c.InAnchor) };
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
                if (OutRx.IsMatch(localWin) || group.Any(c => OutRx.IsMatch(c.Text))) hit.InStock = false;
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
                    var hit = new StoreHit { Title = Clean(name + (author.Trim().Length > 0 ? " — " + author.Trim() : "")), Score = score + 0.3 };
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
                var h = new StoreHit { Title = Clean(title), Url = Html.Resolve(site, S(p, "url").Split('?')[0]) ?? site, Score = score };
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
}
