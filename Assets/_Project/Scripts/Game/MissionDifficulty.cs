using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    /// <summary>
    /// 발화 시점에 고정되는 난이도 배율과 그 산출 근거.
    ///
    ///   배율 = 1 + (거리 w×s + 연료 w×s + 지형 w×s + 조건 w×s)
    ///
    /// 항목 점수 s는 전부 0~1로 정규화한다. 예전 방식은 정규화 없이 원시값을 그대로
    /// 더해서 세 시드 모두 2.87~3.49로 상한에 붙었다 — 배율이 변별력을 잃으면
    /// "어느 불에 갈 것인가"가 판단이 되지 않는다.
    ///
    /// 원시값도 함께 들고 있다. 정규화 구간을 다시 잡으려면 실측 분포가 필요하고,
    /// 그 분포는 Run Difficulty Bench가 이 값들로 뽑는다.
    /// </summary>
    public readonly struct MissionDifficulty
    {
        // 원시 측정값
        public readonly float DistanceCells;
        public readonly float MeanFuelIntensity;
        public readonly float MeanSlopeDegrees;
        public readonly float AccessDistanceCells;
        public readonly float WaterDistanceCells;

        // 0~1 정규화 점수
        public readonly float DistanceScore;
        public readonly float FuelScore;
        public readonly float SlopeScore;
        public readonly float AccessScore;
        public readonly float TerrainScore;
        public readonly float ConditionScore;

        public readonly float Multiplier;

        /// <summary>잠재 규모(0~1). 연료 점수와 같은 값이다 — 불이 얼마나 커질 수 있는가.</summary>
        public float PotentialScale => FuelScore;

        public string Breakdown =>
            $"거리 {DistanceScore:F2} · 잠재 {FuelScore:F2} · " +
            $"지형 {TerrainScore:F2} · 조건 {ConditionScore:F2}";

        private MissionDifficulty(float distanceCells, float meanFuelIntensity,
                                  float meanSlopeDegrees, float accessDistanceCells,
                                  float waterDistanceCells, float distanceScore, float fuelScore,
                                  float slopeScore, float accessScore, float terrainScore,
                                  float conditionScore, float multiplier)
        {
            DistanceCells = distanceCells;
            MeanFuelIntensity = meanFuelIntensity;
            MeanSlopeDegrees = meanSlopeDegrees;
            AccessDistanceCells = accessDistanceCells;
            WaterDistanceCells = waterDistanceCells;

            DistanceScore = distanceScore;
            FuelScore = fuelScore;
            SlopeScore = slopeScore;
            AccessScore = accessScore;
            TerrainScore = terrainScore;
            ConditionScore = conditionScore;

            Multiplier = multiplier;
        }

        /// <summary>발화 지점 하나의 난이도를 잰다. 시뮬을 돌리지 않으므로 벤치에서도 쓸 수 있다.</summary>
        public static MissionDifficulty Evaluate(SimConfig config, FireGrid grid, UnitManager units,
                                                 FireStation station, Vector2Int cell)
        {
            float distanceCells = Vector2.Distance(cell, station.Cell);
            float distanceScore = SimConfig.Normalize(
                distanceCells, config.DistanceLoCells, config.DistanceHiCells);

            grid.SampleTerrain(cell, 12, out float meanFuel, out float meanSlope);

            // 예전 코드는 meanFuel / 1.5f * 1.5f 였다 — 대수적으로 상쇄되어 정규화가
            // 아예 없었고, 0~1.5짜리 원시값이 그대로 배율에 더해졌다.
            float fuelScore = SimConfig.Normalize(
                meanFuel, config.FuelLoIntensity, config.FuelHiIntensity);

            float slopeScore = SimConfig.Normalize(
                meanSlope, config.SlopeLoDegrees, config.SlopeHiDegrees);

            float accessCells = grid.DistanceToNearestLinearFeature(cell, 40);
            float accessScore = SimConfig.Normalize(
                accessCells, config.AccessLoCells, config.AccessHiCells);

            float share = config.SlopeShareOfTerrain;
            float terrainScore = slopeScore * share + accessScore * (1f - share);

            float waterCells = NearestWaterDistance(units, cell);

            int conditions = 0;
            if (config.WindSpeed >= config.StrongWindThreshold) conditions++;
            if (waterCells > config.NoWaterNearbyCells) conditions++;
            if (fuelScore >= config.HighPotentialThreshold) conditions++;
            float conditionScore = Mathf.Clamp01(conditions * config.ConditionStep);

            float multiplier = Mathf.Clamp(
                1f + distanceScore * config.DifficultyDistanceWeight
                   + fuelScore * config.DifficultyFuelWeight
                   + terrainScore * config.DifficultyTerrainWeight
                   + conditionScore * config.DifficultyConditionWeight,
                config.DifficultyMultiplierMin, config.DifficultyMultiplierMax);

            return new MissionDifficulty(distanceCells, meanFuel, meanSlope, accessCells,
                                         waterCells, distanceScore, fuelScore, slopeScore,
                                         accessScore, terrainScore, conditionScore, multiplier);
        }

        private static float NearestWaterDistance(UnitManager units, Vector2Int cell)
        {
            float best = float.MaxValue;
            foreach (WaterPoint point in units.WaterPoints)
                best = Mathf.Min(best, Vector2.Distance(point.Center, cell));
            return best == float.MaxValue ? 0f : best;
        }
    }
}
