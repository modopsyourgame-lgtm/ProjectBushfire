"""Overpass에서 경계 상자 하나를 받아, 허용 태그만 남긴 JSON으로 저장한다(이름 · 상호는 버린다).
사용: python -I fetch.py <출력.json> S W N E
"""
import json, sys, time, urllib.request, urllib.parse

KEEP = {"highway", "service", "access", "motor_vehicle", "building", "building:levels", "height", "min_height",
        "landuse", "waterway", "natural", "water", "railway", "usage", "bridge", "tunnel", "layer", "area", "junction", "oneway"}
SERVERS = ["https://overpass-api.de/api/interpreter",
           "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
           "https://overpass.kumi.systems/api/interpreter",
           "https://overpass.private.coffee/api/interpreter"]

out, s, w, n, e = sys.argv[1], *sys.argv[2:6]
bb = f"{s},{w},{n},{e}"
query = f"""[out:json][timeout:180];
(
  way["highway"]({bb});
  way["building"]({bb});
  relation["building"]({bb});
  way["landuse"]({bb});
  relation["landuse"]({bb});
  way["waterway"]({bb});
  way["natural"="water"]({bb});
  relation["natural"="water"]({bb});
  way["railway"]({bb});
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

def clean(el):
    tags = el.get("tags", {})
    el["tags"] = {k: v for k, v in tags.items() if k in KEEP}
    for m in el.get("members", []) or []:
        m.pop("role", None) if False else None
    return el

data["elements"] = [clean(el) for el in data.get("elements", [])]
data.pop("osm3s", None)
data["bbox"] = [float(s), float(w), float(n), float(e)]
with open(out, "w", encoding="utf-8") as f:
    json.dump(data, f, ensure_ascii=False, separators=(",", ":"))
print("saved", out, len(data["elements"]))
