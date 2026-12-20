using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 생성기 v5(2026-12-18 · 사람 확인 「도심 블록 여러 개가 건물 없이 회색 포장 바닥만」) — v4(스포캔 OSM 조각 넷)와 도로 · 물 · 소방서 · 소화전은 같고
    /// 건물과 땅만 다르다. v4 저장은 v4로 그대로 다시 만든다.
    ///   · 여러 칸에 걸친 OSM 건물은 지우지 않고 <b>건물 하나</b> — 외곽선(같은 블록 · 4방향으로 이어진 가장 큰 덩어리) 전체를 사각형 몇 개로 나눠 든다.
    ///     도로 접근은 외곽선 전체로 잰다(어느 칸이든 차가 다니는 도로에 맞닿거나 한 칸 사이면 된다 · 한 칸 사이면 그 칸을 앞마당으로 넣는다).
    ///     정면 사각형(<see cref="BuildingPlan.Footprint"/>) = 도로에 맞닿은 사각형 중 길 등급 · 맞닿은 칸 · 넓이가 가장 큰 것.
    ///   · 한 칸에 작은 집 둘 — 앞 집이 1칸짜리 낮은 주거이고 뒤 집도 낮은 주거이며 두 모델이 칸 안에 앞뒤로 겹치지 않고 들어가면 두 채(칸의 도로 쪽 · 뒤쪽 절반).
    ///   · 원래 건물이 없는 땅 — OSM 주차장(amenity=parking · landuse=parking) = 주차장 바닥(아스팔트 + 흰 주차선), 녹지(leisure=park … · landuse=grass …) = 공원 풀,
    ///     그 밖의 블록 안 빈 땅 = 회색 포장 대신 풀 바닥.
    /// </summary>
    public partial class FireGrid
    {
        private sealed partial class CityV2Builder
        {
            private void MarkOsmLandV5(IReadOnlyList<OsmTile> tiles)
            {
                for (int k = 0; k < tiles.Count; k++)
                    for (int ly = 0; ly < tileSize; ly++)
                        for (int lx = 0; lx < tileSize; lx++)
                        {
                            int li = tiles[k].Index(lx, ly), i = (tileOrigin[k].y + ly) * w + tileOrigin[k].x + lx;
                            if (tiles[k].Parking[li]) osmParking[i] = true;
                            if (tiles[k].Green[li] || tiles[k].Landuse[li] == 'g') osmGreen[i] = true;
                        }
            }

            private void PlaceOsmBuildingsV5(IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
            {
                var order = new List<(int tile, int index)>();
                stats.Tile = new OsmTileStats[tiles.Count];
                for (int k = 0; k < tiles.Count; k++)
                {
                    stats.Tile[k] = new OsmTileStats { Origin = tileOrigin[k], Size = tileSize };
                    for (int b = 0; b < tiles[k].Buildings.Count; b++)
                    {
                        stats.OsmBuildings++;
                        stats.Tile[k].Osm++;
                        if (tiles[k].Buildings[b].Cut) { stats.DroppedCut++; stats.Tile[k].Drop(OsmDrop.Seam); continue; }
                        order.Add((k, b));
                    }
                }
                order.Sort((p, q) =>
                {
                    int a = tiles[q.tile].Buildings[q.index].AreaSquareMeters.CompareTo(tiles[p.tile].Buildings[p.index].AreaSquareMeters);
                    return a != 0 ? a : p.tile != q.tile ? p.tile.CompareTo(q.tile) : p.index.CompareTo(q.index);
                });
                Vector4 heights = config.OsmDefaultHeightMeters;
                var single = new Dictionary<int, int>();   // 1칸짜리 낮은 주거(아직 짝 없음) — 칸 → buildings 번호
                foreach ((int k, int index) in order)
                {
                    OsmBuilding source = tiles[k].Buildings[index];
                    Vector2Int o = tileOrigin[k];
                    var free = new HashSet<int>();
                    var perBlock = new Dictionary<int, int>();
                    bool overlap = false;
                    foreach (Vector2Int c in source.Cells)
                    {
                        int x = o.x + c.x, y = o.y + c.y, i = y * w + x;
                        if (InArea(x, y) && occupied[i]) overlap = true;
                        if (!InArea(x, y) || blockId[i] < 0 || occupied[i] || reserved[i]) continue;
                        free.Add(i);
                        perBlock[blockId[i]] = perBlock.TryGetValue(blockId[i], out int v) ? v + 1 : 1;
                    }
                    stats.Tile[k].OsmCells += source.Cells.Length;
                    int block = -1, most = 0;
                    foreach (var e in perBlock) if (e.Value > most || (e.Value == most && e.Key < block)) { block = e.Key; most = e.Value; }
                    if (block < 0)
                    {
                        if (overlap && version >= 7 && TryShareCell(source, o, heights, single, stats.Tile[k], dryRun: true))
                        {
                            // v7 — 한 칸 두 채의 뒷집은 앞집에 막혀 보도로 가는 곧은 길이 없다(2026-12-19 「길 있음」 새 정의). 안 짓는다.
                            stats.Tile[k].Drop(OsmDrop.Walkway);
                            access.Tile[k].SharedSkipped++;
                            continue;
                        }
                        if (overlap && TryShareCell(source, o, heights, single, stats.Tile[k])) continue;
                        stats.DroppedNoLand++;
                        stats.Tile[k].Drop(overlap ? OsmDrop.OnePerCell : OsmDrop.Other);
                        if (!overlap) RememberDroppedOther(source, k);
                        continue;
                    }
                    HashSet<int> outline = LargestComponent(free, block);

                    // 도로 접근 — 외곽선 어느 칸이든 차가 다니는 도로에 맞닿거나, 한 칸(같은 블록 · 빈 칸) 사이면 그 칸을 앞마당으로 넣는다.
                    if (!TouchesRoad(outline))
                    {
                        int yard = BestYardCell(outline, block);
                        if (yard < 0)
                        {
                            stats.DroppedNoRoad++;
                            stats.Tile[k].Drop(OsmDrop.RoadAccess);
                            continue;
                        }
                        outline.Add(yard);
                        stats.FrontYards++;
                    }
                    List<RectInt> parts = Decompose(outline);
                    int main = -1, bestRank = 0, bestCount = 0, bestArea = 0;
                    Vector2Int facing = default;
                    for (int p = 0; p < parts.Count; p++)
                    {
                        if (!FacingCount(parts[p], out Vector2Int d, out int rank, out int count)) continue;
                        int area = parts[p].width * parts[p].height;
                        if (rank < bestRank || (rank == bestRank && (count < bestCount || (count == bestCount && area <= bestArea)))) continue;
                        main = p; bestRank = rank; bestCount = count; bestArea = area; facing = d;
                    }
                    if (main < 0)
                    {
                        // 길에 맞닿은 칸이 외곽선 안쪽 모서리뿐(사각형 변 바깥이 같은 건물) — 일어나지 않아야 한다. 안전하게 뺀다.
                        stats.DroppedNoRoad++;
                        stats.Tile[k].Drop(OsmDrop.RoadAccess);
                        continue;
                    }
                    RectInt front = parts[main];
                    parts.RemoveAt(main);
                    BuildingType type = ClassifyV4(source, front, heights, out bool knownHeight, out float heightMeters, out ExtrudeStyle style);
                    if (knownHeight) stats.WithHeight++;
                    if (version >= 7 && source.MultiStoreyParking)
                    {
                        // OSM 다층 주차장 — 주차 타워(외곽선 그대로 · 층 수 × 층 높이 · 불 안 남). 차 입구를 못 내면 CheckOsmAccessV7이 보통 건물로 되돌린다.
                        type = BuildingType.ParkingTower;
                        style = ExtrudeStyle.ParkingTower;
                        heightMeters = config.ParkingTowerFloors * config.ParkingTowerFloorMeters;
                    }
                    int inside = 0;
                    foreach (int j in outline)
                    {
                        occupied[j] = true;
                        g.cells[j].fuel = building;
                        g.cells[j].fuelAmount = building.FuelAmount;
                        if (free.Contains(j)) inside++;
                    }
                    // 외곽선(그리기 전용 · 2칸 이상) — 조각 칸 좌표 → 격자 좌표.
                    Vector2[] ring = null;
                    if (outline.Count > 1 && source.Outline != null)
                    {
                        ring = new Vector2[source.Outline.Length];
                        for (int r = 0; r < ring.Length; r++) ring[r] = source.Outline[r] + (Vector2)o;
                    }
                    buildings.Add(new BuildingPlan(front, BuildingTypes.HeightOf(type), type, facing, 0, parts.Count > 0 ? parts.ToArray() : null, 0, heightMeters, style, ring));
                    stats.Tile[k].Placed++;
                    stats.Tile[k].PlacedCells += inside;
                    if (outline.Count > 1) stats.Tile[k].MultiModel++;
                    if (outline.Count == 1 && BuildingTypes.IsSmallHouse(type)) single[front.y * w + front.x] = buildings.Count - 1;
                }
                stats.Placed = buildings.Count;
            }

            /// <summary>
            /// 한 칸 두 채 — 이 OSM 건물의 칸 중 이미 1칸짜리 낮은 주거가 선 칸이 있고, 두 집 다 낮은 주거이고, 두 모델을 칸 안에 앞뒤로 겹치지 않게 놓을 수 있으면
            /// 앞 집 = 칸의 도로 쪽 절반 · 이 집 = 뒤쪽 절반. 모델은 늘리거나 줄이지 않은 크기로 잰다(깊이 합 · 폭이 칸의 96% 안).
            /// </summary>
            private bool TryShareCell(OsmBuilding source, Vector2Int o, Vector4 heights, Dictionary<int, int> single, OsmTileStats tileStats, bool dryRun = false)
            {
                float room = config.CellSizeMeters * .96f;
                foreach (Vector2Int c in source.Cells)
                {
                    int x = o.x + c.x, y = o.y + c.y, i = y * w + x;
                    if (!InArea(x, y) || !single.TryGetValue(i, out int firstIndex)) continue;
                    BuildingPlan first = buildings[firstIndex];
                    BuildingType type = ClassifyV4(source, first.Footprint, heights, out bool knownHeight);
                    if (!BuildingTypes.IsSmallHouse(type)) continue;
                    if (!PairVariants(first.Type, type, room, out byte vFirst, out byte vSecond)) continue;
                    if (dryRun) return true;
                    if (knownHeight) { }   // 높이는 종류를 정하는 데만 쓴다(통계는 지은 집 기준이라 안 센다)
                    buildings[firstIndex] = new BuildingPlan(first.Footprint, first.Height, first.Type, first.Facing, vFirst, null, 1, first.HeightMeters, first.Style);
                    ClassifyV4(source, first.Footprint, heights, out _, out float secondMeters, out ExtrudeStyle secondStyle);
                    buildings.Add(new BuildingPlan(first.Footprint, BuildingTypes.HeightOf(type), type, first.Facing, vSecond, null, 2, secondMeters, secondStyle));
                    single.Remove(i);
                    tileStats.Placed++;
                    tileStats.SharedCell++;
                    return true;
                }
                return false;
            }

            /// <summary>두 종류에서 칸 안에 앞뒤로 들어가는 모델 변형 짝 — 본래 모델(변형 0)에 가까운 짝이 먼저.</summary>
            private static bool PairVariants(BuildingType a, BuildingType b, float room, out byte va, out byte vb)
            {
                va = vb = 0;
                string[] ia = BuildingTypes.ModelIds(a), ib = BuildingTypes.ModelIds(b);
                if (ia == null || ib == null) return false;
                int best = int.MaxValue;
                for (int x = 0; x < ia.Length; x++)
                    for (int y = 0; y < ib.Length; y++)
                    {
                        Vector2 fa = BuildingTypes.HouseModelFootprintMeters(ia[x]), fb = BuildingTypes.HouseModelFootprintMeters(ib[y]);
                        if (fa.x <= 0f || fb.x <= 0f) continue;
                        if (fa.y + fb.y > room || Mathf.Max(fa.x, fb.x) > room) continue;
                        int score = x + y;
                        if (score >= best) continue;
                        best = score; va = (byte)x; vb = (byte)y;
                    }
                return best != int.MaxValue;
            }

            /// <summary>칸 모음에서 block 안 · 4방향으로 이어진 가장 큰 덩어리(같으면 가장 작은 칸 번호를 가진 덩어리 — 결정론).</summary>
            private HashSet<int> LargestComponent(HashSet<int> cellsIn, int block)
            {
                var sorted = new List<int>();
                foreach (int i in cellsIn) if (blockId[i] == block) sorted.Add(i);
                sorted.Sort();
                var seen = new HashSet<int>();
                HashSet<int> best = null;
                var stack = new Stack<int>();
                foreach (int start in sorted)
                {
                    if (!seen.Add(start)) continue;
                    var comp = new HashSet<int> { start };
                    stack.Push(start);
                    while (stack.Count > 0)
                    {
                        int at = stack.Pop(), x = at % w, y = at / w;
                        foreach (Vector2Int d in Four)
                        {
                            int nx = x + d.x, ny = y + d.y;
                            if (!g.InBounds(nx, ny)) continue;
                            int j = ny * w + nx;
                            if (!cellsIn.Contains(j) || blockId[j] != block || !seen.Add(j)) continue;
                            comp.Add(j);
                            stack.Push(j);
                        }
                    }
                    if (best == null || comp.Count > best.Count) best = comp;
                }
                return best ?? new HashSet<int>();
            }

            private bool TouchesRoad(HashSet<int> outline)
            {
                foreach (int i in outline)
                {
                    int x = i % w, y = i / w;
                    foreach (Vector2Int d in Four) if (ValidRoad(x + d.x, y + d.y)) return true;
                }
                return false;
            }

            /// <summary>외곽선 바로 옆 빈 칸(같은 블록) 중 도로에 맞닿은 칸 — 길 등급이 가장 높은 · 칸 번호가 가장 작은 것. 없으면 −1.</summary>
            private int BestYardCell(HashSet<int> outline, int block)
            {
                int best = -1, bestRank = 0;
                var sorted = new List<int>(outline);
                sorted.Sort();
                foreach (int i in sorted)
                {
                    int x = i % w, y = i / w;
                    foreach (Vector2Int d in Four)
                    {
                        int nx = x + d.x, ny = y + d.y;
                        if (!g.InBounds(nx, ny)) continue;
                        int j = ny * w + nx;
                        if (outline.Contains(j) || blockId[j] != block || occupied[j] || reserved[j]) continue;
                        int rank = 0;
                        foreach (Vector2Int e in Four)
                            if (ValidRoad(nx + e.x, ny + e.y)) rank = Mathf.Max(rank, Rank(cls[(ny + e.y) * w + nx + e.x]));
                        if (rank > bestRank || (rank == bestRank && rank > 0 && j < best)) { best = j; bestRank = rank; }
                    }
                }
                return bestRank > 0 ? best : -1;
            }

            /// <summary>칸 모음을 사각형들로 — 남은 칸에서 가장 큰 사각형을 차례로 떼어 낸다(결정론).</summary>
            private List<RectInt> Decompose(HashSet<int> outline)
            {
                var left = new HashSet<int>(outline);
                var parts = new List<RectInt>();
                while (left.Count > 0)
                {
                    RectInt r = LargestRectIn(left);
                    if (r.width <= 0) break;
                    parts.Add(r);
                    foreach (Vector2Int c in r.allPositionsWithin) left.Remove(c.y * w + c.x);
                }
                return parts;
            }

            /// <summary>칸 모음 안에서 칸 수가 가장 많은 직사각형 — 높이 막대 방식(블록 검사 없이).</summary>
            private RectInt LargestRectIn(HashSet<int> cellsIn)
            {
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
                foreach (int i in cellsIn) { int x = i % w, y = i / w; x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y); }
                if (x0 == int.MaxValue) return default;
                int bw = x1 - x0 + 1;
                var heights = new int[bw];
                RectInt best = default;
                int bestArea = 0;
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++) heights[x - x0] = cellsIn.Contains(y * w + x) ? heights[x - x0] + 1 : 0;
                    for (int a = 0; a < bw; a++)
                    {
                        int minH = int.MaxValue;
                        for (int b = a; b < bw && heights[b] > 0; b++)
                        {
                            minH = Mathf.Min(minH, heights[b]);
                            int ar = minH * (b - a + 1);
                            if (ar > bestArea) { bestArea = ar; best = new RectInt(x0 + a, y - minH + 1, b - a + 1, minH); }
                        }
                    }
                }
                return best;
            }

            /// <summary>사각형의 도로에 맞닿은 변 — 길 등급 · 칸 수가 가장 큰 변(<see cref="FacingV4"/>와 같은 규칙에 등급 · 칸 수를 돌려준다).</summary>
            private bool FacingCount(RectInt r, out Vector2Int facing, out int bestRank, out int bestCount)
            {
                facing = default;
                bestRank = 0;
                bestCount = 0;
                foreach (Vector2Int d in Four)
                {
                    int rank = 0, count = 0;
                    foreach (Vector2Int c in SideCells(r, d, 1))
                    {
                        if (!ValidRoad(c.x, c.y)) continue;
                        count++;
                        rank = Mathf.Max(rank, Rank(cls[c.y * w + c.x]));
                    }
                    if (count == 0 || rank < bestRank || (rank == bestRank && count <= bestCount)) continue;
                    bestRank = rank;
                    bestCount = count;
                    facing = d;
                }
                return bestRank > 0;
            }

            /// <summary>원래 건물이 없는 땅 — 블록 안 빈 칸(건물 · 도로 · 물 · 소방서 대지 · 철도 아님): 주차장 · 녹지 · 그 밖은 풀 바닥.</summary>
            private void PaintGroundV5()
            {
                for (int i = 0; i < n; i++)
                {
                    int x = i % w, y = i / w;
                    if (!InArea(x, y) || occupied[i] || reserved[i] || rail[i] || IsCityRoad(i) || Water(i)) continue;
                    ground[i] = (byte)(osmParking[i] ? CityGround.Parking : osmGreen[i] || zone[i] == (byte)CityZone.Park ? CityGround.Park : CityGround.Lawn);
                }
            }
        }
    }
}
