using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v6(2026-12-18 · 빈 블록 채우기 2차 · 사람 확인 「회색이 풀로 바뀌었을 뿐 건물 없는 블록이 여전히 많다」) — v5와 도로 · 물 · 소방서 ·
    /// OSM 건물 자리는 같고 두 가지를 더한다. v5 저장은 v5로 그대로 다시 만든다.
    ///   ① 도로 위로 떨어져 빠진 OSM 건물(외곽선 칸이 전부 도로 · 물 · 철도 · 소방서 대지) — <c>osmMoveMaxCells</c>칸 안에서 도로에 맞닿은 가장 가까운 빈 칸으로 옮겨 한 칸 건물로 살린다.
    ///   ② 빈 블록 채우기 — 공원 · 운동장 · 학교 · 주차장 · 묘지 · 녹지가 블록 칸의 <c>osmFillExcludeFraction</c> 이상이면 그 블록은 그대로 둔다. 나머지 블록은
    ///      건물이 덮는 칸이 기준(주택지 15% · 상업지 35% · 공업지 25% — 토지 이용이 없으면 조각 성격: ② ④ 주택 · ① 상업 · ③ 공업)보다 적으면
    ///      생성기 v3 대지 규칙 그대로(도로에 맞닿은 칸에서 깊이 · 옆으로 대지를 편다 · 주택가는 옆 마당 한 칸) 그 동네 종류의 기존 모델로 채운다.
    ///      주차장 · 열린 땅 칸에는 안 짓는다. 모든 대지는 도로에 맞닿는다(정면 칸이 길가).
    /// 무작위는 산불(<c>spotRng</c> · 건물 불 난수)과 지도 난수 어느 것과도 다른 흐름 하나(시드 ^ 상수)만 쓴다.
    /// </summary>
    public partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            /// <summary>도시 채우기 전용 난수 흐름의 시드 섞개(산불 · 지도 난수와 갈라 둔다).</summary>
            private const int FillSeedSalt = 0x6F1A_B10C;

            private readonly List<(OsmBuilding Source, int Tile)> droppedOther = new();

            /// <summary>v5 배치가 「기타」(도로 위로 떨어짐)로 뺀 건물을 기억한다(v6만 옮겨 살린다).</summary>
            private void RememberDroppedOther(OsmBuilding source, int tile)
            {
                if (version >= 6) droppedOther.Add((source, tile));
            }

            // ── ① 도로 위로 떨어진 건물 옮기기 ────────────────────────

            private void MoveDroppedV6(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                int reach = config.OsmMoveMaxCells;
                Vector4 heights = config.OsmDefaultHeightMeters;
                foreach (var (source, k) in droppedOther)
                {
                    Vector2Int o = tileOrigin[k];
                    Vector2 centroid = Vector2.zero;
                    foreach (Vector2Int c in source.Cells) centroid += new Vector2(o.x + c.x + .5f, o.y + c.y + .5f);
                    centroid /= Mathf.Max(1, source.Cells.Length);
                    int best = -1;
                    float bestD = float.MaxValue;
                    Vector2Int bestFacing = default;
                    var seen = new HashSet<int>();
                    foreach (Vector2Int c in source.Cells)
                        for (int dy = -reach; dy <= reach; dy++)
                            for (int dx = -reach; dx <= reach; dx++)
                            {
                                int x = o.x + c.x + dx, y = o.y + c.y + dy;
                                if (!InArea(x, y)) continue;
                                int i = y * w + x;
                                if (!seen.Add(i) || !FillableCell(i, tiles) || !Frontage(i, out Vector2Int facing)) continue;
                                float d = (new Vector2(x + .5f, y + .5f) - centroid).sqrMagnitude;
                                if (d > bestD || (d == bestD && i > best)) continue;
                                best = i; bestD = d; bestFacing = facing;
                            }
                    if (best < 0) continue;
                    var rect = new RectInt(best % w, best / w, 1, 1);
                    BuildingType type = ClassifyV4(source, rect, heights, out _, out float meters, out ExtrudeStyle style);
                    Occupy(rect);
                    buildings.Add(new BuildingPlan(rect, BuildingTypes.HeightOf(type), type, bestFacing, 0, null, 0, meters, style, null, BuildingOrigin.Moved));
                    stats.Tile[k].Dropped[(int)OsmDrop.Other]--;
                    stats.Tile[k].Moved++;
                    stats.Tile[k].Placed++;
                    stats.Placed++;
                }
            }

            // ── ② 빈 블록 채우기 ───────────────────────────────────────

            /// <summary>
            /// 칸의 열린 땅 글자 — p 공원 · t 운동장 · s 학교 · m 묘지(OSM) · P 주차장 · g 녹지(OSM 녹지 칸 · 토지 이용 녹지 · 공원 구역) · . 아님.
            /// </summary>
            private char OpenKind(int i, IReadOnlyList<OsmTile> tiles)
            {
                int x = i % w, y = i / w;
                int k = TileAt(x, y, out int lx, out int ly);
                char open = k >= 0 ? tiles[k].OpenAt(lx, ly) : '.';
                if (open != '.') return open;
                if (osmParking[i]) return 'P';
                if (osmGreen[i] || zone[i] == (byte)CityZone.Park) return 'g';
                return '.';
            }

            /// <summary>채워도 되는 칸 — 블록 안 · 빈 칸(건물 · 예약 · 옆 마당 아님 — useGaps면 옆 마당도) · 열린 땅 · 주차장 아님.</summary>
            private bool FillableCell(int i, IReadOnlyList<OsmTile> tiles, bool useGaps = false) =>
                blockId[i] >= 0 && !occupied[i] && !reserved[i] && (useGaps || !gap[i]) && OpenKind(i, tiles) == '.' && (plazaCell == null || !plazaCell[i]) && (lotCell == null || !lotCell[i]);

            /// <summary>블록 성격(채움 기준) — 토지 이용 r · c · i 중 가장 많은 것, 없으면 조각 성격(① 상업 · ③ 공업 · ② ④ 주거).</summary>
            private char BlockUse(List<int> cells, IReadOnlyList<OsmTile> tiles, out bool fromLanduse)
            {
                int r = 0, c = 0, ind = 0;
                var perTile = new int[4];
                foreach (int i in cells)
                {
                    int k = TileAt(i % w, i / w, out int lx, out int ly);
                    if (k < 0) continue;
                    perTile[k]++;
                    switch (tiles[k].LanduseAt(lx, ly)) { case 'r': r++; break; case 'c': c++; break; case 'i': ind++; break; }
                }
                fromLanduse = r + c + ind > 0;
                if (fromLanduse) return r >= c && r >= ind ? 'r' : c >= ind ? 'c' : 'i';
                int top = 0;
                for (int k = 1; k < 4; k++) if (perTile[k] > perTile[top]) top = k;
                return top switch { 0 => 'c', 2 => 'i', _ => 'r' };
            }

            private float FillThreshold(char use) => use switch
            {
                'c' => config.OsmFillCoverCommercial,
                'i' => config.OsmFillCoverIndustrial,
                _ => config.OsmFillCoverResidential,
            };

            /// <summary>블록마다 채움 수치를 세고, fill이면 기준 미달 블록을 채운다(v5는 세기만 — 검사의 「전」 표).</summary>
            private void FillBlocksV6(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats, bool fill)
            {
                var fillRng = new System.Random(config.Seed ^ FillSeedSalt);
                tilesForCover = tiles;
                stats.Blocks.Clear();
                // 블록별 건물 수(정면 사각형 가운데 칸으로 센다)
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
                    int tileVotes0 = 0, tileVotes1 = 0, tileVotes2 = 0, tileVotes3 = 0;
                    foreach (int i in cells)
                    {
                        if (occupied[i]) info.BuildingCellsBefore++;
                        char open = OpenKind(i, tiles);
                        if (open != '.') { openCount[open] = openCount.TryGetValue(open, out int v) ? v + 1 : 1; info.OpenCells++; }
                        else if (reserved[i]) info.ReservedCells++;
                        else if (!occupied[i] && Frontage(i, out _)) info.RoadSideBefore++;
                        switch (TileAt(i % w, i / w, out _, out _)) { case 0: tileVotes0++; break; case 1: tileVotes1++; break; case 2: tileVotes2++; break; case 3: tileVotes3++; break; }
                    }
                    int maxVotes = Mathf.Max(Mathf.Max(tileVotes0, tileVotes1), Mathf.Max(tileVotes2, tileVotes3));
                    info.Tile = maxVotes == 0 ? -1 : maxVotes == tileVotes0 ? 0 : maxVotes == tileVotes1 ? 1 : maxVotes == tileVotes2 ? 2 : 3;
                    char topOpen = '.';
                    int topOpenCount = 0;
                    foreach (var e in openCount) if (e.Value > topOpenCount || (e.Value == topOpenCount && e.Key < topOpen)) { topOpen = e.Key; topOpenCount = e.Value; }
                    info.Open = topOpen;
                    info.Use = BlockUse(cells, tiles, out info.UseFromLanduse);
                    info.Excluded = info.OpenCells >= config.OsmFillExcludeFraction * cells.Count;
                    info.Threshold = FillThreshold(info.Use);
                    info.Fillable = cells.Count - info.OpenCells - info.ReservedCells;   // 소방서 대지(차고 앞 마당)는 빈 땅이 아니다
                    info.CoverBefore = info.Fillable > 0 ? info.BuildingCellsBefore / (float)info.Fillable : 1f;
                    info.Under = !info.Excluded && info.Fillable > 0 && info.CoverBefore < info.Threshold;
                    // 도로에 맞닿은 빈 칸이 하나도 없는 블록은 대지를 낼 수 없다(모든 대지는 도로에 맞닿는다) — 대상에서 빼고 따로 센다.
                    info.Target = info.Under && info.RoadSideBefore > 0;
                    if (info.Target && fill)
                    {
                        foreach (int i in cells)
                        {
                            if (!FillableCell(i, tiles) || !Frontage(i, out Vector2Int facing)) continue;
                            BuildingType type = PickFill(info.Use, fillRng);
                            if (!TryPlaceFill(i, type, tiles))
                            {
                                bool placed = false;
                                foreach (BuildingType fallback in FillFallbacks(info.Use))
                                    if (TryPlaceFill(i, fallback, tiles)) { placed = true; break; }
                                if (!placed) continue;
                            }
                            info.Added++;
                            if (info.Use == 'r' && fillRng.NextDouble() < config.CityV2HouseGapChance)
                            {
                                // 집 옆 한 칸은 마당으로 — 도로를 따라 다음 칸(생성기 v3와 같은 규칙).
                                var side = new Vector2Int(facing.y, -facing.x);
                                int nx = i % w + side.x, ny = i / w + side.y;
                                if (g.InBounds(nx, ny)) gap[ny * w + nx] = true;
                            }
                        }
                        // 아직 기준 미달이면 — ② 옆 마당 칸에도 짓는다 ③ 채운 대지를 도로 반대쪽(깊이)으로 한 줄씩 늘린다(대지는 그대로 길가에서 시작한다).
                        if (Cover(cells) < info.Threshold)
                            foreach (int i in cells)
                            {
                                if (Cover(cells) >= info.Threshold) break;
                                if (!FillableCell(i, tiles, useGaps: true) || !Frontage(i, out _)) continue;
                                BuildingType type = PickFill(info.Use, fillRng);
                                bool placed = TryPlaceFill(i, type, tiles, useGaps: true);
                                if (!placed) foreach (BuildingType fallback in FillFallbacks(info.Use)) if (TryPlaceFill(i, fallback, tiles, useGaps: true)) { placed = true; break; }
                                if (placed) info.Added++;
                            }
                        for (int round = 0; round < 4 && Cover(cells) < info.Threshold; round++)
                        {
                            bool grew = false;
                            for (int p = 0; p < buildings.Count && Cover(cells) < info.Threshold; p++)
                            {
                                BuildingPlan plan = buildings[p];
                                if (plan.Origin != BuildingOrigin.Filled) continue;
                                Vector2Int c = Vector2Int.FloorToInt(plan.Footprint.center);
                                if (blockId[c.y * w + c.x] != b) continue;
                                if (TryDeepen(p, tiles)) { grew = true; info.Deepened++; }
                            }
                            if (!grew) break;
                        }
                        if (info.Tile >= 0) { stats.Tile[info.Tile].Filled += info.Added; stats.Tile[info.Tile].Placed += info.Added; }
                        stats.Placed += info.Added;
                    }
                    int after = 0;
                    foreach (int i in cells) if (occupied[i]) after++;
                    info.BuildingCellsAfter = after;
                    info.CoverAfter = info.Fillable > 0 ? after / (float)info.Fillable : 1f;
                    info.BuildingsAfter = info.BuildingsBefore + info.Added;
                    foreach (int i in cells)
                    {
                        if (!FillableCell(i, tiles, useGaps: true)) continue;
                        info.EmptyLeft++;
                        if (Frontage(i, out _)) info.EmptyRoadSideLeft++;
                    }
                    stats.Blocks.Add(info);
                }
            }

            private float Cover(List<int> cells)
            {
                int built = 0, fillable = 0;
                foreach (int i in cells)
                {
                    if (OpenKind(i, tilesForCover) != '.' || reserved[i]) continue;
                    fillable++;
                    if (occupied[i]) built++;
                }
                return fillable > 0 ? built / (float)fillable : 1f;
            }

            private IReadOnlyList<OsmTile> tilesForCover;

            /// <summary>채운 대지 하나를 도로 반대쪽(깊이)으로 한 줄 늘린다 — 늘린 줄이 전부 같은 블록 · 채워도 되는 칸일 때만. 정면 칸 줄은 그대로 길가.</summary>
            private bool TryDeepen(int index, IReadOnlyList<OsmTile> tiles)
            {
                BuildingPlan plan = buildings[index];
                RectInt r = plan.Footprint;
                Vector2Int depth = -plan.Facing;
                RectInt row = depth.x > 0 ? new RectInt(r.xMax, r.yMin, 1, r.height) : depth.x < 0 ? new RectInt(r.xMin - 1, r.yMin, 1, r.height)
                            : depth.y > 0 ? new RectInt(r.xMin, r.yMax, r.width, 1) : new RectInt(r.xMin, r.yMin - 1, r.width, 1);
                int block = blockId[Vector2Int.FloorToInt(r.center).y * w + Vector2Int.FloorToInt(r.center).x];
                foreach (Vector2Int c in row.allPositionsWithin)
                {
                    if (!g.InBounds(c.x, c.y)) return false;
                    int j = c.y * w + c.x;
                    if (blockId[j] != block || !FillableCell(j, tiles, useGaps: true)) return false;
                }
                Occupy(row);
                var grown = new RectInt(Mathf.Min(r.xMin, row.xMin), Mathf.Min(r.yMin, row.yMin), 0, 0);
                grown.xMax = Mathf.Max(r.xMax, row.xMax);
                grown.yMax = Mathf.Max(r.yMax, row.yMax);
                buildings[index] = new BuildingPlan(grown, plan.Height, plan.Type, plan.Facing, plan.Variant, null, 0, 0f, plan.Style, null, BuildingOrigin.Filled);
                return true;
            }

            /// <summary>그 동네 종류의 기존 모델(사람 지시) — 주택지 = 단독 · 목조주택 / 상업지 = 빌라 · 아파트 · 상가 / 공업지 = 창고 · 공장. 비율은 임시.</summary>
            private static BuildingType PickFill(char use, System.Random random)
            {
                double r = random.NextDouble();
                return use switch
                {
                    'c' => r < .25 ? BuildingType.Villa : r < .45 ? BuildingType.Apartment : r < .75 ? BuildingType.ShopLow : BuildingType.ShopMid,
                    'i' => r < .6 ? BuildingType.Warehouse : BuildingType.Factory,
                    _ => r < .55 ? BuildingType.House : BuildingType.WoodenHouse,
                };
            }

            /// <summary>큰 대지가 안 들어갈 때 차례로 — 같은 동네 종류 안에서 작은 것.</summary>
            private static IEnumerable<BuildingType> FillFallbacks(char use) => use switch
            {
                'c' => new[] { BuildingType.ShopLow, BuildingType.Villa },
                'i' => new[] { BuildingType.Factory, BuildingType.Warehouse },
                _ => new[] { BuildingType.House, BuildingType.WoodenHouse },
            };

            /// <summary>
            /// 생성기 v3 <see cref="TryPlace"/>와 같은 규칙(정면 칸 i에서 깊이 · 옆으로) — 대지 크기는 v3 크기 → v2 크기 → 한 칸 차례로 줄여 본다.
            /// 칸은 같은 블록 · 채워도 되는 칸이어야 한다. 정면 칸이 길가라 대지는 늘 도로에 맞닿는다.
            /// </summary>
            private bool TryPlaceFill(int i, BuildingType type, IReadOnlyList<OsmTile> tiles, bool useGaps = false)
            {
                if (building == null || !Frontage(i, out Vector2Int facing)) return false;
                var sizes = new List<Vector2Int> { BuildingTypes.CellsOf(type, 3) };
                if (!sizes.Contains(BuildingTypes.CellsOf(type))) sizes.Add(BuildingTypes.CellsOf(type));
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
                                if (blockId[j] != b || !FillableCell(j, tiles, useGaps)) { fits = false; break; }
                                x0 = Mathf.Min(x0, c.x); y0 = Mathf.Min(y0, c.y); x1 = Mathf.Max(x1, c.x); y1 = Mathf.Max(y1, c.y);
                            }
                        if (!fits) continue;
                        var footprint = new RectInt(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                        Occupy(footprint);
                        buildings.Add(new BuildingPlan(footprint, BuildingTypes.HeightOf(type), type, facing, 0, null, 0, 0f, ExtrudeStyle.Commercial, null, BuildingOrigin.Filled));
                        return true;
                    }
                return false;
            }

            // ── ③ 주차장 ───────────────────────────────────────────────

            /// <summary>
            /// OSM 주차장 외곽선마다 판 · 주차칸(<see cref="ParkingLayout"/>). 판을 까는 칸 = 도시 사각 · 블록 안 · 건물 · 소방서 대지 · 철도 · 물 · 도로 아님(보도는 도로 칸 안에 그린다).
            /// 입구 쪽 「가장 가까운 도로」는 칸에서 도시 길까지 칸 수(4방향 넓히기)로 잰다. 세운 차는 시드를 섞은 해시(산불 · 지도 난수와 별개).
            /// </summary>
            private List<ParkingLot> BuildParkingV6(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                var roadDistance = new float[n];
                var queue = new Queue<int>();
                for (int i = 0; i < n; i++)
                {
                    roadDistance[i] = float.MaxValue;
                    if (IsCityRoad(i) && !bridge[i]) { roadDistance[i] = 0f; queue.Enqueue(i); }
                }
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    foreach (Vector2Int d in Four)
                    {
                        int nx = i % w + d.x, ny = i / w + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (roadDistance[j] <= roadDistance[i] + 1f) continue;
                        roadDistance[j] = roadDistance[i] + 1f;
                        queue.Enqueue(j);
                    }
                }
                bool Allowed(int x, int y)
                {
                    if (!InArea(x, y)) return false;
                    int i = y * w + x;
                    return blockId[i] >= 0 && !occupied[i] && !reserved[i] && !rail[i] && !Water(i) && !IsCityRoad(i) && (version < 7 || ParkingAllowedV7(i));
                }
                float Road(int x, int y) => g.InBounds(x, y) ? roadDistance[y * w + x] : float.MaxValue;
                var lots = new List<ParkingLot>();
                int seed = config.Seed ^ FillSeedSalt ^ 0x2A11;
                for (int k = 0; k < tiles.Count; k++)
                    for (int lotIndex = 0; lotIndex < tiles[k].Lots.Count; lotIndex++)
                    {
                        Vector2[] ring = tiles[k].Lots[lotIndex];
                        stats.Tile[k].ParkingOsm++;
                        if (version >= 7 && towerLots.Contains((k, lotIndex))) { stats.Tile[k].ParkingTowers++; continue; }   // 주차 타워가 됐다
                        var outline = new Vector2[ring.Length];
                        for (int p = 0; p < ring.Length; p++) outline[p] = ring[p] + tileOrigin[k];
                        ParkingLot lot = ParkingLayout.Build(lots.Count, outline, config.CellSizeMeters, Allowed, Road, config.OsmParkedCarFraction, seed, out int reason);
                        if (lot == null) { stats.Tile[k].ParkingDropped++; if (reason == 1) stats.Tile[k].ParkingNoLand++; else if (reason == 2) stats.Tile[k].ParkingTooThin++; continue; }
                        lots.Add(lot);
                        stats.Tile[k].ParkingLots++;
                        stats.Tile[k].ParkingStalls += lot.Stalls.Count;
                        if (lot.Stalls.Count == 0) stats.Tile[k].ParkingPlateOnly++;
                        foreach (ParkingStall s in lot.Stalls) if (s.Car) stats.Tile[k].ParkedCars++;
                    }
                return lots;
            }

            private void Occupy(RectInt footprint)
            {
                foreach (Vector2Int c in footprint.allPositionsWithin)
                {
                    int j = c.y * w + c.x;
                    occupied[j] = true;
                    g.cells[j].fuel = building;
                    g.cells[j].fuelAmount = building.FuelAmount;
                }
            }
        }
    }

    /// <summary>생성기 v6 빈 블록 채우기 — 블록 하나의 수치(검사 · 보고용).</summary>
    public sealed class BlockFillInfo
    {
        public int Block, Tile, Cells, OpenCells, Fillable, BuildingsBefore, BuildingCellsBefore, BuildingCellsAfter, BuildingsAfter, Added;
        /// <summary>기준을 채우려 도로 반대쪽으로 한 줄씩 늘린 대지 수(같은 대지를 여러 번 늘리면 그만큼).</summary>
        public int Deepened;
        /// <summary>생성기 v7 — 길가 대지 한 겹 밖(도로까지 칸 수 ≥ 1)의 빈 칸 = 뒷마당 · 채운 뒤에도 기준 미달이면 그 이유.</summary>
        public int BackyardCells;
        public string UnderReason;
        /// <summary>채운 뒤 남은 빈 칸(채워도 되는 칸) · 그중 도로에 맞닿은 칸 — 0이면 길가 대지를 더 낼 자리가 없다.</summary>
        public int EmptyLeft, EmptyRoadSideLeft;
        /// <summary>소방서 대지(예약) 칸 · 채우기 전 도로에 맞닿은 빈 칸.</summary>
        public int ReservedCells, RoadSideBefore;
        /// <summary>기준 미달이었다(열린 땅 블록 제외). Target = Under이고 도로에 맞닿은 빈 칸이 있어 채울 수 있는 블록.</summary>
        public bool Under;
        /// <summary>가장 많은 열린 땅 글자(p 공원 · t 운동장 · s 학교 · m 묘지 · P 주차장 · g 녹지 · . 없음).</summary>
        public char Open;
        /// <summary>채움 기준 성격(r 주거 · c 상업 · i 공업).</summary>
        public char Use;
        /// <summary>성격을 OSM 토지 이용에서 읽었나(아니면 조각 성격).</summary>
        public bool UseFromLanduse;
        /// <summary>열린 땅 · 주차장이 블록의 기준 비율 이상이라 채우지 않는 블록.</summary>
        public bool Excluded;
        /// <summary>채운 블록(기준 미달이었다).</summary>
        public bool Target;
        public float Threshold, CoverBefore, CoverAfter;
        /// <summary>블록 칸 가운데의 평균(격자 좌표 · 캡처 자리).</summary>
        public Vector2 Center;
    }
}
