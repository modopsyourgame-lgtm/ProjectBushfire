using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Game
{
    /// <summary>상점 판매 품목. 값은 전부 ShopCatalog 애셋에서 조정한다.</summary>
    public enum UpgradeKind
    {
        /// <summary>소방차 추가 1대.</summary>
        ExtraTruck,
        /// <summary>대원 분대 추가 1개.</summary>
        ExtraCrew,
        /// <summary>불도저 추가 1대. 방화선 전용.</summary>
        ExtraDozer,
        /// <summary>물탱크 증설. 대당 용량 +N L.</summary>
        TankCapacity,
        /// <summary>살수 속도 개선. 셀당 진화 시간이 줄어든다(물 총량은 그대로).</summary>
        SprayRate,
        /// <summary>이동 속도 개선. 소방차·대원 모두.</summary>
        MoveSpeed,
        /// <summary>방화선 작업 속도 개선.</summary>
        FirebreakSpeed,
        LightHeli,
        MediumHeli,
        Seat,
        Lat,
        /// <summary>스쿠퍼 1기 — 곧은 수면을 스치며 스스로 급수해 같은 선에 되풀이해 투하한다. 연차 5 해금. 수치 임시.</summary>
        Scooper,
        /// <summary>도로변 후보지에 마련하는 차고형 소방서.</summary>
        GarageStation,
        HelipadStation,
        RunwayStation,
        /// <summary>사다리차 1대(2026-12-20) — 고층 불에서 소방력 5(일반 소방차 5대 몫 · 2026-12-23). 1대 이상 있으면 고층 건물에도 불이 난다. 가격은 소방차의 2배(임시).</summary>
        LadderTruck,
        /// <summary>급수차 1대(2026-12-23 · claude/supply-click) — 불에 안 쏘고 물만 대준다(12,000L). 가격은 소방차의 1.5배(임시).</summary>
        WaterTender,

        // ── 새 항목은 반드시 여기, 맨 끝에 붙일 것 ─────────────
        // 애셋은 이 열거형을 정수로 저장한다. 중간에 끼워 넣으면 그 뒤 품목이
        // 전부 한 칸씩 밀려 다른 것으로 읽힌다. 실제로 항공기를 가운데 넣었다가
        // 물탱크 증설이 경헬기로 읽혀 헬기 1,000대가 생기는 상태가 됐다.
        // (이 주석이 한동안 FirebreakSpeed와 LightHeli 사이에 있어 「여기」가
        //  끝이 아니었다 — 글자 그대로 따랐으면 항공기 넷이 밀렸다.)
    }

    /// <summary>품목 하나의 가격 곡선과 효과량.</summary>
    [Serializable]
    public class ShopItem
    {
        public UpgradeKind kind;

        public string displayName = "";

        [TextArea(1, 3)]
        public string description = "";

        [Tooltip("첫 구매 가격.")]
        [Min(0)]
        public int basePrice = 1000;

        [Tooltip("레벨이 오를 때마다 가격에 곱해지는 배율. 1이면 계속 같은 가격.")]
        [Min(1f)]
        public float priceGrowth = 1.6f;

        [Tooltip("최대 구매 횟수. 0이면 판매하지 않는다.")]
        [Min(0)]
        public int maxLevel = 3;

        [Tooltip("레벨 1당 효과량. 의미는 품목마다 다르다 — 대수(1), 용량(L), 배율 가산치.")]
        public float effectPerLevel = 1f;

        [Tooltip("연차 해금 게이트. PlayerProfile.CurrentYear가 이 값 미만이면 이 품목은 가격이 -1(구매 불가)이다. " +
                 "1이면(기본) 게이트가 없다 — 연차1부터 항상 살 수 있다. 2026-09-22 연차 축 이관의 1단계 —" +
                 "candidate B(6단) 경계로 값을 잡았다. 자리표시자다(GamesPerYear가 아직 자리표시자라서 정확한 " +
                 "연차 경계 자체는 재측정 뒤 다시 볼 것 — CLAUDE.md 「SeasonFleet 예산 축을 연차로」 절 참조).")]
        [Min(1)]
        public int unlockYear = 1;
    }

    /// <summary>
    /// 상점 판매 목록. 가격·효과량을 코드에서 분리한다.
    ///
    /// 첫 구매는 가격 ×14.5 이전 base, 전체 구매 예산은 당시 ×14.5 총액을 기준으로 지수 성장률을 풀었다.
    /// PriceAt 하나가 100점 단위 반올림을 소유한다. 첫 가격과 maxLevel=1은 그대로이며,
    /// 마지막 레벨에서 잔액을 보정하지 않는다(2026-10-29 사용자: 작은 총액 오차 허용).
    /// maxLevel=0인 SEAT는 판매하지 않고 기존 값을 유지한다.
    /// 예산·성장률·실제 레벨별 값은 docs/M1_PLAYTEST_FIXES.md와 검산 JSON에 있다.
    /// 애셋과 DefaultItems는 같아야 한다. 애셋은 텍스트로만 편집하며 Resave하지 않는다.
    /// </summary>
    [CreateAssetMenu(fileName = "ShopCatalog", menuName = "Bushfire/Shop Catalog")]
    public class ShopCatalog : ScriptableObject
    {
        [Tooltip("판매 목록. 배열 순서가 곧 상점에 표시되는 순서다.")]
        [SerializeField] private ShopItem[] items = DefaultItems();

        /// <summary>
        /// 코드가 아는 품목 중 애셋에 없는 것을 알린다.
        ///
        /// 애셋은 열거형을 정수로 저장하므로, 코드에 항목을 추가해도 애셋에 줄이
        /// 없으면 그 품목은 상점에 아예 안 뜬다. 항공기를 넣고도 살 수가 없었던
        /// 것이 이 경우다 — 코드는 다 돌아가는데 살 방법이 없으니 "안 만들어졌다"와
        /// 구분이 안 됐다. 조용히 비는 대신 시작할 때 한 줄 남긴다.
        /// </summary>
        public void WarnMissingItems()
        {
            var missing = new List<string>();

            foreach (UpgradeKind kind in Enum.GetValues(typeof(UpgradeKind)))
            {
                bool found = false;
                foreach (ShopItem item in Items)
                    if (item != null && item.kind == kind) { found = true; break; }

                if (!found) missing.Add(kind.ToString());
            }

            if (missing.Count == 0) return;

            Debug.LogWarning($"[상점] 애셋에 없는 품목: {string.Join(", ", missing)}. " +
                             "코드에는 있지만 상점에 안 뜨므로 살 수 없다. " +
                             "ShopCatalog.asset에 줄을 추가할 것.", this);
        }

        public IReadOnlyList<ShopItem> Items => items;

        public ShopItem Find(UpgradeKind kind)
        {
            if (items == null) return null;
            foreach (ShopItem item in items)
                if (item != null && item.kind == kind) return item;
            return null;
        }

        /// <summary>레벨 level(0부터)에서 다음 하나를 살 때의 가격.</summary>
        public static int PriceAt(ShopItem item, int level)
        {
            if (item == null) return -1;
            if (level <= 0) return item.basePrice;
            float growth = Mathf.Max(1f, item.priceGrowth);
            float raw = item.basePrice * Mathf.Pow(growth, level);
            return Mathf.RoundToInt(raw / PriceRoundingUnit) * PriceRoundingUnit;
        }

        public const int PriceRoundingUnit = 100;

        /// <summary>
        /// 기본 판매 목록. 새 애셋을 만들 때의 시작값이다.
        /// 애셋과 같은 현재 값이다. 함께 수정하고 ShopPriceProbes로 검산한다.
        /// </summary>
        public static ShopItem[] DefaultItems() => new[]
        {
            new ShopItem
            {
                kind = UpgradeKind.ExtraTruck,
                displayName = "소방차 추가",
                description = "출동 대수가 1대 늘어난다. 전선을 둘로 나눌 수 있게 되는 가장 큰 변화.",
                basePrice = 6000, priceGrowth = 8.10639286f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.ExtraCrew,
                displayName = "대원 분대 추가",
                description = "방화선을 두 곳에서 동시에 팔 수 있다. 물을 쓰지 않는 전력.",
                basePrice = 3000, priceGrowth = 8.10639286f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.ExtraDozer,
                displayName = "불도저 추가",
                description = "방화선을 대원의 10배 속도로 판다. 대신 이동이 대원보다도 느려 " +
                              "불이 닿기 한참 전에 보내야 한다. 진화는 못 하고, 놀려도 시간당 비용이 나간다.",
                basePrice = 4500, priceGrowth = 8.08972263f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.TankCapacity,
                displayName = "물탱크 증설",
                description = "소방차 1대당 탱크 용량 +1000L. 급수 왕복 횟수가 줄어든다.",
                basePrice = 1700, priceGrowth = 3.40578389f, maxLevel = 5, effectPerLevel = 1000f,
            },
            new ShopItem
            {
                kind = UpgradeKind.SprayRate,
                displayName = "살수 속도 개선",
                description = "방수 유량이 늘어 셀당 진화 시간이 줄어든다. 쓰는 물의 총량은 그대로.",
                basePrice = 2000, priceGrowth = 4.73367453f, maxLevel = 4, effectPerLevel = 0.25f,
            },
            new ShopItem
            {
                kind = UpgradeKind.MoveSpeed,
                displayName = "이동 속도 개선",
                description = "소방차와 대원 모두 빨라진다. 출동 지연과 급수 왕복이 함께 줄어든다.",
                basePrice = 1900, priceGrowth = 4.73053741f, maxLevel = 4, effectPerLevel = 0.15f,
            },
            new ShopItem
            {
                kind = UpgradeKind.FirebreakSpeed,
                displayName = "방화선 작업 속도 개선",
                description = "대원이 셀 하나를 파는 시간이 줄어든다. 앞을 막는 전술의 성패를 가른다.",
                basePrice = 1700, priceGrowth = 4.72314072f, maxLevel = 4, effectPerLevel = 0.20f,
            },
            new ShopItem
            {
                kind = UpgradeKind.LightHeli,
                displayName = "\uacbd\ud5ec\uae30",
                description = "\ubb3c 900L\ub97c \ud55c \ubc88\uc5d0 \ubd80\uc5c8\ub2e4\uac00 \uae30\uc9c0\ub85c \ub3cc\uc544\uac00 \ub2e4\uc2dc \ucc44\uc6b4\ub2e4. " +
                              "\uc9c0\ud615\uc744 \uac00\ub9ac\uc9c0 \uc54a\uc73c\ub098 \uc655\ubcf5 \ub300\uae30\uac00 \uc2e4\uc81c \uc81c\uc57d\uc774\ub2e4. \ucd9c\uaca9\ud560 \ub54c\ub9c8\ub2e4 \ube44\uc6a9\uc774 \ubd99\ub294\ub2e4.",
                basePrice = 5000, priceGrowth = 8.10639286f, maxLevel = 3, effectPerLevel = 1f,
                unlockYear = 4,   // candidate B \uc5f0\ucc284 = \ubbf8\uc1587 \uc0c1\ub2f9 \u2014 \u300c\ubbf8\uc158 7\ubd80\ud130 \ud56d\uacf5\uae30\uac00 \uac12\uc744 \ud55c\ub2e4\u300d \ubb38\ud131
            },
            new ShopItem
            {
                kind = UpgradeKind.MediumHeli,
                displayName = "\uc911\ud615 \ud5ec\uae30",
                description = "\ubb3c 3,000L. \ud55c \ubc88 \ud22c\ud558\ub85c \ub113\uc740 \uad6c\uac04\uc744 \uc801\uc2e0\ub2e4. " +
                              "\uacbd\ud5ec\uae30\ubcf4\ub2e4 \ube44\uc2f8\uace0 \ucd9c\uaca9\ub8cc\ub3c4 \ub192\ub2e4.",
                basePrice = 9000, priceGrowth = 36.7000008f, maxLevel = 2, effectPerLevel = 1f,
                unlockYear = 4,   // candidate B \uc5f0\ucc284 = \ubbf8\uc1587 \uc0c1\ub2f9 \u2014 \uac19\uc740 \ubb38\ud131
            },
            new ShopItem
            {
                kind = UpgradeKind.Seat,
                displayName = "\uace0\uc815\uc775 SEAT (\uc9c0\uc5f0\uc81c)",
                description = "\uc9c0\uc5f0\uc81c 3,000L\ub97c \uc120\uc73c\ub85c \uc0b4\ud3ec\ud574 \ubbf8\ucc29\ud654 \uc9c0\ub300\uc758 \ucc29\ud654 \uc784\uacc4\ub97c \ud06c\uac8c \uc62c\ub9b0\ub2e4. " +
                              "\ubd88\uc744 \ub044\ub294 \uac83\uc774 \uc544\ub2c8\ub77c \ud558\ub298\uc5d0\uc11c \ubc29\ud654\uc120\uc744 \uae0b\ub294 \uac83\uc774\ub2e4. \uba87 \uc2dc\uac04 \uc9c0\uc18d\ub41c\ub2e4.",
                // 2026-09-22 \uc0c1\uc810\uc5d0\uc11c \ube90\ub2e4(maxLevel 0) \u2014 \uc120 \uc815\ucc45(\ud654\ub450 \uc55e 8\uc140)\uc774 \ub450 \ubbf8\uc158 \ub2e4 \ud3c9\uade0\uc744
                // \uae4e\ub294\ub2e4\ub294 \uc2e4\uce21 \ub54c\ubb38\uc774\ub2e4. \u300c\uc9c0\uae08\uc740\u300d\uc774\uc9c0 \u300c\uc601\uc601\u300d\uc774 \uc544\ub2c8\ub2e4 \u2014 \uc120 \uc815\ucc45\uc744 \uace0\uce5c \ub4a4 \ub2e4\uc2dc \ubcfc \uac83.
                basePrice = 203000, priceGrowth = 1.7f, maxLevel = 0, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.Lat,
                displayName = "\ub300\ud615 \uacf5\uc911\uae09\uc218\uae30",
                description = "\ubb3c 15,000L\ub97c \uc120\uc73c\ub85c \uc3df\uc544 \ud654\uc120\uc744 \ud1b5\uc9f8\ub85c \uc801\uc2e0\ub2e4. " +
                              "\ud55c \ubc88\uc5d0 \ub113\uac8c \ub4e3\uc9c0\ub9cc \uae30\uc9c0 \ubcf5\uadc0\uc640 \uc7ac\uc801\uc7ac\uac00 \uae38\uc5b4 \ud310\ub2f9 \ub450\uc138 \ubc88\uc774 \ub05d\uc774\ub2e4.",
                basePrice = 15000, priceGrowth = 39.5999985f, maxLevel = 2, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.Scooper,
                displayName = "스쿠퍼 (물 퍼 오는 비행기)",
                description = "물 6,000L를 투하 선에 쏟고, 가까운 강의 곧은 구간을 낮게 스치며 스스로 다시 퍼 와서 같은 선에 되풀이해 투하한다. " +
                              "기지로 안 돌아가고, 취소하거나 판이 끝날 때까지 계속한다. " +
                              "곧게 길게 이어진 강이 없는 지도에서는 쓸 수 없다. 시간당 임차료가 든다. (수치는 임시)",
                // ★ 임시 수치 — M5 밸런스에서 다시 본다. 첫 구매 12,000과 최대 2단계, 연차 5 해금은 사용자가 정한 값이다.
                // 성장률은 M1 플레이테스트 가격표와 같은 방식으로 풀었다: 2단계 품목의 옛 곡선 base × (1 + 1.6)을 14.5배한 총액에
                // 두 단계 합이 맞도록 g = 14.5 × (1 + 1.6) − 1 = 36.7 (중형 헬기와 같은 값). 2단계 가격 = 12,000 × 36.7 = 440,400.
                basePrice = 12000, priceGrowth = 36.7000008f, maxLevel = 2, effectPerLevel = 1f,
                unlockYear = 5,
            },
            new ShopItem
            {
                kind = UpgradeKind.GarageStation,
                displayName = "차고형 소방서",
                description = "도로변 소방서를 인수하고 소방차를 배정한다. (가격 임시)",
                basePrice = 12000, priceGrowth = 1f, maxLevel = FireStation.MaxGarages, effectPerLevel = 3f,
            },
            new ShopItem
            {
                kind = UpgradeKind.HelipadStation, displayName = "헬기장",
                description = "헬기가 출격하는 기지다. (가격·수용 대수 임시)",
                basePrice = 15000, priceGrowth = 1f, maxLevel = FireStation.HelipadSiteCount, effectPerLevel = 2f,
            },
            new ShopItem
            {
                kind = UpgradeKind.RunwayStation, displayName = "활주로",
                description = "비행기가 출격하는 기지다. (가격·수용 대수 임시)",
                basePrice = 25000, priceGrowth = 1f, maxLevel = FireStation.RunwaySiteCount, effectPerLevel = 2f,
            },
            new ShopItem
            {
                kind = UpgradeKind.LadderTruck, displayName = "사다리차",
                description = "사다리를 펴서 고층 건물 불에 물을 쏜다. 고층 불에서는 일반 소방차 5대 몫의 소방력을 낸다. " +
                              "멈춘 뒤 사다리를 펴는 데 10초, 다른 곳으로 가려면 접는 데 6초가 걸린다. 1대 이상 있으면 고층 건물에도 불이 난다. (가격 · 수치 임시)",
                // ★ 임시 — 소방차 추가의 2배(첫 구매 12,000 · 같은 성장률 · 같은 최대 대수). M5에서 다시 본다.
                basePrice = 12000, priceGrowth = 8.10639286f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.WaterTender, displayName = "급수차",
                description = "물 12,000L를 싣고 다니며 물만 대준다(불에는 안 쏜다). 멈춰 선 급수차 30m 안에서 쏘는 차 3대까지 호스를 잇는다 — 사다리차가 먼저. 도로로만 다닌다. (가격 · 수치 임시)",
                // ★ 임시 — 소방차 추가의 1.5배(첫 구매 9,000 · 같은 성장률 · 최대 3대). M5에서 다시 본다.
                basePrice = 9000, priceGrowth = 8.10639286f, maxLevel = 3, effectPerLevel = 1f,
            },
        };

#if UNITY_EDITOR
        /// <summary>애셋 생성 직후 기본 목록을 채운다. 이미 있으면 건드리지 않는다.</summary>
        public void EditorFillIfEmpty()
        {
            if (items != null && items.Length > 0) return;
            items = DefaultItems();
        }
#endif
    }
}
