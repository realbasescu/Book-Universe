#!/bin/sh
# Dezinstalează Book Downloader instalat cu install.sh. Cărțile descărcate și setările rămân.
set -u
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
rm -rf "$DATA/book-downloader"
rm -f "$HOME/.local/bin/book-downloader" "$DATA/applications/book-downloader.desktop" "$DATA/fonts/BookDownloaderIcons.ttf"
for s in 48 64 128 256; do rm -f "$DATA/icons/hicolor/${s}x${s}/apps/book-downloader.png"; done
command -v fc-cache >/dev/null 2>&1 && fc-cache -f "$DATA/fonts" >/dev/null 2>&1
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$DATA/applications" >/dev/null 2>&1
echo "Book Downloader a fost dezinstalat. Cărțile descărcate și setările (~/.config/BookDownloader) au rămas."
echo "Programele instalate odată cu el (Mono, Tesseract...) au rămas; le poți scoate cu managerul de pachete."
