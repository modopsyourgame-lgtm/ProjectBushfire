using System;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>맵 생성 시 이 연료가 뽑힐 상대 가중치.</summary>
    [Serializable]
    public class FuelBand
    {
        public FuelType fuel;
        [Min(0f)] public float weight = 1f;
    }

    /// <summary>
    /// 격자 크기·확산 계수·지형 생성 규칙. 전부 인스펙터에서 조정한다.
    /// </summary>
    [CreateAssetMenu(fileName = "SimConfig", menuName = "Bushfire/Sim Config")]
    public partial class SimConfig : ScriptableObject
    {
        /// <summary>저장한 지도 식별자만 런타임 사본에 복원한다. 밸런스/지형 규칙의 값은 바꾸지 않는다.</summary>
        public void RestoreWorldIdentity(int mapSeed, int width, int height)
        {
            if (width < 1 || height < 1 || (long)width * height > 1000000)
                throw new ArgumentOutOfRangeException(nameof(width), "저장된 지도 크기가 비정상이다.");
            seed = mapSeed;
            gridWidth = width;
            gridHeight = height;
        }
        [Header("격자")]
        [SerializeField] private int gridWidth = 200;
        [SerializeField] private int gridHeight = 200;

        [Tooltip("셀 한 변의 실제 크기(m). 200셀 × 20m = 4km")]
        [SerializeField] private float cellSizeMeters = 20f;

        [Header("시간")]
        [Tooltip("확산 틱 간격(시뮬 초).")]
        [SerializeField] private float tickInterval = 0.1f;

        private const float DefaultPlaybackRate = 1f / 3f;

        [Tooltip("임시 — 1배속에서 실시간 1초에 흐르는 시뮬 초. 모든 배속은 이 값에 곱한다.")]
        [SerializeField] private float playbackRate = DefaultPlaybackRate;

        [Header("확산")]
        [Tooltip("열전달 기본계수 (kJ/㎡·초). 연소 셀이 이웃에 붓는 에너지 유량이다.\n" +
                 "확산 속도 전체를 좌우한다.")]
        [SerializeField] private float baseHeatTransfer = 10f;

        [Tooltip("대각선 이웃에 적용할 거리 감쇠. 1/√2 ≈ 0.707")]
        [SerializeField] private float diagonalFactor = 0.707f;

        [Tooltip("연소 강도 감쇠 지수. 착화 직후가 최대이고 소진에 가까울수록 0에 수렴한다.\n" +
                 "0이면 연소 내내 일정(예전 동작). 총 방출량은 자동 보정되므로 " +
                 "값을 올려도 전체 확산 속도는 유지되고 출력만 앞쪽으로 몰린다.")]
        [Min(0f)]
        [SerializeField] private float burnIntensityFalloff = 2f;

        [Tooltip("미착화 셀의 열축적이 초당 빠져나가는 비율(뉴턴 냉각).\n" +
                 "0이면 한 번 쌓인 열이 영원히 남아 느린 유입도 결국 착화한다.\n" +
                 "올릴수록 옆구리·꼬리처럼 유입이 느린 방향이 아예 착화하지 못해 화선이 얇아진다.")]
        // 확산 속도를 바꾸면 이 값도 같은 배수로 움직여야 한다. 축적률과 소산률의 '비'가
        // 화선 모양(LBR)을 정하므로, 한쪽만 바꾸면 옆구리 확산이 통째로 달라진다.
        [Min(0f)]
        [SerializeField] private float heatDissipationRate = 0.004f;

        [Header("경사")]
        [Tooltip("경사 계수 k. 배율 = exp(k × 경사각). 0.069면 10도마다 약 2배.\n" +
                 "0이면 경사를 무시한다(예전 동작).")]
        [SerializeField] private float slopeCoefficient = 0.069f;

        [Tooltip("내리막 배율의 하한. 너무 낮으면 불이 능선을 넘지 못하고 한 골짜기에 갇힌다.\n" +
                 "0.2에서는 초지 착화까지 29초가 걸려 연소 시간 30초와 거의 같아 사실상 멈춘다.")]
        [SerializeField] private float slopeMultiplierMin = 0.45f;

        [Tooltip("오르막 배율의 상한. exp는 급경사에서 폭주하므로 반드시 막아야 한다.")]
        [SerializeField] private float slopeMultiplierMax = 5f;

        [Header("게임 루프")]
        [Tooltip("대기 상태에서 다음 화재가 나기까지의 게임 시간(분). 프로토타입은 짧게.")]
        [SerializeField] private float ignitionIntervalGameMinutes = 2f;

        [Tooltip("발화점의 바람 방향 여유가 이 값(셀) 미만이면 그 자리는 뽑지 않는다.\n" +
                 "여유가 없으면 불이 곧장 맵 밖으로 나가 방화선을 그을 자리가 없다 —\n" +
                 "실측 x=162 발화는 여유 37셀뿐이라 어떤 전술도 성립하지 않았다.\n" +
                 "밸런스가 아니라 불공정한 맵 생성을 막는 값이다.")]
        [SerializeField] private float minIgnitionHeadroomCells = 100f;

        [Tooltip("이 게임 시간(시간)이 지나면 진압 실패로 종료한다.\n" +
                 "실시간 길이는 게임 시간 환산(Fire Time Scale)과 재생 배율에 따라 달라진다.")]
        [SerializeField] private float missionLimitGameHours = 8f;

        [Tooltip("정산 화면에 머무를 수 있는 시간(시뮬 초). 지나면 다음 화재가 " +
                 "자동으로 시작된다. 무한 화재의 유예다. " +
                 "45시뮬초면 게임 18분이다(Fire Time Scale 24 기준). 유예는 1배속으로 흐른다.")]
        [Min(0f)]
        [SerializeField] private float reportGraceSeconds = 45f;

        [Tooltip("마을(건물) 소실 감점의 배율. 이 감점은 규모 상한 밖이다 — " +
                 "상한 안은 불과 싸운 대가이고 이쪽은 지켜야 할 것을 잃은 것이다. " +
                 "1.0은 '층만 바꾸고 크기는 그대로'라는 뜻이다.")]
        [Min(0f)]
        [SerializeField] private float assetLossScale = 1f;

        [Header("유닛 — 대원 자리 보호")]
        [Tooltip("대원이 서 있는 자리 둘레에서 안 타는 셀 비율을 재는 반경(셀). " +
                 "2면 5×5 = 25셀. 복사열이 거리 제곱으로 주므로 좁게 본다.")]
        [Min(1)]
        [SerializeField] private int crewGroundShelterRadiusCells = 2;

        [Tooltip("안 타는 셀 비율이 이 아래면 보호 없음. 어디에 서 있어도 " +
                 "안 타는 셀이 조금은 있으므로 문턱이 필요하다 — 없으면 아무 데나 " +
                 "공짜 보호가 붙는다. 폭 1짜리 선이 대략 0.2다.")]
        [Range(0f, 1f)]
        [SerializeField] private float crewGroundShelterFloor = 0.2f;

        [Tooltip("이 비율 위면 최대 보호. 폭 3짜리 선 한가운데가 대략 0.6이다.")]
        [Range(0f, 1f)]
        [SerializeField] private float crewGroundShelterCeiling = 0.6f;

        [Tooltip("최대 보호 배율. 소방차 방어 살수(0.2)보다 약해야 한다 — " +
                 "물을 뒤집어쓰는 것과 안 타는 땅에 서 있는 것은 다르다. " +
                 "0.5면 생존 17초가 34초다. 버티는 값이 아니라 빠질 시간을 버는 값이다.")]
        [Range(0f, 1f)]
        [SerializeField] private float crewGroundShelterMultiplier = 0.5f;

        [Tooltip("긴급 이탈로 접어 둔 방화선 계획을 얼마나 들고 있나(시뮬 초). " +
                 "0이면 보존하지 않는다 — 이탈이 계획을 지우고 다음 명령이 " +
                 "새 자리를 준다. 지금 기본이 0, 곧 꺼짐이다. " +
                 "여름에 켜면 대원이 죽는다 — 실측 순직 44→66, 점수 26,000→24,116. " +
                 "이탈이 지우던 것이 우연한 안전판이었다. 보존하면 죽은 자리로 " +
                 "되돌아가고, 판당 170번 접었다 펴는 진동이 된다. " +
                 "켤 조건은 계절 시계 도입 후 비화재 계절이다 — 불이 없으면 " +
                 "이탈이 없어 진동할 자리가 없다. 그때 값은 300시뮬초(=120게임분)로, " +
                 "고리 하나가 70~131게임분이므로 한 판 분량이다.")]
        [Min(0f)]
        [SerializeField] private float crewPlanHoldSeconds = 0f;

        [Tooltip("비화재 계절의 계획 보존 시간(시뮬 초). 겨울에는 불이 없어 " +
                 "긴급 이탈이 없으므로 진동할 자리가 없다 — 여름에 이것을 켜면 " +
                 "대원이 죽지만 겨울에는 그 제약이 통째로 사라진다.\n" +
                 "300시뮬초 = 120게임분이고, 고리 하나가 70~131게임분이라 " +
                 "한 판 분량이다.")]
        [Min(0f)]
        [SerializeField] private float crewPlanHoldSecondsOffSeason = 300f;

        [Header("게임 루프 — 계절 시계")]
        // 여름 2,160은 Measure Summer Length 역산으로 정했다. 당시 1배속
        // 기준은 실시간 90분이었다 — 배속은 플레이어가 시간을 줄이는 수단이므로 설계
        // 기준은 배속 없이 잡는다. 비대칭이 이유다: 배속 기준으로 설계하면
        // 1배속 플레이어의 여름이 4배로 늘고 그건 되돌릴 수 없다.
        //
        // 이 값이 코드에 사는 것은 이번이 처음이다. 그전에는 CLAUDE.md에만
        // 있는 결정이었다.
        [Tooltip("여름(화재 계절) 길이(게임 분). 2,160 = 36게임시간.\n" +
                 "이것은 판의 총 길이가 아니라 새 발화를 허가하는 창이다 — " +
                 "창이 닫혀도 진행 중인 판은 끝까지 간다.")]
        [Min(1f)]
        [SerializeField] private float summerGameMinutes = 2160f;

        // M3 플레이에서 겨울을 넘기는 시간이 길어 160게임분으로 줄였다.
        // 방화선은 계절을 넘어 남으므로 여러 겨울에 걸쳐 이어 갈 수 있다.
        [Tooltip("겨울(비화재 계절) 길이(게임 분).\n" +
                 "겨울 전체가 판 하나다 — 판 제한을 안 지난다.")]
        [Min(1f)]
        [SerializeField] private float winterGameMinutes = 160f;

        [Header("게임 루프 — 화재 규모 스케일링")]
        // 기획서의 시즌 진행(1시즌 소형·중형 → 3시즌+ 대형)을 프로토타입 수준으로 옮긴 것.
        // 이게 없으면 모든 화재가 같은 분포에서 뽑혀 3대로 항상 이기거나 항상 진다.
        // 중간이 없으니 상점에 물건이 있어도 살 이유가 생기지 않는다 —
        // 불도저는 원래 후반 도구인데 후반이 존재하지 않는 상태였다.
        // 0.18 → 0.25. 동시 발화 임계를 1.0으로 늦추자 미션 1~5가 전부 "1건 작은 불"로
        // 같아져 배울 것이 없었다. 완승도 미션 5까지 이어졌다.
        //
        // 크기를 가파르게 하면 2건이 오기 전에 물 관리와 배치를 배우는 구간이 생긴다.
        // 0.25면 미션 5에서 규모 2.0, 미션 9에서 상한 2.5에 닿는다(0.18은 미션 9에서 2.44).
        [Tooltip("미션이 한 번 끝날 때마다 규모 계수에 더해지는 값.\n" +
                 "0이면 스케일링을 끈다(모든 화재가 같은 분포).\n" +
                 "올리면 1건 구간 안에서도 난이도가 오른다 — 동시 발화 전까지의 학습 구간.")]
        [SerializeField] private float fireScaleStepPerMission = 0.25f;

        [Tooltip("규모 계수의 상한. 1.0이 첫 화재, 2.5면 연료·바람이 그만큼 세진다.")]
        [Min(1f)]
        // 2.5 → 3.5. 단계 0.25에서는 미션 7에 2.5로 상한에 닿아 7·9·11이 같은 화재가
        // 됐다(실측 무유닛 소실 1103으로 동일). 후반 다양성을 위해 올린다.
        [SerializeField] private float fireScaleMax = 3.5f;

        [Tooltip("규모 계수 1 상승당 발화 주변 연료량에 곱해지는 배율의 증가분.")]
        [SerializeField] private float fireScaleFuelGain = 0.6f;

        [Tooltip("규모 계수 1 상승당 풍속에 더해지는 값. 바람이 세지면 화선이 길어진다.")]
        [SerializeField] private float fireScaleWindGain = 18f;

        // ── 동시 발화는 규모와 독립이다 ──────────────────────────────
        // 예전에는 동시 발화 = 1 + floor((규모 - 1) / 임계)로 규모에서 파생시켰다.
        // 그러면 두 축이 묶여 크기를 만질 때마다 발화 건수가 따라 움직인다 —
        // 실측에서 단계를 0.18 → 0.25로 올리자 2건 전환이 미션 7 → 5로 앞당겨져
        // 절벽을 밀어낸 효과가 그대로 상쇄됐다.
        //
        // 이제 미션 번호로 직접 정한다. 크기와 분산을 따로 튜닝할 수 있다.
        [Tooltip("동시 발화가 2건이 되는 미션 번호(1부터). 이 미션부터 확실히 2건이다.")]
        [Min(1)]
        [SerializeField] private int twoIgnitionMission = 7;

        [Tooltip("동시 발화가 3건이 되는 미션 번호(1부터).")]
        [Min(1)]
        [SerializeField] private int threeIgnitionMission = 11;

        // 계단을 경사로로 만든다. 전환 미션 직전부터 확률이 0에서 100%로 오른다.
        // "가끔 두 곳에서 나는데 아직 감당된다"는 구간이 생기고, 그 경험이
        // 소방차를 더 사야겠다는 판단으로 이어진다.
        [Tooltip("전환 미션 몇 판 전부터 확률적으로 늘어날지.\n" +
                 "2면 전환 2판 전 0%, 1판 전 50%, 전환 미션 100%다.\n" +
                 "0이면 계단(전환 미션에서 갑자기 100%).")]
        [Min(0)]
        // 2 → 4. 램프 2면 확률 구간이 미션 6 하나뿐이라 사실상 계단이다.
        // 4면 미션 4(25%) · 5(50%) · 6(75%)로 퍼져 "가끔 두 곳에서 나는데 아직
        // 감당된다"는 학습 구간이 세 판에 걸친다.
        [SerializeField] private int ignitionRampMissions = 4;

        // ── 연차 축 동시 발화 확률표 (2026-10-02 · 웹 클로드 결정 2 — T3 「판수 선형 1→6」 · 연차5에 3건 롤) ─────
        // 연차 축(candidate B 6단)으로 옮기며 동시 발화를 확정값 {1,1,1,2,2,3}으로 못박았더니 연차3→4에서 판 수가
        // 35.1 → 7.0으로 한 해에 떨어졌다(Probe Year Cliff Decomposition — 100%가 동시 발화 1→2 전환이고 규모는 기여 0).
        // 옛 미션 축의 램프(RollIgnitionStep)가 바로 이 절벽을 셋에 나눠 풀려고 만든 것이었다 — 연차 축에서도 같은
        // 방식으로 「연차마다 2건이 될 확률」을 고정한다. 해 안에서는 확률이 안 변한다(계단형의 뜻 — 해 안에서 난이도가
        // 오르지 않는다 — 과 충돌하지 않는다). 건수 = 1 + [2건 롤] + [3건 롤], 두 롤은 독립이다. 확률이 0이나 1인 해는
        // 난수를 안 뽑는다(첫 발화 자리가 확정값 시절과 자리 하나까지 같다).
        //
        // 값은 「연차1 1건 판수에서 연차6 3건 판수까지 판수가 선형으로 내려간다」는 목표 곡선(T3)에서 거꾸로 푼 것이다 —
        // 연차2~4는 그 연차의 1건·2건 칸으로 p2를, 연차5는 2건 확정 위에 3건 롤 p3를 (5,2)·(5,3) 칸으로 푼다
        // (게임 지도 12345 · 빠름15 · 시드 짝지음 N=384; 값·근거는 CLAUDE.md 「T3 확정」·「연차1→6로 늘렸다」).
        // 처음(2026-10-02 낮)에는 목표를 연차5까지로 잡고 3건 전환을 램프에 안 넣었다 — 근거가 옛 12시드의 1.4배(8.2 → 5.7)였는데
        // 게임 지도에서는 연차5 25.4 → 연차6 12.6 = 2.01배로 다른 걸음(1.17~1.34배)보다 컸다(웹 클로드가 목표를 6까지 늘리라고 정했다).
        // ── 2026-10-05 (웹 클로드 보고 8 결정 Q1 — (ㄴ) 연차5 3건 롤 .14 → .24 · 연차4 불연속은 수용) ─────────────────────
        // 게임 지도 위 직접 한 해 러너(40시드)로 확인하니 판 수가 62.5 · 52.3 · 44.0 · 41.6 · 27.1 · 15.2로 전 연차에서 선형 목표보다 높았고
        // 연차4가 가장 크게 벗어났다(41.6 대 31.8). 원인은 p가 아니다 — <b>연차4부터 헬기가 있어서</b> 같은 동시 2건 판이 연차3의
        // 평균 주기 128게임분에서 66게임분으로 짧아지기 때문이다(p2 = 1이어도 연차4는 ≈35판 아래로 못 간다). 이 불연속은 <b>의도로 둔다</b> —
        // 「새 장비로 숨을 돌리는 해(연차4) → 불이 따라잡는 해(연차5·6)」가 진행 설계로 자연스럽고, p로 못 푸는 것을 억지로 풀지 않는다.
        // 그래서 p2 표(.10 · .20 · .69)는 그대로이고, 꼬리만 고른다: 연차5 3건 롤을 .14 → .24로 올려 연차5가 선형 목표선(24.7)에 붙고
        // 연차4→5 · 5→6 걸음이 비슷해지게 한다. 값의 풀이는 CLAUDE.md 「직접 한 해 러너로 T3를 확인했다 · 돈」.
        [Tooltip("연차 1~6에서 동시 발화가 2건 이상이 될 확률(0~1). 건수 = 1 + [2건 롤] + [3건 롤], 두 롤은 독립. " +
                 "해 안에서는 변하지 않는다. 0이나 1인 해는 난수를 안 뽑는다. 값을 정한 근거는 CLAUDE.md 「T3 확정」.\n" +
                 "★ 연차4(경헬·중형 해금 연차)는 판 수가 연차3과 거의 같은 채로 평평하다 — 헬기가 같은 2건 판을 훨씬 잘 잡아서다" +
                 "(평균 주기 128 → 66게임분). 이 불연속은 p로 못 풀고 <b>의도로 둔다</b>(「새 장비로 숨을 돌리는 해」).")]
        [SerializeField] private float[] yearTwoIgnitionChance = { 0f, 0.10f, 0.20f, 0.69f, 1f, 1f };

        [Tooltip("연차 1~6에서 동시 발화가 3건이 될 확률(0~1, 2건 롤과 독립). 연차5는 2건 확정 위에 3건 롤(0.24 — 연차5를 선형 목표선에 붙이고 " +
                 "연차4→5 · 5→6 걸음을 고르게 한다. 옛 0.14), 연차6은 100%.")]
        [SerializeField] private float[] yearThreeIgnitionChance = { 0f, 0f, 0f, 0f, 0.24f, 1f };

        [Header("항공")]
        // 헬기는 물, 고정익 SEAT는 지연제만 싣는다. 기체가 곧 전술이다(기획서 4장).
        // 물은 지금 타는 불을 끄고, 지연제는 아직 안 탄 곳을 못 타게 한다 — 사고방식이 반대다.
        [Tooltip("경헬기 물탱크(L).")]
        [SerializeField] private float lightHeliWater = 900f;

        [Tooltip("중형 헬기 물탱크(L).")]
        [SerializeField] private float mediumHeliWater = 3000f;

        [Tooltip("고정익 SEAT 지연제 탑재량(L).")]
        [SerializeField] private float seatRetardant = 3000f;

        [Tooltip("항공기 이동 속도(셀/시뮬초) — 기종별 값이 0인 기종의 <b>공통 기본값</b>.\n" +
                 "실측(2026-09-21 Probe Unit Speeds (measured)): 22 = 55셀/게임분 = 게임시간 66km/h로 도로 위 소방차(25셀/초 · 75km/h)보다 " +
                 "느리다. 헬기 실제 200~250 · SEAT 250~300 · LAT 500~650km/h. 기종별로 가르는 값은 아래 넷이고, 이 값은 그 넷의 " +
                 "바탕이라 죽은 필드가 아니다 — 기종별 값을 0으로 두면 이 값이 쓰인다.")]
        [SerializeField] private float aircraftSpeedCellsPerSecond = 22f;

        [Tooltip("경헬기 속도(셀/시뮬초). 0이면 공통 기본값(aircraftSpeedCellsPerSecond). 2026-12-26 사람 확인 「너무 빠르다」로 73 → 38(1배속 실제 초속 약 250m). 도로 위 소방차(25칸 · 167m/s)보다는 빠르게.")]
        [SerializeField] private float lightHeliSpeedCellsPerSecond = 38f;

        [Tooltip("중형 헬기 속도(셀/시뮬초). 0이면 공통 기본값.")]
        [SerializeField] private float mediumHeliSpeedCellsPerSecond = 36f;

        [Tooltip("SEAT 속도(셀/시뮬초). 0이면 공통 기본값.")]
        [SerializeField] private float seatSpeedCellsPerSecond = 0f;

        [Tooltip("LAT 속도(셀/시뮬초). 0이면 공통 기본값.")]
        [SerializeField] private float latSpeedCellsPerSecond = 60f;

        [Tooltip("헬기 물 투하 한 번의 반경(셀). 반경 안 연소 셀에 탱크의 물을 고르게 나눠 붓는다 — 단계 진압 규칙 그대로.\n" +
                 "탱크를 한 번에 비운다 — 왕복 대기가 실제 제약이다.")]
        [SerializeField] private float aerialDropRadiusCells = 2f;

        [Tooltip("재급수·재적재에 걸리는 시간(시뮬초). 왕복 대기의 핵심이다.")]
        [SerializeField] private float aircraftReloadSeconds = 12f;

        // 기획서 6장: 지연제 = 미착화 셀 착화임계 ×3, 6시간 지속.
        [Tooltip("지연제가 착화 임계에 곱하는 배율. 3이면 세 배로 안 붙는다.")]
        [Min(1f)]
        [SerializeField] private float retardantIgnitionMultiplier = 3f;

        [Tooltip("지연제가 완전히 사라지기까지의 게임 시간(시간). 기획서 기준 6시간.")]
        [Min(0.1f)]
        [SerializeField] private float retardantGameHours = 6f;

        [Tooltip("SEAT 한 번 살포로 덮는 선의 폭(셀).")]
        [Min(1)]
        [SerializeField] private int retardantLineWidth = 3;

        // 임계만 올리는 모델로는 띠가 불을 세우지 못한다(실측: x12에서도 소실 3.6% 감소).
        // 열이 계속 쌓이므로 임계를 몇 배로 올리든 결국 넘기 때문이다.
        // 그래서 들어오는 열 자체를 깎는 축을 따로 둔다 — 수분과 같은 자리에 곱해진다.
        // 실측(12시드·미션11·480분): 임계 x3만으로는 소실 -10%에 그친다.
        // 붙잡기는 하지만(막아낸 6,988셀) 놓아 준다 — 열이 계속 쌓이므로
        // 임계를 x12까지 올려도 결과가 안 바뀐다. 강도가 아니라 모델의 문제였다.
        // 감쇠 0.6 + 차단 0.3으로 바꾸면 같은 조건에서 소실 -39%가 된다.
        [Tooltip("지연제가 들어오는 열을 깎는 비율. 1이면 열이 전혀 안 쌓인다.")]
        [Range(0f, 1f)]
        [SerializeField] private float retardantHeatDampFactor = 0.6f;

        [Tooltip("지연제가 남아 있는 동안 아예 착화 불가로 볼 농도. 0이면 이 규칙을 안 쓴다.")]
        [Range(0f, 1f)]
        [SerializeField] private float retardantBlockConcentration = 0.3f;

        [Tooltip("지연제를 뿌린 셀 하나에 드는 양(L).")]
        [Min(0.01f)]
        [SerializeField] private float retardantLitresPerCell = 25f;

        // 출격 1회당 과금이다. 왕복마다 붙으므로 "몇 번 부를까"가 판단이 된다.
        // 물 비용·소실 감점과 같은 상한 아래 묶는다 — 규모가 커서 생긴 비용이기 때문이다.
        //
        // 값의 근거(실측): 480분 판에서 기체 하나가 47회 왕복한다. 재적재 12초와
        // 왕복 시간이 그렇게 만든다. 판 점수가 3,000~4,000 규모이므로,
        // 처음 넣었던 120/300/600으로는 판당 출격료가 11,000~28,000이 되어
        // 언제나 감점 상한(55%)에 붙어 버렸다. 상한에 붙은 비용은 몇 번을 부르든
        // 결과가 같아서 비용이 아니다 — 오히려 스팸이 최적이 된다.
        //
        // 지금 값이면 8시간 내내 굴릴 때 점수의 70% 가까이가 날아가고,
        // 스무 번쯤 부르면 남는다. 그래야 "몇 번 부를까"가 계산이 된다.
        // 헬기는 급수 왕복으로 계속 일하므로 "출격 횟수"가 왕복 한 번이 아니라
        // 물 한 번 붓는 것이 됐다. 회당 과금하면 열심히 쓸수록 손해가 되어
        // 세워 두는 것이 최적이 된다. 그래서 불도저와 같은 시간당 임차로 바꾼다.
        // 실제 운용도 헬기는 시간당, 고정익은 드롭당 과금이다.
        [Tooltip("경헬기 시간당 임차료(점수). 놀려도 나간다.")]
        [SerializeField] private float lightHeliHireCostPerGameHour = 60f;

        [Tooltip("중형 헬기 시간당 임차료(점수).")]
        [SerializeField] private float mediumHeliHireCostPerGameHour = 140f;

        [Tooltip("고정익 SEAT 출격 1회 비용(점수).")]
        [SerializeField] private float seatSortieCost = 60f;

        [Tooltip("LAT 출격 1회 비용(점수). 가장 비싸다.")]
        [SerializeField] private float latSortieCost = 150f;

        // 바람 일변화. 기획서의 "아침 약함 → 오후 2~4시 최고조 → 야간 하락"을
        // 풍속에 곱하는 곡선으로 옮긴 것이다.
        //
        // 이게 있어야 "강풍 시 이륙 불가"가 판단이 된다. 바람이 판 내내 상수이면
        // 임계를 넘는 순간 그 판은 항공기가 통째로 없는 것과 같아서, 고를 것이 없다.
        [Tooltip("화재 발생 시각(0~24). 판 안에서 어느 시간대를 지나는지를 정한다.")]
        [Range(0f, 24f)]
        [SerializeField] private float missionStartHour = 10f;

        [Tooltip("바람이 가장 센 시각(0~24). 실제 산불도 오후 2~4시가 최고조다.")]
        [Range(0f, 24f)]
        [SerializeField] private float windPeakHour = 15f;

        // 진폭은 "바람이 얼마나 극적으로 오르내리는가"만 담당한다.
        // 이륙 가능 시간은 진폭이 아니라 aircraftMaxWindSpeed로 조절한다 —
        // 판 평균으로 정규화해 두어서, 임계가 판 평균과 같으면 이륙 가능 비율이
        // 곡선의 모양만으로 정해지고 진폭과 무관해진다(실측: 0.35/0.5/0.65 전부 39%).
        [Tooltip("일변화 진폭. 0이면 예전처럼 판 내내 상수다.")]
        [Range(0f, 0.9f)]
        [SerializeField] private float windDiurnalAmplitude = 0.5f;

        [Tooltip("LAT(대형 고정익) 물 탑재량(L). 실제 B737·C-130 개조 기종이 15,000L급이다.")]
        [Min(1f)]
        [SerializeField] private float latWater = 15000f;

        [Tooltip("LAT 살포 폭(셀).")]
        [Min(1)]
        [SerializeField] private int latLineWidth = 3;

        [Tooltip("LAT가 선 한 칸을 지나며 쓰는 물(L). 탑재량 나누기 이 값이 선의 길이다.")]
        [Min(1f)]
        [SerializeField] private float latLitresPerCell = 250f;

        // LAT가 물량으로 결정타가 될 수는 없다(실측: 셀당 물을 10배로 올려도
        // 소실이 안 움직였다). 헬기 2기가 판당 18만L를 붓는데 LAT는 3만L다.
        // 그래서 효과의 종류를 바꾼다 — 흠뻑 적신 띠는 잠시 불을 못 넘게 한다.
        // 지연제와 같은 축이고 지속만 짧다. 물은 마르고 지연제는 남는다.
        [Tooltip("LAT 물 띠가 착화를 막는 시간(게임 분). 0이면 이 효과를 안 쓴다.")]
        [Min(0f)]
        [SerializeField] private float latWetBlockGameMinutes = 45f;

        [Tooltip("LAT 라인 살수의 수분 상승량. 적셔서 못 붙게 하는 것이 주 효과다. 스쿠퍼의 투하도 이 값을 쓴다.")]
        [Min(0f)]
        [SerializeField] private float latMoistureGain = 60f;

        [Tooltip("기지 재적재형 고정익이 투하 뒤 선회 대기할 최소 잔량 비율(0~1). 이보다 낮으면 기지로 복귀한다.")]
        [Range(0.01f, 1f)]
        [SerializeField] private float fixedWingLoiterMinLoadFraction = 0.5f;

        [Tooltip("고정익 선회 반경(셀). 임시 — 플레이로 선회 위치와 읽기 쉬운지 확인한다.")]
        [Min(1f)]
        [SerializeField] private float fixedWingLoiterRadiusCells = 30f;

        // ── 스쿠퍼 (물 퍼 오는 고정익) ──────────────────────────────────
        // ★ 이 절의 수치는 전부 <b>임시</b>다. 적재 6,000L · 순항 100셀/초 · 급수 12초는 2026-11-03에 사용자가 정한 값이고,
        // 활주 속도와 임차료는 거기서 따라 나온 값이다. 밸런스 벤치를 돌려 정한 것이 아니며 M5 밸런스에서 다시 본다.
        //
        // 투하는 LAT과 같은 물 띠 방식이다 — 폭(latLineWidth) · 셀당 물(latLitresPerCell) · 수분 상승(latMoistureGain) ·
        // 착화 차단 시간(latWetBlockGameMinutes)을 LAT 값 그대로 쓴다. 같은 방식의 같은 값을 두 번 적지 않으려고 스쿠퍼용
        // 사본을 두지 않았다. 달라지는 것은 한 번에 싣는 양뿐이다 — 셀당 250L면 6,000L는 24칸이고 LAT(15,000L)은 60칸이다.
        [Tooltip("스쿠퍼 물 탑재량(L). 임시 — M5 밸런스에서 다시 본다. 실제 CL-415급 소방 비행정이 6,000L대다. " +
                 "투하는 LAT과 같은 물 띠 방식이라 탑재량 ÷ LAT 셀당 물(latLitresPerCell)이 한 번에 긋는 선의 길이다.")]
        [Min(1f)]
        [SerializeField] private float scooperWater = 6000f;

        [Tooltip("스쿠퍼 순항 속도(셀/시뮬초). 임시 — M5 밸런스에서 다시 본다. 0이면 공통 기본값(aircraftSpeedCellsPerSecond). " +
                 "수면을 스칠 때의 활주 속도는 아래 별도 값이다.")]
        [SerializeField] private float scooperSpeedCellsPerSecond = 45f;

        [Tooltip("스쿠퍼가 이동 배율 1에서 수면을 스치며 만재까지 채우는 시간(시뮬초). 임시 — M5 밸런스에서 다시 본다. " +
                 "수면 급수에는 이동 배율이 적용된다(0.5면 두 배). 기지 재적재는 이 값 그대로다.")]
        [Min(0.1f)]
        [SerializeField] private float scooperScoopSeconds = 12f;

        // 활주 속도 × 급수 시간 = 만재까지 달려야 하는 수면의 길이다. 이 곱이 곧 「충분히 긴 직선 구간」의 정의라서
        // 구간 최소 길이를 따로 두지 않는다(ScooperMinRunCells). 값은 실제 소방 비행정의 급수 활주(약 410m ≈ 20셀 · 12초)에서 잡았다.
        [Tooltip("스쿠퍼가 수면을 스치는 활주 속도(셀/시뮬초). 임시 — M5 밸런스에서 다시 본다. 급수 시간 동안 이 속도로 달리므로 " +
                 "<b>이 값 × 급수 시간이 곧 필요한 직선 수면의 길이</b>(최소 급수 구간)다. 지도에 그만큼 곧은 수면이 없으면 스쿠퍼 명령은 거부된다.")]
        [Min(0.1f)]
        [SerializeField] private float scooperSkimSpeedCellsPerSecond = 1.7f;

        [Tooltip("스쿠퍼 시간당 임차료(점수). 임시 — M5 밸런스에서 다시 본다. 헬기처럼 계속 일하는 기체라 출격당이 아니라 시간당이고, " +
                 "놀려도 나간다. 중형 헬기(140)와 같은 값에서 시작했다.")]
        [SerializeField] private float scooperHireCostPerGameHour = 140f;

        // 헬기는 기지로 안 돌아온다. 가까운 물에서 퍼 올려 바로 되돌아간다.
        // 그래서 왕복 거리가 유일한 제약이고, 계속 일하는 유닛이 된다.
        //
        // 급수는 소방차와 같이 초당 일정량씩 차오른다. 예전에는 "N분 기다린 뒤 만재"
        // 였는데, 그러면 탱크가 세 배인 중형 헬기와 경헬기의 급수 시간이 같아져
        // 적재량이 왕복 시간에 실리지 않았다. 걸리는 시간(분)이 아니라 속도(L/s)를
        // 노출하는 이유도 같다 — 탱크 용량을 바꾸면 급수 시간이 따라 움직여야 한다.
        [Tooltip("경헬기가 수면에서 물을 퍼 올리는 속도(초당 L). 900L 기준 만재까지 약 8초.")]
        [Min(1f)]
        [SerializeField] private float lightHeliScoopLitresPerSecond = 112.5f;

        // 중형 200L/s(만재 15초)로 잡았다가 375L/s(8초)로 되돌렸다.
        // 대형 화재 12시드·480분 실측(중앙값, 중형 2기):
        //   7.5초(예전 타이밍)  소실 3,040 · 진화 415
        //   8초                소실 3,040 · 진화 394   ← 채택. 예전과 사실상 동등
        //   15초               소실 3,183 · 진화 256   ← 진화 -38%
        //
        // 이유는 구조적이다. 항공기 속도 22셀/초면 수면 왕복이 편도 2~3초라
        // 급수 시간이 헬기 사이클의 지배항이 된다. 15초로 두면 사이클이 -35%가 되어,
        // 헬기에 재출격 대기를 걸었다가 되돌렸던 것(진화 365 → 29)과 같은 축이 된다.
        // 탱크가 세 배라고 급수도 세 배로 걸리게 하면 시간당 임차료와 이중 과금이다.
        // 경헬기는 8초로 두어도 비용이 없다(소실 3,381 대 3,380 · 진화 204 대 208).
        [Tooltip("중형 헬기가 물을 퍼 올리는 속도(초당 L). 3,000L 기준 만재까지 약 8초.")]
        [Min(1f)]
        [SerializeField] private float mediumHeliScoopLitresPerSecond = 375f;

        [Tooltip("도착했더니 불이 옮겨갔을 때 다시 겨눌 반경(셀).")]
        [Min(0f)]
        [SerializeField] private float aircraftRetargetRadiusCells = 25f;

        // 재출격 대기. 한 번 투하하고 나면 정비·급유·재적재로 한동안 못 뜬다.
        // 이게 항공기의 주 제약이다 — 바람은 외부 상태라 플레이어가 고를 수 없어
        // "지금 못 쓴다"가 판단이 아니라 기다림이 된다. 대기 시간은 내가 부른
        // 결과이므로 "지금 쓸까 아껴둘까"가 된다.
        //
        // 판 8시간(480게임분) 기준 기체당 3~5회가 목표다. 왕복이 10분쯤 걸리므로
        // 480 / (10 + 대기) 가 출격 횟수가 된다.
        [Tooltip("경헬기 재출격 대기(게임 분). 가장 짧다.")]
        [Min(0f)]
        [SerializeField] private float lightHeliTurnaroundGameMinutes = 90f;

        [Tooltip("중형 헬기 재출격 대기(게임 분).")]
        [Min(0f)]
        [SerializeField] private float mediumHeliTurnaroundGameMinutes = 110f;

        [Tooltip("고정익 SEAT 재출격 대기(게임 분). 지연제 재적재가 가장 오래 걸린다.")]
        [Min(0f)]
        [SerializeField] private float seatTurnaroundGameMinutes = 120f;

        [Tooltip("대형 공중급수기 재적재(게임 분). 2026-12-26 170 → 24(1배속 약 3분) — 산불에 도움이 안 된다는 사람 확인.")]
        [Min(0f)]
        [SerializeField] private float latTurnaroundGameMinutes = 24f;

        // 강풍 금지는 남기되 가끔 오는 사건이어야 한다.
        // 115면 미션 11에서만, 판의 14%가 묶인다(나머지 미션은 0%).
        // 105로 두면 61%가 묶여 주 제약이 돼 버린다 — 그건 재출격 대기의 몫이다.
        //
        // 주의: 이 값은 진폭에 민감하다. 임계가 곡선의 꼭대기 근처라서,
        // 미션 11에서 진폭 0.35면 0% · 0.5면 14% · 0.65면 32%가 된다.
        // 임계가 판 평균에 있을 때(105)와 반대다 — 그쪽은 진폭과 무관했다.
        // 진폭을 바꾸면 이 값도 같이 다시 잡을 것. 그래야 그 미션에서 판의 39%가
        // 이륙 가능해진다 — 아침 2.6시간과 저녁 0.6시간이고, 오후 피크에는 못 뜬다.
        // 초반 미션은 기본 풍속이 낮아 제약을 거의 안 받는다(미션 7까지 100%).
        //
        // 75로 두면 미션 5부터 판 내내 못 뜬다. 그때는 "언제 부를까"가 아니라
        // "이 판은 항공기가 없다"가 되어 고를 것이 없어진다.
        [Tooltip("이 풍속을 넘으면 항공기가 못 뜬다. 판 평균 풍속 근처여야 판단이 생긴다.")]
        [SerializeField] private float aircraftMaxWindSpeed = 115f;

        [Header("포인트 — 성과")]
        // 6 → 18. 목표가 활성 화선으로 한정되면서 진화 셀 하나가 통제율 +1셀을 정확히
        // 의미하게 됐다. 셀의 의미가 커졌으므로 단가도 올린다.
        //
        // 45까지 올리면 미션 11이 3,046으로 예전 규모에 정확히 닿지만 쓰지 않는다.
        // 소형 화재는 통제 비율이 높아(제곱근 0.69) 단가 인상이 눌리지 않기 때문에
        // 미션 3이 2,967로 부풀어 대형과 같아진다 — 규모 격차가 1.03배로 사라진다.
        // 18에서는 미션 3 1,731 / 미션 11 2,625로 격차가 1.52배이고, 조정 전 1.38배보다
        // 오히려 선명하다.
        //
        // 18 → 3 (2026-09-16). 진화 셀 수가 성과의 36%였고 불이 클수록 늘어(진화 셀 ↔ −소실 −0.58) 점수가 「오래 싸운 판」을
        // 따랐다(성과 ↔ −통제 시각 −0.84). 수익에 판 전체 통제 시각 계수를 곱하고 소실 감점을 성과로 옮긴 위에서 단가를
        // 18·12·9·6·3·0으로 훑어, 성과 ↔ −통제 시각이 양수로 넘어가고(+0.02) 성과 ↔ 진화 셀이 0 근처(+0.06)에 머무는 자리가
        // 3이었다 — 진화 비중 13%, 「지배하지 않되 값은 붙는다」. 6분의 1이다. 절대적 근거가 아니라 12시드 순위상관 둘을
        // 같이 만족하는 자리로 정한 값이다(Probe Score Rank · CLAUDE.md 「점수 구조 진단」).
        [Tooltip("진화한 셀 하나당 점수. 주된 점수원이 아니다(2026-09-16부터 3) — 수익 × 통제 시각 계수가 주항이다.\n" +
                 "올릴 때는 성과 ↔ −통제 시각이 다시 음수로 가는지 볼 것(Probe Score Rank).")]
        [SerializeField] private float pointsPerSuppressedCell = 3f;

        [Tooltip("진화 점수에 곱할 통제 비율의 지수. 비율 = 진화 ÷ (진화 + 소실).\n" +
                 "0이면 비율을 무시한다(절대 셀 수). 1이면 비율을 그대로 곱한다.\n" +
                 "0.5(제곱근)면 완만해져 큰 불을 일부만 막아도 성과가 남는다.\n\n" +
                 "이게 없으면 늦게 도착할수록 끌 셀이 많아져 점수원 자체가 커진다 —\n" +
                 "감점으로 누르면 부분 점수제가 무너지고, 풀면 늦게 가는 게 최적이 된다.\n" +
                 "비율로 바꾸면 '얼마나 많이 껐나'가 아니라 '불의 몇 %를 막았나'가 성과가 되어\n" +
                 "그 딜레마 자체가 사라진다.")]
        [Range(0f, 1f)]
        [SerializeField] private float containmentRatioExponent = 0.5f;

        [Tooltip("불 가장자리에서 이 걸음 수 안에 있는 미착화 가연지를 '지킨 땅'으로 센다.\n" +
                 "화재 반경에 비례시키면 큰 불에서 맵 전체가 잡혀 점수를 지배한다.")]
        [Min(0)]
        [SerializeField] private int protectedBandCells = 15;

        [Tooltip("지킨 가연 셀 하나당 점수. 띠 면적이 수천 셀이라 단가는 낮아야 보조로 남는다.")]
        [SerializeField] private float pointsPerProtectedCell = 0.3f;

        [Tooltip("최초 도달 보너스의 최대치. 즉시 도달하면 이 값, 늦을수록 0에 수렴.\n" +
                 "불을 5셀일 때 잡으면 끌 셀 자체가 없다 — 그때의 성과는 속도 그 자체다.\n" +
                 "이 값이 작으면 늦게 가서 크게 키운 판이 항상 이긴다.")]
        [SerializeField] private float arrivalBonusMax = 1000f;

        [Tooltip("도달 보너스가 0이 되는 시각(게임 분).")]
        [SerializeField] private float arrivalBonusZeroAtGameMinutes = 30f;

        // ── 통제 보너스 ───────────────────────────────────────────
        // 실제 소방은 "50% contained"로 진척을 잰다. 완전 통제는 그 끝일 뿐이다.
        // 부분 점수제를 둘레에도 적용하는 항목이다.
        //
        // 억제 보너스(잠재 규모 대비 얼마나 안 키웠나)는 제거했다. 잠재 규모는
        // 발화점 반경 12셀의 평균 연료 강도로 '추정'한 값이라, 도로·하천·수분처럼
        // 실제로 불을 제약하는 것들을 못 본다. 그 추정 오차가 그대로 점수가 됐다 —
        // 진화 3셀·소실 0인 판이 잠재 5,000셀로 잡혀 보너스만 2,699점을 가져갔다.
        // 같은 이유로 보너스에 잠재 규모를 곱하던 배수도 없앴다.
        // 남은 항목은 전부 실측값이다.
        [Tooltip("통제율 100%일 때 받는 보너스. 통제율에 비례해 지급된다.")]
        [SerializeField] private float containmentFractionBonusMax = 400f;

        // ── 기여도 게이트 ─────────────────────────────────────────
        // 통제율과 지킨 땅은 '결과' 지표라, 그 결과가 플레이어 덕인지 운인지
        // 구분하지 않는다. 불이 3셀에서 저절로 잦아든 판도 통제율 100%다.
        //
        // 그래서 결과 기반 항목에 '실제로 한 일'의 양을 곱한다.
        // 비율(진화 ÷ 손댄)로는 이 문제가 안 잡힌다 — 3셀을 다 진화하면 비율도 100%다.
        // 잡아야 하는 것은 비율이 아니라 절대량이다.
        // 150 → 80. 목표를 활성 화선으로 한정하면서 "제대로 일한 판"의 진화 셀 수가
        // 미션 11 중앙값 328 → 93으로 줄었다. 꼬리 셀을 끄던 허수가 빠진 것이라 소실은
        // 그대로다(19,109 → 19,009). 기준선 150은 그 허수를 세던 시절의 값이므로 같이
        // 내려야 한다 — 안 내리면 제대로 일한 판이 게이트 0.62만 받는다.
        [Tooltip("기여도 게이트가 1.0에 도달하는 작업량(진화 셀 + 방화선 셀).\n" +
                 "이보다 적게 일한 판은 결과 기반 보너스를 비례해서만 받는다.\n" +
                 "목표 선택 규칙을 바꾸면 이 값도 함께 재야 한다.")]
        [Min(1f)]
        [SerializeField] private float contributionReferenceCells = 80f;

        // 0인 이유는 측정 결과다. 추격 60 고정으로 확산 억제만 켜고 껐을 때
        // 소실 차이가 12345 m9 −0.3%, m11 +1.0%로 부호조차 섞였다. 소방차 3대
        // 5,000L로는 화선 폭만큼 연속된 젖은 띠를 못 만들어 불이 그냥 옆으로 돈다.
        // 넓은 선을 긋는 것은 방화선·불도저의 몫이다.
        //
        // 확산 억제 '행동'은 남겼다 — 극한 화선 앞에서 소방차에게 갈 곳을 주는 것이
        // 방치를 푼 장치다. 다만 소실을 못 줄이는 행동에 점수를 붙이면
        // "성과는 실제로 한 일에 붙는다"는 원칙이 깨지므로 크레딧만 뗐다.
        //
        // 플레이어가 젖은 띠를 의도적으로 긋는 전술이 쓸모 있다고 나오면 되살린다.
        // 위 측정은 자동 소방차만 본 것이라 그 경우는 검증하지 않았다.
        [Tooltip("확산 억제(예방 살수)로 적신 셀을 기여도에 얼마로 칠지.\n" +
                 "0이면 인정하지 않는다. 자동 소방차 기준으로는 소실 감소가\n" +
                 "측정되지 않아 0이다 — 올리기 전에 벤치로 효과부터 확인할 것.")]
        [Range(0f, 1f)]
        [SerializeField] private float contributionWetWeight = 0f;

        // 전원 생환 보너스는 없앴다. 대원이 사는 것은 기본값이지 성과가 아니다 —
        // 보너스와 감점이 이중으로 걸리면 작은 판에서 보너스가 성과의 대부분을 차지한다.
        // 순직했을 때 감점만 치른다.

        [Tooltip("물 1L당 차감 점수.")]
        [SerializeField] private float waterCostPerLitre = 0.02f;

        [Header("포인트 — 손실 감점")]
        [Tooltip("잃은 셀 하나당 감점(연료의 감점 배수를 곱한 값 기준).\n" +
                 "소진뿐 아니라 아직 타는 중인 셀도 포함한다 — 이미 잃은 땅이다.\n" +
                 "이게 없으면 불을 키울수록 끌 셀이 늘어 늦게 갈수록 점수가 높아진다.")]
        [SerializeField] private float lostCellPenalty = 5f;

        [Tooltip("물 비용 + 소실 감점이 성과(합계×배율)에서 가져갈 수 있는 최대 비율.\n" +
                 "0.55면 아무리 크게 태워도 성과의 45%는 남는다 — 부분 점수제의 바닥이다.\n" +
                 "이 상한이 없으면 대형 화재에서 감점이 성과를 통째로 지워 0점이 된다.")]
        // 상한 기준이 '성과'에서 '최대 가능 수익'으로 바뀌면서 1을 넘길 이유가
        // 생겼다. 예전 Range(0,1)로는 2.0을 넣어도 1.0으로 잘려, 스윕 표에서
        // 2.0과 4.0 줄이 1.0과 <완전히 같은 값>으로 나왔다.
        [Range(0f, 4f)]
        [SerializeField] private float lostPenaltyCapFraction = 0.55f;

        [Tooltip("발화점에서 이 반경(셀) 안의 소실만 감점한다.\n" +
                 "3대로 맵 전체를 방어할 수는 없다 — 맵 반대편이 탄 것은 지형 규모의 재난이지\n" +
                 "진화 작전의 실패가 아니다. 60셀 = 1.2km.")]
        [SerializeField] private float lostAssessRadiusCells = 60f;
        // 감점은 난이도 배율을 곱하지 않는다. 어려운 불이었다고 순직이 덜 무거워지지 않는다.
        // 이 둘은 규모가 아니라 실책이므로 화재 규모 비용 상한 밖에서 따로 뺀다.
        // 실측 기준 한 판이 1,500~2,400점이다. 순직 1명이 판의 절반을 날리는 무게로 잡았다.
        // 도달 보너스와 진화 단가를 낮추면 성과 규모가 줄므로 이 둘도 같이 내려야 한다 —
        // 안 그러면 감점이 성과보다 커져 통제 실패가 전부 0점이 된다.
        [Tooltip("대원 1명 순직당 감점. 기획서상 가장 무거운 손실이므로 차량보다 커야 한다.")]
        [SerializeField] private float crewDeathPenalty = 1000f;

        [Tooltip("소방차 1대 소실당 감점. 대원 순직보다는 가볍게 둔다.")]
        [SerializeField] private float truckLossPenalty = 700f;

        [Header("포인트 — 난이도 배율")]
        // 배율 = 1 + Σ(가중치 × 항목점수). 항목점수는 전부 0~1로 정규화한다.
        // 가중치 합이 곧 최대 가산치다(1.0 + 3.0 = 4.0).
        //
        // 정규화 구간(lo~hi)은 실측 분포에서 뽑았다. Run Difficulty Bench 참조.
        // lo 이하면 0점, hi 이상이면 1점. 중앙값이 0.33 근처에 오도록 잡아야
        // 배율 중앙값이 2.0이 된다.
        [Tooltip("소방서에서 먼 정도. 가중치.")]
        [SerializeField] private float difficultyDistanceWeight = 1.0f;

        [Tooltip("주변 연료가 센 정도(잠재 규모). 가중치.")]
        [SerializeField] private float difficultyFuelWeight = 0.9f;

        [Tooltip("경사와 접근성. 가중치.")]
        [SerializeField] private float difficultyTerrainWeight = 0.8f;

        [Tooltip("강풍·급수원 거리 등 조건. 가중치.\n" +
                 "풍속이 고정값인 동안에는 판마다 거의 변하지 않으므로 작게 둔다.")]
        [SerializeField] private float difficultyConditionWeight = 0.3f;

        [Tooltip("발화점~소방서 거리(셀)의 정규화 구간.")]
        [SerializeField] private float distanceLoCells = 71f;
        [SerializeField] private float distanceHiCells = 122f;

        [Tooltip("주변 평균 연료 강도 계수의 정규화 구간. 초지 0.4 / 관목 0.8 / 유칼립투스 1.5")]
        [SerializeField] private float fuelLoIntensity = 0.68f;
        [SerializeField] private float fuelHiIntensity = 1.5f;

        [Tooltip("주변 평균 경사(도)의 정규화 구간.")]
        [SerializeField] private float slopeLoDegrees = 25f;
        [SerializeField] private float slopeHiDegrees = 42f;

        [Tooltip("가장 가까운 도로·하천까지 거리(셀)의 정규화 구간. 멀수록 접근이 어렵다.")]
        [SerializeField] private float accessLoCells = 6.8f;
        [SerializeField] private float accessHiCells = 40f;

        [Tooltip("지형 점수에서 경사가 차지하는 비중. 나머지는 접근성.")]
        [Range(0f, 1f)]
        [SerializeField] private float slopeShareOfTerrain = 0.6f;

        [Tooltip("배율의 하한과 상한.")]
        [SerializeField] private float difficultyMultiplierMin = 1.0f;
        [SerializeField] private float difficultyMultiplierMax = 4.0f;

        [Tooltip("조건 항목 하나당 조건 점수 가산치. 항목 3개라 0.34면 전부 걸릴 때 1.0이다.")]
        [SerializeField] private float conditionStep = 0.34f;

        [Tooltip("강풍으로 치는 풍속 기준.")]
        [SerializeField] private float strongWindThreshold = 55f;

        [Tooltip("이 거리(셀)보다 급수원이 멀면 조건 난이도가 하나 붙는다.")]
        [SerializeField] private float noWaterNearbyCells = 40f;

        [Tooltip("이 잠재 규모(0~1) 이상이면 조건 난이도가 하나 붙는다.")]
        [SerializeField] private float highPotentialThreshold = 0.75f;

        [Header("화재 강도 (Byram)")]
        [Tooltip("시뮬 1초가 게임상 몇 초에 해당하는지. 확산 속도를 화재의 물리 단위로 환산할 때도 쓴다.")]
        [SerializeField] private float fireTimeScale = 12f;

        [Tooltip("연료 발열량 H (kJ/kg). 식생은 대체로 18,600 근처다.")]
        [SerializeField] private float heatYieldKjPerKg = 18600f;

        [Tooltip("연료량 1단위당 실제 질량 (kg/m²). 초지 4단위 → 1.4kg/m².")]
        [SerializeField] private float fuelLoadKgPerUnit = 0.35f;

        [Tooltip("플레이어가 직접 놓은 불처럼 이웃이 없을 때 쓸 확산 속도(m/s).")]
        [SerializeField] private float defaultSpreadRate = 0.05f;

        [Tooltip("확산 속도 상한(m/s). 3 m/s면 시속 10.8km로, 극한 산불 화두의 실측 상한 근처다.")]
        [SerializeField] private float maxSpreadRate = 3f;

        [Tooltip("Play 시작 후 이 개수만큼 착화 계산 과정을 Console에 찍는다. 0이면 끔.")]
        [SerializeField] private int intensitySampleLogCount = 5;

        [Tooltip("확산 속도를 이 간격(시뮬초)마다 무조건 찍는다. 0이면 끔.\n" +
                 "튜닝의 유일한 기준이므로 조건 없이 나와야 한다.")]
        [SerializeField] private float macroSpreadLogInterval = 5f;

        [Tooltip("순간 확산 속도를 재는 창의 길이(시뮬초). 짧으면 튀고 길면 둔해진다.")]
        [SerializeField] private float spreadWindowSeconds = 10f;

        [Tooltip("측정 모드에서 맵 전체를 채울 연료. 보통 관목.")]
        [SerializeField] private FuelType measurementFuel;

        [Tooltip("강도 등급 경계 (kW/m). 낮음 | 중간 | 높음 | 극한")]
        [SerializeField] private float intensityModerateThreshold = 500f;
        [SerializeField] private float intensityHighThreshold = 3000f;
        [SerializeField] private float intensityExtremeThreshold = 7000f;

        [Header("진화 — 단계 진압 (물이 쌓이면 강도 등급이 한 칸씩 내려간다)")]
        // <b>단계 진압 (2026-11).</b> 연소 셀에 물이 쌓일수록 그 셀의 강도(kW/m)가 낮아지고, 등급은 낮아진
        // 강도를 기존 등급 함수(GradeOf)에 넣어 그대로 읽는다 — 「물로 낮춘 등급」을 따로 계산하는 곳이 없다.
        // 극한 → 높음 → 중간 → 낮음 → 꺼짐. 아래 네 값은 <b>그 등급에서 한 칸 내려가는 데 드는 물</b>이고
        // 단위는 Spray Water Per Cell(셀당 살수량)이다. 낮음의 한 칸은 곧 꺼짐이다.
        //
        // 한 칸의 비용은 등급 대역 안에서 강도에 비례해 나눈다 — 대역 위쪽에서 시작하면 한 칸 전액,
        // 아래쪽이면 그 일부다. 그래서 물이 쌓이는 동안 강도는 끊기지 않고 부드럽게 내려간다.
        //
        // <b>옛 규칙(이 시점 이전 모든 밸런스 실측)은 이렇지 않았다.</b> 등급별 값은 「그 셀을 한 번에 완전히
        // 끄는 물」이었고, 극한은 0 = 진화 불가(물이 증발)였다. 낮음·중간·높음 값은 그대로 두고 칸 비용으로
        // 읽는다 — 그래서 중간 셀을 끄는 총량은 옛 500L가 아니라 500 + 250L, 높음은 옛 1,200L가 아니라
        // 1,200 + 500 + 250L이다(단계별로 다 내려야 꺼지므로). 극한 칸은 새로 둔 값이다.
        [Tooltip("낮음 → 꺼짐. 1.25면 250L.")]
        [Min(0.05f)] [SerializeField] private float suppressionWaterLow = 1.25f;

        [Tooltip("중간 → 낮음. 2.5면 500L.")]
        [Min(0.05f)] [SerializeField] private float suppressionWaterModerate = 2.5f;

        [Tooltip("높음 → 중간. 6이면 1200L. 여러 대가 붙어야 감당된다.")]
        [Min(0.05f)] [SerializeField] private float suppressionWaterHigh = 6f;

        // 극한 → 높음. <b>가장 큰 칸이다.</b> 새로 둔 값이라 근거는 「높음의 두 배」뿐이다(가정 목록).
        // 극한도 이제 내려가지만 큰 불은 소방차 한두 대로는 감당이 안 되고 항공 투하가 값을 한다.
        //
        // 옛 설명(2026-11 이전): 0 = 진화 불가 — 15(3,000L)로 열어 봤다가 되돌렸다. 「극한 옆에서는 위험도가
        // 초당 100씩 올라 1초면 죽는데 살수 250L/s로는 필요량의 12분의 1밖에 못 붓는다」가 이유였다.
        // 칸 단위로 쪼개면 그 산수가 통째로 필요량이 아니라 「한 칸」이 되고, 아무리 부어도 안 변하던 불이
        // 부은 만큼은 내려간다. 위험 구역 안 유량(Holding Spray Litres Per Second)과 방어 살수는 안 건드렸다.
        [Tooltip("극한 → 높음. 12면 2400L. 가장 큰 칸이다(새로 둔 값 — 높음의 두 배).")]
        [Min(0.05f)] [SerializeField] private float suppressionWaterExtreme = 12f;

        // 아래 셋은 <b>죽은 값</b>이다(2026-11) — 물이 더는 잔불을 만들지 않는다. 잔불 상태와 재발화 코드는
        // 남아 있지만 아무도 그 상태로 만들지 않아 도는 일이 없다. 지우면 애셋 직렬화가 흔들려 남겼다.
        [Tooltip("(죽은 값) 옛 규칙에서 진화 진행도가 이 값을 넘으면 잔불이 됐다. 단계 진압에서는 안 쓰인다.")]
        [Range(0.1f, 0.95f)]
        [SerializeField] private float smoulderThreshold = 0.5f;

        [Tooltip("잔불의 열 출력 비율. 낮을수록 이웃으로 잘 안 번진다.")]
        [Range(0f, 1f)]
        [SerializeField] private float smoulderHeatFraction = 0.12f;

        [Tooltip("(죽은 값) 잔불을 방치했을 때 재발화까지 걸리는 시간(초). 잔불이 안 생기므로 안 쓰인다.")]
        [SerializeField] private float smoulderReigniteSeconds = 225f;

        [Header("강도 게이트 — 진화 효율")]
        [Tooltip("등급별 살수 효율. 직접공격은 낮음 등급에서만 제대로 먹힌다.")]
        [Range(0f, 1f)] [SerializeField] private float suppressionAtLow = 1.0f;
        [Range(0f, 1f)] [SerializeField] private float suppressionAtModerate = 0.35f;
        [Range(0f, 1f)] [SerializeField] private float suppressionAtHigh = 0.10f;
        [Range(0f, 1f)] [SerializeField] private float suppressionAtExtreme = 0f;

        [Header("유닛 위험도 — 강도별 위험 반경")]
        // 복사열은 화염 높이의 약 4배까지 미친다. 강도가 셀수록 접근 금지 거리가 급격히 늘어난다.
        [Tooltip("낮음 등급 불의 위험 반경(셀). 20m 셀 기준 1.5셀 = 30m")]
        [SerializeField] private float dangerRadiusLow = 1.5f;

        [Tooltip("중간 등급 위험 반경(셀). 3셀 = 60m")]
        [SerializeField] private float dangerRadiusModerate = 3f;

        [Tooltip("높음 등급 위험 반경(셀). 6셀 = 120m")]
        [SerializeField] private float dangerRadiusHigh = 6f;

        [Tooltip("극한 등급 위험 반경(셀). 10셀 = 200m")]
        [SerializeField] private float dangerRadiusExtreme = 10f;

        [Tooltip("위험도 상승 속도의 기준 강도(kW/m). 이 강도에서 아래 상승 속도가 그대로 적용된다.")]
        [SerializeField] private float unitDangerIntensityThreshold = 3000f;

        [Tooltip("임계 강도에서 초당 오르는 위험도. 강도가 배수면 그만큼 빨리 오른다.")]
        // 8 → 5로 낮춰 봤다가 되돌렸다. 진동은 줄었지만 순직 시드가 0/12 → 1/12,
        // 차량 소실이 0/12 → 3/12로 늘었다. 위험이 천천히 차오르면 유닛이 더 오래
        // 머물다가, 극한 화선이 닿는 순간 강도계수가 곱해져 한꺼번에 죽는다.
        [SerializeField] private float unitDangerRisePerSecond = 8f;

        // 상승률은 강도에 정비례한다. 상한이 없으면 극한 화선(40,000 kW/m)에서
        // 8 x (40000/3000) = 초당 107이 되어 위험도 0 → 100이 1초다. 8배속에서는
        // 실시간 0.125초라 사람이 반응할 수 없고, 진화는커녕 버티는 것도 불가능하다.
        //
        // 상한을 두면 최소 생존 시간이 보장된다. 6이면 100/6 = 약 17초다.
        [Tooltip("위험도 초당 상승치의 상한.\n" +
                 "이 값으로 최소 생존 시간이 정해진다 — 100 나누기 이 값(초).\n" +
                 "낮추면 오래 버티고, 높이면 극한 화선이 더 치명적이 된다.")]
        [Min(0.01f)]
        [SerializeField] private float maxDangerRisePerSecond = 6f;

        // ── 자체 방어 살수 ────────────────────────────────────────
        // 실제 소방차는 차체에 물을 뿌려 화염을 견딘다. 그걸 메커니즘으로 만든 것이다.
        // 물탱크가 "얼마나 버틸 수 있나"를 정하게 되어, 대형 화재에서 화선 앞을
        // 지키며 버티는 플레이가 성립한다 — 기획서의 "대형 화재는 진압이 아니라 방어"다.
        [Tooltip("위험 구역 안에서 자체 방어에 쓰는 물(L/초).\n" +
                 "물이 떨어지면 보호가 사라지고 위험도가 정상 속도로 오른다.\n" +
                 "0이면 방어 살수를 끈다.")]
        [Min(0f)]
        [SerializeField] private float defensiveSprayLitresPerSecond = 40f;

        [Tooltip("방어 살수 중일 때 위험도 상승률에 곱하는 값.\n" +
                 "0.3이면 상한 6 기준 초당 1.8 — 약 55초를 버틴다.\n" +
                 "낮출수록 오래 버티지만 물만 있으면 안 죽는 상태가 된다.")]
        [Range(0f, 1f)]
        [SerializeField] private float defensiveSprayDangerMultiplier = 0.2f;

        // 극한 화선은 못 끄지만 붙잡아 둘 수는 있다. 살수 중인 셀이 이웃에 전달하는
        // 열을 줄여 확산을 늦춘다.
        //
        // [기대치를 낮게 잡을 것] 실측에서 이 감쇠의 기여는 1%p 남짓이다:
        //   소방차 없음            소실 1,722
        //   소방차 · 감쇠 없음      소실 1,388  (-19%)
        //   소방차 · 감쇠 0.4 반경 2 소실 1,362  (-21%)
        // 계수를 0.4에서 0.05까지 내려도 결과가 같았다. 셀 몇 개를 누르는 것은
        // 수백 셀짜리 화선에서 거의 의미가 없다.
        //
        // 극한 앞 소방차가 실제로 값을 하게 만든 것은 이 감쇠가 아니라 "극한 셀을
        // 목표 후보에 포함시킨 것"이다(TryFindSuppressibleCell의 차선책 분기).
        // 그 전에는 극한 앞에 세워도 예방 살수만 하고 화선 자체를 건드리지 않았다.
        //
        // 정리 후보: 파라미터를 셋(계수·반경·갱신)이나 쓰면서 효과가 1%p라면 지우는
        // 편이 나을 수 있다. 지우기 전에 반경을 크게 키운 값으로 다시 재 볼 것.
        [Tooltip("살수 중인 연소 셀의 열 출력에 곱하는 값.\n" +
                 "0.4면 이웃으로 가는 열이 60% 줄어 확산이 그만큼 늦어진다.\n" +
                 "1이면 효과 없음. 낮출수록 붙잡는 힘이 세진다.")]
        [Range(0f, 1f)]
        [SerializeField] private float sprayHeatDampFactor = 0.4f;

        [Tooltip("살수 한 번이 열 출력을 눌러 두는 시간(시뮬 초).\n" +
                 "짧게 잡아야 물을 끊었을 때 즉시 원래대로 돌아간다.")]
        [Min(0.05f)]
        [SerializeField] private float sprayDampRefreshSeconds = 0.5f;

        // 셀 하나만 누르면 화선 전체에서는 없는 것과 같다. 실측: 3대가 셀 3개를
        // 눌러 봐야 소실이 1%밖에 안 줄었고, 계수를 0.4에서 0.05까지 내려도 같았다.
        // 실제 소방차도 한 점이 아니라 일정 폭에 물커튼을 친다.
        [Tooltip("살수가 열 출력을 누르는 반경(셀). 목표 셀 주변까지 함께 눌린다.\n" +
                 "0이면 목표 셀 하나뿐 — 화선 전체에서는 효과가 없는 것과 같다.\n" +
                 "올리면 붙잡는 폭이 넓어지지만 소방차 한 대가 너무 강해진다.")]
        [Min(0f)]
        [SerializeField] private float sprayDampRadiusCells = 2f;

        // 위험 구역 안에서는 같은 물줄기를 차체 보호와 화선 쪽으로 나눠 쓰므로 유량을 낮춘다.
        // (단계 진압 이전에는 못 끄는 등급에 뿌릴 때도 이 유량이었다 — 물커튼 유지였다.)
        //
        // 이 값이 곧 "마을 앞을 몇 초 지킬 수 있나"를 정한다. 실측에서 진화용 유량
        // (약 180L/s)을 그대로 쓰자 5,000L가 36초에 바닥났다.
        [Tooltip("위험 구역 안에서 쓰는 물(L/초). 극한 옆처럼 위험 구역 안에서 하는 진화 모두.\n" +
                 "물탱크 나누기 이 값이 버틸 수 있는 시간이다 — 5,000L에 60이면 83초.\n" +
                 "낮추면 오래 지키고, 높이면 금방 물이 떨어진다.")]
        [Min(1f)]
        [SerializeField] private float holdingSprayLitresPerSecond = 60f;

        [Tooltip("안전할 때 초당 내려가는 위험도.")]
        [SerializeField] private float unitDangerFallPerSecond = 12f;

        [Tooltip("소방차에 탄 대원의 위험도 배율. 0이면 완전 면제라 경고가 아예 안 뜬다.\n" +
                 "차 안이 더 안전하되 무적은 아니어야 한다.")]
        [Range(0f, 1f)]
        [SerializeField] private float aboardDangerMultiplier = 0.3f;

        [Tooltip("이 위험도부터 '위험' 단계(붉은 경고 + 깜빡임).")]
        [Range(0f, 100f)] [SerializeField] private float unitDangerWarnLevel = 50f;

        [Tooltip("이 위험도부터 '긴급' 단계.")]
        [Range(0f, 100f)] [SerializeField] private float unitDangerCriticalLevel = 80f;

        [Header("간접공격 (예방 살수)")]
        [Tooltip("미착화 셀에 뿌릴 때의 사거리(셀). 직접공격보다 길다. 15셀 = 300m")]
        [SerializeField] private float indirectRangeCells = 15f;

        [Tooltip("예방 살수의 수분 증가량.")]
        [SerializeField] private float indirectMoistureGain = 25f;

        [Tooltip("올라간 수분이 기본값으로 돌아가는 속도(초당).")]
        [SerializeField] private float wetMoistureDecayPerSecond = 0.07f;

        [Header("스팟 파이어 (비화)")]
        [SerializeField] private bool spotFireEnabled = true;

        [Tooltip("이 강도(kW/m) 이상인 셀만 불티를 날린다.")]
        [SerializeField] private float spotFireMinIntensity = 3000f;

        [Tooltip("이 풍속 미만이면 비화가 일어나지 않는다.")]
        [SerializeField] private float spotFireMinWindSpeed = 20f;

        [Tooltip("셀 하나가 초당 불티를 날릴 확률. 연소 셀이 많으면 전체 빈도는 그만큼 올라간다.")]
        // 셀이 5배 오래 타므로 초당 확률도 1/5로 낮춰야 화재당 비화 횟수가 유지된다.
        [SerializeField] private float spotFireChancePerSecond = 0.00012f;

        [Tooltip("기준 비화 거리(셀). 강도와 풍속에 비례해 늘어난다.")]
        [SerializeField] private float spotFireBaseDistanceCells = 12f;

        [Tooltip("풍속 최대일 때 거리에 곱해지는 추가 배율.")]
        [SerializeField] private float spotFireWindFactor = 3f;

        [Tooltip("비화 거리 상한(셀).")]
        [SerializeField] private float spotFireMaxDistanceCells = 120f;

        [Tooltip("풍하 방향 기준 좌우 산포각(도).")]
        [SerializeField] private float spotFireSpreadDegrees = 25f;

        [Header("바람")]
        [Tooltip("내부 규약: 바람이 불어'가는' 방향. 0°=격자 위쪽(+y), 시계방향. 90°=오른쪽(+x).\n" +
                 "기상학 규약(불어오는 방향)과는 180° 차이다. 예: 북풍 = 내부 180°.\n" +
                 "사람이 읽는 표기는 WindConvention을 거칠 것.")]
        [Range(0f, 360f)]
        [SerializeField] private float windDirectionDegrees = 90f;

        [Tooltip("풍속. 0이면 바람 효과가 완전히 꺼져 대칭 확산이 된다.")]
        [Range(0f, 100f)]
        [SerializeField] private float windSpeed = 40f;

        [Tooltip("이 풍속에서 아래 배율이 100% 적용된다.")]
        [SerializeField] private float windSpeedReference = 100f;

        [Tooltip("풍속→이방성 응답 곡선의 지수. 1이면 선형.\n" +
                 "1보다 작으면 중간 풍속에서 이미 길쭉해진다. LBR을 풍속 50에서 3, 100에서 5로 " +
                 "맞추려면 0.45 근처가 필요하다.")]
        [SerializeField] private float windResponseExponent = 0.40f;

        [Tooltip("풍하(바람 가는 쪽) 열전달 배율. 확산 타원의 장축.")]
        [SerializeField] private float windDownwindMultiplier = 2.5f;

        [Tooltip("측면 열전달 배율. 확산 타원의 단축.\n" +
                 "주의: 옆구리 셀은 직접 측면 이웃 1개 + 대각선 2개에서 동시에 열을 받으므로 " +
                 "실효 측면 배율은 이 값의 약 2.4배가 된다. LBR을 볼 때는 그 합산값으로 판단할 것.")]
        [SerializeField] private float windCrosswindMultiplier = 0.10f;

        [Tooltip("풍상(바람 오는 쪽) 열전달 배율. 꼬리 길이.")]
        [SerializeField] private float windUpwindMultiplier = 0.1f;

        [Header("지형 — 기본 연료 분포")]
        [Tooltip("셀 기본 수분 0~100.")]
        [Range(0f, 100f)]
        [SerializeField] private float defaultMoisture = 8f;

        [Tooltip("연료 분포 노이즈의 세밀도. 낮출수록 덩어리가 커진다.")]
        [SerializeField] private float terrainNoiseScale = 0.03f;

        [SerializeField] private int seed = 12345;

        [Tooltip("수익 시간 계수의 자(尺). 0이면 판 제한(옛 식 · 계수 = 판 제한 ÷ (판 제한 + t)). 0보다 크면 「이 불을 방치했을 때 " +
                 "판 제한 시각 면적의 이 비율에 닿는 시각」이 자다(방치 그림자 NeglectShadow · 계수 = T ÷ (T + t)).\n" +
                 "0.2 = T20(2026-09-21 · 웹 클로드). 실측(Probe Revenue Time Scale · 미션 1~6 · 12시드): 2분에 잡은 판 0.98 · 15분 0.73 · " +
                 "판 제한 근처에서 잡은 판 0.12~0.22(옛 자에서는 1.00 · 0.97 · 0.5~0.6). %가 작을수록 잡힌 판 안이 벌어지고 못 잡은 판의 수익이 사라진다 " +
                 "— 5% 0.42/0.05~0.09 · 10% 0.36/0.09~0.14 · 20% 0.25/0.12~0.22 · 30% 0.19/0.16~0.27 · 50% 0.12/0.19~0.37.\n" +
                 "★ 손잡이로 남긴다 — 난이도 물음(「비화 켬 미션 9는 절반이 음수」)에서 다시 볼 값이다. 수익을 깎으면 못 잡은 판이 더 깊은 음수가 된다.")]
        [Range(0f, 1f)]
        [SerializeField] private float revenueTimeScaleFraction = 0.2f;

        [Tooltip("고도 노이즈의 세밀도. 낮출수록 산괴가 커진다.")]
        [SerializeField] private float elevationNoiseScale = 0.007f;

        [Tooltip("최저~최고 고도차(m). 생성 후 이 폭에 정확히 맞춰 정규화한다.")]
        [SerializeField] private float elevationMaxMeters = 1000f;

        [Tooltip("겹칠 노이즈 층 수. 늘리면 잔주름이 많아져 능선-골짜기가 촘촘히 교대한다.\n" +
                 "큰 산괴 몇 개를 원하면 3 정도로 낮출 것.")]
        [Range(1, 8)]
        [SerializeField] private int elevationOctaves = 3;

        [Tooltip("층마다 진폭이 줄어드는 비율. 낮출수록 큰 산세가 지배한다.")]
        [Range(0.1f, 0.9f)]
        [SerializeField] private float elevationPersistence = 0.35f;

        [Tooltip("층마다 주파수가 커지는 배율.")]
        [Range(1.5f, 4f)]
        [SerializeField] private float elevationLacunarity = 1.9f;

        [Tooltip("켜면 능선형(ridged) 노이즈. 완만한 구릉 대신 날카로운 능선과 계곡이 나온다.")]
        [SerializeField] private bool elevationRidged = true;

        [Tooltip("맵에 뿌릴 연료와 가중치. 배열 순서가 곧 지형 띠 순서다.")]
        [SerializeField] private FuelBand[] fuelBands = Array.Empty<FuelBand>();

        [Header("지형 — 유칼립투스림 덩어리 (위험 구역)")]
        [Tooltip("덩어리로 심을 연료. 보통 유칼립투스림.")]
        [SerializeField] private FuelType forestFuel;

        [Tooltip("숲 덩어리 노이즈의 세밀도. 낮출수록 덩어리가 커진다.")]
        [SerializeField] private float forestPatchScale = 0.006f;

        [Tooltip("이 값보다 노이즈가 높은 곳이 숲이 된다. 낮출수록 숲이 넓어진다. " +
                 "Perlin은 대개 0.3~0.7 사이에 몰려 있으므로 0.45~0.6이 실용 범위.")]
        [Range(0f, 1f)]
        [SerializeField] private float forestPatchThreshold = 0.46f;

        [Header("지형 — 선형 지형지물 (도로·하천)")]
        [Tooltip("도로와 하천에 쓸 연료. 착화 불가 타입이어야 방화선 역할을 한다.")]
        [SerializeField] private FuelType linearFeatureFuel;

        [Tooltip("도로 개수. 가로·세로를 번갈아 관통한다. 0이면 도로 없음.")]
        [Min(0)]
        [SerializeField] private int roadCount = 3;

        [Min(1)]
        [SerializeField] private int roadWidthMin = 1;

        [Min(1)]
        [SerializeField] private int roadWidthMax = 2;

        [Tooltip("하천 생성 여부.")]
        [SerializeField] private bool generateRiver = true;
        [Tooltip("강물 — 화면 한 픽셀이 덮는 거리(m)가 이 값을 넘으면 잔물결 · 거품 잡음 · 반짝임을 누그러뜨린다(멀리서 잔잔한 파란 물 · 2026-12-23). 임시.")]
        [SerializeField] private float riverCalmStartMetersPerPixel = .12f;
        [Tooltip("이 거리(m/픽셀)에서 완전히 잔잔해진다. 임시.")]
        [SerializeField] private float riverCalmFullMetersPerPixel = .24f;
        public float RiverCalmStartMetersPerPixel => Mathf.Max(0f, riverCalmStartMetersPerPixel);
        public float RiverCalmFullMetersPerPixel => Mathf.Max(RiverCalmStartMetersPerPixel + .01f, riverCalmFullMetersPerPixel);

        [Tooltip("하천 폭(셀).")]
        [Min(1)]
        [SerializeField] private int riverWidth = 3;

        [Tooltip("하천이 좌우로 흔들리는 최대 폭(셀).")]
        [SerializeField] private float riverAmplitudeCells = 18f;

        [Tooltip("사인파 주기. 클수록 자주 굽이친다.")]
        [SerializeField] private float riverWaviness = 0.045f;

        [Tooltip("한 행마다 추가되는 무작위 흔들림. 0이면 매끈한 사인파.")]
        [SerializeField] private float riverWanderPerRow = 0.6f;

        [Header("지형 — 마을")]
        [Tooltip("마을을 이루는 연료. 비워 두면 마을이 생기지 않는다.\n" +
                 "연료 밴드로는 마을이 안 만들어진다 — 밴드는 노이즈 한 값을 누적 " +
                 "가중치에 떨어뜨리는데 Perlin이 0.5 근처에 몰려 있어 표 끝 구간이 " +
                 "사실상 안 뽑힌다. 마을은 군집이지 밴드가 아니므로 따로 찍는다.")]
        [SerializeField] private FuelType buildingFuel;

        [Tooltip("마을 개수. 0이면 마을 없음(변경 전과 같은 지도).")]
        [Min(0)]
        [SerializeField] private int villageCount = 4;

        [Tooltip("마을 반지름(셀) 최소. 셀 20m 기준 5셀 = 100m.")]
        [Min(1)]
        [SerializeField] private int villageRadiusMin = 5;

        [Tooltip("마을 반지름(셀) 최대. 11셀 = 220m.")]
        [Min(1)]
        [SerializeField] private int villageRadiusMax = 11;

        [Tooltip("마을 원 안에서 실제로 건물이 되는 비율. 중심이 빽빽하고 " +
                 "가장자리가 성기도록 반지름에 따라 줄어든다.")]
        [Range(0f, 1f)]
        [SerializeField] private float villageFillFraction = 0.55f;

        [Tooltip("마을끼리 최소 거리(셀). 한 화재가 두 마을을 동시에 위협하지 " +
                 "않을 만큼 떨어뜨린다 — 그래야 '어느 쪽을 지킬까'가 성립한다.")]
        [Min(0)]
        [SerializeField] private int villageMinSpacingCells = 50;

        [Tooltip("도로에서 이 거리(셀) 안을 마을 자리로 선호한다. 실제 취락은 " +
                 "길을 따라 생기고, 도로가 안 타므로 한쪽 옆구리가 저절로 막힌다.")]
        [Min(0)]
        [SerializeField] private int villageRoadPullCells = 14;

        [Header("유닛 — 소방차")]
        [Tooltip("출동 대수. 다수 운용을 실제로 시험하려면 3~5대가 필요하다.")]
        [Min(1)]
        [SerializeField] private int truckCount = 3;

        [Tooltip("물 용량(L).")]
        [SerializeField] private float truckWaterCapacity = 4000f;

        [Tooltip("오프로드 기준 이동 속도(셀/시뮬초).\n" +
                 "Fire Time Scale 60 기준, 10셀/초 = 실제 약 12 km/h. 불의 화두보다 50배쯤 빨라야 " +
                 "위험 구역에서 빠져나올 여유가 생긴다.")]
        [SerializeField] private float truckSpeedCellsPerSecond = 10f;

        [Tooltip("도로·하천 위에서의 속도 배율.")]
        [SerializeField] private float roadSpeedMultiplier = 2.5f;

        [Tooltip("직접공격 사거리(셀). 10셀 = 200m. 실제 모니터보다 길지만 게임성을 우선한다.\n" +
                 "극한 화재의 위험 반경이 10셀이라, 이보다 짧으면 접근 자체가 불가능해진다.")]
        [SerializeField] private float sprayRangeCells = 10f;

        [Tooltip("한 셀 살수에 드는 물(L).")]
        [SerializeField] private float sprayWaterPerCell = 200f;

        [Tooltip("한 셀분(Spray Water Per Cell)을 뿌리는 데 걸리는 시간(초).\n" +
                 "= 방수 속도. 낮출수록 초기 진압이 쉬워진다.")]
        [SerializeField] private float sprayDurationSeconds = 0.8f;

        [Tooltip("살수 완료 시 수분 증가량.")]
        [SerializeField] private float sprayMoistureGain = 40f;

        [Tooltip("살수 완료 시 축적 에너지 감소량 (kJ/㎡).")]
        [SerializeField] private float sprayHeatReduction = 300f;

        [Header("소방차 자동 진화")]
        [Tooltip("사거리의 몇 배까지 스스로 다가가서 불을 잡을지.\n" +
                 "이 반경 밖의 불은 플레이어가 명령해야만 간다.")]
        [SerializeField] private float chaseRangeMultiplier = 1.5f;

        // 둘 다 소비처 0이다(2026-09-16). standoff가 「위험 반경 + 여유를 하한~사거리로 자름」에서
        // 「사거리 끝」으로 바뀌면서 죽었다 — 이유는 UnitManager.StandoffFor. 애셋에서 빼지 않는 것은
        // 다른 필드의 직렬화를 흔들지 않기 위해서다. CLAUDE.md 「애셋에 있고 코드에 있는데 실행되지 않는 것」.
        [Tooltip("[소비처 0 — 2026-09-16부터 안 쓴다. standoff는 사거리 끝이다]\n" +
                 "설 자리를 위험 반경에서 이만큼 더 띄운다(셀).\n" +
                 "0이면 위험 구역 경계에 딱 붙어 서서 조금만 번져도 다시 후퇴한다.\n" +
                 "올리면 안전하지만 사거리를 넘으면 설 자리가 아예 없어진다.")]
        [Min(0f)]
        [SerializeField] private float approachMarginCells = 2f;

        [Tooltip("[소비처 0 — 2026-09-16부터 안 쓴다. standoff는 사거리 끝이다]\n" +
                 "불에 이보다 가까이는 붙지 않는다(셀). 약한 불이라 위험 반경이\n" +
                 "거의 없을 때도 차를 불 위에 올려 두지 않기 위한 하한이다.")]
        [Min(0f)]
        [SerializeField] private float minApproachCells = 3f;

        // 기본값 0 = 거리만 본다. 비용 기반 선택을 넣은 이유가 "3,000L짜리 극한 셀에
        // 탱크를 쏟는 것"이었는데(8db758a — 그때는 극한이 3,000L로 진압 가능했다), 극한이
        // 진압 불가로 돌아가고 후보에서 빠지자 0으로 내렸다(47f55cc). 남은 후보는 낮음 250L /
        // 중간 500L / 높음 1,200L라 비용 차이가 훨씬 작고, 그 정도로는 안쪽이나 좌우로 먼
        // 불부터 끄는 어색한 동작만 생긴다.
        //
        // ⚠ 「후보에서 빠졌다」는 이제 거짓이다(2026-09-16 진단). b47c8ac(차선책)와 8977a4a(등급 무관)가
        // 극한을 후보에 다시 넣었고, 그때 cost 식의 물량 항이 Max(1, 물량)이 됐다
        // (FireGrid.TryFindSuppressibleCell). 극한은 물량 0 → Max(1, 0) = 1이라 이 값을 0보다 크게
        // 켜면 극한이 가장 싼 목표가 된다 — 툴팁의 「비싼 셀을 더 피한다」와 반대다. 0에서는 물량
        // 항이 1이라 안 드러난다. 켜기 전에 물량 0을 「못 끄는 셀」로 따로 다루도록 그 식부터 고칠 것.
        // 켤 상황 자체는 그대로다: 등급별 필요 물량 격차를 크게 벌리거나 극한을 진압 가능하게
        // 되돌릴 때. 그때는 활성 화선 한정과 함께 써야 꼬리 셀을 물지 않는다.
        [Tooltip("목표 선택에서 필요 물량을 얼마나 무겁게 볼지.\n" +
                 "0이면 물량을 무시하고 가장 가까운 셀을 고른다(예전 동작).\n" +
                 "1이면 물량에 비례해 후순위가 된다. 올리면 비싼 셀을 더 피한다.")]
        [Min(0f)]
        [SerializeField] private float targetWaterWeight = 0f;

        [Tooltip("목표 선택에서 거리를 얼마나 무겁게 볼지.\n" +
                 "0이면 거리를 무시해 멀어도 싼 셀만 쫓는다 — 이동에 시간을 다 쓴다.\n" +
                 "1이면 거리에 비례한다.")]
        [Min(0f)]
        [SerializeField] private float targetDistanceWeight = 1f;

        // "가장 가까운 불부터"가 세 번 요청됐다. 활성 화선 한정 때문에 소방차가
        // 눈앞의 안쪽 불을 지나쳐 테두리를 따라가는 것이 화면에서 어색하기 때문이다.
        //
        // 세 모드를 대형 화재 12시드로 비교한 결과(중앙값):
        //
        //   미션 3   화선만(0):  소실 0 · 46분  · 시간초과 4/12
        //            모든 불(1): 소실 1 · 155분 · 시간초과 5/12
        //            절충(2):    소실 0 · 52분  · 시간초과 4/12
        //   미션 11  세 모드 모두 소실 1만9천대 · 480분 · 12/12 (전멸이 지배해 차이 없음)
        //
        // ── 모드 1(모든 불)로 바꾸지 말 것 ──────────────────────────────
        // 판이 46 → 155분으로 3.4배 길어진다. 안쪽 불은 미착화 이웃이 없어 번질 곳이
        // 없고, 그대로 두면 연료가 떨어져 저절로 꺼진다. 거기에 물과 시간을 쓰는 동안
        // 화선은 그만큼 더 달아난다 — 끌 필요 없는 것을 끄느라 끌 것을 놓치는 구조다.
        // "가까운 불부터"가 화면에서 자연스러워 보인다는 이유만으로 이 대가를 치를
        // 값어치는 없다. 어색함은 모드 2가 이미 6분 비용으로 해소한다.
        // ────────────────────────────────────────────────────────────────
        //
        // 기본은 2(절충). 화선을 우선하되 안쪽 불이 훨씬 가까울 때만 그쪽부터 끈다.
        [Tooltip("살수 목표의 자격.\n" +
                 "0 = 활성 화선만. 통제율과 정확히 일치한다(현재).\n" +
                 "1 = 모든 연소·잔불 셀. 가장 가까운 불부터.\n" +
                 "2 = 절충. 화선 우선하되 안쪽 불이 훨씬 가까우면 그쪽부터.")]
        [Range(0, 2)]
        [SerializeField] private int targetSelectionMode = 2;

        [Tooltip("절충(2)에서 안쪽 불이 화선 후보 거리의 몇 배 이내면 우선할지.\n" +
                 "0.5면 절반 거리 이내일 때만 안쪽부터 끈다.")]
        [Range(0.1f, 1f)]
        [SerializeField] private float innerTargetRatio = 0.5f;

        [Tooltip("배치 구역 안에 불이 전혀 없는 상태가 이만큼(시뮬 초) 지속되면\n" +
                 "구역을 벗어나 자유롭게 불을 찾아간다. 구역에 새 불이 생기면 복귀한다.\n" +
                 "적극적으로 조작하면 소방차가 세운 자리를 지키고, 방치해도\n" +
                 "아무것도 안 하지는 않게 하는 값이다.\n" +
                 "짧으면 배치가 무의미해지고, 길면 방치했을 때 판이 그냥 진다.")]
        [Min(0f)]
        [SerializeField] private float zoneFreeChaseAfterSeconds = 30f;

        [Tooltip("자동 소방차가 불을 따라 이동할 최대 거리(셀).\n" +
                 "화선이 풍하로 달아나면 사거리 밖으로 벗어나는데, 이 값이 작으면\n" +
                 "소방차가 초반 몇 셀만 끄고 그 자리에 방치된다.\n" +
                 "플레이어 명령은 이 값과 무관하게 어디로든 보낼 수 있다.")]
        [SerializeField] private float redeployRangeCells = 15f;

        [Tooltip("확산 억제로 셀을 얼마나 적시고 다음 셀로 넘어갈지(수분).\n" +
                 "높으면 한 셀은 확실히 막지만 물과 시간을 다 쓰고 화선 폭을\n" +
                 "감당하지 못한다. 낮으면 넓게 적시지만 각각은 얕게 막는다.")]
        [Range(20f, 95f)]
        [SerializeField] private float indirectWetTargetMoisture = 55f;

        [Tooltip("한 셀을 끈 뒤 다음 불을 찾는 반경(셀). 넘어가면 임무를 끝내고 대기한다.")]
        [SerializeField] private float suppressionSearchRadiusCells = 14f;

        [Tooltip("위험도가 이 값을 넘으면 자동으로 후퇴한다. 마지막 안전장치다 —\n" +
                 "극한 화재에서는 초당 100 넘게 차올라 이 시점엔 이미 늦으므로,\n" +
                 "아래 예측 발동이 먼저 걸려야 한다.")]
        [Range(0f, 100f)]
        [SerializeField] private float truckRetreatDanger = 50f;

        [Tooltip("현재 상승률로 이 시간(초) 안에 사상이 예측되면 후퇴한다.\n" +
                 "위험도 절대값으로 발동하면 상승이 빠른 극한 화재에서 남은 시간이\n" +
                 "0.5초뿐이라 빠져나갈 수 없다. 남은 시간으로 재야 강도와 무관하게 통한다.\n\n" +
                 "10초에서는 접근 자체가 막혔다 — 관목 화재에 다가가는 도중 계속 발동해\n" +
                 "살수를 시작할 수 없었다. 안전 장치가 게임을 막으면 안 된다.")]
        [SerializeField] private float retreatLeadSeconds = 5f;

        [Tooltip("후퇴 중 이동 속도 배율. 긴급 이탈이므로 평상시보다 빠르다.")]
        [Min(1f)]
        [SerializeField] private float retreatSpeedMultiplier = 1.8f;

        [Tooltip("후퇴 방향 후보 수. 정면 후퇴가 막혔을 때 옆으로 빠지는 길을 찾는다.")]
        [Min(1)]
        [SerializeField] private int retreatDirectionSamples = 16;

        [Tooltip("후퇴 목표를 다시 고르는 간격(초). 불이 쫓아오면 목표가 낡는다.")]
        [SerializeField] private float retreatRetargetSeconds = 0.5f;

        [Tooltip("위험 반경 밖으로 이만큼 더 물러난다(셀). 급수 지점까지 가지 않고 이만큼만 뺀다.")]
        [SerializeField] private float retreatMarginCells = 3f;

        [Tooltip("이탈에 드는 시간 위에 더 얹는 여유(초).\n" +
                 "직선 거리로 계산하므로 불을 돌아가야 하면 실제로는 더 걸린다.\n" +
                 "올리면 안전해지지만 불에 붙기 전에 물러나 일을 못 한다.")]
        [Min(0f)]
        [SerializeField] private float retreatMarginSeconds = 4f;

        // 예측 트리거(사상까지 N초)에는 히스테리시스가 없어서, 복귀하자마자 같은
        // 조건이 다시 성립하면 곧바로 또 물러난다. 실측에서 판당 후퇴가 717회까지
        // 나왔고, 소방차가 다가갔다 물러나기만 반복하며 물을 못 뿌렸다.
        //
        // 기본값 0 = 끔. 이 시간 동안 예측 트리거를 쉬게 하면 진동은 줄지만
        // 유닛이 죽는다. 위험도 임계(50) 후퇴만으로는 늦기 때문이다 — 실제 상승률은
        // 기본값 × 강도계수 × 노출이라 극한 화선에서 초당 16까지 오르고,
        // 임계에서 사상까지 3초다. 위협 반경 10셀을 3초에 벗어날 수 없다.
        //
        // 사상이 코앞이면 쿨다운을 무시하는 임박 예외(RetreatHardFloorSeconds)를
        // 넣어 봤으나 부족했다. 대형 화재 12시드 측정:
        //   쿨다운 0    순직 1/12  차량 1/12  점수 2,538
        //   쿨다운 5초  순직 3/12  차량 6/12  점수 2,073
        //   쿨다운 8초  순직 3/12  차량 4/12  점수 2,467
        //   쿨다운 12초 순직 4/12  차량 5/12  점수 1,584
        // 진화 이득은 94 → 98로 미미한데 유닛 손실은 확실히 늘었다. 채택하지 않는다.
        //
        // 진동을 다시 다룬다면 이 레버가 아니라 상승률이 변하는 상황을 예측이 못
        // 따라가는 문제(초당 6.8과 16.4가 같은 "10초 전"으로 잡힌다)를 봐야 한다.
        [Tooltip("후퇴에서 복귀한 뒤 예측 트리거를 쉬는 시간(시뮬 초).\n" +
                 "0이면 끈다. 올리면 진동은 줄지만 유닛이 죽는다 — 위 주석의 측정 참조.")]
        [Min(0f)]
        [SerializeField] private float retreatCooldownSeconds = 0f;

        [Tooltip("쿨다운 중이라도 사상까지 이 시간 미만이면 즉시 후퇴한다(시뮬 초).\n" +
                 "쿨다운이 안전망까지 가리면 유닛이 죽는다 — 실측에서 순직 시드가\n" +
                 "0/12에서 5/12로 늘었다. 진동을 없애되 목숨은 지키는 하한이다.")]
        [Min(0f)]
        [SerializeField] private float retreatHardFloorSeconds = 3f;

        [Tooltip("후퇴 후 위험도가 이 값 아래로 내려가면 임무를 재개한다.")]
        [Range(0f, 100f)]
        [SerializeField] private float truckResumeDanger = 20f;

        [Tooltip("이 거리(셀) 안에서 대원이 소방차에 타고 내린다.")]
        [SerializeField] private float boardingRadiusCells = 3f;

        [Header("유닛 — 대원")]
        [Tooltip("도보 이동 속도(셀/초). 도로 보너스를 받지 않는다. 탑승이 기본이므로 느리게 둔다.")]
        [SerializeField] private float crewSpeedCellsPerSecond = 1.2f;

        [Tooltip("대원이 방화선 한 셀을 파는 데 걸리는 시간(초).\n" +
                 "대원은 보조 수단이다 — 짧은 구간과 마무리용. 긴 방화선은 불도저 몫이다.\n" +
                 "불도저가 없던 동안 4초로 임시 조정해 두었던 값을 되돌린 것이다.")]
        [SerializeField] private float firebreakSecondsPerCell = 12f;

        [SerializeField, Range(0f, 1f)] private float prescribedBurnFuelFraction = 0.3f;
        [SerializeField] private int[] winterTrainingCosts = { 2000, 3000, 4500 };
        [SerializeField, Min(1f)] private float winterTrainingGameMinutes = 80f;
        [SerializeField, Min(0f)] private float trainingWorkBonusPerLevel = 0.1f;
        [SerializeField, Min(0)] private int sprinklerCost = 3000;
        [SerializeField, Min(0)] private int villageWaterTankCost = 4000;
        [SerializeField, Min(0)] private int sprinklerLimit = 8;
        [SerializeField, Min(0)] private int villageWaterTankLimit = 4;
        [SerializeField, Min(1)] private int sprinklerRadius = 3;
        [SerializeField, Range(0f, 100f)] private float sprinklerMoistureFloor = 60f;

        [Tooltip("대원 작업 반경(셀). 표시용 원의 크기.")]
        [SerializeField] private float crewWorkRadiusCells = 1.5f;

        [Tooltip("대원이 내는 방화선 폭(셀). 손도구라 한 줄이 한계다.")]
        [Min(1)]
        [SerializeField] private int crewFirebreakWidthCells = 1;

        [Tooltip("비화재 계절의 대원 방화선 폭(셀).\n" +
                 "여름과 다른 값인 데는 게임 안의 이유가 있다 — 여름은 불이 오는 " +
                 "중이라 급히 얇게 긋고, 겨울은 시간이 있어 제대로 판다.\n" +
                 "폭 1은 못 막는다(관통 5/7). 열전달이 8이웃이라 각도로 찍은 " +
                 "폭 1 고리는 대각 모서리가 열려 있다. 폭 2에서 1/7, 폭 3에서 0/7.\n" +
                 "굴착 시간이 폭에 비례하므로 겨울에 두를 수 있는 양이 반이 된다.")]
        [Min(1)]
        [SerializeField] private int crewFirebreakWidthCellsOffSeason = 2;

        [Header("유닛 — 불도저")]
        // 방화선 전용 중장비. 물이 없어 진화를 못 한다.
        // 파는 속도는 대원의 10배지만 이동이 대원보다도 느려서, 불이 닿기 한참 전에
        // 어디로 보낼지 정해야 한다. 이 유닛의 재미는 파는 속도가 아니라 그 판단에 있다.
        [Tooltip("불도저가 방화선 한 셀을 파는 데 걸리는 시간(초).\n" +
                 "대원의 10배 속도가 되도록 대원 값의 1/10로 잡는다.")]
        [SerializeField] private float dozerFirebreakSecondsPerCell = 1.2f;

        [Tooltip("불도저 이동 속도(셀/시뮬초). 궤도라 도로 보너스를 받지 않고 오프로드로 간다.\n" +
                 "대원(1.2)보다 느려야 '미리 보내는' 판단이 생긴다. 다만 너무 느리면 판단이\n" +
                 "아니라 아예 못 쓰는 유닛이 된다 — 0.6에서는 배치 지점까지 80게임분이 걸려\n" +
                 "5판 중 4판에서 한 셀도 못 팠다. 0.9면 100셀을 약 45게임분에 간다.")]
        // 0.9 → 3.5. 0.9는 소방차(10)의 11분의 1이라 현장 도착에만 40분이 걸렸다.
        // 그동안 플레이어는 그냥 기다린다 — 판단할 게 없는 시간이다.
        //
        // 불도저를 "미리 보내야 하는 유닛"으로 만드는 것은 이동이 아니라 작업이어야 한다.
        // 방화선 1.2초/셀 × 폭 3 = 계획 셀당 3.6초, 60셀 선이면 216초(게임 3.6시간)다.
        // 그게 "불이 오기 전에 시작해야 한다"는 압박의 근거다.
        // 이동이 느리면 기다리게 되고, 작업이 느리면 언제 시작할지 판단하게 된다.
        [SerializeField] private float dozerSpeedCellsPerSecond = 3.5f;

        [Tooltip("불도저의 도로 위 이동 배율. 트레일러로 운반하는 개념이다.\n" +
                 "소방차(Road Speed Multiplier)보다 낮게 둔다 — 싣고 내리는 시간이 있다.")]
        [Min(1f)]
        [SerializeField] private float dozerRoadSpeedMultiplier = 1.6f;

        [Tooltip("불도저의 방화선 굴착 속도를 기본 이동 속도의 몇 배로 볼지.\n" +
                 "기본 3.5셀/초에 0.5면 계획 셀당 약 0.57초. 굴착에는 이동 배율이 적용되지 않는다.")]
        [Range(0.05f, 2f)]
        [SerializeField] private float dozerWorkSpeedFraction = 0.5f;

        [Tooltip("불도저 1대를 한 게임 시간 굴리는 비용(점수). 놀려도 나가므로\n" +
                 "필요 이상으로 사 두면 손해다. 화재 규모 비용 상한 아래 묶인다.")]
        [SerializeField] private float dozerHireCostPerGameHour = 220f;

        [Tooltip("불도저가 내는 방화선 폭(셀). 블레이드가 넓어 한 번에 이만큼 밀어낸다.\n" +
                 "1셀 폭은 실측에서 61셀을 완주해도 불을 못 막았다 — 폭이 있어야 의미가 있다.\n" +
                 "작업 시간은 폭에 비례한다(셀당 시간 × 폭).")]
        [Min(1)]
        [SerializeField] private int dozerFirebreakWidthCells = 3;

        [Header("카메라")]
        [Tooltip("마우스가 화면 가장자리 이 픽셀 안에 들어오면 스크롤한다. 0이면 끔.")]
        [SerializeField] private float edgeScrollPixels = 14f;

        [Tooltip("키보드·가장자리 스크롤 속도. 초당 화면 세로 몇 개만큼 움직일지.\n" +
                 "화면 기준이라 확대 배율이 바뀌어도 체감 속도가 같다.")]
        [SerializeField] private float panScreenHeightsPerSecond = 0.9f;

        // 25셀(500m)에서 6셀(120m)로. 나무 한 그루를 알아볼 수 있는 데까지 내렸다.
        //
        // 유칼립투스 수관 폭 6.8m가 화면 세로의 5.7 %, 1080p에서 61px이다.
        // 25셀에서는 15px이라 점이었다. 줄기는 13px이라 기둥으로 보인다.
        // 4셀(80m)까지 내리면 수관이 92px로 더 크지만 화면에 그루가 몇 개
        // 안 남아 "숲을 본다"는 느낌이 사라진다.
        [Tooltip("가장 확대했을 때 화면 세로에 보이는 셀 수.")]
        [SerializeField] private float zoomMinCellsVisible = 6f;

        [Tooltip("가장 축소했을 때 화면 세로에 보이는 셀 수.")]
        [SerializeField] private float zoomMaxCellsVisible = 220f;

        [Tooltip("휠 한 칸당 확대/축소 비율.")]
        [Range(0.02f, 0.5f)]
        [SerializeField] private float zoomStepPerNotch = 0.15f;

        // ── 카메라 자세 ────────────────────────────────────────────
        // 완전 탑다운 직교에서 기울인 원근으로 바꿨다. 나무를 세워 놔도 위에서만
        // 보면 원판으로 보여 입체감이 안 났다. 입체감은 각도만으로는 안 나온다 —
        // 원근이 있어야 가까운 것이 크고 먼 것이 작아진다.
        //
        // 지형 높이를 이 배로 부풀려 '그린다'. 표시 전용이다 — 확산 계산의 경사도,
        // 유닛 이동도, 경로탐색 비용도 전부 원래 고도(cell.elevation)를 쓴다.
        //
        private const float LowTerrainExaggeration = 0.1f;
        public const float DefaultTerrainExaggeration = 0.4f;
        private const float HighTerrainExaggeration = 0.8f;
        public static System.Collections.Generic.IReadOnlyList<float> TerrainExaggerationLevels { get; } =
            Array.AsReadOnly(new[] { LowTerrainExaggeration, DefaultTerrainExaggeration, HighTerrainExaggeration });

        [Tooltip("F5로 바꾸는 표시 높이 배율. 중간값은 가장 가까운 단계로 맞춘다.")]
        [Range(LowTerrainExaggeration, HighTerrainExaggeration)]
        [SerializeField] private float terrainExaggeration = DefaultTerrainExaggeration;

        // 화면 세로 셀 수의 로그 눈금에서 두 구간을 부드럽게 잇는다.
        public const float NormalViewCells = 48f;
        private const float CloseViewPitch = 40f;
        private const float OverviewPitch = 80f;
        public const float KeyboardYawDegreesPerSecond = 90f;
        public const float DragYawDegreesPerScreen = 180f;

        [Tooltip("일반 확대(화면 세로 48셀)에서 수평 기준 내려다보는 각도.")]
        [Range(15f, 90f)]
        [SerializeField] private float cameraTiltDegrees = 75f;

        [Tooltip("세로 시야각(도). 클수록 원근이 과장된다.")]
        [Range(20f, 80f)]
        [SerializeField] private float cameraFieldOfView = 45f;

        [Tooltip("키 한 번에 세로 시야각을 바꾸는 폭(도).")]
        [Min(0.5f)]
        [SerializeField] private float cameraAngleStep = 2.5f;

        // 카메라가 나무나 지형 안으로 들어가지 못하게 막는 바닥값.
        //
        // 지표에서 재는 높이다. 유칼립투스가 22m라 그보다 넉넉히 위여야 한다.
        // 지금 설정(6셀·75도·45도)에서는 높이가 142.6m라 안 걸리지만, 기울기를
        // 올리거나 시야각을 좁히면 높이가 급히 낮아진다 — 높이는 sin²(기울기)에
        // 비례하고 시야각에 반비례한다. 그때 나무 속으로 들어가지 않게 하는 안전선이다.
        [Tooltip("카메라가 지표 위로 최소한 이만큼은 떠 있는다(m). 나무 높이보다 커야 한다.")]
        [Min(1f)]
        [SerializeField] private float cameraMinHeightMeters = 40f;


        // 나무는 확대했을 때만 선다. 멀리서는 지형 색이 정보이고, 나무를 그리면
        // 색을 가려 연료 판별이 오히려 어려워진다.
        //
        // 임계가 하나면 그 값 근처에서 휠을 한 칸만 건드려도 켜졌다 꺼졌다 껌뻑인다.
        // 그래서 켜는 값과 끄는 값을 따로 둔다(히스테리시스). 한 번 켜지면 훨씬
        // 축소할 때까지 유지되므로 경계에서 흔들릴 구간 자체가 없어진다.
        // 70/40에서 42/24로. 임계가 뜻하는 '화면 크기'를 그대로 두기 위해서다.
        //
        // 확대도는 줌 범위 전체를 로그로 0~100에 편 값이라, 범위가 넓어지면 같은
        // 화면 크기가 다른 점수를 갖는다. 최대 확대를 25셀에서 6셀로 내리면서
        // 범위가 ln(220/25)=2.17에서 ln(220/6)=3.60으로 벌어졌다.
        //
        //   나타나던 크기 48.0셀 → 100×ln(220/48.0)/3.60 = 42.3
        //   사라지던 크기 92.2셀 → 100×ln(220/92.2)/3.60 = 24.1
        //
        // 대응식이 아니라 임계 숫자를 고친 이유: 대응식의 일이 "휠 한 칸이 어디서나
        // 같은 점수"인데, 그건 실제 줌 범위를 그대로 펴야만 성립한다. 범위와 무관한
        // 기준으로 바꾸면 확대도 100이 최대 확대가 아니게 되고 눈금이 뭉개진다.
        //
        // 휠 칸수로 보면 히스테리시스 폭이 그대로다 — 전 30점/7.47 = 4.01칸,
        // 후 18점/4.51 = 3.99칸. 화면 크기가 같으니 당연한 결과이고, 이게 맞게
        // 고쳤다는 확인이기도 하다.
        [Tooltip("확대도가 이 값 이상이면 나무가 나타난다(0~100, 100이 최대 확대).")]
        [Range(0f, 100f)]
        [SerializeField] private float treeShowZoomLevel = 42f;

        [Tooltip("나타난 뒤 확대도가 이 값 밑으로 내려가면 사라진다. 켜는 값보다 낮아야 한다.")]
        [Range(0f, 100f)]
        [SerializeField] private float treeHideZoomLevel = 24f;

        // 나무 인스턴스 행렬을 청크 단위로 만들어 두고 다시 쓴다. 매 프레임 전부
        // 다시 만들면 그루당 0.39µs가 들어 2만 6천 그루에서 10.4ms였다.
        //
        // 작으면 청크 수가 늘어 화면 판정과 제출 횟수가 늘고, 크면 셀 하나가
        // 변할 때 다시 만드는 양이 커진다. 실측 근거는 Probe Tree Chunks 참조.
        [Tooltip("나무 인스턴스를 묶어 보관하는 청크 한 변의 셀 수.")]
        [Range(4, 64)]
        [SerializeField] private int treeChunkCells = 16;

        // 거리에 따라 먼 나무를 솎아낸다.
        //
        // 비용은 확대도가 아니라 그루 수에 붙는다. 확대도 68의 나쁜 자리(72,225그루
        // 5.49ms)가 확대도 40의 좋은 자리(43,185그루 6.18ms)와 비슷하게 나온 것이
        // 그 증거다. 확대도는 대리 변수고 진짜 변수는 카메라가 내리막을 보느냐다.
        // 그래서 표시 임계를 올리는 것으로는 안 되고 먼 쪽을 솎아야 한다.
        //
        // 가까운 밀도는 건드리지 않는다 — 눈으로 적절하다고 판정한 것이 그 밀도다.
        [Tooltip("이 거리(셀)까지는 나무를 그대로 다 그린다. 그 너머부터 솎아낸다.")]
        [Min(5f)]
        [SerializeField] private float treeThinStartCells = 12f;

        [Tooltip("가장 먼 단계에서 남기는 비율. 0.25면 네 그루 중 한 그루만 남는다.")]
        [Range(0.05f, 1f)]
        [SerializeField] private float treeThinMinRatio = 0.25f;

        [Tooltip("거리 단계 수. 연속으로 하면 청크가 매 프레임 다시 만들어진다.\n" +
                 "잘게 끊을수록 부드럽지만 재생성이 늘어난다.")]
        [Range(1, 8)]
        [SerializeField] private int treeThinBands = 4;

        [Header("급수 지점")]
        [Min(0)]
        [SerializeField] private int waterPointCount = 3;

        // 여러 대를 한 번에 이동시키면 전부 한 점으로 몰려 서로 겹친다.
        // 목표 지점 둘레로 이 거리만큼 떼어 놓는다. 유닛 표식이 3셀이라
        // 4셀이면 표식이 딱 안 붙는 최소치에 여유가 조금 있는 정도다.
        // 선택 원과 경로 선은 3D 리본으로 그린다. 격자 텍스처에 그으면 셀 하나가
        // 텍셀 하나라 굵기가 20m로 고정되고, 최대 확대에서 180px짜리 띠가 된다.
        [Tooltip("선택 원·경로 선의 화면 굵기(px). 확대도와 무관하게 일정하다.")]
        [Range(1f, 12f)]
        [SerializeField] private float overlayLineWidthPixels = 3f;

        [Tooltip("점선의 한 마디 길이(px). 빈 칸은 이 값의 절반이다.")]
        [Range(2f, 40f)]
        [SerializeField] private float overlayDashPixels = 12f;

        // 호주 배경이라 좌측통행이다. 그리는 자리만 옮기고 시뮬 좌표는 그대로 둔다 —
        // 소방차 위치는 어디에 물을 뿌리느냐를 정하므로 흔들면 판 결과가 바뀐다.
        // 도로 최소 폭이 1셀이므로 차량 중심이 도로 밖으로 나가지 않게 0.5셀로 자른다.
        [Tooltip("좌측통행 차선 오프셋(셀). 그리기 전용이며 도로 폭 안에서만 민다.")]
        [Range(0f, 0.5f)]
        [SerializeField] private float roadLaneOffsetCells = 0.25f;

        [Tooltip("선택된 유닛 주위 원의 반지름(셀). \"선택됨\"만 뜻한다.")]
        [Min(0.2f)]
        [SerializeField] private float selectionRingRadiusCells = 1.5f;

        [Tooltip("유닛끼리 최소한 이만큼(셀)은 떨어뜨린다. 0이면 분산하지 않는다.")]
        [Min(0f)]
        [SerializeField] private float unitSpacingCells = 4f;

        [Tooltip("이 거리(셀) 안에 들어오면 급수가 시작된다.")]
        [SerializeField] private float waterPointRadiusCells = 4f;

        [Tooltip("초당 급수량(L). 왕복 시간이 진압 능력을 좌우하므로 넉넉해야 한다.")]
        [SerializeField] private float waterPointRefillPerSecond = 800f;

        public int TruckCount => Mathf.Max(1, truckCount);
        public float TruckWaterCapacity => truckWaterCapacity;
        public float TruckSpeedCellsPerSecond => truckSpeedCellsPerSecond;
        public float RoadSpeedMultiplier => roadSpeedMultiplier;
        public float SprayRangeCells => sprayRangeCells;
        public float SprayWaterPerCell => sprayWaterPerCell;
        public float SprayDurationSeconds => Mathf.Max(0.01f, sprayDurationSeconds);
        public float SprayMoistureGain => sprayMoistureGain;
        public float SprayHeatReduction => sprayHeatReduction;

        public float ChaseRangeMultiplier => Mathf.Max(1f, chaseRangeMultiplier);

        public float RedeployRangeCells => Mathf.Max(0f, redeployRangeCells);

        public float ApproachMarginCells => Mathf.Max(0f, approachMarginCells);

        public float MinApproachCells => Mathf.Max(0f, minApproachCells);

        public float TargetWaterWeight => Mathf.Max(0f, targetWaterWeight);

        public float TargetDistanceWeight => Mathf.Max(0f, targetDistanceWeight);

        public int TargetSelectionMode => Mathf.Clamp(targetSelectionMode, 0, 2);

        public float InnerTargetRatio => Mathf.Clamp(innerTargetRatio, 0.1f, 1f);

        public float ZoneFreeChaseAfterSeconds => Mathf.Max(0f, zoneFreeChaseAfterSeconds);

        public float IndirectWetTargetMoisture => indirectWetTargetMoisture;
        public float SuppressionSearchRadiusCells => suppressionSearchRadiusCells;
        public float TruckRetreatDanger => truckRetreatDanger;
        public float RetreatLeadSeconds => Mathf.Max(0f, retreatLeadSeconds);

        public float RetreatMarginSeconds => Mathf.Max(0f, retreatMarginSeconds);

        public float RetreatCooldownSeconds => Mathf.Max(0f, retreatCooldownSeconds);

        public float RetreatHardFloorSeconds => Mathf.Max(0f, retreatHardFloorSeconds);
        public float RetreatSpeedMultiplier => Mathf.Max(1f, retreatSpeedMultiplier);
        public int RetreatDirectionSamples => Mathf.Max(1, retreatDirectionSamples);
        public float RetreatRetargetSeconds => Mathf.Max(0.05f, retreatRetargetSeconds);
        public float RetreatMarginCells => retreatMarginCells;
        public float TruckResumeDanger => truckResumeDanger;
        public float BoardingRadiusCells => boardingRadiusCells;
        public float CrewSpeedCellsPerSecond => crewSpeedCellsPerSecond;
        public float FirebreakSecondsPerCell => Mathf.Max(0.01f, firebreakSecondsPerCell);
        public float PrescribedBurnFuelFraction => Mathf.Clamp01(prescribedBurnFuelFraction);
        public int WinterTrainingLevelLimit => winterTrainingCosts.Length;
        public int WinterTrainingCost(int completedLevel) => winterTrainingCosts[completedLevel];
        public float WinterTrainingGameMinutes => Mathf.Max(1f, winterTrainingGameMinutes);
        public float TrainingWorkBonusPerLevel => Mathf.Max(0f, trainingWorkBonusPerLevel);
        public int SprinklerCost => Mathf.Max(0, sprinklerCost);
        public int VillageWaterTankCost => Mathf.Max(0, villageWaterTankCost);
        public int SprinklerLimit => Mathf.Max(0, sprinklerLimit);
        public int VillageWaterTankLimit => Mathf.Max(0, villageWaterTankLimit);
        public int SprinklerRadius => Mathf.Max(1, sprinklerRadius);
        public float SprinklerMoistureFloor => Mathf.Clamp(sprinklerMoistureFloor, 0f, 100f);
        public float CrewWorkRadiusCells => crewWorkRadiusCells;
        public int CrewFirebreakWidthCells => Mathf.Max(1, crewFirebreakWidthCells);

        /// <summary>비화재 계절의 대원 방화선 폭.</summary>
        public int CrewFirebreakWidthCellsOffSeason =>
            Mathf.Max(1, crewFirebreakWidthCellsOffSeason);

        /// <summary>
        /// 계절에 맞는 대원 방화선 폭. <b>고르는 규칙을 한 곳에 둔다</b> —
        /// <see cref="PlanHoldSecondsFor"/>와 같은 모양이다.
        ///
        /// 유닛 레이어는 이 함수를 안 부른다. 계절을 아는 쪽(러너·벤치)이
        /// 결과값만 <c>UnitManager.CrewFirebreakWidth</c>로 내려 준다.
        /// </summary>
        public int CrewFirebreakWidthFor(bool fireSeason) =>
            fireSeason ? CrewFirebreakWidthCells : CrewFirebreakWidthCellsOffSeason;

        public float DozerFirebreakSecondsPerCell => Mathf.Max(0.01f, dozerFirebreakSecondsPerCell);
        public float DozerSpeedCellsPerSecond => Mathf.Max(0.01f, dozerSpeedCellsPerSecond);

        public float DozerRoadSpeedMultiplier => Mathf.Max(1f, dozerRoadSpeedMultiplier);

        public float DozerWorkSpeedFraction => Mathf.Max(0.05f, dozerWorkSpeedFraction);
        public float DozerHireCostPerGameHour => Mathf.Max(0f, dozerHireCostPerGameHour);
        public int DozerFirebreakWidthCells => Mathf.Max(1, dozerFirebreakWidthCells);

        public float ZoomMinCellsVisible => Mathf.Max(2f, zoomMinCellsVisible);
        public float ZoomMaxCellsVisible => Mathf.Max(ZoomMinCellsVisible, zoomMaxCellsVisible);
        public float ZoomStepPerNotch => zoomStepPerNotch;

        /// <summary>지형 높이 표시 과장. 표시 전용이다.</summary>
        public float TerrainExaggeration => TerrainExaggerationLevels[TerrainExaggerationIndex];

        private int TerrainExaggerationIndex
        {
            get
            {
                float value = Mathf.Clamp(terrainExaggeration, LowTerrainExaggeration, HighTerrainExaggeration);
                if (value <= (LowTerrainExaggeration + DefaultTerrainExaggeration) * .5f) return 0;
                return value <= (DefaultTerrainExaggeration + HighTerrainExaggeration) * .5f ? 1 : 2;
            }
        }

        /// <summary>표시 과장을 지정 방향으로 한 단계 순환한다.</summary>
        public float StepTerrainExaggeration(float direction)
        {
            int count = TerrainExaggerationLevels.Count;
            int index = (TerrainExaggerationIndex + Math.Sign(direction) + count) % count;
            return terrainExaggeration = TerrainExaggerationLevels[index];
        }

        public float CameraTiltDegrees => Mathf.Clamp(cameraTiltDegrees, 15f, 90f);
        public float CameraFieldOfView => Mathf.Clamp(cameraFieldOfView, 20f, 80f);
        public float CameraAngleStep => Mathf.Max(0.5f, cameraAngleStep);

        /// <summary>카메라가 지표 위로 최소한 유지하는 높이(m).</summary>
        public float CameraMinHeightMeters => Mathf.Max(1f, cameraMinHeightMeters);

        /// <summary>휠의 로그 눈금에서 최대 확대, 일반 확대, 지도 전체의 세 기울기를 잇는다.</summary>
        public float CameraTiltForVisibleCells(float cells)
        {
            float logCells = Mathf.Log(Mathf.Max(1f, cells));
            float middle = Mathf.Log(NormalViewCells);
            return cells <= NormalViewCells
                ? Mathf.SmoothStep(CloseViewPitch, CameraTiltDegrees,
                    Mathf.InverseLerp(Mathf.Log(ZoomMinCellsVisible), middle, logCells))
                : Mathf.SmoothStep(CameraTiltDegrees, OverviewPitch,
                    Mathf.InverseLerp(middle, Mathf.Log(ZoomMaxCellsVisible), logCells));
        }

        /// <summary>시야각을 한 단계 옮기고 결과를 돌려준다.</summary>
        public float StepCameraFov(float direction)
        {
            cameraFieldOfView = Mathf.Clamp(cameraFieldOfView + direction * CameraAngleStep,
                                            20f, 80f);
            return cameraFieldOfView;
        }

        /// <summary>
        /// 원근으로 바꾸면서 "화면 세로 몇 셀"의 뜻을 다시 정해야 했다.
        ///
        /// 직교에서는 화면 어디서나 축척이 같아 그냥 셀 수를 세면 됐다. 원근에서는
        /// 화면 위(먼 쪽)가 늘어나고 아래(가까운 쪽)가 좁아져 한 숫자로 안 잡힌다.
        ///
        /// 그래서 <b>화면 중앙 지점의 지면 축척</b>을 기준으로 삼는다.
        /// "화면 중앙과 같은 축척이 화면 전체에 걸쳐 있다면 세로로 몇 셀이 보이는가"다.
        /// 화면 전체의 실제 지면 범위(위 끝 광선 ~ 아래 끝 광선)를 쓰지 않은 이유는,
        /// 기울기가 낮아지면 위 끝 광선이 지평선에 가까워져 그 값이 발산하기 때문이다 —
        /// 기울기 25도·시야각 45도면 위 끝이 수평에서 2.5도라 지면 범위가 높이의
        /// 22.9배가 되고, "25셀"을 맞추려면 카메라를 22m까지 내려야 한다(나무 높이다).
        /// 중앙 축척 기준은 기울기를 바꿔도 그렇게 무너지지 않는다.
        ///
        ///   중앙에서 각도 1라디안당 지면 거리 = 높이 / sin²(기울기)
        ///   화면 세로 셀 수 = 시야각(rad) × 높이 ÷ sin²(기울기) ÷ 셀 크기
        ///
        /// 실제로 화면에 담기는 범위는 이 값보다 넓다(원근이 먼 쪽을 늘린다).
        /// 얼마나 넓은지는 기울기에 따라 달라지므로 벤치가 표로 찍는다.
        /// </summary>
        public float CameraHeightForVisibleCells(float visibleCells) =>
            CameraHeightForVisibleCells(visibleCells, CameraTiltDegrees);

        public float CameraHeightForVisibleCells(float visibleCells, float tilt)
        {
            float sin = Mathf.Sin(tilt * Mathf.Deg2Rad);
            return visibleCells * CellSizeMeters * sin * sin /
                   (CameraFieldOfView * Mathf.Deg2Rad);
        }

        /// <summary>위 식의 역. 카메라 높이에서 화면 세로 셀 수를 낸다.</summary>
        public float VisibleCellsForCameraHeight(float height) =>
            VisibleCellsForCameraHeight(height, CameraTiltDegrees);

        public float VisibleCellsForCameraHeight(float height, float tilt)
        {
            float sin = Mathf.Sin(tilt * Mathf.Deg2Rad);
            return height * (CameraFieldOfView * Mathf.Deg2Rad) /
                   Mathf.Max(0.0001f, sin * sin * CellSizeMeters);
        }

        /// <summary>
        /// 화면 위·아래 끝 광선이 기준 지면(y=0)에 닿는 거리. 카메라 지면 투영점 기준이다.
        /// 진단이 "실제로 담기는 범위"를 재는 데 쓴다. 위 끝이 수평 위로 넘어가면
        /// 지평선이 보이는 것이므로 무한대로 본다.
        /// </summary>
        public void GroundSpanAt(float height, out float near, out float far) =>
            GroundSpanAt(height, CameraTiltDegrees, out near, out far);

        public void GroundSpanAt(float height, float tilt, out float near, out float far)
        {
            float half = CameraFieldOfView * 0.5f;
            float lower = (tilt + half) * Mathf.Deg2Rad;   // 아래 끝 = 더 가파르다
            float upper = (tilt - half) * Mathf.Deg2Rad;   // 위 끝 = 더 눕는다

            near = height / Mathf.Tan(lower);
            far = upper <= 0.0001f ? float.PositiveInfinity : height / Mathf.Tan(upper);
        }

        /// <summary>나무 인스턴스를 묶어 보관하는 청크 한 변의 셀 수.</summary>
        public int TreeChunkCells => Mathf.Clamp(treeChunkCells, 4, 64);

        /// <summary>이 거리(셀)까지는 솎지 않는다.</summary>
        public float TreeThinStartCells => Mathf.Max(5f, treeThinStartCells);

        /// <summary>가장 먼 단계에서 남기는 비율.</summary>
        public float TreeThinMinRatio => Mathf.Clamp(treeThinMinRatio, 0.05f, 1f);

        /// <summary>거리 단계 수.</summary>
        public int TreeThinBands => Mathf.Clamp(treeThinBands, 1, 8);

        /// <summary>
        /// 카메라에서 그 거리(셀)에 있는 나무를 몇 비율로 남길지.
        ///
        /// 거리를 단계로 끊는다. 연속 함수로 하면 카메라가 조금만 움직여도 비율이
        /// 달라져 청크가 매 프레임 다시 만들어지고, 캐시를 만들어 놓고 못 쓰게 된다.
        /// 단계 안에서는 값이 같으므로 청크는 단계를 넘을 때만 다시 만들어진다.
        /// </summary>
        public float TreeKeepRatioAt(float distanceCells) =>
            TreeKeepRatioForBand(TreeBandAt(distanceCells));

        /// <summary>
        /// 단계 번호로 바로 비율을 낸다.
        ///
        /// 거리로 되돌려 묻지 말 것. 단계 1의 대표 거리(=시작 거리)를 TreeBandAt에
        /// 넣으면 경계라서 단계 0으로 떨어져 100%가 나온다. 그래서 단계 1이
        /// 아무것도 안 솎는 채로 돌고 있었다.
        /// </summary>
        public float TreeKeepRatioForBand(int band) =>
            Mathf.Lerp(1f, TreeThinMinRatio,
                       Mathf.Clamp(band, 0, TreeThinBands) / (float)TreeThinBands);

        /// <summary>그 거리가 몇 번째 단계인지. 0이면 솎지 않는 구간이다.</summary>
        public int TreeBandAt(float distanceCells)
        {
            float start = TreeThinStartCells;
            if (distanceCells <= start) return 0;

            // 단계 하나의 폭도 시작 거리로 잡는다. 노출 값을 셋으로 유지하기 위해서다.
            int band = Mathf.FloorToInt((distanceCells - start) / start) + 1;
            return Mathf.Clamp(band, 0, TreeThinBands);
        }

        /// <summary>나무가 나타나는 확대도(0~100).</summary>
        public float TreeShowZoomLevel => Mathf.Clamp(treeShowZoomLevel, 0f, 100f);

        /// <summary>
        /// 나무가 사라지는 확대도. 켜는 값을 넘지 못하게 막는다 —
        /// 끄는 값이 더 높으면 히스테리시스가 뒤집혀 영원히 껌뻑인다.
        /// </summary>
        public float TreeHideZoomLevel =>
            Mathf.Min(Mathf.Clamp(treeHideZoomLevel, 0f, 100f), TreeShowZoomLevel);

        /// <summary>
        /// 화면 세로 셀 수 → 확대도 0~100. 0이 최대 축소, 100이 최대 확대다.
        ///
        /// 선형이 아니라 <b>로그</b>로 잡는다. 휠 한 칸이 셀 수를 일정 비율
        /// (ZoomStepPerNotch)로 곱하기 때문이다. 선형으로 두면 축소 쪽 한 칸이
        /// 확대도를 17이나 움직이는 동안 확대 쪽 한 칸은 1도 못 움직여,
        /// "확대도 40"이 확대 구간에서는 사실상 의미가 없는 눈금이 된다.
        /// 로그로 두면 어느 구간에서든 휠 한 칸이 같은 폭만큼 움직인다.
        ///
        ///   확대도 = 100 × ln(최대셀 / 지금셀) ÷ ln(최대셀 / 최소셀)
        /// </summary>
        public float ZoomLevelAt(float visibleCells)
        {
            float span = Mathf.Log(ZoomMaxCellsVisible / ZoomMinCellsVisible);
            if (span <= 0.0001f) return 100f;

            float level = Mathf.Log(ZoomMaxCellsVisible / Mathf.Max(0.01f, visibleCells)) / span;
            return Mathf.Clamp01(level) * 100f;
        }

        /// <summary>확대도 → 화면 세로 셀 수. 위 식의 역이다. 보고·진단용.</summary>
        public float VisibleCellsAtZoomLevel(float level)
        {
            float span = Mathf.Log(ZoomMaxCellsVisible / ZoomMinCellsVisible);
            return ZoomMaxCellsVisible / Mathf.Exp(Mathf.Clamp01(level / 100f) * span);
        }
        public float EdgeScrollPixels => edgeScrollPixels;
        public float PanScreenHeightsPerSecond => panScreenHeightsPerSecond;

        public int WaterPointCount => Mathf.Max(0, waterPointCount);
        public float WaterPointRadiusCells => waterPointRadiusCells;
        public float WaterPointRefillPerSecond => waterPointRefillPerSecond;

        /// <summary>선택 원·경로 선의 화면 굵기(px).</summary>
        public float OverlayLineWidthPixels => Mathf.Clamp(overlayLineWidthPixels, 1f, 12f);

        /// <summary>점선의 한 마디 길이(px). 빈 칸은 이 값의 절반이다.</summary>
        public float OverlayDashPixels => Mathf.Clamp(overlayDashPixels, 2f, 40f);

        /// <summary>유닛 속도 배율의 하한. 이보다 느리면 판이 안 끝난다.</summary>
        public const float MinUnitSpeedScale = 0.1f;

        // 1 → 6 (2026-09-16 확정). 벤치는 8/27부터 ×6 세계(Revenue = 6f)를 재 왔고 상점 가격·SeasonFleet.EarnedPerMission·
        // 「미션 5부터 헬기 2기」가 전부 그 위에 서 있는데 애셋만 1이었다 — 「아직 안 정한 것 일곱」의 첫 줄(×6 대 ×10)이
        // 결정 없이 남아 있어서다. ×6 새 점수식이 미션 1~8에서 옛 표와 같은 자릿수라 가격표가 초반에 그대로 맞는다.
        // ×10을 안 고른 이유: ×6은 이미 벤치가 그 위에서 돌고 있었고 ×10을 고를 근거가 따로 없다. 설정 머리의
        // 「⚠ 수익 배율 6 (애셋 1)」이 사라진 것이 애셋이 먹었다는 확인이다.
        [Tooltip("발화 수익 전체에 곱하는 배율. 연료별 비율은 그대로 두고 크기만 옮긴다.")]
        [Min(0f)]
        [SerializeField] private float ignitionRevenueMultiplier = 6f;

        /// <summary>
        /// 발화 수익 배율. 연료 애셋의 금액에 곱한다.
        ///
        /// 연료 간 비율(유칼립투스 2.2배)은 실측에서 나온 값이라 건드리지 않고,
        /// <b>수익이 점수에서 차지하는 비중</b>만 이 값으로 옮긴다.
        /// 비용 상한의 기준에도 같은 배율이 걸린다 — 안 그러면 수익을 올릴 때
        /// 상한만 그대로 남아 벌이 상대적으로 가벼워진다.
        /// </summary>
        public float IgnitionRevenueMultiplier => Mathf.Max(0f, ignitionRevenueMultiplier);

        // 비화 수익 비율(0.5)은 걷어냈다. 비화를 원 화재에 흡수시키므로
        // 따로 값을 매길 대상이 없다. 왜 그렇게 했는지는 CLAUDE.md 참조 —
        // 요약하면 비화가 드물지 않아서(47건 중 46건) 그 규칙이 상시 발동했고,
        // 수익이 확산량과 양의 상관이 됐다.

        // 이동 배율은 Unit.MoveToward · Unit.AdvanceToward에서 한 번 곱한다.
        [Tooltip("모든 유닛의 이동 속도에 한 번 곱하고 개발 키 K/L 배율과 함께 적용한다.\n" +
                 "전체 재생 속도로 함께 느려지므로, 유닛이 불을 따라갈 수 있도록 이동 배율 기본값은 1.0이다.")]
        [Range(MinUnitSpeedScale, 1f)]
        [SerializeField] private float globalSpeedMultiplier = 1.0f;

        /// <summary>시뮬 초당 유닛 이동 속도 배율.</summary>
        public float GlobalSpeedMultiplier => Mathf.Clamp(globalSpeedMultiplier, MinUnitSpeedScale, 1f);

        /// <summary>
        /// 이동 두 원시 함수가 곱하는 <b>유효</b> 배율 = 전역 배율 × 개발 키(K/L) 배율. 캐시하지 않는다 — K/L이 바꾼다.
        /// 이 값을 읽는 곳은 <c>Unit.MoveToward</c> · <c>Unit.AdvanceToward</c>와 화면·검사의 파생값(이동 예상 시간 ·
        /// 스쿠퍼 급수 시간)뿐이어야 한다.
        /// </summary>
        public float EffectiveUnitSpeedScale => GlobalSpeedMultiplier * UnitSpeedScale;

        // 눈으로 고르는 값이라 애셋에 넣지 않는다. 직렬화하면 게임 중 키로
        // 만진 값이 .asset에 그대로 남아 벤치 기준이 조용히 바뀐다.
        [System.NonSerialized] private float unitSpeedScale = 1f;

        /// <summary>
        /// 개발 키(K/L)로 만지는 런타임 이동 속도 배율. 1 = 전역 배율(<see cref="GlobalSpeedMultiplier"/>)이 정한 출하 속도다.
        /// 실제로 곱해지는 값은 둘의 곱(<see cref="EffectiveUnitSpeedScale"/>)이다.
        ///
        /// <b>시뮬 값이다 — 낮추면 판 결과가 바뀐다.</b> 표시만 늦추는 값이 아니다.
        /// 유닛이 늦게 도착하면 그만큼 불이 더 번진다.
        ///
        /// 0으로 초기화된 애셋을 읽었을 때를 대비해 게터에서 막는다 —
        /// 직렬화 안 되는 필드라 초기화 경로에 따라 0이 될 수 있고, 0이면
        /// 유닛이 영원히 안 움직인다.
        /// </summary>
        public float UnitSpeedScale
        {
            get => unitSpeedScale > 0f ? unitSpeedScale : 1f;
            set => unitSpeedScale = Mathf.Clamp(value, MinUnitSpeedScale, 1f);
        }

        /// <summary>키 한 번에 0.1씩. 0.1~1.0.</summary>
        public float StepUnitSpeedScale(float direction)
        {
            UnitSpeedScale = Mathf.Round((UnitSpeedScale + direction * 0.1f) * 10f) / 10f;
            return UnitSpeedScale;
        }

        /// <summary>
        /// 좌측통행 차선 오프셋(셀). <b>그리기 전용이다.</b>
        ///
        /// 도로 최소 폭(<see cref="RoadWidthMin"/>)의 절반을 넘지 않게 자른다.
        /// 넘기면 차가 도로 밖 풀밭 위를 달리는 그림이 된다.
        /// </summary>
        public float RoadLaneOffsetCells =>
            Mathf.Clamp(roadLaneOffsetCells, 0f, RoadWidthMin * 0.5f);

        /// <summary>선택된 유닛 주위 원의 반지름(셀).</summary>
        public float SelectionRingRadiusCells => Mathf.Max(0.2f, selectionRingRadiusCells);

        /// <summary>유닛끼리 떼어 놓을 최소 거리(셀). 0이면 분산하지 않는다.</summary>
        public float UnitSpacingCells => Mathf.Max(0f, unitSpacingCells);

        public int GridWidth => Mathf.Max(1, gridWidth);
        public int GridHeight => Mathf.Max(1, gridHeight);
        public float CellSizeMeters => Mathf.Max(0.01f, cellSizeMeters);
        public float TickInterval => Mathf.Max(0.001f, tickInterval);

        /// <summary>1배속의 실시간 1초에 해당하는 시뮬 초.</summary>
        public float PlaybackRate => float.IsFinite(playbackRate) && playbackRate > 0f ? playbackRate : DefaultPlaybackRate;
        public float BaseHeatTransfer => baseHeatTransfer;
        public float DiagonalFactor => diagonalFactor;
        public float HeatDissipationRate => heatDissipationRate;

        public float IgnitionIntervalGameMinutes => ignitionIntervalGameMinutes;

        /// <summary>
        /// 정산 유예(시뮬 초). 이 시간이 지나면 다음 화재가 온다.
        /// 실시간 길이는 1배속 재생 배율로 정한다.
        /// </summary>
        public float ReportGraceSeconds => Mathf.Max(0f, reportGraceSeconds);

        /// <summary>
        /// 마을(건물) 소실 감점의 배율. <b>이 감점은 규모 상한 밖이다.</b>
        ///
        /// 1.0으로 시작한다 — 층만 바꾸고 크기는 안 바꾼다("한 번에 하나만").
        /// 상한 밖으로 나오면 같은 값이 훨씬 무거워지므로, 크기는 그 효과를
        /// 재고 나서 정한다.
        /// </summary>
        public float AssetLossScale => Mathf.Max(0f, assetLossScale);


        /// <summary>
        /// 대원이 서 있는 자리 둘레에서 안 타는 셀 비율을 재는 반경(셀).
        /// 2면 5×5 = 25셀을 본다. 복사열이 거리 제곱으로 주므로 좁게 본다.
        /// </summary>
        public int CrewGroundShelterRadiusCells => Mathf.Max(1, crewGroundShelterRadiusCells);

        /// <summary>이 비율 아래면 보호 없음. 폭 1짜리 선이 대략 0.2다 —
        /// 긋기만 한 선은 안 지켜 준다.</summary>
        public float CrewGroundShelterFloor => Mathf.Clamp01(crewGroundShelterFloor);

        /// <summary>이 비율 위면 최대 보호. 폭 3 한가운데가 대략 0.6이다.</summary>
        public float CrewGroundShelterCeiling => Mathf.Clamp01(crewGroundShelterCeiling);

        /// <summary>최대 보호 배율. 소방차 방어 살수(0.2)보다 약해야 한다.</summary>
        public float CrewGroundShelterMultiplier => Mathf.Clamp01(crewGroundShelterMultiplier);

        /// <summary>
        /// 접어 둔 계획을 들고 있는 시간(시뮬 초). <b>0이면 보존 안 함이고 기본이 0이다.</b>
        ///
        /// 여름에는 켜면 안 된다 — 실측에서 순직이 44 → 66으로 늘고 점수가
        /// 26,000 → 24,116으로 내려갔다. 켤 조건은 계절 시계 도입 후 비화재
        /// 계절이다. CLAUDE.md 「여름에 대원이 화선 근처에서 일하는 것은
        /// 성립하지 않는다」를 먼저 읽을 것.
        /// </summary>
        public float CrewPlanHoldSeconds => Mathf.Max(0f, crewPlanHoldSeconds);

        /// <summary>비화재 계절의 계획 보존 시간(시뮬 초).</summary>
        public float CrewPlanHoldSecondsOffSeason =>
            Mathf.Max(0f, crewPlanHoldSecondsOffSeason);

        /// <summary>
        /// 계절에 맞는 계획 보존 시간. <b>고르는 규칙을 한 곳에 둔다</b> —
        /// 부르는 쪽마다 삼항 연산자를 쓰면 한 곳만 고쳐지는 날이 온다.
        ///
        /// 유닛 레이어는 이 함수를 안 부른다. 계절을 아는 쪽(러너·벤치)이
        /// 결과값만 <c>UnitManager.PlanHoldSeconds</c>로 내려 준다.
        /// </summary>
        public float PlanHoldSecondsFor(bool fireSeason) =>
            fireSeason ? CrewPlanHoldSeconds : CrewPlanHoldSecondsOffSeason;

        /// <summary>여름(화재 계절) 창 길이(게임 분).</summary>
        public float SummerGameMinutes => Mathf.Max(1f, summerGameMinutes);

        /// <summary>겨울(비화재 계절) 길이(게임 분).</summary>
        public float WinterGameMinutes => Mathf.Max(1f, winterGameMinutes);

        /// <summary>유예를 게임 분으로 환산한 값. 여름 길이 계산이 이 단위를 쓴다.</summary>
        public float ReportGraceGameMinutes => ReportGraceSeconds * FireTimeScale / 60f;
        public float MinIgnitionHeadroomCells => minIgnitionHeadroomCells;
        public float MissionLimitGameHours => missionLimitGameHours;

        public float FireScaleStepPerMission => Mathf.Max(0f, fireScaleStepPerMission);
        public float FireScaleMax => Mathf.Max(1f, fireScaleMax);

        public float LightHeliWater => Mathf.Max(1f, lightHeliWater);

        public float MediumHeliWater => Mathf.Max(1f, mediumHeliWater);

        public float SeatRetardant => Mathf.Max(1f, seatRetardant);

        public float AircraftSpeedCellsPerSecond => Mathf.Max(0.1f, aircraftSpeedCellsPerSecond);

        /// <summary>
        /// 기종별 속도(셀/시뮬초). 기종 값이 0 이하면 공통 기본값 <see cref="AircraftSpeedCellsPerSecond"/>다 —
        /// 「애셋에 있고 코드에 있는데 실행되지 않는 것」을 안 만들려고 옛 필드를 바탕값으로 남겼다.
        /// <c>Aircraft.SpeedOf</c>가 이것 하나를 읽는다. 값을 정한 뒤 옛 필드를 지울지는 그때 결정(툴팁).
        /// </summary>
        public float AircraftSpeedFor(Units.AircraftKind kind)
        {
            float own = kind switch
            {
                Units.AircraftKind.LightHeli => lightHeliSpeedCellsPerSecond,
                Units.AircraftKind.MediumHeli => mediumHeliSpeedCellsPerSecond,
                Units.AircraftKind.Seat => seatSpeedCellsPerSecond,
                Units.AircraftKind.Lat => latSpeedCellsPerSecond,
                Units.AircraftKind.Scooper => scooperSpeedCellsPerSecond,
                _ => 0f,
            };
            return own > 0f ? own : AircraftSpeedCellsPerSecond;
        }

        public float AerialDropRadiusCells => Mathf.Max(0f, aerialDropRadiusCells);

        public float AircraftReloadSeconds => Mathf.Max(0f, aircraftReloadSeconds);

        public float RetardantIgnitionMultiplier => Mathf.Max(1f, retardantIgnitionMultiplier);

        /// <summary>지연제가 사라지기까지의 시뮬 초. 게임 시간을 시뮬 시간으로 환산한다.</summary>
        public float RetardantSimSeconds =>
            Mathf.Max(1f, retardantGameHours * 3600f / FireTimeScale);

        public int RetardantLineWidth => Mathf.Max(1, retardantLineWidth);

        public float RetardantLitresPerCell => Mathf.Max(0.01f, retardantLitresPerCell);
        public float RetardantHeatDampFactor => Mathf.Clamp01(retardantHeatDampFactor);
        public float RetardantBlockConcentration => Mathf.Clamp01(retardantBlockConcentration);

        public float AircraftMaxWindSpeed => aircraftMaxWindSpeed;

        /// <summary>기체 종류별 재출격 대기(시뮬 초).</summary>
        public float TurnaroundSecondsFor(Units.AircraftKind kind)
        {
            // 스쿠퍼는 긴급 이탈 후 기지에서 기본 급수 시간만큼 기다린다.
            // 기지 재적재는 시간 기준이고 수면 급수는 활주 거리 기준이다.
            if (kind == Units.AircraftKind.Scooper) return ScooperScoopSeconds;

            float gameMinutes = kind switch
            {
                Units.AircraftKind.LightHeli => lightHeliTurnaroundGameMinutes,
                Units.AircraftKind.MediumHeli => mediumHeliTurnaroundGameMinutes,
                Units.AircraftKind.Lat => latTurnaroundGameMinutes,
                _ => seatTurnaroundGameMinutes,
            };
            return Mathf.Max(0f, gameMinutes) * 60f / FireTimeScale;
        }

        public float LightHeliTurnaroundGameMinutes => lightHeliTurnaroundGameMinutes;
        public float MediumHeliTurnaroundGameMinutes => mediumHeliTurnaroundGameMinutes;
        public float SeatTurnaroundGameMinutes => seatTurnaroundGameMinutes;
        public float LatTurnaroundGameMinutes => latTurnaroundGameMinutes;
        public float LatWater => Mathf.Max(1f, latWater);
        public int LatLineWidth => Mathf.Max(1, latLineWidth);
        public float LatLitresPerCell => Mathf.Max(1f, latLitresPerCell);
        public float LatMoistureGain => Mathf.Max(0f, latMoistureGain);
        public float FixedWingLoiterMinLoadFraction => Mathf.Clamp(fixedWingLoiterMinLoadFraction, 0.01f, 1f);
        public float FixedWingLoiterRadiusCells => Mathf.Max(1f, fixedWingLoiterRadiusCells);

        // ── 스쿠퍼 (수치는 전부 임시 — 필드 툴팁 참조) ──
        public float ScooperWater => Mathf.Max(1f, scooperWater);
        public float ScooperScoopSeconds => Mathf.Max(0.1f, scooperScoopSeconds);
        public float ScooperSkimSpeedCellsPerSecond => Mathf.Max(0.1f, scooperSkimSpeedCellsPerSecond);

        /// <summary>
        /// 스쿠퍼가 만재까지 달려야 하는 수면의 길이(셀) = 활주 속도 × 급수 시간. <b>최소 급수 구간 길이의 유일한 정의</b>다 —
        /// 지도에서 구간을 찾는 쪽(<see cref="FireGrid.ScoopRuns"/>)과 스쿠퍼가 채우는 쪽(<c>Aircraft</c>)이 둘 다 이 값을 읽는다.
        /// </summary>
        public float ScooperMinRunCells => ScooperSkimSpeedCellsPerSecond * ScooperScoopSeconds;
        public float ScooperHireCostPerGameHour => scooperHireCostPerGameHour;

        /// <summary>LAT 물 띠가 착화를 막는 시간(시뮬 초).</summary>
        public float LatWetBlockSeconds =>
            Mathf.Max(0f, latWetBlockGameMinutes) * 60f / FireTimeScale;
        public float AircraftRetargetRadiusCells => Mathf.Max(0f, aircraftRetargetRadiusCells);

        /// <summary>
        /// 기체 종류별 급수 속도(초당 L). 헬기는 수면에서 퍼 올리는 속도고, 스쿠퍼는 활주하며 차는 속도다 —
        /// 스쿠퍼는 달린 거리에 비례해 차므로 이동 배율(<see cref="EffectiveUnitSpeedScale"/>)이 그대로 곱해진다.
        /// </summary>
        public float ScoopLitresPerSecondFor(Units.AircraftKind kind) => kind switch
        {
            Units.AircraftKind.MediumHeli => Mathf.Max(1f, mediumHeliScoopLitresPerSecond),
            // 스쿠퍼는 속도가 아니라 급수 시간으로 정해진다 — 탑재량을 그 시간에 채우는 속도(초당 L)가 파생값이다.
            Units.AircraftKind.Scooper => ScooperWater / ScooperScoopSeconds * EffectiveUnitSpeedScale,
            _ => Mathf.Max(1f, lightHeliScoopLitresPerSecond),
        };

        /// <summary>기체 종류별 만재까지 걸리는 시뮬 초. 화면·덤프에 그대로 쓴다. 스쿠퍼는 이동 배율만큼 늘어난다.</summary>
        public float ScoopFullSecondsFor(Units.AircraftKind kind)
        {
            if (kind == Units.AircraftKind.Scooper) return ScooperScoopSeconds / EffectiveUnitSpeedScale;

            float capacity = kind == Units.AircraftKind.MediumHeli
                ? MediumHeliWater : LightHeliWater;
            return capacity / ScoopLitresPerSecondFor(kind);
        }

        public float MissionStartHour => missionStartHour;
        public float WindPeakHour => windPeakHour;
        public float WindDiurnalAmplitude => Mathf.Clamp(windDiurnalAmplitude, 0f, 0.9f);

        /// <summary>
        /// 하루 중 시각에 따른 풍속 배율.
        ///
        /// 판 구간의 평균이 정확히 1이 되도록 맞춘다. 그냥 코사인을 곱하면
        /// 판(8시간)이 오후 피크를 물고 있어 판 평균이 1.3배가 되고, 그러면
        /// 시간대 변화가 아니라 확산 밸런스 전체를 올리는 변경이 돼 버린다.
        /// 목적은 "시간대별로 갈리되 전체 세기는 그대로"다.
        /// </summary>
        public float WindDiurnalFactorAt(float hourOfDay)
        {
            float amplitude = WindDiurnalAmplitude;
            if (amplitude <= 0f) return 1f;

            return 1f + amplitude * (CosPhase(hourOfDay) - WindowMeanCos());
        }

        private float CosPhase(float hourOfDay) =>
            Mathf.Cos((hourOfDay - windPeakHour) / 24f * 2f * Mathf.PI);

        /// <summary>판 구간에서 코사인의 평균. 적분해서 닫힌 식으로 구한다.</summary>
        private float WindowMeanCos()
        {
            float length = Mathf.Max(0.01f, MissionLimitGameHours);
            float w = 2f * Mathf.PI / 24f;
            float from = (missionStartHour - windPeakHour) * w;
            float to = (missionStartHour + length - windPeakHour) * w;
            return (Mathf.Sin(to) - Mathf.Sin(from)) / (w * length);
        }

        public float LightHeliHireCostPerGameHour => lightHeliHireCostPerGameHour;
        public float MediumHeliHireCostPerGameHour => mediumHeliHireCostPerGameHour;
        public float SeatSortieCost => seatSortieCost;
        public float LatSortieCost => latSortieCost;

        /// <summary>기체 종류별 출격 1회 비용.</summary>
        /// <summary>고정익의 출격 1회 비용. 헬기는 시간당이라 0이다.</summary>
        public float SortieCostFor(Units.AircraftKind kind) => kind switch
        {
            Units.AircraftKind.Lat => latSortieCost,
            Units.AircraftKind.Seat => seatSortieCost,
            _ => 0f,
        };

        /// <summary>헬기의 시간당 임차료. 고정익은 출격당이라 0이다.</summary>
        public float HireCostPerGameHourFor(Units.AircraftKind kind) => kind switch
        {
            Units.AircraftKind.LightHeli => lightHeliHireCostPerGameHour,
            Units.AircraftKind.MediumHeli => mediumHeliHireCostPerGameHour,
            Units.AircraftKind.Scooper => scooperHireCostPerGameHour,
            _ => 0f,
        };

        public int TwoIgnitionMission => Mathf.Max(1, twoIgnitionMission);

        public int ThreeIgnitionMission => Mathf.Max(1, threeIgnitionMission);

        public int IgnitionRampMissions => Mathf.Max(0, ignitionRampMissions);
        public float FireScaleFuelGain => fireScaleFuelGain;
        public float FireScaleWindGain => fireScaleWindGain;

        /// <summary>미션 번호(0부터)에 해당하는 화재 규모 계수. 1.0이 첫 화재다.
        /// ⚠ 안 건드렸다 — 벤치 15여 곳(SimBench.cs)이 이 미션 축 그대로를 쓴다. 연차 축은
        /// 아래 <see cref="FireScaleAtYear"/>가 따로 쥔다.</summary>
        public float FireScaleAt(int missionIndex) =>
            Mathf.Min(FireScaleMax, 1f + Mathf.Max(0, missionIndex) * FireScaleStepPerMission);

        /// <summary>
        /// candidate B(6단, 2026-09-22) — 연차 축 규모 계수. 실제 게임의 난이도 축은 이제 이것이다
        /// (<c>Mission.TickStandby</c>가 <c>Season.Year</c>로 부른다). 값은 옛 <see cref="FireScaleAt"/>을
        /// 미션 1·3·5·7·9·11(=연차1~6 경계)에서 그대로 읽은 것이라 그 여섯 지점에서는 두 축이
        /// 정확히 같은 수를 낸다 — 옛 미션 축을 쓰던 벤치가 우연히도 다시 맞는 이유다.
        /// 「몇 해에 상한에 닿아야 하나가 곧 게임의 길이다」— 연차6(=상한) 이후로도 고정.
        /// </summary>
        private static readonly float[] YearFireScale = { 1.00f, 1.50f, 2.00f, 2.50f, 3.00f, 3.50f };

        public float FireScaleAtYear(int year) =>
            YearFireScale[Mathf.Clamp(year, 1, YearFireScale.Length) - 1];

        /// <summary>
        /// 그 미션에서 동시에 붙는 발화 건수. 규모 계수와 무관하다.
        ///
        /// 전환 미션 직전 구간은 확률적이다 — 계단이 아니라 경사로여야
        /// "가끔 두 곳에서 나는데 아직 감당된다"는 학습 구간이 생긴다.
        /// rng를 넘기지 않으면 확률 구간을 올림해 최대치를 돌려준다(벤치·표시용).
        /// </summary>
        public int SimultaneousIgnitionsAt(int missionIndex, System.Random rng = null)
        {
            int mission = Mathf.Max(0, missionIndex) + 1;   // 표시용 1부터
            int count = 1;

            if (RollIgnitionStep(mission, twoIgnitionMission, rng)) count++;
            if (RollIgnitionStep(mission, threeIgnitionMission, rng)) count++;

            return count;
        }

        /// <summary>연차 y에서 동시 발화가 「2건 이상」이 될 확률(0~1). 표는 <see cref="yearTwoIgnitionChance"/> — 연차 밖은 가장자리 값.</summary>
        public float TwoIgnitionChanceAtYear(int year) => Mathf.Clamp01(YearChanceAt(yearTwoIgnitionChance, year));

        /// <summary>연차 y에서 동시 발화가 「3건」이 될 확률(0~1, 2건 롤과 독립).</summary>
        public float ThreeIgnitionChanceAtYear(int year) => Mathf.Clamp01(YearChanceAt(yearThreeIgnitionChance, year));

        private static float YearChanceAt(float[] table, int year)
        {
            if (table == null || table.Length == 0) return 0f;
            return table[Mathf.Clamp(year, 1, table.Length) - 1];
        }

        /// <summary>연차 y에서 나올 수 있는 가장 적은 동시 발화 건수(확률이 100%인 롤만 센다) — 시작 화면 표시·벤치용.</summary>
        public int MinSimultaneousIgnitionsAtYear(int year) =>
            1 + (TwoIgnitionChanceAtYear(year) >= 1f ? 1 : 0) + (ThreeIgnitionChanceAtYear(year) >= 1f ? 1 : 0);

        /// <summary>연차 y에서 나올 수 있는 가장 많은 동시 발화 건수(확률이 0보다 큰 롤을 다 센다) — 시작 화면 표시·벤치용.</summary>
        public int MaxSimultaneousIgnitionsAtYear(int year) =>
            1 + (TwoIgnitionChanceAtYear(year) > 0f ? 1 : 0) + (ThreeIgnitionChanceAtYear(year) > 0f ? 1 : 0);

        /// <summary>시작 화면 미리보기용 글자 — 확률 구간이면 「1~2건」, 확정이면 「2건」.</summary>
        public string SimultaneousIgnitionsLabelAtYear(int year)
        {
            int min = MinSimultaneousIgnitionsAtYear(year), max = MaxSimultaneousIgnitionsAtYear(year);
            return min == max ? $"{max}건" : $"{min}~{max}건";
        }

        /// <summary>
        /// 진단 전용 — 연차별 판수 절벽(연차3→4)이 규모 몫인지 동시 발화 몫인지 가르는 실험과 끝점 측정에서만
        /// 쓴다(<c>Probe Year Cliff Decomposition</c> · <c>Measure Year Endpoint Sample</c>). null이면 평소대로
        /// 확률표(<see cref="yearTwoIgnitionChance"/> · <see cref="yearThreeIgnitionChance"/>)를 쓴다. 값을 넣으면 연차와
        /// 무관하게 그 값을 강제한다 — 실제 플레이 경로(<c>Mission.TickStandby</c>)는 이 값을 모르고 표를 읽는다.
        /// </summary>
        public static int? DebugForceSimultaneous = null;

        /// <summary>
        /// rng 없는 판 — 확률 구간은 올림해 <b>최대치</b>를 돌려준다(옛 <see cref="SimultaneousIgnitionsAt"/>과 같은 규칙 ·
        /// 벤치·표시용). 실제 발화는 rng를 받는 판이 정한다.
        /// </summary>
        public int SimultaneousIgnitionsAtYear(int year) =>
            DebugForceSimultaneous ?? MaxSimultaneousIgnitionsAtYear(year);

        /// <summary>
        /// 진단 전용 — 확률표를 갈아 끼워 다른 램프 모양의 판 수 곡선을 재는 실험에서만 쓴다
        /// (<c>Measure Year Ignition Mixture</c> · <c>Probe Year Ramp Wiring</c>). null이면 평소대로 확률표다.
        /// 값이 있으면 확률표 대신 이것을 읽는다 — 정한 표(2026-10-02 T3)와 다른 모양을 시험할 때 코드·애셋을 안 건드리려는 것이다.
        ///
        /// 연차마다 「2건 이상이 될 확률」·「3건이 될 확률」을 고정한다(옛 <see cref="RollIgnitionStep"/>과
        /// 같은 방식 — 해 안에서는 확률이 안 변한다). 건수 = 1 + [2건 롤] + [3건 롤]이고 두 롤은 독립이다.
        /// </summary>
        public sealed class YearIgnitionRamp
        {
            public readonly float[] TwoChance;
            public readonly float[] ThreeChance;

            public YearIgnitionRamp(float[] twoChance, float[] threeChance)
            {
                TwoChance = twoChance;
                ThreeChance = threeChance;
            }
        }

        public static YearIgnitionRamp DebugYearRamp = null;

        /// <summary>
        /// rng를 받는 판 — <b>실제 게임이 부르는 것</b>(<c>Mission.TickStandby</c>). <see cref="DebugForceSimultaneous"/>가 걸려
        /// 있으면 그 값이고 rng를 안 뽑는다. 아니면 건수 = 1 + [2건 롤] + [3건 롤] — 확률은 <see cref="DebugYearRamp"/>가 있으면
        /// 그것, 없으면 확률표다. 확률이 (0,1) 안일 때만 rng를 뽑는다 — 0이나 1인 해는 난수 흐름을 안 건드려 첫 발화 자리가
        /// 확정값 시절과 자리 하나까지 같다(옛 <see cref="RollIgnitionStep"/>과 같은 성질).
        /// </summary>
        public int SimultaneousIgnitionsAtYear(int year, System.Random rng)
        {
            if (DebugForceSimultaneous != null) return DebugForceSimultaneous.Value;

            YearIgnitionRamp ramp = DebugYearRamp;
            float two = ramp != null ? YearChanceAt(ramp.TwoChance, year) : TwoIgnitionChanceAtYear(year);
            float three = ramp != null ? YearChanceAt(ramp.ThreeChance, year) : ThreeIgnitionChanceAtYear(year);

            int count = 1;
            if (RollChance(two, rng)) count++;
            if (RollChance(three, rng)) count++;
            return count;
        }

        private static bool RollChance(float chance, System.Random rng)
        {
            if (chance >= 1f) return true;
            if (chance <= 0f) return false;
            return rng == null || rng.NextDouble() < chance;
        }

        /// <summary>
        /// candidate B 경계(미션 1·3·5·7·9·11 = 연차1~6). 미션 번호 하나가 그 경계 <= 인 첫 연차를 낸다
        /// (미션 2·3 → 연차2, 미션 11 초과는 연차6에 눌린다). 시작 화면 「시작 미션 번호」가 이걸로
        /// Season.Year를 맞춘다 — 없으면 화면 라벨(미션 N)과 실제 규모(Year=1 그대로)가 어긋난다.
        /// </summary>
        private static readonly int[] YearBoundaryMission = { 1, 3, 5, 7, 9, 11 };

        public int YearForMissionEquivalent(int mission)
        {
            for (int i = 0; i < YearBoundaryMission.Length; i++)
                if (mission <= YearBoundaryMission[i]) return i + 1;
            return YearBoundaryMission.Length;
        }

        /// <summary>
        /// 전환 미션에 도달했는지. 램프 구간 안이면 확률로 정한다.
        /// 램프 2판이면 전환 2판 전 0%, 1판 전 50%, 전환 미션 100%다.
        /// </summary>
        private bool RollIgnitionStep(int mission, int stepMission, System.Random rng)
        {
            if (mission >= stepMission) return true;

            int ramp = Mathf.Max(0, ignitionRampMissions);
            if (ramp == 0) return false;

            int before = stepMission - mission;      // 전환까지 남은 판 수
            if (before > ramp) return false;

            float chance = 1f - before / (float)ramp;
            if (chance <= 0f) return false;

            // rng가 없으면 표시·벤치 목적이므로 확률 구간을 "일어난다"로 본다.
            return rng == null || rng.NextDouble() < chance;
        }

        public float PointsPerSuppressedCell => pointsPerSuppressedCell;
        public float ContainmentRatioExponent => Mathf.Clamp01(containmentRatioExponent);

        /// <summary>통제 비율에 곱해질 완화 계수. 지수 0이면 항상 1(비율 무시).</summary>
        public float ContainmentFactor(float ratio01)
        {
            float exponent = ContainmentRatioExponent;
            if (exponent <= 0f) return 1f;
            return Mathf.Pow(Mathf.Clamp01(ratio01), exponent);
        }
        public int ProtectedBandCells => Mathf.Max(0, protectedBandCells);
        public float PointsPerProtectedCell => pointsPerProtectedCell;
        public float CrewDeathPenalty => crewDeathPenalty;
        public float TruckLossPenalty => truckLossPenalty;
        public float ArrivalBonusMax => arrivalBonusMax;
        public float ArrivalBonusZeroAtGameMinutes => Mathf.Max(1f, arrivalBonusZeroAtGameMinutes);
        public float ContainmentFractionBonusMax => containmentFractionBonusMax;

        /// <summary>
        /// 플레이어가 실제로 한 일의 양으로 결과 기반 보너스를 깎는 계수(0~1).
        /// 아무것도 안 한 판은 결과가 좋아도 0에 수렴한다.
        /// </summary>
        public float ContributionGate(float contributionCells) =>
            Mathf.Clamp01(contributionCells / Mathf.Max(1f, contributionReferenceCells));

        public float ContributionWetWeight => contributionWetWeight;


        public float WaterCostPerLitre => waterCostPerLitre;
        public float LostCellPenalty => lostCellPenalty;
        public float LostPenaltyCapFraction => Mathf.Clamp(lostPenaltyCapFraction, 0f, 4f);

        /// <summary>기여도 게이트가 1.0에 닿는 작업량. 덤프·툴팁 표시용.</summary>
        public float ContributionReferenceCells => contributionReferenceCells;

        /// <summary>극한 → 높음 한 칸의 물(셀당 살수량의 배수). 단계 진압 이후 0이 아니다 — 극한도 내려간다.</summary>
        public float SuppressionWaterExtremeMultiplier => suppressionWaterExtreme;

        /// <summary>
        /// 지금 실제로 쓰이는 밸런스 값을 한 블록으로 만든다.
        ///
        /// 코드 기본값이 아니라 이 인스턴스가 들고 있는 값 — 즉 애셋에서 읽힌 값 — 을 찍는다.
        /// 애셋에 이미 직렬화된 필드는 C# 기본값을 바꿔도 애셋이 이기는데, 이걸 네 번
        /// 놓쳤다(씬 참조 / 태양 각도 / 등고선 간격 / 점수 단가). 매번 "고쳤는데 안 먹는다"로
        /// 한참을 썼다. 한 줄만 보면 바로 갈리도록 게임 시작과 벤치 시작에서 찍는다.
        ///
        /// 자주 만지는 값 위주다. 여기 없는 값을 반복해서 만지게 되면 그때 추가할 것.
        /// </summary>
        public string DescribeBalance()
        {
            var sb = new System.Text.StringBuilder();

            sb.AppendLine($"[밸런스] 확산: baseHeat {BaseHeatTransfer:G} / " +
                          $"dissipation {HeatDissipationRate:G} / " +
                          $"fireTimeScale {FireTimeScale:G} / " +
                          $"판제한 {MissionLimitGameHours:G}시간 / " +
                          $"정산유예 {ReportGraceSeconds:G}초(게임 {ReportGraceGameMinutes:G}분)");

            sb.AppendLine($"[재생] 1배속에서 실시간 1초당 {PlaybackRate:G}시뮬초");

            sb.AppendLine($"[밸런스] 규모: 미션당 +{FireScaleStepPerMission:G} / " +
                          $"상한 {FireScaleMax:G} / " +
                          $"2건 미션 {TwoIgnitionMission} · 3건 미션 {ThreeIgnitionMission} · " +
                          $"램프 {IgnitionRampMissions}판");

            // 단계 진압: 한 칸 = 그 등급에서 한 등급 내려가는 물(셀당 살수량의 배수). 낮음의 한 칸은 곧 꺼짐이다.
            sb.AppendLine($"[밸런스] 진화: 단가 {PointsPerSuppressedCell:G} / " +
                          $"기여도기준 {ContributionReferenceCells:G} / " +
                          $"단계 진압 한 칸(×{SprayWaterPerCell:G}L) 낮음 {StepWaterUnits(FireIntensityGrade.Low):G} · " +
                          $"중간 {StepWaterUnits(FireIntensityGrade.Moderate):G} · " +
                          $"높음 {StepWaterUnits(FireIntensityGrade.High):G} · " +
                          $"극한 {StepWaterUnits(FireIntensityGrade.Extreme):G}");

            // 목표 선택은 "왜 저기로 갔지?"가 가장 자주 나오는 곳이다. 값이 안 먹는
            // 함정에 네 번 걸렸으므로 적용값을 직접 찍는다.
            string targetModeName = TargetSelectionMode switch
            {
                0 => "화선만", 1 => "모든 불", _ => "절충",
            };
            sb.AppendLine($"[밸런스] 목표: 모드 {TargetSelectionMode}({targetModeName})" +
                          $" / 물량가중 {TargetWaterWeight:G}" +
                          (TargetWaterWeight <= 0f ? " (거리만)" : " (비용 기반)") +
                          $" / 거리가중 {TargetDistanceWeight:G}" +
                          $" / 감쇠 {SprayHeatDampFactor:G} 반경 {SprayDampRadiusCells:G}" +
                          $" / 위험구역 유량 {HoldingSprayLitresPerSecond:G}L/s");

            // 유효 속도는 이동 배율을 한 번 적용한 값이다. 다른 줄의 기본 속도는 배율 적용 전이다.
            sb.AppendLine($"[밸런스] 이동 적용값: 전역 배율 {GlobalSpeedMultiplier:G}(임시) × 개발 키 {UnitSpeedScale:G} = {EffectiveUnitSpeedScale:G} → " +
                          $"소방차 {TruckSpeedCellsPerSecond * EffectiveUnitSpeedScale:G}셀/초 · 대원 {CrewSpeedCellsPerSecond * EffectiveUnitSpeedScale:G} · " +
                          $"불도저 {DozerSpeedCellsPerSecond * EffectiveUnitSpeedScale:G} · " +
                          $"항공 순항 경헬 {AircraftSpeedFor(Units.AircraftKind.LightHeli) * EffectiveUnitSpeedScale:G}셀/초");

            sb.AppendLine($"[밸런스] 바람: 기본 {WindSpeed:G} / 규모이득 {FireScaleWindGain:G} / " +
                          $"발생 {MissionStartHour:G}시 · 피크 {WindPeakHour:G}시 · " +
                          $"진폭 {WindDiurnalAmplitude:G}" +
                          (WindDiurnalAmplitude <= 0f ? " (일변화 없음)" : ""));

            sb.AppendLine($"[밸런스] 항공: 경헬기 {LightHeliWater:G}L / " +
                          $"중형 {MediumHeliWater:G}L / SEAT 지연제 {SeatRetardant:G}L / " +
                          $"투하반경 {AerialDropRadiusCells:G} / 기본 속도 공통 {AircraftSpeedCellsPerSecond:G}셀/초 " +
                          $"(경 {AircraftSpeedFor(Units.AircraftKind.LightHeli):G} · 중 {AircraftSpeedFor(Units.AircraftKind.MediumHeli):G} · " +
                          $"SEAT {AircraftSpeedFor(Units.AircraftKind.Seat):G} · LAT {AircraftSpeedFor(Units.AircraftKind.Lat):G}) / " +
                          $"이륙한계 {AircraftMaxWindSpeed:G}");

            sb.AppendLine($"[밸런스] 항공 운용: 헬기 급수 " +
                          $"경 {lightHeliScoopLitresPerSecond:G}L/s" +
                          $"(만재 {ScoopFullSecondsFor(Units.AircraftKind.LightHeli):F1}초)·" +
                          $"중형 {mediumHeliScoopLitresPerSecond:G}L/s" +
                          $"(만재 {ScoopFullSecondsFor(Units.AircraftKind.MediumHeli):F1}초) / " +
                          $"SEAT 대기 {SeatTurnaroundGameMinutes:G}분 / " +
                          $"LAT {LatWater:G}L·폭{LatLineWidth}·셀당{LatLitresPerCell:G}L·" +
                          $"대기 {LatTurnaroundGameMinutes:G}분·물띠 {latWetBlockGameMinutes:G}분 / " +
                          $"재조준 반경 {AircraftRetargetRadiusCells:G}");

            sb.AppendLine($"[밸런스] 스쿠퍼(수치 전부 임시): {ScooperWater:G}L · 기본 순항 {AircraftSpeedFor(Units.AircraftKind.Scooper):G}셀/초 · " +
                          $"기지 재적재 {ScooperScoopSeconds:G}초 · 수면 만재 {ScoopFullSecondsFor(Units.AircraftKind.Scooper):F1}초 · " +
                          $"기본 활주 {ScooperSkimSpeedCellsPerSecond:G}셀/초 · 최소 급수 구간 {ScooperMinRunCells:G}셀 · " +
                          $"임차 {ScooperHireCostPerGameHour:G}/게임시간 · 투하는 LAT 물 띠 방식(폭 {LatLineWidth} · 셀당 {LatLitresPerCell:G}L)");

            sb.AppendLine($"[밸런스] 지연제모델: 열감쇠 {RetardantHeatDampFactor:G} / " +
                          $"차단농도 {RetardantBlockConcentration:G}" +
                          (RetardantBlockConcentration <= 0f ? " (임계만)" : " (띠 안에서 착화 불가)"));

            sb.AppendLine($"[밸런스] 지연제: 임계배수 x{RetardantIgnitionMultiplier:G} / " +
                          $"지속 {retardantGameHours:G}게임시간 / 폭 {RetardantLineWidth}셀 / " +
                          $"셀당 {RetardantLitresPerCell:G}L / " +
                          $"헬기 시간당 {LightHeliHireCostPerGameHour:G}·" +
                          $"{MediumHeliHireCostPerGameHour:G} / " +
                          $"고정익 출격당 {SeatSortieCost:G}·{LatSortieCost:G}");

            sb.AppendLine($"[밸런스] 불도저: 기본 속도 {DozerSpeedCellsPerSecond:G}셀/초 / " +
                          $"도로배율 {DozerRoadSpeedMultiplier:G} / " +
                          $"방화선 {CrewFirebreakWidthCells:G}폭");

            sb.AppendLine($"[밸런스] 유닛: 추격 {RedeployRangeCells:G} / " +
                          $"살수사거리 {SprayRangeCells:G} / " +
                          $"트럭 기본 속도 {TruckSpeedCellsPerSecond:G}셀/초 / " +
                          $"물탱크 {TruckWaterCapacity:G}L");

            sb.AppendLine($"[밸런스] 후퇴: 위험임계 {TruckRetreatDanger:G} / " +
                          $"복귀 {TruckResumeDanger:G} / " +
                          $"상승 {UnitDangerRisePerSecond:G}/s / " +
                          $"쿨다운 {RetreatCooldownSeconds:G}s" +
                          (RetreatCooldownSeconds <= 0f ? " (끔)" : ""));

            sb.Append($"[밸런스] 점수: 도달 {ArrivalBonusMax:G} / " +
                      $"통제 {ContainmentFractionBonusMax:G} / " +
                      $"소실감점 {LostCellPenalty:G} / " +
                      $"감점상한 {LostPenaltyCapFraction:P0} / " +
                      $"순직 {CrewDeathPenalty:G}");

            return sb.ToString();
        }
        public float LostAssessRadiusCells => Mathf.Max(1f, lostAssessRadiusCells);

        public float DifficultyDistanceWeight => difficultyDistanceWeight;
        public float DifficultyFuelWeight => difficultyFuelWeight;
        public float DifficultyTerrainWeight => difficultyTerrainWeight;
        public float DifficultyConditionWeight => difficultyConditionWeight;

        public float DistanceLoCells => distanceLoCells;
        public float DistanceHiCells => distanceHiCells;
        public float FuelLoIntensity => fuelLoIntensity;
        public float FuelHiIntensity => fuelHiIntensity;
        public float SlopeLoDegrees => slopeLoDegrees;
        public float SlopeHiDegrees => slopeHiDegrees;
        public float AccessLoCells => accessLoCells;
        public float AccessHiCells => accessHiCells;
        public float SlopeShareOfTerrain => slopeShareOfTerrain;
        public float DifficultyMultiplierMin => difficultyMultiplierMin;
        public float DifficultyMultiplierMax => Mathf.Max(difficultyMultiplierMin, difficultyMultiplierMax);

        public float ConditionStep => conditionStep;
        public float StrongWindThreshold => strongWindThreshold;
        public float NoWaterNearbyCells => noWaterNearbyCells;
        public float HighPotentialThreshold => highPotentialThreshold;

        /// <summary>lo~hi 구간을 0~1로 편다. hi 이상은 1, lo 이하는 0.</summary>
        public static float Normalize(float value, float lo, float hi) =>
            Mathf.Clamp01((value - lo) / Mathf.Max(0.0001f, hi - lo));

        public float FireTimeScale => Mathf.Max(0.01f, fireTimeScale);
        public float HeatYieldKjPerKg => heatYieldKjPerKg;
        public float FuelLoadKgPerUnit => fuelLoadKgPerUnit;
        public float DefaultSpreadRate => defaultSpreadRate;
        public float MaxSpreadRate => Mathf.Max(0.001f, maxSpreadRate);
        public int IntensitySampleLogCount => intensitySampleLogCount;
        public float MacroSpreadLogInterval => macroSpreadLogInterval;
        public float SpreadWindowSeconds => Mathf.Max(1f, spreadWindowSeconds);
        public FuelType MeasurementFuel => measurementFuel;

        public float UnitDangerIntensityThreshold => Mathf.Max(1f, unitDangerIntensityThreshold);
        public float UnitDangerRisePerSecond => unitDangerRisePerSecond;

        public float MaxDangerRisePerSecond => Mathf.Max(0.01f, maxDangerRisePerSecond);

        public float DefensiveSprayLitresPerSecond => Mathf.Max(0f, defensiveSprayLitresPerSecond);

        public float DefensiveSprayDangerMultiplier =>
            Mathf.Clamp01(defensiveSprayDangerMultiplier);

        public float SprayHeatDampFactor => Mathf.Clamp01(sprayHeatDampFactor);

        public float SprayDampRefreshSeconds => Mathf.Max(0.05f, sprayDampRefreshSeconds);

        public float SprayDampRadiusCells => Mathf.Max(0f, sprayDampRadiusCells);

        public float HoldingSprayLitresPerSecond => Mathf.Max(1f, holdingSprayLitresPerSecond);
        public float UnitDangerFallPerSecond => unitDangerFallPerSecond;
        public float AboardDangerMultiplier => aboardDangerMultiplier;
        public float UnitDangerWarnLevel => unitDangerWarnLevel;
        public float UnitDangerCriticalLevel => unitDangerCriticalLevel;

        /// <summary>해당 강도 등급의 불이 위험을 미치는 반경(셀).</summary>
        public float DangerRadiusFor(FireIntensityGrade grade) => grade switch
        {
            FireIntensityGrade.Low => dangerRadiusLow,
            FireIntensityGrade.Moderate => dangerRadiusModerate,
            FireIntensityGrade.High => dangerRadiusHigh,
            _ => dangerRadiusExtreme,
        };

        /// <summary>위험 판정 시 훑어야 할 최대 반경. 극한 등급 반경이 상한이다.</summary>
        public float MaxDangerRadiusCells =>
            Mathf.Max(Mathf.Max(dangerRadiusLow, dangerRadiusModerate),
                      Mathf.Max(dangerRadiusHigh, dangerRadiusExtreme));

        public float IndirectRangeCells => indirectRangeCells;
        public float IndirectMoistureGain => indirectMoistureGain;
        public float WetMoistureDecayPerSecond => wetMoistureDecayPerSecond;

        public bool SpotFireEnabled => spotFireEnabled;
        public float SpotFireMinIntensity => Mathf.Max(1f, spotFireMinIntensity);
        public float SpotFireMinWindSpeed => spotFireMinWindSpeed;
        public float SpotFireChancePerSecond => spotFireChancePerSecond;
        public float SpotFireBaseDistanceCells => spotFireBaseDistanceCells;
        public float SpotFireWindFactor => spotFireWindFactor;
        public float SpotFireMaxDistanceCells => spotFireMaxDistanceCells;
        public float SpotFireSpreadDegrees => spotFireSpreadDegrees;

        /// <summary>화재선 강도(kW/m)를 등급으로 나눈다.</summary>
        public FireIntensityGrade GradeOf(float kilowattsPerMeter)
        {
            if (kilowattsPerMeter >= intensityExtremeThreshold) return FireIntensityGrade.Extreme;
            if (kilowattsPerMeter >= intensityHighThreshold) return FireIntensityGrade.High;
            if (kilowattsPerMeter >= intensityModerateThreshold) return FireIntensityGrade.Moderate;
            return FireIntensityGrade.Low;
        }

        /// <summary>
        /// 등급 경계(kW/m). 등급을 정하는 곳은 <see cref="GradeOf"/> 하나다 — 이 셋은 단계 진압 사다리의 눈금과
        /// 검사가 읽는 값이지 등급을 따로 계산하라는 것이 아니다.
        /// </summary>
        public float GradeThresholdModerate => intensityModerateThreshold;
        public float GradeThresholdHigh => intensityHighThreshold;
        public float GradeThresholdExtreme => intensityExtremeThreshold;

        public float SmoulderThreshold => smoulderThreshold;
        public float SmoulderHeatFraction => smoulderHeatFraction;
        public float SmoulderReigniteSeconds => smoulderReigniteSeconds;

        // ── 단계 진압 사다리 ─────────────────────────────────────────────
        // 연소 셀의 강도(kW/m)를 한 줄 사다리 위의 자리로 본다. 사다리의 눈금은 등급 경계(500 · 3000 · 7000)고
        // 칸 비용은 위 표(낮음 1.25 · 중간 2.5 · 높음 6 · 극한 12 — 단위는 셀당 살수량)다.
        //
        //   자리(물 단위)  0 ─ 낮음 ─ 1.25 ─ 중간 ─ 3.75 ─ 높음 ─ 9.75 ─ 극한 ─ 21.75
        //   강도(kW/m)     0 ─ 500 ──────── 3000 ────────── 7000 ───────── 14000 이상
        //
        // 셀이 가진 물이 쌓이면(Cell.suppression, 단위 그대로) 자리가 그만큼 내려가고, 내려간 자리를 강도로
        // 되돌린 값이 그 셀의 현재 강도다. 등급은 그 강도를 GradeOf에 넣어 읽는다 — 등급을 정하는 곳은 여전히
        // GradeOf 하나다. 극한 칸의 꼭대기는 강도 14,000(= 극한 경계의 두 배)에서 전액이고, 그보다 약한 극한은
        // 비례해 싸다. 이렇게 해야 사다리가 경계에서 끊기지 않아, 자연 감쇠로 경계를 넘는 셀이 갑자기 뛰지 않는다.

        /// <summary>사다리 한 칸 비용의 하한(단위). 0이면 그 칸이 공짜라 사다리가 무너진다.</summary>
        private const float MinLadderStepUnits = 0.05f;

        /// <summary>
        /// 그 등급에서 한 칸 내려가는 데 드는 물(단위 = <see cref="SprayWaterPerCell"/>).
        /// 낮음의 한 칸은 곧 꺼짐이다.
        /// </summary>
        public float StepWaterUnits(FireIntensityGrade grade) => Mathf.Max(MinLadderStepUnits, grade switch
        {
            FireIntensityGrade.Low => suppressionWaterLow,
            FireIntensityGrade.Moderate => suppressionWaterModerate,
            FireIntensityGrade.High => suppressionWaterHigh,
            _ => suppressionWaterExtreme,
        });

        /// <summary>그 등급에서 한 칸 내려가는 데 드는 물(L). 0이 아니다 — 극한도 내려간다.</summary>
        public float SuppressionWaterFor(FireIntensityGrade grade) =>
            SprayWaterPerCell * StepWaterUnits(grade);

        /// <summary>
        /// 이 강도(kW/m)의 불을 <b>완전히 끄는 데</b> 드는 물(단위). 사다리 위의 자리다.
        /// 강도가 0이면 0 — 이미 꺼진 것과 같다.
        /// </summary>
        public float LadderUnitsFor(float intensity)
        {
            if (intensity <= 0f) return 0f;

            float t1 = intensityModerateThreshold;
            float t2 = Mathf.Max(t1 + 1f, intensityHighThreshold);
            float t3 = Mathf.Max(t2 + 1f, intensityExtremeThreshold);
            float low = StepWaterUnits(FireIntensityGrade.Low);
            float moderate = StepWaterUnits(FireIntensityGrade.Moderate);
            float high = StepWaterUnits(FireIntensityGrade.High);
            float extreme = StepWaterUnits(FireIntensityGrade.Extreme);

            if (intensity < t1) return low * intensity / Mathf.Max(1f, t1);

            float atModerate = low;
            if (intensity < t2) return atModerate + moderate * (intensity - t1) / (t2 - t1);

            float atHigh = atModerate + moderate;
            if (intensity < t3) return atHigh + high * (intensity - t2) / (t3 - t2);

            float atExtreme = atHigh + high;
            return atExtreme + extreme * Mathf.Clamp01((intensity - t3) / t3);
        }

        /// <summary>
        /// 자연 강도 <paramref name="naturalIntensity"/>인 불이 물을 <paramref name="spentUnits"/>(단위)만큼
        /// 맞은 뒤의 강도(kW/m). 물이 0이면 자연 강도 그대로고, 사다리 바닥까지 내려가면 0(꺼짐)이다.
        /// 물이 늘수록 줄기만 한다.
        /// </summary>
        public float WaterLoweredIntensity(float naturalIntensity, float spentUnits)
        {
            if (naturalIntensity <= 0f || spentUnits <= 0f) return naturalIntensity;

            float t1 = intensityModerateThreshold;
            float t2 = Mathf.Max(t1 + 1f, intensityHighThreshold);
            float t3 = Mathf.Max(t2 + 1f, intensityExtremeThreshold);
            float low = StepWaterUnits(FireIntensityGrade.Low);
            float moderate = StepWaterUnits(FireIntensityGrade.Moderate);
            float high = StepWaterUnits(FireIntensityGrade.High);

            float total = LadderUnitsFor(naturalIntensity);
            float p = total - spentUnits;   // 남은 자리
            if (p <= 0f) return 0f;

            float atModerate = low;
            float atHigh = atModerate + moderate;
            float atExtreme = atHigh + high;

            // 극한 칸 안 — 강도는 이 셀의 자연 강도에서 극한 경계까지 선형으로 내려간다.
            if (p >= atExtreme) return t3 + (naturalIntensity - t3) * (p - atExtreme) / (total - atExtreme);
            if (p >= atHigh) return t2 + (t3 - t2) * (p - atHigh) / high;
            if (p >= atModerate) return t1 + (t2 - t1) * (p - atModerate) / moderate;
            return t1 * p / low;
        }

        /// <summary>등급별 살수 효율. 강도가 높을수록 물이 닿아도 소용이 없다.</summary>
        public float SuppressionEffectiveness(FireIntensityGrade grade) => grade switch
        {
            FireIntensityGrade.Low => suppressionAtLow,
            FireIntensityGrade.Moderate => suppressionAtModerate,
            FireIntensityGrade.High => suppressionAtHigh,
            _ => suppressionAtExtreme,
        };

        /// <summary>
        /// 연소 진행도에 따른 출력 비율(1 → 0). 총량 보정을 뺀 값이라
        /// 착화 직후가 정확히 1이 되어 강도 표시에 쓰기 좋다.
        /// </summary>
        public float BurnOutputFraction(float progress01) =>
            Mathf.Pow(1f - Mathf.Clamp01(progress01), Mathf.Max(0f, burnIntensityFalloff));
        public float SlopeCoefficient => slopeCoefficient;
        public float SlopeMultiplierMin => slopeMultiplierMin;
        public float SlopeMultiplierMax => Mathf.Max(slopeMultiplierMin, slopeMultiplierMax);

        /// <summary>
        /// 연소 진행도(0=착화 직후, 1=소진)에 대한 열 출력 배율.
        /// ∫(1-p)^k dp = 1/(k+1) 이므로 (1+k)를 곱해 총 방출량을 1로 보존한다.
        /// 덕분에 지수를 올려도 전체 확산 속도는 그대로이고 출력 분포만 앞으로 쏠린다.
        /// </summary>
        public float BurnIntensityAt(float progress01)
        {
            float falloff = Mathf.Max(0f, burnIntensityFalloff);
            if (falloff <= 0f) return 1f;
            return (1f + falloff) * Mathf.Pow(1f - Mathf.Clamp01(progress01), falloff);
        }

        public float WindDirectionDegrees => windDirectionDegrees;
        public float WindSpeed => windSpeed;
        public float WindDownwindMultiplier => windDownwindMultiplier;
        public float WindCrosswindMultiplier => windCrosswindMultiplier;
        public float WindUpwindMultiplier => windUpwindMultiplier;

        /// <summary>바람이 불어가는 방향의 단위 벡터. 격자 좌표계(x=+동, y=+북) 기준.</summary>
        public Vector2 WindDirection
        {
            get
            {
                float radians = windDirectionDegrees * Mathf.Deg2Rad;
                return new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
            }
        }

        /// <summary>0~1로 정규화한 raw 풍속.</summary>
        public float WindStrength01 =>
            Mathf.Clamp01(windSpeed / Mathf.Max(0.01f, windSpeedReference));

        /// <summary>
        /// 실제 이방성에 적용되는 세기. 0이면 배율이 전부 1.0이 되어 완전한 원이 된다.
        /// 응답 지수로 중간 풍속의 길쭉함을 조절한다.
        /// </summary>
        public float WindAnisotropy01 =>
            Mathf.Pow(WindStrength01, Mathf.Max(0.01f, windResponseExponent));

        public float DefaultMoisture => defaultMoisture;
        public float TerrainNoiseScale => terrainNoiseScale;
        public int Seed => seed;

        /// <summary>수익 시간 계수의 자를 정하는 비율. 0이면 판 제한이 자다(옛 식). 툴팁에 실측이 있다.</summary>
        public float RevenueTimeScaleFraction => Mathf.Clamp01(revenueTimeScaleFraction);
        public FuelBand[] FuelBands => fuelBands;
        public float ElevationNoiseScale => elevationNoiseScale;
        public float ElevationMaxMeters => elevationMaxMeters;
        public int ElevationOctaves => Mathf.Max(1, elevationOctaves);
        public float ElevationPersistence => elevationPersistence;
        public float ElevationLacunarity => elevationLacunarity;
        public bool ElevationRidged => elevationRidged;

        public FuelType ForestFuel => forestFuel;
        public float ForestPatchScale => forestPatchScale;
        public float ForestPatchThreshold => forestPatchThreshold;

        public FuelType LinearFeatureFuel => linearFeatureFuel;
        public int RoadCount => Mathf.Max(0, roadCount);

        public FuelType BuildingFuel => buildingFuel;
        public int VillageCount => Mathf.Max(0, villageCount);
        public int VillageRadiusMin => Mathf.Max(1, villageRadiusMin);
        public int VillageRadiusMax => Mathf.Max(VillageRadiusMin, villageRadiusMax);
        public float VillageFillFraction => Mathf.Clamp01(villageFillFraction);
        public int VillageMinSpacingCells => Mathf.Max(0, villageMinSpacingCells);
        public int VillageRoadPullCells => Mathf.Max(0, villageRoadPullCells);
        public int RoadWidthMin => Mathf.Max(1, roadWidthMin);
        public int RoadWidthMax => Mathf.Max(RoadWidthMin, roadWidthMax);
        public bool GenerateRiver => generateRiver;
        public int RiverWidth => Mathf.Max(1, riverWidth);
        public float RiverAmplitudeCells => riverAmplitudeCells;
        public float RiverWaviness => riverWaviness;
        public float RiverWanderPerRow => riverWanderPerRow;
    }
}
