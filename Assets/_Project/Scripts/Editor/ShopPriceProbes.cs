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
            Require(plan.items.Length == 11 && catalog.Items.Count == 11 && plan.roundingUnit == ShopCatalog.PriceRoundingUnit, "11품목/반올림 단위");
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
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("가격 검사 실패: " + detail);
        }
    }
}
