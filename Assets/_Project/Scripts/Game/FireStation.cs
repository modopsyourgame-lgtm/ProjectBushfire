using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Game
{
    /// <summary>
    /// 소방서. 소방차가 대기하는 고정 지점이다.
    /// 여기서 발화점까지의 거리가 난이도 배율의 거리 항이다(MissionDifficulty.Evaluate).
    /// 「얼마나 빨리 보냈나」(도달 보너스)는 이 거리를 안 본다 — 발화 t=0부터 최초 직접 살수까지의
    /// 시간(Mission.ArrivalGameMinutes)이고, 소방서는 소방차의 이동 시간을 통해서만 간접으로 든다.
    /// 판마다 UnitManager.Spawn이 새로 만든다(같은 격자면 같은 셀). 판을 넘어 남는 상태는 없다.
    /// </summary>
    public class FireStation
    {
        public Vector2Int Cell { get; }
        public Vector2 Center => new Vector2(Cell.x + 0.5f, Cell.y + 0.5f);
        public Vector2Int GarageCell { get; }

        public FireStation(Vector2Int entrance, Vector2Int garageCell)
        {
            Cell = entrance;
            GarageCell = garageCell;
        }

        /// <summary>도로 위에 세운다. 출동로가 없으면 소방서가 아니다.</summary>
        public FireStation(FireGrid grid)
        {
            var center = new Vector2Int(grid.Width / 2, grid.Height / 2);
            Cell = center;

            for (int radius = 1; radius < grid.Width / 2; radius++)
            {
                for (int oy = -radius; oy <= radius; oy++)
                {
                    for (int ox = -radius; ox <= radius; ox++)
                    {
                        if (Mathf.Max(Mathf.Abs(ox), Mathf.Abs(oy)) != radius) continue;

                        int x = center.x + ox, y = center.y + oy;
                        if (!grid.IsLinearFeature(x, y)) continue;
                        if (grid.GetCell(x, y).isWater) continue;   // 하천 위에는 못 세운다

                        Cell = new Vector2Int(x, y);
                        return;
                    }
                }
            }
        }

        private static readonly Vector2Int[] Directions =
            { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down };

        public static bool TryFindGarage(FireGrid grid, SimConfig config, Vector2Int entrance,
                                         out FireStation station)
        {
            station = null;
            if (!grid.IsRoad(entrance.x, entrance.y)) return false;

            bool joinsRoad = false;
            foreach (Vector2Int direction in Directions)
            {
                Vector2Int next = entrance + direction;
                joinsRoad |= grid.IsRoad(next.x, next.y);
            }
            if (!joinsRoad) return false;

            foreach (Vector2Int direction in Directions)
            {
                Vector2Int pad = entrance + direction;
                if (!grid.InBounds(pad.x, pad.y) || grid.IsLinearFeature(pad.x, pad.y) ||
                    grid.GetCell(pad.x, pad.y).fuel == config.BuildingFuel) continue;

                station = new FireStation(entrance, pad);
                return true;
            }
            return false;
        }

        /// <summary>지도 사분면마다 도로에 붙은 후보지 하나. 같은 지도에서는 순서와 위치가 고정된다.</summary>
        public static List<FireStation> FindGarageSites(FireGrid grid, SimConfig config, FireStation main)
        {
            var sites = new List<FireStation>();
            int separation = Mathf.Max(3, Mathf.Min(grid.Width, grid.Height) / 8);
            for (int row = 0; row < 2; row++)
            {
                for (int column = 0; column < 2; column++)
                {
                    Vector2 target = new((2 * column + 1) * grid.Width * 0.25f,
                                         (2 * row + 1) * grid.Height * 0.25f);
                    FireStation best = null;
                    float bestDistance = float.PositiveInfinity;
                    for (int y = row * grid.Height / 2; y < (row + 1) * grid.Height / 2; y++)
                    {
                        for (int x = column * grid.Width / 2; x < (column + 1) * grid.Width / 2; x++)
                        {
                            var entrance = new Vector2Int(x, y);
                            float distance = ((Vector2)entrance - target).sqrMagnitude;
                            if (distance >= bestDistance || !grid.IsRoad(x, y) ||
                                (entrance - main.Cell).sqrMagnitude < separation * separation ||
                                sites.Exists(site => (site.Cell - entrance).sqrMagnitude < separation * separation) ||
                                !TryFindGarage(grid, config, entrance, out FireStation candidate)) continue;

                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                    if (best != null) sites.Add(best);
                }
            }
            return sites;
        }

        /// <summary>추가 차고의 차량은 한 도로 셀 안에서 입구 쪽에 나란히 선다.</summary>
        public Vector2 ParkingPosition(int index, int capacity)
        {
            Vector2 towardRoad = Cell - GarageCell;
            var across = new Vector2(-towardRoad.y, towardRoad.x);
            return Center - towardRoad * 0.25f + across * ((index + 0.5f) / capacity - 0.5f);
        }
    }
}
