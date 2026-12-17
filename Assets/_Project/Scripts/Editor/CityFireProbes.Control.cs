using System;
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
    /// 도시 조작(2026-12-14) 검사 — 씬 없이 돈다.
    /// ③ 사거리 2칸 · 건물에 가로막히면 분사 0 · 숲 지도(벤치)는 옛 사거리.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Range And Sight")]
        public static void RunRangeSight() => Run("사거리 · 시야", CheckRangeSight);

        private static bool CheckRangeSight(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;

            using var forest = new GameSession(config, catalog, 2024);
            ok &= Expect(report, Mathf.Approximately(forest.Grid.SprayRangeCells(config), config.SprayRangeCells) &&
                                 Mathf.Approximately(forest.Grid.IndirectRangeCells(config), config.IndirectRangeCells),
                $"숲 지도(벤치 · 옛 저장): 사거리 {forest.Grid.SprayRangeCells(config):G}칸 · 억제 {forest.Grid.IndirectRangeCells(config):G}칸(옛 값 그대로)");

            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            BuildingFires fires = session.Buildings;
            fires.ScheduleFirstFire(-1f);
            float range = grid.SprayRangeCells(config);
            ok &= Expect(report, Mathf.Approximately(range, 1.25f) && Mathf.Approximately(grid.IndirectRangeCells(config), 3f),
                $"도시 지도(게임): 소방차 사거리 {range:G}칸({range * config.CellSizeMeters:N0}m) · 확산 억제 · 예방 살수 {grid.IndirectRangeCells(config):G}칸");

            // 시야 — 사거리 안인데 다른 건물이 가로막는 도로 칸(건물 A) · 트인 도로 칸 · 사거리 밖 트인 도로 칸(건물 B)을 찾는다.
            Building blockedTarget = null, target = null;
            Vector2Int blocked = default, clear = default, far = default;
            int roadBlockedPairs = 0;
            foreach (Building b in fires.All.Where(b => b.CanIgnite && grid.InCityCell(b.Footprint.x, b.Footprint.y)))
            {
                bool haveClear = false, haveFar = false;
                Vector2Int clearHere = default, farHere = default;
                RectInt f = b.Footprint;
                for (int y = f.yMin - 5; y < f.yMax + 5; y++)
                    for (int x = f.xMin - 5; x < f.xMax + 5; x++)
                    {
                        if (!grid.VehicleCanStandAt(x, y)) continue;
                        Vector2 c = new(x + .5f, y + .5f);
                        float d = BuildingFires.DistanceTo(b, c);
                        bool sees = grid.SightClear(c, FireGrid.NearestPointOn(f, c), b);
                        if (d <= range && !sees) roadBlockedPairs++;
                        if (d <= range && sees && !haveClear) { clearHere = new Vector2Int(x, y); haveClear = true; }
                        if (d > range + .5f && d <= range + 3f && sees && !haveFar) { farHere = new Vector2Int(x, y); haveFar = true; }
                    }
                if (target == null && haveClear && haveFar) { target = b; clear = clearHere; far = farHere; }
            }
            report.AppendLine($"  · 사거리 안 도로 칸 중 다른 건물이 가로막는 경우 {roadBlockedPairs}곳(기본 도시는 도로가 건물 둘레를 돌아 거의 없다)");
            // 가로막힘 — 기본 도시는 건물 사이가 2칸보다 넓어 사거리 2칸 안에서는 가로막는 일이 없다. 규칙 자체는 8칸 거리에서 잰다:
            // 건물 A에서 8칸 안(도로 밖도 좋다)인데 다른 건물 B가 가운데 있는 점.
            const float losRange = 8f;
            Vector2 blockedPoint = default;
            foreach (Building b in fires.All.Where(b => b.CanIgnite && grid.InCityCell(b.Footprint.x, b.Footprint.y)))
            {
                RectInt f = b.Footprint;
                for (float y = f.yMin - losRange; y <= f.yMax + losRange && blockedTarget == null; y += .5f)
                    for (float x = f.xMin - losRange; x <= f.xMax + losRange && blockedTarget == null; x += .5f)
                    {
                        var c = new Vector2(x + .25f, y + .25f);
                        if (fires.AtCell(Mathf.FloorToInt(c.x), Mathf.FloorToInt(c.y)) != null) continue;
                        if (BuildingFires.DistanceTo(b, c) > losRange) continue;
                        if (grid.SightClear(c, FireGrid.NearestPointOn(f, c), b)) continue;
                        blockedTarget = b;
                        blockedPoint = c;
                    }
                if (blockedTarget != null) break;
            }
            blocked = Vector2Int.FloorToInt(blockedPoint);
            ok &= Expect(report, target != null && blockedTarget != null, target != null && blockedTarget != null
                ? $"건물 ({target.Footprint.x},{target.Footprint.y}) 트인 도로 ({clear.x},{clear.y}) · 사거리 밖 도로 ({far.x},{far.y}) / 건물 ({blockedTarget.Footprint.x},{blockedTarget.Footprint.y}) 가로막힌 자리 ({blockedPoint.x:F2},{blockedPoint.y:F2})"
                : $"시야를 가를 건물 · 도로 칸을 못 찾았다(트임 {(target != null)} · 가로막힘 {(blockedTarget != null)})");
            if (target == null || blockedTarget == null) return ok;
            blocked = Vector2Int.FloorToInt(blockedPoint);

            FireTruck truck = session.Units.Trucks[0];
            int Spray(Building b, Vector2Int at) => SprayAtPoint(b, new Vector2(at.x + .5f, at.y + .5f));
            int SprayAtPoint(Building b, Vector2 p)
            {
                fires.IgniteForTest(b);
                fires.SetIntensityForTest(b, 60f);
                truck.TeleportForTest(p);
                truck.SetAnchorForTest(p);
                truck.RefillForTest();
                int before = truck.BuildingSprayTicks;
                truck.Tick(dt, grid, config);
                fires.SetIntensityForTest(b, 0f);
                return truck.BuildingSprayTicks - before;
            }
            int clearTicks = Spray(target, clear), farTicks = Spray(target, far);
            ok &= Expect(report, clearTicks == 1, $"트인 도로 {BuildingFires.DistanceTo(target, (Vector2)clear + Vector2.one * .5f):F2}칸 — 분사 {clearTicks}틱");
            ok &= Expect(report, farTicks == 0, $"사거리 밖 도로 {BuildingFires.DistanceTo(target, (Vector2)far + Vector2.one * .5f):F2}칸 — 분사 {farTicks}틱(0이어야 · 옛 사거리 10칸이면 뿌렸다)");
            bool losReaches = grid.ReachesBuilding(blockedPoint, blockedTarget, losRange);
            bool openReaches = grid.ReachesBuilding(blockedPoint, blockedTarget, losRange) == grid.SightClear(blockedPoint, FireGrid.NearestPointOn(blockedTarget.Footprint, blockedPoint), blockedTarget);
            bool standSees = grid.TryVehicleStandCell(blockedTarget.Footprint, false, losRange, blockedPoint, out Vector2Int losStand, out bool losIn, blockedTarget) &&
                             (!losIn || grid.ReachesBuilding((Vector2)losStand + Vector2.one * .5f, blockedTarget, losRange));
            ok &= Expect(report, !losReaches && openReaches && standSees,
                $"다른 건물이 가운데 있는 자리 ({blockedPoint.x:F2},{blockedPoint.y:F2}) {BuildingFires.DistanceTo(blockedTarget, blockedPoint):F2}칸 — 물이 안 닿는다(사거리 {losRange:G}칸으로 잼) · 설 자리 찾기는 트인 칸만 고른다(({losStand.x},{losStand.y}))");
            using (var forestCheck = new GameSession(config, catalog, 7)) ok &= Expect(report, forestCheck.Grid.SightClear(Vector2.zero, new Vector2(150f, 150f)), "숲 지도는 시야 판정 없음(늘 트임)");
            target = blockedTarget;

            // 무너진 잔해는 가로막지 않는다.
            Vector2 from = blockedPoint;
            Building wall = fires.All.FirstOrDefault(b => b != target && SightCrosses(grid, from, target, b));
            if (wall != null)
            {
                BuildingState old = wall.State;
                var setState = typeof(Building).GetProperty(nameof(Building.State)).GetSetMethod(true);
                setState.Invoke(wall, new object[] { BuildingState.Collapsed });
                bool seesOverRubble = grid.SightClear(from, FireGrid.NearestPointOn(target.Footprint, from), target);
                setState.Invoke(wall, new object[] { old });
                ok &= Expect(report, seesOverRubble || fires.All.Count(b => b != target && SightCrosses(grid, from, target, b)) > 1,
                    $"가로막던 건물이 무너지면(잔해) 시야가 트인다({(seesOverRubble ? "트임" : "다른 건물도 가로막음")})");
            }

            int buildingsReachable = 0, buildingsTotal = 0;
            foreach (Building b in fires.All.Where(b => b.CanIgnite))
            {
                buildingsTotal++;
                if (grid.TryVehicleStandCell(b.Footprint, false, range, b.Center, out _, out bool inRange, b) && inRange) buildingsReachable++;
            }
            report.AppendLine($"  · 도로에서 물이 닿는 건물(사거리 {range:G}칸 · 시야) {buildingsReachable}/{buildingsTotal}채({100f * buildingsReachable / Mathf.Max(1, buildingsTotal):F0}%) — 나머지는 가장 가까운 도로에서 「도로에서 물이 닿지 않아요」");
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Target")]
        public static void RunBuildingTarget() => Run("건물을 찍으면 그 건물로", CheckBuildingTarget);

        private static bool CheckBuildingTarget(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            BuildingFires fires = session.Buildings;
            UnitManager units = session.Units;
            fires.ScheduleFirstFire(-1f);
            float range = grid.SprayRangeCells(config);
            Vector2Int hq = units.Station.Cell;

            // 1) 한 대 — 타는 건물을 찍으면 그 건물 앞 도로(사거리 · 시야 안)로 가서 뿌린다.
            Building target = fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is > 20f and < 45f &&
                    CountStands(grid, b, range) >= 3)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.IgniteForTest(target);
            fires.SetIntensityForTest(target, 50f);
            FireTruck first = units.Trucks[0];
            units.SelectOnly(first);
            Vector2Int clicked = new(target.Footprint.xMax - 1, target.Footprint.yMax - 1);   // 건물 한구석을 찍는다(그 근처 땅이 아니다)
            string message = units.CommandAt(grid, clicked, useRoads: true, out bool dispatched);
            int sprayed = 0, ticks = 0;
            for (; ticks < 3000 && sprayed == 0; ticks++)
            {
                int before = first.BuildingSprayTicks;
                session.Advance(dt);
                sprayed = first.BuildingSprayTicks - before;
            }
            Vector2Int stand = Vector2Int.FloorToInt(first.Position);
            ok &= Expect(report, dispatched && first.FocusBuilding == target && grid.IsRoad(stand.x, stand.y) &&
                                 grid.ReachesBuilding(first.Position, target, range) && sprayed > 0,
                $"건물 구석 ({clicked.x},{clicked.y}) 우클릭 → 그 건물 앞 도로 {stand}에 서서 {ticks}틱 만에 자동 살수(거리 {BuildingFires.DistanceTo(target, first.Position):F2}칸 ≤ {range:G}) · 「{message}」");

            // 2) 여러 대 — 그 건물 둘레의 서로 다른 도로 지점에 나눠 선다(간격 ≥ 1칸 · 모두 물이 닿는다).
            Building second = fires.All.Where(b => b.CanIgnite && b != target && CountStands(grid, b, range) >= 4 &&
                    Vector2.Distance(b.Center, hq) is > 15f and < 50f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.SetIntensityForTest(target, 0f);   // 첫 건물은 끈다(담당 구역 안 다른 불로 차가 가지 않게)
            fires.IgniteForTest(second);
            fires.SetIntensityForTest(second, 40f);
            var trucks = units.Trucks.Take(3).ToList();
            units.SelectInBox(u => trucks.Contains(u as FireTruck));
            var stands = units.AssignBuildingStands(grid, second);
            units.CommandAt(grid, second.Footprint.position, useRoads: true);
            for (int i = 0; i < 3000 && (i < 20 || trucks.Any(t => t.Activity != TruckActivity.Suppressing)); i++) session.Advance(dt);
            var cells = trucks.Select(t => Vector2Int.FloorToInt(t.Position)).ToList();
            float minGap = float.MaxValue;   // 2026-12-17부터 칸이 아니라 실제 자리(연석 점) 사이 — 정차 간격(차 길이 9m + 여유 2m)
            for (int a = 0; a < trucks.Count; a++)
                for (int b = a + 1; b < trucks.Count; b++) minGap = Mathf.Min(minGap, Vector2.Distance(trucks[a].Position, trucks[b].Position));
            bool allReach = trucks.All(t => grid.ReachesBuilding(t.Position, second, range));
            ok &= Expect(report, stands.Count == 3 && stands.Values.All(v => v.inRange) &&
                                 minGap >= config.CityTruckParkSpacingCells - .02f && allReach && trucks.All(t => t.FocusBuilding == second && t.Activity == TruckActivity.Suppressing),
                $"3대 → 건물 ({second.Footprint.x},{second.Footprint.y}) 둘레 연석 {string.Join(" ", cells)} · 최소 간격 {minGap * 20f:F1}m(정차 간격 {config.CityTruckParkSpacingCells * 20f:F0}m) · 모두 물이 닿음 {allReach} · 모두 그 건물에 살수 {trucks.All(t => t.Activity == TruckActivity.Suppressing)}");

            // 3) 닿는 도로가 없는 건물 — 가장 가까운 도로에 서고 노란 알림.
            Building hidden = fires.All.FirstOrDefault(b => b.CanIgnite && CountStands(grid, b, range) == 0 && Vector2.Distance(b.Center, hq) < 60f);
            if (hidden != null)
            {
                FireTruck lone = units.Trucks[3 % units.Trucks.Count];
                units.SelectOnly(lone);
                string far = units.CommandAt(grid, hidden.Footprint.position, useRoads: true);
                ok &= Expect(report, lone.WaterOutOfReachFromRoad && far != null && far.Contains("도로에서 물이 닿지 않아요"),
                    $"닿는 도로가 없는 건물 ({hidden.Footprint.x},{hidden.Footprint.y}) → 가장 가까운 도로 · 알림 「{far}」");
            }
            else if (grid.CityGenerator >= 2)
            {
                // 도시 생성기 v2에는 그런 건물이 없다(모든 건물이 도로에 맞닿음 — 검사 ②). 알림 경로는 옛 도시(v1 · 옛 저장)에서 본다.
                GameSession.CityGeneratorForNewGames = 1;
                try
                {
                    using var old = new GameSession(config, catalog, 2024, cityFires: true);
                    old.Grid.Quiet = true;
                    old.Buildings.ScheduleFirstFire(-1f);
                    float oldRange = old.Grid.SprayRangeCells(config);
                    Building oldHidden = old.Buildings.All.FirstOrDefault(b => b.CanIgnite && CountStands(old.Grid, b, oldRange) == 0 &&
                        Vector2.Distance(b.Center, old.Units.Station.Cell) < 60f);
                    FireTruck lone = old.Units.Trucks[0];
                    old.Units.SelectOnly(lone);
                    string far = oldHidden != null ? old.Units.CommandAt(old.Grid, oldHidden.Footprint.position, useRoads: true) : null;
                    ok &= Expect(report, oldHidden != null && lone.WaterOutOfReachFromRoad && far != null && far.Contains("도로에서 물이 닿지 않아요"),
                        $"(옛 도시 v1) 닿는 도로가 없는 건물 → 가장 가까운 도로 · 알림 「{far}」 — 새 도시(v2)에는 그런 건물이 없다(검사 ②)");
                }
                finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }
            }
            else ok &= Expect(report, false, "사거리 안 도로가 없는 건물을 못 찾았다");

            // 4) 건물이 아닌 곳(도로)을 찍으면 옛 이동 그대로(건물 대상 아님).
            FireTruck mover = units.Trucks[0];
            units.SelectOnly(mover);
            Vector2Int road = Vector2Int.FloorToInt(mover.Position) + new Vector2Int(0, 0);
            units.CommandAt(grid, road, useRoads: true);
            ok &= Expect(report, mover.FocusBuilding == null, "도로를 찍으면 건물 대상이 풀린다");
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Exact Point Move")]
        public static void RunExactPoint() => Run("정확한 지점 이동", CheckExactPoint);

        private static bool CheckExactPoint(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            session.Buildings.ScheduleFirstFire(-1f);
            UnitManager units = session.Units;
            FireTruck truck = units.Trucks[0];
            units.SelectOnly(truck);

            Vector2 Arrive(Vector2 exact, out int ticks)
            {
                units.CommandAt(grid, Vector2Int.FloorToInt(exact), useRoads: true, out _, exact);
                for (ticks = 0; ticks < 3000; ticks++)
                {
                    session.Advance(dt);
                    if (ticks > 2 && truck.Activity != TruckActivity.Moving) break;
                }
                return truck.Position;
            }

            // 출발 — 도시 안 도로 칸 한가운데.
            Vector2Int start = FindRoad(grid, (Vector2)session.City.Center + new Vector2(20f, 6f));
            truck.TeleportForTest((Vector2)start + Vector2.one * .5f);
            truck.SetAnchorForTest(truck.Position);

            // 1) 몇 칸 떨어진 도로 칸의 정확한 점 — 칸 중심이 아니라 찍은 점에 선다.
            Vector2Int roadTarget = FindRoad(grid, (Vector2)start + new Vector2(0f, 7f), start);
            Vector2 exact = (Vector2)roadTarget + new Vector2(.27f, .81f);
            Vector2 at = Arrive(exact, out int t1);
            float fromCenter = Vector2.Distance(at, (Vector2)roadTarget + Vector2.one * .5f);
            ok &= Expect(report, Vector2.Distance(at, exact) < .06f && fromCenter > .2f,
                $"도로 ({exact.x:F2},{exact.y:F2}) 우클릭 → ({at.x:F3},{at.y:F3})에 섰다(찍은 점까지 {Vector2.Distance(at, exact):F3}칸 · 칸 중심에서 {fromCenter:F2}칸 · {t1}틱)");

            // 2) 아주 가까이(1칸 안) — 같은 칸 · 옆 칸.
            Vector2 nudge = at + new Vector2(.0f, -.45f);
            Vector2 n1 = Arrive(nudge, out int t2);
            ok &= Expect(report, Vector2.Distance(n1, nudge) < .06f, $"0.45칸 옆으로 → ({n1.x:F3},{n1.y:F3})(찍은 점까지 {Vector2.Distance(n1, nudge):F3}칸 · {t2}틱)");
            Vector2 nudge2 = n1 + new Vector2(0f, .8f);
            Vector2 n2 = Arrive(nudge2, out int t3);
            ok &= Expect(report, Vector2.Distance(n2, nudge2) < .06f, $"0.8칸 옆으로(칸 경계 넘음) → ({n2.x:F3},{n2.y:F3})(찍은 점까지 {Vector2.Distance(n2, nudge2):F3}칸 · {t3}틱)");

            // 3) 도시 안 도로 밖(건물이 아닌 칸) — 그 점에 가장 가까운 도로 위의 정확한 점.
            Vector2Int yard = default;
            bool foundYard = false;
            for (int r = 1; r < 20 && !foundYard; r++)
                for (int y = start.y - r; y <= start.y + r && !foundYard; y++)
                    for (int x = start.x - r; x <= start.x + r && !foundYard; x++)
                        if (grid.InCityCell(x, y) && grid.VehicleBlockedAt(x, y) && session.Buildings.AtCell(x, y) == null && !grid.IsWater(x, y))
                        { yard = new Vector2Int(x, y); foundYard = true; }
            Vector2 offRoad = (Vector2)yard + new Vector2(.5f, .5f);
            Vector2 y1 = Arrive(offRoad, out int t4);
            Vector2Int onCell = Vector2Int.FloorToInt(y1);
            // 찍은 점에서 가장 가까운 도로 칸까지의 거리(칸 사각형 기준) — 도시 v2는 뒷마당이 있어 1칸이 넘을 수 있다(2026-12-14).
            float nearestRoad = float.MaxValue;
            for (int y = yard.y - 5; y <= yard.y + 5; y++)
                for (int x = yard.x - 5; x <= yard.x + 5; x++)
                    if (grid.InBounds(x, y) && grid.IsRoad(x, y))
                        nearestRoad = Mathf.Min(nearestRoad, DistanceToRect(new RectInt(x, y, 1, 1), offRoad));
            ok &= Expect(report, foundYard && grid.IsRoad(onCell.x, onCell.y) && Vector2.Distance(y1, offRoad) <= nearestRoad + .15f,
                $"도로 밖 빈 땅 ({offRoad.x:F1},{offRoad.y:F1}) 우클릭 → 가장 가까운 도로 위 ({y1.x:F2},{y1.y:F2})(찍은 점까지 {Vector2.Distance(y1, offRoad):F2}칸 · 가장 가까운 도로까지 {nearestRoad:F2}칸 · 도로 {grid.IsRoad(onCell.x, onCell.y)})");

            // 4) 도시 밖(숲 · 들판)도 정확한 점.
            Vector2 outside = (Vector2)session.City.Center + new Vector2(session.City.Radius + 6.37f, .58f);
            Vector2 o1 = Arrive(outside, out int t5);
            ok &= Expect(report, Vector2.Distance(o1, outside) < .06f || !grid.InBounds((int)outside.x, (int)outside.y),
                $"도시 밖 ({outside.x:F2},{outside.y:F2}) → ({o1.x:F3},{o1.y:F3})(찍은 점까지 {Vector2.Distance(o1, outside):F3}칸 · {t5}틱)");
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Smooth Driving")]
        public static void RunSmoothDriving() => Run("부드러운 이동", CheckSmoothDriving);

        private static bool CheckSmoothDriving(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            session.Buildings.ScheduleFirstFire(-1f);
            UnitManager units = session.Units;
            FireTruck truck = units.Trucks[0];
            units.SelectOnly(truck);

            // 모퉁이가 있는 길 — 도시 안 도로 칸 둘(가로 · 세로로 다 떨어진).
            Vector2Int a = FindRoad(grid, (Vector2)session.City.Center + new Vector2(-14f, -10f));
            Vector2Int b = FindRoad(grid, (Vector2)session.City.Center + new Vector2(12f, 13f), a);
            truck.TeleportForTest((Vector2)a + Vector2.one * .5f);
            truck.SetAnchorForTest(truck.Position);
            Vector2 goal = (Vector2)b + new Vector2(.62f, .38f);
            units.CommandAt(grid, b, useRoads: true, out _, goal);
            var route = new List<Vector2Int>(truck.Path);
            float oldSeconds = OldRouteSeconds(grid, config, truck.Position, route, goal);

            var speeds = new List<float>();
            var samples = new List<Vector2>();
            int ticks = 0;
            float topSeen = 0f, pathLag = 0f;
            for (; ticks < 4000; ticks++)
            {
                session.Advance(dt);
                for (int k = 1; k <= 10; k++)
                    if (truck.TryInterpolateDrive(k / 10f, out Vector2 p)) samples.Add(p);
                speeds.Add(truck.DriveSpeed);
                topSeen = Mathf.Max(topSeen, truck.DriveSpeed);
                if (truck.PathIndex < truck.Path.Count)
                    pathLag = Mathf.Max(pathLag, Vector2.Distance(truck.Position, (Vector2)truck.Path[truck.PathIndex] + Vector2.one * .5f));
                if (ticks > 2 && truck.Activity != TruckActivity.Moving) break;
            }
            float newSeconds = (ticks + 1) * dt;
            float roadTop = config.TruckSpeedCellsPerSecond * config.RoadSpeedMultiplier;

            // 가속 — 첫 틱은 최고 속도의 일부만. 감속 — 마지막 몇 틱은 줄어든다. 정확히 선다.
            ok &= Expect(report, speeds.Count > 4 && speeds[0] <= roadTop * .35f && speeds[1] > speeds[0],
                $"가속 — 첫 틱 {speeds[0]:F1} · 둘째 {speeds[1]:F1} · 셋째 {speeds[2]:F1}칸/초(최고 {roadTop:F1} · 본 최고 {topSeen:F1})");
            int n = speeds.Count;
            ok &= Expect(report, n > 4 && speeds[n - 3] < topSeen && speeds[n - 2] <= speeds[n - 3] + 1e-3f,
                $"감속 — 끝 세 틱 {speeds[n - 4]:F1} → {speeds[n - 3]:F1} → {speeds[n - 2]:F1} → {speeds[n - 1]:F1}");
            ok &= Expect(report, Vector2.Distance(truck.Position, goal) < 1e-3f,
                $"찍은 점에 정확히 선다 — ({truck.Position.x:F3},{truck.Position.y:F3}) 대 ({goal.x:F3},{goal.y:F3})");

            // 모퉁이 — 틱 사이 그리기 자리를 이어 본 진행 방향이 한 번에 크게 꺾이지 않는다(옛 칸 따라가기는 90도로 꺾였다).
            float maxTurn = 0f, maxStep = 0f;
            int turns = 0;
            for (int i = 2; i < samples.Count; i++)
            {
                Vector2 d1 = samples[i - 1] - samples[i - 2], d2 = samples[i] - samples[i - 1];
                maxStep = Mathf.Max(maxStep, d2.magnitude);
                if (d1.sqrMagnitude < 1e-6f || d2.sqrMagnitude < 1e-6f) continue;
                float angle = Vector2.Angle(d1, d2);
                maxTurn = Mathf.Max(maxTurn, angle);
                if (angle > 1f) turns++;
            }
            int corners = 0;
            for (int i = 2; i < route.Count; i++)
                if (route[i] - route[i - 1] != route[i - 1] - route[i - 2]) corners++;
            ok &= Expect(report, corners > 0 && maxTurn <= 35f && samples.Count > 20,
                $"길 꺾임 {corners}곳 — 그리기 표본 {samples.Count}개 사이 진행 방향 최대 변화 {maxTurn:F1}°(≤ 35°) · 표본 간 최대 {maxStep:F2}칸");

            // 남은 경로(경로선 · 다시 찾기의 출발)가 차를 따라온다 — 다음 경로 칸이 차에서 멀리 뒤처지지 않는다.
            ok &= Expect(report, pathLag <= 4f, $"달리는 동안 다음 경로 칸까지 최대 {pathLag:F2}칸(≤ 4 · 한 틱에 2.5칸을 간다)");

            // 차선 — 도시 지도는 오른쪽, 숲 지도는 옛 왼쪽.
            Vector2Int straight = FindStraightRoad(grid, session.City.Center);
            Vector2 cityLane = Bushfire.Render.RoadLanes.Offset(grid, config, (Vector2)straight + Vector2.one * .5f, Vector2.right);
            using (var forest = new GameSession(config, catalog, 7))
            {
                Vector2Int forestRoad = FindStraightRoad(forest.Grid, new Vector2(forest.Grid.Width * .5f, forest.Grid.Height * .5f), 100);
                Vector2 forestLane = Bushfire.Render.RoadLanes.Offset(forest.Grid, config, (Vector2)forestRoad + Vector2.one * .5f, Vector2.right);
                // 도시 v2는 도로 등급의 오른쪽 바깥 차로(간선 5.25m · 보조 2m — CityStreets.RightLaneMeters), 옛 도시는 CityLaneOffsetCells.
                float laneLimit = session.City.GeneratorVersion >= 2
                    ? Bushfire.Render.CityStreets.RightLaneMeters(session.City.RoadClassAt(straight.x, straight.y)) / config.CellSizeMeters
                    : config.CityLaneOffsetCells;
                ok &= Expect(report, cityLane.y < -.01f && Mathf.Abs(cityLane.y) <= laneLimit + 1e-4f && forestLane.y > .01f,
                    $"차선 — 도시 동쪽으로 달리면 ({cityLane.x:F2},{cityLane.y:F2}) = 오른쪽 {Mathf.Abs(cityLane.y):F2}칸 · 숲 지도 ({forestLane.x:F2},{forestLane.y:F2}) = 옛 왼쪽");
            }

            // 도착 시간 — 최고 속도는 그대로, 가감속 · 모퉁이 감속만큼 늦다.
            report.AppendLine($"  · 도착 시간 — 옛 칸 따라가기 {oldSeconds:F2}시뮬초 · 새 이동 {newSeconds:F2}시뮬초({(newSeconds / Mathf.Max(.01f, oldSeconds) - 1f) * 100f:+0;-0}%) · 경로 {route.Count}칸");
            var diffs = new List<float>();
            for (int trip = 0; trip < 8; trip++)
            {
                Vector2Int from = FindRoad(grid, (Vector2)session.City.Center + new Vector2(-20f + trip * 5f, -18f + trip * 3f));
                Vector2Int to = FindRoad(grid, (Vector2)session.City.Center + new Vector2(18f - trip * 4f, 16f - trip * 5f), from);
                truck.TeleportForTest((Vector2)from + Vector2.one * .5f);
                truck.SetAnchorForTest(truck.Position);
                for (int w = 0; w < 3; w++) session.Advance(dt);
                Vector2 target = (Vector2)to + Vector2.one * .5f;
                units.CommandAt(grid, to, useRoads: true, out _, target);
                float old = OldRouteSeconds(grid, config, truck.Position, truck.Path, target);
                int t = 0;
                for (; t < 4000; t++)
                {
                    session.Advance(dt);
                    if (t > 2 && truck.Activity != TruckActivity.Moving) break;
                }
                if (old > .5f) diffs.Add((t + 1) * dt / old - 1f);
            }
            diffs.Sort();
            if (diffs.Count > 0)
                report.AppendLine($"  · 도착 시간 차 {diffs.Count}구간 — 최소 {diffs[0] * 100f:+0;-0}% · 중앙 {diffs[diffs.Count / 2] * 100f:+0;-0}% · 최대 {diffs[diffs.Count - 1] * 100f:+0;-0}%");
            return ok;
        }

        /// <summary>옛 칸 따라가기의 도착 시간 — 칸 중심을 잇는 꺾은선을 진입 칸의 도로 배율로(가감속 없음 · Probe Route Timing의 항등식).</summary>
        private static float OldRouteSeconds(FireGrid grid, SimConfig config, Vector2 start, IReadOnlyList<Vector2Int> route, Vector2 goal)
        {
            float seconds = 0f, speed = config.TruckSpeedCellsPerSecond;
            Vector2 at = start;
            Vector2Int startCell = Vector2Int.FloorToInt(start), goalCell = Vector2Int.FloorToInt(goal);
            foreach (Vector2Int c in route)
            {
                if (c == startCell && at == start) continue;
                if (c == goalCell) break;
                Vector2 next = (Vector2)c + Vector2.one * .5f;
                seconds += Vector2.Distance(at, next) / (speed * Mathf.Max(1f, grid.VehicleSpeedMultiplierAt(c.x, c.y)));
                at = next;
            }
            seconds += Vector2.Distance(at, goal) / (speed * Mathf.Max(1f, grid.VehicleSpeedMultiplierAt(goalCell.x, goalCell.y)));
            return seconds;
        }

        private static Vector2Int FindStraightRoad(FireGrid grid, Vector2 near, int radius = 40)
        {
            Vector2Int c = Vector2Int.FloorToInt(near);
            for (int r = 0; r < radius; r++)
                for (int y = c.y - r; y <= c.y + r; y++)
                    for (int x = c.x - r; x <= c.x + r; x++)
                        if (grid.IsRoad(x, y) && grid.IsRoad(x - 1, y) && grid.IsRoad(x + 1, y) && grid.IsRoad(x - 2, y) && grid.IsRoad(x + 2, y) &&
                            !grid.IsRoad(x, y + 1) && !grid.IsRoad(x, y - 1)) return new Vector2Int(x, y);
            return c;
        }

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Control Determinism")]
        public static void RunControlDeterminism() => Run("도시 조작 결정론", CheckControlDeterminism);

        private static bool CheckControlDeterminism(StringBuilder report)
        {
            var (config, catalog) = Assets();
            string Play()
            {
                using var session = new GameSession(config, catalog, 2024, cityFires: true);
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                UnitManager units = session.Units;
                float dt = config.TickInterval;
                Building target = session.Buildings.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, units.Station.Cell) is > 20f and < 40f)
                    .OrderBy(b => b.Id).First();
                session.Buildings.IgniteForTest(target);
                var trucks = units.Trucks.Take(3).ToList();
                units.SelectInBox(u => trucks.Contains(u as FireTruck));
                units.CommandAt(grid, target.Footprint.position, useRoads: true);   // 건물을 찍는다 — 나눠 서기 · 매끈한 이동 · 시야 · 사거리
                for (int i = 0; i < 600; i++) session.Advance(dt);
                units.SelectOnly(units.Trucks[0]);
                Vector2 exact = (Vector2)FindRoad(grid, units.Trucks[0].Position + new Vector2(0f, 6f)) + new Vector2(.31f, .77f);
                units.CommandAt(grid, Vector2Int.FloorToInt(exact), useRoads: true, out _, exact);
                for (int i = 0; i < 600; i++) session.Advance(dt);
                var sb = new StringBuilder();
                foreach (FireTruck t in units.Trucks) sb.Append(BitConverter.SingleToInt32Bits(t.Position.x)).Append(',').Append(BitConverter.SingleToInt32Bits(t.Position.y)).Append(';').Append(t.Water).Append('|');
                sb.Append(target.Intensity.ToString("R")).Append('|').Append(session.Buildings.All.Count(b => b.IsBurning));
                return sb.ToString();
            }
            string first = Play(), second = Play();
            return Expect(report, first == second, $"같은 입력 두 번 — 장비 자리 · 물 · 불 세기가 비트까지 같다({first.Length}자 · {(first == second ? "같음" : "다름")})");
        }

        private static Vector2Int FindRoad(FireGrid grid, Vector2 near, Vector2Int? not = null)
        {
            Vector2Int c = Vector2Int.FloorToInt(near);
            for (int r = 0; r < 30; r++)
                for (int y = c.y - r; y <= c.y + r; y++)
                    for (int x = c.x - r; x <= c.x + r; x++)
                        if (grid.IsRoad(x, y) && (not == null || Mathf.Abs(x - not.Value.x) + Mathf.Abs(y - not.Value.y) >= 4)) return new Vector2Int(x, y);
            return c;
        }

        private static int CountStands(FireGrid grid, Building b, float range)
        {
            int n = 0;
            RectInt f = b.Footprint;
            int box = Mathf.CeilToInt(range) + 1;
            for (int y = f.yMin - box; y < f.yMax + box; y++)
                for (int x = f.xMin - box; x < f.xMax + box; x++)
                    if (grid.VehicleCanStandAt(x, y) && grid.ReachesBuilding(new Vector2(x + .5f, y + .5f), b, range)) n++;
            return n;
        }

        private static bool SightCrosses(FireGrid grid, Vector2 from, Building target, Building other)
        {
            Vector2 to = FireGrid.NearestPointOn(target.Footprint, from);
            Vector2 delta = to - from;
            int steps = Mathf.CeilToInt(delta.magnitude / .2f);
            for (int i = 1; i < steps; i++)
            {
                Vector2 p = from + delta * (i / (float)steps);
                if (other.Footprint.Contains(Vector2Int.FloorToInt(p))) return true;
            }
            return false;
        }
    }
}
