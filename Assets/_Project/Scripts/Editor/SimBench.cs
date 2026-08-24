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
        /// 소방차를 실제로 돌려 "몇 분에 도착하면 잡히는가"를 잰다.
        /// 손계산은 진화된 셀이 화선을 줄이는 되먹임을 놓쳐서 실제와 어긋났다.
        /// </summary>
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

                var grid = new FireGrid(config);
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

            var grid = new FireGrid(config);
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

            var grid = new FireGrid(config);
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config, profile);
            var mission = new Game.Mission(config, seed);

            // 미션 카운터를 올려 후반 조건을 만든다. 소방차는 3대 그대로 —
            // 1대는 게임에 존재하지 않는 상태라 그걸로 재면 답이 틀린다.
            // 불도저가 필요해지는 지점은 '전력이 적을 때'가 아니라 '불이 커졌을 때'다.
            for (int i = 0; i < missionIndex; i++) mission.BeginNextFire();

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
        [MenuItem("Tools/ProjectBushfire/Measure Wind Diurnal")]
        public static void RunWindDiurnalBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine("[일변화] 대형 화재 5시드 · 판 제한 480분");
            report.AppendLine(probe.DescribeBalance());
            report.AppendLine();
            // ── 1부: 풍속 추이는 시드·화재와 무관하다 ────────────────
            // 미션 번호(규모)와 진폭만으로 정해지므로 시뮬을 돌릴 필요가 없다.
            // 임계도 마찬가지다 — 같은 추이에서 여러 임계를 한 번에 읽을 수 있다.
            report.AppendLine("── 이륙 가능 시간 (판 8시간 중) ──");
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
        [MenuItem("Tools/ProjectBushfire/Measure Wind Curve")]
        public static void RunWindCurveBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine("[바람곡선] 강풍 금지 임계 찾기 · 판 8시간 기준");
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < missionNumber - 1; i++) mission.BeginNextFire();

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
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft")]
        public static void RunAircraftBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[항공] 대형 화재 12시드 · 미션 11 · 판 제한 480분");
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
        [MenuItem("Tools/ProjectBushfire/Measure Aircraft (Probe)")]
        public static void RunAircraftProbe()
        {
            SimConfig config = BuildScoringConfig(LargeFireSeeds[0]);
            if (config == null) return;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed: LargeFireSeeds[0]);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();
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
        [MenuItem("Tools/ProjectBushfire/Sweep Heli Scoop Rate")]
        public static void RunScoopSweepBench()
        {
            SimConfig config = BuildScoringConfig();
            if (config == null) return;

            var report = new StringBuilder();
            report.AppendLine("[급수 스윕] 대형 화재 12시드 · 미션 11 · 판 제한 480분 · 비화 끔");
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
        [MenuItem("Tools/ProjectBushfire/Probe Heli Scoop")]
        public static void RunScoopProbe()
        {
            int seed = LargeFireSeeds[0];
            SimConfig config = BuildScoringConfig(seed);
            if (config == null) return;

            var tweak = new SerializedObject(config);
            tweak.FindProperty("spotFireEnabled").boolValue = false;
            tweak.ApplyModifiedPropertiesWithoutUndo();

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();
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
        [MenuItem("Tools/ProjectBushfire/Measure Retardant")]
        public static void RunRetardantBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine("[지연제] 대형 화재 5시드 · 미션 11 · 판 제한 480분 · SEAT 1기");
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
        [MenuItem("Tools/ProjectBushfire/Measure Retardant Belt")]
        public static void RunRetardantBeltBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine("[지연제 띠] 대형 화재 5시드 · 미션 11 · 480분 · 발화점 40셀 풍하에 띠");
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();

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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();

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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();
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
        [MenuItem("Tools/ProjectBushfire/Measure LAT")]
        public static void RunLatBench()
        {
            SimConfig probe = BuildScoringConfig();
            if (probe == null) return;

            var report = new StringBuilder();
            report.AppendLine("[LAT] 대형 화재 5시드 · 480분 · 중형 헬기 2기 동반");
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < missionNumber - 1; i++) mission.BeginNextFire();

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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < 10; i++) mission.BeginNextFire();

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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < missionIndex; i++) mission.BeginNextFire();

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

                var grid = new FireGrid(config);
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
                var grid = new FireGrid(config);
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < missionIndex; i++) mission.BeginNextFire();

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
                report.AppendLine($"  난이도 배율         {s.Multiplier,10:F2}");
                report.AppendLine($"  감점 전 획득        {s.EarnedBeforeLosses + s.WaterCost,10:N0}");
                report.AppendLine();
                report.AppendLine($"  규모 비용(상한 전)  {s.ScaleCostBeforeCap,10:N0}");
                report.AppendLine($"    물               {s.WaterCost,10:N0}  ({s.WaterUsedLitres:N0}L)");
                report.AppendLine($"    소실             {s.LostPenaltyBeforeCap,10:N0}  ({s.LostCells}셀)");
                report.AppendLine($"    불도저 대여       {s.DozerHireCost,10:N0}");
                report.AppendLine($"  규모 비용(상한 후)  {s.ScaleCost,10:N0}  상한개입 {s.ScaleCostCapped}");
                report.AppendLine();
                report.AppendLine($"  ★ 상한 밖 감점");
                report.AppendLine($"    순직             {s.CrewDeathPenalty,10:N0}  ({s.CrewDeaths}명 / {s.CrewTotal}명)");
                report.AppendLine($"    차량 소실         {s.TruckLossPenalty,10:N0}  ({s.TrucksLost}대)");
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
                                                           int targetMode = -1)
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
            var mission = new Game.Mission(config, seed);

            for (int i = 0; i < missionIndex; i++) mission.BeginNextFire();

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = (config.MissionLimitGameHours * 60f + 60f) / toGameMin;

            bool dispatched = false;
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
                if (!dispatched && mission.ElapsedGameMinutes >= 10f)
                {
                    dispatched = true;
                    Dispatch(grid, units, config);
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

                var grid = new FireGrid(config);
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

            var grid = new FireGrid(config);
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

        private static void QuietLogs()
        {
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

        private static UnitResult MeasureSuppression(float moderateMult, float tank,
                                                     float sprayDuration, float refillRate,
                                                     float arrivalGameMin)
        {
            SimConfig config = BuildConfig(8f, 0.008f, 0f, 0.25f);
            if (config == null) return default;

            var so = new SerializedObject(config);
            so.FindProperty("suppressionWaterModerate").floatValue = moderateMult;
            so.FindProperty("suppressionWaterLow").floatValue = moderateMult * 0.5f;
            so.FindProperty("suppressionWaterHigh").floatValue = moderateMult * 2.5f;
            so.FindProperty("truckWaterCapacity").floatValue = tank;
            so.FindProperty("sprayDurationSeconds").floatValue = sprayDuration;
            so.FindProperty("waterPointRefillPerSecond").floatValue = refillRate;
            so.ApplyModifiedPropertiesWithoutUndo();

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);

            // 소방서와 발화점을 떼어 놓아야 출동 이동 시간이 시나리오에 포함된다.
            // 붙여 두면 소방차가 불 위에서 시작해 즉시 진압으로 측정된다.
            var fire = new Vector2Int(config.GridWidth / 2 + 40, config.GridHeight / 2);
            grid.TryIgnite(fire.x, fire.y);

            float step = config.TickInterval;
            float toGameMin = config.FireTimeScale / 60f;
            float maxSim = 120f / toGameMin;          // 게임 120분까지만 본다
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
        private static void Dispatch(FireGrid grid, Units.UnitManager units, SimConfig config)
        {
            foreach (Units.FireTruck truck in units.Trucks)
            {
                if (!grid.TryFindSuppressibleCell(truck.Position, 400f, out Vector2Int fire)) continue;
                truck.OrderMove(fire, null, config.SprayRangeCells * 0.9f);
            }
        }

        /// <summary>파라미터 한 조합을 고정 조건에서 돌린다.</summary>
        private static Result Measure(float baseHeat, float dissipation, float windSpeed,
                                      float crosswind, float seconds)
        {
            SimConfig config = BuildConfig(baseHeat, dissipation, windSpeed, crosswind);
            if (config == null) return default;

            var grid = new FireGrid(config);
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
