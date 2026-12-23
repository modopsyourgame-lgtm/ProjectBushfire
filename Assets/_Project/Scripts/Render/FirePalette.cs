using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>연료 타입 하나에 대응하는 디버그 색.</summary>
    [Serializable]
    public class FuelDebugColor
    {
        public FuelType fuel;
        public Color color = Color.magenta;
    }

    /// <summary>
    /// 격자 색상 전부. 코드에는 색 리터럴을 두지 않고 여기서만 읽는다.
    /// 색맹 대응 팔레트는 이 애셋을 하나 더 만들어 갈아끼우면 된다.
    /// </summary>
    [CreateAssetMenu(fileName = "FirePalette", menuName = "Bushfire/Fire Palette")]
    public class FirePalette : ScriptableObject
    {
        // 미착화 셀은 연료 타입 색을 그대로 쓴다(아래 Fuel Colors).
        // 초록 하나에 음영만 달리하던 방식은 조명 명암과 섞여 연료 구분이 불가능했다.
        [Header("화재 상태 색")]
        [Tooltip("갓 붙은 불과 극한 등급의 연소 셀 색.")]
        [SerializeField] private Color igniting = new Color(1.00f, 0.75f, 0.20f);

        [Tooltip("높음 등급의 연소 셀 색. 중간 등급은 낮음 등급의 색과 섞어 쓴다.")]
        [SerializeField] private Color burning = new Color(0.95f, 0.42f, 0.08f);
        [SerializeField] private Color burnt = new Color(0.08f, 0.07f, 0.07f);

        [Tooltip("완전 진화한 셀. 플레이어가 지켜낸 땅이라 한눈에 보여야 한다.")]
        [SerializeField] private Color suppressed = new Color(0.42f, 0.52f, 0.58f);

        [Tooltip("낮음 등급의 연소 셀 색. 옛 잔불 상태를 표시할 때에도 쓴다.")]
        [SerializeField] private Color smouldering = new Color(0.45f, 0.22f, 0.12f);

        [Tooltip("높음·극한 불 위에 표시하는 연기 색.")]
        [SerializeField] private Color fireSmoke = new Color(0.28f, 0.29f, 0.30f, 1f);

        public Color32 SmokeColor => fireSmoke;
        internal Color EmberColor => fireEmber;
        internal Color CharColor => burnt;
        internal Color FireLightColor => fireLight;
        internal Color FireEdgeColor => fireEdge;

        [SerializeField] private Color fireEmber = new(.57f, .17f, .085f);
        [SerializeField] private Color fireLight = new(1f, .74f, .31f);
        [SerializeField] private Color fireEdge = new(1f, .29f, .065f);

        [Tooltip("연소중 셀을 진행도에 따라 소진 색 쪽으로 섞는 정도.\n" +
                 "열 출력이 실제로 감쇠하므로 색도 같이 죽여야 활성 화선이 눈에 보인다. " +
                 "0이면 연소가 진행되어도 각 등급의 원래 색을 유지한다.")]
        [Range(0f, 1f)]
        [SerializeField] private float burningFadeStrength = 0.85f;

        [Header("일반 모드 연료 색 (자연스러운 식생)")]
        [Tooltip("일반 모드에서 쓰는 실제 식생 색. 명도 차이를 은은하게 두어 조명 명암과 자연스럽게 섞이게 한다.\n" +
                 "정확한 연료 판별은 분석 모드 연료 레이어가 담당한다.\n" +
                 "나중에 나무 스프라이트가 얹힐 바탕이므로 튀지 않아야 한다.\n" +
                 "비어 있으면 아래 디버그 색으로 대체된다.")]
        [SerializeField] private FuelDebugColor[] naturalFuelColors = Array.Empty<FuelDebugColor>();

        [Header("분석 모드 연료 레이어 색 (판별용 고대비)")]
        [Tooltip("연료 타입별 판별 색. 비어 있으면 Setup Prototype Scene이 기본값을 채운다.")]
        [SerializeField] private FuelDebugColor[] debugFuelColors = Array.Empty<FuelDebugColor>();

        [Tooltip("매핑이 없는 연료의 색. 실수를 바로 알아채도록 튀는 색이어야 한다.")]
        [SerializeField] private Color debugUnmappedFuel = Color.magenta;

        [Tooltip("소방서 채움. 출동 기점이라 한눈에 보여야 한다.\n" +
                 "소방차 금속 부품(fireTruckMetal, Y 0.92)과 흑백 휘도가 거의 같다(Y 0.90). 크기(140m 대 5m)로\n" +
                 "갈리므로 그대로 뒀다 — 육안에서 「안쪽이 탱크 같다」가 나오면 청회색 (0.80, 0.82, 0.90)으로.")]
        [SerializeField] private Color fireStation = new Color(0.95f, 0.95f, 0.98f);

        [Tooltip("소방서 테두리. 짙은 남색 (0.12, 0.16, 0.45), 휘도 Y 0.031.\n" +
                 "전에는 FireTruckColor를 빌려 썼다(2f0926a부터 근거 없이). 소방차가 산호가 되자\n" +
                 "소방차(산호 캡 + 흰 탱크)와 소방서(흰 판 + 산호 테)가 같은 두 색의 조합이 되어\n" +
                 "육안에서 소방서를 못 알아봤다. 그래서 뗐다.\n" +
                 "남색인 이유 — 이 지도의 따뜻한 것(산호 0.42 · 위험 구역 0.23 · 불 0.23~0.59 ·\n" +
                 "지형 0.09~0.32)과 색상 축에서 통째로 갈리고, 찬색 중에서는 물(0.16, 0.38, 0.72 · Y 0.12)보다\n" +
                 "4배 어둡고 청록 쪽이 아니다.\n" +
                 "경광등(fireTruckBeacon)과 같은 파랑 계열인 것은 뜻이 겹치는 것이 아니라 이어지는 것이다 —\n" +
                 "소방대의 파랑. 소방서와 소방차 지붕 표식이 한 식구로 읽힌다. 「경광등과 색이 같으니\n" +
                 "바꾸자」로 오기 전에 이 줄을 볼 것.\n" +
                 "짙은 숲(Y 0.09) 위에서 안 보이면 (0.18, 0.24, 0.55) · Y 0.058로 올리는 손잡이가 있다.\n" +
                 "거의 검정은 안 골랐다 — 밑그림자·탄 셀과 같은 값이라 한 색에 두 뜻을 또 만든다.")]
        [SerializeField] private Color fireStationOutline = new Color(0.12f, 0.16f, 0.45f);
        [SerializeField] private Color stationRoof = new Color(0.46f, 0.19f, 0.14f);
        [SerializeField] private Color stationWall = new Color(0.67f, 0.64f, 0.58f);
        [SerializeField] private Color stationBayDoor = new Color(0.07f, 0.09f, 0.12f);
        [SerializeField] private Color stationTrim = new Color(0.78f, 0.80f, 0.81f);

        [Tooltip("하천. 도로와 연료 타입이 같아 이 색으로 따로 구분한다.")]
        [SerializeField] private Color water = new Color(0.16f, 0.38f, 0.72f);

        [Tooltip("대원이 판 방화선. 맨흙.")]
        [SerializeField] private Color firebreak = new Color(0.42f, 0.33f, 0.24f);

        // 음영기복은 코드로 계산하지 않는다. 지형 메시 노멀에 Directional Light가 걸린다.
        // 광원 각도·강도는 씬의 Sun 오브젝트(SunController)에서 조절할 것.

        [Header("등고선")]
        // 씬 컴포넌트가 아니라 애셋에 둔다. 씬에 직렬화하면 코드 기본값을 바꿔도
        // 이미 만들어진 씬에는 안 먹고, Play 중 조절한 값도 Play를 끄면 사라진다.
        // 250m에서 100m으로 내렸다. 250m이면 고도 0~1000m 지도에 띠가 4개뿐이라
        // 완경사에서 선 사이가 29셀이 된다. 화면 세로가 48셀이니 화면에 선이
        // 한두 줄밖에 안 들어오고, 그러면 "간격이 좁다/넓다"를 견줄 대상이 없어
        // 경사를 못 읽는다. 등고선은 선 자체가 아니라 선의 조밀함이 정보다.
        [Tooltip("등고선 간격(m). 게임 중 [ · ] 키로 조절한다.")]
        [Min(1f)]
        [SerializeField] private float contourIntervalMeters = 100f;

        [Tooltip("[ · ] 한 번에 움직이는 폭(m).")]
        [SerializeField] private float contourIntervalStep = 50f;

        [SerializeField] private float contourIntervalMin = 25f;
        [SerializeField] private float contourIntervalMax = 1000f;

        public float ContourIntervalMeters => Mathf.Max(1f, contourIntervalMeters);

        /// <summary>등고선 간격을 한 단계 옮기고 결과를 돌려준다. direction은 -1 또는 +1.</summary>
        public float StepContourInterval(float direction)
        {
            contourIntervalMeters = Mathf.Clamp(
                contourIntervalMeters + direction * contourIntervalStep,
                contourIntervalMin, contourIntervalMax);
            return contourIntervalMeters;
        }

        // 일반 화면에도 등고선을 그린다. 표시 과장을 0.5로 내리면서 화면에서
        // 경사가 거의 안 보이게 됐는데, 경사는 확산 3대 변수 중 하나라 분석 뷰에
        // 들어가야만 읽을 수 있으면 곤란하다.
        //
        // 다만 아주 옅게 얹는다. 지형색(연료 종류)이 일반 화면의 주 정보이고
        // 등고선은 그 위에 얹히는 보조선이다. 진하게 그리면 연료 판별을 방해한다.
        [Tooltip("일반 화면 등고선 색. 분석 뷰와 따로 둔다.")]
        [SerializeField] private Color normalContour = new Color(0.16f, 0.13f, 0.10f);

        [Tooltip("일반 화면 등고선 농도. 0이면 안 그리고 1이면 색을 통째로 덮는다.")]
        [Range(0f, 1f)]
        [SerializeField] private float normalContourStrength = .10f;

        [Header("겨울")]
        [SerializeField] private Color winterGround = new Color(.95f, .97f, 1f);
        [SerializeField, Range(0f, 1f)] private float winterGroundCover = .86f;
        [SerializeField] private Color winterCanopy = new Color(.96f, .98f, 1f);
        [SerializeField] private Color winterLight = new Color(.84f, .90f, 1f);
        [SerializeField, Range(0f, 1f)] private float winterLightIntensity = .76f;
        [SerializeField] private Color winterFlake = new Color(.92f, .96f, 1f);
        [SerializeField, Min(.1f)] private float snowMeltSeconds = 2.5f;

        public Color32 WinterGroundColor => winterGround;
        public float WinterGroundCover => winterGroundCover;
        public Color WinterCanopyColor => winterCanopy;
        public Color WinterLightColor => winterLight;
        public float WinterLightIntensity => winterLightIntensity;
        public Color WinterFlakeColor => winterFlake;
        public float SnowMeltSeconds => Mathf.Max(.1f, snowMeltSeconds);

        [Header("분석 모드 — 블루프린트")]
        [SerializeField] private Color blueprintBackground = new Color(0.04f, 0.11f, 0.13f);
        [SerializeField] private Color blueprintTerrain = new Color(0.09f, 0.24f, 0.27f);
        // 헬기 로터. 동체와 따로 두는 이유는 재질이 다르기 때문이다 —
        // 날개는 불투명, 도는 원반은 반투명이다.
        [Tooltip("멈춰 있는 로터 날개 색.")]
        [SerializeField] private Color aircraftRotor = new Color(0.18f, 0.19f, 0.21f);

        [Tooltip("도는 로터를 대신하는 원반 색. 알파가 흐린 정도를 정한다.")]
        [SerializeField] private Color aircraftRotorDisc = new Color(0.72f, 0.75f, 0.78f, 0.22f);

        [Tooltip("물 대주기 호스(2026-12-21) — 물을 대주는 일반 소방차와 사다리차를 잇는 땅 위 호스. 어두운 회색.")]
        [SerializeField] private Color ladderSupplyHose = new Color(0.98f, 0.82f, 0.08f);
        [Tooltip("대원이 든 분사 호스(2026-12-23) — 가늘고 흰색(물 대주기 노란 호스와 헷갈리지 않게).")]
        [SerializeField] private Color crewHose = new Color(0.95f, 0.96f, 0.98f);

        [SerializeField] private Color blueprintContour = new Color(0.85f, 0.95f, 0.95f);
        [SerializeField] private Color blueprintLinearFeature = new Color(0.30f, 0.85f, 0.85f);

        [Tooltip("분석 모드에서 불·유닛을 배경 쪽으로 얼마나 죽일지. 1이면 완전히 사라진다.")]
        [Range(0f, 1f)]
        [SerializeField] private float analysisFade = 0.45f;

        [Tooltip("분석 모드의 자체 발광 세기. 조명은 그대로 받되 그늘이 뭉개지지 않게 바닥을 들어올린다.\n" +
                 "0이면 조명에 100% 맡기고(골짜기가 어두움), 1이면 조명 영향이 거의 사라진다.")]
        [Range(0f, 1f)]
        [SerializeField] private float analysisEmission = 0.45f;

        public float AnalysisEmission => analysisEmission;

        [Header("분석 모드 — 바람 레이어")]
        [SerializeField] private Color windWeak = new Color(0.35f, 0.85f, 0.35f);
        [SerializeField] private Color windModerate = new Color(0.95f, 0.90f, 0.25f);
        [SerializeField] private Color windStrong = new Color(0.95f, 0.30f, 0.20f);
        [SerializeField] private Color windExtreme = new Color(0.05f, 0.05f, 0.06f);

        [Tooltip("이 풍속부터 각각 중간·강함·매우강함 색으로 바뀐다.")]
        [SerializeField] private float windModerateSpeed = 25f;
        [SerializeField] private float windStrongSpeed = 55f;
        [SerializeField] private float windExtremeSpeed = 85f;

        [Header("분석 모드 — 화재 강도 레이어")]
        [SerializeField] private Color intensityLow = new Color(0.20f, 0.25f, 0.60f);
        [SerializeField] private Color intensityMid = new Color(0.95f, 0.75f, 0.20f);
        [SerializeField] private Color intensityHigh = new Color(1.00f, 0.20f, 0.10f);

        public Color32 BlueprintBackgroundColor => blueprintBackground;
        public Color32 BlueprintTerrainColor => blueprintTerrain;
        public Color32 BlueprintContourColor => blueprintContour;

        /// <summary>일반 화면에서 등고선을 그릴 만큼의 농도가 있는지.</summary>
        public bool DrawsNormalContour => normalContourStrength > 0.001f;

        /// <summary>
        /// 지형색 위에 일반 화면용 등고선을 옅게 섞는다.
        ///
        /// 색과 농도를 둘 다 여기서 꺼내 쓴다 — 렌더러가 색을 만들면 팔레트를
        /// 갈아 끼워도 그 색만 남는다. 색맹 대응 팔레트를 파일 하나로 붙이려면
        /// 색이 전부 이 애셋 안에 있어야 한다.
        /// </summary>
        public Color32 BlendNormalContour(Color32 ground)
        {
            float t = Mathf.Clamp01(normalContourStrength);

            return new Color32(
                (byte)Mathf.RoundToInt(Mathf.Lerp(ground.r, normalContour.r * 255f, t)),
                (byte)Mathf.RoundToInt(Mathf.Lerp(ground.g, normalContour.g * 255f, t)),
                (byte)Mathf.RoundToInt(Mathf.Lerp(ground.b, normalContour.b * 255f, t)),
                ground.a);
        }
        public Color32 BlueprintLinearFeatureColor => blueprintLinearFeature;

        /// <summary>분석 모드에서 불·유닛 색을 배경 쪽으로 눌러 데이터 레이어를 살린다.</summary>
        public Color32 Fade(Color32 source) =>
            Color32.Lerp(source, blueprintBackground, analysisFade);

        /// <summary>풍속 구간별 색. 약함 → 중간 → 강함 → 매우강함.</summary>
        public Color32 WindColorForSpeed(float speed)
        {
            if (speed >= windExtremeSpeed) return windExtreme;
            if (speed >= windStrongSpeed) return windStrong;
            if (speed >= windModerateSpeed) return windModerate;
            return windWeak;
        }

        /// <summary>화재 강도 0~1을 히트맵 색으로.</summary>
        public Color32 IntensityColor(float normalized)
        {
            normalized = Mathf.Clamp01(normalized);
            return normalized < 0.5f
                ? Color.Lerp(intensityLow, intensityMid, normalized * 2f)
                : Color.Lerp(intensityMid, intensityHigh, (normalized - 0.5f) * 2f);
        }


        [Header("유닛")]
        [Tooltip("소방차 차체(BrigadeTanker_B의 Body 슬롯 — 캡·장비함·바퀴 덮개·펌프 하우징).\n" +
                 "산호색이다. 전에는 빨강 (0.90, 0.15, 0.15)이었는데 위험 구역 (1.00, 0.15, 0.10)·\n" +
                 "연소중 (0.95, 0.42, 0.08)과 색이 거의 같았고, 흑백 휘도(Y 0.18)로는 초지(0.20)와도 같았다.\n" +
                 "산호 (1.00, 0.55, 0.60)는 Y 0.42로 그 셋과 갈린다. 대신 대원 주황 (1.00, 0.55, 0.15)과\n" +
                 "흑백에서는 같은 값(0.40)이 된다 — 두 겹침 중 불 쪽을 끊은 것이다. 소방차는 불 옆에 있는\n" +
                 "시간이 길고, 대원과는 크기·모양(14.9×4.9px 대 5.9×8.2px 덩어리)으로 갈리지만 불은\n" +
                 "셀 덩어리라 형태로 안 갈린다. 원래 물음이 「소방차가 안 보인다」였고 0.18 → 0.42가 그 답이다.\n" +
                 "\n" +
                 "빨강으로 되돌렸다 (2026-09-15). (0.86, 0.045, 0.025)는 코덱스 납품 3 MTL의 Body 값이다 — 이 메시(빨간\n" +
                 "직사각형 펌프차)가 그 색에 맞춰 만들어졌다. 은색 셔터·띠·범퍼(Light)와 검은 섀시·창·타이어(Dark)가\n" +
                 "빨강 위에서 갈리도록 배분된 것이라 산호 위에서는 부품 대비가 설계와 다르다. 휘도는 Y 0.154로\n" +
                 "산호(0.424)보다 어둡고 옛 빨강(0.183)보다도 어둡다 — 「소방차가 안 보인다」 쪽으로는 뒤로 가는 값이고\n" +
                 "보정은 일부러 안 넣었다. 밑그림자 고리·사거리 원이 생긴 뒤라 육안으로 다시 판정한다. 숫자 쪽은\n" +
                 "Probe Unit Visibility의 「Body 휘도 · 배경 최소 명도차」 줄이다.\n" +
                 "되돌릴 산호 값: (1.00, 0.55, 0.60)")]
        [SerializeField] private Color fireTruck = new Color(0.86f, 0.045f, 0.025f);

        [Tooltip("소방차의 은색 금속 부품(Light 슬롯 — 셔터 3구획·뒤 펌프 셔터·사다리·하단 띠·앞 범퍼·전조등).\n" +
                 "납품 1(흰 물탱크판)에서는 이 슬롯이 물탱크였고 이름이 fireTruckTank였다. 납품 3(빨간 펌프차)에서\n" +
                 "탱크가 없어져 이름을 바꿨다 — 값은 그대로다.\n" +
                 "밝기를 지키려고 MTL 미리보기(0.88, 0.90, 0.92 · Y 0.78)보다 밝게 둔다. 이 메시에서 Light는\n" +
                 "일반 줌에서 3.8~4.4px²밖에 안 되는 밝은 닻이라 더 어둡게 할 이유가 없다. 「은색인데 값이 흰색에\n" +
                 "가깝다」는 지적이 오면 이 줄이 답이다. 휘도 Y 0.92는 차체 빨강(0.15)의 6배(산호였을 때는 2.2배).")]
        [FormerlySerializedAs("fireTruckTank")]
        [SerializeField] private Color fireTruckMetal = new Color(0.96f, 0.97f, 0.93f);

        [Tooltip("소방차의 어두운 부분(Dark 슬롯 — 캡 뒤 연결 통로·섀시·타이어·창문·앞 범퍼·작업대·호스릴·경광등 받침).\n" +
                 "역할은 캡과 탱크 사이의 간격을 만드는 것이다. 둘 다 밝아져도 남는 어두운 구분선이라\n" +
                 "거의 검정이어야 한다. 휘도 Y 0.005로 밑그림자(0.002)와 탄 셀(0.006) 사이다.\n" +
                 "선택 발광(자기 색 × 1.6)이 걸려도 0.12에 머물러 간격이 산다. 최대 확대에서 창문·통로가\n" +
                 "검정 구멍으로 보이면 (0.10, 0.11, 0.13)로 올리는 손잡이가 있다. 육안 뒤에 정한다.")]
        [SerializeField] private Color fireTruckChassis = new Color(0.045f, 0.060f, 0.075f);

        [Tooltip("소방차 캡 지붕의 경광등 바(Beacon 슬롯). 파랑이다 — 불·위험 구역(빨강)·대원(주황)·\n" +
                 "불도저(노랑)와 전부 갈리는 유일한 찬색. 일반 줌에서는 2.5×0.6px라 안 보이고\n" +
                 "최대 확대(20×5px)에서 「이게 소방차다」를 굳히는 용도다. 물색과 같은 계열이지만\n" +
                 "5px 막대를 물로 읽을 자리는 없다. 발광·점멸은 없다.")]
        [SerializeField] private Color fireTruckBeacon = new Color(0.035f, 0.25f, 0.66f);

        // ── 스쿠퍼(ScooperAircraft 메시, 슬롯 넷 — UnitModels.ScooperSlotNames) ──────────────────────────
        // 나머지 항공기 넷(경헬기·중형·SEAT·LAT)은 라벤더 하나(aircraft)를 같이 쓴다. 스쿠퍼는 그것과 <b>보색인 노랑</b>이라
        // 대형 공중급수기(LAT)와 한눈에 갈린다 — 같은 고정익 형태에 크기도 비슷해서 색이 가르는 몫을 진다.
        // MTL의 색은 납품자의 미리보기(빨간 소방차 견본)였고 실제 색은 이 필드가 정한다.
        [Tooltip("스쿠퍼 선체·주익·꼬리·보조 플로트(Body 슬롯). 라벤더 항공기 넷과 보색인 호박빛 노랑. 불도저 노랑(0.95, 0.80, 0.15)과 " +
                 "이웃한 색이지만 불도저는 지상의 작은 상자라 형태와 높이로 갈린다.")]
        [SerializeField] private Color scooper = new Color(1.00f, 0.72f, 0.06f);

        [Tooltip("스쿠퍼 동체 양쪽 띠·앞 창(Light 슬롯). 노랑 몸통 위에서 갈리는 밝은 흰색.")]
        [SerializeField] private Color scooperStripe = new Color(0.96f, 0.96f, 0.94f);

        [Tooltip("스쿠퍼 엔진·프로펠러·플로트 지지대·선체 바닥 용골(Dark 슬롯). 거의 검정에 가까운 짙은 회색 — 선택 발광(자기 색 × 1.6)이 " +
                 "걸려도 어두운 채라 노랑 몸통과 갈린다.")]
        [SerializeField] private Color scooperDark = new Color(0.10f, 0.11f, 0.13f);

        [Tooltip("스쿠퍼 꼬리 위 경광등(Beacon 슬롯). 빨강 — 항공기 충돌 방지등의 색이다. 소방차 경광등(파랑)과 다르다.")]
        [SerializeField] private Color scooperBeacon = new Color(0.95f, 0.12f, 0.08f);

        [Tooltip("스쿠퍼가 수면을 스칠 때 수면에 번지는 물보라. 파란 하천 위에서 읽혀야 해서 물색(waterPoint)이 아니라 거품 흰색이다. " +
                 "알파는 코드가 거리에 따라 곱한다.")]
        [SerializeField] private Color scooperSplash = new Color(0.92f, 0.98f, 1.00f);

        // 대원은 주황. 노랑이었는데 불도저를 노랑으로 잡으면서 갈라 놓았다.
        [SerializeField] private Color crewSquad = new Color(1.00f, 0.55f, 0.15f);

        [Tooltip("불도저 몸통 색.")]
        [SerializeField] private Color bulldozer = new Color(0.95f, 0.80f, 0.15f);

        [Tooltip("대원을 태운 소방차에 붙는 안전헬멧 표식.\n" +
                 "불도저 노랑과 이웃한 색이라 일부러 더 밝고 옅게 잡았다 —\n" +
                 "표식은 소방차(빨강) 옆에 붙고 불도저는 따로 서 있어 자리로도 갈린다.")]
        [SerializeField] private Color crewHelmet = new Color(1.00f, 0.90f, 0.25f);
        [SerializeField] private Color waterPoint = new Color(0.20f, 0.70f, 0.95f);
        [Tooltip("물을 싣는 장비를 골랐을 때 가장 가까운 물 공급원의 진한 테두리(2026-12-14). 물 색(파랑) 계열을 더 어둡게.")]
        [SerializeField] private Color waterSourceNearest = new Color(0.02f, 0.18f, 0.48f);
        [Tooltip("소방차 3대가 다 댄 소화전의 점(2026-12-23 claude/supply-click) — 파랑 대신 회색.")]
        [SerializeField] private Color waterSourceFull = new Color(0.55f, 0.57f, 0.60f);

        [Header("상자 건물 (임시 · 2026-12-14 — 파랑 계열은 안 쓴다. 파랑은 물 · 내 장비)")]
        [SerializeField] private Color buildingHouse = new Color(0.90f, 0.82f, 0.66f);
        [SerializeField] private Color buildingShop = new Color(0.80f, 0.80f, 0.78f);
        [SerializeField] private Color buildingDowntown = new Color(0.56f, 0.56f, 0.55f);
        [SerializeField] private Color buildingRubble = new Color(0.22f, 0.21f, 0.20f);
        [Tooltip("지붕을 벽보다 이만큼 어둡게(곱).")]
        [Range(0f, 1f)] [SerializeField] private float buildingRoofShade = 0.82f;
        [Tooltip("가장 많이 탄 벽의 밝기(곱) — 탄 정도에 따라 1에서 이 값으로 내려간다.")]
        [Range(0f, 1f)] [SerializeField] private float buildingScorchShade = 0.30f;
        [Tooltip("고른 장비 · 커서 · 타는 건물을 가리는 고층 · 초고층의 불투명도.")]
        [Range(0f, 1f)] [SerializeField] private float buildingOccludedOpacity = 0.22f;
        [Tooltip("소방차를 고르고 건물 위에 마우스를 올렸을 때 그 건물 외곽선(2026-12-14 · 우클릭하면 그 건물로 간다).")]
        [SerializeField] private Color buildingHoverOutline = new Color(1.00f, 0.95f, 0.55f);
        [Tooltip("마우스를 올린 건물 상자를 흰색 쪽으로 밝히는 비율.")]
        [Range(0f, 1f)] [SerializeField] private float buildingHoverBrighten = 0.35f;

        [Header("도시 v2 땅 · 도로 3D · 신호등 (임시 · 2026-12-14)")]
        [Tooltip("도시 v2 땅 — 도로 칸 바닥(보도 · 아스팔트 메시 밖으로 보이는 부분).")]
        [SerializeField] private Color cityGroundSidewalk = new Color(0.74f, 0.73f, 0.70f);
        [Tooltip("도시 v2 땅 — 상가 · 주상복합 · 오피스 · 고층의 대지와 도심 빈 칸(보도와 같은 계열 포장 · 모래색이 아니다. 2026-12-16 모래색 (0.71, 0.67, 0.58)에서 바꿈).")]
        [SerializeField] private Color cityGroundLot = new Color(0.70f, 0.70f, 0.68f);
        [Tooltip("도시 v2 땅 — 주택 마당 · 뒷마당 잔디.")]
        [SerializeField] private Color cityGroundLawn = new Color(0.47f, 0.60f, 0.31f);
        [Tooltip("도시 v2 땅 — 공원 · 운동장.")]
        [SerializeField] private Color cityGroundPark = new Color(0.33f, 0.55f, 0.25f);
        [Tooltip("도시 v2 땅 — 공업 지대 포장 마당.")]
        [SerializeField] private Color cityGroundIndustrial = new Color(0.58f, 0.57f, 0.54f);
        [Tooltip("도시 v2 땅 — 아파트 단지 주차장(아스팔트 · 셰이더가 주차선을 긋는다).")]
        [SerializeField] private Color cityGroundParking = new Color(0.31f, 0.31f, 0.32f);
        [Header("돌출 건물 (OSM 외곽선을 세운 큰 건물 · 임시 · 2026-12-18)")]
        [Tooltip("상업 · 사무 — 회색 콘크리트 벽.")]
        [SerializeField] private Color extrudeCommercialWall = new Color(0.50f, 0.50f, 0.49f);
        [Tooltip("상업 · 사무 — 유리 창 띠.")]
        [SerializeField] private Color extrudeCommercialGlass = new Color(0.09f, 0.13f, 0.18f);
        [Tooltip("아파트 — 벽돌색 벽(건물마다 벽돌 · 베이지 둘 중 하나).")]
        [SerializeField] private Color extrudeApartmentBrick = new Color(0.48f, 0.27f, 0.20f);
        [Tooltip("아파트 — 베이지 벽.")]
        [SerializeField] private Color extrudeApartmentBeige = new Color(0.68f, 0.61f, 0.49f);
        [Tooltip("아파트 — 창.")]
        [SerializeField] private Color extrudeApartmentWindow = new Color(0.12f, 0.13f, 0.15f);
        [Tooltip("공업 · 창고 — 밝은 회색 판벽.")]
        [SerializeField] private Color extrudeIndustrialWall = new Color(0.64f, 0.65f, 0.64f);
        [Tooltip("공업 · 창고 — 창.")]
        [SerializeField] private Color extrudeIndustrialWindow = new Color(0.22f, 0.27f, 0.30f);
        [Tooltip("초고층 — 청회색 유리(벽 · 스팬드럴).")]
        [SerializeField] private Color extrudeSuperTallFrame = new Color(0.27f, 0.32f, 0.37f);
        [Tooltip("초고층 — 유리.")]
        [SerializeField] private Color extrudeSuperTallGlass = new Color(0.20f, 0.29f, 0.37f);
        [Tooltip("평지붕 — 벽보다 어두운 회색.")]
        [SerializeField] private Color extrudeRoof = new Color(0.15f, 0.15f, 0.15f);
        [Tooltip("돌출 건물 입구 — 어두운 유리문")]
        [SerializeField] private Color extrudeDoorGlass = new Color(0.05f, 0.07f, 0.09f);
        [Tooltip("돌출 건물 입구 — 밝은 문틀 · 차양")]
        [SerializeField] private Color extrudeDoorFrame = new Color(0.82f, 0.82f, 0.78f);
        [Tooltip("돌출 건물 입구 — 공업 · 창고 회색 셔터")]
        [SerializeField] private Color extrudeShutter = new Color(0.36f, 0.38f, 0.40f);
        [Tooltip("돌출 건물 입구 — 셔터 가로줄")]
        [SerializeField] private Color extrudeShutterLine = new Color(0.22f, 0.24f, 0.26f);
        [Tooltip("돌출 건물 입구 — 셔터 앞 콘크리트 진입판")]
        [SerializeField] private Color extrudeApron = new Color(0.62f, 0.62f, 0.6f);
        [Tooltip("Meshy 모델 덧붙임(2026-12-20 · ModelDecals) — 밋밋한 면에 다는 창의 틀. 어두운 회색(흰 벽 · 벽돌 벽 어디서나 읽히게 · 임시). 유리는 extrudeDoorGlass를 같이 쓴다")]
        [SerializeField] private Color modelWindowFrame = new Color(0.30f, 0.31f, 0.33f);
        [Tooltip("Meshy 모델 덧붙임 — 평지붕 가장자리 난간(밝은 콘크리트 · 임시)")]
        [SerializeField] private Color modelParapet = new Color(0.74f, 0.73f, 0.70f);
        [Tooltip("차단봉 기둥 · 표지판 기둥(회색) — 2026-12-19 2차 · 임시")]
        [SerializeField] private Color parkingBarrierPost = new Color(0.55f, 0.56f, 0.58f);
        [Tooltip("차단봉 막대 빨간 줄 — 2026-12-19 3차 · 임시. 채도를 올렸다(처음 0.78, 0.1, 0.08 — 「작아서 눈에 잘 안 띈다」 · 흰 줄과 더 또렷이 갈리게)")]
        [SerializeField] private Color parkingBarrierRed = new Color(0.92f, 0.04f, 0.03f);
        [Tooltip("차단봉 막대 흰 줄 — 2026-12-19 2차 · 임시")]
        [SerializeField] private Color parkingBarrierWhite = new Color(0.95f, 0.95f, 0.93f);
        [Tooltip("주차 표지판 파란 판 — 2026-12-19 2차 · 임시")]
        [SerializeField] private Color parkingSignBlue = new Color(0.1f, 0.3f, 0.75f);
        [Tooltip("주차 표지판 흰 P — 2026-12-19 2차 · 임시")]
        [SerializeField] private Color parkingSignWhite = new Color(0.97f, 0.97f, 0.97f);
        [Tooltip("주차 타워 난간 · 인방 · 경사로 난간(콘크리트 · 밝은 회색) — 2026-12-19 2차 · 3차에 밝게(0.66 → 0.78 · 사람 확인 「회색 판 더미로 보인다」) · 임시")]
        [SerializeField] private Color parkingTowerConcrete = new Color(0.78f, 0.78f, 0.76f);
        [Tooltip("주차 타워 층 바닥판 가장자리 띠 · 경사로 판 가장자리(콘크리트보다 조금 더 밝게) — 2026-12-19 3차 · 임시")]
        [SerializeField] private Color parkingTowerSlabEdge = new Color(0.9f, 0.9f, 0.88f);
        [Tooltip("주차 타워 트인 틈 안쪽 벽 · 천장 · 코어 문(어둡게) — 2026-12-19 2차 · 임시")]
        [SerializeField] private Color parkingTowerGap = new Color(0.06f, 0.065f, 0.07f);
        [Tooltip("주차 타워 옥상 바닥 — 2026-12-19 2차 · 3차에 조금 밝게(0.33 → 0.4) · 임시")]
        [SerializeField] private Color parkingTowerDeck = new Color(0.4f, 0.4f, 0.41f);
        [Tooltip("주차 타워 층 안 바닥판(그늘진 안쪽 — 옥상 바닥보다 어둡게. 내려다보는 화면에서 층 사이 틈으로 보이는 것은 이 바닥이라, 밝으면 틈이 어두운 띠로 안 읽힌다) — 2026-12-19 3차 · 임시")]
        [SerializeField] private Color parkingTowerInnerDeck = new Color(0.17f, 0.17f, 0.18f);
        [Tooltip("주차 타워 계단 · 승강기 코어 — 2026-12-19 2차 · 3차에 밝게(0.52 → 0.7) · 임시")]
        [SerializeField] private Color parkingTowerCore = new Color(0.7f, 0.7f, 0.68f);
        [Tooltip("주차 타워 층 안에 세운 차 몸통 색들(건물 번호 · 칸 번호 해시로 고른다 · 유리는 extrudeDoorGlass) — 2026-12-19 3차 · 임시")]
        [SerializeField] private Color[] parkingTowerCarColors =
        {
            new Color(0.92f, 0.92f, 0.9f), new Color(0.7f, 0.72f, 0.74f), new Color(0.16f, 0.17f, 0.19f),
            new Color(0.45f, 0.47f, 0.5f), new Color(0.66f, 0.13f, 0.11f), new Color(0.16f, 0.3f, 0.58f),
        };
        [Tooltip("도로 3D — 아스팔트.")]
        [SerializeField] private Color cityAsphalt = new Color(0.25f, 0.25f, 0.26f);
        [Tooltip("도로 3D — 흰 차선 · 횡단보도 · 정지선.")]
        [SerializeField] private Color cityMarkingWhite = new Color(0.93f, 0.93f, 0.90f);
        [Tooltip("도로 3D — 노란 중앙선.")]
        [SerializeField] private Color cityMarkingYellow = new Color(0.97f, 0.77f, 0.12f);
        [Tooltip("도로 3D — 보도 윗면.")]
        [SerializeField] private Color citySidewalk = new Color(0.72f, 0.71f, 0.68f);
        [Tooltip("도로 3D — 연석.")]
        [SerializeField] private Color cityCurb = new Color(0.82f, 0.81f, 0.78f);
        [Tooltip("다리 — 상판 옆 · 밑면 · 교각 콘크리트.")]
        [SerializeField] private Color cityBridge = new Color(0.63f, 0.62f, 0.59f);
        [Tooltip("다리 — 난간.")]
        [SerializeField] private Color cityRailing = new Color(0.52f, 0.54f, 0.56f);
        [Tooltip("철길 — 자갈길(폭 10m).")]
        [SerializeField] private Color cityRailGravel = new Color(0.50f, 0.46f, 0.41f);
        [Tooltip("철길 — 선로 밑 어두운 띠(멀리서 선로로 보이게).")]
        [SerializeField] private Color cityRailBed = new Color(0.27f, 0.23f, 0.20f);
        [Tooltip("철길 — 침목.")]
        [SerializeField] private Color cityRailSleeper = new Color(0.33f, 0.22f, 0.14f);
        [Tooltip("철길 — 레일.")]
        [SerializeField] private Color cityRailSteel = new Color(0.86f, 0.88f, 0.92f);
        [Tooltip("철길 — 건널목 차단봉 · 표지 빨강.")]
        [SerializeField] private Color cityRailRed = new Color(0.82f, 0.10f, 0.08f);
        [SerializeField] private Color cityStationRoof = new Color(0.30f, 0.40f, 0.48f);
        [Header("호스 연결 테두리(2026-12-23)")]
        [SerializeField] private Color hoseOk = new Color(0.35f, 0.88f, 0.38f);
        [SerializeField] private Color hoseNo = new Color(0.62f, 0.62f, 0.66f);
        [SerializeField] private Color hoseLinked = new Color(1.00f, 0.82f, 0.20f);
        [Tooltip("급수차 30m 원(2026-12-23) — 노랑. 밑에 까는 어두운 테는 tenderRingEdge.")]
        [SerializeField] private Color tenderRing = new Color(1.00f, 0.86f, 0.12f);
        [SerializeField] private Color tenderRingEdge = new Color(0.16f, 0.12f, 0.02f);
        [SerializeField] private Color cityRailSlab = new Color(0.68f, 0.68f, 0.66f);
        [Tooltip("철길 — 터널 안쪽(어둠).")]
        [SerializeField] private Color cityRailTunnel = new Color(0.035f, 0.035f, 0.045f);
        [Tooltip("신호등 — 기둥 · 팔 · 머리.")]
        [SerializeField] private Color citySignalPole = new Color(0.22f, 0.23f, 0.24f);
        [Tooltip("신호등 — 빨강(켜짐).")]
        [SerializeField] private Color citySignalRed = new Color(1.00f, 0.12f, 0.08f);
        [Tooltip("신호등 — 노랑(켜짐).")]
        [SerializeField] private Color citySignalYellow = new Color(1.00f, 0.74f, 0.10f);
        [Tooltip("신호등 — 초록(켜짐).")]
        [SerializeField] private Color citySignalGreen = new Color(0.10f, 0.95f, 0.45f);
        [Tooltip("신호등 — 꺼진 불빛.")]
        [SerializeField] private Color citySignalOff = new Color(0.10f, 0.10f, 0.10f);
        [Tooltip("도시 보행자 몸.")]
        [SerializeField] private Color cityWalker = new Color(0.30f, 0.33f, 0.44f);
        [SerializeField] private Color selection = new Color(1.00f, 1.00f, 1.00f);
        [SerializeField] private Color orderMarker = new Color(0.35f, 1.00f, 0.45f);

        [Tooltip("아직 파지 않은 방화선 계획 경로.")]
        [SerializeField] private Color firebreakPlan = new Color(0.75f, 0.60f, 0.35f);

        [Tooltip("선택된 유닛의 작업 가능 범위 테두리(살수 사거리 등).")]
        [SerializeField] private Color rangeRing = new Color(0.55f, 0.85f, 1.00f);

        [Tooltip("소방차 밑에 까는 지면 그림자 고리.\n" +
                 "지형·나무 어느 색 위에서도 어두워야 하므로 거의 검정이다.\n" +
                 "탄 셀(burnt 0.08)보다 조금 더 어둡게 잡아 「그림자」와 「탄 자리」가\n" +
                 "겹쳐 놓였을 때도 갈린다.")]
        [SerializeField] private Color unitShadow = new Color(0.03f, 0.03f, 0.04f);

        [Tooltip("주변 화재로부터의 위험 구역. 사거리 원과 확실히 구분되는 붉은 계열이어야 한다.")]
        [SerializeField] private Color dangerZone = new Color(1.00f, 0.15f, 0.10f);

        [Tooltip("위험 구역을 바탕에 섞는 정도. 지형이 비쳐 보여야 어디인지 읽힌다.")]
        [Range(0f, 1f)]
        [SerializeField] private float dangerZoneOpacity = 0.35f;

        public Color32 DangerZoneColor => dangerZone;
        public float DangerZoneOpacity => dangerZoneOpacity;

        [Tooltip("소방차의 남은 이동 경로.")]
        [SerializeField] private Color movePath = new Color(0.30f, 0.60f, 1.00f);
        [Tooltip("불 끄러 가는 출동 경로 선 · 목적지 표시(주황 · 도시 다듬기 2026-12-16). 이동은 movePath(파랑).")]
        [SerializeField] private Color dispatchPath = new Color(1.00f, 0.58f, 0.15f);

        [Tooltip("항공기 표식. 지상 유닛과 확실히 구분되는 색이어야 한다.")]
        [SerializeField] private Color aircraft = new Color(0.85f, 0.55f, 1.00f);

        [Tooltip("지연제가 깔린 셀. 실제 살포제도 붉은 계열이라 그대로 간다.")]
        [SerializeField] private Color retardant = new Color(0.85f, 0.30f, 0.35f);

        [Tooltip("지연제를 바탕에 섞는 정도. 어떤 지형에 깔렸는지 비쳐 보여야 한다.")]
        [Range(0f, 1f)]
        [SerializeField] private float retardantOpacity = 0.55f;

        [Tooltip("물을 맞은 셀 위에 잠깐 얹는 흰 증기. 주황 불 위에서 한눈에 읽혀야 하므로 흰색에 가깝다.\n" +
                 "소방서 채움(흰색)과는 크기(140m 대 20m)와 깜빡이는 시간으로 갈린다.")]
        [SerializeField] private Color steam = new Color(0.96f, 0.97f, 1.00f);

        [Tooltip("증기가 가장 짙을 때 바탕에 섞는 정도. 낮으면 불 색(등급)이 비쳐 어느 등급인지 읽히고, 높으면 흰 얼룩이 된다.")]
        [Range(0f, 1f)]
        [SerializeField] private float steamStrength = 0.65f;

        [Tooltip("증기가 사라지기까지 걸리는 <b>실시간</b> 초 — 배속·일시정지와 무관하다. 물이 계속 닿는 동안은 다시 채워진다.")]
        [Min(0.05f)]
        [SerializeField] private float steamSeconds = 0.9f;

        public Color32 SteamColor => steam;
        public float SteamStrength => steamStrength;
        public float SteamSeconds => Mathf.Max(0.05f, steamSeconds);

        /// <summary>
        /// 증기를 바탕에 섞는다. <paramref name="amount01"/>은 남은 증기(1 = 방금 물을 맞음 → 0 = 사라짐).
        /// 호박색 불 위에서도 읽히도록 흰색을 섞는 방식이다 — 불 색을 덮지 않아 등급이 비친다.
        /// </summary>
        public Color32 BlendSteam(Color32 ground, float amount01) =>
            Color32.Lerp(ground, steam, steamStrength * Mathf.Clamp01(amount01));

        /// <summary>소방차 차체(Body 슬롯). 빨강 — 산호였다가 되돌렸다. 두 근거 다 필드 툴팁에.</summary>
        public Color32 FireTruckColor => fireTruck;

        /// <summary>소방차 은색 금속 부품(Light 슬롯 — 셔터·사다리·띠·범퍼·전조등). 왜 MTL보다 밝은지는 필드 툴팁에.</summary>
        public Color32 FireTruckMetalColor => fireTruckMetal;

        /// <summary>소방차 섀시·타이어·창문·캡 뒤 통로(Dark 슬롯). 캡과 탱크 사이의 간격을 만든다.</summary>
        public Color32 FireTruckChassisColor => fireTruckChassis;

        /// <summary>소방차 경광등 바(Beacon 슬롯).</summary>
        public Color32 FireTruckBeaconColor => fireTruckBeacon;

        /// <summary>스쿠퍼 선체·주익·꼬리(Body 슬롯). 라벤더 항공기들과 보색인 노랑 — 왜 그런지는 필드 툴팁에.</summary>
        public Color32 ScooperColor => scooper;

        /// <summary>스쿠퍼 동체 띠·앞 창(Light 슬롯).</summary>
        public Color32 ScooperStripeColor => scooperStripe;

        /// <summary>스쿠퍼 엔진·프로펠러·플로트 지지대·용골(Dark 슬롯).</summary>
        public Color32 ScooperDarkColor => scooperDark;

        /// <summary>스쿠퍼 꼬리 경광등(Beacon 슬롯).</summary>
        public Color32 ScooperBeaconColor => scooperBeacon;

        /// <summary>스쿠퍼가 수면을 스칠 때의 물보라(거품 흰색).</summary>
        public Color32 ScooperSplashColor => scooperSplash;

        public Color32 CrewSquadColor => crewSquad;

        /// <summary>불도저 몸통 색.</summary>
        public Color32 BulldozerColor => bulldozer;

        /// <summary>대원을 태운 소방차에 붙는 안전헬멧 표식 색.</summary>
        public Color32 CrewHelmetColor => crewHelmet;
        public Color32 WaterPointColor => waterPoint;
        public Color32 WaterSourceNearestColor => waterSourceNearest;
        public Color32 WaterSourceFullColor => waterSourceFull;
        public float BuildingRoofShade => buildingRoofShade;
        public float BuildingScorchShade => buildingScorchShade;
        public float BuildingOccludedOpacity => buildingOccludedOpacity;
        public Color32 BuildingHoverOutlineColor => buildingHoverOutline;
        public float BuildingHoverBrighten => buildingHoverBrighten;
        public Color CityGroundSidewalkColor => cityGroundSidewalk;
        public Color CityGroundLotColor => cityGroundLot;
        public Color CityGroundLawnColor => cityGroundLawn;
        public Color CityGroundParkColor => cityGroundPark;
        public Color CityGroundIndustrialColor => cityGroundIndustrial;
        public Color CityGroundParkingColor => cityGroundParking;
        public Color CityAsphaltColor => cityAsphalt;
        public Color ExtrudeCommercialWall => extrudeCommercialWall;
        public Color ExtrudeCommercialGlass => extrudeCommercialGlass;
        public Color ExtrudeApartmentBrick => extrudeApartmentBrick;
        public Color ExtrudeApartmentBeige => extrudeApartmentBeige;
        public Color ExtrudeApartmentWindow => extrudeApartmentWindow;
        public Color ExtrudeIndustrialWall => extrudeIndustrialWall;
        public Color ExtrudeIndustrialWindow => extrudeIndustrialWindow;
        public Color ExtrudeSuperTallFrame => extrudeSuperTallFrame;
        public Color ExtrudeSuperTallGlass => extrudeSuperTallGlass;
        public Color ExtrudeRoof => extrudeRoof;
        public Color ExtrudeDoorGlass => extrudeDoorGlass;
        public Color ExtrudeDoorFrame => extrudeDoorFrame;
        public Color ExtrudeShutter => extrudeShutter;
        public Color ExtrudeShutterLine => extrudeShutterLine;
        public Color ExtrudeApron => extrudeApron;
        public Color ModelWindowFrame => modelWindowFrame;
        public Color ModelParapet => modelParapet;
        public Color ParkingBarrierPost => parkingBarrierPost;
        public Color ParkingBarrierRed => parkingBarrierRed;
        public Color ParkingBarrierWhite => parkingBarrierWhite;
        public Color ParkingSignBlue => parkingSignBlue;
        public Color ParkingSignWhite => parkingSignWhite;
        public Color ParkingTowerConcrete => parkingTowerConcrete;
        public Color ParkingTowerSlabEdge => parkingTowerSlabEdge;
        /// <summary>층 안 차 몸통 색들 — 비어 있을 수 있다(쓰는 쪽이 본다).</summary>
        public Color[] ParkingTowerCarColors => parkingTowerCarColors ?? System.Array.Empty<Color>();
        public Color ParkingTowerGap => parkingTowerGap;
        public Color ParkingTowerDeck => parkingTowerDeck;
        public Color ParkingTowerInnerDeck => parkingTowerInnerDeck;
        public Color ParkingTowerCore => parkingTowerCore;
        public Color CityMarkingWhiteColor => cityMarkingWhite;
        public Color CityMarkingYellowColor => cityMarkingYellow;
        public Color CitySidewalkColor => citySidewalk;
        public Color CityCurbColor => cityCurb;
        public Color CityBridgeColor => cityBridge;
        public Color CityRailingColor => cityRailing;
        public Color CityRailGravelColor => cityRailGravel;
        public Color CityRailBedColor => cityRailBed;
        public Color CityRailSleeperColor => cityRailSleeper;
        public Color CityRailSteelColor => cityRailSteel;
        public Color CityRailRedColor => cityRailRed;
        /// <summary>화물역 하역장 지붕.</summary>
        public Color CityStationRoofColor => cityStationRoof;
        public Color HoseOkColor => hoseOk;
        public Color HoseNoColor => hoseNo;
        public Color HoseLinkedColor => hoseLinked;
        public Color32 TenderRingColor => tenderRing;
        public Color32 TenderRingEdgeColor => tenderRingEdge;
        /// <summary>건널목 — 레일 사이 · 옆 콘크리트 판.</summary>
        public Color CityRailSlabColor => cityRailSlab;
        /// <summary>터널 입구 안쪽.</summary>
        public Color CityRailTunnelColor => cityRailTunnel;
        public Color CitySignalPoleColor => citySignalPole;
        public Color CitySignalRedColor => citySignalRed;
        public Color CitySignalYellowColor => citySignalYellow;
        public Color CitySignalGreenColor => citySignalGreen;
        public Color CitySignalOffColor => citySignalOff;
        public Color CityWalkerColor => cityWalker;

        [Header("맑은 낮 (B2) — 해의 색 · 방향은 씬의 Sun")]
        [Tooltip("하늘(지도 너머 배경)과 대기 원근(fog) 색.")]
        [SerializeField] private Color skyHaze = new(0.68f, 0.79f, 0.90f);
        [SerializeField] private Color winterHaze = new(0.73f, 0.77f, 0.83f);
        [Tooltip("환경광 — 위 · 옆 · 아래.")]
        [SerializeField] private Color ambientSky = new(0.70f, 0.78f, 0.92f);
        [SerializeField] private Color ambientEquator = new(0.66f, 0.64f, 0.60f);
        [SerializeField] private Color ambientGround = new(0.46f, 0.43f, 0.36f);
        public Color SkyHazeColor => skyHaze;
        public Color WinterHazeColor => winterHaze;
        public Color AmbientSkyColor => ambientSky;
        public Color AmbientEquatorColor => ambientEquator;
        public Color AmbientGroundColor => ambientGround;

        [Header("강 (B2)")]
        [Tooltip("지형에서 물 칸(강바닥)의 색. 물 면은 따로 그린다 — 지형 텍스처에 파랑을 쓰면 옆 땅으로 번진다.")]
        [SerializeField] private Color riverBed = new(0.52f, 0.44f, 0.31f);
        [SerializeField] private Color waterShallow = new(0.16f, 0.58f, 0.58f);
        [SerializeField] private Color waterDeep = new(0.02f, 0.20f, 0.27f);
        [SerializeField] private Color waterFoam = new(0.88f, 0.94f, 0.94f);
        [SerializeField] private Color waterSky = new(0.60f, 0.76f, 0.92f);
        [SerializeField] private Color bankSand = new(0.66f, 0.57f, 0.40f);
        [SerializeField] private Color bankGravel = new(0.47f, 0.43f, 0.36f);
        [SerializeField] private Color bankRock = new(0.31f, 0.30f, 0.27f);
        public Color32 RiverBedColor => riverBed;
        public Color WaterShallowColor => waterShallow;
        public Color WaterDeepColor => waterDeep;
        public Color WaterFoamColor => waterFoam;
        public Color WaterSkyColor => waterSky;
        public Color BankSandColor => bankSand;
        public Color BankGravelColor => bankGravel;
        public Color BankRockColor => bankRock;

        /// <summary>도시 v2 땅 종류의 색(자연 땅은 쓰지 않는다 — 연료 색 그대로).</summary>
        public Color32 CityGroundColor(Bushfire.Sim.CityGround ground) => ground switch
        {
            Bushfire.Sim.CityGround.Sidewalk => cityGroundSidewalk,
            Bushfire.Sim.CityGround.Lot => cityGroundLot,
            Bushfire.Sim.CityGround.Lawn => cityGroundLawn,
            Bushfire.Sim.CityGround.Park => cityGroundPark,
            Bushfire.Sim.CityGround.IndustrialYard => cityGroundIndustrial,
            Bushfire.Sim.CityGround.Parking => cityGroundParking,
            _ => cityGroundLawn,
        };

        /// <summary>상자 건물 겉모습의 벽 색.</summary>
        public Color BuildingColor(BuildingBoxes.Look look) => look switch
        {
            BuildingBoxes.Look.Shop => buildingShop,
            BuildingBoxes.Look.Downtown => buildingDowntown,
            BuildingBoxes.Look.Rubble => buildingRubble,
            _ => buildingHouse,
        };
        public Color32 FireStationColor => fireStation;

        /// <summary>소방서 테두리. 소방차 색을 빌려 쓰던 것을 뗐다 — 왜 남색인지는 필드 툴팁에.</summary>
        public Color32 FireStationOutlineColor => fireStationOutline;
        public Color StationRoofColor => stationRoof;
        public Color StationWallColor => stationWall;
        public Color StationBayDoorColor => stationBayDoor;
        public Color StationTrimColor => stationTrim;
        public Color32 SelectionColor => selection;
        public Color32 OrderMarkerColor => orderMarker;
        public Color32 FirebreakPlanColor => firebreakPlan;
        public Color32 RangeRingColor => rangeRing;
        public Color32 UnitShadowColor => unitShadow;
        public Color32 MovePathColor => movePath;
        public Color32 DispatchPathColor => dispatchPath;
        public Color32 AircraftColor => aircraft;

        /// <summary>멈춰 있는 로터 날개 색.</summary>
        public Color AircraftRotorColor => aircraftRotor;

        /// <summary>도는 로터를 대신하는 반투명 원반 색. 알파가 곧 흐린 정도다.</summary>
        public Color AircraftRotorDiscColor => aircraftRotorDisc;

        /// <summary>물 대주기 호스 색(어두운 회색).</summary>
        public Color LadderSupplyHoseColor => ladderSupplyHose;
        public Color CrewHoseColor => crewHose;
        public Color32 RetardantColor => retardant;

        private Dictionary<FuelType, Color32> debugLookup, naturalLookup;

        private void OnEnable() => InvalidateFuelColors();
        private void OnValidate() => InvalidateFuelColors();
        private void InvalidateFuelColors() { debugLookup = null; naturalLookup = null; }

        /// <summary>분석 모드 연료 레이어용 색. 매핑에 없는 연료는 눈에 띄는 색으로 돌려준다.</summary>
        public Color32 DebugColorFor(FuelType fuel) => LookUp(debugFuelColors, fuel, debugUnmappedFuel, ref debugLookup);

        /// <summary>일반 모드용 자연 식생 색. 아직 안 채웠으면 디버그 색으로 대체한다.</summary>
        public Color32 NaturalColorFor(FuelType fuel)
        {
            if (naturalFuelColors != null && naturalFuelColors.Length > 0)
                return LookUp(naturalFuelColors, fuel, debugUnmappedFuel, ref naturalLookup);
            return DebugColorFor(fuel);
        }

        private static Color32 LookUp(FuelDebugColor[] table, FuelType fuel, Color fallback,
                                      ref Dictionary<FuelType, Color32> lookup)
        {
            if (fuel is null || table is null) return fallback;   // 칸마다 부른다 — Unity 객체의 == null은 네이티브 호출이라 느리다
            if (lookup == null)
            {
                lookup = new Dictionary<FuelType, Color32>(table.Length);
                foreach (FuelDebugColor entry in table)
                    if (entry != null && entry.fuel != null && !lookup.ContainsKey(entry.fuel))
                        lookup.Add(entry.fuel, entry.color); // Preserve the first matching entry.
            }
            return lookup.TryGetValue(fuel, out Color32 color) ? color : (Color32)fallback;
        }

        /// <summary>
        /// 셀 하나의 표시색. 미착화 셀은 연료 타입 색을 그대로 쓴다.
        /// 초록 한 가지로 음영만 달리하면 조명 명암과 섞여 연료를 구분할 수 없다.
        /// </summary>
        public Color32 ColorFor(in Cell cell)
        {
            // 등급을 모르는 호출(벤치 · 대비 검사)은 옛 연소중 색 그대로 = 높음 등급 색이다.
            if (cell.state == CellState.Burning) return BurningColorFor(cell, FireIntensityGrade.High);
            return ColorForNonBurning(cell);
        }

        /// <summary>
        /// 셀 하나의 표시색 — <b>연소 셀은 지금 강도 등급에 맞는 색</b>이다. 등급은 이미 읽은 쪽(렌더러)이
        /// <see cref="SimConfig.GradeOf"/>로 읽어 넘긴다 — 여기서 다시 판정하지 않는다(등급을 정하는 곳은 하나).
        /// 물을 맞아 등급이 내려가면 다음 프레임에 색이 바로 바뀐다.
        /// </summary>
        public Color32 ColorFor(in Cell cell, FireIntensityGrade grade)
        {
            if (cell.state == CellState.Burning) return BurningColorFor(cell, grade);
            return ColorForNonBurning(cell);
        }

        // 등급 색은 새 필드 없이 기존 불 색에서 고른다: 극한 = igniting(가장 밝은 호박) · 높음 = burning(옛 연소중 색 그대로) ·
        // 중간 = burning과 smouldering의 중간 · 낮음 = smouldering. 단계마다 휘도가 대략 반으로 줄어 구분된다
        // (선형 휘도 Y 0.59 / 0.30 / 0.16 / 0.07). smouldering은 옛 잔불 색인데 물이 잔불을 더는 안 만들어 비어 있던 자리를 쓴다.
        private const float ModerateBlend = 0.5f;

        internal Color GradeColor(FireIntensityGrade grade) => grade switch
            {
                FireIntensityGrade.Extreme => igniting,
                FireIntensityGrade.High => burning,
                FireIntensityGrade.Moderate => Color.Lerp(burning, smouldering, ModerateBlend),
                _ => smouldering,
            };

        private Color32 BurningColorFor(in Cell cell, FireIntensityGrade grade)
        {
            // 오래 탄 셀일수록 검게. 앞머리만 밝아서 화선이 링으로 보인다.
            float progress = cell.fuel != null
                ? 1f - Mathf.Clamp01(cell.burnTimer / cell.fuel.BurnSeconds)
                : 0f;
            return Color.Lerp(GradeColor(grade), burnt, progress * burningFadeStrength);
        }

        private Color32 ColorForNonBurning(in Cell cell)
        {
            switch (cell.state)
            {
                case CellState.Igniting: return igniting;
                case CellState.Burnt: return burnt;
                case CellState.Suppressed: return suppressed;
                case CellState.Smouldering: return smouldering;
            }

            if (cell.isWater) return water;

            // 지연제가 깔린 셀은 바탕 위에 섞어 표시한다. 덮어쓰지 않는 이유는
            // 어떤 연료 위에 뿌렸는지가 판단 재료이기 때문이다.
            if (cell.retardant > 0f)
            {
                Color baseColor = cell.fuel is not null && cell.fuel.Flammable && cell.fuelAmount <= 0f
                    ? firebreak
                    : (Color)NaturalColorFor(cell.fuel);
                return Color.Lerp(baseColor, retardant,
                                  retardantOpacity * Mathf.Clamp01(cell.retardant));
            }

            // 연료 타입은 그대로인데 연료량만 0이면 대원이 판 방화선이다.
            if (cell.fuel is not null && cell.fuel.Flammable && cell.fuelAmount <= 0f) return firebreak;

            return NaturalColorFor(cell.fuel);
        }
    }
}
