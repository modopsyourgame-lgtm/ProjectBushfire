using Bushfire.Diagnostics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using System.Collections.Generic;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// <b>게임 실행에서</b> 시뮬과 렌더를 잇는 지점. 틱을 돌리고 마우스 입력을
    /// 셀 좌표로 바꾼다.
    ///
    /// <b>배치모드는 여기를 안 지난다.</b> 프로브가 <c>FireGridRenderer.Bind(grid,
    /// config)</c>를 직접 부르는 자리가 SimBench.cs에 12곳이고 TreeScatter도 따로
    /// <c>Bind</c>한다. 그래서 <b>이 클래스에만 있는 배선</b>(HUD · 입력 · 배속 ·
    /// 정산 유예 · [첫 명령] 계기)은 벤치로 검증되지 않는다.
    /// </summary>
    public partial class FireSimRunner : MonoBehaviour, ITreeBenchHost
    {
        [SerializeField] private SimConfig config;
        [SerializeField] private ShopCatalog shopCatalog;
        [SerializeField] private FireGridRenderer gridRenderer;
        [SerializeField] private Camera viewCamera;

        [Tooltip("한 프레임에 몰아서 처리할 확산 틱의 상한. 렉이 걸려도 여기서 끊는다.")]
        [SerializeField] private int maxTicksPerFrame = 8;

        [Header("카메라")]
        [Tooltip("켜면 시작할 때 격자 전체가 들어오도록 카메라를 다시 맞춘다. Game 뷰 비율이 바뀌어도 안전하다.")]
        [SerializeField] private bool fitCameraOnStart = true;

        [Tooltip("격자 바깥 여백 배율.")]
        [SerializeField] private float cameraMargin = 1.02f;

        [Header("디버그")]
        [Tooltip("시작할 때 Quad bounds와 카메라 시야 범위를 로그로 찍는다.")]
        [SerializeField] private bool logDiagnostics = true;

        [Header("측정")]
        [Tooltip("좌상단에 확산 통계를 표시한다.")]
        [SerializeField] private bool showStats = true;

        [Tooltip("마우스를 올린 셀의 정보를 커서 옆에 표시한다.")]
        [SerializeField] private bool showCellTooltip = true;

        [Tooltip("화선 둘레가 이 값 이하면 아직 직접공격으로 잡을 수 있다고 본다.\n" +
                 "손익분기: 소방차 대수 × 대당 진화속도 ÷ (셀당 전진 시간 분의 1).\n" +
                 "3대 기준 약 5~12셀이다. 실측 후 조정할 것.")]
        [SerializeField] private int containablePerimeterCells = 12;

        [Tooltip("발화 알림이 떠 있는 게임 시간(분).")]
        [SerializeField] private float ignitionAlertGameMinutes = 10f;

        [Tooltip("비화 알림이 화면에 떠 있는 시간(초).")]
        [SerializeField] private float spotFireAlertSeconds = 6f;

        [Tooltip("착화 후 이 게임 시간(분)마다 Console에 한 줄씩 기록한다.\n" +
                 "시뮬 초가 아니라 게임 분 기준이라, Fire Time Scale을 바꿔도 같은 시점을 잰다.")]
        [SerializeField] private float[] milestoneGameMinutes = { 30f, 60f, 120f };


        // 숫자키와 설정 화면의 배속 목록은 UserSettings 한 곳에서 정한다.
        private static readonly float[] timeScaleOptions = UserSettings.SpeedOptions;
        private const float WinterFastForward = 16f;

        [Header("배속")]
        [Tooltip("이 배속 이상에서 명령을 내리면 자동으로 1x로 떨어진다. 0이면 끔.")]
        [SerializeField] private float slowDownAboveScale = 4f;

        [Tooltip("같은 버튼을 이 시간(초) 안에 두 번 누르면 더블클릭으로 본다.")]
        [SerializeField] private float doubleClickSeconds = 0.35f;

        [Tooltip("클릭과 드래그를 가르는 화면 거리(픽셀).\n" +
                 "셀 단위로 재면 확대 상태에서 손을 조금만 떨어도 드래그로 잡힌다.")]
        [SerializeField] private float dragThresholdPixels = 8f;

        [Tooltip("유닛 클릭 선택 판정 반경(셀).")]
        [SerializeField] private float unitPickRadiusCells = 5f;

        [Header("방화선 판단 보조")]
        [Tooltip("예상 도달선을 몇 게임분 뒤로 그릴지. 0이면 끔.")]
        // 30분에서는 머리가 몇 셀밖에 못 나가 선이 불에 붙어 보였다.
        [SerializeField] private float predictedFrontGameMinutes = 60f;

        [Tooltip("예상 도달선이 실제와 얼마나 어긋나는지 Console에 찍는다.\n" +
                 "눈으로만 보면 그럴듯하지만 틀린 선을 걸러낼 수 없다.")]
        [SerializeField] private bool verifyPredictedFront = true;

        [Tooltip("작업 완료가 불 도달보다 이만큼(게임분) 빨라야 '여유'로 본다.")]
        [SerializeField] private float firebreakComfortableMarginGameMinutes = 15f;

        // 격자 · 프로필 · 미션 · 유닛은 <b>세션이 쥔다</b>(Game/GameSession.cs). 러너는 화면(렌더러 · 카메라 · UI)과 입력을
        // 맡고, 「틱 하나 + 달력 + 판 재구성」과 저장 · 불러오기는 세션이 한 곳에서 한다 — 프로브가 같은 코드를 지난다.
        // 아래 넷은 이름을 그대로 둔 읽기 창구라 이 파일의 나머지 코드는 안 바뀐다.
        private GameSession session;
        private SimConfig ownedStartupConfig;
        private FireGrid grid => session.Grid;
        private UnitManager unitManager { get => session.Units; set => session.Units = value; }
        private Mission mission => session.Mission;
        private PlayerProfile profile => session.Profile;
        private float accumulator;

        // 상점과 기지 관리가 같은 패널을 쓴다.
        private bool shopOpen;
        private bool stationManagementOpen;
        private bool activeShopWasPaused;
        private bool ManagingStations => shopOpen && stationManagementOpen;
        private bool ShopDuringFire => shopOpen && mission.Phase == MissionPhase.Active;
        private bool ContinuousIncidentPlay => gridRenderer != null && !performanceRunning && !measuring &&
            !grid.MeasurementMode && (selfTestMode == null || selfTestMode is "continuous-flow" or "field-hud" or "field-flow" or "air-bases" or
            "fire-transition" or "garage-storage" or "garage-live-shop" or "station-card-orders" or "wargame-camera" or "wargame-height" or "wargame-icons" or "wargame-survey" or "settle-freeze" or "winter-speed" or "winter-look" or "winter-guide" or "burn-tools" or "m3-shots" or "ui-shots" or "ui-layout" or "receipt-ui" or "station-acquisition" or "village-traffic" or "fire-transitions" or "village-traffic-identity" || IsCitySelfTest);
        private bool ShowsExistingStationSites => performanceLabel == null && UsesFieldHud &&
            (selfTestMode is null or "m3-shots" or "ui-shots" or "ui-layout" or "station-acquisition" || IsCitySelfTest);
        private bool ShopLocksTime => shopOpen && (ContinuousIncidentPlay || ShopDuringFire);
        private bool ShowsShopButtons => !performanceRunning && (ContinuousIncidentPlay || mission.Phase == MissionPhase.Active);
        private Vector2 stationManagementScroll;
        private int truckToReassign = -1;
        private int stationSelectedTruck = -1;
        private const float StationTruckPickPixels = 14f;
        private Vector2 reportScroll;
        private string shopMessage = "";
        private FireStation storedTruckListStation;
        private const float StoredTruckRowHeight = 26f;
        private const float StoredStationLabelWidth = 160f;

        /// <summary>조작키 안내를 펼칠지. 목록이 길어 화면을 넘기므로 기본은 접어 둔다.</summary>
        private bool showKeyHelp;

        // 나무 켜기/끄기의 프레임 비용을 재기 위한 표본. 토글할 때마다 직전 구간의
        // 평균을 찍고 창을 비운다 — 최대 확대에서 F를 두 번 누르면 양쪽 값이 다 나온다.
        private float frameSampleSeconds;
        private int frameSampleCount;

        // 나무 비용 자동 측정. 손으로 재다 세 번 연속 실패해서 만들었다.
        private readonly TreeBenchmark treeBenchmark = new();
        private Vector3 savedFocus;
        private float savedZoomCells, savedYaw;

        // 초점, 세로 셀 수, 방위각이 화면 자세를 결정한다.
        private Vector3 cameraFocus;
        private float zoomVisibleCells = 60f;
        private float cameraYaw;

        private Quaternion CameraHeading => Quaternion.Euler(0f, cameraYaw, 0f);
        private float CameraPitch => config.CameraTiltForVisibleCells(zoomVisibleCells);

        // 카메라가 따라가는 유닛. 헬기가 빨라 눈으로 쫓기가 벅차서 넣었다.
        // 화면을 직접 밀면 풀린다 — 줌은 풀지 않는다(따라가면서 당겨 보는 것은
        // 자연스러운 동작이고, 줌으로 풀리면 매번 다시 잡아야 한다).
        private Unit followTarget;

        /// <summary>왼쪽 패널 스크롤 위치. 항목이 늘어도 잘리지 않게 한다.</summary>
        private Vector2 hudScroll;

        /// <summary>
        /// 위쪽 통계 패널의 높이. 화면이 낮으면 절반까지만 쓴다 —
        /// 아래 패널이 이 값에 맞춰 내려오므로 둘이 겹치지 않는다.
        /// </summary>
        private static float StatsPanelHeight => Mathf.Min(400f, Screen.height * 0.5f);
        private Vector2 shopScroll;

        // 드래그 상태. 좌=선택, 우=명령 또는 패닝, 중=좌우 회전.
        private bool leftDragging, rightDragging, middleDragging;
        private bool leftDragAdditive;
        private float lastRotationX;
        private bool rightDragBuildsFirebreak;
        private bool rightDragSpraysAerial;
        private Vector2 leftDragStart, rightDragStart;
        private Vector2 leftDragScreenStart, rightDragScreenStart, lastPanScreen;

        // 마우스가 올라간 셀. OnGUI가 쓰므로 Update에서 갱신해 둔다.
        private Vector2Int hoveredCell;
        private bool hasHoveredCell;
        private Vector2 hoveredScreenPosition;

        // 이길 수 있는 싸움인지 판별하는 지표. 진화 속도가 착화 속도보다 느리면
        // 아무리 잘 조작해도 수학적으로 진다.
        private float rateSampleSimTime;
        private int rateSampleIgnitions, rateSampleSuppressed;
        private float ignitionsPerMinute, suppressionsPerMinute;

        /// <summary>
        /// 착화 후 경과한 게임 시간(분).
        /// 시뮬 1초가 실제 화재 Fire Time Scale 초에 해당하므로 그만큼 곱해 환산한다.
        /// </summary>
        private float GameMinutes => simTime * config.FireTimeScale / 60f;

        private string lastSpotFireMessage;
        private float lastSpotFireTime = -99f;

        // 살수 조준 모드. 물은 되돌릴 수 없는 자원이라 명시적으로 켜야만 나간다.
        private bool sprayAimMode;

        // 드래그 중인 방화선의 판단 정보. 없으면 드래그 중이 아니다.
        private FirebreakPlan? firebreakPlan;

        private int timeScaleIndex;
        private bool winterFastForwardSelected;
        private bool InWinter => session?.Mission.Phase == MissionPhase.OffSeason;
        private bool paused;
        private float lastRightClickTime = -99f;

        /// <summary>
        /// 정산 유예와 화재 도중 상점을 보는 동안에는 배속과 일시정지를 잠근다.
        ///
        /// 유예는 <b>시뮬 초</b>다. 재개한 정산은 선택한 배속과 관계없이 1배속으로
        /// 흐르며, 유예 45시뮬초 동안 달력은 18게임분 간다(Fire Time Scale 24 기준).
        /// </summary>
        private bool SpeedLocked => mission != null &&
            (ShopLocksTime || (!ContinuousIncidentPlay && mission.Phase == MissionPhase.Report));

        /// <summary>표시와 명령 자동 감속에 쓰는 상대 배속. 일시정지면 0.</summary>
        private float CurrentTimeScale
        {
            get
            {
                if (paused || timeScaleOptions == null || timeScaleOptions.Length == 0) return 0f;

                // 정산 이어하기의 초기 정지는 지킨다. 재개한 정산 유예만 1배로 흐른다.
                if (SpeedLocked) return 1f;
                if (winterFastForwardSelected && InWinter && !WinterFastForwardBlocked) return WinterFastForward;
                return timeScaleOptions[Mathf.Clamp(timeScaleIndex, 0, timeScaleOptions.Length - 1)];
            }
        }

        // 개발용 시작 설정 화면. 테스트용이다 — 항공기를 살 때까지 미션을 반복하지 않고
        // 소지금·시작 미션을 지정해 바로 그 상황부터 볼 수 있어야 한다.
        // (M1 이후: 타이틀에서는 숨긴다. Play 중 타이틀 상태에서 인스펙터의 「개발/테스트 시작 설정 열기」 메뉴로 연다.)
        [Header("시작 화면")]
        [Tooltip("켜면 Play 중 인스펙터의 「개발/테스트 시작 설정 열기」 메뉴에서 소지금·상점·시작 미션을 지정할 수 있다. " +
                 "플레이어용 타이틀에는 항상 숨긴다.")]
        [SerializeField] private bool showStartScreen = true;

        /// <summary>개발용 시작 설정 화면이 열려 있다(타이틀 위에 뜬다). 열려 있는 동안 시뮬은 얼어 있다.</summary>
        private bool startScreenOpen;
        private string startPointsText = "0";
        private string startMissionText = "1";
        private bool startShopOpen;
        private float startPointsGranted;

        // 발화 시드 칸. 비우면 무작위(Play마다 새 값), 숫자면 고정 — 그것이 재현 경로다.
        private string startSeedText = "";

        /// <summary>
        /// 이 Play의 <b>발화 시드</b> — Mission의 난수(자연 발화 셀 · 동시 발화 램프)만 정한다.
        /// 지도(FireGrid.Generate) · 나무 · 유닛 자리는 계속 <c>config.Seed</c>(애셋 12345)다.
        ///
        /// <b>왜 가르나(2026-09-21 · 웹 클로드 (A)).</b> 시드가 애셋 상수 하나라 매 Play의 발화 순서가
        /// 같았다 — 사람 5판 중 둘이 반응이 아니라 기억(발화 전 선배치)이었고, 플레이어에게도 매번 같은
        /// 불이 나오는 것은 게임이 아니다. 지도는 그대로 둔다(「같은 지도에서 배운다」 · 기획이 실제
        /// 깁스랜드 지형을 목표로 하므로 장기적으로 고정). 벤치는 <c>new Mission(config, seed)</c>에
        /// 시드를 직접 넘기므로 안 흔들린다. 재현하려면 [발화 시드] 로그의 값을 시작 화면 칸에 넣는다 —
        /// <c>Probe Human Seed</c>도 같은 값을 받는다(<c>SimBench.HumanIgnitionSeed</c>).
        /// </summary>
        public int IgnitionSeed => session.IgnitionSeed;

        /// <summary>Play마다 새 값. 시각 둘을 섞어 0이 아닌 양수로 — 같은 초에 두 번 눌러도 다르게.</summary>
        private static int NewRandomIgnitionSeed()
        {
            int seed = (int)(System.DateTime.Now.Ticks & 0x7FFFFFFF) ^ System.Environment.TickCount;
            seed &= 0x7FFFFFFF;
            return seed == 0 ? 1 : seed;
        }

        // 측정은 실시간이 아니라 시뮬 시간으로 잰다. 프레임이 밀려 틱을 버려도
        // 숫자가 흔들리지 않아야 확산 속도를 비교할 수 있다.
        private bool measuring;
        private float simTime;
        private int nextMilestone;

        private void Awake()
        {
            ResolveMissingReferences();

            if (config == null || gridRenderer == null)
            {
                Debug.LogError("[FireSimRunner] SimConfig 또는 GridRenderer를 끝내 찾지 못했다. " +
                               "Tools > ProjectBushfire > Setup Prototype Scene 을 다시 실행할 것.", this);
                enabled = false;
                return;
            }

            // 지금 실제로 적용되는 밸런스 값을 먼저 찍는다. 애셋에 직렬화된 필드는
            // 코드 기본값을 바꿔도 애셋이 이기는데, 이걸 네 번 놓쳐 매번 "고쳤는데
            // 안 먹는다"로 시간을 크게 썼다. 한 블록만 보면 바로 갈린다.
            Debug.Log(config.DescribeBalance(), config);

            // 자체 검사/저장 지도 복원이 프로젝트 원본 애셋을 바꾸지 않도록 런타임 사본을 사용한다.
            ownedStartupConfig = Instantiate(config);
            config = ownedStartupConfig;
            InitShellSettings();   // 설정 파일 → 저장 경로 · 볼륨 · 화면 모드 (세션보다 먼저 — 자체 검사가 경로를 바꾼다)

            // 발화 시드는 Play마다 새로. 지도 시드(config.Seed)와 다른 값이다 — IgnitionSeed 주석.
            // 격자 · 프로필 · 유닛 · 미션을 한 세션이 만든다(순서는 전과 같다).
            session = new GameSession(config, shopCatalog, NewRandomIgnitionSeed(), stationStorage: performanceLabel == null,
                airBases: performanceLabel == null && (selfTestMode is null or "air-bases" or "station-card-orders" or "wargame-camera" or "wargame-height" or "wargame-icons" or "wargame-survey" or "m3-shots" or "ui-shots" or "ui-layout" or "station-acquisition" or "village-traffic" || IsCitySelfTest),
                cityFires: CityFiresMode);
            // 게임은 정산이 방치 계산을 기다리지 않는다 — 「계산 중」으로 넘어가고 끝나면 확정한다(2026-12-10).
            session.DeferSettlements = true;
            session.FleetPlaced += OnFleetPlaced;
            session.WildfireStarted += OnWildfireStarted;
            session.BuildingIncidentStarted += OnBuildingIncidentStarted;
            session.BuildingIncidentFinished += OnBuildingIncidentFinished;
            if (shopCatalog != null) shopCatalog.WarnMissingItems();
            Debug.Log($"[발화 시드] {IgnitionSeed} (무작위 · 지도 시드 {config.Seed}) — 재현하려면 개발용 시작 설정 「발화 시드」 칸에 이 값을 넣는다");

            gridRenderer.ViewCamera = viewCamera;   // 나무를 보이는 범위만 그리려면 필요하다
            gridRenderer.Bind(grid, config);   // 텍스처 + 지형 메시 생성
            gridRenderer.BindUnits(unitManager);
            gridRenderer.Refresh();

            InitShell();   // 타이틀로 시작한다 — 세션 이벤트 구독 · 저장 확인

            if (fitCameraOnStart) FitCameraToGrid();

            // 시작 시점의 각도·시야각·담기는 범위를 대조할 수 있도록 기록한다.
            Debug.Log($"[시점] {DescribeView()} · {DescribeFraming()}");
            ApplyBackgroundColor();
            // 진단 로그는 에디터 · 개발 빌드에서만 — LogRenderPathDiagnostics가 렌더러마다 mesh.triangles를 통째로 복사해서
            // 릴리스 빌드의 시작이 그만큼 느려진다.
            if (logDiagnostics && DevToolsAvailable) { LogViewDiagnostics(); LogRenderPathDiagnostics(); }

            Debug.Log("[조작] 좌클릭: 유닛 선택 / 좌드래그: 박스 선택 / " +
                      "우클릭: 이동·살수·헬기 투하 / " +
                      "우드래그: 방화선(대원)·항공 살포 선(SEAT·대형 공중급수기·스쿠퍼) / " +
                      "Ctrl+Shift+좌클릭: 강제 착화 / F: 나무 켜기·끄기 / R: 리셋");
        }

        /// <summary>
        /// 비어 있는 참조를 씬·프로젝트에서 자동으로 찾아 붙인다.
        /// 여기 걸리면 씬 생성이 잘못된 것이므로 경고를 남긴다.
        /// </summary>
        private void ResolveMissingReferences()
        {
            if (gridRenderer == null)
            {
                gridRenderer = FindFirstObjectByType<FireGridRenderer>();
                if (gridRenderer != null)
                    Debug.LogWarning("[FireSimRunner] gridRenderer가 비어 있어 씬에서 찾아 붙였다.", this);
            }

            if (viewCamera == null) viewCamera = Camera.main;

            if (config == null)
            {
                config = AssetFallback.Find<SimConfig>();
                if (config != null)
                    Debug.LogWarning($"[FireSimRunner] config가 비어 있어 '{config.name}' 애셋을 찾아 붙였다. " +
                                     "인스펙터에 직접 연결할 것.", this);
            }

            if (shopCatalog == null)
            {
                shopCatalog = AssetFallback.Find<ShopCatalog>();

                // 애셋이 없으면 기본 목록을 메모리에 만들어 쓴다. 상점이 통째로 비면
                // 포인트를 쓸 데가 없어져 게임 루프가 끊긴다 — 가격 조정은 못 해도
                // 동작은 해야 한다. 씬을 다시 만들면 애셋이 생긴다.
                if (shopCatalog == null)
                {
                    shopCatalog = ScriptableObject.CreateInstance<ShopCatalog>();
                    Debug.LogWarning("[FireSimRunner] ShopCatalog 애셋을 찾지 못해 기본 목록으로 " +
                                     "대체했다. 가격을 조정하려면 " +
                                     "Tools > ProjectBushfire > Setup Prototype Scene 을 실행할 것.", this);
                }
            }
        }

        /// <summary>
        /// 격자 전체가 화면에 들어오도록 카메라를 맞춘다.
        /// 초점을 격자 한가운데에 두고 가장 축소한 상태로 시작한다.
        /// </summary>
        private void FitCameraToGrid()
        {
            if (viewCamera == null)
            {
                Debug.LogError("[FireSimRunner] 카메라가 없어 화면을 맞출 수 없다.", this);
                return;
            }

            float worldWidth = config.GridWidth * config.CellSizeMeters;
            float worldHeight = config.GridHeight * config.CellSizeMeters;

            cameraFocus = gridRenderer.transform.position +
                          new Vector3(worldWidth * 0.5f, 0f, worldHeight * 0.5f);
            zoomVisibleCells = config.ZoomMaxCellsVisible * cameraMargin;
            cameraYaw = 0f;

            ApplyCamera();
        }

        // 초점과 카메라 발밑 양쪽의 표시 지형을 읽는다. 산이 더 높으면 그 자리에서
        // 안전선만큼 올린다. 그림과 클릭은 같은 높이 함수를 쓴다.
        private float DisplayGroundY(Vector3 world, bool focusDatum = false)
        {
            Vector3 local = gridRenderer.transform.InverseTransformPoint(world);
            float x = local.x / config.CellSizeMeters, y = local.z / config.CellSizeMeters;
            local.y = focusDatum ? gridRenderer.CameraFocusDatum(x, y) : gridRenderer.SurfaceHeightAtGrid(x, y);
            return gridRenderer.transform.TransformPoint(local).y;
        }

        private Vector3 CameraPositionFor(Vector3 focus, float height, Vector3 setback)
        {
            Vector3 camera = focus + setback;
            camera.y = Mathf.Max(DisplayGroundY(focus, focusDatum: true) + height,
                                 DisplayGroundY(camera) + config.CameraMinHeightMeters);
            return camera;
        }

        private float FramingHeight(float pitch) => Mathf.Max(config.CameraMinHeightMeters,
            config.CameraHeightForVisibleCells(zoomVisibleCells, pitch));

        private Vector3 HorizontalSetback(float height, float pitch) =>
            CameraHeading * Vector3.back * (height / Mathf.Tan(pitch * Mathf.Deg2Rad));

        /// <summary>셀 수와 방위각에서 카메라 자세를 만든다. 방위각 0은 지도 북쪽이 위다.</summary>
        private void ApplyCamera()
        {
            if (viewCamera == null || config == null || gridRenderer == null) return;

            float pitch = CameraPitch;
            float height = FramingHeight(pitch);
            Vector3 position = CameraPositionFor(cameraFocus, height, HorizontalSetback(height, pitch));
            gridRenderer.ViewZoomCells = zoomVisibleCells;
            gridRenderer.Quality = Bushfire.Game.UserSettings.Current.graphicsQuality;
            UpdateUnitIconVisibility(zoomVisibleCells);
            viewCamera.orthographic = false;
            viewCamera.fieldOfView = config.CameraFieldOfView;
            viewCamera.transform.SetPositionAndRotation(position, Quaternion.Euler(pitch, cameraYaw, 0f));
            float worldSpan = Mathf.Max(config.GridWidth, config.GridHeight) * config.CellSizeMeters;
            viewCamera.nearClipPlane = Mathf.Max(0.3f, height * 0.02f);
            viewCamera.farClipPlane = height * 60f + worldSpan * 2f;
        }

        /// <summary>
        /// 화면이 평면으로 보일 때 원인을 좁히는 덤프.
        /// 씬에 실제로 뭐가 그려지고 있는지, 셰이더가 조명을 받는 종류인지,
        /// 메시 정점이 정말 고도를 갖는지를 런타임 값으로 확인한다.
        /// </summary>
        private void LogRenderPathDiagnostics()
        {
            // 한 번의 Debug.Log로 묶으면 Console 목록이 앞 두 줄만 보여줘서 나머지가 가려진다.
            // 한 항목당 한 줄씩 따로 찍는다.
            try
            {
                // 1. 씬의 모든 Renderer — 예전 Quad가 남아 가리고 있는지 포함
                var renderers = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
                Debug.Log($"[렌더진단] 씬의 Renderer {renderers.Length}개");

                foreach (Renderer renderer in renderers)
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    Mesh mesh = filter != null ? filter.sharedMesh : null;
                    Material material = renderer.sharedMaterial;
                    string shaderName = material != null && material.shader != null
                        ? material.shader.name : "머티리얼 없음";

                    Debug.Log($"[렌더진단] '{renderer.name}' enabled={renderer.enabled} " +
                              $"active={renderer.gameObject.activeInHierarchy} 셰이더='{shaderName}'");
                    Debug.Log($"[렌더진단] '{renderer.name}' MeshFilter.sharedMesh=" +
                              (mesh != null
                                  ? $"{mesh.name} 정점 {mesh.vertexCount} 삼각형 {mesh.triangles.Length / 3} " +
                                    $"서브메시 {mesh.subMeshCount} 포맷 {mesh.indexFormat}"
                                  : "null ← 메시가 안 붙었다"));
                }

                // 2. 조명
                var lights = FindObjectsByType<Light>(FindObjectsSortMode.None);
                Debug.Log($"[렌더진단] 씬의 Light {lights.Length}개");
                foreach (Light light in lights)
                    Debug.Log($"[렌더진단] '{light.name}' type={light.type} enabled={light.enabled} " +
                              $"active={light.gameObject.activeInHierarchy} 강도={light.intensity} " +
                              $"그림자={light.shadows} 회전={light.transform.eulerAngles}");

                // 3. 런타임 머티리얼 인스턴스의 셰이더 — 애셋이 아니라 실제로 그리는 것
                var meshRenderer = gridRenderer.GetComponent<MeshRenderer>();
                Material runtime = meshRenderer != null ? meshRenderer.material : null;
                if (runtime == null || runtime.shader == null)
                {
                    Debug.LogError("[렌더진단] 런타임 머티리얼이 null이다 ← 아무것도 안 그려지는 원인");
                }
                else
                {
                    bool lit = runtime.shader.name.Contains("Lit") && !runtime.shader.name.Contains("Unlit");
                    Debug.Log($"[렌더진단] 런타임 셰이더='{runtime.shader.name}' → 조명 받음: {lit}");
                }

                // 4. 메시 정점이 실제로 고도를 갖는지 + 삼각형이 실제로 있는지
                LogTerrainMeshDetail();

                // 5. 환경광이 너무 세면 방향성 명암이 묻힌다
                Debug.Log($"[렌더진단] 환경광 mode={RenderSettings.ambientMode} " +
                          $"intensity={RenderSettings.ambientIntensity} " +
                          $"color={RenderSettings.ambientLight}");
            }
            catch (System.Exception exception)
            {
                Debug.LogError($"[렌더진단] 진단 도중 예외: {exception}");
            }
        }

        private void LogTerrainMeshDetail()
        {
            Mesh terrain = gridRenderer.TerrainMeshInstance;
            if (terrain == null)
            {
                Debug.LogError("[렌더진단] 지형 메시가 null이다 — RebuildTerrain이 실행되지 않았다.");
                return;
            }

            Vector3[] vertices = terrain.vertices;
            int[] triangles = terrain.triangles;
            Vector3[] normals = terrain.normals;

            Debug.Log($"[렌더진단] 지형 메시 정점 {vertices.Length} 삼각형 {triangles.Length / 3} " +
                      $"노멀 {normals.Length} 포맷 {terrain.indexFormat} bounds={terrain.bounds}");

            if (triangles.Length == 0)
                Debug.LogError("[렌더진단] 삼각형이 0개다 ← 이것이 안 보이는 직접 원인. " +
                               "bounds는 정점만으로 계산되므로 정상으로 보인다.");

            // 맵 전역에서 고루 뽑아야 의미가 있다. 앞쪽 5개는 전부 가장자리라 쓸모없다.
            int[] samples =
            {
                vertices.Length / 7, vertices.Length / 3, vertices.Length / 2,
                vertices.Length * 2 / 3, vertices.Length * 6 / 7,
            };

            foreach (int index in samples)
            {
                if (index < 0 || index >= vertices.Length) continue;
                Vector3 normal = index < normals.Length ? normals[index] : Vector3.zero;
                Debug.Log($"[렌더진단] v[{index}] pos={vertices[index]} 노멀={normal}");
            }

            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (Vector3 vertex in vertices)
            {
                if (vertex.y < minY) minY = vertex.y;
                if (vertex.y > maxY) maxY = vertex.y;
            }

            Debug.Log($"[렌더진단] 정점 Y 범위 {minY:F1}~{maxY:F1}m" +
                      (maxY - minY < 1f ? "  ← 고도가 메시에 안 들어갔다!" : ""));
        }

        /// <summary>지형이 실제로 카메라 시야 안에 있는지, 파이프라인 설정까지 숫자로 찍는다.</summary>
        private void LogViewDiagnostics()
        {
            var meshRenderer = gridRenderer.GetComponent<MeshRenderer>();
            Bounds bounds = meshRenderer.bounds;

            Vector3 camPos = viewCamera.transform.position;
            bool covered = true;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 world = new((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                                    (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                                    (corner & 4) == 0 ? bounds.min.z : bounds.max.z);
                Vector3 screen = viewCamera.WorldToViewportPoint(world);
                covered &= screen.x >= 0f && screen.x <= 1f && screen.y >= 0f && screen.y <= 1f &&
                           screen.z >= viewCamera.nearClipPlane && screen.z <= viewCamera.farClipPlane;
            }

            float depth = Vector3.Dot(bounds.center - camPos, viewCamera.transform.forward);
            bool depthOk = depth > viewCamera.nearClipPlane && depth < viewCamera.farClipPlane;

            // 1. cullingMask ∋ 지형 layer
            int quadLayer = gridRenderer.gameObject.layer;
            bool inCullingMask = (viewCamera.cullingMask & (1 << quadLayer)) != 0;

            // 4. URP 카메라 데이터 유무와 렌더 타입 (Overlay면 단독으로 안 나온다)
            var urpCamData = viewCamera.GetComponent<UniversalAdditionalCameraData>();
            string urpCamInfo = urpCamData != null
                ? $"있음 renderType={urpCamData.renderType} postProcessing={urpCamData.renderPostProcessing}"
                : "없음!! ← URP에서 렌더링되지 않는 원인";

            // 3·5. 활성 파이프라인과 씬의 Volume 개수
            var pipeline = GraphicsSettings.currentRenderPipeline;
            int volumeCount = FindObjectsByType<Volume>(FindObjectsSortMode.None).Length;

            // 7. 스케일에 0·음수 성분이 있으면 뒤집히거나 사라진다
            Vector3 scale = gridRenderer.transform.localScale;
            bool scaleOk = scale.x > 0f && scale.y > 0f && scale.z > 0f;

            Debug.Log(
                $"[진단] 지형 bounds  center={bounds.center} size={bounds.size}\n" +
                $"[진단]              X[{bounds.min.x:F0}~{bounds.max.x:F0}] Z[{bounds.min.z:F0}~{bounds.max.z:F0}]\n" +
                $"[진단] Camera       pos={camPos} ortho={viewCamera.orthographic} " +
                $"FOV={viewCamera.fieldOfView:F0} aspect={viewCamera.aspect:F3} near={viewCamera.nearClipPlane} far={viewCamera.farClipPlane}\n" +
                $"[진단] 카메라 시야가 지형 bounds 전체 포함: {covered}\n" +
                $"[진단] 카메라→격자 거리={depth:F0} (near~far 안: {depthOk})\n" +
                $"[진단] cullingMask에 지형 layer({quadLayer}) 포함: {inCullingMask}\n" +
                $"[진단] clearFlags={viewCamera.clearFlags} bg={viewCamera.backgroundColor}\n" +
                $"[진단] URP 카메라 데이터: {urpCamInfo}\n" +
                $"[진단] 활성 파이프라인={(pipeline != null ? pipeline.name : "없음(빌트인)")} 씬 Volume 개수={volumeCount}\n" +
                $"[진단] 지형 scale={scale} (전 성분 양수: {scaleOk})\n" +
                gridRenderer.DescribeRenderState(), this);
        }

        private void Update()
        {
            autoSaver?.Pump();   // 끝난 백그라운드 자동 저장의 알림(「자동 저장됨」 · 실패)을 메인 스레드에서
            if (gridRenderer != null && gridRenderer.TerrainRebuildPending)
            {
                // 정산 직후 다음 불을 세우며 미룬 지형 재구성 — 틱보다 먼저, 한 프레임에 한 단계(SyncRenderAfterRebuild 참고)
                using var terrainTiming = LongFrameRecorder.Measure(LongFrameSection.GridRender);
                gridRenderer.StepDeferredTerrainRebuild();
            }
            if (session != null && UsesFieldHud)
            {
                using var sample = Diagnostics.FrameProfile.EquipmentThumbnails.Auto();
                gridRenderer.UnitModels.RenderPendingEquipmentThumbnails(viewCamera);
            }
            // 배속·일시정지와 무관한 실제 프레임 시간을 모은다.
            frameSampleSeconds += Time.unscaledDeltaTime;
            frameSampleCount++;

            if (treeBenchmark.Running)
            {
                treeBenchmark.Tick(Time.unscaledDeltaTime * 1000f);

                // 측정 중에는 조작을 막는다. 손이 닿으면 그 프레임이 오염된다.
                if (treeBenchmark.Running) return;

                Debug.Log(treeBenchmark.Report);
                return;
            }

            if (!performanceRunning)
            {
                HandleKeys();
                HandleMouse();
                UpdateFollow();
            }

            AdvanceSimulation(Time.unscaledDeltaTime);
            if (!ShellBlocksGame && !performanceRunning) ObserveTutorialFire();
            ObserveWinterTutorial();

            using (LongFrameRecorder.Measure(LongFrameSection.Notifications)) DrainSpotFireAlerts();
            using (LongFrameRecorder.Measure(LongFrameSection.FrontPrediction)) DrainFrontPredictions();
            UpdateRates();

            // 유닛이 매 프레임 움직이므로 격자가 그대로여도 다시 그려야 한다.
            grid.ConsumeDirty();
            gridRenderer.ForceDangerZone = sprayAimMode;   // "여기까지 가면 죽는다"를 미리 보여준다
            using (LongFrameRecorder.Measure(LongFrameSection.FrontPrediction))
                gridRenderer.PredictedFrontCells = BuildPredictedFront();
            RefreshStationSites();
            gridRenderer.VillageFacilities = session.VillageFacilities;
            gridRenderer.ShowOverviewUnitIcons = UnitIconsVisible;
            // 고층 가림 반투명 — 커서 근처(2026-12-14).
            gridRenderer.CursorPixel = Mouse.current != null && !ShellBlocksGame && !ignoreCursorOcclusion ? Mouse.current.position.ReadValue() : null;
            DriveAnimationClock();
            FeedLowWaterTrucks();
            RefreshHoseMode();
            RefreshCrew();
            UpdateWinterAppearance();
            gridRenderer.Refresh();
        }

        private void RefreshStationSites()
        {
            bool showExisting = ShowsExistingStationSites;
            gridRenderer.SetGaragePreviews(!showExisting && shopOpen &&
                (UsesFieldHud ? equipmentTab == EquipmentTab.Stations : stationManagementOpen)
                ? UsesFieldHud ? session.StationSites : session.GarageSites : null);
            gridRenderer.SetStationSites(showExisting ? session.GarageSites : null,
                (showExisting && session.UsesAirBases) || profile.HasAirStations ? session.AirSites : null, profile);
            bool showTraffic = performanceLabel == null && UsesFieldHud && !ShellBlocksGame &&
                !villageTrafficProbeOff && (selfTestMode is null or "village-traffic" or "village-traffic-identity" || IsCitySelfTest);
            gridRenderer.SetVillageTraffic(showTraffic ? unitManager.Station : null,
                showTraffic ? session.StationSites : null);
        }

        private void AdvanceSimulation(float realSeconds)
        {
            // 타이틀 · 일시정지 메뉴 · 한 해 결과 · 개발용 시작 화면이 떠 있는 동안은 시뮬을 돌리지 않는다.
            // Mission은 armed 상태로 시작하므로, 안 막으면 "게임 시작"을 누르기 전에
            // 화면 뒤에서 이미 불이 붙어 판이 진행된다.
            //
            // 이 함수에서만 멈추므로 Update의 그리기는 계속된다.
            //
            // 방치 계산이 끝난 정산의 확정은 멈춰 있어도 한다 — 계산이 끝나는 순간 영수증 · 포인트가 확정값으로 바뀌어야 한다.
            // 기다리지 않는다(끝난 것만 확정). 정산이 방치 계산을 기다리던 멈춤을 없앤 자리다(2026-12-10).
            session?.PollSettlements();
            if (ShellBlocksGame || paused) return;

            // 프레임의 실시간만 시뮬 시간으로 환산한다. 모든 틱의 스텝 크기는 같다.
            float scale = config.PlaybackRate * CurrentTimeScale;
            float step = config.TickInterval;
            accumulator += realSeconds * scale;

            int tickCap = maxTicksPerFrame * Mathf.Max(1, Mathf.CeilToInt(scale));
            int ticks = 0;
            while (accumulator >= step && ticks < tickCap)
            {
                accumulator -= step;

                // 격자 → 유닛(같은 스텝으로 돌려야 재현된다) → 미션 → 달력. 달력이 넘어가면 세션이 판을 새로 세운다 —
                // Mission이 스스로 안 넘어가는 이유는 그쪽 주석에 있다(격자 초기화·유닛 재배치와 한 몸이다).
                // 다음 화재·겨울 진입·여름 복귀 셋이 같은 관문을 지나고, 판단은 TryAdvanceCalendar 하나에 있다.
                ticks++;
                if (TickOnce(step) != CalendarStep.None)
                    break;   // 이번 프레임의 남은 스텝은 새 판에 쓰지 않는다

                if (measuring)
                {
                    simTime += step;
                    ReportMilestones();
                }
            }
            if (ticks >= tickCap) accumulator = 0f;   // 밀린 시간은 버린다
        }

        /// <summary>
        /// 시뮬 한 틱 — <c>Update</c>의 틱 본문이다. 격자 → 유닛(같은 스텝으로 돌려야 재현된다) → 미션 → 달력은 세션이 하고,
        /// 달력이 넘어갔으면(다음 화재 · 겨울 진입 · 여름 복귀) 세션이 이미 판을 세웠으므로 여기서 렌더러를 새 유닛에 다시 묶고
        /// 새 해로 넘어갔으면 한 해 결과 화면을 연다. 플레이어 자체 검사(<c>-m1selftest</c>)도 이 함수를 불러 같은 경로를 지난다.
        /// </summary>
        private CalendarStep TickOnce(float step)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Simulation);
            bool continuous = ContinuousIncidentPlay;
            LongFrameRecorder.NoteTick();
            UnitManager unitsBefore = unitManager;
            CalendarStep calendarStep = session.Advance(step, UnitPoseRetention,
                continuous ? (publishReceipt ??= PublishIncidentReceipt) : null);
            if (calendarStep == CalendarStep.None)
            {
                // 달력은 안 넘어갔는데 유닛이 새로 세워졌다 = 발화 대기 중에 한 구매 · 재배정을 발화 순간에 편성에 넣었다.
                if (!ReferenceEquals(unitsBefore, unitManager)) SyncRenderAfterUnitRebuild();
                return calendarStep;
            }

            SyncRenderAfterRebuild(keepShop: continuous && shopOpen && calendarStep != CalendarStep.EnterFireSeason,
                spreadTerrain: continuous && calendarStep == CalendarStep.NextFire);
            OnCalendarStep(calendarStep);
            return calendarStep;
        }

        /// <summary>
        /// 발화 순간에 편성만 다시 세운 뒤 렌더러 · UI를 새 유닛에 맞춘다. 판을 새로 세우는 <see cref="SyncRenderAfterRebuild"/>와 달리
        /// 영수증 · 측정 상태 · 열린 패널을 건드리지 않는다 — 이미 시작한 불 위에서 하는 일이라서다.
        /// </summary>
        private void SyncRenderAfterUnitRebuild()
        {
            ClearStationCardOrders();
            gridRenderer.BindUnits(unitManager);
            RefreshStationSites();
            followTarget = null;
            storedTruckListStation = null;
            if (stationSelectedTruck >= 0 || truckToReassign >= 0) CancelStationSelection();
            ResetMapPointer();
            gridRenderer.Refresh();
        }

        private System.Action<Unit, Unit> retainHeading;
        private System.Action publishReceipt;
        private System.Action<Unit, Unit> UnitPoseRetention =>
            measuring || performanceRunning || grid.MeasurementMode || gridRenderer == null
                ? null : (retainHeading ??= gridRenderer.UnitModels.RetainHeading);

        /// <summary>
        /// 분당 착화 셀 수와 진화 셀 수를 잰다. 두 값의 비가 이 판의 승산이다.
        /// 진화가 착화보다 느리면 조작을 아무리 잘해도 이길 수 없다.
        /// </summary>
        private void UpdateRates()
        {
            const float window = 10f;   // 시뮬 10초마다 갱신
            float elapsed = grid.SimClock - rateSampleSimTime;
            if (elapsed < window) return;

            ignitionsPerMinute = (grid.TotalIgnitions - rateSampleIgnitions) / elapsed * 60f;
            suppressionsPerMinute = (grid.SuppressedCount - rateSampleSuppressed) / elapsed * 60f;

            rateSampleSimTime = grid.SimClock;
            rateSampleIgnitions = grid.TotalIgnitions;
            rateSampleSuppressed = grid.SuppressedCount;
        }

        /// <summary>
        /// 비화 알림. 방화선 너머로 불이 건너뛰는 순간이라 놓치면 판이 뒤집힌다.
        /// 화면에도 잠시 띄우고 Console에도 남긴다.
        /// </summary>
        private void DrainSpotFireAlerts()
        {
            while (grid.TryDequeueSpotFire(out FireGrid.SpotFireEvent spotFire))
            {
                float meters = spotFire.distanceCells * config.CellSizeMeters;
                lastSpotFireMessage = $"비화 발생 — ({spotFire.cell.x},{spotFire.cell.y}) " +
                                      $"{meters:F0}m 앞";
                lastSpotFireTime = Time.unscaledTime;
                lastSpotFireCell = spotFire.cell;
                Debug.LogWarning($"[비화] {lastSpotFireMessage}");
            }
        }

        /// <summary>지정 시점을 지날 때마다 Console에 한 줄 기록한다.</summary>
        private void ReportMilestones()
        {
            while (nextMilestone < milestoneGameMinutes.Length &&
                   GameMinutes >= milestoneGameMinutes[nextMilestone])
            {
                // 모양은 LBR로 본다. 풍하/풍상 비가 커도 옆구리가 퍼지면 원에 가깝다.
                Debug.Log($"[측정] 게임 {milestoneGameMinutes[nextMilestone]:F0}분 " +
                          $"({WindConvention.DescribeShort(config.WindDirectionDegrees, config.WindSpeed)}) - " +
                          $"LBR {grid.LengthToBreadthRatio:F2}:1 " +
                          $"(장축 {grid.LengthCells:F1} / 단축 {grid.BreadthCells:F1}), " +
                          $"풍하 {grid.MaxDownwindCells:F1} / 풍상 {grid.MaxUpwindCells:F1} / " +
                          $"측면 좌 {grid.LateralLeftCells:F1} 우 {grid.LateralRightCells:F1}셀, " +
                          $"경사비 {grid.SlopeSpreadRatio:F2}:1 " +
                          $"(오르막 {grid.MaxUphillCells:F1} / 내리막 {grid.MaxDownhillCells:F1}), " +
                          SlopeElevationReport() + ", " +
                          $"거시확산 {grid.MacroSpreadSimPerSecond:F2} m/시뮬초 " +
                          $"(평활 {grid.SmoothedSimSpreadRate:F2}), " +
                          $"반경 {grid.MaxRadiusCells:F1}셀, " +
                          $"연소중 {grid.BurningCount}, 진화 {grid.SuppressedCount}, " +
                          $"소진 {grid.BurntCount}, " +
                          $"영향 총계 {grid.AffectedCount}, " +
                          $"강도 낮음 {grid.GradeCount(FireIntensityGrade.Low)} / " +
                          $"중간 {grid.GradeCount(FireIntensityGrade.Moderate)} / " +
                          $"높음 {grid.GradeCount(FireIntensityGrade.High)} / " +
                          $"극한 {grid.GradeCount(FireIntensityGrade.Extreme)}, " +
                          $"비화 {grid.SpotFireCount}회 최대 " +
                          $"{grid.MaxSpotDistanceCells * config.CellSizeMeters:F0}m");
                nextMilestone++;
            }
        }

        /// <summary>
        /// 경사 부호 검증용. 오르막 선단이 착화점보다 높고 내리막 선단이 낮으면 정상이다.
        /// 반대로 나오면 고도 부호나 좌표계가 뒤집힌 것이다.
        /// </summary>
        private string SlopeElevationReport()
        {
            float cellSize = config.CellSizeMeters;

            // 비율은 모양 지표다. 내리막이 0이면 오르막 거리가 그대로 비율이 되어
            // 실제로는 작은 불인데 숫자만 커진다. 절대 거리를 함께 봐야 한다.
            string ratioNote = grid.MaxDownhillCells < 1f
                ? " ← 내리막 0이라 비율이 부풀려짐"
                : "";

            return $"오르막 {grid.MaxUphillCells * cellSize:F0}m / " +
                   $"내리막 {grid.MaxDownhillCells * cellSize:F0}m{ratioNote}, " +
                   $"고도 착화 {grid.OriginElevation:F0}m → 최고 {grid.MaxElevationReached:F0}m " +
                   $"(상승 {grid.ElevationGain:F0}m) / 최저 {grid.MinElevationReached:F0}m, " +
                   $"능선넘어 하강 {grid.DescentBeyondPeak:F0}m";
        }

        private void StartMeasuring()
        {
            measuring = true;
            simTime = 0f;
            nextMilestone = 0;
            Debug.Log("[측정] 타이머 시작. 바람 " +
                      WindConvention.Describe(config.WindDirectionDegrees, config.WindSpeed) +
                      $" / 착화점 고도 {grid.OriginElevation:F0}m");
        }

        private void ResetMap()
        {
            grid.Reset();

            // 유닛도 새로 배치한다. 물 잔량·명령이 남아 있으면 측정이 오염된다.
            unitManager = new UnitManager(grid, config, profile);
            gridRenderer.BindUnits(unitManager);
            gridRenderer.RebuildTerrain();   // 지형이 새로 생겼으므로 메시와 등고선을 다시 만든다
            gridRenderer.Refresh();

            measuring = false;
            simTime = 0f;
            nextMilestone = 0;
            accumulator = 0f;
            Debug.Log("[측정] 리셋 — 지형은 같은 시드로 재생성, 타이머 0.");
        }

        private bool testBadgeAllowed;

        private void OnGUI()
        {
            testBadgeAllowed = false;
            DrawHud();
            if (testBadgeAllowed) DrawTestModeBadge();   // 아래 장비 패널에 덮이지 않게 맨 나중에
        }

        private void DrawHud()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Hud);
            using var frameSample = Bushfire.Diagnostics.FrameProfile.UI.Auto();
            if (session == null) return;
            if (!ignitionTextPrepared)
            {
                // Prepare the actual skin's banner text on load, before the first fire is visible.
                var sample = IgnitionLabel(new Vector2Int(123, 456), 789f, 1.23f, 4.50f);
                GUI.skin.button.CalcSize(new GUIContent(sample));
                ignitionTextPrepared = true;
            }
            WarmHudGlyphsStep();   // 타이틀 등에서 프레임마다 조금씩 — 글자를 처음 재는 멈춤을 HUD 첫 프레임에서 덜어 낸다

            // 타이틀 · 일시정지 메뉴 · 한 해 결과 · 개발용 시작 화면은 나머지를 전부 덮는다. 뒤에 패널이 보이면 뭘 눌러야
            // 하는지 헷갈리고, IMGUI는 먼저 그려진 컨트롤이 클릭을 먼저 받아 메뉴 뒤 버튼이 눌린다.
            if (DrawShell()) return;

            testBadgeAllowed = true;
            FilterGuidanceInput(Event.current);
            using (LongFrameRecorder.Measure(LongFrameSection.HudIcons))
                DrawUnitIcons();
            if (selectionScreenBox.HasValue)
            {
                Rect box = selectionScreenBox.Value;
                DrawFrame(new Rect(box.x, Screen.height - box.yMax, box.width, box.height),
                          gridRenderer.Palette.SelectionColor, 2f);
            }
            if (UsesFieldHud) { DrawFieldHud(); return; }
            if (ShowsShopButtons && DrawActiveShopButtons()) return;
            if (ContinuousIncidentPlay && DrawIncidentMessages()) return;

            if (shopOpen)
            {
                DrawShop();
                return;
            }

            // 저장 · 불러오기 알림은 HUD 위에 잠깐 뜬다. 아래 분기들이 일찍 return하므로 그 앞에서 그린다.
            DrawShellToast();

            // 툴팁은 통계 패널과 독립이다. 분석 모드에서도 그대로 뜬다.
            DrawCellTooltip();
            if (!performanceRunning && mission.Phase != MissionPhase.Report) DrawStoredStations();

            if (!showStats) return;

            GUILayout.BeginArea(new Rect(10f, 10f, 280f, StatsPanelHeight), GUI.skin.box);
            GUILayout.Label(SpeedLocked
                ? paused ? "배속   ▮▮ 일시정지 — Space 또는 메뉴의 계속으로 재개" :
                    ShopLocksTime ? "배속   1x 고정 — 상점 열림" : "배속   1x 고정 — 정산 유예 중"
                : paused
                    ? "배속   ▮▮ 일시정지 — 명령 가능"
                    : $"배속   {CurrentTimeScale:F0}x");
            // 계절 줄. 연차와 남은 게임분을 같이 준다 — "언제 끝나나"를
            // 알 수 없으면 겨울에 무엇을 얼마나 할지 정할 수가 없다.
            //
            // 여름 창이 닫힌 뒤에는 남은 분이 0이므로 그 상태를 따로 말해 준다.
            // 그때는 판이 끝나기를 기다리는 중이고, 새 불은 안 붙는다.
            Game.SeasonClock season = mission.Season;
            GUILayout.Label(season.IsFireSeason && season.Expired
                ? $"계절   여름 {season.Year}년차 — 발화 창 닫힘 · 이 판이 끝나면 겨울"
                : $"계절   {season.Name} {season.Year}년차 — " +
                  $"남은 {season.RemainingGameMinutes:F0}분");

            // 겨울에는 화재 줄을 감춘다. 0인 채로 두면 "지금 불이 없다"가
            // "계기가 고장났다"와 구별이 안 된다.
            if (!season.IsFireSeason)
            {
                GUILayout.Label($"포인트 보유 {profile.Points:N0}  " +
                                $"(누적 {profile.LifetimePoints:N0})");
                GUILayout.Label($"방화선 {grid.FirebreakCount}셀  — 계절을 넘어 남는다");
                GUILayout.EndArea();

                DrawUnitPanel();
                DrawOffSeasonPanel();
                DrawFirebreakPlan();
                return;
            }

            GUILayout.Label(mission.Phase switch
            {
                MissionPhase.Standby when mission.IsArmed =>
                    $"상태   대기 — {mission.MinutesUntilIgnition:F0}분 후 발화",
                MissionPhase.Standby => "상태   대기 — 다음 화재를 시작하기 전",
                MissionPhase.Active => $"상태   출동 · 화재 경과 {mission.ElapsedGameMinutes:F0}분",
                _ => "상태   정산 — 결과 화면에서 상점 이용 가능",
            });
            GUILayout.Label($"포인트 보유 {profile.Points:N0}  (누적 {profile.LifetimePoints:N0})");
            GUILayout.Label(measuring
                ? $"경과   게임 {GameMinutes:F0}분  (시뮬 {simTime:F0}초)"
                : DevToolsAvailable ? "경과   —  (Ctrl+Shift+좌클릭 착화)" : "경과   —");
            GUILayout.Label($"연소중 {grid.BurningCount}  " +
                            $"({grid.GradeCount(FireIntensityGrade.Low)}/" +
                            $"{grid.GradeCount(FireIntensityGrade.Moderate)}/" +
                            $"{grid.GradeCount(FireIntensityGrade.High)}/" +
                            $"{grid.GradeCount(FireIntensityGrade.Extreme)})");
            GUILayout.Label($"비화   {grid.SpotFireCount}회 / 최대 " +
                            $"{grid.MaxSpotDistanceCells * config.CellSizeMeters:F0}m");
            GUILayout.Label($"진화   {grid.SuppressedCount}   (물로 등급을 내린 횟수 {grid.GradeStepDownsTotal})");
            GUILayout.Label($"속도   진화 {suppressionsPerMinute:F0}/분  대  착화 {ignitionsPerMinute:F0}/분" +
                            (suppressionsPerMinute < ignitionsPerMinute ? "  ← 지는 중" : "  ← 이기는 중"));
            GUILayout.Label($"화선   둘레 {grid.PerimeterCells}셀 " +
                            $"({grid.PerimeterCells * config.CellSizeMeters:N0}m)");
            GUILayout.Label($"통제율 {grid.ContainmentFraction,6:P0}  " +
                            $"(막힌 둘레 {grid.PerimeterTotalCells - grid.ActiveFrontCells}" +
                            $" / {grid.PerimeterTotalCells})");
            GUILayout.Label($"번질자리 {grid.ActiveFrontCells}  ← 0이 되면 통제 완료");
            GUILayout.Label($"확산   순간 {grid.InstantSpreadSimPerSecond:F2} m/시뮬초  (목표 0.94)" +
                            (grid.MeasurementMode ? "  ※측정모드" : ""));
            GUILayout.Label($"       누적 {grid.MacroSpreadSimPerSecond:F2} · " +
                            $"국소 {grid.SmoothedSimSpreadRate:F2} → " +
                            $"r {grid.SmoothedSimSpreadRate / config.FireTimeScale:F4} m/s");
            GUILayout.Label($"소진   {grid.BurntCount}");
            GUILayout.Label($"영향   {grid.AffectedCount}");
            GUILayout.Label($"반경   {grid.MaxRadiusCells:F1}셀");
            GUILayout.Label($"풍하   {grid.MaxDownwindCells:F1}셀 / 풍상 {grid.MaxUpwindCells:F1}셀");
            GUILayout.Label($"측면   좌 {grid.LateralLeftCells:F1} / 우 {grid.LateralRightCells:F1}셀");
            GUILayout.Label($"장축   {grid.LengthCells:F1} / 단축 {grid.BreadthCells:F1}셀");
            GUILayout.Label($"장단비 {grid.LengthToBreadthRatio:F2} : 1");
            GUILayout.Label($"오르막 {grid.MaxUphillCells:F1} / 내리막 {grid.MaxDownhillCells:F1}셀");
            GUILayout.Label($"경사비 {grid.SlopeSpreadRatio:F2} : 1");
            GUILayout.Label($"오르막 {grid.MaxUphillCells * config.CellSizeMeters:F0}m " +
                            $"/ 내리막 {grid.MaxDownhillCells * config.CellSizeMeters:F0}m");
            GUILayout.Label($"고도   {grid.OriginElevation:F0} → {grid.MaxElevationReached:F0}m " +
                            $"(상승 {grid.ElevationGain:F0}m)");
            GUILayout.Label($"능선넘음 하강 {grid.DescentBeyondPeak:F0}m");
            GUILayout.Label($"바람   {WindConvention.DescribeShort(config.WindDirectionDegrees, config.WindSpeed)}");
            GUILayout.Label($"       {WindConvention.DescribeAngles(config.WindDirectionDegrees)}");
            GUILayout.Label(DescribeWindNow());

            string forecast = DescribeWindForecast();
            if (forecast != null) GUILayout.Label(forecast);
            GUILayout.Label($"뷰     {gridRenderer.ViewName}");
            GUILayout.Label($"등고선 {(gridRenderer.Palette != null ? gridRenderer.Palette.ContourIntervalMeters : 0f):F0}m" +
                            "   [ 좁게 / ] 넓게");
            GUILayout.EndArea();

            DrawUnitPanel();
            DrawScorePanel();
            DrawFireClock();
            DrawFirebreakPlan();
            DrawAlerts();
            DrawIgnitionAlert();
            DrawReport();
        }

        private bool ignitionTextPrepared;

        private static string IgnitionLabel(Vector2Int cell, float elapsed, float potential, float difficulty) =>
            $"🔥 신규 발화 ({cell.x},{cell.y})\n" +
            $"경과 {elapsed:F0}분 · 잠재 규모 {potential:F2} · 난이도 ×{difficulty:F2}  — 클릭하면 이동";

        /// <summary>
        /// 발화 알림. 클릭하면 그 지점으로 카메라가 간다.
        /// 발화를 놓치면 출동이 늦어지고, 출동 지연이 이 게임의 핵심 변수다.
        /// </summary>
        private void DrawIgnitionAlert()
        {
            if (UsesFieldHud) return;   // 현장 HUD는 오른쪽 위 알림 카드(DrawUiAlerts)가 맡는다
            if (mission.Phase != MissionPhase.Active) return;
            if (mission.ElapsedGameMinutes > ignitionAlertGameMinutes && !TutorialIgnitionAlert) return;

            LayoutStationLabels();
            Rect rect = ignitionNoticeRect;
            if (rect.width <= 0f) return;
            RegisterGuidanceTarget(GuidanceTarget.Ignition, rect);

            string label = IgnitionLabel(mission.IgnitionCell, mission.ElapsedGameMinutes, mission.PotentialScale, mission.DifficultyMultiplier);

            using (LongFrameRecorder.Measure(LongFrameSection.HudIgnitionButton))
                if (!GUI.Button(rect, label)) return;

            ClickIgnitionAlert();
        }

        private void ClickIgnitionAlert()
        {
            mission.ConsumeAlert();
            CenterCameraOn(mission.IgnitionCell);
            ObserveTutorialFireAlert(mission.IgnitionCell);
        }

        private void CenterCameraOn(Vector2Int cell)
        {
            if (viewCamera == null) return;

            float cellSize = config.CellSizeMeters;
            Vector3 target = gridRenderer.transform.TransformPoint(new Vector3(
                (cell.x + 0.5f) * cellSize, 0f, (cell.y + 0.5f) * cellSize));
            MoveCamera(target - cameraFocus);
        }

        /// <summary>
        /// 비화재 계절 패널. <b>여름 정산 상점과 같은 상점을 연다</b> —
        /// 화면을 하나 더 만들지 않는다.
        ///
        /// 여기 있는 것은 상점 진입뿐이다. 겨울에 <b>무엇을 할지</b>(어느 마을을
        /// 두를지, 어떤 순서로 갈지)는 겨울 할 일 설계에 속하고 아직 안 만들었다.
        /// 지금 겨울은 "명령을 직접 내릴 수 있는 조용한 판"이다.
        /// </summary>
        private void DrawOffSeasonPanel()
        {
            if (shopOpen) { DrawShop(); return; }

            const float width = 300f, height = 116f;
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, 10f,
                                         width, height), GUI.skin.box);

            GUILayout.Label("── 비화재 계절 ──");
            GUILayout.Label($"남은 {mission.Season.RemainingGameMinutes:F0}게임분 " +
                            $"({mission.Season.ElapsedGameMinutes:F0}" +
                            $"/{mission.Season.WindowGameMinutes:F0})");
            GUILayout.Label("대원에게 방화선을 시켜 두면 계절을 넘어 남는다.");

            GUILayout.BeginHorizontal();
            if (!ContinuousIncidentPlay)
            {
                if (GUILayout.Button("상점", GUILayout.Height(26f))) OpenShop();
                if (GUILayout.Button("기지 관리", GUILayout.Height(26f))) OpenShop(manageStations: true);
            }
            GUILayout.EndHorizontal();

            GUILayout.EndArea();
        }

        /// <summary>결과 화면. 다 못 껐어도 지킨 만큼이 점수로 남는다.</summary>
        private void DrawReport()
        {
            if (!ContinuousIncidentPlay) DrawReceipt();
        }

        private static Rect ActiveShopButtonsRect() => new(Screen.width - 264f, 12f, 252f, 34f);

        private bool DrawActiveShopButtons()
        {
            GUILayout.BeginArea(ActiveShopButtonsRect());
            GUILayout.BeginHorizontal();
            bool equipment = GUILayout.Button("장비 상점", GUILayout.Height(30f));
            bool management = GUILayout.Button("기지 관리", GUILayout.Height(30f));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            if (!equipment && !management) return false;
            if (!shopOpen) OpenShop(management);
            else if (ManagingStations != management) ToggleStationManagement();
            return true;
        }

        private void OpenShop(bool manageStations = false)
        {
            CancelVillageFacilityPlacement();
            ClearStationCardOrders();
            CloseMessageArchive();
            storedTruckListStation = null;
            hudOrder = HudOrder.None;
            if (!shopOpen && (ContinuousIncidentPlay || mission.Phase == MissionPhase.Active))
            {
                activeShopWasPaused = paused;
                paused = false;
                sprayAimMode = false;
                ResetMapPointer();
            }
            shopOpen = true;
            upgradeWindow = false;   // 상점 창(업그레이드 창은 OpenUpgradeWindow가 이 뒤에 켠다)
            upgradeFocus.Clear();
            stationManagementOpen = manageStations;
            shopMessage = "";
            if (manageStations) PrepareStationMap();
            else AdvanceWinterTutorial(WinterTutorialStep.Shop);
        }

        private void CloseShop()
        {
            storedTruckListStation = null;
            if (ShopLocksTime && activeShopWasPaused) paused = true;
            activeShopWasPaused = false;
            if (ManagingStations)
            {
                CancelStationSelection();
                ResetMapPointer();
            }
            shopOpen = false;
            upgradeWindow = false;
            upgradeFocus.Clear();
            stationManagementOpen = false;
            truckToReassign = -1;
        }

        private void ToggleStationManagement()
        {
            stationManagementOpen = !stationManagementOpen;
            shopMessage = "";
            truckToReassign = -1;
            if (ManagingStations) PrepareStationMap();
            else
            {
                CancelStationSelection();
                ResetMapPointer();
            }
        }

        private void PrepareStationMap()
        {
            followTarget = null;
            sprayAimMode = false;
            unitManager.SelectOnly(null);
            ResetMapPointer();
        }

        private void SelectStationTruck(int truck)
        {
            stationSelectedTruck = truck;
            truckToReassign = -1;
            shopMessage = "";
            unitManager.SelectOnly(truck < unitManager.Trucks.Count ? unitManager.Trucks[truck] : null);
        }

        private bool CancelStationSelection()
        {
            if (stationSelectedTruck < 0 && truckToReassign < 0) return false;
            stationSelectedTruck = truckToReassign = -1;
            unitManager.SelectOnly(null);
            shopMessage = "";
            return true;
        }

        private static Rect ShopPanelRect(bool manageStations)
        {
            float width = Mathf.Min(560f, manageStations ? Screen.width * 0.44f : Screen.width - 32f);
            const float height = 460f;
            float x = manageStations ? 16f : (Screen.width - width) * 0.5f;
            return new Rect(x, (Screen.height - height) * 0.5f, width, height);
        }

        /// <summary>
        /// 장비 상점과 기지 관리.
        /// 구매한 것은 다음 화재에서 유닛이 새로 배치될 때 반영된다 — 이번 판에 소급되지 않는다.
        /// </summary>
        private void DrawShop()
        {
            // 해금 게이트(ShopItem.unlockYear)가 여기서 채운 연차를 본다. 계절을 아는 쪽(Mission.Season)이
            // 채운다 — PlayerProfile 자신은 계절을 모른다(화재를 넘어 유지되는 상태만 담는 설계).
            // 겨울에는 다음 연차 게이트를 보여준다(SeasonClock.ShopUnlockYear → 규칙은 ShopUnlockYearFor 하나) —
            // 겨울이 "다음 연차를 준비하는 자리"라는 뜻이다. 벤치의 SeasonFleet(연차 y 편성 = 연차 y-1 겨울에 산 것)도
            // 같은 함수를 읽는다(2026-10-02 · 전에는 각자 알고 있다가 어긋났다 — Probe Fleet Gate Alignment).
            session.SyncShopYear();

            if (stationManagementOpen) DrawGarageMapLabels();
            GUILayout.BeginArea(ShopPanelRect(stationManagementOpen), GUI.skin.box);

            if (stationManagementOpen) DrawStationManagement();
            else DrawShopBody(300f);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("닫기", GUILayout.Height(30f))) CloseShop();
            if (GUILayout.Button(stationManagementOpen ? "장비 상점" : "기지 관리", GUILayout.Height(30f)))
                ToggleStationManagement();

            // "다음 화재로"는 여름 정산에서만 뜬다. 겨울에 누르면 계절을
            // 건너뛰게 되고, 그건 달력을 UI에서 넘기는 것이라 TryAdvanceCalendar
            // 하나가 달력을 쥔다는 규칙이 깨진다.
            if (!ContinuousIncidentPlay && mission.Phase == MissionPhase.Report
                && GUILayout.Button("다음 화재로", GUILayout.Height(30f),
                                    GUILayout.Width(160f)))
            {
                StartNextFire();
            }

            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private string StationName(int station)
        {
            if (station >= FireStation.FirstAirStation)
                foreach (FireStation site in session.AirSites)
                    if (site.AirStationId == station) return site.AirStationName;
            return station == 0 ? "본부" : $"소방서 {station}";
        }

        private int StationId(FireStation station) => station.IsAirStation ? station.AirStationId :
            station == unitManager.Station ? 0 : profile.GarageIndexAt(station.Cell);

        private bool OwnsStationSite(FireStation station) => station == unitManager.Station ||
            (station.IsAirStation ? profile.OwnsAirStation(station.AirStationId) : profile.GarageIndexAt(station.Cell) > 0);

        private string StationAcquisitionLabel(FireStation site)
        {
            if (site is { Kind: StationKind.Garage, HasGarageAccess: false }) return "출입로 없음";
            int price = profile.PriceOf(site.FacilityItem);
            return price >= 0 ? $"인수 가능 · {price:N0}점" : "인수 불가";
        }

        /// <summary>
        /// 구매 · 재배정이 언제부터 편성에 들어가는지. 발화 대기 중이면 발화 순간에 편성을 다시 세우므로 「이번 화재부터」이고,
        /// 화재 중이거나 정산 · 겨울이면 「다음 화재부터」다(<see cref="GameSession.Advance"/>).
        /// </summary>
        private string ApplyTimingText => mission.Phase == MissionPhase.Standby ? "이번 화재부터" : "다음 화재부터";

        /// <summary>세션 · 프로필이 만든 문구의 「다음 화재부터」를 지금 단계에 맞게 바꾼다.</summary>
        private string Retime(string message) =>
            string.IsNullOrEmpty(message) ? message : message.Replace("다음 화재부터", ApplyTimingText);

        private void DrawStationManagement()
        {
            GUILayout.Label($"기지 관리 · 보유 포인트 {profile.Points:N0}");
            GUILayout.Label($"기지 인수와 소방차 재배정은 {ApplyTimingText} 적용됩니다.");
            stationManagementScroll = GUILayout.BeginScrollView(stationManagementScroll, GUILayout.Height(300f));

            int price = profile.PriceOf(UpgradeKind.GarageStation);
            bool hasGarages = profile.Garages.Count > 0;
            var sites = session.GarageSites;
            for (int candidate = 0; candidate < sites.Count; candidate++)
            {
                Vector2Int entrance = sites[candidate].Cell;
                int station = profile.GarageIndexAt(entrance);
                GUILayout.BeginHorizontal();
                GUILayout.Label(station > 0
                    ? $"{StationName(station)} · 소방차 {profile.TrucksAtStation(station, config)}/{profile.GarageCapacity}대"
                    : sites[candidate].HasGarageAccess
                        ? $"소방서 {candidate + 1} · {profile.GarageCapacity}대 차고"
                        : $"소방서 {candidate + 1} · 출입로 없음");
                if (GUILayout.Button("위치 보기", GUILayout.Width(100f))) FocusOnGarage(sites[candidate]);
                if (station == 0)
                {
                    using (new GuiEnabledScope(sites[candidate].HasGarageAccess && price >= 0 && profile.Points >= price))
                    {
                        string text = price >= 0 ? $"{price:N0}점 인수" : "인수 불가";
                        if (GUILayout.Button(text, GUILayout.Width(112f))) BuyGarageFromPanel(entrance);
                    }
                }
                GUILayout.EndHorizontal();
            }
            if (sites.Count == 0) GUILayout.Label("이 지도에 인수할 소방서가 없습니다.");

            GUILayout.Space(4f);
            GUILayout.Label("소방차 배정 변경");
            for (int truck = 0; truck < profile.TruckCountFor(config); truck++)
            {
                int station = profile.TruckStationOf(truck);
                bool choosing = truckToReassign == truck;
                bool selected = stationSelectedTruck == truck;
                string vehicle = StationTruckName(truck);
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(selected, $"{vehicle} · {StationName(station)}", GUI.skin.button) && !selected)
                    SelectStationTruck(truck);
                if (hasGarages && GUILayout.Button(choosing ? "닫기" : "옮기기", GUILayout.Width(100f)))
                    truckToReassign = choosing ? -1 : truck;
                GUILayout.EndHorizontal();
                if (choosing) DrawTruckDestinations(truck, station);
            }

            GUILayout.EndScrollView();
            GUILayout.Label(StationManagementHint());
        }

        private string StationTruckName(int truck) =>
            truck < unitManager.Trucks.Count ? unitManager.Trucks[truck].Name : $"새 소방차 {truck + 1}";

        private string StationManagementHint()
        {
            if (!string.IsNullOrEmpty(shopMessage)) return shopMessage;
            return stationSelectedTruck < 0 ? "옮길 소방차를 목록이나 지도에서 고르세요" :
                $"{StationTruckName(stationSelectedTruck)} 선택됨 — 옮길 소방서를 지도에서 누르세요 (취소: Esc·우클릭)";
        }

        private void BuyGarageFromPanel(Vector2Int entrance)
        {
            bool bought = session.TryBuyGarage(entrance, out shopMessage, allowDuringSeason: true);
            shopMessage = Retime(shopMessage);
            if (bought && ShopDuringFire)
                shopMessage = "인수한 소방서는 다음 화재부터 사용할 수 있습니다.";
        }

        private void DrawTruckDestinations(int truck, int current)
        {
            for (int station = 0; station <= profile.Garages.Count; station++)
            {
                if (station == current) continue;
                bool full = station > 0 && profile.TrucksAtStation(station, config) >= profile.GarageCapacity;
                using (new GuiEnabledScope(!full))
                {
                    string text = full ? $"{StationName(station)} · 만차" : $"{StationName(station)}로 배정";
                    if (GUILayout.Button(text) && AssignStationTruck(truck, station))
                        truckToReassign = -1;
                }
            }
        }

        private void DrawGarageMapLabels()
        {
            if (TryGetStationLabel(unitManager.Station, out Rect headquarters, StoredStationLabelWidth))
                GUI.Box(headquarters, StoredStationLabel(0));
            var sites = session.GarageSites;
            for (int i = 0; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                int station = profile.GarageIndexAt(site.Cell);
                if (!TryGetStationLabel(site, out Rect label, StoredStationLabelWidth)) continue;
                GUI.Box(label, station > 0 ? StoredStationLabel(station) : StationAcquisitionLabel(site));
            }
        }

        private bool TryGetStationLabel(FireStation site, out Rect label, float width = 116f)
        {
            LayoutStationLabels();
            return stationLabels.TryGetValue((site.Kind, site.Cell), out label);
        }

        private string StoredStationLabel(int station)
        {
            int count = StationReadyCount(station);
            return $"{StationName(station)} · 대기 {count}대";
        }

        private int StoredTruckCount(FireStation station)
        {
            int count = 0;
            foreach (FireTruck truck in unitManager.StoredTrucksAt(station)) count++;
            return count;
        }

        private bool TryStoredTruckList(out Rect list)
        {
            list = default;
            if (storedTruckListStation == null || !TryGetStationLabel(storedTruckListStation, out Rect label, StoredStationLabelWidth))
                return false;
            int count = StoredTruckCount(storedTruckListStation);
            if (count == 0) return false;
            const float width = 132f;
            float height = count * StoredTruckRowHeight + 8f;
            float x = label.xMax + width + 8f <= Screen.width ? label.xMax + 4f : label.xMin - width - 4f;
            list = new Rect(Mathf.Max(4f, x), Mathf.Clamp(label.y, 4f, Mathf.Max(4f, Screen.height - height - 4f)), width, height);
            return true;
        }

        private void DrawStoredStations()
        {
            if (ShowsExistingStationSites)
            {
                DrawFieldStationLabel(unitManager.Station);
                foreach (FireStation site in session.GarageSites) DrawFieldStationLabel(site);
                if (session.UsesAirBases)
                    foreach (FireStation site in session.AirSites) DrawFieldStationLabel(site);
            }
            else
            {
                if (UsesFieldHud && profile.HasAirStations)
                    foreach (FireStation station in session.AirSites)
                        if (OwnsStationSite(station)) DrawFieldStationLabel(station);
                for (int i = 0; i < unitManager.Stations.Count; i++)
                {
                    FireStation station = unitManager.Stations[i];
                    if (station == null) continue;
                    if (UsesFieldHud) DrawFieldStationLabel(station);
                    else if (TryGetStationLabel(station, out Rect label, StoredStationLabelWidth)) GUI.Box(label, StoredStationLabel(i));
                }
            }

            if (!TryStoredTruckList(out Rect list)) return;
            GUI.Box(list, GUIContent.none);
            var row = new Rect(list.x + 4f, list.y + 4f, list.width - 8f, StoredTruckRowHeight);
            foreach (FireTruck truck in unitManager.StoredTrucksAt(storedTruckListStation))
            {
                GUI.Toggle(row, unitManager.IsSelected(truck), truck.Name, GUI.skin.button);
                row.y += StoredTruckRowHeight;
            }
        }

        private void DrawFieldStationLabel(FireStation site)
        {
            if (!TryGetStationLabel(site, out Rect label, StoredStationLabelWidth)) return;
            bool owned = OwnsStationSite(site);
            int id = StationId(site);
            HudBackground(label);
            if (owned) DrawStationHighlight(label, id);
            HudLabel(HudInset(label, 1f), owned ? StoredStationLabel(id) : StationAcquisitionLabel(site));
        }

        private void ClickStoredTruckList(Rect list, Vector2 pointer)
        {
            int row = Mathf.FloorToInt((pointer.y - list.y - 4f) / StoredTruckRowHeight);
            foreach (FireTruck truck in unitManager.StoredTrucksAt(storedTruckListStation))
            {
                if (row-- != 0) continue;
                unitManager.SelectOnly(truck);
                followTarget = null;
                return;
            }
        }

        private Vector3 GarageWorldPosition(FireStation site)
        {
            Vector2 center = site.SiteCenter;
            float surface = site.IsAirStation ? UnitModels.AirDeckRange(site, gridRenderer.SurfaceHeightAtGrid).high
                : gridRenderer.SurfaceHeightAtGrid(center.x, center.y);
            return gridRenderer.transform.TransformPoint(new Vector3(center.x * config.CellSizeMeters,
                surface, center.y * config.CellSizeMeters));
        }

        private void FocusOnGarage(FireStation site)
        {
            cameraFocus = GarageWorldPosition(site);
            cameraFocus.y = gridRenderer.transform.position.y;
            zoomVisibleCells = Mathf.Clamp(24f, config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible);
            ApplyCamera();
        }

        private readonly struct GuiEnabledScope : System.IDisposable
        {
            private readonly bool previous;

            public GuiEnabledScope(bool enabled)
            {
                previous = GUI.enabled;
                GUI.enabled = previous && enabled;
            }

            public void Dispose() => GUI.enabled = previous;
        }

        /// <summary>
        /// 시작 화면. 테스트 편의용이다.
        ///
        /// 항공기를 살 수 있게 되기까지 미션을 여러 판 반복해야 하는데, 그 반복은
        /// 확인하려는 것과 무관한 시간이다. 소지금과 시작 미션을 지정해 원하는
        /// 상황부터 바로 볼 수 있게 한다. 화려할 필요는 없다.
        /// </summary>
        private void DrawStartScreen()
        {
            const float width = 600f, height = 560f;
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f,
                                         (Screen.height - height) * 0.5f, width, height),
                                GUI.skin.box);

            GUILayout.Label("── 산불 진화 ──   테스트 시작 설정");
            GUILayout.Space(8f);

            GUILayout.BeginHorizontal();
            GUILayout.Label("초기 소지금", GUILayout.Width(110f));
            startPointsText = GUILayout.TextField(startPointsText, GUILayout.Width(120f));
            if (GUILayout.Button("+10,000", GUILayout.Width(80f)))
                startPointsText = (ParseOr(startPointsText, 0) + 10000).ToString();
            if (GUILayout.Button("+50,000", GUILayout.Width(80f)))
                startPointsText = (ParseOr(startPointsText, 0) + 50000).ToString();
            if (GUILayout.Button("0", GUILayout.Width(40f))) startPointsText = "0";
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);

            int missionNumber = Mathf.Max(1, ParseOr(startMissionText, 1));

            GUILayout.BeginHorizontal();
            GUILayout.Label("시작 미션 번호", GUILayout.Width(110f));
            if (GUILayout.Button("−", GUILayout.Width(34f), GUILayout.Height(24f)))
                startMissionText = Mathf.Max(1, missionNumber - 1).ToString();
            startMissionText = GUILayout.TextField(startMissionText,
                                                   GUILayout.Width(60f), GUILayout.Height(24f));
            if (GUILayout.Button("+", GUILayout.Width(34f), GUILayout.Height(24f)))
                startMissionText = (missionNumber + 1).ToString();

            foreach (int preset in new[] { 1, 5, 7, 9, 11 })
                if (GUILayout.Button(preset.ToString(), GUILayout.Width(30f),
                                     GUILayout.Height(24f)))
                    startMissionText = preset.ToString();
            GUILayout.EndHorizontal();

            // 미션 번호가 무엇을 뜻하는지 옆에 붙여 준다. 숫자만 보면 고를 수 없다.
            // 연차 축(2026-09-22) — 실제로 적용되는 것은 이 미션이 상당하는 연차의 규모다
            // (BeginFromStartScreen이 Season.Year를 그 연차로 맞춘다).
            int previewYear = config.YearForMissionEquivalent(missionNumber);
            GUILayout.Label($"      → 미션 {missionNumber}(연차 {previewYear}) · 화재 규모 " +
                            $"×{config.FireScaleAtYear(previewYear):F2} · " +
                            $"동시 발화 {config.SimultaneousIgnitionsLabelAtYear(previewYear)}");

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("발화 시드", GUILayout.Width(110f));
            startSeedText = GUILayout.TextField(startSeedText, GUILayout.Width(120f));
            if (GUILayout.Button("무작위", GUILayout.Width(60f))) startSeedText = "";
            GUILayout.Label(string.IsNullOrWhiteSpace(startSeedText)
                                ? $"  비움 = 무작위 (이번 Play {IgnitionSeed}) · 지도는 {config.Seed} 고정"
                                : "  고정 — 같은 숫자면 같은 불이 난다 (재현용)");
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(startShopOpen ? "상점 닫기" : "상점 열기",
                                 GUILayout.Width(120f), GUILayout.Height(26f)))
            {
                // 소지금을 먼저 반영해야 상점에서 살 수 있다.
                ApplyStartPoints();
                startShopOpen = !startShopOpen;
            }
            GUILayout.Label(startShopOpen ? "" : "  ← 미리 사 두려면 열 것");
            GUILayout.EndHorizontal();

            if (startShopOpen) DrawShopBody(280f);
            else GUILayout.Space(280f);

            GUILayout.Space(6f);
            if (GUILayout.Button("게임 시작", GUILayout.Height(34f)))
            {
                ApplyStartPoints();
                BeginFromStartScreen(missionNumber);
            }

            if (GUILayout.Button("← 타이틀로", GUILayout.Height(24f))) startScreenOpen = false;

            GUILayout.EndArea();
        }

        private static int ParseOr(string text, int fallback) =>
            int.TryParse(text, out int value) ? value : fallback;

        /// <summary>
        /// 입력한 소지금을 지급한다. 이미 준 만큼을 빼고 차액만 준다.
        ///
        /// 보유액에 맞추는 방식으로 하면 상점에서 쓴 돈이 되돌아온다 —
        /// 5만을 넣고 2만을 쓴 뒤 시작을 누르면 다시 5만이 되어 구매가 공짜가 된다.
        /// </summary>
        private void ApplyStartPoints()
        {
            float wanted = Mathf.Max(0, ParseOr(startPointsText, 0));
            float delta = wanted - startPointsGranted;
            if (delta <= 0f) return;

            profile.Earn(delta);
            startPointsGranted = wanted;
        }

        /// <summary>지정한 미션 번호부터 시작한다.</summary>
        private void BeginFromStartScreen(int missionNumber)
        {
            // 발화 시드 칸에 숫자가 있으면 그 시드로 Mission을 다시 만든다. 시작 화면 동안은
            // 틱이 안 돌아 Mission에 쌓인 상태가 없으므로(단계 Standby · 시계 0) 새로 만들어도
            // 잃는 것이 없다. 비어 있으면 Awake에서 뽑은 무작위 값 그대로다.
            if (int.TryParse(startSeedText.Trim(), out int fixedSeed))
            {
                session.ReplaceMission(fixedSeed);
                Debug.Log($"[발화 시드] {IgnitionSeed} (시작 화면에서 고정 · 지도 시드 {config.Seed})");
            }

            // MissionIndex는 0에서 시작하고 화면에는 +1로 보인다. 미션 1이면 올릴
            // 것이 없고, 7이면 여섯 번 올린다. BeginNextFire는 번호만 올리고 불은
            // 틱에서 붙으므로 여러 번 불러도 화재가 겹치지 않는다.
            for (int i = 1; i < missionNumber; i++) mission.BeginNextFire();

            // 연차 축(2026-09-22) — 난이도가 이제 Season.Year를 읽으므로 "미션 N부터 놀기"가
            // 화면 라벨대로 되려면 Year도 같이 맞춰야 한다. 안 하면 MissionIndex만 올라가고
            // Year는 1에 그대로 남아 화면(미션 9 · 규모 ×3.00)과 실제 발화 규모(×1.00)가 어긋난다.
            mission.Season.SetYearForTesting(config.YearForMissionEquivalent(missionNumber));

            startScreenOpen = false;
            startShopOpen = false;
            RebuildForNewFire();
            EnterPlayingFromDevStart();   // 타이틀 → 플레이. 개발용 시작은 실제 저장을 덮지 않는다(자동 저장 끔)

            Debug.Log($"[시작] 미션 {missionNumber} · 발화 시드 {IgnitionSeed} · 소지금 {profile.Points:N0} · " +
                      $"소방차 {profile.TruckCountFor(config)} · 대원 {profile.CrewSquadCount} · " +
                      $"불도저 {profile.DozerCount} · 경헬기 {profile.LightHeliCount} · " +
                      $"중형 {profile.MediumHeliCount} · SEAT {profile.SeatCount} · " +
                      $"대형 공중급수기 {profile.LatCount} · 스쿠퍼 {profile.ScooperCount}");
        }

        /// <summary>
        /// 상점 목록. 결과 화면과 시작 화면이 같이 쓴다 —
        /// 테스트용 시작 화면을 위해 UI를 따로 만들 이유가 없다.
        /// </summary>
        private void DrawShopBody(float listHeight)
        {
            GUILayout.Label($"── 상점 ──      보유 포인트 {profile.Points:N0}");
            GUILayout.Label($"구매한 업그레이드는 {ApplyTimingText} 적용된다.");
            GUILayout.Space(6f);

            IReadOnlyList<ShopItem> items = shopCatalog != null
                ? shopCatalog.Items : System.Array.Empty<ShopItem>();

            if (items.Count == 0)
                GUILayout.Label("판매 목록이 비어 있다. 상점 설정을 확인해 주세요.");

            shopScroll = GUILayout.BeginScrollView(shopScroll, GUILayout.Height(listHeight));
            foreach (ShopItem item in items)
            {
                if (item == null || item.maxLevel <= 0 || item.kind == UpgradeKind.GarageStation) continue;
                DrawShopRow(item);
            }
            GUILayout.EndScrollView();

            GUILayout.Space(4f);
            GUILayout.Label(string.IsNullOrEmpty(shopMessage) ? " " : shopMessage);
        }

        /// <summary>품목 한 줄. 살 수 없으면 버튼을 잠그되 이유는 가격으로 보여준다.</summary>
        private void DrawShopRow(ShopItem item)
        {
            int level = profile.LevelOf(item.kind);
            int price = profile.PriceOf(item.kind);
            bool maxed = price < 0;
            bool affordable = !maxed && profile.Points >= price;

            GUILayout.BeginVertical(GUI.skin.box);

            GUILayout.BeginHorizontal();
            GUILayout.Label($"{item.displayName}   레벨 {level}/{item.maxLevel}",
                            GUILayout.Width(230f));
            GUILayout.Label($"현재 {profile.CurrentEffectText(item.kind, config)}",
                            GUILayout.Width(150f));

            bool wasEnabled = GUI.enabled;
            GUI.enabled = affordable;
            string label = maxed ? "최대" : $"{price:N0}점";
            if (GUILayout.Button(label, GUILayout.Width(90f), GUILayout.Height(24f)))
            {
                BuyItem(item);
            }
            GUI.enabled = wasEnabled;
            GUILayout.EndHorizontal();

            GUILayout.Label($"   {item.description}");
            GUILayout.EndVertical();
        }

        private void StartNextFire()
        {
            session.StartNextFire(UnitPoseRetention);
            SyncRenderAfterRebuild();
        }

        /// <summary>
        /// 판을 새로 세운다. 미션 번호는 건드리지 않는다.
        ///
        /// 첫 화재는 Mission이 armed 상태로 시작하므로 BeginNextFire 없이 붙는다.
        /// 그래서 번호를 올리는 일과 판을 세우는 일을 나눠 둔다 — 붙여 두면
        /// 시작 화면에서 미션 1을 골라도 2로 시작한다.
        ///
        /// 지형과 방화선은 남기고 유닛을 새로 배치하는 <b>시뮬 쪽 일은 세션이 한다</b>
        /// (<see cref="GameSession.RebuildForNewFire"/>) — 여기는 그 뒤 렌더러 · UI를 맞춘다.
        /// </summary>
        private void RebuildForNewFire()
        {
            session.RebuildForNewFire();
            SyncRenderAfterRebuild();
        }

        /// <summary>
        /// 세션이 판을 새로 세운 뒤 렌더러 · UI 쪽을 맞춘다. 달력이 넘어간 틱(<c>session.Advance</c>)과 불러오기 ·
        /// 버튼 경로가 모두 여기를 지난다.
        /// </summary>
        /// <param name="spreadTerrain">참이면 지형 재구성을 이 프레임에 하지 않고 다음 프레임부터 두 단계로 나눠 한다 — 연속 진행에서 정산한 틱이
        /// 다음 불을 세울 때(8배속 정산 프레임 여유 · 2026-12-11). 그 밖(불러오기 · 새 게임 · 계절 전환 · 검사)은 이 프레임에 다 한다.</param>
        private void SyncRenderAfterRebuild(bool keepShop = false, bool spreadTerrain = false)
        {
            ClearStationCardOrders();
            ResetReceipt();
            bool replacedWorld = !ReferenceEquals(config, session.Config) || !ReferenceEquals(gridRenderer.BoundGrid, grid);
            if (replacedWorld)
            {
                config = session.Config;
                gridRenderer.Bind(grid, config);
                FitCameraToGrid();
            }
            else if (spreadTerrain) gridRenderer.RequestTerrainRebuildOverFrames();
            else gridRenderer.RebuildTerrain();
            gridRenderer.BindUnits(unitManager);
            RefreshStationSites();
            gridRenderer.ResetFireVisualTransitions();
            gridRenderer.Refresh();

            // 새 유닛 매니저가 생겼으므로 이전 판 유닛을 쫓던 카메라 참조를 놓는다.
            followTarget = null;

            if (keepShop)
            {
                storedTruckListStation = null;
                CancelStationSelection();
                ResetMapPointer();
            }
            else CloseShop();
            measuring = false;
            simTime = 0f;
            nextMilestone = 0;
            accumulator = 0f;
        }

        private void OnDestroy()
        {
            DisposeReceipt();
            DisposeUpgradeIcons();
            DisposeWinterAppearance();
            session?.Dispose();
            if (ownedStartupConfig != null) Destroy(ownedStartupConfig);
        }

        /// <summary>
        /// 화재 경과 시간과 현재 최고 등급을 크게 띄운다.
        /// "지금 가면 잡는다 / 이미 늦었다"가 한눈에 읽혀야 한다.
        /// </summary>
        private void DrawFireClock()
        {
            if (!measuring) return;

            FireIntensityGrade worst = FireIntensityGrade.Low;
            for (int i = 3; i >= 0; i--)
            {
                if (grid.GradeCount((FireIntensityGrade)i) <= 0) continue;
                worst = (FireIntensityGrade)i;
                break;
            }

            // 둘레가 진압 가능 한계를 넘었는지가 실질적인 판단 기준이다.
            bool containable = suppressionsPerMinute >= ignitionsPerMinute
                               || grid.PerimeterCells <= containablePerimeterCells;

            const float width = 430f;
            GUI.Box(new Rect(Screen.width - width - 12f, 12f, width, 54f),
                    $"화재 경과 게임 {GameMinutes:F0}분   최고 등급 [{FireIntensityNames.Of(worst)}]\n" +
                    $"화선 {grid.PerimeterCells}셀 · 통제율 {grid.ContainmentFraction:P0}   " +
                    (containable ? "▶ 아직 잡을 수 있다" : "▶ 직접공격으로는 이미 늦었다 — 앞을 막을 것"));
        }

        /// <summary>
        /// 지금 시각과 실효 풍속, 그리고 항공기가 뜰 수 있는지.
        ///
        /// 바람이 시간대에 따라 오르내리므로 "언제 부를까"가 판단이 된다.
        /// 그 판단을 하려면 지금이 오르는 중인지 내리는 중인지가 보여야 한다.
        /// </summary>
        private string DescribeWindNow()
        {
            float hour = grid.HourOfDay;
            float wind = grid.EffectiveWindSpeed;

            // 한 시간 뒤와 비교해 오름세인지 내림세인지 알린다.
            float ahead = (config.WindSpeed + (grid.FireScale - 1f) * config.FireScaleWindGain)
                          * config.WindDiurnalFactorAt(Mathf.Repeat(hour + 1f, 24f));
            string trend = ahead > wind + 0.5f ? "↑" : ahead < wind - 0.5f ? "↓" : "→";

            return $"시각   {Mathf.FloorToInt(hour):00}:{Mathf.FloorToInt(hour % 1f * 60f):00}  " +
                   $"실효 {wind:F0} {trend}";
        }

        /// <summary>
        /// 강풍 예보. 갑자기 못 뜨면 사고지만 미리 알면 판단이 된다 —
        /// "2시 전에 한 번 더 부르자"가 나오려면 언제부터인지 보여야 한다.
        /// </summary>
        private string DescribeWindForecast()
        {
            if (unitManager.Aircraft.Count == 0) return null;

            float limit = config.AircraftMaxWindSpeed;
            bool grounded = grid.WindGroundsAircraft(limit);

            if (!grid.TryFindWindWindow(limit, out float from, out float until))
                return grounded ? "예보   강풍 — 항공 불가" : null;

            return grounded
                ? $"예보   강풍 — 항공 불가, {FormatHour(until)} 해제"
                : $"예보   {FormatHour(from)}부터 강풍, 항공 불가";
        }

        private static string FormatHour(float hour) =>
            $"{Mathf.FloorToInt(hour):00}:{Mathf.FloorToInt(hour % 1f * 60f):00}";

        /// <summary>다 못 껐어도 성과가 보여야 한다. 기획서의 부분 점수제.</summary>
        private void DrawScorePanel()
        {
            if (ContinuousIncidentPlay && messageArchiveOpen) return;
            int trucksLost = 0;
            foreach (FireTruck truck in unitManager.Trucks) if (truck.Lost) trucksLost++;

            const float width = 250f;
            float top = 78f;
            if (ContinuousIncidentPlay)
                top = Mathf.Max(top, ReceiptToastRect(VisibleReceiptCount(Time.realtimeSinceStartupAsDouble)).y);
            GUILayout.BeginArea(new Rect(Screen.width - width - 12f, top, width, 132f), GUI.skin.box);
            GUILayout.Label("── 성과 ──");
            GUILayout.Label($"진화한 셀     {grid.SuppressedCount}");
            GUILayout.Label($"방화선        {grid.FirebreakCount}셀" +
                            (unitManager.Dozers.Count > 0
                                ? $"  (불도저 {unitManager.DozerCellsCut})" : ""));
            GUILayout.Label($"지켜낸 가연지 {grid.UnburntFlammableCount:N0}");
            GUILayout.Label($"대원 생환     {unitManager.CrewAlive} / {unitManager.CrewTotal}" +
                            (unitManager.Crews.Count > 1 ? $"  ({unitManager.Crews.Count}개 분대)" : ""));
            GUILayout.Label($"차량 소실     {trucksLost} / {unitManager.Trucks.Count}");
            GUILayout.EndArea();
        }

        /// <summary>
        /// 드래그 중인 방화선의 판단 재료.
        ///
        /// 방화선의 성패는 "다 파기 전에 불이 오느냐"로 갈린다. 그런데 작업 시간도
        /// 도달 시각도 화면에 없으면 플레이어는 감으로 그을 수밖에 없다.
        /// 기획서가 재미로 꼽은 '맵 읽기'가 성립하려면 읽을 숫자가 있어야 한다.
        /// </summary>
        private readonly struct FirebreakPlan
        {
            public readonly int Cells;
            public readonly bool Anchored;
            public readonly string Worker;

            /// <summary>이동 + 굴착에 걸리는 게임 분. 일꾼이 없으면 -1.</summary>
            public readonly float WorkGameMinutes;

            /// <summary>불이 이 선에 닿기까지 남은 게임 분. 불이 없으면 -1.</summary>
            public readonly float FireArrivalGameMinutes;

            public FirebreakPlan(int cells, bool anchored, string worker,
                                 float workGameMinutes, float fireArrivalGameMinutes)
            {
                Cells = cells;
                Anchored = anchored;
                Worker = worker;
                WorkGameMinutes = workGameMinutes;
                FireArrivalGameMinutes = fireArrivalGameMinutes;
            }

            /// <summary>남는 시간(게임분). 양수면 다 파고도 여유가 있다.</summary>
            public float SlackGameMinutes => FireArrivalGameMinutes < 0f || WorkGameMinutes < 0f
                ? float.NaN
                : FireArrivalGameMinutes - WorkGameMinutes;
        }

        /// <summary>드래그 중인 선의 작업 시간·도달 시각·앵커 여부를 갱신한다.</summary>
        private void UpdateFirebreakPlan(IReadOnlyList<Vector2Int> line)
        {
            if (line == null || line.Count == 0)
            {
                firebreakPlan = null;
                gridRenderer.FirebreakPreviewAnchored = false;
                return;
            }

            // 양 끝이 도로·하천·기존 방화선에 걸렸는지. 금지가 아니라 경고다 —
            // 허공에 뜬 선은 둘레를 닫지 못해 우회당한다(DESIGN.md:226).
            bool anchored = grid.IsAnchorCell(line[0].x, line[0].y) &&
                            grid.IsAnchorCell(line[^1].x, line[^1].y);
            gridRenderer.FirebreakPreviewAnchored = anchored;

            // 두 유닛 모두 시작 칸으로 이동한 뒤, 계획의 다음 칸마다 걸음을 옮겨 작업한다.
            Vector2 firstCellCenter = line[0] + new Vector2(0.5f, 0.5f);
            float distanceAlongLine = 0f;
            for (int i = 1; i < line.Count; i++)
                distanceAlongLine += Vector2.Distance(line[i - 1], line[i]);

            // 실제로 이 일을 맡을 유닛을 찾는다. 불도저가 있으면 불도저가 우선이다.
            float toGameMin = config.FireTimeScale / 60f;
            float work = -1f;
            string worker = "일꾼 미선택";

            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is Bulldozer { Lost: false } dozer)
                {
                    float travel = (Vector2.Distance(dozer.Position, firstCellCenter) + distanceAlongLine) /
                                   (config.DozerSpeedCellsPerSecond * config.EffectiveUnitSpeedScale);
                    float dig = line.Count * config.DozerFirebreakSecondsPerCell
                                * config.DozerFirebreakWidthCells;
                    work = (travel + dig) * toGameMin;
                    worker = dozer.Name;
                    break;
                }
            }

            if (work < 0f)
            {
                foreach (Unit unit in unitManager.Selected)
                {
                    if (unit is not CrewSquad { Lost: false } crew) continue;

                    float travel = (Vector2.Distance(crew.Position, firstCellCenter) + distanceAlongLine) /
                                   (config.CrewSpeedCellsPerSecond * config.EffectiveUnitSpeedScale);
                    float dig = line.Count * config.FirebreakSecondsPerCell
                                * config.CrewFirebreakWidthCells;
                    work = (travel + dig) * toGameMin;
                    worker = crew.Name;
                    break;
                }
            }

            // 불이 선까지 오는 시간. 선 위에서 불에 가장 가까운 지점이 먼저 뚫린다.
            float arrival = -1f;
            float nearest = float.MaxValue;
            foreach (Vector2Int cell in line)
            {
                float distance = grid.NearestFireDistanceCells(cell + new Vector2(0.5f, 0.5f));
                if (distance >= 0f) nearest = Mathf.Min(nearest, distance);
            }

            if (nearest < float.MaxValue)
                arrival = nearest / grid.SpreadCellsPerSimSecond * toGameMin;

            firebreakPlan = new FirebreakPlan(line.Count, anchored, worker, work, arrival);
        }

        /// <summary>방화선 드래그 중 판단 정보. 커서 근처가 아니라 화면 하단에 고정한다.</summary>
        private void DrawFirebreakPlan()
        {
            if (firebreakPlan == null) return;
            FirebreakPlan plan = firebreakPlan.Value;

            const float width = 660f;
            // 현장 HUD에서는 아래 바 위에 띄운다(전에는 바 안쪽 — 장비 카드를 덮었다). HUD 가상 좌표.
            var rect = UsesFieldHud ? new Rect((UiW - width) * 0.5f, HudBottomRect.yMin - 76f, width, 68f)
                : new Rect((Screen.width - width) * 0.5f, Screen.height - 108f, width, 68f);

            string timing;
            float slack = plan.SlackGameMinutes;

            if (float.IsNaN(slack))
            {
                timing = plan.WorkGameMinutes < 0f ? "일꾼을 먼저 선택할 것" : "불 없음 — 예방 구축";
            }
            else if (slack < 0f)
            {
                timing = $"늦음 — 완성 전에 불이 {-slack:F0}분 먼저 닿는다";
            }
            else if (slack < firebreakComfortableMarginGameMinutes)
            {
                timing = $"빠듯 — 여유 {slack:F0}분";
            }
            else
            {
                timing = $"여유 {slack:F0}분";
            }

            string anchorText = plan.Anchored
                ? "앵커 ○ 양 끝이 지형지물에 걸림"
                : "앵커 ✕ 허공에 뜬 선 — 우회당한다";

            GUI.Box(rect,
                $"방화선 {plan.Cells}셀 · {plan.Worker}\n" +
                (plan.WorkGameMinutes >= 0f
                    ? $"작업 {plan.WorkGameMinutes:F0}분 (이동+굴착)   불 도달 " +
                      (plan.FireArrivalGameMinutes >= 0f
                          ? $"{plan.FireArrivalGameMinutes:F0}분" : "—")
                    : "작업 시간 —") +
                $"   ▶ {timing}\n{anchorText}");
        }

        /// <summary>화면 상단 중앙 경고. 위험도와 비화는 놓치면 안 되므로 HUD 밖에 따로 띄운다.</summary>
        private void DrawAlerts()
        {
            // 살수 조준 중임을 화면에서 반드시 알 수 있어야 한다.
            if (sprayAimMode)
            {
                // 조준 대상의 강도와 끄는 데 남은 물, 한 단계 내리는 물을 미리 보여준다.
                string target = "목표 셀을 좌클릭";
                if (hasHoveredCell)
                {
                    Cell cell = grid.GetCell(hoveredCell.x, hoveredCell.y);
                    FireIntensityGrade grade = config.GradeOf(grid.CurrentIntensity(cell));

                    if (cell.state == CellState.Unburnt)
                    {
                        target = "예방 살수 — 미착화 셀에 수분 보강";
                    }
                    else if (cell.state == CellState.Burning || cell.state == CellState.Igniting ||
                             cell.state == CellState.Smouldering)
                    {
                        target = $"[{FireIntensityNames.Of(grade)}] 끄는 데 " +
                                 $"{grid.RemainingWaterLitres(cell):N0}L · 한 단계 {config.SuppressionWaterFor(grade):N0}L";
                    }
                }

                const float aimWidth = 620f;
                GUI.Box(new Rect(((UsesFieldHud ? UiW : Screen.width) - aimWidth) * 0.5f, UsesFieldHud ? HudBottomRect.yMin - 72f : Screen.height - 64f, aimWidth, 30f),
                        $"◎ 살수 조준 (유지) — {target}   좌클릭 연속 살수 · 우클릭/Esc 해제");
            }

            if (UsesFieldHud) return;   // 위험 · 비화 경고는 알림 카드(DrawUiAlerts)로 옮겼다 — 조준 배너만 여기서 그린다
            List<Unit> endangered = unitManager.EndangeredUnits();
            bool hasSpotFire = Time.unscaledTime - lastSpotFireTime < spotFireAlertSeconds
                               && lastSpotFireMessage != null;

            if (endangered.Count == 0 && !hasSpotFire) return;

            // 위험·긴급 단계는 깜빡여서 시선을 끈다. 주의 단계는 조용히 띄운다.
            DangerLevel worst = DangerLevel.Safe;
            foreach (Unit unit in endangered)
            {
                DangerLevel level = unit.LevelOf(config);
                if (level > worst) worst = level;
            }

            Color savedColor = GUI.color;
            if (worst >= DangerLevel.Warning)
            {
                float blink = worst == DangerLevel.Emergency ? 6f : 3f;
                float alpha = Mathf.Lerp(0.45f, 1f, Mathf.PingPong(Time.unscaledTime * blink, 1f));
                GUI.color = new Color(savedColor.r, savedColor.g, savedColor.b, alpha);
            }

            LayoutStationLabels();
            if (dangerNoticeRect.width <= 0f) { GUI.color = savedColor; return; }
            GUILayout.BeginArea(dangerNoticeRect, GUI.skin.box);

            foreach (Unit unit in endangered)
            {
                DangerLevel level = unit.LevelOf(config);
                string action = level switch
                {
                    DangerLevel.Emergency => "즉시 대피",
                    DangerLevel.Warning => "후퇴할 것",
                    _ => "위험 구역 진입",
                };

                string margin = float.IsInfinity(unit.SecondsToCasualty)
                    ? "안전해지는 중"
                    : $"탈출 여유 {unit.SecondsToCasualty:F0}초";

                // 방어 살수 중이면 물이 곧 생존 시간이다. 남은 물과 지속 시간을 같이
                // 보여줘야 "물이 바닥나기 전에 뺀다"는 판단이 선다.
                if (unit is Units.FireTruck { DefensiveSpray: true } defended)
                    margin += $" · 방어 살수 중 물 {defended.Water:N0}L " +
                              $"(약 {defended.DefensiveSecondsLeft:F0}초)";

                // 라벨이 아니라 버튼이다. 위험한 유닛을 화면에서 찾아 헤매지 않도록
                // 클릭하면 그 유닛을 선택하고 카메라를 옮긴다. 자동 후퇴가 없으니
                // 경고에서 대응까지의 거리가 짧아야 한다 — 클릭 후 X면 이탈이다.
                string warning = $"[{DangerLevelNames.Of(level)}] {unit.Name}  " +
                                 $"위험도 {unit.Danger:F0}  주변 {unit.ThreatIntensity:N0} kW/m  — {action} ({margin})";
                if (unit is FireTruck { IsStored: true }) GUILayout.Label(warning);
                else if (GUILayout.Button(warning + "  ▶ 클릭해 이동"))
                {
                    unitManager.SelectOnly(unit);
                    FollowSelection();   // 클릭한 유닛을 카메라가 따라간다
                    CenterCameraOn(unit.CurrentCell);
                }
            }

            if (hasSpotFire) GUILayout.Label($"[비화] {lastSpotFireMessage}");

            GUILayout.EndArea();
            GUI.color = savedColor;
        }

        /// <summary>
        /// 커서가 올라간 셀의 정보. 화면 밖으로 나가지 않게 위치를 접어 준다.
        /// GUI 좌표는 y가 위에서부터라 Input System 좌표를 뒤집어야 한다.
        /// </summary>
        private void DrawCellTooltip()
        {
            if (!showCellTooltip || !hasHoveredCell) return;

            // HUD 패널 위에서는 가린다. 패널을 읽는 중에 툴팁이 겹치면 방해만 된다.
            float guiY = Screen.height - hoveredScreenPosition.y;
            if (showStats && hoveredScreenPosition.x < 300f && guiY < 700f) return;

            Cell cell = grid.GetCell(hoveredCell.x, hoveredCell.y);
            bool activeFire = cell.state is CellState.Burning or CellState.Igniting or CellState.Smouldering;

            const float width = 250f;
            float height = activeFire ? 175f : 132f;
            float x = Mathf.Min(hoveredScreenPosition.x + 18f, Screen.width - width - 4f);
            float y = Mathf.Min(guiY + 18f, Screen.height - height - 4f);

            GUILayout.BeginArea(new Rect(x, y, width, height), GUI.skin.box);

            string fuelName = cell.isWater
                ? "하천"
                : cell.fuel != null ? cell.fuel.DisplayName : "없음";

            GUILayout.Label($"({hoveredCell.x}, {hoveredCell.y})  {fuelName}");
            GUILayout.Label($"상태 {StateName(cell)}");

            if (activeFire)
            {
                float intensity = grid.CurrentIntensity(cell);
                FireIntensityGrade grade = config.GradeOf(intensity);
                GUILayout.Label($"화재 강도 {intensity:N0} kW/m  [{FireIntensityNames.Of(grade)}]");
                float remaining = grid.RemainingWaterLitres(cell);
                GUILayout.Label($"끄는 데 {Mathf.CeilToInt(remaining):N0}L 남음");
                if (cell.suppression > 0f)
                    GUILayout.Label($"지금까지 받은 물 {cell.suppression * config.SprayWaterPerCell:N0}L");

                if (cell.state == CellState.Smouldering)
                    GUILayout.Label($"잔불 — {cell.reigniteTimer:F0}초 후 재발화");
            }
            else
            {
                float needed = cell.fuel != null ? cell.fuel.IgnitionEnergy : 0f;
                GUILayout.Label($"착화 에너지 {cell.heat:N0} / {needed:N0} kJ/㎡");
            }

            GUILayout.Label($"지표 수분 {cell.moisture:F0}   연료 {cell.fuelAmount:F1}");
            GUILayout.Label($"고도 {cell.elevation:F0}m   경사 {cell.slope:F1}°");

            GUILayout.EndArea();
        }

        private static string StateName(in Cell cell)
        {
            switch (cell.state)
            {
                case CellState.Igniting: return "착화";
                case CellState.Burning: return "연소중";
                case CellState.Burnt: return "소진";
                default:
                    if (cell.isWater) return "수면 (착화 불가)";
                    if (!FireGrid.IsCellFlammable(cell)) return "미착화 (착화 불가)";
                    return "미착화";
            }
        }

        /// <summary>선택된 소방차의 목표 선택 내역을 Console에 찍는다(G).</summary>
        private void LogTargetPicks()
        {
            if (unitManager == null) return;

            int printed = 0;
            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is not FireTruck truck) continue;

                printed++;
                Sim.FireGrid.TargetPick pick = truck.LastPick;
                Debug.Log($"[목표] {truck.Name} 위치 ({truck.Position.x:F1},{truck.Position.y:F1}) " +
                          $"기준점 ({truck.CommandAnchor.x:F1},{truck.CommandAnchor.y:F1}) " +
                          $"구역반경 {config.RedeployRangeCells:F0} " +
                          $"탐색반경 {config.SprayRangeCells * config.ChaseRangeMultiplier:F0}\n" +
                          $"        후보 {pick.candidatesInZone}/{pick.candidatesTotal} · " +
                          $"목표 ({pick.chosen.x},{pick.chosen.y}) {pick.chosenDistance:F1}셀 · " +
                          $"최근접 ({pick.nearestAnywhere.x},{pick.nearestAnywhere.y}) " +
                          $"{pick.nearestDistance:F1}셀 · " +
                          $"불최근접 ({pick.nearestFire.x},{pick.nearestFire.y}) {pick.nearestFireDistance:F1}셀 · " +
                          $"활동 {truck.Activity}");
            }

            if (printed == 0) Debug.Log("[목표] 선택된 소방차가 없다.");
        }

        /// <summary>
        /// 직전 구간의 프레임 평균과 나무 수를 찍는다.
        /// 최대 확대에서 F를 두 번 누르면 켠 값과 끈 값이 나란히 남는다.
        /// </summary>
        private void LogTreeFrameCost(string state)
        {
            float ms = frameSampleCount > 0
                ? frameSampleSeconds / frameSampleCount * 1000f : 0f;

            float visibleCells = viewCamera != null
                ? zoomVisibleCells : 0f;

            TreeScatter trees = gridRenderer.Trees;

            Debug.Log($"[나무] {state} · 직전 {frameSampleCount}프레임 평균 {ms:F2}ms " +
                      $"({(ms > 0.01f ? 1000f / ms : 0f):F0}fps) · " +
                      $"그루 {trees.DrawnTrees:N0} · 훑은 셀 {trees.ScannedCells:N0} · " +
                      $"화면 세로 {visibleCells:F0}셀 · " +
                      $"확대도 {config.ZoomLevelAt(visibleCells):F0} " +
                      $"(켜짐 {config.TreeShowZoomLevel:G} / 꺼짐 {config.TreeHideZoomLevel:G}) · " +
                      $"표시중 {trees.Active}");

            frameSampleSeconds = 0f;
            frameSampleCount = 0;
        }

        // ── 자동 측정 호스트 ────────────────────────────────────────
        TreeScatter ITreeBenchHost.Trees => gridRenderer.Trees;

        Vector2 ITreeBenchHost.MapCells => new(config.GridWidth, config.GridHeight);

        /// <summary>불이 번지는 곳. 없으면 지도 한가운데.</summary>
        Vector2 ITreeBenchHost.FireFrontCell
        {
            get
            {
                if (grid == null || grid.BurningCount <= 0)
                    return new Vector2(config.GridWidth * 0.5f, config.GridHeight * 0.5f);

                // 무게중심은 이미 다 타서 나무가 없다. 확산 방향으로 조금 앞이 화선이다.
                Vector2 front = grid.BurningCentroid + grid.SpreadDirection * 25f;
                return new Vector2(Mathf.Clamp(front.x, 10f, config.GridWidth - 10f),
                                   Mathf.Clamp(front.y, 10f, config.GridHeight - 10f));
            }
        }

        float ITreeBenchHost.MinZoomCells => config.ZoomMinCellsVisible;

        float ITreeBenchHost.ZoomLevelForCells(float cells) => config.ZoomLevelAt(cells);

        void ITreeBenchHost.ApplyView(Vector2 focusCell, float zoomLevel)
        {
            float cellSize = config.CellSizeMeters;
            cameraFocus = gridRenderer.transform.position +
                          new Vector3(focusCell.x * cellSize, 0f, focusCell.y * cellSize);
            zoomVisibleCells = config.VisibleCellsAtZoomLevel(zoomLevel);
            cameraYaw = 0f;

            ClampCameraToMap();
            ApplyCamera();
        }

        void ITreeBenchHost.SaveView()
        {
            savedFocus = cameraFocus;
            savedZoomCells = zoomVisibleCells;
            savedYaw = cameraYaw;
        }

        void ITreeBenchHost.RestoreView()
        {
            cameraFocus = savedFocus;
            zoomVisibleCells = savedZoomCells;
            cameraYaw = savedYaw;

            ClampCameraToMap();
            ApplyCamera();
        }

        /// <summary>
        /// 셀/시뮬초를 게임 세계의 시속(km/h)으로 환산한다.
        ///
        /// 시뮬 1초 = FireTimeScale 게임초다. 셀 하나는 CellSizeMeters다.
        ///   시속 = 셀/시뮬초 × 셀크기 ÷ FireTimeScale × 3.6
        /// </summary>
        private float SpeedKmh(float cellsPerSimSecond) =>
            cellsPerSimSecond * config.CellSizeMeters / config.FireTimeScale * 3.6f;

        /// <summary>시점 세 값. HUD와 로그가 같은 문장을 쓴다.</summary>
        private string DescribeView() =>
            $"기울기 {CameraPitch:F1}° · 회전 {cameraYaw:F0}° · " +
            $"시야각 {config.CameraFieldOfView:F0}° · " +
            $"과장 {config.TerrainExaggeration:F1}배 · " +
            $"유닛속도 {config.EffectiveUnitSpeedScale:F2}배";

        /// <summary>지금 화면에 담기는 지면 범위. 시작 진단에 한 번 찍는다.</summary>
        private string DescribeFraming()
        {
            float height = viewCamera.transform.position.y - DisplayGroundY(cameraFocus, focusDatum: true);
            config.GroundSpanAt(height, CameraPitch, out float near, out float far);

            float cellSize = config.CellSizeMeters;
            string farText = float.IsInfinity(far) ? "지평선" : $"{far / cellSize:F0}셀";

            return $"기준 세로 {zoomVisibleCells:F0}셀 · 높이 {height:F0}m · " +
                   $"지면 {near / cellSize:F0}~{farText}";
        }

        private static string ActivityName(TruckActivity activity) => activity switch
        {
            TruckActivity.Suppressing => "진화 중",
            TruckActivity.Slowing => "확산 억제 중",
            TruckActivity.Moving => "출동 중",
            TruckActivity.Refilling => "충전 중",
            TruckActivity.Returning => "복귀 중",
            TruckActivity.Deploying => "사다리 펴는 중",
            TruckActivity.Stowing => "사다리 접는 중",
            _ => "대기",
        };

        /// <summary>선택된 유닛과 조작키. 통계 패널 아래에 붙인다.</summary>
        private void DrawUnitPanel()
        {
            if (unitManager == null) return;

            // 화면 아래로 넘치면 조작키도 진단 줄도 안 보인다. 남은 높이에 맞춘다.
            // 시작 위치를 위 패널에 연동해야 화면이 낮을 때 겹치지 않는다.
            float panelTop = 10f + StatsPanelHeight + 10f;
            float panelHeight = Mathf.Max(120f, Screen.height - panelTop - 12f);

            GUILayout.BeginArea(new Rect(10f, panelTop, 280f, panelHeight), GUI.skin.box);

            if (unitManager.Selected.Count == 0)
            {
                GUILayout.Label("선택 없음 — 유닛을 좌클릭");
                foreach (CrewSquad squad in unitManager.Crews)
                    GUILayout.Label($"{squad.Name}: {(squad.IsAboard ? "탑승 중" : "하차 상태")}");
            }
            else
            {
                foreach (Unit unit in unitManager.Selected)
                {
                    GUILayout.Label($"▶ {unit.Name}   위험도 {unit.Danger:F0}");
                    if (unit is FireTruck truck)
                    {
                        GUILayout.Label($"   물 {truck.Water:F0} / {truck.WaterCapacity:F0} L");
                        GUILayout.Label($"   상태 {ActivityName(truck.Activity)}" +
                                        (truck.Activity == TruckActivity.Idle
                                            ? $" — {truck.IdleReason}" : ""));
                    }
                    if (unit is Bulldozer dozer)
                    {
                        GUILayout.Label($"   방화선 {dozer.CellsCut}셀 완료");
                        float work = dozer.RemainingWorkSeconds(config);
                        if (work > 0f) GUILayout.Label($"   남은 작업 {work:F0}초 (+이동)");
                    }
                    if (unit is CrewSquad crew)
                    {
                        GUILayout.Label($"   {(crew.IsAboard ? "탑승 중" : "하차")} " +
                                        $"대원 {crew.Members.Count}명 (순직 {crew.Deaths})");
                        GUILayout.Label($"   {string.Join(", ", crew.Members)}");
                    }
                    GUILayout.Label($"   {unit.StatusText}");

                    // 항공기는 "지금 부를 수 있나"가 가장 자주 묻는 것이다.
                    if (unit is Aircraft { Lost: false } craft)
                    {
                        // 소방차와 같은 표기다. 급수가 초당 차오르므로 이 줄이
                        // 실시간으로 올라간다.
                        GUILayout.Label($"   {(craft.CarriesRetardant ? "지연제" : "물")} " +
                                        $"{craft.Load:F0} / {craft.Capacity:F0} L");
                        GUILayout.Label(craft.WindGrounded && craft.AtBase &&
                                        craft.Activity is AircraftActivity.Idle or AircraftActivity.Outbound
                            ? "     ⛔ 강풍 — 이륙 불가"
                            : craft.Activity == AircraftActivity.Idle
                                // 선 기체(SEAT·대형 공중급수기·스쿠퍼)는 우클릭이 아니라 우드래그로 선을 받는다.
                                ? (craft.UsesLine ? "     ▶ 출격 가능 — 우드래그로 선 지정"
                                                  : "     ▶ 출격 가능 — 우클릭 목표 지정")
                                : craft.Activity == AircraftActivity.Scooping
                                    ? (craft.IsScooper
                                        ? $"     ⏳ {(craft.IsSkimming ? "수면 활주" : "급수 구간으로")} {craft.LoadFraction * 100f:F0}%"
                                        : $"     ⏳ 급수 중 {craft.LoadFraction * 100f:F0}%")
                                    : craft.Activity == AircraftActivity.Loading
                                        ? $"     ⏳ 다음 출격까지 {craft.ReadyInGameMinutes:F0}분"
                                        : craft.Activity == AircraftActivity.Loitering
                                            ? "     ↻ 우드래그 재투하 · [X] 기지 복귀"
                                        : "     … 임무 중");

                        // 스쿠퍼는 선을 받으면 취소할 때까지 되풀이한다 — 어떻게 멈추는지가 화면에 있어야 한다.
                        if (craft.IsScooper && craft.HasOrderTarget)
                            GUILayout.Label($"     ↻ 반복 투하 중 {craft.Sorties}회 — [X] 긴급 이탈로 취소");
                    }
                }
            }

            // 목표 선택 진단. "왜 저기로 갔지?"를 숫자로 확인한다 —
            // 구역 밖 최근접과 실제로 고른 셀이 다르면 담당 구역 필터가 거른 것이다.
            // 유닛 정보 바로 아래에 둔다. 조작키 안내 뒤로 밀리면 접었을 때 안 보인다.
            // 조건이 안 맞아 통째로 건너뛰면 "안 돌아가는 코드를 기다리는" 상태가 된다.
            // 왜 안 나오는지도 화면에 적어 둔다.
            foreach (Unit selected in unitManager.Selected)
            {
                if (selected is not FireTruck { Lost: false } inspected) continue;

                GUILayout.Space(4f);

                Sim.FireGrid.TargetPick pick = inspected.LastPick;
                if (pick.candidatesTotal <= 0)
                {
                    GUILayout.Label("목표 후보 없음 (사거리·구역 안에 활성 화선 0)");
                    continue;
                }

                GUILayout.Label(
                    $"목표 ({pick.chosen.x},{pick.chosen.y}) {pick.chosenDistance:F1}셀");
                GUILayout.Label(
                    $"최근접 ({pick.nearestAnywhere.x},{pick.nearestAnywhere.y}) " +
                    $"{pick.nearestDistance:F1}셀");
                GUILayout.Label($"후보 구역내 {pick.candidatesInZone}/{pick.candidatesTotal}");

                // 진단의 사각지대를 막는 줄. 최근접은 '자격 있는 후보' 중에서만 재므로,
                // 자격 없는 안쪽 불이 더 가까우면 여기서만 보인다 — 그게 사용자가
                // 화면에서 보는 "가까운 불을 지나친다"다.
                if (pick.nearestFireDistance < pick.chosenDistance - 0.5f)
                    GUILayout.Label(
                        $"! 더 가까운 불 ({pick.nearestFire.x},{pick.nearestFire.y}) " +
                        $"{pick.nearestFireDistance:F1}셀 — 화선 밖이라 제외");
            }

            GUILayout.Space(6f);

            // 시점 세 값과 지금 그루 수. 조합을 바꿀 때마다 나무 비용이 크게
            // 달라지므로 같이 보여야 보면서 정할 수 있다.
            GUILayout.Label($"시점  {DescribeView()}  나무 {gridRenderer.Trees.DrawnTrees:N0}그루");

            // 추적 중이면 무엇을 따라가는지 한 줄로. 새 연출을 만들지 않고
            // 다른 상태 표시와 같은 라벨 방식을 쓴다.
            if (followTarget != null)
                GUILayout.Label($"▶ 추적 중 — {followTarget.Name} (화면을 밀면 풀린다)");

            if (treeBenchmark.Running) GUILayout.Label(treeBenchmark.Status);

            if (!showKeyHelp)
            {
                GUILayout.Label("[H] 조작키 보기");
                GUILayout.EndArea();
                return;
            }

            // 유닛 정보와 진단 줄은 스크롤 밖에 둔다. 안에 넣으면 조작키를 펼쳤을 때
            // 스크롤이 걸려 정작 계속 봐야 하는 줄이 위로 밀려 사라진다.
            hudScroll = GUILayout.BeginScrollView(hudScroll);

            GUILayout.Label("── 조작 ──");
            GUILayout.Label("좌클릭 선택(겹치면 순환) / 좌드래그 박스");
            GUILayout.Label("우클릭 빈땅 = 이동 (물 안 씀)");
            GUILayout.Label("우클릭 = 배치. 사거리 안 불은 자동 살수");
            GUILayout.Label(sprayAimMode
                ? "▶ 예방 살수 조준 — 좌클릭 연속, 우클릭 해제"
                : "[T] 예방 살수 조준 (Space 중에도 명령 가능)");
            GUILayout.Label("더블 우클릭 직선 이동");
            GUILayout.Label("[V] 급수(호스 연결) · 소화전 클릭 = 연결");
            // SEAT가 섞이면 살포가 우선이다. 실제 판정 순서와 같은 순서로 보여 준다.
            GUILayout.Label(unitManager.HasLineAircraftSelected
                ? "우드래그 ▶ 항공 살포 선 (SEAT·대형 공중급수기·스쿠퍼 선택 중)"
                : unitManager.HasCrewSelected
                    ? "우드래그 ▶ 방화선 (대원·불도저 선택 중)"
                    : "우드래그 ▶ 화면 이동");
            GUILayout.Label("헬기: 우클릭 목표 → 자동 왕복");
            GUILayout.Label("스쿠퍼: 우드래그 선 → 급수·투하 반복 (취소 [X])");
            GUILayout.Label("[Ctrl+A] 전체 선택  [X] 긴급 이탈");
            // 개발 키(G · B · K L · R · M · Ctrl+Shift+클릭 착화)는 릴리스 빌드에서 안 먹는다 — 안내도 같이 뺀다.
            if (DevToolsAvailable) GUILayout.Label("[G] 목표 선택 내역을 콘솔에");
            GUILayout.Label("[F] 나무 켜기/끄기");
            if (DevToolsAvailable) GUILayout.Label("[B] 나무 비용 자동 측정 (약 2분, 결과는 콘솔에)");
            GUILayout.Label(DevToolsAvailable
                ? "[- =] 시야각  [F5] 지형 과장  [K L] 유닛 속도"
                : "[- =] 시야각  [F5] 지형 과장");
            GUILayout.Label($"기울기 {CameraPitch:F0}도 · 회전 {cameraYaw:F0}도 · " +
                            $"시야각 {config.CameraFieldOfView:F0}도");
            GUILayout.Label("WASD / 가장자리 = 이동  ·  중버튼 좌우 드래그 / Q·E = 회전  ·  Home = 북쪽");
            GUILayout.Label(InWinter
                ? "휠 줌  Space 정지  1~4 배속  5 겨울 16배속  [Esc] 메뉴"
                : "휠 줌  Space 정지  1~4 배속  [Esc] 메뉴");

            // 플레이 조작과 측정·디버그를 나눈다. 섞어 두면 목록이 길어져
            // 정작 자주 쓰는 줄이 묻힌다.
            GUILayout.Space(6f);
            GUILayout.Label("── 측정 ──");
            GUILayout.Label($"점선 = {predictedFrontGameMinutes:F0}분 뒤 예상 도달선");
            GUILayout.Label("[Tab] 뷰 순환  [PgUp/PgDn] 레이어");
            if (DevToolsAvailable) GUILayout.Label("Ctrl+Shift+좌클릭 착화  [R] 리셋  [M] 측정 모드");

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }


        /// <summary>F: 연료 디버그 뷰 토글.</summary>
        private void HandleKeys()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null || GuidanceLocksInput) return;

            // Esc는 셸이 먼저 받는다 — 타이틀 · 일시정지 · 한 해 결과에서는 그것이 전부이고, 게임 중에는 살수 조준 해제가
            // 먼저, 그다음이 일시정지 메뉴다(HUD 문구 「우클릭/Esc 해제」와 맞는다).
            if (keyboard.escapeKey.wasPressedThisFrame && HandleEscape()) return;

            // 셸 화면이 떠 있으면 나머지 키(배속 · 패닝 · 개발 키)는 안 먹는다. 전에는 HandleKeys가 화면과 무관하게 돌아
            // 시작 화면 숫자칸에 소지금을 치다 1~4가 배속으로 읽혔고 R이 방화선을 지웠다.
            if (ShellBlocksGame) return;

            if (UsesFieldHud && keyboard.f3Key.wasPressedThisFrame) ToggleHudDebug();
            if (UsesFieldHud && keyboard.f4Key.wasPressedThisFrame)
                ShowShellToast($"지형 음영 {gridRenderer.CycleTerrainShadeLevel()}단계 (F4)");
            if (keyboard.tabKey.wasPressedThisFrame)
            {
                gridRenderer.CycleView();
                ApplyBackgroundColor();
                Debug.Log($"[뷰] {gridRenderer.ViewName}");
            }

            if (keyboard.pageUpKey.wasPressedThisFrame || keyboard.pageDownKey.wasPressedThisFrame)
            {
                gridRenderer.StepLayer(keyboard.pageDownKey.wasPressedThisFrame ? 1 : -1);
                ApplyBackgroundColor();
                Debug.Log($"[뷰] {gridRenderer.ViewName}");
            }

            // T = 예방 살수 조준. A는 좌측 패닝과 겹쳐서 조준 중 화면이 흘렀다.
            // 불을 끄는 건 우클릭 진화 임무가 담당하므로, 이 조준은 예방 살수용이다.
            if (!shopOpen && keyboard.tKey.wasPressedThisFrame) ToggleSprayAim();
            if (!shopOpen && !GuidanceLocksInput && keyboard.vKey.wasPressedThisFrame) ToggleSupplyConnect();
            if (!shopOpen && !GuidanceLocksInput && keyboard.nKey.wasPressedThisFrame && CrewSelection().Count > 0) ToggleCrewEntry();   // 건물 진입
            if (UsesFieldHud && keyboard.pKey.wasPressedThisFrame) BeginPrescribedBurnOrder();
            // C = 업그레이드 창(2026-12-12). 쓰이는 키(A B D E F G H I J K L M O P Q R S T U W X · 숫자 · F3~F5)와 안 겹치는 글자.
            if (UsesFieldHud && !GuidanceLocksInput && keyboard.cKey.wasPressedThisFrame) ToggleUpgradeWindow();
            if (hudOrder == HudOrder.PrescribedBurn) HandlePrescribedBurnToolKeys(keyboard);

            // (Esc의 살수 조준 해제는 위 HandleEscape로 옮겼다.)

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // ── 개발 키 — 릴리스 빌드에는 없다. 저장 대상 상태(지도 · 방화선)나 밸런스를 런타임에 깨뜨리기 때문이다.
            // M = 측정 모드. 바람 0 · 비화 끔 · 평지 · 단일 연료로 지형을 다시 만든다.
            if (keyboard.mKey.wasPressedThisFrame)
            {
                DisableAutosaveForDevKey("M 측정 모드");
                grid.SetMeasurementMode(!grid.MeasurementMode);
                unitManager = new UnitManager(grid, config, profile);
                gridRenderer.BindUnits(unitManager);
                gridRenderer.RebuildTerrain();
                measuring = false;
                simTime = 0f;
                nextMilestone = 0;

                Debug.Log(grid.MeasurementMode
                    ? "[측정모드] ON — 바람 0 · 비화 끔 · 평지 · 단일 연료. Ctrl+Shift+좌클릭으로 착화할 것."
                    : "[측정모드] OFF — 일반 지형으로 복귀.");
            }
#endif

            if (keyboard.homeKey.wasPressedThisFrame)
                RotateCamera(-cameraYaw);
            else
            {
                int turn = (keyboard.eKey.isPressed ? 1 : 0) - (keyboard.qKey.isPressed ? 1 : 0);
                if (turn != 0)
                    RotateCamera(turn * SimConfig.KeyboardYawDegreesPerSecond * Time.unscaledDeltaTime);
            }

            if (keyboard.minusKey.wasPressedThisFrame || keyboard.equalsKey.wasPressedThisFrame)
            {
                config.StepCameraFov(keyboard.equalsKey.wasPressedThisFrame ? 1f : -1f);
                ApplyCamera();
                Debug.Log($"[시점] {DescribeView()} · {DescribeFraming()}");
            }

            if (keyboard.f5Key.wasPressedThisFrame || keyboard.periodKey.wasPressedThisFrame ||
                keyboard.commaKey.wasPressedThisFrame)
            {
                float exaggeration = config.StepTerrainExaggeration(keyboard.commaKey.wasPressedThisFrame ? -1f : 1f);
                gridRenderer.RefreshExaggerationIfChanged();
                ApplyCamera();
                if (UsesFieldHud) ShowShellToast($"지형 과장 {exaggeration:F1}배 (F5)");
                Debug.Log($"[시점] {DescribeView()} · {DescribeFraming()}");
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // K L = 유닛 이동 속도 배율. 시점 손잡이와 달리 <b>시뮬 값</b>이라
            // 낮추면 진화·소실이 실제로 나빠진다. 눈으로 고르라고 열어 둔 것이다. (개발 키 — 릴리스 빌드에는 없다)
            if (keyboard.kKey.wasPressedThisFrame || keyboard.lKey.wasPressedThisFrame)
            {
                float scale = config.StepUnitSpeedScale(
                    keyboard.lKey.wasPressedThisFrame ? 1f : -1f);
                float effective = config.EffectiveUnitSpeedScale;

                Debug.Log($"[유닛 속도] 개발 키 {scale:F1}배 × 전역 {config.GlobalSpeedMultiplier:F2}배 = {effective:F2}배 — " +
                          $"소방차 {config.TruckSpeedCellsPerSecond * effective:F1}셀/초 " +
                          $"(게임 시속 {SpeedKmh(config.TruckSpeedCellsPerSecond * effective):F0}km) · " +
                          "밸런스가 함께 바뀐다");
            }
#endif

            if (keyboard.leftBracketKey.wasPressedThisFrame)
                Debug.Log($"[등고선] 간격 {gridRenderer.StepContourInterval(-1f):F0}m");
            if (keyboard.rightBracketKey.wasPressedThisFrame)
                Debug.Log($"[등고선] 간격 {gridRenderer.StepContourInterval(1f):F0}m");

            // 긴급 이탈. 자동 후퇴가 없으므로 이게 유일한 대피 수단이다.
            // Ctrl+A로 전체를 잡고 X를 누르면 전 유닛이 한 번에 빠진다.
            if (!shopOpen && keyboard.xKey.wasPressedThisFrame) RetreatSelection();

            if (!shopOpen && keyboard.aKey.wasPressedThisFrame && keyboard.ctrlKey.isPressed)
            {
                ClearStationCardOrders();
                unitManager.SelectAll();
                Debug.Log($"[명령] 전체 선택 — {unitManager.Selected.Count}개 유닛");
            }

            // B = 나무 비용 자동 측정. 정지 5곳 · 이동 · 화재 · 확대도 40 세 곳을
            // 차례로 돌며 각 구간마다 켠 값과 끈 값을 300프레임씩 잰다.
            // 측정 중에는 히스테리시스를 무시하고 강제로 켜고, 끝나면 되돌린다.
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // (개발 키 — 약 2분 조작을 막는 측정이라 릴리스 빌드에는 없다)
            if (keyboard.bKey.wasPressedThisFrame && !treeBenchmark.Running)
            {
                Debug.Log("[나무 측정] 시작 — 2분쯤 걸린다. 끝나면 표가 한 번에 찍힌다. " +
                          "그동안 조작은 막힌다.");
                treeBenchmark.Begin(this);
            }
#endif

            if (keyboard.hKey.wasPressedThisFrame) showKeyHelp = !showKeyHelp;

            // F = 나무 켜기/끄기. 끄면 지형 색만 남는다. 누를 때마다 직전 구간의
            // 프레임 평균과 그루 수를 Console에 찍는다 — 나무가 프레임을 얼마나
            // 먹는지는 재 봐야 알지 짐작할 것이 아니다.
            if (keyboard.fKey.wasPressedThisFrame)
            {
                LogTreeFrameCost(gridRenderer.Trees.Enabled ? "켬" : "끔");
                gridRenderer.Trees.Enabled = !gridRenderer.Trees.Enabled;
            }

            // 화면이 안 되면 로그로라도 확인할 수 있어야 한다. G를 누르면 선택된
            // 소방차의 목표 선택 내역을 Console에 찍는다.
            if (keyboard.gKey.wasPressedThisFrame) LogTargetPicks();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // R = 지형 재생성 + 방화선 전부 삭제. 개발 키 — 릴리스에서 누르면 저장 대상(방화선)이 날아간다.
            if (keyboard.rKey.wasPressedThisFrame)
            {
                DisableAutosaveForDevKey("R 리셋");
                ResetMap();
            }
#endif

            if (keyboard.spaceKey.wasPressedThisFrame)
            {
                if (SpeedLocked && !paused) Debug.Log("[배속] 일시정지 잠김");
                else
                {
                    paused = !paused;
                    Debug.Log(paused ? "[배속] 일시정지" : $"[배속] 재개 {CurrentTimeScale:F0}x");
                }
            }

            // 1~4는 어느 계절에서나 같은 배속이다. 5는 겨울 고속 재생 전용이다.
            HandleSpeedKey(keyboard.digit1Key, 0);
            HandleSpeedKey(keyboard.digit2Key, 1);
            HandleSpeedKey(keyboard.digit3Key, 2);
            HandleSpeedKey(keyboard.digit4Key, 3);
            HandleSpeedKey(keyboard.digit5Key, timeScaleOptions.Length);

            HandleKeyboardPan(keyboard);
        }

        private void HandleSpeedKey(UnityEngine.InputSystem.Controls.KeyControl key, int index)
        {
            if (key != null && key.wasPressedThisFrame) SelectPlaybackSpeed(index);
        }

        private void SelectPlaybackSpeed(int index)
        {
            bool winterOnly = index == timeScaleOptions.Length;
            if (winterOnly && !InWinter) return;
            if (winterOnly && WinterFastForwardBlocked) { ShowShellToast(WinterFastForwardBlockedText); return; }

            // 누른 것을 저장도 안 한다. 저장하면 유예가 끝나는 순간 플레이어가
            // 잊은 배속으로 튄다 — "원래 배속으로 돌아간다"에 어긋난다.
            if (SpeedLocked) { Debug.Log("[배속] 배속 잠김"); return; }

            if (!winterOnly) timeScaleIndex = index;
            winterFastForwardSelected = winterOnly;
            paused = false;
            Debug.Log($"[배속] {CurrentTimeScale:F0}x");
        }

        /// <summary>분석 모드에서는 카메라 배경도 설계도 색으로 바꾼다.</summary>
        private void ApplyBackgroundColor()
        {
            if (viewCamera == null || gridRenderer.Palette == null) return;

            viewCamera.backgroundColor = gridRenderer.AnalysisMode
                ? gridRenderer.Palette.BlueprintBackgroundColor
                : Color.Lerp(gridRenderer.Palette.SkyHazeColor, gridRenderer.Palette.WinterHazeColor, gridRenderer.WinterBlend);
        }

        /// <summary>
        /// 좌 = 선택(클릭/박스), 우 = 명령. 우드래그는 대원이 선택됐을 때만 방화선이고
        /// 그 외에는 화면 패닝이다. 중버튼 좌우 드래그는 선택 상태와 무관하게 회전.
        /// 착화는 디버그 기능이라 Ctrl+Shift+좌클릭으로 비켜 놨다.
        /// </summary>
        private void HandleMouse()
        {
            if (villageFacilityPlacement.HasValue) gridRenderer.VillageFacilityPreview = null;
            Mouse mouse = Mouse.current;
            if (mouse == null || viewCamera == null) return;

            if (ShellBlocksGame || (!ContinuousIncidentPlay && mission.Phase == MissionPhase.Report && !ManagingStations))
            {
                ResetMapPointer();
                return;
            }

            if (GuidanceLocksInput)
            {
                ResetMapPointer();
                HandleZoom(mouse);
                return;
            }

            Vector2 screen = mouse.position.ReadValue();
            Vector2 gui = new(screen.x, Screen.height - screen.y);
            if (UsesFieldHud ? BlocksFieldHudPointer(gui) : BlocksIncidentHudPointer(gui))
            {
                // 장비 카드 구역의 빈 곳을 누르면 명령 대기가 풀린다(옛 기지 패널과 같은 규칙) — 카드 · 체크박스를 누르면 그 클릭이 다시 대기를 건다.
                if (UsesFieldHud && !shopOpen && !messageArchiveOpen && UiCardZoneRect().Contains(UiFromScreen(gui)) && mouse.leftButton.wasPressedThisFrame)
                    stationCardOrderPending = false;
                ResetMapPointer();
                // 바 위여도 화면 끝 가장자리 안이면 지도는 밀린다. 클릭 · 휠 · 드래그는 여전히 지도로 안 샌다 —
                // 버튼을 누르고 있는 동안에는 스크롤하지 않는다(UI를 끌다 지도가 흐르지 않게).
                if (!mouse.leftButton.isPressed && !mouse.rightButton.isPressed && !mouse.middleButton.isPressed)
                    HandleEdgeScroll(mouse);
                return;
            }

            if (ManagingStations)
            {
                HandleStationMapMouse(mouse);
                return;
            }

            if (shopOpen || (!UsesFieldHud && ShowsShopButtons && ActiveShopButtonsRect().Contains(gui)))
            {
                ResetMapPointer();
                return;
            }
            if (TryStoredTruckList(out Rect list) && list.Contains(gui))
            {
                if (mouse.leftButton.wasPressedThisFrame) ClickStoredTruckList(list, gui);
                ResetMapPointer();
                return;
            }
            if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)
                storedTruckListStation = null;

            HandleZoom(mouse);
            HandleMiddleRotation(mouse);
            HandleEdgeScroll(mouse);

            hoveredScreenPosition = screen;

            bool onGround = TryGetGridPoint(screen, out Vector2 point);
            hasHoveredCell = onGround;
            if (onGround)
            {
                hoveredCell = ToCell(point);
                hasHoveredCell = grid.InBounds(hoveredCell.x, hoveredCell.y);
            }
            if (villageFacilityPlacement.HasValue)
            {
                HandleVillageFacilityPlacement(mouse, onGround, ToCell(point));
                return;
            }
            // 호스 연결 중 우클릭 = 취소(명령 안 함).
            if (hoseSupplyMode && mouse.rightButton.wasPressedThisFrame)
            {
                CancelHoseMode();
                return;
            }
            if (crewPickMode && mouse.rightButton.wasPressedThisFrame)
            {
                CancelCrewPick();
                return;
            }
            if (UsesFieldHud && hudOrder != HudOrder.None)
            {
                if (onGround) ApplyHudOrder(mouse, point, screen);
                else if (mouse.leftButton.wasReleasedThisFrame || mouse.rightButton.wasPressedThisFrame)
                {
                    if (hudOrder != HudOrder.PrescribedBurn || mouse.rightButton.wasPressedThisFrame)
                        hudOrder = HudOrder.None;
                    ResetMapPointer();
                }
                else if (hudOrder == HudOrder.PrescribedBurn) HidePrescribedBurnCursor();
                return;
            }

            Keyboard keyboard = Keyboard.current;
            bool shiftHeld = keyboard != null && keyboard.shiftKey.isPressed;

            // ── 조준 모드: 좌클릭은 오직 살수다. 선택·드래그를 통째로 막는다 ──
            if (sprayAimMode)
            {
                leftDragging = false;
                selectionScreenBox = null;

                if (onGround && mouse.leftButton.wasPressedThisFrame)
                {
                    Vector2Int cell = ToCell(point);
                    Debug.Log($"[명령] {unitManager.CommandSpray(grid, cell)}");
                    NotifyCommandIssued();
                    // 조준은 유지된다. 연속 살수를 하려고 A를 다시 누르지 않아도 된다.
                }

                if (mouse.rightButton.wasPressedThisFrame) sprayAimMode = false;
                return;
            }

            // ── 좌버튼: 선택 ──
            if (mouse.leftButton.wasPressedThisFrame)
            {
                // 개발용 착화 조합은 Shift 단독 선택을 가로채지 않는다.
                if (shiftHeld && keyboard.ctrlKey.isPressed && DevToolsAvailable)
                {
                    if (onGround) ForceIgnite(point);
                }
                else
                {
                    leftDragging = true;
                    leftDragAdditive = shiftHeld;
                    leftDragStart = point;
                    leftDragScreenStart = screen;
                }
            }
            else if (leftDragging && mouse.leftButton.wasReleasedThisFrame)
            {
                leftDragging = false;
                selectionScreenBox = null;

                if (Vector2.Distance(leftDragScreenStart, screen) < dragThresholdPixels)
                {
                    if (leftDragAdditive)
                    {
                        if (TrySelectUnitAtScreen(screen, additive: true))
                        {
                            KeepStationOrderAfterAdditiveSelection();
                            FollowSelection();
                        }
                        return;
                    }
                    if (stationCardOrderPending)
                    {
                        if (!onGround)
                        {
                            if (!TryGetStationMapHit(screen, gui, false, out FireStation targetStation)) return;
                            point = targetStation.Center;
                        }
                        ReportUnitOrder(OrderMapPoint(point, screen, gui, useRoads: true));
                        return;
                    }
                    ClearStationCardOrders();
                    if (onGround && TryHandleCrewClick(point)) return;   // 「건물 진입」 뒤 건물 클릭
                    if (pendingTransfer < 0 && TryHandleHoseClick(screen)) return;   // 소화전 · 급수 연결
                    if (UsesFieldHud && TryGetStationMapHit(screen, gui, includeCandidates: pendingTransfer >= 0,
                            out FireStation baseHit, out bool baseByLabel))
                    {
                        // 기지 사각형 안이어도 보이는 유닛이 클릭 반경 안에 있으면 유닛이 먼저다. 이름표는 항상 기지 패널이고,
                        // 기지로 보내는 중(pendingTransfer)에는 기지가 목적지라 유닛을 고르지 않는다.
                        if (pendingTransfer < 0 && !baseByLabel && TrySelectUnitAtScreen(screen))
                        {
                            FollowSelection();
                            return;
                        }
                        int index = StationId(baseHit);
                        if (pendingTransfer >= 0)
                        {
                            if (index > 0 || baseHit == unitManager.Station) TransferHudTruck(pendingTransfer, index);
                            else
                            {
                                AssignGarageSelection(baseHit);
                                stationNotice = shopMessage;
                            }
                        }
                        else OpenHudStation(index, focus: false);
                        return;
                    }
                    if (TryGetStationMapHit(screen, gui, includeCandidates: false, out FireStation station, out bool stationByLabel))
                    {
                        if (!stationByLabel && TrySelectUnitAtScreen(screen))
                        {
                            FollowSelection();
                            return;
                        }
                        storedTruckListStation = station;
                        SelectStoredTrucksKeepingEmpty(station, station == unitManager.Station ? 0 : profile.GarageIndexAt(station.Cell));
                        followTarget = null;
                        return;
                    }
                    if (!TrySelectUnitAtScreen(screen)) TryTestModeClick(screen);   // 테스트 모드 더블클릭 = 불 — 유닛 · 기지를 누른 클릭은 아니다
                }
                else if (!stationCardOrderPending || leftDragAdditive)
                {
                    if (!leftDragAdditive) ClearStationCardOrders();
                    SelectUnitsInScreenBox(leftDragScreenStart, screen, leftDragAdditive);
                    if (leftDragAdditive) KeepStationOrderAfterAdditiveSelection();
                }
                FollowSelection();
            }
            else if (leftDragging && (!stationCardOrderPending || leftDragAdditive))
            {
                selectionScreenBox = ScreenBox(leftDragScreenStart, screen);
            }

            if (!onGround)
            {
                if (!TryGetStationMapHit(screen, gui, false, out FireStation focusStation))
                {
                    if (mouse.rightButton.wasReleasedThisFrame)
                    {
                        rightDragging = false;
                        gridRenderer.FirebreakPreview = gridRenderer.RetardantPreview = null;
                        firebreakPlan = null;
                    }
                    return;
                }
                point = focusStation.Center;
            }

            // ── 우버튼: 명령, 또는 대원 미선택 시 패닝 ──
            if (mouse.rightButton.wasPressedThisFrame)
            {
                rightDragging = true;
                rightDragStart = point;
                rightDragScreenStart = screen;
                lastPanScreen = screen;

                // 누른 순간의 선택 상태로 고정한다. 드래그 도중 의도가 뒤집히지 않는 편이
                // 예측 가능하다.
                // SEAT가 섞여 있으면 살포가 우선이다. 항공기를 고른 채 드래그하는
                // 의도는 방화선일 수가 없다.
                rightDragSpraysAerial = unitManager.HasLineAircraftSelected;
                rightDragBuildsFirebreak = !rightDragSpraysAerial && unitManager.HasCrewSelected;
            }
            else if (rightDragging && mouse.rightButton.wasReleasedThisFrame)
            {
                rightDragging = false;
                gridRenderer.FirebreakPreview = null;
                gridRenderer.RetardantPreview = null;
                firebreakPlan = null;

                bool wasDrag = Vector2.Distance(rightDragScreenStart, screen) >= dragThresholdPixels;
                string message = null;

                if (!wasDrag)
                {
                    // 더블 우클릭이면 도로를 무시하고 직선으로 간다.
                    bool useRoads = Time.unscaledTime - lastRightClickTime > doubleClickSeconds;
                    lastRightClickTime = Time.unscaledTime;
                    message = OrderMapPoint(point, screen, gui, useRoads);
                }
                else if (rightDragSpraysAerial)
                {
                    stationCardOrderPending = false;
                    message = OrderFieldLine(HudOrder.AerialLine, rightDragStart, point);
                }
                else if (rightDragBuildsFirebreak)
                {
                    stationCardOrderPending = false;
                    message = OrderFieldLine(HudOrder.Firebreak, rightDragStart, point);
                }
                // 대원 미선택 상태의 우드래그는 패닝이었으므로 명령을 내리지 않는다.

                ReportUnitOrder(message);
            }
            else if (rightDragging)
            {
                if (rightDragSpraysAerial)
                {
                    gridRenderer.RetardantPreview =
                        Vector2.Distance(rightDragScreenStart, screen) < dragThresholdPixels
                            ? null
                            : LineCells(ToCell(rightDragStart), ToCell(point));
                }
                else if (rightDragBuildsFirebreak)
                {
                    gridRenderer.FirebreakPreview =
                        Vector2.Distance(rightDragScreenStart, screen) < dragThresholdPixels
                            ? null
                            : LineCells(ToCell(rightDragStart), ToCell(point));

                    UpdateFirebreakPlan(gridRenderer.FirebreakPreview);
                }
                else
                {
                    DragPan(screen);
                }
            }
        }

        private string OrderMapPoint(Vector2 point, Vector2 screen, Vector2 gui, bool useRoads)
        {
            bool fromStationCard = stationCardOrderPending || checkedStationUnits.Count != 0;
            stationCardOrderPending = false;
            if (checkedStationUnits.Count != 0)
                unitManager.SelectCheckedUnits(checkedStationUnits);

            // 사다리차를 찍었으면 뒤의 기지 · 건물 · 땅보다 먼저 — 물 대주기(2026-12-23).
            if (TryOrderSupply(screen, out string supplied)) return supplied;

            if ((unitManager.HasTruckSelected || HasSelectedStationAircraft()) &&
                TryGetStationMapHit(screen, gui, includeCandidates: false, out FireStation station))
            {
                if (station.IsAirStation) return ReturnSelectedAircraftTo(station);
                if (unitManager.HasTruckSelected) return ReturnSelectedTrucks(station);
                return "항공기는 소속 항공 기지에만 귀소할 수 있습니다.";
            }

            string message = OrderGroundPoint(ToCell(point), useRoads, point, ClickedHydrant(screen));   // 찍은 정확한 점(2026-12-14)
            if (!fromStationCard || !unitManager.HasLineAircraftSelected)
                return message;

            // 고정익 카드의 지점 명령은 기존 투하 경로에 클릭한 한 셀을 넘긴다.
            string aerial = OrderFieldLine(HudOrder.AerialLine, point, point);
            if (message == null) return aerial;
            return aerial == null ? message : $"{message} / {aerial}";
        }

        private void ResetMapPointer()
        {
            middleDragging = leftDragging = rightDragging = false;
            rightDragBuildsFirebreak = rightDragSpraysAerial = false;
            firebreakPlan = null;
            selectionScreenBox = null;
            gridRenderer.FirebreakPreview = null;
            gridRenderer.RetardantPreview = null;
            ClearPrescribedBurnGesture();
            hasHoveredCell = false;
        }

        private void HandleStationMapMouse(Mouse mouse)
        {
            Vector2 screen = mouse.position.ReadValue();
            Vector2 gui = new(screen.x, Screen.height - screen.y);
            if (mouse.rightButton.wasPressedThisFrame)
            {
                rightDragging = true;
                rightDragScreenStart = lastPanScreen = screen;
            }
            else if (mouse.rightButton.wasReleasedThisFrame)
            {
                if (rightDragging && Vector2.Distance(rightDragScreenStart, screen) < dragThresholdPixels)
                    CancelStationSelection();
                rightDragging = false;
            }

            if (ShopPanelRect(true).Contains(gui) || (ShowsShopButtons && ActiveShopButtonsRect().Contains(gui)))
            {
                middleDragging = leftDragging = false;
                lastPanScreen = screen;
                return;
            }

            HandleZoom(mouse);
            HandleMiddleRotation(mouse);
            HandleEdgeScroll(mouse);
            if (rightDragging && !mouse.rightButton.wasPressedThisFrame &&
                !ShopPanelRect(true).Contains(new Vector2(rightDragScreenStart.x, Screen.height - rightDragScreenStart.y)))
                DragPan(screen);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                leftDragging = true;
                leftDragScreenStart = screen;
            }
            else if (mouse.leftButton.wasReleasedThisFrame && leftDragging)
            {
                leftDragging = false;
                if (Vector2.Distance(leftDragScreenStart, screen) < dragThresholdPixels)
                    ClickStationMap(screen, gui);
            }
        }

        private void ClickStationMap(Vector2 screen, Vector2 gui)
        {
            if (TryPickUnitIcon(screen, trucksOnly: true, out Unit iconTruck))
            {
                for (int i = 0; i < unitManager.Trucks.Count; i++)
                    if (unitManager.Trucks[i] == iconTruck) { SelectStationTruck(i); return; }
            }
            int nearest = -1;
            float distance = StationTruckPickPixels * StationTruckPickPixels;
            for (int truck = 0; truck < unitManager.Trucks.Count; truck++)
            {
                FireTruck unit = unitManager.Trucks[truck];
                if (unit.Lost || unit.IsStored) continue;
                if (UnitIconsVisible && !TryUnitIconRect(unit, out _)) continue;
                if (!TryUnitScreenPoint(unit, out Vector2 point)) continue;
                float square = (screen - point).sqrMagnitude;
                if (square >= distance) continue;
                distance = square;
                nearest = truck;
            }
            if (nearest >= 0)
            {
                SelectStationTruck(nearest);
                return;
            }
            if (stationSelectedTruck < 0) return;

            if (!TryGetStationMapHit(screen, gui, includeCandidates: true, out FireStation target)) return;
            if (target == unitManager.Station) AssignStationSelection(0);
            else AssignGarageSelection(target);
        }

        private bool TryGetStationMapHit(Vector2 screen, Vector2 gui, bool includeCandidates, out FireStation target) =>
            TryGetStationMapHit(screen, gui, includeCandidates, out target, out _);

        /// <param name="viaLabel">이름표를 눌러 닿았으면 참, 건물 · 본부 사각형으로 닿았으면 거짓.</param>
        private bool TryGetStationMapHit(Vector2 screen, Vector2 gui, bool includeCandidates, out FireStation target, out bool viaLabel)
        {
            target = null;
            viaLabel = true;
            if (TryGetStationLabel(unitManager.Station, out Rect mainLabel, StoredStationLabelWidth) && mainLabel.Contains(gui))
            {
                target = unitManager.Station;
                return true;
            }
            IReadOnlyList<FireStation> sites = includeCandidates ? session.GarageSites : unitManager.Stations;
            int firstGarage = includeCandidates ? 0 : 1;
            for (int i = firstGarage; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                if (site == null) continue;
                float width = includeCandidates && profile.GarageIndexAt(site.Cell) == 0 ? 116f : StoredStationLabelWidth;
                if (!TryGetStationLabel(site, out Rect label, width) || !label.Contains(gui)) continue;
                target = site;
                return true;
            }
            if (UsesFieldHud && profile.HasAirStations)
            {
                foreach (FireStation site in session.AirSites)
                    if (profile.OwnsAirStation(site.AirStationId) &&
                        TryGetStationLabel(site, out Rect label, StoredStationLabelWidth) && label.Contains(gui))
                    {
                        target = site;
                        return true;
                    }
            }

            viaLabel = false;
            Ray ray = viewCamera.ScreenPointToRay(screen);
            for (int i = firstGarage; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                if (site == null || !gridRenderer.GarageBuildingContainsRay(site, ray)) continue;
                target = site;
                return true;
            }

            if (!TryGetGridPoint(screen, out Vector2 ground)) return false;
            Vector2Int cell = ToCell(ground);
            Vector2Int headquarters = cell - unitManager.Station.Cell;
            int half = gridRenderer.StationSquareCells / 2;
            if (Mathf.Abs(headquarters.x) <= half && Mathf.Abs(headquarters.y) <= half)
            {
                target = unitManager.Station;
                return true;
            }
            if (UsesFieldHud && profile.HasAirStations)
            {
                foreach (FireStation site in session.AirSites)
                    if (profile.OwnsAirStation(site.AirStationId) && site.AirFootprint.Contains(cell))
                    {
                        target = site;
                        return true;
                    }
            }
            for (int i = firstGarage; i < sites.Count; i++)
            {
                FireStation site = sites[i];
                if (site == null || (!site.GarageFootprint.Contains(cell) && cell != site.GarageCell)) continue;
                target = site;
                return true;
            }
            return false;
        }

        private string ReturnSelectedTrucks(FireStation station)
        {
            bool returned = false;
            bool others = false;
            string refusal = null;
            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is not FireTruck) { others |= !unit.Lost; continue; }
                if (unit is not FireTruck { Lost: false, StorageStation: not null } truck) continue;
                if (truck.StorageStation == station)
                {
                    returned |= ReturnHudTruck(truck, station);
                }
                else
                {
                    int home = profile.GarageIndexAt(truck.StorageStation.Cell);
                    refusal ??= $"{truck.Name}는 {StationName(home)} 소속입니다. 소속 기지만 들어갈 수 있습니다";
                }
            }
            if (refusal != null) ShowShellToast(refusal, error: true);
            else if (others) ShowShellToast("소방차만 기지로 돌아갑니다");
            return returned ? "소방서로 복귀" : null;
        }

        private void AssignGarageSelection(FireStation site)
        {
            int station = profile.GarageIndexAt(site.Cell);
            if (station > 0)
            {
                AssignStationSelection(station);
                return;
            }
            var sites = session.GarageSites;
            for (int i = 0; i < sites.Count; i++)
                if (sites[i].Cell == site.Cell)
                {
                    shopMessage = $"소방서 {i + 1}은 먼저 인수해야 배정할 수 있습니다.";
                    return;
                }
        }

        private void AssignStationSelection(int station) =>
            AssignStationTruck(stationSelectedTruck, station);

        private bool AssignStationTruck(int truck, int station)
        {
            TruckAssignmentResult result = session.AssignTruck(truck, station, allowDuringSeason: true);
            string name = StationTruckName(truck);
            string destination = StationName(station);
            shopMessage = result switch
            {
                TruckAssignmentResult.SameStation => $"{name}는 이미 {destination} 소속입니다",
                TruckAssignmentResult.Full => $"{destination}은 자리가 없습니다 ({profile.TrucksAtStation(station, config)}/{profile.GarageCapacity}대). 다른 소방서를 누르세요",
                TruckAssignmentResult.Assigned => $"{name} → {destination} ({ApplyTimingText})",
                _ => "소방차와 보유 기지를 선택해 주세요.",
            };
            return result == TruckAssignmentResult.Assigned;
        }

        /// <summary>중버튼을 누른 채 좌우로 끌면 현재 초점 주위를 회전한다.</summary>
        private void HandleMiddleRotation(Mouse mouse)
        {
            if (mouse.middleButton.wasPressedThisFrame)
            {
                middleDragging = true;
                lastRotationX = mouse.position.ReadValue().x;
            }
            else if (mouse.middleButton.wasReleasedThisFrame)
            {
                middleDragging = false;
            }
            else if (middleDragging)
            {
                float x = mouse.position.ReadValue().x;
                float degrees = (x - lastRotationX) * SimConfig.DragYawDegreesPerScreen /
                                Mathf.Max(1f, viewCamera.pixelWidth);
                lastRotationX = x;
                if (degrees != 0f) RotateCamera(degrees);
            }
        }

        private void RotateCamera(float degrees)
        {
            cameraYaw = Mathf.Repeat(cameraYaw + degrees, 360f);
            ApplyCamera();
        }

        /// <summary>
        /// 손으로 지도를 끄는 방식. 잡은 지점이 커서를 따라오도록 카메라를 반대로 민다.
        /// 원근이라 픽셀당 거리가 화면 위치마다 달라, 지면 교차로 푼다.
        /// </summary>
        private void DragPan(Vector2 screen)
        {
            // 원근에서는 픽셀 하나가 화면 위치에 따라 다른 거리를 뜻한다. 픽셀 수에
            // 상수를 곱하던 방식(직교의 orthographicSize)은 더 못 쓴다.
            // 잡은 지점과 지금 지점을 각각 지면에 떨궈 그 차이만큼 민다.
            if (!TryGetGroundPoint(lastPanScreen, out Vector2 from) ||
                !TryGetGroundPoint(screen, out Vector2 to))
            {
                lastPanScreen = screen;
                return;
            }

            lastPanScreen = screen;

            float cellSize = config.CellSizeMeters;
            Vector2 drift = from - to;
            MoveCamera(new Vector3(drift.x * cellSize, 0f, drift.y * cellSize));
        }

        /// <summary>마우스를 화면 가장자리에 대면 스크롤.</summary>
        private void HandleEdgeScroll(Mouse mouse)
        {
            float margin = config.EdgeScrollPixels;
            if (margin <= 0f || middleDragging || rightDragging || leftDragging) return;

            Vector2 screen = mouse.position.ReadValue();
            if (screen.x < 0f || screen.y < 0f ||
                screen.x > Screen.width || screen.y > Screen.height) return;   // 창 밖

            var direction = Vector2.zero;
            if (screen.x <= margin) direction.x = -1f;
            else if (screen.x >= Screen.width - margin) direction.x = 1f;
            if (screen.y <= margin) direction.y = -1f;
            else if (screen.y >= Screen.height - margin) direction.y = 1f;

            PanByDirection(direction);
        }

        /// <summary>WASD·방향키 스크롤.</summary>
        private void HandleKeyboardPan(Keyboard keyboard)
        {
            var direction = Vector2.zero;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) direction.x -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) direction.x += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) direction.y -= 1f;
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) direction.y += 1f;

            PanByDirection(direction);
        }

        /// <summary>
        /// 방향 스크롤. 속도를 지금 보고 있는 폭에 비례시켜서
        /// 확대 배율이 달라져도 "초당 화면 몇 개" 체감이 같게 만든다.
        /// </summary>
        private void PanByDirection(Vector2 direction)
        {
            if (direction.sqrMagnitude < 0.01f || viewCamera == null) return;

            // 일시정지 중에도 화면은 움직여야 하므로 unscaled를 쓴다.
            float worldPerSecond = zoomVisibleCells * config.CellSizeMeters *
                                  config.PanScreenHeightsPerSecond;
            Vector2 step = direction.normalized * worldPerSecond * Time.unscaledDeltaTime;
            MoveCamera(CameraHeading * new Vector3(step.x, 0f, step.y));
        }

        /// <summary>
        /// 따라갈 유닛을 잡는다. 여럿이면 화면 밖으로 가장 먼저 벗어날 것을 고른다 —
        /// 지금 화면 중심에서 가장 먼 유닛이다. 헬기가 빠르니 대개 헬기가 잡히고,
        /// 그게 쫓기 힘든 쪽이라 목적과도 맞는다.
        /// </summary>
        private void FollowSelection()
        {
            followTarget = null;

            float cellSize = config.CellSizeMeters;
            Vector2 centre = new(cameraFocus.x / cellSize, cameraFocus.z / cellSize);
            float worst = -1f;

            foreach (Unit unit in unitManager.Selected)
            {
                if (unit.Lost) continue;

                float distance = Vector2.Distance(unit.Position, centre);
                if (distance <= worst) continue;

                worst = distance;
                followTarget = unit;
            }
        }

        /// <summary>
        /// 따라가는 유닛 쪽으로 초점을 당긴다.
        ///
        /// 순간이동시키지 않고 남은 거리의 일정 비율씩 좁힌다. 그대로 붙이면
        /// 유닛이 셀 단위로 튈 때 화면이 같이 덜컥거린다.
        /// </summary>
        private void UpdateFollow()
        {
            if (followTarget == null) return;

            if (followTarget.Lost) { followTarget = null; return; }

            float cellSize = config.CellSizeMeters;
            Vector3 wanted = gridRenderer.transform.position +
                             new Vector3(followTarget.Position.x * cellSize, 0f,
                                         followTarget.Position.y * cellSize);

            float ease = 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime);
            cameraFocus = Vector3.Lerp(cameraFocus, wanted, ease);

            ClampCameraToMap();
            ApplyCamera();
        }

        private void MoveCamera(Vector3 offset)
        {
            // 화면을 직접 밀면 추적이 풀린다. 줌은 MoveCamera를 안 지나므로
            // 여기에 두면 "패닝만 푼다"가 저절로 성립한다.
            followTarget = null;
            cameraFocus += offset;
            ClampCameraToMap();
            ApplyCamera();
        }

        /// <summary>
        /// 휠 줌. 커서 아래 지점이 제자리에 남도록 카메라를 함께 옮긴다.
        /// 화면 중앙 기준으로만 줌하면 확대했을 때 가장자리로 갈 방법이 없다.
        /// </summary>
        private void HandleZoom(Mouse mouse)
        {
            if (gridRenderer != null) gridRenderer.GrassCursorScreen = mouse.position.ReadValue();   // 풀 미리 만들기 — 휠로 확대할 자리
            float scroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(scroll) < 0.01f || viewCamera == null) return;
            Vector2 screen = mouse.position.ReadValue();
            bool hit = TryGetGridPoint(screen, out Vector2 cell);
            float factor = scroll > 0f ? 1f - config.ZoomStepPerNotch : 1f + config.ZoomStepPerNotch;
            float next = Mathf.Clamp(zoomVisibleCells * factor, config.ZoomMinCellsVisible, config.ZoomMaxCellsVisible);
            if (next == zoomVisibleCells) return;

            zoomVisibleCells = next;
            ApplyCamera();
            if (!hit) return;

            float size = config.CellSizeMeters;
            Vector3 anchor = gridRenderer.transform.TransformPoint(new Vector3(cell.x * size,
                gridRenderer.SurfaceHeightAtGrid(cell.x, cell.y), cell.y * size));
            KeepZoomAnchor(screen, anchor);
        }

        // 확대 후 커서 광선이 기존 지표점을 지나려면 카메라는 그 지점에서 광선을
        // 거슬러 올라간 위치에 있어야 한다. 초점 지표와 발밑 안전선이 정하는 카메라
        // 높이까지 이 한 축에서 함께 푼다. 임의의 y=0 평면에는 맞추지 않는다.
        private void KeepZoomAnchor(Vector2 screen, Vector3 anchor)
        {
            Vector3 ray = viewCamera.ScreenPointToRay(screen).direction;
            if (ray.y >= -0.0001f) return;

            float pitch = CameraPitch;
            float height = FramingHeight(pitch);
            Vector3 setback = HorizontalSetback(height, pitch);
            Vector3 FocusAt(float cameraY)
            {
                Vector3 focus = anchor + ray * ((cameraY - anchor.y) / ray.y) - setback;
                focus.y = gridRenderer.transform.position.y;
                return focus;
            }
            float RequiredY(float y) => CameraPositionFor(FocusAt(y), height, setback).y;

            // 시작점에서는 카메라가 지표에 있어 안전선보다 낮다. 위쪽 끝은
            // 지도 고도에 관계없이 안전선보다 높은 첫 구간까지 늘린다.
            float low = anchor.y;
            float high = Mathf.Max(low + height, viewCamera.transform.position.y);
            while (high < RequiredY(high)) high += high - low;
            for (int i = 0; i < 24; i++)
            {
                float mid = (low + high) * 0.5f;
                if (mid < RequiredY(mid)) low = mid;
                else high = mid;
            }
            cameraFocus = FocusAt(high);
            ApplyCamera();
        }

        /// <summary>
        /// 초점이 격자 밖으로 나가지 않게 묶는다.
        ///
        /// 예전에는 "시야 사각형이 격자를 벗어나지 않게" 카메라 위치를 묶었다.
        /// 기울인 원근에서는 시야가 사각형이 아니라 사다리꼴이고, 화면 위쪽은
        /// 어차피 격자 너머 먼 곳을 본다 — 지평선 쪽을 격자 안에 가두는 것은
        /// 불가능하다. 그래서 "보고 있는 지점"만 격자 안에 있으면 되는 것으로 바꿨다.
        /// 가장자리에서 격자 밖 배경이 조금 보이는 것은 이 시점의 대가다.
        /// </summary>
        private void ClampCameraToMap()
        {
            float worldWidth = config.GridWidth * config.CellSizeMeters;
            float worldHeight = config.GridHeight * config.CellSizeMeters;
            Vector3 origin = gridRenderer != null ? gridRenderer.transform.position : Vector3.zero;

            cameraFocus.x = Mathf.Clamp(cameraFocus.x, origin.x, origin.x + worldWidth);
            cameraFocus.z = Mathf.Clamp(cameraFocus.z, origin.z, origin.z + worldHeight);
            cameraFocus.y = origin.y;
        }

        /// <summary>
        /// 고배속에서 명령을 내리면 1x로 떨어뜨린다.
        /// 확산과 유닛은 같은 틱으로 돌려야 하므로 유닛만 느리게 만들 수는 없다 —
        /// 그러면 배속마다 밸런스가 달라지고 측정값도 못 쓰게 된다. 시간 자체를 늦춘다.
        /// </summary>
        private void NotifyCommandIssued()
        {
            // <b>명령 네 종류가 여기를 지난다</b> — 화점 우클릭(CommandAt) ·
            // 살수 조준(CommandSpray) · 방화선(CommandFirebreak) ·
            // 항공 선(CommandAerialLine). <b>호출부는 두 곳</b>이다(2168 · 2253).
            //
            // <b>안 지나는 것 둘.</b> 긴급 이탈 [X]는 여기를 안 부른다 —
            // 대피는 명령이 아니라 반응이라는 뜻이지만, 그래서 [첫 명령] 로그의
            // 「첫 명령」에도 안 잡힌다. 선택(드래그·전체)도 안 지난다.
            //
            // <b>아무 일도 안 한 명령도 걸린다.</b> 호출부가 반환 문자열을 안 보고
            // 부르므로, 거부(「소방차를 선택해야 한다」)나 무효(이미 탑승 중 ·
            // 소실된 차)도 첫 명령 시각을 앞당긴다. [첫 명령]을 읽을 때 하한으로 볼 것.
            mission.NoteCommand();

            if (slowDownAboveScale <= 0f || paused) return;
            if (CurrentTimeScale < slowDownAboveScale) return;

            timeScaleIndex = 0;
            winterFastForwardSelected = false;
            Debug.Log($"[배속] 명령 입력 — {CurrentTimeScale:F0}x로 감속");
        }

        private void ForceIgnite(Vector2 point)
        {
            Vector2Int cell = ToCell(point);
            // 타이머는 첫 착화에서만 시작한다. 이후 추가 착화는 같은 측정 안에 포함된다.
            if (grid.TryIgnite(cell.x, cell.y) && !measuring) StartMeasuring();
        }

        /// <summary>
        /// N분 뒤 불이 닿을 것으로 보이는 선. 현재 확산 속도와 진행 방향으로 외삽한다.
        /// 정밀 예측이 아니라 "이쯤 온다"는 감을 주는 용도다 — 플레이어가 방화선을
        /// 어디에 그을지 판단하려면 기준선이 하나는 있어야 한다.
        /// </summary>
        private List<Vector2Int> BuildPredictedFront()
        {
            if (predictedFrontGameMinutes <= 0f || grid.BurningCount == 0) return null;

            // 국소 확산 속도(SpreadCellsPerSimSecond)로 외삽하면 30게임분에 3셀밖에
            // 안 나온다. 그건 화선 한 점의 순간 속도라 머리가 실제로 전진한 거리와 다르다.
            // 발화점에서 연소 무게중심까지의 거리를 경과 시간으로 나눈 값이 머리의 실속도다.
            float simSeconds = predictedFrontGameMinutes * 60f / config.FireTimeScale;
            float headSpeed = grid.HeadCellsPerSimSecond;
            float reach = headSpeed * simSeconds;
            if (reach < 2f) return null;

            // 무게중심에서 내밀면 선이 불에 붙는다. 무게중심은 몸통 한가운데이고
            // 머리는 이미 그보다 한참 앞에 나가 있기 때문이다.
            // 현재 머리 위치(발화점 + 최대 전진 거리)를 기준으로 삼는다.
            Vector2 heading = grid.SpreadDirection;
            Vector2 head = grid.FireOrigin + heading * grid.MaxDownwindCells;
            Vector2 centre = head + heading * reach;

            LogFrontPrediction(headSpeed, reach, head, centre);
            var across = new Vector2(-heading.y, heading.x);

            // 화선 폭만큼 그린다. 너무 짧으면 어디를 막아야 할지 안 보인다.
            float half = Mathf.Max(20f, grid.BreadthCells * 0.6f);

            var from = new Vector2Int(
                Mathf.Clamp(Mathf.FloorToInt(centre.x - across.x * half), 0, grid.Width - 1),
                Mathf.Clamp(Mathf.FloorToInt(centre.y - across.y * half), 0, grid.Height - 1));
            var to = new Vector2Int(
                Mathf.Clamp(Mathf.FloorToInt(centre.x + across.x * half), 0, grid.Width - 1),
                Mathf.Clamp(Mathf.FloorToInt(centre.y + across.y * half), 0, grid.Height - 1));

            List<Vector2Int> line = LineCells(from, to);
            RecordFrontPrediction(centre);
            return line;
        }

        private float lastFrontCalcLog = -99f;

        /// <summary>예측이 어떤 숫자에서 나왔는지 찍는다. 선이 이상할 때 원인을 좁히는 용도다.</summary>
        private void LogFrontPrediction(float headSpeed, float reach, Vector2 head, Vector2 centre)
        {
            if (!verifyPredictedFront) return;
            if (Time.unscaledTime - lastFrontCalcLog < 5f) return;
            lastFrontCalcLog = Time.unscaledTime;

            Debug.Log($"[도달선 계산] 머리속도 {headSpeed:F3}셀/시뮬초 " +
                      $"(국소 {grid.SpreadCellsPerSimSecond:F3}) · " +
                      $"현재 머리 ({head.x:F0},{head.y:F0}) 전진 {grid.MaxDownwindCells:F0}셀 · " +
                      $"{predictedFrontGameMinutes:F0}분 뒤 +{reach:F0}셀 " +
                      $"({reach * config.CellSizeMeters:F0}m) → ({centre.x:F0},{centre.y:F0})");
        }

        // 예측 검증용. (검증 시각, 그때 머리가 있을 것으로 본 위치)
        private readonly List<(float atGameMinute, Vector2 centre)> frontPredictions = new();
        private float lastFrontPredictionLog = -99f;

        /// <summary>
        /// 예상 도달선이 실제로 맞는지 스스로 확인한다.
        /// 지금 예측을 기록해 두었다가 그 시각이 오면 실제 연소 무게중심과 비교해 찍는다.
        /// 눈으로만 보면 "그럴듯한데 틀린" 선을 못 걸러낸다.
        /// </summary>
        private void RecordFrontPrediction(Vector2 centre)
        {
            if (!verifyPredictedFront) return;

            // 너무 자주 쌓으면 로그가 도배된다. 예측 주기의 3분의 1 간격으로만.
            float now = mission.ElapsedGameMinutes;
            if (now - lastFrontPredictionLog < predictedFrontGameMinutes / 3f) return;
            lastFrontPredictionLog = now;

            frontPredictions.Add((now + predictedFrontGameMinutes, centre));
        }

        /// <summary>기록해 둔 예측의 검증 시각이 지났으면 실제와 비교해 찍는다.</summary>
        private void DrainFrontPredictions()
        {
            if (!verifyPredictedFront || mission.Phase != MissionPhase.Active) return;

            float now = mission.ElapsedGameMinutes;

            for (int i = frontPredictions.Count - 1; i >= 0; i--)
            {
                if (now < frontPredictions[i].atGameMinute) continue;

                Vector2 predicted = frontPredictions[i].centre;
                Vector2 actual = grid.BurningCentroid;
                float error = Vector2.Distance(predicted, actual);

                Debug.Log($"[도달선 검증] {predictedFrontGameMinutes:F0}분 예측 " +
                          $"({predicted.x:F0},{predicted.y:F0}) vs 실제 " +
                          $"({actual.x:F0},{actual.y:F0}) — 오차 {error:F1}셀 " +
                          $"({error * config.CellSizeMeters:F0}m)");

                frontPredictions.RemoveAt(i);
            }
        }

        /// <summary>
        /// 화면 좌표 → 소수 격자 좌표. <b>지형 표면</b>과의 교차로 푼다.
        ///
        /// 예전에는 기준 지면(y=0) 평면 하나와 잘랐다. 탑다운 직교에서는 광선이
        /// 전부 수직이라 어느 높이에서 자르든 XZ가 같아서 그래도 맞았다.
        /// 기울인 원근에서는 광선이 비스듬해서, 산 위를 찍으면 평면 교차점이
        /// 실제로 찍힌 봉우리보다 훨씬 안쪽(카메라에서 먼 쪽)으로 밀린다.
        /// 고도차가 클수록 어긋나므로 반드시 지형 높이를 따라가며 풀어야 한다.
        ///
        /// 플레이어 입력이 격자 좌표로 바뀌는 곳은 전부 이 함수를 지난다 —
        /// 우클릭 명령·박스 선택·방화선 드래그·항공 살포 선·마우스 오버 정보.
        /// </summary>
        private bool TryGetGridPoint(Vector2 screenPosition, out Vector2 point)
        {
            point = Vector2.zero;
            if (viewCamera == null || gridRenderer == null) return false;

            return gridRenderer.TryRayToGridPoint(viewCamera.ScreenPointToRay(screenPosition),
                                                  out point);
        }

        /// <summary>
        /// 화면 좌표 → 기준 지면(y=0) 위의 격자 좌표. 지형 높이를 무시한다.
        ///
        /// 우드래그 패닝은 이 평면을 쓴다. 휠 줌은 실제 지표를 쓴다. 지형 표면으로 잡으면 커서 밑
        /// 고도가 바뀔 때마다 잡은 지점이 튀어 화면이 미끄러진다 — 손으로 지도를
        /// 끄는 느낌이 아니라 지형을 타고 흐르는 느낌이 된다.
        /// </summary>
        private bool TryGetGroundPoint(Vector2 screenPosition, out Vector2 point)
        {
            point = Vector2.zero;
            if (viewCamera == null || gridRenderer == null) return false;

            Ray ray = viewCamera.ScreenPointToRay(screenPosition);
            var plane = new Plane(Vector3.up, gridRenderer.transform.position);
            if (!plane.Raycast(ray, out float distance)) return false;

            return gridRenderer.TryWorldToGridPoint(ray.GetPoint(distance), out point);
        }

        private static Vector2Int ToCell(Vector2 point) =>
            new Vector2Int(Mathf.FloorToInt(point.x), Mathf.FloorToInt(point.y));

        /// <summary>두 셀을 잇는 직선 위의 셀 목록(브레젠험). 방화선 경로에 쓴다.</summary>
        private static List<Vector2Int> LineCells(Vector2Int from, Vector2Int to)
        {
            var cells = new List<Vector2Int>();
            int dx = Mathf.Abs(to.x - from.x);
            int dy = Mathf.Abs(to.y - from.y);
            int stepX = from.x < to.x ? 1 : -1;
            int stepY = from.y < to.y ? 1 : -1;
            int error = dx - dy;
            int x = from.x, y = from.y;

            while (true)
            {
                cells.Add(new Vector2Int(x, y));
                if (x == to.x && y == to.y) break;

                int doubled = error * 2;
                if (doubled > -dy) { error -= dy; x += stepX; }
                if (doubled < dx) { error += dx; y += stepY; }
            }

            return cells;
        }

#if UNITY_EDITOR
        /// <summary>씬 생성 전용. SerializedProperty를 거치지 않고 필드에 직접 대입한다.</summary>
        public void EditorWire(SimConfig simConfig, FireGridRenderer renderer, Camera cam,
                              ShopCatalog catalog)
        {
            config = simConfig;
            gridRenderer = renderer;
            viewCamera = cam;
            shopCatalog = catalog;
        }

        /// <summary>씬 생성 후 검증용.</summary>
        public bool IsFullyWired =>
            config != null && gridRenderer != null && viewCamera != null && shopCatalog != null;
#endif
    }
}
