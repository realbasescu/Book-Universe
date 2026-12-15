"""
Harta vectorială a aplicației, generată local din datele OpenStreetMap (fără cereri către serverele de plăci OSM).

  1. zones.py       locurile librăriilor și anticariatelor cunoscute de aplicație     → work/points.json
  2. localities.py  localitățile în care se află                                     → work/localities.json
  3. Planetiler cu bookmap.yml, toată România, zoom 0-14                              → work/bookmap-full.mbtiles
  4. aici: zoom 0-11 toată țara, 12-13 doar localitățile cu librării, 14 doar ~1 km în jurul fiecărei librării;
     cu stilul (style.py) și fonturile (work/dl/fonts), într-o arhivă pe care aplicațiile o descarcă
                                                                                     → work/harta-romania.zip

Rulare (din rădăcina proiectului):
  python -I tools/map/zones.py
  python -I tools/map/localities.py
  python -I tools/map/build.py [--rebuild]
Datele: work/romania-latest.osm.pbf (https://download.geofabrik.de/europe/romania-latest.osm.pbf)
        work/planetiler.jar        (https://github.com/onthegomap/planetiler/releases)
"""
import gzip
import json
import math
import os
import sqlite3
import time
import zipfile
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import localities  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
WORK = os.path.join(HERE, "work")
DETAIL = 12          # zoom 12-13: plăcile se păstrează doar în localitățile cu librării
LOCAL = 14           # zoom 14: doar în jurul librăriilor
MAXZOOM = 14
RADIUS_KM = 1.0
VERSION_FILE = "harta.json"


def java():
    home = os.environ.get("JAVA_HOME") or r"C:\Program Files\Android\Android Studio\jbr"
    return os.path.join(home, "bin", "java.exe" if os.name == "nt" else "java")


def planetiler(out):
    cmd = [java(), "-Xmx4g", "-jar", os.path.join(WORK, "planetiler.jar"), "generate-custom",
           "--schema=" + os.path.join(HERE, "bookmap.yml"),
           "--osm_path=" + os.path.join(WORK, "romania-latest.osm.pbf"),
           "--output=" + out, "--maxzoom=%d" % MAXZOOM, "--force",
           "--tmpdir=" + os.path.join(WORK, "tmp")]
    subprocess.run(cmd, cwd=HERE, check=True)


def tile_range(bbox, z):
    w, s, e, n = bbox
    def t(lat, lon):
        k = 2 ** z
        r = math.radians(lat)
        return (int((lon + 180.0) / 360.0 * k),
                int((1.0 - math.log(math.tan(r) + 1.0 / math.cos(r)) / math.pi) / 2.0 * k))
    x0, y0 = t(n, w)
    x1, y1 = t(s, e)
    return x0, x1, y0, y1


def tile_point(x, y, z):
    """Punctul (lat, lon) de la coordonatele de placă (fracționare) x, y."""
    n = 2 ** z
    lon = x / n * 360.0 - 180.0
    lat = math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * y / n))))
    return lat, lon


class Shapes:
    """Formele localităților, din work/localities.mbtiles (zoom 10, scris de localities.py)."""

    def __init__(self):
        db = sqlite3.connect(os.path.join(WORK, "localities.mbtiles"))
        self.tiles = {}
        Z = localities.Z
        for x, row, data in db.execute("SELECT tile_column, tile_row, tile_data FROM tiles WHERE zoom_level=?", (Z,)):
            if data[:2] == b"\x1f\x8b":
                data = gzip.decompress(data)
            by = {}
            for tags, rs, ext in localities.layer_features(data, "localities"):
                by.setdefault(str(tags.get("rid")), []).append((rs, ext))
            self.tiles[(x, (2 ** Z - 1) - row)] = by
        db.close()

    def contains(self, rid, lat, lon):
        fx, fy = localities.tile_xy(lat, lon, localities.Z)
        tx, ty = int(fx), int(fy)
        for rs, ext in self.tiles.get((tx, ty), {}).get(str(rid), []):
            if localities.inside((fx - tx) * ext, (fy - ty) * ext, rs):
                return True
        return False


def near_tiles(points, z, km):
    """Plăcile de la zoom z care au vreun punct la cel mult `km` de o librărie."""
    out = set()
    for lat, lon, _ in points:
        fx, fy = localities.tile_xy(lat, lon, z)
        tile_km = 40075.0 * math.cos(math.radians(lat)) / (2 ** z)
        r = km / tile_km                                  # raza, în plăci
        for x in range(int(fx - r) - 1, int(fx + r) + 2):
            for y in range(int(fy - r) - 1, int(fy + r) + 2):
                # cel mai apropiat punct al plăcii de librărie
                dx = max(x - fx, 0, fx - (x + 1))
                dy = max(y - fy, 0, fy - (y + 1))
                if math.hypot(dx, dy) <= r:
                    out.add((x, y))
    return out


def keep_sets():
    with open(os.path.join(WORK, "localities.json"), encoding="utf-8") as f:
        locs = json.load(f)
    with open(os.path.join(WORK, "points.json"), encoding="utf-8") as f:
        points = json.load(f)
    shapes = Shapes()
    keep = {z: set() for z in range(DETAIL, LOCAL)}
    for l in locs:
        for z in keep:
            x0, x1, y0, y1 = tile_range(l["bbox"], z)
            for x in range(x0, x1 + 1):
                for y in range(y0, y1 + 1):
                    # placa se păstrează dacă atinge localitatea (nu doar dreptunghiul ei): 9 puncte din placă
                    if not l["id"] or any(shapes.contains(l["id"], *tile_point(x + fx, y + fy, z))
                                          for fx in (0.02, 0.5, 0.98) for fy in (0.02, 0.5, 0.98)):
                        keep[z].add((x, y))
    for lat, lon, _ in points:                               # placa fiecărei librării, oricum
        for z in keep:
            x, y = localities.tile_xy(lat, lon, z)
            keep[z].add((int(x), int(y)))
    keep[LOCAL] = near_tiles(points, LOCAL, RADIUS_KM)
    return keep, locs, points


def main():
    full = os.path.join(WORK, "bookmap-full.mbtiles")
    if not os.path.exists(full) or "--rebuild" in sys.argv:
        planetiler(full)
    keep, locs, points = keep_sets()

    import style
    out = os.path.join(WORK, "harta-romania.zip")
    tmp = out + ".tmp"
    db = sqlite3.connect(full)
    counts, sizes = {}, {}
    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for zoom, x, row, data in db.execute("SELECT zoom_level, tile_column, tile_row, tile_data FROM tiles"):
            y = (2 ** zoom - 1) - row                       # MBTiles numără rândurile de jos (TMS)
            if zoom >= DETAIL and (x, y) not in keep[zoom]:
                continue
            if data[:2] == b"\x1f\x8b":
                data = gzip.decompress(data)
            z.writestr("tiles/%d/%d/%d.pbf" % (zoom, x, y), data)
            counts[zoom] = counts.get(zoom, 0) + 1
            sizes[zoom] = sizes.get(zoom, 0) + len(data)
        z.writestr("style.json", json.dumps(style.build(), ensure_ascii=False, separators=(",", ":")))
        fonts = os.path.join(WORK, "dl", "fonts")
        for root, _, files in os.walk(fonts):
            for fn in files:
                path = os.path.join(root, fn)
                z.write(path, "fonts/" + os.path.relpath(path, fonts).replace(os.sep, "/"))
        osm = os.path.realpath(os.path.join(WORK, "romania-latest.osm.pbf"))
        meta = {
            "version": time.strftime("%Y-%m-%d"),
            "data": time.strftime("%Y-%m-%d", time.gmtime(os.path.getmtime(osm))),
            "attribution": "© OpenStreetMap contributors (ODbL)",
            "bounds": style.BOUNDS, "zoom": {"country": [0, DETAIL - 1], "detail": [DETAIL, LOCAL - 1], "local": [LOCAL, LOCAL]},
            "localities": len(locs), "places": len(points), "tiles": sum(counts.values()),
        }
        z.writestr(VERSION_FILE, json.dumps(meta, ensure_ascii=False, indent=1))
    db.close()
    os.replace(tmp, out)

    sys.stdout.reconfigure(encoding="utf-8")
    for zoom in sorted(counts):
        print("  zoom %2d: %6d plăci  %6.1f MB" % (zoom, counts[zoom], sizes[zoom] / 1e6))
    print("%d localități, %d locuri; arhiva: %.1f MB (%s)" % (len(locs), len(points), os.path.getsize(out) / 1e6, out))
    return 0


if __name__ == "__main__":
    sys.exit(main())
