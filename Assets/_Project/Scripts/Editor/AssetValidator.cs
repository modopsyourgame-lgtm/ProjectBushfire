using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 코드와 애셋이 어긋났는지 검사한다.
    ///
    /// 이 검사가 있는 이유는 같은 버그를 두 번 겪었기 때문이다. 항공기를 코드에
    /// 다 만들고 벤치로 다 재고 커밋까지 했는데 <c>ShopCatalog.asset</c>에 품목이
    /// 없어 살 수가 없었다. 벤치는 <c>SpawnAircraftForTest</c>로 상점을 우회하니
    /// 측정은 멀쩡히 됐고, 빌드도 통과했다.
    ///
    /// Play를 눌러야 나오는 경고로는 늦다. 애셋을 만졌으면 이걸 먼저 돌린다.
    /// 배치모드에서도 실행되므로 벤치 파이프라인 앞에 끼울 수 있다.
    /// </summary>
    public static class AssetValidator
    {
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        private const string ScriptRoot = "Assets/_Project/Scripts";

        /// <summary>
        /// 유니티 오브젝트를 만드는 이름들. 이것들이 static 초기화나 필드 초기화에
        /// 들어가면 MonoBehaviour 생성자에서 돌 수 있다.
        /// </summary>
        private static readonly string[] UnityObjectTypes =
        {
            "Mesh", "Material", "MaterialPropertyBlock", "Texture2D", "Texture3D",
            "RenderTexture", "GameObject", "ComputeBuffer", "CommandBuffer",
            "Sprite", "AnimationCurve", "Gradient",
        };

        /// <summary>
        /// 유니티 오브젝트를 static 초기화나 필드 초기화에서 만들고 있지 않은지 본다.
        ///
        /// 이걸 넣은 이유 — UnitModels에 MaterialPropertyBlock을 static readonly로
        /// 뒀다가 게임이 아예 안 떴다. FireGridRenderer가 필드 초기화에서
        /// UnitModels를 만드는데, 그 순간 UnitModels의 static 초기화가 MonoBehaviour
        /// 생성자 안에서 돌아 유니티가 막는다.
        ///
        /// <b>컴파일로는 안 걸린다. 배치모드 검사로도 안 걸렸다.</b>
        /// 벤치가 그 타입을 안전한 자리에서 먼저 건드리면 static 초기화가 거기서
        /// 끝나 버려, 정작 MonoBehaviour가 만들어질 때는 이미 초기화가 done이다.
        /// 실행 순서에 기대는 검사라 소스를 직접 읽는 편이 확실하다.
        ///
        /// 정규식을 안 쓴다. 토큰을 직접 쪼갠다 — 이 검사를 처음 쓸 때 정규식
        /// 이스케이프가 깨져(안 보이는 제어문자가 박혔다) 함정을 못 잡았고,
        /// 그건 검사기가 조용히 노는 것과 같다.
        /// </summary>
        /// <summary>
        /// 애셋에 정의된 연료가 <b>실제로 지도에 나오는가.</b>
        ///
        /// 이 검사가 있는 이유는 같은 모양의 버그를 <b>세 번째</b> 겪었기 때문이다.
        /// 앞의 둘은 상점 품목이었고(항공기·LAT), 이번은 건물 연료였다.
        /// <c>Fuel_Building</c>은 애셋에 온전히 정의돼 있고 연료 밴드에도
        /// 가중치 0.4로 올라 있었는데, 밴드가 Perlin 값을 균등분포로 가정한
        /// 누적표를 쓰는 바람에 표 끝 구간(0.96~1.00)에 배정돼 <b>40,000셀에
        /// 한 채도 안 나왔다.</b> 그래서 <c>lossPenaltyMultiplier</c> 5와
        /// 발화 수익 1,000이 한 번도 실행된 적이 없었다.
        ///
        /// <b>왜 여기에 붙였나.</b> 이 검사기가 이미 "애셋에 있는데 코드 경로가
        /// 안 닿는 것"을 잡는 관문이고, 배치모드로 돌아 벤치 앞에 끼울 수 있다.
        /// 다른 검사와 달리 <b>지도를 실제로 생성</b>해야 하는 것이 유일한 차이다.
        ///
        /// <b>여러 시드로 돌린다.</b> 한 시드에서 안 나오는 것과 어느 시드에서도
        /// 안 나오는 것은 다르다. 앞의 것은 우연이고 뒤의 것이 버그다.
        /// 전 시드에서 0일 때만 문제로 올린다.
        /// </summary>
        private static void ValidateFuelsAppear(List<string> problems, List<string> notes)
        {
            var config = AssetDatabase.LoadAssetAtPath<Sim.SimConfig>(
                "Assets/_Project/Data/SimConfig.asset");

            if (config == null)
            {
                problems.Add("SimConfig.asset을 못 찾아 연료 출현 검사를 건너뛰었다.");
                return;
            }

            // 애셋이 "이 연료를 쓴다"고 말하는 것 전부를 모은다.
            var declared = new List<Sim.FuelType>();

            void Declare(Sim.FuelType fuel)
            {
                if (fuel != null && !declared.Contains(fuel)) declared.Add(fuel);
            }

            if (config.FuelBands != null)
                foreach (Sim.FuelBand band in config.FuelBands) Declare(band.fuel);

            Declare(config.ForestFuel);
            Declare(config.LinearFeatureFuel);
            Declare(config.BuildingFuel);

            if (declared.Count == 0)
            {
                problems.Add("SimConfig에 연료가 하나도 선언돼 있지 않다.");
                return;
            }

            int[] seeds = { 555, 42, 12345 };
            var totals = new Dictionary<Sim.FuelType, int>();
            foreach (Sim.FuelType fuel in declared) totals[fuel] = 0;

            int cellsScanned = 0;

            foreach (int seed in seeds)
            {
                var probe = UnityEngine.Object.Instantiate(config);
                var so = new SerializedObject(probe);
                so.FindProperty("seed").intValue = seed;
                so.ApplyModifiedPropertiesWithoutUndo();

                var grid = new Sim.FireGrid(probe);

                for (int y = 0; y < grid.Height; y++)
                {
                    for (int x = 0; x < grid.Width; x++)
                    {
                        Sim.FuelType fuel = grid.GetCell(x, y).fuel;
                        cellsScanned++;

                        if (fuel == null || !totals.ContainsKey(fuel)) continue;
                        totals[fuel]++;
                    }
                }

                UnityEngine.Object.DestroyImmediate(probe);
            }

            var missing = new List<string>();
            var counts = new List<string>();

            foreach (Sim.FuelType fuel in declared)
            {
                int n = totals[fuel];
                counts.Add($"{fuel.DisplayName} {n * 100f / cellsScanned:F2}%");

                if (n == 0) missing.Add(fuel.DisplayName);
            }

            notes.Add($"연료 출현 검사 — 시드 {seeds.Length}개 · " +
                      $"{cellsScanned:N0}셀 · {string.Join(" / ", counts)}");

            foreach (string name in missing)
                problems.Add($"연료 \"{name}\"이(가) 애셋에 정의돼 있는데 " +
                             $"어느 시드에서도 지도에 나오지 않는다. " +
                             $"그 연료의 모든 값(감점 배수·수익·연소 시간)이 죽은 코드다.");
        }

        /// <summary>
        /// 연차 축 동시 발화 확률표(<c>yearTwoIgnitionChance</c> · <c>yearThreeIgnitionChance</c>, T3 · 2026-10-02)가
        /// <b>애셋 파일에 실제로 적혀 있는가.</b>
        ///
        /// 이 프로젝트가 반복해서 걸리는 함정의 새 각도다 — 「애셋에 없어서 코드 기본값이 적용값」. 새 직렬화 배열 필드를
        /// 코드에만 넣고 <c>SimConfig.asset</c>에 줄을 안 넣으면 유니티는 에러 없이 코드의 초기값을 읽는다. 그러면 밸런스를
        /// 애셋에서 고쳐도 안 듣거나(애셋에 줄이 없으니), 코드 초기값을 바꿔도 애셋이 나중에 줄을 얻는 순간 뒤집힌다.
        /// 그래서 <c>SerializedObject</c>가 아니라 <b>파일을 직접 읽어</b> 키와 원소 여섯 개가 있는지 본다
        /// (값의 크기는 여기서 안 정한다 — 같은 값을 두 곳에 적으면 한쪽이 낡는다). 범위(0~1)만 같이 본다.
        /// </summary>
        private static void ValidateYearIgnitionTable(List<string> problems, List<string> notes)
        {
            const string path = "Assets/_Project/Data/SimConfig.asset";
            var config = AssetDatabase.LoadAssetAtPath<Sim.SimConfig>(path);
            if (config == null)
            {
                problems.Add("SimConfig.asset을 못 찾아 동시 발화 확률표 검사를 건너뛰었다.");
                return;
            }

            string[] lines = File.ReadAllLines(path);
            var so = new SerializedObject(config);
            var shown = new List<string>();

            foreach (string key in new[] { "yearTwoIgnitionChance", "yearThreeIgnitionChance" })
            {
                int at = Array.FindIndex(lines, l => l.TrimEnd() == $"  {key}:");
                if (at < 0)
                {
                    problems.Add($"SimConfig.asset에 \"{key}\" 줄이 없다 — 코드 초기값이 조용히 적용값이 된다" +
                                 "(「애셋에 없어서 코드가 적용값」). Resave 하거나 줄을 직접 넣을 것.");
                    continue;
                }

                int count = 0;
                for (int i = at + 1; i < lines.Length && lines[i].StartsWith("  - "); i++) count++;
                if (count != 6)
                    problems.Add($"SimConfig.asset의 \"{key}\"가 원소 {count}개다 — 연차 1~6이므로 6개여야 한다.");

                SerializedProperty prop = so.FindProperty(key);
                if (prop == null || !prop.isArray)
                {
                    problems.Add($"SimConfig에 \"{key}\" 배열 필드가 없다 — 코드와 애셋이 어긋났다.");
                    continue;
                }

                var values = new List<string>();
                for (int i = 0; i < prop.arraySize; i++)
                {
                    float v = prop.GetArrayElementAtIndex(i).floatValue;
                    values.Add(v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                    if (v < 0f || v > 1f)
                        problems.Add($"\"{key}\"[{i}] = {v}는 확률이 아니다(0~1).");
                }
                shown.Add($"{key} = {{ {string.Join(", ", values)} }}");
            }

            if (shown.Count > 0)
                notes.Add("동시 발화 확률표(애셋 파일에서 직접 확인) — " + string.Join(" · ", shown));
        }

        /// <summary>
        /// 소화·재생·선회 설정의 값이 <b>애셋 파일에 실제로 적혀 있는가</b> — 위 확률표와 같은
        /// 「애셋에 없어서 코드 기본값이 적용값」 함정이다. 파일을 직접 읽어 키 줄이 있는지와 값이 말이 되는 범위인지만 본다
        /// (값의 크기를 정하지는 않는다 — 같은 값을 두 곳에 적으면 한쪽이 낡는다).
        ///   SimConfig.asset  — suppressionWaterExtreme(극한 한 칸 · 0 이하면 사다리가 무너진다) · globalSpeedMultiplier(전역 이동 배율) · playbackRate(1배속 재생 배율)
        ///   FirePalette.asset — steam · steamStrength · steamSeconds(물을 맞은 셀의 흰 증기)
        /// </summary>
        /// <summary>도시 화재의 숫자 값(SimConfig.City.cs). 필드를 더하면 여기에도 더한다.</summary>
        private static readonly string[] CityFireKeys =
        {
            "cityDowntownRadiusCells", "cityRadiusCells", "cityFlattenBlendCells", "cityBlockCells", "cityDowntownBuildingCells",
            "cityDowntownHighFraction", "citySuperTallCount", "citySuperTallRadiusCells", "cityHouseChance", "cityResidentialHighFraction",
            "cityParkBlockFraction", "cityHydrantSpacingCells",
            "buildingFireStartIntensity", "buildingFireGrowthPerGameMinute", "buildingCollapseGameMinutes", "buildingSpreadRangeCells",
            "buildingSpreadChancePerGameMinute", "buildingSpreadWindBoost", "buildingFireSummerIntervalSeconds", "buildingFireWinterIntervalSeconds", "buildingFireIntervalJitter",
            "cityTruckNextFireRadiusMeters", "buildingFireMaxBurning", "buildingFireMinGapSeconds", "buildingFireMaxPerMinute", "buildingFireAvoidRecentBlocks", "cityTruckApproachFireCells", "cityTruckLengthMeters", "cityTruckParkGapMeters", "cityCurbInsetCells", "cityTruckFollowBrakeCells",
            "firstBuildingFireGameMinutes", "firstBuildingFireMinCells", "firstBuildingFireMaxCells",
            "buildingVegetationIgniteIntensity", "buildingVegetationIgniteChancePerGameMinute",
            "truckBuildingSuppressionPerGameMinute", "aerialBuildingDropReduction",
            "hydrantConnectMeters", "hydrantRefillPerSecond", "hydrantTruckLimit", "buildingExtinguishPoints", "buildingCollapsePenalty",
            "waterSourceShowRadiusCells", "buildingBoxHeightLowMeters", "buildingBoxHeightHighMeters", "buildingBoxHeightSuperTallMeters", "buildingRubbleHeightMeters",
            "visualAnimationMaxRate", "citySprayRangeCells", "cityIndirectRangeCells", "buildingStandSpacingCells", "cityHydrantClickRadiusCells", "vehicleAccelSeconds", "vehicleCornerRadiusCells", "vehicleCornerSpeedFraction", "cityLaneOffsetCells",
            // 도시 생성기 v2(도시 다시 짓기 B1 · 2026-12-14)
            "cityV2DowntownRadiusCells", "cityV2CollectorSpacingMin", "cityV2CollectorSpacingMax", "cityV2StreetSpacingMin", "cityV2StreetSpacingMax",
            "cityV2DowntownSpacingMin", "cityV2DowntownSpacingMax", "cityV2AlleyMinBlockCells", "cityV2ParkBlockFraction", "cityV2ApartmentBlockFraction",
            "cityV2HouseGapChance", "cityV2SuperTallCount", "cityV2SuperTallRadiusCells", "cityV2IndustrialRiverCells", "cityV2GarageCount",
            "cityV2GarageMaxRoadCells", "cityV2HydrantSpacingCells", "cityV2HydrantCoverCells",
            // 사다리차 · 초고층 화재(2026-12-20)
            "highRiseMinMeters", "highRiseLadderPower", "ladderSprayMultiplier", "highRiseDecayPerGameMinute", "midRiseSuppressionFactor", "ladderWaterCapacity", "ladderDeploySeconds", "ladderStowSeconds", "ladderTruckLengthMeters", "waterTenderCapacity", "waterTenderLengthMeters", "tenderHoseMeters", "tenderHoseCount", "tenderLitresPerSecond",
            "ladderPreferWallMeters", "highRiseFireChance", "highRiseFireMaxGapSeconds", "highRiseFireMinFloor", "highRiseFireMaxFloor", "buildingFireFloorMeters", "highRiseExtinguishMultiplier", "ladderSupplyRangeMeters", "ladderSupplierSlots", "ladderTipStandoffMeters", "testFireIntensity", "riverCalmStartMetersPerPixel", "riverCalmFullMetersPerPixel", "ladderHoseClearMeters",
        };

        /// <summary>도시 v2 땅 · 도로 3D · 신호등 색(FirePalette.asset · 2026-12-14) — 줄이 빠지면 코드 초기값이 조용히 적용값이 된다.</summary>
        private static readonly string[] CityPaletteKeys =
        {
            "cityGroundSidewalk", "cityGroundLot", "cityGroundLawn", "cityGroundPark", "cityGroundIndustrial", "cityAsphalt", "cityMarkingWhite",
            "cityMarkingYellow", "citySidewalk", "cityCurb", "cityBridge", "cityRailing", "citySignalPole", "citySignalRed", "citySignalYellow",
            "citySignalGreen", "citySignalOff", "cityWalker", "cityRailGravel", "cityRailBed", "cityRailSleeper", "cityRailSteel", "cityRailRed",
            "cityStationRoof", "cityRailSlab",
        };

        /// <summary>도시 화재의 참조 값(연료 · 연료 목록) — 줄이 있는지만 본다.</summary>
        private static readonly string[] CityFireReferenceKeys = { "cityYardFuel", "buildingIgnitesFuels" };

        private static void ValidateSimulationKeys(List<string> problems, List<string> notes)
        {
            var shown = new List<string>();

            bool Read(string path, string key, out float value, bool isColor = false)
            {
                value = 0f;
                if (!File.Exists(path))
                {
                    problems.Add($"{path}을 못 찾아 소화·재생·선회 설정 검사를 건너뛰었다.");
                    return false;
                }

                string[] lines = File.ReadAllLines(path);
                int at = Array.FindIndex(lines, l => l.StartsWith($"  {key}:"));
                if (at < 0)
                {
                    problems.Add($"{Path.GetFileName(path)}에 \"{key}\" 줄이 없다 — 코드 초기값이 조용히 적용값이 된다" +
                                 "(「애셋에 없어서 코드가 적용값」). 줄을 직접 넣을 것(줄바꿈은 CRLF 그대로).");
                    return false;
                }

                string raw = lines[at].Substring(lines[at].IndexOf(':') + 1).Trim();
                if (isColor) return true;   // 색 — 줄이 있는지만 본다
                if (float.TryParse(raw, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out value) &&
                    !float.IsNaN(value) && !float.IsInfinity(value))
                    return true;

                problems.Add($"{Path.GetFileName(path)}의 {key}에 유한한 숫자가 없다.");
                return false;
            }

            const string config = "Assets/_Project/Data/SimConfig.asset";
            const string palette = "Assets/_Project/Data/FirePalette.asset";

            if (Read(config, "terrainExaggeration", out float exaggeration) &&
                !Mathf.Approximately(exaggeration, Sim.SimConfig.DefaultTerrainExaggeration))
                problems.Add($"SimConfig.asset의 지형 과장 기본값은 {Sim.SimConfig.DefaultTerrainExaggeration:F1}배여야 한다 (현재 {exaggeration:G}).");

            if (Read(config, "suppressionWaterExtreme", out float extreme))
            {
                if (extreme <= 0f)
                    problems.Add("SimConfig.asset의 suppressionWaterExtreme이 0 이하다 — 극한 한 칸이 공짜라 단계 진압 사다리가 무너진다.");
                shown.Add($"극한 한 칸 {extreme:G}");
            }

            if (Read(config, "globalSpeedMultiplier", out float speed))
            {
                if (speed < Sim.SimConfig.MinUnitSpeedScale || speed > 1f)
                    problems.Add($"SimConfig.asset의 globalSpeedMultiplier {speed:G}는 {Sim.SimConfig.MinUnitSpeedScale:G}~1 밖이다.");
                shown.Add($"전역 이동 배율 {speed:G}");
            }

            if (Read(config, "playbackRate", out float playback))
            {
                if (playback <= 0f)
                    problems.Add("SimConfig.asset의 playbackRate는 양수여야 한다.");
                shown.Add($"1배속 재생 {playback:G}시뮬초/실시간초");
            }

            if (Read(config, "fixedWingLoiterMinLoadFraction", out float minLoad))
            {
                if (minLoad < 0.01f || minLoad > 1f)
                    problems.Add("SimConfig.asset의 fixedWingLoiterMinLoadFraction은 0.01~1 범위여야 한다.");
                shown.Add($"고정익 선회 잔량 {minLoad:P0}");
            }

            if (Read(config, "fixedWingLoiterRadiusCells", out float loiterRadius))
            {
                if (loiterRadius < 1f)
                    problems.Add("SimConfig.asset의 fixedWingLoiterRadiusCells는 1 이상이어야 한다.");
                shown.Add($"선회 반경 {loiterRadius:G}셀");
            }

            // 도시 화재(2026-12-12) — 새 직렬화 필드는 애셋에 줄을 직접 넣었다. 하나라도 빠지면 코드 초기값이 조용히 적용값이 된다.
            int cityFound = 0;
            foreach (string key in CityFireKeys)
                if (Read(config, key, out float cityValue))
                {
                    cityFound++;
                    if (cityValue < 0f) problems.Add($"SimConfig.asset의 {key}가 음수다({cityValue:G}).");
                }
            foreach (string key in CityFireReferenceKeys)
                if (Read(config, key, out _, isColor: true)) cityFound++;
            shown.Add($"도시 화재 값 {cityFound}/{CityFireKeys.Length + CityFireReferenceKeys.Length}줄");

            Read(palette, "steam", out _, isColor: true);
            Read(palette, "waterSourceNearest", out _, isColor: true);
            Read(palette, "waterSourceFull", out _, isColor: true);
            foreach (string key in new[] { "buildingHouse", "buildingShop", "buildingDowntown", "buildingRubble" }) Read(palette, key, out _, isColor: true);
            foreach (string key in new[] { "buildingRoofShade", "buildingScorchShade", "buildingOccludedOpacity", "buildingHoverBrighten" }) Read(palette, key, out _);
            Read(palette, "buildingHoverOutline", out _, isColor: true);
            int cityColors = 0;
            foreach (string key in CityPaletteKeys) if (Read(palette, key, out _, isColor: true)) cityColors++;
            shown.Add($"도시 v2 색 {cityColors}/{CityPaletteKeys.Length}줄");
            Read(palette, "steamStrength", out _);
            if (Read(palette, "steamSeconds", out float steamSeconds))
                shown.Add($"증기 {steamSeconds:G}초");

            if (shown.Count > 0)
                notes.Add("소화·재생·선회 설정(애셋 파일에서 직접 확인) — " + string.Join(" · ", shown));
        }

        private static void ValidateStaticUnityObjects(List<string> problems, List<string> notes)
        {
            string[] files = Directory.GetFiles(ScriptRoot, "*.cs", SearchOption.AllDirectories);
            int scanned = 0, flagged = 0;

            foreach (string file in files)
            {
                scanned++;
                string[] lines = File.ReadAllLines(file);

                bool inStaticConstructor = false;
                int braceDepth = 0;

                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.StartsWith("//")) continue;

                    if (!inStaticConstructor && IsStaticConstructor(trimmed))
                    {
                        inStaticConstructor = true;
                        braceDepth = 0;
                    }

                    if (inStaticConstructor)
                    {
                        braceDepth += CountChar(trimmed, '{') - CountChar(trimmed, '}');
                        if (braceDepth <= 0 && trimmed.Contains("}")) inStaticConstructor = false;
                    }

                    string offender = OffendingType(trimmed, inStaticConstructor);
                    if (offender == null) continue;

                    problems.Add(
                        $"{Path.GetFileName(file)}:{i + 1} — static 초기화에서 " +
                        $"{offender}를 만든다. MonoBehaviour 생성자에서 돌면 유니티가 막는다. " +
                        "처음 쓸 때 만들도록 옮길 것.");
                    flagged++;
                }
            }

            notes.Add($"static 초기화 검사 — 스크립트 {scanned}개 · 문제 {flagged}건");
        }

        /// <summary>
        /// <c>mission.BeginNextFire()</c>를 반복해 "미션 N까지 진행"을 흉내 내는
        /// 자리가 <c>SimBench.AdvanceMissionTo</c> 하나로 모여 있는지 본다.
        /// <c>RunMissionWith</c>가 그 반복을 따로 갖고 있다가 <c>Season.Year</c>를
        /// 놓쳤던 것(2026-09-23)이 이 검사를 만든 이유다 — missionNumber를 몇으로
        /// 불러도 실제로는 전부 연차1짜리 불이 나가고 있었다. 「같은 사실을 여러
        /// 곳에 쓰면 하나만 고쳐지고 나머지가 낡는다」를 여기서도 막는다.
        ///
        /// <b>완전한 괄호 추적은 안 한다.</b> 이 파일의 메서드는 중첩이 없고 항상
        /// "private/public/internal static ... 이름(" 꼴로 시작하므로, 호출 줄에서
        /// 위로 거슬러 올라가 가장 가까운 그 꼴의 줄을 감싸는 메서드로 본다.
        /// <c>AdvanceMissionTo</c> 자신과, 옛 결함을 일부러 재현해 보이는 프로브
        /// <c>RunBenchMissionYearProbe</c>만 예외다.
        /// </summary>
        private static void ValidateBeginNextFireCentralized(List<string> problems, List<string> notes)
        {
            const string relPath = "Assets/_Project/Scripts/Editor/SimBench.cs";
            if (!File.Exists(relPath))
            {
                problems.Add($"{relPath} 를 찾지 못했다 — BeginNextFire 집중 검사를 못 했다.");
                return;
            }

            string[] lines = File.ReadAllLines(relPath);
            var methodSig = new Regex(@"^\s*(private|public|internal)\s+static\b[^;{]*\b(\w+)\s*\(");
            var allowed = new HashSet<string> { "AdvanceMissionTo", "RunBenchMissionYearProbe" };
            var stray = new List<string>();

            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].TrimStart();
                // 주석(// 또는 XML 문서 ///)이 "BeginNextFire를 부르지 말 것" 같은
                // 설명문에서 그 이름을 언급할 수 있다 — 실제 호출이 아니므로 건너뛴다.
                if (trimmed.StartsWith("//") || trimmed.StartsWith("*")) continue;
                if (!lines[i].Contains(".BeginNextFire()")) continue;

                // 문제 되는 것은 "갓 만든 Mission을 미션 N까지 감는" for 루프뿐이다.
                // 이미 도는 Mission을 한 판만 자연스럽게 넘기는 낱개 호출(예:
                // Probe Report Grace가 정산 뒤 다음 판을 흉내 낼 때)은 실제 플레이의
                // BeginNextFire 한 번과 같은 것이라 대상이 아니다 — 이 코드베이스의
                // 감는 루프는 전부 한 줄짜리 for문이므로 그 줄에 "for ("가 같이 있는지로 가른다.
                if (!lines[i].Contains("for (")) continue;

                string enclosing = "(못 찾음)";
                for (int j = i; j >= 0; j--)
                {
                    Match m = methodSig.Match(lines[j]);
                    if (m.Success) { enclosing = m.Groups[2].Value; break; }
                }

                if (!allowed.Contains(enclosing))
                    stray.Add($"{i + 1}행(메서드 {enclosing})");
            }

            if (stray.Count > 0)
                problems.Add($"SimBench.cs — BeginNextFire를 AdvanceMissionTo 밖에서 직접 부르는 자리 " +
                             $"{stray.Count}곳: {string.Join(" · ", stray)}");
            else
                notes.Add("BeginNextFire 집중 검사 — AdvanceMissionTo·RunBenchMissionYearProbe 밖에서 부르는 자리 0곳");
        }

        private static bool IsStaticConstructor(string trimmed)
        {
            if (!trimmed.StartsWith("static ")) return false;

            int open = trimmed.IndexOf('(');
            int close = trimmed.IndexOf(')');
            return open > 0 && close == open + 1;
        }

        /// <summary>
        /// 그 줄이 유니티 오브젝트를 만들고 있으면 그 타입 이름, 아니면 null.
        /// </summary>
        private static string OffendingType(string trimmed, bool inStaticConstructor)
        {
            bool staticField = trimmed.Contains(" static ") && trimmed.Contains("= new");
            if (!staticField && !inStaticConstructor) return null;

            foreach (string type in UnityObjectTypes)
            {
                // 배열은 그릇일 뿐이다. new Mesh[4]는 오브젝트를 안 만든다.
                if (trimmed.Contains("new " + type + "[")) continue;

                // "= new Mesh(" 처럼 타입을 적은 경우.
                if (trimmed.Contains("new " + type + "(")) return type;

                // "MaterialPropertyBlock Block = new();" 처럼 타입을 추론하는 경우.
                // 선언부의 마지막에서 두 번째 토큰이 타입 이름이다.
                if (!staticField) continue;

                int at = trimmed.IndexOf("= new");
                if (at <= 0) continue;

                string[] tokens = trimmed.Substring(0, at)
                    .Split(SplitChars, StringSplitOptions.RemoveEmptyEntries);

                if (tokens.Length >= 2 && tokens[tokens.Length - 2] == type) return type;
            }

            return null;
        }

        private static readonly char[] SplitChars = { ' ' };

        private static int CountChar(string text, char c)
        {
            int n = 0;
            foreach (char ch in text) if (ch == c) n++;
            return n;
        }


        [MenuItem("Tools/ProjectBushfire/Validate Assets")]
        public static void Validate()
        {
            var problems = new List<string>();
            var notes = new List<string>();

            ValidateShopCatalog(problems, notes);
            ValidateStaticUnityObjects(problems, notes);
            ValidateFuelsAppear(problems, notes);
            ValidateYearIgnitionTable(problems, notes);
            ValidateSimulationKeys(problems, notes);
            ValidateUnitModels(problems, notes);
            ValidateBeginNextFireCentralized(problems, notes);
            ValidateBuildSettings(problems, notes);
            ValidateHudGlyphs(problems, notes);

            var report = new StringBuilder();
            report.AppendLine("[검증] 코드 ↔ 애셋 일치 검사");
            foreach (string note in notes) report.AppendLine($"  · {note}");

            if (problems.Count == 0)
            {
                report.AppendLine("  ✔ 문제 없음");
                Debug.Log(report.ToString());
                return;
            }

            report.AppendLine();
            foreach (string problem in problems) report.AppendLine($"  ✘ {problem}");

            // LogError로 남겨야 배치모드 로그에서 눈에 띈다.
            Debug.LogError(report.ToString());

            // 배치모드에서는 종료 코드로도 알린다. 로그만 남기면 벤치 앞에 끼워도
            // 그냥 지나가 버린다 — 실제로 함정을 심고 확인할 때 종료 코드가 0이었다.
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }

        private const string ScenePath = "Assets/_Project/Scenes/FirePrototype.unity";

        /// <summary>
        /// 플레이어 빌드가 게임 씬으로 뜨는지, 빌드에서만 깨지는 셰이더 변종을 붙잡는 보존 재질이 올라가 있는지.
        ///
        /// <c>EditorBuildSettings</c>에 <c>SampleScene</c>만 있으면 빌드가 빈 씬을 낸다(에디터 재생은 영향이 없어 한동안 안 드러났다 —
        /// CLAUDE.md 「빌드 설정에는 이 씬이 없다」). 씬 이동(<c>SceneManager.LoadScene</c>, 「저장하고 타이틀로」)도 빌드 목록에 있어야 한다.
        /// 보존 재질은 <c>BuildTools.SetupShaderKeepers</c>가 만들고, 여기서는 파일을 직접 읽어 Preloaded Assets에 올라갔는지만 본다.
        /// </summary>
        /// <summary>
        /// 시작할 때 미리 데우는 글자 목록(<see cref="HudGlyphs"/>)이 게임 코드의 문자열을 다 담는가. 빠진 글자가 있으면 그 글자를 처음 그리는
        /// 프레임이 다시 길어진다(결과는 안 틀린다). 빌드는 스스로 다시 만들므로, 에디터 Play 쪽을 위한 확인이다.
        /// </summary>
        private static void ValidateHudGlyphs(List<string> problems, List<string> notes)
        {
            string missing = HudGlyphs.Missing();
            if (missing == null)
                problems.Add($"화면 글자 목록 {HudGlyphs.ResourcePath}이 없다 — Tools > ProjectBushfire > Update HUD Glyphs");
            else if (missing.Length > 0)
                problems.Add($"화면 글자 목록이 낡았다 — 빠진 글자 {missing.Length}개(예: {missing.Substring(0, System.Math.Min(20, missing.Length))}). Tools > ProjectBushfire > Update HUD Glyphs");
            else
                notes.Add($"화면 글자 목록 최신 — {HudGlyphs.Collect().Length}자");
        }

        private static void ValidateBuildSettings(List<string> problems, List<string> notes)
        {
            string settingsPath = Path.GetFullPath("ProjectSettings/EditorBuildSettings.asset");
            if (!File.Exists(settingsPath))
            {
                problems.Add("ProjectSettings/EditorBuildSettings.asset 를 찾지 못했다 — 빌드 목록을 검사하지 못했다.");
            }
            else
            {
                string firstEnabled = null;
                bool enabled = false;
                foreach (string raw in File.ReadLines(settingsPath))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("- enabled:")) enabled = line.EndsWith("1");
                    else if (line.StartsWith("path:") && enabled) { firstEnabled = line.Substring("path:".Length).Trim(); break; }
                }

                if (firstEnabled == ScenePath)
                    notes.Add($"빌드 목록 — 첫 활성 씬이 {ScenePath}");
                else
                    problems.Add($"빌드 목록의 첫 활성 씬이 {ScenePath}가 아니다(지금 {firstEnabled ?? "없음"}) — 플레이어가 빈 씬으로 뜬다. " +
                                 "ProjectSettings/EditorBuildSettings.asset을 고칠 것.");
            }

            string projectSettings = Path.GetFullPath("ProjectSettings/ProjectSettings.asset");
            string projectText = File.Exists(projectSettings) ? File.ReadAllText(projectSettings) : "";
            foreach (string name in new[] { "Keep_Lit_Emission_Instanced", "Keep_Lit_Transparent", "Keep_Unlit" })
            {
                string guid = AssetDatabase.AssetPathToGUID($"Assets/_Project/Art/Materials/{name}.mat");
                if (string.IsNullOrEmpty(guid))
                    problems.Add($"셰이더 보존 재질 {name} 이 없다 — Tools > ProjectBushfire > Setup Build Shader Keepers 를 돌릴 것.");
                else if (!projectText.Contains(guid))
                    problems.Add($"셰이더 보존 재질 {name} 이 Preloaded Assets(ProjectSettings.asset)에 안 올라가 있다 — 빌드에서 변종이 빠진다.");
            }
            if (problems.Count == 0 || !problems.Any(x => x.Contains("셰이더 보존")))
                notes.Add("셰이더 보존 재질 셋이 Preloaded Assets에 올라가 있다(오버레이 Unlit · _EMISSION · 인스턴싱 · 투명)");
        }

        /// <summary>
        /// 애셋 메시(소방차 BrigadeTanker_B)가 <b>실제로 그려질 수 있는 상태</b>인지.
        ///
        /// 둘을 본다.
        ///   1. 임포트 결과가 인계서 규약과 맞는가 — 경계·앞뒤·슬롯 순서·삼각형·노멀.
        ///      검사 본체는 <see cref="UnitModelImport.CheckTruckModel"/>이고 프로브와 같은 것이다.
        ///   2. <b>씬의 FireGridRenderer에 메시가 꽂혀 있는가.</b> 안 꽂혀 있으면 게임은
        ///      옛 상자 메시로 그리고 경고 한 줄만 남긴다 — 경고는 로그를 안 보는 날
        ///      놓친다. 이 프로젝트가 「조용히 다른 것이 돌아가는」 상태로 여러 번
        ///      당했으므로, 씬 파일을 직접 읽어 참조가 그 OBJ의 guid를 가리키는지 본다.
        ///      씬을 열지 않고 YAML을 문자열로 읽는다 — 검증기가 씬을 열면 지금 열려
        ///      있는 씬을 밀어낸다.
        /// </summary>
        private static void ValidateUnitModels(List<string> problems, List<string> notes)
        {
            var detail = new StringBuilder();
            List<string> modelProblems = UnitModelImport.CheckTruckModel(detail);

            foreach (string problem in modelProblems)
                problems.Add($"소방차 메시: {problem}");

            Mesh mesh = UnitModelImport.LoadTruckMesh();
            notes.Add(mesh != null
                ? $"소방차 메시 {UnitModelImport.TruckModelPath} — 삼각형 {mesh.triangles.Length / 3} · " +
                  $"서브메시 {mesh.subMeshCount} · 규약 문제 {modelProblems.Count}건"
                : $"소방차 메시 {UnitModelImport.TruckModelPath} — 못 읽었다");

            // 소방서 건물 메시. 같은 규약과 씬 참조 검사를 지난다.
            var stationDetail = new StringBuilder();
            List<string> stationProblems = UnitModelImport.CheckStationModel(stationDetail);
            foreach (string problem in stationProblems)
                problems.Add($"소방서 메시: {problem}");

            Mesh stationMesh = UnitModelImport.LoadStationMesh();
            notes.Add(stationMesh != null
                ? $"소방서 메시 {UnitModelImport.StationModelPath} — 삼각형 {stationMesh.triangles.Length / 3} · " +
                  $"서브메시 {stationMesh.subMeshCount} · 규약 문제 {stationProblems.Count}건"
                : $"소방서 메시 {UnitModelImport.StationModelPath} — 못 읽었다");

            // 스쿠퍼 메시. 같은 규약 검사에 열린 모서리 0까지 본다(24개 부품이 전부 닫힌 셸이다).
            var scooperDetail = new StringBuilder();
            List<string> scooperProblems = UnitModelImport.CheckScooperModel(scooperDetail);
            foreach (string problem in scooperProblems)
                problems.Add($"스쿠퍼 메시: {problem}");

            Mesh scooperMesh = UnitModelImport.LoadScooperMesh();
            notes.Add(scooperMesh != null
                ? $"스쿠퍼 메시 {UnitModelImport.ScooperModelPath} — 삼각형 {scooperMesh.triangles.Length / 3} · " +
                  $"서브메시 {scooperMesh.subMeshCount} · 규약 문제 {scooperProblems.Count}건"
                : $"스쿠퍼 메시 {UnitModelImport.ScooperModelPath} — 못 읽었다");

            // ── 씬 참조 ──
            string fullScenePath = Path.GetFullPath(ScenePath);

            if (!File.Exists(fullScenePath))
            {
                problems.Add($"{ScenePath} 가 없다 — Setup Prototype Scene을 돌릴 것.");
                return;
            }

            CheckSceneMeshReference(fullScenePath, "fireTruckMesh", UnitModelImport.TruckModelPath, mesh,
                                    "소방차", "옛 상자 메시", problems, notes);
            CheckSceneMeshReference(fullScenePath, "scooperMesh", UnitModelImport.ScooperModelPath, scooperMesh,
                                    "스쿠퍼", "임시 상자", problems, notes);
            CheckSceneMeshReference(fullScenePath, "garageStationMesh", UnitModelImport.StationModelPath, stationMesh,
                                    "소방서", "지도 테두리", problems, notes);
        }

        /// <summary>
        /// 씬 YAML에서 FireGridRenderer 블록의 <paramref name="field"/> 줄이 그 OBJ의 guid <b>와 그 안의 메시 fileID</b>를
        /// 가리키는지 본다. 다른 컴포넌트에 같은 guid가 있어도(없어야 하지만) 그것으로 통과시키지 않는다.
        /// 소방차와 스쿠퍼가 같은 검사를 지난다 — 「조용히 대체품으로 돌아간」 상태를 두 겹으로 막는 두 번째 겹이다.
        ///
        /// guid만 맞고 fileID가 틀린 줄(손으로 고치다 틀린 경우)은 유니티가 참조를 못 찾아 null로 읽는다 — 줄은 있고 guid도
        /// 맞는데 게임은 대체품으로 그린다. 그래서 fileID까지 본다.
        /// </summary>
        private static void CheckSceneMeshReference(string fullScenePath, string field, string modelPath, Mesh mesh,
                                                    string label, string fallbackName,
                                                    List<string> problems, List<string> notes)
        {
            string guid = AssetDatabase.AssetPathToGUID(modelPath);

            // 메시의 지역 fileID. 못 읽으면(메시가 없다는 문제는 위에서 이미 올렸다) guid만 본다.
            string fileIdText = null;
            if (mesh != null &&
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string meshGuid, out long localId) &&
                meshGuid == guid)
                fileIdText = "fileID: " + localId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",";

            bool inRenderer = false, wired = false, fieldSeen = false;
            foreach (string line in File.ReadLines(fullScenePath))
            {
                if (line.StartsWith("--- !u!")) inRenderer = false;
                if (line.Contains("m_EditorClassIdentifier:") && line.Contains("Bushfire.Render.FireGridRenderer"))
                    inRenderer = true;
                if (!inRenderer || !line.TrimStart().StartsWith(field + ":")) continue;

                fieldSeen = true;
                wired = !string.IsNullOrEmpty(guid) && line.Contains(guid) &&
                        (fileIdText == null || line.Contains(fileIdText));
                break;
            }

            if (wired)
                notes.Add($"씬 FirePrototype.unity — FireGridRenderer.{field}가 그 OBJ를 가리킨다");
            else if (!fieldSeen)
                problems.Add($"씬의 FireGridRenderer에 {field} 줄이 없다 — 게임이 {fallbackName}로 {label}를 그린다. " +
                             "Tools > ProjectBushfire > Wire Unit Meshes를 돌릴 것.");
            else
                problems.Add($"씬의 FireGridRenderer.{field}가 비었거나 다른 애셋을 가리킨다 — " +
                             $"게임이 {fallbackName}로 {label}를 그린다. Wire Unit Meshes를 돌릴 것.");
        }

        private static void ValidateShopCatalog(List<string> problems, List<string> notes)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            if (catalog == null)
            {
                problems.Add($"{ShopPath} 를 찾지 못했다.");
                return;
            }

            IReadOnlyList<ShopItem> items = catalog.Items;
            notes.Add($"ShopCatalog.asset 품목 {items.Count}개");

            // ── DefaultItems() 배열 순서가 kind 순서와 같은지 ───────
            // Unity가 애셋에서 이 배열을 역직렬화할 때, 애셋 파일에 명시 안 된
            // 필드는 "인덱스가 같은 기존 배열 원소"(= 이 필드 이니셜라이저가 만든
            // DefaultItems() 배열)의 값을 그대로 물려받는다. 순서가 kind와 어긋나면
            // 엉뚱한 값이 새어 들어간다 — 실제로 물탱크·살수가 경헬·중형의
            // unlockYear=4를 물려받은 적이 있다(2026-09-28). 애셋에 필드를 전부
            // 명시하면 지금은 안전하지만, 새 필드를 추가하며 그 명시를 빠뜨리면
            // 같은 사고가 재현된다 — 그러니 순서 자체를 계속 검사한다.
            ShopItem[] defaults = ShopCatalog.DefaultItems();
            for (int i = 0; i < defaults.Length; i++)
            {
                if ((int)defaults[i].kind != i)
                    problems.Add($"ShopCatalog.DefaultItems()[{i}] 의 kind가 {defaults[i].kind}" +
                                 $"({(int)defaults[i].kind})다 — 배열 순서가 kind 값 순이 아니다. " +
                                 "애셋에 명시 안 된 필드가 엉뚱한 품목의 값을 물려받을 수 있다.");
            }

            // ── 열거형에 있는데 애셋에 없는 품목 ────────────────────
            // 코드에만 있으면 상점에 아예 안 떠서 "만들었는데 쓸 수가 없는" 상태가 된다.
            var kinds = (UpgradeKind[])Enum.GetValues(typeof(UpgradeKind));
            var present = new HashSet<UpgradeKind>();
            var duplicates = new List<UpgradeKind>();

            foreach (ShopItem item in items)
            {
                if (item == null) { problems.Add("애셋에 빈 품목(null)이 있다."); continue; }
                if (!present.Add(item.kind)) duplicates.Add(item.kind);
            }

            foreach (UpgradeKind kind in kinds)
                if (!present.Contains(kind))
                    problems.Add($"UpgradeKind.{kind} 가 애셋에 없다 — 상점에 안 뜨므로 살 수 없다.");

            foreach (UpgradeKind kind in duplicates.Distinct())
                problems.Add($"UpgradeKind.{kind} 가 애셋에 두 번 이상 있다 — 앞의 것만 쓰인다.");

            // ── 애셋에 있는데 열거형 범위를 벗어난 정수 ──────────────
            // 열거형 중간에 항목을 끼워 넣으면 이렇게 된다. 실제로 물탱크 증설이
            // 경헬기로 읽혀 헬기 1,000대가 생긴 적이 있다.
            foreach (ShopItem item in items)
            {
                if (item == null) continue;
                if (!Enum.IsDefined(typeof(UpgradeKind), item.kind))
                    problems.Add($"애셋 품목 \"{item.displayName}\" 의 kind({(int)item.kind})가 " +
                                 "열거형 범위를 벗어난다.");
            }

            // ── 항공기는 전부 살 수 있어야 한다 ─────────────────────
            // 두 번 걸린 함정이라 따로 본다. AircraftKind와 UpgradeKind는 이름을
            // 맞춰 두었으므로 이름으로 짝을 찾는다.
            foreach (AircraftKind craft in (AircraftKind[])Enum.GetValues(typeof(AircraftKind)))
            {
                if (!Enum.TryParse(craft.ToString(), out UpgradeKind kind))
                {
                    problems.Add($"AircraftKind.{craft} 에 대응하는 UpgradeKind 가 없다 — " +
                                 "상점에 올릴 수 없다.");
                    continue;
                }

                if (!present.Contains(kind))
                    problems.Add($"항공기 {craft} 를 상점에서 살 수 없다 " +
                                 $"(UpgradeKind.{kind} 품목이 애셋에 없다).");
            }

            // ── 값 자체가 말이 되는지 ───────────────────────────────
            // maxLevel <= 0은 실수(0이 될 리 없는데 0)와 의도(SEAT처럼 일부러
            // 상점에서 뺀 것)를 구별 못 한다. 그래서 ✘로 찍지 않는다 — 예외를
            // 검증기에 박으면 "같은 사실 두 곳"이 되므로, 대신 그런 품목을
            // 전부 목록으로 낸다. 실수든 의도든 목록에 뜨므로 눈에는 보이고,
            // 조용히 사라진 품목도 안 놓친다. 실수인지 의도인지는 사람이 이름을
            // 보고 판단한다.
            var removedFromShop = new List<string>();

            foreach (ShopItem item in items)
            {
                if (item == null) continue;

                string name = string.IsNullOrEmpty(item.displayName)
                    ? item.kind.ToString() : item.displayName;

                if (string.IsNullOrEmpty(item.displayName))
                    problems.Add($"{item.kind}: 표시 이름이 비었다.");
                if (item.maxLevel <= 0)
                    removedFromShop.Add(name);
                if (item.basePrice <= 0)
                    problems.Add($"{name}: basePrice 가 {item.basePrice} 다.");
                if (Mathf.Approximately(item.effectPerLevel, 0f))
                    problems.Add($"{name}: effectPerLevel 이 0이라 사도 아무 일도 안 난다.");
            }

            if (removedFromShop.Count > 0)
                notes.Add($"상점에서 뺀 품목(maxLevel 0이라 안 뜬다): {string.Join(", ", removedFromShop)}");
        }
    }
}
