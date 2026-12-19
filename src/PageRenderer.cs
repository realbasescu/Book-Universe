#if !LINUX
// Windows: WebView2. Versiunea pentru Linux e în Linux/PageRenderer.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BookDownloader
{
    /// <summary>
    /// Browserul intern, ascuns: WebView2 (motorul Microsoft Edge), pentru paginile de căutare pe care o cerere HTTP simplă
    /// nu le poate citi: rezultatele aduse prin JavaScript sau verificarea automată „Un moment…” a site-ului. Pagina se încarcă
    /// exact ca în Edge (fără imagini, sunet și fonturi), se așteaptă să se liniștească și se citește HTML-ul final.
    /// O verificare care cere omului să rezolve ceva („nu sunt robot”) nu se ocolește: magazinul rămâne „blocat”, de deschis în browser.
    /// Tipurile WebView2 stau doar în RendererCore, ca aplicația să meargă (fără browser intern) și când lipsesc DLL-urile lui.
    /// </summary>
    public static class PageRenderer
    {
        static Control owner;
        static volatile bool failed;
        /// <summary>Câte pagini se încarcă în paralel (fiecare e un proces de randare Edge).</summary>
        public const int Slots = 5;

        public static bool Enabled { get { return owner != null && !failed && Environment.GetEnvironmentVariable("BOOKDOWNLOADER_NO_BROWSER") != "1"; } }

        /// <summary>Firul ferestrei principale: acolo trăiesc controalele WebView2.</summary>
        public static void Attach(Control ui) { owner = ui; }

        internal static void Fail() { failed = true; }

        /// <summary>
        /// Încarcă pagina și întoarce HTML-ul ei după ce JavaScript-ul a terminat. hints: cuvinte (fără diacritice, mici) care,
        /// odată apărute în pagină, arată că rezultatele s-au încărcat, ca să nu așteptăm degeaba.
        /// </summary>
        public static Task<HttpResult> Render(string url, IList<string> hints, CancellationToken ct, TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource<HttpResult>();
            if (!Enabled) { tcs.SetResult(new HttpResult { Error = "browserul intern nu e disponibil" }); return tcs.Task; }
            var job = new RenderJob { Url = url, Hints = (hints ?? new string[0]).Where(h => h.Length >= 3).ToArray(), Ct = ct, Timeout = timeout, Done = tcs };
            if (ct.CanBeCanceled) ct.Register(() => tcs.TrySetCanceled());
            try { owner.BeginInvoke((Action)(() => Enqueue(job))); }
            catch (Exception ex) { tcs.TrySetResult(new HttpResult { Error = ex.Message }); }
            return tcs.Task;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Enqueue(RenderJob job)
        {
            try { RendererCore.Enqueue(job); }
            catch (Exception ex) { failed = true; job.Done.TrySetResult(new HttpResult { Error = "browserul intern nu a pornit: " + ex.Message }); }
        }
    }

    class RenderJob
    {
        public string Url;
        public string[] Hints;
        public CancellationToken Ct;
        public TimeSpan Timeout;
        public TaskCompletionSource<HttpResult> Done;
    }

    /// <summary>Încărcătorul nativ WebView2 (o singură dată pe proces, pentru hartă și pentru browserul intern).</summary>
    static class WebView2Setup
    {
        static bool done;

        public static string DataDir
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DATA");
                if (!string.IsNullOrEmpty(custom)) return custom;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BookDownloader");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void PrepareLoader()
        {
            if (done) return;
            done = true;
            string appDir = Path.GetDirectoryName(Application.ExecutablePath);
            string arch = Environment.Is64BitProcess
                ? (string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64")
                : "x86";
            string loader = Path.Combine(appDir, "runtimes", "win-" + arch, "native");
            if (File.Exists(Path.Combine(loader, "WebView2Loader.dll"))) CoreWebView2Environment.SetLoaderDllFolderPath(loader);
        }
    }

    static class RendererCore
    {
        class Slot
        {
            public WebView2 View;
            public RenderJob Job;
            public int Status;
            public bool NavDone, Crashed;
        }

        class HostForm : Form
        {
            public HostForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-12000, -12000);   // în afara ecranului: pagina se randează normal, dar nu se vede
                Size = new Size(1280, 900);
                Text = "Book Downloader — browser intern";
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ExStyle |= 0x80 /* WS_EX_TOOLWINDOW */ | 0x08000000 /* WS_EX_NOACTIVATE */; return cp; }
            }
        }

        static HostForm host;
        static Task<CoreWebView2Environment> envTask;
        static readonly List<Slot> slots = new List<Slot>();
        static readonly Queue<RenderJob> queue = new Queue<RenderJob>();
        static int creating;

        public static void Enqueue(RenderJob job)
        {
            queue.Enqueue(job);
            Pump();
        }

        static async void Pump()
        {
            try
            {
                while (queue.Count > 0)
                {
                    var job = queue.Peek();
                    if (job.Done.Task.IsCompleted) { queue.Dequeue(); continue; }
                    var slot = slots.FirstOrDefault(s => s.Job == null);
                    if (slot == null)
                    {
                        if (slots.Count + creating >= PageRenderer.Slots) return;   // se reia când se eliberează unul
                        creating++;
                        try { slots.Add(await CreateSlot()); }
                        finally { creating--; }
                        continue;
                    }
                    queue.Dequeue();
                    Run(slot, job);
                }
            }
            catch (Exception ex)
            {
                PageRenderer.Fail();
                while (queue.Count > 0) queue.Dequeue().Done.TrySetResult(new HttpResult { Error = "browserul intern nu a pornit: " + ex.Message });
            }
        }

        static Task<CoreWebView2Environment> CreateEnvironment()
        {
            WebView2Setup.PrepareLoader();
            CoreWebView2Environment.GetAvailableBrowserVersionString();   // aruncă dacă lipsește runtime-ul
            // fără încetinirea ferestrelor ascunse (pagina e în afara ecranului, dar trebuie să ruleze normal)
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-features=CalculateNativeWinOcclusion --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows",
                Language = "ro-RO"
            };
            return CoreWebView2Environment.CreateAsync(null, Path.Combine(WebView2Setup.DataDir, "WebView2-shops"), options);
        }

        static async Task<Slot> CreateSlot()
        {
            if (host == null) { host = new HostForm(); host.Show(); }
            if (envTask == null) envTask = CreateEnvironment();
            var env = await envTask;
            var wv = new WebView2 { Location = Point.Empty, Size = host.ClientSize, DefaultBackgroundColor = Color.White };
            host.Controls.Add(wv);
            await wv.EnsureCoreWebView2Async(env);
            var c = wv.CoreWebView2;
            var slot = new Slot { View = wv };
            c.Settings.AreDefaultScriptDialogsEnabled = false;
            c.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("BOOKDOWNLOADER_DEVTOOLS") == "1";
            c.Settings.IsGeneralAutofillEnabled = false;
            c.Settings.IsPasswordAutosaveEnabled = false;
            c.IsMuted = true;
            // imaginile, sunetul și fonturile nu contează pentru rezultate: nu le descărcăm
            c.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
            c.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Media);
            c.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font);
            c.WebResourceRequested += (s, e) => { e.Response = env.CreateWebResourceResponse(null, 204, "No Content", ""); };
            c.NewWindowRequested += (s, e) => { e.Handled = true; };
            c.NavigationStarting += (s, e) =>
            {
                // doar pagini web (nu aplicații externe: mailto:, magnet:, intent:…)
                if (!(e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || e.Uri == "about:blank"))
                    e.Cancel = true;
            };
            c.NavigationCompleted += (s, e) => { slot.NavDone = true; if (e.HttpStatusCode > 0) slot.Status = e.HttpStatusCode; };
            c.ProcessFailed += (s, e) => { slot.Crashed = true; };
            c.DownloadStarting += (s, e) => { e.Cancel = true; };
            return slot;
        }

        // starea paginii: readyState, lungimea HTML-ului, titlul și dacă textul conține deja termenii căutați
        const string InfoJs = @"(function(h){{var d=document,b=d.body,t='';try{{t=(b?b.innerText:'')||'';}}catch(e){{}}
var f=t.normalize('NFD').replace(/[̀-ͯ]/g,'').toLowerCase(),n=0;for(var i=0;i<h.length;i++)if(f.indexOf(h[i])>=0)n++;
return [d.readyState,d.documentElement.outerHTML.length,d.title||'',n,t.length].join('\u0001');}})({0})";

        // HTML-ul paginii fără elementele invizibile (display:none, visibility:hidden): ce vede omul, nu variantele ascunse
        // ale cardurilor („Stoc epuizat” ascuns lângă „În stoc” vizibil). Scripturile și datele JSON-LD rămân.
        // Dacă pagina își ascunde tot conținutul până termină de încărcat (body ascuns, ecran de încărcare), rămâne
        // aproape nimic: atunci întoarcem HTML-ul întreg, ca să nu raportăm greșit „site-ul nu afișează nimic”.
        const string VisibleHtmlJs = @"(function(){var orig=document.documentElement.outerHTML,b=document.body,before=b?(b.textContent||'').length:0;if(b){var all=b.getElementsByTagName('*'),rm=[];
for(var i=0;i<all.length;i++){var e=all[i],t=e.tagName;if(t==='SCRIPT'||t==='STYLE'||t==='TEMPLATE'||t==='NOSCRIPT')continue;
var s=getComputedStyle(e);if(s.display==='none'||s.visibility==='hidden')rm.push(e);}
for(var j=0;j<rm.length;j++){var p=rm[j].parentNode;if(p&&p.contains(rm[j]))p.removeChild(rm[j]);}}
var after=b?(b.textContent||'').replace(/\s+/g,' ').length:0;if(after<400&&before>1500)return orig;
return document.documentElement.outerHTML;})()";

        static readonly System.Text.RegularExpressions.Regex ChallengeTitle = new System.Text.RegularExpressions.Regex(
            @"just a moment|un moment|attention required|checking your browser|verifying|verificare|pardon our interruption|please wait|one moment|bitte warten|ddos-guard|security check",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static async void Run(Slot slot, RenderJob job)
        {
            slot.Job = job;
            slot.NavDone = false;
            slot.Crashed = false;
            slot.Status = 0;
            var c = slot.View.CoreWebView2;
            var sw = Stopwatch.StartNew();
            var result = new HttpResult();
            string js = string.Format(InfoJs, new JavaScriptSerializer().Serialize(job.Hints));
            try
            {
                c.Navigate(job.Url);
                int lastLen = -1;
                long stableSince = 0;
                while (true)
                {
                    await Task.Delay(300);
                    if (job.Done.Task.IsCompleted) return;   // anulat
                    if (slot.Crashed) { result.Error = "pagina s-a blocat în browserul intern"; break; }
                    long t = sw.ElapsedMilliseconds;
                    bool timeUp = t > job.Timeout.TotalMilliseconds;
                    if (!slot.NavDone && t < 2500 && !timeUp) continue;
                    var p = (Decode(await c.ExecuteScriptAsync(js)) ?? "").Split('\u0001');
                    if (p.Length < 5) { if (timeUp) break; continue; }
                    int len; int.TryParse(p[1], out len);
                    int matched; int.TryParse(p[3], out matched);
                    int textLen; int.TryParse(p[4], out textLen);
                    bool challenge = ChallengeTitle.IsMatch(p[2]) && textLen < 1500;   // pagina de verificare, cu puțin text
                    if (lastLen < 0 || Math.Abs(len - lastLen) > Math.Max(200, lastLen / 100)) { lastLen = len; stableSince = t; }
                    long quiet = t - stableSince;
                    bool ready = p[0] != "loading" && !challenge && t >= 1500 &&
                                 (matched > 0 && matched >= Math.Min(2, job.Hints.Length) ? quiet >= 900 : quiet >= 2200);
                    if (ready || timeUp) break;
                }
                result.Body = Decode(await c.ExecuteScriptAsync(VisibleHtmlJs)) ?? "";
                result.FinalUrl = c.Source;
                result.Status = slot.Status == 0 || (slot.Status >= 200 && slot.Status < 300) ? (result.Body.Length > 0 ? 200 : 0) : slot.Status;
                if (result.Status == 0 && result.Error == null) result.Error = "pagina nu s-a încărcat";
            }
            catch (Exception ex) { result.Error = ex.Message; }
            finally
            {
                try { c.Stop(); } catch { }
                slot.Job = null;
                job.Done.TrySetResult(result);
                Pump();
            }
        }

        static string Decode(string json)
        {
            if (string.IsNullOrEmpty(json) || json == "null") return null;
            try { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<string>(json); }
            catch { return null; }
        }
    }
}
#endif
