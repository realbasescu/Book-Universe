"""
O imagine SVG de probă din work/bookmap-full.mbtiles (făcut de build.py), fără MapLibre: câteva plăci în jurul unui punct, cu librăriile.
Doar pentru verificat datele; aplicația va desena harta cu MapLibre.

Rulare:  python -I tools/map/preview.py LAT LON [ZOOM] [PLĂCI]   →  tools/map/work/preview.svg
"""
import gzip
import html
import json
import os
import sqlite3
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import localities as L  # noqa: E402

WORK = os.path.join(os.path.dirname(os.path.abspath(__file__)), "work")
FILL = {"country": "#a9d3f0", "land": "#f4f1ea", "water": "#a9d3f0", "squares": "#e7e2da"}
LANDUSE = {"forest": "#cfe5c0", "wood": "#cfe5c0", "park": "#c8e6b5", "garden": "#c8e6b5", "cemetery": "#d5ddcf"}
ROAD = {"motorway": ("#e8925a", 5), "trunk": ("#f0b070", 4.5), "primary": ("#f6cf7a", 4), "secondary": ("#fbe3a0", 3.5),
        "tertiary": ("#ffffff", 3), "residential": ("#ffffff", 2), "unclassified": ("#ffffff", 2),
        "living_street": ("#ffffff", 2), "pedestrian": ("#eeeae4", 2)}


def main():
    lat, lon = float(sys.argv[1]), float(sys.argv[2])
    z = int(sys.argv[3]) if len(sys.argv) > 3 else 13
    n = int(sys.argv[4]) if len(sys.argv) > 4 else 3
    cx, cy = L.tile_xy(lat, lon, z)
    x0, y0 = int(cx) - n // 2, int(cy) - n // 2
    S = 256
    db = sqlite3.connect(os.path.join(WORK, "bookmap-full.mbtiles"))
    order = ["country", "land", "landuse", "water", "waterway", "squares", "railway", "roads", "places"]
    parts = {k: [] for k in order}
    labels = []

    for ty in range(y0, y0 + n):
        for tx in range(x0, x0 + n):
            row = db.execute("SELECT tile_data FROM tiles WHERE zoom_level=? AND tile_column=? AND tile_row=?",
                             (z, tx, (2 ** z - 1) - ty)).fetchone()
            if not row:
                continue
            data = row[0]
            if data[:2] == b"\x1f\x8b":
                data = gzip.decompress(data)
            ox, oy = (tx - x0) * S, (ty - y0) * S
            for layer in order:
                for tags, rs, ext in L.layer_features(data, layer):
                    k = S / ext
                    d = " ".join("M" + " L".join("%.1f,%.1f" % (ox + px * k, oy + py * k) for px, py in r) for r in rs)
                    kind = tags.get("kind", "")
                    if layer in ("country", "land", "water", "squares"):
                        parts[layer].append('<path d="%sZ" fill="%s"/>' % (d.replace(" M", "Z M"), FILL[layer]))
                    elif layer == "landuse":
                        parts[layer].append('<path d="%sZ" fill="%s"/>' % (d.replace(" M", "Z M"), LANDUSE.get(kind, "#e0e0d0")))
                    elif layer == "waterway":
                        parts[layer].append('<path d="%s" fill="none" stroke="#a9d3f0" stroke-width="2"/>' % d)
                    elif layer == "railway":
                        parts[layer].append('<path d="%s" fill="none" stroke="#999" stroke-width="1" stroke-dasharray="3,2"/>' % d)
                    elif layer == "roads":
                        c, w = ROAD.get(kind, ("#fff", 2))
                        parts[layer].append('<path d="%s" fill="none" stroke="#c9c1b6" stroke-width="%.1f" stroke-linecap="round"/>'
                                            '<path d="%s" fill="none" stroke="%s" stroke-width="%.1f" stroke-linecap="round"/>' % (d, w + 1.2, d, c, w))
                        if tags.get("name") and rs and len(rs[0]) > 1 and kind in ("primary", "secondary", "tertiary"):
                            px, py = rs[0][len(rs[0]) // 2]
                            labels.append((ox + px * k, oy + py * k, tags["name"], 7, "#555"))
                    elif layer == "places" and tags.get("name"):
                        px, py = rs[0][0]
                        labels.append((ox + px * k, oy + py * k, tags["name"], 11, "#333"))

    with open(os.path.join(WORK, "points.json"), encoding="utf-8") as f:
        pts = json.load(f)
    dots = []
    for plat, plon, _ in pts:
        px, py = L.tile_xy(plat, plon, z)
        X, Y = (px - x0) * S, (py - y0) * S
        if 0 <= X <= n * S and 0 <= Y <= n * S:
            dots.append('<circle cx="%.1f" cy="%.1f" r="4" fill="#b03a2e" stroke="#fff" stroke-width="1.5"/>' % (X, Y))

    W = n * S
    svg = ['<svg xmlns="http://www.w3.org/2000/svg" width="%d" height="%d" viewBox="0 0 %d %d">' % (W, W, W, W),
           '<rect width="100%" height="100%" fill="#dddddd"/>',
           '<clipPath id="c"><rect width="%d" height="%d"/></clipPath><g clip-path="url(#c)">' % (W, W)]
    for k in order:
        svg += parts[k]
    svg += dots
    for x, y, t, size, col in labels:
        svg.append('<text x="%.0f" y="%.0f" font-family="Segoe UI,Arial" font-size="%d" fill="%s" text-anchor="middle" '
                   'stroke="#fff" stroke-width="2.5" paint-order="stroke">%s</text>' % (x, y, size, col, html.escape(t)))
    svg.append("</g></svg>")
    out = os.path.join(WORK, "preview.svg")
    with open(out, "w", encoding="utf-8") as f:
        f.write("\n".join(svg))
    print(out)


if __name__ == "__main__":
    main()
