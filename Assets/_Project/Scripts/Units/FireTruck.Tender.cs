using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 급수차 쪽 규칙(2026-12-23 · claude/supply-click) — 지정한 일반 소방차 따라가기 · 급수차의 자동 태세.
    /// 물을 대는 일 자체는 <see cref="UnitManager"/>가 틱 끝에 정한다.
    /// </summary>
    public partial class FireTruck
    {
        /// <summary>사람이 「이 소방차에 대줘라」고 정한 일반 소방차(급수차만). 없으면 null.</summary>
        public FireTruck AssignedTruck { get; private set; }

        /// <summary>이번 틱에 이 차에 물을 넘기는 차(급수차 · 「급수」로 이은 소방차 — 틱마다 정한다 · 저장 안 함). 없으면 null.</summary>
        public FireTruck TenderSource { get; internal set; }

        /// <summary>
        /// 노란 원(30m)이 보이고 원 안의 차에 저절로 대주는 상태 — 멈춘 급수차에 물이 있다(2026-12-23 claude/crew-entry · 사람 결정).
        /// 화면(원)과 규칙(자동 연결)이 이 한 곳을 읽는다.
        /// </summary>
        public bool TenderRangeShown => this is WaterTender && !Lost && !IsStored && !IsTraining && Water > 0f && !HoseMoving;

        /// <summary>다른 차에서 물을 받는다.</summary>
        internal void ReceiveWater(float amount) => Water = Mathf.Min(WaterCapacity, Water + Mathf.Max(0f, amount));

        /// <summary>「이 소방차에 대줘라」 — 급수차 · 일반 소방차(직접 「급수」)가 받는다. 하던 명령을 접고 자동 태세로 그 차를 따라간다.</summary>
        internal bool AssignSupplyTruck(FireTruck target)
        {
            if (this is LadderTruck || Lost || IsTraining || target == null || target == this || target.Lost || target is WaterTender or LadderTruck) return false;
            if (target.AssignedTruck == this || target.ExtraHoses.Contains(this)) target.DisconnectSupply(this);   // 서로 물고 물리지 않게
            EnterSupplyDuty();
            AssignedTruck = target;
            assignedReturnMark = target.BaseReturns;
            commandAnchor = target.Position;
            return true;
        }

        /// <summary>대주기 지정을 받을 때 — 하던 명령 · 자리 · 경로를 접는다.</summary>
        private void EnterSupplyDuty()
        {
            ForgetReturnFire();
            ClearStand();
            focusBuilding = null;
            orderedSpray = null;
            AssignedLadder = null;
            AssignedTruck = null;
            workedBuilding = null;
            workedFire = false;
            returningFromRefill = false;
            refillPoint = null;
            path.Clear();
            pathIndex = 0;
            pathVersion++;
            mode = Mode.Auto;
            supplyRetrySeconds = 0f;
            if (Activity != TruckActivity.Refilling) Activity = TruckActivity.Idle;
        }

        /// <summary>자동 대주기 — 급수차가 이 사다리차 명단에 저절로 들 수 있나(멈춰 있고 30m 안).</summary>
        internal bool CanAutoSupply(LadderTruck ladder, Building fire, float range, FireGrid grid) =>
            this is WaterTender && !HoseBlocked.Contains(ladder) && !(hoseRefusedAt == ladder.ParkTarget && hoseRefusedFire == fire.Id) && !Lost && !IsTraining && !IsStored && AssignedLadder == null && AssignedTruck == null &&
            (Water > 0f || HydrantPoint != null) && AtOwnDuty && Velocity.sqrMagnitude <= 1e-8f &&
            Activity is not (TruckActivity.Moving or TruckActivity.Returning or TruckActivity.Refilling or TruckActivity.Evacuating) &&
            Vector2.Distance(Position, ladder.Position) <= range && grid.SightClear(Position, ladder.Position, null);

        /// <summary>
        /// 급수차의 자동 태세(지정 · 사다리차 명단이 아닐 때). 호스를 이었으면 선다. 맡던 불이 꺼지면 150m 안 다음 불 곁으로, 없으면 기지로.
        /// 맡은 불에서 멀면(채우고 돌아온 때) 그 불 앞 도로까지 간다 — 일반 소방차와 같은 규칙.
        /// </summary>
        private void TickTender(float dt, FireGrid grid, SimConfig config)
        {
            var tender = (WaterTender)this;
            Building job = focusBuilding is { IsBurning: true } ? focusBuilding : tender.ServingFire;
            if (job != null && UsesBaseFlow(grid)) { workedFire = true; workedBuilding = job; }
            if (tender.Served.Count > 0)
            {
                path.Clear();
                Activity = TruckActivity.Idle;
                IdleReason = "물 대주는 중";
                return;
            }

            if (UsesBaseFlow(grid) && workedFire && workedBuilding is not { IsBurning: true })
            {
                Vector2 origin = workedBuilding != null ? workedBuilding.Footprint.center : Position;
                workedBuilding = null;
                if (grid.Buildings != null && grid.Buildings.TryFindForTruck(Position, origin, config.CityTruckNextFireRadiusCells, out Building next, out _))
                    workedBuilding = next;
                else if (CurrentCell != StorageStation.EntranceCell) { BeginReturnToBase(grid, config); return; }
                else workedFire = false;
            }

            float sprayRange = grid.SprayRangeCells(config);
            if (workedBuilding is { IsBurning: true } b && BuildingFires.DistanceTo(b, Position) > sprayRange + config.TenderHoseCells)
            {
                Activity = TruckActivity.Moving;
                if (TraverseGarageExit(dt, grid, config)) return;
                if (!DriveToStand(grid, config, b.Footprint, false, sprayRange, dt, b)) StandIdle();
                return;
            }
            path.Clear();
            Activity = TruckActivity.Idle;
            IdleReason = "대기";
        }
    }
}
