"""OSM 보충 추출 2 — 빈 블록 채우기 2차(2026-12-18)에서 「채우면 안 되는 땅」을 가르려고 받는다. 원본 · 보충 1은 그대로 두고
같은 경계 상자에서 학교 · 대학 · 유치원 부지(amenity=school · college · university · kindergarten · landuse=education),
묘지(landuse=cemetery · amenity=grave_yard), 운동 시설(leisure=sports_centre · stadium · track · recreation_ground) 다각형만 따로 받는다.

  python -I tools/osm/fetch_extra2.py <출력.extra2.json> S W N E

이름 · 상호 태그는 버린다(남기는 태그는 KEEP뿐).
"""
import json, sys, time, urllib.request, urllib.parse

KEEP = {"amenity", "landuse", "leisure", "building", "access", "area"}
SERVERS = ["https://overpass-api.de/api/interpreter",
           "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
           "https://overpass.kumi.systems/api/interpreter",
           "https://overpass.private.coffee/api/interpreter"]

out, s, w, n, e = sys.argv[1], *sys.argv[2:6]
bb = f"{s},{w},{n},{e}"
query = f"""[out:json][timeout:180];
(
  way["amenity"~"^(school|college|university|kindergarten|grave_yard)$"]({bb});
  relation["amenity"~"^(school|college|university|kindergarten|grave_yard)$"]({bb});
  way["landuse"~"^(education|cemetery)$"]({bb});
  relation["landuse"~"^(education|cemetery)$"]({bb});
  way["leisure"~"^(sports_centre|stadium|track|recreation_ground)$"]({bb});
  relation["leisure"~"^(sports_centre|stadium|track|recreation_ground)$"]({bb});
);
out body geom;"""
data = None
for attempt in range(3):
    for url in SERVERS:
        try:
            req = urllib.request.Request(url, data=urllib.parse.urlencode({"data": query}).encode(),
                                         headers={"User-Agent": "ProjectBushfire-mapbuild/1.0"})
            with urllib.request.urlopen(req, timeout=240) as r:
                body = r.read()
            data = json.loads(body)
            print("ok", url, len(body))
            break
        except Exception as ex:
            print("fail", url, type(ex).__name__, str(ex)[:120])
    if data: break
    time.sleep(20)
if not data:
    sys.exit(1)

for el in data.get("elements", []):
    el["tags"] = {k: v for k, v in el.get("tags", {}).items() if k in KEEP}
data.pop("osm3s", None)
data["bbox"] = [float(s), float(w), float(n), float(e)]
with open(out, "w", encoding="utf-8") as f:
    json.dump(data, f, ensure_ascii=False, separators=(",", ":"))
print("saved", out, len(data["elements"]))
