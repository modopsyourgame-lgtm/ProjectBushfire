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
    /// 억제 보너스는 통제 비율과 다른 성과를 잰다. 비율은 "얼마나 잡았나"이고
    /// 억제는 "얼마나 안 키웠나"다. 10셀에서 막은 판은 비율이 100%여도 끌 셀이 없어
    /// 점수가 안 나오는데, 그게 사실은 최고의 결과다. 그 공백을 메우는 항목이다.
    ///
    /// 감점에는 난이도 배율을 곱하지 않는다. 어려운 불이었다고 순직이 덜 무거워지지 않는다.
    /// 배율을 곱하면 오히려 어려운 판에서 손실이 상대적으로 가벼워진다.
    /// </summary>
    public readonly struct MissionScore
    {
        public readonly int SuppressedCells, ProtectedCells, CrewAlive, CrewTotal;
        public readonly int CrewDeaths, TrucksLost;
        public readonly float SuppressedPoints, ProtectedPoints, ArrivalBonus, ContainmentBonus;

        /// <summary>발화 시점 잠재 규모를 셀 수로 옮긴 값. 억제율의 분모다.</summary>
        public readonly float PotentialCells;

        /// <summary>실제 최종 규모(손댄 셀) = 진화 + 소실.</summary>
        public readonly float ActualCells;

        /// <summary>억제율 = 1 − 실제/잠재. 불을 얼마나 안 키웠는가.</summary>
        public readonly float SuppressionRate;

        /// <summary>둘레 기준 통제율(0~1). 실제 소방의 "% contained"와 같은 척도다.</summary>
        public readonly float ContainmentFraction;
        public readonly float ContainmentFractionBonus;
        public readonly float RawScore, Multiplier, WaterUsedLitres, WaterCost;
        public readonly float LostCells, LostLossWeight, LostPenaltyBeforeCap;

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

        /// <summary>불도저가 판 방화선 셀 수. 방화선 전술의 성과 표시용.</summary>
        public readonly int DozerCellsCut;

        /// <summary>상한이 실제로 개입했는지. 결과 화면에서 이유를 보여주기 위함이다.</summary>
        public bool ScaleCostCapped => ScaleCostBeforeCap > ScaleCost + 0.5f;

        /// <summary>상한 적용 후 실제로 빠져나간 소실 감점(표시용 안분).</summary>
        public float LostPenalty => ScaleCostBeforeCap <= 0.01f
            ? 0f : LostPenaltyBeforeCap * (ScaleCost / ScaleCostBeforeCap);
        public readonly float CrewDeathPenalty, TruckLossPenalty, Total;

        /// <summary>손실 감점 합계. 난이도 배율이 곱해지지 않는 부분이다.</summary>
        public float LossPenalty => ScaleCost + CrewDeathPenalty + TruckLossPenalty;

        /// <summary>감점 전 점수. 손실이 얼마를 깎았는지 보여주려고 따로 들고 있다.</summary>
        public float EarnedBeforeLosses => RawScore * Multiplier - WaterCost;

        private MissionScore(int suppressedCells, int protectedCells, int crewAlive, int crewTotal,
                             int crewDeaths, int trucksLost,
                             float containmentRatio, float containmentFactor,
                             float suppressedPoints,
                             float protectedPoints, float arrivalBonus,
                             float containmentBonus, float potentialCells, float actualCells,
                             float suppressionRate,
                             float containmentFraction, float containmentFractionBonus,
                             float multiplier, float waterUsed, float waterCost,
                             float lostCells, float lostLossWeight, float lostPenaltyBeforeCap,
                             float scaleCost, float scaleCostBeforeCap,
                             float dozerHireCost, int dozerCellsCut,
                             float crewDeathPenalty, float truckLossPenalty)
        {
            SuppressedCells = suppressedCells;
            ProtectedCells = protectedCells;
            CrewAlive = crewAlive;
            CrewTotal = crewTotal;
            CrewDeaths = crewDeaths;
            TrucksLost = trucksLost;

            ContainmentRatio = containmentRatio;
            ContainmentFactor = containmentFactor;

            SuppressedPoints = suppressedPoints;
            ProtectedPoints = protectedPoints;
            ArrivalBonus = arrivalBonus;
            ContainmentBonus = containmentBonus;
            PotentialCells = potentialCells;
            ActualCells = actualCells;
            SuppressionRate = suppressionRate;
            ContainmentFraction = containmentFraction;
            ContainmentFractionBonus = containmentFractionBonus;

            RawScore = suppressedPoints + protectedPoints + arrivalBonus + containmentBonus
                       + containmentFractionBonus;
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
            CrewDeathPenalty = crewDeathPenalty;
            TruckLossPenalty = truckLossPenalty;

            Total = Mathf.Max(0f, RawScore * multiplier
                                  - scaleCost - crewDeathPenalty - truckLossPenalty);
        }

        public static MissionScore Evaluate(SimConfig config, FireGrid grid,
                                            UnitManager units, Mission mission)
        {
            // 지킨 면적은 "불 가장자리에서 한 뼘 안에서 멈춘 가연지"로 잰다.
            // 착화점 기준 원(반경 ×1.5)으로 재던 예전 방식은 큰 불에서 맵 전체를 덮어
            // 성과 합계의 88%를 지켜낸 면적이 차지했다.
            int protectedCells = grid.CountUnburntNearFire(config.ProtectedBandCells);

            var origin = new Vector2(mission.IgnitionCell.x + 0.5f, mission.IgnitionCell.y + 0.5f);

            // 소실은 '막을 수 있었던 범위' 안에서만 센다. 맵 전체를 세면 불이 달아난 순간
            // 감점이 성과를 통째로 지운다(실측: 감점 166,457로 0점).
            grid.CountLostWithin(origin, config.LostAssessRadiusCells,
                                 out int lostCells, out float lostWeight);

            // 진화 점수는 절대 셀 수가 아니라 '불의 몇 %를 막았나'로 잰다.
            // 절대 수로 재면 늦게 도착해 크게 키운 판이 끌 셀이 많아 항상 이긴다.
            int touched = grid.SuppressedCount + lostCells;
            float containmentRatio = touched > 0 ? grid.SuppressedCount / (float)touched : 1f;
            float containmentFactor = config.ContainmentFactor(containmentRatio);

            float suppressedPoints =
                grid.SuppressedCount * config.PointsPerSuppressedCell * containmentFactor;
            float protectedPoints = protectedCells * config.PointsPerProtectedCell;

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

            // 억제 보너스: 잠재 규모 대비 실제로 얼마나 작게 막았는가.
            // 통제 비율(얼마나 잡았나)과는 다른 성과다 — 10셀에서 막은 판은 비율이 100%여도
            // 끌 셀이 없어 점수가 안 나온다. 그게 사실은 최고의 결과인데도.
            // 분모는 발화 시점에 고정된 잠재 규모라 늦게 가서 키워도 커지지 않는다.
            float potentialCells =
                config.PotentialSizeCells(mission.Difficulty.PotentialScale, mission.FireScale);
            float actualCells = grid.SuppressedCount + lostCells;
            float suppressionRate = Mathf.Clamp01(1f - actualCells / Mathf.Max(1f, potentialCells));

            // 잠재 규모에 비례시킨다. 작은 불은 만점을 받아도 총액이 작아야
            // "큰 불을 막아냈을 때 비로소 큰 점수"가 성립한다.
            float bonusScale = config.BonusPotentialScale(potentialCells);
            float containmentBonus = config.ContainmentBonusMax * suppressionRate * bonusScale;

            // 통제율 보너스: 둘레의 몇 %를 막았는가. 99%를 막아도 0%와 같은 취급이 되면
            // 방화선으로 머리를 막은 성과가 점수에 전혀 남지 않는다.
            float containmentFraction = mission.ReportContainmentFraction;
            float containmentFractionBonus =
                config.ContainmentFractionBonusMax * Mathf.Clamp01(containmentFraction) * bonusScale;

            float rawScore = suppressedPoints + protectedPoints + arrivalBonus + containmentBonus
                             + containmentFractionBonus;
            float earned = rawScore * mission.DifficultyMultiplier;

            // 그리고 상한을 건다. 아무리 크게 태워도 성과의 일정 비율은 남아야
            // "졌지만 지켰다"가 성과로 남는다 — 부분 점수제의 목적이다.
            float lostPenaltyRaw = lostWeight * config.LostCellPenalty;
            float waterCost = waterUsed * config.WaterCostPerLitre;
            // 불도저 대여료도 화재 규모 비용이다 — 판이 길어질수록 늘어난다.
            // 상한 아래 묶어야 긴 실패 판에서 대여료가 혼자 성과를 지우지 않는다.
            float dozerHireCost = units.Dozers.Count * config.DozerHireCostPerGameHour
                                  * (mission.ReportGameMinutes / 60f);

            float scaleCostRaw = waterCost + lostPenaltyRaw + dozerHireCost;
            float scaleCost = Mathf.Min(
                scaleCostRaw, Mathf.Max(0f, earned) * config.LostPenaltyCapFraction);

            return new MissionScore(
                grid.SuppressedCount, protectedCells, crewAlive, crewTotal, crewDeaths, trucksLost,
                containmentRatio, containmentFactor,
                suppressedPoints, protectedPoints, arrivalBonus,
                containmentBonus, potentialCells, actualCells, suppressionRate,
                containmentFraction, containmentFractionBonus,
                mission.DifficultyMultiplier, waterUsed, waterCost,
                lostCells, lostWeight, lostPenaltyRaw, scaleCost, scaleCostRaw,
                dozerHireCost, units.DozerCellsCut,
                crewDeaths * config.CrewDeathPenalty, trucksLost * config.TruckLossPenalty);
        }
    }
}
