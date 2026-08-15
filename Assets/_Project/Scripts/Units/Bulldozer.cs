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
        private enum DozerState { Idle, Moving, MovingToWorkCell, Digging, Retreating }

        private DozerState state = DozerState.Idle;
        private Vector2Int moveTarget;

        private readonly List<Vector2Int> plannedCells = new();
        private int planIndex;
        private float digElapsed;

        private Vector2 retreatTarget;
        private float retargetTimer;

        private readonly float speedMultiplier;
        private readonly float digSpeedMultiplier;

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
            DozerState.Retreating => new Vector2Int((int)retreatTarget.x, (int)retreatTarget.y),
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
                    DozerState.Retreating => "후퇴 중 (위험)",
                    _ => "대기",
                };
            }
        }

        private float SpeedOf(SimConfig config) =>
            config.DozerSpeedCellsPerSecond * speedMultiplier;

        /// <summary>
        /// 계획 셀 하나당 작업 시간(초). 폭만큼 곱한다 — 폭이 넓을수록 작업량이 는다.
        /// 깎는 셀 하나당으로 환산하면 대원의 10배 속도가 유지된다.
        /// </summary>
        private float DigSecondsOf(SimConfig config) =>
            config.DozerFirebreakSecondsPerCell * config.DozerFirebreakWidthCells
            / Mathf.Max(0.01f, digSpeedMultiplier);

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
            Debug.LogError($"[소실] {Name} 화재에 갇혀 소실.");
        }

        public void OrderMove(Vector2Int cell)
        {
            moveTarget = cell;
            plannedCells.Clear();
            planIndex = 0;
            state = DozerState.Moving;
        }

        /// <summary>드래그로 그은 선을 방화선 작업 목록으로 받는다.</summary>
        public void OrderFirebreak(IReadOnlyList<Vector2Int> cells)
        {
            plannedCells.Clear();
            plannedCells.AddRange(cells);
            planIndex = 0;
            digElapsed = 0f;
            state = plannedCells.Count > 0 ? DozerState.MovingToWorkCell : DozerState.Idle;
        }

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;
            UpdateDanger(dt, grid, config);

            // 소방차와 같은 안전장치. 느린 만큼 더 일찍 빠져야 하므로 예측 발동이 특히 중요하다.
            if (state != DozerState.Retreating && ShouldRetreat(grid, config, out string reason))
            {
                retreatTarget = ChooseEscapeTarget(grid, config);
                retargetTimer = config.RetreatRetargetSeconds;
                state = DozerState.Retreating;
                RetreatCount++;
                Debug.LogWarning($"[{Name}] {reason} — 긴급 이탈. 방화선 작업 중단.");
            }

            switch (state)
            {
                case DozerState.Retreating: TickRetreat(dt, grid, config); break;

                case DozerState.Moving:
                    if (MoveToward(CellCenter(moveTarget), SpeedOf(config), dt, grid, config, false))
                        state = DozerState.Idle;
                    break;

                case DozerState.MovingToWorkCell:
                    if (planIndex >= plannedCells.Count) { state = DozerState.Idle; break; }
                    if (MoveToward(CellCenter(plannedCells[planIndex]), SpeedOf(config),
                                   dt, grid, config, false))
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

        // ── 안전장치 (소방차와 같은 규칙) ───────────────────────────
        private bool ShouldRetreat(FireGrid grid, SimConfig config, out string reason)
        {
            float extremeRadius = config.DangerRadiusFor(FireIntensityGrade.Extreme);
            float worst = grid.MaxIntensityWithin(Position, extremeRadius);
            if (worst > 0f && config.GradeOf(worst) >= config.RetreatOnGradeWithinRadius)
            {
                reason = $"{FireIntensityNames.Of(config.GradeOf(worst))} 화재 근접";
                return true;
            }

            if (SecondsToCasualty <= config.RetreatLeadSeconds)
            {
                reason = $"사상까지 {SecondsToCasualty:F1}초";
                return true;
            }

            if (Danger >= config.TruckRetreatDanger)
            {
                reason = $"위험도 {Danger:F0}";
                return true;
            }

            reason = null;
            return false;
        }

        private Vector2 ChooseEscapeTarget(FireGrid grid, SimConfig config)
        {
            Vector2 away = Position - ThreatSource;
            if (away.sqrMagnitude < 0.01f) away = Vector2.up;
            away.Normalize();

            float needed = Mathf.Max(ThreatRadius, config.DangerRadiusFor(FireIntensityGrade.Extreme))
                           + config.RetreatMarginCells;

            int samples = config.RetreatDirectionSamples;

            for (float distance = needed; distance <= needed * 2f; distance += needed * 0.5f)
            {
                for (int i = 0; i < samples; i++)
                {
                    int step = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                    float angle = step * (360f / samples) * Mathf.Deg2Rad;

                    var direction = new Vector2(
                        away.x * Mathf.Cos(angle) - away.y * Mathf.Sin(angle),
                        away.x * Mathf.Sin(angle) + away.y * Mathf.Cos(angle));

                    Vector2 candidate = Position + direction * distance;
                    if (!grid.InBounds((int)candidate.x, (int)candidate.y)) continue;

                    grid.SampleThreat(candidate, out _, out float exposure);
                    if (exposure > 0f) continue;
                    if (!grid.IsPathClearOfFire(Position, candidate)) continue;

                    return candidate;
                }
            }

            return Position + away * needed;
        }

        private void TickRetreat(float dt, FireGrid grid, SimConfig config)
        {
            retargetTimer -= dt;
            if (InDangerZone && retargetTimer <= 0f)
            {
                retreatTarget = ChooseEscapeTarget(grid, config);
                retargetTimer = config.RetreatRetargetSeconds;
            }

            if (Vector2.Distance(Position, retreatTarget) > 1f)
            {
                MoveToward(retreatTarget, SpeedOf(config) * config.RetreatSpeedMultiplier,
                           dt, grid, config, false);
                return;
            }

            if (Danger > config.TruckResumeDanger) return;

            // 안전해졌다. 남은 계획이 있으면 이어서 판다.
            state = planIndex < plannedCells.Count ? DozerState.MovingToWorkCell : DozerState.Idle;
        }
    }
}
