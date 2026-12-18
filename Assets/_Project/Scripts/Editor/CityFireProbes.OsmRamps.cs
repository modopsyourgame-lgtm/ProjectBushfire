using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 주차장 진입로 · 차단봉 · 주차 타워(2026-12-19 2차 · 사람 지시 4-5) — 평지 주차장과 타워 진입로 전부:
    ///   · 도로와 직각(90 ± 5°) · 휘어진 구간 · 교차로에서 15m 안에 닿은 것 0(<see cref="RampRules.Check"/> — 생성 쪽과 같은 함수를 다시 부른다)
    ///   · 진입로 위 보도 조각 0 · 연석 조각 0 · 흰 가장자리선 0 — 그려진 메시(CityStreets 보도 · 연석 · 흰 선 삼각형)의 가운데로 잰다
    ///   · 진입로 위 세운 차 0 · 차단봉 · 표지판이 보도 · 차도 · 주차칸 · 세운 차와 겹친 것 0
    ///   · 타워가 다른 건물 · 도로와 겹친 것 0 · 타워는 안 탄다
    /// 수(타워 · 평지 주차장 · 풀밭으로 바꾼 주차장 · 세운 차 전 v6 / 후 v7)를 적는다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Parking Ramps (ramps · barriers · towers)")]
        public static void RunOsmParkingRamps() => Run("OSM 주차장 진입로 · 차단봉 · 주차 타워", CheckOsmParkingRamps);

        private sealed class RampCheck
        {
            public int Total, Lot, Tower, AngleBad, CurveBad, JunctionBad, Sidewalk, Curb, White, Cars, BarrierOnRoad, BarrierOnStall, SignOnRoad, SignOnStall, NoSign;
            public float AngleWorst, CurveWorst, JunctionNearest = float.MaxValue;
            public readonly List<string> Detail = new();
        }

        private static bool CheckOsmParkingRamps(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            float Surface(float x, float y) => 0f;

            // ── 전(v6 · 이 작업 전 빌드) — 주차장 · 세운 차 ──
            int carsBefore, lotsBefore, removedBefore;
            {
                var old = new FireGrid(config, MapKind.City, 6) { Quiet = true };
                var visuals = new ParkingLots();
                visuals.Ensure(old, config, palette, 1f, Surface);
                lotsBefore = old.City.ParkingLots.Count;
                removedBefore = CityEntrances.RemovedLots.Count;
                carsBefore = visuals.ParkedCars;
                visuals.Release();
            }

            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            session.Grid.Quiet = true;
            CityLayout city = session.City;
            FireGrid grid = session.Grid;
            ok &= Expect(report, city != null && city.GeneratorVersion == CityLayout.LatestGenerator, $"새 게임 = 생성기 v{city?.GeneratorVersion}");
            if (city == null) return false;
            var parking = new ParkingLots();
            parking.Ensure(grid, config, palette, 1f, Surface);
            var streets = new CityStreets();
            streets.Ensure(grid, config, palette, 1f, Surface);
            RoadField field = CityStreets.SharedField(city, cell);

            var check = new RampCheck();
            var ramps = CityEntrances.AllRamps(city).ToList();
            var tris = new Dictionary<string, (Vector3[] V, int[] T)>();
            foreach (string part in new[] { "Sidewalk", "Curb", "White" })
            {
                Mesh m = streets.PartMesh(part);
                tris[part] = (m.vertices, m.triangles);
            }
            // 세운 차(평지 + 옥상) · 주차칸 — 격자 좌표
            var stalls = new List<(ParkingStall S, bool Roof)>();
            foreach (ParkingLot lot in city.ParkingLots) foreach (ParkingStall s in lot.Stalls) stalls.Add((s, false));
            bool OnStall(Vector2 g, bool carOnly)
            {
                foreach (var (s, _) in stalls)
                {
                    if (carOnly && !s.Car) continue;
                    Vector2 rel = (g - s.Center) * cell, side = new(-s.Front.y, s.Front.x);
                    float hl = (carOnly ? SedanLength : ParkingLot.StallDepth) * .5f, hw = (carOnly ? SedanWidth : ParkingLot.StallWidth) * .5f;
                    if (Mathf.Abs(Vector2.Dot(rel, s.Front)) < hl && Mathf.Abs(Vector2.Dot(rel, side)) < hw) return true;
                }
                return false;
            }
            foreach (ParkingRamp r in ramps)
            {
                check.Total++;
                if (r.TowerId >= 0) check.Tower++; else check.Lot++;
                float hw = r.WidthMeters * .5f;
                RampRules.Contact contact = RampRules.Check(field, r.RoadPoint, r.Direction, hw, config);
                check.AngleWorst = Mathf.Max(check.AngleWorst, contact.AngleOffDegrees);
                check.CurveWorst = Mathf.Max(check.CurveWorst, contact.CurveDegrees);
                check.JunctionNearest = Mathf.Min(check.JunctionNearest, contact.JunctionMeters);
                string where = r.TowerId >= 0 ? $"타워 #{r.TowerId}" : "주차장";
                if (contact.AngleOffDegrees > config.ParkingRampAngleDegrees) { check.AngleBad++; check.Detail.Add($"{where} 직각에서 {contact.AngleOffDegrees:F1}° 벗어남 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                if (contact.CurveDegrees > config.ParkingRampAngleDegrees) { check.CurveBad++; check.Detail.Add($"{where} 휘어진 구간 {contact.CurveDegrees:F1}° ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                if (contact.JunctionMeters < config.ParkingRampClearMeters) { check.JunctionBad++; check.Detail.Add($"{where} 교차로 {contact.JunctionMeters:F1}m ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                // 메시 — 진입로 자리(보도 시작 + 0.1 ~ 차도 가장자리 − 0.1 × 폭 − 0.1)에 보도 · 연석 삼각형 가운데가 없다 · 입(차도 가장자리 ~ +0.9m)에 흰 선이 없다
                float walkMax = r.SidewalkFrom.Max(), edgeMin = r.RoadEdge.Min(), edgeMax = r.RoadEdge.Max();
                int Count(string part, float u0, float u1)
                {
                    var (v, t) = tris[part];
                    int n = 0;
                    for (int k = 0; k + 2 < t.Length; k += 3)
                    {
                        Vector3 c = (v[t[k]] + v[t[k + 1]] + v[t[k + 2]]) / 3f;
                        Vector2 g = new(c.x / cell, c.z / cell);
                        if ((g - r.RoadPoint).sqrMagnitude > 4f) continue;
                        float uu = Vector2.Dot(g - r.LegStart, r.Direction) * cell, ll = Vector2.Dot(g - r.LegStart, r.Lateral) * cell;
                        if (uu >= u0 && uu <= u1 && Mathf.Abs(ll) <= hw - .1f) n++;
                    }
                    return n;
                }
                int sw = Count("Sidewalk", walkMax + .1f, edgeMin - .1f), cb = Count("Curb", walkMax + .1f, edgeMin - .05f), wh = Count("White", edgeMin - .1f, edgeMax + .9f);
                if (sw > 0) { check.Sidewalk++; check.Detail.Add($"{where} 진입로 위 보도 조각 {sw} ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                if (cb > 0) { check.Curb++; check.Detail.Add($"{where} 진입로 위 연석 조각 {cb}"); }
                if (wh > 0) { check.White++; check.Detail.Add($"{where} 진입로 입 흰 선 조각 {wh} ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                // 진입로 위 세운 차(0.5m 표본)
                bool car = false;
                for (int leg = 0; leg + 1 < r.Path.Length && !car; leg++)
                {
                    Vector2 a = r.Path[leg] * cell, d = r.Path[leg + 1] * cell - a;
                    float len = d.magnitude;
                    d /= len;
                    Vector2 l = new(-d.y, d.x);
                    for (float s = 0f; s <= len && !car; s += .5f)
                        for (float t = -hw; t <= hw + 1e-3f && !car; t += .5f)
                            if (OnStall((a + d * s + l * t) / cell, true)) car = true;
                }
                if (car) check.Cars++;
                // 차단봉 · 표지판
                Vector2 o = r.LegStart * cell;
                float post = config.ParkingBarrierPostWidthMeters * .5f;
                var barrierPoints = new List<Vector2>();
                for (float t = -hw; t <= hw + 1e-3f; t += .25f) barrierPoints.Add(o + r.Direction * r.BarrierS + r.Lateral * t);
                foreach (float dx in new[] { -post, post }) foreach (float dy in new[] { -post, post })
                        barrierPoints.Add(o + r.Direction * (r.BarrierS + dx) + r.Lateral * (r.BarrierSide * (hw - post) + dy));
                if (barrierPoints.Any(p => RoadGeometry.OnRoadLand(field, p / cell)))
                {
                    check.BarrierOnRoad++;
                    float swMin = r.SidewalkFrom.Min();
                    check.Detail.Add($"{where} 차단봉이 보도 · 차도 위 — 길 {r.Path.Length - 1}개 · 기둥 s {r.BarrierS:F2}m · 보도 시작 {swMin:F2}~{r.SidewalkFrom.Max():F2}m · 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1}) · 걸린 점 " +
                        string.Join(" ", barrierPoints.Where(p => RoadGeometry.OnRoadLand(field, p / cell)).Take(3).Select(p => $"(s {Vector2.Dot(p - o, r.Direction):F2} · l {Vector2.Dot(p - o, r.Lateral):F2})")));
                }
                if (barrierPoints.Any(p => OnStall(p / cell, false))) { check.BarrierOnStall++; check.Detail.Add($"{where} 차단봉이 주차칸 위"); }
                if (!r.SignOk) { check.NoSign++; check.Detail.Add($"{where} 표지판 자리 없음"); }
                else
                {
                    Vector2 sign = o + r.Direction * r.SignAlong + r.Lateral * r.SignLateral;
                    var signPoints = new List<Vector2> { sign };
                    float half = config.ParkingSignSizeMeters * .5f;
                    foreach (float t in new[] { -half, half }) signPoints.Add(sign + r.Lateral * t + r.Direction * .06f);
                    if (signPoints.Any(p => RoadGeometry.OnRoadLand(field, p / cell))) { check.SignOnRoad++; check.Detail.Add($"{where} 표지판이 보도 · 차도 위"); }
                    if (signPoints.Any(p => OnStall(p / cell, false))) { check.SignOnStall++; check.Detail.Add($"{where} 표지판이 주차칸 위"); }
                }
            }
            // 다른 눈(옛 입구 검사의 「교차로 가운데까지 거리」) — 차도에 닿는 점에서 교차로 · 갈림길 칸 가운데까지
            List<Vector2> junctions = CityEntrances.JunctionCentersMeters(city, cell);
            var near = ramps.Select(r => (r, d: junctions.Count == 0 ? float.MaxValue : junctions.Min(j => (j - r.RoadPoint * cell).magnitude))).OrderBy(x => x.d).Take(3).ToList();
            foreach (var (r, d) in near)
            {
                RampRules.Contact c = RampRules.Check(field, r.RoadPoint, r.Direction, r.WidthMeters * .5f, config);
                report.AppendLine($"    · 교차로 칸 가운데에 가장 가까운 진입로 — {d:F1}m · 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1}) · 길 {c.Line} 등급 {city.RoadClassAt(Mathf.FloorToInt(r.RoadPoint.x), Mathf.FloorToInt(r.RoadPoint.y))} · 휨 {c.CurveDegrees:F1}° · 가로지르는 길 {c.JunctionMeters:F1}m");
            }
            report.AppendLine($"    진입로 {check.Total}개(평지 주차장 {check.Lot} · 주차 타워 {check.Tower}) — 직각에서 가장 많이 벗어난 {check.AngleWorst:F1}° · 가장 많이 휜 {check.CurveWorst:F1}° · 교차로까지 가장 가까운 {check.JunctionNearest:F1}m");
            foreach (string d in check.Detail.Take(30)) report.AppendLine("    · " + d);
            ok &= Expect(report, check.Total > 0 && check.AngleBad == 0, $"진입로가 도로와 90 ± {config.ParkingRampAngleDegrees:F0}° — 벗어난 것 {check.AngleBad}");
            ok &= Expect(report, check.CurveBad == 0 && check.JunctionBad == 0, $"휘어진 구간 · 교차로에서 {config.ParkingRampClearMeters:F0}m 안에 닿은 진입로 — 휘어진 곳 {check.CurveBad} · 교차로 {check.JunctionBad}(목표 0)");
            ok &= Expect(report, check.Sidewalk == 0 && check.Curb == 0, $"진입로 위에 남은 보도 조각 {check.Sidewalk} · 연석 조각 {check.Curb}(진입로 수 · 목표 0 — 보도는 낮춘 경사로 바뀐다)");
            ok &= Expect(report, check.White == 0, $"진입로 입에 남은 흰 가장자리선 {check.White}(목표 0)");
            ok &= Expect(report, check.Cars == 0, $"진입로 위 세운 차 {check.Cars}(목표 0)");
            ok &= Expect(report, check.BarrierOnRoad == 0 && check.BarrierOnStall == 0 && check.SignOnRoad == 0 && check.SignOnStall == 0,
                         $"차단봉이 보도 · 차도 {check.BarrierOnRoad} · 주차칸 · 차 {check.BarrierOnStall} / 표지판이 보도 · 차도 {check.SignOnRoad} · 주차칸 · 차 {check.SignOnStall}(목표 0)");
            ok &= Expect(report, check.NoSign == 0 && parking.Barriers == check.Total && parking.Signs == check.Total,
                         $"차단봉 {parking.Barriers} · 표지판 {parking.Signs} = 진입로 {check.Total} · 표지판 자리 없음 {check.NoSign}");

            // ── 주차 타워 ──
            int[] occ = CityEntrances.OccupancyOf(city);
            int towers = 0, towerOnBuilding = 0, towerOnRoad = 0, towerBurns = 0, towerNoRamp = 0, towerRoofs = 0;
            var towerText = new List<string>();
            for (int id = 0; id < city.Buildings.Count; id++)
            {
                BuildingPlan plan = city.Buildings[id];
                if (plan.Type != BuildingType.ParkingTower) continue;
                towers++;
                foreach (RectInt part in plan.AllParts())
                    foreach (Vector2Int c in part.allPositionsWithin)
                    {
                        if (occ[c.y * city.Width + c.x] != id) towerOnBuilding++;
                        if (grid.IsRoad(c.x, c.y)) towerOnRoad++;
                    }
                var pieces = ParkingTowers.PiecesOf(plan, out _);
                foreach (var (piece, rect) in pieces)
                    for (float y = rect.yMin + .05f; y < rect.yMax; y += 1f / cell)
                        for (float x = rect.xMin + .05f; x < rect.xMax; x += 1f / cell)
                        {
                            var g = new Vector2(x, y);
                            if (ExtrudeGeometry.Inside(piece, g) && RoadGeometry.OnRoadLand(field, g)) { towerOnRoad++; x = rect.xMax; y = rect.yMax; }
                        }
                Building b = session.Buildings.All[id];
                if (!b.NoFire || b.CanIgnite) towerBurns++;
                if (!city.TowerRamps.ContainsKey(id)) towerNoRamp++;
                if (parking.RoofLots.TryGetValue(id, out ParkingLot roof)) towerRoofs++;
                towerText.Add($"#{id}({plan.Footprint.x},{plan.Footprint.y} · {plan.HeightMeters:F0}m · 옥상 칸 {(roof != null ? roof.Stalls.Count : 0)} · 차 {(roof != null ? roof.Stalls.Count(s => s.Car) : 0)})");
            }
            var meshes = new ExtrudedBuildings();
            var ids = session.Buildings.All.Where(b => BuildingBoxes.BigDecision(b, city, config, Surface, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude).Select(b => b.Id).ToList();
            meshes.Build(session.Buildings, city, config, palette, Surface, ids);
            OsmAccessStats access = OsmAccessStats.Last;
            int osmTowers = access?.Tile.Sum(t => t.TowersOsm) ?? 0, reverted = access?.Tile.Sum(t => t.TowersReverted) ?? 0, lotTowers = access?.Tile.Sum(t => t.TowersFromLots) ?? 0;
            int candidates = access?.Tile.Sum(t => t.TowerCandidates) ?? 0, noRampLots = access?.Tile.Sum(t => t.TowerNoRamp) ?? 0;
            report.AppendLine($"    주차 타워 {towers}채(OSM 다층 주차장 {osmTowers} — 차 입구를 못 내 보통 건물로 둔 것 {reverted} · 도심 평지 {config.ParkingTowerMinAreaSquareMeters:F0}㎡ 이상 {candidates}곳에서 {lotTowers} — 차 입구 못 낸 것 {noRampLots}) · 그린 타워 메시 {meshes.Towers} · 옥상 주차장 {towerRoofs} · 옥상 세운 차 {parking.RoofCars}");
            report.AppendLine("    " + string.Join(" ", towerText));
            report.AppendLine($"    평지 주차장 전(v6) {lotsBefore}곳(진입로 못 내 풀밭 {removedBefore}) → 후(v7) {city.ParkingLots.Count}곳(진입로 못 내 풀밭 {CityEntrances.RemovedLots.Count}곳: {string.Join(",", CityEntrances.RemovedLots)})");
            foreach (string f in CityEntrances.RampFailures) report.AppendLine("    · 진입로 못 정함 — " + f);
            report.AppendLine($"    세운 차 전(v6) {carsBefore} → 후(v7) {parking.ParkedCars}(평지 {parking.ParkedCars - parking.RoofCars} + 타워 옥상 {parking.RoofCars})");
            ok &= Expect(report, towers > 0 && towerOnBuilding == 0 && towerOnRoad == 0, $"주차 타워 {towers}채 — 다른 건물과 겹친 칸 {towerOnBuilding} · 도로 · 보도와 겹친 것 {towerOnRoad}(목표 0)");
            ok &= Expect(report, towerBurns == 0 && towerNoRamp == 0 && meshes.Towers == towers, $"타워가 탈 수 있음 {towerBurns} · 차 입구 진입로 없음 {towerNoRamp} · 메시 {meshes.Towers}/{towers}");
            ok &= Expect(report, towerRoofs == towers && parking.RoofCars > 0, $"옥상 주차칸 · 세운 차 — 옥상 판 {towerRoofs}/{towers} · 차 {parking.RoofCars}");
            meshes.Release();
            streets.Release();
            parking.Release();
            return ok;
        }
    }
}
