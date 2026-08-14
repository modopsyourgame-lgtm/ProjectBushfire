using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    /// <summary>
    /// 한 판의 정산 내역.
    ///   포인트 = 성과 점수 × 난이도 배율 − 물 사용 비용
    /// 진압에 실패해도 지킨 만큼 점수가 나온다. 13분 절벽에서 완패해도
    /// "졌지만 200셀 지켰다"가 성과로 남아야 하기 때문이다.
    /// </summary>
    public readonly struct MissionScore
    {
        public readonly int SuppressedCells, ProtectedCells, CrewAlive, CrewTotal, TrucksLost;
        public readonly float SuppressedPoints, ProtectedPoints, ArrivalBonus, SurvivalBonus;
        public readonly float RawScore, Multiplier, WaterUsedLitres, WaterCost, Total;

        private MissionScore(int suppressedCells, int protectedCells, int crewAlive, int crewTotal,
                             int trucksLost, float suppressedPoints, float protectedPoints,
                             float arrivalBonus, float survivalBonus, float multiplier,
                             float waterUsed, float waterCost)
        {
            SuppressedCells = suppressedCells;
            ProtectedCells = protectedCells;
            CrewAlive = crewAlive;
            CrewTotal = crewTotal;
            TrucksLost = trucksLost;

            SuppressedPoints = suppressedPoints;
            ProtectedPoints = protectedPoints;
            ArrivalBonus = arrivalBonus;
            SurvivalBonus = survivalBonus;

            RawScore = suppressedPoints + protectedPoints + arrivalBonus + survivalBonus;
            Multiplier = multiplier;
            WaterUsedLitres = waterUsed;
            WaterCost = waterCost;
            Total = Mathf.Max(0f, RawScore * multiplier - waterCost);
        }

        public static MissionScore Evaluate(SimConfig config, FireGrid grid,
                                            UnitManager units, Mission mission)
        {
            // 지킨 면적은 "화재가 닿을 수 있었던 범위 안에서 안 탄 가연 셀"로 잰다.
            // 맵 전체를 세면 아무것도 안 해도 큰 점수가 나온다.
            float reach = Mathf.Max(6f, grid.MaxRadiusCells * 1.5f);
            var origin = new Vector2(mission.IgnitionCell.x + 0.5f, mission.IgnitionCell.y + 0.5f);
            int protectedCells = grid.CountUnburntWithin(origin, reach);

            float suppressedPoints = grid.SuppressedCount * config.PointsPerSuppressedCell;
            float protectedPoints = protectedCells * config.PointsPerProtectedCell;

            // 도달 보너스: 즉시 도달이면 최대, 기준 시각에 0으로 선형 감소.
            float arrivalBonus = 0f;
            if (mission.ArrivalGameMinutes >= 0f)
            {
                float t = Mathf.Clamp01(
                    mission.ArrivalGameMinutes / config.ArrivalBonusZeroAtGameMinutes);
                arrivalBonus = config.ArrivalBonusMax * (1f - t);
            }

            int crewTotal = units.Crew.Members.Count + units.Crew.Deaths;
            int crewAlive = units.Crew.Members.Count;
            float survivalBonus = units.Crew.Deaths == 0 ? config.AllCrewSurvivedBonus : 0f;

            float waterUsed = 0f;
            int trucksLost = 0;
            foreach (FireTruck truck in units.Trucks)
            {
                waterUsed += truck.TotalWaterUsed;
                if (truck.Lost) trucksLost++;
            }

            return new MissionScore(
                grid.SuppressedCount, protectedCells, crewAlive, crewTotal, trucksLost,
                suppressedPoints, protectedPoints, arrivalBonus, survivalBonus,
                mission.DifficultyMultiplier, waterUsed, waterUsed * config.WaterCostPerLitre);
        }
    }
}
