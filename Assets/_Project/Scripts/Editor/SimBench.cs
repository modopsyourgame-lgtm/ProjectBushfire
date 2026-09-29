using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 헤드리스 확산 벤치. 씬도 유닛도 없이 FireGrid만 돌려 지표를 뽑는다.
    ///
    /// 게임 애셋은 읽기만 한다 — SimConfig를 Instantiate로 복사한 뒤
    /// 그 사본에만 파라미터를 덮어쓰므로 프로젝트 파일이 바뀌지 않는다.
    ///
    ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.Run
    /// </summary>
    public static class SimBench
    {
        /// <summary>
        /// 벤치는 방치 그림자를 <b>그 자리에서</b> 돌린다 — 워커 8개가 이미 코어를 다 쓰고, 워커 안에서 또 Task를 띄우면
        /// 스레드 풀이 넘친다. 값은 비동기와 같다(결정론). 같은 불은 <see cref="NeglectShadow"/> 캐시가 한 번만 돌린다.
        /// </summary>
        static SimBench() { NeglectShadow.Synchronous = true; }

        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";

        /// <summary>
        /// 대형 화재가 실제로 나는 시드. 미션 11 조건에서 완주 시 소실 5,000셀 이상이다.
        ///
        /// 규모 계수는 미션 번호로 올라가지만 화재가 실제로 커지는지는 시드가 정한다 —
        /// 무작위 5개를 뽑으면 3개는 규모 2.5에서도 소실 0으로 끝난다. 그런 시드로
        /// 방화선·불도저·항공기를 검증하면 도구가 나쁜 것인지 불이 안 큰 것인지 못 가린다.
        ///
        /// 대형 화재는 판간 편차가 커서(소실 9,600~27,800) 한두 개로 비교하면 결론이
        /// 뒤집힌다. 최소 5개를 쓰고 중앙값으로 읽을 것.
        ///
        /// RunSeedScreenBench로 다시 뽑을 수 있다. 확산 파라미터를 건드리면 다시 뽑아야 한다.
        ///
        /// [A/B 비교 주의] 비화는 연소 셀마다 난수를 뽑으므로, 한쪽 조건이 셀 하나만
        /// 바꿔도 난수 흐름이 갈라져 화재 전개가 통째로 달라진다. 화선 유지 벤치 첫
        /// 측정에서 소방차가 있는 쪽이 오히려 16% 나쁘게 나온 것이 그 때문이었다 —
        /// 감쇠 효과가 아니라 난수 차이를 재고 있었다.
        ///
        /// 유닛 행동을 바꾸는 조건을 비교하려면 둘 중 하나를 해야 한다:
        ///   통제 실험이면 비화를 끈다(RunHoldBench가 그렇게 한다).
        ///   판 전체를 돌린다면 이 시드 목록의 중앙값으로 읽는다(진행벤치·후퇴벤치).
        /// 점수 계수만 바꾸는 비교(단가·기여도 기준)는 시뮬에 영향이 없어 안전하다.
        /// </summary>
        private static readonly int[] LargeFireSeeds =
            { 555, 5, 42, 49, 41, 19, 20, 33, 52, 17, 56, 57 };
        private const string FuelDir = "Assets/_Project/Data/Fuel";

        /// <summary>한 번의 측정 결과.</summary>
        private struct Result
        {
            public float baseHeat, dissipation, windSpeed, crosswind;
            public float instantSpread, macroSpread, smoothedSpread;
            public float lbr, meanIntensity, maxIntensity;
            public int burning, burnt, radiusCells;
        }

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Sim Bench")]
        public static void Run()
        {
            var results = new List<Result>();

            // 확정 후보: baseHeat 3.8 (무풍 국소평활 0.97 ≈ 목표 0.94),
            //            측면 배율 0.25 (풍속 100에서 LBR 5.33 ≈ 목표 5).
            // 세 풍속에서 함께 검증한다.
            // 체감 속도를 올리되 물리는 유지한다: baseHeat와 FireTimeScale을 같은 배수로 올리면
            // 시뮬 시간당 확산만 빨라지고 실제 r과 강도는 그대로다.
            // 소산률도 같이 올려야 축적/소산 비가 유지되어 LBR이 안 깨진다.
            // 확정값 검증. FireTimeScale 24가 적용된 애셋을 읽으므로 강도가 실값으로 나온다.
            foreach (float wind in new[] { 0f, 50f, 100f })
                results.Add(Measure(8f, 0.008f, wind, 0.25f, seconds: 300f));

            WriteCsv(results);
            LogTable(results);

            RunSuppressionSweep();
        }

        /// <summary>
        /// 소방차를 실제로 돌려 <b>"몇 분에 <u>명령</u>하면 잡히는가"</b>를 잰다.
        /// 손계산은 진화된 셀이 화선을 줄이는 되먹임을 놓쳐서 실제와 어긋났다.
        ///
        /// <b>「도착」이 아니라 「명령」이다.</b> 인자 이름이 <c>arrivalGameMin</c>이고
        /// 예전 요약도 「도착하면」이라고 적혀 있었는데, 코드는 그 시각에
        /// <c>Dispatch</c>를 부르고(<see cref="MeasureSuppression"/>) 이동은
        /// 그 <b>뒤에</b> 일어난다 — 소방서와 발화점을 40셀 떼어 놓는 것이
        /// 이동을 시나리오에 포함시키려는 것이다.
        ///
        /// 그래서 이 벤치가 내는 한계는 <b>첫 명령 시각 N의 천장</b>이다.
        /// 「사람이 몇 분 걸리나」가 아니라 「몇 분까지 봐줄 수 있나」를 답한다.
        /// 그 둘을 섞으면 근거가 아니라 순환이 된다.
        ///
        /// 한계 — 미션 1 편성(소방차 3 · 대원 1 · 항공 0) · <b>단일 시드</b> ·
        /// 게임 120분까지만 본다. 시드 하나짜리이므로 값 하나를 확정값으로
        /// 인용하지 말 것(CLAUDE.md 「한 자리에서 잰 값을 대표로 쓰지 말 것」).
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Suppression Bench")]
        public static void RunSuppressionSweep()
        {
            var rows = new List<string>
            {
                "moderateMult,tankL,sprayDur,refillRate,arrivalGameMin,contained,containGameMin," +
                "burnt,suppressed,finalBurning",
            };

            // (중간등급 배수, 탱크, 살수시간, 급수속도)
            // 1차에서 프리셋 2~4가 4개 값을 한꺼번에 바꿔 한계가 5~10분으로 급락했다.
            // 현재(한계 17분)와 그 사이를 좁게 훑는다. 목표 한계는 12~13분.
            // 현재값 한계 17~18분, 배수3안 한계 10~12분. 목표는 14~15분이므로 그 사이를 훑는다.
            // 확정값 검증. 한계가 13분 근처인지 좁게 확인한다.
            var presets = new[] { (2.5f, 5000f, 1.0f, 900f) };

            // 머리의 조건 글자는 벤치가 실제로 쓰는 config(BuildConfig)에서 읽는다 — check_headers.py 대조용.
            {
                SimConfig head = BuildConfig(8f, 0.008f, 0f, 0.25f);
                if (head == null) return;
                Debug.Log($"[진압 한계] 무풍 · 관목 단일 연료 평지 · {SpotFireLabel(head)} · 소방서↔발화 40셀 · " +
                          "미션 1 편성(소방차 3 · 대원 1 · 항공 0) · 단일 시드 · 시야 120게임분 · 명령 시각 8~16");
            }

            foreach ((float mult, float tank, float dur, float refill) in presets)
            {
                foreach (float arrival in new[] { 8f, 10f, 12f, 13f, 14f, 16f })
                {
                    UnitResult r = MeasureSuppression(mult, tank, dur, refill, arrival);
                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6:F1},{7},{8},{9}",
                        mult, tank, dur, refill, arrival, r.contained ? 1 : 0,
                        r.containGameMin, r.burnt, r.suppressed, r.finalBurning));
                }
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "suppression.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log($"[SimBench] 진압 벤치 저장: {path}\n{string.Join("\n", rows)}");
        }

        /// <summary>
        /// <b>명령 한계가 실제로 어디인가 — 늦은 구간.</b>
        ///
        /// <see cref="RunSuppressionSweep"/>가 8~16분을 훑는데 <b>여섯 점이
        /// 전부 잡힌다</b>(실측: 잡히는 데 9.6 → 34.0게임분, 진화 1 → 29셀).
        /// 그 벤치 주석의 「한계 13분」은 지금 값에서 재현되지 않는다 —
        /// 옛 값 시절의 목표치가 주석에 남은 것이다.
        ///
        /// 그래서 범위를 넓히고 두 가지를 고친다.
        ///   · 시야를 판제한과 같은 480게임분으로 — 120이면 늦은 명령에서
        ///     「못 잡았다」와 「지켜본 시간이 짧았다」가 섞인다
        ///   · <b>바람을 축으로 넣는다</b> — 원래 벤치는 무풍이고, 그 전제가
        ///     인자에 안 보여서 한계를 인용할 때 빠지기 쉬웠다
        ///
        /// 이 값은 <b>첫 명령 시각 N의 천장</b>을 준다. 「사람이 몇 분 걸리나」가
        /// 아니라 「몇 분까지는 판이 성립하나」다.
        ///
        /// 한계 — 미션 1 편성(소방차 3 · 대원 1 · 항공 0) · <b>단일 시드</b> ·
        /// 발화점 하나. 자릿수를 보는 용도이지 확정값이 아니다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Run Suppression Bench (late)")]
        public static void RunSuppressionSweepLate()
        {
            var rows = new List<string>
            {
                "windSpeed,arrivalGameMin,contained,containGameMin,burnt,suppressed,finalBurning",
            };

            {
                SimConfig head = BuildConfig(8f, 0.008f, 0f, 0.25f);
                if (head == null) return;
                Debug.Log($"[명령 한계] 바람 0·50 · 관목 단일 연료 평지 · {SpotFireLabel(head)} · 소방서↔발화 40셀 · " +
                          "미션 1 편성(소방차 3 · 대원 1 · 항공 0) · 단일 시드 · 시야 480게임분 · 명령 시각 16~90");
            }

            foreach (float wind in new[] { 0f, 50f })
            {
                foreach (float arrival in new[] { 16f, 20f, 25f, 30f, 45f, 60f, 90f })
                {
                    UnitResult r = MeasureSuppression(2.5f, 5000f, 1.0f, 900f, arrival,
                                                      windSpeed: wind, maxGameMin: 480f);
                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3:F1},{4},{5},{6}",
                        wind, arrival, r.contained ? 1 : 0,
                        r.containGameMin, r.burnt, r.suppressed, r.finalBurning));
                }
            }

            var report = new StringBuilder();
            report.AppendLine("[명령 한계] 소방차 3 · 대원 1 · 항공 0 · 단일 시드 · 발화점 하나");
            report.AppendLine("  arrivalGameMin은 <b>도착이 아니라 명령</b> 시각이다. 이동은 그 뒤에 일어난다.");
            report.AppendLine("  시야 480게임분(판제한과 같음). 8~16분 구간은 Run Suppression Bench에.");
            report.AppendLine();
            report.AppendLine(string.Join(System.Environment.NewLine, rows));
            report.AppendLine();
            report.AppendLine("  ── 읽는 법 ──");
            report.AppendLine("    contained 0이 처음 나오는 arrival이 한계다. 끝까지 1이면");
            report.AppendLine("    이 범위 안에 한계가 없다는 뜻이고, 그때 읽을 것은 suppressed다 —");
            report.AppendLine("    잡히기는 하는데 얼마나 비싸지는가.");
            report.AppendLine("    바람 0과 50을 나란히 본다. 무풍 한계를 그대로 인용하면 안 된다.");

            Debug.Log(report.ToString());
        }

        private struct UnitResult
        {
            public bool contained;
            public float containGameMin;
            public int burnt, suppressed, finalBurning;
        }

        // ── 점수 벤치 ──────────────────────────────────────────────
        /// <summary>
        /// 한 판을 통째로 돌려 최종 점수를 뽑는다. Mission을 그대로 쓰므로
        /// 게임에서 나오는 숫자와 같은 경로로 계산된다.
        ///
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.RunScoreBench
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 항공 <b>없음</b>. 불도저는 DozerLine 시나리오에서만
        /// 1대이고(그 시나리오만 프로필을 만들어 구매한다) 나머지 시나리오는 0대다.
        /// 그 밖의 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Score Bench")]
        public static void RunScoreBench()
        {
            var rows = new List<string>
            {
                "lostCellPenalty,scenario,seed,contained,gameMin,suppressed,burnt,protected,crewAlive,crewDead," +
                "trucksLost,suppressedPts,protectedPts,arrivalPts,containBonus,contribGate,contribCells,raw,mult,waterL," +
                "waterCost,scaleCost,scaleCostRaw,capped,crewPenalty,truckPenalty,ratio,factor,dozerCells,dozerCutMin,dozerCost,total",
            };

            var lines = new StringBuilder();
            lines.AppendLine("[점수벤치] 시나리오별 최종 점수");
            lines.AppendLine(
                "시나리오            시드  통제  게임분  진화  소실  지킨땅  대원  차량  " +
                "성과합계   배율   감점     최종");

            // 777(빠른 출동으로도 통제 불가)과 90210(불이 1게임분에 자연 소화)은
            // 세 시나리오가 같은 결과로 수렴해 검증에 쓸모가 없어 뺐다.
            //
            // 소실 감점 단가를 두 값으로 훑는다. 통제 비율이 이미 소실을 벌하므로
            // 별도 소실 감점이 이중 처벌인지 같은 조건에서 비교해야 판단할 수 있다.
            foreach (float lostPenalty in new[] { 5f, 0f })
            {
                lines.AppendLine($"── 소실 감점 단가 {lostPenalty:F0} ──");

                foreach (int seed in new[] { 12345, 20260814, 4242, 555, 31337 })
                {
                    foreach (Scenario scenario in new[]
                             { Scenario.FastContain, Scenario.LateArrival, Scenario.CrewLost,
                           Scenario.DozerLine })
                    {
                        ScoreResult r = MeasureScore(scenario, seed, lostPenalty);
                        rows.Add($"{lostPenalty:F0}," + FormatCsv(scenario, seed, r));
                        lines.AppendLine(FormatRow(scenario, seed, r));
                    }
                }
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "score.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(lines.ToString());
            Debug.Log($"[점수벤치] CSV 저장: {path}");
        }

        // ── 불도저 배치 벤치 ───────────────────────────────────────
        /// <summary>
        /// 방화선을 풍하 몇 셀 앞에 그어야 성립하는지 잰다.
        ///
        /// 점수 벤치에서 불도저가 72번 후퇴하며 61셀 중 21셀만 판 일이 있었는데,
        /// 원인은 메커니즘이 아니라 배치였다 — 선분 끝점을 각각 클램프한 탓에
        /// 발화점 x=162에서 방화선이 x=168에 놓여 풍하 6셀 앞이 됐다. 불 위였다.
        ///
        /// 여기서는 발화점에서 바람 방향으로 실제 확보 가능한 여유를 먼저 재고,
        /// 요청한 거리와 그 여유 중 작은 쪽에 선을 놓는다.
        ///
        /// ─────────────────────────────────────────────────────────────────
        /// [무효] 2026-08-21 이전에 이 벤치로 낸 "배치 거리" 결론은 쓰지 말 것.
        ///
        /// 절단 셀이 계획보다 적게 나온 판들의 원인은 배치가 아니라 불도저가 타 죽은
        /// 것이었다. 자동 후퇴를 제거한 뒤로 불도저는 불이 와도 그 자리에서 계속 파고,
        /// 화선에 잡히면 소실되며 절단이 거기서 멈춘다. 그런데 이 벤치는 소실을 찍지
        /// 않아서, 표만 보면 "그 거리에서는 선이 안 그어진다"로 읽혔다.
        ///
        /// 실측(작업 속도만 올려 소실을 없앤 조건):
        ///   시드 4 / 요청 70   절단 255 → 453   (소실 있었음 → 없음)
        ///   시드 4 / 요청 120  절단 153 → 456
        /// 배치는 그대로인데 절단이 완주로 바뀌었다. 거리가 원인이 아니었다.
        ///
        /// "더 멀리 그었는데 덜 팠다"도 같은 이유다 — 요청 120은 여유 제한에 걸려
        /// 실제 85셀에 놓이는데, 그 자리가 불의 진로에 더 가까웠을 뿐이다.
        ///
        /// 이제 소실 열을 찍는다. 절단이 계획보다 적으면 소실부터 볼 것.
        /// ─────────────────────────────────────────────────────────────────
        ///
        /// 그리고 이 벤치는 고정 기하 규칙(발화점에서 풍하 N셀)으로 선을 긋는다.
        /// 지형과 바람을 읽어 긋는 것이 아니므로 "어디에 그을까"는 재지 못한다.
        /// 배치 판단은 플레이로 확인한다.
        ///
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.RunDozerBench
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 1대(상점 구매) · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Dozer Bench")]
        public static void RunDozerBench()
        {
            var rows = new List<string>
            {
                "seed,askedOffset,actualOffset,headroom,lineCells,arriveGameMin," +
                "fireDistAtArrive,firstRetreatGameMin,retreats,dozerLost,cellsCut," +
                "contained,containFrac,gameMin,total",
            };

            var report = new StringBuilder();
            report.AppendLine("[불도저벤치] 방화선 배치 거리별 결과");
            report.AppendLine("시드      요청  실제  여유  계획  도착분  도착시화선거리  첫후퇴  후퇴  소실  절단  통제율  통제   최종");

            // 풍하로 그을 자리가 있는 시드만 쓴다. 200셀 맵에서 발화점이 동쪽이면
            // 여유가 수십 셀뿐이라 요청 거리가 전부 같은 자리로 수렴한다(555: 37셀).
            List<int> seeds = PickSeedsWithHeadroom(130f, 3);
            report.AppendLine($"여유 130셀 이상인 시드: {string.Join(", ", seeds)}");

            foreach (int seed in seeds)
            {
                foreach (float asked in new[] { 70f, 120f, 200f })
                {
                    DozerResult r = MeasureDozer(seed, asked);
                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1:F0},{2:F0},{3:F0},{4},{5:F1},{6:F1},{7:F1},{8},{9},{10},{11},{12:F3},{13:F0},{14:F0}",
                        seed, asked, r.actualOffset, r.headroom, r.lineCells, r.arriveGameMin,
                        r.fireDistAtArrive, r.firstRetreatGameMin, r.retreats,
                        r.dozerLost ? 1 : 0, r.cellsCut,
                        r.contained ? 1 : 0, r.containFrac, r.gameMinutes, r.total));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-9} {1,4:F0} {2,5:F0} {3,5:F0} {4,5} {5,7:F1} {6,14:F1} {7,7:F1} {8,5} {9,5} {10,5} {11,7:P0} {12,5} {13,6:F0}",
                        seed, asked, r.actualOffset, r.headroom, r.lineCells, r.arriveGameMin,
                        r.fireDistAtArrive, r.firstRetreatGameMin, r.retreats,
                        r.dozerLost ? "O" : "", r.cellsCut,
                        r.containFrac, r.contained ? "성공" : "실패", r.total));
                }
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "dozer.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(report.ToString());
            Debug.Log($"[불도저벤치] CSV 저장: {path}");
        }

        /// <summary>
        /// 발화점에서 바람 방향으로 여유가 충분한 시드를 고른다.
        /// 발화까지만 돌리면 되므로 전체 시뮬보다 훨씬 싸다.
        /// </summary>
        private static List<int> PickSeedsWithHeadroom(float minHeadroom, int want)
        {
            var picked = new List<int>();

            for (int seed = 1; seed <= 400 && picked.Count < want; seed++)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return picked;

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, seed);

                float step = config.TickInterval;
                for (int i = 0; i < 400; i++)
                {
                    grid.Tick(step);
                    mission.Tick(step, grid, units, units.Station);
                    if (mission.Phase == Game.MissionPhase.Active) break;
                }

                if (mission.Phase != Game.MissionPhase.Active) continue;

                Vector2 wind = config.WindDirection.normalized;
                Vector2Int ignition = mission.IgnitionCell;
                float headroom = float.MaxValue;

                if (Mathf.Abs(wind.x) > 0.01f)
                {
                    float edge = wind.x > 0f ? grid.Width - 1 - ignition.x : ignition.x;
                    headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.x));
                }
                if (Mathf.Abs(wind.y) > 0.01f)
                {
                    float edge = wind.y > 0f ? grid.Height - 1 - ignition.y : ignition.y;
                    headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.y));
                }

                if (headroom >= minHeadroom) picked.Add(seed);
            }

            return picked;
        }

        private struct DozerResult
        {
            public float actualOffset, headroom, arriveGameMin, fireDistAtArrive;
            public float firstRetreatGameMin, gameMinutes, total;
            public int lineCells, retreats, cellsCut;

            /// <summary>불도저를 잃었는지. 절단이 계획보다 적을 때 가장 먼저 볼 값이다.</summary>
            public bool dozerLost;
            public float containFrac;
            public bool contained;
        }

        private static DozerResult MeasureDozer(int seed, float askedOffset)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var catalog = ScriptableObject.CreateInstance<Game.ShopCatalog>();
            var profile = new Game.PlayerProfile(catalog);
            profile.Earn(1000000f);
            profile.TryBuy(Game.UpgradeKind.ExtraDozer, out _);

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 60f) / toGameMin;

            var result = new DozerResult
            {
                arriveGameMin = -1f, fireDistAtArrive = -1f, firstRetreatGameMin = -1f,
            };

            bool dispatched = false, dozerSent = false;
            float lastActive = 0f;
            Vector2 lineCentre = Vector2.zero;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;
                lastActive = mission.ElapsedGameMinutes;

                // 소방차를 10분에 보내면 16분에 진압해 버려 불도저가 도착할 판이 없다.
                // 불도저가 의미를 갖는 것은 불이 달아나는 판이므로 그 조건을 만든다.
                if (!dispatched && mission.ElapsedGameMinutes >= 45f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (!dozerSent && units.Dozers.Count > 0 && mission.ElapsedGameMinutes >= 2f)
                {
                    dozerSent = true;
                    lineCentre = PlaceDozerLine(grid, units, config, mission.IgnitionCell,
                                                askedOffset, ref result);
                }

                // 첫 절단 시각과 그때의 화선 거리 — "도착했을 때 불이 얼마나 가까웠나"
                if (result.arriveGameMin < 0f && units.DozerCellsCut > 0)
                {
                    result.arriveGameMin = mission.ElapsedGameMinutes;
                    result.fireDistAtArrive = NearestFireDistance(grid, lineCentre);
                }

                if (result.firstRetreatGameMin < 0f && units.Dozers.Count > 0 &&
                    units.Dozers[0].RetreatCount > 0)
                    result.firstRetreatGameMin = mission.ElapsedGameMinutes;
            }

            result.retreats = units.Dozers.Count > 0 ? units.Dozers[0].RetreatCount : 0;
            result.cellsCut = units.DozerCellsCut;
            result.dozerLost = units.Dozers.Count > 0 && units.Dozers[0].Lost;
            result.contained = mission.Contained;
            result.containFrac = mission.ReportContainmentFraction;
            result.gameMinutes = lastActive;
            result.total = mission.Score.Total;
            return result;
        }

        /// <summary>
        /// 요청 거리와 실제 확보 가능한 여유 중 작은 쪽에 방화선을 놓는다.
        /// 여유는 발화점에서 바람 방향으로 맵 밖까지의 거리다 — 200셀 맵에서
        /// 발화점이 동쪽에 있으면 풍하로 그을 자리가 애초에 없다.
        /// </summary>
        private static Vector2 PlaceDozerLine(FireGrid grid, Units.UnitManager units,
                                              SimConfig config, Vector2Int ignition,
                                              float askedOffset, ref DozerResult result)
        {
            // 61셀(±30) 선은 폭 3셀로 183셀을 깎고도 통제에 실패했다. 화선보다 짧아
            // 불이 양 끝을 돌아간다는 가설을 확인하려고 150셀(±75)로 늘린다.
            const float half = 75f;
            Vector2 wind = config.WindDirection.normalized;
            var across = new Vector2(-wind.y, wind.x);

            // 바람 방향으로 맵 경계까지 남은 거리.
            float headroom = float.MaxValue;
            if (Mathf.Abs(wind.x) > 0.01f)
            {
                float edge = wind.x > 0f ? grid.Width - 1 - ignition.x : ignition.x;
                headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.x));
            }
            if (Mathf.Abs(wind.y) > 0.01f)
            {
                float edge = wind.y > 0f ? grid.Height - 1 - ignition.y : ignition.y;
                headroom = Mathf.Min(headroom, edge / Mathf.Abs(wind.y));
            }

            float actual = Mathf.Min(askedOffset, Mathf.Max(0f, headroom - 4f));
            Vector2 centre = ignition + wind * actual;

            // 선 전체가 맵 안에 들어오도록 중심을 당긴다(끝점을 각각 클램프하면 선이 눌린다).
            centre.x = Mathf.Clamp(centre.x, half + 2f, grid.Width - half - 2f);
            centre.y = Mathf.Clamp(centre.y, half + 2f, grid.Height - half - 2f);

            var line = LineCells(ToCell(centre - across * half, grid),
                                 ToCell(centre + across * half, grid));
            units.Dozers[0].OrderFirebreak(line);

            result.headroom = headroom == float.MaxValue ? grid.Width : headroom;
            result.actualOffset = Vector2.Distance(centre, ignition);
            result.lineCells = line.Count;
            return centre;
        }

        /// <summary>한 점에서 가장 가까운 연소 셀까지의 거리(셀). 없으면 -1.</summary>
        private static float NearestFireDistance(FireGrid grid, Vector2 point)
        {
            float best = float.MaxValue;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    CellState state = grid.GetCell(x, y).state;
                    if (state is not (CellState.Igniting or CellState.Burning
                                      or CellState.Smouldering)) continue;

                    float dx = x + 0.5f - point.x;
                    float dy = y + 0.5f - point.y;
                    best = Mathf.Min(best, dx * dx + dy * dy);
                }
            }

            return best == float.MaxValue ? -1f : Mathf.Sqrt(best);
        }

        // ── 앵커 벤치 ──────────────────────────────────────────────
        /// <summary>
        /// 기획서(DESIGN.md:226)의 앵커 포인트 규칙을 실측한다.
        ///
        ///   "방화선은 도로·하천 등 기존 지형지물에서 시작해야 함(실제 교리).
        ///    허공에서 시작한 선은 우회당함"
        ///
        /// 앵커가 중요한 이유는 끝이 뚫려서가 아니라 둘레가 닫히지 않아서다.
        /// 통제는 둘레 전체가 막혀야 성립하는데, 허공에 뜬 선은 도로·하천과
        /// 이어지지 않아 아무리 길어도 닫힌 둘레를 만들지 못한다.
        ///
        /// 세 갈래를 같은 시드에서 비교한다.
        ///   A 소방차만 (불도저 없음)      — 기준선
        ///   B 불도저 + 허공에 뜬 선
        ///   C 불도저 + 양 끝이 도로·하천에 닿은 선
        ///
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.RunAnchorBench
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 1대(상점 구매) · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Anchor Bench")]
        public static void RunAnchorBench()
        {
            var report = new StringBuilder();

            // 1. 앵커가 가능한 발화점이 얼마나 되는지부터 센다.
            //    도로 3개·하천 1개로 닫힌 둘레를 만들 수 있는 자리가 드물면
            //    규칙이 있어도 쓸 자리가 없다는 뜻이라 지형 생성부터 봐야 한다.
            CountAnchorFeasibility(report, samples: 120);

            var rows = new List<string>
            {
                "seed,missionIndex,fireScale,ignitions,arm,anchored,lineCells,cellsCut," +
                "suppressed,lost,containFrac,contained,gameMin,total",
            };

            report.AppendLine();
            report.AppendLine("시드      미션 규모 동시 갈래         앵커 계획  절단  진화  소실  통제율  통제   최종");

            // 미션 9~11번째 = 규모 계수 2.4~2.5. 불도저가 필요해지는 후반 조건이다.
            foreach (int seed in PickSeedsWithHeadroom(130f, 2))
            foreach (int missionIndex in new[] { 8, 10 })
            {
                foreach (AnchorArm arm in new[]
                         { AnchorArm.TrucksOnly, AnchorArm.Floating, AnchorArm.Anchored })
                {
                    AnchorResult r = MeasureAnchor(seed, arm, missionIndex);

                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2:F2},{3},{4},{5},{6},{7},{8},{9},{10:F3},{11},{12:F0},{13:F0}",
                        seed, missionIndex, r.fireScale, r.ignitions, ArmName(arm),
                        r.anchored ? 1 : 0, r.lineCells, r.cellsCut,
                        r.suppressed, r.lost, r.containFrac, r.contained ? 1 : 0,
                        r.gameMinutes, r.total));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-9} {1,4} {2,5:F2} {3,4} {4,-12} {5,-4} {6,5} {7,5} {8,5} {9,6} {10,6:P0} {11,5} {12,7:F0}",
                        seed, missionIndex + 1, r.fireScale, r.ignitions, ArmName(arm),
                        r.anchored ? "예" : "—", r.lineCells, r.cellsCut,
                        r.suppressed, r.lost, r.containFrac,
                        r.contained ? "성공" : "실패", r.total));
                }
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "anchor.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(report.ToString());
            Debug.Log($"[앵커벤치] CSV 저장: {path}");
        }

        private enum AnchorArm { TrucksOnly, Floating, Anchored }

        private static string ArmName(AnchorArm arm) => arm switch
        {
            AnchorArm.TrucksOnly => "소방차만",
            AnchorArm.Floating => "허공선",
            _ => "앵커선",
        };

        private struct AnchorResult
        {
            public bool anchored, contained;
            public int lineCells, cellsCut, suppressed, lost;
            public float containFrac, gameMinutes, total, fireScale;
            public int ignitions;
        }

        /// <summary>
        /// 발화점을 대량으로 뽑아, 풍하 쪽에서 양 끝이 도로·하천에 닿는 선을
        /// 그을 수 있는 비율을 센다. 시뮬을 돌리지 않으므로 싸다.
        /// </summary>
        private static void CountAnchorFeasibility(StringBuilder report, int samples)
        {
            SimConfig config = BuildScoringConfig(12345);
            if (config == null) return;

            var grid = NewGrid(config);
            var rng = new System.Random(0x0A0C);

            int feasible = 0, counted = 0;
            var halfLengths = new List<int>();

            for (int i = 0; i < samples; i++)
            {
                if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) continue;
                counted++;

                if (TryFindAnchoredLine(grid, config, cell, 70f, 90, out List<Vector2Int> line))
                {
                    feasible++;
                    halfLengths.Add(line.Count);
                }
            }

            halfLengths.Sort();
            string median = halfLengths.Count > 0
                ? halfLengths[halfLengths.Count / 2].ToString() : "—";

            report.AppendLine("[앵커벤치] 앵커 가능성");
            report.AppendLine($"  발화점 {counted}개 중 {feasible}개에서 앵커선 가능 " +
                              $"({(counted > 0 ? 100f * feasible / counted : 0f):F0}%), " +
                              $"선 길이 중앙값 {median}셀");
        }

        /// <summary>
        /// 풍하 offset 지점에서 바람을 가로지르는 선을 긋되, 양 끝이 도로·하천에
        /// 닿을 때까지 늘린다. maxHalf 안에 양쪽 다 닿지 않으면 앵커 실패.
        /// </summary>
        private static bool TryFindAnchoredLine(FireGrid grid, SimConfig config, Vector2Int ignition,
                                                float offset, int maxHalf, out List<Vector2Int> line)
        {
            line = null;

            Vector2 wind = config.WindDirection.normalized;
            var across = new Vector2(-wind.y, wind.x);
            Vector2 centre = ignition + wind * offset;

            if (!grid.InBounds((int)centre.x, (int)centre.y)) return false;

            if (!WalkToFeature(grid, centre, across, maxHalf, out Vector2Int endA)) return false;
            if (!WalkToFeature(grid, centre, -across, maxHalf, out Vector2Int endB)) return false;

            line = LineCells(endA, endB);
            return true;
        }

        /// <summary>중심에서 한 방향으로 걸어가며 도로·하천을 만나면 그 자리를 돌려준다.</summary>
        private static bool WalkToFeature(FireGrid grid, Vector2 from, Vector2 direction,
                                          int maxSteps, out Vector2Int hit)
        {
            hit = default;

            for (int step = 1; step <= maxSteps; step++)
            {
                Vector2 point = from + direction * step;
                int x = Mathf.FloorToInt(point.x);
                int y = Mathf.FloorToInt(point.y);
                if (!grid.InBounds(x, y)) return false;

                if (grid.IsLinearFeature(x, y))
                {
                    hit = new Vector2Int(x, y);
                    return true;
                }
            }

            return false;
        }

        private static AnchorResult MeasureAnchor(int seed, AnchorArm arm, int missionIndex)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            Game.PlayerProfile profile = null;
            if (arm != AnchorArm.TrucksOnly)
            {
                var catalog = ScriptableObject.CreateInstance<Game.ShopCatalog>();
                profile = new Game.PlayerProfile(catalog);
                profile.Earn(1000000f);
                profile.TryBuy(Game.UpgradeKind.ExtraDozer, out _);
            }

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);

            // 미션 카운터를 올려 후반 조건을 만든다. 소방차는 3대 그대로 —
            // 1대는 게임에 존재하지 않는 상태라 그걸로 재면 답이 틀린다.
            // 불도저가 필요해지는 지점은 '전력이 적을 때'가 아니라 '불이 커졌을 때'다.
            AdvanceMissionTo(mission, config, missionIndex + 1);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 60f) / toGameMin;

            var result = new AnchorResult();
            bool dispatched = false, dozerSent = false;
            float lastActive = 0f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;
                lastActive = mission.ElapsedGameMinutes;

                // 실제 플레이대로 소방차도 같이 쓴다. 방화선이 머리를 막고
                // 소방차가 옆구리·꼬리를 맡는 조합이 기획서의 전술 구성이다.
                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (!dozerSent && units.Dozers.Count > 0 && mission.ElapsedGameMinutes >= 2f)
                {
                    dozerSent = true;
                    List<Vector2Int> line = null;

                    if (arm == AnchorArm.Anchored)
                        result.anchored = TryFindAnchoredLine(
                            grid, config, mission.IgnitionCell, 70f, 90, out line);

                    if (line == null)
                    {
                        // 허공선: 앵커를 찾지 않고 고정 길이로 긋는다.
                        const float half = 75f;
                        Vector2 wind = config.WindDirection.normalized;
                        var across = new Vector2(-wind.y, wind.x);
                        Vector2 centre = mission.IgnitionCell + wind * 70f;
                        centre.x = Mathf.Clamp(centre.x, half + 2f, grid.Width - half - 2f);
                        centre.y = Mathf.Clamp(centre.y, half + 2f, grid.Height - half - 2f);

                        line = LineCells(ToCell(centre - across * half, grid),
                                         ToCell(centre + across * half, grid));
                    }

                    result.lineCells = line.Count;
                    units.Dozers[0].OrderFirebreak(line);
                }
            }

            result.cellsCut = units.DozerCellsCut;
            result.suppressed = grid.SuppressedCount;
            result.lost = grid.LostCount;
            result.containFrac = mission.ReportContainmentFraction;
            result.contained = mission.Contained;
            result.gameMinutes = lastActive;
            result.fireScale = mission.FireScale;
            result.ignitions = mission.IgnitionCount;
            result.total = mission.Score.Total;
            return result;
        }

        // ── 진행 벤치 ──────────────────────────────────────────────
        /// <summary>
        /// 미션 번호가 오를 때 판당 획득이 실제로 커지는지 잰다.
        ///
        /// 상점이 성립하려면 "초반에는 못 사고 후반에 살 수 있다"가 되어야 한다.
        /// 그러려면 판당 획득이 미션 번호를 따라 확실히 커져야 하는데,
        /// 보너스가 잠재 규모와 무관하면 1초 만에 끝난 작은 불도 만점을 받아
        /// 초반과 후반의 차이가 사라진다.
        ///
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.RunProgressionBench
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Progression Bench")]
        public static void RunProgressionBench()
        {
            var rows = new List<string>
            {
                "seed,missionIndex,fireScale,ignitions,suppressed,lost,wetted,waterUsed," +
                "contribGate,containFrac,raw,total",
            };

            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[진행벤치] 미션 번호별 판당 획득 (소방차 3대, 제때 출동)");
            report.AppendLine(
                "시드       규모    진화    소실   적심    물(L)  기여도  통제율   성과    최종");

            // 대형 화재는 같은 조건에서도 소실이 12,000~17,500 사이를 순서 없이 오간다.
            // 단일 시드로 비교하면 결론이 그대로 뒤집히므로 시드 여러 개의 중앙값으로 읽는다.
            // 평균이 아니라 중앙값인 것은, 한 판이 통째로 무너지면(0점) 평균이 끌려가기 때문이다.
            int[] seeds = { 12345, 4242, 555, 90210, 777 };
            int[] missions = { 0, 4, 8, 10 };

            foreach (int missionIndex in missions)
            {
                report.AppendLine();
                report.AppendLine($"── 미션 {missionIndex + 1} ──");

                var lostSamples = new List<float>();
                var totalSamples = new List<float>();
                var suppressedSamples = new List<float>();

                foreach (int seed in seeds)
                {
                    ProgressionResult r = MeasureProgression(seed, missionIndex,
                        config.RedeployRangeCells, config.IndirectWetTargetMoisture);

                    lostSamples.Add(r.lost);
                    totalSamples.Add(r.score.Total);
                    suppressedSamples.Add(r.suppressed);

                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2:F2},{3},{4},{5},{6},{7:F0},{8:F3},{9:F3},{10:F0},{11:F0}",
                        seed, missionIndex + 1, r.fireScale, r.ignitions, r.suppressed,
                        r.lost, r.wetted, r.waterUsed, r.score.ContributionGate,
                        r.score.ContainmentFraction, r.score.RawScore, r.score.Total));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-9} {1,5:F2} {2,6} {3,7} {4,6} {5,8:F0} {6,7:P0} {7,7:P0} {8,7:F0} {9,7:F0}",
                        seed, r.fireScale, r.suppressed, r.lost, r.wetted, r.waterUsed,
                        r.score.ContributionGate, r.score.ContainmentFraction,
                        r.score.RawScore, r.score.Total));
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-9} {1,5} {2,6:F0} {3,7:F0} {4,6} {5,8} {6,7} {7,7} {8,7} {9,7:F0}",
                    "중앙값", "", Median(suppressedSamples), Median(lostSamples),
                    "", "", "", "", "", Median(totalSamples)));
            }

            string path = Path.Combine(Directory.GetCurrentDirectory(), "progression.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(report.ToString());
            Debug.Log($"[진행벤치] CSV 저장: {path}");
        }

        /// <summary>
        /// 진화 셀 단가를 맞춘다.
        ///
        /// 목표를 활성 화선으로 한정하면서 진화 셀 수가 미션 11에서 328 → 93으로 줄었다.
        /// 꼬리 셀을 끄던 허수가 빠진 것이라 결과(소실)는 그대로지만, 셀 하나가
        /// 통제율 +1셀을 정확히 의미하게 됐으므로 단가도 그만큼 올라야 한다.
        /// 상점 가격은 그대로 두고 단가만 맞춘다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Tune Suppressed Cell Points")]
        public static void RunPointsBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[단가] 미션 11 · 대형 화재 12시드 · 목표 점수 중앙값 3,000");
            report.AppendLine("기준/단가 진화중앙  소실중앙  점수중앙");

            foreach (int missionIndex in new[] { 2, 10 })
            foreach ((float reference, float price) in new[] {
                (150f, 6f), (80f, 18f), (60f, 45f) })
            {
                var suppressed = new List<float>();
                var lost = new List<float>();
                var totals = new List<float>();

                foreach (int seed in LargeFireSeeds)
                {
                    ProgressionResult r = MeasureProgression(seed, missionIndex,
                        config.RedeployRangeCells, config.IndirectWetTargetMoisture,
                        -1f, price, reference);
                    suppressed.Add(r.suppressed);
                    lost.Add(r.lost);
                    totals.Add(r.score.Total);
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-6} {1,8:F0} {2,9:F0} {3,9:F0}",
                    $"m{missionIndex + 1} {reference:F0}/{price:F0}", Median(suppressed), Median(lost), Median(totals)));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 극한 등급 진화 물량을 맞춘다.
        ///
        /// 0(진화 불가)이면 극한 셀에서 비화가 계속 일어나 판이 끝나지 않는다.
        /// 물량으로 막되, 초반에 붙으면 되고 키우면 감당 안 되는 값을 찾는 것이 목표다.
        /// 판이 제한 시간에 걸리는지(timedOut)가 가장 중요한 지표다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Tune Extreme Suppression")]
        public static void RunExtremeWaterBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[목표선택] 화선만 vs 모든 불 vs 절충 — 대형 화재 12시드");
            report.AppendLine("절충 = 화선 우선, 안쪽 불이 화선 후보의 0.5배 거리 이내면 그쪽부터");

            // 미션 11은 어떤 조건에서도 8시간 제한까지 가서 종료 여부를 가릴 수 없다.
            // 원래 진압이 성립하는 중간 규모에서 재야 "판이 안 끝난다"가 보인다.
            // 목표 선택이 비용 기준으로 바뀌면 적정 배수도 달라진다. 넓게 훑는다.
            // 미션 3은 원래 진압이 성립하는 규모라 종료 여부가 갈리고,
            // 미션 11은 대형에서 손해가 없는지 확인용이다.
            foreach (int missionIndex in new[] { 2, 10 })
            foreach ((int mode, string label) in new[]
                     { (0, "화선만(현재)"), (1, "모든 불"), (2, "절충 0.5") })
            {
                report.AppendLine();
                report.AppendLine($"── 미션 {missionIndex + 1} · {label} ──");
                report.AppendLine("시드      진화    소실   미종료  게임분   물(L)   최종점수");

                var suppressed = new List<float>();
                var lost = new List<float>();
                var totals = new List<float>();
                var minutes = new List<float>();
                int timedOut = 0;

                foreach (int seed in LargeFireSeeds)
                {
                    ProgressionResult r = MeasureProgression(seed, missionIndex,
                        config.RedeployRangeCells, config.IndirectWetTargetMoisture,
                        targetMode: mode);

                    suppressed.Add(r.suppressed);
                    lost.Add(r.lost);
                    totals.Add(r.score.Total);
                    minutes.Add(r.gameMinutes);
                    // 제한 시간에 걸린 판도 Report로 넘어가므로 Phase로는 못 가른다.
                    // 실제로 진압이 끝났는지는 게임 시간이 제한에 닿았는지로 본다.
                    if (r.gameMinutes >= config.MissionLimitGameHours * 60f - 1f) timedOut++;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-8} {1,5} {2,7} {3,7} {4,7:F0} {5,8:F0} {6,10:F0}",
                        seed, r.suppressed, r.lost, r.timedOut ? "O" : "", r.gameMinutes,
                        r.waterUsed, r.score.Total));

                    report.AppendLine($"          └ 종료 {r.truckStates}");
                    report.AppendLine($"          └ 첫살수 {r.firstSprayStates ?? "(살수 없음)"}");
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "중앙값   진화 {0:F0} · 소실 {1:F0} · 게임분 {2:F0} · 점수 {3:F0} · 시간초과 {4}/12",
                    Median(suppressed), Median(lost), Median(minutes), Median(totals), timedOut));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 미션 5의 절벽이 동시 발화 때문인지 화재 크기 때문인지 가른다.
        ///
        /// 같은 미션 5를 동시 발화 임계만 바꿔 두 번 돌린다. 발화가 1건으로 묶였을 때
        /// 막은 비율이 100% 근처로 돌아오면 원인은 동시 발화다. 38% 근처에 머물면
        /// 화재 크기가 원인이고 다른 손잡이를 봐야 한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Mission 5 Cliff")]
        public static void RunIgnitionProbeBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[절벽진단] 미션 5 · 동시 발화 임계만 바꿔 비교");
            report.AppendLine("규모 계수가 임계만큼 오를 때마다 동시 발화가 한 건씩 는다");
            report.AppendLine();

            int[] seeds = { 12345, 4242, 90210, 777, 555 };

            foreach ((float threshold, string label) in new[]
                     { (-1f, "현재 (0.7 · 2건)"), (5f, "임계 5.0 (1건 강제)") })
            {
                report.AppendLine($"── {label} ──");
                report.AppendLine("시드      무유닛소실   3대소실   막은비율");

                var blocked = new List<float>();
                var bares = new List<float>();
                var withs = new List<float>();

                foreach (int seed in seeds)
                {
                    int bare = MeasureScale(seed, 4, false, out _, threshold);
                    int withTrucks = MeasureScale(seed, 4, true, out _, threshold);
                    float rate = bare > 0 ? 1f - withTrucks / (float)bare : 0f;

                    bares.Add(bare);
                    withs.Add(withTrucks);
                    if (bare > 0) blocked.Add(rate);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-8} {1,11} {2,9} {3,9:P0}", seed, bare, withTrucks, rate));
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "중앙값   무유닛 {0:F0} · 3대 {1:F0} · 막은비율 {2:P0}",
                    Median(bares), Median(withs), Median(blocked)));
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 바람 일변화가 항공기를 띄우되 확산 밸런스는 안 흔드는지 잰다.
        ///
        /// 세 가지를 같이 본다. 따로 재면 "뜨긴 뜨는데 불이 두 배로 커졌다"를
        /// 놓친다.
        ///   1. 판 중 이륙 가능한 시간의 비율 (목표 30~50%)
        ///   2. 판 평균 풍속이 일변화 없을 때와 같은지 (확산 밸런스 보존)
        ///   3. 같은 시드에서 소실이 흔들리지 않는지
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Wind Diurnal")]
        public static void RunWindDiurnalBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[일변화] 대형 화재 5시드 · 판 제한 {LimitLabel()}");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            // ── 1부: 풍속 추이는 시드·화재와 무관하다 ────────────────
            // 미션 번호(규모)와 진폭만으로 정해지므로 시뮬을 돌릴 필요가 없다.
            // 임계도 마찬가지다 — 같은 추이에서 여러 임계를 한 번에 읽을 수 있다.
            report.AppendLine($"── 이륙 가능 시간 (판 {LimitLabel()} 중) ──");
            report.AppendLine("미션  진폭   평균  최저  최고   임계75  임계90  임계105  임계120");

            foreach (int mission in new[] { 5, 7, 9, 11 })
            {
                foreach (float amplitude in new[] { 0f, 0.35f, 0.5f, 0.65f })
                {
                    WindTrace t = TraceWind(mission, amplitude);
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,4} {1,5:F2} {2,6:F0} {3,5:F0} {4,5:F0} {5,8:P0} {6,7:P0} {7,8:P0} {8,8:P0}",
                        mission, amplitude, t.mean, t.min, t.max,
                        t.Flyable(75f), t.Flyable(90f), t.Flyable(105f), t.Flyable(120f)));
                }
                report.AppendLine();
            }

            // ── 2부: 확산 밸런스가 흔들리는지 ────────────────────────
            // 판 평균이 같아도 안이 갈리면 결과가 달라질 수 있다. 비선형이기 때문이다.
            report.AppendLine("── 확산 밸런스 (5시드 중앙값) ──");
            report.AppendLine("미션   일변화없음   진폭0.5   차이");

            foreach (int mission in new[] { 5, 7, 9, 11 })
            {
                var flat = new List<float>();
                var varying = new List<float>();

                for (int i = 0; i < 5; i++)
                {
                    flat.Add(MeasureWind(LargeFireSeeds[i], mission, 0f).lost);
                    varying.Add(MeasureWind(LargeFireSeeds[i], mission, 0.5f).lost);
                }

                float a2 = Median(flat), b2 = Median(varying);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4} {1,12:F0} {2,9:F0} {3,6:P0}",
                    mission, a2, b2, a2 > 0f ? (b2 - a2) / a2 : 0f));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 바람 곡선만 본다. 풍속 추이는 시드·화재와 무관하게 미션 번호와 진폭으로
        /// 정해지므로 시뮬을 돌릴 필요가 없다 — 즉시 끝난다.
        /// 임계도 추이에서 읽으므로 여러 값을 한 번에 비교할 수 있다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Wind Curve")]
        public static void RunWindCurveBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[바람곡선] 강풍 금지 임계 찾기 · 판 {LimitLabel()} 기준");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            // 강풍 금지는 "가끔 오는 사건"이어야 한다. 판 시간의 몇 %가 묶이는지를
            // 임계별로 본다 — 목표는 10~15%다.
            report.AppendLine("미션  평균  최저  최고 | 강풍 금지 시간 비율");
            report.AppendLine("                        105   108   110   112   115   118   120");

            foreach (int mission in new[] { 5, 7, 9, 11 })
            {
                WindTrace t = TraceWind(mission, 0.5f);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4} {1,5:F0} {2,5:F0} {3,5:F0} | {4,5:P0} {5,5:P0} {6,5:P0} " +
                    "{7,5:P0} {8,5:P0} {9,5:P0} {10,5:P0}",
                    mission, t.mean, t.min, t.max,
                    t.Grounded(105f), t.Grounded(108f), t.Grounded(110f), t.Grounded(112f),
                    t.Grounded(115f), t.Grounded(118f), t.Grounded(120f)));
            }

            report.AppendLine();
            report.AppendLine("── 진폭을 바꾸면 (미션 11) ──");
            report.AppendLine("진폭  평균  최저  최고 | 105   110   115   120");

            foreach (float amplitude in new[] { 0.35f, 0.5f, 0.65f })
            {
                WindTrace t = TraceWind(11, amplitude);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4:F2} {1,5:F0} {2,5:F0} {3,5:F0} | {4,5:P0} {5,5:P0} {6,5:P0} {7,5:P0}",
                    amplitude, t.mean, t.min, t.max,
                    t.Grounded(105f), t.Grounded(110f), t.Grounded(115f), t.Grounded(120f)));
            }

            // 대기 시간이 출격 횟수로 얼마가 되는지. 왕복이 10게임분쯤 걸린다.
            report.AppendLine();
            report.AppendLine("── 재출격 대기 → 판당 출격 횟수 (왕복 10분 가정) ──");
            report.AppendLine("대기(분)   60    80   100   110   120   150   180");
            report.Append("출격 횟수");
            foreach (float wait in new[] { 60f, 80f, 100f, 110f, 120f, 150f, 180f })
                report.Append(string.Format(CultureInfo.InvariantCulture,
                    "{0,6:F1}", probe.MissionLimitGameHours * 60f / (10f + wait)));
            report.AppendLine();

            Debug.Log(report.ToString());
        }

        /// <summary>판 8시간 동안의 풍속 추이. 시뮬 없이 곡선에서 바로 뽑는다.</summary>
        private struct WindTrace
        {
            public float mean, min, max;
            public float[] samples;

            /// <summary>이 임계를 넘어 항공기가 묶이는 시간의 비율.</summary>
            public float Grounded(float threshold) => 1f - Flyable(threshold);

            /// <summary>이 임계 아래인 시간의 비율.</summary>
            public float Flyable(float threshold)
            {
                if (samples == null || samples.Length == 0) return 0f;
                int under = 0;
                foreach (float wind in samples) if (wind <= threshold) under++;
                return under / (float)samples.Length;
            }
        }

        private static WindTrace TraceWind(int missionNumber, float amplitude)
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("windDiurnalAmplitude").floatValue = amplitude;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            // 규모 계수는 config에서 직접 받는다. 격자를 만들어 FireScale을 읽으려 했더니
            // BeginNextFire()만으로는 격자에 규모가 안 걸려서 전 미션이 60으로 같게 나왔다.
            float scale = config.FireScaleAt(missionNumber - 1);
            float baseWind = config.WindSpeed + (scale - 1f) * config.FireScaleWindGain;
            int steps = 96;                       // 5분 간격
            var samples = new float[steps];
            float sum = 0f, min = float.MaxValue, max = 0f;

            for (int i = 0; i < steps; i++)
            {
                float hour = config.MissionStartHour
                             + config.MissionLimitGameHours * i / (float)steps;
                float wind = baseWind * config.WindDiurnalFactorAt(hour);
                samples[i] = wind;
                sum += wind;
                if (wind < min) min = wind;
                if (wind > max) max = wind;
            }

            return new WindTrace
            {
                mean = sum / steps, min = min, max = max, samples = samples,
            };
        }

        private struct WindProbe
        {
            public float meanWind, minWind, maxWind, flyableFraction;
            public int lost;
        }

        private static WindProbe MeasureWind(int seed, int missionNumber, float amplitude)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.FindProperty("windDiurnalAmplitude").floatValue = amplitude;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionNumber);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            float sum = 0f, min = float.MaxValue, max = 0f;
            int samples = 0, flyable = 0;
            bool dispatched = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                float wind = grid.EffectiveWindSpeed;
                sum += wind;
                if (wind < min) min = wind;
                if (wind > max) max = wind;
                if (wind <= config.AircraftMaxWindSpeed) flyable++;
                samples++;
            }

            return new WindProbe
            {
                meanWind = samples > 0 ? sum / samples : 0f,
                minWind = min == float.MaxValue ? 0f : min,
                maxWind = max,
                flyableFraction = samples > 0 ? flyable / (float)samples : 0f,
                lost = grid.LostCount,
            };
        }

        /// <summary>
        /// 항공 유닛이 실제로 값을 하는지 잰다 — 있을 때와 없을 때의 소실 차이.
        ///
        /// 480분 기준이다. 항공기는 왕복이 제약이라 짧게 자르면 한두 번밖에 못 뜬다.
        /// 120분으로 재면 "출격 대기 중"인 상태를 결과로 보고하게 된다.
        ///
        /// 지연제는 따로 잰다. 물 투하는 지금 타는 불을 끄고 지연제는 안 탄 곳을
        /// 못 타게 하므로, 섞어서 재면 어느 쪽이 들었는지 갈리지 않는다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 호출부가 정하는 기종·대수. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft")]
        public static void RunAircraftBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[항공] 대형 화재 12시드 · 미션 11 · 판 제한 {LimitLabel()}");
            report.AppendLine(config.DescribeBalance());
            report.AppendLine();
            report.AppendLine("조건                소실중앙  진화중앙  출격  출격료  점수중앙  깐셀  막아낸셀");

            foreach ((Units.AircraftKind kind, int count, float damp, float block, string label) in new[]
                     {
                         (Units.AircraftKind.LightHeli,  0, 0f,   0f,   "항공 없음"),
                         (Units.AircraftKind.LightHeli,  2, 0f,   0f,   "경헬기 2기"),
                         (Units.AircraftKind.MediumHeli, 2, 0f,   0f,   "중형 헬기 2기"),
                         (Units.AircraftKind.Seat,       1, 0f,   0f,   "SEAT · 임계만"),
                         (Units.AircraftKind.Seat,       1, 0.6f, 0.3f, "SEAT · 감쇠+차단"),
                         (Units.AircraftKind.Lat,        1, 0.6f, 0.3f, "LAT 1기"),
                          (Units.AircraftKind.MediumHeli, 2, 0.6f, 0.3f, "중형 2 + LAT 1"),
                     })
            {
                var lost = new List<float>();
                var suppressed = new List<float>();
                var totals = new List<float>();
                int sorties = 0, retardant = 0, grounded = 0;
                float sortieCost = 0f;

                foreach (int seed in LargeFireSeeds)
                {
                    AirProbe probe = MeasureAircraft(seed, kind, count, damp, block,
                                                     label.StartsWith("중형 2 +"),
                                                     Units.AircraftKind.Lat);
                    lost.Add(probe.lost);
                    suppressed.Add(probe.suppressed);
                    totals.Add(probe.total);
                    sorties += probe.sorties;
                    sortieCost += probe.sortieCost;
                    retardant += probe.retardantCells;
                    grounded += probe.groundedSeeds;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-18} {1,9:F0} {2,9:F0} {3,5} {4,7:F0} {5,9:F0} {6,7} {7,9}",
                    label, Median(lost), Median(suppressed), sorties, sortieCost,
                    Median(totals), retardant, grounded));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 항공기가 실제로 뜨는지만 1시드로 빠르게 본다.
        /// 본 벤치는 25분이 걸리므로, 다 돌린 뒤에 "한 번도 안 떴다"를 보는 것은
        /// 이번 작업에서 이미 한 번 겪었다. 먼저 이걸로 확인하고 본 벤치를 돌린다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 1기 + LAT 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft (Probe)")]
        public static void RunAircraftProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed: LargeFireSeeds[0]);
            AdvanceMissionTo(mission, config, 11);
            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1, units.Station.Center);
            units.SpawnAircraftForTest(Units.AircraftKind.Lat, 1, units.Station.Center);

            var report = new StringBuilder();
            report.AppendLine($"[항공 프로브] 유효풍속 {grid.EffectiveWindSpeed:F0} · " +
                              $"이륙한계 {config.AircraftMaxWindSpeed:G} · 기체 {units.Aircraft.Count}기");

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            bool dispatched = false;
            float nextAirOrder = 0f, nextSample = 0f;

            for (float t = 0f; t < (config.MissionLimitGameHours * 60f + 30f) / toGameMin; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderAircraft(grid, units, config);
                }

                if (mission.ElapsedGameMinutes >= nextSample)
                {
                    nextSample = mission.ElapsedGameMinutes + 60f;
                    foreach (Units.Aircraft craft in units.Aircraft)
                        report.AppendLine($"  {grid.HourOfDay,5:F1}시 풍속 {grid.EffectiveWindSpeed,4:F0} " +
                                          $"{craft.Name,-8} " +
                                          $"{craft.Activity,-9} 적재 {craft.Load,6:F0}L " +
                                          $"출격 {craft.Sorties} · {craft.StatusText}");
                }
            }

            report.AppendLine($"[화선] 중심 ({grid.BurningCentroid.x:F0},{grid.BurningCentroid.y:F0}) · " +
                              $"확산방향 ({grid.SpreadDirection.x:F2},{grid.SpreadDirection.y:F2}) · " +
                              $"최대반경 {grid.MaxRadiusCells:F0}셀");
            report.AppendLine($"[결과] 출격 {units.TotalSorties}회 · " +
                              $"지연제 {grid.RetardantCellsApplied} · 막아낸 {grid.RetardantHeldCells} · 물띠 {grid.WetBlockCellsApplied} · " +
                              $"소실 {grid.LostCount} · 진화 {grid.SuppressedCount}");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 급수 속도 후보를 나란히 재서 "차오르는 급수"가 성능을 얼마나 깎는지 본다.
        ///
        /// 헬기 두 줄만 돌린다 — 급수 속도가 안 걸리는 SEAT·LAT를 같이 돌리면
        /// 시간만 두 배로 쓴다. 대형 화재 12시드·480분, 비화는 끈다.
        ///
        /// 만재 시간이 아니라 초당 L을 손잡이로 잡은 이유는 SimConfig 주석에 있다.
        /// 표에는 환산한 만재 초를 같이 찍는다 — 사람이 읽는 축은 그쪽이다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 호출부가 정하는 기종·대수. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Sweep Heli Scoop Rate")]
        public static void RunScoopSweepBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[급수 스윕] 대형 화재 12시드 · 미션 11 · 판 제한 {LimitLabel()} · 비화 끔");
            report.AppendLine(config.DescribeBalance());
            report.AppendLine();
            report.AppendLine("조건                       만재초  소실중앙  진화중앙  출격  점수중앙");

            foreach ((float light, float medium, string label) in new[]
                     {
                         // 예전값은 대조군이다. 순간 만재 시절의 대기 시간(양쪽 7.5초)을
                         // 그대로 재현하므로, 이 줄이 변경 전 수치를 되찾으면 손실은
                         // '차오르는 방식' 자체가 아니라 늘어난 초 수에서 온 것이 된다.
                         (120f, 400f,   "예전값 (경7.5초·중형7.5초)"),
                         (225f, 600f,   "빠름 (경4초·중형5초)"),
                         (150f, 375f,   "중간 (경6초·중형8초)"),
                         (112.5f, 375f, "채택 (경8초·중형8초)"),
                         (112.5f, 200f, "느린중형 (경8초·중형15초)"),
                     })
            {
                foreach ((Units.AircraftKind kind, int count, string unitLabel) in new[]
                         {
                             (Units.AircraftKind.LightHeli, 2, "경헬기 2기"),
                             (Units.AircraftKind.MediumHeli, 2, "중형 2기"),
                         })
                {
                    var lost = new List<float>();
                    var suppressed = new List<float>();
                    var totals = new List<float>();
                    int sorties = 0;

                    foreach (int seed in LargeFireSeeds)
                    {
                        AirProbe probe = MeasureAircraft(seed, kind, count,
                                                         lightScoopRate: light,
                                                         mediumScoopRate: medium);
                        lost.Add(probe.lost);
                        suppressed.Add(probe.suppressed);
                        totals.Add(probe.total);
                        sorties += probe.sorties;
                    }

                    float capacity = kind == Units.AircraftKind.MediumHeli
                        ? config.MediumHeliWater : config.LightHeliWater;
                    float rate = kind == Units.AircraftKind.MediumHeli ? medium : light;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-26} {1,6:F1} {2,9:F0} {3,9:F0} {4,5} {5,9:F0}",
                        $"{unitLabel} · {label.Split(' ')[0]}", capacity / rate,
                        Median(lost), Median(suppressed), sorties, Median(totals)));
                }
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 나무 배치의 계기 점검. 룩이 아니라 배치와 성능만 본다.
        ///
        ///   결정론 — 같은 시드로 두 번 만들면 내용 해시가 같아야 한다.
        ///   비용   — 최대 확대에서 행렬을 만드는 데 드는 시간과 그루 수.
        ///   소멸   — 셀이 타고 진화되는 동안 그 셀의 나무가 사라지는가.
        ///
        /// 배치모드에는 GPU가 없으므로 <b>그리는 비용은 못 잰다</b>. 여기서 재는 것은
        /// 매 프레임 CPU가 하는 일(보이는 셀 훑기 + 행렬 만들기)이다. 화면 프레임은
        /// 게임에서 F 키로 켜고 끄며 비교한다 — 그쪽 로그가 진짜 프레임 시간이다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Trees")]
        public static void RunTreeProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null)
            {
                Debug.LogError($"[나무] TreeLibrary를 찾지 못했다: {TreeLibraryPath}. " +
                               "Tools > ProjectBushfire > Create Tree Library 를 먼저 실행할 것.");
                return;
            }

            var report = new StringBuilder();
            report.AppendLine($"[나무 프로브] 시드 {config.Seed} · 셀 {config.CellSizeMeters:G}m");
            report.AppendLine($"  줌 범위 {config.ZoomMaxCellsVisible:G}~{config.ZoomMinCellsVisible:G}셀 " +
                              $"→ 확대도 0~100 (로그 대응)");
            report.AppendLine($"  나무 켜짐 확대도 {config.TreeShowZoomLevel:G} " +
                              $"(= {config.VisibleCellsAtZoomLevel(config.TreeShowZoomLevel):F1}셀) · " +
                              $"꺼짐 확대도 {config.TreeHideZoomLevel:G} " +
                              $"(= {config.VisibleCellsAtZoomLevel(config.TreeHideZoomLevel):F1}셀)");

            foreach (Render.TreeKind kind in library.Kinds)
            {
                if (kind?.fuel == null) continue;
                report.AppendLine($"  {kind.fuel.DisplayName,-12} {kind.treesPerCell}그루/셀 · " +
                                  $"높이 {kind.heightMeters:G}m · 수관 {kind.canopyRatio:P0} " +
                                  $"{kind.canopyShape} · 프리팹 " +
                                  $"{(kind.prefab == null ? "없음(프리미티브)" : kind.prefab.name)}");
            }

            // ── 1. 결정론 ────────────────────────────────────────────
            // 격자를 새로 만들고 스캐터도 새로 만든다. 캐시가 남아서 같아 보이는
            // 것이 아니라 해시에서 다시 나오는 것인지를 봐야 한다.
            ulong first = ScatterHash(config, library, out int firstTrees);
            ulong second = ScatterHash(config, library, out int secondTrees);

            SimConfig other = BuildScoringConfig(config.Seed + 1);
            ulong different = ScatterHash(other, library, out int otherTrees);

            report.AppendLine();
            report.AppendLine("── 결정론 ──");
            report.AppendLine($"  같은 시드 1회차  해시 {first:X16} · 그루 {firstTrees:N0}");
            report.AppendLine($"  같은 시드 2회차  해시 {second:X16} · 그루 {secondTrees:N0}");
            report.AppendLine($"  → {(first == second && firstTrees == secondTrees ? "일치" : "불일치 — 배치가 흔들린다")}");
            report.AppendLine($"  다른 시드        해시 {different:X16} · 그루 {otherTrees:N0}");
            report.AppendLine($"  → {(different != first ? "다름(정상)" : "같음 — 시드가 배치에 안 실린다")}");

            // ── 2. 빌드 비용 ─────────────────────────────────────────
            var grid = NewGrid(config);
            var scatter = new Render.TreeScatter();
            scatter.Bind(grid, config, library, null, 1f);

            if (!scatter.Ready)
            {
                report.AppendLine();
                report.AppendLine("[경고] 스캐터가 준비되지 않았다(재질 생성 실패). 비용 측정을 건너뛴다.");
                Debug.Log(report.ToString());
                return;
            }

            report.AppendLine();
            report.AppendLine("── 빌드 비용 (CPU만 · 배치모드라 그리지는 않는다) ──");
            report.AppendLine("화면세로  훑은셀      그루    인스턴스   ms/프레임");

            foreach (float visibleCells in new[]
                     {
                         config.ZoomMinCellsVisible,
                         config.VisibleCellsAtZoomLevel(config.TreeShowZoomLevel),
                         config.VisibleCellsAtZoomLevel(config.TreeHideZoomLevel),
                     })
            {
                MeasureScatter(grid, config, scatter, visibleCells, out int cells,
                               out int trees, out int instances, out float ms);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,7:F0} {1,8} {2,9} {3,11} {4,11:F3}",
                    visibleCells, cells, trees, instances, ms));
            }

            // ── 2.5 확대도 히스테리시스 ──────────────────────────────
            report.AppendLine();
            report.AppendLine("── 확대도 0→100→0 훑기 (상태가 바뀌는 지점만) ──");
            SweepZoom(config, library, report);

            // ── 3. 소멸 ──────────────────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 타고 진화되는 동안 나무가 사라지는가 ──");
            TraceTreeRemoval(config, library, report);

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 확대도를 0→100→0으로 훑으며 나무 표시가 뒤집히는 지점을 찍는다.
        ///
        /// 규격은 넷이다.
        ///   확대도 70 이상으로 확대해야 나타난다.
        ///   나타난 뒤에는 40까지 축소해도 남는다.
        ///   40 미만이면 사라진다.
        ///   0에서 40까지 확대하는 동안에는 안 보인다(켜는 조건은 70 하나뿐).
        /// 마지막 항목이 히스테리시스의 핵심이다 — 40을 지나는 것만으로 켜지면 안 된다.
        /// </summary>
        private static void SweepZoom(SimConfig config, Render.TreeLibrary library,
                                      StringBuilder report)
        {
            var grid = NewGrid(config);
            var scatter = new Render.TreeScatter();
            scatter.Bind(grid, config, library, null, 1f);

            report.AppendLine("  방향  확대도   셀    표시");

            bool previous = scatter.ShownByZoom;
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  시작 {0,7:F1} {1,6:F1} {2,7}", 0f,
                config.VisibleCellsAtZoomLevel(0f), previous ? "보임" : "안보임"));

            // 0 → 100 (확대)
            for (int step = 0; step <= 1000; step++)
            {
                float level = step * 0.1f;
                bool now = scatter.UpdateZoomVisibility(level);
                if (now == previous) continue;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  확대 {0,7:F1} {1,6:F1} {2,7}   ← 바뀜", level,
                    config.VisibleCellsAtZoomLevel(level), now ? "보임" : "안보임"));
                previous = now;
            }

            // 100 → 0 (축소)
            for (int step = 1000; step >= 0; step--)
            {
                float level = step * 0.1f;
                bool now = scatter.UpdateZoomVisibility(level);
                if (now == previous) continue;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  축소 {0,7:F1} {1,6:F1} {2,7}   ← 바뀜", level,
                    config.VisibleCellsAtZoomLevel(level), now ? "보임" : "안보임"));
                previous = now;
            }

            // 규격 대조. 눈으로 표를 읽는 대신 조건을 직접 물어본다.
            var fresh = new Render.TreeScatter();
            fresh.Bind(grid, config, library, null, 1f);

            bool offAt40 = !fresh.UpdateZoomVisibility(config.TreeHideZoomLevel);
            bool offJustUnderShow = !fresh.UpdateZoomVisibility(config.TreeShowZoomLevel - 0.1f);
            bool onAtShow = fresh.UpdateZoomVisibility(config.TreeShowZoomLevel);
            bool stillOnAtHide = fresh.UpdateZoomVisibility(config.TreeHideZoomLevel);
            bool offUnderHide = !fresh.UpdateZoomVisibility(config.TreeHideZoomLevel - 0.1f);

            report.AppendLine("  규격 대조");
            report.AppendLine($"    0에서 {config.TreeHideZoomLevel:G}까지 확대해도 안 보임 : {offAt40}");
            report.AppendLine($"    {config.TreeShowZoomLevel:G} 직전까지 안 보임          : {offJustUnderShow}");
            report.AppendLine($"    {config.TreeShowZoomLevel:G}에서 나타남               : {onAtShow}");
            report.AppendLine($"    나타난 뒤 {config.TreeHideZoomLevel:G}까지 축소해도 보임 : {stillOnAtHide}");
            report.AppendLine($"    {config.TreeHideZoomLevel:G} 미만이면 사라짐           : {offUnderHide}");

            bool allPass = offAt40 && offJustUnderShow && onAtShow && stillOnAtHide && offUnderHide;
            report.AppendLine($"    → {(allPass ? "규격대로다" : "규격과 다르다")}");
        }

        private const string TreeLibraryPath = "Assets/_Project/Data/TreeLibrary.asset";

        /// <summary>
        /// 프로브가 쓰는 화면비. 배치모드에는 화면이 없어 Camera.aspect가 기본값으로
        /// 잡히는데, 그 값으로 재면 화면에 담기는 가로가 실제와 달라 그루 수가
        /// 통째로 어긋난다. 실제 게임(16:9)과 같은 값으로 못 박는다.
        /// </summary>
        private const float ProbeAspect = 16f / 9f;

        /// <summary>격자와 스캐터를 새로 만들어 한 번 빌드한 내용 해시를 낸다.</summary>
        private static ulong ScatterHash(SimConfig config, Render.TreeLibrary library,
                                         out int trees)
        {
            var grid = NewGrid(config);
            var scatter = new Render.TreeScatter { TrackContentHash = true };
            scatter.Bind(grid, config, library, null, 1f);

            trees = scatter.BuildForTest(0, 0, 39, 39, 1f / 60f);
            return scatter.ContentHash;
        }

        /// <summary>같은 사각형을 여러 번 만들어 프레임당 비용을 낸다.</summary>
        private static void MeasureScatter(FireGrid grid, SimConfig config,
                                           Render.TreeScatter scatter, float visibleCells,
                                           out int cells, out int trees, out int instances,
                                           out float ms)
        {
            // 화면 가로세로비 16:9 기준. 세로 셀 수에서 사각형을 만든다.
            int half = Mathf.CeilToInt(visibleCells * 0.5f);
            int halfWide = Mathf.CeilToInt(visibleCells * 16f / 9f * 0.5f);

            int cx = grid.Width / 2;
            int cy = grid.Height / 2;

            int minX = Mathf.Max(0, cx - halfWide);
            int maxX = Mathf.Min(grid.Width - 1, cx + halfWide);
            int minY = Mathf.Max(0, cy - half);
            int maxY = Mathf.Min(grid.Height - 1, cy + half);

            scatter.TrackContentHash = false;   // 해시는 진단용이라 비용에 섞으면 안 된다

            // 첫 회는 페이드가 목표값으로 뛰는 회차라 성격이 다르다. 버린다.
            scatter.BuildForTest(minX, minY, maxX, maxY, 1f / 60f);

            const int Repeats = 30;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < Repeats; i++)
                scatter.BuildForTest(minX, minY, maxX, maxY, 1f / 60f);
            watch.Stop();

            cells = scatter.ScannedCells;
            trees = scatter.DrawnTrees;
            instances = scatter.DrawnInstances;
            ms = (float)watch.Elapsed.TotalMilliseconds / Repeats;
        }

        /// <summary>
        /// 셀 하나를 태우면서 그 셀의 나무가 어떻게 사라지는지 따라간다.
        ///
        /// 그루 수가 아니라 <b>크기 비율</b>을 봐야 한다 — 나무는 한 번에 없어지는 게
        /// 아니라 줄어들다 사라지므로, 줄어드는 동안에도 그루 수는 그대로다.
        /// 이 함정에 한 번 걸려 "안 사라진다"로 잘못 읽었다.
        ///
        /// 두 경로를 따로 본다. 끝까지 타는 셀(Burnt)과 도중에 진화되는 셀(Suppressed)은
        /// 사라지는 이유가 다르고, 후자가 튀기 쉬운 쪽이다.
        /// </summary>
        private static void TraceTreeRemoval(SimConfig config, Render.TreeLibrary library,
                                             StringBuilder report)
        {
            TraceOneCell(config, library, report, suppressAt: -1f);
            report.AppendLine();
            TraceOneCell(config, library, report, suppressAt: 0.5f);
        }

        /// <param name="suppressAt">
        /// 0~1이면 연소가 이만큼 진행됐을 때 물을 부어 진화시킨다. 음수면 끝까지 태운다.
        /// </param>
        private static void TraceOneCell(SimConfig config, Render.TreeLibrary library,
                                         StringBuilder report, float suppressAt)
        {
            var grid = NewGrid(config);
            var scatter = new Render.TreeScatter();
            scatter.Bind(grid, config, library, null, 1f);

            if (!scatter.Ready) { report.AppendLine("  스캐터 준비 실패."); return; }

            // 나무가 서는 연료 셀을 하나 찾는다. 없으면 볼 것도 없다.
            int targetX = -1, targetY = -1;
            for (int y = 2; y < grid.Height - 2 && targetX < 0; y++)
            {
                for (int x = 2; x < grid.Width - 2; x++)
                {
                    Render.TreeKind kind = library.KindFor(grid.GetCell(x, y).fuel);
                    if (kind == null || kind.treesPerCell <= 0) continue;
                    targetX = x; targetY = y; break;
                }
            }

            if (targetX < 0) { report.AppendLine("  나무가 서는 셀을 못 찾았다."); return; }

            Cell start = grid.GetCell(targetX, targetY);
            float burnSeconds = start.fuel.BurnSeconds;

            report.AppendLine($"  [{(suppressAt < 0f ? "끝까지 태움" : "도중에 진화")}] " +
                              $"셀 ({targetX},{targetY}) {start.fuel.DisplayName} · " +
                              $"연소시간 {burnSeconds:F0}s");
            report.AppendLine("      시각   상태          연료량   크기    그루");

            if (!grid.TryIgnite(targetX, targetY))
            {
                report.AppendLine("      착화 실패. 볼 것이 없다.");
                return;
            }

            float step = config.TickInterval;
            float limit = burnSeconds * 1.6f + 60f;
            float nextSample = 0f;
            bool suppressed = false;
            CellState lastState = CellState.Unburnt;

            for (float t = 0f; t < limit; t += step)
            {
                grid.Tick(step);

                // 진화 경로: 연소가 정한 만큼 진행되면 물을 붓는다.
                Cell now = grid.GetCell(targetX, targetY);
                if (suppressAt >= 0f && !suppressed && now.state == CellState.Burning &&
                    now.burnTimer <= burnSeconds * (1f - suppressAt))
                {
                    grid.ApplySuppressionWater(targetX, targetY, 100000f);
                    suppressed = true;
                }

                int trees = scatter.BuildForTest(targetX, targetY, targetX, targetY, step);
                now = grid.GetCell(targetX, targetY);
                float size = scatter.FadeAt(targetX, targetY);

                bool stateChanged = now.state != lastState;
                if (stateChanged || t >= nextSample)
                {
                    lastState = now.state;
                    nextSample = t + Mathf.Max(20f, burnSeconds * 0.2f);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,8:F1}s {1,-12} {2,8:F1} {3,7:F3} {4,6}",
                        t, now.state, now.fuelAmount, size, trees));
                }

                if (size <= 0.001f && now.state != CellState.Burning &&
                    now.state != CellState.Unburnt)
                {
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,8:F1}s {1,-12} {2,8:F1} {3,7:F3} {4,6}   ← 완전히 사라짐",
                        t, now.state, now.fuelAmount, size, trees));
                    return;
                }
            }

            Cell final = grid.GetCell(targetX, targetY);
            report.AppendLine($"      끝: 상태 {final.state} · " +
                              $"크기 {scatter.FadeAt(targetX, targetY):F3}");
        }

        /// <summary>
        /// 소방차 여러 대에 같은 지점을 찍었을 때 서로 겹치지 않고 흩어지는지 본다.
        ///
        /// 반드시 <b>UnitManager.SelectInBox → CommandAt</b>으로 넣는다. truck.OrderMove를
        /// 직접 부르면 분산 배치 코드가 통째로 빠져 "겹치지 않는다"는 결론이 그냥
        /// 안 돌아본 코드에 대한 것이 된다. 벤치의 Dispatch가 정확히 그 경로다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Truck Spread")]
        public static void RunSpreadProbe()
        {
            var report = new StringBuilder();

            foreach (float spacing in new[] { 0f, 4f })
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("unitSpacingCells").floatValue = spacing;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);

                report.AppendLine($"[분산 프로브] 간격 {spacing:G}셀 " +
                                  $"{(spacing <= 0f ? "(분산 끔 — 예전 동작)" : "")}");

                // 소방차 3대를 소방서에서 떼어 한 자리에 모아 둔다. 그래야 박스로
                // 소방차만 잡을 수 있다 — 소방서에는 헬기·불도저가 같이 서 있다.
                var trucks = new List<Units.FireTruck>();
                foreach (Units.FireTruck truck in units.Trucks) trucks.Add(truck);
                if (trucks.Count < 3)
                {
                    report.AppendLine($"  소방차가 {trucks.Count}대뿐이다. 3대가 필요하다.");
                    Debug.Log(report.ToString());
                    return;
                }

                var staging = new Vector2(40f, 40f);
                for (int i = 0; i < 3; i++)
                {
                    trucks[i].TeleportForTest(staging + new Vector2(i, 0f));
                    trucks[i].SetAnchorForTest(staging + new Vector2(i, 0f));
                }

                // 목표 지점 '위'에 헬기를 세운다. 소방차가 헬기와도 안 겹쳐야 한다.
                //
                // AddAircraft가 기지 좌표에 주기 오프셋을 더해 배치하므로 그만큼 빼서 넘긴다.
                // 오프셋은 UnitManager.AircraftPadOffset에서 받는다 — 손으로 (6,-3)을 들고
                // 있다가 자리가 (10,-5.5)로 바뀐 뒤 (4,-2.5)셀 어긋나 선 적이 있다.
                // 처음에는 목표 좌표를 그냥 넘겼는데 헬기가 6.7셀 떨어진 곳에 서서,
                // 간격 조건에 애초에 걸리지 않았다 — 통과했지만 아무것도 검증하지 않았다.
                var target = new Vector2Int(60, 60);
                Vector2 craftOffset = units.AircraftPadOffset(units.Aircraft.Count);
                units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1,
                                           new Vector2(target.x + 0.5f, target.y + 0.5f)
                                           - craftOffset);

                // 드래그 선택 → 우클릭. 실제 플레이어 경로다.
                units.SelectInBox(staging - Vector2.one * 3f, staging + Vector2.one * 5f);

                int selectedTrucks = 0;
                foreach (Units.Unit unit in units.Selected)
                    if (unit is Units.FireTruck) selectedTrucks++;

                report.AppendLine($"  박스 선택: {units.Selected.Count}개 (소방차 {selectedTrucks}대)");
                report.AppendLine($"  명령: ({target.x},{target.y})");
                report.AppendLine($"  → {units.CommandAt(grid, target, useRoads: false)}");

                // 도착할 때까지 돌린다. 이동만 보면 되므로 격자는 안 태운다.
                float step = config.TickInterval;
                for (float t = 0f; t < 600f; t += step) units.Tick(step, grid);

                report.AppendLine("    소방차      위치            담당구역        목표까지");
                for (int i = 0; i < 3; i++)
                {
                    Units.FireTruck truck = trucks[i];
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,-10} ({1,6:F1},{2,6:F1}) ({3,6:F1},{4,6:F1}) {5,8:F1}셀",
                        truck.Name, truck.Position.x, truck.Position.y,
                        truck.CommandAnchor.x, truck.CommandAnchor.y,
                        Vector2.Distance(truck.Position,
                                         new Vector2(target.x + 0.5f, target.y + 0.5f))));
                }

                report.AppendLine("    서로 거리");
                for (int a = 0; a < 3; a++)
                {
                    for (int b = a + 1; b < 3; b++)
                    {
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "      {0} ↔ {1}   {2:F2}셀", trucks[a].Name, trucks[b].Name,
                            Vector2.Distance(trucks[a].Position, trucks[b].Position)));
                    }
                }

                foreach (Units.Aircraft craft in units.Aircraft)
                {
                    for (int a = 0; a < 3; a++)
                    {
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "      {0} ↔ {1}   {2:F2}셀", trucks[a].Name, craft.Name,
                            Vector2.Distance(trucks[a].Position, craft.Position)));
                    }
                }

                // 담당 구역이 정말 흩어졌는지. 한 점이면 배치가 의미를 잃는다.
                float anchorSpread = 0f;
                for (int a = 0; a < 3; a++)
                    for (int b = a + 1; b < 3; b++)
                        anchorSpread = Mathf.Max(anchorSpread,
                            Vector2.Distance(trucks[a].CommandAnchor, trucks[b].CommandAnchor));

                report.AppendLine($"    담당구역 최대 간격 {anchorSpread:F2}셀 " +
                                  $"→ {(anchorSpread > 0.01f ? "흩어짐" : "한 점 — 배치가 무의미")}");
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 대원 시작 배치를 바꾼 것이 판 결과를 흔드는가.
        ///
        /// A/B는 코드를 뒤집어 두 번 돌린다. 시작 상태는 SimConfig 값이 아니라
        /// <c>UnitManager.Spawn</c>이 정하는 것이라 애셋 손잡이가 없고, 벤치 전용
        /// static 스위치를 두면 병렬 벤치와 얽힌다.
        ///
        /// 출동은 반드시 <b>SelectInBox → CommandAt</b>이다. 이 변경의 실제 효과가
        /// 정확히 그 경로에서만 나타나기 때문이다 — 박스 선택은 탑승한 대원을
        /// 건너뛰므로(UnitManager.SelectInBox), 대원이 차에서 시작하면 우클릭
        /// 명령을 아예 안 받고, 내려서 시작하면 같은 명령에 도보로 끌려간다.
        /// truck.OrderMove를 직접 부르는 옛 Dispatch로는 이 차이가 0으로 나온다.
        ///
        /// 비화는 끈다. 대원이 걷는 것만으로 난수 흐름이 갈라져 화재 전개가 통째로
        /// 달라지면 A/B가 아니라 잡음을 재는 것이 된다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 경헬기 1기 + 중형 헬기 1기 + SEAT 1기 + LAT 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Crew Start Bench")]
        public static void RunCrewStartBench()
        {
            var report = new StringBuilder();
            report.AppendLine($"[대원 시작 배치] 대형 화재 5시드 · 미션 11 · 판 제한 {LimitLabel()} · 비화 끔");
            report.AppendLine("출동 = 격자 전체 드래그 선택(SelectInBox) → 화점 우클릭(CommandAt)");
            report.AppendLine();
            report.AppendLine("  시드     소실    진화   진화율     점수   보정전점수  순직 차량  대원시작  대원이동(셀)");
            report.AppendLine("  ※ 점수는 0에서 막힌다(Mathf.Max). 0끼리 비교가 안 되므로 보정 전 값을 같이 찍는다.");

            var lost = new List<int>();
            var suppressed = new List<int>();
            var scores = new List<float>();

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, seed);

                // 항공기를 붙여 둔다. 프로필이 없으면 한 기도 안 생기는데,
                // 그 상태로는 기지 주기 자리를 바꿔도 결과가 움직일 수 없다 —
                // 계기가 대상에 안 닿는 것을 "변화 없음"으로 읽으면 안 된다.
                units.SpawnAircraftForTest(Units.AircraftKind.LightHeli, 1, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.Seat, 1, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.Lat, 1, units.Station.Center);
                AdvanceMissionTo(mission, config, 11);

                // 시작 상태를 판정하기 전에 찍어 둔다. 걸어간 거리를 재려면
                // 출발점이 있어야 한다.
                Units.CrewSquad crew = units.Crew;
                bool startedAboard = crew != null && crew.IsAboard;
                Vector2 crewStart = crew != null ? crew.Position : Vector2.zero;

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

                bool ordered = false;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);
                    units.Tick(step, grid);
                    mission.Tick(step, grid, units, units.Station);

                    if (mission.Phase == Game.MissionPhase.Report) break;
                    if (mission.Phase != Game.MissionPhase.Active) continue;

                    // 한 번만 몰아 준다. 되풀이해서 몰면 전원이 매번 한 점으로
                    // 끌려가 담당 구역이 의미를 잃는다(Measure Truck Spread 주석 참조).
                    if (!ordered && mission.ElapsedGameMinutes >= 10f)
                    {
                        ordered = true;
                        DispatchByCommand(grid, units, config);
                    }
                }

                float rate = grid.SuppressedCount + grid.LostCount > 0
                    ? grid.SuppressedCount * 100f / (grid.SuppressedCount + grid.LostCount) : 0f;

                float walked = crew != null ? Vector2.Distance(crew.Position, crewStart) : 0f;

                lost.Add(grid.LostCount);
                suppressed.Add(grid.SuppressedCount);
                scores.Add(mission.Score.Total);

                Game.MissionScore score = mission.Score;

                // 0에서 막히기 전의 값. 바닥을 친 시드끼리도 갈리는지 보려면 이게 있어야 한다.
                float uncapped = score.RawScore * score.Multiplier
                                 - score.ScaleCost - score.CrewDeathPenalty
                                 - score.TruckLossPenalty;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,6} {1,8} {2,7} {3,7:F2}% {4,8:F0} {5,11:F0} {6,5} {7,4}  {8,-8} {9,8:F1}",
                    seed, grid.LostCount, grid.SuppressedCount, rate, score.Total, uncapped,
                    score.CrewDeaths, score.TrucksLost,
                    startedAboard ? "탑승" : "하차", walked));
            }

            // 결과가 이봉분포라 열마다 따로 낸 중앙값은 서로 다른 시드에서 온다.
            // 위에 시드별로 다 찍어 뒀으니 중앙값은 참고로만 본다.
            lost.Sort(); suppressed.Sort(); scores.Sort();

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "중앙값  소실 {0} · 진화 {1} · 점수 {2:F0}",
                lost[lost.Count / 2], suppressed[suppressed.Count / 2],
                scores[scores.Count / 2]));
            report.AppendLine("  ※ 열마다 따로 낸 중앙값이라 서로 다른 시드에서 온다. 시드별 줄을 볼 것.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 분산 배치가 판 결과를 얼마나 바꾸는지. 대형 화재 1시드·480분.
        ///
        /// 여기서도 반드시 CommandAt으로 출동시킨다. 기존 Dispatch는 소방차마다
        /// 제 앞의 불을 따로 골라 truck.OrderMove를 직접 부르므로 애초에 겹치지 않고,
        /// 분산 코드도 안 밟는다 — 그 벤치로는 이 변경이 0으로 나올 수밖에 없다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Truck Spread")]
        public static void RunSpreadBench()
        {
            var report = new StringBuilder();
            report.AppendLine($"[분산 배치] 대형 화재 1시드 · 미션 11 · 판 제한 {LimitLabel()} · 비화 끔");
            report.AppendLine("출동은 드래그 선택 → 우클릭(CommandAt) 경로로 넣는다.");
            report.AppendLine();
            report.AppendLine("간격    소실    진화   진화율   점수");

            foreach (float spacing in new[] { 0f, 4f, 8f })
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.FindProperty("unitSpacingCells").floatValue = spacing;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                AdvanceMissionTo(mission, config, 11);

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

                float nextOrder = 0f;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);
                    units.Tick(step, grid);
                    mission.Tick(step, grid, units, units.Station);

                    if (mission.Phase == Game.MissionPhase.Report) break;
                    if (mission.Phase != Game.MissionPhase.Active) continue;

                    // 한 번만 몰아 준다. 그 뒤로는 소방차가 각자의 담당 구역에서
                    // 알아서 일한다 — 담당 구역이 흩어진 효과를 보려면 이래야 한다.
                    //
                    // 처음에는 10분마다 다시 몰아 줬는데, 그러면 매번 전원이 한 점으로
                    // 다시 끌려가 담당 구역이 의미를 잃는다. 세 조건 전부 진화 2~9셀에
                    // 점수 0으로 바닥을 쳐서 분산의 효과가 잴 수 있는 양이 아니었다.
                    if (nextOrder >= 0f && mission.ElapsedGameMinutes >= 10f)
                    {
                        nextOrder = -1f;
                        DispatchByCommand(grid, units, config);
                    }
                }

                float rate = grid.SuppressedCount + grid.LostCount > 0
                    ? grid.SuppressedCount * 100f / (grid.SuppressedCount + grid.LostCount) : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4:F0} {1,7} {2,7} {3,7:F2}% {4,7:F0}",
                    spacing, grid.LostCount, grid.SuppressedCount, rate, mission.Score.Total));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 플레이어처럼 출동시킨다 — 전부 드래그로 잡아 한 점에 우클릭.
        ///
        /// <b>분산 배치(SelectInBox → CommandAt)가 도는 자리는 이 파일에 셋이다</b> —
        /// 여기 · Probe Truck Spread · Probe Mixed Spread. CommandAt 호출은
        /// 15곳인데 바로 앞에 SelectInBox가 붙은 것은 그 셋뿐이고, 나머지는
        /// 앞서 잡아 둔 선택을 쓴다.
        /// </summary>
        private static void DispatchByCommand(FireGrid grid, Units.UnitManager units,
                                              SimConfig config)
        {
            if (!grid.TryFindSuppressibleCell(units.Station.Center, 400f, out Vector2Int fire))
                return;

            // 소방차가 흩어져 있어도 한 번에 잡히도록 격자 전체를 박스로 친다.
            units.SelectInBox(Vector2.zero, new Vector2(grid.Width, grid.Height));
            units.CommandAt(grid, fire, useRoads: true);
        }

        /// <summary>
        /// 기울인 원근 카메라의 화면 좌표 → 격자 좌표 변환이 맞는지, 그리고
        /// 기울기별로 화면에 뭐가 담기는지 잰다.
        ///
        /// 클릭 검사는 왕복으로 한다 — 격자 좌표를 골라 월드로 올린 뒤 카메라로
        /// 화면에 투영하고, 그 화면 좌표를 다시 격자로 되돌려 처음과 비교한다.
        /// 고도가 있는 곳이 가장 잘 틀린다. 평면 하나와 자르던 옛 방식은 산 위에서
        /// 몇 셀씩 밀리는데, 평지에서만 재면 그게 안 보인다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Camera")]
        public static void RunCameraProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var grid = NewGrid(config);
            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);

            var report = new StringBuilder();
            report.AppendLine($"[카메라 프로브] 시드 {config.Seed} · " +
                              $"기울기 {config.CameraTiltDegrees:F1}도 · " +
                              $"시야각 {config.CameraFieldOfView:F1}도 · 원근");

            // ── 기울기 × 줌별로 화면에 담기는 범위 ────────────────────
            report.AppendLine();
            report.AppendLine("── 화면에 담기는 지면 범위 (기준 세로 = 화면 중앙 축척) ──");
            report.AppendLine("기울기  기준세로   높이     가까운끝   먼끝    실제세로");

            var so = new SerializedObject(config);
            float originalTilt = config.CameraTiltDegrees;

            foreach (float tilt in new[] { 25f, 35f, 45f })
            {
                so.FindProperty("cameraTiltDegrees").floatValue = tilt;
                so.ApplyModifiedPropertiesWithoutUndo();

                foreach (float cells in new[] { config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible })
                {
                    float height = config.CameraHeightForVisibleCells(cells);
                    config.GroundSpanAt(height, out float near, out float far);

                    float cellSize = config.CellSizeMeters;
                    string farText = float.IsInfinity(far) ? "지평선" : $"{far / cellSize,8:F0}";
                    string spanText = float.IsInfinity(far)
                        ? "     ∞" : $"{(far - near) / cellSize,8:F0}";

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,5:F0}도 {1,8:F0}셀 {2,7:F0}m {3,10:F0} {4} {5}",
                        tilt, cells, height, near / cellSize, farText, spanText));
                }
            }

            // ── 기울기별 클릭 좌표 ───────────────────────────────────
            // 예전에 기울기를 낮추면 카메라가 산속에 들어가 클릭이 통째로
            // 어긋난 적이 있다(높이를 기준 지면에서 쟀기 때문). 낮은 각도까지 훑는다.
            report.AppendLine();
            report.AppendLine("── 기울기별 화면 클릭 ↔ 격자 좌표 오차 ──");
            report.AppendLine("기울기   최대오차(셀)      m   능선에 가림");

            foreach (float tilt in new[] { 15f, 25f, 35f, 45f, 60f, 75f, 90f })
            {
                so.FindProperty("cameraTiltDegrees").floatValue = tilt;
                so.ApplyModifiedPropertiesWithoutUndo();

                MeasureClickError(config, tilt, out float tiltWorst, out int tiltBlocked);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,5:F0}도 {1,12:F4} {2,6:F2} {3,10} {4}",
                    tilt, tiltWorst, tiltWorst * config.CellSizeMeters, tiltBlocked,
                    tiltWorst < 0.5f ? "" : "  ← 다른 칸을 찍는다"));
            }

            report.AppendLine("  오차가 셀 반 칸(0.5) 미만이면 의도한 칸을 찍는다.");
            report.AppendLine("  '가림'은 능선에 막혀 클릭 자체가 안 되는 지점 수다(7곳 중).");

            so.FindProperty("cameraTiltDegrees").floatValue = originalTilt;
            so.ApplyModifiedPropertiesWithoutUndo();

            // ── 최대 확대에서 무엇이 얼마나 크게 보이는가 ────────────
            //
            // "나무를 알아볼 수 있는가"는 셀 수가 아니라 화면에서 몇 픽셀이냐로
            // 판단해야 한다. 1080p 기준으로 환산해 둔다.
            {
                float cells = config.ZoomMinCellsVisible;
                float height = config.CameraHeightForVisibleCells(cells);
                float clamped = Mathf.Max(config.CameraMinHeightMeters, height);
                float groundSpan = cells * config.CellSizeMeters;

                var euc = FindKind(library, "유칼립투스");

                report.AppendLine();
                report.AppendLine("── 최대 확대에서 (1080p 기준) ──");
                report.AppendLine($"  화면 세로 {cells:F0}셀 = {groundSpan:F0}m");
                report.AppendLine($"  카메라 높이 {height:F1}m" +
                                  (clamped > height + 0.01f
                                      ? $" → 최소 높이 {clamped:F1}m로 올라감" : " (최소 높이에 안 걸림)"));

                if (euc != null)
                {
                    float canopyPx = euc.canopyRadiusMeters * 2f / groundSpan * 1080f;
                    float trunkPx = euc.trunkRadiusMeters * 2f / groundSpan * 1080f;

                    report.AppendLine($"  나무 높이 {euc.heightMeters:F0}m · " +
                                      $"카메라가 나무 위로 {clamped - euc.heightMeters:F0}m");
                    report.AppendLine($"  수관 폭 {euc.canopyRadiusMeters * 2f:F1}m = {canopyPx:F0}px · " +
                                      $"줄기 폭 {euc.trunkRadiusMeters * 2f:F1}m = {trunkPx:F0}px");

                    // 12각 수관이 원에서 벗어나는 정도. r(1-cos(180/n)).
                    float r = canopyPx * 0.5f;
                    float deviation = r * (1f - Mathf.Cos(Mathf.PI / 12f));
                    float facet = 2f * r * Mathf.Sin(Mathf.PI / 12f);

                    report.AppendLine($"  12각 수관: 실루엣이 원에서 {deviation:F1}px 벗어남 · " +
                                      $"면 하나 폭 {facet:F0}px");
                    report.AppendLine($"   6각 줄기: 면 하나 폭 " +
                                      $"{2f * trunkPx * 0.5f * Mathf.Sin(Mathf.PI / 6f):F0}px");
                }

                report.AppendLine($"  솎아내기: 시작 거리 {config.TreeThinStartCells:G}셀 · " +
                                  $"이 줌에서 보이는 범위가 {cells:F0}셀이라 " +
                                  $"{(cells < config.TreeThinStartCells ? "전부 단계 0(안 솎음)" : "솎임")}");
            }

            // ── 클릭 좌표 왕복 검사 ──────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 화면 클릭 ↔ 격자 좌표 왕복 오차 ──");
            report.AppendLine("카메라를 지점 위에 놓고 화면 정중앙을 클릭한 셈으로 잰다.");
            report.AppendLine("지점            고도    되돌린 좌표        오차(셀)");

            int w = grid.Width, h = grid.Height;
            var samples = new List<(string name, int x, int y)>
            {
                ("좌하단 귀퉁이", 6, 6),
                ("우하단 귀퉁이", w - 7, 6),
                ("좌상단 귀퉁이", 6, h - 7),
                ("우상단 귀퉁이", w - 7, h - 7),
                ("중앙", w / 2, h / 2),
            };

            // 가장 높은 산과 가장 낮은 골짜기를 찾아 붙인다. 고도차가 있는 곳이
            // 정확히 옛 방식이 틀리던 지점이다.
            int highX = w / 2, highY = h / 2, lowX = w / 2, lowY = h / 2;
            float highest = float.MinValue, lowest = float.MaxValue;
            for (int y = 6; y < h - 6; y++)
            {
                for (int x = 6; x < w - 6; x++)
                {
                    float e = grid.GetCell(x, y).elevation;
                    if (e > highest) { highest = e; highX = x; highY = y; }
                    if (e < lowest) { lowest = e; lowX = x; lowY = y; }
                }
            }

            samples.Add(("가장 높은 산", highX, highY));
            samples.Add(("가장 낮은 골짜기", lowX, lowY));

            float worst = 0f;
            int occluded = 0;

            foreach ((string name, int sx, int sy) in samples)
            {
                float error = RoundTripError(grid, config, sx, sy, out Vector2 back);

                // 능선에 가려 안 보이는 지점은 변환 오차가 아니다. 광선이 목표보다
                // 앞에서 지형에 막힌 것이라 애초에 클릭할 수 없는 자리다.
                // 둘을 같은 칸에 적으면 "변환이 틀렸다"로 잘못 읽는다.
                bool blocked = error > 1.5f;
                if (blocked) occluded++;
                else worst = Mathf.Max(worst, error);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-16} {1,6:F0}m ({2,6:F2},{3,6:F2}) {4,10:F4} {5}",
                    name, grid.GetCell(sx, sy).elevation, back.x, back.y,
                    error, blocked ? "  ← 능선에 가려 안 보임" : ""));
            }

            // 판정 기준은 '같은 셀을 찍는가'다. 셀 반 칸보다 작으면 클릭은 의도한
            // 칸에 떨어진다. 소수점까지 0을 요구하면 봉우리를 스치는 광선처럼
            // 원래 수 m 오차가 나는 자리에서 통과할 수 없다.
            report.AppendLine($"  보이는 지점 최대 오차 {worst:F4}셀 " +
                              $"({worst * config.CellSizeMeters:F1}m) " +
                              $"→ {(worst < 0.5f ? "같은 셀 — 일치" : "다른 셀 — 어긋난다")}");
            report.AppendLine($"  능선에 가린 지점 {occluded}개 " +
                              $"(변환 문제가 아니라 이 시점의 성질이다)");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 격자 좌표 → 월드(지형 표면) → 화면 → 다시 격자. 처음과 끝의 차이를 낸다.
        ///
        /// 카메라를 코드로 세워 실제 게임과 같은 자세(기울기·시야각·원근)를 만든다.
        /// 배치모드라 화면이 없으므로 카메라 하나를 임시로 만들어 쓴다.
        /// </summary>
        private static float RoundTripError(FireGrid grid, SimConfig config,
                                            int cellX, int cellY, out Vector2 back)
        {
            back = Vector2.zero;

            var holder = new GameObject("ProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var rendererHolder = new GameObject("ProbeTerrain");
            rendererHolder.AddComponent<MeshFilter>();
            rendererHolder.AddComponent<MeshRenderer>();
            var renderer = rendererHolder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"));
                renderer.Bind(grid, config);

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;

                // 그 셀을 화면 정중앙에 두는 카메라 자세.
                float height = config.CameraHeightForVisibleCells(config.ZoomMinCellsVisible * 2f);
                float back2 = height / Mathf.Tan(tilt * Mathf.Deg2Rad);

                // 게임과 같은 규칙으로 세운다 — 높이는 지표에서 잰다.
                float focusSurface = renderer.SurfaceHeightAtGrid(cellX + 0.5f, cellY + 0.5f);
                var focus = new Vector3((cellX + 0.5f) * cellSize, 0f, (cellY + 0.5f) * cellSize);

                camera.orthographic = false;
                camera.fieldOfView = config.CameraFieldOfView;
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = height * 60f + 100000f;
                camera.transform.SetPositionAndRotation(
                    focus + new Vector3(0f, focusSurface + height, -back2),
                    Quaternion.Euler(tilt, 0f, 0f));

                // 그 셀의 지형 표면 위 한 점을 화면에 투영한다.
                var world = new Vector3((cellX + 0.5f) * cellSize, focusSurface,
                                        (cellY + 0.5f) * cellSize);

                Vector3 screen = camera.WorldToScreenPoint(world);
                if (screen.z <= 0f) return float.MaxValue;   // 카메라 뒤

                if (!renderer.TryRayToGridPoint(camera.ScreenPointToRay(screen), out back))
                    return float.MaxValue;

                return Vector2.Distance(back, new Vector2(cellX + 0.5f, cellY + 0.5f));
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(rendererHolder);
            }
        }

        /// <summary>
        /// 나무 표시 판정과 셀 훑기가 원근 카메라에서 무엇을 근거로 도는지 그대로 찍는다.
        ///
        /// 원근으로 바꾼 직후 나무가 한 그루도 안 나왔다. 확대도 100인데 표시중이
        /// False였고 훑은 셀도 0이었다. 원인은 부등호가 아니라 <b>좌변</b>이었다 —
        /// 스캐터가 카메라 높이에서 확대도를 되돌려 냈는데, 카메라 높이를 지표
        /// 기준으로 바꾸면서 그 값에 지형 고도가 섞였다.
        ///
        /// 그래서 이 프로브는 결론만 찍지 않고 비교식의 양변을 다 찍는다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Tree Visibility")]
        public static void RunTreeVisibilityProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null) { Debug.LogError("[나무] TreeLibrary가 없다."); return; }

            var grid = NewGrid(config);

            var report = new StringBuilder();
            report.AppendLine($"[나무 가시성] 기울기 {config.CameraTiltDegrees:F0}도 · " +
                              $"시야각 {config.CameraFieldOfView:F0}도 · 원근");
            report.AppendLine($"  켜짐 임계 확대도 {config.TreeShowZoomLevel:G} · " +
                              $"꺼짐 임계 확대도 {config.TreeHideZoomLevel:G}");
            report.AppendLine($"  화면비 {ProbeAspect:F3} (16:9 고정 — 배치모드 기본값은 못 믿는다)");
            report.AppendLine();
            report.AppendLine("표시 판정  좌변 = ZoomLevelAt(러너의 화면세로셀) · 우변 = 임계");
            report.AppendLine("셀 훑기    화면 아홉 점의 광선을 지형 표면에 떨궈 감싼 사각형");
            report.AppendLine();
            report.AppendLine("지도 16곳에서 재서 최소/중앙/최대로 낸다. 한 자리 값은 대표가 못 된다.");
            report.AppendLine();
            report.AppendLine("목표확대도  세로셀 |       훑은 셀      |         그루 수       | 드로우 최대삼각형");
            report.AppendLine("                   |  최소   중앙   최대 |   최소   중앙    최대 |  콜");

            var holder = new GameObject("VisProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("VisProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(
                    AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                        "Assets/_Project/Data/FirePalette.asset"), library);
                renderer.Bind(grid, config);

                var scatter = new Render.TreeScatter();
                scatter.Bind(grid, config, library, terrainHolder.transform, config.TerrainExaggeration);

                report.AppendLine();
                report.AppendLine("── 렌더 설정 (추측 말고 실제 값) ──");
                report.AppendLine(scatter.DescribeRenderSetup());
                report.AppendLine();

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;

                // 한 자리만 재면 안 된다. 화면에 담기는 범위는 카메라가 어디에
                // 서 있느냐에 따라 크게 달라진다 — 오르막을 보면 광선이 금방 막히고
                // 내리막을 보면 멀리까지 간다. 지도 한가운데 한 점으로 쟀다가
                // 실제 게임(20,847그루)을 5,970으로 보고했다. 여러 자리를 훑어
                // 최소·중앙·최대로 낸다.
                var spots = new List<Vector2>();
                for (int sy = 1; sy <= 4; sy++)
                    for (int sx = 1; sx <= 4; sx++)
                        spots.Add(new Vector2(grid.Width * sx / 5f, grid.Height * sy / 5f));

                foreach (float targetLevel in new[] { 100f, 70f, 40f })
                {
                    float cells = config.VisibleCellsAtZoomLevel(targetLevel);
                    float height = config.CameraHeightForVisibleCells(cells);
                    float back = height / Mathf.Tan(tilt * Mathf.Deg2Rad);

                    var cellCounts = new List<float>();
                    var treeCounts = new List<float>();
                    var triangleCounts = new List<float>();
                    int maxDrawCalls = 0;

                    foreach (Vector2 spot in spots)
                    {
                        float spotSurface = renderer.SurfaceHeightAtGrid(spot.x, spot.y);

                        camera.orthographic = false;
                        camera.fieldOfView = config.CameraFieldOfView;
                        camera.aspect = ProbeAspect;
                        camera.nearClipPlane = Mathf.Max(0.3f, height * 0.02f);
                        camera.farClipPlane = height * 60f + 100000f;
                        camera.transform.SetPositionAndRotation(
                            new Vector3(spot.x * cellSize, spotSurface + height,
                                        spot.y * cellSize - back),
                            Quaternion.Euler(tilt, 0f, 0f));

                        bool spotRect = renderer.TryVisibleCellRect(
                            camera, out int sx0, out int sy0, out int sx1, out int sy1);

                        // 다시 만드는 게 없어질 때까지 돌린다. 두 번만 돌렸다가
                        // 줌 페이드가 아직 0 근처라 그루 0으로 찍힌 자리가 있었다.
                        int quiet = 0;
                        for (int i = 0; i < 3000 && quiet < 5; i++)
                        {
                            scatter.Draw(camera, 1f / 60f, cells, spotRect, sx0, sy0, sx1, sy1);
                            quiet = scatter.RebuiltChunks == 0 ? quiet + 1 : 0;
                        }

                        cellCounts.Add(scatter.ScannedCells);
                        treeCounts.Add(scatter.DrawnTrees);
                        triangleCounts.Add(scatter.TrianglesSubmitted);
                        maxDrawCalls = Mathf.Max(maxDrawCalls, scatter.DrawCalls);
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,9:F0} {1,7:F1} {2,7:F0} {3,7:F0} {4,7:F0} | {5,8:F0} {6,8:F0} {7,8:F0} | {8,5} {9,12:N0}",
                        targetLevel, cells,
                        Mathf.Min(cellCounts.ToArray()), Median(cellCounts),
                        Mathf.Max(cellCounts.ToArray()),
                        Mathf.Min(treeCounts.ToArray()), Median(treeCounts),
                        Mathf.Max(treeCounts.ToArray()),
                        maxDrawCalls, Mathf.Max(triangleCounts.ToArray())));
                }

                // 판정 재료는 표와 따로 한 줄. 확대도 → 임계 비교의 좌변·우변이다.
                {
                    float cells = config.VisibleCellsAtZoomLevel(100f);
                    float height = config.CameraHeightForVisibleCells(cells);
                    float surface = renderer.SurfaceHeightAtGrid(grid.Width * 0.5f,
                                                                 grid.Height * 0.5f);

                    report.AppendLine();
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  확대도 100 기준 판정 재료 — 지표Y {0:F0} · 높이 {1:F0} · " +
                        "카메라Y {2:F0} · 좌변(확대도) {3:F1} · 우변(켜짐임계) {4:F0}",
                        surface, height, surface + height,
                        config.ZoomLevelAt(cells), config.TreeShowZoomLevel));
                }

                // ── 확대도 100에서 켜기/끄기 비용 ───────────────────
                // 그루 수가 0이면 아무것도 안 재는 것이라, 위에서 0이 아닌 것을
                // 확인한 뒤에 잰다.
                {
                    float cells = config.VisibleCellsAtZoomLevel(100f);
                    float height = config.CameraHeightForVisibleCells(cells);
                    float back = height / Mathf.Tan(tilt * Mathf.Deg2Rad);

                    // 지도 한가운데. CPU 비용은 자리에 따라 그루 수만큼만 달라지므로
                    // 대표 한 자리에서 재고, 그루 수를 같이 적어 환산할 수 있게 한다.
                    float focusX = grid.Width * 0.5f;
                    float focusY = grid.Height * 0.5f;
                    float surface = renderer.SurfaceHeightAtGrid(focusX, focusY);

                    camera.aspect = ProbeAspect;
                    camera.transform.SetPositionAndRotation(
                        new Vector3(focusX * cellSize, surface + height, focusY * cellSize - back),
                        Quaternion.Euler(tilt, 0f, 0f));

                    bool hasRect = renderer.TryVisibleCellRect(
                        camera, out int rx0, out int ry0, out int rx1, out int ry1);

                    report.AppendLine();
                    report.AppendLine("── 확대도 100에서 나무 켜기/끄기 (CPU만 · 200회 평균) ──");
                    report.AppendLine("상태    ms/프레임    그루      삼각형");

                    foreach (bool on in new[] { true, false })
                    {
                        scatter.Enabled = on;
                        scatter.Draw(camera, 1f / 60f, cells, hasRect, rx0, ry0, rx1, ry1);

                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < 200; i++)
                            scatter.Draw(camera, 1f / 60f, cells, hasRect, rx0, ry0, rx1, ry1);
                        watch.Stop();

                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "{0,-6} {1,9:F3} {2,8} {3,11:N0}", on ? "켬" : "끔",
                            watch.Elapsed.TotalMilliseconds / 200.0, scatter.DrawnTrees,
                            scatter.TrianglesSubmitted));
                    }

                    scatter.Enabled = true;
                }
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 청크 캐시가 실제로 일을 덜어 주는지, 청크 크기를 얼마로 할지 잰다.
        ///
        /// 세 가지 상황을 따로 잰다. 하나로 뭉뚱그리면 "캐시가 듣는다"는 결론이
        /// 어느 상황에서 나온 것인지 알 수 없다.
        ///   정지    카메라도 안 움직이고 셀도 안 변한다. 여기가 0에 가까워야 성공이다
        ///   이동    카메라가 계속 움직인다. 새로 들어오는 청크를 다시 만든다
        ///   화재    대형 화재가 번지는 중. 셀이 계속 변해 청크가 계속 더러워진다
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Tree Chunks")]
        public static void RunTreeChunkProbe()
        {
            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null) { Debug.LogError("[나무] TreeLibrary가 없다."); return; }

            var report = new StringBuilder();
            report.AppendLine("[나무 청크] 상황별 프레임 비용과 청크 크기 선택");
            report.AppendLine("정지 = 카메라·셀 모두 그대로 · 이동 = 카메라가 계속 움직임 · " +
                              "화재 = 대형 화재 확산 중");
            report.AppendLine();
            report.AppendLine("청크 청크수 보관MB | 정지ms 재생성 | 이동ms 재생성 | 화재ms 재생성 | 사각형ms  그루(정지/화재)");

            foreach (int chunkCells in new[] { 8, 16, 32, 64 })
            {
                SimConfig config = BuildScoringConfig();
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("treeChunkCells").intValue = chunkCells;
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                MeasureChunks(config, library, chunkCells, report);
            }

            Debug.Log(report.ToString());
        }

        private static void MeasureChunks(SimConfig config, Render.TreeLibrary library,
                                          int chunkCells, StringBuilder report)
        {
            var grid = NewGrid(config);

            var holder = new GameObject("ChunkProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("ChunkProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"), library);
                renderer.Bind(grid, config);

                var scatter = new Render.TreeScatter();
                scatter.Bind(grid, config, library, terrainHolder.transform, config.TerrainExaggeration);

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;

                float CellsAt(float level) => config.VisibleCellsAtZoomLevel(level);

                void Place(float gx, float gy, float level)
                {
                    float height = config.CameraHeightForVisibleCells(CellsAt(level));
                    float back = height / Mathf.Tan(tilt * Mathf.Deg2Rad);
                    float surface = renderer.SurfaceHeightAtGrid(gx, gy);

                    camera.orthographic = false;
                    camera.fieldOfView = config.CameraFieldOfView;
                    camera.aspect = ProbeAspect;
                    camera.nearClipPlane = Mathf.Max(0.3f, height * 0.02f);
                    camera.farClipPlane = height * 60f + 100000f;
                    camera.transform.SetPositionAndRotation(
                        new Vector3(gx * cellSize, surface + height, gy * cellSize - back),
                        Quaternion.Euler(tilt, 0f, 0f));
                }

                // 사각형 계산(렌더러)과 나무 만들기(스캐터)를 따로 잰다.
                // 둘 다 나무 때문에 도는 비용이지만 고치는 자리가 다르다.
                var rectWatch = new System.Diagnostics.Stopwatch();
                var drawWatch = new System.Diagnostics.Stopwatch();

                void DrawOnce(float level)
                {
                    rectWatch.Start();
                    bool hasRect = renderer.TryVisibleCellRect(
                        camera, out int x0, out int y0, out int x1, out int y1);
                    rectWatch.Stop();

                    drawWatch.Start();
                    scatter.Draw(camera, 1f / 60f, CellsAt(level), hasRect, x0, y0, x1, y1);
                    drawWatch.Stop();
                }

                // 가만히 둬도 다시 만드는 게 없어질 때까지 돌린다.
                //
                // 고정 횟수로 예열했다가 틀렸다. 줌 페이드가 목표에 붙는 데 250프레임쯤
                // 걸리는데 40프레임만 돌리고 쟀더니, 아직 페이드가 기어가는 중이라
                // 청크가 계속 더러워졌고 그게 '정지 상태 비용'으로 찍혔다.
                void WarmUp(float level)
                {
                    int quiet = 0;
                    for (int i = 0; i < 3000 && quiet < 5; i++)
                    {
                        DrawOnce(level);
                        quiet = scatter.RebuiltChunks == 0 ? quiet + 1 : 0;
                    }
                }

                // 히스테리시스를 넘겨 나무를 켠다. 확대도 68에서 시작하면 켜짐 임계
                // 70을 못 넘어 한 그루도 안 나온다 — 처음 쟀을 때 전부 0이었다.
                Place(grid.Width * 0.5f, grid.Height * 0.5f, 100f);
                WarmUp(100f);

                // 게임에서 10.36ms가 나온 그 자리(확대도 68)로 내린다.
                Place(grid.Width * 0.5f, grid.Height * 0.5f, 68f);
                WarmUp(68f);

                int trees = scatter.DrawnTrees;
                double cachedMb = scatter.CachedBytes / 1048576.0;

                double Run(System.Action<int> perFrame, out double rectMs, out double rebuilt)
                {
                    rectWatch.Reset();
                    drawWatch.Reset();
                    int rebuiltTotal = 0;

                    for (int i = 0; i < 200; i++)
                    {
                        perFrame(i);
                        rebuiltTotal += scatter.RebuiltChunks;
                    }

                    rectMs = rectWatch.Elapsed.TotalMilliseconds / 200.0;
                    rebuilt = rebuiltTotal / 200.0;
                    return drawWatch.Elapsed.TotalMilliseconds / 200.0;
                }

                // ── 정지 ────────────────────────────────────────────
                double stillMs = Run(_ => DrawOnce(68f), out double stillRect, out double stillRebuilt);

                // ── 이동 ────────────────────────────────────────────
                double panMs = Run(i =>
                {
                    Place(grid.Width * 0.5f + i * 0.5f, grid.Height * 0.5f, 68f);
                    DrawOnce(68f);
                }, out double panRect, out double panRebuilt);

                // ── 화재 ────────────────────────────────────────────
                var mission = new Game.Mission(config, 555);
                AdvanceMissionTo(mission, config, 11);

                float step = config.TickInterval;
                for (float t = 0f; t < 900f; t += step) grid.Tick(step);

                // 불의 무게중심은 이미 다 타서 나무가 없다. 화선 근처(중심에서
                // 확산 방향으로 조금 앞)를 봐야 '셀이 계속 변하는' 상황이 잡힌다.
                Vector2 front = grid.BurningCentroid + grid.SpreadDirection * 25f;
                Place(Mathf.Clamp(front.x, 10f, grid.Width - 10f),
                      Mathf.Clamp(front.y, 10f, grid.Height - 10f), 68f);
                WarmUp(68f);
                int fireTrees = scatter.DrawnTrees;

                // 시뮬 틱은 시계 밖에서 돌린다. 안에 넣으면 확산 비용을 나무 비용으로
                // 읽는다 — 처음 쟀을 때 화재 1.75ms가 대부분 그것이었다.
                double fireMs = Run(_ => { grid.Tick(step); DrawOnce(68f); },
                                    out double fireRect, out double fireRebuilt);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4} {1,7} {2,7:F1} | {3,6:F3} {4,6:F1} | {5,6:F3} {6,6:F1} | " +
                    "{7,6:F3} {8,6:F1} | {9,6:F3} {10,12}",
                    chunkCells,
                    Mathf.CeilToInt(grid.Width / (float)chunkCells) *
                    Mathf.CeilToInt(grid.Height / (float)chunkCells),
                    cachedMb,
                    stillMs, stillRebuilt, panMs, panRebuilt, fireMs, fireRebuilt,
                    (stillRect + panRect + fireRect) / 3.0, $"{trees}/{fireTrees}"));
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }
        }

        /// <summary>
        /// 게임에 넣은 자동 측정을 배치모드에서 그대로 돌린다.
        ///
        /// 같은 TreeBenchmark를 쓴다 — 측정 계획이 한 벌만 존재해야 두 결과를
        /// 대조할 수 있다. 다른 것은 '한 프레임'의 뜻뿐이다. 게임은 실제 프레임
        /// 시간을 재고, 여기는 화면이 없으므로 나무를 그리는 데 든 시간만 잰다.
        /// 그래서 여기의 '끔' 값은 0에 가깝고 '나무ms'가 곧 켠 값이다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Tree Cost (auto)")]
        public static void RunTreeBenchmark()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null) { Debug.LogError("[나무] TreeLibrary가 없다."); return; }

            var grid = NewGrid(config);

            // 불을 키워 둔다. '화재 확산 중' 구간이 의미를 가지려면 실제로 타야 한다.
            var mission = new Game.Mission(config, 555);
            AdvanceMissionTo(mission, config, 11);

            float step = config.TickInterval;
            for (float t = 0f; t < 900f; t += step) grid.Tick(step);

            var holder = new GameObject("BenchCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("BenchTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"), library);
                renderer.Bind(grid, config);

                var scatter = new Render.TreeScatter();
                scatter.Bind(grid, config, library, terrainHolder.transform, config.TerrainExaggeration);

                var host = new BatchBenchHost(grid, config, renderer, scatter, camera);
                var benchmark = new Render.TreeBenchmark();

                // 측정이 끝난 뒤 상태가 그대로 돌아오는지 대조할 기준.
                host.ApplyView(new Vector2(grid.Width * 0.5f, grid.Height * 0.5f), 55f);
                string before = host.DescribeView();

                benchmark.Begin(host);

                // 게임의 Update 루프를 흉내낸다. 한 바퀴가 한 프레임이다.
                for (int frame = 0; frame < 200000 && benchmark.Running; frame++)
                {
                    // 화재 구간이 의미를 가지려면 셀이 계속 변해야 한다.
                    grid.Tick(step);

                    float ms = host.DrawOnce();
                    benchmark.Tick(ms);
                }

                string after = host.DescribeView();

                Debug.Log((benchmark.Report ?? "[나무 측정] 끝나지 않았다.") +
                          System.Environment.NewLine +
                          "── 측정 전후 상태 ──" + System.Environment.NewLine +
                          $"  전 {before}" + System.Environment.NewLine +
                          $"  후 {after}" + System.Environment.NewLine +
                          $"  → {(before == after ? "그대로 돌아왔다" : "달라졌다")}");
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }
        }

        /// <summary>배치모드용 측정 호스트. 화면이 없으므로 카메라를 직접 세운다.</summary>
        private class BatchBenchHost : Render.ITreeBenchHost
        {
            private readonly FireGrid grid;
            private readonly SimConfig config;
            private readonly Render.FireGridRenderer renderer;
            private readonly Render.TreeScatter scatter;
            private readonly Camera camera;
            private readonly System.Diagnostics.Stopwatch watch = new();

            private Vector2 focus;
            private float zoomLevel = 68f;
            private Vector2 savedFocus;
            private float savedZoom;

            public BatchBenchHost(FireGrid grid, SimConfig config,
                                  Render.FireGridRenderer renderer,
                                  Render.TreeScatter scatter, Camera camera)
            {
                this.grid = grid;
                this.config = config;
                this.renderer = renderer;
                this.scatter = scatter;
                this.camera = camera;

                focus = new Vector2(grid.Width * 0.5f, grid.Height * 0.5f);
            }

            public Render.TreeScatter Trees => scatter;

            public Vector2 MapCells => new(grid.Width, grid.Height);

            public Vector2 FireFrontCell
            {
                get
                {
                    // 배치모드는 한 프레임에 시뮬 한 틱을 돌리므로, 앞 구간을 도는
                    // 동안 불이 다 타 버린다. 그러면 이 구간이 '정지'와 똑같아져
                    // 아무것도 재지 않는다 — 실제로 재생성 0.0으로 찍혔다.
                    // 꺼져 있으면 새로 붙인다. 게임에서는 이 가지를 안 탄다.
                    if (grid.BurningCount <= 0) IgniteFreshFire();
                    if (grid.BurningCount <= 0)
                        return new Vector2(grid.Width * 0.5f, grid.Height * 0.5f);

                    Vector2 front = grid.BurningCentroid + grid.SpreadDirection * 25f;
                    return new Vector2(Mathf.Clamp(front.x, 10f, grid.Width - 10f),
                                       Mathf.Clamp(front.y, 10f, grid.Height - 10f));
                }
            }

            public float MinZoomCells => config.ZoomMinCellsVisible;

            public float ZoomLevelForCells(float cells) => config.ZoomLevelAt(cells);

            public void ApplyView(Vector2 focusCell, float level)
            {
                focus = focusCell;
                zoomLevel = level;

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;
                float cells = config.VisibleCellsAtZoomLevel(level);
                float height = config.CameraHeightForVisibleCells(cells);
                float back = height / Mathf.Tan(tilt * Mathf.Deg2Rad);
                float surface = renderer.SurfaceHeightAtGrid(focusCell.x, focusCell.y);

                camera.orthographic = false;
                camera.fieldOfView = config.CameraFieldOfView;
                camera.aspect = ProbeAspect;
                camera.nearClipPlane = Mathf.Max(0.3f, height * 0.02f);
                camera.farClipPlane = height * 60f + 100000f;
                camera.transform.SetPositionAndRotation(
                    new Vector3(focusCell.x * cellSize, surface + height,
                                focusCell.y * cellSize - back),
                    Quaternion.Euler(tilt, 0f, 0f));
            }

            public void SaveView() { savedFocus = focus; savedZoom = zoomLevel; }

            public void RestoreView() => ApplyView(savedFocus, savedZoom);

            /// <summary>연료가 남은 자리를 찾아 불을 붙이고 화선이 설 만큼 키운다.</summary>
            private void IgniteFreshFire()
            {
                for (int attempt = 0; attempt < 400; attempt++)
                {
                    int x = 20 + (attempt * 37) % (grid.Width - 40);
                    int y = 20 + (attempt * 61) % (grid.Height - 40);

                    if (!grid.TryIgnite(x, y)) continue;

                    float step = config.TickInterval;
                    for (float t = 0f; t < 300f; t += step) grid.Tick(step);
                    return;
                }
            }

            /// <summary>측정 전후 상태를 눈으로 대조하기 위한 것.</summary>
            public string DescribeView() =>
                $"초점 ({focus.x:F1},{focus.y:F1}) · 확대도 {zoomLevel:F0} · " +
                $"나무 Enabled {scatter.Enabled} · ForceShown {scatter.ForceShown}";

            /// <summary>한 프레임 그리고 걸린 시간(ms)을 돌려준다.</summary>
            public float DrawOnce()
            {
                float cells = config.VisibleCellsAtZoomLevel(zoomLevel);

                watch.Restart();
                bool hasRect = renderer.TryVisibleCellRect(
                    camera, out int x0, out int y0, out int x1, out int y1);
                scatter.Draw(camera, 1f / 60f, cells, hasRect, x0, y0, x1, y1);
                watch.Stop();

                return (float)watch.Elapsed.TotalMilliseconds;
            }
        }

        /// <summary>
        /// 거리 솎아내기가 깜빡이지 않는지 자동으로 본다.
        ///
        /// 솎아내기의 실패 모습은 하나다 — 카메라가 조금 움직일 때 남던 그루가 빠지고
        /// 빠졌던 그루가 들어오는 '교체'. 그러면 화면에서 나무가 자글자글 떤다.
        /// 그루마다 고정된 순위로 자르면 남는 집합이 포개지므로 교체가 안 일어난다.
        /// 그게 실제로 그런지를 두 가지로 확인한다.
        ///
        ///   단조성   카메라를 멀리 보낼수록 그 청크의 그루가 줄기만 하는가
        ///   떨림     아주 천천히 밀 때 프레임 간 그루 수가 오르내리지 않는가
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Tree Thinning")]
        public static void RunTreeThinProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null) { Debug.LogError("[나무] TreeLibrary가 없다."); return; }

            var grid = NewGrid(config);

            var holder = new GameObject("ThinProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("ThinProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            var report = new StringBuilder();
            report.AppendLine($"[나무 솎아내기] 시작 거리 {config.TreeThinStartCells:G}셀 · " +
                              $"최소 비율 {config.TreeThinMinRatio:P0} · " +
                              $"단계 {config.TreeThinBands}개");
            report.AppendLine("단계별 남기는 비율");

            for (int band = 0; band <= config.TreeThinBands; band++)
            {
                float distance = config.TreeThinStartCells * band;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  단계 {0}  거리 {1,6:F0}셀 넘으면   {2,6:P0}",
                    band, distance, config.TreeKeepRatioForBand(band)));
            }

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"), library);
                renderer.Bind(grid, config);

                var scatter = new Render.TreeScatter { ForceShown = true };
                scatter.Bind(grid, config, library, terrainHolder.transform, config.TerrainExaggeration);

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;
                float cells = config.VisibleCellsAtZoomLevel(68f);
                float height = config.CameraHeightForVisibleCells(cells);
                float back = height / Mathf.Tan(tilt * Mathf.Deg2Rad);

                void Place(float gx, float gy)
                {
                    float surface = renderer.SurfaceHeightAtGrid(
                        Mathf.Clamp(gx, 0f, grid.Width - 1f),
                        Mathf.Clamp(gy, 0f, grid.Height - 1f));

                    camera.orthographic = false;
                    camera.fieldOfView = config.CameraFieldOfView;
                    camera.aspect = ProbeAspect;
                    camera.nearClipPlane = Mathf.Max(0.3f, height * 0.02f);
                    camera.farClipPlane = height * 60f + 100000f;
                    camera.transform.SetPositionAndRotation(
                        new Vector3(gx * cellSize, surface + height, gy * cellSize - back),
                        Quaternion.Euler(tilt, 0f, 0f));
                }

                int Draw()
                {
                    bool hasRect = renderer.TryVisibleCellRect(
                        camera, out int x0, out int y0, out int x1, out int y1);
                    scatter.Draw(camera, 1f / 60f, cells, hasRect, x0, y0, x1, y1);
                    return scatter.DrawnTrees;
                }

                // ── 떨림: 아주 천천히 민다 ────────────────────────────
                //
                // 솎아내기를 끈 대조군을 같이 잰다. 이 지형은 화면 사각형을 지형
                // 광선으로 내기 때문에 원래도 프레임마다 사각형이 출렁인다.
                // 대조군 없이 재면 그 출렁임을 솎아내기 탓으로 읽는다.
                report.AppendLine();
                report.AppendLine("── 천천히 패닝(프레임당 0.1셀 · 600프레임) ──");
                report.AppendLine("솎아내기   최대변화  방향뒤집힘  재생성/프레임   평균그루");

                var thinTweak = new SerializedObject(config);

                foreach (bool thinning in new[] { false, true })
                {
                    thinTweak.FindProperty("treeThinMinRatio").floatValue = thinning ? 0.25f : 1f;
                    thinTweak.ApplyModifiedPropertiesWithoutUndo();

                    Place(100f, 100f);
                    for (int i = 0; i < 90; i++) Draw();

                    int previous = Draw();
                    int maxJump = 0, reversals = 0, lastSign = 0, rebuilt = 0;
                    long treeTotal = 0;

                    for (int i = 0; i < 600; i++)
                    {
                        Place(100f + i * 0.1f, 100f);
                        int now = Draw();
                        rebuilt += scatter.RebuiltChunks;
                        treeTotal += now;

                        int delta = now - previous;
                        maxJump = Mathf.Max(maxJump, Mathf.Abs(delta));

                        // 방향이 뒤집힌 횟수. 늘었다 줄었다를 반복하면 떠는 것이다.
                        if (Mathf.Abs(delta) > 200)
                        {
                            int sign = delta > 0 ? 1 : -1;
                            if (lastSign != 0 && sign != lastSign) reversals++;
                            lastSign = sign;
                        }

                        previous = now;
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-9} {1,9} {2,10} {3,14:F2} {4,10:F0}",
                        thinning ? "켬" : "끔(대조)", maxJump, reversals,
                        rebuilt / 600f, treeTotal / 600.0));
                }

                report.AppendLine("  두 줄의 최대변화·뒤집힘이 비슷하면 그 출렁임은 솎아내기가");
                report.AppendLine("  아니라 화면 사각형 계산에서 오는 것이다.");

                // ── 단조성: 한 청크를 두고 멀어진다 ──────────────────
                report.AppendLine();
                report.AppendLine("── 카메라를 멀리 보내며 같은 자리를 본다 ──");
                report.AppendLine("  카메라 위치   그 자리 그루   단계");

                int lastTrees = int.MaxValue;
                bool monotone = true;

                for (int step = 0; step <= 8; step++)
                {
                    // 같은 목표(100,100)를 계속 보되 카메라를 뒤로 물린다.
                    float offset = step * 30f;
                    Place(100f, 100f - offset);
                    for (int i = 0; i < 20; i++) Draw();

                    // 목표 자리 한 청크만 따로 본다. 캐시 경로의 실제 값이라야
                    // 거리 단계가 반영된다.
                    if (!scatter.TryChunkAt(100, 100, out int local, out int band)) continue;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,6:F0}셀 뒤    {1,10}   {2,4}", offset, local, band));

                    if (local > lastTrees) monotone = false;
                    lastTrees = local;
                }

                report.AppendLine($"  → {(monotone ? "멀어질수록 줄기만 한다" : "늘어난 구간이 있다 — 교체")}");

            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 지형 표시 과장이 정말 표시 전용인지 확인한다.
        ///
        /// 코드를 읽으면 확산·이동·경로탐색이 전부 원래 고도(cell.elevation)를 쓰고,
        /// 과장은 Render/ 안에서만 곱해진다. 하지만 읽어서 그런 것과 실제로 그런
        /// 것은 다르므로, 배율을 바꿔 가며 대형 화재를 돌려 소수점까지 비교한다.
        ///
        /// 클릭 좌표도 같이 본다. 카메라 높이·화면 광선·나무 높이가 모두 과장된
        /// 표면을 쓰므로, 하나라도 옛 배율을 들고 있으면 여기서 어긋난다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Terrain Exaggeration")]
        public static void RunExaggerationProbe()
        {
            var report = new StringBuilder();
            report.AppendLine($"[지형 과장] 표시 전용인지 확인 — 대형 화재 1시드 · 미션 11 · {LimitLabel()}");
            report.AppendLine("배율이 시뮬에 새면 아래 네 열 중 하나가 달라진다.");
            report.AppendLine();
            report.AppendLine("배율    소실    진화   화선중심        최대반경 | 클릭오차(셀)  가림");

            foreach (float exaggeration in new[] { 0.4f, 0.1f })
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("terrainExaggeration").floatValue = exaggeration;
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                // ── 시뮬 ────────────────────────────────────────────
                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                AdvanceMissionTo(mission, config, 11);

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);
                    units.Tick(step, grid);
                    mission.Tick(step, grid, units, units.Station);

                    if (mission.Phase == Game.MissionPhase.Report) break;
                }

                // ── 클릭 좌표 ───────────────────────────────────────
                MeasureClickError(config, exaggeration, out float worst, out int blocked);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4:F1} {1,7} {2,7}   ({3,6:F2},{4,6:F2}) {5,8:F0} | {6,10:F4} {7,6}",
                    exaggeration, grid.LostCount, grid.SuppressedCount,
                    grid.BurningCentroid.x, grid.BurningCentroid.y, grid.MaxRadiusCells,
                    worst, blocked));
            }

            report.AppendLine();
            report.AppendLine("소실·진화·화선중심·최대반경이 세 줄 모두 같아야 표시 전용이다.");
            report.AppendLine("클릭 오차는 셀 반 칸(0.5) 미만이면 같은 칸을 찍는다.");

            Debug.Log(report.ToString());
        }

        /// <summary>그 배율에서 화면 클릭 ↔ 격자 좌표 왕복 오차의 최댓값.</summary>
        private static void MeasureClickError(SimConfig config, float exaggeration,
                                              out float worst, out int blocked)
        {
            worst = 0f;
            blocked = 0;

            var grid = NewGrid(config);
            int w = grid.Width, h = grid.Height;

            // 귀퉁이·중앙에 더해 가장 높은 산과 가장 낮은 골짜기. 고도차가 있는
            // 곳이 어긋나기 쉬운 자리다.
            int highX = w / 2, highY = h / 2, lowX = w / 2, lowY = h / 2;
            float highest = float.MinValue, lowest = float.MaxValue;

            for (int y = 6; y < h - 6; y++)
            {
                for (int x = 6; x < w - 6; x++)
                {
                    float e = grid.GetCell(x, y).elevation;
                    if (e > highest) { highest = e; highX = x; highY = y; }
                    if (e < lowest) { lowest = e; lowX = x; lowY = y; }
                }
            }

            var samples = new List<(int x, int y)>
            {
                (6, 6), (w - 7, 6), (6, h - 7), (w - 7, h - 7), (w / 2, h / 2),
                (highX, highY), (lowX, lowY),
            };

            foreach ((int sx, int sy) in samples)
            {
                float error = RoundTripError(grid, config, sx, sy, out _);

                // 능선에 가려 안 보이는 지점은 변환 오차가 아니다.
                if (error > 1.5f) { blocked++; continue; }
                worst = Mathf.Max(worst, error);
            }
        }

        /// <summary>
        /// 등고선이 경사를 읽을 만한지 잰다.
        ///
        /// 표시 과장을 0.5로 내리면 화면에서 경사가 거의 안 보인다. 경사는 확산
        /// 3대 변수 중 하나라 플레이어가 읽을 수 있어야 하고, 그 일을 등고선이
        /// 대신할 수 있는지가 문제다.
        ///
        /// "선이 보이냐"가 아니라 "선 사이 간격으로 경사를 읽을 수 있냐"를 본다.
        /// 등고선은 간격이 좁을수록 급경사라는 뜻이므로, 급경사와 완경사에서
        /// 선 간격이 실제로 구분될 만큼 벌어져야 정보가 된다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Contours")]
        public static void RunContourProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var grid = NewGrid(config);

            var report = new StringBuilder();
            report.AppendLine($"[등고선] 시드 {config.Seed} · " +
                              $"표시 과장 {config.TerrainExaggeration:F1}배");

            // 고도 범위와 경사 분포부터. 이게 등고선이 다룰 원재료다.
            float lowest = float.MaxValue, highest = float.MinValue;
            float slopeSum = 0f, slopeMax = 0f;
            int count = 0;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    lowest = Mathf.Min(lowest, cell.elevation);
                    highest = Mathf.Max(highest, cell.elevation);
                    slopeSum += cell.slope;
                    slopeMax = Mathf.Max(slopeMax, cell.slope);
                    count++;
                }
            }

            report.AppendLine($"  고도 {lowest:F0}~{highest:F0}m (범위 {highest - lowest:F0}m) · " +
                              $"경사 평균 {slopeSum / count:F1}° · 최대 {slopeMax:F1}°");
            report.AppendLine();
            report.AppendLine("간격    띠 수   등고선 셀   화면 비중  급경사 선간격  완경사 선간격");

            foreach (float interval in new[] { 250f, 150f, 100f, 50f, 25f })
            {
                int bands = Mathf.CeilToInt((highest - lowest) / interval);
                int contourCells = 0;

                for (int y = 0; y < grid.Height; y++)
                {
                    for (int x = 0; x < grid.Width; x++)
                    {
                        if (IsContourAt(grid, x, y, interval)) contourCells++;
                    }
                }

                // 선 사이 거리 = 간격 ÷ tan(경사). 급경사와 완경사에서 이 값이
                // 눈에 띄게 달라야 등고선으로 경사를 읽을 수 있다.
                float steep = SlopePercentile(grid, 0.9f);
                float gentle = SlopePercentile(grid, 0.3f);

                float steepSpacing = SpacingCells(interval, steep, config.CellSizeMeters);
                float gentleSpacing = SpacingCells(interval, gentle, config.CellSizeMeters);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4:F0}m {1,7} {2,11} {3,10:P1} {4,12:F1}셀 {5,12:F1}셀",
                    interval, bands, contourCells,
                    contourCells / (float)(grid.Width * grid.Height),
                    steepSpacing, gentleSpacing));
            }

            report.AppendLine();
            report.AppendLine("  급경사 = 경사 상위 10 % 지점 · 완경사 = 하위 30 % 지점");
            report.AppendLine("  두 선간격이 비슷하면 등고선으로 경사를 못 읽는다.");
            report.AppendLine("  선간격이 1셀 밑이면 선이 뭉개져 띠가 아니라 면으로 보인다.");

            MeasureContourCost(config, grid, report);

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 등고선이 프레임에 얼마를 더하는지 직접 잰다.
        ///
        /// 나무 자동 측정(B)으로는 못 잰다. 그쪽은 화면 사각형 계산과 나무 만들기만
        /// 재고, 등고선은 텍스처를 찍는 Refresh 안에 있어서 측정 경로에 아예 없다.
        /// 엉뚱한 계기로 재고 "안 늘었다"고 말하면 안 된다.
        /// </summary>
        private static void MeasureContourCost(SimConfig config, FireGrid grid,
                                               StringBuilder report)
        {
            var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset");
            if (palette == null) { report.AppendLine("  팔레트를 못 찾아 비용 측정 생략."); return; }

            var copy = Object.Instantiate(palette);
            var holder = new GameObject("ContourProbeTerrain");
            holder.AddComponent<MeshFilter>();
            holder.AddComponent<MeshRenderer>();
            var renderer = holder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(copy);
                renderer.Bind(grid, config);

                var tweak = new SerializedObject(copy);

                report.AppendLine();
                report.AppendLine("── 등고선이 프레임에 더하는 비용 (Refresh 200회 평균) ──");
                report.AppendLine("농도      ms/프레임");

                foreach (float strength in new[] { 0f, 0.16f })
                {
                    tweak.FindProperty("normalContourStrength").floatValue = strength;
                    tweak.ApplyModifiedPropertiesWithoutUndo();

                    for (int i = 0; i < 20; i++) renderer.Refresh();

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 200; i++) renderer.Refresh();
                    watch.Stop();

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-9} {1,9:F3}", strength <= 0f ? "끔" : $"{strength:F2}",
                        watch.Elapsed.TotalMilliseconds / 200.0));
                }
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(copy);
            }
        }

        /// <summary>이름에 그 말이 들어간 나무 종류. 진단이 유칼립투스를 집는 데 쓴다.</summary>
        private static Render.TreeKind FindKind(Render.TreeLibrary library, string namePart)
        {
            if (library == null) return null;

            foreach (Render.TreeKind kind in library.Kinds)
                if (kind?.fuel != null && kind.fuel.DisplayName.Contains(namePart)) return kind;

            return null;
        }

        private static bool IsContourAt(FireGrid grid, int x, int y, float interval)
        {
            int Band(int bx, int by) =>
                Mathf.FloorToInt(grid.GetCell(bx, by).elevation / interval);

            int band = Band(x, y);
            if (x + 1 < grid.Width && Band(x + 1, y) != band) return true;
            if (y + 1 < grid.Height && Band(x, y + 1) != band) return true;
            return false;
        }

        /// <summary>경사 분포에서 그 백분위 값(도).</summary>
        private static float SlopePercentile(FireGrid grid, float percentile)
        {
            var slopes = new List<float>(grid.Width * grid.Height);
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    slopes.Add(grid.GetCell(x, y).slope);

            slopes.Sort();
            return slopes[Mathf.Clamp(Mathf.FloorToInt(slopes.Count * percentile),
                                      0, slopes.Count - 1)];
        }

        /// <summary>그 경사에서 등고선 사이가 몇 셀 떨어지는지.</summary>
        private static float SpacingCells(float interval, float slopeDegrees, float cellSize)
        {
            float tan = Mathf.Tan(Mathf.Max(0.05f, slopeDegrees) * Mathf.Deg2Rad);
            return interval / tan / cellSize;
        }

        /// <summary>
        /// 나무 메시가 위에서 봤을 때 뚫린 데가 없는지 본다.
        ///
        /// 두 가지가 같은 증상을 낸다 — 면이 아예 없거나(구멍), 있는데 뒤집혀
        /// 있거나(뒷면 컬링). 둘을 따로 잰다.
        ///
        ///   덮임   메시 위에서 아래로 광선을 쏴 몇 번 맞는지 센다. 닫힌 면이면
        ///          들어간 만큼 나오므로 짝수여야 한다. 홀수면 그 방향으로
        ///          뚫려 있다는 뜻이다.
        ///   방향   맨 위에서 맞은 면의 법선이 위를 향하는지 본다. 아래를 향하면
        ///          뒷면이라 컬링되어 구멍처럼 보인다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Meshes")]
        public static void RunTreeMeshProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            if (library == null) { Debug.LogError("[나무] TreeLibrary가 없다."); return; }

            var grid = NewGrid(config);
            var scatter = new Render.TreeScatter();
            scatter.Bind(grid, config, library, null, config.TerrainExaggeration);

            var report = new StringBuilder();
            report.AppendLine("[메시 검사] 나무·유닛 메시가 위에서 봤을 때 뚫린 데가 있는가");
            report.AppendLine("위에서 아래로 광선을 쏴 닫힘(짝수)/뚫림(홀수)을 센다.");
            report.AppendLine();
            report.AppendLine("메시           삼각형  실루엣안  열린모서리  꼭대기면이아래향함  광선홀수");

            // 유닛 메시도 같이 본다. 나무에서 겪은 감는 방향 문제를 유닛에서
            // 반복하지 않으려면 같은 검사가 돌아야 한다.
            var unitModels = new Render.UnitModels();
            unitModels.Bind(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset"), UnitModelImport.LoadTruckMesh());

            // 오버레이 리본도 같이 본다. 매 프레임 새로 만드는 메시라 한 번
            // 그려 놓고 검사한다.
            var lines = new Render.OverlayLines();
            var lineUnits = new Units.UnitManager(grid, config);
            var lineHolder = new GameObject("OverlayMeshProbe");
            var lineCamera = lineHolder.AddComponent<Camera>();
            var lineTerrain = new GameObject("OverlayMeshTerrain");
            lineTerrain.AddComponent<MeshFilter>();
            lineTerrain.AddComponent<MeshRenderer>();
            var lineRenderer = lineTerrain.AddComponent<Render.FireGridRenderer>();

            lineRenderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset"));
            lineRenderer.Bind(grid, config);

            var linePalette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset");

            lines.Bind(linePalette, config, grid, lineTerrain.transform,
                       lineRenderer.SurfaceHeightAtGrid);
            lines.ScreenHeightOverride = 1080f;

            lineUnits.SelectOnly(lineUnits.Trucks[0]);
            lineUnits.CommandAt(grid, new Vector2Int(60, 60), useRoads: true);

            // 모양 종류를 전부 한 번씩 그려 놓고 검사한다. 원에서 한 번
            // 뒤집힌 적이 있어 이제 다섯 가지를 다 본다.
            //
            // <b>모양을 새로 쓰면 여기에 한 줄 더할 것.</b> AddSegment는
            // 물줄기를 넣기 전까지 호출부가 0곳이라 감는 방향이 한 번도
            // 검증된 적이 없었다 — 이 프로브가 「전부」라고 적어 놓고
            // 안 그리고 있었다.
            var lineCells = new List<Vector2Int>();
            for (int i = 0; i < 40; i++) lineCells.Add(new Vector2Int(20 + i, 20 + i));

            lines.Begin(lineCamera, 48f);
            lines.AddRing(linePalette.RangeRingColor,
                          lineUnits.Trucks[0].Position, config.SelectionRingRadiusCells);
            lines.AddCellPath(linePalette.MovePathColor, lineUnits.Trucks[0].Path,
                              lineUnits.Trucks[0].PathIndex,
                              head: lineUnits.Trucks[0].Position, lane: true);
            lines.AddCellPath(linePalette.FirebreakPlanColor, lineCells, 0);
            lines.AddCellPath(linePalette.OrderMarkerColor, lineCells, 0, dashed: true);
            lines.AddSquareOutline(linePalette.FireTruckColor, new Vector2Int(60, 60), 7);
            lines.AddSegment(linePalette.WaterPointColor,
                             lineUnits.Trucks[0].Position, new Vector2(70.5f, 70.5f));
            lines.End();

            var all = new List<(string name, Mesh mesh)>();
            all.AddRange(scatter.DebugMeshes());
            all.AddRange(unitModels.DebugMeshes());
            all.AddRange(lines.DebugMeshes());

            // 소방서 건물은 아직 렌더러가 안 그린다(납품 1단계). 애셋에서 바로 읽어 같은 검사를 지난다.
            all.Add(("소방서(애셋)", UnitModelImport.LoadStationMesh()));

            int truckBoundary = -1, stationBoundary = -1;

            foreach ((string name, Mesh mesh) in all)
            {
                if (mesh == null) continue;

                ProbeMesh(mesh, out int inside, out int odd, out int backFacing, out int innerOdd);
                int boundary = CountBoundaryEdges(mesh);
                if (name == "소방차") truckBoundary = boundary;
                if (name == "소방서(애셋)") stationBoundary = boundary;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-14} {1,6} {2,9} {3,11} {4,18} {5,9}",
                    name, mesh.triangles.Length / 3, inside,
                    boundary, backFacing, odd));
            }

            report.AppendLine();
            report.AppendLine("  실루엣안 = 아래로 쏜 광선이 한 번이라도 맞은 자리 수(21×21 중)");
            report.AppendLine("  열린모서리 = 삼각형 하나에만 속한 모서리 수. 닫힌 면이면 0이다.");
            report.AppendLine("               광선과 달리 수치 오차가 없는 정확한 판정이다.");

            // 소방차만 애셋 메시라 열린 모서리가 0이 아니다 — 그것이 정상이라는 것을
            // 표 바로 아래 적어 둔다. 안 적으면 다음에 보는 사람이 결함으로 읽는다.
            // 기대값과 근거는 UnitModelImport.TruckExpectedBoundaryEdges에 있고, 실측이
            // 옛 메시(흰 물탱크판 36 · 옛 상자 0)의 값이면 그 이름으로 말한다.
            int expectedTruck = UnitModelImport.TruckExpectedBoundaryEdges;
            report.AppendLine($"  ※ 소방차(애셋 BrigadeTanker_B · 빨간 펌프차)의 열린모서리 {expectedTruck}는 정상이다 — 외피 바깥에 얹힌");
            report.AppendLine("    의도된 단면 패널 아홉 종의 경계 합: 그릴 4 · 앞유리 4 · 전조등 8 · 하단 띠 32 · 뒤 펌프 셔터 4 ·");
            report.AppendLine("    셔터 3구획 24 · 셔터 홈 선 112 · 측면 창 8 · 창문 기둥 8 (validation.json parts). 나머지 16개 부품은 닫혀 있다.");
            report.AppendLine($"    실측 {truckBoundary} — {UnitModelImport.DescribeBoundaryEdges(truckBoundary)}");
            report.AppendLine($"  ※ 소방서(애셋 FireStation_ThreeBay · 3칸 차고)의 열린모서리 {UnitModelImport.StationExpectedBoundaryEdges}도 같은 이유로 정상이다 —");
            report.AppendLine("    지붕 앞 붉은 띠와 차고 문 패널 구분선이 외피에 띄운 단면이라 그 경계 합이다(인계서 「기하 검증」).");
            report.AppendLine($"    실측 {stationBoundary} — {UnitModelImport.DescribeStationBoundaryEdges(stationBoundary)}");
            report.AppendLine("  광선홀수 = 참고용. 광선이 두 삼각형이 만나는 모서리를 정확히 지나면");
            report.AppendLine("             한 번으로 세어져 홀수가 나온다. 구멍이 아니라 재는 쪽 한계다.");
            report.AppendLine("  꼭대기면이아래향함 = 맨 위에서 맞은 면의 법선이 아래를 향하는 자리 수.");
            report.AppendLine("                       0이 아니면 뒷면이라 컬링되어 구멍처럼 보인다.");

            report.AppendLine();
            report.AppendLine("── 항공·지상 배치 (지형에 묻히거나 뜨지 않는가) ──");
            report.Append(unitModels.DescribePlacement(config.CellSizeMeters,
                                                       config.ZoomMinCellsVisible,
                                                       config.CameraTiltDegrees));
            report.AppendLine("  최저점-지표가 0이면 딱 닿는다. 음수면 묻힌 것이다.");
            report.AppendLine("  동체바닥이 그보다 위면 착륙 장치만큼 뜬 것이다 — 고정익은");
            report.AppendLine("  프로펠러가 동체보다 아래로 내려오므로 그렇게 선다.");

            MeasureUnitDrawCost(config, grid, unitModels, report);

            Object.DestroyImmediate(lineHolder);
            Object.DestroyImmediate(lineTerrain);

            // 홀수가 어디에 몰려 있는지 그림으로 본다. 가운데면 극 구멍, 테두리면
            // 스치는 광선이다. 숫자만 보면 둘을 못 가른다.
            foreach ((string name, Mesh mesh) in scatter.DebugMeshes())
            {
                if (mesh == null || !name.Contains("구")) continue;

                report.AppendLine();
                report.AppendLine($"── {name} 홀수 자리 (· 짝수 · X 홀수 · 공백 실루엣 밖) ──");
                report.AppendLine(MapOddPositions(mesh));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 삼각형 하나에만 속한 모서리 수. 닫힌 면이면 0이다.
        ///
        /// 광선으로 세는 것과 달리 수치 오차가 없다. 광선은 두 삼각형이 만나는
        /// 모서리를 정확히 지날 때 한 번으로 세어져 멀쩡한 면도 뚫린 것처럼 나온다 —
        /// 실제로 구 메시에서 자오선을 따라 그 무늬가 나왔다.
        /// </summary>
        private static int CountBoundaryEdges(Mesh mesh)
        {
            Vector3[] verts = mesh.vertices;
            int[] tris = mesh.triangles;

            // 같은 자리의 정점이 여러 번 들어 있으므로(면마다 따로 넣는다)
            // 좌표를 반올림해 하나로 본다.
            var canonical = new Dictionary<Vector3Int, int>();
            var ids = new int[verts.Length];

            for (int i = 0; i < verts.Length; i++)
            {
                var key = new Vector3Int(
                    Mathf.RoundToInt(verts[i].x * 10000f),
                    Mathf.RoundToInt(verts[i].y * 10000f),
                    Mathf.RoundToInt(verts[i].z * 10000f));

                if (!canonical.TryGetValue(key, out int id))
                    canonical[key] = id = canonical.Count;

                ids[i] = id;
            }

            var edges = new Dictionary<(int, int), int>();

            void Add(int a, int b)
            {
                if (a == b) return;   // 극에서 겹친 정점. 넓이 0이라 모서리가 아니다

                var key = a < b ? (a, b) : (b, a);
                edges[key] = edges.TryGetValue(key, out int n) ? n + 1 : 1;
            }

            for (int t = 0; t < tris.Length; t += 3)
            {
                Add(ids[tris[t]], ids[tris[t + 1]]);
                Add(ids[tris[t + 1]], ids[tris[t + 2]]);
                Add(ids[tris[t + 2]], ids[tris[t]]);
            }

            int boundary = 0;
            foreach (int count in edges.Values) if (count == 1) boundary++;
            return boundary;
        }

        /// <summary>
        /// 유닛이 많을 때 몸통 그리기가 프레임에 얼마를 더하는지.
        /// 나무와 달리 인스턴싱을 안 쓰므로 기당 드로우가 그대로 늘어난다.
        /// </summary>
        private static void MeasureUnitDrawCost(SimConfig config, FireGrid grid,
                                                Render.UnitModels unitModels,
                                                StringBuilder report)
        {
            var holder = new GameObject("UnitProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("UnitProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"));
                renderer.Bind(grid, config);

                var units = new Units.UnitManager(grid, config);
                units.SpawnAircraftForTest(Units.AircraftKind.LightHeli, 2, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.Seat, 2, units.Station.Center);
                units.SpawnAircraftForTest(Units.AircraftKind.Lat, 2, units.Station.Center);

                float cellSize = config.CellSizeMeters;
                float tilt = config.CameraTiltDegrees;
                float cells = config.VisibleCellsAtZoomLevel(60f);
                float height = config.CameraHeightForVisibleCells(cells);

                camera.orthographic = false;
                camera.fieldOfView = config.CameraFieldOfView;
                camera.aspect = ProbeAspect;
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = height * 60f + 100000f;
                camera.transform.SetPositionAndRotation(
                    new Vector3(grid.Width * 0.5f * cellSize, height,
                                grid.Height * 0.5f * cellSize - height / Mathf.Tan(tilt * Mathf.Deg2Rad)),
                    Quaternion.Euler(tilt, 0f, 0f));

                for (int i = 0; i < 20; i++)
                    unitModels.DrawAircraft(units.Aircraft, camera, terrainHolder.transform,
                                            config, 1f / 60f, renderer.SurfaceHeightAtGrid);

                for (int i = 0; i < 20; i++)
                    unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                               config, grid, 1f / 60f,
                                               renderer.SurfaceHeightAtGrid);

                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 200; i++)
                {
                    unitModels.DrawAircraft(units.Aircraft, camera, terrainHolder.transform,
                                            config, 1f / 60f, renderer.SurfaceHeightAtGrid);
                    unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                               config, grid, 1f / 60f,
                                               renderer.SurfaceHeightAtGrid);
                }
                watch.Stop();

                int ground = 0;
                foreach (Units.Unit unit in units.Units)
                    if (unit is Units.FireTruck or Units.Bulldozer or Units.CrewSquad) ground++;

                // 호출 수를 같이 찍는다. 소방차가 슬롯 넷 = 호출 넷이라 대수만 보면
                // 호출당 비용을 못 낸다.
                int calls = unitModels.LastAirDraws.Count + unitModels.LastGroundDraws.Count;
                double perFrame = watch.Elapsed.TotalMilliseconds / 200.0;

                report.AppendLine();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "── 몸통 그리기 비용 ── 항공 {0}기(4기종) + 지상 {1}대 = RenderMesh 호출 {2}개 · " +
                    "{3:F3}ms/프레임 · 호출당 {4:F2}µs",
                    units.Aircraft.Count, ground, calls, perFrame,
                    calls > 0 ? perFrame * 1000.0 / calls : 0.0));

                // 탑승 중인 대원이 안 그려지는지. 그려지면 소방차와 겹쳐 보인다.
                int aboard = 0, drawn = 0;
                foreach (Units.Unit unit in units.Units)
                {
                    if (unit is not Units.CrewSquad crew) continue;
                    if (crew.IsAboard) aboard++; else drawn++;
                }

                report.AppendLine($"  대원 분대 — 탑승 중 {aboard}개(안 그림) · 하차 {drawn}개(그림)");
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }
        }

        /// <summary>홀수 자리를 21×21 그림으로. 눈으로 위치를 보려는 것이다.</summary>
        private static string MapOddPositions(Mesh mesh)
        {
            Vector3[] verts = mesh.vertices;
            int[] tris = mesh.triangles;
            Bounds bounds = mesh.bounds;

            const int Steps = 21;
            var text = new StringBuilder();

            for (int iz = 0; iz < Steps; iz++)
            {
                text.Append("  ");
                for (int ix = 0; ix < Steps; ix++)
                {
                    var origin = new Vector3(
                        Mathf.Lerp(bounds.min.x, bounds.max.x, (ix + 0.5f) / Steps),
                        bounds.max.y + 10f,
                        Mathf.Lerp(bounds.min.z, bounds.max.z, (iz + 0.5f) / Steps));

                    int hits = 0;
                    for (int t = 0; t < tris.Length; t += 3)
                        if (RayDownHitsTriangle(origin, verts[tris[t]], verts[tris[t + 1]],
                                                verts[tris[t + 2]], out _)) hits++;

                    text.Append(hits == 0 ? ' ' : (hits & 1) == 1 ? 'X' : '.');
                }
                text.AppendLine();
            }

            return text.ToString();
        }

        /// <summary>메시 위에서 아래로 광선을 격자로 쏴 덮임과 면 방향을 센다.</summary>
        private static void ProbeMesh(Mesh mesh, out int inside, out int odd, out int backFacing,
                                      out int innerOdd)
        {
            inside = 0;
            odd = 0;
            backFacing = 0;
            innerOdd = 0;

            Vector3[] verts = mesh.vertices;
            int[] tris = mesh.triangles;
            Bounds bounds = mesh.bounds;

            const int Steps = 21;

            for (int iz = 0; iz < Steps; iz++)
            {
                for (int ix = 0; ix < Steps; ix++)
                {
                    // 가장자리를 정확히 스치면 판정이 흔들리므로 안쪽으로 조금 당긴다.
                    float fx = (ix + 0.5f) / Steps;
                    float fz = (iz + 0.5f) / Steps;

                    var origin = new Vector3(
                        Mathf.Lerp(bounds.min.x, bounds.max.x, fx),
                        bounds.max.y + 10f,
                        Mathf.Lerp(bounds.min.z, bounds.max.z, fz));

                    int hits = 0;
                    float nearest = float.MaxValue;
                    float nearestNormalY = 0f;

                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        Vector3 a = verts[tris[t]], b = verts[tris[t + 1]], c = verts[tris[t + 2]];

                        if (!RayDownHitsTriangle(origin, a, b, c, out float distance)) continue;

                        hits++;
                        if (distance >= nearest) continue;

                        nearest = distance;
                        nearestNormalY = Vector3.Cross(b - a, c - a).normalized.y;
                    }

                    if (hits == 0) continue;

                    inside++;
                    if ((hits & 1) == 1)
                    {
                        odd++;

                        // 실루엣 가장자리를 스치는 광선은 면과 거의 나란해서 교차를
                        // 한 번 놓치기 쉽다. 그건 메시 구멍이 아니라 재는 쪽 한계다.
                        // 안쪽 70 %만 따로 세어 진짜 구멍과 가른다.
                        bool innerX = Mathf.Abs(fx - 0.5f) < 0.35f;
                        bool innerZ = Mathf.Abs(fz - 0.5f) < 0.35f;
                        if (innerX && innerZ) innerOdd++;
                    }

                    // 유니티는 앞면 법선을 Cross(b-a, c-a)로 잡는다.
                    // 위에서 내려다보는데 이 값이 음수면 뒷면을 보고 있는 것이다.
                    if (nearestNormalY < 0f) backFacing++;
                }
            }
        }

        /// <summary>아래(-Y)로 쏜 광선이 삼각형을 맞는지. 앞뒤 구분 없이 센다.</summary>
        private static bool RayDownHitsTriangle(Vector3 origin, Vector3 a, Vector3 b, Vector3 c,
                                                out float distance)
        {
            distance = 0f;

            var direction = new Vector3(0f, -1f, 0f);
            Vector3 edge1 = b - a, edge2 = c - a;
            Vector3 h = Vector3.Cross(direction, edge2);
            float det = Vector3.Dot(edge1, h);

            if (Mathf.Abs(det) < 1e-9f) return false;   // 광선과 나란한 면

            float invDet = 1f / det;
            Vector3 s = origin - a;
            float u = Vector3.Dot(s, h) * invDet;
            if (u < 0f || u > 1f) return false;

            Vector3 q = Vector3.Cross(s, edge1);
            float v = Vector3.Dot(direction, q) * invDet;
            if (v < 0f || u + v > 1f) return false;

            distance = Vector3.Dot(edge2, q) * invDet;
            return distance > 0f;
        }

        /// <summary>
        /// 실제로 Play를 눌러 보는 검사.
        ///
        /// 컴파일과 배치모드 프로브로는 안 걸리는 종류가 있다. MonoBehaviour
        /// 생성자에서 유니티 오브젝트를 만드는 것이 그렇다 — 씬을 로드하며
        /// 컴포넌트가 만들어질 때만 터진다. 프로브는 그 타입을 안전한 자리에서
        /// 먼저 건드려 static 초기화를 끝내 버리므로 영영 못 본다.
        ///
        /// 그래서 진짜로 재생 모드에 들어갔다 나온다. 그 사이에 뜬 예외를 세고,
        /// 하나라도 있으면 실패로 끝낸다.
        ///
        /// -quit 없이 실행할 것. 재생 모드 진입이 도메인 리로드를 타므로
        /// 호출한 프레임에 끝나지 않는다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Play Mode Smoke Test")]
        public static void RunPlayModeSmokeTest()
        {
            SessionState.SetInt(SmokeFrameKey, 0);
            SessionState.SetInt(SmokeErrorKey, 0);
            SessionState.SetInt(SmokeActiveKey, 1);

            Subscribe();

            Debug.Log("[재생 검사] Play 진입.");
            EditorApplication.EnterPlaymode();
        }

        private const string SmokeFrameKey = "Bushfire.Smoke.Frames";
        private const string SmokeErrorKey = "Bushfire.Smoke.Errors";
        private const string SmokeActiveKey = "Bushfire.Smoke.Active";

        /// <summary>
        /// 재생 모드에 들어가면 도메인이 다시 로드되어 구독이 통째로 사라진다.
        /// 처음에 이걸 몰라 검사가 그대로 멈춰 있었다. 리로드 뒤에 다시 붙는다 —
        /// SessionState는 리로드를 넘어 살아남으므로 진행 중인지 여기서 알 수 있다.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void ResumeSmokeAfterReload()
        {
            if (SessionState.GetInt(SmokeActiveKey, 0) == 0) return;
            Subscribe();
        }

        private static void Subscribe()
        {
            Application.logMessageReceived -= OnSmokeLog;
            Application.logMessageReceived += OnSmokeLog;

            EditorApplication.update -= PollSmoke;
            EditorApplication.update += PollSmoke;
        }

        private static void OnSmokeLog(string message, string stack, LogType type)
        {
            if (type is not (LogType.Exception or LogType.Error)) return;

            // 우리 코드에서 난 것만 센다. 배치모드에서는 유니티 자체 패키지가
            // 예외를 뱉는다(Search 패키지의 시작 인덱싱이 그렇다). 그것까지 세면
            // 검사가 늘 빨간불이라 정작 우리 예외를 못 알아본다.
            if (!stack.Contains("Bushfire.") && !message.Contains("Bushfire.")) return;

            SessionState.SetInt(SmokeErrorKey, SessionState.GetInt(SmokeErrorKey, 0) + 1);
            Debug.Log($"[재생 검사] 예외/오류 잡힘 — {message}");
        }

        private static void PollSmoke()
        {
            int frames = SessionState.GetInt(SmokeFrameKey, 0) + 1;
            SessionState.SetInt(SmokeFrameKey, frames);

            // 들어가는 데 시간이 걸린다. 넉넉히 기다렸다가 판정한다.
            if (EditorApplication.isPlaying && frames < 240) return;
            if (!EditorApplication.isPlaying && frames < 120) return;

            EditorApplication.update -= PollSmoke;
            Application.logMessageReceived -= OnSmokeLog;
            SessionState.SetInt(SmokeActiveKey, 0);

            int errors = SessionState.GetInt(SmokeErrorKey, 0);
            bool entered = EditorApplication.isPlaying;

            Debug.Log($"[재생 검사] 결과 — 재생 진입 {entered} · " +
                      $"{frames}프레임 · 예외/오류 {errors}건");

            if (entered) EditorApplication.ExitPlaymode();

            // 재생 모드를 빠져나오는 데도 한 프레임이 필요하므로 조금 미룬다.
            EditorApplication.delayCall += () =>
                EditorApplication.Exit(errors == 0 && entered ? 0 : 1);
        }

        /// <summary>
        /// 상태별로 어떤 로터 표현이 나오는지 그대로 찍는다.
        ///
        /// "이륙했는데 날개가 일자로 서 있다"를 셋 중 하나로 좁히기 위한 것이다 —
        /// 상태 판정이 틀렸나, 전환이 안 도나, 원반이 안 그려지나.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Helicopter Rotor")]
        public static void RunRotorProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1, units.Station.Center);

            var holder = new GameObject("RotorProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("RotorProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            var report = new StringBuilder();
            report.AppendLine("[로터] 상태별 로터 표현");
            report.AppendLine("프레임마다 DrawAircraft를 부르며 상태와 spin을 찍는다.");
            report.AppendLine();

            try
            {
                renderer.EditorWire(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"));
                renderer.Bind(grid, config);

                var models = new Render.UnitModels();
                models.Bind(AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset"));

                camera.transform.position = new Vector3(0f, 500f, 0f);

                Units.Aircraft craft = units.Aircraft[0];
                float step = config.TickInterval;

                void Frame(int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        units.Tick(step, grid);
                        models.DrawAircraft(units.Aircraft, camera, terrainHolder.transform,
                                            config, 1f / 60f, renderer.SurfaceHeightAtGrid);
                    }
                }

                void Line(string label) =>
                    report.AppendLine($"  {label,-14} {models.DescribeRotor(craft)}");

                Frame(2);
                Line("착륙(초기)");

                // 불을 붙이고 투하 명령을 준다. 실제 플레이 경로다.
                int fx = grid.Width / 2, fy = grid.Height / 2;
                grid.TryIgnite(fx, fy);
                for (int i = 0; i < 200; i++) grid.Tick(step);

                units.SelectAll();
                units.CommandAt(grid, new Vector2Int(fx, fy), useRoads: false);

                Frame(1);
                Line("명령 직후");

                Frame(20);
                Line("0.3초 뒤");

                Frame(60);
                Line("1.3초 뒤");

                for (int round = 0; round < 6; round++)
                {
                    Frame(120);
                    Line($"이후 {(round + 1) * 2}초");
                }
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            report.AppendLine();
            report.AppendLine("  spin 1.00이면 원반만, 0.00이면 날개만 그려진다.");
            report.AppendLine("  Idle이 아닌데 spin이 안 오르면 전환이 안 도는 것이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 헬기와 소방차를 한 점에 같이 보내고 서로 얼마나 떨어지는지 본다.
        ///
        /// 실제 플레이 경로로 넣는다 — 드래그 선택(SelectInBox) 뒤 우클릭(CommandAt).
        /// 헬기가 그 경로에서 다른 가지를 타 분산을 통째로 건너뛰고 있었고,
        /// 게다가 헬기가 섞이면 소방차가 명령을 아예 못 받고 있었다.
        /// 명령 직후만이 아니라 이동 중 최소 거리도 잰다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Mixed Spread")]
        public static void RunMixedSpreadProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[혼합 분산] 간격 설정 {config.UnitSpacingCells:G}셀");
            report.AppendLine("드래그 선택 → 우클릭. 헬기 2기 + 소방차 3대를 같은 지점으로.");
            report.AppendLine();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            // 소방차를 한자리에 모아 두고 헬기도 같이 잡히게 한다.
            var staging = new Vector2(40f, 40f);
            var trucks = new List<Units.FireTruck>();
            foreach (Units.FireTruck truck in units.Trucks) trucks.Add(truck);

            for (int i = 0; i < Mathf.Min(3, trucks.Count); i++)
            {
                trucks[i].TeleportForTest(staging + new Vector2(i, 0f));
                trucks[i].SetAnchorForTest(staging + new Vector2(i, 0f));
            }

            // AddAircraft가 기지 좌표에 주기 오프셋을 더해 배치하므로 그만큼 빼서 넘긴다.
            // 첫 기체의 오프셋을 한 번만 빼므로 경헬기는 staging에, 중형 헬기는 그 옆 주기
            // 간격(5.5셀)만큼 떨어져 선다 — 둘이 겹쳐 서면 「이동 중 최소 거리」가 0으로 무의미해진다.
            Vector2 craftOffset = units.AircraftPadOffset(units.Aircraft.Count);
            units.SpawnAircraftForTest(Units.AircraftKind.LightHeli, 1, staging - craftOffset);
            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1, staging - craftOffset);

            var target = new Vector2Int(80, 80);
            grid.TryIgnite(target.x, target.y);
            for (int i = 0; i < 200; i++) grid.Tick(config.TickInterval);

            units.SelectInBox(staging - Vector2.one * 12f, staging + Vector2.one * 12f);

            int selectedTrucks = 0, selectedHelis = 0;
            foreach (Units.Unit unit in units.Selected)
            {
                if (unit is Units.FireTruck) selectedTrucks++;
                if (unit is Units.Aircraft) selectedHelis++;
            }

            report.AppendLine($"  박스 선택 — 소방차 {selectedTrucks}대 · 헬기 {selectedHelis}기");
            report.AppendLine($"  → {units.CommandAt(grid, target, useRoads: false)}");
            report.AppendLine();

            // 이동 중 최소 거리를 계속 잰다.
            float worstEver = float.MaxValue;
            string worstPair = "";

            float step = config.TickInterval;
            for (float t = 0f; t < 400f; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);

                Closest(units, out float distance, out string pair);
                if (distance >= worstEver) continue;

                worstEver = distance;
                worstPair = pair;
            }

            report.AppendLine("  도착 후 서로 거리");
            var all = new List<Units.Unit>();
            foreach (Units.FireTruck truck in units.Trucks) if (!truck.Lost) all.Add(truck);
            foreach (Units.Aircraft craft in units.Aircraft) if (!craft.Lost) all.Add(craft);

            for (int a = 0; a < all.Count; a++)
            {
                for (int b = a + 1; b < all.Count; b++)
                {
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,-12} ↔ {1,-12} {2,6:F2}셀",
                        all[a].Name, all[b].Name,
                        Vector2.Distance(all[a].Position, all[b].Position)));
                }
            }

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  이동 중 최소 거리 {0:F2}셀 ({1})", worstEver, worstPair));
            report.AppendLine("  설정 간격보다 작으면 이동 중에는 겹친다는 뜻이다.");

            Debug.Log(report.ToString());
        }

        private static void Closest(Units.UnitManager units, out float distance, out string pair)
        {
            distance = float.MaxValue;
            pair = "";

            var all = new List<Units.Unit>();
            foreach (Units.FireTruck truck in units.Trucks) if (!truck.Lost) all.Add(truck);
            foreach (Units.Aircraft craft in units.Aircraft) if (!craft.Lost) all.Add(craft);

            for (int a = 0; a < all.Count; a++)
            {
                for (int b = a + 1; b < all.Count; b++)
                {
                    float d = Vector2.Distance(all[a].Position, all[b].Position);
                    if (d >= distance) continue;

                    distance = d;
                    pair = $"{all[a].Name} ↔ {all[b].Name}";
                }
            }
        }

        /// <summary>
        /// 얇은 표시(리본)의 화면 굵기와 비용.
        ///
        /// 텍스처에 그리던 시절에는 굵기가 셀 하나(20m)로 고정이라 확대할수록
        /// 두꺼워졌다. 3D 리본으로 옮긴 뒤 어느 확대도에서도 같은 픽셀인지 본다.
        ///
        /// 비용은 "동시에 최악"으로 잰다 — 맵 대각선 경로 + 맵을 가로지르는
        /// 방화선 계획 + 같은 길이의 점선 도달선 + 테두리 둘 + 선택 원.
        /// 실제 판에서 이 다섯이 동시에 최대 길이인 경우는 없다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Overlay Lines")]
        public static void RunOverlayProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            var holder = new GameObject("OverlayProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("OverlayProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            var report = new StringBuilder();
            report.AppendLine($"[오버레이] 설정 굵기 {config.OverlayLineWidthPixels:G}px · " +
                              $"점선 마디 {config.OverlayDashPixels:G}px · " +
                              $"선택 원 반지름 {config.SelectionRingRadiusCells:G}셀");
            report.AppendLine();

            try
            {
                var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset");

                renderer.EditorWire(palette);
                renderer.Bind(grid, config);
                renderer.BindUnits(units);

                var lines = new Render.OverlayLines();
                lines.Bind(palette, config, grid, terrainHolder.transform,
                           renderer.SurfaceHeightAtGrid);

                const float ScreenHeight = 1080f;

                // 배치모드에는 화면이 없다. Screen.height를 그대로 쓰면 마디가
                // 잘게 쪼개져 비용이 부풀려진다.
                lines.ScreenHeightOverride = ScreenHeight;

                report.AppendLine("화면세로   셀당px   월드굵기   화면굵기   점선마디   예전(텍스처)");

                foreach (float cells in new[] { 6f, 48f, 220f })
                {
                    float world = lines.WorldWidthFor(cells, ScreenHeight);
                    float perCell = ScreenHeight / cells;
                    float screenPx = world / (cells * config.CellSizeMeters) * ScreenHeight;

                    // 마디 길이(셀) → 화면 px. 굵기와 같은 식이라 같이 일정해야 한다.
                    float dashCells = config.OverlayDashPixels * cells / ScreenHeight;
                    float dashPx = dashCells * perCell;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,6:F0}셀 {1,8:F1} {2,9:F2}m {3,9:F1}px {4,9:F1}px {5,12:F1}px",
                        cells, perCell, world, screenPx, dashPx, perCell));
                }

                report.AppendLine("  '예전'은 셀 하나(20m)를 칠했을 때의 화면 굵기다.");

                // ── 비용 ────────────────────────────────────────────
                var truck = units.Trucks[0];
                truck.TeleportForTest(new Vector2(5f, 5f));
                units.SelectOnly(truck);
                units.CommandAt(grid, new Vector2Int(grid.Width - 6, grid.Height - 6),
                                useRoads: true);

                camera.transform.position = new Vector3(0f, 2000f, 0f);

                // 맵을 대각으로 가로지르는 방화선 계획과 같은 길이의 점선.
                var longLine = new List<Vector2Int>();
                for (int i = 0; i < grid.Width; i++)
                    longLine.Add(new Vector2Int(i, Mathf.Min(grid.Height - 1, i)));

                void Frame(bool worst)
                {
                    lines.Begin(camera, 48f);

                    lines.Layer(Render.OverlayLines.LayerSelection);
                    lines.AddRing(palette.RangeRingColor, truck.Position,
                                  config.SelectionRingRadiusCells);

                    lines.Layer(Render.OverlayLines.LayerPath);
                    lines.AddCellPath(palette.MovePathColor, truck.Path, truck.PathIndex,
                                      head: truck.Position, lane: true);

                    if (worst)
                    {
                        lines.Layer(Render.OverlayLines.LayerFirebreakPreview);
                        lines.AddCellPath(palette.FirebreakPlanColor, longLine, 0);

                        lines.Layer(Render.OverlayLines.LayerPredicted);
                        lines.AddCellPath(palette.OrderMarkerColor, longLine, 0, dashed: true);

                        lines.Layer(Render.OverlayLines.LayerStation);
                        lines.AddSquareOutline(palette.FireTruckColor, new Vector2Int(20, 20), 7);

                        lines.Layer(Render.OverlayLines.LayerOrder);
                        lines.AddSquareOutline(palette.OrderMarkerColor, new Vector2Int(60, 60), 3);
                    }

                    lines.End();
                }

                double Measure(bool worst)
                {
                    for (int i = 0; i < 10; i++) Frame(worst);

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 200; i++) Frame(worst);
                    watch.Stop();

                    return watch.Elapsed.TotalMilliseconds / 200.0;
                }

                double worstMs = Measure(true);
                int worstTris = lines.Triangles;
                int worstDraws = lines.DrawCalls;

                double plainMs = Measure(false);
                int plainTris = lines.Triangles;
                int plainDraws = lines.DrawCalls;

                report.AppendLine();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "── 비용 ── 동시 최악(경로 {0}칸 + 방화선 {1}칸 + 점선 {1}칸 + 테두리2 + 원)",
                    truck.Path.Count, longLine.Count));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "           삼각형 {0} · 드로우 {1}번 · {2:F3}ms/프레임",
                    worstTris, worstDraws, worstMs));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "           평소(경로 {0}칸 + 원)  삼각형 {1} · 드로우 {2}번 · {3:F3}ms/프레임",
                    truck.Path.Count, plainTris, plainDraws, plainMs));

                // 짧은 경로. 실제 판에서 대부분의 시간이다.
                units.CommandAt(grid, new Vector2Int(10, 10), useRoads: true);
                double shortMs = Measure(false);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "           짧은 경로 {0}칸       삼각형 {1} · 드로우 {2}번 · {3:F3}ms/프레임",
                    truck.Path.Count, lines.Triangles, lines.DrawCalls, shortMs));
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 좌측통행이 마주 오는 차를 갈라 놓는가, 도로에 들고 날 때 튀지 않는가.
        ///
        /// 시뮬은 <b>한 번만</b> 돌린다. 차선은 그리기 전용이라 두 조건에서 위치가
        /// 똑같기 때문이다 — 같은 주행을 두 번 읽는 것이 정확한 대조군이다.
        /// 따로 돌리면 난수가 갈려 비교가 안 된다.
        ///
        /// 기수는 UnitModels와 똑같이 180도/초로 완만하게 돌린 값을 쓴다.
        /// 순간 이동 방향을 그대로 쓰면 차가 방향을 바꿀 때 오프셋이 좌우로
        /// 통째로 뒤집혀 "104% 튐"처럼 읽힌다 — 계기가 만든 수치다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Road Lanes")]
        public static void RunRoadLaneProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            var report = new StringBuilder();
            report.AppendLine($"[좌측통행] 차선 오프셋 {config.RoadLaneOffsetCells:G}셀 " +
                              $"({config.RoadLaneOffsetCells * config.CellSizeMeters:F1}m) · " +
                              $"도로 최소 폭 {config.RoadWidthMin}셀");

            if (units.Trucks.Count < 2)
            {
                report.AppendLine($"  소방차가 {units.Trucks.Count}대뿐이다. 2대가 필요하다.");
                Debug.Log(report.ToString());
                return;
            }

            // 도로가 가장 길게 뻗은 행. 마주 오는 상황을 만들려면 두 대가 같은
            // 도로 위에 있어야 한다.
            int roadRow = -1, best = 0;
            for (int y = 0; y < grid.Height; y++)
            {
                int count = 0;
                for (int x = 0; x < grid.Width; x++) if (grid.IsRoad(x, y)) count++;
                if (count > best) { best = count; roadRow = y; }
            }

            if (roadRow < 0)
            {
                report.AppendLine("  도로가 없다.");
                Debug.Log(report.ToString());
                return;
            }

            var a = units.Trucks[0];
            var b = units.Trucks[1];

            int fromX = 30, toX = grid.Width - 30;

            a.TeleportForTest(new Vector2(fromX + 0.5f, roadRow + 0.5f));
            a.SetAnchorForTest(a.Position);
            b.TeleportForTest(new Vector2(toX + 0.5f, roadRow + 0.5f));
            b.SetAnchorForTest(b.Position);

            units.SelectOnly(a);
            units.CommandAt(grid, new Vector2Int(toX, roadRow), useRoads: true);
            units.SelectOnly(b);
            units.CommandAt(grid, new Vector2Int(fromX, roadRow), useRoads: true);

            report.AppendLine($"  시험 도로: y={roadRow} · 도로 셀 {best}칸 · " +
                              $"경로 A {a.Path.Count}칸 / B {b.Path.Count}칸");

            var trackA = new List<Vector2>();
            var trackB = new List<Vector2>();

            float step = config.TickInterval;
            int ticks = 0;

            // 도착하면 멈춘다. 계속 돌리면 두 대가 소방서로 돌아가 한 점에
            // 겹쳐 서고, 그 정지 상태가 "최소 거리 0"으로 잡힌다.
            for (float t = 0f; t < 1200f; t += step)
            {
                units.Tick(step, grid);
                trackA.Add(a.Position);
                trackB.Add(b.Position);
                ticks++;

                if (a.PathIndex >= a.Path.Count && b.PathIndex >= b.Path.Count) break;
            }

            // UnitModels.VisualFor와 같은 방식으로 기수를 낸다.
            List<Vector2> Facings(List<Vector2> track)
            {
                var result = new List<Vector2>();
                float heading = 0f;
                Vector2 last = track[0];

                foreach (Vector2 at in track)
                {
                    Vector2 delta = at - last;
                    if (delta.sqrMagnitude > 0.0001f)
                    {
                        float target = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
                        heading = Mathf.MoveTowardsAngle(heading, target, step * 180f);
                        last = at;
                    }

                    float radians = heading * Mathf.Deg2Rad;
                    result.Add(new Vector2(Mathf.Sin(radians), Mathf.Cos(radians)));
                }

                return result;
            }

            List<Vector2> facingA = Facings(trackA);
            List<Vector2> facingB = Facings(trackB);

            bool OnRoad(Vector2 at) =>
                grid.IsRoad(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y));

            float minPlain = float.MaxValue, minLane = float.MaxValue;
            float maxFactorJump = 0f, maxOffsetJump = 0f;
            int bothOnRoad = 0, moving = 0, jumpAt = 0;
            var factors = new List<float>();

            Vector2 lastOffset = Vector2.zero;
            float lastFactor = 0f;
            float full = config.RoadLaneOffsetCells;

            for (int i = 0; i < trackA.Count; i++)
            {
                Vector2 offsetA = Render.RoadLanes.Offset(grid, config, trackA[i], facingA[i]);
                Vector2 offsetB = Render.RoadLanes.Offset(grid, config, trackB[i], facingB[i]);

                bool bothMoving = i > 0 &&
                                  (trackA[i] - trackA[i - 1]).sqrMagnitude > 1e-8f &&
                                  (trackB[i] - trackB[i - 1]).sqrMagnitude > 1e-8f;

                if (bothMoving)
                {
                    moving++;

                    if (OnRoad(trackA[i]) && OnRoad(trackB[i]))
                    {
                        bothOnRoad++;
                        minPlain = Mathf.Min(minPlain, Vector2.Distance(trackA[i], trackB[i]));
                        minLane = Mathf.Min(minLane,
                            Vector2.Distance(trackA[i] + offsetA, trackB[i] + offsetB));
                    }
                }

                // 진입·이탈이 얼마나 잘게 옮겨가는가. 크기(램프)와 방향을 갈라 본다.
                float factor = full > 0f ? offsetA.magnitude / full : 0f;
                factors.Add(factor);

                if (i > 0)
                {
                    if (Mathf.Abs(factor - lastFactor) > maxFactorJump)
                    {
                        maxFactorJump = Mathf.Abs(factor - lastFactor);
                        jumpAt = i;
                    }

                    maxOffsetJump = Mathf.Max(maxOffsetJump, (offsetA - lastOffset).magnitude);
                }

                lastFactor = factor;
                lastOffset = offsetA;
            }

            float cellSize = config.CellSizeMeters;

            report.AppendLine($"  {ticks}틱 주행 · 둘 다 움직인 틱 {moving} · " +
                              $"그중 둘 다 도로 위 {bothOnRoad}틱");

            if (bothOnRoad == 0)
            {
                report.AppendLine("  둘이 동시에 도로 위였던 적이 없다. 비교 불가.");
                Debug.Log(report.ToString());
                return;
            }

            report.AppendLine();
            report.AppendLine("  마주 오는 두 대의 최소 거리 (그려지는 자리 기준, 둘 다 도로 위일 때)");
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    차선 없음  {0:F3}셀 ({1:F2}m)", minPlain, minPlain * cellSize));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    좌측통행   {0:F3}셀 ({1:F2}m)   {2:+0.00;-0.00}m",
                minLane, minLane * cellSize, (minLane - minPlain) * cellSize));
            report.AppendLine("    소방차 표시 폭 3.8m — 이보다 가까우면 몸통이 겹친다.");
            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  진입·이탈 램프: 한 틱에 최대 {0:F1}% (7단계라 14.3%가 한 계단)",
                maxFactorJump * 100f));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  오프셋 전체 최대 변화: {0:F4}셀 ({1:F2}m) — 방향 회전까지 포함한 값",
                maxOffsetJump, maxOffsetJump * cellSize));

            // 가장 크게 튄 자리 앞뒤를 그대로 찍는다. 어디서 왜 튀는지는
            // 눈으로 보기 전에는 알 수 없다.
            report.AppendLine($"    가장 큰 튐은 {jumpAt}틱. 앞뒤를 그대로 찍는다:");
            report.AppendLine("      틱     위치            기수        도로위  램프");

            for (int k = Mathf.Max(0, jumpAt - 3);
                 k < Mathf.Min(factors.Count, jumpAt + 4); k++)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "     {0}{1,4} ({2,6:F2},{3,6:F2}) ({4,5:F2},{5,5:F2}) {6,6} {7,6:F2}",
                    k == jumpAt ? ">" : " ", k,
                    trackA[k].x, trackA[k].y, facingA[k].x, facingA[k].y,
                    OnRoad(trackA[k]) ? "예" : "아니오", factors[k]));
            }

            // 램프 전체 모양. 0~9로 눌러 한 줄에 담는다.
            var shape = new StringBuilder();
            foreach (float f in factors) shape.Append((int)(f * 9f + 0.5f));
            report.AppendLine($"    램프 전체({factors.Count}틱): {shape}");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 화면에 <b>실제로 그려진</b> 기수와 차선을 읽는다.
        ///
        /// 지난번 차선 프로브는 RoadLanes를 직접 불러 계산값만 봤다. 화면은
        /// UnitModels가 그리는데 거기서는 완만하게 돌아가는 heading을 썼고,
        /// 그래서 프로브는 10m가 벌어진다고 하는데 화면은 안 벌어졌다.
        /// 이제 UnitModels가 <b>그리기에 쓴 행렬</b>을 그대로 되읽는다.
        ///
        /// 렌더는 60fps, 시뮬은 0.1초 틱이다. 이 비율을 그대로 재현한다 —
        /// 예전 프로브는 틱마다 한 번만 돌려 회전 속도를 6배로 봤다.
        /// </summary>
        /// <summary>
        /// 벤치가 실제로 만드는 편성을 <b>세어서</b> 본다.
        ///
        /// "프로필을 넘긴다"는 코드만 읽어서는 편성을 알 수 없다. 프로필을 넘겨도
        /// 산 것이 없으면 항공기는 0기이고, CreateInstance로 만든 상점 목록은
        /// 애셋이 아니라 코드 기본 목록이라 살 수 있는 품목 자체가 다를 수 있다.
        /// 그래서 만들어 놓고 유닛을 센다.
        /// </summary>
        /// <remarks>
        /// 편성 — 미션 1 편성과 <see cref="SeasonFleet"/> 표준 편성을 <b>둘 다</b>
        /// 돌려 나란히 놓는다. 이 벤치 자체가 그 비교다.
        /// </remarks>
        /// <summary>
        /// MeasureProgression 계열이 편성을 반영하면 결과가 얼마나 달라지나.
        ///
        /// 그 계열 여섯 벤치(Run Progression Bench · Run Retreat Bench ·
        /// Screen Large Fire Seeds · Explain Zero Score · Tune Suppressed Cell Points ·
        /// Tune Extreme Suppression)가 전부 이 함수를 지난다. 여기서 한 번 재면
        /// 여섯 개가 같이 답해진다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Progression Fleet A/B")]
        public static void RunProgressionFleetAB()
        {
            var report = new StringBuilder();
            report.AppendLine("[진행 벤치 편성 A/B] 미션 1·3·5·7·9·11 · 시드 5개");
            report.AppendLine("  전 = 미션 1 편성(소방차 3 · 대원 1 · 항공 0)");
            report.AppendLine("  후 = SeasonFleet 표준 편성(불도저·고정익 제외)");
            report.AppendLine();
            report.AppendLine("  미션  편성            소실   진화  진화율   점수   순직  차량");

            foreach (int mission in new[] { 1, 3, 5, 7, 9, 11 })
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    bool fleet = pass == 1;

                    var lost = new List<float>();
                    var suppressed = new List<float>();
                    var scores = new List<float>();
                    var deaths = new List<float>();
                    var trucks = new List<float>();

                    for (int i = 0; i < 5; i++)
                    {
                        ProgressionResult r = MeasureProgression(
                            LargeFireSeeds[i], mission - 1, -1f, -1f,
                            seasonFleet: fleet);

                        lost.Add(r.lost);
                        suppressed.Add(r.suppressed);
                        scores.Add(r.score.Total);
                        deaths.Add(r.score.CrewDeaths);
                        trucks.Add(r.score.TrucksLost);
                    }

                    float Mid(List<float> values)
                    {
                        values.Sort();
                        return values[values.Count / 2];
                    }

                    float midLost = Mid(lost), midSup = Mid(suppressed);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4}  {1,-12} {2,7:F0} {3,6:F0} {4,6:F2}% {5,7:F0} {6,5:F0} {7,5:F0}",
                        mission, fleet ? "표준 편성" : "미션 1 편성",
                        midLost, midSup,
                        midLost + midSup > 0f ? midSup * 100f / (midLost + midSup) : 0f,
                        Mid(scores), Mid(deaths), Mid(trucks)));
                }
            }

            report.AppendLine();
            report.AppendLine("  중앙값 5시드. 이 계열은 병렬로 안 돌므로 시드를 늘리면 그만큼 길어진다.");

            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/>의 미션별 표준 편성. 이 벤치가 그 표를
        /// 만드는 데 쓰는 실측을 낸다(순환을 푸는 쪽).
        /// </remarks>
        /// <summary>
        /// 미션별 획득 점수를 <b>표준 편성으로</b> 잰다. 시즌 예산표의 근거다.
        ///
        /// 편성과 예산은 서로를 문다 — 편성이 커지면 더 벌고, 더 벌면 더 일찍 산다.
        /// 그래서 이 벤치를 돌려 예산을 얻고, 표를 고치고, 다시 돌린다. 표가
        /// 안 움직일 때까지가 한 바퀴다.
        ///
        /// 짝수 미션도 전부 잰다. 보간으로 메우면 누적 예산의 절반이 추정치가 된다.
        ///
        /// 시드는 12개 전부 쓴다. 몇 개면 충분한지는 결과에 같이 찍는다 —
        /// 앞 3·5·8·12개로 각각 중앙값을 내서 언제 안정되는지 본다.
        /// </summary>
        /// <remarks>
        /// <b>계절 시계가 들어온 뒤 뜻이 바뀌었다.</b> 예전에는 "한 여름 예산"이었고
        /// 지금은 <b>"한 해 예산"</b>이다 — 여름 뒤에 겨울이 붙기 때문이다.
        ///
        /// <b>숫자는 안 움직인다.</b> 겨울은 획득이 0이다(정산이 Active → Report
        /// 한 곳에서만 나고 겨울은 Active를 안 지난다). 겨울 상점은 새로 버는
        /// 자리가 아니라 <b>여름에 번 것을 쓰는 자리</b>다.
        ///
        /// 그래서 이 벤치는 그대로 두되 <b>읽을 때 뜻만 바꿔 읽는다.</b>
        /// 겨울에 점수를 매기게 되면 그때 다시 재야 한다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Season Budget")]
        public static void RunSeasonBudget() => RunSeasonBudgetWith(6f);

        /// <summary>
        /// 같은 벤치를 애셋의 수익 배율(1)로. 벤치는 줄곧 ×6 세계를 재 왔고 상점 가격·EarnedPerMission이 그 위에 맞춰졌는데
        /// 게임 애셋은 1이다(설정 머리의 ⚠). 「플레이어가 실제로 얼마를 버나 · 첫 소방차를 몇 판 만에 사나」를 두 세계에서 대 본다
        /// (2026-09-16 규모 진단). 사람 플레이 근사(첫 명령 시각 N)는 이 벤치에 없다 — 즉시 출동이라 상한이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Season Budget (revenue ×1 · 애셋)")]
        public static void RunSeasonBudgetAssetRevenue() => RunSeasonBudgetWith(1f);

        private static void RunSeasonBudgetWith(float Revenue)
        {
            const float Cap = 0.55f;

            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");

            if (catalog == null) { Debug.LogError("[예산] ShopCatalog.asset이 없다."); return; }

            var report = new StringBuilder();
            report.AppendLine($"[시즌 예산] 연차 1~{SeasonFleet.MaxYear}(축 이관 2026-09-22 · candidate B 6단) · 시드 {LargeFireSeeds.Length}개 · " +
                              $"수익 배율 {Revenue:G} · 상한 {Cap:G}");
            report.AppendLine("  편성은 SeasonFleet 표를 그대로 쓴다(상점 TryBuy 경로). ⚠ 판당 획득은 실측이고 연차당 판수는 자리표시자다 — SeasonFleet.cs 머리 주석 참조.");
            report.AppendLine();

            SimConfig probeConfig = BuildScoringConfig(LargeFireSeeds[0]);
            if (probeConfig == null) return;

            report.AppendLine("── 지금 표 ──");
            report.Append(SeasonFleet.Describe(catalog, probeConfig.TruckCount));
            report.AppendLine();

            report.AppendLine("── 연차 경계 미션에서의 판당 획득 (0에서 막힌 값. 프로필이 실제로 버는 것) ──");
            report.AppendLine("  판당 획득은 <평균>으로 잡는다 — 재는 대상이 판마다 번 돈의 합계이기 때문이다.");
            report.AppendLine("  중앙값·최소·최대도 같이 남긴다. 결과가 이봉분포라 숫자에서 지우면 안 된다.");
            report.AppendLine();
            report.AppendLine("   연차 미션상당  평균3   평균5   평균8  평균12  중앙값     최소     최대  0점판  출격·임차");

            var medians = new List<float>();
            var watch = System.Diagnostics.Stopwatch.StartNew();

            for (int year = 1; year <= SeasonFleet.MaxYear; year++)
            {
                int missionEquiv = SeasonFleet.MissionEquivalentOf(year);
                int count = LargeFireSeeds.Length;

                // 설정과 프로필은 <b>메인 스레드에서</b> 다 만든다. 워커에서는
                // AssetDatabase도 SerializedObject도 못 쓴다.
                var seeds = new int[count];
                var configs = new SimConfig[count];
                var profiles = new Game.PlayerProfile[count];

                for (int i = 0; i < count; i++)
                {
                    seeds[i] = LargeFireSeeds[i];
                    configs[i] = BuildMissionConfig(seeds[i], 1f, Revenue, Cap, true);
                    profiles[i] = SeasonFleet.ProfileForYear(catalog, year);
                }

                ScoreParts[] got = RunMissionsParallel(configs, seeds, missionEquiv, 0,
                                                       BenchParallelDegree, profiles);

                var earned = new List<float>();
                // 예산은 상점 포인트다 — 음수는 안 들어온다. 밸런싱용 Final과
                // 다르다는 것을 이름으로 드러낸다.
                foreach (ScoreParts part in got) earned.Add(part.Clamped);

                float Mean(int take)
                {
                    int n = Mathf.Min(take, earned.Count);
                    float sum = 0f;
                    for (int i = 0; i < n; i++) sum += earned[i];
                    return n > 0 ? sum / n : 0f;
                }

                var sorted = new List<float>(earned);
                sorted.Sort();

                int zeroes = 0;
                foreach (float value in earned) if (value <= 0.5f) zeroes++;

                float mean12 = Mean(earned.Count);
                medians.Add(mean12);

                float sortie = 0f;
                foreach (ScoreParts part in got) sortie += part.sortie / got.Length;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,7} {2,6:F0} {3,7:F0} {4,7:F0} {5,7:F0} {6,7:F0} {7,8:F0} {8,8:F0} " +
                    "{9,5}/{10,-3} {11,8:F0}",
                    year, missionEquiv, Mean(3), Mean(5), Mean(8), mean12,
                    sorted[sorted.Count / 2], sorted[0], sorted[sorted.Count - 1],
                    zeroes, earned.Count, sortie));
            }

            watch.Stop();

            // 다음 바퀴에 쓸 판당 획득. 이 줄을 SeasonFleet.EarnedPerMissionAtBoundary에 그대로 옮기면 된다.
            // ⚠ 이 값은 "판당" 획득이다 — SeasonFleet.EarnedPerYear(연간 총액)로 쓰려면 GamesPerYear를 곱해야 한다.
            report.AppendLine();
            report.AppendLine("── 다음 바퀴 (SeasonFleet.EarnedPerMissionAtBoundary에 그대로 넣을 판당 획득값) ──");

            var line = new StringBuilder("           ");
            for (int i = 0; i < medians.Count; i++)
                line.Append(string.Format(CultureInfo.InvariantCulture, " {0:F0}f,", medians[i]));
            report.AppendLine(line.ToString());

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0}판 {1:F1}초 (판당 {2:F1}초) · 병렬도 {3}",
                SeasonFleet.MaxYear * LargeFireSeeds.Length,
                watch.Elapsed.TotalSeconds,
                watch.Elapsed.TotalSeconds / (SeasonFleet.MaxYear * LargeFireSeeds.Length),
                BenchParallelDegree));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 연차 축(2026-09-22) — Mission.TickStandby가 실제로 Season.Year를 읽어 규모·동시발화를
        /// 정하는지 확인한다. 「코드에 있는데 실행 안 됨」을 이 세션에 여러 번 겪었다.
        /// 연차별로 SetYearForTesting → 발화까지 실제로 틱해서 mission.FireScale·IgnitionCount를
        /// candidate B 표와 대조한다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Year Axis Difficulty")]
        public static void RunYearAxisDifficultyProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[연차난이도] Season.Year별 실제 발화 규모·동시발화 — candidate B와 대조");
            report.AppendLine("  연차  기대규모  실제규모  기대동시  실제동시");

            bool ok = true;

            for (int year = 1; year <= 6; year++)
            {
                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                mission.Season.SetYearForTesting(year);

                float step = config.TickInterval;
                for (int i = 0; i < 400 && mission.Phase != Game.MissionPhase.Active; i++)
                {
                    grid.Tick(step);
                    mission.Tick(step, grid, units, units.Station);
                }

                float expectScale = config.FireScaleAtYear(year);
                int expectSimul = config.SimultaneousIgnitionsAtYear(year);
                float actualScale = mission.FireScale;
                int actualSimul = mission.IgnitionCount;

                bool rowOk = mission.Phase == Game.MissionPhase.Active
                    && Mathf.Approximately(actualScale, expectScale);
                // 동시발화는 지도 여백에 따라 실제로 다 못 붙을 수 있어(60회 시도 한도) <= 로 본다.
                if (mission.Phase != Game.MissionPhase.Active || actualSimul > expectSimul) rowOk = false;
                if (!rowOk) ok = false;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  {1,8:F2}  {2,8:F2}  {3,8}  {4,8}  {5}",
                    year, expectScale, actualScale, expectSimul, actualSimul, rowOk ? "" : "✘"));
            }

            report.AppendLine();
            report.AppendLine(ok
                ? "  ✔ 여섯 연차 전부 Mission이 Season.Year로 규모·동시발화를 낸다."
                : "  ✘ 기대와 다르다 — Mission.TickStandby가 아직 옛 MissionIndex를 읽고 있을 수 있다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// <b>Probe Year Axis Difficulty가 안 보는 자리를 본다.</b> 그 프로브는
        /// <c>Mission.Season.SetYearForTesting(year)</c>로 연차를 직접 꽂았다 —
        /// <c>RunMissionWith</c>·<c>RunMissionsParallel</c>이 실제로 쓰는 경로
        /// (<c>for (i &lt; missionNumber-1) mission.BeginNextFire();</c>)는 한
        /// 번도 안 지났다. <c>BeginNextFire</c>는 <c>MissionIndex</c>만 올리고
        /// <c>Season.Year</c>는 그대로 1이다 — 그러면 "미션 9로 불러 놓고" 실제로는
        /// 연차1·규모1.00짜리 불이 나갈 수 있다. 이 프로브가 그 간극을 잰다.
        ///
        /// SimBench.cs의 <c>RunMissionWith</c>·<c>RunMissionsParallel</c> 호출부
        /// 수십 곳이 이 경로다(Measure Season Budget 포함). ✘가 나오면 그 벤치들의
        /// mission=N 인자가 전부 연차1로 뭉개지고 있다는 뜻이고, 3·4단계(재측정)
        /// 전에 먼저 고쳐야 한다.
        ///
        /// 1절은 재현(그대로 두면 늘 ✘) — <c>RunMissionWith</c> 자신을 안 부르고
        /// 같은 코드를 복제해 문제가 있었다는 것만 보인다. <b>2절이 진짜 확인이다</b> —
        /// 고친 뒤의 <c>RunMissionWith</c>를 직접 불러 <c>tickProbe</c>로
        /// <c>grid.FireScale</c>(실제 격자에 적용된 값)을 읽는다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Bench Mission Year")]
        public static void RunBenchMissionYearProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[벤치미션연차] RunMissionWith와 같은 경로(BeginNextFire 반복)로 불렀을 때 실제 연차·규모");
            report.AppendLine("  미션  기대연차  실제연차  기대규모  실제규모  기대동시  실제동시");

            bool ok = true;
            int[] missions = { 1, 3, 5, 7, 9, 11 };

            foreach (int missionNumber in missions)
            {
                var grid = NewGrid(config, missionNumber);
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);

                // RunMissionWith(SimBench.cs)의 그 줄과 자리 하나까지 같다.
                for (int i = 0; i < missionNumber - 1; i++) mission.BeginNextFire();

                float step = config.TickInterval;
                for (int i = 0; i < 400 && mission.Phase != Game.MissionPhase.Active; i++)
                {
                    grid.Tick(step);
                    mission.Tick(step, grid, units, units.Station);
                }

                int expectYear = config.YearForMissionEquivalent(missionNumber);
                float expectScale = config.FireScaleAtYear(expectYear);
                int expectSimul = config.SimultaneousIgnitionsAtYear(expectYear);
                int actualYear = mission.Season.Year;
                float actualScale = mission.FireScale;
                int actualSimul = mission.IgnitionCount;

                bool rowOk = mission.Phase == Game.MissionPhase.Active
                    && actualYear == expectYear
                    && Mathf.Approximately(actualScale, expectScale);
                if (!rowOk) ok = false;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  {1,8}  {2,8}  {3,8:F2}  {4,8:F2}  {5,8}  {6,8}  {7}",
                    missionNumber, expectYear, actualYear, expectScale, actualScale,
                    expectSimul, actualSimul, rowOk ? "" : "✘"));
            }

            report.AppendLine();
            report.AppendLine(ok
                ? "  위 표는 재현이다 — SetYearForTesting을 안 부른 옛 패턴 그대로라 늘 ✘가 나와야 정상이다."
                : "  ✘ (재현, 예상대로) — BeginNextFire만으로는 Season.Year가 안 오른다. 아래가 실제 RunMissionWith다.");
            if (ok)
                report.AppendLine("  ⚠ 재현표가 ✔이면 이상하다 — 이 인라인 코드에 SetYearForTesting을 넣지 않았는지 확인할 것.");

            // ── 2. 실제 RunMissionWith(고친 뒤) — grid.FireScale로 실측 ──────
            report.AppendLine();
            report.AppendLine("── RunMissionWith(고친 뒤) 실측 — tickProbe로 grid.FireScale을 직접 읽는다 ──");
            report.AppendLine("  미션  기대규모  실제규모(RunMissionWith)");

            bool fixedOk = true;

            foreach (int missionNumber in missions)
            {
                SimConfig runConfig = BuildScoringConfig(LargeFireSeeds[0]);
                int expectYear2 = runConfig.YearForMissionEquivalent(missionNumber);
                float expectScale2 = runConfig.FireScaleAtYear(expectYear2);

                float observed = -1f;
                RunMissionWith(runConfig, LargeFireSeeds[0], missionNumber, 0,
                    idle: true,
                    tickProbe: (g, u, t) => { if (observed < 0f) observed = g.FireScale; });

                bool rowOk2 = observed >= 0f && Mathf.Approximately(observed, expectScale2);
                if (!rowOk2) fixedOk = false;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  {1,8:F2}  {2,8:F2}  {3}",
                    missionNumber, expectScale2, observed, rowOk2 ? "" : "✘"));
            }

            report.AppendLine();
            report.AppendLine(fixedOk
                ? "  ✔ RunMissionWith은 이제 미션 번호에서 올바른 연차 규모를 낸다(SetYearForTesting 적용 확인)."
                : "  ✘ RunMissionWith을 고쳤는데도 안 맞는다 — 수정 자리를 다시 볼 것.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 연차 해금 게이트(ShopItem.unlockYear)가 실제로 막는지 확인한다. 「코드에 있는데
        /// 실행 안 됨」을 이 세션에 여러 번 겪었다 — 애셋에 값이 실제로 들어갔는지까지 이걸로 본다.
        /// 연차3까지는 경헬·중형 2호기 구매가 실패하고, 연차4부터 성공해야 한다(candidate B).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Year Unlock Gate")]
        public static void RunYearUnlockGateProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[해금게이트] ShopCatalog.asset을 못 찾았다."); return; }

            var report = new StringBuilder();
            report.AppendLine("[해금게이트] 연차별 경헬·중형 2호기 구매 시도 — candidate B(연차4 문턱)");
            report.AppendLine("  연차  경헬가격  중형가격  경헬구매  중형구매");

            bool ok = true;

            for (int year = 1; year <= 6; year++)
            {
                var light = new Game.PlayerProfile(catalog) { CurrentYear = year };
                light.Earn(1_000_000f);   // 게이트만 보려는 것 — 돈은 충분히 준다
                int lightPrice = light.PriceOf(Game.UpgradeKind.LightHeli);
                bool lightBought = light.TryBuy(Game.UpgradeKind.LightHeli, out _);

                var medium = new Game.PlayerProfile(catalog) { CurrentYear = year };
                medium.Earn(1_000_000f);
                int mediumPrice = medium.PriceOf(Game.UpgradeKind.MediumHeli);
                bool mediumBought = medium.TryBuy(Game.UpgradeKind.MediumHeli, out _);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9} {2,9}  {3,6}  {4,6}",
                    year, lightPrice, mediumPrice,
                    lightBought ? "성공" : "실패", mediumBought ? "성공" : "실패"));

                bool expectBlocked = year < 4;
                if (expectBlocked && (lightBought || mediumBought)) ok = false;
                if (!expectBlocked && (!lightBought || !mediumBought)) ok = false;
            }

            report.AppendLine();
            report.AppendLine(ok
                ? "  ✔ 연차1~3 막힘 · 연차4~6 통과 — 기대대로 걸린다."
                : "  ✘ 기대와 다르다 — 애셋에 unlockYear가 실제로 안 들어갔거나 게이트 로직이 틀렸다.");

            // ── 겨울은 다음 연차를 본다 (SeasonClock.ShopUnlockYear, 2026-09-30) ──
            // Advance()만 써서 실제 플레이 경로 그대로 "겨울 연차3"에 닿는다(테스트 전용 세터 없이).
            // Fire1 → Adv → Off1 → Adv → Fire2 → Adv → Off2 → Adv → Fire3 → Adv → Off3. 5번.
            report.AppendLine();
            report.AppendLine("[겨울 게이트] Advance()로 실제 겨울 연차3에 닿아 SeasonClock.ShopUnlockYear를 본다.");

            SimConfig gateProbeConfig = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (gateProbeConfig != null)
            {
                var clock = new Game.SeasonClock(gateProbeConfig);
                for (int i = 0; i < 5; i++) clock.Advance();

                bool wintering = !clock.IsFireSeason && clock.Year == 3;
                int gateYear = clock.ShopUnlockYear;

                var winterLight = new Game.PlayerProfile(catalog) { CurrentYear = gateYear };
                winterLight.Earn(1_000_000f);
                bool winterBought = winterLight.TryBuy(Game.UpgradeKind.LightHeli, out string msg);

                bool gateOk = wintering && gateYear == 4 && winterBought;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  계절={0} 연차={1} (겨울 연차3 도달: {2}) · ShopUnlockYear={3} · 경헬 2호기 구매: {4}",
                    clock.Name, clock.Year, wintering ? "✔" : "✘", gateYear,
                    winterBought ? "성공" : $"실패({msg})"));
                report.AppendLine(gateOk
                    ? "  ✔ 겨울 연차3 → ShopUnlockYear 4 → 연차4 게이트 품목 구매 성공."
                    : "  ✘ 기대와 다르다.");
                ok &= gateOk;
            }

            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 무관 — 클릭 판정만 본다. 유닛은 발판이다.
        /// </remarks>
        /// <summary>
        /// 클릭 한 번에 원하는 유닛이 잡히는가, 두 번 클릭하면 엉뚱한 데로 넘어가는가.
        ///
        /// 순환은 원래 <b>겹친 유닛</b>을 고르려고 만든 것이다. 그 목적이 아직
        /// 살아 있는지(겹치는 상황이 남아 있는지)도 같이 잰다 — 남아 있지 않으면
        /// 순환 자체를 걷어내는 것이 맞고, 남아 있으면 좁히는 것이 맞다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Click Selection")]
        public static void RunClickProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");

            // 소방차 4대가 되도록 한 대 사 둔다. 기본은 3대다.
            var profile = new Game.PlayerProfile(catalog);
            profile.Earn(1000000f);
            profile.TryBuy(Game.UpgradeKind.ExtraTruck, out _);

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);

            foreach (Units.AircraftKind kind in new[]
                     { Units.AircraftKind.LightHeli, Units.AircraftKind.MediumHeli,
                       Units.AircraftKind.Seat, Units.AircraftKind.Lat })
                units.SpawnAircraftForTest(kind, 1, units.Station.Center);

            const float PickRadius = 5f;   // FireSimRunner.unitPickRadiusCells

            var report = new StringBuilder();
            report.AppendLine("[클릭 선택] 클릭 반경 5셀 · 기지 배치");
            report.AppendLine();

            // ── 1. 실제 간격 ────────────────────────────────────────
            report.AppendLine("── 1. 유닛 사이 실제 간격(셀) — 5셀 안에 남이 들어오나 ──");
            report.AppendLine("  유닛            가장 가까운 남      거리   반경 안에 남");

            foreach (Units.Unit unit in units.Units)
            {
                Units.Unit closest = null;
                float best = float.MaxValue;
                int within = 0;

                foreach (Units.Unit other in units.Units)
                {
                    if (ReferenceEquals(other, unit)) continue;

                    float distance = Vector2.Distance(unit.Position, other.Position);
                    if (distance <= PickRadius) within++;
                    if (distance >= best) continue;

                    best = distance;
                    closest = other;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} {1,-16} {2,6:F2} {3,10}",
                    unit.Name, closest != null ? closest.Name : "없음", best, within));
            }

            // ── 2. 첫 클릭에 그 유닛이 잡히나 ───────────────────────
            report.AppendLine();
            report.AppendLine("── 2. 그 유닛 자리를 클릭하면 그 유닛이 잡히나 ──");
            report.AppendLine("  유닛            첫 클릭        두 번째 클릭     세 번째 클릭");

            foreach (Units.Unit unit in units.Units)
            {
                units.SelectOnly(null);

                units.SelectAt(unit.Position, PickRadius);
                string first = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";

                units.SelectAt(unit.Position, PickRadius);
                string second = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";

                units.SelectAt(unit.Position, PickRadius);
                string third = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} {1,-14} {2,-16} {3}{4}",
                    unit.Name, first, second, third,
                    first == unit.Name && second == first ? "" : "   ← 어긋남"));
            }

            // ── 3. 순환이 아직 필요한 상황이 남아 있나 ───────────────
            report.AppendLine();
            report.AppendLine("── 3. 순환이 없으면 못 고르는 상황이 아직 있나 ──");

            Units.CrewSquad crew = units.Crew;
            Units.FireTruck carrier = crew != null ? crew.Carrier : null;

            if (crew != null && carrier != null)
            {
                // 실제 경로로 태운다 — 대원 선택 후 소방차 우클릭.
                units.SelectOnly(crew);
                units.CommandAt(grid, carrier.CurrentCell, useRoads: true);
                for (int i = 0; i < 1200 && !crew.IsAboard; i++) units.Tick(0.1f, grid);

                // 탑승 판정이 선 <b>다음</b> 틱에 자리가 차에 붙는다(Tick 안에서
                // Position = carrier.Position). 판정 순간에 멈추면 아직 탑승
                // 반경만큼 떨어져 있어 "겹쳤다"를 못 재게 된다 — 처음에 그래서
                // 2.9셀로 나왔다.
                for (int i = 0; i < 5; i++) units.Tick(0.1f, grid);

                report.AppendLine($"  대원 탑승 {crew.IsAboard} · " +
                                  $"대원↔소방차 거리 {Vector2.Distance(crew.Position, carrier.Position):F3}셀");

                units.SelectOnly(null);
                units.SelectAt(carrier.Position, PickRadius);
                string one = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";
                units.SelectAt(carrier.Position, PickRadius);
                string two = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";
                units.SelectAt(carrier.Position, PickRadius);
                string three = units.Selected.Count == 1 ? units.Selected[0].Name : "없음";

                report.AppendLine($"  같은 자리 세 번 클릭 — {one} → {two} → {three}");
                report.AppendLine("  탑승한 대원은 소방차와 거리 0이라 순환으로만 고를 수 있다.");
                report.AppendLine("  둘이 번갈아 나오면 순환이 아직 제 일을 하는 것이다.");
            }
            else
            {
                report.AppendLine("  대원 또는 소속 소방차가 없어 못 쟀다.");
            }

            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Bench Fleets")]
        public static void RunBenchFleetProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[벤치 편성] 각 생성 방식이 실제로 만드는 유닛을 세어 본다");
            report.AppendLine($"  SimConfig.TruckCount = {config.TruckCount}");
            report.AppendLine();
            report.AppendLine("  방식                                   소방차 불도저 대원  경헬 중형 SEAT LAT  합계");
            report.AppendLine("  " + new string('-', 92));

            void Count(string label, Units.UnitManager units)
            {
                int trucks = units.Trucks.Count;
                int dozers = units.Dozers.Count;
                int crews = units.Crews.Count;

                int light = 0, medium = 0, seat = 0, lat = 0;
                foreach (Units.Aircraft craft in units.Aircraft)
                {
                    switch (craft.Kind)
                    {
                        case Units.AircraftKind.LightHeli: light++; break;
                        case Units.AircraftKind.MediumHeli: medium++; break;
                        case Units.AircraftKind.Seat: seat++; break;
                        default: lat++; break;
                    }
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-38} {1,4} {2,6} {3,5} {4,4} {5,4} {6,4} {7,4} {8,5}",
                    label, trucks, dozers, crews, light, medium, seat, lat,
                    units.Units.Count));
            }

            // ── 기준: 실제 판이 만드는 편성 ──────────────────────────
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");

            if (catalog == null)
            {
                report.AppendLine("  ShopCatalog.asset이 없다 — 기준을 못 만든다.");
                Debug.Log(report.ToString());
                return;
            }

            var fresh = new Game.PlayerProfile(catalog);
            Count("[기준] 실제 판 · 갓 시작한 프로필", new Units.UnitManager(NewGrid(config), config, fresh));

            // 시즌을 좀 진행한 프로필. 상점에서 한 종류씩 사 둔다.
            var bought = new Game.PlayerProfile(catalog);
            bought.Earn(100000000f);
            foreach (Game.UpgradeKind kind in new[]
                     { Game.UpgradeKind.ExtraTruck, Game.UpgradeKind.ExtraCrew,
                       Game.UpgradeKind.ExtraDozer, Game.UpgradeKind.LightHeli,
                       Game.UpgradeKind.MediumHeli, Game.UpgradeKind.Seat,
                       Game.UpgradeKind.Lat })
                bought.TryBuy(kind, out _);

            Count("[기준] 실제 판 · 한 종류씩 구매한 프로필",
                  new Units.UnitManager(NewGrid(config), config, bought));

            report.AppendLine();

            // ── 벤치들이 쓰는 방식 ───────────────────────────────────
            Count("프로필 없음 (벤치 대다수)", new Units.UnitManager(NewGrid(config), config));

            var withHelis = new Units.UnitManager(NewGrid(config), config);
            withHelis.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2,
                                           withHelis.Station.Center);
            Count("RunMissionWith(helis: 2) — 점수 벤치", withHelis);

            var fourKinds = new Units.UnitManager(NewGrid(config), config);
            foreach (Units.AircraftKind kind in new[]
                     { Units.AircraftKind.LightHeli, Units.AircraftKind.MediumHeli,
                       Units.AircraftKind.Seat, Units.AircraftKind.Lat })
                fourKinds.SpawnAircraftForTest(kind, 1, fourKinds.Station.Center);
            Count("프로필 없음 + 4기종 1기 (Crew Start·Meshes)", fourKinds);

            // MeasureScore의 불도저 시나리오. 상점 목록을 애셋이 아니라
            // CreateInstance로 만든다 — 코드 기본 목록이라 품목이 다를 수 있다.
            var codeCatalog = ScriptableObject.CreateInstance<Game.ShopCatalog>();
            var dozerProfile = new Game.PlayerProfile(codeCatalog);
            dozerProfile.Earn(1000000f);
            bool boughtDozer = dozerProfile.TryBuy(Game.UpgradeKind.ExtraDozer, out string dozerMessage);

            Count("MeasureScore(DozerLine) — CreateInstance 목록",
                  new Units.UnitManager(NewGrid(config), config, dozerProfile));

            report.AppendLine();
            report.AppendLine($"  CreateInstance<ShopCatalog> 품목 수 {codeCatalog.Items.Count} · " +
                              $"애셋 품목 수 {catalog.Items.Count}");
            report.AppendLine($"  CreateInstance 목록으로 불도저 구매 — 성공 {boughtDozer} · \"{dozerMessage}\"");

            Object.DestroyImmediate(codeCatalog);

            report.AppendLine();
            report.AppendLine("  ※ 갓 시작한 프로필과 프로필 없음이 같은 줄로 나오면, 벤치가 프로필을");
            report.AppendLine("    안 넘기는 것 자체는 구멍이 아니다. 구멍은 '산 것이 있는 편성을");
            report.AppendLine("    재는 벤치가 없다'는 쪽이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 유닛이 실제로 화면에 그려지는가, 그려진다면 몇 픽셀인가.
        ///
        /// "대원이 안 보인다"를 둘로 가르기 위한 것이다 — 아예 안 그려지는 것과
        /// 그려지는데 1px이라 안 보이는 것은 고칠 자리가 다르다. 그래서 그리기가
        /// <b>실제로 넘긴</b> 행렬(UnitModels.LastGroundDraws)만 읽고, 화면 크기도
        /// 그 행렬을 카메라로 투영해서 낸다. 진단이 크기를 따로 계산하면 화면과
        /// 다른 답을 볼 수 있다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Unit Visibility")]
        public static void RunUnitVisibilityProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset");
            if (palette == null) { Debug.LogError("[유닛표시] FirePalette가 없다."); return; }

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            // 기본 편성에는 항공기가 없다. 네 기종을 한 기씩 띄워 놓고 잰다.
            foreach (Units.AircraftKind kind in new[]
                     { Units.AircraftKind.LightHeli, Units.AircraftKind.MediumHeli,
                       Units.AircraftKind.Seat, Units.AircraftKind.Lat })
                units.SpawnAircraftForTest(kind, 1, units.Station.Center);

            var holder = new GameObject("VisibilityProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("VisibilityProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            var report = new StringBuilder();
            report.AppendLine("[유닛표시] 무엇이 몇 개 그려지고 화면에서 몇 px인가");
            report.AppendLine($"  기울기 {config.CameraTiltDegrees:F0}도 · 시야각 {config.CameraFieldOfView:F0}도 · " +
                              $"화면비 {ProbeAspect:F3} 고정 · 세로 1080px 기준");
            report.AppendLine();

            try
            {
                renderer.EditorWire(palette);
                renderer.Bind(grid, config);
                renderer.BindUnits(units);

                var unitModels = new Render.UnitModels();
                unitModels.Bind(palette, UnitModelImport.LoadTruckMesh());

                // ── 1. 대원 하차 판정 ───────────────────────────────
                report.AppendLine("── 1. 대원이 소방차에서 내렸는가 (IsAboard) ──");
                report.AppendLine("  탑승 중이면 몸통을 안 그린다. 그리는 쪽 조건이 그것 하나뿐이라");
                report.AppendLine("  이 값이 곧 그려지는가다.");
                report.AppendLine();
                report.AppendLine("  시점              분대            IsAboard  자리(셀)        상태");

                void Snapshot(string when)
                {
                    foreach (Units.CrewSquad crew in units.Crews)
                    {
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  {0,-16} {1,-14} {2,-8} ({3,5:F1},{4,5:F1})  {5}",
                            when, crew.Name, crew.IsAboard, crew.Position.x, crew.Position.y,
                            crew.StatusText));
                    }
                }

                Snapshot("판 시작");

                // 시작 자리가 쓸 만한 땅인가. 소방서는 도로 위이고 하천을 피해
                // 서지만 대원은 그 옆에 고정 오프셋으로 놓이므로 따로 봐야 한다.
                // 한 시드만 보고 넘어가면 자리에 따라 갈리는 것을 놓친다.
                report.AppendLine();
                report.AppendLine("── 2. 시작 자리 점검 (대형 화재 시드 전부) ──");
                report.AppendLine("  시드   소방서      대원         하천  소방차까지(셀)");

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig seedConfig = BuildScoringConfig(seed);
                    if (seedConfig == null) break;

                    var seedGrid = NewGrid(seedConfig);
                    var seedUnits = new Units.UnitManager(seedGrid, seedConfig);

                    Units.CrewSquad seedCrew = seedUnits.Crew;
                    if (seedCrew == null) continue;

                    Vector2Int at = seedCrew.CurrentCell;
                    bool water = seedGrid.GetCell(at.x, at.y).isWater;

                    float nearest = float.MaxValue;
                    foreach (Units.FireTruck seedTruck in seedUnits.Trucks)
                        nearest = Mathf.Min(nearest,
                                            Vector2.Distance(seedTruck.Position, seedCrew.Position));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,4}  ({1,3},{2,3})  ({3,3},{4,3})  {5,-5} {6,10:F1}",
                        seed, seedUnits.Station.Cell.x, seedUnits.Station.Cell.y,
                        at.x, at.y, water ? "하천" : "육지", nearest));
                }

                report.AppendLine("    하천이 하나라도 뜨면 그 시드에서 대원이 물 위에 선다.");
                report.AppendLine($"    소방차까지 거리가 탑승 반경({config.BoardingRadiusCells:F0}셀)보다 " +
                                  "멀어야 클릭으로 따로 고를 수 있다.");

                // 실제 플레이어 경로로 내린다. 벤치 훅으로 IsAboard를 직접 건드리면
                // 정작 막힌 자리를 건너뛴다 — 클릭 순환과 CommandAt이 그 자리다.
                var truck = units.Trucks[0];
                const float PickRadius = 5f;      // FireSimRunner.unitPickRadiusCells

                units.SelectAt(truck.Position, PickRadius);
                string first = units.Selected.Count > 0 ? units.Selected[0].Name : "없음";

                // 같은 자리를 다시 찍으면 다음 유닛으로 순환한다. 대원이 잡힐 때까지.
                int cycles = 0;
                while (cycles < 8 &&
                       !(units.Selected.Count == 1 && units.Selected[0] is Units.CrewSquad))
                {
                    units.SelectAt(truck.Position, PickRadius);
                    cycles++;
                }

                string picked = units.Selected.Count > 0 ? units.Selected[0].Name : "아무것도 못 잡음";

                report.AppendLine();
                report.AppendLine($"  소방차 자리 클릭 → 처음 잡힌 것 {first} · " +
                                  $"{cycles}번 더 순환해서 {picked}");

                var target = new Vector2Int(
                    Mathf.Clamp(truck.CurrentCell.x + 6, 0, grid.Width - 1),
                    Mathf.Clamp(truck.CurrentCell.y + 6, 0, grid.Height - 1));

                string message = units.CommandAt(grid, target, useRoads: true);
                report.AppendLine($"  우클릭 ({target.x},{target.y}) → {message}");
                report.AppendLine();

                Snapshot("명령 직후");
                for (int i = 0; i < 40; i++) units.Tick(0.1f, grid);
                Snapshot("4초 뒤");

                // ── 3. 박스 선택 우선순위 ───────────────────────────
                report.AppendLine();
                report.AppendLine("── 3. 박스 선택 우선순위 (차량이 있으면 대원은 빠진다) ──");
                report.AppendLine("  우드래그 판정도 같이 본다 — HasCrewSelected가 참이면 우드래그가");
                report.AppendLine("  패닝이 아니라 방화선 명령으로 읽힌다(CrewSquad 또는 불도저).");
                report.AppendLine();
                report.AppendLine("  박스                    소방차 대원 항공 불도저  HasCrewSelected");

                void Box(string label, Vector2 from, Vector2 to)
                {
                    units.SelectInBox(from, to);

                    int nTruck = 0, nCrew = 0, nAir = 0, nDozer = 0;
                    foreach (Units.Unit picked in units.Selected)
                    {
                        if (picked is Units.FireTruck) nTruck++;
                        else if (picked is Units.CrewSquad) nCrew++;
                        else if (picked is Units.Aircraft) nAir++;
                        else if (picked is Units.Bulldozer) nDozer++;
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-22} {1,5} {2,4} {3,4} {4,6}  {5}",
                        label, nTruck, nCrew, nAir, nDozer, units.HasCrewSelected));
                }

                Units.CrewSquad boxCrew = units.Crews[0];

                Box("격자 전체", Vector2.zero, new Vector2(grid.Width, grid.Height));

                // 대원을 빈 자리로 옮기고 잰다. 명령을 받아 걷다가 소방차 옆에
                // 서 있으면 "대원만 감싸는 박스"에 차가 딸려 들어와 다른 것을 재게 된다.
                Vector2 parked = boxCrew.Position;
                boxCrew.Position = new Vector2(40f, 40f);
                Box("대원만 감싸기", boxCrew.Position - Vector2.one, boxCrew.Position + Vector2.one);
                boxCrew.Position = parked;
                Box("소방차 한 대만", truck.Position - Vector2.one, truck.Position + Vector2.one);
                Box("소방서 일대", truck.Position - Vector2.one * 8f, truck.Position + Vector2.one * 8f);

                // ── 4. 실제로 그려진 것 ─────────────────────────────
                const float NormalCells = 48f;
                AimProbeCamera(camera, config, renderer, NormalCells);

                unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                           config, grid, 1f / 60f,
                                           renderer.SurfaceHeightAtGrid, units.IsSelected);
                unitModels.DrawAircraft(units.Aircraft, camera, terrainHolder.transform,
                                        config, 1f / 60f, renderer.SurfaceHeightAtGrid,
                                        units.IsSelected);

                int crewCount = 0, crewDrawn = 0;
                foreach (Units.CrewSquad crew in units.Crews)
                {
                    crewCount++;
                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                        if (ReferenceEquals(record.unit, crew)) crewDrawn++;
                }

                // 「건」은 RenderMesh 호출이지 유닛이 아니다. 소방차 한 대가 슬롯 넷 =
                // 넉 건이라, 유닛 수는 unit을 따로 세어 옆에 적는다.
                var groundUnits = new HashSet<Units.Unit>();
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                    groundUnits.Add(record.unit);

                report.AppendLine();
                report.AppendLine("── 4. 그리기에 실제로 넘어간 것 (일반 줌 48셀 = 960m) ──");
                report.AppendLine($"  지상 {unitModels.LastGroundDraws.Count}건(유닛 {groundUnits.Count}개 — " +
                                  $"소방차는 슬롯 넷 = 넉 건) · 항공 {unitModels.LastAirDraws.Count}건 · " +
                                  $"대원 분대 {crewCount}개 중 {crewDrawn}개가 그려졌다");
                report.AppendLine();
                report.AppendLine("  유닛            부위   슬롯     자리(월드 XZ)          가로x세로(px)  삼각형  재질");

                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                    AppendDrawRow(report, camera, record);
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
                    AppendDrawRow(report, camera, record);

                // ── 4b. 밑그림자 고리와 소방차가 화면에서 얼마나 어긋나나 ──
                // 유닛이 아직 실제 자리(소방서 = 도로 위)에 있을 때 잰다. §7처럼
                // 지도 중앙으로 옮기면 도로 밖이라 차선 오프셋이 0이 되어 못 본다.
                foreach (float cells in new[] { NormalCells, config.ZoomMinCellsVisible })
                    AppendShadowRingAlignment(report, camera, unitModels, units, renderer, grid,
                                              config, terrainHolder.transform, palette, cells);

                // ── 4c. 소방서 사각 — 나무가 비었나 · 흰 판이 불을 가리나 ──
                AppendStationSquareCheck(report, units, renderer, grid, palette);

                // ── 5. 선택 표시가 대원에게도 걸리는가 ───────────────
                report.AppendLine();
                report.AppendLine("── 5. 선택 원과 발광 ──");

                Units.CrewSquad crewOne = units.Crews.Count > 0 ? units.Crews[0] : null;
                if (crewOne != null)
                {
                    units.SelectOnly(crewOne);
                    unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                               config, grid, 1f / 60f,
                                               renderer.SurfaceHeightAtGrid, units.IsSelected);

                    string glow = "그려진 것이 없다";
                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                    {
                        if (!ReferenceEquals(record.unit, crewOne)) continue;

                        bool emissive = record.material != null &&
                                        record.material.IsKeywordEnabled("_EMISSION");
                        Color emission = emissive
                            ? record.material.GetColor("_EmissionColor") : Color.black;

                        glow = $"재질 {record.material?.name} · 발광 {emissive} " +
                               $"({emission.r:F2},{emission.g:F2},{emission.b:F2})";
                    }

                    report.AppendLine($"  대원 선택 → {glow}");

                    // 선택 원은 리본이다. 그린 뒤 삼각형 수와 화면 지름을 읽는다.
                    var lines = new Render.OverlayLines();
                    lines.Bind(palette, config, grid, terrainHolder.transform,
                               renderer.SurfaceHeightAtGrid);
                    lines.ScreenHeightOverride = 1080f;

                    lines.Begin(camera, NormalCells);
                    lines.Layer(Render.OverlayLines.LayerSelection);
                    lines.AddRing(palette.RangeRingColor, crewOne.Position,
                                  config.SelectionRingRadiusCells);
                    lines.End();

                    float ringMetres = config.SelectionRingRadiusCells * 2f * config.CellSizeMeters;
                    float normalMetres = NormalCells * config.CellSizeMeters;

                    report.AppendLine($"  선택 원 반지름 {config.SelectionRingRadiusCells:F1}셀 = " +
                                      $"지름 {ringMetres:F0}m · 리본 삼각형 {lines.Triangles}개 · " +
                                      $"선 굵기 {lines.LastWorldWidth:F1}m");
                    report.AppendLine($"    일반 줌에서 지름 {ringMetres / normalMetres * 1080f:F0}px");
                }

                // ── 6. 탑승 표식 ────────────────────────────────────
                report.AppendLine();
                report.AppendLine("── 6. 탑승 표식(안전헬멧) ──");
                report.AppendLine("  탑승 중일 때만 그리고, 태운 그 차(Carrier)에 붙는지 본다.");
                report.AppendLine();

                // 실제 플레이어 경로로 태운다 — 대원 선택 후 소방차 우클릭.
                units.SelectOnly(boxCrew);
                report.AppendLine($"  대원 선택 → 소방차 우클릭: " +
                                  $"{units.CommandAt(grid, truck.CurrentCell, useRoads: true)}");

                for (int i = 0; i < 1200 && !boxCrew.IsAboard; i++) units.Tick(0.1f, grid);

                report.AppendLine($"  {(boxCrew.IsAboard ? "탑승 완료" : "탑승 실패")} · " +
                                  $"Carrier = {(boxCrew.Carrier != null ? boxCrew.Carrier.Name : "없음")} " +
                                  $"(우클릭한 차 = {truck.Name})");

                foreach (float cells in new[] { NormalCells, config.ZoomMinCellsVisible })
                {
                    AimProbeCamera(camera, config, renderer, cells);

                    // 표식을 화면 중앙에서 잰다. 차를 가운데 세워야 원근이 같다.
                    var stand = new Vector2(100f, 100f);
                    truck.TeleportForTest(stand);
                    boxCrew.Position = stand;

                    unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                               config, grid, 1f / 60f,
                                               renderer.SurfaceHeightAtGrid);

                    int helmets = 0;
                    Vector2 size = Vector2.zero;
                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                    {
                        if (record.part != "헬멧") continue;
                        helmets++;
                        size = ScreenSizePixels(camera, record.mesh, record.matrix);
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  화면 세로 {0,3:F0}셀 — 표식 {1}개 · {2:F1}x{3:F1}px",
                        cells, helmets, size.x, size.y));
                }

                // 하차시키면 사라져야 한다. 같은 경로로 되돌린다.
                units.SelectOnly(boxCrew);
                units.CommandAt(grid, new Vector2Int(102, 102), useRoads: false);

                unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                           config, grid, 1f / 60f,
                                           renderer.SurfaceHeightAtGrid);

                int afterDismount = 0;
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                    if (record.part == "헬멧") afterDismount++;

                report.AppendLine($"  하차 명령 뒤 — IsAboard {boxCrew.IsAboard} · " +
                                  $"표식 {afterDismount}개 (0이어야 한다)");

                // ── 7. 확대도별 화면 크기 ───────────────────────────
                report.AppendLine();
                report.AppendLine("── 7. 확대도별 화면 크기 (그린 행렬을 카메라로 투영해서 잰 값) ──");

                foreach (float cells in new[] { NormalCells, config.ZoomMinCellsVisible })
                {
                    AimProbeCamera(camera, config, renderer, cells);

                    // 기체를 화면 중앙(카메라가 겨눈 자리)에 세워 놓고 잰다.
                    // 자리에 따라 원근 축척이 달라지므로 한 자리로 맞춰야 비교가 된다.
                    var centre = new Vector2(100f, 100f);
                    foreach (Units.Unit unit in units.Units) unit.Position = centre;
                    foreach (Units.Aircraft craft in units.Aircraft) craft.Position = centre;

                    unitModels.DrawAircraft(units.Aircraft, camera, terrainHolder.transform,
                                            config, 1f / 60f, renderer.SurfaceHeightAtGrid);
                    unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                               config, grid, 1f / 60f,
                                               renderer.SurfaceHeightAtGrid);

                    report.AppendLine();
                    report.AppendLine($"  화면 세로 {cells:F0}셀 = {cells * config.CellSizeMeters:F0}m");
                    report.AppendLine("  유닛            부위   슬롯     가로(px)  세로(px)   실제칠(px²)  채움률");
                    report.AppendLine("    ※ 실제칠 = 삼각형이 실제로 덮은 넓이. 테두리 상자는 크지만");
                    report.AppendLine("       속이 빈 십자면 눈에는 안 보인다 — 그 차이를 여기서 가른다.");
                    report.AppendLine("    ※ 소방차는 슬롯마다 한 줄이다. 슬롯의 실제칠은 그 슬롯 삼각형만 센 것이라");
                    report.AppendLine("       겹치는 부품(창문이 캡 위에, 탱크가 섀시 위에)이 있으면 합이 차 전체보다 크다.");

                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
                        AppendSizeRow(report, camera, record);
                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                        AppendSizeRow(report, camera, record);

                    AppendTruckWholeRow(report, camera, unitModels);
                    AppendTruckVisibleRows(report, camera, unitModels);
                }

                // 두 편성으로 본다. 미는 방향이 이름에서 오므로 대수가 바뀌면
                // 이름이 바뀌고("SEAT" → "SEAT 1") 누가 겹치는지가 통째로 달라진다.
                AppendAircraftColour(report, palette, unitModels);
                AppendTruckBodyLuminance(report, palette, grid);
                AppendFixedWingParts(report, config, unitModels, camera);
                AppendShopCrewDiagnosis(report, config, grid, renderer, unitModels, camera,
                                        terrainHolder.transform);

                AppendSeatDiagnosis(report, config, grid, renderer, unitModels, camera,
                                    terrainHolder.transform, 1);
                AppendSeatDiagnosis(report, config, grid, renderer, unitModels, camera,
                                    terrainHolder.transform, 2);

                // ── 8. 비행 고도에서 지형에 걸리는가 ─────────────────
                AppendTerrainClearance(report, config, grid, renderer, unitModels, units,
                                       camera, terrainHolder.transform);

                // ── 9. 삼각형 수 ────────────────────────────────────
                report.AppendLine();
                report.AppendLine("── 9. 메시 삼각형 수 ──");
                report.AppendLine("  메시            삼각형");

                int total = 0;
                foreach ((string name, Mesh mesh) in unitModels.DebugMeshes())
                {
                    if (mesh == null) continue;
                    int tris = mesh.triangles.Length / 3;
                    total += tris;
                    report.AppendLine($"  {name,-14} {tris,6}");
                }

                report.AppendLine($"  {"합계",-14} {total,6}  (기종별 메시 전부. 한 기체가 한 프레임에");
                report.AppendLine("                         그리는 것은 동체 + 날개·원반 중 하나다)");
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 게임과 같은 방식으로 카메라를 세운다. 확대도는 화면 <b>중앙</b> 축척으로
        /// 정의돼 있으므로, 재는 대상도 중앙에 놓아야 같은 것을 재게 된다.
        /// </summary>
        private static void AimProbeCamera(Camera camera, SimConfig config,
                                           Render.FireGridRenderer renderer, float visibleCells)
        {
            float cellSize = config.CellSizeMeters;
            float tilt = config.CameraTiltDegrees;
            float height = config.CameraHeightForVisibleCells(visibleCells);

            const float CentreX = 100f, CentreZ = 100f;
            float surface = renderer.SurfaceHeightAtGrid(CentreX, CentreZ);

            camera.orthographic = false;
            camera.fieldOfView = config.CameraFieldOfView;
            camera.aspect = ProbeAspect;
            camera.nearClipPlane = 0.3f;
            camera.farClipPlane = height * 60f + 100000f;
            camera.transform.SetPositionAndRotation(
                new Vector3(CentreX * cellSize, surface + height,
                            CentreZ * cellSize - height / Mathf.Tan(tilt * Mathf.Deg2Rad)),
                Quaternion.Euler(tilt, 0f, 0f));
        }

        /// <summary>
        /// 그린 메시가 화면에서 차지하는 가로·세로(px). 1080p 세로 기준.
        ///
        /// Camera.WorldToScreenPoint는 배치모드에서 pixelWidth·pixelHeight를 못 믿으므로
        /// 투영 행렬로 직접 NDC를 내고 1080을 곱한다.
        /// </summary>
        /// <param name="subMesh">
        /// 슬롯 하나만 잴 때의 서브메시 번호. 음수면 메시 전체(경계 상자 여덟 모서리).
        /// 슬롯은 경계 상자가 따로 없어 그 서브메시의 정점을 직접 투영한다 —
        /// 상자 모서리보다 조금 작게 나올 수 있다(정점이 상자 안에 있으므로).
        /// </param>
        private static Vector2 ScreenSizePixels(Camera camera, Mesh mesh, Matrix4x4 matrix,
                                                int subMesh = -1)
        {
            if (mesh == null) return Vector2.zero;

            if (subMesh >= 0 && subMesh < mesh.subMeshCount && mesh.subMeshCount > 1)
                return ScreenSizeOfSubMesh(camera, mesh, matrix, subMesh);

            Matrix4x4 viewProjection =
                camera.projectionMatrix * camera.worldToCameraMatrix * matrix;
            Bounds bounds = mesh.bounds;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;

            for (int corner = 0; corner < 8; corner++)
            {
                var local = new Vector3(
                    (corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                    (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                    (corner & 4) == 0 ? bounds.min.z : bounds.max.z);

                Vector4 clip = viewProjection * new Vector4(local.x, local.y, local.z, 1f);
                if (Mathf.Abs(clip.w) < 0.0001f) continue;

                float ndcX = clip.x / clip.w;
                float ndcY = clip.y / clip.w;

                minX = Mathf.Min(minX, ndcX); maxX = Mathf.Max(maxX, ndcX);
                minY = Mathf.Min(minY, ndcY); maxY = Mathf.Max(maxY, ndcY);
            }

            if (minX > maxX) return Vector2.zero;

            // NDC는 -1~1이고 세로가 1080px이므로 절반이 540px이다.
            return new Vector2((maxX - minX) * 540f * ProbeAspect, (maxY - minY) * 540f);
        }

        /// <summary>서브메시 하나가 화면에서 차지하는 테두리 상자(px). 그 서브메시의 정점만 투영한다.</summary>
        private static Vector2 ScreenSizeOfSubMesh(Camera camera, Mesh mesh, Matrix4x4 matrix,
                                                   int subMesh)
        {
            Matrix4x4 viewProjection =
                camera.projectionMatrix * camera.worldToCameraMatrix * matrix;

            Vector3[] verts = mesh.vertices;
            int[] tris = mesh.GetTriangles(subMesh);

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            var seen = new HashSet<int>();

            foreach (int index in tris)
            {
                if (!seen.Add(index)) continue;

                Vector3 v = verts[index];
                Vector4 clip = viewProjection * new Vector4(v.x, v.y, v.z, 1f);
                if (Mathf.Abs(clip.w) < 0.0001f) continue;

                float ndcX = clip.x / clip.w;
                float ndcY = clip.y / clip.w;

                minX = Mathf.Min(minX, ndcX); maxX = Mathf.Max(maxX, ndcX);
                minY = Mathf.Min(minY, ndcY); maxY = Mathf.Max(maxY, ndcY);
            }

            if (minX > maxX) return Vector2.zero;
            return new Vector2((maxX - minX) * 540f * ProbeAspect, (maxY - minY) * 540f);
        }

        /// <summary>진단 표의 슬롯 열. 서브메시가 하나뿐인 메시는 「—」.</summary>
        private static string SlotLabel(Render.UnitModels.DrawRecord record) =>
            string.IsNullOrEmpty(record.slotName) ? "—" : record.slotName;

        /// <summary>
        /// 그리기 하나 = 한 줄. <b>소방차는 슬롯 넷이라 넉 줄이다</b> — 크기·삼각형이
        /// 그 슬롯 것이지 차 전체가 아니다. 차 전체는 슬롯 넷의 합집합이다.
        /// </summary>
        private static void AppendDrawRow(StringBuilder report, Camera camera,
                                          Render.UnitModels.DrawRecord record)
        {
            Vector3 at = record.matrix.GetPosition();
            Vector2 size = ScreenSizePixels(camera, record.mesh, record.matrix, record.slot);
            int tris = record.mesh == null ? 0
                : record.mesh.subMeshCount > 1 ? record.mesh.GetTriangles(record.slot).Length / 3
                : record.mesh.triangles.Length / 3;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0,-14} {1,-6} {2,-7} ({3,8:F0},{4,8:F0})  {5,6:F1}x{6,-6:F1} {7,6}  {8}",
                record.unit.Name, record.part, SlotLabel(record), at.x, at.z, size.x, size.y, tris,
                record.material != null ? record.material.name : "없음"));
        }

        /// <summary>
        /// 소방차 한 대를 <b>슬롯 합쳐서</b> 한 줄로. 옛 상자 메시 시절의 실측
        /// (일반 줌 4.9×14.9px · 실제칠 59px²)과 같은 방식으로 잰 값이라 그것과 댈 수 있다.
        /// 슬롯 줄은 부품이 겹쳐 합이 전체보다 크므로 전체는 따로 재야 한다.
        /// </summary>
        private static void AppendTruckWholeRow(StringBuilder report, Camera camera,
                                                Render.UnitModels unitModels)
        {
            foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
            {
                if (record.unit is not Units.FireTruck || record.slot != 0) continue;

                Vector2 size = ScreenSizePixels(camera, record.mesh, record.matrix);
                float ink = ScreenInkPixels(camera, record.mesh, record.matrix);
                float box = size.x * size.y;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} {1,-6} {2,-7} {3,8:F1} {4,9:F1} {5,12:F1} {6,7:F0}%   ← 슬롯 넷 합침(경계 상자 기준)",
                    record.unit.Name, record.part, "전체", size.x, size.y, ink,
                    box > 0.01f ? ink / box * 100f : 0f));
                return;
            }
        }

        /// <summary>
        /// 밑그림자 고리(지면 표시)와 소방차 메시가 화면에서 얼마나 어긋나는지를 잰다.
        ///
        /// 「고리 중심에 차가 없다」를 세 갈래로 갈랐던 계기다. 전부 <b>그리기가 실제로
        /// 넘긴 값</b>에서 낸다 — 고리 중심은 OverlayLines가 리본을 놓는 식 그대로
        /// (<see cref="Render.OverlayLines.WorldPointOnLayer"/>), 차는 LastGroundDraws의 행렬이다.
        ///   차선   메시는 drawn = Position + RoadLanes.Offset 에 놓인다. 도로 위에서 진행 방향
        ///          왼쪽으로 roadLaneOffsetCells(0.25셀 = 5m)까지 벌어진다. <b>고리·선택 원은 이제
        ///          같은 drawn(UnitModels.GroundMarkerCell)을 쓴다</b> — 「새」 열이 0이어야 한다.
        ///          옛 식(unit.Position)도 「옛」 열로 같이 찍어 무엇이 사라졌는지 보이게 한다
        ///   투영   기울기 75도라 높이 h의 점은 지면 위 자리보다 h·cot(75°)만큼 화면 위쪽
        ///          (월드 +Z)에 찍힌다. 지붕 3.9m면 1.0m. 고리는 지면이라 안 밀린다 — 안 맞춘다
        ///   반지름 고리 7m 대 차 외접 6.4m — 여유 0.6m
        ///   지연   차를 실제로 움직여 놓고(명령 + 틱) 몸통을 그린 뒤 고리 중심을 읽는다.
        ///          Refresh와 같은 순서(몸통 → 지면 표시)라 원점−고리중심이 0이어야 하고,
        ///          「한 프레임 전 자리」와의 거리가 순서를 거꾸로 뒀을 때 보였을 지연이다
        /// 화면 px는 1080p 세로 기준, 고리 반지름은 화면 가로·세로 방향으로 따로 낸다
        /// (세로는 sin(75°)로 눌린다).
        /// </summary>
        private static void AppendShadowRingAlignment(StringBuilder report, Camera camera,
                                                      Render.UnitModels unitModels,
                                                      Units.UnitManager units,
                                                      Render.FireGridRenderer renderer,
                                                      FireGrid grid, SimConfig config,
                                                      Transform terrain, Render.FirePalette palette,
                                                      float cells)
        {
            AimProbeCamera(camera, config, renderer, cells);

            // 지연 검사용 — 한 대에 먼 목표를 주고 틱을 돌려 실제로 움직이게 한다.
            // 「한 프레임 전 자리」는 지금 그리기 전에 읽어 둔다.
            Units.FireTruck mover = units.Trucks.Count > 0 ? units.Trucks[0] : null;
            Vector2 movedFrom = Vector2.zero;
            if (mover != null)
            {
                units.SelectOnly(mover);
                var far = new Vector2Int(Mathf.Clamp(mover.CurrentCell.x + 12, 0, grid.Width - 1),
                                         Mathf.Clamp(mover.CurrentCell.y + 12, 0, grid.Height - 1));
                units.CommandAt(grid, far, useRoads: false);
                unitModels.DrawGroundUnits(units.Units, camera, terrain, config, grid, 1f / 60f,
                                           renderer.SurfaceHeightAtGrid);
                movedFrom = unitModels.GroundMarkerCell(mover);
                for (int i = 0; i < 3; i++) units.Tick(0.1f, grid);
            }

            unitModels.DrawGroundUnits(units.Units, camera, terrain, config, grid, 1f / 60f,
                                       renderer.SurfaceHeightAtGrid);

            // 고리 중심을 그리는 쪽과 같은 식으로 내려고 OverlayLines를 하나 묶는다.
            var lines = new Render.OverlayLines();
            lines.Bind(palette, config, grid, terrain, renderer.SurfaceHeightAtGrid);

            float cellSize = config.CellSizeMeters;
            float radiusM = Render.FireGridRenderer.TruckShadowRadiusCells * cellSize;
            float tiltRad = config.CameraTiltDegrees * Mathf.Deg2Rad;

            report.AppendLine();
            report.AppendLine($"── 4b. 밑그림자 고리 ↔ 소방차 어긋남 (화면 세로 {cells:F0}셀 = {cells * cellSize:F0}m · 실제 자리 · px는 1080p) ──");
            report.AppendLine("  고리·선택 원 중심 = UnitModels.GroundMarkerCell(차가 이번 프레임에 그려진 자리). 사거리 원만 unit.Position.");
            report.AppendLine($"  메시 원점 = Position + 차선 오프셋(RoadLanes, 도로 위 최대 {config.RoadLaneOffsetCells:F2}셀 = {config.RoadLaneOffsetCells * cellSize:F1}m 왼쪽). 경로선도 같은 오프셋.");

            // 차 치수는 그려진 메시에서 읽는다(행렬의 배율까지). 옛 상자든 애셋이든 같은 식이다.
            float halfLengthM = 0f, roofM = 0f;
            foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
            {
                if (record.unit is not Units.FireTruck || record.slot != 0 || record.mesh == null) continue;
                halfLengthM = record.mesh.bounds.extents.z * record.matrix.lossyScale.z;
                roofM = record.mesh.bounds.max.y * record.matrix.lossyScale.y;
                break;
            }

            report.AppendLine($"  고리 반지름 {radiusM:F1}m · 차 반길이 {halfLengthM:F2}m · 지붕 높이 {roofM:F1}m → 투영 밀림 {roofM / Mathf.Tan(tiltRad):F2}m(월드 +Z 쪽)");
            report.AppendLine();
            report.AppendLine("  유닛        도로?  차선오프셋(셀 → m)   원점−고리중심 px 새(dx,dy) 옛(dx,dy)   지붕−원점 px(dx,dy)  앞범퍼−고리중심 m / px   뒤범퍼 m   고리반지름 px(가로,세로)  판정");

            foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
            {
                if (record.unit is not Units.FireTruck truck || record.slot != 0) continue;

                Vector2 pos = truck.Position;
                Vector2 marker = unitModels.GroundMarkerCell(truck);
                Vector3 ringWorld = terrain.TransformPoint(
                    lines.WorldPointOnLayer(marker, Render.OverlayLines.LayerUnitShadow));
                Vector3 ringOldWorld = terrain.TransformPoint(
                    lines.WorldPointOnLayer(pos, Render.OverlayLines.LayerUnitShadow));
                Vector3 originWorld = record.matrix.GetPosition();

                // 차선 오프셋은 행렬에서 되읽는다 — 그리기가 실제로 민 양이다.
                Vector3 originLocal = terrain.InverseTransformPoint(originWorld);
                var drawnCell = new Vector2(originLocal.x / cellSize, originLocal.z / cellSize);
                Vector2 laneCells = drawnCell - pos;
                bool onRoad = grid.IsRoad(Mathf.FloorToInt(pos.x), Mathf.FloorToInt(pos.y));

                // 앞·뒤 범퍼와 지붕은 메시 경계를 행렬로 옮겨서 낸다 — 배율·회전이
                // 행렬에 들어 있으므로 치수를 여기 다시 적지 않는다.
                Bounds meshBounds = record.mesh.bounds;
                Vector3 frontWorld = record.matrix.MultiplyPoint(new Vector3(0f, 0f, meshBounds.max.z));
                Vector3 rearWorld = record.matrix.MultiplyPoint(new Vector3(0f, 0f, meshBounds.min.z));
                Vector3 roofWorld = record.matrix.MultiplyPoint(new Vector3(0f, meshBounds.max.y, 0f));

                Vector2 ringPx = ScreenPx(camera, ringWorld);
                Vector2 ringOldPx = ScreenPx(camera, ringOldWorld);
                Vector2 originPx = ScreenPx(camera, originWorld);
                Vector2 roofPx = ScreenPx(camera, roofWorld);
                Vector2 frontPx = ScreenPx(camera, frontWorld);

                // 고리 반지름의 화면 크기 — 가로(월드 +X)와 세로(월드 +Z) 방향.
                Vector2 radiusPxX = ScreenPx(camera, ringWorld + new Vector3(radiusM, 0f, 0f)) - ringPx;
                Vector2 radiusPxZ = ScreenPx(camera, ringWorld + new Vector3(0f, 0f, radiusM)) - ringPx;

                // 지면 거리(m)는 화면과 무관한 진실이다 — 고리의 뜻이 「지면 어디」이므로.
                Vector3 ringGround = new Vector3(ringWorld.x, 0f, ringWorld.z);
                float frontM = Vector3.Distance(new Vector3(frontWorld.x, 0f, frontWorld.z), ringGround);
                float rearM = Vector3.Distance(new Vector3(rearWorld.x, 0f, rearWorld.z), ringGround);
                bool frontOut = frontM > radiusM, rearOut = rearM > radiusM;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,-5} ({2,5:+0.00;-0.00},{3,5:+0.00;-0.00}) → {4,4:F1}m   ({5,5:+0.0;-0.0},{6,5:+0.0;-0.0}) ({7,6:+0.0;-0.0},{8,6:+0.0;-0.0})   ({9,5:+0.0;-0.0},{10,5:+0.0;-0.0})        {11,5:F2} / {12,5:F1}          {13,5:F2}    ({14,5:F1},{15,5:F1})        앞 {16} · 뒤 {17}",
                    truck.Name, onRoad ? "도로" : "밖", laneCells.x, laneCells.y, laneCells.magnitude * cellSize,
                    originPx.x - ringPx.x, originPx.y - ringPx.y,
                    originPx.x - ringOldPx.x, originPx.y - ringOldPx.y,
                    roofPx.x - originPx.x, roofPx.y - originPx.y,
                    frontM, (frontPx - ringPx).magnitude,
                    rearM,
                    radiusPxX.magnitude, radiusPxZ.magnitude,
                    frontOut ? "밖 ✘" : "안 ✔", rearOut ? "밖 ✘" : "안 ✔"));
            }

            report.AppendLine("    원점−고리중심 「새」 = 지금 그리는 식(GroundMarkerCell). 0이어야 한다. 「옛」 = unit.Position에 뒀을 때의 어긋남.");
            report.AppendLine("    지붕−원점 = 높이 때문에 지붕이 바닥보다 얼마나 밀려 보이나(화면 위 = +dy). 앞범퍼 m는 지면에서 잰 값이라 고리 7m와 그대로 댄다.");

            // ── 지연 ──
            if (mover != null && !mover.Lost)
            {
                Vector2 now = unitModels.GroundMarkerCell(mover);
                Vector3 nowWorld = terrain.TransformPoint(lines.WorldPointOnLayer(now, Render.OverlayLines.LayerUnitShadow));
                Vector3 fromWorld = terrain.TransformPoint(lines.WorldPointOnLayer(movedFrom, Render.OverlayLines.LayerUnitShadow));
                float movedPx = (ScreenPx(camera, nowWorld) - ScreenPx(camera, fromWorld)).magnitude;

                // 격자 좌표로 비교한다 — 화면 px로 비교하면 고리 층의 높이(GroundBias)가
                // 원근으로 섞여 화면 가장자리에서 몇 px가 남는다. 그건 지연이 아니다.
                float originGapCells = -1f;
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                {
                    if (!ReferenceEquals(record.unit, mover) || record.slot != 0) continue;
                    Vector3 local = terrain.InverseTransformPoint(record.matrix.GetPosition());
                    var drawnCell = new Vector2(local.x / config.CellSizeMeters, local.z / config.CellSizeMeters);
                    originGapCells = (drawnCell - now).magnitude;
                    break;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  지연  {0} 명령 후 틱 3번(0.3초)에 {1:F2}셀 = 화면 {2:F1}px 움직였다. 몸통을 그린 뒤 읽은 고리 중심과 몸통 원점의 거리 {3:F4}셀" +
                    " — 0이면 같은 프레임 값이다. 순서가 거꾸로였다면 고리가 {2:F1}px 뒤에 있었을 것이다",
                    mover.Name, (now - movedFrom).magnitude, movedPx, originGapCells));
            }
        }

        /// <summary>
        /// 소방서 마커 사각(7×7)에 대한 둘 — 나무가 안 서는가 · 흰 판이 불을 안 가리는가.
        ///
        /// 소방서는 도로 셀 하나(FireStation.Cell)이고 사각의 나머지 48셀은 원래 연료
        /// 그대로다. 전에는 그 위에 숲이 그대로 서 있었고, 흰 판이 연소·소진 색까지
        /// 덮어 「소방서 옆이 타는데 화면에서는 흰색」이었다. 둘 다 렌더에서만 고쳤다
        /// (TreeScatter.SetClearing · FillSquareUnburnt) — 시뮬은 그 셀을 여전히 태운다.
        ///
        /// 나무는 TreeScatter.BuildForTest로 그 사각만 만들어 센다. 「비워서 0」과
        /// 「원래 숲이 없어서 0」을 가르려고 연료별 셀 수와 라이브러리의 그루 수로 낸
        /// 「비우기 전 기대 그루 수」를 같이 찍는다.
        /// 불은 사각 안의 가연 셀 하나에 실제로 붙이고 Refresh 뒤 텍스처 픽셀을 읽는다.
        /// </summary>
        private static void AppendStationSquareCheck(StringBuilder report, Units.UnitManager units,
                                                     Render.FireGridRenderer renderer, FireGrid grid,
                                                     Render.FirePalette palette)
        {
            report.AppendLine();
            report.AppendLine("── 4c. 소방서 사각 — 나무 · 흰 판 ──");

            if (units.Station == null || renderer.Trees == null || !renderer.Trees.Ready)
            {
                report.AppendLine("  소방서나 나무 스캐터가 없어 못 쟀다.");
                return;
            }

            Vector2Int station = units.Station.Cell;
            int size = renderer.StationSquareCells;
            int half = size / 2;
            int minX = station.x - half, maxX = station.x + half;
            int minY = station.y - half, maxY = station.y + half;

            // 연료별 셀 수와, 비우기 전이라면 섰을 그루 수(라이브러리 treesPerCell × 셀 수).
            var library = AssetDatabase.LoadAssetAtPath<Render.TreeLibrary>(TreeLibraryPath);
            var perFuel = new Dictionary<string, int>();
            int expectedTrees = 0;
            Vector2Int flammable = new(-1, -1);

            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;
                Cell cell = grid.GetCell(x, y);
                string name = cell.fuel != null ? cell.fuel.DisplayName : "없음";
                perFuel[name] = perFuel.TryGetValue(name, out int n) ? n + 1 : 1;

                if (library != null && cell.fuel != null)
                    foreach (Render.TreeKind kind in library.Kinds)
                        if (kind?.fuel == cell.fuel) expectedTrees += Mathf.Max(0, kind.treesPerCell);

                if (flammable.x < 0 && cell.fuel != null && cell.fuel.Flammable && !grid.IsRoad(x, y) &&
                    !cell.isWater && cell.state == CellState.Unburnt)
                    flammable = new Vector2Int(x, y);
            }

            var fuels = new StringBuilder();
            foreach (KeyValuePair<string, int> pair in perFuel)
                fuels.Append(fuels.Length > 0 ? " · " : "").Append($"{pair.Key} {pair.Value}");

            int trees = renderer.Trees.BuildForTest(minX, minY, maxX, maxY, 1f / 60f);

            report.AppendLine($"  소방서 셀 ({station.x},{station.y}) · 사각 {size}×{size} = ({minX}..{maxX}, {minY}..{maxY}) · 연료: {fuels}");
            report.AppendLine($"  나무  비우기 전 기대 {expectedTrees}그루 → 실측 {trees}그루 {(trees == 0 ? "✔" : "✘")}" +
                              (expectedTrees == 0 ? "  (이 시드는 사각 안에 숲·관목이 없어 비우기가 안 걸린다 — 다른 시드로 볼 것)" : ""));

            // ── 흰 판이 불을 가리나 ──
            if (flammable.x < 0)
            {
                report.AppendLine("  불    사각 안에 붙일 가연 셀이 없다.");
                return;
            }

            Color32 before = default;
            renderer.Refresh();
            before = renderer.PixelAt(flammable.x, flammable.y);

            bool lit = grid.TryIgnite(flammable.x, flammable.y);
            renderer.Refresh();
            Color32 after = renderer.PixelAt(flammable.x, flammable.y);
            Color32 expected = palette.ColorFor(grid.GetCell(flammable.x, flammable.y));
            Color32 white = palette.FireStationColor;

            bool hidden = Same(after, white);
            bool shows = Same(after, expected);

            report.AppendLine($"  불    ({flammable.x},{flammable.y})에 착화 {(lit ? "성공" : "실패")} · 붙이기 전 픽셀 {Rgb(before)} (흰 판 {Rgb(white)}) → " +
                              $"붙인 뒤 {Rgb(after)} · 그 셀의 바닥색 {Rgb(expected)} → {(shows && !hidden ? "불이 보인다 ✔" : hidden ? "흰 판이 덮었다 ✘" : "둘 다 아니다 ✘")}");

            static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;
            static string Rgb(Color32 c) => $"({c.r},{c.g},{c.b})";
        }

        /// <summary>월드 점의 화면 px(1080p 세로 기준, 중앙 원점, 위가 +y). 잉크·크기 계산과 같은 틀이다.</summary>
        private static Vector2 ScreenPx(Camera camera, Vector3 world)
        {
            Matrix4x4 viewProjection = camera.projectionMatrix * camera.worldToCameraMatrix;
            Vector4 clip = viewProjection * new Vector4(world.x, world.y, world.z, 1f);
            if (Mathf.Abs(clip.w) < 0.0001f) return Vector2.zero;
            return new Vector2(clip.x / clip.w * 540f * ProbeAspect, clip.y / clip.w * 540f);
        }

        /// <summary>
        /// 소방차마다 <b>슬롯별로 실제로 보이는</b> 넓이(px²) 한 줄.
        ///
        /// 실제칠(<see cref="ScreenInkPixels"/>)은 가려진 삼각형까지 센다 — 섀시·타이어
        /// (Dark)가 탱크 밑에 있어도 잡혀서 Dark가 가장 큰 슬롯으로 나온다. 위에서
        /// 내려다보는 화면에서 그것은 거짓이다. 그래서 깊이를 견줘 <b>가장 앞의
        /// 슬롯만</b> 센다. 「캡 뒤 간격(Dark)이 14×4에서 몇 px² 보이나」는 이 줄로 답한다.
        /// </summary>
        private static void AppendTruckVisibleRows(StringBuilder report, Camera camera,
                                                   Render.UnitModels unitModels)
        {
            foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
            {
                if (record.unit is not Units.FireTruck || record.slot != 0) continue;
                if (record.mesh == null || record.mesh.subMeshCount < 2) continue;

                float[] visible = ScreenVisiblePerSlot(camera, record.mesh, record.matrix);
                string[] names = Render.UnitModels.FireTruckSlotNames;

                var line = new StringBuilder();
                float total = 0f;
                for (int slot = 0; slot < visible.Length; slot++)
                {
                    string name = slot < names.Length ? names[slot] : slot.ToString();
                    line.Append(string.Format(CultureInfo.InvariantCulture,
                        "{0}{1} {2:F1}", slot == 0 ? "" : " · ", name, visible[slot]));
                    total += visible[slot];
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} 보이는 px² — {1} · 합 {2:F1}   (깊이로 가린 것을 뺀 값)",
                    record.unit.Name, line, total));
            }
        }

        /// <summary>
        /// 슬롯별로 화면에서 실제로 보이는 넓이(px²). 격자 칸마다 가장 가까운 삼각형의
        /// 슬롯을 주인으로 삼는다. 격자는 메시 전체 상자에 깐다(잉크 계산과 같다).
        /// 깊이는 클립 z/w — camera.projectionMatrix는 GL식이라 가까울수록 작다.
        /// </summary>
        private static float[] ScreenVisiblePerSlot(Camera camera, Mesh mesh, Matrix4x4 matrix)
        {
            var result = new float[mesh.subMeshCount];

            Matrix4x4 viewProjection =
                camera.projectionMatrix * camera.worldToCameraMatrix * matrix;

            Vector3[] verts = mesh.vertices;
            var screen = new Vector2[verts.Length];
            var depth = new float[verts.Length];
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector4 clip = viewProjection * new Vector4(verts[i].x, verts[i].y, verts[i].z, 1f);
                if (Mathf.Abs(clip.w) < 0.0001f) return result;

                screen[i] = new Vector2(clip.x / clip.w * 540f * ProbeAspect,
                                        clip.y / clip.w * 540f);
                depth[i] = clip.z / clip.w;

                minX = Mathf.Min(minX, screen[i].x); maxX = Mathf.Max(maxX, screen[i].x);
                minY = Mathf.Min(minY, screen[i].y); maxY = Mathf.Max(maxY, screen[i].y);
            }

            if (maxX - minX < 0.0001f || maxY - minY < 0.0001f) return result;

            const int Steps = 160;
            float cellW = (maxX - minX) / Steps;
            float cellH = (maxY - minY) / Steps;

            var nearest = new float[Steps * Steps];
            var owner = new int[Steps * Steps];
            for (int i = 0; i < nearest.Length; i++) { nearest[i] = float.MaxValue; owner[i] = -1; }

            for (int slot = 0; slot < mesh.subMeshCount; slot++)
            {
                int[] tris = mesh.GetTriangles(slot);

                for (int t = 0; t < tris.Length; t += 3)
                {
                    int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                    Vector2 a = screen[ia], b = screen[ib], c = screen[ic];

                    float area = Cross(b - a, c - a);
                    if (Mathf.Abs(area) < 1e-6f) continue;   // 옆에서 본 면. 넓이 0

                    int x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - minX) / cellW), 0, Steps - 1);
                    int x1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - minX) / cellW), 0, Steps - 1);
                    int y0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - minY) / cellH), 0, Steps - 1);
                    int y1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.y, Mathf.Max(b.y, c.y)) - minY) / cellH), 0, Steps - 1);

                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        var point = new Vector2(minX + (x + 0.5f) * cellW,
                                                minY + (y + 0.5f) * cellH);
                        if (!InTriangle(point, a, b, c)) continue;

                        // 무게중심 좌표로 깊이를 보간한다.
                        float wa = Cross(b - point, c - point) / area;
                        float wb = Cross(c - point, a - point) / area;
                        float wc = 1f - wa - wb;
                        float z = wa * depth[ia] + wb * depth[ib] + wc * depth[ic];

                        int index = y * Steps + x;
                        if (z < nearest[index]) { nearest[index] = z; owner[index] = slot; }
                    }
                }
            }

            foreach (int slot in owner)
                if (slot >= 0) result[slot] += cellW * cellH;

            return result;
        }

        /// <summary>
        /// 크기 표 한 줄. 슬롯이 있는 메시는 슬롯마다 한 줄이고 실제칠(px²)도 그 슬롯
        /// 것이다. <b>가려진 것까지 센 값이라</b> 「몇 px² 보이나」는
        /// <see cref="AppendTruckVisibleRows"/>가 답한다. 채움률의 분모는 그 슬롯의 테두리 상자다.
        /// </summary>
        private static void AppendSizeRow(StringBuilder report, Camera camera,
                                          Render.UnitModels.DrawRecord record)
        {
            Vector2 size = ScreenSizePixels(camera, record.mesh, record.matrix, record.slot);
            float ink = ScreenInkPixels(camera, record.mesh, record.matrix, record.slot);
            float box = size.x * size.y;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0,-14} {1,-6} {2,-7} {3,8:F1} {4,9:F1} {5,12:F1} {6,7:F0}%",
                record.unit.Name, record.part, SlotLabel(record), size.x, size.y, ink,
                box > 0.01f ? ink / box * 100f : 0f));
        }

        /// <summary>
        /// 그린 메시가 화면에서 <b>실제로 칠한</b> 넓이(px²).
        ///
        /// 테두리 상자만 재면 "커 보이는데 안 보이는" 것을 못 잡는다. 날개가
        /// 좌우로 뻗은 고정익은 상자가 넓어도 속이 비어 있어 눈에 닿는 잉크가
        /// 훨씬 적다. 삼각형을 화면에 투영해 격자로 찍어 센다.
        ///
        /// 뒷면도 센다 — 칠해지는 넓이를 재는 것이지 어느 면이 보이는지를
        /// 가리는 것이 아니다. 닫힌 메시라 앞뒤가 같은 자리를 덮는다.
        /// </summary>
        /// <param name="subMesh">
        /// 슬롯 하나만 셀 때의 서브메시 번호. 음수면 전체. 격자는 슬롯과 무관하게
        /// 메시 전체의 상자에 깐다 — 슬롯마다 칸 크기가 다르면 px²를 서로 못 댄다.
        /// </param>
        private static float ScreenInkPixels(Camera camera, Mesh mesh, Matrix4x4 matrix,
                                             int subMesh = -1)
        {
            if (mesh == null) return 0f;

            Matrix4x4 viewProjection =
                camera.projectionMatrix * camera.worldToCameraMatrix * matrix;

            Vector3[] verts = mesh.vertices;
            int[] tris = subMesh >= 0 && subMesh < mesh.subMeshCount && mesh.subMeshCount > 1
                ? mesh.GetTriangles(subMesh) : mesh.triangles;

            var screen = new Vector2[verts.Length];
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector4 clip = viewProjection * new Vector4(verts[i].x, verts[i].y, verts[i].z, 1f);
                if (Mathf.Abs(clip.w) < 0.0001f) return 0f;

                // NDC를 1080p 세로 기준 픽셀로 바로 옮긴다.
                screen[i] = new Vector2(clip.x / clip.w * 540f * ProbeAspect,
                                        clip.y / clip.w * 540f);

                minX = Mathf.Min(minX, screen[i].x); maxX = Mathf.Max(maxX, screen[i].x);
                minY = Mathf.Min(minY, screen[i].y); maxY = Mathf.Max(maxY, screen[i].y);
            }

            if (maxX - minX < 0.0001f || maxY - minY < 0.0001f) return 0f;

            // 상자를 격자로 나눠 찍는다. 칸 하나가 px²에서 얼마인지 알고 있으므로
            // 채워진 칸 수에 칸 넓이를 곱하면 그대로 넓이가 된다.
            const int Steps = 160;
            float cellW = (maxX - minX) / Steps;
            float cellH = (maxY - minY) / Steps;

            var filled = new bool[Steps * Steps];

            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector2 a = screen[tris[t]], b = screen[tris[t + 1]], c = screen[tris[t + 2]];

                int x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - minX) / cellW), 0, Steps - 1);
                int x1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - minX) / cellW), 0, Steps - 1);
                int y0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - minY) / cellH), 0, Steps - 1);
                int y1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.y, Mathf.Max(b.y, c.y)) - minY) / cellH), 0, Steps - 1);

                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (filled[y * Steps + x]) continue;

                    var point = new Vector2(minX + (x + 0.5f) * cellW,
                                            minY + (y + 0.5f) * cellH);

                    if (InTriangle(point, a, b, c)) filled[y * Steps + x] = true;
                }
            }

            int count = 0;
            foreach (bool cell in filled) if (cell) count++;

            return count * cellW * cellH;
        }

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Cross(p - a, b - a);
            float d2 = Cross(p - b, c - b);
            float d3 = Cross(p - c, a - c);

            bool negative = d1 < 0f || d2 < 0f || d3 < 0f;
            bool positive = d1 > 0f || d2 > 0f || d3 > 0f;

            // 앞뒤 어느 쪽으로 감겼든 안쪽이면 참이다.
            return !(negative && positive);
        }

        private static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        /// <summary>
        /// SEAT가 화면에서 안 보이는 원인을 좁힌다.
        ///
        /// 후보를 하나씩 잘라 낸다 — 메시가 없나 / 그리기를 안 타나 / 다른 기종
        /// 갈래로 빠지나 / 너무 작나 / 고도가 틀렸나 / <b>다른 기체에 가리나</b>.
        /// 하나만 재고 단정하면 엉뚱한 데를 고치게 된다.
        /// </summary>
        private static void AppendSeatDiagnosis(StringBuilder report, SimConfig config,
                                                FireGrid grid, Render.FireGridRenderer renderer,
                                                Render.UnitModels unitModels, Camera camera,
                                                Transform terrain, int seatFleet)
        {
            report.AppendLine();
            report.AppendLine($"── SEAT 진단 (기종당 {seatFleet}기) ──");

            // (1) 기종별 메시가 따로 만들어졌나. 같은 메시를 두 기종이 쓰면
            //     하나가 다른 것으로 보인다.
            report.AppendLine();
            report.AppendLine("  (1) 기종별 메시가 서로 다른 것인가");
            report.AppendLine("      메시            삼각형  참조가 겹치는 기종");

            var byName = new Dictionary<string, Mesh>();
            foreach ((string name, Mesh mesh) in unitModels.DebugMeshes())
                if (mesh != null) byName[name] = mesh;

            foreach (string name in new[] { "경헬기 동체", "중형헬기 동체", "SEAT 동체", "LAT 동체" })
            {
                if (!byName.TryGetValue(name, out Mesh mesh)) { report.AppendLine($"      {name} — 없다!"); continue; }

                var shared = new List<string>();
                foreach (KeyValuePair<string, Mesh> other in byName)
                    if (other.Key != name && ReferenceEquals(other.Value, mesh)) shared.Add(other.Key);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-14} {1,6}  {2}",
                    name, mesh.triangles.Length / 3,
                    shared.Count == 0 ? "없음(정상)" : string.Join(",", shared)));
            }

            // (2) 실제 편성에 SEAT가 생기는가. 상점을 우회하는 훅이 아니라
            //     프로필이 정하는 대수를 그대로 쓴다.
            report.AppendLine();
            report.AppendLine("  (2) 기지 배치 — 기종별로 어디에 놓이나");
            report.AppendLine("      AddAircraft의 자리 계산이 기종을 안 보는지 여기서 드러난다.");
            report.AppendLine();

            var units = new Units.UnitManager(grid, config);
            units.SpawnAircraftForTest(Units.AircraftKind.LightHeli, seatFleet, units.Station.Center);
            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, seatFleet, units.Station.Center);
            units.SpawnAircraftForTest(Units.AircraftKind.Seat, seatFleet, units.Station.Center);
            units.SpawnAircraftForTest(Units.AircraftKind.Lat, seatFleet, units.Station.Center);

            report.AppendLine("      기종        배치 자리(셀)      소방서에서(셀)");
            foreach (Units.Aircraft craft in units.Aircraft)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-10} ({1,6:F1},{2,6:F1})  ({3,5:F1},{4,5:F1})",
                    craft.Name, craft.Position.x, craft.Position.y,
                    craft.Position.x - units.Station.Center.x,
                    craft.Position.y - units.Station.Center.y));
            }

            // (3) 그리기가 자리를 얼마나 벌려 주나. 겹침 회피(Separation)는
            //     그리기 전용이라 시뮬 좌표로는 안 보인다.
            report.AppendLine();
            report.AppendLine("  (3) 30초 뒤 그려진 자리와 화면 겹침 (일반 줌 48셀)");

            AimProbeCamera(camera, config, renderer, 48f);

            for (int frame = 0; frame < 1800; frame++)
                unitModels.DrawAircraft(units.Aircraft, camera, terrain, config, 1f / 60f,
                                        renderer.SurfaceHeightAtGrid);

            var boxes = new List<(string name, Vector2 centre, Vector2 size, float ink)>();

            foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
            {
                if (record.part != "동체") continue;

                Vector2 size = ScreenSizePixels(camera, record.mesh, record.matrix);
                float ink = ScreenInkPixels(camera, record.mesh, record.matrix);
                Vector3 at = record.matrix.GetPosition();

                boxes.Add((record.unit.Name, new Vector2(at.x, at.z), size, ink));
            }

            report.AppendLine("      기종        그린자리(월드XZ)     가로x세로(px)  실제칠(px²)");
            foreach ((string name, Vector2 centre, Vector2 size, float ink) in boxes)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-10} ({1,7:F1},{2,7:F1})  {3,6:F1}x{4,-6:F1} {5,10:F0}",
                    name, centre.x, centre.y, size.x, size.y, ink));
            }

            // 보이는 자리와 클릭되는 자리가 같은가. 그리기 보정(Separation)은
            // 클릭 판정이 안 보는 값이라, 0이 아니면 그만큼 어긋난다.
            report.AppendLine();
            report.AppendLine("      시뮬 자리 ↔ 그린 자리 어긋남 (0이어야 클릭이 눈과 맞는다)");

            foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
            {
                if (record.part != "동체") continue;

                Vector3 at = record.matrix.GetPosition();
                var drawnCell = new Vector2(at.x / config.CellSizeMeters,
                                            at.z / config.CellSizeMeters);
                float slip = Vector2.Distance(drawnCell, record.unit.Position);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-12} 시뮬({1,6:F2},{2,6:F2})  그림({3,6:F2},{4,6:F2})  어긋남 {5:F3}셀",
                    record.unit.Name, record.unit.Position.x, record.unit.Position.y,
                    drawnCell.x, drawnCell.y, slip));
            }

            // 클릭으로 하나씩 따로 골라지는가. 실제 플레이어 경로(SelectAt)다.
            report.AppendLine();
            report.AppendLine("      클릭으로 따로 고를 수 있나 (SelectAt · 반경 5셀)");

            const float PickRadius = 5f;   // FireSimRunner.unitPickRadiusCells

            foreach (Units.Aircraft craft in units.Aircraft)
            {
                units.SelectOnly(null);
                units.SelectAt(craft.Position, PickRadius);

                bool alone = units.Selected.Count == 1;
                bool right = alone && ReferenceEquals(units.Selected[0], craft);

                // 못 집으면 몇 번 순환해야 잡히는지까지 적는다.
                int cycles = 0;
                while (!right && cycles < 12)
                {
                    units.SelectAt(craft.Position, PickRadius);
                    cycles++;
                    right = units.Selected.Count == 1 &&
                            ReferenceEquals(units.Selected[0], craft);
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-12} 첫 클릭에 잡힘 {1,-6} 순환 {2}회 뒤 잡힘 {3}",
                    craft.Name, cycles == 0 && right, cycles, right));
            }

            report.AppendLine();
            report.AppendLine("      기체 사이 거리(m) — 서로 얼마나 떨어져 그려졌나");
            report.AppendLine("      겹침 = 두 기체의 화면 상자가 겹치는 넓이 ÷ 작은 쪽 상자");

            for (int a = 0; a < boxes.Count; a++)
            for (int b = a + 1; b < boxes.Count; b++)
            {
                float gap = Vector2.Distance(boxes[a].centre, boxes[b].centre);

                // 화면 상자 겹침. 자리는 월드지만 크기는 화면이라, 월드 거리를
                // 화면 축척(일반 줌 1.125px/m)으로 옮겨 같은 자로 잰다.
                float scale = 1080f / (48f * config.CellSizeMeters);
                float dx = Mathf.Abs(boxes[a].centre.x - boxes[b].centre.x) * scale;
                float dz = Mathf.Abs(boxes[a].centre.y - boxes[b].centre.y) * scale;

                float overlapX = Mathf.Max(0f, (boxes[a].size.x + boxes[b].size.x) * 0.5f - dx);
                float overlapY = Mathf.Max(0f, (boxes[a].size.y + boxes[b].size.y) * 0.5f - dz);

                float smaller = Mathf.Min(boxes[a].size.x * boxes[a].size.y,
                                          boxes[b].size.x * boxes[b].size.y);
                float ratio = smaller > 0.01f ? overlapX * overlapY / smaller * 100f : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-10} ↔ {1,-10} {2,7:F1}m  겹침 {3,5:F0}%",
                    boxes[a].name, boxes[b].name, gap, Mathf.Min(100f, ratio)));
            }
        }

        /// <summary>
        /// 상점에서 대원을 사고 판을 시작했을 때 대원이 지도에 나오는가.
        ///
        /// 앞선 진단은 <c>new UnitManager(grid, config)</c>로 만들어 프로필을
        /// 통째로 건너뛰었다. CLAUDE.md의 우회 표에 그대로 적혀 있는 함정이다 —
        /// 상점 구매 → 프로필 대수 → 유닛 생성이 안 밟힌 것이다. 여기서는
        /// <b>ShopCatalog.asset을 읽고 TryBuy로 실제 구매</b>한 뒤 그 프로필로
        /// UnitManager를 만든다.
        /// </summary>
        private static void AppendShopCrewDiagnosis(StringBuilder report, SimConfig config,
                                                    FireGrid grid,
                                                    Render.FireGridRenderer renderer,
                                                    Render.UnitModels unitModels, Camera camera,
                                                    Transform terrain)
        {
            report.AppendLine();
            report.AppendLine("── 상점에서 산 대원이 지도에 나오는가 ──");

            // CreateInstance<ShopCatalog>()를 쓰면 코드 기본 목록을 보게 되어
            // 애셋이 안 밟힌다. 반드시 애셋을 읽는다.
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");

            if (catalog == null)
            {
                report.AppendLine("  ShopCatalog.asset이 없다 — 여기서 멈춘다.");
                return;
            }

            report.AppendLine();
            report.AppendLine("  구매 전후 편성");
            report.AppendLine("    단계          CrewSquadCount  실제 생성된 분대  그려진 분대  헬멧");

            for (int bought = 0; bought <= 2; bought++)
            {
                var profile = new Game.PlayerProfile(catalog);
                profile.Earn(1000000f);

                var log = new StringBuilder();
                for (int i = 0; i < bought; i++)
                {
                    profile.TryBuy(Game.UpgradeKind.ExtraCrew, out string message);
                    log.Append(i == 0 ? message : " / " + message);
                }

                var shopGrid = NewGrid(config);
                var units = new Units.UnitManager(shopGrid, config, profile);

                AimProbeCamera(camera, config, renderer, 48f);

                unitModels.DrawGroundUnits(units.Units, camera, terrain, config, shopGrid,
                                           1f / 60f, renderer.SurfaceHeightAtGrid);

                int drawn = 0, helmets = 0;
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                {
                    if (record.unit is not Units.CrewSquad) continue;
                    if (record.part == "몸통") drawn++;
                    else if (record.part == "헬멧") helmets++;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {0,-13} {1,14} {2,17} {3,12} {4,5}",
                    bought == 0 ? "구매 없음" : $"ExtraCrew x{bought}",
                    profile.CrewSquadCount, units.Crews.Count, drawn, helmets));

                if (bought > 0 && log.Length > 0)
                    report.AppendLine($"      구매 결과: {log}");

                // 분대 하나하나를 그대로 찍는다. 합계만 보면 어느 분대가
                // 빠졌는지 알 수 없다.
                report.AppendLine("      분대            IsAboard  자리(셀)        지도안  Carrier      차까지  일반줌(px)");

                foreach (Units.CrewSquad crew in units.Crews)
                {
                    bool inside = crew.Position.x >= 0f && crew.Position.x < shopGrid.Width &&
                                  crew.Position.y >= 0f && crew.Position.y < shopGrid.Height;

                    float toCarrier = crew.Carrier != null
                        ? Vector2.Distance(crew.Position, crew.Carrier.Position) : -1f;

                    // 화면 크기는 그리기가 실제로 쓴 행렬에서 낸다.
                    Vector2 size = Vector2.zero;
                    foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                        if (ReferenceEquals(record.unit, crew) && record.part == "몸통")
                            size = ScreenSizePixels(camera, record.mesh, record.matrix);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "      {0,-14} {1,-8} ({2,5:F1},{3,5:F1})  {4,-6} {5,-12} {6,6:F2} {7,6:F1}x{8:F1}",
                        crew.Name, crew.IsAboard, crew.Position.x, crew.Position.y,
                        inside ? "예" : "아니오",
                        crew.Carrier != null ? crew.Carrier.Name : "없음", toCarrier,
                        size.x, size.y));
                }

                // 헬멧이 어느 차에 떴는지. 떠 있으면 그 분대는 탑승 상태다.
                foreach (Render.UnitModels.DrawRecord record in unitModels.LastGroundDraws)
                {
                    if (record.part != "헬멧") continue;
                    if (record.unit is not Units.CrewSquad helmetCrew) continue;

                    report.AppendLine($"      헬멧 — {helmetCrew.Name} → " +
                                      $"{(helmetCrew.Carrier != null ? helmetCrew.Carrier.Name : "?")}");
                }

                report.AppendLine();
            }

            report.AppendLine("  대원이 만들어지는 자리는 코드 전체에 하나뿐이다");
            report.AppendLine("    UnitManager.Spawn — new CrewSquad(...)");
            report.AppendLine("    (grep \"new CrewSquad\" 결과 1건. 구매해도 이 반복문의 횟수만 늘어난다)");
            report.AppendLine("    생성자가 IsAboard = false로 못 박는다. 탑승 여부를 넘기는 인자는 없다.");
        }

        /// <summary>
        /// 고정익 동체를 <b>부위별로</b> 뜯어 잰다. "동체가 안 보인다"를
        /// 확인하려면 합쳐진 메시 하나로는 안 된다.
        ///
        /// 부위를 가르는 방법: 이 메시는 <c>AddBox</c>만으로 쌓여 있고 상자
        /// 하나가 정점 24개(면 6 × 4)를 차지한다. 그래서 정점을 24개씩 끊으면
        /// 그것이 그대로 상자 하나다. 만드는 쪽 코드를 안 건드리고도 부위가
        /// 갈린다 — 진단을 위해 생산 코드를 고치면 그때부터 다른 것을 재게 된다.
        /// </summary>
        private static void AppendFixedWingParts(StringBuilder report, SimConfig config,
                                                 Render.UnitModels unitModels, Camera camera)
        {
            report.AppendLine();
            report.AppendLine("── 고정익 부위별 실측 (동체가 날개에 묻혔는가) ──");
            report.AppendLine("  상자 하나 = 정점 24개. 만든 순서대로 이름을 붙인다.");

            var byName = new Dictionary<string, Mesh>();
            foreach ((string name, Mesh mesh) in unitModels.DebugMeshes())
                if (mesh != null) byName[name] = mesh;

            string[] partNames = { "동체", "기수", "주익", "꼬리날개",
                                   "나셀1", "나셀2", "나셀3", "나셀4" };

            foreach (string bodyName in new[] { "SEAT 동체", "LAT 동체" })
            {
                if (!byName.TryGetValue(bodyName, out Mesh mesh)) continue;

                report.AppendLine();
                report.AppendLine($"  {bodyName} — 표시 배율 1.5 적용 전 로컬 치수(m)");
                report.AppendLine("    부위        폭X     높이Y    길이Z    Y최저   Y최고");

                Vector3[] verts = mesh.vertices;
                int boxes = verts.Length / 24;

                var partBounds = new List<(string name, Bounds bounds)>();

                for (int box = 0; box < boxes; box++)
                {
                    var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    var max = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                    for (int v = box * 24; v < (box + 1) * 24; v++)
                    {
                        min = Vector3.Min(min, verts[v]);
                        max = Vector3.Max(max, verts[v]);
                    }

                    var bounds = new Bounds();
                    bounds.SetMinMax(min, max);

                    string label = box < partNames.Length ? partNames[box] : $"상자{box}";
                    partBounds.Add((label, bounds));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,-10} {1,6:F2} {2,8:F2} {3,8:F2} {4,8:F2} {5,7:F2}",
                        label, bounds.size.x, bounds.size.y, bounds.size.z,
                        bounds.min.y, bounds.max.y));
                }

                // 동체가 주익 두께 안에 갇혔는지. Y가 겹치기만 해도 위에서는
                // 주익이 동체를 덮어 버린다 — 기울기 75도는 거의 탑다운이다.
                Bounds fuselage = partBounds[0].bounds;
                Bounds wing = partBounds[2].bounds;

                bool buried = fuselage.min.y >= wing.min.y && fuselage.max.y <= wing.max.y;
                float above = fuselage.max.y - wing.max.y;
                float below = wing.min.y - fuselage.min.y;

                report.AppendLine();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    동체가 주익 두께 안에 갇혔나: {0}", buried ? "그렇다" : "아니다"));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      동체가 주익 위로 {0:F2}m · 아래로 {1:F2}m 튀어나온다 " +
                    "(표시 배율 1.5면 {2:F2}m · {3:F2}m)",
                    above, below, above * 1.5f, below * 1.5f));

                // 위에서 봤을 때 동체가 주익에 가려지는 구간. 겹치는 z 범위다.
                float overlapZ = Mathf.Min(fuselage.max.z, wing.max.z)
                                 - Mathf.Max(fuselage.min.z, wing.min.z);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      위에서 볼 때 동체 길이 {0:F2}m 중 {1:F2}m가 주익과 겹친다 " +
                    "({2:F0}%)",
                    fuselage.size.z, Mathf.Max(0f, overlapZ),
                    fuselage.size.z > 0.01f ? Mathf.Max(0f, overlapZ) / fuselage.size.z * 100f : 0f));

                // 화면에서 각 부위가 몇 px인지. 일반 줌·최대 확대 둘 다.
                report.AppendLine();
                report.AppendLine("    부위        일반줌 가로x세로(px)   최대확대 가로x세로(px)");

                foreach ((string label, Bounds bounds) in partBounds)
                {
                    Vector2 normal = BoxScreenSize(camera, bounds, config, 48f);
                    Vector2 close = BoxScreenSize(camera, bounds, config, config.ZoomMinCellsVisible);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,-10} {1,8:F1}x{2,-8:F1} {3,10:F1}x{4:F1}",
                        label, normal.x, normal.y, close.x, close.y));
                }
            }
        }

        /// <summary>
        /// 로컬 상자 하나가 화면에서 몇 px인지. 표시 배율 1.5와 지도 한가운데
        /// 자리를 가정한다 — 부위끼리 견주는 것이 목적이라 자리를 맞춰야 한다.
        /// </summary>
        private static Vector2 BoxScreenSize(Camera camera, Bounds bounds, SimConfig config,
                                             float visibleCells)
        {
            var mesh = new Mesh();
            var verts = new List<Vector3>();
            var tris = new List<int>();

            // 상자 여덟 꼭짓점을 삼각형 하나로만 묶어도 경계는 같다.
            // ScreenSizePixels는 mesh.bounds만 보므로 정점만 있으면 된다.
            for (int corner = 0; corner < 8; corner++)
            {
                verts.Add(new Vector3(
                    (corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                    (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                    (corner & 4) == 0 ? bounds.min.z : bounds.max.z));
            }

            tris.Add(0); tris.Add(1); tris.Add(2);
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            float cellSize = config.CellSizeMeters;
            float height = config.CameraHeightForVisibleCells(visibleCells);
            float tilt = config.CameraTiltDegrees;

            camera.orthographic = false;
            camera.fieldOfView = config.CameraFieldOfView;
            camera.aspect = ProbeAspect;
            camera.nearClipPlane = 0.3f;
            camera.farClipPlane = height * 60f + 100000f;
            camera.transform.SetPositionAndRotation(
                new Vector3(100f * cellSize, height,
                            100f * cellSize - height / Mathf.Tan(tilt * Mathf.Deg2Rad)),
                Quaternion.Euler(tilt, 0f, 0f));

            var matrix = Matrix4x4.TRS(
                new Vector3(100f * cellSize, 45f, 100f * cellSize),
                Quaternion.identity, Vector3.one * 1.5f);

            Vector2 size = ScreenSizePixels(camera, mesh, matrix);
            Object.DestroyImmediate(mesh);
            return size;
        }

        /// <summary>
        /// 항공기 몸통 색이 어디서 오는지. 보라로 보이는 것이 팔레트인지
        /// 선택 발광인지 가른다.
        /// </summary>
        private static void AppendAircraftColour(StringBuilder report,
                                                 Render.FirePalette palette,
                                                 Render.UnitModels unitModels)
        {
            report.AppendLine();
            report.AppendLine("── 항공기 색이 어디서 오나 ──");

            Color32 baseColour = palette.AircraftColor;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  팔레트 AircraftColor = RGB({0}, {1}, {2}) = ({3:F2}, {4:F2}, {5:F2})",
                baseColour.r, baseColour.g, baseColour.b,
                baseColour.r / 255f, baseColour.g / 255f, baseColour.b / 255f));

            report.AppendLine("  네 기종이 이 색 하나를 같이 쓴다 — SEAT·LAT·경헬기·중형헬기");

            // 실제로 넘어간 재질에서 되읽는다. 팔레트 값을 다시 계산하지 않는다.
            foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
            {
                if (record.part != "동체" || record.material == null) continue;

                Color used = record.material.GetColor("_BaseColor");
                bool emissive = record.material.IsKeywordEnabled("_EMISSION");
                Color emission = emissive ? record.material.GetColor("_EmissionColor") : Color.black;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-12} 재질 {1,-22} 바탕({2:F2},{3:F2},{4:F2}) " +
                    "발광 {5} ({6:F2},{7:F2},{8:F2})",
                    record.unit.Name, record.material.name,
                    used.r, used.g, used.b, emissive,
                    emission.r, emission.g, emission.b));
            }

            report.AppendLine("  선택 발광은 흰색이 아니라 <b>자기 색 × 1.6</b>이다.");
            report.AppendLine("  그래서 선택해도 색이 바뀌지 않고 같은 보라가 밝아지기만 한다 —");
            report.AppendLine("  보라 자체는 선택과 무관하게 팔레트에서 온다.");
        }

        /// <summary>
        /// 소방차 Body 색의 흑백 휘도와, 그 차가 서 있을 수 있는 바탕 색들과의 명도차.
        /// 색을 갈아 끼울 때(산호 ↔ 빨강) 「안 보인다」를 숫자로 대 보는 자리다.
        ///
        /// 휘도 Y = 0.2126R + 0.7152G + 0.0722B (sRGB → 선형 뒤). 팔레트 툴팁의
        /// Y 값(산호 0.424 · 빨강 0.154 · 초지 0.20)이 이 식이다.
        ///
        /// 바탕은 <b>격자에 실제로 있는</b> 미착화 연료 색(도로·하천 포함)과,
        /// 불 상태 색은 셀을 손으로 만들어 <see cref="Render.FirePalette.ColorFor"/>에
        /// 넣어 얻는다 — 팔레트 값을 다시 계산하지 않는다. 위험 구역·소방서 채움은
        /// 셀 색이 아니라 그 위에 얹히는 색이라 접근자에서 직접 읽는다.
        /// </summary>
        private static void AppendTruckBodyLuminance(StringBuilder report,
                                                     Render.FirePalette palette,
                                                     FireGrid grid)
        {
            report.AppendLine();
            report.AppendLine("── 소방차 Body 휘도 대 바탕 ──");

            Color body = palette.FireTruckColor;
            float bodyY = Luminance(body);

            var backgrounds = new List<(string name, Color colour)>();

            // 격자에 있는 미착화 연료. 어느 연료가 지도에 나오는지는 격자에 묻는다.
            var seenFuels = new HashSet<(FuelType fuel, bool water)>();
            FuelType flammable = null;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    if (cell.state != CellState.Unburnt) continue;
                    if (!seenFuels.Add((cell.fuel, cell.isWater))) continue;

                    string name = cell.fuel != null ? cell.fuel.name : "연료 없음";
                    if (cell.isWater) name += "(하천)";
                    backgrounds.Add(($"미착화 {name}", palette.ColorFor(cell)));

                    if (flammable == null && cell.fuel != null && cell.fuel.Flammable)
                        flammable = cell.fuel;
                }

            // 불 상태. 연소중은 진행도에 따라 소진 색으로 섞이므로 앞머리와
            // 다 탄 직전 둘을 본다.
            if (flammable != null)
            {
                Cell Make(CellState state, float burnTimer = 0f)
                {
                    var cell = new Cell { fuel = flammable, fuelAmount = 1f, state = state,
                                          burnTimer = burnTimer };
                    return cell;
                }

                backgrounds.Add(("착화", palette.ColorFor(Make(CellState.Igniting))));
                backgrounds.Add(("연소중 앞머리", palette.ColorFor(Make(CellState.Burning, flammable.BurnSeconds))));
                backgrounds.Add(("연소중 끝", palette.ColorFor(Make(CellState.Burning, 0f))));
                backgrounds.Add(("소진", palette.ColorFor(Make(CellState.Burnt))));
                backgrounds.Add(("진화됨", palette.ColorFor(Make(CellState.Suppressed))));
                backgrounds.Add(("잔불", palette.ColorFor(Make(CellState.Smouldering))));

                Cell cut = Make(CellState.Unburnt);
                cut.fuelAmount = 0f;
                backgrounds.Add(("방화선", palette.ColorFor(cut)));

                Cell coated = Make(CellState.Unburnt);
                coated.retardant = 1f;
                backgrounds.Add(($"지연제({flammable.name} 위)", palette.ColorFor(coated)));
            }

            backgrounds.Add(("위험 구역", palette.DangerZoneColor));
            backgrounds.Add(("소방서 채움", palette.FireStationColor));

            string nearest = "—";
            float minDelta = float.MaxValue;
            foreach ((string name, Color colour) in backgrounds)
            {
                float delta = Mathf.Abs(Luminance(colour) - bodyY);
                if (delta < minDelta) { minDelta = delta; nearest = name; }
            }

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  Body 휘도 Y {0:F3}  ← FireTruckColor ({1:F2}, {2:F3}, {3:F3})",
                bodyY, body.r, body.g, body.b));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  배경 최소 명도차 |ΔY| {0:F3}  ← {1}", minDelta, nearest));
            report.AppendLine();
            report.AppendLine("  바탕                          RGB                  Y       ΔY");
            foreach ((string name, Color colour) in backgrounds)
            {
                float y = Luminance(colour);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-28} ({1:F2}, {2:F2}, {3:F2})   {4:F3}  {5:+0.000;-0.000}",
                    name, colour.r, colour.g, colour.b, y, y - bodyY));
            }
            report.AppendLine("  ΔY는 바탕 − Body. 0에 가까울수록 흑백에서 안 갈린다. 색상(빨강 대 초록)은 안 본다 —");
            report.AppendLine("  흑백 휘도가 겹쳐도 색상으로 갈릴 수 있고, 그건 육안 몫이다.");
        }

        /// <summary>sRGB 팔레트 값의 흑백 휘도(Rec.709). 툴팁의 Y 값과 같은 식.</summary>
        private static float Luminance(Color c)
        {
            return 0.2126f * Mathf.GammaToLinearSpace(c.r)
                 + 0.7152f * Mathf.GammaToLinearSpace(c.g)
                 + 0.0722f * Mathf.GammaToLinearSpace(c.b);
        }

        /// <summary>
        /// 「A*가 예상한 시간 = 실제 이동 시간」 항등식. FollowRoute의 통과 조건이다.
        ///
        /// RoadPathfinder는 진입 셀의 배율로 비용을 매기고(거리 ÷ VehicleSpeedMultiplierAt),
        /// FollowRoute는 같은 규칙으로 걸음을 이어 쓴다. 둘이 같으면 소방차가 경로를 다 달리는
        /// 시간은 비용 ÷ 속도와 <b>한 틱 안</b>에서 같아야 한다(실제는 틱 단위로 올림된다 —
        /// 차이는 0 이상 한 틱 미만). 계획과 이동 중 한쪽만 바뀌면 여기서 ✘가 난다.
        ///
        /// 소방서 셀 → 자연 발화 후보 셀, 12시드 × 40 = 480표본. 실제 FireTruck을 OrderMove
        /// (standoff 0)로 보내 UnitManager.Tick을 도착까지 돌린다. 고치기 전 값(틱당
        /// 웨이포인트 하나)은 직행 중앙 4.56게임분 · |실제−A*| 평균 2.11이었다.
        ///
        /// 허용 폭이 한 틱이라 잡는 것과 못 잡는 것이 있다 — 「한쪽 규칙이 바뀌었다」(예: 이동이
        /// 도로 배율을 안 씀 → 480표본 중 476건 ✘, 일부러 깨뜨려 확인 2026-09-15)는 잡고,
        /// 「경계 셀에서 현재 셀 배율을 읽느냐 진입 셀 배율을 읽느냐」(차이 최대 0.06시뮬초)는
        /// 못 가른다. 그 둘은 크기가 아니라 규칙으로 갈라 둔 것이다(FollowRoute 주석).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Route Timing")]
        public static void RunRouteTimingProbe()
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (source == null) { Debug.LogError("[경로시간] SimConfig를 못 찾았다."); return; }
            QuietLogs();

            const int TargetsPerSeed = 40;
            static float MeanOf(List<float> v) { float sum = 0f; foreach (float x in v) sum += x; return v.Count > 0 ? sum / v.Count : 0f; }
            static float MaxOf(List<float> v) { float m = 0f; foreach (float x in v) m = Mathf.Max(m, x); return m; }
            var actual = new List<float>();
            var model = new List<float>();
            float worst = 0f;
            int violations = 0, timeouts = 0;

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return;

                var grid = NewGrid(config);
                var station = new Game.FireStation(grid);
                var pathfinder = new Units.RoadPathfinder(grid);
                Vector2Int s = station.Cell;
                float tick = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;

                var rng = new System.Random(seed * 7919 + 13);
                var targets = new List<Vector2Int>();
                for (int attempt = 0; attempt < TargetsPerSeed * 4 && targets.Count < TargetsPerSeed; attempt++)
                {
                    if (!grid.TryPickNaturalIgnition(rng, out Vector2Int t)) break;
                    if (t != s) targets.Add(t);
                }

                foreach (Vector2Int t in targets)
                {
                    var units = new Units.UnitManager(grid, config);
                    Units.FireTruck truck = units.Trucks[1];   // 오프셋 (0,0) — 소방서 셀 중심에 선 차
                    truck.TeleportForTest(new Vector2(s.x + 0.5f, s.y + 0.5f));

                    List<Vector2Int> route = pathfinder.FindPath(grid, config, truck.CurrentCell, t);

                    // A* 비용 — RoadPathfinder와 같은 식(거리 ÷ 진입 셀 배율). 비용 ÷ 속도 = 예상 시뮬초.
                    float cost = 0f;
                    Vector2Int prev = truck.CurrentCell;
                    foreach (Vector2Int c in route)
                    {
                        int dx = Mathf.Abs(c.x - prev.x), dy = Mathf.Abs(c.y - prev.y);
                        float dist = (dx != 0 && dy != 0) ? 1.41421f : Mathf.Max(dx, dy);
                        cost += dist / Mathf.Max(0.01f, grid.VehicleSpeedMultiplierAt(c.x, c.y));
                        prev = c;
                    }
                    float predicted = cost / config.TruckSpeedCellsPerSecond;

                    truck.OrderMove(t, route, 0f);
                    var goal = new Vector2(t.x + 0.5f, t.y + 0.5f);
                    int ticks = 0;
                    bool ok = true;
                    while (Vector2.Distance(truck.Position, goal) > 0.001f)
                    {
                        units.Tick(tick, grid);
                        if (++ticks > 20000) { ok = false; break; }
                    }
                    if (!ok) { timeouts++; continue; }

                    float seconds = ticks * tick;
                    float diff = seconds - predicted;       // 올림이라 0 이상, 한 틱 미만이어야 한다
                    actual.Add(seconds * toGameMin);
                    model.Add(predicted * toGameMin);
                    worst = Mathf.Max(worst, Mathf.Abs(diff));
                    if (diff < -0.5f * tick || diff >= tick + 0.001f) violations++;
                }
            }

            bool pass = violations == 0 && timeouts == 0 && actual.Count > 0;
            var report = new StringBuilder();
            report.AppendLine("[경로시간] A* 예상 = 실제 이동 — FollowRoute 통과 조건");
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  표본 {0} · 직행 중앙 실제 {1:F2} / A* 예상 {2:F2} 게임분 · 평균 {3:F2} / {4:F2} · 최대 {5:F2} / {6:F2}",
                actual.Count, Median(actual), Median(model), MeanOf(actual), MeanOf(model), MaxOf(actual), MaxOf(model)));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  |실제 − 예상| 최대 {0:F3}시뮬초 (한 틱 {1:F1}초) · 한 틱 밖 {2}건 · 틱 상한 초과 {3}건",
                worst, source.TickInterval, violations, timeouts));
            report.AppendLine(pass ? "  ✔ 계획(A*)과 이동이 같은 규칙이다"
                                   : "  ✘ 계획과 이동이 어긋났다 — RoadPathfinder의 비용식과 FollowRoute의 배율 읽기를 대 볼 것");

            if (pass) Debug.Log(report.ToString());
            else
            {
                Debug.LogError(report.ToString());
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }

        /// <summary>한 판의 standoff 진단 표본. 워커 스레드에서 채우므로 Unity API를 안 쓴다.</summary>
        private sealed class StandoffStats
        {
            public string label;
            public int seed;
            public string evac;
            /// <summary>이 판이 실제로 돈 설정 — 표 머리의 비화 글자를 여기서 받는다.</summary>
            public SimConfig config;
            public float firstSprayMin = -1f, containMin = -1f;
            public int sprayTicks, sprayDangerTicks, sprayHoldTicks;
            public double sprayDistanceSum;
            /// <summary>살수 틱 중 목표가 극한(HoldingLine — 진화 진행도 0)인 틱 / 끌 수 있는 목표인 틱.</summary>
            public int sprayHoldLineTicks, spraySuppressibleTicks;
            /// <summary>살수 틱의 목표 거리 띠 — ≤7.2(극한 절벽 안) / 7.2~9 / 9~10 / >10.</summary>
            public int bandCliff, bandMid, bandEdge, bandOut;
            /// <summary>도착(Moving → Suppressing) 순간 극한 셀의 위험 반경 안이었던 횟수 / 도착 횟수.</summary>
            public int arrivalsInsideExtreme, arrivals;
            public readonly List<float> arrivalDistances = new();
            public int evacuations;
            public float maxDanger;
            public readonly List<string> events = new();
            public ScoreParts parts;
            public int trucksLost, refillTrips;
            public float waterUsed;

            /// <summary>
            /// 쓴 물을 그 틱의 일로 가른다 — 극한 목표(HoldingLine · 화선 유지) / 끌 수 있는 목표 /
            /// 확산 억제·예방(IndirectMode) / 그 밖(이동·이탈·대기 중 위험 구역의 방어 살수).
            /// 틱마다 TotalWaterUsed의 증분을 읽는다. 그밖 ≈ Σ DefensiveWaterLitres가 검산이다.
            /// </summary>
            public double waterHold, waterSuppressible, waterIndirect, waterOther, waterDefensive;
            /// <summary>60게임분 국면별 살수 틱 / 그중 극한 목표 틱 — 「39~90% 폭이 시드인가 국면인가」.</summary>
            public const int PhaseCount = 8;
            public readonly int[] phaseSprayTicks = new int[PhaseCount], phaseHoldTicks = new int[PhaseCount];
            /// <summary>격자의 감쇠 계기 — 전달된 열 · 극한 열원에서 막은 열 · 그 밖 열원에서 막은 열.</summary>
            public double heatDelivered, heatBlockedExtreme, heatBlockedOther;

            private readonly Dictionary<Units.FireTruck, float> lastWaterUsed = new();
            private readonly Dictionary<Units.FireTruck, Units.TruckActivity> lastActivity = new();
            private readonly Dictionary<Units.CrewSquad, int> lastMembers = new();
            private readonly Dictionary<Units.FireTruck, bool> lastLost = new();
            private int lastRetreats;
            private bool hadFront;

            public void Sample(FireGrid grid, Units.UnitManager units, float minutes)
            {
                if (grid.ActiveFrontCells > 0) hadFront = true;
                else if (hadFront && containMin < 0f) containMin = minutes;

                foreach (Units.FireTruck truck in units.Trucks)
                {
                    lastActivity.TryGetValue(truck, out Units.TruckActivity was);
                    lastLost.TryGetValue(truck, out bool wasLost);

                    if (truck.Lost && !wasLost)
                        events.Add(string.Format(CultureInfo.InvariantCulture,
                            "{0,6:F1}분  차량 소실 {1} · 자리 ({2:F0},{3:F0}) · 위협 {4:F0} kW/m · 위험구역 {5} · 물 {6:F0}L · 활동 {7}",
                            minutes, truck.Name, truck.Position.x, truck.Position.y, truck.ThreatIntensity,
                            truck.InDangerZone ? "안" : "밖", truck.Water, was));
                    lastLost[truck] = truck.Lost;
                    if (truck.Lost) continue;

                    maxDanger = Mathf.Max(maxDanger, truck.Danger);

                    lastWaterUsed.TryGetValue(truck, out float wasWater);
                    float usedNow = truck.TotalWaterUsed - wasWater;
                    lastWaterUsed[truck] = truck.TotalWaterUsed;
                    bool directSpray = truck.Activity == Units.TruckActivity.Suppressing && !truck.IndirectMode;
                    if (directSpray) { if (truck.HoldingLine) waterHold += usedNow; else waterSuppressible += usedNow; }
                    else if (truck.IndirectMode) waterIndirect += usedNow;
                    else waterOther += usedNow;

                    if (directSpray)
                    {
                        if (firstSprayMin < 0f) firstSprayMin = minutes;
                        float d = Vector2.Distance(truck.Position,
                            new Vector2(truck.OrderTarget.x + 0.5f, truck.OrderTarget.y + 0.5f));
                        sprayTicks++;
                        sprayDistanceSum += d;
                        if (truck.InDangerZone) sprayDangerTicks++;
                        if (truck.InDangerZone || truck.HoldingLine) sprayHoldTicks++;
                        if (truck.HoldingLine) sprayHoldLineTicks++; else spraySuppressibleTicks++;
                        int phase = Mathf.Clamp((int)(minutes / 60f), 0, PhaseCount - 1);
                        phaseSprayTicks[phase]++;
                        if (truck.HoldingLine) phaseHoldTicks[phase]++;
                        if (d <= 7.2f) bandCliff++; else if (d <= 9f) bandMid++; else if (d <= 10f) bandEdge++; else bandOut++;
                        if (was == Units.TruckActivity.Moving)
                        {
                            arrivalDistances.Add(d);
                            arrivals++;
                            grid.SampleThreat(truck.Position, out float threatI, out float threatE);
                            if (threatE > 0f && threatI >= 7000f) arrivalsInsideExtreme++;
                        }
                    }
                    lastActivity[truck] = truck.Activity;
                }

                foreach (Units.CrewSquad crew in units.Crews)
                {
                    lastMembers.TryGetValue(crew, out int wasMembers);
                    int now = crew.Members.Count;
                    if (lastMembers.ContainsKey(crew) && now < wasMembers)
                    {
                        float nearest = float.MaxValue;
                        foreach (Units.FireTruck truck in units.Trucks)
                            if (!truck.Lost) nearest = Mathf.Min(nearest, Vector2.Distance(truck.Position, crew.Position));
                        events.Add(string.Format(CultureInfo.InvariantCulture,
                            "{0,6:F1}분  순직 {1} {2}명 · {3} · 자리 ({4:F0},{5:F0}) · 소방서에서 {6:F1}셀 · 위협 {7:F0} kW/m · 위험구역 {8} · 가장 가까운 소방차 {9:F1}셀 · {10}",
                            minutes, crew.Name, wasMembers - now, crew.IsAboard ? "탑승" : "하차",
                            crew.Position.x, crew.Position.y,
                            Vector2.Distance(crew.Position, units.Station.Center), crew.ThreatIntensity,
                            crew.InDangerZone ? "안" : "밖", nearest, crew.StatusText));
                    }
                    lastMembers[crew] = now;
                }

                int retreats = units.EmergencyRetreats;
                if (retreats > lastRetreats)
                {
                    evacuations += retreats - lastRetreats;
                    if (events.Count < 60)
                        events.Add(string.Format(CultureInfo.InvariantCulture, "{0,6:F1}분  긴급 이탈 +{1}", minutes, retreats - lastRetreats));
                    lastRetreats = retreats;
                }
            }

            public void Finish(FireGrid grid, Units.UnitManager units)
            {
                foreach (Units.FireTruck truck in units.Trucks)
                {
                    if (truck.Lost) trucksLost++;
                    waterUsed += truck.TotalWaterUsed;
                    waterDefensive += truck.DefensiveWaterLitres;
                }
                refillTrips = units.RefillTrips;
                heatDelivered = grid.HeatDeliveredTotal;
                heatBlockedExtreme = grid.HeatBlockedByExtremeSpray;
                heatBlockedOther = grid.HeatBlockedByOtherSpray;
            }

            public float HoldShare => sprayTicks > 0 ? (float)sprayHoldLineTicks / sprayTicks : 0f;
        }

        /// <summary>
        /// 사람 standoff 식이 벤치의 9셀 고정보다 못 싸운 이유를 가른다. 세 줄 표에서 ② → ③이 −8,989점 ·
        /// 느림5 순직 15였다. 「사람식」 행은 UnitManager.StandoffFor를 지난다 — 2026-09-16부터 사거리 10이고
        /// 그전(이 프로브가 진단한 식)은 위험 반경 + 2를 3~10셀로 자른 값이었다. 전후 대조는 CLAUDE.md standoff 절.
        ///
        /// 두 부분이다.
        ///   A. 시드 555 · 이탈 빠름15 · standoff 3·5·7·9·11 고정과 사람식 — 「가까울수록 좋은가」 표.
        ///   B. 통제가 무너진 세 시드(20·33·56) · 9 고정 대 사람식 · 이탈 빠름15와 느림5 —
        ///      순직·차량 소실·이탈이 언제 어디서 났나.
        /// 살수 중 위험 구역 안 비율(그때 유량은 200 → 60L/s로 떨어진다 — SprayAt의 HoldingSpray)과
        /// 도착 거리(Moving → Suppressing으로 바뀐 틱의 목표까지 거리 = 실제로 쓰인 standoff)를 같이 찍는다.
        /// 같은 모드끼리는 병렬로 돈다(benchDispatch가 정적이라 모드가 다른 판은 같이 못 돈다).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Standoff Distance")]
        public static void RunStandoffProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            int[] collapsed = { 20, 33, 56 };

            var groups = new List<(string label, BenchDispatch mode, float fixedStandoff, List<(int seed, string evac, float margin)> rounds)>();
            var single = new List<(int, string, float)> { (LargeFireSeeds[0], EvacFastLabel, EvacFastMargin) };
            foreach (float so in new[] { 3f, 5f, 7f, 11f })
                groups.Add(($"{so:F0}셀 고정", BenchDispatch.RoadsFixed, so, single));

            var wide = new List<(int, string, float)> { (LargeFireSeeds[0], EvacFastLabel, EvacFastMargin) };
            foreach (int seed in collapsed)
            {
                wide.Add((seed, EvacFastLabel, EvacFastMargin));
                wide.Add((seed, EvacSlowLabel, EvacSlowMargin));
            }
            groups.Add(("9셀 고정", BenchDispatch.RoadsFixed, 9f, wide));
            groups.Add(("사람식", BenchDispatch.RoadsHuman, 0f, wide));

            var all = new List<StandoffStats>();
            BenchDispatch savedMode = benchDispatch;
            float savedFixed = benchFixedStandoff;

            try
            {
                foreach ((string label, BenchDispatch mode, float fixedStandoff, var rounds) in groups)
                {
                    benchDispatch = mode;
                    benchFixedStandoff = fixedStandoff;

                    var configs = new SimConfig[rounds.Count];
                    var profiles = new Game.PlayerProfile[rounds.Count];
                    var stats = new StandoffStats[rounds.Count];
                    for (int i = 0; i < rounds.Count; i++)
                    {
                        configs[i] = BuildMissionConfig(rounds[i].seed, 1f, 6f, 0.55f, true);
                        if (configs[i] == null) return;
                        profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);   // 메인 스레드에서 한 벌씩
                        stats[i] = new StandoffStats { label = label, seed = rounds[i].seed, evac = rounds[i].evac, config = configs[i] };
                    }
                    int degree = Mathf.Clamp(rounds.Count, 1, 8);
                    var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = degree };
                    System.Exception failure = null;

                    System.Threading.Tasks.Parallel.For(0, rounds.Count, options, k =>
                    {
                        try
                        {
                            StandoffStats st = stats[k];
                            st.parts = RunMissionWith(configs[k], rounds[k].seed, Mission, 0, profiles[k],
                                                      evacMargin: rounds[k].margin,
                                                      tickProbe: st.Sample, crewProbe: st.Finish);
                        }
                        catch (System.Exception e)
                        {
                            System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                        }
                    });
                    if (failure != null) { Debug.LogError($"[standoff] {label} 실패: {failure}"); return; }

                    all.AddRange(stats);
                    Debug.Log($"[standoff] {label} 끝 — {rounds.Count}판");
                }
            }
            finally
            {
                benchDispatch = savedMode;
                benchFixedStandoff = savedFixed;
            }

            var report = new StringBuilder();
            report.AppendLine($"[standoff] 사람 standoff 식 진단 — {ScaleLabel(9)} · 표준 편성 · {SpotFireLabel(all[0].config)} · 수익 ×{all[0].config.IgnitionRevenueMultiplier:G}");
            report.AppendLine();
            report.AppendLine($"── A. 거리별 (시드 555 · 이탈 {EvacFastLabel}) — 가까울수록 좋은가 ──");
            const string Head = "  standoff    이탈     최초방수  통제(분)  진화   소실   점수    순직  차량  이탈  급수왕복  물(L)   살수틱  위험구역%  보류유량%  살수평균거리  도착거리(평균/최소/최대)  최대위험도";
            report.AppendLine(Head);

            void Row(StandoffStats st)
            {
                float avgArr = 0f, minArr = 0f, maxArr = 0f;
                if (st.arrivalDistances.Count > 0)
                {
                    minArr = float.MaxValue;
                    foreach (float a in st.arrivalDistances) { avgArr += a; minArr = Mathf.Min(minArr, a); maxArr = Mathf.Max(maxArr, a); }
                    avgArr /= st.arrivalDistances.Count;
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {19,-7} {1,8} {2,8} {3,6} {4,6} {5,7:F0} {6,5} {7,5} {8,5} {9,8} {10,7:F0} {11,7} {12,8:P0} {13,8:P0} {14,10:F1}  {15,5:F1} / {16,4:F1} / {17,4:F1}   {18,6:F0}",
                    st.label,
                    st.firstSprayMin < 0f ? "—" : st.firstSprayMin.ToString("F1", CultureInfo.InvariantCulture),
                    st.containMin < 0f ? "—" : st.containMin.ToString("F0", CultureInfo.InvariantCulture),
                    st.parts.suppressedCells, st.parts.lostCells, st.parts.Final,
                    st.parts.deathsDismounted + st.parts.deathsAboard, st.trucksLost, st.evacuations, st.refillTrips, st.waterUsed,
                    st.sprayTicks,
                    st.sprayTicks > 0 ? (float)st.sprayDangerTicks / st.sprayTicks : 0f,
                    st.sprayTicks > 0 ? (float)st.sprayHoldTicks / st.sprayTicks : 0f,
                    st.sprayTicks > 0 ? st.sprayDistanceSum / st.sprayTicks : 0.0,
                    avgArr, minArr, maxArr, st.maxDanger, st.evac));
            }

            foreach (string label in new[] { "3셀 고정", "5셀 고정", "7셀 고정", "9셀 고정", "11셀 고정", "사람식" })
                foreach (StandoffStats st in all)
                    if (st.label == label && st.seed == LargeFireSeeds[0]) Row(st);

            report.AppendLine("  위험구역% = 살수 틱 중 InDangerZone(유량 200 → 60L/s로 떨어지는 조건) 비율. 보류유량% = 그것 또는 화선 유지(극한).");
            report.AppendLine("  도착거리 = Moving → Suppressing으로 바뀐 틱에 목표까지의 거리 — 실제로 쓰인 standoff. 사람식 = UnitManager.StandoffFor(2026-09-16부터 사거리 10 · 그전에는 위험 반경 + 2를 3~10으로 자른 값).");

            foreach (int seed in collapsed)
            {
                report.AppendLine();
                report.AppendLine($"── B. 시드 {seed} — 통제가 무너진 시드. 9셀 고정 대 사람식 ──");
                report.AppendLine(Head);
                foreach (string evac in new[] { EvacFastLabel, EvacSlowLabel })
                    foreach (string label in new[] { "9셀 고정", "사람식" })
                        foreach (StandoffStats st in all)
                            if (st.label == label && st.seed == seed && st.evac == evac) Row(st);
                foreach (string evac in new[] { EvacFastLabel, EvacSlowLabel })
                    foreach (string label in new[] { "9셀 고정", "사람식" })
                        foreach (StandoffStats st in all)
                            if (st.label == label && st.seed == seed && st.evac == evac && st.events.Count > 0)
                            {
                                report.AppendLine($"    [{label} · {evac}] 사건 {st.events.Count}건");
                                int shown = 0;
                                foreach (string e in st.events)
                                {
                                    if (e.Contains("긴급 이탈") && shown++ >= 6) continue;
                                    report.AppendLine("      " + e);
                                }
                            }
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 세 줄 표의 「③ 느림5 순직 15」가 어느 시드 어디서 났나. 12시드 전부를 9셀 고정과
        /// 사람식으로 이탈 느림5에서 돌리고 순직·차량 소실 사건을 시각·자리와 함께 찍는다.
        /// Probe Standoff Distance의 B절이 통제가 무너진 세 시드만 봤는데 거기서는 순직이 0이었다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Standoff Deaths")]
        public static void RunStandoffDeathProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            var all = new List<StandoffStats>();
            BenchDispatch savedMode = benchDispatch;
            float savedFixed = benchFixedStandoff;

            try
            {
                foreach ((string label, BenchDispatch mode, float fixedStandoff) in new[]
                         { ("9셀 고정", BenchDispatch.RoadsFixed, 9f), ("사람식", BenchDispatch.RoadsHuman, 0f) })
                {
                    benchDispatch = mode;
                    benchFixedStandoff = fixedStandoff;

                    int n = LargeFireSeeds.Length;
                    var configs = new SimConfig[n];
                    var profiles = new Game.PlayerProfile[n];
                    var stats = new StandoffStats[n];
                    for (int i = 0; i < n; i++)
                    {
                        configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                        if (configs[i] == null) return;
                        profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);
                        stats[i] = new StandoffStats { label = label, seed = LargeFireSeeds[i], evac = EvacSlowLabel, config = configs[i] };
                    }

                    var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 };
                    System.Exception failure = null;
                    System.Threading.Tasks.Parallel.For(0, n, options, k =>
                    {
                        try
                        {
                            StandoffStats st = stats[k];
                            st.parts = RunMissionWith(configs[k], LargeFireSeeds[k], Mission, 0, profiles[k],
                                                      evacMargin: EvacSlowMargin,
                                                      tickProbe: st.Sample, crewProbe: st.Finish);
                        }
                        catch (System.Exception e)
                        {
                            System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                        }
                    });
                    if (failure != null) { Debug.LogError($"[standoff 순직] {label} 실패: {failure}"); return; }
                    all.AddRange(stats);
                    Debug.Log($"[standoff 순직] {label} 끝 — {n}판");
                }
            }
            finally
            {
                benchDispatch = savedMode;
                benchFixedStandoff = savedFixed;
            }

            var report = new StringBuilder();
            report.AppendLine($"[standoff 순직] 12시드 · 이탈 {EvacSlowLabel} · 9셀 고정 대 사람식 · {SpotFireLabel(all[0].config)} — 순직·차량 소실이 언제 어디서 났나");
            report.AppendLine("  시드   standoff   순직(하차/탑승)  차량  이탈  진화   소실   점수    최대위험도");
            foreach (int seed in LargeFireSeeds)
                foreach (string label in new[] { "9셀 고정", "사람식" })
                    foreach (StandoffStats st in all)
                        if (st.seed == seed && st.label == label)
                            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                                "  {0,4}   {1,-9} {2,5} ({3}/{4})      {5,3}  {6,4}  {7,5} {8,6} {9,7:F0}   {10,5:F0}",
                                seed, label, st.parts.deathsDismounted + st.parts.deathsAboard,
                                st.parts.deathsDismounted, st.parts.deathsAboard, st.trucksLost, st.evacuations,
                                st.parts.suppressedCells, st.parts.lostCells, st.parts.Final, st.maxDanger));

            report.AppendLine();
            report.AppendLine("── 순직·차량 소실 사건 (긴급 이탈 줄은 뺐다) ──");
            foreach (int seed in LargeFireSeeds)
                foreach (string label in new[] { "9셀 고정", "사람식" })
                    foreach (StandoffStats st in all)
                        if (st.seed == seed && st.label == label)
                            foreach (string e in st.events)
                                if (!e.Contains("긴급 이탈"))
                                    report.AppendLine($"  시드 {seed,4} · {label,-8} {e}");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 사람 standoff가 9셀 고정보다 못 싸운 원인이 「서는 거리」인가 「목표 선택」인가.
        ///
        /// 벤치 출동 목표는 소방차 자기 위치에서 가장 가까운 활성 화선 셀이라, 서는 자리가 1~2셀만
        /// 달라져도 다음 목표가 달라진다. 그래서 목표 기준점을 소방서로 고정한 짝(BenchTargetSource.Station —
        /// 소방차가 어디 있든 같은 셀을 받는다)을 하나 더 두고, 9셀 고정 대 사람식을 두 기준점에서 다 돈다.
        ///   목표 = 차 위치(지금)   9 대 사람식이 갈린다 · 목표 = 소방서   갈림이 사라진다  → 목표 선택이 원인
        ///   두 기준점 다 갈린다                                                            → 거리가 원인
        /// 통제가 무너진 세 시드(20·33·56) · 이탈 빠름15 · 판 하나씩. <b>비화 끔</b> — 유닛 행동을 바꾸는 A/B라서다
        /// (2026-09-16까지는 켠 채 돌았다. 그 값은 CLAUDE.md standoff 절에 「비화 켬」으로 남아 있다).
        /// 같이 찍는다 — 살수 틱을 목표 등급(극한 = 못 끔 / 끌 수 있음)과 목표 거리 띠(≤7.2 절벽 · ~9 · ~10 · 10+)로
        /// 가른 것, 도착 순간 극한 반경 안이었던 비율(「가장 넓은 반경을 목표에서 잰다」가 차 쪽 극한을 놓치는 빈도).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Standoff Pair")]
        public static void RunStandoffPairProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            int[] seeds = { 20, 33, 56 };
            var all = new List<(BenchTargetSource source, StandoffStats st)>();
            BenchDispatch savedMode = benchDispatch;
            float savedFixed = benchFixedStandoff;
            BenchTargetSource savedSource = benchTargetSource;

            try
            {
                foreach (BenchTargetSource source in new[] { BenchTargetSource.Truck, BenchTargetSource.Station })
                foreach ((string label, BenchDispatch mode, float fixedStandoff) in new[]
                         { ("9셀 고정", BenchDispatch.RoadsFixed, 9f), ("사람식", BenchDispatch.RoadsHuman, 0f) })
                {
                    benchDispatch = mode;
                    benchFixedStandoff = fixedStandoff;
                    benchTargetSource = source;

                    var configs = new SimConfig[seeds.Length];
                    var profiles = new Game.PlayerProfile[seeds.Length];
                    var stats = new StandoffStats[seeds.Length];
                    for (int i = 0; i < seeds.Length; i++)
                    {
                        configs[i] = BuildMissionConfig(seeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                        if (configs[i] == null) return;
                        profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);
                        stats[i] = new StandoffStats { label = label, seed = seeds[i], evac = EvacFastLabel, config = configs[i] };
                    }

                    var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = seeds.Length };
                    System.Exception failure = null;
                    System.Threading.Tasks.Parallel.For(0, seeds.Length, options, k =>
                    {
                        try
                        {
                            StandoffStats st = stats[k];
                            st.parts = RunMissionWith(configs[k], seeds[k], Mission, 0, profiles[k],
                                                      evacMargin: EvacFastMargin,
                                                      tickProbe: st.Sample, crewProbe: st.Finish);
                        }
                        catch (System.Exception e)
                        {
                            System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                        }
                    });
                    if (failure != null) { Debug.LogError($"[standoff 짝] {label}/{source} 실패: {failure}"); return; }
                    foreach (StandoffStats st in stats) all.Add((source, st));
                    Debug.Log($"[standoff 짝] 목표={source} · {label} 끝");
                }
            }
            finally
            {
                benchDispatch = savedMode;
                benchFixedStandoff = savedFixed;
                benchTargetSource = savedSource;
            }

            var report = new StringBuilder();
            report.AppendLine($"[standoff 짝] 원인이 거리인가 목표 선택인가 — 시드 20·33·56 · 미션 9 · 이탈 {EvacFastLabel} · {SpotFireLabel(all[0].st.config)} · 판 하나씩");
            report.AppendLine("  목표 기준   standoff   시드   진화   소실    점수   이탈  살수틱  극한목표%  끌수있는목표틱  진화/끌틱  거리띠 ≤7.2/~9/~10/10+   도착 극한반경안/도착  도착거리 평균");

            foreach (BenchTargetSource source in new[] { BenchTargetSource.Truck, BenchTargetSource.Station })
            foreach (int seed in seeds)
            foreach (string label in new[] { "9셀 고정", "사람식" })
            foreach ((BenchTargetSource src, StandoffStats st) in all)
            {
                if (src != source || st.seed != seed || st.label != label) continue;
                float avgArr = 0f;
                foreach (float a in st.arrivalDistances) avgArr += a;
                if (st.arrivalDistances.Count > 0) avgArr /= st.arrivalDistances.Count;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,-9} {2,5} {3,6} {4,6} {5,7:F0} {6,5} {7,7} {8,8:P0} {9,13} {10,9:F4}   {11,5}/{12,5}/{13,5}/{14,5}   {15,5}/{16,-5}   {17,5:F1}",
                    source == BenchTargetSource.Truck ? "차 위치" : "소방서", label, seed,
                    st.parts.suppressedCells, st.parts.lostCells, st.parts.Final, st.evacuations, st.sprayTicks,
                    st.sprayTicks > 0 ? (float)st.sprayHoldLineTicks / st.sprayTicks : 0f,
                    st.spraySuppressibleTicks,
                    st.spraySuppressibleTicks > 0 ? (float)st.parts.suppressedCells / st.spraySuppressibleTicks : 0f,
                    st.bandCliff, st.bandMid, st.bandEdge, st.bandOut,
                    st.arrivalsInsideExtreme, st.arrivals, avgArr));
            }

            report.AppendLine("  극한목표% = 살수 틱 중 목표가 극한(HoldingLine, 진화 진행도 0)인 비율. 진화/끌틱 = 진화 셀 ÷ 끌 수 있는 목표에 뿌린 틱.");
            report.AppendLine("  거리띠 = 살수 틱의 목표 거리 — ≤7.2(극한 I=8,000의 상승 상한 절벽 안) / 7.2~9 / 9~10 / 10 초과.");
            report.AppendLine("  도착 극한반경안 = Moving → Suppressing 순간 위협 셀이 극한(≥7,000)이고 그 반경 안이었던 도착 수.");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 극한 목표에 뿌린 물이 실제로 무엇을 하나 — 목표 선택 진단(2026-09-16). 식은 안 고친다.
        ///
        /// 살수 틱의 39~90%가 극한(못 끄는) 목표였다(Probe Standoff Pair). 극한 목표에 뿌린 물이 하는 일은
        /// 코드상 하나다 — 살수 감쇠(sprayHeatDampFactor 0.4 · 반경 2)로 그 셀 둘레의 열 출력을 누른다.
        /// 진화 진행도는 0(ApplySuppressionWater가 required ≤ 0이면 거부), 열 감소는 × suppressionAtExtreme 0.
        /// 그래서 셋을 잰다.
        ///   물 갈라 재기   틱의 일(극한 목표 / 끌 수 있는 목표 / 억제·예방 / 그 밖 = 방어)로 나눈 리터.
        ///   막은 열       격자 계기 — 감쇠가 막은 열을 열원 등급으로 갈라 전달된 열 대비 %로.
        ///   A/B          같은 12시드를 감쇠 없음(1.0)으로 한 번 더 — 감쇠 전체의 값어치(극한 살수가 얻는 것의 상한).
        /// 같이 찍는다 — 60게임분 국면별 극한 비율(시드 차이인가 판 국면인가) · 시드별 극한 비율 대 점수(순위상관).
        /// 12시드 · 미션 9 · 표준 편성 · 이탈 빠름15 · 벤치 출동 ③(게임과 같음) · 비화 끔(A/B) · 수익 ×6.
        /// </summary>
        /// <summary>
        /// 점수 구조 진단(2026-09-16 · 식은 안 고쳤다) — 「빨리 통제하고 덜 태운 판」이 점수 상위에 오나.
        ///
        /// 목표 순위 실험에서 통제 465 → 215분 · 소실 609 → 0이 된 판의 점수가 −25,732였다(진화 셀 1,685 → 863).
        /// 점수의 주된 항이 진화 셀 수라면 「덜 뿌리고 빨리 잡는」 플레이가 손해로 찍힌다. 그것이 사실인지
        /// 12시드에서 항별 기여와 순위로 잰다 — 같은 조건(미션 9 · 빠름15 · ③ · 비화 끔)의 판 12개에서
        /// 점수 순위가 진화 셀 순위를 따르는지, 통제 시각·소실 순위를 따르는지(스피어만).
        /// 항: 진화 = 셀 × 18 × (진화 ÷ (진화 + 반경 안 소실))^0.5 · 지킨 땅 = 셀 × 0.3 × 게이트 · 도달 ≤ 1,000 ·
        /// 통제 보너스 = 400 × 통제율 × 게이트 · 수익 = 통제한 발화 건당 연료 금액 × 배율. 게이트 = min(1, 기여 셀 ÷ 80).
        /// 값은 애셋(SimConfig.asset)에서 읽어 찍는다 — 여기 적은 숫자는 2026-09-16의 애셋값이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Score Rank")]
        public static void RunScoreRankProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            int n = LargeFireSeeds.Length;
            var configs = new SimConfig[n];
            var profiles = new Game.PlayerProfile[n];
            var stats = new StandoffStats[n];
            for (int i = 0; i < n; i++)
            {
                configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                if (configs[i] == null) return;
                profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);
                stats[i] = new StandoffStats { label = "③", seed = LargeFireSeeds[i], evac = EvacFastLabel, config = configs[i] };
            }
            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 };
            System.Exception failure = null;
            System.Threading.Tasks.Parallel.For(0, n, options, k =>
            {
                try
                {
                    StandoffStats st = stats[k];
                    st.parts = RunMissionWith(configs[k], st.seed, Mission, 0, profiles[k],
                                              evacMargin: EvacFastMargin,
                                              tickProbe: st.Sample, crewProbe: st.Finish);
                }
                catch (System.Exception e)
                {
                    System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                }
            });
            if (failure != null) { Debug.LogError($"[점수 순위] 실패: {failure}"); return; }

            SimConfig c0 = configs[0];
            var report = new StringBuilder();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "[점수 순위] 점수 구조 진단 — 12시드 · 미션 9 · 이탈 {3} · 벤치 출동 ③ · {0} · 수익 ×{1:G} · 상한 {2:G}",
                SpotFireLabel(c0), c0.IgnitionRevenueMultiplier, c0.LostPenaltyCapFraction, EvacFastLabel));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  애셋값 — 진화 셀당 {0:G} × 통제비율^{1:G} · 지킨 땅 셀당 {2:G} × 게이트 · 도달 최대 {3:G}({4:G}분에 0) · 통제 보너스 최대 {5:G} × 게이트 · 게이트 = min(1, 기여 셀 ÷ {6:G}) · 젖은 셀 가중 {7:G}",
                c0.PointsPerSuppressedCell, c0.ContainmentRatioExponent, c0.PointsPerProtectedCell, c0.ArrivalBonusMax,
                c0.ArrivalBonusZeroAtGameMinutes, c0.ContainmentFractionBonusMax, c0.ContributionReferenceCells, c0.ContributionWetWeight));
            report.AppendLine();
            report.AppendLine("── ① 시드별 항 — 성과(상한 전) · 배율 · 감점 · 판의 모양 ──");
            report.AppendLine("  시드   점수     성과합   진화점수  지킨땅   도달  통제보너스  수익(계수)     배율   획득    상한안비용(전→적용)  그중 물값  소실감점(상한밖)  잠재수익  순직+차량  마을   진화셀  소실셀  통제(분)  통제화재  통제비율  계수    게이트(기여셀)");
            var scores = new List<float>(); var raws = new List<float>(); var suppCells = new List<float>(); var lostCells = new List<float>();
            var containMins = new List<float>(); var revenues = new List<float>();
            double tSupp = 0, tProt = 0, tArr = 0, tCont = 0, tRev = 0, tRaw = 0, tLost = 0;
            foreach (StandoffStats st in stats)
            {
                ScoreParts p = st.parts;
                float earned = p.raw * p.multiplier;
                float outside = p.crewDeathPenalty + p.truckLossPenalty;   // 소실·마을은 따로 열에 있다
                // 통제 시각. 표본이 화선을 한 번도 못 본 판(첫 표본 전에 잡힘)은 판이 끝난 시각, 다 못 잡은 판은 판 제한.
                bool allControlled = p.firesControlled == p.firesTotal && p.firesTotal > 0;
                float contain = st.containMin >= 0f ? st.containMin : (allControlled ? p.gameMinutes : 480f);
                scores.Add(p.Final); raws.Add(p.raw); suppCells.Add(p.suppressedCells); lostCells.Add(p.lostCells); containMins.Add(contain); revenues.Add(p.revenue);
                tSupp += p.suppressed; tProt += p.protectedLand; tArr += p.arrival; tCont += p.containment; tRev += p.revenue; tRaw += p.raw; tLost += p.lostPenaltyRaw;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,8:F0} {2,8:F0} {3,8:F0} {4,7:F0} {5,6:F0} {6,8:F0} {7,7:F0}(×{26:F2}) {8,6:F2} {9,8:F0}   {10,7:F0}→{11,-7:F0}   {23,8:F0} {24,8:F0} {25,8:F0}   {12,7:F0} {13,6:F0} {14,7} {15,7} {16,8} {17,5}/{18,-3} {19,7:F2} {20,6:F2}   {21,4:F2} ({22,4:F0})",
                    st.seed, p.Final, p.raw, p.suppressed, p.protectedLand, p.arrival, p.containment, p.revenue, p.multiplier, earned,
                    p.scaleCostRaw, p.scaleCost, outside, p.assetLossPenalty,
                    p.suppressedCells, p.lostCells,
                    allControlled ? contain.ToString("F0", CultureInfo.InvariantCulture) : "—",
                    p.firesControlled, p.firesTotal, p.containmentRatio, p.containmentFactor, p.contributionGate, p.contributionCells,
                    p.waterCost, p.lostPenaltyRaw, p.potential, p.revenueTimeFactor));
            }
            double tGross = System.Math.Max(1.0, tSupp + tProt + tArr + tCont + tRev);
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  12시드 합계 — 성과합 {0:F0} = 진화 {1:F0}({2:P0}) + 지킨땅 {3:F0}({4:P0}) + 도달 {5:F0}({6:P0}) + 통제보너스 {7:F0}({8:P0}) + 수익 {9:F0}({10:P0})   · 소실 감점(상한 밖 · 배율 밖) {11:F0}",
                tRaw, tSupp, tSupp / tGross, tProt, tProt / tGross, tArr, tArr / tGross, tCont, tCont / tGross, tRev, tRev / tGross, tLost));
            int gated = 0; foreach (StandoffStats st in stats) if (st.parts.contributionGate < 1f) gated++;
            report.AppendLine($"  게이트 < 1인 판 {gated}/{n} — 게이트가 곱해지는 항은 지킨땅·통제보너스뿐이다. 진화점수·도달·수익에는 안 곱해진다.");

            report.AppendLine();
            report.AppendLine("── ② 순위 — 점수 순위가 무엇을 따르나 (스피어만, 12시드) ──");
            var negLost = new List<float>(); foreach (float v in lostCells) negLost.Add(-v);
            var negContain = new List<float>(); foreach (float v in containMins) negContain.Add(-v);
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  점수 ↔ 진화 셀 {0:F2} · 점수 ↔ −소실 셀 {1:F2} · 점수 ↔ −통제 시각(못 잡으면 480) {2:F2} · 점수 ↔ 수익 {3:F2} · 진화 셀 ↔ −소실 {4:F2}",
                Spearman(scores, suppCells), Spearman(scores, negLost), Spearman(scores, negContain), Spearman(scores, revenues), Spearman(suppCells, negLost)));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  배율을 뺀 성과합(raw) ↔ 진화 셀 {0:F2} · ↔ −소실 {1:F2} · ↔ −통제 시각 {2:F2}   (난이도 배율은 시드마다 1.5~4.0으로 판과 무관하게 정해지므로 시드 간 비교는 이쪽이 정직하다)",
                Spearman(raws, suppCells), Spearman(raws, negLost), Spearman(raws, negContain)));
            var order = new List<int>(); for (int i = 0; i < n; i++) order.Add(i);
            string Rank(List<float> key, bool desc)
            {
                var idx = new List<int>(order);
                idx.Sort((a, b) => desc ? key[b].CompareTo(key[a]) : key[a].CompareTo(key[b]));
                var sb = new StringBuilder();
                foreach (int i in idx) sb.Append(string.Format(CultureInfo.InvariantCulture, " {0}({1:F0})", LargeFireSeeds[i], key[i]));
                return sb.ToString();
            }
            report.AppendLine("  점수 높은 순:      " + Rank(scores, true));
            report.AppendLine("  성과합 높은 순:    " + Rank(raws, true));
            report.AppendLine("  진화 셀 많은 순:   " + Rank(suppCells, true));
            report.AppendLine("  소실 적은 순:      " + Rank(lostCells, false));
            report.AppendLine("  통제 빠른 순:      " + Rank(containMins, false));


            // 후보 모양(③~⑥: 진화 0 · 수익 × 시간 계수(선형/쌍곡) · 소실을 성과로 · 건별 t · 단가 여섯 줄)은 1cc1088까지
            // 이 자리에 있었다. 2026-09-16 (2b)+(3) · 단가 3 · 판 전체 t · U0으로 점수식이 바뀌면서 「지금」이 그 후보가 됐고
            // 옛 식 기준의 후보 계산은 두 번 깎게 되어 지웠다. 표와 읽기는 CLAUDE.md 「점수 구조 진단」에 있다.
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 소실 항 진단(2026-09-16 · 식은 안 고쳤다) — 소실 감점이 성과로 들어가며 난이도 배율(1.5~4.0)을 받게 됐다.
        /// 상한 안에 있을 때는 배율 밖이었다(획득 = 성과 × 배율에서 상한 안 비용을 뺐다). 상한 밖의 다른 항(순직·차량·마을)도
        /// 배율 밖이다 — 소실만 다르다. 그 결과 비화 켬 · 이탈 없음 미션 9에서 12판 중 9판이 음수(최저 −140,953)였다.
        /// 같은 판을 세 모양으로 다시 매긴다 — 새 상수 없음.
        ///   (다) 지금       성과 = … − 소실, 배율 안
        ///   (가) 소실 상한   소실을 min(소실, 잠재 수익 × 상한 비율 0.55)로 자른다(상한 안 비용과 같은 자, 배율 안)
        ///   (나) 소실 배율 밖 성과에서 빼지 않고 획득 뒤에 뺀다 — 상한 안도 상한 밖도 아닌 자리(순직·차량·마을과 같은 층)
        /// 조건 여섯: 이탈 빠름15 · 느림5 · 없음 × 비화 끔 · 켬. 각각 12시드 평균·최고·최저·음수 판 수, 점수 ↔ −통제 시각.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Loss Term")]
        public static void RunLossTermProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            int n = LargeFireSeeds.Length;
            var arms = new (string name, float margin)[] { (EvacFastLabel, EvacFastMargin), (EvacSlowLabel, EvacSlowMargin), ("없음", 0f) };
            var spots = new (string name, bool on)[] { ("비화 끔", false), ("비화 켬", true) };
            var groups = new List<(string label, StandoffStats[] stats)>();

            foreach ((string spotName, bool spotOn) in spots)
            foreach ((string armName, float margin) in arms)
            {
                var configs = new SimConfig[n];
                var profiles = new Game.PlayerProfile[n];
                var stats = new StandoffStats[n];
                for (int i = 0; i < n; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: spotOn);
                    if (configs[i] == null) return;
                    profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);
                    stats[i] = new StandoffStats { label = $"{armName} · {spotName}", seed = LargeFireSeeds[i], evac = armName, config = configs[i] };
                }
                LogSettingsOnce(SettingsOf(configs[0], Mission));
                var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 };
                System.Exception failure = null;
                System.Threading.Tasks.Parallel.For(0, n, options, k =>
                {
                    try
                    {
                        StandoffStats st = stats[k];
                        st.parts = RunMissionWith(configs[k], st.seed, Mission, 0, profiles[k],
                                                  evacMargin: margin,
                                                  tickProbe: st.Sample, crewProbe: st.Finish);
                    }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });
                if (failure != null) { Debug.LogError($"[소실 항] {armName}/{spotName} 실패: {failure}"); return; }
                groups.Add(($"{armName} · {spotName}", stats));
                Debug.Log($"[소실 항] {armName} · {spotName} 끝");
            }

            float capFrac = groups[0].stats[0].config.LostPenaltyCapFraction;
            var report = new StringBuilder();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "[소실 항] 소실 감점의 자리 — 12시드 · 미션 9 · 벤치 출동 ③ · 수익 ×{0:G} · 상한 {1:G} · 이탈 셋 × 비화 둘",
                groups[0].stats[0].config.IgnitionRevenueMultiplier, capFrac));
            report.AppendLine("  (나) 지금 = 소실이 배율 밖(순직·차량·마을 층) · (다) 성과 안(배율 받음 — aac2d8f 하루짜리 자리) · (가) 소실을 잠재 수익 × 상한 비율로 자름(배율 안)");
            report.AppendLine();
            report.AppendLine("── ① 조건별 — 평균 · 최고 · 최저 · 음수 판 · 점수 ↔ −통제 시각 ──");
            report.AppendLine("  조건               모양        평균      최고      최저   음수  점수↔−통제시각");

            float NetOf(ScoreParts p, int shape)
            {
                // 지금(aac2d8f 뒤 같은 날 되돌린 자리) = (나) 배율 밖. (다)·(가)는 성과 안에 두었을 때를 다시 계산한 것이다.
                float gross = p.raw;                             // 성과(소실 안 들어 있음)
                float loss = p.lostPenaltyRaw;
                float outside = p.crewDeathPenalty + p.truckLossPenalty + p.assetLossPenalty;
                switch (shape)
                {
                    case 0: return (gross - loss) * p.multiplier - p.scaleCost - outside;
                    case 1: { float capped = Mathf.Min(loss, capFrac * p.potential); return (gross - capped) * p.multiplier - p.scaleCost - outside; }
                    default: return p.Final;
                }
            }

            foreach ((string label, StandoffStats[] stats) in groups)
            {
                var negContain = new List<float>();
                foreach (StandoffStats st in stats)
                {
                    bool all = st.parts.firesControlled == st.parts.firesTotal && st.parts.firesTotal > 0;
                    negContain.Add(-(st.containMin >= 0f ? st.containMin : (all ? st.parts.gameMinutes : 480f)));
                }
                foreach ((string shapeName, int shape) in new[] { ("(다) 성과 안", 0), ("(가) 소실 상한", 1), ("(나) 지금", 2) })
                {
                    var vals = new List<float>();
                    float sum = 0f, hi = float.MinValue, lo = float.MaxValue; int neg = 0;
                    foreach (StandoffStats st in stats)
                    {
                        float v = NetOf(st.parts, shape);
                        vals.Add(v); sum += v; hi = Mathf.Max(hi, v); lo = Mathf.Min(lo, v); if (v < 0f) neg++;
                    }
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-18} {1,-10} {2,9:F0} {3,9:F0} {4,9:F0} {5,4}/{6,-3} {7,8:F2}",
                        label, shapeName, sum / n, hi, lo, neg, n, Spearman(vals, negContain)));
                }
            }

            report.AppendLine();
            report.AppendLine("── ② 빠름15 · 비화 끔 · 시드별 — 소실 감점과 배율 ──");
            report.AppendLine("  시드   소실감점   배율   소실×배율   잠재수익×상한   (다) 성과안   (가) 소실 상한   (나) 지금   통제(분)   소실셀");
            foreach (StandoffStats st in groups[0].stats)
            {
                ScoreParts p = st.parts;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:F0} {2,6:F2} {3,10:F0} {4,13:F0} {5,10:F0} {6,13:F0} {7,12:F0} {8,8} {9,7}",
                    st.seed, p.lostPenaltyRaw, p.multiplier, p.lostPenaltyRaw * p.multiplier, capFrac * p.potential,
                    NetOf(p, 0), NetOf(p, 1), NetOf(p, 2),
                    st.containMin < 0f ? "—" : st.containMin.ToString("F0", CultureInfo.InvariantCulture), p.lostCells));
            }
            report.AppendLine();
            report.AppendLine("── ③ 비화 켬 · 없음 · 시드별 — 가장 깊은 음수가 나는 조건 ──");
            report.AppendLine("  시드   소실감점   배율   소실×배율   잠재수익×상한   (다) 성과안   (가) 소실 상한   (나) 지금   순직+차량+마을   소실셀");
            foreach (StandoffStats st in groups[5].stats)
            {
                ScoreParts p = st.parts;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:F0} {2,6:F2} {3,10:F0} {4,13:F0} {5,10:F0} {6,13:F0} {7,12:F0} {8,14:F0} {9,7}",
                    st.seed, p.lostPenaltyRaw, p.multiplier, p.lostPenaltyRaw * p.multiplier, capFrac * p.potential,
                    NetOf(p, 0), NetOf(p, 1), NetOf(p, 2), p.crewDeathPenalty + p.truckLossPenalty + p.assetLossPenalty, p.lostCells));
            }
            Debug.Log(report.ToString());
        }

        [MenuItem("Tools/ProjectBushfire/Probe Hold Water")]
        public static void RunHoldWaterProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            int n = LargeFireSeeds.Length;
            var labels = new[] { "감쇠 0.4", "감쇠 없음" };
            var stats = new StandoffStats[labels.Length * n];
            var configs = new SimConfig[stats.Length];
            var profiles = new Game.PlayerProfile[stats.Length];
            float dampOn = -1f;
            for (int g = 0; g < labels.Length; g++)
            {
                for (int i = 0; i < n; i++)
                {
                    int k = g * n + i;
                    configs[k] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                    if (configs[k] == null) return;
                    if (g == 1)
                    {
                        var tweak = new SerializedObject(configs[k]);
                        tweak.FindProperty("sprayHeatDampFactor").floatValue = 1f;
                        tweak.ApplyModifiedPropertiesWithoutUndo();
                    }
                    else dampOn = configs[k].SprayHeatDampFactor;
                    profiles[k] = SeasonFleet.ProfileFor(catalog, Mission);
                    stats[k] = new StandoffStats { label = labels[g], seed = LargeFireSeeds[i], evac = EvacFastLabel, config = configs[k] };
                }
            }

            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 };
            System.Exception failure = null;
            int done = 0;
            System.Threading.Tasks.Parallel.For(0, stats.Length, options, k =>
            {
                try
                {
                    StandoffStats st = stats[k];
                    st.parts = RunMissionWith(configs[k], st.seed, Mission, 0, profiles[k],
                                              evacMargin: EvacFastMargin,
                                              tickProbe: st.Sample, crewProbe: st.Finish);
                    System.Threading.Interlocked.Increment(ref done);
                }
                catch (System.Exception e)
                {
                    System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                }
            });
            if (failure != null) { Debug.LogError($"[극한 물] 실패: {failure}"); return; }
            Debug.Log($"[극한 물] {done}/{stats.Length}판 끝");

            var report = new StringBuilder();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "[극한 물] 극한 목표에 뿌린 물이 무엇을 하나 — 12시드 · 미션 9 · 이탈 {2} · 벤치 출동 ③ · {1} · 감쇠 {0:G} 대 없음", dampOn, SpotFireLabel(stats[0].config), EvacFastLabel));
            report.AppendLine();
            report.AppendLine("── ① 물을 틱의 일로 가른다 (감쇠 켬) — 리터. 그밖 ≈ 방어(DefensiveWaterLitres)가 검산 ──");
            report.AppendLine("  시드   점수    진화   소실   살수틱  극한목표%  물합계   극한목표   끌수있음   억제·예방   그밖    방어(검산)   막은열 극한/그밖 (전달 열 대비)   이탈  순직");
            var shares = new List<float>();
            var scores = new List<float>();
            for (int i = 0; i < n; i++)
            {
                StandoffStats st = stats[i];
                shares.Add(st.HoldShare);
                scores.Add(st.parts.Final);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,7:F0} {2,6} {3,6} {4,7} {5,8:P0} {6,8:F0} {7,9:F0} {8,9:F0} {9,9:F0} {10,7:F0} {11,9:F0}   {12,6:P2} / {13,6:P2}   {14,4} {15,4}",
                    st.seed, st.parts.Final, st.parts.suppressedCells, st.parts.lostCells, st.sprayTicks, st.HoldShare,
                    st.waterUsed, st.waterHold, st.waterSuppressible, st.waterIndirect, st.waterOther, st.waterDefensive,
                    st.heatDelivered > 0 ? st.heatBlockedExtreme / st.heatDelivered : 0.0,
                    st.heatDelivered > 0 ? st.heatBlockedOther / st.heatDelivered : 0.0,
                    st.evacuations, st.parts.deathsDismounted + st.parts.deathsAboard));
            }
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  극한목표% ↔ 점수 순위상관(스피어만, 12시드) {0:F2}", Spearman(shares, scores)));
            report.AppendLine("  막은열 = 감쇠가 없었다면 이웃으로 더 갔을 열 ÷ 실제 전달된 열. 열원이 극한(진화 불가)인 셀과 그 밖으로 갈랐다.");

            report.AppendLine();
            report.AppendLine("── ② 감쇠 A/B — 같은 시드, 감쇠 계수만 1.0(없음). 차이 = 감쇠 전체의 값어치. 극한 살수가 얻는 것은 이 안이다 ──");
            report.AppendLine("  시드   점수 켬     점수 없음   차이(켬−없음)   진화 켬/없음   소실 켬/없음   극한목표% 켬/없음   물 극한목표 켬/없음");
            var diffs = new List<float>();
            for (int i = 0; i < n; i++)
            {
                StandoffStats on = stats[i], off = stats[n + i];
                float diff = on.parts.Final - off.parts.Final;
                diffs.Add(diff);
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:F0} {2,10:F0} {3,12:F0}   {4,5}/{5,-5}   {6,6}/{7,-6}   {8,5:P0}/{9,-5:P0}   {10,8:F0}/{11,-8:F0}",
                    on.seed, on.parts.Final, off.parts.Final, diff,
                    on.parts.suppressedCells, off.parts.suppressedCells, on.parts.lostCells, off.parts.lostCells,
                    on.HoldShare, off.HoldShare, on.waterHold, off.waterHold));
            }
            int better = 0, worse = 0, same = 0;
            float diffSum = 0f;
            foreach (float d in diffs) { diffSum += d; if (d > 0.5f) better++; else if (d < -0.5f) worse++; else same++; }
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  차이 평균 {0:F0} · 중앙 {1:F0} · 감쇠가 나은 시드 {2} · 나쁜 시드 {3} · 같은 시드 {4}",
                diffs.Count > 0 ? diffSum / diffs.Count : 0f, Median(diffs), better, worse, same));

            report.AppendLine();
            report.AppendLine("── ③ 국면별 극한 목표 비율 (감쇠 켬) — 60게임분 단위. 칸 = 극한목표% (살수틱). 시드 차이인가 판 국면인가 ──");
            var head = new StringBuilder("  시드 ");
            for (int b = 0; b < StandoffStats.PhaseCount; b++) head.Append(string.Format(CultureInfo.InvariantCulture, " {0,3}~{1,-3}분      ", b * 60, (b + 1) * 60));
            report.AppendLine(head.ToString());
            for (int i = 0; i < n; i++)
            {
                StandoffStats st = stats[i];
                var line = new StringBuilder(string.Format(CultureInfo.InvariantCulture, "  {0,4} ", st.seed));
                for (int b = 0; b < StandoffStats.PhaseCount; b++)
                {
                    int t = st.phaseSprayTicks[b];
                    line.Append(t > 0
                        ? string.Format(CultureInfo.InvariantCulture, " {0,4:P0} ({1,5})", (float)st.phaseHoldTicks[b] / t, t)
                        : "    —  (    0)");
                }
                report.AppendLine(line.ToString());
            }
            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 무관 — 격자만 돌린다.
        /// </remarks>
        /// <summary>
        /// 판이 바뀔 때 방화선이 남고 화재 흔적은 지워지는가.
        ///
        /// 계절제에서 비화재 계절에 할 일이 성립하려면 이게 먼저다. 겨울에 판
        /// 방화선이 여름 첫 불에 지워지면 그 계절에 할 일이 없다.
        ///
        /// 같이 확인하는 것: <see cref="FireGrid.ResetForNextFire"/>가 전체
        /// <see cref="FireGrid.Reset"/>과 <b>같은 격자</b>를 내놓는가. 다르면
        /// 판을 넘길 때마다 조건이 조금씩 달라져 지금까지의 실측이 전부 흔들린다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Map Persistence")]
        public static void RunMapPersistenceProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[지도 보존] 판이 바뀔 때 무엇이 남고 무엇이 지워지나");
            report.AppendLine();

            // ── 1. 전체 Reset과 판 넘김 Reset이 같은 격자인가 ────────
            var a = NewGrid(config);
            var b = NewGrid(config);

            a.Reset();
            b.ResetForNextFire();

            int mismatch = 0;
            for (int y = 0; y < a.Height; y++)
            {
                for (int x = 0; x < a.Width; x++)
                {
                    Cell ca = a.GetCell(x, y), cb = b.GetCell(x, y);

                    if (!ReferenceEquals(ca.fuel, cb.fuel)
                        || Mathf.Abs(ca.fuelAmount - cb.fuelAmount) > 0.0001f
                        || Mathf.Abs(ca.moisture - cb.moisture) > 0.0001f
                        || Mathf.Abs(ca.elevation - cb.elevation) > 0.0001f
                        || ca.isWater != cb.isWater
                        || ca.state != cb.state) mismatch++;
                }
            }

            report.AppendLine("── 1. 전체 Reset 대 판 넘김 Reset ──");
            report.AppendLine($"  다른 셀 {mismatch}개 / {a.Width * a.Height}개 " +
                              (mismatch == 0 ? "(같다 — 판을 넘겨도 조건이 안 바뀐다)"
                                             : "  ← 어긋난다"));

            // ── 2. 방화선을 긋고 불을 낸 뒤 판을 넘긴다 ──────────────
            var grid = NewGrid(config);

            // 세로로 긴 방화선 하나. 폭 3셀.
            var line = new List<Vector2Int>();
            for (int y = 60; y < 140; y++) line.Add(new Vector2Int(100, y));

            // 파기 전에 이미 연료가 0인 셀을 세어 둔다. BuildFirebreak는 도로·하천
            // 셀도 받아 FirebreakCount에 넣는데, 그 셀은 원래부터 0이라 "새로
            // 깎인 셀"에는 안 들어간다. 이걸 안 빼면 아래 대조가 안 맞는다.
            int alreadyBare = 0;
            foreach (Vector2Int cell in line)
                for (int ox = -1; ox <= 1; ox++)
                    if (grid.InBounds(cell.x + ox, cell.y)
                        && grid.GetCell(cell.x + ox, cell.y).fuelAmount <= 0f) alreadyBare++;

            int carved = 0;
            foreach (Vector2Int cell in line)
                carved += grid.BuildFirebreak(cell.x, cell.y, 3, Vector2.up);

            int firebreakBefore = grid.FirebreakCount;

            // 방화선 셀의 자리를 기억해 둔다.
            var cut = new List<Vector2Int>();
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    if (grid.GetCell(x, y).fuelAmount <= 0f
                        && grid.GetCell(x, y).fuel != null
                        && x >= 98 && x <= 102) cut.Add(new Vector2Int(x, y));

            report.AppendLine();
            report.AppendLine("── 2. 방화선을 긋고 불을 낸 뒤 판을 넘긴다 ──");
            report.AppendLine($"  판 방화선 {carved}셀 · FirebreakCount {firebreakBefore}");

            // 불을 붙여 한참 태운다.
            if (!TryIgniteNearCentre(grid, out Vector2Int lit))
            {
                report.AppendLine("  착화 실패 — 여기서 멈춘다.");
                Debug.Log(report.ToString());
                return;
            }

            for (float t = 0f; t < 600f; t += config.TickInterval) grid.Tick(config.TickInterval);

            int burntBefore = grid.BurntCount, suppressedBefore = grid.SuppressedCount;
            int retardantBefore = 0;

            // 지연제도 얹어 둔다. 판을 넘으면 지워져야 한다.
            for (int y = 40; y < 60; y++)
                if (grid.ApplyRetardant(120, y)) retardantBefore++;

            report.AppendLine($"  불을 600초 태운 뒤 — 연소 흔적 {burntBefore} · " +
                              $"진화 {suppressedBefore} · 지연제 {retardantBefore}셀 얹음");

            grid.ResetForNextFire();

            // ── 3. 넘긴 뒤 상태 ─────────────────────────────────────
            int stillCut = 0;
            foreach (Vector2Int cell in cut)
                if (grid.GetCell(cell.x, cell.y).fuelAmount <= 0f) stillCut++;

            int retardantLeft = 0, notUnburnt = 0, noFuel = 0;
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    if (cell.retardant > 0f) retardantLeft++;
                    if (cell.state != CellState.Unburnt) notUnburnt++;
                    if (cell.fuel != null && cell.fuelAmount <= 0f) noFuel++;
                }
            }

            report.AppendLine();
            report.AppendLine("── 3. 판을 넘긴 뒤 ──");
            report.AppendLine($"  방화선 셀 {cut.Count}개 중 {stillCut}개가 그대로 " +
                              (stillCut == cut.Count ? "(남았다)" : "  ← 지워졌다"));
            report.AppendLine($"  FirebreakCount {grid.FirebreakCount} " +
                              (grid.FirebreakCount == firebreakBefore ? "(유지)" : "  ← 어긋남"));
            report.AppendLine($"  Unburnt가 아닌 셀 {notUnburnt}개 " +
                              (notUnburnt == 0 ? "(연소·진화 흔적 전부 지워졌다)" : "  ← 남았다"));
            report.AppendLine($"  지연제 남은 셀 {retardantLeft}개 " +
                              (retardantLeft == 0 ? "(지워졌다)" : "  ← 남았다"));
            // 도로·하천처럼 원래 연료가 0인 셀이 있다. 갓 만든 격자와 견줘야
            // "연소 흔적이 연료를 안 돌려줬나"를 가릴 수 있다 — 절대 수만 보면
            // 도로까지 세어 놓고 방화선이 새는 줄 안다.
            var fresh = NewGrid(config);
            int freshNoFuel = 0;
            for (int y = 0; y < fresh.Height; y++)
                for (int x = 0; x < fresh.Width; x++)
                    if (fresh.GetCell(x, y).fuel != null && fresh.GetCell(x, y).fuelAmount <= 0f)
                        freshNoFuel++;

            int extra = noFuel - freshNoFuel;

            int expected = firebreakBefore - alreadyBare;

            report.AppendLine($"  연료 0인 셀 {noFuel}개 (갓 만든 격자 {freshNoFuel}개 + {extra}개)");
            report.AppendLine($"  방화선 {firebreakBefore}셀 중 {alreadyBare}셀은 원래 도로·하천이라 " +
                              $"새로 깎인 것은 {expected}셀 " +
                              (extra == expected
                                  ? "— 늘어난 수와 같다. 연소 흔적은 연료가 돌아왔다"
                                  : "  ← 늘어난 수와 안 맞는다"));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 사람 계기 <c>Mission.FirstCommandGameMinutes</c>가 <b>발화 전 명령을 음수로</b> 남기는가.
        ///
        /// <b>왜 이 프로브가 있나.</b> 9/17 둘째 세션 미션 1에서 사람이 발화 전에 차를 보냈는데
        /// 계기는 「명령 없음」을 찍었다 — 가장 빠른 플레이가 가장 느린 것으로 보이는 부호
        /// 뒤집힘. 고친 뒤 판 하나의 단계 기계를 직접 돌려 다섯을 본다: 대기 첫 프레임 명령이
        /// −(대기 길이) · 대기 도중 명령이 (경과 − 대기)의 음수 · 그 값이 발화를 넘어 남는가 ·
        /// 발화 뒤 두 번째 명령이 첫 값을 안 덮는가 · 다음 판 진입에서 NaN으로 돌아가고 발화 뒤
        /// 명령이 양수로 찍히는가. 판을 안 돌리므로 밀리초면 끝난다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe First Command Sign")]
        public static void RunFirstCommandSignProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            float toGameMin = config.FireTimeScale / 60f;
            float waitSec = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
            float step = config.TickInterval;
            report.AppendLine("[첫 명령 부호] 발화 전 명령이 음수로 남는가 — 단계 기계 직접 구동");
            report.AppendLine($"  발화 대기 {config.IgnitionIntervalGameMinutes:G}게임분 = {waitSec:F1}시뮬초 · 틱 {step:G}초");
            report.AppendLine();

            int fails = 0;
            void Check(string what, bool ok, string got)
            {
                if (!ok) fails++;
                report.AppendLine($"  {(ok ? "✔" : "✘")} {what} — {got}");
            }

            // ── 1. 대기 첫 프레임 명령 → −대기 길이 ──
            {
                var grid = NewGrid(config, 1);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                Check("시작 직후 명령 없음(NaN)", !mission.HasFirstCommand,
                      $"HasFirstCommand {mission.HasFirstCommand}");
                mission.NoteCommand();
                float expect = -waitSec * toGameMin;
                Check("대기 첫 프레임 명령 = −대기 길이",
                      mission.HasFirstCommand && Mathf.Abs(mission.FirstCommandGameMinutes - expect) < 0.001f,
                      $"{mission.FirstCommandGameMinutes:F2}분 (기대 {expect:F2})");
            }

            // ── 2~4. 대기 도중 명령 · 발화를 넘어 남는가 · 두 번째 명령이 안 덮는가 ──
            {
                var grid = NewGrid(config, 1);
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                var units = new Units.UnitManager(grid, config);
                float ticked = 0f;
                for (int i = 0; i < 10; i++) { grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station); ticked += step; }
                Check("10틱 뒤에도 대기 단계", mission.Phase == Game.MissionPhase.Standby, $"{mission.Phase}");
                mission.NoteCommand();
                float expect = (ticked - waitSec) * toGameMin;
                float first = mission.FirstCommandGameMinutes;
                Check("대기 도중 명령 = (경과 − 대기)의 음수",
                      first < 0f && Mathf.Abs(first - expect) < 0.001f, $"{first:F2}분 (기대 {expect:F2})");

                int guard = 0;
                while (mission.Phase == Game.MissionPhase.Standby && guard++ < 2000)
                { grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station); }
                Check("발화했다", mission.Phase == Game.MissionPhase.Active, $"{mission.Phase} · {guard}틱");
                Check("발화 뒤에도 발화 전 값이 남는다", mission.FirstCommandGameMinutes == first,
                      $"{mission.FirstCommandGameMinutes:F2}분");

                for (int i = 0; i < 30; i++) { grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station); }
                mission.NoteCommand();
                Check("발화 뒤 두 번째 명령이 첫 값을 안 덮는다", mission.FirstCommandGameMinutes == first,
                      $"{mission.FirstCommandGameMinutes:F2}분 (경과 {mission.ElapsedGameMinutes:F2})");

                // ── 5. 다음 판 진입 → NaN · 발화 뒤 명령은 양수 ──
                mission.BeginNextFire();
                grid.ResetForNextFire();
                units = new Units.UnitManager(grid, config);
                Check("다음 판 진입에서 NaN으로 돌아간다", !mission.HasFirstCommand,
                      $"HasFirstCommand {mission.HasFirstCommand}");
                guard = 0;
                while (mission.Phase == Game.MissionPhase.Standby && guard++ < 2000)
                { grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station); }
                for (int i = 0; i < 25; i++) { grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station); }
                bool activeNow = mission.Phase == Game.MissionPhase.Active;
                mission.NoteCommand();
                Check("둘째 판 발화 뒤 명령은 양수 = 경과", activeNow
                      && mission.FirstCommandGameMinutes > 0f
                      && Mathf.Abs(mission.FirstCommandGameMinutes - mission.ElapsedGameMinutes) < 0.001f,
                      $"{mission.FirstCommandGameMinutes:F2}분 (경과 {mission.ElapsedGameMinutes:F2} · {mission.Phase})");
            }

            report.AppendLine();
            report.AppendLine(fails == 0 ? "  전부 통과." : $"  ✘ {fails}개 어긋남.");
            report.AppendLine("  옛 로그(docs/human_play/Editor_20260917.log)는 [명령] 줄에 시각이 없어 값은 못 내고 부호만 낸다 —");
            report.AppendLine("  둘째 세션 미션 1(2322 < 발화 2354) · 미션 2(2548 · 2560 < 발화 2592)는 이 계기로 음수, 미션 3은 발화 뒤 첫 프레임(0.0)이라 양수 그대로.");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// <b>유닛 실효 속도 표</b> — 소방차(오프로드 · 도로 · 대각) · 대원 · 불도저 · 항공기 4종을
        /// 실제로 움직여 셀/게임분으로 잰다. 사람의 관찰 「소방차가 너무 빠르다 · 항공기 효과가
        /// 안 느껴진다」(2026-09-17)에 답하는 자다. 항공기 속도는 코드에 기종 구분이 없다
        /// (<c>Aircraft.SpeedOf</c> = <c>aircraftSpeedCellsPerSecond</c> 하나) — 네 기종을 다 재어
        /// 그것을 숫자로 보인다. 화면 px/s는 일반 줌(화면 세로 48셀 · 1080p → 22.5px/셀)과
        /// 최대 확대(6셀 → 180px/셀) 둘, 1배속 기준(1시뮬초 = 실시간 1초).
        ///
        /// 오프로드·대각·항공기는 측정 격자(단일 연료 평지 · 도로 0)에서, 도로는 실제 지도
        /// (시드 555)의 가장 긴 가로 도로 구간에서 잰다 — 직선 이동은 현재 셀 배율을 읽으므로
        /// 구간 전부가 도로여야 25셀/초가 실현된다. 대원·불도저는 같은 <c>MoveToward</c>를
        /// 지나는 상수라 같은 방식으로 한 번씩 잰다. 옛 「Probe Unit Speeds」(<c>RunSpeedTableProbe</c>)는
        /// 애셋값을 환산만 하는 표다 — 이쪽은 유닛을 실제로 움직인다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Unit Speeds (measured)")]
        public static void RunMeasuredUnitSpeedProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;   // 게임분 / 시뮬초
            float cellM = config.CellSizeMeters;
            var report = new StringBuilder();
            report.AppendLine("[유닛 속도] 실제 이동으로 잰 실효 속도 · 1배속 실시간 = 시뮬초 · " +
                              $"시간 배율 {config.FireTimeScale:G} · 셀 {cellM:G}m · 틱 {step:G}초");
            report.AppendLine($"  애셋 — 소방차 {config.TruckSpeedCellsPerSecond:G}셀/초 · 도로 배율 {config.RoadSpeedMultiplier:G} · " +
                              $"대원 {config.CrewSpeedCellsPerSecond:G} · 불도저 {config.DozerSpeedCellsPerSecond:G}(도로 배율 {config.DozerRoadSpeedMultiplier:G}) · " +
                              $"항공기 공통 {config.AircraftSpeedCellsPerSecond:G} · 기종별 경 {config.AircraftSpeedFor(Units.AircraftKind.LightHeli):G} · " +
                              $"중 {config.AircraftSpeedFor(Units.AircraftKind.MediumHeli):G} · SEAT {config.AircraftSpeedFor(Units.AircraftKind.Seat):G} · " +
                              $"LAT {config.AircraftSpeedFor(Units.AircraftKind.Lat):G} · 유닛 속도 배율 {config.UnitSpeedScale:G}");
            // DescribeBalance가 실제로 찍는 줄 — 「적용값 확인은 DescribeBalance」 규칙. 항공 줄만 뽑는다.
            foreach (string line in config.DescribeBalance().Split('\n'))
                if (line.Contains("속도 공통")) report.AppendLine("  DescribeBalance: " + line.Trim());
            report.AppendLine();

            var rows = new List<(string name, float cells, float sec)>();

            // 시뮬 초를 세며 목표에 닿을 때까지 돌린다. 값은 <b>닿기 한 틱 전</b>까지의 이동 거리와
            // 시간이다 — 마지막 틱은 남은 거리만큼만 가서 붙으므로(MoveToward의 snap) 그 틱을 넣으면
            // 속도가 한 틱분 작게 나온다. 시작 자리는 유닛의 실제 위치(생성 오프셋 포함)에서 읽는다.
            // 닿지 않으면 시간 -1.
            (float cells, float sec) RunUntil(FireGrid grid, Units.UnitManager units, System.Func<Vector2> pos, Vector2 goal, float limit)
            {
                Vector2 p0 = pos();
                float t = 0f, tPrev = 0f; Vector2 prev = p0;
                while (t < limit)
                {
                    grid.Tick(step); units.Tick(step, grid); t += step;
                    if (Vector2.Distance(pos(), goal) < 0.6f)
                        return tPrev > 0f ? (Vector2.Distance(prev, p0), tPrev) : (Vector2.Distance(pos(), p0), t);
                    tPrev = t; prev = pos();
                }
                return (0f, -1f);
            }

            Vector2 Center(Vector2Int c) => new Vector2(c.x + 0.5f, c.y + 0.5f);

            // ── 1. 측정 격자 — 오프로드 직선 · 대각 · 대원 · 불도저 · 항공기 4종 ──
            {
                var grid = NewMeasurementGrid(config);
                var units = new Units.UnitManager(grid, config);
                var start = new Vector2Int(20, 100);
                var goalStraight = new Vector2Int(120, 100);
                var goalDiag = new Vector2Int(120, 200 - 1);   // (100, 99) 대각 — 140.7셀

                var truck = units.Trucks[0];
                truck.TeleportForTest(Center(start));
                truck.OrderMove(goalStraight, null, 0f);
                var m1 = RunUntil(grid, units, () => truck.Position, Center(goalStraight), 300f);
                rows.Add(("소방차 오프로드 직선", m1.cells, m1.sec));

                truck.TeleportForTest(Center(start));
                truck.OrderMove(goalDiag, null, 0f);
                var m2 = RunUntil(grid, units, () => truck.Position, Center(goalDiag), 300f);
                rows.Add(("소방차 오프로드 대각", m2.cells, m2.sec));

                if (units.Crews.Count > 0)
                {
                    var crew = units.Crews[0];
                    crew.Position = Center(start);
                    crew.OrderMove(goalStraight);
                    var mc = RunUntil(grid, units, () => crew.Position, Center(goalStraight), 1200f);
                    rows.Add(("대원 분대 도보", mc.cells, mc.sec));
                }

                foreach (Units.AircraftKind kind in new[] { Units.AircraftKind.LightHeli, Units.AircraftKind.MediumHeli,
                                                             Units.AircraftKind.Seat, Units.AircraftKind.Lat })
                {
                    units.SpawnAircraftForTest(kind, 1, Center(start));
                    var craft = units.Aircraft[units.Aircraft.Count - 1];
                    if (craft.UsesLine)
                        craft.OrderLine(new List<Vector2Int> { goalStraight, new Vector2Int(121, 100), new Vector2Int(122, 100) });
                    else
                        craft.OrderDrop(goalStraight);
                    var ma = RunUntil(grid, units, () => craft.Position, Center(goalStraight), 300f);
                    rows.Add(($"{craft.Name}", ma.cells, ma.sec));
                }

                // ── 선 살포 속도 — 선 60칸을 긋는 동안 적재가 주는 속도로 잰다(칸당 정해진 양) ──
                // 틱당 한 칸이던 옛 코드는 어느 비행 속도에서도 10칸/초였다. 고친 뒤는 비행 속도와 같아야 한다.
                foreach (Units.AircraftKind kind in new[] { Units.AircraftKind.Seat, Units.AircraftKind.Lat })
                {
                    var lineGrid = NewMeasurementGrid(config);
                    var lineUnits = new Units.UnitManager(lineGrid, config);
                    var lineStart = new Vector2Int(20, 60);
                    lineUnits.SpawnAircraftForTest(kind, 1, Center(lineStart));
                    var craft = lineUnits.Aircraft[lineUnits.Aircraft.Count - 1];
                    var line = new List<Vector2Int>();
                    for (int x = 40; x < 100; x++) line.Add(new Vector2Int(x, 60));   // 60칸 · 적재로 다 긋는다(SEAT 3,000L ÷ 셀당 30L · LAT 15,000 ÷ 250)
                    craft.OrderLine(line);
                    float perCell = kind == Units.AircraftKind.Seat ? config.RetardantLitresPerCell : config.LatLitresPerCell;
                    float load0 = craft.Load, tFirst = -1f, tLast = -1f, t = 0f, lastLoad = craft.Load;
                    while (t < 300f)
                    {
                        lineGrid.Tick(step); lineUnits.Tick(step, lineGrid); t += step;
                        if (craft.Load < lastLoad) { if (tFirst < 0f) tFirst = t - step; tLast = t; lastLoad = craft.Load; }
                        if (craft.Activity == Units.AircraftActivity.Returning || craft.Activity == Units.AircraftActivity.Idle) break;
                    }
                    float cellsDone = (load0 - craft.Load) / perCell;
                    float dur = tLast - tFirst;
                    rows.Add(($"{craft.Name} 선 살포", cellsDone, dur > 0f ? dur : -1f));
                }
            }

            // ── 2. 실제 지도 — 가장 긴 가로 도로 구간에서 소방차 직선 ──
            {
                var grid = NewGrid(config, 1);
                int bestY = -1, bestX0 = 0, bestLen = 0;
                for (int y = 0; y < grid.Height; y++)
                {
                    int run = 0;
                    for (int x = 0; x <= grid.Width; x++)
                    {
                        bool road = x < grid.Width && grid.IsRoad(x, y);
                        if (road) { run++; continue; }
                        if (run > bestLen) { bestLen = run; bestY = y; bestX0 = x - run; }
                        run = 0;
                    }
                }
                report.AppendLine($"  도로 구간 — y={bestY} · x {bestX0}~{bestX0 + bestLen - 1} · {bestLen}셀 (시드 {LargeFireSeeds[0]} 지도)");
                if (bestLen >= 20)
                {
                    var units = new Units.UnitManager(grid, config);
                    var truck = units.Trucks[0];
                    var a = new Vector2Int(bestX0 + 1, bestY);
                    var b = new Vector2Int(bestX0 + bestLen - 2, bestY);
                    truck.TeleportForTest(Center(a));
                    truck.OrderMove(b, null, 0f);
                    var mr = RunUntil(grid, units, () => truck.Position, Center(b), 300f);
                    rows.Add(("소방차 도로 직선", mr.cells, mr.sec));

                    // 같은 구간을 도로 A* 경로로 — FollowRoute(진입 셀 배율)도 같은 값이어야 한다
                    truck.TeleportForTest(Center(a));
                    var route = new Units.RoadPathfinder(grid).FindPath(grid, config, a, b);
                    truck.OrderMove(b, route, 0f);
                    var mr2 = RunUntil(grid, units, () => truck.Position, Center(b), 300f);
                    rows.Add(("소방차 도로 A* 경로", mr2.cells, mr2.sec));
                }
            }

            // ── 표 ──
            const float pxNormal = 1080f / 48f, pxMax = 1080f / 6f;
            report.AppendLine();
            report.AppendLine("  유닛                    거리(셀)  시간(초)  셀/초   셀/게임분   m/게임분   게임시간 km/h   화면 px/s 48셀 / 6셀");
            float truckRoad = -1f, truckOff = -1f, air = -1f;
            foreach (var r in rows)
            {
                if (r.sec <= 0f)
                {
                    report.AppendLine($"  {r.name,-22}  {r.cells,8:F1}   ✘ 못 닿음");
                    continue;
                }
                float cps = r.cells / r.sec;
                float cpg = cps / toGameMin;
                float mpg = cpg * cellM;
                float kmh = mpg * 60f / 1000f;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-22}  {1,8:F1}  {2,8:F1}  {3,6:F2}  {4,9:F1}  {5,9:F0}  {6,13:F1}  {7,9:F0} / {8,5:F0}",
                    r.name, r.cells, r.sec, cps, cpg, mpg, kmh, cps * pxNormal, cps * pxMax));
                if (r.name == "소방차 도로 직선") truckRoad = cps;
                if (r.name == "소방차 오프로드 직선") truckOff = cps;
                if (air < 0f && (r.name.StartsWith("경헬") || r.name.StartsWith("Light"))) air = cps;
            }
            report.AppendLine();
            if (truckRoad > 0f && air > 0f)
                report.AppendLine($"  비 — 항공기 ÷ 소방차(도로) {air / truckRoad:F2} · 항공기 ÷ 소방차(오프로드) {air / truckOff:F2}. " +
                                  "참고(실제 · 자릿수만): 소방차 도로 60~80 km/h · 오프로드 20~30 · 헬기 200~250 · SEAT 250~300 · LAT 500~650.");
            report.AppendLine("  「선 살포」 행 = 선 60칸을 긋는 속도(칸/초). 고치기 전(틱당 한 칸)은 비행 속도와 무관하게 10이었다.");
            report.AppendLine($"  불도저는 표준 편성에 없어 안 쟀다 — 같은 MoveToward를 지나는 상수 {config.DozerSpeedCellsPerSecond:G}셀/초(도로 ×{config.DozerRoadSpeedMultiplier:G}) = " +
                              $"{config.DozerSpeedCellsPerSecond / toGameMin:F1}셀/게임분(도로 {config.DozerSpeedCellsPerSecond * config.DozerRoadSpeedMultiplier / toGameMin:F1}).");
            report.AppendLine("  게임시간 km/h = 셀/게임분 × 셀 크기 × 60 ÷ 1000. 화면 px/s는 1배속(1시뮬초 = 실시간 1초) 기준.");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 방치 그림자(<see cref="NeglectShadow"/>)가 게임 정산에서 쓰는 자를 실제로 내는가 · 얼마나 걸리나 · 캐시가 도나.
        /// 시드 555 · 미션 5 판 하나를 표준 편성 즉시로 돌리고 정산의 <c>RevenueTimeScaleMinutes</c> · <c>RevenueTimeFactor</c>를
        /// 읽는다. 같은 판을 한 번 더 돌려 캐시 적중(벽시계 ~0)을 본다. 비교 기준은 <c>Probe Revenue Time Scale</c>의
        /// 시드 555 미션 5 줄(방치 곡선 T20) — 그쪽은 유닛이 있는 방치 판(소방서 옆 자동 살수 포함)이라 자리 하나까지 같을 이유는 없고
        /// 자릿수가 같아야 한다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Neglect Shadow")]
        public static void RunNeglectShadowProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[방치 그림자] ShopCatalog.asset이 없다."); return; }
            var report = new StringBuilder();
            report.AppendLine("[방치 그림자] 시드 555 · 미션 5 · 표준 편성 즉시 · 비화 끔 — 정산의 자 · 벽시계 · 캐시");
            for (int pass = 0; pass < 2; pass++)
            {
                SimConfig config = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);
                if (config == null) return;
                report.AppendLine($"  비율 {config.RevenueTimeScaleFraction:G} · 판 제한 {LimitLabel()}");
                var grid = NewGrid(config, 5);
                var units = new Units.UnitManager(grid, config, SeasonFleet.ProfileFor(catalog, 5));
                var mission = new Game.Mission(config, LargeFireSeeds[0]);
                AdvanceMissionTo(mission, config, 5);
                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;
                float nextTruck = 0f, nextAir = 0f; int flank = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double ignitedAt = -1.0;
                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step); units.Tick(step, grid); mission.Tick(step, grid, units, units.Station);
                    if (mission.Phase == Game.MissionPhase.Active && ignitedAt < 0.0) ignitedAt = sw.Elapsed.TotalSeconds;
                    if (mission.Phase == Game.MissionPhase.Report) break;
                    if (mission.Phase != Game.MissionPhase.Active) continue;
                    EvacuateEndangered(grid, units, config, EvacFastMargin);
                    if (mission.ElapsedGameMinutes >= nextTruck) { nextTruck = mission.ElapsedGameMinutes + 10f; DispatchTrucksPersistent(grid, units, config); }
                    if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir) { nextAir = mission.ElapsedGameMinutes + 5f; OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank); }
                }
                Game.MissionScore s = mission.Score;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0}번째 — 자 {1:F0}분({2}) · 통제 {3:F1}분 · 계수 {4:F3} · NetTotal {5:N0} · 그림자 벽시계 {6:F1}초 · 캐시 {7}개 · 판 전체 {8:F1}초",
                    pass + 1, s.RevenueTimeScaleMinutes, mission.RevenueTimeScaleFromShadow ? "방치 그림자" : "판 제한",
                    s.ControlGameMinutes, s.RevenueTimeFactor, s.NetTotal, mission.RevenueShadowWallSeconds,
                    NeglectShadow.CacheCount, sw.Elapsed.TotalSeconds));
            }
            report.AppendLine("  두 줄의 자·계수·NetTotal이 같고 2번째 벽시계가 ~0이면 캐시가 돈다. Probe Revenue Time Scale의 시드 555 m5 T20과 자릿수를 댄다.");
            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 항공 없음(미션 1 편성). 유예 시계만 본다.
        /// </remarks>
        /// <summary>
        /// 정산 유예가 실제로 흐르고 제때 만료되는가.
        ///
        /// <b>판 결과 A/B로는 이걸 못 잡는다.</b> 유예는 점수가 확정된 뒤에 흐르므로
        /// 결과가 안 바뀌는 것이 정상이고, 그래서 "안 바뀌었다"는 유예가 도는지
        /// 안 도는지를 구별하지 못한다 — <b>유예를 통째로 빼먹어도 같은 표가 나온다.</b>
        /// 여기서는 단계 기계를 직접 돌려 <c>GraceExpired</c>가 켜지는 시각을 잰다.
        ///
        /// 러너가 하는 일(격자 초기화·유닛 재배치)까지 흉내 내서 두 판을 이어 본다.
        /// 이어지지 않으면 무한 화재가 성립하지 않는다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Report Grace")]
        public static void RunReportGraceProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[정산 유예] 시계가 흐르고 제때 만료되는가");
            report.AppendLine($"  적용값 {config.ReportGraceSeconds:F0}시뮬초 " +
                              $"= 게임 {config.ReportGraceGameMinutes:F1}분 " +
                              $"(1배속 기준 실시간 {config.ReportGraceSeconds:F0}초)");
            report.AppendLine();

            var grid = NewGrid(config);
            var mission = new Game.Mission(config, LargeFireSeeds[0]);
            var units = new Units.UnitManager(grid, config);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 120f) / toGameMin;

            float reachedReport = -1f, expiredAt = -1f;
            bool sawFalseBeforeExpiry = false, dispatched = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (!dispatched && mission.Phase == Game.MissionPhase.Active
                    && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (mission.Phase != Game.MissionPhase.Report) continue;

                if (reachedReport < 0f) reachedReport = t;

                // 만료 전에 false를 한 번은 봐야 한다. 처음부터 true면
                // 시계가 아니라 상수를 읽고 있는 것이다.
                if (!mission.GraceExpired) { sawFalseBeforeExpiry = true; continue; }

                expiredAt = t;
                break;
            }

            report.AppendLine("── 1. 유예가 흐르는가 ──");

            if (reachedReport < 0f)
            {
                report.AppendLine("  정산에 못 닿았다 — 여기서 멈춘다.");
                Debug.Log(report.ToString());
                return;
            }

            float held = expiredAt - reachedReport;

            report.AppendLine($"  정산 진입 {reachedReport:F1}시뮬초 " +
                              $"(게임 {reachedReport * toGameMin:F1}분)");
            report.AppendLine($"  만료      {expiredAt:F1}시뮬초 — 정산에 머문 시간 {held:F1}초");
            report.AppendLine($"  기대값 {config.ReportGraceSeconds:F1}초 · 오차 " +
                              $"{Mathf.Abs(held - config.ReportGraceSeconds):F2}초 " +
                              (Mathf.Abs(held - config.ReportGraceSeconds) <= step * 2f
                                   ? "(맞다)" : "  ← 어긋난다"));
            report.AppendLine($"  만료 전에 false를 봤나 — {sawFalseBeforeExpiry} " +
                              (sawFalseBeforeExpiry ? "(시계를 읽고 있다)"
                                                    : "  ← 상수를 읽고 있다"));

            // ── 2. 러너가 하는 일을 흉내 내 다음 판으로 넘어간다 ────
            report.AppendLine();
            report.AppendLine("── 2. 유예가 끝난 뒤 다음 판이 붙는가 ──");

            int missionBefore = mission.MissionIndex;

            mission.BeginNextFire();
            grid.ResetForNextFire();
            units = new Units.UnitManager(grid, config);

            report.AppendLine($"  미션 번호 {missionBefore} → {mission.MissionIndex}");
            report.AppendLine($"  단계 {mission.Phase} · 연소 셀 {grid.BurningCount} · " +
                              $"진화 셀 {grid.SuppressedCount}");

            // 새 판이 실제로 불이 나는지까지 본다. 안 나면 무한 화재가 안 된다.
            bool ignitedAgain = false;

            for (float t = 0f; t < 600f; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (grid.BurningCount <= 0) continue;
                ignitedAgain = true;
                report.AppendLine($"  다음 불 착화 {t:F1}시뮬초 " +
                                  $"(게임 {t * toGameMin:F1}분) · 단계 {mission.Phase}");
                break;
            }

            if (!ignitedAgain)
                report.AppendLine("  <b>다음 불이 안 붙었다 — 무한 화재가 끊긴다.</b>");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 건물이 가장 빽빽한 자리를 찾는다. 비화재 계절에 어디를 지킬지의 기준이다.
        ///
        /// 불이 어디서 날지 모르는 상태에서 긋는 선이므로 "불 앞"을 못 쓴다.
        /// 대신 <b>고정된 것</b>을 기준 삼는다 — 건물은 지도 생성 때 정해지고
        /// 판이 바뀌어도 그 자리다.
        /// </summary>
        private static bool TryFindAssetCluster(FireGrid grid, out Vector2Int centre)
        {
            const int Window = 12;   // 이 반경 안의 건물 수로 밀도를 잰다

            centre = default;
            int best = 0;

            // 성기게 훑는다. 4셀 간격이면 창 크기(12)보다 촘촘해 봉우리를 안 놓친다.
            for (int y = Window; y < grid.Height - Window; y += 4)
            {
                for (int x = Window; x < grid.Width - Window; x += 4)
                {
                    int count = 0;

                    for (int dy = -Window; dy <= Window; dy += 2)
                    {
                        for (int dx = -Window; dx <= Window; dx += 2)
                        {
                            FuelType fuel = grid.GetCell(x + dx, y + dy).fuel;
                            if (fuel != null && fuel.LossPenaltyMultiplier > 1f) count++;
                        }
                    }

                    if (count <= best) continue;

                    best = count;
                    centre = new Vector2Int(x, y);
                }
            }

            return best > 0;
        }

        /// <summary>
        /// 자산 둘레에 방화선 고리를 두른다. <b>이것이 비화재 계절의 정책이다.</b>
        ///
        /// ── 왜 고리인가 ─────────────────────────────────────────
        /// 고정익 선 정책과 정반대의 제약에서 나왔다. 그쪽은 <b>불이 이미 있고</b>
        /// 화두 앞에 그으면 됐다. 여기는 불이 아직 없다 — 어디서 날지 모른다.
        /// 그래서 불을 기준으로 못 잡고 <b>지도에 고정된 것</b>을 기준으로 잡는다.
        /// 격자에서 "지킬 것"은 건물 연료(LossPenaltyMultiplier &gt; 1)뿐이다.
        ///
        /// 고리는 안쪽을 바깥 불에서 지키고, 안에서 난 불도 가둔다. 방향을
        /// 안 고르므로 바람이 바뀌어도 성립한다 — 계절 단위로 서 있을 선에는
        /// 이 성질이 필요하다.
        ///
        /// ── 안 고른 대안 ────────────────────────────────────────
        ///   (B) 바람 위쪽 반원만 — 같은 보호를 절반 값에 얻는다. 다만 바람이
        ///       계절 안에서 바뀌면(cool change는 미구현이지만 계획에 있다)
        ///       뚫린 쪽으로 들어온다. <b>가장 유력한 두 번째 후보다.</b>
        ///   (C) 지도를 가로지르는 한 줄 — 발화점이 선 아래쪽이면 통째로 헛일이라
        ///       시드마다 0 아니면 전부가 되어 A/B 잡음이 커진다.
        ///   (D) 소방서 둘레 — 지킬 값이 점수에 안 들어 있다(기지는 소실 대상이
        ///       아니다). 재는 대상이 안 된다.
        /// </summary>
        /// <param name="budgetCells">깎을 셀 수. 비화재 계절에 할 수 있는 일의 양이다.</param>
        private static int CutAssetRing(FireGrid grid, int budgetCells)
        {
            if (budgetCells <= 0) return 0;
            if (!TryFindAssetCluster(grid, out Vector2Int centre)) return 0;

            // 폭 3짜리 고리의 둘레가 예산에 맞도록 반지름을 정한다.
            //   깎는 셀 수 ≈ 2πr × 3  →  r ≈ 예산 / (6π)
            int radius = Mathf.Max(6, Mathf.RoundToInt(budgetCells / (6f * Mathf.PI)));

            int cut = 0;
            int steps = Mathf.Max(16, Mathf.CeilToInt(2f * Mathf.PI * radius));

            for (int i = 0; i < steps; i++)
            {
                float angle = i / (float)steps * 2f * Mathf.PI;
                var offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

                int x = centre.x + Mathf.RoundToInt(offset.x * radius);
                int y = centre.y + Mathf.RoundToInt(offset.y * radius);

                if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;

                // 폭은 고리의 접선 방향으로 낸다. 지름 방향으로 내면 고리가
                // 두꺼워지는 게 아니라 살이 안쪽으로 파고든다.
                var tangent = new Vector2(-offset.y, offset.x);
                cut += grid.BuildFirebreak(x, y, 3, tangent);
            }

            return cut;
        }

        /// <summary>
        /// 위험한 유닛을 뺀다. <b>이것이 벤치의 이탈 정책이다.</b>
        ///
        /// 벤치는 여태 <c>OrderEmergencyRetreat</c>를 <b>한 번도 안 불렀다.</b>
        /// 게임에는 자동 후퇴가 없고(일부러 없앴다) 긴급 이탈이 유일한 대피
        /// 수단인데, 그것이 플레이어 입력이라 벤치 경로에 없었다.
        /// 그래서 지금까지의 순직 숫자는 <b>"아무도 안 뺐을 때의 상한"</b>이지
        /// 플레이 예측이 아니다.
        ///
        /// ── 기준: 사상까지 남은 시간 ────────────────────────────
        /// <c>Unit.SecondsToCasualty</c>가 이미 <c>(100 − 위험도) ÷ 초당 상승</c>을
        /// 계산해 두고 있다(HUD가 "탈출 여유 N초"로 쓴다). 벤치만 안 읽었다.
        /// 그 값이 <see cref="EvacSecondsMargin"/>보다 작으면 뺀다.
        ///
        /// ── 안 고른 대안 ────────────────────────────────────────
        ///   (A) 위험도 ≥ 80(긴급)에서 뺀다 — HUD가 "즉시 대피"라고 쓰는 선이다.
        ///       그런데 상승이 초당 8까지 가므로 80에서 100까지 2.5초다.
        ///       후퇴를 시작해도 못 빠져나온다. <b>임계가 상승 속도를 안 본다.</b>
        ///   (B) 위험도 ≥ 50(위험)에서 뺀다 — 여유는 생기지만 상승이 느린 유닛도
        ///       같이 빠진다. 위험도 60에 초당 0.5면 80초가 남았는데 뺄 이유가 없다.
        ///   (C) 채택 — 남은 시간으로 본다. 두 경우를 다 가른다.
        ///
        /// ── 여유 15초의 근거 ────────────────────────────────────
        /// 후퇴 속도 배율이 1.8이고 위험 구역을 벗어나면 위험도가 초당 12씩
        /// 떨어진다(<c>unitDangerFallPerSecond</c>). 15초면 대원이 몇 셀을
        /// 벗어나 하강으로 돌아설 수 있다. 상승 상한이 초당 8이므로
        /// 15초는 위험도 <b>120만큼</b>의 여유이고, 최악에서도 한 번은 늦지 않다.
        ///
        /// ── 뺀 뒤에 다시 보내는가 ──────────────────────────────
        /// 따로 복귀 명령을 안 준다. <c>DispatchTrucksPersistent</c>가 10게임분마다
        /// 다시 명령하므로 그것이 자연스러운 재투입이자 쿨다운이다.
        /// 사람이 뺐다가 다시 붙이는 것과 같은 결이고, 벤치에 새 정책을
        /// 하나 더 만들지 않아도 된다.
        /// </summary>
        private static int EvacuateEndangered(FireGrid grid, Units.UnitManager units,
                                              SimConfig config, float marginSeconds)
        {
            int pulled = 0;

            foreach (Units.Unit unit in units.Units)
            {
                if (unit.Lost) continue;
                if (unit.SecondsToCasualty >= marginSeconds) continue;

                // 이미 빠지는 중이면 다시 명령하지 않는다. 명령이 겹치면
                // 목표가 매 틱 다시 잡혀 제자리걸음을 한다.
                if (unit.LevelOf(config) == Units.DangerLevel.Safe) continue;

                units.SelectOnly(unit);
                units.OrderEmergencyRetreat(grid);
                pulled++;
            }

            units.SelectOnly(null);
            return pulled;
        }

        /// <summary>
        /// 그 판에 <b>실제로 적용된</b> 핵심 설정을 표 머리에 찍는다.
        ///
        /// <b>왜 필요한가.</b> 실행 커버리지는 "경로가 도는가"를 본다.
        /// 그런데 <c>lostCellPenalty</c> 0처럼 <b>경로는 도는데 곱해지는 값이
        /// 0</b>인 경우가 있고, 그건 커버리지의 사각지대다. 실제로 이번 세션에
        /// 벤치 14곳이 소실 감점 0으로 돌았고 아무 계기도 안 걸렸다.
        ///
        /// <b>벤치가 넘긴 인자가 아니라 config에서 읽는다.</b> 애셋이 코드
        /// 기본값을 덮는 함정이 이 프로젝트에 네 번 있었다 — 인자를 찍으면
        /// "무엇을 시키려 했나"이지 "무엇이 적용됐나"가 아니다.
        ///
        /// <b>기본과 다른 값은 표시한다.</b> 기준은 <c>SimConfig.asset</c>이다.
        /// <c>penalty:false</c> 같은 것이 표 머리에서 바로 보였어야 한다.
        /// </summary>
        /// <param name="benchNote">
        /// config에 없는 것 — 편성·이탈 정책처럼 벤치가 정하는 조건.
        /// </param>
        private static string DescribeSettings(ScoreParts.Settings applied,
                                              string benchNote = null)
        {
            if (!applied.captured)
                return "  [설정] 이 벤치는 RunMissionWith를 안 지난다 — 설정 머리가 없다.\n";

            var baseline = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);

            var sb = new StringBuilder();
            sb.AppendLine("  [설정] 그 판에 실제로 적용된 값 — ⚠는 애셋 기본과 다르다");

            void Row(string name, float applied, float assetValue, string unit = "")
            {
                bool differs = baseline != null && Mathf.Abs(applied - assetValue) > 0.0001f;

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {0} {1,-16} {2,10:G}{3}{4}",
                    differs ? "⚠" : " ", name, applied, unit,
                    differs ? $"   (애셋 {assetValue:G})" : ""));
            }

            void Flag(string name, bool applied, bool assetValue)
            {
                bool differs = baseline != null && applied != assetValue;

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {0} {1,-16} {2,10}{3}",
                    differs ? "⚠" : " ", name, applied ? "켬" : "끔",
                    differs ? $"   (애셋 {(assetValue ? "켬" : "끔")})" : ""));
            }

            Row("소실 감점 단가", applied.lostCellPenalty,
                baseline != null ? baseline.LostCellPenalty : 0f);
            Row("상한 비율", applied.capFraction,
                baseline != null ? baseline.LostPenaltyCapFraction : 0f);
            Row("수익 배율", applied.revenueMultiplier,
                baseline != null ? baseline.IgnitionRevenueMultiplier : 0f);
            Row("마을 감점 배율", applied.assetLossScale,
                baseline != null ? baseline.AssetLossScale : 0f);
            Row("순직 감점", applied.crewDeathPenalty,
                baseline != null ? baseline.CrewDeathPenalty : 0f, "/명");
            Row("차량 감점", applied.truckLossPenalty,
                baseline != null ? baseline.TruckLossPenalty : 0f, "/대");
            Flag("비화", applied.spotEnabled,
                 baseline == null || baseline.SpotFireEnabled);
            Row("판 제한", applied.missionLimitHours,
                baseline != null ? baseline.MissionLimitGameHours : 0f, "게임시간");
            Row("정산 유예", applied.graceSeconds,
                baseline != null ? baseline.ReportGraceSeconds : 0f, "시뮬초");
            Row("시간 배율", applied.timeScale,
                baseline != null ? baseline.FireTimeScale : 0f);
            Row("지형 과장", applied.terrainExaggeration,
                baseline != null ? baseline.TerrainExaggeration : 0f, "배");
            Row("유닛 속도 배율", applied.unitSpeedScale, 1f);
            Row("대원 자리보호 배율", applied.groundShelterMultiplier,
                baseline != null ? baseline.CrewGroundShelterMultiplier : 0f);

            // 계획 보존은 숫자보다 켬/꺼짐이 먼저 읽혀야 한다. 0을 그냥 찍으면
            // 다른 0(감점 단가 0 같은 것)과 구별이 안 된다.
            {
                float assetHold = baseline != null ? baseline.CrewPlanHoldSeconds : 0f;
                bool differs = baseline != null
                               && Mathf.Abs(applied.crewPlanHoldSeconds - assetHold) > 0.0001f;

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {0} {1,-16} {2,10}{3}",
                    differs ? "⚠" : " ", "계획 보존(여름)",
                    applied.crewPlanHoldSeconds > 0f
                        ? $"{applied.crewPlanHoldSeconds:G}시뮬초" : "꺼짐",
                    differs
                        ? $"   (애셋 {(assetHold > 0f ? assetHold.ToString("G") + "시뮬초" : "꺼짐")})"
                        : ""));

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-16} {1,10}",
                    "계획 보존(겨울)",
                    applied.crewPlanHoldSecondsOffSeason > 0f
                        ? $"{applied.crewPlanHoldSecondsOffSeason:G}시뮬초" : "꺼짐"));
            }

            Row("여름 창", applied.summerGameMinutes,
                baseline != null ? baseline.SummerGameMinutes : 0f, "게임분");
            Row("겨울 길이", applied.winterGameMinutes,
                baseline != null ? baseline.WinterGameMinutes : 0f, "게임분");
            Row("대원 폭(여름)", applied.crewFirebreakWidth,
                baseline != null ? baseline.CrewFirebreakWidthCells : 0f, "셀");
            Row("대원 폭(겨울)", applied.crewFirebreakWidthOffSeason,
                baseline != null ? baseline.CrewFirebreakWidthCellsOffSeason : 0f, "셀");

            if (applied.missionNumber > 0)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-16} {1,10:G}   (미션 {2})",
                    "규모 계수", applied.fireScale, applied.missionNumber));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "      {0,-16} {1,10}건",
                    "동시 발화", applied.simultaneousIgnitions));
            }

            if (!string.IsNullOrEmpty(benchNote))
                sb.AppendLine($"    · 벤치 조건 — {benchNote}");

            if (baseline == null)
                sb.AppendLine("    ⚠ SimConfig.asset을 못 읽어 기본값 비교를 건너뛰었다.");

            return sb.ToString();
        }

        /// <summary>
        /// 적용값을 그대로 담는다. <b>워커 스레드에서 돌아도 안전해야 한다</b> —
        /// config 읽기뿐이고 Unity API를 안 쓴다.
        /// </summary>
        private static ScoreParts.Settings SettingsOf(SimConfig config, int missionNumber)
        {
            int index = Mathf.Max(0, missionNumber - 1);

            return new ScoreParts.Settings
            {
                lostCellPenalty = config.LostCellPenalty,
                capFraction = config.LostPenaltyCapFraction,
                revenueMultiplier = config.IgnitionRevenueMultiplier,
                assetLossScale = config.AssetLossScale,
                crewDeathPenalty = config.CrewDeathPenalty,
                truckLossPenalty = config.TruckLossPenalty,
                missionLimitHours = config.MissionLimitGameHours,
                graceSeconds = config.ReportGraceSeconds,
                timeScale = config.FireTimeScale,
                terrainExaggeration = config.TerrainExaggeration,
                unitSpeedScale = config.UnitSpeedScale,
                groundShelterMultiplier = config.CrewGroundShelterMultiplier,
                crewPlanHoldSeconds = config.CrewPlanHoldSeconds,
                crewPlanHoldSecondsOffSeason = config.CrewPlanHoldSecondsOffSeason,
                summerGameMinutes = config.SummerGameMinutes,
                winterGameMinutes = config.WinterGameMinutes,
                crewFirebreakWidth = config.CrewFirebreakWidthCells,
                crewFirebreakWidthOffSeason = config.CrewFirebreakWidthCellsOffSeason,
                fireScale = config.FireScaleAt(index),
                simultaneousIgnitions = config.SimultaneousIgnitionsAt(index),
                missionNumber = missionNumber,
                spotEnabled = config.SpotFireEnabled,
                captured = true,
            };
        }

        /// <summary>판이 끝난 격자·유닛에서 커버리지를 읽는다. 계기가 대상을 안 건드린다 —
        /// 이미 세어 둔 값을 모으기만 한다.</summary>
        private static ScoreParts.Coverage CoverageOf(FireGrid grid, Units.UnitManager units,
                                                      SimConfig config)
        {
            int seatLat = 0, danger = 0;

            foreach (Units.Aircraft craft in units.Aircraft)
                if (craft.UsesLine) seatLat++;

            foreach (Units.Unit unit in units.Units)
                if (unit.LevelOf(config) != Units.DangerLevel.Safe || unit.Lost) danger++;

            return new ScoreParts.Coverage
            {
                ignitions = grid.TotalIgnitions,
                spotFires = grid.SpotOrigins.Count,
                smouldered = grid.SmoulderedCellsTotal,
                reignitions = grid.ReignitionsTotal,
                retardantCells = grid.RetardantCellsApplied,
                wetBlockCells = grid.WetBlockCellsApplied,
                dozerCellsCut = units.DozerCellsCut,
                crewCellsCut = units.CrewCellsCut,
                crewDangerTicks = units.CrewDangerTicks,
                groundShelterTicks = units.CrewGroundShelterTicks,
                crewPlansSuspended = units.CrewPlansSuspended,
                crewPlansResumed = units.CrewPlansResumed,

                // config가 아니라 <b>실제로 걸린 값</b>을 본다. 계절에 따라
                // 러너가 덮어쓰므로 config만 보면 겨울을 못 본다.
                planHoldOn = units.PlanHoldSeconds > 0f,
                planHoldTicks = units.PlanHoldActiveTicks,
                refillTrips = units.RefillTrips,
                crewBoardings = units.CrewBoardings,
                emergencyRetreats = units.EmergencyRetreats,
                defensiveSeconds = units.DefensiveSpraySeconds,
                frontCellsSeen = grid.ActiveFrontCells,
                dangerUnits = danger,
                aircraft = units.Aircraft.Count,
                seatLat = seatLat,
                dozers = units.Dozers.Count,
                airSorties = SortiesOf(units),
                spotEnabled = config.SpotFireEnabled,
            };
        }

        private static int SortiesOf(Units.UnitManager units)
        {
            int n = 0;
            foreach (Units.Aircraft craft in units.Aircraft) n += craft.Sorties;
            return n;
        }

        /// <summary>
        /// 커버리지 한 줄 요약. <b>모든 벤치가 마지막에 이걸 찍는다.</b>
        ///
        /// 전제가 성립하는데 0인 것만 ✘로 올린다. 전제가 없으면 숫자만 찍는다 —
        /// SEAT 0기인 편성에서 지연제 0은 정상이고, 그걸 문제로 올리면
        /// 경고가 흔해져서 아무도 안 본다.
        /// </summary>
        private static string DescribeCoverage(IReadOnlyList<ScoreParts> runs, SimConfig config,
                                              string benchNote = null)
        {
            if (runs == null || runs.Count == 0) return "  [커버리지] 판이 없다.";

            var total = new ScoreParts.Coverage();
            bool spotEnabled = false, planHoldOn = false;

            foreach (ScoreParts r in runs)
            {
                ScoreParts.Coverage c = r.coverage;
                total.ignitions += c.ignitions;
                total.spotFires += c.spotFires;
                total.smouldered += c.smouldered;
                total.reignitions += c.reignitions;
                total.retardantCells += c.retardantCells;
                total.wetBlockCells += c.wetBlockCells;
                total.dozerCellsCut += c.dozerCellsCut;
                total.crewCellsCut += c.crewCellsCut;
                total.crewDangerTicks += c.crewDangerTicks;
                total.groundShelterTicks += c.groundShelterTicks;
                total.crewPlansSuspended += c.crewPlansSuspended;
                total.crewPlansResumed += c.crewPlansResumed;
                total.planHoldTicks += c.planHoldTicks;
                total.seasonTransitions += c.seasonTransitions;
                total.winterGameMinutes += c.winterGameMinutes;
                total.winterCrewCellsCut += c.winterCrewCellsCut;
                planHoldOn |= c.planHoldOn;
                total.refillTrips += c.refillTrips;
                total.crewBoardings += c.crewBoardings;
                total.emergencyRetreats += c.emergencyRetreats;
                total.defensiveSeconds += c.defensiveSeconds;
                total.assetLostCells += r.assetLostCells;
                total.frontCellsSeen += c.frontCellsSeen;
                total.dangerUnits += c.dangerUnits;
                total.aircraft += c.aircraft;
                total.seatLat += c.seatLat;
                total.dozers += c.dozers;
                spotEnabled |= c.spotEnabled;
            }

            var sb = new StringBuilder();

            // 설정 머리를 여기서 자동으로 붙인다. 벤치가 따로 부르지 않아도
            // 커버리지를 찍으면 설정도 같이 찍힌다 — 배선을 잊을 자리를 없앤다.
            sb.Append(DescribeSettings(runs[0].settings, benchNote));
            sb.AppendLine();

            sb.AppendLine($"  [커버리지] {runs.Count}판 누계 — 0인데 전제가 성립하면 ✘");

            var problems = new List<string>();

            // (이름, 값, 전제가 성립하나, 전제 설명)
            void Row(string name, float value, bool reachable, string precondition)
            {
                bool bad = reachable && value <= 0f;
                if (bad) problems.Add(name);

                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    {0} {1,-14} {2,10:F0}   {3}",
                    bad ? "✘" : " ", name, value,
                    reachable ? precondition : $"({precondition} — 전제 없음, 0이 정상)"));
            }

            Row("착화", total.ignitions, true, "판을 돌렸으면 반드시");
            Row("화선", total.frontCellsSeen, false, "끝난 시점 값이라 0일 수 있다");
            Row("비화", total.spotFires, spotEnabled, spotEnabled ? "비화 켬 — 대형 화재면 대개 튄다" : "비화 끔");
            Row("잔불", total.smouldered, true, "불을 끄면 대개 거친다");
            Row("잔불 재발화", total.reignitions, total.smouldered > 0,
                "잔불이 생긴 적 있음");
            Row("급수 왕복", total.refillTrips, true, "물이 유한하므로");
            Row("건물 소실", total.assetLostCells, false,
                "불이 마을에 안 닿으면 0");
            Row("방어 살수(초)", total.defensiveSeconds, total.dangerUnits > 0,
                "위험 구역에 든 유닛 있음");
            Row("긴급 이탈", total.emergencyRetreats, false,
                "벤치가 이탈을 켰을 때만");
            Row("대원 탑승", total.crewBoardings, false,
                "벤치가 태우지 않으면 0");
            Row("지연제", total.retardantCells, total.seatLat > 0, "SEAT 보유");
            Row("물 띠", total.wetBlockCells, total.seatLat > 0, "LAT 보유");
            Row("불도저 방화선", total.dozerCellsCut, total.dozers > 0, "불도저 보유");
            Row("대원 방화선", total.crewCellsCut, false, "벤치가 안 시키면 0");
            Row("대원 자리 보호", total.groundShelterTicks, total.crewDangerTicks > 0,
                "대원이 위험 구역에 있었음");
            Row("계절 전환", total.seasonTransitions, false, "한 해를 돌렸을 때만");
            Row("겨울 게임분", total.winterGameMinutes, false, "겨울을 돌렸을 때만");
            Row("겨울 대원 명령", total.winterCrewCellsCut, false,
                "겨울에 대원을 시켰을 때만");
            Row("계획 보존 틱", total.planHoldTicks, planHoldOn, "계획 보존을 켰을 때만");
            Row("계획 접힘", total.crewPlansSuspended, planHoldOn,
                "계획 보존을 켰을 때만");
            Row("계획 재개", total.crewPlansResumed, total.crewPlansSuspended > 0,
                "계획을 접은 적 있을 때만");

            // 꺼진 기능은 0이 정상이라 ✘가 안 붙는다. 그래서 조용히 잊힌다 —
            // 그러지 말라고 말로 한 줄 적는다. 이번 라운드에 계절이 하나 더 늘었다.
            if (!planHoldOn)
                sb.AppendLine("    · 계획 보존 꺼짐 — 이 판은 화재 계절 값(0)으로 돌았다. " +
                              "긴급 이탈이 계획을 지운다. 여름에 켜면 대원이 죽는다" +
                              "(순직 44→66). 겨울에는 러너가 비화재 값을 내려 준다.");

            if (total.seasonTransitions == 0)
                sb.AppendLine("    · 계절 전환 0 — 이 벤치는 여름 판 하나만 돈다. " +
                              "계절을 넘기는 것은 Measure Season Length와 " +
                              "Measure Winter Payoff뿐이다.");

            if (total.seasonTransitions > 0 && total.winterCrewCellsCut == 0)
                sb.AppendLine("    · 겨울 대원 명령 0 — 겨울에 아무것도 안 시킨 조건이다. " +
                              "겨울 할 일은 아직 설계 전이라 이것이 기본이고, " +
                              "Measure Winter Payoff (rings)에서만 0이 아니다.");

            // 소실 집계 검사.
            //
            // 건물은 이제 지도 전체로 센다(CountLostAssets). 반경 안 값과
            // 모집단이 달라 예전 항등식이 안 선다 — 부등식만 검사한다.
            //
            // 예전 항등식은 일반 연료 배수가 전부 1.0이라는 전제 위에 섰다.
            //   weight = (count − assetCount) + assetWeight
            // 도로·수면은 배수 0.0이지만 소실 상태가 될 수 없어 안 세어진다.
            // 그 전제가 깨지면 여기서 잡힌다 — 마을 감점을 상한 밖으로 뺀 계산이
            // 통째로 이 항등식 위에 서 있다.
            // 반경 안 값끼리만 비교한다. 지도 전체 값(lostCells·lostWeight)과
            // 섞으면 안 맞는다 — 실제로 그렇게 세웠다가 이 검사가 잡았다.
            float lostSum = 0f, weightSum = 0f, assetCells = 0f, assetWeightSum = 0f;


            foreach (ScoreParts r in runs)
            {
                lostSum += r.assessedLostCells;
                weightSum += r.assessedLostWeight;
                assetCells += r.assetLostCells;
                assetWeightSum += r.assetLostWeight;
            }

            // 반경 안 가중치는 셀 수 이상이어야 한다(배수 ≥ 1).
            // <b>데이터가 아예 없으면 통과가 아니라 미측정이다.</b> 손으로 만든
            // ScoreParts에 소실 필드를 안 채워 0끼리 비교하고 ✔를 찍은 적이 있다.
            // 곱해지는 자리의 0과 같은 사각지대이고, 그 사각지대를 메우라고 만든
            // 검사 자신이 거기 빠졌다.
            bool measured = lostSum > 0f || weightSum > 0f || assetCells > 0f;
            bool sane = weightSum >= lostSum - 0.5f;

            // <b>미측정을 통과로 찍지 않는다.</b> 값이 하나도 없으면 0 >= -0.5가
            // 참이라 검사가 저절로 통과하고 ✔까지 붙는다. 실제로 그렇게 돌았다 —
            // 손으로 만든 ScoreParts에 소실 필드를 안 채운 벤치가 "검증됨"으로
            // 읽혔다. 곱해지는 자리의 0과 같은 사각지대이고, 그 사각지대를
            // 메우라고 만든 검사 자신이 거기 빠졌다.
            //
            // 그래서 세 상태를 <b>말로</b> 가른다 — 통과 · 어긋남 · 미측정.
            // 미측정은 문제로 올린다. 안 올리면 조용히 통과와 같아진다.
            sb.AppendLine(measured
                ? string.Format(CultureInfo.InvariantCulture,
                    "    {0} 소실 — 반경 안 셀 {1:F0} · 가중치 {2:F0} · " +
                    "지도 전체 자산 셀 {3:F0} · 가중치 {4:F0}",
                    sane ? " " : "✘", lostSum, weightSum, assetCells, assetWeightSum)
                : "    ✘ 소실 — 미측정. 이 벤치가 소실 필드를 안 채웠다 " +
                  "(0끼리 비교하면 검사가 저절로 통과한다).");

            if (!measured) problems.Add("소실 미측정");
            else if (!sane) problems.Add("소실 집계");

            // ── 점수 층 항등식 ────────────────────────────────────
            //
            // <b>획득 − 상한 안 − 상한 밖 = NetTotal.</b> 상한 밖 층이 하나 늘 때
            // 따라 들어오지 않은 자리가 세 곳이었고(ScoreParts.Final ·
            // MissionScore.LossPenalty · 정산 화면), 그것을 잡으라고 만든
            // Probe Score Identity는 <b>깨진 뒤로 한 번도 안 돌았다.</b>
            // 기록에 남은 「어긋난 시드 0개」는 깨지기 전의 통과였다.
            //
            // 그래서 전용 프로브가 아니라 <b>모든 벤치가 이미 찍는 이 줄</b>에
            // 얹는다. 어느 벤치를 돌려도 찍히므로 「다시 안 돌린다」가 불가능해진다.
            //
            // 소실 검사와 <b>같은 세 상태</b>로 가른다 — 통과 · 어긋남 · 미측정.
            // 손으로 만든 ScoreParts는 raw·netTotal이 전부 0이라 항등식이
            // 0 = 0으로 저절로 참이 된다. 그것을 통과로 찍으면 이 계기가
            // 잡으라고 만든 바로 그 함정에 스스로 빠진다.
            float earnedSum = 0f, capSum = 0f, outsideSum = 0f, netSum = 0f;

            foreach (ScoreParts r in runs)
            {
                earnedSum += r.RawTotal;
                capSum += r.scaleCost;
                // 상한 밖 넷 — 순직 · 차량 · 마을 · 소실(2026-09-16부터 상한 밖 층).
                outsideSum += r.crewDeathPenalty + r.truckLossPenalty + r.assetLossPenalty + r.lostPenaltyRaw;
                netSum += r.netTotal;
            }

            float scoreGap = earnedSum - capSum - outsideSum - netSum;

            // 판마다 수만 점이 오가므로 절대 오차가 아니라 규모 대비로 본다.
            float scoreScale = Mathf.Max(1f, Mathf.Abs(earnedSum) + Mathf.Abs(netSum));
            bool scoreMeasured = scoreScale > 1f;
            bool scoreSane = Mathf.Abs(scoreGap) <= scoreScale * 1e-4f + 1f;

            sb.AppendLine(scoreMeasured
                ? string.Format(CultureInfo.InvariantCulture,
                    "    {0} 점수 층 — 획득 {1:F0} − 상한안 {2:F0} − 상한밖 {3:F0} " +
                    "= {4:F0} (NetTotal {5:F0} · 차이 {6:F1})",
                    scoreSane ? " " : "✘", earnedSum, capSum, outsideSum,
                    earnedSum - capSum - outsideSum, netSum, scoreGap)
                : "    ✘ 점수 층 — 미측정. 이 벤치가 점수 필드를 안 채웠다 " +
                  "(0끼리 비교하면 항등식이 저절로 성립한다).");

            if (!scoreMeasured) problems.Add("점수 층 미측정");
            else if (!scoreSane) problems.Add("점수 층 항등식");

            sb.AppendLine(problems.Count == 0
                ? "    ✔ 전제가 성립하는 경로는 전부 한 번 이상 돌았다."
                : $"    ✘ 안 돈 경로 {problems.Count}개 — {string.Join(" · ", problems)}");

            return sb.ToString();
        }

        /// <summary>
        /// 기준선 둘. <b>상한 하나로 정하지 않는다</b> — 이탈은 플레이어 반응
        /// 속도이고, 하나만 재면 그 속도를 가정으로 박아 넣는 것이 된다.
        ///
        /// 위험도 상승 상한이 초당 6이므로(<c>maxDangerRisePerSecond</c>),
        /// 여유 N초는 <b>위험도 6N만큼의 방어선</b>이다.
        ///
        ///   빠른 반응 15초  최악(초당 6)에서도 위험도 10부터 뺀다.
        ///                   사실상 위험을 감지하는 즉시 뺀다 — 상한이다
        ///   느린 반응  5초  최악에서 위험도 70부터 뺀다. HUD가 "즉시 대피"를
        ///                   띄우는 선(80)보다 <b>겨우 앞</b>이고, 상승이 느리면
        ///                   95까지 안 뺀다. 급한 판은 놓치고 완만한 판은 살린다
        ///
        /// 실제 플레이는 둘 사이다. <b>두 조건에서 결론이 같으면 믿고,
        /// 갈리면 그 자체가 결과다.</b>
        /// </summary>
        private const float EvacFastMargin = 15f;
        private const float EvacSlowMargin = 5f;

        /// <summary>표 머리의 이탈 팔 글자. 여유 초를 이름에 넣는다 — 상수를 바꾸면 이름이 따라온다(손으로 「빠름15」를 적지 않는다).</summary>
        private static readonly string EvacFastLabel = string.Format(CultureInfo.InvariantCulture, "빠름{0:G}", EvacFastMargin);
        private static readonly string EvacSlowLabel = string.Format(CultureInfo.InvariantCulture, "느림{0:G}", EvacSlowMargin);

        /// <summary>
        /// 표 머리의 판 제한(「480분」)·규모 글자. 애셋(SimConfig.asset)에서 읽는다 — 벤치가 그 값을 안 정하므로 손으로 적으면
        /// 애셋이 바뀌는 날 머리만 옛 값으로 남는다(「비화 끔」 거짓 머리와 같은 부류, 2026-09-16). 판 제한을 벤치가
        /// 직접 줄이는 자리(MeasureScale의 120분)는 이 글자를 안 쓴다.
        /// </summary>
        private static string LimitLabel()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            return config == null ? "?분" : string.Format(CultureInfo.InvariantCulture, "{0:F0}분", config.MissionLimitGameHours * 60f);
        }

        private static string ScaleLabel(int missionNumber)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            return config == null ? $"미션 {missionNumber}"
                                  : string.Format(CultureInfo.InvariantCulture, "규모 ×{0:F1}(미션 {1})", config.FireScaleAt(Mathf.Max(0, missionNumber - 1)), missionNumber);
        }

        /// <summary>
        /// 대원에게 방화선을 시킨다. <b>어떤 벤치도 이걸 안 부르고 있었다</b> —
        /// <c>CrewSquad.OrderFirebreak</c>가 코드에 있는데 실행되지 않는
        /// 다섯 번째 사례다(건물 연료 · 순직 감점 · 긴급 이탈 · 대원 탑승에 이어).
        ///
        /// <b>정책은 소방차 위치와 무관해야 한다.</b> 우산의 대가를 재는 것이
        /// 목적인데 대원을 차 근처로 보내는 정책을 쓰면 측정이 순환한다 —
        /// 정책이 만든 분포를 우산의 효과로 읽게 된다.
        ///
        /// 그래서 고정익 SEAT와 같은 기하를 쓴다 — <b>화두 앞, 바람에 직각</b>.
        /// 대원은 느리므로 앞 거리를 SEAT(8셀)보다 멀리 잡는다.
        /// </summary>
        private static void OrderCrewFirebreak(FireGrid grid, Units.UnitManager units,
                                               SimConfig config)
        {
            if (grid.BurningCount == 0) return;

            foreach (Units.CrewSquad crew in units.Crews)
            {
                if (crew.Lost) continue;
                if (crew.PlanIndex < crew.PlannedCells.Count) continue;   // 아직 파는 중

                List<Vector2Int> line = BuildAerialLine(grid, config,
                                                        CrewLineAheadCells, CrewLineCells);
                if (line != null) crew.OrderFirebreak(line);
            }
        }

        /// <summary>
        /// 대원 방화선을 화두에서 몇 셀 앞에 긋나. SEAT의 8셀보다 멀다 —
        /// 대원은 걸어가서 파야 하므로 도착 시간이 필요하다.
        /// </summary>
        private const float CrewLineAheadCells = 20f;

        /// <summary>한 번에 계획하는 셀 수. 판당 다 못 파는 것이 정상이다 —
        /// 완주율이 이 벤치의 지표이므로 넉넉히 준다.</summary>
        private const int CrewLineCells = 40;

        /// <summary>
        /// 대원에게 <b>마을 둘레</b>를 두르라고 명령한다. 이것이 마을 방어 정책이다.
        ///
        /// 실제 호주 house defence의 첫 단계(Asset Protection Zone — 집 둘레
        /// 20~30m의 가연물 제거)를 옮긴 것이다. 격자에서는 방화선 고리가 그것이다.
        ///
        /// <b>어느 마을을 지킬까 — 불에 가장 가까운 마을.</b>
        /// 안 고른 대안
        ///   가장 큰 마을    지킬 값어치는 크지만 불이 안 오면 헛일이다
        ///   바람 아래쪽     방향은 맞지만 거리를 안 봐서 너무 먼 곳을 고른다
        ///   전부 나눠서     한 분대를 넷으로 못 쪼갠다. 증차하면 다시 볼 것
        ///
        /// <b>한계 — 이미 늦은 마을을 고를 수 있다.</b> 대원 도보가 1.2셀/초라
        /// 먼 마을은 두르기 전에 탄다. 도달 가능성(화두가 닿기까지 남은 시간 대
        /// 두르는 데 걸리는 시간)으로 고르는 것이 옳지만, 그 전에 <b>얼마나
        /// 자주 늦는지부터 잰다</b> — 벤치가 그 열을 찍는다.
        /// </summary>
        private static void OrderVillageDefence(FireGrid grid, Units.UnitManager units,
                                                SimConfig config,
                                                IReadOnlyList<FireGrid.AssetCluster> villages)
        {
            if (villages == null || villages.Count == 0) return;
            if (!TryFireHead(grid, config, out Vector2 head, out _, out _)) return;

            // 이미 다 두른 마을은 후보에서 뺀다. 이것이 없으면 대원이 같은
            // 마을을 계속 다시 두르고 나머지는 방문조차 안 된다 —
            // 실측에서 불이 닿은 마을 29개 중 16개(55%)가 그랬다.
            //
            // 판정은 <b>격자</b>로 한다. 대원이 판 셀 수가 아니라 고리 자리에
            // 안 타는 셀이 이어져 있는지를 본다. 도로가 지나가는 자리는 원래
            // 안 타므로 팔 필요가 없고, 셀 수로 재면 그 자리를 "안 팠다"로
            // 읽어 영원히 안 끝난다. 대원 계획으로 재면 안 되는 이유는 또
            // 있다 — 긴급 이탈이 계획을 지운다.
            FireGrid.AssetCluster best = default;
            float bestDistance = float.MaxValue;
            bool any = false;

            foreach (FireGrid.AssetCluster village in villages)
            {
                if (JudgeVillage(grid, village).RingComplete) continue;

                float d = Vector2.Distance(head, village.Centre);
                if (d >= bestDistance) continue;

                bestDistance = d;
                best = village;
                any = true;
            }

            if (!any) return;   // 다 둘렀다

            foreach (Units.CrewSquad crew in units.Crews)
            {
                if (crew.Lost) continue;
                if (crew.PlanIndex < crew.PlannedCells.Count) continue;   // 아직 두르는 중

                List<Vector2Int> ring = VillageRing(grid, best);
                if (ring.Count > 0) crew.OrderFirebreak(ring);
            }
        }

        /// <summary>
        /// 마을 둘레 고리의 셀 목록. <b>명령과 검사가 같은 함수를 써야 한다</b> —
        /// 두 곳에서 따로 계산하면 "다 둘렀나"를 다른 고리로 재게 된다.
        /// </summary>
        private static List<Vector2Int> VillageRing(FireGrid grid,
                                                    FireGrid.AssetCluster village)
        {
            var ring = new List<Vector2Int>();
            int radius = Mathf.CeilToInt(village.Radius) + 2;   // 마을 밖 2셀
            int steps = Mathf.Max(16, Mathf.CeilToInt(2f * Mathf.PI * radius));

            for (int i = 0; i < steps; i++)
            {
                float angle = i / (float)steps * 2f * Mathf.PI;
                int x = village.Centre.x + Mathf.RoundToInt(Mathf.Cos(angle) * radius);
                int y = village.Centre.y + Mathf.RoundToInt(Mathf.Sin(angle) * radius);

                if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;
                if (ring.Count > 0 && ring[ring.Count - 1] == new Vector2Int(x, y)) continue;

                ring.Add(new Vector2Int(x, y));
            }

            return ring;
        }

        /// <summary>
        /// 마을 하나의 판정. <b>대원 계획이 아니라 격자에서 읽는다</b> —
        /// 긴급 이탈이 PlannedCells를 지우므로 계획으로 재면 이탈이 잦을수록
        /// "안 둘렀다"로 나온다. 땅에 남은 자국은 안 지워진다.
        /// </summary>
        private struct VillageVerdict
        {
            public bool RingComplete;   // 고리 셀이 전부 안 타는 상태
            /// <summary>
            /// 일부만 깎였다. <b>이 열은 오염돼 있다</b> — 고리 자리에 원래
            /// 도로·하천이 지나가면 대원이 한 셀도 안 팠어도 참이 된다.
            /// 실측에서 대조군(대원 없음)이 77/77 미완으로 나왔다.
            /// **완성 수만 대원 작업의 증거다.**
            /// </summary>
            public bool RingPartial;
            public bool FireReached;    // 불이 마을 둘레에 닿았나
            public bool Burnt;          // 건물 셀 절반 넘게 탔나
        }

        /// <summary>
        /// 고리 셀 하나가 「깎였나」. <b>이 판정을 두 곳에서 따로 쓰고 있었다</b> —
        /// <see cref="JudgeVillage"/>와 <see cref="RingCut"/>이 같은 식을 각자
        /// 적어 두고 있었고, 그래서 한쪽만 고쳐지는 날이 올 자리였다.
        ///
        /// 도로·하천도 참이다. 대원이 안 팠어도 원래 안 타는 자리이기 때문이고,
        /// 그래서 「미완」 열은 대원 작업의 증거가 못 된다(대조군 77/77 미완).
        /// </summary>
        private static bool RingCellCut(FireGrid grid, Vector2Int c)
        {
            Cell cell = grid.GetCell(c.x, c.y);
            return cell.fuel == null || !cell.fuel.Flammable || cell.fuelAmount <= 0f;
        }

        /// <summary>
        /// 「고리 완성」의 문턱. <b>두 벤치가 서로 다른 문턱을 쓴다.</b>
        ///
        ///   0.9 (여기)  <see cref="JudgeVillage"/> — 마을 방어 벤치의 「완성」·「지켜냄」,
        ///               그리고 <c>OrderVillageDefence</c>가 후보에서 뺄지 정하는 기준
        ///   1.0         <see cref="RingCut"/> — Measure Winter Length의 종료 판정,
        ///               Measure Winter Payoff의 <c>winterRingsDone</c>
        ///
        /// <b>RingCut의 주석이 「판정 자체는 JudgeVillage.RingComplete와 같다」고
        /// 적혀 있었는데 같지 않았다.</b> 셀 판정식은 같고 문턱이 다르다 —
        /// 95% 깎인 고리가 한쪽에서는 완성이고 한쪽에서는 미완이다.
        ///
        /// <b>그래서 두 벤치의 「완성」 수를 나란히 놓으면 안 된다.</b>
        /// 겨울 길이 480분은 100% 기준으로 잰 값이고, 마을 방어의 완성 10은
        /// 90% 기준이다.
        ///
        /// 문턱을 맞추지 않고 남겨 둔 이유 — 맞추면 겨울 길이가 바뀐다.
        /// 그것은 밸런스 변경이고 이 자리에서 할 일이 아니다.
        /// </summary>
        private const float RingCompleteFraction = 0.9f;

        private static VillageVerdict JudgeVillage(FireGrid grid,
                                                   FireGrid.AssetCluster village)
        {
            List<Vector2Int> ring = VillageRing(grid, village);

            int cut = 0;
            foreach (Vector2Int c in ring)
                if (RingCellCut(grid, c)) cut++;

            int burnt = 0, total = 0;
            bool reached = false;
            int r = Mathf.CeilToInt(village.Radius) + 3;

            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = village.Centre.x + dx, y = village.Centre.y + dy;
                    if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;

                    Cell cell = grid.GetCell(x, y);
                    if (cell.state != CellState.Unburnt) reached = true;

                    if (cell.fuel == null || cell.fuel.LossPenaltyMultiplier <= 1f) continue;

                    total++;
                    if (cell.state != CellState.Unburnt) burnt++;
                }
            }

            // 고리의 9할이 깎였으면 완성으로 본다. 지도 가장자리에 걸려
            // 몇 셀이 빠지는 것까지 미완으로 세면 완성이 영영 안 나온다.
            // <b>RingCut은 1.0을 쓴다</b> — RingCompleteFraction 주석 참조.
            bool complete = ring.Count > 0 && cut >= ring.Count * RingCompleteFraction;

            return new VillageVerdict
            {
                RingComplete = complete,
                RingPartial = !complete && cut > 0,
                FireReached = reached,
                Burnt = total > 0 && burnt * 2 > total,
            };
        }

        /// <remarks>편성 — <see cref="SeasonFleet"/> 표준 편성(미션 9). 이탈 빠름15.</remarks>
        /// <summary>
        /// 대원이 마을에 <b>언제</b> 도착하고 언제 끝내고 불이 언제 닿나.
        ///
        /// 순직의 원인을 "보호가 약하다"로 보면 대원이 불 옆에서 버티는 유닛이
        /// 된다. 그건 대원이 아니다 — 실제 house defence의 APZ는 불이 오기
        /// <b>한참 전에</b> 만들고 대원은 불이 지나갈 때 물러나 있는다.
        ///
        /// 그러면 손잡이는 보호가 아니라 <b>시간</b>이다. 셋의 순서를 잰다.
        ///   도착   대원이 마을 둘레에 들어선 시각
        ///   완성   고리를 다 두른 시각
        ///   불     화두가 그 마을에 닿은 시각
        ///
        /// 도착 &lt; 완성 &lt; 불 이면 제때 한 것이고,
        /// 완성 전에 불이 닿으면 정책이 늦은 것이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Village Timing")]
        public static void RunVillageTimingProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;

            var report = new StringBuilder();
            report.AppendLine($"[마을 시각] {ScaleLabel(9)} · 시드 {LargeFireSeeds.Length}개 · 마을 방어");
            report.AppendLine("  대원 도착 · 고리 완성 · 불 도달의 순서를 잰다(게임 분).");
            report.AppendLine();

            int reached = 0, arrivedBefore = 0, doneBefore = 0, neverDone = 0, neverArrived = 0;
            var gaps = new List<float>();
            var arriveTimes = new List<float>();
            var fireTimes = new List<float>();

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                if (config == null) return;

                List<FireGrid.AssetCluster> villages = null;
                float[] arrive = null, done = null, fire = null;

                RunMissionWith(
                    config, seed, Mission, 0,
                    SeasonFleet.ProfileFor(catalog, Mission),
                    evacMargin: EvacFastMargin,
                    villageDefence: true,
                    tickProbe: (grid, units, minutes) =>
                    {
                        if (villages == null)
                        {
                            villages = grid.FindAssetClusters();
                            arrive = new float[villages.Count];
                            done = new float[villages.Count];
                            fire = new float[villages.Count];

                            for (int i = 0; i < villages.Count; i++)
                            {
                                arrive[i] = -1f;
                                done[i] = -1f;
                                fire[i] = -1f;
                            }
                        }

                        for (int i = 0; i < villages.Count; i++)
                        {
                            FireGrid.AssetCluster v = villages[i];
                            float radius = v.Radius + 3f;

                            if (arrive[i] < 0f)
                            {
                                foreach (Units.CrewSquad crew in units.Crews)
                                {
                                    if (crew.Lost) continue;
                                    if (Vector2.Distance(crew.Position, v.Centre) > radius) continue;

                                    arrive[i] = minutes;
                                    break;
                                }
                            }

                            // 매 틱 고리를 다 훑으면 비싸다. 도착한 마을만,
                            // 그리고 아직 완성 안 된 것만 본다.
                            if (arrive[i] >= 0f && done[i] < 0f
                                && JudgeVillage(grid, v).RingComplete)
                                done[i] = minutes;

                            if (fire[i] >= 0f) continue;

                            int r = Mathf.CeilToInt(radius);
                            bool burning = false;

                            for (int dy = -r; dy <= r && !burning; dy += 2)
                            {
                                for (int dx = -r; dx <= r && !burning; dx += 2)
                                {
                                    int x = v.Centre.x + dx, y = v.Centre.y + dy;
                                    if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height)
                                        continue;

                                    if (grid.GetCell(x, y).state != CellState.Unburnt)
                                        burning = true;
                                }
                            }

                            if (burning) fire[i] = minutes;
                        }
                    });

                if (villages == null) continue;

                for (int i = 0; i < villages.Count; i++)
                {
                    if (fire[i] < 0f) continue;   // 불이 안 닿은 마을은 논외

                    reached++;
                    fireTimes.Add(fire[i]);

                    if (arrive[i] < 0f) { neverArrived++; continue; }

                    arriveTimes.Add(arrive[i]);
                    if (arrive[i] < fire[i]) arrivedBefore++;

                    if (done[i] < 0f) { neverDone++; continue; }

                    if (done[i] < fire[i]) doneBefore++;
                    gaps.Add(fire[i] - done[i]);
                }
            }

            float Mean(List<float> v)
            {
                if (v.Count == 0) return 0f;
                float t = 0f;
                foreach (float x in v) t += x;
                return t / v.Count;
            }

            report.AppendLine($"  불이 닿은 마을 {reached}개 (12판 합계)");
            report.AppendLine();
            report.AppendLine($"    대원이 아예 안 간 마을        {neverArrived}");
            report.AppendLine($"    갔지만 고리를 못 끝낸 마을    {neverDone}");
            report.AppendLine($"    불보다 먼저 도착한 마을       {arrivedBefore}");
            report.AppendLine($"    불보다 먼저 완성한 마을       {doneBefore}");
            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    평균 — 대원 도착 {0:F1}분 · 불 도달 {1:F1}분",
                Mean(arriveTimes), Mean(fireTimes)));

            if (gaps.Count > 0)
            {
                gaps.Sort();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    완성 → 불 도달까지 여유 — 중앙 {0:F1}분 · 최소 {1:F1} · 최대 {2:F1}",
                    gaps[gaps.Count / 2], gaps[0], gaps[gaps.Count - 1]));
                report.AppendLine("    음수면 불이 먼저 닿았다는 뜻이다.");
            }
            else
            {
                report.AppendLine("    완성한 마을이 없어 여유를 못 쟀다.");
            }

            report.AppendLine();
            report.AppendLine("  읽는 법");
            report.AppendLine("    '아예 안 간 마을'이 많으면 정책이 한 마을만 붙잡고 있는 것이다.");
            report.AppendLine("    '못 끝낸 마을'이 많으면 도착은 하는데 시간이 모자란 것이다.");
            report.AppendLine("    여유가 음수면 불이 먼저 온다 — 더 일찍 출발해야 한다.");
            report.AppendLine("    보호를 키우는 것으로는 어느 쪽도 안 풀린다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>편성 — <see cref="SeasonFleet"/> 표준 편성(미션 9). 이탈 빠름15.</remarks>
        /// <summary>
        /// 마을이 실제로 얼마나 타나, 그리고 마을 방어가 점수를 왜 깎았나.
        ///
        /// <b>둘을 한 판에 잰다.</b> 앞 표의 "마을 소실 24셀"은
        /// <c>CountLostWithinAny</c>가 <b>발화점 반경 60셀 안</b>만 세기
        /// 때문이다(<c>lostAssessRadiusCells</c>). 지도 전체 건물 소실은
        /// 그보다 클 수 있고, 그렇다면 "지킬 것이 작다"는 판단 자체가 틀린다.
        ///
        /// 점수 −21%도 비용 항을 갈라야 짚인다. 대원이 335셀을 파는 동안
        /// 무엇이 나빠졌는지 표에서 바로 보여야 한다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Village Loss")]
        public static void RunVillageLossProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;
            var passes = new[] { "대원 없음", "마을 방어" };

            var report = new StringBuilder();
            report.AppendLine($"[마을 소실] {ScaleLabel(9)} · 시드 {LargeFireSeeds.Length}개 · 표준 편성");
            report.AppendLine("  둘 다 지도 전체다. '프로브집계'는 state != Unburnt를 세고");
            report.AppendLine("  '점수집계'는 IsLostState(진화된 셀 제외)를 센다 — 그 차이만큼 다르다.");
            report.AppendLine();
            report.AppendLine("  ── 1. 마을이 실제로 얼마나 타나 (판당 평균) ──");
            report.AppendLine("  조건        건물총수  프로브집계  점수집계  닿은마을  통째로탄마을  " +
                              "닿았을때 탄비율");

            var costRows = new List<string>();

            foreach (string name in passes)
            {
                bool village = name == "마을 방어";

                float total = 0f, burntAll = 0f, inRadius = 0f;
                int reached = 0, wiped = 0, villages = 0;
                var reachedFractions = new List<float>();

                // 비용 열
                float water = 0f, hire = 0f, scaleRaw = 0f, scaleCapped = 0f;
                float deaths = 0f, trucks = 0f, raw = 0f, score = 0f, minutes = 0f;

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    ScoreParts part = RunMissionWith(
                        config, seed, Mission, 0,
                        SeasonFleet.ProfileFor(catalog, Mission),
                        evacMargin: EvacFastMargin,
                        villageDefence: village,
                        crewProbe: (grid, units) =>
                        {
                            // 지도 전체 건물 셀과 그중 탄 것.
                            int cells = 0, burnt = 0;

                            for (int y = 0; y < grid.Height; y++)
                            {
                                for (int x = 0; x < grid.Width; x++)
                                {
                                    Cell c = grid.GetCell(x, y);
                                    if (c.fuel == null || c.fuel.LossPenaltyMultiplier <= 1f)
                                        continue;

                                    cells++;
                                    if (c.state != CellState.Unburnt) burnt++;
                                }
                            }

                            total += cells;
                            burntAll += burnt;

                            foreach (FireGrid.AssetCluster v in grid.FindAssetClusters())
                            {
                                villages++;
                                VillageVerdict verdict = JudgeVillage(grid, v);
                                if (!verdict.FireReached) continue;

                                reached++;

                                int vc = 0, vb = 0;
                                int r = Mathf.CeilToInt(v.Radius);

                                for (int dy = -r; dy <= r; dy++)
                                {
                                    for (int dx = -r; dx <= r; dx++)
                                    {
                                        int x = v.Centre.x + dx, y = v.Centre.y + dy;
                                        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height)
                                            continue;

                                        Cell c = grid.GetCell(x, y);
                                        if (c.fuel == null || c.fuel.LossPenaltyMultiplier <= 1f)
                                            continue;

                                        vc++;
                                        if (c.state != CellState.Unburnt) vb++;
                                    }
                                }

                                if (vc == 0) continue;

                                reachedFractions.Add(vb / (float)vc);
                                if (vb >= vc * 0.9f) wiped++;
                            }
                        });

                    inRadius += part.assetLostCells;
                    water += part.waterCost;
                    hire += part.dozerHire + part.sortie;
                    scaleRaw += part.scaleCostRaw;
                    scaleCapped += part.scaleCost;
                    deaths += part.crewDeathPenalty;
                    trucks += part.truckLossPenalty;
                    raw += part.RawTotal;
                    score += part.Final;
                    minutes += part.gameMinutes;
                }

                int n = LargeFireSeeds.Length;
                float meanFraction = 0f;
                foreach (float f in reachedFractions) meanFraction += f;
                meanFraction = reachedFractions.Count > 0
                    ? meanFraction / reachedFractions.Count * 100f : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,8:F0} {2,12:F0} {3,10:F0} {4,9} {5,12} {6,14:F1}%",
                    name, total / n, burntAll / n, inRadius / n,
                    reached, wiped, meanFraction));

                costRows.Add(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,9:F0} {2,9:F0} {3,8:F0} {4,10:F0} {5,10:F0} {6,8:F0} " +
                    "{7,8:F0} {8,7:F0} {9,9:F0}",
                    name, raw / n, water / n, hire / n, scaleRaw / n, scaleCapped / n,
                    deaths / n, trucks / n, minutes / n, score / n));
            }

            report.AppendLine();
            report.AppendLine("  ── 2. 점수가 왜 깎였나 (판당 평균) ──");
            report.AppendLine("  조건       성과×배율     물값   대여+출격   상한전    상한후     순직    차량    판분      최종");
            foreach (string row in costRows) report.AppendLine(row);

            report.AppendLine();
            report.AppendLine("  '통째로탄마을' = 건물 셀의 9할 이상이 탄 마을이다.");
            report.AppendLine("  '닿았을때 탄비율'이 낮으면 불이 마을 가장자리만 스치고 지나간다는 뜻이다.");
            report.AppendLine("  건물은 이제 지도 전체로 센다(CountLostAssets). 예전에는 발화점");
            report.AppendLine("  반경 60셀 안만 세어 점수가 실제의 30%만 봤다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 9 · 규모 ×3.0).
        /// 이탈 빠름15. <b>대원 0분대 조건이 대조군이다.</b>
        /// </remarks>
        /// <summary>
        /// 대원을 마을 방어로 돌리면 마을이 덜 타나.
        ///
        /// 앞선 두 역할이 전부 자릿수에서 막혔다 — 방화선은 <b>판당 21셀</b>이라
        /// 통제에 못 미치고, 안쪽 정리는 동시 8,529셀이라 너무 많다.
        /// 마을 둘레는 <b>고리 합계 423셀</b>인데 이 조건의 판셀이 <b>69</b>이므로
        /// <b>판 6~8개 분량</b>이다 — 셋 중 자릿수가 맞는 유일한 대상이다.
        ///
        /// ── 이 주석의 숫자를 실측으로 두 번 고쳤다 ────────────────
        /// 한때 "방화선 판당 300셀 · 마을 둘레 넷 합쳐 125~276셀"이라고 적혀
        /// 있었다. <b>둘 다 어느 벤치 출력에도 없다</b> — 재지 않고 적은 값이다.
        /// 그다음에 적은 104~133 · 289도 <b>계기가 부푼 값</b>이었다:
        /// FirebreakCount가 이미 깎인 셀을 다시 판 것까지 세고 있었다.
        ///
        ///   방화선   굴착 104회 · <b>깎힘 21셀</b>(깎힘/굴착 0.20)
        ///   마을 방어 굴착 289회 · <b>깎힘 69셀</b>(0.24) · 재깎기 221
        ///   마을 둘레 Measure Winter Length 실측 고리 <b>평균 423셀</b>
        ///            (12시드 278~566). 125~276은 <b>마을이 넷이라는 가정</b>
        ///            위에 선 값인데, 실제 클러스터는 평균 6.4개다
        ///
        /// <b>실측 수치의 출처는 CLAUDE.md</b>의 「재깎기를 세지 않게 고치니
        /// 대원 판셀이 5분의 1이 됐다」와 「289는 굴착 횟수였다」 두 절이다.
        ///
        /// <b>마을이 넷이 아니다.</b> villageCount는 4인데 FindAssetClusters가
        /// 4~8개를 찾는다. Probe Village Clusters로 갈랐다 — villageCount를 0으로
        /// 두면 건물 셀이 0이므로 연료 밴드에서 나오는 것은 없고, 스탬프 4개가
        /// 갈라진 것이다. 채움 0.55에 제곱 감쇠라 가장자리가 성겨서 5×5 이음으로도
        /// 안 붙는 조각이 남는다.
        ///
        /// <b>결론은 안 바뀐다.</b> 처리량이 289에서 69로 내려가 마을 둘레가
        /// 판 1.5개에서 <b>6~8개</b>로 늘었지만, 안쪽 정리는 <b>고리 합계의
        /// 20.2배</b>(8,529 / 423)라 여전히 두 자릿수 밖이다.
        /// <b>비는 고리 합계로 적는다</b> — 처리량으로 나눈 비(289에서 29배,
        /// 69에서 124배)는 계기를 고칠 때마다 움직인다.
        /// 실제로 12판에서 고리 10개를 완성했다 — 못 하는 양이 아니다.
        ///
        /// <b>두 열을 반드시 같이 본다.</b>
        ///   마을이 어떻게 탔나  지상 전파 / 비화 계보 / 직접 착지
        ///     비화가 대부분이면 "둘레 방어는 안 된다"가 아니라 "불티 순찰이
        ///     빠졌다"가 맞는 결론이다. 이걸 안 가르면 잘못 닫는다
        ///   늦은 마을 수        대원이 닿기 전에 이미 탄 마을
        ///     크면 "가장 가까운 마을" 정책이 부족한 것이다
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Village Defence")]
        public static void RunVillageDefenceBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;

            var passes = new[] { "대원 없음", "방화선(화두)", "마을 방어" };

            // 머리의 조건 글자는 config에서 읽는다 — tools/check_headers.py가 설정 머리 블록과 대 보는 자리.
            SimConfig headCfg = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (headCfg == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[마을 방어] {ScaleLabel(9)} · 시드 {LargeFireSeeds.Length}개 · " +
                              $"표준 편성 · 이탈 {EvacFastLabel} · {SpotFireLabel(headCfg)} · 수익 ×{headCfg.IgnitionRevenueMultiplier:G} · 상한 {headCfg.LostPenaltyCapFraction:G}");
            report.AppendLine("  마을 둘레 = 반지름 + 2셀. 불에 가장 가까운 마을 하나를 두른다.");
            report.AppendLine("  <b>한 줄 안에 시드 평균과 12시드 합계가 섞여 있다.</b>");
            report.AppendLine("  평균 — 마을소실 · 마을감점 · 판셀 · 점수 · 마을 개수 · 진화 · 소실");
            report.AppendLine("  합계 — 순직 · 방문 · 완성 · 닿음 · 지켜냄 · 계획 다섯 · 착화 경로 셋");
            report.AppendLine();
            report.AppendLine("  조건        마을소실 마을감점 순직(하차)  판셀  방문  완성  닿음  지켜냄  " +
                              "계획 냄/완주/버림/접힘/재개  점수");

            foreach (string name in passes)
            {
                float assetLost = 0f, assetPenalty = 0f, lost = 0f, sup = 0f;
                float controlled = 0f, fires = 0f, score = 0f;
                // late는 선언만 되고 한 번도 증가하지 않았다. 「읽는 법」이
                // "늦은 마을이 많으면…"이라고 지시하는 그 값인데 세는 코드가
                // 없었다 — 없는 열을 읽으라고 적혀 있었다. 세는 규칙을 아직
                // 안 정했으므로 변수를 지우고 지시 쪽을 고친다.
                int cut = 0, ground = 0, lineage = 0, landing = 0, villages = 0;
                int ringDone = 0, ringPartial = 0, reached = 0, saved = 0;
                int visited = 0, wiped = 0;
                int dDismount = 0, dAboard = 0, dCarrier = 0;
                float assetPenaltySum = 0f;
                // 버림은 PlansAbandoned다. 보존이 꺼져 있으면 이탈이 계획을
                // 지우므로 여기로 들어오고, 켜면 접힘/재개로 옮겨 간다 —
                // 둘을 같이 찍어야 정책이 바뀐 것이 표에서 보인다.
                int issued = 0, done = 0, abandoned = 0, suspended = 0, resumed = 0;

                // <b>굴착 동작 수.</b> 「판셀」(CrewCellsCut)은 실제로 깎인 셀이고
                // 이쪽은 삽질을 마친 횟수다. 여름 폭이 1이라 동작 하나가 최대
                // 한 셀이므로 <b>둘의 차가 곧 이미 깎인 자리를 다시 판 횟수</b>다.
                //
                // 이 접근자는 UnitManager 밖에서 참조가 0곳이었다 — 있는데
                // 아무도 안 쓰는 계기였다. 「판셀 289」가 재깎기로 부푼 값인지
                // 아닌지가 이 열 하나로 끝난다.
                int digs = 0;
                var runs = new List<ScoreParts>();

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    // 대원 0분대는 프로필로 못 만든다(기본 1분대). 명령을 안 주는
                    // 것과 유닛이 없는 것은 다르다 — 있으면 임차·순직이 생긴다.
                    // 여기서는 명령만 끊는다. 그 차이를 표에 적어 둔다.
                    bool dig = name != "대원 없음";
                    bool village = name == "마을 방어";

                    List<FireGrid.AssetCluster> clusters = null;

                    // 방문은 <b>시각</b>으로 잰다. RingPartial은 고리 자리에
                    // 원래 도로가 지나가면 참이 되어 대조군도 전부 걸린다 —
                    // 앞 판에서 그 오염을 적어 놓고 새 쓰임에 그대로 썼다.
                    var visitedThisRun = new HashSet<int>();

                    ScoreParts part = RunMissionWith(
                        config, seed, Mission, 0,
                        SeasonFleet.ProfileFor(catalog, Mission),
                        evacMargin: EvacFastMargin,
                        orderCrewLines: dig && !village,
                        villageDefence: village,
                        tickProbe: (grid, units, minutes) =>
                        {
                            List<FireGrid.AssetCluster> vs = clusters ??= grid.FindAssetClusters();

                            for (int i = 0; i < vs.Count; i++)
                            {
                                if (visitedThisRun.Contains(i)) continue;

                                foreach (Units.CrewSquad crew in units.Crews)
                                {
                                    if (crew.Lost) continue;
                                    if (Vector2.Distance(crew.Position, vs[i].Centre)
                                        > vs[i].Radius + 3f) continue;

                                    visitedThisRun.Add(i);
                                    break;
                                }
                            }
                        },
                        crewProbe: (grid, units) =>
                        {
                            cut += units.CrewCellsCut;
                            digs += units.CrewCompletedPlanCells;
                            issued += units.CrewPlansIssued;
                            done += units.CrewPlansCompleted;
                            abandoned += units.CrewPlansAbandoned;
                            suspended += units.CrewPlansSuspended;
                            resumed += units.CrewPlansResumed;
                            ground += grid.AssetIgnitedByGround;
                            lineage += grid.AssetIgnitedBySpotLineage;
                            landing += grid.AssetIgnitedBySpotLanding;

                            clusters = grid.FindAssetClusters();
                            villages += clusters.Count;

                            foreach (FireGrid.AssetCluster v in clusters)
                            {
                                VillageVerdict verdict = JudgeVillage(grid, v);

                                if (verdict.RingComplete) ringDone++;
                                else if (verdict.RingPartial) ringPartial++;

                                if (verdict.FireReached) reached++;
                                if (verdict.Burnt) wiped++;

                                // 이 기능이 실제로 일한 증거 — 둘렀고 불이 닿았는데
                                // 안 탔다. 셋 중 하나라도 빠지면 증거가 아니다.
                                if (verdict.RingComplete && verdict.FireReached && !verdict.Burnt)
                                    saved++;
                            }

                        });

                    runs.Add(part);
                    assetLost += part.assetLostCells;
                    assetPenalty += part.assetLossPenalty;
                    assetPenaltySum += part.assetLossPenalty;
                    visited += visitedThisRun.Count;
                    dDismount += part.deathsDismounted;
                    dAboard += part.deathsAboard;
                    dCarrier += part.deathsWithCarrier;
                    lost += part.lostCells;
                    sup += part.suppressedCells;
                    controlled += part.firesControlled;
                    fires += part.firesTotal;
                    score += part.Final;
                }

                int n = LargeFireSeeds.Length;
                float controlRate = fires > 0f ? controlled * 100f / fires : 0f;

                // assetPenalty는 assetPenaltySum과 같은 것을 두 번 센 것이다.
                _ = assetPenalty;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,7:F0} {2,8:F0} {3,9} {4,5:F0} {5,5} {6,5} {7,5} {8,6} " +
                    "{9,8}/{10,-3}/{11,-4}/{12,-3}/{13,-4} {14,8:F0}",
                    name, assetLost / n, assetPenaltySum / n, dDismount,
                    cut / (float)n, visited, ringDone, reached, saved,
                    issued, done, abandoned, suspended, resumed,
                    score / n));

                // <b>둘째 줄에 나머지를 찍는다.</b> 여기 있는 값들은 전부
                // 이미 세고 있었는데 서식 문자열에 자리가 없어 버려졌다
                // (<c>_ =</c>로 컴파일 경고만 지웠다). 그런데 이 벤치의
                // 「읽는 법」은 그 값들을 읽으라고 지시한다 — <b>지시된 판단
                // 근거가 표에 없는 상태</b>였다. 줄을 넓히는 대신 한 줄을 더
                // 쓴다. 위 줄의 열 자리를 건드리면 옛 로그와 대 볼 수 없다.
                //
                // 순직도 셋으로 갈라 찍는다. 「순직 56건이 전부 하차 중」이
                // 대원 보호 결론의 근거인데, 표에는 하차만 있었다.
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    └ 마을 {0,4:F1}개 · 착화 경로 지상 {1}/계보 {2}/착지 {3}" +
                    " · 고리 미완 {4} · 전소 {5} · 순직 하차 {6}/탑승 {7}/차량동반 {8}" +
                    " · 통제율 {9:F0}% ({10:F0}/{11:F0}) · 진화 {12:F0} · 소실 {13:F0}",
                    villages / (float)n, ground, lineage, landing,
                    ringPartial, wiped, dDismount, dAboard, dCarrier,
                    controlRate, controlled, fires, sup / n, lost / n));

                // <b>재깎기를 숫자로 드러낸다.</b> 폭 1이므로 굴착 하나가 최대
                // 한 셀이고, 깎힘 ÷ 굴착이 1이면 재깎기가 없다. 0.2면 다섯 번에
                // 네 번이 이미 깎인 자리다.
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    └ 굴착 {0,6:F0}회 → 깎힘 {1,5:F0}셀 (깎힘/굴착 {2}) " +
                    "· 재깎기 {3,6:F0}회 · 폭 {4}",
                    digs / (float)n, cut / (float)n,
                    digs > 0 ? $"{cut / (float)digs:F2}" : "-",
                    (digs - cut) / (float)n,
                    LargeFireSeeds.Length > 0 ? "1(여름)" : "?"));

                if (name == "마을 방어")
                {
                    SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
                    if (head != null)
                    {
                        report.AppendLine();
                        report.Append(DescribeCoverage(runs, head,
                            $"이탈 {EvacFastLabel} · 대원 마을 둘레 · 표준 편성"));
                    }
                }
            }

            report.AppendLine();
            report.AppendLine("  ── 읽는 법 ──");
            report.AppendLine("    마을 소실이 줄면 성공이다. 점수가 안 움직여도 부분 성공으로 본다 —");
            report.AppendLine("    assetLossScale이 1.0이라 크기가 아직 작게 잡혀 있다.");
            report.AppendLine();
            report.AppendLine("    착화 경로가 비화(계보+착지) 쪽이 대부분이면 둘레로는 못 막는다.");
            report.AppendLine("    그때 결론은 '마을 방어 실패'가 아니라 '불티 순찰이 빠졌다'다.");
            report.AppendLine();
            report.AppendLine("    '지켜냄' = 고리를 완성했고 불이 닿았는데 안 탄 마을이다.");
            report.AppendLine("    이 기능이 실제로 일한 유일한 증거이고, 0이면 아무 일도 안 한 것이다.");
            report.AppendLine();
            report.AppendLine("    고리 '미완'은 대조군도 77/77이다 — 고리 자리에 원래 도로·하천이");
            report.AppendLine("    지나가면 참이 된다. 이 열은 대원 작업의 증거가 아니다.");
            report.AppendLine("    '완성' 수만 증거다(대조군 0).");
            report.AppendLine();
            report.AppendLine("    '가장 가까운 마을' 정책이 부족한지는 <완성 대 닿음>으로 본다 —");
            report.AppendLine("    닿음이 많은데 완성이 적으면 대원이 못 미친 것이다.");
            report.AppendLine("    도달 가능성(화두가 닿는 시간 대 두르는 시간)으로 고르는 것이 대안이고,");
            report.AppendLine("    화두 속도는 이미 실측이 있다(8셀에 16~314시뮬초).");
            report.AppendLine();
            report.AppendLine("    '깎힘/굴착'이 1보다 훨씬 작으면 대원이 같은 자리를 되판 것이다.");
            report.AppendLine("    OrderVillageDefence가 놀고 있는 <모든> 분대에게 같은 고리를 주고,");
            report.AppendLine("    OrderFirebreak이 planIndex를 0으로 되돌려 각도 0부터 다시 판다.");
            report.AppendLine("    이 비가 낮으면 손댈 곳은 대원 처리량이 아니라 명령 정책이다.");
            report.AppendLine();
            report.AppendLine("    ※ 「늦은 마을 수」는 이 표에 없다. 세는 코드가 없었다 —");
            report.AppendLine("    변수만 있고 증가하지 않았다. 세는 규칙을 정하면 그때 붙인다.");
            report.AppendLine();
            report.AppendLine("  ※ '대원 없음'은 유닛을 안 만드는 것이 아니라 명령을 안 주는 것이다.");
            report.AppendLine("    유닛은 있으므로 순직·위험 판정은 그대로 일어난다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>편성 — <see cref="SeasonFleet"/> 표준 편성. 이탈 빠름15.</remarks>
        /// <summary>
        /// 소방차가 못 보는 <b>안쪽 셀</b>이 실제로 몇 개나 있나.
        ///
        /// 대원을 안쪽 정리로 옮기는 안이 여기에 걸린다. 안쪽이 늘 0에 가까우면
        /// 그 안은 성립하지 않는다 — 새 역할을 만들어도 할 일이 없다.
        ///
        /// <b>동시 존재 수를 본다. 누계가 아니다.</b> 커버리지의 잔불 8,796셀은
        /// 판 전체 누계이고, 화선이 지나간 자리는 잠깐 안쪽이 됐다가 소진된다.
        /// 누계가 크다고 어느 순간에 할 일이 있는 것이 아니다.
        ///
        /// <b>규모 축으로 가른다.</b> 안쪽은 불이 커야 생긴다 — 작은 불은
        /// 통제되기 전에 다 타 버려 안쪽이 남을 시간이 없다.
        /// 미션 1·5·9가 규모 ×1.0·×2.0·×3.0을 만든다.
        ///
        /// 통제 여부도 함께 찍는다. 안쪽이 문제가 되는 것은 <b>통제 전</b>이므로,
        /// 통제된 판과 못 한 판을 섞으면 값이 흐려진다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Inner Cells")]
        public static void RunInnerCellsBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            var rungs = new[]
            {
                (scale: 1.0f, mission: 1),
                (scale: 2.0f, mission: 5),
                (scale: 3.0f, mission: 9),
            };

            // 머리의 조건 글자는 config에서 읽는다 — tools/check_headers.py가 설정 머리 블록과 대 보는 자리.
            SimConfig headCfg = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (headCfg == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[안쪽 셀] 시드 {LargeFireSeeds.Length}개 · 표준 편성 · 이탈 {EvacFastLabel} · {SpotFireLabel(headCfg)} · 수익 ×{headCfg.IgnitionRevenueMultiplier:G} · 상한 {headCfg.LostPenaltyCapFraction:G}");
            report.AppendLine("  안쪽 = 타는데 미착화 이웃이 없는 셀. 소방차가 통제 전에는 후보로 안 삼는다.");
            report.AppendLine("  동시 존재 수다 — 누계가 아니다.");
            report.AppendLine();
            report.AppendLine("  규모  통제된판  안쪽 최대(중앙/최대)  안쪽 평균  안쪽>0 틱%  끝난시점둘레  판분");

            foreach ((float scale, int mission) in rungs)
            {
                var maxima = new List<float>();
                var means = new List<float>();
                var nonZero = new List<float>();
                var fronts = new List<float>();
                var minutes = new List<float>();
                int contained = 0;

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    int innerMax = 0, frontMax = 0;
                    double innerSum = 0.0;
                    int ticks = 0, nz = 0;
                    bool wasContained = false;

                    ScoreParts part = RunMissionWith(
                        config, seed, mission, 0,
                        SeasonFleet.ProfileFor(catalog, mission),
                        evacMargin: EvacFastMargin,
                        crewProbe: (grid, units) =>
                        {
                            innerMax = grid.InnerCellsMax;
                            innerSum = grid.InnerCellsSum;
                            ticks = grid.InnerSampleTicks;
                            nz = grid.InnerNonZeroTicks;
                            // 판이 끝난 시점 값이다. 최대가 아니다 —
                            // 처음에 "화선 최대"로 적었다가 열 이름이 값과
                            // 안 맞았다. 끝난 시점 둘레는 통제된 판에서 0에
                            // 가깝고 판제한까지 간 판에서만 크다.
                            frontMax = grid.PerimeterTotalCells;
                            wasContained = grid.ActiveFrontCells == 0;
                        });

                    if (wasContained) contained++;

                    maxima.Add(innerMax);
                    means.Add(ticks > 0 ? (float)(innerSum / ticks) : 0f);
                    nonZero.Add(ticks > 0 ? nz * 100f / ticks : 0f);
                    fronts.Add(frontMax);
                    minutes.Add(part.gameMinutes);
                }

                float Mid(List<float> v) { v.Sort(); return v[v.Count / 2]; }
                float Max(List<float> v) { v.Sort(); return v[v.Count - 1]; }
                float Mean(List<float> v)
                {
                    float t = 0f;
                    foreach (float x in v) t += x;
                    return t / v.Count;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  ×{0:F1} {1,7}/{2,-3} {3,12:F0} /{4,-8:F0} {5,10:F1} {6,10:F1}% {7,9:F0} {8,6:F0}",
                    scale, contained, LargeFireSeeds.Length,
                    Mid(maxima), Max(maxima), Mean(means), Mean(nonZero),
                    Mid(fronts), Mid(minutes)));
            }

            report.AppendLine();
            report.AppendLine("  읽는 법");
            report.AppendLine("    안쪽 최대가 한 자릿수면 → 대원을 안쪽 정리로 옮기는 안은 성립 안 한다.");
            report.AppendLine("    화선 최대와 견줘 볼 것 — 안쪽이 화선의 몇 %인가가 '두 유닛이 나눌");
            report.AppendLine("    만한 일이 있나'의 답이다.");
            report.AppendLine("    안쪽>0 틱%가 낮으면 잠깐씩만 생긴다는 뜻이라 전담 유닛을 둘 값이 없다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 9 · 규모 ×3.0).
        /// 이탈은 빠른 반응(15초)으로 고정한다 — 이탈 없는 쪽은 기준선이 아니다.
        /// </remarks>
        /// <summary>
        /// 소방차 우산의 대가를 잰다.
        ///
        /// 우산은 대원을 살리지만 <b>차 근처로 묶는다.</b> 탑승을 대안에서 뺀
        /// 이유("보호와 작업이 배타적")가 우산에도 절반은 걸린다.
        ///
        /// 잴 것 셋
        ///   (1) 방화선 완주율 — 계획한 셀 중 실제로 판 비율
        ///   (2) 판 셀과 가장 가까운 소방차 사이 거리 — 앞으로 쏠리면 그게 대가다
        ///   (3) 대원이 위험한데 우산 밖인 틱 비율 — 잦으면 우산만으로 부족하다
        ///
        /// 반경을 <b>둘로</b> 돌린다. 하나만 재면 대가의 크기는 알아도 기울기를
        /// 모른다 — 4셀에서 대가가 크면 8셀이 답인지 우산 자체가 틀린 수단인지
        /// 구별이 안 된다.
        /// </summary>
        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 9 · 규모 ×3.0).
        /// 이탈은 빠른 반응(15초) 고정.
        /// </remarks>
        /// <summary>
        /// 대원 방화선이 <b>판을 바꾸는가</b>, 그리고 자리 보호가 완주율을 올리는가.
        ///
        /// <b>순서가 중요하다.</b> 앞 판에서 대원 방화선이 1,334셀 돌았는데
        /// 소실·진화·점수가 하나도 안 움직였다. 완주율을 올려도 결과가 안
        /// 좋아지면 <b>아무것도 안 바꾸는 숫자를 올리려고</b> 이탈 정책을
        /// 손대는 것이 된다. 그래서 "안 시킴"을 첫 조건으로 둔다.
        ///
        /// 불도저에서 이미 "단일 선으로는 구조적으로 통제 불가"라는 결론이
        /// 나와 있다. <b>대원 선은 그보다 훨씬 짧다</b> — 완주 한 건이 40셀이고
        /// 불도저는 판당 수백 셀을 판다.
        ///
        /// 조건 셋
        ///   안 시킴      대원이 방화선을 안 판다. 판이 달라지는지의 대조군
        ///   보호 없음    방화선 판다 + 자리 보호 배율 1.0 (보호 무효)
        ///   보호 0.5     방화선 판다 + 자리 보호 배율 0.5 (지금 설정)
        ///
        /// 앞 둘이 [0]의 답이고, 뒤 둘이 [2]의 A/B다. 앞 판정에는 대조군이
        /// 아예 없었다 — 세 조건이 전부 자리 보호를 켠 채 우산 반경만 바꿨다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Crew Firebreak")]
        public static void RunCrewFirebreakBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;

            var passes = new[]
            {
                (name: "안 시킴", dig: false, shelter: 1f),
                (name: "보호 없음", dig: true, shelter: 1f),
                (name: "보호 0.5", dig: true, shelter: 0.5f),
            };

            // 머리의 조건 글자는 config에서 읽는다 — tools/check_headers.py가 설정 머리 블록과 대 보는 자리.
            SimConfig headCfg = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (headCfg == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[대원 방화선] {ScaleLabel(9)} · 시드 {LargeFireSeeds.Length}개 · " +
                              $"표준 편성 · 이탈 {EvacFastLabel} · {SpotFireLabel(headCfg)} · 수익 ×{headCfg.IgnitionRevenueMultiplier:G} · 상한 {headCfg.LostPenaltyCapFraction:G}");
            report.AppendLine("  방화선은 화두 앞 20셀에 바람 직각. 완주 한 건이 40셀이다.");
            report.AppendLine();
            report.AppendLine("  조건       소실   진화  통제  순직 하차/탑승/차량  판셀  완주율  " +
                              "계획 냄/완주/버림/진행  완주분  자리틱     점수");

            foreach ((string name, bool dig, float shelter) in passes)
            {
                float lost = 0f, sup = 0f, score = 0f, controlled = 0f, fires = 0f;
                int issued = 0, completed = 0, abandoned = 0, cut = 0;
                int dDismount = 0, dAboard = 0, dCarrier = 0, groundTicks = 0;
                float planSeconds = 0f;
                var runs = new List<ScoreParts>();

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    var edit = new SerializedObject(config);
                    edit.FindProperty("crewGroundShelterMultiplier").floatValue = shelter;
                    edit.ApplyModifiedPropertiesWithoutUndo();

                    ScoreParts part = RunMissionWith(
                        config, seed, Mission, 0,
                        SeasonFleet.ProfileFor(catalog, Mission),
                        evacMargin: EvacFastMargin,
                        orderCrewLines: dig,
                        crewProbe: (grid, units) =>
                        {
                            issued += units.CrewPlansIssued;
                            completed += units.CrewPlansCompleted;
                            abandoned += units.CrewPlansAbandoned;
                            planSeconds += units.CrewCompletedPlanSeconds;
                            cut += units.CrewCellsCut;
                            groundTicks += units.CrewGroundShelterTicks;
                        });

                    runs.Add(part);
                    lost += part.lostCells;
                    sup += part.suppressedCells;
                    score += part.Final;
                    controlled += part.firesControlled;
                    fires += part.firesTotal;
                    dDismount += part.deathsDismounted;
                    dAboard += part.deathsAboard;
                    dCarrier += part.deathsWithCarrier;
                }

                int n = LargeFireSeeds.Length;
                int inProgress = issued - completed - abandoned;
                float rate = issued > 0 ? completed * 100f / issued : 0f;
                float planMinutes = completed > 0 ? planSeconds / completed * 0.4f : 0f;
                float controlRate = fires > 0f ? controlled * 100f / fires : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-8} {1,7:F0} {2,6:F0} {3,4:F0}% {4,4}/{5,-3}/{6,-5} {7,5:F0} {8,6:F1}% " +
                    "{9,7}/{10,-3}/{11,-3}/{12,-4} {13,5:F1} {14,7} {15,9:F0}",
                    name, lost / n, sup / n, controlRate,
                    dDismount, dAboard, dCarrier, cut / (float)n, rate,
                    issued, completed, abandoned, inProgress,
                    planMinutes, groundTicks, score / n));

                if (name == "보호 0.5")
                {
                    SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
                    if (head != null)
                    {
                        report.AppendLine();
                        report.Append(DescribeCoverage(runs, head,
                            $"이탈 {EvacFastLabel} · 대원 방화선 화두 앞 20셀 · 표준 편성"));
                    }
                }
            }

            report.AppendLine();
            report.AppendLine("  ── [0] 대원 방화선이 판을 바꾸는가 ──");
            report.AppendLine("    '안 시킴'과 '보호 없음'을 견준다. 소실·진화·통제·점수가 안 움직이면");
            report.AppendLine("    완주율은 올려도 소용없는 숫자다 — 이탈 정책을 손대기 전에");
            report.AppendLine("    방화선 정책(선 길이·위치)부터 다시 봐야 한다.");
            report.AppendLine();
            report.AppendLine("  ── [2] 자리 보호 판정 ──");
            report.AppendLine("    합격        완주율이 오르고 순직(하차 중)이 안 오른다");
            report.AppendLine("    실패        완주율이 안 오른다 — 버림/진행/순직으로 원인을 가른다");
            report.AppendLine("    나쁜 맞바꿈  완주율이 오르는데 순직이 같이 오른다");
            report.AppendLine("                → 보호가 약해 버티지도 도망가지도 못하는 것이다.");

            Debug.Log(report.ToString());
        }



        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성. 규모 ×3.0(지금 축의 미션 9).
        /// </remarks>
        /// <summary>
        /// 벤치가 유닛을 빼면 순직이 얼마나 줄어드나.
        ///
        /// <b>이 답이 나오기 전에는 순직 감점 단가를 못 만진다.</b>
        /// 지금 순직 숫자는 계기가 대피를 한 번도 안 시킨 결과라
        /// 그것을 점수 구조의 성질로 읽으면 계기의 성질을 밸런스로 착각한다.
        ///
        /// 규모 ×3.0에서 재는 이유 — 거기서 순직이 나온다.
        /// ×1.0은 12시드 전부 순직 0이라 손잡이가 안 걸린다.
        ///
        /// <b>비화 끔(2026-09-16부터).</b> 이탈 두 팔을 대는 A/B라 「A/B 비교 — 비화를 끄지 않으면 난수 흐름이
        /// 갈라진다」 규칙에 든다. 그전까지는 「비화 끔」이라 적고 켠 채 돌았다(BuildMissionConfig는 비화를 끈 적이
        /// 없었다). 그 값들은 CLAUDE.md 세 줄 표에 「비화 켬」으로 남아 있고, 이 벤치의 새 값과 대 보면 안 된다.
        /// </summary>
        /// <summary>전환 실측 세 줄 표의 ①. 벤치 출동을 옛 방식(직선 · standoff 9)으로 두고 Measure Evacuation을 돈다.</summary>
        [MenuItem("Tools/ProjectBushfire/Measure Evacuation (dispatch ① straight·9)")]
        public static void RunEvacuationBenchDispatchStraight()
        {
            benchDispatch = BenchDispatch.StraightStandoff9;
            try { RunEvacuationBench(); } finally { benchDispatch = BenchDispatch.RoadsHuman; }
        }

        /// <summary>전환 실측 세 줄 표의 ②. 경로만 도로 A*(standoff 9)로 두고 Measure Evacuation을 돈다.</summary>
        [MenuItem("Tools/ProjectBushfire/Measure Evacuation (dispatch ② roads·9)")]
        public static void RunEvacuationBenchDispatchRoads9()
        {
            benchDispatch = BenchDispatch.RoadsStandoff9;
            try { RunEvacuationBench(); } finally { benchDispatch = BenchDispatch.RoadsHuman; }
        }

        [MenuItem("Tools/ProjectBushfire/Measure Evacuation")]
        public static void RunEvacuationBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 9;   // 규모 ×3.0 — 표 머리는 ScaleLabel이 애셋에서 읽는다

            var passes = new[]
            {
                (name: "없음", margin: 0f),
                (name: EvacSlowLabel, margin: EvacSlowMargin),
                (name: EvacFastLabel, margin: EvacFastMargin),
            };

            var report = new StringBuilder();
            SimConfig sample = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);   // 머리 글자용 — 판은 아래에서 따로 만든다
            if (sample == null) return;
            report.AppendLine($"[이탈] {ScaleLabel(9)} · 시드 {LargeFireSeeds.Length}개 · 표준 편성 · {SpotFireLabel(sample)}");
            report.AppendLine("  기준 — 사상까지 남은 초(SecondsToCasualty)가 여유보다 작으면 뺀다.");
            report.AppendLine("  위험도 상승 상한이 초당 6이므로 여유 N초 = 위험도 6N만큼의 방어선이다.");
            report.AppendLine();

            var byPass = new Dictionary<string, List<ScoreParts>>();

            foreach ((string name, float margin) in passes)
            {
                var runs = new List<ScoreParts>();

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true, spotFire: false);
                    if (config == null) return;

                    runs.Add(RunMissionWith(config, seed, Mission, 0,
                                            SeasonFleet.ProfileFor(catalog, Mission),
                                            evacMargin: margin));
                }

                byPass[name] = runs;
            }

            float Deaths(ScoreParts p) => p.crewDeathPenalty / 1000f;
            float Trucks(ScoreParts p) => p.truckLossPenalty / 700f;

            // ── 1. 조건별 요약 ──────────────────────────────────────
            report.AppendLine("── 1. 조건별 (12시드 평균, 순직·차량은 합계) ──");
            report.AppendLine("  조건     순직  차량   진화    소실   물값  대여+출격  상한전  상한후  판분    점수   음수");
            report.AppendLine("  (순직 경위는 아래 2절에 따로 낸다)");

            foreach ((string name, float _) in passes)
            {
                List<ScoreParts> runs = byPass[name];

                float Sum(System.Func<ScoreParts, float> f)
                {
                    float t = 0f;
                    foreach (ScoreParts r in runs) t += f(r);
                    return t;
                }

                float Mean(System.Func<ScoreParts, float> f) => Sum(f) / runs.Count;

                int negatives = 0;
                foreach (ScoreParts r in runs) if (r.Final < 0f) negatives++;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-7} {1,5:F0} {2,5:F0} {3,6:F0} {4,7:F0} {5,6:F0} {6,10:F0} {7,7:F0} {8,7:F0} {9,6:F0} {10,7:F0} {11,4}",
                    name, Sum(Deaths), Sum(Trucks),
                    Mean(r => r.suppressedCells), Mean(r => r.lostCells),
                    Mean(r => r.waterCost), Mean(r => r.dozerHire + r.sortie),
                    Mean(r => r.scaleCostRaw), Mean(r => r.scaleCost),
                    Mean(r => r.gameMinutes), Mean(r => r.Final), negatives));
            }

            // ── 1b. 순직을 경위로 가른다 ────────────────────────────
            //
            // 합계만 보면 "순직이 점수를 지배한다"까지만 알 수 있고, 손댈 곳이
            // 점수인지 유닛인지 못 가른다. 방어 살수가 소방차 전용이라
            // (FireTruck.cs:277) 하차한 대원은 구조적으로 무방비다.
            report.AppendLine();
            report.AppendLine("── 1b. 순직 경위 (12시드 합계) ──");
            report.AppendLine("  조건     합계   하차 중   탑승 중   차량 소실 동반");

            foreach ((string name, float _) in passes)
            {
                List<ScoreParts> runs = byPass[name];

                int a = 0, b = 0, c = 0;
                foreach (ScoreParts r in runs)
                {
                    a += r.deathsDismounted;
                    b += r.deathsAboard;
                    c += r.deathsWithCarrier;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-7} {1,6} {2,9} {3,9} {4,15}", name, a + b + c, a, b, c));
            }

            report.AppendLine();
            report.AppendLine("  하차 중이 대부분이면 손댈 곳은 점수가 아니라 방어 살수 쪽이다 —");
            report.AppendLine("  대원에게는 그 보호가 아예 없다.");
            report.AppendLine("  차량 소실 동반이 대부분이면 차를 지키는 문제이지 대원 문제가 아니다.");

            // ── 2. 점수가 내려간 시드를 항별로 가른다 ───────────────
            report.AppendLine();
            report.AppendLine($"── 2. 없음 → {EvacFastLabel} 에서 점수가 내려간 시드 ──");
            report.AppendLine($"  각 항은 '없음 → {EvacFastLabel}'다. 감점 항은 클수록 점수를 깎는다.");
            report.AppendLine();

            List<ScoreParts> off = byPass["없음"], fast = byPass[EvacFastLabel];

            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                if (fast[i].Final >= off[i].Final) continue;

                ScoreParts a = off[i], b = fast[i];

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  시드 {0} — 점수 {1:F0} → {2:F0} ({3:+0;-0})",
                    LargeFireSeeds[i], a.Final, b.Final, b.Final - a.Final));

                // 부호는 서식 절("+0;-0")로 낸다. 정렬 지정자에는 +를 못 쓴다 —
                // "{3,+8:F0}"은 FormatException이다. 이 세션에 두 번 겪었다.
                string Signed(float v) =>
                    v.ToString("+0;-0", CultureInfo.InvariantCulture).PadLeft(8);

                void Line(string label, float x, float y, bool penalty)
                {
                    float d = y - x;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "      {0,-12} {1,9:F0} → {2,-9:F0} 차이 {3}  점수영향 {4}",
                        label, x, y, Signed(d), Signed(penalty ? -d : d)));
                }

                Line("성과×배율", a.RawTotal, b.RawTotal, false);
                Line("소실 셀", a.lostCells, b.lostCells, false);
                Line("물값", a.waterCost, b.waterCost, true);
                Line("대여+출격", a.dozerHire + a.sortie, b.dozerHire + b.sortie, true);
                Line("상한 전 비용", a.scaleCostRaw, b.scaleCostRaw, true);
                Line("상한 후 비용", a.scaleCost, b.scaleCost, true);
                Line("순직+차량", a.crewDeathPenalty + a.truckLossPenalty,
                     b.crewDeathPenalty + b.truckLossPenalty, true);
                Line("판 길이(분)", a.gameMinutes, b.gameMinutes, false);
                report.AppendLine();
            }

            // ── 3. 마을 항과 방어 살수 물값 ─────────────────────────
            report.AppendLine();
            report.AppendLine("── 3. 마을 소실(상한 밖)과 방어 살수 물값 ──");
            report.AppendLine("  조건    건물소실셀 마을감점  물값전체  방어살수물값  방어물값뺀점수  음수");

            foreach ((string name, float _) in passes)
            {
                List<ScoreParts> runs = byPass[name];

                float cells = 0f, penalty = 0f, water = 0f, defensive = 0f, without = 0f;
                int negWithout = 0;

                foreach (ScoreParts r in runs)
                {
                    cells += r.assetLostCells;
                    penalty += r.assetLossPenalty;
                    water += r.waterCost;
                    defensive += r.defensiveWaterCost;

                    // 물값이 상한 안이므로 그냥 더하면 안 된다. 상한을 다시 건다.
                    float rawWithout = Mathf.Max(0f, r.scaleCostRaw - r.defensiveWaterCost);
                    float capped = Mathf.Min(rawWithout, r.scaleCost);
                    float score = r.Final + (r.scaleCost - capped);

                    without += score;
                    if (score < 0f) negWithout++;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-7} {1,9:F0} {2,8:F0} {3,9:F0} {4,12:F0} {5,14:F0} {6,6}",
                    name, cells / runs.Count, penalty / runs.Count,
                    water / runs.Count, defensive / runs.Count,
                    without / runs.Count, negWithout));
            }

            report.AppendLine();
            report.AppendLine("  '방어물값뺀점수'는 방어 살수 물값만 뺀 값이다. 진화용 물은 남긴다 —");
            report.AppendLine("  진화용은 성과를 만드는 지출이고 방어용은 안 죽으려고 쓰는 것이라 성격이 다르다.");
            report.AppendLine("  물값이 상한 안이므로 그냥 더하지 않고 상한을 다시 걸어 계산했다.");

            report.AppendLine();
            {
                SimConfig probe = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
                if (probe != null) report.Append(DescribeCoverage(byPass[EvacFastLabel], probe));
            }

            report.AppendLine();
            report.AppendLine("  '점수영향' 열의 합이 점수 차이와 맞아야 한다 —");
            report.AppendLine("  성과×배율 증가분에서 상한 후 비용·순직·차량 증가분을 뺀 것이 최종이다.");
            report.AppendLine("  (소실 셀과 상한 전 비용은 원인 추적용이고 최종에 직접 안 들어간다)");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// <b>점수 층 항등식 계기 자신을 검사한다.</b> 판을 안 돌린다 —
        /// <c>ScoreParts</c>를 손으로 세 벌 만들어 <c>DescribeCoverage</c>에
        /// 넣고, 나와야 할 세 상태가 실제로 나오는지 본다. 밀리초면 끝난다.
        ///
        /// <b>왜 필요한가.</b> 이 프로젝트가 검사를 두 번 놓쳤다 —
        /// 한 번은 검사를 만들고 <b>다시 안 돌려서</b>(<c>e1f898c</c>가 층을
        /// 늘렸는데 검사가 낡았다), 한 번은 <b>0끼리 비교</b>해서 통과했다.
        /// 그래서 「통과했다」만 보는 것으로는 계기가 도는지 알 수 없다.
        /// <b>일부러 깨뜨려 ✘가 나오는 것까지 봐야 한다.</b>
        ///
        /// 이 프로브가 검사하는 셋
        ///   정상    항등식이 맞는 값 → ✘가 없어야 한다
        ///   깨뜨림  netTotal만 1,000 어긋냄 → <b>✘ 점수 층 항등식</b>이 나와야 한다
        ///   빈 값   전부 0 → <b>✘ 점수 층 미측정</b>이 나와야 한다
        ///           (0끼리 비교는 통과가 아니다)
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Score Guard")]
        public static void RunScoreGuardProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            // 실제 판에서 나올 법한 크기로 만든다. 작은 수로 검사하면
            // 상대 허용오차가 절대 허용오차에 묻혀 「깨뜨림」이 안 잡힌다.
            ScoreParts Make(float earned, float cap, float outside, float net) =>
                new ScoreParts
                {
                    raw = earned, multiplier = 1f,
                    scaleCost = cap, crewDeathPenalty = outside,
                    netTotal = net,

                    // 소실 검사가 같은 줄에서 「미측정」을 올리지 않게 채운다 —
                    // 우리가 보려는 것은 점수 줄이다.
                    assessedLostCells = 100f, assessedLostWeight = 120f,
                };

            var cases = new[]
            {
                (name: "정상", parts: new[]
                    {
                        Make(74111f, 8765f, 52f, 74111f - 8765f - 52f),
                        Make(82630f, 12066f, 0f, 82630f - 12066f),
                    },
                 expect: "", must: "✘가 없어야 한다"),

                (name: "깨뜨림", parts: new[]
                    {
                        Make(74111f, 8765f, 52f, 74111f - 8765f - 52f + 1000f),
                        Make(82630f, 12066f, 0f, 82630f - 12066f),
                    },
                 expect: "점수 층 항등식", must: "✘ 점수 층 항등식이 나와야 한다"),

                (name: "빈 값", parts: new[] { new ScoreParts(), new ScoreParts() },
                 expect: "점수 층 미측정", must: "✘ 점수 층 미측정이 나와야 한다"),
            };

            var report = new StringBuilder();
            report.AppendLine("[점수 계기 검사] 판을 안 돌린다. 계기 자신이 도는지만 본다.");
            report.AppendLine("  「통과했다」만 보면 계기가 낡았는지 알 수 없다 — " +
                              "일부러 깨뜨려 ✘가 나오는 것까지 본다.");
            report.AppendLine();

            int bad = 0;

            foreach ((string name, ScoreParts[] parts, string expect, string must) in cases)
            {
                string text = DescribeCoverage(parts, config, "계기 검사");

                // 점수 줄만 꺼낸다.
                string line = "";
                foreach (string l in text.Split('\n'))
                    if (l.Contains("점수 층")) { line = l.Trim(); break; }

                bool hit = expect.Length == 0
                    ? !line.Contains("✘")
                    : text.Contains(expect);

                if (!hit) bad++;

                report.AppendLine($"  {(hit ? "✔" : "✘")} {name,-6} — {must}");
                report.AppendLine($"      나온 줄: {(line.Length > 0 ? line : "(점수 층 줄이 없다)")}");
            }

            report.AppendLine();
            report.AppendLine(bad == 0
                ? "  ✔ 계기가 셋 다 기대대로 반응한다 — 통과·어긋남·미측정."
                : $"  <b>✘ 기대와 다른 경우 {bad}개 — 계기가 안 돈다.</b>");

            Debug.Log(report.ToString());
        }

        [MenuItem("Tools/ProjectBushfire/Probe Score Identity")]
        public static void RunScoreIdentityProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            // 규모 계수 1.0 / 2.0 / 3.0에 해당하는 지금 축의 미션 번호.
            // FireScaleAt = 1 + (미션-1) × 0.25 이므로 1 · 5 · 9다.
            var rungs = new[]
            {
                (scale: 1.0f, mission: 1),
                (scale: 2.0f, mission: 5),
                (scale: 3.0f, mission: 9),
            };

            var report = new StringBuilder();
            report.AppendLine($"[점수 동일성] 시드 {LargeFireSeeds.Length}개 · 표준 편성 · 비화 켬(애셋 그대로 — 「끔」이라고 적혀 있었다, 2026-09-16 정정)");
            report.AppendLine("  규모 계수 축으로 돈다 — 미션 번호는 그 계수를 만드는 수단일 뿐이다.");
            report.AppendLine();

            int mismatches = 0;

            foreach ((float scale, int mission) in rungs)
            {
                report.AppendLine($"── 규모 ×{scale:F1} (지금 축의 미션 {mission}) ──");
                report.AppendLine("   시드     Final    포인트(잘림)   순직감점  차량감점   음수인가");

                var nets = new List<float>();
                int negatives = 0;
                float deepest = 0f;

                foreach (int seed in LargeFireSeeds)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    ScoreParts part = RunMissionWith(config, seed, mission, 0,
                                                     SeasonFleet.ProfileFor(catalog, mission));

                    nets.Add(part.Final);
                    if (part.Final < 0f) { negatives++; deepest = Mathf.Min(deepest, part.Final); }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,5} {1,10:F0} {2,13:F0} {3,10:F0} {4,9:F0} {5,10}",
                        seed, part.Final, part.Clamped,
                        part.crewDeathPenalty, part.truckLossPenalty,
                        part.Final < 0f ? "음수" : ""));
                }

                float mean = 0f;
                foreach (float n in nets) mean += n;
                mean /= nets.Count;

                nets.Sort();

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  평균 {0:F0} · 중앙 {1:F0} · 음수 판 {2}/{3} · 가장 깊은 음수 {4:F0}",
                    mean, nets[nets.Count / 2], negatives, LargeFireSeeds.Length, deepest));
                report.AppendLine();
            }

            // ── 동일성: 벤치 Final == 게임 NetTotal ─────────────────
            //
            // <b>미션 둘에서 돈다.</b> 예전에는 미션 5 하나였는데 그 조건에서는
            // 마을이 안 타서 <c>assetLossPenalty</c>가 12시드 전부 0이었다.
            // 그래서 Final이 그 층을 안 빼고 있는데도 검사가 통과했다 —
            // <b>0끼리 비교하면 어떤 항이 빠져 있어도 차이가 0이다.</b>
            // 미션 9(규모 ×3.0)는 마을이 실제로 탄다.
            foreach (int identityMission in new[] { 5, 9 })
            {
            report.AppendLine($"── 동일성 검사 — 벤치 Final == MissionScore.NetTotal " +
                              $"(미션 {identityMission}) ──");
            report.AppendLine("   시드   벤치 Final   게임 NetTotal      차이   마을감점  순직감점");

            float assetSeen = 0f, deathSeen = 0f, lostSeen = 0f;

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                if (config == null) return;

                // 게임 쪽 값을 직접 얻으려면 판을 다시 돌려야 한다.
                // 같은 시드·같은 설정이면 결정론적이므로 값이 같아야 한다.
                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config,
                                                  SeasonFleet.ProfileFor(catalog, identityMission));
                var mission = new Game.Mission(config, seed);
                AdvanceMissionTo(mission, config, identityMission);

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;
                float nextTruck = 0f, nextAir = 0f;
                int flank = 0;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);
                    units.Tick(step, grid);
                    mission.Tick(step, grid, units, units.Station);

                    if (mission.Phase == Game.MissionPhase.Report) break;
                    if (mission.Phase != Game.MissionPhase.Active) continue;

                    if (mission.ElapsedGameMinutes >= nextTruck)
                    {
                        nextTruck = mission.ElapsedGameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                    }

                    if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                    {
                        nextAir = mission.ElapsedGameMinutes + 5f;
                        OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                    }
                }

                SimConfig again = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                if (again == null) return;

                ScoreParts part = RunMissionWith(again, seed, identityMission, 0,
                                                 SeasonFleet.ProfileFor(catalog, identityMission));

                float diff = part.Final - mission.Score.NetTotal;
                if (Mathf.Abs(diff) > 0.5f) mismatches++;

                assetSeen += part.assetLossPenalty;
                deathSeen += part.crewDeathPenalty + part.truckLossPenalty;
                lostSeen += part.lostPenaltyRaw;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,11:F0} {2,14:F0} {3,9:F1} {4,9:F0} {5,9:F0}{6}",
                    seed, part.Final, mission.Score.NetTotal, diff,
                    part.assetLossPenalty, part.crewDeathPenalty + part.truckLossPenalty,
                    Mathf.Abs(diff) > 0.5f ? "  ← 어긋난다" : ""));
            }

            // <b>0인 층은 검사되지 않은 층이다.</b> 차이가 0이라고 항이 다 맞는
            // 것이 아니다 — 빠진 항의 값이 0이면 차이도 0이다. 실제로 그렇게
            // 두 번 통과했다. 그래서 통과/불통과와 <b>따로</b> 적는다.
            if (assetSeen <= 0.01f)
                report.AppendLine("  ⚠ 마을 감점이 12시드 전부 0이다 — 이 미션에서는 " +
                                  "그 층이 검사되지 않는다");

            if (deathSeen <= 0.01f)
                report.AppendLine("  ⚠ 순직·차량 감점이 12시드 전부 0이다 — 이 미션에서는 " +
                                  "그 층이 검사되지 않는다");

            if (lostSeen <= 0.01f)
                report.AppendLine("  ⚠ 소실 감점(상한 밖 층)이 12시드 전부 0이다 — 이 미션에서는 " +
                                  "그 층이 검사되지 않는다");

            report.AppendLine();
            }

            report.AppendLine(mismatches == 0
                ? "  어긋난 시드 0개 — 벤치가 게임과 같은 값을 본다."
                : $"  <b>어긋난 시드 {mismatches}개 — 벤치가 다른 값을 보고 있다.</b>");

            Debug.Log(report.ToString());
        }


        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 번호별). 이탈 빠름15.
        /// 설정은 <c>Measure Winter Payoff</c>와 같다 — 수익 ×6 · 상한 0.55 ·
        /// 소실 감점 켬. 비화는 <b>켬</b>(애셋 그대로)이다 — 「끔」이라고 적혀 있었는데 BuildMissionConfig는
        /// 비화를 끈 적이 없다(2026-09-16 정정). Winter Payoff 쪽은 끈다 — 그래서 둘의 점수를 직접 대면 안 된다.
        /// </remarks>
        /// <summary>
        /// <b>점수가 무엇으로 이루어져 있고, 잘한 정도를 가르나.</b>
        ///
        /// 계기 셋을 한 표에 놓는다.
        ///
        ///   1. <b>판당 점수</b>       2년짜리 벤치의 점수는 여름2의 판 여러 개를
        ///                             더한 값이다(<c>run.netScore += s.NetTotal</c>).
        ///                             누계를 판 수로 나눈 값이 여기 나오는 값과
        ///                             같은 자릿수여야 한다. 어긋나면 누계가 아니라
        ///                             구조가 달라진 것이다
        ///   2. <b>상한 안팎 층</b>     상한 안(물·대여·출격)이 상한에
        ///                             실제로 걸리는지, 상한 밖(순직·차량·마을·소실)이
        ///                             얼마인지. 층이 무너지면 여기서 보인다.
        ///                             소실은 442370d부터 상한 밖 · 배율 밖이다 — 2026-09-16
        ///                             재측정에서 이 표가 소실을 상한 안 열에 두고
        ///                             상한밖감점/획득에서 빼먹고 있던 것을 고쳤다
        ///   3. <b>가르는가</b>         같은 판을 제때와 방치로 돌려 점수가 벌어지는지
        ///                             본다. <b>이것이 결정적이다</b> — 감점이 거의 0인
        ///                             조건에서 점수가 성과만으로 잘잘못을 가르는지
        ///                             비율이 아니라 두 조건의 차이로 답한다
        ///
        /// 미션 둘을 고른 이유 — 여름2는 미션 8쯤에서 시작해 계속 오른다.
        /// 8은 규모가 아직 오르는 구간이고 14는 규모(3.5)·동시 발화(3)·편성
        /// (MaxMission 11에서 클램프)이 <b>전부 상한에 닿은</b> 구간이다.
        /// 둘이 같으면 여름2 후반이 전부 같은 판이라는 뜻이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Score Layers")]
        public static void RunScoreLayersProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            var missions = new[] { 8, 14 };
            var plays = new[] { (name: "제때", idle: false), (name: "방치", idle: true) };

            var report = new StringBuilder();
            // 머리 글자용 표본 — 판의 config는 아래 루프에서 같은 인자로 다시 만든다. 비화는 그 루프가 끈다.
            SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);
            if (head == null) return;
            report.AppendLine($"[점수 층] 미션 8·14 · 시드 {LargeFireSeeds.Length}개 · " +
                              $"표준 편성 · 이탈 {EvacFastLabel} · {SpotFireLabel(head)} · 수익 ×{head.IgnitionRevenueMultiplier:G} · 상한 {head.LostPenaltyCapFraction:G}");
            report.AppendLine("  Measure Winter Payoff의 여름2와 같은 설정이다 — 그 누계를");
            report.AppendLine("  판 수로 나눈 값과 여기 판당 값이 같은 자릿수여야 한다.");
            report.AppendLine();

            var perf = new StringBuilder();
            perf.AppendLine("── 성과 층 (상한 전) ──");
            perf.AppendLine("  미션 조건    진화점수    지킨땅     도달  통제보너스     수익" +
                            "     성과합   배율      획득");

            var cut = new StringBuilder();
            cut.AppendLine("── 감점 층 ──");
            cut.AppendLine("  미션 조건      물값     대여     출격   상한전합" +
                           "     상한값     적용됨 걸림  │    순직    차량     마을   소실(상한밖)  │   NetTotal");

            var judge = new StringBuilder();
            judge.AppendLine("── 판당 한 줄 ──");
            judge.AppendLine("  미션 조건    평균      중앙       최소       최대  음수판" +
                             "  상한밖감점/획득  상한안감점/획득");

            var meanBy = new Dictionary<string, float>();

            foreach (int mission in missions)
            {
                foreach ((string name, bool idle) in plays)
                {
                    int count = LargeFireSeeds.Length;
                    var configs = new SimConfig[count];
                    var profiles = new Game.PlayerProfile[count];

                    for (int i = 0; i < count; i++)
                    {
                        configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                        if (configs[i] == null) return;

                        // <b>비화를 끈다.</b> 제때/방치가 A/B라 난수가 갈라지면
                        // 차이가 조건 때문인지 갈라짐 때문인지 구별이 안 된다.
                        var tweak = new SerializedObject(configs[i]);
                        tweak.FindProperty("spotFireEnabled").boolValue = false;
                        tweak.ApplyModifiedPropertiesWithoutUndo();

                        profiles[i] = SeasonFleet.ProfileFor(catalog, mission);
                    }

                    ScoreParts[] got = RunMissionsParallel(
                        configs, LargeFireSeeds, mission, 0, BenchParallelDegree, profiles,
                        idle: idle, evacMargin: EvacFastMargin);

                    float suppressed = 0f, land = 0f, arrive = 0f, contain = 0f, revenue = 0f;
                    float raw = 0f, mult = 0f, earned = 0f;
                    float water = 0f, lostRaw = 0f, dozer = 0f, sortie = 0f;
                    float capBefore = 0f, capValue = 0f, capApplied = 0f;
                    float death = 0f, truck = 0f, asset = 0f;
                    int capped = 0, negatives = 0;
                    var finals = new List<float>();

                    foreach (ScoreParts p in got)
                    {
                        suppressed += p.suppressed;
                        land += p.protectedLand;
                        arrive += p.arrival;
                        contain += p.containment;
                        revenue += p.revenue;
                        raw += p.raw;
                        mult += p.multiplier;
                        earned += p.RawTotal;

                        water += p.waterCost;
                        lostRaw += p.lostPenaltyRaw;
                        dozer += p.dozerHire;
                        sortie += p.sortie;
                        capBefore += p.scaleCostRaw;
                        capValue += p.potential * p.settings.capFraction;
                        capApplied += p.scaleCost;
                        if (p.scaleCostRaw > p.scaleCost + 0.5f) capped++;

                        death += p.crewDeathPenalty;
                        truck += p.truckLossPenalty;
                        asset += p.assetLossPenalty;

                        finals.Add(p.Final);
                        if (p.Final < 0f) negatives++;
                    }

                    int n = got.Length;
                    finals.Sort();

                    float mean = 0f;
                    foreach (float f in finals) mean += f;
                    mean /= n;

                    meanBy[$"{mission}/{name}"] = mean;

                    perf.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4} {1,-4} {2,10:F0} {3,9:F0} {4,8:F0} {5,11:F0} {6,8:F0}" +
                        " {7,10:F0} {8,6:F2} {9,9:F0}",
                        mission, name, suppressed / n, land / n, arrive / n,
                        contain / n, revenue / n, raw / n, mult / n, earned / n));

                    cut.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4} {1,-4} {2,9:F0} {3,8:F0} {4,8:F0} {5,10:F0}" +
                        " {6,10:F0} {7,10:F0} {8,3}/{9,-2} │ {10,7:F0} {11,7:F0} {12,8:F0} {13,12:F0}" +
                        " │ {14,10:F0}",
                        mission, name, water / n, dozer / n, sortie / n,
                        capBefore / n, capValue / n, capApplied / n, capped, n,
                        death / n, truck / n, asset / n, lostRaw / n, mean));

                    // 상한 밖은 넷 — 순직 · 차량 · 마을 · 소실(442370d부터).
                    float outside = (death + truck + asset + lostRaw) / n;
                    float inside = capApplied / n;
                    float earn = earned / n;

                    judge.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4} {1,-4} {2,9:F0} {3,9:F0} {4,10:F0} {5,10:F0} {6,5}/{7,-2}" +
                        " {8,15} {9,16}",
                        mission, name, mean, finals[n / 2], finals[0], finals[n - 1],
                        negatives, n,
                        earn > 0f ? $"{outside * 100f / earn:F2}%" : "-",
                        earn > 0f ? $"{inside * 100f / earn:F2}%" : "-"));
                }
            }

            report.Append(perf).AppendLine();
            report.Append(cut).AppendLine();
            report.Append(judge).AppendLine();

            report.AppendLine("── 가르는가 — 제때 대 방치 (차이로만 — 방치가 음수라 배수는 뜻이 없다) ──");
            report.AppendLine("  미션    제때      방치      차이");

            foreach (int mission in missions)
            {
                if (!meanBy.TryGetValue($"{mission}/제때", out float on)) continue;
                if (!meanBy.TryGetValue($"{mission}/방치", out float off)) continue;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:F0} {2,9:F0} {3,9:F0}",
                    mission, on, off, on - off));
            }

            report.AppendLine();
            report.AppendLine("  ── 읽는 법 ──");
            report.AppendLine("    '걸림'은 상한이 실제로 개입한 시드 수다. n/n이면 감점이");
            report.AppendLine("    항상 상한값으로 눌린다는 뜻이고, 그러면 상한 안 감점의");
            report.AppendLine("    크기를 바꿔도 점수가 안 움직인다.");
            report.AppendLine();
            report.AppendLine("    '상한밖감점/획득'이 작으면 순직·차량·마을·소실이 점수를 거의");
            report.AppendLine("    안 움직인다는 뜻이다. 그때 점수를 가르는 것은 성과뿐이고,");
            report.AppendLine("    그것으로 충분한지는 아래 '제때 대 방치'가 답한다.");
            report.AppendLine();
            report.AppendLine("    제때와 방치가 안 갈리면 점수가 잘한 정도를 못 가르는 것이다.");
            report.AppendLine("    갈리면 가르되 감점이 아니라 성과로 가르는 것이다 —");
            report.AppendLine("    둘은 다른 이야기이고 손잡이도 다르다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 5). 마을 유무만 다르다.
        /// </remarks>
        /// <summary>
        /// 마을을 넣으면 지금까지의 수치가 얼마나 흔들리나.
        ///
        /// <b>이것이 이번 작업의 절반이다.</b> 지도 생성을 건드리면 지금까지의
        /// 모든 실측이 그 위에 서 있으므로, 얼마나 움직였는지를 숫자로 남겨야
        /// 나중에 옛 수치를 인용할 때 오차를 알 수 있다.
        ///
        /// 마을은 <c>villageCount</c>로만 끄고 켠다. 0이면 변경 전과 <b>같은
        /// 지도</b>다 — 다른 생성 단계를 하나도 안 건드렸기 때문이다.
        /// 그래서 이 A/B는 마을 하나만의 효과를 잰다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Village A/B")]
        public static void RunVillageAB()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 5;

            var report = new StringBuilder();
            report.AppendLine($"[마을 A/B] 미션 {Mission} · 시드 {LargeFireSeeds.Length}개 · " +
                              "표준 편성 · 비화 켬(애셋 그대로 — 「끔」이라고 적혀 있었다, 2026-09-16 정정)");
            report.AppendLine("  전 = villageCount 0 (변경 전과 같은 지도) · 후 = 4");
            report.AppendLine();

            // ── 1. 마을이 실제로 생겼나 ─────────────────────────────
            report.AppendLine("── 1. 건물 셀이 생겼나 ──");
            report.AppendLine("   시드   건물셀   지도비율   감점배수 5 경로   발화수익 1000 경로");

            int seedsWithBuildings = 0;

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                if (config == null) return;

                var grid = NewGrid(config);

                int buildings = 0;
                float weightSum = 0f;
                bool revenueLive = false;

                for (int y = 0; y < grid.Height; y++)
                {
                    for (int x = 0; x < grid.Width; x++)
                    {
                        FuelType fuel = grid.GetCell(x, y).fuel;
                        if (fuel == null || fuel.LossPenaltyMultiplier <= 1f) continue;

                        buildings++;
                        weightSum += fuel.LossPenaltyMultiplier;
                        if (fuel.IgnitionRevenue > 0f) revenueLive = true;
                    }
                }

                if (buildings > 0) seedsWithBuildings++;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,8} {2,9:F2}% {3,14} {4,18}",
                    seed, buildings, buildings * 100f / (grid.Width * grid.Height),
                    weightSum > 0f ? "산다" : "죽었다",
                    revenueLive ? "산다" : "죽었다"));
            }

            report.AppendLine();
            report.AppendLine($"  건물이 생긴 시드 {seedsWithBuildings}/{LargeFireSeeds.Length}");

            // ── 2. 판 결과가 얼마나 움직이나 ────────────────────────
            report.AppendLine();
            report.AppendLine("── 2. 판 결과 델타 ──");
            report.AppendLine("   시드    소실(전→후)      진화(전→후)     점수(전→후)      판분(전→후)");

            var lostA = new List<float>(); var lostB = new List<float>();
            var supA = new List<float>(); var supB = new List<float>();
            var scoreA = new List<float>(); var scoreB = new List<float>();
            var minsA = new List<float>(); var minsB = new List<float>();

            foreach (int seed in LargeFireSeeds)
            {
                var got = new ScoreParts[2];

                for (int pass = 0; pass < 2; pass++)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;

                    var edit = new SerializedObject(config);
                    edit.FindProperty("villageCount").intValue = pass == 0 ? 0 : 4;
                    edit.ApplyModifiedPropertiesWithoutUndo();

                    got[pass] = RunMissionWith(config, seed, Mission, 0,
                                               SeasonFleet.ProfileFor(catalog, Mission));
                }

                lostA.Add(got[0].lostCells); lostB.Add(got[1].lostCells);
                supA.Add(got[0].suppressedCells); supB.Add(got[1].suppressedCells);
                scoreA.Add(got[0].Final); scoreB.Add(got[1].Final);
                minsA.Add(got[0].gameMinutes); minsB.Add(got[1].gameMinutes);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,7}→{2,-8} {3,6}→{4,-8} {5,8:F0}→{6,-9:F0} {7,7:F1}→{8:F1}",
                    seed, got[0].lostCells, got[1].lostCells,
                    got[0].suppressedCells, got[1].suppressedCells,
                    got[0].Final, got[1].Final,
                    got[0].gameMinutes, got[1].gameMinutes));
            }

            float Mean(List<float> v)
            {
                float sum = 0f;
                foreach (float x in v) sum += x;
                return sum / v.Count;
            }

            float Mid(List<float> v)
            {
                var copy = new List<float>(v);
                copy.Sort();
                return copy[copy.Count / 2];
            }

            string Delta(List<float> a, List<float> b)
            {
                float before = Mean(a), after = Mean(b);
                if (Mathf.Abs(before) < 0.01f) return "      —";

                // 부호를 살린다. 정렬 지정자에는 +를 못 쓴다("{0,+7}"은
                // FormatException이다) — 서식 쪽에 양수/음수 절을 준다.
                float pct = (after - before) * 100f / before;
                return pct.ToString("+0.0;-0.0", CultureInfo.InvariantCulture)
                          .PadLeft(7) + "%";
            }

            report.AppendLine();
            report.AppendLine("── 3. 흔들림 요약 ──");
            report.AppendLine("  항목      전(평균)   후(평균)     변화    전(중앙)  후(중앙)");

            void Row(string name, List<float> a, List<float> b)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-8} {1,9:F0} {2,10:F0} {3,9} {4,10:F0} {5,9:F0}",
                    name, Mean(a), Mean(b), Delta(a, b), Mid(a), Mid(b)));
            }

            Row("소실", lostA, lostB);
            Row("진화", supA, supB);
            Row("점수", scoreA, scoreB);
            Row("판분", minsA, minsB);

            int differing = 0;
            for (int i = 0; i < lostA.Count; i++)
                if (Mathf.Abs(lostA[i] - lostB[i]) > 0.5f) differing++;

            report.AppendLine();
            report.AppendLine($"  결과가 갈린 시드 {differing}/{LargeFireSeeds.Length}");
            report.AppendLine("  이 델타가 '이 커밋 이전 수치'와 이후 수치의 오차다.");
            report.AppendLine("  옛 실측을 인용할 때 이만큼 틀릴 수 있다고 봐야 한다.");

            Debug.Log(report.ToString());
        }


        /// <remarks>편성 무관 — 격자만 본다.</remarks>
        /// <summary>
        /// 자산 고리가 왜 한 셀도 안 깎였나. 세 갈래로 가른다 —
        /// 건물이 없나 · 군집을 못 찾나 · BuildFirebreak가 거부하나.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Asset Ring")]
        public static void RunAssetRingProbe()
        {
            SimConfig config = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (config == null) return;

            var grid = NewGrid(config);

            var report = new StringBuilder();
            report.AppendLine("[자산 고리] 왜 한 셀도 안 깎였나");
            report.AppendLine();

            // ── 1. 연료 분포 ────────────────────────────────────────
            var counts = new Dictionary<string, int>();
            int flammable = 0, zeroFuel = 0;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    string name = cell.fuel != null ? cell.fuel.DisplayName : "(없음)";

                    counts.TryGetValue(name, out int n);
                    counts[name] = n + 1;

                    if (cell.fuel != null && cell.fuel.Flammable) flammable++;
                    if (cell.fuel != null && cell.fuelAmount <= 0f) zeroFuel++;
                }
            }

            report.AppendLine("── 1. 지도 연료 분포 ──");
            foreach (KeyValuePair<string, int> pair in counts)
            {
                FuelType fuel = null;
                for (int i = 0; i < config.FuelBands.Length && fuel == null; i++)
                    if (config.FuelBands[i].fuel != null
                        && config.FuelBands[i].fuel.DisplayName == pair.Key)
                        fuel = config.FuelBands[i].fuel;

                report.AppendLine($"  {pair.Key,-10} {pair.Value,7}셀 · " +
                                  $"감점배수 {(fuel != null ? fuel.LossPenaltyMultiplier : -1f):F1}");
            }
            report.AppendLine($"  가연 {flammable} · 연료 0인 셀 {zeroFuel}");

            // ── 2. 군집을 찾나 ──────────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 2. 건물 군집을 찾나 ──");

            bool found = TryFindAssetCluster(grid, out Vector2Int centre);
            report.AppendLine($"  찾음 {found} · 중심 ({centre.x},{centre.y})");

            // ── 3. BuildFirebreak가 실제로 깎나 ─────────────────────
            report.AppendLine();
            report.AppendLine("── 3. BuildFirebreak 한 번 ──");

            int before = grid.FirebreakCount;
            int one = grid.BuildFirebreak(100, 100, 3, Vector2.up);
            report.AppendLine($"  (100,100) 폭3 → 반환 {one} · " +
                              $"FirebreakCount {before} → {grid.FirebreakCount}");

            // ── 4. 고리 전체 ────────────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 4. CutAssetRing 예산별 ──");

            foreach (int budget in new[] { 300, 600, 1200 })
            {
                var fresh = NewGrid(config);
                int cut = CutAssetRing(fresh, budget);
                report.AppendLine($"  예산 {budget,5} → 깎임 {cut,6} · " +
                                  $"FirebreakCount {fresh.FirebreakCount}");
            }

            Debug.Log(report.ToString());
        }


        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성(미션 5). 방화선은 불이 나기
        /// <b>전에</b> 이미 그어져 있다 — 불도저가 판 중에 파는 것이 아니다.
        /// </remarks>
        /// <summary>
        /// 비화재 계절의 사전 방화선이 여름 성적을 바꾸는가.
        ///
        /// <b>방화선 하나로 한 계절이 성립하는지</b>를 보는 첫 측정이다.
        /// 성립하려면 (1) 효과가 0이 아니어야 하고 (2) 예산에 반응해야 한다.
        /// 예산을 늘려도 안 움직이면 그 계절에 할 일이 없다는 뜻이다.
        ///
        /// <b>이 표는 판 하나의 효과다.</b> 여름 효과는 이것보다 크다 —
        /// 방화선은 판을 넘어 남으므로(ResetForNextFire) 한 번 파 두면 그 여름의
        /// 모든 판이 쓴다. 미션 5 표준 편성 기준 한 여름이 15.1판이므로,
        /// 여기 나온 판당 효과가 그만큼 되풀이된다. <b>다만 발화 지점이 판마다
        /// 다르므로 단순 곱은 아니다</b> — 여러 판을 이어 도는 측정은 별건이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Pre-Season Firebreak")]
        public static void RunPreSeasonFirebreakBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int Mission = 5;
            int[] budgets = { 0, 300, 600, 1200 };

            var report = new StringBuilder();
            report.AppendLine($"[사전 방화선] 미션 {Mission} · 시드 {LargeFireSeeds.Length}개 · " +
                              "표준 편성 · 비화 켬(애셋 그대로 — 「끔」이라고 적혀 있었다, 2026-09-16 정정)");
            report.AppendLine("  건물이 가장 빽빽한 자리 둘레에 폭 3짜리 고리를 두른다.");
            report.AppendLine("  불이 나기 전에 이미 그어져 있다 — 비화재 계절의 결과물이다.");
            report.AppendLine();
            report.AppendLine("  예산(셀)  실제깎임   소실중앙  소실평균  진화중앙  점수평균  건물소실중앙");

            var lostByBudget = new Dictionary<int, List<float>>();

            foreach (int budget in budgets)
            {
                var configs = new SimConfig[LargeFireSeeds.Length];
                var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];

                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                    if (configs[i] == null) return;
                    profiles[i] = SeasonFleet.ProfileFor(catalog, Mission);
                }

                // 실제로 몇 셀이 깎였는지 한 번 재 둔다. 예산과 결과가 다르면
                // 지도 가장자리에 걸렸거나 이미 안 타는 셀이었다는 뜻이다.
                int carved = 0;
                {
                    var probe = NewGrid(configs[0]);
                    carved = CutAssetRing(probe, budget);
                }

                ScoreParts[] runs = RunMissionsParallel(
                    configs, LargeFireSeeds, Mission, 0, BenchParallelDegree, profiles,
                    prepare: grid => CutAssetRing(grid, budget));

                var lost = new List<float>();
                var suppressed = new List<float>();
                var scores = new List<float>();
                var assetLost = new List<float>();

                foreach (ScoreParts run in runs)
                {
                    lost.Add(run.lostCells);
                    suppressed.Add(run.suppressedCells);
                    scores.Add(run.Final);
                    assetLost.Add(run.lostWeight);
                }

                lostByBudget[budget] = new List<float>(lost);

                float Mid(List<float> v) { v.Sort(); return v[v.Count / 2]; }
                float Mean(List<float> v)
                {
                    float sum = 0f;
                    foreach (float x in v) sum += x;
                    return sum / v.Count;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,8} {1,10} {2,10:F0} {3,9:F0} {4,9:F0} {5,9:F0} {6,13:F0}",
                    budget, carved, Mid(lost), Mean(lost), Mid(suppressed),
                    Mean(scores), Mid(assetLost)));
            }

            // ── 시드별 — 이봉분포라 중앙값만으로는 기전을 못 본다 ────
            report.AppendLine();
            report.AppendLine("── 시드별 소실 (0 → 1200) ──");
            report.AppendLine("   시드     예산0     예산300    예산600   예산1200      변화");

            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                float baseline = lostByBudget[0][i];
                float full = lostByBudget[1200][i];

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,9:F0} {2,10:F0} {3,10:F0} {4,10:F0} {5,9:F0}",
                    LargeFireSeeds[i], baseline, lostByBudget[300][i],
                    lostByBudget[600][i], full, full - baseline));
            }

            report.AppendLine();
            report.AppendLine("  효과가 0이거나 예산에 안 반응하면 방화선만으로는");
            report.AppendLine("  비화재 계절이 성립하지 않는다 — 다른 할 일을 찾아야 한다.");
            report.AppendLine("  시드마다 부호가 갈리는 것은 정상이다. 고리가 발화점을");
            report.AppendLine("  가두기도 하고, 발화점이 고리 밖이면 아무 일도 안 한다.");

            Debug.Log(report.ToString());
        }


        /// <summary>
        /// 마을 바람 위쪽 바깥에 불을 놓는다. <b>폭 프로브와 겹긋기 프로브가
        /// 같은 함수를 써야</b> 두 표를 나란히 놓고 견줄 수 있다.
        /// </summary>
        private static bool IgniteUpwind(FireGrid grid, SimConfig config,
                                         FireGrid.AssetCluster village, float ringRadius)
        {
            Vector2 wind = config.WindDirection;
            if (wind.sqrMagnitude < 0.01f) wind = Vector2.right;
            wind.Normalize();

            for (int back = 12; back <= 40; back += 2)
            {
                for (int side = 0; side <= 6; side++)
                {
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        var perp = new Vector2(-wind.y, wind.x) * (side * sign);
                        int x = village.Centre.x
                                + Mathf.RoundToInt(-wind.x * (ringRadius + back) + perp.x);
                        int y = village.Centre.y
                                + Mathf.RoundToInt(-wind.y * (ringRadius + back) + perp.y);

                        if (x < 1 || y < 1 || x >= grid.Width - 1 || y >= grid.Height - 1) continue;
                        if (grid.TryIgnite(x, y)) return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 지금 지도에서 <b>실제로 깎여 있는</b> 셀 수. 탈 수 있는 연료인데 양이 0인 셀이다.
        ///
        /// <c>FirebreakCount</c>를 안 쓴다. 그것은 <c>BuildFirebreak</c>가 불릴 때마다
        /// 무조건 오르므로 <b>같은 셀을 다시 깎으면 두 번 센다</b>(FireGrid.cs:2169 —
        /// 이미 마스크가 켜져 있는지 안 본다). 덧긋기를 재는 데 그 값을 쓰면
        /// "폭이 늘었다"와 "같은 자리를 두 번 팠다"가 같은 숫자로 나온다.
        /// </summary>
        private static int CutCells(FireGrid grid)
        {
            int cut = 0;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    if (cell.fuel == null || !cell.fuel.Flammable) continue;
                    if (cell.fuelAmount <= 0f) cut++;
                }
            }

            return cut;
        }

        /// <summary>
        /// <b>덧긋기가 폭을 늘리는가.</b> 후보 (ㄷ)「폭 1로 두르되 여러 계절에 걸쳐
        /// 덧그어 폭 2를 만든다」가 성립하는지부터 본다.
        ///
        /// 원을 각도로 찍어 만든 고리에 같은 명령을 다시 주면 <b>같은 셀만 다시
        /// 깎여 폭이 안 늘 수 있다.</b> 그러면 (ㄷ)은 후보가 아니라 불가능이다.
        ///
        /// ── 세 가지를 구별해서 낸다 ────────────────────────────────
        /// 명령 수      고리 셀 수. 두 번째 패스가 <b>실행은 됐는지</b>
        /// 반환 true    BuildFirebreak가 참을 돌려준 수. 실행됐다는 증거
        /// 실제 깎임    <c>CutCells</c> 증가분. <b>이것만이 폭이 늘었다는 증거다</b>
        ///
        /// 두 번째 패스에서 명령 수 &gt; 0인데 실제 깎임 증가가 0이면
        /// <b>"무시당한 것이 아니라 같은 셀을 다시 판 것"</b>이다. 둘은 다른 결론이다.
        ///
        /// 세 번째 패스는 <b>반지름을 하나 키운 고리</b>를 긋는다. 같은 고리로는
        /// 안 되더라도 바깥에 한 겹 더 두르면 폭이 느는지 — (ㄷ)의 현실적인 형태다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Firebreak Overdraw")]
        public static void RunFirebreakOverdrawProbe()
        {
            var report = new StringBuilder();
            report.AppendLine($"[덧긋기] 시드 {LargeFireSeeds.Length}개 · 유닛 없음 · 비화 끔");
            report.AppendLine("  폭 1 고리를 긋고, 같은 명령을 한 번 더, 그다음 반지름 +1 고리를 긋는다.");
            report.AppendLine("  'FirebreakCount'는 같은 셀을 다시 깎아도 오르므로 쓰지 않는다 —");
            report.AppendLine("  실제로 깎인 셀 수(연료 0이 된 가연 셀)를 직접 센다.");
            report.AppendLine();
            report.AppendLine("  시드   고리셀  1차 명령/참/깎임   2차 명령/참/깎임   " +
                              "바깥고리 명령/참/깎임  FirebreakCount  겹고리 탄건물/전체");

            int calls1 = 0, true1 = 0, cut1 = 0;
            int calls2 = 0, true2 = 0, cut2 = 0;
            int calls3 = 0, true3 = 0, cut3 = 0;
            int fbCount = 0;
            int penetrated = 0, litRuns = 0;

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                List<FireGrid.AssetCluster> villages = grid.FindAssetClusters();
                if (villages.Count == 0) continue;

                FireGrid.AssetCluster best = villages[0];
                foreach (FireGrid.AssetCluster v in villages)
                    if (v.Cells > best.Cells) best = v;

                List<Vector2Int> ring = VillageRing(grid, best);

                int before = CutCells(grid);

                // 접선을 미리 뽑아 둔다. 1차와 2차가 <b>똑같은 명령</b>이어야
                // "다시 줬는데 안 늘었다"를 말할 수 있다.
                var tangents = new List<Vector2>(ring.Count);

                for (int i = 0; i < ring.Count; i++)
                {
                    Vector2Int a = ring[(i + ring.Count - 1) % ring.Count];
                    Vector2Int b = ring[(i + 1) % ring.Count];
                    tangents.Add(new Vector2(b.x - a.x, b.y - a.y));
                }

                // 1차 — 폭 1.
                int c1 = 0, t1 = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    c1++;
                    if (grid.BuildFirebreak(ring[i].x, ring[i].y, 1, tangents[i]) > 0) t1++;
                }

                int after1 = CutCells(grid);

                // 2차 — 똑같은 명령을 한 번 더.
                int c2 = 0, t2 = 0;
                for (int i = 0; i < ring.Count; i++)
                {
                    c2++;
                    if (grid.BuildFirebreak(ring[i].x, ring[i].y, 1, tangents[i]) > 0) t2++;
                }

                int after2 = CutCells(grid);

                // 3차 — 반지름을 하나 키운 바깥 고리.
                var outer = new List<Vector2Int>();
                int rr = Mathf.CeilToInt(best.Radius) + 3;
                int steps = Mathf.Max(16, Mathf.CeilToInt(2f * Mathf.PI * rr));

                for (int i = 0; i < steps; i++)
                {
                    float angle = i / (float)steps * 2f * Mathf.PI;
                    int x = best.Centre.x + Mathf.RoundToInt(Mathf.Cos(angle) * rr);
                    int y = best.Centre.y + Mathf.RoundToInt(Mathf.Sin(angle) * rr);

                    if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;
                    if (outer.Count > 0 && outer[outer.Count - 1] == new Vector2Int(x, y)) continue;

                    outer.Add(new Vector2Int(x, y));
                }

                int c3 = 0, t3 = 0;
                for (int i = 0; i < outer.Count; i++)
                {
                    Vector2Int a = outer[(i + outer.Count - 1) % outer.Count];
                    Vector2Int b = outer[(i + 1) % outer.Count];
                    c3++;
                    if (grid.BuildFirebreak(outer[i].x, outer[i].y, 1,
                                            new Vector2(b.x - a.x, b.y - a.y)) > 0) t3++;
                }

                int after3 = CutCells(grid);

                // 겹 고리(반지름 +2와 +3에 각각 폭 1)가 실제로 막는가.
                // 폭 2와 두께는 같지만 <b>같은 두께가 같은 방어는 아니다</b> —
                // 두 고리가 각자 각도로 찍혀 구멍 자리가 어긋날 수 있다.
                // Probe Firebreak Width의 폭 2(관통 1/7)와 대 보려고 같은 방식으로 잰다.
                var insideCells = new List<int>();
                int ir = Mathf.CeilToInt(best.Radius) + 1;

                for (int dy = -ir; dy <= ir; dy++)
                {
                    for (int dx = -ir; dx <= ir; dx++)
                    {
                        if (dx * dx + dy * dy > ir * ir) continue;

                        int x = best.Centre.x + dx, y = best.Centre.y + dy;
                        if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;

                        Cell c = grid.GetCell(x, y);
                        if (c.fuel == null || c.fuel.LossPenaltyMultiplier <= 1f) continue;

                        insideCells.Add(y * grid.Width + x);
                    }
                }

                int burnt = 0;
                bool lit = IgniteUpwind(grid, config, best, Mathf.CeilToInt(best.Radius) + 3);

                if (lit)
                {
                    litRuns++;

                    float step = config.TickInterval;
                    float cap = config.MissionLimitGameHours * 60f * 60f / config.FireTimeScale;

                    for (float sim = 0f; sim < cap; sim += step)
                    {
                        grid.Tick(step);
                        if (grid.BurningCount == 0 && grid.SmoulderingCount == 0 && sim > 5f) break;
                    }

                    foreach (int index in insideCells)
                        if (grid.GetCell(index % grid.Width, index / grid.Width).state
                            != CellState.Unburnt) burnt++;

                    if (burnt > 0) penetrated++;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,7} {2,7}/{3,-4}/{4,-5} {5,9}/{6,-4}/{7,-5} " +
                    "{8,11}/{9,-4}/{10,-5} {11,10} {12,8}/{13,-5}",
                    seed, ring.Count,
                    c1, t1, after1 - before,
                    c2, t2, after2 - after1,
                    c3, t3, after3 - after2,
                    grid.FirebreakCount,
                    lit ? burnt.ToString() : "착화실패", insideCells.Count));

                calls1 += c1; true1 += t1; cut1 += after1 - before;
                calls2 += c2; true2 += t2; cut2 += after2 - after1;
                calls3 += c3; true3 += t3; cut3 += after3 - after2;
                fbCount += grid.FirebreakCount;
            }

            int n = LargeFireSeeds.Length;

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  평균          {0,7:F0}/{1,-4:F0}/{2,-5:F0} {3,9:F0}/{4,-4:F0}/{5,-5:F0} " +
                "{6,11:F0}/{7,-4:F0}/{8,-5:F0} {9,14:F0}",
                calls1 / (float)n, true1 / (float)n, cut1 / (float)n,
                calls2 / (float)n, true2 / (float)n, cut2 / (float)n,
                calls3 / (float)n, true3 / (float)n, cut3 / (float)n,
                fbCount / (float)n));

            report.AppendLine();
            report.AppendLine("── 읽는 법 ──");
            report.AppendLine("  2차 '명령'이 0이면 명령이 무시된 것이다.");
            report.AppendLine("  2차 '명령'은 있는데 '깎임'이 0이면 실행은 됐고 같은 셀을 다시 판 것이다");
            report.AppendLine("  — 그러면 같은 고리로는 폭이 안 늘고 (ㄷ)의 그 형태는 불가능이다.");
            report.AppendLine("  바깥고리 '깎임'이 0보다 크면 반지름을 키워 두르는 형태로는 가능하다.");
            report.AppendLine();
            report.AppendLine("  FirebreakCount가 실제 깎임 합계보다 크면 게임 계수기가 재깎기를");
            report.AppendLine("  두 번 세는 것이다. HUD의 '방화선 N셀'이 그만큼 부풀어 있다.");
            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  겹 고리 관통 {0}/{1}판(착화된 것만). Probe Firebreak Width의 " +
                "폭 2가 유효 7시드 중 1이었다 — 그것과 대 볼 값이다.",
                penetrated, litRuns));
            report.AppendLine("  겹 고리가 폭 2보다 나쁘면 같은 두께라도 두 고리의 구멍이");
            report.AppendLine("  어긋나 뚫린다는 뜻이고, 두께만으로는 안 되는 것이 된다.");

            Debug.Log(report.ToString());
        }

        /// <summary>실측 B 한 판. 클러스터 크기 구간별로 건물과 소실을 가른다.</summary>
        private struct ClusterLoss
        {
            public int clusters, buildingCells, burntCells, ringCells;
        }

        /// <summary>
        /// <b>실측 B — 마을 감점이 어느 크기의 클러스터에서 나오나.</b>
        ///
        /// 조각(25셀 미만)을 두르는 데 고리 작업량의 14%가 든다. 그 조각에 건물이
        /// 거의 없으면 빼는 것이 공짜에 가깝고, 많으면 빼는 것은 <b>감점을 사는 것</b>이다.
        ///
        /// <b>25는 자의적인 경계다.</b> 그래서 그 하나로 가르지 않고 구간을 여럿 두어
        /// <b>경계가 어디에 있는지를 표가 보이게</b> 한다. 25가 맞으면 그 근처에서
        /// 밀도가 꺾일 것이고, 안 꺾이면 25는 근거 없는 숫자다.
        ///
        /// 불은 유닛 없이 지른다 — 재는 것이 <b>어디가 타는가</b>이지 진화가 아니다.
        /// 규모는 미션 9(×3.0)로 키운다. 작은 불은 마을에 안 닿아 표가 비어 버린다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Cluster Loss Split")]
        public static void RunClusterLossSplitBench()
        {
            int[] bounds = { 10, 25, 50, 100, int.MaxValue };
            string[] names = { "1~9", "10~24", "25~49", "50~99", "100+" };

            var report = new StringBuilder();
            report.AppendLine($"[클러스터 크기별 소실] 시드 {LargeFireSeeds.Length}개 · " +
                              "유닛 없음 · 비화 끔 · 규모 미션 9(×3.0)");
            report.AppendLine("  건물 셀은 가장 가까운 클러스터 중심에 붙인다 " +
                              "(간격 50셀이라 모호하지 않다).");
            report.AppendLine("  '고리셀'은 그 구간을 두르는 데 드는 작업량이다.");
            report.AppendLine();

            var totals = new ClusterLoss[bounds.Length];

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                grid.SetFireScale(config.FireScaleAt(8));   // 미션 9

                List<FireGrid.AssetCluster> villages = grid.FindAssetClusters();
                if (villages.Count == 0) continue;

                // 건물 셀 → 클러스터. 가장 가까운 중심에 붙인다.
                var owner = new Dictionary<int, int>();

                for (int y = 0; y < grid.Height; y++)
                {
                    for (int x = 0; x < grid.Width; x++)
                    {
                        Cell cell = grid.GetCell(x, y);
                        if (cell.fuel == null || cell.fuel.LossPenaltyMultiplier <= 1f) continue;

                        int pick = -1;
                        float best = float.MaxValue;

                        for (int v = 0; v < villages.Count; v++)
                        {
                            float d = Vector2.Distance(new Vector2(x, y), villages[v].Centre);
                            if (d >= best) continue;
                            best = d;
                            pick = v;
                        }

                        if (pick >= 0) owner[y * grid.Width + x] = pick;
                    }
                }

                // 동시 발화 셋. 한 곳만 지르면 마을 하나만 걸려 표가 얇다.
                var rng = new System.Random(seed);
                for (int k = 0; k < 3; k++)
                    if (grid.TryPickNaturalIgnition(rng, out Vector2Int at)) grid.TryIgnite(at.x, at.y);

                float step = config.TickInterval;
                float cap = config.MissionLimitGameHours * 60f * 60f / config.FireTimeScale;

                for (float sim = 0f; sim < cap; sim += step)
                {
                    grid.Tick(step);
                    if (grid.BurningCount == 0 && grid.SmoulderingCount == 0 && sim > 5f) break;
                }

                // 구간별로 걷는다.
                for (int v = 0; v < villages.Count; v++)
                {
                    int band = 0;
                    while (band < bounds.Length - 1 && villages[v].Cells >= bounds[band]) band++;

                    int rr = Mathf.CeilToInt(villages[v].Radius) + 2;
                    totals[band].clusters++;
                    totals[band].ringCells += Mathf.Max(16, Mathf.CeilToInt(2f * Mathf.PI * rr));
                }

                foreach (KeyValuePair<int, int> pair in owner)
                {
                    int band = 0;
                    int size = villages[pair.Value].Cells;
                    while (band < bounds.Length - 1 && size >= bounds[band]) band++;

                    totals[band].buildingCells++;

                    if (grid.GetCell(pair.Key % grid.Width, pair.Key / grid.Width).state
                        != CellState.Unburnt) totals[band].burntCells++;
                }

                Debug.Log($"[구간] 시드 {seed} 끝 · 마을 {villages.Count}");
            }

            int n = LargeFireSeeds.Length;
            int allBuild = 0, allBurnt = 0, allRing = 0, allClusters = 0;

            foreach (ClusterLoss t in totals)
            {
                allBuild += t.buildingCells;
                allBurnt += t.burntCells;
                allRing += t.ringCells;
                allClusters += t.clusters;
            }

            report.AppendLine("  구간      클러스터  건물셀  건물몫   탄건물  탄몫    탄비율  " +
                              "고리셀  고리몫   건물/고리");

            for (int b = 0; b < bounds.Length; b++)
            {
                ClusterLoss t = totals[b];

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-8} {1,8:F1} {2,7:F1} {3,7:P0} {4,8:F1} {5,6:P0} {6,7:P0} " +
                    "{7,7:F1} {8,7:P0} {9,10:F2}",
                    names[b], t.clusters / (float)n, t.buildingCells / (float)n,
                    allBuild > 0 ? t.buildingCells / (float)allBuild : 0f,
                    t.burntCells / (float)n,
                    allBurnt > 0 ? t.burntCells / (float)allBurnt : 0f,
                    t.buildingCells > 0 ? t.burntCells / (float)t.buildingCells : 0f,
                    t.ringCells / (float)n,
                    allRing > 0 ? t.ringCells / (float)allRing : 0f,
                    t.ringCells > 0 ? t.buildingCells / (float)t.ringCells : 0f));
            }

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  합계      {0,8:F1} {1,7:F1}         {2,8:F1}                {3,7:F1}",
                allClusters / (float)n, allBuild / (float)n,
                allBurnt / (float)n, allRing / (float)n));

            report.AppendLine();
            report.AppendLine("── 읽는 법 ──");
            report.AppendLine("  '건물/고리'가 그 구간을 두르는 값어치다 — 고리 한 셀당 지키는 건물 수.");
            report.AppendLine("  이 값이 구간 사이에서 꺾이는 자리가 진짜 경계다. 25가 아닐 수 있다.");
            report.AppendLine("  '탄몫'이 조각 구간에서 작으면 빼는 것이 싸고, 크면 감점을 사는 것이다.");
            report.AppendLine("  '탄비율'이 구간마다 비슷하면 불은 크기를 안 가리고 태운다는 뜻이라,");
            report.AppendLine("  그때는 건물몫만으로 판단하면 된다.");

            Debug.Log(report.ToString());
        }

        /// <summary>폭 프로브 한 판의 결과.</summary>
        private struct WidthRun
        {
            public int width;
            public int ringCells;        // 고리 자리 수 (폭과 무관한 분모)
            public int carved;           // 실제로 깎인 셀 (폭에 비례해 는다)
            public int insideTotal;      // 고리 안쪽 건물 셀
            public int insideBurnt;      // 그중 탄 것
            public float closestApproach;// 불이 중심에 가장 가까이 온 거리(셀). -1이면 안 왔다
            public bool lit;             // 불이 붙기는 했나. false면 그 시드는 무정보다
            public float ringRadius;
            public float gameMinutes;
            public int burntCells;
        }

        /// <summary>
        /// <b>고리 폭이 원인인가.</b> 판 하나로 답한다.
        ///
        /// 열전달이 8이웃이다(<c>AccumulateHeat</c>의 oy/ox −1..1). 그런데 대원
        /// 방화선 폭은 애셋에서 <b>1</b>이다(불도저는 3). 원을 각도로 찍어 만든
        /// 폭 1짜리 고리는 대각 모서리가 열려 있어 열이 비스듬히 새어 들어간다 —
        /// 그렇다면 겨울에 두른 고리는 원리적으로 못 막는다.
        ///
        /// 그것만 잰다. 마을 하나에 고리를 두르고 <b>바깥에서</b> 불을 붙여
        /// <b>고리 안쪽 건물이 탔는가</b> 하나만 본다.
        ///
        /// ── 조건 넷 (폭 0이 대조군이다) ────────────────────────────
        /// 폭 0은 고리를 아예 안 두른다. <b>이것이 없으면 해석이 안 된다</b> —
        /// "안쪽이 0채 탔다"가 고리가 막은 것인지 불이 애초에 안 온 것인지
        /// 구별할 방법이 없다. 대조군이 타야 나머지 셋의 0이 뜻을 가진다.
        ///
        /// ── 왜 유닛이 없나 ────────────────────────────────────────
        /// 재는 것이 <b>장벽</b>이지 진화가 아니다. 유닛을 넣으면 소방차가 어디로
        /// 가느냐가 결과를 지배하고, 그건 지금 묻는 질문이 아니다.
        ///
        /// ── 왜 비화를 끄나 ────────────────────────────────────────
        /// 불티는 고리를 <b>넘어</b>간다. 그것도 실제 실패 모드지만 "고리가
        /// 관통당하는가"와는 다른 질문이다. 섞으면 폭을 올려도 안 갈리는 결과가
        /// 나오고 원인을 못 가른다. 비화는 별건으로 잰다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Firebreak Width")]
        public static void RunFirebreakWidthProbe()
        {
            int[] widths = { 0, 1, 2, 3 };

            var report = new StringBuilder();
            report.AppendLine($"[방화선 폭] 시드 {LargeFireSeeds.Length}개 · 유닛 없음 · 비화 끔");
            report.AppendLine("  마을 클러스터 하나(건물이 가장 많은 것)에 고리를 두르고");
            report.AppendLine("  바람 위쪽 바깥에서 불을 붙인다. 재는 것은 고리 안쪽 건물이 탔는가 하나다.");
            report.AppendLine("  폭 0은 대조군이다 — 이것이 타야 나머지의 0이 뜻을 가진다.");
            report.AppendLine();

            var byWidth = new Dictionary<int, WidthRun[]>();

            foreach (int width in widths)
            {
                var configs = new SimConfig[LargeFireSeeds.Length];

                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    configs[i] = BuildScoringConfig(LargeFireSeeds[i]);
                    if (configs[i] == null) return;

                    var tweak = new SerializedObject(configs[i]);
                    tweak.FindProperty("spotFireEnabled").boolValue = false;
                    tweak.ApplyModifiedPropertiesWithoutUndo();
                }

                byWidth[width] = RunWidthsParallel(configs, width);
            }

            report.AppendLine("  폭   고리셀  깎은셀   안쪽건물  탄건물  탄비율  " +
                              "관통/유효시드  착화/전체  고리반지름  판길이(게임분)");

            foreach (int width in widths)
            {
                WidthRun[] got = byWidth[width];
                int n = got.Length;

                float ring = 0f, carved = 0f, inside = 0f, burnt = 0f;
                float radius = 0f, minutes = 0f;
                int litCount = 0, informative = 0, penetrated = 0;

                foreach (WidthRun r in got)
                {
                    ring += r.ringCells;
                    carved += r.carved;
                    inside += r.insideTotal;
                    burnt += r.insideBurnt;
                    radius += r.ringRadius;
                    minutes += r.gameMinutes;
                    if (r.lit) litCount++;
                }

                // 무정보 시드를 빼고 센다. 대조군(폭 0)이 안 탄 시드는
                // 불이 애초에 마을에 안 온 것이라 어느 폭에서도 정보가 없다.
                for (int i = 0; i < got.Length; i++)
                {
                    if (byWidth[0][i].insideBurnt <= 0) continue;
                    informative++;
                    if (got[i].insideBurnt > 0) penetrated++;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,2} {1,8:F0} {2,8:F0} {3,10:F1} {4,7:F1} {5,7:P0} " +
                    "{6,8}/{7,-4} {8,8}/{9,-4} {10,10:F1} {11,12:F0}",
                    width, ring / n, carved / n, inside / n, burnt / n,
                    inside > 0f ? burnt / inside : 0f,
                    penetrated, informative, litCount, n, radius / n, minutes / n));
            }

            // ── 시드별. 중앙값 하나로 내면 어느 시드가 왜 갈리는지 안 보인다 ──
            report.AppendLine();
            report.AppendLine("── 시드별 '안쪽 탄 건물 / 안쪽 전체' ──");

            var head = new StringBuilder("  시드   ");
            foreach (int w in widths) head.Append($"     폭{w}  ");
            head.Append("   최근접(폭0)");
            report.AppendLine(head.ToString());

            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                var line = new StringBuilder(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}   ", LargeFireSeeds[i]));

                foreach (int w in widths)
                {
                    WidthRun r = byWidth[w][i];
                    line.Append(string.Format(CultureInfo.InvariantCulture,
                        "{0,4}/{1,-4} ", r.insideBurnt, r.insideTotal));
                }

                line.Append(string.Format(CultureInfo.InvariantCulture,
                    "{0,10:F1}", byWidth[0][i].closestApproach));
                report.AppendLine(line.ToString());
            }

            report.AppendLine();
            report.AppendLine("── 읽는 법 ──");
            report.AppendLine("  폭 0(대조군)이 안 타면 그 시드는 불이 마을에 안 온 것이라 무정보다.");
            report.AppendLine("  폭 0은 타는데 폭 1이 안 타면 폭 1로 충분하다 — 폭이 원인이 아니다.");
            report.AppendLine("  폭 1은 타는데 폭 2에서 갈리면 대각 누출이 맞다.");
            report.AppendLine("  폭 3까지 다 타면 원인은 폭이 아니라 다른 것이다");
            report.AppendLine("  (고리가 마을을 다 못 감쌌거나, 열이 고리를 통째로 넘거나).");
            report.AppendLine();
            report.AppendLine("  '깎은셀'이 폭에 비례해 늘어야 한다. 안 늘면 BuildFirebreak의");
            report.AppendLine("  폭 인자가 안 먹은 것이고, 그러면 이 표 전체가 무의미하다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 폭 하나로 판 하나. <b>Unity API를 안 쓴다.</b>
        ///
        /// 불은 마을 <b>바람 위쪽</b> 바깥에 놓는다. 바람이 마을 쪽으로 불어야
        /// 불이 고리에 닿는다 — 아무 데나 놓으면 대조군조차 안 타서 표가
        /// 통째로 무정보가 된다.
        /// </summary>
        private static WidthRun RunWidthWith(SimConfig config, int width)
        {
            var grid = NewGrid(config);

            // -1로 시작한다. 이른 반환(마을 없음 · 착화 실패)에서 기본값 0이
            // 남으면 "불이 중심까지 왔다"로 읽힌다 — 착화 실패와 정반대의 뜻이다.
            var run = new WidthRun { width = width, closestApproach = -1f, lit = false };

            List<FireGrid.AssetCluster> villages = grid.FindAssetClusters();
            if (villages.Count == 0) return run;

            // 건물이 가장 많은 클러스터. 결정론적이고, 지킬 값어치가 가장 큰 것이다.
            FireGrid.AssetCluster best = villages[0];
            foreach (FireGrid.AssetCluster v in villages)
                if (v.Cells > best.Cells) best = v;

            List<Vector2Int> ring = VillageRing(grid, best);
            run.ringCells = ring.Count;
            run.ringRadius = Mathf.CeilToInt(best.Radius) + 2;

            // 고리 안쪽 건물 셀을 미리 잡아 둔다. 나중에 이 셀들의 끝 상태만 본다.
            var inside = new List<int>();
            int r = Mathf.CeilToInt(best.Radius) + 1;

            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (dx * dx + dy * dy > r * r) continue;

                    int x = best.Centre.x + dx, y = best.Centre.y + dy;
                    if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;

                    Cell cell = grid.GetCell(x, y);
                    if (cell.fuel == null || cell.fuel.LossPenaltyMultiplier <= 1f) continue;

                    inside.Add(y * grid.Width + x);
                }
            }

            run.insideTotal = inside.Count;

            // 고리를 깎는다. 접선 방향으로 주어야 폭이 반지름 방향으로 두꺼워진다.
            if (width > 0)
            {
                for (int i = 0; i < ring.Count; i++)
                {
                    Vector2Int a = ring[(i + ring.Count - 1) % ring.Count];
                    Vector2Int b = ring[(i + 1) % ring.Count];
                    Vector2 along = new Vector2(b.x - a.x, b.y - a.y);

                    run.carved += grid.BuildFirebreak(ring[i].x, ring[i].y, width, along);
                }
            }

            // 바람 위쪽 바깥에 불을 놓는다. 안 붙으면 조금씩 밀어 가며 찾는다.
            Vector2 wind = config.WindDirection;
            if (wind.sqrMagnitude < 0.01f) wind = Vector2.right;
            wind.Normalize();

            bool lit = false;

            for (int back = 12; back <= 40 && !lit; back += 2)
            {
                for (int side = 0; side <= 6 && !lit; side++)
                {
                    for (int sign = -1; sign <= 1 && !lit; sign += 2)
                    {
                        var perp = new Vector2(-wind.y, wind.x) * (side * sign);
                        int x = best.Centre.x + Mathf.RoundToInt(-wind.x * (run.ringRadius + back) + perp.x);
                        int y = best.Centre.y + Mathf.RoundToInt(-wind.y * (run.ringRadius + back) + perp.y);

                        if (x < 1 || y < 1 || x >= grid.Width - 1 || y >= grid.Height - 1) continue;
                        if (!grid.TryIgnite(x, y)) continue;

                        lit = true;
                    }
                }
            }

            if (!lit) return run;
            run.lit = true;

            float step = config.TickInterval;
            float sim = 0f;
            float cap = config.MissionLimitGameHours * 60f * 60f / config.FireTimeScale;

            while (sim < cap)
            {
                grid.Tick(step);
                sim += step;

                if (grid.BurningCount == 0 && grid.SmoulderingCount == 0 && sim > 5f) break;
            }

            run.gameMinutes = sim * config.FireTimeScale / 60f;
            run.burntCells = grid.BurntCount;

            foreach (int index in inside)
            {
                CellState state = grid.GetCell(index % grid.Width, index / grid.Width).state;
                if (state != CellState.Unburnt) run.insideBurnt++;
            }

            // 불이 중심에 가장 가까이 온 거리. 대조군이 안 탔을 때
            // "불이 아예 안 왔다"와 "왔는데 안 탔다"를 가른다.
            run.closestApproach = float.MaxValue;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    if (grid.GetCell(x, y).state == CellState.Unburnt) continue;

                    float d = Vector2.Distance(new Vector2(x, y), best.Centre);
                    if (d < run.closestApproach) run.closestApproach = d;
                }
            }

            if (run.closestApproach == float.MaxValue) run.closestApproach = -1f;
            return run;
        }

        private static WidthRun[] RunWidthsParallel(SimConfig[] configs, int width)
        {
            int count = configs.Length;
            var results = new WidthRun[count];
            int degree = Mathf.Clamp(4, 1, System.Environment.ProcessorCount);

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
            };

            for (int start = 0; start < count; start += degree)
            {
                int from = start;
                int to = Mathf.Min(count, start + degree);

                System.Exception failure = null;

                System.Threading.Tasks.Parallel.For(from, to, options, k =>
                {
                    try { results[k] = RunWidthWith(configs[k], width); }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });

                if (failure != null)
                {
                    Debug.LogError($"[폭] 묶음에서 예외: {failure.GetType().Name} {failure.Message}");
                    throw failure;
                }
            }

            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "[폭] 폭 {0} · {1}판 끝", width, count));

            return results;
        }

        /// <summary>겨울에 무엇을 시키나. 실측 A의 조건 셋이다.</summary>
        private enum WinterWork
        {
            /// <summary>(가) 겨울은 있는데 아무 명령도 안 한다.</summary>
            None,
            /// <summary>(나) 마을 고리를 두른다. 지금 정책 그대로 — 클러스터 전부.</summary>
            Rings,
            /// <summary>
            /// (다) 겨울이 사실상 없다. <b>겨울 창을 1게임분으로 줄인다.</b>
            ///
            /// 달력에서 계절을 빼지 않는 이유 — 그러려면 Mission을 고쳐야 하고,
            /// 그러면 (가)와 (다)가 <b>다른 코드</b>를 지나게 되어 무엇이 차이를
            /// 만들었는지 못 가른다. 창 길이만 바꾸면 지나는 경로가 같다.
            /// </summary>
            NoWinter,
        }

        /// <summary>실측 A 한 판(2년치)의 결과. <b>여름2만 잰다.</b></summary>
        private struct PayoffRun
        {
            public int summer2Fires;
            public int assetLostCells;      // 여름2 마을 소실 합계
            public float assetLossPenalty;  // 여름2 마을 감점 합계
            public int crewDeaths;
            public float netScore;          // 여름2 점수 합계 (바닥에 안 자른 값)

            /// <summary>
            /// 점수 층 항등식이 실제 값 위에서 돌게 하는 셋.
            /// <b>안 채우면 0끼리 비교해 「미측정」으로 찍힌다</b> —
            /// 소실 항등식에서 이미 한 번 겪은 자리다(그때는 ✔까지 붙었다).
            /// </summary>
            public float earnedSum, capSum, outsideSum;

            /// <summary>
            /// 커버리지의 소실 항등식이 쓰는 값 넷. <b>손으로 만든 ScoreParts에
            /// 이것을 안 담으면 항등식이 0끼리 비교해 통과하고 ✔를 찍는다.</b>
            /// 0을 통과로 읽는 것이 이 프로젝트가 되풀이한 함정이다.
            /// </summary>
            public float lostCells, lostWeight, assetLostWeight;

            public int winterCrewCellsCut;  // 겨울에 대원이 실제로 깎은 셀
            public int winterRingsDone;     // 겨울 끝에 완성된 고리
            public int clusters;
            public int ringCells;
            public int firebreakAtSummer2;  // 여름2가 시작될 때 지도에 선 방화선

            public int transitions;
            public bool complete;

            /// <summary>
            /// 여름2에서 출동·항공 명령이 실제로 걸린 횟수.
            /// <b>0이면 그 판은 아무도 안 싸운 것이다.</b> 게이트가 판을 넘어
            /// 얼어붙는 결함을 한 번 겪었고, 그때 표에는 아무 표시도 안 났다.
            /// 그래서 숫자로 드러나게 표에 같이 찍는다.
            /// </summary>
            public int summer2Dispatches, summer2AirOrders;

            public ScoreParts.Coverage coverage;
            public ScoreParts.Settings settings;
        }

        /// <summary>
        /// 여름1 → 겨울 → 여름2를 돌고 <b>여름2만</b> 잰다.
        ///
        /// <b>Unity API를 안 쓴다</b> — 워커 스레드에서 돌아야 한다.
        ///
        /// ── 왜 여름1이 필요한가 ────────────────────────────────────
        /// 여름2가 <b>겪은 해 뒤</b>의 여름이어야 한다. 미션 번호와 편성이 한 해만큼
        /// 올라가 있어야 마을이 실제로 위협받는 크기의 불이 온다. 미션 1부터
        /// 시작하면 여름2는 미션 7~13 구간이고, 그 구간이 마을이 타는 구간이다.
        ///
        /// <b>여름1은 지도에 아무것도 안 남긴다.</b> 여름에는 대원에게 방화선을
        /// 안 시키고(그것이 성립하지 않는다는 결론이 이미 있다), ResetForNextFire가
        /// 방화선 말고는 다 지운다. 그래서 세 조건의 여름1은 서로 같다 —
        /// 갈라지는 것은 겨울부터다.
        ///
        /// ── (가)와 (다)는 같아야 한다 ──────────────────────────────
        /// 겨울은 불을 안 붙이므로 Mission의 난수를 안 쓰고, 전환에서 SimClock이
        /// 0으로 돌아간다. 그래서 겨울 <b>길이</b>는 여름2에 아무 영향이 없어야
        /// 한다. 둘이 갈리면 계절이 뭔가를 새게 하는 것이고, 그 자체가 결함이다.
        /// </summary>
        private static PayoffRun RunTwoYearsWith(SimConfig config, int seed, int startMission,
                                                 Game.ShopCatalog catalog, WinterWork work)
        {
            var grid = NewGrid(config, startMission);

            var scoreProfile = new Game.PlayerProfile(catalog);
            Game.PlayerProfile fleet = SeasonFleet.ProfileFor(catalog, startMission);

            var units = new Units.UnitManager(grid, config, fleet);
            var mission = new Game.Mission(config, seed, scoreProfile);
            AdvanceMissionTo(mission, config, startMission);

            units.PlanHoldSeconds = config.PlanHoldSecondsFor(mission.Season.IsFireSeason);
            units.CrewFirebreakWidth =
                config.CrewFirebreakWidthFor(mission.Season.IsFireSeason);

            var run = new PayoffRun();

            // 고리는 한 번만 만든다. 건물은 판이 바뀌어도 안 없어진다
            // (ResetForNextFire가 baseFuelAmount로 되돌린다).
            List<FireGrid.AssetCluster> villages = grid.FindAssetClusters();
            var rings = new List<Vector2Int>[villages.Count];

            for (int i = 0; i < villages.Count; i++)
            {
                rings[i] = VillageRing(grid, villages[i]);
                run.ringCells += rings[i].Count;
            }

            run.clusters = villages.Count;

            var claim = new int[villages.Count];
            for (int i = 0; i < claim.Length; i++) claim[i] = -1;

            float step = config.TickInterval;
            float nextTruck = 0f, nextAir = 0f;
            float sim = 0f;
            int flank = 0;
            int winterCutStart = 0;

            Game.MissionPhase lastPhase = mission.Phase;

            // 2년치가 판제한까지 가도 이 안에 끝난다. 안 끝나면 complete가 false다.
            const float SimCap = 20000f;

            while (sim < SimCap)
            {
                bool fireSeason = mission.Season.IsFireSeason;

                if (fireSeason && mission.Phase == Game.MissionPhase.Active)
                {
                    if (mission.ElapsedGameMinutes >= nextTruck)
                    {
                        nextTruck = mission.ElapsedGameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                        if (mission.Season.Year == 2) run.summer2Dispatches++;
                    }

                    if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                    {
                        nextAir = mission.ElapsedGameMinutes + 5f;
                        OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                        if (mission.Season.Year == 2) run.summer2AirOrders++;
                    }

                    EvacuateEndangered(grid, units, config, EvacFastMargin);
                }

                // 겨울 명령. 놀고 있는 분대에게 가장 가까운 미완 고리를 준다 —
                // Measure Winter Length와 같은 정책이다. 도보만 쓴다.
                if (!fireSeason && work == WinterWork.Rings)
                {
                    for (int c = 0; c < units.Crews.Count; c++)
                    {
                        Units.CrewSquad crew = units.Crews[c];
                        if (crew.Lost) continue;
                        if (crew.PlanIndex < crew.PlannedCells.Count) continue;

                        // <b>큰 클러스터부터.</b> 「건물/고리」가 0.37 → 0.56 →
                        // 0.86 → 1.49로 꺾이지 않고 단조 증가하므로(실측 B)
                        // 큰 것부터가 항상 최적이고, 그러면 범위를 미리 자를
                        // 필요가 없다. 시간이 끝나는 자리가 곧 범위가 된다.
                        //
                        // 정렬 기준은 <b>크기 하나뿐이다.</b> 거리를 섞으면
                        // 분대 위치가 범위를 정하게 되고, 그건 다른 정책이다.
                        int pick = -1;
                        int biggest = -1;

                        for (int v = 0; v < villages.Count; v++)
                        {
                            if (claim[v] >= 0 && claim[v] != c) continue;
                            if (RingCut(grid, rings[v])) continue;
                            if (villages[v].Cells <= biggest) continue;

                            biggest = villages[v].Cells;
                            pick = v;
                        }

                        if (pick < 0) continue;

                        claim[pick] = c;
                        crew.OrderFirebreak(rings[pick]);
                    }
                }

                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);
                sim += step;

                // 여름2의 판만 센다. 정산은 Active → Report 전이 한 곳에서만 난다.
                if (lastPhase != Game.MissionPhase.Report
                    && mission.Phase == Game.MissionPhase.Report
                    && mission.Season.Year == 2 && mission.Season.IsFireSeason)
                {
                    Game.MissionScore s = mission.Score;

                    run.summer2Fires++;
                    run.assetLostCells += s.AssetLostCells;
                    run.assetLossPenalty += s.AssetLossPenalty;
                    run.crewDeaths += s.CrewDeaths;
                    run.netScore += s.NetTotal;

                    // 점수 층 항등식용. 아래 손으로 만드는 ScoreParts에 담긴다.
                    // 상한 밖은 넷이다 — 순직 · 차량 · 마을 · 소실(442370d부터 상한 밖 · 배율 밖).
                    // 소실을 빠뜨린 채 돌린 2026-09-16 재측정에서 항등식이 ✘(차이 368,255)로 잡았다 —
                    // 「층을 늘리는 커밋은 그 층을 쓰는 곳을 같이 세야 한다」의 세 번째 사례. 결과(netScore)는
                    // s.NetTotal을 그대로 더하므로 안 흔들렸고, 어긋난 것은 이 검산 줄뿐이었다.
                    run.earnedSum += s.RawScore * s.Multiplier;
                    run.capSum += s.ScaleCost;
                    run.outsideSum += s.CrewDeathPenalty + s.TruckLossPenalty
                                      + s.AssetLossPenalty + s.LostPenaltyBeforeCap;
                    run.lostCells += s.LostCells;
                    run.lostWeight += s.LostLossWeight;
                    run.assetLostWeight += s.AssetLostWeight;
                }

                lastPhase = mission.Phase;

                int yearBefore = mission.Season.Year;

                Game.CalendarStep advanced = mission.TryAdvanceCalendar();
                if (advanced == Game.CalendarStep.None) continue;

                if (advanced != Game.CalendarStep.NextFire) run.transitions++;

                // 여름2가 끝났다. 두 번째 겨울로 넘어가기 전에 멈춘다.
                if (advanced == Game.CalendarStep.EnterOffSeason && yearBefore == 2)
                {
                    run.complete = true;
                    break;
                }

                if (advanced == Game.CalendarStep.EnterOffSeason)
                {
                    // 겨울에 들어간다. 여기서부터 깎이는 셀이 겨울 몫이다.
                    winterCutStart = units.CrewCellsCut;
                }

                if (advanced == Game.CalendarStep.EnterFireSeason)
                {
                    // 겨울이 끝났다. 겨울 성과를 걷는다 — 유닛을 갈아 끼우기 전에.
                    run.winterCrewCellsCut += units.CrewCellsCut - winterCutStart;

                    for (int v = 0; v < villages.Count; v++)
                        if (RingCut(grid, rings[v])) run.winterRingsDone++;

                    run.firebreakAtSummer2 = grid.FirebreakCount;
                }

                if (advanced == Game.CalendarStep.NextFire)
                    fleet = SeasonFleet.ProfileFor(catalog, mission.MissionIndex + 1);

                // 러너와 같은 세 줄.
                grid.ResetForNextFire();
                units = new Units.UnitManager(grid, config, fleet);
                units.PlanHoldSeconds =
                    config.PlanHoldSecondsFor(mission.Season.IsFireSeason);
                units.CrewFirebreakWidth =
                    config.CrewFirebreakWidthFor(mission.Season.IsFireSeason);

                // <b>게이트를 같이 되돌린다.</b> 비교 대상인 ElapsedGameMinutes는
                // phaseClock 기반이라 판마다 0으로 돌아가는데(Mission.cs), 임계값만
                // 판을 넘어 남으면 다음 판은 그 임계에 닿을 때까지 명령을 못 받는다.
                // 판제한(480)까지 간 판이 한 번 나오면 임계가 490이 되어
                // <b>그 뒤 모든 판에서 출동이 영영 안 걸린다.</b>
                // 여름2가 헬기 0출격·소방차 재배치 0회로 측정됐던 원인이다.
                nextTruck = 0f;
                nextAir = 0f;
            }

            run.coverage = CoverageOf(grid, units, config);
            run.coverage.seasonTransitions = run.transitions;
            run.coverage.winterCrewCellsCut = run.winterCrewCellsCut;
            run.settings = SettingsOf(config, startMission);
            return run;
        }

        [MenuItem("Tools/ProjectBushfire/Measure Winter Payoff (none)")]
        public static void RunWinterPayoffNone() => RunWinterPayoff(WinterWork.None);

        [MenuItem("Tools/ProjectBushfire/Measure Winter Payoff (rings)")]
        public static void RunWinterPayoffRings() => RunWinterPayoff(WinterWork.Rings);

        [MenuItem("Tools/ProjectBushfire/Measure Winter Payoff (no winter)")]
        public static void RunWinterPayoffNoWinter() => RunWinterPayoff(WinterWork.NoWinter);

        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성, 판마다 커진다. 이탈 빠름15.
        /// 여름에는 대원에게 방화선을 안 시킨다 — 그것이 성립하지 않는다는 결론이
        /// 이미 있고, 여기서 시키면 겨울 효과와 섞인다.
        /// </remarks>
        /// <summary>
        /// <b>실측 A — 겨울이 값어치가 있는가.</b> 계절 도입 전체의 근거다.
        ///
        /// 겨울에 두른 방화선이 <b>다음 여름</b>의 마을 소실을 줄이나.
        /// 여름1 → 겨울 → 여름2를 돌고 여름2만 잰다.
        ///
        ///   (가) none       겨울은 있는데 아무 명령도 안 한다
        ///   (나) rings      겨울에 마을 고리를 두른다 (지금 정책, 클러스터 전부)
        ///   (다) no winter  겨울 창을 1게임분으로 줄인다 — 사실상 없다
        ///
        /// <b>(나) − (가)가 겨울의 값어치다.</b> 못 이기면 겨울 할 일 설계는
        /// 시작할 자리가 없다.
        ///
        /// <b>(가) − (다)는 0이어야 한다.</b> 겨울은 불을 안 붙이므로 Mission의
        /// 난수를 안 쓰고 전환에서 SimClock이 0으로 돌아간다. 겨울 길이가 여름2를
        /// 바꾸면 계절이 뭔가를 새게 하는 것이고, 그 자체가 결함이다.
        ///
        /// <b>조건별로 쪼개 놓았다.</b> 2년치는 한 해짜리의 두 배라 셋을 한
        /// 프로세스에서 돌리면 한 번 죽을 때 전부 잃는다.
        /// </summary>
        private static void RunWinterPayoff(WinterWork work)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const int StartMission = 1;

            string name = work switch
            {
                WinterWork.None => "(가) 겨울 · 명령 없음",
                WinterWork.Rings => "(나) 겨울 · 마을 고리",
                _ => "(다) 겨울 없음",
            };

            var configs = new SimConfig[LargeFireSeeds.Length];

            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                if (configs[i] == null) return;

                var tweak = new SerializedObject(configs[i]);

                // <b>비화를 끈다.</b> A/B에서 비화를 켜 두면 연소 셀마다 난수를
                // 뽑으므로 행동이 조금만 달라져도 화재 전개가 통째로 갈린다
                // (CLAUDE.md 「A/B 비교」). 겨울에 방화선을 그으면 여름2 전개가
                // 갈라지고, 그러면 (나)−(가)가 겨울 효과인지 난수 갈라짐인지
                // 구별이 안 된다. 이것이 켜진 채로 한 번 돌렸다.
                tweak.FindProperty("spotFireEnabled").boolValue = false;

                if (work == WinterWork.NoWinter)
                    tweak.FindProperty("winterGameMinutes").floatValue = 1f;

                tweak.ApplyModifiedPropertiesWithoutUndo();
            }

            var report = new StringBuilder();
            report.AppendLine($"[겨울 값어치] {name} · 시드 {LargeFireSeeds.Length}개 · " +
                              $"미션 {StartMission}부터 2년 · 여름2만 잰다 · {SpotFireLabel(configs[0])} · " +
                              $"수익 ×{configs[0].IgnitionRevenueMultiplier:G} · 상한 {configs[0].LostPenaltyCapFraction:G}");
            report.AppendLine($"  겨울 창 {configs[0].WinterGameMinutes:F0}게임분 · " +
                              $"여름 창 {configs[0].SummerGameMinutes:F0}게임분");
            report.AppendLine("  여름에는 대원에게 방화선을 안 시킨다 — 겨울 효과와 섞이지 않게.");
            report.AppendLine();

            // <b>설정 머리를 먼저 찍는다.</b> 이 벤치는 두 시간이 걸린다 —
            // 설정이 틀렸다는 것을 끝나고 알면 그 두 시간이 통째로 버려진다.
            // 끝에서 한 번 더 찍히지만 그것은 결과와 같이 읽는 용도다.
            Debug.Log("[겨울 값어치] 시작 전 설정 확인"
                      + System.Environment.NewLine
                      + DescribeSettings(SettingsOf(configs[0], StartMission),
                                         $"이탈 {EvacFastLabel} · 표준 편성(판마다 증가) · " +
                                         $"겨울 {name} · 여름 대원 명령 없음 · " +
                                         "겨울 고리는 큰 클러스터부터"));

            PayoffRun[] got = RunPayoffsParallel(configs, LargeFireSeeds, StartMission,
                                                 catalog, work);

            report.AppendLine("  시드   여름2화재  마을소실  마을감점   순직   점수      " +
                              "겨울깎음  고리완성/전체  여름2시작 방화선  출동/항공");

            float lost = 0f, penalty = 0f, deaths = 0f, score = 0f, fires = 0f;
            float wcut = 0f, wrings = 0f, clusters = 0f, fb = 0f;
            int done = 0;
            var scores = new List<float>();
            var lostList = new List<float>();

            for (int i = 0; i < got.Length; i++)
            {
                PayoffRun r = got[i];

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,10} {2,9} {3,9:F0} {4,6} {5,9:F0} {6,9} {7,8}/{8,-5} " +
                    "{9,12} {10,5}/{11,-4}{12}",
                    LargeFireSeeds[i], r.summer2Fires, r.assetLostCells, r.assetLossPenalty,
                    r.crewDeaths, r.netScore, r.winterCrewCellsCut,
                    r.winterRingsDone, r.clusters, r.firebreakAtSummer2,
                    r.summer2Dispatches, r.summer2AirOrders,
                    r.complete ? "" : "  ✘미완"));

                fires += r.summer2Fires;
                lost += r.assetLostCells;
                penalty += r.assetLossPenalty;
                deaths += r.crewDeaths;
                score += r.netScore;
                wcut += r.winterCrewCellsCut;
                wrings += r.winterRingsDone;
                clusters += r.clusters;
                fb += r.firebreakAtSummer2;
                if (r.complete) done++;

                scores.Add(r.netScore);
                lostList.Add(r.assetLostCells);
            }

            int n = got.Length;
            scores.Sort();
            lostList.Sort();

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  평균 {0,9:F1} {1,9:F1} {2,9:F0} {3,6:F1} {4,9:F0} {5,9:F0} " +
                "{6,8:F1}/{7,-5:F1} {8,12:F0}",
                fires / n, lost / n, penalty / n, deaths / n, score / n,
                wcut / n, wrings / n, clusters / n, fb / n));

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  중앙 마을소실 {0:F0} · 점수 {1:F0} · 완주 {2}/{3}",
                lostList[lostList.Count / 2], scores[scores.Count / 2], done, n));

            // 커버리지·설정 머리. ScoreParts를 빌려 쓴다 — 이 벤치는 RunMissionWith를
            // 안 지나므로 손으로 채운다.
            var parts = new List<ScoreParts>();
            foreach (PayoffRun r in got)
                parts.Add(new ScoreParts
                {
                    coverage = r.coverage,
                    settings = r.settings,

                    // 소실 항등식이 실제 값 위에서 돌게 채운다. 안 채우면
                    // 0 >= -0.5가 참이라 검사가 통과하고 ✔를 찍는다.
                    assetLostCells = r.assetLostCells,
                    assetLostWeight = r.assetLostWeight,
                    assessedLostCells = r.lostCells,
                    assessedLostWeight = r.lostWeight,

                    // 점수 층 항등식도 같은 이유로 채운다.
                    //
                    // <b>두 곳을 뭉갠다. 항등식에만 쓰이므로 안전하다.</b>
                    //   raw × multiplier   PayoffRun이 곱한 값만 들고 있어
                    //                      raw에 담고 배율을 1로 둔다
                    //   상한 밖 셋         순직·차량·마을을 합쳐 crewDeathPenalty
                    //                      하나에 담는다
                    // DescribeCoverage에서 이 셋을 읽는 곳은 항등식 한 줄뿐이고
                    // 거기서 셋을 더해 쓰므로 합만 맞으면 된다. <b>다른 곳에서
                    // 이 필드를 읽게 되면 그때 갈라 담을 것.</b>
                    raw = r.earnedSum,
                    multiplier = 1f,
                    scaleCost = r.capSum,
                    crewDeathPenalty = r.outsideSum,
                    netTotal = r.netScore,
                });

            report.AppendLine();
            report.Append(DescribeCoverage(parts, configs[0],
                $"이탈 {EvacFastLabel} · 표준 편성(판마다 증가) · 겨울 {name} · 여름 대원 명령 없음"));

            report.AppendLine();
            report.AppendLine("  ── 읽는 법 ──");
            report.AppendLine("    (나) − (가) = 겨울의 값어치. 마을소실·마을감점이 줄어야 한다.");
            report.AppendLine("    (가) − (다) = 0이어야 한다. 갈리면 겨울 길이가 여름2를");
            report.AppendLine("    바꾸는 것이고, 그건 계절이 무언가를 새게 한다는 뜻이다.");
            report.AppendLine("    '겨울깎음'이 0인데 조건이 (나)면 겨울 명령이 안 돈 것이다.");
            report.AppendLine("    '출동/항공'이 0이면 여름2를 아무도 안 싸운 것이다 —");
            report.AppendLine("    그 표는 표준 편성 성적이 아니라 방치 성적이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// <b>병렬도를 8이 아니라 4로 낮춘다.</b> 2년치 판은 한 판짜리의 열두 배라
        /// 워커가 오래 살아 있고, 8워커로 돌렸더니 유니티가 조용히 죽었다
        /// (조건 셋 중 둘이 0행, 하나가 8행에서 끊겼다. 예외도 크래시 덤프도 없다).
        /// 가용 메모리가 7GB뿐이고 다른 프로젝트의 유니티가 같이 뜬다.
        ///
        /// 벽시계로는 손해가 거의 없다 — 병렬이 이미 메모리 대역에서 막혀
        /// 8에서 3배로 평평해지기 때문이다(CLAUDE.md 「벤치 구조」).
        /// </summary>
        private const int PayoffParallelDegree = 4;

        private static PayoffRun[] RunPayoffsParallel(SimConfig[] configs, int[] seeds,
                                                      int startMission,
                                                      Game.ShopCatalog catalog, WinterWork work)
        {
            int count = configs.Length;
            var results = new PayoffRun[count];
            int degree = Mathf.Clamp(PayoffParallelDegree, 1,
                                     System.Environment.ProcessorCount);

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
            };

            for (int start = 0; start < count; start += degree)
            {
                int from = start;
                int to = Mathf.Min(count, start + degree);

                System.Exception failure = null;

                System.Threading.Tasks.Parallel.For(from, to, options, k =>
                {
                    try
                    {
                        results[k] = RunTwoYearsWith(configs[k], seeds[k], startMission,
                                                     catalog, work);
                    }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });

                if (failure != null)
                {
                    Debug.LogError($"[겨울 값어치] {from}~{to - 1}번 묶음에서 예외: " +
                                   failure.GetType().Name + " " + failure.Message);
                    throw failure;
                }

                for (int k = from; k < to; k++)
                {
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[겨울 값어치] {0}/{1} · 시드 {2} · 여름2 화재 {3} · 마을소실 {4} · " +
                        "순직 {5} · 점수 {6:F0} · 겨울깎음 {7} · 고리 {8}/{9}{10}",
                        k + 1, count, seeds[k], results[k].summer2Fires,
                        results[k].assetLostCells, results[k].crewDeaths,
                        results[k].netScore, results[k].winterCrewCellsCut,
                        results[k].winterRingsDone, results[k].clusters,
                        results[k].complete ? "" : " (미완)"));
                }
            }

            return results;
        }

        /// <summary>한 해(여름+겨울)를 돈 결과.</summary>
        private struct YearRun
        {
            public float overflowGameMinutes; // 창이 닫힌 뒤 진행 중이던 판이 더 먹은 분
            public float simSeconds;          // 1배속에서는 이것이 곧 실시간 초다
            public int nextFireSteps;         // 같은 여름 안에서 다음 화재로 넘어간 횟수
            public int settlements;           // 정산 수. nextFireSteps + 1이어야 한다
            public int transitions;           // 계절 전환. 2여야 한다
            public int summerPlanHoldTicks;   // 여름에 보존이 걸린 틱 — 0이어야 한다
            public int winterPlanHoldTicks;   // 겨울에 걸린 틱 — 0보다 커야 한다
            public float pointsAtWinter;      // 겨울 진입 시 누적 점수
            public float pointsAtEnd;         // 한 해 끝 누적 점수. 위와 같아야 한다

            /// <summary>
            /// 연차 축이 없다는 사실의 계기(Y2). 한 여름 안에서 미션 번호가
            /// 어디까지 가고 규모·동시 발화가 상한에 닿는지 본다.
            /// 겨울이 지나도 리셋되지 않으므로 다음 해 첫 불이 여기서 이어진다.
            /// </summary>
            public int missionAtSummerEnd;
            public float fireScaleAtSummerEnd;
            public int simultaneousAtSummerEnd;

            /// <summary>
            /// 출동·항공 명령이 실제로 걸린 횟수, 그리고 판마다 <b>첫 명령이 걸린
            /// 시각</b>의 합과 그 표본 수.
            ///
            /// <b>지연 조건에서 이 셋이 계기다.</b> 게이트가 얼어붙으면 명령이 0이
            /// 되는데 표에서는 그것이 「방치」와 구별되지 않는다 — 실제로 한 번
            /// 겪었고(63604bc) 그때 표에 아무 표시도 안 났다.
            ///
            /// 첫 명령 시각은 <b>지연이 실제로 걸렸다는 증거</b>다. 지연 N분이면
            /// 이 평균이 N 근처여야 한다. 0이 나오면 지연이 안 걸린 것이고,
            /// N보다 훨씬 크면 게이트가 판을 넘어 남은 것이다.
            /// </summary>
            public int dispatches, airOrders, missionsWithOrder;
            public float firstOrderSum;

            /// <summary>
            /// 한 해 동안 판마다의 <c>NetTotal</c> 합. <b>바닥에 안 자른다</b> —
            /// <c>pointsAtEnd</c>(누적 포인트)는 판마다 <c>Max(0,…)</c>로 잘리므로
            /// 「간신히 졌다」와 「참패했다」가 같은 0이 된다.
            ///
            /// 첫 명령 시각을 재는 데 이것이 필요하다. 첫 명령이 늦으면 판이 길어져
            /// 화재 건수가 줄고, 건수만 보면 「판이 적으니 편하다」로 읽힌다.
            /// 점수를 같이 봐야 그 판들이 어떻게 끝났는지 안다.
            /// </summary>
            public float netScoreSum;

            /// <summary>
            /// 한 해 마을(건물) 소실 셀과 순직. <b>겨울 질문과 이어지는 열이다.</b>
            /// 「겨울 고리가 값어치 없다」는 결론의 이유가 「제때 출동하면 불이
            /// 마을에 닿기 전에 잡힌다」였다. 지연을 넣어 마을이 타기 시작하면
            /// 그 결론의 전제가 흔들린다.
            /// </summary>
            public int assetLostCells, crewDeaths;
        }

        /// <summary>
        /// 한 해를 돈다. 여름 창이 닫히고, 진행 중이던 판이 끝나고, 겨울이 지나
        /// 다음 여름이 시작될 때까지.
        ///
        /// <b>Unity API를 안 쓴다</b> — 워커 스레드에서 돌아야 한다.
        ///
        /// <b>달력은 <see cref="Game.Mission.TryAdvanceCalendar"/> 하나가 쥔다.</b>
        /// 러너와 같은 관문을 지나므로 여기서 재는 주기가 곧 게임에서 흐르는
        /// 주기다. 판단을 벤치에 다시 쓰면 한쪽만 고쳐지는 날이 온다.
        ///
        /// <b>겨울에는 아무 명령도 안 한다.</b> 겨울 할 일(어느 마을을 어떤 순서로
        /// 두를지)은 아직 설계 전이다. 그래서 겨울은 정확히 창 길이만큼 걸린다 —
        /// 그것이 이 측정에서 겨울이 기여하는 값이다.
        /// </summary>
        /// <param name="firstOrderGameMinutes">
        /// 발화 후 몇 게임분 뒤에 첫 명령을 내는가. <b>음수면 방치</b>(명령을 아예
        /// 안 한다), 0이면 즉시다 — 예전의 <c>active</c> 두 값이 각각 −1과 0이다.
        ///
        /// 벤치는 발화 즉시 명령하므로 <b>사람보다 빠른 상한</b>이었다. 실제
        /// 플레이어는 알림을 보고, 클릭해 카메라를 옮기고, 유닛을 골라 명령한다.
        /// 그 시간을 게임분으로 넣는 손잡이다. 옛 이름 <c>dispatchDelayGameMinutes</c> —
        /// 사람 계기 <c>Mission.FirstCommandGameMinutes</c>와 같은 사건이라 이름을 맞췄다.
        /// </param>
        private static YearRun RunYearWith(SimConfig config, int seed, int missionNumber,
                                           Game.ShopCatalog catalog,
                                           float firstOrderGameMinutes
                                               = DefaultFirstOrder)
        {
            var grid = NewGrid(config, missionNumber);

            // 점수를 받는 프로필과 편성을 정하는 프로필을 나눈다.
            //
            // <b>편성은 판마다 커진다.</b> 시즌의 요점이 그것이고, 미션 번호는
            // 한 여름 안에서 계속 오른다(BeginNextFire가 올린다). 편성을 첫 판에
            // 고정해 두면 난이도만 오르고 대응은 그대로인 조건이 되어, 한 여름에
            // 겪는 화재 건수가 실제보다 적게 나온다.
            //
            // 점수 프로필은 안 바꾼다 — 갈아 끼우면 누적 점수가 끊긴다.
            var scoreProfile = new Game.PlayerProfile(catalog);
            Game.PlayerProfile fleet = SeasonFleet.ProfileFor(catalog, missionNumber);

            var units = new Units.UnitManager(grid, config, fleet);
            var mission = new Game.Mission(config, seed, scoreProfile);
            AdvanceMissionTo(mission, config, missionNumber);

            units.PlanHoldSeconds = config.PlanHoldSecondsFor(mission.Season.IsFireSeason);

            var run = new YearRun();

            float step = config.TickInterval;

            // <b>게이트 초기값을 지연으로 놓는 것이 전부다.</b> ElapsedGameMinutes는
            // Active로 들어가며 phaseClock과 함께 0이 되므로(Mission.cs 219~220),
            // 발화 대기 2분은 여기 안 들어간다 — 「발화 후 N게임분」이 그대로 N이다.
            bool commands = firstOrderGameMinutes >= 0f;
            float delay = Mathf.Max(0f, firstOrderGameMinutes);

            float nextTruck = delay, nextAir = delay;
            int flank = 0;

            // 이 판에서 첫 명령이 걸린 시각. 판마다 −1로 되돌린다.
            float firstOrder = -1f;

            Game.MissionPhase lastPhase = mission.Phase;

            // 한 해는 여름에서 시작해 겨울로 끝난다. 겨울이 끝나 연차가 오르면 멈춘다.
            while (mission.Season.Year == 1)
            {
                if (commands && mission.Phase == Game.MissionPhase.Active)
                {
                    if (mission.ElapsedGameMinutes >= nextTruck)
                    {
                        nextTruck = mission.ElapsedGameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                        run.dispatches++;

                        if (firstOrder < 0f)
                        {
                            firstOrder = mission.ElapsedGameMinutes;
                            run.firstOrderSum += firstOrder;
                            run.missionsWithOrder++;
                        }
                    }

                    if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                    {
                        nextAir = mission.ElapsedGameMinutes + 5f;
                        OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                        run.airOrders++;
                    }

                    // <b>지연은 이탈에 안 걸린다.</b> 이 줄은 nextTruck·nextAir
                    // 게이트 밖이라 commands가 참이면 t=0부터 매 틱 돈다.
                    // 지연이 미루는 것은 출동·항공 명령뿐이다.
                    //
                    // 실측 영향은 사실상 0이다 — 첫 명령 전에는 유닛이 기지에
                    // 서 있어 위험 구역 밖이고, 뺄 대상이 없다. 그래서 그대로 둔다.
                    // 여기에 지연을 걸면 이탈 정책이 지연 축에 섞인다.
                    //
                    // (예전 주석은 「이탈에도 걸린다」였다. 거짓이었다 —
                    //  코드가 아니라 의도를 적어 놓은 자리였다.)
                    EvacuateEndangered(grid, units, config, EvacFastMargin);
                }

                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);
                run.simSeconds += step;

                // 정산은 Active → Report 전이에서 한 번만 일어난다. 계절 전환이
                // 또 매기면 이 수가 화재 수보다 커진다.
                if (lastPhase != Game.MissionPhase.Report
                    && mission.Phase == Game.MissionPhase.Report)
                {
                    run.settlements++;

                    // 점수는 이 전이에서만 확정된다. 판이 끝난 뒤에 읽으면
                    // 다음 판이 덮어쓴다 —「계기가 재려는 것과 같은 사건에
                    // 지워지는 값을 읽지 말 것」이다.
                    Game.MissionScore s = mission.Score;
                    run.netScoreSum += s.NetTotal;
                    run.assetLostCells += s.AssetLostCells;
                    run.crewDeaths += s.CrewDeaths;
                }

                lastPhase = mission.Phase;

                // <b>넘김 전에 읽는다.</b> Advance가 계절 시계를 0으로 놓으므로
                // 넘긴 뒤에 읽으면 항상 0이다 — 「계기가 재려는 것과 같은 사건에
                // 지워지는 값을 읽지 말 것」이다.
                float overflowNow = mission.Season.OverflowGameMinutes;
                bool wasFireSeason = mission.Season.IsFireSeason;

                Game.CalendarStep advanced = mission.TryAdvanceCalendar();
                if (advanced == Game.CalendarStep.None) continue;

                run.transitions += advanced == Game.CalendarStep.NextFire ? 0 : 1;

                if (advanced == Game.CalendarStep.NextFire)
                {
                    run.nextFireSteps++;

                    // 상점 구매가 반영되는 지점이다. ProfileFor가 안에서 클램프한다.
                    fleet = SeasonFleet.ProfileFor(catalog, mission.MissionIndex + 1);
                }

                if (advanced == Game.CalendarStep.EnterOffSeason)
                {
                    run.overflowGameMinutes = overflowNow;
                    run.pointsAtWinter = scoreProfile.LifetimePoints;

                    // 연차 축이 생긴 뒤로 실제 규모는 MissionIndex가 아니라
                    // Season.Year가 정한다(Mission.TickStandby). 여기서 미션
                    // 번호로 다시 계산하면 옛 공식(FireScaleAt)을 새로 읽는
                    // 것이 되어 실제 발화값과 갈릴 수 있다 — 그 실제값은
                    // 이 화재가 발화할 때 이미 mission.FireScale·IgnitionCount에
                    // 박혀 있으므로 그것을 그대로 읽는다.
                    run.missionAtSummerEnd = mission.MissionIndex + 1;
                    run.fireScaleAtSummerEnd = mission.FireScale;
                    run.simultaneousAtSummerEnd = mission.IgnitionCount;
                }

                // 보존 틱은 유닛과 함께 사라진다. 갈아 끼우기 전에 걷어 둔다.
                if (wasFireSeason) run.summerPlanHoldTicks += units.PlanHoldActiveTicks;
                else run.winterPlanHoldTicks += units.PlanHoldActiveTicks;

                // 러너와 같은 세 줄이다 — 격자 초기화 · 유닛 재배치 · 보존 시간.
                grid.ResetForNextFire();
                units = new Units.UnitManager(grid, config, fleet);
                units.PlanHoldSeconds =
                    config.PlanHoldSecondsFor(mission.Season.IsFireSeason);

                // 출동 게이트도 같이 되돌린다 — RunTwoYearsWith의 같은 자리 주석 참조.
                // 이것이 없으면 한 판이 판제한까지 간 뒤로 명령이 영영 안 걸려
                // 「제때」 조건이 조용히 「방치」가 된다.
                // <b>0이 아니라 지연으로 되돌린다.</b> 0으로 되돌리면 두 번째 판부터
                // 즉시 명령이 되어 지연이 첫 판에만 걸린다.
                nextTruck = delay;
                nextAir = delay;
                firstOrder = -1f;
            }

            run.pointsAtEnd = scoreProfile.LifetimePoints;
            return run;
        }

        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성. 이탈 빠름15.
        /// 겨울에는 명령을 안 한다(겨울 할 일은 아직 설계 전이다).
        /// </remarks>
        /// <summary>
        /// 한 해가 1배속 실시간으로 몇 분인가. <b>계절 시계의 첫 실측이다.</b>
        ///
        /// <b>1배속에서는 시뮬 초가 곧 실시간 초다.</b> 그래서 재는 것은 시뮬 초
        /// 하나이고 60으로 나누면 실시간 분이 된다. 정산 유예가 1배속을
        /// 강제하므로 배속을 쓰는 플레이어의 실효 배속은 이보다 낮다.
        ///
        /// ── 무엇이 변수인가 ────────────────────────────────────────
        /// 여름 창(2,160)과 겨울(480)은 상수다. 재야 하는 것은 <b>넘침</b>뿐이다 —
        /// 창이 닫힐 때 진행 중이던 판이 얼마나 더 먹느냐. 판 길이가 이봉분포라
        /// (4~10게임분 아니면 482) 넘침도 이봉이 될 것이다. 그래서 미션 1(짧은 판)과
        /// 미션 9(긴 판)를 제때·방치 둘로 각각 돌린다.
        ///
        /// ── 같이 보는 항등식 둘 ────────────────────────────────────
        ///   정산 = 다음화재 + 1   마지막 판은 다음 화재가 아니라 겨울로 끝난다.
        ///                         크면 계절 전환이 점수를 다시 매기는 것이다
        ///   전환 = 2              여름→겨울, 겨울→여름
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Season Length")]
        public static void RunSeasonLengthBench() =>
            RunSeasonLength(new[] { 1, 9 }, new[] { Immediate, Neglect });

        // 조건별로 따로 부를 수 있게 쪼갰다. 한 해짜리 판은 판 하나짜리 벤치의
        // 여섯 배라, 넷을 한 프로세스에서 돌리면 한 번 죽을 때 전부 잃는다.
        // 실제로 다른 프로젝트의 유니티 두 대와 겹쳐 돌다 한 번 죽었다.
        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 on-time)")]
        public static void RunSeasonLengthM1On() =>
            RunSeasonLength(new[] { 1 }, new[] { Immediate });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 idle)")]
        public static void RunSeasonLengthM1Idle() =>
            RunSeasonLength(new[] { 1 }, new[] { Neglect });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m9 on-time)")]
        public static void RunSeasonLengthM9On() =>
            RunSeasonLength(new[] { 9 }, new[] { Immediate });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m9 idle)")]
        public static void RunSeasonLengthM9Idle() =>
            RunSeasonLength(new[] { 9 }, new[] { Neglect });

        // ══ 첫 명령 시각 N (옛 이름 「출동 지연」) ═════════════════════════
        //
        // <b>정한 값 — 빠른 팔 2 · 느린 팔 4 (2026-09-21 · 웹 클로드).</b>
        //   2 = 사람 브래킷 [0.6, 2.1](처음 보는 불 셋 · 미션 4~6 · 새 세계)의 상한이자
        //       사다리 곡선의 어깨 끝. 상한을 고르는 이유는 「벤치가 사람보다 빠르지
        //       않다」를 보장하기 위해서다. 0·1·2는 12시드로 한 덩어리(0.4σ · 0.5σ)라
        //       어느 것을 골라도 크게 안 갈리는데 그중 가장 방어적인 값이 2이고,
        //       2배속 플레이어도 일부 담는다.
        //   4 = 2와 4가 절벽(2→4 · −43,024/게임분 · 짝 3.2σ)을 사이에 둔다 — 두 팔
        //       규칙이 원하는 것이 그것이다. 10은 사람 브래킷의 5배라 판별력이
        //       떨어지고, 18은 새 식에서 한 해 점수가 0과 구별되지 않는다
        //       (12,213 ± 17,221 · 음수 시드 6/12).
        //   둘 다 이미 잰 칸이라 새 벤치가 없다. 18은 지우지 않고 메뉴로 남긴다 —
        //   <see cref="NoScoreArm"/>, 「점수 없는 팔」.
        //
        // <b>이름을 바꿨다(2026-09-17 · 웹 클로드).</b> 게이트가 재는 사건은 「발화 뒤
        // 첫 명령이 나간 시각」이고, 사람 5판의 [첫 명령] 계기가 재는 것과 같은
        // 이름이어야 한다. 「반응」이라는 낱말은 뺐다 — 사람 5판 중 2판이 0.0분으로,
        // 불을 보고 반응한 값이 아니라 카운트다운에 맞춰 미리 겨눈 <b>예측이 섞인
        // 값</b>이었다. 「출동」도 뺐다 — 이동은 이 값에 안 들어간다(이동 몫은 따로 잰다).
        //
        // <b>벤치는 발화 즉시 명령한다 — 사람보다 빠른 상한이다.</b> 지금까지
        // 가진 조건은 「즉시」와 「방치」 둘뿐이고 실제 플레이는 그 사이인데,
        // 난이도 판단(한 여름 화재 건수 · 여름끝 미션/규모/동시 · 한 해 길이)이
        // 전부 「즉시」 위에 서 있었다.
        //
        // <b>N은 임의로 고른 값이 아니라 프로젝트 안에 이미 있던 상수 둘이다.</b>
        // 시간 환산은 1배속 실시간 1초 = 게임 0.4분(fireTimeScale 24)이다.
        //
        //   4분  = 실시간 10초.  알림을 보자마자 클릭·선택·명령까지 마친 상한.
        //                        사람이 이보다 빠르기는 어렵다. 근거가 아니라
        //                        하한 표시다
        //   10분 = 실시간 25초.  <c>FireSimRunner.ignitionAlertGameMinutes</c>가
        //                        정확히 10이다 — 알림이 화면에서 사라지는 순간이고,
        //                        설계가 이미 정해 둔 「인지 창」의 끝이다
        //   18분 = 실시간 45초.  <c>reportGraceSeconds</c> 45의 게임분 환산.
        //                        이 프로젝트가 「사람이 화면을 읽고 판단하는 데
        //                        필요한 시간」으로 이미 한 번 고른 값이다
        //
        // 둘(10·18)이 근거가 있는 값이고 4는 하한 표시다 — <b>이것은 옛 결정(9/8)의
        // 근거다.</b> 사람 5판(9/17)이 브래킷 [0.6, 2.1]을 내자 10·18은 둘 다 밖이 됐고,
        // 사다리에 1·2 칸을 더 재어 2·4로 옮겼다(위 「정한 값」). 넷을 같이 놓으면
        // 이 구간에서 곡선이 평평한지 가파른지가 보인다.
        // 사람 브래킷 [0.5, 1.3](2026-09-17 · 새 세계 5판)이 0과 4 사이라 그 안의 칸이 없었다. 곡선의 모양을 보려고 둘을 더 둔다.
        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 first order 1)")]
        public static void RunSeasonLengthM1D1() => RunSeasonLength(new[] { 1 }, new[] { 1f });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 first order 2 · 빠른 팔)")]
        public static void RunSeasonLengthM1D2() => RunSeasonLength(new[] { 1 }, new[] { DefaultFirstOrder });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 first order 4 · 느린 팔)")]
        public static void RunSeasonLengthM1D4() => RunSeasonLength(new[] { 1 }, new[] { SlowArm });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 first order 10)")]
        public static void RunSeasonLengthM1D10() => RunSeasonLength(new[] { 1 }, new[] { 10f });

        /// <summary>
        /// <b>점수 없는 팔.</b> 옛 느린 팔(정산 유예 45초 = 18게임분)이다. 새 식에서 한 해
        /// 점수가 0과 구별되지 않고(12,213 ± 17,221 · 음수 시드 6/12) 재는 것이 「느린
        /// 플레이의 점수」가 아니라 「못 잡은 판 몫」이라 팔에서 뺐다(2026-09-21). 메뉴는
        /// 남긴다 — 난이도 물음(「비화 켬 미션 9는 절반이 음수」)을 다시 열 때 이 칸이 그
        /// 물음의 대조군이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 first order 18 · 점수 없는 팔)")]
        public static void RunSeasonLengthM1D18() => RunSeasonLength(new[] { 1 }, new[] { NoScoreArm });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m9 first order 10)")]
        public static void RunSeasonLengthM9D10() => RunSeasonLength(new[] { 9 }, new[] { 10f });

        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m9 first order 18 · 점수 없는 팔)")]
        public static void RunSeasonLengthM9D18() => RunSeasonLength(new[] { 9 }, new[] { NoScoreArm });

        /// <summary>발화 즉시 명령. 예전의 <c>active: true</c>다.</summary>
        private const float Immediate = 0f;

        /// <summary>명령을 아예 안 한다. 예전의 <c>active: false</c>다.</summary>
        private const float Neglect = -1f;

        /// <summary>
        /// <b>기본 첫 명령 시각 = 빠른 팔.</b> 새 벤치는 이 값으로 돈다 — 인자를 안 넘기면
        /// 이것이 걸린다. 「즉시」를 기본으로 두던 것을 바꾼 것이고, 값의 근거는 위
        /// 「정한 값 — 빠른 팔 2 · 느린 팔 4」와 CLAUDE.md 「첫 명령 시각」 절에 있다.
        /// 옛 값 10(2026-09-08 · 알림 창 <c>ignitionAlertGameMinutes</c>)은 사람 브래킷
        /// [0.6, 2.1] 밖이라 2026-09-21에 2로 옮겼다.
        ///
        /// <b>이 값 하나로 결론을 내지 않는다.</b> 점수·난이도 결론은
        /// <see cref="SlowArm"/>(4)과 <b>두 줄로</b> 낸다 — 「기준선을 둘 둔다」가
        /// 이탈에서 이미 내린 판결이고 첫 명령 시각은 같은 종류의 양이다.
        /// <c>Immediate</c>(초인)와 <c>Neglect</c>(무인)는 대조군이지
        /// 사람의 두 팔이 아니다.
        /// </summary>
        private const float DefaultFirstOrder = 2f;

        /// <summary>
        /// 느린 팔. 빠른 팔(2)과 절벽(2→4 · −43,024/게임분)을 사이에 둔 첫 칸이다.
        /// 옛 값 18(<c>reportGraceSeconds</c> 45초의 게임분 환산)은 <see cref="NoScoreArm"/>으로 남겼다.
        /// </summary>
        private const float SlowArm = 4f;

        /// <summary>
        /// <b>점수 없는 팔(18).</b> 옛 느린 팔. 새 식에서 한 해 점수가 0과 구별되지 않아
        /// (12,213 ± 17,221 · 음수 시드 6/12) 팔에서 뺐다 — 재는 것이 「느린 플레이의
        /// 점수」가 아니라 「못 잡은 판 몫」이다. 메뉴로만 남는다(m1 · m9 first order 18).
        /// </summary>
        private const float NoScoreArm = 18f;

        /// <summary>
        /// <b>사람의 두 팔을 한 번에 낸다.</b> 결론을 낼 때 쓰는 기본 조합이다 —
        /// 2와 4가 같은 방향이면 믿고, 갈리면 그 자체가 결과다.
        /// 대조군(0·방치)이 필요하면 아래 개별 메뉴를 따로 돌린다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Season Length (m1 arms 2+4)")]
        public static void RunSeasonLengthM1Arms() =>
            RunSeasonLength(new[] { 1 }, new[] { DefaultFirstOrder, SlowArm });

        // ── 사람이 논 판을 벤치가 같은 자로 ─────────────────────────────────

        /// <summary>
        /// 사람 판의 <b>발화 시드</b>. 게임은 2026-09-21부터 발화 시드를 Play마다 새로 뽑고(<c>FireSimRunner.IgnitionSeed</c> ·
        /// [발화 시드] 로그) 지도는 애셋 시드(12345) 그대로다. 아래 여섯 판(9/17)은 그 전의 판이라 발화 시드도 12345다.
        /// 사람이 새로 놀면 <b>그 Play의 [발화 시드] 값을 여기에 넣고</b> 아래 상수 다섯을 그 판의 로그로 갱신한다 —
        /// 지도는 <c>BuildScoringConfig(-1)</c>(애셋 시드)이고 발화만 이 값이라 게임과 같은 판이 된다.
        /// </summary>
        private const int HumanIgnitionSeed = 12345;

        /// <summary>
        /// 사람이 2026-09-17에 게임 애셋 시드(12345)로 논 여섯 판의 실측 — Editor.log의
        /// [종료] · [통제 완료] · [도달] · [첫 명령](옛 태그 [반응]) 줄. 미션 순서대로 점수(화면 Total) · 진화 셀 ·
        /// 통제 시각(게임분) · 최초 방수(게임분) · 첫 명령(게임분 · −1은 명령 없음).
        /// 이 값을 다시 재는 계기는 게임 자신이라 여기서는 상수다 — 사람이 다시 놀면 갱신한다.
        /// </summary>
        private static readonly float[] HumanScore    = { 10582f, 19466f, 11111f, 11214f, 16243f, 57479f };
        private static readonly int[]   HumanSuppress = { 1, 1, 3, 1, 7, 4 };
        private static readonly float[] HumanControl  = { 1.1f, 2.4f, 4.8f, 4.4f, 12.4f, 8.9f };
        private static readonly float[] HumanArrival  = { 0.6f, 1.4f, 2.4f, 4.2f, 2.4f, 3.2f };
        private static readonly float[] HumanFirstCmd = { -1f, 0.0f, 0.0f, 0.8f, 0.5f, 0.6f };

        /// <summary>
        /// 사람이 실제로 산 순서(같은 날 Editor.log [상점] 줄). 미션 1 뒤 살수 Lv1·Lv2(10,582 중 5,200) ·
        /// 미션 2 뒤 LAT · 경헬기(20,000) · 미션 3 뒤 물탱크 Lv1 · 살수 Lv3·Lv4(15,012) · 그 뒤 없음.
        /// 소방차 증차 · 대원 · 중형 헬기는 안 샀다 — <see cref="SeasonFleet"/> 표(미션 2에 소방차 4 ·
        /// 대원 2 · 중형 1)와 반대 방향이다. 번 돈도 사람의 실제 점수를 넣어 <b>실제 상점 경로</b>
        /// (<see cref="Game.PlayerProfile.TryBuy"/>)에서 같은 구매가 성립하는지 본다 — 실패하면 경고를 찍는다.
        /// </summary>
        private static Game.PlayerProfile HumanFleetFor(Game.ShopCatalog catalog, int mission)
        {
            var profile = new Game.PlayerProfile(catalog);
            if (catalog == null) return profile;

            Game.UpgradeKind[][] buys =
            {
                new[] { Game.UpgradeKind.SprayRate, Game.UpgradeKind.SprayRate },
                new[] { Game.UpgradeKind.Lat, Game.UpgradeKind.LightHeli },
                new[] { Game.UpgradeKind.TankCapacity, Game.UpgradeKind.SprayRate, Game.UpgradeKind.SprayRate },
            };

            for (int done = 1; done < mission; done++)
            {
                profile.Earn(HumanScore[Mathf.Min(done - 1, HumanScore.Length - 1)]);
                if (done - 1 >= buys.Length) continue;
                foreach (Game.UpgradeKind kind in buys[done - 1])
                    if (!profile.TryBuy(kind, out string why))
                        Debug.LogWarning($"[사람 편성] 미션 {done} 뒤 {kind} 구매 실패 — {why}");
            }
            return profile;
        }

        private static string FleetLabel(Game.PlayerProfile p, SimConfig config) =>
            $"소방차 {p.TruckCountFor(config)} · 대원 {p.CrewSquadCount} · 경헬 {p.LightHeliCount} · " +
            $"중형 {p.MediumHeliCount} · SEAT {p.SeatCount} · LAT {p.LatCount} · " +
            $"살수 Lv{p.LevelOf(Game.UpgradeKind.SprayRate)} · 물탱크 Lv{p.LevelOf(Game.UpgradeKind.TankCapacity)} · " +
            $"이동 Lv{p.LevelOf(Game.UpgradeKind.MoveSpeed)}";

        private struct HumanSeedRow
        {
            public int mission, simul, suppressed, lost, deaths, trucksLost, firesControlled, firesTotal;
            public float scale, multiplier, total, net, contain, controlMin, arrival, firstOrder, waterCost, revenue;
            public string cell;
            // 점수 내역 — 돈 분해용. 수익항(연료 × 배율 × 시간 계수)과 플레이항(진화 · 지킨 땅 · 도달 · 통제 보너스)을 가른다.
            public float suppressedPts, protectedPts, arrivalPts, containBonus, raw, timeFactor, scaleCost, sortie, dozerHire;
        }

        /// <summary>
        /// 한 조건을 미션 1부터 <paramref name="missions"/>판까지 돈다. <see cref="RunYearWith"/>와 같은 루프인데
        /// 한 해가 아니라 판 수로 끊고, 판마다 점수 내역을 줄로 남긴다. 편성은 판마다 갈아 끼운다(표준 또는 사람).
        /// </summary>
        private static List<HumanSeedRow> RunHumanSeedCondition(SimConfig config, int seed, Game.ShopCatalog catalog,
                                                                 int missions, float delay, bool humanFleet,
                                                                 bool lineAircraft)
        {
            var grid = NewGrid(config, 1);
            var scoreProfile = new Game.PlayerProfile(catalog);
            Game.PlayerProfile fleet = humanFleet ? HumanFleetFor(catalog, 1) : SeasonFleet.ProfileFor(catalog, 1);
            var units = new Units.UnitManager(grid, config, fleet);
            var mission = new Game.Mission(config, seed, scoreProfile);
            units.PlanHoldSeconds = config.PlanHoldSecondsFor(mission.Season.IsFireSeason);

            float step = config.TickInterval;
            float nextTruck = delay, nextAir = delay;
            int flank = 0;
            float firstOrder = -1f;
            var rows = new List<HumanSeedRow>();
            Game.MissionPhase lastPhase = mission.Phase;

            while (rows.Count < missions)
            {
                if (mission.Phase == Game.MissionPhase.Active)
                {
                    if (mission.ElapsedGameMinutes >= nextTruck)
                    {
                        nextTruck = mission.ElapsedGameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                        if (firstOrder < 0f) firstOrder = mission.ElapsedGameMinutes;
                    }
                    if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                    {
                        nextAir = mission.ElapsedGameMinutes + 5f;
                        OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                        // 사람은 LAT을 판마다 한 번씩 그었다. 벤치의 선 정책(화두 위 물 띠)으로 흉내 낸다.
                        if (lineAircraft) OrderLineAircraft(grid, units, config);
                        if (firstOrder < 0f) firstOrder = mission.ElapsedGameMinutes;
                    }
                    EvacuateEndangered(grid, units, config, EvacFastMargin);
                }

                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (lastPhase != Game.MissionPhase.Report && mission.Phase == Game.MissionPhase.Report)
                {
                    Game.MissionScore s = mission.Score;
                    rows.Add(new HumanSeedRow
                    {
                        mission = mission.MissionIndex + 1,
                        cell = $"({mission.IgnitionCell.x},{mission.IgnitionCell.y})",
                        scale = config.FireScaleAt(mission.MissionIndex),
                        simul = s.FiresTotal,
                        multiplier = s.Multiplier,
                        total = s.Total, net = s.NetTotal, contain = s.ContainmentFraction,
                        suppressed = s.SuppressedCells, lost = Mathf.RoundToInt(s.LostCells),
                        controlMin = s.ControlGameMinutes, arrival = mission.ArrivalGameMinutes,
                        firstOrder = firstOrder, waterCost = s.WaterCost, revenue = s.FireRevenue,
                        deaths = s.CrewDeaths, trucksLost = s.TrucksLost,
                        firesControlled = s.FiresControlled, firesTotal = s.FiresTotal,
                        suppressedPts = s.SuppressedPoints, protectedPts = s.ProtectedPoints, arrivalPts = s.ArrivalBonus,
                        containBonus = s.ContainmentFractionBonus, raw = s.RawScore, timeFactor = s.RevenueTimeFactor,
                        scaleCost = s.ScaleCost, sortie = s.SortieCost, dozerHire = s.DozerHireCost,
                    });
                }
                lastPhase = mission.Phase;

                Game.CalendarStep advanced = mission.TryAdvanceCalendar();
                if (advanced == Game.CalendarStep.None) continue;
                if (advanced != Game.CalendarStep.NextFire) break;   // 여름이 끝났다 — 여섯 판 안에서는 안 온다

                int next = mission.MissionIndex + 1;
                fleet = humanFleet ? HumanFleetFor(catalog, next) : SeasonFleet.ProfileFor(catalog, next);
                grid.ResetForNextFire();
                units = new Units.UnitManager(grid, config, fleet);
                units.PlanHoldSeconds = config.PlanHoldSecondsFor(mission.Season.IsFireSeason);
                nextTruck = delay;
                nextAir = delay;
                firstOrder = -1f;
            }
            return rows;
        }

        /// <remarks>
        /// 편성 — 조건마다 다르다(표준 <see cref="SeasonFleet"/> 또는 사람이 산 그대로 <see cref="HumanFleetFor"/>).
        /// 이탈 빠름15. 시드는 게임 애셋의 것 하나.
        /// </remarks>
        /// <summary>
        /// <b>사람이 논 판을 벤치가 같은 자로 다시 돈다.</b> 게임 애셋의 시드(<see cref="SimConfig.Seed"/>)로
        /// 미션 1부터 여섯 판 — 사람과 같은 지도 · 같은 발화 순서 · 같은 규모를 벤치 정책으로 싸운다.
        /// 「벤치는 비화 켬 미션 9가 절반 음수라 하고 사람은 쉽다고 한다」를 가르는 첫 자다 —
        /// 12시드 평균과 사람 6판을 바로 대면 시드부터 다르다.
        ///
        /// 조건 넷 —
        ///   표준·0     SeasonFleet 표준 편성 · 즉시 출동(벤치의 상한)
        ///   표준·0.5   표준 편성 · 첫 명령 0.5게임분(사람 5판 첫 명령 중앙 · 2026-09-17)
        ///   사람·0.5   사람이 실제로 산 편성 · 0.5 · LAT은 안 쓴다(OrderHelisByPhase는 선 기체를 건너뛴다)
        ///   사람·LAT   사람 편성 · 0.5 · LAT 선 살수(벤치 정책 OrderLineAircraft — 화두 위)
        /// 사람의 실측 줄을 같은 열로 밑에 찍는다(<see cref="HumanScore"/> 등 — 출처는 그 주석).
        ///
        /// 읽는 법 — 발화 셀 · 규모 · 동시가 사람 줄과 같아야 같은 판이다(그것이 안 맞으면 시드나 rng 경로가
        /// 다른 것이고 표 전체를 못 쓴다). 그 위에서 점수 · 진화 · 통제 시각이 갈리면 그 차이가 「벤치가 못 하는
        /// 것」의 크기이고, 안 갈리면 사람과 벤치는 이 여섯 판에서 같은 플레이어다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Human Seed")]
        public static void RunHumanSeedProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            // 게임과 같은 config — 애셋 그대로. −1이면 시드를 안 덮는다 — 지도는 config.Seed(애셋)로 만들어지고,
            // 발화는 사람 판의 발화 시드(HumanIgnitionSeed)로 Mission을 만든다. 게임(FireSimRunner)이 하는 것과 같다.
            SimConfig config = BuildScoringConfig(-1);
            if (config == null) return;
            int seed = HumanIgnitionSeed;
            const int Missions = 6;
            const float HumanFirstOrder = 0.5f;

            var report = new StringBuilder();
            report.AppendLine($"[사람 시드] 발화 시드 {seed} · 지도 시드 {config.Seed}(애셋) · 미션 1~{Missions} · 이탈 {EvacFastLabel} · " +
                              $"{SpotFireLabel(config)} · 수익 ×{config.IgnitionRevenueMultiplier:G} · " +
                              $"상한 {config.LostPenaltyCapFraction:G} · 판 제한 {LimitLabel()}");
            report.AppendLine("  사람 줄의 출처 — Editor.log 2026-09-17 [종료]·[통제 완료]·[도달]·[반응](지금 태그 [첫 명령]) (첫 세션 2판은 뺐다).");
            report.AppendLine("  발화 셀·규모·동시가 사람 줄과 같아야 같은 판이다. 벤치 첫 명령은 게이트 시각, 사람 첫 명령은 실제 클릭.");
            report.AppendLine();

            (string name, float delay, bool human, bool lat)[] conds =
            {
                ("표준·0", Immediate, false, false),
                ("표준·0.5", HumanFirstOrder, false, false),
                ("사람·0.5", HumanFirstOrder, true, false),
                ("사람·LAT", HumanFirstOrder, true, true),
            };

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rowsByCond = new List<List<HumanSeedRow>>();
            foreach (var c in conds)
            {
                List<HumanSeedRow> rows = RunHumanSeedCondition(config, seed, catalog, Missions, c.delay, c.human, c.lat);
                rowsByCond.Add(rows);
                Game.PlayerProfile last = c.human ? HumanFleetFor(catalog, Missions) : SeasonFleet.ProfileFor(catalog, Missions);
                report.AppendLine($"── {c.name} — 지연 {c.delay:F1}분 · 미션 {Missions} 편성 {FleetLabel(last, config)} ──");
                report.AppendLine("  미션  발화셀     규모 동시  배율   화면점수   NetTotal 통제율 진화  잃은땅 통제분 최초방수 첫명령    물값    수익 순직 차량");
                foreach (HumanSeedRow r in rows)
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4}  {1,-9} {2,4:F2} {3,3}  {4,4:F2} {5,10:N0} {6,10:N0} {7,5:P0} {8,4} {9,6} {10,6:F1} {11,8:F1} {12,6:F1} {13,7:N0} {14,7:N0} {15,4} {16,4}",
                        r.mission, r.cell, r.scale, r.simul, r.multiplier, r.total, r.net, r.contain,
                        r.suppressed, r.lost, r.controlMin, r.arrival, r.firstOrder, r.waterCost, r.revenue,
                        r.deaths, r.trucksLost));
                float sum = 0f, net = 0f; int contained = 0;
                foreach (HumanSeedRow r in rows) { sum += r.total; net += r.net; if (r.contain >= 0.999f) contained++; }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  합계 화면점수 {0:N0} · NetTotal {1:N0} · 통제 100% {2}/{3}", sum, net, contained, rows.Count));
                report.AppendLine();
            }

            report.AppendLine("── 사람 (같은 시드 · 같은 판 · 1배속 · 화면 점수) ──");
            report.AppendLine("  미션  화면점수 진화 통제분 최초방수 첫명령");
            float hsum = 0f;
            for (int i = 0; i < Missions; i++)
            {
                hsum += HumanScore[i];
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:N0} {2,4} {3,6:F1} {4,8:F1} {5,6}",
                    i + 1, HumanScore[i], HumanSuppress[i], HumanControl[i], HumanArrival[i],
                    HumanFirstCmd[i] < 0f ? "없음" : HumanFirstCmd[i].ToString("F1", CultureInfo.InvariantCulture)));
            }
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "  합계 화면점수 {0:N0} · 통제 100% {1}/{1}", hsum, Missions));

            AppendMoneyDecomposition(report, config, catalog, conds[2].name, rowsByCond[2], rowsByCond, Missions);

            report.AppendLine($"  {sw.Elapsed.TotalSeconds:F0}초");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// <b>돈 분해</b> — 「돈이 너무 빨리 벌린다」(사람 · 2026-09-17)에 답하는 자. 사람 편성 조건의 여섯 판을
        /// 수익항(발화 연료 금액 × 수익 배율 × 시간 계수)과 플레이항(진화 · 지킨 땅 · 도달 · 통제 보너스)으로
        /// 가르고, 네 조건이 같은 판에서 플레이항을 얼마나 다르게 내는지(플레이 감도)와, 수익 배율 ×1이면
        /// 얼마가 되는지, 상점 전체를 사는 데 몇 판이 드는지를 같이 낸다. 값은 안 정한다 — 구조만 수치로 낸다.
        /// </summary>
        private static void AppendMoneyDecomposition(StringBuilder report, SimConfig config, Game.ShopCatalog catalog,
                                                     string condName, List<HumanSeedRow> rows,
                                                     List<List<HumanSeedRow>> allConds, int missions)
        {
            float mult = config.IgnitionRevenueMultiplier;
            report.AppendLine();
            report.AppendLine($"── 돈 분해 · {condName} — NetTotal = (수익항 + 플레이항) × 배율 − 비용 ──");
            report.AppendLine($"  수익항 = 발화 연료 금액 × 수익 배율 {mult:G} × 시간 계수(판 제한 ÷ (판 제한 + 통제 시각)). 플레이항 = 진화 셀 × 3 × √통제비율 + 지킨 땅 + 도달 + 통제 보너스.");
            report.AppendLine("  미션   수익항  계수   배율  수익×배율   플레이항(진화/지킨땅/도달/통제)  플레이×배율   비용(물+출격+대여)   NetTotal   수익 몫");
            float sumNet = 0f, sumRev = 0f, sumPlay = 0f, sumCost = 0f;
            foreach (HumanSeedRow r in rows)
            {
                float play = r.suppressedPts + r.protectedPts + r.arrivalPts + r.containBonus;
                float revM = r.revenue * r.multiplier, playM = play * r.multiplier;
                float cost = revM + playM - r.net;   // 상한 안 비용 + 상한 밖 감점 전부 — 항등식으로 받는다
                sumNet += r.net; sumRev += revM; sumPlay += playM; sumCost += cost;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  {1,7:N0}  {2,4:F2}  {3,5:F2}  {4,9:N0}   {5,6:N0} ({6,3:F0}/{7,3:F0}/{8,4:F0}/{9,3:F0})    {10,9:N0}   {11,8:N0}            {12,9:N0}   {13,5:P0}",
                    r.mission, r.revenue, r.timeFactor, r.multiplier, revM,
                    play, r.suppressedPts, r.protectedPts, r.arrivalPts, r.containBonus, playM,
                    cost, r.net, r.net != 0f ? revM / r.net : 0f));
            }
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  합계   수익×배율 {0:N0} · 플레이×배율 {1:N0} · 비용 {2:N0} · NetTotal {3:N0} — 수익 몫 {4:P0} · 플레이 몫 {5:P0}",
                sumRev, sumPlay, sumCost, sumNet, sumRev / sumNet, sumPlay / sumNet));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  수익 배율 ×1이면 같은 판이 {0:N0} (지금의 {1:P0}). 수익항의 시간 계수는 {2:F2}~{3:F2} — 잡힌 판은 거의 1이라 수익항이 「잡았나」만 센다.",
                sumNet - sumRev * (1f - 1f / mult), (sumNet - sumRev * (1f - 1f / mult)) / sumNet,
                MinOf(rows, r => r.timeFactor), MaxOf(rows, r => r.timeFactor)));

            // 플레이 감도 — 같은 판에서 네 조건의 플레이항×배율 폭
            report.AppendLine();
            report.AppendLine("  플레이 감도 — 같은 판을 네 조건(표준·0 / 표준·0.5 / 사람·0.5 / 사람·LAT)으로 돌린 NetTotal의 최대−최소와, 그 판의 수익×배율");
            report.AppendLine("  미션   NetTotal 최소 ~ 최대   폭   폭÷수익×배율");
            float sumWidth = 0f;
            for (int m = 0; m < missions; m++)
            {
                float lo = float.MaxValue, hi = float.MinValue, rev = 0f;
                foreach (List<HumanSeedRow> cond in allConds)
                {
                    if (m >= cond.Count) continue;
                    lo = Mathf.Min(lo, cond[m].net); hi = Mathf.Max(hi, cond[m].net);
                    rev = cond[m].revenue * cond[m].multiplier;
                }
                sumWidth += hi - lo;
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}   {1,9:N0} ~ {2,9:N0}  {3,6:N0}   {4,6:P1}", m + 1, lo, hi, hi - lo, rev > 0f ? (hi - lo) / rev : 0f));
            }
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "  여섯 판 폭 합 {0:N0} — 합계 {1:N0}의 {2:P1}. 벤치가 낼 수 있는 플레이 차이는 이 폭 안이다.",
                sumWidth, sumNet, sumWidth / sumNet));

            // 상점 — 전부 사는 데 얼마 · 몇 판
            int catalogTotal = 0, benchTotal = 0;
            var lines = new List<string>();
            foreach (Game.ShopItem item in catalog.Items)
            {
                if (item == null || item.maxLevel <= 0) continue;
                int sum = 0;
                for (int lv = 0; lv < item.maxLevel; lv++) sum += Game.ShopCatalog.PriceAt(item, lv);
                catalogTotal += sum;
                bool benchBuys = !SeasonFleet.IsExcludedFromBench(item.kind);
                if (benchBuys) benchTotal += sum;
                lines.Add($"{item.kind}×{item.maxLevel} {sum:N0}");
            }
            report.AppendLine();
            report.AppendLine($"  상점 전부(최대 레벨까지) {catalogTotal:N0} — {string.Join(" · ", lines)}");
            // ⚠ 축 이관(2026-09-22) — 사람의 6판은 실제로 논 게임 수(미션 1~6)라 그대로 「판」이다.
            // 벤치 쪽 누계는 이제 "미션 N까지"가 아니라 "게임 N판까지"다 — 연차 안에서는 판당 획득이
            // 고정이므로 조각선형(연차 경계에서 기울기가 바뀐다)으로 낸다. CumulativeEarnedGames 참조.
            int gamesToMax = Mathf.RoundToInt(SumGamesThroughYear(SeasonFleet.MaxYear));
            report.AppendLine($"  그중 벤치가 사는 품목(불도저 · SEAT · LAT · 방화선 속도 제외) {benchTotal:N0}. 사람 6판 획득 {SumOf(rows, r => r.total):N0} · " +
                              $"12시드 표준 편성 연차{SeasonFleet.MaxYear}(=미션{SeasonFleet.MissionEquivalentOf(SeasonFleet.MaxYear)}·상한)까지 누계(⚠판수 자리표시자, {gamesToMax}판 상당) {CumulativeEarnedGames(gamesToMax):N0}.");
            int reachAllGames = -1, reachBenchGames = -1;
            for (int g = 1; g <= gamesToMax; g++)
            {
                float cum = CumulativeEarnedGames(g);
                if (reachBenchGames < 0 && cum >= benchTotal) reachBenchGames = g;
                if (reachAllGames < 0 && cum >= catalogTotal) reachAllGames = g;
            }
            report.AppendLine($"  12시드 평균으로 벤치 품목 전부는 {(reachBenchGames > 0 ? $"{reachBenchGames}판 뒤(⚠판수 자리표시자)" : $"{gamesToMax}판 안에 못 산다")} · " +
                              $"상점 전부는 {(reachAllGames > 0 ? $"{reachAllGames}판 뒤(⚠판수 자리표시자)" : $"{gamesToMax}판 안에 못 산다")} (수익 ×{mult:G}). " +
                              $"×1이면 누계가 {CumulativeEarnedGames(gamesToMax) / mult:N0}쯤(수익이 대부분이라 거의 비례).");
        }

        /// <summary>연차 1..year의 판수 합(자리표시자 GamesPerYear 그대로 — 반올림 없이).</summary>
        private static float SumGamesThroughYear(int year)
        {
            float sum = 0f;
            for (int y = 1; y <= year; y++) sum += SeasonFleet.GamesInYear(y);
            return sum;
        }

        /// <summary>
        /// 총 게임 수(games)판 뒤까지의 누적 획득. 연차 안에서는 판당 획득이 고정이라 조각선형이고,
        /// 연차 경계를 지날 때마다 기울기(판당 획득)가 바뀐다. 정의된 연차(candidate B 6단)를 넘는
        /// games는 마지막 연차(상한)의 판당 획득이 계속 이어진다고 본다 — 게임이 실제로 그 뒤에도
        /// 상한 난이도로 계속되기 때문이다.
        /// </summary>
        private static float CumulativeEarnedGames(int games)
        {
            float cum = 0f;
            int remaining = games;
            for (int y = 1; y <= SeasonFleet.MaxYear && remaining > 0; y++)
            {
                int gamesThisYear = Mathf.Max(1, Mathf.RoundToInt(SeasonFleet.GamesInYear(y)));
                int take = Mathf.Min(remaining, gamesThisYear);
                cum += take * SeasonFleet.EarnedPerGameInYear(y);
                remaining -= take;
            }
            if (remaining > 0)   // 정의된 연차를 넘으면 상한 연차의 판당 획득이 계속 이어진다
                cum += remaining * SeasonFleet.EarnedPerGameInYear(SeasonFleet.MaxYear);
            return cum;
        }

        private static float SumOf(List<HumanSeedRow> rows, System.Func<HumanSeedRow, float> f) { float v = 0f; foreach (var r in rows) v += f(r); return v; }
        private static float MinOf(List<HumanSeedRow> rows, System.Func<HumanSeedRow, float> f) { float v = float.MaxValue; foreach (var r in rows) v = Mathf.Min(v, f(r)); return v; }
        private static float MaxOf(List<HumanSeedRow> rows, System.Func<HumanSeedRow, float> f) { float v = float.MinValue; foreach (var r in rows) v = Mathf.Max(v, f(r)); return v; }

        /// <summary>표에 찍는 조건 이름. 세 갈래를 한 곳에서 정한다.</summary>
        private static string FirstOrderLabel(float delay) =>
            delay < 0f ? "방치" : delay <= 0f ? "제때"
                                : string.Format(CultureInfo.InvariantCulture,
                                                "첫명령{0:F0}분", delay);

        /// <param name="delays">
        /// 첫 명령 시각(게임분)의 목록. <see cref="Neglect"/>(−1)는 방치,
        /// <see cref="Immediate"/>(0)은 예전의 「제때」와 <b>정확히 같다</b> —
        /// 게이트 초기값이 0이므로 코드 경로가 바뀌지 않는다.
        /// </param>
        private static void RunSeasonLength(int[] missions, float[] delays)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (head == null) return;

            // 머리의 조건 글자(비화 · 수익 · 상한)는 config에서 읽는다 — tools/check_headers.py가
            // 「[설정 머리 — 자동]」 블록과 대 보는 자리라 손글자로 적으면 검사가 비어 있게 된다.
            var report = new StringBuilder();
            report.AppendLine($"[한 해 길이] 시드 {LargeFireSeeds.Length}개 · 표준 편성 · " +
                              $"이탈 {EvacFastLabel} · 겨울엔 명령 없음 · {SpotFireLabel(head)} · " +
                              $"수익 ×{head.IgnitionRevenueMultiplier:G} · 상한 {head.LostPenaltyCapFraction:G}");
            report.AppendLine($"  빠른 팔(기본) {DefaultFirstOrder:F0}게임분 · 느린 팔 {SlowArm:F0} · " +
                              $"점수 없는 팔 {NoScoreArm:F0}(옛 느린 팔). 결론은 두 줄(빠른·느린)로 낸다 — " +
                              "즉시(0)와 방치는 대조군이지 사람이 아니다.");

            float scale = head.FireTimeScale;

            report.AppendLine($"  여름 창 {head.SummerGameMinutes:F0}게임분 · " +
                              $"겨울 {head.WinterGameMinutes:F0}게임분 · " +
                              $"시간 배율 {scale:F0} (1배속 실시간 1분 = 게임 {scale:F0}분)");
            report.AppendLine($"  창만 더하면 {head.SummerGameMinutes + head.WinterGameMinutes:F0}게임분 " +
                              $"= 1배속 {(head.SummerGameMinutes + head.WinterGameMinutes) / scale:F0}분. " +
                              "여기에 넘침이 붙는다.");
            report.AppendLine();
            report.AppendLine("  시작  플레이   화재  정산  전환  넘침 중앙/최대  " +
                              "한 해(게임분)  한 해(1배속 실시간)  보존틱 여름/겨울  " +
                              "여름끝 미션/규모/동시  출동/항공  첫명령(분)  " +
                              "한해점수  마을소실  순직");

            foreach (int mission in missions)
            {
                foreach (float delay in delays)
                {
                    var configs = new SimConfig[LargeFireSeeds.Length];
                    for (int i = 0; i < LargeFireSeeds.Length; i++)
                    {
                        configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                        if (configs[i] == null) return;
                    }

                    YearRun[] got = RunYearsParallel(configs, LargeFireSeeds, mission,
                                                     catalog, delay);

                    float settle = 0f, trans = 0f, fires = 0f;
                    float dispatches = 0f, airOrders = 0f;
                    float firstOrderSum = 0f;
                    int firstOrderN = 0;
                    float netScore = 0f, assetLost = 0f, deaths = 0f;
                    int summerHold = 0, winterHold = 0, badSettle = 0, badPoints = 0;
                    float endMission = 0f, endScale = 0f, endSimul = 0f;
                    var overflow = new List<float>();
                    var realMinutes = new List<float>();

                    foreach (YearRun r in got)
                    {
                        settle += r.settlements;
                        trans += r.transitions;
                        fires += r.nextFireSteps + 1;
                        summerHold += r.summerPlanHoldTicks;
                        winterHold += r.winterPlanHoldTicks;
                        endMission += r.missionAtSummerEnd;
                        endScale += r.fireScaleAtSummerEnd;
                        endSimul += r.simultaneousAtSummerEnd;
                        overflow.Add(r.overflowGameMinutes);
                        realMinutes.Add(r.simSeconds / 60f);

                        dispatches += r.dispatches;
                        airOrders += r.airOrders;
                        firstOrderSum += r.firstOrderSum;
                        firstOrderN += r.missionsWithOrder;

                        netScore += r.netScoreSum;
                        assetLost += r.assetLostCells;
                        deaths += r.crewDeaths;

                        if (r.settlements != r.nextFireSteps + 1) badSettle++;
                        if (!Mathf.Approximately(r.pointsAtWinter, r.pointsAtEnd)) badPoints++;
                    }

                    int n = got.Length;
                    overflow.Sort();
                    realMinutes.Sort();

                    float realMid = realMinutes[realMinutes.Count / 2];

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4} {1,-8} {2,5:F1} {3,5:F1} {4,5:F1} {5,7:F0}/{6,-6:F0} " +
                        "{7,12:F0} {8,17:F1}분 {9,10}/{10,-8} {11,7:F1}/{12:F2}/{13:F1}" +
                        " {14,6:F1}/{15,-6:F1} {16,8} {17,10:F0} {18,9:F1} {19,6:F1}",
                        mission, FirstOrderLabel(delay),
                        fires / n, settle / n, trans / n,
                        overflow[overflow.Count / 2], overflow[overflow.Count - 1],
                        realMid * scale, realMid, summerHold, winterHold,
                        endMission / n, endScale / n, endSimul / n,
                        dispatches / n, airOrders / n,
                        firstOrderN > 0
                            ? (firstOrderSum / firstOrderN).ToString("F1",
                                  CultureInfo.InvariantCulture)
                            : "-",
                        netScore / n, assetLost / n, deaths / n));

                    // <b>계기를 말로 한 번 더 적는다.</b> 명령이 0이면 그 줄은
                    // 표준 편성 성적이 아니라 방치 성적이고, 첫 명령이 지연과
                    // 다르면 게이트가 의도대로 안 걸린 것이다.
                    if (delay >= 0f && dispatches <= 0f)
                        report.AppendLine("      ✘ 출동 명령 0회 — 게이트가 안 걸렸다. " +
                                          "이 줄은 방치 성적이다");

                    if (delay > 0f && firstOrderN > 0
                        && Mathf.Abs(firstOrderSum / firstOrderN - delay) > 1f)
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "      ✘ 첫 명령 평균 {0:F1}분인데 지연은 {1:F0}분이다 " +
                            "— 지연이 의도대로 안 걸렸다",
                            firstOrderSum / firstOrderN, delay));

                    if (badSettle > 0)
                        report.AppendLine($"      ✘ 정산 수가 화재 수와 안 맞는 시드 {badSettle}개 " +
                                          "— 계절 전환이 점수를 다시 매기고 있다");

                    if (badPoints > 0)
                        report.AppendLine($"      ✘ 겨울 동안 누적 점수가 늘어난 시드 {badPoints}개");
                }
            }

            report.AppendLine();
            report.AppendLine("  ── 읽는 법 ──");
            report.AppendLine("    정산 = 화재여야 한다. 크면 계절 전환이 점수를 다시 매기는 것이다.");
            report.AppendLine("    전환은 항상 2다 — 여름→겨울, 겨울→여름.");
            report.AppendLine("    넘침 상한은 판제한 480 + 유예 18이다.");
            report.AppendLine("    보존틱은 여름 0 · 겨울 > 0이어야 한다. 여름이 0이 아니면");
            report.AppendLine("    계절 값이 잘못 걸린 것이고, 겨울이 0이면 겨울에 안 걸린 것이다.");
            report.AppendLine();
            report.AppendLine("    출동/항공은 한 해 동안 명령이 걸린 횟수다. 0이면 방치 성적이다.");
            report.AppendLine("    첫명령은 판마다 첫 출동 명령이 걸린 경과 게임분의 평균이다 —");
            report.AppendLine("    지연이 실제로 걸렸다는 증거다. 지연 N분이면 N 근처여야 한다.");
            report.AppendLine();
            report.AppendLine("    한해점수는 판마다의 NetTotal 합이다 — 바닥에 안 자른 값이라");
            report.AppendLine("    음수가 나올 수 있다. 화재 건수만 보면 '지연을 걸었더니 판이");
            report.AppendLine("    적어져 편해졌다'로 읽히므로 점수를 같이 봐야 한다.");
            report.AppendLine();
            report.AppendLine("    마을소실은 겨울 질문과 이어진다. 「겨울 고리가 값어치 없다」의");
            report.AppendLine("    이유가 「제때 출동하면 불이 마을에 닿기 전에 잡힌다」였으므로,");
            report.AppendLine("    지연에서 마을이 타기 시작하면 그 전제가 흔들린다.");
            report.AppendLine();
            report.AppendLine("    '여름끝 미션'은 그 여름에 겪은 화재 건수다(계속 오른다, 겨울이 지나도");
            report.AppendLine("    리셋되지 않는다). '여름끝 규모/동시'는 이제 그 화재 건수가 아니라");
            report.AppendLine("    Season.Year가 정한다(연차 축, 2026-09-22 이관) — 겨울을 넘기지 않는 한");
            report.AppendLine("    한 여름 내내 고정이다. 미션 1 시작이면 첫 여름은 몇 건을 겪든 규모×1.00.");
            report.AppendLine();
            report.AppendLine("    ※ 옛 축에서는 이 셋이 <화재 건수의 결정론적 함수> 하나였다(미션 번호가");
            report.AppendLine("      곧 화재 건수이자 곧 규모였다). 연차 축에서는 <더는 아니다> — 건수는");
            report.AppendLine("      플레이 속도(빨리 잡을수록 는다)가, 규모는 연차(겨울을 몇 번 넘겼나)가");
            report.AppendLine("      각자 정한다. '잘할수록 더 빨리 더 어려워진다'는 되먹임을 끊으려고");
            report.AppendLine("      한 것이 정확히 이 분리다 — 여름끝 규모가 화재 건수를 안 따라가는 것이");
            report.AppendLine("      버그가 아니라 이 축의 설계 목적이다.");
            report.AppendLine();
            report.AppendLine("    ※ 한 해(게임분)만 중앙값이고 나머지 열은 평균이다. 그리고 한 해는");
            report.AppendLine("      창 2,640(고정) + 넘침이라 84~91%가 측정 전에 상수다. 넘침이");
            report.AppendLine("      이봉분포라 시드 하나가 갈래를 바꾸면 중앙값이 100분 넘게 움직인다 —");
            report.AppendLine("      조건 간에 「한 해 길이가 거의 안 바뀐다」를 이 열로 주장하지 말 것.");
            report.AppendLine();
            report.AppendLine("    ※ 이 벤치는 비화가 켜져 있다(BuildScoringConfig가 애셋을 그대로 쓴다).");
            report.AppendLine("      조건 간 비교는 되지만 <시드별 짝 비교는 안 된다> — 행동이 달라지면");
            report.AppendLine("      연소 셀마다 뽑는 난수 흐름이 갈라진다.");

            Debug.Log(report.ToString());
        }

        private static YearRun[] RunYearsParallel(SimConfig[] configs, int[] seeds,
                                                  int missionNumber,
                                                  Game.ShopCatalog catalog,
                                                  float firstOrderGameMinutes
                                                      = DefaultFirstOrder)
        {
            int count = configs.Length;
            var results = new YearRun[count];
            int degree = Mathf.Clamp(BenchParallelDegree, 1, System.Environment.ProcessorCount);

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
            };

            for (int start = 0; start < count; start += degree)
            {
                int from = start;
                int to = Mathf.Min(count, start + degree);

                System.Exception failure = null;

                System.Threading.Tasks.Parallel.For(from, to, options, k =>
                {
                    try
                    {
                        results[k] = RunYearWith(configs[k], seeds[k], missionNumber,
                                                 catalog, firstOrderGameMinutes);
                    }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });

                if (failure != null)
                {
                    Debug.LogError($"[한 해] {from}~{to - 1}번 묶음에서 예외: " +
                                   failure.GetType().Name + " " + failure.Message);
                    throw failure;
                }

                // 시드별 한해점수(NetTotal 합 · 바닥에 안 자름)도 같이 찍는다. 표의 한해점수는
                // 12시드 평균이라 시드 간 분산이 안 남는데, 지연 사다리의 구간 차이 σ는 그 분산으로
                // 낸다. [종료] 줄의 점수는 Total(0에 자름)이라 음수 판이 있는 세계에서는 그것으로
                // 되짚으면 위로 치우친다(2026-09-16 사다리 재측정에서 겪었다).
                for (int k = from; k < to; k++)
                {
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[한 해] {0}/{1} · 시드 {2} · 화재 {3} · 정산 {4} · 전환 {5} · " +
                        "넘침 {6:F0}분 · 시뮬 {7:F0}초 · 보존틱 여름 {8} 겨울 {9} · " +
                        "한해점수 {10:F0} · 마을소실 {11} · 순직 {12}",
                        k + 1, count, seeds[k], results[k].nextFireSteps + 1,
                        results[k].settlements, results[k].transitions,
                        results[k].overflowGameMinutes, results[k].simSeconds,
                        results[k].summerPlanHoldTicks, results[k].winterPlanHoldTicks,
                        results[k].netScoreSum, results[k].assetLostCells, results[k].crewDeaths));
                }
            }

            return results;
        }

        /// <summary>
        /// 계절 전환이 지도 보존 규칙을 그대로 지키나.
        ///
        /// <c>Probe Map Persistence</c>는 <c>ResetForNextFire</c>를 <b>한 번</b>
        /// 부르는 것만 봤다. 계절 전환은 그 위에 둘을 더 얹는다 —
        /// <b>유닛 재배치가 겹치고</b>, <b>두 번 넘긴다</b>(여름→겨울→여름).
        /// 방화선은 그 둘을 다 지나고도 남아야 한다.
        ///
        /// 같이 보는 것 다섯
        ///   1. 방화선이 두 번 넘겨도 남나
        ///   2. 화재 상태가 초기화되나 (연소·소진·진화·열)
        ///   3. 겨울에 MissionIndex가 안 오르나 — 그 번호가 곧 화재 규모다
        ///   4. 정산이 계절 전환에서 또 일어나지 않나
        ///   5. 계획 보존이 계절에 따라 갈리나 (여름 0 · 겨울 300)
        ///
        /// <b>계절 길이를 줄여서 돈다.</b> 보는 것이 전환의 옳고 그름이지 길이가
        /// 아니다 — 2,160분을 다 돌리면 프로브가 벤치만큼 비싸진다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Season Persistence")]
        public static void RunSeasonPersistenceProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            SimConfig config = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (config == null) return;

            var shrink = new SerializedObject(config);
            shrink.FindProperty("summerGameMinutes").floatValue = 60f;
            shrink.FindProperty("winterGameMinutes").floatValue = 30f;
            shrink.ApplyModifiedPropertiesWithoutUndo();

            var report = new StringBuilder();
            report.AppendLine("[계절 보존] 여름 → 겨울 → 여름을 넘기며 셀 단위로 대 본다");
            report.AppendLine($"  계절 길이를 줄여서 돈다 — 여름 {config.SummerGameMinutes:F0} · " +
                              $"겨울 {config.WinterGameMinutes:F0}게임분. " +
                              "보는 것은 전환이지 길이가 아니다.");
            report.AppendLine();

            var grid = NewGrid(config);
            var profile = SeasonFleet.ProfileFor(catalog, 5);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, LargeFireSeeds[0], profile);

            units.PlanHoldSeconds = config.PlanHoldSecondsFor(mission.Season.IsFireSeason);

            // 세로로 긴 방화선 하나. 판이 바뀌어도 남아야 하는 것이 이것이다.
            int cutBefore = 0;
            for (int y = 60; y < 140; y++)
            {
                Cell cell = grid.GetCell(100, y);
                if (cell.fuel == null || !cell.fuel.Flammable || cell.fuelAmount <= 0f) continue;

                grid.BuildFirebreak(100, y, 3, Vector2.up);
                cutBefore++;
            }

            int firebreakAtStart = grid.FirebreakCount;
            report.AppendLine($"── 0. 시작 ── 방화선 {firebreakAtStart}셀 " +
                              $"(선 80셀 중 {cutBefore}셀에서 팠다)");
            report.AppendLine($"  계획 보존 {units.PlanHoldSeconds:F0}시뮬초 ({mission.Season.Name})");
            report.AppendLine();

            float step = config.TickInterval;
            float sim = 0f;
            int settlements = 0, transitions = 0;
            Game.MissionPhase lastPhase = mission.Phase;

            int indexAtWinter = -1, indexAtSummer = -1;
            int firebreakAtWinter = -1, firebreakAtSummer = -1;
            float pointsAtWinter = -1f, pointsAtSummer = -1f;
            float holdAtWinter = -1f, holdAtSummer = -1f;
            int burningAtWinter = -1, burntAtWinter = -1, suppressedAtWinter = -1;
            float heatAtWinter = -1f;
            int hotCells = -1;
            int winterHoldTicks = 0, summerHoldTicks = 0;

            while (mission.Season.Year == 1 && sim < 40000f)
            {
                if (mission.Phase == Game.MissionPhase.Active)
                {
                    DispatchTrucksPersistent(grid, units, config);
                    EvacuateEndangered(grid, units, config, EvacFastMargin);
                }

                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);
                sim += step;

                if (lastPhase != Game.MissionPhase.Report
                    && mission.Phase == Game.MissionPhase.Report) settlements++;
                lastPhase = mission.Phase;

                bool wasFireSeason = mission.Season.IsFireSeason;

                Game.CalendarStep advanced = mission.TryAdvanceCalendar();
                if (advanced == Game.CalendarStep.None) continue;

                transitions++;

                if (wasFireSeason) summerHoldTicks += units.PlanHoldActiveTicks;
                else winterHoldTicks += units.PlanHoldActiveTicks;

                grid.ResetForNextFire();
                units = new Units.UnitManager(grid, config, profile);
                units.PlanHoldSeconds =
                    config.PlanHoldSecondsFor(mission.Season.IsFireSeason);

                if (advanced == Game.CalendarStep.EnterOffSeason)
                {
                    indexAtWinter = mission.MissionIndex;
                    firebreakAtWinter = grid.FirebreakCount;
                    pointsAtWinter = profile.LifetimePoints;
                    holdAtWinter = units.PlanHoldSeconds;
                    burningAtWinter = grid.BurningCount;
                    burntAtWinter = grid.BurntCount;
                    suppressedAtWinter = grid.SuppressedCount;

                    float heat = 0f;
                    int hot = 0;

                    for (int y = 0; y < grid.Height; y++)
                    {
                        for (int x = 0; x < grid.Width; x++)
                        {
                            float h = grid.GetCell(x, y).heat;
                            heat += h;
                            if (h > 0f) hot++;
                        }
                    }

                    heatAtWinter = heat;
                    hotCells = hot;
                }

                if (advanced == Game.CalendarStep.EnterFireSeason)
                {
                    indexAtSummer = mission.MissionIndex;
                    firebreakAtSummer = grid.FirebreakCount;
                    pointsAtSummer = profile.LifetimePoints;
                    holdAtSummer = units.PlanHoldSeconds;
                }
            }

            report.AppendLine($"── 1. 여름 → 겨울 ── 시뮬 {sim:F0}초 · 달력 전환 {transitions}회");
            report.AppendLine($"  방화선     {firebreakAtStart} → {firebreakAtWinter}   " +
                              (firebreakAtWinter == firebreakAtStart
                                  ? "(남았다)" : "  ← 사라졌다"));
            report.AppendLine($"  화재 상태  연소 {burningAtWinter} · 소진 {burntAtWinter} · " +
                              $"진화 {suppressedAtWinter}   " +
                              (burningAtWinter == 0 && burntAtWinter == 0
                                   && suppressedAtWinter == 0
                                  ? "(초기화됐다)" : "  ← 남아 있다"));
            report.AppendLine($"  열축적     합계 {heatAtWinter:F1} · 0 아닌 셀 {hotCells}   " +
                              (hotCells == 0 ? "(초기화됐다)" : "  ← 남아 있다"));
            report.AppendLine($"  미션 번호  {indexAtWinter}   (겨울 진입은 번호를 안 올린다)");
            report.AppendLine($"  계획 보존  {holdAtWinter:F0}시뮬초   " +
                              (holdAtWinter > 0f ? "(겨울 값이 걸렸다)" : "  ← 안 걸렸다"));
            report.AppendLine();

            report.AppendLine("── 2. 겨울 → 여름 ──");
            report.AppendLine($"  방화선     {firebreakAtSummer}   " +
                              (firebreakAtSummer == firebreakAtStart
                                  ? "(두 번 넘겨도 남았다)" : "  ← 사라졌다"));
            report.AppendLine($"  미션 번호  {indexAtWinter} → {indexAtSummer}   " +
                              (indexAtSummer == indexAtWinter + 1
                                  ? "(하나만 올랐다 — 새 여름의 첫 불)" : "  ← 어긋난다"));
            report.AppendLine($"  계획 보존  {holdAtSummer:F0}시뮬초   " +
                              (holdAtSummer == 0f ? "(여름 값으로 돌아왔다)" : "  ← 안 돌아왔다"));
            report.AppendLine($"  보존 걸린 틱  여름 {summerHoldTicks} · 겨울 {winterHoldTicks}   " +
                              (summerHoldTicks == 0 && winterHoldTicks > 0
                                  ? "(겨울에만 걸렸다)" : "  ← 어긋난다"));
            report.AppendLine();

            report.AppendLine("── 3. 정산이 두 번 일어나지 않나 ──");
            report.AppendLine($"  정산 횟수  {settlements}   (Active → Report 전이 수)");
            report.AppendLine($"  누적 점수  겨울 진입 {pointsAtWinter:N0} → " +
                              $"여름 복귀 {pointsAtSummer:N0}   " +
                              (Mathf.Approximately(pointsAtWinter, pointsAtSummer)
                                  ? "(겨울 동안 안 늘었다)" : "  ← 겨울에 점수가 늘었다"));
            report.AppendLine();
            report.AppendLine("  ※ 계절 전환은 점수를 안 매긴다. 정산은 Active → Report");
            report.AppendLine("    한 곳에서만 일어나고, 겨울은 Active를 지나지 않는다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// "마을 넷"이 정말 넷인가. <b>겨울 길이 벤치가 6~8개를 찍어서 만든 프로브다.</b>
        ///
        /// <c>villageCount</c>는 4인데 <see cref="FireGrid.FindAssetClusters"/>가
        /// 그보다 많이 찾는다. 후보가 둘이라 A/B로 가른다 —
        ///   (A) 스탬프가 갈라진다   도로·구멍 때문에 한 마을이 여럿으로 세어진다
        ///   (B) 밴드에서 더 나온다  연료 밴드에 Fuel_Building이 남아 있다
        ///                           (CLAUDE.md 「밴드에서 Fuel_Building을 빼지 않았다」)
        ///
        /// <c>villageCount</c>를 0으로 두고 남는 클러스터가 곧 (B)의 몫이다.
        /// 남는 것이 없으면 (A)이고, 그대로 여럿 나오면 (B)다.
        ///
        /// <b>왜 중요한가.</b> CLAUDE.md와 벤치 주석이 「마을 넷 합쳐 125~276셀」로
        /// 적고 있는데, 그 숫자가 실제 클러스터 수와 안 맞으면 겨울 길이의 근거가
        /// 통째로 어긋난다. 「같은 사실을 여러 곳에서 따로 알지 말 것」이다.
        ///
        /// ── 답 (12시드) ────────────────────────────────────────────
        /// <b>(A)였다.</b> villageCount 0에서 건물 셀이 <b>0</b>이므로 밴드에서
        /// 나오는 것은 없다. 스탬프 4개가 갈라져 평균 <b>6.4개</b>로 세어진다.
        /// 25셀 미만 조각이 고리 작업량의 14%(시드별 0~57%)이고, 큰 4개만
        /// 두르면 423 → 285셀이다. 어느 쪽을 두를지는 겨울 할 일 설계다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Village Clusters")]
        public static void RunVillageClusterProbe()
        {
            var report = new StringBuilder();
            report.AppendLine($"[마을 클러스터] 시드 {LargeFireSeeds.Length}개 · " +
                              "villageCount 4와 0을 대 본다");
            report.AppendLine();

            SimConfig head = BuildScoringConfig(LargeFireSeeds[0]);
            if (head == null) return;

            report.AppendLine($"  설정 — villageCount {head.VillageCount} · " +
                              $"반지름 {head.VillageRadiusMin}~{head.VillageRadiusMax} · " +
                              $"채움 {head.VillageFillFraction:F2} · " +
                              $"간격 {head.VillageMinSpacingCells}셀");
            report.AppendLine();
            report.AppendLine("  시드   건물셀(4)  클러스터(4)  건물셀(0)  클러스터(0)   " +
                              "클러스터 셀 수 (4)");

            int c4Sum = 0, c0Sum = 0, b4Sum = 0, b0Sum = 0;

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig with = BuildScoringConfig(seed);
                SimConfig without = BuildScoringConfig(seed);
                if (with == null || without == null) return;

                var zero = new SerializedObject(without);
                zero.FindProperty("villageCount").intValue = 0;
                zero.ApplyModifiedPropertiesWithoutUndo();

                var gridWith = NewGrid(with);
                var gridWithout = NewGrid(without);

                List<FireGrid.AssetCluster> a = gridWith.FindAssetClusters();
                List<FireGrid.AssetCluster> b = gridWithout.FindAssetClusters();

                int buildingsA = CountBuildingCells(gridWith);
                int buildingsB = CountBuildingCells(gridWithout);

                var sizes = new StringBuilder();
                foreach (FireGrid.AssetCluster cluster in a)
                    sizes.Append($"{cluster.Cells}/r{cluster.Radius:F0}  ");

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9} {2,11} {3,10} {4,11}   {5}",
                    seed, buildingsA, a.Count, buildingsB, b.Count, sizes));

                c4Sum += a.Count; c0Sum += b.Count;
                b4Sum += buildingsA; b0Sum += buildingsB;
            }

            int n = LargeFireSeeds.Length;

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  평균  건물셀 {0:F1} / 클러스터 {1:F1}    (마을 끔) 건물셀 {2:F1} / 클러스터 {3:F1}",
                b4Sum / (float)n, c4Sum / (float)n, b0Sum / (float)n, c0Sum / (float)n));

            report.AppendLine();
            report.AppendLine("  읽는 법 —");
            report.AppendLine("    마을 끔에서 클러스터가 0에 가까우면 (A) 스탬프가 갈라지는 것이고,");
            report.AppendLine("    여럿 남으면 (B) 연료 밴드가 건물을 더 만드는 것이다.");
            report.AppendLine("    후자면 「마을 넷」이라는 말 자체가 틀렸고, 겨울 길이의");
            report.AppendLine("    근거를 클러스터 수로 다시 잡아야 한다.");

            Debug.Log(report.ToString());
        }

        /// <summary>지도 전체의 건물 셀 수. 감점 배수가 1을 넘는 연료가 건물이다 —
        /// FindAssetClusters와 같은 기준을 쓴다.</summary>
        private static int CountBuildingCells(FireGrid grid)
        {
            int total = 0;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    if (cell.fuel != null && cell.fuel.LossPenaltyMultiplier > 1f) total++;
                }
            }

            return total;
        }

        /// <summary>겨울 길이 측정 한 판의 결과. 점수를 안 내므로 ScoreParts가 아니다.</summary>
        private struct WinterRun
        {
            public int crews;
            public int villages;
            public int ringCells;         // 마을 전부의 고리 셀 합계 (분모다 — 같이 찍는다)
            public int alreadyCut;        // 파기 전에 이미 안 타는 고리 셀 (도로·하천)
            public float digFloorMinutes; // 이동 0을 가정한 바닥 (게임분)
            public float actualMinutes;   // 실제로 걸린 게임분
            public int cellsCut;
            public bool complete;
        }

        /// <summary>
        /// 고리가 <b>전부</b> 깎였나. 미리 만들어 둔 고리를 그대로 받는다 —
        /// <see cref="JudgeVillage"/>는 매번 <see cref="VillageRing"/>을 새로 만들어
        /// List를 할당하는데, 이 벤치는 매 틱 판정하므로 그대로 쓰면 계기가
        /// 측정 대상보다 비싸진다.
        ///
        /// <b>JudgeVillage.RingComplete와 같지 않다.</b> 셀 판정
        /// (<see cref="RingCellCut"/>)은 같지만 문턱이 다르다 — 이쪽은 100%,
        /// 저쪽은 <see cref="RingCompleteFraction"/>(90%)이다.
        /// 예전 주석은 「판정 자체는 같다」고 적혀 있었는데 거짓이었다.
        /// 두 벤치의 「완성」 수를 나란히 놓지 말 것.
        /// </summary>
        private static bool RingCut(FireGrid grid, IReadOnlyList<Vector2Int> ring)
        {
            foreach (Vector2Int c in ring)
                if (!RingCellCut(grid, c)) return false;

            return true;
        }

        /// <summary>
        /// 겨울 한 번. 불이 없고, 대원이 마을 고리를 다 두를 때까지 돌린다.
        ///
        /// <b>Unity API를 안 쓴다</b> — 워커 스레드에서 돌아야 한다.
        ///
        /// ── 정책을 하나 골라야 측정이 된다. 그런데 이건 결정이 아니다 ──
        /// "어느 마을부터 두르나"는 겨울 할 일 설계에 속하고 이번 범위 밖이다.
        /// 그래서 <b>가장 싼 정책</b>을 쓴다 — 놀고 있는 대원이 자기 위치에서
        /// 가장 가까운 미완 마을로 간다. 고리 하나는 쪼개지 않는다(한 마을에
        /// 한 분대). 도보만 쓴다 — 소방차에 태워 나르지 않는다.
        ///
        /// 그래서 이 숫자는 <b>정책에 딸린 값</b>이다. 그 딸림이 얼마나 큰지를
        /// 보이려고 바닥을 같이 낸다 — <c>digFloorMinutes</c>는 이동이 0일 때의
        /// 굴착 시간이고 정책과 무관하다. 실측에서 바닥을 뺀 것이 이동 몫이고,
        /// 그 몫이 겨울 할 일 설계가 움직일 수 있는 폭이다.
        /// </summary>
        private static WinterRun RunWinterWith(SimConfig config, Game.PlayerProfile profile,
                                               float capGameMinutes)
        {
            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);

            List<FireGrid.AssetCluster> villages = grid.FindAssetClusters();

            var run = new WinterRun
            {
                crews = units.Crews.Count,
                villages = villages.Count,
            };

            var rings = new List<Vector2Int>[villages.Count];

            for (int i = 0; i < villages.Count; i++)
            {
                rings[i] = VillageRing(grid, villages[i]);
                run.ringCells += rings[i].Count;

                foreach (Vector2Int c in rings[i])
                {
                    Cell cell = grid.GetCell(c.x, c.y);
                    if (cell.fuel == null || !cell.fuel.Flammable || cell.fuelAmount <= 0f)
                        run.alreadyCut++;
                }
            }

            // 이동 0 바닥. 분자가 ringCells이지 (ringCells - alreadyCut)이 아니다 —
            // CrewSquad의 Digging은 BuildFirebreak가 0을 돌려줘도 굴착 시간을 다 쓰고
            // planIndex를 올린다. 도로 위에서도 굴착 시간을 그대로 쓴다.
            //
            // 나누는 수는 min(대원, 마을)이다. 고리를 쪼개지 않으므로 마을보다 많은
            // 분대는 놀고, 그 여분이 바닥을 낮추지 않는다.
            float digSeconds = config.FirebreakSecondsPerCell * config.CrewFirebreakWidthCells;
            int workers = Mathf.Max(1, Mathf.Min(run.crews, Mathf.Max(1, run.villages)));
            run.digFloorMinutes = run.ringCells * digSeconds / workers
                                  * config.FireTimeScale / 60f;

            float step = config.TickInterval;
            float capSeconds = capGameMinutes * 60f / config.FireTimeScale;
            float simSeconds = 0f;

            // 마을 하나에 분대 하나. 이것이 없으면 두 분대가 같은 고리로 몰린다.
            var claim = new int[villages.Count];
            for (int i = 0; i < claim.Length; i++) claim[i] = -1;

            int sinceCheck = 0;

            while (simSeconds < capSeconds)
            {
                for (int c = 0; c < units.Crews.Count; c++)
                {
                    Units.CrewSquad crew = units.Crews[c];
                    if (crew.Lost) continue;
                    if (crew.PlanIndex < crew.PlannedCells.Count) continue;   // 아직 두르는 중

                    int pick = -1;
                    float best = float.MaxValue;

                    for (int v = 0; v < villages.Count; v++)
                    {
                        if (claim[v] >= 0 && claim[v] != c) continue;
                        if (RingCut(grid, rings[v])) continue;

                        float d = Vector2.Distance(crew.Position, villages[v].Centre);
                        if (d >= best) continue;

                        best = d;
                        pick = v;
                    }

                    if (pick < 0) continue;

                    claim[pick] = c;
                    crew.OrderFirebreak(rings[pick]);
                }

                // 격자도 같이 돌린다. 불이 없으므로 확산은 전부 건너뛰기 경로지만,
                // 실제 겨울 판이 이것을 돌리므로 계기도 같은 것을 돌린다.
                grid.Tick(step);
                units.Tick(step, grid);
                simSeconds += step;

                if (++sinceCheck < 10) continue;   // 완주 판정은 1시뮬초마다
                sinceCheck = 0;

                bool allDone = true;
                for (int v = 0; v < villages.Count; v++)
                {
                    if (RingCut(grid, rings[v])) continue;
                    allDone = false;
                    break;
                }

                if (!allDone) continue;

                run.complete = true;
                break;
            }

            run.actualMinutes = simSeconds * config.FireTimeScale / 60f;
            run.cellsCut = units.CrewCellsCut;
            return run;
        }

        /// <remarks>
        /// 편성 — <see cref="SeasonFleet"/> 표준 편성. <b>대원 분대 수만이 변수다</b> —
        /// 다른 유닛은 겨울에 할 일이 없다. 그래서 미션 번호가 아니라
        /// <b>분대 수</b>로 묶어 읽는다.
        /// </remarks>
        /// <summary>
        /// 겨울 길이의 근거 — 대원이 마을을 다 두르는 데 몇 게임분 걸리나.
        ///
        /// <b>겨울 할 일을 설계하는 것이 아니다.</b> 「비화재 계절의 할 일 —
        /// 마을 넷을 미리 두르기」가 이미 정해져 있고, 그것이 <b>얼마나 걸리는지만</b>
        /// 잰다. 여름 2,160게임분을 역산으로 정한 것과 같은 방법이다.
        ///
        /// ── 두 숫자를 같이 내는 이유 ────────────────────────────────
        /// 바닥(이동 0)  고리 셀 × 굴착 시간 ÷ 분대. <b>정책과 무관하다</b>
        /// 실측          위 정책으로 실제 돌린 값. 이동이 들어 있다
        /// 실측 − 바닥 = 이동 몫이고, 그 몫이 <b>겨울 할 일 설계가 나중에
        /// 움직일 수 있는 폭</b>이다. 소방차로 실어 나르거나, 마을 선택 순서를
        /// 바꾸거나, 고리를 둘로 쪼개면 줄어드는 것이 저 몫이다.
        ///
        /// 이동 몫이 크면 겨울 길이를 지금 못 정한다 — 아직 안 정한 정책이
        /// 답을 지배한다는 뜻이다. 작으면 바닥에 가깝게 정하면 된다.
        ///
        /// <b>비율로 내지 않는다.</b> 고리 셀 수가 시드마다 다르므로(마을 반지름을
        /// 5~11로 굴린다) 분모가 조건마다 달라진다. 절대 게임분으로 찍고
        /// 분모(고리 셀)를 같이 찍는다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Winter Length")]
        public static void RunWinterLengthBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            const float CapGameMinutes = 4320f;   // 여름 둘. 못 끝내면 그렇게 찍는다

            var report = new StringBuilder();
            report.AppendLine($"[겨울 길이] 시드 {LargeFireSeeds.Length}개 · 불 없음 · " +
                              "표준 편성 · 도보만 · 고리 하나에 분대 하나");
            report.AppendLine("  마을 둘레 = 반지름 + 2셀. Measure Village Defence와 같은 고리다.");
            report.AppendLine();

            // ── 0. 미션 번호 → 분대 수 ──────────────────────────────
            // 겨울에 변하는 것은 분대 수뿐이다. 같은 분대 수를 주는 미션을
            // 여러 번 도는 것은 같은 값을 두 번 재는 것이다.
            report.AppendLine("── 0. 표준 편성의 대원 분대 수 ──");

            var missionByCrew = new Dictionary<int, int>();
            var crewLine = new StringBuilder("  미션 → 분대  ");

            for (int m = 1; m <= 11; m++)
            {
                int n = SeasonFleet.ProfileFor(catalog, m).CrewSquadCount;
                crewLine.Append($"{m}:{n}  ");
                if (!missionByCrew.ContainsKey(n)) missionByCrew[n] = m;
            }

            report.AppendLine(crewLine.ToString());

            var crewCounts = new List<int>(missionByCrew.Keys);
            crewCounts.Sort();

            report.AppendLine($"  재는 것은 분대 수 {crewCounts.Count}가지뿐이다 — " +
                              "같은 분대 수를 주는 미션은 겨울에 같은 판이다.");
            report.AppendLine();

            // ── 1. 분대 수별 ────────────────────────────────────────
            report.AppendLine("── 1. 마을을 다 두르는 데 걸리는 게임분 ──");
            report.AppendLine("  분대  마을  고리셀  이미깎임   바닥(이동0)   " +
                              "실측 최소/중앙/최대      이동몫   완주   1배속실시간(중앙)");

            var runsByCrew = new Dictionary<int, WinterRun[]>();

            foreach (int crews in crewCounts)
            {
                int mission = missionByCrew[crews];

                var configs = new SimConfig[LargeFireSeeds.Length];
                var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];

                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                    if (configs[i] == null) return;
                    profiles[i] = SeasonFleet.ProfileFor(catalog, mission);
                }

                WinterRun[] got = RunWintersParallel(configs, profiles, CapGameMinutes);
                runsByCrew[crews] = got;

                var actual = new List<float>();
                float ring = 0f, cut = 0f, floor = 0f;
                int done = 0, villages = 0;

                foreach (WinterRun r in got)
                {
                    actual.Add(r.actualMinutes);
                    ring += r.ringCells;
                    cut += r.alreadyCut;
                    floor += r.digFloorMinutes;
                    villages += r.villages;
                    if (r.complete) done++;
                }

                actual.Sort();
                float lo = actual[0], mid = actual[actual.Count / 2], hi = actual[actual.Count - 1];
                int n = got.Length;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,5:F1} {2,7:F0} {3,9:F0} {4,13:F0} " +
                    "{5,8:F0}/{6,-6:F0}/{7,-8:F0} {8,7:F0} {9,5}/{10,-3} {11,10:F0}분",
                    crews, villages / (float)n, ring / n, cut / n, floor / n,
                    lo, mid, hi, mid - floor / n, done, n,
                    mid / configs[0].FireTimeScale));
            }

            // ── 2. 시드별 ───────────────────────────────────────────
            // 중앙값 하나로 내면 어느 시드가 왜 긴지 안 보인다. 대형 화재 벤치에서
            // 「열마다 따로 낸 중앙값은 서로 다른 시드에서 온다」를 겪었다.
            report.AppendLine();
            report.AppendLine("── 2. 시드별 실측 게임분 (분모인 고리 셀도 같이) ──");

            var head = new StringBuilder("  시드   ");
            foreach (int crews in crewCounts) head.Append($"   분대{crews,-2}  ");
            head.Append("   고리셀   마을");
            report.AppendLine(head.ToString());

            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                var line = new StringBuilder(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}   ", LargeFireSeeds[i]));

                int ring = 0, villages = 0;

                foreach (int crews in crewCounts)
                {
                    WinterRun r = runsByCrew[crews][i];
                    ring = r.ringCells;
                    villages = r.villages;
                    line.Append(string.Format(CultureInfo.InvariantCulture,
                        "{0,7:F0}{1}  ", r.actualMinutes, r.complete ? " " : "✘"));
                }

                line.Append(string.Format(CultureInfo.InvariantCulture,
                    "{0,8}{1,7}", ring, villages));
                report.AppendLine(line.ToString());
            }

            // ── 3. 읽는 법 ──────────────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 3. 읽는 법 ──");
            report.AppendLine("  바닥은 이동이 0일 때의 굴착 시간이다. 정책과 무관하다.");
            report.AppendLine("  이동몫 = 실측 − 바닥. 겨울 할 일 설계가 나중에 줄일 수 있는 폭이다");
            report.AppendLine("    (소방차로 실어 나르기 · 마을 선택 순서 · 고리를 둘로 쪼개기).");
            report.AppendLine();
            report.AppendLine("  이동몫이 바닥보다 크면 겨울 길이를 지금 정하면 안 된다 —");
            report.AppendLine("  아직 안 정한 정책이 답을 지배한다는 뜻이다.");
            report.AppendLine("  작으면 바닥 가까이에서 정하면 된다.");
            report.AppendLine();
            report.AppendLine("  ✘는 판정 상한(4,320게임분) 안에 못 두른 시드다.");
            report.AppendLine("  실시간 환산은 1배속 기준 — 겨울에는 정산 유예가 없으므로");
            report.AppendLine("  배속을 그대로 받는다(여름과 다르다).");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 겨울 여러 판을 병렬로 돈다. <see cref="RunMissionsParallel"/>과 같은 얼개다 —
        /// 설정은 메인에서 다 만들어 넘기고, 워커는 Unity API를 안 쓴다.
        /// 진행 줄도 묶음마다 메인에서 찍는다(워커에서는 Debug.Log를 못 쓴다).
        /// </summary>
        private static WinterRun[] RunWintersParallel(SimConfig[] configs,
                                                      Game.PlayerProfile[] profiles,
                                                      float capGameMinutes)
        {
            int count = configs.Length;
            var results = new WinterRun[count];
            int degree = Mathf.Clamp(BenchParallelDegree, 1, System.Environment.ProcessorCount);

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
            };

            for (int start = 0; start < count; start += degree)
            {
                int from = start;
                int to = Mathf.Min(count, start + degree);

                System.Exception failure = null;

                System.Threading.Tasks.Parallel.For(from, to, options, k =>
                {
                    try { results[k] = RunWinterWith(configs[k], profiles[k], capGameMinutes); }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });

                if (failure != null)
                {
                    Debug.LogError($"[겨울] {from}~{to - 1}번 묶음에서 예외: " +
                                   failure.GetType().Name + " " + failure.Message);
                    throw failure;
                }

                for (int k = from; k < to; k++)
                {
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[겨울] {0}/{1}판 · 분대 {2} · 마을 {3} · 고리 {4}셀 · {5:F0}게임분{6}",
                        k + 1, count, results[k].crews, results[k].villages,
                        results[k].ringCells, results[k].actualMinutes,
                        results[k].complete ? "" : " (미완)"));
                }
            }

            return results;
        }

        /// <remarks>
        /// 편성 — 미션 1 편성과 <see cref="SeasonFleet"/> 표준 편성을 <b>둘 다</b>,
        /// 각각 제때 출동한 쪽과 방치한 쪽으로 넷을 돌린다.
        /// </remarks>
        /// <summary>
        /// 여름 길이 역산 — 한 판이 달력에서 몇 분을 먹고, 한 여름에 몇 판을 겪나.
        ///
        /// <b>판 길이는 이봉분포다.</b> 4~10게임분에 잡거나 판제한까지 가거나,
        /// 그 사이가 없다. 그래서 중앙값을 쓰면 안 되고, 합계의 추정량인
        /// <b>평균</b>을 쓰되 갈래 비율을 같이 찍는다.
        ///
        /// 갈래 비율은 편성과 플레이 품질에 따라 극단으로 갈린다. 여름 길이는
        /// 게임에 하나뿐인 상수인데 그 상수가 이 폭 위에 서므로, <b>폭이 얼마나
        /// 벌어지는지가 이 숫자를 정하는 실제 제약</b>이다.
        ///
        /// 플레이 품질을 벤치로 흉내 내는 방법은 둘뿐이다 —
        ///   잘함  제때(0게임분부터 10분 주기) 명령한다. 사람보다 빠르므로 상한이다
        ///   못함  한 번도 명령하지 않는다. 맨불이 판제한까지 탄다. 하한이다
        /// 사람은 이 사이 어딘가다. 두 끝을 재서 폭을 보여 주는 것이 목적이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Summer Length")]
        public static void RunSummerLengthBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            var report = new StringBuilder();
            report.AppendLine($"[여름 길이] 시드 {LargeFireSeeds.Length}개 · 연차 축(1~{SeasonFleet.MaxYear}, candidate B) · " +
                              "비화 켬(애셋 그대로 — 「끔」이라고 적혀 있었다, 2026-09-16 정정)");

            SimConfig probe = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (probe == null) return;

            float grace = probe.ReportGraceGameMinutes;
            float limit = probe.MissionLimitGameHours * 60f;
            float realToGame = probe.FireTimeScale;   // 실시간 1분 = 게임 이만큼
            float summerGameMin = probe.SummerGameMinutes;
            float winterGameMin = probe.WinterGameMinutes;
            float yearRealMinutes = (summerGameMin + winterGameMin) / realToGame;

            report.AppendLine($"  환산 실시간 1분 = 게임 {realToGame:F0}분 (1배속) · " +
                              $"정산 유예 {grace:F0}게임분 · 판제한 {limit:F0}게임분");
            report.AppendLine($"  여름 {summerGameMin:F0}게임분 + 겨울 {winterGameMin:F0}게임분 = " +
                              $"한 해 실시간 {yearRealMinutes:F1}분(1배속 · 넘침 제외 · 고정값)");
            report.AppendLine();

            // ── 1. 편성 × 플레이 품질 넷, 연차별 ────────────────────
            report.AppendLine("── 1. 판이 먹는 게임 분 (발화 대기 + 화재 + 유예) ──");
            report.AppendLine("  연차  미션상당  편성    플레이   주기평균  주기중앙  잡은판/전체  잡은판평균  판제한판");

            // (연차/편성/플레이) → 주기 평균
            var cycleMean = new Dictionary<string, float>();

            for (int year = 1; year <= SeasonFleet.MaxYear; year++)
            {
                int missionEquiv = SeasonFleet.MissionEquivalentOf(year);

                for (int fleet = 0; fleet < 2; fleet++)
                {
                    for (int play = 0; play < 2; play++)
                    {
                        var configs = new SimConfig[LargeFireSeeds.Length];
                        var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];

                        for (int i = 0; i < LargeFireSeeds.Length; i++)
                        {
                            configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                            if (configs[i] == null) return;
                            profiles[i] = fleet == 1
                                ? SeasonFleet.ProfileForYear(catalog, year) : null;
                        }

                        ScoreParts[] runs = RunMissionsParallel(
                            configs, LargeFireSeeds, missionEquiv, fleet == 1 ? 0 : 2,
                            BenchParallelDegree, profiles, idle: play == 1);

                        var cycles = new List<float>();
                        var caughtCycles = new List<float>();
                        int timedOut = 0;

                        foreach (ScoreParts run in runs)
                        {
                            cycles.Add(run.CycleGameMinutes);

                            if (run.gameMinutes >= limit - 1f) timedOut++;
                            else caughtCycles.Add(run.CycleGameMinutes);
                        }

                        float mean = 0f;
                        foreach (float c in cycles) mean += c;
                        mean /= cycles.Count;

                        float caughtMean = 0f;
                        foreach (float c in caughtCycles) caughtMean += c;
                        caughtMean = caughtCycles.Count > 0 ? caughtMean / caughtCycles.Count : 0f;

                        cycles.Sort();

                        string fleetName = fleet == 1 ? "표준" : "미션1";
                        string playName = play == 1 ? "방치" : "제때";
                        cycleMean[$"{year}/{fleetName}/{playName}"] = mean;

                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  {0,4}  미션{1,2}    {2,-6} {3,-7} {4,8:F1} {5,9:F1} {6,10}/{7,-4} {8,10:F1} {9,9}",
                            year, missionEquiv, fleetName, playName,
                            mean, cycles[cycles.Count / 2],
                            caughtCycles.Count, cycles.Count,
                            caughtMean, timedOut));
                    }
                }
            }

            // ── 2. 연차별 화재 건수와 판당 실시간 ───────────────────
            report.AppendLine();
            report.AppendLine("── 2. 연차별 여름 화재 건수 — 표준 편성·제때(잘함 상한) ──");
            report.AppendLine("  한 해 실시간은 연차와 무관하게 고정이다(위 참조). 판당 실시간이 짧을수록");
            report.AppendLine("  같은 실시간 안에 반복이 잦다는 뜻이다 — 「그 판 수가 지루한가」의 자리표.");
            report.AppendLine();
            report.AppendLine("  연차  미션상당  화재건수/여름  한해실시간(1배속)  판당실시간(1배속)");

            for (int year = 1; year <= SeasonFleet.MaxYear; year++)
            {
                int missionEquiv = SeasonFleet.MissionEquivalentOf(year);
                string key = $"{year}/표준/제때";

                if (!cycleMean.TryGetValue(key, out float mean) || mean <= 0f)
                {
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4}  미션{1,2}         —", year, missionEquiv));
                    continue;
                }

                float gamesPerYear = summerGameMin / mean;
                float perGameReal = gamesPerYear > 0f ? yearRealMinutes / gamesPerYear : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  미션{1,2}       {2,9:F1}      {3,10:F1}분        {4,10:F2}분",
                    year, missionEquiv, gamesPerYear, yearRealMinutes, perGameReal));
            }

            // ── 3. 폭 ───────────────────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 3. 잘하는 쪽과 못하는 쪽의 폭 ──");
            report.AppendLine("  연차   표준/제때   미션1/방치      배수");

            for (int year = 1; year <= SeasonFleet.MaxYear; year++)
            {
                if (!cycleMean.TryGetValue($"{year}/표준/제때", out float best)) continue;
                if (!cycleMean.TryGetValue($"{year}/미션1/방치", out float worst)) continue;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,10:F1} {2,12:F1} {3,9:F1}배",
                    year, best, worst, worst / Mathf.Max(0.01f, best)));
            }

            report.AppendLine();
            report.AppendLine("  배수가 곧 제약이다. 잘하는 쪽에 맞추면 못하는 쪽이 그 배수만큼");
            report.AppendLine("  적게 겪고, 못하는 쪽에 맞추면 잘하는 쪽이 그만큼 늘어진다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 연차3→4 절벽(35.1→7.0판/여름, Measure Summer Length v4 실측)이 규모(2.00→2.50) 몫인지
        /// 동시 발화(1→2) 몫인지를 가른다. <see cref="SimConfig.DebugForceSimultaneous"/>로 동시
        /// 발화만 강제하고 규모(연차)는 그대로 둔다 — 실제 게임이 쓰는 <c>FireScaleAtYear</c>·
        /// <c>SimultaneousIgnitionsAtYear</c> 자체는 안 건드린다(진단만, 고치지 않는다).
        ///
        /// 편성은 연차3·4 둘 다 6/4/0/0/5/4/4로 같다(Season Budget lap2) — 그래서 편성을 연차4로
        /// 고정해도 교란 변수가 안 생긴다.
        ///
        /// 2026-09-30 실측 — (i) 규모2.50·동시1(강제) = 35.1판/여름(연차3과 자리 하나까지 같다) ·
        /// (ii) 규모2.00·동시2(강제) = 7.0판/여름(연차4와 자리 하나까지 같다). <b>절벽의 100%가
        /// 동시 발화 전환이고 규모는 기여가 0이다.</b> 같은 논리로 연차1~3이 똑같은 이유도 설명된다 —
        /// 동시 1건인 한 규모가 1.0이든 2.0이든 표준 편성이 같은 주기로 처리한다(표1의
        /// 「잡은판/전체」가 연차1~3 내내 11/12로 그대로인 것과 일치).
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Year Cliff Decomposition")]
        public static void RunYearCliffDecomposition()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            SimConfig probe = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (probe == null) return;
            float summerGameMin = probe.SummerGameMinutes;

            var profile = SeasonFleet.ProfileForYear(catalog, 4); // 연차3·4 편성이 같다

            var report = new StringBuilder();
            report.AppendLine($"[연차 절벽 분해] 시드 {LargeFireSeeds.Length}개 · 표준 편성(연차4 고정) · 제때 · " +
                              "비화 켬(애셋 그대로)");
            report.AppendLine("  실측 기준선(Measure Summer Length v4) — 연차3(규모2.00·동시1) 35.1판/여름 · " +
                              "연차4(규모2.50·동시2) 7.0판/여름");
            report.AppendLine();
            report.AppendLine("  조건                              평균주기(게임분)  판/여름");

            void RunOne(string label, int missionForScale, int? forceSim)
            {
                SimConfig.DebugForceSimultaneous = forceSim;

                var configs = new SimConfig[LargeFireSeeds.Length];
                for (int i = 0; i < LargeFireSeeds.Length; i++)
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);

                var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];
                for (int i = 0; i < profiles.Length; i++) profiles[i] = profile;

                ScoreParts[] runs = RunMissionsParallel(configs, LargeFireSeeds, missionForScale, 0,
                                                        BenchParallelDegree, profiles, idle: false);

                float mean = 0f;
                foreach (ScoreParts r in runs) mean += r.CycleGameMinutes;
                mean /= runs.Length;

                float gamesPerSummer = mean > 0f ? summerGameMin / mean : 0f;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-32}  {1,14:F1}  {2,7:F1}", label, mean, gamesPerSummer));

                SimConfig.DebugForceSimultaneous = null;
            }

            // (i) 연차4 규모(2.50) · 동시 강제 1  — 「규모만 올리면?」
            RunOne("(i) 규모2.50 · 동시1(강제)", 7, 1);
            // (ii) 연차3 규모(2.00) · 동시 강제 2 — 「동시만 올리면?」
            RunOne("(ii) 규모2.00 · 동시2(강제)", 5, 2);

            report.AppendLine();
            report.AppendLine("  읽기 — (i)가 35.1에 가까우면 동시 발화가 절벽의 원인, 7.0에 가까우면 규모가 원인이다.");
            report.AppendLine("  (ii)는 반대 확인 — 7.0에 가까우면 동시 발화가 원인, 35.1에 가까우면 규모가 원인이다.");
            report.AppendLine("  SimConfig.DebugForceSimultaneous = null (원복 확인).");

            Debug.Log(report.ToString());
        }



        /// <remarks>
        /// 편성 — <b>시즌 표준 편성</b>(SeasonFleet). 미션 번호대로 상점을 산다.
        /// </remarks>
        /// <summary>
        /// 판 하나가 달력에서 몇 게임 분을 먹나. 그리고 정산 유예가 그중 몇 %인가.
        ///
        /// <b>유예가 판 결과를 바꾸는지도 같이 잰다.</b> 안 바뀌는 것이 맞는 답이다 —
        /// 점수는 Report에 <b>들어가는 순간</b> 확정되고, 유예는 그 뒤에 흐르며,
        /// 다음 판은 <c>ResetForNextFire</c>로 격자를 지우고 시작하기 때문이다.
        /// 그래서 여기서 "두 쪽이 똑같다"가 나오면 계기 고장이 아니라 증명이다.
        /// 반대로 <b>갈리면</b> 유예가 어딘가로 새고 있다는 뜻이라 그게 버그다.
        ///
        /// CLAUDE.md에 "조건을 바꿨는데 숫자가 같으면 계기를 의심하라"고 적혀 있다.
        /// 그 규칙이 안 걸리는 경우가 이것이다 — <b>같아야 하는 이유를 먼저 적어 둔</b>
        /// 비교다. 그래서 유예가 실제로 흘렀다는 증거(누적 유예 분)를 따로 찍는다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Fire Cycle")]
        public static void RunFireCycleBench()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("ShopCatalog.asset을 못 찾았다."); return; }

            // 실시간 30·45·60초를 게임 분으로 옮긴 값과, 지금(유예 없음)을 나란히.
            float[] graceSeconds = { 0f, 30f, 45f, 60f };
            int[] missions = { 1, 5, 9 };

            var report = new StringBuilder();
            report.AppendLine($"[판 주기] 시드 {LargeFireSeeds.Length}개 · 시즌 표준 편성 · 비화 켬(애셋 그대로 — 「끔」이라고 적혀 있었다, 2026-09-16 정정)");
            report.AppendLine("  한 판이 먹는 시간 = 발화 대기 + 화재 + 정산 유예");
            report.AppendLine();

            // ── 1. 유예가 판 결과를 바꾸는가 ────────────────────────
            report.AppendLine("── 1. 유예 0초 대 45초 — 판 결과가 갈리나 ──");
            report.AppendLine("   시드   점수(0초)    점수(45초)   소실(0→45)     판시간(게임분)");

            int differ = 0;
            float graceTotal = 0f;

            foreach (int seed in LargeFireSeeds)
            {
                var got = new ScoreParts[2];

                for (int pass = 0; pass < 2; pass++)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, 6f, 0.55f, true);
                    if (config == null) return;
                    // 유예를 갈아 끼운다. 메인 스레드 전용이라 여기서 미리 한다.
                    var edit = new SerializedObject(config);
                    edit.FindProperty("reportGraceSeconds").floatValue = pass == 0 ? 0f : 45f;
                    edit.ApplyModifiedPropertiesWithoutUndo();

                    got[pass] = RunMissionWith(config, seed, 9, 2,
                                               SeasonFleet.ProfileFor(catalog, 9));
                }

                bool same = Mathf.Abs(got[0].Final - got[1].Final) < 0.01f
                            && got[0].lostCells == got[1].lostCells
                            && Mathf.Abs(got[0].gameMinutes - got[1].gameMinutes) < 0.01f;
                if (!same) differ++;

                graceTotal += got[1].graceGameMinutes;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,10:F0} {2,13:F0} {3,8}→{4,-8} {5,10:F1}{6}",
                    seed, got[0].Final, got[1].Final,
                    got[0].lostCells, got[1].lostCells, got[0].gameMinutes,
                    same ? "" : "   ← 갈렸다"));
            }

            report.AppendLine();
            report.AppendLine(differ == 0
                ? $"  갈린 시드 0개 — 유예는 달력만 먹고 판 안을 안 건드린다(예상대로).\n"
                + $"  유예가 실제로 흘렀다는 증거: 누적 {graceTotal:F0}게임분이 판 밖에 더해졌다."
                : $"  <b>갈린 시드 {differ}개 — 유예가 판 안으로 새고 있다.</b>");

            // ── 2. 판이 먹는 시간과 유예 비중 ───────────────────────
            report.AppendLine();
            report.AppendLine("── 2. 판이 먹는 게임 분 (유예 제외) ──");
            report.AppendLine("  미션   최소    중앙    최대   판제한까지 간 시드");

            var byMission = new Dictionary<int, List<float>>();

            foreach (int mission in missions)
            {
                var lengths = new List<float>();
                int timedOut = 0;

                var configs = new SimConfig[LargeFireSeeds.Length];
                var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];

                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true);
                    if (configs[i] == null) return;
                    profiles[i] = SeasonFleet.ProfileFor(catalog, mission);
                }

                ScoreParts[] runs = RunMissionsParallel(configs, LargeFireSeeds, mission, 2, 8, profiles);

                float limit = configs[0].MissionLimitGameHours * 60f;
                foreach (ScoreParts run in runs)
                {
                    lengths.Add(run.gameMinutes);
                    if (run.gameMinutes >= limit - 1f) timedOut++;
                }

                lengths.Sort();
                byMission[mission] = lengths;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,7:F1} {2,7:F1} {3,7:F1} {4,10}/{5}",
                    mission, lengths[0], lengths[lengths.Count / 2],
                    lengths[lengths.Count - 1], timedOut, lengths.Count));
            }

            // ── 3. 유예 길이별 비중 ─────────────────────────────────
            report.AppendLine();
            report.AppendLine("── 3. 유예가 한 판에서 차지하는 비중 (중앙값 판 기준) ──");
            report.AppendLine("  실시간   게임분    미션1     미션5     미션9");

            SimConfig probe = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true);
            if (probe == null) return;
            float toGameMin = probe.FireTimeScale / 60f;

            foreach (float real in graceSeconds)
            {
                float graceMin = real * toGameMin;

                string Share(int mission)
                {
                    List<float> lengths = byMission[mission];
                    float mid = lengths[lengths.Count / 2];
                    return string.Format(CultureInfo.InvariantCulture,
                                         "{0,7:F1}%", 100f * graceMin / (mid + graceMin));
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5:F0}초 {1,8:F1} {2,9} {3,9} {4,9}",
                    real, graceMin, Share(1), Share(5), Share(9)));
            }

            report.AppendLine();
            report.AppendLine("  비중이 한 자릿수면 유예는 달력 압력이 아니다 — 실시간 압력일 뿐이다.");
            report.AppendLine("  달력을 실제로 먹이려면 유예가 아니라 판 길이 쪽을 봐야 한다([3]).");

            Debug.Log(report.ToString());
        }


        /// <summary>
        /// 지도 한가운데에서 바깥으로 훑어 첫 가연 셀에 불을 붙인다.
        /// 가운데가 도로·수면일 수 있어 한 점만 찍으면 시드에 따라 실패한다.
        /// </summary>
        private static bool TryIgniteNearCentre(FireGrid grid, out Vector2Int lit)
        {
            int cx = grid.Width / 2, cy = grid.Height / 2;

            for (int radius = 0; radius < grid.Width / 2; radius++)
            {
                for (int oy = -radius; oy <= radius; oy++)
                {
                    for (int ox = -radius; ox <= radius; ox++)
                    {
                        if (Mathf.Max(Mathf.Abs(ox), Mathf.Abs(oy)) != radius) continue;

                        if (!grid.TryIgnite(cx + ox, cy + oy)) continue;

                        lit = new Vector2Int(cx + ox, cy + oy);
                        return true;
                    }
                }
            }

            lit = default;
            return false;
        }

        /// <summary>
        /// 지금 불의 <b>화두</b>(바람 방향으로 가장 멀리 나간 연소 셀)와 가로폭.
        ///
        /// BurningCentroid + 상수로 잡지 않는다. 불이 커지면 중심에서 60셀이
        /// 화두보다 뒤일 수도 앞일 수도 있어, 같은 상수가 판마다 다른 자리를 뜻한다.
        ///
        /// 방향은 <see cref="SimConfig.WindDirection"/>을 쓴다.
        /// <c>grid.SpreadDirection</c>은 연소 무게중심에서 뽑으므로 동시 발화가
        /// 여러 건이면 못 쓴다 — CLAUDE.md에 그렇게 적혀 있다.
        ///
        /// <b>한계: 가장 큰 불 하나가 아니라 "가장 앞선 연소 셀" 하나만 본다.</b>
        /// 동시 발화가 여러 건이면 그중 바람 아래쪽 끝 하나에만 선을 긋는다.
        /// 미션 5·9·11이 동시 발화라 그 판에서는 나머지 불이 방치된다.
        /// "어느 불에 그을까"는 또 하나의 정책이고 아직 안 정했다.
        /// </summary>
        private static bool TryFireHead(FireGrid grid, SimConfig config, out Vector2 head,
                                        out Vector2 wind, out float crossSpanCells)
        {
            head = default;
            crossSpanCells = 0f;

            wind = config.WindDirection;
            wind = wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;
            var across = new Vector2(-wind.y, wind.x);

            float bestAlong = float.MinValue;
            float minAcross = float.MaxValue, maxAcross = float.MinValue;
            bool any = false;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    CellState state = grid.GetCell(x, y).state;
                    if (state != CellState.Burning && state != CellState.Igniting) continue;

                    var point = new Vector2(x + 0.5f, y + 0.5f);
                    float along = Vector2.Dot(point, wind);

                    if (along > bestAlong) { bestAlong = along; head = point; }

                    float cross = Vector2.Dot(point, across);
                    minAcross = Mathf.Min(minAcross, cross);
                    maxAcross = Mathf.Max(maxAcross, cross);
                    any = true;
                }
            }

            if (any) crossSpanCells = maxAcross - minAcross;
            return any;
        }

        /// <summary>
        /// 화두 앞(또는 위)에 바람과 직각인 선을 만든다.
        ///
        /// 길이는 <b>불의 가로폭 + 여유</b>와 <b>적재량</b> 중 작은 쪽이다.
        /// 적재를 빈 지도에 버리지 않기 위함이다.
        /// </summary>
        /// <param name="aheadCells">화두에서 바람 방향으로 얼마나 앞에 그을지.</param>
        /// <param name="maxCells">적재량이 허용하는 경로 셀 수.</param>
        private static List<Vector2Int> BuildAerialLine(FireGrid grid, SimConfig config,
                                                        float aheadCells, int maxCells)
        {
            if (!TryFireHead(grid, config, out Vector2 head, out Vector2 wind,
                             out float crossSpan))
                return null;

            var across = new Vector2(-wind.y, wind.x);
            Vector2 centre = head + wind * aheadCells;

            // 불 가로폭에 양옆 6셀씩 물린다. 딱 맞게 그으면 옆으로 돌아 나간다.
            int want = Mathf.CeilToInt(crossSpan) + 12;
            int length = Mathf.Clamp(Mathf.Min(want, maxCells), 1, maxCells);
            int half = length / 2;

            var cells = new List<Vector2Int>();

            for (int i = -half; i <= half; i++)
            {
                Vector2 point = centre + across * i;
                int x = Mathf.FloorToInt(point.x), y = Mathf.FloorToInt(point.y);

                if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;
                if (cells.Count > 0 && cells[cells.Count - 1] == new Vector2Int(x, y)) continue;

                cells.Add(new Vector2Int(x, y));
            }

            return cells.Count > 0 ? cells : null;
        }

        /// <summary>
        /// 고정익에게 선 명령을 낸다. <b>이것이 벤치의 살포 정책이다.</b>
        ///
        /// SEAT와 LAT은 같은 선을 그으면 안 된다. 명령 경로는 같지만(UsesLine)
        /// 싣는 것이 반대 성격이기 때문이다.
        ///   SEAT 지연제  ApplyRetardant가 Unburnt가 아니면 <b>거부</b>한다.
        ///                불 위에 그으면 한 셀도 안 먹으므로 화두 <b>앞</b>에 긋는다
        ///   LAT  물      연소 셀에 진화 진행도를 준다. 앞에만 그으면 그 효과가
        ///                통째로 버려지므로 화두 <b>위</b>에 긋는다
        ///
        /// ── 이 정책은 선택이다. 안 고른 대안과 이유 ──────────────
        ///   (B) 측면 두 줄(바람과 평행) — 실제 소방에서 흔하고 정면 차단보다
        ///       성공률이 높다. 적재를 반씩 나눠야 하고 어느 쪽에 얼마를 줄지가
        ///       또 정책이 되어, 첫 정책으로는 변수가 많아 뒤로 미뤘다.
        ///   (C) 불 둘레를 따라가는 호 — 가장 그럴듯하지만 경로 생성이 복잡하고
        ///       경로가 조금만 달라져도 결과가 갈려 A/B 잡음이 커진다.
        ///   (D) 건물·자산 앞에 긋기 — 격자에 "지킬 것"이 건물 연료 타입뿐이라
        ///       목표를 고르는 규칙을 새로 만들어야 한다.
        ///
        /// 앞 거리 8셀의 근거는 <see cref="RunFireHeadSpeedProbe"/>가 재는
        /// 화두 전진 속도와 지연제 하드 차단 지속(농도 0.3까지 630시뮬초)이다.
        /// </summary>
        private static void OrderLineAircraft(FireGrid grid, Units.UnitManager units,
                                              SimConfig config)
        {
            if (grid.BurningCount == 0) return;

            foreach (Units.Aircraft craft in units.Aircraft)
            {
                if (craft.Lost || !craft.UsesLine) continue;
                if (craft.Activity != Units.AircraftActivity.Idle) continue;

                // 적재량이 허용하는 경로 길이. 값을 아는 쪽에서 받아 쓴다 —
                // 여기서 120·60을 박아 두면 애셋을 고칠 때 조용히 어긋난다.
                float perCell = craft.CarriesRetardant
                    ? config.RetardantLitresPerCell : config.LatLitresPerCell;

                int maxCells = Mathf.Max(1, Mathf.FloorToInt(craft.Capacity / perCell));
                float ahead = craft.CarriesRetardant ? SeatLineAheadCells : 0f;

                List<Vector2Int> line = BuildAerialLine(grid, config, ahead, maxCells);
                if (line != null) craft.OrderLine(line);
            }
        }

        /// <summary>
        /// SEAT가 화두에서 몇 셀 앞에 선을 긋나.
        ///
        /// 위아래로 좁힌 값이다.
        ///   위  지연제 하드 차단이 630시뮬초까지만 산다(지속 6게임시간 ×
        ///       FireTimeScale 24 = 900초, 그중 농도 0.3까지가 70%).
        ///       그 안에 불이 닿아야 하므로 <b>화두 전진 속도 × 630초</b>가 상한이다.
        ///   아래 뿌리는 순간 이미 타고 있으면 거부된다. 비행+살포가 10시뮬초
        ///       남짓이라 그 사이 화두는 거의 안 움직인다 — 앞이기만 하면 된다.
        /// </summary>
        private const float SeatLineAheadCells = 8f;

        /// <remarks>
        /// 편성 무관 — 격자만 돌린다. 유닛을 만들지 않는다.
        /// </remarks>
        /// <summary>
        /// 화두가 시뮬 1초에 몇 셀 나아가나. SEAT 선을 화두 앞 몇 셀에 그을지의 근거다.
        ///
        /// 추정으로 8셀을 잡아 뒀는데(0.06셀/시뮬초 가정) 그 가정을 여기서 잰다.
        /// 상한은 지연제 하드 차단이 사는 630시뮬초 안에 불이 닿는 거리다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Fire Head Speed")]
        public static void RunFireHeadSpeedProbe()
        {
            var report = new StringBuilder();
            report.AppendLine("[화두 속도] 바람 방향으로 가장 멀리 나간 연소 셀의 전진 속도");
            report.AppendLine("  유닛 없음 — 맨불이 퍼지는 속도다. 소방차가 붙으면 더 느려진다.");
            report.AppendLine();
            report.AppendLine("  재는 것은 <불이 N셀 앞으로 오기까지 걸린 시뮬초>다.");
            report.AppendLine("  SEAT 선의 관건이 정확히 그것이다 — 지연제 하드 차단 630초 안에");
            report.AppendLine("  불이 선에 닿아야 막는다. 닿기 전에 마르면 헛수고다.");
            report.AppendLine();
            report.AppendLine("   시드   +4셀    +8셀   +16셀   +32셀   불 꺼짐   가장 멀리");

            var reach8 = new List<float>();

            foreach (int seed in LargeFireSeeds)
            {
                SimConfig config = BuildScoringConfig(seed);
                if (config == null) return;

                var grid = NewGrid(config);

                // 맨불을 직접 붙인다. BeginNextFire는 판을 무장만 하고 실제 착화는
                // Mission.Tick이 한다 — 처음에 grid.Tick만 돌려 놓고 "속도 0"을
                // 열두 시드에서 똑같이 받았다. 유닛 없이 재려면 이쪽이 맞다.
                if (!TryIgniteNearCentre(grid, out Vector2Int lit))
                {
                    report.AppendLine($"  {seed,5} 착화 실패 — 가연 셀을 못 찾았다");
                    continue;
                }

                float step = config.TickInterval;
                float start = -1f, furthest = 0f, wentOut = -1f;
                var reachedAt = new Dictionary<int, float>();

                for (float t = 0f; t <= 2000f; t += step)
                {
                    grid.Tick(step);

                    if (!TryFireHead(grid, config, out Vector2 head, out Vector2 wind, out _))
                    {
                        // 화선이 사라졌다. "안 움직였다"와 구분해서 적어야 한다 —
                        // 둘 다 0으로 찍으면 계기가 거짓말한다.
                        if (start >= 0f && wentOut < 0f) wentOut = t;
                        break;
                    }

                    float along = Vector2.Dot(head, wind);
                    if (start < 0f) start = along;

                    float advance = along - start;
                    furthest = Mathf.Max(furthest, advance);

                    foreach (int mark in new[] { 4, 8, 16, 32 })
                        if (!reachedAt.ContainsKey(mark) && advance >= mark) reachedAt[mark] = t;
                }

                string At(int mark) => reachedAt.TryGetValue(mark, out float v)
                    ? v.ToString("F0", CultureInfo.InvariantCulture) : "못감";

                if (reachedAt.TryGetValue(8, out float t8)) reach8.Add(t8);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,6} {2,7} {3,7} {4,7} {5,9} {6,9:F0}셀",
                    seed, At(4), At(8), At(16), At(32),
                    wentOut >= 0f ? wentOut.ToString("F0", CultureInfo.InvariantCulture) : "안꺼짐",
                    furthest));
            }

            report.AppendLine();

            if (reach8.Count > 0)
            {
                reach8.Sort();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  8셀까지 걸린 시간 — 최소 {0:F0} · 중앙값 {1:F0} · 최대 {2:F0} 시뮬초 " +
                    "({3}/{4}시드가 8셀에 닿았다)",
                    reach8[0], reach8[reach8.Count / 2], reach8[reach8.Count - 1],
                    reach8.Count, LargeFireSeeds.Length));
            }

            report.AppendLine();
            report.AppendLine($"  판정 — SEAT 앞 거리 {SeatLineAheadCells:F0}셀이 맞으려면");
            report.AppendLine("  '8셀까지 걸린 시간'이 630시뮬초보다 <b>작아야</b> 한다.");
            report.AppendLine("  크면 지연제가 마른 뒤에 불이 도착한다 — 그때는 거리를 줄여야 한다.");

            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 중형 헬기 2 · <b>SEAT 1 · LAT 1</b>.
        /// 고정익을 넣고 선 명령을 켠 쪽과 끈 쪽을 나란히 돌린다.
        /// </remarks>
        /// <summary>
        /// 고정익 선 명령이 판을 어떻게 바꾸나. 켠 쪽과 끈 쪽을 같은 시드로 돌린다.
        ///
        /// 끈 쪽이 지금까지의 상태다 — SEAT·LAT을 사 놓고도 한 번도 안 띄운 판.
        /// 그래서 크게 움직여도 이상한 것이 아니다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Fixed Wing Line")]
        public static void RunFixedWingLineBench()
        {
            const float Revenue = 6f;
            const float Cap = 0.55f;

            // 고정익은 프로필로만 생긴다. RunMissionWith의 helis 인자는 중형 헬기만
            // 띄운다 — 처음에 profile: null로 돌려 놓고 "SEAT 1 · LAT 1"이라고 적었다가
            // 열두 시드가 소수점까지 같고 지연제 0셀로 나왔다. 기체가 아예 없었다.
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                "Assets/_Project/Data/ShopCatalog.asset");

            if (catalog == null) { Debug.LogError("[고정익] ShopCatalog.asset이 없다."); return; }

            var report = new StringBuilder();
            report.AppendLine($"[고정익 선 명령] 미션 9 · 시드 {LargeFireSeeds.Length}개 · <b>비화 끔</b>");
            report.AppendLine("  편성 소방차 3 · 대원 1 · 중형 헬기 2 · SEAT 1 · LAT 1");
            report.AppendLine("  끔 = 지금까지의 상태(사 놓고 한 번도 안 띄움) · 켬 = 선 명령");
            report.AppendLine();
            report.AppendLine("   시드   소실(끔→켬)      진화(끔→켬)     점수(끔→켬)     뿌림  막음  닿음  달굼");

            var lostOff = new List<float>(); var lostOn = new List<float>();
            var supOff = new List<float>(); var supOn = new List<float>();
            var scoreOff = new List<float>(); var scoreOn = new List<float>();
            int totalApplied = 0, totalHeld = 0, totalTouched = 0, totalHeated = 0;

            foreach (int seed in LargeFireSeeds)
            {
                var got = new ScoreParts[2];

                for (int pass = 0; pass < 2; pass++)
                {
                    SimConfig config = BuildMissionConfig(seed, 1f, Revenue, Cap, true);
                    if (config == null) return;

                    // 비화를 끈다. 비화는 연소 셀마다 난수를 뽑으므로 행동이 조금만
                    // 달라져도 화재 전개가 통째로 갈린다 — 처음에 켠 채로 돌려서
                    // 지연제가 0셀을 막은 시드가 점수 +15,000으로 나왔다.
                    // 그건 선의 효과가 아니라 난수가 갈린 것이다.
                    var noSpot = new SerializedObject(config);
                    noSpot.FindProperty("spotFireEnabled").boolValue = false;
                    noSpot.ApplyModifiedPropertiesWithoutUndo();

                    // 편성은 프로필로 만든다. 두 조건이 <b>같은 편성</b>이어야
                    // 선 명령만의 차이가 나온다.
                    var profile = new Game.PlayerProfile(catalog);
                    profile.Earn(1000000f);
                    profile.TryBuy(Game.UpgradeKind.MediumHeli, out _);
                    profile.TryBuy(Game.UpgradeKind.MediumHeli, out _);
                    profile.TryBuy(Game.UpgradeKind.Seat, out _);
                    profile.TryBuy(Game.UpgradeKind.Lat, out _);

                    got[pass] = RunMissionWith(config, seed, 9, 0, profile,
                                               orderLines: pass == 1);
                }

                lostOff.Add(got[0].lostCells); lostOn.Add(got[1].lostCells);
                supOff.Add(got[0].suppressedCells); supOn.Add(got[1].suppressedCells);
                scoreOff.Add(got[0].Final); scoreOn.Add(got[1].Final);

                totalApplied += got[1].retardantApplied;
                totalHeld += got[1].retardantHeld;
                totalTouched += got[1].retardantTouched;
                totalHeated += got[1].retardantHeated;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,6}→{2,-7} {3,5}→{4,-7} {5,8:F0}→{6,-9:F0} {7,5} {8,5} {9,5} {10,5}",
                    seed, got[0].lostCells, got[1].lostCells,
                    got[0].suppressedCells, got[1].suppressedCells,
                    got[0].Final, got[1].Final,
                    got[1].retardantApplied, got[1].retardantHeld,
                    got[1].retardantTouched, got[1].retardantHeated));
            }

            float Mid(List<float> values) { values.Sort(); return values[values.Count / 2]; }

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  중앙값  소실 {0:F0} → {1:F0} · 진화 {2:F0} → {3:F0} · 점수 {4:F0} → {5:F0}",
                Mid(lostOff), Mid(lostOn), Mid(supOff), Mid(supOn),
                Mid(scoreOff), Mid(scoreOn)));
            report.AppendLine();
            report.AppendLine($"  지연제 — 뿌림 {totalApplied} · 막음 {totalHeld} · " +
                              $"닿음 {totalTouched} · 달굼 {totalHeated}");
            report.AppendLine("    뿌림 = ApplyRetardant가 받은 셀 (아무 데나 뿌려도 오른다)");
            report.AppendLine("    막음 = 열이 기본 임계를 넘었는데 못 붙은 셀 (RetardantHeldCells)");
            report.AppendLine("    닿음 = 옆에 타는 셀이 온 적 있는 지연제 셀");
            report.AppendLine("    달굼 = 열이 기본 임계의 절반을 넘긴 지연제 셀");
            report.AppendLine("  <b>막은 셀이 0이면 정책이 헛돈 것이다.</b> 선이 불과 안 만났거나,");
            report.AppendLine("  뿌릴 때 이미 타고 있어 ApplyRetardant가 전부 거부한 것이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 표준 편성의 지상 부분(소방차 증차 · 대원 · 물탱크 · 살수 · 이동 레벨)만 복사한 프로필.
        /// 항공기는 0기다 — 위에 기종을 하나씩 얹어 짝 비교를 만든다.
        /// </summary>
        private static Game.PlayerProfile GroundOnlyProfile(Game.ShopCatalog catalog, Game.PlayerProfile source)
        {
            var profile = new Game.PlayerProfile(catalog);
            profile.Earn(10_000_000f);
            foreach (Game.UpgradeKind kind in new[] { Game.UpgradeKind.ExtraTruck, Game.UpgradeKind.ExtraCrew,
                                                       Game.UpgradeKind.TankCapacity, Game.UpgradeKind.SprayRate,
                                                       Game.UpgradeKind.MoveSpeed })
                for (int i = 0; i < source.LevelOf(kind); i++) profile.TryBuy(kind, out _);
            return profile;
        }

        /// <remarks>
        /// 편성 — 미션 N 표준 편성(SeasonFleet)의 지상 부분 위에 기종을 하나씩 얹는다.
        /// 이탈 빠름 · 벤치 출동 ③ · 비화 끔 · 새 점수식.
        /// </remarks>
        /// <summary>
        /// <b>항공기 한 기종이 판에 얼마를 보태나</b> — 사람의 관찰 「항공기 효과가 안 느껴진다」
        /// (2026-09-17)에 답하는 짝 A/B. 지상 편성은 그대로 두고 항공기만 0 · 경헬 1 · 중형 1 ·
        /// SEAT 1(선) · LAT 1(선) · 표준(경헬 3 · 중형 2) · 표준 + SEAT + LAT으로 바꾼다.
        /// 비화를 끄므로 같은 시드의 차이가 곧 그 기종의 효과다.
        ///
        /// 사람이 「효과가 없다」고 본 판은 미션 1~6(진화 1~7셀)이었다 — 그래서 미션 5(사람의 판)와
        /// 미션 9(규모 ×3.0 · 벤치가 대개 못 잡는 조건) 둘을 돈다. 작은 불에서는 소방차만으로 잡혀
        /// 항공기가 보탤 자리가 없다는 것이 숫자로 보여야 한다.
        ///
        /// <c>Measure Fixed Wing Line</c>(고정익 선 켬/끔 · 미션 1 지상 편성 · 이탈 없음)과 다른 자다 —
        /// 그쪽은 「선 명령이 헛도나」, 이쪽은 「기종이 점수를 움직이나」.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft Effect")]
        public static void RunAircraftEffectBench() => RunAircraftEffectBench(null, new[] { 5, 9 });

        /// <summary>속도를 공통 22로 되돌려 돈다 — 선 살포 수정(틱당 한 칸 → 시간 예산)만의 효과를 애셋 속도(실제)와 가른다.</summary>
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft Effect (speed 22)")]
        public static void RunAircraftEffectBenchSpeed22() => RunAircraftEffectBench(AirSpeedCandidates[0], new[] { 5, 9 });

        /// <summary>
        /// <b>미션 몇부터 항공기가 값을 하나</b>(2026-09-21 · 웹 클로드 물음) — 같은 짝 A/B를 미션 5 · 7 · 9 · 11로 돌려 「+」로
        /// 넘어가는 자리를 찾는다. 상점에서 헬기를 살 수 있게 되는 시점(SeasonFleet 표 · 미션 2 중형 1 · 미션 4 경헬 1 ·
        /// 미션 5 중형 2)과 대 본다 — 살 수 있게 되는 시점이 값을 하는 시점보다 훨씬 이르면 그 자체가 답이다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft Effect (m5 m7 m9 m11)")]
        public static void RunAircraftEffectCurve() => RunAircraftEffectBench(null, new[] { 5, 7, 9, 11 });

        private static void RunAircraftEffectBench(AirSpeedSet? speedOverride, int[] missions)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[항공 효과] ShopCatalog.asset이 없다."); return; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var report = new StringBuilder();
            SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);
            if (head == null) return;
            if (speedOverride.HasValue) ApplyAirSpeeds(head, speedOverride.Value);
            report.AppendLine($"[항공 효과] 미션 {string.Join(" · ", missions)} · 시드 {LargeFireSeeds.Length}개 · 표준 편성의 지상 부분 + 기종 하나씩 · " +
                              $"이탈 {EvacFastLabel} · 벤치 출동 ③ · {SpotFireLabel(head)} · 수익 ×{head.IgnitionRevenueMultiplier:G} · " +
                              $"상한 {head.LostPenaltyCapFraction:G} · 새 점수식(NetTotal)");
            report.AppendLine($"  항공기 속도(경/중/SEAT/LAT 셀/초) {head.AircraftSpeedFor(Units.AircraftKind.LightHeli):G}/{head.AircraftSpeedFor(Units.AircraftKind.MediumHeli):G}/" +
                              $"{head.AircraftSpeedFor(Units.AircraftKind.Seat):G}/{head.AircraftSpeedFor(Units.AircraftKind.Lat):G}" +
                              (speedOverride.HasValue ? $" (벤치가 덮어씀: {speedOverride.Value.name})" : " (애셋)"));
            report.AppendLine("  짝 차이 = 같은 시드의 (조건 − 항공 없음). 비화 끔이라 차이가 곧 그 기종의 효과다.");

            foreach (int mission in missions)
            {
                Game.PlayerProfile standard = SeasonFleet.ProfileFor(catalog, mission);
                var conditions = new List<(string name, System.Func<Game.PlayerProfile> make, bool lines)>
                {
                    ("항공 없음",        () => GroundOnlyProfile(catalog, standard), false),
                    ("+경헬 1",          () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.LightHeli, out _); return p; }, false),
                    ("+중형 1",          () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.MediumHeli, out _); return p; }, false),
                    ("+SEAT 1 (선)",     () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.Seat, out _); return p; }, true),
                    ("+LAT 1 (선)",      () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.Lat, out _); return p; }, true),
                    ("표준 항공",        () => SeasonFleet.ProfileFor(catalog, mission), false),
                    ("표준 + SEAT + LAT", () => { var p = SeasonFleet.ProfileFor(catalog, mission); p.Earn(10_000_000f); p.TryBuy(Game.UpgradeKind.Seat, out _); p.TryBuy(Game.UpgradeKind.Lat, out _); return p; }, true),
                };

                report.AppendLine();
                report.AppendLine($"── 미션 {mission} · {ScaleLabel(mission)} · 지상 편성 {FleetLabel(GroundOnlyProfile(catalog, standard), head)} ──");
                report.AppendLine("  조건                  편성(경/중/S/L)  점수 평균    중앙값   짝 차이 평균 ± SE   +/−/0   진화   소실  통제  통제분  물값   출격·임차  지연제  물띠");

                var scoresByCond = new List<float[]>();
                foreach (var (name, make, lines) in conditions)
                {
                    var configs = new SimConfig[LargeFireSeeds.Length];
                    var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];
                    for (int i = 0; i < LargeFireSeeds.Length; i++)
                    {
                        configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                        if (configs[i] == null) return;
                        if (speedOverride.HasValue) ApplyAirSpeeds(configs[i], speedOverride.Value);
                        profiles[i] = make();
                    }
                    ScoreParts[] runs = RunMissionsParallel(configs, LargeFireSeeds, mission, 0, BenchParallelDegree,
                                                            profiles, evacMargin: EvacFastMargin, orderLines: lines);

                    var scores = new float[runs.Length];
                    for (int i = 0; i < runs.Length; i++) scores[i] = runs[i].Final;
                    scoresByCond.Add(scores);
                    float[] baseline = scoresByCond[0];

                    float mean = 0f, sup = 0f, lost = 0f, water = 0f, hire = 0f, ctrlMin = 0f;
                    int controlled = 0, ret = 0, wet = 0, plus = 0, minus = 0, zero = 0;
                    var diffs = new List<float>();
                    for (int i = 0; i < runs.Length; i++)
                    {
                        mean += scores[i]; sup += runs[i].suppressedCells; lost += runs[i].lostCells;
                        water += runs[i].waterCost; hire += runs[i].sortie + runs[i].dozerHire;
                        ret += runs[i].coverage.retardantCells; wet += runs[i].coverage.wetBlockCells;
                        if (runs[i].firesControlled == runs[i].firesTotal) { controlled++; ctrlMin += runs[i].controlGameMinutes; }
                        float d = scores[i] - baseline[i];
                        diffs.Add(d);
                        if (d > 0.5f) plus++; else if (d < -0.5f) minus++; else zero++;
                    }
                    int n = runs.Length;
                    mean /= n;
                    var sorted = new List<float>(scores); sorted.Sort();
                    float median = sorted[n / 2];
                    float dMean = 0f; foreach (float d in diffs) dMean += d; dMean /= n;
                    float dVar = 0f; foreach (float d in diffs) dVar += (d - dMean) * (d - dMean);
                    float dSe = n > 1 ? Mathf.Sqrt(dVar / (n - 1)) / Mathf.Sqrt(n) : 0f;

                    Game.PlayerProfile sample = make();
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-20} {1,2}/{2,2}/{3,2}/{4,2}     {5,10:N0}  {6,9:N0}  {7,9:N0} ± {8,-7:N0}  {9,2}/{10,2}/{11,2}  {12,5:F0}  {13,5:F0}  {14,2}/{15,2}  {16,5:F0}  {17,6:N0}  {18,8:N0}  {19,5}  {20,5}",
                        name, sample.LightHeliCount, sample.MediumHeliCount, sample.SeatCount, sample.LatCount,
                        mean, median, dMean, dSe, plus, minus, zero,
                        sup / n, lost / n, controlled, n, controlled > 0 ? ctrlMin / controlled : 0f,
                        water / n, hire / n, ret / n, wet / n));
                }

                report.AppendLine();
                report.Append("  시드별 점수   ");
                foreach (var (name, _, _) in conditions) report.Append($"{name,-14}");
                report.AppendLine();
                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    report.Append($"  {LargeFireSeeds[i],5}         ");
                    foreach (float[] col in scoresByCond) report.Append(string.Format(CultureInfo.InvariantCulture, "{0,-14:N0}", col[i]));
                    report.AppendLine();
                }
            }

            report.AppendLine();
            report.AppendLine("  읽기 — 「통제분」은 다 잡은 판의 통제 시각(게임분) 평균. 「출격·임차」는 출격료 + 시간당 임차료(헬기) + 불도저 대여.");
            report.AppendLine("  「+/−/0」은 같은 시드에서 항공 없음보다 점수가 오른/내린/같은(±0.5) 시드 수. 통제 n/12가 같은데 점수가 같으면");
            report.AppendLine("  그 판은 항공기가 닿기 전에 지상이 잡은 것이다.");
            report.AppendLine($"  {sw.Elapsed.TotalSeconds:F0}초");
            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 항공기 속도 후보 한 벌(셀/시뮬초 · 경 · 중 · SEAT · LAT). 환산은 km/h × 24(게임초/시뮬초) ÷ 3.6 ÷ 20m = km/h ÷ 3 —
        /// 도로 위 소방차 75km/h = 25셀/초가 그 검산이다.
        /// </summary>
        private struct AirSpeedSet
        {
            public string name; public float light, medium, seat, lat;
        }

        /// <summary>
        /// 값 후보 — 임의 값이 아니라 실제 기종 순항 속도의 자릿수에서 왔다(헬기 200~250 · SEAT 250~300 · LAT 500~650km/h).
        /// 「실제」 = 그 자릿수 그대로, 「반」 = 그 절반, 「지금」 = 애셋 공통값 22. 값은 사람이 고른다.
        /// </summary>
        private static readonly AirSpeedSet[] AirSpeedCandidates =
        {
            new AirSpeedSet { name = "지금 22",   light = 22f, medium = 22f, seat = 22f,  lat = 22f },
            new AirSpeedSet { name = "반 실제",   light = 37f, medium = 35f, seat = 50f,  lat = 100f },
            new AirSpeedSet { name = "실제",      light = 73f, medium = 70f, seat = 100f, lat = 200f },
        };

        private static void ApplyAirSpeeds(SimConfig config, AirSpeedSet set)
        {
            var so = new SerializedObject(config);
            so.FindProperty("lightHeliSpeedCellsPerSecond").floatValue = set.light;
            so.FindProperty("mediumHeliSpeedCellsPerSecond").floatValue = set.medium;
            so.FindProperty("seatSpeedCellsPerSecond").floatValue = set.seat;
            so.FindProperty("latSpeedCellsPerSecond").floatValue = set.lat;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        [MenuItem("Tools/ProjectBushfire/Measure Aircraft Speed (m5)")]
        public static void RunAircraftSpeedBenchM5() => RunAircraftSpeedBench(5);

        [MenuItem("Tools/ProjectBushfire/Measure Aircraft Speed (m9)")]
        public static void RunAircraftSpeedBenchM9() => RunAircraftSpeedBench(9);

        /// <remarks>
        /// 편성 — 미션 N 표준 편성의 지상 부분 + 헬기(경 1 · 중 1 · 표준 경 3/중 2). 이탈 빠름 · 출동 ③ · 비화 끔 · 새 점수식.
        /// 선 기종은 안 넣는다 — 선 정책의 값이 기종의 값을 가리는 것을 <c>Measure Aircraft Effect</c>에서 봤다(별건).
        /// </remarks>
        /// <summary>
        /// <b>항공기 속도를 올리면 항공 효과 A/B가 어떻게 바뀌나</b>(2026-09-21 · 웹 클로드 물음). 속도 후보 세 벌 × 헬기 조건 셋을
        /// 같은 12시드로 돌려 「항공 없음」과 짝 비교한다. 미션 5에서 「지상이 닿기 전에 잡는다」가 뒤집히는지, 미션 9에서
        /// 헬기의 값(+2,180 · +7,488)이 얼마나 커지는지가 물음이다. 급수·재적재 시간은 그대로 둔다 — 속도만 움직인 효과를 보려고.
        /// 값은 안 정한다.
        /// </summary>
        private static void RunAircraftSpeedBench(int mission)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[항공 속도] ShopCatalog.asset이 없다."); return; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);
            if (head == null) return;
            var report = new StringBuilder();
            report.AppendLine($"[항공 속도] 미션 {mission} · {ScaleLabel(mission)} · 시드 {LargeFireSeeds.Length}개 · 속도 후보 {AirSpeedCandidates.Length}벌 × 헬기 조건 셋 · " +
                              $"이탈 {EvacFastLabel} · 벤치 출동 ③ · {SpotFireLabel(head)} · 수익 ×{head.IgnitionRevenueMultiplier:G} · 상한 {head.LostPenaltyCapFraction:G} · 새 점수식(NetTotal)");
            report.AppendLine("  급수 · 재적재 시간은 그대로(속도만). 짝 차이 = 같은 시드의 (조건 − 항공 없음). 「출격」 = 12판 평균 투하 수.");
            report.AppendLine("  셀/초 ↔ km/h × ⅓ (시간 배율 24 · 셀 20m) · 화면 px/s(1배속) = 셀/초 × 22.5(일반 줌 48셀) 또는 × 180(최대 확대 6셀).");

            Game.PlayerProfile standard = SeasonFleet.ProfileFor(catalog, mission);
            report.AppendLine($"  지상 편성 {FleetLabel(GroundOnlyProfile(catalog, standard), head)}");
            report.AppendLine();

            // 항공 없음 — 속도와 무관하므로 한 번만
            var baseline = new float[LargeFireSeeds.Length];
            {
                var configs = new SimConfig[LargeFireSeeds.Length];
                var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];
                for (int i = 0; i < LargeFireSeeds.Length; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                    if (configs[i] == null) return;
                    profiles[i] = GroundOnlyProfile(catalog, standard);
                }
                ScoreParts[] runs = RunMissionsParallel(configs, LargeFireSeeds, mission, 0, BenchParallelDegree, profiles, evacMargin: EvacFastMargin);
                float mean = 0f, sup = 0f, lost = 0f; int contained = 0;
                for (int i = 0; i < runs.Length; i++) { baseline[i] = runs[i].Final; mean += runs[i].Final; sup += runs[i].suppressedCells; lost += runs[i].lostCells; if (runs[i].firesControlled == runs[i].firesTotal) contained++; }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  항공 없음 — 점수 평균 {0:N0} · 진화 {1:F0} · 소실 {2:F0} · 통제 {3}/{4}", mean / runs.Length, sup / runs.Length, lost / runs.Length, contained, runs.Length));
            }

            var conditions = new (string name, System.Func<Game.PlayerProfile> make)[]
            {
                ("+경헬 1",   () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.LightHeli, out _); return p; }),
                ("+중형 1",   () => { var p = GroundOnlyProfile(catalog, standard); p.TryBuy(Game.UpgradeKind.MediumHeli, out _); return p; }),
                ("표준 항공", () => SeasonFleet.ProfileFor(catalog, mission)),
            };

            report.AppendLine();
            report.AppendLine("  속도(경/중/S/L 셀/초)   조건        점수 평균   짝 차이 평균 ± SE   +/−/0   진화   소실  통제  통제분   출격   출격·임차   경헬 px/s(48셀/6셀)");
            var perSeed = new List<(string label, float[] scores)>();
            foreach (AirSpeedSet set in AirSpeedCandidates)
            {
                foreach (var (name, make) in conditions)
                {
                    var configs = new SimConfig[LargeFireSeeds.Length];
                    var profiles = new Game.PlayerProfile[LargeFireSeeds.Length];
                    for (int i = 0; i < LargeFireSeeds.Length; i++)
                    {
                        configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                        if (configs[i] == null) return;
                        ApplyAirSpeeds(configs[i], set);
                        profiles[i] = make();
                    }
                    ScoreParts[] runs = RunMissionsParallel(configs, LargeFireSeeds, mission, 0, BenchParallelDegree, profiles, evacMargin: EvacFastMargin);

                    int n = runs.Length;
                    float mean = 0f, sup = 0f, lost = 0f, hire = 0f, ctrlMin = 0f, sorties = 0f;
                    int contained = 0, plus = 0, minus = 0, zero = 0;
                    var diffs = new float[n]; var scores = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        scores[i] = runs[i].Final; mean += scores[i]; sup += runs[i].suppressedCells; lost += runs[i].lostCells;
                        hire += runs[i].sortie + runs[i].dozerHire; sorties += runs[i].coverage.airSorties;
                        if (runs[i].firesControlled == runs[i].firesTotal) { contained++; ctrlMin += runs[i].controlGameMinutes; }
                        diffs[i] = scores[i] - baseline[i];
                        if (diffs[i] > 0.5f) plus++; else if (diffs[i] < -0.5f) minus++; else zero++;
                    }
                    float dMean = 0f; foreach (float d in diffs) dMean += d; dMean /= n;
                    float dVar = 0f; foreach (float d in diffs) dVar += (d - dMean) * (d - dMean);
                    float dSe = Mathf.Sqrt(dVar / (n - 1)) / Mathf.Sqrt(n);
                    perSeed.Add(($"{set.name} · {name}", scores));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-9} {1,3:F0}/{2,3:F0}/{3,3:F0}/{4,3:F0}   {5,-10} {6,9:N0}  {7,9:N0} ± {8,-7:N0}  {9,2}/{10,2}/{11,2}  {12,5:F0}  {13,5:F0}  {14,2}/{15,2}  {16,5:F0}  {17,5:F1}  {18,8:N0}   {19,5:N0} / {20,6:N0}",
                        set.name, set.light, set.medium, set.seat, set.lat, name, mean / n, dMean, dSe, plus, minus, zero,
                        sup / n, lost / n, contained, n, contained > 0 ? ctrlMin / contained : 0f, sorties / n, hire / n,
                        set.light * 1080f / 48f, set.light * 1080f / 6f));
                }
            }

            report.AppendLine();
            report.Append("  시드별      항공없음    ");
            foreach (var (label, _) in perSeed) report.Append($"{label,-22}");
            report.AppendLine();
            for (int i = 0; i < LargeFireSeeds.Length; i++)
            {
                report.Append(string.Format(CultureInfo.InvariantCulture, "  {0,5}  {1,10:N0}    ", LargeFireSeeds[i], baseline[i]));
                foreach (var (_, scores) in perSeed) report.Append(string.Format(CultureInfo.InvariantCulture, "{0,-22:N0}", scores[i]));
                report.AppendLine();
            }
            report.AppendLine($"  {sw.Elapsed.TotalSeconds:F0}초");
            Debug.Log(report.ToString());
        }

        /// <remarks>
        /// 편성 — 방치(유닛 명령 없음)와 미션 N 표준 편성(즉시 · 이탈 빠름 · 출동 ③). 비화 끔 · 새 점수식.
        /// </remarks>
        /// <summary>
        /// <b>수익 시간 계수의 자(尺)를 판 제한 480 대신 「그 불이 방치됐을 때 얼마나 커지나」로 바꾸면 미션 1~6에서 계수가 얼마가
        /// 되나</b>(2026-09-21 · 웹 클로드 물음 3). 값을 정하는 것이 아니라 <b>계수의 분포</b>를 낸다.
        ///
        /// 지금 계수 = 480 ÷ (480 + t)인데 잡힌 판의 t가 1~14분이라 늘 1이다 — 미션 1~6 사람 편성에서 수익항이 92%이고 시간 항이
        /// 아무것도 안 깎는 원인(돈 분해). 같은 12시드 × 미션 1~6을 둘로 돌린다 —
        ///   (방치) 명령 없음 480분: 착화 면적 A(t)(연소 + 소진 + 잔불 + 진화)를 게임분마다 기록해 그 불 자체의 시간 자를 뽑는다
        ///   (표준) 표준 편성 즉시: 통제 시각 t · 소실 L
        /// 자 후보(새 상수 없음 — 전부 그 판의 방치 곡선에서 나온다):
        ///   T50   방치 면적이 480분 값의 절반에 닿는 시각        계수 = T50 ÷ (T50 + t)
        ///   T10   방치 면적이 480분 값의 10%에 닿는 시각        계수 = T10 ÷ (T10 + t)      (「불이 커지기 시작하는」 자)
        ///   Tpk   480분 면적 ÷ 최대 성장률(셀/분)              계수 = Tpk ÷ (Tpk + t)      (성장률 기준 특성 시간)
        ///   S     면적비 — 방치 소실 ÷ (방치 소실 + 실제 소실)  시간이 아니라 크기로 깎는 모양. 새 상수 없음
        /// 「10%」·「50%」는 자의 정의에 든 숫자다 — 상수를 하나 두는 것과 같으니 그것도 적는다.
        /// </summary>
        [MenuItem("Tools/ProjectBushfire/Probe Revenue Time Scale")]
        public static void RunRevenueTimeScaleProbe()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            if (catalog == null) { Debug.LogError("[시간 계수 자] ShopCatalog.asset이 없다."); return; }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            SimConfig head = BuildMissionConfig(LargeFireSeeds[0], 1f, 6f, 0.55f, true, spotFire: false);
            if (head == null) return;
            float limit = head.MissionLimitGameHours * 60f;
            var report = new StringBuilder();
            report.AppendLine($"[시간 계수 자] 미션 1~6 · 시드 {LargeFireSeeds.Length}개 · 방치 480분 곡선 + 표준 편성 즉시(이탈 {EvacFastLabel} · 출동 ③) · " +
                              $"{SpotFireLabel(head)} · 수익 ×{head.IgnitionRevenueMultiplier:G} · 상한 {head.LostPenaltyCapFraction:G} · 판 제한 {limit:F0}분");
            report.AppendLine("  지금 계수 = 판 제한 ÷ (판 제한 + t). 후보 T50 · T10 · Tpk는 방치 곡선의 시간 자, S는 면적비 방치 ÷ (방치 + 실제).");
            report.AppendLine();

            int n = LargeFireSeeds.Length;
            for (int mission = 1; mission <= 6; mission++)
            {
                // ── 방치 — 면적 곡선 ──
                var curves = new List<float>[n];
                var configs = new SimConfig[n];
                for (int i = 0; i < n; i++)
                {
                    configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                    if (configs[i] == null) return;
                    curves[i] = new List<float>();
                }
                var idleRuns = new ScoreParts[n];
                {
                    int degree = Mathf.Clamp(BenchParallelDegree, 1, System.Environment.ProcessorCount);
                    var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = degree };
                    LogSettingsOnce(SettingsOf(configs[0], mission));
                    System.Exception failure = null;
                    int m = mission;
                    System.Threading.Tasks.Parallel.For(0, n, options, k =>
                    {
                        try
                        {
                            List<float> curve = curves[k];
                            float nextMinute = 0f;
                            idleRuns[k] = RunMissionWith(configs[k], LargeFireSeeds[k], m, 0, null, idle: true,
                                tickProbe: (g, u, minutes) =>
                                {
                                    while (minutes >= nextMinute) { curve.Add(g.BurningCount + g.BurntCount + g.SmoulderingCount + g.SuppressedCount); nextMinute += 1f; }
                                });
                        }
                        catch (System.Exception e) { System.Threading.Interlocked.CompareExchange(ref failure, e, null); }
                    });
                    if (failure != null) { Debug.LogError("[시간 계수 자] 방치 판 예외: " + failure.Message); throw failure; }
                }

                // ── 표준 편성 즉시 ──
                var profiles = new Game.PlayerProfile[n];
                var configs2 = new SimConfig[n];
                for (int i = 0; i < n; i++)
                {
                    configs2[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 6f, 0.55f, true, spotFire: false);
                    if (configs2[i] == null) return;
                    profiles[i] = SeasonFleet.ProfileFor(catalog, mission);
                }
                ScoreParts[] runs = RunMissionsParallel(configs2, LargeFireSeeds, mission, 0, BenchParallelDegree, profiles, evacMargin: EvacFastMargin);

                report.AppendLine($"── 미션 {mission} · {ScaleLabel(mission)} ──");
                report.AppendLine("  시드   방치A480    T5   T10   T20   T30   T50   Tpk   | 통제t   실제소실 | 계수 지금    T5   T10   T20   T30   T50   Tpk    S");
                float[] fracs = { 0.05f, 0.10f, 0.20f, 0.30f, 0.50f };
                var byFrac = new List<float>[fracs.Length];
                var byFracIn = new List<float>[fracs.Length];    // 잡힌 판만
                var byFracOut = new List<float>[fracs.Length];   // 못 잡은 판만
                for (int f = 0; f < fracs.Length; f++) { byFrac[f] = new List<float>(); byFracIn[f] = new List<float>(); byFracOut[f] = new List<float>(); }
                var f480 = new List<float>(); var fpk = new List<float>(); var fS = new List<float>();
                var f480In = new List<float>(); var f480Out = new List<float>();
                float kFast = -1f, kSlow = -1f, tFast = float.MaxValue, tSlow = -1f;   // 잡힌 판 중 가장 빠른 · 가장 느린 판의 T10 계수
                var fastSlow = new float[fracs.Length, 2];
                for (int i = 0; i < n; i++)
                {
                    List<float> c = curves[i];
                    float a480 = c.Count > 0 ? c[c.Count - 1] : 0f;
                    var T = new float[fracs.Length];
                    for (int f = 0; f < fracs.Length; f++) T[f] = TimeToReach(c, fracs[f] * a480);
                    float peak = 0f;
                    for (int j = 1; j < c.Count; j++) peak = Mathf.Max(peak, c[j] - c[j - 1]);
                    float Tpk = peak > 0f ? a480 / peak : limit;
                    bool contained = runs[i].firesControlled == runs[i].firesTotal;
                    float t = contained ? runs[i].controlGameMinutes : limit;
                    float idleLost = idleRuns[i].lostCells, realLost = runs[i].lostCells;
                    float k480 = limit / (limit + t), kpk = Tpk / (Tpk + t);
                    float kS = idleLost + realLost > 0f ? idleLost / (idleLost + realLost) : 1f;
                    var k = new float[fracs.Length];
                    for (int f = 0; f < fracs.Length; f++)
                    {
                        k[f] = T[f] / (T[f] + t);
                        byFrac[f].Add(k[f]);
                        (contained ? byFracIn[f] : byFracOut[f]).Add(k[f]);
                    }
                    f480.Add(k480); fpk.Add(kpk); fS.Add(kS);
                    (contained ? f480In : f480Out).Add(k480);
                    if (contained && t < tFast) { tFast = t; for (int f = 0; f < fracs.Length; f++) fastSlow[f, 0] = k[f]; }
                    if (contained && t > tSlow) { tSlow = t; for (int f = 0; f < fracs.Length; f++) fastSlow[f, 1] = k[f]; }
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,5}  {1,8:F0}  {2,5:F0} {3,5:F0} {4,5:F0} {5,5:F0} {6,5:F0} {7,5:F0}   | {8,5} {9,8:F0} |   {10,5:F2} {11,5:F2} {12,5:F2} {13,5:F2} {14,5:F2} {15,5:F2} {16,5:F2} {17,5:F2}",
                        LargeFireSeeds[i], a480, T[0], T[1], T[2], T[3], T[4], Tpk, contained ? t.ToString("F1", CultureInfo.InvariantCulture) : "—", realLost,
                        k480, k[0], k[1], k[2], k[3], k[4], kpk, kS));
                }
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  전체(최소/중앙/최대) — 지금 {0} · T5 {1} · T10 {2} · T20 {3} · T30 {4} · T50 {5} · Tpk {6} · S {7}",
                    Dist(f480), Dist(byFrac[0]), Dist(byFrac[1]), Dist(byFrac[2]), Dist(byFrac[3]), Dist(byFrac[4]), Dist(fpk), Dist(fS)));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  잡힌 판 {0}개 — 지금 {1} · T5 {2} · T10 {3} · T20 {4} · T30 {5} · T50 {6}",
                    f480In.Count, DistOrDash(f480In), DistOrDash(byFracIn[0]), DistOrDash(byFracIn[1]), DistOrDash(byFracIn[2]), DistOrDash(byFracIn[3]), DistOrDash(byFracIn[4])));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  못 잡은 판 {0}개 — 지금 {1} · T5 {2} · T10 {3} · T20 {4} · T30 {5} · T50 {6}",
                    f480Out.Count, DistOrDash(f480Out), DistOrDash(byFracOut[0]), DistOrDash(byFracOut[1]), DistOrDash(byFracOut[2]), DistOrDash(byFracOut[3]), DistOrDash(byFracOut[4])));
                if (tSlow >= 0f)
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  잡힌 판 가장 빠름(t {0:F1}) 대 가장 느림(t {1:F1}) — T5 {2:F2}/{3:F2} · T10 {4:F2}/{5:F2} · T20 {6:F2}/{7:F2} · T30 {8:F2}/{9:F2} · T50 {10:F2}/{11:F2}",
                        tFast, tSlow, fastSlow[0, 0], fastSlow[0, 1], fastSlow[1, 0], fastSlow[1, 1], fastSlow[2, 0], fastSlow[2, 1], fastSlow[3, 0], fastSlow[3, 1], fastSlow[4, 0], fastSlow[4, 1]));
                report.AppendLine();
            }
            report.AppendLine("  읽기 — 계수가 1에 붙어 있으면 그 자는 미션 1~6에서 아무것도 안 깎는다(지금). 후보의 정의에 든 숫자(10% · 50%)는 상수 하나와 같다.");
            report.AppendLine("  S(면적비)는 시간이 아니라 크기로 깎는 모양이라 「빨리 잡았나」와 「덜 태웠나」를 같이 센다 — 상수가 없다.");
            report.AppendLine($"  {sw.Elapsed.TotalSeconds:F0}초");
            Debug.Log(report.ToString());
        }

        private static float TimeToReach(List<float> curve, float target)
        {
            for (int j = 0; j < curve.Count; j++) if (curve[j] >= target) return j;
            return curve.Count;
        }

        private static string Dist(List<float> v)
        {
            var c = new List<float>(v); c.Sort();
            return string.Format(CultureInfo.InvariantCulture, "{0:F2}/{1:F2}/{2:F2}", c[0], c[c.Count / 2], c[c.Count - 1]);
        }

        private static string DistOrDash(List<float> v) => v.Count == 0 ? "—" : Dist(v);

        /// <summary>
        /// 순항 고도에서 기체가 지형에 파묻히는 자리가 있는가.
        ///
        /// 고도는 <b>바로 아래</b> 지표에서 재므로, 옆으로 뻗은 날개 밑이 솟아
        /// 있으면 거기서 걸린다. 그래서 기체가 덮는 넓이 안에서 가장 높은 지형을
        /// 찾아 대 본다. 지도 전체를 훑는다 — 한 자리에서 재고 대표로 쓰면
        /// 자리에 따라 답이 갈린다.
        /// </summary>
        private static void AppendTerrainClearance(StringBuilder report, SimConfig config,
                                                   FireGrid grid,
                                                   Render.FireGridRenderer renderer,
                                                   Render.UnitModels unitModels,
                                                   Units.UnitManager units, Camera camera,
                                                   Transform terrain)
        {
            report.AppendLine();
            report.AppendLine("── 8. 순항 고도에서 지형에 걸리는가 ──");
            report.AppendLine($"  지형 표시 과장 {config.TerrainExaggeration:F2}배 반영. " +
                              "여유 = (기체 최저점) - (덮는 넓이 안 최고 지표)");
            report.AppendLine();
            report.AppendLine("  기종            덮는반경(m)  여유 최소   중앙값     최대   걸리는자리  최대융기(과장전m)");

            var centre = new Vector2(100f, 100f);
            foreach (Units.Aircraft craft in units.Aircraft) craft.Position = centre;

            unitModels.DrawAircraft(units.Aircraft, camera, terrain, config, 1f / 60f,
                                    renderer.SurfaceHeightAtGrid);

            // 기종별로 한 번만 본다. 같은 기종은 메시가 같으므로 결과도 같다.
            var seen = new HashSet<Units.AircraftKind>();
            var clearances = new List<float>();

            foreach (Render.UnitModels.DrawRecord record in unitModels.LastAirDraws)
            {
                if (record.part != "동체") continue;
                if (record.unit is not Units.Aircraft craft) continue;
                if (!seen.Add(craft.Kind)) continue;

                Bounds bounds = record.mesh.bounds;
                float scale = record.matrix.lossyScale.x;

                // 덮는 반경(m) — 위에서 본 외접원. 셀로 환산해 그 안을 훑는다.
                float half = Mathf.Max(
                    Mathf.Max(Mathf.Abs(bounds.min.x), Mathf.Abs(bounds.max.x)),
                    Mathf.Max(Mathf.Abs(bounds.min.z), Mathf.Abs(bounds.max.z))) * scale;

                float radiusCells = half / config.CellSizeMeters;
                int span = Mathf.CeilToInt(radiusCells);

                // 덮는 넓이를 <b>미터</b> 간격으로 훑는다. 셀 간격으로 훑으면
                // 반경이 한 셀보다 작은 기종(경헬기 13.7m = 0.7셀)에서 가운데
                // 한 점만 잡혀 융기가 늘 0으로 나온다 — 계기가 대상을 못 보는 것이다.
                const float StepMetres = 4f;
                int steps = Mathf.Max(1, Mathf.CeilToInt(half / StepMetres));

                // 기체 최저점은 지표 + 순항 고도다(띄움이 메시 바닥을 정확히 상쇄한다).
                const float BottomAboveSurface = 45f;

                clearances.Clear();
                int blocked = 0;
                float worstRise = 0f;

                for (int y = span; y < grid.Height - span; y += 2)
                for (int x = span; x < grid.Width - span; x += 2)
                {
                    float here = renderer.SurfaceHeightAtGrid(x + 0.5f, y + 0.5f);
                    float highest = here;

                    for (int sy = -steps; sy <= steps; sy++)
                    for (int sx = -steps; sx <= steps; sx++)
                    {
                        float offsetX = sx * StepMetres, offsetZ = sy * StepMetres;
                        if (offsetX * offsetX + offsetZ * offsetZ > half * half) continue;

                        highest = Mathf.Max(highest, renderer.SurfaceHeightAtGrid(
                            x + 0.5f + offsetX / config.CellSizeMeters,
                            y + 0.5f + offsetZ / config.CellSizeMeters));
                    }

                    float clearance = here + BottomAboveSurface - highest;
                    clearances.Add(clearance);
                    if (clearance < 0f) blocked++;

                    // 과장을 되돌린 실제 융기. 표시 과장을 바꿔도 이 값에 과장을
                    // 곱하면 여유를 다시 낼 수 있다 — 과장은 애셋에서 바뀐다.
                    worstRise = Mathf.Max(worstRise,
                                          (highest - here) / config.TerrainExaggeration);
                }

                clearances.Sort();

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} {1,10:F1} {2,10:F1} {3,9:F1} {4,8:F1}   {5}/{6}  {7,12:F1}",
                    craft.Name, half, clearances[0], clearances[clearances.Count / 2],
                    clearances[clearances.Count - 1], blocked, clearances.Count, worstRise));
            }

            report.AppendLine("  여유가 음수인 자리가 하나라도 있으면 그 자리에서 날개가 지형에 박힌다.");
            report.AppendLine($"  지금 과장 {config.TerrainExaggeration:F2}배 기준이다. 과장을 e로 바꾸면 " +
                              "여유 = 45 - (최대융기 x e)로 다시 낼 수 있다.");
        }

        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Unit Facing")]
        public static void RunFacingProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            var holder = new GameObject("FacingProbeCamera");
            var camera = holder.AddComponent<Camera>();
            var terrainHolder = new GameObject("FacingProbeTerrain");
            terrainHolder.AddComponent<MeshFilter>();
            terrainHolder.AddComponent<MeshRenderer>();
            var renderer = terrainHolder.AddComponent<Render.FireGridRenderer>();

            var report = new StringBuilder();
            report.AppendLine("[기수·차선] 그리기가 만든 행렬을 그대로 되읽는다");
            report.AppendLine();
            report.AppendLine("  좌표 규약");
            report.AppendLine("    격자 (gx,gy) → 월드 (gx·셀, y, gy·셀)");
            report.AppendLine("    격자 +x = 월드 +X · 격자 +y = 월드 +Z");
            report.AppendLine("    메시 기수 = 로컬 +Z · Quaternion.Euler(0,θ,0)이 +Z를 (sinθ,cosθ)로 보낸다");
            report.AppendLine("    ⇒ 격자 (dx,dy)를 향하려면 θ = Atan2(dx, dy)");
            report.AppendLine("    ⇒ (dx,dy)의 왼쪽은 (-dy, dx)  (위에서 볼 때 반시계)");
            report.AppendLine();

            try
            {
                var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                    "Assets/_Project/Data/FirePalette.asset");

                renderer.EditorWire(palette);
                renderer.Bind(grid, config);
                renderer.BindUnits(units);

                var unitModels = new Render.UnitModels();
                unitModels.Bind(palette, UnitModelImport.LoadTruckMesh());

                var lines = new Render.OverlayLines();
                lines.Bind(palette, config, grid, terrainHolder.transform,
                           renderer.SurfaceHeightAtGrid);
                lines.ScreenHeightOverride = 1080f;

                // 규약 자체를 먼저 검산한다. 코드를 안 거치고 순수 수학으로.
                report.AppendLine("  규약 검산 (Atan2 → Euler → 월드 방향)");
                foreach (Vector2 want in new[] { Vector2.right, Vector2.up,
                                                 -Vector2.right, -Vector2.up })
                {
                    float theta = Mathf.Atan2(want.x, want.y) * Mathf.Rad2Deg;
                    Vector3 got = Quaternion.Euler(0f, theta, 0f) * Vector3.forward;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    격자({0,4:F0},{1,4:F0}) → θ {2,6:F1}° → 격자({3,5:F2},{4,5:F2}) {5}",
                        want.x, want.y, theta, got.x, got.z,
                        (new Vector2(got.x, got.z) - want).magnitude < 0.001f ? "일치" : "어긋남"));
                }

                // 도로를 따라 달리게 한다.
                int roadRow = -1, best = 0;
                for (int y = 0; y < grid.Height; y++)
                {
                    int count = 0;
                    for (int x = 0; x < grid.Width; x++) if (grid.IsRoad(x, y)) count++;
                    if (count > best) { best = count; roadRow = y; }
                }

                var truck = units.Trucks[0];
                truck.TeleportForTest(new Vector2(30.5f, roadRow + 0.5f));
                truck.SetAnchorForTest(truck.Position);
                units.SelectOnly(truck);
                units.CommandAt(grid, new Vector2Int(grid.Width - 30, roadRow), useRoads: true);

                camera.transform.position = new Vector3(0f, 2000f, 0f);

                report.AppendLine();
                report.AppendLine($"  도로 y={roadRow} · 동쪽(격자 +x)으로 주행 · 경로 {truck.Path.Count}칸");
                report.AppendLine();
                report.AppendLine("   틱  시뮬위치         그린위치        기수(격자)     진행-기수  차선   쪽");

                const float Tick = 0.1f;
                const float Frame = 1f / 60f;
                int framesPerTick = Mathf.RoundToInt(Tick / Frame);

                float worstAngleAfterSettle = 0f;
                float laneAfterSettle = 0f;
                int settled = 0;

                var track = new List<Vector2>();

                for (int tick = 0; tick < 40; tick++)
                {
                    units.Tick(Tick, grid);
                    track.Add(truck.Position);

                    // 실제 게임과 같은 비율로 프레임을 돌린다.
                    for (int f = 0; f < framesPerTick; f++)
                    {
                        unitModels.DrawGroundUnits(units.Units, camera, terrainHolder.transform,
                                                   config, grid, Frame,
                                                   renderer.SurfaceHeightAtGrid, units.IsSelected);
                    }

                    if (!unitModels.TryLastDraw(truck, out Vector2 drawn, out Vector2 nose,
                                                out Vector2 travel))
                        continue;

                    // 진행 방향에서 기수가 몇 도 어긋났나. 양수면 오른쪽으로 돌아간 것.
                    float angle = Vector2.SignedAngle(nose, travel);

                    // 차선. 진행 방향 왼쪽이 양수다.
                    Vector2 offset = drawn - truck.Position;
                    var left = new Vector2(-travel.y, travel.x);
                    float lateral = Vector2.Dot(offset, left);

                    if (tick >= 20)
                    {
                        settled++;
                        worstAngleAfterSettle = Mathf.Max(worstAngleAfterSettle, Mathf.Abs(angle));
                        laneAfterSettle += lateral;
                    }

                    if (tick < 12 || tick % 8 == 0)
                    {
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  {0,3} ({1,6:F2},{2,6:F2}) ({3,6:F2},{4,6:F2}) ({5,5:F2},{6,5:F2}) " +
                            "{7,8:F1}° {8,6:F2}m {9}",
                            tick, truck.Position.x, truck.Position.y, drawn.x, drawn.y,
                            nose.x, nose.y, angle,
                            Mathf.Abs(lateral) * config.CellSizeMeters,
                            Mathf.Abs(lateral) < 0.001f ? "없음" : lateral > 0f ? "왼쪽" : "오른쪽"));
                    }
                }

                report.AppendLine();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  자리 잡은 뒤(20틱~): 기수 최대 오차 {0:F1}° · 평균 차선 {1:F2}m {2}",
                    worstAngleAfterSettle,
                    Mathf.Abs(laneAfterSettle / Mathf.Max(1, settled)) * config.CellSizeMeters,
                    laneAfterSettle > 0f ? "(왼쪽)" : laneAfterSettle < 0f ? "(오른쪽)" : ""));

                // ── 대조군 ──────────────────────────────────────────
                // 예전 규칙을 같은 주행에 그대로 걸어 본다. 고친 쪽만 재면
                // "원래도 이랬는지"를 알 수 없다.
                //
                //   예전: 자리가 바뀐 프레임에만 회전 → 틱당 1번 × 3도 = 초당 30도
                //   지금: 매 프레임 회전 → 틱당 6번 × 3도 = 초당 180도
                report.AppendLine();
                report.AppendLine("  대조군 — 예전 규칙(자리가 바뀐 프레임에만 회전)을 같은 주행에");
                report.AppendLine("   틱   예전 기수    진행-기수    예전 차선     지금 기수  진행-기수");

                float oldHeading = 0f, newHeading = 0f;
                float oldLaneSum = 0f;
                int oldSettleTick = -1, newSettleTick = -1;

                for (int tick = 0; tick < track.Count; tick++)
                {
                    Vector2 travel = tick > 0 ? (track[tick] - track[tick - 1]).normalized
                                              : Vector2.right;
                    float target = Mathf.Atan2(travel.x, travel.y) * Mathf.Rad2Deg;

                    // 예전: 틱마다 한 프레임분만.
                    oldHeading = Mathf.MoveTowardsAngle(oldHeading, target, Frame * 180f);

                    // 지금: 틱 사이 여섯 프레임 전부.
                    for (int f = 0; f < framesPerTick; f++)
                        newHeading = Mathf.MoveTowardsAngle(newHeading, target, Frame * 180f);

                    Vector2 oldNose = Dir(oldHeading);
                    Vector2 newNose = Dir(newHeading);

                    float oldError = Mathf.Abs(Vector2.SignedAngle(oldNose, travel));
                    float newError = Mathf.Abs(Vector2.SignedAngle(newNose, travel));

                    if (oldSettleTick < 0 && oldError < 1f) oldSettleTick = tick;
                    if (newSettleTick < 0 && newError < 1f) newSettleTick = tick;

                    // 예전에는 차선도 이 어긋난 기수에서 냈다.
                    Vector2 oldLane = Render.RoadLanes.Offset(grid, config, track[tick], oldNose);
                    oldLaneSum += oldLane.magnitude;

                    if (tick < 10 || tick % 10 == 0)
                    {
                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  {0,3} ({1,5:F2},{2,5:F2}) {3,8:F1}° {4,8:F2}m   ({5,5:F2},{6,5:F2}) {7,8:F1}°",
                            tick, oldNose.x, oldNose.y, oldError,
                            oldLane.magnitude * config.CellSizeMeters,
                            newNose.x, newNose.y, newError));
                    }
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  기수가 진행 방향에 붙기까지 — 예전 {0}틱({1:F1}초) · 지금 {2}틱({3:F1}초)",
                    oldSettleTick, oldSettleTick * Tick, newSettleTick, newSettleTick * Tick));
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  예전 규칙의 평균 차선 {0:F2}m (지금 5.00m) — 기수가 어긋난 만큼 차선도 죽었다",
                    oldLaneSum / Mathf.Max(1, track.Count) * config.CellSizeMeters));

                // 경로선이 같은 차선에 놓이는지. 차와 선이 어긋나면 좌측통행이
                // 정보가 아니라 잡음이 된다.
                if (unitModels.TryLastDraw(truck, out Vector2 carAt, out _, out Vector2 carDir))
                {
                    Vector2 lineOffset = Render.RoadLanes.Offset(grid, config,
                                                                 truck.Position, carDir);
                    Vector2 carOffset = carAt - truck.Position;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  차와 경로선이 같은 자리인가: 차 ({0:F3},{1:F3}) · 선 ({2:F3},{3:F3}) → {4}",
                        carOffset.x, carOffset.y, lineOffset.x, lineOffset.y,
                        (carOffset - lineOffset).magnitude < 0.001f ? "일치" : "어긋남"));
                }
            }
            finally
            {
                Object.DestroyImmediate(holder);
                Object.DestroyImmediate(terrainHolder);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>각도(도)를 격자 방향 벡터로. 규약: θ는 +Z(격자 +y)에서 잰다.</summary>
        private static Vector2 Dir(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
        }

        /// <summary>
        /// 유닛 속도를 실제 값으로 환산한 표.
        ///
        /// 시뮬 1초 = FireTimeScale 게임초다. 이 값이 애셋에서 코드 기본값을
        /// 덮고 있으므로(12 → 24) 반드시 적용값으로 계산해야 한다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Unit Speeds")]
        public static void RunSpeedTableProbe()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            float cell = config.CellSizeMeters;
            float scale = config.FireTimeScale;

            float Kmh(float cellsPerSimSecond) => cellsPerSimSecond * cell / scale * 3.6f;

            var report = new StringBuilder();
            report.AppendLine("[유닛 속도] 적용값 기준");
            report.AppendLine($"  셀 {cell:F0}m · 틱 {config.TickInterval:F2}시뮬초 · " +
                              $"FireTimeScale {scale:G} (시뮬 1초 = 게임 {scale:G}초)");
            report.AppendLine();
            report.AppendLine("  유닛        셀/시뮬초  m/시뮬초  틱당 셀   게임 시속   도로 배율  도로 시속");

            void Row(string name, float speed, float roadMultiplier)
            {
                float perTick = speed * config.TickInterval;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} {1,9:F2} {2,9:F0} {3,9:F2} {4,10:F1}km {5,10:F1} {6,9:F1}km",
                    name, speed, speed * cell, perTick, Kmh(speed), roadMultiplier,
                    Kmh(speed * roadMultiplier)));
            }

            Row("소방차", config.TruckSpeedCellsPerSecond, config.RoadSpeedMultiplier);
            Row("불도저", config.DozerSpeedCellsPerSecond, config.DozerRoadSpeedMultiplier);
            Row("대원분대", config.CrewSpeedCellsPerSecond, 1f);
            Row("항공기", config.AircraftSpeedCellsPerSecond, 1f);

            report.AppendLine();
            report.AppendLine("  '틱당 셀'이 1.0 이상이면 그 유닛은 한 틱에 한 칸씩 <b>순간이동</b>한다.");
            report.AppendLine("  (옛 문장 「FollowRoute가 한 틱에 경로 한 칸까지만 나아가므로 도로 배율이 소방차에게는");
            report.AppendLine("   아무 효과가 없다」는 2026-09-15 7e695b5에서 고쳐졌다 — 걸음 이어쓰기로 도로 배율 2.5가");
            report.AppendLine("   실현된다. 실측은 Probe Unit Speeds (measured) · Probe Route Timing.)");
            report.AppendLine();

            report.AppendLine("  배율별 틱당 셀 (1.0 미만이라야 부드럽게 움직인다)");
            report.AppendLine("  배율   소방차   불도저   대원   항공기");

            foreach (float s in new[] { 1f, 0.5f, 0.3f, 0.2f })
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4:F1} {1,8:F2} {2,8:F2} {3,6:F2} {4,8:F2}",
                    s,
                    config.TruckSpeedCellsPerSecond * s * config.TickInterval,
                    config.DozerSpeedCellsPerSecond * s * config.TickInterval,
                    config.CrewSpeedCellsPerSecond * s * config.TickInterval,
                    config.AircraftSpeedCellsPerSecond * s * config.TickInterval));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 유닛 속도 배율이 판 결과를 얼마나 바꾸는가.
        ///
        /// 속도는 <b>시뮬 값</b>이다. 늦게 도착하면 그만큼 불이 더 번지므로
        /// 배율을 내리면 소실이 늘고 진화가 준다. 얼마나 나빠지는지를 알아야
        /// "보기 좋은 속도"와 "밸런스가 버티는 속도" 사이에서 고를 수 있다.
        ///
        /// 비화는 끈다 — 유닛 행동이 달라지면 난수 흐름이 통째로 갈려
        /// 속도 효과가 아니라 난수 차이를 재게 된다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed")]
        public static void RunUnitSpeedBench() => UnitSpeedBench(5, new[] { 1f, 0.5f, 0.3f, 0.2f });

        /// <summary>
        /// 출동 전략.
        ///
        /// <b>왜 둘이 필요한가</b> — 벤치의 "점수 0"은 지금 자동 로직이 못 막는다는
        /// 뜻이지 게임이 불가능하다는 뜻이 아니다. 사람이 항공기를 먼저 붙이면
        /// 결과가 다를 수 있고, 그렇다면 그 배율은 밸런스 붕괴가 아니라
        /// "전략이 필요해진 것"이다. 둘을 구별하지 않으면 잘못된 결론으로
        /// 밸런스를 흔들게 된다.
        /// </summary>
        private enum DispatchPlan
        {
            /// <summary>
            /// 현행. 10분에 소방차를 한 번 출동시키고, 항공기는 5분마다
            /// 연소 무게중심 근처의 아무 불에나 붙인다. 인계도 재배치도 없다.
            /// </summary>
            Current,

            /// <summary>
            /// 항공 선제 · 지상 인계.
            ///   1단계 소방차가 물을 대기 전까지 헬기가 <b>화두</b>를 때린다.
            ///   2단계 소방차가 붙으면 헬기는 옆구리로 빠져 겹치지 않게 한다.
            ///   소방차는 0분에 출발하고 10분마다 다시 붙는다(현행은 10분에 한 번뿐).
            /// </summary>
            AerialFirst,
        }

        // 배치모드 Unity가 10분 안에 끝나야 해서 셋으로 쪼갠 것. 기준(1.0)을
        // 매번 같이 돌리므로 세 표의 1.0 줄이 서로 같아야 한다 — 다르면
        // 벤치가 재현되지 않는다는 뜻이라 그 자체가 검사다.
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (1.0 base)")]
        public static void RunUnitSpeedBenchBase() => UnitSpeedBench(5, new[] { 1f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (0.5)")]
        public static void RunUnitSpeedBenchHalf() => UnitSpeedBench(5, new[] { 1f, 0.5f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (0.4)")]
        public static void RunUnitSpeedBenchFourth() => UnitSpeedBench(5, new[] { 0.4f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (0.3)")]
        public static void RunUnitSpeedBenchThird() => UnitSpeedBench(5, new[] { 0.3f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (0.2)")]
        public static void RunUnitSpeedBenchFifth() => UnitSpeedBench(5, new[] { 0.2f });

        /// <summary>본 벤치 전에 시간을 재 보는 1시드 프로브.</summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Unit Speed (Probe)")]
        public static void RunUnitSpeedProbe() => UnitSpeedBench(1, new[] { 1f, 0.3f });

        private static void UnitSpeedBench(int seedCount, float[] scales) =>
            UnitSpeedBench(seedCount, scales,
                           new[] { DispatchPlan.Current, DispatchPlan.AerialFirst });

        private static void UnitSpeedBench(int seedCount, float[] scales, DispatchPlan[] plans)
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[유닛 속도] 대형 화재 {seedCount}시드 · 미션 9 · " +
                              $"{probe.MissionLimitGameHours * 60f:F0}분 · 중형 헬기 2기 · 비화 끔");
            report.AppendLine("  배율 1.0이 지금까지 밸런싱한 속도다.");
            report.AppendLine("  현행     = 10분에 소방차 한 번 출동 · 항공기는 무게중심 근처 아무 불");
            report.AppendLine("  항공선제 = 헬기가 화두를 먼저 때리고 소방차 도착 후 옆구리로 · 소방차 재배치");
            report.AppendLine();
            report.AppendLine("  배율  전략      소실중앙  진화중앙  점수중앙  안잘린점수  소실증가  진화감소  첫진화  헬기출격  잃은유닛");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            float baseLost = 0f, baseSuppressed = 0f;

            foreach (float scale in scales)
            {
                foreach (DispatchPlan plan in plans)
                {
                    var lost = new List<float>();
                    var suppressed = new List<float>();
                    var totals = new List<float>();
                    var arrivals = new List<float>();
                    var sorties = new List<float>();
                    var casualties = new List<float>();
                    var raws = new List<float>();

                    for (int i = 0; i < seedCount; i++)
                    {
                        SpeedProbe r = MeasureUnitSpeed(LargeFireSeeds[i], scale, plan);
                        lost.Add(r.lost);
                        suppressed.Add(r.suppressed);
                        totals.Add(r.total);
                        arrivals.Add(r.firstArrivalGameMinutes);
                        sorties.Add(r.heliSorties);
                        casualties.Add(r.unitsLost);
                        raws.Add(r.rawTotal);
                    }

                    float medianLost = Median(lost);
                    float medianSuppressed = Median(suppressed);

                    // 기준선은 "배율 1.0 · 현행"이다. 전략까지 섞어 기준을 잡으면
                    // 속도 효과와 전략 효과가 한 숫자에 뭉쳐 읽을 수 없게 된다.
                    if (Mathf.Approximately(scale, 1f) && plan == DispatchPlan.Current)
                    {
                        baseLost = medianLost;
                        baseSuppressed = medianSuppressed;
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4:F1}  {1,-9} {2,8:F0} {3,9:F0} {4,9:F0} {10,11:F0} {5,9} {6,9} {7,7:F1} {8,9:F0} {9,9:F0}",
                        scale, plan == DispatchPlan.Current ? "현행" : "항공선제",
                        medianLost, medianSuppressed, Median(totals),
                        baseLost > 0f ? $"{(medianLost / baseLost - 1f) * 100f:+0;-0}%" : "기준",
                        baseSuppressed > 0f
                            ? $"{(medianSuppressed / baseSuppressed - 1f) * 100f:+0;-0}%" : "기준",
                        Median(arrivals), Median(sorties), Median(casualties), Median(raws)));
                }

                report.AppendLine();
            }

            watch.Stop();
            report.AppendLine();
            report.AppendLine($"  걸린 시간 {watch.Elapsed.TotalMinutes:F1}분 " +
                              $"({scales.Length * seedCount}판)");

            Debug.Log(report.ToString());
        }

        private struct SpeedProbe
        {
            public int lost, suppressed, heliSorties, unitsLost;
            public float total, rawTotal, firstArrivalGameMinutes;
        }

        private static SpeedProbe MeasureUnitSpeed(int seed, float scale, DispatchPlan plan)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            // 직렬화 안 되는 값이라 SerializedObject로는 못 넣는다.
            config.UnitSpeedScale = scale;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 9);

            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool dispatched = false;
            float nextAirOrder = 0f;
            float nextTruckOrder = 0f;
            float firstArrival = -1f;
            int flank = 0;

            // 출동한 소방차가 처음으로 살수를 시작한 시각. 속도가 결과를 바꾸는
            // 경로가 "도착이 늦어진다"임을 눈으로 확인할 수 있는 지표다.
            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (plan == DispatchPlan.Current)
                {
                    if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                    {
                        dispatched = true;
                        Dispatch(grid, units, config);
                    }
                }
                else if (mission.ElapsedGameMinutes >= nextTruckOrder)
                {
                    // 0분에 바로 보내고 이후 10분마다 다시 붙인다. 한 번만 보내면
                    // 목표가 타 없어진 뒤 소방차가 제 판단에만 맡겨진다.
                    nextTruckOrder = mission.ElapsedGameMinutes + 10f;
                    dispatched = true;
                    DispatchTrucksPersistent(grid, units, config);
                }

                // 처음으로 불을 한 칸이라도 끈 시각. "늦게 도착한다"가 결과를
                // 바꾸는 경로이므로 그것이 실제로 늦어지는지 본다.
                //
                // 처음에는 경로 소진(PathIndex >= Path.Count)으로 잡으려 했는데
                // 모든 조건에서 999가 나왔다 — Dispatch가 경로를 안 채우는
                // 길로 출동시켜 조건이 영영 참이 되지 않았다. 조건을 바꿔도
                // 값이 같으면 손잡이가 아니라 계기를 의심하라는 그 경우다.
                if (firstArrival < 0f && grid.SuppressedCount > 0)
                    firstArrival = mission.ElapsedGameMinutes;

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;

                    if (plan == DispatchPlan.Current) OrderAircraft(grid, units, config);
                    else OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                }
            }

            int heliSorties = 0;
            foreach (Units.Aircraft craft in units.Aircraft)
                if (!craft.UsesLine) heliSorties += craft.Sorties;

            // 전략이 유닛을 태워 먹으면 점수가 무너진다. 소실 셀만 보면
            // 그 원인이 안 보인다.
            int unitsLost = 0;
            foreach (Units.Unit unit in units.Units)
                if (unit.Lost) unitsLost++;

            return new SpeedProbe
            {
                lost = grid.LostCount,
                suppressed = grid.SuppressedCount,
                total = mission.Score.Total,

                // Total은 Mathf.Max(0, ...)로 잘린다. 0끼리 비교하면 "겨우 졌다"와
                // "완패했다"가 같은 숫자가 되어 전략 차이가 안 보인다.
                //
                // 이 식을 손으로 다시 쓰지 않는다. 같은 값을 두 곳에서 계산하면
                // 한쪽만 고쳐지는 날이 온다 — 실제로 ScoreParts.Final이 순직·차량
                // 감점을 빠뜨린 채 오래 서 있었다. 값을 아는 쪽에서 받아 쓴다.
                rawTotal = mission.Score.NetTotal,

                firstArrivalGameMinutes = firstArrival < 0f ? 999f : firstArrival,
                heliSorties = heliSorties,
                unitsLost = unitsLost,
            };
        }

        /// <summary>
        /// 속도 배율이 헬기 사이클의 <b>지배항</b>을 바꾸는가.
        ///
        /// 급수 시간(만재 8초)은 초당 리터로 정해져 있어 배율과 무관하게 고정이다.
        /// 이동만 느려지므로 배율을 내리면 이동 비중이 커진다. 예전에
        /// "급수 시간이 헬기 사이클의 지배항"이라고 결론내고 경 112.5 / 중형 375
        /// L/s를 확정했는데, 그 결론이 낮은 배율에서도 유효한지 본다.
        ///
        /// 유효하지 않다면 — 이동이 지배항이 됐다면 — 급수 속도를 더 올려 봐야
        /// 사이클이 거의 안 줄어든다. 그때는 급수 속도 결정을 다시 볼 근거가 된다.
        ///
        /// 상태별 시간은 <b>실제 상태 머신을 매 틱 표본</b>해서 쌓는다.
        /// 거리와 속도로 계산하면 대기·재조준 같은 실제 낭비가 빠진다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 경헬기 1기 + 중형 헬기 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Heli Cycle")]
        public static void RunHeliCycleProbe() => HeliCycleProbe(new[] { 1f, 0.5f, 0.4f, 0.3f });

        // 배치모드 Unity가 10분 안에 끝나야 해서 둘로 쪼갠 것.
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 경헬기 1기 + 중형 헬기 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Heli Cycle (fast)")]
        public static void RunHeliCycleProbeFast() => HeliCycleProbe(new[] { 1f, 0.5f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 경헬기 1기 + 중형 헬기 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Heli Cycle (slow)")]
        public static void RunHeliCycleProbeSlow() => HeliCycleProbe(new[] { 0.4f, 0.3f });

        private static void HeliCycleProbe(float[] scales)
        {
            var report = new StringBuilder();
            report.AppendLine("[헬기 사이클] 상태별 시간을 매 틱 표본해서 쌓는다");
            report.AppendLine("  미션 9 · 3시드 중앙값 · 비화 끔 · 경헬기 2 + 중형헬기 2");
            report.AppendLine();

            SimConfig shown = BuildScoringConfig();
            if (shown != null)
            {
                report.AppendLine(
                    $"  급수 속도 — 경 " +
                    $"{shown.ScoopLitresPerSecondFor(Units.AircraftKind.LightHeli):G} L/s " +
                    $"(만재 {shown.ScoopFullSecondsFor(Units.AircraftKind.LightHeli):F1}초) · " +
                    $"중형 {shown.ScoopLitresPerSecondFor(Units.AircraftKind.MediumHeli):G} L/s " +
                    $"(만재 {shown.ScoopFullSecondsFor(Units.AircraftKind.MediumHeli):F1}초)");
                report.AppendLine();
            }

            report.AppendLine("  배율  기종      급수%   이동%   투하%   대기%   사이클(시뮬초)  출격  지배항");

            foreach (float scale in scales)
            {
                foreach (Units.AircraftKind kind in new[] { Units.AircraftKind.LightHeli,
                                                            Units.AircraftKind.MediumHeli })
                {
                    var scoop = new List<float>();
                    var travel = new List<float>();
                    var drop = new List<float>();
                    var idle = new List<float>();
                    var cycle = new List<float>();
                    var sorties = new List<float>();

                    for (int i = 0; i < 3; i++)
                    {
                        CycleProbe r = MeasureHeliCycle(LargeFireSeeds[i], scale, kind);
                        float total = r.scoop + r.travel + r.drop + r.idle;
                        if (total <= 0f) continue;

                        scoop.Add(r.scoop / total * 100f);
                        travel.Add(r.travel / total * 100f);
                        drop.Add(r.drop / total * 100f);
                        idle.Add(r.idle / total * 100f);
                        sorties.Add(r.sorties);

                        // 사이클 = 출격 한 번에 걸린 시간. 대기는 뺀다 —
                        // 불이 없어 쉬는 시간은 사이클의 일부가 아니다.
                        cycle.Add(r.sorties > 0
                            ? (r.scoop + r.travel + r.drop) / r.sorties : 0f);
                    }

                    if (scoop.Count == 0)
                    {
                        report.AppendLine($"  {scale,4:F1}  {Label(kind),-9} 표본 없음");
                        continue;
                    }

                    float medianScoop = Median(scoop);
                    float medianTravel = Median(travel);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4:F1}  {1,-9} {2,6:F1} {3,7:F1} {4,7:F1} {5,7:F1} {6,14:F1} {7,5:F0}  {8}",
                        scale, Label(kind), medianScoop, medianTravel,
                        Median(drop), Median(idle), Median(cycle), Median(sorties),
                        medianTravel > medianScoop ? "이동" : "급수"));
                }

                report.AppendLine();
            }

            report.AppendLine("  급수%는 배율과 무관하게 거의 같아야 한다(고정 시간이므로 분모만 커진다).");
            report.AppendLine("  이동%가 급수%를 넘어서는 배율이 곧 지배항이 바뀌는 지점이다.");

            Debug.Log(report.ToString());
        }

        private static string Label(Units.AircraftKind kind) =>
            kind == Units.AircraftKind.LightHeli ? "경헬기" : "중형헬기";

        private struct CycleProbe
        {
            public float scoop, travel, drop, idle;
            public int sorties;
        }

        private static CycleProbe MeasureHeliCycle(int seed, float scale, Units.AircraftKind kind)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            config.UnitSpeedScale = scale;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 9);

            units.SpawnAircraftForTest(kind, 2, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            var probe = new CycleProbe();
            float nextAirOrder = 0f;
            int flank = 0;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                foreach (Units.Aircraft craft in units.Aircraft)
                {
                    if (craft.Lost || craft.Kind != kind) continue;

                    switch (craft.Activity)
                    {
                        case Units.AircraftActivity.Scooping:
                        case Units.AircraftActivity.Loading:
                            probe.scoop += step;
                            break;
                        case Units.AircraftActivity.Outbound:
                        case Units.AircraftActivity.Returning:
                            probe.travel += step;
                            break;
                        case Units.AircraftActivity.Dropping:
                            probe.drop += step;
                            break;
                        default:
                            probe.idle += step;
                            break;
                    }
                }

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                }
            }

            foreach (Units.Aircraft craft in units.Aircraft)
                if (craft.Kind == kind) probe.sorties += craft.Sorties;

            return probe;
        }

        // ══ [A] 방치 실험 ═══════════════════════════════════════════
        //
        // 점수 구조의 전제를 검사한다 — "초원에서 난 불을 방치하면 계속 번져
        // 나중엔 손도 못 대는 대형화재가 된다."
        //
        // 이 전제가 참이어야 유저가 모든 불을 초기에 끄게 되고, 판단이
        // "어느 불을 먼저 끄고 어느 불을 나중에 둘지"의 순서 문제가 된다.
        // 거짓이면 초원 불을 무시하는 것이 여전히 최적이라 수익 구조가 안 먹는다.

        private static readonly string[] NeglectFuels =
        {
            "Fuel_Grassland", "Fuel_Farmland", "Fuel_Shrub", "Fuel_EucalyptForest",
        };

        private static FuelType LoadFuel(string name) =>
            AssetDatabase.LoadAssetAtPath<FuelType>($"{FuelDir}/{name}.asset");

        /// <summary>
        /// 순수 실험 — 단일 연료 평지, 바람 0, 비화 없음.
        ///
        /// 연료 <b>자체</b>가 스스로 꺼지는 성질인지 본다. 실제 지도에서는
        /// 이웃 연료가 섞여 들어와 연료의 성질과 지형의 성질이 뒤엉킨다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fuel Neglect (pure)")]
        public static void RunFuelNeglectPure()
        {
            var report = new StringBuilder();
            report.AppendLine("[방치·순수] 단일 연료 평지 · 바람 0 · 비화 없음 · 아무도 손대지 않음");
            report.AppendLine("  연료 자체가 스스로 꺼지는가만 본다.");
            report.AppendLine();
            report.AppendLine("  연료          연료량  임계  연소초  최대연소셀  480분소실  꺼진시각(게임분)");

            foreach (string name in NeglectFuels)
            {
                FuelType fuel = LoadFuel(name);
                if (fuel == null) { report.AppendLine($"  {name} 없음"); continue; }

                SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("measurementFuel").objectReferenceValue = fuel;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewMeasurementGrid(config);
                grid.TryIgnite(grid.Width / 2, grid.Height / 2);

                NeglectResult r = RunNeglect(grid, config, null, -1f);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-12} {1,6:F0} {2,5:F0} {3,7:F0} {4,11} {5,10} {6,14}",
                    fuel.DisplayName, fuel.FuelAmount, fuel.IgnitionEnergy, fuel.BurnSeconds,
                    r.peakBurning, r.lost,
                    r.extinguishedGameMinutes < 0f ? "안 꺼짐"
                        : $"{r.extinguishedGameMinutes:F0}"));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 실제 지도 실험 — 그 연료 셀에 불을 놓고 아무도 손대지 않는다.
        ///
        /// <b>이쪽이 결정적이다.</b> 수익은 발화 연료로 정해지지만 불은 이웃으로
        /// 번져 나가므로, 실제 게임의 질문은 "초원에서 시작한 불이 어디까지
        /// 가는가"다. 비화는 켜 둔다 — 게임의 실제 조건이 그렇다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fuel Neglect (map A)")]
        public static void RunFuelNeglectMapA() =>
            FuelNeglectMap(new[] { "Fuel_Grassland", "Fuel_Farmland" });

        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fuel Neglect (map B)")]
        public static void RunFuelNeglectMapB() =>
            FuelNeglectMap(new[] { "Fuel_Shrub", "Fuel_EucalyptForest" });

        private static void FuelNeglectMap(string[] names)
        {
            var report = new StringBuilder();
            report.AppendLine($"[방치·실지도] 그 연료 셀에 착화 · 아무도 손대지 않음 · {LimitLabel()}");
            report.AppendLine("  3시드 × 지도 4구역 = 연료당 12판 · 비화 켬(게임 실제 조건) · 미션 9 규모");
            report.AppendLine();
            report.AppendLine("  왜 여러 자리인가 — 처음에는 지도 한가운데에 가장 가까운 셀 하나에만");
            report.AppendLine("  불을 놓았다. 그러면 연료가 아니라 <그 자리의 이웃>을 재게 된다.");
            report.AppendLine("  실제로 농지(순수 실험에서는 1셀만 태우고 꺼진다)가 4,411로 나왔다.");
            report.AppendLine();
            report.AppendLine("  발화연료      소실중앙   최소   최대   최대연소셀  자연소화  최대비화거리");

            foreach (string name in names)
            {
                FuelType fuel = LoadFuel(name);
                if (fuel == null) { report.AppendLine($"  {name} 없음"); continue; }

                var lost = new List<float>();
                var peak = new List<float>();
                var spot = new List<float>();
                int extinguished = 0, runs = 0;

                for (int i = 0; i < 3; i++)
                {
                    for (int block = 0; block < 4; block++)
                    {
                        SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                        if (config == null) return;

                        var grid = NewGrid(config);
                        grid.SetFireScale(config.FireScaleAt(9));

                        if (!TryIgniteFuelInBlock(grid, fuel, block, out _)) continue;

                        NeglectResult r = RunNeglect(grid, config, null, -1f);
                        runs++;

                        lost.Add(r.lost);
                        peak.Add(r.peakBurning);
                        spot.Add(r.maxSpotCells);

                        if (r.extinguishedGameMinutes >= 0f) extinguished++;
                    }
                }

                if (lost.Count == 0) { report.AppendLine($"  {fuel.DisplayName} 착화 실패"); continue; }

                lost.Sort();

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-12} {1,9:F0} {2,6:F0} {3,6:F0} {4,11:F0} {5,9} {6,13:F0}",
                    fuel.DisplayName, Median(lost), lost[0], lost[lost.Count - 1],
                    Median(peak), $"{extinguished}/{runs}", Median(spot)));
            }

            report.AppendLine();
            report.AppendLine("  최소~최대 폭이 크면 연료가 아니라 <자리>가 결과를 정한다는 뜻이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 지도를 2×2로 나눠 그 구역 한가운데에 가장 가까운 해당 연료 셀에 불을 놓는다.
        ///
        /// 한 자리만 쓰면 연료가 아니라 그 자리의 이웃을 재게 된다.
        /// 구역을 갈라 놓으면 같은 연료라도 이웃이 다른 자리들이 섞인다.
        /// </summary>
        private static bool TryIgniteFuelInBlock(FireGrid grid, FuelType fuel, int block,
                                                 out Vector2Int cell)
        {
            cell = default;

            var centre = new Vector2(grid.Width * (block % 2 == 0 ? 0.25f : 0.75f),
                                     grid.Height * (block < 2 ? 0.25f : 0.75f));

            float best = float.MaxValue;
            bool found = false;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    if (grid.GetCell(x, y).fuel != fuel) continue;

                    float distance = (new Vector2(x, y) - centre).sqrMagnitude;
                    if (distance >= best) continue;

                    best = distance;
                    cell = new Vector2Int(x, y);
                    found = true;
                }
            }

            return found && grid.TryIgnite(cell.x, cell.y);
        }

        /// <summary>
        /// 대응 유예 — 몇 분까지 손대면 잡히고 언제부터 못 잡는가.
        ///
        /// "지금 안 끄면 손도 못 댄다"가 실제로 있는 구간인지 확인한다.
        /// 곡선이 평평하면 늦게 가도 결과가 같다는 뜻이라 순서 판단이 안 생긴다.
        /// </summary>
        // 배치모드 Unity가 10분 안에 끝나야 해서 이르게/늦게로 쪼갰다.
        // 방치(-1)는 양쪽에 다 넣는다 — 방치대비 %의 분모이고,
        // 두 표의 방치 줄이 같은지가 재현성 검사도 된다.
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Response Window (grass early)")]
        public static void RunWindowGrassEarly() =>
            ResponseWindow("Fuel_Grassland", new[] { -1f, 0f, 15f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Response Window (grass late)")]
        public static void RunWindowGrassLate() =>
            ResponseWindow("Fuel_Grassland", new[] { -1f, 45f, 120f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Response Window (forest early)")]
        public static void RunWindowForestEarly() =>
            ResponseWindow("Fuel_EucalyptForest", new[] { -1f, 0f, 15f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Response Window (forest late)")]
        public static void RunWindowForestLate() =>
            ResponseWindow("Fuel_EucalyptForest", new[] { -1f, 45f, 120f });

        private static void ResponseWindow(string name, float[] delays)
        {
            FuelType fuel = LoadFuel(name);
            if (fuel == null) { Debug.LogError($"{name} 없음"); return; }

            var report = new StringBuilder();
            report.AppendLine($"[대응 유예] {fuel.DisplayName}에서 착화 · 3시드(구역도 같이 바뀜) 중앙값 · {LimitLabel()}");
            report.AppendLine("  출동을 D분 늦춰 가며 최종 소실을 잰다.");
            report.AppendLine("  결과가 방치와 같아져도 <출동시점연소셀>이 0이면 못 잡은 게 아니라");
            report.AppendLine("  이미 스스로 꺼진 뒤라는 뜻이다. 그 둘을 이 열로만 가를 수 있다.");
            report.AppendLine();
            report.AppendLine("  시드별로 찍는다. 열마다 따로 중앙값을 내면 서로 다른 시드의 값이");
            report.AppendLine("  한 줄에 섞인다 — 실제로 '연소셀 244인데 진화 0'이라는 불가능한 줄이");
            report.AppendLine("  나왔고, 그건 두 숫자가 다른 시드에서 온 것이었다.");
            report.AppendLine();
            report.AppendLine("  첫명령    시드  480분소실  방치대비  진화셀  잃은유닛  출동시점연소셀");

            float neglect = -1f;
            var neglectBySeed = new int[3];

            foreach (float delay in delays)
            {
                var lost = new List<float>();
                var suppressed = new List<float>();
                var casualties = new List<float>();
                var alive = new List<float>();

                // 시드마다 다른 구역에 불을 놓는다. 한 자리만 쓰면 연료가 아니라
                // 그 자리를 재게 되지만, 지연마다 4구역을 다 도는 것은 너무 비싸다.
                // 시드와 구역을 같이 돌리면 판 수는 그대로 두고 자리를 섞을 수 있다.
                for (int i = 0; i < 3; i++)
                {
                    SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                    if (config == null) return;

                    var grid = NewGrid(config);
                    grid.SetFireScale(config.FireScaleAt(9));

                    if (!TryIgniteFuelInBlock(grid, fuel, i % 4, out _)) continue;

                    var units = delay < 0f ? null : new Units.UnitManager(grid, config);
                    NeglectResult r = RunNeglect(grid, config, units, delay);

                    lost.Add(r.lost);
                    suppressed.Add(r.suppressed);
                    casualties.Add(r.unitsLost);
                    alive.Add(r.burningAtDispatch);

                    if (delay < 0f) neglectBySeed[i] = r.lost;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,-9} {1,4} {2,9:F0} {3,9} {4,7:F0} {5,9:F0} {6,15}",
                        delay < 0f ? "방치" : $"{delay:F0}분",
                        LargeFireSeeds[i], r.lost,
                        neglectBySeed[i] > 0 ? $"{r.lost * 100f / neglectBySeed[i]:F0}%" : "-",
                        r.suppressed, r.unitsLost,
                        delay < 0f ? "-" : $"{r.burningAtDispatch}"));
                }

                if (lost.Count == 0) continue;

                float medianLost = Median(lost);
                if (delay < 0f) neglect = medianLost;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-9} 중앙 {1,9:F0} {2,9}",
                    delay < 0f ? "방치" : $"{delay:F0}분",
                    medianLost,
                    neglect > 0f ? $"{medianLost / neglect * 100f:F0}%" : "-"));
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        private struct NeglectResult
        {
            public int lost, suppressed, peakBurning, unitsLost, burningAtDispatch;
            public float extinguishedGameMinutes, maxSpotCells;
        }

        /// <summary>지도에서 그 연료 셀을 하나 골라 불을 놓는다. 지도 한가운데에 가까운 쪽으로.</summary>
        private static bool TryIgniteFuel(FireGrid grid, FuelType fuel, out Vector2Int cell)
        {
            cell = default;

            var centre = new Vector2(grid.Width * 0.5f, grid.Height * 0.5f);
            float best = float.MaxValue;
            bool found = false;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    if (grid.GetCell(x, y).fuel != fuel) continue;

                    float distance = (new Vector2(x, y) - centre).sqrMagnitude;
                    if (distance >= best) continue;

                    best = distance;
                    cell = new Vector2Int(x, y);
                    found = true;
                }
            }

            return found && grid.TryIgnite(cell.x, cell.y);
        }

        /// <summary>
        /// 판 하나를 끝까지 돌린다. <paramref name="dispatchDelay"/>가 음수면 방치.
        /// </summary>
        private static NeglectResult RunNeglect(FireGrid grid, SimConfig config,
                                                Units.UnitManager units, float dispatchDelay)
        {
            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = config.MissionLimitGameHours * 60f / toGameMin;

            var result = new NeglectResult { extinguishedGameMinutes = -1f };

            bool dispatched = false;
            float nextOrder = 0f;
            bool everBurned = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units?.Tick(step, grid);

                float gameMinutes = t * toGameMin;

                result.peakBurning = Mathf.Max(result.peakBurning, grid.BurningCount);
                if (grid.BurningCount > 0) everBurned = true;

                // 다 타고 꺼진 시각. 한 번이라도 탄 뒤 0이 되어야 인정한다 —
                // 착화 직후 한 틱은 0일 수 있다.
                if (everBurned && grid.BurningCount == 0 && result.extinguishedGameMinutes < 0f)
                    result.extinguishedGameMinutes = gameMinutes;

                if (units != null && gameMinutes >= dispatchDelay)
                {
                    if (!dispatched)
                    {
                        dispatched = true;
                        nextOrder = gameMinutes;

                        // 출동 시점에 불이 남아 있었나. 이게 0이면 "못 잡은 것"이
                        // 아니라 "이미 끝난 것"이다 — 결과가 방치와 같아지는
                        // 이유가 둘 중 어느 쪽인지 이 숫자로만 갈린다.
                        result.burningAtDispatch = grid.BurningCount;
                    }

                    if (gameMinutes >= nextOrder)
                    {
                        nextOrder = gameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                    }
                }
            }

            result.lost = grid.LostCount;
            result.suppressed = grid.SuppressedCount;
            result.maxSpotCells = grid.MaxSpotDistanceCells;

            if (units != null)
                foreach (Units.Unit unit in units.Units)
                    if (unit.Lost) result.unitsLost++;

            return result;
        }

        // ══ 발화 시점 정보로 결과를 예측할 수 있는가 ═════════════════
        //
        // 설계가 성립하려면 유저가 화면에서 읽는 것(주변 연료·바람·경사)이
        // 실제 결과와 이어져야 한다. 상관이 낮으면 아무리 잘 읽어도 못 맞힌다.

        /// <summary>한 발화 자리의 발화 시점 정보와 480분 뒤 결과.</summary>
        private struct PredictSample
        {
            public string fuel;
            public Vector2Int cell;
            public float ignitionFuel;   // 발화 셀 자체의 연료 강도. 수익이 이걸로 정해진다.
            public float meanFuel12, meanSlope12, meanFuel25;
            public float downwindFuel, downwindRoomCells, windSpeed;
            public int lost;
        }

        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Ignition Predictability (1)")]
        public static void RunPredict1() => PredictProbe(0, 3);

        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Ignition Predictability (2)")]
        public static void RunPredict2() => PredictProbe(3, 3);

        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Ignition Predictability (3)")]
        public static void RunPredict3() => PredictProbe(6, 3);

        /// <summary>
        /// 시드 <paramref name="seedFrom"/>부터 <paramref name="seedCount"/>개,
        /// 시드마다 자연 발화 자리 5곳을 뽑아 방치 결과와 발화 시점 정보를 같이 찍는다.
        ///
        /// 자리는 게임 자신의 발화 선택기(TryPickNaturalIgnition)로 뽑는다.
        /// 내가 고른 자리를 쓰면 게임이 실제로 불을 놓는 분포와 달라진다.
        /// </summary>
        private static void PredictProbe(int seedFrom, int seedCount)
        {
            var samples = new List<PredictSample>();

            for (int s = seedFrom; s < seedFrom + seedCount; s++)
            {
                int seed = LargeFireSeeds[s % LargeFireSeeds.Length];
                var rng = new System.Random(seed * 7919 + 13);

                for (int site = 0; site < 5; site++)
                {
                    SimConfig config = BuildScoringConfig(seed);
                    if (config == null) return;

                    var grid = NewGrid(config);
                    grid.SetFireScale(config.FireScaleAt(9));

                    if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) continue;
                    if (!grid.TryIgnite(cell.x, cell.y)) continue;

                    var sample = new PredictSample
                    {
                        cell = cell,
                        fuel = grid.GetCell(cell.x, cell.y).fuel != null
                            ? grid.GetCell(cell.x, cell.y).fuel.DisplayName : "?",
                        windSpeed = config.WindSpeed,
                        ignitionFuel = grid.GetCell(cell.x, cell.y).fuel != null
                            ? grid.GetCell(cell.x, cell.y).fuel.Intensity : 0f,
                    };

                    grid.SampleTerrain(cell, 12, out sample.meanFuel12, out sample.meanSlope12);
                    grid.SampleTerrain(cell, 25, out sample.meanFuel25, out _);

                    MeasureDownwind(grid, config, cell,
                                    out sample.downwindFuel, out sample.downwindRoomCells);

                    NeglectResult r = RunNeglect(grid, config, null, -1f);
                    sample.lost = r.lost;

                    samples.Add(sample);
                }
            }

            var report = new StringBuilder();
            report.AppendLine($"[발화 예측] 시드 {seedFrom}~{seedFrom + seedCount - 1} · " +
                              $"자연 발화 자리 {samples.Count}곳 · 방치 {LimitLabel()}");
            report.AppendLine("  발화 시점에 화면에서 읽을 수 있는 값만 쓴다.");
            report.AppendLine();
            report.AppendLine("  발화연료      자리      발화강도 주변12 경사12 주변25 풍하연료 풍하여유   소실");

            foreach (PredictSample p in samples)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-10} ({1,3},{2,3}) {3,8:F2} {4,6:F2} {5,6:F1} {6,6:F2} {7,8:F2} {8,8:F0} {9,6}",
                    p.fuel, p.cell.x, p.cell.y, p.ignitionFuel, p.meanFuel12, p.meanSlope12,
                    p.meanFuel25, p.downwindFuel, p.downwindRoomCells, p.lost));
            }

            if (samples.Count >= 4)
            {
                var lost = new List<float>();
                foreach (PredictSample p in samples) lost.Add(p.lost);

                report.AppendLine();
                report.AppendLine("  예측값과 소실의 순위상관(스피어만). 1에 가까울수록 잘 맞힌다.");
                report.AppendLine("  분포가 크게 치우쳐 있어 피어슨 대신 순위로 잰다.");
                report.AppendLine();

                void Corr(string name, System.Func<PredictSample, float> pick)
                {
                    var xs = new List<float>();
                    foreach (PredictSample p in samples) xs.Add(pick(p));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "    {0,-14} {1,7:F2}", name, Spearman(xs, lost)));
                }

                // 이게 결정적이다 — 수익을 발화 연료로 정하려면 발화 연료가
                // 실제 위험도를 예측해야 한다.
                Corr("발화셀 연료", p => p.ignitionFuel);
                Corr("주변연료 12셀", p => p.meanFuel12);
                Corr("주변연료 25셀", p => p.meanFuel25);
                Corr("경사 12셀", p => p.meanSlope12);
                Corr("풍하 연료", p => p.downwindFuel);
                Corr("풍하 여유", p => p.downwindRoomCells);
                Corr("연료×풍하여유", p => p.meanFuel25 * p.downwindRoomCells);
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 풍하 쪽 연료와 남은 거리. 불이 달려갈 방향에 무엇이 있고 얼마나 갈 수 있나.
        ///
        /// FireGrid.SpreadDirection은 안 쓴다 — 발화 직후에는 무게중심이 발화점과
        /// 같아 방향이 안 나오고, 동시 발화가 있으면 아예 못 쓴다.
        /// </summary>
        private static void MeasureDownwind(FireGrid grid, SimConfig config, Vector2Int cell,
                                            out float fuel, out float roomCells)
        {
            Vector2 wind = config.WindDirection;
            wind = wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;

            float sum = 0f;
            int count = 0;

            for (float d = 2f; d <= 25f; d += 1f)
            {
                Vector2 at = new Vector2(cell.x + 0.5f, cell.y + 0.5f) + wind * d;
                int x = Mathf.FloorToInt(at.x), y = Mathf.FloorToInt(at.y);
                if (!grid.InBounds(x, y)) break;

                FuelType f = grid.GetCell(x, y).fuel;
                sum += f != null ? f.Intensity : 0f;
                count++;
            }

            fuel = count > 0 ? sum / count : 0f;

            // 풍하로 지도 끝까지 몇 셀 남았나. 가장자리에서 난 불은 갈 곳이 없다.
            roomCells = 0f;
            for (float d = 1f; d <= 400f; d += 1f)
            {
                Vector2 at = new Vector2(cell.x + 0.5f, cell.y + 0.5f) + wind * d;
                if (!grid.InBounds(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y))) break;
                roomCells = d;
            }
        }

        /// <summary>순위상관. 값 분포가 치우쳐 있어 피어슨보다 이쪽이 정직하다.</summary>
        private static float Spearman(List<float> a, List<float> b)
        {
            if (a.Count != b.Count || a.Count < 3) return 0f;

            float[] ra = Ranks(a), rb = Ranks(b);

            float meanA = 0f, meanB = 0f;
            for (int i = 0; i < ra.Length; i++) { meanA += ra[i]; meanB += rb[i]; }
            meanA /= ra.Length;
            meanB /= rb.Length;

            float cov = 0f, va = 0f, vb = 0f;
            for (int i = 0; i < ra.Length; i++)
            {
                float da = ra[i] - meanA, db = rb[i] - meanB;
                cov += da * db;
                va += da * da;
                vb += db * db;
            }

            return va > 0f && vb > 0f ? cov / Mathf.Sqrt(va * vb) : 0f;
        }

        /// <summary>동점은 평균 순위로. 안 그러면 같은 값이 순서에 따라 다른 순위가 된다.</summary>
        private static float[] Ranks(List<float> values)
        {
            int n = values.Count;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;

            System.Array.Sort(order, (x, y) => values[x].CompareTo(values[y]));

            var ranks = new float[n];
            int at = 0;
            while (at < n)
            {
                int end = at;
                while (end + 1 < n &&
                       Mathf.Approximately(values[order[end + 1]], values[order[at]])) end++;

                float mean = (at + end) * 0.5f;
                for (int k = at; k <= end; k++) ranks[order[k]] = mean;

                at = end + 1;
            }

            return ranks;
        }

        /// <summary>
        /// 분석 뷰가 과장 0.1에서도 읽히는가.
        ///
        /// 등고선은 cell.elevation(실제 고도)으로 굽으므로 표시 과장과 무관하다 —
        /// 그건 코드로 확실하다. 문제는 <b>화면에서 선 사이가 몇 px인가</b>다.
        /// 너무 촘촘하면 뭉치고 너무 성기면 경사가 안 읽힌다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Analysis Readability")]
        public static void RunAnalysisReadability()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var palette = AssetDatabase.LoadAssetAtPath<Render.FirePalette>(
                "Assets/_Project/Data/FirePalette.asset");
            if (palette == null) { Debug.LogError("팔레트 없음"); return; }

            var grid = NewGrid(config);

            float interval = palette.ContourIntervalMeters;
            float low = float.MaxValue, high = float.MinValue;

            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    float e = grid.GetCell(x, y).elevation;
                    low = Mathf.Min(low, e);
                    high = Mathf.Max(high, e);
                }

            // 가로줄마다 등고선 사이 간격(셀)을 모은다. 지도 전체의 분포가 필요하다 —
            // 한 줄만 보면 평지나 절벽 하나에 끌려간다.
            var gaps = new List<float>();

            for (int y = 0; y < grid.Height; y += 4)
            {
                int last = -1;
                for (int x = 0; x < grid.Width; x++)
                {
                    int band = Mathf.FloorToInt(grid.GetCell(x, y).elevation / interval);
                    int next = x + 1 < grid.Width
                        ? Mathf.FloorToInt(grid.GetCell(x + 1, y).elevation / interval) : band;

                    if (next == band) continue;

                    if (last >= 0) gaps.Add(x - last);
                    last = x;
                }
            }

            gaps.Sort();

            var report = new StringBuilder();
            report.AppendLine("[분석 뷰 가독성] 등고선은 실제 고도로 굽는다 — 표시 과장과 무관하다");
            report.AppendLine($"  지도 고도 {low:F0}~{high:F0}m (기복 {high - low:F0}m) · " +
                              $"등고선 간격 {interval:F0}m → 밴드 {(high - low) / interval:F0}개");
            report.AppendLine($"  표시 과장 {config.TerrainExaggeration:G}배 (등고선에는 영향 없음)");
            report.AppendLine();

            if (gaps.Count == 0)
            {
                report.AppendLine("  등고선이 없다. 간격이 기복보다 크다는 뜻이다.");
                Debug.Log(report.ToString());
                return;
            }

            float p10 = gaps[Mathf.Clamp(gaps.Count / 10, 0, gaps.Count - 1)];
            float mid = Median(gaps);
            float p90 = gaps[Mathf.Clamp(gaps.Count * 9 / 10, 0, gaps.Count - 1)];

            report.AppendLine($"  등고선 사이 간격(셀) — 하위10% {p10:F0} · 중앙 {mid:F0} · 상위10% {p90:F0}");
            report.AppendLine();
            report.AppendLine("  화면 세로   셀당px   선 사이 px (하위10% / 중앙 / 상위10%)");

            foreach (float cells in new[] { 6f, 48f, 220f })
            {
                float perCell = 1080f / cells;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,6:F0}셀 {1,8:F1} {2,12:F0} / {3,4:F0} / {4,4:F0}",
                    cells, perCell, p10 * perCell, mid * perCell, p90 * perCell));
            }

            report.AppendLine();
            report.AppendLine("  선 자체는 1셀 굵기다(텍스처에 칠한다). 셀당px가 곧 선 굵기다.");
            report.AppendLine("  최대 축소(220셀)에서 셀당 4.9px이므로 선은 보이지만 간격이");
            report.AppendLine("  좁은 곳은 뭉친다. 일반 줌(48셀)이 읽기 좋은 구간이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 경사가 소실과 <b>음의</b> 상관(-0.42)으로 나온 것의 정체를 가른다.
        ///
        /// 후보가 셋이다.
        ///   ① 지형 생성이 가파른 곳에 연료를 적게 놓는다 → 지도 전체에서 잰다
        ///   ② 확산 모델의 경사 항이 거꾸로 걸려 있다 → 바람 0으로 오르막/내리막
        ///      전진 거리를 직접 비교한다
        ///   ③ 둘 다 아니고, 가파른 지형이 <b>분지를 가둔다</b> → ①②가 정상이면 이것이다
        ///
        /// ②가 참이면 버그다. ①③이면 지형의 성질이라 버그가 아니다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Slope Effect")]
        public static void RunSlopeEffectProbe()
        {
            var report = new StringBuilder();
            report.AppendLine("[경사] 음의 상관의 정체");
            report.AppendLine();

            // ── ① 생성이 경사와 연료를 엮고 있나 ────────────────────
            report.AppendLine("① 지도 전체에서 경사 ↔ 연료 강도 순위상관");
            report.AppendLine("   코드상 연료와 고도는 <서로 다른 펄린 잡음>에서 나오고");
            report.AppendLine("   생성 순서도 연료 → 고도라 엮일 수가 없다. 실측으로 확인한다.");
            report.AppendLine();
            report.AppendLine("   시드   표본   경사↔연료   경사중앙(도)");

            for (int i = 0; i < 3; i++)
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                if (config == null) return;

                var grid = NewGrid(config);

                var slopes = new List<float>();
                var fuels = new List<float>();

                // 전수는 4만 셀이라 순위 계산이 무겁다. 3칸마다 뽑아도 분포는 같다.
                for (int y = 0; y < grid.Height; y += 3)
                {
                    for (int x = 0; x < grid.Width; x += 3)
                    {
                        Cell cell = grid.GetCell(x, y);
                        if (cell.fuel == null) continue;

                        slopes.Add(cell.slope);
                        fuels.Add(cell.fuel.Intensity);
                    }
                }

                var sorted = new List<float>(slopes);
                sorted.Sort();

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "   {0,5} {1,6} {2,10:F2} {3,13:F1}",
                    config.Seed, slopes.Count, Spearman(slopes, fuels), Median(sorted)));
            }

            // ── ② 모델의 경사 항이 오르막을 빠르게 하나 ──────────────
            report.AppendLine();
            report.AppendLine("② 바람 0으로 착화 — 오르막과 내리막 전진 거리를 직접 비교");
            report.AppendLine("   바람을 0으로 두면 남는 이방성은 경사뿐이다.");
            report.AppendLine("   오르막이 더 멀리 가야 모델이 맞다.");
            report.AppendLine();
            report.AppendLine("   착화 자리는 고도 30~55% 구간에서 가장 가파른 셀이다.");
            report.AppendLine("   봉우리에서 재면 오를 곳이 없어 결과가 뒤집혀 보인다.");
            report.AppendLine();
            report.AppendLine("   시드  착화고도  경사(도)  오르막셀  내리막셀   비율  판정");

            for (int i = 0; i < 5; i++)
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                if (config == null) return;

                var tweak = new SerializedObject(config);
                tweak.FindProperty("windSpeed").floatValue = 0f;
                tweak.FindProperty("spotFireEnabled").boolValue = false;
                tweak.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                grid.SetFireScale(config.FireScaleAt(9));

                // 경사가 뚜렷하면서 <산중턱>인 자리를 고른다.
                //
                // 처음에는 그냥 가장 가파른 셀을 골랐다. 그러면 착화 고도가
                // 908·861·840m(범위 0~1000)로 죄다 봉우리 근처에 걸려
                // "오를 곳이 없어서" 내리막이 이겼다. 손잡이가 안 걸리는
                // 자리에서 재고 모델이 뒤집혔다고 읽을 뻔했다.
                float low = float.MaxValue, high = float.MinValue;
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        float e = grid.GetCell(x, y).elevation;
                        low = Mathf.Min(low, e);
                        high = Mathf.Max(high, e);
                    }

                float bandLow = Mathf.Lerp(low, high, 0.30f);
                float bandHigh = Mathf.Lerp(low, high, 0.55f);

                Vector2Int cell = default;
                float steepest = -1f;

                for (int y = 20; y < grid.Height - 20; y += 3)
                {
                    for (int x = 20; x < grid.Width - 20; x += 3)
                    {
                        Cell c = grid.GetCell(x, y);
                        if (c.fuel == null || !c.fuel.Flammable) continue;
                        if (c.elevation < bandLow || c.elevation > bandHigh) continue;
                        if (c.slope <= steepest) continue;

                        steepest = c.slope;
                        cell = new Vector2Int(x, y);
                    }
                }

                if (steepest < 0f) continue;
                if (!grid.TryIgnite(cell.x, cell.y)) continue;

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = 240f / toGameMin;   // 240게임분이면 방향 차이가 충분히 벌어진다

                for (float t = 0f; t < maxSim; t += step) grid.Tick(step);

                float up = grid.MaxUphillCells, down = grid.MaxDownhillCells;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "   {0,4} {1,9:F0} {2,9:F1} {3,9:F1} {4,9:F1} {5,6:F2}  {6}",
                    config.Seed, grid.OriginElevation, steepest, up, down,
                    down > 0.01f ? up / down : 0f,
                    up > down ? "오르막 우세(정상)" : "내리막 우세(뒤집힘)"));
            }

            report.AppendLine();
            report.AppendLine("   ①이 0에 가깝고 ②가 오르막 우세면 모델도 생성도 정상이다.");
            report.AppendLine("   그러면 남는 설명은 ③ — 가파른 지형이 능선으로 불을 가두는 것이다.");
            report.AppendLine("   경사 항의 하한이 SlopeMultiplierMin이라 내리막도 그 배로 느려진다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 농지·관목의 자연 발화 표본을 채운다.
        ///
        /// 자연 발화 가중치가 초지 1.4 · 관목 1.2 · 유칼립투스 1.0 · 농지 0.6이라
        /// 그냥 뽑으면 농지가 거의 안 걸린다. 많이 뽑아 두고 <b>목표 연료에
        /// 떨어진 것만</b> 남긴다 — 그러면 "그 연료 자리의 자연 분포"가 보존된다.
        /// 내가 자리를 고르면 그 분포가 깨진다(구역 실험이 그래서 농지를 491로 봤다).
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fuel Samples (farmland)")]
        public static void RunFuelSamplesFarmland() => FuelSamples("Fuel_Farmland", 10);

        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fuel Samples (shrub)")]
        public static void RunFuelSamplesShrub() => FuelSamples("Fuel_Shrub", 10);

        private static void FuelSamples(string name, int wanted)
        {
            FuelType fuel = LoadFuel(name);
            if (fuel == null) { Debug.LogError($"{name} 없음"); return; }

            var report = new StringBuilder();
            report.AppendLine($"[연료 표본] {fuel.DisplayName} · 자연 발화 자리만 · 방치 {LimitLabel()}");
            report.AppendLine($"  자연 발화 가중치 {fuel.NaturalIgnitionWeight:G}. 목표 연료에 떨어진 것만 남긴다.");
            report.AppendLine();
            report.AppendLine("  #   시드   자리      주변연료12  경사12  풍하연료   소실");

            var lost = new List<float>();
            int taken = 0;

            for (int s = 0; s < LargeFireSeeds.Length && taken < wanted; s++)
            {
                int seed = LargeFireSeeds[s];
                var rng = new System.Random(seed * 104729 + 7);

                // 시드당 최대 3개까지만. 한 시드에 몰리면 지도 하나를 재는 셈이다.
                int fromSeed = 0;

                for (int attempt = 0; attempt < 400 && taken < wanted && fromSeed < 3; attempt++)
                {
                    SimConfig config = BuildScoringConfig(seed);
                    if (config == null) return;

                    var grid = NewGrid(config);
                    grid.SetFireScale(config.FireScaleAt(9));

                    if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) continue;
                    if (grid.GetCell(cell.x, cell.y).fuel != fuel) continue;
                    if (!grid.TryIgnite(cell.x, cell.y)) continue;

                    grid.SampleTerrain(cell, 12, out float meanFuel, out float meanSlope);
                    MeasureDownwind(grid, config, cell, out float downFuel, out _);

                    NeglectResult r = RunNeglect(grid, config, null, -1f);

                    lost.Add(r.lost);
                    taken++;
                    fromSeed++;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,2} {1,5} ({2,3},{3,3}) {4,10:F2} {5,7:F1} {6,8:F2} {7,7}",
                        taken, seed, cell.x, cell.y, meanFuel, meanSlope, downFuel, r.lost));
                }
            }

            if (lost.Count == 0)
            {
                report.AppendLine("  표본을 못 얻었다. 그 연료에 자연 발화가 안 떨어진다는 뜻이다.");
                Debug.Log(report.ToString());
                return;
            }

            lost.Sort();

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  표본 {0} · 중앙 {1:F0} · 최소 {2:F0} · 최대 {3:F0}",
                lost.Count, Median(lost), lost[0], lost[lost.Count - 1]));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// "활성 화선 0"이 몇 분 이어져야 진짜 통제인가.
        ///
        /// 한 틱만 0이어도 인정하면, 화선이 잠시 끊겼다가 이웃 셀의 열축적이
        /// 임계를 넘으며 되살아나는 순간을 통제로 오인한다. 그 <b>끊김 길이</b>를
        /// 실제로 재서 유예 시간을 정한다.
        ///
        /// 진화된 셀은 영구 비가연이고 소진 셀도 연료가 0이므로, 되살아남은
        /// 오직 <b>가장자리에서 아직 열을 쌓고 있던 미착화 셀</b>에서만 온다.
        /// 그 열이 임계에 닿는 데 걸리는 시간이 곧 필요한 유예다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Control Gap")]
        public static void RunControlGapProbe()
        {
            var report = new StringBuilder();
            report.AppendLine("[통제 유예] 활성 화선이 0이 됐다가 되살아나기까지의 간격");
            report.AppendLine("  활성 화선 = FireGrid.ActiveFrontCells — 화선 + <미착화 가연지에");
            report.AppendLine("  맞닿은> 잔불이다. 격자가 이미 '통제 완료'의 정의로 쓰고 있다.");
            report.AppendLine("  내가 따로 정의할 필요가 없었다. 잔불도 번질 수 있으면 세므로");
            report.AppendLine("  Burning+Igniting만 세는 것보다 보수적이다.");
            report.AppendLine();
            report.AppendLine("  시드  끊김횟수  최장끊김(게임분)  되살아난뒤 추가소실  최종소실");

            var longest = new List<float>();

            for (int i = 0; i < 5; i++)
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                if (config == null) return;

                var grid = NewGrid(config);
                grid.SetFireScale(config.FireScaleAt(9));

                var rng = new System.Random(config.Seed * 31 + 5);
                if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) continue;
                if (!grid.TryIgnite(cell.x, cell.y)) continue;

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = config.MissionLimitGameHours * 60f / toGameMin;

                float gapStart = -1f, worstGap = 0f;
                int gaps = 0, lostAtFirstGap = -1;
                bool everBurned = false;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);

                    int active = grid.ActiveFrontCells;
                    float gameMinutes = t * toGameMin;

                    if (active > 0) everBurned = true;
                    if (!everBurned) continue;

                    if (active == 0)
                    {
                        if (gapStart < 0f)
                        {
                            gapStart = gameMinutes;
                            if (lostAtFirstGap < 0) lostAtFirstGap = grid.LostCount;
                        }
                        continue;
                    }

                    // 되살아났다. 방금 끝난 끊김의 길이를 남긴다.
                    if (gapStart >= 0f)
                    {
                        worstGap = Mathf.Max(worstGap, gameMinutes - gapStart);
                        gaps++;
                        gapStart = -1f;
                    }
                }

                longest.Add(worstGap);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,9} {2,17:F1} {3,20} {4,9}",
                    config.Seed, gaps, worstGap,
                    lostAtFirstGap >= 0 ? $"{grid.LostCount - lostAtFirstGap}" : "-",
                    grid.LostCount));
            }

            if (longest.Count > 0)
            {
                longest.Sort();

                report.AppendLine();
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  최장 끊김 — 중앙 {0:F1}분 · 최대 {1:F1}분",
                    Median(longest), longest[longest.Count - 1]));
                report.AppendLine("  유예를 이 최대보다 넉넉히 잡아야 되살아날 불을 통제로 안 센다.");
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 화재 대장이 맞게 채워지는가 — 발화 셀·연료·비화 계보.
        ///
        /// 동시 발화가 여러 건일 때 섞이지 않는지가 관건이다. 각 발화는 부모 없이
        /// 들어오므로 서로 다른 번호를 받아야 하고, 이후 확산은 각자의 번호만
        /// 퍼뜨려야 한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Fire Ledger")]
        public static void RunFireLedgerProbe()
        {
            var report = new StringBuilder();
            report.AppendLine("[화재 대장] 발화 셀·연료·비화 계보·화재별 통제");
            report.AppendLine();

            foreach (int mission in new[] { 3, 9 })
            {
                SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
                if (config == null) return;

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var game = new Game.Mission(config, LargeFireSeeds[0]);
                AdvanceMissionTo(game, config, mission);

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = config.MissionLimitGameHours * 60f / toGameMin;

                for (float t = 0f; t < maxSim; t += step)
                {
                    grid.Tick(step);
                    units.Tick(step, grid);
                    game.Tick(step, grid, units, units.Station);
                    if (game.Phase == Game.MissionPhase.Report) break;
                }

                report.AppendLine($"── 미션 {mission} · 동시 발화 {game.IgnitionCount}건 · " +
                                  $"비화 {grid.SpotFireCount}회 · 화재 {grid.Fires.Count}건");
                report.AppendLine("   번호  발화셀      발화연료    튄불티  -  통제  통제시각(게임분)  수익");

                float revenue = 0f;
                int shown = 0;

                foreach (FireGrid.FireRecord fire in grid.Fires)
                {
                    float paid = fire.Controlled && fire.Fuel != null
                        ? fire.Fuel.IgnitionRevenue : 0f;

                    revenue += paid;

                    // 전부 찍으면 비화가 수십 건이라 로그가 도배된다.
                    // 앞의 열두 건과 비화 계보가 있는 건만 본다.
                    if (shown++ >= 12) continue;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "   {0,4} ({1,3},{2,3}) {3,-12} {4,5} {5,5} {6,5} {7,17} {8,6:F0}",
                        fire.Id, fire.Cell.x, fire.Cell.y,
                        fire.Fuel != null ? fire.Fuel.DisplayName : "?",
                        fire.SpotCount.ToString(),
                        "-",
                        fire.Controlled ? "예" : "-",
                        fire.Controlled ? $"{fire.ControlledAt * toGameMin:F0}" : "-",
                        paid));
                }

                // 검산 넷. 하나라도 어긋나면 대장이 틀린 것이다.
                int roots = 0, controlled = 0, orphans = 0, spotTally = 0;
                var seen = new HashSet<int>();

                foreach (FireGrid.FireRecord fire in grid.Fires)
                {
                    if (!seen.Add(fire.Id)) orphans++;   // 번호 중복
                    roots++;
                    spotTally += fire.SpotCount;
                    if (fire.Controlled) controlled++;
                }

                // 계보가 가리키는 화재가 실제로 있는가.
                foreach (FireGrid.SpotOrigin spot in grid.SpotOrigins)
                    if (spot.FireId <= 0 || spot.FireId > grid.Fires.Count) orphans++;

                report.AppendLine();
                // 비화 횟수와 비화 화재 수는 같지 않아도 된다. 불티가 이미 타고 있는
                // 불 <옆에> 떨어지면 부모가 잡혀 그 화재에 흡수되기 때문이다.
                // 그게 맞는 동작이라 여기서는 "화재 수 ≤ 비화 횟수"만 본다.
                report.AppendLine($"   검산 — 화재 {roots}건 = 동시 발화 {game.IgnitionCount}건 " +
                                  $"{(roots == game.IgnitionCount ? "OK" : "어긋남")} " +
                                  $"(비화는 원 화재에 흡수되므로 건수가 안 는다)");
                report.AppendLine($"          비화 착지 {grid.SpotOrigins.Count}건 · " +
                                  $"화재별 합계 {spotTally}건 " +
                                  $"{(spotTally == grid.SpotOrigins.Count ? "OK" : "어긋남")}");
                report.AppendLine($"          통제 완료 {controlled}/{grid.Fires.Count} · " +
                                  $"계보 모순 {orphans}건(0이어야 함) · 수익 합계 {revenue:F0}");
                report.AppendLine($"          점수의 수익 {game.Score.FireRevenue:F0} · " +
                                  $"통제 {game.Score.FiresControlled}/{game.Score.FiresTotal}");
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 새 점수 구조 — 배율 × 소실 페널티 유지/제거.
        ///
        /// 핵심은 배율 0.4에서 <b>안 잘린 점수가 음수를 안 만드는가</b>다.
        /// 수익이 확산량과 무관한 고정액이 됐으므로 그 연결이 끊겨야 한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure New Score (1.0)")]
        public static void RunNewScore10() => NewScoreBench(new[] { 1f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure New Score (0.5)")]
        public static void RunNewScore05() => NewScoreBench(new[] { 0.5f });

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure New Score (0.4)")]
        public static void RunNewScore04() => NewScoreBench(new[] { 0.4f });

        private static void NewScoreBench(float[] scales) => NewScoreBench(scales, -1f);

        /// <param name="capOverride">
        /// 비용 상한 비율. 음수면 애셋 값(0.55)을 그대로 쓴다. 1보다 크게 주면
        /// 사실상 상한을 푼 것이다.
        /// </param>
        private static void NewScoreBench(float[] scales, float capOverride)
        {
            var report = new StringBuilder();
            report.AppendLine($"[새 점수] 대형 화재 5시드 · 미션 9 · {LimitLabel()} · 중형헬기 2기 · 비화 켬");
            report.AppendLine("  수익 = 통제 완료한 화재의 발화 연료 고정액. 비화 화재는 절반.");
            report.AppendLine("  금액 — 농지·초지·관목 1,000 / 유칼립투스림 2,200");
            report.AppendLine();
            if (capOverride >= 0f)
                report.AppendLine($"  비용 상한 {capOverride:F2}로 덮어씀 (애셋 값 0.55)");

            report.AppendLine();
            report.AppendLine("  시드별로 찍는다. 열마다 따로 중앙값을 내면 서로 다른 시드의");
            report.AppendLine("  값이 한 줄에 섞여 '비용은 갈리는데 점수는 같다'가 나온다.");
            report.AppendLine();
            report.AppendLine("  배율 페널티 시드  안잘린점수   수익  소실감점  비용(상한후)  상한값  소실");

            foreach (float scale in scales)
            {
                foreach (bool penalty in new[] { true, false })
                {
                    var raws = new List<float>();
                    var totals = new List<float>();
                    var revenues = new List<float>();
                    var controlled = new List<float>();
                    var lost = new List<float>();
                    var scaleCosts = new List<float>();
                    var rawPenalties = new List<float>();
                    float knob = -1f;
                    int negatives = 0;

                    for (int i = 0; i < 5; i++)
                    {
                        NewScoreProbe r = MeasureNewScore(LargeFireSeeds[i], scale, penalty,
                                                          capOverride);

                        report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "  {0,4:F1} {1,-6} {2,4} {3,11:F0} {4,6:F0} {5,9:F0} {6,13:F0} {7,7:F0} {8,5}",
                            scale, penalty ? "유지" : "제거", LargeFireSeeds[i],
                            r.raw, r.revenue, r.lostPenaltyRaw, r.scaleCost, r.capValue, r.lost));

                        raws.Add(r.raw);
                        totals.Add(r.total);
                        revenues.Add(r.revenue);
                        controlled.Add(r.firesControlled);
                        lost.Add(r.lost);
                        scaleCosts.Add(r.scaleCost);
                        rawPenalties.Add(r.lostPenaltyRaw);
                        knob = r.penaltyValue;
                        if (r.raw < 0f) negatives++;
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4:F1} {1,-6} 중앙 {2,11:F0} {3,6:F0} {4,9:F0} {5,13:F0} {6,7:F1} {7,5:F0}  음수 {8}",
                        scale, penalty ? "유지" : "제거",
                        Median(raws), Median(revenues),
                        Median(rawPenalties), Median(scaleCosts), knob,
                        Median(lost), $"{negatives}/5"));

                    // 수익이 소실과 함께 커지면 설계 목적이 뒤집힌 것이다.
                    // 시드 5개짜리 순위상관이라 정밀하지는 않지만 부호는 본다.
                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "       └ 수익↔소실 순위상관 {0:F2} " +
                        "(양수면 불을 키울수록 버는 것 — 아직 안 고쳐진 것이다)",
                        Spearman(revenues, lost)));
                    report.AppendLine();
                }
            }

            Debug.Log(report.ToString());
        }

        private struct NewScoreProbe
        {
            public float raw, total, revenue, scaleCost, lostPenaltyRaw, penaltyValue, capValue;
            public int firesControlled, lost;
        }

        private static NewScoreProbe MeasureNewScore(int seed, float scale, bool penalty,
                                                     float capOverride = -1f)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            if (!penalty) tweak.FindProperty("lostCellPenalty").floatValue = 0f;
            if (capOverride >= 0f)
                tweak.FindProperty("lostPenaltyCapFraction").floatValue = capOverride;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            config.UnitSpeedScale = scale;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 9);

            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool dispatched = false;
            float nextAirOrder = 0f, nextTruckOrder = 0f;
            int flank = 0;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (mission.ElapsedGameMinutes >= nextTruckOrder)
                {
                    nextTruckOrder = mission.ElapsedGameMinutes + 10f;
                    dispatched = true;
                    DispatchTrucksPersistent(grid, units, config);
                }

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                }
            }

            _ = dispatched;

            Game.MissionScore s = mission.Score;

            return new NewScoreProbe
            {
                raw = s.RawScore * s.Multiplier - s.ScaleCost - s.CrewDeathPenalty
                      - s.TruckLossPenalty,
                total = s.Total,
                revenue = s.FireRevenue,
                scaleCost = s.ScaleCost,
                lostPenaltyRaw = s.LostPenaltyBeforeCap,

                // 손잡이가 실제로 돌아갔는지. 이게 안 바뀌면 밸런스가 아니라
                // 계기가 고장난 것이다.
                penaltyValue = config.LostCellPenalty,
                capValue = config.LostPenaltyCapFraction,

                firesControlled = s.FiresControlled,
                lost = grid.LostCount,
            };
        }

        /// <summary>
        /// 미션별 훑기 — 초반 미션(항공기 없음)에서 통제 완료에 닿는가.
        ///
        /// 닿지 못하면 그 구간에서 수익이 0이 되어 구조가 무너진다.
        /// 유칼립투스림 발화가 특히 중요하다 — 지상 유닛만으로는 어떤 시점에도
        /// 못 잡는다는 것이 지난 실측이었다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure New Score (0.4 no cap)")]
        public static void RunNewScore04NoCap() => NewScoreBench(new[] { 0.4f }, 1f);

        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 helis기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure New Score (missions)")]
        public static void RunNewScoreMissions()
        {
            var report = new StringBuilder();
            report.AppendLine($"[새 점수·미션별] 3시드 중앙값 · {LimitLabel()} · 배율 1.0 · 소실 페널티 유지");
            report.AppendLine("  항공기는 미션 5부터만 붙인다(초반은 지상 유닛만).");
            report.AppendLine();
            report.AppendLine("  미션  헬기  안잘린점수  수익  통제화재/전체  소실  유칼발화  유칼통제");

            foreach (int mission in new[] { 1, 3, 5, 7, 9, 11 })
            {
                var raws = new List<float>();
                var revenues = new List<float>();
                var controlled = new List<float>();
                var totalFires = new List<float>();
                var lost = new List<float>();
                int euc = 0, eucControlled = 0;
                int helis = mission >= 5 ? 2 : 0;

                for (int i = 0; i < 3; i++)
                {
                    SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                    if (config == null) return;

                    var grid = NewGrid(config);
                    var units = new Units.UnitManager(grid, config);
                    var game = new Game.Mission(config, LargeFireSeeds[i]);
                    AdvanceMissionTo(game, config, mission);

                    if (helis > 0)
                        units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, helis,
                                                   units.Station.Center);

                    float step = config.TickInterval;
                    float toGameMin = config.FireTimeScale / 60f;
                    float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

                    float nextAir = 0f, nextTruck = 0f;
                    int flank = 0;

                    for (float t = 0f; t < maxSim; t += step)
                    {
                        grid.Tick(step);
                        units.Tick(step, grid);
                        game.Tick(step, grid, units, units.Station);

                        if (game.Phase == Game.MissionPhase.Report) break;
                        if (game.Phase != Game.MissionPhase.Active) continue;

                        if (game.ElapsedGameMinutes >= nextTruck)
                        {
                            nextTruck = game.ElapsedGameMinutes + 10f;
                            DispatchTrucksPersistent(grid, units, config);
                        }

                        // 관문은 인자가 아니라 실제 편성에 건다. 여기서는 둘이
                        // 늘 같지만(바로 위에서 helis만큼 띄운다) 같은 모양을
                        // 남겨 두면 프로필로 편성을 넣는 순간 조용히 안 돈다.
                        if (units.Aircraft.Count > 0 && game.ElapsedGameMinutes >= nextAir)
                        {
                            nextAir = game.ElapsedGameMinutes + 5f;
                            OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                        }
                    }

                    Game.MissionScore s = game.Score;

                    raws.Add(s.RawScore * s.Multiplier - s.ScaleCost - s.CrewDeathPenalty
                             - s.TruckLossPenalty);
                    revenues.Add(s.FireRevenue);
                    controlled.Add(s.FiresControlled);
                    totalFires.Add(s.FiresTotal);
                    lost.Add(grid.LostCount);

                    foreach (FireGrid.FireRecord fire in grid.Fires)
                    {
                        if (fire.Fuel == null || fire.Fuel != config.ForestFuel) continue;

                        euc++;
                        if (fire.Controlled) eucControlled++;
                    }

                    _ = grid.SpotOrigins.Count;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,5} {2,11:F0} {3,5:F0} {4,8:F0}/{5,-5:F0} {6,5:F0} {7,9} {8,9}",
                    mission, helis, Median(raws), Median(revenues),
                    Median(controlled), Median(totalFires), Median(lost),
                    euc, eucControlled));
            }

            report.AppendLine();
            report.AppendLine("  '유칼발화'는 3시드 합계다. 유칼통제가 0이면 그 구간에서");
            report.AppendLine("  유칼립투스림 발화 수익이 통째로 안 들어온다는 뜻이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>한 판의 점수 구성. 수익이 주항인지 보려면 항목별로 갈라야 한다.</summary>
        private struct ScoreParts
        {
            public float revenue, suppressed, protectedLand, arrival, containment;
            public float raw, multiplier, scaleCost, lostPenaltyRaw, potential;
            public int lostCells, firesControlled, firesTotal;

            /// <summary>
            /// 점수 구조 진단용(Probe Score Rank). 기여도 게이트(0~1)와 그 입력(진화 + 방화선 + 젖은 셀 × 가중),
            /// 통제 비율 완화 계수(진화 ÷ (진화 + 반경 안 소실))^지수, 지킨 땅 셀 수. MissionScore가 이미 계산한 값을 나른다.
            /// </summary>
            public float contributionGate, contributionCells, containmentFactor, containmentRatio;
            public int protectedCells;

            /// <summary>
            /// 발화 건마다 — 잠재 수익(연료 금액 × 배율)과 통제 시각(착화 뒤 게임분, 못 잡았으면 −1).
            /// FireRecord.IgnitedAt · ControlledAt(둘 다 시뮬 초, 이미 있던 값)에서 만든다. 「수익을 건별 통제 시각으로
            /// 깎는」 후보 모양을 재는 데 쓴다(Probe Score Rank ⑤절).
            /// </summary>
            public float[] firePotentials, fireControlMinutes;

            /// <summary>판 전체 통제 시각(게임분 · 못 잡았으면 판 제한)과 수익에 곱한 시간 계수. MissionScore가 낸 값.</summary>
            public float controlGameMinutes, revenueTimeFactor;

            /// <summary>
            /// 놀고 있어도 나가는 돈. 둘 다 scaleCost 안에 들어 있으므로
            /// Final에서 이미 빠져 있다 — 원인을 가르려고 따로 들고 있는 것이다.
            /// 헬기도 시간당 임차라 명령을 안 주면 순손실이다.
            /// </summary>
            public float dozerHire, sortie;

            /// <summary>물값과 상한 걸기 전 규모 비용. 점수가 왜 내려갔는지 가르는 데 쓴다.</summary>
            public float waterCost, scaleCostRaw;

            /// <summary>그중 방어 살수에만 쓴 물의 값. 진화용과 성격이 다르다.</summary>
            public float defensiveWaterCost;

            /// <summary>순직 경위. 하차 중 · 탑승 중 · 차량 소실 동반.</summary>
            public int deathsDismounted, deathsAboard, deathsWithCarrier;

            /// <summary>
            /// 마을(건물) 소실. 규모 상한 밖 감점이다.
            ///
            /// <b>이 셋은 반경 안(MissionScore) 값이고 lostCells/lostWeight는
            /// 지도 전체(grid) 값이다.</b> 두 모집단을 섞어 항등식을 세웠다가
            /// 검사가 잡았다 — 항등식은 반경 안 값끼리만 성립한다.
            /// </summary>
            public int assetLostCells;
            public float assetLostWeight, assetLossPenalty;

            /// <summary>반경 안 소실. 항등식 검사는 이 둘을 쓴다.</summary>
            public float assessedLostCells, assessedLostWeight;

            /// <summary>
            /// 실행 커버리지. <b>0인 것이 있으면 그 경로가 한 번도 안 돌았다.</b>
            ///
            /// 이번 라운드 결함 셋이 전부 "코드에 있는데 실행되지 않는" 모양이었다
            /// (건물 연료 · 순직 감점 · 긴급 이탈). 셋을 한꺼번에 잡았을 계기가 이것이다.
            /// </summary>
            public Coverage coverage;

            /// <summary>
            /// 그 판에 실제로 적용된 설정. <b>RunMissionWith가 자동으로 채운다.</b>
            ///
            /// 손으로 배선하지 않는다 — 벤치마다 한 줄씩 넣는 방식은 여덟 번째
            /// 벤치를 만드는 날 빠뜨린다. 실제로 이 계기 자신이 정의만 되고
            /// 호출부가 0곳이었던 적이 있다.
            ///
            /// 값만 나른다(float·bool). 서식과 애셋 대조는 메인 스레드에서 한다 —
            /// AssetDatabase가 워커에서 못 돌기 때문이다.
            /// </summary>
            public Settings settings;

            public struct Settings
            {
                public float lostCellPenalty, capFraction, revenueMultiplier;
                public float assetLossScale, crewDeathPenalty, truckLossPenalty;
                public float missionLimitHours, graceSeconds, timeScale;
                public float terrainExaggeration, unitSpeedScale;
                public float groundShelterMultiplier;

                /// <summary>
                /// 0이면 계획 보존 꺼짐 — 긴급 이탈이 계획을 지운다. 지금 기본이다.
                /// 꺼진 채로 있는 기능이 조용히 잊히지 않게 표 머리에 찍는다.
                /// </summary>
                public float crewPlanHoldSeconds;

                /// <summary>비화재 계절의 계획 보존 시간. 겨울에 이 값이 걸린다.</summary>
                public float crewPlanHoldSecondsOffSeason;

                /// <summary>계절 창 길이(게임 분). 여름은 발화 창이지 판 총 길이가 아니다.</summary>
                public float summerGameMinutes, winterGameMinutes;

                /// <summary>대원 방화선 폭. 여름과 겨울이 다르다.</summary>
                public int crewFirebreakWidth, crewFirebreakWidthOffSeason;
                public float fireScale;
                public int simultaneousIgnitions, missionNumber;
                public bool spotEnabled, captured;
            }

            /// <summary>
            /// 판 하나에서 각 경로가 몇 번 돌았나.
            ///
            /// <b>0을 전부 문제로 올리면 안 된다.</b> 편성·설정으로 애초에 닿을 수
            /// 없는 경로가 있다(SEAT 0기면 지연제 0이 정상이다). 그래서 계수기마다
            /// <b>전제</b>를 짝으로 들고 다닌다 — "닿을 수 있었는데 안 닿았다"만
            /// 문제다.
            /// </summary>
            public struct Coverage
            {
                public int ignitions;          // 착화
                public int spotFires;          // 비화
                public int smouldered;         // 잔불이 된 셀 (재발화의 전제)
                public int reignitions;        // 잔불 재발화
                public int retardantCells;     // 지연제
                public int wetBlockCells;      // 물 띠 (선 살수)
                public int dozerCellsCut;      // 불도저 방화선
                public int crewCellsCut;       // 대원 방화선 (OrderFirebreak가 도나)
                public int crewDangerTicks;    // 대원이 위험 구역에 있던 틱 (아래 둘의 전제)
                public int groundShelterTicks; // 자리 보호가 실제로 걸린 틱
                public int crewPlansSuspended; // 이탈이 계획을 접은 횟수 (보존 켬일 때만)
                public int crewPlansResumed;   // 접어 둔 계획을 이어서 판 횟수
                public bool planHoldOn;        // 계획 보존 켬/꺼짐 — 위 둘의 전제
                public int planHoldTicks;      // 보존이 켜진 채로 돈 틱 (겨울의 증거)

                /// <summary>
                /// 계절 시계. <b>여름 판 하나만 도는 벤치는 전부 0이다</b> —
                /// 계절을 넘기는 것은 <b>Measure Season Length</b>(RunYearWith)와
                /// <b>Measure Winter Payoff</b>(RunTwoYearsWith) <b>둘</b>이다.
                /// 같은 파일의 커버리지 문구가 이미 둘이라고 찍고 있었다
                /// (DescribeCoverage의 「계절 전환 0」 줄) — 이 주석만 하나로
                /// 남아 서로 어긋나 있었다.
                /// </summary>
                public int seasonTransitions;
                public float winterGameMinutes;

                /// <summary>
                /// 겨울에 대원이 깎은 셀. <b>겨울 명령이 실제로 돌았는지</b>를 본다.
                /// 겨울을 안 도는 벤치는 0이 정상이므로 전제와 같이 읽어야 한다.
                /// </summary>
                public int winterCrewCellsCut;
                public int refillTrips;        // 급수 왕복
                public int crewBoardings;      // 대원 탑승 (AboardDangerMultiplier의 전제)
                public int emergencyRetreats;  // 긴급 이탈
                public float defensiveSeconds; // 방어 살수 (소방차 전용)
                public int assetLostCells;     // 건물 소실 (배수 5 경로)
                public int frontCellsSeen;     // 화선을 한 번이라도 봤나
                public int dangerUnits;        // 위험 구역에 든 유닛 (방어·이탈의 전제)
                public int aircraft, seatLat, dozers;   // 편성 — 전제 판정용
                public int airSorties;                  // 항공 출격(투하·선) 합 — 속도 후보 A/B에서 「기체가 실제로 일했나」
                public bool spotEnabled;
            }
            public int sorties;

            /// <summary>지연제 뿌린 셀 누계와 <b>실제로 막은</b> 셀 누계.</summary>
            public int retardantApplied, retardantHeld;

            /// <summary>후보 지표 둘. 무엇을 세야 실제 효과와 맞는지 고르기 위한 것.</summary>
            public int retardantTouched, retardantHeated;

            /// <summary>진화 셀. lostCells와 짝이라 같이 들고 있어야 비교가 된다.</summary>
            public int suppressedCells;

            /// <summary>
            /// 잃은 셀의 감점 가중치 합. 건물은 셀 하나가 5몫이므로
            /// 셀 수(lostCells)만으로는 "무엇을 잃었나"가 안 보인다.
            /// </summary>
            public float lostWeight;

            /// <summary>
            /// 이 판이 먹은 게임 분. <b>발화 대기 + 화재 시간</b>이다.
            ///
            /// 정산 유예는 여기 안 들어 있다 — 벤치는 Report에 닿으면 멈춘다.
            /// 한 판이 실제로 먹는 시간은 <see cref="CycleGameMinutes"/>다.
            /// 여름 길이 역산은 반드시 그쪽을 써야 한다.
            /// </summary>
            public float gameMinutes;

            /// <summary>유예를 게임 분으로 환산한 값. 판마다 같지만 같이 들고 다닌다.</summary>
            public float graceGameMinutes;

            /// <summary>
            /// 판 하나가 달력에서 실제로 먹는 시간.
            /// <b>발화 대기 + 화재 + 정산 유예.</b>
            /// </summary>
            public float CycleGameMinutes => gameMinutes + graceGameMinutes;

            /// <summary>순직·차량 감점. 규모 상한 밖이라 따로 들고 있어야 한다.</summary>
            public float crewDeathPenalty, truckLossPenalty;

            /// <summary>성과 × 배율. 감점 전이다.</summary>
            public float RawTotal => raw * multiplier;

            /// <summary>
            /// <c>Game.MissionScore.NetTotal</c>을 <b>그대로 나른 값</b>이다.
            /// 계산하지 않는다 — <see cref="Final"/> 주석 참조.
            ///
            /// 손으로 만든 <c>ScoreParts</c>에서는 0이다. 그 자리에서 Final을
            /// 읽으면 조용히 0이 되므로, <c>DescribeCoverage</c>의 점수 항등식이
            /// <b>미측정</b>으로 잡는다(0끼리 비교를 통과로 안 찍는다).
            /// </summary>
            public float netTotal;

            /// <summary>
            /// 판의 최종 점수. <b>바닥에 안 자른다</b> — 음수가 나온다.
            /// <c>Game.MissionScore.NetTotal</c>과 같은 값이어야 한다
            /// (<c>Probe Score Identity</c>가 검사한다).
            ///
            /// <b>같은 결함을 두 번 겪었다.</b> 규모 상한 밖 감점이 하나씩
            /// 늘 때마다 여기에 안 따라 들어왔다.
            ///
            ///   1차  순직·차량이 빠져 있었다 — 전멸한 판을 후하게 봤다
            ///   2차  <b>마을 감점이 빠져 있었다</b> — 마을을 태운 판을 후하게 봤다.
            ///        <c>MissionScore.NetTotal</c>은 그것을 빼는데 여기만 안 뺐다
            ///
            /// <b>동일성 검사가 못 잡았다. 0끼리 비교해서가 아니라 다시 안 돌려서다.</b>
            /// 이 검사는 <c>f5b68a2</c>에서 1차를 고치며 만들어졌고 그때는 맞았다.
            /// 그 뒤 <c>e1f898c</c>(「마을 소실을 규모 상한 밖으로 뺐다」)가
            /// <c>NetTotal</c>에 항을 더하면서 깨졌는데 <b>그 커밋은 이 파일을
            /// 한 줄도 안 건드렸고, 그 뒤로 검사를 한 번도 다시 안 돌렸다.</b>
            /// 기록에 남은 「어긋난 시드 0개」는 깨지기 전의 통과다.
            ///
            /// 그래도 사각지대 하나를 같이 막았다 — 미션 5는 마을이 타는 시드가
            /// 12개 중 2개뿐이라 운이 나쁘면 0끼리 비교가 된다. 미션 9에서도
            /// 돌리고, 그 층이 전 시드 0이면 ⚠를 찍는다.
            ///
            /// <b>그래서 이제 계산하지 않는다.</b> 같은 결함이 세 번째로 돌아올
            /// 자리를 없앴다 — <c>RunMissionWith</c>가 <c>s.NetTotal</c>을
            /// <see cref="netTotal"/>에 담고 여기는 그것을 돌려주기만 한다.
            /// <b>상한 밖 층이 몇 개로 늘든 따라 들어올 것이 없다.</b>
            ///
            /// 「같은 값을 두 곳에서 계산하지 말 것」이 이 프로젝트 규칙이고,
            /// 두 곳에서 계산하는 한 검사를 아무리 붙여도 낡을 수 있다.
            /// <b>검사를 고치는 대신 검사할 것을 없앴다.</b>
            /// </summary>
            public float Final => netTotal;

            /// <summary>상점 포인트로 들어가는 값. 화면에 보이는 것과 같다.</summary>
            public float Clamped => Mathf.Max(0f, Final);
        }

        /// <summary>
        /// 판 하나에 쓸 설정을 만든다. <b>메인 스레드 전용</b> —
        /// AssetDatabase·Instantiate·SerializedObject가 전부 그렇다.
        /// 병렬로 돌리려면 이것을 먼저 다 만들어 두고 스레드에는 넘기기만 한다.
        /// </summary>
        /// <param name="spotFire">
        /// 비화. 기본 true = 애셋 그대로(켬). <b>이 함수는 한 번도 비화를 끈 적이 없다</b> — 그런데 이것을
        /// 지나는 벤치 여덟이 표 머리에 「비화 끔」이라고 적고 있었다(2026-09-16 발견 — Measure Evacuation ·
        /// Probe Score Identity · Measure Summer Length · Measure Fire Cycle · Measure Village A/B ·
        /// Measure Pre-Season Firebreak · Probe Standoff Distance/Pair). 설정 머리는 줄곧 「비화 켬」을
        /// 찍고 있었다. 표 머리의 비화 글자는 <see cref="SpotFireLabel"/>로 config에서 받아 쓴다.
        /// 유닛 행동을 바꾸는 A/B는 false로 돈다(「A/B 비교」 규칙).
        /// </param>
        private static SimConfig BuildMissionConfig(int seed, float speedScale,
                                                    float revenueMultiplier, float capFraction,
                                                    bool penalty, bool spotFire = true)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return null;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("ignitionRevenueMultiplier").floatValue = revenueMultiplier;
            if (capFraction >= 0f)
                tweak.FindProperty("lostPenaltyCapFraction").floatValue = capFraction;
            if (!penalty) tweak.FindProperty("lostCellPenalty").floatValue = 0f;
            if (!spotFire) tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            config.UnitSpeedScale = speedScale;
            return config;
        }

        /// <summary>표 머리에 적을 비화 글자. 글자를 손으로 적으면 설정과 어긋난 채 오래 간다 — config에서 받아 쓴다.</summary>
        private static string SpotFireLabel(SimConfig config) => config.SpotFireEnabled ? "비화 켬" : "비화 끔";

        private static ScoreParts RunOneMission(int seed, int missionNumber, float speedScale,
                                                float revenueMultiplier, float capFraction,
                                                bool penalty, int helis)
        {
            SimConfig config = BuildMissionConfig(seed, speedScale, revenueMultiplier,
                                                  capFraction, penalty);
            return config == null ? default : RunMissionWith(config, seed, missionNumber, helis);
        }

        /// <summary>
        /// <b>"미션 N까지 진행"을 흉내 내는 유일한 자리.</b> 갓 만든 Mission을
        /// BeginNextFire로 N-1번 감아 MissionIndex를 올리고, 그 자리에 맞는
        /// Season.Year도 같이 맞춘다.
        ///
        /// <b>이 함수 밖에서 mission.BeginNextFire()를 반복해 미션 번호를
        /// 흉내 내지 말 것.</b> RunMissionWith가 그렇게 하다가 Season.Year를
        /// 놓쳤다(2026-09-23 발견 — missionNumber를 몇으로 불러도 실제로는
        /// 전부 연차1·규모×1.00짜리 불이 나가고 있었다). 같은 사실(미션→연차
        /// 변환)을 여러 곳에 복제해 두면 하나만 고쳐지고 나머지가 낡는다 —
        /// 이번이 그 예다. <c>Validate Assets</c>의
        /// <c>ValidateBeginNextFireCentralized</c>가 이 함수 밖에서 BeginNextFire를
        /// 직접 부르는 새 자리가 생기면 잡는다.
        ///
        /// <c>RunBenchMissionYearProbe</c>(1절)만 예외다 — 그 프로브는 일부러
        /// 이 함수를 안 거쳐 옛 결함을 재현해 보인다.
        /// </summary>
        private static void AdvanceMissionTo(Game.Mission mission, SimConfig config, int missionNumber)
        {
            for (int i = 0; i < missionNumber - 1; i++) mission.BeginNextFire();
            mission.Season.SetYearForTesting(config.YearForMissionEquivalent(missionNumber));
        }

        /// <summary>
        /// 판을 돌린다. <b>Unity API를 안 쓴다</b> — 워커 스레드에서 불러도 된다.
        /// 설정은 이미 만들어진 것을 받는다.
        /// </summary>
        /// <summary>
        /// 배치모드가 중간에 죽어도 어디까지 돌았는지 알 수 있게 남기는 진행 줄.
        ///
        /// 이번 세션에서 20판짜리가 19판에서 잘린 적이 있는데, 결과 표가 마지막에
        /// 한 번만 찍히므로 <b>아무것도 안 남았다.</b> 판이 끝날 때마다 한 줄씩
        /// 남기면 로그 끝을 보고 어디서 멈췄는지 바로 안다.
        /// </summary>
        private static int missionsRun;

        /// <param name="profile">
        /// 미션별 표준 편성(<see cref="SeasonFleet"/>). null이면 미션 1 편성이다 —
        /// 소방차 3 · 대원 1 · 불도저 0 · 항공 0.
        /// </param>
        /// <param name="idle">
        /// 켜면 유닛에게 <b>한 번도 명령하지 않는다.</b> 맨불이 판제한까지 탄다.
        /// 벤치로 흉내 낼 수 있는 "못하는 플레이"의 하한이다 — 여름 길이가
        /// 잘하는 쪽과 못하는 쪽 사이에서 얼마나 벌어지는지 재는 데 쓴다.
        /// 유닛은 그대로 만든다(임차료·순직 조건을 같게 두기 위함이다).
        /// </param>
        private static ScoreParts RunMissionWith(SimConfig config, int seed, int missionNumber,
                                                 int helis, Game.PlayerProfile profile = null,
                                                 bool orderLines = false, bool idle = false,
                                                 System.Action<FireGrid> prepare = null,
                                                 float evacMargin = 0f,
                                                 bool orderCrewLines = false,
                                                 bool villageDefence = false,
                                                 System.Action<FireGrid, Units.UnitManager, float> tickProbe = null,
                                                 System.Action<FireGrid, Units.UnitManager> crewProbe = null)
        {
            var grid = NewGrid(config, missionNumber);

            // 불이 나기 전에 지도에 손을 대는 자리. 비화재 계절의 방화선이
            // 여기로 들어온다. 규모 계수는 발화 때 곱해지는데 방화선 셀은
            // 연료가 0이라 몇 배를 곱해도 0이다 — 순서가 안 엮인다.
            prepare?.Invoke(grid);

            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionNumber);

            if (helis > 0)
                units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, helis,
                                           units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            float nextAir = 0f, nextTruck = 0f;
            int flank = 0;

            // 판이 끝난 시각. 판 제한까지 갔으면 maxSim 그대로다.
            float endedAtSim = maxSim;
            List<FireGrid.AssetCluster> villages = null;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report)
                {
                    // t는 이번 스텝을 아직 안 더한 값이다.
                    endedAtSim = t + step;
                    break;
                }
                if (mission.Phase != Game.MissionPhase.Active) continue;

                // 매 틱 표본. 시각을 재는 것은 끝난 뒤로는 못 한다 —
                // "언제 도착했나"는 그 순간에만 알 수 있다.
                tickProbe?.Invoke(grid, units, mission.ElapsedGameMinutes);

                // 위험한 유닛을 뺀다. 명령보다 먼저다 — 뺀 유닛에 다시 진화
                // 명령을 내리면 그 자리에서 제자리걸음을 한다.
                if (evacMargin > 0f) EvacuateEndangered(grid, units, config, evacMargin);

                // 대원 방화선. 소방차 명령과 같은 주기로 다시 준다.
                if (orderCrewLines && mission.ElapsedGameMinutes >= nextTruck)
                    OrderCrewFirebreak(grid, units, config);

                if (villageDefence && mission.ElapsedGameMinutes >= nextTruck)
                {
                    // 마을은 지도 생성 때 정해지므로 판당 한 번만 찾는다.
                    villages ??= grid.FindAssetClusters();
                    OrderVillageDefence(grid, units, config, villages);
                }

                if (idle) continue;   // 방치 — 명령을 한 번도 안 낸다

                if (mission.ElapsedGameMinutes >= nextTruck)
                {
                    nextTruck = mission.ElapsedGameMinutes + 10f;
                    DispatchTrucksPersistent(grid, units, config);
                }

                // 관문을 helis 인자가 아니라 <b>실제로 있는 기체</b>에 건다.
                // 프로필로 편성을 넣으면 helis는 0인데 기체는 있다 — 인자로 막으면
                // 기체가 기지에 선 채로 판이 끝난다. 실측에서 미션 7 획득이
                // 9,533 → 189로 떨어진 원인의 하나였다.
                if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                {
                    nextAir = mission.ElapsedGameMinutes + 5f;
                    OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);

                    // 고정익은 점 목표를 안 받는다. 선을 따로 그어 준다.
                    if (orderLines) OrderLineAircraft(grid, units, config);
                }
            }

            // 판이 끝난 상태에서 프로브가 읽는다. 시뮬을 안 건드린다.
            crewProbe?.Invoke(grid, units);

            Game.MissionScore s = mission.Score;

            float potential = 0f;
            foreach (FireGrid.FireRecord fire in grid.Fires)
                if (fire.Fuel != null)
                    potential += fire.Fuel.IgnitionRevenue * config.IgnitionRevenueMultiplier;

            // 건별 — 잠재 수익과 통제 시각(착화 뒤 게임분). 못 잡은 건은 −1.
            var firePotentials = new float[grid.Fires.Count];
            var fireControlMinutes = new float[grid.Fires.Count];
            for (int f = 0; f < grid.Fires.Count; f++)
            {
                FireGrid.FireRecord fire = grid.Fires[f];
                firePotentials[f] = fire.Fuel != null ? fire.Fuel.IgnitionRevenue * config.IgnitionRevenueMultiplier : 0f;
                fireControlMinutes[f] = fire.Controlled && fire.ControlledAt >= 0f
                    ? (fire.ControlledAt - fire.IgnitedAt) * toGameMin : -1f;
            }

            // 워커 스레드에서는 Debug.Log를 못 쓴다. 병렬로 돌 때는 진행 줄을 건너뛴다.
            if (System.Threading.Thread.CurrentThread.ManagedThreadId == mainThreadId)
            {
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[진행] {0}판째 끝 · 시드 {1} · 미션 {2} · 점수 {3:F0} · 소실 {4}",
                    ++missionsRun, seed, missionNumber,
                    s.RawScore * s.Multiplier - s.ScaleCost, grid.LostCount));
            }

            return new ScoreParts
            {
                revenue = s.FireRevenue,
                suppressed = s.SuppressedPoints,
                protectedLand = s.ProtectedPoints,
                arrival = s.ArrivalBonus,
                containment = s.ContainmentFractionBonus,
                raw = s.RawScore,
                multiplier = s.Multiplier,
                scaleCost = s.ScaleCost,
                lostPenaltyRaw = s.LostPenaltyBeforeCap,
                potential = potential,
                lostCells = grid.LostCount,
                firesControlled = s.FiresControlled,
                firesTotal = s.FiresTotal,
                dozerHire = s.DozerHireCost,
                sortie = s.SortieCost,
                sorties = s.Sorties,
                retardantApplied = grid.RetardantCellsApplied,
                retardantHeld = grid.RetardantHeldCells,
                retardantTouched = grid.RetardantTouchedCells,
                retardantHeated = grid.RetardantHeatedCells,
                suppressedCells = grid.SuppressedCount,
                lostWeight = grid.LostLossWeight,
                assetLostCells = s.AssetLostCells,
                assetLostWeight = s.AssetLostWeight,
                assetLossPenalty = s.AssetLossPenalty,

                // <b>여기 한 곳에서만 담는다.</b> Final은 이것을 돌려주기만 하므로
                // 상한 밖 층이 늘어도 벤치 쪽에 따라 들어올 것이 없다.
                netTotal = s.NetTotal,
                assessedLostCells = s.LostCells,
                assessedLostWeight = s.LostLossWeight,
                contributionGate = s.ContributionGate,
                contributionCells = s.ContributionCells,
                containmentFactor = s.ContainmentFactor,
                containmentRatio = s.ContainmentRatio,
                protectedCells = s.ProtectedCells,
                firePotentials = firePotentials,
                fireControlMinutes = fireControlMinutes,
                controlGameMinutes = s.ControlGameMinutes,
                revenueTimeFactor = s.RevenueTimeFactor,
                coverage = CoverageOf(grid, units, config),
                settings = SettingsOf(config, missionNumber),
                deathsDismounted = units.CrewDeathsDismounted,
                deathsAboard = units.CrewDeathsAboard,
                deathsWithCarrier = units.CrewDeathsWithCarrier,
                waterCost = s.WaterCost,
                defensiveWaterCost = units.DefensiveWaterLitres * config.WaterCostPerLitre,
                scaleCostRaw = s.ScaleCostBeforeCap,
                crewDeathPenalty = s.CrewDeathPenalty,
                truckLossPenalty = s.TruckLossPenalty,
                gameMinutes = endedAtSim * toGameMin,
                graceGameMinutes = config.ReportGraceGameMinutes,
            };
        }

        /// <summary>
        /// 수익 배율을 훑어 <b>수익이 점수에서 차지하는 비중</b>을 본다.
        ///
        /// 지금 1,000은 다른 항목(3,000~11,000)의 1/10이라 이 구조가 점수에
        /// 거의 안 나타난다. 얼마여야 주항이 되는지 실측으로 고른다.
        /// </summary>
        /// <remarks>
        /// 편성 — 미션 9 불 + 중형 헬기 2기 + <b>미션 1짜리 지상 편성</b>(소방차 3 · 대원 1 · 불도저 0). 경헬기·SEAT·LAT 0기. 상점 구매는 반영되지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Revenue Weight")]
        public static void RunRevenueWeight()
        {
            var report = new StringBuilder();
            report.AppendLine("[수익 비중] 미션 9 · 배율 1.0 · 5시드 · 상한 애셋값 · 페널티 유지");
            report.AppendLine("  연료 간 비율(유칼 2.2배)은 그대로 두고 크기만 배율로 옮긴다.");
            report.AppendLine();
            report.AppendLine("  배율  기준금액  수익  진화   지킨땅  도달  통제  RawScore  수익비중  최종점수");

            foreach (float multiplier in new[] { 1f, 3f, 6f, 10f })
            {
                var revenue = new List<float>();
                var raw = new List<float>();
                var final = new List<float>();
                var share = new List<float>();
                var supp = new List<float>();
                var prot = new List<float>();
                var arr = new List<float>();
                var cont = new List<float>();

                for (int i = 0; i < 5; i++)
                {
                    ScoreParts p = RunOneMission(LargeFireSeeds[i], 9, 1f, multiplier, -1f, true, 2);

                    revenue.Add(p.revenue);
                    raw.Add(p.raw);
                    final.Add(p.Final);
                    share.Add(p.raw > 0f ? p.revenue / p.raw * 100f : 0f);
                    supp.Add(p.suppressed);
                    prot.Add(p.protectedLand);
                    arr.Add(p.arrival);
                    cont.Add(p.containment);
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4:F0} {1,9:F0} {2,5:F0} {3,5:F0} {4,7:F0} {5,5:F0} {6,5:F0} {7,9:F0} {8,8:F0}% {9,9:F0}",
                    multiplier, 1000f * multiplier, Median(revenue), Median(supp), Median(prot),
                    Median(arr), Median(cont), Median(raw), Median(share), Median(final)));
            }

            report.AppendLine();
            report.AppendLine("  '기준금도'는 농지·초지·관목 금액이다. 유칼립투스는 그 2.2배다.");
            report.AppendLine("  수익비중 = 수익 / RawScore. 50%를 넘으면 수익이 주항이다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 새 상한 기준(최대 가능 수익)에서 비율을 훑는다.
        ///
        /// 기준이 바뀌었으므로 0.55가 예전과 같은 뜻이 아니다. 실제로 소실
        /// 감점이 얼마나 통과하는지를 보고 고른다.
        /// </summary>
        /// <remarks>
        /// 편성 — 미션 9 불 + 중형 헬기 2기 + <b>미션 1짜리 지상 편성</b>(소방차 3 · 대원 1 · 불도저 0). 경헬기·SEAT·LAT 0기. 상점 구매는 반영되지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Cap Fraction")]
        public static void RunCapFraction()
        {
            var report = new StringBuilder();
            report.AppendLine("[상한 비율] 새 기준 = 최대 가능 수익(발화 건수 × 연료 금액)");
            report.AppendLine("  미션 9 · 배율 0.4 · 5시드 · 수익 배율 6 · 페널티 유지");
            report.AppendLine();
            report.AppendLine("  비율  시드  최대가능수익  소실감점  비용(상한후)  통과율  최종점수  소실");

            foreach (float cap in new[] { 0.55f, 1f, 2f, 4f })
            {
                var finals = new List<float>();
                int negatives = 0;

                for (int i = 0; i < 5; i++)
                {
                    ScoreParts p = RunOneMission(LargeFireSeeds[i], 9, 0.4f, 6f, cap, true, 2);

                    finals.Add(p.Final);
                    if (p.Final < 0f) negatives++;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4:F2} {1,5} {2,13:F0} {3,9:F0} {4,13:F0} {5,6:F0}% {6,9:F0} {7,5}",
                        cap, LargeFireSeeds[i], p.potential, p.lostPenaltyRaw, p.scaleCost,
                        p.lostPenaltyRaw > 0f
                            ? Mathf.Min(100f, p.scaleCost / p.lostPenaltyRaw * 100f) : 0f,
                        p.Final, p.lostCells));
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4:F2}  중앙 {1,49:F0}   음수 {2}/5", cap, Median(finals), negatives));
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 새 구조에서 배율별 점수. <b>시드별로 찍는다</b> —
        /// 열마다 따로 낸 중앙값이 서로 다른 시드에서 와서 이번 세션에만
        /// 세 번 잘못 읽었다.
        /// </summary>
        /// <remarks>
        /// 편성 — 미션 9 불 + 중형 헬기 2기 + <b>미션 1짜리 지상 편성</b>(소방차 3 · 대원 1 · 불도저 0). 경헬기·SEAT·LAT 0기. 상점 구매는 반영되지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Final Score (scales)")]
        public static void RunFinalScales()
        {
            const float Revenue = 6f;
            const float Cap = 0.55f;

            var report = new StringBuilder();
            report.AppendLine($"[최종 점수] 미션 9 · 5시드 · 수익 배율 {Revenue:G}(기준 6,000/유칼 13,200) · " +
                              $"상한 {Cap:G} · 페널티 유지");
            report.AppendLine("  상한 기준 = 최대 가능 수익(발화 건수 × 연료 금액)");
            report.AppendLine();
            report.AppendLine("  배율  시드  최종점수   수익  통제/전체  소실감점  비용  소실");

            float[] scales = { 1f, 0.5f, 0.4f };

            // 설정을 메인 스레드에서 <전부> 먼저 만든다. 15판을 한 번에 넘겨야
            // 병렬도 8이 다 찬다 — 배율마다 5판씩 나눠 넘기면 5-way에 그친다.
            int total = scales.Length * 5;
            var seeds = new int[total];
            var configs = new SimConfig[total];

            for (int a = 0; a < scales.Length; a++)
            {
                for (int i = 0; i < 5; i++)
                {
                    int k = a * 5 + i;
                    seeds[k] = LargeFireSeeds[i];
                    configs[k] = BuildMissionConfig(seeds[k], scales[a], Revenue, Cap, true);
                }
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            ScoreParts[] got = RunMissionsParallel(configs, seeds, 9, 2, BenchParallelDegree);
            watch.Stop();

            for (int a = 0; a < scales.Length; a++)
            {
                var finals = new List<float>();
                int negatives = 0;

                for (int i = 0; i < 5; i++)
                {
                    ScoreParts p = got[a * 5 + i];

                    finals.Add(p.Final);
                    if (p.Final < 0f) negatives++;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4:F1} {1,5} {2,9:F0} {3,6:F0} {4,5}/{5,-4} {6,9:F0} {7,6:F0} {8,5}",
                        scales[a], LargeFireSeeds[i], p.Final, p.revenue,
                        p.firesControlled, p.firesTotal, p.lostPenaltyRaw, p.scaleCost, p.lostCells));
                }

                finals.Sort();

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4:F1}  중앙 {1,9:F0}   최소 {2:F0} · 최대 {3:F0} · 음수 {4}/5",
                    scales[a], Median(finals), finals[0], finals[finals.Count - 1], negatives));
                report.AppendLine();
            }

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0}판 {1:F1}초 (판당 {2:F1}초) · 병렬도 {3}",
                total, watch.Elapsed.TotalSeconds, watch.Elapsed.TotalSeconds / total,
                BenchParallelDegree));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 미션이 커질수록 수익이 어떻게 되는가. 큰 판일수록 0이 되면 진행이 막힌다.
        /// </summary>
        /// <remarks>
        /// 편성 — 미션 9 불 + 중형 헬기 2기 + <b>미션 1짜리 지상 편성</b>(소방차 3 · 대원 1 · 불도저 0). 경헬기·SEAT·LAT 0기. 상점 구매는 반영되지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Final Score (missions)")]
        public static void RunFinalMissions()
        {
            const float Revenue = 6f;
            const float Cap = 0.55f;

            var report = new StringBuilder();
            report.AppendLine($"[최종 점수·미션별] 3시드 · 배율 1.0 · 수익 배율 {Revenue:G} · 상한 {Cap:G}");
            report.AppendLine("  항공기는 미션 5부터. 수익은 통제 완료한 화재만.");
            report.AppendLine();
            report.AppendLine("  미션 헬기 시드  최종점수   수익  최대가능  통제/전체  소실");

            var missionWatch = System.Diagnostics.Stopwatch.StartNew();

            foreach (int mission in new[] { 1, 3, 5, 7, 9, 11 })
            {
                int helis = mission >= 5 ? 2 : 0;
                var finals = new List<float>();
                var revenues = new List<float>();
                int zeroRevenue = 0;

                // 미션 번호마다 헬기 대수가 달라 한 묶음으로 못 낸다.
                // 미션 안의 3시드만 병렬로 돌린다.
                var msSeeds = new int[3];
                var msConfigs = new SimConfig[3];

                for (int i = 0; i < 3; i++)
                {
                    msSeeds[i] = LargeFireSeeds[i];
                    msConfigs[i] = BuildMissionConfig(msSeeds[i], 1f, Revenue, Cap, true);
                }

                ScoreParts[] msGot = RunMissionsParallel(msConfigs, msSeeds, mission, helis,
                                                         BenchParallelDegree);

                for (int i = 0; i < 3; i++)
                {
                    ScoreParts p = msGot[i];

                    finals.Add(p.Final);
                    revenues.Add(p.revenue);
                    if (p.revenue <= 0f) zeroRevenue++;

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0,4} {1,4} {2,5} {3,9:F0} {4,6:F0} {5,8:F0} {6,5}/{7,-4} {8,5}",
                        mission, helis, LargeFireSeeds[i], p.Final, p.revenue, p.potential,
                        p.firesControlled, p.firesTotal, p.lostCells));
                }

                // 유칼립투스 집계는 화재 대장을 봐야 하는데 병렬 결과에는
                // 격자가 안 남는다. 이 표에서는 뺀다 — 필요하면 따로 잰다.

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4}  중앙 {1,14:F0} {2,6:F0}          수익 0인 시드 {3}/3",
                    mission, Median(finals), Median(revenues), zeroRevenue));
                report.AppendLine();
            }

            missionWatch.Stop();

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  18판 {0:F1}초 (판당 {1:F1}초) · 병렬도 {2}",
                missionWatch.Elapsed.TotalSeconds, missionWatch.Elapsed.TotalSeconds / 18.0,
                BenchParallelDegree));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 벤치 10분이 어디로 가는지 쪼갠다. <b>추측으로 고치기 전에 잰다.</b>
        ///
        /// 배치모드 시작·종료는 이 메서드 밖이므로 여기서 못 잰다. 대신 진입·이탈
        /// 시각을 찍어 두면 바깥에서 잰 프로세스 전체 시간과 빼서 알 수 있다.
        ///
        /// 계기가 대상을 건드리지 않는지도 같이 본다 — 스톱워치를 틱마다 켜고
        /// 끄므로, 계측 없는 판과 총시간을 대 봐야 그 비용이 보인다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Bench Cost")]
        public static void RunBenchCostProbe()
        {
            var report = new StringBuilder();
            report.AppendLine("[벤치 비용] 한 판이 어디에 시간을 쓰는가");
            report.AppendLine($"  메서드 진입 {System.DateTime.Now:HH:mm:ss.fff}");
            report.AppendLine();

            var whole = System.Diagnostics.Stopwatch.StartNew();

            // ── 계측 있는 3판 ────────────────────────────────────────
            var buildSw = new System.Diagnostics.Stopwatch();
            var gridSw = new System.Diagnostics.Stopwatch();
            var setupSw = new System.Diagnostics.Stopwatch();
            var tickGrid = new System.Diagnostics.Stopwatch();
            var tickUnits = new System.Diagnostics.Stopwatch();
            var tickMission = new System.Diagnostics.Stopwatch();
            var orders = new System.Diagnostics.Stopwatch();
            var scoreSw = new System.Diagnostics.Stopwatch();

            int totalTicks = 0;

            for (int i = 0; i < 3; i++)
            {
                buildSw.Start();
                SimConfig config = BuildScoringConfig(LargeFireSeeds[i]);
                buildSw.Stop();
                if (config == null) return;

                config.UnitSpeedScale = 1f;

                gridSw.Start();
                var grid = NewGrid(config);
                gridSw.Stop();

                setupSw.Start();
                var units = new Units.UnitManager(grid, config);
                var mission = new Game.Mission(config, LargeFireSeeds[i]);
                AdvanceMissionTo(mission, config, 9);
                units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2, units.Station.Center);
                setupSw.Stop();

                float step = config.TickInterval;
                float toGameMin = config.FireTimeScale / 60f;
                float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

                float nextAir = 0f, nextTruck = 0f;
                int flank = 0;

                for (float t = 0f; t < maxSim; t += step)
                {
                    totalTicks++;

                    tickGrid.Start(); grid.Tick(step); tickGrid.Stop();
                    tickUnits.Start(); units.Tick(step, grid); tickUnits.Stop();
                    tickMission.Start();
                    mission.Tick(step, grid, units, units.Station);
                    tickMission.Stop();

                    if (mission.Phase == Game.MissionPhase.Report) break;
                    if (mission.Phase != Game.MissionPhase.Active) continue;

                    orders.Start();
                    if (mission.ElapsedGameMinutes >= nextTruck)
                    {
                        nextTruck = mission.ElapsedGameMinutes + 10f;
                        DispatchTrucksPersistent(grid, units, config);
                    }

                    if (mission.ElapsedGameMinutes >= nextAir)
                    {
                        nextAir = mission.ElapsedGameMinutes + 5f;
                        OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                    }
                    orders.Stop();
                }

                scoreSw.Start();
                _ = mission.Score.Total;
                scoreSw.Stop();
            }

            whole.Stop();

            double all = whole.Elapsed.TotalSeconds;

            report.AppendLine($"  계측 있는 3판 합계 {all:F1}초 · 판당 {all / 3:F1}초 · 총 틱 {totalTicks}");
            report.AppendLine();
            report.AppendLine("  구간              초    판당초   비중    틱당 µs");

            void Row(string name, System.Diagnostics.Stopwatch sw, bool perTick)
            {
                double s = sw.Elapsed.TotalSeconds;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-14} {1,7:F2} {2,8:F2} {3,6:F1}% {4,10}",
                    name, s, s / 3.0, s / all * 100.0,
                    perTick && totalTicks > 0
                        ? (s * 1e6 / totalTicks).ToString("F1") : "-"));
            }

            Row("설정 읽기", buildSw, false);
            Row("격자 생성", gridSw, false);
            Row("유닛·미션 준비", setupSw, false);
            Row("grid.Tick", tickGrid, true);
            Row("units.Tick", tickUnits, true);
            Row("mission.Tick", tickMission, true);
            Row("명령 갱신", orders, true);
            Row("점수 정산", scoreSw, false);

            double measured = buildSw.Elapsed.TotalSeconds + gridSw.Elapsed.TotalSeconds
                              + setupSw.Elapsed.TotalSeconds + tickGrid.Elapsed.TotalSeconds
                              + tickUnits.Elapsed.TotalSeconds + tickMission.Elapsed.TotalSeconds
                              + orders.Elapsed.TotalSeconds + scoreSw.Elapsed.TotalSeconds;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0,-14} {1,7:F2} {2,8:F2} {3,6:F1}%", "설명 안 된 것", all - measured,
                (all - measured) / 3.0, (all - measured) / all * 100.0));

            // ── grid.Tick 안을 쪼갠다 ───────────────────────────────
            FireGrid.ProfileReset();
            FireGrid.ProfileEnabled = true;

            var inner = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 2; i++) RunOneMission(LargeFireSeeds[i], 9, 1f, 1f, -1f, true, 2);
            inner.Stop();

            FireGrid.ProfileEnabled = false;

            double innerAll = inner.Elapsed.TotalSeconds;

            report.AppendLine();
            report.AppendLine($"  grid.Tick 내부 (2판 {innerAll:F1}초)");
            report.AppendLine("  구간                  초    비중");

            void Inner(string name, System.Diagnostics.Stopwatch sw)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-18} {1,7:F2} {2,6:F1}%",
                    name, sw.Elapsed.TotalSeconds, sw.Elapsed.TotalSeconds / innerAll * 100.0));
            }

            Inner("UpdateInstantSpread", FireGrid.ProfInstant);
            Inner("LogMacroSpread", FireGrid.ProfLog);
            Inner("EnsureSlopeFactors", FireGrid.ProfSlope);
            Inner("UpdateWindFactors", FireGrid.ProfWind);
            Inner("AccumulateHeat", FireGrid.ProfHeat);
            Inner("AdvanceStates", FireGrid.ProfStates);
            Inner("  └ TrySpotFire", FireGrid.ProfSpot);
            Inner("  └ 이웃 검사", FireGrid.ProfNeighbour);

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    TrySpotFire {0:N0}회 · 이웃 검사 {1:N0}회",
                FireGrid.ProfSpotCalls, FireGrid.ProfNeighbourCalls));

            // ── 계측 없는 3판 — 스톱워치 자체의 비용 ────────────────
            var clean = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) RunOneMission(LargeFireSeeds[i], 9, 1f, 1f, -1f, true, 2);
            clean.Stop();

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  계측 없는 같은 3판 {0:F1}초 (판당 {1:F1}초) → 스톱워치 비용 {2:F1}초 ({3:F1}%)",
                clean.Elapsed.TotalSeconds, clean.Elapsed.TotalSeconds / 3.0,
                all - clean.Elapsed.TotalSeconds,
                (all - clean.Elapsed.TotalSeconds) / clean.Elapsed.TotalSeconds * 100.0));

            // ── 로그 끄면 얼마나 빨라지나 ───────────────────────────
            bool wasEnabled = Debug.unityLogger.logEnabled;
            Debug.unityLogger.logEnabled = false;

            var quiet = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) RunOneMission(LargeFireSeeds[i], 9, 1f, 1f, -1f, true, 2);
            quiet.Stop();

            Debug.unityLogger.logEnabled = wasEnabled;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  로그 끈 같은 3판   {0:F1}초 (판당 {1:F1}초) → 로그 비용 {2:F1}초 ({3:F1}%)",
                quiet.Elapsed.TotalSeconds, quiet.Elapsed.TotalSeconds / 3.0,
                clean.Elapsed.TotalSeconds - quiet.Elapsed.TotalSeconds,
                (clean.Elapsed.TotalSeconds - quiet.Elapsed.TotalSeconds)
                    / clean.Elapsed.TotalSeconds * 100.0));

            report.AppendLine();
            report.AppendLine($"  메서드 이탈 {System.DateTime.Now:HH:mm:ss.fff}");
            report.AppendLine("  배치모드 시작·종료는 이 시각들과 프로세스 전체 시간의 차다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 판을 여러 스레드로 나눠 돌릴 수 있는가.
        ///
        /// 판끼리는 완전히 독립이고(각자 자기 격자·유닛·미션·난수), 계산의 99%가
        /// 순수 C#이라 될 것으로 본다. <b>다만 되는지보다 결과가 같은지가 중요하다</b> —
        /// 순차로 돌린 값과 소수점까지 같아야 쓸 수 있다.
        ///
        /// 설정 읽기(AssetDatabase)만 메인 스레드에서 먼저 끝내 놓는다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Parallel Bench")]
        public static void RunParallelProbe()
        {
            const int Count = 4;
            QuietLogs();

            var report = new StringBuilder();
            report.AppendLine($"[병렬] 같은 {Count}판을 순차와 병렬로 돌려 시간과 결과를 댄다");
            report.AppendLine($"  논리 코어 {System.Environment.ProcessorCount}개");
            report.AppendLine();

            // 순차
            var sequential = new ScoreParts[Count];
            var seqWatch = System.Diagnostics.Stopwatch.StartNew();

            for (int i = 0; i < Count; i++)
                sequential[i] = RunOneMission(LargeFireSeeds[i], 9, 1f, 1f, -1f, true, 2);

            seqWatch.Stop();

            // 설정은 <메인 스레드에서 미리> 다 만든다. AssetDatabase·Instantiate·
            // SerializedObject가 전부 메인 스레드 전용이라 스레드 안에서 만들면
            // "SetStackTraceLogType can only be called from the main thread"로 죽는다.
            var configs = new SimConfig[Count];
            for (int i = 0; i < Count; i++)
                configs[i] = BuildMissionConfig(LargeFireSeeds[i], 1f, 1f, -1f, true);

            var parallel = new ScoreParts[Count];
            System.Exception threadError = null;

            // 워커 스레드에서 Debug.Log가 나가면 Unity가 메인 스레드 전용 호출
            // (SetStackTraceLogType)을 건드려 예외가 난다. 로그 비용은 앞서
            // 측정에서 0이었으므로(-1.1%, 잡음) 끄는 데 잃는 것이 없다.
            bool loggerWas = Debug.unityLogger.logEnabled;
            Debug.unityLogger.logEnabled = false;

            var parWatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                System.Threading.Tasks.Parallel.For(0, Count, i =>
                {
                    try
                    {
                        parallel[i] = RunMissionWith(configs[i], LargeFireSeeds[i], 9, 2);
                    }
                    catch (System.Exception e)
                    {
                        threadError ??= e;
                    }
                });
            }
            catch (System.Exception e)
            {
                threadError ??= e;
            }

            parWatch.Stop();
            Debug.unityLogger.logEnabled = loggerWas;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  순차 {0:F1}초 · 병렬 {1:F1}초 · 배속 {2:F2}배",
                seqWatch.Elapsed.TotalSeconds, parWatch.Elapsed.TotalSeconds,
                parWatch.Elapsed.TotalSeconds > 0.01
                    ? seqWatch.Elapsed.TotalSeconds / parWatch.Elapsed.TotalSeconds : 0f));

            if (threadError != null)
            {
                report.AppendLine();
                report.AppendLine("  스레드에서 예외가 났다 — 병렬은 쓸 수 없다:");
                report.AppendLine("    " + threadError.GetType().Name + ": " + threadError.Message);
                Debug.Log(report.ToString());
                return;
            }

            report.AppendLine();
            report.AppendLine("  시드   순차 최종점수   병렬 최종점수   순차 소실  병렬 소실  같은가");

            bool identical = true;

            for (int i = 0; i < Count; i++)
            {
                bool same = Mathf.Approximately(sequential[i].Final, parallel[i].Final) &&
                            sequential[i].lostCells == parallel[i].lostCells &&
                            Mathf.Approximately(sequential[i].revenue, parallel[i].revenue);

                identical &= same;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,14:F2} {2,15:F2} {3,10} {4,10}  {5}",
                    LargeFireSeeds[i], sequential[i].Final, parallel[i].Final,
                    sequential[i].lostCells, parallel[i].lostCells, same ? "예" : "아니오"));
            }

            report.AppendLine();
            report.AppendLine(identical
                ? "  결과가 전부 같다 — 병렬로 돌려도 된다."
                : "  결과가 갈린다 — 병렬은 쓸 수 없다. 어딘가 공유 상태가 있다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// AdvanceStates 안쪽만 짧게 잰다(1판). 전체 비용 프로브는 11판이라 비싸다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe AdvanceStates")]
        public static void RunAdvanceStatesProbe()
        {
            QuietLogs();

            FireGrid.ProfileReset();
            FireGrid.ProfileEnabled = true;

            var watch = System.Diagnostics.Stopwatch.StartNew();
            RunOneMission(LargeFireSeeds[0], 9, 1f, 1f, -1f, true, 2);
            watch.Stop();

            FireGrid.ProfileEnabled = false;

            double all = watch.Elapsed.TotalSeconds;

            var report = new StringBuilder();
            report.AppendLine($"[AdvanceStates] 1판 {all:F1}초 · 시드 {LargeFireSeeds[0]} · 미션 9");
            report.AppendLine();
            report.AppendLine("  구간                  초    비중");

            void Row(string name, System.Diagnostics.Stopwatch sw)
            {
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,-18} {1,7:F2} {2,6:F1}%",
                    name, sw.Elapsed.TotalSeconds, sw.Elapsed.TotalSeconds / all * 100.0));
            }

            Row("AccumulateHeat", FireGrid.ProfHeat);
            Row("AdvanceStates", FireGrid.ProfStates);
            Row("  └ TrySpotFire", FireGrid.ProfSpot);
            Row("  └ 이웃 검사", FireGrid.ProfNeighbour);

            double rest = FireGrid.ProfStates.Elapsed.TotalSeconds
                          - FireGrid.ProfSpot.Elapsed.TotalSeconds
                          - FireGrid.ProfNeighbour.Elapsed.TotalSeconds;

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  {0,-18} {1,7:F2} {2,6:F1}%", "  └ 나머지", rest, rest / all * 100.0));

            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    TrySpotFire {0:N0}회 · 이웃 검사 {1:N0}회",
                FireGrid.ProfSpotCalls, FireGrid.ProfNeighbourCalls));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "    셀 방문 {0:N0}회 · 실제 처리한 미착화 {1:N0}회({2:F1}%) · " +
                "건너뛴 셀 {3:N0}회({4:F1}%)",
                FireGrid.ProfCellVisits, FireGrid.ProfUnburntVisits,
                FireGrid.ProfCellVisits > 0
                    ? FireGrid.ProfUnburntVisits * 100.0 / FireGrid.ProfCellVisits : 0.0,
                FireGrid.ProfInertVisits,
                FireGrid.ProfCellVisits > 0
                    ? FireGrid.ProfInertVisits * 100.0 / FireGrid.ProfCellVisits : 0.0));

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 최적화가 결과를 바꾸지 않았는지 본다.
        ///
        /// 기준값은 <b>병렬 프로브가 순차로 뽑은 값</b>이다(최적화 전).
        /// 빨라진 것이 일을 덜 해서인지 구별하려면 이 검사가 필요하다 —
        /// 실제로 병렬 배속이 스레드가 죽어 부풀려진 적이 있다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Result Identity")]
        public static void RunIdentityProbe()
        {
            QuietLogs();

            // 시드, 최종점수, 소실. 미션 9 · 배율 1.0 · 수익 배율 1 · 상한 애셋값
            // · 페널티 유지 · 중형헬기 2기.
            var expected = new (int seed, float final, int lost)[]
            {
                (555, 14607.78f, 13654),
                (5,   11941.62f, 27363),
                (42,  10947.73f,  7726),
                (49,  46347.91f,  2744),
            };

            var report = new StringBuilder();
            report.AppendLine("[결과 동일성] 최적화 전 순차 결과와 대 본다");
            report.AppendLine();
            report.AppendLine("  시드   기준 점수    지금 점수   차이   기준 소실  지금 소실  판정");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool allSame = true;

            foreach ((int seed, float final, int lost) in expected)
            {
                ScoreParts p = RunOneMission(seed, 9, 1f, 1f, -1f, true, 2);

                float delta = p.Final - final;
                bool same = Mathf.Abs(delta) < 0.01f && p.lostCells == lost;
                allSame &= same;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,4} {1,11:F2} {2,12:F2} {3,6:F2} {4,10} {5,10}  {6}",
                    seed, final, p.Final, delta, lost, p.lostCells, same ? "같음" : "다름"));
            }

            watch.Stop();

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  4판 {0:F1}초 (판당 {1:F1}초)", watch.Elapsed.TotalSeconds,
                watch.Elapsed.TotalSeconds / 4.0));
            report.AppendLine(allSame
                ? "  전부 같다 — 최적화가 결과를 안 바꿨다."
                : "  달라졌다 — 최적화가 결과를 바꿨다. 되돌려야 한다.");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 여러 판을 병렬로 돌린다. <b>벤치 루프는 전부 이걸 지난다.</b>
        ///
        /// 설정은 메인 스레드에서 미리 다 만들어 넘긴다 — AssetDatabase·
        /// Instantiate·SerializedObject가 전부 메인 전용이라 스레드 안에서
        /// 만들면 "SetStackTraceLogType can only be called from the main thread"로 죽는다.
        ///
        /// <b>진행 줄은 묶음 단위로 메인에서 찍는다.</b> 워커에서는 Debug.Log를
        /// 못 쓰는데, 결과를 다 모아 끝에 한 번만 찍으면 중간에 죽었을 때
        /// 아무것도 안 남는다(실제로 20판짜리가 19판에서 잘린 적이 있다).
        /// 묶음마다 메인으로 돌아와 찍으면 어디까지 돌았는지 로그에 남는다.
        /// </summary>
        /// <summary>
        /// 벤치가 쓰는 병렬도. 실측으로 고른 값이다.
        ///
        ///   병렬도  판당(초)  배속
        ///        1     63.0   1.00
        ///        2     43.7   1.44
        ///        4     34.4   1.83
        ///        8     21.1   2.98   ← 여기서 평평해진다
        ///       12     23.3   2.70   (오히려 나쁘다)
        ///       16     21.1   2.99   (8과 같다)
        ///
        /// 16코어인데 3배에서 멈추는 것은 메모리 대역이 막기 때문이다.
        /// 격자 하나가 셀 배열 + 경사 배율 1.44MB라 여러 판이 L3를 넘는다.
        /// 8을 넘겨 봐야 안 빨라지고 코어만 묶으므로 8로 둔다.
        /// </summary>
        private const int BenchParallelDegree = 8;

        /// <param name="profiles">
        /// 미션별 표준 편성. null이면 프로필 없이(미션 1 편성) 돈다.
        /// <b>메인 스레드에서 미리 다 만들어 넘길 것</b> — 워커에서는 AssetDatabase를
        /// 못 쓰므로 여기서 만들 수 없다.
        /// </param>
        /// <param name="evacMargin">
        /// 긴급 이탈 기준(탈출 여유 초). <b>0이면 한 번도 안 뺀다</b> — 그것이
        /// 지금까지 이 통로의 기본값이었고, 그 조건의 대형 화재 수치는 지상
        /// 편성이 전멸한 값이다(CLAUDE.md 「세 번째 경계선」).
        /// 한 해·2년짜리 러너는 <c>EvacFastMargin</c>(15)을 쓴다.
        /// </param>
        private static ScoreParts[] RunMissionsParallel(SimConfig[] configs, int[] seeds,
                                                        int missionNumber, int helis, int degree,
                                                        Game.PlayerProfile[] profiles = null,
                                                        bool idle = false,
                                                        System.Action<FireGrid> prepare = null,
                                                        float evacMargin = 0f,
                                                        bool orderLines = false)
        {
            if (configs.Length > 0 && configs[0] != null) LogSettingsOnce(SettingsOf(configs[0], missionNumber));
            int count = configs.Length;
            var results = new ScoreParts[count];

            degree = Mathf.Clamp(degree, 1, System.Environment.ProcessorCount);

            var options = new System.Threading.Tasks.ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
            };

            for (int start = 0; start < count; start += degree)
            {
                int from = start;
                int to = Mathf.Min(count, start + degree);

                System.Exception failure = null;

                System.Threading.Tasks.Parallel.For(from, to, options, k =>
                {
                    try
                    {
                        results[k] = RunMissionWith(configs[k], seeds[k], missionNumber, helis,
                                                    profiles != null ? profiles[k] : null,
                                                    orderLines: orderLines,
                                                    idle: idle, prepare: prepare,
                                                    evacMargin: evacMargin);
                    }
                    catch (System.Exception e)
                    {
                        System.Threading.Interlocked.CompareExchange(ref failure, e, null);
                    }
                });

                if (failure != null)
                {
                    Debug.LogError($"[진행] {from}~{to - 1}번 묶음에서 예외: " +
                                   failure.GetType().Name + " " + failure.Message);
                    throw failure;
                }

                // 메인으로 돌아왔다. 여기서 찍어야 죽었을 때 남는다.
                for (int k = from; k < to; k++)
                {
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[진행] {0}/{1}판 · 시드 {2} · 점수 {3:F0} · 소실 {4}",
                        k + 1, count, seeds[k], results[k].Final, results[k].lostCells));
                }
            }

            return results;
        }

        /// <summary>
        /// 병렬도를 훑어 가장 빠른 값을 고른다.
        ///
        /// 16코어인데 4판에서 1.96배였다 — 메모리가 막고 있다는 뜻이라
        /// 코어를 다 쓰는 것이 최적이 아닐 수 있다. 재서 정한다.
        /// 매 조건에서 결과가 순차와 같은지도 같이 본다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 그리기·경로만 본다. 유닛은 발판이고 판 결과를 재지 않는다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Parallel Degree")]
        public static void RunParallelDegreeProbe()
        {
            QuietLogs();

            const int Count = 8;

            var seeds = new int[Count];
            var configs = new SimConfig[Count];

            var report = new StringBuilder();
            report.AppendLine($"[병렬도] {Count}판 · 미션 9 · 배율 1.0 · 논리 코어 " +
                              $"{System.Environment.ProcessorCount}개");
            report.AppendLine();
            report.AppendLine("  병렬도   시간(초)   판당(초)   배속   결과");

            ScoreParts[] baseline = null;
            double baseSeconds = 0.0;

            // 1·2·4·8은 이미 쟀다(503.7 / 349.8 / 274.8 / 168.8초, 배속 1.00/1.44/1.83/2.98).
            // 8에서도 계속 오르고 있어 위쪽을 마저 본다. 기준은 그때의 503.7초다.
            foreach (int degree in new[] { 8, 12, 16 })
            {
                for (int i = 0; i < Count; i++)
                {
                    seeds[i] = LargeFireSeeds[i];
                    configs[i] = BuildMissionConfig(seeds[i], 1f, 1f, -1f, true);
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                ScoreParts[] got = RunMissionsParallel(configs, seeds, 9, 2, degree);
                watch.Stop();

                baseline ??= got;

                bool same = true;
                for (int i = 0; i < Count; i++)
                {
                    same &= Mathf.Abs(got[i].Final - baseline[i].Final) < 0.01f &&
                            got[i].lostCells == baseline[i].lostCells;
                }

                double seconds = watch.Elapsed.TotalSeconds;

                if (baseSeconds <= 0.01) baseSeconds = 503.7;   // 앞선 측정의 병렬도 1

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0,5} {1,10:F1} {2,10:F1} {3,6:F2}  {4}",
                    degree, seconds, seconds / Count,
                    baseSeconds > 0.01 ? baseSeconds / seconds : 1.0,
                    same ? "순차와 같음" : "다름"));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>급수 프로브가 기체 하나를 추적하는 상태.</summary>
        private class ScoopTrace
        {
            public float previousLoad;
            public float startSim = -1f;
            public int samples;

            /// <summary>0 = 관찰(끝까지 채운다), 1 = 개입(중간에 명령을 넣는다), 2 = 끝.</summary>
            public int phase;
            public bool commandSent;
        }

        /// <summary>
        /// 헬기 급수가 설정한 초 수에 걸쳐 선형으로 차오르는지, 급수 도중 명령이 오면
        /// 그때까지 채운 물만 들고 나가는지 확인한다.
        ///
        /// 벤치가 아니라 계기 점검이다 — 조건을 비교하지 않고 급수 한 번의 매 틱을
        /// 그대로 찍는다. 순간 만재는 로그 두 줄로 끝나므로 눈으로 갈린다.
        ///
        /// 개입은 UnitManager.CommandAt으로 넣는다. craft.OrderDrop을 직접 부르면
        /// 선택·메시지 경로가 통째로 빠져 사각지대가 그대로 남는다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 경헬기 1기 + 중형 헬기 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Probe Heli Scoop")]
        public static void RunScoopProbe()
        {
            int seed = LargeFireSeeds[0];
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 11);
            units.SpawnAircraftForTest(Units.AircraftKind.LightHeli, 1, units.Station.Center);
            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 1, units.Station.Center);

            var report = new StringBuilder();
            report.AppendLine($"[급수 프로브] 시드 {seed} · 틱 {config.TickInterval:G}초");
            foreach (Units.AircraftKind kind in new[]
                     { Units.AircraftKind.LightHeli, Units.AircraftKind.MediumHeli })
            {
                report.AppendLine($"  설정: {kind} " +
                                  $"{config.ScoopLitresPerSecondFor(kind):G}L/s → " +
                                  $"만재 {config.ScoopFullSecondsFor(kind):F2}초");
            }

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = 240f / toGameMin;

            var traces = new Dictionary<Units.Aircraft, ScoopTrace>();
            foreach (Units.Aircraft craft in units.Aircraft)
                traces[craft] = new ScoopTrace { previousLoad = craft.Load };

            float nextAirOrder = 0f;
            float simTime = 0f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);
                simTime += step;

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderAircraft(grid, units, config);
                }

                bool allDone = true;

                foreach (Units.Aircraft craft in units.Aircraft)
                {
                    ScoopTrace trace = traces[craft];
                    if (trace.phase >= 2) continue;
                    allDone = false;

                    bool filling = craft.Activity == Units.AircraftActivity.Scooping &&
                                   craft.Load > trace.previousLoad + 0.001f;

                    // 실제로 차오르기 시작하는 틱이 급수의 시작이다. Scooping에 들어온
                    // 순간은 아직 수면으로 날아가는 중이라 물이 안 든다.
                    if (filling && trace.startSim < 0f)
                    {
                        trace.startSim = simTime - step;
                        trace.samples = 0;
                        report.AppendLine($"  -- {craft.Name} " +
                                          $"{(trace.phase == 0 ? "관찰" : "개입")} " +
                                          $"급수 시작 {trace.startSim:F2}초 " +
                                          $"적재 {trace.previousLoad:F0}L");
                    }

                    if (filling)
                    {
                        trace.samples++;
                        if (trace.samples % 5 == 1)
                            report.AppendLine($"     {simTime:F2}초 " +
                                              $"(+{simTime - trace.startSim:F2}) " +
                                              $"적재 {craft.Load,7:F0}L " +
                                              $"{craft.LoadFraction * 100f,5:F1}% " +
                                              $"{craft.StatusText}");

                        // 개입 단계에서는 절반쯤 찼을 때 플레이어 명령을 넣는다.
                        if (trace.phase == 1 && !trace.commandSent &&
                            craft.LoadFraction >= 0.5f &&
                            grid.TryFindSuppressibleCell(grid.BurningCentroid, 400f,
                                                         out Vector2Int fire))
                        {
                            trace.commandSent = true;
                            float before = craft.Load;
                            units.SelectOnly(craft);
                            string message = units.CommandAt(grid, fire, useRoads: false);
                            report.AppendLine($"     * {simTime:F2}초 명령 투입 " +
                                              $"({fire.x},{fire.y}) · 명령 직전 적재 " +
                                              $"{before:F0}L → 직후 {craft.Load:F0}L · " +
                                              $"{craft.Activity} · 메시지: {message}");
                        }
                    }

                    // 급수가 끝났다. 만재로 끝났으면 관찰, 중간에 끊겼으면 개입이다.
                    if (trace.startSim >= 0f &&
                        craft.Activity != Units.AircraftActivity.Scooping)
                    {
                        report.AppendLine($"  -- {craft.Name} " +
                                          $"{(trace.commandSent ? "급수 중단" : "급수 완료")} " +
                                          $"{simTime:F2}초 (걸린 시간 " +
                                          $"{simTime - trace.startSim:F2}초) " +
                                          $"적재 {craft.Load:F0}/{craft.Capacity:F0}L " +
                                          $"→ {craft.Activity} · {craft.StatusText}");
                        trace.startSim = -1f;
                        trace.phase++;
                    }

                    trace.previousLoad = craft.Load;
                }

                if (allDone) break;
            }

            foreach (Units.Aircraft craft in units.Aircraft)
                report.AppendLine($"[끝] {craft.Name} 단계 {traces[craft].phase} · " +
                                  $"출격 {craft.Sorties}회 · {craft.StatusText}");

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 지연제의 지속 시간과 효과 강도를 맞춘다.
        ///
        /// 소실 셀만 보면 화재 전개의 난수에 묻혀 몇 %p가 의미를 잃는다.
        /// 그래서 "지연제가 없었으면 붙었을 셀"을 직접 세는 열을 같이 본다 —
        /// 띠가 일을 했는지와 그 결과 땅이 덜 탔는지는 다른 질문이다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 SEAT 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Retardant")]
        public static void RunRetardantBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[지연제] 대형 화재 5시드 · 미션 11 · 판 제한 {LimitLabel()} · SEAT 1기");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            report.AppendLine("설정              소실중앙  깐셀   막아낸셀  진화중앙");

            foreach ((float mult, float hours, string label) in new[]
                     {
                         (1f,  6f,  "SEAT 없음"),
                         (3f,  6f,  "x3 · 6시간"),
                         (6f,  6f,  "x6 · 6시간"),
                         (3f,  12f, "x3 · 12시간"),
                         (6f,  12f, "x6 · 12시간"),
                         (12f, 8f,  "x12 · 8시간"),
                     })
            {
                var lost = new List<float>();
                var suppressed = new List<float>();
                int applied = 0, held = 0;

                for (int i = 0; i < 5; i++)
                {
                    AirProbe r = MeasureRetardant(LargeFireSeeds[i], mult, hours, mult > 1f);
                    lost.Add(r.lost);
                    suppressed.Add(r.suppressed);
                    applied += r.retardantCells;
                    held += r.groundedSeeds;      // 이 벤치에서는 막아낸 셀 수로 쓴다
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-16} {1,9:F0} {2,7} {3,9} {4,9:F0}",
                    label, Median(lost), applied, held, Median(suppressed)));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 지연제 기구 자체를 잰다 — 조준 로직을 빼고, 불의 진로를 가로질러
        /// 띠를 직접 깔아 놓고 불이 넘는지만 본다.
        ///
        /// SEAT를 띄워서 재면 "띠가 약한 것"과 "띠를 엉뚱한 데 그은 것"이 안 갈린다.
        /// 지속·강도를 맞추려면 먼저 기구가 어느 세기에서 버티는지를 알아야 한다.
        ///
        /// 판정은 풍하 최대 확산 거리로 한다. 띠를 40셀 앞에 두었으므로
        /// 그 근처에 멈추면 막은 것이고, 한참 넘어가면 뚫린 것이다.
        /// </summary>
        /// <remarks>
        /// 편성 무관 — 유닛을 만들지 않고 격자만 돌린다.
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Retardant Belt")]
        public static void RunRetardantBeltBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[지연제 띠] 대형 화재 5시드 · 미션 11 · {LimitLabel()} · 발화점 40셀 풍하에 띠");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            report.AppendLine("모델                      소실중앙  띠너머중앙  막아낸셀");

            foreach ((float mult, float damp, float block, int width, string label) in new[]
                     {
                         (1f,  0f,   0f,   0,  "띠 없음"),
                         (3f,  0f,   0f,   6,  "임계 x3만"),
                         (12f, 0f,   0f,   6,  "임계 x12만"),
                         (3f,  0.6f, 0f,   6,  "x3 + 열감쇠 0.6"),
                         (3f,  0.9f, 0f,   6,  "x3 + 열감쇠 0.9"),
                         (3f,  0.6f, 0.3f, 6,  "x3 + 감쇠 + 차단"),
                         (3f,  0.6f, 0.3f, 3,  "위와 같음 · 3폭"),
                     })
            {
                var beyond = new List<float>();
                var lost = new List<float>();
                int held = 0;

                for (int i = 0; i < 5; i++)
                {
                    (float b2, int h, int l) = MeasureBelt(
                        LargeFireSeeds[i], mult, damp, block, width);
                    beyond.Add(b2);
                    lost.Add(l);
                    held += h;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-24} {1,9:F0} {2,11:F0} {3,9}",
                    label, Median(lost), Median(beyond), held));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 띠 벤치가 무엇을 재고 있는지 한 시드로 펼쳐 본다.
        ///
        /// 소실이 전 조건에서 같고 "띠 너머"가 띠 없는 조건에서도 0이면
        /// 두 지표가 서로 모순이다. 그럴 때는 값을 더 돌리지 말고
        /// 시간대별로 찍어서 무엇이 어디로 가는지부터 봐야 한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Retardant Belt (Probe)")]
        public static void RunBeltProbe()
        {
            int seed = LargeFireSeeds[0];
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.FindProperty("twoIgnitionMission").intValue = 99;
            tweak.FindProperty("threeIgnitionMission").intValue = 99;
            tweak.FindProperty("retardantBlockConcentration").floatValue = 0.3f;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 11);

            var report = new StringBuilder();
            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool laid = false;
            float nextSample = 0f;
            Vector2 layDirection = Vector2.right;
            Vector2Int origin = Vector2Int.zero;
            int applied = 0;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!laid)
                {
                    laid = true;
                    origin = mission.IgnitionCell;
                    layDirection = BeltAxis(config);
                    applied = LayBeltCounted(grid, config, origin, 6);
                    report.AppendLine($"[띠] 발화점 ({origin.x},{origin.y}) · " +
                                      $"확산방향 ({layDirection.x:F2},{layDirection.y:F2}) · " +
                                      $"실제로 깐 셀 {applied}");
                }

                if (mission.ElapsedGameMinutes >= nextSample)
                {
                    nextSample = mission.ElapsedGameMinutes + 60f;
                    report.AppendLine($"  {mission.ElapsedGameMinutes,5:F0}분 " +
                                      $"연소 {grid.BurningCount,5} 소실 {grid.LostCount,6} " +
                                      $"최대반경 {grid.MaxRadiusCells,5:F0} " +
                                      $"중심 ({grid.BurningCentroid.x:F0},{grid.BurningCentroid.y:F0}) " +
                                      $"띠너머 {BurntBeyondBelt(grid, config, origin):F0} " +
                                      $"막아낸 {grid.RetardantHeldCells} " +
                                      $"지연제남음 {grid.RetardantCells}");
                }
            }

            report.AppendLine($"[끝] 소실 {grid.LostCount} · 연소 {grid.BurningCount} · " +
                              $"소진 {grid.BurntCount} · 막아낸 {grid.RetardantHeldCells} · " +
                              $"종료 {mission.Phase}");
            Debug.Log(report.ToString());
        }

        private static int LayBeltCounted(FireGrid grid, SimConfig config,
                                          Vector2Int ignition, int width)
        {
            Vector2 wind = BeltAxis(config);

            Vector2 centre = new Vector2(ignition.x, ignition.y) + wind * BeltDistanceCells;
            var across = new Vector2(-wind.y, wind.x);
            int span = Mathf.Max(grid.Width, grid.Height);
            int applied = 0;

            for (int w = 0; w < width; w++)
            {
                Vector2 line = centre + wind * w;
                for (int i = -span; i <= span; i++)
                {
                    Vector2 point = line + across * i;
                    if (grid.ApplyRetardant(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.y)))
                        applied++;
                }
            }
            return applied;
        }

        private static (float beyond, int held, int lost) MeasureBelt(
            int seed, float mult, float damp, float block, int width)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;

            // 동시 발화를 1건으로 고정한다. 서로 떨어진 불이 여럿이면 "띠 너머"도
            // "발화점에서 몇 셀"도 정의되지 않아, 띠가 아니라 배치 운을 재게 된다.
            // 규모 계수는 건드리지 않으므로 미션 11의 불 세기는 그대로다.
            tweak.FindProperty("twoIgnitionMission").intValue = 99;
            tweak.FindProperty("threeIgnitionMission").intValue = 99;

            tweak.FindProperty("retardantIgnitionMultiplier").floatValue = mult;
            tweak.FindProperty("retardantHeatDampFactor").floatValue = damp;
            tweak.FindProperty("retardantBlockConcentration").floatValue = block;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 11);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool laid = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                // 불이 붙자마자 진로를 가로질러 깐다. 소방차는 부르지 않는다 —
                // 띠만 남겨야 띠의 값이 나온다.
                if (!laid && width > 0)
                {
                    laid = true;
                    LayBelt(grid, config, mission.IgnitionCell, width);
                }
            }

            // 띠 너머로 얼마나 갔는지가 판정이다. 풍하 최대 거리는 맵 가장자리에
            // 걸려 포화되므로 조건을 갈라내지 못한다 — 실제로 전 조건 69로 같았다.
            return (BurntBeyondBelt(grid, config, mission.IgnitionCell),
                    grid.RetardantHeldCells, grid.LostCount);
        }

        /// <summary>띠 너머에서 탄 셀의 수. 띠를 넘었는지가 이 벤치의 판정이다.</summary>
        private static float BurntBeyondBelt(FireGrid grid, SimConfig config, Vector2Int ignition)
        {
            Vector2 wind = BeltAxis(config);

            int count = 0;
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Sim.CellState state = grid.GetCell(x, y).state;
                    if (state != Sim.CellState.Burnt && state != Sim.CellState.Burning &&
                        state != Sim.CellState.Smouldering) continue;

                    float along = Vector2.Dot(new Vector2(x - ignition.x, y - ignition.y), wind);
                    if (along > BeltDistanceCells) count++;
                }
            }
            return count;
        }

        /// <summary>
        /// 띠를 그을 축. 바람 방향을 직접 쓴다.
        ///
        /// FireGrid.SpreadDirection은 연소 무게중심에서 뽑으므로 동시 발화가
        /// 여러 건이면 아무 데도 아닌 평균점을 가리킨다 — 실제로 불은 북으로 가는데
        /// 방향은 동이라고 나와 띠를 엉뚱한 축에 그었다.
        /// </summary>
        /// <summary>띠를 발화점에서 몇 셀 앞에 그을지. 미션 11의 불 하나는 480분에
        /// 반경 42셀까지만 간다 — 그보다 멀리 두면 불이 닿지도 않아 시험이 안 된다.</summary>
        private const float BeltDistanceCells = 20f;

        private static Vector2 BeltAxis(SimConfig config)
        {
            Vector2 wind = config.WindDirection;
            return wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;
        }

        /// <summary>발화점에서 풍하로 40셀 앞에, 바람에 직각으로 맵을 가로지르는 띠.</summary>
        private static void LayBelt(FireGrid grid, SimConfig config,
                                    Vector2Int ignition, int width)
        {
            Vector2 wind = BeltAxis(config);

            Vector2 centre = new Vector2(ignition.x, ignition.y) + wind * BeltDistanceCells;
            var across = new Vector2(-wind.y, wind.x);
            int span = Mathf.Max(grid.Width, grid.Height);

            for (int w = 0; w < width; w++)
            {
                Vector2 line = centre + wind * w;
                for (int i = -span; i <= span; i++)
                {
                    Vector2 point = line + across * i;
                    grid.ApplyRetardant(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.y));
                }
            }
        }

        private static AirProbe MeasureRetardant(int seed, float mult, float hours, bool withSeat)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.FindProperty("aircraftMaxWindSpeed").floatValue = 9999f;
            tweak.FindProperty("retardantIgnitionMultiplier").floatValue = mult;
            tweak.FindProperty("retardantGameHours").floatValue = hours;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 11);
            if (withSeat) units.SpawnAircraftForTest(Units.AircraftKind.Seat, 1, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool dispatched = false;
            float nextAirOrder = 0f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderAircraft(grid, units, config);
                }
            }

            return new AirProbe
            {
                lost = grid.LostCount,
                suppressed = grid.SuppressedCount,
                retardantCells = grid.RetardantCellsApplied,
                groundedSeeds = grid.RetardantHeldCells,
                total = mission.Score.Total,
            };
        }

        /// <summary>
        /// LAT 라인 살수가 화선을 끊는지, 끊으려면 셀당 물이 얼마여야 하는지 잰다.
        ///
        /// 헬기와 함께 돌린다. LAT만 두면 판이 통제되지 않아 소실이 포화되어
        /// 차이가 안 보인다 — 지상·헬기가 일하는 판에서 LAT가 무엇을 더하는지가
        /// 실제 질문이다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 중형 헬기 2기 + LAT 1기. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure LAT")]
        public static void RunLatBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine($"[LAT] 대형 화재 5시드 · {LimitLabel()} · 중형 헬기 2기 동반");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            // 미션 11만 보면 LAT에 불공정하다. 규모 x3.5에 동시 발화 3건이라
            // 60셀짜리 띠는 화선의 일부일 뿐이다. 중간 규모에서 상대적 크기가
            // 어떻게 달라지는지가 실제 질문이다.
            report.AppendLine("미션  조건        소실중앙  진화중앙  LAT출격  물띠셀");

            foreach (int mission in new[] { 5, 7, 9, 11 })
            {
                foreach ((bool withLat, string label) in new[]
                         {
                             (false, "LAT 없음"),
                             (true,  "LAT 1기"),
                         })
                {
                    var lost = new List<float>();
                    var suppressed = new List<float>();
                    int sorties = 0, wetCells = 0;

                    for (int i = 0; i < 5; i++)
                    {
                        AirProbe r = MeasureLat(LargeFireSeeds[i], withLat, mission);
                        lost.Add(r.lost);
                        suppressed.Add(r.suppressed);
                        sorties += r.sorties;
                        wetCells += r.retardantCells;
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,4}  {1,-10} {2,8:F0} {3,9:F0} {4,8} {5,7}",
                        mission, label, Median(lost), Median(suppressed), sorties, wetCells));
                }
                report.AppendLine();
            }

            Debug.Log(report.ToString());
        }

        private static AirProbe MeasureLat(int seed, bool withLat, int missionNumber)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;

            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionNumber);

            units.SpawnAircraftForTest(Units.AircraftKind.MediumHeli, 2, units.Station.Center);
            if (withLat) units.SpawnAircraftForTest(Units.AircraftKind.Lat, 1, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool dispatched = false;
            float nextAirOrder = 0f;
            int latSorties = 0;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderAircraft(grid, units, config);
                }
            }

            foreach (Units.Aircraft craft in units.Aircraft)
                if (craft.Kind == Units.AircraftKind.Lat) latSorties += craft.Sorties;

            return new AirProbe
            {
                lost = grid.LostCount,
                suppressed = grid.SuppressedCount,
                sorties = latSorties,
                retardantCells = grid.WetBlockCellsApplied,
                total = mission.Score.Total,
            };
        }

        private struct AirProbe
        {
            public int lost, suppressed, sorties, retardantCells, groundedSeeds;
            public float total, sortieCost;
        }

        /// <summary>항공기를 강제로 배치해 한 판을 돌린다. 상점을 거치지 않는다.</summary>
        private static AirProbe MeasureAircraft(int seed, Units.AircraftKind kind, int count,
                                                float damp = 0f, float block = 0f,
                                                bool addExtra = false,
                                                Units.AircraftKind extraKind = Units.AircraftKind.Seat,
                                                float lightScoopRate = -1f,
                                                float mediumScoopRate = -1f)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            // 비화를 끄지 않으면 항공기가 낀 쪽만 난수 흐름이 갈라져, 항공 효과가
            // 아니라 난수 차이를 재게 된다. 이 함정에는 이미 한 번 걸린 적이 있다.
            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;

            // 강풍 이륙 제한은 이제 풀지 않는다. 바람 일변화가 들어와 판 안에서
            // 뜨는 시간과 못 뜨는 시간이 갈리므로, 그 제약까지 포함한 것이 실제 성능이다.
            tweak.FindProperty("retardantHeatDampFactor").floatValue = damp;
            tweak.FindProperty("retardantBlockConcentration").floatValue = block;

            // 급수 속도 스윕용. -1이면 애셋 값을 그대로 쓴다.
            if (lightScoopRate > 0f)
                tweak.FindProperty("lightHeliScoopLitresPerSecond").floatValue = lightScoopRate;
            if (mediumScoopRate > 0f)
                tweak.FindProperty("mediumHeliScoopLitresPerSecond").floatValue = mediumScoopRate;

            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, 11);

            if (count > 0)
                units.SpawnAircraftForTest(kind, count, units.Station.Center);
            if (addExtra)
                units.SpawnAircraftForTest(extraKind, 1, units.Station.Center);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;

            bool dispatched = false;
            float nextAirOrder = 0f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                // 항공기는 명령이 있어야 뜬다. 벤치에는 플레이어가 없으므로
                // 주기적으로 목표를 새로 준다 — 그게 "제때 부르는 플레이어"다.
                if (mission.ElapsedGameMinutes >= nextAirOrder)
                {
                    nextAirOrder = mission.ElapsedGameMinutes + 5f;
                    OrderAircraft(grid, units, config);
                }
            }

            return new AirProbe
            {
                groundedSeeds = grid.RetardantHeldCells,
                lost = grid.LostCount,
                suppressed = grid.SuppressedCount,
                sorties = units.TotalSorties,
                sortieCost = mission.Score.SortieCost,
                retardantCells = grid.RetardantCellsApplied,
                total = mission.Score.Total,
            };
        }

        /// <summary>
        /// 대기 중인 항공기에 목표를 준다.
        /// 헬기는 화선의 연소 셀로, SEAT는 풍하 앞쪽에 가로지르는 선으로 보낸다 —
        /// 지연제는 불 앞을 막는 것이므로 불이 붙은 자리에 뿌리면 의미가 없다.
        /// </summary>
        private static void OrderAircraft(FireGrid grid, Units.UnitManager units, SimConfig config)
        {
            foreach (Units.Aircraft craft in units.Aircraft)
            {
                if (craft.Lost || craft.Activity != Units.AircraftActivity.Idle) continue;

                // 헬기는 지속 명령이라 대기 중일 때만 새로 준다. 물이 없으면 알아서
                // 퍼 오므로 적재량으로 거르지 않는다.
                if (!craft.UsesLine)
                {
                    if (grid.TryFindSuppressibleCell(grid.BurningCentroid, 400f, out Vector2Int fire))
                        craft.OrderDrop(fire);
                    continue;
                }

                if (craft.Load <= 0f) continue;

                Vector2 wind = config.WindDirection;
                wind = wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;
                var across = new Vector2(-wind.y, wind.x);
                if (grid.BurningCount == 0) continue;   // 불이 없으면 선을 그을 자리도 없다

                // 실제로 타고 있는 셀을 기준으로 긋는다. BurningCentroid는 동시 발화가
                // 여러 건이면 세 불의 평균점이라 아무 데도 아닌 자리를 가리킨다 —
                // 지연제 띠를 엉뚱한 축에 그었던 것과 같은 함정이다.
                if (!grid.TryFindSuppressibleCell(units.Station.Center, 400f,
                                                  out Vector2Int anchor)) continue;
                Vector2 head = new Vector2(anchor.x, anchor.y);

                // SEAT는 지연제라 불 앞(풍하)에 미리 긋는다.
                // LAT는 물이라 지금 타는 화선 위를 지나야 값을 한다.
                float ahead = craft.CarriesRetardant ? 20f : 0f;
                Vector2 centre = head + wind * ahead;

                int half = craft.CarriesRetardant ? 40 : 30;
                var line = new List<Vector2Int>();
                for (int i = -half; i <= half; i++)
                {
                    Vector2 point = centre + across * i;
                    var cell = new Vector2Int(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.y));
                    if (grid.InBounds(cell.x, cell.y)) line.Add(cell);
                }

                if (line.Count > 0) craft.OrderLine(line);
            }
        }

        /// <summary>
        /// 성장 곡선을 잰다 — 미션이 오를수록 소방차가 못 막게 되는가.
        ///
        /// 세 값을 함께 찍어야 "화재가 커진 것"과 "소방차가 못 막게 된 것"이 갈린다.
        ///   무유닛 소실  화재 자체의 크기. 스케일링이 듣는지.
        ///   3대 소실     실제 결과.
        ///   막은 비율    1 - 3대/무유닛. 소방차의 방어 효율.
        ///
        /// ── 판 제한 120분과 480분을 나눠 쓸 것 ──────────────────────────
        /// 이 벤치는 기본 120게임분으로 자른다. 8배 빠르고 조건 간 순위가 보존되므로
        /// 손잡이를 어느 방향으로 돌릴지 정하는 데는 충분하다.
        ///
        /// 그러나 120분 값으로 최종 판정을 내리면 안 된다. 불이 크기 전에 잘리기 때문에
        /// 무유닛 소실을 8~9배 과소 측정한다. 실측(시드 5개 중앙값):
        ///
        ///   미션 5   120분  무유닛 1,225 · 막은비율 85%
        ///            480분  무유닛 9,946 · 막은비율 62%
        ///   미션 7   120분  무유닛 1,103 · 막은비율 17%
        ///            480분  무유닛 10,173 · 막은비율 11%
        ///
        /// 방향은 같지만 절대값이 다르다. "미션 5에서 60~80%" 같은 기준을 120분 값으로
        /// 재면 85%(범위 밖)로 나오는데 480분에서는 62%(범위 안)다.
        ///
        ///   곡선 모양·손잡이 방향 확인 → 120분
        ///   최종 값 확정             → 480분
        ///
        /// 이 벤치 끝에 두 제한을 나란히 재는 구간이 있다. 값을 확정하기 전에 그것을 볼 것.
        /// ────────────────────────────────────────────────────────────────
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Diagnose Growth Curve")]
        public static void RunScaleDiagBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[성장곡선] 시드 5개 · 미션 1/3/5/7/9/11 · 판 제한 120게임분");
            report.AppendLine();

            int[] seeds = { 12345, 4242, 90210, 777, 555 };
            // 미션 6을 넣는다. 동시 발화 램프가 실제로 확률적으로 걸리는 구간인데
            // 1/3/5/7/9/11만 재면 그 판을 통째로 건너뛴다.
            int[] missions = { 0, 2, 4, 5, 6, 8, 10 };

            var rows = new List<string> { "seed,mission,fireScale,bareLost,truckLost,blocked" };

            foreach (int missionIndex in missions)
            {
                report.AppendLine($"── 미션 {missionIndex + 1} ──");
                report.AppendLine("시드      규모   무유닛소실   3대소실   막은비율");

                var blockedRates = new List<float>();
                var bareLosses = new List<float>();
                var truckLosses = new List<float>();
                int perfect = 0;

                foreach (int seed in seeds)
                {
                    int bare = MeasureScale(seed, missionIndex, false, out float fireScale);
                    int withTrucks = MeasureScale(seed, missionIndex, true, out _);

                    // 무유닛이 0이면 비율이 무의미하다. 화재 자체가 안 난 판이다.
                    float blocked = bare > 0 ? 1f - withTrucks / (float)bare : 0f;
                    if (bare > 0 && withTrucks == 0) perfect++;

                    bareLosses.Add(bare);
                    truckLosses.Add(withTrucks);
                    if (bare > 0) blockedRates.Add(blocked);

                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2:F2},{3},{4},{5:F3}",
                        seed, missionIndex + 1, fireScale, bare, withTrucks, blocked));

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-8} {1,5:F2} {2,11} {3,9} {4,9:P0}{5}",
                        seed, fireScale, bare, withTrucks, blocked,
                        bare > 0 && withTrucks == 0 ? "  완승" : ""));
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "중앙값   무유닛 {0:F0} · 3대 {1:F0} · 막은비율 {2:P0} · 완승 {3}/5",
                    Median(bareLosses), Median(truckLosses), Median(blockedRates), perfect));
                report.AppendLine();
            }

            // ── 판 제한이 결과를 왜곡하는지 확인 ──
            // 120분으로 자르면 불이 크기 전에 측정이 끝나 "완승"이 과장될 수 있다.
            // 미션 5와 7을 480분으로 한 번씩 더 돌려 대조한다.
            report.AppendLine("── 판 제한 120분 vs 480분 ──");
            report.AppendLine("미션  제한   무유닛소실   3대소실   막은비율");

            foreach (int missionIndex in new[] { 4, 6 })
            {
                foreach (float hours in new[] { 2f, 8f })
                {
                    var bares = new List<float>();
                    var withs = new List<float>();
                    var blocked = new List<float>();

                    foreach (int seed in seeds)
                    {
                        int bare = MeasureScale(seed, missionIndex, false, out _, -1f, hours);
                        int withTrucks = MeasureScale(seed, missionIndex, true, out _, -1f, hours);

                        bares.Add(bare);
                        withs.Add(withTrucks);
                        if (bare > 0) blocked.Add(1f - withTrucks / (float)bare);
                    }

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,4} {1,5:F0}분 {2,11:F0} {3,9:F0} {4,9:P0}",
                        missionIndex + 1, hours * 60f,
                        Median(bares), Median(withs), Median(blocked)));
                }
            }
            report.AppendLine();

            string path = Path.Combine(Directory.GetCurrentDirectory(), "growth.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(report.ToString());
            Debug.Log($"[성장곡선] CSV 저장: {path}");
        }

        /// <summary>한 시드·미션을 판 제한 120게임분으로 돌려 소실 셀만 뽑는다.</summary>
        private static int MeasureScale(int seed, int missionIndex, bool withTrucks,
                                        out float fireScale, float perExtraIgnition = -1f,
                                        float limitHours = 2f)
        {
            fireScale = 0f;

            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return 0;

            // 진단용으로 판을 짧게 자른다. 커지는지·막는지는 이 안에 갈린다.
            var shorten = new SerializedObject(config);
            shorten.FindProperty("missionLimitGameHours").floatValue = limitHours;

            // 동시 발화 임계를 올리면 같은 규모에서 발화가 1건으로 묶인다.
            // "절벽이 화재 크기 때문인가, 동시 발화 때문인가"를 가르는 손잡이다.
            shorten.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionIndex + 1);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 30f) / toGameMin;
            bool dispatched = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                if (withTrucks) units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                if (fireScale <= 0f) fireScale = mission.FireScale;

                if (withTrucks && !dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }
            }

            return grid.LostCount;
        }

        /// <summary>
        /// 화선 유지의 효과를 잰다 — 극한 화선 앞에 소방차를 세운 경우와 안 세운 경우의
        /// 소실 셀을 비교한다.
        ///
        /// 판 전체를 돌리면 유닛 배치·급수·죽음이 뒤섞여 감쇠 효과만 떼어낼 수 없다.
        /// 같은 씨앗 불에서 소방차만 넣고 빼서 직접 비교한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Line Holding")]
        public static void RunHoldBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[화선유지] 극한 화선 앞 소방차 유무별 소실");
            report.AppendLine($"갱신 {config.SprayDampRefreshSeconds:G}초 · 비화 끔");
            report.AppendLine();
            report.AppendLine("조건                  소실   연소중   손댄셀");

            // 비화를 끈다. 비화는 연소 셀 수마다 난수를 뽑으므로, 소방차가 셀 하나만
            // 바꿔도 난수 흐름이 갈라져 화재 전개가 통째로 달라진다. 그러면 감쇠 효과가
            // 아니라 난수 차이를 재게 된다 — 첫 시도에서 소방차 있는 쪽이 오히려
            // 16% 나쁘게 나온 것이 그 때문이었다.
            var quiet = new SerializedObject(config);
            quiet.FindProperty("spotFireEnabled").boolValue = false;
            quiet.ApplyModifiedPropertiesWithoutUndo();

            foreach ((bool withTruck, float damp, float radius, string label) in new[] {
                (false, 1f,   0f, "소방차 없음"),
                (true,  1f,   0f, "감쇠 없음"),
                (true,  0.4f, 0f, "감쇠 0.4 · 반경 0"),
                (true,  0.4f, 2f, "감쇠 0.4 · 반경 2"),
                (true,  0.4f, 4f, "감쇠 0.4 · 반경 4"),
                (true,  0.15f, 4f, "감쇠 0.15 · 반경 4") })
            {
                var tune = new SerializedObject(config);
                tune.FindProperty("sprayHeatDampFactor").floatValue = damp;
                tune.FindProperty("sprayDampRadiusCells").floatValue = radius;
                tune.ApplyModifiedPropertiesWithoutUndo();

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);

                int cx = config.GridWidth / 2, cy = config.GridHeight / 2;
                for (int dx = -6; dx <= 6; dx++)
                    for (int dy = -6; dy <= 6; dy++)
                        grid.TryIgnite(cx + dx, cy + dy);

                float step = config.TickInterval;
                for (float t = 0f; t < 60f; t += step) grid.Tick(step);

                // 소방차를 화선 바로 앞에 세우고 그 자리를 지키게 한다.
                var posts = new Vector2[]
                {
                    new(cx + 8.5f, cy + 0.5f),
                    new(cx + 8.5f, cy + 4.5f),
                    new(cx + 8.5f, cy - 3.5f),
                };

                for (float t = 0f; t < 300f; t += step)
                {
                    grid.Tick(step);

                    if (!withTruck) continue;

                    for (int i = 0; i < posts.Length && i < units.Trucks.Count; i++)
                    {
                        Units.FireTruck truck = units.Trucks[i];
                        if (truck.Lost) continue;

                        // 물이 떨어지면 감쇠가 사라져 대조가 흐려진다. 여기서 재는 것은
                        // "물을 대는 동안 붙잡히는가"이므로 탱크를 계속 채워 둔다.
                        truck.RefillForTest();
                        truck.SetAnchorForTest(posts[i]);
                        truck.TeleportForTest(posts[i]);
                        truck.Tick(step, grid, config);
                        truck.TeleportForTest(posts[i]);
                    }
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-20} {1,6} {2,7} {3,8}",
                    label, grid.LostCount, grid.BurningCount, grid.AffectedCount));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 극한 화선 옆에서 소방차가 몇 초를 버티는지 직접 잰다.
        ///
        /// 대형 화재 벤치는 판 전체를 돌려 간접적으로만 보여준다. 생존 시간은
        /// 단일 값이므로 통제된 조건에서 재는 편이 훨씬 명확하다.
        /// 물이 있을 때와 없을 때를 나눠 재서 방어 살수의 효과를 분리한다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Measure Truck Survival")]
        public static void RunSurvivalBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[생존] 극한 화선 옆 소방차 생존 시간");
            report.AppendLine(config.DescribeBalance());
            report.AppendLine();
            report.AppendLine("조건            생존(시뮬초)  쓴 물(L)  살수(초)  화선유지(초)  최대상승률");
            report.AppendLine("(가장 뜨거운 셀에서 3칸 떨어진 자리에 고정)");

            foreach ((bool withWater, string label) in new[] {
                (true, "물 가득 5,000L"), (false, "물 없음 0L") })
            {
                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);

                // 맵 한가운데에 불을 놓고 충분히 키워 극한 등급을 만든다.
                int cx = config.GridWidth / 2, cy = config.GridHeight / 2;
                for (int dx = -6; dx <= 6; dx++)
                    for (int dy = -6; dy <= 6; dy++)
                        grid.TryIgnite(cx + dx, cy + dy);

                float step = config.TickInterval;
                // 극한 등급이 나올 만큼 키운다. 60초로는 높음까지밖에 안 올라가,
                // 소방차가 진화 가능한 셀을 끄고 있어 "극한 앞 생존"이 아니게 된다.
                for (float t = 0f; t < 180f; t += step) grid.Tick(step);

                // 가장 뜨거운 셀을 찾아 그 옆에 세운다. 착화점 기준으로 고정하면
                // 불이 바깥으로 번져 나간 뒤 다 타버린 자리에 서게 되어, 살수도 못 하고
                // 위험도도 안 오른다 — 실측에서 600초를 그냥 서 있었다.
                Vector2Int hottest = new(cx, cy);
                float peak = 0f;
                for (int y = 0; y < config.GridHeight; y++)
                {
                    for (int x = 0; x < config.GridWidth; x++)
                    {
                        float intensity = grid.IntensityAt(x, y);
                        if (intensity <= peak) continue;
                        peak = intensity;
                        hottest = new Vector2Int(x, y);
                    }
                }

                var post = new Vector2(hottest.x + 3.5f, hottest.y + 0.5f);
                Units.FireTruck truck = units.Trucks[0];
                truck.TeleportForTest(post);
                truck.SetAnchorForTest(post);
                if (!withWater) truck.DrainForTest();
                else truck.RefillForTest();

                float survived = 0f;
                float maxRise = 0f;
                float sprayingSeconds = 0f;
                float holdingSeconds = 0f;
                float startWater = truck.Water;
                for (float t = 0f; t < 600f; t += step)
                {
                    grid.Tick(step);

                    // 자리를 지키게 강제한다. 안 그러면 자동 행동으로 급수하러 떠나
                    // "극한 옆에서 몇 초 버티나"가 아니라 "언제 도망가나"를 재게 된다.
                    truck.TeleportForTest(post);
                    truck.Tick(step, grid, config);
                    truck.TeleportForTest(post);
                    if (truck.DangerRisePerSecond > maxRise) maxRise = truck.DangerRisePerSecond;

                    // 실제로 살수를 하고 있는지 센다. 가만히 서서 버틴 시간과
                    // 화선을 붙잡으며 버틴 시간은 전혀 다른 값이다.
                    if (truck.Activity == Units.TruckActivity.Suppressing) sprayingSeconds += step;
                    if (truck.HoldingLine) holdingSeconds += step;
                    if (truck.Lost) break;
                    survived += step;
                }

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-16} {1,10:F1} {2,9:F0} {3,9:F1} {4,12:F1} {5,10:F1}{6}",
                    label, survived, startWater - truck.Water, sprayingSeconds,
                    holdingSeconds, maxRise,
                    truck.Lost ? "" : "  (600초까지 생존)"));
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 후퇴 판정 검증. 대형 화재 12시드에서 유닛을 잃는지, 그리고 후퇴를
        /// 조인 대가로 일을 못 하게 되지는 않았는지를 같이 본다.
        ///
        /// 후퇴를 조이면 접근이 막히는 것이 이 프로젝트에서 반복된 실패 방식이다.
        /// 순직만 보고 통과시키면 "아무도 안 죽었지만 아무도 일 안 함"을 놓친다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Retreat Bench")]
        public static void RunRetreatBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[후퇴벤치] 대형 화재 12시드 (미션 11 조건)");

            // 추격 거리는 한 번에 하나만 바꿔서 비교한다. 접근 규칙과 함께 바꿨더니
            // 어느 쪽이 무너뜨렸는지 가릴 수 없었다.
            // 진동 억제의 두 레버를 따로 잰다. 같이 넣으면 어느 쪽이 순직을 되살렸는지
            // 가릴 수 없다 — 이번에 실제로 그랬다.
            foreach ((float rise, float cooldown, string label) in new[] {
                // 기본값 한 조건만 돈다. 값을 훑을 때만 목록을 늘릴 것 —
                // 조건 하나가 12판이라 4개면 48판이고 30분이 걸린다.
                (-1f, -1f, "기본 설정") })
            {
            report.AppendLine();
            report.AppendLine($"── {label} ──");
            report.AppendLine("시드      진화    소실   순직  차량   게임분   최종점수");

            var suppressed = new List<float>();
            var lost = new List<float>();
            var totals = new List<float>();
            var minutes = new List<float>();
            int seedsWithDeaths = 0, seedsWithTruckLoss = 0;

            foreach (int seed in LargeFireSeeds)
            {
                ProgressionResult r = MeasureProgression(seed, 10,
                    config.RedeployRangeCells, config.IndirectWetTargetMoisture,
                    -1f, -1f, -1f, rise, cooldown);

                suppressed.Add(r.suppressed);
                lost.Add(r.lost);
                totals.Add(r.score.Total);
                minutes.Add(r.gameMinutes);
                if (r.score.CrewDeaths > 0) seedsWithDeaths++;
                if (r.score.TrucksLost > 0) seedsWithTruckLoss++;

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-8} {1,5} {2,7} {3,5} {4,5} {5,8:F0} {6,10:F0}",
                    seed, r.suppressed, r.lost, r.score.CrewDeaths, r.score.TrucksLost,
                    r.gameMinutes, r.score.Total));
            }

            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "중앙값   진화 {0:F0} · 소실 {1:F0} · 게임분 {2:F0} · 점수 {3:F0}",
                Median(suppressed), Median(lost), Median(minutes), Median(totals)));
            report.AppendLine($"순직 발생 시드 {seedsWithDeaths}/{LargeFireSeeds.Length}, " +
                              $"차량 소실 시드 {seedsWithTruckLoss}/{LargeFireSeeds.Length}");
            }

            // ── 접근 확인 ──
            // 후퇴를 조인 뒤에도 약한 불에는 붙을 수 있어야 한다. 관목 정도의 화재에서
            // 소방차가 진화를 전혀 못 하면 후퇴가 과하게 걸린 것이다.
            report.AppendLine();
            report.AppendLine("── 접근 확인: 초반 미션(약한 불)에서 진화하는가 ──");
            report.AppendLine("시드      미션  진화   소실   대기사유");

            foreach (int seed in new[] { 12345, 4242, 555, 90210, 777 })
            {
                foreach (int missionIndex in new[] { 0, 2 })
                {
                    ProgressionResult r = MeasureProgression(seed, missionIndex,
                        config.RedeployRangeCells, config.IndirectWetTargetMoisture);

                    report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0,-8} {1,4} {2,6} {3,6}   {4}",
                        seed, missionIndex + 1, r.suppressed, r.lost, r.truckStates));
                }
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 대형 화재가 나는 시드를 싸게 골라낸다.
        ///
        /// 규모 계수는 미션 번호로 올라가지만 실제 화재가 커지는지는 시드가 정한다 —
        /// 5개 중 3개는 규모 2.5에서도 소실 0으로 끝났다. 그런 시드로 방화선·불도저를
        /// 검증하면 도구가 나쁜 것인지 불이 안 큰 것인지 구분이 안 된다.
        ///
        /// 판을 끝까지 돌리지 않고 게임 60분까지만 본다. 대형으로 갈 화재는 그 시점에
        /// 이미 커져 있어서, 선별 비용이 완주 대비 1/8 수준으로 떨어진다.
        ///
        /// 결과는 large_fire_seeds.txt로 저장한다. 항공기·맞불 검증에도 그대로 쓴다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Screen Large Fire Seeds")]
        public static void RunSeedScreenBench()
        {
            const int missionIndex = 10;          // 미션 11 조건 — 규모 상한에 닿는 판
            const float probeGameMinutes = 90f;   // 1차: 판 전체(480분)의 1/5만 돌린다
            const int shortlistCount = 12;
            const int largeThreshold = 5000;      // 2차: 완주 후 소실이 이만큼이면 대형

            var report = new StringBuilder();
            report.AppendLine($"[시드선별] 미션 {missionIndex + 1} 조건");
            report.AppendLine();
            report.AppendLine($"── 1차: 게임 {probeGameMinutes:F0}분 시점 규모로 후보 추리기 ──");

            // 알려진 시드를 섞어 넣어 1차 지표가 최종 규모와 실제로 상관하는지 확인한다.
            var candidates = new List<int> { 12345, 4242, 555, 90210, 777 };
            for (int seed = 1; seed <= 60; seed++) candidates.Add(seed);

            var probe = new List<(int seed, int lost)>();
            foreach (int seed in candidates)
                probe.Add((seed, ProbeFireSize(seed, missionIndex, probeGameMinutes)));

            probe.Sort((a, b) => b.lost.CompareTo(a.lost));

            report.AppendLine("순위  시드      90분 소실");
            for (int i = 0; i < Mathf.Min(shortlistCount, probe.Count); i++)
                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,4}  {1,-8} {2,9}", i + 1, probe[i].seed, probe[i].lost));

            // 2차: 후보만 완주시켜 최종 규모를 확인한다. 1차는 순위를 매기는 용도일 뿐,
            // 실제로 대형까지 가는지는 끝까지 돌려봐야 안다.
            report.AppendLine();
            report.AppendLine($"── 2차: 후보 {shortlistCount}개 완주 ──");
            report.AppendLine("시드      90분 소실   최종 소실   진화   순직  차량  최종점수");

            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var picked = new List<int>();
            for (int i = 0; i < Mathf.Min(shortlistCount, probe.Count); i++)
            {
                int seed = probe[i].seed;
                ProgressionResult r = MeasureProgression(seed, missionIndex,
                    config.RedeployRangeCells, config.IndirectWetTargetMoisture);

                bool large = r.lost >= largeThreshold;
                if (large) picked.Add(seed);

                report.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-8} {1,9} {2,11} {3,6} {4,5} {5,5} {6,9:F0}  {7}",
                    seed, probe[i].lost, r.lost, r.suppressed,
                    r.score.CrewDeaths, r.score.TrucksLost, r.score.Total,
                    large ? "대형" : ""));
            }

            report.AppendLine();
            report.AppendLine($"대형({largeThreshold:N0}셀 이상): {picked.Count}개");
            report.AppendLine($"시드 목록: {string.Join(", ", picked)}");

            string path = Path.Combine(Directory.GetCurrentDirectory(), "large_fire_seeds.txt");
            File.WriteAllText(path, string.Join(",", picked));
            Debug.Log(report.ToString());
            Debug.Log($"[시드선별] 저장: {path}");
        }

        /// <summary>
        /// 판을 일정 시점까지만 돌려 그때의 소실 규모를 잰다. 완주 대비 1/5 비용으로
        /// 대형으로 갈 화재의 순위를 매기는 용도다. 절대값은 최종 규모와 다르다 —
        /// 최종 16,000셀짜리도 90분에는 1,000셀대다.
        /// </summary>
        private static int ProbeFireSize(int seed, int missionIndex, float untilGameMinutes)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return 0;

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionIndex + 1);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = untilGameMinutes / toGameMin;
            bool dispatched = false;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                // 선별에도 정상 대응을 넣는다. 아무도 안 가면 모든 시드가 크게 타서
                // 변별이 안 된다 — 재려는 것은 "제대로 붙어도 커지는 불"이다.
                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }
            }

            return grid.LostCount;
        }

        /// <summary>
        /// 한 판의 감점 내역을 전부 펼친다. 0점이 나왔을 때 어느 감점이
        /// 상한을 안 타고 성과를 지웠는지 보려는 것이다.
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Explain Zero Score")]
        public static void RunScoreBreakdown()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[내역] 0점 판 감점 분해");

            (int seed, int missionIndex)[] cases = { (555, 4), (555, 8), (12345, 8) };

            foreach ((int seed, int missionIndex) c in cases)
            {
                ProgressionResult r = MeasureProgression(c.seed, c.missionIndex,
                    config.RedeployRangeCells, config.IndirectWetTargetMoisture);
                Game.MissionScore s = r.score;

                report.AppendLine();
                report.AppendLine($"── 시드 {c.seed} 미션 {c.missionIndex + 1} ──");
                report.AppendLine($"  성과 합계(raw)      {s.RawScore,10:N0}");
                report.AppendLine($"    진화             {s.SuppressedPoints,10:N0}  ({s.SuppressedCells}셀)");
                report.AppendLine($"    지킨 땅          {s.ProtectedPoints,10:N0}");
                report.AppendLine($"    도달             {s.ArrivalBonus,10:N0}");
                report.AppendLine($"    통제             {s.ContainmentFractionBonus,10:N0}");
                report.AppendLine($"    수익             {s.FireRevenue,10:N0}  (통제 {s.ControlGameMinutes:F0}분 → 계수 ×{s.RevenueTimeFactor:F2})");
                report.AppendLine($"  난이도 배율         {s.Multiplier,10:F2}");
                report.AppendLine($"  감점 전 획득        {s.EarnedBeforeLosses + s.WaterCost,10:N0}");
                report.AppendLine();
                report.AppendLine($"  규모 비용(상한 전)  {s.ScaleCostBeforeCap,10:N0}");
                report.AppendLine($"    물               {s.WaterCost,10:N0}  ({s.WaterUsedLitres:N0}L)");
                report.AppendLine($"    불도저 대여       {s.DozerHireCost,10:N0}");
                report.AppendLine($"  규모 비용(상한 후)  {s.ScaleCost,10:N0}  상한개입 {s.ScaleCostCapped}");
                report.AppendLine();
                report.AppendLine($"  ★ 상한 밖 감점");
                report.AppendLine($"    순직             {s.CrewDeathPenalty,10:N0}  ({s.CrewDeaths}명 / {s.CrewTotal}명)");
                report.AppendLine($"    차량 소실         {s.TruckLossPenalty,10:N0}  ({s.TrucksLost}대)");
                report.AppendLine($"    소실(배율 밖)     {s.LostPenaltyBeforeCap,10:N0}  ({s.LostCells}셀 · 마을 제외)");
                report.AppendLine();
                report.AppendLine($"  최종               {s.Total,10:N0}");
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// 표본의 중앙값. 대형 화재는 판간 편차가 커서 단일 시드로는 비교가 안 된다.
        /// 평균을 쓰지 않는 것은 한 판이 0점으로 무너지면 평균이 통째로 끌려가기 때문이다.
        /// </summary>
        private static float Median(List<float> samples)
        {
            if (samples.Count == 0) return 0f;

            var sorted = new List<float>(samples);
            sorted.Sort();
            int mid = sorted.Count / 2;
            return sorted.Count % 2 == 1
                ? sorted[mid]
                : (sorted[mid - 1] + sorted[mid]) * 0.5f;
        }

        /// <summary>소방차들이 쓴 물의 총량(L). 적심 셀당 물을 얼마나 쓰는지 보려는 것이다.</summary>
        private static float WaterUsedBy(Units.UnitManager units)
        {
            float used = 0f;
            foreach (Units.FireTruck truck in units.Trucks) used += truck.TotalWaterUsed;
            return used;
        }

        /// <summary>판이 끝난 시점의 소방차 상태. 왜 일을 안 했는지 좁히는 용도다.</summary>
        private static string DescribeTrucks(Units.UnitManager units)
        {
            var parts = new List<string>();
            foreach (Units.FireTruck truck in units.Trucks)
            {
                if (truck.Lost) { parts.Add("소실"); continue; }

                // 목표 선택 내역까지 찍는다. 화면에 안 뜰 때 코드가 실제로 값을
                // 채우는지 여기서 먼저 갈린다.
                Sim.FireGrid.TargetPick pick = truck.LastPick;
                parts.Add(pick.candidatesTotal == 0
                    ? $"{truck.Activity}/{truck.Water:F0}L [후보 0" +
                      (pick.nearestFireDistance < float.MaxValue
                          ? $" · 불최근접 {pick.nearestFireDistance:F1}]" : " · 불 없음]")
                    : $"{truck.Activity}/{truck.Water:F0}L " +
                      $"[목표 {pick.chosen.x},{pick.chosen.y} {pick.chosenDistance:F1} · " +
                      $"자격최근접 {pick.nearestDistance:F1} · " +
                      $"불최근접 {pick.nearestFireDistance:F1} · " +
                      $"후보 {pick.candidatesInZone}/{pick.candidatesTotal}]");
            }
            return string.Join(" ", parts);
        }

        private struct ProgressionResult
        {
            public float fireScale;
            public int ignitions, suppressed, lost, firebreak, wetted;
            public string truckStates;

            /// <summary>
            /// 소방차가 처음 살수를 시작한 순간의 상태. 판 종료 시점만 찍으면 불이 이미
            /// 꺼져 후보가 0으로 나와, 목표 선택 코드가 도는지 아닌지 갈리지 않는다.
            /// </summary>
            public string firstSprayStates;
            public bool timedOut;
            public float gameMinutes;
            public float waterUsed;
            public Game.MissionScore score;
        }

        private static ProgressionResult MeasureProgression(int seed, int missionIndex,
                                                           float redeployRange, float wetTarget,
                                                           float extremeWater = -1f,
                                                           float pointsPerCell = -1f,
                                                           float contribReference = -1f,
                                                           float dangerRise = -1f,
                                                           float retreatCooldown = -1f,
                                                           int targetMode = -1,
                                                           bool seasonFleet = false)
        {
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var tune = new SerializedObject(config);
            tune.FindProperty("redeployRangeCells").floatValue = redeployRange;
            tune.FindProperty("indirectWetTargetMoisture").floatValue = wetTarget;
            if (extremeWater >= 0f)
                tune.FindProperty("suppressionWaterExtreme").floatValue = extremeWater;
            if (pointsPerCell >= 0f)
                tune.FindProperty("pointsPerSuppressedCell").floatValue = pointsPerCell;
            if (contribReference >= 0f)
                tune.FindProperty("contributionReferenceCells").floatValue = contribReference;
            if (dangerRise >= 0f)
                tune.FindProperty("unitDangerRisePerSecond").floatValue = dangerRise;
            if (retreatCooldown >= 0f)
                tune.FindProperty("retreatCooldownSeconds").floatValue = retreatCooldown;
            if (targetMode >= 0)
                tune.FindProperty("targetSelectionMode").intValue = targetMode;
            tune.ApplyModifiedPropertiesWithoutUndo();

            // 미션 번호에 맞는 편성으로 돌린다. 예전에는 미션 1~N을 이어 돌리면서
            // 편성만 미션 1에 묶여 있었다 — 시즌 진행의 요점이 "편성이 커진다"인데
            // 그게 빠져 있었다.
            //
            // 표는 벤치가 명령할 수 있는 유닛만 담는다(불도저·고정익 제외).
            // 이유는 SeasonFleet 주석에 있다.
            Game.PlayerProfile profile = null;
            if (seasonFleet)
            {
                var catalog = AssetDatabase.LoadAssetAtPath<Game.ShopCatalog>(
                    "Assets/_Project/Data/ShopCatalog.asset");
                profile = SeasonFleet.ProfileFor(catalog, missionIndex + 1);
            }

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);
            AdvanceMissionTo(mission, config, missionIndex + 1);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 60f) / toGameMin;

            // 다른 벤치와 같은 주기다 — 소방차 10게임분, 항공 5게임분.
            // 예전에는 Dispatch를 10분에 딱 한 번 부르고 470분 동안 다시 안 불렀다.
            // 그래서 진화가 0~1로 나왔고 "이길 수 없는 판"으로 읽혔다.
            float nextTruck = 0f, nextAir = 0f;
            int flank = 0;
            string firstSpray = null;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                // 살수를 시작한 첫 순간을 붙잡는다. 이때의 목표 선택 내역이 있어야
                // "코드가 도는가"와 "어느 필터가 걸렀는가"를 볼 수 있다.
                if (firstSpray == null)
                {
                    foreach (Units.FireTruck truck in units.Trucks)
                    {
                        if (truck.Lost || truck.Activity != Units.TruckActivity.Suppressing) continue;
                        firstSpray = DescribeTrucks(units);
                        break;
                    }
                }

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                // 제때 출동한 정상 플레이를 가정한다. 상점 경제는 이 판에서 나온다.
                if (mission.ElapsedGameMinutes >= nextTruck)
                {
                    nextTruck = mission.ElapsedGameMinutes + 10f;
                    Dispatch(grid, units, config);
                }

                // 관문은 파라미터가 아니라 실제 보유 대수다. 프로필로 넣은 기체를
                // 파라미터로 재던 자리에서 한 번 크게 틀린 적이 있다 —
                // 명령을 못 받은 헬기가 임차료만 내고 판을 끝냈다.
                if (units.Aircraft.Count > 0 && mission.ElapsedGameMinutes >= nextAir)
                {
                    nextAir = mission.ElapsedGameMinutes + 5f;
                    OrderHelisByPhase(grid, units, config, TrucksEngaged(units), ref flank);
                }
            }

            return new ProgressionResult
            {
                fireScale = mission.FireScale,
                ignitions = mission.IgnitionCount,
                suppressed = grid.SuppressedCount,
                lost = grid.LostCount,
                firebreak = grid.FirebreakCount,
                wetted = grid.WettedCount,
                truckStates = DescribeTrucks(units),
                firstSprayStates = firstSpray,
                timedOut = mission.Phase != Game.MissionPhase.Report,
                gameMinutes = mission.ReportGameMinutes,
                waterUsed = WaterUsedBy(units),
                score = mission.Score,
            };
        }

        // ── 난이도 분포 벤치 ───────────────────────────────────────
        /// <summary>
        /// 자연 발화 지점을 대량으로 뽑아 난이도 항목의 실제 분포를 잰다.
        /// 정규화 구간(lo~hi)은 추측이 아니라 이 백분위에서 잡아야 한다 —
        /// 예전 값(경사 /25)은 실제 지형 평균보다 낮아 항상 1.0으로 포화돼 있었다.
        ///
        ///   Unity.exe -batchmode -quit -projectPath . -executeMethod Bushfire.EditorTools.SimBench.RunDifficultyBench
        /// </summary>
        /// <remarks>
        /// 편성 — 소방차 3 · 대원 1 · 불도저 0 · 항공 <b>없음</b>. 상점 구매는 반영되지 않는다(미션 1 편성).
        /// </remarks>
        [MenuItem("Tools/ProjectBushfire/Run Difficulty Bench")]
        public static void RunDifficultyBench()
        {
            var distance = new List<float>();
            var fuel = new List<float>();
            var slope = new List<float>();
            var access = new List<float>();
            var multiplier = new List<float>();
            var rows = new List<string>
            {
                "mapSeed,distanceCells,meanFuel,meanSlopeDeg,accessCells,waterCells," +
                "distanceScore,fuelScore,slopeScore,accessScore,terrainScore,conditionScore,mult",
            };

            // 맵을 여러 개 만들어야 지형 분포가 한 맵에 갇히지 않는다.
            // 여기는 발화점을 대량으로 뽑는 통계라 점수 벤치와 시드가 같을 필요는 없다.
            foreach (int mapSeed in new[] { 12345, 20260814, 4242, 555, 31337 })
            {
                SimConfig config = BuildScoringConfig(mapSeed);
                if (config == null) return;

                var grid = NewGrid(config);
                var units = new Units.UnitManager(grid, config);
                var rng = new System.Random(mapSeed ^ 0xD1FF);

                for (int i = 0; i < 200; i++)
                {
                    if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) continue;

                    Game.MissionDifficulty d = Game.MissionDifficulty.Evaluate(
                        config, grid, units, units.Station, cell);

                    distance.Add(d.DistanceCells);
                    fuel.Add(d.MeanFuelIntensity);
                    slope.Add(d.MeanSlopeDegrees);
                    access.Add(d.AccessDistanceCells);
                    multiplier.Add(d.Multiplier);

                    rows.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0},{1:F1},{2:F3},{3:F1},{4:F0},{5:F0},{6:F3},{7:F3},{8:F3},{9:F3}," +
                        "{10:F3},{11:F3},{12:F3}",
                        mapSeed, d.DistanceCells, d.MeanFuelIntensity, d.MeanSlopeDegrees,
                        d.AccessDistanceCells, d.WaterDistanceCells, d.DistanceScore, d.FuelScore,
                        d.SlopeScore, d.AccessScore, d.TerrainScore, d.ConditionScore, d.Multiplier));
                }
            }

            var report = new StringBuilder();
            report.AppendLine($"[난이도벤치] 표본 {multiplier.Count}개");
            report.AppendLine("항목            최소    p05     p25     p50     p75     p95    최대");
            report.AppendLine(Percentiles("거리(셀)", distance));
            report.AppendLine(Percentiles("연료강도", fuel));
            report.AppendLine(Percentiles("경사(도)", slope));
            report.AppendLine(Percentiles("접근(셀)", access));
            report.AppendLine(Percentiles("배율", multiplier));

            string path = Path.Combine(Directory.GetCurrentDirectory(), "difficulty.csv");
            File.WriteAllText(path, string.Join("\n", rows));
            Debug.Log(report.ToString());
            Debug.Log($"[난이도벤치] CSV 저장: {path}");
        }

        private static string Percentiles(string label, List<float> values)
        {
            if (values.Count == 0) return $"{label,-12} (표본 없음)";

            var sorted = new List<float>(values);
            sorted.Sort();

            return string.Format(CultureInfo.InvariantCulture,
                "{0,-12} {1,7:F2} {2,7:F2} {3,7:F2} {4,7:F2} {5,7:F2} {6,7:F2} {7,7:F2}",
                label, sorted[0], At(sorted, 0.05f), At(sorted, 0.25f), At(sorted, 0.50f),
                At(sorted, 0.75f), At(sorted, 0.95f), sorted[sorted.Count - 1]);
        }

        private static float At(List<float> sorted, float fraction) =>
            sorted[Mathf.Clamp(Mathf.RoundToInt(fraction * (sorted.Count - 1)), 0, sorted.Count - 1)];

        private enum Scenario
        {
            /// <summary>발화 직후 출동. 화선이 작을 때 잡는다.</summary>
            FastContain,
            /// <summary>한참 늦게 출동. 이미 커진 불의 일부만 막는다.</summary>
            LateArrival,
            /// <summary>빠르게 출동하되 대원을 불 속으로 밀어 넣는다.</summary>
            CrewLost,
            /// <summary>불도저 1대를 사서 발화 직후 풍하 쪽에 방화선을 긋는다.</summary>
            DozerLine,
        }

        private struct ScoreResult
        {
            public bool contained;
            public float gameMinutes;
            public int suppressed, burnt, protectedCells, crewAlive, crewDead, trucksLost;
            public int dozerCells;
            public float dozerFirstCutGameMin;
            public Game.MissionScore score;
        }

        /// <summary>시나리오 하나를 끝까지 돌린다. Mission이 Report로 넘어가면 멈춘다.</summary>
        private static ScoreResult MeasureScore(Scenario scenario, int seed, float lostPenalty)
        {
            // 맵도 시드마다 바꾼다. 지형이 고정이면 지형 난이도가 상수가 되어
            // 배율이 흩어지는지 확인할 수 없다.
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return default;

            var configSo = new SerializedObject(config);
            configSo.FindProperty("lostCellPenalty").floatValue = lostPenalty;
            configSo.ApplyModifiedPropertiesWithoutUndo();

            // 불도저 시나리오만 프로필을 만들어 1대를 사 둔다. 나머지는 기존과 같은 조건.
            Game.PlayerProfile profile = null;
            if (scenario == Scenario.DozerLine)
            {
                var catalog = ScriptableObject.CreateInstance<Game.ShopCatalog>();
                profile = new Game.PlayerProfile(catalog);
                profile.Earn(1000000f);
                profile.TryBuy(Game.UpgradeKind.ExtraDozer, out _);
            }

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;

            // 시간 초과로도 끝나야 하므로 한계보다 넉넉히 잡는다.
            float maxSim = (config.MissionLimitGameHours * 60f + 60f) / toGameMin;

            // 발화를 알아채고 차를 몰고 나가는 시간. 3분은 사람이 반응할 수 없는 값이라
            // 불이 2~3셀일 때 도착해 버려 시나리오가 성립하지 않았다.
            //
            // 대원 손실은 늦은 도착과 같은 조건에서 잰다. 빠른 진압 조건은 판이 17게임분에
            // 끝나 대원이 불에 닿기도 전에 정산이 나온다. 조건을 맞춰야 '감점만큼의 차이'가
            // 그대로 읽힌다.
            float dispatchGameMin =
                scenario is Scenario.FastContain or Scenario.DozerLine ? 10f : 45f;
            bool dozerSent = false;
            float dozerFirstCut = -1f;
            bool dispatched = false;
            float nextCrewOrder = dispatchGameMin;
            float nextCrewCheck = 0f;

            // Mission은 Report로 넘어갈 때 phaseClock을 0으로 되돌린다.
            // 종료 시각은 여기서 직접 붙들어야 한다.
            float lastActiveGameMin = 0f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);
                mission.Tick(step, grid, units, units.Station);

                if (mission.Phase == Game.MissionPhase.Report) break;
                if (mission.Phase != Game.MissionPhase.Active) continue;

                lastActiveGameMin = mission.ElapsedGameMinutes;

                if (!dispatched && mission.ElapsedGameMinutes >= dispatchGameMin)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                // 불도저는 발화를 알아채는 즉시 보낸다. 느리므로 늦으면 의미가 없다.
                if (!dozerSent && units.Dozers.Count > 0 && mission.ElapsedGameMinutes >= 2f)
                {
                    dozerSent = true;
                    SendDozersDownwind(grid, units, config, mission.IgnitionCell);
                }

                if (dozerFirstCut < 0f && units.DozerCellsCut > 0)
                    dozerFirstCut = mission.ElapsedGameMinutes;

                // 위험해진 대원을 빼는 조작. 소방차는 FireTruck.Tick 안에서 위험도 50에
                // 스스로 후퇴하지만 대원에게는 그런 로직이 아예 없다 — 게임에서도 플레이어가
                // 경고를 보고 직접 뺀다. 벤치에 이게 없으면 "최악의 조작"을 가정하게 되어
                // 점수 분포가 실제보다 나쁘게 나온다.
                if (scenario != Scenario.CrewLost && mission.ElapsedGameMinutes >= nextCrewCheck)
                {
                    nextCrewCheck = mission.ElapsedGameMinutes + 1f;
                    RetreatEndangeredCrew(grid, units, config);
                }

                // 대원 손실 시나리오: 대원을 지금 타고 있는 셀로 계속 보낸다.
                // 발화점을 목표로 두면 그 자리는 이미 다 타서 안전하다 — 불이 옮겨간 뒤라
                // 대원이 아무리 걸어가도 죽지 않는다. 화선을 따라가야 위험도가 찬다.
                if (dispatched && scenario == Scenario.CrewLost &&
                    mission.ElapsedGameMinutes >= nextCrewOrder)
                {
                    nextCrewOrder = mission.ElapsedGameMinutes + 2f;

                    foreach (Units.CrewSquad crew in units.Crews)
                    {
                        if (crew.Lost) continue;
                        if (grid.TryFindSuppressibleCell(crew.Position, 400f, out Vector2Int fire))
                            crew.OrderMove(fire);
                    }
                }
            }

            return new ScoreResult
            {
                contained = mission.Contained,
                gameMinutes = lastActiveGameMin,
                suppressed = grid.SuppressedCount,
                burnt = grid.BurntCount,
                protectedCells = mission.Score.ProtectedCells,
                crewAlive = units.CrewAlive,
                crewDead = units.CrewDeaths,
                trucksLost = mission.Score.TrucksLost,
                dozerCells = units.DozerCellsCut,
                dozerFirstCutGameMin = dozerFirstCut,
                score = mission.Score,
            };
        }

        /// <summary>
        /// 점수 측정용 설정 사본. 확산 벤치와 달리 지형·바람을 실제 게임 그대로 둔다 —
        /// 점수는 실제 조건에서 나오는 값이어야 한다. 로그만 끈다.
        /// </summary>
        /// <param name="mapSeed">-1이면 애셋의 시드를 그대로 쓴다.</param>
        /// <summary>
        /// 벤치 실행 중 로그 스택 트레이스를 끈다.
        ///
        /// 유닛 위험 단계 경고 하나에 스택 트레이스 10줄이 붙는데, 후퇴 진동으로 단계
        /// 변화가 수만 번 일어나면 로그가 36MB까지 불어난다. 실측에서 15분이면 끝날
        /// 벤치가 1시간 넘게 돌았고, 시간의 대부분이 시뮬이 아니라 로그 쓰기였다.
        /// </summary>
        private static bool balanceLogged;

        /// <summary>
        /// 벤치가 실제로 쓰는 밸런스 값을 한 번 찍는다. 벤치와 게임이 다른 값으로
        /// 돌면 측정이 무의미하므로, 게임과 같은 DescribeBalance를 써서 두 로그를
        /// 눈으로 대조할 수 있게 한다.
        /// </summary>
        private static void LogBalanceOnce(SimConfig config)
        {
            if (balanceLogged || config == null) return;
            balanceLogged = true;
            Debug.Log("[벤치] 아래 값으로 측정한다. 게임 로그와 다르면 측정이 무의미하다."
                      + System.Environment.NewLine + config.DescribeBalance());
        }

        private static bool stackTraceQuieted;

        /// <summary>메인 스레드 번호. 워커에서 Debug.Log를 안 부르려고 본다.</summary>
        private static readonly int mainThreadId =
            System.Threading.Thread.CurrentThread.ManagedThreadId;

        /// <summary>
        /// 설정 머리를 <b>자동으로</b> 남긴다 — 벤치가 배선을 잊어도 붙는다. 격자를 만드는 자리(<see cref="NewGrid"/>)와
        /// 병렬 러너가 부르고, 한 번 찍은 설정은 다시 안 찍는다(다른 값이 나오면 그것만 찍는다 — 미션을 번갈아 도는 벤치가
        /// 같은 둘을 27번 찍은 적이 있다). 워커 스레드에서는 안 찍는다 —
        /// 병렬 판은 RunMissionsParallel이 메인에서 첫 config로 찍는다.
        /// 「비화 끔」 거짓 머리(2026-09-16)의 처방이다 — 사람이 기억해서 붙이는 방식은 또 낡는다. 벤치 여덟이 그렇게 낡았다.
        /// 미션 번호를 모르는 격자 전용 프로브는 0으로 부른다 — 그러면 규모·동시 발화 줄이 안 찍힌다.
        /// </summary>
        private static readonly HashSet<ScoreParts.Settings> loggedSettings = new();

        private static void LogSettingsOnce(ScoreParts.Settings applied)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != mainThreadId) return;
            if (!applied.captured) return;
            if (!loggedSettings.Add(applied)) return;
            Debug.Log("[설정 머리 — 자동] 이 아래 판에 실제로 적용된 값. 표 머리와 어긋나면 표 머리가 거짓이다\n" + DescribeSettings(applied));
        }

        /// <summary>격자를 만든다 — 그리고 그 config의 설정 머리를 한 번 남긴다. SimBench 안의 격자 생성은 전부 여기를 지난다.</summary>
        private static FireGrid NewGrid(SimConfig config, int missionNumber = 0)
        {
            LogSettingsOnce(SettingsOf(config, missionNumber));
            return new FireGrid(config);
        }

        /// <summary>
        /// 측정모드 격자(단일 연료 평지). <b>config가 뭐라 하든 비화 관문이 닫히고 경사·바람 이방성이 0이다</b>
        /// (<c>FireGrid.CacheSpotFireGate</c>의 <c>!MeasurementMode</c>). 설정 머리는 config를 읽으므로 그대로 두면
        /// 「비화 켬」이 찍힌다 — 실제와 다르다. 그래서 여기서 덮어 쓴 줄을 한 번 더 남긴다.
        /// <c>tools/check_headers.py</c>가 이 줄을 읽어 표 머리의 「비화 없음」과 댄다(2026-09-16 · Probe Fuel Neglect (pure)에서
        /// 머리 「비화 없음」 대 블록 「켬」 어긋남으로 잡았다 — 어긋난 쪽은 블록이었다).
        /// </summary>
        private static FireGrid NewMeasurementGrid(SimConfig config, int missionNumber = 0)
        {
            FireGrid grid = NewGrid(config, missionNumber);
            grid.SetMeasurementMode(true);
            Debug.Log("[설정 머리 — 자동] 측정모드 격자 — config와 무관하게 비화 관문 닫힘 · 경사 0 · 바람 이방성 0 (FireGrid.MeasurementMode)\n" +
                      "      비화                        끔   (측정모드 — config는 " + (config.SpotFireEnabled ? "켬" : "끔") + ")");
            return grid;
        }

        /// <summary>
        /// 스택 트레이스를 끈다. <b>메인 스레드에서 한 번만.</b>
        ///
        /// Application.SetStackTraceLogType은 메인 스레드 전용이라 워커에서
        /// 부르면 예외가 난다. 매번 부를 이유도 없다.
        /// </summary>
        private static void QuietLogs()
        {
            if (stackTraceQuieted) return;
            stackTraceQuieted = true;

            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);
        }

        private static SimConfig BuildScoringConfig(int mapSeed = -1)
        {
            QuietLogs();
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (source == null)
            {
                Debug.LogError($"[점수벤치] SimConfig를 찾지 못했다: {ConfigPath}");
                return null;
            }

            var config = Object.Instantiate(source);
            var so = new SerializedObject(config);
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;
            if (mapSeed >= 0) so.FindProperty("seed").intValue = mapSeed;
            so.ApplyModifiedPropertiesWithoutUndo();
            LogBalanceOnce(config);
            return config;
        }

        private static string ScenarioName(Scenario scenario) => scenario switch
        {
            Scenario.FastContain => "빠른 완전진압",
            Scenario.LateArrival => "늦은 도착·일부방어",
            Scenario.DozerLine => "불도저 방화선",
            _ => "대원 잃고 진압",
        };

        private static string FormatRow(Scenario scenario, int seed, ScoreResult r)
        {
            Game.MissionScore s = r.score;
            return string.Format(CultureInfo.InvariantCulture,
                "{0,-18} {1,8}  {2,-4} {3,6:F0} {4,5} {5,5} {6,7} {7,5} {8,5} {9,9:N0} {10,6:F2} " +
                "{11,8:N0} {12,8:N0}",
                ScenarioName(scenario), seed, r.contained ? "성공" : "실패", r.gameMinutes,
                r.suppressed, r.score.LostCells, r.protectedCells,
                $"{r.crewAlive}/{r.crewAlive + r.crewDead}", r.trucksLost,
                // LossPenalty에 이미 물 비용이 ScaleCost로 포함돼 있다. 따로 더하면 이중 계산이다.
                s.RawScore, s.Multiplier, s.LossPenalty, s.Total);
        }

        private static string FormatCsv(Scenario scenario, int seed, ScoreResult r)
        {
            Game.MissionScore s = r.score;
            return string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3:F1},{4},{5},{6},{7},{8},{9},{10:F0},{11:F0},{12:F0}," +
                "{13:F0},{14:F3},{15:F0},{16:F0},{17:F2},{18:F0},{19:F0},{20:F0},{21:F0}," +
                "{22},{23:F0},{24:F0},{25:F3},{26:F3},{27},{28:F1},{29:F0},{30:F0}",
                ScenarioName(scenario), seed, r.contained ? 1 : 0, r.gameMinutes,
                r.suppressed, r.score.LostCells, r.protectedCells, r.crewAlive, r.crewDead, r.trucksLost,
                s.SuppressedPoints, s.ProtectedPoints, s.ArrivalBonus,
                s.ContainmentFractionBonus, s.ContributionGate, s.ContributionCells,
                s.RawScore, s.Multiplier, s.WaterUsedLitres, s.WaterCost,
                s.ScaleCost, s.ScaleCostBeforeCap, s.ScaleCostCapped ? 1 : 0,
                s.CrewDeathPenalty, s.TruckLossPenalty,
                s.ContainmentRatio, s.ContainmentFactor,
                r.dozerCells, r.dozerFirstCutGameMin, s.DozerHireCost, s.Total);
        }

        /// <param name="windSpeed">
        /// <b>기본 0이다 — 무풍에서 잰다.</b> 예전에는 이것이 인자가 아니라
        /// 본문에 박혀 있어서, 이 벤치의 한계를 인용할 때 무풍이라는 전제가
        /// 안 보였다. 바람이 있으면 확산이 훨씬 빨라 한계가 앞당겨진다.
        /// </param>
        /// <param name="maxGameMin">
        /// 몇 게임분까지 지켜보나. 기본 120은 <b>출동을 늦게 잡으면 그 자체가
        /// 천장이 된다</b> — 60분에 명령하면 남는 시간이 60분뿐이라 「못 잡았다」가
        /// 「시야가 짧았다」와 구별이 안 된다. 늦은 구간을 훑을 때는 판제한과
        /// 같은 480을 준다.
        /// </param>
        private static UnitResult MeasureSuppression(float moderateMult, float tank,
                                                     float sprayDuration, float refillRate,
                                                     float arrivalGameMin,
                                                     float windSpeed = 0f,
                                                     float maxGameMin = 120f)
        {
            SimConfig config = BuildConfig(8f, 0.008f, windSpeed, 0.25f);
            if (config == null) return default;

            var so = new SerializedObject(config);
            so.FindProperty("suppressionWaterModerate").floatValue = moderateMult;
            so.FindProperty("suppressionWaterLow").floatValue = moderateMult * 0.5f;
            so.FindProperty("suppressionWaterHigh").floatValue = moderateMult * 2.5f;
            so.FindProperty("truckWaterCapacity").floatValue = tank;
            so.FindProperty("sprayDurationSeconds").floatValue = sprayDuration;
            so.FindProperty("waterPointRefillPerSecond").floatValue = refillRate;
            so.ApplyModifiedPropertiesWithoutUndo();

            var grid = NewGrid(config);
            var units = new Units.UnitManager(grid, config);

            // 소방서와 발화점을 떼어 놓아야 출동 이동 시간이 시나리오에 포함된다.
            // 붙여 두면 소방차가 불 위에서 시작해 즉시 진압으로 측정된다.
            var fire = new Vector2Int(config.GridWidth / 2 + 40, config.GridHeight / 2);
            grid.TryIgnite(fire.x, fire.y);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = maxGameMin / toGameMin;
            float arrivalSim = arrivalGameMin / toGameMin;

            bool dispatched = false;
            float containSim = -1f;

            for (float t = 0f; t < maxSim; t += step)
            {
                grid.Tick(step);
                units.Tick(step, grid);

                if (!dispatched && t >= arrivalSim)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
                }

                if (dispatched && grid.BurningCount == 0 && grid.SmoulderingCount == 0)
                {
                    containSim = t;
                    break;
                }
            }

            return new UnitResult
            {
                contained = containSim >= 0f,
                containGameMin = containSim >= 0f ? containSim * toGameMin : -1f,
                burnt = grid.BurntCount,
                suppressed = grid.SuppressedCount,
                finalBurning = grid.BurningCount,
            };
        }

        /// <summary>
        /// 플레이어 대역. 위험도가 소방차 후퇴 기준을 넘은 하차 대원을 위험 구역 밖으로 뺀다.
        ///
        /// 탑승 중인 대원은 건드리지 않는다 — 명령을 내리면 오히려 하차해서 걸어 나가고,
        /// 차는 스스로 후퇴하므로 타고 있는 편이 안전하다. 다만 차가 소실되면 탑승한 대원도
        /// 함께 잃으므로, 이 대역으로 막을 수 없는 순직 경로가 하나 남는다.
        /// </summary>
        private static void RetreatEndangeredCrew(FireGrid grid, Units.UnitManager units,
                                                  SimConfig config)
        {
            foreach (Units.CrewSquad crew in units.Crews)
            {
                if (crew.Lost || crew.IsAboard) continue;
                if (crew.Danger < config.TruckRetreatDanger) continue;

                Vector2 away = crew.Position - crew.ThreatSource;
                if (away.sqrMagnitude < 0.01f) away = Vector2.up;

                Vector2 target = crew.ThreatSource +
                                 away.normalized * (crew.ThreatRadius + config.RetreatMarginCells);

                crew.OrderMove(new Vector2Int(
                    Mathf.Clamp(Mathf.FloorToInt(target.x), 0, grid.Width - 1),
                    Mathf.Clamp(Mathf.FloorToInt(target.y), 0, grid.Height - 1)));
            }
        }

        /// <summary>
        /// 불도저를 발화점 풍하 쪽으로 보내 바람을 가로지르는 방화선을 긋게 한다.
        /// 불이 가는 길목을 미리 끊는 것이 이 유닛의 용법이다.
        /// </summary>
        private static void SendDozersDownwind(FireGrid grid, Units.UnitManager units,
                                               SimConfig config, Vector2Int ignition)
        {
            Vector2 wind = config.WindDirection.normalized;
            var across = new Vector2(-wind.y, wind.x);
            // 선분 양 끝을 각각 클램프하면 맵 밖으로 나갈 때 선이 가장자리로 눌려버린다.
            // 풍하 40셀이든 70셀이든 같은 선이 되어 배치 거리를 바꿔도 결과가 안 변했다.
            // 중심을 먼저 안쪽으로 당겨서 선 전체가 맵 안에 들어오게 한다.
            const float half = 30f;
            Vector2 centre = ignition + wind * 70f;
            centre.x = Mathf.Clamp(centre.x, half + 2f, grid.Width - half - 2f);
            centre.y = Mathf.Clamp(centre.y, half + 2f, grid.Height - half - 2f);

            for (int d = 0; d < units.Dozers.Count; d++)
            {
                Vector2 mid = centre + wind * (d * 10f);
                Vector2 from = mid - across * half;
                Vector2 to = mid + across * half;

                var line = LineCells(ToCell(from, grid), ToCell(to, grid));
                units.Dozers[d].OrderFirebreak(line);

                Debug.Log($"[불도저벤치] 발화({ignition.x},{ignition.y}) → 방화선 " +
                          $"({line[0].x},{line[0].y})~({line[^1].x},{line[^1].y}) {line.Count}셀, " +
                          $"불도저 위치 ({units.Dozers[d].Position.x:F0},{units.Dozers[d].Position.y:F0})");
            }
        }

        private static Vector2Int ToCell(Vector2 point, FireGrid grid) =>
            new Vector2Int(Mathf.Clamp((int)point.x, 0, grid.Width - 1),
                           Mathf.Clamp((int)point.y, 0, grid.Height - 1));

        /// <summary>두 셀을 잇는 직선 위의 셀 목록(브레젠험).</summary>
        private static List<Vector2Int> LineCells(Vector2Int from, Vector2Int to)
        {
            var cells = new List<Vector2Int>();
            int dx = Mathf.Abs(to.x - from.x), dy = Mathf.Abs(to.y - from.y);
            int stepX = from.x < to.x ? 1 : -1, stepY = from.y < to.y ? 1 : -1;
            int error = dx - dy, x = from.x, y = from.y;

            while (true)
            {
                cells.Add(new Vector2Int(x, y));
                if (x == to.x && y == to.y) break;
                int doubled = error * 2;
                if (doubled > -dy) { error -= dy; x += stepX; }
                if (doubled < dx) { error += dx; y += stepY; }
            }

            return cells;
        }

        /// <summary>도착 시점에 전 차량을 화선으로 보낸다. 이후는 자동 살수가 처리한다.</summary>
        /// <summary>소방차가 한 대라도 실제로 물을 대고 있는가.</summary>
        private static bool TrucksEngaged(Units.UnitManager units)
        {
            foreach (Units.FireTruck truck in units.Trucks)
                if (!truck.Lost && truck.Activity == Units.TruckActivity.Suppressing) return true;

            return false;
        }

        /// <summary>
        /// 화두(풍하 끝) 쪽을 가리키는 탐침점.
        ///
        /// 무게중심에서 바람 방향으로 멀찍이 나간 점을 잡고 거기서 가장 가까운
        /// 불을 찾으면 그게 머리다. <b>FireGrid.SpreadDirection은 쓰지 않는다</b> —
        /// 동시 발화가 여러 건이면 세 불의 평균이라 아무 데도 아닌 자리를 가리킨다.
        /// </summary>
        private static Vector2 FireHeadProbe(FireGrid grid, SimConfig config, float ahead = 60f)
        {
            Vector2 wind = config.WindDirection;
            wind = wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;

            return grid.BurningCentroid + wind * ahead;
        }

        /// <summary>
        /// 소방차를 즉시·반복해서 붙인다. 목표는 <b>제 앞의 가장 가까운 불</b>이다.
        ///
        /// 처음에는 소방차도 화두로 보냈다. 실측에서 배율 1.0 기준 소실이 3,991 →
        /// 5,637(+41%)로 <b>나빠졌고</b> 점수가 6,732 → 593으로 무너졌다. 화두는
        /// 화재가 가장 빨리 자라는 쪽이라 지상 유닛이 그대로 갇힌다 — 실제
        /// 산불 진화에서 지상 부대를 화두에 넣지 않는 이유와 같다.
        ///
        /// 그래서 화두는 헬기에게 맡기고, 소방차는 현행과 같은 목표를 쓰되
        /// <b>10분이 아니라 0분에 출발하고 10분마다 다시 붙는다</b>.
        /// 이 둘(즉시 출발 · 재배치)이 "지상 인계"의 실체다.
        /// </summary>
        private static void DispatchTrucksPersistent(FireGrid grid, Units.UnitManager units,
                                                     SimConfig config)
        {
            foreach (Units.FireTruck truck in units.Trucks)
            {
                if (truck.Lost) continue;

                // 이미 물을 대고 있으면 건드리지 않는다. 매번 다시 명령하면
                // 붙었다 떨어졌다 하며 이동만 한다.
                if (truck.Activity == Units.TruckActivity.Suppressing) continue;

                if (!grid.TryFindSuppressibleCell(BenchTargetOrigin(units, truck), 400f, out Vector2Int fire))
                    continue;

                OrderBenchTruck(grid, units, config, truck, fire);
            }
        }

        /// <summary>
        /// 벤치 소방차 출동 방식. <b>기본은 게임과 같은 ③</b>이고 ①·②는 전환 실측(세 줄 표) 전용이다.
        ///
        /// 벤치 소방차는 오래 route null 직선 · standoff 9셀 고정으로 출동했다. 게임 소방차는
        /// 도로 A* 경로 · 사람 standoff(UnitManager.StandoffFor — 2026-09-16부터 사거리 10, 그전에는
        /// 위험 반경 + 2를 3~10셀로 자른 값)다. FollowRoute가 도로 배율을
        /// 실현하게 고쳐지자(2026-09-15) 게임 출동은 −48% 빨라졌는데 벤치는 그 경로를 안 지나
        /// 「게임은 빨라지는데 벤치는 그대로」가 됐다 — 벤치가 게임을 안 재는 것이다.
        /// 셋이 한꺼번에 바뀌면 어느 것이 얼마를 움직였는지 못 가르므로 대표 벤치(Measure Evacuation)
        /// 하나를 ①→②→③으로 재고, 나머지는 ③으로 한 번만 돈다.
        /// </summary>
        public enum BenchDispatch
        {
            /// <summary>① 옛 벤치 — 직선(route null) · standoff 9.</summary>
            StraightStandoff9,
            /// <summary>② 경로만 사람 식(도로 A*) · standoff 9.</summary>
            RoadsStandoff9,
            /// <summary>③ 게임과 같다 — UnitManager.OrderTruck(도로 A* · 사람 standoff).</summary>
            RoadsHuman,
            /// <summary>진단용 — 도로 A* · standoff를 <see cref="benchFixedStandoff"/>셀로 고정. Probe Standoff Distance가 3·5·7·9·11을 훑는다.</summary>
            RoadsFixed,
        }

        public static BenchDispatch benchDispatch = BenchDispatch.RoadsHuman;
        public static float benchFixedStandoff = 9f;

        /// <summary>
        /// 진단용 — 벤치 출동 목표를 어디서 찾나. 기본은 소방차 자기 위치(게임의 자동 추격과 같은 기준).
        /// 「소방서」로 두면 소방차가 어디 있든 같은 셀을 받으므로, 서는 거리(standoff)만 바꾼 짝 비교가 된다 —
        /// 목표 선택이 원인인지 거리가 원인인지를 가르는 스위치다(Probe Standoff Pair). 게임 코드는 안 쓴다.
        /// </summary>
        public enum BenchTargetSource { Truck, Station }
        public static BenchTargetSource benchTargetSource = BenchTargetSource.Truck;

        private static Vector2 BenchTargetOrigin(Units.UnitManager units, Units.FireTruck truck) =>
            benchTargetSource == BenchTargetSource.Station ? units.Station.Center : truck.Position;

        private static void OrderBenchTruck(FireGrid grid, Units.UnitManager units, SimConfig config,
                                            Units.FireTruck truck, Vector2Int fire)
        {
            switch (benchDispatch)
            {
                case BenchDispatch.StraightStandoff9:
                    truck.OrderMove(fire, null, config.SprayRangeCells * 0.9f);
                    break;
                case BenchDispatch.RoadsStandoff9:
                    truck.OrderMove(fire, units.RouteForBench(grid, truck.CurrentCell, fire, true),
                                    config.SprayRangeCells * 0.9f);
                    break;
                case BenchDispatch.RoadsFixed:
                    truck.OrderMove(fire, units.RouteForBench(grid, truck.CurrentCell, fire, true),
                                    benchFixedStandoff);
                    break;
                default:
                    units.OrderTruckForBench(grid, truck, fire, useRoads: true);
                    break;
            }
        }

        /// <summary>
        /// 헬기를 단계에 따라 붙인다.
        ///
        /// 1단계 — 소방차가 아직 물을 못 대고 있다. 헬기가 화두를 때려 화재가
        ///          커지는 것을 늦춘다. 여기서 옆구리를 치면 머리는 계속 자란다.
        /// 2단계 — 소방차가 화두를 물었다. 헬기는 옆구리로 빠진다. 같은 곳에
        ///          겹치면 헬기 물이 이미 젖은 셀에 떨어져 값을 못 한다.
        ///
        /// 고정익은 손대지 않는다. 이 벤치에는 헬기만 띄운다.
        /// </summary>
        private static void OrderHelisByPhase(FireGrid grid, Units.UnitManager units,
                                              SimConfig config, bool trucksEngaged, ref int flank)
        {
            if (grid.BurningCount == 0) return;

            Vector2 wind = config.WindDirection;
            wind = wind.sqrMagnitude < 0.01f ? Vector2.right : wind.normalized;
            var across = new Vector2(-wind.y, wind.x);

            Vector2 head = FireHeadProbe(grid, config);
            Vector2 centre = grid.BurningCentroid;

            foreach (Units.Aircraft craft in units.Aircraft)
            {
                if (craft.Lost || craft.UsesLine) continue;
                if (craft.Activity != Units.AircraftActivity.Idle) continue;

                Vector2 probe = trucksEngaged
                    ? centre + across * (flank++ % 2 == 0 ? 25f : -25f)
                    : head;

                if (grid.TryFindSuppressibleCell(probe, 400f, out Vector2Int target))
                    craft.OrderDrop(target);
            }
        }

        private static void Dispatch(FireGrid grid, Units.UnitManager units, SimConfig config)
        {
            foreach (Units.FireTruck truck in units.Trucks)
            {
                if (!grid.TryFindSuppressibleCell(BenchTargetOrigin(units, truck), 400f, out Vector2Int fire)) continue;
                OrderBenchTruck(grid, units, config, truck, fire);
            }
        }

        /// <summary>파라미터 한 조합을 고정 조건에서 돌린다.</summary>
        private static Result Measure(float baseHeat, float dissipation, float windSpeed,
                                      float crosswind, float seconds)
        {
            SimConfig config = BuildConfig(baseHeat, dissipation, windSpeed, crosswind);
            if (config == null) return default;

            var grid = NewGrid(config);
            grid.TryIgnite(config.GridWidth / 2, config.GridHeight / 2);

            float step = config.TickInterval;
            int ticks = Mathf.CeilToInt(seconds / step);
            for (int i = 0; i < ticks; i++) grid.Tick(step);

            SampleIntensity(grid, out float mean, out float max);

            return new Result
            {
                baseHeat = baseHeat,
                dissipation = dissipation,
                windSpeed = windSpeed,
                crosswind = crosswind,
                instantSpread = grid.InstantSpreadSimPerSecond,
                macroSpread = grid.MacroSpreadSimPerSecond,
                smoothedSpread = grid.SmoothedSimSpreadRate,
                lbr = grid.LengthToBreadthRatio,
                meanIntensity = mean,
                maxIntensity = max,
                burning = grid.BurningCount,
                burnt = grid.BurntCount,
                radiusCells = Mathf.RoundToInt(grid.MaxRadiusCells),
            };
        }

        /// <summary>
        /// 측정용 설정 사본. 원본 애셋은 건드리지 않는다.
        /// 고정 조건: 비화 끔 · 평지 · 단일 연료(관목) · 도로/하천 없음 · 고정 시드.
        /// </summary>
        private static SimConfig BuildConfig(float baseHeat, float dissipation, float windSpeed,
                                             float crosswind)
        {
            var source = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            if (source == null)
            {
                Debug.LogError($"[SimBench] SimConfig를 찾지 못했다: {ConfigPath}");
                return null;
            }

            var shrub = AssetDatabase.LoadAssetAtPath<FuelType>($"{FuelDir}/Fuel_Shrub.asset");
            if (shrub == null)
            {
                Debug.LogError("[SimBench] Fuel_Shrub를 찾지 못했다.");
                return null;
            }

            var config = Object.Instantiate(source);
            var so = new SerializedObject(config);

            so.FindProperty("baseHeatTransfer").floatValue = baseHeat;
            so.FindProperty("heatDissipationRate").floatValue = dissipation;
            so.FindProperty("windSpeed").floatValue = windSpeed;
            so.FindProperty("windCrosswindMultiplier").floatValue = crosswind;

            so.FindProperty("spotFireEnabled").boolValue = false;
            so.FindProperty("slopeCoefficient").floatValue = 0f;
            so.FindProperty("elevationMaxMeters").floatValue = 0f;
            so.FindProperty("roadCount").intValue = 0;
            so.FindProperty("generateRiver").boolValue = false;
            so.FindProperty("forestFuel").objectReferenceValue = null;
            so.FindProperty("measurementFuel").objectReferenceValue = shrub;
            so.FindProperty("intensitySampleLogCount").intValue = 0;
            so.FindProperty("macroSpreadLogInterval").floatValue = 0f;

            // 단일 연료 밭. 밴드가 하나뿐이면 노이즈가 어떤 값이든 같은 연료가 나온다.
            var bands = so.FindProperty("fuelBands");
            bands.arraySize = 1;
            var band = bands.GetArrayElementAtIndex(0);
            band.FindPropertyRelative("fuel").objectReferenceValue = shrub;
            band.FindPropertyRelative("weight").floatValue = 1f;

            so.ApplyModifiedPropertiesWithoutUndo();
            return config;
        }

        private static void SampleIntensity(FireGrid grid, out float mean, out float max)
        {
            double sum = 0;
            int count = 0;
            max = 0f;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    float intensity = grid.CurrentIntensity(grid.GetCell(x, y));
                    if (intensity <= 0f) continue;

                    sum += intensity;
                    count++;
                    if (intensity > max) max = intensity;
                }
            }

            mean = count > 0 ? (float)(sum / count) : 0f;
        }

        private static void WriteCsv(List<Result> results)
        {
            var csv = new StringBuilder();
            csv.AppendLine("baseHeat,dissipation,wind,crosswind,instantSpread,macroSpread,smoothed," +
                           "lbr,meanIntensity,maxIntensity,burning,burnt,radius");

            foreach (Result r in results)
                csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4:F4},{5:F4},{6:F4},{7:F3},{8:F0},{9:F0},{10},{11},{12}",
                    r.baseHeat, r.dissipation, r.windSpeed, r.crosswind, r.instantSpread,
                    r.macroSpread, r.smoothedSpread, r.lbr, r.meanIntensity, r.maxIntensity,
                    r.burning, r.burnt, r.radiusCells));

            string path = Path.Combine(Directory.GetCurrentDirectory(), "simbench.csv");
            File.WriteAllText(path, csv.ToString());
            Debug.Log($"[SimBench] CSV 저장: {path}");
        }

        private static void LogTable(List<Result> results)
        {
            var table = new StringBuilder();
            table.AppendLine("[SimBench] 결과");
            table.AppendLine("baseHeat  diss     wind  순간확산  누적   국소   LBR    평균강도  최대강도  연소  반경");

            foreach (Result r in results)
                table.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,8}  {1,-7} {2,4}  {3,7:F3}  {4,5:F2}  {5,5:F2}  {6,5:F2}  {7,8:F0}  {8,8:F0}  {9,4}  {10,4}",
                    r.baseHeat, r.dissipation, r.windSpeed, r.instantSpread, r.macroSpread,
                    r.smoothedSpread, r.lbr, r.meanIntensity, r.maxIntensity, r.burning, r.radiusCells));

            Debug.Log(table.ToString());
        }
    }
}
