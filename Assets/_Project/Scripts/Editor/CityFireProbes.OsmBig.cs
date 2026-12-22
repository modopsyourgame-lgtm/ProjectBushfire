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
    ///   ② 여러 칸 건물(2026-12-18 2차) — 모델 하나(1.3배까지)로 외곽선 70% 이상이면 그 모델 하나 · 아니면 OSM 외곽선을 세운 돌출 건물.
    ///      같은 모델 3개 이상이 한 건물을 이루는 것 0 · 모델 배율 ≤ 1.3배(세 축 같음) · 모델이 외곽선 안 · 돌출 건물 모양(벽 · 지붕 · 높이 규칙).
    ///   ③ 한 칸 두 채 — 두 모델이 칸 안 · 서로 안 겹친다.
    ///   ④ 큰 건물 불 — 여러 칸 건물 10채 × 3시드 · ⑤ 돌출 건물 불 — 돌출 건물 10채 × 3시드: 소방차를 보내 정차 · 분사 · 진화(성공률 · 분사 시작 거리).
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

                // ── ② 여러 칸 건물 — 모델 하나 또는 돌출 건물 ──
                int big = 0, single = 0, extruded = 0, multiPart = 0, overScale = 0, outside = 0, lowCoverSingle = 0, sameModelTriples = 0;
                int badShape = 0, knownHeight = 0;
                float minCover = float.MaxValue, maxScale = 0f, minScale = float.MaxValue, extrudeArea = 0f, extrudeCells = 0f;
                float minH = float.MaxValue, maxH = 0f;
                var styles = new int[5];
                string worstShape = "";
                foreach (Building b in fires.All)
                {
                    BuildingPlan plan = city.Buildings[b.Id];
                    // 한 건물을 이루는 모델 — 여러 칸이면 모델 하나 또는 0(돌출), 아니면 앞집 + 뒷집(서로 다른 모델)까지
                    var counts = new Dictionary<string, int>();
                    if (!BuildingBoxes.IsBig(b, city))
                    {
                        if (BuildingBoxes.TryModelPlacement(b, city, config, Surface, out MeshyModel m0, out _, out _)) counts[m0.id] = 1;
                        if (BuildingBoxes.TryBackModelPlacement(b, city, config, Surface, out MeshyModel m1, out _)) counts[m1.id] = counts.TryGetValue(m1.id, out int c1) ? c1 + 1 : 1;
                        if (counts.Values.Any(c => c >= 3)) sameModelTriples++;
                        continue;
                    }
                    big++;
                    if (b.IsMultiPart) multiPart++;
                    BuildingBoxes.BigLook look = BuildingBoxes.BigDecision(b, city, config, Surface, out MeshyModel model, out Matrix4x4 local, out float cover, out float scale);
                    if (look == BuildingBoxes.BigLook.SingleModel)
                    {
                        single++;
                        if (model == null) continue;
                        minCover = Mathf.Min(minCover, cover);
                        if (cover < config.OsmTileCoverTarget - 1e-4f) lowCoverSingle++;
                        Vector3 sx = local.GetColumn(0), sy = local.GetColumn(1), sz = local.GetColumn(2);
                        float s = sy.magnitude;
                        maxScale = Mathf.Max(maxScale, s);
                        minScale = Mathf.Min(minScale, s);
                        if (s > config.OsmTileMaxScale + 1e-3f || Mathf.Abs(sx.magnitude - s) > 1e-3f || Mathf.Abs(sz.magnitude - s) > 1e-3f) overScale++;
                        Vector3 h = model.sizeMeters * .5f;
                        foreach (var corner in new[] { new Vector3(-h.x, 0, -h.z), new Vector3(h.x, 0, -h.z), new Vector3(-h.x, 0, h.z), new Vector3(h.x, 0, h.z) })
                        {
                            Vector3 p = local.MultiplyPoint3x4(corner * .999f) / cell;
                            if (!b.Covers(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z))) { outside++; break; }
                        }
                        continue;
                    }
                    extruded++;
                    styles[(int)plan.Style]++;
                    float hm = ExtrudedBuildings.HeightMetersOf(plan, b, config);
                    minH = Mathf.Min(minH, hm);
                    maxH = Mathf.Max(maxH, hm);
                    if (plan.HeightMeters > 0f) knownHeight++;
                    var pieces = ExtrudeGeometry.Pieces(plan, b, out Vector2[] ring);
                    var walls = ExtrudeGeometry.Walls(pieces, ring, b);
                    float area = ExtrudeGeometry.Area(pieces), cellsArea = b.Parts.Sum(r => r.width * r.height);
                    extrudeArea += area;
                    extrudeCells += cellsArea;
                    // 지붕 삼각분할 넓이 = 조각 넓이 · 벽 셋 이상 · 조각이 건물 칸 안
                    float triArea = 0f;
                    bool inCells = true;
                    foreach (var (piece, rect) in pieces)
                    {
                        List<int> tris = ExtrudeGeometry.Triangulate(piece);
                        for (int t = 0; t + 2 < tris.Count; t += 3)
                        {
                            Vector2 a = piece[tris[t]], c = piece[tris[t + 1]], d = piece[tris[t + 2]];
                            triArea += Mathf.Abs((c.x - a.x) * (d.y - a.y) - (c.y - a.y) * (d.x - a.x)) * .5f;
                        }
                        foreach (Vector2 v in piece)
                            if (v.x < rect.xMin - 1e-3f || v.x > rect.xMax + 1e-3f || v.y < rect.yMin - 1e-3f || v.y > rect.yMax + 1e-3f) inCells = false;
                    }
                    bool shapeOk = walls.Count >= 3 && inCells && Mathf.Abs(triArea - area) <= .02f * area + 1e-3f && area > 0f;
                    if (!shapeOk) { badShape++; if (worstShape.Length == 0) worstShape = $"건물 {b.Id}(벽 {walls.Count} · 넓이 {area:F2} · 지붕 {triArea:F2} · 칸 안 {inCells})"; }
                }
                report.AppendLine($"    여러 칸 건물 {big}채(사각형 여럿 {multiPart}) — 모델 하나 {single}채 · 돌출 건물 {extruded}채" +
                                  $"(상업 {styles[0]} · 아파트 {styles[1]} · 공업 {styles[2]} · 초고층 {styles[3]} · 높이 {minH:F0}~{maxH:F0}m · OSM 높이 있음 {knownHeight} · 외곽선 넓이/칸 넓이 {(extrudeCells > 0 ? extrudeArea / extrudeCells : 0f):P0})");
                report.AppendLine($"    모델 하나 — 덮는 넓이 최소 {(single > 0 ? minCover : 0f):P0} · 배율 {(single > 0 ? minScale : 0f):F2}~{maxScale:F2}");
                ok &= Expect(report, sameModelTriples == 0, $"같은 모델 3개 이상이 한 건물을 이루는 것 {sameModelTriples}채(바둑판 타일 없음 — 여러 칸 건물은 모델 하나 또는 돌출 건물)");
                ok &= Expect(report, big > 0 && extruded > 0 && lowCoverSingle == 0, $"모델 하나로 그린 여러 칸 건물이 모두 외곽선 70% 이상을 덮는다 — 미달 {lowCoverSingle}/{single}(외곽선 다각형이 없어 돌출을 못 한 것)");
                ok &= Expect(report, overScale == 0, $"모델을 1.3배 넘게 늘리거나 찌그러뜨린 것 {overScale}/{single}(최대 {maxScale:F2}배)");
                ok &= Expect(report, outside == 0, $"모델 바닥이 외곽선 밖으로 나간 것 {outside}/{single}");
                // 돌출 메시 — 실제로 묶음 메시를 만들어 꼭짓점이 유한하고 건물 크기가 칸 범위 안인지
                var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
                var meshes = new ExtrudedBuildings();
                var extrudedIds = fires.All.Where(b => BuildingBoxes.BigDecision(b, city, config, Surface, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude).Select(b => b.Id).ToList();
                meshes.Build(fires, city, config, palette, Surface, extrudedIds);
                Building largest = meshes.LargestId >= 0 ? fires.All[meshes.LargestId] : null;
                float largestCells = largest != null ? Mathf.Max(largest.Bounds.width, largest.Bounds.height) * cell : 0f;
                report.AppendLine($"    돌출 메시 — 건물 {meshes.Count} · 묶음 {meshes.ChunkCount} · 삼각형 {meshes.Triangles} · 꼭짓점 높이 {meshes.LowestY:F1}~{meshes.HighestY:F1}m · " +
                                  $"가장 큰 건물 {meshes.LargestId}({meshes.LargestMeters:F0}m · 칸 범위 {largestCells:F0}m)");
                ok &= Expect(report, meshes.Count == extrudedIds.Count && meshes.NonFiniteVertices == 0 && meshes.LargestMeters <= Mathf.Max(largestCells, 130f) + 1f,
                    $"돌출 메시 꼭짓점 유한 {meshes.NonFiniteVertices == 0} · 가장 큰 건물이 칸 범위(또는 높이 130m) 안");
                meshes.Release();
                ok &= Expect(report, badShape == 0, $"돌출 건물 모양 — 벽 셋 이상 · 지붕 삼각분할 = 외곽선 넓이 · 외곽선이 건물 칸 안: 잘못 {badShape}/{extruded} {worstShape}");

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

            // ── ④ 큰 건물 불 · ⑤ 돌출 건물 불 ──
            // 이 검사의 차는 기지가 없어(시험 세션) 물이 떨어지면 가장 가까운 급수 지점 — 대개 소화전 — 에서 채운다.
            // 2026-12-23 사람 결정으로 소화전 속도가 초당 1,350L → 150L가 됐으므로, 큰 건물 정차 · 분사 · 진화 판정은 옛 속도로 하고
            // 지금 속도의 같은 30채는 참고로 나란히 적는다(소화전 급수 자체는 hydrant · highrise_power가 잰다).
            var oldHydrant = UnityEngine.Object.Instantiate(config);
            var so = new SerializedObject(oldHydrant);
            so.FindProperty("hydrantRefillPerSecond").floatValue = config.WaterPointRefillPerSecond * 1.5f;
            so.ApplyModifiedPropertiesWithoutUndo();
            var houses = new (string label, System.Func<Building, CityLayout, bool> which)[]
            {
                ("큰 건물", (b, city) => BuildingBoxes.IsBig(b, city)),
                ("돌출 건물", (b, city) => BuildingBoxes.BigDecision(b, city, config, (x, y) => 0f, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude)
            };
            try
            {
                foreach (var (label, which) in houses)
                {
                    ok &= BigFireRun(report, oldHydrant, catalog, label, which, judge: true);
                    BigFireRun(report, config, catalog, $"(참고 · 지금 소화전 속도) {label}", which, judge: false);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(oldHydrant); }
            return ok;
        }

        /// <summary>
        /// 큰 건물 불 — which가 고른 건물 10채(본부에서 6~70칸 · 서로 10칸 이상) × 3시드에 불(세기 30)을 내고 소방차 한 대를 보내
        /// 정차 · 분사 · 진화와 분사 시작 거리(건물 외곽선까지)를 잰다.
        /// </summary>
        private static bool BigFireRun(StringBuilder report, SimConfig config, ShopCatalog catalog, string label, System.Func<Building, CityLayout, bool> which, bool judge)
        {
            bool ok = true;
            float cell = config.CellSizeMeters;
            float dt = config.TickInterval;
            int allPicked = 0, allStopped = 0, allSprayed = 0, allOut = 0, allHigh = 0, allHighOut = 0;
            float allMax = 0f, allSum = 0f;
            foreach (int seed in new[] { 101, 202, 303 })
            {
                using GameSession session = NewParkSession(config, catalog, seed, 3);
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                UnitManager units = session.Units;
                Vector2Int hq = units.Station.Cell;
                var picked = new List<Building>();
                foreach (Building b in fires.All.Where(b => b.CanIgnite && which(b, grid.City) && Vector2.Distance(b.Center, hq) is > 6f and < 70f)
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
                    int trips = units.Trucks[0].HydrantTrips;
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
                    // 고층(2026-12-23)은 소방차 1대(소방력 1)로 못 끄는 것이 규칙 — 끄기 기준에서 빼고 따로 센다(고층 끄기는 highrise_power)
                    if (b.HighRise) { allHigh++; if (out_) allHighOut++; }
                    lines.Add($"{b.Id}(사각형 {b.Parts.Length} · {b.Parts.Sum(r => r.width * r.height)}칸){(started ? $" {startMeters:F1}m" : " 분사 없음")}{(out_ ? "" : " ✘불")}{(b.HighRise ? $" 고층 {b.HeightMeters:F0}m" : "")}{(truck.HydrantTrips > trips ? $" 소화전 {truck.HydrantTrips - trips}회" : "")}");
                    if (b.IsBurning) fires.SetIntensityForTest(b, 0f);
                }
                report.AppendLine($"    시드 {seed}: {label} {picked.Count}채 — 정차 {stopped} · 분사 {sprayed} · 진화 {extinguished} · 분사 시작 거리 평균 {(sprayed > 0 ? sum / sprayed : 0f):F1}m · 최대 {max:F1}m");
                report.AppendLine($"      {string.Join(" · ", lines)}");
                allPicked += picked.Count; allStopped += stopped; allSprayed += sprayed; allOut += extinguished; allSum += sum; allMax = Mathf.Max(allMax, max);
            }
            float range = config.CitySprayRangeCells * cell;
            if (!judge)
            {
                report.AppendLine($"  · {label} 불 3시드 × 10채(참고) — 고층 아닌 건물 진화 성공 {allOut - allHighOut}/{allPicked - allHigh} · 분사 {allSprayed}/{allPicked}");
                return true;
            }
            ok &= Expect(report, allPicked == 30 && allOut - allHighOut == allPicked - allHigh && allSprayed == allPicked,
                $"{label} 불 3시드 × 10채 — 고층 아닌 건물 진화 성공 {allOut - allHighOut}/{allPicked - allHigh}(고층 {allHigh}채 중 꺼진 것 {allHighOut} — 1대로는 못 끄는 규칙) · 분사 {allSprayed}/{allPicked} · 정차 {allStopped}/{allPicked}");
            ok &= Expect(report, allSprayed > 0 && allMax <= range + .5f,
                $"{label} 분사 시작 거리 평균 {(allSprayed > 0 ? allSum / allSprayed : 0f):F1}m · 최대 {allMax:F1}m(사거리 {range:F0}m 안)");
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
