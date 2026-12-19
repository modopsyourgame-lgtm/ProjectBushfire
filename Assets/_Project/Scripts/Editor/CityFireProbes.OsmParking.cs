using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// OSM 주차장 다시 만들기(생성기 v6 · 2026-12-18) — 조각마다 OSM 주차장 외곽선 → 판을 깐 주차장 · 주차칸 · 세운 차 수, 배치 규칙(칸 2.5×5m · 통로 7m ·
    /// 줄이 가장 긴 변과 나란히 · 입구 하나), 겹침(주차칸과 건물 · 도로 칸 · 주차칸끼리 · 세운 차끼리) 0, 판 메시(꼭짓점 유한 · 층 넷).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Parking (v6)")]
        public static void RunOsmParking() => Run("OSM 주차장", CheckOsmParking);

        /// <summary>차도 차 car_sedan 바닥(m · manifest real_size) — 세운 차 겹침 검사.</summary>
        private const float SedanWidth = 2.088f, SedanLength = 4.7f;

        private static bool CheckOsmParking(StringBuilder report)
        {
            var (config, _) = Assets();
            var grid = new FireGrid(config, MapKind.City, CityLayout.LatestGenerator);
            OsmBuildStats stats = OsmBuildStats.Last;
            CityLayout city = grid.City;
            bool ok = Expect(report, city != null && city.GeneratorVersion >= 6, $"새 게임 = 생성기 v{city?.GeneratorVersion}(주차장은 v6부터)");
            if (!ok) return false;
            float cell = config.CellSizeMeters;
            int w = grid.Width;
            var built = new bool[w * grid.Height];
            foreach (BuildingPlan plan in city.Buildings)
                foreach (RectInt r in plan.AllParts())
                    foreach (Vector2Int c in r.allPositionsWithin) built[c.y * w + c.x] = true;

            report.AppendLine("    ── 조각마다: OSM 주차장 외곽선 → 판을 깐 주차장(주차칸이 하나도 안 들어가는 작은 판) · 블록 안 빈 땅이 없어 판도 못 깐 것 · 주차칸 · 세운 차 ──");
            for (int k = 0; k < stats.Tile.Length; k++)
            {
                OsmTileStats t = stats.Tile[k];
                report.AppendLine($"    {OsmTileNames[k],-8} OSM {t.ParkingOsm,3} → 주차장 {t.ParkingLots,3}(주차칸 없는 작은 판 {t.ParkingPlateOnly}) · 판도 못 깐 것 {t.ParkingDropped,3}(블록 빈 땅 없음 {t.ParkingNoLand} · 가장자리 1.5m 안쪽이 안 남음 {t.ParkingTooThin}) · 주차칸 {t.ParkingStalls,5} · 세운 차 {t.ParkedCars,5}");
            }
            IReadOnlyList<ParkingLot> lots = city.ParkingLots;
            int stalls = lots.Sum(l => l.Stalls.Count), cars = lots.Sum(l => l.Stalls.Count(s => s.Car));
            report.AppendLine($"    합계 주차장 {lots.Count} · 주차칸 {stalls} · 세운 차 {cars}({(stalls > 0 ? cars / (float)stalls : 0f):P0} · 목표 약 {config.OsmParkedCarFraction:P0})" +
                              $" · 아스팔트 {lots.Sum(l => l.AsphaltSamples) * ParkingLot.SampleMeters * ParkingLot.SampleMeters:N0}m²");

            // 칸마다 가장 가까운 도시 길까지 칸 수(4방향 넓히기 · 다리 제외) — 입구가 그 주차장 가장자리 중 도로에 가장 가까운 곳인지 본다.
            var roadDist = new float[w * grid.Height];
            var queue = new Queue<int>();
            for (int i = 0; i < roadDist.Length; i++)
            {
                roadDist[i] = float.MaxValue;
                int x = i % w, y = i / w;
                if (grid.IsRoad(x, y) && !city.IsBridge(x, y) && city.InCity(x, y)) { roadDist[i] = 0f; queue.Enqueue(i); }
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                {
                    int nx = i % w + d.x, ny = i / w + d.y;
                    if (!grid.InBounds(nx, ny) || roadDist[ny * w + nx] <= roadDist[i] + 1f) continue;
                    roadDist[ny * w + nx] = roadDist[i] + 1f;
                    queue.Enqueue(ny * w + nx);
                }
            }
            float RoadAt(Vector2 g) => roadDist[Mathf.FloorToInt(g.y) * w + Mathf.FloorToInt(g.x)];
            int onBuilding = 0, onRoad = 0, stallOverlap = 0, carOverlap = 0, notAsphalt = 0, badAxis = 0, noEntrance = 0, notNearest = 0, entranceAtRoad = 0;
            float worstEntranceRoad = 0f;
            foreach (ParkingLot lot in lots)
            {
                if (lot.EntranceDirection == Vector2.zero) noEntrance++;
                else
                {
                    float at = RoadAt(lot.EntranceCenter + lot.EntranceDirection * lot.StepGrid);
                    worstEntranceRoad = Mathf.Max(worstEntranceRoad, at);
                    if (at == 0f) entranceAtRoad++;
                    float nearest = float.MaxValue;
                    for (int j = 0; j < lot.Height; j++)
                        for (int i = 0; i < lot.Width; i++)
                        {
                            if (lot.Distance[j * lot.Width + i] <= 0f) continue;
                            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                            {
                                int ni = i + dx, nj = j + dy;
                                if (ni >= 0 && nj >= 0 && ni < lot.Width && nj < lot.Height && lot.Distance[nj * lot.Width + ni] <= 0f)
                                    nearest = Mathf.Min(nearest, RoadAt(lot.SampleAt(ni, nj)));
                            }
                        }
                    if (at > nearest && grid.City.SidewalkMeters <= 0f) notNearest++;   // v8 — 입구는 곧은 진입로가 차도에 닿는 쪽(가장 가까운 가장자리가 아닐 수 있다 · 진입로 검사가 본다)
                }
                var rects = new List<Vector2[]>();
                var carRects = new List<Vector2[]>();
                foreach (ParkingStall s in lot.Stalls)
                {
                    Vector2 f = s.Front, side = new(-f.y, f.x);
                    if (Mathf.Abs(Vector2.Dot(f, lot.Axis)) > 1e-3f) badAxis++;
                    Vector2[] r = StallRect(s.Center, side, f, ParkingLot.StallWidth / cell, ParkingLot.StallDepth / cell);
                    bool building = false, road = false, asphalt = true;
                    for (int a = 0; a <= 4; a++)
                        for (int b = 0; b <= 8; b++)
                        {
                            Vector2 p = s.Center + side * ((a / 4f - .5f) * .98f * ParkingLot.StallWidth / cell) + f * ((b / 8f - .5f) * .98f * ParkingLot.StallDepth / cell);
                            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
                            if (built[y * w + x]) building = true;
                            if (grid.IsRoad(x, y) || grid.IsWater(x, y)) road = true;
                            if (!lot.StallGroundAt(p)) asphalt = false;
                        }
                    if (building) { onBuilding++; if (onBuilding <= 12) report.AppendLine($"    · 건물 칸 위 주차칸 — 주차장 {lot.Index} · 칸 ({s.Center.x:F1},{s.Center.y:F1})"); }
                    if (road) onRoad++;
                    if (!asphalt) notAsphalt++;
                    foreach (Vector2[] other in rects) if (Overlap(r, other, .02f / cell)) stallOverlap++;
                    rects.Add(r);
                    if (!s.Car) continue;
                    Vector2[] car = StallRect(s.Center, side, f, SedanWidth / cell, SedanLength / cell);
                    foreach (Vector2[] other in carRects) if (Overlap(car, other, 0f)) carOverlap++;
                    carRects.Add(car);
                }
            }
            ok &= Expect(report, lots.Count > 0 && stalls > 0, $"주차장 {lots.Count}곳 · 주차칸 {stalls}칸");
            ok &= Expect(report, onBuilding == 0 && onRoad == 0, $"주차칸이 건물 칸 위 {onBuilding} · 도로 · 물 칸 위 {onRoad}(목표 0)");
            ok &= Expect(report, stallOverlap == 0 && carOverlap == 0, $"주차칸끼리 겹침 {stallOverlap} · 세운 차끼리 겹침 {carOverlap}(목표 0)");
            ok &= Expect(report, notAsphalt == 0, $"주차칸이 풀 가장자리(1.5m) · 연석 · 입구에 걸친 것 {notAsphalt}(목표 0)");
            ok &= Expect(report, badAxis == 0, $"줄이 외곽선의 가장 긴 변과 나란하지 않은 주차칸 {badAxis}(목표 0)");
            ok &= Expect(report, noEntrance == 0 && notNearest == 0,
                $"입구 하나 — 입구 없는 주차장 {noEntrance} · 입구가 도로에 가장 가까운 가장자리가 아닌 것 {notNearest}(입구가 바로 도로에 붙은 것 {entranceAtRoad}/{lots.Count} · 블록 안쪽 주차장은 입구 밖에서 도로까지 최대 {worstEntranceRoad:F0}칸)");

            // 판 메시 — 층 넷 · 꼭짓점 유한
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            var visuals = new ParkingLots();
            visuals.Ensure(grid, config, palette, config.TerrainExaggeration, (x, y) => 0f);
            bool finite = true;
            var layerVerts = new int[4];
            for (int layer = 0; layer < 4; layer++)
            {
                Mesh m = visuals.MeshOf(layer);
                if (m == null) { finite = false; continue; }
                layerVerts[layer] = m.vertexCount;
                Bounds bounds = m.bounds;
                if (!float.IsFinite(bounds.size.x) || !float.IsFinite(bounds.size.z)) finite = false;
            }
            report.AppendLine($"    판 메시 — 풀 {layerVerts[0]:N0} · 연석 {layerVerts[1]:N0} · 아스팔트 {layerVerts[2]:N0} · 선 {layerVerts[3]:N0} 꼭짓점 · 선 {visuals.Lines} · 세운 차 {visuals.ParkedCars}");
            ok &= Expect(report, finite && visuals.Lots == city.ParkingLots.Count && visuals.ParkedCars - visuals.RoofCars == city.ParkingLots.Sum(l => l.Stalls.Count(st => st.Car)) && layerVerts.Skip(city.SidewalkMeters > 0f ? 1 : 0).All(v => v > 0), $"(v8은 풀 띠 층 없음 — 땅이 풀이다) 판 메시 층 넷 · 꼭짓점 유한 · 세운 차 수 = 배치(주차 타워 옥상 {visuals.RoofCars}대는 따로)");
            visuals.Release();
            return ok;
        }

        private static float NearestRoadCells(FireGrid grid, Vector2Int at)
        {
            for (int r = 0; r <= 6; r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dy)) == r && grid.InBounds(at.x + dx, at.y + dy) && grid.IsRoad(at.x + dx, at.y + dy)) return r;
            return 99f;
        }

        private static Vector2[] StallRect(Vector2 center, Vector2 side, Vector2 front, float width, float depth)
        {
            Vector2 a = side * (width * .5f), b = front * (depth * .5f);
            return new[] { center - a - b, center + a - b, center + a + b, center - a + b };
        }

        /// <summary>볼록 사각형 둘이 겹치나(분리축 · margin만큼 닿는 것은 안 친다).</summary>
        private static bool Overlap(Vector2[] p, Vector2[] q, float margin)
        {
            foreach (Vector2[] poly in new[] { p, q })
                for (int i = 0; i < 4; i++)
                {
                    Vector2 e = poly[(i + 1) % 4] - poly[i];
                    Vector2 axis = new Vector2(-e.y, e.x).normalized;
                    float pMin = float.MaxValue, pMax = float.MinValue, qMin = float.MaxValue, qMax = float.MinValue;
                    foreach (Vector2 v in p) { float d = Vector2.Dot(v, axis); pMin = Mathf.Min(pMin, d); pMax = Mathf.Max(pMax, d); }
                    foreach (Vector2 v in q) { float d = Vector2.Dot(v, axis); qMin = Mathf.Min(qMin, d); qMax = Mathf.Max(qMax, d); }
                    if (pMax <= qMin + margin || qMax <= pMin + margin) return false;
                }
            return true;
        }
    }
}
