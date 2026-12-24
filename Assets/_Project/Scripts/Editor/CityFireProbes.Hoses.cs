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
    /// 호스 직접 연결(2026-12-23 · claude/railway). 3시드.
    ///   ① 명령 없이는 소방차 · 사다리차에 호스 0개 ② 소화전 연결 · 끊기 ③ 「급수」 연결 · 끊기(사다리차 · 소방차 · 급수차)
    ///   ④ 범위 밖 · 막힘 · 꽉 참 거절 ⑤ 급수차 자동 연결 · 직접 끊으면 다시 안 붙고, 움직이면 다시 붙음 ⑥ 채우고 돌아와 다시 이어짐 ⑦ 저장 왕복.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Manual Hoses")]
        public static void RunManualHoses() => Run("호스 직접 연결", CheckManualHoses);

        /// <summary>차 한 대를 그 자리에 세운다(한 틱 돌려 속도 0).</summary>
        private static void PlaceTruck(GameSession s, FireTruck truck, Vector2 at, float dt)
        {
            truck.TeleportForTest(at);
            truck.SetAnchorForTest(Vector2.zero);   // 담당 구역 밖 — 놓은 자리에서 스스로 불을 찾아 움직이지 않게
            s.Advance(dt);
        }

        private static List<Vector2> RoadSpots(GameSession s, Vector2 center, float min, float max, bool clear)
        {
            var list = new List<Vector2>();
            int r = Mathf.CeilToInt(max) + 1;
            foreach (Vector2 offset in new[] { Vector2.zero, new Vector2(.3f, 0f), new Vector2(-.3f, 0f), new Vector2(0f, .3f), new Vector2(0f, -.3f) })
                for (int y = (int)center.y - r; y <= (int)center.y + r; y++)
                    for (int x = (int)center.x - r; x <= (int)center.x + r; x++)
                    {
                        if (!s.Grid.VehicleCanStandAt(x, y)) continue;
                        var p = new Vector2(x + .5f, y + .5f) + offset;
                        float d = Vector2.Distance(p, center);
                        if (d < min || d > max || s.Grid.SightClear(p, center, null) != clear) continue;
                        list.Add(p);
                    }
            return list.OrderBy(p => Vector2.Distance(p, center)).ToList();
        }

        /// <summary>서로 11m 넘게 떨어진 자리만(가까운 순서).</summary>
        private static List<Vector2> SpreadSpotsFor(List<Vector2> spots, int count)
        {
            var picked = new List<Vector2>();
            foreach (Vector2 p in spots)
                if (picked.All(q => Vector2.Distance(p, q) >= .55f)) { picked.Add(p); if (picked.Count == count) break; }
            return picked;
        }

        private static bool CheckManualHoses(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            SimConfig quiet = QuietCityConfig(config);
            float hose = config.HydrantConnectCells;
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ① 명령 없이는 0개 — 고층 불에 사다리차 + 소방차 3, 2분.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 3, 1, stationStorage: true);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        s.Buildings.IgniteForTest(tower, 7);
                        bool deployed = DeployLadderOn(s, ladder, tower, dt);
                        s.Units.SelectInBox(u => u is FireTruck t && t is not LadderTruck);
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        int hoses = 0;
                        for (int i = 0; i < 1200; i++)
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            s.Advance(dt);
                            foreach (FireTruck q in s.Units.HoseTrucks)
                                if (q.HydrantPoint != null || q.SupplyLadder != null || q.TenderSource != null || q.ServedTrucks.Count > 0) hoses++;
                        }
                        ok &= Expect(report, deployed && hoses == 0 && s.Units.Trucks.Any(t => t.BuildingSprayTicks > 0),
                            $"시드 {seed} ① 명령 없이 2분 — 호스가 이어진 차·틱 {hoses} · 직접 분사 {s.Units.Trucks.Sum(t => t.BuildingSprayTicks)}틱");
                    }

                    // ② 소화전 · ④ 거절.
                    {
                        using GameSession s = NewLadderSession(quiet, catalog, seed, 5, 0, stationStorage: true);
                        var trucks = s.Units.Trucks.ToList();
                        Vector2 hq = s.Units.Station.Cell;
                        WaterPoint point = null;
                        List<Vector2> near = null, hidden = null, far = null;
                        foreach (WaterPoint p in s.Units.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, hq) is > 8f and < 60f)
                                     .OrderBy(p => ((uint)(p.Cell.x * 997 + p.Cell.y) * 2654435761u ^ (uint)seed) % 9973))
                        {
                            near = SpreadSpotsFor(RoadSpots(s, p.Center, 0f, hose * .95f, true), 4);
                            hidden = RoadSpots(s, p.Center, 0f, hose * .95f, false);
                            if (near.Count < 4 || hidden.Count < 1) continue;
                            point = p;
                            break;
                        }
                        if (point == null) { ok &= Expect(report, false, $"시드 {seed} ②④ 조건에 맞는 소화전 없음"); continue; }
                        far = RoadSpots(s, point.Center, hose + .5f, hose + 3f, true);
                        for (int i = 0; i < 4; i++) PlaceTruck(s, trucks[i], near[i], dt);
                        trucks[0].SetStateForTest(1000f, trucks[0].Activity);
                        // 차를 안 고르고 누르면 아무 일도 없다 · 고르고 누르면 연결 · 다시 누르면 끊기.
                        s.Units.SelectOnly(null);
                        bool ignored = !s.Units.ClickHydrant(s.Grid, point, null, out _, out _) && s.Units.HoseTrucks.All(q => q.ManualHydrant == null);
                        s.Units.SelectOnly(trucks[0]);
                        bool on = s.Units.ClickHydrant(s.Grid, point, null, out _, out _) && trucks[0].ManualHydrant == point;
                        for (int i = 0; i < 20; i++) s.Advance(dt);
                        float after = trucks[0].Water;
                        bool off = s.Units.ClickHydrant(s.Grid, point, null, out _, out _) && trucks[0].ManualHydrant == null;
                        s.Advance(dt);
                        ok &= Expect(report, ignored && on && after > 1000f && off && trucks[0].HydrantPoint == null && trucks[0].ManualHydrant == null,
                            $"시드 {seed} ② 차 안 고르고 소화전 클릭 = 변화 없음 {ignored} · 고르고 클릭 연결 {on}(물 1000→{after:F0}L) · 다시 눌러 끊기 {off}");
                        for (int i = 0; i < 3; i++) s.Units.ToggleHydrantHose(s.Grid, trucks[i], point, out _);
                        HoseReason full = s.Units.CheckHydrantHose(s.Grid, trucks[3], point);
                        PlaceTruck(s, trucks[4], hidden[0], dt);
                        HoseReason blocked = s.Units.CheckHydrantHose(s.Grid, trucks[4], point);
                        if (far.Count > 0) PlaceTruck(s, trucks[4], far[0], dt);
                        HoseReason tooFar = s.Units.CheckHydrantHose(s.Grid, trucks[4], point);
                        s.Units.SelectOnly(trucks[0]);
                        List<Vector2> away = RoadSpots(s, point.Center, 10f, 14f, true);
                        away.AddRange(RoadSpots(s, point.Center, 10f, 14f, false));
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(away[0]), useRoads: true);
                        for (int i = 0; i < 30; i++) s.Advance(dt);
                        HoseReason moving = s.Units.CheckHydrantHose(s.Grid, trucks[0], point);
                        string Why(HoseReason r) => s.Units.HoseRefusalText(r, "소화전", 2.1f, hose);
                        ok &= Expect(report, full == HoseReason.Full && blocked == HoseReason.Blocked && (far.Count == 0 || tooFar == HoseReason.TooFar) &&
                                             trucks[0].ManualHydrant == null && moving == HoseReason.Moving &&
                                             Why(full) == $"소화전에 이미 {config.HydrantTruckLimit}대 연결됨" && Why(blocked) == "건물에 막힘 · 자리를 옮기세요" &&
                                             Why(HoseReason.TooFar) == "소화전까지 42m · 30m 안에서 멈추세요" && Why(moving) == "움직이는 중 · 멈춘 뒤 연결하세요" &&
                                             s.Units.HoseRefusalText(HoseReason.Full, "사다리차", 0f, hose) == $"사다리차에 이미 {config.LadderSupplierSlots}대 연결됨",
                            $"시드 {seed} ④ 거절 — 4번째 「{Why(full)}」 · 건물 뒤 「{Why(blocked)}」 · 멀리 「{Why(HoseReason.TooFar)}」 · " +
                            $"움직이면 끊기고 「{Why(moving)}」({trucks[0].StatusText})");
                    }

                    // ③ 「급수」 — 소방차 → 사다리차 · 소방차 → 소방차 · ⑥ 채우고 돌아와 다시 · ⑦ 저장.
                    {
                        using GameSession s = NewTenderSession(quiet, catalog, seed, 3, 1, 1);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        WaterTender tender = s.Units.WaterTenders[0];
                        var pumpers = s.Units.Trucks.ToList();
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ③ 사다리차를 못 폈다"); continue; }
                        var spots = RoadSpots(s, ladder.Position, .45f, config.LadderSupplyRangeCells * .95f, true);
                        spots = SpreadSpotsFor(spots, 3);
                        if (spots.Count < 3) { ok &= Expect(report, false, $"시드 {seed} ③ 사다리차 30m 안 도로 자리 {spots.Count}곳"); continue; }
                        System.Action hold = () => { s.Buildings.SetIntensityForTest(tower, 30f); ladder.RefillForTest(); };
                        PlaceTruck(s, pumpers[0], spots[0], dt);
                        PlaceTruck(s, pumpers[1], spots[spots.Count - 1], dt);
                        bool supplyOn = s.Units.ToggleSupplyHose(s.Grid, pumpers[0], ladder, out _);
                        for (int i = 0; i < 100; i++) { hold(); pumpers[0].RefillForTest(); s.Advance(dt); }
                        bool flowing = ladder.Suppliers.Contains(pumpers[0]);
                        bool stayed = Vector2.Distance(pumpers[0].Position, spots[0]) < .05f;
                        bool supplyOff = s.Units.ToggleSupplyHose(s.Grid, pumpers[0], ladder, out _);
                        for (int i = 0; i < 10; i++) { hold(); s.Advance(dt); }
                        ok &= Expect(report, supplyOn && flowing && stayed && supplyOff && !ladder.Suppliers.Contains(pumpers[0]) && pumpers[0].AssignedLadder == null,
                            $"시드 {seed} ③ 「급수」 소방차→사다리차 연결 {supplyOn} · 물 흐름 {flowing} · 차 안 옮김 {stayed} · 끊기 {supplyOff}");

                        // 소방차 → 소방차.
                        PlaceTruck(s, pumpers[0], spots[0], dt);
                        PlaceTruck(s, pumpers[1], spots[1], dt);
                        pumpers[1].SetStateForTest(500f, pumpers[1].Activity);
                        bool pp = s.Units.ToggleSupplyHose(s.Grid, pumpers[0], pumpers[1], out _);
                        float w = pumpers[1].Water;
                        for (int i = 0; i < 30; i++) { hold(); s.Advance(dt); }
                        float got = pumpers[1].Water - w;
                        bool ppOff = s.Units.ToggleSupplyHose(s.Grid, pumpers[0], pumpers[1], out _);
                        ok &= Expect(report, pp && got > 0f && ppOff && pumpers[1].TenderSource == null,
                            $"시드 {seed} ③ 소방차→소방차 연결 {pp}(30틱에 +{got:F0}L) · 끊기 {ppOff}");

                        // ⑥ 채우고 돌아와 다시 — 연결해 두고 물 0.
                        PlaceTruck(s, pumpers[0], spots[0], dt);
                        s.Units.ToggleSupplyHose(s.Grid, pumpers[0], ladder, out _);
                        for (int i = 0; i < 30; i++) { hold(); pumpers[0].RefillForTest(); s.Advance(dt); }
                        pumpers[0].SetStateForTest(0f, pumpers[0].Activity);
                        bool left = Until(s, dt, 600, () => !ladder.Suppliers.Contains(pumpers[0]), hold);
                        bool back = Until(s, dt, 20000, () => ladder.Suppliers.Contains(pumpers[0]), hold);
                        ok &= Expect(report, left && back && pumpers[0].AssignedLadder == ladder && pumpers[0].EmptyReturnTrips > 0,
                            $"시드 {seed} ⑥ 연결한 차의 물 0 → 빠짐 {left} · 기지 다녀와 다시 이어짐 {back}(기지 {pumpers[0].EmptyReturnTrips}회)");

                        // ⑤ 급수차 자동 연결 · 직접 끊기.
                        var tenderSpots = RoadSpots(s, ladder.Position, .45f, config.LadderSupplyRangeCells * .95f, true)
                            .Where(p => pumpers.All(q => Vector2.Distance(q.Position, p) > .55f)).ToList();
                        if (tenderSpots.Count == 0) { ok &= Expect(report, false, $"시드 {seed} ⑤ 급수차 둘 자리 없음"); continue; }
                        PlaceTruck(s, tender, tenderSpots[0], dt);
                        bool auto = Until(s, dt, 600, () => tender.SupplyLadder == ladder, hold);
                        bool cut = s.Units.ToggleSupplyHose(s.Grid, tender, ladder, out _);
                        int again = 0;
                        for (int i = 0; i < 300; i++) { hold(); s.Advance(dt); if (tender.SupplyLadder == ladder) again++; }
                        List<Vector2> off5 = RoadSpots(s, ladder.Position, 6f, 9f, true);
                        off5.AddRange(RoadSpots(s, ladder.Position, 6f, 9f, false));
                        s.Units.SelectOnly(tender);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(off5[0]), useRoads: true);
                        for (int i = 0; i < 100; i++) { hold(); s.Advance(dt); }
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(tenderSpots[0]), true, out _, tenderSpots[0]);
                        bool re = Until(s, dt, 3000, () => tender.SupplyLadder == ladder, hold);
                        ok &= Expect(report, auto && cut && again == 0 && re,
                            $"시드 {seed} ⑤ 급수차 자동 연결 {auto} · 직접 끊은 뒤 다시 붙은 틱 {again}/300 · 다시 움직여 돌아오면 붙음 {re}({Vector2.Distance(tender.Position, ladder.Position) * 20f:F0}m · {tender.StatusText})");

                        // ⑦ 저장 왕복 — 소화전 직접 연결 · 대주기 · 둘째 상대 · 끊은 상대.
                        s.Units.ToggleSupplyHose(s.Grid, tender, ladder, out _);
                        WaterPoint feed = s.Units.WaterPoints.FirstOrDefault(p => p.IsHydrant && s.Units.CheckHydrantHose(s.Grid, pumpers[2], p) == HoseReason.Ok);
                        if (feed == null)
                        {
                            WaterPoint any = s.Units.WaterPoints.Where(p => p.IsHydrant && RoadSpots(s, p.Center, 0f, hose * .95f, true).Count > 0)
                                .OrderBy(p => (p.Center - ladder.Position).sqrMagnitude).First();
                            PlaceTruck(s, pumpers[2], RoadSpots(s, any.Center, 0f, hose * .95f, true)[0], dt);
                            feed = any;
                        }
                        HoseReason before = s.Units.CheckHydrantHose(s.Grid, pumpers[2], feed);
                        bool linked = s.Units.ToggleHydrantHose(s.Grid, pumpers[2], feed, out _);
                        string json = JsonUtility.ToJson(s.Capture());
                        LoadResult read = SaveService.Parse(json);
                        using var target = new GameSession(quiet, catalog, 1, stationStorage: true, cityFires: true);
                        target.Grid.Quiet = true;
                        target.Apply(read.Snapshot, 1);
                        FireTruck p2 = target.Units.Trucks[2], p0 = target.Units.Trucks[0];
                        bool hydrantKept = linked && p2.ManualHydrant != null && p2.ManualHydrant.Cell == feed.Cell;
                        bool supplyKept = p0.AssignedLadder == target.Units.LadderTrucks[0];
                        bool blockKept = target.Units.WaterTenders[0].AssignedLadder == null && read.Snapshot.hoseBlocks.Count >= 1;
                        ok &= Expect(report, read.Ok && hydrantKept && supplyKept && blockKept,
                            $"시드 {seed} ⑦ 저장 왕복 — 소화전 {hydrantKept}(이음 {linked} {before} · 기록 {read.Snapshot.hydrantHoses.Count}) · 대주기 {supplyKept} · 끊은 상대 {read.Snapshot.hoseBlocks.Count}개 {blockKept}");
                    }

                    // ⑧ 급수차 노란 원 — 안 고르고 저절로 · 4대 중 3대(물 적은 순) · 사다리차 먼저 · 직접 끊으면 원 밖에 나갔다 와야 다시.
                    {
                        using GameSession s = NewTenderSession(quiet, catalog, seed, 4, 1, 1);
                        WaterTender tender = s.Units.WaterTenders[0];
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        var pumpers = s.Units.Trucks.ToList();
                        Vector2 hq = s.Units.Station.Cell;
                        List<Vector2> spots = null;
                        foreach (WaterPoint p in s.Units.WaterPoints.Where(p => p.IsHydrant && Vector2.Distance(p.Center, hq) > 14f)
                                     .OrderBy(p => ((uint)(p.Cell.x * 991 + p.Cell.y) * 2654435761u ^ (uint)seed) % 9973))
                        {
                            List<Vector2> mid = RoadSpots(s, p.Center, 0f, 1f, true);
                            if (mid.Count == 0) continue;
                            var around = SpreadSpotsFor(RoadSpots(s, mid[0], .55f, config.TenderHoseCells * .95f, true), 5);
                            if (around.Count < 5) continue;
                            spots = new List<Vector2> { mid[0] };
                            spots.AddRange(around);
                            break;
                        }
                        if (spots == null) { ok &= Expect(report, false, $"시드 {seed} ⑧ 급수차 둘레 자리 6곳 없음"); continue; }
                        s.Units.SelectOnly(null);
                        float[] water = { 4000f, 1000f, 3000f, 2000f };
                        // 소방차 넷을 먼저 놓고 급수차를 마지막에 — 이미 잇던 차는 가득 찰 때까지 유지한다(호스가 틱마다 옮겨 다니지 않게).
                        for (int i = 0; i < 4; i++) { pumpers[i].SetStateForTest(water[i], pumpers[i].Activity); PlaceTruck(s, pumpers[i], spots[i + 1], dt); }
                        for (int i = 0; i < 4; i++) pumpers[i].SetStateForTest(water[i], pumpers[i].Activity);
                        PlaceTruck(s, tender, spots[0], dt);
                        bool ring = tender.TenderRangeShown;
                        var served = tender.ServedTrucks.ToList();
                        bool three = served.Count == 3 && served.Contains(pumpers[1]) && served.Contains(pumpers[2]) && served.Contains(pumpers[3]);
                        float before1 = pumpers[1].Water;
                        for (int i = 0; i < 20; i++) s.Advance(dt);
                        bool filling = pumpers[1].Water > before1;
                        ok &= Expect(report, ring && three && filling,
                            $"시드 {seed} ⑧ 급수차 원 · 안 고르고 저절로 — 원 {ring} · 4대 중 3대(물 적은 순) {three}({served.Count}대) · 안 쏴도 채움 {before1:F0}→{pumpers[1].Water:F0}L");

                        // 사다리차가 먼저.
                        PlaceTruck(s, ladder, spots[5], dt);
                        ladder.SetStateForTest(500f, ladder.Activity);
                        for (int i = 0; i < 4; i++) pumpers[i].SetStateForTest(water[i], pumpers[i].Activity);
                        s.Advance(dt);
                        served = tender.ServedTrucks.ToList();
                        ok &= Expect(report, served.Count == 3 && served.Contains(ladder),
                            $"시드 {seed} ⑧ 사다리차 먼저 — 받는 차 {string.Join(" · ", served.Select(q => q.Name))}");

                        // 직접 끊기 → 안 붙음 · 원 밖에 나갔다 오면 붙음.
                        ladder.RefillForTest();
                        for (int i = 0; i < 4; i++) pumpers[i].RefillForTest();
                        pumpers[1].SetStateForTest(1000f, pumpers[1].Activity);
                        s.Advance(dt);
                        bool only = tender.ServedTrucks.Count() == 1 && tender.ServedTrucks.Contains(pumpers[1]);
                        bool cut = s.Units.ToggleSupplyHose(s.Grid, tender, pumpers[1], out _);
                        int again = 0;
                        for (int i = 0; i < 50; i++) { pumpers[1].SetStateForTest(1000f, pumpers[1].Activity); s.Advance(dt); if (tender.ServedTrucks.Contains(pumpers[1])) again++; }
                        PlaceTruck(s, pumpers[1], spots[0] + new Vector2(config.TenderHoseCells + 3f, 0f), dt);
                        PlaceTruck(s, pumpers[1], spots[2], dt);
                        pumpers[1].SetStateForTest(1000f, pumpers[1].Activity);
                        s.Advance(dt);
                        bool re = tender.ServedTrucks.Contains(pumpers[1]);
                        ok &= Expect(report, only && cut && again == 0 && re,
                            $"시드 {seed} ⑧ 가득 찬 차는 놓음 {only} · 직접 끊은 차 다시 붙은 틱 {again}/50 · 원 밖에 나갔다 오면 붙음 {re}");

                        // 움직이거나 물 0이면 원이 없다.
                        tender.SetStateForTest(0f, tender.Activity);
                        bool dry = !tender.TenderRangeShown;
                        tender.RefillForTest();
                        s.Units.SelectOnly(tender);
                        List<Vector2> away = RoadSpots(s, spots[0], 10f, 14f, true);
                        away.AddRange(RoadSpots(s, spots[0], 10f, 14f, false));
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(away[0]), useRoads: true);
                        for (int i = 0; i < 15; i++) s.Advance(dt);
                        ok &= Expect(report, dry && !tender.TenderRangeShown && !tender.ServedTrucks.Any(),
                            $"시드 {seed} ⑧ 물 0이면 원 없음 {dry} · 움직이면 원 없음 {!tender.TenderRangeShown}");
                    }
                }
            }
            finally { Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
