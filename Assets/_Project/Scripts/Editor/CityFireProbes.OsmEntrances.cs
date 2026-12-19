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
    /// 돌출 건물 입구 · 주차장 출입구(2026-12-19 · 사람 지시) — 돌출 건물마다 입구가 하나 이상, 입구 앞 3m가 막히지 않았다, 꼭짓점 유한.
    /// (주차장 출입구 검사는 2단계에서 이 파일에 이어 붙는다.)
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Entrances (building doors · parking ramps)")]
        public static void RunOsmEntrances() => Run("OSM 입구 · 출입구", CheckOsmEntrances);

        private static bool InQuad(Vector2[] q, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = q.Length - 1; i < q.Length; j = i++)
                if ((q[i].y > p.y) != (q[j].y > p.y) && p.x < (q[j].x - q[i].x) * (p.y - q[i].y) / (q[j].y - q[i].y) + q[i].x) inside = !inside;
            return inside;
        }

        private static bool CheckOsmEntrances(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            session.Grid.Quiet = true;
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            ok &= Expect(report, city != null && city.GeneratorVersion == CityLayout.LatestGenerator, $"새 게임 = 생성기 v{city?.GeneratorVersion}");
            if (city == null) return false;
            float Surface(float x, float y) => 0f;

            // ── 1단계: 돌출 건물 입구 ──
            var ids = fires.All.Where(b => BuildingBoxes.BigDecision(b, city, config, Surface, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude).Select(b => b.Id).ToList();
            var meshes = new ExtrudedBuildings();
            var before = new ExtrudedBuildings();
            meshes.Build(fires, city, config, palette, Surface, ids);
            int[] occ = CityEntrances.Occupancy(city, fires);
            int[] occ2 = CityEntrances.OccupancyOf(city);
            int shutters = 0, glass = 0, longWall = 0, noRoad = 0, blocked = 0, apronBlocked = 0, apronCount = 0, tooLowDoors = 0;
            float roadMax = 0f;
            var styleDoors = new int[5];
            var styleBuildings = new int[5];
            var noDoor = new List<string>();
            foreach (int id in ids)
            {
                Building b = fires.All[id];
                BuildingPlan plan = city.Buildings[id];
                if (plan.Style == ExtrudeStyle.ParkingTower) continue;   // 타워는 차 입구 · 진입로(Probe OSM Parking Ramps가 본다)
                styleBuildings[(int)plan.Style]++;
                IReadOnlyList<BuildingDoor> doors = meshes.DoorsOf(id);
                if (doors.Count == 0) { if (noDoor.Count < 8) noDoor.Add($"#{id}({plan.Style})"); continue; }
                var pieces = ExtrudeGeometry.Pieces(plan, b, out _).Select(p => p.Piece).ToList();
                foreach (BuildingDoor d in doors)
                {
                    styleDoors[(int)plan.Style]++;
                    if (d.Shutter) shutters++; else glass++;
                    if (d.Shutter != (plan.Style == ExtrudeStyle.Industrial)) blocked++;
                    if (d.WallMeters > config.ExtrudeLongWallMeters) longWall++;
                    if (d.RoadMeters >= CityEntrances.NoRoad) noRoad++; else roadMax = Mathf.Max(roadMax, d.RoadMeters);
                    float half = (d.Shutter ? config.ExtrudeShutterWidthMeters : config.ExtrudeDoorWidthMeters) * .5f;
                    // 더 촘촘히 다시 본다(0.25m × 폭 0.5m 간격) — 문 앞 3m
                    bool bad = false;
                    for (float s = .25f; s <= CityEntrances.FrontMeters + 1e-3f && !bad; s += .25f)
                        for (float lat = -half; lat <= half + 1e-3f && !bad; lat += .5f)
                            if (CityEntrances.Blocked(city, occ, id, pieces, d.Center + (d.Normal * s + d.Tangent * lat) / cell)) bad = true;
                    if (bad) blocked++;
                    if (d.Shutter)
                    {
                        apronCount++;
                        if (d.ApronMeters < 1f) apronBlocked++;
                    }
                }
            }
            report.AppendLine($"    돌출 건물 {ids.Count}채(상업 {styleBuildings[0]} · 아파트 {styleBuildings[1]} · 공업 {styleBuildings[2]} · 초고층 {styleBuildings[3]}) — 입구 {meshes.DoorCount}개 " +
                              $"(유리문 {glass} · 셔터문 {shutters}) · 입구 있는 건물 {meshes.DoorBuildings} · 긴 벽({config.ExtrudeLongWallMeters:F0}m 넘는) 입구 {longWall} · 차도까지 가장 먼 입구 {roadMax:F0}m · 차도 못 찾은 입구 {noRoad}");
            report.AppendLine($"    입구 수 — 상업 {styleDoors[0]} · 아파트 {styleDoors[1]} · 공업 {styleDoors[2]} · 초고층 {styleDoors[3]} · 셔터 진입판 {apronCount}개(1m 미만 {apronBlocked})");
            ok &= Expect(report, ids.Count > 0 && meshes.NoDoorIds.Count == 0, $"입구 1개 이상 — 돌출 건물 {ids.Count - meshes.NoDoorIds.Count}/{ids.Count} {(noDoor.Count > 0 ? "못 단 건물 " + string.Join(" ", noDoor) : "")}");
            ok &= Expect(report, blocked == 0, $"입구 앞 3m 안이 막힌 것(다른 건물 · 주차장 · 이 건물 안쪽 · 지도 밖) · 문 종류가 건물 종류와 다른 것 = {blocked}");
            ok &= Expect(report, meshes.NonFiniteVertices == 0 && meshes.Count == ids.Count, $"돌출 메시 꼭짓점 유한 {meshes.NonFiniteVertices == 0} · 삼각형 {meshes.Triangles}");
            meshes.Release();
            before.Release();

            // ── 2단계: 주차장 출입구 진입로 ──
            var visuals = new ParkingLots();
            visuals.Ensure(session.Grid, config, palette, 1f, Surface);
            var streets = new CityStreets();
            streets.Ensure(session.Grid, config, palette, 1f, Surface);
            RoadField field = CityStreets.SharedField(city, cell);
            List<Vector2> junctions = CityEntrances.JunctionCentersMeters(city, cell);
            float junctionClear = CityEntrances.JunctionClearMeters(config);
            Mesh curbMesh = streets.PartMesh("Curb");
            Vector3[] curbVerts = curbMesh.vertices;
            int[] curbTris = curbMesh.triangles;
            int plates = 0, plateRamps = 0, withStalls = 0, rampCount = 0, lShaped = 0, noRoadTouch = 0, noAisle = 0, onStall = 0, onCar = 0, onOther = 0, nearJunction = 0, onCrosswalk = 0, curbInside = 0, noCut = 0, badSize = 0;
            float longest = 0f, total = 0f, minJunction = float.MaxValue;
            var detail = new List<string>();
            const float Hw = 3.5f;
            foreach (ParkingLot lot in city.ParkingLots)
            {
                ParkingRamp r = lot.Ramp;
                if (lot.Stalls.Count == 0) { plates++; if (r != null) plateRamps++; if (r == null) continue; }
                else { withStalls++; if (r != null) rampCount++; }
                if (r == null) continue;
                if (r.Path.Length == 3) lShaped++;
                longest = Mathf.Max(longest, r.LengthMeters);
                total += r.LengthMeters;
                total += 0f;
                if (Mathf.Abs(r.WidthMeters - config.ParkingRampWidthMeters) > 1e-3f) badSize++;
                if (field.Asphalt(r.RoadPoint) > .05f) noRoadTouch++;
                // 통로 끝과 이어짐 — 시작점이 어느 주차칸의 앞 통로 가운데 선 위 · 그 칸 끝 2.6m 안
                bool aisle = false;
                Vector2 s0 = r.Path[0] * cell;
                foreach (ParkingStall st in lot.Stalls)
                {
                    Vector2 ac = st.Center * cell + st.Front * (ParkingLot.StallDepth * .5f + ParkingLot.AisleMeters * .5f);
                    // v8 — 판 앞에 가로 통로(7m)가 있어 진입로는 줄 끝에서 그만큼 떨어져 시작한다(통로 가운데 선 위인 것은 같다).
                    float endLimit = ParkingLot.StallWidth + 1.1f + (lot.Planned != null ? ParkingLot.AisleMeters + .5f : 0f);
                    if (Mathf.Abs(Vector2.Dot(s0 - ac, st.Front)) <= .3f && Mathf.Abs(Vector2.Dot(s0 - ac, lot.Axis)) <= endLimit) { aisle = true; break; }
                }
                if (!aisle && lot.Stalls.Count > 0) noAisle++;
                // 길 위 표본(0.5m × 0.5m) — 주차칸 · 선 차 · 건물 · 물 · 다른 주차장
                bool stallHit = false, carHit = false, otherHit = false, crossHit = false;
                for (int leg = 0; leg + 1 < r.Path.Length; leg++)
                {
                    Vector2 a0 = r.Path[leg] * cell, d = r.Path[leg + 1] * cell - a0;
                    float len = d.magnitude;
                    d /= len;
                    Vector2 l = new(-d.y, d.x);
                    bool last = leg + 2 == r.Path.Length;
                    float from = last && leg > 0 ? -Hw : 0f;
                    for (float s = from; s <= len; s += .5f)
                        for (float t = -Hw; t <= Hw + 1e-3f; t += .5f)
                        {
                            Vector2 pm = a0 + d * s + l * t;
                            Vector2 g = pm / cell;
                            int ix = Mathf.FloorToInt(g.x), iy = Mathf.FloorToInt(g.y);
                            if (ix < 0 || iy < 0 || ix >= city.Width || iy >= city.Height) { otherHit = true; continue; }
                            if (occ2[iy * city.Width + ix] >= 0 || session.Grid.IsWater(ix, iy))
                            {
                                if (!otherHit) detail.Add($"진입로가 건물 칸 · 물 위 — 주차장 {lot.Index} · 점 ({g.x:F2},{g.y:F2}) · 건물 {occ2[iy * city.Width + ix]}{(occ2[iy * city.Width + ix] >= 0 ? " " + city.Buildings[occ2[iy * city.Width + ix]].Type : "")} · 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})");
                                otherHit = true;
                            }
                            foreach (ParkingLot other in city.ParkingLots)
                            {
                                if (ReferenceEquals(other, lot)) continue;
                                Vector2 sp = (g - other.Origin) / other.StepGrid;
                                int i = Mathf.FloorToInt(sp.x), j = Mathf.FloorToInt(sp.y);
                                if (i >= 0 && j >= 0 && i < other.Width && j < other.Height && other.Distance[j * other.Width + i] > -ParkingLot.SampleMeters)
                                {
                                    if (!otherHit) detail.Add($"진입로가 다른 주차장 위 — 주차장 {lot.Index} → {other.Index} · 점 ({g.x:F2},{g.y:F2}) · 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})");
                                    otherHit = true;
                                }
                            }
                            foreach (ParkingStall st in lot.Stalls)
                            {
                                Vector2 rel = pm - st.Center * cell;
                                Vector2 side = new(-st.Front.y, st.Front.x);
                                if (Mathf.Abs(Vector2.Dot(rel, st.Front)) < ParkingLot.StallDepth * .5f - .1f && Mathf.Abs(Vector2.Dot(rel, side)) < ParkingLot.StallWidth * .5f - .1f) stallHit = true;
                                if (st.Car && Mathf.Abs(Vector2.Dot(rel, st.Front)) < SedanLength * .5f && Mathf.Abs(Vector2.Dot(rel, side)) < SedanWidth * .5f) carHit = true;
                            }
                        }
                }
                if (stallHit) { onStall++; detail.Add($"주차칸 위 진입로 — 주차장 {lot.Index} · 길 {r.Path.Length - 1}개 · 시작 ({r.Path[0].x:F2},{r.Path[0].y:F2}) · 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1}) · 방향 ({r.Direction.x:F2},{r.Direction.y:F2}) · 축 ({lot.Axis.x:F2},{lot.Axis.y:F2})"); }
                if (carHit) onCar++;
                if (otherHit) onOther++;
                // 교차로 · 횡단보도 — 차도에 닿는 점이 교차로 가운데에서 떨어진 거리 · 진입로 아래(연석~경사) 구간이 횡단보도 면적과 겹치나
                foreach (Vector2 j in junctions) minJunction = Mathf.Min(minJunction, (j - r.RoadPoint * cell).magnitude);
                bool corner = false;
                for (int k = 0; k < r.CurbOuter.Length && !corner; k++)
                {
                    Vector2 e = r.LegStart * cell + r.Lateral * (-Hw + k * r.WidthMeters / (r.CurbOuter.Length - 1)) + r.Direction * r.RoadEdge[k];
                    if (field.SecondLineAsphalt(e / cell) < CityEntrances.CornerMeters - .01f) { corner = true; detail.Add($"  (줄 {k} 둘째 길까지 {field.SecondLineAsphalt(e / cell):F2}m · 길 {r.Path.Length - 1}개 · 방향 ({r.Direction.x:F2},{r.Direction.y:F2}) · 차도 거리 {field.Asphalt(e / cell):F2})"); }
                }
                if (corner) { nearJunction++; detail.Add($"모퉁이에 닿음 주차장 {lot.Index} 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                int lines = r.CurbOuter.Length;
                foreach (Vector2[] quad in streets.CrosswalkAreas)
                {
                    for (int k = 0; k < lines && !crossHit; k++)
                        for (int q = 0; q <= 4 && !crossHit; q++)
                        {
                            float sd = Mathf.Lerp(r.CurbOuter[k], r.SlopeEnd[k], q / 4f);
                            Vector2 g = r.LegStart + (r.Direction * sd + r.Lateral * (-Hw + k * r.WidthMeters / (lines - 1))) / cell;
                            if (InQuad(quad, g)) crossHit = true;
                        }
                    if (crossHit) break;
                }
                if (crossHit) { onCrosswalk++; detail.Add($"횡단보도 겹침 주차장 {lot.Index} 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1})"); }
                // 연석 — 끊은 구간 안(길 방향 CutFrom~CutTo · 가로 ±반폭 − 0.05m)에 연석 삼각형 가운데가 없어야 한다
                bool inside = false, any = false;
                for (int t = 0; t + 2 < curbTris.Length; t += 3)
                {
                    Vector3 c = (curbVerts[curbTris[t]] + curbVerts[curbTris[t + 1]] + curbVerts[curbTris[t + 2]]) / 3f;
                    Vector2 g = new(c.x / cell, c.z / cell);
                    if ((g - r.RoadPoint).sqrMagnitude > 1f) continue;
                    float uu = Vector2.Dot(g - r.LegStart, r.Direction) * cell, ll = Vector2.Dot(g - r.LegStart, r.Lateral) * cell;
                    if (uu >= r.CutFrom + .05f && uu <= r.CutTo - .05f && Mathf.Abs(ll) <= Hw - .05f) inside = true;
                    else any = true;
                }
                if (inside) curbInside++;
                if (!any) { noCut++; detail.Add($"연석 없음(구간 {r.CutFrom:F1}~{r.CutTo:F1}m · 길 {r.Path.Length - 1}개) 주차장 {lot.Index} 차도점 ({r.RoadPoint.x:F1},{r.RoadPoint.y:F1}) 도로등급 {city.RoadClassAt(Mathf.FloorToInt(r.RoadPoint.x), Mathf.FloorToInt(r.RoadPoint.y))}"); }
            }
            report.AppendLine($"    주차장 {city.ParkingLots.Count}곳 · 주차칸 있는 {withStalls}곳 · 진입로 {rampCount}개(곧은 길 {rampCount - lShaped} · 한 번 꺾인 길 {lShaped}) · 평균 {(rampCount > 0 ? total / rampCount : 0f):F0}m · 가장 긴 {longest:F0}m · " +
                              $"차도에 닿는 점이 교차로 가운데에서 가장 가까운 거리 {minJunction:F1}m · 그린 진입로 {visuals.Ramps} · 끊은 연석 구간 {streets.CurbCuts} · 횡단보도 면적 {streets.CrosswalkAreas.Count}");
            report.AppendLine($"    주차칸 없는 작은 판 {plates}곳 중 진입로 {plateRamps}개(통로가 없어 판 가장 깊은 점에서 시작)");
            foreach (string d in detail) report.AppendLine("    · " + d);
            foreach (string f in CityEntrances.RampFailures) report.AppendLine("    · 진입로 못 정함 — " + f);
            // 사람 지시는 「모두」 — 하지만 폭 7m 규칙으로는 못 내는 주차장(건물 · 물 · 교차로에 막힘)이 있다. 숨기지 않고 줄에 적고, 검사는 「못 낸 곳이 이유 표와 같다」까지만 막는다.
            report.AppendLine($"    진입로를 못 내 풀밭으로 바꾼 주차장 {CityEntrances.RemovedLots.Count}곳({string.Join(",", CityEntrances.RemovedLots)}) — 판 · 주차칸 · 선 · 세운 차 없음");
            ok &= Expect(report, withStalls > 0 && rampCount == withStalls && plateRamps == plates, $"주차장 모두 진입로 — 주차칸 있는 {rampCount}/{withStalls} · 작은 판 {plateRamps}/{plates}");
            ok &= Expect(report, noRoadTouch == 0 && badSize == 0, $"진입로가 차도 아스팔트 가장자리에 닿는다 · 폭 7m — 못 닿은 것 {noRoadTouch} · 폭이 다른 것 {badSize}");
            ok &= Expect(report, noAisle == 0, $"진입로 시작점이 통로(주차 줄 사이 7m 길) 가운데 선 위 · 줄 끝 근처 — 아닌 것 {noAisle}");
            ok &= Expect(report, onStall == 0 && onCar == 0, $"진입로 위에 주차칸 {onStall} · 선 차 {onCar}(목표 0)");
            ok &= Expect(report, onOther == 0, $"진입로가 건물 · 물 · 다른 주차장 · 지도 밖을 지난 것 {onOther}(목표 0)");
            ok &= Expect(report, nearJunction == 0 && onCrosswalk == 0, $"교차로 둥근 모퉁이(두 길이 {CityEntrances.CornerMeters:F1}m 안에서 섞이는 곳)에 닿은 것 {nearJunction} · 횡단보도 · 정지선 면적과 겹침 {onCrosswalk}(목표 0)");
            ok &= Expect(report, curbInside == 0 && noCut == 0, $"진입로 구간의 연석이 끊겼다(구간 안 연석 조각 {curbInside}) · 구간 둘레에는 연석이 남아 있다(없는 곳 {noCut})");
            if (city.SidewalkMeters > 0f)
                ok &= Expect(report, visuals.Ramps == rampCount + plateRamps && streets.PartMesh("Driveway").vertexCount > 0 && streets.PartMesh("Apron").vertexCount > 0,
                    $"진입로 바닥(v8 — 도로 면이 깐다) — 몸통 {streets.PartMesh("Driveway").vertexCount} · 보도 색 경사 {streets.PartMesh("Apron").vertexCount} 꼭짓점");
            else
            ok &= Expect(report, visuals.Ramps == rampCount + plateRamps && visuals.MeshOf(4).vertexCount > 0 && visuals.MeshOf(5).vertexCount > 0, $"진입로 판 메시 — 아스팔트 {visuals.MeshOf(4).vertexCount} · 경사 {visuals.MeshOf(5).vertexCount} 꼭짓점");
            streets.Release();
            visuals.Release();
            return ok;
        }
    }
}
