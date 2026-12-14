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
            ok &= Expect(report, Mathf.Approximately(range, 2f) && Mathf.Approximately(grid.IndirectRangeCells(config), 3f),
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
