using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    /// <summary>Rezultatele unei căutări în toate sursele alese.</summary>
    public class SearchRun
    {
        public List<Book> Books = new List<Book>();
        public List<string> Parts = new List<string>(), Errors = new List<string>();
        public string Mirror;
    }


    /// <summary>
    /// Căutarea precisă de cărți în sursele alese, aceeași ca pe Android (BookSearch.search): aceleași surse și cereri,
    /// apoi Relevance (doar rezultatele potrivite câmpului căutat, cele mai potrivite sus).
    /// </summary>
    public static class BookSearch
    {
        /// <summary>
        /// Caută în toate sursele alese, în paralel. onProgress primește rezultatele adunate până acum și sursele
        /// încă în așteptare, după fiecare sursă care termină: LibGen răspunde uneori în 20–30 s la căutări noi,
        /// iar rezultatele celorlalte surse nu trebuie să-l aștepte.
        /// </summary>
        public static async Task<SearchRun> SearchAll(string q, string columns, string topics, int count, ICollection<string> srcs, IList<string> wsLangs, CancellationToken ct,
                                                      Action<SearchRun, List<string>> onProgress)
        {
            string mirror = null;
            string field = columns.Contains(",") ? "q" : columns;
            var jobs = new List<KeyValuePair<string, Task<List<Book>>>>();
            Action<string, Func<Task<List<Book>>>, int> add = (name, f, secs) =>
            {
                Task<List<Book>> t;
                try { t = Capped(f(), secs, ct); }
                catch (Exception ex) { var tcs = new TaskCompletionSource<List<Book>>(); tcs.SetException(ex); t = tcs.Task; }
                jobs.Add(new KeyValuePair<string, Task<List<Book>>>(name, t));
            };
            // o sursă care nu răspunde nu ține căutarea pe loc: după limita ei e trecută la erori
            if (srcs.Contains("LibGen")) add("LibGen", async () => { var o = await LibGen.Search(q, columns, topics, count, ct); mirror = o.Mirror; return o.Books; }, 45);
            if (srcs.Contains("MotW")) add("MotW", () => Sources.SearchMotw(q, columns, ct), 25);
            if (srcs.Contains("Randombook")) add("Randombook", () => Sources.SearchRandombook(q, topics, ct), 25);
            if (srcs.Contains("archive.org")) add("archive.org", () => Sources.SearchArchive(q, columns, count, ct), 25);
            // Anna's Archive trece de obicei prin verificarea automată a browserului intern (până la ~25 s)
            if (srcs.Contains("Anna's")) add("Anna's", () => Sources.SearchAnna(q, ct), 60);
            if (srcs.Contains("Gutenberg")) add("Gutenberg", () => Discovery.Gutenberg(q, field, ct), 20);
            if (srcs.Contains("Open Library")) add("Open Library", () => Discovery.OpenLibrary(q, field, null, Math.Min(count, 40), ct), 20);
            if (srcs.Contains("Wikisource") && (field == "t" || field == "q")) add("Wikisource", () => WikisourceAll(q, field == "t", wsLangs, ct), 20);
            if (srcs.Contains("Google Books"))
            {
                string gq = field == "t" ? "intitle:" + q : field == "a" ? "inauthor:" + q : field == "i" ? "isbn:" + q : field == "p" ? "inpublisher:" + q : q;
                add("Google Books", () => Discovery.GoogleBooks(gq, null, Math.Min(count, 40), ct), 15);
            }
            if (jobs.Count == 0) throw new Exception("Nicio sursă bifată. Alege cel puțin o sursă din lista „Surse”.");

            var names = new Dictionary<Task, string>();
            foreach (var kv in jobs) names[kv.Value] = kv.Key;
            var pending = names.Keys.ToList();

            // rezultatele surselor terminate, alternate între surse (Relevance.Interleave), apoi doar cele relevante pentru
            // câmpul căutat, cele mai potrivite sus, și aceeași carte din mai multe surse pe un singur rând (ca pe Android)
            Func<SearchRun> build = () =>
            {
                var run = new SearchRun { Mirror = mirror };
                var lists = new List<List<Book>>();
                foreach (var kv in jobs)
                {
                    if (!kv.Value.IsCompleted) continue;
                    if (kv.Value.Status != TaskStatus.RanToCompletion) { run.Errors.Add(kv.Key + ": " + TaskError(kv.Value)); continue; }
                    if (kv.Value.Result == null) continue;
                    var l = Relevance.Rank(kv.Value.Result.Take(kv.Key == "Gutenberg" ? count * 2 : count).ToList(), q, field);
                    lists.Add(l);
                    run.Parts.Add(kv.Key + " " + l.Count);
                }
                run.Books = Relevance.Rank(Relevance.Interleave(lists), q, field);   // gruparea pe rânduri o face pagina (Relevance.Group)
                return run;
            };

            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                ct.ThrowIfCancellationRequested();
                if (pending.Count > 0 && onProgress != null) onProgress(build(), pending.Select(p => names[p]).ToList());
            }
            var final = build();
            if (final.Books.Count == 0 && final.Parts.Count == 0)
                throw new Exception(string.Join("\n", final.Errors));
            return final;
        }

        /// <summary>Wikisource în limbile alese (cel mult trei), plus engleza.</summary>
        static async Task<List<Book>> WikisourceAll(string q, bool titleOnly, IList<string> wsLangs, CancellationToken ct)
        {
            var langs = (wsLangs ?? new[] { "ro", "en" }).Where(x => x.Length == 2 && x != "la").Take(3).ToList();
            if (!langs.Contains("en")) langs.Add("en");
            var tasks = langs.Select(l => Discovery.Wikisource(q, l, titleOnly, 6, ct)).ToList();
            try { await Task.WhenAll(tasks); } catch { }
            var ok = tasks.Where(t => t.Status == TaskStatus.RanToCompletion).ToList();
            if (ok.Count == 0) throw new Exception("Wikisource nu răspunde");
            var tok = StoreSearch.Tokens(q);
            return ok.SelectMany(t => t.Result).Where(b => tok.Count == 0 || tok.All(x => StoreSearch.Fold(b.Title).Contains(x))).ToList();
        }

        static async Task<T> Capped<T>(Task<T> task, int seconds, CancellationToken ct)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds), ct)) == task) return await task;
            ct.ThrowIfCancellationRequested();
            var ignore = task.ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            throw new TimeoutException("nu a răspuns în " + seconds + " s");
        }

        static string TaskError(Task t)
        {
            if (t.IsCanceled) return "anulat";
            if (t.Exception != null) return t.Exception.GetBaseException().Message;
            return "?";
        }
    }
}
