using System;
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
    /// 도시 다시 짓기 B1(2026-12-14) ⑥ 신호와 교통 · ⑩ 건물 종류와 불 규칙 · ⑪ 교통 결정성.
    /// </summary>
    public static partial class CityFireProbes
    {
        // ── ⑥ 신호 · 일반 차 · 보행자 · 출동 소방차 · 일시정지 ──────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Traffic Signals (6 11)")]
        public static void RunTrafficSignals() => Run("신호 · 교통", CheckTrafficSignals);

        /// <summary>서쪽에서 들어오는 길이 곧게 두 칸 이상인(옆 길이 없는) 신호 교차로.</summary>
        private static bool FindWestApproach(CityLayout city, FireGrid grid, out Vector2Int intersection)
        {
            foreach (Intersection i in city.Intersections)
            {
                if (!i.Signal) continue;
                Vector2Int p = i.Cell + Vector2Int.left, q = p + Vector2Int.left, r = q + Vector2Int.left;
                bool straight = new[] { p, q, r }.All(c => city.RoadClassAt(c.x, c.y) is RoadClass.Arterial or RoadClass.Collector && !grid.IsWater(c.x, c.y));
                bool noSide = new[] { p, q }.All(c => city.RoadClassAt(c.x, c.y + 1) == RoadClass.None && city.RoadClassAt(c.x, c.y - 1) == RoadClass.None);
                if (straight && noSide) { intersection = i.Cell; return true; }
            }
            intersection = default;
            return false;
        }

        /// <summary>시계 t에서 동서가 빨강으로 막 바뀐 때(빨강이 한동안 이어지는 시작).</summary>
        private static float RedStart(CityTraffic traffic, Vector2Int intersection)
        {
            for (float t = 0f; t < CityTraffic.Cycle * 2f; t += .05f)
                if (traffic.LightAt(intersection, Vector2.right, t) == SignalLight.Red &&
                    traffic.LightAt(intersection, Vector2.right, t - .05f) != SignalLight.Red) return t;
            return -1f;
        }

        private static bool CheckTrafficSignals(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = QuietBuildingConfig(baseConfig);
            try
            {
                bool ok = true;
                using var session = new GameSession(config, catalog, 12345, cityFires: true);
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                CityLayout city = grid.City;
                float cell = config.CellSizeMeters;
                if (!FindWestApproach(city, grid, out Vector2Int junction)) return Expect(report, false, "서쪽에서 곧게 들어오는 신호 교차로가 없다");
                var view = new RectInt(junction.x - 8, junction.y - 8, 17, 17);

                // ── 일반 차: 빨강이면 정지선 앞 · 오른쪽 차로 · 초록이면 지나간다 ──
                var traffic = new CityTraffic();
                traffic.Bind(grid, config, 12345);
                traffic.SpawnEnabled = false;
                float red = RedStart(traffic, junction);
                traffic.SetClockForTest(red);
                Vector2Int from = junction + Vector2Int.left * 3, to = junction + Vector2Int.left * 2;
                traffic.SpawnCar(0, from, to, false, .55f, true);
                for (int i = 0; i < 200; i++) traffic.Step(.05f, view);   // 10초 — 빨강은 18초 이어진다
                CityTraffic.Car car = traffic.Cars[0];
                float front = car.Position.x + car.HalfLength;
                float stopX = junction.x + .5f - CityStreets.StopLineCells;
                float laneY = junction.y + .5f - CityTraffic.LaneFor(city.RoadClassAt(car.From.x, car.From.y), true) / cell;
                ok &= Expect(report, car.Active && car.Speed < .01f && front <= stopX + .02f && front >= stopX - .3f,
                    $"빨강(시계 {red:F1}초부터)에 동쪽으로 오던 차가 정지선 앞에 섰다 — 차 앞 x {front:F2} · 정지선 x {stopX:F2} · 속도 {car.Speed:F3}칸/초");
                ok &= Expect(report, Mathf.Abs(car.Position.y - laneY) < .03f && car.Position.y < junction.y + .5f,
                    $"우측통행 — 동쪽으로 가는 차가 도로 가운데(y {junction.y + .5f:F2})의 오른쪽(남쪽) 차로 y {car.Position.y:F2}(기대 {laneY:F2})");
                bool passed = false;
                for (int i = 0; i < 600 && !passed; i++)
                {
                    traffic.Step(.05f, view);
                    passed = traffic.Cars[0].Active && traffic.Cars[0].Position.x > junction.x + .5f;
                }
                ok &= Expect(report, passed && traffic.LightFor(junction, Vector2.right) != SignalLight.Red,
                    $"초록이 되자 교차로를 지나갔다(시계 {traffic.Clock:F1}초 · 신호 {traffic.LightFor(junction, Vector2.right)})");

                // 앞차와 간격 — 같은 차로 뒤에 한 대 더(빨강에서).
                traffic.SetClockForTest(red);
                traffic.SpawnCar(0, from, to, false, .55f, true, .5f);
                traffic.SpawnCar(1, from + Vector2Int.left * 2, from + Vector2Int.left, false, .6f, true);
                for (int i = 0; i < 300; i++) traffic.Step(.05f, view);
                float gap = traffic.Cars[0].Position.x - traffic.Cars[0].HalfLength - (traffic.Cars[1].Position.x + traffic.Cars[1].HalfLength);
                ok &= Expect(report, traffic.Cars[1].Active && gap * cell >= CityTraffic.CarGapMeters - .3f && gap * cell < 8f,
                    $"뒤차는 앞차와 {gap * cell:F1}m 간격을 두고 섰다(기대 ≥ {CityTraffic.CarGapMeters:G}m)");

                // ── 보행자: 빨강이면 차도 앞에서 기다리고 초록이면 건넌다 ──
                var walk = new CityTraffic();
                walk.Bind(grid, config, 12345);
                walk.SpawnEnabled = false;
                walk.SetClockForTest(red);
                walk.SpawnWalker(0, junction + Vector2Int.left, junction, -1, .1f, .2f);
                float waitAt = walk.WalkerWaitProgress(walk.Walkers[0], out _);
                bool enteredOnRed = false;
                for (int i = 0; i < 200; i++)
                {
                    walk.Step(.05f, view);
                    CityTraffic.Walker w = walk.Walkers[0];
                    if (w.From == junction + Vector2Int.left && w.Progress > waitAt + .001f && walk.LightFor(junction, Vector2.right) != SignalLight.Green) enteredOnRed = true;
                }
                ok &= Expect(report, walk.Walkers[0].Waiting && !enteredOnRed,
                    $"빨강 — 보행자가 차도 앞(진행도 {walk.Walkers[0].Progress:F2} · 기다리는 자리 {waitAt:F2})에서 기다린다");
                bool crossed = false;
                for (int i = 0; i < 1200 && !crossed; i++)
                {
                    walk.Step(.05f, view);
                    CityTraffic.Walker w = walk.Walkers[0];
                    if (w.From == junction + Vector2Int.left && w.Progress > waitAt + .001f && walk.LightFor(junction, Vector2.right) != SignalLight.Green) enteredOnRed = true;
                    crossed = w.From == junction || w.Position.x > junction.x + .5f;
                }
                ok &= Expect(report, crossed && !enteredOnRed, $"초록에만 건넜다(건넘 {crossed} · 빨강에 차도로 들어감 {enteredOnRed})");

                // ── 일시정지: 시계 0이면 신호 · 차 · 보행자가 그대로 ──
                float clockBefore = traffic.Clock;
                Vector2 carBefore = traffic.Cars[1].Position;
                SignalLight lightBefore = traffic.LightFor(junction, Vector2.right);
                for (int i = 0; i < 100; i++) traffic.Step(0f, view);
                ok &= Expect(report, traffic.Clock == clockBefore && traffic.Cars[1].Position == carBefore && traffic.LightFor(junction, Vector2.right) == lightBefore,
                    "일시정지(표시 시계 0) — 신호 시계 · 차 자리 · 신호가 그대로");

                // ── 출동 소방차는 신호를 안 본다 — 빨강인 신호 교차로를 그대로 지난다 ──
                FireTruck truck = session.Units.Trucks[0];
                Vector2Int hq = session.Units.Station.Cell;
                Intersection far = city.Intersections.Where(i => i.Signal).OrderByDescending(i => Vector2Int.Distance(i.Cell, hq)).First();
                session.Units.SelectOnly(truck);
                session.Units.CommandAt(grid, far.Cell, useRoads: true);
                var clock = new CityTraffic();
                clock.Bind(grid, config, 12345);
                clock.SpawnEnabled = false;
                int stoppedAtLine = 0;
                var redRuns = new List<(Vector2Int cell, Vector2 move, float shown)>();
                Vector2Int last = Vector2Int.FloorToInt(truck.Position);
                Vector2 lastPos = truck.Position;
                float simSeconds = 0f;
                for (int i = 0, n = TicksForMinutes(config, 40f); i < n; i++)
                {
                    session.Advance(config.TickInterval, publishReceipt: () => { });
                    simSeconds += config.TickInterval;
                    float shown = simSeconds / Mathf.Max(1e-4f, config.PlaybackRate);   // 1배속 표시 시계 = 시뮬 초 ÷ 재생 속도
                    Vector2Int now = Vector2Int.FloorToInt(truck.Position);
                    Vector2 move = truck.Position - lastPos;
                    if (now != last && clock.IsSignal(now) && move.sqrMagnitude > 1e-6f) redRuns.Add((now, move, shown));
                    if (clock.IsSignal(now + Vector2Int.RoundToInt(move.normalized)) && move.sqrMagnitude < 1e-8f && truck.Path.Count > 0) stoppedAtLine++;
                    last = now;
                    lastPos = truck.Position;
                    if (Vector2Int.Distance(now, far.Cell) <= 2f) break;
                }
                // 소방차는 시뮬이고 신호는 표시라 소방차의 길은 신호 시계와 무관하다 — 교차로를 지난 시각에 빨강이 되도록 신호 시계를 맞춰(어긋남 o)
                // 같은 길이 빨강을 지난 것임을 보인다. o는 지난 교차로 중 빨강이 가장 많아지는 값(0.5초 간격).
                int crossings = redRuns.Count, onRed = 0;
                float offset = 0f;
                for (float o = 0f; o < CityTraffic.Cycle; o += .5f)
                {
                    int reds = redRuns.Count(c => clock.LightAt(c.cell, c.move, c.shown + o) == SignalLight.Red);
                    if (reds > onRed) { onRed = reds; offset = o; }
                }
                ok &= Expect(report, crossings > 0 && onRed > 0 && stoppedAtLine == 0,
                    $"출동 소방차가 신호 교차로 {crossings}곳을 지났고 신호 시계를 {offset:F1}초 밀면 그중 {onRed}곳이 빨강이다(소방차 길은 신호와 무관) — 정지선에서 멈춘 틱 {stoppedAtLine}");

                // ── ⑪ 결정성 — 같은 시드 · 같은 시계 열이면 같은 차 · 보행자 ──
                var a = new CityTraffic();
                var b = new CityTraffic();
                a.Bind(grid, config, 777);
                b.Bind(grid, config, 777);
                RectInt wide = new(junction.x - 20, junction.y - 20, 41, 41);
                for (int i = 0; i < 600; i++) { a.Step(.05f, wide); b.Step(.05f, wide); }
                bool same = a.Cars.Select(c => (c.Active, c.Position)).SequenceEqual(b.Cars.Select(c => (c.Active, c.Position))) &&
                            a.Walkers.Select(w => (w.Active, w.Position)).SequenceEqual(b.Walkers.Select(w => (w.Active, w.Position)));
                ok &= Expect(report, same && a.Cars.Count(c => c.Active) > 0 && a.Walkers.Count(w => w.Active) > 0,
                    $"같은 시드 · 같은 시계 열 → 같은 교통(차 {a.Cars.Count(c => c.Active)}대 · 보행자 {a.Walkers.Count(w => w.Active)}명)");
                // 대조 — 정지선 검사가 정말 막는지: 신호를 무시하는 차(초록 고정 시계)는 같은 자리에서 정지선을 넘는다.
                var control = new CityTraffic();
                control.Bind(grid, config, 12345);
                control.SpawnEnabled = false;
                control.IgnoreSignalsForTest = true;
                control.SetClockForTest(red);
                control.SpawnCar(0, from, to, false, .55f, true);
                for (int i = 0; i < 200; i++) control.Step(.05f, view);
                ok &= Expect(report, control.Cars[0].Position.x + control.Cars[0].HalfLength > stopX + .1f || !control.Cars[0].Active,
                    "대조 — 신호를 무시하게 하면 같은 차가 정지선을 넘는다(검사가 ✘를 낼 수 있다)");
                return ok;
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        // ── ⑩ 건물 종류가 달라도 높이 등급이 같으면 불 규칙이 같다 ──────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Building Types Same Rules (10)")]
        public static void RunBuildingTypeRules() => Run("건물 종류 · 불 규칙", CheckBuildingTypeRules);

        private static bool CheckBuildingTypeRules(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            var grid = new FireGrid(config, MapKind.City, 3);
            CityLayout city = grid.City;
            float tick = config.TickInterval;
            BuildingType[] lowTypes = { BuildingType.House, BuildingType.WoodenHouse, BuildingType.House2, BuildingType.Townhouse, BuildingType.Villa, BuildingType.ShopLow };

            // 커짐 · 무너짐 — 세기 0에서 무너질 때까지 틱 수(난수 없음).
            var collapseTicks = new Dictionary<BuildingType, int>();
            foreach (BuildingType type in lowTypes)
            {
                int index = Enumerable.Range(0, city.Buildings.Count).First(i => city.Buildings[i].Type == type);
                var fires = BuildingFires.Create(grid, config, Vector2Int.zero, 1);
                Building b = fires.All[index];
                fires.IgniteForTest(b);
                int ticks = 0;
                while (b.State == BuildingState.Burning && ticks < 200000) { fires.Tick(tick, 1, Vector2.zero); ticks++; }
                collapseTicks[type] = ticks;
            }
            ok &= Expect(report, collapseTicks.Values.Distinct().Count() == 1,
                "낮은 건물 여섯 종류(단독 · 목조 · 2층 · 연립 · 빌라 · 저층 상가) — 불이 붙어 무너질 때까지 틱 수가 같다: " +
                string.Join(" · ", collapseTicks.Select(p => $"{BuildingTypes.Name(p.Key)} {p.Value}")));

            // 번짐 — 세기 100 건물의 이웃 하나가 1게임분 안에 붙는 비율(바람 없음). 종류마다 같은 기대값 근처.
            float minutes = 1f;
            double expected = 1.0 - Math.Exp(-config.BuildingSpreadChancePerGameMinute * minutes);
            int steps = TicksForMinutes(config, minutes);
            var line = new List<string>();
            bool spreadOk = true;
            foreach (BuildingType type in lowTypes)
            {
                int trials = 0, ignited = 0;
                var ids = Enumerable.Range(0, city.Buildings.Count).Where(i => city.Buildings[i].Type == type).Take(60).ToList();
                for (int seed = 1; seed <= 6; seed++)
                    foreach (int id in ids)
                    {
                        var fires = BuildingFires.Create(grid, config, Vector2Int.zero, seed * 1000 + id);
                        Building b = fires.All[id];
                        fires.IgniteForTest(b);
                        fires.SetIntensityForTest(b, 100f);
                        int neighbours = b.Neighbours.Length;
                        for (int k = 0; k < steps; k++) fires.Tick(tick, 1, Vector2.zero);
                        trials += neighbours;
                        ignited += b.Neighbours.Count(n => fires.All[n].IsBurning || fires.All[n].State == BuildingState.Collapsed);
                    }
                double rate = trials > 0 ? ignited / (double)trials : 0;
                double se = Math.Sqrt(expected * (1 - expected) / Math.Max(1, trials));
                // 1분 동안 세기가 100에 머문 건물이라 기대값보다 조금 낮을 수 있다(번져 붙은 이웃이 그 틱 뒤로 셈) — 4 표준오차 안.
                bool fine = trials > 50 && Math.Abs(rate - expected) <= 4 * se + .02;
                spreadOk &= fine;
                line.Add($"{BuildingTypes.Name(type)} {rate:P1}(이웃 {trials})");
            }
            ok &= Expect(report, spreadOk, $"번짐 — 세기 100 건물의 이웃이 1게임분에 붙는 비율이 종류와 무관하게 기대값 {expected:P1} 근처: " + string.Join(" · ", line));
            ok &= Expect(report, typeof(Building).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .All(f => f.FieldType != typeof(BuildingType)) &&
                typeof(Building).GetProperties().All(p => p.PropertyType != typeof(BuildingType)),
                "구조 — 건물 불(Building)은 건물 종류를 갖고 있지 않다(바닥 크기 · 높이 등급만 받는다)");
            return ok;
        }
    }
}
