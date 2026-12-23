using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v2(도시 다시 짓기 B1 · 2026-12-14) — 「실제 도시처럼」. 200×200 · 칸 20m는 그대로. v1(<c>StampCity</c>)은 옛 도시 저장이
    /// 그대로 쓴다.
    ///
    /// 순서: 숲 규칙 바탕(연료 밴드 · 고도) → 도시 평탄화 → 경사 → 숲 덩어리 · 하천 → (물 자리 기억) → 산지 도로(숲 규칙) →
    /// 도시 찍기: 순환도로(간선) · 도심을 가로지르는 완만한 곡선 간선 둘 → 본부 · 헬기장 자리 → 간격이 들쭉날쭉한 보조도로(물에서 끊김 ·
    /// 일부는 중간에 끊겨 T자) → 큰 블록의 골목 → 끊긴 도로 조각 정리 → 구역(도심 · 상가 띠 · 주거 · 공업 · 공원) → 차고 후보 6~8곳 →
    /// 건물(도로에 맞닿은 대지에만 · 정면이 도로) → 소화전(도로 16칸 간격 + 모자란 곳) → 땅 종류 · 교차로 · 신호.
    ///
    /// <b>모든 건물이 도로에 맞닿는다</b> — 그래서 도로에서 소방차 사거리(2칸) 안 · 시야가 생성 때 보장된다(검사 ②가 게임 함수로 다시 잰다).
    /// 다리 = 물 위를 지나는 도로 칸(시뮬은 지금도 도로로 쓴다 — <c>SetFuel</c>이 수면 표시를 지운다). 같은 시드면 같은 도시다.
    /// </summary>
    public partial class FireGrid
    {
        private static readonly Vector2Int[] Four = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        private void GenerateCityV2(System.Random rng)
        {
            if (!GenerateBaseFuel(rng)) return;
            GenerateElevation(rng);
            FlattenCity();
            ComputeSlopes();
            StampForestPatches(rng);
            StampRiver(rng);
            var waterBefore = new bool[cells.Length];
            for (int i = 0; i < cells.Length; i++) waterBefore[i] = cells[i].isWater;
            StampRoads(rng);
            City = new CityV2Builder(this, rng, waterBefore).Build();
            vehicleBlocked = null;
        }

        /// <summary>생성기 v2 한 번의 작업 공간(격자의 private 상태를 쓴다).</summary>
        private sealed partial class CityV2Builder
        {
            private readonly FireGrid g;
            private readonly SimConfig config;
            private readonly System.Random rng;
            private readonly bool[] waterBefore;
            private readonly int w, h, n, cx, cy;
            private readonly Vector2 center;
            private readonly float ring, radius, downtown;
            private readonly FuelType road, building, yard;

            private readonly byte[] cls, ground, zone;
            private readonly bool[] bridge, reserved, occupied, gap;
            private readonly byte[] fill;
            private readonly int version;
            private readonly List<RoadLine> lines = new();
            private readonly List<BuildingPlan> buildings = new();
            private readonly List<Vector2> helipadAnchors = new();
            private readonly List<Vector2Int> garageEntrances = new();
            private int[] blockId;
            private readonly List<List<int>> blocks = new();
            private Vector2Int headquarters;
            private RectInt headquartersLot;

            public CityV2Builder(FireGrid grid, System.Random random, bool[] water)
            {
                g = grid;
                config = grid.config;
                rng = random;
                waterBefore = water;
                w = grid.Width;
                h = grid.Height;
                n = w * h;
                cx = w / 2;
                cy = h / 2;
                center = new Vector2(w * .5f, h * .5f);
                ring = config.CityRadiusCells - 2f;
                radius = ring + .5f;
                downtown = config.CityV2DowntownRadiusCells;
                road = config.LinearFeatureFuel;
                building = config.BuildingFuel;
                yard = config.CityYardFuel;
                cls = new byte[n];
                ground = new byte[n];
                zone = new byte[n];
                bridge = new bool[n];
                reserved = new bool[n];
                occupied = new bool[n];
                gap = new bool[n];
                fill = new byte[n];
                version = grid.CityGenerator;
            }

            private float Dist(int x, int y) => Vector2.Distance(new Vector2(x + .5f, y + .5f), center);
            private bool InRing(int x, int y) => g.InBounds(x, y) && Dist(x, y) <= radius;
            private bool Water(int i) => g.cells[i].isWater;
            private bool IsCityRoad(int i) => cls[i] != (byte)RoadClass.None && cls[i] != (byte)RoadClass.Rural;

            public CityLayout Build()
            {
                ClearCity();
                StampRing();
                StampArterial(true);
                StampArterial(false);
                ReserveHeadquarters();
                ReserveHelipads();
                StampCollectors(true);
                StampCollectors(false);
                FindBlocks();
                if (version >= 3) SubdivideDeepBlocks(); else StampAlleys();
                PruneDisconnected();
                FindBlocks();
                AssignZones();
                ChooseGarages();
                PlaceBuildings();
                if (version >= 3) FillLeftovers();
                AssignVariants();
                List<Vector2Int> hydrants = PlaceHydrants(out int regular);
                MarkRuralRoads();
                PaintGround();
                List<Intersection> intersections = FindIntersections();
                return new CityLayout(version, center, downtown, radius, buildings, hydrants, null, helipadAnchors, w, h,
                    cls, bridge, ground, zone, lines, intersections, headquarters, headquartersLot, garageEntrances, regular, waterBefore, version >= 3 ? fill : null);
            }

            // ── 바탕 ───────────────────────────────────────────────

            /// <summary>순환도로 안을 마당으로 비운다(물은 남긴다 · 산지 도로도 안에서는 지운다).</summary>
            private void ClearCity()
            {
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        float d = Dist(x, y);
                        if (d > radius || Water(i) || yard == null) continue;
                        if (d > ring - .5f && g.IsRoad(x, y)) continue;   // 순환도로 띠의 산지 도로는 남긴다(순환도로와 이어지게)
                        g.SetFuel(x, y, yard);
                    }
            }

            /// <summary>도로 한 칸을 찍는다 — 등급은 높은 쪽을 남기고, 물 위였으면 다리.</summary>
            private void Stamp(RoadLine line, int x, int y)
            {
                int i = y * w + x;
                if (line.Cells.Count == 0 || line.Cells[^1] != new Vector2Int(x, y)) line.Cells.Add(new Vector2Int(x, y));
                if (waterBefore[i] || Water(i)) bridge[i] = true;
                g.SetFuel(x, y, road);
                if ((byte)line.Class > cls[i] || cls[i] == (byte)RoadClass.Rural) cls[i] = (byte)line.Class;
            }

            /// <summary>a에서 b로 4방향 계단으로 잇는다(대각선 한 칸은 x 먼저).</summary>
            private void StepTo(RoadLine line, Vector2Int from, Vector2Int to)
            {
                Vector2Int at = from;
                while (at != to)
                {
                    if (at.x != to.x) at.x += System.Math.Sign(to.x - at.x);
                    else at.y += System.Math.Sign(to.y - at.y);
                    if (g.InBounds(at.x, at.y)) Stamp(line, at.x, at.y);
                }
            }

            private void StampRing()
            {
                var line = new RoadLine { Class = RoadClass.Arterial, Loop = true };
                Vector2Int? last = null, first = null;
                int steps = Mathf.CeilToInt(ring * Mathf.PI * 2f * 3f);
                for (int s = 0; s <= steps; s++)
                {
                    float t = s / (float)steps * Mathf.PI * 2f;
                    var cell = new Vector2Int(Mathf.FloorToInt(center.x + Mathf.Cos(t) * ring), Mathf.FloorToInt(center.y + Mathf.Sin(t) * ring));
                    if (!g.InBounds(cell.x, cell.y)) continue;
                    if (last == null) { Stamp(line, cell.x, cell.y); first = cell; }
                    else if (cell != last.Value) StepTo(line, last.Value, cell);
                    last = cell;
                }
                if (first != null && last != null && last.Value != first.Value) StepTo(line, last.Value, first.Value);
                if (line.Cells.Count > 1 && line.Cells[^1] == line.Cells[0]) line.Cells.RemoveAt(line.Cells.Count - 1);
                lines.Add(line);
            }

            /// <summary>도심을 가로지르는 간선 — 지도 중심을 지나는 완만한 사인 곡선(진폭 3~5칸 · 주기 140~200칸). 순환도로에서 끝난다.</summary>
            private void StampArterial(bool eastWest)
            {
                var line = new RoadLine { Class = RoadClass.Arterial };
                float amplitude = 3f + (float)rng.NextDouble() * 2f;
                float period = 140f + (float)rng.NextDouble() * 60f;
                float phase = (float)rng.NextDouble() * Mathf.PI * 2f;
                int reach = Mathf.CeilToInt(ring) + 1;
                Vector2Int? last = null;
                for (int t = -reach; t <= reach; t++)
                {
                    float offset = amplitude * (Mathf.Sin(2f * Mathf.PI * t / period + phase) - Mathf.Sin(phase));
                    var cell = eastWest ? new Vector2Int(cx + t, cy + Mathf.RoundToInt(offset)) : new Vector2Int(cx + Mathf.RoundToInt(offset), cy + t);
                    if (!g.InBounds(cell.x, cell.y) || Dist(cell.x, cell.y) > ring + .5f)
                    {
                        if (last != null) break;   // 순환도로를 넘었다 — 끝
                        continue;
                    }
                    if (last == null) Stamp(line, cell.x, cell.y);
                    else StepTo(line, last.Value, cell);
                    last = cell;
                }
                ConnectEndsToRing(line);
                lines.Add(line);
            }

            /// <summary>줄 끝이 순환도로 근처(3칸 안)면 가장 가까운 순환도로 칸까지 4방향으로 잇는다 — 대각선으로만 닿는 끝을 없앤다.</summary>
            private void ConnectEndsToRing(RoadLine line)
            {
                if (line.Cells.Count == 0 || lines.Count == 0) return;
                RoadLine ringLine = lines[0];
                foreach (bool head in new[] { true, false })
                {
                    Vector2Int end = head ? line.Cells[0] : line.Cells[^1];
                    if (Dist(end.x, end.y) < ring - 2.5f) continue;
                    Vector2Int best = end;
                    int bestDistance = int.MaxValue;
                    foreach (Vector2Int c in ringLine.Cells)
                    {
                        int d = Mathf.Abs(c.x - end.x) + Mathf.Abs(c.y - end.y);
                        if (d < bestDistance) { bestDistance = d; best = c; }
                    }
                    if (bestDistance == 0 || bestDistance > 4) continue;
                    var link = new RoadLine { Class = line.Class };
                    link.Cells.Add(end);
                    StepTo(link, end, best);
                    if (head) { link.Cells.Reverse(); link.Cells.RemoveAt(link.Cells.Count - 1); line.Cells.InsertRange(0, link.Cells); }
                    else { link.Cells.RemoveAt(0); line.Cells.AddRange(link.Cells); }
                }
            }

            /// <summary>본부 — 동서 간선 위, 지도 중심 십자로에서 동쪽 3칸(도로 칸). 그 북쪽 2×2가 본부 건물 자리, 둘레 7×7에는 건물을 안 짓는다.</summary>
            private void ReserveHeadquarters()
            {
                RoadLine eastWest = lines[1];
                Vector2Int best = eastWest.Cells[0];
                float bestScore = float.MaxValue;
                foreach (Vector2Int cell in eastWest.Cells)
                {
                    float score = Mathf.Abs(cell.x - (cx + 3)) + Mathf.Abs(cell.y - cy) * .1f;
                    if (score < bestScore && g.InBounds(cell.x - 1, cell.y) && cls[cell.y * w + cell.x - 1] != 0 &&
                        g.InBounds(cell.x + 1, cell.y) && cls[cell.y * w + cell.x + 1] != 0) { best = cell; bestScore = score; }
                }
                headquarters = best;
                headquartersLot = new RectInt(best.x, best.y + 1, 2, 2);
                // 대지(2×2)와 그 둘레 한 칸만 비운다(2026-12-14 캡처 뒤 — 옛 7×7을 비우니 본부 둘레만 빈 회색 땅이 됐다).
                for (int y = best.y + 1; y <= best.y + 3; y++)
                    for (int x = best.x - 1; x <= best.x + 2; x++)
                        if (g.InBounds(x, y)) reserved[y * w + x] = true;
            }

            /// <summary>헬기장 자리(v1과 같은 세 방향) — 순환도로 안쪽 가장자리에 12×12를 비워 둔다.</summary>
            private void ReserveHelipads()
            {
                const int lot = 12;
                foreach (Vector2 anchor in new[] { new Vector2(.23f, .68f), new Vector2(.52f, .27f), new Vector2(.77f, .44f) })
                {
                    Vector2 direction = (new Vector2(w * anchor.x, h * anchor.y) - center).normalized;
                    float baseAngle = Mathf.Atan2(direction.y, direction.x);
                    bool placed = false;
                    foreach (float offset in new[] { 0f, 8f, -8f, 16f, -16f, 24f, -24f, 32f, -32f, 40f, -40f })
                    {
                        float angle = baseAngle + offset * Mathf.Deg2Rad;
                        Vector2 lotCenter = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (ring - lot * .75f - 1f);
                        var area = new RectInt(Mathf.RoundToInt(lotCenter.x) - lot / 2, Mathf.RoundToInt(lotCenter.y) - lot / 2, lot, lot);
                        bool free = true;
                        foreach (Vector2Int c in area.allPositionsWithin)
                        {
                            int i = c.y * w + c.x;
                            if (!InRing(c.x, c.y) || Water(i) || cls[i] != 0 || reserved[i]) { free = false; break; }
                        }
                        if (!free) continue;
                        foreach (Vector2Int c in area.allPositionsWithin) reserved[c.y * w + c.x] = true;
                        helipadAnchors.Add(area.center);
                        placed = true;
                        break;
                    }
                    if (!placed) helipadAnchors.Add(center + direction * (radius + 6f));
                }
            }

            /// <summary>
            /// 보조도로 — 축에 나란한 줄을 들쭉날쭉한 간격으로(도심은 촘촘히). 물 · 본부 · 헬기장 자리에서 끊고, 긴 줄 몇은 중간을 비워 T자를 만든다.
            /// </summary>
            private void StampCollectors(bool horizontal)
            {
                var offsets = new List<int>();
                foreach (int sign in new[] { 1, -1 })
                {
                    int d = 0;
                    while (true)
                    {
                        bool dense = d < downtown;
                        // 동서 줄(horizontal)은 블록의 짧은 변 — 길 양쪽 집 한 줄씩과 뒷마당. 남북 줄은 긴 변.
                        int min = dense ? config.CityV2DowntownSpacingMin : horizontal ? config.CityV2StreetSpacingMin : config.CityV2CollectorSpacingMin;
                        int max = dense ? config.CityV2DowntownSpacingMax : horizontal ? config.CityV2StreetSpacingMax : config.CityV2CollectorSpacingMax;
                        // v3 — 동서 줄 사이(블록 깊이)는 최대 5칸: 간격 = 깊이 + 길 한 칸.
                        if (version >= 3 && horizontal) { max = Mathf.Min(max, config.CityV3MaxBlockDepthCells + 1); min = Mathf.Min(min, max); }
                        d += rng.Next(min, max + 1);
                        if (d > ring - 4f) break;
                        offsets.Add(sign * d);
                    }
                }
                foreach (int offset in offsets)
                {
                    float chord = Mathf.Sqrt(Mathf.Max(0f, ring * ring - offset * offset));
                    int from = Mathf.FloorToInt(-chord) - 1, to = Mathf.CeilToInt(chord) + 1;
                    int gapStart = int.MaxValue, gapEnd = int.MinValue;
                    if (chord * 2f > 40f && Mathf.Abs(offset) > downtown && rng.NextDouble() < .35)
                    {
                        int length = rng.Next(8, 19);
                        gapStart = rng.Next(from + 6, Mathf.Max(from + 7, to - 6 - length));
                        gapEnd = gapStart + length;
                    }
                    RoadLine line = null;
                    for (int t = from; t <= to; t++)
                    {
                        int x = horizontal ? cx + t : cx + offset, y = horizontal ? cy + offset : cy + t;
                        bool stop = !g.InBounds(x, y) || Dist(x, y) > ring + .5f || (t >= gapStart && t < gapEnd);
                        int i = g.InBounds(x, y) ? y * w + x : -1;
                        if (!stop && reserved[i] && cls[i] == 0) stop = true;
                        // 물 — 좁은 물(하천 · 5칸 이하)은 다리로 건너고, 넓은 물이나 건넌 끝이 도시 밖 · 예약 자리면 끊는다.
                        if (!stop && Water(i) && cls[i] == 0 && line != null && line.Cells.Count >= 2)
                        {
                            int span = 0;
                            int ax = x, ay = y;
                            while (g.InBounds(ax, ay) && Water(ay * w + ax) && span <= 6)
                            {
                                span++;
                                if (horizontal) ax++; else ay++;
                            }
                            bool landsOk = span <= 5 && g.InBounds(ax, ay) && Dist(ax, ay) <= ring - .5f && !reserved[ay * w + ax];
                            if (!landsOk) stop = true;
                        }
                        else if (!stop && Water(i) && cls[i] == 0) stop = true;
                        if (stop)
                        {
                            Finish(ref line);
                            continue;
                        }
                        line ??= new RoadLine { Class = RoadClass.Collector };
                        Stamp(line, x, y);
                    }
                    Finish(ref line);
                }
            }

            private void Finish(ref RoadLine line)
            {
                if (line != null && line.Cells.Count >= 3) { ConnectEndsToRing(line); lines.Add(line); }
                else if (line != null)
                    foreach (Vector2Int c in line.Cells)
                    {
                        int i = c.y * w + c.x;
                        if (cls[i] == (byte)line.Class && !OnOtherLine(c, line)) Unstamp(c);
                    }
                line = null;
            }

            private bool OnOtherLine(Vector2Int cell, RoadLine except)
            {
                foreach (RoadLine other in lines)
                    if (other != except && other.Cells.Contains(cell)) return true;
                return false;
            }

            private void Unstamp(Vector2Int c)
            {
                int i = c.y * w + c.x;
                cls[i] = 0;
                if (waterBefore[i]) { g.SetFuel(c.x, c.y, road); g.cells[i].isWater = true; bridge[i] = false; }
                else if (yard != null) g.SetFuel(c.x, c.y, yard);
            }

            // ── 블록 · 골목 ─────────────────────────────────────────

            /// <summary>블록 = 순환도로 안의 도로 · 물 · 예약 자리가 아닌 칸이 4방향으로 이어진 덩어리.</summary>
            private void FindBlocks()
            {
                blockId = new int[n];
                for (int i = 0; i < n; i++) blockId[i] = -1;
                blocks.Clear();
                var queue = new Queue<int>();
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int start = y * w + x;
                        if (blockId[start] >= 0 || !BlockCell(x, y)) continue;
                        var members = new List<int>();
                        blockId[start] = blocks.Count;
                        queue.Enqueue(start);
                        while (queue.Count > 0)
                        {
                            int i = queue.Dequeue();
                            members.Add(i);
                            int px = i % w, py = i / w;
                            foreach (Vector2Int d in Four)
                            {
                                int nx = px + d.x, ny = py + d.y;
                                if (!g.InBounds(nx, ny)) continue;
                                int j = ny * w + nx;
                                if (blockId[j] >= 0 || !BlockCell(nx, ny)) continue;
                                blockId[j] = blocks.Count;
                                queue.Enqueue(j);
                            }
                        }
                        blocks.Add(members);
                    }
            }

            private bool BlockCell(int x, int y)
            {
                int i = y * w + x;
                return (version >= 4 ? area.Contains(new Vector2Int(x, y)) : Dist(x, y) <= ring - .5f) && cls[i] == 0 && !Water(i) && !reserved[i];
            }

            private RectInt Bounds(List<int> members)
            {
                int x0 = w, y0 = h, x1 = -1, y1 = -1;
                foreach (int i in members) { int x = i % w, y = i / w; x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y); }
                return new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            }

            /// <summary>한 변이 문턱 이상인 블록 가운데로 골목 하나(긴 쪽을 가른다). 블록 밖 도로에서 시작해 반대쪽 도로에서 끝난다.</summary>
            private void StampAlleys()
            {
                int min = config.CityV2AlleyMinBlockCells;
                for (int b = 0; b < blocks.Count; b++)
                {
                    RectInt box = Bounds(blocks[b]);
                    bool vertical = box.width >= box.height;
                    if (Mathf.Max(box.width, box.height) < min || Mathf.Min(box.width, box.height) < 5) continue;
                    int across = vertical ? box.xMin + box.width / 2 : box.yMin + box.height / 2;
                    var line = new RoadLine { Class = RoadClass.Alley };
                    int length = vertical ? box.height : box.width;
                    for (int t = -1; t <= length; t++)
                    {
                        int x = vertical ? across : box.xMin + t, y = vertical ? box.yMin + t : across;
                        if (!g.InBounds(x, y)) continue;
                        int i = y * w + x;
                        bool inBlock = blockId[i] == b;
                        bool endRoad = !inBlock && cls[i] != 0 && (t == -1 || t == length);
                        if (inBlock) Stamp(line, x, y);
                        else if (endRoad && line.Cells.Count > 0) { line.Cells.Add(new Vector2Int(x, y)); }
                        else if (endRoad) line.Cells.Add(new Vector2Int(x, y));
                        else if (line.Cells.Count > 0 && !inBlock) break;
                    }
                    if (line.Cells.Count >= 4) lines.Add(line);
                    else foreach (Vector2Int c in line.Cells) if (cls[c.y * w + c.x] == (byte)RoadClass.Alley) Unstamp(c);
                }
            }

            /// <summary>
            /// 생성기 v3 — 블록 깊이를 최대 <see cref="SimConfig.CityV3MaxBlockDepthCells"/>칸으로 가른다. 길에서 (깊이 + 1) / 2칸보다 먼 칸이 있는 블록은 그 칸을 지나는
            /// 골목(도로 → 도로)을 짧은 쪽으로 낸다 — 간선이 굽어 두 줄 사이가 벌어진 자리가 이렇게 메워진다. 골목을 못 내는 블록(물 · 예약 자리에 막힘)은 그대로 둔다.
            /// </summary>
            private void SubdivideDeepBlocks()
            {
                int limit = (config.CityV3MaxBlockDepthCells + 1) / 2;
                var skip = new HashSet<int>();
                for (int pass = 0; pass < 600; pass++)
                {
                    FindBlocks();
                    int[] distance = BlockRoadDistances();
                    int deepest = -1, deepestDistance = limit;
                    for (int i = 0; i < n; i++)
                        if (distance[i] > deepestDistance && !skip.Contains(i)) { deepest = i; deepestDistance = distance[i]; }
                    if (deepest < 0) break;
                    if (TryCutAlley(deepest)) continue;
                    foreach (int i in blocks[blockId[deepest]]) skip.Add(i);
                }
            }

            /// <summary>블록 칸마다 가장 가까운 도시 도로까지 칸 수(도로 바로 옆 = 1 · 블록 안에서만 센다). 도로에 닿지 않는 블록 칸은 0.</summary>
            private int[] BlockRoadDistances()
            {
                var distance = new int[n];
                var queue = new Queue<int>();
                for (int i = 0; i < n; i++)
                {
                    if (blockId[i] < 0) continue;
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny) || !IsCityRoad(ny * w + nx)) continue;
                        distance[i] = 1;
                        queue.Enqueue(i);
                        break;
                    }
                }
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (blockId[j] < 0 || distance[j] != 0) continue;
                        distance[j] = distance[i] + 1;
                        queue.Enqueue(j);
                    }
                }
                return distance;
            }

            /// <summary>
            /// 칸 c를 지나는 골목을 낸다 — 동서 · 남북 중 양 끝이 도시 도로(다리 아님)에 닿는 쪽(짧은 쪽 먼저). 둘 다 안 되면 한 끝만 도로에 닿고 반대쪽이 물 · 순환도로 밖 · 예약 자리에
            /// 막힌 막다른 골목(강가 블록 — 신호 없는 막다른 길)을 짧은 쪽으로 낸다. 못 내면 false.
            /// </summary>
            private bool TryCutAlley(int cell)
            {
                int b = blockId[cell];
                var origin = new Vector2Int(cell % w, cell / w);
                List<Vector2Int> through = null, deadEnd = null;
                foreach (Vector2Int axis in new[] { Vector2Int.right, Vector2Int.up })
                {
                    var sides = new List<Vector2Int>[2];
                    var reachesRoad = new bool[2];
                    for (int s2 = 0; s2 < 2; s2++)
                    {
                        int sign = s2 == 0 ? -1 : 1;
                        var side = new List<Vector2Int>();
                        Vector2Int p = origin + axis * sign;
                        while (g.InBounds(p.x, p.y) && blockId[p.y * w + p.x] == b) { side.Add(p); p += axis * sign; }
                        reachesRoad[s2] = g.InBounds(p.x, p.y) && IsCityRoad(p.y * w + p.x) && !bridge[p.y * w + p.x];
                        if (reachesRoad[s2]) side.Add(p);   // 끝 도로 칸
                        sides[s2] = side;
                    }
                    List<Vector2Int> Build(int roadSide)
                    {
                        // roadSide 쪽 끝 도로 칸에서 시작해 칸 c를 지나 반대쪽 블록 끝까지.
                        var run = new List<Vector2Int>();
                        List<Vector2Int> first = new(sides[roadSide]); first.Reverse();
                        run.AddRange(first);
                        run.Add(origin);
                        run.AddRange(sides[1 - roadSide]);
                        return run;
                    }
                    if (reachesRoad[0] && reachesRoad[1])
                    {
                        List<Vector2Int> run = Build(0);
                        if (through == null || run.Count < through.Count) through = run;
                    }
                    else if (reachesRoad[0] || reachesRoad[1])
                    {
                        List<Vector2Int> run = Build(reachesRoad[0] ? 0 : 1);
                        if (deadEnd == null || run.Count < deadEnd.Count) deadEnd = run;
                    }
                }
                List<Vector2Int> best = through ?? deadEnd;
                if (best == null) return false;
                var line = new RoadLine { Class = RoadClass.Alley };
                foreach (Vector2Int c in best)
                {
                    if (blockId[c.y * w + c.x] == b) Stamp(line, c.x, c.y);
                    else line.Cells.Add(c);
                }
                lines.Add(line);
                return true;
            }
            /// <summary>
            /// 생성기 v3 — 건물 뒤에 남은 빈 땅(어느 건물에서도 한 칸 넘게 떨어진 칸)을 용도로 채운다. 이어진 덩어리가 크면 소공원, 도심 · 상가 · 아파트 · 공업은 주차장,
            /// 작은 도심 땅은 광장(포장 + 가로수), 주택가 · 작은 땅은 가까운 집의 마당. 건물 한 칸 안쪽(마당 · 좁은 틈)은 그대로 둔다. 본부 · 차고 · 헬기장 자리는 예약으로 적는다.
            /// </summary>
            private void FillLeftovers()
            {
                var near = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    if (!occupied[i]) continue;
                    int px = i % w, py = i / w;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                            if (g.InBounds(px + dx, py + dy)) near[(py + dy) * w + px + dx] = true;
                }
                bool Free(int i) => blockId[i] >= 0 && !occupied[i] && !reserved[i] && !near[i];
                for (int i = 0; i < n; i++)
                    if (reserved[i] && !occupied[i] && !IsCityRoad(i) && !Water(i) && Dist(i % w, i / w) <= radius) fill[i] = (byte)CityFill.Reserved;
                var queue = new Queue<int>();
                var component = new List<int>();
                int parkMin = config.CityV3PocketParkMinCells, parkingMin = config.CityV3ParkingMinCells;
                for (int start = 0; start < n; start++)
                {
                    if (!Free(start) || fill[start] != 0) continue;
                    int b = blockId[start];
                    BlockKind kind = kinds[b];
                    if (kind == BlockKind.Park) continue;
                    component.Clear();
                    fill[start] = (byte)CityFill.Yard;   // 임시 표시(다시 안 들어오게)
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        int i = queue.Dequeue();
                        component.Add(i);
                        int px = i % w, py = i / w;
                        foreach (Vector2Int d in Four)
                        {
                            int nx = px + d.x, ny = py + d.y;
                            if (!g.InBounds(nx, ny)) continue;
                            int j = ny * w + nx;
                            if (!Free(j) || fill[j] != 0 || blockId[j] != b) continue;
                            fill[j] = (byte)CityFill.Yard;
                            queue.Enqueue(j);
                        }
                    }
                    bool urban = kind is BlockKind.Downtown or BlockKind.Commercial;
                    CityFill use;
                    if (kind == BlockKind.Industrial) use = component.Count >= parkingMin ? CityFill.Parking : CityFill.Yard;
                    else if (component.Count >= parkMin) use = CityFill.PocketPark;
                    else if (urban) use = component.Count >= parkingMin ? CityFill.Parking : CityFill.Plaza;
                    else if (kind == BlockKind.Apartments && component.Count >= parkingMin) use = CityFill.Parking;
                    else use = CityFill.Yard;
                    foreach (int i in component) fill[i] = (byte)use;
                }
            }
            /// <summary>본부에서 도로로 닿지 않는 도시 도로 조각을 지운다(물에서 끊긴 짧은 토막 등).</summary>
            private void PruneDisconnected()
            {
                var reach = new bool[n];
                var queue = new Queue<int>();
                int start = headquarters.y * w + headquarters.x;
                reach[start] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (reach[j] || !IsCityRoad(j)) continue;
                        reach[j] = true;
                        queue.Enqueue(j);
                    }
                }
                for (int k = lines.Count - 1; k >= 0; k--)
                {
                    RoadLine line = lines[k];
                    if (line.Cells.Exists(c => reach[c.y * w + c.x])) continue;
                    foreach (Vector2Int c in line.Cells) if (!reach[c.y * w + c.x] && !OnOtherLine(c, line)) Unstamp(c);
                    lines.RemoveAt(k);
                }
            }

            // ── 구역 ───────────────────────────────────────────────

            private enum BlockKind { Residential, Downtown, Commercial, Industrial, Park, Apartments }
            private BlockKind[] kinds;

            private void AssignZones()
            {
                // 물에서의 거리(칸 · 4방향 너비 우선 · 상한 있음).
                var waterDistance = new int[n];
                var queue = new Queue<int>();
                for (int i = 0; i < n; i++)
                {
                    waterDistance[i] = int.MaxValue;
                    if (waterBefore[i]) { waterDistance[i] = 0; queue.Enqueue(i); }
                }
                int limit = config.CityV2IndustrialRiverCells;
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    if (waterDistance[i] >= limit) continue;
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (waterDistance[j] <= waterDistance[i] + 1) continue;
                        waterDistance[j] = waterDistance[i] + 1;
                        queue.Enqueue(j);
                    }
                }
                // 공업 지대 — 강변의 바깥쪽 한 토막(북 · 남 중 하나). 도시를 강이 안 지나면 바깥 한 방향 부채꼴.
                bool riverInCity = false;
                for (int i = 0; i < n && !riverInCity; i++) riverInCity = waterBefore[i] && Dist(i % w, i / w) <= ring;
                int side = rng.NextDouble() < .5 ? 1 : -1;
                float sectorAngle = (float)rng.NextDouble() * Mathf.PI * 2f;

                kinds = new BlockKind[blocks.Count];
                for (int b = 0; b < blocks.Count; b++)
                {
                    List<int> members = blocks[b];
                    Vector2 mean = Vector2.zero;
                    int industrial = 0, nearArterial = 0;
                    foreach (int i in members)
                    {
                        int x = i % w, y = i / w;
                        mean += new Vector2(x + .5f, y + .5f);
                        float d = Dist(x, y);
                        bool outer = d >= ring * .5f;
                        bool inSector = riverInCity
                            ? waterDistance[i] <= limit && System.Math.Sign(y - cy) == side
                            : Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(y - cy, x - cx) * Mathf.Rad2Deg, sectorAngle * Mathf.Rad2Deg)) <= 35f && d >= ring * .6f;
                        if (outer && inSector) industrial++;
                        if (TouchesClass(x, y, RoadClass.Arterial)) nearArterial++;
                    }
                    mean /= members.Count;
                    float distance = Vector2.Distance(mean, center);
                    BlockKind kind;
                    if (distance <= downtown) kind = BlockKind.Downtown;
                    else if (industrial * 2 > members.Count) kind = BlockKind.Industrial;
                    else if (members.Count < 6 || rng.NextDouble() < config.CityV2ParkBlockFraction) kind = BlockKind.Park;
                    else if (Bounds(members) is { width: >= 4, height: >= 4 } && rng.NextDouble() < config.CityV2ApartmentBlockFraction) kind = BlockKind.Apartments;
                    else kind = nearArterial * 3 > members.Count ? BlockKind.Commercial : BlockKind.Residential;
                    kinds[b] = kind;
                    CityZone z = kind switch
                    {
                        BlockKind.Downtown => CityZone.Downtown,
                        BlockKind.Industrial => CityZone.Industrial,
                        BlockKind.Park => CityZone.Park,
                        BlockKind.Commercial => CityZone.Commercial,
                        _ => CityZone.Residential,
                    };
                    foreach (int i in members) zone[i] = (byte)z;
                    if (kind is not (BlockKind.Residential or BlockKind.Apartments)) continue;
                    // 상가 띠 — 간선에서 2칸 안의 주거 칸은 상가(간선 쪽 건물이 1층 상가 · 주상복합이 된다).
                    foreach (int i in members)
                        if (NearClass(i % w, i / w, RoadClass.Arterial, 2)) zone[i] = (byte)CityZone.Commercial;
                }
                // 도로 · 예약 자리의 구역은 가장 가까운 거리 규칙(도심 반지름 안이면 도심, 아니면 주거).
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (blockId[i] >= 0) continue;
                        float d = Dist(x, y);
                        zone[i] = (byte)(d > radius ? CityZone.Forest : d <= downtown ? CityZone.Downtown : CityZone.Residential);
                    }
            }

            private bool NearClass(int x, int y, RoadClass roadClass, int within)
            {
                for (int dy = -within; dy <= within; dy++)
                    for (int dx = -within; dx <= within; dx++)
                        if (g.InBounds(x + dx, y + dy) && cls[(y + dy) * w + x + dx] == (byte)roadClass) return true;
                return false;
            }

            private bool TouchesClass(int x, int y, RoadClass roadClass)
            {
                foreach (Vector2Int d in Four)
                {
                    int nx = x + d.x, ny = y + d.y;
                    if (g.InBounds(nx, ny) && cls[ny * w + nx] == (byte)roadClass) return true;
                }
                return false;
            }

            // ── 차고 후보 ───────────────────────────────────────────

            /// <summary>
            /// 차고형 소방서 후보 — 동서 도로 칸(좌우가 도로 · 위아래는 아님 · 다리 · 골목 아님 · 도시 반지름의 30~92%) 중 북쪽 3×2가 비어 있는 곳.
            /// 본부와 이미 고른 후보에서 도로 거리가 가장 먼 건물 앞 도로 칸을 찾고, 거기서 도로로 가장 가까운 후보를 고른다(욕심쟁이 k-중심).
            /// 「이미 고른 곳에서 가장 먼 후보」로 고르면 끊긴 도로 때문에 바로 옆 칸이 뽑히거나(도로 거리) 가장자리에만 몰렸다(직선 거리).
            /// 북쪽 3×2를 차고 자리로 비워 둔다(차고는 남쪽 도로를 본다 — FireStation.GarageFront).
            /// </summary>
            private void ChooseGarages()
            {
                var candidates = new List<Vector2Int>();
                for (int y = 1; y < h - 3; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (!IsCityRoad(i) || bridge[i] || cls[i] == (byte)RoadClass.Alley) continue;
                        if (!IsCityRoad(i - 1) || !IsCityRoad(i + 1) || IsCityRoad(i + w) || IsCityRoad(i - w)) continue;
                        if (version >= 4)
                        {
                            if (!GarageLotOkV4(x, y)) continue;
                        }
                        else
                        {
                            float d = Dist(x, y);
                            if (d < ring * .3f || d > ring * .92f) continue;
                        }
                        if (!LotFree(new RectInt(x - 1, y + 1, 3, 2))) continue;
                        candidates.Add(new Vector2Int(x, y));
                    }
                // 가장 덜 덮인 건물 앞 도로 칸에서 도로 거리가 가장 가까운 후보를 차례로 고른다(욕심쟁이 k-중심 — 본부와 고른 후보가
                // 덮지 못한 곳을 메운다). 그다음 고른 곳마다 둘레 12칸 안 후보로 옮겨 가장 먼 건물까지 거리가 줄면 옮긴다(두 바퀴).
                // 본부에서 도로로 닿지 않는 후보는 뺀다.
                int[] reach = RoadDistances(new List<int> { headquarters.y * w + headquarters.x });
                candidates.RemoveAll(c => reach[c.y * w + c.x] == int.MaxValue);
                var frontSet = new HashSet<int>();
                foreach (List<int> block in blocks)
                    foreach (int i in block)
                        if (Frontage(i, out Vector2Int facing)) frontSet.Add((i / w + facing.y) * w + i % w + facing.x);
                var fronts = new List<int>(frontSet);
                fronts.Sort();
                // 2026-12-23 — v9는 첫 결과가 50칸 기준을 못 맞추면 출발점을 바꿔 최대 다섯 번 더 고르고 (초과량, 최대 거리)가 가장 작은 것을 쓴다(건널목 도로가 더해져
                // 욕심쟁이가 다른 봉우리에서 멈췄다). v8 이하는 r = 0 한 번뿐이라 그대로다.
                List<Vector2Int> picked = null;
                long pickedExcess = long.MaxValue;
                int pickedMax = int.MaxValue;
                for (int r = 0; r < (version >= 9 ? 6 : 1) && (picked == null || pickedExcess > 0); r++)
                {
                    var chosen = new List<Vector2Int>();
                    // v9 — 다시 시작(r ≥ 1)은 첫 자리를 후보 목록의 r/6 자리로 두고 나머지를 욕심쟁이로 채운다.
                    if (r > 0 && candidates.Count > 0) chosen.Add(candidates[r * candidates.Count / 6 % candidates.Count]);
                    for (int k = chosen.Count; k < config.CityV2GarageCount; k++)
                    {
                        int[] covered = CoverDistances(chosen);
                        int worst = -1, worstDistance = -1;
                        foreach (int f in fronts)
                            if (covered[f] != int.MaxValue && covered[f] > worstDistance) { worst = f; worstDistance = covered[f]; }
                        if (worst < 0) break;
                        int[] fromWorst = RoadDistances(new List<int> { worst });
                        int best = -1, bestDistance = int.MaxValue;
                        for (int c = 0; c < candidates.Count; c++)
                        {
                            int d = fromWorst[candidates[c].y * w + candidates[c].x];
                            if (d >= bestDistance || Overlaps(candidates[c], chosen, -1)) continue;
                            best = c;
                            bestDistance = d;
                        }
                        if (best < 0) break;
                        chosen.Add(candidates[best]);
                    }
                    int current = MaxCover(chosen, fronts);
                    // v4(OSM 사각 도시 · 2026-12-18)는 강 · 막다른 길로 도로가 돌아가므로 더 넓게(±30칸) · 더 여러 번(4바퀴) 옮겨 본다(지도 전체로 넓혀도 57칸 그대로 · 생성 5.7초라 안 씀). v2 · v3는 그대로(±12칸 · 두 바퀴).
                    int rounds = version >= 4 ? 4 : 2, window = version >= 4 ? 30 : 12;
                    // v9(2026-12-23) — 가장 먼 거리만 보면 평평한 자리에서 멈춰 50칸 기준을 못 맞췄다(건널목 · 철길 칸으로 후보가 달라져서). 기준 초과량 합이 줄면 옮긴다.
                    long excessNow = 0;
                    if (version >= 9) { MaxCover(chosen, fronts); excessNow = ExcessCover(fronts, config.CityV2GarageMaxRoadCells); }
                    for (int round = 0; round < rounds; round++)
                        for (int j = 0; j < chosen.Count; j++)
                        {
                            Vector2Int original = chosen[j];
                            foreach (Vector2Int c in candidates)
                            {
                                if (Mathf.Abs(c.x - original.x) > window || Mathf.Abs(c.y - original.y) > window || Overlaps(c, chosen, j)) continue;
                                Vector2Int keep = chosen[j];
                                chosen[j] = c;
                                int m = MaxCover(chosen, fronts);
                                long excess = version >= 9 ? ExcessCover(fronts, config.CityV2GarageMaxRoadCells) : 0;
                                if (version >= 9 ? excess < excessNow || (excess == excessNow && m < current) : m < current) { current = m; excessNow = excess; }
                                else chosen[j] = keep;
                            }
                        }
                    // v4 교환(2026-12-18 결정): 그래도 가장 먼 건물이 기준(CityV2GarageMaxRoadCells · 50칸)을 넘으면, 가장 먼 건물 앞 도로에서 가까운 후보 자리와
                    // 지금 후보 하나를 맞바꿔 가장 먼 거리가 줄면 바꾼다(④ 교외 막다른 길 동네). 후보 수는 그대로라 도시 전체에 고루 퍼진 채다.
                    if (version >= 4 && r == 0)   // 다시 시작(v9)은 맞바꾸기 없이(한 번이 5초 안팎 — 옮겨보기만으로 기준을 맞춘다)
                        for (int swap = 0; swap < 24 && current > config.CityV2GarageMaxRoadCells; swap++)
                        {
                            int[] covered = CoverDistances(chosen);
                            int worst = -1, worstDistance = -1;
                            foreach (int f in fronts)
                                if (covered[f] != int.MaxValue && covered[f] > worstDistance) { worst = f; worstDistance = covered[f]; }
                            if (worst < 0) break;
                            int[] fromWorst = RoadDistances(new List<int> { worst });
                            var near = candidates.Where(c => fromWorst[c.y * w + c.x] != int.MaxValue).OrderBy(c => fromWorst[c.y * w + c.x]).ThenBy(c => c.y).ThenBy(c => c.x).Take(100).ToList();
                            MaxCover(chosen, fronts);
                            long bestExcess = ExcessCover(fronts, config.CityV2GarageMaxRoadCells);
                            int bestMax = current, bestJ = -1;
                            Vector2Int bestC = default;
                            foreach (Vector2Int c in near)
                                for (int j = 0; j < chosen.Count; j++)
                                {
                                    if (Overlaps(c, chosen, j)) continue;
                                    Vector2Int keep = chosen[j];
                                    chosen[j] = c;
                                    int m = MaxCover(chosen, fronts);
                                    long excess = ExcessCover(fronts, config.CityV2GarageMaxRoadCells);
                                    chosen[j] = keep;
                                    if (excess < bestExcess || (excess == bestExcess && m < bestMax)) { bestExcess = excess; bestMax = m; bestJ = j; bestC = c; }
                                }
                            if (bestJ < 0) break;
                            chosen[bestJ] = bestC;
                            current = bestMax;
                        }
                    MaxCover(chosen, fronts);
                    long score = ExcessCover(fronts, config.CityV2GarageMaxRoadCells);
                    int max = MaxCover(chosen, fronts);
                    if (picked == null || score < pickedExcess || (score == pickedExcess && max < pickedMax)) { picked = chosen; pickedExcess = score; pickedMax = max; }
                }
                foreach (Vector2Int entrance in picked)
                {
                    garageEntrances.Add(entrance);
                    foreach (Vector2Int c in new RectInt(entrance.x - 1, entrance.y + 1, 3, 2).allPositionsWithin) reserved[c.y * w + c.x] = true;
                }
            }

            /// <summary>방금 MaxCover가 채운 거리에서 기준을 넘는 건물 앞 칸의 초과량 합(0이면 모두 기준 안).</summary>
            private long ExcessCover(List<int> fronts, int limit)
            {
                long sum = 0;
                foreach (int f in fronts)
                    if (coverBuffer[f] != int.MaxValue && coverBuffer[f] > limit) sum += coverBuffer[f] - limit;
                return sum;
            }

            /// <summary>두 차고 자리(입구 북쪽 3×2)가 겹치나 — skip번째는 빼고 본다.</summary>
            private static bool Overlaps(Vector2Int candidate, List<Vector2Int> chosen, int skip)
            {
                for (int k = 0; k < chosen.Count; k++)
                    if (k != skip && Mathf.Abs(candidate.x - chosen[k].x) < 4 && Mathf.Abs(candidate.y - chosen[k].y) < 3) return true;
                return false;
            }

            private int[] CoverDistances(List<Vector2Int> chosen)
            {
                var sources = new List<int>(chosen.Count + 1) { headquarters.y * w + headquarters.x };
                foreach (Vector2Int c in chosen) sources.Add(c.y * w + c.x);
                return RoadDistances(sources);
            }

            private int[] coverBuffer;
            private readonly List<int> coverTouched = new();
            private readonly Queue<int> coverQueue = new();

            /// <summary>본부와 고른 차고에서 가장 먼 건물 앞 도로 칸까지의 도로 거리(다듬기에서 수천 번 부른다 — 배열을 다시 쓴다).</summary>
            private int MaxCover(List<Vector2Int> chosen, List<int> fronts)
            {
                if (coverBuffer == null)
                {
                    coverBuffer = new int[n];
                    for (int i = 0; i < n; i++) coverBuffer[i] = int.MaxValue;
                }
                foreach (int i in coverTouched) coverBuffer[i] = int.MaxValue;
                coverTouched.Clear();
                void Seed(int i)
                {
                    if (coverBuffer[i] == 0) return;
                    coverBuffer[i] = 0;
                    coverTouched.Add(i);
                    coverQueue.Enqueue(i);
                }
                Seed(headquarters.y * w + headquarters.x);
                foreach (Vector2Int c in chosen) Seed(c.y * w + c.x);
                while (coverQueue.Count > 0)
                {
                    int i = coverQueue.Dequeue();
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (coverBuffer[j] != int.MaxValue || !IsCityRoad(j)) continue;
                        coverBuffer[j] = coverBuffer[i] + 1;
                        coverTouched.Add(j);
                        coverQueue.Enqueue(j);
                    }
                }
                int max = 0;
                foreach (int f in fronts)
                    if (coverBuffer[f] != int.MaxValue && coverBuffer[f] > max) max = coverBuffer[f];
                return max;
            }

            private bool LotFree(RectInt area)
            {
                foreach (Vector2Int c in area.allPositionsWithin)
                {
                    if (!g.InBounds(c.x, c.y)) return false;
                    int i = c.y * w + c.x;
                    if (cls[i] != 0 || Water(i) || reserved[i] || occupied[i] || blockId[i] < 0) return false;
                }
                return true;
            }

            /// <summary>여러 시작 칸에서 도시 도로를 따라 잰 칸 수(4방향).</summary>
            private int[] RoadDistances(List<int> sources)
            {
                var distance = new int[n];
                for (int i = 0; i < n; i++) distance[i] = int.MaxValue;
                var queue = new Queue<int>();
                foreach (int s in sources) { distance[s] = 0; queue.Enqueue(s); }
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    int px = i % w, py = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = px + d.x, ny = py + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (distance[j] != int.MaxValue || !IsCityRoad(j)) continue;
                        distance[j] = distance[i] + 1;
                        queue.Enqueue(j);
                    }
                }
                return distance;
            }

            // ── 건물 ───────────────────────────────────────────────

            private void PlaceBuildings()
            {
                int superTall = 0;
                int superTallCount = config.CityV2SuperTallCount;
                // 초고층 먼저 — 도심 한가운데(반지름 안) 도로에 맞닿은 2×2를 중심에서 가까운 차례로.
                var core = new List<int>();
                for (int b = 0; b < blocks.Count; b++)
                    if (kinds[b] == BlockKind.Downtown)
                        foreach (int i in blocks[b])
                            if (Dist(i % w, i / w) <= config.CityV2SuperTallRadiusCells && Frontage(i, out _)) core.Add(i);
                core.Sort((a, b2) => Dist(a % w, a / w).CompareTo(Dist(b2 % w, b2 / w)) != 0 ? Dist(a % w, a / w).CompareTo(Dist(b2 % w, b2 / w)) : a.CompareTo(b2));
                foreach (int i in core)
                {
                    if (superTall >= superTallCount) break;
                    BuildingType type = superTall % 2 == 0 ? BuildingType.SkyscraperGlass : BuildingType.SkyscraperMixed;
                    if (TryPlace(i, type)) superTall++;
                }

                for (int b = 0; b < blocks.Count; b++)
                {
                    BlockKind blockKind = kinds[b];
                    if (blockKind == BlockKind.Park) continue;
                    foreach (int i in blocks[b])
                    {
                        if (occupied[i] || gap[i] || reserved[i] || !Frontage(i, out Vector2Int facing)) continue;
                        BlockKind kind = zone[i] == (byte)CityZone.Commercial ? BlockKind.Commercial : blockKind;
                        bool onArterial = cls[(i / w + facing.y) * w + i % w + facing.x] == (byte)RoadClass.Arterial;
                        BuildingType type = Pick(kind, onArterial);
                        // 공업 지대는 큰 건물이 안 들어가면 빈 마당으로 둔다(작은 상가로 메우지 않는다).
                        if (!TryPlace(i, type) && (kind == BlockKind.Industrial || !TryPlace(i, Fallback(kind)))) continue;
                        if (kind == BlockKind.Residential && rng.NextDouble() < config.CityV2HouseGapChance)
                        {
                            // 집 옆 한 칸은 마당으로 — 도로를 따라 다음 칸.
                            var side = new Vector2Int(facing.y, -facing.x);
                            int nx = i % w + side.x, ny = i / w + side.y;
                            if (g.InBounds(nx, ny)) gap[ny * w + nx] = true;
                        }
                    }
                }
            }

            /// <summary>도로에 맞닿은 칸인가 — 맞닿은 도로 중 등급이 가장 높은 쪽을 정면으로(같으면 위 · 오른쪽 · 아래 · 왼쪽 차례).</summary>
            private bool Frontage(int i, out Vector2Int facing)
            {
                facing = default;
                int best = 0;
                int px = i % w, py = i / w;
                foreach (Vector2Int d in Four)
                {
                    int nx = px + d.x, ny = py + d.y;
                    if (!g.InBounds(nx, ny)) continue;
                    int c = cls[ny * w + nx];
                    if (c == 0 || c == (byte)RoadClass.Rural || bridge[ny * w + nx]) continue;
                    int rank = c == (byte)RoadClass.Arterial ? 3 : c == (byte)RoadClass.Collector ? 2 : 1;
                    if (rank <= best) continue;
                    best = rank;
                    facing = d;
                }
                return best > 0;
            }

            private BuildingType Pick(BlockKind kind, bool onArterial)
            {
                double r = rng.NextDouble();
                return kind switch
                {
                    BlockKind.Downtown => r < .28 ? BuildingType.Office : r < .5 ? BuildingType.Midrise : r < .75 ? BuildingType.ShopMid :
                        r < .88 ? BuildingType.ShopLow : BuildingType.Apartment,
                    BlockKind.Commercial => onArterial
                        ? (r < .5 ? BuildingType.ShopLow : r < .85 ? BuildingType.ShopMid : BuildingType.Office)
                        : (r < .4 ? BuildingType.ShopLow : r < .6 ? BuildingType.Townhouse : r < .8 ? BuildingType.House2 : BuildingType.Villa),
                    BlockKind.Industrial => r < .55 ? BuildingType.Warehouse : BuildingType.Factory,
                    BlockKind.Apartments => r < .7 ? BuildingType.Apartment : BuildingType.Villa,
                    _ => onArterial && r < .35 ? BuildingType.ShopLow :
                        r < .26 ? BuildingType.House : r < .46 ? BuildingType.WoodenHouse : r < .68 ? BuildingType.House2 :
                        r < .84 ? BuildingType.Townhouse : BuildingType.Villa,
                };
            }

            private static BuildingType Fallback(BlockKind kind) => kind switch
            {
                BlockKind.Downtown or BlockKind.Commercial or BlockKind.Industrial => BuildingType.ShopLow,
                BlockKind.Apartments => BuildingType.Villa,
                _ => BuildingType.House,
            };

            /// <summary>정면 칸 i에서 도로 반대쪽(깊이)과 옆(폭)으로 바닥 칸을 편다. 같은 블록 · 빈 칸이어야 한다(폭은 오른쪽 · 왼쪽 둘 다 본다).</summary>
            private bool TryPlace(int i, BuildingType type)
            {
                if (building == null || !Frontage(i, out Vector2Int facing)) return false;
                Vector2Int size = BuildingTypes.CellsOf(type, version);
                int b = blockId[i];
                var origin = new Vector2Int(i % w, i / w);
                var depth = -facing;
                foreach (int sideSign in new[] { 1, -1 })
                {
                    var side = new Vector2Int(facing.y, -facing.x) * sideSign;
                    int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
                    bool fits = true;
                    for (int a = 0; a < size.x && fits; a++)
                        for (int d = 0; d < size.y && fits; d++)
                        {
                            Vector2Int c = origin + side * a + depth * d;
                            if (!g.InBounds(c.x, c.y)) { fits = false; break; }
                            int j = c.y * w + c.x;
                            if (blockId[j] != b || occupied[j] || reserved[j] || (gap[j] && j != i)) { fits = false; break; }
                            x0 = Mathf.Min(x0, c.x); y0 = Mathf.Min(y0, c.y); x1 = Mathf.Max(x1, c.x); y1 = Mathf.Max(y1, c.y);
                        }
                    if (!fits) continue;
                    var footprint = new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                    foreach (Vector2Int c in footprint.allPositionsWithin)
                    {
                        int j = c.y * w + c.x;
                        occupied[j] = true;
                        g.cells[j].fuel = building;
                        g.cells[j].fuelAmount = building.FuelAmount;
                    }
                    buildings.Add(new BuildingPlan(footprint, BuildingTypes.HeightOf(type), type, facing));
                    return true;
                }
                return false;
            }

            // ── 소화전 ─────────────────────────────────────────────

            /// <summary>도시 도로 줄마다 간격(16칸)으로 · 다리 위는 건너뛰고 간격의 절반(8칸) 안에 이미 있으면 건너뛴다(겹친 줄 · 교차로). 그다음 거리 조건이 모자란 건물 앞 도로에 더한다.</summary>
            private List<Vector2Int> PlaceHydrants(out int regular)
            {
                var hydrants = new List<Vector2Int>();
                int spacing = config.CityV2HydrantSpacingCells;
                bool Near(Vector2Int cell, float within)
                {
                    foreach (Vector2Int other in hydrants)
                        if ((other - cell).sqrMagnitude < within * within) return true;
                    return false;
                }
                foreach (RoadLine line in lines)
                {
                    if (line.Class == RoadClass.Rural) continue;
                    for (int k = spacing / 2; k < line.Cells.Count; k += spacing)
                    {
                        int at = k;
                        while (at < line.Cells.Count && bridge[line.Cells[at].y * w + line.Cells[at].x]) at++;
                        if (at >= line.Cells.Count) break;
                        Vector2Int cell = line.Cells[at];
                        if (!g.IsRoad(cell.x, cell.y) || Near(cell, spacing * .5f)) continue;
                        hydrants.Add(cell);
                    }
                }
                regular = hydrants.Count;
                float cover = config.CityV2HydrantCoverCells;
                foreach (BuildingPlan plan in buildings)
                {
                    bool covered = false;
                    foreach (Vector2Int hydrant in hydrants)
                        if (RectDistance(plan.Footprint, new Vector2(hydrant.x + .5f, hydrant.y + .5f)) <= cover) { covered = true; break; }
                    if (covered) continue;
                    Vector2Int front = FrontRoad(plan);
                    if (g.InBounds(front.x, front.y) && g.IsRoad(front.x, front.y) && !hydrants.Contains(front)) hydrants.Add(front);
                }
                return hydrants;
            }

            /// <summary>건물 정면 가운데 앞의 도로 칸.</summary>
            private Vector2Int FrontRoad(BuildingPlan plan)
            {
                if (version >= 4) return FrontRoadV4(plan);
                RectInt f = plan.Footprint;
                Vector2Int facing = plan.Facing;
                int x = facing.x > 0 ? f.xMax : facing.x < 0 ? f.xMin - 1 : f.xMin;
                int y = facing.y > 0 ? f.yMax : facing.y < 0 ? f.yMin - 1 : f.yMin;
                return new Vector2Int(x, y);
            }

            public static float RectDistance(RectInt r, Vector2 p)
            {
                float dx = Mathf.Max(r.xMin - p.x, 0f, p.x - r.xMax);
                float dy = Mathf.Max(r.yMin - p.y, 0f, p.y - r.yMax);
                return Mathf.Sqrt(dx * dx + dy * dy);
            }

            // ── 산지 도로 · 땅 · 교차로 ───────────────────────────────

            /// <summary>도시 밖 산지 도로(숲 규칙의 곧은 도로)를 줄로 — 가로 · 세로로 4칸 이상 이어진 도로 칸.</summary>
            private void MarkRuralRoads()
            {
                for (int i = 0; i < n; i++)
                    if (cls[i] == 0 && g.IsRoad(i % w, i / w)) { cls[i] = (byte)RoadClass.Rural; if (waterBefore[i]) bridge[i] = true; }
                foreach (bool horizontal in new[] { true, false })
                {
                    int outer = horizontal ? h : w, inner = horizontal ? w : h;
                    for (int a = 0; a < outer; a++)
                    {
                        RoadLine run = null;
                        for (int b = 0; b <= inner; b++)
                        {
                            int x = horizontal ? b : a, y = horizontal ? a : b;
                            bool rural = b < inner && cls[y * w + x] == (byte)RoadClass.Rural;
                            if (rural)
                            {
                                run ??= new RoadLine { Class = RoadClass.Rural };
                                run.Cells.Add(new Vector2Int(x, y));
                                continue;
                            }
                            if (run != null && run.Cells.Count >= 4) lines.Add(run);
                            run = null;
                        }
                    }
                }
            }

            /// <summary>
            /// 땅 종류(그리기만 — 연료는 그대로). 2026-12-16 도시 다듬기: 건물 대지는 종류를 따른다 — 주택 · 연립 · 빌라는 <b>잔디 마당</b>(+ 그리는 쪽이 짧은 진입로),
            /// 상가 · 주상복합 · 오피스 · 고층은 보도와 같은 <b>포장</b>(<see cref="CityGround.Lot"/>), 아파트 단지는 잔디 + <b>주차장</b>(<see cref="CityGround.Parking"/>),
            /// 공업은 콘크리트 마당. 모래색 땅은 없다(강가 둑에만 모래 · 강바닥 색).
            /// </summary>
            private void PaintGround()
            {
                var typeAt = new BuildingType[n];
                foreach (BuildingPlan plan in buildings)
                    foreach (RectInt part in plan.AllParts())
                        foreach (Vector2Int c in part.allPositionsWithin)
                            typeAt[c.y * w + c.x] = plan.Type;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (version >= 4 ? !area.Contains(new Vector2Int(x, y)) : Dist(x, y) > radius) { ground[i] = (byte)CityGround.Natural; continue; }
                        if (Water(i)) { ground[i] = (byte)CityGround.Natural; continue; }
                        if (IsCityRoad(i)) { ground[i] = (byte)CityGround.Sidewalk; continue; }
                        if (occupied[i])
                        {
                            ground[i] = typeAt[i] switch
                            {
                                BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa => (byte)CityGround.Lawn,
                                BuildingType.Apartment => (byte)CityGround.Lawn,
                                BuildingType.Warehouse or BuildingType.Factory => (byte)CityGround.IndustrialYard,
                                _ => (byte)CityGround.Lot,
                            };
                            continue;
                        }
                        if (reserved[i]) { ground[i] = (byte)(zone[i] == (byte)CityZone.Industrial ? CityGround.IndustrialYard : CityGround.Lot); continue; }
                        ground[i] = (CityZone)zone[i] switch
                        {
                            CityZone.Downtown or CityZone.Commercial => (byte)CityGround.Lot,
                            CityZone.Industrial => (byte)CityGround.IndustrialYard,
                            CityZone.Park => (byte)CityGround.Park,
                            _ => (byte)CityGround.Lawn,
                        };
                        // 아파트 단지 — 아파트 · 빌라 옆 빈 칸은 3칸 중 2칸이 주차장(나머지는 잔디).
                        if (blockId[i] >= 0 && kinds[blockId[i]] == BlockKind.Apartments && ((x * 73856093) ^ (y * 19349663)) % 3 != 0)
                            foreach (Vector2Int d in Four)
                            {
                                int nx = x + d.x, ny = y + d.y;
                                if (!g.InBounds(nx, ny) || !occupied[ny * w + nx]) continue;
                                if (typeAt[ny * w + nx] is BuildingType.Apartment or BuildingType.Villa) { ground[i] = (byte)CityGround.Parking; break; }
                            }
                    }
                // v3 — 남는 빈 땅을 채운 용도가 땅을 정한다(광장 = 포장 · 주차장 · 소공원 · 마당).
                if (version >= 3)
                    for (int i = 0; i < n; i++)
                    {
                        if (occupied[i] || IsCityRoad(i) || Water(i)) continue;
                        switch ((CityFill)fill[i])
                        {
                            case CityFill.Plaza: ground[i] = (byte)CityGround.Lot; break;
                            case CityFill.Parking: ground[i] = (byte)CityGround.Parking; break;
                            case CityFill.PocketPark: ground[i] = (byte)CityGround.Park; break;
                            case CityFill.Yard: ground[i] = (byte)(zone[i] == (byte)CityZone.Industrial ? CityGround.IndustrialYard : CityGround.Lawn); break;
                        }
                    }
            }

            /// <summary>
            /// 같은 길가에서 같은 Meshy 모델이 셋 이상 이어지지 않게 모델 변형을 정한다(그리기 전용 · 난수를 안 쓴다 · 바닥 칸 · 높이 등급은 안 바뀐다).
            /// 길가 = 같은 블록 · 같은 정면 방향 · 도로 쪽 가장자리 줄이 같은 건물을 길을 따라 늘어놓은 것. 칸이 2칸 넘게 비면 줄이 끊긴다.
            /// </summary>
            private void AssignVariants()
            {
                var rows = new Dictionary<(int block, int dx, int dy, int front), List<int>>();
                for (int k = 0; k < buildings.Count; k++)
                {
                    BuildingPlan plan = buildings[k];
                    RectInt f = plan.Footprint;
                    int front = plan.Facing.y > 0 ? f.yMax : plan.Facing.y < 0 ? f.yMin : plan.Facing.x > 0 ? f.xMax : f.xMin;
                    var key = (blockId[f.y * w + f.x], plan.Facing.x, plan.Facing.y, front);
                    if (!rows.TryGetValue(key, out List<int> list)) rows.Add(key, list = new List<int>());
                    list.Add(k);
                }
                foreach (var entry in rows)
                {
                    List<int> list = entry.Value;
                    bool vertical = entry.Key.dy != 0;   // 정면이 위 · 아래면 길을 따라 x로 늘어선다
                    list.Sort((a, b) => vertical ? buildings[a].Footprint.x.CompareTo(buildings[b].Footprint.x) : buildings[a].Footprint.y.CompareTo(buildings[b].Footprint.y));
                    string previous = null, beforePrevious = null;
                    int lastEnd = int.MinValue;
                    foreach (int k in list)
                    {
                        BuildingPlan plan = buildings[k];
                        if (plan.Slot != 0) continue;   // 한 칸 두 채(v5) — 칸 안에 들어가는 모델로 이미 정했다
                        RectInt f = plan.Footprint;
                        int start = vertical ? f.xMin : f.yMin, end = vertical ? f.xMax : f.yMax;
                        if (start - lastEnd > 2) { previous = beforePrevious = null; }   // 줄이 끊겼다
                        string[] ids = BuildingTypes.ModelIds(plan.Type);
                        int chosen = 0;
                        if (ids != null && previous != null && beforePrevious != null && ids[0] == previous && ids[0] == beforePrevious)
                            for (int v = 1; v < ids.Length; v++)
                                if (ids[v] != previous) { chosen = v; break; }
                        if (chosen != 0) buildings[k] = plan.WithVariant((byte)chosen);
                        beforePrevious = previous;
                        previous = ids != null ? ids[chosen] : null;
                        lastEnd = end;
                    }
                }
            }

            /// <summary>도시 도로 줄 둘 이상이 지나는 칸(바로 붙은 교차 칸은 하나로). 신호 — 간선끼리 · 간선과 보조도로.</summary>
            private List<Intersection> FindIntersections()
            {
                var arterials = new int[n];
                var collectors = new int[n];
                var count = new int[n];
                var seen = new HashSet<int>();
                foreach (RoadLine line in lines)
                {
                    if (line.Class == RoadClass.Rural) continue;
                    seen.Clear();
                    foreach (Vector2Int c in line.Cells)
                    {
                        int i = c.y * w + c.x;
                        if (!seen.Add(i)) continue;
                        count[i]++;
                        if (line.Class == RoadClass.Arterial) arterials[i]++;
                        else if (line.Class == RoadClass.Collector) collectors[i]++;
                    }
                }
                var result = new List<Intersection>();
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (count[i] < 2 || !IsCityRoad(i)) continue;
                        bool merged = false;
                        foreach (Intersection other in result)
                            if (Mathf.Abs(other.Cell.x - x) <= 1 && Mathf.Abs(other.Cell.y - y) <= 1) { merged = true; break; }
                        if (merged) continue;
                        int arms = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = x + Four[k].x, ny = y + Four[k].y;
                            if (g.InBounds(nx, ny) && IsCityRoad(ny * w + nx)) arms |= 1 << k;
                        }
                        // 신호 · 횡단보도 · 정지선은 십자 · T자 교차로 모두(2026-12-16 — 막다른 길 끝 · 꺾이는 길은 교차로가 아니다). 이전에는 간선이 낀 교차로만이었다.
                        bool signal = (arms & 1) + (arms >> 1 & 1) + (arms >> 2 & 1) + (arms >> 3 & 1) >= 3;
                        result.Add(new Intersection(new Vector2Int(x, y), signal && !bridge[i], arms));
                    }
                // 둘째 훑기(도시 다듬기 2026-12-16) — 길 줄이 칸을 같이 쓰지 않고 옆 칸에서 붙는 T자 · 십자(보조도로가 간선 곁에서 끝나는 모양)도 교차로다.
                // 나란한 두 길(두 칸 폭)이 만드는 셋 이웃 칸은 아니다: T자는 곧은 두 길 + 가로로 이웃이 없는 짧은 줄기여야 한다.
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (!IsCityRoad(i) || bridge[i]) continue;
                        int mergedAt = -1;
                        for (int m = 0; m < result.Count; m++)
                            if (Mathf.Abs(result[m].Cell.x - x) <= 1 && Mathf.Abs(result[m].Cell.y - y) <= 1) { mergedAt = m; break; }
                        if (mergedAt >= 0 && result[mergedAt].Signal) continue;   // 이미 신호 교차로가 하나로 묶여 있다
                        int arms = 0, armCount = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = x + Four[k].x, ny = y + Four[k].y;
                            if (g.InBounds(nx, ny) && IsCityRoad(ny * w + nx)) { arms |= 1 << k; armCount++; }
                        }
                        if (armCount < 3) continue;
                        bool real = armCount == 4;
                        if (armCount == 3)
                        {
                            // 짝이 없는 줄기 방향 s(가운데 칸의 반대쪽 이웃이 길이 아닌 쪽) — 줄기 칸의 좌우 이웃이 길이 아니어야 T자다.
                            for (int k = 0; k < 4 && !real; k++)
                            {
                                if ((arms >> k & 1) == 0 || (arms >> ((k + 2) % 4) & 1) != 0) continue;
                                Vector2Int stem = new Vector2Int(x, y) + Four[k], side = Four[(k + 1) % 4];
                                bool Road(Vector2Int c) => g.InBounds(c.x, c.y) && IsCityRoad(c.y * w + c.x);
                                real = !Road(stem + side) && !Road(stem - side);
                            }
                        }
                        if (!real) continue;
                        var found = new Intersection(new Vector2Int(x, y), true, arms);
                        if (mergedAt >= 0) result[mergedAt] = found;   // 줄만 겹친 꺾이는 칸(신호 없음)이 먼저 자리를 잡았으면 진짜 T자 칸으로 바꾼다
                        else result.Add(found);
                    }
                return result;
            }
        }
    }
}
