"""OSM 추출본(fetch.py 출력) 하나를 게임 격자(칸 20m)의 조각 래스터로 바꾼다 — 도시 생성기 v4(2026-12-18).

  python -I tools/osm/process.py <원본.json> <출력.json> <조각 id> [칸 수]

하는 일(지리 처리만 — 게임 규칙 · 이음매 · 연결성 · 건물 종류는 생성기 v4가 한다):
  · 위경도 → 조각 왼쪽 아래 기준 미터(등장방형 · 조각 가운데 위도) → 칸.
  · 도로: 등급 둘(간선 3 · 보조 2)로 나눠 4방향으로 이어진 칸 줄로. 보도 · 자전거 · 길 · 진입로 · 주차 통로 · 비공개 서비스 길 · 터널은 버린다.
  · 물: 물 다각형(natural=water · 다중 다각형)의 칸 가운데가 안에 든 칸 + 강 · 운하 중심선 칸.
  · 철도: 운행 선로(rail · light_rail · siding · spur · yard · 터널 제외) 칸.
  · 토지 이용: 칸 가운데의 landuse를 글자 하나로(r 주거 · c 상업 · i 공업 · g 녹지 · . 그 밖).
  · 건물: 다각형마다 칸 가운데가 안에 든 칸(없으면 중심 칸) · 높이(height → building:levels × 3m → 없음) · 면적(m²) · building 값.
    창고형 부속(garage · garages · shed · carport · roof · hut)과 40m² 미만은 버린다.
  · 주차장 · 녹지(2026-12-18 · 빈 땅 채우기): 같은 폴더의 <원본>.extra.json(fetch_extra.py 출력)이 있으면
    amenity=parking · landuse=parking 다각형(지하 · 길가 · 차로 주차 제외)의 칸 → "parking",
    leisure=park · garden · playground · pitch 다각형의 칸 → "green"(칸 가운데가 안에 든 칸).
  · 빈 블록 채우기 2차(2026-12-18 · 생성기 v6 — 위 칸들은 그대로 두고 새 칸만 더한다 · v4 · v5는 새 칸을 안 읽는다):
    건물 2칸 이상이면 외곽선(바깥 고리 하나 · 조각 칸 좌표 · "p"), 지상 주차장(amenity=parking · landuse=parking ·
    지하 · 길가 · 차로 · 다층 주차장 제외) 외곽선 목록 → "lots", 칸마다 열린 땅 글자 → "open"
    (p 공원 · 정원 · 놀이터 / t 운동장 · 경기장 · 체육 시설 · recreation_ground / s 학교 · 대학 · 유치원 부지 / m 묘지 / . 그 밖 —
    <원본>.extra2.json(fetch_extra2.py 출력)이 있으면 학교 · 묘지 · 체육 시설을 거기서 읽는다).
이름 · 상호 태그는 fetch.py가 이미 버렸다.
"""
import json, math, sys

CELL_M = 20.0
ARTERIAL = {"motorway", "trunk", "primary", "secondary", "motorway_link", "trunk_link", "primary_link", "secondary_link"}
COLLECTOR = {"tertiary", "tertiary_link", "residential", "unclassified", "living_street", "service", "road"}
SERVICE_SKIP = {"driveway", "parking_aisle", "drive-through", "emergency_access"}
RAIL = {"rail", "light_rail", "siding", "spur", "yard"}
PARKING_SKIP = {"underground", "street_side", "lane", "on_kerb", "half_on_kerb", "shoulder"}
GREEN_LEISURE = {"park", "garden", "playground", "pitch"}
OPEN_LEISURE = {"park": "p", "garden": "p", "playground": "p", "pitch": "t", "track": "t", "stadium": "t", "sports_centre": "t", "recreation_ground": "t"}
OPEN_AMENITY = {"school": "s", "college": "s", "university": "s", "kindergarten": "s", "grave_yard": "m"}
OPEN_LANDUSE = {"recreation_ground": "t", "education": "s", "cemetery": "m"}
BUILDING_SKIP = {"garage", "garages", "shed", "carport", "roof", "hut"}
LANDUSE = {"residential": "r", "commercial": "c", "retail": "c", "industrial": "i", "railway": "i", "port": "i",
           "grass": "g", "meadow": "g", "forest": "g", "cemetery": "g", "recreation_ground": "g", "village_green": "g"}


def main():
    src, dst, tile_id = sys.argv[1], sys.argv[2], sys.argv[3]
    size = int(sys.argv[4]) if len(sys.argv) > 4 else 65
    raw = json.load(open(src, encoding="utf-8"))
    s, w, n, e = raw["bbox"]
    lat0 = (s + n) * .5
    mx = 111320.0 * math.cos(math.radians(lat0))
    my = 110574.0

    def to_cell(pt):
        return ((pt["lon"] - w) * mx / CELL_M, (pt["lat"] - s) * my / CELL_M)

    def inside(x, y):
        return 0 <= x < size and 0 <= y < size

    def walk(a, b):
        """a → b(칸 좌표 실수)를 지나는 칸을 4방향으로 이어서(한 번에 한 축씩)."""
        x, y = math.floor(a[0]), math.floor(a[1])
        tx, ty = math.floor(b[0]), math.floor(b[1])
        dx, dy = b[0] - a[0], b[1] - a[1]
        sx = 1 if dx > 0 else -1
        sy = 1 if dy > 0 else -1
        tmx = ((x + (sx > 0)) - a[0]) / dx if dx != 0 else math.inf
        tmy = ((y + (sy > 0)) - a[1]) / dy if dy != 0 else math.inf
        ddx = abs(1 / dx) if dx != 0 else math.inf
        ddy = abs(1 / dy) if dy != 0 else math.inf
        out = [(x, y)]
        for _ in range(100000):
            if x == tx and y == ty:
                break
            if tmx < tmy:
                x += sx; tmx += ddx
            else:
                y += sy; tmy += ddy
            out.append((x, y))
        return out

    def line_runs(geom):
        """선 하나 → 조각 안 4방향 칸 줄들(조각을 나가면 끊는다)."""
        pts = [to_cell(p) for p in geom]
        cells = []
        for i in range(len(pts) - 1):
            seg = walk(pts[i], pts[i + 1])
            if cells and seg and seg[0] == cells[-1]:
                seg = seg[1:]
            cells.extend(seg)
        runs, cur = [], []
        for c in cells:
            if inside(*c):
                if not cur or cur[-1] != c:
                    cur.append(c)
            else:
                if len(cur) >= 2: runs.append(cur)
                cur = []
        if len(cur) >= 2: runs.append(cur)
        return runs

    def rings_of(el):
        if el["type"] == "way":
            g = el.get("geometry") or []
            return [[to_cell(p) for p in g]] if len(g) >= 3 else []
        out = []
        for m in el.get("members", []) or []:
            g = m.get("geometry") or []
            if m.get("type") == "way" and len(g) >= 2:
                out.append([to_cell(p) for p in g])
        return out

    def segs_of(rings):
        segs = []
        for r in rings:
            for i in range(len(r) - 1):
                segs.append((r[i], r[i + 1]))
        return segs

    def point_in(segs, x, y):
        c = False
        for (ax, ay), (bx, by) in segs:
            if (ay > y) != (by > y):
                xi = ax + (y - ay) * (bx - ax) / (by - ay)
                if xi > x: c = not c
        return c

    def poly_cells(rings):
        segs = segs_of(rings)
        if not segs: return [], segs
        xs = [p[0] for r in rings for p in r]; ys = [p[1] for r in rings for p in r]
        x0, x1 = max(0, math.floor(min(xs))), min(size - 1, math.floor(max(xs)))
        y0, y1 = max(0, math.floor(min(ys))), min(size - 1, math.floor(max(ys)))
        cells = []
        for cy in range(y0, y1 + 1):
            for cx in range(x0, x1 + 1):
                if point_in(segs, cx + .5, cy + .5): cells.append((cx, cy))
        return cells, segs

    def area_m2(rings, segs):
        if len(rings) == 1 and rings[0][0] == rings[0][-1]:
            r = rings[0]
            a = 0.0
            for i in range(len(r) - 1):
                a += r[i][0] * r[i + 1][1] - r[i + 1][0] * r[i][1]
            return abs(a) * .5 * CELL_M * CELL_M
        xs = [p[0] for r in rings for p in r]; ys = [p[1] for r in rings for p in r]
        step = 2.0 / CELL_M
        count = 0
        y = min(ys) + step * .5
        while y < max(ys):
            x = min(xs) + step * .5
            while x < max(xs):
                if point_in(segs, x, y): count += 1
                x += step
            y += step
        return count * 4.0

    def outer_ring(rings):
        """바깥 고리 하나 — 닫힌 고리 중 넓이가 가장 큰 것(관계는 조각 난 고리를 잇지 않는다 · 닫힌 것만)."""
        best, best_a = None, 0.0
        for r in rings:
            if len(r) < 4 or abs(r[0][0] - r[-1][0]) > 1e-6 or abs(r[0][1] - r[-1][1]) > 1e-6: continue
            a = 0.0
            for i in range(len(r) - 1):
                a += r[i][0] * r[i + 1][1] - r[i + 1][0] * r[i][1]
            if abs(a) > best_a: best, best_a = r, abs(a)
        return best

    def flat(ring):
        return [round(v, 3) for q in ring[:-1] for v in q]

    def parse_m(v):
        if v is None: return None
        v = v.strip().lower()
        ft = v.endswith("'") or "ft" in v
        num = ""
        for ch in v:
            if ch.isdigit() or ch == ".": num += ch
            elif num: break
        if not num: return None
        try:
            f = float(num)
        except ValueError:
            return None
        return f * .3048 if ft else f

    els = raw["elements"]
    # 다층 주차장(parking=multi-storey · 2026-12-19 주차 타워) — 보충 추출에만 그 태그가 있다. 같은 OSM id의 건물에 "pk": 1을 단다(옛 생성기는 이 칸을 안 읽는다).
    try:
        _extra_ms = json.load(open((src[:-5] if src.endswith(".json") else src) + ".extra.json", encoding="utf-8"))
        multi_storey = {e["id"] for e in _extra_ms["elements"] if e.get("tags", {}).get("parking") == "multi-storey"}
    except FileNotFoundError:
        multi_storey = set()
    roads, rail, water = [], set(), set()
    landuse = [["."] * size for _ in range(size)]
    buildings = []

    # 토지 이용 — 큰 다각형부터 칠하고 작은 것이 덮는다.
    lu = []
    for el in els:
        code = LANDUSE.get(el.get("tags", {}).get("landuse"))
        if not code: continue
        rings = rings_of(el)
        cells, segs = poly_cells(rings)
        lu.append((len(cells), code, cells))
    for _, code, cells in sorted(lu, key=lambda t: -t[0]):
        for (x, y) in cells: landuse[y][x] = code

    for el in els:
        t = el.get("tags", {})
        if el["type"] == "way" and "highway" in t:
            hw = t["highway"]
            if t.get("tunnel") in ("yes", "building_passage"): continue
            if hw in ARTERIAL: cls = 3
            elif hw in COLLECTOR:
                if hw == "service" and (t.get("service") in SERVICE_SKIP or t.get("access") in ("private", "no")): continue
                if t.get("area") == "yes": continue
                cls = 2
            else: continue
            for run in line_runs(el.get("geometry") or []):
                roads.append({"c": cls, "cells": [v for c in run for v in c]})
        if el["type"] == "way" and t.get("railway") in RAIL and t.get("tunnel") != "yes" and t.get("usage") not in ("tourism",):
            for run in line_runs(el.get("geometry") or []):
                rail.update(run)
        if t.get("natural") == "water" or t.get("waterway") == "riverbank":
            cells, _ = poly_cells(rings_of(el))
            water.update(cells)
        if el["type"] == "way" and t.get("waterway") in ("river", "canal") and t.get("tunnel") != "yes":
            for run in line_runs(el.get("geometry") or []):
                water.update(run)
        if "building" in t:
            if t["building"] in BUILDING_SKIP: continue
            rings = rings_of(el)
            if not rings: continue
            cells, segs = poly_cells(rings)
            area = area_m2(rings, segs)
            if area < 40.0: continue
            pts = [p for r in rings for p in r]
            cxm = sum(p[0] for p in pts) / len(pts); cym = sum(p[1] for p in pts) / len(pts)
            centroid = (math.floor(cxm), math.floor(cym))
            if not inside(*centroid) and not cells: continue
            if not cells: cells = [centroid]
            h = parse_m(t.get("height"))
            if h is None:
                lv = parse_m(t.get("building:levels"))
                if lv is not None: h = lv * 3.0
            cut = any(not (0 <= p[0] <= size and 0 <= p[1] <= size) for p in pts)   # 조각 경계에 잘린 건물(생성기가 지운다)
            b = {"cells": [v for c in cells for v in c], "h": round(h, 1) if h is not None else -1,
                 "a": round(area), "k": t["building"], "cut": 1 if cut else 0}
            ring = outer_ring(rings) if len(cells) >= 2 else None
            if ring: b["p"] = flat(ring)
            if el.get("id") in multi_storey: b["pk"] = 1
            buildings.append(b)

    # 주차장 · 녹지 — 보충 추출(원본과 따로 받았다 · 없으면 빈 목록)
    parking, green = set(), set()
    extra_path = src[:-5] + ".extra.json" if src.endswith(".json") else src + ".extra.json"
    try:
        extra = json.load(open(extra_path, encoding="utf-8"))
    except FileNotFoundError:
        extra = {"elements": []}
    lots, opens = [], []
    for el in extra["elements"]:
        t = el.get("tags", {})
        if t.get("amenity") == "parking" or t.get("landuse") == "parking":
            if t.get("parking") in PARKING_SKIP: continue
            cells, _ = poly_cells(rings_of(el))
            parking.update(cells)
            ring = outer_ring(rings_of(el))
            if ring and t.get("parking") != "multi-storey" and "building" not in t: lots.append({"p": flat(ring)})
        elif t.get("leisure") in GREEN_LEISURE:
            cells, _ = poly_cells(rings_of(el))
            green.update(cells)
        code = OPEN_LEISURE.get(t.get("leisure"))
        if code:
            cells, _ = poly_cells(rings_of(el))
            opens.append((len(cells), code, cells))
    extra2_path = src[:-5] + ".extra2.json" if src.endswith(".json") else src + ".extra2.json"
    try:
        extra2 = json.load(open(extra2_path, encoding="utf-8"))
    except FileNotFoundError:
        extra2 = {"elements": []}
    for el in list(extra2["elements"]) + [e for e in els if OPEN_LANDUSE.get(e.get("tags", {}).get("landuse"))]:
        t = el.get("tags", {})
        code = OPEN_AMENITY.get(t.get("amenity")) or OPEN_LANDUSE.get(t.get("landuse")) or OPEN_LEISURE.get(t.get("leisure"))
        if not code: continue
        cells, _ = poly_cells(rings_of(el))
        opens.append((len(cells), code, cells))
    open_map = [["."] * size for _ in range(size)]
    for _, code, cells in sorted(opens, key=lambda q: -q[0]):   # 큰 다각형부터 · 작은 것이 덮는다(토지 이용과 같은 규칙)
        for (x, y) in cells: open_map[y][x] = code

    out = {"id": tile_id, "bbox": raw["bbox"], "size": size, "cellMeters": CELL_M,
           "roads": roads, "rail": sorted([v for c in sorted(rail) for v in c]),
           "water": [v for c in sorted(water) for v in c],
           "landuse": "".join("".join(row) for row in landuse),
           "buildings": buildings,
           "parking": [v for c in sorted(parking) for v in c],
           "green": [v for c in sorted(green) for v in c],
           "lots": lots,
           "open": "".join("".join(row) for row in open_map)}
    # rail 칸 목록은 (x, y) 쌍 순서를 지킨다.
    out["rail"] = [v for c in sorted(rail) for v in c]
    with open(dst, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, separators=(",", ":"))
    print(f"{tile_id}: 도로 {len(roads)}줄 · 철도 {len(rail)}칸 · 물 {len(water)}칸 · 건물 {len(buildings)} · 주차장 {len(parking)}칸 · 녹지 {len(green)}칸 · 외곽선 건물 {sum(1 for b in buildings if "p" in b)} · 주차장 외곽선 {len(lots)} · 열린 땅 {sum(1 for row in open_map for ch in row if ch != ".")}칸")


if __name__ == "__main__":
    main()
