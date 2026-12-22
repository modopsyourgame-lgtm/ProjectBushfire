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
                foreach (FireTruck q in trucks)
                {
                    if (q.AssignedLadder != ladder || q.Lost) continue;
                    if (!roster.Contains(q)) roster.Add(q);
                    q.SupplyLadder = q.AtOwnDuty ? ladder : null;   // 급수 가는 동안은 호스를 안 잇는다(자리는 남는다)
                }
                if (fire == null) continue;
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

        /// <summary>
        /// 사다리차를 우클릭(2026-12-23) — 가까운 차부터 빈 자리(3대 · 가는 중 포함)에 대주기로 정하고, 자리가 없는 나머지는 그 사다리차가 맡은 불에 직접 쏘게 한다.
        /// 맡은 불이 없으면 사다리차 곁으로 보낸다.
        /// </summary>
        private void CommandSupply(FireGrid grid, LadderTruck ladder, List<FireTruck> movers, List<string> messages)
        {
            int slots = config.LadderSupplierSlots;
            movers.Sort((a, b) =>
            {
                bool inA = ladder.Roster.Contains(a), inB = ladder.Roster.Contains(b);
                if (inA != inB) return inA ? -1 : 1;   // 이미 이 사다리차에 대주는 차 먼저 — 새 자리를 안 쓴다
                return Vector2.SqrMagnitude(a.Position - ladder.Position).CompareTo(Vector2.SqrMagnitude(b.Position - ladder.Position));
            });
            var rest = new List<FireTruck>();
            foreach (FireTruck truck in movers)
            {
                bool full = !ladder.Roster.Contains(truck) && ladder.Roster.Count >= slots;
                if (full || !AssignSupply(truck, ladder)) { rest.Add(truck); continue; }
                messages.Add($"{truck.Name}: {ladder.Name}에 물 대주기");
            }
            if (rest.Count == 0) return;

            Building fire = ladder.DeployedOn is { IsBurning: true } ? ladder.DeployedOn : ladder.BuildingJob;
            var at = Vector2Int.FloorToInt(ladder.Position);
            Dictionary<FireTruck, ParkSpot> spots = fire != null
                ? AllocateParkSpots(grid, rest, fire, default, 0f, grid.SprayRangeCells(config), null)
                : AllocateParkSpots(grid, rest, null, ladder.Position, 0f, float.PositiveInfinity, ladder.Position);
            foreach (FireTruck truck in rest)
            {
                foreach (LadderTruck other in ladders) other.Roster.Remove(truck);
                if (spots == null || !spots.TryGetValue(truck, out ParkSpot spot)) continue;
                messages.Add(fire != null ? OrderTruckToBuilding(grid, truck, fire, spot) : OrderTruckToSpot(grid, truck, at, spot, false));
            }
        }
    }
}
