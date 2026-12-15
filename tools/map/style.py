"""
Stilul MapLibre al hărții (style.json din arhiva hărții). Aplicația înlocuiește „{base}” cu adresa de unde servește
arhiva (plăcile și fonturile).

Trei surse din aceleași plăci, ca să nu rămână găuri unde nu păstrăm detaliu:
  country  zoom 0-11, mărită peste tot mai departe     (drumuri mari, ape, localități)
  detail   zoom 12-13, doar în localitățile cu librării (toate străzile, verdeață)
  local    zoom 14, doar ~1 km în jurul librăriilor     (clădiri, numere, magazine, poteci)
O placă lipsă dintr-o sursă înseamnă doar că acolo se vede sursa de dedesubt.
"""

BOUNDS = [20.0, 43.4, 30.0, 48.4]
FONT = ["Noto Sans Regular"]
FONT_MEDIUM = ["Noto Sans Medium"]
FONT_ITALIC = ["Noto Sans Italic"]

C = {
    "abroad": "#e4e6e8", "sea": "#b5d6e8", "land": "#f6f4ef", "water": "#b5d6e8", "waterline": "#9cc6de",
    "forest": "#dbe9cf", "park": "#d0e8c0", "cemetery": "#dfe6d8", "square": "#ebe7e0",
    "building": "#e6dfd5", "building_line": "#d6ccbf", "rail": "#b0aaa5",
    "casing": "#d2c9bd", "minor": "#ffffff", "tertiary": "#ffffff", "secondary": "#fdf0c4", "primary": "#fbdd96",
    "trunk": "#f7c780", "motorway": "#f0a868", "path": "#b9aa98", "service": "#ffffff",
    "text": "#4a4744", "text_halo": "#ffffffd0", "water_text": "#4a7fa0", "poi": "#8a7f74",
}

SOURCES = {
    "country": {"minzoom": 0, "maxzoom": 11},
    "detail": {"minzoom": 12, "maxzoom": 13},
    "local": {"minzoom": 14, "maxzoom": 14},
}


def z(*stops, base=1.4):
    return ["interpolate", ["exponential", base], ["zoom"], *stops]


def kind_in(*kinds):
    return ["in", ["get", "kind"], ["literal", list(kinds)]]


# lățimile drumurilor (pixeli), după tip
ROADS = [
    # tip, culoare, lățime la zoom 8/12/16/19
    (("motorway",), "motorway", (1.4, 3.2, 10, 26)),
    (("trunk",), "trunk", (1.2, 3, 9, 24)),
    (("primary",), "primary", (1, 2.8, 8.5, 22)),
    (("secondary",), "secondary", (0.6, 2.2, 7.5, 20)),
    (("tertiary",), "tertiary", (0.4, 1.8, 6.5, 18)),
    (("residential", "unclassified", "living_street"), "minor", (0, 0.8, 5, 15)),
    (("pedestrian",), "square", (0, 0.6, 4, 12)),
    (("service",), "service", (0, 0.3, 2.5, 8)),
]
PATHS = ("footway", "path", "steps", "cycleway", "track", "bridleway")


def width(w, extra=0.0):
    return z(8, w[0] + (extra if w[0] else 0), 12, w[1] + extra, 16, w[2] + extra, 19, w[3] + extra)


def build():
    layers = [{"id": "abroad", "type": "background", "paint": {"background-color": C["abroad"]}}]
    srcs = list(SOURCES)

    def L(id_, src, **kw):
        d = {"id": "%s-%s" % (id_, src), "source": src, **kw}
        layers.append(d)

    # uscat, mare și ape
    for s in srcs:
        L("sea", s, type="fill", **{"source-layer": "country"}, paint={"fill-color": C["sea"]})
        L("land", s, type="fill", **{"source-layer": "land"}, paint={"fill-color": C["land"], "fill-antialias": False})
    for s in ("detail", "local"):
        L("landuse", s, type="fill", **{"source-layer": "landuse"}, paint={
            "fill-color": ["match", ["get", "kind"], ["forest", "wood"], C["forest"], "cemetery", C["cemetery"], C["park"]]})
        L("square", s, type="fill", **{"source-layer": "squares"}, paint={"fill-color": C["square"]})
    for s in srcs:
        L("water", s, type="fill", **{"source-layer": "water"}, paint={"fill-color": C["water"]})
        L("waterway", s, type="line", **{"source-layer": "waterway"}, paint={
            "line-color": C["waterline"],
            "line-width": z(8, 0.6, 12, 1.4, 14, ["match", ["get", "kind"], ["stream", "ditch"], 0.8, 2.6],
                            16, ["match", ["get", "kind"], ["stream", "ditch"], 1.5, 5],
                            19, ["match", ["get", "kind"], ["stream", "ditch"], 3.5, 12])})
    L("building", "local", type="fill", minzoom=14.5, **{"source-layer": "buildings"}, paint={
        "fill-color": C["building"], "fill-outline-color": C["building_line"], "fill-opacity": z(14.5, 0, 15.5, 1)})

    # căi ferate
    for s in srcs:
        L("rail", s, type="line", **{"source-layer": "railway"}, paint={
            "line-color": C["rail"], "line-width": z(8, 0.6, 14, 1.4, 19, 3),
            "line-dasharray": [3, 2]})

    # drumuri: întâi toate marginile, apoi umplutura (fiecare sursă peste cea mai puțin detaliată)
    L("paths", "local", type="line", minzoom=15, **{"source-layer": "roads"}, filter=kind_in(*PATHS), paint={
        "line-color": C["path"], "line-width": z(15, 0.7, 19, 2), "line-dasharray": [2, 1.5]})
    for part in ("casing", "fill"):
        for s in srcs:
            for kinds, col, w in reversed(ROADS):
                if s == "country" and kinds[0] in ("residential", "pedestrian", "service"):
                    continue
                if s != "local" and kinds[0] == "service":
                    continue
                paint = {"line-color": C["casing"] if part == "casing" else C[col],
                         "line-width": width(w, 1.6 if part == "casing" else 0)}
                if part == "casing":
                    paint["line-opacity"] = z(10, 0, 12, 1) if kinds[0] in ("tertiary", "residential", "pedestrian", "service") else 1
                L("road-%s-%s" % (kinds[0], part), s, type="line", **{"source-layer": "roads"},
                  filter=kind_in(*kinds), layout={"line-cap": "round", "line-join": "round"}, paint=paint)

    halo = {"text-color": C["text"], "text-halo-color": C["text_halo"], "text-halo-width": 1.6}

    # nume: ape, străzi, numere, obiective, localități
    for s in ("detail", "local"):
        L("water-name", s, type="symbol", **{"source-layer": "waterway"}, filter=["has", "name"], layout={
            "symbol-placement": "line", "text-field": ["get", "name"], "text-font": FONT_ITALIC, "text-size": 12},
          paint={"text-color": C["water_text"], "text-halo-color": C["text_halo"], "text-halo-width": 1.4})
        L("street-name", s, type="symbol", **{"source-layer": "roads"}, filter=["has", "name"], layout={
            "symbol-placement": "line", "text-field": ["get", "name"], "text-font": FONT,
            "text-size": z(13, 10, 17, 13), "symbol-spacing": 300}, paint=halo)
    L("housenumber", "local", type="symbol", minzoom=17, **{"source-layer": "housenumbers"}, layout={
        "text-field": ["get", "n"], "text-font": FONT, "text-size": 10},
      paint={"text-color": "#8b8178", "text-halo-color": C["text_halo"], "text-halo-width": 1})
    L("poi-dot", "local", type="circle", minzoom=16, **{"source-layer": "pois"}, paint={
        "circle-radius": z(16, 2, 19, 4), "circle-color": C["poi"], "circle-stroke-color": "#fff", "circle-stroke-width": 1})
    L("poi-name", "local", type="symbol", minzoom=16, **{"source-layer": "pois"}, layout={
        "text-field": ["get", "name"], "text-font": FONT, "text-size": 11, "text-anchor": "top", "text-offset": [0, 0.5],
        "text-max-width": 8, "symbol-sort-key": ["match", ["get", "class"], ["tourism", "historic"], 0, "amenity", 1, 2]},
      paint={"text-color": "#6e655c", "text-halo-color": C["text_halo"], "text-halo-width": 1.4})
    L("road-ref", "country", type="symbol", minzoom=7, maxzoom=12, **{"source-layer": "roads"}, filter=["has", "ref"], layout={
        "symbol-placement": "line", "text-field": ["get", "ref"], "text-font": FONT_MEDIUM, "text-size": 10}, paint=halo)
    L("suburb", "detail", type="symbol", **{"source-layer": "places"},
      filter=kind_in("suburb", "quarter", "neighbourhood"), layout={
          "text-field": ["get", "name"], "text-font": FONT_MEDIUM, "text-size": z(12, 11, 16, 14),
          "text-transform": "uppercase", "text-letter-spacing": 0.08, "text-max-width": 7},
      paint={"text-color": "#7d766f", "text-halo-color": C["text_halo"], "text-halo-width": 1.6})
    L("place", "country", type="symbol", **{"source-layer": "places"}, filter=kind_in("city", "town", "village"), layout={
        "text-field": ["get", "name"], "text-font": FONT_MEDIUM,
        "text-size": z(5, ["match", ["get", "kind"], "city", 11, 9], 12, ["match", ["get", "kind"], "city", 18, "town", 15, 12],
                       15, ["match", ["get", "kind"], "city", 20, "town", 17, 14]),
        "symbol-sort-key": ["-", 0, ["coalesce", ["get", "population"], 0]], "text-max-width": 8}, paint=halo)

    return {
        "version": 8,
        "name": "Book Downloader",
        "glyphs": "{base}/fonts/{fontstack}/{range}.pbf",
        # mențiunea OpenStreetMap o pune pagina hărții (o dată), nu fiecare sursă
        "sources": {k: {"type": "vector", "tiles": ["{base}/tiles/{z}/{x}/{y}.pbf"], "bounds": BOUNDS, **v}
                    for k, v in SOURCES.items()},
        "layers": layers,
    }
