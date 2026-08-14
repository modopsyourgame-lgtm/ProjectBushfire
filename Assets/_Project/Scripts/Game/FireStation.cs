using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Game
{
    /// <summary>
    /// 소방서. 소방차가 대기하는 고정 지점이다.
    /// 여기서 발화점까지의 거리가 난이도이자 "얼마나 빨리 보냈나"의 기준이 된다.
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
