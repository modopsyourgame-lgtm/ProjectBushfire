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
    /// 번진 불은 동시 상한에서 뺀다(2026-12-18 · 브랜치 claude/osm-city 1단계). 상한 8은 「무작위로 새로 나서(첫 불 · 미리 넣은 불 포함) 아직 타는 건물」만 센다.
    /// 09 · 10 실행기 시나리오 × 3시드 × 1배속 실제 10분을 「아무도 안 끈다」 · 「끄는 정책」 두 조건으로 돌려 1분마다 새 무작위 불 건수를 찍는다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Fire Cap Excludes Spread")]
        public static void RunFireCapExcludesSpread() => Run("번진 불은 동시 상한에서 제외", CheckFireCapExcludesSpread);

        private sealed class CapRun
        {
            public readonly List<int> NewPerMinute = new();
            public readonly List<int> SpreadPerMinute = new();
            public readonly List<int> MaxRandomPerMinute = new();
            public readonly List<int> MaxTotalPerMinute = new();
            public int Extinguished;
            public int IgnitionsWhileTotalAtCap;   // 번진 불까지 합하면 상한 이상인데 새 무작위 불이 난 횟수(옛 규칙이면 0)
            public bool RandomOverCap;

            /// <summary>새 불이 0건인 분이 가장 길게 이어진 길이.</summary>
            public int LongestZeroRun()
            {
                int best = 0, run = 0;
                foreach (int n in NewPerMinute) { run = n == 0 ? run + 1 : 0; best = Mathf.Max(best, run); }
                return best;
            }
        }

        /// <summary>실행기 10 시나리오 — 불 A(세기 6) · 바로 옆 블록 불 B(세기 40) · 소방차 3대가 A로(commandTrucks가 참일 때만).</summary>
        private static GameSession NewScenario10Session(SimConfig config, ShopCatalog catalog, int seed, bool commandTrucks)
        {
            var session = new GameSession(config, catalog, seed, stationStorage: true, cityFires: true);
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
            Building a = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, hq) is >= 14f and <= 36f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
            Building bFire = a == null ? null : fires.All.Where(b => b != a && b.CanIgnite && b.Height == BuildingHeight.Low && fires.BlockOf(b.Id) != fires.BlockOf(a.Id) &&
                    BuildingFires.DistanceTo(b, a.Center) is >= 4f and <= 6.5f).OrderBy(b => BuildingFires.DistanceTo(b, a.Center)).FirstOrDefault();
            if (a != null) { fires.IgniteForTest(a); fires.SetIntensityForTest(a, 6f); }
            if (bFire != null) { fires.IgniteForTest(bFire); fires.SetIntensityForTest(bFire, 40f); }
            if (commandTrucks && a != null)
            {
                var group = units.Trucks.Take(3).ToList();
                units.SelectInBox(u => group.Contains(u as FireTruck));
                units.CommandAt(session.Grid, a.Footprint.position, useRoads: true);
            }
            return session;
        }

        /// <summary>
        /// 한 조건 · 한 시드를 1배속 실제 minutes분 돌린다. extinguishPolicy가 참이면 실행기처럼 소방차가 일하고 + 「타는 사건이 20게임분 되면 끈다」.
        /// 거짓이면 아무도 안 끈다 — 소방차는 차고에 둔 채 명령하지 않는다(꺼진 건물 수를 같이 찍어 정말 아무도 안 껐는지 본다).
        /// </summary>
        private static CapRun MeasureCap(SimConfig config, ShopCatalog catalog, int scenario, int seed, bool extinguishPolicy, int minutes)
        {
            GameSession session;
            if (scenario == 9)
            {
                if (extinguishPolicy) session = NewScenarioSession(config, catalog, seed, Scenario09PreFires, out _);
                else
                {
                    // 09와 같은 불 자리 · 명령 없이.
                    session = new GameSession(config, catalog, seed, stationStorage: true, cityFires: true);
                    session.Grid.Quiet = true;
                    BuildingFires f = session.Buildings;
                    f.ScheduleFirstFire(-1f);
                    session.Mission.Season.ImportState(Season.Fire, 4, 0f);
                    session.SyncShopYear();
                    session.RebuildForNewFire();
                    Vector2 hq = (Vector2)session.Units.Station.Cell + Vector2.one * .5f;
                    var picked = new List<Building>();
                    foreach (Building b in f.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, hq) is >= 14f and <= 50f).OrderBy(b => Vector2.Distance(b.Center, hq)))
                    {
                        if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 16f || f.BlockOf(p.Id) == f.BlockOf(b.Id))) continue;
                        picked.Add(b);
                        if (picked.Count == Scenario09PreFires) break;
                    }
                    float[] stages = { 40f, 25f };
                    for (int i = 0; i < picked.Count; i++) { f.IgniteForTest(picked[i]); f.SetIntensityForTest(picked[i], stages[i]); }
                }
            }
            else session = NewScenario10Session(config, catalog, seed, extinguishPolicy);

            if (!extinguishPolicy)
                // 「아무도 안 끈다」 — 소방차를 지도 귀퉁이(숲)로 옮기고 거기를 담당 자리로(자동 추격 반경 밖이라 도시 불에 안 간다).
                foreach (FireTruck truck in session.Units.Trucks)
                {
                    truck.TeleportForTest(new Vector2(2.5f, 2.5f));
                    truck.SetAnchorForTest(new Vector2(2.5f, 2.5f));
                }
            var run = new CapRun();
            using (session)
            {
                BuildingFires fires = session.Buildings;
                float minuteGame = 60f * config.PlaybackRate * config.FireTimeScale / 60f;
                float tickMinutes = config.TickInterval * config.FireTimeScale / 60f;
                int ticksPerMinute = Mathf.RoundToInt(minuteGame / tickMinutes);
                int extinguishedAtStart = fires.TotalExtinguished;
                int lastRandom = fires.RandomIgnitions, lastSpread = fires.SpreadIgnitions, ticks = 0;
                int cap = config.BuildingFireMaxBurning;
                for (int m = 0; m < minutes; m++)
                {
                    int maxRandom = 0, maxTotal = 0;
                    for (int t = 0; t < ticksPerMinute; t++)
                    {
                        int totalBefore = fires.BurningCount, randomBefore = fires.RandomIgnitions;
                        session.Advance(config.TickInterval, publishReceipt: () => { });
                        ticks++;
                        if (fires.RandomIgnitions > randomBefore && totalBefore >= cap) run.IgnitionsWhileTotalAtCap++;
                        maxRandom = Mathf.Max(maxRandom, fires.RandomBurningCount);
                        maxTotal = Mathf.Max(maxTotal, fires.BurningCount);
                        if (fires.RandomBurningCount > cap) run.RandomOverCap = true;
                        if (extinguishPolicy && ticks % 10 == 0)
                            foreach (BuildingIncident incident in fires.ActiveIncidents.ToArray())
                                if (fires.ElapsedGameMinutes - incident.StartedGameMinute >= 20f)
                                    foreach (int id in incident.Buildings.ToArray())
                                        if (fires.All[id].IsBurning) fires.SetIntensityForTest(fires.All[id], 0f);
                    }
                    run.NewPerMinute.Add(fires.RandomIgnitions - lastRandom);
                    run.SpreadPerMinute.Add(fires.SpreadIgnitions - lastSpread);
                    run.MaxRandomPerMinute.Add(maxRandom);
                    run.MaxTotalPerMinute.Add(maxTotal);
                    lastRandom = fires.RandomIgnitions;
                    lastSpread = fires.SpreadIgnitions;
                }
                run.Extinguished = fires.TotalExtinguished - extinguishedAtStart;
            }
            return run;
        }

        private static bool CheckFireCapExcludesSpread(StringBuilder report)
        {
            var (config, catalog) = Assets();
            const int minutes = 10;
            bool ok = true;
            int cap = config.BuildingFireMaxBurning;
            report.AppendLine($"  상한 {cap}채 = 무작위로 새로 나서 아직 타는 건물만(번진 불 제외) · 최소 간격 {config.BuildingFireMinGapSeconds:F0}초 · 어느 60초 {config.BuildingFireMaxPerMinute}건.");
            report.AppendLine("  표: 분마다 「새 무작위 불 / 번짐 / 최대 무작위 타는 수 / 최대 전체 타는 수」");
            int totalAtCapIgnitions = 0;
            var noPolicyZeroRuns = new List<int>();
            foreach (int scenario in new[] { 9, 10 })
                foreach (bool policy in new[] { false, true })
                    foreach (int seed in new[] { 11, 22, 33 })
                    {
                        CapRun run = MeasureCap(config, catalog, scenario, seed, policy, minutes);
                        totalAtCapIgnitions += run.IgnitionsWhileTotalAtCap;
                        string label = policy ? "끄는 정책" : "아무도 안 끈다";
                        var cells = Enumerable.Range(0, minutes).Select(m => $"{run.NewPerMinute[m]}/{run.SpreadPerMinute[m]}/{run.MaxRandomPerMinute[m]}/{run.MaxTotalPerMinute[m]}");
                        report.AppendLine($"  {scenario:00} · {label} · 시드 {seed} | {string.Join(" | ", cells)} | 새 불 합 {run.NewPerMinute.Sum()} · 0건 최장 연속 {run.LongestZeroRun()}분 · 꺼진 건물 {run.Extinguished} · 전체가 상한 이상일 때 난 새 불 {run.IgnitionsWhileTotalAtCap}");
                        ok &= Expect(report, !run.RandomOverCap, $"{scenario:00} {label} 시드 {seed}: 무작위 불이 상한 {cap}채를 넘지 않는다");
                        if (!policy) ok &= Expect(report, run.Extinguished == 0, $"{scenario:00} {label} 시드 {seed}: 정말 아무도 안 껐다(꺼진 건물 {run.Extinguished})");
                        // 결정(2026-12-18 사람): 「새 불 0건 2분 연속 없음」은 끄는 정책에만 건다. 아무도 안 끄면 무작위 불 8채가 무너질 때까지(시작 세기 5 → 100 ·
                        // 100에서 30게임분 = 1배속 약 9.7분) 상한을 채워 새 불이 끊기는 것이 의도된 동작이다(상한 8 유지) — 그 조건은 정보로만 찍는다.
                        if (policy) ok &= Expect(report, run.LongestZeroRun() < 2, $"{scenario:00} {label} 시드 {seed}: 새 불 0건인 분이 연속 2분 이상 없다(최장 {run.LongestZeroRun()}분)");
                        else { noPolicyZeroRuns.Add(run.LongestZeroRun()); report.AppendLine($"  · {scenario:00} {label} 시드 {seed}: 새 불 0건 최장 {run.LongestZeroRun()}분(정보 — 의도된 동작 · 기준 없음)"); }
                    }
            ok &= Expect(report, totalAtCapIgnitions > 0, $"번진 불까지 합하면 상한 이상인 때도 새 무작위 불이 났다(합 {totalAtCapIgnitions}건 — 옛 규칙이면 0)");
            report.AppendLine($"  아무도 안 끄는 조건의 0건 최장 연속 {string.Join(" · ", noPolicyZeroRuns)}분 — 기준 없음(2026-12-18 결정 · 상한 8 유지).");
            return ok;
        }
    }
}
