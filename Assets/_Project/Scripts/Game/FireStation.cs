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
    }
}
