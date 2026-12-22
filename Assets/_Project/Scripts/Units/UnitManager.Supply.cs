using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>
    /// 사다리차에 물 대주기 명단(2026-12-23 · 사람 결정 — 한 대에서 최대 3대로). 유닛 틱 앞에서 사다리차마다 대줄 일반 소방차를 정한다.
    ///   · 대상: 사다리를 편(펴는 중 포함) 고층 불. 사다리차가 아직 안 왔으면 대줄 차도 없다(모두 직접 쏜다).
    ///   · 순서: 그 불에 쏘던 차(물이 많은 순) → 그 불로 가던 차 → 30m 안에 그냥 선 차. 한 번 대주기를 맡은 차는 물이 떨어지거나 다른 일이 생길 때까지 남는다.
    ///   · 빈 자리는 다음 틱에 위 순서로 채운다. 저장하지 않는다(불러온 뒤 다시 고른다).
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
                    if (q.SupplyLadder == ladder && fire != null && i < slots && q.CanKeepSupplying(fire)) continue;
                    if (q.SupplyLadder == ladder) q.SupplyLadder = null;
                    roster.RemoveAt(i);
                }
                if (fire == null) continue;
                while (roster.Count < slots)
                {
                    FireTruck best = null;
                    int bestRank = int.MaxValue;
                    float bestWater = 0f;
                    foreach (FireTruck q in trucks)
                    {
                        if (q.SupplyLadder != null) continue;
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
    }
}
