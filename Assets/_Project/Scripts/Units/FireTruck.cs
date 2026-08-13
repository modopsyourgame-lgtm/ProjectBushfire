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
        private enum TruckState { Idle, MovingTo, ApproachTarget, Spraying, GoingToWater, Refilling }

        private TruckState state = TruckState.Idle;
        private Vector2Int targetCell;
        private WaterPoint refillPoint;
        private float sprayElapsed;
        private bool warnedIneffective;

        private readonly List<Vector2Int> path = new();
        private int pathIndex;

        public float Water { get; private set; }
        public float WaterCapacity { get; private set; }

        /// <summary>남은 이동 경로. 렌더러가 선으로 그린다.</summary>
        public IReadOnlyList<Vector2Int> Path => path;
        public int PathIndex => pathIndex;

        /// <summary>이번 살수가 간접공격(미착화 셀 예방 살수)인지.</summary>
        public bool IndirectMode { get; private set; }

        public FireTruck(Vector2 startPosition, SimConfig config, System.Random rng)
        {
            Name = AussieNames.NextTanker(rng);
            Position = startPosition;
            WaterCapacity = config.TruckWaterCapacity;
            Water = WaterCapacity;
        }

        /// <summary>차량이 불에 갇히면 소실된다.</summary>
        protected override void OnCasualty(SimConfig config)
        {
            Lost = true;
            state = TruckState.Idle;
            Debug.LogError($"[소실] {Name} 화재에 갇혀 소실.");
        }

        public override bool HasOrderTarget => state != TruckState.Idle;

        public override Vector2Int OrderTarget =>
            state == TruckState.GoingToWater && refillPoint != null ? refillPoint.Cell : targetCell;

        public override string StatusText => Lost ? "소실됨" : state switch
        {
            TruckState.MovingTo => $"이동 중 → ({targetCell.x},{targetCell.y})",
            TruckState.ApproachTarget => $"살수 위치로 접근 → ({targetCell.x},{targetCell.y})",
            TruckState.Spraying => IndirectMode
                ? $"예방 살수 ({targetCell.x},{targetCell.y})"
                : $"직접공격 ({targetCell.x},{targetCell.y})",
            TruckState.GoingToWater => "급수 지점으로 이동 중",
            TruckState.Refilling => "급수 중",
            _ => Water <= 0f ? "대기 (물 없음 — 급수 필요)" : "대기",
        };

        /// <summary>
        /// 순수 이동. 물을 쓰지 않는다.
        /// 우클릭은 항상 이 명령이어야 한다 — 되돌릴 수 없는 자원이 실수로 나가면 안 된다.
        /// </summary>
        public void OrderMove(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            targetCell = cell;
            refillPoint = null;
            SetPath(route);
            state = TruckState.MovingTo;
        }

        /// <summary>살수 명령. path가 비어 있으면 직선으로 접근한다.</summary>
        public void OrderSpray(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            targetCell = cell;
            refillPoint = null;
            sprayElapsed = 0f;
            warnedIneffective = false;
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
            if (Lost) return;
            UpdateDanger(dt, grid, config);

            // 목표가 아직 안 붙었으면 예방 살수다. 사거리가 길어 화선에서 떨어져 작업할 수 있다.
            IndirectMode = grid.InBounds(targetCell.x, targetCell.y) &&
                           grid.GetCell(targetCell.x, targetCell.y).state == CellState.Unburnt;
            float range = IndirectMode ? config.IndirectRangeCells : config.SprayRangeCells;

            switch (state)
            {
                case TruckState.MovingTo:
                    if (Vector2.Distance(Position, CellCenter(targetCell)) <= 0.6f)
                    {
                        path.Clear();
                        state = TruckState.Idle;
                        break;
                    }
                    FollowRoute(CellCenter(targetCell), dt, grid, config);
                    break;

                case TruckState.ApproachTarget:
                    if (Vector2.Distance(Position, CellCenter(targetCell)) <= range)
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

            if (IndirectMode)
            {
                // 예방 살수: 열은 못 깎지만 수분을 올려 착화를 늦춘다.
                grid.ApplyWater(targetCell.x, targetCell.y,
                                config.IndirectMoistureGain * fraction, 0f);
            }
            else
            {
                // 직접공격: 부은 물이 진화 진행도로 쌓인다. 강도가 높을수록 더 많이 필요하고,
                // 극한이면 아예 오르지 않는다 — 물이 닿기 전에 증발한다.
                FireIntensityGrade grade = grid.GradeAt(targetCell.x, targetCell.y);
                bool progressed = grid.ApplySuppressionWater(targetCell.x, targetCell.y, waterUsed);

                grid.ApplyWater(targetCell.x, targetCell.y,
                                config.SprayMoistureGain * fraction,
                                config.SprayHeatReduction * fraction
                                    * config.SuppressionEffectiveness(grade));

                if (!progressed && !warnedIneffective)
                {
                    warnedIneffective = true;
                    Debug.LogWarning($"[{Name}] 강도 {FireIntensityNames.Of(grade)} — " +
                                     "진화 불가. 물이 증발한다. 물러나서 앞을 막을 것.");
                }
            }

            sprayElapsed += slice;
            if (sprayElapsed >= duration) state = TruckState.Idle;
        }
    }
}
