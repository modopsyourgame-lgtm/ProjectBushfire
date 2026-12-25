using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 도시 화재 1단계(2026-12-12)의 값 — <b>전부 임시값</b>이다(M5에서 다시 정한다). 결정과 날짜는 docs/HANDOFF.md 4절, 표는 docs/CITY_FIRE.md.
    /// 벤치는 이 값을 안 읽는다 — 도시 지도와 건물 화재는 게임 세션(<c>GameSession</c>의 도시 화재 규칙)에서만 켜진다.
    /// <b>애셋 줄을 직접 넣었다</b> — 없으면 코드 초기값이 조용히 적용값이 된다(Validate Assets가 파일을 읽어 확인한다).
    /// </summary>
    public partial class SimConfig
    {
        [Header("도시 지도 (임시값 · 2026-12-12)")]
        [Tooltip("도심 반지름(셀). 지름 약 1.2km = 60셀.")]
        [SerializeField] private float cityDowntownRadiusCells = 30f;
        [Tooltip("도시(도심 + 주택가 · 상가) 반지름(셀). 지도 중심에서 약 1.4km = 70셀. 그 밖은 숲 규칙.")]
        [SerializeField] private float cityRadiusCells = 70f;
        [Tooltip("도시 바깥으로 땅을 평탄화에서 원래 고도로 되돌리는 폭(셀).")]
        [SerializeField] private float cityFlattenBlendCells = 20f;
        [Tooltip("격자 도로 간격(셀). 도로 폭 1셀 · 블록 안쪽은 간격 − 1셀.")]
        [SerializeField] private int cityBlockCells = 10;
        [Tooltip("도심 건물 한 채의 한 변(셀). 큰 건물 = 2×2셀(40m).")]
        [SerializeField] private int cityDowntownBuildingCells = 2;
        [Tooltip("도심 건물 중 고층의 비율(나머지는 낮은 건물).")]
        [Range(0f, 1f)] [SerializeField] private float cityDowntownHighFraction = .75f;
        [Tooltip("초고층 수. 도심 한가운데(아래 반지름 안)에만 둔다. 1단계에서는 불이 안 난다.")]
        [SerializeField] private int citySuperTallCount = 5;
        [Tooltip("초고층을 고르는 반지름(셀, 지도 중심 기준).")]
        [SerializeField] private float citySuperTallRadiusCells = 12f;
        [Tooltip("주택가 블록의 집 자리(2셀 간격)마다 집이 설 확률. 나머지는 마당(초지).")]
        [Range(0f, 1f)] [SerializeField] private float cityHouseChance = .6f;
        [Tooltip("주택가 건물 중 고층의 비율.")]
        [Range(0f, 1f)] [SerializeField] private float cityResidentialHighFraction = .08f;
        [Tooltip("주택가 블록이 통째로 공원(초지)일 확률.")]
        [Range(0f, 1f)] [SerializeField] private float cityParkBlockFraction = .12f;
        [Tooltip("도시 격자 도로를 따라 소화전을 두는 간격(셀).")]
        [SerializeField] private int cityHydrantSpacingCells = 8;
        [Tooltip("도시의 마당 · 공원 연료(초지).")]
        [SerializeField] private FuelType cityYardFuel;

        [Header("건물 화재 (임시값 · 2026-12-12)")]
        [Tooltip("불이 붙은 순간의 세기(0~100).")]
        [SerializeField] private float buildingFireStartIntensity = 5f;
        [Tooltip("타는 건물의 세기가 게임 1분에 오르는 양.")]
        [SerializeField] private float buildingFireGrowthPerGameMinute = 2f;
        [Tooltip("세기 100으로 이만큼(게임 분) 타면 무너진다.")]
        [SerializeField] private float buildingCollapseGameMinutes = 30f;
        [Tooltip("옆 건물로 번지는 거리 — 두 건물 가장자리 사이 빈 칸 수가 이 값 이하.")]
        [SerializeField] private int buildingSpreadRangeCells = 3;
        [Tooltip("세기 100 · 바람 무시일 때 번짐 거리 안 이웃 하나에 게임 1분에 번질 확률(세기에 비례 · 바람 배율). 임시 — " +
                 "처음 0.06은 이웃이 열 채 남짓이라 방치한 불 둘이 200게임분에 452채로 번져 0.004로 내렸다(2026-12-12).")]
        [Range(0f, 1f)] [SerializeField] private float buildingSpreadChancePerGameMinute = .004f;
        [Tooltip("바람이 향하는 쪽 이웃에 곱하는 최대 배율의 증가분(바람 정면 1 + 이 값, 맞바람 쪽은 줄어든다).")]
        [SerializeField] private float buildingSpreadWindBoost = 1.5f;
        [Header("불 빈도 · 소방차 거리 · 간격 (임시값 · 2026-12-17 · M5에서 재조정)")]
        [Tooltip("무작위 건물 불이 여름에 평균 이만큼(1배속 실제 초)마다 한 건 난다. 임시 — 평균 30게임분(= 1배속 225초)에서 20초로(2026-12-17 · 「쉴 새 없이 몰아치게」).")]
        [SerializeField] private float buildingFireSummerIntervalSeconds = 20f;
        [Tooltip("겨울에는 평균 이만큼(1배속 실제 초)마다(겨울에도 도시 불은 남는다). 임시 2026-12-17.")]
        [SerializeField] private float buildingFireWinterIntervalSeconds = 40f;
        [Tooltip("간격은 평균 × (1 ± 이 값) 안에서 고르게 뽑는다(0이면 늘 평균 · 1이면 거의 0초부터 평균의 두 배까지). 임시 2026-12-17.")]
        [Range(0f, 1f)] [SerializeField] private float buildingFireIntervalJitter = .25f;
        [Tooltip("동시 상한 — 무작위로 새로 나서(첫 불 포함) 아직 타는 건물만 센다. 이만큼이면 새 무작위 발화를 보류했다가 자리가 나면 낸다. 번져서 붙은 불은 세지도 막지도 않는다(2026-12-18). 임시 2026-12-17(12 → 8).")]
        [SerializeField] private int buildingFireMaxBurning = 8;
        [Tooltip("두 무작위 발화(첫 불 포함) 사이 최소 간격(1배속 실제 초). 보류됐던 발화가 풀릴 때도 이 간격을 지킨다. 임시 2026-12-17.")]
        [SerializeField] private float buildingFireMinGapSeconds = 8f;
        [Tooltip("어느 1분(1배속 실제 60초) 안에도 무작위 발화는 이 건수까지만. 임시 2026-12-17.")]
        [SerializeField] private int buildingFireMaxPerMinute = 3;
        [Tooltip("새 무작위 발화는 직전 이만큼(건)의 발화와 다른 블록(도로로 둘러싸인 구역)에서 고른다. 임시 2026-12-17.")]
        [SerializeField] private int buildingFireAvoidRecentBlocks = 3;
        [Tooltip("소방차가 땅(건물 아닌 곳)의 불에서 물을 뿌리기 시작하는 불까지의 거리(칸) — 15m = 0.75칸. 임시 2026-12-17.")]
        [SerializeField] private float cityTruckApproachFireCells = .75f;
        [Tooltip("소방차 길이(m) + 정차 여유(m) — 정차한 차끼리 이 거리(중심 사이)를 둔다. 임시 2026-12-17.")]
        [SerializeField] private float cityTruckLengthMeters = 9f;
        [SerializeField] private float cityTruckParkGapMeters = 2f;
        [Tooltip("연석에 선 소방차 중심이 도로 칸 가장자리에서 안쪽으로 들어가는 거리(칸). 임시 2026-12-17.")]
        [SerializeField] private float cityCurbInsetCells = .1f;
        [Tooltip("움직이는 소방차가 앞차(중심 사이 정차 간격)와 이만큼(칸) 안으로 다가오면 서서히 속도를 줄인다. 임시 2026-12-17.")]
        [SerializeField] private float cityTruckFollowBrakeCells = 2f;
        [Tooltip("맡은 불이 꺼진 소방차가 다음 불을 찾는 반경(미터 · 자기 위치 기준). 안에 타는 건물이 있으면 가장 가까운 불로 자동 이동하고, 없으면 기지로 복귀한다. 임시 2026-12-17 (150m).")]
        [SerializeField] private float cityTruckNextFireRadiusMeters = 150f;
        [Header("항공기 (2026-12-25 · claude/aircraft-check)")]
        [Tooltip("도시 위 항공기는 둘레에서 가장 높은 지붕보다 이만큼(m) 이상 위로 난다. 그림만 — 시뮬은 높이를 모른다. 임시.")]
        [SerializeField] private float airRoofClearanceMeters = 15f;
        [Tooltip("위에서 말하는 「둘레」의 반지름(m). 그림만. 임시.")]
        [SerializeField] private float airRoofLookMeters = 60f;
        [Tooltip("높은 건물에 다가갈 때 미리 오르는 비탈(높이 ÷ 거리). 작을수록 멀리서부터 천천히 오른다. 그림만. 임시.")]
        [SerializeField] private float airClimbSlope = .25f;
        [Tooltip("낮게 날 때(이착륙 · 물 푸기 · 수면 스치기) 건물 · 다리 · 나무 위로 두는 틈(m). 그림만. 임시.")]
        [SerializeField] private float airObstacleGapMeters = 3f;
        [Tooltip("맡은 불을 다 끈 헬기가 다음 불(건물 · 산불)을 찾는 반경(m · 끈 불 기준). 임시.")]
        [SerializeField] private float cityHeliNextFireRadiusMeters = 300f;
        [Tooltip("다음 불이 없는 헬기가 헬기장으로 돌아가기 전에 떠서 기다리는 시간(초 · 1배속 실제 시간). 임시.")]
        [SerializeField] private float cityHeliHomeWaitSeconds = 5f;
        [Tooltip("항공 물 효과 배율(2026-12-26) — 항공기가 타는 산불 칸에 주는 물에만 곱한다(탱크 용량 · 건물 불 · 수분은 그대로). 임시.")]
        [SerializeField] private float lightHeliFireWaterMultiplier = 6.5f;
        [SerializeField] private float mediumHeliFireWaterMultiplier = 4f;
        [SerializeField] private float latFireWaterMultiplier = 14.5f;
        [SerializeField] private float scooperFireWaterMultiplier = 10f;
        [Tooltip("중형 헬기 투하 한 번이 낮은 건물 불 세기를 내리는 양(다른 기종은 aerialBuildingDropReduction). 임시.")]
        [SerializeField] private float mediumHeliBuildingDropReduction = 50f;
        [Tooltip("산불 투하 글씨(「12칸 꺼짐」)가 떠 있는 시간(실제 초). 임시.")]
        [SerializeField] private float airDropTextSeconds = 2f;
        /// <summary>이 기종이 타는 산불 칸에 주는 물에 곱하는 배율. 물을 안 싣는 SEAT는 1.</summary>
        public float AirFireWaterMultiplier(Units.AircraftKind kind) => Mathf.Max(0f, kind switch
        {
            Units.AircraftKind.LightHeli => lightHeliFireWaterMultiplier,
            Units.AircraftKind.MediumHeli => mediumHeliFireWaterMultiplier,
            Units.AircraftKind.Lat => latFireWaterMultiplier,
            Units.AircraftKind.Scooper => scooperFireWaterMultiplier,
            _ => 1f,
        });
        /// <summary>이 기종의 투하 한 번이 낮은 건물 불 세기를 내리는 양.</summary>
        public float AirBuildingDropReduction(Units.AircraftKind kind) =>
            kind == Units.AircraftKind.MediumHeli ? Mathf.Max(0f, mediumHeliBuildingDropReduction) : AerialBuildingDropReduction;
        public float AirDropTextSeconds => Mathf.Max(0f, airDropTextSeconds);
        public float AirRoofClearanceMeters => Mathf.Max(0f, airRoofClearanceMeters);
        public float AirRoofLookMeters => Mathf.Max(0f, airRoofLookMeters);
        public float AirClimbSlope => Mathf.Clamp(airClimbSlope, .05f, 1f);
        public float AirObstacleGapMeters => Mathf.Max(0f, airObstacleGapMeters);
        /// <summary>칸.</summary>
        public float CityHeliNextFireRadiusCells => Mathf.Max(0f, cityHeliNextFireRadiusMeters) / CellSizeMeters;
        /// <summary>시뮬 초(1배속 실제 초 × 재생 속도).</summary>
        public float CityHeliHomeWaitSimSeconds => Mathf.Max(0f, cityHeliHomeWaitSeconds) * PlaybackRate;

        [Header("건물 불 시작")]
        [Tooltip("새 게임의 첫 건물 불이 붙는 게임 분(튜토리얼이 이 불로 시작한다).")]
        [SerializeField] private float firstBuildingFireGameMinutes = 2f;
        [Tooltip("새 게임의 첫 건물 불을 고르는 거리(본부에서 셀) — 가깝고 낮은 건물.")]
        [SerializeField] private float firstBuildingFireMinCells = 12f;
        [SerializeField] private float firstBuildingFireMaxCells = 30f;
        [Tooltip("이 세기 이상인 건물은 바로 붙은 초지 · 관목 칸에 불을 옮길 수 있다(산불 조건과 무관 · 겨울 제외).")]
        [SerializeField] private float buildingVegetationIgniteIntensity = 80f;
        [Tooltip("그런 건물 하나가 게임 1분에 둘레 초지 · 관목 한 칸에 불을 놓을 확률(임시 · 처음 0.05에서 0.02로 내림 2026-12-12).")]
        [Range(0f, 1f)] [SerializeField] private float buildingVegetationIgniteChancePerGameMinute = .02f;
        [Tooltip("건물 불이 옮겨 붙을 수 있는 연료(초지 · 관목).")]
        [SerializeField] private FuelType[] buildingIgnitesFuels = new FuelType[0];
        [Tooltip("소방차 한 대가 사거리 안 건물에 물을 뿌릴 때 게임 1분에 내리는 세기(기본 유량 기준 — 살수 강화 · 훈련 배율이 곱해진다).")]
        [SerializeField] private float truckBuildingSuppressionPerGameMinute = 6f;
        [Tooltip("높이 등급이 High이지만 고층(highRiseMinMeters)보다 낮은 건물(주상복합 4층 · 14m 등)에 대한 살수 효과 배율. 고층은 이 값 대신 「소방력」 규칙을 쓴다(2026-12-23). 옛 이름 highRiseSuppressionFactor.")]
        [UnityEngine.Serialization.FormerlySerializedAs("highRiseSuppressionFactor")]
        [Range(0f, 1f)] [SerializeField] private float midRiseSuppressionFactor = .5f;
        [Tooltip("헬기 · 항공기 투하가 건물 세기를 한 번에 내리는 양(고층 배율이 곱해진다).")]
        [SerializeField] private float aerialBuildingDropReduction = 25f;
        [Tooltip("정차한 차가 이 거리(m) 안의 비어 있는 소화전에 자동으로 호스를 댄다(2026-12-23 사람 결정).")]
        [SerializeField] private float hydrantConnectMeters = 30f;
        [Tooltip("소화전 급수 속도(L / 시뮬 1초). 기지 · 급수 지점은 그대로. 임시값(2026-12-23 사람 결정 · 처음 150 → 600).")]
        [SerializeField] private float hydrantRefillPerSecond = 600f;
        [Tooltip("소화전 하나에 동시에 호스를 댈 수 있는 차 수(가는 중 포함 · 2026-12-23 사람 결정 3). 임시.")]
        [SerializeField] private int hydrantTruckLimit = 3;
        public int HydrantTruckLimit => Mathf.Max(1, hydrantTruckLimit);
        [Tooltip("끈 건물 한 채의 점수.")]
        [SerializeField] private float buildingExtinguishPoints = 255f;
        [Tooltip("무너진 건물 한 채의 감점.")]
        [SerializeField] private float buildingCollapsePenalty = 500f;

        [Header("도시 화재 후속 (임시값 · 2026-12-14)")]
        [Tooltip("물을 싣는 장비를 고르면 그 장비 반경 이만큼(셀) 안의 물 공급원만 크게 보인다.")]
        [SerializeField] private float waterSourceShowRadiusCells = 30f;
        [Tooltip("상자 건물 높이(m) — 낮음 · 고층 · 초고층 · 무너진 잔해. 지형 과장(F5)과 무관한 실제 높이.")]
        [SerializeField] private float buildingBoxHeightLowMeters = 8f;
        [SerializeField] private float buildingBoxHeightHighMeters = 40f;
        [SerializeField] private float buildingBoxHeightSuperTallMeters = 120f;
        [SerializeField] private float buildingRubbleHeightMeters = 2f;

        [Header("도시 조작 (임시값 · 2026-12-14)")]
        [Tooltip("표시 애니메이션(불꽃 · 연기 · 마을 차와 사람 · 눈 …)이 배속을 따라 빨라지는 상한 배율. 일시정지면 0(다 멈춘다).")]
        [SerializeField] private float visualAnimationMaxRate = 4f;
        [Tooltip("도시 지도(게임) 소방차 물줄기 사거리(칸) — 1.25칸 = 25m(임시 · 2026-12-17에 2칸 = 40m에서 줄였다). 숲 지도(벤치)는 sprayRangeCells 그대로.")]
        [SerializeField] private float citySprayRangeCells = 1.25f;
        [Tooltip("도시 지도 확산 억제 · 예방 살수 사거리(칸) — indirectRangeCells(15)를 같은 비율(×0.2)로.")]
        [SerializeField] private float cityIndirectRangeCells = 3f;
        [Tooltip("도시 지도의 지상 장비가 서 있다가 최고 속도까지 오르는 데 걸리는 시뮬 초(가속). 감속은 그 두 배로 빠르다.")]
        [SerializeField] private float vehicleAccelSeconds = .3f;
        [Tooltip("모퉁이를 둥글리는 반지름(칸) — 칸 중심을 잇는 꺾은선 대신 이 반지름의 곡선으로 돈다.")]
        [SerializeField] private float vehicleCornerRadiusCells = .45f;
        [Tooltip("90도 모퉁이를 도는 속도(최고 속도에 대한 비율). 더 무른 모퉁이는 1에 가깝게.")]
        [SerializeField] private float vehicleCornerSpeedFraction = .55f;
        [Tooltip("도시 지도에서 차량을 도로 가운데서 오른쪽으로 미는 양(칸 · 그리기만). 숲 지도는 옛 왼쪽 차선 그대로.")]
        [SerializeField] private float cityLaneOffsetCells = .25f;
        [Tooltip("도시 지도에서 소화전 급수로 읽는 클릭 반경(칸) — 표시(작은 파란 점)를 찍어야 급수. 그 밖은 정확한 지점 이동.")]
        [SerializeField] private float cityHydrantClickRadiusCells = .75f;
        [Tooltip("(2026-12-17부터 안 쓴다 — 정차 간격은 cityTruckLengthMeters + cityTruckParkGapMeters. 애셋 직렬화가 흔들리지 않게 필드만 남겼다.)")]
        [SerializeField] private float buildingStandSpacingCells = 1f;

        [Header("풀 미리 만들기 (임시값 · 2026-12-20 성능 작업)")]
        [Tooltip("화면 가운데 · 커서 아래 지표에서 이 반경(m) 안의 풀 묶음을 그리기 전에 배경에서 만들어 둔다 — 한 번에 확 확대해도 그 프레임에 계산이 안 몰린다. 그림은 같다(같은 함수 · 같은 자리). 0이면 끔.")]
        [SerializeField] private float grassPrefetchMeters = 600f;
        [Tooltip("배경에서 끝난 풀 묶음을 그릴 묶음으로 붙이는 데 한 프레임에 쓰는 시간 상한(ms). 남은 것은 다음 프레임(지금 그려야 하는 묶음은 상한과 상관없이 바로).")]
        [SerializeField] private float grassAttachBudgetMs = 1.5f;

        [Header("사다리차 · 초고층 화재 (임시값 · 2026-12-20 · M5에서 재조정)")]
        [Tooltip("사다리차 물탱크(L) — 물탱크 증설 강화는 일반 소방차처럼 더한다. 분사량은 일반 소방차와 같다. 임시.")]
        [SerializeField] private float ladderWaterCapacity = 2000f;
        [Tooltip("멈춘 뒤 받침다리를 내리고 사다리를 펴는 시간(1배속 실제 초). 그동안 못 움직이고 못 쏜다. 임시.")]
        [SerializeField] private float ladderDeploySeconds = 10f;
        [Tooltip("사다리를 접고 받침다리를 올리는 시간(1배속 실제 초) — 다 편 상태에서. 펴는 도중이면 편 만큼만. 임시.")]
        [SerializeField] private float ladderStowSeconds = 6f;
        [Tooltip("사다리차 몸 길이(m) — 겹침 · 정차 간격(정차 여유 cityTruckParkGapMeters는 같다). 모델 길이 11m. 임시.")]
        [SerializeField] private float ladderTruckLengthMeters = 11f;

        // 급수차(2026-12-23 · claude/supply-click) — 불에 안 쏘고 물만 대준다. 전부 임시값.
        [SerializeField] private float waterTenderCapacity = 12000f;
        [SerializeField] private float waterTenderLengthMeters = 10f;
        [Tooltip("멈춘 급수차에서 이 거리(차 중심 · m) 안에서 쏘는 차에 호스를 잇는다.")]
        [SerializeField] private float tenderHoseMeters = 30f;
        [Tooltip("급수차 한 대가 한 번에 잇는 차 수(사다리차 포함).")]
        [SerializeField] private int tenderHoseCount = 3;
        [Tooltip("급수차가 일반 소방차 한 대에 대주는 최대 속도(L/시뮬초).")]
        [SerializeField] private float tenderLitresPerSecond = 600f;
        [Tooltip("사다리 끝이 불 자리에서 이만큼(m) 떨어져 멈춘다 — 나머지는 물줄기가 포물선으로 메운다(2026-12-23 사람 결정 약 8m). 임시.")]
        [SerializeField] private float ladderTipStandoffMeters = 8f;
        [Tooltip("설정의 테스트 모드에서 건물을 왼쪽 더블클릭해 낸 불의 세기(2026-12-23 사람 결정 30).")]
        [SerializeField] private float testFireIntensity = 30f;
        public float TestFireIntensity => Mathf.Clamp(testFireIntensity, 1f, 100f);
        public float LadderTipStandoffMeters => Mathf.Max(0f, ladderTipStandoffMeters);
        [Tooltip("사다리차는 건물 벽에서 수평 이 거리(m) 안의 정차 자리를 먼저 고른다. 임시.")]
        [SerializeField] private float ladderPreferWallMeters = 10f;
        [Tooltip("사다리차를 1대 이상 보유하면 새 무작위 건물 불 가운데 이 비율이 고층 건물에서 난다. 임시.")]
        [UnityEngine.Serialization.FormerlySerializedAs("superTallFireChance")]
        [Range(0f, 1f)] [SerializeField] private float highRiseFireChance = .1f;
        [Tooltip("사다리차를 보유한 뒤 이만큼(1배속 실제 초) 고층 불이 없었으면 다음 새 불은 고층 불(2026-12-23 사람 결정 「4분」).")]
        [SerializeField] private float highRiseFireMaxGapSeconds = 240f;
        [Tooltip("고층 불이 나는 층(포함 · 무작위 · 그 건물에 있는 층까지). 임시.")]
        [UnityEngine.Serialization.FormerlySerializedAs("superTallFireMinFloor")]
        [SerializeField] private int highRiseFireMinFloor = 5;
        [UnityEngine.Serialization.FormerlySerializedAs("superTallFireMaxFloor")]
        [SerializeField] private int highRiseFireMaxFloor = 10;
        [Tooltip("불 자리 높이를 정하는 층 높이(m) — 불 자리 높이 = (층 − 1) × 이 값 + 이 값의 반. 일반 건물 불은 1층(1.5m)이라 지금과 같다. 임시.")]
        [SerializeField] private float buildingFireFloorMeters = 3f;
        [Tooltip("고층 불을 끈 건물 한 채의 점수 배율(일반 건물 불 점수 × 이 값). 임시.")]
        [UnityEngine.Serialization.FormerlySerializedAs("superTallExtinguishMultiplier")]
        [SerializeField] private float highRiseExtinguishMultiplier = 2f;

        [Tooltip("물 대주기(2026-12-21 · 사람 결정 · 임시) — 사다리를 편 채 쏘는 사다리차에 이 거리(m) 안에 정차한 일반 소방차가 물을 대준다(사다리차 분사량만큼). 일반 소방차를 초고층 불로 보내면 사다리차 이 거리 안 정차 자리로 간다.")]
        [SerializeField] private float ladderSupplyRangeMeters = 30f;

        [Header("고층 화재 — 소방력 (사람 결정 2026-12-23 · 임시 · M5에서 재조정)")]
        [Tooltip("이 높이(m · 화면에 그려지는 건물 높이) 이상이면 고층 건물 — 불 세기가 「소방력」으로만 변한다. 주차 타워 제외. 임시.")]
        [SerializeField] private float highRiseMinMeters = 24f;
        [Tooltip("고층 불에 쏘는 사다리차 1대의 소방력(일반 소방차 1대 = 1 · 2026-12-23 사람 결정 5). 3 이상이면 줄어든다. 물이 모자라면 받은 물 비율만큼. 임시.")]
        [SerializeField] private float highRiseLadderPower = 5f;
        [Tooltip("사다리차가 고층 건물에 뿌리는 물(L/초)은 일반 소방차의 이 배수(2026-12-23 claude/railway 사람 결정 2 · 전에는 5). 낮은 건물은 물 · 끄는 양 모두 1대분. 임시.")]
        [SerializeField] private float ladderSprayMultiplier = 2f;
        public float LadderSprayMultiplier => Mathf.Max(1f, ladderSprayMultiplier);
        [Tooltip("소방력이 3(줄어드는 기준)일 때 고층 불 세기가 게임 1분에 줄어드는 양(옛 규칙에서 사다리차 1대가 끄던 속도 = 살수 6 × 고층 0.5 − 자람 2). 더 크면 소방력에 비례. 임시.")]
        [SerializeField] private float highRiseDecayPerGameMinute = 1f;

        [Header("도시 생성기 v2 (임시값 · 2026-12-14)")]
        [Tooltip("v2 도심 반지름(셀) — 초고층 · 오피스 · 주상복합. 도시 반지름은 cityRadiusCells − 2(순환도로)까지.")]
        [SerializeField] private float cityV2DowntownRadiusCells = 22f;
        [Tooltip("남북 보조도로 간격(셀 · 블록의 긴 변) — 이 사이에서 무작위(블록 크기가 들쭉날쭉해지게). 도심은 아래 간격.")]
        [SerializeField] private int cityV2CollectorSpacingMin = 8;
        [SerializeField] private int cityV2CollectorSpacingMax = 13;
        [Tooltip("동서 보조도로 간격(셀 · 블록의 짧은 변) — 길 양쪽 한 줄씩 집이 서고 가운데가 뒷마당이 되는 깊이. 도심은 아래 간격.")]
        [SerializeField] private int cityV2StreetSpacingMin = 5;
        [SerializeField] private int cityV2StreetSpacingMax = 7;
        [SerializeField] private int cityV2DowntownSpacingMin = 6;
        [SerializeField] private int cityV2DowntownSpacingMax = 8;
        [Tooltip("한 변이 이만큼(셀) 이상인 블록 가운데로 골목을 낸다.")]
        [SerializeField] private int cityV2AlleyMinBlockCells = 12;
        [Tooltip("주택가 블록이 공원 · 운동장일 확률.")]
        [Range(0f, 1f)] [SerializeField] private float cityV2ParkBlockFraction = .08f;
        [Tooltip("주택가 블록이 아파트 단지일 확률.")]
        [Range(0f, 1f)] [SerializeField] private float cityV2ApartmentBlockFraction = .16f;
        [Tooltip("주택가에서 집 하나 뒤에 마당(빈 대지)을 남길 확률.")]
        [Range(0f, 1f)] [SerializeField] private float cityV2HouseGapChance = .3f;
        [Tooltip("초고층 수와 고르는 반지름(셀, 지도 중심 기준).")]
        [SerializeField] private int cityV2SuperTallCount = 6;
        [SerializeField] private float cityV2SuperTallRadiusCells = 10f;
        [Tooltip("공업 지대 — 강에서 이만큼(셀) 안 · 도시 바깥쪽.")]
        [SerializeField] private int cityV2IndustrialRiverCells = 14;
        [Tooltip("차고형 소방서 후보 수(6~8).")]
        [SerializeField] private int cityV2GarageCount = 8;
        [Tooltip("후보를 다 사면 어느 건물에서든 가장 가까운 소방서(본부 · 차고)까지 도로 거리(셀)가 이 안이다(검사 ④의 기준 · 가정 — 50칸 = 1km).")]
        [SerializeField] private int cityV2GarageMaxRoadCells = 50;
        [Tooltip("소화전 간격(셀 · 도로를 따라) — v1의 8칸을 늘려 개수를 줄였다.")]
        [SerializeField] private int cityV2HydrantSpacingCells = 16;
        [Tooltip("어느 건물에서든 이만큼(셀) 안에 소화전이 하나는 있게 모자란 곳에 더한다.")]
        [SerializeField] private float cityV2HydrantCoverCells = 10f;

        [Header("도시 생성기 v3 — 블록 채우기 (임시값 · 2026-12-17)")]
        [Tooltip("블록 깊이(길과 길 사이)의 최대 칸 수 — 길가 양쪽에서 각각 2칸(앞 · 뒤 건물) + 가운데 1칸(뒷마당). 동서 보조도로 간격은 이 값 + 1을 넘지 않고, 길에서 3칸보다 먼 칸이 생기는 블록은 골목으로 가른다.")]
        [SerializeField] private int cityV3MaxBlockDepthCells = 5;
        [Tooltip("남는 빈 땅(어느 건물에서도 한 칸 넘게 떨어진 칸)이 이만큼(칸) 이상 이어지면 소공원으로 채운다.")]
        [SerializeField] private int cityV3PocketParkMinCells = 6;
        [Tooltip("남는 빈 땅이 이만큼(칸) 이상 이어지면 주차장(도심 · 상가 · 아파트 · 공업), 그보다 작으면 광장(포장 + 가로수).")]
        [SerializeField] private int cityV3ParkingMinCells = 3;

        public int CityV3MaxBlockDepthCells => Mathf.Clamp(cityV3MaxBlockDepthCells, 3, 8);
        public int CityV3PocketParkMinCells => Mathf.Max(2, cityV3PocketParkMinCells);
        public int CityV3ParkingMinCells => Mathf.Clamp(cityV3ParkingMinCells, 1, CityV3PocketParkMinCells);

        // ── 도시 생성기 v4 — 실제 미국 도시(스포캔 · OpenStreetMap) 조각 넷 이어붙이기(2026-12-18 · 전부 임시 · M5에서 다시) ──
        [Header("도시 생성기 v4 — OSM 조각 이어붙이기(임시 2026-12-18)")]
        [Tooltip("두 열 사이 세로 이음매의 강 폭(칸). 이음매 = 왼쪽 둑길 1칸 + 강 + 오른쪽 둑길 1칸. ① 동쪽으로 나온 강이 이 띠를 따라 남쪽 게임 강으로 간다.")]
        [SerializeField] private int osmRiverSeamWaterCells = 5;
        [Tooltip("가로 이음매에서 끊긴 길을 반대쪽 길 끝과 이을 최대 어긋남(칸). 넘으면 이음매를 따라 가장 가까운 길 끝과 잇는다.")]
        [SerializeField] private int osmSeamLinkMaxCells = 8;
        [Tooltip("세로 이음매(강)를 건너는 길 사이 최대 간격(칸) — 더 벌어지면 그 사이 왼쪽 길 끝에서 다리를 하나 더 놓는다.")]
        [SerializeField] private int osmRiverCrossingMaxGapCells = 30;
        [Tooltip("떨어진 도로 섬을 본 도로망에 잇는 새 길의 최대 길이(칸). 넘으면 그 섬을 지운다.")]
        [SerializeField] private int osmConnectMaxPathCells = 15;
        [Tooltip("도시 위 · 아래에서 강(① 북쪽 출구 · 이음매 강 남쪽 끝)이 게임 강 줄기로 돌아가 이어지는 구간 길이(칸).")]
        [SerializeField] private int osmRiverJoinCells = 12;
        [Tooltip("OSM에 높이 · 층수가 없을 때 토지 이용별 기본 높이(m) — 주거 · 상업 · 공업 · 그 밖.")]
        [SerializeField] private Vector4 osmDefaultHeightMeters = new(6f, 8f, 9f, 6f);
        [Tooltip("건물 종류를 높이로 고르는 문턱(m) — 단층 주택 · 2층 주택/저층 상가 · 빌라/4층 상가 · 오피스(상업) 위 경계. 모델 높이(5 · 8 · 14 · 40 · 50 · 60m)의 로그 가운데.")]
        [SerializeField] private Vector4 osmHeightThresholdsMeters = new(6.9f, 10.6f, 24f, 45f);
        [Tooltip("이 높이(m) 이상이면 초고층(유리 · 주상복합 타워 — 지금 규칙 그대로 불이 안 난다). 50m 모델과 120m 모델의 로그 가운데.")]
        [SerializeField] private float osmSuperTallMinMeters = 77.5f;
        [Tooltip("공업 건물을 창고 · 공장 모델로 그리는 최소 면적(m²). 작으면 저층 상가.")]
        [SerializeField] private float osmIndustrialMinAreaSquareMeters = 1500f;
        [Tooltip("2층 높이 주거 중 이 면적(m²) 이상이면 연립.")]
        [SerializeField] private float osmTownhouseMinAreaSquareMeters = 250f;
        [Tooltip("큰 건물(생성기 v5 · 2026-12-18) — 외곽선 안에 나란히 놓는 모델의 최대 늘림(세 축 같게 · 사람 지시 1.3)")]
        [SerializeField] private float osmTileMaxScale = 1.3f;
        [Tooltip("큰 건물 모델 최소 배율(임시) — 좁은 외곽선에 그 종류의 큰 모델만 있을 때(창고 · 공장) 이만큼까지 줄여 70%를 덮는다")]
        [SerializeField] private float osmTileMinScale = .35f;
        [Tooltip("큰 건물 — 외곽선 사각형마다 모델이 덮어야 하는 넓이 비율(사람 지시 70%)")]
        [SerializeField] private float osmTileCoverTarget = .7f;
        [Tooltip("큰 건물 불 자리(외곽선 바깥 벽) 최대 수(임시) — 도로 쪽 먼저 고루")]
        [SerializeField] private int osmOutlineFireWalls = 32;
        [Tooltip("큰 건물 지붕 불 자리 최대 수(임시)")]
        [SerializeField] private int osmOutlineFireRoofs = 8;
        [Tooltip("생성기 v6 주차장 — 주차칸 중 세운 차가 있는 비율(사람 지시 약 60%)")]
        [SerializeField] private float osmParkedCarFraction = .6f;
        [Tooltip("생성기 v6 — 도로 위로 떨어진 OSM 건물을 이 칸 안의 도로에 맞닿은 빈 칸으로 옮긴다(임시)")]
        [SerializeField] private int osmMoveMaxCells = 2;
        [Tooltip("생성기 v6 빈 블록 채우기 — 주택지(②④ 정보 없음 포함) 건물이 덮어야 하는 칸 비율(사람 지시 15%)")]
        [SerializeField] private float osmFillCoverResidential = .15f;
        [Tooltip("생성기 v6 — 상업지(① 정보 없음 포함) 기준(사람 지시 35%)")]
        [SerializeField] private float osmFillCoverCommercial = .35f;
        [Tooltip("생성기 v6 — 공업지(③ 정보 없음 포함) 기준(사람 지시 25%)")]
        [SerializeField] private float osmFillCoverIndustrial = .25f;
        [Tooltip("생성기 v6 — 공원 · 운동장 · 학교 · 주차장 · 묘지 · 녹지 칸이 블록의 이 비율 이상이면 채우지 않는다(임시)")]
        [SerializeField] private float osmFillExcludeFraction = .5f;
        [Tooltip("돌출 건물(2026-12-18 · 그리기) — 한 층 높이(m) · 창 띠 간격(사람 지시 3m)")]
        [SerializeField] private float extrudeFloorMeters = 3f;
        [Tooltip("돌출 건물 — 평지붕 가장자리 난간 높이(m · 사람 지시 0.5)")]
        [SerializeField] private float extrudeParapetMeters = .5f;
        [Tooltip("돌출 건물 — 난간 두께(m · 임시)")]
        [SerializeField] private float extrudeParapetThicknessMeters = .3f;
        [Tooltip("돌출 건물 — 같은 색 묶음 안에서 건물마다 명도를 흔드는 폭(±비율 · 임시)")]
        [SerializeField] private float extrudeBrightnessJitter = .08f;
        [Tooltip("돌출 건물 — 벽 불 자리 후보 간격(벽을 따라 m · 임시)")]
        [SerializeField] private float extrudeFireSpacingMeters = 6f;
        [Tooltip("돌출 건물 입구(2026-12-19) — 상업 · 사무 · 아파트 · 초고층 유리문 폭(m · 사람 지시 2.4)")]
        [SerializeField] private float extrudeDoorWidthMeters = 2.4f;
        [Tooltip("돌출 건물 — 유리문 높이(m · 사람 지시 2.7 · 벽이 낮으면 벽 − 0.2m로 줄인다)")]
        [SerializeField] private float extrudeDoorHeightMeters = 2.7f;
        [Tooltip("돌출 건물 — 문 위 차양 깊이(m · 사람 지시 1)")]
        [SerializeField] private float extrudeCanopyDepthMeters = 1.0f;
        [Tooltip("돌출 건물 — 공업 · 창고 셔터문 폭(m · 사람 지시 4)")]
        [SerializeField] private float extrudeShutterWidthMeters = 4.0f;
        [Tooltip("돌출 건물 — 셔터문 높이(m · 사람 지시 4.5 · 벽이 낮으면 벽 − 0.2m로 줄인다)")]
        [SerializeField] private float extrudeShutterHeightMeters = 4.5f;
        [Tooltip("돌출 건물 — 셔터문 앞 콘크리트 진입판 폭(m · 사람 지시 4)")]
        [SerializeField] private float extrudeApronWidthMeters = 4.0f;
        [Tooltip("돌출 건물 — 입구를 단 벽이 이보다 길면 입구를 더 단다(m · 사람 지시 40)")]
        [SerializeField] private float extrudeLongWallMeters = 40.0f;
        [Tooltip("돌출 건물 — 긴 벽에서 입구 간격(m · 사람 지시 30 · 입구 수 = 올림(벽 길이 ÷ 간격))")]
        [SerializeField] private float extrudeDoorSpacingMeters = 30.0f;
        [Tooltip("Meshy 모델 덧붙임(2026-12-20 · 굽기 MeshyDecalBake가 읽는다 — 바꾸면 다시 굽는다) — 밋밋한 면에 다는 창 폭(m · 임시)")]
        [SerializeField] private float modelDecalWindowWidthMeters = 1.2f;
        [Tooltip("Meshy 모델 덧붙임 — 창 높이(m · 임시 · 층이 낮으면 층 높이의 절반으로 줄인다)")]
        [SerializeField] private float modelDecalWindowHeightMeters = 1.3f;
        [Tooltip("Meshy 모델 덧붙임 — 창턱 높이(m · 층 바닥에서 · 임시 · 층이 낮으면 줄인다)")]
        [SerializeField] private float modelDecalWindowSillMeters = 1.0f;
        [Tooltip("Meshy 모델 덧붙임 — 창 칸 간격(m · 가운데에서 가운데 · 임시)")]
        [SerializeField] private float modelDecalWindowSpacingMeters = 3.0f;
        [Tooltip("Meshy 모델 덧붙임 — 평평한 벽 끝에서 창까지 띄우는 거리(m · 임시)")]
        [SerializeField] private float modelDecalWindowEdgeMeters = 0.8f;
        [Tooltip("Meshy 모델 덧붙임 — 평지붕 가장자리 난간 높이(m · 임시)")]
        [SerializeField] private float modelDecalParapetMeters = 0.4f;
        [Tooltip("Meshy 모델 덧붙임 — 난간 두께(m · 임시)")]
        [SerializeField] private float modelDecalParapetThicknessMeters = 0.2f;
        [Tooltip("주차장 출입구 진입로 폭(m · 사람 지시 7)")]
        [SerializeField] private float parkingRampWidthMeters = 7.0f;
        [Tooltip("보행로 폭(m · 생성기 v7 · 현관 → 보도 곧은 길 · 임시 — 옛 집 앞 짧은 보행로와 같은 폭) — 셔터문은 진입판 폭")]
        [SerializeField] private float cityWalkwayWidthMeters = 3.5f;
        [Tooltip("보도 띠 폭(m · 생성기 v8 · 연석 바깥에서 · 사람 지시 3 — 「차도 양옆에는 정해진 폭의 보도만」). 길 가운데에서 10m(칸 가장자리)를 넘지는 않는다 — 간선(차도 16m)은 1.7m로 남는다")]
        [SerializeField] private float citySidewalkWidthMeters = 3f;
        [Tooltip("주차장 진입로 가장 긴 길이(m · 생성기 v8 · 통로 끝 → 차도 곧게 · 임시 60 — 블록 안쪽 주차장은 옛 service 길 자리로 길게 나온다)")]
        [SerializeField] private float parkingRampMaxMeters = 60f;
        [Tooltip("생성기 v8 — 첫 규칙(교차로 15m)으로 진입로를 못 낸 주차장을 다시 시도할 때의 교차로 거리 기준(m · 임시 · 사람 지시 10). 다시 시도는 블록의 어느 도로 쪽 면이든 본다.")]
        [SerializeField] private float parkingRampRetryClearMeters = 10f;
        [Tooltip("생성기 v8 — 단독주택 · 목조주택(1층 · 2층 단독)의 현관 보행로 최대 길이(m · 임시 · 사람 지시 40). 다른 건물은 1칸(20m). 길가에서 한 칸 들어간 교외 집을 살린다.")]
        [SerializeField] private float cityHouseWalkwayMaxMeters = 40f;
        [Tooltip("주차장 진입로 양옆 모서리 둥글림 반지름(m · 생성기 v8 · 사람 지시 3 — 도로 → 진입로가 부드럽게)")]
        [SerializeField] private float parkingRampFilletMeters = 3f;
        [Tooltip("철길 자갈길 폭(m · 생성기 v9 · 임시 10) — 이 폭이 닿는 칸에는 건물 · 주차장 · 나무를 안 둔다")]
        [SerializeField] private float cityRailGravelWidthMeters = 10f;
        [Tooltip("자갈길 위 선로 두 줄의 가운데 간격(m · 임시 4.4)")]
        [SerializeField] private float cityRailTrackSpacingMeters = 4.4f;
        [Tooltip("카메라가 땅에서 이 높이(m) 아래일 때만 침목 · 레일을 그린다. 더 높으면 자갈길과 어두운 띠만(임시 450)")]
        [SerializeField] private float cityRailDetailHeightMeters = 450f;
        [Tooltip("철길 앞에서 끊긴 길을 잇는 가장 긴 간격(칸 · 생성기 v9 · 임시 6)")]
        [SerializeField] private int cityRailCrossingMaxGapCells = 6;
        [Tooltip("생성기 v9 소방서(차고) 후보 8곳 — 가장 먼 건물까지 도로 50칸. 자리가 안 되면 탐색한다")]
        [SerializeField] private Vector2Int[] cityV9GarageEntrances =
        {
            new(137, 106), new(39, 154), new(62, 136), new(104, 65), new(127, 147), new(56, 65), new(150, 56), new(39, 119)
        };
        [Tooltip("본선 — 도시 동쪽 바깥을 남(y 0) → 북(지도 끝)으로 지나는 선로 두 줄의 꺾는 점(격자 칸 · 생성기 v9 · 2026-12-23). 지도 양 끝에서 끝난다. 헬기장 · 활주로 자리를 피한다")]
        [SerializeField] private Vector2[] cityRailMainLine =
        {
            new(167f, 0f), new(168.5f, 15f), new(170.5f, 32f), new(171f, 50f), new(171f, 70f), new(170.5f, 87f),
            new(170f, 100f), new(169.5f, 120f), new(169.5f, 140f), new(169.7f, 160f), new(170.5f, 180f), new(173f, 200f)
        };
        [Tooltip("지선이 본선에서 갈라지는 높이(격자 y)")]
        [SerializeField] private float cityRailJunctionY = 150f;
        [Tooltip("지선 — 갈라진 뒤 ③ 공업 지역의 옛 선로 줄로 내려앉는 곡선(격자 칸)")]
        [SerializeField] private Vector2[] cityRailBranchCurve = { new(169.2f, 145.5f), new(167.6f, 142.4f), new(165f, 140.6f), new(162.5f, 140.2f) };
        [Tooltip("지선이 끝나는 화물역 쪽 끝(격자 x · 차막이) — 창고 옆 · 도로 칸(x 126)에 닿는 승강장")]
        [SerializeField] private float cityRailStationEndX = 122.3f;
        [Tooltip("화물역 승강장 길이 · 폭 · 높이(m · 사람 지시 60 · 8 · 1) — 불 안 나는 장식")]
        [SerializeField] private float cityRailPlatformLengthMeters = 60f;
        [SerializeField] private float cityRailPlatformWidthMeters = 8f;
        [SerializeField] private float cityRailPlatformHeightMeters = 1f;
        [Tooltip("지선(선로 한 줄) 자갈길 폭(m)")]
        [SerializeField] private float cityRailBranchGravelWidthMeters = 6f;
        [Tooltip("숲 나무를 자갈길 가장자리에서 더 띄우는 거리(m · 수관이 선로를 덮지 않게)")]
        [SerializeField] private float cityRailTreeClearMeters = 4f;
        [Tooltip("터널(2026-12-23) — 지선 끝에서 터널 입구로 내려가는 내리막 길이(m · 임시). 입구 자리는 cityRailStationEndX.")]
        [SerializeField] private float cityRailTunnelRampMeters = 60f;
        [Tooltip("터널 — 내리막이 입구에서 파이는 깊이(m · 임시).")]
        [SerializeField] private float cityRailTunnelDepthMeters = 6f;
        [Tooltip("터널 — 입구 폭 = 트렌치 안쪽 폭(m · 임시).")]
        [SerializeField] private float cityRailTunnelWidthMeters = 8f;
        [Tooltip("터널 — 입구 높이(m · 임시).")]
        [SerializeField] private float cityRailTunnelHeightMeters = 5.5f;
        [Tooltip("임시값(2026-12-23) — 화면 세로가 이 칸 이하로 가까우면 아무것도 안 골라도 소화전 점이 보이고 눌린다.")]
        [SerializeField] private float hydrantDotMaxVisibleCells = 30f;
        [Tooltip("주차장 진입로 — 휘어진 구간 · 교차로에서 이 거리(m) 안에는 안 둔다(사람 지시 15)")]
        [SerializeField] private float parkingRampClearMeters = 15f;
        [Tooltip("주차장 진입로 — 도로와 이루는 각 90 ± 이 값(도 · 사람 지시 5). 곧은 구간 판정(가운데선 방향이 이만큼 안에서만 돈다)도 같은 값")]
        [SerializeField] private float parkingRampAngleDegrees = 5f;
        [Tooltip("주차 타워 — ① 도심 평지 주차장 중 이 넓이(㎡ · 건물 칸 안으로 자른 외곽선) 이상이면 타워(사람 지시 · 임시 3,000)")]
        [SerializeField] private float parkingTowerMinAreaSquareMeters = 3000f;
        [Tooltip("주차 타워 층 수(사람 지시 4)")]
        [SerializeField] private int parkingTowerFloors = 4;
        [Tooltip("주차 타워 층 높이(m · 사람 지시 3)")]
        [SerializeField] private float parkingTowerFloorMeters = 3f;
        [Tooltip("주차 타워 층마다 난간 벽 높이(m · 사람 지시 0.9 · 그 위는 뚫린 틈)")]
        [SerializeField] private float parkingTowerParapetMeters = 0.9f;
        [Tooltip("주차 타워 난간 위 뚫린 틈 높이(m · 사람 지시 1.8)")]
        [SerializeField] private float parkingTowerGapMeters = 1.8f;
        [Tooltip("주차 타워 계단 · 엘리베이터 상자 한 변(m · 사람 지시 4)")]
        [SerializeField] private float parkingTowerCoreMeters = 4f;
        [Tooltip("주차 타워 계단 상자가 지붕 위로 솟는 높이(m · 사람 지시 3)")]
        [SerializeField] private float parkingTowerCoreRiseMeters = 3f;
        [Tooltip("주차 타워 1층 차 입구 높이(m · 사람 지시 2.4 · 폭은 진입로 폭)")]
        [SerializeField] private float parkingTowerOpeningHeightMeters = 2.4f;
        [Tooltip("차단봉 기둥 높이(m · 사람 지시 1.2 — 2026-12-19 3차 · 처음 1m는 「보이긴 하지만 작아서 눈에 잘 안 띈다」)")]
        [SerializeField] private float parkingBarrierPostHeightMeters = 1.2f;
        [Tooltip("차단봉 기둥 폭(m · 사람 지시 0.4)")]
        [SerializeField] private float parkingBarrierPostWidthMeters = 0.4f;
        [Tooltip("차단봉 봉 두께(m · 사람 지시 0.15 — 2026-12-19 3차 · 처음 0.1 · 길이 = 진입로 폭 − 0.5m · 높이 = 기둥 높이)")]
        [SerializeField] private float parkingBarrierBoomThicknessMeters = 0.15f;
        [Tooltip("차단봉 빨강 · 흰색 줄무늬 간격(m · 사람 지시 0.5)")]
        [SerializeField] private float parkingBarrierStripeMeters = 0.5f;
        [Tooltip("주차장 표지판(파란 사각 · 앞뒤 양면 흰 P) 한 변(m · 사람 지시 1.2 — 2026-12-19 3차 · 처음 0.6)")]
        [SerializeField] private float parkingSignSizeMeters = 1.2f;
        [Tooltip("주차장 표지판 기둥 높이(m · 사람 지시 3 — 2026-12-19 3차 · 처음 2.2 · 판 위 끝)")]
        [SerializeField] private float parkingSignPoleMeters = 3f;
        [Tooltip("차단봉 기둥을 주차장 경계(진입로 가운데 선이 판을 나가는 자리)에서 안쪽으로 들이는 거리 · 보도 시작에서 떼는 최소 거리(m · 임시 2026-12-19)")]
        [SerializeField] private float parkingBarrierInsetMeters = 0.6f;
        [Tooltip("표지판 기둥을 진입로 가장자리에서 바깥으로 떼는 거리(m · 임시 2026-12-19)")]
        [SerializeField] private float parkingSignGapMeters = 0.45f;
        [Tooltip("주차 타워 차 입구에서 보도까지 이만큼(m) 넘게 떨어진 벽에만 입구를 낸다 — 사이에 차단봉 · 표지판(임시 2026-12-19)")]
        [SerializeField] private float parkingBarrierRoomMeters = 1.6f;
        [Tooltip("차단봉 앞(도로 쪽) 진입로 바닥의 흰 정지선 두께(m · 사람 지시 0.3~0.4 — 2026-12-19 3차 · 가운데 값 · 진입로 폭 전체를 가로지른다)")]
        [SerializeField] private float parkingStopLineMeters = 0.35f;
        [Tooltip("주차 타워 층 사이 트인 틈의 어두운 면을 바깥 벽에서 안으로 들이는 깊이(m · 임시 2026-12-19)")]
        [SerializeField] private float parkingTowerGapInsetMeters = 0.35f;
        [Tooltip("주차 타워 층 안쪽 바닥판 깊이(m · 바깥벽에서 어두운 안벽까지 · 차 바깥 한 줄 · 임시 2026-12-19 3차 6). 3차부터 어두운 안벽은 이만큼 안쪽이고, 위의 parkingTowerGapInsetMeters는 1층 차 입구 틀(옆 벽 · 인방 · 기둥)의 두께로만 쓴다(이름 · 툴팁은 옛 뜻 그대로)")]
        [SerializeField] private float parkingTowerDeckDepthMeters = 6f;
        [Tooltip("주차 타워 층 난간 두께(m · 임시 2026-12-19 3차 0.2). 얇을수록 내려다볼 때 틈이 어둡게 읽힌다 — 기울기 75°에서 틈으로 보이는 것은 난간 위 턱(밝은 콘크리트)과 그 뒤 바닥(어두움)뿐이고, 두께 0.35면 틈의 73%가 턱이라 「회색 판 더미」로 보인다(0.2면 42%)")]
        [SerializeField] private float parkingTowerParapetThicknessMeters = 0.2f;
        [Tooltip("주차 타워 층 안 바깥 줄 칸 중 차를 세우는 비율(임시 2026-12-19 3차 0.6 — 사람 지시 「약 60%」)")]
        [SerializeField] private float parkingTowerCarFraction = 0.6f;
        [Tooltip("주차 타워 벽 P 간판 한 변(m · 사람 지시 3 — 차 입구 벽 위쪽 · 코어 상자에는 상자 면에 맞게 줄인다)")]
        [SerializeField] private float parkingTowerSignMeters = 3f;
        [Tooltip("주차 타워 옥상 가로등 수(임시 2026-12-19 3차 4 — 사람 지시 「몇 개」)")]
        [SerializeField] private int parkingTowerLampCount = 4;
        [Tooltip("주차 타워 옥상 가로등 높이(m · 임시 2026-12-19 3차 5)")]
        [SerializeField] private float parkingTowerLampHeightMeters = 5f;
        [Tooltip("주차 타워 경사로 판 — 층고 1을 오르는 가로 길이(임시 2026-12-19 3차 5 = 기울기 1:5 · 벽이 짧으면 벽 길이에 맞춰 가팔라진다 · 1:4를 못 내는 벽은 뒤로 미룬다)")]
        [SerializeField] private float parkingTowerRampRunPerRise = 5f;
        [Tooltip("주차 타워 경사로 판이 바깥벽 밖으로 나오는 거리(m · 사람 지시 0.1~0.3 · 임시 2026-12-19 3차 0.25)")]
        [SerializeField] private float parkingTowerRampOutsetMeters = 0.25f;

        public int OsmRiverSeamWaterCells => Mathf.Clamp(osmRiverSeamWaterCells, 3, 9);
        public int OsmSeamLinkMaxCells => Mathf.Max(1, osmSeamLinkMaxCells);
        public int OsmRiverCrossingMaxGapCells => Mathf.Max(8, osmRiverCrossingMaxGapCells);
        public int OsmConnectMaxPathCells => Mathf.Max(2, osmConnectMaxPathCells);
        public int OsmRiverJoinCells => Mathf.Clamp(osmRiverJoinCells, 4, 30);
        public Vector4 OsmDefaultHeightMeters => osmDefaultHeightMeters;
        public Vector4 OsmHeightThresholdsMeters => osmHeightThresholdsMeters;
        public float OsmSuperTallMinMeters => Mathf.Max(osmHeightThresholdsMeters.w, osmSuperTallMinMeters);
        public float OsmIndustrialMinAreaSquareMeters => Mathf.Max(0f, osmIndustrialMinAreaSquareMeters);
        public float OsmTownhouseMinAreaSquareMeters => Mathf.Max(0f, osmTownhouseMinAreaSquareMeters);
        public float OsmTileMaxScale => Mathf.Max(1f, osmTileMaxScale);
        public float OsmTileMinScale => Mathf.Clamp(osmTileMinScale, .05f, 1f);
        public float OsmTileCoverTarget => Mathf.Clamp01(osmTileCoverTarget);
        public int OsmOutlineFireWalls => Mathf.Clamp(osmOutlineFireWalls, 1, 64);
        public int OsmOutlineFireRoofs => Mathf.Clamp(osmOutlineFireRoofs, 0, 16);
        public float ExtrudeFloorMeters => Mathf.Clamp(extrudeFloorMeters, 2f, 6f);
        public int OsmMoveMaxCells => Mathf.Clamp(osmMoveMaxCells, 0, 6);
        public float OsmParkedCarFraction => Mathf.Clamp01(osmParkedCarFraction);
        public float OsmFillCoverResidential => Mathf.Clamp01(osmFillCoverResidential);
        public float OsmFillCoverCommercial => Mathf.Clamp01(osmFillCoverCommercial);
        public float OsmFillCoverIndustrial => Mathf.Clamp01(osmFillCoverIndustrial);
        public float OsmFillExcludeFraction => Mathf.Clamp01(osmFillExcludeFraction);
        public float ExtrudeParapetMeters => Mathf.Clamp(extrudeParapetMeters, 0f, 3f);
        public float ExtrudeParapetThicknessMeters => Mathf.Clamp(extrudeParapetThicknessMeters, .05f, 2f);
        public float ExtrudeBrightnessJitter => Mathf.Clamp(extrudeBrightnessJitter, 0f, .5f);
        public float ExtrudeFireSpacingMeters => Mathf.Clamp(extrudeFireSpacingMeters, 1f, 40f);
        public float ExtrudeDoorWidthMeters => Mathf.Clamp(extrudeDoorWidthMeters, 0.5f, 8f);
        public float ExtrudeDoorHeightMeters => Mathf.Clamp(extrudeDoorHeightMeters, 2f, 8f);
        public float ExtrudeCanopyDepthMeters => Mathf.Clamp(extrudeCanopyDepthMeters, 0.5f, 8f);
        public float ExtrudeShutterWidthMeters => Mathf.Clamp(extrudeShutterWidthMeters, 0.5f, 8f);
        public float ExtrudeShutterHeightMeters => Mathf.Clamp(extrudeShutterHeightMeters, 2f, 8f);
        public float ExtrudeApronWidthMeters => Mathf.Clamp(extrudeApronWidthMeters, 0.5f, 8f);
        public float ExtrudeLongWallMeters => Mathf.Clamp(extrudeLongWallMeters, 10f, 200f);
        public float ExtrudeDoorSpacingMeters => Mathf.Clamp(extrudeDoorSpacingMeters, 10f, 200f);
        public float ModelDecalWindowWidthMeters => Mathf.Clamp(modelDecalWindowWidthMeters, .4f, 4f);
        public float ModelDecalWindowHeightMeters => Mathf.Clamp(modelDecalWindowHeightMeters, .4f, 3f);
        public float ModelDecalWindowSillMeters => Mathf.Clamp(modelDecalWindowSillMeters, .2f, 2f);
        public float ModelDecalWindowSpacingMeters => Mathf.Clamp(modelDecalWindowSpacingMeters, 1.5f, 12f);
        public float ModelDecalWindowEdgeMeters => Mathf.Clamp(modelDecalWindowEdgeMeters, 0f, 4f);
        public float ModelDecalParapetMeters => Mathf.Clamp(modelDecalParapetMeters, .1f, 2f);
        public float ModelDecalParapetThicknessMeters => Mathf.Clamp(modelDecalParapetThicknessMeters, .05f, 1f);
        public float ParkingRampWidthMeters => Mathf.Clamp(parkingRampWidthMeters, 0.5f, 8f);
        public float CityWalkwayWidthMeters => Mathf.Clamp(cityWalkwayWidthMeters, 1f, 8f);
        public float CitySidewalkWidthMeters => Mathf.Clamp(citySidewalkWidthMeters, 1f, 6f);
        public float ParkingRampMaxMeters => Mathf.Clamp(parkingRampMaxMeters, 10f, 120f);
        public float ParkingRampRetryClearMeters => Mathf.Clamp(parkingRampRetryClearMeters, 0f, 30f);
        public float CityHouseWalkwayMaxMeters => Mathf.Clamp(cityHouseWalkwayMaxMeters, 20f, 80f);
        public float ParkingRampFilletMeters => Mathf.Clamp(parkingRampFilletMeters, 0f, 6f);
        public float CityRailGravelWidthMeters => Mathf.Clamp(cityRailGravelWidthMeters, 6f, 16f);
        public float CityRailTrackSpacingMeters => Mathf.Clamp(cityRailTrackSpacingMeters, 3f, 8f);
        public float CityRailDetailHeightMeters => Mathf.Clamp(cityRailDetailHeightMeters, 50f, 5000f);
        public int CityRailCrossingMaxGapCells => Mathf.Clamp(cityRailCrossingMaxGapCells, 1, 10);
        public IReadOnlyList<Vector2Int> CityV9GarageEntrances => cityV9GarageEntrances;
        public IReadOnlyList<Vector2> CityRailMainLine => cityRailMainLine;
        public float CityRailJunctionY => cityRailJunctionY;
        public IReadOnlyList<Vector2> CityRailBranchCurve => cityRailBranchCurve;
        public float CityRailStationEndX => cityRailStationEndX;
        public float CityRailPlatformLengthMeters => Mathf.Clamp(cityRailPlatformLengthMeters, 20f, 120f);
        public float CityRailPlatformWidthMeters => Mathf.Clamp(cityRailPlatformWidthMeters, 3f, 16f);
        public float CityRailPlatformHeightMeters => Mathf.Clamp(cityRailPlatformHeightMeters, .3f, 2f);
        public float CityRailBranchGravelWidthMeters => Mathf.Clamp(cityRailBranchGravelWidthMeters, 4f, 16f);
        public float CityRailTreeClearMeters => Mathf.Clamp(cityRailTreeClearMeters, 0f, 15f);
        public float CityRailTunnelRampMeters => Mathf.Clamp(cityRailTunnelRampMeters, 40f, 120f);
        public float CityRailTunnelDepthMeters => Mathf.Clamp(cityRailTunnelDepthMeters, 3f, 12f);
        public float CityRailTunnelWidthMeters => Mathf.Clamp(cityRailTunnelWidthMeters, 5f, 8.8f);   // 자갈길 반폭(5m) 안 — 건물 · 길이 못 들어온 자리
        public float CityRailTunnelHeightMeters => Mathf.Clamp(cityRailTunnelHeightMeters, 3f, 8f);

        [Header("소방차 대원(2026-12-23 · 임시)")]
        [Tooltip("대원이 뛰는 속도(1배속 실제 m/s).")]
        [SerializeField] private float crewRunMetersPerSecond = 5f;
        [Tooltip("타러 돌아올 때 뛰는 속도(1배속 실제 m/s).")]
        [SerializeField] private float crewReturnRunMetersPerSecond = 9f;
        [Tooltip("밖에 있던 팀 — 차가 떠날 때 기다리는 최대 시간(1배속 초) · 넘으면 바로 탄 것으로 친다.")]
        [SerializeField] private float crewBoardMaxSeconds = 1f;
        [Tooltip("낮은 건물 안에 있던 팀 — 나와서 타기까지 최대 시간(1배속 초).")]
        [SerializeField] private float crewExitBoardMaxSecondsLow = 3f;
        [Tooltip("고층 안에 있던 팀 — 나와서 타기까지 최대 시간(1배속 초).")]
        [SerializeField] private float crewExitBoardMaxSecondsHigh = 5f;
        [Tooltip("진입 — 입구에서 불까지 걸리는 시간(1배속 초): 낮은 건물.")]
        [SerializeField] private float crewEnterSecondsLow = 5f;
        [Tooltip("진입 — 입구에서 불까지 걸리는 시간(1배속 초): 고층.")]
        [SerializeField] private float crewEnterSecondsHigh = 15f;
        [Tooltip("이 세기 이하의 불에만 진입할 수 있다.")]
        [SerializeField] private float crewEntryMaxIntensity = 60f;
        [Tooltip("세기가 이만큼 되면 대원이 스스로 나온다.")]
        [SerializeField] private float crewExitIntensity = 80f;
        [Tooltip("스스로 나올 때 다칠 확률.")]
        [SerializeField] private float crewInjuryChance = .3f;
        [Tooltip("다친 팀이 못 내리는 시간(1배속 초).")]
        [SerializeField] private float crewInjurySeconds = 120f;
        [Tooltip("한 건물에 들어갈 수 있는 팀 수.")]
        [SerializeField] private int crewTeamsPerBuilding = 2;
        [Tooltip("낮은 건물 불 앞에 서는 거리(m) · 소방차에서 최대 거리(m).")]
        [SerializeField] private float crewStandBeforeFireMeters = 8f;
        [SerializeField] private float crewMaxFromTruckMeters = 15f;

        public float CrewRunMetersPerSecond => Mathf.Clamp(crewRunMetersPerSecond, 2f, 12f);
        [Tooltip("진입한 한 팀의 힘 — 소방차 몇 대분인가(낮은 건물 · 세기 감소 / 고층 · 소방력).")]
        [SerializeField] private float crewTeamPowerTrucks = 2f;
        [Header("불 글씨 변화 화살표(2026-12-24 · 임시 · 표시 전용)")]
        [Tooltip("게임 1분에 세기가 이 안쪽으로만 변하면 「–」.")]
        [SerializeField] private float buildingTrendSteadyPerGameMinute = .3f;
        [Tooltip("낮은 · 중층 건물 — 게임 1분에 이만큼 넘게 줄면 「▼▼」.")]
        [SerializeField] private float buildingTrendFastPerGameMinute = 8f;
        [Tooltip("고층 — 게임 1분에 이만큼 넘게 줄면 「▼▼」(고층은 줄어드는 속도 자체가 느리다).")]
        [SerializeField] private float buildingTrendFastHighRisePerGameMinute = 1.5f;
        [Tooltip("화살표를 매끄럽게 — 게임분 평균 길이.")]
        [SerializeField] private float buildingTrendSmoothGameMinutes = .15f;

        public float CrewTeamPowerTrucks => Mathf.Clamp(crewTeamPowerTrucks, 0f, 6f);
        public float BuildingTrendSteadyPerGameMinute => Mathf.Max(.01f, buildingTrendSteadyPerGameMinute);
        public float BuildingTrendFastPerGameMinute => Mathf.Max(BuildingTrendSteadyPerGameMinute, buildingTrendFastPerGameMinute);
        public float BuildingTrendFastHighRisePerGameMinute => Mathf.Max(BuildingTrendSteadyPerGameMinute, buildingTrendFastHighRisePerGameMinute);
        public float BuildingTrendSmoothGameMinutes => Mathf.Max(.001f, buildingTrendSmoothGameMinutes);
        public float CrewReturnRunMetersPerSecond => Mathf.Clamp(crewReturnRunMetersPerSecond, 2f, 20f);
        public float CrewBoardMaxSeconds => Mathf.Clamp(crewBoardMaxSeconds, .5f, 10f);
        public float CrewExitBoardMaxSecondsLow => Mathf.Clamp(crewExitBoardMaxSecondsLow, .5f, 15f);
        public float CrewExitBoardMaxSecondsHigh => Mathf.Clamp(crewExitBoardMaxSecondsHigh, .5f, 20f);
        public float CrewEnterSecondsLow => Mathf.Clamp(crewEnterSecondsLow, 0f, 60f);
        public float CrewEnterSecondsHigh => Mathf.Clamp(crewEnterSecondsHigh, 0f, 120f);
        public float CrewEntryMaxIntensity => Mathf.Clamp(crewEntryMaxIntensity, 1f, 100f);
        public float CrewExitIntensity => Mathf.Clamp(crewExitIntensity, 1f, 100f);
        public float CrewInjuryChance => Mathf.Clamp01(crewInjuryChance);
        public float CrewInjurySeconds => Mathf.Clamp(crewInjurySeconds, 0f, 600f);
        public int CrewTeamsPerBuilding => Mathf.Clamp(crewTeamsPerBuilding, 1, 4);
        public float CrewStandBeforeFireMeters => Mathf.Clamp(crewStandBeforeFireMeters, 3f, 14f);
        public float CrewMaxFromTruckMeters => Mathf.Clamp(crewMaxFromTruckMeters, 5f, 30f);
        public float HydrantDotMaxVisibleCells => Mathf.Clamp(hydrantDotMaxVisibleCells, 0f, 220f);
        public float ParkingRampClearMeters => Mathf.Clamp(parkingRampClearMeters, 0f, 60f);
        public float ParkingRampAngleDegrees => Mathf.Clamp(parkingRampAngleDegrees, .5f, 30f);
        public float ParkingTowerMinAreaSquareMeters => Mathf.Max(0f, parkingTowerMinAreaSquareMeters);
        public int ParkingTowerFloors => Mathf.Clamp(parkingTowerFloors, 1, 12);
        public float ParkingTowerFloorMeters => Mathf.Clamp(parkingTowerFloorMeters, 2f, 6f);
        public float ParkingTowerParapetMeters => Mathf.Clamp(parkingTowerParapetMeters, .3f, 2f);
        public float ParkingTowerGapMeters => Mathf.Clamp(parkingTowerGapMeters, .5f, 4f);
        public float ParkingTowerCoreMeters => Mathf.Clamp(parkingTowerCoreMeters, 2f, 10f);
        public float ParkingTowerCoreRiseMeters => Mathf.Clamp(parkingTowerCoreRiseMeters, 0f, 10f);
        public float ParkingTowerOpeningHeightMeters => Mathf.Clamp(parkingTowerOpeningHeightMeters, 1.8f, 4f);
        public float ParkingBarrierPostHeightMeters => Mathf.Clamp(parkingBarrierPostHeightMeters, .3f, 3f);
        public float ParkingBarrierPostWidthMeters => Mathf.Clamp(parkingBarrierPostWidthMeters, .1f, 2f);
        public float ParkingBarrierBoomThicknessMeters => Mathf.Clamp(parkingBarrierBoomThicknessMeters, .02f, .5f);
        public float ParkingBarrierStripeMeters => Mathf.Clamp(parkingBarrierStripeMeters, .1f, 2f);
        public float ParkingSignSizeMeters => Mathf.Clamp(parkingSignSizeMeters, .2f, 2f);
        public float ParkingSignPoleMeters => Mathf.Clamp(parkingSignPoleMeters, 1f, 5f);
        public float ParkingBarrierInsetMeters => Mathf.Clamp(parkingBarrierInsetMeters, .2f, 3f);
        public float ParkingSignGapMeters => Mathf.Clamp(parkingSignGapMeters, .1f, 2f);
        public float ParkingBarrierRoomMeters => Mathf.Clamp(parkingBarrierRoomMeters, .5f, 5f);
        public float ParkingStopLineMeters => Mathf.Clamp(parkingStopLineMeters, .1f, 1f);
        public float ParkingTowerGapInsetMeters => Mathf.Clamp(parkingTowerGapInsetMeters, .05f, 2f);
        public float ParkingTowerDeckDepthMeters => Mathf.Clamp(parkingTowerDeckDepthMeters, 2f, 12f);
        public float ParkingTowerParapetThicknessMeters => Mathf.Clamp(parkingTowerParapetThicknessMeters, .05f, 1f);
        public float ParkingTowerCarFraction => Mathf.Clamp01(parkingTowerCarFraction);
        public float ParkingTowerSignMeters => Mathf.Clamp(parkingTowerSignMeters, .6f, 6f);
        public int ParkingTowerLampCount => Mathf.Clamp(parkingTowerLampCount, 0, 16);
        public float ParkingTowerLampHeightMeters => Mathf.Clamp(parkingTowerLampHeightMeters, 2f, 10f);
        public float ParkingTowerRampRunPerRise => Mathf.Clamp(parkingTowerRampRunPerRise, 4f, 10f);
        public float ParkingTowerRampOutsetMeters => Mathf.Clamp(parkingTowerRampOutsetMeters, .1f, .3f);

        public float CityV2DowntownRadiusCells => Mathf.Max(6f, cityV2DowntownRadiusCells);
        public int CityV2CollectorSpacingMin => Mathf.Max(4, cityV2CollectorSpacingMin);
        public int CityV2CollectorSpacingMax => Mathf.Max(CityV2CollectorSpacingMin, cityV2CollectorSpacingMax);
        public int CityV2StreetSpacingMin => Mathf.Max(4, cityV2StreetSpacingMin);
        public int CityV2StreetSpacingMax => Mathf.Max(CityV2StreetSpacingMin, cityV2StreetSpacingMax);
        public int CityV2DowntownSpacingMin => Mathf.Max(4, cityV2DowntownSpacingMin);
        public int CityV2DowntownSpacingMax => Mathf.Max(CityV2DowntownSpacingMin, cityV2DowntownSpacingMax);
        public int CityV2AlleyMinBlockCells => Mathf.Max(6, cityV2AlleyMinBlockCells);
        public float CityV2ParkBlockFraction => Mathf.Clamp01(cityV2ParkBlockFraction);
        public float CityV2ApartmentBlockFraction => Mathf.Clamp01(cityV2ApartmentBlockFraction);
        public float CityV2HouseGapChance => Mathf.Clamp01(cityV2HouseGapChance);
        public int CityV2SuperTallCount => Mathf.Max(0, cityV2SuperTallCount);
        public float CityV2SuperTallRadiusCells => Mathf.Max(2f, cityV2SuperTallRadiusCells);
        public int CityV2IndustrialRiverCells => Mathf.Max(1, cityV2IndustrialRiverCells);
        public int CityV2GarageCount => Mathf.Clamp(cityV2GarageCount, 1, 8);
        public int CityV2GarageMaxRoadCells => Mathf.Max(1, cityV2GarageMaxRoadCells);
        public int CityV2HydrantSpacingCells => Mathf.Max(2, cityV2HydrantSpacingCells);
        public float CityV2HydrantCoverCells => Mathf.Max(1f, cityV2HydrantCoverCells);

        public float CityDowntownRadiusCells => Mathf.Max(4f, cityDowntownRadiusCells);
        public float CityRadiusCells => Mathf.Max(CityDowntownRadiusCells + 4f, cityRadiusCells);
        public float CityFlattenBlendCells => Mathf.Max(1f, cityFlattenBlendCells);
        public int CityBlockCells => Mathf.Max(4, cityBlockCells);
        public int CityDowntownBuildingCells => Mathf.Clamp(cityDowntownBuildingCells, 1, CityBlockCells - 2);
        public float CityDowntownHighFraction => Mathf.Clamp01(cityDowntownHighFraction);
        public int CitySuperTallCount => Mathf.Max(0, citySuperTallCount);
        public float CitySuperTallRadiusCells => Mathf.Max(1f, citySuperTallRadiusCells);
        public float CityHouseChance => Mathf.Clamp01(cityHouseChance);
        public float CityResidentialHighFraction => Mathf.Clamp01(cityResidentialHighFraction);
        public float CityParkBlockFraction => Mathf.Clamp01(cityParkBlockFraction);
        public int CityHydrantSpacingCells => Mathf.Max(2, cityHydrantSpacingCells);
        public FuelType CityYardFuel => cityYardFuel;

        public float BuildingFireStartIntensity => Mathf.Clamp(buildingFireStartIntensity, 1f, 100f);
        public float BuildingFireGrowthPerGameMinute => Mathf.Max(0f, buildingFireGrowthPerGameMinute);
        public float BuildingCollapseGameMinutes => Mathf.Max(1f, buildingCollapseGameMinutes);
        public int BuildingSpreadRangeCells => Mathf.Max(0, buildingSpreadRangeCells);
        public float BuildingSpreadChancePerGameMinute => Mathf.Clamp01(buildingSpreadChancePerGameMinute);
        public float BuildingSpreadWindBoost => Mathf.Max(0f, buildingSpreadWindBoost);
        /// <summary>무작위 건물 불의 평균 간격(게임 분) — 1배속 실제 초를 게임 분으로 옮긴 값. 계절마다 다르다.</summary>
        public float BuildingFireMeanIntervalGameMinutes(bool summer) =>
            Mathf.Max(.05f, summer ? buildingFireSummerIntervalSeconds : buildingFireWinterIntervalSeconds) * PlaybackRate * FireTimeScale / 60f;
        public float BuildingFireSummerIntervalSeconds => buildingFireSummerIntervalSeconds;
        public float BuildingFireWinterIntervalSeconds => buildingFireWinterIntervalSeconds;
        public float BuildingFireIntervalJitter => Mathf.Clamp01(buildingFireIntervalJitter);
        public int BuildingFireMaxBurning => Mathf.Max(1, buildingFireMaxBurning);
        public float BuildingFireMinGapSeconds => Mathf.Max(0f, buildingFireMinGapSeconds);
        public int BuildingFireMaxPerMinute => Mathf.Max(1, buildingFireMaxPerMinute);
        public int BuildingFireAvoidRecentBlocks => Mathf.Clamp(buildingFireAvoidRecentBlocks, 0, 8);
        public float CityTruckApproachFireCells => Mathf.Max(.1f, cityTruckApproachFireCells);
        /// <summary>정차한 소방차 중심 사이 최소 거리(칸) = (길이 + 여유) ÷ 칸 20m.</summary>
        public float CityTruckParkSpacingCells => Mathf.Max(.1f, (cityTruckLengthMeters + cityTruckParkGapMeters) / 20f);
        /// <summary>소방차 몸 길이(칸) · 폭(칸 · 2.5m). 정차 · 이동 중 겹침 판정의 경계 상자.</summary>
        public float CityTruckLengthCells => Mathf.Max(.05f, cityTruckLengthMeters / 20f);
        public const float CityTruckWidthCells = 2.5f / 20f;
        public float CityCurbInsetCells => Mathf.Clamp(cityCurbInsetCells, 0f, .4f);
        public float CityTruckNextFireRadiusMeters => Mathf.Max(0f, cityTruckNextFireRadiusMeters);
        public float CityTruckNextFireRadiusCells => CityTruckNextFireRadiusMeters / Mathf.Max(1f, CellSizeMeters);
        public float CityTruckFollowBrakeCells => Mathf.Max(.2f, cityTruckFollowBrakeCells);
        public float FirstBuildingFireGameMinutes => Mathf.Max(0f, firstBuildingFireGameMinutes);
        public float FirstBuildingFireMinCells => Mathf.Max(0f, firstBuildingFireMinCells);
        public float FirstBuildingFireMaxCells => Mathf.Max(FirstBuildingFireMinCells + 1f, firstBuildingFireMaxCells);
        public float BuildingVegetationIgniteIntensity => Mathf.Clamp(buildingVegetationIgniteIntensity, 0f, 100f);
        public float BuildingVegetationIgniteChancePerGameMinute => Mathf.Clamp01(buildingVegetationIgniteChancePerGameMinute);
        public float TruckBuildingSuppressionPerGameMinute => Mathf.Max(0f, truckBuildingSuppressionPerGameMinute);
        public float MidRiseSuppressionFactor => Mathf.Clamp01(midRiseSuppressionFactor);
        public float AerialBuildingDropReduction => Mathf.Max(0f, aerialBuildingDropReduction);
        public float HydrantConnectCells => Mathf.Max(0f, hydrantConnectMeters) / Mathf.Max(1f, CellSizeMeters);
        public float HydrantRefillPerSecond => Mathf.Max(0f, hydrantRefillPerSecond);
        public float BuildingExtinguishPoints => Mathf.Max(0f, buildingExtinguishPoints);
        public float BuildingCollapsePenalty => Mathf.Max(0f, buildingCollapsePenalty);
        public float WaterSourceShowRadiusCells => Mathf.Max(1f, waterSourceShowRadiusCells);
        public float BuildingRubbleHeightMeters => Mathf.Max(.1f, buildingRubbleHeightMeters);
        public float VisualAnimationMaxRate => Mathf.Max(1f, visualAnimationMaxRate);
        public float CitySprayRangeCells => Mathf.Max(.5f, citySprayRangeCells);
        public float CityIndirectRangeCells => Mathf.Max(.5f, cityIndirectRangeCells);
        public float VehicleAccelSeconds => Mathf.Max(.05f, vehicleAccelSeconds);
        public float VehicleCornerRadiusCells => Mathf.Clamp(vehicleCornerRadiusCells, 0f, 1f);
        public float VehicleCornerSpeedFraction => Mathf.Clamp(vehicleCornerSpeedFraction, .1f, 1f);
        public float CityLaneOffsetCells => Mathf.Clamp(cityLaneOffsetCells, 0f, .45f);
        public float CityHydrantClickRadiusCells => Mathf.Max(.25f, cityHydrantClickRadiusCells);
        public float BuildingStandSpacingCells => Mathf.Max(0f, buildingStandSpacingCells);
        public float GrassPrefetchMeters => Mathf.Max(0f, grassPrefetchMeters);
        public float GrassAttachBudgetMs => Mathf.Max(.25f, grassAttachBudgetMs);
        public float HighRiseMinMeters => Mathf.Max(1f, highRiseMinMeters);
        public float HighRiseLadderPower => Mathf.Max(1f, highRiseLadderPower);
        public float HighRiseDecayPerGameMinute => Mathf.Max(0f, highRiseDecayPerGameMinute);

        /// <summary>고층 불이 줄어들기 시작하는 소방력(사람 결정의 표 — 1 = 절반 속도로 자람 · 2 = 그대로 · 3 = 줄어듦). 화면 「소방력 2/3」의 분모.</summary>
        public const float HighRiseShrinkPower = 3f;

        /// <summary>
        /// 고층 불 세기가 게임 1분에 변하는 양 — 소방력 0 = 평소처럼 자람 · 1 = 절반 속도로 자람 · 2 = 그대로 ·
        /// <see cref="HighRiseShrinkPower"/> 이상 = 줄어듦(3에서 <see cref="HighRiseDecayPerGameMinute"/> · 그보다 크면 소방력에 비례). 사람 결정 2026-12-23.
        /// </summary>
        public float HighRiseIntensityChangePerGameMinute(float power) =>
            power < .5f ? BuildingFireGrowthPerGameMinute
            : power < 1.5f ? BuildingFireGrowthPerGameMinute * .5f
            : power < HighRiseShrinkPower - .5f ? 0f
            : -HighRiseDecayPerGameMinute * power / HighRiseShrinkPower;
        public float LadderWaterCapacity => Mathf.Max(1f, ladderWaterCapacity);
        /// <summary>사다리 펴기 · 접기 시간(시뮬 초) — 1배속 실제 초 × 재생 배율.</summary>
        public float LadderDeploySimSeconds => Mathf.Max(.1f, ladderDeploySeconds) * PlaybackRate;
        public float LadderStowSimSeconds => Mathf.Max(.1f, ladderStowSeconds) * PlaybackRate;
        public float LadderDeploySeconds => Mathf.Max(.1f, ladderDeploySeconds);
        public float LadderStowSeconds => Mathf.Max(.1f, ladderStowSeconds);
        public float LadderTruckLengthCells => Mathf.Max(.05f, ladderTruckLengthMeters / 20f);
        public float WaterTenderCapacity => Mathf.Max(1f, waterTenderCapacity);
        public float WaterTenderLengthCells => Mathf.Max(.05f, waterTenderLengthMeters / 20f);
        public float WaterTenderParkSpacingCells => Mathf.Max(CityTruckParkSpacingCells, (waterTenderLengthMeters + cityTruckParkGapMeters) / 20f);
        public float TenderHoseCells => Mathf.Max(0f, tenderHoseMeters) / Mathf.Max(1f, CellSizeMeters);
        public int TenderHoseCount => Mathf.Max(0, tenderHoseCount);
        public float TenderLitresPerSecond => Mathf.Max(0f, tenderLitresPerSecond);
        /// <summary>사다리차가 낀 정차 간격(칸) = (사다리차 길이 + 여유) ÷ 20m.</summary>
        public float LadderTruckParkSpacingCells => Mathf.Max(CityTruckParkSpacingCells, (ladderTruckLengthMeters + cityTruckParkGapMeters) / 20f);
        public float LadderPreferWallCells => Mathf.Max(0f, ladderPreferWallMeters) / Mathf.Max(1f, CellSizeMeters);
        public float HighRiseFireChance => Mathf.Clamp01(highRiseFireChance);
        public float HighRiseFireMaxGapSeconds => Mathf.Max(1f, highRiseFireMaxGapSeconds);
        public int HighRiseFireMinFloor => Mathf.Max(1, highRiseFireMinFloor);
        public int HighRiseFireMaxFloor => Mathf.Max(HighRiseFireMinFloor, highRiseFireMaxFloor);
        public float BuildingFireFloorMeters => Mathf.Max(.5f, buildingFireFloorMeters);
        /// <summary>층(1부터) → 불 자리 높이(m).</summary>
        public float FireHeightOfFloor(int floor) => (Mathf.Max(1, floor) - 1) * BuildingFireFloorMeters + BuildingFireFloorMeters * .5f;
        public float HighRiseExtinguishMultiplier => Mathf.Max(0f, highRiseExtinguishMultiplier);

        /// <summary>물 대주기 거리(칸) — 사다리차와 대주는 일반 소방차 사이(차 중심끼리 · 30m 임시).</summary>
        public float LadderSupplyRangeCells => Mathf.Max(0f, ladderSupplyRangeMeters) / Mathf.Max(1f, CellSizeMeters);

        [Tooltip("사다리차 한 대에 동시에 물을 대줄 수 있는 일반 소방차 수(2026-12-23 사람 결정 3대).")]
        [SerializeField] private int ladderSupplierSlots = 3;
        public int LadderSupplierSlots => Mathf.Max(0, ladderSupplierSlots);
        [Tooltip("대주는 호스(두 차를 잇는 직선)가 다른 차 몸에서 이만큼(m) 더 떨어져야 그 자리에 선다. 임시.")]
        [SerializeField] private float ladderHoseClearMeters = .5f;
        public float LadderHoseClearCells => Mathf.Max(0f, ladderHoseClearMeters) / Mathf.Max(1f, CellSizeMeters);

        /// <summary>상자 건물 높이(m · 임시) — 낮음 8 · 고층 40 · 초고층 120.</summary>
        public float BuildingBoxHeightMeters(BuildingHeight height) => Mathf.Max(.5f, height switch
        {
            BuildingHeight.High => buildingBoxHeightHighMeters,
            BuildingHeight.SuperTall => buildingBoxHeightSuperTallMeters,
            _ => buildingBoxHeightLowMeters,
        });

        /// <summary>건물 불이 옮겨 붙을 수 있는 연료인가(초지 · 관목).</summary>
        public bool BuildingIgnites(FuelType fuel)
        {
            if (fuel == null || buildingIgnitesFuels == null) return false;
            foreach (FuelType candidate in buildingIgnitesFuels)
                if (candidate == fuel) return true;
            return false;
        }
    }
}
