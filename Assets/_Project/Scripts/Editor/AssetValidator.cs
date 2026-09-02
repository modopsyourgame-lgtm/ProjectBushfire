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
            foreach (ShopItem item in items)
            {
                if (item == null) continue;

                string name = string.IsNullOrEmpty(item.displayName)
                    ? item.kind.ToString() : item.displayName;

                if (string.IsNullOrEmpty(item.displayName))
                    problems.Add($"{item.kind}: 표시 이름이 비었다.");
                if (item.maxLevel <= 0)
                    problems.Add($"{name}: maxLevel 이 {item.maxLevel} 이라 상점에 안 뜬다.");
                if (item.basePrice <= 0)
                    problems.Add($"{name}: basePrice 가 {item.basePrice} 다.");
                if (Mathf.Approximately(item.effectPerLevel, 0f))
                    problems.Add($"{name}: effectPerLevel 이 0이라 사도 아무 일도 안 난다.");
            }
        }
    }
}
