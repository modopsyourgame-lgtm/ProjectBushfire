using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    /// <summary>
    /// 한 판의 정산 내역.
    ///   포인트 = 성과 점수 × 난이도 배율 − 물 비용 − 소실 감점 − 순직 감점 − 차량 감점
    /// 진압에 실패해도 지킨 만큼 점수가 나온다. 13분 절벽에서 완패해도
    /// "졌지만 200셀 지켰다"가 성과로 남아야 하기 때문이다.
    ///
    /// 소실 감점이 진화 점수의 맞은편이다. 이게 없으면 불을 키울수록 끌 셀이 늘어
    /// 늦게 가는 쪽이 최적 전략이 된다(실측: 늦은 도착이 빠른 진압의 2.9배).
    /// 소실은 다 탄 셀뿐 아니라 아직 타는 중인 셀도 포함한다 — 이미 잃은 땅이다.
    ///
    /// 다만 소실 감점에는 반경 제한과 상한이 함께 걸린다. 제한이 없으면 대형 화재에서
    /// 감점이 성과를 통째로 지워 0점이 되고, 그러면 "졌지만 지켰다"가 사라져
    /// 부분 점수제가 무의미해진다. 대형 화재의 목표는 완전 진압이 아니라 방어다.
    ///
    /// 전원 생환 보너스는 없다. 대원이 사는 것은 기본값이지 성과가 아니므로
    /// 죽었을 때 감점만 치른다.
    ///
    /// 결과 기반 항목(통제 보너스, 지킨 땅)에는 기여도 게이트를 곱한다.
    /// 통제율과 지킨 땅은 결과 지표라 그 결과가 플레이어 덕인지 운인지 구분하지 못한다 —
    /// 불이 3셀에서 저절로 잦아든 판도 통제율 100%다. 실제로 한 일의 양을 곱해야
    /// "결과만 좋고 한 일이 없으면 점수도 없다"가 성립한다.
    ///
    /// 비율(진화 ÷ 손댄)로는 이 문제가 안 잡힌다. 3셀을 다 진화하면 비율도 100%다.
    /// 잡아야 하는 것은 비율이 아니라 절대 작업량이다.
    ///
    /// 감점에는 난이도 배율을 곱하지 않는다. 어려운 불이었다고 순직이 덜 무거워지지 않는다.
    /// 배율을 곱하면 오히려 어려운 판에서 손실이 상대적으로 가벼워진다.
    /// </summary>
    public readonly struct MissionScore
    {
        public readonly int SuppressedCells, ProtectedCells, CrewAlive, CrewTotal;
        public readonly int CrewDeaths, TrucksLost;
        public readonly float SuppressedPoints, ProtectedPoints, ArrivalBonus;

        /// <summary>플레이어가 실제로 한 일(진화 셀 + 방화선 셀).</summary>
        public readonly float ContributionCells;

        /// <summary>그 작업량으로 결과 기반 보너스를 깎는 계수(0~1).</summary>
        public readonly float ContributionGate;

        /// <summary>둘레 기준 통제율(0~1). 실제 소방의 "% contained"와 같은 척도다.</summary>
        public readonly float ContainmentFraction;
        public readonly float ContainmentFractionBonus;
        public readonly float RawScore, Multiplier, WaterUsedLitres, WaterCost;
        public readonly float LostCells, LostLossWeight, LostPenaltyBeforeCap;

        /// <summary>
        /// 판 전체 통제 시각(착화 뒤 게임분) — 모든 발화 건의 화선이 0이 된 시각. 하나라도 못 잡았으면 판 제한.
        /// 수익에 곱하는 시간 계수 = 판 제한 ÷ (판 제한 + 통제 시각): 즉시 잡으면 1, 판 제한이면 0.5.
        /// 2026-09-16 「점수는 오래 싸운 판을 따른다」 진단의 처방(CLAUDE.md 「점수 구조 진단」).
        /// </summary>
        public readonly float ControlGameMinutes, RevenueTimeFactor;

        /// <summary>수익 시간 계수의 자(게임분) — 그림자 T(비율) 또는 판 제한. 계수 = 자 ÷ (자 + 통제 시각).</summary>
        public readonly float RevenueTimeScaleMinutes;

        /// <summary>통제 비율 = 진화 ÷ (진화 + 소실). 불의 몇 %를 막았는가.</summary>
        public readonly float ContainmentRatio;

        /// <summary>진화 점수에 실제로 곱해진 완화 계수. 지수 0.5면 비율의 제곱근이다.</summary>
        public readonly float ContainmentFactor;

        /// <summary>
        /// 화재 규모 비용 = 물 비용 + 소실 감점, 성과의 일정 비율로 상한.
        /// 둘 다 '불이 커져서 생긴 비용'이라 같은 상한 아래 묶는다. 물만 빼놓으면
        /// 대형 화재에서 물값(실측 4,826)이 혼자 성과를 지운다.
        /// 순직·차량은 규모가 아니라 실책이므로 이 상한 밖에서 따로 뺀다.
        /// </summary>
        public readonly float ScaleCost, ScaleCostBeforeCap;

        /// <summary>불도저 시간당 대여료. 놀려도 나가므로 필요 이상 사 두면 손해다.</summary>
        public readonly float DozerHireCost;

        /// <summary>항공 출격료 합계. 왕복마다 붙으므로 몇 번 부를지가 판단이 된다.</summary>
        public readonly float SortieCost;

        /// <summary>이번 판의 총 출격 횟수.</summary>
        public readonly int Sorties;

        /// <summary>불도저가 판 방화선 셀 수. 방화선 전술의 성과 표시용.</summary>
        public readonly int DozerCellsCut;

        /// <summary>상한이 실제로 개입했는지. 결과 화면에서 이유를 보여주기 위함이다.</summary>
        public bool ScaleCostCapped => ScaleCostBeforeCap > ScaleCost + 0.5f;

        public readonly float CrewDeathPenalty, TruckLossPenalty, Total;

        /// <summary>
        /// 마을(건물) 소실. <b>규모 상한 밖</b>이다 — 순직·차량과 같은 층이다.
        /// 상한 안은 불과 싸운 대가이고, 이쪽은 지켜야 할 것을 잃은 것이다.
        /// </summary>
        public readonly int AssetLostCells;
        public readonly float AssetLostWeight, AssetLossPenalty;

        /// <summary>
        /// 바닥에 자르기 <b>전</b>의 최종 점수. 음수가 될 수 있다.
        ///
        /// <see cref="Total"/>은 <c>Max(0, …)</c>로 잘린다. 상점 포인트는
        /// 음수가 되면 안 되므로 그게 맞다. 그런데 그 값으로 밸런싱을 하면
        /// <b>"간신히 졌다"와 "참패했다"가 구별되지 않는다</b> — 표에 0이
        /// 줄줄이 찍히고, 손잡이를 돌려도 0이 0이라 안 듣는 것처럼 보인다.
        /// 실제로 그 표만 보고 "이 판은 이길 수 없다"고 읽은 적이 있다.
        ///
        /// <b>화면은 Total, 벤치·기록은 NetTotal을 쓴다.</b>
        ///
        /// 이름을 RawTotal로 안 붙인 이유 — 벤치의 <c>ScoreParts.RawTotal</c>이
        /// 이미 "성과 × 배율"(감점 전)을 뜻한다. 같은 이름이 두 뜻을 가지면
        /// 표를 읽을 때마다 어느 쪽인지 되짚어야 한다.
        /// </summary>
        public readonly float NetTotal;

        /// <summary>통제 완료한 화재들의 수익 합계. 화면에는 안 띄운다.</summary>
        public readonly float FireRevenue;

        /// <summary>통제 완료한 화재 수 / 전체 화재 수. 진단용이다.</summary>
        public readonly int FiresControlled, FiresTotal;

        /// <summary>
        /// 손실 감점 합계. 난이도 배율이 곱해지지 않는 부분이다.
        ///
        /// <b>네 항이 전부 들어가야 한다.</b> 마을 감점이 빠져 있었다 —
        /// <see cref="NetTotal"/>은 그것을 빼는데 이 합계만 안 더해서,
        /// <c>[종료]</c> 로그의 「감점」이 실제로 빠진 액수보다 작았다.
        /// 상한 밖 층이 하나 늘 때 따라 들어오지 않은 자리가 이번에 셋이었다
        /// (여기 · 결과 화면 · <c>SimBench.ScoreParts.Final</c>).
        ///
        /// <b>그래서 이제 더하지 않고 뺀다.</b> 성과에서 최종을 빼면 그 사이에
        /// 낀 것이 전부 감점이다 — 항이 몇 개든, 이름이 무엇이든 자동으로 들어온다.
        /// <c>NetTotal</c> 하나만 맞으면 이 값도 맞는다.
        ///
        /// 검산 — <c>NetTotal = RawScore×Multiplier − scaleCost − 순직 − 차량 − 마을 − 소실</c>
        /// 이므로 <c>RawScore×Multiplier − NetTotal</c>이 정확히 그 다섯의 합이다.
        /// </summary>
        public float LossPenalty => RawScore * Multiplier - NetTotal;

        /// <summary>감점 전 점수. 손실이 얼마를 깎았는지 보여주려고 따로 들고 있다.</summary>
        public float EarnedBeforeLosses => RawScore * Multiplier - WaterCost;

        private MissionScore(int suppressedCells, int protectedCells, int crewAlive, int crewTotal,
                             int crewDeaths, int trucksLost,
                             float containmentRatio, float containmentFactor,
                             float suppressedPoints,
                             float protectedPoints, float arrivalBonus,
                             float contributionCells, float contributionGate,
                             float containmentFraction, float containmentFractionBonus,
                             float fireRevenue, int firesControlled, int firesTotal,
                             float controlGameMinutes, float revenueTimeFactor, float revenueTimeScaleMinutes,
                             float multiplier, float waterUsed, float waterCost,
                             float lostCells, float lostLossWeight,
                             int assetLostCells, float assetLostWeight, float assetLossPenalty,
                             float lostPenaltyBeforeCap,
                             float scaleCost, float scaleCostBeforeCap,
                             float dozerHireCost, int dozerCellsCut,
                             float sortieCost, int sorties,
                             float crewDeathPenalty, float truckLossPenalty)
        {
            SuppressedCells = suppressedCells;
            ProtectedCells = protectedCells;
            CrewAlive = crewAlive;
            CrewTotal = crewTotal;
            CrewDeaths = crewDeaths;
            TrucksLost = trucksLost;
            AssetLostCells = assetLostCells;
            AssetLostWeight = assetLostWeight;
            AssetLossPenalty = assetLossPenalty;

            ContainmentRatio = containmentRatio;
            ContainmentFactor = containmentFactor;

            SuppressedPoints = suppressedPoints;
            ProtectedPoints = protectedPoints;
            ArrivalBonus = arrivalBonus;
            ContributionCells = contributionCells;
            ContributionGate = contributionGate;
            ContainmentFraction = containmentFraction;
            ContainmentFractionBonus = containmentFractionBonus;

            FireRevenue = fireRevenue;
            FiresControlled = firesControlled;
            FiresTotal = firesTotal;
            ControlGameMinutes = controlGameMinutes;
            RevenueTimeFactor = revenueTimeFactor;
            RevenueTimeScaleMinutes = revenueTimeScaleMinutes;

            // 수익은 확산량과 무관한 고정액에 판 전체 통제 시각 계수를 곱한 것이다 —
            // 불이 커져도 안 늘고, 오래 끌면 준다. 소실 감점은 성과에 안 들어간다 — 배율 밖, 상한 밖의
            // 자기 층이다(아래 NetTotal). 2026-09-16 「점수 구조 진단」의 처방 (2b)+(3)에서 (3)의 자리를
            // 「성과 안(배율 받음)」으로 옮겼다가 같은 날 되돌렸다 — 소실은 처음부터 배율 밖이었고, 배율을 받게 된 것은
            // 후보표의 표기(성과 − 소실)가 그대로 코드가 된 부작용이었다(Probe Loss Term).
            RawScore = suppressedPoints + protectedPoints + arrivalBonus
                       + containmentFractionBonus + fireRevenue;
            Multiplier = multiplier;
            WaterUsedLitres = waterUsed;
            WaterCost = waterCost;
            LostCells = lostCells;
            LostLossWeight = lostLossWeight;
            LostPenaltyBeforeCap = lostPenaltyBeforeCap;
            ScaleCost = scaleCost;
            ScaleCostBeforeCap = scaleCostBeforeCap;
            DozerHireCost = dozerHireCost;
            DozerCellsCut = dozerCellsCut;
            SortieCost = sortieCost;
            Sorties = sorties;
            CrewDeathPenalty = crewDeathPenalty;
            TruckLossPenalty = truckLossPenalty;

            // 상한 밖 층 넷 — 순직 · 차량 · 마을 · 소실(2026-09-16부터). 소실은 상한 안 비용에 있다가 물값과 함께
            // 잠재 수익 × 0.55에 눌려 거의 사라지던 것을 밖으로 뺐다. 배율은 안 받는다 — 상한 밖의 다른 셋과 같다.
            // 층을 늘리면 그 층을 쓰는 곳을 같이 세야 한다: ScoreParts(netTotal을 그대로 나름) · 커버리지 점수 층 항등식
            // (상한 밖 합에 소실을 더함) · 정산 화면 · Explain Zero Score · Probe Score Identity의 「0인 층」 경고.
            NetTotal = RawScore * multiplier
                       - scaleCost - crewDeathPenalty - truckLossPenalty - assetLossPenalty
                       - lostPenaltyBeforeCap;

            // 상점 포인트는 음수가 되면 안 된다. 밸런싱에 쓸 값은 NetTotal이다.
            Total = Mathf.Max(0f, NetTotal);
        }

        public static MissionScore Evaluate(SimConfig config, FireGrid grid,
                                            UnitManager units, Mission mission)
        {
            // 지킨 면적은 "불 가장자리에서 한 뼘 안에서 멈춘 가연지"로 잰다.
            // 착화점 기준 원(반경 ×1.5)으로 재던 예전 방식은 큰 불에서 맵 전체를 덮어
            // 성과 합계의 88%를 지켜낸 면적이 차지했다.
            int protectedCells = grid.CountUnburntNearFire(config.ProtectedBandCells);

            // 소실은 '막을 수 있었던 범위' 안에서만 센다. 맵 전체를 세면 불이 달아난 순간
            // 감점이 성과를 통째로 지운다(실측: 감점 166,457로 0점).
            //
            // 기준은 <모든 발화점>이다. 예전에는 mission.IgnitionCell 하나였는데
            // 동시 발화가 2~3건이면 나머지 둘레의 소실이 감점에서 빠졌다.
            var origins = new List<Vector2>();
            foreach (FireGrid.FireRecord fire in grid.Fires)
                origins.Add(new Vector2(fire.Cell.x + 0.5f, fire.Cell.y + 0.5f));

            if (origins.Count == 0)
                origins.Add(new Vector2(mission.IgnitionCell.x + 0.5f,
                                        mission.IgnitionCell.y + 0.5f));

            // 반경 안 소실. 건물도 섞여 있으므로 그 몫을 빼야 중복이 안 된다.
            grid.CountLostWithinAny(origins, config.LostAssessRadiusCells,
                                    out int lostCells, out float lostWeight,
                                    out _, out float assetWeightInRadius);

            // 마을은 지도 전체로 센다. 규칙이 다른 이유는 CountLostAssets 주석에.
            grid.CountLostAssets(out int assetLostCells, out float assetLostWeight);

            // 진화 점수는 절대 셀 수가 아니라 '불의 몇 %를 막았나'로 잰다.
            // 절대 수로 재면 늦게 도착해 크게 키운 판이 끌 셀이 많아 항상 이긴다.
            int touched = grid.SuppressedCount + lostCells;
            float containmentRatio = touched > 0 ? grid.SuppressedCount / (float)touched : 1f;
            float containmentFactor = config.ContainmentFactor(containmentRatio);

            float suppressedPoints =
                grid.SuppressedCount * config.PointsPerSuppressedCell * containmentFactor;

            // 통제율과 지킨 땅은 '결과' 지표다. 그 결과가 플레이어 덕인지 운인지
            // 구분하지 않으므로, 실제로 한 일의 양을 곱해 걸러낸다.
            // 확산 억제(예방 살수)도 기여로 친다. 극한 화선은 못 끄지만 앞쪽을 적셔
            // 착화를 늦추는 것도 일이다 — 안 세면 그런 판의 기여도가 0이 된다.
            // 다만 수분은 시간이 지나면 빠지므로 진화·방화선보다 가볍게 친다.
            float contributionCells = grid.SuppressedCount + grid.FirebreakCount
                                      + grid.WettedCount * config.ContributionWetWeight;
            float contributionGate = config.ContributionGate(contributionCells);

            float protectedPoints =
                protectedCells * config.PointsPerProtectedCell * contributionGate;

            // 도달 보너스: 즉시 도달이면 최대, 기준 시각에 0으로 선형 감소.
            float arrivalBonus = 0f;
            if (mission.ArrivalGameMinutes >= 0f)
            {
                float t = Mathf.Clamp01(
                    mission.ArrivalGameMinutes / config.ArrivalBonusZeroAtGameMinutes);
                arrivalBonus = config.ArrivalBonusMax * (1f - t);
            }

            // 분대가 여러 개면 전부 합산한다. 한 분대만 보면 나머지 순직이 공짜가 된다.
            int crewTotal = units.CrewTotal;
            int crewAlive = units.CrewAlive;

            float waterUsed = 0f;
            int trucksLost = 0;
            foreach (FireTruck truck in units.Trucks)
            {
                waterUsed += truck.TotalWaterUsed;
                if (truck.Lost) trucksLost++;
            }

            int crewDeaths = units.CrewDeaths;

            // 통제율 보너스: 둘레의 몇 %를 막았는가. 99%를 막아도 0%와 같은 취급이 되면
            // 방화선으로 머리를 막은 성과가 점수에 전혀 남지 않는다.
            float containmentFraction = mission.ReportContainmentFraction;
            float containmentFractionBonus = config.ContainmentFractionBonusMax
                                             * Mathf.Clamp01(containmentFraction)
                                             * contributionGate;

            // ── 화재별 고정 수익 ──────────────────────────────────
            // 통제 완료(그 화재의 활성 화선 0)한 건만 지급한다. 금액은 발화
            // 시점의 연료가 정하고, 비화로 생긴 화재는 절반이다.
            //
            // 되살아남 회수·재판정은 하지 않는다 — 진화 셀은 영구 비가연,
            // 소진 셀은 연료 0이라 통제된 화재의 발자국 안에서 새 불이 날 수
            // 없다. 근처에 다시 보이는 불은 정의상 별개의 비화 화재다.
            // ── 판 전체 통제 시각 → 수익의 시간 계수 ──
            // 모든 발화 건이 통제된 시각(착화 뒤 게임분). 하나라도 못 잡았으면 판 제한으로 본다.
            // 건별 시각으로 깎는 안은 안 골랐다 — 동시 발화의 작은 건들은 1~2분에 저절로 꺼져
            // 발화 건수가 순위를 지배한다(CLAUDE.md 「(2b)의 t를 건별 통제 시각으로 바꾸니」).
            // 계수 = 자 ÷ (자 + t). 자는 2026-09-21부터 <b>방치 그림자</b>(mission.RevenueTimeScaleMinutes · T20)이고,
            // 비율 0이면 옛 식대로 판 제한이다. 금액은 그 판의 수익이다(CLAUDE.md 「수익 시간 계수의 자」).
            float limitGameMinutes = config.MissionLimitGameHours * 60f;
            float scaleGameMinutes = mission != null && mission.RevenueTimeScaleMinutes > 0f
                ? mission.RevenueTimeScaleMinutes : limitGameMinutes;
            float toGameMinutes = config.FireTimeScale / 60f;
            float controlGameMinutes = 0f;
            bool allControlled = grid.Fires.Count > 0;
            foreach (FireGrid.FireRecord fire in grid.Fires)
            {
                if (!fire.Controlled || fire.ControlledAt < 0f) { allControlled = false; continue; }
                controlGameMinutes = Mathf.Max(controlGameMinutes,
                                               (fire.ControlledAt - fire.IgnitedAt) * toGameMinutes);
            }
            if (!allControlled) controlGameMinutes = limitGameMinutes;
            float revenueTimeFactor = scaleGameMinutes / Mathf.Max(1f, scaleGameMinutes + controlGameMinutes);

            float fireRevenue = 0f;
            int firesControlled = 0;

            foreach (FireGrid.FireRecord fire in grid.Fires)
            {
                if (!fire.Controlled || fire.Fuel == null) continue;

                firesControlled++;

                // 비화는 원 화재에 흡수되므로 여기 오는 것은 전부 원발화다.
                // 따라서 수익은 판당 <발화 건수>로 고정된다 — 불이 커져도
                // 안 늘고, 그것이 이 구조의 목적이다. 못 잡은 건은 0(통제한 건만).
                fireRevenue += fire.Fuel.IgnitionRevenue * config.IgnitionRevenueMultiplier
                               * revenueTimeFactor;
            }

            // 상한의 기준(earned)에 수익을 넣어야 한다. RawScore에는 넣고
            // 여기서 빼면 상한이 다른 바닥에서 계산되어, 수익이 아무리 커도
            // 비용 상한은 옛 점수 크기에 묶인다. 실제로 그 상태에서는
            // 소실 페널티를 0으로 해도 점수가 <소수점까지 같게> 나왔다 —
            // 상한이 양쪽 모두에서 먼저 걸렸기 때문이다.
            float rawScore = suppressedPoints + protectedPoints + arrivalBonus
                             + containmentFractionBonus + fireRevenue;
            float earned = rawScore * mission.DifficultyMultiplier;

            // 그리고 상한을 건다. 아무리 크게 태워도 성과의 일정 비율은 남아야
            // "졌지만 지켰다"가 성과로 남는다 — 부분 점수제의 목적이다.
            // ── 소실 감점을 두 층으로 가른다 ──────────────────────
            //
            // 상한 안 = 불과 싸운 대가 (물값·불도저 대여·출격료·일반 소실)
            // 상한 밖 = 지켜야 할 것을 잃은 것 (순직·차량·마을)
            //
            // 상한의 뜻은 "싸운 비용이 성과를 다 먹지는 않는다"이고,
            // 못 지킨 것은 보호받지 않는다.
            //
            // 예전에는 건물 배수 5가 lostWeight 한 곳에만 들어가 상한에
            // 통째로 먹혔다. 마을 하나가 100셀이면 감점 500인데 전형 소실이
            // 15,000이라 3%였고, 그 3%마저 상한이 지웠다 — 두 번 지워졌다.
            float generalLostWeight = lostWeight - assetWeightInRadius;
            float lostPenaltyRaw = generalLostWeight * config.LostCellPenalty;

            // 마을 소실은 상한 밖이다. assetLossScale은 1.0으로 시작한다 —
            // 층만 바꾸고 크기는 안 바꾼다. 크기는 실측 뒤에 정한다.
            float assetLossPenalty =
                assetLostWeight * config.LostCellPenalty * config.AssetLossScale;
            float waterCost = waterUsed * config.WaterCostPerLitre;
            // 불도저 대여료도 화재 규모 비용이다 — 판이 길어질수록 늘어난다.
            // 상한 아래 묶어야 긴 실패 판에서 대여료가 혼자 성과를 지우지 않는다.
            float dozerHireCost = units.Dozers.Count * config.DozerHireCostPerGameHour
                                  * (mission.ReportGameMinutes / 60f);

            // 항공 출격료. 왕복 한 번이 한 건이고 기체마다 단가가 다르다.
            // 규모 비용 상한 아래 묶는다 — 불이 커서 여러 번 부른 것이지 실책이 아니다.
            float sortieCost = 0f;
            int sorties = 0;
            float hours = mission.ReportGameMinutes / 60f;

            foreach (Units.Aircraft craft in units.Aircraft)
            {
                // 헬기는 시간당 임차, 고정익은 출격당이다. 둘 중 하나만 0이 아니다.
                sortieCost += craft.Sorties * config.SortieCostFor(craft.Kind);
                sortieCost += config.HireCostPerGameHourFor(craft.Kind) * hours;
                sorties += craft.Sorties;
            }

            // ── 비용 상한 ─────────────────────────────────────────
            // 기준은 성과(earned)가 아니라 <그 판에서 최대로 벌 수 있었던 돈>이다.
            //
            // 성과를 기준으로 삼으면 못 싸워서 성과가 작을 때 벌도 같이 작아진다.
            // 거꾸로다 — 판의 크기가 상한을 정해야지 플레이 실력이 정하면 안 된다.
            // 실측에서 상한 비율을 0.55에서 1.0으로 올려도 상한이 계속 걸렸는데,
            // 기준인 earned 자체가 작아서였다. 비율로는 못 푸는 문제였다.
            //
            // 새 기준은 동시 발화가 늘면 같이 커지므로 판 크기를 따라간다.
            float potentialRevenue = 0f;
            foreach (FireGrid.FireRecord fire in grid.Fires)
                if (fire.Fuel != null)
                    potentialRevenue += fire.Fuel.IgnitionRevenue * config.IgnitionRevenueMultiplier;

            // 소실 감점은 상한 안 비용이 아니다(2026-09-16) — 상한 밖의 자기 층(NetTotal). 상한 안은 「불과 싸운 대가」만 남는다.
            float scaleCostRaw = waterCost + dozerHireCost + sortieCost;
            float scaleCost = Mathf.Min(
                scaleCostRaw, potentialRevenue * config.LostPenaltyCapFraction);

            return new MissionScore(
                grid.SuppressedCount, protectedCells, crewAlive, crewTotal, crewDeaths, trucksLost,
                containmentRatio, containmentFactor,
                suppressedPoints, protectedPoints, arrivalBonus,
                contributionCells, contributionGate,
                containmentFraction, containmentFractionBonus,
                fireRevenue, firesControlled, grid.Fires.Count,
                controlGameMinutes, revenueTimeFactor, scaleGameMinutes,
                mission.DifficultyMultiplier, waterUsed, waterCost,
                lostCells, lostWeight, assetLostCells, assetLostWeight, assetLossPenalty,
                lostPenaltyRaw, scaleCost, scaleCostRaw,
                dozerHireCost, units.DozerCellsCut,
                sortieCost, sorties,
                crewDeaths * config.CrewDeathPenalty, trucksLost * config.TruckLossPenalty);
        }
    }
}
