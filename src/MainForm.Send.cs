using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// „Trimite” din meniul click-dreapta al bibliotecii: pe telefon în Book Downloader (Wi-Fi/Bluetooth, criptat), prin Bluetooth
    /// către orice dispozitiv, cu cod QR, prin panoul Partajare al Windows, e-mail, copiere în clipboard sau pe un stick.
    /// </summary>
    public partial class MainForm
    {
        const string GBluetooth = "\uE702", GPhone = "\uE8EA";

        object[] SendMenu()
        {
            var items = new List<object[]>
            {
                new object[] { Platform.IsLinux ? "Pe telefon, în Book Downloader (Wi-Fi)…" : "Pe telefon, în Book Downloader (Wi-Fi sau Bluetooth)…", (Action)(() => WithSendFiles(SendToPhoneApp)) },
                new object[] { "Prin Bluetooth, către orice dispozitiv…", (Action)(() => WithSendFiles(SendByBluetooth)) },
                new object[] { "Cu cod QR, prin Wi-Fi (Android, iPhone, alt calculator)…", (Action)(() => WithSendFiles(SendByQr)) },
            };
#if !LINUX
            if (Environment.OSVersion.Version.Major >= 10) items.Add(new object[] { "Prin altă aplicație (WhatsApp, Partajare în apropiere…)", (Action)(() => WithSendFiles(SendByWindowsShare)) });
#endif
            items.Add(new object[] { "Prin e-mail, ca atașament", (Action)(() => WithSendFiles(SendByMail)) });
            items.Add(null);
            if (!Platform.IsLinux) items.Add(new object[] { "Copiază fișierul (apoi îl lipești în orice conversație)", (Action)(() => WithSendFiles(CopyFilesToClipboard)) });
            items.Add(new object[] { "Copiază pe un stick sau în alt folder…", (Action)(() => WithSendFiles(CopyFilesToFolder)) });
            return new object[] { "Trimite", items.ToArray() };
        }

        /// <summary>Lucrările terminate din selecție, cu fișierul pe disc.</summary>
        List<TransferFile> SelectedSendFiles()
        {
            return SelectedDownloads().Where(d => !string.IsNullOrEmpty(d.FilePath) && File.Exists(d.FilePath))
                .GroupBy(d => d.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => TransferFile.From(g.Key, SendMeta(g.First().Meta))).ToList();
        }

        static Dictionary<string, object> SendMeta(LibraryEntry e)
        {
            var d = new Dictionary<string, object>();
            if (e == null) return d;
            Action<string, string> put = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) d[k] = v.Trim(); };
            put("title", e.Title); put("subtitle", e.Subtitle); put("venue", e.Venue); put("lang", e.Language); put("doi", e.Doi); put("isbn", e.Isbn);
            put("city", e.City); put("edition", e.Edition); put("volume", e.Volume); put("series", e.Series); put("docType", e.DocumentType);
            if (e.Authors != null && e.Authors.Count > 0) d["authors"] = e.Authors.ToArray();
            if (e.Translators != null && e.Translators.Count > 0) d["translators"] = e.Translators.ToArray();
            if (e.Year.HasValue) d["year"] = e.Year.Value;
            if (e.PageCount > 0) d["pages"] = e.PageCount;
            d["article"] = e.IsArticle;
            return d;
        }

        void WithSendFiles(Action<List<TransferFile>> send)
        {
            List<TransferFile> files;
            try { files = SelectedSendFiles(); }
            catch (Exception ex) { SetStatus("Fișierul nu poate fi citit: " + ex.Message, Tone.Error); return; }
            if (files.Count == 0) { SetStatus("Selectează o lucrare descărcată din bibliotecă.", Tone.Warning); return; }
            send(files);
        }

        static string SendTitle(List<TransferFile> files)
        {
            if (files.Count > 1) return files.Count + " fișiere, " + ShareServer.SizeText(files.Sum(f => f.Size));
            string t = MetadataDetector.JsonUtil.Str(files[0].Meta, "title");
            return (t.Length > 0 ? t : files[0].Name) + "  ·  " + ShareServer.SizeText(files[0].Size);
        }

        // ================================================================ piese comune ale ferestrelor

        /// <summary>Fereastra de trimitere: titlul lucrării, stare, bară de progres și butoane jos.</summary>
        sealed class SendWindow : Form
        {
            public readonly Label Info, Status;
            public readonly Panel Bar, Body;
            public readonly FlowLayoutPanel Buttons;
            double fraction = -1;
            readonly Stopwatch clock = new Stopwatch();
            long firstBytes;

            public SendWindow(string title, string what, string info, int width, int bodyHeight)
            {
                Text = title;
                StartPosition = FormStartPosition.CenterParent;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MinimizeBox = false; MaximizeBox = false; ShowIcon = false; ShowInTaskbar = false;
                BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.UI;
                AutoScaleMode = AutoScaleMode.None;
                Padding = new Padding(S(20));
                HandleCreated += (s, e) => Theme.DarkTitleBar(this);

                int inner = S(width) - S(40);
                var head = Wrapped(what, Theme.UIBold, Theme.Text);
                head.Height = Math.Min(S(62), Measure(head, inner) + S(4));
                head.AutoEllipsis = true;
                Info = Wrapped(info, Theme.UI, Theme.TextSoft);
                Info.Height = Measure(Info, inner) + S(6);
                Body = new Panel { Dock = DockStyle.Top, Height = S(bodyHeight), BackColor = Theme.Bg };
                Status = Wrapped("", Theme.UI, Theme.Text);
                Status.Height = S(44);
                Status.TextAlign = ContentAlignment.MiddleLeft;
                Bar = new Panel { Dock = DockStyle.Top, Height = S(10), BackColor = Theme.Surface2 };
                Bar.Paint += (s, e) =>
                {
                    if (fraction < 0) return;
                    using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, 0, 0, (int)Math.Round(Bar.Width * Math.Min(1.0, fraction)), Bar.Height);
                };
                Buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Bg, Padding = new Padding(0, S(10), 0, 0), WrapContents = false };
                Stack(this, head, Info, Body, Status, Bar, Buttons);
                ClientSize = new Size(S(width), S(40) + head.Height + Info.Height + Body.Height + Status.Height + Bar.Height + Buttons.Height + S(4));
            }

            static int Measure(Label l, int width)
            {
                return TextRenderer.MeasureText(l.Text ?? "", l.Font, new Size(width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            }

            /// <summary>Din orice fir: rulează pe firul ferestrei, dacă mai e deschisă.</summary>
            public void Ui(Action a)
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (!InvokeRequired) { a(); return; }
                try { BeginInvoke((Action)(() => { if (!IsDisposed) a(); })); } catch (InvalidOperationException) { }
            }

            public void Say(string text, Color color)
            {
                Status.ForeColor = color;
                Status.Text = text;
            }

            public void ResetProgress() { fraction = -1; clock.Reset(); firstBytes = 0; lastPaint = 0; Bar.Invalidate(); }

            long lastPaint;

            /// <summary>Progresul, cu viteza și timpul rămas (cel mult de 8 ori pe secundă).</summary>
            public void Progress(string what, long sent, long total)
            {
                long now = Environment.TickCount;
                if (sent < total && lastPaint != 0 && now - lastPaint < 120) return;
                lastPaint = now;
                if (!clock.IsRunning) { clock.Start(); firstBytes = sent; }
                double sec = clock.Elapsed.TotalSeconds, speed = sec > 0.7 ? (sent - firstBytes) / sec : 0;
                string rest = "";
                if (speed > 0 && sent < total)
                {
                    double left = (total - sent) / speed;
                    rest = "  ·  " + ShareServer.SizeText((long)speed) + "/s" + (left >= 3 ? "  ·  încă " + (left >= 90 ? Math.Ceiling(left / 60) + " min" : Math.Ceiling(left) + " s") : "");
                }
                string text = what + "  ·  " + (total > 0 ? sent * 100 / total : 100) + "%" + rest;
                Ui(() =>
                {
                    fraction = total > 0 ? (double)sent / total : 1;
                    Say(text, Theme.Text);
                    Bar.Invalidate();
                });
            }
        }

        NeonButton SendButton(SendWindow w, string text, string glyph, ButtonKind kind, Action click)
        {
            var b = new NeonButton(text, glyph, kind);
            b.Click += (s, e) => click();
            w.Buttons.Controls.Add(b);
            return b;
        }

        // ================================================================ pe telefon, în Book Downloader

        void SendToPhoneApp(List<TransferFile> files)
        {
            var peers = new TransferPeers(Path.Combine(AppSettings.Dir, "transfer-peers.json"));
            bool hasBt = false;
#if !LINUX
            hasBt = BluetoothWin.Available();
#endif
            using (var w = new SendWindow("Trimite pe telefon", SendTitle(files),
                (hasBt ? "Merge în aceeași rețea Wi-Fi (rapid) sau, fără rețea, prin Bluetooth." : "Telefonul și calculatorul trebuie să fie în aceeași rețea.") + " Fișierele pleacă direct, criptate.", 500, 132))
            {
                // în mijloc, pe rând: lista telefoanelor găsite, codul de confirmat, adresa scrisă de mână
                var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Bg, Visible = false };
                var codePanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
                var codeText = Wrapped("", Theme.UI, Theme.TextSoft); codeText.Height = S(24);
                var codeBig = new Label { Dock = DockStyle.Top, Height = S(58), Font = new Font(Theme.UIBold.FontFamily, Theme.H1.Size * 1.6f, FontStyle.Bold), ForeColor = Theme.Accent, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
                w.Disposed += (s, e) => codeBig.Font.Dispose();
                var codeBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Bg };
                var bYes = new NeonButton("Da, e același cod", GCheck, ButtonKind.Primary);
                var bNo = new NeonButton("Nu", null, ButtonKind.Secondary);
                codeBtns.Controls.Add(bYes); codeBtns.Controls.Add(bNo);
                Stack(codePanel, codeText, codeBig, codeBtns);
                var addrPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
                var addrText = Wrapped("Adresa scrisă pe ecranul „Primește” al telefonului (de ex. 192.168.1.23):", Theme.UI, Theme.TextSoft); addrText.Height = S(26);
                var addrBox = new InputBox(null, false) { Dock = DockStyle.Top };
                Stack(addrPanel, addrText, addrBox);
                bool busy = false;
                // cât se caută: pașii de făcut pe telefon
                var steps = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
                string[] stepText = { "Deschide Book Downloader pe telefon", "Intră la „Descărcări”", "Apasă „Primește” și lasă ecranul deschis" };
                steps.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    for (int i = 0; i < stepText.Length; i++)
                    {
                        var dot = new Rectangle(0, S(12) + i * S(36), S(24), S(24));
                        using (var b = new SolidBrush(Theme.Surface2)) e.Graphics.FillEllipse(b, dot);
                        TextRenderer.DrawText(e.Graphics, (i + 1).ToString(), Theme.SmallBold, dot, Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(e.Graphics, stepText[i], Theme.UI, new Rectangle(S(34), dot.Y, steps.Width - S(34), dot.Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    }
                };
                w.Body.Controls.AddRange(new Control[] { list, codePanel, addrPanel, steps });
                Action<Control> show = c => { foreach (Control x in w.Body.Controls) x.Visible = x == (c ?? (busy ? null : steps)); };

                var all = new CancellationTokenSource();
                CancellationTokenSource find = null;
                TaskCompletionSource<bool> answer = null;
                var found = new List<FoundPhone>();
                bool choosing = false, done = false;
                Action search = null;
                Action<FoundPhone, bool> connect = null;

                NeonButton bClose = null, bAddr = null, bAgain = null;
                bClose = SendButton(w, "Anulează", null, ButtonKind.Secondary, () => w.Close());
                bAgain = SendButton(w, "Încearcă din nou", GRefresh, ButtonKind.Primary, () => search());
                bAgain.Visible = false;
                bAddr = SendButton(w, "Nu îl găsește? Scrie adresa", null, ButtonKind.Ghost, () => { show(addrPanel); addrBox.Box.Focus(); });

                bYes.Click += (s, e) => { var a = answer; if (a != null) a.TrySetResult(true); show(null); };
                bNo.Click += (s, e) => { var a = answer; if (a != null) a.TrySetResult(false); show(null); };
                addrBox.Box.KeyDown += (s, e) =>
                {
                    if (e.KeyCode != Keys.Enter) return;
                    e.SuppressKeyPress = true;
                    var parts = addrBox.Text.Trim().Split(':');
                    System.Net.IPAddress ip; int port = PhoneFinder.Port;
                    if (!System.Net.IPAddress.TryParse(parts[0], out ip) || (parts.Length > 1 && !int.TryParse(parts[1], out port))) { w.Say("Adresa nu e bună. Exemplu: 192.168.1.23", Theme.Warning); return; }
                    if (!busy) connect(new FoundPhone { Name = parts[0], Host = parts[0], Port = port }, true);
                };

                Action<string> fail = msg =>
                {
                    busy = false;
                    show(null);
                    w.ResetProgress();
                    w.Say(msg, Theme.Danger);
                    bAgain.Visible = true; bAddr.Visible = true;
                    bClose.Text = "Închide"; bClose.Fit();
                };

                connect = (phone, retry) =>
                {
                    busy = true;
                    if (find != null) find.Cancel();
                    lock (found) foreach (var o in found) if (o != phone && o.Ready != null) { try { o.Ready.Dispose(); } catch { } }
                    show(null);
                    bAgain.Visible = false; bAddr.Visible = false;
                    Task.Run(() =>
                    {
                        try
                        {
                            Stream st = phone.Ready;
                            phone.Ready = null;
#if !LINUX
                            if (st == null && phone.Bluetooth.Length > 0)
                            {
                                int err;
                                st = BluetoothWin.Connect(Convert.ToUInt64(phone.Bluetooth, 16), BluetoothWin.AppService, out err);
                                if (st == null) throw new TransferException(BluetoothWin.Explain(err, phone.Name));
                            }
#endif
                            if (st == null) st = PhoneFinder.Connect(phone.Host, phone.Port, 6000);
                            var sender = new PhoneSender
                            {
                                Status = t => w.Ui(() => w.Say(t, Theme.Text)),
                                Progress = (i, sent, total) => w.Progress((files.Count > 1 ? (i + 1) + "/" + files.Count + "  ·  " : "") + "Trimit prin " + phone.Channel, sent, total),
                                ConfirmCode = (name, code) =>
                                {
                                    var tcs = new TaskCompletionSource<bool>();
                                    answer = tcs;
                                    using (all.Token.Register(() => tcs.TrySetCanceled()))
                                    {
                                        w.Ui(() =>
                                        {
                                            codeText.Text = "Pe „" + name + "” apare același cod?";
                                            codeBig.Text = code;
                                            w.Say("Codul se cere doar prima dată.", Theme.Muted);
                                            show(codePanel);
                                            bYes.Focus();
                                        });
                                        try { return tcs.Task.Result; } catch (AggregateException) { throw new OperationCanceledException(); }
                                    }
                                }
                            };
                            string who = sender.Send(st, phone, files, peers, Environment.MachineName, all.Token);
                            w.Ui(() =>
                            {
                                busy = false; done = true;
                                w.Progress("Gata", 1, 1);
                                w.Say("Trimis pe „" + who + "”. " + (files.Count == 1 ? "Lucrarea e" : "Lucrările sunt") + " în biblioteca telefonului.", Theme.Success);
                                bClose.Text = "Închide"; bClose.Kind = ButtonKind.Primary; bClose.Fit(); bClose.Invalidate();
                                SetStatus("Trimis pe „" + who + "”: " + SendTitle(files), Tone.Success);
                            });
                        }
                        catch (OperationCanceledException) { w.Ui(() => fail("Trimitere oprită.")); }
                        catch (TransferException ex)
                        {
                            // aplicația a fost reinstalată pe telefon: ne împerecheam din nou, cu cod
                            if (ex.ForgetPeer && retry) { Thread.Sleep(600); w.Ui(() => connect(phone, false)); }
                            else w.Ui(() => fail(ex.Message));
                        }
                        catch (Exception ex) { w.Ui(() => fail("Trimiterea nu a reușit: " + ex.Message)); }
                    });
                };

                Action choose = () =>
                {
                    if (busy || w.IsDisposed) return;
                    List<FoundPhone> now;
                    lock (found) now = found.GroupBy(x => x.Id.Length > 0 ? x.Id : x.Name).Select(g => g.First()).ToList();
                    if (now.Count == 1 && !choosing) { connect(now[0], true); return; }
                    choosing = true;
                    list.Controls.Clear();
                    foreach (var p in now)
                    {
                        var ph = p;
                        var b = new NeonButton(p.ToString(), GPhone, ButtonKind.Secondary) { Margin = new Padding(0, 0, 0, S(6)) };
                        b.Click += (s, e) => { if (!busy) connect(ph, true); };
                        list.Controls.Add(b);
                    }
                    show(list);
                    w.Say("Așteaptă mai multe telefoane. Alege unul.", Theme.Text);
                };

                search = () =>
                {
                    lock (found) found.Clear();
                    choosing = false;
                    show(null);
                    w.ResetProgress();
                    bAgain.Visible = false; bAddr.Visible = true;
                    bClose.Text = "Anulează"; bClose.Fit();
                    w.Say("Caut telefonul" + (hasBt ? " prin Wi-Fi și Bluetooth…" : " în rețea…"), Theme.Text);
                    var cts = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
                    find = cts;
                    Action<FoundPhone> onFound = p =>
                    {
                        if (cts.IsCancellationRequested) { if (p.Ready != null) p.Ready.Dispose(); return; }
                        bool first;
                        lock (found) { first = found.Count == 0; found.Add(p); }
                        // puțină răbdare: dacă așteaptă două telefoane, alege omul
                        if (first) Task.Delay(700).ContinueWith(t => w.Ui(choose)); else w.Ui(() => { if (choosing) choose(); });
                    };
                    Task.Run(() => { try { PhoneFinder.SearchWifi(peers.Items.Select(p => p.Host), onFound, cts.Token); } catch (Exception ex) { w.Ui(() => { if (!hasBt && !busy) fail("Căutarea în rețea nu a pornit: " + ex.Message); }); } });
#if !LINUX
                    if (hasBt) Task.Run(() =>
                    {
                        // Wi-Fi e mult mai rapid: îi lăsăm câteva secunde avans
                        if (cts.Token.WaitHandle.WaitOne(3500)) return;
                        try { BluetoothWin.SearchApp(peers.Items.Select(p => p.Bluetooth).Where(b => b.Length > 0), onFound, cts.Token); } catch { }
                    });
#endif
                    Task.Delay(20000).ContinueWith(t => w.Ui(() =>
                    {
                        if (!cts.IsCancellationRequested && !busy && !choosing && find == cts)
                            w.Say("Încă nu îl găsesc. Verifică dacă pe telefon e deschis ecranul „Primește”" + (hasBt ? " și dacă are Wi-Fi sau Bluetooth pornit." : " și dacă e în aceeași rețea."), Theme.Warning);
                    }));
                };

                w.Shown += (s, e) => search();
                w.FormClosing += (s, e) =>
                {
                    if (busy && !done && e.CloseReason == CloseReason.UserClosing && MessageBox.Show(w, "Oprești trimiterea?", "Trimite pe telefon", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
                    all.Cancel();
                    lock (found) foreach (var o in found) if (o.Ready != null) { try { o.Ready.Dispose(); } catch { } }
                };
                w.ShowDialog(this);
            }
        }

        // ================================================================ Bluetooth, către orice dispozitiv

        void SendByBluetooth(List<TransferFile> files)
        {
#if LINUX
            // Linux: uneltele mediului de lucru au deja fereastra cu dispozitive (GNOME, Blueman, KDE)
            foreach (var tool in new[] { "bluetooth-sendto", "blueman-sendto", "bluedevil-sendfile" })
            {
                string exe = Platform.Which(tool);
                if (exe == null) continue;
                string args = tool == "bluedevil-sendfile" ? string.Join(" ", files.Select(f => "-f " + Platform.Quote(f.Path))) : string.Join(" ", files.Select(f => Platform.Quote(f.Path)));
                try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false }); SetStatus("Alege dispozitivul în fereastra Bluetooth.", Tone.Info); return; }
                catch { }
            }
            MessageBox.Show(this, "Nu găsesc un program de trimitere prin Bluetooth.\n\nInstalează unul din pachetele gnome-bluetooth-sendto, blueman sau bluedevil, apoi încearcă din nou.\n\nFără Bluetooth: „Cu cod QR, prin Wi-Fi”.", "Trimite prin Bluetooth", MessageBoxButtons.OK, MessageBoxIcon.Information);
#else
            if (!BluetoothWin.Available())
            {
                MessageBox.Show(this, "Bluetooth e oprit sau calculatorul nu are Bluetooth.\n\nPornește-l din Setări → Bluetooth și dispozitive, apoi încearcă din nou.\n\nFără Bluetooth: „Cu cod QR, prin Wi-Fi”.", "Trimite prin Bluetooth", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var w = new SendWindow("Trimite prin Bluetooth", SendTitle(files),
                "Celălalt dispozitiv nu are nevoie de nicio aplicație, doar de Bluetooth pornit și ecranul aprins. Acolo apare o întrebare: apasă „Accept”. " +
                "iPhone-ul nu primește fișiere prin Bluetooth; pentru el folosește codul QR.", 560, 214))
            {
                var lv = new DarkListView { Dock = DockStyle.Fill, MultiSelect = false, FillColumn = 0 };
                lv.AddColumn("Dispozitiv", 260, 160, 420, DarkListView.ColKind.Text);
                lv.AddColumn("Tip", 100, 80, 120, DarkListView.ColKind.Text);
                lv.AddColumn("Stare", 130, 100, 170, DarkListView.ColKind.Text);
                w.Body.Controls.Add(lv);
                w.Body.Padding = new Padding(0, S(4), 0, 0);

                CancellationTokenSource cts = null;
                bool busy = false, scanning = false, done = false;
                NeonButton bClose = null, bSend = null, bScan = null, bWizard = null;

                Action<BluetoothDevice, bool> add = (d, near) =>
                {
                    if (!d.CanReceiveFiles) return;
                    var old = lv.Items.Cast<ListViewItem>().FirstOrDefault(i => ((BluetoothDevice)i.Tag).Address == d.Address);
                    string name = d.Name.Length > 0 ? d.Name : d.AddressText, state = d.Connected ? "conectat" : near && !d.Paired ? "în apropiere" : d.Paired ? "împerecheat" : "cunoscut";
                    if (old != null) { old.Tag = d; old.SubItems[0].Text = name; old.SubItems[2].Text = state; return; }
                    lv.Items.Add(new ListViewItem(new[] { name, d.Kind, state }) { Tag = d });
                };
                Action scan = () =>
                {
                    if (scanning || busy) return;
                    scanning = true;
                    bScan.Enabled = false;
                    w.Say("Caut dispozitive în apropiere…", Theme.Text);
                    Task.Run(() =>
                    {
                        var known = new List<BluetoothDevice>(); var near = new List<BluetoothDevice>();
                        try { known = BluetoothWin.Devices(false); } catch { }
                        w.Ui(() => { foreach (var d in known.OrderBy(x => x.Major == 2 ? 0 : 1).ThenBy(x => x.Name)) add(d, false); });
                        try { near = BluetoothWin.Devices(true); } catch { }
                        w.Ui(() =>
                        {
                            foreach (var d in near) add(d, true);
                            scanning = false;
                            bScan.Enabled = !busy;
                            if (!busy && !done) w.Say(lv.Items.Count == 0 ? "Niciun dispozitiv. Pe telefon deschide Setări → Bluetooth (atunci devine vizibil), apoi „Caută din nou”." : "Alege dispozitivul și apasă „Trimite”.", lv.Items.Count == 0 ? Theme.Warning : Theme.TextSoft);
                        });
                    });
                };
                Action<string, Color> finish = (msg, color) =>
                {
                    busy = false;
                    bSend.Enabled = lv.SelectedItems.Count == 1; bScan.Enabled = !scanning; bWizard.Enabled = true; lv.Enabled = true;
                    bClose.Text = "Închide"; bClose.Fit();
                    w.Say(msg, color);
                };
                Action sendNow = () =>
                {
                    if (busy || lv.SelectedItems.Count != 1) return;
                    var dev = (BluetoothDevice)lv.SelectedItems[0].Tag;
                    string name = lv.SelectedItems[0].Text;
                    busy = true; done = false;
                    bSend.Enabled = false; bScan.Enabled = false; bWizard.Enabled = false; lv.Enabled = false;
                    bClose.Text = "Oprește"; bClose.Fit();
                    w.ResetProgress();
                    w.Say("Mă leg la „" + name + "”…", Theme.Text);
                    cts = new CancellationTokenSource();
                    var token = cts.Token;
                    Task.Run(() =>
                    {
                        try
                        {
                            int err;
                            using (var st = BluetoothWin.Connect(dev.Address, BluetoothWin.ObjectPush, out err))
                            {
                                if (st == null) throw new TransferException(BluetoothWin.Explain(err, name));
                                // la oprire lăsăm 2 secunde pentru „Abort”, apoi închidem legătura
                                using (token.Register(() => Task.Delay(2000).ContinueWith(t => { try { st.Dispose(); } catch { } })))
                                {
                                    var zipped = ObexPush.SendAll(st, files, t => w.Ui(() => { if (!t.StartsWith("Trimit ", StringComparison.Ordinal)) w.Say(t, Theme.Text); }),
                                        (i, sent, total) => w.Progress((files.Count > 1 ? (i + 1) + "/" + files.Count + "  ·  " : "") + "Trimit prin Bluetooth", sent, total), token);
                                    w.Ui(() =>
                                    {
                                        done = true;
                                        w.Progress("Gata", 1, 1);
                                        finish("Trimis pe „" + name + "”." + (zipped.Count > 0 ? " Telefonul nu primește fișiere " + Path.GetExtension(zipped[0]) + " prin Bluetooth, deci a ajuns într-o arhivă .zip." : ""), Theme.Success);
                                        SetStatus("Trimis prin Bluetooth pe „" + name + "”: " + SendTitle(files), Tone.Success);
                                    });
                                }
                            }
                        }
                        catch (TransferException ex) { w.Ui(() => { w.ResetProgress(); finish(token.IsCancellationRequested ? "Trimitere oprită." : ex.Message, Theme.Danger); }); }
                        catch (Exception ex) { w.Ui(() => { w.ResetProgress(); finish(token.IsCancellationRequested ? "Trimitere oprită." : "Trimiterea nu a reușit: " + ex.Message, Theme.Danger); }); }
                    });
                };

                bClose = SendButton(w, "Închide", null, ButtonKind.Secondary, () => { if (busy) { cts.Cancel(); w.Say("Opresc trimiterea…", Theme.Text); } else w.Close(); });
                bSend = SendButton(w, "Trimite", GBluetooth, ButtonKind.Primary, sendNow);
                bScan = SendButton(w, "Caută din nou", GRefresh, ButtonKind.Secondary, scan);
                bWizard = SendButton(w, "Asistentul Windows", null, ButtonKind.Ghost, () =>
                {
                    try
                    {
                        Process.Start(Path.Combine(Environment.SystemDirectory, "fsquirt.exe"), string.Join(" ", files.Select(x => "\"" + x.Path + "\"")));
                        w.Close();
                    }
                    catch (Exception ex) { w.Say("Asistentul Windows nu a pornit: " + ex.Message, Theme.Danger); }
                });
                bSend.Enabled = false;
                lv.SelectedIndexChanged += (s, e) => bSend.Enabled = !busy && lv.SelectedItems.Count == 1;
                lv.DoubleClick += (s, e) => sendNow();
                w.Shown += (s, e) => scan();
                w.FormClosing += (s, e) => { if (cts != null) cts.Cancel(); };
                w.ShowDialog(this);
            }
#endif
        }

        // ================================================================ cod QR

        void SendByQr(List<TransferFile> files)
        {
            var addrs = ShareServer.LocalAddresses();
            if (addrs.Count == 0)
            {
                MessageBox.Show(this, "Calculatorul nu e legat la nicio rețea.\n\nConectează-l la aceeași rețea Wi-Fi sau router cu telefonul, apoi încearcă din nou.", "Trimite cu cod QR", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ShareServer server;
            try { server = new ShareServer(files); }
            catch (Exception ex) { SetStatus("Nu am putut porni trimiterea prin rețea: " + ex.Message, Tone.Error); return; }
            using (server)
            using (var w = new SendWindow("Trimite cu cod QR", SendTitle(files),
                "Scanează codul cu camera telefonului (Android sau iPhone) și apasă „Descarcă”. Telefonul trebuie să fie în aceeași rețea Wi-Fi." +
                (Platform.IsLinux ? "" : " Dacă Windows întreabă despre paravan, apasă „Permite accesul”."), 480, addrs.Count > 1 ? 380 : 340))
            {
                var pic = new PictureBox { Dock = DockStyle.Top, Height = S(292), SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Theme.Bg };
                var urlRow = new Panel { Dock = DockStyle.Top, Height = S(38), BackColor = Theme.Bg };
                var url = new InputBox(null, false) { Dock = DockStyle.Fill };
                url.Box.ReadOnly = true;
                var copy = new NeonButton("Copiază", GCopy, ButtonKind.Secondary) { Dock = DockStyle.Right, Margin = new Padding(0) };
                copy.Click += (s, e) => { try { Clipboard.SetText(url.Text); w.Say("Adresa a fost copiată.", Theme.TextSoft); } catch { } };
                Stack(urlRow, copy, Gap(DockStyle.Right, 8), url);
                Action<string> use = ip =>
                {
                    string u = server.Url(ip);
                    url.Text = u;
                    var old = pic.Image;
                    pic.Image = QrCode.Draw(u, S(288));
                    if (old != null) old.Dispose();
                };
                if (addrs.Count > 1)
                {
                    var cmb = Combo(addrs.Select(a => a.Value + "  (" + a.Key + ")").ToArray(), 300);
                    cmb.Dock = DockStyle.Top;
                    cmb.SelectedIndex = 0;
                    cmb.SelectedIndexChanged += (s, e) => { if (cmb.SelectedIndex >= 0) use(addrs[cmb.SelectedIndex].Key); };
                    Stack(w.Body, cmb, Gap(DockStyle.Top, 6), pic, urlRow);
                }
                else Stack(w.Body, pic, urlRow);
                use(addrs[0].Key);
                w.Say("Aștept să fie scanat codul. Fereastra trebuie să rămână deschisă.", Theme.TextSoft);
                server.Opened = who => w.Ui(() => w.Say("Pagina s-a deschis pe celălalt dispozitiv. Aștept descărcarea…", Theme.Text));
                server.Progress = (who, i, sent, size) =>
                {
                    if (sent < size) { w.Progress("Se descarcă: " + files[i].Name, sent, size); return; }
                    w.Progress("Gata", 1, 1);
                    w.Ui(() => { w.Say("Descărcat: " + files[i].Name, Theme.Success); });
                    BeginInvokeSafe(() => SetStatus("Trimis cu cod QR: " + files[i].Name, Tone.Success));
                };
                SendButton(w, "Închide", null, ButtonKind.Secondary, () => w.Close());
                w.ShowDialog(this);
                if (pic.Image != null) pic.Image.Dispose();
            }
        }

        // ================================================================ alte aplicații, e-mail, copiere

#if !LINUX
        void SendByWindowsShare(List<TransferFile> files)
        {
            try { WinShare.Show(Handle, files.Select(f => f.Path).ToList(), files.Count == 1 ? SendTitle(files) : "Book Downloader: " + files.Count + " fișiere"); }
            catch (Exception ex) { SetStatus("Panoul de partajare al Windows nu a pornit: " + ex.Message, Tone.Error); }
        }
#endif

        async void SendByMail(List<TransferFile> files)
        {
            string subject = files.Count == 1 ? Path.GetFileNameWithoutExtension(files[0].Name) : files.Count + " lucrări";
            if (files.Sum(f => f.Size) > 25L * 1024 * 1024 && MessageBox.Show(this,
                "Fișierele au " + ShareServer.SizeText(files.Sum(f => f.Size)) + ". Cele mai multe adrese de e-mail nu primesc mai mult de 20–25 MB.\n\nContinui?", "Trimite prin e-mail",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
#if LINUX
            string exe = Platform.Which("xdg-email");
            if (exe == null) { SetStatus("Nu găsesc xdg-email (pachetul xdg-utils).", Tone.Error); return; }
            try
            {
                Process.Start(new ProcessStartInfo(exe, "--utf8 --subject " + Platform.Quote(subject) + string.Concat(files.Select(f => " --attach " + Platform.Quote(f.Path)))) { UseShellExecute = false });
                SetStatus("Alege destinatarul în fereastra de e-mail.", Tone.Info);
            }
            catch (Exception ex) { SetStatus("E-mailul nu a pornit: " + ex.Message, Tone.Error); }
            await Task.Yield();
#else
            if (WinMail.HasClient())
            {
                SetStatus("Alege destinatarul în fereastra de e-mail.", Tone.Info);
                if (await WinMail.Compose(files.Select(f => f.Path).ToList(), subject)) return;
            }
            // e-mail doar în browser (Gmail, Yahoo): mesaj nou, iar fișierul se lipește din clipboard
            CopyFilesToClipboard(files);
            try { Platform.Open("mailto:?subject=" + Uri.EscapeDataString(subject)); } catch { }
            ShowNotice(GCopy, Theme.Accent, "Fișierul e copiat", "Lipește-l (Ctrl+V) în mesajul de e-mail.", null);
#endif
        }

        void CopyFilesToClipboard(List<TransferFile> files)
        {
            try
            {
                var c = new StringCollection();
                c.AddRange(files.Select(f => f.Path).ToArray());
                Clipboard.SetFileDropList(c);
                SetStatus((files.Count == 1 ? "Fișierul e copiat" : files.Count + " fișiere copiate") + ". Lipește cu Ctrl+V în WhatsApp, Telegram, e-mail sau alt folder.", Tone.Success);
            }
            catch (Exception ex) { SetStatus("Nu am putut copia: " + ex.Message, Tone.Error); }
        }

        async void CopyFilesToFolder(List<TransferFile> files)
        {
            string target;
            using (var dlg = new FolderBrowserDialog { Description = "Alege stickul, cardul sau folderul în care copiez " + (files.Count == 1 ? "lucrarea" : files.Count + " lucrări") + ".", ShowNewFolderButton = true })
            {
                try
                {
                    var usb = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady);
                    if (usb != null) dlg.SelectedPath = usb.RootDirectory.FullName;
                }
                catch { }
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                target = dlg.SelectedPath;
            }
            SetStatus("Copiez în " + target + "…", Tone.Info);
            try
            {
                string last = null;
                await Task.Run(() =>
                {
                    foreach (var f in files)
                    {
                        string dst = Path.Combine(target, f.Name);
                        for (int i = 2; File.Exists(dst) && !string.Equals(Path.GetFullPath(dst), Path.GetFullPath(f.Path), StringComparison.OrdinalIgnoreCase) && new FileInfo(dst).Length != f.Size; i++)
                            dst = Path.Combine(target, Path.GetFileNameWithoutExtension(f.Name) + " (" + i + ")" + Path.GetExtension(f.Name));
                        if (!File.Exists(dst)) File.Copy(f.Path, dst);
                        last = dst;
                    }
                });
                SetStatus((files.Count == 1 ? "Copiat" : files.Count + " lucrări copiate") + " în " + target + ".", Tone.Success);
                ShowToast(GCheck, Theme.Success, files.Count == 1 ? "Lucrarea a fost copiată" : files.Count + " lucrări copiate", target, last);
            }
            catch (Exception ex) { SetStatus("Copierea nu a reușit: " + ex.Message, Tone.Error); }
        }
    }
}
