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
    /// 클릭으로 대주기 · 분사 고르기(2026-12-23 · 사람 결정 · 브랜치 claude/supply-click). 3시드.
    ///   ① 4대가 사다리차를 누름 → 3대 대주고 1대 분사. ② 불난 건물을 누름 → 분사(자동으로 대주기로 안 바뀜).
    ///   ③ 쏘지 않는 사다리차를 누름 → 30m 안에서 기다리다가 쏘기 시작하면 대줌. ④ 사다리차가 옮기면 따라감 · 기지 복귀면 풀림.
    ///   ⑤ 물이 떨어지면 채우고 그 사다리차로 돌아옴. ⑥ 다른 명령이면 풀림. ⑦ 저장 · 불러오기.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Supply Click")]
        public static void RunSupplyClick() => Run("대주기·분사 클릭", CheckSupplyClick);

        /// <summary>고른 차들이 사다리차를 눌렀다(게임의 화면 판정 뒤와 같은 길).</summary>
        private static string ClickLadder(GameSession s, LadderTruck ladder, params FireTruck[] trucks)
        {
            var picked = new List<FireTruck>(trucks);
            s.Units.SelectInBox(u => picked.Contains(u as FireTruck));
            return s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
        }

        /// <summary>
        /// 건물에 가장 가까운 도로 칸 — 그 땅을 찍어 보낸 차는 「사람이 시킨 분사」가 아니라 자동 태세라 대주기를 맡을 수 있다
        /// (건물을 찍으면 2026-12-23부터 직접 분사만 한다).
        /// </summary>
        private static Vector2Int RoadNear(GameSession s, Building b)
        {
            RectInt f = b.Footprint;
            Vector2Int best = f.position;
            float bestDistance = float.MaxValue;
            for (int y = f.yMin - 4; y < f.yMax + 4; y++)
                for (int x = f.xMin - 4; x < f.xMax + 4; x++)
                {
                    if (!s.Grid.VehicleCanStandAt(x, y)) continue;
                    float d = BuildingFires.DistanceTo(b, new Vector2(x + .5f, y + .5f));
                    if (d >= bestDistance) continue;
                    best = new Vector2Int(x, y);
                    bestDistance = d;
                }
            return best;
        }

        /// <summary>조건이 될 때까지 시뮬을 돌린다(최대 ticks). 매 틱 before를 부른다.</summary>
        private static bool Until(GameSession s, float dt, int ticks, System.Func<bool> done, System.Action before = null)
        {
            for (int i = 0; i < ticks; i++)
            {
                if (done()) return true;
                before?.Invoke();
                s.Advance(dt);
            }
            return done();
        }

        private static bool CheckSupplyClick(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float range = config.LadderSupplyRangeCells;
            SimConfig quiet = QuietCityConfig(config);
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ① 4대가 사다리차를 누름.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 1, stationStorage: true);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        FireTruck[] pumpers = s.Units.Trucks.Take(4).ToArray();
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed}: 사다리차를 못 폈다({ladder.StatusText})"); continue; }
                        ClickLadder(s, ladder, pumpers);
                        int designated = pumpers.Count(p => p.AssignedLadder == ladder), sprayers = pumpers.Count(p => p.OrderedSprayBuilding == tower);
                        int assigned = ladder.AssignedSuppliers;
                        System.Action hold = () =>
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            foreach (FireTruck p in pumpers) p.RefillForTest();
                            ladder.RefillForTest();
                        };
                        bool settled = Until(s, dt, 9000, () => ladder.Suppliers.Count == 3 &&
                            pumpers.Count(p => p.Activity == TruckActivity.Suppressing && p.LastSprayBuildingId == tower.Id) == 1, hold);
                        ok &= Expect(report, designated == 3 && sprayers == 1 && assigned == 3 && settled,
                            $"시드 {seed} ① 4대가 사다리차를 누름 → 대주기 지정 {designated} · 분사 지시 {sprayers} · 이어진 차 {ladder.Suppliers.Count} · " +
                            $"분사 중 {pumpers.Count(p => p.Activity == TruckActivity.Suppressing)}");
                    }

                    // ② 불난 건물을 누름 → 직접 분사만.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 3, 1, stationStorage: true);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        FireTruck[] pumpers = s.Units.Trucks.Take(3).ToArray();
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ②: 사다리차를 못 폈다"); continue; }
                        s.Units.SelectInBox(u => pumpers.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        System.Action hold = () =>
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            foreach (FireTruck p in pumpers) p.RefillForTest();
                            ladder.RefillForTest();
                        };
                        bool spraying = Until(s, dt, 9000, () => pumpers.All(p => p.Activity == TruckActivity.Suppressing), hold);
                        int supplyTicks = 0;
                        for (int i = 0; i < 300; i++) { hold(); s.Advance(dt); if (ladder.AssignedSuppliers > 0) supplyTicks++; }
                        ok &= Expect(report, spraying && supplyTicks == 0 && pumpers.All(p => p.Activity == TruckActivity.Suppressing),
                            $"시드 {seed} ② 불난 건물을 누른 3대 → 분사 {pumpers.Count(p => p.Activity == TruckActivity.Suppressing)} · 대주기로 바뀐 틱 {supplyTicks}/300");
                    }

                    // ③~⑦ 한 세션에서 이어서.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 2, 1, stationStorage: true);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        FireTruck[] pumpers = s.Units.Trucks.Take(2).ToArray();

                        // ③ 불이 없는 건물 앞으로 사다리차를 보내 두고 누른다.
                        s.Units.SelectOnly(ladder);
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        Until(s, dt, 9000, () => ladder.ModeName == "Auto" && ladder.Velocity.sqrMagnitude < 1e-8f && !ladder.IsStored);
                        ClickLadder(s, ladder, pumpers);
                        bool arrived = Until(s, dt, 9000, () => pumpers.All(p => !p.IsStored && p.Velocity.sqrMagnitude < 1e-8f &&
                                                                               Vector2.Distance(p.Position, ladder.Position) <= range));
                        float farthest = pumpers.Max(p => Vector2.Distance(p.Position, ladder.Position)) * 20f;
                        bool waiting = pumpers.All(p => p.AssignedLadder == ladder && !p.IsSupplyingWater);
                        s.Buildings.IgniteForTest(tower, 7);
                        bool supplied = Until(s, dt, 9000, () => ladder.Suppliers.Count == 2, () =>
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            foreach (FireTruck p in pumpers) p.RefillForTest();
                            ladder.RefillForTest();
                        });
                        ok &= Expect(report, arrived && waiting && supplied,
                            $"시드 {seed} ③ 쏘지 않는 사다리차를 누름 → 30m 안에서 기다림 {arrived}(가장 먼 {farthest:F0}m) · 그때 안 대줌 {waiting} · 쏘기 시작 뒤 이어진 차 {ladder.Suppliers.Count}");

                        // ⑤ 물이 떨어지면 채우고 돌아온다.
                        FireTruck drained = pumpers[0];
                        drained.SetStateForTest(0f, drained.Activity);
                        System.Action keep = () =>
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            pumpers[1].RefillForTest();
                            ladder.RefillForTest();
                        };
                        bool wentOff = Until(s, dt, 600, () => !ladder.Suppliers.Contains(drained), keep);
                        bool back = Until(s, dt, 20000, () => ladder.Suppliers.Contains(drained), keep);
                        ok &= Expect(report, wentOff && back && drained.AssignedLadder == ladder,
                            $"시드 {seed} ⑤ 대주던 차의 물 0 → 빠짐 {wentOff} · 채우고 돌아와 다시 이어짐 {back} · 지정 유지 {drained.AssignedLadder == ladder} · 소화전 {drained.HydrantTrips}회 · 기지 {drained.EmptyReturnTrips}회");

                        // ⑦ 저장 · 불러오기.
                        string json = JsonUtility.ToJson(s.Capture());
                        LoadResult read = SaveService.Parse(json);
                        using (var target = new GameSession(quiet, catalog, 1, stationStorage: true, cityFires: true))
                        {
                            target.Grid.Quiet = true;
                            target.Apply(read.Snapshot, 1);
                            int kept = target.Units.Trucks.Count(p => p.AssignedLadder != null && p.AssignedLadder == target.Units.LadderTrucks[0]);
                            ok &= Expect(report, read.Ok && read.Snapshot.version == GameSnapshot.CurrentVersion && kept == 2 && target.Units.LadderTrucks[0].AssignedSuppliers == 2,
                                $"시드 {seed} ⑦ 저장 왕복 — 형식 {read.Snapshot.version} · 지정 {kept}/2 · 사다리차 명단 {target.Units.LadderTrucks[0].AssignedSuppliers}");
                        }

                        // ④ 사다리차가 옮기면 따라간다.
                        Building next = NearBuildings(s.Buildings, s.Units.Station.Cell, seed, 8, b => Vector2.Distance(b.Center, tower.Center) > 15f)
                            .FirstOrDefault();
                        s.Buildings.SetIntensityForTest(tower, 0f);
                        s.Units.SelectOnly(ladder);
                        if (next != null) s.Units.CommandAt(s.Grid, next.Footprint.position, useRoads: true);
                        bool followed = next != null && Until(s, dt, 12000, () => ladder.ModeName == "Auto" && ladder.Velocity.sqrMagnitude < 1e-8f &&
                            Vector2.Distance(ladder.Position, tower.Center) > 5f &&
                            pumpers.All(p => p.Velocity.sqrMagnitude < 1e-8f && Vector2.Distance(p.Position, ladder.Position) <= range));
                        ok &= Expect(report, followed && pumpers.All(p => p.AssignedLadder == ladder),
                            $"시드 {seed} ④ 사다리차를 옮김 → 따라가 30m 안 {followed}({pumpers.Max(p => Vector2.Distance(p.Position, ladder.Position)) * 20f:F0}m) · 지정 유지 {pumpers.Count(p => p.AssignedLadder == ladder)}/2");

                        // ⑥ 다른 명령이면 풀린다.
                        s.Units.SelectOnly(pumpers[0]);
                        s.Units.CommandAt(s.Grid, s.Units.Station.Cell, useRoads: true);
                        s.Advance(dt);
                        bool releasedOne = pumpers[0].AssignedLadder == null && pumpers[0].SupplyLadder == null && pumpers[1].AssignedLadder == ladder;

                        // ④ 사다리차가 기지로 복귀하면 풀린다 — 게임과 같은 길: 맡은 불이 꺼지고 다음 불이 없으면 스스로 복귀.
                        int sprayed = ladder.BuildingSprayTicks;
                        if (next != null) s.Buildings.IgniteForTest(next, 7);
                        bool worked = next != null && Until(s, dt, 9000, () => ladder.BuildingSprayTicks > sprayed, () =>
                        {
                            s.Buildings.SetIntensityForTest(next, 30f);
                            ladder.RefillForTest();
                        });
                        if (next != null) s.Buildings.SetIntensityForTest(next, 0f);
                        bool releasedHome = Until(s, dt, 600, () => pumpers[1].AssignedLadder == null) && pumpers[1].SupplyLadder == null;
                        s.Advance(dt);   // 명단은 다음 틱 앞에서 정리된다
                        releasedHome &= ladder.AssignedSuppliers == 0;
                        ok &= Expect(report, releasedOne && worked && releasedHome,
                            $"시드 {seed} ⑥ 다른 명령 → 그 차만 풀림 {releasedOne} · 사다리차가 불을 끄고 기지 복귀({ladder.Activity}) → 풀림 {releasedHome}");
                    }
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }

        /// <summary>
        /// 사다리차 소방력 5 · 물 2배(2026-12-23) · 소화전 하나에 3대. ⑧ 사다리차 혼자 = 소방력 5 · 물 초당 400L(소방차의 2배) · 물 60%면 소방력 3.
        /// ⑨ 소화전 하나에 4대를 보내면 3대만 그 소화전 · 4번째는 다른 소화전 · 호스가 건물 · 차를 안 뚫음 · 지도 점이 「가득」.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Supply Power And Hydrant")]
        public static void RunSupplyPower() => Run("사다리차 물 · 소화전 3대", CheckSupplyPower);

        private static bool CheckSupplyPower(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            SimConfig quiet = QuietCityConfig(config);
            SimConfig noHydrant = Object.Instantiate(quiet);
            var so = new SerializedObject(noHydrant);
            so.FindProperty("hydrantConnectMeters").floatValue = 0f;
            so.ApplyModifiedPropertiesWithoutUndo();
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ⑧ 사다리차 혼자.
                    {
                        using GameSession s = NewLadderSession(noHydrant, catalog, seed, 1, 1, stationStorage: true);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑧ 사다리차를 못 폈다"); continue; }
                        ladder.RefillForTest();
                        float before = ladder.TotalWaterUsed;
                        for (int i = 0; i < 10; i++) { s.Buildings.SetIntensityForTest(tower, 30f); s.Advance(dt); }
                        float perSecond = (ladder.TotalWaterUsed - before) / (10f * dt);
                        float full = tower.FirePower;
                        ladder.SetStateForTest(perSecond * dt * .6f, ladder.Activity);
                        s.Buildings.SetIntensityForTest(tower, 30f);
                        s.Advance(dt);
                        float part = tower.FirePower;
                        ok &= Expect(report, Mathf.Abs(full - 5f) < .01f && Mathf.Abs(perSecond - config.SprayWaterPerCell / config.SprayDurationSeconds * config.LadderSprayMultiplier) < 1f &&
                                           Mathf.Abs(part - 3f) < .05f,
                            $"시드 {seed} ⑧ 사다리차 혼자 — 소방력 {full:0.##} · 물 {perSecond:F0}L/초 · 물 60%만 받으면 소방력 {part:0.##}");
                    }

                    // ⑨ 소화전 하나에 4대.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 4, 0, stationStorage: true);
                        FireTruck[] trucks = s.Units.Trucks.Take(4).ToArray();
                        Vector2 station = s.Units.Station.Cell;
                        WaterPoint hydrant = s.Units.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, station) is > 15f and < 45f)
                            .OrderBy(p => ((uint)(p.Cell.x * 73856093 ^ p.Cell.y * 19349663) ^ (uint)seed) % 9973).FirstOrDefault();
                        if (hydrant == null) { ok &= Expect(report, false, $"시드 {seed} ⑨ 소화전이 없다"); continue; }
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        foreach (FireTruck t in trucks) t.SetStateForTest(100f, t.Activity);
                        s.Units.CommandAt(s.Grid, hydrant.Cell, useRoads: true);
                        int sent = s.Units.HydrantUsers(hydrant);
                        System.Action keepEmpty = () => { foreach (FireTruck t in trucks) t.SetStateForTest(100f, t.Activity); };
                        bool connected = Until(s, dt, 12000, () => trucks.Count(t => t.HydrantPoint == hydrant) == 3 &&
                                                                   trucks.All(t => t.HydrantPoint != null), keepEmpty);
                        var three = trucks.Where(t => t.HydrantPoint == hydrant).ToList();
                        FireTruck fourth = trucks.FirstOrDefault(t => t.HydrantPoint != hydrant);
                        var pierced = new List<string>();
                        foreach (FireTruck q in trucks.Where(t => t.HydrantPoint != null))
                        {
                            Vector2 to = q.HydrantPoint.Center;
                            if (!s.Grid.SightClear(q.Position, to, null)) pierced.Add($"{q.Name}→건물");
                            foreach (FireTruck o in trucks)
                            {
                                if (o == q) continue;
                                for (int k = 1; k < 200; k++)
                                {
                                    Vector2 d = Vector2.Lerp(q.Position, to, k / 200f) - o.Position;
                                    if (Mathf.Abs(Vector2.Dot(d, o.Heading)) < o.BodyLengthCells(config) * .5f &&
                                        Mathf.Abs(Vector2.Dot(d, new Vector2(-o.Heading.y, o.Heading.x))) < TruckWidthCells * .5f)
                                    { pierced.Add($"{q.Name}→{o.Name}"); break; }
                                }
                            }
                        }
                        var marks = new List<Bushfire.Render.WaterSourceMark>();
                        s.Units.SelectInBox(u => trucks.Contains(u as FireTruck));
                        Bushfire.Render.WaterSourceMarks.Collect(s.Units, s.Grid, config, null, marks);
                        var mark = marks.FirstOrDefault(m => m.Cell == hydrant.Cell);
                        ok &= Expect(report, sent == 3 && connected && three.Count == 3 && fourth != null && fourth.HydrantPoint != null && pierced.Count == 0 && mark.Full && mark.Users == 3,
                            $"시드 {seed} ⑨ 소화전 ({hydrant.Cell.x},{hydrant.Cell.y})에 4대 → 그리로 보낸 {sent} · 댄 차 {three.Count} · 4번째는 다른 소화전 {fourth?.HydrantPoint != null} · " +
                            $"뚫는 호스 {pierced.Count}{(pierced.Count > 0 ? "(" + string.Join(" ", pierced.Take(4)) + ")" : "")} · 지도 점 {mark.Users}/3 가득 {mark.Full}" +
                            (connected ? "" : " · " + string.Join(" / ", trucks.Select(t => $"{t.Name} {t.ModeName} {t.StatusText} 소화전까지 {Vector2.Distance(t.Position, hydrant.Center) * 20f:F0}m"))));
                    }
                }
            }
            finally { Object.DestroyImmediate(noHydrant); Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
