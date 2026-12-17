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
    /// 불 몰림 · 자동 행동(2026-12-17 · 브랜치 claude/unit-auto) 검사 공용 + 1단계 진단.
    /// 09 실행기 시나리오(4년 차 여름 · 소방차 6대 · 미리 넣은 불 · 4대가 같은 건물로)를 GameSession 위에 그대로 만들어 돌린다.
    /// </summary>
    public static partial class CityFireProbes
    {
        /// <summary>실행기 09 · 10 시나리오가 미리 넣는 불 수(2026-12-17 · 6곳 → 2곳).</summary>
        internal const int Scenario09PreFires = 2;

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Fire Clumping Diagnosis")]
        public static void RunFireClumpingDiagnosis() => Run("건물 불 몰림 진단", CheckFireClumping);

        /// <summary>실행기 시나리오(미리 넣는 불 preFires곳 · 소방차 6대 중 4대가 첫 불로)를 세션 위에 만든다. 무작위 발화는 켜 둔다.</summary>
        internal static GameSession NewScenarioSession(SimConfig config, ShopCatalog catalog, int seed, int preFires, out List<Building> picked)
        {
            var session = new GameSession(config, catalog, seed, cityFires: true);
            session.Grid.Quiet = true;
            BuildingFires fires = session.Buildings;
            fires.ScheduleFirstFire(-1f);
            session.Mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            session.Profile.Earn(900_000f);
            for (int guard = 0; guard < 8 && session.Profile.TruckCountFor(config) < 6; guard++) session.Profile.TryBuy(UpgradeKind.ExtraTruck, out _);
            session.RebuildForNewFire();
            UnitManager units = session.Units;
            Vector2 hq = (Vector2)units.Station.Cell + Vector2.one * .5f;
            picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && b.Height != BuildingHeight.SuperTall &&
                         Vector2.Distance(b.Center, hq) is >= 14f and <= 50f).OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 16f || fires.BlockOf(p.Id) == fires.BlockOf(b.Id))) continue;
                picked.Add(b);
                if (picked.Count == preFires) break;
            }
            float[] stages = { 40f, 25f, 55f, 18f, 35f, 8f };
            for (int i = 0; i < picked.Count; i++)
            {
                fires.IgniteForTest(picked[i]);
                fires.SetIntensityForTest(picked[i], stages[i]);
            }
            if (picked.Count > 0)
            {
                var four = units.Trucks.Take(4).ToList();
                units.SelectInBox(u => four.Contains(u as FireTruck));
                units.CommandAt(session.Grid, picked[0].Footprint.position, useRoads: true);
            }
            return session;
        }

        private static bool CheckFireClumping(StringBuilder report)
        {
            var (config, catalog) = Assets();
            float minuteGame = 60f * config.PlaybackRate * config.FireTimeScale / 60f;   // 1배속 실제 1분 = 게임분
            int minutes = 10;
            bool ok = true;
            report.AppendLine($"  09 실행기 시나리오(미리 넣은 불 {Scenario09PreFires}곳 · 소방차 6대 · 무작위 발화 켬) 3시드 × 1배속 10분. 분 | 무작위 발화 | 번짐 | 평균 타는 건물 | 최대 | 보류 틱(예정 지남 + 상한)");
            foreach (int seed in new[] { 11, 22, 33 })
            {
                using GameSession session = NewScenarioSession(config, catalog, seed, Scenario09PreFires, out var picked);
                BuildingFires fires = session.Buildings;
                float tickMinutes = config.TickInterval * config.FireTimeScale / 60f;
                int ticksPerMinute = Mathf.RoundToInt(minuteGame / tickMinutes);
                var times = new List<float>();
                int lastRandom = fires.RandomIgnitions, lastSpread = fires.SpreadIgnitions, maxBurning = 0, maxPerMinute = 0;
                report.AppendLine($"  시드 {seed} · 미리 넣은 불 {picked.Count}곳");
                for (int m = 1; m <= minutes; m++)
                {
                    long burnSum = 0; int max = 0, held = 0;
                    for (int t = 0; t < ticksPerMinute; t++)
                    {
                        session.Advance(config.TickInterval, publishReceipt: () => { });
                        burnSum += fires.BurningCount;
                        max = Mathf.Max(max, fires.BurningCount);
                        if (fires.RandomIgnitions > times.Count) times.Add(RealSecondsOf(config, fires.ElapsedGameMinutes));
                        if (fires.NextRandomDueMinutes >= 0f && fires.ElapsedGameMinutes >= fires.NextRandomDueMinutes && fires.BurningCount >= config.BuildingFireMaxBurning) held++;
                    }
                    int now = fires.RandomIgnitions - lastRandom;
                    maxPerMinute = Mathf.Max(maxPerMinute, now);
                    maxBurning = Mathf.Max(maxBurning, max);
                    report.AppendLine($"    {m,2} | {now,3} | {fires.SpreadIgnitions - lastSpread,3} | {burnSum / (float)ticksPerMinute,5:F1} | {max,2} | {held}");
                    lastRandom = fires.RandomIgnitions; lastSpread = fires.SpreadIgnitions;
                }
                float minGap = float.MaxValue;
                for (int i = 1; i < times.Count; i++) minGap = Mathf.Min(minGap, times[i] - times[i - 1]);
                int sliding = 0;
                for (int i = 0; i < times.Count; i++) sliding = Mathf.Max(sliding, times.Skip(i).TakeWhile(x => x < times[i] + 60f - 1e-3f).Count());
                report.AppendLine($"    → 무작위 발화 {times.Count}건 · 최소 간격 {(times.Count > 1 ? minGap.ToString("F1") : "-")}초 · 고정 1분 칸 최대 {maxPerMinute}건 · 어느 60초든 최대 {sliding}건 · 최대 동시 {maxBurning}채(번짐 포함)");
                ok &= Expect(report, maxPerMinute < 4 && sliding < 4, $"시드 {seed}: 어느 1분에도 4건 이상 나지 않는다");
                ok &= Expect(report, times.Count < 2 || minGap >= config.BuildingFireMinGapSeconds - .2f, $"시드 {seed}: 발화 사이 최소 간격 {config.BuildingFireMinGapSeconds:F0}초 이상");
            }
            return ok;
        }
    }
}
