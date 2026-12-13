using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 불도저 1대. 방화선 전용 중장비다.
    ///
    /// 물이 없어 진화를 못 한다. 대신 방화선을 대원의 10배 속도로 판다.
    /// 대신 이동이 대원보다도 느려서, 불이 도착하기 한참 전에 어디로 보낼지
    /// 정해야 한다 — 이 유닛의 재미는 파는 속도가 아니라 그 판단에 있다.
    ///
    /// 도로를 타지 않는다(궤도). 대신 어디로든 직선으로 간다.
    /// </summary>
    public class Bulldozer : Unit
    {
        private enum DozerState { Idle, Moving, MovingToWorkCell, Digging, Evacuating }

        private DozerState state = DozerState.Idle;
        private Vector2Int moveTarget;

        private readonly List<Vector2Int> plannedCells = new();
        private int planIndex;
        private float digElapsed;

        private float retargetTimer;
        private Vector2 evacTarget;

        private readonly float speedMultiplier;
        private readonly float digSpeedMultiplier;

        // 도시 안 도로 경로(2026-12-14) — 바퀴 달린 지상 장비라 도시 안에서는 도로 칸만 밟는다. 도시 밖은 지금처럼 직선.
        private readonly List<Vector2Int> route = new();
        private int routeIndex;
        private Vector2Int routeGoal;
        private bool hasRoute;

        /// <summary>도시 안 도로 경로를 찾을 경로 탐색기(UnitManager가 꽂는다). 없으면 옛 직선 이동.</summary>
        internal RoadPathfinder Pathfinder { get; set; }

        /// <summary>남은 도로 경로(도시 안에서만 · 그리기 · 검사용).</summary>
        public IReadOnlyList<Vector2Int> Route => route;
        public int RouteIndex => routeIndex;

        /// <summary>아직 파지 않은 계획 셀. 렌더러가 미리보기로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PlannedCells => plannedCells;
        public int PlanIndex => planIndex;

        /// <summary>이번 판에 실제로 판 방화선 셀 수. 성과 표시용.</summary>
        public int CellsCut { get; private set; }

        /// <summary>후퇴를 시작한 횟수. 작업이 왜 안 끝났는지 진단하는 데 쓴다.</summary>
        public int RetreatCount { get; private set; }

        public Bulldozer(Vector2 startPosition, System.Random rng,
                         Game.PlayerProfile profile = null, string label = null)
        {
            Name = string.IsNullOrEmpty(label) ? "불도저" : label;
            Position = startPosition;

            // 상점 업그레이드는 생성 시점에 박아 둔다. 화재 도중에는 바뀌지 않는다.
            speedMultiplier = profile != null ? profile.MoveSpeedMultiplier : 1f;
            digSpeedMultiplier = profile != null ? profile.FirebreakSpeedMultiplier : 1f;
        }

        public override bool HasOrderTarget => state != DozerState.Idle;

        public override Vector2Int OrderTarget => state switch
        {
            DozerState.Moving => moveTarget,
            _ => CurrentWorkCell,
        };

        private Vector2Int CurrentWorkCell =>
            planIndex < plannedCells.Count ? plannedCells[planIndex] : CurrentCell;

        public override string StatusText
        {
            get
            {
                if (Lost) return "소실됨";

                return state switch
                {
                    DozerState.Moving => $"이동 중 → ({moveTarget.x},{moveTarget.y})",
                    DozerState.MovingToWorkCell =>
                        $"방화선 이동 ({planIndex + 1}/{plannedCells.Count})",
                    DozerState.Digging =>
                        $"방화선 구축 {planIndex + 1}/{plannedCells.Count} ({digElapsed:F1}초)",
                    _ => "대기",
                };
            }
        }

        private float SpeedOf(SimConfig config) =>
            config.DozerSpeedCellsPerSecond * speedMultiplier;

        /// <summary>
        /// 계획 셀 하나당 작업 시간(초).
        ///
        /// 기본 이동 속도를 기준으로 정한다. 3.5셀/초에 작업 비율 0.5면 1.75셀/초로 판다.
        /// 전역 이동 배율은 굴착에 적용되지 않는다.
        /// 폭은 곱하지 않는다. 폭을 넓혀도 진행 속도는 같고 깎이는 면적만 는다.
        /// </summary>
        private float DigSecondsOf(SimConfig config) =>
            1f / Mathf.Max(0.01f,
                config.DozerSpeedCellsPerSecond * config.DozerWorkSpeedFraction
                * digSpeedMultiplier * TrainingWorkMultiplier);

        /// <summary>계획 목록에서 현재 셀이 뻗어 가는 방향. 폭을 직각으로 주기 위함이다.</summary>
        private Vector2 PlanDirection()
        {
            if (plannedCells.Count < 2) return Vector2.zero;
            int a = Mathf.Min(planIndex, plannedCells.Count - 2);
            return plannedCells[a + 1] - plannedCells[a];
        }

        /// <summary>남은 계획 구간을 다 파는 데 걸리는 시간(시뮬초). 이동은 뺀 순수 작업량.</summary>
        public float RemainingWorkSeconds(SimConfig config) =>
            Mathf.Max(0, plannedCells.Count - planIndex) * DigSecondsOf(config);

        protected override void OnCasualty(SimConfig config)
        {
            Lost = true;
            state = DozerState.Idle;
            Debug.Log($"[소실] {Name} 화재에 갇혀 소실.");
        }

        /// <summary>긴급 이탈. 방화선 작업을 버리고 안전 지점으로 뺀다.</summary>
        public override void OrderEmergencyRetreat(FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            evacTarget = ChooseEscapeTarget(grid, config);
            hasRoute = false;
            state = DozerState.Evacuating;
        }

        public void OrderMove(Vector2Int cell)
        {
            moveTarget = cell;
            hasRoute = false;
            plannedCells.Clear();
            planIndex = 0;
            state = DozerState.Moving;
        }

        /// <summary>드래그로 그은 선을 방화선 작업 목록으로 받는다.</summary>
        public void OrderFirebreak(IReadOnlyList<Vector2Int> cells)
        {
            plannedCells.Clear();
            plannedCells.AddRange(cells);
            hasRoute = false;
            planIndex = 0;
            digElapsed = 0f;
            state = plannedCells.Count > 0 ? DozerState.MovingToWorkCell : DozerState.Idle;
        }

        internal void ParkForTraining(Vector2 position)
        {
            Position = position;
            OrderMove(CurrentCell);
            state = DozerState.Idle;
        }

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost || IsTraining) return;
            UpdateDanger(dt, grid, config);

            // 자동 후퇴는 없다. 소방차와 같은 규칙이다 — 위험을 감수할지는 플레이어가
            // 정하고, 위험도가 100에 닿으면 그대로 소실된다.

            switch (state)
            {
                case DozerState.Evacuating:
                    if (CityRoadRules(grid, Vector2Int.FloorToInt(evacTarget)))
                    {
                        if (!DriveRoad(Vector2Int.FloorToInt(evacTarget), SpeedOf(config) * config.RetreatSpeedMultiplier, dt, grid, config))
                            break;
                    }
                    else if (Vector2.Distance(Position, evacTarget) > 1f)
                    {
                        MoveToward(evacTarget, SpeedOf(config) * config.RetreatSpeedMultiplier,
                                   dt, grid, config, true, config.DozerRoadSpeedMultiplier);
                        break;
                    }
                    // 도착했다. 방화선 계획은 버린다 — 뺀 자리에서 이어서 파면 안 된다.
                    plannedCells.Clear();
                    planIndex = 0;
                    state = DozerState.Idle;
                    break;

                case DozerState.Moving:
                    if (CityRoadRules(grid, moveTarget))
                    {
                        if (DriveRoad(moveTarget, SpeedOf(config), dt, grid, config)) state = DozerState.Idle;
                        break;
                    }
                    // 도로를 만나면 빨라진다. 다만 경로 탐색은 하지 않으므로 우연히
                    // 도로를 지날 때만 보너스가 붙는다 — 길을 따라가려면 플레이어가 찍는다.
                    if (MoveToward(CellCenter(moveTarget), SpeedOf(config), dt, grid, config,
                                   true, config.DozerRoadSpeedMultiplier))
                        state = DozerState.Idle;
                    break;

                case DozerState.MovingToWorkCell:
                    if (planIndex >= plannedCells.Count) { state = DozerState.Idle; break; }
                    Vector2Int work = plannedCells[planIndex];
                    if (CityRoadRules(grid, work))
                    {
                        // 도시 안 도로 밖 칸은 파러 갈 수 없다 — 건너뛴다.
                        if (grid.VehicleBlockedAt(work.x, work.y)) { planIndex++; hasRoute = false; break; }
                        if (DriveRoad(work, SpeedOf(config), dt, grid, config)) { state = DozerState.Digging; digElapsed = 0f; }
                        break;
                    }
                    if (MoveToward(CellCenter(plannedCells[planIndex]), SpeedOf(config),
                                   dt, grid, config, true, config.DozerRoadSpeedMultiplier))
                    {
                        state = DozerState.Digging;
                        digElapsed = 0f;
                    }
                    break;

                case DozerState.Digging:
                    digElapsed += dt;
                    if (digElapsed < DigSecondsOf(config)) break;

                    Vector2Int cell = plannedCells[planIndex];
                    CellsCut += grid.BuildFirebreak(
                        cell.x, cell.y, config.DozerFirebreakWidthCells, PlanDirection());

                    planIndex++;
                    digElapsed = 0f;
                    state = planIndex < plannedCells.Count
                        ? DozerState.MovingToWorkCell : DozerState.Idle;
                    break;
            }
        }

        /// <summary>도시 지도이고 불도저나 목표가 도시 안이면 도로 규칙. 숲 지도 · 경로 탐색기 없음이면 거짓(옛 직선).</summary>
        private bool CityRoadRules(FireGrid grid, Vector2Int target) =>
            grid.City != null && Pathfinder != null &&
            (grid.InCityCell(CurrentCell.x, CurrentCell.y) || grid.InCityCell(target.x, target.y));

        /// <summary>도로 경로로 target까지(목표가 도로 밖이면 가장 가까운 도로 칸 — 경로 탐색기가 바꾼다). 경로 끝에 닿았으면 참.</summary>
        private bool DriveRoad(Vector2Int target, float speed, float dt, FireGrid grid, SimConfig config)
        {
            if (!hasRoute || routeGoal != target)
            {
                route.Clear();
                route.AddRange(Pathfinder.FindPath(grid, config, CurrentCell, target));
                routeIndex = 0;
                routeGoal = target;
                hasRoute = true;
            }
            float budget = dt;
            while (routeIndex < route.Count && budget > 0f)
            {
                Vector2Int next = route[routeIndex];
                float terrain = grid.VehicleSpeedMultiplierAt(next.x, next.y) > 1f ? config.DozerRoadSpeedMultiplier : 1f;
                if (!AdvanceToward(CellCenter(next), speed, terrain, ref budget, config)) return false;
                routeIndex++;
            }
            if (routeIndex < route.Count) return false;
            hasRoute = false;
            route.Clear();
            routeIndex = 0;
            return true;
        }
    }
}
