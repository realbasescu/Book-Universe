using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BookDownloader
{
    public enum DownloadState { Queued, Resolving, Downloading, Done, Failed, Canceled }

    /// <summary>
    /// O sursă pentru același fișier: linkurile se cer abia când e nevoie (unele chei expiră).
    /// Prima sursă a unei descărcări e cartea cerută; următoarele sunt alte fișiere ale aceleiași cărți.
    /// </summary>
    public class DownloadSource
    {
        public string Label;          // ex. „LibGen · MD5 8fdb…”
        public string Md5;            // dacă se cunoaște: permite reluarea de pe alt server și verificarea
        public string FileName;
        public bool IsAlternative;
        public long SizeHint = -1;    // mărimea afișată de sursă (aproximativă), pentru serverele care nu trimit Content-Length
        public Func<DownloadItem, CancellationToken, Task<List<string>>> Resolve;
    }

    public class DownloadItem
    {
        public string Name;               // numele dorit al fișierului
        public string Source;             // „LibGen”, „Sci-Hub” …
        public string Folder;
        public string FilePath;           // completat când s-a terminat
        public bool ExpectPdf;
        public bool StrictBook;           // fișier găsit pe un site necunoscut: doar formate de carte, scanare antivirus
        public bool IsBook;               // o carte (nu un articol): un PDF de câteva pagini e doar o previzualizare
        public string LastUrl;            // linkul de pe care s-a descărcat ultimul transfer
        public string ExpectedMd5;
        public string BrowserFallback;    // pagina de deschis manual dacă totul eșuează
        public Func<DownloadItem, CancellationToken, Task<List<string>>> GetCandidates;
        public List<DownloadSource> Sources = new List<DownloadSource>();

        public DownloadState State = DownloadState.Queued;
        public string Detail = "În așteptare";
        public string CurrentHost = "";
        public string Note = "";          // ex. „altă ediție” sau „reluat de pe alt server”
        public long Received;
        public long Total = -1;
        public long SizeHint = -1;        // mărimea aproximativă știută din căutare, când serverul nu o trimite
        public bool IsConversion;         // rând de conversie (Convertor), nu de descărcare
        public string Target = "";        // conversie: formatul final (EPUB, PDF …)
        public double Percent = -1;       // conversie: 0..100, -1 = necunoscut
        public double Speed;              // octeți/s, măsurat în ultimele secunde
        public int Attempt, AttemptCount;
        public readonly CancellationTokenSource Cts = new CancellationTokenSource();
        public readonly string Key = Guid.NewGuid().ToString("N").Substring(0, 8);
        public readonly HashSet<string> BadFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // „md5|server” care au dat un fișier greșit
        // serverele lăsate în pauză în timpul descărcării (au răspuns 429/503): server → (până când, ce au răspuns)
        public readonly Dictionary<string, KeyValuePair<DateTime, string>> Cooled = new Dictionary<string, KeyValuePair<DateTime, string>>(StringComparer.OrdinalIgnoreCase);
        public object Tag;
        public LibraryEntry Meta;          // metadatele pentru biblioteca personală (titlu, autor, tip, an…)
        public string LibraryEntryId = ""; // id-ul înregistrării din LibraryStore, dacă fișierul e deja în bibliotecă
        readonly List<string> log = new List<string>();

        public event Action<DownloadItem> Changed;
        public void Notify()
        {
            var h = Changed;
            if (h != null) h(this);
        }

        public void Log(string line)
        {
            lock (log) log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
        }

        public string LogText()
        {
            lock (log) return string.Join(Environment.NewLine, log);
        }

        public bool Finished
        {
            get { return State == DownloadState.Done || State == DownloadState.Failed || State == DownloadState.Canceled; }
        }

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case DownloadState.Queued: return "În așteptare";
                    case DownloadState.Resolving: return Detail;
                    case DownloadState.Downloading:
                        if (IsConversion) return Detail;
                        return "Se descarcă de pe " + CurrentHost + (AttemptCount > 1 ? "  (link " + Attempt + "/" + AttemptCount + ")" : "")
                               + (Note.Length > 0 ? "  · " + Note : "");
                    case DownloadState.Done: return "Terminat" + (Note.Length > 0 ? "  · " + Note : "");
                    case DownloadState.Canceled: return "Anulat";
                    default: return "Eșuat: " + Detail;
                }
            }
        }

        /// <summary>Cât s-a făcut, 0..1; -1 = necunoscut (bara devine animată).</summary>
        public double Fraction
        {
            get
            {
                if (State == DownloadState.Done) return 1;
                if (IsConversion) return Percent >= 0 ? Math.Min(1, Percent / 100) : -1;
                if (Total > 0) return Math.Min(1, (double)Received / Total);
                if (SizeHint > 0 && Received > 0) return Math.Min(0.99, (double)Received / SizeHint);
                return -1;
            }
        }

        /// <summary>Procentul e estimat din mărimea afișată de sursă (serverul nu a trimis mărimea exactă).</summary>
        public bool FractionIsEstimate
        {
            get { return !IsConversion && State != DownloadState.Done && Total <= 0 && SizeHint > 0 && Received > 0; }
        }

        /// <summary>Se lucrează, dar fără un procent: bara animată.</summary>
        public bool Indeterminate
        {
            get
            {
                if (State == DownloadState.Downloading) return Fraction < 0;
                return State == DownloadState.Resolving && IsConversion;
            }
        }

        public string ProgressText
        {
            get
            {
                if (State == DownloadState.Done) return "100%";
                double f = Fraction;
                string s = f >= 0 && (State == DownloadState.Downloading || IsConversion)
                    ? (FractionIsEstimate ? "~" : "") + (int)(f * 100) + "%"
                    : !IsConversion && Received > 0 ? FormatSize(Received) : "";
                if (State == DownloadState.Downloading && Speed > 0) s += (s.Length > 0 ? " · " : "") + ProviderStats.FormatSpeed(Speed);
                return s;
            }
        }

        /// <summary>Textul coloanei Mărime: exactă, estimată („~10 MB”) sau cât s-a primit până acum.</summary>
        public string SizeText
        {
            get
            {
                if (IsConversion) return FilePath != null && State == DownloadState.Done && File.Exists(FilePath) ? FormatSize(new FileInfo(FilePath).Length) : "";
                if (State == DownloadState.Done) return FormatSize(Total > 0 ? Total : Received);
                if (Total > 0) return FormatSize(Total);
                if (SizeHint > 0) return "~" + FormatSize(SizeHint);
                return Received > 0 ? FormatSize(Received) : "";
            }
        }

        /// <summary>„10 MB”, „785 kB”, „1,2 GB”, „123456” (octeți) → octeți; -1 dacă nu se înțelege.</summary>
        public static long ParseSize(string text)
        {
            if (string.IsNullOrEmpty(text)) return -1;
            var m = System.Text.RegularExpressions.Regex.Match(text, @"(\d+(?:[.,]\d+)?)\s*([kmgt]i?b|[kmgt]o|bytes?|b|octeți)?",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return -1;
            double v;
            if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return -1;
            string u = m.Groups[2].Value.ToLowerInvariant();
            double mul = u.StartsWith("k") ? 1024 : u.StartsWith("m") ? 1048576 : u.StartsWith("g") ? 1073741824.0 : u.StartsWith("t") ? 1099511627776.0 : 1;
            long bytes = (long)(v * mul);
            return bytes >= 1024 ? bytes : -1;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) return "";
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1073741824.0).ToString("0.00") + " GB";
        }
    }

    /// <summary>
    /// Coada de descărcări. Pentru fiecare fișier:
    ///  1. cere linkurile tuturor surselor și le ordonează după ce s-a învățat despre servere (ProviderStats);
    ///  2. trece la linkul următor dacă unul dă eroare, se blochează, trimite altceva decât fișierul sau e mult
    ///     mai lent decât altele cunoscute; când MD5-ul e cunoscut, continuă fișierul parțial de pe noul server (HTTP Range);
    ///  3. verifică MD5-ul la final; un fișier greșit e aruncat și se încearcă alt link;
    ///  4. dacă toate linkurile cad, reia în runde (cu pauze din ce în ce mai lungi) și, la nevoie,
    ///     încearcă alte fișiere ale aceleiași cărți.
    /// </summary>
    public static class DownloadManager
    {
        static readonly object sync = new object();
        static readonly Queue<DownloadItem> queue = new Queue<DownloadItem>();
        static int running;
        public static int MaxParallel = 3;
        public static bool VerifyMd5 = true;
        public static bool SwitchSlow = true;

        const int StallSeconds = 30;              // fără niciun octet atâta timp = conexiune blocată
        public static int[] RoundDelays = { 0, 10, 30, 60 };

        public static event Action<DownloadItem> Finished;

        public static void Enqueue(DownloadItem item)
        {
            lock (sync) queue.Enqueue(item);
            Pump();
        }

        static void Pump()
        {
            while (true)
            {
                DownloadItem next = null;
                lock (sync)
                {
                    if (running >= MaxParallel || queue.Count == 0) return;
                    next = queue.Dequeue();
                    if (next.Cts.IsCancellationRequested) { next.State = DownloadState.Canceled; next.Notify(); continue; }
                    running++;
                }
                var item = next;
                Task.Run(async () =>
                {
                    try { await Run(item).ConfigureAwait(false); }
                    finally
                    {
                        lock (sync) running--;
                        ProviderStats.Save(true);
                        var h = Finished;
                        if (h != null) h(item);
                        Pump();
                    }
                });
            }
        }

        static void SetStatus(DownloadItem item, string detail)
        {
            item.State = DownloadState.Resolving;
            item.Detail = detail;
            item.Notify();
        }

        static async Task Run(DownloadItem item)
        {
            var ct = item.Cts.Token;
            var errors = new List<string>();
            item.Cooled.Clear();
            if (item.Sources.Count == 0 && item.GetCandidates != null)
                // fără FileName: numele se ia din item.Name după căutarea linkurilor (după DOI, numele vine de la Crossref)
                item.Sources.Add(new DownloadSource { Label = item.Source, Md5 = item.ExpectedMd5, Resolve = item.GetCandidates });
            try
            {
                Directory.CreateDirectory(item.Folder);
                var primary = item.Sources[0];
                var alts = item.Sources.Skip(1).ToList();
                // Rundele: cartea cerută de două ori, apoi celelalte fișiere ale ei, apoi încă o dată toate.
                var rounds = new List<List<DownloadSource>> { new List<DownloadSource> { primary }, new List<DownloadSource> { primary } };
                if (alts.Count > 0) rounds.Add(alts);
                rounds.Add(new[] { primary }.Concat(alts).ToList());
                // sursele ale căror servere sunt toate în pauză: nu se mai reiau în rundele următoare
                var cooling = new HashSet<DownloadSource>();

                for (int r = 0; r < rounds.Count; r++)
                {
                    var round = rounds[r].Where(x => !cooling.Contains(x)).ToList();
                    if (round.Count == 0) continue;
                    int delay = RoundDelays[Math.Min(r, RoundDelays.Length - 1)];
                    for (int s = delay; s > 0; s--)
                    {
                        SetStatus(item, "Niciun link n-a mers; reîncerc în " + s + " s (runda " + (r + 1) + "/" + rounds.Count + ")");
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                    }
                    if (r > 0) item.Log("— runda " + (r + 1) + " —");
                    foreach (var src in round)
                    {
                        ct.ThrowIfCancellationRequested();
                        var outcome = await TrySource(item, src, errors, ct).ConfigureAwait(false);
                        if (outcome == SourceOutcome.Done)
                        {
                            item.State = DownloadState.Done;
                            item.Speed = 0;
                            item.Notify();
                            return;
                        }
                        if (outcome == SourceOutcome.Cooling) cooling.Add(src);
                    }
                }
                throw new Exception(FailureText(item, errors));
            }
            catch (OperationCanceledException)
            {
                item.State = ct.IsCancellationRequested ? DownloadState.Canceled : DownloadState.Failed;
                if (item.State == DownloadState.Failed) item.Detail = "timp expirat";
            }
            catch (Exception ex)
            {
                item.State = DownloadState.Failed;
                item.Detail = Http.Inner(ex).Message;
            }
            finally
            {
                foreach (var src in item.Sources) TryDelete(PartPath(item, src));
            }
            item.Speed = 0;
            item.Log(item.State == DownloadState.Canceled ? "Anulat." : "Eșuat: " + item.Detail);
            item.Notify();
        }

        static string Summarize(List<string> errors)
        {
            var distinct = errors.Distinct().ToList();
            if (distinct.Count == 0) return "niciun link de descărcare";
            if (distinct.Count > 6) return string.Join("; ", distinct.Take(6)) + " … (+" + (distinct.Count - 6) + ")";
            return string.Join("; ", distinct);
        }

        /// <summary>
        /// Motivul eșecului. Dacă un server a fost lăsat în pauză (a răspuns „ocupat” sau „prea multe cereri”),
        /// mesajul spune asta clar, cu ora până la care nu-l mai întrebăm, și apoi ce au răspuns celelalte surse.
        /// </summary>
        static string FailureText(DownloadItem item, List<string> errors)
        {
            if (item.Cooled.Count == 0) return Summarize(errors);
            var worst = item.Cooled.OrderByDescending(x => x.Value.Key).First();
            string host = worst.Key, status = worst.Value.Value;
            bool libgen = host.IndexOf("booksdl", StringComparison.OrdinalIgnoreCase) >= 0 || host.IndexOf("libgen", StringComparison.OrdinalIgnoreCase) >= 0;
            bool refused = status.Contains("429") || status.Contains("503");
            string text = (libgen ? "Serverul de fișiere LibGen (" + host + ")" : "Serverul " + host)
                          + (refused ? " e ocupat sau refuză acum cererile de la tine" : " nu răspunde")
                          + (status.Length > 0 ? " (" + status + ")" : "")
                          + (refused ? ". Ca să nu-ți fie blocată adresa, nu-l mai încerc" : ". Nu-l mai încerc") + " până la " + worst.Value.Key.ToString("HH:mm") + ".";
            var others = errors.Where(e => !item.Cooled.Keys.Any(h => e.StartsWith(h + ":", StringComparison.OrdinalIgnoreCase))).ToList();
            text += others.Count > 0 ? " Celelalte surse n-au mers: " + Summarize(others) + "." : " Nicio altă sursă nu a avut fișierul.";
            return text + " Reîncearcă după ora aceea.";
        }

        static string PartPath(DownloadItem item, DownloadSource src)
        {
            string stem = FileNames.Sanitize(Path.GetFileNameWithoutExtension(src.FileName ?? item.Name));
            if (stem.Length > 80) stem = stem.Substring(0, 80).Trim();
            return Path.Combine(item.Folder, stem + "." + item.Key + (src.Md5 != null ? "-" + src.Md5.Substring(0, 6) : "") + ".part");
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        enum AttemptKind { Ok, Slow, Busy, Fail, Page }
        enum SourceOutcome { Done, Failed, Cooling }

        class AttemptResult
        {
            public AttemptKind Kind;
            public string Error;
            public string Host;
            public int Status;                 // codul HTTP când serverul a răspuns cu o eroare
            public TimeSpan? RetryAfter;       // cât cere serverul să așteptăm (antetul Retry-After)
            public List<string> Next = new List<string>();   // linkuri găsite într-o pagină intermediară
            public static AttemptResult Of(AttemptKind k, string host, string err) { return new AttemptResult { Kind = k, Host = host, Error = err }; }
        }

        /// <summary>
        /// Încearcă toate linkurile unei surse. Done = fișierul e descărcat și verificat; Cooling = toate linkurile duc la
        /// servere aflate în pauză (n-are rost să reluăm sursa în rundele următoare).
        /// </summary>
        static async Task<SourceOutcome> TrySource(DownloadItem item, DownloadSource src, List<string> errors, CancellationToken ct)
        {
            item.SizeHint = src.SizeHint;
            SetStatus(item, src.IsAlternative ? "Caut linkuri pentru alt fișier al cărții…" : "Caut linkurile de descărcare…");
            List<string> urls;
            try { urls = await src.Resolve(item, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; urls = null; errors.Add("căutarea linkurilor a expirat"); }
            catch (Exception ex) { urls = null; errors.Add(Http.Inner(ex).Message); item.Log("Linkuri: " + Http.Inner(ex).Message); }
            if (urls == null || urls.Count == 0)
            {
                if (urls != null) errors.Add("niciun link găsit");
                return SourceOutcome.Failed;
            }

            var ordered = ProviderStats.Order(urls.Where(u => !string.IsNullOrEmpty(u)).Distinct());
            item.Log((src.IsAlternative ? "Alt fișier (" + src.Label + "): " : "") + ordered.Count + " linkuri, în ordinea vitezelor învățate: " +
                     string.Join(", ", ordered.Select(u => Http.HostOf(u) + " ~" + ProviderStats.FormatSpeed(ProviderStats.ExpectedSpeed(Http.HostOf(u))))));
            bool canResume = src.Md5 != null;
            string part = PartPath(item, src);
            if (!canResume) TryDelete(part);

            var slow = new List<string>();
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deadHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // servere care au căzut în runda asta
            int pageHops = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                string url = ordered[i];
                tried.Add(url);
                item.Attempt = i + 1;
                item.AttemptCount = ordered.Count;
                string via = ProviderStats.ResolveHost(Http.HostOf(url));
                if (deadHosts.Contains(via))
                {
                    item.Log(Http.HostOf(url) + ": sar peste (duce tot la " + via + ", care tocmai a căzut)");
                    continue;
                }
                string coolHost, coolWhy;
                DateTime coolUntil;
                if (ProviderStats.IsCooling(Http.HostOf(url), out coolHost, out coolUntil, out coolWhy))
                {
                    // serverul a refuzat de curând („ocupat”, „prea multe cereri”): nu-l mai întrebăm până expiră pauza
                    item.Log(Http.HostOf(url) + ": sar peste (" + (coolHost != Http.HostOf(url) ? "duce la " + coolHost + ", " : "")
                             + "în pauză până la " + coolUntil.ToString("HH:mm") + (coolWhy.Length > 0 ? " după " + coolWhy : "") + ")");
                    if (!item.Cooled.ContainsKey(coolHost)) item.Cooled[coolHost] = new KeyValuePair<DateTime, string>(coolUntil, coolWhy);
                    continue;
                }
                if (src.Md5 != null && item.BadFiles.Contains(src.Md5 + "|" + via))
                {
                    item.Log(Http.HostOf(url) + ": sar peste (" + via + " a trimis deja un fișier greșit)");
                    continue;
                }
                var remaining = ordered.Skip(i + 1).ToList();
                Func<string, double> bestOther = current => remaining
                    .Where(u => !string.Equals(ProviderStats.ResolveHost(Http.HostOf(u)), current, StringComparison.OrdinalIgnoreCase))
                    .Select(u => ProviderStats.ExpectedSpeed(Http.HostOf(u))).DefaultIfEmpty(0).Max();

                var res = await AttemptWithRetry(item, src, url, part, canResume, SwitchSlow && remaining.Count > 0 ? bestOther : null, ct).ConfigureAwait(false);
                if (res.Kind == AttemptKind.Ok)
                {
                    if (await Finish(item, src, part, res.Host, errors, ct).ConfigureAwait(false)) return SourceOutcome.Done;
                    continue;
                }
                if (res.Kind == AttemptKind.Slow) { slow.Add(url); continue; }
                if (res.Kind == AttemptKind.Page && pageHops < 12)
                {
                    // pagină de descărcare în loc de fișier: încercăm imediat linkurile găsite în ea
                    var next = res.Next.Where(u => !tried.Contains(u) && !ordered.Contains(u)).Take(4).ToList();
                    pageHops += next.Count;
                    if (next.Count > 0)
                    {
                        item.Log("Pagina de pe " + res.Host + " trimite la: " + string.Join(", ", next.Select(Http.HostOf)));
                        ordered.InsertRange(i + 1, next);
                        continue;
                    }
                }
                errors.Add(res.Host + ": " + res.Error);
                if (res.Kind == AttemptKind.Fail && !string.IsNullOrEmpty(res.Host) && res.Error != null && res.Error.StartsWith("HTTP 5"))
                    deadHosts.Add(res.Host);
            }

            // Toate celelalte au căzut: ne întoarcem la cele lente și le lăsăm să termine.
            foreach (string url in slow)
            {
                item.Log("Revin la " + Http.HostOf(url) + " (lent, dar funcțional).");
                var res = await AttemptWithRetry(item, src, url, part, canResume, null, ct).ConfigureAwait(false);
                if (res.Kind == AttemptKind.Ok && await Finish(item, src, part, res.Host, errors, ct).ConfigureAwait(false)) return SourceOutcome.Done;
                if (res.Kind != AttemptKind.Ok) errors.Add(res.Host + ": " + res.Error);
            }
            string h1, w1;
            DateTime u1;
            return ordered.All(u => ProviderStats.IsCooling(Http.HostOf(u), out h1, out u1, out w1)) ? SourceOutcome.Cooling : SourceOutcome.Failed;
        }

        static async Task<AttemptResult> AttemptWithRetry(DownloadItem item, DownloadSource src, string url, string part, bool canResume,
            Func<string, double> bestOther, CancellationToken ct)
        {
            var res = await Attempt(item, url, part, canResume, bestOther, item.ExpectPdf, ct).ConfigureAwait(false);
            LogAttempt(item, url, res);
            // 416: fișierul parțial nu se potrivea și s-a șters, deci o luăm imediat de la capăt.
            // 502/504: legătura dintre Cloudflare și server a picat; o singură reîncercare după 5 s.
            // 429/503 („prea multe cereri”, „ocupat”) nu se reîncearcă: insistența e exact ce duce la blocarea adresei.
            if (res.Kind == AttemptKind.Busy && (res.Status == 416 || res.Status == 502 || res.Status == 504))
            {
                if (res.Status != 416)
                {
                    SetStatus(item, Http.HostOf(url) + " nu răspunde (" + res.Error + "), reîncerc o dată în 5 s…");
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                }
                res = await Attempt(item, url, part, canResume, bestOther, item.ExpectPdf, ct).ConfigureAwait(false);
                LogAttempt(item, url, res);
            }
            if (res.Kind == AttemptKind.Busy)
            {
                res.Kind = AttemptKind.Fail;
                if (res.Status == 416) { ProviderStats.RecordFailure(res.Host, res.Error); return res; }
                bool shortPause = res.Status == 502 || res.Status == 504;
                string status = "HTTP " + res.Status;
                DateTime until = ProviderStats.StartCooldown(res.Host, res.RetryAfter, status, shortPause);
                item.Cooled[res.Host] = new KeyValuePair<DateTime, string>(until, status);
                res.Error = status + (shortPause ? ", serverul nu răspunde" : ", ocupat sau refuză cererile") + "; nu-l mai încerc până la " + until.ToString("HH:mm");
                item.Log(res.Host + ": pauză până la " + until.ToString("HH:mm") + " (" + status + (res.RetryAfter.HasValue ? ", Retry-After " + (int)res.RetryAfter.Value.TotalSeconds + " s" : "") + ")");
            }
            return res;
        }

        static void LogAttempt(DownloadItem item, string url, AttemptResult res)
        {
            item.Log(Http.HostOf(url) + (res.Host != Http.HostOf(url) ? " → " + res.Host : "") + ": " +
                     (res.Kind == AttemptKind.Ok ? "transfer complet" : res.Error));
        }

        /// <summary>Verifică MD5-ul și mută fișierul la locul lui.</summary>
        static async Task<bool> Finish(DownloadItem item, DownloadSource src, string part, string host, List<string> errors, CancellationToken ct)
        {
            if (VerifyMd5 && src.Md5 != null)
            {
                SetStatus(item, "Verific MD5…");
                string actual = await Task.Run(() => Md5Of(part), ct).ConfigureAwait(false);
                if (!string.Equals(actual, src.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    item.Log("MD5 greșit de la " + host + ": " + actual + " (așteptat " + src.Md5 + ")");
                    ProviderStats.RecordFailure(host, "fișier cu MD5 greșit");
                    item.BadFiles.Add(src.Md5 + "|" + host);
                    errors.Add(host + ": fișier diferit de cel cerut (MD5)");
                    TryDelete(part);
                    return false;
                }
                item.Log("MD5 verificat: " + actual);
            }
            string name = src.FileName ?? item.Name;
            if (item.StrictBook)
            {
                // fișier de pe un site necunoscut: tipul real decide extensia, apoi îl scanează Defender
                string ext = FileSafety.ExtensionFor(part);
                if (ext == null)
                {
                    item.Log("Respins: " + host + " a trimis un fișier care nu e o carte.");
                    errors.Add(host + ": fișierul nu e o carte (respins)");
                    TryDelete(part);
                    return false;
                }
                name = Path.GetFileNameWithoutExtension(name) + "." + ext;
                SetStatus(item, "Scanez fișierul cu " + FileSafety.ScannerName + "…");
                var clean = await FileSafety.ScanAsync(part, ct).ConfigureAwait(false);
                if (clean == false)
                {
                    item.Log(FileSafety.ScannerName + " a găsit o amenințare în fișierul de la " + host + ". Fișierul a fost șters.");
                    errors.Add(host + ": amenințare detectată de antivirus (fișier șters)");
                    ProviderStats.RecordFailure(host, "fișier periculos");
                    TryDelete(part);
                    return false;
                }
                item.Log(clean == true ? "Scanat cu " + FileSafety.ScannerName + ": nicio amenințare." : Platform.IsLinux && !FileSafety.ScannerInstalled ? "ClamAV nu e instalat: fișierul nu a fost scanat (tipul lui a fost verificat: e o carte)." : "Scanarea cu " + FileSafety.ScannerName + " nu a fost posibilă (antivirusul tău îl verifică la deschidere).");
            }
            string target = FileNames.Unique(item.Folder, name);
            File.Move(part, target);
            FileSafety.MarkFromInternet(target, item.LastUrl);
            item.FilePath = target;
            item.Name = name;
            if (src.IsAlternative) item.Note = "alt fișier al aceleiași cărți";
            if (item.IsBook && string.Equals(Path.GetExtension(target), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                // o „carte” de câteva pagini e de obicei previzualizarea editurii sau a magazinului, nu cartea întreagă
                int pages = await Task.Run(() => Relevance.PdfPagesInFile(target), ct).ConfigureAwait(false);
                if (pages > 0 && pages <= Relevance.PreviewMaxPages)
                {
                    item.Note = "PREVIZUALIZARE: doar " + pages + (pages == 1 ? " pagină" : " pagini") + ", nu cartea întreagă";
                    item.Log("Fișierul are doar " + pages + " pagini: pare o previzualizare (fragment), nu cartea întreagă. Încearcă altă sursă.");
                }
            }
            ProviderStats.RecordSuccess(host);
            return true;
        }

        static string Md5Of(string path)
        {
            using (var md5 = MD5.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            {
                var h = md5.ComputeHash(fs);
                var sb = new StringBuilder();
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Antetul Retry-After (secunde sau dată); null dacă lipsește.</summary>
        static TimeSpan? RetryAfterOf(HttpResponseMessage resp)
        {
            var ra = resp.Headers.RetryAfter;
            if (ra == null) return null;
            if (ra.Delta.HasValue) return ra.Delta.Value;
            if (ra.Date.HasValue) { var d = ra.Date.Value - DateTimeOffset.Now; return d > TimeSpan.Zero ? d : (TimeSpan?)null; }
            return null;
        }

        static AttemptKind KindForStatus(int status)
        {
            return status == 502 || status == 503 || status == 429 || status == 504 ? AttemptKind.Busy : AttemptKind.Fail;
        }

        /// <summary>Un transfer de pe un link. Păstrează fișierul parțial când se poate relua de pe alt server.</summary>
        static async Task<AttemptResult> Attempt(DownloadItem item, string url, string part, bool canResume,
            Func<string, double> bestOther, bool expectPdf, CancellationToken ct)
        {
            string host = Http.HostOf(url);
            item.State = DownloadState.Downloading;
            item.CurrentHost = host;
            item.LastUrl = url;
            item.Speed = 0;
            long existing = canResume && File.Exists(part) ? new FileInfo(part).Length : 0;
            if (!canResume) TryDelete(part);
            item.Received = existing;
            item.Total = -1;
            item.Notify();

            long sessionBytes = 0;
            var clock = Stopwatch.StartNew();
            double transferStart = -1;
            string finalHost = host;
            using (var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    watchdog.CancelAfter(TimeSpan.FromSeconds(45));
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);
                    using (var resp = await Http.FileClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, watchdog.Token).ConfigureAwait(false))
                    using (watchdog.Token.Register(() => resp.Dispose()))
                    {
                        if (resp.RequestMessage != null && resp.RequestMessage.RequestUri != null) finalHost = resp.RequestMessage.RequestUri.Authority;
                        ProviderStats.RecordAlias(host, finalHost);
                        item.CurrentHost = finalHost;
                        int status = (int)resp.StatusCode;
                        if (status == 416 && existing > 0)
                        {
                            TryDelete(part);   // fișierul parțial nu se potrivește cu serverul
                            var r416 = AttemptResult.Of(AttemptKind.Busy, finalHost, "reluare refuzată (416), o iau de la capăt");
                            r416.Status = 416;
                            return r416;
                        }
                        if (!resp.IsSuccessStatusCode)
                        {
                            var kind = KindForStatus(status);
                            if (kind == AttemptKind.Fail) ProviderStats.RecordFailure(finalHost, "HTTP " + status);
                            var rf = AttemptResult.Of(kind, finalHost, "HTTP " + status);
                            rf.Status = status;
                            rf.RetryAfter = RetryAfterOf(resp);
                            return rf;
                        }

                        bool append = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                        if (existing > 0 && !append) { existing = 0; item.Received = 0; }
                        else if (append) item.Note = "reluat de la " + DownloadItem.FormatSize(existing);
                        string mediaType = resp.Content.Headers.ContentType != null ? (resp.Content.Headers.ContentType.MediaType ?? "") : "";
                        if (append && resp.Content.Headers.ContentRange != null && resp.Content.Headers.ContentRange.Length.HasValue)
                            item.Total = resp.Content.Headers.ContentRange.Length.Value;
                        else if (resp.Content.Headers.ContentLength.HasValue)
                            item.Total = existing + resp.Content.Headers.ContentLength.Value;

                        using (var input = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            var buffer = new byte[81920];
                            int head = 0;
                            if (!append)
                            {
                                // primul bloc: verificăm că e fișierul, nu o pagină HTML
                                while (head < 1024)
                                {
                                    watchdog.CancelAfter(TimeSpan.FromSeconds(StallSeconds));
                                    int n = await input.ReadAsync(buffer, head, 1024 - head, watchdog.Token).ConfigureAwait(false);
                                    if (n <= 0) break;
                                    head += n;
                                }
                                if (head == 0) { ProviderStats.RecordFailure(finalHost, "răspuns gol"); return AttemptResult.Of(AttemptKind.Fail, finalHost, "răspuns gol"); }
                                string reason = Validate(buffer, head, mediaType, expectPdf);
                                if (reason == null) reason = FileSafety.Check(buffer, head, item.StrictBook);
                                if (reason != null)
                                {
                                    if (reason == HtmlReason)
                                    {
                                        // citim pagina (max. 1 MB) și căutăm în ea linkul real de descărcare
                                        var ms = new MemoryStream();
                                        ms.Write(buffer, 0, head);
                                        while (ms.Length < 1 << 20)
                                        {
                                            watchdog.CancelAfter(TimeSpan.FromSeconds(StallSeconds));
                                            int n = await input.ReadAsync(buffer, 0, buffer.Length, watchdog.Token).ConfigureAwait(false);
                                            if (n <= 0) break;
                                            ms.Write(buffer, 0, n);
                                        }
                                        string page = Encoding.UTF8.GetString(ms.ToArray());
                                        string pageUrl = resp.RequestMessage.RequestUri.AbsoluteUri;
                                        var found = ExtractDownloadLinks(page, pageUrl);
                                        bool challenge = Http.IsChallenge(new HttpResult { Body = page, Status = status });
                                        var pr = AttemptResult.Of(AttemptKind.Page, finalHost,
                                            challenge ? "cere verificare anti-bot (se poate deschide în browser)" : reason);
                                        pr.Next = found;
                                        if (found.Count == 0) ProviderStats.RecordFailure(finalHost, pr.Error);
                                        return pr;
                                    }
                                    ProviderStats.RecordFailure(finalHost, reason);
                                    return AttemptResult.Of(AttemptKind.Fail, finalHost, reason);
                                }
                            }

                            using (var output = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                            {
                                if (head > 0)
                                {
                                    await output.WriteAsync(buffer, 0, head, ct).ConfigureAwait(false);
                                    item.Received += head;
                                    sessionBytes += head;
                                }
                                transferStart = clock.Elapsed.TotalSeconds;
                                var samples = new Queue<KeyValuePair<double, long>>();   // (timp, octeți descărcați în sesiune)
                                double lastNotify = 0;
                                while (true)
                                {
                                    watchdog.CancelAfter(TimeSpan.FromSeconds(StallSeconds));
                                    int n = await input.ReadAsync(buffer, 0, buffer.Length, watchdog.Token).ConfigureAwait(false);
                                    if (n <= 0) break;
                                    await output.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                                    item.Received += n;
                                    sessionBytes += n;

                                    double now = clock.Elapsed.TotalSeconds;
                                    samples.Enqueue(new KeyValuePair<double, long>(now, sessionBytes));
                                    while (samples.Count > 2 && now - samples.Peek().Key > 8) samples.Dequeue();
                                    if (now - lastNotify > 0.4)
                                    {
                                        lastNotify = now;
                                        var first = samples.Peek();
                                        double span = now - first.Key;
                                        if (span > 0.5) item.Speed = (sessionBytes - first.Value) / span;
                                        item.Notify();

                                        string slow = SlowReason(item, finalHost, now - transferStart, bestOther);
                                        if (slow != null)
                                        {
                                            ProviderStats.RecordSpeed(finalHost, sessionBytes, now - transferStart);
                                            return AttemptResult.Of(AttemptKind.Slow, finalHost, slow);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    double secs = clock.Elapsed.TotalSeconds - Math.Max(0, transferStart);
                    ProviderStats.RecordSpeed(finalHost, sessionBytes, secs);
                    if (item.Total > 0 && item.Received < item.Total)
                    {
                        ProviderStats.RecordFailure(finalHost, "transfer întrerupt");
                        return AttemptResult.Of(AttemptKind.Fail, finalHost, "transfer întrerupt la " + (item.Received * 100 / item.Total) + "%");
                    }
                    return AttemptResult.Of(AttemptKind.Ok, finalHost, null);
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                    if (transferStart >= 0) ProviderStats.RecordSpeed(finalHost, sessionBytes, clock.Elapsed.TotalSeconds - transferStart);
                    string err = ex is OperationCanceledException || ex is ObjectDisposedException
                        ? (sessionBytes > 0 ? "conexiunea s-a blocat la " + DownloadItem.FormatSize(item.Received) : "serverul nu răspunde")
                        : Http.Inner(ex).Message;
                    ProviderStats.RecordFailure(finalHost, err);
                    return AttemptResult.Of(AttemptKind.Fail, finalHost, err);
                }
                finally
                {
                    if (!canResume && ct.IsCancellationRequested) TryDelete(part);
                }
            }
        }

        /// <summary>
        /// Decide dacă merită să trecem pe alt server: după 12 s de transfer, dacă viteza actuală e sub o treime
        /// din viteza învățată a celui mai bun alt server și mai e mult de descărcat (sau dacă e aproape oprit).
        /// </summary>
        static string SlowReason(DownloadItem item, string host, double elapsed, Func<string, double> bestOther)
        {
            if (bestOther == null || elapsed < 12 || item.Speed <= 0) return null;
            double other = bestOther(host);
            if (other <= 0) return null;
            double remaining = item.Total > 0 ? item.Total - item.Received : double.MaxValue;
            double etaHere = remaining / item.Speed;
            double etaThere = remaining / other + 10;   // +10 s pentru conectare și reluare
            if (etaHere < 25) return null;              // aproape gata: nu schimbăm
            if (item.Speed < other / 3 && etaThere < etaHere / 2)
                return "prea lent (" + ProviderStats.FormatSpeed(item.Speed) + "); trec pe un server cu ~" + ProviderStats.FormatSpeed(other);
            if (item.Speed < 8 * 1024 && elapsed > 20)
                return "aproape oprit (" + ProviderStats.FormatSpeed(item.Speed) + "); încerc alt server";
            return null;
        }

        const string HtmlReason = "serverul a trimis o pagină web în loc de fișier";

        /// <summary>Linkurile de descărcare dintr-o pagină intermediară (butonul GET de pe LibGen, IPFS, fișiere directe).</summary>
        public static List<string> ExtractDownloadLinks(string html, string pageUrl)
        {
            var list = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html,
                         @"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*>([\s\S]{0,300}?)</a>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                string text = Html.Text(m.Groups[2].Value).Trim().ToLowerInvariant();
                if (href.StartsWith("#") || href.StartsWith("javascript:") || href.Contains("torrent") || href.StartsWith("magnet:")) continue;
                bool useful = href.Contains("get.php?") || href.Contains("/ipfs/") || href.Contains("/api/download?")
                              || System.Text.RegularExpressions.Regex.IsMatch(href, @"\.(pdf|epub|mobi|azw3?|djvu|fb2|cbz|cbr|zip|rar|7z|doc|docx|rtf|txt|chm)(\?|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                              || text == "get" || text == "download" || text == "descarcă" || text == "descarca";
                if (!useful) continue;
                string abs = Html.Resolve(pageUrl, href);
                if (abs != null && abs.StartsWith("http") && !list.Contains(abs)) list.Add(abs);
            }
            return list;
        }

        static string Validate(byte[] buf, int len, string mediaType, bool expectPdf)
        {
            string start = Encoding.ASCII.GetString(buf, 0, Math.Min(len, 512)).TrimStart().ToLowerInvariant();
            bool looksHtml = start.StartsWith("<!doctype html") || start.StartsWith("<html") || start.StartsWith("<head")
                             || (mediaType.Contains("html") && start.StartsWith("<"));
            if (looksHtml) return HtmlReason;
            if (expectPdf && !start.StartsWith("%pdf")) return "fișierul primit nu este PDF";
            return null;
        }
    }
}
