# Book Downloader

Aplicație Windows (cu installer), cu versiuni pentru [Linux](#linux) și [Android](#android), care caută și descarcă:

- **cărți** din bibliotecile online (Library Genesis, Memory of the World, Randombook, Anna's Archive, Internet Archive, Project Gutenberg, Open Library, Wikisource, Google Books), după titlu, autor, ISBN, serie sau editură (logica LibGen e preluată din [totallynotdavid/books](https://github.com/totallynotdavid/books), licență MIT);
- **cărți și articole pe o temă**: tema scrisă în română se traduce automat în limbile alese (engleză, germană, franceză…) și se caută în cataloage și indexuri academice (Crossref, Google Books, Open Library, archive.org, OpenAlex, CORE, DOAJ);
- **căutare avansată pe tot internetul**, ca ultimă soluție pentru un titlu negăsit: biblioteci, căutare în textul integral, DuckDuckGo, directoare de fișiere; se acceptă doar fișiere care sunt într-adevăr cărți (verificate după conținut, nu după extensie) și sunt scanate cu Microsoft Defender;
- **articole științifice** după DOI, link doi.org, link de editură sau PMID, din surse cu acces liber sau prin oglinzile Sci-Hub; numele fișierului se ia de la Crossref;
- **disponibilitatea unei cărți** în anticariatele, librăriile și editurile din România și în marile librării și anticariate din străinătate (aproximativ 85 de site-uri; lista se poate extinde), cu filtre pe oraș, pe ediție (tipărită sau ebook) și pe modul de căutare (titlu și autor, doar titlu, doar autor, oriunde);
- **starea oglinzilor** de pe [open-slum.org](https://open-slum.org/): aplicația folosește LibGen, Sci-Hub, Anna's Archive, Randombook (libgen.pw/.me/.xyz), Memory of the World și Welib, în ordinea stării, și trece pe următoarea oglindă dacă una nu răspunde.

## Instalare

Descarcă installerul (`BookDownloader-Setup-<versiune>.exe`) de pe pagina [Releases](../../releases/latest) și rulează-l. Instalarea se poate face doar pentru utilizatorul curent, fără drepturi de administrator, sau pentru toți utilizatorii. Aplicația cere .NET Framework 4.8, care e inclus în Windows 10 (1903+) și Windows 11.

## Folosire

| Pagină | Ce face |
| --- | --- |
| Cărți (Ctrl+1) | Trei moduri: **Căutare precisă** (titlu, autor, ISBN, în sursele bifate la „Surse”), **Căutare tematică** (o temă, tradusă automat în limbile alese; pentru cărțile din catalog aplicația verifică singură dacă există fișiere) și **Căutare avansată** (pe tot internetul, 1–5 minute). Fiecare mod își păstrează căutarea și rezultatele până la o nouă căutare în el sau „Golește”; căutarea tematică arată doar cărțile pe temă, în limbile bifate. Aceeași carte găsită în mai multe surse apare **un singur rând**, cu toate sursele și formatele; dacă exemplarele diferă (format, mărime, an, editură, limbă), „Alege sursa (n)” le arată pe toate, ca să alegi. Rămân doar rezultatele care se potrivesc cu câmpul ales (la „Titlu”, toate cuvintele în titlu, titlul exact primul), iar căutarea tematică după titlul unei opere („Moartea fericită”) nu aduce traduceri fără legătură („Happy Death Day”). Coloana „Disponibilitate” arată dacă o carte e descărcabilă, liberă online, de împrumutat, doar o fișă de catalog sau doar o **previzualizare** (un fragment: PDF de cel mult 30 de pagini, fișier foarte mic sau marcat „sample/preview”; și după descărcare, un PDF de câteva pagini e semnalat ca previzualizare); dublu-clic pe „descărcabil” (sau pe format) pornește descărcarea. Clic dreapta → „Verifică disponibilitatea în librării și anticariate”. |
| Disponibilitate (Ctrl+2) | Caută titlul și autorul (sau ISBN-ul) în magazinele din categoriile și locațiile alese, în paralel. „Caută după”: titlu și autor, doar titlu, doar autor sau oriunde (căutare largă, pentru o temă). „Ediție”: tipărită, electronică sau ambele. „Locație”: doar orașele în care au magazine categoriile bifate (din listă și de pe Hartă), cu numărul lor și adresele la trecerea mouse-ului, pe două coloane, cu butoane care bifează toate orașele sau o regiune întreagă, plus magazinele online; pentru magazinele din străinătate nu se aplică. Fiecare magazin apare ca „disponibil”, „stoc epuizat”, „stoc necunoscut”, „nu are”, „de verificat” sau „blocat”, cu ediția, titlul găsit și prețul. Paginile care își aduc rezultatele prin JavaScript sau trec printr-o verificare automată („Un moment…”) se deschid într-un browser intern ascuns (WebView2, motorul Edge), ca în Edge; doar site-urile care cer omului să confirme „nu sunt robot” rămân „blocate”, de deschis în browser. |
| Articole (Ctrl+3) | **După DOI** (câte unul pe linie; ce nu e pe Sci-Hub, de exemplu cărțile și lucrările apărute după 2021, se caută după titlu și autor în LibGen, Randombook și Anna's Archive), **Căutare articole** (temă, titlu sau autor, în Crossref, OpenAlex, CORE, DOAJ; filtrul „Doar cu PDF liber”; la autor, „Oana Șerban” găsește doar autorii cu acest prenume, inclusiv „O. Șerban”, iar „Șerban” singur îi găsește pe toți) și **Căutare avansată** pe tot internetul. Rezultatele respectă limbile bifate (la temă, doar articolele pe temă), iar panoul din dreapta arată detaliile articolului și rezumatul. Coloana „Acces” se verifică în fundal: „PDF verificat” chiar se descarcă, linkurile libere care nu duc la un PDF dispar. Un articol se descarcă întâi din sursa cu acces liber, apoi de pe pagina lui (revistă, depozitul universității, inclusiv DSpace), apoi prin DOI. |
| Bibliografie (Ctrl+8) | Toată opera unui autor: cărțile (aceleași 9 surse ca la Cărți) și articolele lui (Crossref, OpenAlex, CORE, DOAJ), doar cele în care el chiar e autor, câte un rând pe lucrare, cu anul, limbile, formatele și sursele ei (cele mai noi primele; coloanele se pot sorta). Dublu-clic descarcă lucrarea; clic dreapta → „Alege sursa” (toate exemplarele, în Cărți sau Articole), „Caută titlul în Cărți / Articole”, „Copiază lista”. |
| Hartă (Ctrl+4) | Librăriile și anticariatele din România pe hartă: căutare după oraș, nume sau stradă, filtre (anticariate, librării, doar cu site), culoare diferită pentru locurile cu site; anticariatele sunt cercuri, librăriile o carte deschisă. Clic pe un loc → card cu adresă, program, telefon, site și butoanele „Deschide în Google Maps” și „Traseu”. Clic-dreapta pe hartă → adaugă un loc lipsă sau caută anticariatele din zonă pe Google Maps. „Actualizează din OpenStreetMap” descarcă datele din nou. **Harta detaliată** (vezi mai jos) se descarcă la prima deschidere a hărții, la cerere (circa 65 MB), și merge fără internet; butonul „Harta detaliată” o actualizează sau o șterge. După o căutare la Disponibilitate, locurile magazinelor care au cartea apar cu **verde** (cu titlul, prețul și linkul cărții în cardul locului); „Vezi pe hartă” (lângă rezultate sau în meniul unui rând) duce acolo. |
| Descărcări (Ctrl+5) | Coada de descărcări cu progres și viteză; jurnalul fiecărei descărcări (ce linkuri s-au încercat și de ce); descărcare manuală din browser dacă cea automată eșuează. **Convertește**: între EPUB, AZW3, MOBI, PDF, DOCX, FB2, TXT și RTF cu Calibre (se instalează din aplicație: instalatorul oficial se descarcă direct de pe GitHub în câteva secunde și se verifică după SHA-256; winget rămâne rezerva). Un **PDF scanat** (doar imaginile paginilor) devine DOCX, TXT sau EPUB cu text editabil prin recunoașterea textului (OCR) inclusă în Windows 10/11, în limba română: nimic de descărcat, aproximativ 40 de secunde pentru 350 de pagini; coperta rămâne imagine, antetele și numerele de pagină dispar, cuvintele despărțite la capăt de rând se refac. Dacă Windows nu are limba română pentru OCR, butonul „Adaugă limba română la OCR” o instalează (câțiva MB). Când o instalare sau o conversie durează mai mult de 20 de secunde, rândul spune cât mai poate dura. |
| Oglinzi (Ctrl+6) | Stările de pe open-slum.org, testul oglinzilor și vitezele învățate ale providerilor de descărcare. |
| Setări (Ctrl+7) | Folderul de descărcare, descărcări simultane, tema (și temele personalizate), verificarea MD5, comutarea pe servere mai rapide, lista de magazine, chei API opționale (Google Books, OpenAlex). |

**Teme** (butonul din stânga jos sau Ctrl+T), în ordine: *Academic* (implicită: gri-maroniu cald, accent teracotă, titluri cu serife), *Sci-Hub* (hârtie veche, mai puțin luminoasă, roșu-închis și muștar, titluri cu litere de mașină de scris), *Neon* (albastru-noapte) și *Terminal* (negru, culori aprinse cu contrast mare, butoane plate), plus oricâte teme personalizate (Setări → Aspect → „Personalizează…”: numele temei, cinci culori, fontul textului și al titlurilor, mărimea textului, butoane plate, colțuri drepte; aplicația arată contrastul ales). Pe o temă personalizată, „Modifică…” o schimbă, „Temă nouă…” mai creează una, iar „Șterge tema” o șterge doar pe ea, după confirmare. Iconița aplicației (pe desktop, în bara de activități, bara de titlu și installer) e varianta închisă la culoare: plăcuță maro-închis, carte crem, insignă teracotă; doar sigla din meniul lateral își ia culorile din tema aleasă.

**Panoul de detalii** (Cărți, Articole): primul clic pe un rând arată detaliile în dreapta; încă un clic pe același rând, ✕ din colțul panoului sau Esc îl ascunde, iar lista se lărgește ca titlurile să se vadă întregi. Dublu-clicul (descărcarea) nu ascunde panoul. Când îngustezi o coloană, coloana titlului ia spațiul rămas.

**Limba** cărților și articolelor apare scrisă complet, în română (Italiană, Spaniolă, Franceză…), oricum ar fi notată de sursă („ita”, „it”, „Italian”, „spa”, „es-ES”…). Când sursa nu o declară, aplicația o deduce din titlu și o marchează „(după titlu)”.

**Crossref fără limită**: Crossref primește o cerere pe secundă fără cheie; aplicația le pune la coadă. Dacă Crossref tot refuză (limită atinsă sau serviciu căzut), căutarea tematică de cărți și căutarea de articole trec automat pe OpenAlex, care indexează aceleași DOI-uri; rezultatele apar cu nota „prin OpenAlex (rezerva pentru Crossref)”.

### Cum se asigură descărcarea

1. Linkurile pentru o carte se adună de la toate sursele (toate oglinzile LibGen, Randombook, Anna's Archive, IPFS, Memory of the World).
2. Se încearcă în ordinea **vitezelor învățate**: aplicația memorează, pentru fiecare server, viteza medie, reușitele și eșecurile (`%APPDATA%\BookDownloader\providers.tsv`). Serverele care au căzut recent sunt amânate.
3. Dacă un transfer se întrerupe, se blochează (30 s fără date) sau serverul e mult mai lent decât altele cunoscute, aplicația trece pe următorul link și **continuă de unde a rămas** (HTTP Range), când fișierul e identificat prin MD5.
4. Fișierul terminat e verificat prin MD5. Un fișier greșit e respins, iar serverul care l-a trimis nu mai e încercat.
5. Dacă niciun link nu merge, aplicația reîncearcă în mai multe runde și, la nevoie, descarcă alt fișier al aceleiași cărți (alt format sau altă ediție din rezultate).
6. **Fără insistență**: un server care răspunde „ocupat” sau „prea multe cereri” (HTTP 503, 429) nu mai e întrebat 20 de minute (sau cât cere el prin Retry-After); dacă refuză din nou imediat după pauză, pauza se dublează, până la 4 ore. Între timp descărcarea trece pe celelalte surse ale aceluiași MD5, iar dacă niciuna nu are fișierul, mesajul spune ce server a refuzat și ora până la care nu mai e întrebat. Pentru 502 și 504 (server căzut) e o singură reîncercare după 5 secunde, apoi 5 minute de pauză. Așa aplicația nu mai arată ca un robot care bate la ușă, lucru care poate duce la blocarea adresei tale de către server. Pauzele se păstrează în `providers.tsv`, deci și după repornire.

### Lista de magazine

Lista e în `%APPDATA%\BookDownloader\stores.txt` (Setări → „Editează lista de magazine”). Fiecare rând arată așa:

```
Categorie | Nume | URL de căutare cu {q} | opțiuni | Oraș
```

Orașul (sau orașele, separate prin virgulă) e folosit de filtrul „Locație”; un magazin fără oraș e considerat online, cu livrare în toată țara. Orașul se poate seta și din aplicație: clic dreapta pe magazin → „Orașul și adresa magazinului…”.

`{q}` e textul căutat (`{q+}` cu spații înlocuite de +, `{q-}` cu cratimă). Dacă pui doar adresa site-ului, aplicația îi găsește singură formularul de căutare. Opțiuni: `off` (dezactivat), `browser` (doar în browser), `shopify`.

Când un site cere o verificare anti-bot (Cloudflare, captcha, DDoS-Guard) sau serverul de fișiere e căzut, aplicația nu încearcă să ocolească verificarea: marchează site-ul ca „blocat” și îți propune să deschizi pagina în browser.

Respectă drepturile de autor și legislația din țara ta: descarcă doar ce ai dreptul să descarci.

### Siguranța fișierelor

Fișierele găsite pe site-uri necunoscute (căutarea avansată, linkuri cu acces liber) sunt acceptate doar dacă primii octeți arată că sunt PDF, EPUB, DjVu, MOBI, FB2 sau text; programele și scripturile sunt respinse oricum ar fi numite. Fișierul primit e scanat cu Microsoft Defender (o amenințare îl șterge și trece la altă sursă) și e marcat ca venit de pe internet, ca Windows să-l trateze cu aceeași prudență ca pe orice descărcare din browser.

### Limbile pentru detectarea datelor cărților

Detectarea datelor (titlu, autor, editură) citește primele pagini; la PDF-urile scanate folosește OCR, iar cuvintele citite greșit („Pr supo iile”) le repară cu dicționarul limbii. Ambele merg cel mai bine când **limba cărții e instalată în Windows**: Setări → Limbi pentru detectarea datelor cărților arată, pentru fiecare limbă, dacă Windows are dicționarul și OCR-ul ei. Butonul „Instalează în Windows (recomandat)” adaugă doar componentele gratuite Microsoft „Tastare de bază” (dicționarul) și „Recunoaștere optică a caracterelor” (OCR), din Windows Update, cu permisiunea de administrator cerută de Windows; limba de afișare nu se schimbă. Fără drepturi de administrator, limba se poate adăuga și din Setări → Oră și limbă → Limbă și regiune.

Dacă nu se poate, aplicația oferă, doar la cerere, **rezerve** libere, descărcate din sursele oficiale și verificate după amprentă (SHA-256 / SHA-1):

- **dicționare Hunspell** pentru 26 de limbi, din proiectul [LibreOffice dictionaries](https://github.com/LibreOffice/dictionaries): fișierele sunt copiate nemodificate, cu README-urile, licențele (GPL, LGPL, MPL, BSD sau CC BY, după limbă) și sursa, în release-ul [`dictionare-2026-12-19`](https://github.com/realbasescu/Book-Universe/releases/tag/dictionare-2026-12-19); aplicația le citește cu un cititor Hunspell propriu (`src/HunspellLite.cs`), pentru că Windows nu folosește dicționare Hunspell externe;
- **[Tesseract OCR](https://github.com/tesseract-ocr/tesseract)** 5.5.3 (licență Apache 2.0), instalatorul oficial pentru Windows, instalat doar pentru utilizatorul curent în `%LOCALAPPDATA%\BookDownloader\limbi\tesseract` (are dezinstalare proprie), cu fișierele de limbă [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) (Apache 2.0). Se folosește doar pentru limbile fără OCR în Windows (de exemplu ucraineană, bulgară, croată, catalană, baltice).

Rezervele se pot șterge oricând din aceeași fereastră.

### Trimiterea cărților și articolelor

Clic dreapta pe una sau mai multe lucrări din Descărcări → **Trimite**:

| Cale | Pentru cine |
| --- | --- |
| Pe telefon, în Book Downloader | Telefonul are aplicația: Descărcări → „Primește”. Merge prin rețeaua locală (cel mai rapid) sau, fără nicio rețea, prin Bluetooth. Lucrarea intră direct în biblioteca telefonului, cu titlul, autorul, anul și revista ei. |
| Prin Bluetooth, către orice dispozitiv | Orice telefon Android sau calculator cu Bluetooth, fără nicio aplicație: apare întrebarea obișnuită „Accepți fișierul?”. Dacă telefonul refuză un tip de fișier (MOBI, DjVu…), acesta pleacă într-o arhivă .zip. iPhone-ul nu primește fișiere prin Bluetooth. |
| Cu cod QR, prin Wi-Fi | Orice telefon (și iPhone) sau calculator din aceeași rețea: scanează codul cu camera și descarcă din browser. Pagina există doar cât e deschisă fereastra, la o adresă greu de ghicit. |
| Prin altă aplicație | Panoul „Partajare” din Windows: WhatsApp, Partajare în apropiere, Phone Link etc. |
| Prin e-mail | Mesaj nou cu fișierul atașat, în Outlook, Thunderbird etc. |
| Copiază fișierul / pe un stick | Fișierul se lipește (Ctrl+V) în orice conversație sau se copiază în folderul ales. |

Între aplicații, fișierele pleacă direct de pe un dispozitiv pe celălalt, fără internet și fără server la mijloc, criptate (Diffie-Hellman, AES-256, HMAC-SHA-256). Prima dată, ambele ecrane arată un cod de 4 cifre care trebuie să fie același; după aceea dispozitivele se recunosc singure.

### Avertizarea Windows la prima instalare

Installerul nu e semnat digital, așa că la prima rulare Windows SmartScreen poate afișa „Windows a protejat computerul”: apasă „Mai multe informații” → „Rulează oricum”. Actualizările făcute din aplicație nu mai afișează avertizarea.

### Actualizări

La pornire, aplicația verifică pe GitHub Releases dacă există o versiune nouă (se poate opri din Setări → Actualizări). Dacă există, în stânga jos apare butonul „Actualizează la vX.Y.Z”. La apăsare, aplicația descarcă installerul, îi verifică hash-ul SHA-256, îl rulează silențios și repornește. Setările, statisticile și lista de magazine rămân neschimbate.

## Android

Aplicația există și pentru telefon (folderul `android/`, Kotlin + Jetpack Compose): Android 8.0 sau mai nou, adică telefoanele din ultimii aproximativ 8 ani (Samsung, Xiaomi/Redmi/POCO, Oppo, Realme, OnePlus, Motorola, Huawei, Pixel etc.). Pe tablete, pliabile și pe orizontală meniul trece în lateral.

**Instalare:** de pe pagina [Releases](../../releases) descarcă `BookDownloader-Android-<versiune>.apk` (release-urile `android-vX.Y.Z`) și deschide-l pe telefon. La prima instalare Android cere permisiunea „Instalează aplicații necunoscute” pentru browser sau managerul de fișiere.

**Ce are:** fila **Bibliografie** (toată opera unui autor, cărți și articole, câte un card pe lucrare, cu limbile, formatele și sursele ei, ca în versiunea Windows); căutarea de cărți în trei moduri, ca în versiunea Windows: **precisă** (LibGen, Memory of the World, Randombook, Anna's Archive, Internet Archive, Gutenberg, Open Library, Wikisource în limbile alese, Google Books; corectează termenii scriși greșit), **tematică** (tema se traduce în limbile alese și se caută în Crossref, Google Books, Open Library, archive.org, LibGen, Gutenberg; pentru fișele fără fișier aplicația verifică singură LibGen) și **avansată** (pe tot internetul: textul integral de pe archive.org, Europeana, DuckDuckGo, cu fișierele verificate; jurnalul căutării și „Caută și în browser”). Aceeași carte din mai multe surse e un singur card, cu toate sursele (fișa ei arată exemplarele, ca să alegi); previzualizările (fragmentele de câteva pagini) sunt marcate separat. Filtre pentru **limba cărților** (cărțile fără limbă declarată sunt recunoscute după titlu), format, număr de rezultate și ordine. Fișa unei cărți: verificare în librării, căutare pe internet, WorldCat, copierea MD5. Fila **Librării**: **Disponibilitate** (aceleași anticariate, librării și edituri ca în versiunea Windows, cu orașe, ediție tipărită/electronică, stoc și preț) și **Hartă**. Articole după DOI și căutare de articole (Crossref, OpenAlex, CORE, DOAJ, cu limbile alese și traducerea temei; PDF liber → pagina articolului → Sci-Hub → biblioteci), oglinzile de pe open-slum.org, același motor de descărcare (viteze învățate, reluare cu HTTP Range, verificare MD5, verificarea tipului real al fișierului). Fișierele ajung în `Download/Book Downloader`. Descărcările continuă cu ecranul stins (serviciu în prim-plan); pe telefoanele care opresc agresiv aplicațiile din fundal, aplicația arată cum se scoate de la economisirea bateriei. Un DOI sau un titlu se poate trimite din browser: Partajează → Book Downloader.

**Primește de pe calculator:** Descărcări → „Primește”, iar pe calculator clic dreapta pe lucrare → Trimite → „Pe telefon” (vezi [Trimiterea cărților și articolelor](#trimiterea-cărților-și-articolelor)). Pentru Bluetooth, prima dată apasă „Primește și prin Bluetooth” și acceptă ca telefonul să fie vizibil. Dacă rețeaua nu lasă calculatorul să găsească telefonul, scrie pe calculator adresa afișată pe telefon.

**Harta:** harta detaliată nu vine în APK; se descarcă la cerere din Librării → Hartă (circa 65 MB, se poate șterge din Setări). După „Verifică disponibilitatea”, „Vezi pe hartă” arată cu verde locurile magazinelor care au cartea; din fișa unui magazin, „Vezi pe hartă unde se află” arată doar locurile lui.

**Teme:** Academic, Sci-Hub, Neon, Terminal, **Dark mode** (negru adevărat pentru ecranele OLED, accent albastru) și Automat (Dark mode când telefonul e pe întunecat, Sci-Hub ziua).

**Doar în versiunea Windows:** conversia cu Calibre, OCR, scanarea cu Defender. Disponibilitatea folosește același algoritm ca pe Windows, inclusiv browserul intern ascuns (aici WebView) pentru paginile care își aduc rezultatele prin JavaScript.

**Actualizări:** la pornire aplicația caută pe GitHub cel mai nou release `android-vX.Y.Z`. Dacă există, apare banda „Versiune nouă”: aplicația descarcă APK-ul, îi verifică hash-ul SHA-256, numele pachetului și versiunea, apoi îl instalează (Android cere o confirmare). Dacă telefonul nu afișează confirmarea (unele telefoane, de ex. Xiaomi/HyperOS, o blochează când vine din fundal), banda arată butonul „Instalează manual”, care deschide direct instalarea APK-ului descărcat. Release-urile Android sunt marcate „nu cel mai recent”, ca aplicația Windows să-și găsească în continuare versiunile ei.

**Build și publicare** (cu JDK-ul din Android Studio și Android SDK):

```powershell
cd android; .\gradlew.bat assembleRelease
```

```powershell
powershell -ExecutionPolicy Bypass -File android\release-android.ps1 -NotesFile android\notes.md
```

Versiunea e în `android/version.properties` (`versionName` și `versionCode`, ambele mărite la fiecare release). APK-ul se semnează cu cheia din `android/signing/` (`release.jks` + `keystore.properties`), care **nu e în git**: păstrează o copie de siguranță. Fără aceeași cheie, telefoanele refuză actualizarea și aplicația trebuie dezinstalată și reinstalată. Harta din `android/app/src/main/assets/map/map.html` se generează din cea pentru Windows cu `python android/tools/patch-map.py`.

## Linux

Aceeași aplicație ca pe Windows, pentru Linux (release-urile `linux-vX.Y.Z`, începând cu 1.0.0; 1.1.0 e făcută din versiunea Windows 1.9.0). Merge pe Ubuntu, Debian, Linux Mint, Pop!_OS, Zorin, Fedora, Arch/Manjaro, openSUSE.

**Instalare:** de pe pagina [Releases](../../releases) descarcă din ultimul release `linux-v…`:

- Ubuntu, Debian, Mint și derivatele lor: `book-downloader_<versiune>_all.deb`, apoi `sudo apt install ./book-downloader_<versiune>_all.deb` (sau dublu-clic pe fișier);
- orice altă distribuție: `BookDownloader-Linux-<versiune>.tar.gz`, dezarhivează-l și rulează `./install.sh` în folderul obținut. Scriptul instalează programele necesare din depozitul distribuției (cere parola) și pune aplicația în `~/.local/share/book-downloader`, cu scurtătură în meniul de aplicații.

Aplicația pornește din meniu sau din terminal cu `book-downloader`.

**Ce e diferit față de Windows:**

- **OCR:** recunoașterea textului din cărțile scanate se face cu **Tesseract** (cu Poppler pentru paginile PDF). Nu mai e nevoie de pachetele de limbi ale Windows: Setări → Limbi instalează limbile din distribuție (`tesseract-ocr-ron` etc.) sau, dacă distribuția nu le are, le descarcă de la proiectul Tesseract. Chiar dacă pe același calculator există și Windows, OCR-ul și dicționarele lui nu pot fi folosite din Linux (sunt componente ale sistemului Windows, nu fișiere de sine stătătoare), iar Tesseract dă rezultate la fel de bune pentru română.
- **Dicționarele** pentru corectarea textului recunoscut: Hunspell (`hunspell-ro` etc.) sau dicționarele LibreOffice descărcate de aplicație.
- **Calibre** (conversiile MOBI, AZW3, FB2…): aplicația îl instalează singură, din arhiva oficială de pe GitHub (verificată după SHA-256), în folderul ei, fără drepturi de administrator; rezerva e pachetul distribuției. **DjVuLibre** pentru cărțile DJVU vine din distribuție.
- **Harta** se deschide în browserul tău, de la o adresă locală (doar pe calculatorul tău); cu aplicația schimbă mesaje la fel ca pe Windows (căutare, locuri verzi după Disponibilitate, adăugarea unui loc).
- **Browserul intern ascuns** pentru paginile de librării care au nevoie de JavaScript: Chromium, Google Chrome, Edge, Brave sau Vivaldi, dacă unul e instalat.
- **Trimiterea** pe telefon merge prin rețeaua locală și cu cod QR; Bluetooth folosește programul mediului de lucru (`gnome-bluetooth-sendto`, `blueman` sau `bluedevil`), iar e-mailul `xdg-email`.
- **Scanarea antivirus:** ClamAV (dacă e instalat) în loc de Microsoft Defender; fișierele descărcate primesc adresa de proveniență ca atribut (ca în Firefox/Chrome).
- Setările sunt în `~/.config/BookDownloader`, cărțile implicit în `~/Descărcări/Book Downloader` (folderul Descărcări al sistemului).

**Actualizări:** aplicația caută cel mai nou release `linux-vX.Y.Z` și se actualizează singură (pachetul .deb cu `apt`, după parola de administrator, sau arhiva .tar.gz în folderul ei), după verificarea SHA-256. Release-urile Linux sunt marcate „nu cel mai recent”, ca aplicația Windows să-și găsească în continuare versiunile ei.

**Build** (pe Linux, cu `mono-complete`, `dpkg-dev`, `python3-fonttools`): `sh linux/build.sh` → `dist/linux/`. Codul e același cu cel pentru Windows (`src/*.cs`, compilat cu simbolul `LINUX`), plus `src/Linux/` (harta, browserul intern, autotestul). Testele rulează pe GitHub Actions (`.github/workflows/linux.yml`): autotest (OCR, conversii, dicționare, hartă), tur cu capturi de ecran și instalarea pe Debian, Ubuntu, Fedora, Arch și openSUSE. Versiunea Linux e în `src/Linux/SelfTest.cs` (`AssemblyVersion`). Iconițele vin din Material Icons (licența Apache 2.0), puse în fontul `BookDownloaderIcons.ttf` cu `linux/make-icon-font.py`.

## Build

Nu ai nevoie de Visual Studio: compilatorul C# vine cu .NET Framework 4.x din Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Rezultat:

- `dist\app\BookDownloader.exe`: aplicația;
- `dist\BookDownloader-Setup-<versiune>.exe`: installerul. Pentru el e nevoie de Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

Versiunea se schimbă într-un singur loc: `AssemblyVersion` din `src/Program.cs`.

### Harta detaliată

Serverele de plăci OpenStreetMap au blocat aplicația, așa că harta se generează local din datele OpenStreetMap, cu scripturile din `tools/map` (Python 3, Java 21+, [Planetiler](https://github.com/onthegomap/planetiler)):

- toată România: drumurile principale, apele, localitățile (zoom 0–11);
- localitățile în care aplicația cunoaște librării sau anticariate: toate străzile, parcurile, căile ferate (zoom 12–13);
- în jur de 1 km în jurul fiecărei librării și al fiecărui anticariat: clădirile, numerele de casă, magazinele și obiectivele, potecile, drumurile de serviciu, podurile și tunelurile (zoom 14, mărit până la 19).

```powershell
python -I tools/map/zones.py        # locurile librăriilor (din assets/map și src/Bookshops.cs)
python -I tools/map/localities.py   # localitățile lor (din romania-latest.osm.pbf de la Geofabrik)
python -I tools/map/build.py        # tools/map/work/harta-romania.zip: plăci, stil MapLibre, fonturi
```

`tools/map/work/` (ignorat de git) trebuie să conțină `planetiler.jar`, `romania-latest.osm.pbf` și, în `dl/fonts`, fonturile Noto Sans în format PBF. Arhiva se publică ca release separat, care nu e „Latest”: `gh release create harta-AAAA-LL-ZZ tools/map/work/harta-romania.zip --latest=false`. Ambele aplicații iau cea mai nouă etichetă `harta-…` și verifică SHA-256 calculat de GitHub. Pagina hărții o desenează cu MapLibre GL JS prin pluginul pentru Leaflet.

### Publicarea unei versiuni noi

1. Mărește versiunea în `src/Program.cs` (de exemplu `1.4.0.0` → `1.5.0.0`).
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
| `src/VectorMap.cs` | Harta detaliată: găsirea pe GitHub Releases, descărcarea verificată și servirea plăcilor din arhivă paginii hărții. |
| `src/Discovery.cs` | Căutarea tematică: traducerea temei, cataloage de cărți (Crossref, Google Books, Open Library, archive.org), Gutenberg, Wikisource și indexuri de articole (Crossref, OpenAlex, CORE, DOAJ). |
| `src/DeepSearch.cs` | Căutarea avansată pe internet și verificarea fișierelor găsite. |
| `src/FileSafety.cs` | Recunoașterea tipului real al fișierelor, marcarea „venit de pe internet” și scanarea cu Microsoft Defender. |
| `src/MainForm.Feedback.cs` | Cum vorbește aplicația cu utilizatorul: bara de stare cu iconiță și culoare, operațiile din fundal (butoane și pagini care se rotesc), notificările, câmpurile semnalate cu roșu. |
| `src/Locations.cs` | Regiunile și orașele pentru filtrul de locație. |
| `src/Theme.cs` | Temele (inclusiv cea personalizată) și controalele desenate manual. |
| `src/AppIcon.cs` | Iconița aplicației, desenată în cod: varianta închisă la culoare (exe, installer, bara de activități) și sigla în culorile temei. `tools/make-icon.ps1` regenerează `assets/app.ico` și imaginea installerului. |
| `src/Controls.cs` | Controale noi: selectorul de mod și lista derulantă cu bife. |
| `src/LanguagePacks.cs`, `src/MainForm.Languages.cs` | Limbile pentru detectare: instalarea limbilor în Windows (dicționar + OCR) și rezervele descărcate la cerere (dicționare LibreOffice, Tesseract OCR), verificate după amprentă. |
| `src/HunspellLite.cs` | Cititor minimal de dicționare Hunspell (.aff + .dic): verificare și sugestii, folosit când Windows nu are dicționarul limbii. |
| `src/MetaTesseract.cs` | OCR-ul de rezervă cu Tesseract pentru detectarea datelor (paginile PDF randate de Windows, rândurile din ieșirea TSV). |
| `src/Ocr.cs` | Recunoașterea textului din PDF-urile scanate cu OCR-ul din Windows (în procese PowerShell paralele), refacerea paragrafelor și scrierea DOCX-ului. |
| `src/LandingPdf.cs` | PDF-ul de pe pagina unui articol: metadatele `citation_pdf_url`, linkurile de depozit (DSpace, OJS), API-ul DSpace 7 și pagina randată de browserul intern. |
| `src/Relevance.cs` | Relevanța și gruparea rezultatelor (aceeași ca `Relevance.kt` pe Android): potrivirea titlului și a autorului (prenume și inițiale), aceeași carte din mai multe surse pe un rând, recunoașterea previzualizărilor. |
| `src/BookSearch.cs` | Căutarea precisă de cărți în cele 9 surse (aceeași ca pe Android). |
| `src/Bibliography.cs` | Bibliografia unui autor: cărțile și articolele lui, grupate pe lucrări (ca `Bibliography.kt`). |
| `src/PageRenderer.cs` | Browserul intern ascuns (WebView2) pentru paginile de căutare ale magazinelor care nu se pot citi cu o cerere simplă. |
| `src/MainForm*.cs` | Interfața: `MainForm.cs` (cadrul și paginile de bază), `.Discover` (căutarea tematică și avansată de cărți), `.Stores` (Disponibilitate), `.Articles` (Articole), `.Bibliography` (Bibliografie), `.ThemeEditor` (tema personalizată, chei API). |
| `installer/setup.iss` | Scriptul Inno Setup. |
