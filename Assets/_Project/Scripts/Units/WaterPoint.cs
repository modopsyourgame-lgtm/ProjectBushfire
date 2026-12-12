using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>급수 지점. 도로·하천 위에 놓인다.</summary>
    public class WaterPoint
    {
        public readonly Vector2Int Cell;

        /// <summary>도시 도로의 소화전인가(도시 화재 1단계). 급수 지점보다 빨리 채운다 · 작은 파란 점으로 그린다.</summary>
        public readonly bool IsHydrant;

        public WaterPoint(Vector2Int cell, bool isHydrant = false)
        {
            Cell = cell;
            IsHydrant = isHydrant;
        }

        public Vector2 Center => new Vector2(Cell.x + 0.5f, Cell.y + 0.5f);
    }
}
