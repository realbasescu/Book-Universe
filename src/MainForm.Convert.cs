using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Convertorul din pagina Descărcări: dialogul de alegere a formatului, conversia și instalarea Calibre.</summary>
    public partial class MainForm
    {
        bool calibreInstalling;

        const string BookFilter = "Cărți|*.epub;*.mobi;*.azw;*.azw3;*.prc;*.fb2;*.pdf;*.djvu;*.txt;*.docx;*.odt;*.rtf;*.htmlz;*.html;*.htm;*.lit;*.cbz;*.cbr|Toate fișierele|*.*";

        /// <summary>Convertește fișierul descărcării selectate; fără selecție, se alege un fișier de pe disc.</summary>
        void ConvertSelected()
        {
            var sel = SelectedDownloads();
            var d = sel.FirstOrDefault(x => x.State == DownloadState.Done && x.FilePath != null && File.Exists(x.FilePath));
            string path = d != null ? d.FilePath : null;
            if (path == null && sel.Count > 0)
            {
                SetStatus("Se poate converti doar un fișier descărcat complet. Selectează un rând „Terminat” sau deselectează tot ca să alegi un fișier de pe disc.");
                return;
            }
            if (path == null)
            {
                path = FolderPicker.OpenFile(this, "Alege cartea de convertit", BookFilter, settings.DownloadFolder);
                if (path == null) return;
            }
            if (!Converter.CanRead(path))
            {
                MessageBox.Show(this, "Fișierele ." + Converter.ExtOf(path) + " nu pot fi convertite.\nFormatele acceptate: EPUB, MOBI, AZW3, FB2, PDF, DJVU, TXT, DOCX, RTF, HTML și altele.",
                    "Convertește", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ShowConvertDialog(path);
        }

        void ShowConvertDialog(string path)
        {
            ConvertOption chosen = null;
            bool install = false;
            string ext = Converter.ExtOf(path);
            using (var f = new Form { Text = "Convertește", ClientSize = new Size(S(600), S(420)), StartPosition = FormStartPosition.CenterParent, Font = Theme.UI, MinimizeBox = false, MaximizeBox = false, ShowIcon = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = Theme.Bg, ForeColor = Theme.Text, Padding = new Padding(S(20), S(16), S(20), S(14)) })
            {
                f.HandleCreated += (s, e) => Theme.DarkTitleBar(f);
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }
                var file = new Label { Dock = DockStyle.Top, Height = S(26), BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.UIBold, UseMnemonic = false, AutoEllipsis = true, Text = Path.GetFileName(path) };
                var meta = new Label { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.Bg, ForeColor = Theme.Muted, Font = Theme.Small, UseMnemonic = false,
                    Text = ext.ToUpperInvariant() + "  ·  " + DownloadItem.FormatSize(size) + "  ·  fișierul nou se salvează lângă original" };
                var cap = new Label { Dock = DockStyle.Top, Height = S(24), BackColor = Theme.Bg, ForeColor = Theme.Muted, Font = Theme.SmallBold, Text = "CONVERTEȘTE ÎN" };
                var combo = new DarkCombo { Dock = DockStyle.Top };
                var hint = new Label { Dock = DockStyle.Top, Height = S(72), BackColor = Theme.Bg, ForeColor = Theme.Muted, Font = Theme.Small, UseMnemonic = false, Padding = new Padding(0, S(8), 0, 0) };
                var engine = new Label { Dock = DockStyle.Top, Height = S(48), BackColor = Theme.Bg, Font = Theme.UI, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
                var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg, WrapContents = false, Padding = new Padding(0, S(4), 0, 0) };
                var bInstall = new NeonButton("Instalează Calibre", GDownload, ButtonKind.Secondary);
                var bPage = new NeonButton("Pagina oficială", GOpen, ButtonKind.Ghost);
                var bBrowse = new NeonButton("Am Calibre portabil…", GFolder, ButtonKind.Ghost);
                string ocrRoText = Platform.IsLinux ? (PdfOcr.Available ? "Adaugă limba română la OCR" : "Instalează OCR-ul (Tesseract)") : "Adaugă limba română la OCR";
                var bOcrRo = new NeonButton(ocrRoText, GDownload, ButtonKind.Secondary);
                closeTips.SetToolTip(bOcrRo, Platform.IsLinux
                    ? "Tesseract OCR și Poppler din depozitele distribuției (sistemul cere parola de administrator), plus limba română pentru Tesseract."
                    : "Componenta Windows pentru recunoașterea textului în limba română (câțiva MB). Windows cere permisiunea de administrator.");
                tools.Controls.AddRange(new Control[] { bInstall, bPage, bBrowse, bOcrRo });

                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(8), 0, 0) };
                var ok = new NeonButton("Convertește", GConvert, ButtonKind.Primary) { Margin = new Padding(0) };
                var cancel = new NeonButton("Închide", null, ButtonKind.Secondary);
                buttons.Controls.AddRange(new Control[] { ok, cancel });
                f.CancelButton = cancel;
                f.AcceptButton = ok;

                Action fill = () =>
                {
                    string keep = combo.SelectedItem is ConvertOption ? ((ConvertOption)combo.SelectedItem).Ext : null;
                    combo.Items.Clear();
                    foreach (var o in Converter.OptionsFor(path)) combo.Items.Add(o);
                    int idx = keep != null ? combo.Items.Cast<ConvertOption>().ToList().FindIndex(o => o.Ext == keep) : -1;
                    if (idx < 0) idx = combo.Items.Cast<ConvertOption>().ToList().FindIndex(o => o.Ext == (ext == "epub" ? "azw3" : "epub"));
                    combo.SelectedIndex = combo.Items.Count == 0 ? -1 : Math.Max(0, idx);
                };
                Action refresh = () =>
                {
                    var o = combo.SelectedItem as ConvertOption;
                    if (o == null) { ok.Enabled = false; return; }
                    hint.Text = o.Hint ?? "";
                    bool calibre = o.NeedsCalibre;
                    if (o.Available)
                    {
                        engine.Text = "✓  Conversia se face cu " + Converter.EngineName(o.Engine) + ".";
                        engine.ForeColor = Theme.Success;
                    }
                    else
                    {
                        engine.Text = calibre ? (calibreInstalling ? "Calibre se instalează acum; conversia pornește când e gata." : "Pentru acest format e nevoie de Calibre (gratuit, open source), care nu e instalat." +
                                                         (Converter.CanInstallCalibre ? (Platform.IsLinux ? " Se poate instala de aici: arhiva oficială se descarcă de pe GitHub și se despachetează în folderul aplicației." : " Se poate instala de aici: se descarcă în câteva secunde, apoi Windows cere confirmarea ta.") : ""))
                                              : "DJVU → PDF are nevoie de DjVuLibre (gratuit), care nu e instalat." +
                                                (Platform.IsLinux && LinuxPackages.TerminalCommand(LinuxPackages.Packages("djvulibre")) != null ? " Instalează-l cu: " + LinuxPackages.TerminalCommand(LinuxPackages.Packages("djvulibre")) : "");
                        engine.ForeColor = Theme.Warning;
                    }
                    bool ocrRo = (o.Engine == ConvertEngine.WindowsOcr && !PdfOcr.HasRomanian) ||
                                 (Platform.IsLinux && !PdfOcr.Available && Converter.IsScannedPdf(path) && LinuxPackages.CanInstall);
                    tools.Visible = !o.Available || ocrRo;
                    bInstall.Visible = calibre && !o.Available && !calibreInstalling && Converter.CanInstallCalibre;
                    bBrowse.Visible = calibre && !o.Available;
                    bPage.Visible = !o.Available;
                    bOcrRo.Visible = ocrRo;
                    ok.Text = o.Available ? "Convertește" : (calibre && Converter.CanInstallCalibre && !calibreInstalling ? "Instalează și convertește" : "Convertește");
                    ok.Fit();
                    ok.Enabled = o.Available || (calibre && Converter.CanInstallCalibre);
                };
                combo.SelectedIndexChanged += (s, e) => refresh();
                bPage.Click += (s, e) =>
                {
                    var o = combo.SelectedItem as ConvertOption;
                    OpenUrl(o != null && o.Engine == ConvertEngine.DjVuLibre ? Converter.DjVuLibrePage : Converter.CalibrePage);
                };
                bBrowse.Click += (s, e) =>
                {
                    string exe = Converter.CalibreExe;
                    string picked = FolderPicker.OpenFile(f, "Alege " + exe + " (din folderul Calibre)", exe + "|" + exe, null);
                    if (picked == null) return;
                    settings.CalibrePath = Converter.CalibreOverride = picked;
                    settings.Save();
                    fill();
                    refresh();
                };
                Action<bool> accept = withInstall =>
                {
                    chosen = combo.SelectedItem as ConvertOption;
                    install = withInstall;
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                bInstall.Click += (s, e) => accept(true);
                ok.Click += (s, e) =>
                {
                    var o = combo.SelectedItem as ConvertOption;
                    if (o == null) return;
                    accept(!o.Available);
                };
                cancel.Click += (s, e) => f.Close();
                bOcrRo.Click += (s, e) =>
                {
                    bOcrRo.Enabled = false;
                    bOcrRo.Text = "Se adaugă limba română…";
                    bOcrRo.Fit();
                    Task.Run(() => AddRomanianOcr()).ContinueWith(t => BeginInvokeSafe(() =>
                    {
                        if (f.IsDisposed) return;
                        bOcrRo.Enabled = true;
                        bOcrRo.Text = Platform.IsLinux && !PdfOcr.Available ? "Instalează OCR-ul (Tesseract)" : "Adaugă limba română la OCR";
                        bOcrRo.Fit();
                        if (t.Result != null) MessageBox.Show(f, t.Result, "OCR în limba română", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        fill();
                        refresh();
                    }));
                };

                Stack(f, file, meta, cap, combo, hint, engine, tools, buttons);
                fill();
                refresh();
                if (combo.Items.Count == 0)
                {
                    MessageBox.Show(this, "Nu există formate în care să se poată converti acest fișier.", "Convertește");
                    return;
                }
                if (f.ShowDialog(this) != DialogResult.OK || chosen == null) return;
            }

            if (!install) { StartConversion(path, chosen); return; }
            if (!chosen.NeedsCalibre) return;
            string target = chosen.Ext;
            StartCalibreInstall(() =>
            {
                var again = Converter.OptionsFor(path).FirstOrDefault(o => o.Ext == target && o.Available);
                if (again != null) StartConversion(path, again);
            });
        }

        /// <summary>
        /// Adaugă limba română la OCR-ul din Windows (Add-WindowsCapability, cu drepturi de administrator, câțiva MB).
        /// Întoarce null dacă a mers, altfel ce s-a întâmplat.
        /// </summary>
        static string AddRomanianOcr()
        {
            if (Platform.IsLinux)
            {
                try
                {
                    string err = LanguagePacks.InstallLinuxOcr(new[] { "ro" }, null, CancellationToken.None).GetAwaiter().GetResult();
                    if (err != null) return err;
                    return PdfOcr.HasRomanian ? null : "Tesseract s-a instalat, dar nu are limba română.";
                }
                catch (Exception ex) { return ex.Message; }
            }
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                    "-NoProfile -ExecutionPolicy Bypass -Command \"Write-Host 'Se adaugă limba română pentru recunoașterea textului (OCR)…'; Add-WindowsCapability -Online -Name '" + PdfOcr.RomanianCapability + "' | Out-Null\"")
                    { UseShellExecute = true, Verb = "runas" };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return "Nu am putut porni PowerShell.";
                    p.WaitForExit();
                }
                return PdfOcr.HasRomanian ? null : "Windows nu a adăugat limba română. Se poate adăuga și din Setări → Timp și limbă → Limbă → Română → Opțiuni.";
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                return ex.NativeErrorCode == 1223 ? "Windows a cerut permisiunea de administrator și nu a primit-o." : ex.Message;
            }
            catch (Exception ex) { return ex.Message; }
        }

        void StartConversion(string path, ConvertOption opt)
        {
            string relSrc = LibraryStore.RelPathOf(settings.DownloadFolder, path);
            var srcEntry = LibraryStore.FindByRelPath(relSrc);
            LibraryEntry convMeta = null;
            if (srcEntry != null)
            {
                convMeta = new LibraryEntry
                {
                    IsArticle = srcEntry.IsArticle,
                    Title = srcEntry.Title,
                    Authors = srcEntry.Authors.ToList(),
                    Year = srcEntry.Year,
                    Venue = srcEntry.Venue,
                    Language = srcEntry.Language,
                    Doi = srcEntry.Doi,
                    Isbn = srcEntry.Isbn,
                    ConvertedFromId = srcEntry.Id,
                    Origin = "converted",
                    Source = "Convertor",
                };
            }
            var item = new DownloadItem
            {
                IsConversion = true,
                Name = Path.GetFileNameWithoutExtension(path) + "." + opt.Ext,
                Source = "Convertor",
                Folder = Path.GetDirectoryName(path),
                Target = opt.Ext.ToUpperInvariant(),
                State = DownloadState.Resolving,
                Detail = "Pregătesc conversia în " + opt.Ext.ToUpperInvariant() + "…",
                Meta = convMeta,
                IsBook = convMeta == null || !convMeta.IsArticle,
            };
            AddDownloadRow(item);
            if (!pageDownloads.Visible) ShowPage(pageDownloads, navDownloads);
            SetStatus("Convertesc " + Path.GetFileName(path) + " în " + opt.Ext.ToUpperInvariant() + "…");
            Task.Run(async () =>
            {
                await Converter.Run(item, path, opt, item.Cts.Token).ConfigureAwait(false);
                BeginInvokeSafe(() => OnConversionFinished(item));
            });
        }

        void OnConversionFinished(DownloadItem d)
        {
            if (d.State == DownloadState.Done)
            {
                RegisterFinishedDownload(d, true);
                RebuildLibraryList();
                SetStatus("Convertit: " + Path.GetFileName(d.FilePath));
                ShowToast(GCheck, Theme.Success, "Conversie terminată", Path.GetFileName(d.FilePath) + "  ·  clic pentru a deschide", d.FilePath);
            }
            else if (d.State == DownloadState.Failed)
            {
                RefreshDownloadRow(d);
                SetStatus("Conversia a eșuat: " + d.Detail);
                ShowToast(GWarn, Theme.Danger, "Conversia a eșuat", d.Detail + "  ·  detalii în Jurnal", null);
            }
            else
            {
                RefreshDownloadRow(d);
                SetStatus("Conversie anulată.");
            }
        }

        /// <summary>Instalează Calibre cu winget, ca rând în Descărcări; apoi rulează „then” (conversia cerută).</summary>
        void StartCalibreInstall(Action then)
        {
            if (calibreInstalling) { SetStatus("Calibre se instalează deja."); return; }
            calibreInstalling = true;
            var item = new DownloadItem
            {
                IsConversion = true,
                Name = "Calibre — convertorul de cărți",
                Source = "Convertor",
                Folder = settings.DownloadFolder,
                State = DownloadState.Resolving,
                Detail = "Pregătesc instalarea Calibre…",
            };
            AddDownloadRow(item);
            if (!pageDownloads.Visible) ShowPage(pageDownloads, navDownloads);
            Task.Run(async () =>
            {
                try
                {
                    await Converter.InstallCalibre(item, item.Cts.Token).ConfigureAwait(false);
                    item.Percent = 100;
                    item.State = DownloadState.Done;
                    item.Note = "Calibre e instalat";
                }
                catch (OperationCanceledException) { item.State = DownloadState.Canceled; item.Log("Anulat."); }
                catch (Exception ex)
                {
                    item.State = DownloadState.Failed;
                    item.Detail = Http.Inner(ex).Message;
                    item.Log("Eșuat: " + item.Detail);
                }
                item.Notify();
                BeginInvokeSafe(() =>
                {
                    calibreInstalling = false;
                    RefreshDownloadRow(item);
                    if (item.State == DownloadState.Done)
                    {
                        ShowToast(GCheck, Theme.Success, "Calibre e instalat", "Conversia pornește acum.", null);
                        then();
                    }
                    else if (item.State == DownloadState.Failed)
                    {
                        var r = MessageBox.Show(this, "Instalarea automată a Calibre a eșuat:\n" + item.Detail +
                            "\n\nDeschid pagina oficială ca să-l instalezi manual? După instalare, conversia merge din butonul „Convertește”.",
                            "Calibre", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (r == DialogResult.Yes) OpenUrl(Converter.CalibrePage);
                    }
                });
            });
        }
    }
}
