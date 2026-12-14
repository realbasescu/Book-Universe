using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace BookDownloader
{
    /// <summary>Butonul „Golește”: oprește căutarea în curs și readuce pagina la starea de la pornire.</summary>
    public partial class MainForm
    {
        string artEmptyDefault, artInfoDefault, storesEmptyDefault;

        NeonButton ClearButton(Action clear)
        {
            var b = new NeonButton("Golește", GClear, ButtonKind.Secondary) { Dock = DockStyle.Right };
            b.Fit();
            b.Click += (s, e) => clear();
            clearTips.SetToolTip(b, "Șterge căutarea și rezultatele, ca la pornire (Esc în câmpul de căutare)");
            return b;
        }

        readonly ToolTip clearTips = new ToolTip();

        /// <summary>Esc într-un câmp de căutare cu text golește pagina.</summary>
        static void EscClears(InputBox box, Action clear)
        {
            box.Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                e.SuppressKeyPress = true;
                clear();
            };
        }


        void ClearBooksPage()
        {
            foreach (var c in new[] { searchCts, fileCheckCts, deepCts }) if (c != null) c.Cancel();
            txtQuery.Text = "";
            txtAuthor.Text = "";
            // golește doar modul afișat (precisă, tematică sau avansată); celelalte își păstrează rezultatele
            bookTabs[bookMode] = new BookTab();
            lnkSuggest.Visible = false;
            ShowResults();
            lblResults.Text = "Rezultate";
            SetBookMode(bookMode);   // textul de bun venit al modului curent
            BooksIdle(booksJobCts);
            SetStatus("Pagina Cărți a fost golită.");
            txtQuery.Box.Focus();
        }

        void ClearArticlesPage()
        {
            if (artCts != null) artCts.Cancel();
            if (artCheckCts != null) artCheckCts.Cancel();
            if (artDeepCts != null) artDeepCts.Cancel();
            txtArtQuery.Text = "";
            txtArtAuthor.Text = "";
            if (artMode == 0) txtDois.Text = "";
            artResults = new List<Article>();
            ShowArticles();
            lblArtResults.Text = "Rezultate";
            if (artEmptyDefault != null) artEmpty.Text = artEmptyDefault;
            if (artInfoDefault != null) lblArtInfo.Text = artInfoDefault;
            SetStatus("Pagina Articole a fost golită.");
            if (artMode == 0) txtDois.Box.Focus(); else txtArtQuery.Box.Focus();
        }

        void ClearStoresPage()
        {
            if (storeCts != null) storeCts.Cancel();
            txtStoreQuery.Text = "";
            txtStoreAuthor.Text = "";
            lvStores.Items.Clear();
            lvStores.Visible = false;
            storesEmpty.Visible = true;
            if (storesEmptyDefault != null) storesEmpty.Text = storesEmptyDefault;
            storeQuery = "";
            UpdateStoreCount();
            SetStatus("Pagina Disponibilitate a fost golită.");
            txtStoreQuery.Box.Focus();
        }
    }
}
