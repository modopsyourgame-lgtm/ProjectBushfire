using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 대원 분대 1개. 물이 없고 전술 B(방화선 구축)만 담당한다.
    /// 우드래그로 받은 셀 목록을 순서대로 걸어가며 한 셀씩 판다.
    /// </summary>
    public class CrewSquad : Unit
    {
        private enum CrewState { Idle, Moving, WalkingToWorkCell, Digging, WalkingToBoard, Retreating }

        private CrewState state = CrewState.Idle;
        private Vector2Int moveTarget;
        private FireTruck carrier;

        private readonly List<Vector2Int> plannedCells = new();
        private int planIndex;
        private float digElapsed;

        // 후퇴 상태. 대원은 걸어서 빠져나오므로 소방차보다 훨씬 일찍 움직여야 한다.
        private Vector2 retreatTarget;
        private float retargetTimer;
        private CrewState stateBeforeRetreat = CrewState.Idle;

        // 상점 업그레이드. 생성 시점에 한 번 읽어 박아 둔다 — 화재 도중에는 바뀌지 않는다.
        private readonly float speedMultiplier;
        private readonly float digSpeedMultiplier;

        /// <summary>아직 파지 않은 방화선 계획 셀. 렌더러가 미리보기로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PlannedCells => plannedCells;
        public int PlanIndex => planIndex;

        /// <summary>소방차에 타고 있는지. 기본은 탑승 상태로 시작한다.</summary>
        public bool IsAboard { get; private set; }

        private readonly List<string> members = new();
        private readonly List<string> injured = new();

        /// <summary>생존 대원 이름. 사망하면 목록에서 빠진다.</summary>
        public IReadOnlyList<string> Members => members;
        public IReadOnlyList<string> Injured => injured;
        public int Deaths { get; private set; }

        public CrewSquad(Vector2 startPosition, FireTruck startCarrier, int memberCount,
                         System.Random rng, Game.PlayerProfile profile = null, string label = null)
        {
            Name = string.IsNullOrEmpty(label) ? "대원 분대" : label;
            Position = startPosition;
            carrier = startCarrier;
            IsAboard = startCarrier != null;

            speedMultiplier = profile != null ? profile.MoveSpeedMultiplier : 1f;
            digSpeedMultiplier = profile != null ? profile.FirebreakSpeedMultiplier : 1f;

            for (int i = 0; i < memberCount; i++) members.Add(AussieNames.Next(rng));
        }

        /// <summary>업그레이드가 반영된 도보 속도(셀/초).</summary>
        private float SpeedOf(SimConfig config) =>
            config.CrewSpeedCellsPerSecond * speedMultiplier;

        /// <summary>
        /// 업그레이드가 반영된 계획 셀 하나당 작업 시간(초).
        /// 폭만큼 곱한다 — 손도구는 한 셀씩 파므로 폭이 곧 작업량이다.
        /// </summary>
        private float DigSecondsOf(SimConfig config) =>
            config.FirebreakSecondsPerCell * config.CrewFirebreakWidthCells
            / Mathf.Max(0.01f, digSpeedMultiplier);

        /// <summary>계획 목록에서 현재 셀이 뻗어 가는 방향. 폭을 직각으로 주기 위함이다.</summary>
        private Vector2 PlanDirection()
        {
            if (plannedCells.Count < 2) return Vector2.zero;
            int a = Mathf.Min(planIndex, plannedCells.Count - 2);
            return plannedCells[a + 1] - plannedCells[a];
        }

        /// <summary>
        /// 위험도가 한계에 닿으면 부상자가 나오고, 이미 부상자가 있으면 사망한다.
        /// 이름을 찍어야 숫자가 아니라 사건으로 읽힌다.
        /// </summary>
        protected override void OnCasualty(SimConfig config)
        {
            if (members.Count == 0) return;

            string victim = members[members.Count - 1];

            if (!injured.Contains(victim))
            {
                injured.Add(victim);
                Debug.LogWarning($"[사상] {Name} · {victim} 부상 — 즉시 후퇴할 것.");
            }
            else
            {
                members.RemoveAt(members.Count - 1);
                injured.Remove(victim);
                Deaths++;
                Debug.LogError($"[사망] {victim} 순직.");

                if (members.Count == 0)
                {
                    Lost = true;
                    Debug.LogError($"[사망] {Name} 전멸.");
                }
            }

            ResetDangerAfterCasualty();
        }

        public override bool HasOrderTarget => !IsAboard && state != CrewState.Idle;

        public override Vector2Int OrderTarget => state switch
        {
            CrewState.Moving => moveTarget,
            CrewState.WalkingToBoard when carrier != null => carrier.CurrentCell,
            _ => CurrentWorkCell,
        };

        private Vector2Int CurrentWorkCell =>
            planIndex < plannedCells.Count ? plannedCells[planIndex] : CurrentCell;

        public override string StatusText
        {
            get
            {
                if (Lost) return "전멸";
                if (IsAboard) return "소방차 탑승 중";

                return state switch
                {
                    CrewState.Moving => $"도보 이동 → ({moveTarget.x},{moveTarget.y})",
                    CrewState.WalkingToBoard => "소방차로 복귀 중",
                    CrewState.WalkingToWorkCell => $"방화선 이동 ({planIndex + 1}/{plannedCells.Count})",
                    CrewState.Digging =>
                        $"방화선 구축 {planIndex + 1}/{plannedCells.Count} ({digElapsed:F1}초)",
                    _ => "하차 대기",
                };
            }
        }

        /// <summary>셀 우클릭 = 그 자리에서 하차 후 도보 이동.</summary>
        public void OrderMove(Vector2Int cell)
        {
            Dismount();
            moveTarget = cell;
            plannedCells.Clear();
            planIndex = 0;
            state = CrewState.Moving;
        }

        /// <summary>소방차 우클릭 = 재탑승. 걸어가서 붙으면 탄다.</summary>
        public void OrderBoard(FireTruck truck)
        {
            carrier = truck;
            if (IsAboard) return;

            plannedCells.Clear();
            planIndex = 0;
            state = CrewState.WalkingToBoard;
        }

        /// <summary>드래그로 그은 선을 방화선 작업 목록으로 받는다. 타고 있으면 먼저 내린다.</summary>
        public void OrderFirebreak(IReadOnlyList<Vector2Int> cells)
        {
            Dismount();
            plannedCells.Clear();
            plannedCells.AddRange(cells);
            planIndex = 0;
            digElapsed = 0f;
            state = plannedCells.Count > 0 ? CrewState.WalkingToWorkCell : CrewState.Idle;
        }

        private void Dismount()
        {
            if (!IsAboard) return;
            IsAboard = false;
            Debug.Log("[대원] 하차.");
        }

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;

            // 차 안이 더 안전하되 무적은 아니다. 완전 면제로 두면 경고가 아예 안 뜬다.
            UpdateDanger(dt, grid, config, IsAboard ? config.AboardDangerMultiplier : 1f);

            // 차가 소실되면 타고 있던 대원도 함께 잃는다.
            if (IsAboard && carrier != null && carrier.Lost)
            {
                IsAboard = false;
                while (members.Count > 0)
                {
                    Debug.LogError($"[사망] {members[members.Count - 1]} — 차량 소실과 함께 순직.");
                    members.RemoveAt(members.Count - 1);
                    Deaths++;
                }
                Lost = true;
                return;
            }

            // 탑승 중에는 소방차 위치를 그대로 따라간다.
            // 유닛 목록에서 소방차가 먼저 갱신되므로 이번 프레임 위치가 바로 반영된다.
            if (IsAboard)
            {
                if (carrier != null) Position = carrier.Position;
                return;
            }

            // 대원에게는 후퇴가 아예 없었다. 소방차·불도저만 안전장치를 갖고 있어서
            // 대형 화재 12판 중 4판이 대원 4명 전원 순직으로 끝났다.
            //
            // 플레이어가 직접 이동을 지시한 중에는 끼어들지 않는다(Moving). 소방차의
            // "플레이어 명령이 자동 후퇴보다 우선" 규칙과 같다. 탑승하러 가는 중이면
            // 그 자체가 대피이므로 역시 두지 않는다.
            bool playerSteering = state == CrewState.Moving || state == CrewState.WalkingToBoard;

            if (state != CrewState.Retreating && !playerSteering &&
                NeedsRetreat(config, SpeedOf(config) * config.RetreatSpeedMultiplier,
                             out string retreatReason))
            {
                stateBeforeRetreat = state;
                retreatTarget = ChooseEscapeTarget(grid, config);
                retargetTimer = config.RetreatRetargetSeconds;
                state = CrewState.Retreating;
                Debug.LogWarning($"[대원] {retreatReason} — " +
                                 $"({retreatTarget.x:F0},{retreatTarget.y:F0})로 긴급 이탈.");
            }

            switch (state)
            {
                case CrewState.WalkingToBoard:
                    if (carrier == null) { state = CrewState.Idle; break; }
                    if (Vector2.Distance(Position, carrier.Position) <= config.BoardingRadiusCells)
                    {
                        IsAboard = true;
                        state = CrewState.Idle;
                        Debug.Log("[대원] 탑승 완료.");
                        break;
                    }
                    MoveToward(carrier.Position, SpeedOf(config), dt, grid, config, false);
                    break;

                case CrewState.Retreating:
                    // 불이 쫓아오면 목표가 낡는다. 위험 구역 안이면 주기적으로 다시 고른다.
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
                        break;
                    }

                    if (Danger > config.TruckResumeDanger) break;

                    // 안전해졌다. 하던 작업으로 돌아간다 — 불이 지나갔으면 방화선을 마저 판다.
                    // 아직 위험하면 다음 틱에 후퇴 판정이 다시 걸리므로 무한히 되돌아가지 않는다.
                    BeginRetreatCooldown(config);
                    state = stateBeforeRetreat == CrewState.Digging
                        ? CrewState.WalkingToWorkCell
                        : stateBeforeRetreat;
                    digElapsed = 0f;
                    break;

                case CrewState.Moving:
                    if (MoveToward(CellCenter(moveTarget), SpeedOf(config),
                                   dt, grid, config, false))
                        state = CrewState.Idle;
                    break;

                case CrewState.WalkingToWorkCell:
                    if (planIndex >= plannedCells.Count) { state = CrewState.Idle; break; }
                    if (MoveToward(CellCenter(plannedCells[planIndex]), SpeedOf(config),
                                   dt, grid, config, false))
                    {
                        state = CrewState.Digging;
                        digElapsed = 0f;
                    }
                    break;

                case CrewState.Digging:
                    digElapsed += dt;
                    if (digElapsed < DigSecondsOf(config)) break;

                    Vector2Int cell = plannedCells[planIndex];
                    // 이미 타는 셀이면 무시된다.
                    grid.BuildFirebreak(cell.x, cell.y,
                                        config.CrewFirebreakWidthCells, PlanDirection());

                    planIndex++;
                    digElapsed = 0f;
                    state = planIndex < plannedCells.Count ? CrewState.WalkingToWorkCell : CrewState.Idle;
                    break;
            }
        }
    }
}
