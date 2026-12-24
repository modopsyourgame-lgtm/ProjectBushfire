using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 사다리차에 물 대주기 명단 · 소방차 호스. 유닛 틱 앞에서 사다리차마다 대줄 차를 정한다.
    /// 2026-12-23(claude/railway · 사람 결정) — <b>일반 소방차는 직접 이은 것만</b>(<see cref="UnitManager"/>의 <c>ConnectSupply</c> · 사다리차 우클릭).
    ///   · 직접 이은 차는 불이 없어도 · 채우러 가 있어도 명단에 남는다(저장한다).
    ///   · 급수차는 30m 안에 멈춰 서면 저절로 든다(빈 자리가 있을 때만 · 직접 끊은 사다리차에는 안 든다).
    ///   · 사다리차 한 대에 3대까지. 소방차에 대주는 호스(<see cref="UpdateTruckHoses"/>)는 유닛 틱이 끝난 뒤에 잇는다.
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
                    if (roster.Count >= slots) break;
                    if (tender.SupplyLadder != null || roster.Contains(tender) || !tender.CanKeepSupplying(fire) || !tender.CanAutoSupply(ladder, fire, range, grid)) continue;
                    tender.SupplyLadder = ladder;
                    roster.Add(tender);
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
        /// 소방차에 잇는 호스 — 유닛 틱 뒤. 「급수」로 이은 일반 소방차는 그 상대에게. 급수차는 멈춰 있고 물이 있으면(<see cref="FireTruck.TenderRangeShown"/>)
        /// 30m 안에 멈춘 일반 소방차 · 사다리차에 저절로 잇는다(2026-12-23 claude/crew-entry · 사람 결정): 쏘지 않아도 물이 덜 찼으면 채우고 ·
        /// 직접 이은 상대 → 사다리차 → 이미 잇던 차 → 물이 적은 차 순 · 동시에 3대(급수 명단의 사다리차 포함) · 가득 차고 안 쏘는 차는 놓는다.
        /// 직접 끊은 차는 원 밖으로 나갔다 들어오기 전까지 안 붙는다. 한 대에 초당 600L까지 · 소화전에 이어진 차는 건너뛴다 · 한 차는 틱마다 한 곳에서만 받는다.
        /// </summary>
        private void UpdateTruckHoses(FireGrid grid, float dt)
        {
            if (!grid.CityControls) return;
            var previous = new Dictionary<FireTruck, List<FireTruck>>();
            foreach (FireTruck q in groundTrucks)
            {
                q.TenderSource = null;
                if (q.Served.Count > 0) previous[q] = new List<FireTruck>(q.Served);
                q.Served.Clear();
            }
            foreach (WaterTender tender in tenders)
            {
                tender.HoseBlocked.RemoveWhere(o => o is FireTruck q && (q.Lost || Vector2.Distance(q.Position, tender.Position) > config.TenderHoseCells + 1e-4f));
                Feed(grid, dt, tender, previous, config.TenderHoseCount);
            }
            foreach (FireTruck truck in trucks)
                if (truck.AssignedTruck != null) Feed(grid, dt, truck, previous, 1);
        }

        private void Feed(FireGrid grid, float dt, FireTruck source, Dictionary<FireTruck, List<FireTruck>> previous, int hoses)
        {
            if (source is WaterTender
                    ? !source.TenderRangeShown
                    : source.Lost || source.IsTraining || source.IsStored || source.Water <= 0f || source.Velocity.sqrMagnitude > 1e-8f ||
                      source.Activity is TruckActivity.Moving or TruckActivity.Returning or TruckActivity.Evacuating || !source.AtOwnDuty) return;
            int free = hoses - (source.SupplyingTo != null && source.SupplyingTo.IsConnected(source) ? 1 : 0);
            if (free <= 0) return;
            float range = config.TenderHoseCells;
            previous.TryGetValue(source, out List<FireTruck> before);
            var candidates = new List<FireTruck>();
            bool tender = source is WaterTender;
            foreach (FireTruck q in groundTrucks)
            {
                if (q == source || q is WaterTender || (!tender && q is LadderTruck) || q.Lost || q.IsTraining || q.IsStored ||
                    q.TenderSource != null || q.HydrantPoint != null || q.HoseMoving) continue;
                if (q == source.SupplyingTo) continue;   // 급수 명단의 사다리차 — 이번 틱에 이미 이 급수차 물을 쓴다
                bool chosen = q == source.AssignedTruck || source.ExtraHoses.Contains(q) || q == source.AssignedLadder;
                bool thirsty = q.Water < q.WaterCapacity - .5f;
                bool wants = (thirsty || q.Activity == TruckActivity.Suppressing) && (chosen || (tender && !source.HoseBlocked.Contains(q)));
                if (!wants || Vector2.Distance(q.Position, source.Position) > range + 1e-4f || !grid.SightClear(source.Position, q.Position, null)) continue;
                candidates.Add(q);
            }
            int Rank(FireTruck q) => q == source.AssignedTruck || q == source.AssignedLadder ? 0 : source.ExtraHoses.Contains(q) ? 1
                : q is LadderTruck ? 2 : before != null && before.Contains(q) ? 3 : 4;
            candidates.Sort((a, b) =>
            {
                int ra = Rank(a), rb = Rank(b);
                if (ra != rb) return ra.CompareTo(rb);
                return a.Water != b.Water ? a.Water.CompareTo(b.Water)
                    : Vector2.SqrMagnitude(a.Position - source.Position).CompareTo(Vector2.SqrMagnitude(b.Position - source.Position));
            });
            for (int i = 0; i < candidates.Count && i < free; i++)
            {
                FireTruck q = candidates[i];
                q.TenderSource = source;
                source.Served.Add(q);
                float amount = source.GiveWater(Mathf.Min(config.TenderLitresPerSecond * dt, q.WaterCapacity - q.Water));
                q.ReceiveWater(amount);
                source.LitresToTrucks += amount;
            }
        }

        /// <summary>그 소화전에 호스를 댔거나 급수하러 가는 차 수(2026-12-23 — 3대까지).</summary>
        public int HydrantUsers(WaterPoint point) => HydrantUsersExcept(point, null);

        private int HydrantUsersExcept(WaterPoint point, FireTruck except)
        {
            int count = 0;
            foreach (FireTruck truck in groundTrucks)
                if (truck != except && !truck.Lost && !truck.IsTraining && truck.HydrantClaim == point) count++;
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
            if (target == null || target == tender) return false;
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
