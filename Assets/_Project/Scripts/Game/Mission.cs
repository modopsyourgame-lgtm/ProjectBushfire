using System;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Diagnostics;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Game
{
    public enum MissionPhase
    {
        /// <summary>대기. 다음 화재를 기다린다.</summary>
        Standby,
        /// <summary>화재 진행 중.</summary>
        Active,
        /// <summary>종료. 결과 화면.</summary>
        Report,
        /// <summary>
        /// 비화재 계절. <b>발화가 구조적으로 불가능하다</b> — TickStandby를
        /// 아예 안 지난다.
        ///
        /// <c>armed</c>를 재사용하지 않은 이유: armed는 "정산·상점을 보는 동안
        /// 발화 금지" 한 가지 뜻이고, 거기에 "겨울이라 발화 금지"를 얹으면
        /// 하나가 두 뜻을 갖는다. 그러면 어느 쪽 때문에 안 붙는지 알 수 없다.
        ///
        /// <b>끝에 추가했다</b> — 직렬화되는 열거형은 중간에 끼우면 안 된다.
        /// </summary>
        OffSeason,
    }

    /// <summary>달력이 한 칸 넘어간 결과. <see cref="Mission.TryAdvanceCalendar"/>가 돌려준다.</summary>
    public enum CalendarStep
    {
        None,
        /// <summary>같은 여름 안에서 다음 화재로.</summary>
        NextFire,
        /// <summary>여름이 끝나 겨울로.</summary>
        EnterOffSeason,
        /// <summary>겨울이 끝나 다음 해 여름으로.</summary>
        EnterFireSeason,
    }

    /// <summary>
    /// 한 판의 흐름: 발화 → 출동 → 진압 → 정산 → 다음 화재.
    /// 시뮬(FireGrid)과 유닛(UnitManager)을 읽기만 하고, 판정과 점수만 담당한다.
    /// </summary>
    public class Mission
    {
        private readonly SimConfig config;
        private readonly PlayerProfile profile;
        private readonly CheckpointRandom rng;

        private float phaseClock;          // 현재 단계에 머문 시뮬 시간
        private bool arrived;

        // 발화 허가. 플레이어가 "다음 화재로"를 누르기 전까지는 불이 나지 않는다.
        // 상점을 둘러보는 동안 뒤에서 불이 붙으면 결과 화면이 의미를 잃는다.
        private bool armed = true;

        /// <summary>몇 번째 화재인지(0부터). 화재 규모 스케일링의 기준이다.</summary>
        public int MissionIndex { get; private set; }

        /// <summary>이번 화재의 규모 계수. 발화 시점에 고정된다.</summary>
        public float FireScale { get; private set; } = 1f;

        /// <summary>이번 화재에서 실제로 붙은 발화 지점 수.</summary>
        public int IgnitionCount { get; private set; }

        public MissionPhase Phase { get; private set; } = MissionPhase.Standby;

        /// <summary>발화 지점. 알림 클릭으로 카메라가 이동할 목표.</summary>
        public Vector2Int IgnitionCell { get; private set; }

        /// <summary>발화 후 경과 게임 분.</summary>
        public float ElapsedGameMinutes => phaseClock * config.FireTimeScale / 60f;

        /// <summary>최초 도달까지 걸린 게임 분. 아직이면 -1.</summary>
        public float ArrivalGameMinutes { get; private set; } = -1f;

        /// <summary>발화 시점에 고정한 난이도. 늦게 가서 불을 키워도 오르지 않는다.</summary>
        public MissionDifficulty Difficulty { get; private set; }

        /// <summary>발화 시점에 고정한 잠재 규모(0~1).</summary>
        public float PotentialScale => Difficulty.PotentialScale;

        public float DifficultyMultiplier => Mathf.Max(1f, Difficulty.Multiplier);
        public string DifficultyBreakdown => Difficulty.Breakdown;

        public bool Contained { get; private set; }

        /// <summary>통제 완료(활성 화선 0) 시각. 아직이면 -1.</summary>
        public float ContainedGameMinutes { get; private set; } = -1f;

        /// <summary>통제 완료 후 잔불정리 단계인지. 소방차 목표 선택이 여기서 갈린다.</summary>
        public bool MoppingUp => Phase == MissionPhase.Active && Contained;

        /// <summary>정산 시점의 경과 게임 분. Report로 넘어가며 phaseClock이 0이 되므로
        /// 여기 붙들어 둔다. 불도저 대여료처럼 판 길이에 비례하는 비용이 쓴다.</summary>
        public float ReportGameMinutes { get; private set; }

        /// <summary>정산 시점의 통제율(0~1). 종료 후 격자가 계속 도므로 여기 붙들어 둔다.</summary>
        public float ReportContainmentFraction { get; private set; }
        public MissionScore Score { get; private set; }

        /// <summary>지금까지 번 포인트 총합. 실제 잔액은 PlayerProfile이 들고 있다.</summary>
        public float TotalPoints => profile != null ? profile.LifetimePoints : 0f;

        /// <summary>발화 허가가 났는지. 대기 화면에서 "곧 발화"인지 "대기 중"인지 가른다.</summary>
        public bool IsArmed => armed;

        /// <summary>
        /// 다음 화재까지 남은 유예(시뮬 초). 정산 중이 아니면 -1.
        ///
        /// <b>armed를 없애지 않았다.</b> armed는 "정산·상점을 보는 동안 발화 금지"라는
        /// 한 가지 일을 하고 그건 여전히 필요하다. 바뀐 것은 그 금지가 <b>무한정</b>
        /// 이었다는 점이다 — 플레이어가 누르기 전까지 시간이 멈춘 것과 같아
        /// 상점을 아무리 들여다봐도 잃는 것이 없었다. 이제 유예에 끝이 있다.
        ///
        /// 시계는 <see cref="Tick"/> 맨 위에서 단계와 무관하게 흐르므로 상점을
        /// 열어 둔 채로도 간다. 러너가 상점 때문에 시뮬을 멈추지 않는다.
        /// </summary>
        public float SecondsUntilNextFire =>
            Phase == MissionPhase.Report
                ? Mathf.Max(0f, config.ReportGraceSeconds - phaseClock) : -1f;

        /// <summary>
        /// 유예가 끝났다. <b>Mission이 스스로 넘어가지는 않는다</b> — 다음 판은
        /// 격자 초기화·유닛 재배치와 한 몸이라, 그 셋을 쥔 러너가 같이 해야 한다.
        /// 여기서 혼자 넘어가면 지도는 옛 불이 그대로인 채 미션만 새것이 된다.
        /// </summary>
        public bool GraceExpired =>
            Phase == MissionPhase.Report && phaseClock >= config.ReportGraceSeconds;

        /// <summary>
        /// 발화 대기의 길이(시뮬 초). 대기 단계의 시계(<c>phaseClock</c>)가 여기에 닿으면
        /// 발화한다. <b>「발화 전 명령」의 0점이 이 시각이다</b> — <see cref="NoteCommand"/>가
        /// 대기 중 명령을 (phaseClock − 이 값)의 음수 게임분으로 남긴다. 셋(대기 판정 ·
        /// 남은 분 · 첫 명령)이 같은 식을 따로 쓰던 것을 하나로 모았다.
        /// </summary>
        private float IgnitionWaitSeconds =>
            config.IgnitionIntervalGameMinutes * 60f / config.FireTimeScale;

        /// <summary>발화까지 남은 게임 분. 허가 전이면 -1.</summary>
        public float MinutesUntilIgnition
        {
            get
            {
                if (!armed || Phase != MissionPhase.Standby) return -1f;
                return Mathf.Max(0f, IgnitionWaitSeconds - phaseClock) * config.FireTimeScale / 60f;
            }
        }

        /// <summary>새 발화가 방금 일어났는지. 알림을 띄우는 쪽에서 소비한다.</summary>
        public bool HasFreshAlert { get; private set; }

        /// <summary>
        /// 발화 배너를 클릭한 시각(경과 게임분). −1이면 안 눌렀다.
        ///
        /// <b>출동 지연 N을 추정에서 실측으로 바꾸는 계기다.</b> 벤치의 N은
        /// 「발화 후 몇 게임분에 첫 명령이 나가나」인데, 그 값을 게임 안 상수
        /// 둘에서 <b>유추</b>해 10으로 골랐다. 사람이 실제로 몇 분 걸리는지는
        /// 아무도 안 쟀다. 이 둘이 그것을 판마다 남긴다.
        /// </summary>
        public float AlertClickGameMinutes { get; private set; } = -1f;

        /// <summary>
        /// 이 판에서 <b>첫 명령</b>이 나간 시각(경과 게임분). <b>발화 전 명령이면 음수</b> —
        /// 예정 발화 시각(대기가 차는 순간)을 0으로 놓은 값이라 −2.0(대기 2게임분의 첫 프레임)
        /// ~ 0이다. 명령이 없었으면 <c>NaN</c>(<see cref="HasFirstCommand"/>로 본다). −1을
        /// 「없음」으로 쓰던 것을 바꿨다 — 음수가 값이 되었으므로.
        ///
        /// <b>왜 음수를 남기나(2026-09-21 · 웹 클로드).</b> 발화 전 명령을 안 세면 가장 빠른
        /// 플레이(카운트다운에 맞춰 미리 보내기)가 「명령 없음」으로 찍힌다 — 부호 뒤집힘.
        /// 사람 9/17 둘째 세션 미션 1이 그것이었다(발화 전에 차를 보냈는데 「명령 없음 ·
        /// 최초 방수 0.6」). 음수로 남기면 선배치가 값으로 보이고, 벤치 N(0이 바닥)과 대 볼 때
        /// 「사람이 벤치보다 앞에 있었다」가 숫자로 드러난다.
        ///
        /// <b>이 값이 곧 N이다.</b> 단위가 벤치의 N(<c>firstOrderGameMinutes</c>)과 같은
        /// 게임분이므로 환산이 필요 없고, 배속을 올려 놓고 명령하면 그만큼 커진다 — 불이 실제로
        /// 겪은 시간이라는 뜻에서 그것이 맞는 값이다.
        /// </summary>
        public float FirstCommandGameMinutes { get; private set; } = float.NaN;

        /// <summary>
        /// 이 판의 방치 그림자(<see cref="NeglectShadow"/>). 발화 직후 잡아 워커에서 미리 돌리고, 정산에서
        /// <see cref="RevenueTimeScaleMinutes"/>로 읽는다. <c>RevenueTimeScaleFraction</c>이 0이면 null(자 = 판 제한).
        /// </summary>
        private NeglectShadow revenueShadow;

        /// <summary>
        /// 수익 시간 계수의 자(게임분). 그림자가 있으면 그 값(T20 등), 없으면 판 제한. <b>정산에서 한 번</b> 읽어
        /// 고정한다 — 그림자가 아직 도는 중이면 끝날 때까지 기다린다(게임에서 1~2분에 잡은 판이 그 자리다).
        /// </summary>
        public float RevenueTimeScaleMinutes { get; private set; } = -1f;

        /// <summary>정산 화면·계기용 — 이 판의 자가 그림자에서 왔나(참) 판 제한인가(거짓).</summary>
        public bool RevenueTimeScaleFromShadow { get; private set; }

        /// <summary>그림자가 실제로 돈 벽시계 초 — 마지막 정산의 것(계기). 정산이 확정을 얼마나 기다렸을지의 자릿수.</summary>
        /// <summary>지금 타는 불의 방치 계산이 끝났나(없으면 참) — 이 불을 지금 정산하면 정산 프레임에 바로 확정된다. 확인용 실행기가 읽는다.</summary>
        public bool RevenueShadowDone => revenueShadow == null || revenueShadow.IsDone;

        public double RevenueShadowWallSeconds => LastSettlement?.Shadow?.WallSeconds ?? revenueShadow?.WallSeconds ?? 0.0;

        /// <summary>
        /// 정산했지만 아직 확정 못 한 판들(오래된 것이 앞). <b>정산이 방치 그림자를 기다리지 않는다</b>(2026-12-10) — 불이 그림자보다
        /// 먼저 꺼지면 정산 순간의 값(<see cref="ScoreInputs"/>)만 붙들어 두고 판은 바로 넘어간다. 그림자가 끝나면
        /// <see cref="ConfirmReadySettlements"/>가 앞에서부터 차례로 확정한다 — 점수 · 포인트 · 장부는 그때 한 번만 들어간다.
        /// 차례를 지키는 이유: 장부와 「마지막 점수」가 판 순서대로 쌓여야 한다.
        /// </summary>
        private readonly List<FireSettlement> pendingSettlements = new();

        /// <summary>
        /// 참이면 정산이 방치 그림자를 기다리지 않고 확정을 미룬다(게임 러너가 켠다 — <c>GameSession.DeferSettlements</c>).
        /// 거짓(기본)이면 옛 동작 그대로 정산 순간에 그림자를 기다려 그 틱에 확정한다 — 정산 직후 <see cref="Score"/>를 읽는 벤치 ·
        /// 프로브(에디터 Play 중 Tools로 돌리면 그림자가 비동기다)가 늘 확정값을 읽는다.
        /// </summary>
        public bool DeferSettlement { get; set; }

        /// <summary>확정을 기다리는 정산이 있나. 있으면 저장을 미룬다(<c>GameSession</c>).</summary>
        public bool HasPendingSettlement => pendingSettlements.Count > 0;

        /// <summary>가장 최근 정산(확정 전일 수 있다). 영수증이 이것을 들고 있다가 확정되면 확정값을 보인다.</summary>
        public FireSettlement LastSettlement { get; private set; }

        /// <summary>정산 하나가 확정됐다(점수 · 포인트 · 장부가 막 들어갔다).</summary>
        public event Action<FireSettlement> SettlementConfirmed;

        /// <summary>발화 번호 — 확정이 늦게 와도 그 사이 새 불이 붙었는지 가른다(새 불의 자를 덮지 않게).</summary>
        private int ignitionSerial;

        /// <summary>이 판에서 명령이 하나라도 나갔나. <see cref="FirstCommandGameMinutes"/>의 「없음」 판정.</summary>
        public bool HasFirstCommand => !float.IsNaN(FirstCommandGameMinutes);

        /// <summary>
        /// 판을 가로질러 흐르는 계절 시계. <b>Mission이 들고 있는 이유</b> —
        /// 이미 단계 시계(phaseClock)를 매 틱 굴리고 있고, 판이 바뀌어도
        /// Mission은 새로 만들어지지 않는다(격자·유닛만 새로 만든다).
        /// 러너가 따로 들면 판이 바뀔 때마다 넘겨 주는 배선이 하나 늘고,
        /// 그 배선을 빠뜨리면 계절이 조용히 리셋된다.
        /// </summary>
        public SeasonClock Season { get; }

        /// <summary>
        /// 이번 해의 장부(판 수 · 잃은 땅 · 순직 · 번 돈 · 연초 레벨). 판이 끝나는 순간 <see cref="YearLedger.RecordFire"/>,
        /// 겨울이 끝나 새 해로 넘어갈 때 <see cref="YearLedger.Close"/>가 불린다. <b>저장에 들어간다</b> — 판 사이 자동 저장이
        /// 일상이라 해 중간 저장이 곧 일반 경우다.
        /// </summary>
        public YearLedger Ledger { get; } = new YearLedger();

        /// <summary>
        /// 방금 끝난 해의 요약. <see cref="BeginFireSeason"/>이 채운다(그 직전까지 <c>null</c>). 한 해 결과 화면이 읽는다 —
        /// 장부는 닫힌 뒤 새 해의 것이라 화면이 장부를 직접 읽으면 안 된다.
        /// </summary>
        public YearSummary LastYearSummary { get; private set; }

        public Mission(SimConfig config, int seed, PlayerProfile profile = null)
        {
            this.config = config;
            this.profile = profile;
            rng = new CheckpointRandom(seed);
            Season = new SeasonClock(config);
            Ledger.Open(profile);
        }

        /// <summary>
        /// 불러오기 전용 — 저장한 달력 · 판 번호 · 단계를 되돌린다. <b>판 사이 체크포인트만</b> 받는다:
        /// Standby의 남은 카운트다운·OffSeason·Report의 남은 유예를 그대로 복원한다. Active는 받지 않는다.
        /// 점수와 정산 화면 자료는 ImportDetails로 함께 복원한다.
        /// </summary>
        public void ImportCheckpoint(CalendarState calendar)
        {
            var season = Enum.IsDefined(typeof(Bushfire.Game.Season), calendar.season)
                ? (Bushfire.Game.Season)calendar.season
                : Bushfire.Game.Season.Fire;
            Season.ImportState(season, calendar.year, calendar.clockGameMinutes);

            MissionIndex = Mathf.Max(0, calendar.missionIndex);

            Contained = false;
            ContainedGameMinutes = -1f;
            arrived = false;
            ArrivalGameMinutes = -1f;
            HasFreshAlert = false;
            AlertClickGameMinutes = -1f;
            FirstCommandGameMinutes = float.NaN;
            revenueShadow = null;
            RevenueTimeScaleMinutes = -1f;
            DiscardPendingSettlements();

            Phase = (MissionPhase)calendar.phase;
            phaseClock = calendar.phaseClock;
            armed = calendar.armed;
            rng.ImportState(calendar.ignitionRandom);
        }

        public float PhaseClockSeconds => phaseClock;
        public RandomState ExportRandomState() => rng.ExportState();

        public MissionCheckpointState ExportDetails() => new()
        {
            arrived = arrived, fireScale = FireScale, ignitionCount = IgnitionCount,
            ignitionCell = IgnitionCell, arrivalGameMinutes = ArrivalGameMinutes,
            difficulty = Difficulty, contained = Contained, containedGameMinutes = ContainedGameMinutes,
            reportGameMinutes = ReportGameMinutes, reportContainmentFraction = ReportContainmentFraction,
            score = Score, revenueTimeScaleMinutes = RevenueTimeScaleMinutes,
            revenueTimeScaleFromShadow = RevenueTimeScaleFromShadow, hasFreshAlert = HasFreshAlert,
            alertClickGameMinutes = AlertClickGameMinutes, hasFirstCommand = HasFirstCommand,
            firstCommandGameMinutes = HasFirstCommand ? FirstCommandGameMinutes : 0f,
        };

        public void ImportDetails(MissionCheckpointState state)
        {
            arrived = state.arrived;
            FireScale = state.fireScale;
            IgnitionCount = state.ignitionCount;
            IgnitionCell = state.ignitionCell;
            ArrivalGameMinutes = state.arrivalGameMinutes;
            Difficulty = state.difficulty;
            Contained = state.contained;
            ContainedGameMinutes = state.containedGameMinutes;
            ReportGameMinutes = state.reportGameMinutes;
            ReportContainmentFraction = state.reportContainmentFraction;
            Score = state.score;
            RevenueTimeScaleMinutes = state.revenueTimeScaleMinutes;
            RevenueTimeScaleFromShadow = state.revenueTimeScaleFromShadow;
            HasFreshAlert = state.hasFreshAlert;
            AlertClickGameMinutes = state.alertClickGameMinutes;
            FirstCommandGameMinutes = state.hasFirstCommand ? state.firstCommandGameMinutes : float.NaN;
            revenueShadow = null; // 완료된 정산 결과를 읽기 위해 워커를 다시 돌리지 않는다.
        }

        public void ImportPendingYearSummary(YearSummary summary)
        {
            LastYearSummary = summary != null && summary.Year > 0 ? summary : null;
            if (LastYearSummary != null) LastYearSummary.Purchases ??= new System.Collections.Generic.List<PurchaseLine>();
        }
        public void AcknowledgeYearSummary() => LastYearSummary = null;

        /// <summary>배너를 눌렀다. <b>처음 한 번만</b> 시각을 남긴다.</summary>
        public void ConsumeAlert()
        {
            if (HasFreshAlert && AlertClickGameMinutes < 0f)
                AlertClickGameMinutes = ElapsedGameMinutes;

            HasFreshAlert = false;
        }

        /// <summary>
        /// 플레이어가 명령을 냈다. <b>처음 한 번만</b> 시각을 남긴다.
        /// <c>FireSimRunner.NotifyCommandIssued</c> 하나가 부른다. 거기를
        /// 지나는 것은 <b>명령 네 종류</b>(화점 우클릭 · 살수 조준 · 방화선 ·
        /// 항공 선)이고, <b>긴급 이탈과 선택은 안 지난다.</b> 아무 일도 안 한
        /// 명령도 걸리므로 이 값은 <b>하한</b>이다 — 그쪽 주석을 같이 볼 것.
        ///
        /// <b>발화 대기 중 명령도 남긴다 — 음수로.</b> 대기가 찰 때 발화하므로
        /// (phaseClock − 대기 길이)가 「예정 발화 몇 게임분 전」이다. 발화 허가가 없거나
        /// (정산 중) 여름 창이 닫혔으면 예정 발화가 없어 안 남긴다 — 겨울 명령도 같다.
        /// 발화 셀을 못 뽑아 한 틱 미끄러지는 경우는 0.04게임분 오차로 둔다.
        /// </summary>
        public void NoteCommand()
        {
            if (HasFirstCommand) return;

            if (Phase == MissionPhase.Active)
                FirstCommandGameMinutes = ElapsedGameMinutes;
            else if (Phase == MissionPhase.Standby && armed && !Season.Expired)
                FirstCommandGameMinutes =
                    (phaseClock - IgnitionWaitSeconds) * config.FireTimeScale / 60f;
        }

        /// <summary>숲 자연 발화를 허락하나. 도시 화재 규칙에서 산불이 열리기 전에는 세션이 끈다. 기본 참(벤치 · 옛 규칙).</summary>
        public bool NaturalIgnitionAllowed { get; set; } = true;

        public void Tick(float dt, FireGrid grid, UnitManager units, FireStation station)
        {
            phaseClock += dt;

            // 계절 시계는 단계와 무관하게 흐른다. 정산 중에도, 겨울에도 간다 —
            // 상점을 열어 둔 채로도 달력이 가야 방치에 값이 붙는다.
            Season.Tick(dt);

            switch (Phase)
            {
                case MissionPhase.Standby: TickStandby(grid, units, station); break;
                case MissionPhase.Active: TickActive(grid, units); break;

                // Report  유예는 phaseClock으로 본다(SecondsUntilNextFire).
                // OffSeason 아무것도 안 한다. 발화 경로를 지나지 않는 것이 전부다.
            }
        }

        private void TickStandby(FireGrid grid, UnitManager units, FireStation station)
        {
            if (!armed) return;   // 플레이어가 다음 화재를 시작하기 전이다

            // 여름 창이 닫혔다. 진행 중인 판은 끝까지 가지만 새 불은 안 붙는다 —
            // 「여름 2,160분」의 뜻이 판의 총 길이가 아니라 발화 창이라는 것이
            // 여기 한 줄이다.
            if (Season.Expired) return;

            // 도시 화재 규칙 — 항공 장비를 갖추기 전에는 숲 자연 발화가 없다(세션이 정한다 · 기본 참).
            if (!NaturalIgnitionAllowed) return;

            if (phaseClock < IgnitionWaitSeconds) return;

            using var timing = LongFrameRecorder.Measure(LongFrameSection.Ignition);
            using var ignitionSample = FrameProfile.Ignition.Auto();
            if (!grid.TryPickNaturalIgnition(rng, out Vector2Int cell)) return;

            // 규모는 발화 '전에' 적용해야 한다 — 연료를 바꾸는 일이라
            // 불이 붙은 뒤에 부르면 진행 중인 화재의 조건이 바뀐다.
            //
            // ⚠ 2026-09-22 연차 축 이관 — 난이도 축을 MissionIndex(한 여름 안에서 몇 번째 화재인가)에서
            // Season.Year(몇 년차인가)로 옮겼다. "잘할수록 더 빨리 더 어려워진다"는 되먹임(MissionIndex가
            // 화재를 잡을수록 빨리 오르는 것)을 끊는 것이 이 축의 뜻이다 — 한 해 안에서는 몇 건을 겪든
            // 규모가 안 바뀐다. 옛 FireScaleAt(MissionIndex)는 벤치 전용으로 그대로 남았다(SimConfig.cs 참조).
            FireScale = config.FireScaleAtYear(Season.Year);
            grid.SetFireScale(FireScale);

            if (!grid.TryIgnite(cell.x, cell.y)) return;
            IgnitionCount = 1;

            // 동시 발화도 연차의 함수다 — 연차마다 「2건 이상이 될 확률」을 고정한 표(SimConfig의 yearTwoIgnitionChance ·
            // yearThreeIgnitionChance, T3 · 2026-10-02)를 읽는다. 해 안에서는 확률이 안 변하고(계단형의 뜻), 확률이
            // (0,1) 안인 해만 rng를 뽑는다 — 첫 발화 자리는 이 줄 앞에서 이미 뽑혔으므로 표가 바뀌어도 같다.
            int wanted = config.SimultaneousIgnitionsAtYear(Season.Year, rng);
            for (int attempt = 0; attempt < 60 && IgnitionCount < wanted; attempt++)
            {
                if (!grid.TryPickNaturalIgnition(rng, out Vector2Int extra)) break;
                if (Vector2.Distance(extra, cell) < 40f) continue;
                if (grid.TryIgnite(extra.x, extra.y)) IgnitionCount++;
            }

            BeginActiveFire(grid, units, station, cell);
        }

        /// <summary>
        /// 건물에서 번진 불(도시 화재 1단계) — 건물 세기 80 이상이면 바로 옆 초지 · 관목에 불을 놓는다. 숲 산불 조건과 무관하다.
        /// 진행 중인 산불이 있으면 그 판에 더하고(격자 착화만), 발화 대기 중이면 그 칸 하나로 판을 연다(자연 발화와 같은 시작 —
        /// 규모 · 난이도 · 방치 그림자). 여름 창이 닫혔거나 정산 · 겨울이면 안 붙인다. 붙였으면 참.
        /// </summary>
        public bool TryStartFireAt(FireGrid grid, UnitManager units, FireStation station, Vector2Int cell)
        {
            if (Phase == MissionPhase.Active) return grid.TryIgnite(cell.x, cell.y);
            if (Phase != MissionPhase.Standby || !armed || Season.Expired || !Season.IsFireSeason) return false;

            using var timing = LongFrameRecorder.Measure(LongFrameSection.Ignition);
            FireScale = config.FireScaleAtYear(Season.Year);
            grid.SetFireScale(FireScale);
            if (!grid.TryIgnite(cell.x, cell.y)) return false;
            IgnitionCount = 1;
            BeginActiveFire(grid, units, station, cell);
            return true;
        }

        /// <summary>발화가 다 붙은 뒤 판을 연다 — 자연 발화와 건물에서 번진 불이 같이 지난다.</summary>
        private void BeginActiveFire(FireGrid grid, UnitManager units, FireStation station, Vector2Int cell)
        {
            IgnitionCell = cell;
            using (LongFrameRecorder.Measure(LongFrameSection.IgnitionDifficulty))
            using (FrameProfile.IgnitionDifficulty.Auto())
                Difficulty = MissionDifficulty.Evaluate(config, grid, units, station, cell);

            // 방치 그림자 — 발화가 다 붙은 지금의 지도(방화선 · 규모 · 발화 셀)로 잡아 미리 돌린다.
            // 정산에서 자(尺)로 쓴다. 비율 0이면 옛 식(판 제한)이라 안 만든다.
            revenueShadow = null;
            RevenueTimeScaleFromShadow = false;
            RevenueTimeScaleMinutes = -1f;
            ignitionSerial++;
            if (config.RevenueTimeScaleFraction > 0f)
            {
                using var shadowTiming = LongFrameRecorder.Measure(LongFrameSection.Shadow);
                revenueShadow = NeglectShadow.Capture(grid, config, IgnitionWaitSeconds, config.RevenueTimeScaleFraction);
                revenueShadow.StartAsync();
                RevenueTimeScaleFromShadow = true;
            }

            LongFrameRecorder.NoteIgnition();
            Phase = MissionPhase.Active;
            phaseClock = 0f;
            arrived = false;
            ArrivalGameMinutes = -1f;
            HasFreshAlert = true;

            // 첫 명령·배너 클릭은 <b>여기서 되돌리지 않는다.</b> 발화 전 명령(음수)을
            // 남기게 되면서 되돌리는 자리를 대기 진입(BeginNextFire)으로 옮겼다 —
            // 여기서 지우면 방금 남긴 발화 전 값이 사라진다(부호 뒤집힘의 원인이 그것이었다).

            Debug.Log($"[발화 {MissionIndex + 1}번째] ({cell.x},{cell.y}) · " +
                      $"규모 ×{FireScale:F2} · 동시 {IgnitionCount}건 · " +
                      $"잠재 {PotentialScale:F2} · 난이도 ×{DifficultyMultiplier:F2}  " +
                      $"[{DifficultyBreakdown}]");
        }

        private void TickActive(FireGrid grid, UnitManager units)
        {
            if (!arrived && AnyTruckEngaged(grid, units))
            {
                arrived = true;
                ArrivalGameMinutes = ElapsedGameMinutes;
                Debug.Log($"[도달] 최초 방수까지 게임 {ArrivalGameMinutes:F1}분");
            }

            // 종료는 두 단계다.
            //
            //   1단계 통제 완료 — 활성 화선 0. 더 번질 곳이 없다. 알림만 뜨고 계속한다.
            //   2단계 진압 완료 — 연소중·잔불 0. 이때 판이 끝난다.
            //
            // 통제만으로 끝내면 안이 아직 타는데 완료가 떠서 어색하다. (단계 진압 이전에는 물이 반쯤 닿은 셀이
            // 잔불이 되어 방치하면 되살아났다 — 이제 물은 잔불을 안 만들고, 안쪽에 남은 불은 Burning 그대로
            // 낮은 등급으로 타다 꺼지거나 소진된다. 잔불 상태는 코드에만 남은 죽은 경로다.)
            //
            // 예전에 655게임분까지 늘어졌던 것은 유칼립투스림 한 셀이 1200 시뮬초를
            // 타는 동안 플레이어가 손댈 방법이 없어 그냥 기다렸기 때문이다. 지금은
            // 소방차가 통제 후 잔불정리로 넘어가 직접 끈다.
            if (!Contained && grid.ActiveFrontCells == 0)
            {
                Contained = true;
                ContainedGameMinutes = ElapsedGameMinutes;
                Debug.Log($"[통제 완료] 게임 {ContainedGameMinutes:F1}분 · " +
                          $"남은 연소 {grid.BurningCount} — " +
                          "잔불정리로 넘어간다.");
            }

            bool extinguished = grid.BurningCount == 0 && grid.SmoulderingCount == 0;
            bool timeout = ElapsedGameMinutes >= config.MissionLimitGameHours * 60f;
            if (!extinguished && !timeout) return;
            ReportGameMinutes = ElapsedGameMinutes;
            ReportContainmentFraction = grid.ContainmentFraction;

            // 정산 순간에 격자 · 유닛에서 읽을 것을 전부 읽어 둔다. 자(방치 그림자)는 기다리지 않는다 — 그림자가 이미 끝났으면
            // (벤치는 동기라 늘 끝나 있다) 바로 아래에서 같은 틱에 확정하고, 아니면 확정 대기열에 남긴 채 판을 넘긴다.
            // 확정은 ConfirmReadySettlements 하나가 한다 — 점수 · 포인트 · 장부는 거기서 판당 정확히 한 번 들어간다.
            var settlement = new FireSettlement(
                MissionIndex + 1, MissionScore.Capture(config, grid, units, this), revenueShadow, ignitionSerial,
                RevenueTimeScaleFromShadow, Contained, ReportContainmentFraction, ArrivalGameMinutes, DifficultyBreakdown);
            revenueShadow = null;
            LastSettlement = settlement;
            pendingSettlements.Add(settlement);
            ConfirmReadySettlements(wait: !DeferSettlement);
            if (!settlement.Confirmed)
                Debug.Log($"[정산 대기] 화재 {settlement.Number} · 방치 계산이 끝나면 수익 계수와 포인트를 확정한다 " +
                          $"(대기 중 {pendingSettlements.Count}건)");

            Phase = MissionPhase.Report;
            phaseClock = 0f;
            armed = false;   // 결과 화면·상점을 보는 동안은 발화하지 않는다

            // <b>사람의 첫 명령 시각을 판마다 남긴다.</b> 벤치의 첫 명령 시각 N과 단위가
            // 같은 게임분이므로 그대로 대 볼 수 있다. 「−」는 안 누름/안 명령함이다.
            // 태그는 [반응]이었다 — 2026-09-17 사람 5판 중 2판이 0.0분이라 반응이 아니라
            // 카운트다운에 맞춘 예측이 섞인 값임이 드러나 [첫 명령]으로 바꿨다.
            // 첫 명령이 음수면 발화 전(카운트다운 중) 명령이다 — 「(발화 전)」을 붙여
            // 벤치 N(바닥 0)과 대 볼 때 부호를 놓치지 않게 한다.
            Debug.Log($"[첫 명령] 배너 클릭 " +
                      (AlertClickGameMinutes >= 0f
                          ? $"{AlertClickGameMinutes:F1}분" : "— (안 누름)") +
                      " · 첫 명령 " +
                      (!HasFirstCommand ? "— (명령 없음)"
                          : FirstCommandGameMinutes < 0f
                              ? $"{FirstCommandGameMinutes:F1}분 (발화 전)"
                              : $"{FirstCommandGameMinutes:F1}분") +
                      $" · 최초 방수 " +
                      (ArrivalGameMinutes >= 0f
                          ? $"{ArrivalGameMinutes:F1}분" : "— (미도달)"));
        }

        /// <summary>소방차 중 하나라도 실제로 불에 물을 대기 시작했는지.</summary>
        private static bool AnyTruckEngaged(FireGrid grid, UnitManager units)
        {
            foreach (FireTruck truck in units.AllGroundTrucks)
                if (truck.Activity == TruckActivity.Suppressing && !truck.IndirectMode) return true;
            return false;
        }

        /// <summary>
        /// 겨울로 넘어갈 때다 — 여름 창이 닫혔고 지금 판도 끝났다.
        ///
        /// 판이 <b>Active</b>이면 아직 아니다. 판 중간에 계절이 바뀌면 점수
        /// 정산이 이상해진다(E1).
        /// </summary>
        public bool WinterDue => IsWinterDue(GraceExpired);

        private bool IsWinterDue(bool reportDone) =>
            Season.IsFireSeason && Season.Expired && (Phase == MissionPhase.Standby || reportDone);

        /// <summary>여름으로 넘어갈 때다. 겨울은 기다릴 판이 없어 창이 닫히면 끝이다.</summary>
        public bool SummerDue => Phase == MissionPhase.OffSeason && Season.Expired;

        /// <summary>
        /// 달력을 한 칸 넘긴다. <b>격자·유닛은 안 건드린다</b> — 부른 쪽이 이어서 한다.
        /// 다음 판은 격자 초기화·유닛 재배치와 한 몸이고, 그 셋을 쥔 것은 러너다.
        ///
        /// <b>순서가 규칙이다.</b> 겨울 진입이 다음 화재보다 먼저다 — 둘 다
        /// 성립하는 순간(창이 닫힌 뒤의 유예 만료)이 실제로 있고, 그때
        /// 다음 화재를 먼저 보면 겨울을 건너뛴다.
        ///
        /// 러너와 벤치가 같은 함수를 지난다. 판단을 두 곳에 두면 한쪽만
        /// 고쳐지는 날이 온다.
        /// </summary>
        public CalendarStep TryAdvanceCalendar(bool skipReportGrace = false)
        {
            bool reportDone = GraceExpired || (skipReportGrace && Phase == MissionPhase.Report);
            if (IsWinterDue(reportDone)) { BeginOffSeason(); return CalendarStep.EnterOffSeason; }
            if (SummerDue) { BeginFireSeason(); return CalendarStep.EnterFireSeason; }
            if (reportDone) { BeginNextFire(); return CalendarStep.NextFire; }
            return CalendarStep.None;
        }

        /// <summary>
        /// 겨울로. <b>MissionIndex를 안 올린다</b> — 그 번호가 곧 화재 규모이고
        /// (FireScaleAt · SimultaneousIgnitionsAt), 겨울에는 화재가 없다.
        /// 겨울을 지나며 번호가 오르면 다음 여름 첫 불이 공짜로 세진다.
        /// </summary>
        public void BeginOffSeason()
        {
            Season.Advance();
            Phase = MissionPhase.OffSeason;
            phaseClock = 0f;
            armed = false;
            Contained = false;
            ContainedGameMinutes = -1f;
            arrived = false;
            ArrivalGameMinutes = -1f;
        }

        /// <summary>겨울이 끝나 다음 해 여름으로. 그 여름의 첫 불이 다음 미션이다.</summary>
        public void BeginFireSeason()
        {
            // 한 해가 여기서 끝난다 — 장부는 <b>Advance 전에</b> 닫는다(뒤에 닫으면 연차가 N+1로 찍힌다).
            // 확정 못 한 정산이 남았으면 먼저 확정한다 — 그 판의 돈과 판 수가 이 해 장부에 들어가야 한다.
            // 보통 겨울 동안 그림자가 끝난다.
            ConfirmReadySettlements(wait: true);
            LastYearSummary = Ledger.Close(Season.Year, profile);
            Season.Advance();
            BeginNextFire();
        }

        /// <summary>결과 화면에서 다음 화재로 넘어간다. 여기서만 발화 허가가 난다.</summary>
        public void BeginNextFire()
        {
            MissionIndex++;
            armed = true;
            Phase = MissionPhase.Standby;
            phaseClock = 0f;
            Contained = false;
            ContainedGameMinutes = -1f;
            arrived = false;
            ArrivalGameMinutes = -1f;

            // 판마다 되돌린다. 안 되돌리면 첫 판 값이 계속 남아 「사람이 늘 빨랐다」로
            // 읽힌다. 대기 진입에서 되돌려야 대기 중 명령(음수)이 발화를 넘어 남는다.
            // 첫 판은 필드 초기값이 같은 뜻이다.
            AlertClickGameMinutes = -1f;
            FirstCommandGameMinutes = float.NaN;
        }

        /// <summary>
        /// 확정 대기열의 앞에서부터, 방치 그림자가 끝난 정산을 확정한다. <paramref name="wait"/>가 참이면 안 끝난 그림자를
        /// 기다린다(메인 스레드가 멈춘다 — 저장 · 종료 직전과 해 마감에서만 쓴다). 확정한 건수를 돌려준다.
        /// </summary>
        public int ConfirmReadySettlements(bool wait = false)
        {
            int confirmed = 0;
            while (pendingSettlements.Count > 0)
            {
                FireSettlement head = pendingSettlements[0];
                if (!head.Ready)
                {
                    if (!wait) break;
                    try { head.Shadow.Result(); }                   // 기다림은 Result가 ShadowWait로 잰다
                    catch (AggregateException) { /* Failed — Confirm이 판 제한으로 확정하고 오류를 남긴다 */ }
                }
                pendingSettlements.RemoveAt(0);
                Confirm(head);
                confirmed++;
            }
            return confirmed;
        }

        private void Confirm(FireSettlement settlement)
        {
            float limit = config.MissionLimitGameHours * 60f;
            float scale = limit;
            if (settlement.Shadow != null)
            {
                if (settlement.Shadow.Failed)
                    Debug.LogError($"[정산] 화재 {settlement.Number}의 방치 계산이 실패했다 — 자를 판 제한으로 쓴다.");
                else scale = settlement.Shadow.ScaleGameMinutes;
            }

            MissionScore score = MissionScore.Finish(settlement.Inputs, scale);
            settlement.Complete(score, scale);
            Score = score;
            // 그 사이 새 불이 붙었으면 그 불의 자(−1 · 발화 직후 값)를 덮지 않는다.
            if (settlement.IgnitionSerial == ignitionSerial) RevenueTimeScaleMinutes = scale;

            if (!ScoreReceipt.CheckIdentity(score, out string receiptError))
                Debug.LogError("[정산 항등식] " + receiptError);
            profile?.Earn(score.Total);
            Ledger.RecordFire(score);   // 판당 정확히 한 번 — 정산은 대기열에서 빠지며 한 번만 여기를 지난다
            settlement.LifetimePointsAfter = profile != null ? profile.LifetimePoints : 0f;

            Debug.Log($"[종료] {(settlement.Contained ? "진압 완료" : "통제 실패")} · {score.Total:N0}점 " +
                      // 점수에 쓰이는 소실은 반경 제한을 거친 Score.LostCells다.
                      // grid.LostCount(맵 전체)를 찍으면 감점과 안 맞아 보인다.
                      $"(통제율 {settlement.ContainmentFraction:P0} · 진화 {settlement.Inputs.SuppressedCells} · " +
                      $"잃은 땅 {score.LostCells:N0} · " +
                      $"감점 {score.LossPenalty:N0})" +
                      (settlement.WaitedForShadow ? $" · 화재 {settlement.Number} 확정(방치 계산 뒤)" : ""));
            SettlementConfirmed?.Invoke(settlement);
        }

        /// <summary>
        /// 확정 못 한 정산과 도는 그림자를 버린다(새 게임 · 불러오기 · 개발용 시작이 이 미션을 버릴 때). 그림자는 취소되어
        /// 캐시도 안 쓴다 — 버린 판의 값이 새 판에 섞이지 않는다. 포인트 · 장부에는 아무것도 안 들어간다.
        /// </summary>
        public void DiscardPendingSettlements()
        {
            foreach (FireSettlement pending in pendingSettlements)
            {
                pending.Shadow?.Cancel();
                pending.Discard();
            }
            pendingSettlements.Clear();
            revenueShadow?.Cancel();
        }
    }
    /// <summary>
    /// 한 판의 정산 — 정산 순간에 읽은 값과, 방치 그림자가 끝나 확정된 점수. 영수증이 이것을 들고 있다가
    /// <see cref="Confirmed"/>가 되면 확정값을 보인다. 저장하지 않는다(확정 전에는 저장을 미룬다).
    /// </summary>
    public sealed class FireSettlement
    {
        public int Number { get; }
        public ScoreInputs Inputs { get; }
        public NeglectShadow Shadow { get; }
        internal int IgnitionSerial { get; }
        public bool FromShadow { get; }
        public bool Contained { get; }
        public float ContainmentFraction { get; }
        public float ArrivalGameMinutes { get; }
        public string DifficultyBreakdown { get; }

        /// <summary>정산 순간에 그림자가 아직 돌고 있었나 — 확정이 늦게 온 판이다(계기 · 로그).</summary>
        public bool WaitedForShadow { get; }

        public bool Confirmed { get; private set; }
        public bool Discarded { get; private set; }

        /// <summary>확정된 점수. <see cref="Confirmed"/> 전에는 기본값이다 — 읽지 말 것.</summary>
        public MissionScore Score { get; private set; }
        public float RevenueTimeScaleMinutes { get; private set; } = -1f;

        /// <summary>이 판의 포인트가 들어간 직후의 누적 포인트.</summary>
        public float LifetimePointsAfter { get; internal set; }

        /// <summary>그림자가 끝났나(그림자가 없으면 늘 참). 끝났으면 확정할 수 있다.</summary>
        public bool Ready => Shadow == null || Shadow.IsDone;

        internal FireSettlement(int number, ScoreInputs inputs, NeglectShadow shadow, int ignitionSerial, bool fromShadow,
                                bool contained, float containmentFraction, float arrivalGameMinutes, string difficultyBreakdown)
        {
            Number = number;
            Inputs = inputs;
            Shadow = shadow;
            IgnitionSerial = ignitionSerial;
            FromShadow = fromShadow;
            Contained = contained;
            ContainmentFraction = containmentFraction;
            ArrivalGameMinutes = arrivalGameMinutes;
            DifficultyBreakdown = difficultyBreakdown;
            WaitedForShadow = shadow != null && !shadow.IsDone;
        }

        internal void Complete(MissionScore score, float scale)
        {
            Score = score;
            RevenueTimeScaleMinutes = scale;
            Confirmed = true;
            // 실시간은 여기서 읽지 않는다 — 벤치는 병렬 워커에서 정산하고 Unity 시간 API는 메인 스레드 전용이다.
            // 영수증이 확정을 처음 본 프레임의 시각을 스스로 적는다(IncidentReceipt.VisibleUntil).
        }

        internal void Discard() => Discarded = true;
    }
}
