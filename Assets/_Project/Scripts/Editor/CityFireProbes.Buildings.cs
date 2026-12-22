using System;
using System.Collections.Generic;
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
    /// <summary>도시 화재 1단계 — 건물 화재 검사(④ ~ ⑦ · ⑪). 씬 없이 돈다.</summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Fire Rules")]
        public static void RunBuildingRules() => Run("건물 화재 규칙", CheckBuildingRules);

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Suppression")]
        public static void RunBuildingSuppression() => Run("건물 진압", CheckBuildingSuppression);

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Hydrant Refill")]
        public static void RunHydrantRefill() => Run("소화전 급수", CheckHydrantRefill);

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Wildfire And Buildings")]
        public static void RunWildfireBuildings() => Run("산불과 건물", CheckWildfireBuildings);

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Determinism")]
        public static void RunCityDeterminism() => Run("도시 결정성", CheckCityDeterminism);

        private static (SimConfig config, ShopCatalog catalog) Assets() =>
            (AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath), AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath));

        private static int TicksForMinutes(SimConfig config, float gameMinutes) =>
            Mathf.CeilToInt(gameMinutes * 60f / config.FireTimeScale / config.TickInterval);

        /// <summary>본부에서 멀리(소방차 자동 대응 밖) 떨어진 건물 — 조건에 맞는 첫 건물.</summary>
        private static Building FarBuilding(BuildingFires fires, Vector2Int hq, float minDistance, Func<Building, bool> extra = null) =>
            fires.All.FirstOrDefault(b => b.CanIgnite && Vector2.Distance(b.Center, hq) >= minDistance && (extra == null || extra(b)));

        // ── ④ 커짐 · 번짐 · 무너짐 · 바람 · 초고층 ─────────────────────

        private static bool CheckBuildingRules(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float tick = config.TickInterval;
            using var session = new GameSession(config, catalog, 1234, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            Vector2Int hq = session.Units.Station.Cell;

            // 규칙만 보려고 건물 화재를 직접 돌린다(소방차 · 산불 없이). 같은 격자 · 다른 시드로 새로 만든다.
            BuildingFires fires = BuildingFires.Create(grid, config, hq, 7);
            Building a = FarBuilding(fires, hq, 40f, b => b.Neighbours.Length >= 3 && b.Height == BuildingHeight.Low);
            ok &= Expect(report, a != null && fires.IgniteForTest(a), "건물 하나에 불을 붙인다");
            if (a == null) return false;
            float start = a.Intensity;
            for (int i = 0, n = TicksForMinutes(config, 10f); i < n; i++) fires.Tick(tick, 1, Vector2.zero);
            float expected = start + config.BuildingFireGrowthPerGameMinute * 10f;
            ok &= Expect(report, Mathf.Abs(a.Intensity - expected) < 0.6f,
                $"10게임분에 세기 {start:F0} → {a.Intensity:F1} (기대 {expected:F1} · 분당 +{config.BuildingFireGrowthPerGameMinute:G})");

            int ticksToCollapse = 0;
            while (a.State == BuildingState.Burning && ticksToCollapse < TicksForMinutes(config, 200f)) { fires.Tick(tick, 1, Vector2.zero); ticksToCollapse++; }
            float collapseMinutes = 10f + ticksToCollapse * tick * config.FireTimeScale / 60f;
            float expectCollapse = (100f - start) / config.BuildingFireGrowthPerGameMinute + config.BuildingCollapseGameMinutes;
            ok &= Expect(report, a.State == BuildingState.Collapsed && Mathf.Abs(collapseMinutes - expectCollapse) < 1f,
                $"세기 100에서 {config.BuildingCollapseGameMinutes:G}게임분 → 무너짐 {collapseMinutes:F1}분(기대 {expectCollapse:F1})");
            // 번짐은 확률이라 건물 하나 · 한 번으로는 0이 날 수 있다 — 같은 건물을 20번(시드만 바꿔) 무너질 때까지 두고 첫 불이 직접 옮긴 이웃 수를 센다.
            int spreadTotal = 0, spreadTrials = 20;
            for (int trial = 0; trial < spreadTrials; trial++)
            {
                BuildingFires t = BuildingFires.Create(grid, config, hq, 500 + trial);
                Building o = t.All[a.Id];
                t.IgniteForTest(o);
                while (o.State == BuildingState.Burning) t.Tick(tick, 1, Vector2.zero);
                foreach (int n in o.Neighbours) if (t.All[n].State != BuildingState.Intact || t.All[n].Incident >= 0) spreadTotal++;
            }
            ok &= Expect(report, fires.SpreadIgnitions + spreadTotal > 0,
                $"이웃 건물로 번진다 — 방치한 불 하나가 무너질 때까지 이웃 {a.Neighbours.Length}채 중 평균 {spreadTotal / (float)spreadTrials:F1}채에 옮겨 붙었다({spreadTrials}번)");
            int index = a.Footprint.yMin * grid.Width + a.Footprint.xMin;
            ok &= Expect(report, fires.IgniteFromWildfire(index) && a.State == BuildingState.Collapsed && !fires.IgniteForTest(a),
                "무너진 건물은 다시 안 탄다");

            // 바람 — 같은 건물에서 시작한 불이 바람 아래쪽 이웃에 더 자주 번진다(시행 60번).
            Vector2 wind = config.WindDirection.sqrMagnitude > 0f ? config.WindDirection.normalized : Vector2.up;
            int down = 0, up = 0, downTrials = 0, upTrials = 0;
            // 바람 아래쪽 · 위쪽 이웃이 둘 다 있는 건물이어야 비교가 된다(생성기 v6 — 첫 후보가 아래쪽 이웃 없는 건물이라 0/0이던 것 · 2026-12-18).
            bool Sided(Building b, float sign) => b.Neighbours.Any(nb => fires.All[nb].Height != BuildingHeight.SuperTall &&
                Vector2.Dot((fires.All[nb].Center - b.Center).normalized, wind) * sign > .4f);
            Building origin = FarBuilding(fires, hq, 0f, b => b.Height != BuildingHeight.SuperTall && b.Footprint.width == 2 &&
                b.Neighbours.Length >= 4 && Sided(b, 1f) && Sided(b, -1f)) ?? a;
            for (int trial = 0; trial < 60; trial++)
            {
                BuildingFires t = BuildingFires.Create(grid, config, hq, 1000 + trial);
                Building o = t.All[origin.Id];
                t.IgniteForTest(o);
                for (int i = 0, n = TicksForMinutes(config, 70f); i < n; i++) t.Tick(tick, 1, wind);
                foreach (int nb in o.Neighbours)
                {
                    Building other = t.All[nb];
                    if (other.Height == BuildingHeight.SuperTall) continue;
                    float along = Vector2.Dot((other.Center - o.Center).normalized, wind);
                    bool caught = other.State != BuildingState.Intact || other.Incident >= 0;
                    if (along > .4f) { downTrials++; if (caught) down++; }
                    else if (along < -.4f) { upTrials++; if (caught) up++; }
                }
            }
            float downRate = downTrials > 0 ? down / (float)downTrials : 0f, upRate = upTrials > 0 ? up / (float)upTrials : 0f;
            ok &= Expect(report, downTrials > 0 && upTrials > 0 && downRate > upRate * 1.5f,
                $"바람 아래쪽 이웃 번짐 {down}/{downTrials}({downRate:P0}) > 위쪽 {up}/{upTrials}({upRate:P0})");

            // 고층(24m 이상) — 사다리차가 없으면(HighRiseFiresEnabled 끔) 무작위 · 번짐 · 산불로 안 붙는다(3년치 무작위 발화를 소방차 없이 돌린다).
            BuildingFires year = BuildingFires.Create(grid, config, hq, 99);
            Building tall = year.All.First(b => b.HighRise);
            int tallCell = tall.Footprint.yMin * grid.Width + tall.Footprint.xMin;
            bool tallRefused = year.IgniteFromWildfire(tallCell) && tall.State == BuildingState.Intact;
            int tallBurned = 0;
            for (int i = 0, n = TicksForMinutes(config, 3f * 2320f); i < n; i++)
            {
                year.Tick(tick, 1 + i / TicksForMinutes(config, 2320f), wind);
                if (i % 50 == 0) tallBurned += year.All.Count(b => b.HighRise && b.State != BuildingState.Intact);
            }
            ok &= Expect(report, tallRefused && tallBurned == 0 && year.RandomIgnitions > 0,
                $"사다리차 없음 — 고층 {year.All.Count(b => b.HighRise)}채 중 0채 발화 (3년 · 무작위 {year.RandomIgnitions} · 번짐 {year.SpreadIgnitions} · 무너짐 {year.TotalCollapsed})");

            // 무작위 발화 상한 — 아무도 안 꺼도(번짐을 끈 사본) 동시에 타는 건물이 상한(8채)를 넘지 않고 상한 가까이 찬다.
            SimConfig noSpread = UnityEngine.Object.Instantiate(config);
            int maxBurning = 0, capRandom = 0;
            try
            {
                var spreadOff = new SerializedObject(noSpread);
                spreadOff.FindProperty("buildingSpreadChancePerGameMinute").floatValue = 0f;
                spreadOff.ApplyModifiedPropertiesWithoutUndo();
                BuildingFires capped = BuildingFires.Create(grid, noSpread, hq, 5);
                for (int i = 0, n = TicksForMinutes(noSpread, 1500f); i < n; i++)
                {
                    capped.Tick(tick, 1, Vector2.zero);
                    maxBurning = Mathf.Max(maxBurning, capped.BurningCount);
                }
                capRandom = capped.RandomIgnitions;
            }
            finally { UnityEngine.Object.DestroyImmediate(noSpread); }
            ok &= Expect(report, maxBurning <= config.BuildingFireMaxBurning && maxBurning >= config.BuildingFireMaxBurning - 2 && capRandom > 0,
                $"동시에 타는 건물 최대 {maxBurning}(상한 {config.BuildingFireMaxBurning}) · 1,500게임분 무작위 발화 {capRandom}건");
            return ok;
        }

        // ── ⑤ 소방차 · 훈련 · 고층 · 항공 · 불도저/대원 ─────────────────

        /// <summary>번짐 · 무작위 발화 · 초지 착화를 끈 설정 사본 — 한 건물만 보려고. 부른 쪽이 지운다.</summary>
        private static SimConfig QuietBuildingConfig(SimConfig source)
        {
            SimConfig clone = UnityEngine.Object.Instantiate(source);
            var tweak = new SerializedObject(clone);
            tweak.FindProperty("buildingSpreadChancePerGameMinute").floatValue = 0f;
            tweak.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 1e9f;
            tweak.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 1e9f;
            tweak.FindProperty("buildingVegetationIgniteChancePerGameMinute").floatValue = 0f;
            tweak.ApplyModifiedPropertiesWithoutUndo();
            return clone;
        }

        private static bool CheckBuildingSuppression(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = QuietBuildingConfig(baseConfig);
            try { return CheckBuildingSuppression(report, config, catalog); }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        private static bool CheckBuildingSuppression(StringBuilder report, SimConfig config, ShopCatalog catalog)
        {
            bool ok = true;

            float Drop(BuildingHeight height, float training, bool withTruck, out int sprayTicks, Func<GameSession, Unit> extraUnit = null)
            {
                using var session = new GameSession(config, catalog, 2024, cityFires: true);
                session.Grid.Quiet = true;
                BuildingFires fires = session.Buildings;
                Vector2Int hq = session.Units.Station.Cell;
                Building b = FarBuilding(fires, hq, 45f, x => x.Height == height && !x.HighRise && x.Neighbours.Length == 0) ??
                             FarBuilding(fires, hq, 45f, x => x.Height == height && !x.HighRise);
                fires.IgniteForTest(b);
                fires.SetIntensityForTest(b, 60f);
                // 이웃 번짐을 막아 이 건물만 본다 — 이웃이 있으면 그 이웃도 탄다(세기에는 영향 없다).
                FireTruck truck = session.Units.Trucks[0];
                foreach (FireTruck other in session.Units.Trucks) { other.DrainForTest(); other.TeleportForTest(hq); }
                if (withTruck)
                {
                    truck.RefillForTest();
                    // 처음부터 물이 닿는 도로 칸에 세운다(2026-12-14 · 사거리 2칸 · 가감속 — 달려가는 시간이 살수 틱을 흔들지 않게).
                    Vector2 stand = session.Grid.TryVehicleStandCell(b.Footprint, false, session.Grid.SprayRangeCells(config), b.Center,
                                        out Vector2Int standCell, out bool standInRange, b) && standInRange
                        ? (Vector2)standCell + Vector2.one * .5f : b.Center + new Vector2(4f, 0f);
                    truck.TeleportForTest(stand);
                    truck.SetAnchorForTest(stand);
                    typeof(Unit).GetProperty("TrainingWorkMultiplier").SetValue(truck, training);
                }
                Unit extra = extraUnit?.Invoke(session);
                if (extra != null) extra.Position = b.Center + new Vector2(1.5f, 0f);
                float before = b.Intensity;
                int start = truck.BuildingSprayTicks;
                for (int i = 0, n = TicksForMinutes(config, 4f); i < n; i++) session.Advance(config.TickInterval, publishReceipt: () => { });
                sprayTicks = truck.BuildingSprayTicks - start;
                return before - b.Intensity;
            }

            float growth4 = config.BuildingFireGrowthPerGameMinute * 4f;
            float lowDrop = Drop(BuildingHeight.Low, 1f, true, out int lowTicks);
            float expectLow = config.TruckBuildingSuppressionPerGameMinute * 4f - growth4;
            ok &= Expect(report, lowTicks > 0 && Mathf.Abs(lowDrop - expectLow) < 1f,
                $"소방차 한 대 · 낮은 건물 4게임분 세기 −{lowDrop:F1} (기대 −{expectLow:F1} = 살수 −{config.TruckBuildingSuppressionPerGameMinute:G}/분 + 커짐 +{config.BuildingFireGrowthPerGameMinute:G}/분)");
            float trainedDrop = Drop(BuildingHeight.Low, 1.5f, true, out _);
            float expectTrained = config.TruckBuildingSuppressionPerGameMinute * 4f * 1.5f - growth4;
            ok &= Expect(report, Mathf.Abs(trainedDrop - expectTrained) < 1.2f,
                $"훈련 「불 끄는 속도」 ×1.5 — 세기 −{trainedDrop:F1} (기대 −{expectTrained:F1})");
            float highDrop = Drop(BuildingHeight.High, 1f, true, out _);
            float expectHigh = config.TruckBuildingSuppressionPerGameMinute * 4f * config.MidRiseSuppressionFactor - growth4;
            ok &= Expect(report, Mathf.Abs(highDrop - expectHigh) < 1f,
                $"24m 미만 높이 등급 High(주상복합 4층) 효과 절반 — 세기 −{highDrop:F1} (기대 −{expectHigh:F1})");
            float noneDrop = Drop(BuildingHeight.Low, 1f, false, out int noneTicks);
            ok &= Expect(report, noneTicks == 0 && Mathf.Abs(noneDrop + growth4) < .6f, $"대조군 — 소방차 없이 세기 +{-noneDrop:F1}(커짐만)");

            float crewDrop = Drop(BuildingHeight.Low, 1f, false, out _, s => s.Units.Crews.FirstOrDefault());
            ok &= Expect(report, Mathf.Abs(crewDrop - noneDrop) < .01f, $"대원 분대는 건물 불에 효과 없음 (대조군과 같은 {-crewDrop:F1})");
            float dozerDrop = Drop(BuildingHeight.Low, 1f, false, out _, s =>
            {
                s.Profile.Earn(1_000_000f);
                s.Mission.Season.ImportState(Season.Fire, 4, 0f);
                s.SyncShopYear();
                s.Profile.TryBuy(UpgradeKind.ExtraDozer, out _);
                s.RebuildForNewFire();
                return s.Units.Dozers.FirstOrDefault();
            });
            ok &= Expect(report, Mathf.Abs(dozerDrop - noneDrop) < .01f, $"불도저는 건물 불에 효과 없음 (대조군과 같은 {-dozerDrop:F1})");

            // 항공 — 헬기 원형 투하 한 번 −25 · 고정익 선 투하가 같은 건물을 여러 칸 지나도 한 번 −25.
            using (var session = new GameSession(config, catalog, 31, cityFires: true))
            {
                session.Grid.Quiet = true;
                BuildingFires fires = session.Buildings;
                Vector2Int hq = session.Units.Station.Cell;
                Building b = FarBuilding(fires, hq, 0f, x => x.Footprint.width == 2 && !x.HighRise);
                fires.IgniteForTest(b);
                fires.SetIntensityForTest(b, 80f);
                int hits = session.Grid.DropWater(b.Center, config.AerialDropRadiusCells, 3000f);
                float afterHeli = b.Intensity;
                float simNow = session.Grid.SimClock;
                foreach (Vector2Int cell in b.Footprint.allPositionsWithin)
                    session.Grid.DropWaterLineCell(cell, Vector2.right, config.LatLineWidth, 250f, config.LatMoistureGain, config.LatWetBlockSeconds);
                float afterLine = b.Intensity;
                ok &= Expect(report, hits >= 1 && Mathf.Abs(80f - afterHeli - config.AerialBuildingDropReduction) < .01f &&
                    Mathf.Abs(afterHeli - afterLine - config.AerialBuildingDropReduction) < .01f,
                    $"헬기 투하 한 번 −{80f - afterHeli:F0}(맞은 수 {hits}) · 선 투하 {b.Footprint.width * b.Footprint.height}칸 지나 −{afterHeli - afterLine:F0}(한 번)");
                Building tall = FarBuilding(fires, hq, 0f, x => x.HighRise);
                fires.IgniteForTest(tall);
                fires.SetIntensityForTest(tall, 80f);
                int tallHits = session.Grid.DropWater(tall.Center, config.AerialDropRadiusCells, 3000f);
                ok &= Expect(report, tall.HighRise && Mathf.Approximately(tall.Intensity, 80f),
                    $"고층 건물 #{tall.Id}({tall.HeightMeters:F0}m) — 헬기 투하 효과 없음 (세기 {tall.Intensity:F0} · 주변 건물 맞은 수 {tallHits})");
            }
            return ok;
        }

        // ── ⑥ 소화전 급수 ─────────────────────────────────────────

        private static bool CheckHydrantRefill(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            using var session = new GameSession(config, catalog, 55, cityFires: true);
            session.Grid.Quiet = true;
            var points = session.Units.WaterPoints;
            int hydrants = points.Count(p => p.IsHydrant);
            ok &= Expect(report, hydrants == session.City.Hydrants.Count && points.Any(p => !p.IsHydrant),
                $"소화전 {hydrants}개가 급수 지점 · 기존 급수 지점 {points.Count(p => !p.IsHydrant)}개도 그대로");

            float RateAt(WaterPoint point)
            {
                FireTruck truck = session.Units.Trucks[0];
                truck.TeleportForTest(point.Center);
                truck.DrainForTest();
                session.Units.SelectOnly(truck);
                string message = session.Units.CommandAt(session.Grid, point.Cell, useRoads: true);
                if (point.IsHydrant)
                {
                    for (int i = 0; i < 300 && truck.HydrantPoint != point; i++) session.Advance(config.TickInterval, publishReceipt: () => { });
                    truck.DrainForTest();
                }
                float before = truck.Water;
                int n = 5;
                for (int i = 0; i < n; i++) session.Advance(config.TickInterval, publishReceipt: () => { });
                return (truck.Water - before) / (n * config.TickInterval);
            }
            WaterPoint hydrant = points.First(p => p.IsHydrant);
            WaterPoint plain = points.First(p => !p.IsHydrant);
            float hydrantRate = RateAt(hydrant), plainRate = RateAt(plain);
            ok &= Expect(report, Mathf.Abs(hydrantRate - config.HydrantRefillPerSecond) < 1f &&
                Mathf.Abs(plainRate - config.WaterPointRefillPerSecond) < 1f,
                $"소화전 {hydrantRate:F0}L/초(설정 {config.HydrantRefillPerSecond:F0}) · 급수 지점 {plainRate:F0}L/초(그대로)");

            // 숲 지도(대조군)에는 소화전이 없다.
            using var forest = new GameSession(config, catalog, 55);
            ok &= Expect(report, forest.Units.WaterPoints.All(p => !p.IsHydrant), "숲 지도에는 소화전이 없다(대조군)");
            return ok;
        }

        // ── ⑦ 산불 → 건물 · 건물(80 이상) → 초지 ───────────────────────

        private static bool CheckWildfireBuildings(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;

            // 산불 → 건물: 집 옆 마당(초지)에 불을 놓고 판을 연다. 집 칸은 격자로 안 타고 건물 화재가 붙는다.
            using (var session = new GameSession(config, catalog, 808, cityFires: true))
            {
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                BuildingFires fires = session.Buildings;
                foreach (FireTruck truck in session.Units.Trucks) truck.DrainForTest();
                Vector2Int hq = session.Units.Station.Cell;
                Building house = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low &&
                    b.EdgeCells.Any(i => config.BuildingIgnites(grid.GetCell(i % grid.Width, i / grid.Width).fuel)));
                int yard = house.EdgeCells.First(i => config.BuildingIgnites(grid.GetCell(i % grid.Width, i / grid.Width).fuel));
                bool opened = session.Mission.TryStartFireAt(grid, session.Units, session.Units.Station, new Vector2Int(yard % grid.Width, yard / grid.Width));
                int ticks = 0;
                while (house.State == BuildingState.Intact && ticks < TicksForMinutes(config, 120f))
                {
                    session.Advance(config.TickInterval, publishReceipt: () => { });
                    ticks++;
                }
                bool gridIntact = true;
                foreach (Vector2Int c in house.Footprint.allPositionsWithin) gridIntact &= grid.GetCell(c.x, c.y).state == CellState.Unburnt;
                BuildingIncident incident = fires.ActiveIncidents.FirstOrDefault(i => i.Buildings.Contains(house.Id));
                ok &= Expect(report, opened && house.State != BuildingState.Intact && gridIntact && fires.WildfireIgnitions > 0 &&
                    (incident?.FromWildfire ?? house.State == BuildingState.Collapsed),
                    $"산불이 집에 닿아 건물 불이 붙었다({ticks * config.TickInterval * config.FireTimeScale / 60f:F1}게임분 · 산불발 사건) · 집 칸은 격자로 안 탔다");
            }

            // 건물(세기 80 이상) → 옆 초지 — 산불이 열린 뒤 · 여름에만 붙는다(2026-12-14). 산불 전 여름 · 겨울은 안 붙는다.
            // 확률(임시 0.02/분)이 아니라 규칙을 본다 — 착화 확률 1 · 번짐 · 무작위 건물 불을 끈 사본. 세기 100에서 25게임분(무너지기 전).
            SimConfig sure = QuietBuildingConfig(config);
            var sureTweak = new SerializedObject(sure);
            sureTweak.FindProperty("buildingVegetationIgniteChancePerGameMinute").floatValue = 1f;
            sureTweak.ApplyModifiedPropertiesWithoutUndo();
            (bool fireStarted, int vegetation, int asked, bool unlocked) Vegetation(bool winter, bool unlock)
            {
                using var session = new GameSession(sure, catalog, 909, cityFires: true);
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                if (unlock)
                {
                    session.Mission.Season.ImportState(Season.Fire, 4, 0f);
                    session.SyncShopYear();
                    session.Profile.Earn(1_000_000f);
                    session.Profile.TryBuy(UpgradeKind.LightHeli, out _);
                }
                if (winter) session.Mission.Season.ImportState(Season.Fire, 1, sure.SummerGameMinutes);
                session.Advance(config.TickInterval, publishReceipt: () => { });
                BuildingFires fires = session.Buildings;
                foreach (FireTruck truck in session.Units.Trucks) truck.DrainForTest();
                int asked = 0;
                Func<Vector2Int, bool> inner = fires.IgniteVegetation;
                fires.IgniteVegetation = cell => { asked++; return inner(cell); };
                Vector2Int hq = session.Units.Station.Cell;
                Building house = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low &&
                    b.EdgeCells.Count(i => sure.BuildingIgnites(grid.GetCell(i % grid.Width, i / grid.Width).fuel)) >= 3);
                fires.IgniteForTest(house);
                fires.SetIntensityForTest(house, 100f);
                for (int i = 0, n = TicksForMinutes(sure, 25f); i < n && fires.VegetationIgnitions == 0; i++)
                    session.Advance(sure.TickInterval, publishReceipt: () => { });
                return (session.Grid.BurningCount > 0 || session.Mission.Phase == MissionPhase.Active, fires.VegetationIgnitions, asked,
                    session.WildfireUnlocked);
            }
            var before = Vegetation(winter: false, unlock: false);
            ok &= Expect(report, !before.unlocked && before.asked > 0 && before.vegetation == 0 && !before.fireStarted,
                $"① 산불 전 여름: 세기 100 건물 옆 초지 착화 {before.vegetation}건(시도 {before.asked}번 · 착화 확률 1) · 숲 불 없음");
            var after = Vegetation(winter: false, unlock: true);
            ok &= Expect(report, after.unlocked && after.vegetation > 0 && after.fireStarted,
                $"산불 연 뒤 여름(경헬기): 세기 100 건물이 옆 초지에 불을 놓는다(착화 {after.vegetation} · 시도 {after.asked}번)");
            var winterRun = Vegetation(winter: true, unlock: false);
            ok &= Expect(report, winterRun.vegetation == 0 && !winterRun.fireStarted, "겨울: 건물에서 초지로 안 번진다(착화 확률 1에서도)");
            UnityEngine.Object.DestroyImmediate(sure);
            return ok;
        }

        // ── ⑪ 결정성 ──────────────────────────────────────────────

        private static bool CheckCityDeterminism(StringBuilder report)
        {
            var (config, catalog) = Assets();
            string Run(int seed)
            {
                using var session = new GameSession(config, catalog, seed, stationStorage: true, airBases: true, cityFires: true);
                session.Grid.Quiet = true;
                for (int i = 0, n = TicksForMinutes(config, 200f); i < n; i++) session.Advance(config.TickInterval, publishReceipt: () => { });
                BuildingFires f = session.Buildings;
                var sb = new StringBuilder();
                sb.Append($"ign{f.TotalIgnited}/ext{f.TotalExtinguished}/col{f.TotalCollapsed}/spr{f.SpreadIgnitions}/rnd{f.RandomIgnitions}|");
                foreach (Building b in f.All)
                    if (b.State != BuildingState.Intact || b.Intensity > 0f) sb.Append($"{b.Id}:{(int)b.State}:{b.Intensity:F3};");
                sb.Append($"|grid{session.Grid.BurningCount}/{session.Grid.SimClock:F2}|water{session.Units.Trucks.Sum(t => t.Water):F1}");
                return sb.ToString();
            }
            string a = Run(31337), b = Run(31337), c = Run(31338);
            bool ok = Expect(report, a == b, $"같은 시드 두 번 — 건물 상태 · 격자 · 소방차 물이 같다 ({a.Substring(0, Math.Min(60, a.Length))}…)");
            ok &= Expect(report, a != c, "다른 시드면 다르다(대조군)");
            return ok;
        }
    }
}
