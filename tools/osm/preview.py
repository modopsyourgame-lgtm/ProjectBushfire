"""가공한 조각(process.py 출력)을 글자 지도로 찍는다(북쪽이 위). 도로 간선 = · 보조 - · 물 ~ · 철도 + · 건물 # · 그 밖 토지 이용 글자.
  python -I tools/osm/preview.py <조각.json>
"""
import json, sys

t = json.load(open(sys.argv[1], encoding="utf-8"))
n = t["size"]
grid = [[t["landuse"][y * n + x] for x in range(n)] for y in range(n)]
for i in range(0, len(t["water"]), 2): grid[t["water"][i + 1]][t["water"][i]] = "~"
for i in range(0, len(t["rail"]), 2): grid[t["rail"][i + 1]][t["rail"][i]] = "+"
for b in t["buildings"]:
    c = b["cells"]
    for i in range(0, len(c), 2): grid[c[i + 1]][c[i]] = "#"
for r in t["roads"]:
    c = r["cells"]
    for i in range(0, len(c), 2): grid[c[i + 1]][c[i]] = "=" if r["c"] == 3 else "-"
for y in range(n - 1, -1, -1): print("".join(grid[y]))
