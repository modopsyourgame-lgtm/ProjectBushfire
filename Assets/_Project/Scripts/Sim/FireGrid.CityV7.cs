using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v7(2026-12-19 · 사람 확인 「블록 안에 집이 3줄로 서고 가운데 줄 집은 도로 · 보도로 가는 길이 없다」) — v6와 도로 · 물 · 소방서는 같고
    /// 「길 있음」을 새로 정의한다(<see cref="BuildingAccess"/>): 건물마다 현관에서 보도까지 곧은 보행로(1칸 = 20m 이하 · 다른 대지 · 건물 · 주차장을 안 지남 ·
    /// 현관 쪽 면이 그 도로를 본다). v6 저장은 v6로 그대로 다시 만든다.
    ///   ① OSM 건물 — 보행로를 못 내면 지운다(조각별로 센다 · <see cref="OsmDrop.Walkway"/>). 한 칸 두 채의 뒷집(앞집에 막힌다)은 처음부터 안 만든다.
    ///      돌출 건물이 될 큰 건물은 입구 자리(<see cref="BuildingAccess.PlaceDoors"/>)가 하나라도 서야 한다 — 그 보행로 칸은 비워 둔다(채움 · 주차장 · 타워가 못 덮는다).
    ///   ② 주차 타워 — OSM 다층 주차장 + ① 도심 평지 주차장 중 <c>parkingTowerMinAreaSquareMeters</c> 이상. 1층 차 입구 · 진입로(<see cref="RampRules.FindTowerRamp"/>)를
    ///      못 내면 타워가 아니다(OSM 다층 주차장은 보통 건물 · 평지 주차장은 평지 그대로).
    ///   ③ 빈 블록 채우기 — 도로에 면한 대지 한 겹만(앞뒤 두 도로에 면한 블록은 양쪽에서 한 겹씩 = 등을 맞댄 두 줄). 뒷집 · 대지 늘리기 없음. 안쪽은 뒷마당(풀 · 나무).
    /// 무작위는 v6 채우기 흐름(시드 ^ 상수) 그대로 — 산불 · 지도 난수와 별개.
    /// </summary>
    public partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            private RoadField accessField;
            private bool[] walkReserved;
            private int[] planAt;                       // 칸 → buildings 번호(−1 없음)
            private readonly List<(Vector2[] Ring, Rect Box, int Tile, int Index)> lotRings = new();
            private readonly HashSet<(int Tile, int Index)> towerLots = new();
            private readonly Dictionary<RectInt, TowerRamp> towerRamps = new();

            /// <summary>v7 접근 수치(검사 · 보고용).</summary>
            private OsmAccessStats access;

            private RoadClass ClassAt(int x, int y) => g.InBounds(x, y) ? (RoadClass)cls[y * w + x] : RoadClass.None;

            private void RebuildPlanAt()
            {
                planAt ??= new int[n];
                System.Array.Fill(planAt, -1);
                for (int p = 0; p < buildings.Count; p++)
                    foreach (RectInt r in buildings[p].AllParts())
                        foreach (Vector2Int c in r.allPositionsWithin)
                            if (g.InBounds(c.x, c.y)) planAt[c.y * w + c.x] = p;
            }

            /// <summary>보행로 · 진입로가 지나면 안 되는 점(격자) — 도시 밖 · 물 · 철도 · 소방서 대지 · 다른 건물 · OSM 주차장 외곽선(평지 주차장이 될 땅 · 보수적으로).</summary>
            private bool AccessBlocked(Vector2 p, int self)
            {
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                if (!InArea(x, y)) return true;
                int i = y * w + x;
                if (Water(i) || rail[i] || reserved[i]) return true;
                int o = planAt[i];
                if (o >= 0 && o != self) return true;
                foreach (var lot in lotRings)
                {
                    if (towerLots.Contains((lot.Tile, lot.Index))) continue;   // 타워가 된 주차장은 건물 칸으로 막는다
                    if (failedLots.Contains((lot.Tile, lot.Index))) continue;   // v8 — 진입로를 못 내 주차장이 안 된 땅(풀밭 · 채움 건물 자리)
                    if (lot.Box.Contains(p) && ExtrudeGeometry.Inside(lot.Ring, p)) return true;
                }
                return false;
            }

            /// <summary>보행로 · 진입로가 지나는 칸(자기 칸 · 도로 칸 밖)을 비워 둔다 — 채움 · 주차장 · 타워가 못 덮게.</summary>
            private void ReserveStrip(Vector2 start, Vector2 normal, float halfWidthMeters, float lengthMeters, int self)
            {
                float cell = config.CellSizeMeters;
                Vector2 tangent = new(-normal.y, normal.x);
                int strip = -1;
                if (version >= 8) { strip = strips.Count; strips.Add((start, normal, halfWidthMeters, lengthMeters)); }
                for (float s = 0f; s <= lengthMeters + .5f; s += .5f)
                    for (float lat = -halfWidthMeters; lat <= halfWidthMeters + 1e-3f; lat += .5f)
                    {
                        Vector2 p = start + (normal * s + tangent * lat) / cell;
                        int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                        if (!g.InBounds(x, y)) continue;
                        int i = y * w + x;
                        if (strip >= 0)
                        {
                            List<int> bin = stripsInCell[i] ??= new List<int>();
                            if (bin.Count == 0 || bin[bin.Count - 1] != strip) bin.Add(strip);
                        }
                        if (IsCityRoad(i) || planAt[i] == self) continue;
                        walkReserved[i] = true;
                    }
            }

            /// <summary>
            /// 모델 하나로 그리는 건물(작은 OSM 건물 · 옮긴 건물 · 채운 건물)의 보행로 — 모델 정면 가운데는 바닥 앞 변에서 많아야 (깊이 ÷ 2)만큼 들어가 있으므로,
            /// 앞 변 가운데에서 보도까지 곧게 (1칸 − 깊이 ÷ 2) 안에 닿으면 모델 크기와 무관하게 20m 안이다. 앞 변 너머가 막히면 실패.
            /// </summary>
            private bool ModelAccessOk(RectInt footprint, Vector2Int facing, BuildingType type, int self, out float edgeMeters, bool osm = false)
            {
                float cell = config.CellSizeMeters;
                Vector2 f = facing;
                bool sideways = facing.x != 0;
                int depth = sideways ? footprint.width : footprint.height, across = sideways ? footprint.height : footprint.width;
                Vector2 edgeMid = footprint.center + f * (depth * .5f);
                float max = Mathf.Max(.5f, ModelWalkMax(type, osm) - BuildingTypes.MaxDoorSetbackMeters(type, across, depth, cell));
                return BuildingAccess.TraceWalkway(accessField, edgeMid + f * (.01f / cell), f, config.CityWalkwayWidthMeters * .5f, cell, max,
                                                   p => AccessBlocked(p, self), out edgeMeters);
            }

            /// <summary>모델 건물 보행로 최대 길이(m) — OSM 건물(osm)만 v8 단독주택 40m 규칙을 받는다. 채운 건물은 길가 한 겹이라 1칸 그대로.</summary>
            private float ModelWalkMax(BuildingType type, bool osm) =>
                osm ? BuildingAccess.MaxWalkwayMeters(type, config, version) : config.CellSizeMeters;

            /// <summary>모델 건물 보행로가 왜 안 되나(보고용) — 0 보도가 (1칸 − 깊이 ÷ 2)보다 멀다 · 1 막힘 · 2 보도 없이 차도 · 3 60m 안에 도로 없음.</summary>
            private int WhyModelFails(RectInt footprint, Vector2Int facing, BuildingType type)
            {
                float cell = config.CellSizeMeters;
                Vector2 f = facing;
                int depth = facing.x != 0 ? footprint.width : footprint.height, across = facing.x != 0 ? footprint.height : footprint.width;
                Vector2 start = footprint.center + f * (depth * .5f) + f * (.01f / cell);
                float half = config.CityWalkwayWidthMeters * .5f;
                if (BuildingAccess.TraceWalkway(accessField, start, f, half, cell, 60f, null, out float free))
                    return free > Mathf.Max(.5f, ModelWalkMax(type, true) - BuildingTypes.MaxDoorSetbackMeters(type, across, depth, cell)) ? 0 : 1;
                for (float s = .1f; s <= 60f; s += .25f)
                {
                    accessField.Sample(start + f * (s / cell), out float asphalt, out float outer);
                    if (asphalt <= RoadGeometry.CurbMeters || outer <= 0f) return 2;
                }
                return 3;
            }

            /// <summary>앞 변의 칸마다 바로 앞(정면 방향)이 차가 다니는 도시 길인가 — 2칸 폭 건물의 현관(가운데)이 길을 보게.</summary>
            private bool FrontRowOnRoad(RectInt footprint, Vector2Int facing)
            {
                foreach (Vector2Int c in SideCells(footprint, facing, 1))
                    if (!ValidRoad(c.x, c.y)) return false;
                return true;
            }

            private void PrepareAccessV7(IReadOnlyList<OsmTile> tiles)
            {
                List<Intersection> crossings = FindIntersections();
                accessField = new RoadField(RoadGeometry.BuildPaths(w, h, ClassAt, lines, crossings, null, out _), config.CellSizeMeters, w, h, SidewalkMetersV8);
                walkReserved = new bool[n];
                access = new OsmAccessStats(tiles.Count);
                for (int k = 0; k < tiles.Count; k++)
                    for (int r = 0; r < tiles[k].Lots.Count; r++)
                    {
                        Vector2[] src = tiles[k].Lots[r];
                        var ring = new Vector2[src.Length];
                        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                        for (int p = 0; p < src.Length; p++)
                        {
                            ring[p] = src[p] + tileOrigin[k];
                            x0 = Mathf.Min(x0, ring[p].x); y0 = Mathf.Min(y0, ring[p].y); x1 = Mathf.Max(x1, ring[p].x); y1 = Mathf.Max(y1, ring[p].y);
                        }
                        lotRings.Add((ring, Rect.MinMaxRect(x0, y0, x1, y1), k, r));
                    }
                RebuildPlanAt();
            }

            /// <summary>건물 번호 p를 지운다(칸을 마당 연료로 되돌린다).</summary>
            private void RemovePlan(int p)
            {
                foreach (RectInt r in buildings[p].AllParts())
                    foreach (Vector2Int c in r.allPositionsWithin)
                    {
                        if (!g.InBounds(c.x, c.y)) continue;
                        int i = c.y * w + c.x;
                        occupied[i] = false;
                        if (yard != null) g.SetFuel(c.x, c.y, yard);
                    }
                buildings.RemoveAt(p);
            }

            private int TileOf(BuildingPlan plan)
            {
                Vector2Int c = Vector2Int.FloorToInt(plan.Footprint.center);
                return TileAt(c.x, c.y, out _, out _);
            }

            /// <summary>건물의 외곽선 조각 · 바깥 벽(돌출 건물 · 타워와 같은 모양).</summary>
            private (List<(Vector2[] Piece, RectInt Rect)> Pieces, List<(Vector2 A, Vector2 B)> Walls) ShapeOf(BuildingPlan plan)
            {
                var parts = new List<RectInt>(plan.AllParts());
                var pieces = ExtrudeGeometry.Pieces(plan, parts, out Vector2[] ring);
                if (pieces == null)
                {
                    pieces = new List<(Vector2[], RectInt)>();
                    foreach (RectInt r in parts)
                        pieces.Add((new[] { new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax) }, r));
                }
                bool Covers(int x, int y)
                {
                    foreach (RectInt r in parts) if (x >= r.xMin && y >= r.yMin && x < r.xMax && y < r.yMax) return true;
                    return false;
                }
                return (pieces, ExtrudeGeometry.Walls(pieces, ring, Covers));
            }

            /// <summary>그리기가 돌출 건물(또는 큰 모델 하나)로 그릴 건물인가 — 외곽선이 있고 2칸 이상(<c>BuildingBoxes.IsBig</c>와 같은 조건).</summary>
            private static bool IsBigPlan(BuildingPlan plan)
            {
                if (plan.Origin == BuildingOrigin.Filled || plan.Outline == null || plan.Slot != 0) return false;
                if (plan.IsMultiPart) return true;
                return plan.Footprint.width * plan.Footprint.height > 1;
            }

            /// <summary>
            /// ① OSM 건물(OSM · 옮긴 건물)마다 보행로 — 못 내면 지운다. 큰 건물은 입구 자리, 타워는 차 입구 · 진입로(못 내면 보통 건물로 되돌려 다시 본다).
            /// 지운 뒤 남은 건물들의 보행로 칸을 비워 둔다.
            /// </summary>
            private void CheckOsmAccessV7(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                float cell = config.CellSizeMeters;
                var remove = new List<int>();
                for (int p = 0; p < buildings.Count; p++)
                {
                    BuildingPlan plan = buildings[p];
                    int k = TileOf(plan);
                    if (plan.Type == BuildingType.ParkingTower)
                    {
                        var (pieces, walls) = ShapeOf(plan);
                        int self = p;
                        if (RampRules.FindTowerRamp(pieces, walls, accessField, config, q => AccessBlocked(q, self), out TowerRamp ramp))
                        {
                            towerRamps[plan.Footprint] = ramp;
                            if (k >= 0) access.Tile[k].TowersOsm++;
                            continue;
                        }
                        // 차 입구를 못 낸 OSM 다층 주차장 — 보통 건물(상가)로 되돌려 아래 규칙대로 본다.
                        BuildingType revert = plan.HeightMeters >= 9f ? BuildingType.ShopMid : BuildingType.ShopLow;
                        buildings[p] = plan = new BuildingPlan(plan.Footprint, BuildingTypes.HeightOf(revert), revert,
                            plan.Facing, plan.Variant, plan.Parts, plan.Slot, plan.HeightMeters, ExtrudeStyle.Commercial, plan.Outline, plan.Origin);
                        if (k >= 0) access.Tile[k].TowersReverted++;
                    }
                    bool ok;
                    if (IsBigPlan(plan))
                    {
                        var (pieces, walls) = ShapeOf(plan);
                        int self = p;
                        ok = BuildingAccess.PlaceDoors(plan, pieces, walls, accessField, config, q => AccessBlocked(q, self)).Count > 0;
                    }
                    else ok = ModelAccessOk(plan.Footprint, plan.Facing, plan.Type, p, out _, osm: true);
                    if (!ok)
                    {
                        remove.Add(p);
                        if (k >= 0 && !IsBigPlan(plan)) access.Tile[k].CountModelFailure(WhyModelFails(plan.Footprint, plan.Facing, plan.Type));
                    }
                }
                for (int r = remove.Count - 1; r >= 0; r--)
                {
                    BuildingPlan plan = buildings[remove[r]];
                    int k = TileOf(plan);
                    if (k >= 0)
                    {
                        stats.Tile[k].Placed--;
                        stats.Tile[k].Drop(OsmDrop.Walkway);
                        access.Tile[k].Removed++;
                        if (plan.Origin == BuildingOrigin.Moved) access.Tile[k].RemovedMoved++;
                        else if (IsBigPlan(plan)) access.Tile[k].RemovedBig++;
                    }
                    stats.Placed--;
                    RemovePlan(remove[r]);
                }
                RebuildPlanAt();
                ReserveAccessStrips();
            }

            /// <summary>남은 큰 건물 · 타워의 입구 보행로 · 진입로 칸을 비워 둔다(지금 건물 자리로 다시 정한다).</summary>
            private void ReserveAccessStrips()
            {
                float cell = config.CellSizeMeters;
                for (int p = 0; p < buildings.Count; p++)
                {
                    BuildingPlan plan = buildings[p];
                    int self = p;
                    if (plan.Type == BuildingType.ParkingTower && towerRamps.TryGetValue(plan.Footprint, out TowerRamp ramp))
                    {
                        ReserveStrip(ramp.Opening, ramp.Normal, config.ParkingRampWidthMeters * .5f + .5f, ramp.LengthMeters, self);
                        continue;
                    }
                    if (!IsBigPlan(plan))
                    {
                        // v8 — 단독주택의 긴 보행로(40m까지)는 자기 칸 밖을 지난다. 그 띠를 채움 · 주차장 판 · 진입로가 못 쓰게 비워 둔다(문 자리가 옆으로 벗어나는 만큼 넓게).
                        if (version >= 8 && BuildingAccess.IsDetachedHouse(plan.Type) && ModelAccessOk(plan.Footprint, plan.Facing, plan.Type, self, out float edge, osm: true))
                        {
                            Vector2 f = plan.Facing;
                            int depth = plan.Facing.x != 0 ? plan.Footprint.width : plan.Footprint.height;
                            ReserveStrip(plan.Footprint.center + f * (depth * .5f), f, config.CityWalkwayWidthMeters * .5f + .5f + BuildingAccess.MaxDoorOffsetMeters(plan.Type), edge, self);
                        }
                        continue;
                    }
                    var (pieces, walls) = ShapeOf(plan);
                    foreach (AccessDoor door in BuildingAccess.PlaceDoors(plan, pieces, walls, accessField, config, q => AccessBlocked(q, self)))
                        ReserveStrip(door.Center, door.Normal, BuildingAccess.WalkwayWidthMeters(door.Shutter, config) * .5f + .5f, door.WalkwayMeters, self);
                }
            }

            /// <summary>
            /// ② ① 도심 평지 주차장 중 큰 것을 주차 타워로 — 외곽선 안(칸 가운데) · 블록 안 · 빈 칸 · 보행로 칸 아님인 칸 중 가장 큰 4방향 덩어리, 그 칸 안으로 자른
            /// 외곽선 넓이가 <c>parkingTowerMinAreaSquareMeters</c> 이상이고 차 입구 · 진입로를 낼 수 있으면.
            /// </summary>
            private void TowersFromLotsV7(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                float cell = config.CellSizeMeters;
                foreach (var lot in lotRings)
                {
                    if (lot.Tile != 0) continue;   // ① 도심 조각만
                    var cells = new HashSet<int>();
                    int bx0 = Mathf.FloorToInt(lot.Box.xMin), by0 = Mathf.FloorToInt(lot.Box.yMin), bx1 = Mathf.CeilToInt(lot.Box.xMax), by1 = Mathf.CeilToInt(lot.Box.yMax);
                    var perBlock = new Dictionary<int, int>();
                    for (int y = by0; y <= by1; y++)
                        for (int x = bx0; x <= bx1; x++)
                        {
                            if (!InArea(x, y)) continue;
                            int i = y * w + x;
                            if (blockId[i] < 0 || occupied[i] || reserved[i] || rail[i] || Water(i) || IsCityRoad(i) || walkReserved[i]) continue;
                            if (!ExtrudeGeometry.Inside(lot.Ring, new Vector2(x + .5f, y + .5f))) continue;
                            cells.Add(i);
                            perBlock[blockId[i]] = perBlock.TryGetValue(blockId[i], out int v) ? v + 1 : 1;
                        }
                    if (cells.Count < 2) continue;
                    int block = -1, most = 0;
                    foreach (var e in perBlock) if (e.Value > most || (e.Value == most && e.Key < block)) { block = e.Key; most = e.Value; }
                    HashSet<int> part = LargestComponent(cells, block);
                    if (part.Count < 2) continue;
                    List<RectInt> rects = Decompose(part);
                    // 정면 사각형 — 길에 맞닿은 사각형 중 등급 · 칸 수 · 넓이가 가장 큰 것(OSM 건물과 같은 규칙).
                    int main = -1, bestRank = 0, bestCount = 0, bestArea = 0;
                    Vector2Int facing = Vector2Int.down;
                    for (int q = 0; q < rects.Count; q++)
                    {
                        if (!FacingCount(rects[q], out Vector2Int d, out int rank, out int count)) continue;
                        int area = rects[q].width * rects[q].height;
                        if (rank < bestRank || (rank == bestRank && (count < bestCount || (count == bestCount && area <= bestArea)))) continue;
                        main = q; bestRank = rank; bestCount = count; bestArea = area; facing = d;
                    }
                    if (main < 0) continue;
                    RectInt front = rects[main];
                    rects.RemoveAt(main);
                    var plan = new BuildingPlan(front, BuildingTypes.HeightOf(BuildingType.ParkingTower), BuildingType.ParkingTower, facing, 0,
                        rects.Count > 0 ? rects.ToArray() : null, 0, config.ParkingTowerFloors * config.ParkingTowerFloorMeters, ExtrudeStyle.ParkingTower, lot.Ring, BuildingOrigin.Osm);
                    var (pieces, walls) = ShapeOf(plan);
                    float areaM2 = ExtrudeGeometry.Area(pieces) * cell * cell;
                    if (areaM2 < config.ParkingTowerMinAreaSquareMeters) continue;
                    access.Tile[0].TowerCandidates++;
                    // 차 입구 · 진입로 — 아직 칸을 안 잡았으니 이 덩어리 칸은 「자기 칸」으로 본다.
                    bool Blocked(Vector2 p)
                    {
                        int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                        if (g.InBounds(x, y) && part.Contains(y * w + x)) return false;
                        return AccessBlocked(p, -1);
                    }
                    if (!RampRules.FindTowerRamp(pieces, walls, accessField, config, Blocked, out TowerRamp ramp)) { access.Tile[0].TowerNoRamp++; continue; }
                    foreach (int i in part)
                    {
                        occupied[i] = true;
                        g.cells[i].fuel = building;
                        g.cells[i].fuelAmount = building.FuelAmount;
                    }
                    buildings.Add(plan);
                    towerRamps[plan.Footprint] = ramp;
                    towerLots.Add((lot.Tile, lot.Index));
                    access.Tile[0].TowersFromLots++;
                    stats.Tile[0].Placed++;
                    stats.Placed++;
                    RebuildPlanAt();
                    ReserveStrip(ramp.Opening, ramp.Normal, config.ParkingRampWidthMeters * .5f + .5f, ramp.LengthMeters, buildings.Count - 1);
                }
            }

            /// <summary>마지막 건물 목록 기준 타워 차 입구(그리기가 그대로 쓴다) — 건물 번호 → 진입로.</summary>
            private Dictionary<int, TowerRamp> FinalTowerRamps()
            {
                var result = new Dictionary<int, TowerRamp>();
                for (int p = 0; p < buildings.Count; p++)
                    if (buildings[p].Type == BuildingType.ParkingTower && towerRamps.TryGetValue(buildings[p].Footprint, out TowerRamp ramp)) result[p] = ramp;
                return result;
            }

            // ── ③ 빈 블록 채우기(대지 한 겹) ─────────────────────────

            /// <summary>블록 안에서 도로에 맞닿은 칸(0)부터 4방향으로 잰 칸 수 — 대지 한 겹 = 이 값이 깊이 번호와 같은 칸만.</summary>
            private int[] FrontDistances()
            {
                var dist = new int[n];
                System.Array.Fill(dist, int.MaxValue);
                var queue = new Queue<int>();
                for (int i = 0; i < n; i++)
                    if (blockId[i] >= 0 && Frontage(i, out _)) { dist[i] = 0; queue.Enqueue(i); }
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    foreach (Vector2Int d in Four)
                    {
                        int nx = i % w + d.x, ny = i / w + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (blockId[j] != blockId[i] || dist[j] <= dist[i] + 1) continue;
                        dist[j] = dist[i] + 1;
                        queue.Enqueue(j);
                    }
                }
                return dist;
            }

            /// <summary>채우는 대지 크기(정면 폭 × 깊이) — 생성기 v2 바닥 칸, 깊이는 2칸까지(대지 한 겹 · 보행로 20m).</summary>
            private static Vector2Int FillSizeV7(BuildingType type)
            {
                Vector2Int s = BuildingTypes.CellsOf(type);
                return new Vector2Int(s.x, Mathf.Min(s.y, 2));
            }

            /// <summary>
            /// 정면 칸 i에서 대지 한 겹 — 깊이 d번째 칸은 도로까지 칸 수(<paramref name="frontDist"/>)가 정확히 d(= 다른 길가 대지 · 블록 안쪽을 안 먹는다).
            /// 앞 변 칸마다 바로 앞이 도시 길 · 현관 보행로가 보도에 닿아야 놓는다.
            /// </summary>
            private bool TryPlaceFillV7(int i, BuildingType type, IReadOnlyList<OsmTile> tiles, int[] frontDist, bool useGaps = false)
            {
                if (building == null || !Frontage(i, out Vector2Int facing)) return false;
                var sizes = new List<Vector2Int> { FillSizeV7(type) };
                if (!sizes.Contains(Vector2Int.one)) sizes.Add(Vector2Int.one);
                int b = blockId[i];
                var origin = new Vector2Int(i % w, i / w);
                var depth = -facing;
                foreach (Vector2Int size in sizes)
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
                                if (blockId[j] != b || !FillableCell(j, tiles, useGaps) || walkReserved[j] || frontDist[j] != d) { fits = false; break; }
                                x0 = Mathf.Min(x0, c.x); y0 = Mathf.Min(y0, c.y); x1 = Mathf.Max(x1, c.x); y1 = Mathf.Max(y1, c.y);
                            }
                        if (!fits) continue;
                        var footprint = new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                        if (!FrontRowOnRoad(footprint, facing)) continue;
                        if (!ModelAccessOk(footprint, facing, type, -1, out _)) { access.FillRejected++; continue; }
                        Occupy(footprint);
                        buildings.Add(new BuildingPlan(footprint, BuildingTypes.HeightOf(type), type, facing, 0, null, 0, 0f, ExtrudeStyle.Commercial, null, BuildingOrigin.Filled));
                        foreach (Vector2Int c in footprint.allPositionsWithin) planAt[c.y * w + c.x] = buildings.Count - 1;
                        return true;
                    }
                return false;
            }

            /// <summary>v7 블록 채우기 — 기준 미달 블록을 도로에 면한 대지 한 겹으로만. 기준을 못 채워도 안쪽에 더 짓지 않고 이유만 적는다.</summary>
            private void FillBlocksV7(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                var fillRng = new System.Random(config.Seed ^ FillSeedSalt);
                tilesForCover = tiles;
                stats.Blocks.Clear();
                int[] frontDist = FrontDistances();
                var buildingCount = new int[blocks.Count];
                foreach (BuildingPlan plan in buildings)
                {
                    Vector2Int c = Vector2Int.FloorToInt(plan.Footprint.center);
                    int b = g.InBounds(c.x, c.y) ? blockId[c.y * w + c.x] : -1;
                    if (b >= 0) buildingCount[b]++;
                }
                for (int b = 0; b < blocks.Count; b++)
                {
                    List<int> cells = blocks[b];
                    var info = new BlockFillInfo { Block = b, Cells = cells.Count, BuildingsBefore = buildingCount[b] };
                    foreach (int i in cells) info.Center += new Vector2(i % w + .5f, i / w + .5f);
                    info.Center /= Mathf.Max(1, cells.Count);
                    var openCount = new Dictionary<char, int>();
                    var votes = new int[4];
                    foreach (int i in cells)
                    {
                        if (occupied[i]) info.BuildingCellsBefore++;
                        char open = OpenKind(i, tiles);
                        if (open != '.') { openCount[open] = openCount.TryGetValue(open, out int v) ? v + 1 : 1; info.OpenCells++; }
                        else if (reserved[i]) info.ReservedCells++;
                        else if (!occupied[i] && Frontage(i, out _)) info.RoadSideBefore++;
                        int t = TileAt(i % w, i / w, out _, out _);
                        if (t >= 0) votes[t]++;
                    }
                    int top = 0;
                    for (int t = 1; t < 4; t++) if (votes[t] > votes[top]) top = t;
                    info.Tile = votes[top] == 0 ? -1 : top;
                    char topOpen = '.';
                    int topOpenCount = 0;
                    foreach (var e in openCount) if (e.Value > topOpenCount || (e.Value == topOpenCount && e.Key < topOpen)) { topOpen = e.Key; topOpenCount = e.Value; }
                    info.Open = topOpen;
                    info.Use = BlockUse(cells, tiles, out info.UseFromLanduse);
                    info.Excluded = info.OpenCells >= config.OsmFillExcludeFraction * cells.Count;
                    info.Threshold = FillThreshold(info.Use);
                    info.Fillable = cells.Count - info.OpenCells - info.ReservedCells;
                    info.CoverBefore = info.Fillable > 0 ? info.BuildingCellsBefore / (float)info.Fillable : 1f;
                    info.Under = !info.Excluded && info.Fillable > 0 && info.CoverBefore < info.Threshold;
                    info.Target = info.Under && info.RoadSideBefore > 0;
                    if (info.Target)
                    {
                        foreach (int i in cells)
                        {
                            if (!FillableCell(i, tiles) || walkReserved[i] || !Frontage(i, out Vector2Int facing)) continue;
                            BuildingType type = PickFill(info.Use, fillRng);
                            if (!TryPlaceFillV7(i, type, tiles, frontDist))
                            {
                                bool placed = false;
                                foreach (BuildingType fallback in FillFallbacks(info.Use))
                                    if (TryPlaceFillV7(i, fallback, tiles, frontDist)) { placed = true; break; }
                                if (!placed) continue;
                            }
                            info.Added++;
                            if (info.Use == 'r' && fillRng.NextDouble() < config.CityV2HouseGapChance)
                            {
                                var side = new Vector2Int(facing.y, -facing.x);
                                int nx = i % w + side.x, ny = i / w + side.y;
                                if (g.InBounds(nx, ny)) gap[ny * w + nx] = true;
                            }
                        }
                        // 아직 기준 미달이면 옆 마당 칸(길가)에도 짓는다 — 안쪽(뒷마당)은 그대로.
                        if (Cover(cells) < info.Threshold)
                            foreach (int i in cells)
                            {
                                if (Cover(cells) >= info.Threshold) break;
                                if (!FillableCell(i, tiles, useGaps: true) || walkReserved[i] || !Frontage(i, out _)) continue;
                                BuildingType type = PickFill(info.Use, fillRng);
                                bool placed = TryPlaceFillV7(i, type, tiles, frontDist, useGaps: true);
                                if (!placed) foreach (BuildingType fallback in FillFallbacks(info.Use)) if (TryPlaceFillV7(i, fallback, tiles, frontDist, useGaps: true)) { placed = true; break; }
                                if (placed) info.Added++;
                            }
                        if (info.Tile >= 0) { stats.Tile[info.Tile].Filled += info.Added; stats.Tile[info.Tile].Placed += info.Added; }
                        stats.Placed += info.Added;
                    }
                    int after = 0, backyard = 0;
                    foreach (int i in cells)
                    {
                        if (occupied[i]) after++;
                        else if (OpenKind(i, tiles) == '.' && !reserved[i] && frontDist[i] > 0) backyard++;
                    }
                    info.BuildingCellsAfter = after;
                    info.CoverAfter = info.Fillable > 0 ? after / (float)info.Fillable : 1f;
                    info.BuildingsAfter = info.BuildingsBefore + info.Added;
                    info.BackyardCells = backyard;
                    foreach (int i in cells)
                    {
                        if (!FillableCell(i, tiles, useGaps: true) || walkReserved[i]) continue;
                        info.EmptyLeft++;
                        if (Frontage(i, out _)) info.EmptyRoadSideLeft++;
                    }
                    if (info.Under && info.CoverAfter < info.Threshold - 1e-4f)
                        info.UnderReason = !info.Target ? "도로에 맞닿은 빈 칸 없음"
                            : info.EmptyRoadSideLeft == 0 ? "길가 대지가 다 찼다(안쪽은 뒷마당)"
                            : "남은 길가 칸에 대지가 안 맞는다(폭 · 보행로)";
                    stats.Blocks.Add(info);
                }
                if (version >= 9) stats.Placed += FillOldRailStripV9(fillRng, tiles, frontDist, stats);
            }

            /// <summary>v7 주차장 판을 깔 수 있는 칸 — v6 규칙 + 보행로 · 진입로 칸 아님.</summary>
            private bool ParkingAllowedV7(int i) => walkReserved == null || !walkReserved[i];
        }
    }

    /// <summary>생성기 v7 「길 있음」 수치 — 조각별(검사 · 보고용).</summary>
    public sealed class OsmAccessStats
    {
        public sealed class TileCounts
        {
            /// <summary>보행로를 못 내 지운 OSM 건물(그중 옮긴 건물 · 큰 건물).</summary>
            public int Removed, RemovedMoved, RemovedBig;
            /// <summary>한 칸 두 채의 뒷집이 될 뻔해 안 지은 OSM 건물.</summary>
            public int SharedSkipped;
            /// <summary>지운 모델 건물의 이유 — 보도가 멀다 · 막힘 · 보도 없이 차도 · 도로 없음.</summary>
            public int FailFar, FailBlocked, FailNoSidewalk, FailNoRoad;
            public void CountModelFailure(int why) { if (why == 0) FailFar++; else if (why == 1) FailBlocked++; else if (why == 2) FailNoSidewalk++; else FailNoRoad++; }
            /// <summary>주차 타워 — OSM 다층 주차장 · 평지 주차장에서 · 차 입구를 못 내 보통 건물로 되돌린 OSM 다층 주차장 · 넓이가 되는 평지 주차장 · 그중 진입로 못 냄.</summary>
            public int TowersOsm, TowersFromLots, TowersReverted, TowerCandidates, TowerNoRamp;
        }
        public readonly TileCounts[] Tile;
        /// <summary>채우기 — 보행로를 못 내 그 자리에 안 놓은 대지 수(다른 크기 · 칸으로 다시 해 본다).</summary>
        public int FillRejected;
        public OsmAccessStats(int tiles)
        {
            Tile = new TileCounts[tiles];
            for (int i = 0; i < tiles; i++) Tile[i] = new TileCounts();
        }

        /// <summary>마지막으로 만든 v7 도시의 수치(검사 · 보고용 — 시뮬은 안 쓴다).</summary>
        public static OsmAccessStats Last { get; internal set; }
    }
}
