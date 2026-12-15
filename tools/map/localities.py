"""
Localitățile (unitățile administrative: municipii, orașe, comune; Bucureștiul întreg) în care se află librăriile
și anticariatele din work/points.json, cu dreptunghiul care le cuprinde. În ele harta vectorială are detaliu de stradă.

Totul local, fără servere: Planetiler scoate limitele din work/romania-latest.osm.pbf (schema localities.yml)
în work/localities.mbtiles, la zoom 10; aici le citim și vedem ce limită conține fiecare punct.

Rulare:  python -I tools/map/localities.py   →  tools/map/work/localities.json
"""
import gzip
import json
import math
import os
import sqlite3
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
WORK = os.path.join(HERE, "work")
Z = 10
MARGIN = 0.004          # ~300-400 m în jurul limitei localității


def java():
    home = os.environ.get("JAVA_HOME") or r"C:\Program Files\Android\Android Studio\jbr"
    return os.path.join(home, "bin", "java.exe" if os.name == "nt" else "java")


def build_mbtiles(out):
    cmd = [java(), "-Xmx3g", "-jar", os.path.join(WORK, "planetiler.jar"), "generate-custom",
           "--schema=" + os.path.join(HERE, "localities.yml"),
           "--osm_path=" + os.path.join(WORK, "romania-latest.osm.pbf"),
           "--output=" + out, "--minzoom=%d" % Z, "--maxzoom=%d" % Z, "--force",
           "--tmpdir=" + os.path.join(WORK, "tmp")]
    subprocess.run(cmd, cwd=HERE, check=True)


# ------------------------------------------------------------------ citirea plăcilor vectoriale (Mapbox Vector Tile)

def varint(b, i):
    r = s = 0
    while True:
        c = b[i]
        i += 1
        r |= (c & 0x7F) << s
        if c < 0x80:
            return r, i
        s += 7


def fields(b):
    """(număr câmp, tip, valoare) pentru un mesaj protobuf; valoarea e int sau bytes."""
    i, n = 0, len(b)
    while i < n:
        key, i = varint(b, i)
        f, t = key >> 3, key & 7
        if t == 0:
            v, i = varint(b, i)
        elif t == 2:
            ln, i = varint(b, i)
            v, i = b[i:i + ln], i + ln
        elif t == 5:
            v, i = b[i:i + 4], i + 4
        elif t == 1:
            v, i = b[i:i + 8], i + 8
        else:
            raise ValueError("tip protobuf necunoscut %d" % t)
        yield f, t, v


def packed(b):
    out, i = [], 0
    while i < len(b):
        v, i = varint(b, i)
        out.append(v)
    return out


def zz(v):
    return (v >> 1) ^ -(v & 1)


def value_of(b):
    for f, t, v in fields(b):
        if f == 1:
            return v.decode("utf-8")
        if f in (4, 5):
            return v
        if f == 6:
            return zz(v)
    return None


def rings(geom):
    out, cur, x, y, i = [], None, 0, 0, 0
    while i < len(geom):
        cmd, cnt = geom[i] & 7, geom[i] >> 3
        i += 1
        if cmd == 7:
            if cur:
                out.append(cur)
            cur = None
            continue
        for _ in range(cnt):
            x += zz(geom[i])
            y += zz(geom[i + 1])
            i += 2
            if cmd == 1:
                if cur:
                    out.append(cur)
                cur = [(x, y)]
            else:
                cur.append((x, y))
    if cur:
        out.append(cur)
    return out


def layer_features(tile, name):
    for f, _, v in fields(tile):
        if f != 3:
            continue
        lname, keys, vals, feats, extent = None, [], [], [], 4096
        for lf, _, lv in fields(v):
            if lf == 1:
                lname = lv.decode("utf-8")
            elif lf == 2:
                feats.append(lv)
            elif lf == 3:
                keys.append(lv.decode("utf-8"))
            elif lf == 4:
                vals.append(value_of(lv))
            elif lf == 5:
                extent = lv
        if lname != name:
            continue
        for fb in feats:
            tags, geom = {}, []
            for ff, _, fv in fields(fb):
                if ff == 2:
                    t = packed(fv)
                    for k in range(0, len(t), 2):
                        tags[keys[t[k]]] = vals[t[k + 1]]
                elif ff == 4:
                    geom = packed(fv)
            yield tags, rings(geom), extent


# ------------------------------------------------------------------ geometrie

def tile_xy(lat, lon, z):
    n = 2 ** z
    x = (lon + 180.0) / 360.0 * n
    r = math.radians(lat)
    y = (1.0 - math.log(math.tan(r) + 1.0 / math.cos(r)) / math.pi) / 2.0 * n
    return x, y


def lonlat(tx, ty, px, py, extent, z):
    n = 2 ** z
    x = tx + px / extent
    y = ty + py / extent
    lon = x / n * 360.0 - 180.0
    lat = math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * y / n))))
    return lon, lat


def inside(px, py, rs):
    c = False
    for r in rs:
        j = len(r) - 1
        for i in range(len(r)):
            xi, yi = r[i]
            xj, yj = r[j]
            if (yi > py) != (yj > py) and px < (xj - xi) * (py - yi) / (yj - yi) + xi:
                c = not c
            j = i
    return c


def main():
    mb = os.path.join(WORK, "localities.mbtiles")
    if not os.path.exists(mb) or "--rebuild" in sys.argv:
        build_mbtiles(mb)
    with open(os.path.join(WORK, "points.json"), encoding="utf-8") as f:
        points = json.load(f)

    db = sqlite3.connect(mb)
    tiles = {}
    for x, row, data in db.execute("SELECT tile_column, tile_row, tile_data FROM tiles WHERE zoom_level=?", (Z,)):
        y = (2 ** Z - 1) - row                          # MBTiles numără rândurile de jos (TMS)
        if data[:2] == b"\x1f\x8b":
            data = gzip.decompress(data)
        tiles[(x, y)] = list(layer_features(data, "localities"))

    # dreptunghiul fiecărei limite, din toate plăcile în care apare
    boxes, names, levels = {}, {}, {}
    for (tx, ty), feats in tiles.items():
        for tags, rs, ext in feats:
            rid = str(tags.get("rid"))
            names[rid], levels[rid] = tags.get("name", ""), str(tags.get("level", ""))
            for r in rs:
                for px, py in r:
                    # punctele din marginea de siguranță a plăcii nu contează: doar cele din placă
                    if -64 <= px <= ext + 64 and -64 <= py <= ext + 64:
                        lon, lat = lonlat(tx, ty, px, py, ext, Z)
                        b = boxes.setdefault(rid, [lon, lat, lon, lat])
                        b[0], b[1], b[2], b[3] = min(b[0], lon), min(b[1], lat), max(b[2], lon), max(b[3], lat)

    chosen, missing = {}, []
    for lat, lon, src in points:
        fx, fy = tile_xy(lat, lon, Z)
        tx, ty = int(fx), int(fy)
        hits = []
        for tags, rs, ext in tiles.get((tx, ty), []):
            if inside((fx - tx) * ext, (fy - ty) * ext, rs):
                hits.append((str(tags.get("level")), str(tags.get("rid")), tags.get("name", "")))
        lvl8 = [h[1] for h in hits if h[0] == "8"]
        buc = [h[1] for h in hits if h[0] == "4" and "Bucure" in h[2]]
        pick = (lvl8 or buc or [None])[0]
        if pick is None:
            missing.append((lat, lon, src))
        else:
            chosen[pick] = chosen.get(pick, 0) + 1

    out = []
    for rid, n in sorted(chosen.items(), key=lambda kv: -kv[1]):
        b = boxes[rid]
        out.append({"id": rid, "name": names[rid], "places": n,
                    "bbox": [round(b[0] - MARGIN, 5), round(b[1] - MARGIN, 5), round(b[2] + MARGIN, 5), round(b[3] + MARGIN, 5)]})
    for lat, lon, src in missing:                     # fără limită găsită: un dreptunghi mic în jurul punctului
        out.append({"id": "", "name": "(fără limită, %s %.4f %.4f)" % (src, lat, lon), "places": 1,
                    "bbox": [round(lon - 0.02, 5), round(lat - 0.015, 5), round(lon + 0.02, 5), round(lat + 0.015, 5)]})

    with open(os.path.join(WORK, "localities.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
    sys.stdout.reconfigure(encoding="utf-8")
    print("%d localități pentru %d locuri; %d locuri fără limită" % (len(out), len(points), len(missing)))
    for l in out[:12]:
        print("  %-30s %3d" % (l["name"], l["places"]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
