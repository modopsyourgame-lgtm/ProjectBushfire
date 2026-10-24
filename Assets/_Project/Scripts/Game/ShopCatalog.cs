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

        // ── 새 항목은 반드시 여기, 끝(Lat 뒤)에 붙일 것 ─────────────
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
    /// <b>가격 ×14.5 (2026-10-05 · 웹 클로드 보고 8 결정 Q2 (가) — 가격 전체 인상).</b> 아래 옛 기준
    /// (소방차 6,000점 = 판당 획득 약 1,520 기준)은 낡았다 — 점수식이 바뀌어(수익 × 시간 계수 · 수익 배율 6 · 난이도 배율)
    /// 게임 지도에서 판당 획득이 16~26천이고 한 해에 판이 15~62판이라, 연차1 한 해 총액(≈102만)만으로
    /// 연차1~3 해금 풀(185,912)의 5.5배를 번다. 가격을 올리고 점수는 그대로 둔다 — 수익 배율을 내리면 물값 ·
    /// 임차료 · 감점의 비중이 커져 음수 판이 늘기 때문이다. 배수는 「한 해 예산이 그 해 열린 품목 총액과 같은 자릿수」라는
    /// 원칙에서 나왔다: 연차1~3 누계 예산(≈270만) ÷ 연차1~3 해금 풀 ≈ 14.5배 — ×5.5면 연차1 한 해로 1~3년치를 다 사서 돈이
    /// 다시 뜻을 잃는다. 각 basePrice는 6000 → 87,000처럼 ×14.5에 가장 가까운 <b>500 단위</b>로 반올림했다(실효 배수 14.47).
    /// priceGrowth · maxLevel · unlockYear는 안 건드렸다. 값의 근거와 연차별 예산/풀 표는 CLAUDE.md 「가격 ×14.5」.
    ///
    /// <b>⚠ 다시 내릴 자리 — (다) 돈 쓸 곳 늘림.</b> 소방서 다중 기지(미구현)가 들어오면 그것이 돈의 주된 지출처가 된다.
    /// 그때 이 가격을 다시 내린다(웹 클로드 결정). 그 전에 가격을 만지면 이 결정과 어긋난다 — 먼저 CLAUDE.md 「가격 ×14.5」를 볼 것.
    ///
    /// 옛 기준(×1 · 2026-09 이전): 화재 3~5판을 잘 처리하면 소방차 1대를 살 수 있는 정도 — 소방차 6,000점 =
    /// 진행 벤치 실측 중앙값 기준 약 4판("초반에는 못 사고 후반에 살 수 있다"). 나머지 품목은 그 비율에 맞췄다.
    ///
    /// 밸런스가 바뀌면 벤치를 다시 돌리고 basePrice만 고칠 것 — 코드는 안 건드려도 된다.
    /// 애셋(ShopCatalog.asset)과 아래 DefaultItems()는 <b>같은 값이어야 한다</b> — CreateInstance로 상점을 만드는 벤치는 코드
    /// 기본 목록을 쓴다(「테스트 훅이 우회하는 경로」 표).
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
            float growth = Mathf.Max(1f, item.priceGrowth);
            return Mathf.RoundToInt(item.basePrice * Mathf.Pow(growth, Mathf.Max(0, level)));
        }

        /// <summary>
        /// 기본 판매 목록. 새 애셋을 만들 때의 시작값이다.
        /// 여기 숫자는 어디까지나 출발점 — 실측 후 애셋에서 조정한다.
        /// </summary>
        public static ShopItem[] DefaultItems() => new[]
        {
            new ShopItem
            {
                kind = UpgradeKind.ExtraTruck,
                displayName = "소방차 추가",
                description = "출동 대수가 1대 늘어난다. 전선을 둘로 나눌 수 있게 되는 가장 큰 변화.",
                basePrice = 87000, priceGrowth = 1.6f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.ExtraCrew,
                displayName = "대원 분대 추가",
                description = "방화선을 두 곳에서 동시에 팔 수 있다. 물을 쓰지 않는 전력.",
                basePrice = 43500, priceGrowth = 1.6f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.ExtraDozer,
                displayName = "불도저 추가",
                description = "방화선을 대원의 10배 속도로 판다. 대신 이동이 대원보다도 느려 " +
                              "불이 닿기 한참 전에 보내야 한다. 진화는 못 하고, 놀려도 시간당 비용이 나간다.",
                basePrice = 65000, priceGrowth = 1.6f, maxLevel = 3, effectPerLevel = 1f,
            },
            new ShopItem
            {
                kind = UpgradeKind.TankCapacity,
                displayName = "물탱크 증설",
                description = "소방차 1대당 탱크 용량 +1000L. 급수 왕복 횟수가 줄어든다.",
                basePrice = 24500, priceGrowth = 1.5f, maxLevel = 5, effectPerLevel = 1000f,
            },
            new ShopItem
            {
                kind = UpgradeKind.SprayRate,
                displayName = "살수 속도 개선",
                description = "방수 유량이 늘어 셀당 진화 시간이 줄어든다. 쓰는 물의 총량은 그대로.",
                basePrice = 29000, priceGrowth = 1.6f, maxLevel = 4, effectPerLevel = 0.25f,
            },
            new ShopItem
            {
                kind = UpgradeKind.MoveSpeed,
                displayName = "이동 속도 개선",
                description = "소방차와 대원 모두 빨라진다. 출동 지연과 급수 왕복이 함께 줄어든다.",
                basePrice = 27500, priceGrowth = 1.6f, maxLevel = 4, effectPerLevel = 0.15f,
            },
            new ShopItem
            {
                kind = UpgradeKind.FirebreakSpeed,
                displayName = "방화선 작업 속도 개선",
                description = "대원이 셀 하나를 파는 시간이 줄어든다. 앞을 막는 전술의 성패를 가른다.",
                basePrice = 24500, priceGrowth = 1.6f, maxLevel = 4, effectPerLevel = 0.20f,
            },
            new ShopItem
            {
                kind = UpgradeKind.LightHeli,
                displayName = "\uacbd\ud5ec\uae30",
                description = "\ubb3c 900L\ub97c \ud55c \ubc88\uc5d0 \ubd80\uc5c8\ub2e4\uac00 \uae30\uc9c0\ub85c \ub3cc\uc544\uac00 \ub2e4\uc2dc \ucc44\uc6b4\ub2e4. " +
                              "\uc9c0\ud615\uc744 \uac00\ub9ac\uc9c0 \uc54a\uc73c\ub098 \uc655\ubcf5 \ub300\uae30\uac00 \uc2e4\uc81c \uc81c\uc57d\uc774\ub2e4. \ucd9c\uaca9\ud560 \ub54c\ub9c8\ub2e4 \ube44\uc6a9\uc774 \ubd99\ub294\ub2e4.",
                basePrice = 72500, priceGrowth = 1.6f, maxLevel = 3, effectPerLevel = 1f,
                unlockYear = 4,   // candidate B \uc5f0\ucc284 = \ubbf8\uc1587 \uc0c1\ub2f9 \u2014 \u300c\ubbf8\uc158 7\ubd80\ud130 \ud56d\uacf5\uae30\uac00 \uac12\uc744 \ud55c\ub2e4\u300d \ubb38\ud131
            },
            new ShopItem
            {
                kind = UpgradeKind.MediumHeli,
                displayName = "\uc911\ud615 \ud5ec\uae30",
                description = "\ubb3c 3,000L. \ud55c \ubc88 \ud22c\ud558\ub85c \ub113\uc740 \uad6c\uac04\uc744 \uc801\uc2e0\ub2e4. " +
                              "\uacbd\ud5ec\uae30\ubcf4\ub2e4 \ube44\uc2f8\uace0 \ucd9c\uaca9\ub8cc\ub3c4 \ub192\ub2e4.",
                basePrice = 130500, priceGrowth = 1.6f, maxLevel = 2, effectPerLevel = 1f,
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
                displayName = "\ub300\ud615 \uace0\uc815\uc775 LAT",
                description = "\ubb3c 15,000L\ub97c \uc120\uc73c\ub85c \uc3df\uc544 \ud654\uc120\uc744 \ud1b5\uc9f8\ub85c \uc801\uc2e0\ub2e4. " +
                              "\ud55c \ubc88\uc5d0 \ub113\uac8c \ub4e3\uc9c0\ub9cc \uae30\uc9c0 \ubcf5\uadc0\uc640 \uc7ac\uc801\uc7ac\uac00 \uae38\uc5b4 \ud310\ub2f9 \ub450\uc138 \ubc88\uc774 \ub05d\uc774\ub2e4.",
                basePrice = 217500, priceGrowth = 1.8f, maxLevel = 2, effectPerLevel = 1f,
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
