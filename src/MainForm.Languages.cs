using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MetadataDetector;

namespace BookDownloader
{
    /// <summary>
    /// Limbile pentru detectarea datelor cărților: dicționarul (repară cuvintele rupte / greșite din OCR) și recunoașterea OCR (PDF-uri scanate).
    /// Recomandat: limba instalată în Windows (componente Microsoft). Rezervă: dicționare Hunspell (LibreOffice) și Tesseract OCR.
    /// </summary>
    public partial class MainForm
    {
        static string Mb(long bytes)
        {
            return (bytes / 1048576.0).ToString(bytes < 10 * 1048576L ? "0.0" : "0", new CultureInfo("ro-RO")) + " MB";
        }

        Card BuildLanguagesSettingsCard()
        {
            var c = new Card { Dock = DockStyle.Top, Height = S(150), Padding = new Padding(S(20), S(16), S(20), S(12)) };
            var t = SectionTitle(GGlobe, "Limbi pentru detectarea datelor cărților");
            var lbl = new Label
            {
                Dock = DockStyle.Top, Height = S(44), ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, UseMnemonic = false,
                Text = Platform.IsLinux
                    ? "Detectarea citește mai bine titlurile scanate dacă sistemul are limba cărții (dicționar Hunspell și OCR Tesseract). " +
                      "Aici vezi ce limbi are calculatorul și le poți adăuga: recomandat din pachetele distribuției, sau descărcate în folderul aplicației (gratuite, cu licențe libere)."
                    : "Detectarea citește mai bine titlurile scanate dacă Windows are limba cărții (dicționar și OCR). " +
                      "Aici vezi ce limbi are calculatorul și le poți adăuga: recomandat în Windows, iar dacă nu se poate, cu dicționare și OCR de rezervă (gratuite, cu licențe libere)."
            };
            var row = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface, WrapContents = false, Padding = new Padding(0, S(6), 0, 0) };
            var b = new NeonButton("Limbi, dicționare și OCR…", GGlobe, ButtonKind.Secondary);
            b.Click += (s, e) => OpenLanguagesDialog(null);
            row.Controls.Add(b);
            Stack(c, t, lbl, row);
            return c;
        }

        /// <summary>Instalează limbile în Windows (varianta recomandată): Windows cere permisiunea de administrator.</summary>
        async Task<bool> InstallLanguagesInWindows(IWin32Window owner, List<string> langs)
        {
            if (Platform.IsLinux) return await InstallLanguagesLinux(owner, langs);
            var tags = langs.Select(SpellLexicon.PreferredTag).Where(x => x != null).Distinct().ToList();
            if (tags.Count == 0) return false;
            string names = string.Join(", ", langs.Select(SpellLexicon.LanguageName));
            var ans = MessageBox.Show(owner,
                "Instalez în Windows limba: " + names + ".\n\n" +
                "Se adaugă doar componentele gratuite Microsoft „Tastare de bază” (dicționarul) și „Recunoaștere optică a caracterelor” (OCR), " +
                "descărcate prin Windows Update. Limba de afișare și tastatura nu se schimbă.\n\n" +
                "Windows îți va cere permisiunea de administrator; apoi se deschide o fereastră care arată instalarea (câteva minute).\n\n" +
                "Dacă nu ai drepturi de administrator, poți adăuga limba și din Setări → Oră și limbă → Limbă și regiune → Adăugați o limbă " +
                "(pe Windows 11 merge și fără administrator), sau poți folosi variantele de rezervă.\n\nContinui?",
                "Instalează limbile în Windows", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (ans != DialogResult.OK) return false;
            List<LanguagePacks.WinResult> res;
            try { res = await LanguagePacks.InstallWindowsLanguages(tags); }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Nu am putut porni instalarea:\n" + ex.Message, "Limbi Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (res == null)
            {
                MessageBox.Show(owner,
                    "Windows nu a primit permisiunea de administrator, deci nu s-a instalat nimic.\n\n" +
                    "Poți adăuga limba din Setări → Oră și limbă → Limbă și regiune, sau poți folosi dicționarele și OCR-ul de rezervă.",
                    "Limbi Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            SpellLexicon.Refresh();
            var lines = new List<string>();
            var noOcr = new List<string>();
            bool restart = false;
            foreach (var tag in tags)
            {
                string lang = tag.Split('-')[0];
                string name = SpellLexicon.LanguageName(lang);
                var b = res.FirstOrDefault(r => r.Tag == tag && r.Kind == "Basic");
                var o = res.FirstOrDefault(r => r.Tag == tag && r.Kind == "OCR");
                Func<LanguagePacks.WinResult, string> st = r => r == null ? "nu se știe" : r.State == "ok" ? "era instalat" : r.State == "installed" ? "instalat" :
                    r.State == "absent" ? "Windows nu îl oferă" : "eroare" + (string.IsNullOrEmpty(r.Detail) ? "" : " (" + r.Detail + ")");
                lines.Add("• " + name + ": dicționar — " + st(b) + "; OCR — " + st(o));
                if (o != null && o.State == "absent") noOcr.Add(lang);
                if ((b != null && b.Restart) || (o != null && o.Restart)) restart = true;
            }
            string msg = (lines.Count > 0 ? string.Join("\n", lines) : "Instalarea s-a încheiat.") +
                (noOcr.Count > 0 ? "\n\nWindows nu are OCR pentru: " + string.Join(", ", noOcr.Select(SpellLexicon.LanguageName)) +
                    ". Pentru PDF-urile scanate în aceste limbi poți descărca Tesseract OCR (rezerva)." : "") +
                (restart ? "\n\nWindows cere repornirea calculatorului ca să termine instalarea." : "");
            MessageBox.Show(owner, msg, "Limbi Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        /// <summary>
        /// Linux (varianta recomandată): Tesseract, Poppler, limbile OCR și dicționarele din pachetele distribuției (pkexec cere parola);
        /// ce nu are distribuția se descarcă apoi în folderul aplicației (aceleași fișiere oficiale, verificate).
        /// </summary>
        async Task<bool> InstallLanguagesLinux(IWin32Window owner, List<string> langs)
        {
            string names = string.Join(", ", langs.Select(SpellLexicon.LanguageName));
            if (!LinuxPackages.CanInstall)
            {
                MessageBox.Show(owner, "Nu pot instala pachete pe această distribuție (lipsește pkexec sau managerul de pachete nu e cunoscut).\n\n" +
                    "Folosește „Descarcă rezervele” (fără parolă) sau instalează din magazinul de aplicații: tesseract, poppler și limbile lui Tesseract.",
                    "Limbi", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var pkgs = new List<string>();
            await Task.Run(() =>
            {
                if (!TesseractOcr.Installed) pkgs.AddRange(LinuxPackages.Packages("tesseract"));
                if (!LinuxPdf.Available) pkgs.AddRange(LinuxPackages.Packages("poppler"));
                foreach (var l in langs)
                {
                    string tp = TesseractOcr.Has(l) ? null : LinuxPackages.TessLanguagePackage(TesseractOcr.CodeFor(l));
                    if (tp != null && LinuxPackages.Exists(tp)) pkgs.Add(tp);
                    if (SpellLexicon.SystemDictionary(l) == null && LinuxPackages.Detect() == LinuxPackages.Manager.Apt)
                    {
                        string tag = (SpellLexicon.PreferredTag(l) ?? l).ToLowerInvariant();
                        foreach (var hp in new[] { "hunspell-" + l, "hunspell-" + tag })
                            if (LinuxPackages.Exists(hp)) { pkgs.Add(hp); break; }
                    }
                }
            });
            pkgs = pkgs.Distinct().ToList();
            var ans = MessageBox.Show(owner,
                "Instalez limba: " + names + ".\n\n" +
                (pkgs.Count > 0
                    ? "Din depozitele distribuției (" + Platform.DistroName + "): " + string.Join(", ", pkgs) + ".\nSistemul îți va cere parola de administrator.\n\n"
                    : "Distribuția nu are pachete noi de instalat pentru aceste limbi.\n\n") +
                "Ce nu are distribuția (dicționare LibreOffice, limbi Tesseract tessdata_fast) se descarcă apoi în folderul aplicației, din sursele oficiale, verificate cu amprenta publicată.\n\nContinui?",
                "Instalează din sistem", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (ans != DialogResult.OK) return false;
            var problems = new List<string>();
            if (pkgs.Count > 0)
            {
                string err = await LinuxPackages.Install(pkgs, null, CancellationToken.None);
                TesseractOcr.Refresh();
                if (err != null) problems.Add("pachete: " + err);
            }
            foreach (var l in langs)
            {
                if (SpellLexicon.SystemDictionary(l) == null && !LanguagePacks.DictInstalled(l) && LanguagePacks.HasDictPack(l))
                {
                    try { await Task.Run(() => LanguagePacks.DownloadDictionary(l, null, CancellationToken.None)); }
                    catch (Exception ex) { problems.Add("dicționar " + SpellLexicon.LanguageName(l) + ": " + ex.Message); }
                }
                if (TesseractOcr.Installed && !TesseractOcr.Has(l) && LanguagePacks.HasTessPack(l))
                {
                    try { await Task.Run(() => LanguagePacks.DownloadTessLanguage(l, null, CancellationToken.None)); }
                    catch (Exception ex) { problems.Add("OCR " + SpellLexicon.LanguageName(l) + ": " + ex.Message); }
                }
            }
            SpellLexicon.Refresh();
            SpellLexicon.ForgetExtra(null);
            var lines = langs.Select(l => "• " + SpellLexicon.LanguageName(l) + ": dicționar — " + (SpellLexicon.ExtraHas(l) ? "da" : "nu") +
                                          "; OCR — " + (TesseractOcr.Has(l) ? "da" : "nu")).ToList();
            MessageBox.Show(owner, string.Join("\n", lines) + (problems.Count > 0 ? "\n\nProbleme: " + string.Join("; ", problems) : ""),
                "Limbi", MessageBoxButtons.OK, problems.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            return true;
        }

        static void OpenWindowsLanguageSettings()
        {
            try { Process.Start("ms-settings:regionlanguage"); }
            catch { try { Process.Start("control.exe", "/name Microsoft.Language"); } catch { } }
        }

        const string LicenseText =
            "Variantele de rezervă sunt programe și date libere, descărcate doar la cererea ta, din sursele oficiale, " +
            "fiecare verificat cu amprenta publicată (SHA-256 / SHA-1):\n\n" +
            "• Dicționare Hunspell — proiectul LibreOffice (github.com/LibreOffice/dictionaries). Fiecare dicționar are autorii și licența lui " +
            "(GPL, LGPL, MPL, BSD sau CC BY, după limbă); fișierele sunt copiate nemodificate, împreună cu README-urile, licențele și sursa, " +
            "în release-ul „" + LanguagePacks.DictTag + "” al aplicației.\n\n" +
            "• Tesseract OCR " + LanguagePacks.TessVersion + " — github.com/tesseract-ocr/tesseract, licență Apache 2.0; instalatorul Windows e construit de " +
            "UB Mannheim și publicat de proiectul Tesseract. Se instalează doar pentru utilizatorul tău, în folderul aplicației, cu dezinstalare proprie.\n\n" +
            "• Fișierele de limbă Tesseract — github.com/tesseract-ocr/tessdata_fast, licență Apache 2.0.\n\n" +
            "• Varianta recomandată, limbile Windows, folosește doar componente Microsoft din Windows Update.\n\n" +
            "Toate se folosesc fără nicio garanție, conform licențelor lor.";

        const string LicenseTextLinux =
            "Pe Linux, aplicația folosește programe și date libere:\n\n" +
            "• Tesseract OCR (Apache 2.0) și Poppler (GPL), din depozitele distribuției tale, instalate cu managerul ei de pachete.\n\n" +
            "• Dicționare Hunspell — din distribuție (pachetele hunspell-…) sau, la cerere, cele ale proiectului LibreOffice " +
            "(github.com/LibreOffice/dictionaries), copiate nemodificate, cu README-urile, licențele (GPL, LGPL, MPL, BSD sau CC BY, după limbă) și sursa, " +
            "în release-ul „" + LanguagePacks.DictTag + "” al aplicației.\n\n" +
            "• Fișierele de limbă Tesseract — din distribuție sau din github.com/tesseract-ocr/tessdata_fast (Apache 2.0).\n\n" +
            "Fișierele descărcate de aplicație sunt verificate cu amprenta publicată (SHA-256 / SHA-1) și stau în folderul aplicației.\n\n" +
            "Toate se folosesc fără nicio garanție, conform licențelor lor.";

        /// <summary>Fereastra cu limbile: ce are Windows, ce rezerve sunt descărcate; instalare / descărcare / ștergere.</summary>
        void OpenLanguagesDialog(IEnumerable<string> focus)
        {
            var focusList = (focus ?? new string[0]).Where(SpellLexicon.KnownLanguage).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            using (var f = new Form
            {
                Text = "Limbi pentru detectarea datelor cărților",
                ClientSize = new Size(S(780), S(600)),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false,
                BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.UI,
                Padding = new Padding(S(20))
            })
            {
                f.HandleCreated += (s, ev) => Theme.DarkTitleBar(f);
                var intro = new Label
                {
                    Dock = DockStyle.Top, Height = S(110), ForeColor = Theme.TextSoft, BackColor = Theme.Bg, UseMnemonic = false,
                    Text = Platform.IsLinux
                        ? "Dicționarul limbii repară titlurile scanate (cuvinte rupte, diacritice, litere greșite), iar OCR-ul (Tesseract) citește PDF-urile scanate.\n\n" +
                          "Recomandat: „Instalează din sistem” (pachetele distribuției; sistemul cere parola de administrator). " +
                          "Fără parolă: „Descarcă rezervele” (dicționare LibreOffice și limbi Tesseract, în folderul aplicației; Tesseract însuși vine din distribuție). " +
                          "Selectează limbile din listă (Ctrl+clic pentru mai multe), apoi alege o acțiune."
                        : "Dicționarul limbii repară titlurile scanate (cuvinte rupte, diacritice, litere greșite), iar OCR-ul citește PDF-urile scanate.\n\n" +
                          "Recomandat: instalează limba în Windows (gratuit, componente Microsoft, cea mai bună recunoaștere). " +
                          "Dacă nu se poate (fără drepturi de administrator, calculator de serviciu), descarcă rezervele: dicționare LibreOffice și Tesseract OCR. " +
                          "Selectează limbile din listă (Ctrl+clic pentru mai multe), apoi alege o acțiune."
                };
                var lv = new DarkListView { Dock = DockStyle.Fill, FillColumn = 0, MultiSelect = true };
                lv.AddColumn("Limba", 220, 140, 400, DarkListView.ColKind.Text);
                lv.AddColumn("Dicționar", 170, 120, 220, DarkListView.ColKind.Pill);
                lv.AddColumn("OCR (PDF scanate)", 190, 130, 240, DarkListView.ColKind.Pill);

                HashSet<string> winOcr = null;   // null = încă se află
                Func<string, string> dictState = l => SpellLexicon.WindowsHas(l) ? "Windows" : Platform.IsLinux && SpellLexicon.SystemDictionary(l) != null ? "Sistem"
                    : LanguagePacks.DictInstalled(l) ? "Rezervă" : LanguagePacks.HasDictPack(l) ? "Lipsește" : "Indisponibil";
                Func<string, string> ocrState = l =>
                {
                    if (winOcr == null) return "Verific…";
                    if (Platform.IsLinux && winOcr.Contains(l)) return TesseractOcr.FromSystem(l) ? "Sistem" : "Tesseract";
                    if (winOcr.Contains(l)) return "Windows";
                    if (TesseractOcr.Has(l)) return "Tesseract";
                    return LanguagePacks.HasTessPack(l) ? "Lipsește" : "Indisponibil";
                };
                Func<string, Color> stateColor = st => st == "Windows" || st == "Sistem" ? Theme.Success : st == "Rezervă" || st == "Tesseract" ? Theme.Accent
                    : st == "Lipsește" ? Theme.Warning : Theme.Muted;

                var order = focusList.Concat(SpellLexicon.Languages.Where(l => !focusList.Contains(l, StringComparer.OrdinalIgnoreCase))).ToList();
                Action fill = () =>
                {
                    var sel = new HashSet<string>(lv.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag));
                    if (lv.Items.Count == 0 && sel.Count == 0) foreach (var l in focusList) sel.Add(l);
                    lv.BeginUpdate();
                    lv.Items.Clear();
                    foreach (var l in order)
                    {
                        string name = SpellLexicon.LanguageName(l);
                        name = name.Length > 0 ? char.ToUpper(name[0]) + name.Substring(1) : l;
                        var it = new ListViewItem(new[] { name, dictState(l), ocrState(l) }) { Tag = l };
                        lv.Items.Add(it);
                        if (sel.Contains(l)) it.Selected = true;
                    }
                    lv.EndUpdate();
                };
                lv.MeasureCellText = (it, col) => col < it.SubItems.Count ? it.SubItems[col].Text : "";
                lv.CustomCell = e =>
                {
                    if (e.ColumnIndex == 0) return false;
                    string st = e.SubItem.Text;
                    DarkListView.Pill(e.Graphics, e.Bounds, st, stateColor(st));
                    return true;
                };

                var lblStatus = new Label { Dock = DockStyle.Bottom, Height = S(40), ForeColor = Theme.TextSoft, BackColor = Theme.Bg, Font = Theme.Small, UseMnemonic = false, Text = "" };
                var row1 = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), BackColor = Theme.Bg, WrapContents = false, Padding = new Padding(0, S(8), 0, 0) };
                var row2 = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), BackColor = Theme.Bg, WrapContents = false, Padding = new Padding(0, S(6), 0, 0) };
                var bWin = new NeonButton(Platform.IsLinux ? "Instalează din sistem (recomandat)" : "Instalează în Windows (recomandat)", GCheck, ButtonKind.Primary) { Margin = new Padding(0, 0, S(8), 0) };
                var bSettings = new NeonButton("Setările de limbă Windows", GOpen, ButtonKind.Secondary) { Margin = new Padding(0, 0, S(8), 0), Visible = Platform.IsWindows };
                var bFallback = new NeonButton("Descarcă rezervele", GDownload, ButtonKind.Secondary) { Margin = new Padding(0, 0, S(8), 0) };
                var bDelete = new NeonButton("Șterge rezervele", GClear, ButtonKind.Ghost) { Margin = new Padding(0, 0, S(8), 0) };
                var bLic = new NeonButton("Licențe și surse", GInfo, ButtonKind.Ghost) { Margin = new Padding(0, 0, S(8), 0) };
                var bClose = new NeonButton("Închide", null, ButtonKind.Secondary) { Margin = new Padding(0) };
                row1.Controls.AddRange(new Control[] { bWin, bSettings });
                row2.Controls.AddRange(new Control[] { bFallback, bDelete, bLic, bClose });

                CancellationTokenSource cts = null;
                Action<bool> busy = on =>
                {
                    bWin.Enabled = bSettings.Enabled = bFallback.Enabled = bDelete.Enabled = !on;
                    bClose.Text = on ? "Oprește" : "Închide";
                    bClose.Fit();
                };
                Func<List<string>> selected = () =>
                {
                    var l = lv.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();
                    if (l.Count == 0)
                    {
                        lblStatus.Text = "Selectează întâi una sau mai multe limbi din listă.";
                        lblStatus.ForeColor = Theme.Warning;
                    }
                    return l;
                };
                Action refreshOcr = () =>
                {
                    winOcr = null;
                    fill();
                    Task.Run(() =>
                    {
                        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        try
                        {
                            using (var w = new WinRtPdfOcrWorker())
                                foreach (var tag in w.RecognizerLanguages()) set.Add(tag.Split('-')[0]);
                        }
                        catch { }
                        return set;
                    }).ContinueWith(t =>
                    {
                        if (f.IsDisposed) return;
                        try { f.BeginInvoke((Action)(() => { winOcr = t.Result; fill(); })); } catch { }
                    });
                };

                bSettings.Click += (s, e) => OpenWindowsLanguageSettings();
                bLic.Click += (s, e) =>
                {
                    var r = MessageBox.Show(f, (Platform.IsLinux ? LicenseTextLinux : LicenseText) + (Directory.Exists(LanguagePacks.Root) ? "\n\nDeschid folderul cu fișierele descărcate (și licențele lor)?" : ""),
                        "Licențe și surse", Directory.Exists(LanguagePacks.Root) ? MessageBoxButtons.YesNo : MessageBoxButtons.OK, MessageBoxIcon.Information);
                    if (r == DialogResult.Yes) OpenUrl(LanguagePacks.Root);
                };
                bClose.Click += (s, e) =>
                {
                    if (cts != null) { cts.Cancel(); lblStatus.Text = "Opresc…"; }
                    else f.Close();
                };
                f.FormClosing += (s, e) => { if (cts != null) cts.Cancel(); };

                bWin.Click += async (s, e) =>
                {
                    var langs = selected();
                    if (langs.Count == 0) return;
                    busy(true);
                    try
                    {
                        if (await InstallLanguagesInWindows(f, langs))
                        {
                            lblStatus.ForeColor = Theme.TextSoft;
                            lblStatus.Text = Platform.IsLinux ? "Am verificat din nou limbile sistemului." : "Am verificat din nou limbile Windows.";
                            refreshOcr();
                        }
                    }
                    finally { busy(false); }
                };

                bFallback.Click += async (s, e) =>
                {
                    var langs = selected();
                    if (langs.Count == 0) return;
                    if (winOcr == null) { lblStatus.Text = Platform.IsLinux ? "Aștept să aflu limbile Tesseract…" : "Aștept să aflu limbile OCR ale Windows…"; return; }
                    var dicts = langs.Where(l => !SpellLexicon.WindowsHas(l) && !LanguagePacks.DictInstalled(l) && LanguagePacks.HasDictPack(l) &&
                                                 !(Platform.IsLinux && SpellLexicon.SystemDictionary(l) != null)).ToList();
                    var ocrs = langs.Where(l => !winOcr.Contains(l) && !TesseractOcr.Has(l) && LanguagePacks.HasTessPack(l)).ToList();
                    bool needTess = ocrs.Count > 0 && !TesseractOcr.Installed;
                    if (dicts.Count == 0 && ocrs.Count == 0)
                    {
                        lblStatus.ForeColor = Theme.TextSoft;
                        lblStatus.Text = "Limbile alese au deja dicționar și OCR (sau nu există rezervă pentru ele).";
                        return;
                    }
                    long total = dicts.Sum(l => LanguagePacks.DictSize(l)) + ocrs.Sum(l => LanguagePacks.TessDataSize(l)) + (needTess && Platform.IsWindows ? LanguagePacks.TessSize : 0);
                    var parts = new List<string>();
                    if (dicts.Count > 0) parts.Add("• Dicționare (LibreOffice, licențe libere): " + string.Join(", ", dicts.Select(SpellLexicon.LanguageName)));
                    if (needTess) parts.Add(Platform.IsLinux
                        ? "• Tesseract OCR și Poppler, din depozitele distribuției (Apache 2.0 / GPL; sistemul cere parola de administrator)"
                        : "• Tesseract OCR " + LanguagePacks.TessVersion + " (Apache 2.0, " + Mb(LanguagePacks.TessSize) + "; ocupă ~110 MB pe disc)");
                    if (ocrs.Count > 0) parts.Add("• Limbi OCR Tesseract (Apache 2.0): " + string.Join(", ", ocrs.Select(SpellLexicon.LanguageName)));
                    var ok = MessageBox.Show(f,
                        "Descarc (" + Mb(total) + " în total):\n\n" + string.Join("\n", parts) + "\n\n" +
                        "Sursele: release-ul „" + LanguagePacks.DictTag + "” al aplicației pe GitHub (dicționarele LibreOffice, nemodificate) și " +
                        "github.com/tesseract-ocr (Tesseract și fișierele de limbă). Fiecare fișier e verificat cu amprenta publicată.\n\n" +
                        (Platform.IsLinux ? "Continui?" : "Recomandarea rămâne instalarea limbii în Windows, dacă poți. Continui?"),
                        "Descarcă rezervele", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                    if (ok != DialogResult.OK) return;
                    cts = new CancellationTokenSource();
                    var ct = cts.Token;
                    busy(true);
                    lblStatus.ForeColor = Theme.TextSoft;
                    var errors = new List<string>();
                    Action<string> say = txt => { try { f.BeginInvoke((Action)(() => lblStatus.Text = txt)); } catch { } };
                    Func<string, Action<long, long>> prog = what => (got, tot) => say(what + ": " + Mb(got) + (tot > 0 ? " din " + Mb(tot) : ""));
                    try
                    {
                        foreach (var l in dicts)
                        {
                            ct.ThrowIfCancellationRequested();
                            try { await Task.Run(() => LanguagePacks.DownloadDictionary(l, prog("Dicționar " + SpellLexicon.LanguageName(l)), ct)); }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { errors.Add("dicționar " + SpellLexicon.LanguageName(l) + ": " + ex.Message); }
                            fill();
                        }
                        if (ocrs.Count > 0)
                        {
                            bool tessOk = TesseractOcr.Installed;
                            if (!tessOk)
                            {
                                try
                                {
                                    await Task.Run(() => LanguagePacks.InstallTesseract(prog("Tesseract OCR"), say, ct));
                                    tessOk = true;
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { errors.Add("Tesseract: " + ex.Message); }
                            }
                            if (tessOk)
                                foreach (var l in ocrs)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    try { await Task.Run(() => LanguagePacks.DownloadTessLanguage(l, prog("OCR " + SpellLexicon.LanguageName(l)), ct)); }
                                    catch (OperationCanceledException) { throw; }
                                    catch (Exception ex) { errors.Add("OCR " + SpellLexicon.LanguageName(l) + ": " + ex.Message); }
                                    fill();
                                }
                        }
                        lblStatus.ForeColor = errors.Count > 0 ? Theme.Warning : Theme.Success;
                        lblStatus.Text = errors.Count > 0 ? "Unele nu s-au descărcat: " + string.Join("; ", errors) : "Gata: rezervele sunt instalate și se folosesc la următoarea detecție.";
                    }
                    catch (OperationCanceledException)
                    {
                        lblStatus.ForeColor = Theme.TextSoft;
                        lblStatus.Text = "Descărcarea a fost oprită.";
                    }
                    finally
                    {
                        if (cts != null) { cts.Dispose(); cts = null; }
                        if (!f.IsDisposed) { busy(false); fill(); }
                    }
                };

                bDelete.Click += async (s, e) =>
                {
                    var langs = selected();
                    if (langs.Count == 0) return;
                    var dicts = langs.Where(LanguagePacks.DictInstalled).ToList();
                    var ocrs = langs.Where(l => TesseractOcr.Has(l) && l != "en" && !TesseractOcr.FromSystem(l)).ToList();
                    if (dicts.Count == 0 && ocrs.Count == 0)
                    {
                        lblStatus.ForeColor = Theme.TextSoft;
                        lblStatus.Text = "Limbile alese nu au rezerve descărcate.";
                        return;
                    }
                    if (MessageBox.Show(f, "Șterg rezervele descărcate pentru: " + string.Join(", ", langs.Where(l => dicts.Contains(l) || ocrs.Contains(l)).Select(SpellLexicon.LanguageName)) +
                        "?\nLe poți descărca din nou oricând.", "Șterge rezervele", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    foreach (var l in dicts) { try { LanguagePacks.DeleteDictionary(l); } catch { } }
                    foreach (var l in ocrs)
                    {
                        try { File.Delete(Path.Combine(TesseractOcr.DataDir, TesseractOcr.CodeFor(l) + ".traineddata")); } catch { }
                    }
                    if (Platform.IsLinux) TesseractOcr.Refresh();
                    if (Platform.IsWindows && TesseractOcr.Installed && TesseractOcr.InstalledLanguages().All(l => l == "en") &&
                        MessageBox.Show(f, "Tesseract nu mai are alte limbi în afară de engleză. Îl dezinstalez de tot (" + Mb(LanguagePacks.TessDiskSize()) + ")?",
                            "Tesseract OCR", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        busy(true);
                        lblStatus.Text = "Dezinstalez Tesseract…";
                        try { await LanguagePacks.UninstallTesseract(); } finally { busy(false); }
                    }
                    lblStatus.ForeColor = Theme.TextSoft;
                    lblStatus.Text = "Rezervele alese au fost șterse.";
                    fill();
                };

                Stack(f, intro, Gap(DockStyle.Top, 6), lblStatus, row2, row1, lv);
                f.Shown += (s, e) =>
                {
                    refreshOcr();
                    if (lv.SelectedItems.Count > 0) lv.SelectedItems[0].EnsureVisible();
                };
                f.ShowDialog(this);
            }
        }
    }
}
