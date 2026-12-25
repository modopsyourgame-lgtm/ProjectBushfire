using System.Collections.Generic;
using UnityEngine;
using Bushfire.Sim;

namespace Bushfire.Units
{
    /// <summary>
    /// 기체가 곧 전술이다.
    ///
    ///   헬기(경·중형) — 물. 가까운 수면에서 퍼 올려 계속 왕복한다. 지속 유닛.
    ///   SEAT          — 지연제. 선으로 뿌려 안 탄 곳을 못 타게 한다.
    ///   LAT           — 물(상점·화면 이름은 「대형 공중급수기」). 선으로 대량 살수해 화선을 적신다.
    ///                   한 번 긋고 물이 절반 이상이면 선회하며 새 명령을 기다린다.
    ///   Scooper       — 물. 선을 한 번 받으면 가까운 강의 곧은 구간을 스치며 스스로 급수해
    ///                   같은 선에 되풀이해 투하한다. 취소하거나 판이 끝날 때까지 기지로 안 돌아간다.
    ///
    /// 새 기종은 반드시 끝에 추가할 것.
    /// </summary>
    public enum AircraftKind { LightHeli, MediumHeli, Seat, Lat, Scooper }

    /// <summary>HUD에 그대로 찍히는 항공기 상태.</summary>
    public enum AircraftActivity { Idle, Outbound, Dropping, Returning, Loading, Scooping, Loitering }

    /// <summary>
    /// 항공 유닛 1기.
    ///
    /// 헬기와 고정익은 제약의 종류가 다르다.
    ///   헬기   — 재출격 대기가 없다. 수면에서 퍼 올려 바로 되돌아가므로
    ///            <b>왕복 거리</b>가 유일한 제약이고, 명령을 한 번 주면 계속 일한다.
    ///   고정익 — 기지로 돌아가 재적재해야 한다. <b>재출격 대기</b>가 제약이라
    ///            "언제 쓸 것인가"가 판단이 된다.
    ///
    /// 그래서 헬기는 점 목표, 고정익은 선 목표를 받는다.
    /// </summary>
    public partial class Aircraft : Unit
    {
        private readonly AircraftKind kind;
        private readonly Vector2 basePosition;   // 헬리패드·격납고. 고정익은 여기서 채운다.

        private readonly List<Vector2Int> plannedLine = new();
        private int planIndex;

        private Vector2Int dropTarget;
        private bool hasTarget;
        private float reloadTimer;
        private Vector2 orbitCenter;
        private float orbitRadius;
        private float orbitAngle;
        private float orbitStep;            // 지난 틱에 돈 각도 — 그리기 보간용(선회에 막 들어온 틱은 0)

        // 헬기는 명령을 한 번 받으면 물을 채워 가며 계속 그 자리를 때린다.
        // 플레이어가 새 목표를 주거나 그 일대에 불이 없어질 때까지 유지된다.
        private bool standingOrder;
        private Vector2Int waterTarget;

        // ── 스쿠퍼 ──────────────────────────────────────────────────
        // 선 하나를 받으면 「선에 투하 → 급수 구간 활주 → 다시 선」을 되풀이한다. 상태는 AircraftActivity를 그대로 쓴다:
        //   Outbound  투하 선의 다음 칸으로 날아간다     Dropping  선을 따라 뿌린다
        //   Scooping  급수 구간으로 날아가 수면을 스치며 채운다 (skimming이 참인 동안이 활주)
        //   Returning/Loading  취소(긴급 이탈) 뒤 기지로 돌아가 다시 찬다
        private ScoopRun scoopRun;          // 지금 향하는 급수 구간. 들어가는 끝이 start다
        private bool skimming;              // 구간 안에서 수면을 스치는 중
        private bool sprayedThisPass;       // 이번 투하 구간에서 한 칸이라도 뿌렸는지 — 출격 집계용

        /// <summary>남은 적재량(L). 물이거나 지연제다.</summary>
        public float Load { get; private set; }

        public float Capacity { get; }

        /// <summary>탱크 채움 비율 0~1. 급수 게이지가 그대로 읽는다.</summary>
        public float LoadFraction => Capacity > 0f ? Mathf.Clamp01(Load / Capacity) : 0f;

        /// <summary>이번 판의 출격 횟수. 정산에서 비용이 된다.</summary>
        public int Sorties { get; private set; }

        public AircraftActivity Activity { get; private set; } = AircraftActivity.Idle;

        /// <summary>지금 강풍으로 이륙이 막혀 있는지. 정비·급수는 그대로 진행된다.</summary>
        public bool WindGrounded { get; private set; }

        /// <summary>대기 중이라면 그 이유.</summary>
        public string IdleReason { get; private set; } = "명령 없음";

        public AircraftKind Kind => kind;

        /// <summary>
        /// 다음 출격까지 남은 게임 분. 0이면 지금 부를 수 있다.
        /// "지금 쓸까 아껴둘까"를 고르려면 이 숫자가 보여야 한다.
        /// </summary>
        public float ReadyInGameMinutes { get; private set; }

        /// <summary>지연제를 싣는 기체인지. 물과는 효과 축이 다르다.</summary>
        public bool CarriesRetardant => kind == AircraftKind.Seat;

        /// <summary>선으로 뿌리는 기체인지. 우드래그를 받는 쪽이다.</summary>
        public bool UsesLine => kind is AircraftKind.Seat or AircraftKind.Lat or AircraftKind.Scooper;

        /// <summary>수면에서 퍼 올리는 헬기인지. 기지로 안 돌아간다. 스쿠퍼는 <see cref="IsScooper"/>가 따로 가른다.</summary>
        public bool ScoopsWater => kind is AircraftKind.LightHeli or AircraftKind.MediumHeli;

        /// <summary>
        /// 스쿠퍼인지. 선을 되풀이해 투하하고 곧은 수면 구간을 스치며 급수한다.
        /// SEAT·LAT과 달리 새 명령 없이도 급수하고 다시 투하한다.
        /// </summary>
        public bool IsScooper => kind == AircraftKind.Scooper;

        /// <summary>기지(주기 자리)에 서 있는지. 강풍이 이륙만 막는다는 것을 가를 때 쓴다.</summary>
        public bool AtBase => Vector2.Distance(Position, basePosition) < 1f;
        public Vector2 HomePosition => basePosition;
        public Game.FireStation HomeStation { get; }
        public int FleetOrdinal { get; }

        /// <summary>
        /// 수면을 스치는 중인지(급수 구간 안을 활주하는 동안). 렌더러가 이 동안 고도를 낮추고 수면에 물보라를 낸다.
        /// 구간으로 날아가는 동안이나 다 차서 다시 오르는 동안은 거짓이다.
        /// </summary>
        public bool IsSkimming => skimming;

        /// <summary>
        /// 급수 구간 입구까지 남은 거리(셀). 구간으로 날아가는 중이 아니면 <see cref="float.MaxValue"/>.
        /// 렌더러가 입구에 닿기 전에 미리 고도를 낮추려고 읽는다 — 순항 속도가 빨라 닿은 뒤에 내려오면 이미 활주가 시작돼 있다.
        /// </summary>
        public float ScoopEntryDistance =>
            IsScooper && Activity == AircraftActivity.Scooping && !skimming
                ? Vector2.Distance(Position, scoopRun.start)
                : float.MaxValue;

        // ── 그리기가 읽는 값(시뮬은 안 읽는다 · 2026-12-25) ──
        /// <summary>지금 물을 뜨러 가는(뜨는) 자리(칸 좌표) — 헬기는 물 칸 가운데, 스쿠퍼는 급수 구간 입구.</summary>
        public Vector2 WaterPoint => IsScooper ? scoopRun.start : CellCenter(waterTarget);
        /// <summary>스쿠퍼의 지금 급수 구간.</summary>
        public ScoopRun CurrentScoopRun => scoopRun;

        /// <summary>틱 사이 자리(alpha 0~1). 직전 틱의 자리에서 지금 자리까지 — 선회 중이면 원을 따라. 순간 이동(새 판 · 불러오기)이면 지금 자리.</summary>
        public Vector2 InterpolatedPosition(float alpha, SimConfig config)
        {
            if (Activity == AircraftActivity.Loitering && orbitStep > 0f)
            {
                float a = orbitAngle - orbitStep * (1f - alpha);
                return orbitCenter + orbitRadius * new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            }
            Vector2 jump = Position - PreviousPosition;
            float reach = SpeedOf(config) * config.EffectiveUnitSpeedScale * config.TickInterval * 1.05f + .5f;
            return jump.sqrMagnitude <= reach * reach ? PreviousPosition + jump * alpha : Position;
        }

        public Aircraft(AircraftKind kind, Vector2 basePosition, SimConfig config,
                        string label = null, Game.FireStation home = null, int fleetOrdinal = 0)
        {
            this.kind = kind;
            this.basePosition = basePosition;
            HomeStation = home;
            FleetOrdinal = fleetOrdinal;
            Position = basePosition;

            Capacity = kind switch
            {
                AircraftKind.LightHeli => config.LightHeliWater,
                AircraftKind.MediumHeli => config.MediumHeliWater,
                AircraftKind.Lat => config.LatWater,
                AircraftKind.Scooper => config.ScooperWater,
                _ => config.SeatRetardant,
            };
            Load = Capacity;

            Name = label ?? kind switch
            {
                AircraftKind.LightHeli => "경헬기",
                AircraftKind.MediumHeli => "중형 헬기",
                AircraftKind.Lat => "대형 공중급수기",
                AircraftKind.Scooper => "스쿠퍼",
                _ => "SEAT",
            };
        }

        public override bool HasOrderTarget => hasTarget || plannedLine.Count > planIndex;

        public override Vector2Int OrderTarget =>
            plannedLine.Count > planIndex ? plannedLine[planIndex] : dropTarget;

        /// <summary>살포 계획의 남은 셀. 렌더러가 미리보기로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PlannedLine => plannedLine;

        public int PlanIndex => planIndex;

        public override string StatusText
        {
            get
            {
                if (Lost) return "소실됨";

                string load = CarriesRetardant
                    ? $"지연제 {Load:F0}L" : $"물 {Load:F0}L";

                if (WindGrounded && AtBase && Activity is AircraftActivity.Idle or AircraftActivity.Outbound)
                    return $"이륙 불가 — {IdleReason} · {load}";

                // 스쿠퍼: 선을 받은 동안은 「투하 → 급수 → 투하」를 되풀이하는 중이라고 적는다.
                if (IsScooper && hasTarget)
                {
                    switch (Activity)
                    {
                        case AircraftActivity.Outbound:
                            return $"투하 선으로 이동 → ({OrderTarget.x},{OrderTarget.y}) · {load} · 반복 중";
                        case AircraftActivity.Dropping:
                            return $"라인 살수 중 ({OrderTarget.x},{OrderTarget.y}) · {load} · 반복 중";
                        case AircraftActivity.Scooping:
                            return (skimming ? "수면 활주 급수 중" : "급수 구간으로 이동 중") +
                                   $" · 물 {Load:F0}/{Capacity:F0}L · 반복 중";
                    }
                }

                return Activity switch
                {
                    AircraftActivity.Outbound => $"출격 중 → ({OrderTarget.x},{OrderTarget.y}) · {load}",
                    AircraftActivity.Dropping => CarriesRetardant
                        ? $"지연제 살포 중 ({OrderTarget.x},{OrderTarget.y}) · {load}"
                        : UsesLine
                            ? $"라인 살수 중 ({OrderTarget.x},{OrderTarget.y}) · {load}"
                            : $"물 투하 ({OrderTarget.x},{OrderTarget.y})",
                    AircraftActivity.Scooping =>
                        $"급수 중 ({waterTarget.x},{waterTarget.y}) · " +
                        $"물 {Load:F0}/{Capacity:F0}L",
                    AircraftActivity.Returning => $"기지 복귀 중 · {load}",
                    AircraftActivity.Loitering => $"선회 대기 · {load}",
                    AircraftActivity.Loading => hasTarget
                        ? $"재정비 중 — {ReadyInGameMinutes:F0}분 뒤 " +
                          $"({OrderTarget.x},{OrderTarget.y})로 출격"
                        : $"재정비 중 — 다음 출격까지 {ReadyInGameMinutes:F0}분",
                    _ => $"대기 — {IdleReason} · {load}",
                };
            }
        }

        protected override void OnCasualty(SimConfig config)
        {
            // 항공기는 상공에 있으므로 지상 화재로 잃지 않는다. 안전장치로만 둔다.
            Lost = true;
            Activity = AircraftActivity.Idle;
        }

        // ── 명령 ────────────────────────────────────────────────────
        /// <summary>
        /// 헬기 물 투하 목표. 한 번 주면 물을 채워 가며 계속 그 일대를 때린다.
        ///
        /// 재정비 중이면 목표만 받아 두고 끝나는 대로 뜬다. 바로 Outbound로 바꾸면
        /// 빈 탱크로 나갔다가 즉시 돌아와 재정비가 처음부터 다시 돈다.
        ///
        /// 급수 중이라면 그 자리에서 끊고 지금까지 채운 물만 들고 나간다 — 명령이
        /// 최우선이다. 단 아직 한 방울도 못 채웠으면(수면으로 가는 중) 목표만 받아
        /// 두고 채운 뒤에 뜬다. TickOutbound가 적재 0을 보고 되돌려 보낸다.
        /// </summary>
        public void OrderDrop(Vector2Int cell)
        {
            if (Lost || UsesLine) return;

            plannedLine.Clear();
            planIndex = 0;
            dropTarget = cell;
            hasTarget = true;
            standingOrder = true;
            ForgetCityFire();
            if (Activity != AircraftActivity.Loading) Activity = AircraftActivity.Outbound;
        }

        /// <summary>
        /// 고정익 살포 선. 점이 아니라 경로를 받는다.
        /// 적재량이 모자라면 앞쪽부터 뿌리다 떨어진다 — 어디까지 그을지가 판단이다.
        /// </summary>
        public void OrderLine(IReadOnlyList<Vector2Int> cells)
        {
            if (Lost || !UsesLine) return;
            EndAirPass();

            plannedLine.Clear();
            plannedLine.AddRange(cells);
            planIndex = 0;
            hasTarget = plannedLine.Count > 0;

            // 스쿠퍼는 이 선을 취소할 때까지 되풀이한다(선을 쥔 동안 hasTarget이 참이다). 새 선이 오면 하던
            // 급수·투하 구간은 버리고 새 선의 처음부터다.
            if (IsScooper)
            {
                skimming = false;
                sprayedThisPass = false;
            }

            // 재정비 중이면 예약만 해 둔다. 이유는 OrderDrop 주석 참조.
            if (Activity != AircraftActivity.Loading)
                Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
        }

        /// <summary>
        /// 플레이어의 긴급 이탈. 항공기는 기지로 돌아간다.
        /// 스쿠퍼에게는 이것이 <b>반복 투하의 취소</b>다 — 선을 접고 기지로 돌아가 다시 찬 뒤 새 명령을 기다린다.
        /// </summary>
        public override void OrderEmergencyRetreat(FireGrid grid, SimConfig config)
        {
            if (Lost) return;
            EndAirPass();

            plannedLine.Clear();
            planIndex = 0;
            hasTarget = false;
            standingOrder = false;
            skimming = false;
            sprayedThisPass = false;
            ForgetCityFire();
            Activity = AircraftActivity.Returning;
        }

        // ── 실행 ────────────────────────────────────────────────────
        public override void Tick(float dt, FireGrid grid, SimConfig config)
        {
            if (Lost) return;
            TickSerial++;
            orbitStep = 0f;
            tickSeconds = dt;
            TrackWildfire(grid);

            // 강풍은 이륙을 막는 것이지 지상 정비를 멈추는 게 아니다.
            // 여기서 통째로 return하면 재적재 상태가 지워져, 바람이 잦아들 때
            // 탱크가 빈 채로 대기 상태가 된다. 그래서 Outbound에서만 붙잡는다.
            WindGrounded = grid.EffectiveWindSpeed > config.AircraftMaxWindSpeed;

            if (ScoopsWater && grid.CityControls) TickCityHeli(dt, grid, config);

            switch (Activity)
            {
                case AircraftActivity.Outbound: TickOutbound(dt, grid, config); break;
                case AircraftActivity.Dropping: TickDrop(dt, grid, config); break;
                case AircraftActivity.Scooping:
                    if (IsScooper) TickSkim(dt, grid, config);
                    else TickScoop(dt, grid, config);
                    break;
                case AircraftActivity.Returning: TickReturn(dt, grid, config); break;
                case AircraftActivity.Loading: TickLoad(dt, config); break;
                case AircraftActivity.Loitering: TickLoiter(dt, config); break;
                default:
                    Activity = AircraftActivity.Idle;
                    IdleReason = WindGrounded ? $"강풍 {grid.EffectiveWindSpeed:F0}"
                                              : hasTarget ? "" : IsAwaitingNextFire ? "다음 불 찾는 중" : AtBase ? "명령 없음" : "떠서 기다림";
                    break;
            }
        }

        /// <summary>기종별 속도. 기종 값이 없으면 공통 기본값 — <c>SimConfig.AircraftSpeedFor</c> 하나가 규칙의 주인이다.</summary>
        private float SpeedOf(SimConfig config) => config.AircraftSpeedFor(kind);

        private void TickOutbound(float dt, FireGrid grid, SimConfig config)
        {
            if (!hasTarget) { Activity = AircraftActivity.Idle; return; }

            // 적재가 없으면 가 봐야 소용이 없다. 채우고 다시 나간다.
            if (Load <= 0f) { BeginRefill(grid, config); return; }

            // 아직 안 떴는데 강풍이면 못 뜬다. 이미 떠 있으면 임무를 마치고 온다 —
            // 공중에서 멈춰 세우면 그림도 이상하고 판단할 것도 없다.
            if (WindGrounded && Vector2.Distance(Position, basePosition) < 1f)
            {
                IdleReason = $"강풍 {grid.EffectiveWindSpeed:F0}";
                return;
            }

            Vector2 target = CellCenter(OrderTarget);
            if (MoveToward(target, SpeedOf(config), dt, grid, config, false))
                Activity = AircraftActivity.Dropping;
        }

        /// <summary>
        /// 렌더 전용(B3 물 투하 · 2026-12-17) — 투하가 일어날 때마다 오르는 번호 · 마지막 투하 자리(격자 좌표 · 연속) · 반지름(칸) · 지연제인가.
        /// 시뮬은 이 값을 읽지 않는다 — 쓰기만 한다.
        /// </summary>
        public int DropSerial { get; private set; }
        public Vector2 LastDropPoint { get; private set; }
        public float LastDropRadiusCells { get; private set; }
        public bool LastDropWasRetardant { get; private set; }

        /// <summary>투하 하나(그리기용). Tick · Fraction = 몇 번째 틱의 어느 때(0~1)였나.</summary>
        public readonly struct DropMark
        {
            public readonly int Serial, Tick;
            public readonly float Fraction, RadiusCells;
            public readonly Vector2 Point;
            public readonly bool Retardant;
            public DropMark(int serial, int tick, float fraction, Vector2 point, float radiusCells, bool retardant)
            { Serial = serial; Tick = tick; Fraction = fraction; Point = point; RadiusCells = radiusCells; Retardant = retardant; }
        }

        private const int DropMarkCapacity = 128;
        private readonly Queue<DropMark> dropMarks = new();
        private float tickSeconds = 1f, tickLeft;

        /// <summary>지금까지 돈 틱 수 · 최근 투하 기록(오래된 것부터) — 한 틱에 여러 칸을 뿌리는 비행기의 투하를 화면이 하나도 안 빠뜨리게(2026-12-25).</summary>
        public int TickSerial { get; private set; }
        public IEnumerable<DropMark> DropMarks => dropMarks;
        /// <summary>마지막으로 물을 부은 틱(<see cref="TickSerial"/> 기준).</summary>
        public int LastDropTick { get; private set; }

        private void NoteDrop(Vector2 point, float radiusCells, bool retardant)
        {
            if (dropMarks.Count >= DropMarkCapacity) dropMarks.Dequeue();
            dropMarks.Enqueue(new DropMark(DropSerial + 1, TickSerial, Mathf.Clamp01(1f - tickLeft / Mathf.Max(1e-5f, tickSeconds)), point, radiusCells, retardant));
            DropSerial++;
            LastDropPoint = point;
            LastDropTick = TickSerial;
            LastDropRadiusCells = radiusCells;
            LastDropWasRetardant = retardant;
        }

        private void TickDrop(float dt, FireGrid grid, SimConfig config)
        {
            if (UsesLine) { TickLineSpray(dt, grid, config); return; }
            tickLeft = dt;   // 헬기는 틱이 시작할 때 붓는다

            // 도착했는데 불이 옮겨갔으면 근처를 다시 겨눈다. 예전에는 그대로 부어
            // 탱크만 비우고 돌아왔다 — 나갔다가 그냥 오는 것처럼 보인 원인이다.
            int wetted = grid.DropWater(Position, config.AerialDropRadiusCells, Load, config.AirFireWaterMultiplier(kind), config.AirBuildingDropReduction(kind));
            NoteAirHits(grid.LastAirDrop, Position);
            EndAirPass();
            if (wetted > 0) NoteDrop(Position, config.AerialDropRadiusCells, false);

            if (wetted == 0)
            {
                if (grid.CityControls) { CityDropMissed(grid, config); return; }
                if (grid.TryFindBurningNear(Position, config.AircraftRetargetRadiusCells,
                                            out Vector2Int again))
                {
                    dropTarget = again;
                    Activity = AircraftActivity.Outbound;
                    return;
                }

                // 이 일대에 불이 없다. 물을 안 버리고 대기한다.
                hasTarget = false;
                standingOrder = false;
                Activity = AircraftActivity.Idle;
                IdleReason = "목표 일대에 불이 없다";
                return;
            }

            Load = 0f;
            Sorties++;                     // 한 번 붓는 것이 출격 한 번이다

            // 지속 명령이면 물을 채워 같은 자리로 돌아간다. 소방차와 같은 방식이다.
            if (standingOrder) BeginRefill(grid, config);
            else { hasTarget = false; Activity = AircraftActivity.Returning; }
        }

        /// <summary>
        /// 선을 따라가며 폭만큼 뿌린다. 한 칸당 정해진 양을 쓰므로 적재량이 곧 그을 수 있는 선의 길이다.
        ///
        /// <b>시간 예산으로 한 틱에 여러 칸을 잇는다(2026-09-21).</b> 전에는 틱마다 한 칸 — 칸에 닿으면 뿌리고
        /// 반환해 남은 걸음을 버렸다. 계획 셀은 인접(1셀)이라 실효 살포 속도가 틱당 한 칸 = 10셀/초로
        /// 비행 속도(22 · 실제값이면 100~200)보다 느렸고, 속도를 올려도 선은 안 빨라졌다 — 옛
        /// <c>FireTruck.FollowRoute</c>(틱당 웨이포인트 하나)와 같은 모양. 지금은 <see cref="Unit.AdvanceToward"/>가
        /// 칸에 닿으면 쓴 시간만 빼고 남은 예산으로 다음 칸을 잇는다. 「실제」 속도 LAT(200셀/초)은 한 틱에
        /// 20칸을 긋는다. 실측은 <c>Probe Unit Speeds (measured)</c>의 「선 살포」 행.
        /// </summary>
        private void TickLineSpray(float dt, FireGrid grid, SimConfig config)
        {
            float budget = dt;
            while (budget > 0f)
            {
                if (planIndex >= plannedLine.Count || Load <= 0f)
                {
                    EndAirPass();
                    // 스쿠퍼는 선을 그대로 두고 물을 다시 퍼 온다.
                    if (IsScooper) { EndScooperPass(grid, config); return; }

                    hasTarget = false;
                    plannedLine.Clear();
                    planIndex = 0;
                    if (LoadFraction >= config.FixedWingLoiterMinLoadFraction)
                        BeginLoiter(grid, config);
                    else
                        Activity = AircraftActivity.Returning;
                    return;
                }

                Vector2Int cell = plannedLine[planIndex];
                if (!AdvanceToward(CellCenter(cell), SpeedOf(config), 1f, ref budget, config)) return;

                tickLeft = budget;
                SprayLineCell(cell, grid, config);
                if (IsScooper) sprayedThisPass = true;
                planIndex++;
            }
        }

        private void BeginLoiter(FireGrid grid, SimConfig config)
        {
            // 마지막 투하점 근처에서 지도 안으로 선회한다. 가장자리에서는 원의 중심을 안쪽으로 옮긴다.
            orbitRadius = Mathf.Min(config.FixedWingLoiterRadiusCells, Mathf.Min(grid.Width, grid.Height) * 0.5f);
            orbitCenter = new Vector2(Mathf.Clamp(Position.x, orbitRadius, grid.Width - orbitRadius),
                                      Mathf.Clamp(Position.y, orbitRadius, grid.Height - orbitRadius));
            Vector2 radial = Position - orbitCenter;
            orbitAngle = Mathf.Atan2(radial.y, radial.x);
            Activity = AircraftActivity.Loitering;
        }

        private void TickLoiter(float dt, SimConfig config)
        {
            Vector2 OrbitPoint() => orbitCenter + orbitRadius * new Vector2(Mathf.Cos(orbitAngle), Mathf.Sin(orbitAngle));

            float budget = dt;
            float speed = SpeedOf(config);
            if (!AdvanceToward(OrbitPoint(), speed, 1f, ref budget, config)) return;

            orbitStep = budget >= dt * .999f ? speed * config.EffectiveUnitSpeedScale * budget / orbitRadius : 0f;
            orbitAngle = Mathf.Repeat(orbitAngle + speed * config.EffectiveUnitSpeedScale * budget / orbitRadius,
                                      2f * Mathf.PI);
            Position = OrbitPoint();
        }

        /// <summary>
        /// 스쿠퍼의 투하 구간이 끝났다 — 선 끝까지 갔거나 탱크가 비었다. 선은 그대로 두고 급수하러 간다.
        ///
        /// <b>선 끝까지 갔으면 처음으로 감는다.</b> 탱크가 선보다 먼저 비면(250L × 24칸 = 6,000L) 다음 투하는 멈춘
        /// 칸에서 이어 가므로 여러 번에 걸쳐 선 전체를 덮고, 그다음에 처음부터 다시 돈다. 선이 짧아 탱크가 남은 채로
        /// 끝났으면 모자란 만큼만 채우고(활주가 그만큼 짧다) 처음부터 다시 뿌린다. 같은 칸에 연달아 다시 뿌리는 일은
        /// 없다 — 어느 쪽이든 사이에 급수가 끼므로 이미 뿌린 칸에 바로 되풀이하지 않는다.
        ///
        /// 출격은 <b>뿌린 구간 하나</b>가 한 번이다(헬기가 물 한 번 붓는 것을 한 번으로 세는 것과 같다) —
        /// 한 칸도 못 뿌리고 끝난 구간은 세지 않는다.
        /// </summary>
        private void EndScooperPass(FireGrid grid, SimConfig config)
        {
            if (sprayedThisPass) Sorties++;
            sprayedThisPass = false;

            if (planIndex >= plannedLine.Count) planIndex = 0;

            BeginRefill(grid, config);
        }

        /// <summary>선의 한 칸에 뿌린다 — 지연제는 <c>ApplyRetardant</c>, 물은 <c>DropWaterLineCell</c>.</summary>
        private void SprayLineCell(Vector2Int cell, FireGrid grid, SimConfig config)
        {
            NoteDrop(new Vector2(cell.x + .5f, cell.y + .5f), Mathf.Max(1f, config.LatLineWidth * .5f), CarriesRetardant);
            if (CarriesRetardant)
            {
                Vector2 along = PlanDirection();
                var across = new Vector2(-along.y, along.x);
                int half = config.RetardantLineWidth / 2;

                for (int w = -half; w <= half; w++)
                {
                    int nx = cell.x + Mathf.RoundToInt(across.x * w);
                    int ny = cell.y + Mathf.RoundToInt(across.y * w);
                    grid.ApplyRetardant(nx, ny);
                }

                Load = Mathf.Max(0f, Load - config.RetardantLitresPerCell);
            }
            else
            {
                float litres = Mathf.Min(Load, config.LatLitresPerCell);
                grid.DropWaterLineCell(cell, PlanDirection(), config.LatLineWidth, litres,
                                       config.LatMoistureGain, config.LatWetBlockSeconds, config.AirFireWaterMultiplier(kind));
                NoteAirHits(grid.LastAirDrop, CellCenter(cell));
                Load -= litres;
            }
        }

        /// <summary>계획 목록에서 지금 셀이 뻗어 가는 방향. 폭을 직각으로 주기 위함이다.</summary>
        private Vector2 PlanDirection()
        {
            if (plannedLine.Count < 2) return Vector2.right;

            int a = Mathf.Clamp(planIndex, 0, plannedLine.Count - 2);
            Vector2 d = plannedLine[a + 1] - plannedLine[a];
            return d.sqrMagnitude < 0.01f ? Vector2.right : d.normalized;
        }

        /// <summary>물을 채우러 간다. 헬기는 가까운 수면, 스쿠퍼는 가까운 급수 구간, 다른 고정익은 기지다.</summary>
        private void BeginRefill(FireGrid grid, SimConfig config)
        {
            if (ScoopsWater && grid.TryFindNearestWater(Position, out Vector2Int water))
            {
                waterTarget = water;
                Activity = AircraftActivity.Scooping;
                return;
            }

            if (IsScooper)
            {
                if (grid.TryFindScoopRun(Position, config.ScooperMinRunCells, out scoopRun))
                {
                    skimming = false;
                    waterTarget = new Vector2Int(Mathf.FloorToInt(scoopRun.start.x), Mathf.FloorToInt(scoopRun.start.y));
                    Activity = AircraftActivity.Scooping;
                    return;
                }

                // 급수 구간이 없다. 명령을 받을 때 이미 걸렀으니(UnitManager.CommandAerialLine) 여기 오는 일은 없어야 한다 —
                // 지도가 바뀌는 판 중간이 아니면. 물 없이 선을 되풀이할 수는 없으므로 선을 접고 기지로 돌아간다.
                plannedLine.Clear();
                planIndex = 0;
                hasTarget = false;
                standingOrder = false;
            }

            Activity = AircraftActivity.Returning;
        }

        /// <summary>
        /// 스쿠퍼의 급수. 구간 입구까지 순항 속도로 날아가 수면에 내려앉아(고도는 렌더러가 낮춘다) 구간을 따라 활주하며 채운다.
        ///
        /// <b>채우는 양은 시간이 아니라 달린 거리에 비례한다</b> — 최소 구간 길이(활주 속도 × 급수 시간)를 다 달리면 만재다.
        /// 활주 속도에 전역 이동 배율 같은 것이 걸려도 「구간을 달리면 찬다」가 그대로여야 해서다. 이동 배율 1에서는 정확히
        /// 급수 시간(12초)이고, 배율이 0.5면 활주가 절반 속도라 24초다. 이미 물이 있으면(선 끝에서 남은 채 온 경우) 모자란 만큼만 달리고 다 차면 구간 끝을 기다리지 않고 오른다.
        /// </summary>
        private void TickSkim(float dt, FireGrid grid, SimConfig config)
        {
            if (!skimming)
            {
                // 구간 입구까지 순항으로. 닿은 틱의 남은 시간은 버린다(한 틱 이하다).
                if (MoveToward(scoopRun.start, SpeedOf(config), dt, grid, config, false))
                    skimming = true;
                return;
            }

            float budget = dt;
            Vector2 before = Position;
            bool reachedEnd = AdvanceToward(scoopRun.end, config.ScooperSkimSpeedCellsPerSecond, 1f, ref budget, config);

            float travelled = Vector2.Distance(before, Position);
            Load = Mathf.Min(Capacity, Load + Capacity * travelled / config.ScooperMinRunCells);

            // HUD가 「언제 다시 뜨나」로 읽는다 — 헬기 급수와 같은 의미의 게임 분.
            float rate = config.ScoopLitresPerSecondFor(kind);
            ReadyInGameMinutes = (Capacity - Load) / rate * config.FireTimeScale / 60f;

            // 구간 끝에 닿았는데 덜 찼다면 구간이 최소 길이보다 짧은 것이다 — 구간 목록이 그럴 수 없게 만들지만,
            // 부동소수 오차로 만재 직전에 끝날 수 있어 만재로 맞춘다.
            if (!reachedEnd && Load < Capacity - 0.001f * Capacity) return;

            Load = Capacity;
            ReadyInGameMinutes = 0f;
            skimming = false;
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }

        private void TickScoop(float dt, FireGrid grid, SimConfig config)
        {
            // 수면까지 날아가서 퍼 올린다. 이 왕복이 헬기의 유일한 제약이다.
            if (!MoveToward(CellCenter(waterTarget), SpeedOf(config), dt, grid, config, false))
                return;

            // 소방차 급수와 같은 방식으로 초당 일정량씩 차오르고, 다 채우는 동안
            // 수면 위에 머문다. 도착 즉시 만재로 채우던 예전 방식은 탱크 크기가
            // 왕복 시간에 실리지 않았고, 화면에서도 급수가 일어난 것처럼 안 보였다.
            float rate = config.ScoopLitresPerSecondFor(kind);
            Load = Mathf.Min(Capacity, Load + rate * dt);

            // 남은 물량을 시간으로 환산해 둔다. HUD가 "언제 다시 뜨나"로 읽는다.
            ReadyInGameMinutes = (Capacity - Load) / rate * config.FireTimeScale / 60f;

            if (Load < Capacity) return;

            ReadyInGameMinutes = 0f;
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }

        private void TickReturn(float dt, FireGrid grid, SimConfig config)
        {
            // The live roster supplies the assigned facility's pad. Bench aircraft still supply the HQ pad.
            if (MoveToward(HomePosition, SpeedOf(config), dt, grid, config, false))
            {
                if (ScoopsWater && grid.CityControls && grid.TryFindNearestWater(Position, out _))   // 도시 헬기는 사람이 돌려보냈어도 재정비 없이 바로 다음 명령을 받는다(물은 강에서 푼다 · 2026-12-25)
                {
                    Activity = AircraftActivity.Idle;
                    IdleReason = "명령 없음";
                    return;
                }
                Activity = AircraftActivity.Loading;
                reloadTimer = config.TurnaroundSecondsFor(kind);
            }
        }

        private void TickLoad(float dt, SimConfig config)
        {
            reloadTimer -= dt;

            // 남은 시간을 게임 분으로 환산해 둔다. HUD가 그대로 읽는다.
            ReadyInGameMinutes = Mathf.Max(0f, reloadTimer) * config.FireTimeScale / 60f;
            if (reloadTimer > 0f) return;

            Load = Capacity;

            // 고정익은 한 번 나갔다 오는 것이 출격이다. 스쿠퍼는 기지로 돌아오지 않고 뿌린 구간마다 세므로
            // (EndScooperPass) 여기서 또 세면 취소 뒤 재적재마다 한 번씩 부풀어 오른다.
            if (UsesLine && !IsScooper) Sorties++;

            // 정비 중에 받아 둔 목표가 있으면 바로 나간다.
            Activity = hasTarget ? AircraftActivity.Outbound : AircraftActivity.Idle;
            IdleReason = hasTarget ? "" : "명령 없음";
        }
    }
}
