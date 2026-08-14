using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    public enum MissionPhase
    {
        /// <summary>대기. 다음 화재를 기다린다.</summary>
        Standby,
        /// <summary>화재 진행 중.</summary>
        Active,
        /// <summary>종료. 결과 화면.</summary>
        Report,
    }

    /// <summary>
    /// 한 판의 흐름: 발화 → 출동 → 진압 → 정산 → 다음 화재.
    /// 시뮬(FireGrid)과 유닛(UnitManager)을 읽기만 하고, 판정과 점수만 담당한다.
    /// </summary>
    public class Mission
    {
        private readonly SimConfig config;
        private readonly System.Random rng;

        private float phaseClock;          // 현재 단계에 머문 시뮬 시간
        private bool arrived;

        public MissionPhase Phase { get; private set; } = MissionPhase.Standby;

        /// <summary>발화 지점. 알림 클릭으로 카메라가 이동할 목표.</summary>
        public Vector2Int IgnitionCell { get; private set; }

        /// <summary>발화 후 경과 게임 분.</summary>
        public float ElapsedGameMinutes => phaseClock * config.FireTimeScale / 60f;

        /// <summary>최초 도달까지 걸린 게임 분. 아직이면 -1.</summary>
        public float ArrivalGameMinutes { get; private set; } = -1f;

        /// <summary>발화 시점에 고정한 잠재 규모(0~1.5). 늦게 가서 키워도 오르지 않는다.</summary>
        public float PotentialScale { get; private set; }

        public float DifficultyMultiplier { get; private set; } = 1f;
        public string DifficultyBreakdown { get; private set; } = "";

        public bool Contained { get; private set; }
        public MissionScore Score { get; private set; }
        public float TotalPoints { get; private set; }

        /// <summary>새 발화가 방금 일어났는지. 알림을 띄우는 쪽에서 소비한다.</summary>
        public bool HasFreshAlert { get; private set; }

        public Mission(SimConfig config, int seed)
        {
            this.config = config;
            rng = new System.Random(seed);
        }

        public void ConsumeAlert() => HasFreshAlert = false;

        public void Tick(float dt, FireGrid grid, UnitManager units, FireStation station)
        {
            phaseClock += dt;

            switch (Phase)
            {
                case MissionPhase.Standby: TickStandby(grid, units, station); break;
                case MissionPhase.Active: TickActive(grid, units); break;
            }
        }

        private void TickStandby(FireGrid grid, UnitManager units, FireStation station)
        {
            float waitSeconds = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
            if (phaseClock < waitSeconds) return;

            if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) return;
            if (!grid.TryIgnite(cell.x, cell.y)) return;

            IgnitionCell = cell;
            EvaluateDifficulty(grid, units, station, cell);

            Phase = MissionPhase.Active;
            phaseClock = 0f;
            arrived = false;
            ArrivalGameMinutes = -1f;
            HasFreshAlert = true;

            Debug.Log($"[발화] ({cell.x},{cell.y}) · 잠재 규모 {PotentialScale:F2} · " +
                      $"난이도 ×{DifficultyMultiplier:F2}  [{DifficultyBreakdown}]");
        }

        private void TickActive(FireGrid grid, UnitManager units)
        {
            if (!arrived && AnyTruckEngaged(grid, units))
            {
                arrived = true;
                ArrivalGameMinutes = ElapsedGameMinutes;
                Debug.Log($"[도달] 최초 방수까지 게임 {ArrivalGameMinutes:F1}분");
            }

            bool out_ = grid.BurningCount == 0 && grid.SmoulderingCount == 0;
            bool timeout = ElapsedGameMinutes >= config.MissionLimitGameHours * 60f;
            if (!out_ && !timeout) return;

            Contained = out_;
            Score = MissionScore.Evaluate(config, grid, units, this);
            TotalPoints += Score.Total;

            Phase = MissionPhase.Report;
            phaseClock = 0f;
            Debug.Log($"[종료] {(Contained ? "진압 완료" : "진압 실패")} · {Score.Total:N0}점");
        }

        /// <summary>소방차 중 하나라도 실제로 불에 물을 대기 시작했는지.</summary>
        private static bool AnyTruckEngaged(FireGrid grid, UnitManager units)
        {
            foreach (FireTruck truck in units.Trucks)
                if (truck.Activity == TruckActivity.Suppressing && !truck.IndirectMode) return true;
            return false;
        }

        /// <summary>
        /// 난이도 배율 = 1.0 + 거리 + 잠재규모 + 지형 + 조건, 상한 4.5.
        /// 전부 발화 시점에 고정한다. 늦게 가서 불을 키운다고 배율이 오르면 어뷰징이 된다.
        /// </summary>
        private void EvaluateDifficulty(FireGrid grid, UnitManager units,
                                        FireStation station, Vector2Int cell)
        {
            float diagonal = Mathf.Sqrt(grid.Width * grid.Width + grid.Height * grid.Height);
            float distance = Vector2.Distance(cell, station.Cell) / diagonal;
            float distanceScore = Mathf.Clamp01(distance * 1.6f);

            grid.SampleTerrain(cell, 12, out float meanFuel, out float meanSlope);
            PotentialScale = Mathf.Clamp(meanFuel / 1.5f * 1.5f, 0f, 1.5f);

            float slopeScore = Mathf.Clamp01(meanSlope / 25f);
            float access = Mathf.Clamp01(grid.DistanceToNearestLinearFeature(cell, 40) / 30f);
            float terrainScore = Mathf.Clamp01(slopeScore * 0.6f + access * 0.4f);

            int conditions = 0;
            if (config.WindSpeed >= config.StrongWindThreshold) conditions++;
            if (NearestWaterDistance(units, cell) > config.NoWaterNearbyCells) conditions++;
            if (PotentialScale >= 1.2f) conditions++;
            float conditionScore = Mathf.Min(1f, conditions * config.ConditionStep);

            DifficultyMultiplier = Mathf.Min(
                4.5f, 1f + distanceScore + PotentialScale + terrainScore + conditionScore);

            DifficultyBreakdown = $"거리 {distanceScore:F2} · 잠재 {PotentialScale:F2} · " +
                                  $"지형 {terrainScore:F2} · 조건 {conditionScore:F2}";
        }

        private static float NearestWaterDistance(UnitManager units, Vector2Int cell)
        {
            float best = float.MaxValue;
            foreach (WaterPoint point in units.WaterPoints)
                best = Mathf.Min(best, Vector2.Distance(point.Center, cell));
            return best;
        }

        /// <summary>결과 화면에서 다음 화재로 넘어간다.</summary>
        public void BeginNextFire()
        {
            Phase = MissionPhase.Standby;
            phaseClock = 0f;
            Contained = false;
            arrived = false;
            ArrivalGameMinutes = -1f;
        }
    }
}
