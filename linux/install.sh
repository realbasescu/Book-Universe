#!/bin/sh
# Instalează Book Downloader pentru utilizatorul curent (fără să atingă restul sistemului),
# plus programele de care are nevoie, din depozitul distribuției (cere parola o singură dată).
#
#   ./install.sh            instalează aplicația și programele necesare
#   ./install.sh --no-deps  doar aplicația (programele le instalezi tu)
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$DATA/book-downloader"
BIN="$HOME/.local/bin"

as_root() {
    if [ "$(id -u)" = 0 ]; then "$@"
    elif command -v sudo >/dev/null 2>&1; then sudo "$@"
    elif command -v pkexec >/dev/null 2>&1; then pkexec "$@"
    else echo "Nu am cum să instalez ca administrator (lipsesc sudo și pkexec)." >&2; return 1
    fi
}

# instalează lista întâi deodată, apoi (dacă un pachet lipsește din distribuție) pe rând
install_list() {
    mgr="$1"; shift
    [ $# -gt 0 ] || return 0
    case "$mgr" in
        apt) as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y "$@" && return 0 ;;
        dnf) as_root dnf install -y "$@" && return 0 ;;
        pacman) as_root pacman -S --needed --noconfirm "$@" && return 0 ;;
        zypper) as_root zypper --non-interactive install "$@" && return 0 ;;
    esac
    for p in "$@"; do
        case "$mgr" in
            apt) as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y "$p" ;;
            dnf) as_root dnf install -y "$p" ;;
            pacman) as_root pacman -S --needed --noconfirm "$p" ;;
            zypper) as_root zypper --non-interactive install "$p" ;;
        esac || echo "  (pachetul $p nu s-a putut instala; merg mai departe)"
    done
}

deps() {
    if command -v apt-get >/dev/null 2>&1; then
        as_root apt-get update || true
        NEED="mono-runtime libmono-system-windows-forms4.0-cil libmono-system-net-http4.0-cil libmono-system-web-extensions4.0-cil libmono-system-io-compression4.0-cil libmono-system-xml-linq4.0-cil libmono-system-drawing4.0-cil libgdiplus ca-certificates-mono fontconfig xdg-utils"
        WANT="tesseract-ocr tesseract-ocr-ron tesseract-ocr-eng poppler-utils hunspell-ro djvulibre-bin fonts-dejavu-core zenity"
        install_list apt $NEED
        install_list apt $WANT
    elif command -v dnf >/dev/null 2>&1; then
        install_list dnf mono-core mono-winforms mono-web libgdiplus fontconfig xdg-utils
        install_list dnf tesseract tesseract-langpack-ron tesseract-langpack-eng poppler-utils hunspell-ro djvulibre dejavu-serif-fonts dejavu-sans-mono-fonts zenity
    elif command -v pacman >/dev/null 2>&1; then
        install_list pacman mono libgdiplus fontconfig xdg-utils
        install_list pacman tesseract tesseract-data-ron tesseract-data-eng poppler djvulibre ttf-dejavu zenity
    elif command -v zypper >/dev/null 2>&1; then
        install_list zypper mono-core mono-winforms mono-web libgdiplus0 fontconfig xdg-utils
        install_list zypper tesseract-ocr tesseract-ocr-traineddata-romanian tesseract-ocr-traineddata-english poppler-tools myspell-ro_RO djvulibre dejavu-fonts zenity
    else
        echo "Nu recunosc managerul de pachete. Instalează singur: mono (cu Windows Forms), libgdiplus, tesseract, poppler-utils."
    fi
}

case "${1:-}" in --no-deps) ;; *)
    echo "== Instalez programele necesare (Mono, Tesseract, Poppler...)"
    deps
esac

if ! command -v mono >/dev/null 2>&1; then
    echo "Atenție: Mono nu e instalat, aplicația nu va porni până nu-l instalezi." >&2
fi

echo "== Copiez aplicația în $DEST"
mkdir -p "$DEST" "$BIN" "$DATA/applications" "$DATA/fonts"
for f in BookDownloader.exe BookDownloader.exe.config BookDownloaderIcons.ttf book-downloader LICENSE.txt THIRD-PARTY-NOTICES.txt MaterialIcons-LICENSE.txt CITESTE-MA.txt uninstall.sh install.sh book-downloader.desktop; do
    if [ "$HERE/$f" != "$DEST/$f" ]; then cp "$HERE/$f" "$DEST/$f"; fi
done
if [ "$HERE" != "$DEST" ]; then rm -rf "$DEST/icons"; cp -r "$HERE/icons" "$DEST/icons"; fi
chmod 755 "$DEST/book-downloader" "$DEST/uninstall.sh" "$DEST/install.sh"
ln -sf "$DEST/book-downloader" "$BIN/book-downloader"

cp "$DEST/BookDownloaderIcons.ttf" "$DATA/fonts/BookDownloaderIcons.ttf"
command -v fc-cache >/dev/null 2>&1 && fc-cache -f "$DATA/fonts" >/dev/null 2>&1 || true

for s in 48 64 128 256; do
    mkdir -p "$DATA/icons/hicolor/${s}x${s}/apps"
    cp "$DEST/icons/book-downloader-$s.png" "$DATA/icons/hicolor/${s}x${s}/apps/book-downloader.png"
done
sed "s|^Exec=.*|Exec=\"$DEST/book-downloader\"|" "$DEST/book-downloader.desktop" > "$DATA/applications/book-downloader.desktop"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATA/applications" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$DATA/icons/hicolor" >/dev/null 2>&1 || true

echo
echo "Gata. Book Downloader e în meniul de aplicații (Birou / Office)."
echo "Din terminal pornește cu:  book-downloader   (sau $DEST/book-downloader)"
echo "Dezinstalare:  $DEST/uninstall.sh"
