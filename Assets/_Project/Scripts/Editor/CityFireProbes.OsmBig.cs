using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 큰 건물 · 한 칸 두 채(생성기 v5 · 2026-12-18) 검사.
    ///   ① 집 모델 바닥 크기 표(<see cref="BuildingTypes.HouseModelFootprintMeters"/> — 시뮬이 「두 채가 칸에 들어가나」를 재는 값) = 실제 모델 크기.
    ///   ② 여러 칸 건물마다 모델 덮는 넓이 ≥ 외곽선의 70% · 모델 배율 ≤ 1.3배(세 축 같음) · 모델이 외곽선 안.
    ///   ③ 한 칸 두 채 — 두 모델이 칸 안 · 서로 안 겹친다.
    ///   ④ 큰 건물 불 — 여러 칸 건물 10채에 불을 내고 소방차를 보내 정차 · 분사 · 진화(성공률 · 분사 시작 거리) — 3시드.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Big Buildings (v5)")]
        public static void RunOsmBigBuildings() => Run("OSM 큰 건물 · 한 칸 두 채", CheckOsmBigBuildings);

        private static bool CheckOsmBigBuildings(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;

            // ── ① 모델 크기 표 ──
            foreach (string id in new[] { "house_1storey", "wooden_house", "house_2storey", "townhouse_row", "villa_4f" })
            {
                MeshyModel m = MeshyLibrary.Get(id);
                Vector2 table = BuildingTypes.HouseModelFootprintMeters(id);
                bool same = m != null && Mathf.Abs(m.sizeMeters.x - table.x) < .05f && Mathf.Abs(m.sizeMeters.z - table.y) < .05f;
                ok &= Expect(report, same, $"집 모델 바닥 크기 표 {id} = 모델 {(m != null ? $"{m.sizeMeters.x:F2}×{m.sizeMeters.z:F2}" : "없음")}m · 표 {table.x:F2}×{table.y:F2}m");
            }

            using (var session = new GameSession(config, catalog, 12345, cityFires: true))
            {
                session.Grid.Quiet = true;
                CityLayout city = session.City;
                BuildingFires fires = session.Buildings;
                ok &= Expect(report, city != null && city.GeneratorVersion == CityLayout.LatestGenerator && city.GeneratorVersion >= 5, $"새 게임 = 생성기 v{city?.GeneratorVersion}");
                if (city == null) return false;
                float Surface(float x, float y) => 0f;

                // ── ② 큰 건물 덮기 ──
                var tiles = new List<(MeshyModel Model, Matrix4x4 Local)>();
                int big = 0, multiPart = 0, lowCover = 0, overScale = 0, outside = 0, totalTiles = 0;
                float minCover = float.MaxValue, sumCover = 0f, maxScale = 0f, minScale = float.MaxValue;
                var coverHist = new int[4];   // <70 · 70~80 · 80~90 · ≥90
                string worst = "";
                foreach (Building b in fires.All)
                {
                    if (!BuildingBoxes.UsesTiles(b, city)) continue;
                    big++;
                    if (b.IsMultiPart) multiPart++;
                    BuildingBoxes.TilePlacements(b, city, config, Surface, tiles, out float covered);
                    totalTiles += tiles.Count;
                    sumCover += covered;
                    if (covered < minCover) { minCover = covered; worst = $"건물 {b.Id} {BuildingTypes.Name(city.Buildings[b.Id].Type)} 사각형 {b.Parts.Length}개 · 칸 {b.Parts.Sum(r => r.width * r.height)} · 모델 {tiles.Count}"; }
                    coverHist[covered < .7f ? 0 : covered < .8f ? 1 : covered < .9f ? 2 : 3]++;
                    if (covered < .7f - 1e-4f) lowCover++;
                    foreach (var (model, local) in tiles)
                    {
                        Vector3 sx = local.GetColumn(0), sy = local.GetColumn(1), sz = local.GetColumn(2);
                        float s = sy.magnitude;
                        maxScale = Mathf.Max(maxScale, s);
                        minScale = Mathf.Min(minScale, s);
                        if (s > config.OsmTileMaxScale + 1e-3f || Mathf.Abs(sx.magnitude - s) > 1e-3f || Mathf.Abs(sz.magnitude - s) > 1e-3f) overScale++;
                        // 모델 바닥 네 모서리가 외곽선 안(칸 단위)
                        Vector3 h = model.sizeMeters * .5f;
                        foreach (var corner in new[] { new Vector3(-h.x, 0, -h.z), new Vector3(h.x, 0, -h.z), new Vector3(-h.x, 0, h.z), new Vector3(h.x, 0, h.z) })
                        {
                            Vector3 p = local.MultiplyPoint3x4(corner * .999f) / cell;
                            if (!b.Covers(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z))) { outside++; break; }
                        }
                    }
                }
                report.AppendLine($"    여러 칸 건물 {big}채(사각형 여럿 {multiPart}) · 모델 {totalTiles}개 · 덮는 넓이 평균 {(big > 0 ? sumCover / big : 0f):P0} · 최소 {minCover:P0}({worst}) · " +
                                  $"분포 <70% {coverHist[0]} · 70~80% {coverHist[1]} · 80~90% {coverHist[2]} · ≥90% {coverHist[3]} · 배율 {minScale:F2}~{maxScale:F2}");
                ok &= Expect(report, big > 0 && lowCover == 0, $"모든 여러 칸 건물이 외곽선 넓이의 70% 이상을 모델로 덮는다 — 못 덮는 건물 {lowCover}/{big}");
                ok &= Expect(report, overScale == 0, $"모델을 1.3배 넘게 늘리거나 찌그러뜨린 것 {overScale}/{totalTiles}(최대 {maxScale:F2}배)");
                ok &= Expect(report, outside == 0, $"모델 바닥이 외곽선 밖으로 나간 것 {outside}/{totalTiles}");

                // ── ③ 한 칸 두 채 ──
                int pairs = 0, pairBad = 0;
                foreach (Building b in fires.All)
                {
                    if (b.Slot != 1) continue;
                    Building second = fires.SecondAtCell(b.Footprint.x, b.Footprint.y);
                    if (second == null || second.Slot != 2) { pairBad++; continue; }
                    pairs++;
                    if (!BuildingBoxes.TryModelPlacement(b, city, config, Surface, out MeshyModel ma, out Matrix4x4 la, out _) ||
                        !BuildingBoxes.TryModelPlacement(second, city, config, Surface, out MeshyModel mb, out Matrix4x4 lb, out _)) { pairBad++; continue; }
                    Rect ra = GroundRect(ma, la, cell), rb = GroundRect(mb, lb, cell);
                    var lot = new Rect(b.Footprint.x, b.Footprint.y, 1, 1);
                    bool inside = Contains(lot, ra) && Contains(lot, rb);
                    if (!inside || ra.Overlaps(rb)) pairBad++;
                }
                report.AppendLine($"    한 칸 두 채 {pairs}쌍");
                ok &= Expect(report, pairBad == 0, $"한 칸 두 채 — 두 모델이 칸 안에 있고 안 겹친다(잘못된 쌍 {pairBad}/{pairs})");
            }

            // ── ④ 큰 건물 불 ──
            float dt = config.TickInterval;
            int allPicked = 0, allStopped = 0, allSprayed = 0, allOut = 0;
            float allMax = 0f, allSum = 0f;
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using GameSession session = NewParkSession(config, catalog, seed, 3);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                UnitManager units = session.Units;
                Vector2Int hq = units.Station.Cell;
                var picked = new List<Building>();
                foreach (Building b in fires.All.Where(b => b.CanIgnite && BuildingBoxes.UsesTiles(b, grid.City) && Vector2.Distance(b.Center, hq) is > 6f and < 70f)
                                                .OrderByDescending(b => b.IsMultiPart).ThenBy(b => ((uint)b.Id * 2654435761u ^ (uint)seed * 40503u) % 9973))
                {
                    if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 10f)) continue;
                    picked.Add(b);
                    if (picked.Count == 10) break;
                }
                int stopped = 0, sprayed = 0, extinguished = 0;
                float sum = 0f, max = 0f;
                var lines = new List<string>();
                foreach (Building b in picked)
                {
                    fires.IgniteForTest(b);
                    fires.SetIntensityForTest(b, 30f);
                    FireTruck truck = units.Trucks[0];
                    units.SelectOnly(truck);
                    ParkSpot spot = units.AssignBuildingSpots(grid, b)[truck];
                    units.CommandAt(grid, b.Footprint.position, useRoads: true);
                    bool started = false, done = false;
                    float startMeters = -1f;
                    for (int i = 0; i < 9000 && !done; i++)
                    {
                        int before = truck.BuildingSprayTicks;
                        session.Advance(dt);
                        if (!started && truck.BuildingSprayTicks > before)
                        {
                            started = true;
                            startMeters = BuildingFires.DistanceTo(b, truck.Position) * cell;
                        }
                        if (!b.IsBurning) done = true;
                    }
                    bool atSpot = Vector2.Distance(truck.Position, spot.Point) <= .15f;
                    if (atSpot || started) stopped++;
                    if (started) { sprayed++; sum += startMeters; max = Mathf.Max(max, startMeters); }
                    bool out_ = done && b.State != BuildingState.Collapsed;
                    if (out_) extinguished++;
                    lines.Add($"{b.Id}(사각형 {b.Parts.Length} · {b.Parts.Sum(r => r.width * r.height)}칸){(started ? $" {startMeters:F1}m" : " 분사 없음")}{(out_ ? "" : " ✘불")}");
                    if (b.IsBurning) fires.SetIntensityForTest(b, 0f);
                }
                report.AppendLine($"    시드 {seed}: 큰 건물 {picked.Count}채 — 정차 {stopped} · 분사 {sprayed} · 진화 {extinguished} · 분사 시작 거리 평균 {(sprayed > 0 ? sum / sprayed : 0f):F1}m · 최대 {max:F1}m");
                report.AppendLine($"      {string.Join(" · ", lines)}");
                allPicked += picked.Count; allStopped += stopped; allSprayed += sprayed; allOut += extinguished; allSum += sum; allMax = Mathf.Max(allMax, max);
            }
            float range = config.CitySprayRangeCells * cell;
            ok &= Expect(report, allPicked == 30 && allOut == allPicked && allSprayed == allPicked,
                $"큰 건물 불 3시드 × 10채 — 진화 성공 {allOut}/{allPicked} · 분사 {allSprayed}/{allPicked} · 정차 {allStopped}/{allPicked}");
            ok &= Expect(report, allSprayed > 0 && allMax <= range + .5f,
                $"분사 시작 거리 평균 {(allSprayed > 0 ? allSum / allSprayed : 0f):F1}m · 최대 {allMax:F1}m(사거리 {range:F0}m 안)");
            return ok;
        }

        /// <summary>모델 바닥 사각형(격자 칸 단위 · 회전은 90도 단위).</summary>
        private static Rect GroundRect(MeshyModel model, Matrix4x4 local, float cell)
        {
            Vector3 h = model.sizeMeters * .5f;
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            foreach (var c in new[] { new Vector3(-h.x, 0, -h.z), new Vector3(h.x, 0, -h.z), new Vector3(-h.x, 0, h.z), new Vector3(h.x, 0, h.z) })
            {
                Vector3 p = local.MultiplyPoint3x4(c) / cell;
                x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x); z0 = Mathf.Min(z0, p.z); z1 = Mathf.Max(z1, p.z);
            }
            return Rect.MinMaxRect(x0, z0, x1, z1);
        }

        private static bool Contains(Rect outer, Rect inner) =>
            inner.xMin >= outer.xMin - 1e-3f && inner.yMin >= outer.yMin - 1e-3f && inner.xMax <= outer.xMax + 1e-3f && inner.yMax <= outer.yMax + 1e-3f;
    }
}
