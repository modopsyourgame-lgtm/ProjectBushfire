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
        private readonly PlayerProfile profile;
        private readonly System.Random rng;

        private float phaseClock;          // 현재 단계에 머문 시뮬 시간
        private bool arrived;

        // 발화 허가. 플레이어가 "다음 화재로"를 누르기 전까지는 불이 나지 않는다.
        // 상점을 둘러보는 동안 뒤에서 불이 붙으면 결과 화면이 의미를 잃는다.
        private bool armed = true;

        public MissionPhase Phase { get; private set; } = MissionPhase.Standby;

        /// <summary>발화 지점. 알림 클릭으로 카메라가 이동할 목표.</summary>
        public Vector2Int IgnitionCell { get; private set; }

        /// <summary>발화 후 경과 게임 분.</summary>
        public float ElapsedGameMinutes => phaseClock * config.FireTimeScale / 60f;

        /// <summary>최초 도달까지 걸린 게임 분. 아직이면 -1.</summary>
        public float ArrivalGameMinutes { get; private set; } = -1f;

        /// <summary>발화 시점에 고정한 난이도. 늦게 가서 불을 키워도 오르지 않는다.</summary>
        public MissionDifficulty Difficulty { get; private set; }

        /// <summary>발화 시점에 고정한 잠재 규모(0~1).</summary>
        public float PotentialScale => Difficulty.PotentialScale;

        public float DifficultyMultiplier => Mathf.Max(1f, Difficulty.Multiplier);
        public string DifficultyBreakdown => Difficulty.Breakdown;

        public bool Contained { get; private set; }
        public MissionScore Score { get; private set; }

        /// <summary>지금까지 번 포인트 총합. 실제 잔액은 PlayerProfile이 들고 있다.</summary>
        public float TotalPoints => profile != null ? profile.LifetimePoints : 0f;

        /// <summary>발화 허가가 났는지. 대기 화면에서 "곧 발화"인지 "대기 중"인지 가른다.</summary>
        public bool IsArmed => armed;

        /// <summary>발화까지 남은 게임 분. 허가 전이면 -1.</summary>
        public float MinutesUntilIgnition
        {
            get
            {
                if (!armed || Phase != MissionPhase.Standby) return -1f;
                float waitSeconds = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
                return Mathf.Max(0f, waitSeconds - phaseClock) * config.FireTimeScale / 60f;
            }
        }

        /// <summary>새 발화가 방금 일어났는지. 알림을 띄우는 쪽에서 소비한다.</summary>
        public bool HasFreshAlert { get; private set; }

        public Mission(SimConfig config, int seed, PlayerProfile profile = null)
        {
            this.config = config;
            this.profile = profile;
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
            if (!armed) return;   // 플레이어가 다음 화재를 시작하기 전이다

            float waitSeconds = config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;
            if (phaseClock < waitSeconds) return;

            if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) return;
            if (!grid.TryIgnite(cell.x, cell.y)) return;

            IgnitionCell = cell;
            Difficulty = MissionDifficulty.Evaluate(config, grid, units, station, cell);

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

            // 종료 판정은 '완전 소화'가 아니라 '화선 통제'다.
            // 다 꺼질 때까지 기다리면 유칼립투스림 한 셀이 1200 시뮬초를 타므로
            // 남은 불이 번질 곳이 없어진 뒤에도 판이 몇 시간씩 이어진다(실측 655게임분).
            // 번질 자리가 없어진 순간 작전은 끝난 것이다.
            bool contained = grid.ActiveFrontCells == 0;
            bool timeout = ElapsedGameMinutes >= config.MissionLimitGameHours * 60f;
            if (!contained && !timeout) return;

            Contained = contained;
            Score = MissionScore.Evaluate(config, grid, units, this);
            profile?.Earn(Score.Total);

            Phase = MissionPhase.Report;
            phaseClock = 0f;
            armed = false;   // 결과 화면·상점을 보는 동안은 발화하지 않는다
            Debug.Log($"[종료] {(Contained ? "통제 완료" : "통제 실패")} · {Score.Total:N0}점 " +
                      // 점수에 쓰이는 소실은 반경 제한을 거친 Score.LostCells다.
                      // grid.LostCount(맵 전체)를 찍으면 감점과 안 맞아 보인다.
                      $"(진화 {grid.SuppressedCount} · 잃은 땅 {Score.LostCells:N0} · " +
                      $"감점 {Score.LossPenalty:N0})");
        }

        /// <summary>소방차 중 하나라도 실제로 불에 물을 대기 시작했는지.</summary>
        private static bool AnyTruckEngaged(FireGrid grid, UnitManager units)
        {
            foreach (FireTruck truck in units.Trucks)
                if (truck.Activity == TruckActivity.Suppressing && !truck.IndirectMode) return true;
            return false;
        }

        /// <summary>결과 화면에서 다음 화재로 넘어간다. 여기서만 발화 허가가 난다.</summary>
        public void BeginNextFire()
        {
            armed = true;
            Phase = MissionPhase.Standby;
            phaseClock = 0f;
            Contained = false;
            arrived = false;
            ArrivalGameMinutes = -1f;
        }
    }
}
