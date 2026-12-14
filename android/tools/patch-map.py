# Copiază harta din aplicația pentru Windows (assets/map/map.html) în aplicația Android și o adaptează:
#  - pictogramele Segoe Fluent Icons (doar pe Windows) devin SVG-uri (Material Icons, licență Apache 2.0);
#  - legătura cu aplicația: WebView2 (window.chrome.webview) → interfața Android (AndroidMap);
#  - aspect pentru ecrane tactile înguste; fără „Adaugă un loc” (doar în versiunea Windows).
# Folosire (din folderul android):  python tools/patch-map.py
import pathlib, re, sys

root = pathlib.Path(__file__).resolve().parents[2]
src = (root / "assets/map/map.html").read_text(encoding="utf-8")

P = {
 "E707": "M12 2C8.13 2 5 5.13 5 9c0 5.25 7 13 7 13s7-7.75 7-13c0-3.87-3.13-7-7-7zm0 9.5a2.5 2.5 0 1 1 0-5 2.5 2.5 0 0 1 0 5z",
 "E70F": "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a1 1 0 0 0 0-1.41l-2.34-2.34a1 1 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z",
 "E710": "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z",
 "E711": "M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z",
 "E715": "M20 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 4-8 5-8-5V6l8 5 8-5v2z",
 "E717": "M6.62 10.79a15.15 15.15 0 0 0 6.59 6.59l2.2-2.2c.27-.27.67-.36 1.02-.24 1.12.37 2.33.57 3.57.57.55 0 1 .45 1 1V20c0 .55-.45 1-1 1C10.61 21 3 13.39 3 4c0-.55.45-1 1-1h3.5c.55 0 1 .45 1 1 0 1.25.2 2.45.57 3.57.11.35.03.74-.25 1.02l-2.2 2.2z",
 "E721": "M15.5 14h-.79l-.28-.27A6.47 6.47 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z",
 "E738": "M19 13H5v-2h14v2z",
 "E74D": "M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z",
 "E774": "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm6.93 6h-2.95a15.6 15.6 0 0 0-1.38-3.56A8.03 8.03 0 0 1 18.93 8zM12 4.04c.83 1.2 1.48 2.53 1.91 3.96h-3.82c.43-1.43 1.08-2.76 1.91-3.96zM4.26 14a8.2 8.2 0 0 1 0-4h3.38a16.5 16.5 0 0 0 0 4H4.26zm.82 2h2.95c.32 1.25.78 2.45 1.38 3.56A8 8 0 0 1 5.08 16zm2.95-8H5.08a8 8 0 0 1 4.33-3.56A15.6 15.6 0 0 0 8.03 8zM12 19.96A14.1 14.1 0 0 1 10.09 16h3.82A14.1 14.1 0 0 1 12 19.96zM14.34 14H9.66a14.7 14.7 0 0 1 0-4h4.68a14.7 14.7 0 0 1 0 4zm.25 5.56c.6-1.11 1.06-2.31 1.38-3.56h2.95a8.03 8.03 0 0 1-4.33 3.56zM16.36 14a16.5 16.5 0 0 0 0-4h3.38a8.2 8.2 0 0 1 0 4h-3.38z",
 "E80F": "M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z",
 "E823": "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 18a8 8 0 1 1 0-16 8 8 0 0 1 0 16zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z",
 "E8A7": "M19 19H5V5h7V3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14c1.1 0 2-.9 2-2v-7h-2v7zM14 3v2h3.59l-9.83 9.83 1.41 1.41L19 6.41V10h2V3h-7z",
 "E8BD": "M20 2H4c-1.1 0-2 .9-2 2v18l4-4h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-2 12H6v-2h12v2zm0-3H6V9h12v2zm0-3H6V6h12v2z",
 "E8C8": "M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z",
 "E8F0": "M21.71 11.29l-9-9a1 1 0 0 0-1.41 0l-9 9a1 1 0 0 0 0 1.41l9 9a1 1 0 0 0 1.41 0l9-9a1 1 0 0 0 0-1.41zM14 14.5V12h-4v3H8v-4c0-.55.45-1 1-1h5V7.5l3.5 3.5-3.5 3.5z",
}
s = src
for k, d in P.items():
    svg = '<svg class="i" viewBox="0 0 24 24"><path d="%s"/></svg>' % d
    # pictograma ca șir JS întreg între ghilimele duble ("&#xE707;") → șir între apostrofuri, ca ghilimelele SVG-ului să nu-l rupă
    s = s.replace('"&#x%s;"' % k, "'" + svg + "'")
    s = s.replace("&#x%s;" % k, svg)
left = re.findall(r"&#xE[0-9A-F]{3};", s)
if left: sys.exit("Pictograme fără înlocuitor: %s" % sorted(set(left)))

old_host = "var host = window.chrome && window.chrome.webview;"
assert old_host in s, "legătura WebView2 s-a schimbat"
s = s.replace(old_host,
  "var host = window.AndroidMap ? { postMessage: function (m) { AndroidMap.post(JSON.stringify(m)); },"
  " addEventListener: function (t, f) { window.__onHost = f; } } : (window.chrome && window.chrome.webview);")

add_btn = "'<button data-a=\"add\">"
i = s.find(add_btn)
assert i >= 0, "meniul hărții s-a schimbat"
j = s.find("</button>' +", i) + len("</button>' +")
s = s[:i] + s[j:].lstrip()

css = """
/* Android: pictograme SVG, ecrane tactile înguste */
.ico { font-family: inherit; }
svg.i { width: 1.15em; height: 1.15em; fill: currentColor; vertical-align: -0.2em; display: inline-block; }
.tool svg.i { width: 20px; height: 20px; }
html, body { font-size: 14px; -webkit-tap-highlight-color: transparent; -webkit-user-select: none; user-select: none; }
input { -webkit-user-select: text; user-select: text; }
.tool { width: 44px; height: 44px; }
.btn { height: 38px; }
.chip { height: 32px; }
.res { padding: 10px 8px; }
#ctx button { padding: 12px 10px; }
@media (max-width: 720px) {
  #panel { left: 8px; right: 62px; top: 8px; width: auto; }
  #tools { top: 8px; right: 8px; }
  #card { left: 8px; right: 8px; top: auto; bottom: 8px; width: auto; max-height: 60%; border-radius: 16px; }
  #legend { left: 8px; bottom: 8px; padding: 7px 9px; font-size: 11px; gap: 3px; }
  #legend .src { display: none; }
  #toast, #busy { max-width: 92%; bottom: 14px; }
  #ctx { min-width: 0; max-width: calc(100% - 16px); }
  #results { max-height: 45vh; }
}
</style>"""
s = s.replace("</style>", css, 1)
out = root / "android/app/src/main/assets/map/map.html"
out.write_text(s, encoding="utf-8")
print("scris:", out)
