using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace MetadataDetector
{
    public sealed class OnlineLookup
    {
        static readonly HttpClient Client = CreateClient();
        readonly string cacheFile;
        readonly Dictionary<string, string> rawCache = new Dictionary<string, string>(StringComparer.Ordinal);
        bool dirty;

        static HttpClient CreateClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(7) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BookDownloader-MetadataDetector/1.0 (mailto:contact@example.com)");
            return c;
        }

        public OnlineLookup(string cacheDir)
        {
            Directory.CreateDirectory(cacheDir);
            cacheFile = Path.Combine(cacheDir, "online-cache.json");
            LoadCache();
        }

        void LoadCache()
        {
            try
            {
                if (!File.Exists(cacheFile)) return;
                var d = JsonUtil.ParseObj(File.ReadAllText(cacheFile, Encoding.UTF8));
                if (d == null) return;
                foreach (var kv in d)
                {
                    var s = kv.Value as string;
                    if (s != null) rawCache[kv.Key] = s;
                }
            }
            catch { }
        }

        public void SaveCache()
        {
            if (!dirty) return;
            try
            {
                var tmp = cacheFile + ".tmp";
                File.WriteAllText(tmp, JsonUtil.Serialize(rawCache), Encoding.UTF8);
                if (File.Exists(cacheFile)) File.Replace(tmp, cacheFile, null);
                else File.Move(tmp, cacheFile);
                dirty = false;
            }
            catch { }
        }

        string FetchJsonCached(string url)
        {
            string cached;
            if (rawCache.TryGetValue(url, out cached)) return cached;
            try
            {
                var resp = Client.GetAsync(url).GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode)
                {
                    rawCache[url] = "";
                    dirty = true;
                    return "";
                }
                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                rawCache[url] = body;
                dirty = true;
                return body;
            }
            catch
            {
                return "";
            }
        }

        public OnlineBookHit LookupByDoi(string doi)
        {
            if (string.IsNullOrWhiteSpace(doi)) return null;
            string url = "https://api.crossref.org/works/" + Uri.EscapeDataString(doi.Trim());
            var root = JsonUtil.ParseObj(FetchJsonCached(url));
            var msg = JsonUtil.Obj(root, "message");
            if (msg == null) return null;

            var hit = new OnlineBookHit
            {
                Source = "Crossref",
                QueryKind = "doi",
                Doi = doi.Trim(),
                IsArticle = true,
                VerifiedAgainstDoc = true,
                VerifyScore = 100,
                VerifyReason = "Potrivire exactă DOI"
            };
            var titles = JsonUtil.Strs(msg, "title");
            if (titles.Count > 0) hit.Title = TextUtil.CollapseWs(titles[0]);

            foreach (var a in JsonUtil.Objs(msg, "author"))
            {
                string given = JsonUtil.Str(a, "given");
                string fam = JsonUtil.Str(a, "family");
                string full = TextUtil.CollapseWs((given + " " + fam).Trim());
                if (full.Length >= 2) hit.Authors.Add(full);
            }
            var jrn = JsonUtil.Strs(msg, "container-title");
            string crPub = TextUtil.CollapseWs(JsonUtil.Str(msg, "publisher"));
            hit.Publisher = jrn.Count > 0 ? TextUtil.CollapseWs(jrn[0]) : crPub;
            var issns = JsonUtil.Strs(msg, "ISSN");
            if (issns.Count > 0) hit.Issn = issns[0].Trim();
            hit.Volume = TextUtil.CollapseWs(JsonUtil.Str(msg, "volume"));
            hit.Language = TextUtil.CollapseWs(JsonUtil.Str(msg, "language"));
            foreach (var sj in JsonUtil.Strs(msg, "subject").Take(4)) hit.Subjects.Add(TextUtil.CollapseWs(sj));

            var issued = JsonUtil.Obj(msg, "issued") ?? JsonUtil.Obj(msg, "published-print") ?? JsonUtil.Obj(msg, "published-online");
            if (issued != null)
            {
                object dp;
                if (issued.TryGetValue("date-parts", out dp))
                {
                    var outer = dp as IEnumerable;
                    if (outer != null)
                    {
                        foreach (var row in outer)
                        {
                            var arr = row as IEnumerable;
                            if (arr != null)
                            {
                                foreach (var yv in arr)
                                {
                                    int y;
                                    if (int.TryParse(Convert.ToString(yv, CultureInfo.InvariantCulture), out y) && y >= 1450 && y <= 2035)
                                    {
                                        hit.Year = y;
                                        break;
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
            }
            return string.IsNullOrEmpty(hit.Title) && hit.Authors.Count == 0 ? null : hit;
        }

        public List<OnlineBookHit> LookupByIsbn(string isbn)
        {
            var hits = new List<OnlineBookHit>();
            if (string.IsNullOrWhiteSpace(isbn)) return hits;
            string clean = Regex.Replace(isbn, @"[\s\-]", "").ToUpperInvariant();

            // 1. Open Library Books API (exact bibkey)
            string olUrl = "https://openlibrary.org/api/books?bibkeys=ISBN:" + Uri.EscapeDataString(clean) + "&jscmd=data&format=json";
            var olRoot = JsonUtil.ParseObj(FetchJsonCached(olUrl));
            var olBook = JsonUtil.Obj(olRoot, "ISBN:" + clean);
            if (olBook != null)
            {
                var h = new OnlineBookHit
                {
                    Source = "OpenLibrary",
                    QueryKind = "isbn",
                    Isbn = clean,
                    Title = TextUtil.CollapseWs(JsonUtil.Str(olBook, "title")),
                    PageCount = JsonUtil.Int(olBook, "number_of_pages"),
                    VerifiedAgainstDoc = true,
                    VerifyScore = 100,
                    VerifyReason = "ISBN exact găsit pe Open Library"
                };
                string sub = TextUtil.CollapseWs(JsonUtil.Str(olBook, "subtitle"));
                if (sub.Length > 0)
                {
                    h.Subtitle = sub;
                    if (h.Title.IndexOf(sub, StringComparison.OrdinalIgnoreCase) < 0)
                        h.Title = h.Title + ": " + sub;
                }
                foreach (var a in JsonUtil.Objs(olBook, "authors"))
                {
                    string nm = TextUtil.CollapseWs(JsonUtil.Str(a, "name"));
                    if (nm.Length >= 2) h.Authors.Add(nm);
                }
                foreach (var p in JsonUtil.Objs(olBook, "publishers"))
                {
                    string pn = TextUtil.CollapseWs(JsonUtil.Str(p, "name"));
                    if (pn.Length >= 2) { h.Publisher = pn; break; }
                }
                foreach (var pl in JsonUtil.Objs(olBook, "publish_places"))
                {
                    string pln = TextUtil.CollapseWs(JsonUtil.Str(pl, "name"));
                    if (pln.Length >= 2) { h.City = pln; break; }
                }
                foreach (var sj in JsonUtil.Objs(olBook, "subjects").Take(4))
                {
                    string sjn = TextUtil.CollapseWs(JsonUtil.Str(sj, "name"));
                    if (sjn.Length >= 2) h.Subjects.Add(sjn);
                }
                var ym = Regex.Match(JsonUtil.Str(olBook, "publish_date"), @"\b(1[4-9]\d\d|20\d\d)\b");
                if (ym.Success) h.Year = int.Parse(ym.Value);
                if (!string.IsNullOrEmpty(h.Title)) hits.Add(h);
            }

            // 2. Google Books ISBN API
            string gbUrl = "https://www.googleapis.com/books/v1/volumes?q=isbn:" + Uri.EscapeDataString(clean) + "&maxResults=3";
            var gbRoot = JsonUtil.ParseObj(FetchJsonCached(gbUrl));
            foreach (var item in JsonUtil.Objs(gbRoot, "items"))
            {
                var h = ParseGoogleVolume(item, "isbn", clean);
                if (h != null)
                {
                    h.VerifiedAgainstDoc = true;
                    h.VerifyScore = 98;
                    h.VerifyReason = "ISBN exact găsit pe Google Books";
                    hits.Add(h);
                    break;
                }
            }

            // 3. Open Library Search fallback pe ISBN
            if (hits.Count == 0)
            {
                string olsUrl = "https://openlibrary.org/search.json?isbn=" + Uri.EscapeDataString(clean) + "&limit=3";
                var olsRoot = JsonUtil.ParseObj(FetchJsonCached(olsUrl));
                foreach (var doc in JsonUtil.Objs(olsRoot, "docs"))
                {
                    var h = new OnlineBookHit
                    {
                        Source = "OpenLibrarySearch",
                        QueryKind = "isbn",
                        Isbn = clean,
                        Title = TextUtil.CollapseWs(JsonUtil.Str(doc, "title")),
                        PageCount = JsonUtil.Int(doc, "number_of_pages_median"),
                        VerifiedAgainstDoc = true,
                        VerifyScore = 92,
                        VerifyReason = "ISBN exact în catalogul Open Library"
                    };
                    h.Authors.AddRange(JsonUtil.Strs(doc, "author_name"));
                    var pubs = JsonUtil.Strs(doc, "publisher");
                    if (pubs.Count > 0) h.Publisher = pubs[0];
                    var pls = JsonUtil.Strs(doc, "publish_place");
                    if (pls.Count > 0) h.City = TextUtil.CollapseWs(pls[0]);
                    var langs = JsonUtil.Strs(doc, "language");
                    if (langs.Count > 0) h.Language = TextUtil.CollapseWs(langs[0]);
                    foreach (var sj in JsonUtil.Strs(doc, "subject").Take(4)) h.Subjects.Add(TextUtil.CollapseWs(sj));
                    int y = JsonUtil.Int(doc, "first_publish_year");
                    if (y >= 1450 && y <= 2035) h.Year = y;
                    if (!string.IsNullOrEmpty(h.Title)) { hits.Add(h); break; }
                }
            }

            return hits;
        }

        public OnlineBookHit VerifyCandidateOnline(
            string titleCand,
            IList<string> authorCands,
            HashSet<string> docWords,
            HashSet<string> fileNameWords)
        {
            if (string.IsNullOrWhiteSpace(titleCand)) return null;
            string tClean = Regex.Replace(titleCand, @"[^\p{L}\p{N}\s\-:]", " ");
            tClean = TextUtil.CollapseWs(tClean);
            if (tClean.Length < 4) return null;

            string surname = "";
            if (authorCands != null && authorCands.Count > 0 && !string.IsNullOrWhiteSpace(authorCands[0]))
            {
                var parts = authorCands[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) surname = parts[parts.Length - 1];
            }

            var candidates = new List<OnlineBookHit>();
            string qGb = surname.Length >= 3
                ? "intitle:" + tClean + "+inauthor:" + surname
                : "\"" + tClean + "\"";
            string gbUrl = "https://www.googleapis.com/books/v1/volumes?q=" + Uri.EscapeDataString(qGb) + "&maxResults=5";
            var gbRoot = JsonUtil.ParseObj(FetchJsonCached(gbUrl));
            foreach (var item in JsonUtil.Objs(gbRoot, "items"))
            {
                var h = ParseGoogleVolume(item, "title_author", "");
                if (h != null) candidates.Add(h);
            }

            string olQuery = "https://openlibrary.org/search.json?title=" + Uri.EscapeDataString(tClean)
                + (surname.Length >= 3 ? "&author=" + Uri.EscapeDataString(surname) : "") + "&limit=5";
            var olRoot = JsonUtil.ParseObj(FetchJsonCached(olQuery));
            foreach (var doc in JsonUtil.Objs(olRoot, "docs"))
            {
                var h = new OnlineBookHit
                {
                    Source = "OpenLibrary",
                    QueryKind = "title_author",
                    Title = TextUtil.CollapseWs(JsonUtil.Str(doc, "title")),
                    PageCount = JsonUtil.Int(doc, "number_of_pages_median")
                };
                h.Authors.AddRange(JsonUtil.Strs(doc, "author_name"));
                var pubs = JsonUtil.Strs(doc, "publisher");
                if (pubs.Count > 0) h.Publisher = pubs[0];
                var pls = JsonUtil.Strs(doc, "publish_place");
                if (pls.Count > 0) h.City = TextUtil.CollapseWs(pls[0]);
                var langs = JsonUtil.Strs(doc, "language");
                if (langs.Count > 0) h.Language = TextUtil.CollapseWs(langs[0]);
                foreach (var sj in JsonUtil.Strs(doc, "subject").Take(4)) h.Subjects.Add(TextUtil.CollapseWs(sj));
                foreach (var isb in JsonUtil.Strs(doc, "isbn"))
                {
                    string ic = Regex.Replace(isb, @"[\s\-]", "");
                    if (TextUtil.IsValidIsbn13(ic) || TextUtil.IsValidIsbn10(ic)) { h.Isbn = ic.ToUpperInvariant(); break; }
                }
                int y = JsonUtil.Int(doc, "first_publish_year");
                if (y >= 1450 && y <= 2035) h.Year = y;
                if (!string.IsNullOrEmpty(h.Title)) candidates.Add(h);
            }

            OnlineBookHit best = null;
            var candTitleWords = new HashSet<string>(TextUtil.ContentWords(tClean), StringComparer.Ordinal);
            foreach (var h in candidates)
            {
                ScoreHitAgainstDoc(h, docWords, fileNameWords, surname, candTitleWords);
                if (h.VerifiedAgainstDoc && (best == null || h.VerifyScore > best.VerifyScore))
                    best = h;
            }
            return best;
        }

        static OnlineBookHit ParseGoogleVolume(Dictionary<string, object> item, string queryKind, string isbn)
        {
            var vi = JsonUtil.Obj(item, "volumeInfo");
            if (vi == null) return null;
            string t = TextUtil.CollapseWs(JsonUtil.Str(vi, "title"));
            if (string.IsNullOrEmpty(t)) return null;
            string sub = TextUtil.CollapseWs(JsonUtil.Str(vi, "subtitle"));
            var h = new OnlineBookHit
            {
                Source = "GoogleBooks",
                QueryKind = queryKind,
                Isbn = isbn,
                Subtitle = sub,
                Title = (sub.Length > 0 && sub.Length <= 80 && t.IndexOf(sub, StringComparison.OrdinalIgnoreCase) < 0) ? (t + ": " + sub) : t,
                Publisher = TextUtil.CollapseWs(JsonUtil.Str(vi, "publisher")),
                Language = TextUtil.CollapseWs(JsonUtil.Str(vi, "language")),
                PageCount = JsonUtil.Int(vi, "pageCount")
            };
            h.Authors.AddRange(JsonUtil.Strs(vi, "authors"));
            foreach (var cat in JsonUtil.Strs(vi, "categories").Take(4)) h.Subjects.Add(TextUtil.CollapseWs(cat));
            if (string.IsNullOrEmpty(h.Isbn))
            {
                foreach (var ii in JsonUtil.Objs(vi, "industryIdentifiers"))
                {
                    string val = Regex.Replace(JsonUtil.Str(ii, "identifier"), @"[\s\-]", "");
                    if (TextUtil.IsValidIsbn13(val) || TextUtil.IsValidIsbn10(val)) { h.Isbn = val.ToUpperInvariant(); if (val.Length == 13) break; }
                }
            }
            var ym = Regex.Match(JsonUtil.Str(vi, "publishedDate"), @"\b(1[4-9]\d\d|20\d\d)\b");
            if (ym.Success) h.Year = int.Parse(ym.Value);
            return h;
        }

        static void ScoreHitAgainstDoc(OnlineBookHit h, HashSet<string> docWords, HashSet<string> fileNameWords, string expectedSurname, HashSet<string> candTitleWords)
        {
            var combined = new HashSet<string>(StringComparer.Ordinal);
            if (docWords != null) foreach (var w in docWords) combined.Add(w);
            if (fileNameWords != null) foreach (var w in fileNameWords) combined.Add(w);

            var authorWords = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in h.Authors)
                foreach (var w in TextUtil.ContentWords(a)) authorWords.Add(w);
            if (!string.IsNullOrEmpty(expectedSurname)) authorWords.Add(TextUtil.Fold(expectedSurname));

            var titleTokens = TextUtil.ContentWords(h.Title).Where(w => !authorWords.Contains(w)).Distinct().ToList();
            if (titleTokens.Count == 0) { h.VerifiedAgainstDoc = false; return; }

            // Cerem ca măcar un cuvânt distinctiv din candidatul căutat să existe în titlul găsit online (previne "Problemele filosofiei" -> "Bertrand Russell's best")
            if (candTitleWords != null && candTitleWords.Count > 0)
            {
                var nonAuthCand = candTitleWords.Where(w => !authorWords.Contains(w)).ToList();
                if (nonAuthCand.Count > 0 && !titleTokens.Any(w => nonAuthCand.Contains(w)))
                {
                    h.VerifiedAgainstDoc = false;
                    return;
                }
            }

            int hitDoc = docWords != null ? titleTokens.Count(w => docWords.Contains(w)) : 0;
            int hitAny = titleTokens.Count(w => combined.Contains(w));
            double docCov = (double)hitDoc / titleTokens.Count;
            double anyCov = (double)hitAny / titleTokens.Count;

            bool authorOk = false;
            int authorSurnamesMatched = 0;
            foreach (var a in h.Authors)
            {
                var parts = TextUtil.ContentWords(a);
                if (parts.Count == 0) continue;
                string sn = parts[parts.Count - 1];
                if (sn.Length >= 3 && (combined.Contains(sn) || (!string.IsNullOrEmpty(expectedSurname) && TextUtil.Fold(expectedSurname) == sn)))
                {
                    authorOk = true;
                    authorSurnamesMatched++;
                }
            }

            // Prag strict anti-halucinare:
            // - ori titlul se regăsește puternic în textul extras + nume autor confirmat
            // - ori cel puțin 75% din cuvintele titlului (min 2 cuvinte) + autorul se regăsesc în doc/filename
            bool titleStrong = titleTokens.Count >= 2 ? anyCov >= 0.72 : (docCov >= 1.0 && authorOk);
            bool exactInDoc = docWords != null && docWords.Count >= 10 && docCov >= 0.65 && authorOk;
            h.VerifiedAgainstDoc = exactInDoc || (titleStrong && authorOk);
            h.VerifyScore = anyCov * 65.0 + docCov * 15.0 + (authorOk ? 25.0 : 0.0) + authorSurnamesMatched * 5.0;
            h.VerifyReason = string.Format(CultureInfo.InvariantCulture,
                "titleCov={0:0.00} (doc={1:0.00}), authorMatch={2}", anyCov, docCov, authorOk ? "da" : "nu");
        }
    }
}
