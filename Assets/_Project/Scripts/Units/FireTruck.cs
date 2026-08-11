using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 소방차 1대. 전술 A(직접공격 = 살수) 담당이자 대원의 이동 수단.
    /// 우클릭 명령은 "접근 후 살수" 하나로 통일한다. 사거리 밖이면 붙을 때까지 이동하고,
    /// 들어오면 뿌린다. 급수 지점을 찍으면 대신 급수하러 간다.
    /// </summary>
    public class FireTruck : Unit
    {
        private enum TruckState { Idle, ApproachTarget, Spraying, GoingToWater, Refilling }

        private TruckState state = TruckState.Idle;
        private Vector2Int targetCell;
        private WaterPoint refillPoint;
        private float sprayElapsed;

        private readonly List<Vector2Int> path = new();
        private int pathIndex;

        public float Water { get; private set; }
        public float WaterCapacity { get; private set; }

        /// <summary>남은 이동 경로. 렌더러가 선으로 그린다.</summary>
        public IReadOnlyList<Vector2Int> Path => path;
        public int PathIndex => pathIndex;

        public FireTruck(Vector2 startPosition, SimConfig config)
        {
            Name = "소방차";
            Position = startPosition;
            WaterCapacity = config.TruckWaterCapacity;
            Water = WaterCapacity;
        }

        public override bool HasOrderTarget =>
            state == TruckState.ApproachTarget || state == TruckState.Spraying ||
            state == TruckState.GoingToWater;

        public override Vector2Int OrderTarget =>
            state == TruckState.GoingToWater && refillPoint != null ? refillPoint.Cell : targetCell;

        public override string StatusText => state switch
        {
            TruckState.ApproachTarget => $"이동 중 → ({targetCell.x},{targetCell.y})",
            TruckState.Spraying => $"살수 중 ({targetCell.x},{targetCell.y})",
            TruckState.GoingToWater => "급수 지점으로 이동 중",
            TruckState.Refilling => "급수 중",
            _ => Water <= 0f ? "대기 (물 없음 — 급수 필요)" : "대기",
        };

        /// <summary>살수 명령. path가 비어 있으면 직선으로 접근한다.</summary>
        public void OrderSpray(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            targetCell = cell;
            refillPoint = null;
            sprayElapsed = 0f;
            SetPath(route);
            state = TruckState.ApproachTarget;
        }

        /// <summary>급수 명령.</summary>
        public void OrderRefill(WaterPoint point, IReadOnlyList<Vector2Int> route)
        {
            refillPoint = point;
            targetCell = point.Cell;
            SetPath(route);
            state = TruckState.GoingToWater;
        }

        private void SetPath(IReadOnlyList<Vector2Int> route)
        {
            path.Clear();
            pathIndex = 0;
            if (route != null) path.AddRange(route);
        }

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            switch (state)
            {
                case TruckState.ApproachTarget:
                    if (Vector2.Distance(Position, CellCenter(targetCell)) <= config.SprayRangeCells)
                    {
                        path.Clear();
                        state = TruckState.Spraying;
                        sprayElapsed = 0f;
                        break;
                    }
                    FollowRoute(CellCenter(targetCell), dt, grid, config);
                    break;

                case TruckState.Spraying:
                    TickSpray(dt, grid, config);
                    break;

                case TruckState.GoingToWater:
                    if (refillPoint == null) { state = TruckState.Idle; break; }
                    if (Vector2.Distance(Position, refillPoint.Center) <= config.WaterPointRadiusCells)
                    {
                        path.Clear();
                        state = TruckState.Refilling;
                        break;
                    }
                    FollowRoute(refillPoint.Center, dt, grid, config);
                    break;

                case TruckState.Refilling:
                    Water = Mathf.Min(WaterCapacity, Water + config.WaterPointRefillPerSecond * dt);
                    if (Water >= WaterCapacity) state = TruckState.Idle;
                    break;
            }
        }

        /// <summary>경로가 남아 있으면 웨이포인트를 따라, 없으면 목표로 직선 이동.</summary>
        private void FollowRoute(Vector2 finalTarget, float dt, FireGrid grid, SimConfig config)
        {
            while (pathIndex < path.Count)
            {
                if (!MoveToward(CellCenter(path[pathIndex]), config.TruckSpeedCellsPerSecond,
                                dt, grid, config, true))
                    return;

                pathIndex++;   // 이번 웨이포인트 도착 — 다음 칸으로
                return;
            }

            MoveToward(finalTarget, config.TruckSpeedCellsPerSecond, dt, grid, config, true);
        }

        /// <summary>
        /// 살수는 지정 시간에 걸쳐 조금씩 적용된다.
        /// 시간에 비례해 나눠 넣으므로 도중에 물이 떨어지면 그만큼만 효과가 남는다.
        /// </summary>
        private void TickSpray(float dt, FireGrid grid, SimConfig config)
        {
            if (Water <= 0f)
            {
                state = TruckState.Idle;
                Debug.Log("[소방차] 물이 떨어졌다. 급수 지점을 우클릭할 것.");
                return;
            }

            float duration = config.SprayDurationSeconds;
            float slice = Mathf.Min(dt, duration - sprayElapsed);
            if (slice <= 0f) { state = TruckState.Idle; return; }

            float fraction = slice / duration;
            float waterUsed = Mathf.Min(Water, config.SprayWaterPerCell * fraction);
            Water -= waterUsed;

            grid.ApplyWater(targetCell.x, targetCell.y,
                            config.SprayMoistureGain * fraction,
                            config.SprayHeatReduction * fraction);

            sprayElapsed += slice;
            if (sprayElapsed >= duration) state = TruckState.Idle;
        }
    }
}
