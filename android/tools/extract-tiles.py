# Scoate plăcile OpenStreetMap din cache-ul WebView2 al aplicației pentru Windows
# (%LOCALAPPDATA%\BookDownloader\WebView2\EBWebView\Default\Cache\Cache_Data, format „blockfile” Chromium)
# și le pune în aplicația Android ca hartă offline: app/src/main/assets/map/tiles/{z}/{x}/{y}.png
#
# Folosire (din folderul android):  python -I tools/extract-tiles.py <copie a folderului Cache_Data>
# Se iau doar răspunsurile 200 care sunt PNG-uri reale; imaginile „Access blocked” trimise de OSM sunt sărite.
import hashlib, pathlib, re, struct, sys, collections
sys.stdout.reconfigure(encoding="utf-8")

src = pathlib.Path(sys.argv[1])
out = pathlib.Path(__file__).resolve().parents[1] / "app/src/main/assets/map/tiles"
BLOCK = {2: 256, 3: 1024, 4: 4096}
files = {}

def blockfile(n):
    if n not in files: files[n] = (src / ("data_%d" % n)).read_bytes()
    return files[n]

def read(addr, size):
    if not addr & 0x80000000 or size <= 0: return b""
    kind = (addr >> 28) & 7
    if kind == 0: return (src / ("f_%06x" % (addr & 0x0FFFFFFF))).read_bytes()[:size]
    bs = BLOCK.get(kind)
    if not bs: return b""
    data = blockfile((addr >> 16) & 0xFF)
    off = 8192 + (addr & 0xFFFF) * bs
    return data[off:off + size]

tile_rx = re.compile(rb"https://tile\.openstreetmap\.org/(\d+)/(\d+)/(\d+)\.png$")
d1 = blockfile(1)
found = {}
for off in range(8192, len(d1) - 256, 256):
    rec = d1[off:off + 256]
    key_len = struct.unpack_from("<i", rec, 32)[0]
    long_key = struct.unpack_from("<I", rec, 36)[0]
    if not (0 < key_len <= 1024) or long_key: continue
    key = d1[off + 96: off + 96 + key_len]
    m = tile_rx.search(key)
    if not m: continue
    sizes = struct.unpack_from("<4i", rec, 40)
    addrs = struct.unpack_from("<4I", rec, 56)
    head, body = read(addrs[0], sizes[0]), read(addrs[1], sizes[1])
    status = re.search(rb"HTTP/[\d.]+ (\d{3})", head)
    if not status or status.group(1) != b"200" or not body.startswith(b"\x89PNG") or b"IEND" not in body[-16:]: continue
    found[tuple(int(g) for g in m.groups())] = body

# plăcile „Access blocked” sunt aceeași imagine pe multe coordonate: le găsim după repetare + mărime tipică
counts = collections.Counter(hashlib.md5(b).hexdigest() for b in found.values())
blocked = {h for h, c in counts.items() if c >= 3 and any(6000 < len(b) < 7500 and hashlib.md5(b).hexdigest() == h for b in found.values())}
kept = 0
for (z, x, y), body in sorted(found.items()):
    if hashlib.md5(body).hexdigest() in blocked: continue
    p = out / str(z) / str(x) / ("%d.png" % y)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(body)
    kept += 1
zooms = collections.Counter(z for (z, x, y) in found)
print("plăci găsite:", len(found), "păstrate:", kept, "blocate sărite:", len(found) - kept, "pe zoom:", sorted(zooms.items()))
