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
    ///   · (2026-12-19 3차 — 차단봉 · 표지판을 키웠다) 치수가 사람 지시 값 · 진입로마다 정지선 하나(진입로 폭 그대로 · 차단봉보다 도로 쪽 · 보도 경사 앞 · 두께 0.3~0.4m)
    ///     · 표지판마다 P 면 둘(차도 쪽 · 주차장 쪽 · 둘 다 세로 줄이 보는 사람 왼쪽 = 좌우 반전 없음) · 키운 판(반폭 0.6m)의 네 모서리가 보도 · 차도 · 주차칸 · 외곽선 건물 벽 안이 아님
    ///   · 타워가 다른 건물 · 도로와 겹친 것 0 · 타워는 안 탄다
    ///   · (2026-12-19 3차 — 타워 모양을 다시 만들었다) 타워마다 층 안 차 1대 이상 · 세운 비율 0.45~0.75 · 차가 외곽선 안 · 틈 높이 안 · 서로 · 코어와 안 겹침 ·
    ///     경사로 판 층수 − 1 이상 · P 간판 둘(차 입구 벽 · 코어) · 옥상 가로등 2개 이상(외곽선 안 · 옥상 주차칸 밖) · 더한 삼각형 상한 · 새 설정 · 팔레트 줄이 애셋 파일에 있음
    /// 수(타워 · 평지 주차장 · 풀밭으로 바꾼 주차장 · 세운 차 전 v6 / 후 v7)를 적는다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Parking Ramps (ramps · barriers · towers)")]
        public static void RunOsmParkingRamps() => Run("OSM 주차장 진입로 · 차단봉 · 주차 타워", CheckOsmParkingRamps);

        private sealed class RampCheck
        {
            public int Total, Lot, Tower, AngleBad, CurveBad, JunctionBad, JunctionRetry, Sidewalk, Curb, White, NoApron, Cars, BarrierOnRoad, BarrierOnStall, SignOnRoad, SignOnStall, NoSign;
            /// <summary>(3차) 정지선 — 하나가 아님 · 진입로 폭과 다름 · 차단봉보다 주차장 쪽 · 보도 경사 · 도로 땅 위 · 두께가 0.3~0.4m 밖. 표지판 — P 면이 둘이 아니거나 한 쌍이 아님 · 좌우 반전 · 판 모서리가 외곽선 건물 안.</summary>
            public int StopCount, StopWidth, StopBehind, StopOnWalk, StopThick, SignFaces, SignMirrored, SignInWall;
            public float StopNearest = float.MaxValue, StopRoomLeast = float.MaxValue;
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
            int[] occ = CityEntrances.OccupancyOf(city);
            // 점(격자)이 외곽선 건물(돌출 · 주차 타워)의 바닥 조각 안인가 — 키운 표지판 판이 벽을 뚫는지 본다. 모델 건물은 칸만 알아(모델은 칸보다 작다) 여기서는 안 센다.
            var outlinePieces = new Dictionary<int, List<Vector2[]>>();
            bool InOutlineBuilding(Vector2 g)
            {
                int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
                if (ix < 0 || iy < 0 || ix >= city.Width || iy >= city.Height) return false;
                int id = occ[iy * city.Width + ix];
                if (id < 0 || city.Buildings[id].Outline == null) return false;
                if (!outlinePieces.TryGetValue(id, out List<Vector2[]> pieces))
                {
                    pieces = new List<Vector2[]>();
                    var list = ExtrudeGeometry.Pieces(city.Buildings[id], city.Buildings[id].AllParts(), out _);
                    if (list != null) foreach (var (piece, _) in list) pieces.Add(piece);
                    outlinePieces[id] = pieces;
                }
                return pieces.Any(piece => ExtrudeGeometry.Inside(piece, g));
            }
            var tris = new Dictionary<string, (Vector3[] V, int[] T)>();
            foreach (string part in new[] { "Sidewalk", "Curb", "White", "Apron", "Driveway" })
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
                // v8 평지 주차장 — 첫 규칙(15m)으로 못 낸 곳은 낮춘 기준(parkingRampRetryClearMeters)으로 다시 냈다(6단계). 타워 · 옛 생성기는 15m 그대로.
                float clearLimit = r.TowerId < 0 && city.SidewalkMeters > 0f ? config.ParkingRampRetryClearMeters : config.ParkingRampClearMeters;
                if (contact.JunctionMeters < clearLimit) { check.JunctionBad++; check.Detail.Add($"{where} 교차로 {contact.JunctionMeters:F1}m ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                else if (contact.JunctionMeters < config.ParkingRampClearMeters) check.JunctionRetry++;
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
                // v8 — 보도 띠를 건너는 자리에 보도 색 낮춘 경사가 깔렸다(도로 면의 Apron 조각)
                if (city.SidewalkMeters > 0f && Count("Apron", walkMax + .1f, edgeMin - .1f) == 0) { check.NoApron++; check.Detail.Add($"{where} 경사 없음 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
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
                // 정지선(3차) — 그린 기록(ParkingLots.StopLines)을 진입로 자료(차단봉 자리 · 보도 시작 · 폭)와 도로 거리장에 댄다
                var stops = parking.StopLines.Where(x => ReferenceEquals(x.Ramp, r)).ToList();
                if (stops.Count != 1) { check.StopCount++; check.Detail.Add($"{where} 정지선 {stops.Count}개(1개여야 한다) ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                foreach (var (_, from, to, half) in stops)
                {
                    float boomFace = r.BarrierS + config.ParkingBarrierBoomThicknessMeters * .5f, walkMin = r.SidewalkFrom.Min();
                    check.StopNearest = Mathf.Min(check.StopNearest, from - boomFace);
                    check.StopRoomLeast = Mathf.Min(check.StopRoomLeast, walkMin - to);
                    if (Mathf.Abs(half - hw) > .01f) { check.StopWidth++; check.Detail.Add($"{where} 정지선 반폭 {half:F2}m ≠ 진입로 반폭 {hw:F2}m"); }
                    if (from <= boomFace) { check.StopBehind++; check.Detail.Add($"{where} 정지선이 차단봉보다 주차장 쪽 — 선 {from:F2}~{to:F2}m · 봉 도로 쪽 면 {boomFace:F2}m"); }
                    var corners = new[] { o + r.Direction * from - r.Lateral * half, o + r.Direction * from + r.Lateral * half, o + r.Direction * to - r.Lateral * half, o + r.Direction * to + r.Lateral * half };
                    if (to > walkMin || corners.Any(p => RoadGeometry.OnRoadLand(field, p / cell)))
                    {
                        check.StopOnWalk++;
                        check.Detail.Add($"{where} 정지선이 보도 경사 · 도로 땅 위 — 선 {from:F2}~{to:F2}m · 보도 시작 {walkMin:F2}m · 차단봉 s {r.BarrierS:F2}m ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})");
                    }
                    if (to - from < .3f - 1e-3f || to - from > .4f + 1e-3f) { check.StopThick++; check.Detail.Add($"{where} 정지선 두께 {to - from:F2}m(0.3~0.4m 밖)"); }
                }
                if (!r.SignOk) { check.NoSign++; check.Detail.Add($"{where} 표지판 자리 없음"); }
                else
                {
                    // 판은 기둥 가운데 · 가로(진입로 가로 방향) 반폭 = 한 변의 반 · 길 방향 반두께 — 기둥 + 판 네 모서리를 본다(3차에 판이 0.6 → 1.2m로 커졌다)
                    Vector2 sign = o + r.Direction * r.SignAlong + r.Lateral * r.SignLateral;
                    var signPoints = new List<Vector2> { sign };
                    float half = config.ParkingSignSizeMeters * .5f, plate = ParkingLots.SignPlateHalfThicknessMeters;
                    foreach (float t in new[] { -half, half }) foreach (float u in new[] { -plate, plate }) signPoints.Add(sign + r.Lateral * t + r.Direction * u);
                    if (signPoints.Any(p => RoadGeometry.OnRoadLand(field, p / cell))) { check.SignOnRoad++; check.Detail.Add($"{where} 표지판이 보도 · 차도 위 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                    if (signPoints.Any(p => OnStall(p / cell, false))) { check.SignOnStall++; check.Detail.Add($"{where} 표지판이 주차칸 위 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                    if (signPoints.Any(p => InOutlineBuilding(p / cell))) { check.SignInWall++; check.Detail.Add($"{where} 표지판 판이 외곽선 건물 벽 안 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                    // 양면(3차) — P 면 둘: 하나는 차도 쪽(+길 방향) · 하나는 주차장 쪽(−길 방향) · 둘 다 판 밖(자기 법선 쪽)
                    var faces = parking.SignFaces.Where(x => ReferenceEquals(x.Ramp, r)).ToList();
                    bool pair = faces.Count == 2 && faces.Count(x => Vector2.Dot(x.Normal, r.Direction) > .99f) == 1 && faces.Count(x => Vector2.Dot(x.Normal, r.Direction) < -.99f) == 1
                                && faces.All(x => Vector2.Dot(x.Stem - sign, x.Normal) > plate && Vector2.Dot(x.Bowl - sign, x.Normal) > plate);
                    if (!pair) { check.SignFaces++; check.Detail.Add($"{where} 표지판 P 면 {faces.Count}개 — 차도 쪽 하나 · 주차장 쪽 하나가 아니다"); }
                    // 좌우 반전 없음 — 그 면을 마주 보는 사람(보는 방향 = −법선)의 오른쪽(위 × 보는 방향)에 P의 고리가, 왼쪽에 세로 줄이 있어야 「P」로 읽힌다
                    foreach (var (_, normal, stem, bowl) in faces)
                    {
                        Vector3 viewerRight = Vector3.Cross(Vector3.up, -new Vector3(normal.x, 0f, normal.y));
                        Vector2 toBowl = bowl - stem;
                        if (Vector3.Dot(new Vector3(toBowl.x, 0f, toBowl.y), viewerRight) <= 0f) { check.SignMirrored++; check.Detail.Add($"{where} 표지판 P가 좌우 반전 — {(Vector2.Dot(normal, r.Direction) > 0f ? "차도 쪽" : "주차장 쪽")} 면"); }
                    }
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
            ok &= Expect(report, check.CurveBad == 0 && check.JunctionBad == 0, $"휘어진 구간 · 교차로에서 {config.ParkingRampClearMeters:F0}m(v8 다시 시도한 평지 주차장은 {config.ParkingRampRetryClearMeters:F0}m) 안에 닿은 진입로 — 휘어진 곳 {check.CurveBad} · 교차로 {check.JunctionBad}(목표 0) · 낮춘 기준으로 낸 것(교차로 {config.ParkingRampRetryClearMeters:F0}~{config.ParkingRampClearMeters:F0}m) {check.JunctionRetry}");
            ok &= Expect(report, check.Sidewalk == 0 && check.Curb == 0 && check.NoApron == 0, $"진입로 위에 남은 보도 조각 {check.Sidewalk} · 연석 조각 {check.Curb} · 보도 색 낮춘 경사가 없는 진입로 {check.NoApron}(진입로 수 · 목표 0 — 보도는 낮춘 경사로 바뀐다)");
            ok &= Expect(report, check.White == 0, $"진입로 입에 남은 흰 가장자리선 {check.White}(목표 0)");
            ok &= Expect(report, check.Cars == 0, $"진입로 위 세운 차 {check.Cars}(목표 0)");
            ok &= Expect(report, check.BarrierOnRoad == 0 && check.BarrierOnStall == 0 && check.SignOnRoad == 0 && check.SignOnStall == 0,
                         $"차단봉이 보도 · 차도 {check.BarrierOnRoad} · 주차칸 · 차 {check.BarrierOnStall} / 표지판이 보도 · 차도 {check.SignOnRoad} · 주차칸 · 차 {check.SignOnStall}(목표 0)");
            ok &= Expect(report, check.NoSign == 0 && parking.Barriers == check.Total && parking.Signs == check.Total,
                         $"차단봉 {parking.Barriers} · 표지판 {parking.Signs} = 진입로 {check.Total} · 표지판 자리 없음 {check.NoSign}");
            // ── 3차(2026-12-19) — 키운 차단봉 · 표지판 · 정지선 · 양면 P ──
            // 치수는 사람 지시 값이다 — 애셋이 코드 기본값을 덮으므로 적용값(config)으로 본다. 새 필드(정지선 두께)는 애셋 파일에 줄이 있어야 한다(없으면 코드 기본값이 조용히 적용값이 된다).
            bool Near(float a, float b) => Mathf.Abs(a - b) < 1e-3f;
            string assetText = System.IO.File.ReadAllText("Assets/_Project/Data/SimConfig.asset");
            ok &= Expect(report, Near(config.ParkingBarrierPostHeightMeters, 1.2f) && Near(config.ParkingBarrierBoomThicknessMeters, .15f) && Near(config.ParkingSignSizeMeters, 1.2f) && Near(config.ParkingSignPoleMeters, 3f),
                         $"치수(적용값) — 차단봉 기둥 {config.ParkingBarrierPostHeightMeters:F2}m(지시 1.2) · 봉 두께 {config.ParkingBarrierBoomThicknessMeters:F2}m(0.15) · 표지판 한 변 {config.ParkingSignSizeMeters:F2}m(1.2) · 표지판 기둥 {config.ParkingSignPoleMeters:F2}m(3)");
            ok &= Expect(report, config.ParkingStopLineMeters >= .3f - 1e-3f && config.ParkingStopLineMeters <= .4f + 1e-3f && assetText.Contains("parkingStopLineMeters:"),
                         $"정지선 두께(적용값) {config.ParkingStopLineMeters:F2}m(지시 0.3~0.4) · SimConfig.asset에 parkingStopLineMeters 줄 {(assetText.Contains("parkingStopLineMeters:") ? "있음" : "없음")}");
            report.AppendLine($"    정지선 — 차단봉 봉의 도로 쪽 면에서 가장 가까운 선 {check.StopNearest:F2}m · 선 끝에서 보도 시작까지 가장 좁은 여유 {check.StopRoomLeast:F2}m");
            ok &= Expect(report, parking.StopLines.Count == check.Total && check.StopCount == 0 && check.StopWidth == 0,
                         $"정지선 {parking.StopLines.Count} = 진입로 {check.Total} — 하나가 아닌 진입로 {check.StopCount} · 진입로 폭과 다른 것 {check.StopWidth}(목표 0)");
            ok &= Expect(report, check.StopBehind == 0 && check.StopOnWalk == 0 && check.StopThick == 0,
                         $"정지선이 차단봉보다 주차장 쪽 {check.StopBehind} · 보도 경사 · 도로 땅 위 {check.StopOnWalk} · 두께 0.3~0.4m 밖 {check.StopThick}(목표 0)");
            ok &= Expect(report, parking.SignFaces.Count == 2 * parking.Signs && check.SignFaces == 0 && check.SignMirrored == 0,
                         $"표지판 P 면 {parking.SignFaces.Count} = 표지판 {parking.Signs} × 2(차도 쪽 · 주차장 쪽) — 한 쌍이 아닌 표지판 {check.SignFaces} · 좌우 반전된 면 {check.SignMirrored}(목표 0)");
            ok &= Expect(report, check.SignInWall == 0, $"키운 표지판 판(반폭 {config.ParkingSignSizeMeters * .5f:F2}m)이 외곽선 건물 벽 안 {check.SignInWall}(목표 0 — 자리 판정 SignFree는 기둥 둘레 0.4m만 본다)");

            // ── 주차 타워 ──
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

            // ── 주차 타워 모양(2026-12-19 3차 — 사람 확인 「무엇인지 알아볼 수 없다」 뒤 다시 만든 것) ──
            // 돌출 건물 메시는 올린 뒤 못 읽으므로(UploadMeshData(true)) 메시를 만들 때 남긴 기록(ExtrudedBuildings.TowerStatsOf)을 외곽선 · 옥상 주차칸에 댄다.
            int shapeTowers = 0, noStats = 0, noDeckCars = 0, ratioBad = 0, carOutside = 0, carHeight = 0, carOverlap = 0, carOnCore = 0, rampBad = 0, rampSteep = 0, signBad = 0;
            int lampFew = 0, lampOutside = 0, lampOnStall = 0, trianglesOver = 0, openingMissing = 0, deckStalls = 0, deckCars = 0, extraTotal = 0, extraWorst = 0, towerTriangles = 0, lampTotal = 0;
            // 2026-12-20 검토 반영 — 바닥판이 외곽선 밖 · 차가 어두운 안벽 · 끝 막이에 걸침 · 경사로 벽 바깥이 막힘(안 막힌 벽이 있는데 / 사방이 막혀서)
            int deckOutside = 0, carOnDark = 0, rampHiddenWrong = 0, rampHiddenAll = 0;
            float ratioLow = float.MaxValue, ratioHigh = 0f;
            var shapeDetail = new List<string>();
            float carHalfLength = ParkingTowers.CarLengthMeters * .5f, carHalfWidth = ParkingTowers.CarWidthMeters * .5f;
            float gapFrom = config.ParkingTowerParapetMeters, gapTo = config.ParkingTowerParapetMeters + config.ParkingTowerGapMeters;
            for (int id = 0; id < city.Buildings.Count; id++)
            {
                BuildingPlan plan = city.Buildings[id];
                if (plan.Type != BuildingType.ParkingTower) continue;
                shapeTowers++;
                ParkingTowers.TowerStats shape = meshes.TowerStatsOf(id);
                if (shape == null) { noStats++; shapeDetail.Add($"타워 #{id} 모양 기록 없음"); continue; }
                var pieces = ParkingTowers.PiecesOf(plan, out Vector2[] ring);
                bool InTower(Vector2 g)
                {
                    foreach (var (piece, _) in pieces) if (ExtrudeGeometry.Inside(piece, g)) return true;
                    return false;
                }
                deckStalls += shape.DeckStalls;
                deckCars += shape.DeckCars;
                extraTotal += shape.ExtraTriangles;
                towerTriangles += shape.Triangles;
                extraWorst = Mathf.Max(extraWorst, shape.ExtraTriangles);
                lampTotal += shape.Lamps;
                if (shape.DeckCars < 1 || shape.Cars.Count != shape.DeckCars) { noDeckCars++; shapeDetail.Add($"타워 #{id} 층 안 차 {shape.DeckCars}대(칸 {shape.DeckStalls})"); }
                if (shape.DeckStalls > 0)
                {
                    float ratio = shape.DeckCars / (float)shape.DeckStalls;
                    // 칸이 적은 타워는 한두 대로 비율이 크게 흔들린다 — 20칸부터 타워마다 본다(전체 비율은 아래에서 따로)
                    if (shape.DeckStalls >= 20)
                    {
                        ratioLow = Mathf.Min(ratioLow, ratio);
                        ratioHigh = Mathf.Max(ratioHigh, ratio);
                        if (ratio < .45f || ratio > .75f) { ratioBad++; shapeDetail.Add($"타워 #{id} 층 안 차 비율 {ratio:F2}({shape.DeckCars}/{shape.DeckStalls})"); }
                    }
                }
                var core = ParkingTowers.CoreRect(pieces, city.TowerRamps.TryGetValue(id, out TowerRamp towerRamp) ? towerRamp.Opening : ParkingTowers.FallbackOpening(pieces, ring), config);
                Vector2 coreCenter = (core.Min + core.Max) * .5f * cell, coreHalf = (core.Max - core.Min) * .5f * cell;
                float towerRoofY = ParkingTowers.RoofY(pieces, config, Surface), towerLevel0 = towerRoofY - config.ParkingTowerFloors * config.ParkingTowerFloorMeters;
                for (int k = 0; k < shape.Cars.Count; k++)
                {
                    ParkingTowers.DeckCar car = shape.Cars[k];
                    Vector2 side = new(-car.Nose.y, car.Nose.x);
                    bool outside = false;
                    foreach (float dl in new[] { -carHalfLength, carHalfLength })
                        foreach (float dw in new[] { -carHalfWidth, carHalfWidth })
                            if (!InTower(car.Center + (car.Nose * dl + side * dw) / cell)) outside = true;
                    if (outside) { carOutside++; if (carOutside <= 5) shapeDetail.Add($"타워 #{id} 차가 외곽선 밖 ({car.Center.x:F2},{car.Center.y:F2}) {car.Floor + 1}층"); }
                    // 틈 = 그 층 바닥에서 난간 위 ~ 위층 바닥판 밑 — 차 위 끝이 그 안에 있어야 바깥에서 보인다(난간보다 낮으면 가려지고 천장보다 높으면 바닥판을 뚫는다)
                    // 1층 차는 띄운 바닥판(ParkingTowers.GroundDeckLiftMeters — 지형과 같은 평면이면 깜빡인다) 위에 선다. 틈 높이는 그 층 바닥에서 잰다.
                    float floorY = towerLevel0 + car.Floor * config.ParkingTowerFloorMeters, deck = floorY + ParkingTowers.DeckLift(car.Floor);
                    if (car.Floor < 0 || car.Floor >= config.ParkingTowerFloors || Mathf.Abs(car.DeckY - deck) > .01f || car.TopY <= floorY + gapFrom || car.TopY >= floorY + gapTo) carHeight++;
                    foreach (var (faceA, faceB) in shape.DarkFaces)
                    {
                        Vector2 a = faceA * cell, b = faceB * cell;
                        float half = (b - a).magnitude * .5f;
                        if (half < 1e-3f || !ParkingTowers.RectsOverlap(car.Center * cell, car.Nose, carHalfLength, carHalfWidth, (a + b) * .5f, (b - a) / (half * 2f), half, .001f)) continue;
                        carOnDark++;
                        if (carOnDark <= 5) shapeDetail.Add($"타워 #{id} 차가 어두운 안벽 · 끝 막이에 걸침 ({car.Center.x:F2},{car.Center.y:F2}) {car.Floor + 1}층");
                        break;
                    }
                    if (coreHalf.x > 0f && ParkingTowers.RectsOverlap(car.Center * cell, car.Nose, carHalfLength, carHalfWidth, coreCenter, Vector2.right, coreHalf.x, coreHalf.y)) carOnCore++;
                    for (int j = k + 1; j < shape.Cars.Count; j++)
                        if (shape.Cars[j].Floor == car.Floor && (shape.Cars[j].Center - car.Center).sqrMagnitude * cell * cell < 36f &&
                            ParkingTowers.RectsOverlap(car.Center * cell, car.Nose, carHalfLength, carHalfWidth, shape.Cars[j].Center * cell, shape.Cars[j].Nose, carHalfLength, carHalfWidth)) carOverlap++;
                }
                if (shape.RampPanels < shape.Floors - 1 || shape.RampPanels < 1) { rampBad++; shapeDetail.Add($"타워 #{id} 경사로 판 {shape.RampPanels}개(층 {shape.Floors})"); }
                if (shape.DeckOutside > 0) { deckOutside += shape.DeckOutside; shapeDetail.Add($"타워 #{id} 층 안 바닥판 꼭짓점 {shape.DeckOutside}개가 외곽선 밖(0.3m 넘게)"); }
                if (shape.RampPanels > 0 && shape.RampOutsideBlocked >= ParkingTowers.RampBlockedShare)
                {
                    if (shape.RampClearWalls > 0) rampHiddenWrong++; else rampHiddenAll++;
                    shapeDetail.Add($"타워 #{id} 경사로 벽 바깥이 막힘 — 막힌 몫 {shape.RampOutsideBlocked:F2} · 안 막힌 다른 벽 {shape.RampClearWalls}");
                }
                if (shape.RampSteep) { rampSteep++; shapeDetail.Add($"타워 #{id} 경사로가 1:{ParkingTowers.RampMinRunPerRise:F0}보다 가파름 — 벽 {shape.RampWallMeters:F1}m · 판 가로 {shape.RampRunMeters:F1}m(가장 긴 벽도 짧다)"); }
                if (shape.WallSigns != 1 || shape.CoreSigns != 1) { signBad++; shapeDetail.Add($"타워 #{id} P 간판 — 차 입구 벽 {shape.WallSigns} · 코어 {shape.CoreSigns}"); }
                if (!shape.OpeningDrawn) { openingMissing++; shapeDetail.Add($"타워 #{id} 1층 차 입구를 벽에 못 뚫음(생성기가 정한 자리가 그리는 벽 위에 없다)"); }
                if (shape.Lamps < 2 || shape.LampAt.Count != shape.Lamps) { lampFew++; shapeDetail.Add($"타워 #{id} 옥상 가로등 {shape.Lamps}개"); }
                parking.RoofLots.TryGetValue(id, out ParkingLot roofLot);
                foreach (Vector2 lamp in shape.LampAt)
                {
                    if (!InTower(lamp)) lampOutside++;
                    if (roofLot == null) continue;
                    foreach (ParkingStall stall in roofLot.Stalls)
                    {
                        Vector2 rel = (lamp - stall.Center) * cell, stallSide = new(-stall.Front.y, stall.Front.x);
                        if (Mathf.Abs(Vector2.Dot(rel, stall.Front)) < ParkingLot.StallDepth * .5f && Mathf.Abs(Vector2.Dot(rel, stallSide)) < ParkingLot.StallWidth * .5f) { lampOnStall++; break; }
                    }
                }
                if (shape.ExtraTriangles > ParkingTowers.ExtraTriangleLimit) { trianglesOver++; shapeDetail.Add($"타워 #{id} 더한 삼각형 {shape.ExtraTriangles}"); }
            }
            float deckRatio = deckStalls > 0 ? deckCars / (float)deckStalls : 0f;
            report.AppendLine($"    주차 타워 모양(3차) — 층 안 주차칸 {deckStalls} · 세운 차 {deckCars}(비율 {deckRatio:F2} · 20칸 넘는 타워 중 가장 낮은 {(ratioLow == float.MaxValue ? 0f : ratioLow):F2} · 높은 {ratioHigh:F2}) · 옥상 가로등 {lampTotal} · " +
                              $"타워 삼각형 {towerTriangles}(그중 3차에 더한 안쪽 바닥 · 차 · 경사로 · 간판 · 가로등 {extraTotal} · 타워 하나 최대 {extraWorst} · 상한 {ParkingTowers.ExtraTriangleLimit})");
            foreach (string d in shapeDetail.Take(30)) report.AppendLine("    · " + d);
            ok &= Expect(report, shapeTowers == towers && noStats == 0 && noDeckCars == 0, $"타워마다 층 안 차 1대 이상 — 모양 기록 없는 타워 {noStats} · 차가 없는 타워 {noDeckCars}(목표 0)");
            ok &= Expect(report, deckRatio >= .45f && deckRatio <= .75f && ratioBad == 0,
                         $"층 안 차 비율 {deckRatio:F2}(설정 {config.ParkingTowerCarFraction:F2} · 0.45~0.75) — 벗어난 타워 {ratioBad}(20칸 넘는 타워만 · 목표 0)");
            ok &= Expect(report, carOutside == 0 && carHeight == 0 && carOverlap == 0 && carOnCore == 0,
                         $"층 안 차가 외곽선 밖 {carOutside} · 틈 높이(난간 위 {gapFrom:F1}m ~ 천장 {gapTo:F1}m) 밖 {carHeight} · 서로 겹친 쌍 {carOverlap} · 코어와 겹친 것 {carOnCore}(목표 0)");
            ok &= Expect(report, deckOutside == 0 && carOnDark == 0, $"층 안 바닥판이 외곽선 밖으로 나간 꼭짓점 {deckOutside} · 어두운 안벽 · 끝 막이에 걸친 차 {carOnDark}(목표 0 — 좁은 날개 · 오목 모퉁이 · 1m 미만 토막)");
            ok &= Expect(report, ParkingTowers.GroundDeckLiftMeters >= ParkingLots.RampLift && ParkingTowers.GroundDeckLiftMeters > CityStreets.CurbHeight,
                         $"1층 바닥판을 땅 위로 {ParkingTowers.GroundDeckLiftMeters:F2}m 띄움 — 진입로 판 {ParkingLots.RampLift:F2} · 연석 {CityStreets.CurbHeight:F2}보다 위(지형 · 보도 포장과 같은 평면이면 깜빡인다)");
            ok &= Expect(report, rampHiddenWrong == 0 && rampHiddenAll == 0,
                         $"경사로 벽 바깥(판 구간 · 벽 밖 {ParkingTowers.RampClearNearMeters:F0} · {ParkingTowers.RampClearFarMeters:F0}m)이 다른 건물에 막힌 타워 — 안 막힌 벽이 있는데 {rampHiddenWrong} · 사방이 막혀서 {rampHiddenAll}(목표 0 — 막히면 경사로가 바깥에서 안 보인다)");
            ok &= Expect(report, rampBad == 0, $"경사로 판이 층수 − 1({config.ParkingTowerFloors - 1})개보다 적은 타워 {rampBad}(목표 0) · 1:{ParkingTowers.RampMinRunPerRise:F0}보다 가파른 타워 {rampSteep}(벽이 짧아서 — 수만 적는다)");
            ok &= Expect(report, signBad == 0 && openingMissing == 0, $"P 간판이 둘(차 입구 벽 1 · 코어 1)이 아닌 타워 {signBad} · 1층 차 입구를 못 뚫은 타워 {openingMissing}(목표 0)");
            ok &= Expect(report, lampFew == 0 && lampOutside == 0 && lampOnStall == 0, $"옥상 가로등이 2개보다 적은 타워 {lampFew} · 외곽선 밖 {lampOutside} · 옥상 주차칸 위 {lampOnStall}(목표 0)");
            ok &= Expect(report, trianglesOver == 0, $"3차에 더한 삼각형이 상한 {ParkingTowers.ExtraTriangleLimit}을 넘은 타워 {trianglesOver}(목표 0 — 타워 하나 최대 {extraWorst})");
            // 색 · 값 — 밝기 차례(바닥판 띠 > 콘크리트 > 안쪽 바닥 > 틈)와 애셋 파일의 줄(없으면 코드 기본값이 조용히 적용값이 된다 — 애셋을 고쳐도 안 듣는 것처럼 보인다)
            ok &= Expect(report, palette.ParkingTowerSlabEdge.grayscale > palette.ParkingTowerConcrete.grayscale && palette.ParkingTowerConcrete.grayscale > palette.ParkingTowerDeck.grayscale
                                 && palette.ParkingTowerDeck.grayscale > palette.ParkingTowerInnerDeck.grayscale && palette.ParkingTowerInnerDeck.grayscale > palette.ParkingTowerGap.grayscale
                                 && palette.ParkingTowerCarColors.Length > 0,
                         $"타워 색 밝기 — 바닥판 띠 {palette.ParkingTowerSlabEdge.grayscale:F2} > 콘크리트 {palette.ParkingTowerConcrete.grayscale:F2} > 옥상 바닥 {palette.ParkingTowerDeck.grayscale:F2} > " +
                         $"층 안 바닥 {palette.ParkingTowerInnerDeck.grayscale:F2} > 틈 안벽 {palette.ParkingTowerGap.grayscale:F2} · 차 색 {palette.ParkingTowerCarColors.Length}가지");
            string towerConfigText = System.IO.File.ReadAllText("Assets/_Project/Data/SimConfig.asset"), towerPaletteText = System.IO.File.ReadAllText("Assets/_Project/Data/FirePalette.asset");
            var missingLines = new List<string>();
            foreach (string key in new[] { "parkingTowerDeckDepthMeters", "parkingTowerParapetThicknessMeters", "parkingTowerCarFraction", "parkingTowerSignMeters", "parkingTowerLampCount", "parkingTowerLampHeightMeters", "parkingTowerRampRunPerRise", "parkingTowerRampOutsetMeters" })
                if (!towerConfigText.Contains("  " + key + ":")) missingLines.Add("SimConfig." + key);
            foreach (string key in new[] { "parkingTowerSlabEdge", "parkingTowerInnerDeck", "parkingTowerCarColors" })
                if (!towerPaletteText.Contains("  " + key + ":")) missingLines.Add("FirePalette." + key);
            ok &= Expect(report, missingLines.Count == 0, $"3차 새 값 · 색 줄이 애셋 파일에 있음 — 없는 줄 {missingLines.Count}{(missingLines.Count > 0 ? ": " + string.Join(" · ", missingLines) : "")}");
            meshes.Release();
            streets.Release();
            parking.Release();
            return ok;
        }
    }
}
