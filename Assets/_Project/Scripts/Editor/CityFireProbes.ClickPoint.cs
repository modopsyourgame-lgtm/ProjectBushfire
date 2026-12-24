using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 찍은 위치에 정확히 도착(2026-12-23 · claude/crew-entry · 사람 결정). 3시드. 우클릭 · 「이동」 버튼은 둘 다
    /// <see cref="UnitManager.CommandAt"/>에 찍은 점(exact)을 넘기는 같은 길이라 여기서는 그 함수를 부른다(화면 → 점은 빌드 자체 검사).
    ///   ① 도로 위 100점 한 대 — 도착 오차 평균 · 최대(1m 이내) ② 소화전 5~15m 옆 도로 = 이동(급수 아님) · 점을 누르면 급수
    ///   ③ 4대를 한 점 — 한 대 1m 이내 · 겹침 0 ④ 도로 밖 50점 — 설 자리가 옛 후보점보다 멀지 않은 길가 ⑤ 가장 기운 도로 20점.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Click Point")]
        public static void RunClickPoint() => Run("찍은 위치 도착", CheckClickPoint);

        private static bool CheckClickPoint(StringBuilder report)
        {
            var (config, catalog) = Assets();
            SimConfig quiet = QuietCityConfig(config);
            bool ok = true;
            float dt = config.TickInterval, cell = config.CellSizeMeters;
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                    var trucks = s.Units.Trucks.ToList();
                    var rng = new System.Random(seed * 31 + 7);
                    Vector2 hq = s.Units.Station.Cell;
                    var roads = new List<Vector2Int>();
                    for (int y = (int)hq.y - 40; y <= (int)hq.y + 40; y++)
                        for (int x = (int)hq.x - 40; x <= (int)hq.x + 40; x++)
                            if (s.Grid.InBounds(x, y) && s.Grid.VehicleCanStandAt(x, y)) roads.Add(new Vector2Int(x, y));
                    Vector2 RandomIn(Vector2Int c) => new(c.x + .05f + .9f * (float)rng.NextDouble(), c.y + .05f + .9f * (float)rng.NextDouble());

                    // 한 대를 시작 자리에 놓고 명령 → 설 때까지.
                    float Drive(FireTruck truck, Vector2 aim, out bool moved)
                    {
                        Vector2Int from = roads.Where(c => Vector2.Distance(c + Vector2.one * .5f, aim) is > 4f and < 12f)
                            .OrderBy(_ => rng.Next()).DefaultIfEmpty(roads[rng.Next(roads.Count)]).First();
                        PlaceTruck(s, truck, from + Vector2.one * .5f, dt);
                        s.Units.SelectOnly(truck);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(aim), true, out moved, aim);
                        for (int i = 0; i < 1500 && truck.ShownOrderSpot != null; i++) s.Advance(dt);
                        return Vector2.Distance(truck.Position, aim) * cell;
                    }

                    // 다른 차는 멀리 치워 둔다(자리를 안 막게).
                    void Park()
                    {
                        for (int i = 1; i < trucks.Count; i++) PlaceTruck(s, trucks[i], (Vector2)s.Units.Station.Cell + new Vector2(.5f, .5f), dt);
                    }
                    Park();

                    // ① 도로 위 100점.
                    var errors = new List<float>();
                    foreach (Vector2Int c in roads.OrderBy(_ => rng.Next()).Take(100))
                        errors.Add(Drive(trucks[0], RandomIn(c), out _));
                    ok &= Expect(report, errors.Count == 100 && errors.Max() <= 1f,
                        $"시드 {seed} ① 도로 위 {errors.Count}점 도착 오차 평균 {errors.Average():F2}m · 최대 {errors.Max():F2}m · 1m 넘음 {errors.Count(e => e > 1f)}");

                    // ② 소화전 옆 도로.
                    int near = 0, asMove = 0, asRefill = 0;
                    foreach (WaterPoint p in s.Units.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, hq) < 30f).Take(20))
                    {
                        Vector2? beside = null;
                        for (int k = 0; k < 40 && beside == null; k++)
                        {
                            float a = (float)rng.NextDouble() * Mathf.PI * 2f, r = Mathf.Lerp(5f, 15f, (float)rng.NextDouble()) / cell;
                            Vector2 q = p.Center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                            if (s.Grid.VehicleCanStandAt(Mathf.FloorToInt(q.x), Mathf.FloorToInt(q.y))) beside = q;
                        }
                        if (beside is not { } aim) continue;
                        near++;
                        PlaceTruck(s, trucks[0], roads[rng.Next(roads.Count)] + Vector2.one * .5f, dt);
                        s.Units.SelectOnly(trucks[0]);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(aim), true, out _, aim);
                        if (trucks[0].ShownOrderSpot is { } spot && Vector2.Distance(spot, aim) * cell < 1f) asMove++;
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(p.Center), true, out _, p.Center, clickedHydrant: p);
                        if (s.Units.HydrantUsers(p) >= 1) asRefill++;
                    }
                    ok &= Expect(report, near > 0 && asMove == near && asRefill == near,
                        $"시드 {seed} ② 소화전 5~15m 옆 도로 {near}곳 — 그냥 이동 {asMove} · 소화전 점을 누르면 급수 {asRefill}");

                    // ③ 4대를 한 점.
                    int bunch = 0;
                    float worstClosest = 0f;
                    int overlaps = 0;
                    foreach (Vector2Int c in roads.OrderBy(_ => rng.Next()).Take(10))
                    {
                        Vector2 aim = RandomIn(c);
                        foreach (var (t, i) in trucks.Select((t, i) => (t, i)))
                            PlaceTruck(s, t, roads[rng.Next(roads.Count)] + Vector2.one * .5f, dt);
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, c, true, out _, aim);
                        for (int i = 0; i < 4000 && trucks.Any(t => t.ShownOrderSpot != null); i++) s.Advance(dt);
                        bunch++;
                        bool bad = trucks.Min(t => Vector2.Distance(t.Position, aim)) * cell > 1f;
                        for (int a = 0; a < trucks.Count; a++)
                            for (int b = a + 1; b < trucks.Count; b++)
                                bad |= Vector2.Distance(trucks[a].Position, trucks[b].Position) < trucks[a].ParkSpacingCells(config) - .02f;
                        if (bad)
                            report.AppendLine($"    (③ 실패) 점 {aim:F3} 칸 {c} · " + string.Join(" | ", trucks.Select(t =>
                                $"{t.Name} {t.Position:F3} 목표 {t.ParkTarget:F3} 표시 {(t.ShownOrderSpot?.ToString("F3") ?? "없음")} {t.Activity} 간격 {t.ParkSpacingCells(config) * cell:F0}m")));
                        worstClosest = Mathf.Max(worstClosest, trucks.Min(t => Vector2.Distance(t.Position, aim)) * cell);
                        for (int a = 0; a < trucks.Count; a++)
                            for (int b = a + 1; b < trucks.Count; b++)
                                if (Vector2.Distance(trucks[a].Position, trucks[b].Position) < trucks[a].ParkSpacingCells(config) - .02f) overlaps++;
                    }
                    ok &= Expect(report, bunch == 10 && worstClosest <= 1f && overlaps == 0,
                        $"시드 {seed} ③ 4대 한 점 {bunch}번 — 가장 가까운 차 오차 최대 {worstClosest:F2}m · 정차 간격 어긴 쌍 {overlaps}");

                    // ④ 도로 밖 50점.
                    Park();
                    int off = 0, curbOk = 0;
                    float ours = 0f, old = 0f;
                    var offRoad = new List<Vector2>();
                    foreach (Vector2Int c in roads.OrderBy(_ => rng.Next()))
                    {
                        Vector2 q = c + Vector2.one * .5f + new Vector2((float)rng.NextDouble() * 4f - 2f, (float)rng.NextDouble() * 4f - 2f);
                        var at = Vector2Int.FloorToInt(q);
                        if (!s.Grid.InBounds(at.x, at.y) || s.Grid.VehicleCanStandAt(at.x, at.y) || s.Grid.Buildings.AtCell(at.x, at.y) != null) continue;
                        offRoad.Add(q);
                        if (offRoad.Count == 50) break;
                    }
                    foreach (Vector2 aim in offRoad)
                    {
                        PlaceTruck(s, trucks[0], roads[rng.Next(roads.Count)] + Vector2.one * .5f, dt);
                        s.Units.SelectOnly(trucks[0]);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(aim), true, out _, aim);
                        if (trucks[0].ShownOrderSpot is not { } spot) continue;
                        off++;
                        float d = Vector2.Distance(spot, aim);
                        // 연석 선 위(길 옆으로 inset만큼 더 가면 도로 밖)이고 다른 차 자리가 아닌 가장 가까운 옛 후보점.
                        bool OnCurbLine(Vector2 p)
                        {
                            Vector2 axis = ParkSpotPlanner.RoadAxis(s.Grid, Vector2Int.FloorToInt(p)), side = new(-axis.y, axis.x);
                            foreach (float sign in new[] { 1f, -1f })
                            {
                                var beyond = Vector2Int.FloorToInt(p + side * (sign * (config.CityCurbInsetCells + .01f)));
                                if (!s.Grid.VehicleCanStandAt(beyond.x, beyond.y)) return true;
                            }
                            return false;
                        }
                        var busy = trucks.Skip(1).Select(t => t.ParkTarget).ToList();
                        float best = ParkSpotPlanner.Candidates(s.Grid, config, null, aim, 0f, float.PositiveInfinity)
                            .Where(k => OnCurbLine(k.Point) && ParkSpotPlanner.IsFree(k.Point, busy, trucks[0].ParkSpacingCells(config)))
                            .Select(k => k.Distance).DefaultIfEmpty(float.PositiveInfinity).Min();
                        var spotCell = Vector2Int.FloorToInt(spot);
                        if (s.Grid.VehicleCanStandAt(spotCell.x, spotCell.y) && ParkSpotPlanner.CurbSide(s.Grid, spotCell, spot) && d <= best + 1e-3f &&
                            (trucks[0].OrderClicked == aim || (trucks[0].OrderClicked == null && d * cell <= 2f))) curbOk++;   // 2m 안이면 선을 안 긋는다
                        else
                            report.AppendLine($"    (④ 실패) 점 {aim:F3} 설 자리 {spot:F3} 거리 {d * cell:F2}m 후보 최소 {best * cell:F2}m · 도로 {s.Grid.VehicleCanStandAt(spotCell.x, spotCell.y)} · " +
                                              $"길가 {ParkSpotPlanner.CurbSide(s.Grid, spotCell, spot)} · 찍은 점 기록 {(trucks[0].OrderClicked?.ToString("F3") ?? "없음")}");
                        ours += d * cell;
                        old += best * cell;
                    }
                    ok &= Expect(report, off == 50 && curbOk == off,
                        $"시드 {seed} ④ 도로 밖 {off}점 — 길가의 가장 가까운 자리 {curbOk} · 찍은 점까지 평균 {(off > 0 ? ours / off : 0f):F1}m(옛 후보점 {(off > 0 ? old / off : 0f):F1}m)");

                    // ⑤ 가장 기운 도로 20점.
                    float Slope(Vector2Int c)
                    {
                        float h = s.Grid.GetCell(c.x, c.y).elevation, most = 0f;
                        foreach (var n in new[] { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down })
                            if (s.Grid.InBounds(c.x + n.x, c.y + n.y)) most = Mathf.Max(most, Mathf.Abs(s.Grid.GetCell(c.x + n.x, c.y + n.y).elevation - h));
                        return most;
                    }
                    var steep = roads.OrderByDescending(Slope).Take(20).ToList();
                    var slopeErrors = steep.Select(c => Drive(trucks[0], RandomIn(c), out _)).ToList();
                    ok &= Expect(report, slopeErrors.Max() <= 1f,
                        $"시드 {seed} ⑤ 가장 기운 도로 {steep.Count}점(이웃 칸 높이 차 최대 {Slope(steep[0]):F2}m) 도착 오차 최대 {slopeErrors.Max():F2}m");
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
