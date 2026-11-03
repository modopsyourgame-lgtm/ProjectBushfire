using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire.EditorTools
{
    public static class ShopPriceProbes
    {
        [Serializable] private sealed class Plan { public int roundingUnit, beforeTotal, afterTotal; public Row[] items; }
        [Serializable] private sealed class Row
        {
            public string name;
            public int kind, originalBase, beforeBase, maxLevel, targetSum, basePrice, afterSum;
            public float beforeGrowth, growth;
            public double root;
            public int[] prices;
        }

        public static void Run()
        {
            AssetValidator.Validate();
            var plan = JsonUtility.FromJson<Plan>(File.ReadAllText("docs/validation/M1_SHOP_PRICES.json"));
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            ShopItem[] defaults = ShopCatalog.DefaultItems();
            // M1 가격표(JSON)는 11품목에 얼어붙은 기록이다. 스쿠퍼(2026-11-03)는 그 뒤에 붙은 12번째라 표에 없고
            // 아래 CheckScooperPrice가 같은 방식으로 풀렸는지를 따로 본다.
            Require(plan.items.Length == 11 && catalog.Items.Count == 12 && plan.roundingUnit == ShopCatalog.PriceRoundingUnit, "11품목(M1 가격표) + 스쿠퍼 / 반올림 단위");
            int beforeTotal = 0, afterTotal = 0;
            foreach (Row row in plan.items)
            {
                ShopItem item = catalog.Find((UpgradeKind)row.kind);
                Require(item != null && item.maxLevel == row.maxLevel && item.basePrice == row.basePrice && item.priceGrowth == row.growth, row.name + " 애셋 값");
                ShopItem fallback = defaults.Single(i => i.kind == item.kind);
                Require(fallback.basePrice == item.basePrice && fallback.priceGrowth == item.priceGrowth, row.name + " 기본 목록 일치");
                Require(item.basePrice == (item.maxLevel >= 2 ? row.originalBase : row.beforeBase), row.name + " 첫 구매");
                int target = 0, total = 0;
                double unrounded = 0;
                for (int level = 0; level < item.maxLevel; level++)
                {
                    // Frozen pre-change rule, independently checked in Unity's float arithmetic.
                    target += Mathf.RoundToInt(row.beforeBase * Mathf.Pow(row.beforeGrowth, level));
                    unrounded += item.basePrice * Math.Pow(row.root, level);
                    int price = ShopCatalog.PriceAt(item, level);
                    Require(price == row.prices[level], row.name + " Lv" + level);
                    Require(level == 0 || price % ShopCatalog.PriceRoundingUnit == 0, row.name + " 100점 단위");
                    Require(level == 0 || price > ShopCatalog.PriceAt(item, level - 1), row.name + " 증가");
                    total += price;
                }
                Require(target == row.targetSum && total == row.afterSum, row.name + " 합계 검산");
                Require(item.maxLevel < 2 || Math.Abs(unrounded - target) < .0001, row.name + " 원래 총액으로 g 해 풀기");
                Require(Math.Abs(total - target) <= 50 * Math.Max(0, item.maxLevel - 1), row.name + " 허용 오차 상한");
                beforeTotal += target; afterTotal += total;
                Debug.Log($"[가격] {row.name} · {string.Join(" / ", row.prices)} · {target:N0}→{total:N0} ({total-target:+0;-0;0})");
            }
            Require(beforeTotal == plan.beforeTotal && afterTotal == plan.afterTotal, "전체 합계");
            Require(ShopCatalog.PriceAt(new ShopItem { basePrice = 12345, maxLevel = 1, priceGrowth = 40f }, 0) == 12345, "단일 레벨 그대로");
            Debug.Log($"[가격 프로브] 11품목 통과 · {beforeTotal:N0}→{afterTotal:N0} · 차이 {afterTotal-beforeTotal:N0} ({(afterTotal-beforeTotal)/(double)beforeTotal:P4})");

            CheckScooperPrice(catalog, defaults);
        }

        /// <summary>
        /// 스쿠퍼 가격. M1 가격표에 없는 품목이라 같은 방식으로 풀렸는지를 산술로만 본다 —
        /// 첫 구매 12,000은 사용자가 정한 값, 최대 2단계 · 연차 5 해금도 그렇다. 성장률은 2단계 품목의 옛 곡선
        /// base × 1.6^level 합에 ×14.5를 한 총액에 두 단계 합이 맞도록 풀었다(g = 14.5 × (1 + 1.6) − 1 = 36.7).
        /// 수치 전부 <b>임시</b>다(M5 밸런스에서 다시 본다) — 이 검사는 값이 맞다는 것이 아니라 정한 방식대로 풀렸다는 것만 본다.
        /// </summary>
        private static void CheckScooperPrice(ShopCatalog catalog, ShopItem[] defaults)
        {
            ShopItem item = catalog.Find(UpgradeKind.Scooper);
            Require(item != null && item.maxLevel == 2 && item.basePrice == 12000 && item.unlockYear == 5, "스쿠퍼 애셋 값(12,000 · 2단계 · 연차 5)");

            ShopItem fallback = defaults.Single(i => i.kind == UpgradeKind.Scooper);
            Require(fallback.basePrice == item.basePrice && fallback.priceGrowth == item.priceGrowth &&
                    fallback.maxLevel == item.maxLevel && fallback.unlockYear == item.unlockYear &&
                    fallback.effectPerLevel == item.effectPerLevel, "스쿠퍼 기본 목록 일치");

            int oldCurveTotal = 0;
            for (int level = 0; level < item.maxLevel; level++)
                oldCurveTotal += Mathf.RoundToInt(item.basePrice * Mathf.Pow(1.6f, level));

            int target = Mathf.RoundToInt(oldCurveTotal * 14.5f);
            int total = 0;
            var prices = new int[item.maxLevel];
            for (int level = 0; level < item.maxLevel; level++)
            {
                prices[level] = ShopCatalog.PriceAt(item, level);
                Require(level == 0 || prices[level] % ShopCatalog.PriceRoundingUnit == 0, "스쿠퍼 Lv" + level + " 100점 단위");
                Require(level == 0 || prices[level] > prices[level - 1], "스쿠퍼 Lv" + level + " 증가");
                total += prices[level];
            }

            Require(prices[0] == 12000, "스쿠퍼 첫 구매 12,000");
            Require(Math.Abs(total - target) <= 50 * Math.Max(0, item.maxLevel - 1), "스쿠퍼 합계가 옛 곡선 총액 ×14.5와 100점 단위 오차 안");
            Debug.Log($"[가격] 스쿠퍼(임시) · {string.Join(" / ", prices)} · 옛 곡선 {oldCurveTotal:N0} ×14.5 = {target:N0} → {total:N0} ({total - target:+0;-0;0})");
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("가격 검사 실패: " + detail);
        }
    }
}
