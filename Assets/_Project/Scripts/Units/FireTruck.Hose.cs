using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 호스 직접 연결(2026-12-23 · claude/railway · 사람 결정). 연결 = 플레이어의 의도라 저장하고, 물이 흐르는지는 틱마다 다시 정한다.
    ///   · 사다리차 · 첫 소방차 상대는 「따라가는 대주기」(<see cref="FireTruck.AssignedLadder"/> · <see cref="FireTruck.AssignedTruck"/>) — 채우러 다녀와도 돌아온다.
    ///   · 급수차의 둘째 · 셋째 소방차 상대는 <see cref="ExtraHoses"/> — 30m 안에 있을 때만 흐른다.
    /// </summary>
    public partial class FireTruck
    {
        /// <summary>급수차의 둘째 · 셋째 상대(일반 소방차). 다른 명령이면 비운다.</summary>
        internal readonly List<FireTruck> ExtraHoses = new();
        public IReadOnlyList<FireTruck> ExtraHoseTargets => ExtraHoses;

        /// <summary>플레이어가 직접 끊은 상대(차 · 소화전) — 급수차가 다시 움직이거나 다시 이을 때까지 저절로 안 붙는다.</summary>
        internal readonly HashSet<object> HoseBlocked = new();

        /// <summary>지금 호스를 이어 물을 받는 일반 소방차(틱마다 <see cref="UnitManager"/>가 정한다 · 저장 안 함).</summary>
        internal readonly List<FireTruck> Served = new();

        /// <summary>지금 호스를 이은 일반 소방차(검사 · 화면용).</summary>
        public IReadOnlyList<FireTruck> ServedTrucks => Served;

        /// <summary>계기 — 일반 소방차에 넘긴 물(L · 사다리차 몫은 사다리차의 SuppliedLitres가 센다).</summary>
        public float LitresToTrucks { get; internal set; }

        /// <summary>그릴 호스 — 지금 흐르는 상대와, 직접 이어 둔(range 안에 둘 다 선) 상대.</summary>
        public void CollectHoseTargets(List<FireTruck> into, float range)
        {
            into.Clear();
            if (this is not LadderTruck && SupplyingTo != null && SupplyingTo.IsConnected(this)) into.Add(SupplyingTo);
            foreach (FireTruck served in Served) into.Add(served);
            void Waiting(FireTruck target)
            {
                if (target != null && !target.Lost && !into.Contains(target) && Velocity.sqrMagnitude <= 1e-8f && target.Velocity.sqrMagnitude <= 1e-8f &&
                    Vector2.Distance(Position, target.Position) <= range + 1e-3f) into.Add(target);
            }
            Waiting(AssignedLadder);
            Waiting(AssignedTruck);
            foreach (FireTruck extra in ExtraHoses) Waiting(extra);
        }

        /// <summary>움직이는 중 — 호스를 못 잇는다.</summary>
        internal bool HoseMoving =>
            Velocity.sqrMagnitude > 1e-8f || mode is Mode.PlayerMove or Mode.ReturningToGarage or Mode.Evacuating ||
            (RefillMode && HydrantPoint == null) || returningFromRefill ||
            Activity is TruckActivity.Moving or TruckActivity.Returning or TruckActivity.Evacuating or TruckActivity.Slowing;

        /// <summary>지금 선 자리에서 대준다(직접 이은 호스 — 차를 옮기지 않는다). 상대가 움직이면 따라간다.</summary>
        internal void AdoptSupplyStand(Vector2 anchor)
        {
            hasSupplyStand = true;
            standPos = Position;
            standCell = CurrentCell;
            supplyAnchor = anchor;
            supplyStuckSeconds = 0f;
        }

        /// <summary>대주던 상대(사다리차 또는 소방차)를 직접 끊는다.</summary>
        internal void DisconnectSupply(FireTruck target)
        {
            if (this is WaterTender) HoseBlocked.Add(target);
            ExtraHoses.Remove(target);
            if (AssignedTruck == target)
            {
                AssignedTruck = null;
                if (ExtraHoses.Count > 0) { var next = ExtraHoses[0]; ExtraHoses.RemoveAt(0); AssignSupplyTruck(next); AdoptSupplyStand(next.ParkTarget); }
                else { supportBuilding = null; hasSupplyStand = false; hasStand = false; }
            }
            if (AssignedLadder == target) AssignedLadder = null;
            if (target is LadderTruck ladder)
            {
                ladder.Roster.Remove(this);
                if (SupplyLadder == ladder) { SupplyLadder = null; supportBuilding = null; hasSupplyStand = false; hasStand = false; }
                if (SupplyingTo == ladder) SupplyingTo = null;
            }
            if (Served.Remove(target) && target.TenderSource == this) target.TenderSource = null;
        }
    }
}
