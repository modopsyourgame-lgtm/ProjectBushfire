using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 소화 규칙(물 → 강도 → 확산) 측정 — <b>개편 전후를 같은 코드로 나란히 낸다.</b>
    ///
    /// 사람이 놀아 보고 「불이 너무 안 꺼진다 · 줄어드는 게 안 보인다 · 항공기가 특히 그렇다」고 했다. 이 측정은 그 체감을
    /// 숫자로 옮긴다 — 밸런스 판정이 아니라 <b>기능·체감 지표</b>다(「밸런스 재조정은 하지 마라」).
    ///
    /// 조건: 게임 지도(애셋 시드 12345) · 발화 시드 12개(30001~) · 연차 1 · 3 · 5. 연차 5는 「스쿠퍼 확인 편성」
    /// (<see cref="ScooperProbes.CheckFleet"/> — 소방차 6 · 대원 3 · 경헬 1 · 중형 1 · 대형 공중급수기 1 · 스쿠퍼 1), 연차 1 · 3은
    /// 벤치 표준 편성(<see cref="SeasonFleet"/>). 명령은 벤치 정책 그대로다(첫 명령 즉시 · 소방차 10게임분 재명령 ·
    /// 항공 5게임분 · 고정익 선 · 이탈 빠름15). 방치 그림자는 끈다(점수 자를 안 쓰고 판당 십수 초가 든다).
    ///
    /// 재는 것
    ///   ① 소방차 살수 중 극한 목표 비율(틱 · 물) — 목표 셀의 <b>물이 닿기 전</b> 등급(<c>FireTruck.LastSprayGrade</c>)
    ///   ② 항공 투하 한 번이 낸 일 — 받은 연소 셀 · 끈 셀 · 등급이 내려간 셀 · 필요량 대비 투하량 · 강도 감소
    ///   ③ 판 진행 곡선 — 게임분 구간마다 「분당 새로 붙는 셀」 대 「분당 꺼지는 셀」
    ///   ④ 판 제한 안에 모든 화재가 통제된 판 수
    ///
    /// 개편 전 숫자는 0단계 커밋(<c>04c8d36</c>)에서 이 프로브로 쟀고, 후 숫자는 같은 프로브로 쟀다 — 읽는 값은
    /// 공개 질의(<c>FireGrid.AerialLog</c> · <c>RemainingWaterLitres</c> · <c>FireTruck.LastSprayGrade</c>)뿐이다.
    /// 다만 <c>RemainingWaterLitres</c>의 <b>뜻이 규칙과 함께 바뀌었다</b>(옛: 그 등급을 한 번에 끄는 물 · 극한은 0 /
    /// 새: 사다리 바닥까지의 총량). 그래서 ②는 「필요량 대비」를 두 모집단으로 낸다 — 전체와 「투하 직전 극한이 아니던 셀」(옛 규칙의
    /// 모집단 — 옛 규칙에서는 두 값이 같았다). 후 측정은 두 번 낸다: 출하 설정 그대로(이동 속도 0.5)와 속도 1.0 고정(소화 규칙 효과만).
    /// </summary>
    public static partial class SimBench
    {
        private const int ExtinguishSeedFirst = 30001;
        private const int ExtinguishSeedCount = 12;
        private static readonly int[] ExtinguishYears = { 1, 3, 5 };

        /// <summary>판 진행 곡선의 게임분 구간. 뒤로 갈수록 드문 판만 남으므로 구간을 넓힌다.</summary>
        private static readonly int[] ExtinguishBuckets = { 0, 5, 10, 20, 30, 45, 60, 90, 120, 180, 240, 360, 500 };

        private const int ExtinguishMinutes = 500;

        /// <summary>한 판의 표본. 워커 스레드에서 채우므로 Unity API를 안 쓴다.</summary>
        private sealed class ExtinguishRun
        {
            public int year, seed;
            public ScoreParts parts;

            // 곡선 — 게임분 1분 단위
            public readonly int[] ignited = new int[ExtinguishMinutes];
            public readonly int[] suppressed = new int[ExtinguishMinutes];
            public readonly int[] burntOut = new int[ExtinguishMinutes];
            public readonly long[] burningSum = new long[ExtinguishMinutes];
            public readonly int[] ticks = new int[ExtinguishMinutes];

            // 소방차 직접공격
            public int sprayTicks, sprayExtremeTicks;
            public double sprayLitres, sprayExtremeLitres;

            // 항공
            public List<FireGrid.AerialRecord> aerial = new();

            private int lastIgnitions, lastSuppressed, lastBurnt;
            private readonly Dictionary<Units.FireTruck, float> lastWater = new();

            public void Sample(FireGrid grid, Units.UnitManager units, float minutes)
            {
                int m = Mathf.Clamp((int)minutes, 0, ExtinguishMinutes - 1);

                int ignitions = grid.TotalIgnitions, suppressedNow = grid.SuppressedCount, burnt = grid.BurntCount;
                ignited[m] += ignitions - lastIgnitions;
                suppressed[m] += suppressedNow - lastSuppressed;
                burntOut[m] += burnt - lastBurnt;
                lastIgnitions = ignitions; lastSuppressed = suppressedNow; lastBurnt = burnt;

                burningSum[m] += grid.BurningCount;
                ticks[m]++;

                foreach (Units.FireTruck truck in units.Trucks)
                {
                    lastWater.TryGetValue(truck, out float was);
                    float used = truck.TotalWaterUsed - was;
                    lastWater[truck] = truck.TotalWaterUsed;

                    if (truck.Lost || truck.IndirectMode || !truck.SprayedThisTick) continue;

                    bool extreme = truck.SprayingExtremeTarget;
                    sprayTicks++;
                    sprayLitres += used;
                    if (extreme) { sprayExtremeTicks++; sprayExtremeLitres += used; }
                }
            }

            public void Finish(FireGrid grid, Units.UnitManager units)
            {
                aerial = new List<FireGrid.AerialRecord>(grid.AerialLog);
            }

            public bool AllControlled => parts.firesTotal > 0 && parts.firesControlled >= parts.firesTotal;
        }

        /// <summary>한 번의 투하(헬기 1회 · 선 살수 1회)를 합친 값.</summary>
        private struct ExtinguishDrop
        {
            public bool line;
            public float litres;
            public int targets, extinguished, steppedDown, extremeTargets;
            public float need, litresOnNeed, needNonExtreme, litresOnNonExtreme, intensityBefore, intensityAfter;
        }

        /// <summary>
        /// 헬기는 투하 호출별로 센다. 선 살수는 불에 닿은 기록을 2 시뮬초 간격으로 묶어 통과 횟수를 추정한다.
        /// 같은 시간대에 다른 기체가 일하거나 불 사이에 긴 공백이 있으면 실제 통과 횟수와 다를 수 있다.
        /// </summary>
        private static List<ExtinguishDrop> GroupDrops(IReadOnlyList<FireGrid.AerialRecord> log)
        {
            var drops = new List<ExtinguishDrop>();
            float lastLineTime = float.NegativeInfinity;
            ExtinguishDrop open = default;
            bool hasOpen = false;

            foreach (FireGrid.AerialRecord r in log.OrderBy(x => x.simTime))
            {
                if (!r.line)
                {
                    drops.Add(Merge(default, r, false));
                    continue;
                }

                if (!hasOpen || r.simTime - lastLineTime > 2f)
                {
                    if (hasOpen) drops.Add(open);
                    open = default;
                    hasOpen = true;
                }

                open = Merge(open, r, true);
                lastLineTime = r.simTime;
            }

            if (hasOpen) drops.Add(open);
            return drops;

            static ExtinguishDrop Merge(ExtinguishDrop d, FireGrid.AerialRecord r, bool isLine)
            {
                d.line = isLine;
                d.litres += r.litres;
                d.targets += r.targets;
                d.extinguished += r.extinguished;
                d.steppedDown += r.steppedDown;
                d.extremeTargets += r.extremeTargets;
                d.need += r.needLitres;
                d.litresOnNeed += r.litresOnNeed;
                d.needNonExtreme += r.needLitresNonExtreme;
                d.litresOnNonExtreme += r.litresOnNonExtreme;
                d.intensityBefore += r.intensityBefore;
                d.intensityAfter += r.intensityAfter;
                return d;
            }
        }

        private static bool ExTryTweak(SerializedObject so, string name, float value)
        {
            SerializedProperty property = so.FindProperty(name);
            if (property == null) return false;
            property.floatValue = value;
            return true;
        }

        /// <summary>
        /// 한 연차의 12판. 설정은 메인 스레드에서 먼저 다 만들고(애셋 · SerializedObject) 판은 병렬로 돈다.
        /// </summary>
        private static ExtinguishRun[] RunExtinguishYear(int year, Game.ShopCatalog catalog, float? speedPin, float? extremeStep,
                                                       bool captureDetails = true)
        {
            int mission = SeasonFleet.MissionEquivalentOf(year);
            int count = ExtinguishSeedCount;
            var runs = new ExtinguishRun[count];
            var configs = new SimConfig[count];
            var profiles = new Game.PlayerProfile[count];

            for (int k = 0; k < count; k++)
            {
                // 통제 판 수만 확인할 때는 환경 변수로 이동 배율을 고정하는 벤치 설정을 거치지 않는다.
                SimConfig config = captureDetails ? BuildScoringConfig(-1) : ScooperProbes.LoadConfig(globalSpeed: null);
                var so = new SerializedObject(config);
                so.FindProperty("revenueTimeScaleFraction").floatValue = 0f;   // 방치 그림자 끔
                // 핀이 안 먹으면(필드 이름이 다르면) 조용히 0.5로 돌아 「속도 고정 1.0」 열이 거짓이 된다 — 크게 실패한다.
                if (speedPin.HasValue && !ExTryTweak(so, "globalSpeedMultiplier", speedPin.Value))
                    throw new System.InvalidOperationException("globalSpeedMultiplier 필드를 못 찾았다 — 속도 핀이 안 걸린다.");

                if (extremeStep.HasValue && !ExTryTweak(so, "suppressionWaterExtreme", extremeStep.Value))
                    throw new System.InvalidOperationException("suppressionWaterExtreme 필드를 못 찾았다 — 극한 한 칸 핀이 안 걸린다.");

                so.ApplyModifiedPropertiesWithoutUndo();

                configs[k] = config;
                profiles[k] = year == 5 ? ScooperProbes.BuildCheckProfile(catalog)
                                        : SeasonFleet.ProfileForYear(catalog, year);
                runs[k] = new ExtinguishRun { year = year, seed = ExtinguishSeedFirst + k };
            }

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = Mathf.Clamp(System.Environment.ProcessorCount - 2, 1, 8),
            };

            System.Exception failure = null;
            System.Threading.Tasks.Parallel.For(0, count, options, k =>
            {
                try
                {
                    ExtinguishRun run = runs[k];
                    run.parts = RunMissionWith(configs[k], run.seed, mission, 0, profiles[k],
                                               orderLines: true, evacMargin: EvacFastMargin,
                                               prepare: captureDetails ? grid => grid.RecordAerial = true : null,
                                               tickProbe: captureDetails ? run.Sample : null,
                                               crewProbe: captureDetails ? run.Finish : null);
                }
                catch (System.Exception e)
                {
                    System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                }
            });

            if (failure != null) throw failure;

            for (int k = 0; k < count; k++) Object.DestroyImmediate(configs[k]);
            return runs;
        }

        /// <summary>소화 개편 보고와 같은 조건에서 연차 1·5의 통제 판 수만 확인한다.</summary>
        [MenuItem("Tools/ProjectBushfire/Probe Extinguish Control Count")]
        public static void RunExtinguishControlCheck()
        {
            QuietLogs();
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) throw new System.InvalidOperationException("통제 판 수 검사에 필요한 ShopCatalog를 찾지 못했다.");

            Debug.Log($"[통제 판 수] 게임 지도 · 발화 시드 {ExtinguishSeedFirst}~{ExtinguishSeedFirst + ExtinguishSeedCount - 1} · 출하 이동 배율");
            foreach (int year in new[] { 1, 5 })
            {
                ExtinguishRun[] runs = RunExtinguishYear(year, catalog, null, null, captureDetails: false);
                int controlled = runs.Count(run => run.AllControlled);
                string missed = string.Join(", ", runs.Where(run => !run.AllControlled).Select(run => run.seed));
                Debug.Log($"[통제 판 수] 연차 {year} {controlled}/{runs.Length} · 미통제 시드 {(missed.Length == 0 ? "없음" : missed)}");
            }
        }

        [MenuItem("Tools/ProjectBushfire/Measure Extinguish (as shipped)")]
        public static void RunExtinguishMeasure() => MeasureExtinguish(null, "기본 설정 그대로");

        /// <summary>유닛 속도 전역 배율을 1로 고정해 소화 규칙 효과만 본다(배율이 없는 코드에서는 아무것도 안 한다).</summary>
        [MenuItem("Tools/ProjectBushfire/Measure Extinguish (speed pinned 1.0)")]
        public static void RunExtinguishMeasureSpeed1() => MeasureExtinguish(1f, "유닛 속도 전역 배율 1.0 고정");

        /// <summary>
        /// 극한 한 칸을 환경변수 <c>EXTINGUISH_EXTREME_STEP</c>로 덮어(출하 설정 그대로의 이동 속도) 잰다 — 손잡이 감도 참고용.
        /// 환경변수에 유효한 양수를 지정해야 한다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Extinguish (extreme step from env)")]
        public static void RunExtinguishMeasureExtremeStep()
        {
            string value = System.Environment.GetEnvironmentVariable("EXTINGUISH_EXTREME_STEP");
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float step) ||
                !float.IsFinite(step) || step <= 0f)
                throw new System.ArgumentException("EXTINGUISH_EXTREME_STEP에 유효한 양수를 지정하세요.");

            MeasureExtinguish(null, $"극한 한 칸 = {step:G} (참고 — 이동 속도는 출하 그대로)", step);
        }

        private static void MeasureExtinguish(float? speedPin, string label, float? extremeStep = null)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[소화 측정] ShopCatalog를 찾지 못했다."); return; }

            var report = new StringBuilder();
            report.AppendLine($"[소화 측정] 게임 지도(12345) · 발화 시드 {ExtinguishSeedFirst}~{ExtinguishSeedFirst + ExtinguishSeedCount - 1} · {label}");
            report.AppendLine("  명령 = 벤치 정책(첫 명령 즉시 · 소방차 10분 · 항공 5분 · 고정익 선 · 이탈 빠름15) · 방치 그림자 끔 · 판 제한 안에서 끝까지");
            report.AppendLine();

            var all = new Dictionary<int, ExtinguishRun[]>();
            foreach (int year in ExtinguishYears)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                all[year] = RunExtinguishYear(year, catalog, speedPin, extremeStep);
                Debug.Log($"[소화 측정] 연차 {year} {ExtinguishSeedCount}판 끝 — {watch.Elapsed.TotalSeconds:F0}초");
            }

            AppendExtinguishControl(report, all);
            AppendExtinguishSprays(report, all);
            AppendExtinguishDrops(report, all);
            AppendExtinguishCurves(report, all);
            AppendExtinguishRaw(report, all);

            Debug.Log(report.ToString());
        }

        private static string ExFmt(double v, string format = "F1") => v.ToString(format, CultureInfo.InvariantCulture);

        private static double ExMean(IEnumerable<double> values)
        {
            double sum = 0; int n = 0;
            foreach (double v in values) { sum += v; n++; }
            return n == 0 ? 0 : sum / n;
        }

        private static void AppendExtinguishControl(StringBuilder report, Dictionary<int, ExtinguishRun[]> all)
        {
            report.AppendLine("── ④ 판 제한 안에 모든 화재가 통제된 판 ──");
            report.AppendLine("  연차   통제된 판   통제까지(분 · 통제된 판 평균)   화재 건수 평균   소실 셀 평균   진화(Suppressed) 셀 평균   판 길이 평균(분)");
            foreach (int year in ExtinguishYears)
            {
                ExtinguishRun[] runs = all[year];
                int controlled = runs.Count(r => r.AllControlled);
                var controlledMinutes = runs.Where(r => r.AllControlled).Select(r => (double)r.parts.controlGameMinutes).ToList();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}   {1,3}/{2,-3}      {3,8}                       {4,6:F1}          {5,8:F0}        {6,10:F0}                {7,8:F0}",
                    year, controlled, runs.Length,
                    controlledMinutes.Count > 0 ? ExFmt(ExMean(controlledMinutes)) : "-",
                    ExMean(runs.Select(r => (double)r.parts.firesTotal)),
                    ExMean(runs.Select(r => (double)r.parts.lostCells)),
                    ExMean(runs.Select(r => (double)r.parts.suppressedCells)),
                    ExMean(runs.Select(r => (double)r.parts.gameMinutes))));
            }
            report.AppendLine();
        }

        private static void AppendExtinguishSprays(StringBuilder report, Dictionary<int, ExtinguishRun[]> all)
        {
            report.AppendLine("── ① 소방차 직접 살수 중 극한 셀에 쓴 비율 (목표 셀의 물이 닿기 전 등급 기준 · 12판 합) ──");
            report.AppendLine("  연차   살수 틱     극한 목표 틱   극한 비율(틱)   물 합(L)    극한 목표 물(L)   극한 비율(물)");
            foreach (int year in ExtinguishYears)
            {
                ExtinguishRun[] runs = all[year];
                long ticks = runs.Sum(r => (long)r.sprayTicks), extremeTicks = runs.Sum(r => (long)r.sprayExtremeTicks);
                double litres = runs.Sum(r => r.sprayLitres), extremeLitres = runs.Sum(r => r.sprayExtremeLitres);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}   {1,8}   {2,10}      {3,7:F1}%      {4,9:F0}   {5,12:F0}        {6,7:F1}%",
                    year, ticks, extremeTicks, ticks > 0 ? 100.0 * extremeTicks / ticks : 0,
                    litres, extremeLitres, litres > 0 ? 100.0 * extremeLitres / litres : 0));
            }
            report.AppendLine();
        }

        private static void AppendExtinguishDrops(StringBuilder report, Dictionary<int, ExtinguishRun[]> all)
        {
            report.AppendLine("── ② 항공기 투하 기록당 효과 (헬기 투하 시도 / 선 살수는 불에 닿은 통과 묶음 추정) ──");
            report.AppendLine("  필요량 대비 = 끌 수 있는 상태였던 셀이 받은 물 ÷ 그 셀들의 남은 필요 물(끄는 데 드는 총량). 강도 감소 = 받은 셀 강도 합이 줄어든 비율.");
            report.AppendLine("  (극한 제외) = 투하 직전 극한이 아니던 셀만 — 옛 규칙의 「필요량 대비」와 같은 모집단이다. 옛 규칙에서는 극한 셀의 필요 물이 0이라 (전체)와 (극한 제외)가 같았다.");
            report.AppendLine("  연차   종류          기록 수   받은 연소 셀   끈 셀   등급 내림 셀   극한 셀   필요량 대비(전체)   (극한 제외)   강도 감소   받은 물(L)");

            foreach (int year in ExtinguishYears)
            {
                var drops = new List<ExtinguishDrop>();
                foreach (ExtinguishRun run in all[year]) drops.AddRange(GroupDrops(run.aerial));
                if (drops.Count == 0)
                {
                    report.AppendLine($"  {year,4}   (투하 없음 — 이 편성에는 항공기가 없다)");
                    continue;
                }

                foreach ((string name, System.Func<ExtinguishDrop, bool> pick) in new (string, System.Func<ExtinguishDrop, bool>)[]
                         {
                             ("경헬기      ", d => !d.line && d.litres <= 1500f),
                             ("중형 헬기   ", d => !d.line && d.litres > 1500f),
                             ("선(대형·스쿠퍼)", d => d.line),
                         })
                {
                    List<ExtinguishDrop> group = drops.Where(pick).ToList();
                    if (group.Count == 0) continue;

                    double need = group.Sum(d => (double)d.need), onNeed = group.Sum(d => (double)d.litresOnNeed);
                    double needNx = group.Sum(d => (double)d.needNonExtreme), onNx = group.Sum(d => (double)d.litresOnNonExtreme);
                    double before = group.Sum(d => (double)d.intensityBefore), after = group.Sum(d => (double)d.intensityAfter);
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4}   {1}  {2,5}    {3,9:F1}      {4,6:F2}   {5,8:F2}       {6,6:F2}   {7,12:F1}%      {8,9:F1}%    {9,7:F1}%   {10,8:F0}",
                        year, name, group.Count,
                        group.Average(d => (double)d.targets), group.Average(d => (double)d.extinguished),
                        group.Average(d => (double)d.steppedDown), group.Average(d => (double)d.extremeTargets),
                        need > 0 ? 100.0 * onNeed / need : 0,
                        needNx > 0 ? 100.0 * onNx / needNx : 0,
                        before > 0 ? 100.0 * (before - after) / before : 0,
                        group.Average(d => (double)d.litres)));
                }
            }
            report.AppendLine();
        }

        private static void AppendExtinguishCurves(StringBuilder report, Dictionary<int, ExtinguishRun[]> all)
        {
            report.AppendLine("── ③ 판 진행 곡선 — 구간별 분당 새로 붙는 셀 대 분당 꺼지는 셀 (12판 합산 · 활성인 판의 분만 센다) ──");
            report.AppendLine("  꺼지는 = 물로 진화됨(Suppressed)이 된 셀. 소진 = 다 타서 Burnt가 된 셀(참고).");

            foreach (int year in ExtinguishYears)
            {
                report.AppendLine($"  [연차 {year}]  구간(게임분)   활성 판-분   새로 붙는/분   꺼지는/분   소진/분   연소 중 셀(평균)");
                ExtinguishRun[] runs = all[year];

                for (int b = 0; b + 1 < ExtinguishBuckets.Length; b++)
                {
                    int from = ExtinguishBuckets[b], to = ExtinguishBuckets[b + 1];
                    double activeMinutes = 0, ign = 0, sup = 0, burnt = 0, burning = 0, ticks = 0;

                    foreach (ExtinguishRun run in runs)
                        for (int m = from; m < to && m < ExtinguishMinutes; m++)
                        {
                            if (run.ticks[m] == 0) continue;
                            activeMinutes++;
                            ign += run.ignited[m]; sup += run.suppressed[m]; burnt += run.burntOut[m];
                            burning += run.burningSum[m]; ticks += run.ticks[m];
                        }

                    if (activeMinutes == 0) continue;
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "          {0,3}~{1,-3}        {2,8:F0}       {3,8:F2}      {4,8:F3}    {5,7:F2}     {6,9:F1}",
                        from, to, activeMinutes, ign / activeMinutes, sup / activeMinutes, burnt / activeMinutes,
                        ticks > 0 ? burning / ticks : 0));
                }
            }

            report.AppendLine();
        }

        private static void AppendExtinguishRaw(StringBuilder report, Dictionary<int, ExtinguishRun[]> all)
        {
            report.AppendLine("── 원자료(판마다 한 줄) — 연차 · 시드 · 통제 · 통제분 · 소실 · 진화 · 소방차 살수 틱/극한 틱 · 투하 기록 수 ──");
            foreach (int year in ExtinguishYears)
                foreach (ExtinguishRun r in all[year])
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  [소화 원자료] 연차 {0} · 시드 {1} · 통제 {2}/{3} · {4:F1}분 · 소실 {5} · 진화 {6} · 살수 {7}/{8} · 투하기록 {9}",
                        r.year, r.seed, r.parts.firesControlled, r.parts.firesTotal, r.parts.controlGameMinutes,
                        r.parts.lostCells, r.parts.suppressedCells, r.sprayTicks, r.sprayExtremeTicks, r.aerial.Count));
        }
    }
}
