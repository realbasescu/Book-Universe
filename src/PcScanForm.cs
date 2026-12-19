using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Banner animat care arată grafic gestul: Ctrl apăsat + click stânga ținut apăsat și tras peste rânduri.
    /// </summary>
    internal sealed class CtrlDragHintPanel : Control
    {
        public event EventHandler Dismissed;
        public string HintText = "Selecție rapidă: ține apăsat Ctrl + click stânga și trage cursorul peste rânduri pentru a bifa sau debifa mai multe lucrări deodată. Dublu-clic pe un rând deschide fișierul pentru verificare.";
        readonly System.Windows.Forms.Timer timer;
        float phase;
        Rectangle closeRect;

        public CtrlDragHintPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            timer = new System.Windows.Forms.Timer { Interval = 33 };
            timer.Tick += (s, e) =>
            {
                if (!Visible || !IsHandleCreated) return;
                var frm = FindForm();
                if (frm != null && frm.WindowState == FormWindowState.Minimized) return;
                phase = (phase + 0.015f) % 1f;
                Invalidate();
            };
            timer.Start();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = closeRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (closeRect.Contains(e.Location) && Dismissed != null) Dismissed(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            var card = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var p = Theme.Round(card, Theme.S(8)))
            using (var b = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Accent, 0.08f)))
            using (var pen = new Pen(Color.FromArgb(120, Theme.Accent), 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }

            // zona grafică animată din stânga
            int gx = Theme.S(12), gy = Theme.S(8), gh = Height - Theme.S(16);
            bool ctrlDown = phase >= 0.08f && phase <= 0.86f;
            float dragT = Math.Max(0f, Math.Min(1f, (phase - 0.16f) / 0.60f));

            // 1. Tasta Ctrl
            var keyRc = new Rectangle(gx, gy + (gh - Theme.S(26)) / 2 + (ctrlDown ? Theme.S(2) : 0), Theme.S(40), Theme.S(24));
            using (var kp = Theme.Round(keyRc, Theme.S(5)))
            using (var kb = new SolidBrush(ctrlDown ? Theme.Accent : Theme.Surface2))
            using (var kpen = new Pen(ctrlDown ? Theme.Accent : Theme.Border, 1.2f))
            {
                g.FillPath(kb, kp);
                g.DrawPath(kpen, kp);
            }
            TextRenderer.DrawText(g, "Ctrl", Theme.SmallBold, keyRc, ctrlDown ? Theme.OnAccent : Theme.TextSoft,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(g, "+", Theme.UIBold, new Rectangle(keyRc.Right + Theme.S(3), gy, Theme.S(14), gh), Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);

            // 2. Mini listă de 4 rânduri bifate progresiv în timpul drag-ului
            int listX = keyRc.Right + Theme.S(20);
            int listW = Theme.S(128);
            int rowH = Math.Max(Theme.S(10), (gh - Theme.S(4)) / 4);
            int checkedCount = dragT <= 0f ? 0 : Math.Min(4, (int)Math.Ceiling(dragT * 4f));

            for (int r = 0; r < 4; r++)
            {
                int ry = gy + Theme.S(2) + r * rowH;
                bool isTicked = (r < checkedCount) && phase < 0.94f;
                var rr = new Rectangle(listX, ry, listW, rowH - 2);
                using (var rb = new SolidBrush(isTicked ? Color.FromArgb(45, Theme.Accent) : Theme.Surface2))
                    g.FillRectangle(rb, rr);

                var cb = new Rectangle(listX + Theme.S(3), ry + (rr.Height - Theme.S(8)) / 2, Theme.S(8), Theme.S(8));
                using (var cpen = new Pen(isTicked ? Theme.Accent : Theme.Muted, 1.2f)) g.DrawRectangle(cpen, cb);
                if (isTicked)
                {
                    using (var tpen = new Pen(Theme.Accent, 1.6f))
                        g.DrawLines(tpen, new[]
                        {
                            new Point(cb.X + 1, cb.Y + cb.Height / 2),
                            new Point(cb.X + cb.Width / 2 - 1, cb.Bottom - 2),
                            new Point(cb.Right - 1, cb.Y + 2)
                        });
                }
                using (var lineB = new SolidBrush(isTicked ? Theme.TextSoft : Theme.Muted))
                    g.FillRectangle(lineB, cb.Right + Theme.S(5), ry + rr.Height / 2 - 1, Theme.S(76) - (r % 2) * Theme.S(16), Theme.S(3));
            }

            // 3. Cursor de mouse care alunecă pe verticală peste rânduri
            float curY = gy + Theme.S(4) + dragT * (rowH * 3.2f);
            float curX = listX + Theme.S(92) + (float)Math.Sin(dragT * Math.PI) * Theme.S(6);
            if (ctrlDown)
            {
                using (var halo = new SolidBrush(Color.FromArgb(75, Theme.Accent)))
                    g.FillEllipse(halo, curX - Theme.S(6), curY - Theme.S(6), Theme.S(12), Theme.S(12));
            }
            var pts = new[]
            {
                new PointF(curX, curY),
                new PointF(curX, curY + Theme.S(12)),
                new PointF(curX + Theme.S(4), curY + Theme.S(9)),
                new PointF(curX + Theme.S(9), curY + Theme.S(9))
            };
            using (var cb = new SolidBrush(Theme.Text)) g.FillPolygon(cb, pts);
            using (var cp = new Pen(Theme.Bg, 1f)) g.DrawPolygon(cp, pts);

            // textul explicativ
            int textX = listX + listW + Theme.S(16);
            closeRect = new Rectangle(Width - Theme.S(30), Theme.S(6), Theme.S(22), Theme.S(22));
            var txtRc = new Rectangle(textX, Theme.S(6), closeRect.Left - textX - Theme.S(8), Height - Theme.S(12));
            TextRenderer.DrawText(g,
                HintText ?? "",
                Theme.SmallBold, txtRc, Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

            TextRenderer.DrawText(g, "×", Theme.Title, closeRect, Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Panou dedicat de progres în timp real pentru căutarea cărților în computer (etapă, procent, timp estimat, dosar curent).
    /// </summary>
    sealed class ScanProgressPanel : Control
    {
        readonly System.Windows.Forms.Timer animTimer;
        bool scanning;
        bool canceled;
        string errorText = "";
        PcScanProgress progress = new PcScanProgress();
        float shimmerPhase;

        public ScanProgressPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            animTimer = new System.Windows.Forms.Timer { Interval = 35 };
            animTimer.Tick += (s, e) =>
            {
                shimmerPhase = (shimmerPhase + 0.03f) % 1.4f;
                Invalidate();
            };
        }

        public void SetIdle()
        {
            scanning = false;
            canceled = false;
            errorText = "";
            progress = new PcScanProgress();
            animTimer.Stop();
            Invalidate();
        }

        public void SetScanning(PcScanProgress p)
        {
            scanning = true;
            canceled = false;
            errorText = "";
            progress = p ?? new PcScanProgress();
            if (!animTimer.Enabled) animTimer.Start();
            Invalidate();
        }

        public void SetFinished(PcScanProgress finalProg, bool wasCanceled, string err)
        {
            scanning = false;
            canceled = wasCanceled;
            errorText = err ?? "";
            progress = finalProg ?? progress;
            animTimer.Stop();
            Invalidate();
        }

        static string FormatEta(int sec)
        {
            if (sec < 0) return "Se estimează durata…";
            if (sec <= 2) return "Mai puțin de 2 secunde…";
            if (sec < 60) return "Timp rămas: ~" + sec + " sec";
            return "Timp rămas: ~" + (sec / 60) + " min " + (sec % 60) + " sec";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            var card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color edge = scanning ? Color.FromArgb(150, Theme.Accent)
                       : errorText.Length > 0 ? Color.FromArgb(160, Theme.Danger)
                       : Theme.Border;
            using (var p = Theme.Round(card, Theme.Sf(10)))
            using (var b = new SolidBrush(Theme.Surface))
            using (var pen = new Pen(edge, 1f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }

            int padX = Theme.S(14);
            int topY = Theme.S(7);
            int rowH = Theme.S(20);
            int midY = Theme.S(31);
            int barH = Theme.S(7);
            int botY = Theme.S(42);

            // 1. Rândul de sus: stare + ETA în dreapta
            string rightText = scanning ? FormatEta(progress.EstimatedRemainingSeconds)
                             : progress.ElapsedSeconds > 0 ? ("Durată: " + progress.ElapsedSeconds.ToString("0.0") + " s")
                             : "";
            int rightW = rightText.Length > 0 ? TextRenderer.MeasureText(rightText, Theme.SmallBold).Width + Theme.S(14) : 0;

            int leftX = padX;
            if (scanning)
            {
                float d = Theme.Sf(14);
                Spinner.Draw(g, new RectangleF(leftX, topY + (rowH - d) / 2f, d, d), Theme.Accent, Theme.Sf(2));
                leftX += Theme.S(22);
            }

            string title;
            Color titleCol = Theme.Text;
            if (scanning)
            {
                if (progress.Phase == "discover")
                {
                    title = "Pasul 1/2: Parcurg folderele…  " + progress.FoldersScanned + " foldere · " + progress.TotalCandidateFiles + " documente găsite";
                }
                else
                {
                    int pct = Math.Max(0, Math.Min(100, (int)Math.Round(progress.Percent)));
                    title = "Pasul 2/2: Analizez documentele…  " + pct + "%  (" + progress.AnalyzedFiles + " din " + progress.TotalCandidateFiles + ")";
                }
            }
            else if (errorText.Length > 0)
            {
                title = "Eroare la scanare: " + errorText;
                titleCol = Theme.Danger;
            }
            else if (canceled)
            {
                title = "Scanare oprită de utilizator.";
                titleCol = Theme.Warning;
            }
            else if (progress.Phase == "done")
            {
                title = "Scanare finalizată — " + progress.BooksFound + " cărți, " + progress.ArticlesFound + " articole găsite" +
                        (progress.DuplicatesFound > 0 ? " · " + progress.DuplicatesFound + " dubluri exacte protejate" : "");
                titleCol = Theme.Success;
            }
            else
            {
                title = "Alege zonele de mai sus și apasă „Pornește scanarea”.";
                titleCol = Theme.TextSoft;
            }

            var leftRc = new Rectangle(leftX, topY, Math.Max(40, Width - leftX - padX - rightW), rowH);
            TextRenderer.DrawText(g, title, Theme.UIBold, leftRc, titleCol,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (rightW > 0)
            {
                var rightRc = new Rectangle(Width - padX - rightW, topY, rightW, rowH);
                TextRenderer.DrawText(g, rightText, Theme.SmallBold, rightRc, scanning ? Theme.Accent : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            }

            // 2. Bara de progres
            var track = new RectangleF(padX, midY, Math.Max(20, Width - padX * 2), barH);
            using (var tp = Theme.Round(track, barH / 2f))
            using (var tb = new SolidBrush(Theme.Surface2))
                g.FillPath(tb, tp);

            float pctVal = scanning ? (float)Math.Max(2.0, Math.Min(100.0, progress.Percent))
                         : progress.Phase == "done" ? 100f
                         : 0f;
            if (pctVal > 0f)
            {
                float fw = Math.Max(barH, track.Width * (pctVal / 100f));
                var fillRc = new RectangleF(track.X, track.Y, Math.Min(track.Width, fw), track.Height);
                using (var fp = Theme.Round(fillRc, barH / 2f))
                using (var fb = Theme.AccentBrush(fillRc, 1f))
                    g.FillPath(fb, fp);

                if (scanning && fillRc.Width > Theme.Sf(20))
                {
                    float sx = fillRc.X + (shimmerPhase - 0.2f) * fillRc.Width;
                    float sw = Math.Min(Theme.Sf(60), fillRc.Width * 0.35f);
                    var clip = g.Save();
                    using (var fp = Theme.Round(fillRc, barH / 2f)) g.SetClip(fp);
                    var sRc = new RectangleF(sx, fillRc.Y, sw, fillRc.Height);
                    using (var sb = new LinearGradientBrush(sRc, Color.FromArgb(0, Color.White), Color.FromArgb(95, Color.White), LinearGradientMode.Horizontal))
                    {
                        var cb = new ColorBlend(3) { Colors = new[] { Color.FromArgb(0, Color.White), Color.FromArgb(95, Color.White), Color.FromArgb(0, Color.White) }, Positions = new[] { 0f, 0.5f, 1f } };
                        sb.InterpolationColors = cb;
                        g.FillRectangle(sb, sRc);
                    }
                    g.Restore(clip);
                }
            }

            // 3. Rândul de jos: statistici găsite + folder curent
            string sub;
            if (scanning || progress.Phase == "done")
            {
                string dir = progress.CurrentFolder ?? "";
                if (dir.Length > 58) dir = "…" + dir.Substring(dir.Length - 55);
                sub = "Găsite până acum: " + progress.BooksFound + " cărți · " + progress.ArticlesFound + " articole" +
                      (progress.DuplicatesFound > 0 ? " · " + progress.DuplicatesFound + " dubluri" : "") +
                      (scanning && dir.Length > 0 ? "   |   " + dir : "   ·   Bifează lucrările dorite și apasă Importă.");
            }
            else
            {
                sub = "Aplicația exclude automat facturile, adeverințele și PDF-urile administrative și reține selecțiile tale între update-uri.";
            }
            var botRc = new Rectangle(padX, botY, Math.Max(40, Width - padX * 2), Theme.S(18));
            TextRenderer.DrawText(g, sub, Theme.Small, botRc, Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) animTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Fereastră de căutare a cărților și articolelor în tot computerul, cu filtrare inteligentă,
    /// selecție Ctrl+click+drag, previzualizare/deschidere fișier și memorie persistentă între versiuni.
    /// </summary>
    public sealed class PcScanForm : Form
    {
        public bool DidImport { get; private set; }

        readonly string appDownloadFolder;
        readonly string orgMode;
        readonly Func<string, bool> isInLibrary;

        readonly List<CheckBox> rootChecks = new List<CheckBox>();
        readonly List<string> customRoots = new List<string>();
        List<ScanCandidate> allFound = new List<ScanCandidate>();
        List<ScanCandidate> visibleRows = new List<ScanCandidate>();

        NeonButton btnStartStop, btnImport, btnCheckNew, btnUncheckAll;
        CheckBox chkIncludeFiltered, chkIncludeOffice;
        InputBox txtSearch;
        DarkCombo cmbFilter;
        RadioButton rbCopy, rbMove;
        Label lblCount, lblEmptyScan;
        ScanProgressPanel progressPanel;
        CtrlDragHintPanel hintBanner;
        DarkListView lvScan;
        PcScanProgress lastProgress = new PcScanProgress();

        CancellationTokenSource cts;
        bool isCtrlDragging;
        bool dragTargetCheck;
        int lastDragIdx = -1;

        static int S(int px) { return Theme.S(px); }

        public PcScanForm(string appDownloadFolder, string orgMode, Func<string, bool> isAlreadyInLibrary)
        {
            this.appDownloadFolder = appDownloadFolder;
            this.orgMode = orgMode ?? "none";
            this.isInLibrary = isAlreadyInLibrary;

            Text = "Căutare cărți și articole în computer";
            ClientSize = new Size(S(1060), S(720));
            MinimumSize = new Size(S(860), S(560));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowIcon = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.UI;
            Padding = new Padding(S(16));
            HandleCreated += (s, e) => Theme.DarkTitleBar(this);
            FormClosing += (s, e) =>
            {
                if (cts != null) cts.Cancel();
                PcScanMemory.Save();
            };

            BuildUi();
        }

        /// <summary>Discurile de scanat: cale → nume afișat. Linux: rădăcina, acasă și partițiile montate (stick-uri, Windows).</summary>
        static List<KeyValuePair<string, string>> Drives()
        {
            var res = new List<KeyValuePair<string, string>>();
            if (!Platform.IsLinux)
            {
                foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && (x.DriveType == DriveType.Fixed || x.DriveType == DriveType.Removable)))
                    res.Add(new KeyValuePair<string, string>(d.RootDirectory.FullName, d.Name.TrimEnd('\\') + (string.IsNullOrEmpty(d.VolumeLabel) ? "" : " (" + d.VolumeLabel + ")")));
                return res;
            }
            res.Add(new KeyValuePair<string, string>("/", "Tot sistemul (/)"));
            try
            {
                foreach (var line in File.ReadAllLines("/proc/mounts"))
                {
                    var f = line.Split(' ');
                    if (f.Length < 3) continue;
                    string mp = f[1].Replace("\\040", " "), fs = f[2];
                    bool user = mp.StartsWith("/media/", StringComparison.Ordinal) || mp.StartsWith("/run/media/", StringComparison.Ordinal) ||
                                mp.StartsWith("/mnt/", StringComparison.Ordinal) || mp == "/home" || mp.StartsWith("/data", StringComparison.Ordinal);
                    if (!user || !Directory.Exists(mp) || fs == "tmpfs" || fs == "squashfs" || fs == "overlay") continue;
                    if (res.Any(r => r.Key == mp)) continue;
                    string name = Path.GetFileName(mp.TrimEnd('/'));
                    res.Add(new KeyValuePair<string, string>(mp, (name.Length > 0 ? name : mp) + " (" + (fs == "ntfs" || fs == "ntfs3" || fs == "fuseblk" ? "Windows / " + fs : fs) + ")"));
                }
            }
            catch { }
            return res;
        }

        void BuildUi()
        {
            // 1. Capul ferestrei + surse de scanat
            var scopeCard = new Card { Dock = DockStyle.Top, Height = S(96), Padding = new Padding(S(14), S(10), S(14), S(10)) };
            var scopeTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(36), BackColor = Theme.Surface, WrapContents = true };
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var userDirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                BrowserWatch.GetSystemDownloadsFolder()
            }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var chkUserFolders = new CheckBox
            {
                Text = "Foldere personale (Desktop, Documente, Downloads)", Checked = true, AutoSize = true,
                ForeColor = Theme.Text, BackColor = Theme.Surface, Font = Theme.UI, Margin = new Padding(0, S(6), S(14), 0),
                Tag = userDirs
            };
            rootChecks.Add(chkUserFolders);
            scopeTop.Controls.Add(chkUserFolders);

            foreach (var d in Drives())
            {
                var cb = new CheckBox
                {
                    Text = d.Value,
                    Checked = false, AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Surface,
                    Font = Theme.UI, Margin = new Padding(0, S(6), S(12), 0), Tag = new List<string> { d.Key }
                };
                rootChecks.Add(cb);
                scopeTop.Controls.Add(cb);
            }

            var btnAddDir = new NeonButton("Alt folder…", "\uE8B7", ButtonKind.Ghost) { Height = S(28), Margin = new Padding(0, S(2), S(6), 0) };
            btnAddDir.Click += (s, e) =>
            {
                string picked = FolderPicker.Pick(this, "Alege un folder de scanat", profile);
                if (string.IsNullOrEmpty(picked) || customRoots.Contains(picked, StringComparer.OrdinalIgnoreCase)) return;
                customRoots.Add(picked);
                var cb = new CheckBox
                {
                    Text = Path.GetFileName(picked.TrimEnd('\\')), Checked = true, AutoSize = true,
                    ForeColor = Theme.Accent, BackColor = Theme.Surface, Font = Theme.UIBold, Margin = new Padding(0, S(6), S(10), 0),
                    Tag = new List<string> { picked }
                };
                rootChecks.Add(cb);
                scopeTop.Controls.Add(cb);
            };
            scopeTop.Controls.Add(btnAddDir);

            var scopeOpts = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(38), BackColor = Theme.Surface, WrapContents = true, Padding = new Padding(0, S(4), 0, 0) };
            btnStartStop = new NeonButton("Pornește scanarea", "\uE721", ButtonKind.Primary) { Height = S(32), Margin = new Padding(0, 0, S(12), 0) };
            btnStartStop.Click += (s, e) => ToggleScan();

            chkIncludeFiltered = new CheckBox
            {
                Text = "Arată și documentele excluse (facturi, adeverințe, PDF-uri scurte)", AutoSize = true,
                ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Margin = new Padding(0, S(7), S(14), 0)
            };
            chkIncludeOffice = new CheckBox
            {
                Text = "Include și Word / TXT lungi (>100 KB)", AutoSize = true,
                ForeColor = Theme.TextSoft, BackColor = Theme.Surface, Font = Theme.Small, Margin = new Padding(0, S(7), S(14), 0)
            };
            scopeOpts.Controls.AddRange(new Control[] { btnStartStop, chkIncludeFiltered, chkIncludeOffice });
            scopeCard.Controls.Add(scopeOpts);
            scopeCard.Controls.Add(scopeTop);

            // 1b. Panou dedicat progres scanare (etapă, %, ETA, dosar curent)
            progressPanel = new ScanProgressPanel { Dock = DockStyle.Top, Height = S(64) };
            progressPanel.SetIdle();

            // 2. Banner animat Ctrl + Click stânga + Drag
            hintBanner = new CtrlDragHintPanel { Dock = DockStyle.Top, Height = S(72) };
            hintBanner.Dismissed += (s, e) => hintBanner.Visible = false;

            // 3. Bară căutare / filtre / selecție în masă
            var filterRow = new Panel { Dock = DockStyle.Top, Height = S(38), BackColor = Theme.Bg, Padding = new Padding(0, S(4), 0, S(4)) };
            txtSearch = new InputBox("\uE721", false) { Dock = DockStyle.Fill };
            Theme.Cue(txtSearch.Box, "Caută în rezultatele găsite (titlu, autor, folder, format…)");
            txtSearch.Box.TextChanged += (s, e) => ApplyFilter();

            cmbFilter = new DarkCombo { Width = S(175), Dock = DockStyle.Right };
            cmbFilter.Items.AddRange(new object[] { "Toate găsite", "Doar noi (nedecise)", "Doar cărți", "Doar articole", "Bifate (păstrate)", "Nebifate (ignorate)" });
            cmbFilter.SelectedIndex = 0;
            cmbFilter.SelectedIndexChanged += (s, e) => ApplyFilter();

            btnCheckNew = new NeonButton("Bifează toate noi", null, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(30) };
            btnCheckNew.Click += (s, e) =>
            {
                foreach (var c in visibleRows)
                    if (c.LikelyBookOrArticle && !c.IsExactDuplicate && c.PreviousDecision != "ignore" && c.PreviousDecision != "imported")
                    {
                        c.Checked = true;
                        PcScanMemory.SetDecision(c, "keep");
                    }
                PcScanMemory.Save();
                lvScan.Invalidate();
                UpdateCount();
            };
            btnUncheckAll = new NeonButton("Debifează tot", null, ButtonKind.Ghost) { Dock = DockStyle.Right, Height = S(30) };
            btnUncheckAll.Click += (s, e) =>
            {
                foreach (var c in visibleRows)
                {
                    c.Checked = false;
                    if (c.PreviousDecision == "keep") PcScanMemory.SetDecision(c, "ignore");
                }
                PcScanMemory.Save();
                lvScan.Invalidate();
                UpdateCount();
            };

            filterRow.Controls.Add(txtSearch);
            filterRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(8), BackColor = Theme.Bg });
            filterRow.Controls.Add(cmbFilter);
            filterRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(8), BackColor = Theme.Bg });
            filterRow.Controls.Add(btnCheckNew);
            filterRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(6), BackColor = Theme.Bg });
            filterRow.Controls.Add(btnUncheckAll);

            // 4. Lista provizorie întunecată (DarkListView) cu Ctrl + LeftClick + Drag
            var listHost = new Card { Dock = DockStyle.Fill, Padding = new Padding(S(2), S(6), S(2), S(6)) };
            lvScan = new DarkListView { FillColumn = 0, Visible = false };
            lvScan.AddColumn("Lucrare / Fișier", 290, 185, 760, DarkListView.ColKind.CheckboxText);
            lvScan.AddColumn("Autor", 145, 95, 220, DarkListView.ColKind.Text, 145);
            lvScan.AddColumn("Format", 72, 62, 96, DarkListView.ColKind.Pill, 76);
            lvScan.AddColumn("Tip", 82, 74, 106, DarkListView.ColKind.Pill, 86);
            lvScan.AddColumn("Pag. / Mărime", 108, 88, 145, DarkListView.ColKind.Text, 110);
            lvScan.AddColumn("Folder original", 180, 105, 250, DarkListView.ColKind.Text, 165);
            lvScan.AddColumn("Stare", 130, 92, 200, DarkListView.ColKind.Text, 132);
            lvScan.CustomRowBack = ev =>
            {
                var c = ev.Item.Tag as ScanCandidate;
                return (c != null && c.Checked) ? (Color?)Theme.Mix(Theme.Surface, Theme.Accent, 0.14f) : null;
            };
            lvScan.CustomCell = DrawScanCell;
            lvScan.MouseDown += OnScanMouseDown;
            lvScan.MouseMove += OnScanMouseMove;
            lvScan.MouseUp += OnScanMouseUp;
            lvScan.DoubleClick += (s, e) => OpenFocusedScanFile();

            var ctxMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                BackColor = Theme.Surface2,
                ForeColor = Theme.Text,
                Font = Theme.UI,
                ShowImageMargin = false
            };
            ctxMenu.Items.Add("Deschide fișierul pentru verificare", null, (s, e) => OpenFocusedScanFile());
            ctxMenu.Items.Add("Arată în folder (Explorer)", null, (s, e) => RevealFocusedScanFile());
            ctxMenu.Items.Add(new ToolStripSeparator());
            ctxMenu.Items.Add("Bifează rândurile selectate", null, (s, e) => SetSelectedChecked(true));
            ctxMenu.Items.Add("Debifează rândurile selectate", null, (s, e) => SetSelectedChecked(false));
            lvScan.ContextMenuStrip = ctxMenu;

            lblEmptyScan = new Label
            {
                Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
                Text = "Rezultatele scanării vor apărea aici.\nApasă „Pornește scanarea” pentru a căuta cărți și articole în folderele bifate."
            };
            listHost.Controls.Add(lvScan);
            listHost.Controls.Add(lblEmptyScan);

            // 5. Bara de jos (copiere vs mutare + import)
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = S(52), BackColor = Theme.Bg, Padding = new Padding(0, S(10), 0, 0) };
            rbCopy = new RadioButton { Text = "Copiază în bibliotecă (păstrează originalul)", Checked = true, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg, Font = Theme.UI, Dock = DockStyle.Left };
            rbMove = new RadioButton { Text = "Mută în bibliotecă", Checked = false, AutoSize = true, ForeColor = Theme.TextSoft, BackColor = Theme.Bg, Font = Theme.UI, Dock = DockStyle.Left, Padding = new Padding(S(14), 0, 0, 0) };
            lblCount = new Label { AutoSize = true, ForeColor = Theme.Muted, BackColor = Theme.Bg, Font = Theme.SmallBold, Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(14), S(10), 0, 0), Text = "0 selectate" };

            btnImport = new NeonButton("Importă selecția (0)", "\uE896", ButtonKind.Primary) { Dock = DockStyle.Right, Height = S(34), Enabled = false };
            btnImport.Click += (s, e) => ImportChecked();
            var btnClose = new NeonButton("Salvează deciziile și închide", null, ButtonKind.Secondary) { Dock = DockStyle.Right, Height = S(34) };
            btnClose.Click += (s, e) => { PcScanMemory.Save(); Close(); };

            bottom.Controls.Add(lblCount);
            bottom.Controls.Add(rbMove);
            bottom.Controls.Add(rbCopy);
            bottom.Controls.Add(btnImport);
            bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = S(8), BackColor = Theme.Bg });
            bottom.Controls.Add(btnClose);

            Controls.Add(listHost);
            Controls.Add(filterRow);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Theme.Bg });
            Controls.Add(hintBanner);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Theme.Bg });
            Controls.Add(progressPanel);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Theme.Bg });
            Controls.Add(scopeCard);
            Controls.Add(bottom);
        }

        async void ToggleScan()
        {
            if (cts != null)
            {
                cts.Cancel();
                return;
            }
            var roots = new List<string>();
            foreach (var cb in rootChecks)
            {
                if (!cb.Checked) continue;
                var list = cb.Tag as IEnumerable<string>;
                if (list != null) roots.AddRange(list);
            }
            if (roots.Count == 0)
            {
                MessageBox.Show(this, "Bifează cel puțin un folder sau un disc de scanat.", "Scanare PC", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool incFiltered = chkIncludeFiltered.Checked;
            bool incOffice = chkIncludeOffice.Checked;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            btnStartStop.Text = "Oprește scanarea";
            btnStartStop.Busy = true;
            btnStartStop.Fit();
            lastProgress = new PcScanProgress { Phase = "discover", Percent = 1.0, CurrentFolder = "Pregătesc scanarea…" };
            progressPanel.SetScanning(lastProgress);
            if (lvScan.Items.Count == 0)
            {
                lvScan.ResetUserWidths();
                lvScan.Visible = false;
                lblEmptyScan.Visible = true;
                lblEmptyScan.Text = "Se scanează computerul în fundal…\nProgresul și timpul estimat rămas apar în panoul de mai sus.";
            }

            try
            {
                var found = await Task.Run(() => PcScanner.ScanWithProgress(
                    roots,
                    appDownloadFolder,
                    incFiltered,
                    incOffice,
                    p =>
                    {
                        lastProgress = p;
                        if (IsDisposed) return;
                        try { BeginInvoke((Action)(() => { if (!IsDisposed) progressPanel.SetScanning(p); })); }
                        catch { }
                    },
                    token));

                // marcăm eventualele dubluri rămase și calculăm statisticile
                if (isInLibrary != null)
                {
                    foreach (var c in found)
                        if (c.PreviousDecision == "" && isInLibrary(c.FileName))
                            c.PreviousDecision = "imported";
                }

                allFound = found;
                ApplyFilter();
                progressPanel.SetFinished(lastProgress, false, null);
            }
            catch (OperationCanceledException)
            {
                progressPanel.SetFinished(lastProgress, true, null);
                if (allFound.Count == 0) lblEmptyScan.Text = "Scanare oprită de utilizator.";
            }
            catch (Exception ex)
            {
                progressPanel.SetFinished(lastProgress, false, ex.Message);
                if (allFound.Count == 0) lblEmptyScan.Text = "Eroare la scanare: " + ex.Message;
            }
            finally
            {
                if (cts != null) { cts.Dispose(); cts = null; }
                btnStartStop.Busy = false;
                btnStartStop.Text = "Pornește scanarea";
                btnStartStop.Fit();
            }
        }

        void ApplyFilter()
        {
            string q = Relevance.Fold(txtSearch.Text.Trim());
            int f = cmbFilter.SelectedIndex;
            visibleRows = allFound.Where(c =>
            {
                if (f == 1 && (c.PreviousDecision == "ignore" || c.PreviousDecision == "imported")) return false;
                if (f == 2 && c.IsArticle) return false;
                if (f == 3 && !c.IsArticle) return false;
                if (f == 4 && !c.Checked) return false;
                if (f == 5 && c.Checked) return false;
                if (q.Length > 0)
                {
                    string title = (c.Meta != null && !string.IsNullOrEmpty(c.Meta.Title)) ? c.Meta.Title : c.FileName;
                    string auth = c.Meta != null && c.Meta.Authors != null ? string.Join(" ", c.Meta.Authors) : "";
                    string hay = Relevance.Fold(title + " " + c.FileName + " " + auth + " " + c.Folder + " " + c.Format);
                    foreach (var w in q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        if (!hay.Contains(w)) return false;
                }
                return true;
            }).ToList();

            lvScan.BeginUpdate();
            lvScan.Items.Clear();
            foreach (var c in visibleRows)
            {
                string title = (c.Meta != null && !string.IsNullOrEmpty(c.Meta.Title)) ? c.Meta.Title : Path.GetFileNameWithoutExtension(c.FileName);
                string auth = (c.Meta != null && c.Meta.Authors != null && c.Meta.Authors.Count > 0) ? string.Join(", ", c.Meta.Authors) : "—";
                string kind = !c.LikelyBookOrArticle ? "exclus" : c.IsArticle ? "articol" : "carte";
                string sz = (c.PageCount > 0 ? c.PageCount + " p · " : "") + DownloadItem.FormatSize(c.FileSize);
                string state = !c.LikelyBookOrArticle ? ("exclus: " + c.FilterReason)
                             : c.IsExactDuplicate ? c.DuplicateNote
                             : c.PreviousDecision == "imported" ? "deja în bibliotecă"
                             : c.PreviousDecision == "ignore" ? "ignorat anterior"
                             : c.Checked ? "de păstrat ✓" : "nou";
                var lvi = new ListViewItem(new[] { title, auth, c.Format.ToUpperInvariant(), kind, sz, c.Folder, state }) { Tag = c };
                lvi.ToolTipText = c.FullPath;
                lvScan.Items.Add(lvi);
            }
            lvScan.EndUpdate();
            bool hasRows = lvScan.Items.Count > 0;
            lvScan.Visible = hasRows;
            lblEmptyScan.Visible = !hasRows;
            if (!hasRows && allFound.Count > 0)
                lblEmptyScan.Text = "Niciun rezultat pentru filtrul actual.";
            if (hasRows) lvScan.FitColumn();
            UpdateCount();
        }

        void UpdateCount()
        {
            int n = allFound.Count(c => c.Checked);
            lblCount.Text = n + (n == 1 ? " selectată" : " selectate");
            btnImport.Text = "Importă selecția (" + n + ")";
            btnImport.Enabled = n > 0;
            btnImport.Fit();
        }

        // ------------------------------------------------------------------ Ctrl + LeftClick + Drag & Checkbox hit-test

        void ToggleRow(int idx, bool val)
        {
            if (idx < 0 || idx >= lvScan.Items.Count) return;
            var lvi = lvScan.Items[idx];
            var c = lvi.Tag as ScanCandidate;
            if (c == null || c.Checked == val || (val && c.IsExactDuplicate)) return;
            c.Checked = val;
            PcScanMemory.SetDecision(c, val ? "keep" : "ignore");
            string st = !c.LikelyBookOrArticle ? ("exclus: " + c.FilterReason)
                      : c.IsExactDuplicate ? c.DuplicateNote
                      : c.PreviousDecision == "imported" ? "deja în bibliotecă"
                      : val ? "de păstrat ✓" : "ignorat anterior";
            if (lvi.SubItems.Count > 6) lvi.SubItems[6].Text = st;
            lvScan.Invalidate(lvi.Bounds);
        }

        void OnScanMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var hit = lvScan.HitTest(e.Location);
            if (hit.Item == null) return;
            int idx = hit.Item.Index;
            var c = hit.Item.Tag as ScanCandidate;
            if (c == null) return;

            bool ctrlHeld = (ModifierKeys & Keys.Control) != 0;
            bool onCheckBox = e.X >= hit.Item.Bounds.X && e.X <= hit.Item.Bounds.X + S(26);
            if (ctrlHeld || onCheckBox)
            {
                dragTargetCheck = !c.Checked;
                ToggleRow(idx, dragTargetCheck);
                isCtrlDragging = ctrlHeld;
                lastDragIdx = idx;
                UpdateCount();
            }
        }

        void OnScanMouseMove(object sender, MouseEventArgs e)
        {
            if (!isCtrlDragging || (e.Button & MouseButtons.Left) == 0) return;
            if (e.Y < S(28) && lvScan.TopItem != null && lvScan.TopItem.Index > 0)
                lvScan.EnsureVisible(lvScan.TopItem.Index - 1);
            else if (e.Y > lvScan.ClientSize.Height - S(18) && lvScan.Items.Count > 0)
            {
                var last = lvScan.HitTest(new Point(e.X, Math.Max(0, lvScan.ClientSize.Height - S(22))));
                if (last.Item != null && last.Item.Index + 1 < lvScan.Items.Count)
                    lvScan.EnsureVisible(last.Item.Index + 1);
            }

            var hit = lvScan.HitTest(new Point(Math.Max(S(30), e.X), Math.Max(S(30), Math.Min(lvScan.ClientSize.Height - 4, e.Y))));
            if (hit.Item == null) return;
            int cur = hit.Item.Index;
            int from = Math.Min(lastDragIdx < 0 ? cur : lastDragIdx, cur);
            int to = Math.Max(lastDragIdx < 0 ? cur : lastDragIdx, cur);
            for (int i = from; i <= to; i++) ToggleRow(i, dragTargetCheck);
            lastDragIdx = cur;
            UpdateCount();
        }

        void OnScanMouseUp(object sender, MouseEventArgs e)
        {
            if (isCtrlDragging)
            {
                isCtrlDragging = false;
                lastDragIdx = -1;
                PcScanMemory.Save();
            }
        }

        void SetSelectedChecked(bool val)
        {
            foreach (ListViewItem it in lvScan.SelectedItems) ToggleRow(it.Index, val);
            PcScanMemory.Save();
            UpdateCount();
        }

        void OpenFocusedScanFile()
        {
            if (lvScan.SelectedItems.Count == 0) return;
            var c = lvScan.SelectedItems[0].Tag as ScanCandidate;
            if (c != null && File.Exists(c.FullPath))
            {
                try { Platform.Open(c.FullPath); } catch { }
            }
        }

        void RevealFocusedScanFile()
        {
            if (lvScan.SelectedItems.Count == 0) return;
            var c = lvScan.SelectedItems[0].Tag as ScanCandidate;
            if (c != null && File.Exists(c.FullPath))
            {
                try { Platform.Reveal(c.FullPath); } catch { }
            }
        }

        void ImportChecked()
        {
            var chosen = allFound.Where(c => c.Checked).ToList();
            if (chosen.Count == 0) return;
            bool move = rbMove.Checked;
            if (move)
            {
                var res = MessageBox.Show(this,
                    "Ai ales să MUȚI cele " + chosen.Count + " fișiere selectate în folderul bibliotecii.\nOriginalele vor fi șterse de la locurile lor actuale după copierea verificată.\n\nContinui?",
                    "Confirmare mutare", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (res != DialogResult.Yes) return;
            }
            var rep = PcScanner.ImportSelections(chosen, appDownloadFolder, orgMode, move);
            DidImport = DidImport || rep.Imported > 0;
            ApplyFilter();
            string msg = "Importate în bibliotecă: " + rep.Imported +
                         (rep.SkippedDuplicates > 0 ? ", dubluri exacte omise: " + rep.SkippedDuplicates : "") +
                         (rep.Skipped > 0 ? ", sărite: " + rep.Skipped : "") + ".";
            if (rep.Errors.Count > 0) msg += "\nErori: " + string.Join("\n", rep.Errors.Take(4));
            MessageBox.Show(this, msg, "Import finalizat", MessageBoxButtons.OK, rep.Errors.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        // ------------------------------------------------------------------ Desenare celule DarkListView cu checkbox vizual clar

        bool DrawScanCell(DrawListViewSubItemEventArgs e)
        {
            var c = e.Item.Tag as ScanCandidate;
            if (e.ColumnIndex == 0 && c != null)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var cb = new Rectangle(e.Bounds.X + S(8), e.Bounds.Y + (e.Bounds.Height - S(14)) / 2, S(14), S(14));
                using (var p = Theme.Round(cb, S(3)))
                using (var fill = new SolidBrush(c.Checked ? Theme.Accent : Theme.Surface2))
                using (var pen = new Pen(c.Checked ? Theme.Accent : Theme.Muted, 1.2f))
                {
                    e.Graphics.FillPath(fill, p);
                    e.Graphics.DrawPath(pen, p);
                }
                if (c.Checked)
                {
                    using (var pen = new Pen(Theme.OnAccent, 2f))
                        e.Graphics.DrawLines(pen, new[]
                        {
                            new Point(cb.X + S(3), cb.Y + cb.Height / 2),
                            new Point(cb.X + cb.Width / 2 - 1, cb.Bottom - S(3)),
                            new Point(cb.Right - S(3), cb.Y + S(3))
                        });
                }
                var tr = new Rectangle(cb.Right + S(8), e.Bounds.Y, Math.Max(10, e.Bounds.Right - cb.Right - S(10)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Theme.UIBold, tr, Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return true;
            }
            if (e.ColumnIndex == 2 && !string.IsNullOrEmpty(e.SubItem.Text))
            {
                DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, Theme.Ink(0x38BDF8));
                return true;
            }
            if (e.ColumnIndex == 3 && c != null)
            {
                Color col = !c.LikelyBookOrArticle ? Theme.Muted : c.IsArticle ? Theme.Accent2 : Theme.Accent;
                DarkListView.Pill(e.Graphics, e.Bounds, e.SubItem.Text, col);
                return true;
            }
            if (c != null && (c.IsExactDuplicate || (c.PreviousDecision == "ignore" && !c.Checked)))
            {
                var rc = new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, Math.Max(10, e.Bounds.Width - S(14)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Theme.UI, rc, Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return true;
            }
            return false;
        }
    }
}
