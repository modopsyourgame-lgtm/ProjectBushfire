using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 유닛 공통. 위치는 격자 좌표(셀 단위, 소수 허용)로 들고 있고 월드 좌표를 모른다.
    /// 렌더 레이어가 격자 좌표를 화면으로 옮긴다.
    /// </summary>
    public abstract class Unit
    {
        /// <summary>격자 좌표. (0,0)이 왼쪽 아래 셀의 중심.</summary>
        public Vector2 Position;

        public string Name { get; protected set; }

        /// <summary>HUD에 그대로 찍히는 현재 작업 설명.</summary>
        public abstract string StatusText { get; }

        /// <summary>명령 목표 표식을 그릴지. 없으면 렌더러가 생략한다.</summary>
        public virtual bool HasOrderTarget => false;
        public virtual Vector2Int OrderTarget => CurrentCell;

        public Vector2Int CurrentCell =>
            new Vector2Int(Mathf.FloorToInt(Position.x), Mathf.FloorToInt(Position.y));

        public abstract void Tick(float dt, FireGrid grid, SimConfig config);

        /// <summary>목표로 한 걸음 이동한다. 도착했으면 true.</summary>
        protected bool MoveToward(Vector2 target, float speedCellsPerSecond, float dt,
                                  FireGrid grid, SimConfig config, bool useRoads)
        {
            Vector2 delta = target - Position;
            float distance = delta.magnitude;
            if (distance < 0.01f) return true;

            Vector2Int cell = CurrentCell;
            float terrain = useRoads ? grid.VehicleSpeedMultiplierAt(cell.x, cell.y) : 1f;
            float step = speedCellsPerSecond * terrain * dt;

            if (step >= distance) { Position = target; return true; }

            Position += delta / distance * step;
            return false;
        }

        /// <summary>셀 중심의 격자 좌표. 정수 셀에 0.5를 더한 값.</summary>
        protected static Vector2 CellCenter(Vector2Int cell) =>
            new Vector2(cell.x + 0.5f, cell.y + 0.5f);
    }
}
