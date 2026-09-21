using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 미션 번호별 표준 편성. <b>벤치 전용 모델이고 실제 게임 편성이 아니다.</b>
    ///
    /// ── 이 표에 없는 것과 그 이유 ────────────────────────────────
    /// <b>불도저·SEAT·LAT은 일부러 뺐다.</b> 벤치가 그것들을 명령할 줄 모른다.
    ///   불도저  방화선을 어디에 그을지 정하는 코드가 벤치에 없다. 그런데
    ///           불도저는 <b>시간당 임차</b>라 놀려도 과금된다 — 실측으로 판당
    ///           1,186~1,517점이 순손실로 빠졌다.
    ///   SEAT·LAT 선 살포는 드래그 경로가 필요한데 벤치에 그게 없다.
    ///           OrderHelisByPhase가 <c>craft.UsesLine</c>이면 건너뛴다.
    ///           사 놓고 한 번도 못 띄운다.
    /// 그래서 이 표는 "실제 플레이어의 편성"이 아니라 <b>"벤치가 명령할 수 있는
    /// 유닛만 모은 편성"</b>이다. 벤치 결과를 실제 시즌 성적으로 읽으면 안 된다.
    /// 불도저·고정익을 벤치가 쓰게 만드는 것은 별건으로 남겨 뒀다.
    ///
    /// ── 왜 이 파일인가 ──────────────────────────────────────────
    /// Editor 폴더라 게임 어셈블리에서 안 보인다 — 실수로 게임 규칙이 될 수 없다.
    /// SimBench.cs에 두지 않은 것은 그 파일이 1만 줄이 넘어 표가 묻히기 때문이다.
    ///
    /// ── 표가 어떻게 나왔나 ─────────────────────────────────────
    /// 세 가지를 곱한다. 자세한 경위는 CLAUDE.md 「시즌 표준 편성」 참조.
    ///   1. 판당 획득 — Measure Season Budget 실측 <b>평균</b>
    ///   2. 가격 — ShopCatalog.asset (PriceAt = basePrice × priceGrowth^Lv)
    ///   3. 구매 순서 — <b>정책 선택이다. 유일한 답이 아니다.</b>
    /// 1과 3은 서로를 문다(편성이 커지면 더 벌고, 더 벌면 더 일찍 산다). 그래서
    /// 재고 → 표를 고치고 → 다시 재는 식으로 순환을 풀었다.
    ///
    /// 평균을 쓰는 이유: 시즌 예산은 판마다 번 돈의 <b>합계</b>다. 합계의 추정량은
    /// 평균이지 중앙값이 아니다. 결과가 이봉분포(0을 맞은 판이 절반 가까이)라
    /// 중앙값은 그 판들을 통째로 지운다.
    /// </summary>
    internal static class SeasonFleet
    {
        /// <summary>
        /// 미션 하나를 마쳤을 때 버는 점수(실측 평균, 0에서 막힌 값).
        /// 배열 i번이 미션 i+1의 획득이다.
        ///
        /// Measure Season Budget이 찍는 "다음 바퀴" 줄을 그대로 옮긴다.
        ///
        /// 2026-09-16 점수식 변경(수익 × 통제 시각 계수 · 소실 상한 밖 · 진화 단가 3 · 애셋 수익 배율 6) 뒤 2바퀴 값 — 1바퀴와
        /// 미션 5만 15점 다르고 표는 안 움직였다(수렴).
        /// 옛 식 값(5바퀴 수렴): 18377 · 18680 · 18877 · 20214 · 23030 · 22327 · 25172 · 29830 · 24266 · 23477 · 28615.
        /// 미션 1~8은 같은 자릿수, 9~11은 반이다(오래 타는 판의 수익이 시간 계수로 준다).
        ///
        /// <b>자 = T20(방치 그림자) 반영 후 3바퀴 수렴(2026-09-21 밤).</b> 옛 값(위 5바퀴 값 바로 아래, 새 식·T20 이전) 18253 · 18251 · 18246 ·
        /// 19268 · 23948 · 19626 · 23663 · 20159 · 12021 · 12077 · 13515 → 바퀴 1(T20 실측) → 바퀴 2 → 바퀴 3까지 편성 표가 완전히 같아졌다
        /// (소방차·대원·경헬·중형·물탱크·살수·이동 11행 전부 자리 하나까지 일치). 바뀐 칸 — 미션 2 대원 2 → 1 · 미션 7 살수 4 → 3 ·
        /// 미션 8 경헬 3 → 2(전부 1단계). 나머지는 그대로.
        /// </summary>
        internal static readonly float[] EarnedPerMission =   // internal: SimBench의 돈 분해가 누계를 읽는다
        {
            17943f, 17970f, 17951f, 18789f, 23353f,
            19051f, 20973f, 20140f, 11635f, 12593f, 15437f,
        };

        /// <summary>
        /// 구매 순서 정책 — 앞부분은 손으로 정한 순서, 그 뒤는 "가장 싼 다음 레벨".
        ///
        /// 앞 순서를 고른 근거
        ///   소방차 먼저   애셋 설명이 "전선을 둘로 나눌 수 있게 되는 가장 큰 변화"
        ///   중형 헬기 2기 기존 점수 벤치가 미션 5부터 헬기 2기를 가정해 왔다
        /// 다른 순서도 얼마든지 가능하다.
        /// </summary>
        private static readonly UpgradeKind[] Prefix =
        {
            UpgradeKind.ExtraTruck,
            UpgradeKind.MediumHeli,
            UpgradeKind.ExtraCrew,
            UpgradeKind.MediumHeli,
            UpgradeKind.TankCapacity,
            UpgradeKind.TankCapacity,
            UpgradeKind.ExtraTruck,
            UpgradeKind.LightHeli,
            UpgradeKind.ExtraCrew,
        };

        /// <summary>
        /// 사지 않는 품목.
        ///
        /// 앞 셋은 벤치가 명령할 줄 모르는 유닛이다(위 설명 참조).
        /// 방화선 작업 속도는 벤치가 방화선을 아예 안 파므로 효과가 0이다 —
        /// 돈만 쓰고 아무것도 안 바뀌면 그 판의 예산만 줄인다.
        /// </summary>
        private static readonly HashSet<UpgradeKind> Excluded = new()
        {
            UpgradeKind.ExtraDozer,
            UpgradeKind.Seat,
            UpgradeKind.Lat,
            UpgradeKind.FirebreakSpeed,
        };

        /// <summary>이 표가 다루는 마지막 미션.</summary>
        public static int MaxMission => EarnedPerMission.Length;

        /// <summary>
        /// 미션 <paramref name="mission"/>을 시작할 때의 프로필.
        ///
        /// 미션 1부터 그 앞 미션까지 벌고, 매 미션이 끝날 때마다 살 수 있는 만큼
        /// 산다. 실제 상점 경로(<see cref="PlayerProfile.TryBuy"/>)를 그대로 지나므로
        /// 가격·최대 레벨·품목 유무를 전부 검사받는다.
        ///
        /// 표를 따로 손으로 적어 두지 않는다 — 획득·가격·정책 셋에서 <b>매번
        /// 다시 계산</b>한다. 손으로 적은 표는 셋 중 하나가 바뀌면 조용히 어긋난다.
        /// </summary>
        public static PlayerProfile ProfileFor(ShopCatalog catalog, int mission)
        {
            var profile = new PlayerProfile(catalog);
            if (catalog == null) return profile;

            int upTo = Mathf.Clamp(mission, 1, MaxMission);

            // 앞 순서를 <b>어디까지 샀는지</b>를 시즌 내내 이어서 센다.
            // 미션마다 목록을 처음부터 다시 훑으면 맨 앞 품목만 최대 레벨까지
            // 사고 뒤로 안 넘어간다 — 실제로 그래서 미션 4에 소방차 3대를
            // 다 사 놓고 헬기가 한 기도 없는 표가 나왔다.
            int prefixIndex = 0;

            for (int done = 1; done < upTo; done++)
            {
                profile.Earn(EarnedPerMission[done - 1]);
                SpendAll(profile, ref prefixIndex);
            }

            return profile;
        }

        /// <summary>
        /// 살 수 있는 만큼 산다. 앞 순서를 먼저 훑고, 그 뒤로는 가장 싼 다음
        /// 레벨을 계속 집는다 — 남은 점수를 놀리지 않기 위한 규칙이다.
        /// </summary>
        private static void SpendAll(PlayerProfile profile, ref int prefixIndex)
        {
            // 1) 정해 둔 순서. 앞엣것을 못 사면 뒤로 안 넘어간다 — 순서가 정책이다.
            while (prefixIndex < Prefix.Length)
            {
                UpgradeKind kind = Prefix[prefixIndex];

                if (Excluded.Contains(kind) || profile.IsMaxed(kind)) { prefixIndex++; continue; }

                int price = profile.PriceOf(kind);
                if (price < 0) { prefixIndex++; continue; }
                if (profile.Points < price) return;   // 돈이 모일 때까지 기다린다

                profile.TryBuy(kind, out _);
                prefixIndex++;
            }

            // 2) 순서가 다 끝난 뒤(포화). 가장 싼 다음 레벨을 계속 산다.
            while (true)
            {
                UpgradeKind? cheapest = null;
                int best = int.MaxValue;

                foreach (UpgradeKind kind in System.Enum.GetValues(typeof(UpgradeKind)))
                {
                    if (Excluded.Contains(kind) || profile.IsMaxed(kind)) continue;

                    int price = profile.PriceOf(kind);
                    if (price < 0 || price > profile.Points || price >= best) continue;

                    best = price;
                    cheapest = kind;
                }

                if (cheapest == null) return;
                profile.TryBuy(cheapest.Value, out _);
            }
        }

        /// <summary>표를 사람이 읽을 수 있게. 벤치가 머리말에 찍는다.</summary>
        public static string Describe(ShopCatalog catalog, int baseTruckCount)
        {
            var text = new System.Text.StringBuilder();
            text.AppendLine("  미션 시작예산 소방차 대원 경헬 중형 물탱크 살수 이동  남은점수  (불도저·SEAT·LAT 제외)");

            float earned = 0f;

            for (int mission = 1; mission <= MaxMission; mission++)
            {
                PlayerProfile profile = ProfileFor(catalog, mission);

                text.AppendLine(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "  {0,4} {1,9:N0} {2,6} {3,4} {4,4} {5,4} {6,6} {7,4} {8,4} {9,9:N0}",
                    mission, earned,
                    baseTruckCount + profile.LevelOf(UpgradeKind.ExtraTruck),
                    profile.CrewSquadCount,
                    profile.LightHeliCount, profile.MediumHeliCount,
                    profile.LevelOf(UpgradeKind.TankCapacity),
                    profile.LevelOf(UpgradeKind.SprayRate),
                    profile.LevelOf(UpgradeKind.MoveSpeed),
                    profile.Points));

                if (mission <= EarnedPerMission.Length) earned += EarnedPerMission[mission - 1];
            }

            return text.ToString();
        }
    }
}
