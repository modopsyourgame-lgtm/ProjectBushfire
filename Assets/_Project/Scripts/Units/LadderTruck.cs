using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>사다리 상태(2026-12-20). 저장하지 않는다 — 장비는 판 사이에만 저장되고 다시 만들 때 접힌 채 기지에 선다.</summary>
    public enum LadderState { Stowed, Deploying, Deployed, Stowing }

    /// <summary>
    /// 사다리차(2026-12-20 · 사람 결정). 일반 소방차와 같은 규칙(자동 살수 · 다음 불 150m · 기지 복귀 · 충전 · 연석 정차 · 우측통행)에 셋이 더해진다.
    ///   ① 고층 불에서 소방력 5 · 물 쓰는 양은 일반 소방차의 2배(초당 400L · 2026-12-23 claude/railway · 전에는 5배). 낮은 건물은 힘 · 물 모두 1대분. 물이 모자라면 소방력도 그 비율.
    ///   ② 쏘기 전 준비 — 멈춘 뒤 받침다리를 내리고 사다리를 펴는 데 10초(1배속 실제 초), 그동안 못 움직이고 못 쏜다.
    ///   ③ 다른 곳으로 가려면(사람 명령 · 불이 꺼짐 · 물 없음 · 이탈) 접는 시간(다 편 상태에서 6초 · 펴는 도중이면 편 만큼) 뒤 출발.
    /// 시간은 시뮬 초로 센다 — 일시정지면 시뮬이 안 돌아 펴기 · 접기도 멈춘다.
    /// 물 2,000L(+ 물탱크 강화) · 수평 사거리(25m)는 일반 소방차와 같다. 몸 길이 11m · 정차 때 벽 10m 안 자리 먼저.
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

        /// <summary>대주기를 맡은 차(가는 중 포함 · 최대 3 · <see cref="UnitManager"/>가 틱마다 정한다 · 저장 안 함).</summary>
        internal readonly List<FireTruck> Roster = new();

        /// <summary>대주기를 맡은 차 수(가는 중 포함).</summary>
        public int AssignedSuppliers => Roster.Count;

        /// <summary>지금 호스가 이어져 물을 대는 차(직전 쏜 틱 기준 · 저장 안 함).</summary>
        public IReadOnlyList<FireTruck> Suppliers => connected;
        private readonly List<FireTruck> connected = new(), pool = new(), previous = new();

        /// <summary>이어진 차 중 첫 차(검사 · 화면용). 없으면 null.</summary>
        public FireTruck Supplier => connected.Count > 0 ? connected[0] : null;

        /// <summary>대주기 대상 불 — 사다리를 편(펴는 중 포함) 고층 불. 없으면 null.</summary>
        internal Building SupplyFire =>
            !Lost && !IsTraining && Ladder is LadderState.Deploying or LadderState.Deployed && DeployedOn is { IsBurning: true, HighRise: true } ? DeployedOn : null;

        /// <summary>계기 — 새로 이어진 횟수(처음 뒤) · 대주는 차에게서 받은 물(L) · 자기 탱크에서 쓴 물(L) · 편 채 물이 없어 못 뿌린 틱.</summary>
        public int SupplySwitches { get; private set; }
        public int DryTicks { get; private set; }
        private bool everConnected;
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

        public override float HighRisePower(SimConfig config) => config.HighRiseLadderPower;
        public override float SprayMultiplier(SimConfig config, Building building)
        {
            building ??= DeployedOn;
            return building == null || building.HighRise ? config.LadderSprayMultiplier : 1f;
        }
        protected override bool PowerFollowsWater => true;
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
            if (Lost || BuildingSprayTicks == sprayTicksAtTickStart) Disconnect();   // 이번 틱에 안 쐈다 — 호스를 뗀다
        }

        /// <summary>대주는 차가 이어져 있으면 소화전을 안 잡는다(그 차가 쓸 수 있게 · 2026-12-23).</summary>
        protected override bool WantsHydrant => connected.Count == 0;

        /// <summary>대주기를 맡은 차(가는 중 포함)에 물이 있다 — 자기 물이 없어도 떠나지 않는다.</summary>
        protected override bool HasWaterSupply
        {
            get
            {
                if (HydrantPoint != null) return true;
                foreach (FireTruck q in Roster)
                    if (q.SupplyLadder == this && (q.Water > 0f || q.HydrantPoint != null)) return true;
                return false;
            }
        }

        /// <summary>
        /// 물 대주기 — 사다리를 편 채 쏠 때, 맡은 차 중 30m 안에 정차한 차들이 필요한 물을 똑같이 나눠 낸다(한 대가 모자라면 남은 차가 채운다).
        /// 모자란 몫만 자기 탱크에서.
        /// </summary>
        protected override float DrawSprayWater(float wanted)
        {
            float got = 0f;
            previous.Clear();
            previous.AddRange(connected);
            connected.Clear();
            if (Ladder == LadderState.Deployed)
            {
                foreach (FireTruck q in Roster)
                    if (CanSupply(q)) connected.Add(q);
                pool.Clear();
                pool.AddRange(connected);
                while (pool.Count > 0 && got < wanted - 1e-5f)
                {
                    float share = (wanted - got) / pool.Count, before = got;
                    for (int i = pool.Count - 1; i >= 0; i--)
                    {
                        FireTruck q = pool[i];
                        float given = q.GiveWater(share);
                        got += given;
                        SuppliedLitres += given;
                        if (q.Water > 0f) continue;
                        if (q.HydrantPoint == null) q.RememberReturnFire(DeployedOn);   // 대주다 비운 차는 이 불로 돌아온다
                        pool.RemoveAt(i);
                    }
                    if (got <= before + 1e-6f) break;
                }
            }
            foreach (FireTruck q in previous)
                if (!connected.Contains(q) && q.SupplyingTo == this) q.SupplyingTo = null;
            foreach (FireTruck q in connected)
            {
                q.SupplyingTo = this;
                if (everConnected && !previous.Contains(q)) SupplySwitches++;
            }
            everConnected |= connected.Count > 0;
            if (got < wanted - 1e-5f)
            {
                float own = base.DrawSprayWater(wanted - got);
                OwnLitresUsed += own;
                got += own;
            }
            if (got <= 0f && wanted > 0f) DryTicks++;
            return got;
        }

        /// <summary>이어질 수 있는 차 — 대주기를 맡았고 · 물이 있고 · 멈춰 섰고 · 사다리차와 대주기 거리 안.</summary>
        private bool CanSupply(FireTruck q) =>
            q.SupplyLadder == this && !q.Lost && (q.Water > 0f || q.HydrantPoint != null) && q.Velocity.sqrMagnitude <= 1e-8f &&
            q.Activity is not (TruckActivity.Suppressing or TruckActivity.Moving or TruckActivity.Slowing) &&
            Vector2.Distance(q.Position, Position) <= supplyRangeCells + 1e-4f;

        /// <summary>이 차가 지금 이 사다리차에 이어져 있나.</summary>
        internal bool IsConnected(FireTruck q) => connected.Contains(q);

        private void Disconnect()
        {
            foreach (FireTruck q in connected)
                if (q.SupplyingTo == this) q.SupplyingTo = null;
            connected.Clear();
        }

        /// <summary>
        /// 모드별 행동 전 — 접는 중이면 끝날 때까지 선다. 펴는 중 · 편 상태인데 계속 그 건물에서 일할 수 없으면(사람 명령 · 불 꺼짐 · 물 없음 ·
        /// 닿지 않음) 접기를 시작하고 선다. 계속 일할 수 있으면 평소 자동 태세로 넘긴다(그 안에서 <see cref="ReadyToSprayBuilding"/>가 펴기를 마저 한다).
        /// </summary>
        protected override bool HoldInPlace(float dt, FireGrid grid, SimConfig config)
        {
            if (Ladder == LadderState.Stowing) { AdvanceStow(dt, config); return true; }
            if (Ladder == LadderState.Stowed) return false;
            bool keep = InAutoStance && DeployedOn is { IsBurning: true } && (Water > 0f || HasWaterSupply) &&
                        grid.ReachesBuilding(Position, DeployedOn, grid.SprayRangeCells(config)) &&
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
