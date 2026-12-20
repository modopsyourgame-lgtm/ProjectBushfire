using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 화재 후속(2026-12-14) ③ — 도시 안 바퀴 달린 지상 장비(소방차 · 불도저)는 도로 칸만 밟는다. 도시 밖 · 대원 · 항공기는 그대로.
    /// 매 틱 장비가 선 칸을 모두 본다(경로 목록만이 아니라 실제로 지나간 칸).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Roads Only")]
        public static void RunCityRoads() => Run("도시 안 도로 전용", CheckCityRoads);

        private static bool CheckCityRoads(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = QuietBuildingConfig(baseConfig);
            try { return CheckCityRoads(report, config, catalog, baseConfig); }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        /// <summary>장비가 틱마다 선 칸을 모은다. stop이 참이면 멈춘다.</summary>
        private static List<Vector2Int> Track(GameSession session, Unit unit, float gameMinutes, Func<bool> stop = null)
        {
            var cells = new List<Vector2Int>();
            SimConfig config = session.Config;
            for (int i = 0, n = TicksForMinutes(config, gameMinutes); i < n; i++)
            {
                session.Advance(config.TickInterval, publishReceipt: () => { });
                Vector2Int c = Vector2Int.FloorToInt(unit.Position);
                if (cells.Count == 0 || cells[cells.Count - 1] != c) cells.Add(c);
                if (stop != null && stop()) break;
            }
            return cells;
        }

        /// <summary>도로 밖 금지 칸을 밟았나 — 기지 연결로 · 차고 바닥은 허락한다.</summary>
        private static int BlockedVisits(GameSession session, IEnumerable<Vector2Int> cells)
        {
            var allowed = new HashSet<Vector2Int>();
            foreach (FireStation station in session.Units.Stations)
            {
                if (station == null) continue;
                foreach (Vector2Int c in station.AccessPath) allowed.Add(c);
                if (station.HasGarageFootprint) foreach (Vector2Int c in station.GarageFootprint.allPositionsWithin) allowed.Add(c);
            }
            return cells.Count(c => session.Grid.VehicleBlockedAt(c.x, c.y) && !allowed.Contains(c));
        }

        /// <summary>밟은 금지 칸 목록(실패 때 원인을 보려고) — 없으면 빈 글자.</summary>
        private static string BlockedWhere(GameSession session, IEnumerable<Vector2Int> cells)
        {
            var hit = cells.Where(c => session.Grid.VehicleBlockedAt(c.x, c.y)).Distinct().Take(6).ToList();
            return hit.Count == 0 ? "" : " — " + string.Join(" ", hit.Select(c => $"{c}{(session.Grid.Buildings?.AtCell(c.x, c.y) != null ? "건물" : session.Grid.IsWater(c.x, c.y) ? "물" : "")}"));
        }

        private static bool CheckCityRoads(StringBuilder report, SimConfig config, ShopCatalog catalog, SimConfig baseConfig)
        {
            bool ok = true;

            // ── 소방차 · 건물 불(사거리 안 도로 칸) ─────────────────────────
            using (var session = new GameSession(config, catalog, 4242, cityFires: true))
            {
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                // 무작위 건물 불은 끈다 — 이 검사는 길(도로 칸만 밟나)을 본다. 켜 두면 빈 땅 이동 뒤 근처에 난 무작위 불로 소방차가 스스로 가 버린다
                // (생성기 v5에서 건물이 늘어 첫 무작위 불이 빈 땅 바로 옆 건물에 났다 · 2026-12-18).
                fires.RandomFiresEnabled = false;
                fires.ScheduleFirstFire(-1f);
                Vector2Int hq = session.Units.Station.Cell;
                Building target = FarBuilding(fires, hq, 35f, b => b.Height == BuildingHeight.Low && grid.InCityCell(b.Footprint.x, b.Footprint.y));
                fires.IgniteForTest(target);
                fires.SetIntensityForTest(target, 30f);
                FireTruck truck = session.Units.Trucks[0];
                session.Units.SelectOnly(truck);
                Vector2Int click = new(target.Footprint.xMin, target.Footprint.yMin);
                string message = session.Units.CommandAt(grid, click, useRoads: true);
                bool pathOnRoads = BlockedVisits(session, truck.Path) == 0;
                var visited = Track(session, truck, 30f, () => truck.BuildingSprayTicks > 0);
                Vector2Int stand = Vector2Int.FloorToInt(truck.Position);
                ok &= Expect(report, truck.BuildingSprayTicks > 0 && pathOnRoads && BlockedVisits(session, visited) == 0 &&
                    grid.IsRoad(stand.x, stand.y) && BuildingFires.DistanceTo(target, truck.Position) <= grid.SprayRangeCells(config) &&
                    !truck.WaterOutOfReachFromRoad,
                    $"소방차 → 건물 불: 도로 칸만 밟고({visited.Count}칸 · 금지 칸 {BlockedVisits(session, visited)}{BlockedWhere(session, visited)}) 도로 {stand}에서 뿌린다(거리 {BuildingFires.DistanceTo(target, truck.Position):F1} ≤ 사거리 {grid.SprayRangeCells(config):G}) · {message}");

                // 도시 안 빈 땅(도로 아닌 칸) — 그 점에 가장 가까운 도로 칸으로 간다.
                FireTruck second = session.Units.Trucks[Math.Min(1, session.Units.Trucks.Count - 1)];
                Vector2Int yard = Enumerable.Range(0, 400).Select(i => new Vector2Int((int)session.City.Center.x - 40 + i % 20 * 3, (int)session.City.Center.y + 20 + i / 20))
                    .First(c => grid.VehicleBlockedAt(c.x, c.y) && fires.AtCell(c.x, c.y) == null && !grid.IsWater(c.x, c.y) &&
                                session.Units.WaterPoints.All(p => Vector2.Distance(p.Center, (Vector2)c + Vector2.one * .5f) > config.WaterPointRadiusCells + 1f));
                grid.TryVehicleStandCell(new RectInt(yard.x, yard.y, 1, 1), true, 0f, second.Position, out Vector2Int expectRoad, out _);
                session.Units.SelectOnly(second);
                string yardMessage = session.Units.CommandAt(grid, yard, useRoads: false);   // 더블 우클릭(직선)도 도시 안은 도로로
                report.AppendLine($"    빈 땅 명령: {yardMessage} · 경로 끝 {(second.Path.Count > 0 ? second.Path[second.Path.Count - 1].ToString() : "없음")} · 출발 {Vector2Int.FloorToInt(second.Position)}");
                var yardVisits = Track(session, second, 30f, () => second.Activity == TruckActivity.Idle && second.Path.Count == 0);
                Vector2Int end = Vector2Int.FloorToInt(second.Position);
                // 빈 땅 이동의 멈춤 거리(0.6칸)만큼 못 미쳐 설 수 있다 — 어느 쪽에서 오느냐에 따라 이웃 칸 가장자리에 서므로 칸 같음이 아니라 가장 가까운 도로 칸 가운데에서 0.75칸 안으로 본다(생성기 v3 · 2026-12-17).
                ok &= Expect(report, BlockedVisits(session, yardVisits) == 0 && Vector2.Distance(second.Position, (Vector2)expectRoad + Vector2.one * .5f) <= .75f && grid.IsRoad(end.x, end.y),
                    $"도시 안 빈 땅 {yard} 우클릭(직선 명령) → 가장 가까운 도로 칸 {expectRoad}에 섰다({end} · 가운데에서 {Vector2.Distance(second.Position, (Vector2)expectRoad + Vector2.one * .5f):F2}칸 · 금지 칸 {BlockedVisits(session, yardVisits)} · 지난 칸 {yardVisits.Count} · {second.Activity} · {second.StatusText} · 멈춘 이유 {second.IdleReason})");

                // 소화전 급수 — 도로 칸에서 한다.
                second.DrainForTest();
                WaterPoint hydrant = session.Units.WaterPoints.Where(p => p.IsHydrant)
                    .OrderBy(p => Vector2.Distance(p.Center, second.Position)).Skip(3).First();
                session.Units.CommandAt(grid, hydrant.Cell, useRoads: true);
                var refillVisits = Track(session, second, 20f, () => second.Water >= second.WaterCapacity * .5f);
                Vector2Int at = Vector2Int.FloorToInt(second.Position);
                ok &= Expect(report, second.Water > 0f && BlockedVisits(session, refillVisits) == 0 && grid.IsRoad(at.x, at.y),
                    $"소화전 {hydrant.Cell} 급수: 도로 칸 {at}에서 물 {second.Water:F0}L · 금지 칸 {BlockedVisits(session, refillVisits)}");

                // 도시 밖은 그대로 — 도로 아닌 숲 칸에 그대로 선다.
                FireTruck third = session.Units.Trucks[Math.Min(2, session.Units.Trucks.Count - 1)];
                Vector2Int forest = Enumerable.Range(0, 2000).Select(i => new Vector2Int(10 + i % 40, 10 + i / 40))
                    .First(c => !grid.InCityCell(c.x, c.y) && !grid.IsRoad(c.x, c.y) && !grid.IsWater(c.x, c.y) &&
                                grid.GetCell(c.x, c.y).state == CellState.Unburnt && session.City.DistanceFromCenter(c.x, c.y) > session.City.Radius + 8f);
                session.Units.SelectOnly(third);
                session.Units.CommandAt(grid, forest, useRoads: true);
                Track(session, third, 60f, () => Vector2.Distance(third.Position, (Vector2)forest + Vector2.one * .5f) <= .7f);
                ok &= Expect(report, Vector2.Distance(third.Position, (Vector2)forest + Vector2.one * .5f) <= .7f,
                    $"도시 밖 숲 칸 {forest}(도로 아님)에는 그대로 선다({Vector2.Distance(third.Position, (Vector2)forest + Vector2.one * .5f):F2}칸)");

                // 대원 · 항공기는 바뀌지 않는다 — 도시 안 도로 밖 칸을 지나간다.
                CrewSquad crew = session.Units.Crews.FirstOrDefault();
                if (crew != null)
                {
                    session.Units.SelectOnly(crew);
                    session.Units.CommandAt(grid, yard, useRoads: true);
                    var crewVisits = Track(session, crew, 40f, () => Vector2.Distance(crew.Position, (Vector2)yard + Vector2.one * .5f) <= .7f);
                    ok &= Expect(report, Vector2.Distance(crew.Position, (Vector2)yard + Vector2.one * .5f) <= .7f && BlockedVisits(session, crewVisits) > 0,
                        $"대원은 그대로 — 도로 밖 {yard}까지 걸어간다(도로 밖 칸 {BlockedVisits(session, crewVisits)}칸 지남)");
                }
                else ok &= Expect(report, false, "대원 분대가 없다");
            }

            // ── 도로에서 물이 안 닿는 건물(사거리를 1칸으로 줄인 사본) ─────────────
            // 도시 생성기 v2는 모든 건물이 도로에 맞닿아 이런 건물이 없다(검사 ② · 2026-12-14). 메시지 경로는 옛 도시(v1 · 옛 저장)에서 본다.
            SimConfig shortRange = UnityEngine.Object.Instantiate(config);
            GameSession.CityGeneratorForNewGames = 1;
            try
            {
                var tweak = new SerializedObject(shortRange);
                tweak.FindProperty("sprayRangeCells").floatValue = 1f;
                tweak.ApplyModifiedPropertiesWithoutUndo();
                using var session = new GameSession(shortRange, catalog, 4242, cityFires: true);
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                Vector2Int hq = session.Units.Station.Cell;
                Building inner = FarBuilding(fires, hq, 25f, b => b.Height == BuildingHeight.Low &&
                    session.City.DistanceFromCenter(b.Footprint.x, b.Footprint.y) < session.City.Radius - 15f &&
                    !(grid.TryVehicleStandCell(b.Footprint, false, 1f, b.Center, out _, out bool reach) && reach));
                fires.IgniteForTest(inner);
                fires.SetIntensityForTest(inner, 20f);
                FireTruck truck = session.Units.Trucks[0];
                session.Units.SelectOnly(truck);
                string message = session.Units.CommandAt(grid, new Vector2Int(inner.Footprint.xMin, inner.Footprint.yMin), useRoads: true);
                var visits = Track(session, truck, 30f, () => truck.WaterOutOfReachFromRoad);
                Vector2Int stop = Vector2Int.FloorToInt(truck.Position);
                report.AppendLine($"    물이 안 닿는 건물 {inner.Footprint} · 금지 칸 {BlockedVisits(session, visits)}");
                ok &= Expect(report, truck.WaterOutOfReachFromRoad && truck.BuildingSprayTicks == 0 && grid.IsRoad(stop.x, stop.y) &&
                    BlockedVisits(session, visits) == 0 && message != null && message.Contains("도로에서 물이 닿지 않아요"),
                    $"사거리 안에 도로가 없는 건물: 가장 가까운 도로 칸 {stop}에서 멈추고 「도로에서 물이 닿지 않아요」 · 뿌림 {truck.BuildingSprayTicks}틱 · {message}");
            }
            finally
            {
                GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator;
                UnityEngine.Object.DestroyImmediate(shortRange);
            }

            // ── 차고 · 불도저 · 항공기 ────────────────────────────────
            using (var session = new GameSession(config, catalog, 671, stationStorage: true, cityFires: true))
            {
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                session.Profile.Earn(5_000_000f);
                session.Mission.Season.ImportState(Season.Fire, 4, 0f);
                session.SyncShopYear();
                int garages = session.GarageSites.Count(site => session.TryBuyGarage(site.Cell, out _, allowDuringSeason: true));
                session.Profile.TryBuy(UpgradeKind.ExtraDozer, out _);
                session.Profile.TryBuy(UpgradeKind.LightHeli, out _);
                session.RebuildForNewFire();
                Vector2 center = session.City.Center;
                var far = new Vector2Int((int)center.x + 30, (int)center.y - 30);

                int trucks = 0, blocked = 0, arrived = 0;
                foreach (FireTruck truck in session.Units.Trucks.ToArray())
                {
                    session.Units.SelectOnly(truck);
                    session.Units.CommandAt(grid, far, useRoads: true);
                    var visits = Track(session, truck, 25f, () => truck.Activity == TruckActivity.Idle && truck.Path.Count == 0 && !truck.IsStored);
                    trucks++;
                    blocked += BlockedVisits(session, visits);
                    if (Vector2.Distance(truck.Position, far) < 12f) arrived++;
                }
                ok &= Expect(report, garages > 0 && trucks > 0 && blocked == 0 && arrived == trucks,
                    $"차고 {garages}곳 · 소방차 {trucks}대가 차고 출입구 · 연결로에서 도시 도로로 나와 {far} 근처 도로에 닿는다(도착 {arrived} · 금지 칸 {blocked})");

                Bulldozer dozer = session.Units.Dozers.FirstOrDefault();
                if (dozer != null)
                {
                    Vector2Int yard = Enumerable.Range(0, 400).Select(i => new Vector2Int((int)center.x + 20 + i % 20, (int)center.y + 20 + i / 20))
                        .First(c => grid.VehicleBlockedAt(c.x, c.y) && !grid.IsWater(c.x, c.y));
                    session.Units.SelectOnly(dozer);
                    session.Units.CommandAt(grid, yard, useRoads: true);
                    var visits = Track(session, dozer, 120f, () => !dozer.HasOrderTarget);
                    Vector2Int end = Vector2Int.FloorToInt(dozer.Position);
                    int dozerBlocked = BlockedVisits(session, visits.Skip(1));   // 출발 칸(기지 옆 마당일 수 있다)은 뺀다
                    ok &= Expect(report, !dozer.HasOrderTarget && grid.IsRoad(end.x, end.y) && dozerBlocked == 0,
                        $"불도저 → 도시 안 {yard}(도로 아님): 도로 칸 {end}에서 멈춘다 · 금지 칸 {dozerBlocked}" +
                        (dozerBlocked > 0 ? $" — 밟은 칸 {string.Join(" ", visits.Take(12))} · 출발 {visits.First()} · 본부 {session.Units.Station.Cell}" : ""));
                }
                else ok &= Expect(report, false, "불도저를 못 샀다");

                Aircraft heli = session.Units.Aircraft.FirstOrDefault(a => a.ScoopsWater);
                if (heli != null)
                {
                    Building b = FarBuilding(session.Buildings, session.Units.Station.Cell, 30f, x => grid.InCityCell(x.Footprint.x, x.Footprint.y));
                    session.Buildings.IgniteForTest(b);
                    session.Units.SelectOnly(heli);
                    session.Units.CommandAt(grid, new Vector2Int(b.Footprint.xMin, b.Footprint.yMin), useRoads: true);
                    var visits = Track(session, heli, 20f);
                    ok &= Expect(report, BlockedVisits(session, visits) > 0,
                        $"헬기는 그대로 — 도시 위를 곧게 난다(도로 밖 칸 {BlockedVisits(session, visits)}칸 위를 지남)");
                }
                else ok &= Expect(report, false, "헬기를 못 샀다");
            }

            // ── 길찾기 비용(도시 규칙 켬 · 끔 — 같은 도로 칸 쌍 200개) ─────────
            using (var session = new GameSession(baseConfig, catalog, 12345, cityFires: true))
            {
                FireGrid grid = session.Grid;
                var rng = new System.Random(7);
                var roads = new List<Vector2Int>();
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        if (grid.InCityCell(x, y) && grid.IsRoad(x, y)) roads.Add(new Vector2Int(x, y));
                var pairs = Enumerable.Range(0, 200).Select(_ => (roads[rng.Next(roads.Count)], roads[rng.Next(roads.Count)])).ToArray();
                var finder = new RoadPathfinder(grid);
                (double mean, double max, int blockedCells) Time()
                {
                    var watch = new Stopwatch();
                    double total = 0, worst = 0;
                    int bad = 0;
                    foreach (var (a, b) in pairs)
                    {
                        watch.Restart();
                        List<Vector2Int> path = finder.FindPath(grid, baseConfig, a, b);
                        double ms = watch.Elapsed.TotalMilliseconds;
                        total += ms;
                        worst = Math.Max(worst, ms);
                        bad += path.Count(c => grid.VehicleBlockedAt(c.x, c.y));
                    }
                    return (total / pairs.Length, worst, bad);
                }
                finder.FindPath(grid, baseConfig, pairs[0].Item1, pairs[0].Item2);   // 데우기
                var rules = Time();
                FieldInfo mask = typeof(FireGrid).GetField("vehicleBlocked", BindingFlags.Instance | BindingFlags.NonPublic);
                bool[] saved = (bool[])mask.GetValue(grid);
                mask.SetValue(grid, new bool[saved.Length]);   // 옛 규칙(막힌 칸 없음)
                var old = Time();
                mask.SetValue(grid, saved);
                report.AppendLine($"    길찾기 비용(도시 도로 칸 쌍 200) — 도로 규칙 평균 {rules.mean:F3}ms · 최장 {rules.max:F3}ms / 옛 규칙 평균 {old.mean:F3}ms · 최장 {old.max:F3}ms");
                ok &= Expect(report, rules.blockedCells == 0 && rules.max < 50.0,
                    $"도로 규칙 경로에 도로 밖 칸 {rules.blockedCells} · 최장 {rules.max:F2}ms < 50ms");
            }
            return ok;
        }
    }
}
