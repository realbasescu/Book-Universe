using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>
    /// Cum vorbește aplicația cu utilizatorul, la fel pe toate paginile:
    ///  • bara de stare: mesajul are iconiță și culoare după ce înseamnă (informație, succes, avertisment, eroare) și clipește scurt;
    ///  • orice lucru în fundal e o „operație”: butonul care a pornit-o se rotește (și devine „Oprește” unde se poate),
    ///    pagina ei din meniul din stânga are un cerc care se rotește, iar bara de stare arată în dreapta ce rulează;
    ///  • ce se termină pe altă pagină decât cea deschisă apare ca notificare în colț, cu clic spre pagina ei;
    ///  • un câmp obligatoriu lăsat gol clipește roșu, cu explicația în bara de stare.
    /// </summary>
    public partial class MainForm
    {
        StatusBarView statusBar;
        ToolTip statusTip;

        sealed class UiJob
        {
            public string Name;
            public NavButton Nav;
            public NeonButton Button;
        }
        readonly List<UiJob> jobs = new List<UiJob>();

        // ------------------------------------------------------------------ bara de stare
        void SetStatus(string text) { SetStatus(text, GuessTone(text)); }

        void SetStatus(string text, Tone tone)
        {
            if (statusBar == null) return;
            statusBar.Show(text, tone);
        }

        /// <summary>Tonul unui mesaj după cuvintele lui, ca mesajele existente să primească singure iconița potrivită.</summary>
        static Tone GuessTone(string text)
        {
            string t = (text ?? "").Trim();
            string l = t.ToLowerInvariant();
            if (l.Length == 0 || l == "gata.") return Tone.Info;
            if (l.Contains("eșuat") || l.Contains("eroare") || l.StartsWith("nu am putut") || l.Contains("nu a reușit") || l.Contains("nu au răspuns"))
                return Tone.Error;
            if (l.StartsWith("niciun") || l.StartsWith("nicio") || l.StartsWith("nu am găsit") || l.StartsWith("bifează") || l.StartsWith("scrie") ||
                l.StartsWith("selectează") || l.StartsWith("fă întâi") || l.StartsWith("se poate converti doar") || l.Contains("se instalează deja"))
                return Tone.Warning;
            if (t.EndsWith("…") || t.EndsWith("...")) return Tone.Busy;
            if (l.StartsWith("am găsit") || l.StartsWith("descărcat") || l.StartsWith("convertit") || l.StartsWith("căutare terminată") ||
                l.Contains("s-a terminat") || l.Contains("copiat") || l.Contains("salvat") || l.Contains("reîncărcată") || l.Contains("actualizată") ||
                l.Contains("în coada de descărcare") || l.Contains("pornit"))
                return Tone.Success;
            return Tone.Info;
        }

        Control BuildStatusBar()
        {
            statusBar = new StatusBarView { Dock = DockStyle.Bottom, Height = S(28) };
            statusTip = new ToolTip { InitialDelay = 300, ShowAlways = true };
            statusBar.ActivityClick += (s, e) =>
            {
                // clic pe „ce rulează”: du-mă la pagina ei
                var j = jobs.LastOrDefault(x => x.Nav != null);
                if (j != null) ShowPage(PageOf(j.Nav), j.Nav);
            };
            return statusBar;
        }

        // ------------------------------------------------------------------ operațiile din fundal
        /// <summary>
        /// Începe o operație: butonul ei se rotește, pagina din meniu are cercul ei, bara de stare o arată în dreapta.
        /// Se încheie cu EndJob (de obicei în finally).
        /// </summary>
        object BeginJob(string name, NavButton nav, NeonButton button)
        {
            var j = new UiJob { Name = name, Nav = nav, Button = button };
            jobs.Add(j);
            if (button != null) button.Busy = true;
            UpdateJobs();
            return j;
        }

        void EndJob(object job)
        {
            var j = job as UiJob;
            if (j == null || !jobs.Remove(j)) return;
            if (j.Button != null && !jobs.Any(x => x.Button == j.Button)) j.Button.Busy = false;
            UpdateJobs();
        }

        /// <summary>Schimbă textul operației (de ex. progresul) fără să o închei.</summary>
        void RenameJob(object job, string name)
        {
            var j = job as UiJob;
            if (j == null || !jobs.Contains(j)) return;
            j.Name = name;
            UpdateJobs();
        }

        void UpdateJobs()
        {
            foreach (var n in new[] { navBooks, navStores, navArticles, navMap, navDownloads, navMirrors, navSettings })
                if (n != null) n.Busy = jobs.Any(j => j.Nav == n);
            if (statusBar == null) return;
            statusBar.Activity = jobs.Count == 0 ? "" : jobs.Count == 1 ? jobs[0].Name : jobs.Count + " operații în curs";
            statusTip.SetToolTip(statusBar, jobs.Count > 1 ? string.Join("\n", jobs.Select(j => "• " + j.Name)) + "\n\nClic: du-mă la ultima" :
                                            jobs.Count == 1 ? jobs[0].Name + "\nClic: du-mă la pagina ei" : null);
        }

        Panel PageOf(NavButton nav)
        {
            if (nav == navStores) return pageStores;
            if (nav == navArticles) return pageArticles;
            if (nav == navMap) return pageMap;
            if (nav == navDownloads) return pageDownloads;
            if (nav == navMirrors) return pageMirrors;
            if (nav == navSettings) return pageSettings;
            return pageBooks;
        }

        bool OnPage(NavButton nav) { return nav != null && nav.Active && WindowState != FormWindowState.Minimized && ContainsFocus; }

        /// <summary>
        /// O operație s-a terminat: dacă utilizatorul e pe altă pagină (sau în altă fereastră), îi spunem printr-o notificare
        /// pe care o poate apăsa ca să ajungă la rezultat. Pe pagina ei rezultatul se vede oricum.
        /// </summary>
        void NotifyDone(NavButton nav, Tone tone, string title, string text)
        {
            if (OnPage(nav)) return;
            string glyph = tone == Tone.Error ? GWarn : tone == Tone.Warning ? GInfo : GCheck;
            ShowNotice(glyph, StatusBarView.ColorOf(tone), title, text, () => ShowPage(PageOf(nav), nav));
        }

        /// <summary>Fiecare comutator și valoare din Setări confirmă în bara de stare că s-a salvat.</summary>
        void ConfirmSettingChanges(Control root)
        {
            foreach (Control c in root.Controls)
            {
                var t = c as ToggleSwitch;
                var n = c as NumericUpDown;
                if (t != null)
                {
                    var tt = t;
                    tt.CheckedChanged += (s, e) => SetStatus("Salvat: „" + tt.Text + "” " + (tt.Checked ? "pornit." : "oprit."), Tone.Success);
                }
                else if (n != null)
                {
                    var nn = n;
                    nn.ValueChanged += (s, e) => SetStatus("Salvat: " + nn.Value + " descărcări în paralel.", Tone.Success);
                }
                ConfirmSettingChanges(c);
            }
        }

        // ------------------------------------------------------------------ câmpuri obligatorii
        /// <summary>Câmpul trebuie completat: clipește roșu, primește cursorul, iar bara de stare spune ce lipsește.</summary>
        void Nudge(InputBox box, string message)
        {
            if (box != null)
            {
                box.Box.Focus();
                box.Flash();
            }
            SetStatus(message, Tone.Warning);
        }
    }
}
