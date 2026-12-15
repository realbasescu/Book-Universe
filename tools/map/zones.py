"""
Locurile librăriilor și anticariatelor pe care le cunoaște aplicația, ca puncte (lat, lon), pentru harta vectorială:
în jurul lor plăcile se păstrează cu detaliu de stradă.

Surse (aceleași pe care le pune aplicația pe hartă):
  - assets/map/bookshops-osm.json      instantaneul OpenStreetMap livrat cu aplicația
  - src/Bookshops.cs, GeoSeed          adresele verificate pe site-urile magazinelor, deja geocodate
  - %APPDATA%/BookDownloader/geocode-cache.txt   adresele geocodate de aplicație pe acest PC (dacă există)
  - %APPDATA%/BookDownloader/bookshops-user.txt  locurile adăugate de utilizator (dacă există)

Rulare:  python -I tools/map/zones.py   →  tools/map/work/points.json
"""
import json
import math
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
WORK = os.path.join(os.path.dirname(os.path.abspath(__file__)), "work")


def osm_snapshot():
    with open(os.path.join(ROOT, "assets", "map", "bookshops-osm.json"), encoding="utf-8") as f:
        d = json.load(f)
    for e in d.get("elements", []):
        lat, lon = e.get("lat"), e.get("lon")
        if lat is None and "center" in e:
            lat, lon = e["center"].get("lat"), e["center"].get("lon")
        if lat is not None and lon is not None:
            yield float(lat), float(lon), "osm"


def geo_lines(lines, source):
    for l in lines:
        p = l.strip().split("|")
        if len(p) < 3:
            continue
        try:
            yield float(p[1]), float(p[2]), source
        except ValueError:
            pass


def geo_seed():
    with open(os.path.join(ROOT, "src", "Bookshops.cs"), encoding="utf-8") as f:
        src = f.read()
    m = re.search(r"string\[\]\s+GeoSeed\s*=\s*\{(.*?)\};", src, re.S)
    if m:
        yield from geo_lines(re.findall(r'"([^"]*\|[^"]*)"', m.group(1)), "site")


def app_data(name):
    base = os.environ.get("BOOKDOWNLOADER_DATA") or os.path.join(os.environ.get("APPDATA", ""), "BookDownloader")
    path = os.path.join(base, name)
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8-sig") as f:
        return [l for l in f if l.strip() and not l.startswith("#")]


def user_places():
    # Tip | Nume | lat | lon | ...
    for l in app_data("bookshops-user.txt"):
        p = [x.strip() for x in l.split("|")]
        if len(p) >= 4:
            try:
                yield float(p[2]), float(p[3]), "user"
            except ValueError:
                pass


def points():
    seen = set()
    for lat, lon, src in list(osm_snapshot()) + list(geo_seed()) + list(geo_lines(app_data("geocode-cache.txt"), "geocode")) + list(user_places()):
        if not (40 < lat < 50 and 18 < lon < 32):      # în afara României și a vecinilor: o greșeală de geocodare
            continue
        key = (round(lat, 5), round(lon, 5))
        if key not in seen:
            seen.add(key)
            yield lat, lon, src


def tile_of(lat, lon, z):
    n = 2 ** z
    x = int((lon + 180.0) / 360.0 * n)
    r = math.radians(lat)
    y = int((1.0 - math.log(math.tan(r) + 1.0 / math.cos(r)) / math.pi) / 2.0 * n)
    return x, y


def tiles_around(pts, z, km):
    """Plăcile de la zoom z aflate la cel mult `km` de vreun punct (aproximat cu un pătrat de plăci)."""
    out = set()
    for lat, lon, _ in pts:
        tile_km = 40075.0 * math.cos(math.radians(lat)) / (2 ** z)
        r = max(0, math.ceil(km / tile_km))
        x, y = tile_of(lat, lon, z)
        for dx in range(-r, r + 1):
            for dy in range(-r, r + 1):
                out.add((x + dx, y + dy))
    return out


if __name__ == "__main__":
    pts = list(points())
    os.makedirs(WORK, exist_ok=True)
    with open(os.path.join(WORK, "points.json"), "w", encoding="utf-8") as f:
        json.dump([[round(a, 6), round(b, 6), s] for a, b, s in pts], f)
    by = {}
    for _, _, s in pts:
        by[s] = by.get(s, 0) + 1
    print(len(pts), "locuri:", ", ".join("%s %d" % kv for kv in sorted(by.items())))
    sys.exit(0)
