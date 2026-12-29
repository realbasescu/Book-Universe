#!/bin/sh
# Construiește Book Downloader pentru Linux: dist/linux/app, pachetul .deb și arhiva .tar.gz.
# Folosire:  sh linux/build.sh
# Necesită: mcs (pachetul mono-mcs sau mono-complete); pentru .deb: dpkg-deb; pentru fontul de
# iconițe, dacă linux/BookDownloaderIcons.ttf lipsește: python3 + fonttools + curl.
set -eu
ROOT=$(cd "$(dirname "$0")/.." && pwd)
L="$ROOT/linux"
VER=$(sed -n 's/^\[assembly: AssemblyVersion("\([0-9]*\.[0-9]*\.[0-9]*\)\.[0-9]*")\].*/\1/p' "$ROOT/src/Linux/SelfTest.cs" | head -n 1)
[ -n "$VER" ] || { echo "Nu găsesc versiunea în src/Linux/SelfTest.cs" >&2; exit 1; }
echo "Versiune Linux: $VER"
OUT="$ROOT/dist/linux"
APP="$OUT/app"
rm -rf "$OUT"
mkdir -p "$APP"

# 1. compilarea (aceleași surse ca pe Windows + src/Linux, cu simbolul LINUX; fără WebView2)
CSC=${CSC:-mcs}
set --
for f in "$ROOT"/src/*.cs "$ROOT"/src/Linux/*.cs; do set -- "$@" "$f"; done
for a in map.html leaflet.js leaflet.css maplibre-gl.js maplibre-gl.css leaflet-maplibre-gl.js bookshops-osm.json; do
    set -- "$@" "-resource:$ROOT/assets/map/$a,$a"
done
"$CSC" -target:winexe -optimize+ -codepage:65001 -define:LINUX -warn:1 -out:"$APP/BookDownloader.exe" \
    -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll \
    -r:System.Net.Http.dll -r:System.Web.Extensions.dll -r:System.IO.Compression.dll \
    -r:System.Xml.dll -r:System.Xml.Linq.dll -r:System.Numerics.dll "$@"
echo "EXE: $APP/BookDownloader.exe"

# 2. fontul de iconițe (Material Icons la codurile Segoe MDL2)
FONT="$L/BookDownloaderIcons.ttf"
if [ ! -f "$FONT" ]; then
    MAT="$OUT/material"
    mkdir -p "$MAT"
    BASE="https://raw.githubusercontent.com/google/material-design-icons/${MATERIAL_REF:-10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7}/font"
    curl -fsSL -o "$MAT/MaterialIcons-Regular.ttf" "$BASE/MaterialIcons-Regular.ttf"
    curl -fsSL -o "$MAT/MaterialIcons-Regular.codepoints" "$BASE/MaterialIcons-Regular.codepoints"
    FONT="$OUT/BookDownloaderIcons.ttf"
    python3 "$L/make-icon-font.py" "$MAT/MaterialIcons-Regular.ttf" "$MAT/MaterialIcons-Regular.codepoints" "$FONT"
    rm -rf "$MAT"
fi

# 3. fișierele aplicației
cp "$ROOT/assets/app.config" "$APP/BookDownloader.exe.config"
cp "$ROOT/LICENSE.txt" "$L/CITESTE-MA.txt" "$L/MaterialIcons-LICENSE.txt" "$APP/"
cat "$ROOT/THIRD-PARTY-NOTICES.txt" "$L/THIRD-PARTY-NOTICES-Linux.txt" > "$APP/THIRD-PARTY-NOTICES.txt"
cp "$FONT" "$APP/BookDownloaderIcons.ttf"
cp "$L/book-downloader" "$L/install.sh" "$L/uninstall.sh" "$APP/"
chmod 755 "$APP/book-downloader" "$APP/install.sh" "$APP/uninstall.sh"
cp "$L/book-downloader.desktop" "$APP/"
mkdir -p "$APP/icons"
for s in 48 64 128 256; do cp "$L/book-downloader-$s.png" "$APP/icons/"; done
chmod 644 "$APP/BookDownloader.exe"

# 4. arhiva .tar.gz (pentru orice distribuție: ./install.sh)
TAR="BookDownloader-Linux-$VER.tar.gz"
STAGE="$OUT/tar/book-downloader-$VER"
mkdir -p "$STAGE"
cp -a "$APP/." "$STAGE/"
tar -C "$OUT/tar" --owner=0 --group=0 -czf "$OUT/$TAR" "book-downloader-$VER"
rm -rf "$OUT/tar"
echo "TAR: $OUT/$TAR"

# 5. pachetul .deb (Ubuntu, Debian, Linux Mint, Pop!_OS, elementary, Zorin...)
if command -v dpkg-deb >/dev/null 2>&1; then
    D="$OUT/deb"
    mkdir -p "$D/DEBIAN" "$D/usr/lib/book-downloader" "$D/usr/bin" "$D/usr/share/applications" \
        "$D/usr/share/fonts/truetype/book-downloader" "$D/usr/share/doc/book-downloader"
    cp -a "$APP/." "$D/usr/lib/book-downloader/"
    rm -rf "$D/usr/lib/book-downloader/icons" "$D/usr/lib/book-downloader/install.sh" "$D/usr/lib/book-downloader/uninstall.sh" \
        "$D/usr/lib/book-downloader/book-downloader.desktop"
    ln -s ../lib/book-downloader/book-downloader "$D/usr/bin/book-downloader"
    cp "$L/book-downloader.desktop" "$D/usr/share/applications/"
    for s in 48 64 128 256; do
        mkdir -p "$D/usr/share/icons/hicolor/${s}x${s}/apps"
        cp "$L/book-downloader-$s.png" "$D/usr/share/icons/hicolor/${s}x${s}/apps/book-downloader.png"
    done
    cp "$FONT" "$D/usr/share/fonts/truetype/book-downloader/BookDownloaderIcons.ttf"
    cat "$ROOT/LICENSE.txt" "$APP/THIRD-PARTY-NOTICES.txt" "$L/MaterialIcons-LICENSE.txt" > "$D/usr/share/doc/book-downloader/copyright"
    find "$D" -type d -exec chmod 755 {} +
    find "$D/usr" -type f -exec chmod 644 {} +
    chmod 755 "$D/usr/lib/book-downloader/book-downloader"
    SIZE=$(du -sk "$D/usr" | cut -f1)
    sed -e "s/@VERSION@/$VER/" -e "s/@SIZE@/$SIZE/" "$L/deb-control" > "$D/DEBIAN/control"
    DEB="book-downloader_${VER}_all.deb"
    dpkg-deb --root-owner-group -Zxz --build "$D" "$OUT/$DEB"
    rm -rf "$D"
    echo "DEB: $OUT/$DEB"
fi
(cd "$OUT" && sha256sum *.tar.gz *.deb 2>/dev/null > SHA256SUMS.txt || true)
cat "$OUT/SHA256SUMS.txt"
