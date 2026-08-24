using System;
using System.Collections.Generic;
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

        [MenuItem("Tools/ProjectBushfire/Validate Assets")]
        public static void Validate()
        {
            var problems = new List<string>();
            var notes = new List<string>();

            ValidateShopCatalog(problems, notes);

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
