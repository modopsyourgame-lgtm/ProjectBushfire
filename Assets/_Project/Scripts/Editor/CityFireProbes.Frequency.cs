using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 화재 후속(2026-12-14) ⑥ 건물 불 빈도 — 여름 한 철 · 겨울 한 철에 평균 몇 건 나나(시드 12개 · 건물 화재만 돌린다 · 번짐 · 초지 착화 끔).
    /// 셋으로 잰다: 상한 없이(발화 시도 그대로) · 20게임분 만에 끈다고 보고(상한 적용) · 아무도 안 끈다(상한 적용).
    /// 그리고 튜토리얼이 아닌 새 게임도 게임 5분 안에 첫 건물 불이 난다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Fire Frequency")]
        public static void RunBuildingFrequency() => Run("건물 불 빈도", CheckBuildingFrequency);

        private static bool CheckBuildingFrequency(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = UnityEngine.Object.Instantiate(baseConfig);
            try
            {
                var tweak = new SerializedObject(config);
                tweak.FindProperty("buildingSpreadChancePerGameMinute").floatValue = 0f;
                tweak.FindProperty("buildingVegetationIgniteChancePerGameMinute").floatValue = 0f;
                tweak.ApplyModifiedPropertiesWithoutUndo();
                return CheckBuildingFrequency(report, config, baseConfig, catalog);
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        private static bool CheckBuildingFrequency(StringBuilder report, SimConfig config, SimConfig baseConfig, ShopCatalog catalog)
        {
            bool ok = true;
            ok &= Expect(report, Mathf.Approximately(baseConfig.BuildingFireSummerIntervalSeconds, 20f) &&
                Mathf.Approximately(baseConfig.BuildingFireWinterIntervalSeconds, 40f) && baseConfig.BuildingFireMaxBurning == 12 &&
                baseConfig.BuildingFireAvoidRecentBlocks == 3,
                $"값: 평균 여름 {baseConfig.BuildingFireSummerIntervalSeconds:G}초 · 겨울 {baseConfig.BuildingFireWinterIntervalSeconds:G}초에 1건(1배속 실제 시간 = " +
                $"{baseConfig.BuildingFireMeanIntervalGameMinutes(true):F2} · {baseConfig.BuildingFireMeanIntervalGameMinutes(false):F2}게임분) · 동시 상한 {baseConfig.BuildingFireMaxBurning}채 · 직전 {baseConfig.BuildingFireAvoidRecentBlocks}건과 다른 블록");

            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            session.Grid.Quiet = true;
            FireGrid grid = session.Grid;
            Vector2Int hq = session.Units.Station.Cell;
            float summer = config.SummerGameMinutes, winter = config.WinterGameMinutes;
            int[] seeds = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };

            // mode 0 = 붙자마자 끈다(상한에 안 걸림 = 발화 시도) · 1 = 20게임분 만에 끈다 · 2 = 아무도 안 끈다
            float Season(float minutes, int year, int mode, bool inSummer)
            {
                int total = 0;
                foreach (int seed in seeds)
                {
                    BuildingFires fires = BuildingFires.Create(grid, config, hq, seed * 7919);
                    for (int i = 0, n = TicksForMinutes(config, minutes); i < n; i++)
                    {
                        fires.Tick(config.TickInterval, year, Vector2.zero, inSummer);
                        if (mode == 2) continue;
                        foreach (BuildingIncident incident in fires.ActiveIncidents.ToArray())
                            if (mode == 0 || fires.ElapsedGameMinutes - incident.StartedGameMinute >= 20f)
                                foreach (int id in incident.Buildings.ToArray())
                                    if (fires.All[id].IsBurning) fires.SetIntensityForTest(fires.All[id], 0f);
                    }
                    total += fires.RandomIgnitions;
                }
                return total / (float)seeds.Length;
            }

            var rows = new List<string>();
            float summerFree = Season(summer, 1, 0, true), winterFree = Season(winter, 1, 0, false);
            float summer1 = Season(summer, 1, 1, true), winter1 = Season(winter, 1, 1, false);
            float summer1Idle = Season(summer, 1, 2, true), winter1Idle = Season(winter, 1, 2, false);
            float summer4 = Season(summer, 4, 1, true);
            report.AppendLine($"    여름 한 철({summer:G}게임분) · 겨울 한 철({winter:G}게임분) 평균 건물 불(시드 {seeds.Length}개):");
            report.AppendLine($"      붙자마자 끈다(= 발화 시도)    여름 {summerFree:F1}건 · 겨울 {winterFree:F1}건 (기대 {summer / config.BuildingFireMeanIntervalGameMinutes(true):F1} · {winter / config.BuildingFireMeanIntervalGameMinutes(false):F1})");
            report.AppendLine($"      1년 차 · 20게임분 만에 끈다    여름 {summer1:F1}건 · 겨울 {winter1:F1}건");
            report.AppendLine($"      1년 차 · 아무도 안 끈다        여름 {summer1Idle:F1}건 · 겨울 {winter1Idle:F1}건");
            report.AppendLine($"      4년 차 · 20게임분에 끈다 여름 {summer4:F1}건");
            float expectSummer = summer / config.BuildingFireMeanIntervalGameMinutes(true);
            ok &= Expect(report, Mathf.Abs(summerFree - expectSummer) < expectSummer * .15f && summer1 > summer1Idle && summer1 > 20f,
                $"발화 시도가 평균 20초(1배속)에 1건(여름 {summerFree:F1}건 · 기대 {expectSummer:F1}) · 끄면 상한 안에서 계속 난다(1년 차 여름 {summer1:F1}건)");

            // 튜토리얼이 아닌 새 게임도 게임 5분 안에 첫 건물 불.
            using var fresh = new GameSession(baseConfig, catalog, 2468, cityFires: true);
            fresh.Grid.Quiet = true;
            int ticks = 0;
            while (fresh.Buildings.TotalIgnited == 0 && ticks < TicksForMinutes(baseConfig, 10f))
            {
                fresh.Advance(baseConfig.TickInterval, publishReceipt: () => { });
                ticks++;
            }
            float firstAt = ticks * baseConfig.TickInterval * baseConfig.FireTimeScale / 60f;
            ok &= Expect(report, fresh.Buildings.TotalIgnited > 0 && firstAt <= 5f,
                $"새 게임 첫 건물 불 {firstAt:F1}게임분(≤ 5분)");
            return ok;
        }
    }
}
