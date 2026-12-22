using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>사다리 상태(2026-12-20). 저장하지 않는다 — 장비는 판 사이에만 저장되고 다시 만들 때 접힌 채 기지에 선다.</summary>
    public enum LadderState { Stowed, Deploying, Deployed, Stowing }

    /// <summary>
    /// 사다리차(2026-12-20 · 사람 결정). 일반 소방차와 같은 규칙(자동 살수 · 다음 불 150m · 기지 복귀 · 충전 · 연석 정차 · 우측통행)에 셋이 더해진다.
    ///   ① 물이 닿는 불 자리 높이 30m(일반 12m) — 초고층 불(5~10층)은 사다리차만 끈다.
    ///   ② 쏘기 전 준비 — 멈춘 뒤 받침다리를 내리고 사다리를 펴는 데 10초(1배속 실제 초), 그동안 못 움직이고 못 쏜다.
    ///   ③ 다른 곳으로 가려면(사람 명령 · 불이 꺼짐 · 물 없음 · 이탈) 접는 시간(다 편 상태에서 6초 · 펴는 도중이면 편 만큼) 뒤 출발.
    /// 시간은 시뮬 초로 센다 — 일시정지면 시뮬이 안 돌아 펴기 · 접기도 멈춘다.
    /// 물 2,000L(+ 물탱크 강화) · 분사량 · 수평 사거리(25m)는 일반 소방차와 같다. 몸 길이 11m · 정차 때 벽 10m 안 자리 먼저.
    /// </summary>
    public sealed class LadderTruck : FireTruck
    {
        public LadderState Ladder { get; private set; } = LadderState.Stowed;

        /// <summary>펴기 진행도(0 = 다 접힘 · 1 = 다 폄). 그리기(<c>Render.LadderRig</c>)가 이 값으로 받침다리 · 사다리 자세를 정한다.</summary>
        public float DeployProgress { get; private set; }

        /// <summary>직전 틱의 진행도(그리기가 틱 사이를 잇는다).</summary>
        public float PreviousDeployProgress { get; private set; }

        /// <summary>사다리를 겨눈 건물(편 채 일하는 건물). 접히면 null.</summary>
        public Building DeployedOn { get; private set; }

        /// <summary>계기 — 펴기를 시작한 횟수 · 접기를 마친 횟수 · 편 채 떠나려 해서 접은 횟수(검사가 센다).</summary>
        public int DeployStarts { get; private set; }
        public int StowsCompleted { get; private set; }

        /// <summary>계기 — 마지막으로 펴기를 시작한 시뮬 시각 · 처음 물을 뿌린 시뮬 시각(분사 시작까지 시간).</summary>
        public float LastDeployStartSimTime { get; private set; } = -1f;
        public float FirstSprayAfterDeploySimTime { get; private set; } = -1f;
        private float simClock;
        private readonly float supplyRangeCells;
        private int sprayTicksAtTickStart;

        /// <summary>지금 물을 대주는 일반 소방차(쏘는 틱마다 다시 고른다 · 저장 안 함). 없으면 null.</summary>
        public FireTruck Supplier { get; private set; }

        /// <summary>계기 — 대주는 차가 다른 차로 바뀐 횟수 · 대주는 차에게서 받은 물(L) · 자기 탱크에서 쓴 물(L).</summary>
        public int SupplySwitches { get; private set; }
        public float SuppliedLitres { get; private set; }
        public float OwnLitresUsed { get; private set; }

        public LadderTruck(Vector2 startPosition, SimConfig config, System.Random rng,
                           IReadOnlyList<WaterPoint> waterPoints, RoadPathfinder pathfinder, int number,
                           Game.PlayerProfile profile = null, Game.FireStation homeGarage = null, Game.FireStation storageStation = null)
            : base(startPosition, config, rng, waterPoints, pathfinder, profile, homeGarage, storageStation)
        {
            Name = $"Ladder {number}";
            supplyRangeCells = config.LadderSupplyRangeCells;
            WaterCapacity = config.LadderWaterCapacity + (profile != null ? profile.WaterCapacityBonus : 0f);
            Water = WaterCapacity;
        }

        public override float WaterReachHeightMeters(SimConfig config) => config.LadderWaterReachHeightMeters;
        public override float BodyLengthCells(SimConfig config) => config.LadderTruckLengthCells;
        public override float ParkSpacingCells(SimConfig config) => config.LadderTruckParkSpacingCells;
        public override float PreferWallCells(SimConfig config) => config.LadderPreferWallCells;

        public override string StatusText => Lost ? "소실됨"
            : Activity == TruckActivity.Deploying ? $"사다리 펴는 중 {DeployProgress * 100f:F0}%"
            : Activity == TruckActivity.Stowing ? $"사다리 접는 중 {DeployProgress * 100f:F0}%"
            : base.StatusText;

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            PreviousDeployProgress = DeployProgress;
            if (!Lost && !IsTraining) simClock += dt;
            sprayTicksAtTickStart = BuildingSprayTicks;
            base.Tick(dt, grid, config);
            if (Lost || BuildingSprayTicks == sprayTicksAtTickStart) ReleaseSupplier();   // 이번 틱에 안 쐈다 — 대주기 끝
        }

        /// <summary>
        /// 물 대주기(2026-12-21 · 사람 결정) — 사다리를 편 채 쏠 때, 대주기 거리(30m) 안에 정차했고(움직임 0) 자기 불에 안 쏘고(작업 중 아님) 물이 있는
        /// 일반 소방차 중 물이 가장 많은 차의 물을 분사량만큼 쓴다(같으면 목록 앞 차). 그 차 물이 다하면 같은 틱에 다음 차로 · 아무도 없을 때만 자기 물.
        /// </summary>
        protected override float DrawSprayWater(float wanted)
        {
            float got = 0f;
            if (Ladder == LadderState.Deployed)
            {
                for (int guard = 0; guard < 16 && got < wanted - 1e-5f; guard++)
                {
                    FireTruck s = PickSupplier();
                    if (s == null) break;
                    float given = s.GiveWater(wanted - got);
                    if (s.Water <= 0f) s.RememberReturnFire(DeployedOn);   // 대주다 비운 차는 이 불로 돌아온다
                    got += given;
                    SuppliedLitres += given;
                    if (given <= 0f) break;
                }
            }
            else ReleaseSupplier();
            if (got < wanted - 1e-5f)
            {
                float own = base.DrawSprayWater(wanted - got);
                OwnLitresUsed += own;
                got += own;
            }
            return got;
        }

        private FireTruck PickSupplier()
        {
            // 지금 대주는 차가 아직 조건에 맞고 물이 있으면 그 차를 계속 쓴다 — 물이 0이 되거나 조건을 벗어나야 다음 차로(사람 결정 · 틱마다 물 많은 차로 갈아타지 않는다).
            FireTruck best = Supplier != null && CanSupply(Supplier) ? Supplier : null;
            if (best == null && Peers != null)
                foreach (FireTruck q in Peers)
                    if (CanSupply(q) && (best == null || q.Water > best.Water)) best = q;
            if (best != Supplier)
            {
                if (Supplier != null && best != null) SupplySwitches++;
                if (Supplier != null && Supplier.SupplyingTo == this) Supplier.SupplyingTo = null;
                Supplier = best;
                if (best != null) best.SupplyingTo = this;
            }
            return best;
        }

        /// <summary>대줄 수 있는 차 — 일반 소방차 · 정차(움직임 0 · 출동 · 복귀 · 충전 · 이탈 아님) · 자기 불에 안 쏨 · 물 있음 · 사다리차와 대주기 거리 안.</summary>
        private bool CanSupply(FireTruck q) =>
            q != this && q is not LadderTruck && !q.Lost && !q.IsTraining && !q.IsStored && q.Water > 0f &&
            q.Velocity.sqrMagnitude <= 1e-8f &&
            q.Activity is not (TruckActivity.Suppressing or TruckActivity.Slowing or TruckActivity.Moving or TruckActivity.Returning or TruckActivity.Refilling or TruckActivity.Evacuating) &&
            Vector2.Distance(q.Position, Position) <= supplyRangeCells + 1e-4f;

        private void ReleaseSupplier()
        {
            if (Supplier == null) return;
            if (Supplier.SupplyingTo == this) Supplier.SupplyingTo = null;
            Supplier = null;
        }


        /// <summary>
        /// 모드별 행동 전 — 접는 중이면 끝날 때까지 선다. 펴는 중 · 편 상태인데 계속 그 건물에서 일할 수 없으면(사람 명령 · 불 꺼짐 · 물 없음 ·
        /// 닿지 않음) 접기를 시작하고 선다. 계속 일할 수 있으면 평소 자동 태세로 넘긴다(그 안에서 <see cref="ReadyToSprayBuilding"/>가 펴기를 마저 한다).
        /// </summary>
        protected override bool HoldInPlace(float dt, FireGrid grid, SimConfig config)
        {
            if (Ladder == LadderState.Stowing) { AdvanceStow(dt, config); return true; }
            if (Ladder == LadderState.Stowed) return false;
            bool keep = InAutoStance && DeployedOn is { IsBurning: true } && Water > 0f &&
                        ReachesFireHeight(DeployedOn, config) && grid.ReachesBuilding(Position, DeployedOn, grid.SprayRangeCells(config)) &&
                        (FocusBuilding == null || FocusBuilding == DeployedOn || !FocusBuilding.IsBurning);
            if (keep) return false;
            Ladder = LadderState.Stowing;
            AdvanceStow(dt, config);
            return true;
        }

        private void AdvanceStow(float dt, SimConfig config)
        {
            Activity = TruckActivity.Stowing;
            DeployProgress = Mathf.Max(0f, DeployProgress - dt / config.LadderStowSimSeconds);
            if (DeployProgress > 0f) return;
            Ladder = LadderState.Stowed;
            DeployedOn = null;
            StowsCompleted++;
            Activity = TruckActivity.Idle;
        }

        /// <summary>건물에 닿는 자리에 섰다 — 다 펴야 뿌린다. 다른 건물을 겨누고 있었으면(같은 자리에서 닿는 다음 불) 그대로 그쪽으로 돌린다.</summary>
        protected override bool ReadyToSprayBuilding(Building building, float dt, FireGrid grid, SimConfig config)
        {
            if (Ladder == LadderState.Deployed)
            {
                DeployedOn = building;
                if (FirstSprayAfterDeploySimTime < 0f && LastDeployStartSimTime >= 0f) FirstSprayAfterDeploySimTime = simClock;
                return true;
            }
            if (Ladder == LadderState.Stowed)
            {
                Ladder = LadderState.Deploying;
                DeployStarts++;
                LastDeployStartSimTime = simClock;
                FirstSprayAfterDeploySimTime = -1f;
            }
            DeployedOn = building;
            DeployProgress = Mathf.Min(1f, DeployProgress + dt / config.LadderDeploySimSeconds);
            Activity = TruckActivity.Deploying;
            if (DeployProgress >= 1f) Ladder = LadderState.Deployed;
            return false;
        }

        /// <summary>검사 · 실행기 전용 — 사다리 자세를 강제한다(캡처).</summary>
        public void SetLadderForTest(LadderState state, float progress, Building on)
        {
            Ladder = state;
            DeployProgress = PreviousDeployProgress = Mathf.Clamp01(progress);
            DeployedOn = on;
        }
    }
}
