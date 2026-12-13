# Book Downloader

Aplicație Windows (cu installer) care caută și descarcă:

- **cărți** de pe Library Genesis, Memory of the World, Randombook și Anna's Archive, după titlu, autor, ISBN, serie sau editură (logica LibGen e preluată din [totallynotdavid/books](https://github.com/totallynotdavid/books), licență MIT);
- **articole științifice** după DOI, link doi.org, link de editură sau PMID, prin oglinzile Sci-Hub (inclusiv sci-hub.reatk.com); numele fișierului se ia de la Crossref;
- **disponibilitatea unei cărți** în anticariatele și librăriile din România, la edituri, în marile librării și anticariate din străinătate și în biblioteci digitale (aproximativ 85 de site-uri; lista se poate extinde);
- **starea oglinzilor** de pe [open-slum.org](https://open-slum.org/): aplicația folosește LibGen, Sci-Hub, Anna's Archive, Randombook (libgen.pw/.me/.xyz), Memory of the World și Welib, în ordinea stării, și trece pe următoarea oglindă dacă una nu răspunde.

## Instalare

Descarcă installerul (`BookDownloader-Setup-<versiune>.exe`) de pe pagina [Releases](../../releases/latest) și rulează-l. Instalarea se poate face doar pentru utilizatorul curent, fără drepturi de administrator, sau pentru toți utilizatorii. Aplicația cere .NET Framework 4.8, care e inclus în Windows 10 (1903+) și Windows 11.

## Folosire

| Pagină | Ce face |
| --- | --- |
| Cărți (Ctrl+1) | Căutare cu filtre (câmp, colecție, format, număr de rezultate, surse); panou de detalii; dublu-clic sau „Descarcă”. Clic dreapta → „Verifică disponibilitatea în librării și anticariate”. |
| Disponibilitate (Ctrl+2) | Caută titlul (și autorul) sau ISBN-ul în toate magazinele din categoriile bifate, în paralel. Fiecare magazin apare ca „disponibil”, „stoc epuizat”, „nu are”, „de verificat” sau „blocat”, cu titlul găsit și prețul. Dublu-clic deschide produsul. |
| Articole (Ctrl+3) | Lipești unul sau mai mulți DOI (câte unul pe linie) și apeși „Descarcă PDF”. |
| Descărcări (Ctrl+4) | Coada de descărcări cu progres și viteză; jurnalul fiecărei descărcări (ce linkuri s-au încercat și de ce); descărcare manuală din browser dacă cea automată eșuează. |
| Oglinzi (Ctrl+5) | Stările de pe open-slum.org, testul oglinzilor și vitezele învățate ale providerilor de descărcare. |
| Setări (Ctrl+6) | Folderul de descărcare, descărcări simultane, tema, verificarea MD5, comutarea pe servere mai rapide, lista de magazine. |

**Teme** (butonul din stânga jos sau Ctrl+T): *Neon* (albastru-noapte), *Terminal* (negru, verde de consolă, font monospace) și *Academic* (gri-maroniu cald, accent teracotă, titluri cu serife).

### Cum se asigură descărcarea

1. Linkurile pentru o carte se adună de la toate sursele (toate oglinzile LibGen, Randombook, Anna's Archive, IPFS, Memory of the World).
2. Se încearcă în ordinea **vitezelor învățate**: aplicația memorează, pentru fiecare server, viteza medie, reușitele și eșecurile (`%APPDATA%\BookDownloader\providers.tsv`). Serverele care au căzut recent sunt amânate.
3. Dacă un transfer se întrerupe, se blochează (30 s fără date) sau serverul e mult mai lent decât altele cunoscute, aplicația trece pe următorul link și **continuă de unde a rămas** (HTTP Range), când fișierul e identificat prin MD5.
4. Fișierul terminat e verificat prin MD5. Un fișier greșit e respins, iar serverul care l-a trimis nu mai e încercat.
5. Dacă niciun link nu merge, aplicația reîncearcă în mai multe runde și, la nevoie, descarcă alt fișier al aceleiași cărți (alt format sau altă ediție din rezultate).

### Lista de magazine

Lista e în `%APPDATA%\BookDownloader\stores.txt` (Setări → „Editează lista de librării și anticariate”). Fiecare rând arată așa:

```
Categorie | Nume | URL de căutare cu {q} | opțiuni
```

`{q}` e textul căutat (`{q+}` cu spații înlocuite de +, `{q-}` cu cratimă). Dacă pui doar adresa site-ului, aplicația îi găsește singură formularul de căutare. Opțiuni: `off` (dezactivat), `browser` (doar în browser), `shopify`.

Când un site cere o verificare anti-bot (Cloudflare, captcha, DDoS-Guard) sau serverul de fișiere e căzut, aplicația nu încearcă să ocolească verificarea: marchează site-ul ca „blocat” și îți propune să deschizi pagina în browser.

Respectă drepturile de autor și legislația din țara ta: descarcă doar ce ai dreptul să descarci.

### Actualizări

La pornire, aplicația verifică pe GitHub Releases dacă există o versiune nouă (se poate opri din Setări → Actualizări). Dacă există, în stânga jos apare butonul „Update la vX.Y.Z”. La apăsare, aplicația descarcă installerul, îi verifică hash-ul SHA-256, îl rulează silențios și repornește. Setările, statisticile și lista de magazine rămân neschimbate.

## Build

Nu ai nevoie de Visual Studio: compilatorul C# vine cu .NET Framework 4.x din Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Rezultat:

- `dist\app\BookDownloader.exe`: aplicația;
- `dist\BookDownloader-Setup-<versiune>.exe`: installerul. Pentru el e nevoie de Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

Versiunea se schimbă într-un singur loc: `AssemblyVersion` din `src/Program.cs`.

### Publicarea unei versiuni noi

1. Mărește versiunea în `src/Program.cs` (de exemplu `1.2.0.0` → `1.3.0.0`).
2. Rulează:

```powershell
powershell -ExecutionPolicy Bypass -File release.ps1 -Notes "Ce s-a schimbat în versiunea asta"
```

Scriptul compilează, urcă codul pe GitHub și creează release-ul `vX.Y.Z` cu installerul și hash-ul lui. Aplicațiile instalate îl găsesc la următoarea pornire. Ai nevoie de Git și GitHub CLI, logat cu `gh auth login`.

## Structura

| Fișier | Rol |
| --- | --- |
| `src/LibGen.cs` | Căutare și linkuri de descărcare LibGen, pe toate oglinzile (port al `searchBooks` / `getDownloadUrls`). |
| `src/Sources.cs` | Celelalte surse de cărți: Memory of the World, Randombook, Anna's Archive; adunarea tuturor linkurilor unei cărți; fișiere echivalente. |
| `src/Stores.cs` | Catalogul de librării și anticariate, căutarea în paralel și interpretarea paginilor de rezultate. |
| `src/Providers.cs` | Statisticile providerilor de descărcare (viteză, reușite, eșecuri) și ordonarea linkurilor. |
| `src/AuthorParser.cs` | Parserul de autori (port al `src/parsers/authors/`; trece toate cele 50 de teste ale proiectului original). |
| `src/SciHub.cs` | Rezolvarea DOI pe oglinzile Sci-Hub și metadate Crossref. |
| `src/Mirrors.cs` | Citirea open-slum.org și ordonarea oglinzilor pentru fiecare serviciu. |
| `src/Downloader.cs` | Coada de descărcări: runde, comutare între linkuri și servere, reluare, verificare MD5, jurnal. |
| `src/Updater.cs` | Actualizările: verificarea pe GitHub Releases, descărcarea și verificarea installerului. |
| `src/Theme.cs` | Cele trei teme și controalele desenate manual. |
| `src/MainForm.cs` | Interfața. |
| `installer/setup.iss` | Scriptul Inno Setup. |
