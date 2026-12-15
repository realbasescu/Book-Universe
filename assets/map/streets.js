/*
 * Străzile din jurul anticariatelor și librăriilor, desenate local (fără serverele de hărți).
 * Datele (streets.json) sunt extrase o singură dată din OpenStreetMap prin Overpass (© contribuitorii OpenStreetMap, ODbL):
 * drumurile, căile ferate, râurile, lacurile și parcurile pe o rază de ~650 m în jurul fiecărui magazin de pe hartă.
 * Se arată când plăcile hărții nu vin de la server (harta merge offline) și la zoom de stradă.
 */
var Streets = (function () {
  "use strict";
  var MINZ = 13, LABELZ = 16;
  var data = null, loading = false, on = false, built = {}, group = null, labels = null, renderer = null, layers = [];

  function css(v, def) { var s = getComputedStyle(document.body).getPropertyValue(v).trim(); return s || def; }

  // 0 mari, 1 secundare, 2 de cartier, 3 pietonale, 4 cale ferată, 5 râu, 6 apă, 7 parc
  function style(c, z) {
    var k = Math.pow(1.32, z - 15), soft = css("--soft", "#b8c3d6"), muted = css("--muted", "#7d8aa3");
    var water = "#5b9bd5", park = "#6aa56a";
    switch (c) {
      case 0: return { color: soft, weight: Math.max(2, 4.6 * k), opacity: 0.95 };
      case 1: return { color: soft, weight: Math.max(1.5, 3.4 * k), opacity: 0.85 };
      case 2: return { color: muted, weight: Math.max(1, 2.2 * k), opacity: 0.8 };
      case 3: return { color: muted, weight: Math.max(1, 2.2 * k), opacity: 0.7, dashArray: "4 3" };
      case 4: return { color: muted, weight: Math.max(1, 1.8 * k), opacity: 0.8, dashArray: "9 5" };
      case 5: return { color: water, weight: Math.max(2, 5 * k), opacity: 0.7 };
      case 6: return { color: water, weight: 0, fillColor: water, fillOpacity: 0.32, stroke: false };
      default: return { color: park, weight: 0, fillColor: park, fillOpacity: 0.18, stroke: false };
    }
  }

  function decode(a) {
    var lat = a[2], lon = a[3], pts = [[lat / 1e5, lon / 1e5]];
    for (var i = 4; i + 1 < a.length; i += 2) { lat += a[i]; lon += a[i + 1]; pts.push([lat / 1e5, lon / 1e5]); }
    return pts;
  }

  function cellBounds(cell) { return L.latLngBounds([cell.b[0], cell.b[1]], [cell.b[2], cell.b[3]]); }

  function build(key) {
    var cell = data.cells[key], by = {}, z = map.getZoom();
    cell.l.forEach(function (a) { (by[a[0]] = by[a[0]] || []).push(decode(a)); });
    [7, 6, 5, 4, 3, 2, 1, 0].forEach(function (c) {
      if (!by[c]) return;
      var opt = style(c, z); opt.renderer = renderer; opt.interactive = false;
      var lyr = c >= 6 ? L.polygon(by[c], opt) : L.polyline(by[c], opt);
      lyr._stClass = c;
      layers.push(lyr);
      group.addLayer(lyr);
    });
    built[key] = true;
  }

  function restyle() {
    var z = map.getZoom();
    layers.forEach(function (l) { var s = style(l._stClass, z); l.setStyle(s); });
  }

  function placeLabels() {
    labels.clearLayers();
    if (map.getZoom() < LABELZ) return;
    var view = map.getBounds(), best = {}, n = 0;
    Object.keys(data.cells).forEach(function (key) {
      var cell = data.cells[key];
      if (!view.intersects(cellBounds(cell))) return;
      cell.l.forEach(function (a) {
        if (a[1] < 0 || a[0] > 3) return;
        var pts = decode(a), mid = pts[Math.floor(pts.length / 2)];
        if (!view.contains(mid)) return;
        var nm = data.names[a[1]], cur = best[nm];
        if (!cur || pts.length > cur.pts.length) best[nm] = { pts: pts };
      });
    });
    Object.keys(best).some(function (nm) {
      var pts = best[nm].pts, i = Math.max(1, Math.floor(pts.length / 2));
      var p1 = map.latLngToLayerPoint(pts[i - 1]), p2 = map.latLngToLayerPoint(pts[i]);
      var ang = Math.atan2(p2.y - p1.y, p2.x - p1.x) * 180 / Math.PI;
      if (ang > 90) ang -= 180; else if (ang < -90) ang += 180;
      var at = L.latLng((pts[i - 1][0] + pts[i][0]) / 2, (pts[i - 1][1] + pts[i][1]) / 2);
      var span = document.createElement("span");
      span.textContent = nm;
      span.style.transform = "translate(-50%,-50%) rotate(" + ang.toFixed(1) + "deg)";
      labels.addLayer(L.marker(at, { interactive: false, keyboard: false, icon: L.divIcon({ className: "st-lbl", html: span.outerHTML, iconSize: null }) }));
      return ++n >= 110;
    });
  }

  function update() {
    if (!on || !data) return;
    var z = map.getZoom();
    if (z < MINZ) { if (map.hasLayer(group)) { map.removeLayer(group); map.removeLayer(labels); } return; }
    if (!map.hasLayer(group)) { group.addTo(map); labels.addTo(map); }
    var view = map.getBounds().pad(0.4);
    Object.keys(data.cells).forEach(function (key) { if (!built[key] && view.intersects(cellBounds(data.cells[key]))) build(key); });
    placeLabels();
  }

  function load() {
    if (data || loading) return;
    loading = true;
    fetch("streets.json").then(function (r) { if (!r.ok) throw new Error("HTTP " + r.status); return r.json(); }).then(function (d) {
      data = d;
      renderer = L.canvas({ padding: 0.5 });
      if (!map.getPane("streets")) { map.createPane("streets"); map.getPane("streets").style.zIndex = 250; }
      renderer.options.pane = "streets";
      group = L.layerGroup();
      labels = L.layerGroup();
      map.attributionControl.addAttribution("Străzi offline: © contribuitorii OpenStreetMap, " + (d.date || ""));
      map.on("zoomend", function () { restyle(); update(); });
      map.on("moveend", update);
      update();
    }).catch(function () { loading = false; });
  }

  return {
    /** Harta merge offline: arată străzile salvate în aplicație. */
    enable: function () { if (on) return; on = true; load(); update(); },
    /** Tema s-a schimbat: culorile liniilor se iau din nou din variabilele CSS. */
    restyle: function () { if (data) restyle(); },
    cover: function () { return data ? Object.keys(data.cells).length : 0; }
  };
})();
