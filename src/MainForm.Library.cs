using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Biblioteca personală în pagina Descărcări și în Setări:
    /// detectarea fișierelor din browser sau adăugate manual, sortarea și reorganizarea automată reversibilă.
    /// </summary>
    public partial class MainForm
    {
        readonly LibraryFolderWatcher libraryWatcher = new LibraryFolderWatcher();
        readonly BrowserWatch browserWatch = new BrowserWatch();

        // Controale biblioteca personală (pagina Descărcări)
        InputBox txtLibSearch;
        DarkCombo cmbLibFilter, cmbLibDateFilter, cmbLibSort, cmbLibSearchMode, cmbLibTheme, cmbLibGroup;
        bool syncingThemes;
        static readonly string[] GroupKeys = new[] { "author", "folder", "none" };
        static readonly string[] GroupLabels = new[] { "Pe autori", "Pe foldere", "Fără grupare" };
        NeonButton btnLibOrg, btnLibRevert, btnLibScan, btnScanPc, btnLibDetect, btnLibExportXlsx;
        Label lblLibSummary;
        int libSortCol = -1;
        bool libSortAsc = true;
        bool syncingOrg, syncingSort;

        static readonly string[] SortKeys = new[] { "date_desc", "date_asc", "org", "title", "author", "size" };
        static readonly string[] SortLabels = new[] { "Cele mai noi întâi", "Cele mai vechi întâi", "După organizare", "Titlu (A–Z)", "Autor (A–Z)", "Mărime (mare→mic)" };

        // Controale biblioteca personală și browser (pagina Setări)
        ToggleSwitch chkWatchBrowser, chkMoveBrowser, chkOrganizeLib;
        InputBox txtBrowserFolder;
        NeonButton btnSettingsOrg, btnSettingsRevert, btnSettingsScanPc;
        OrgPreviewMini orgSettingsPreview;
        Label lblSettingsOrgTitle;

        // ================================================================ panoul de organizare din Descărcări

        Panel BuildLibraryBar()
        {
            var card = new Card { Dock = DockStyle.Top, Height = S(112), Padding = new Padding(S(16), S(12), S(16), S(10)) };

            var row1 = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Surface };
            txtLibSearch = new InputBox(GSearch, false) { Dock = DockStyle.Fill, Height = S(36) };
            Theme.Cue(txtLibSearch.Box, "Caută în bibliotecă (titlu, autor, revistă, format…)");
            txtLibSearch.Box.TextChanged += (s, e) => RebuildLibraryList();
            EscClears(txtLibSearch, () => { txtLibSearch.Text = ""; RebuildLibraryList(); });

            // modul căutării: după titlu/autor sau tematic (subiecte, CDU, titlu, serie, prin tezaurul de teme)
            cmbLibSearchMode = Combo(new[] { "Titlu și autor", "Tematic" }, 136);
            cmbLibSearchMode.Height = S(36);
            cmbLibSearchMode.SelectedIndexChanged += (s, e) =>
            {
                Theme.Cue(txtLibSearch.Box, cmbLibSearchMode.SelectedIndex == 1
                    ? "Caută după temă (ex.: etică, conștiință, timp, teologie, roman…)"
                    : "Caută în bibliotecă (titlu, autor, revistă, format…)");
                txtLibSearch.Box.Invalidate();
                RebuildLibraryList();
            };
            var modeWrap = new Panel { Dock = DockStyle.Left, Width = cmbLibSearchMode.Width, Height = S(36), BackColor = Theme.Surface };
            cmbLibSearchMode.Dock = DockStyle.Fill;
            modeWrap.Controls.Add(cmbLibSearchMode);

            cmbLibFilter = Combo(new[] { "Toate lucrările", "Doar cărți", "Doar articole", "Descărcate în browser", "Adăugate manual", "Convertite" }, 182);
            cmbLibFilter.Height = S(36);
            cmbLibFilter.SelectedIndexChanged += (s, e) => RebuildLibraryList();
            var filterWrap = new Panel { Dock = DockStyle.Right, Width = cmbLibFilter.Width, Height = S(36), BackColor = Theme.Surface };
            cmbLibFilter.Dock = DockStyle.Fill;
            filterWrap.Controls.Add(cmbLibFilter);

            cmbLibDateFilter = Combo(new[] { "Oricând", "Astăzi", "Ultimele 7 zile", "Ultimele 30 de zile", "Anul acesta" }, 144);
            cmbLibDateFilter.Height = S(36);
            cmbLibDateFilter.SelectedIndexChanged += (s, e) => RebuildLibraryList();
            var dateWrap = new Panel { Dock = DockStyle.Right, Width = cmbLibDateFilter.Width, Height = S(36), BackColor = Theme.Surface };
            cmbLibDateFilter.Dock = DockStyle.Fill;
            dateWrap.Controls.Add(cmbLibDateFilter);

            btnLibScan = new NeonButton("Scanează folderul", GRefresh, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(34) };
            btnLibScan.Click += (s, e) => ScanLibraryNow(true);
            Stack(row1, modeWrap, Gap(DockStyle.Left, 8), btnLibScan, Gap(DockStyle.Right, 8), dateWrap, Gap(DockStyle.Right, 8), filterWrap, Gap(DockStyle.Right, 10), txtLibSearch);

            var row2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Surface, WrapContents = true, Padding = new Padding(0, S(10), 0, 0)
            };
            var lblSort = Caption("Ordonare");
            lblSort.Margin = new Padding(0, S(8), S(6), S(4));
            cmbLibSort = Combo(SortLabels, 166);
            cmbLibSort.Height = S(32);
            cmbLibSort.Margin = new Padding(0, 0, S(12), S(4));
            int sortIdx = Array.IndexOf(SortKeys, settings.LibrarySort);
            cmbLibSort.SelectedIndex = sortIdx >= 0 ? sortIdx : 0;
            cmbLibSort.SelectedIndexChanged += (s, e) =>
            {
                if (syncingSort) return;
                int i = cmbLibSort.SelectedIndex;
                if (i >= 0 && i < SortKeys.Length)
                {
                    libSortCol = -1;
                    settings.LibrarySort = SortKeys[i];
                    settings.Save();
                    RebuildLibraryList();
                }
            };

            var lblGroup = Caption("Grupare");
            lblGroup.Margin = new Padding(0, S(8), S(6), S(4));
            cmbLibGroup = Combo(GroupLabels, 128);
            cmbLibGroup.Height = S(32);
            cmbLibGroup.Margin = new Padding(0, 0, S(12), S(4));
            int grpIdx = Array.IndexOf(GroupKeys, settings.LibraryGroup);
            cmbLibGroup.SelectedIndex = grpIdx >= 0 ? grpIdx : 0;
            cmbLibGroup.SelectedIndexChanged += (s, e) =>
            {
                int i = cmbLibGroup.SelectedIndex;
                if (i < 0 || i >= GroupKeys.Length) return;
                settings.LibraryGroup = GroupKeys[i];
                settings.Save();
                RebuildLibraryList();
            };

            var lblTheme = Caption("Temă");
            lblTheme.Margin = new Padding(0, S(8), S(6), S(4));
            cmbLibTheme = Combo(new[] { "Toate temele" }.Concat(LibraryThemes.All.Select(t => t.Name)), 250);
            cmbLibTheme.Height = S(32);
            cmbLibTheme.Margin = new Padding(0, 0, S(12), S(4));
            cmbLibTheme.SelectedIndex = 0;
            cmbLibTheme.SelectedIndexChanged += (s, e) => { if (!syncingThemes) RebuildLibraryList(); };

            var lblOrg = Caption("Organizare");
            lblOrg.Margin = new Padding(0, S(8), S(8), S(4));
            btnLibOrg = new NeonButton(LibraryOrganizer.Find(settings.LibraryOrganization).Name + "  ▾", GFolder, ButtonKind.Secondary)
            {
                Height = S(32),
                Margin = new Padding(0, 0, S(8), S(4))
            };
            btnLibOrg.Click += (s, e) => OpenVisualOrgPicker();

            btnLibRevert = new NeonButton("Revino la starea inițială", GRefresh, ButtonKind.Ghost) { Height = S(30), Margin = new Padding(0, 0, S(8), S(4)) };
            btnLibRevert.Visible = settings.LibraryOrganization != "none";
            btnLibRevert.Click += (s, e) => ApplyLibraryOrganization("none");

            btnScanPc = new NeonButton("Caută cărți în tot computerul", GSearch, ButtonKind.Primary)
            {
                Height = S(34),
                Spotlight = true,
                Margin = new Padding(0, 0, S(8), S(4))
            };
            btnScanPc.Click += (s, e) => OpenPcScanDialog();

            btnLibDetect = new NeonButton("Detectează metadate", GEye, ButtonKind.Secondary)
            {
                Height = S(32),
                Margin = new Padding(0, 0, S(8), S(4))
            };
            btnLibDetect.Click += (s, e) => OpenMetadataDetectDialog(false);

            btnLibExportXlsx = new NeonButton("Exportă Excel (.xlsx)", GSave, ButtonKind.Secondary)
            {
                Height = S(32),
                Margin = new Padding(0, 0, S(10), S(4))
            };
            btnLibExportXlsx.Click += (s, e) => ExportLibraryToXlsx();

            closeTips.SetToolTip(cmbLibDateFilter, "Filtrează lucrările după data adăugării în bibliotecă.");
            closeTips.SetToolTip(cmbLibSort, "Alege ordinea rândurilor (implicit: cele mai noi adăugate apar primele sus).");
            closeTips.SetToolTip(btnScanPc, "Scanează Desktop, Documente, Downloads sau discurile alese pentru a importa cărți și articole în bibliotecă.");
            closeTips.SetToolTip(btnLibDetect, "Citește primele pagini (inclusiv OCR la scanări), verifică online și propune/aplică titlul, autorul, anul și numărul de pagini.");
            closeTips.SetToolTip(btnLibExportXlsx, "Exportă catalogul bibliotecii într-un fișier Excel (.xlsx) cu toate câmpurile bibliografice detectate.");

            lblLibSummary = new Label
            {
                AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Surface,
                UseMnemonic = false, Margin = new Padding(S(4), S(8), 0, S(4))
            };
            closeTips.SetToolTip(cmbLibGroup, "Grupează lucrările sub un antet cu numele autorului (sau al folderului). Clic pe antet pentru a restrânge sau extinde grupul.");
            closeTips.SetToolTip(cmbLibTheme, "Arată doar lucrările dintr-o temă (după subiectele detectate, CDU, titlu și serie). Între paranteze: câte lucrări are tema.");
            closeTips.SetToolTip(cmbLibSearchMode, "„Tematic”: caută după subiect, nu doar după cuvintele din titlu (ex.: „etică” găsește și „utilitarism”, „morală”, „ethics”).");
            row2.Controls.AddRange(new Control[] { lblSort, cmbLibSort, lblGroup, cmbLibGroup, lblTheme, cmbLibTheme, lblOrg, btnLibOrg, btnLibRevert, btnScanPc, btnLibDetect, btnLibExportXlsx, lblLibSummary });

            Stack(card, row1, row2);
            AutoHeight(card);
            return card;
        }

        // ================================================================ cardul de bibliotecă și browser din Setări

        void OpenVisualOrgPicker()
        {
            using (var dlg = new OrgPickerForm(settings.LibraryOrganization, settings.LibraryCustomSpec))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                bool modeChanged = !string.Equals(dlg.SelectedMode, settings.LibraryOrganization, StringComparison.OrdinalIgnoreCase);
                bool customUpdated = dlg.SelectedMode == "custom" && !string.Equals(dlg.CustomSpecJson ?? "", settings.LibraryCustomSpec ?? "", StringComparison.Ordinal);
                if (dlg.SelectedMode == "custom" && !string.IsNullOrEmpty(dlg.CustomSpecJson))
                {
                    settings.LibraryCustomSpec = dlg.CustomSpecJson;
                    LibraryOrganizer.CustomSpecOverride = settings.LibraryCustomSpec;
                    settings.Save();
                }
                if (modeChanged || customUpdated)
                    ApplyLibraryOrganization(dlg.SelectedMode);
            }
        }

        Card BuildLibrarySettingsCard()
        {
            var cLib = new Card { Dock = DockStyle.Top, Height = S(420), Padding = new Padding(S(20), S(16), S(20), S(14)) };
            var tLib = SectionTitle(GBook, "Bibliotecă personală și descărcări din browser");

            chkWatchBrowser = new ToggleSwitch("Detectează în folderul browserului lucrările găsite în aplicație (inclusiv cu extensie VPN în Chrome)")
            { Dock = DockStyle.Top, Checked = settings.WatchBrowserDownloads };
            chkWatchBrowser.CheckedChanged += (s, e) =>
            {
                settings.WatchBrowserDownloads = chkWatchBrowser.Checked;
                settings.Save();
                RestartWatchers();
            };

            chkMoveBrowser = new ToggleSwitch("Mută fișierul din folderul browserului în locul copierii (pentru ordine suplimentară în calculator)")
            { Dock = DockStyle.Top, Checked = settings.MoveBrowserDownloads };
            chkMoveBrowser.CheckedChanged += (s, e) =>
            {
                settings.MoveBrowserDownloads = chkMoveBrowser.Checked;
                settings.Save();
            };

            var bFolderCap = new Panel { Dock = DockStyle.Top, Height = S(24), BackColor = Theme.Surface, Padding = new Padding(0, S(4), 0, 0) };
            bFolderCap.Controls.Add(Caption("Folder descărcări browser (gol = Downloads din " + Platform.OsName + ")"));
            var bFolderRow = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Surface };
            txtBrowserFolder = new InputBox(GFolder, false) { Dock = DockStyle.Fill };
            txtBrowserFolder.Text = settings.BrowserDownloadFolder;
            Theme.Cue(txtBrowserFolder.Box, BrowserWatch.GetSystemDownloadsFolder());
            txtBrowserFolder.Box.Leave += (s, e) =>
            {
                settings.BrowserDownloadFolder = txtBrowserFolder.Text.Trim();
                settings.Save();
                RestartWatchers();
            };
            var bBrowse = new NeonButton("Alege…", null, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(36) };
            bBrowse.Click += (s, e) =>
            {
                string cur = string.IsNullOrWhiteSpace(settings.BrowserDownloadFolder) ? BrowserWatch.GetSystemDownloadsFolder() : settings.BrowserDownloadFolder;
                string picked = FolderPicker.Pick(this, "Alege folderul în care descarcă browserul", cur);
                if (string.IsNullOrEmpty(picked)) return;
                settings.BrowserDownloadFolder = picked;
                txtBrowserFolder.Text = picked;
                settings.Save();
                RestartWatchers();
            };
            var bReset = new NeonButton("Implicit", null, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(36) };
            bReset.Click += (s, e) =>
            {
                settings.BrowserDownloadFolder = "";
                txtBrowserFolder.Text = "";
                settings.Save();
                RestartWatchers();
            };
            Stack(bFolderRow, bReset, Gap(DockStyle.Right, 6), bBrowse, Gap(DockStyle.Right, 8), txtBrowserFolder);

            var orgCap = new Panel { Dock = DockStyle.Top, Height = S(28), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0) };
            orgCap.Controls.Add(Caption("Organizare automată a bibliotecii personale"));

            chkOrganizeLib = new ToggleSwitch("Organizează automat cărțile și articolele în folderul de descărcări și în fila Descărcări")
            { Dock = DockStyle.Top, Checked = settings.LibraryOrganization != "none" };

            var orgRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(46), BackColor = Theme.Surface, WrapContents = true, Padding = new Padding(0, S(6), 0, S(2)) };
            btnSettingsOrg = new NeonButton("Alege modul de organizare (vizual)…", GFolder, ButtonKind.Secondary) { Height = S(34), Margin = new Padding(0, 0, S(10), 0) };
            btnSettingsOrg.Click += (s, e) => OpenVisualOrgPicker();
            btnSettingsRevert = new NeonButton("Revino la starea inițială", GRefresh, ButtonKind.Ghost) { Height = S(32), Margin = new Padding(0, 0, S(10), 0) };
            btnSettingsRevert.Visible = settings.LibraryOrganization != "none";
            btnSettingsRevert.Click += (s, e) => ApplyLibraryOrganization("none");
            btnSettingsScanPc = new NeonButton("Caută cărți în tot computerul…", GSearch, ButtonKind.Primary) { Height = S(34), Spotlight = true };
            btnSettingsScanPc.Click += (s, e) => OpenPcScanDialog();
            orgRow.Controls.AddRange(new Control[] { btnSettingsOrg, btnSettingsRevert, btnSettingsScanPc });

            lblSettingsOrgTitle = new Label
            {
                Dock = DockStyle.Top, Height = S(22), BackColor = Theme.Surface, ForeColor = Theme.TextSoft,
                Font = Theme.SmallBold, UseMnemonic = false, Padding = new Padding(0, S(4), 0, 0)
            };
            orgSettingsPreview = new OrgPreviewMini { Dock = DockStyle.Top, Height = S(108) };
            UpdateOrgPreview();

            chkOrganizeLib.CheckedChanged += (s, e) =>
            {
                if (syncingOrg) return;
                if (!chkOrganizeLib.Checked) ApplyLibraryOrganization("none");
                else OpenVisualOrgPicker();
            };

            Stack(cLib, tLib, chkWatchBrowser, chkMoveBrowser, bFolderCap, bFolderRow, orgCap, chkOrganizeLib, orgRow, lblSettingsOrgTitle, Gap(DockStyle.Top, 4), orgSettingsPreview);
            AutoHeight(cLib);
            return cLib;
        }

        void UpdateOrgPreview()
        {
            var preset = LibraryOrganizer.Find(settings.LibraryOrganization);
            var custom = settings.LibraryOrganization == "custom" ? CustomOrgSpec.Parse(settings.LibraryCustomSpec) : null;
            if (lblSettingsOrgTitle != null) lblSettingsOrgTitle.Text = preset.Name + " — " + preset.Description;
            if (orgSettingsPreview != null) orgSettingsPreview.SetMode(preset.Key, custom);
        }

        // ================================================================ pornire, scanare și reorganizare

        void InitLibraryAndWatchers()
        {
            LibraryOrganizer.CustomSpecOverride = settings.LibraryCustomSpec;
            try
            {
                Directory.CreateDirectory(settings.DownloadFolder);
                LibraryStore.Load(settings.DownloadFolder);
                if (LibraryStore.NeedsReorganize(settings.DownloadFolder, settings.LibraryOrganization))
                    LibraryStore.Reorganize(settings.DownloadFolder, settings.LibraryOrganization, ActiveDownloadPaths());
            }
            catch { }
            RestartWatchers();
            Task.Run(() => libraryWatcher.RunScan());
            Task.Run(async () =>
            {
                await LibraryAuthorCanonicalizer.VerifyAmbiguousOnlineAsync(LibraryStore.Snapshot(), CancellationToken.None);
                if (LibraryStore.ReapplyCanonicalAuthors(settings.DownloadFolder, settings.LibraryOrganization, ActiveDownloadPaths()))
                    BeginInvokeSafe(() => RebuildLibraryList());
            });
            RebuildLibraryList();
            RepairJstorEntriesOnce();
        }

        static MetadataDetector.DetectedMetadata DetectEntryMetadata(LibraryEntry entry, string full,
            MetadataDetector.OcrMode ocrMode, MetadataDetector.WinRtPdfOcrWorker ocrWorker, MetadataDetector.OnlineLookup online)
        {
            var extract = MetadataDetector.DocumentReader.Read(full, ocrMode, ocrWorker, 8, 2);
            // numele original și adresa spun autorul și numărul JSTOR când foaia de gardă nu le are
            extract.OriginalFileName = Path.GetFileName(entry.OriginalRelPath ?? "");
            extract.SourceUrl = entry.BrowserUrl ?? "";
            return MetadataDetector.MetadataAnalyzer.Analyze(extract, online, null);
        }

        const string ManualMeta = "editat manual";
        bool jstorRepairRunning;

        /// <summary>Titlul și autorul sunt încă cele puse de detecția automată? (până la 1.8 o editare de mână nu lăsa semn, dar numele propus rămânea cel vechi)</summary>
        static bool MetadataUntouched(LibraryEntry e)
        {
            if (e.MetaSources == ManualMeta) return false;
            Func<string, string> compact = x => Regex.Replace(MetadataDetector.TextUtil.Fold(x ?? ""), "[^a-z0-9]", "");
            string sug = compact(e.SuggestedFileName), title = compact(e.Title);
            if (sug.Length == 0 || title.Length == 0) return true;
            if (sug.IndexOf(title.Substring(0, Math.Min(40, title.Length)), StringComparison.Ordinal) < 0) return false;
            // numele propus fără autor („Titlu (2008, 12 pag.)”) nu spune nimic despre autorul scris între timp
            return e.Authors.Count == 0 || (e.SuggestedFileName ?? "").IndexOf(" - ", StringComparison.Ordinal) < 0
                || sug.IndexOf(compact(e.Authors[0]), StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// Versiunile până la 1.8 luau titlul articolelor JSTOR de pe foaia adăugată de JSTOR („Early Journal Content on JSTOR…”).
        /// O singură dată, în fundal, recitim lucrările detectate automat și le corectăm pe cele care au o asemenea foaie.
        /// </summary>
        void RepairJstorEntriesOnce()
        {
            if (settings.LibraryRepair >= 1 || jstorRepairRunning) return;
            jstorRepairRunning = true;
            string root = settings.DownloadFolder, mode = settings.LibraryOrganization;
            Task.Run(() =>
            {
                int repaired = 0;
                string lastTitle = "", lastPath = "";
                try
                {
                    Thread.Sleep(6000);   // întâi pornește aplicația
                    var cands = LibraryStore.Snapshot().Where(e => e.MetaDetected && MetadataUntouched(e) && (e.PageCount <= 0 || e.PageCount <= 150)
                        && (e.CurrentRelPath ?? "").EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                        && (e.MetaSources ?? "").IndexOf("JSTOR", StringComparison.Ordinal) < 0).ToList();
                    var online = new MetadataDetector.OnlineLookup(Path.Combine(AppSettings.Dir, "metadata-cache"));
                    using (var ocr = new MetadataDetector.WinRtPdfOcrWorker())
                        foreach (var entry in cands)
                        {
                            if (IsDisposed || !string.Equals(root, settings.DownloadFolder, StringComparison.OrdinalIgnoreCase)) return;
                            string full = LibraryStore.FullPathOf(root, entry);
                            if (string.IsNullOrEmpty(full) || !File.Exists(full)) continue;
                            try
                            {
                                if (!MetadataDetector.JstorCover.HasCover(MetadataDetector.DocumentReader.Read(full, MetadataDetector.OcrMode.Auto, ocr, 1, 0))) continue;
                                string oldTitle = entry.Title, oldStem = Path.GetFileNameWithoutExtension(entry.SuggestedFileName ?? "");
                                var det = DetectEntryMetadata(entry, full, MetadataDetector.OcrMode.Auto, ocr, online);
                                if (det.TitleConfidence < 80 || string.IsNullOrWhiteSpace(det.Title)) continue;
                                entry.ApplyDetectedMetadata(det);
                                // fișierul se redenumește doar dacă numele lui a fost pus tot de aplicație
                                string stem = Path.GetFileNameWithoutExtension(full);
                                string err;
                                if ((!string.IsNullOrEmpty(mode) && mode != "none")
                                    || (oldStem.Length > 3 && string.Equals(LibraryOrganizer.SafeSegment(oldStem, 200), stem, StringComparison.OrdinalIgnoreCase)))
                                    LibraryStore.RenameEntryToSuggested(root, entry, mode, out err);
                                if (lastTitle.Length == 0 || oldTitle != entry.Title) lastTitle = entry.Title;
                                lastPath = LibraryStore.FullPathOf(root, entry);
                                repaired++;
                                LibraryStore.Save();
                            }
                            catch { }
                        }
                    online.SaveCache();
                    settings.LibraryRepair = 1;
                    BeginInvokeSafe(() =>
                    {
                        settings.Save();
                        if (repaired == 0) return;
                        RebuildLibraryList();
                        string what = repaired == 1 ? "Un articol JSTOR are acum titlul corect" : repaired + " articole JSTOR au acum titlul, autorul și anul corecte";
                        SetStatus(what + ".", Tone.Success);
                        ShowToast(GCheck, Theme.Success, what, repaired == 1 ? lastTitle : "De exemplu: " + lastTitle, lastPath);
                    });
                }
                catch { }
                finally { jstorRepairRunning = false; }
            });
        }

        void RestartWatchers()
        {
            libraryWatcher.Start(
                settings.DownloadFolder,
                ActiveDownloadPaths,
                () => settings.LibraryOrganization,
                added => BeginInvokeSafe(() => OnManualFilesAdded(added)));

            browserWatch.Configure(
                settings.BrowserDownloadFolder,
                settings.DownloadFolder,
                settings.WatchBrowserDownloads,
                () => settings.MoveBrowserDownloads,
                () => settings.LibraryOrganization,
                entry => BeginInvokeSafe(() => OnBrowserFileImported(entry)));
        }

        HashSet<string> ActiveDownloadPaths()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (lvDownloads == null) return set;
            Func<HashSet<string>> read = () =>
            {
                var r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ListViewItem it in lvDownloads.Items)
                {
                    var d = it.Tag as DownloadItem;
                    if (d != null && !d.Finished && !string.IsNullOrEmpty(d.FilePath)) r.Add(d.FilePath);
                }
                return r;
            };
            if (InvokeRequired)
            {
                try { return (HashSet<string>)Invoke(read); } catch { return set; }
            }
            return read();
        }

        void OpenPcScanDialog()
        {
            // Marcarea „deja în bibliotecă” se face prin dublură exactă (size + SHA-256) în PcScanner.Scan,
            // NU doar după numele fișierului (ca să nu ascundă ediții diferite cu nume similar).
            using (var dlg = new PcScanForm(settings.DownloadFolder, settings.LibraryOrganization, null))
            {
                dlg.ShowDialog(this);
                if (dlg.DidImport)
                {
                    RebuildLibraryList();
                    SetStatus("Lucrările selectate au fost importate în bibliotecă.", Tone.Success);
                }
            }
        }

        void ScanLibraryNow(bool notify)
        {
            Task.Run(() =>
            {
                var added = LibraryStore.ScanForManualFiles(settings.DownloadFolder, ActiveDownloadPaths(), settings.LibraryOrganization);
                BeginInvokeSafe(() =>
                {
                    RebuildLibraryList();
                    if (notify)
                    {
                        SetStatus(added.Count > 0
                            ? "Am găsit " + added.Count + (added.Count == 1 ? " fișier nou adăugat manual." : " fișiere noi adăugate manual.")
                            : "Biblioteca este la zi (" + LibraryStore.Snapshot().Count + " lucrări).");
                    }
                });
            });
        }

        void OnManualFilesAdded(List<LibraryEntry> added)
        {
            if (added == null || added.Count == 0) return;
            RebuildLibraryList();
            string msg = added.Count == 1
                ? "Adăugat manual: " + added[0].DisplayName
                : added.Count + " lucrări adăugate manual în bibliotecă";
            SetStatus(msg);
            ShowToast(GFile, Theme.Warning, "Adăugat manual în bibliotecă", msg, LibraryStore.FullPathOf(settings.DownloadFolder, added[0]));
        }

        void OnBrowserFileImported(LibraryEntry entry)
        {
            if (entry == null) return;
            RebuildLibraryList();
            string full = LibraryStore.FullPathOf(settings.DownloadFolder, entry);
            SetStatus("Descărcat în browser și adăugat în bibliotecă: " + entry.DisplayName);
            ShowToast(GOpen, Theme.Accent, "Descărcat în browser", entry.DisplayName + "  ·  clic pentru a deschide", full);
        }

        void RegisterFinishedDownload(DownloadItem d, bool isConversion)
        {
            if (d == null || d.State != DownloadState.Done || string.IsNullOrEmpty(d.FilePath) || !File.Exists(d.FilePath)) return;
            try
            {
                string full = Path.GetFullPath(d.FilePath);
                string rel = LibraryStore.RelPathOf(settings.DownloadFolder, full);
                var existing = LibraryStore.FindById(d.LibraryEntryId) ?? LibraryStore.FindByRelPath(rel);
                if (existing != null)
                {
                    d.LibraryEntryId = existing.Id;
                    d.Meta = existing;
                    return;
                }

                LibraryEntry entry = d.Meta;
                if (entry == null)
                {
                    var extracted = BookMetadataReader.Extract(full);
                    entry = new LibraryEntry
                    {
                        IsArticle = isConversion ? extracted.IsArticle : !d.IsBook,
                        Title = extracted.Title,
                        Authors = extracted.Authors,
                        Year = extracted.Year,
                        Venue = extracted.Venue,
                        Language = extracted.Language,
                        Doi = extracted.Doi,
                        Isbn = extracted.Isbn,
                    };
                }
                entry.Id = string.IsNullOrEmpty(entry.Id) ? Guid.NewGuid().ToString("N").Substring(0, 12) : entry.Id;
                entry.CurrentRelPath = rel;
                if (string.IsNullOrEmpty(entry.OriginalRelPath)) entry.OriginalRelPath = rel;
                entry.Origin = isConversion ? "converted" : (string.IsNullOrEmpty(entry.Origin) ? "app" : entry.Origin);
                entry.Source = isConversion ? "Convertor" : (string.IsNullOrEmpty(d.Source) ? "Aplicație" : d.Source);
                entry.Format = Path.GetExtension(full).TrimStart('.').ToLowerInvariant();
                entry.FileSize = new FileInfo(full).Length;
                entry.AddedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

                LibraryStore.AddAndOrganize(settings.DownloadFolder, entry, settings.LibraryOrganization);
                d.FilePath = LibraryStore.FullPathOf(settings.DownloadFolder, entry);
                d.LibraryEntryId = entry.Id;
                d.Meta = entry;
                d.Folder = LibraryStore.SafeDirName(d.FilePath);
            }
            catch { }
        }

        async void ApplyLibraryOrganization(string mode)
        {
            settings.LibraryOrganization = mode;
            settings.Save();
            SyncOrganizationControls();

            var busy = ActiveDownloadPaths();
            SetStatus(mode == "none" ? "Restabilesc fișierele la starea inițială…" : "Reorganizez biblioteca…");
            var report = await Task.Run(() => LibraryStore.Reorganize(settings.DownloadFolder, mode, busy));

            // actualizăm căile rândurilor active/existente în listă
            foreach (ListViewItem it in lvDownloads.Items)
            {
                var d = it.Tag as DownloadItem;
                if (d == null || string.IsNullOrEmpty(d.LibraryEntryId)) continue;
                var entry = LibraryStore.FindById(d.LibraryEntryId);
                if (entry != null)
                {
                    d.Meta = entry;
                    d.FilePath = LibraryStore.FullPathOf(settings.DownloadFolder, entry);
                }
            }

            libSortCol = -1;
            RebuildLibraryList();
            SyncOrganizationControls();

            var preset = LibraryOrganizer.Find(mode);
            string msg = mode == "none"
                ? "Starea inițială a fost restabilită (" + report.MovedCount + " fișiere mutate la locul lor)."
                : "Organizare aplicată („" + preset.Name + "”): " + report.MovedCount + " mutate, " + report.UnchangedCount + " deja la locul lor.";
            if (report.SkippedLocked.Count > 0)
                msg += " (" + report.SkippedLocked.Count + " deschise în alt program, sărite: " + string.Join(", ", report.SkippedLocked.Take(3)) + ")";
            if (report.Errors.Count > 0)
                msg += " · Erori: " + string.Join("; ", report.Errors.Take(2));
            SetStatus(msg, report.Errors.Count > 0 ? Tone.Warning : Tone.Success);
        }

        void SyncOrganizationControls()
        {
            syncingOrg = true;
            try
            {
                bool active = settings.LibraryOrganization != "none";
                var cur = LibraryOrganizer.Find(settings.LibraryOrganization);
                if (btnLibOrg != null)
                {
                    btnLibOrg.Text = cur.Name + "  ▾";
                    btnLibOrg.Fit();
                }
                if (btnLibRevert != null) btnLibRevert.Visible = active;
                if (chkOrganizeLib != null) chkOrganizeLib.Checked = active;
                if (btnSettingsRevert != null) btnSettingsRevert.Visible = active;
                UpdateOrgPreview();
            }
            finally { syncingOrg = false; }
        }

        // ================================================================ afișarea și sortarea listei Descărcări / Bibliotecă

        readonly List<DownloadItem> sessionQueue = new List<DownloadItem>();

        void SortLibrary(int col)
        {
            if (libSortCol == col) libSortAsc = !libSortAsc;
            else { libSortCol = col; libSortAsc = col != DlColAdded && col != DlColSize; }
            if (col == DlColAdded && cmbLibSort != null)
            {
                syncingSort = true;
                try
                {
                    settings.LibrarySort = libSortAsc ? "date_asc" : "date_desc";
                    settings.Save();
                    cmbLibSort.SelectedIndex = libSortAsc ? 1 : 0;
                }
                finally { syncingSort = false; }
            }
            RebuildLibraryList();
        }

        static DateTime EntryAddedUtc(LibraryEntry e, string rootFolder)
        {
            DateTime dt;
            if (e != null && !string.IsNullOrEmpty(e.AddedAtUtc) &&
                DateTime.TryParse(e.AddedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt))
                return dt.ToUniversalTime();
            try
            {
                string full = LibraryStore.FullPathOf(rootFolder, e);
                if (!string.IsNullOrEmpty(full) && File.Exists(full)) return File.GetLastWriteTimeUtc(full);
            }
            catch { }
            return DateTime.MinValue;
        }

        static string FormatAddedDate(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "—";
            DateTime loc = utc.ToLocalTime();
            DateTime today = DateTime.Today;
            if (loc.Date == today) return "Astăzi, " + loc.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (loc.Date == today.AddDays(-1)) return "Ieri, " + loc.ToString("HH:mm", CultureInfo.InvariantCulture);
            var ro = CultureInfo.GetCultureInfo("ro-RO");
            if (loc.Year == today.Year) return loc.ToString("d MMM, HH:mm", ro);
            return loc.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        static DownloadItem ItemFromEntry(LibraryEntry e, string rootFolder)
        {
            string full = LibraryStore.FullPathOf(rootFolder, e);
            return new DownloadItem
            {
                Name = Path.GetFileName(full),
                Source = e.OriginLabel,
                Folder = LibraryStore.SafeDirName(full),
                FilePath = full,
                IsBook = !e.IsArticle,
                State = DownloadState.Done,
                Total = e.FileSize,
                Received = e.FileSize,
                Note = e.Origin == "browser" ? "descărcat în browser" : e.Origin == "manual" ? "adăugat manual" : e.Origin == "converted" ? "convertit" : "",
                LibraryEntryId = e.Id,
                Meta = e,
            };
        }

        void RebuildLibraryList()
        {
            if (lvDownloads == null) return;
            var prevSel = new HashSet<string>();
            foreach (DownloadItem d in SelectedDownloads())
                prevSel.Add(!string.IsNullOrEmpty(d.LibraryEntryId) ? "e:" + d.LibraryEntryId : "k:" + d.Key);

            // 1. rândurile active / eșuate / anulate din sesiunea curentă (întotdeauna sus)
            var activeRows = sessionQueue.Where(d => !d.Finished || d.State != DownloadState.Done || string.IsNullOrEmpty(d.LibraryEntryId)).ToList();

            // 2. lucrările din biblioteca personală
            var entries = LibraryStore.Snapshot();
            string rawQ = txtLibSearch != null ? txtLibSearch.Text.Trim() : "";
            string q = Relevance.Fold(rawQ);
            bool thematic = cmbLibSearchMode != null && cmbLibSearchMode.SelectedIndex == 1;
            int themeSel = cmbLibTheme != null ? cmbLibTheme.SelectedIndex - 1 : -1;
            var theme = themeSel >= 0 && themeSel < LibraryThemes.All.Length ? LibraryThemes.All[themeSel] : null;
            var themeScores = new Dictionary<string, int>();
            UpdateThemeCounts(entries);
            int filt = cmbLibFilter != null ? cmbLibFilter.SelectedIndex : 0;
            int dateFilt = cmbLibDateFilter != null ? cmbLibDateFilter.SelectedIndex : 0;
            DateTime nowLoc = DateTime.Now;
            DateTime todayStart = DateTime.Today;

            var filtered = entries.Where(e =>
            {
                if (filt == 1 && e.IsArticle) return false;
                if (filt == 2 && !e.IsArticle) return false;
                if (filt == 3 && e.Origin != "browser") return false;
                if (filt == 4 && e.Origin != "manual") return false;
                if (filt == 5 && e.Origin != "converted") return false;
                if (dateFilt > 0)
                {
                    DateTime utc = EntryAddedUtc(e, settings.DownloadFolder);
                    if (utc == DateTime.MinValue) return false;
                    DateTime loc = utc.ToLocalTime();
                    if (dateFilt == 1 && loc < todayStart) return false;
                    if (dateFilt == 2 && loc < nowLoc.AddDays(-7)) return false;
                    if (dateFilt == 3 && loc < nowLoc.AddDays(-30)) return false;
                    if (dateFilt == 4 && loc.Year != todayStart.Year) return false;
                }
                if (theme != null && LibraryThemes.ScoreTheme(LibraryThemes.Haystack(e), theme) == 0) return false;
                if (q.Length > 0 && thematic)
                {
                    string matched;
                    int sc = LibraryThemes.ScoreQuery(e, rawQ, out matched);
                    if (sc == 0) return false;
                    themeScores[e.Id ?? ""] = sc;
                    return true;
                }
                if (q.Length > 0)
                {
                    string extra = (e.Subtitle ?? "") + " " + (e.City ?? "") + " " + (e.Series ?? "") + " " + (e.Isbn ?? "") + " " + string.Join(" ", e.Translators ?? new List<string>());
                    string hay = Relevance.Fold(e.DisplayName + " " + e.AuthorsText + " " + e.Venue + " " + e.CurrentRelPath + " " + e.Format + " " + extra);
                    foreach (var w in q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        if (!hay.Contains(w)) return false;
                }
                return true;
            }).ToList();

            if (libSortCol >= 0)
            {
                Func<LibraryEntry, IComparable> key;
                switch (libSortCol)
                {
                    case DlColFormat: key = e => (e.Format ?? "").ToUpperInvariant(); break;
                    case DlColKind: key = e => e.IsArticle ? 1 : 0; break;
                    case DlColFolder: key = e => Relevance.Fold(LibraryStore.SafeDirName(e.CurrentRelPath)); break;
                    case DlColAdded: key = e => EntryAddedUtc(e, settings.DownloadFolder); break;
                    case DlColSize: key = e => e.FileSize; break;
                    default: key = e => Relevance.Fold(e.DisplayName); break;
                }
                filtered = (libSortAsc ? filtered.OrderBy(key) : filtered.OrderByDescending(key)).ToList();
            }
            else
            {
                string sm = settings.LibrarySort ?? "date_desc";
                if (sm == "date_asc")
                    filtered = filtered.OrderBy(e => EntryAddedUtc(e, settings.DownloadFolder)).ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                else if (sm == "org")
                    filtered = LibraryOrganizer.SortEntries(filtered, settings.LibraryOrganization);
                else if (sm == "title")
                    filtered = filtered.OrderBy(e => Relevance.Fold(e.DisplayName)).ToList();
                else if (sm == "author")
                    filtered = filtered.OrderBy(e => Relevance.Fold(e.AuthorSortKey)).ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                else if (sm == "size")
                    filtered = filtered.OrderByDescending(e => e.FileSize).ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
                else
                    filtered = filtered.OrderByDescending(e => EntryAddedUtc(e, settings.DownloadFolder)).ThenBy(e => Relevance.Fold(e.DisplayName)).ToList();
            }

            // căutarea tematică: cele mai potrivite lucrări primele (sortarea de mai sus rămâne la egalitate)
            if (thematic && q.Length > 0 && libSortCol < 0)
                filtered = filtered.OrderByDescending(e => { int v; return themeScores.TryGetValue(e.Id ?? "", out v) ? v : 0; }).ToList();

            var sessionByEntry = sessionQueue
                .Where(d => d.State == DownloadState.Done && !string.IsNullOrEmpty(d.LibraryEntryId))
                .GroupBy(d => d.LibraryEntryId)
                .ToDictionary(g => g.Key, g => g.First());

            var libRows = new List<DownloadItem>();
            foreach (var e in filtered)
            {
                DownloadItem d;
                if (sessionByEntry.TryGetValue(e.Id, out d))
                {
                    d.Meta = e;
                    d.FilePath = LibraryStore.FullPathOf(settings.DownloadFolder, e);
                    d.Source = e.OriginLabel;
                    libRows.Add(d);
                }
                else
                {
                    libRows.Add(ItemFromEntry(e, settings.DownloadFolder));
                }
            }

            HideDownloadCellTip();
            string groupMode = CurrentGroupMode();
            dlFolderGroups.Clear();
            dlHasFolderGroups = false;
            lvDownloads.BeginUpdate();
            lvDownloads.Items.Clear();
            Action<DownloadItem, bool> addRow = (d, omitAuthor) =>
            {
                var lvi = MakeDownloadListViewItem(d, omitAuthor);
                d.Tag = lvi;
                lvDownloads.Items.Add(lvi);
                string selKey = !string.IsNullOrEmpty(d.LibraryEntryId) ? "e:" + d.LibraryEntryId : "k:" + d.Key;
                if (prevSel.Contains(selKey)) lvi.Selected = true;
            };
            foreach (var d in activeRows) addRow(d, false);
            if (groupMode == null)
            {
                foreach (var d in libRows) addRow(d, false);
            }
            else
            {
                // grupuri în ordinea în care apare primul lor rând (sortarea aleasă se păstrează și în interior)
                var order = new List<string>();
                var groups = new Dictionary<string, List<DownloadItem>>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in libRows)
                {
                    string key = GroupKeyOf(d, groupMode);
                    List<DownloadItem> lst;
                    if (!groups.TryGetValue(key, out lst)) { lst = new List<DownloadItem>(); groups[key] = lst; order.Add(key); }
                    lst.Add(d);
                }
                dlHasFolderGroups = true;
                foreach (var key in order)
                {
                    var members = groups[key];
                    var hdr = new DlGroupHeader
                    {
                        Key = key,
                        Title = GroupTitleOf(key, groupMode),
                        Count = members.Count,
                        Books = members.Count(m => m.Meta != null ? !m.Meta.IsArticle : m.IsBook),
                        Color = GroupColorFor(key),
                        Collapsed = dlCollapsedGroups.Contains(groupMode + "|" + key),
                        Mode = groupMode
                    };
                    var hlvi = new ListViewItem(new[] { "", "", "", "", "", "", "" }) { Tag = hdr };
                    lvDownloads.Items.Add(hlvi);
                    if (hdr.Collapsed) continue;
                    for (int i = 0; i < members.Count; i++)
                    {
                        addRow(members[i], groupMode == "author");
                        var it = lvDownloads.Items[lvDownloads.Items.Count - 1];
                        dlFolderGroups[it] = new FolderGroupVisual { GroupColor = hdr.Color, IsLastInGroup = i == members.Count - 1, HasFolder = true };
                    }
                }
            }
            lvDownloads.EndUpdate();
            lvDownloads.FitColumn();
            UpdateDownloadsBadge();

            if (lblLibSummary != null)
            {
                int books = filtered.Count(e => !e.IsArticle), arts = filtered.Count(e => e.IsArticle);
                string summary = filtered.Count != entries.Count
                    ? filtered.Count + " din " + entries.Count + " lucrări (" + books + " cărți, " + arts + " articole)"
                    : entries.Count + " lucrări (" + books + " cărți, " + arts + " articole)";
                if (groupMode == "author")
                    summary += "  ·  " + filtered.Select(e => e.AuthorSortKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() + " autori";
                lblLibSummary.Text = summary;
            }
        }

        sealed class FolderGroupVisual
        {
            public bool IsLastInGroup;
            public bool HasFolder;
            public Color GroupColor;
        }

        /// <summary>Rândul-antet al unui grup din Descărcări (autor sau folder).</summary>
        sealed class DlGroupHeader
        {
            public string Key, Title, Mode;
            public int Count, Books;
            public Color Color;
            public bool Collapsed;
        }

        readonly Dictionary<ListViewItem, FolderGroupVisual> dlFolderGroups = new Dictionary<ListViewItem, FolderGroupVisual>();
        readonly HashSet<string> dlCollapsedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool dlHasFolderGroups;

        /// <summary>Gruparea activă: „author”, „folder” sau null (listă simplă).</summary>
        string CurrentGroupMode()
        {
            string g = settings.LibraryGroup ?? "author";
            if (g == "none") return null;
            if (g == "folder")
            {
                // fără organizare pe foldere, toate fișierele sunt în același loc: grupăm pe autori
                bool anyFolder = LibraryStore.Snapshot().Any(e => LibraryStore.SafeDirName(e.CurrentRelPath).Length > 0);
                return anyFolder ? "folder" : "author";
            }
            return "author";
        }

        static string GroupKeyOf(DownloadItem d, string mode)
        {
            if (d.Meta == null) return mode == "author" ? "Autor necunoscut" : "";
            if (mode == "folder") return LibraryStore.SafeDirName(d.Meta.CurrentRelPath);
            string k = d.Meta.AuthorSortKey;
            return string.IsNullOrWhiteSpace(k) ? "Autor necunoscut" : k;
        }

        static string GroupTitleOf(string key, string mode)
        {
            if (mode == "folder") return key.Length == 0 ? "Folderul principal" : key.Replace("\\", "  ›  ");
            // „Seth, Anil” → „Anil Seth”, mai ușor de recunoscut dintr-o privire
            var m = Regex.Match(key ?? "", @"^([^,]+),\s*(.+)$");
            return m.Success ? m.Groups[2].Value.Trim() + " " + m.Groups[1].Value.Trim() : (key ?? "");
        }

        static Color GroupColorFor(string key)
        {
            var palette = new[]
            {
                Theme.Ink(0x22D3EE), Theme.Ink(0xFBBF24), Theme.Ink(0x34D399), Theme.Ink(0xA78BFA),
                Theme.Ink(0x60A5FA), Theme.Ink(0xF472B6), Theme.Ink(0xFB923C), Theme.Ink(0x4ADE80),
            };
            // culoare stabilă pentru același autor (nu se schimbă la filtrare / sortare)
            int h = 17;
            foreach (char c in Relevance.Fold(key ?? "")) h = unchecked(h * 31 + c);
            return palette[(h & 0x7fffffff) % palette.Length];
        }

        void ToggleDownloadGroup(DlGroupHeader hdr)
        {
            string k = hdr.Mode + "|" + hdr.Key;
            if (!dlCollapsedGroups.Remove(k)) dlCollapsedGroups.Add(k);
            int top = lvDownloads.TopItem != null ? lvDownloads.TopItem.Index : 0;
            RebuildLibraryList();
            try { if (top > 0 && top < lvDownloads.Items.Count) lvDownloads.TopItem = lvDownloads.Items[top]; } catch { }
        }

        void SetAllDownloadGroups(bool collapsed)
        {
            string mode = CurrentGroupMode();
            if (mode == null) return;
            dlCollapsedGroups.Clear();
            if (collapsed)
                foreach (ListViewItem it in lvDownloads.Items)
                {
                    var h = it.Tag as DlGroupHeader;
                    if (h != null) dlCollapsedGroups.Add(h.Mode + "|" + h.Key);
                }
            RebuildLibraryList();
        }

        /// <summary>Numărul de lucrări pe fiecare temă, afișat în lista „Temă”.</summary>
        void UpdateThemeCounts(List<LibraryEntry> entries)
        {
            if (cmbLibTheme == null) return;
            var hays = entries.Select(LibraryThemes.Haystack).ToList();
            syncingThemes = true;
            try
            {
                cmbLibTheme.BeginUpdate();
                for (int i = 0; i < LibraryThemes.All.Length && i + 1 < cmbLibTheme.Items.Count; i++)
                {
                    var t = LibraryThemes.All[i];
                    int n = hays.Count(h => LibraryThemes.ScoreTheme(h, t) > 0);
                    string label = t.Name + " (" + n + ")";
                    if (!string.Equals(cmbLibTheme.Items[i + 1] as string, label, StringComparison.Ordinal)) cmbLibTheme.Items[i + 1] = label;
                }
                cmbLibTheme.EndUpdate();
            }
            finally { syncingThemes = false; }
        }

        // păstrat pentru apelurile existente (rândurile noi din sesiune): gruparea se reface în RebuildLibraryList
        void RebuildDownloadFolderVisuals() { }

        ListViewItem MakeDownloadListViewItem(DownloadItem d) { return MakeDownloadListViewItem(d, false); }

        ListViewItem MakeDownloadListViewItem(DownloadItem d, bool omitAuthor)
        {
            string title;
            if (d.Meta != null)
            {
                string ed = !string.IsNullOrWhiteSpace(d.Meta.EditionTag) ? "  [" + d.Meta.EditionTag + "]" : "";
                var yrParts = new List<string>();
                if (d.Meta.Year.HasValue) yrParts.Add(d.Meta.Year.Value.ToString(CultureInfo.InvariantCulture));
                if (d.Meta.PageCount > 0) yrParts.Add(d.Meta.PageCount.ToString(CultureInfo.InvariantCulture) + " pag.");
                string yr = yrParts.Count > 0 ? " (" + string.Join(", ", yrParts) + ")" : "";
                string auth = !string.IsNullOrWhiteSpace(d.Meta.AuthorSortKey) && d.Meta.AuthorSortKey != "Autor necunoscut"
                    ? "  ·  " + d.Meta.AuthorSortKey
                    : (d.Meta.Authors != null && d.Meta.Authors.Count > 0 ? "  ·  " + d.Meta.Authors[0] : "");
                title = d.Meta.DisplayName + yr + ed + (omitAuthor ? "" : auth);
            }
            else
            {
                title = d.FilePath != null ? Path.GetFileName(d.FilePath) : (d.Name ?? "");
            }
            string fmt = d.Meta != null && !string.IsNullOrEmpty(d.Meta.Format)
                ? d.Meta.Format.TrimStart('.').ToUpperInvariant()
                : Path.GetExtension(d.FilePath ?? d.Name ?? "").TrimStart('.').ToUpperInvariant();
            if (fmt.Length == 0) fmt = "—";
            string kind = d.Meta != null ? (d.Meta.IsArticle ? "articol" : "carte")
                        : (d.IsConversion && d.FilePath == null ? "" : (d.IsBook ? "carte" : "articol"));
            string folder = d.Meta != null && d.Finished ? LibraryStore.SafeDirName(d.Meta.CurrentRelPath) : "";
            if (folder.Length == 0) folder = "—";
            string addedText = d.Meta != null ? FormatAddedDate(EntryAddedUtc(d.Meta, settings.DownloadFolder)) : "Acum";
            var lvi = new ListViewItem(new[] { title, fmt, kind, folder, addedText, d.SizeText, d.ProgressText }) { Tag = d };
            if (!string.IsNullOrEmpty(d.FilePath)) lvi.ToolTipText = d.FilePath;
            return lvi;
        }

        // ================================================================ editare metadate și ștergere din bibliotecă

        static Label FieldCaption(string text)
        {
            return new Label
            {
                Text = text.ToUpperInvariant(),
                Font = Theme.SmallBold,
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = S(20),
                TextAlign = ContentAlignment.BottomLeft,
                Padding = new Padding(0, 0, 0, S(3)),
                UseMnemonic = false
            };
        }

        void EditSelectedLibraryEntry()
        {
            var d = SelectedDownloads().FirstOrDefault(x => x.Meta != null);
            if (d == null) { SetStatus("Selectează o lucrare terminată din bibliotecă."); return; }
            var e = d.Meta;
            using (var f = new Form
            {
                Text = "Detalii lucrare", ClientSize = new Size(S(520), S(620)), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false,
                BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.UI, Padding = new Padding(S(20))
            })
            {
                f.HandleCreated += (s, ev) => Theme.DarkTitleBar(f);
                var tTitle = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.Title };
                var tAuthors = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.AuthorsText };
                var tVenue = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.Venue };
                var tYear = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.Year.HasValue ? e.Year.Value.ToString() : "" };
                var tPages = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.PageCount > 0 ? e.PageCount.ToString() : "" };
                var tCity = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.City };
                var tIsbn = new InputBox(null, false) { Dock = DockStyle.Top, Text = e.Isbn };
                var cmbKind = Combo(new[] { "Carte", "Articol" }, 160);
                cmbKind.Dock = DockStyle.Top;
                cmbKind.SelectedIndex = e.IsArticle ? 1 : 0;

                var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
                var ok = new NeonButton("Salvează", GCheck, ButtonKind.Primary) { Margin = new Padding(0) };
                var cancel = new NeonButton("Renunță", null, ButtonKind.Secondary);
                btns.Controls.AddRange(new Control[] { ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                ok.Click += (s, ev) => { f.DialogResult = DialogResult.OK; f.Close(); };
                cancel.Click += (s, ev) => f.Close();

                var fields = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };
                Theme.DarkScrollbars(fields);
                Stack(fields,
                    FieldCaption("Titlu"), tTitle, Gap(DockStyle.Top, 6),
                    FieldCaption("Autor(i), despărțiți prin virgulă"), tAuthors, Gap(DockStyle.Top, 6),
                    FieldCaption("Tip"), cmbKind, Gap(DockStyle.Top, 6),
                    FieldCaption("An"), tYear, Gap(DockStyle.Top, 6),
                    FieldCaption("Număr pagini"), tPages, Gap(DockStyle.Top, 6),
                    FieldCaption("Editură / Revistă"), tVenue, Gap(DockStyle.Top, 6),
                    FieldCaption("Oraș"), tCity, Gap(DockStyle.Top, 6),
                    FieldCaption("ISBN"), tIsbn, Gap(DockStyle.Top, 6));
                Stack(f, btns, fields);

                if (f.ShowDialog(this) != DialogResult.OK) return;
                e.Title = tTitle.Text.Trim();
                e.Authors = AuthorParser.Parse(tAuthors.Text.Trim(), "");
                e.MetaSources = ManualMeta;   // corecturile automate nu mai ating o lucrare editată de mână
                e.IsArticle = cmbKind.SelectedIndex == 1;
                e.Venue = tVenue.Text.Trim();
                e.City = tCity.Text.Trim();
                e.Isbn = tIsbn.Text.Trim();
                int yr;
                e.Year = int.TryParse(tYear.Text.Trim(), out yr) && yr > 0 ? yr : (int?)null;
                int pg;
                e.PageCount = int.TryParse(tPages.Text.Trim(), out pg) && pg > 0 ? pg : 0;

                if (settings.LibraryOrganization != "none")
                    LibraryStore.OrganizeSingle(settings.DownloadFolder, e, settings.LibraryOrganization);
                else
                    LibraryStore.Save();

                RebuildLibraryList();
                SetStatus("Detaliile au fost salvate" + (settings.LibraryOrganization != "none" ? " și fișierul a fost actualizat." : "."));
            }
        }

        static bool NeedsMetadataAttention(LibraryEntry e)
        {
            if (e == null) return false;
            if (!e.MetaDetected) return true;
            if (string.IsNullOrWhiteSpace(e.Title)) return true;
            if (e.Authors == null || e.Authors.Count == 0 || string.IsNullOrWhiteSpace(e.Authors[0])) return true;
            return !e.Year.HasValue || e.PageCount <= 0;
        }

        void OpenMetadataDetectDialog(bool preferSelected)
        {
            var allEntries = LibraryStore.Snapshot();
            if (allEntries.Count == 0)
            {
                SetStatus("Biblioteca nu conține încă lucrări de analizat.", Tone.Warning);
                return;
            }
            var selectedEntries = SelectedDownloads()
                .Where(x => x.Meta != null && x.State == DownloadState.Done)
                .Select(x => x.Meta)
                .Distinct()
                .ToList();
            var incompleteEntries = allEntries.Where(NeedsMetadataAttention).ToList();

            using (var f = new Form
            {
                Text = "Detectare metadate (primele pagini + OCR + online)",
                ClientSize = new Size(S(570), S(445)),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowIcon = false,
                ShowInTaskbar = false,
                BackColor = Theme.Bg,
                ForeColor = Theme.Text,
                Font = Theme.UI,
                Padding = new Padding(S(20))
            })
            {
                f.HandleCreated += (s, ev) => Theme.DarkTitleBar(f);

                var optScope0 = "Doar lucrările selectate (" + selectedEntries.Count + ")";
                var optScope1 = "Doar lucrările cu date lipsă sau neverificate (" + incompleteEntries.Count + ")";
                var optScope2 = "Toată biblioteca (" + allEntries.Count + " lucrări)";
                var cmbScope = Combo(new[] { optScope0, optScope1, optScope2 }, 520);
                cmbScope.Dock = DockStyle.Top;
                if ((preferSelected || selectedEntries.Count > 0) && selectedEntries.Count > 0) cmbScope.SelectedIndex = 0;
                else if (incompleteEntries.Count > 0) cmbScope.SelectedIndex = 1;
                else cmbScope.SelectedIndex = 2;

                var chkOcr = new ToggleSwitch("Folosește OCR pe primele pagini (pentru PDF-uri scanate)") { Dock = DockStyle.Top, Checked = true };
                var chkOnline = new ToggleSwitch("Verifică și online (OpenLibrary / Crossref / Google Books)") { Dock = DockStyle.Top, Checked = true };
                var chkRename = new ToggleSwitch("Redenumește fișierele (Autor - Titlu (An, Pagini))") { Dock = DockStyle.Top, Checked = true };

                int progCur = 0, progMax = 1;
                var progPanel = new Panel { Dock = DockStyle.Top, Height = S(14), BackColor = Theme.Surface2 };
                progPanel.Paint += (s, pe) =>
                {
                    var g = pe.Graphics;
                    using (var bg = new SolidBrush(Theme.Surface2)) g.FillRectangle(bg, progPanel.ClientRectangle);
                    if (progMax > 0 && progCur > 0)
                    {
                        int fillW = Math.Max(4, (int)Math.Round(progPanel.Width * Math.Min(1.0, (double)progCur / progMax)));
                        using (var br = new SolidBrush(Theme.Accent)) g.FillRectangle(br, 0, 0, fillW, progPanel.Height);
                    }
                    using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, 0, 0, progPanel.Width - 1, progPanel.Height - 1);
                };

                var lblProg = new Label
                {
                    Dock = DockStyle.Top,
                    Height = S(42),
                    BackColor = Theme.Bg,
                    ForeColor = Theme.TextSoft,
                    Font = Theme.Small,
                    UseMnemonic = false,
                    Text = "Alege grupul de lucrări și apasă „Pornește detecția”."
                };

                var lblStats = new Label
                {
                    Dock = DockStyle.Top,
                    Height = S(44),
                    BackColor = Theme.Bg,
                    ForeColor = Theme.Muted,
                    Font = Theme.Small,
                    UseMnemonic = false,
                    Text = ""
                };

                var btns = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    Height = S(44),
                    FlowDirection = FlowDirection.RightToLeft,
                    BackColor = Theme.Bg,
                    Padding = new Padding(0, S(8), 0, 0)
                };
                var btnClose = new NeonButton("Închide", null, ButtonKind.Secondary);
                var btnExport = new NeonButton("Exportă Excel (.xlsx)…", GSave, ButtonKind.Secondary);
                var btnStart = new NeonButton("Pornește detecția", GCheck, ButtonKind.Primary) { Margin = new Padding(0) };
                btns.Controls.AddRange(new Control[] { btnStart, btnExport, btnClose });

                CancellationTokenSource cts = null;
                bool running = false;

                btnExport.Click += (s, ev) => ExportLibraryToXlsx();
                btnClose.Click += (s, ev) =>
                {
                    if (running && cts != null)
                    {
                        cts.Cancel();
                        btnClose.Enabled = false;
                        lblProg.Text = "Opresc detecția…";
                    }
                    else
                    {
                        f.Close();
                    }
                };
                f.FormClosing += (s, ev) =>
                {
                    if (running && cts != null) cts.Cancel();
                };

                // anunț: Windows nu are dicționarul unei limbi (detectarea merge, dar repară mai puțin)
                var dictBanner = BuildDictionaryNotice(f);
                Action<IEnumerable<string>, IEnumerable<string>> showDictNotice = (langs, ocrLangs) =>
                {
                    var off = new HashSet<string>((settings.DictNoticeOff ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
                    var list = langs.Where(l => !off.Contains(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var ocrList = (ocrLangs ?? new string[0]).Where(l => !off.Contains(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if ((list.Count == 0 && ocrList.Count == 0) || f.IsDisposed) return;
                    dictBanner.Tag = list.Concat(ocrList).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    string txt = "";
                    if (list.Count > 0)
                        txt += "Lipsește dicționarul pentru: " + string.Join(", ", list.Select(MetadataDetector.SpellLexicon.LanguageName)) + ". ";
                    if (ocrList.Count > 0)
                        txt += "Lipsește recunoașterea OCR (PDF-uri scanate) pentru: " + string.Join(", ", ocrList.Select(MetadataDetector.SpellLexicon.LanguageName)) + ". ";
                    dictBanner.Controls[0].Text = txt + (Platform.IsLinux
                        ? "Detectarea merge și așa, dar citește și repară mult mai bine titlurile scanate dacă sistemul are limba. " +
                          "Recomandat: „Instalează din sistem” (pachetele distribuției: Tesseract OCR și dicționare; sistemul cere parola de administrator). " +
                          "Fără parolă: „Alte variante” (dicționare și limbi OCR descărcate în folderul aplicației). Apoi pornește din nou detecția." :
                        "Detectarea merge și așa, dar citește și repară mult mai bine titlurile scanate dacă Windows are limba. " +
                        "Recomandat: „Instalează în Windows” (componente Microsoft gratuite; limba Windows-ului nu se schimbă). " +
                        "Fără drepturi de administrator: Setări → Oră și limbă → Limbă și regiune → Adăugați o limbă, sau „Alte variante” (dicționare și OCR de rezervă). " +
                        "Apoi pornește din nou detecția.");
                    if (!dictBanner.Visible)
                    {
                        dictBanner.Visible = true;
                        f.ClientSize = new Size(f.ClientSize.Width, f.ClientSize.Height + dictBanner.Height + S(10));
                    }
                };
                f.Shown += (s, ev) =>
                {
                    try
                    {
                        if (MetadataDetector.SpellLexicon.ApiWorks() && !MetadataDetector.SpellLexicon.Available("ro"))
                            showDictNotice(new[] { "ro" }, null);
                    }
                    catch { }
                };

                btnStart.Click += async (s, ev) =>
                {
                    if (running) return;
                    MetadataDetector.SpellLexicon.Refresh();
                    MetadataDetector.SpellLexicon.TakeMissingLanguages();
                    MetadataDetector.OcrSupport.TakeMissing();
                    List<LibraryEntry> targets;
                    if (cmbScope.SelectedIndex == 0) targets = selectedEntries.ToList();
                    else if (cmbScope.SelectedIndex == 1) targets = incompleteEntries.ToList();
                    else targets = allEntries.ToList();

                    if (targets.Count == 0)
                    {
                        lblProg.Text = "Nu există lucrări în selecția aleasă.";
                        return;
                    }

                    bool useOcr = chkOcr.Checked;
                    bool useOnline = chkOnline.Checked;
                    bool doRename = chkRename.Checked;
                    string rootFolder = settings.DownloadFolder;
                    string orgMode = settings.LibraryOrganization;

                    running = true;
                    cts = new CancellationTokenSource();
                    var token = cts.Token;
                    btnStart.Enabled = false;
                    cmbScope.Enabled = false;
                    chkOcr.Enabled = false;
                    chkOnline.Enabled = false;
                    chkRename.Enabled = false;
                    btnClose.Text = "Oprește";
                    btnClose.Fit();

                    progCur = 0;
                    progMax = targets.Count;
                    progPanel.Invalidate();
                    lblProg.Text = "Inițializez analiza pentru " + targets.Count + " lucrări…";
                    lblStats.Text = "";

                    int processed = 0, enriched = 0, renamed = 0, ocrCount = 0, skipped = 0, errors = 0;

                    try
                    {
                        await Task.Run(() =>
                        {
                            string cacheDir = Path.Combine(AppSettings.Dir, "metadata-cache");
                            var online = useOnline ? new MetadataDetector.OnlineLookup(cacheDir) : null;
                            using (var ocrWorker = useOcr ? new MetadataDetector.WinRtPdfOcrWorker() : null)
                            {
                                var ocrMode = useOcr ? MetadataDetector.OcrMode.Auto : MetadataDetector.OcrMode.Off;
                                for (int i = 0; i < targets.Count; i++)
                                {
                                    token.ThrowIfCancellationRequested();
                                    var entry = targets[i];
                                    string full = LibraryStore.FullPathOf(rootFolder, entry);
                                    string shortName = Path.GetFileName(full);
                                    if (string.IsNullOrEmpty(shortName)) shortName = entry.DisplayName;

                                    BeginInvokeSafe(() =>
                                    {
                                        if (f.IsDisposed) return;
                                        progCur = i;
                                        progPanel.Invalidate();
                                        lblProg.Text = "[" + (i + 1) + "/" + targets.Count + "] Analizez: " + shortName;
                                    });

                                    if (string.IsNullOrEmpty(full) || !File.Exists(full))
                                    {
                                        skipped++;
                                        processed++;
                                        continue;
                                    }

                                    try
                                    {
                                        var det = DetectEntryMetadata(entry, full, ocrMode, ocrWorker, online);
                                        if (det.UsedOcr) ocrCount++;
                                        entry.ApplyDetectedMetadata(det);
                                        enriched++;

                                        if (doRename)
                                        {
                                            string err;
                                            if (LibraryStore.RenameEntryToSuggested(rootFolder, entry, orgMode, out err))
                                                renamed++;
                                        }
                                    }
                                    catch (OperationCanceledException) { throw; }
                                    catch { errors++; }

                                    processed++;
                                    if (processed % 5 == 0) LibraryStore.Save();

                                    int curDone = processed, curEnr = enriched, curRen = renamed, curOcr = ocrCount, curErr = errors;
                                    BeginInvokeSafe(() =>
                                    {
                                        if (f.IsDisposed) return;
                                        progCur = curDone;
                                        progPanel.Invalidate();
                                        lblStats.Text = "Procesate: " + curDone + "/" + targets.Count +
                                            "  ·  Actualizate: " + curEnr +
                                            "  ·  Redenumite: " + curRen +
                                            "  ·  Cu OCR: " + curOcr +
                                            (curErr > 0 ? "  ·  Erori: " + curErr : "");
                                    });
                                }
                            }
                            if (online != null) online.SaveCache();
                            LibraryAuthorCanonicalizer.Apply(LibraryStore.Snapshot());
                            LibraryStore.Save();
                        }, token);

                        if (!f.IsDisposed)
                        {
                            progCur = progMax;
                            progPanel.Invalidate();
                            lblProg.Text = "Detecție finalizată: " + enriched + " lucrări analizate" +
                                (renamed > 0 ? ", " + renamed + " redenumite." : ".");
                            lblStats.Text = "Procesate: " + processed + "/" + targets.Count +
                                "  ·  Actualizate: " + enriched +
                                "  ·  Redenumite: " + renamed +
                                "  ·  Cu OCR: " + ocrCount +
                                (skipped > 0 ? "  ·  Lipsă disc: " + skipped : "") +
                                (errors > 0 ? "  ·  Erori: " + errors : "");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        LibraryStore.Save();
                        if (!f.IsDisposed)
                            lblProg.Text = "Detecție oprită de utilizator (" + processed + " din " + targets.Count + " procesate).";
                    }
                    catch (Exception ex)
                    {
                        if (!f.IsDisposed)
                            lblProg.Text = "Eroare la detecție: " + ex.Message;
                    }
                    finally
                    {
                        running = false;
                        try { showDictNotice(MetadataDetector.SpellLexicon.TakeMissingLanguages(), MetadataDetector.OcrSupport.TakeMissing()); } catch { }
                        RebuildLibraryList();
                        SetStatus("Detecție metadate: " + enriched + " actualizate, " + renamed + " redenumite.", errors > 0 ? Tone.Warning : Tone.Success);
                        if (!f.IsDisposed)
                        {
                            btnStart.Enabled = true;
                            cmbScope.Enabled = true;
                            chkOcr.Enabled = true;
                            chkOnline.Enabled = true;
                            chkRename.Enabled = true;
                            btnClose.Enabled = true;
                            btnClose.Text = "Închide";
                            btnClose.Fit();
                        }
                        if (cts != null) { cts.Dispose(); cts = null; }
                    }
                };

                Stack(f,
                    dictBanner,
                    FieldCaption("Lucrări de analizat"), cmbScope, Gap(DockStyle.Top, 10),
                    chkOcr, chkOnline, chkRename, Gap(DockStyle.Top, 12),
                    progPanel, Gap(DockStyle.Top, 8),
                    lblProg, lblStats,
                    btns);

                f.ShowDialog(this);
            }
        }

        /// <summary>Panoul care recomandă instalarea dicționarului unei limbi în Windows (ascuns până e nevoie).</summary>
        Panel BuildDictionaryNotice(Form owner)
        {
            var accent = Theme.Ink(0xFBBF24);
            var panel = new Panel { Dock = DockStyle.Top, Height = S(168), Visible = false, BackColor = Theme.Mix(Theme.Surface, accent, 0.10f), Padding = new Padding(S(14), S(10), S(12), S(8)) };
            panel.Paint += (s, e) =>
            {
                using (var b = new SolidBrush(accent)) e.Graphics.FillRectangle(b, 0, 0, S(4), panel.Height);
            };
            var lbl = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Small, UseMnemonic = false, BackColor = panel.BackColor };
            var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(38), FlowDirection = FlowDirection.LeftToRight, BackColor = panel.BackColor, WrapContents = false };
            var bWin = new NeonButton(Platform.IsLinux ? "Instalează din sistem" : "Instalează în Windows", GCheck, ButtonKind.Primary) { Margin = new Padding(0, 0, S(8), 0) };
            var bMore = new NeonButton("Alte variante…", null, ButtonKind.Secondary) { Margin = new Padding(0, 0, S(8), 0) };
            var bOff = new NeonButton("Nu mai arăta", null, ButtonKind.Ghost) { Margin = new Padding(0) };
            bWin.Click += async (s, e) =>
            {
                var langs = panel.Tag as List<string>;
                if (langs == null || langs.Count == 0) return;
                bWin.Enabled = false;
                try { await InstallLanguagesInWindows(owner, langs); }
                finally { if (!bWin.IsDisposed) bWin.Enabled = true; }
            };
            bMore.Click += (s, e) => OpenLanguagesDialog(panel.Tag as List<string>);
            bOff.Click += (s, e) =>
            {
                var langs = panel.Tag as List<string>;
                if (langs != null)
                {
                    var off = new HashSet<string>((settings.DictNoticeOff ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
                    foreach (var l in langs) off.Add(l);
                    settings.DictNoticeOff = string.Join(",", off);
                    settings.Save();
                }
                if (panel.Visible)
                {
                    panel.Visible = false;
                    owner.ClientSize = new Size(owner.ClientSize.Width, owner.ClientSize.Height - panel.Height - S(10));
                }
            };
            row.Controls.Add(bWin);
            row.Controls.Add(bMore);
            row.Controls.Add(bOff);
            panel.Controls.Add(lbl);
            panel.Controls.Add(row);
            return panel;
        }

        void ExportLibraryToXlsx()
        {
            var entries = LibraryStore.Snapshot();
            if (entries.Count == 0)
            {
                SetStatus("Biblioteca este goală — nu există lucrări de exportat.", Tone.Warning);
                return;
            }
            var sfd = new { FileName = FolderPicker.SaveFile(this, "Exportă catalogul bibliotecii în Excel (.xlsx)", "Registru Excel (*.xlsx)|*.xlsx", "xlsx",
                "Biblioteca_" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".xlsx") };
            {
                if (sfd.FileName == null) return;
                try
                {
                    var ordered = entries
                        .OrderBy(e => Relevance.Fold(e.AuthorSortKey))
                        .ThenBy(e => Relevance.Fold(e.DisplayName))
                        .Select(e => e.ToDetectedMetadata(settings.DownloadFolder))
                        .ToList();
                    MetadataDetector.XlsxExporter.Export(sfd.FileName, ordered);
                    string msg = "Catalog exportat în Excel (" + ordered.Count + " lucrări): " + Path.GetFileName(sfd.FileName);
                    SetStatus(msg, Tone.Success);
                    ShowToast(GSave, Theme.Success, "Export Excel reușit", ordered.Count + " lucrări salvate · clic pentru a deschide", sfd.FileName);
                }
                catch (Exception ex)
                {
                    SetStatus("Eroare la exportul Excel: " + ex.Message, Tone.Error);
                    MessageBox.Show(this, "Nu am putut salva fișierul Excel:\n\n" + ex.Message, "Export Excel", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        void DeleteSelectedLibraryFiles()
        {
            var sel = SelectedDownloads().Where(x => x.Meta != null).ToList();
            if (sel.Count == 0) return;
            string msg = sel.Count == 1
                ? "Ștergi definitiv fișierul de pe disc?\n" + sel[0].FilePath
                : "Ștergi definitiv cele " + sel.Count + " fișiere selectate de pe disc?";
            if (MessageBox.Show(this, msg, "Șterge din bibliotecă", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            foreach (var d in sel)
            {
                try { if (!string.IsNullOrEmpty(d.FilePath) && File.Exists(d.FilePath)) File.Delete(d.FilePath); } catch { }
                LibraryStore.RemoveEntry(d.LibraryEntryId);
                sessionQueue.Remove(d);
            }
            RebuildLibraryList();
            SetStatus("Fișierele selectate au fost șterse.");
        }
    }
}
