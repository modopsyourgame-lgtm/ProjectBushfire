using UnityEngine;

namespace Bushfire.Units
{
    /// <summary>급수 지점. 도로·하천 위에 놓인다.</summary>
    public class WaterPoint
    {
        public readonly Vector2Int Cell;

        public WaterPoint(Vector2Int cell) => Cell = cell;

        public Vector2 Center => new Vector2(Cell.x + 0.5f, Cell.y + 0.5f);
    }
}
