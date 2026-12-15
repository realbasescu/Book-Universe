"""
Străzile din jurul anticariatelor și librăriilor, pentru harta offline (Windows și Android).

Citește magazinele din assets/map/bookshops-osm.json, cere de la Overpass (date OpenStreetMap, ODbL) drumurile,
căile ferate, râurile, lacurile și parcurile pe ~650 m în jurul fiecăruia (6 cereri, la rând, cu pauze), apoi scrie:
  assets/map/streets.json.gz                     (Windows: resursă în exe)
  android/app/src/main/assets/map/streets.json   (Android: comprimat oricum în APK)
Folosire: python -I android/tools/build-streets.py [folder de lucru]   (răspunsurile Overpass se păstrează acolo)
"""
import json, sys, time, urllib.request, urllib.parse, os, glob, gzip, math, pathlib, tempfile
root = pathlib.Path(__file__).resolve().parents[2]
src = str(root / "assets/map/bookshops-osm.json")
outdir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(tempfile.gettempdir(), "bd-streets")
os.makedirs(outdir, exist_ok=True)

# ------------------------------------------------------------------ 1. Overpass
d = json.load(open(src, encoding='utf-8'))
els = d['elements']
ids = {'n': [], 'w': [], 'r': []}
for e in els: ids[e['type'][0]].append(e['id'])
print({k: len(v) for k, v in ids.items()})
UA = 'BookDownloader (map data build; +https://github.com/realbasescu/Book-Universe)'
HW = 'motorway|trunk|primary|secondary|tertiary|unclassified|residential|living_street|pedestrian|motorway_link|trunk_link|primary_link|secondary_link|tertiary_link'
allids = [('node', i) for i in ids['n']] + [('way', i) for i in ids['w']] + [('rel', i) for i in ids['r']]
B = 120
for bi in range(0, len(allids), B):
    fn = os.path.join(outdir, 'part%03d.json' % (bi // B))
    if os.path.exists(fn): continue
    chunk = allids[bi:bi + B]
    sel = ''.join('%s(id:%s);' % (t, ','.join(str(i) for t2, i in chunk if t2 == t)) for t in ('node', 'way', 'rel') if any(t2 == t for t2, _ in chunk))
    q = '[out:json][timeout:240];(%s)->.s;(way(around.s:650)["highway"~"^(%s)$"];way(around.s:650)["waterway"~"^(river|canal)$"];way(around.s:650)["railway"="rail"];way(around.s:650)["leisure"="park"];way(around.s:650)["natural"="water"];);out tags geom;' % (sel, HW)
    for attempt in range(4):
        try:
            req = urllib.request.Request('https://overpass-api.de/api/interpreter', data=urllib.parse.urlencode({'data': q}).encode(), headers={'User-Agent': UA})
            body = urllib.request.urlopen(req, timeout=300).read()
            json.loads(body)
            open(fn, 'wb').write(body)
            print(fn, len(body)); break
        except Exception as ex:
            print('retry', bi, ex); time.sleep(30 * (attempt + 1))
    time.sleep(10)

# ------------------------------------------------------------------ 2. date compacte (coordonate întregi la 1e-5 grade, diferențe)
CLS = {}
for k in ('motorway','trunk','primary','motorway_link','trunk_link','primary_link'): CLS[k] = 0
for k in ('secondary','tertiary','secondary_link','tertiary_link'): CLS[k] = 1
for k in ('unclassified','residential','living_street'): CLS[k] = 2
CLS['pedestrian'] = 3
seen = set(); names = []; nameIdx = {}
cells = {}
CELL = 0.05
def simplify(pts, eps):
    # Douglas-Peucker în grade (eps ~ 1e-5 = ~1 m)
    if len(pts) < 3: return pts
    a, b = pts[0], pts[-1]
    dmax, idx = 0, 0
    ax, ay, bx, by = a[1], a[0], b[1], b[0]
    dx, dy = bx - ax, by - ay
    L = dx*dx + dy*dy
    for i in range(1, len(pts)-1):
        px, py = pts[i][1], pts[i][0]
        if L == 0: d = math.hypot(px-ax, py-ay)
        else:
            t = max(0, min(1, ((px-ax)*dx + (py-ay)*dy)/L)); d = math.hypot(px-(ax+t*dx), py-(ay+t*dy))
        if d > dmax: dmax, idx = d, i
    if dmax <= eps: return [a, b]
    return simplify(pts[:idx+1], eps)[:-1] + simplify(pts[idx:], eps)
n = 0
for fn in sorted(glob.glob(os.path.join(outdir, 'part*.json'))):
    for e in json.load(open(fn, encoding='utf-8'))['elements']:
        if e['type'] != 'way' or e['id'] in seen or 'geometry' not in e: continue
        seen.add(e['id'])
        t = e.get('tags', {})
        if t.get('highway') in CLS: c = CLS[t['highway']]
        elif t.get('railway') == 'rail': c = 4
        elif t.get('waterway') in ('river', 'canal'): c = 5
        elif t.get('natural') == 'water': c = 6
        elif t.get('leisure') == 'park': c = 7
        else: continue
        pts = [(g['lat'], g['lon']) for g in e['geometry'] if g]
        if len(pts) < 2: continue
        pts = simplify(pts, 0.00002)
        q = [(round(a*1e5), round(b*1e5)) for a, b in pts]
        flat = [q[0][0], q[0][1]]
        for i in range(1, len(q)):
            dl, dn = q[i][0]-q[i-1][0], q[i][1]-q[i-1][1]
            if dl == 0 and dn == 0: continue
            flat += [dl, dn]
        nm = t.get('name', '') if c <= 3 else ''
        ni = -1
        if nm:
            if nm not in nameIdx: nameIdx[nm] = len(names); names.append(nm)
            ni = nameIdx[nm]
        lat0, lon0 = pts[0]
        key = '%d_%d' % (math.floor(lat0/CELL), math.floor(lon0/CELL))
        cell = cells.setdefault(key, {'b': [90, 180, -90, -180], 'l': []})
        b = cell['b']
        for a, o in pts:
            b[0] = min(b[0], a); b[1] = min(b[1], o); b[2] = max(b[2], a); b[3] = max(b[3], o)
        cell['l'].append([c, ni] + flat)
        n += 1
for c in cells.values(): c['b'] = [round(x, 4) for x in c['b']]
ts = json.load(open(sorted(glob.glob(os.path.join(outdir, 'part*.json')))[0], encoding='utf-8'))['osm3s']['timestamp_osm_base']
out = {'v': 1, 'date': ts[:10], 'names': names, 'cells': cells}
s = json.dumps(out, ensure_ascii=False, separators=(',', ':'))
open(root / 'android/app/src/main/assets/map/streets.json', 'w', encoding='utf-8').write(s)
with gzip.open(root / 'assets/map/streets.json.gz', 'wb', 9) as f: f.write(s.encode('utf-8'))
print('ways', n, 'cells', len(cells), 'names', len(names), 'json', len(s.encode()), 'gz', os.path.getsize(root / 'assets/map/streets.json.gz'))
