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
        private enum CrewState { Idle, Moving, WalkingToWorkCell, Digging, WalkingToBoard, Evacuating }

        private CrewState state = CrewState.Idle;
        private Vector2Int moveTarget;
        private FireTruck carrier;

        private readonly List<Vector2Int> plannedCells = new();
        private int planIndex;
        private float digElapsed;
        private bool prescribedBurn;
        private Vector2 evacTarget;


        // 상점 업그레이드. 생성 시점에 한 번 읽어 박아 둔다 — 화재 도중에는 바뀌지 않는다.
        private readonly float speedMultiplier;
        private readonly float digSpeedMultiplier;

        /// <summary>아직 파지 않은 방화선 계획 셀. 렌더러가 미리보기로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PlannedCells => plannedCells;
        public int PlanIndex => planIndex;
        public bool HasPrescribedBurnPlan =>
            !Lost && prescribedBurn && planIndex < plannedCells.Count;
        public Vector2Int? PrescribedBurnWorkCell =>
            HasPrescribedBurnPlan && state == CrewState.Digging ? CurrentWorkCell : null;
        internal float PrescribedBurnWorkSeconds => PrescribedBurnWorkCell.HasValue ? digElapsed : 0f;

        /// <summary>
        /// 소방차에 타고 있는지.
        ///
        /// <b>판 시작은 하차 상태다.</b> 예전에는 차 안에서 시작했는데, 그러면
        /// 판이 열린 직후에 대원이 화면에 아예 없고(탑승 중에는 몸통을 안 그린다)
        /// 박스 선택에도 안 잡혀서, 소방차를 두 번 클릭해 순환시켜야만 존재를
        /// 알 수 있었다. 시작부터 보이고 바로 명령이 되어야 한다.
        ///
        /// 탑승 경로는 그대로 살아 있다 — 도보 1.2셀/초로는 현장에 못 가므로
        /// 차에 태워 옮기는 것이 여전히 기본 이동 수단이다.
        /// <see cref="OrderBoard"/> 참조.
        /// </summary>
        public bool IsAboard { get; private set; }

        /// <summary>
        /// 지금 타고 있는(또는 소속된) 소방차. 렌더가 탑승 표식을 <b>그 차에</b>
        /// 붙이려면 어느 차인지 알아야 한다 — 분대가 여럿이면 차마다 다르다.
        /// </summary>
        public FireTruck Carrier => carrier;

        private readonly List<string> members = new();
        private readonly List<string> injured = new();

        /// <summary>생존 대원 이름. 사망하면 목록에서 빠진다.</summary>
        public IReadOnlyList<string> Members => members;
        public IReadOnlyList<string> Injured => injured;
        public int Deaths { get; private set; }

        /// <summary>
        /// 순직을 경위로 가른다. <b>셋이 서로 다른 문제다.</b>
        ///
        ///   하차 중 위험    걸어다니다 열에 당했다. 방어 살수의 보호가 없다
        ///                   (방어 살수는 소방차 전용이다 — FireTruck.cs:277)
        ///   탑승 중 위험    차 안인데도 위험도가 한계에 닿았다.
        ///                   AboardDangerMultiplier가 덜 막아 준 것이다
        ///   차량 소실 동반  차가 타면서 탄 사람이 통째로 죽는다. 위험도와 무관하다
        ///
        /// 대원을 하차 상태로 시작하게 바꾼 뒤로 첫째가 늘 수 있다.
        /// 합계만 보면 그 변화가 안 보인다.
        /// </summary>
        /// <summary>
        /// 실행 커버리지용. 대원이 소방차에 탄 횟수.
        /// 0이면 <c>AboardDangerMultiplier</c>도 한 번도 안 돌았다는 뜻이다.
        /// </summary>
        public int BoardCount { get; private set; }

        /// <summary>실행 커버리지용. 대원이 실제로 판 방화선 셀 수.</summary>
        public int CellsCut { get; private set; }

        /// <summary>
        /// 누계 계획·완료 셀. <b>PlannedCells/PlanIndex로는 완주율을 못 잰다</b> —
        /// 긴급 이탈이 그 둘을 지우기 때문이다(OrderEmergencyRetreat). 판이
        /// 끝난 시점에 읽으면 마지막으로 받은 계획만 보이고, 이탈이 잦은
        /// 조건일수록 그 값이 작아져 <b>보호가 없을수록 완주율이 좋아 보인다.</b>
        /// 부호가 뒤집히는 계기다. 그래서 지워지지 않는 누계를 따로 든다.
        /// </summary>
        public int PlannedTotal { get; private set; }
        public int CompletedPlanCells { get; private set; }

        /// <summary>
        /// 완주 실패를 원인으로 가른다. 완주율만 보면 "부분 보호가 안 든다"와
        /// "애초에 마칠 시간이 없다"를 구별할 수 없다.
        ///
        ///   PlansIssued     계획을 받은 횟수
        ///   PlansCompleted  끝까지 판 횟수
        ///   PlansAbandoned  미완인 채 지워진 횟수 (긴급 이탈·이동 명령)
        ///   진행 중인 것    Issued − Completed − Abandoned = 판이 끝나서 미완
        ///
        /// <b>재명령 주기(10게임분)는 원인이 아니다.</b> OrderCrewFirebreak가
        /// 아직 파는 중인 대원을 건너뛰므로 계획을 덮어쓰지 않는다.
        /// 지우는 것은 긴급 이탈이다.
        /// </summary>
        public int PlansIssued { get; private set; }
        public int PlansCompleted { get; private set; }
        public int PlansAbandoned { get; private set; }

        /// <summary>
        /// 접어 둔 계획. 긴급 이탈이 이것으로 옮기고, 안전해지면 이어서 판다.
        ///
        /// <b>지금은 꺼져 있다 — <c>crewPlanHoldSeconds</c> 기본이 0이다.</b>
        /// 0이면 이탈이 예전처럼 계획을 지우고(<c>PlansAbandoned</c>), 이 경로는
        /// 한 줄도 안 돈다. 지우지 않고 남겨 둔 이유는 아래에 적는다.
        ///
        /// ── 여름에 켰다가 되돌린 기록 (규모 ×3.0 · 12시드) ──────────
        /// 목적은 고리 완성률을 올리는 것이었다. 결과는 반대였다.
        ///
        ///   마을 방어    완성 10 → 12 · 지켜냄 2 → 3
        ///                순직(하차) 44 → 66 · 점수 26,000 → 24,116
        ///   방화선(화두)  순직 0 → 39 · 점수 33,644 → 28,296
        ///   계획 냄/완주/접힘/재개 — 마을 방어 479/36/2061/1642
        ///
        /// 접힘이 12판에 2,061건, 판당 170번이다. 가끔 이탈하는 것이 아니라
        /// <b>진동</b>이다. 대원이 같은 위험한 자리로 계속 돌아가고, 그래서 죽는다.
        /// <b>계획을 지우던 것이 우연한 안전판이었다</b> — 지우면 다음 명령이
        /// 새 자리를 주는데, 보존하면 죽은 자리로 되돌아간다.
        ///
        /// 자리를 버리게 만드는 안(재개할 때 위험하면 포기)도 검토했다가 접었다.
        /// 진동은 정책이 아니라 조건에서 나온다 — 방화선(화두 앞) 조건에서도
        /// 접힘이 1,938건이었다. 조건만 하나 늘고 결국 여기(끔)로 수렴한다.
        ///
        /// ── 켤 조건 ────────────────────────────────────────────────
        /// 계절 시계 도입 후 <b>비화재 계절</b>이다. 불이 없으면 이탈이 없어
        /// 진동할 자리가 통째로 사라지고, 마을 넷을 몇 계절에 걸쳐 두르려면
        /// 계획이 판을 넘어 남아야 한다. 그때 값은 300시뮬초(=120게임분)로
        /// 시작한다 — 고리 하나가 70~131게임분이라 한 판 분량이다.
        ///
        /// <b>무한정 보존하지 않는다.</b> 판이 끝날 때까지 옛 계획을 붙들면
        /// 새 일을 못 받는다.
        ///
        /// <b>이미 처리된 자리는 건너뛴다.</b> 접어 둔 사이에 그 셀이 타 버렸거나
        /// 다른 유닛이 깎았으면 팔 이유가 없다 — <c>BuildFirebreak</c>도 타는 셀은
        /// 무시하므로 그냥 시간만 버린다. 재개할 때 안 타는 셀을 지나쳐
        /// 다음 할 일부터 잡는다.
        /// </summary>
        private readonly List<Vector2Int> suspendedCells = new();
        private int suspendedIndex;
        private float suspendedHold;

        /// <summary>
        /// 접어 둘 시간(시뮬 초). <b>UnitManager가 내려 준다.</b>
        /// 기본은 <c>config.CrewPlanHoldSeconds</c>(0 = 꺼짐)이고, 겨울에는
        /// 러너가 <c>crewPlanHoldSecondsOffSeason</c>을 내려 준다.
        ///
        /// config에서 직접 읽지 않는 이유 — 값이 계절에 따라 갈리는데
        /// 계절을 아는 것은 게임 루프이고 유닛 레이어는 그것을 모른다.
        /// </summary>
        public float PlanHoldSeconds { get; set; }

        /// <summary>
        /// 방화선 폭(셀). <b>UnitManager가 내려 준다.</b> 여름은 얇고 겨울은 두껍다 —
        /// 불이 오는 중에는 급히 긋고, 불이 없으면 제대로 판다.
        ///
        /// config에서 직접 읽지 않는 이유는 <see cref="PlanHoldSeconds"/>와 같다.
        /// </summary>
        public int FirebreakWidth { get; set; } = 1;

        public int PlansSuspended { get; private set; }
        public int PlansResumed { get; private set; }
        public int PlansExpired { get; private set; }

        /// <summary>완주한 계획에 걸린 시뮬 초 누계와, 지금 계획의 경과.</summary>
        public float CompletedPlanSeconds { get; private set; }
        private float planClock;

        /// <summary>
        /// 접어 둔 계획을 이어서 판다. 안전해졌을 때만 부른다.
        ///
        /// 남은 자리 중 <b>이미 안 타는 셀은 건너뛴다.</b> 그 사이 타 버렸거나
        /// 누가 깎았으면 팔 것이 없다. 건너뛰고 나서 남은 것이 없으면 계획을 버린다.
        /// </summary>
        private void TryResumePlan(FireGrid grid, SimConfig config)
        {
            if (suspendedCells.Count == 0) return;
            if (plannedCells.Count > 0) return;   // 이미 새 계획을 받았다

            if (suspendedHold <= 0f)
            {
                suspendedCells.Clear();
                PlansExpired++;
                return;
            }

            // 이미 안 타는 자리는 지나친다.
            while (suspendedIndex < suspendedCells.Count)
            {
                Vector2Int c = suspendedCells[suspendedIndex];
                Cell cell = grid.GetCell(c.x, c.y);

                bool done = cell.fuel == null || !cell.fuel.Flammable || cell.fuelAmount <= 0f;
                if (!done) break;

                suspendedIndex++;
            }

            if (suspendedIndex >= suspendedCells.Count)
            {
                suspendedCells.Clear();
                PlansExpired++;
                return;
            }

            plannedCells.AddRange(suspendedCells);
            prescribedBurn = false;
            planIndex = suspendedIndex;
            suspendedCells.Clear();
            PlansResumed++;
            state = CrewState.WalkingToWorkCell;
        }

        /// <summary>지금 방화선을 파는 중인가. 작업 중 위치를 표본할 때 쓴다.</summary>
        public bool IsDigging => state == CrewState.Digging && !prescribedBurn;

        /// <summary>방화선을 파거나 계획 소각 중(그림은 서 있는 동작).</summary>
        public bool IsWorking => state == CrewState.Digging;

        /// <summary>
        /// 서 있는 자리가 주는 보호 배율. 안 타는 땅 위면 복사열이 덜 온다.
        ///
        /// <b>우산과 다른 상황을 덮는다.</b> 우산은 위치(차 옆), 이쪽은 상태
        /// (안 타는 땅 위)다. 대원이 방화선을 그으려면 구조적으로 화선에서
        /// 멀어야 하고 — 실측 평균 49셀 — 그 자리에서 우산은 안 걸린다.
        /// </summary>
        public float GroundShelter { get; private set; } = 1f;

        /// <summary>
        /// 자리 보호를 계산한다. 문턱 아래면 1(없음), 천장 위면 최대,
        /// 그 사이는 선형이다.
        ///
        /// 문턱이 있어야 한다 — 어디에 서 있어도 안 타는 셀이 조금은 있고,
        /// 문턱 없이 선형이면 아무 데나 공짜 보호가 붙는다.
        /// </summary>
        private float GroundShelterHere(FireGrid grid, SimConfig config)
        {
            if (Lost || IsAboard) return 1f;

            float ceiling = config.CrewGroundShelterCeiling;
            float floor = config.CrewGroundShelterFloor;
            if (ceiling <= floor) return 1f;

            Vector2Int cell = CurrentCell;
            float bare = grid.NonFlammableFractionAround(
                cell.x, cell.y, config.CrewGroundShelterRadiusCells);

            if (bare <= floor) return 1f;

            float t = Mathf.Clamp01((bare - floor) / (ceiling - floor));
            return Mathf.Lerp(1f, config.CrewGroundShelterMultiplier, t);
        }

        public int DeathsDismounted { get; private set; }
        public int DeathsAboard { get; private set; }
        public int DeathsWithCarrier { get; private set; }

        /// <param name="startCarrier">
        /// 이 분대가 딸린 소방차. 타고 있지는 않지만 "어느 차 소속인가"는 남는다 —
        /// 차가 소실될 때의 처리, 재탑승 기본 대상, 그리고 탑승 표식을 어느 차에
        /// 붙일지가 이 값으로 정해진다.
        /// </param>
        /// <remarks>
        /// <b>언제 만들어지든 하차 상태로 시작한다.</b> 잠깐 startAboard 인자를
        /// 두고 호출부에서 false를 넘겼는데, 그 모양은 기본값이 true라 새 호출부가
        /// 인자를 빠뜨리면 조용히 안 보이는 분대가 생긴다 — 탑승 중에는 몸통을
        /// 안 그리는 규칙이 세 곳에 있어 증상이 "그냥 없음"으로만 나타난다.
        /// 호출부가 하나뿐이고 규칙도 하나뿐이라 손잡이를 아예 없앴다.
        /// 나중에 태운 채로 시작할 이유가 생기면 그때 명시적으로 되살릴 것.
        /// </remarks>
        public CrewSquad(Vector2 startPosition, FireTruck startCarrier, int memberCount,
                         System.Random rng, Game.PlayerProfile profile = null, string label = null)
        {
            Name = string.IsNullOrEmpty(label) ? "대원 분대" : label;
            Position = startPosition;
            carrier = startCarrier;
            IsAboard = false;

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
            config.FirebreakSecondsPerCell * (prescribedBurn ? 1 : Mathf.Max(1, FirebreakWidth))
            / Mathf.Max(0.01f, digSpeedMultiplier * TrainingWorkMultiplier);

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
                if (IsAboard) DeathsAboard++; else DeathsDismounted++;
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

                string work = prescribedBurn ? "계획 소각" : "방화선";
                return state switch
                {
                    CrewState.Moving => $"도보 이동 → ({moveTarget.x},{moveTarget.y})",
                    CrewState.WalkingToBoard => "소방차로 복귀 중",
                    CrewState.WalkingToWorkCell => $"{work} 이동 ({planIndex + 1}/{plannedCells.Count})",
                    CrewState.Digging =>
                        $"{(prescribedBurn ? work : "방화선 구축")} {planIndex + 1}/{plannedCells.Count} ({digElapsed:F1}초)",
                    _ => "하차 대기",
                };
            }
        }

        /// <summary>셀 우클릭 = 그 자리에서 하차 후 도보 이동.</summary>
        /// <summary>
        /// 긴급 이탈. 탑승 중이면 차가 알아서 빼므로 대원은 명령을 무시한다 —
        /// 내려서 걸어가면 오히려 느리고 위험하다.
        /// </summary>
        public override void OrderEmergencyRetreat(FireGrid grid, SimConfig config)
        {
            if (Lost || IsAboard) return;

            // 계획을 지운다. 이것이 기본이고, 우연이었지만 안전판이다 —
            // 지우면 다음 명령이 새 자리를 주는데, 접어 두면 대원이 죽은
            // 자리로 되돌아간다. 실측은 suspendedCells 주석에 있다.
            //
            // PlanHoldSeconds > 0이면 지우는 대신 접어 둔다. 여름은 0이라
            // 이 갈래가 안 돌고, 겨울에는 러너가 300을 내려 준다.
            if (planIndex < plannedCells.Count)
            {
                if (!prescribedBurn && PlanHoldSeconds > 0f)
                {
                    suspendedCells.Clear();
                    suspendedCells.AddRange(plannedCells);
                    suspendedIndex = planIndex;
                    suspendedHold = PlanHoldSeconds;
                    PlansSuspended++;
                }
                else
                {
                    PlansAbandoned++;
                }
            }

            plannedCells.Clear();
            planIndex = 0;
            evacTarget = ChooseEscapeTarget(grid, config);
            state = CrewState.Evacuating;
        }

        public void OrderMove(Vector2Int cell)
        {
            Dismount();
            moveTarget = cell;
            if (planIndex < plannedCells.Count) PlansAbandoned++;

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
        public void OrderFirebreak(IReadOnlyList<Vector2Int> cells) => OrderCellWork(cells, false);

        internal void OrderPrescribedBurn(IReadOnlyList<Vector2Int> cells)
        {
            suspendedCells.Clear();
            OrderCellWork(cells, true);
        }

        internal void AppendPrescribedBurn(IReadOnlyList<Vector2Int> cells)
        {
            if (!HasPrescribedBurnPlan)
            {
                OrderPrescribedBurn(cells);
                return;
            }

            plannedCells.AddRange(cells);
            PlannedTotal += cells.Count;
        }

        internal int RemovePrescribedBurn(IReadOnlyList<Vector2Int> cells)
        {
            if (!HasPrescribedBurnPlan || cells.Count == 0) return 0;

            var removedCells = new HashSet<Vector2Int>(cells);
            bool removingCurrent = removedCells.Contains(plannedCells[planIndex]);

            // Keep the completed prefix and compact only the pending cells.
            int write = planIndex;
            for (int read = planIndex; read < plannedCells.Count; read++)
            {
                Vector2Int cell = plannedCells[read];
                if (!removedCells.Contains(cell)) plannedCells[write++] = cell;
            }
            int removed = plannedCells.Count - write;
            plannedCells.RemoveRange(write, removed);
            if (!removingCurrent) return removed;

            digElapsed = 0f;
            if (planIndex < plannedCells.Count)
            {
                state = CrewState.WalkingToWorkCell;
            }
            else
            {
                prescribedBurn = false;
                state = CrewState.Idle;
                PlansAbandoned++;
            }
            return removed;
        }

        internal void RestorePrescribedBurn(IReadOnlyList<Vector2Int> cells, Vector2 position, bool working, float elapsed)
        {
            OrderPrescribedBurn(cells);
            Position = position;
            if (!working) return;
            state = CrewState.Digging;
            digElapsed = elapsed;
        }

        private void OrderCellWork(IReadOnlyList<Vector2Int> cells, bool burn)
        {
            Dismount();
            prescribedBurn = burn;
            plannedCells.Clear();
            plannedCells.AddRange(cells);
            PlannedTotal += cells.Count;
            PlansIssued++;
            planClock = 0f;
            planIndex = 0;
            digElapsed = 0f;
            state = plannedCells.Count > 0 ? CrewState.WalkingToWorkCell : CrewState.Idle;
        }

        internal void ParkForTraining(Vector2 position)
        {
            Position = position;
            OrderMove(CurrentCell);
            suspendedCells.Clear();
            state = CrewState.Idle;
        }

        private void Dismount()
        {
            if (!IsAboard) return;
            IsAboard = false;
            Debug.Log("[대원] 하차.");
        }

        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost || IsTraining) return;

            // 차 안이 더 안전하되 무적은 아니다. 완전 면제로 두면 경고가 아예 안 뜬다.
            // 보호는 셋 중 가장 좋은 것 하나만 쓴다. 곱하면 겹치는 자리가
            // 사실상 무적이 된다 — 차 옆 + 방화선 위가 0.45 × 0.5 = 0.225로
            // 소방차 자신(0.2)만큼 안전해진다.
            if (planIndex < plannedCells.Count) planClock += dt;
            if (suspendedHold > 0f) suspendedHold -= dt;

            GroundShelter = GroundShelterHere(grid, config);

            UpdateDanger(dt, grid, config,
                         IsAboard ? config.AboardDangerMultiplier : GroundShelter);

            // 차가 소실되면 타고 있던 대원도 함께 잃는다.
            if (IsAboard && carrier != null && carrier.Lost)
            {
                IsAboard = false;
                while (members.Count > 0)
                {
                    Debug.LogError($"[사망] {members[members.Count - 1]} — 차량 소실과 함께 순직.");
                    members.RemoveAt(members.Count - 1);
                    Deaths++;
                    DeathsWithCarrier++;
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

            // 자동 후퇴는 없다. 소방차·불도저와 같은 규칙이다 — 위험을 감수할지는
            // 플레이어가 정하고, 위험도가 100에 닿으면 대원을 잃는다.

            switch (state)
            {
                case CrewState.WalkingToBoard:
                    if (carrier == null) { state = CrewState.Idle; break; }
                    if (Vector2.Distance(Position, carrier.Position) <= config.BoardingRadiusCells)
                    {
                        IsAboard = true;
                        BoardCount++;
                        state = CrewState.Idle;
                        Debug.Log("[대원] 탑승 완료.");
                        break;
                    }
                    MoveToward(carrier.Position, SpeedOf(config), dt, grid, config, false);
                    break;

                case CrewState.Evacuating:
                    if (Vector2.Distance(Position, evacTarget) > 1f)
                    {
                        MoveToward(evacTarget, SpeedOf(config) * config.RetreatSpeedMultiplier,
                                   dt, grid, config, false);
                        break;
                    }
                    state = CrewState.Idle;
                    TryResumePlan(grid, config);
                    break;

                case CrewState.Moving:
                    if (MoveToward(CellCenter(moveTarget), SpeedOf(config),
                                   dt, grid, config, false))
                        state = CrewState.Idle;
                    break;

                case CrewState.WalkingToWorkCell:
                    if (prescribedBurn)
                        while (planIndex < plannedCells.Count && !grid.CanPrescribedBurn(plannedCells[planIndex]))
                            planIndex++;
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
                    if (prescribedBurn) grid.ApplyPrescribedBurn(cell);
                    else
                        CellsCut += grid.BuildFirebreak(cell.x, cell.y,
                                                        Mathf.Max(1, FirebreakWidth),
                                                        PlanDirection());

                    planIndex++;
                    CompletedPlanCells++;
                    digElapsed = 0f;

                    if (planIndex >= plannedCells.Count)
                    {
                        PlansCompleted++;
                        CompletedPlanSeconds += planClock;
                    }

                    state = planIndex < plannedCells.Count ? CrewState.WalkingToWorkCell : CrewState.Idle;
                    break;
            }
        }
    }
}
