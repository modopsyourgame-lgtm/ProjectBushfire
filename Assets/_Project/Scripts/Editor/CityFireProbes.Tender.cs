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
    /// 급수차(2026-12-23 · claude/supply-click). 3시드.
    ///   ⑩ 급수차로 사다리차를 누름 → 곁에 가서 대줌. ⑪ 3자리가 찬 사다리차에 급수차 → 소방차 한 대가 비키고 쏜다.
    ///   ⑫ 급수차로 쏘는 소방차를 누름 → 30m 안에서 호스 · 기지에 안 감. ⑬ 그냥 30m 안에 세운 급수차 → 자동으로 이음. ⑭ 저장 · 불러오기.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Water Tender")]
        public static void RunWaterTender() => Run("급수차", CheckWaterTender);

        private static GameSession NewTenderSession(SimConfig config, ShopCatalog catalog, int seed, int trucks, int ladders, int tenders)
        {
            GameSession s = NewLadderSession(config, catalog, seed, trucks, ladders, stationStorage: true);
            for (int guard = 0; guard < 8 && s.Profile.WaterTenderCount < tenders; guard++) s.Profile.TryBuy(UpgradeKind.WaterTender, out _);
            s.RebuildForNewFire();
            return s;
        }

        private static bool CheckWaterTender(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float dt = config.TickInterval;
            float range = config.TenderHoseCells;
            SimConfig quiet = QuietCityConfig(config);
            SimConfig noHydrant = Object.Instantiate(quiet);
            var so = new SerializedObject(noHydrant);
            so.FindProperty("hydrantConnectMeters").floatValue = 0f;
            so.ApplyModifiedPropertiesWithoutUndo();
            try
            {
                foreach (int seed in new[] { 101, 202, 303 })
                {
                    // ⑩ 급수차 → 사다리차.
                    {
                        using GameSession s = NewTenderSession(noHydrant, catalog, seed, 1, 1, 1);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        WaterTender tender = s.Units.WaterTenders[0];
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed}: 사다리차를 못 폈다"); continue; }
                        ClickLadder(s, ladder, tender);
                        System.Action hold = () => s.Buildings.SetIntensityForTest(tower, 30f);
                        float water = tender.Water;
                        bool supplied = Until(s, dt, 9000, () => ladder.Suppliers.Contains(tender), () => { hold(); ladder.RefillForTest(); });
                        for (int i = 0; i < 40; i++) { hold(); s.Advance(dt); }
                        ok &= Expect(report, supplied && tender.AssignedLadder == ladder && tender.Water < water && tender.BuildingSprayTicks == 0,
                            $"시드 {seed} ⑩ 급수차가 사다리차에 → 이어짐 {supplied} · 급수차 물 {water:F0}→{tender.Water:F0}L · 급수차 분사 {tender.BuildingSprayTicks}틱 · 상태 {tender.StatusText}");
                    }

                    // ⑪ 자리가 찬 사다리차에 급수차.
                    {
                        using GameSession s = NewTenderSession(noHydrant, catalog, seed, 3, 1, 1);
                        Building tower = NearestTower(s);
                        LadderTruck ladder = s.Units.LadderTrucks[0];
                        WaterTender tender = s.Units.WaterTenders[0];
                        FireTruck[] pumpers = s.Units.Trucks.Take(3).ToArray();
                        s.Buildings.IgniteForTest(tower, 7);
                        if (!DeployLadderOn(s, ladder, tower, dt)) { ok &= Expect(report, false, $"시드 {seed} ⑪: 사다리차를 못 폈다"); continue; }
                        ClickLadder(s, ladder, pumpers);
                        System.Action hold = () =>
                        {
                            s.Buildings.SetIntensityForTest(tower, 30f);
                            foreach (FireTruck p in pumpers) p.RefillForTest();
                            tender.RefillForTest();
                            ladder.RefillForTest();
                        };
                        Until(s, dt, 9000, () => ladder.Suppliers.Count == 3, hold);
                        ClickLadder(s, ladder, tender);
                        bool swapped = Until(s, dt, 12000, () => ladder.Suppliers.Contains(tender) && ladder.Suppliers.Count == 3 &&
                            pumpers.Count(p => p.Activity == TruckActivity.Suppressing && p.LastSprayBuildingId == tower.Id) == 1, hold);
                        ok &= Expect(report, swapped && pumpers.Count(p => p.AssignedLadder == ladder) == 2,
                            $"시드 {seed} ⑪ 3자리 찬 사다리차에 급수차 → 급수차 이어짐 {ladder.Suppliers.Contains(tender)} · 대주는 소방차 지정 {pumpers.Count(p => p.AssignedLadder == ladder)} · " +
                            $"분사 {pumpers.Count(p => p.Activity == TruckActivity.Suppressing)}");
                    }

                    // ⑫ 급수차 → 쏘는 소방차 · ⑭ 저장.
                    {
                        using GameSession s = NewTenderSession(noHydrant, catalog, seed, 2, 1, 1);
                        Building tower = NearestTower(s);
                        WaterTender tender = s.Units.WaterTenders[0];
                        FireTruck[] pumpers = s.Units.Trucks.Take(2).ToArray();
                        s.Buildings.IgniteForTest(tower, 7);
                        s.Units.SelectInBox(u => pumpers.Contains(u as FireTruck));
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        System.Action hold = () => s.Buildings.SetIntensityForTest(tower, 30f);
                        Until(s, dt, 9000, () => pumpers.All(p => p.Activity == TruckActivity.Suppressing), () => { hold(); foreach (FireTruck p in pumpers) p.RefillForTest(); });
                        s.Units.SelectOnly(tender);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(pumpers[0].Position), true, out _, null, pumpers[0]);
                        bool hosed = Until(s, dt, 9000, () => tender.ServedTrucks.Contains(pumpers[0]), hold);
                        foreach (FireTruck p in pumpers) p.SetStateForTest(300f, p.Activity);
                        float water = tender.Water;
                        for (int i = 0; i < 600; i++) { hold(); s.Advance(dt); }
                        int served = tender.ServedTrucks.Count;
                        float farthest = tender.ServedTrucks.Count > 0 ? tender.ServedTrucks.Max(p => Vector2.Distance(p.Position, tender.Position)) : 0f;
                        ok &= Expect(report, hosed && tender.AssignedTruck == pumpers[0] && tender.ServedTrucks.Contains(pumpers[0]) && farthest <= range + 1e-3f &&
                                             pumpers[0].EmptyReturnTrips == 0 && pumpers[0].Water > 0f && tender.Water < water,
                            $"시드 {seed} ⑫ 급수차가 소방차에 → 이어짐 {hosed} · 잇는 차 {served}(가장 먼 {farthest * 20f:F0}m) · 그 소방차 물 {pumpers[0].Water:F0}L · 기지 왕복 {pumpers[0].EmptyReturnTrips} · " +
                            $"급수차 물 {water:F0}→{tender.Water:F0}L · 상태 {tender.StatusText}");

                        string json = JsonUtility.ToJson(s.Capture());
                        LoadResult read = SaveService.Parse(json);
                        using var target = new GameSession(noHydrant, catalog, 1, stationStorage: true, cityFires: true);
                        target.Grid.Quiet = true;
                        target.Apply(read.Snapshot, 1);
                        bool kept = target.Units.WaterTenders.Count == 1 && target.Units.WaterTenders[0].AssignedTruck == target.Units.Trucks[0];
                        ok &= Expect(report, read.Ok && kept,
                            $"시드 {seed} ⑭ 저장 왕복 — 급수차 {target.Units.WaterTenders.Count}대 · 지정 유지 {kept} · 물 {(target.Units.WaterTenders.Count > 0 ? target.Units.WaterTenders[0].Water : 0f):F0}L");
                    }

                    // ⑬ 지정 없이 곁에 세운 급수차.
                    {
                        using GameSession s = NewTenderSession(noHydrant, catalog, seed, 1, 1, 1);
                        Building tower = NearestTower(s);
                        WaterTender tender = s.Units.WaterTenders[0];
                        FireTruck pumper = s.Units.Trucks[0];
                        s.Buildings.IgniteForTest(tower, 7);
                        s.Units.SelectOnly(pumper);
                        s.Units.CommandAt(s.Grid, tower.Footprint.position, useRoads: true);
                        System.Action hold = () => { s.Buildings.SetIntensityForTest(tower, 30f); pumper.RefillForTest(); };
                        Until(s, dt, 9000, () => pumper.Activity == TruckActivity.Suppressing, hold);
                        s.Units.SelectOnly(tender);
                        s.Units.CommandAt(s.Grid, Vector2Int.FloorToInt(pumper.Position), useRoads: true);
                        bool auto = Until(s, dt, 9000, () => tender.ServedTrucks.Contains(pumper), hold);
                        for (int i = 0; i < 50; i++) { hold(); s.Advance(dt); }
                        // 불이 꺼지면 다음 불이 없으니 기지로.
                        s.Buildings.SetIntensityForTest(tower, 0f);
                        bool home = Until(s, dt, 12000, () => tender.IsStored);
                        ok &= Expect(report, auto && home && tender.AssignedTruck == null,
                            $"시드 {seed} ⑬ 곁에 세운 급수차 → 자동으로 이음 {auto} · 불 꺼진 뒤 기지 {home}({tender.StatusText})");
                    }
                }
            }
            finally { Object.DestroyImmediate(noHydrant); Object.DestroyImmediate(quiet); }
            return ok;
        }
    }
}
