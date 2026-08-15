using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>HUD에 그대로 찍히는 소방차 활동 상태.</summary>
    public enum TruckActivity { Idle, Suppressing, Moving, Refilling, Retreating }

    /// <summary>
    /// 소방차 1대. 대원의 이동 수단이자 진화 전력.
    ///
    /// 핵심 원칙: 항상 자동 살수 태세다. 명령이 없어도 사거리 안에 불이 있으면 뿌린다.
    /// 플레이어는 어디에 세울지만 정한다. 셀 하나씩 지시하는 방식은
    /// 차가 여러 대가 되는 순간 조작이 불가능해진다.
    /// </summary>
    public class FireTruck : Unit
    {
        private enum Mode { Auto, PlayerMove, PlayerRefill, PreventiveSpray, Retreating }

        private readonly IReadOnlyList<WaterPoint> waterPoints;
        private readonly RoadPathfinder pathfinder;
        private readonly List<Vector2Int> path = new();

        private Mode mode = Mode.Auto;
        private Vector2Int targetCell;
        private WaterPoint refillPoint;
        private int pathIndex;
        private float stopDistance = 0.6f;

        // 자동 급수를 떠나기 전 서 있던 자리. 채우고 나면 여기로 돌아온다.
        private Vector2 autoAnchor;
        private bool returningToAnchor;
        private Vector2 retreatTarget, retreatOrigin;

        // 상점 업그레이드는 생성 시점에 한 번만 읽어 박아 둔다. 매 틱 조회하지 않는 이유는
        // 화재 도중 능력치가 바뀌면 안 되기 때문 — 구매 효과는 다음 화재부터다.
        private readonly float speedMultiplier;
        private readonly float sprayRateMultiplier;

        public float Water { get; private set; }
        public float WaterCapacity { get; private set; }

        /// <summary>이번 판에 실제로 뿌린 물(L). 정산에서 비용으로 차감된다.</summary>
        public float TotalWaterUsed { get; private set; }

        /// <summary>HUD 표시용 현재 활동.</summary>
        public TruckActivity Activity { get; private set; } = TruckActivity.Idle;

        /// <summary>대기 중이라면 그 이유. 아니면 빈 문자열.</summary>
        public string IdleReason { get; private set; } = "불 없음";

        /// <summary>지금 뿌리는 대상이 미착화 셀(예방 살수)인지.</summary>
        public bool IndirectMode { get; private set; }

        public IReadOnlyList<Vector2Int> Path => path;
        public int PathIndex => pathIndex;

        public FireTruck(Vector2 startPosition, SimConfig config, System.Random rng,
                         IReadOnlyList<WaterPoint> waterPoints, RoadPathfinder pathfinder,
                         Game.PlayerProfile profile = null)
        {
            Name = AussieNames.NextTanker(rng);
            Position = startPosition;
            autoAnchor = startPosition;

            speedMultiplier = profile != null ? profile.MoveSpeedMultiplier : 1f;
            sprayRateMultiplier = profile != null ? profile.SprayRateMultiplier : 1f;

            WaterCapacity = config.TruckWaterCapacity +
                            (profile != null ? profile.WaterCapacityBonus : 0f);
            Water = WaterCapacity;

            this.waterPoints = waterPoints;
            this.pathfinder = pathfinder;
        }

        /// <summary>업그레이드가 반영된 실제 이동 속도(셀/시뮬초).</summary>
        private float SpeedOf(SimConfig config) =>
            config.TruckSpeedCellsPerSecond * speedMultiplier;

        public override bool HasOrderTarget => Activity != TruckActivity.Idle;
        public override Vector2Int OrderTarget => targetCell;

        public override string StatusText
        {
            get
            {
                if (Lost) return "소실됨";

                return Activity switch
                {
                    TruckActivity.Suppressing => IndirectMode
                        ? $"예방 살수 ({targetCell.x},{targetCell.y})"
                        : $"진화 중 ({targetCell.x},{targetCell.y})",
                    TruckActivity.Moving => $"이동 중 → ({targetCell.x},{targetCell.y})",
                    TruckActivity.Refilling => $"급수 중 {Water:F0}L",
                    TruckActivity.Retreating => "후퇴 중 (위험)",
                    _ => $"대기 — {IdleReason}",
                };
            }
        }

        protected override void OnCasualty(SimConfig config)
        {
            Lost = true;
            Activity = TruckActivity.Idle;
            Debug.LogError($"[소실] {Name} 화재에 갇혀 소실.");
        }

        // ── 플레이어 명령 (절대 우선) ──────────────────────────────
        /// <summary>
        /// 이동. 살수·급수 중이라도 즉시 중단한다.
        /// 목표가 불이면 사거리만큼 떨어진 지점에서 멈춰 자동 살수로 넘어간다.
        /// </summary>
        public void OrderMove(Vector2Int cell, IReadOnlyList<Vector2Int> route, float standoff)
        {
            targetCell = cell;
            stopDistance = standoff;
            refillPoint = null;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PlayerMove;
        }

        /// <summary>명시적 예방 살수. 미착화 셀에 수분을 넣는다.</summary>
        public void OrderPreventiveSpray(Vector2Int cell, IReadOnlyList<Vector2Int> route)
        {
            targetCell = cell;
            refillPoint = null;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PreventiveSpray;
        }

        public void OrderRefill(WaterPoint point, IReadOnlyList<Vector2Int> route)
        {
            refillPoint = point;
            targetCell = point.Cell;
            returningToAnchor = false;
            SetPath(route);
            mode = Mode.PlayerRefill;
        }

        private void SetPath(IReadOnlyList<Vector2Int> route)
        {
            path.Clear();
            pathIndex = 0;
            if (route != null) path.AddRange(route);
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;
            UpdateDanger(dt, grid, config);

            // 안전장치는 명령보다도 우선한다. 자동화 때문에 죽으면 안 된다.
            if (mode != Mode.Retreating && Danger >= config.TruckRetreatDanger)
            {
                // 위험 구역만 벗어나면 된다. 급수 지점까지 물러나면 전선에서 완전히 이탈한다.
                Vector2 away = Position - ThreatSource;
                if (away.sqrMagnitude < 0.01f) away = Vector2.up;

                retreatTarget = ThreatSource +
                                away.normalized * (ThreatRadius + config.RetreatMarginCells);
                retreatOrigin = Position;   // 안전해지면 돌아올 자리
                path.Clear();
                mode = Mode.Retreating;
                Debug.LogWarning($"[{Name}] 위험도 {Danger:F0} — " +
                                 $"위험 구역 밖 {ThreatRadius + config.RetreatMarginCells:F0}셀 지점으로 후퇴.");
            }

            switch (mode)
            {
                case Mode.Retreating: TickRetreat(dt, grid, config); break;
                case Mode.PlayerMove: TickPlayerMove(dt, grid, config); break;
                case Mode.PlayerRefill: TickPlayerRefill(dt, grid, config); break;
                case Mode.PreventiveSpray: TickPreventive(dt, grid, config); break;
                default: TickAuto(dt, grid, config); break;
            }
        }

        /// <summary>
        /// 기본 태세. 사거리 안의 불을 알아서 잡고, 조금 벗어난 불은 다가가서 잡는다.
        /// 추격 반경 밖이면 움직이지 않는다 — 멋대로 돌아다니면 배치가 무의미해진다.
        /// </summary>
        private void TickAuto(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = false;

            if (Water <= 0f)
            {
                BeginAutoRefill(grid, config);
                return;
            }

            // 급수를 마치고 원래 자리로 돌아오는 중.
            if (returningToAnchor)
            {
                Activity = TruckActivity.Moving;
                if (Vector2.Distance(Position, autoAnchor) > 0.6f)
                {
                    FollowRoute(autoAnchor, dt, grid, config);
                    return;
                }
                returningToAnchor = false;
                path.Clear();
            }

            float sprayRange = config.SprayRangeCells;
            float chaseRange = sprayRange * config.ChaseRangeMultiplier;

            if (!grid.TryFindSuppressibleCell(Position, chaseRange, out Vector2Int fire))
            {
                Activity = TruckActivity.Idle;
                IdleReason = grid.HasAnyFireWithin(Position, chaseRange)
                    ? "극한이라 불가"
                    : "불 없음";
                return;
            }

            targetCell = fire;
            float distance = Vector2.Distance(Position, CellCenter(fire));

            if (distance > sprayRange)
            {
                // 사거리를 조금 벗어났다 — 딱 사거리에 들어갈 만큼만 다가간다.
                Activity = TruckActivity.Moving;
                MoveToward(CellCenter(fire), SpeedOf(config), dt, grid, config, true);
                autoAnchor = Position;
                return;
            }

            Activity = TruckActivity.Suppressing;
            path.Clear();
            SprayAt(fire, dt, grid, config, false);
        }

        private void BeginAutoRefill(FireGrid grid, SimConfig config)
        {
            refillPoint = NearestWaterPoint();
            if (refillPoint == null)
            {
                Activity = TruckActivity.Idle;
                IdleReason = "물 없음 · 급수 지점 없음";
                return;
            }

            autoAnchor = Position;          // 채우고 여기로 돌아온다
            returningToAnchor = true;
            SetPath(pathfinder.FindPath(grid, config, CurrentCell, refillPoint.Cell));
            mode = Mode.PlayerRefill;       // 급수 절차는 동일, 끝나면 Auto로 복귀
            Activity = TruckActivity.Refilling;
        }

        private void TickPlayerMove(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Moving;

            if (Vector2.Distance(Position, CellCenter(targetCell)) <= stopDistance)
            {
                path.Clear();
                autoAnchor = Position;
                mode = Mode.Auto;           // 도착하면 다시 자동 살수 태세
                return;
            }

            FollowRoute(CellCenter(targetCell), dt, grid, config);
        }

        private void TickPlayerRefill(float dt, FireGrid grid, SimConfig config)
        {
            if (refillPoint == null) { mode = Mode.Auto; return; }

            if (Vector2.Distance(Position, refillPoint.Center) > config.WaterPointRadiusCells)
            {
                Activity = TruckActivity.Refilling;
                FollowRoute(refillPoint.Center, dt, grid, config);
                return;
            }

            path.Clear();
            Activity = TruckActivity.Refilling;
            Water = Mathf.Min(WaterCapacity, Water + config.WaterPointRefillPerSecond * dt);
            if (Water < WaterCapacity) return;

            SetPath(pathfinder.FindPath(grid, config,
                                        CurrentCell, new Vector2Int((int)autoAnchor.x, (int)autoAnchor.y)));
            mode = Mode.Auto;
        }

        private void TickPreventive(float dt, FireGrid grid, SimConfig config)
        {
            IndirectMode = true;

            if (Water <= 0f) { BeginAutoRefill(grid, config); return; }

            if (Vector2.Distance(Position, CellCenter(targetCell)) > config.IndirectRangeCells)
            {
                Activity = TruckActivity.Moving;
                FollowRoute(CellCenter(targetCell), dt, grid, config);
                return;
            }

            path.Clear();
            Activity = TruckActivity.Suppressing;
            SprayAt(targetCell, dt, grid, config, true);

            // 충분히 적셨으면 자동 태세로 돌아간다.
            if (grid.GetCell(targetCell.x, targetCell.y).moisture >= 95f)
            {
                autoAnchor = Position;
                mode = Mode.Auto;
            }
        }

        private void SprayAt(Vector2Int cell, float dt, FireGrid grid, SimConfig config, bool preventive)
        {
            // 살수 속도 개선은 '유량'을 올린다. 셀당 필요 물량은 그대로이므로
            // 걸리는 시간만 줄고 물이 싸지지는 않는다.
            float perSecond = config.SprayWaterPerCell / config.SprayDurationSeconds
                              * sprayRateMultiplier;
            float used = Mathf.Min(Water, perSecond * dt);
            Water -= used;
            TotalWaterUsed += used;

            float fraction = used / Mathf.Max(0.01f, config.SprayWaterPerCell);

            if (preventive)
            {
                grid.ApplyWater(cell.x, cell.y, config.IndirectMoistureGain * fraction, 0f);
                return;
            }

            FireIntensityGrade grade = grid.GradeAt(cell.x, cell.y);
            grid.ApplySuppressionWater(cell.x, cell.y, used);
            grid.ApplyWater(cell.x, cell.y,
                            config.SprayMoistureGain * fraction,
                            config.SprayHeatReduction * fraction
                                * config.SuppressionEffectiveness(grade));
        }

        /// <summary>
        /// 위험 구역 밖으로만 물러난다. 물이 남아 있으면 급수 지점으로 가지 않는다 —
        /// 전선에서 이탈하면 위험이 사라진 뒤 복귀하는 데 시간이 다 든다.
        /// </summary>
        private void TickRetreat(float dt, FireGrid grid, SimConfig config)
        {
            Activity = TruckActivity.Retreating;

            if (Vector2.Distance(Position, retreatTarget) > 1f && InDangerZone)
            {
                MoveToward(retreatTarget, SpeedOf(config), dt, grid, config, true);
                return;
            }

            if (Danger > config.TruckResumeDanger) return;

            // 안전해졌다. 물이 없으면 급수부터, 있으면 원래 자리로.
            autoAnchor = retreatOrigin;
            if (Water <= 0f) { BeginAutoRefill(grid, config); return; }

            SetPath(pathfinder.FindPath(grid, config, CurrentCell,
                                        new Vector2Int((int)retreatOrigin.x, (int)retreatOrigin.y)));
            returningToAnchor = true;
            mode = Mode.Auto;
        }

        private WaterPoint NearestWaterPoint()
        {
            WaterPoint best = null;
            float bestDistance = float.MaxValue;

            foreach (WaterPoint point in waterPoints)
            {
                float distance = Vector2.Distance(Position, point.Center);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = point;
            }

            return best;
        }

        private void FollowRoute(Vector2 finalTarget, float dt, FireGrid grid, SimConfig config)
        {
            if (pathIndex < path.Count)
            {
                if (MoveToward(CellCenter(path[pathIndex]), SpeedOf(config),
                               dt, grid, config, true))
                    pathIndex++;
                return;
            }

            MoveToward(finalTarget, SpeedOf(config), dt, grid, config, true);
        }
    }
}
