using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>도시 화재 1단계 — 겨울 건물 화재 검사(⑨의 시뮬 쪽). 16배속 자동 해제는 러너 동작이라 Windows 자체 검사 <c>city-winter</c>가 본다.</summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Winter Building Fires")]
        public static void RunWinterBuildingFires() => Run("겨울 건물 화재", CheckWinterBuildingFires);

        private static bool CheckWinterBuildingFires(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            bool ok = true;

            // 겨울 한 철(실제 길이) 동안 무작위 건물 불을 센다 — 확률이 아니라 규칙을 보려고 평균 간격만 짧게(20게임분) 둔 사본.
            SimConfig config = Object.Instantiate(baseConfig);
            var tweak = new SerializedObject(config);
            tweak.FindProperty("buildingFireSummerIntervalSeconds").floatValue = 20f;
            tweak.FindProperty("buildingFireWinterIntervalSeconds").floatValue = 20f;
            tweak.ApplyModifiedPropertiesWithoutUndo();
            try
            {
                int winterFires = 0, winterTicks = 0, wildfireTicks = 0;
                using var session = new GameSession(config, catalog, 6060, cityFires: true);
                session.Grid.Quiet = true;
                session.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
                CalendarStep step = session.Advance(config.TickInterval, publishReceipt: () => { });
                session.BuildingIncidentStarted += _ => winterFires++;
                while (session.Mission.Phase == MissionPhase.OffSeason && winterTicks < TicksForMinutes(config, config.WinterGameMinutes + 5f))
                {
                    session.Advance(config.TickInterval, publishReceipt: () => { });
                    winterTicks++;
                    if (session.Grid.BurningCount > 0) wildfireTicks++;
                }
                ok &= Expect(report, step == CalendarStep.EnterOffSeason && winterFires > 0 && wildfireTicks == 0,
                    $"겨울 {winterTicks * config.TickInterval * config.FireTimeScale / 60f:F0}게임분 동안 건물 불 {winterFires}건 · 산불 칸 0 (평균 간격 20게임분 사본)");

                // 겨울에도 소방차가 건물 불을 끈다(유닛이 겨울에 멈추지 않는다).
                using var fight = new GameSession(baseConfig, catalog, 6061, cityFires: true);
                fight.Grid.Quiet = true;
                fight.Mission.Season.ImportState(Season.Fire, 1, baseConfig.SummerGameMinutes);
                fight.Advance(baseConfig.TickInterval, publishReceipt: () => { });
                Vector2Int hq = fight.Units.Station.Cell;
                BuildingFires fires = fight.Buildings;
                foreach (Building b in fires.All) if (b.IsBurning) fires.SetIntensityForTest(b, 0f);
                Building target = FarBuilding(fires, hq, 45f, b => b.Height == BuildingHeight.Low);
                fires.IgniteForTest(target);
                FireTruck truck = fight.Units.Trucks[0];
                Vector2 stand = target.Center + new Vector2(4f, 0f);
                truck.TeleportForTest(stand);
                truck.SetAnchorForTest(stand);
                truck.RefillForTest();
                for (int i = 0, n = TicksForMinutes(baseConfig, 10f); i < n && target.IsBurning; i++)
                    fight.Advance(baseConfig.TickInterval, publishReceipt: () => { });
                ok &= Expect(report, fight.Mission.Phase == MissionPhase.OffSeason && !target.IsBurning && target.State == BuildingState.Intact &&
                    fight.LastBuildingSettlement != null && fight.LastBuildingSettlement.SeasonName == fight.Mission.Season.Name,
                    $"겨울에도 소방차가 건물 불을 끈다 · 영수증 계절 「{fight.LastBuildingSettlement?.SeasonName}」");
            }
            finally { Object.DestroyImmediate(config); }
            return ok;
        }
    }
}
