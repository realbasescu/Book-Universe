#!/usr/bin/env python3
"""Fontul de iconițe pentru Linux: „Book Downloader Icons”.

Aplicația desenează iconițele cu codurile fontului Segoe MDL2 Assets (Windows). Pe Linux, acest
script ia aceleași iconițe din Material Icons (Google, licența Apache 2.0) și le pune la codurile
MDL2, ca restul codului să rămână același.

Folosire:  python3 make-icon-font.py MaterialIcons-Regular.ttf MaterialIcons-Regular.codepoints OUT.ttf
(necesită fontTools:  pip install fonttools)
"""
import sys
from fontTools.ttLib import TTFont
from fontTools import subset

# cod MDL2 -> numele iconiței Material
MAP = {
    0xE721: "search", 0xE896: "download", 0xE8F1: "local_library", 0xE8A5: "article", 0xE774: "public",
    0xE713: "settings", 0xE71B: "link", 0xE8A7: "open_in_new", 0xE838: "folder_open", 0xE711: "close",
    0xE72C: "refresh", 0xE946: "info", 0xE8C8: "content_copy", 0xE9D9: "monitor_heart", 0xE74D: "delete",
    0xE8E5: "file_open", 0xE736: "menu_book", 0xE73E: "check", 0xE7BA: "warning", 0xE790: "palette",
    0xE719: "shopping_bag", 0xE7BF: "shopping_cart", 0xE81C: "history", 0xEC4A: "speed", 0xE8AB: "swap_horiz",
    0xE890: "visibility", 0xED1A: "visibility_off", 0xE74E: "save", 0xE707: "place", 0xE70D: "expand_more",
    0xE7BC: "list_alt", 0xE8B7: "folder", 0xEA39: "error",
    # din pagina hărții
    0xE70F: "edit", 0xE710: "add", 0xE738: "remove", 0xE715: "mail", 0xE717: "phone", 0xE80F: "home",
    0xE823: "schedule", 0xE8BD: "chat", 0xE8F0: "directions",
    # trimiterea pe telefon
    0xE702: "bluetooth", 0xE8EA: "smartphone",
}

FAMILY = "Book Downloader Icons"


def main(ttf, codepoints, out):
    names = {}
    with open(codepoints, encoding="utf-8") as f:
        for line in f:
            parts = line.split()
            if len(parts) == 2:
                names.setdefault(parts[0], int(parts[1], 16))
    missing = [n for n in MAP.values() if n not in names]
    if missing:
        sys.exit("lipsesc din Material Icons: " + ", ".join(missing))

    font = TTFont(ttf)
    cmap = font.getBestCmap()
    target = {}
    for mdl2, name in MAP.items():
        glyph = cmap.get(names[name])
        if glyph is None:
            sys.exit("glif lipsă pentru " + name)
        target[mdl2] = glyph

    # păstrăm doar glifele folosite (fără ligaturi)
    opts = subset.Options()
    opts.layout_features = []
    opts.name_IDs = ["*"]
    opts.notdef_outline = True
    opts.glyph_names = True
    sub = subset.Subsetter(opts)
    sub.populate(glyphs=sorted(set(target.values())))
    sub.subset(font)

    for table in font["cmap"].tables:
        if table.isUnicode():
            table.cmap = dict(target)
    font["cmap"].tables = [t for t in font["cmap"].tables if t.isUnicode()]
    for tag in ("GSUB", "GPOS", "GDEF"):
        if tag in font:
            del font[tag]

    name = font["name"]
    for rec in list(name.names):
        if rec.nameID in (1, 3, 4, 6, 16, 17, 21, 22):
            name.removeNames(nameID=rec.nameID)
    for nid, val in ((1, FAMILY), (2, "Regular"), (3, FAMILY + " 1.0"), (4, FAMILY), (6, "BookDownloaderIcons-Regular"),
                     (5, "Version 1.0; Material Icons by Google (Apache License 2.0)")):
        name.setName(val, nid, 3, 1, 0x409)
        name.setName(val, nid, 1, 0, 0)
    if "OS/2" in font:
        os2 = font["OS/2"]
        os2.usFirstCharIndex = min(target)
        os2.usLastCharIndex = max(target)
    font.save(out)
    print("%s: %d iconițe" % (out, len(target)))


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
