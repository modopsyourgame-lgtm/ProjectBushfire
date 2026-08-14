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
