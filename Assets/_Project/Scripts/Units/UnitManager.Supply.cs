using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 사다리차에 물 대주기 명단(2026-12-23 · 사람 결정 — 한 대에서 최대 3대로). 유닛 틱 앞에서 사다리차마다 대줄 일반 소방차를 정한다.
    ///   · 대상: 사다리를 편(펴는 중 포함) 고층 불. 사다리차가 아직 안 왔으면 대줄 차도 없다(모두 직접 쏜다).
    ///   · 순서: 그 불에 쏘던 차(물이 많은 순) → 그 불로 가던 차 → 30m 안에 그냥 선 차. 한 번 대주기를 맡은 차는 물이 떨어지거나 다른 일이 생길 때까지 남는다.
    ///   · 빈 자리는 다음 틱에 위 순서로 채운다. 자동으로 맡긴 것은 저장하지 않는다(불러온 뒤 다시 고른다).
    ///   · 사람이 사다리차를 우클릭해 정한 차(2026-12-23 · claude/supply-click)는 불이 없어도 · 채우러 가 있어도 명단에 남는다(저장한다).
    ///   · 급수차도 3자리에 센다. 급수차는 30m 안에 멈춰 서면 저절로 들고, 자리가 찼으면 일반 소방차 한 대가 비우고 직접 쏜다.
    ///   · 일반 소방차에 대주는 급수차 호스(<see cref="UpdateTenderHoses"/>)는 유닛 틱이 끝난 뒤에 잇는다.
    /// </summary>
    public partial class UnitManager
    {
        private void UpdateSupplyRosters(FireGrid grid)
        {
            if (ladders.Count == 0 || !grid.CityControls) return;
            int slots = config.LadderSupplierSlots;
            float range = config.LadderSupplyRangeCells;
            foreach (LadderTruck ladder in ladders)
            {
                Building fire = ladder.SupplyFire;
                List<FireTruck> roster = ladder.Roster;
                for (int i = roster.Count - 1; i >= 0; i--)
                {
                    FireTruck q = roster[i];
                    if (q.AssignedLadder == ladder && !q.Lost) continue;
                    if (q.AssignedLadder == null && q.SupplyLadder == ladder && fire != null && i < slots && q.CanKeepSupplying(fire)) continue;
                    if (q.SupplyLadder == ladder) q.SupplyLadder = null;
                    roster.RemoveAt(i);
                }
                foreach (FireTruck q in groundTrucks)
                {
                    if (q.AssignedLadder != ladder || q.Lost) continue;
                    if (!roster.Contains(q)) roster.Add(q);
                    q.SupplyLadder = q.AtOwnDuty ? ladder : null;   // 급수 가는 동안은 호스를 안 잇는다(자리는 남는다)
                }
                while (roster.Count > slots && PickBumpable(ladder, null) is { } extra) Bump(grid, ladder, extra);
                if (fire == null) continue;
                foreach (WaterTender tender in tenders)
                {
                    if (tender.SupplyLadder != null || roster.Contains(tender) || !tender.CanKeepSupplying(fire) || !tender.CanAutoSupply(ladder, fire, range, grid)) continue;
                    if (roster.Count >= slots)
                    {
                        if (PickBumpable(ladder, null) is not { } giveUp) continue;
                        Bump(grid, ladder, giveUp);
                    }
                    tender.SupplyLadder = ladder;
                    roster.Add(tender);
                }
                while (roster.Count < slots)
                {
                    FireTruck best = null;
                    int bestRank = int.MaxValue;
                    float bestWater = 0f;
                    foreach (FireTruck q in trucks)
                    {
                        if (q.SupplyLadder != null || q.AssignedLadder != null) continue;
                        int rank = q.SupplyRank(fire, ladder, range);
                        if (rank < 0 || rank > bestRank || (rank == bestRank && q.Water <= bestWater)) continue;
                        best = q;
                        bestRank = rank;
                        bestWater = q.Water;
                    }
                    if (best == null) break;
                    best.SupplyLadder = ladder;
                    roster.Add(best);
                }
            }
        }

        /// <summary>급수차에 자리를 내줄 일반 소방차 — 자동으로 온 차 먼저, 그다음 물이 적은 차. 없으면 null.</summary>
        private static FireTruck PickBumpable(LadderTruck ladder, List<FireTruck> keep)
        {
            FireTruck best = null;
            foreach (FireTruck q in ladder.Roster)
            {
                if (q is WaterTender || (keep != null && keep.Contains(q))) continue;
                if (best == null || (q.AssignedLadder == null && best.AssignedLadder != null) ||
                    ((q.AssignedLadder == null) == (best.AssignedLadder == null) && q.Water < best.Water)) best = q;
            }
            return best;
        }

        /// <summary>그 차를 대주기 자리에서 빼고 직접 쏘게 한다(사람이 정한 차는 그 불로 명령).</summary>
        private void Bump(FireGrid grid, LadderTruck ladder, FireTruck truck)
        {
            ladder.Roster.Remove(truck);
            truck.SupplyLadder = null;
            if (truck.AssignedLadder == null) return;   // 자동으로 온 차 — 자동 태세가 그 불에 쏜다
            truck.ReleaseSupplyOrder();
            Building fire = ladder.DeployedOn is { IsBurning: true } ? ladder.DeployedOn : ladder.BuildingJob;
            if (fire == null) return;
            var spots = AllocateParkSpots(grid, new List<FireTruck> { truck }, fire, default, 0f, grid.SprayRangeCells(config), null);
            if (spots.TryGetValue(truck, out ParkSpot spot)) OrderTruckToBuilding(grid, truck, fire, spot);
        }

        /// <summary>
        /// 급수차가 일반 소방차에 잇는 호스(2026-12-23) — 유닛 틱 뒤. 멈춘 급수차마다 30m 안에서 쏘는 차(그리고 지정한 차)에 남은 호스만큼 잇고
        /// 한 대에 초당 600L까지 넘긴다. 사다리차에 이어져 있으면 호스 하나를 거기 쓴다. 소화전에 이어진 차는 건너뛴다.
        /// </summary>
        private void UpdateTenderHoses(FireGrid grid, float dt)
        {
            if (tenders.Count == 0 || !grid.CityControls) return;
            foreach (FireTruck q in groundTrucks) q.TenderSource = null;
            float range = config.TenderHoseCells;
            foreach (WaterTender tender in tenders)
            {
                var before = new List<FireTruck>(tender.Served);
                tender.Served.Clear();
                if (tender.Lost || tender.IsTraining || tender.IsStored || tender.Water <= 0f || tender.Velocity.sqrMagnitude > 1e-8f ||
                    tender.Activity is TruckActivity.Moving or TruckActivity.Returning or TruckActivity.Evacuating || !tender.AtOwnDuty) continue;
                int free = config.TenderHoseCount - (tender.SupplyingTo != null && tender.SupplyingTo.IsConnected(tender) ? 1 : 0);
                if (free <= 0) continue;
                var candidates = new List<FireTruck>();
                foreach (FireTruck q in trucks)
                {
                    if (q.Lost || q.IsTraining || q.IsStored || q.TenderSource != null || q.HydrantPoint != null || q.Velocity.sqrMagnitude > 1e-8f) continue;
                    bool wants = q.Activity == TruckActivity.Suppressing || (q == tender.AssignedTruck && q.Water < q.WaterCapacity - .5f);
                    if (!wants || Vector2.Distance(q.Position, tender.Position) > range || !grid.SightClear(tender.Position, q.Position, null)) continue;
                    candidates.Add(q);
                }
                candidates.Sort((a, b) =>
                {
                    int ra = a == tender.AssignedTruck ? 0 : before.Contains(a) ? 1 : 2, rb = b == tender.AssignedTruck ? 0 : before.Contains(b) ? 1 : 2;
                    return ra != rb ? ra.CompareTo(rb)
                        : Vector2.SqrMagnitude(a.Position - tender.Position).CompareTo(Vector2.SqrMagnitude(b.Position - tender.Position));
                });
                for (int i = 0; i < candidates.Count && i < free; i++)
                {
                    FireTruck q = candidates[i];
                    q.TenderSource = tender;
                    tender.Served.Add(q);
                    float amount = tender.GiveWater(Mathf.Min(config.TenderLitresPerSecond * dt, q.WaterCapacity - q.Water));
                    q.ReceiveWater(amount);
                    tender.LitresToTrucks += amount;
                }
            }
        }

        /// <summary>그 소화전에 호스를 댔거나 급수하러 가는 차 수(2026-12-23 — 3대까지).</summary>
        public int HydrantUsers(WaterPoint point)
        {
            int count = 0;
            foreach (FireTruck truck in groundTrucks)
                if (!truck.Lost && !truck.IsTraining && truck.HydrantClaim == point) count++;
            return count;
        }

        /// <summary>한 차를 그 사다리차의 대주기로 정한다(자리 검사는 부른 쪽 · 불러오기도 이 길).</summary>
        internal bool AssignSupply(FireTruck truck, LadderTruck ladder)
        {
            if (!truck.AssignSupply(ladder)) return false;
            foreach (LadderTruck other in ladders)
                if (other != ladder) other.Roster.Remove(truck);
            if (!ladder.Roster.Contains(truck)) ladder.Roster.Add(truck);
            truck.SupplyLadder = ladder;
            return true;
        }

        /// <summary>급수차를 그 소방차의 대주기로 정한다(불러오기용).</summary>
        internal bool AssignSupplyTruck(FireTruck tender, FireTruck target)
        {
            foreach (LadderTruck other in ladders) other.Roster.Remove(tender);
            return tender.AssignSupplyTruck(target);
        }

        /// <summary>
        /// 사다리차를 우클릭(2026-12-23) — 가까운 차부터 빈 자리(3대 · 가는 중 포함)에 대주기로 정하고, 자리가 없는 나머지는 그 사다리차가 맡은 불에 직접 쏘게 한다.
        /// 맡은 불이 없으면 사다리차 곁으로 보낸다.
        /// </summary>
        private void CommandSupply(FireGrid grid, LadderTruck ladder, List<FireTruck> movers, List<string> messages)
        {
            int slots = config.LadderSupplierSlots;
            movers.Sort((a, b) =>
            {
                bool tankA = a is WaterTender, tankB = b is WaterTender;
                if (tankA != tankB) return tankA ? -1 : 1;   // 급수차가 자리를 먼저
                bool inA = ladder.Roster.Contains(a), inB = ladder.Roster.Contains(b);
                if (inA != inB) return inA ? -1 : 1;   // 이미 이 사다리차에 대주는 차 먼저 — 새 자리를 안 쓴다
                return Vector2.SqrMagnitude(a.Position - ladder.Position).CompareTo(Vector2.SqrMagnitude(b.Position - ladder.Position));
            });
            var rest = new List<FireTruck>();
            foreach (FireTruck truck in movers)
            {
                bool full = !ladder.Roster.Contains(truck) && ladder.Roster.Count >= slots;
                // 급수차 — 자리가 찼으면 일반 소방차 한 대가 비우고 직접 쏜다.
                if (full && truck is WaterTender && PickBumpable(ladder, null) is { } giveUp)
                {
                    ladder.Roster.Remove(giveUp);
                    giveUp.SupplyLadder = null;
                    giveUp.ReleaseSupplyOrder();
                    if (!movers.Contains(giveUp)) rest.Add(giveUp);
                    full = false;
                }
                if (full || !AssignSupply(truck, ladder)) { rest.Add(truck); continue; }
                messages.Add($"{truck.Name}: {ladder.Name}에 물 대주기");
            }
            if (rest.Count == 0) return;

            Building fire = ladder.DeployedOn is { IsBurning: true } ? ladder.DeployedOn : ladder.BuildingJob;
            var at = Vector2Int.FloorToInt(ladder.Position);
            var sprayers = rest.FindAll(q => q is not WaterTender);
            var others = rest.FindAll(q => q is WaterTender);   // 3자리가 다 급수차 — 곁에 가서 선다
            if (fire == null) { others.AddRange(sprayers); sprayers.Clear(); }
            foreach (FireTruck truck in rest)
                foreach (LadderTruck other in ladders) other.Roster.Remove(truck);
            if (sprayers.Count > 0)
            {
                var spots = AllocateParkSpots(grid, sprayers, fire, default, 0f, grid.SprayRangeCells(config), null);
                foreach (FireTruck truck in sprayers)
                    if (spots.TryGetValue(truck, out ParkSpot spot)) messages.Add(OrderTruckToBuilding(grid, truck, fire, spot));
            }
            if (others.Count > 0)
            {
                var spots = AllocateParkSpots(grid, others, null, ladder.Position, 0f, float.PositiveInfinity, ladder.Position);
                foreach (FireTruck truck in others)
                    if (spots.TryGetValue(truck, out ParkSpot spot)) messages.Add(OrderTruckToSpot(grid, truck, at, spot, false));
            }
        }
    }
}
