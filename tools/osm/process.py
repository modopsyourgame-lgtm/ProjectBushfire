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
  · 주차장에 딸린 길 · 진입 지점 · 보행 광장(2026-12-19 · 생성기 v8 재료 — 역시 새 칸만 더한다 · 옛 칸 · 도로 줄 차례는 한 바이트도 안 바뀐다):
    "rk" = 도로 줄마다 비트(roads와 같은 길이 · 차례 — 1 원본 길이 highway=service / 2 조각 안 길이의 50% 이상이 주차장 다각형 하나 안 /
    4 길의 끝점이 주차장 다각형 안(외곽선 ±1m 포함). 2 · 4는 service 길에만 · 아니면 0), "rl" = 그 줄이 딸린 주차장 번호("lots" 차례 · 없으면 -1),
    "access" = 주차장마다 통로 · 진입로가 공용 도로(도로 줄 중 비트 2 · 4가 없는 것)와 만나는 점
    {"l" 주차장 번호, "x" · "y" 만나는 점(조각 칸 좌표), "dx" · "dy" 그 점에서 주차장 쪽으로 길을 따라가는 방향(단위 벡터), "k" aisle · driveway · service},
    "plaza" = 보행 광장(highway=pedestrian · area=yes · 닫힌 길) 외곽선 목록({"p": 바깥 고리 — lots와 같은 규칙}).
    주차장 다각형 = "lots" 전부 + 다층 · 건물 주차장(번호 -1 · rl과 access에는 안 나온다). 원본과 보충 추출을 따로 받았으므로 점 번호가 아니라 모양(점이 다각형 안인가)으로 댄다.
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
# 주차장에 딸린 길(2026-12-19) — 전부 조각 칸 단위(1 = 20m)
RK_SERVICE, RK_INSIDE, RK_ENDS = 1, 2, 4
INSIDE_SHARE = 0.5      # 조각 안 길이의 이만큼이 주차장 하나 안이면 「주차장 안 길」
LOT_EDGE_TOL = 0.05     # 끝점이 외곽선에서 이 안(1m)이면 안으로 친다 — 진입로는 흔히 외곽선 위의 점에서 끝난다(점 안 판정은 선 위에서 어느 쪽이든 나온다)
LOT_MIN_INSIDE = 0.05   # 통로 묶음이 주차장 안에 이만큼(1m)은 들어야 「그 주차장에 딸렸다」 — 모서리를 스친 것을 거른다
ACCESS_MERGE = 0.15     # 같은 주차장의 진입 지점이 이 안(3m)이면 하나로
ACCESS_REACH = 0.5      # 진입 방향을 재는 길이(10m) — 첫 꺾임점이 너무 가까우면 방향이 튄다
ACCESS_KIND = {"parking_aisle": "aisle", "driveway": "driveway"}


TRACK_STEP = 0.25        # 선로 표본 간격(칸 · 5m)
TRACK_BUNDLE = 3.0       # 나란한 선으로 보는 거리(칸 · 60m) — 조각 ① 도심의 선 묶음 폭이 4~5칸
TRACK_PARALLEL = 0.9     # 접선 내적 — 약 25° 안이면 나란하다
TRACK_MIN = 4.0          # 이보다 짧은 새 토막은 버린다(칸 · 80m — 건넘선 · 짧은 측선)
TRACK_EDGE = 0.4         # 조각 가장자리에서 이만큼 안에서 끊는다(이음매 길 · 도시 밖으로 안 나가게)
TRACK_ROAD_CLEAR = 0.6   # 나란한 길 중심선과의 최소 거리(칸 · 12m — 차도 반폭 + 자갈길 반폭 + 여유) · 칸으로 굳히며 선로 위에 올라탄 길 곁에서 선로를 민다


def rail_tracks(lines, size, roads):
    """나란한 선로 선들을 가운데 한 줄로 합친 꺾은선 목록(조각 칸 좌표 · [x0, y0, x1, y1, ...]). roads = 도로 줄의 칸 가운데 꺾은선."""
    def resample(pts):
        out = [pts[0]]
        for i in range(len(pts) - 1):
            a, b = pts[i], pts[i + 1]
            d = math.dist(a, b)
            if d <= 0: continue
            k = max(1, math.ceil(d / TRACK_STEP))
            out += [(a[0] + (b[0] - a[0]) * j / k, a[1] + (b[1] - a[1]) * j / k) for j in range(1, k + 1)]
        return out

    def tangent(line, i):
        a, b = line[max(0, i - 2)], line[min(len(line) - 1, i + 2)]
        d = math.dist(a, b)
        return ((b[0] - a[0]) / d, (b[1] - a[1]) / d) if d > 0 else (1.0, 0.0)

    def nearest(accepted, p, t):
        """(거리, 선 번호, 표본 번호) — t가 있으면 나란한 표본만."""
        best = (math.inf, -1, -1)
        for k, line in enumerate(accepted):
            for i, q in enumerate(line):
                d = math.dist(p, q)
                if d >= best[0]: continue
                if t is not None:
                    u = tangent(line, i)
                    if abs(u[0] * t[0] + u[1] * t[1]) < TRACK_PARALLEL: continue
                best = (d, k, i)
        return best

    raw = [resample(l) for l in lines]
    raw.sort(key=lambda l: (-len(l), l[0]))
    accepted, joins = [], []   # joins = (선 번호, 끝 0|-1, 붙는 선 번호)
    for line in raw:
        covered = [nearest(accepted, p, tangent(line, i))[0] <= TRACK_BUNDLE for i, p in enumerate(line)]
        i = 0
        while i < len(line):
            if covered[i]:
                i += 1
                continue
            j = i
            while j + 1 < len(line) and not covered[j + 1]: j += 1
            if (j - i) * TRACK_STEP >= TRACK_MIN:
                piece, ends = line[i:j + 1], []
                # 갈라지는 곳 — 원래 선을 따라 본선에 닿을 때까지 거슬러 가 붙인다.
                for end, at, step in ((0, i, -1), (-1, j, 1)):
                    k, grown, host = at + step, [], -1
                    while 0 <= k < len(line) and len(grown) * TRACK_STEP < 2 * TRACK_BUNDLE:
                        d, host_line, host_at = nearest(accepted, line[k], None)
                        grown.append(line[k])
                        if d <= TRACK_STEP:
                            grown[-1], host = accepted[host_line][host_at], host_line
                            break
                        k += step
                    if grown and host < 0:   # 본선과 안 만나면 가장 가까운 점으로
                        d, host_line, host_at = nearest(accepted, grown[-1], None)
                        if d <= TRACK_BUNDLE:
                            grown.append(accepted[host_line][host_at])
                            host = host_line
                    if host >= 0:
                        piece = grown[::-1] + piece if end == 0 else piece + grown
                        joins.append((len(accepted), end, host))
                accepted.append(piece)
            i = j + 1

    # 가운데로 — 원본 표본마다 가장 가까운 토막 하나에만 배정하고(갈라지는 곳에서 이웃 토막을 끌어당기지 않게),
    # 토막 표본마다 배정된 것들의 양 끝 가운데로(이동 평균 ±2칸).
    assigned = [{} for _ in accepted]   # 토막 → {표본 번호: [수직 거리]}
    for other in raw:
        for j, q in enumerate(other):
            d, k, i = nearest(accepted, q, tangent(other, j))
            if d > TRACK_BUNDLE: continue
            t, p = tangent(accepted[k], i), accepted[k][i]
            assigned[k].setdefault(i, []).append((q[1] - p[1]) * t[0] - (q[0] - p[0]) * t[1])
    centred = []
    for number, line in enumerate(accepted):
        offsets = []
        for i in range(len(line)):
            seen = [0.0]
            for near in range(i - 1, i + 2): seen += assigned[number].get(near, [])
            offsets.append((min(seen) + max(seen)) * .5)
        moved = []
        for i, p in enumerate(line):
            window = offsets[max(0, i - 8):i + 9]
            t = tangent(line, i)
            o = sum(window) / len(window)
            moved.append((p[0] - t[1] * o, p[1] + t[0] * o))
        centred.append(moved)
    # 나란한 길(접선이 약 30° 안)과 너무 가까우면 길에서 떨어지게 민다 — 밀림은 ±3칸 안에서 가장 큰 값을 고른 뒤 평균해 부드럽게.
    segments = [(a, b) for road in roads for a, b in zip(road, road[1:])]
    for number, line in enumerate(centred):
        push = []
        for i, p in enumerate(line):
            t = tangent(line, i)
            n = (-t[1], t[0])
            want = 0.0
            for a, b in segments:
                if abs(a[0] - p[0]) > 2 or abs(a[1] - p[1]) > 2: continue
                dx, dy = b[0] - a[0], b[1] - a[1]
                d = math.hypot(dx, dy)
                if abs(dx * t[0] + dy * t[1]) < 0.85 * d: continue
                u = max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / (d * d)))
                c = (a[0] + dx * u, a[1] + dy * u)
                if math.dist(c, p) >= TRACK_ROAD_CLEAR or abs((c[0] - p[0]) * t[0] + (c[1] - p[1]) * t[1]) > TRACK_STEP: continue
                r = (c[0] - p[0]) * n[0] + (c[1] - p[1]) * n[1]
                move = r - TRACK_ROAD_CLEAR if r >= 0 else r + TRACK_ROAD_CLEAR
                if abs(move) > abs(want): want = move
            push.append(want)
        peak = [max(push[max(0, i - 12):i + 13], key=abs) for i in range(len(push))]
        for i, p in enumerate(list(line)):
            window = peak[max(0, i - 12):i + 13]
            o = sum(window) / len(window)
            if o:
                t = tangent(centred[number], i)
                line[i] = (p[0] - t[1] * o, p[1] + t[0] * o)
    # 평탄화 — 갈림 · 붙인 자리의 잔 꺾임(두 줄로 벌려 그리면 매듭처럼 꼬였다). 위치를 ±1.5칸 이동 평균(끝점은 그대로).
    for number, line in enumerate(centred):
        smooth = []
        for i in range(len(line)):
            r = min(6, i, len(line) - 1 - i)
            window = line[i - r:i + r + 1]
            smooth.append((sum(q[0] for q in window) / len(window), sum(q[1] for q in window) / len(window)))
        centred[number] = smooth
    # 갈라지는 끝을 옮겨진 본선에 다시 붙인다(마지막 2칸은 부드럽게).
    for k, end, host in joins:
        line = centred[k]
        tip = line[end]
        target = min(centred[host], key=lambda q: math.dist(q, tip))
        shift = (target[0] - tip[0], target[1] - tip[1])
        span = min(len(line) - 1, int(2 / TRACK_STEP))
        for s in range(span + 1):
            idx = s if end == 0 else len(line) - 1 - s
            f = 1 - s / (span + 1)
            line[idx] = (line[idx][0] + shift[0] * f, line[idx][1] + shift[1] * f)

    def simplify(pts, tol=0.03):
        if len(pts) < 3: return pts
        a, b = pts[0], pts[-1]
        dx, dy = b[0] - a[0], b[1] - a[1]
        d = math.hypot(dx, dy)
        far, at = 0.0, 0
        for i in range(1, len(pts) - 1):
            p = pts[i]
            e = abs(dx * (p[1] - a[1]) - dy * (p[0] - a[0])) / d if d > 0 else math.dist(p, a)
            if e > far: far, at = e, i
        if far <= tol: return [a, b]
        return simplify(pts[:at + 1], tol)[:-1] + simplify(pts[at:], tol)

    out = []
    for line in centred:   # 조각 안(가장자리 여유)만 — 나갔다 들어오면 토막
        run = []
        for p in line + [None]:
            if p is not None and TRACK_EDGE <= p[0] <= size - TRACK_EDGE and TRACK_EDGE <= p[1] <= size - TRACK_EDGE:
                run.append(p)
                continue
            if len(run) > 1 and (len(run) - 1) * TRACK_STEP >= TRACK_MIN:
                out.append([round(v, 3) for q in simplify(run) for v in q])
            run = []
    return out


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
    road_src, road_ways = [], set()   # 도로 줄마다 원본 길 id(roads와 같은 차례) · 도로 거르기를 지난 길 id — 새 칸 rk · rl · access용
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
            road_ways.add(el["id"])
            for run in line_runs(el.get("geometry") or []):
                roads.append({"c": cls, "cells": [v for c in run for v in c]})
                road_src.append(el["id"])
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
    park_polys = []   # (주차장 번호 — lots 차례 · 다층 · 건물 · 고리가 안 닫힌 것은 -1, 변 목록)
    for el in extra["elements"]:
        t = el.get("tags", {})
        if t.get("amenity") == "parking" or t.get("landuse") == "parking":
            if t.get("parking") in PARKING_SKIP: continue
            cells, _ = poly_cells(rings_of(el))
            parking.update(cells)
            ring = outer_ring(rings_of(el))
            if ring and t.get("parking") != "multi-storey" and "building" not in t:
                lots.append({"p": flat(ring)})
                park_polys.append((len(lots) - 1, segs_of([ring])))
            elif segs_of(rings_of(el)):
                park_polys.append((-1, segs_of(rings_of(el))))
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


    # ── 주차장에 딸린 길 · 진입 지점 · 보행 광장(2026-12-19 · 생성기 v8 재료) — 위에서 만든 것은 읽기만 한다(옛 칸이 안 바뀌게) ──
    def box_of(pts):
        return (min(q[0] for q in pts), min(q[1] for q in pts), max(q[0] for q in pts), max(q[1] for q in pts))

    def boxes_touch(a, b, pad=0.0):
        return a[0] <= b[2] + pad and b[0] <= a[2] + pad and a[1] <= b[3] + pad and b[1] <= a[3] + pad

    def in_tile(q):
        return 0 <= q[0] <= size and 0 <= q[1] <= size

    def cuts(a, b, segs):
        """선분 a → b가 다각형 변과 만나는 자리(0~1)."""
        out = []
        rx, ry = b[0] - a[0], b[1] - a[1]
        for (c, d) in segs:
            sx, sy = d[0] - c[0], d[1] - c[1]
            den = rx * sy - ry * sx
            if den == 0: continue
            qx, qy = c[0] - a[0], c[1] - a[1]
            t = (qx * sy - qy * sx) / den
            u = (qx * ry - qy * rx) / den
            if 0 <= t <= 1 and 0 <= u <= 1: out.append(t)
        return out

    def tile_cuts(a, b):
        out = []
        for axis in (0, 1):
            d = b[axis] - a[axis]
            if d == 0: continue
            for edge in (0.0, float(size)):
                t = (edge - a[axis]) / d
                if 0 < t < 1: out.append(t)
        return out

    def length_in(pts, segs=None):
        """꺾은선 중 조각 안에 든 길이(칸). segs를 주면 그 다각형 안에 든 부분만 — 변과 만나는 자리에서 잘라 토막 가운데로 판정한다(표본 간격 없음)."""
        total = 0.0
        for i in range(len(pts) - 1):
            a, b = pts[i], pts[i + 1]
            seg_len = math.hypot(b[0] - a[0], b[1] - a[1])
            if seg_len == 0: continue
            ts = sorted([0.0, 1.0] + tile_cuts(a, b) + (cuts(a, b, segs) if segs else []))
            for t0, t1 in zip(ts, ts[1:]):
                if t1 - t0 < 1e-12: continue
                tm = (t0 + t1) * .5
                x, y = a[0] + (b[0] - a[0]) * tm, a[1] + (b[1] - a[1]) * tm
                if in_tile((x, y)) and (segs is None or point_in(segs, x, y)): total += seg_len * (t1 - t0)
        return total

    def near_edge(segs, x, y, tol):
        for (ax, ay), (bx, by) in segs:
            dx, dy = bx - ax, by - ay
            dd = dx * dx + dy * dy
            t = 0.0 if dd == 0 else max(0.0, min(1.0, ((x - ax) * dx + (y - ay) * dy) / dd))
            if math.hypot(x - (ax + dx * t), y - (ay + dy * t)) <= tol: return True
        return False

    polys = [(lot, segs, box_of([q for sg in segs for q in sg])) for lot, segs in park_polys]

    def at_poly(k, q):
        """점이 주차장 다각형 k 안(외곽선 ±LOT_EDGE_TOL 포함)인가 — 0 아님 / 1 안 / 2 외곽선 위(안은 아님)."""
        lot, segs, pbox = polys[k]
        if not boxes_touch((q[0], q[1], q[0], q[1]), pbox, LOT_EDGE_TOL): return 0
        if point_in(segs, q[0], q[1]): return 1
        return 2 if near_edge(segs, q[0], q[1], LOT_EDGE_TOL) else 0

    ways = {}   # 원본의 highway 길(점 번호 · 조각 칸 좌표) — 만나는 점은 원본 한 파일 안의 점 번호로 가른다
    for el in els:
        t = el.get("tags", {})
        if el["type"] != "way" or "highway" not in t: continue
        g, nd = el.get("geometry") or [], el.get("nodes") or []
        if len(g) < 2 or len(g) != len(nd) or any(q is None for q in g): continue
        ways[el["id"]] = {"id": el["id"], "tags": t, "nodes": nd, "pts": [to_cell(q) for q in g], "lines": [], "kind": 0, "lot": -1}
    for i, wid in enumerate(road_src):
        if wid in ways: ways[wid]["lines"].append(i)

    note = {"edge_only": 0, "union_only": 0, "end_outside": 0}   # 가장자리 사례(요약 줄에 찍는다)
    for way in ways.values():
        if not way["lines"] or way["tags"]["highway"] != "service": continue
        way["kind"] = RK_SERVICE
        pts = way["pts"]
        wbox, length = box_of(pts), length_in(pts)
        near = [k for k in range(len(polys)) if boxes_touch(wbox, polys[k][2], LOT_EDGE_TOL)]
        best, best_len = None, 0.0
        for k in near:
            inside_len = length_in(pts, polys[k][1])
            if inside_len > best_len: best, best_len = k, inside_len
        if best is not None and length > 0 and best_len >= INSIDE_SHARE * length: way["kind"] |= RK_INSIDE
        elif len(near) > 1 and length > 0:
            union = [sg for k in near for sg in polys[k][1]]
            both = 0.0
            for i in range(len(pts) - 1):   # 다각형 여럿을 합쳐 재면 넘는가(기록만 — 비트는 「다각형 하나」 기준 그대로)
                a, b = pts[i], pts[i + 1]
                ts = sorted([0.0, 1.0] + tile_cuts(a, b) + cuts(a, b, union))
                for t0, t1 in zip(ts, ts[1:]):
                    tm = (t0 + t1) * .5
                    q = (a[0] + (b[0] - a[0]) * tm, a[1] + (b[1] - a[1]) * tm)
                    if in_tile(q) and any(point_in(polys[k][1], q[0], q[1]) for k in near): both += math.hypot(b[0] - a[0], b[1] - a[1]) * (t1 - t0)
            if both >= INSIDE_SHARE * length: note["union_only"] += 1
        end_poly, end_strict = None, False
        for q in (pts[0], pts[-1]):
            hits = [(at_poly(k, q), k) for k in near]
            hits = [(h, k) for h, k in hits if h]
            if not hits: continue
            if not in_tile(q):
                note["end_outside"] += 1
                continue
            hits.sort(key=lambda hk: (hk[0], polys[hk[1]][0] < 0, hk[1]))   # 안 > 외곽선 위 · 지상 주차장 먼저
            if hits[0][0] == 1: end_strict = True
            if end_poly is None or (hits[0][0] == 1 and polys[end_poly][0] < 0 <= polys[hits[0][1]][0]): end_poly = hits[0][1]
        if end_poly is not None:
            way["kind"] |= RK_ENDS
            if not end_strict: note["edge_only"] += 1
        owner = best if way["kind"] & RK_INSIDE else end_poly if way["kind"] & RK_ENDS else None
        if owner is not None: way["lot"] = polys[owner][0]
    road_kind = [ways[wid]["kind"] if wid in ways else 0 for wid in road_src]
    road_lot = [ways[wid]["lot"] if wid in ways else -1 for wid in road_src]

    # 진입 지점 — 주차장에 딸린 길(통로 · 진입로 · 위에서 비트 2 · 4가 선 길)이 공용 도로(도로 줄이 있고 비트 2 · 4가 없는 길)와 점을 나누는 자리.
    # 공용 도로의 점에서 길을 끊어 토막으로 보고, 공용이 아닌 점을 나누는 토막끼리 묶는다(길 건너편 주차장의 통로가 같은 교차점에 닿아도 한 묶음이 되지 않게).
    public_nodes = set()
    for way in ways.values():
        if way["lines"] and not (way["kind"] & (RK_INSIDE | RK_ENDS)): public_nodes.update(way["nodes"])

    def serves(way):
        t = way["tags"]
        if t["highway"] != "service" or t.get("tunnel") in ("yes", "building_passage") or t.get("area") == "yes": return False
        if way["id"] in road_ways: return bool(way["kind"] & (RK_INSIDE | RK_ENDS))
        return t.get("service") != "emergency_access" and t.get("access") != "no"   # 도로에서 뺀 통로 · 진입로 · 드라이브스루 · 사유 길(막힌 길 · 비상 통로는 뺀다)

    pieces = []   # (길, 첫 점 차례, 끝 점 차례) — 안쪽 점은 전부 공용이 아니다
    for way in ways.values():
        if not serves(way): continue
        nd, start = way["nodes"], 0
        for i in range(1, len(nd)):
            if nd[i] in public_nodes or i == len(nd) - 1:
                pieces.append((way, start, i))
                start = i
    group = list(range(len(pieces)))

    def find(i):
        while group[i] != i:
            group[i] = group[group[i]]
            i = group[i]
        return i

    seen_node = {}
    for i, (way, a, b) in enumerate(pieces):
        for nid in way["nodes"][a:b + 1]:
            if nid in public_nodes: continue
            if nid in seen_node: group[find(i)] = find(seen_node[nid])
            else: seen_node[nid] = i
    bundles = {}
    for i in range(len(pieces)): bundles.setdefault(find(i), []).append(i)

    def heading(pts):
        """첫 점에서 길을 따라 ACCESS_REACH만큼 간 자리로 향하는 단위 벡터(길이 0이면 None)."""
        left, at = ACCESS_REACH, pts[0]
        for i in range(len(pts) - 1):
            a, b = pts[i], pts[i + 1]
            d = math.hypot(b[0] - a[0], b[1] - a[1])
            if d >= left and d > 0:
                at = (a[0] + (b[0] - a[0]) * left / d, a[1] + (b[1] - a[1]) * left / d)
                break
            left -= d
            at = b
        dx, dy = at[0] - pts[0][0], at[1] - pts[0][1]
        d = math.hypot(dx, dy)
        return (dx / d, dy / d) if d > 1e-9 else None

    access, access_note = [], {"bundles": 0, "from_private": 0, "outside": 0}
    for root in sorted(bundles):
        members = [pieces[i] for i in bundles[root]]
        gates = []   # (x, y, dx, dy, 종류, 사유 · 드라이브스루 길인가)
        for (way, a, b) in members:
            pts, nd = way["pts"][a:b + 1], way["nodes"]
            kind = ACCESS_KIND.get(way["tags"].get("service"), "service")
            odd = way["id"] not in road_ways and kind == "service"
            for node, run in ((nd[a], pts), (nd[b], pts[::-1])):
                if node not in public_nodes: continue
                if not (0 <= run[0][0] < size and 0 <= run[0][1] < size):
                    access_note["outside"] += 1
                    continue
                h = heading(run)
                if h: gates.append((run[0][0], run[0][1], h[0], h[1], kind, odd))
        if not gates: continue
        bbox = box_of([q for (way, a, b) in members for q in way["pts"][a:b + 1]])
        served = []
        for k, (lot, segs, pbox) in enumerate(polys):
            if lot < 0 or not boxes_touch(bbox, pbox, LOT_EDGE_TOL): continue
            inside_len = sum(length_in(way["pts"][a:b + 1], segs) for (way, a, b) in members)
            ends = [way["pts"][i] for (way, a, b) in members for i in (a, b) if i in (0, len(way["nodes"]) - 1) and way["nodes"][i] not in public_nodes]
            if inside_len > LOT_MIN_INSIDE or any(in_tile(q) and at_poly(k, q) for q in ends): served.append(lot)
        if served: access_note["bundles"] += 1
        for lot in served:
            for (x, y, dx, dy, kind, odd) in gates:
                if any(e["l"] == lot and math.hypot(e["x"] - x, e["y"] - y) < ACCESS_MERGE for e in access): continue
                access.append({"l": lot, "x": round(x, 3), "y": round(y, 3), "dx": round(dx, 3), "dy": round(dy, 3), "k": kind})
                if odd: access_note["from_private"] += 1
    access.sort(key=lambda e: e["l"])   # 주차장 번호 차례(같은 번호 안에서는 찾은 차례 — 안정 정렬)

    # 보행 광장 — 넓이로 그린 보행자 길(highway=pedestrian · area=yes · 닫힌 길). place=square · leisure=plaza는 받은 태그에 없다.
    plazas, plaza_area = [], 0.0
    for el in els:
        t = el.get("tags", {})
        if el["type"] != "way" or t.get("highway") != "pedestrian" or t.get("area") != "yes": continue
        ring = outer_ring(rings_of(el))
        if not ring: continue
        cells, _ = poly_cells([ring])
        if not cells and not any(0 <= q[0] <= size and 0 <= q[1] <= size for q in ring): continue
        plazas.append({"p": flat(ring)})
        plaza_area += abs(sum(ring[i][0] * ring[i + 1][1] - ring[i + 1][0] * ring[i][1] for i in range(len(ring) - 1))) * .5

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
    # 새 칸은 맨 뒤에만 붙인다 — 옛 가공본의 바이트가 새 가공본의 앞부분 그대로다(닫는 중괄호만 뺀 것).
    out["rk"], out["rl"], out["access"], out["plaza"] = road_kind, road_lot, access, plazas
    # 선로 중심선(2026-12-23 · 생성기 v9) — 나란한 선을 가운데 한 묶음으로 합친 꺾은선(조각 칸 좌표).
    rail_lines = [[to_cell(p) for p in el["geometry"]] for el in els
                  if el["type"] == "way" and el.get("tags", {}).get("railway") in RAIL and el["tags"].get("tunnel") != "yes"
                  and el["tags"].get("usage") not in ("tourism",) and len(el.get("geometry") or []) >= 2]
    street = [[(c[k] + .5, c[k + 1] + .5) for k in range(0, len(c), 2)] for i, c in enumerate(r["cells"] for r in roads) if not road_kind[i] & (RK_INSIDE | RK_ENDS)]
    out["tracks"] = [{"p": t} for t in rail_tracks(rail_lines, size, street)]
    with open(dst, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, separators=(",", ":"))
    print(f"{tile_id}: 도로 {len(roads)}줄 · 철도 {len(rail)}칸 · 물 {len(water)}칸 · 건물 {len(buildings)} · 주차장 {len(parking)}칸 · 녹지 {len(green)}칸 · 외곽선 건물 {sum(1 for b in buildings if "p" in b)} · 주차장 외곽선 {len(lots)} · 열린 땅 {sum(1 for row in open_map for ch in row if ch != ".")}칸")
    flagged = [i for i, k in enumerate(road_kind) if k & (RK_INSIDE | RK_ENDS)]
    by_kind = {k: sum(1 for e in access if e["k"] == k) for k in ("aisle", "driveway", "service")}
    print(f"  주차장 길: service 줄 {sum(1 for k in road_kind if k & RK_SERVICE)} · 안(2) {sum(1 for k in road_kind if k & RK_INSIDE)} · 끝(4) {sum(1 for k in road_kind if k & RK_ENDS)} · 둘 중 하나 {len(flagged)}"
          f" · 주차장 다각형 {len(polys)}(지상 {len(lots)}) · 진입 지점 {len(access)}(통로 {by_kind['aisle']} · 진입로 {by_kind['driveway']} · 그 밖 {by_kind['service']})"
          f" · 진입 지점 있는 주차장 {len({e['l'] for e in access})}/{len(lots)} · 광장 {len(plazas)}곳 {plaza_area:.1f}칸²"
          f" · 가장자리: 끝점이 외곽선 위뿐 {note['edge_only']}길 · 여럿 합쳐야 50% {note['union_only']}길 · 조각 밖 끝점 {note['end_outside']}"
          f" · 사유 · 드라이브스루 길에서 온 진입 지점 {access_note['from_private']} · 조각 밖 만나는 점 {access_note['outside']}")


if __name__ == "__main__":
    main()
