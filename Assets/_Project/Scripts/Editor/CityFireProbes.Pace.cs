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
    /// 불 빈도 올리기(2026-12-17 · 브랜치 claude/fire-pace) ① — 새 건물 불이 쉴 새 없이 나는가.
    /// 세 시드 × 1배속 실제 시간 10분(= 게임 80분) 동안 <see cref="GameSession"/>을 게임과 같은 길로 돌려
    /// 발화 간격 · 첫 발화 시각 · 동시에 타는 건물 수를 잰다(여름 · 겨울). 그리고 같은 시드로 1년(여름 2,160 + 겨울 160게임분) 동안
    /// 들어온 포인트를 센다 — 바꾸기 전 · 후를 같은 검사로 대려고 <b>옛 · 새 규칙에 다 있는 API만</b> 쓴다(경제 수치는 안 바꿨다).
    /// 플레이어 대신 「타는 사건이 20게임분 되면 끈다」 정책을 쓴다(상한에 안 걸리는 발화 간격을 보려고).
    /// </summary>
    public static partial class CityFireProbes
    {
        private const float PaceTargetTolerance = .25f;

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Building Fire Pace")]
        public static void RunBuildingPace() => Run("건물 불 빈도(쉴 새 없이)", CheckBuildingPace);

        private sealed class PaceRun
        {
            public readonly List<float> IgnitionSeconds = new();   // 1배속 실제 시간(초)
            public int MaxBurning;
            public int MaxRandomBurning;   // 무작위로 난 불만(동시 상한이 세는 것 · 2026-12-18)
            public int Ignitions, SummerIgnitions, WinterIgnitions;
            public float Points;
            public float FirstSeconds = -1f;
            public int ActiveCapHits;
        }

        /// <summary>게임 분 → 1배속 실제 초.</summary>
        private static float RealSecondsOf(SimConfig config, float gameMinutes) =>
            gameMinutes * 60f / (config.FireTimeScale * config.PlaybackRate);

        /// <param name="winter">겨울부터 시작(여름을 건너뛴다)</param>
        /// <param name="gameMinutesToRun">돌릴 게임분</param>
        /// <param name="extinguishAfterGameMinutes">0 이하면 아무도 안 끈다</param>
        private static PaceRun MeasurePace(SimConfig config, ShopCatalog catalog, int seed, bool winter, float gameMinutesToRun,
            float extinguishAfterGameMinutes)
        {
            var run = new PaceRun();
            using var session = new GameSession(config, catalog, seed, cityFires: true);
            session.Grid.Quiet = true;
            if (winter)
            {
                session.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
                session.Advance(config.TickInterval, publishReceipt: () => { });
            }
            BuildingFires fires = session.Buildings;
            float startMinutes = fires.ElapsedGameMinutes;
            int lastIgnitions = fires.RandomIgnitions;
            int ticks = 0;
            float tickMinutes = config.TickInterval * config.FireTimeScale / 60f;
            int total = Mathf.CeilToInt(gameMinutesToRun / tickMinutes);
            for (int i = 0; i < total; i++)
            {
                session.Advance(config.TickInterval, publishReceipt: () => { });
                ticks++;
                int now = fires.RandomIgnitions;
                if (now > lastIgnitions)
                {
                    float seconds = RealSecondsOf(config, fires.ElapsedGameMinutes - startMinutes);
                    for (int k = lastIgnitions; k < now; k++) run.IgnitionSeconds.Add(seconds);
                    lastIgnitions = now;
                    if (run.FirstSeconds < 0f) run.FirstSeconds = seconds;
                    run.Ignitions = now;
                    if (session.Mission.Season.IsFireSeason) run.SummerIgnitions += now - run.SummerIgnitions - run.WinterIgnitions;
                    else run.WinterIgnitions += now - run.SummerIgnitions - run.WinterIgnitions;
                }
                run.MaxBurning = Mathf.Max(run.MaxBurning, fires.BurningCount);
                run.MaxRandomBurning = Mathf.Max(run.MaxRandomBurning, fires.RandomBurningCount);
                if (extinguishAfterGameMinutes > 0f && ticks % 10 == 0)
                    foreach (BuildingIncident incident in fires.ActiveIncidents.ToArray())
                        if (fires.ElapsedGameMinutes - incident.StartedGameMinute >= extinguishAfterGameMinutes)
                            foreach (int id in incident.Buildings.ToArray())
                                if (fires.All[id].IsBurning) fires.SetIntensityForTest(fires.All[id], 0f);
            }
            run.Points = session.Profile.LifetimePoints;
            return run;
        }

        /// <summary>발화 사이 최소 간격(초 · 1배속 실제).</summary>
        private static float MinGap(PaceRun run)
        {
            float min = float.MaxValue;
            for (int i = 1; i < run.IgnitionSeconds.Count; i++) min = Mathf.Min(min, run.IgnitionSeconds[i] - run.IgnitionSeconds[i - 1]);
            return min == float.MaxValue ? float.NaN : min;
        }

        /// <summary>어느 60초 창 안에든 든 발화의 최대 건수(창은 발화 시각에서 시작).</summary>
        private static int MaxPerSlidingMinute(PaceRun run)
        {
            int best = 0;
            for (int i = 0; i < run.IgnitionSeconds.Count; i++)
            {
                int count = 0;
                for (int j = i; j < run.IgnitionSeconds.Count && run.IgnitionSeconds[j] < run.IgnitionSeconds[i] + 60f - 1e-3f; j++) count++;
                best = Mathf.Max(best, count);
            }
            return best;
        }

        /// <summary>1분(60초) 칸마다 발화 건수 — 표용.</summary>
        private static string PerMinute(PaceRun run, int minutes) =>
            string.Join(" ", Enumerable.Range(0, minutes).Select(m => run.IgnitionSeconds.Count(t => t >= m * 60f && t < (m + 1) * 60f)));

        private static string Intervals(PaceRun run)
        {
            if (run.IgnitionSeconds.Count < 2) return "-";
            float sum = 0f;
            for (int i = 1; i < run.IgnitionSeconds.Count; i++) sum += run.IgnitionSeconds[i] - run.IgnitionSeconds[i - 1];
            return $"{sum / (run.IgnitionSeconds.Count - 1):F1}";
        }

        private static float MeanInterval(PaceRun run)
        {
            if (run.IgnitionSeconds.Count < 2) return float.NaN;
            return (run.IgnitionSeconds[^1] - run.IgnitionSeconds[0]) / (run.IgnitionSeconds.Count - 1);
        }

        private static bool CheckBuildingPace(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            int[] seeds = { 11, 22, 33 };
            float tenMinutes = 600f * config.PlaybackRate * config.FireTimeScale / 60f;   // 1배속 실제 10분 = 게임 80분
            report.AppendLine($"  조건: 시드 {string.Join("·", seeds)} × 1배속 실제 10분(게임 {tenMinutes:F0}분) · 플레이어 대신 「타는 사건이 20게임분 되면 끈다」");
            report.AppendLine("  시드 | 계절 | 발화 건수 | 첫 발화(초) | 평균 간격(초) | 최소 간격(초) | 어느 60초든 최대 건수 | 최대 동시 타는 건물 | 분당 건수(1~10분)");

            var summer = new List<PaceRun>();
            var winter = new List<PaceRun>();
            foreach (int seed in seeds)
            {
                PaceRun s = MeasurePace(config, catalog, seed, false, tenMinutes, 20f);
                PaceRun w = MeasurePace(config, catalog, seed, true, tenMinutes, 20f);
                summer.Add(s);
                winter.Add(w);
                report.AppendLine($"  {seed,4} | 여름 | {s.IgnitionSeconds.Count,3} | {s.FirstSeconds,6:F1} | {Intervals(s),6} | {MinGap(s),5:F1} | {MaxPerSlidingMinute(s)} | {s.MaxBurning} | {PerMinute(s, 10)}");
                report.AppendLine($"  {seed,4} | 겨울 | {w.IgnitionSeconds.Count,3} | {w.FirstSeconds,6:F1} | {Intervals(w),6} | {MinGap(w),5:F1} | {MaxPerSlidingMinute(w)} | {w.MaxBurning} | {PerMinute(w, 10)}");
            }
            float summerMean = summer.Where(r => !float.IsNaN(MeanInterval(r))).Select(MeanInterval).DefaultIfEmpty(float.NaN).Average();
            float winterMean = winter.Where(r => !float.IsNaN(MeanInterval(r))).Select(MeanInterval).DefaultIfEmpty(float.NaN).Average();
            report.AppendLine($"  평균: 여름 {summerMean:F1}초 · 겨울 {winterMean:F1}초 (목표 20초 · 40초 ±{PaceTargetTolerance:P0})");

            // 아무도 안 끄면 — 동시에 타는 건물이 상한(12)을 넘지 않는다(번짐은 상한과 무관 → 번짐을 끈 사본으로 본다).
            SimConfig quiet = UnityEngine.Object.Instantiate(config);
            try
            {
                var tweak = new SerializedObject(quiet);
                tweak.FindProperty("buildingSpreadChancePerGameMinute").floatValue = 0f;
                tweak.ApplyModifiedPropertiesWithoutUndo();
                var idle = seeds.Select(seed => MeasurePace(quiet, catalog, seed, false, tenMinutes * 2f, 0f)).ToList();
                report.AppendLine($"  아무도 안 끈다(번짐 끔 · 실제 20분): 최대 동시 타는 건물 {string.Join(" · ", idle.Select(r => r.MaxBurning))}");
                int cap = config.BuildingFireMaxBurning;
                ok &= Expect(report, idle.All(r => r.MaxBurning <= cap), $"아무도 안 끄면 동시에 타는 건물이 {cap}채를 넘지 않는다");
                ok &= Expect(report, idle.All(r => r.MaxBurning >= cap), $"상한까지 찬다({cap}채)");
                ok &= Expect(report, idle.All(r => MinGap(r) >= config.BuildingFireMinGapSeconds - .2f), $"보류가 풀려도 발화 사이 최소 {config.BuildingFireMinGapSeconds:F0}초 (실측 {string.Join(" · ", idle.Select(r => MinGap(r).ToString("F1")))})");
            }
            finally { UnityEngine.Object.DestroyImmediate(quiet); }

            ok &= Expect(report, summer.All(r => r.FirstSeconds >= 0f && r.FirstSeconds <= 60f), "새 게임 첫 건물 불이 60초 안에 난다");
            ok &= Expect(report, Mathf.Abs(summerMean - 20f) <= 20f * PaceTargetTolerance, $"여름 평균 발화 간격 {summerMean:F1}초 (20초 ±25%)");
            ok &= Expect(report, Mathf.Abs(winterMean - 40f) <= 40f * PaceTargetTolerance, $"겨울 평균 발화 간격 {winterMean:F1}초 (40초 ±25%)");
            ok &= Expect(report, summer.Concat(winter).All(r => r.MaxRandomBurning <= config.BuildingFireMaxBurning), $"끄는 플레이어 앞에서도 무작위로 난 불은 동시 {config.BuildingFireMaxBurning}채 이하(번진 불은 상한 밖 · 2026-12-18) — 실측 무작위 {string.Join(" · ", summer.Concat(winter).Select(r => r.MaxRandomBurning))} · 전체 {string.Join(" · ", summer.Concat(winter).Select(r => r.MaxBurning))}");
            ok &= Expect(report, summer.Concat(winter).All(r => MinGap(r) >= config.BuildingFireMinGapSeconds - .2f), $"발화 사이 최소 간격 {config.BuildingFireMinGapSeconds:F0}초 이상");
            ok &= Expect(report, summer.Concat(winter).All(r => MaxPerSlidingMinute(r) <= config.BuildingFireMaxPerMinute), $"어느 60초에도 {config.BuildingFireMaxPerMinute}건 이하(4건 이상 없음)");

            // 1년 동안 들어오는 돈 — 같은 시드 · 경제 수치 그대로(바뀐 것은 발화 빈도뿐).
            float yearMinutes = config.SummerGameMinutes + config.WinterGameMinutes;
            report.AppendLine($"  1년({yearMinutes:F0}게임분 = 1배속 {RealSecondsOf(config, yearMinutes) / 60f:F0}분) 동안 들어온 포인트 · 건물 불 (같은 시드 · 20게임분에 끈다):");
            foreach (int seed in seeds)
            {
                PaceRun year = MeasurePace(config, catalog, seed, false, yearMinutes, 20f);
                report.AppendLine($"    시드 {seed}: 포인트 {year.Points:N0} · 건물 불 {year.IgnitionSeconds.Count}건(여름 {year.SummerIgnitions} · 겨울 {year.WinterIgnitions})");
            }
            return ok;
        }
    }
}
