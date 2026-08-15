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
                "trucksLost,suppressedPts,protectedPts,arrivalPts,containBonus,suppRate,potCells,raw,mult,waterL," +
                "waterCost,scaleCost,scaleCostRaw,capped,crewPenalty,truckPenalty,ratio,factor,total",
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
                             { Scenario.FastContain, Scenario.LateArrival, Scenario.CrewLost })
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
        }

        private struct ScoreResult
        {
            public bool contained;
            public float gameMinutes;
            public int suppressed, burnt, protectedCells, crewAlive, crewDead, trucksLost;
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

            var grid = new FireGrid(config);
            var units = new Units.UnitManager(grid, config);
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
            float dispatchGameMin = scenario == Scenario.FastContain ? 10f : 45f;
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
                score = mission.Score,
            };
        }

        /// <summary>
        /// 점수 측정용 설정 사본. 확산 벤치와 달리 지형·바람을 실제 게임 그대로 둔다 —
        /// 점수는 실제 조건에서 나오는 값이어야 한다. 로그만 끈다.
        /// </summary>
        /// <param name="mapSeed">-1이면 애셋의 시드를 그대로 쓴다.</param>
        private static SimConfig BuildScoringConfig(int mapSeed = -1)
        {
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
            return config;
        }

        private static string ScenarioName(Scenario scenario) => scenario switch
        {
            Scenario.FastContain => "빠른 완전진압",
            Scenario.LateArrival => "늦은 도착·일부방어",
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
                "{22},{23:F0},{24:F0},{25:F3},{26:F3},{27:F0}",
                ScenarioName(scenario), seed, r.contained ? 1 : 0, r.gameMinutes,
                r.suppressed, r.score.LostCells, r.protectedCells, r.crewAlive, r.crewDead, r.trucksLost,
                s.SuppressedPoints, s.ProtectedPoints, s.ArrivalBonus,
                s.ContainmentBonus, s.SuppressionRate, s.PotentialCells,
                s.RawScore, s.Multiplier, s.WaterUsedLitres, s.WaterCost,
                s.ScaleCost, s.ScaleCostBeforeCap, s.ScaleCostCapped ? 1 : 0,
                s.CrewDeathPenalty, s.TruckLossPenalty,
                s.ContainmentRatio, s.ContainmentFactor, s.Total);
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
