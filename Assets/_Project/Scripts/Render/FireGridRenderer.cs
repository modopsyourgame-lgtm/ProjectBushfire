using Bushfire.Diagnostics;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.Render
{
    /// <summary>
    /// 격자 상태를 Texture2D 한 장에 찍어 Quad 하나로 그린다.
    /// 셀마다 GameObject를 만들지 않는다 — 200×200이면 4만 개가 된다.
    /// 시뮬을 읽기만 하고 쓰지 않는다.
    /// </summary>
    [RequireComponent(typeof(MeshRenderer))]
    public partial class FireGridRenderer : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        private FireStation trafficHeadquarters;
        private IReadOnlyList<FireStation> trafficSites;
        internal VillageTraffic TrafficVisuals { get; private set; }

        internal void SetVillageTraffic(FireStation headquarters, IReadOnlyList<FireStation> sites)
        {
            trafficHeadquarters = headquarters;
            trafficSites = sites;
            if (headquarters != null) TrafficVisuals ??= new VillageTraffic();
        }

        [SerializeField] private FirePalette palette;

        [Tooltip("연료별 나무 설정. 비어 있으면 프로젝트에서 찾아 붙인다.\n" +
                 "나무는 렌더 전용이라 이게 없어도 게임은 그대로 돌아간다.")]
        [SerializeField] private TreeLibrary treeLibrary;

        [Header("유닛 표시")]
        [Tooltip("소방차 몸통 메시(Art/Models/BrigadeTanker_B). Setup Prototype Scene이 꽂는다.\n" +
                 "비어 있으면 옛 상자 메시로 그리고 경고한다 — 그리고 Validate Assets가\n" +
                 "씬 파일에서 이 참조가 빠진 것을 잡는다. 경고만으로는 조용히 상자로\n" +
                 "돌아간 것을 못 잡는다.")]
        [SerializeField] private Mesh fireTruckMesh;

        [Tooltip("스쿠퍼 몸통 메시(Art/Models/ScooperAircraft). Setup Prototype Scene · Wire Unit Meshes가 꽂는다.\n" +
                 "비어 있으면 임시 상자로 그리고 경고한다 — Validate Assets가 씬 파일에서 이 참조가 빠진 것을 잡는다.")]
        [SerializeField] private Mesh scooperMesh;
        [SerializeField] private Mesh garageStationMesh;

        [Tooltip("적재량 게이지의 길이 기준(셀). 예전 유닛 사각형의 한 변이었다.")]
        [SerializeField] private int unitMarkerSize = 3;

        [Tooltip("선택된 소방차의 목표 후보를 전부 흐리게 칠한다.\n" +
                 "화선 전체가 띠로 덮여 지저분하므로 기본은 끔.\n" +
                 "\"왜 저기로 갔지?\"를 따질 때만 켠다 — 목표 셀까지의 선은 항상 그린다.")]
        [SerializeField] private bool showTargetCandidates;

        [Tooltip("급수 지점 사각형의 한 변 길이(셀).")]
        [SerializeField] private int waterPointMarkerSize = 5;

        [Header("분석 모드")]
        [Tooltip("지형 메시 높이 과장. 화면에서만 험해 보이게 하며 확산 계산에는 영향이 없다.")]
        [Range(1f, 4f)]
        // 값 자체는 SimConfig가 들고 있다. 여기 남은 것은 '지금 구워진 메시가
        // 어느 배율로 만들어졌는지'다. 둘이 다르면 메시를 다시 만들어야 한다.
        private float bakedExaggeration = -1f, lastDrawnExaggeration;

        /// <summary>지금 표시에 쓰는 과장 배율.</summary>
        private float Exaggeration => simConfig != null ? simConfig.TerrainExaggeration : SimConfig.DefaultTerrainExaggeration;

        [Tooltip("강도 히트맵이 최고색에 도달하는 강도(kW/m).")]
        [SerializeField] private float intensityColorReference = 8000f;

        [Tooltip("바람 흐름선 씨앗 간격(셀). 좁을수록 선이 촘촘해진다.")]
        [SerializeField] private int windSeedSpacingCells = 16;

        [Tooltip("흐름선 하나를 이루는 마디 수.")]
        [SerializeField] private int windLineSteps = 14;

        [Tooltip("마디 하나의 길이(셀).")]
        [SerializeField] private float windStepCells = 1.6f;

        [Tooltip("끝이 말리는 정도(라디안). 0이면 직선.")]
        [SerializeField] private float windCurlStrength = 1.4f;

        [Tooltip("흐름이 흘러가는 속도(셀/초).")]
        [SerializeField] private float windFlowSpeed = 6f;

        private UnitManager units;
        private IReadOnlyList<Bushfire.Game.FireStation> garagePreviews;
        private IReadOnlyList<Bushfire.Game.FireStation> garageSites;
        private IReadOnlyList<Bushfire.Game.FireStation> airSites;
        private Bushfire.Game.PlayerProfile stationOwner;
        internal List<Bushfire.Game.FireStation> StationOutlineAudit { get; set; }

        internal void SetStationSites(IReadOnlyList<Bushfire.Game.FireStation> garages,
                                      IReadOnlyList<Bushfire.Game.FireStation> air,
                                      Bushfire.Game.PlayerProfile profile)
        {
            stationOwner = profile;
            if (ReferenceEquals(garageSites, garages) && ReferenceEquals(airSites, air)) return;
            garageSites = garages;
            airSites = air;
            UpdateStationTreeClearings();
        }
        private const float GarageConnectorWidthCells = 0.5f;

        public void SetGaragePreviews(IReadOnlyList<Bushfire.Game.FireStation> sites) => garagePreviews = sites;
        private SimConfig simConfig;
        private FireGrid grid;
        public FireGrid BoundGrid => grid;
        // 고도는 지형 생성 때만 바뀌므로 등고선과 일반 화면 음영을 미리 구워 둔다.
        // 12-07 플레이 확인 「언덕은 잘 구분이 안 감」 — 지형 음영 세 단계(F4로 돌린다). 바뀌는 것은 밝기뿐이다(연료·불·위험 색의 색상은 그대로).
        //   1 = 12-04 값 그대로(태양 고도 ≈ 43° · 강도 0.45 · 밝기 0.78~1.14)
        //   2 = 대비를 키우고 해를 낮춘다(고도 ≈ 24° · 강도 0.90 · 밝기 0.62~1.28) — 기본
        //   3 = 2 + 높을수록 아주 조금 밝게(고도 ±4% · 평균 고도 기준)
        public readonly struct TerrainShade
        {
            public readonly Vector3 Sun;
            public readonly float Strength, Minimum, Maximum, HeightGain;
            public TerrainShade(Vector3 sun, float strength, float minimum, float maximum, float heightGain)
            { Sun = sun.normalized; Strength = strength; Minimum = minimum; Maximum = maximum; HeightGain = heightGain; }
        }

        public const int TerrainShadeLevelCount = 3;
        public const int DefaultTerrainShadeLevel = 1;
        public static TerrainShade TerrainShadeFor(int level) => level switch
        {
            1 => new TerrainShade(new Vector3(-.6f, .7f, .4f), .45f, .78f, 1.14f, 0f),
            3 => new TerrainShade(new Vector3(-.75f, .4f, .5f), .9f, .62f, 1.28f, .04f),
            _ => new TerrainShade(new Vector3(-.75f, .4f, .5f), .9f, .62f, 1.28f, 0f),
        };

        public int TerrainShadeLevel { get; private set; } = DefaultTerrainShadeLevel;

        public void SetTerrainShadeLevel(int level)
        {
            level = Mathf.Clamp(level, 1, TerrainShadeLevelCount);
            if (level == TerrainShadeLevel) return;
            TerrainShadeLevel = level;
            if (grid != null) RebuildTerrainLight(simConfig != null ? simConfig.CellSizeMeters : 20f);
        }

        public int CycleTerrainShadeLevel()
        {
            SetTerrainShadeLevel(TerrainShadeLevel % TerrainShadeLevelCount + 1);
            return TerrainShadeLevel;
        }

        private float[] terrainLight;
        private bool[] contourMask;
        private float bakedContourInterval = -1f;

        // 지형 고도의 최소·최대(표시 과장 반영). 화면 좌표를 지형에 떨굴 때
        // 광선을 이 띠 안에서만 훑으면 되므로 탐색 구간이 크게 줄어든다.
        private float minSurfaceY, maxSurfaceY;
        private bool[] dangerMask;
        private Mesh terrainMesh;
        private Vector3[] terrainVertices;

        private Texture2D texture;
        private Color32[] buffer;
        private Material instancedMaterial;

        // 물을 맞은 셀 위의 흰 증기. 렌더러가 혼자 들고 있다 — 시뮬에는 필드도 난수도 시간도 안 들어가서
        // 결정성이 그대로고, 증기는 실시간이라 배속·일시정지와 무관하다. 칸마다 [남은 증기(실시간 초) · 지난
        // 프레임에 본 cell.suppression]. 소방차 살수 · 헬기 · 선 살수 · 스쿠퍼가 전부 ApplySuppressionWater를
        // 지나 suppression을 올리므로 「프레임 사이에 올랐다」 하나로 다 잡힌다.
        private float[] steamLeft;
        private float[] steamSeenWater;
        private float[] lastFlameAt;
        private float[] renderedFlameStrength;
        private float[] renderedWetScale;
        private float steamDt;

        // ── 표시 애니메이션 시계(2026-12-14 · 일시정지하면 다 멈춘다) ─────────────────
        // 불꽃 · 연기 · 불씨 · 아지랑이 · 그을림 · 증기 · 마을 차와 사람 · 헬기 날개 · 눈 · 장비 몸통의 회전 따라가기가 이 시계를 쓴다.
        // 게임 러너가 매 프레임 「일시정지면 0 · 아니면 배속(상한 SimConfig.VisualAnimationMaxRate)」만큼 민다(AdvanceAnimationClock).
        // 아무도 밀지 않으면(편집기 검사 · 옛 자체 검사) 예전처럼 실제 시간을 쓴다. 시뮬에는 아무것도 안 넘긴다.
        private bool animationDriven;
        private float animationTime, animationDelta;

        /// <summary>표시 애니메이션 시계를 민다 — 게임 러너만 부른다. 0이면 이번 프레임 화면 속 움직임이 멈춘다.</summary>
        public void AdvanceAnimationClock(float delta)
        {
            animationDriven = true;
            animationDelta = Mathf.Max(0f, delta);
            animationTime += animationDelta;
        }

        /// <summary>표시 애니메이션 시각(초). 밀린 적이 없으면 실제 시간.</summary>
        public float AnimationTime => animationDriven ? animationTime : Time.unscaledTime;

        /// <summary>이번 프레임 표시 애니메이션 간격(초). 일시정지면 0.</summary>
        public float AnimationDelta => animationDriven ? animationDelta : Time.unscaledDeltaTime;

        /// <summary>
        /// 검사용 — 화면 속 불 표현의 상태를 숫자 하나로(불꽃 자람 · 잦아듦 · 증기 · 마지막 불꽃 시각). 일시정지 동안 안 변해야 한다.
        /// </summary>
        internal double AnimationSignature()
        {
            if (flameTransitions == null) return 0d;
            double sum = AnimationTime;
            float now = AnimationTime;
            for (int i = 0; i < flameTransitions.Length; i++)
            {
                if (flameTransitions[i].Active || flameTransitions[i].VisibilityAtChange > 0f)
                    sum += flameTransitions[i].Visibility(now) * (1 + i % 97);
                sum += steamLeft[i] * 3.1 + lastFlameAt[i] * .001;
            }
            return sum;
        }

        // 나무는 텍스처가 아니라 3D 인스턴스라 별도로 그린다. 격자 색과 같은
        // 데이터를 읽지만 출력이 다르므로 클래스를 나눠 둔다.
        private readonly TreeScatter trees = new();

        // 유닛 몸통. 지상·항공을 통틀어 유닛 전부가 여기서 3D로 그려진다.
        private readonly UnitModels unitModels = new();

        /// <summary>자체 검사용 — 이번 프레임에 그린 호스 등을 읽는다.</summary>
        public UnitModels UnitModelsForTest => unitModels;

        /// <summary>지상 장비 틱 사이 보간 비율(게임 러너가 매 프레임 넣는다 · 음수면 끔). <see cref="UnitModels.InterpolationAlpha"/>.</summary>
        public float UnitInterpolationAlpha { get => unitModels.InterpolationAlpha; set => unitModels.InterpolationAlpha = value; }

        /// <summary>그리기용 지상 자리(보간 · 차선 전). 진단용.</summary>
        public Vector2 InterpolatedPosition(Unit unit) => unitModels.InterpolatedPosition(unit);

        /// <summary>직전 프레임에 그린 지상 장비 자리(차선 포함)와 기수 방향(진단 · 캡처).</summary>
        public bool TryLastUnitDraw(Unit unit, out Vector2 drawn, out Vector2 nose) => unitModels.TryLastDraw(unit, out drawn, out nose, out _);
        private readonly VillageFacilityModels villageFacilityModels = new();
        internal IReadOnlyList<VillageFacility> VillageFacilities { get; set; }
        internal VillageFacility? VillageFacilityPreview { get; set; }
        internal bool VillageFacilityPreviewAllowed { get; set; }

        // 선택 원·경로 선. 텍스처가 아니라 지형을 따라가는 3D 리본이다.
        private readonly OverlayLines overlayLines = new();

        /// <summary>진단이 리본 비용을 읽는다.</summary>
        public OverlayLines OverlayLines => overlayLines;

        /// <summary>진단이 유닛 메시를 훑어볼 수 있게.</summary>
        public UnitModels UnitModels => unitModels;
        internal int UnitVisualRevision { get; private set; }

        /// <summary>나무를 그릴 카메라. 보이는 범위만 그리려면 이게 있어야 한다.</summary>
        public Camera ViewCamera { get; set; }

        /// <summary>
        /// 지금 확대도(화면 세로 셀 수). 러너가 카메라를 세울 때 같이 넣어 준다.
        /// 카메라 위치에서 되돌려 내면 지형 고도가 섞여 틀린다 — 한 번 겪었다.
        /// </summary>
        public float ViewZoomCells { get; set; } = 60f;

        /// <summary>진단·벤치가 그루 수와 켜짐 여부를 읽는다.</summary>
        public TreeScatter Trees => trees;

        /// <summary>시뮬을 붙이고 텍스처와 지형 메시를 만든다.</summary>
        public void Bind(FireGrid target, SimConfig config)
        {
            fireEffects.WarmUp();
            baseCache = null;
            lastFireVisual = float.NegativeInfinity;
            grid = target;
            simConfig = config;

            if (palette == null)
            {
                palette = AssetFallback.Find<FirePalette>();
                if (palette != null)
                    Debug.LogWarning($"[FireGridRenderer] palette가 비어 있어 '{palette.name}' 애셋을 " +
                                     "찾아 붙였다. 인스펙터에 직접 연결할 것.", this);
                else
                    Debug.LogError("[FireGridRenderer] FirePalette를 찾지 못했다. 격자가 안 보인다.", this);
            }

            // Bind도 여러 번 호출된다. 기존 텍스처는 이 컴포넌트가 만든 사본이다.
            Release(texture);
            Release(fireGroundMask);
            fireGroundMask = null;
            fireGroundPixels = null;
            texture = new Texture2D(grid.Width, grid.Height, TextureFormat.RGBA32, false)
            {
                name = "FireGridTexture",
                filterMode = AnalysisMode ? FilterMode.Point : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            buffer = new Color32[grid.Width * grid.Height];
            steamLeft = new float[buffer.Length];       // 새 격자면 증기도 새로 — 옛 판의 증기가 안 남는다
            steamSeenWater = new float[buffer.Length];
            lastFlameAt = new float[buffer.Length];
            flameTransitions = new FlameTransition[buffer.Length];
            renderedFlameStrength = new float[buffer.Length];
            renderedWetScale = new float[buffer.Length];
            RebuildTerrain();
            BindTrees();

            // 애셋 머티리얼을 직접 건드리면 에디터에서 .mat 파일이 더러워진다.
            // .material 접근은 인스턴스 사본을 만들어 준다.
            instancedMaterial = GetComponent<MeshRenderer>().material;
            // 지형 셰이더(B2) — 칸 색 텍스처는 그대로 읽고 땅 종류마다 결을 얹는다.
            if (Resources.Load<Shader>("Shaders/Ground") is Shader ground && ground.isSupported) instancedMaterial.shader = ground;
            instancedMaterial.SetTexture("_Detail", DetailNoise.Texture);
            groundTypes = new byte[grid.Width * grid.Height];
            groundUpload = new Color32[grid.Width * grid.Height];

            // URP Unlit의 메인 텍스처는 _BaseMap이다. mainTexture가 레거시 _MainTex로
            // 잡히는 경우가 있어 둘 다 지정한다.
            if (instancedMaterial.HasProperty(BaseMapId))
                instancedMaterial.SetTexture(BaseMapId, texture);
            instancedMaterial.mainTexture = texture;

            ApplyAnalysisEmission();
        }

        /// <summary>HUD가 색을 참조할 수 있게 팔레트를 노출한다.</summary>
        public FirePalette Palette => palette;

        /// <summary>그린 소방차 차체의 화면 사각형(픽셀 · 아래가 0) — 사다리차를 눌러 고르는 데 쓴다.</summary>
        internal bool TryTruckScreenRect(Bushfire.Units.FireTruck truck, out Rect rect)
        {
            rect = default;
            return ViewCamera != null && unitModels.TryTruckScreenRect(truck, ViewCamera, transform, out rect);
        }

        internal bool TryBodyWorldCenter(Unit unit, out Vector3 world)
        {
            if (!unitModels.TryBodyWorldCenter(unit, out world)) return false;
            // F5와 클릭은 같은 Update에서 처리할 수 있다. 새 메시 높이로 클릭하되
            // 몸통 애니메이션과 차선 오프셋은 마지막으로 그린 위치를 그대로 사용한다.
            if (lastDrawnExaggeration > 0f && bakedExaggeration != lastDrawnExaggeration)
            {
                Vector2 cell = unitModels.GroundMarkerCell(unit is CrewSquad { IsAboard: true } crew ? crew.Carrier : unit);
                float ground = unit is Aircraft craft ? UnitModels.AircraftGround(craft, cell, SurfaceHeightAtGrid)
                    : SurfaceHeightAtGrid(cell.x, cell.y);
                world += transform.TransformVector(Vector3.up * (ground * (1f - lastDrawnExaggeration / bakedExaggeration)));
            }
            return true;
        }

        /// <summary>도시 지도면 항공기 높이 계산기를 붙인다(2026-12-25). 숲 지도 · 옛 도시 없는 격자는 옛 규칙.</summary>
        private void ConnectAirHeights()
        {
            if (grid.City == null || grid.Buildings == null || units.Aircraft.Count == 0) { unitModels.Heights = null; return; }
            if (unitModels.Heights != null && unitModels.Heights.For(grid)) return;
            FireGrid own = grid;
            unitModels.Heights = new AirHeights(own, simConfig, treeLibrary, SurfaceHeightAtGrid, b =>
            {
                // 겉면은 세계 좌표 — 지형 좌표로 되돌린다(지형은 돌아가 있지 않다).
                Bounds world = buildingBoxes.ShapeOf(b, own.Buildings, own.City, SurfaceHeightAtGrid, transform.localToWorldMatrix).Bounds;
                var local = new Bounds(transform.InverseTransformPoint(world.min), Vector3.zero);
                local.Encapsulate(transform.InverseTransformPoint(world.max));
                return local;
            });
        }

        internal Vector3 TruckMarkerWorldPosition(FireTruck truck)
        {
            Vector2 cell = unitModels.GroundMarkerCell(truck);
            float size = simConfig.CellSizeMeters;
            return transform.TransformPoint(new Vector3(cell.x * size, SurfaceHeightAtGrid(cell.x, cell.y), cell.y * size));
        }

        internal bool GarageBuildingContainsRay(Bushfire.Game.FireStation site, Ray ray)
        {
            if (garageStationMesh == null || !site.HasGarageFootprint) return false;
            Vector2 center = site.GarageBounds.center;
            Bounds bounds = garageStationMesh.bounds;
            Matrix4x4 world = transform.localToWorldMatrix * UnitModels.GarageModelMatrix(
                site, bounds, simConfig.CellSizeMeters, SurfaceHeightAtGrid(center.x, center.y));
            Matrix4x4 local = world.inverse;
            return bounds.IntersectRay(new Ray(local.MultiplyPoint3x4(ray.origin), local.MultiplyVector(ray.direction)));
        }

        /// <summary>진단용. 런타임에 생성된 지형 메시.</summary>
        public Mesh TerrainMeshInstance => terrainMesh;

        /// <summary>분석 모드(블루프린트 뷰) 여부.</summary>
        public bool AnalysisMode { get; private set; }

        internal float WinterBlend { get; set; }

        /// <summary>분석 모드 안에서 보고 있는 데이터 레이어.</summary>
        public AnalysisLayer Layer { get; private set; } = AnalysisLayer.Wind;

        private const int LayerCount = 3;

        /// <summary>
        /// Tab 순환: 바람 → 강도 → 연료 → 일반 → 바람 …
        /// 숫자키는 모드와 무관하게 항상 배속이어야 하므로 뷰 전환은 전부 이쪽으로 모았다.
        /// </summary>
        public void CycleView()
        {
            if (!AnalysisMode)
            {
                AnalysisMode = true;
                Layer = AnalysisLayer.Wind;
            }
            else if (Layer == AnalysisLayer.FuelType)
            {
                AnalysisMode = false;
            }
            else
            {
                Layer = (AnalysisLayer)((int)Layer + 1);
            }

            ApplyAnalysisEmission();
        }

        /// <summary>Q/E로 레이어만 앞뒤 전환. 분석 모드가 꺼져 있으면 켜면서 진입한다.</summary>
        public void StepLayer(int delta)
        {
            if (!AnalysisMode)
            {
                AnalysisMode = true;
                Layer = AnalysisLayer.Wind;
                ApplyAnalysisEmission();
                return;
            }

            Layer = (AnalysisLayer)((((int)Layer + delta) % LayerCount + LayerCount) % LayerCount);
            ApplyAnalysisEmission();
        }

        /// <summary>
        /// 분석 모드에서 자체 발광을 얹는다. 지형은 3D 메시라 조명을 그대로 받는데,
        /// 저각 태양이면 골짜기가 새까매져 설계도가 안 읽힌다.
        /// 발광은 조명 위에 더해지므로 방향성 명암은 남기면서 그늘 바닥만 들어올린다.
        /// </summary>
        private void ApplyAnalysisEmission()
        {
            SetTerrainColorBlending(true);
            if (instancedMaterial == null || palette == null) return;

            float strength = AnalysisMode ? palette.AnalysisEmission : 0f;

            if (strength > 0f)
            {
                instancedMaterial.EnableKeyword("_EMISSION");
                instancedMaterial.globalIlluminationFlags =
                    MaterialGlobalIlluminationFlags.RealtimeEmissive;

                if (instancedMaterial.HasProperty(EmissionMapId))
                    instancedMaterial.SetTexture(EmissionMapId, texture);
                instancedMaterial.SetColor(EmissionColorId, Color.white * strength);
            }
            else
            {
                instancedMaterial.DisableKeyword("_EMISSION");
                instancedMaterial.globalIlluminationFlags =
                    MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                instancedMaterial.SetColor(EmissionColorId, Color.black);
            }
        }

        /// <summary>HUD·로그에 쓰는 현재 뷰 이름.</summary>
        public string ViewName => AnalysisMode ? $"분석 ▶ {LayerName(Layer)}" : "일반";

        public static string LayerName(AnalysisLayer layer) => layer switch
        {
            AnalysisLayer.Wind => "바람",
            AnalysisLayer.FireIntensity => "화재 강도",
            AnalysisLayer.FuelType => "연료 타입",
            _ => "?",
        };

        /// <summary>격자 상태를 텍스처에 다시 찍는다.</summary>
        public void Refresh()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.GridRender);
            if (grid == null || palette == null || texture == null) return;

            // 등고선 간격이 바뀌면 마스크만 다시 굽는다. 메시는 건드리지 않는다.
            if (!Mathf.Approximately(palette.ContourIntervalMeters, bakedContourInterval))
                RebuildContourMask();

            bool hasRect = TryVisibleCellRect(ViewCamera, out int rx0, out int ry0, out int rx1, out int ry1);
            const int fireMargin = 4;  // flames and windborne smoke may extend outside the surface rectangle
            // 첫 프레임이나 정지 뒤의 큰 간격이 증기를 한 번에 지우지 않게 상한을 둔다.
            steamDt = Mathf.Min(AnimationDelta, 0.1f);

            // B3 불 효과의 프레임 — 칸 색 캐시를 쓰는 프레임에도 입자는 매 프레임 그려야 하므로 기반 그리기 밖에서 열고 닫는다.
            using (LongFrameRecorder.Measure(LongFrameSection.GridFireLook)) OpenFireLookFrame();
            using (LongFrameRecorder.Measure(LongFrameSection.GridBase))
            using (Bushfire.Diagnostics.FrameProfile.Cells.Auto())
            {
                if (AnalysisMode)
                {
                    fireEffects.ClearFrame();
                    trees.SetFireAppearance(null, default, default);
                    DrawBlueprintBase();
                    baseCache = null;
                }
                else if (BaseUnchanged()) System.Array.Copy(baseCache, buffer, buffer.Length);
                else
                {
                    DrawNormalBase(hasRect, rx0 - fireMargin, ry0 - fireMargin, rx1 + fireMargin, ry1 + fireMargin);
                    KeepBase();
                }
            }

            using (LongFrameRecorder.Measure(LongFrameSection.GridFireLook)) DrawFireLook();

            if (AnalysisMode && Layer == AnalysisLayer.Wind && simConfig != null)
                DrawWindStreamlines();

            // 유닛 몸통을 <b>지면 표시보다 먼저</b> 넘긴다. 밑그림자·선택 원이 「차가
            // 이번 프레임에 실제로 그려진 자리」(UnitModels.GroundMarkerCell)를
            // 읽으므로 몸통이 먼저 그려져 있어야 한 프레임 지연이 없다. RenderMesh는
            // 제출 순서와 무관하게 깊이로 가려지므로 화면은 순서를 안 탄다.
            using (LongFrameRecorder.Measure(LongFrameSection.GridUnits))
            using (Bushfire.Diagnostics.FrameProfile.Meshes.Auto())
            if (units != null)
            {
                ConnectAirHeights();
                unitModels.DrawAircraft(units.Aircraft, ViewCamera, transform, simConfig,
                                        AnimationDelta, SurfaceHeightAtGrid,
                                        units.IsSelected);
                unitModels.City = grid.City;
                unitModels.HoseRangeCells = simConfig.TenderHoseCells;
                unitModels.DrawGroundUnits(units.Units, ViewCamera, transform, simConfig, grid,
                                           AnimationDelta, SurfaceHeightAtGrid,
                                           units.IsSelected);
                UnitVisualRevision++;
                lastDrawnExaggeration = bakedExaggeration;
                unitModels.DrawGarageStations(garageSites ?? units.Stations, ViewCamera, transform, simConfig, SurfaceHeightAtGrid);
                if (airSites != null)
                    foreach (var site in airSites)
                        if (garageSites == null ? stationOwner.OwnsAirStation(site.AirStationId)
                            : !hasRect || (site.AirFootprint.xMin <= rx1 + 1 && site.AirFootprint.xMax >= rx0 - 1 &&
                                           site.AirFootprint.yMin <= ry1 + 1 && site.AirFootprint.yMax >= ry0 - 1))
                            unitModels.DrawAirStation(site, ViewCamera, transform, simConfig, SurfaceHeightAtGrid);
            }
            using (LongFrameRecorder.Measure(LongFrameSection.GridStreets))
            {
                DrawVillageFacilities();
                DrawCityStreets(hasRect, rx0, ry0, rx1, ry1);
            }
            using (LongFrameRecorder.Measure(LongFrameSection.GridRiver)) DrawRiver();
            using (LongFrameRecorder.Measure(LongFrameSection.GridGrass)) DrawGrass();
            using (LongFrameRecorder.Measure(LongFrameSection.GridDayLook)) ApplyDayLook();

            using (LongFrameRecorder.Measure(LongFrameSection.GridReadability)) DrawUnitReadability();
            if (trafficHeadquarters != null && hasRect && !ShowOverviewUnitIcons && !AnalysisMode && !(grid.City?.GeneratorVersion >= 2))
                TrafficVisuals.Draw(grid, simConfig, transform, ViewCamera, SurfaceHeightAtGrid, trafficHeadquarters,
                    trafficSites, new RectInt(rx0, ry0, rx1 - rx0 + 1, ry1 - ry0 + 1), treeReadabilityTargets,
                    AnimationDelta);
            else TrafficVisuals?.Hide();

            // 얇은 표시는 텍스처가 아니라 리본이다. DrawUnitOverlay가 둘 다 채운다.
            using (Bushfire.Diagnostics.FrameProfile.Overlays.Auto())
            {
                overlayLines.Begin(ViewCamera, ViewZoomCells);
                DrawUnitOverlay();
            }

            using (LongFrameRecorder.Measure(LongFrameSection.GridUpload))
            using (Bushfire.Diagnostics.FrameProfile.Cells.Auto())
            {
                // 알파 = 땅 종류 코드(× 25) — 지형 셰이더가 결을 고른다. 색 버퍼 자체는 그대로.
                for (int k = 0; k < buffer.Length; k++)
                {
                    Color32 pixel = buffer[k];
                    pixel.a = (byte)(groundTypes[k] * 25);
                    groundUpload[k] = pixel;
                }
                texture.SetPixels32(groundUpload);
                texture.Apply(false);
                instancedMaterial.SetFloat("_DetailStrength", AnalysisMode ? 0f : 1f);
                instancedMaterial.SetFloat("_InverseExaggeration", 1f / Mathf.Max(.05f, bakedExaggeration));
            }

            // 나무는 텍스처와 무관하게 매 프레임 다시 넘긴다. 카메라가 움직이면
            // 보이는 범위가 바뀌므로 캐시해 둘 것이 없다.
            // 보이는 사각형은 지형을 아는 이쪽이 낸다. 스캐터는 격자만 알아서
            // 지형 표면과 광선을 자를 수 없다.
            trees.SetWinterCanopy(AnalysisMode ? 0f : WinterBlend, palette.WinterCanopyColor);
            cityStreets.SetWinterCanopy(AnalysisMode ? 0f : WinterBlend, palette.WinterCanopyColor);
            // 나무 잎 흔들림 — 시뮬 바람 방향 · 세기, 표시 시각(일시정지하면 멈춘다).
            TreeModels.SetWind(simConfig.WindDirection, grid.EffectiveWindSpeed / 100f, AnimationTime);
            using (LongFrameRecorder.Measure(LongFrameSection.Trees))
            using (Bushfire.Diagnostics.FrameProfile.Trees.Auto())
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                trees.Draw(ViewCamera, Time.deltaTime, ViewZoomCells,
                           hasRect, rx0, ry0, rx1, ry1, treeReadabilityTargets);
                trees.ReportDrawTicks(System.Diagnostics.Stopwatch.GetTimestamp() - started);
            }

            // 상자 건물(2026-12-14) — 고른 장비 · 커서 · 타는 건물을 가리는 고층은 반투명.
            if (!AnalysisMode && grid.Buildings != null)
            {
                selectedOcclusionTargets.Clear();
                // 고른 장비 · 마우스가 가리킨 장비만(빈 곳에 마우스를 대면 아무것도 안 바뀐다 — 2026-12-15).
                if (units != null)
                    foreach (var entry in treeUnitBounds)
                        if (units.IsSelected(entry.Key) || CursorPixel is Vector2 pointer && entry.Value.Pixels.Contains(pointer))
                            selectedOcclusionTargets.Add(entry.Value);
                buildingBoxes.HighlightId = HoverBuilding is { State: not BuildingState.Collapsed } lit ? lit.Id : -1;
                long buildingStart = System.Diagnostics.Stopwatch.GetTimestamp();
                buildingBoxes.Draw(ViewCamera, gameObject.layer, transform, grid.Buildings, grid.City, SurfaceHeightAtGrid,
                    selectedOcclusionTargets, null);
                BuildingDrawMs = (System.Diagnostics.Stopwatch.GetTimestamp() - buildingStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            }

            using (Bushfire.Diagnostics.FrameProfile.Overlays.Auto()) overlayLines.End();
        }

        private readonly BuildingBoxes buildingBoxes = new();
        private readonly FireLookSystem fireLook = new();
        /// <summary>B3 불 · 연기 · 물 효과(2026-12-17). 끄면 옛 효과 그대로(대조 · 비교 캡처).</summary>
        internal FireLookSystem FireLook => fireLook;

        /// <summary>이번 프레임에 그린 선택 원 수(검사용).</summary>
        internal int DrawnSelectionRings { get; private set; }

        /// <summary>장비가 그려진 크기(세 조각의 바닥 사각형)를 두르는 원의 반지름(칸). 그린 것이 없으면 기본 반지름.</summary>
        private float FittedRingCells(Unit unit)
        {
            Bounds bounds = default;
            bool any = false;
            void Add(IReadOnlyList<UnitModels.DrawRecord> draws)
            {
                foreach (var draw in draws)
                {
                    if (!ReferenceEquals(draw.unit, unit) || draw.part == "물보라" || draw.mesh == null) continue;
                    Bounds local = draw.mesh.bounds;
                    for (int corner = 0; corner < 8; corner++)
                    {
                        Vector3 p = draw.matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                            new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                        if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                        else bounds.Encapsulate(p);
                    }
                }
            }
            Add(unitModels.LastGroundDraws);
            Add(unitModels.LastAirDraws);
            if (!any || simConfig == null) return simConfig != null ? simConfig.SelectionRingRadiusCells : 1f;
            float radius = .55f * Mathf.Max(bounds.size.x, bounds.size.z) + 1.5f;
            return radius / simConfig.CellSizeMeters;
        }

        /// <summary>소화전 고리 반지름(칸) — 평소 · 고른 장비 반경 안 · 가장 가까운 것의 진한 바깥 고리 간격. 고리 마디 수(363개라 적게).</summary>
        /// <summary>「물 부족」 경고가 뜬 소방차(게임 러너가 매 프레임 넣는다) — 그 차에서 가장 가까운 물 공급원에 표시가 뜬다.</summary>
        public IReadOnlyList<FireTruck> LowWaterTrucks { get; set; }

        /// <summary>소방차를 고르고 마우스를 올린 건물(게임 러너가 넣는다) — 외곽선을 밝게 그리고 상자를 밝힌다(우클릭하면 그 건물로 간다).</summary>
        public Building HoverBuilding { get; set; }
        private readonly List<TreeScatter.OcclusionTarget> selectedOcclusionTargets = new();

        /// <summary>상자 건물(도시) — 켜고 끄기 · 그린 수 · 반투명 수(검사 · 성능 비교).</summary>
        public BuildingBoxes BuildingBoxRenderer => buildingBoxes;

        /// <summary>지금 커서 화면 위치(px · 아래가 0). 러너가 프레임마다 넣는다 — 고층 가림 판정용.</summary>
        public Vector2? CursorPixel { get; set; }

        /// <summary>상자 건물이 그려지고 있나(지붕 높이를 쓸지).</summary>
        public bool BuildingBoxesShown => buildingBoxes.Enabled && buildingBoxes.Bound && grid?.Buildings != null && !AnalysisMode;

        private float RoofLiftAt(Vector2Int cell) =>
            BuildingBoxesShown && grid.Buildings.AtCell(cell.x, cell.y) is { IsBurning: true } building
                ? buildingBoxes.FlameHeightMeters(building, grid.City, SurfaceHeightAtGrid) : 0f;

        // 유닛 표식을 판(빌보드)으로 세우던 DrawUnitMarkers를 걷어냈다.
        //
        // 유닛 종류가 전부 3D 몸통으로 넘어가면서 이 함수는 어떤 유닛도 그리지
        // 않게 됐다 — 소방차·불도저·대원은 물론 헬기도 고정익도 이제 UnitModels가
        // 그린다. 경로·위험 구역·선택 원처럼 지면에 붙는 것이 맞는 표시는
        // 텍스처와 리본에 그대로 남아 있다.

        /// <summary>
        /// 나무 스캐터를 붙인다. 라이브러리가 비어 있으면 프로젝트에서 찾는다 —
        /// 팔레트와 같은 방식이다. 못 찾으면 나무만 안 나오고 나머지는 그대로 돈다.
        /// </summary>
        private void BindTrees()
        {
            if (treeLibrary == null)
            {
                treeLibrary = AssetFallback.Find<TreeLibrary>();
                if (treeLibrary == null)
                {
                    Debug.LogWarning("[FireGridRenderer] TreeLibrary를 찾지 못했다. " +
                                     "나무 없이 그린다. Setup Prototype Scene을 한 번 돌릴 것.", this);
                    return;
                }
            }

            trees.Bind(grid, simConfig, treeLibrary, transform, Exaggeration, SurfaceHeightAtGrid);

            // 소방차 메시는 인스펙터 참조를 그대로 넘긴다. 폴백(프로젝트에서 찾기)을
            // 안 두는 이유 — 메시는 ScriptableObject가 아니라 t:Mesh 검색이 패키지
            // 메시까지 잡는다. 비어 있으면 UnitModels가 옛 상자로 그리고 경고하며,
            // Validate Assets가 씬 파일의 참조를 따로 본다.
            unitModels.Bind(palette, fireTruckMesh, scooperMesh, garageStationMesh);
            buildingBoxes.Bind(palette, simConfig);
            buildingBoxes.SootOverride = id => fireLook.Enabled && fireLook.Buildings.States.TryGetValue(id, out var soot) ? soot.Soot : -1f;
            buildingBoxes.CollapseOverride = id => fireLook.Enabled ? fireLook.Buildings.CollapseProgress(id, AnimationTime) : -1f;
            fireEffects.RoofLift = RoofLiftAt;
            overlayLines.Bind(palette, simConfig, grid, transform, SurfaceHeightAtGrid);
        }

        internal void DrawNormalBase(bool bounded, int firstX, int firstY, int lastX, int lastY,
                                     bool includeFireAppearance = true)
        {
            bool showFire = includeFireAppearance && BeginFireAppearance();
            Mesh fireSurface = showFire && bounded && terrainMesh != null
                ? FireGroundInView(firstX, firstY, lastX, lastY) : terrainMesh;
            bool showParticles = showFire && fireEffects.Tier != FireEffects.Detail.Overview;
            bool showPreheat = showFire && FireReadinessEnabled;
            bool drawGroundFire = false;
            float now = AnimationTime;
            float flameEase = 1f - Mathf.Exp(-4.6f * steamDt);
            float strengthScale = showParticles ? Mathf.Max(1f, simConfig.GradeThresholdHigh) : 1f;
            bool collectSmoke = showFire && fireEffects.CollectSmokeSources;
            float smokeThreshold = collectSmoke ? Mathf.Max(1f, simConfig.GradeThresholdHigh) : float.PositiveInfinity;
            bool contours = palette.DrawsNormalContour && contourMask != null;
            float snowCover = WinterBlend * palette.WinterGroundCover;
            Color32 snow = palette.WinterGroundColor;
            BuildingFires buildings = grid.Buildings;
            float wetBase = simConfig.DefaultMoisture;
            bool cityGround = grid.City != null && grid.City.HasGround;
            // 칸 하나 칠하기(2026-12-20 성능 작업으로 몸통을 함수로 뺐다 — 내용은 그대로). 아래 PaintBaseCells가 조용한 칸은 여러 코어로,
            // 나머지는 원래 차례대로 부른다.
            void PaintCell(int x, int y)
            {
                {
                    int index = y * grid.Width + x;
                    Cell cell = grid.GetCell(x, y);
                    // 건물 화재(도시) — 타는 건물 칸은 산불 칸과 같은 불꽃 · 연기로 그린다(세기를 화선 강도 눈금으로 옮겨). 무너진 건물은 탄 색.
                    float buildingFire = buildings != null ? buildings.FireEquivalentAt(index) : 0f;
                    bool collapsed = buildings != null && buildingFire <= 0f && buildings.IsCollapsedCell(index);
                    bool burning = cell.state == CellState.Burning || buildingFire > 0f;
                    bool hasFlame = burning || cell.state == CellState.Igniting;
                    bool liveFire = hasFlame || cell.state == CellState.Smouldering;
                    bool charred = cell.state == CellState.Burnt;
                    Color32 color = liveFire || charred ? palette.NaturalColorFor(cell.fuel) : palette.ColorFor(cell);
                    // 도시 v2 땅(2026-12-14) — 안 탄 칸은 땅 종류 색(보도 · 대지 · 잔디 · 공원 · 공업 마당). 방화선 · 지연제 · 물은 그대로.
                    if (cityGround && cell.state == CellState.Unburnt && !cell.isWater && cell.retardant <= 0f &&
                        !(cell.fuel is not null && cell.fuel.Flammable && cell.fuelAmount <= 0f && !grid.IsRoad(x, y)) &&
                        grid.City.GroundAt(x, y) is var ground and not CityGround.Natural)
                        color = palette.CityGroundColor(ground == CityGround.Parking && grid.City.GeneratorVersion >= 6 || ground == CityGround.Sidewalk && grid.City.SidewalkMeters > 0f ? CityGround.Lawn : ground);
                    // 물 칸 · 다리 밑은 강바닥 색 — 물 면은 RiverSurface가 위에 따로 그린다(파랑이 옆 땅으로 안 번지게).
                    bool riverCell = cell.isWater || (grid.City != null && grid.City.IsBridge(x, y));
                    if (riverCell) color = palette.RiverBedColor;
                    if (collapsed) color = palette.CharColor;
                    groundTypes[index] = GroundTypeCode(cell, riverCell, collapsed || liveFire || charred, x, y, cityGround);
                    float peak = buildingFire > 0f ? buildingFire : cell.peakIntensity;
                    float steam = SteamAmount(index, cell);
                    bool inFireView = showParticles && (!bounded || (x >= firstX && x <= lastX && y >= firstY && y <= lastY));
                    float intensity = inFireView && hasFlame
                        ? Mathf.Max(0f, burning ? (buildingFire > 0f ? buildingFire : grid.CurrentIntensity(cell)) : cell.peakIntensity)
                        : 0f;
                    float strength = intensity > 0f ? intensity / (intensity + strengthScale) : 0f;
                    float visibility = hasFlame || flameTransitions[index].Active || flameTransitions[index].VisibilityAtChange > 0f
                        ? NoteQuietViolation() ? FlameVisibility(index, hasFlame, now) : 0f : 0f;
                    if (collectSmoke && !fireLook.Enabled && hasFlame && peak >= smokeThreshold && (inFireView || !showParticles) && NoteQuietViolation() &&
                        fireEffects.CanPrioritizeSmokeSource(x, y, out float smokeDistance))
                    {
                        float smokeIntensity = inFireView ? intensity : burning ? (buildingFire > 0f ? buildingFire : grid.CurrentIntensity(cell)) : cell.peakIntensity;
                        if (smokeIntensity >= smokeThreshold)
                            fireEffects.AddSmokeSource(x, y, smokeDistance, smokeIntensity / (smokeIntensity + smokeThreshold));
                    }
                    float timeSinceFlame = now - lastFlameAt[index];
                    bool residual = inFireView && !hasFlame &&
                        (cell.state is CellState.Suppressed or CellState.Smouldering or CellState.Burnt) &&
                        lastFlameAt[index] > 0f && timeSinceFlame < ResidualEmberSeconds;
                    float emberLife = residual ? 1f - timeSinceFlame / ResidualEmberSeconds : 0f;
                    if (showFire && fireGroundPixels != null && (liveFire || charred || residual))
                    {
                        NoteQuietViolation();
                        drawGroundFire = true;
                        byte embers = hasFlame ? GroundFireCoverage(index) :
                            (byte)Mathf.RoundToInt(GroundFireCoverage(index) * emberLife * .58f);
                        fireGroundPixels[index] = new Color32(embers,
                            charred || residual ? (byte)255 : (byte)0, (byte)Mathf.RoundToInt(strength * 255f), 0);
                    }
                    if (inFireView && hasFlame)
                    {
                        NoteQuietViolation();
                        float wetScale = 1f;
                        float displayedStrength = strength;
                        if (steam > 0f || renderedWetScale[index] is > 0f and < .995f)
                        {
                            wetScale = Mathf.Lerp(1f, .42f, steam);
                            if (lastFlameAt[index] > 0f && timeSinceFlame < .3f)
                            {
                                displayedStrength = Mathf.Lerp(renderedFlameStrength[index], strength, flameEase);
                                wetScale = Mathf.Lerp(renderedWetScale[index], wetScale, flameEase);
                            }
                        }
                        renderedFlameStrength[index] = displayedStrength;
                        renderedWetScale[index] = wetScale;
                        flameTransitions[index].LastGrade = simConfig.GradeOf(intensity);
                        lastFlameAt[index] = now;
                    }
                    bool lookOwnsBuilding = fireLook.Enabled && buildingFire > 0f;   // 건물 불은 B3 효과가 모델 표면 위에 그린다
                    if (inFireView && visibility > .005f && (hasFlame || residual) && !lookOwnsBuilding && NoteQuietViolation())
                        fireEffects.AddCell(x, y, flameTransitions[index].LastGrade, cell.fuel,
                            renderedFlameStrength[index], renderedWetScale[index], visibility, treeLibrary);
                    if (inFireView && fireLook.FrameOpen && hasFlame && buildingFire <= 0f && burning && visibility > .02f && NoteQuietViolation())
                    {
                        TreeKind vegetation = treeLibrary?.KindFor(cell.fuel);
                        float canopy = vegetation != null && vegetation.treesPerCell > 0 ? vegetation.heightMeters * .8f : 0f;
                        fireLook.Wild.Add(grid, x, y, renderedFlameStrength[index], canopy, visibility, renderedWetScale[index]);
                    }
                    if (inFireView && steam > 0f && NoteQuietViolation())
                        fireEffects.AddVapor(x, y, steam, true);
                    if (residual && NoteQuietViolation())
                        fireEffects.AddVapor(x, y, emberLife, false);

                    if ((cell.state == CellState.Unburnt || liveFire || charred) && !riverCell)
                    {
                        if (snowCover > 0f && cell.state == CellState.Unburnt && simConfig is not null &&
                            cell.fuel != simConfig.LinearFeatureFuel && cell.fuel != simConfig.BuildingFuel &&
                            !grid.IsFirebreak(x, y))
                            color = Color32.Lerp(color, snow, snowCover);
                        color = ShadeTerrain(color, terrainLight[index]);
                        if (fireLook.Enabled && cell.moisture > wetBase + 1f && !liveFire)
                        {
                            // 젖은 땅은 잠시 어둡게(물을 맞아 수분이 오른 만큼 — 마르면 돌아온다 · 시뮬 수분을 읽기만 한다)
                            float wetGround = Mathf.Clamp01((cell.moisture - wetBase) / 40f);
                            color = Color32.Lerp(color, new Color32((byte)(color.r * .6f), (byte)(color.g * .62f), (byte)(color.b * .66f), color.a), wetGround * .85f);
                        }
                        if (contours && contourMask[index]) color = palette.BlendNormalContour(color);
                    }

                    if (showPreheat && cell.heat > 0f && (!bounded || (x >= firstX && x <= lastX && y >= firstY && y <= lastY)))
                    {
                        NoteQuietViolation();
                        float readiness = PreIgnitionAppearance(cell, x, y);
                        if (readiness > 0f)
                        {
                            color = Color32.Lerp(color, palette.CharColor, readiness * PreheatGroundShade);
                            if (inFireView) fireEffects.AddPreheat(x, y, readiness);
                        }
                    }
                    buffer[index] = steam > 0f ? palette.BlendSteam(color, steam) : color;
                }
            }
            PaintBaseCells(PaintCell, showPreheat);
            DrawPrescribedBurns(showParticles);
            if (showFire) fireEffects.Draw(gameObject.layer, fireCellSurface ??= FireCellSurface, treeLibrary, trees);
            if (drawGroundFire && fireSurface != null)
            {
                PaintFireLight();
                DrawFireGround(fireSurface);
            }
            trees.SetFireAppearance(drawGroundFire && showParticles ? fireGroundMask : null, palette.CharColor, palette.FireEdgeColor);
        }

        /// <summary>
        /// 바닥 칸 칠하기를 나눠 돈다(2026-12-20 성능 작업 · 불이 있으면 4만 칸을 매 프레임 칠해 도심 불 화면에서 7.8ms였다).
        /// 「조용한 칸」 — 불 · 탄 자리 · 증기 · 불꽃 전이 · 예열 · 처음 보는 연료가 없는 칸 — 은 칠할 때 그 칸의 색 · 땅 종류만 쓰고 다른 데를 안 건드린다.
        /// 그래서 여러 코어로 칠해도 결과가 같다. 나머지 칸(불 효과 목록에 넣는 칸)은 원래 차례대로 칠해 목록 차례도 그대로다.
        /// 팔레트가 처음이면(연료 색 사전을 채우는 중) 한 번은 전부 차례대로 칠한다.
        /// </summary>
        private void PaintBaseCells(System.Action<int, int> paint, bool showPreheat)
        {
            int width = grid.Width, height = grid.Height, count = width * height;
            if (!ParallelBase || parallelBasePalette != palette)
            {
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++) paint(x, y);
                parallelBasePalette = palette;
                return;
            }
            if (quietCells == null || quietCells.Length != count) quietCells = new bool[count];
            BuildingFires buildings = grid.Buildings;
            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                paintingQuiet = true;
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    bool quiet = quietCells[index] = QuietCell(index, grid.GetCell(x, y), buildings, showPreheat);
                    if (quiet) paint(x, y);
                }
                paintingQuiet = false;
            });
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (quietCells[y * width + x]) continue;
                    paint(x, y);
                    // 연료 이름 사전(IsFarmland)에 없는 연료면 여기(주 스레드)서 채워 다음 프레임부터 조용한 칸이 되게 한다 — 사전은 그림에 안 닿는 캐시다.
                    FuelType fuel = grid.GetCell(x, y).fuel;
                    if (fuel is not null && !farmland.ContainsKey(fuel)) IsFarmland(fuel);
                }
            if (VerifyParallelBase)
            {
                // 검사 — 조용한 칸을 한 줄로 다시 칠해 여러 코어로 칠한 값과 대 본다(조용한 칸 칠하기는 같은 값을 다시 쓸 뿐이다).
                var parallelColors = (Color32[])buffer.Clone();
                var parallelTypes = (byte[])groundTypes.Clone();
                paintingQuiet = true;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        if (quietCells[y * width + x]) paint(x, y);
                paintingQuiet = false;
                for (int i = 0; i < count; i++)
                {
                    if (quietCells[i]) ParallelBaseQuietCells++;
                    if (!buffer[i].Equals(parallelColors[i]) || buffer[i].a != parallelColors[i].a || groundTypes[i] != parallelTypes[i]) ParallelBaseMismatches++;
                }
            }
        }

        /// <summary>칠해도 이 칸의 색 · 땅 종류 말고는 아무것도 안 바뀌는 칸인가 — <see cref="PaintBaseCells"/>. 아니라고 잘못 답해도 결과는 같다(차례대로 칠할 뿐).</summary>
        private bool QuietCell(int index, in Cell cell, BuildingFires buildings, bool showPreheat)
        {
            if (cell.state is CellState.Burning or CellState.Igniting or CellState.Smouldering or CellState.Burnt) return false;
            if (cell.state == CellState.Suppressed && lastFlameAt[index] > 0f) return false;   // 꺼진 뒤 잔불 빛
            if (buildings != null && buildings.FireEquivalentAt(index) > 0f) return false;
            if (cell.suppression > steamSeenWater[index] || steamLeft[index] > 0f) return false;   // 증기
            if (flameTransitions[index].Active || flameTransitions[index].VisibilityAtChange > 0f) return false;
            if (showPreheat && cell.heat > 0f) return false;
            if (cell.fuel is not null && !farmland.ContainsKey(cell.fuel)) return false;   // 연료 이름 사전을 채우는 칸
            return true;
        }

        /// <summary>조용한 칸이 부수효과 갈래에 들어가면 센다(있으면 안 된다 — 검사가 0인지 본다). 늘 참을 돌려 조건식 안에 끼운다.</summary>
        private bool NoteQuietViolation()
        {
            if (paintingQuiet) System.Threading.Interlocked.Increment(ref ParallelBaseViolations);
            return true;
        }

        [System.ThreadStatic] private static bool paintingQuiet;
        private bool[] quietCells;
        private FirePalette parallelBasePalette;
        /// <summary>바닥 칸을 나눠 칠하나(기본 켬 · 끄면 원래대로 한 줄로).</summary>
        internal static bool ParallelBase = true;
        /// <summary>검사용 — 켜면 프레임마다 조용한 칸을 한 줄로 다시 칠해 대 본다.</summary>
        internal static bool VerifyParallelBase;
        internal static long ParallelBaseMismatches, ParallelBaseViolations, ParallelBaseQuietCells;

        private void DrawPrescribedBurns(bool drawSmoke)
        {
            foreach (int index in grid.PrescribedBurnCells)
            {
                if (!grid.IsFirebreak(index % grid.Width, index / grid.Width))
                    buffer[index] = Color32.Lerp(buffer[index], palette.CharColor, .7f);
            }

            if (units == null) return;
            foreach (CrewSquad crew in units.Crews)
            {
                if (!crew.PrescribedBurnWorkCell.HasValue) continue;
                Vector2Int cell = crew.PrescribedBurnWorkCell.Value;
                int index = cell.y * grid.Width + cell.x;
                buffer[index] = Color32.Lerp(buffer[index], palette.CharColor, .45f);
                if (drawSmoke)
                    fireEffects.AddPrescribedBurnSmoke(cell, FireCellSurface((Vector2)cell + Vector2.one * .5f));
            }
        }

        // ── 도시 v2 도로 3D · 교통(도시 다시 짓기 B1 · 2026-12-14) ─────────────────────
        private readonly CityStreets cityStreets = new();
        private readonly ParkingLots parkingLots = new();
        internal ParkingLots ParkingLotVisuals => parkingLots;
        private readonly RiverSurface river = new();
        private readonly GrassField grass = new();
        internal GrassField Grass => grass;
        /// <summary>풀이 다 보이는 거리 · 사라지는 거리(m, 카메라에서). 품질 설정이 바꾼다. 0이면 풀 끔.</summary>
        internal Vector2 GrassDistances { get; set; } = new(180f, 500f);
        /// <summary>커서 화면 좌표(입력을 아는 러너가 프레임마다 넣는다 · 없으면 화면 가운데만) — 풀 미리 만들기 지점.</summary>
        internal Vector2? GrassCursorScreen { get; set; }

        private void DrawGrass()
        {
            if (grid == null || simConfig == null || AnalysisMode || (hiddenParts & LookPart.Grass) != 0) return;
            CityEntrances.EnsureRamps(grid, simConfig);   // 풀이 진입로 위에 안 나게(2026-12-19 · 한 번만)
            grass.Ensure(grid, simConfig.CellSizeMeters, bakedExaggeration, SurfaceHeightAtGrid,
                         grid.City?.GeneratorVersion >= 2 ? cityStreets.Field : null, river);
            // 확대할 자리를 미리(2026-12-20 성능 작업) — 화면 가운데 · 커서 아래 지표 둘레의 풀 묶음을 배경에서 만들어 둔다.
            grass.PrefetchPoints.Clear();
            Camera view = ViewCamera;
            if (view != null)
            {
                if (TryRayToGridPoint(view.ViewportPointToRay(new Vector3(.5f, .5f, 0f)), out Vector2 centre)) grass.PrefetchPoints.Add(centre);
                if (GrassCursorScreen is Vector2 cursor && cursor.x >= 0f && cursor.y >= 0f && cursor.x <= view.pixelWidth && cursor.y <= view.pixelHeight &&
                    TryRayToGridPoint(view.ScreenPointToRay(cursor), out Vector2 under)) grass.PrefetchPoints.Add(under);
            }
            grass.PrefetchMeters = simConfig.GrassPrefetchMeters;
            grass.AttachBudgetMs = simConfig.GrassAttachBudgetMs;
            grass.Draw(ViewCamera, gameObject.layer, texture, simConfig.WindDirection, grid.EffectiveWindSpeed / 100f, AnimationTime,
                       WinterBlend, GrassDistances.x, GrassDistances.y, GrassDistances.y > 0f);
        }
        internal RiverSurface River => river;

        // 불이 없을 때는 시뮬이 바뀌었거나 네 프레임이 지났을 때만 칸을 다시 칠한다 — 4만 칸을 매 프레임 칠하는 것이
        // 도시 화면에서 가장 큰 CPU 몫이었다(B2 측정 약 7ms). 불꽃 · 증기 · 소각 연기가 있거나 끝난 지 15초 안이면 매 프레임.
        private Color32[] baseCache;
        private (float clock, float winter, int shade, float exaggeration, int firebreaks) baseKey;
        private int baseFrame;
        private float lastFireVisual = float.NegativeInfinity;

        private bool FireBusy()
        {
            if (grid.BurningCount > 0 || grid.Buildings is { BurningCount: > 0 }) return true;
            if (units != null)
                foreach (CrewSquad crew in units.Crews)
                    if (crew.PrescribedBurnWorkCell.HasValue) return true;
            return false;
        }

        private bool BaseUnchanged() =>
            Application.isPlaying && baseCache != null && baseCache.Length == buffer.Length &&
            Time.frameCount - baseFrame < 4 && AnimationTime - lastFireVisual > 15f && !FireBusy() &&
            baseKey.Equals((grid.SimClock, WinterBlend, TerrainShadeLevel, bakedExaggeration, grid.FirebreakCount));

        private void KeepBase()
        {
            if (FireBusy()) lastFireVisual = AnimationTime;
            if (baseCache == null || baseCache.Length != buffer.Length) baseCache = new Color32[buffer.Length];
            System.Array.Copy(buffer, baseCache, buffer.Length);
            baseKey = (grid.SimClock, WinterBlend, TerrainShadeLevel, bakedExaggeration, grid.FirebreakCount);
            baseFrame = Time.frameCount;
        }

        private byte[] groundTypes;
        private Color32[] groundUpload;

        /// <summary>땅 종류: 0 자연 풀 · 1 그 밖(탄 땅 · 길) · 2 보도 · 3 상가 포장 · 4 잔디밭(주택 마당) · 5 공원 · 6 공업 포장 · 7 강바닥 · 8 농지 · 9 숲 바닥 · 10 주차장.</summary>
        private byte GroundTypeCode(in Cell cell, bool river, bool burnt, int x, int y, bool cityGround)
        {
            if (river) return 7;
            // 칸마다 부른다 — Unity 객체의 == null은 네이티브 호출이라 4만 칸이면 몇 ms다(연료는 파괴되지 않는 애셋).
            if (burnt || (cell.fuel is not null && cell.fuel.Flammable && cell.fuelAmount <= 0f)) return 1;
            if (cityGround && grid.City.GroundAt(x, y) is var ground && ground != CityGround.Natural)
            {
                // 생성기 v6 — 주차장 칸 바닥은 잔디(주차장은 외곽선대로 깐 판 · ParkingLots가 그린다 · 칸 모양 흰 줄을 안 그린다). 풀 줄기는 GrassField가 계속 뺀다.
                if (ground == CityGround.Parking && grid.City.GeneratorVersion >= 6) return (byte)((int)CityGround.Lawn + 1);
                // 생성기 v8 — 도로 칸 바닥도 잔디(보도는 차도 옆 3m 띠 메시뿐 · 칸 모양 회색 네모를 안 남긴다 — 사람 확인 2026-12-19). 다리 칸은 위에서 강바닥으로 갔다.
                if (ground == CityGround.Sidewalk && grid.City.SidewalkMeters > 0f) return (byte)((int)CityGround.Lawn + 1);
                return ground == CityGround.Parking ? (byte)10 : (byte)((int)ground + 1);   // 주차장은 코드 10(7은 강바닥)
            }
            if (cell.fuel is null || !cell.fuel.Flammable) return 1;
            if (cell.fuel == simConfig.ForestFuel) return 9;
            return IsFarmland(cell.fuel) ? (byte)8 : (byte)0;
        }

        // 연료 이름은 읽을 때마다 문자열을 새로 만든다 — 칸마다 부르면 프레임이 무너진다(2026-12-15 9ms). 연료별로 한 번만.
        private readonly System.Collections.Generic.Dictionary<FuelType, bool> farmland = new();
        private bool IsFarmland(FuelType fuel)
        {
            if (!farmland.TryGetValue(fuel, out bool yes)) farmland[fuel] = yes = fuel.name.Contains("Farmland");
            return yes;
        }

        /// <summary>검사용 — 지형 텍스처에 올린 칸의 땅 종류.</summary>
        internal int GroundTypeAt(int x, int y) => groundTypes != null ? groundTypes[y * grid.Width + x] : -1;

        /// <summary>검사용 — 지형 텍스처에 이번에 찍은 칸 색.</summary>
        internal Color32 GroundTexel(int x, int y) => buffer != null ? buffer[y * grid.Width + x] : default;

        private readonly DayLook dayLook = new();
        internal DayLook Day => dayLook;

        /// <summary>성능 측정용 — 항목을 하나씩 끄고 프레임 비용을 잰다(B2 검사). 게임은 안 쓴다.</summary>
        [System.Flags]
        internal enum LookPart { None = 0, Grass = 1, Trees = 2, Water = 4, Post = 8, Shadows = 16, People = 32 }
        private LookPart hiddenParts;
        internal LookPart HiddenParts
        {
            get => hiddenParts;
            set
            {
                hiddenParts = value;
                trees.Enabled = (value & LookPart.Trees) == 0;
                cityStreets.TreesHidden = (value & LookPart.Trees) != 0;
                CityTrafficVisuals.WalkersHidden = (value & LookPart.People) != 0;
                dayLook.PostHidden = (value & LookPart.Post) != 0;
                dayLook.ShadowReach = (value & LookPart.Shadows) != 0 ? 0f : GraphicsLevel.For(quality).ShadowReach;
            }
        }

        private int quality = GraphicsLevel.Default;
        private float waterReflection = 1f;
        /// <summary>지금 물 반사 세기(0 끔 · 1 보통 · 1.7 강하게 — 품질 단계. 검사용).</summary>
        internal float WaterReflection => waterReflection;
        /// <summary>마지막 프레임에 경로 선을 그린 소방차 수(고른 소방차만 — 검사용).</summary>
        internal int DrawnOrderPaths { get; private set; }

        /// <summary>그래픽 품질(설정) — 값은 <see cref="GraphicsLevel"/>. 같은 값이면 아무것도 안 한다.</summary>
        public int Quality
        {
            get => quality;
            set
            {
                if (value == quality) return;
                quality = value;
                GraphicsLevel level = GraphicsLevel.For(value);
                GrassDistances = level.Grass;
                TreeModels.ImpostorDistance = level.TreeImpostor;
                trees.CastShadows = level.TreeShadows;
                cityStreets.TreeShadows = level.TreeShadows;
                buildingBoxes.DetailBudget = level.Buildings;
                fireLook.SetQuality(value);
                waterReflection = level.WaterReflections;
                grass.DensityScale = level.GrassDensity;
                MeshyLibrary.DetailPixels = level.ModelPixels;
                dayLook.Bloom = level.Bloom;
                dayLook.AmbientOcclusion = level.AmbientOcclusionOn;
                dayLook.AmbientOcclusionQuality = level.AmbientOcclusion;
                dayLook.ShadowReach = level.ShadowReach;
                dayLook.ShadowCascades = level.ShadowCascades;
                dayLook.ShadowResolution = level.ShadowResolution;
                dayLook.RenderScale = level.RenderScale;
                dayLook.Antialiasing = level.Antialiasing;
            }
        }

        /// <summary>맑은 낮 — 화면 세로 셀 수에서 카메라와 화면 가운데의 거리를 낸다.</summary>
        private void ApplyDayLook()
        {
            if (ViewCamera == null || simConfig == null) return;
            float focus = ViewZoomCells * simConfig.CellSizeMeters / (2f * Mathf.Tan(ViewCamera.fieldOfView * .5f * Mathf.Deg2Rad));
            dayLook.Apply(ViewCamera, transform, palette, focus, AnalysisMode, WinterBlend);
        }

        private void DrawRiver()
        {
            if (grid == null || simConfig == null || AnalysisMode || (hiddenParts & LookPart.Water) != 0) return;
            river.Ensure(grid, simConfig, palette, bakedExaggeration, SurfaceHeightAtGrid,
                         grid.City?.GeneratorVersion >= 2 ? cityStreets.Field : null);
            river.Draw(ViewCamera, gameObject.layer, transform, AnimationTime, WinterBlend, waterReflection);
        }
        internal CityTraffic CityTrafficVisuals { get; } = new();
        internal CityStreets CityStreetVisuals => cityStreets;
        /// <summary>마지막 프레임의 CPU 시간(ms) — 건물 그리기 · 도로와 교통 그리기(자체 검사 프레임 기록용).</summary>
        internal double BuildingDrawMs { get; private set; }
        internal double StreetDrawMs { get; private set; }
        private FireGrid trafficBoundGrid;

        private void DrawCityStreets(bool hasRect, int rx0, int ry0, int rx1, int ry1)
        {
            if (grid?.City == null || grid.City.GeneratorVersion < 2 || simConfig == null)
            {
                if (cityStreets.Built) cityStreets.Release();
                if (parkingLots.Built) parkingLots.Release();
                return;
            }
            if (AnalysisMode) return;
            cityStreets.Ensure(grid, simConfig, palette, bakedExaggeration, SurfaceHeightAtGrid);
            long streetStart = System.Diagnostics.Stopwatch.GetTimestamp();
            cityStreets.Draw(ViewCamera, gameObject.layer, transform, CityTrafficVisuals);
            parkingLots.Ensure(grid, simConfig, palette, bakedExaggeration, SurfaceHeightAtGrid);
            parkingLots.Draw(ViewCamera, gameObject.layer, transform, !ShowOverviewUnitIcons);
            if (!ReferenceEquals(trafficBoundGrid, grid))
            {
                trafficBoundGrid = grid;
                CityTrafficVisuals.Bind(grid, simConfig, simConfig.Seed);
            }
            RectInt view = hasRect && !ShowOverviewUnitIcons ? new RectInt(rx0, ry0, rx1 - rx0 + 1, ry1 - ry0 + 1) : default;
            CityTrafficVisuals.Step(AnimationDelta, view);
            if (view.width > 0) CityTrafficVisuals.Draw(ViewCamera, gameObject.layer, transform, SurfaceHeightAtGrid, palette);
            StreetDrawMs = (System.Diagnostics.Stopwatch.GetTimestamp() - streetStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        private void DrawVillageFacilities()
        {
            if (VillageFacilities == null) return;
            Vector3 At(VillageFacility facility) => FireCellSurface((Vector2)facility.Cell + Vector2.one * .5f);
            foreach (VillageFacility facility in VillageFacilities)
            {
                Color color = facility.Kind == VillageFacilityKind.Sprinkler ? palette.OrderMarkerColor : palette.WaterPointColor;
                villageFacilityModels.Draw(facility.Kind, At(facility), simConfig.CellSizeMeters, ViewCamera, gameObject.layer, color);
            }
            if (VillageFacilityPreview is VillageFacility preview)
            {
                Color color = VillageFacilityPreviewAllowed ? palette.OrderMarkerColor : palette.DangerZoneColor;
                villageFacilityModels.Draw(preview.Kind, At(preview), simConfig.CellSizeMeters, ViewCamera, gameObject.layer, color);
            }
        }

        private static Color32 ShadeTerrain(Color32 color, float light)
        {
            int brightest = Mathf.Max((int)color.r, Mathf.Max((int)color.g, color.b));
            if (brightest > 0) light = Mathf.Min(light, 255f / brightest);
            return new Color32((byte)Mathf.RoundToInt(color.r * light), (byte)Mathf.RoundToInt(color.g * light),
                (byte)Mathf.RoundToInt(color.b * light), color.a);
        }

        private void RebuildTerrainLight(float cellSize)
        {
            terrainLight ??= new float[grid.Width * grid.Height];
            if (terrainLight.Length != grid.Width * grid.Height) terrainLight = new float[grid.Width * grid.Height];
            TerrainShade shade = TerrainShadeFor(TerrainShadeLevel);
            float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
            if (shade.HeightGain > 0f)
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        float height = grid.GetCell(x, y).elevation;
                        lowest = Mathf.Min(lowest, height);
                        highest = Mathf.Max(highest, height);
                    }
            float heightMiddle = (lowest + highest) * .5f, heightHalf = Mathf.Max(1f, (highest - lowest) * .5f);
            for (int y = 0; y < grid.Height; y++)
            {
                int below = Mathf.Max(0, y - 1), above = Mathf.Min(grid.Height - 1, y + 1);
                for (int x = 0; x < grid.Width; x++)
                {
                    int left = Mathf.Max(0, x - 1), right = Mathf.Min(grid.Width - 1, x + 1);
                    float dx = (grid.GetCell(right, y).elevation - grid.GetCell(left, y).elevation) /
                        (Mathf.Max(1, right - left) * cellSize);
                    float dz = (grid.GetCell(x, above).elevation - grid.GetCell(x, below).elevation) /
                        (Mathf.Max(1, above - below) * cellSize);
                    Vector3 normal = new Vector3(-dx, 1f, -dz).normalized;
                    float illumination = 1f + shade.Strength * (Vector3.Dot(normal, shade.Sun) - shade.Sun.y);
                    if (shade.HeightGain > 0f)
                        illumination *= 1f + shade.HeightGain * Mathf.Clamp((grid.GetCell(x, y).elevation - heightMiddle) / heightHalf, -1f, 1f);
                    terrainLight[y * grid.Width + x] = Mathf.Clamp(illumination, shade.Minimum, shade.Maximum);
                }
            }
        }

        /// <summary>
        /// 셀 하나의 표시색. 연소 셀은 <b>지금 강도 등급</b>에 맞는 색이고 나머지는 팔레트 그대로다.
        /// 등급은 <see cref="SimConfig.GradeOf"/>에 물로 낮춘 강도를 넣어 읽는다 — 렌더러가 따로 판정하는 등급은 없다.
        /// 연소 셀만 강도를 계산하므로(4만 칸 전부가 아니라) 비용은 불 크기에 비례한다.
        /// </summary>
        private Color32 CellColor(in Cell cell)
        {
            if (cell.state == CellState.Burning && simConfig != null)
                return palette.ColorFor(cell, simConfig.GradeOf(grid.CurrentIntensity(cell)));

            return palette.ColorFor(cell);
        }

        /// <summary>
        /// 이 칸의 증기 농도(0 = 없음 ~ 1 = 방금 물을 맞음). 프레임 사이에 cell.suppression이 올랐으면 새로 채우고
        /// 아니면 실시간으로 줄인다. 모든 칸에서 불러야 한다 — 일부만 부르면 안 부른 동안 오른 물이 나중에 한꺼번에
        /// 증기로 보인다.
        /// </summary>
        private float SteamAmount(int index, in Cell cell)
        {
            float water = cell.suppression;
            if (water > steamSeenWater[index]) steamLeft[index] = palette.SteamSeconds;
            steamSeenWater[index] = water;

            float left = steamLeft[index];
            if (left <= 0f) return 0f;

            steamLeft[index] = left - steamDt;
            return left / palette.SteamSeconds;
        }

        /// <summary>
        /// 설계도 뷰. 지형은 형태만 남기고(단색 + 등고선), 그 위에 선택한 데이터 레이어를 얹는다.
        /// 불과 유닛은 배경 쪽으로 눌러서 데이터가 읽히게 한다.
        /// </summary>
        private void DrawBlueprintBase()
        {
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    Color32 color = LayerFill(cell);
                    int index = y * grid.Width + x;
                    float steam = SteamAmount(index, cell);

                    if (contourMask != null && contourMask[index])
                        color = palette.BlueprintContourColor;
                    if (grid.IsLinearFeature(x, y)) color = palette.BlueprintLinearFeatureColor;

                    // 불은 항상 보이되 채도를 낮춘다. 증기는 그 위에 얹어 분석 모드에서도 읽힌다.
                    if (cell.state != CellState.Unburnt)
                    {
                        color = palette.Fade(CellColor(cell));
                        if (steam > 0f) color = palette.BlendSteam(color, steam);
                    }

                    buffer[index] = color;
                }
            }
        }

        /// <summary>레이어별 바탕색. 바람 레이어는 흐름선을 위에 그리므로 지형만 깐다.</summary>
        private Color32 LayerFill(in Cell cell)
        {
            switch (Layer)
            {
                case AnalysisLayer.FuelType:
                    return palette.DebugColorFor(cell.fuel);

                case AnalysisLayer.FireIntensity:
                    // 실제 Byram 강도(kW/m)를 등급 경계로 정규화해 히트맵에 태운다.
                    if (cell.state != CellState.Igniting && cell.state != CellState.Burning)
                        return palette.BlueprintTerrainColor;
                    if (grid == null || simConfig == null) return palette.BlueprintTerrainColor;

                    float intensity = grid.CurrentIntensity(cell);
                    return palette.IntensityColor(intensity / intensityColorReference);

                default:
                    return palette.BlueprintTerrainColor;
            }
        }

        /// <summary>
        /// 표시 과장이 바뀌었으면 지형 메시와 나무 높이를 다시 맞춘다.
        /// 하나라도 빠뜨리면 클릭 좌표가 어긋난다 — 광선은 새 표면을,
        /// 메시는 옛 표면을 쓰게 되기 때문이다.
        /// </summary>
        public bool RefreshExaggerationIfChanged()
        {
            if (grid == null || Mathf.Approximately(bakedExaggeration, Exaggeration)) return false;

            RebuildDisplaySurface(simConfig.CellSizeMeters);
            return true;
        }

        public void RebuildTerrain()
        {
            if (grid == null) return;

            deferredTerrainStage = 0;   // 나눠 하던 것이 있으면 이 한 번이 대신한다
            RebuildContourMask();
            float cellSize = simConfig != null ? simConfig.CellSizeMeters : 20f;
            RebuildTerrainLight(cellSize);
            RebuildDisplaySurface(cellSize);
        }

        /// <summary>
        /// 나눠 하는 지형 재구성의 남은 단계(0 = 없음 · 1 = 등고선과 지형 빛 · 2 = 표시 표면). 정산 직후 다음 불을 세울 때 지형 재구성
        /// (19~25ms — 2026-12-11 측정)이 정산 프레임에 몰리지 않게 다음 프레임부터 한 단계씩 한다(2026-12-11 사용자 결정 · M3 정리 판단 목록 4).
        /// 렌더 전용이라 시뮬 결과와 무관하다. 재구성이 읽는 것은 고도뿐이고(등고선 · 지형 빛 · 표시 메시) 판 사이에 고도는 안 바뀌므로 미루는 1~2프레임 동안 화면도 같다.
        /// </summary>
        private int deferredTerrainStage;

        public bool TerrainRebuildPending => deferredTerrainStage != 0;

        /// <summary>지형 재구성을 다음 프레임부터 나눠 하도록 예약한다(<see cref="StepDeferredTerrainRebuild"/>).</summary>
        public void RequestTerrainRebuildOverFrames()
        {
            if (grid != null) deferredTerrainStage = 1;
        }

        /// <summary>예약된 지형 재구성을 한 단계 한다 — 러너가 프레임마다 틱보다 먼저 부른다.</summary>
        public void StepDeferredTerrainRebuild()
        {
            if (deferredTerrainStage == 0 || grid == null) return;
            float cellSize = simConfig != null ? simConfig.CellSizeMeters : 20f;
            if (deferredTerrainStage == 1)
            {
                RebuildContourMask();
                RebuildTerrainLight(cellSize);
                deferredTerrainStage = 2;
            }
            else
            {
                deferredTerrainStage = 0;
                RebuildDisplaySurface(cellSize);
            }
        }

        private void RebuildDisplaySurface(float cellSize)
        {
            var meshFilter = GetComponent<MeshFilter>();
            if (meshFilter == null)
            {
                Debug.LogError("[FireGridRenderer] MeshFilter가 없다. 지형을 만들 수 없다.", this);
                return;
            }

            if (terrainMesh == null)
            {
                terrainMesh = new Mesh { name = "FireTerrainMesh" };
                meshFilter.sharedMesh = terrainMesh;
            }

            bakedExaggeration = Exaggeration;
            CityLayout.RailStation tunnel = grid.City?.RailFreightStation;
            terrainVertices = TerrainMesh.Rebuild(terrainMesh, grid, cellSize, bakedExaggeration, tunnel != null ? new[] { tunnel.Trench } : null);
            minSurfaceY = terrainMesh.bounds.min.y;
            maxSurfaceY = terrainMesh.bounds.max.y;
            meshFilter.sharedMesh = terrainMesh;
            // 같은 프레임에 그릴 나무 행렬과 청크 경계는 새 메시 표면을 사용한다.
            // 유닛, 기지, 오버레이는 Refresh에서 이 표면을 직접 샘플링한다.
            trees.OnTerrainRebuilt(bakedExaggeration);

            int triangleCount = terrainMesh.triangles.Length / 3;
            if (triangleCount == 0)
                Debug.LogError("[지형] 삼각형이 0개다. 인덱스 버퍼가 만들어지지 않았다 — " +
                               "정점만 있으면 bounds는 정상이어도 화면에는 아무것도 안 나온다.", this);

            float min = float.MaxValue, max = float.MinValue;
            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    float elevation = grid.GetCell(x, y).elevation;
                    if (elevation < min) min = elevation;
                    if (elevation > max) max = elevation;
                }
            }

            Debug.Log($"[지형] 메시 재생성 — 정점 {terrainMesh.vertexCount}, " +
                      $"삼각형 {triangleCount}, 인덱스포맷 {terrainMesh.indexFormat}, " +
                      $"고도 {min:F0}~{max:F0}m (기복 {max - min:F0}m, 표시 과장 " +
                      $"{bakedExaggeration:F1}배), 셀 {cellSize}m");
        }

        /// <summary>등고선 마스크만 다시 굽는다. 메시 재생성보다 훨씬 싸다.</summary>
        private void RebuildContourMask()
        {
            if (grid == null || palette == null) return;

            bakedContourInterval = palette.ContourIntervalMeters;

            contourMask = new bool[grid.Width * grid.Height];
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    contourMask[y * grid.Width + x] = IsContour(x, y);
        }

        /// <summary>등고선 간격을 한 단계 옮긴다. 다음 Refresh에서 마스크가 다시 구워진다.</summary>
        public float StepContourInterval(float direction) =>
            palette != null ? palette.StepContourInterval(direction) : 0f;

        /// <summary>고도 밴드가 이웃과 다르면 등고선.</summary>
        private bool IsContour(int x, int y)
        {
            int band = ElevationBand(grid.GetCell(x, y).elevation);
            if (x + 1 < grid.Width && ElevationBand(grid.GetCell(x + 1, y).elevation) != band) return true;
            if (y + 1 < grid.Height && ElevationBand(grid.GetCell(x, y + 1).elevation) != band) return true;
            return false;
        }

        private int ElevationBand(float elevation) =>
            Mathf.FloorToInt(elevation / bakedContourInterval);

        private static float FuelIntensity(in Cell cell) => cell.fuel != null ? cell.fuel.Intensity : 0f;

        private static float BurnProgress(in Cell cell) =>
            cell.fuel != null ? 1f - Mathf.Clamp01(cell.burnTimer / cell.fuel.BurnSeconds) : 0f;

        /// <summary>
        /// 일기예보 풍향도풍 흐름선. 씨앗을 격자로 뿌리고 풍향을 따라 적분하되,
        /// 진행할수록 각도를 조금씩 틀어 끝이 소용돌이처럼 말리게 한다.
        /// 씨앗 위치를 시간에 따라 풍향으로 밀어 흐르는 것처럼 보이게 한다.
        /// </summary>
        private void DrawWindStreamlines()
        {
            Vector2 wind = simConfig.WindDirection;
            float baseAngle = Mathf.Atan2(wind.y, wind.x);
            Color32 color = palette.WindColorForSpeed(simConfig.WindSpeed);

            int spacing = Mathf.Max(4, windSeedSpacingCells);
            float phase = AnimationTime * windFlowSpeed;

            for (int seedY = 0; seedY < grid.Height; seedY += spacing)
            {
                for (int seedX = 0; seedX < grid.Width; seedX += spacing)
                {
                    // 씨앗마다 위상과 말림 방향을 달리해야 줄이 맞춰 서지 않는다.
                    float hash = Hash01(seedX, seedY);
                    float travel = Mathf.Repeat(phase + hash * spacing, spacing);
                    Vector2 start = new Vector2(seedX, seedY) + wind * travel;
                    float curlSign = hash > 0.5f ? 1f : -1f;

                    DrawStreamline(start, baseAngle, curlSign, color);
                }
            }
        }

        private void DrawStreamline(Vector2 start, float baseAngle, float curlSign, Color32 color)
        {
            Vector2 point = start;
            int steps = Mathf.Max(2, windLineSteps);

            for (int i = 0; i < steps; i++)
            {
                // 말림은 뒤로 갈수록 급해진다(t²). 앞부분은 거의 직선이라 풍향이 읽힌다.
                float t = i / (float)steps;
                float angle = baseAngle + curlSign * windCurlStrength * t * t;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));

                Vector2 next = point + direction * windStepCells;
                DrawLine(point, next, color);
                point = next;
            }
        }

        /// <summary>목표 후보 수집용 버퍼. 매 프레임 새로 할당하지 않는다.</summary>
        private readonly List<Vector2Int> targetCandidateBuffer = new();

        private void DrawLine(Vector2 from, Vector2 to, Color32 color)
        {
            int steps = Mathf.CeilToInt(Vector2.Distance(from, to)) + 1;
            for (int i = 0; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, i / (float)steps);
                SetPixel(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), color);
            }
        }

        private static float Hash01(int x, int y)
        {
            int hash = x * 73856093 ^ y * 19349663;
            return Mathf.Abs(hash % 1000) / 1000f;
        }

        /// <summary>유닛을 붙인다. 없으면 격자만 그린다.</summary>
        public void BindUnits(UnitManager unitManager)
        {
            units = unitManager;
            UpdateStationTreeClearings();

            // 소방서 마커 자리에는 나무를 안 세운다. 마커(흰 판)를 그리는 사각형과
            // 같은 크기를 넘긴다 — 크기를 아는 곳은 여기 하나다.
            if (units?.Station != null)
            {
                Vector2Int cell = units.Station.Cell;
                int half = StationSquareCells / 2;
                trees.SetClearing(cell.x - half, cell.y - half, cell.x + half, cell.y + half);
            }
        }

        private void UpdateStationTreeClearings()
        {
            var cells = new List<Vector2Int>();
            if (units != null)
            {
                foreach (var site in garageSites ?? units.Stations)
                {
                    if (site == null) continue;
                    if (site.HasGarageFootprint)
                        foreach (Vector2Int cell in site.GarageFootprint.allPositionsWithin) cells.Add(cell);
                    if (site.NeedsConnector) cells.AddRange(site.AccessPath);
                }
            }
            if (garageSites != null && airSites != null)
                foreach (var site in airSites)
                    foreach (Vector2Int cell in site.AirFootprint.allPositionsWithin) cells.Add(cell);
            trees.SetGarageClearings(cells);
        }

        private void DrawStationOutline(Bushfire.Game.FireStation station)
        {
            overlayLines.Layer(OverlayLines.LayerStation);
            overlayLines.AddRectOutline(Tint(palette.FireStationOutlineColor), station.SiteBounds);
            StationOutlineAudit?.Add(station);
        }

        /// <summary>진단용 — 텍스처 버퍼에 마지막으로 찍힌 셀 색. <see cref="Refresh"/> 뒤에 읽는다.</summary>
        public Color32 PixelAt(int x, int y) =>
            buffer != null && grid != null && x >= 0 && y >= 0 && x < grid.Width && y < grid.Height
                ? buffer[y * grid.Width + x] : default;

        /// <summary>
        /// 소방서 마커 사각의 한 변(셀). 흰 판 채움 · 나무 비우기 · 진단이 전부 이 값을 읽는다.
        /// 급수점 사각(waterPointMarkerSize)보다 두 칸 크다 — 「출동 기점이라 한눈에 보여야 한다」.
        /// </summary>
        public int StationSquareCells => waterPointMarkerSize + 2;

        /// <summary>살수 조준처럼 선택 여부와 무관하게 위험 구역을 띄워야 할 때.</summary>
        public bool ForceDangerZone { get; set; }

        /// <summary>방화선 드래그 미리보기 경로. 없으면 null.</summary>
        public IReadOnlyList<Vector2Int> FirebreakPreview { get; set; }
        public IReadOnlyList<Vector2Int> PrescribedBurnPreview { get; set; }
        public (Vector2Int Cell, int Radius)? PrescribedBurnCursor { get; set; }
        public RectInt? PrescribedBurnRange { get; set; }
        public bool PrescribedBurnRemoving { get; set; }

        /// <summary>미리보기 선의 양 끝이 도로·하천에 걸렸는지. 색으로 알린다.</summary>
        public bool FirebreakPreviewAnchored { get; set; }

        /// <summary>SEAT 지연제 살포 드래그 미리보기. 방화선과 색이 달라야 헷갈리지 않는다.</summary>
        public IReadOnlyList<Vector2Int> RetardantPreview { get; set; }

        /// <summary>N분 뒤 불이 도달할 것으로 보이는 선. 점선으로 그린다.</summary>
        public IReadOnlyList<Vector2Int> PredictedFrontCells { get; set; }

        // ── 오버레이 ────────────────────────────────────────────────
        // 격자를 다 찍은 뒤 그 위에 덮어쓴다. 유닛은 GameObject가 아니라
        // 같은 텍스처의 픽셀이라 드로우콜이 늘지 않는다.
        private void DrawUnitOverlay()
        {
            if (units == null) return;

            // 위험 구역은 유닛을 고른 순간이나 살수를 조준할 때만 보여준다.
            // 항상 켜두면 화면이 붉게 뒤덮여 정보가 못 된다.
            if (units.Selected.Count > 0 || ForceDangerZone) DrawDangerZone();

            // 물 공급원(2026-12-14) — 소화전은 평소 작은 파란 점. 물을 싣는 장비를 고르면 그 장비 반경 안의 공급원만 한 단계 크게,
            // 가장 가까운 하나에 진한 테두리(규칙은 WaterSourceMarks). 전에는 소방차를 고르면 지도의 소화전 전부가 커졌다.
            // 2026-12-14 두 번째 정리 — 소화전은 평소 안 보이고, 고른 장비 · 물 부족 장비를 위한 작은 점은 게임 러너가 화면 픽셀로 그린다
            // (LastWaterSourceMarks). 바닥에는 들판의 급수 지점 · 마을 물탱크만 원래 크기로 칠한다(지도 지형지물).
            WaterSourceMarks.Collect(units, grid, simConfig, LowWaterTrucks, waterSourceMarks);
            if (HoverBuilding is { State: not BuildingState.Collapsed } hover)
            {
                RectInt f = hover.Footprint;
                overlayLines.Layer(OverlayLines.LayerOrder);
                overlayLines.Width(simConfig.OverlayLineWidthPixels * 1.5f);
                if (!hover.IsMultiPart)
                    overlayLines.AddRectOutline(palette.BuildingHoverOutlineColor, new Rect(f.xMin - .15f, f.yMin - .15f, f.width + .3f, f.height + .3f));
                else
                    // 큰 건물(v5) — 외곽선 하나: 칸의 변 중 바깥이 이 건물이 아닌 변만 잇는다(사각형 사이 안쪽 선은 안 그린다).
                    foreach (RectInt part in hover.Parts)
                        foreach (Vector2Int c in part.allPositionsWithin)
                        {
                            if (!hover.Covers(c.x, c.y - 1)) overlayLines.AddSegment(palette.BuildingHoverOutlineColor, new Vector2(c.x, c.y), new Vector2(c.x + 1, c.y));
                            if (!hover.Covers(c.x, c.y + 1)) overlayLines.AddSegment(palette.BuildingHoverOutlineColor, new Vector2(c.x, c.y + 1), new Vector2(c.x + 1, c.y + 1));
                            if (!hover.Covers(c.x - 1, c.y)) overlayLines.AddSegment(palette.BuildingHoverOutlineColor, new Vector2(c.x, c.y), new Vector2(c.x, c.y + 1));
                            if (!hover.Covers(c.x + 1, c.y)) overlayLines.AddSegment(palette.BuildingHoverOutlineColor, new Vector2(c.x + 1, c.y), new Vector2(c.x + 1, c.y + 1));
                        }
                overlayLines.WidthDefault();
            }
            Color32 waterColor = Tint(palette.WaterPointColor);
            foreach (WaterPoint point in units.WaterPoints)
                if (!point.IsHydrant) FillSquare(point.Cell, waterPointMarkerSize, waterColor);

            if (units.Station != null && grid.City is { GeneratorVersion: >= 2 } hqCity && hqCity.HeadquartersLot.width > 0)
            {
                // 도시 v2(2026-12-14) — 본부는 길가 대지의 건물 모델(station_hq)이다. 옛 흰 판(7×7)은 「본부 근처만 회색」을 다시 만들므로
                // 칠하지 않고, 본부 칸과 대지를 감싸는 테두리만 그린다.
                RectInt lot = hqCity.HeadquartersLot;
                Vector2Int hq = units.Station.Cell;
                float x0 = Mathf.Min(lot.xMin, hq.x), y0 = Mathf.Min(lot.yMin, hq.y), x1 = Mathf.Max(lot.xMax, hq.x + 1), y1 = Mathf.Max(lot.yMax, hq.y + 1);
                overlayLines.Layer(OverlayLines.LayerStation);
                overlayLines.AddRectOutline(Tint(palette.FireStationOutlineColor), new Rect(x0 - .1f, y0 - .1f, x1 - x0 + .2f, y1 - y0 + .2f));
            }
            else if (units.Station != null)
            {
                // 채움은 면이라 텍스처가 맞다. 테두리만 리본으로 뺀다.
                //
                // <b>미착화 셀만 덮는다.</b> 소방서는 도로 셀 하나(FireStation.Cell)이고
                // 이 사각의 나머지 48셀은 원래 연료 그대로라 탄다. 전에는 상태와
                // 무관하게 덮어써서 「소방서 옆이 타는데 화면에서는 흰색 그대로」였다 —
                // 연소·소진·진화 색이 마커 밑으로 사라졌다. 마커는 마커이고 불은
                // 불이라, 셀이 미착화가 아니면 바닥색(DrawNormalBase)을 그대로 둔다.
                // 나무도 같은 자리에서 안 세운다(BindUnits → TreeScatter.SetClearing).
                FillSquareUnburnt(units.Station.Cell, StationSquareCells, Tint(palette.FireStationColor));

                // 테두리는 소방서 자기 색이다. 소방차 색(FireTruckColor)을 빌려 쓰던 것을
                // 뗐다 — 산호가 되자 소방서가 소방차와 같은 두 색 조합이 되어 육안에서
                // 못 알아봤다. 한 팔레트 항목을 두 뜻에 쓰는 자리 목록은 CLAUDE.md에.
                overlayLines.Layer(OverlayLines.LayerStation);
                overlayLines.AddSquareOutline(Tint(palette.FireStationOutlineColor),
                                              units.Station.Cell, StationSquareCells + 2);
            }
            overlayLines.Layer(OverlayLines.LayerStation);
            foreach (var station in garageSites ?? units.Stations)
                if (station != null && station.NeedsConnector)
                    overlayLines.AddGarageConnector(instancedMaterial, station, GarageConnectorWidthCells);

            foreach (var station in garageSites ?? garagePreviews ?? units.Stations)
            {
                if (station == null || !(station.HasGarageFootprint || station.IsAirStation) ||
                    (garageSites != null && stationOwner.GarageIndexAt(station.Cell) == 0)) continue;
                DrawStationOutline(station);
            }
            if (garageSites != null && airSites != null)
                foreach (var site in airSites)
                    if (stationOwner.OwnsAirStation(site.AirStationId))
                        DrawStationOutline(site);

            // 계획된 방화선 경로를 먼저 깔아 유닛이 그 위에 오게 한다.
            overlayLines.Layer(OverlayLines.LayerPlan);

            foreach (CrewSquad crew in units.Crews)
            {
                if (crew.HasPrescribedBurnPlan)
                    DrawPrescribedBurnPlan(crew.PlannedCells, crew.PlanIndex, crew.PrescribedBurnWorkCell);
                else
                    overlayLines.AddCellPath(palette.FirebreakPlanColor, crew.PlannedCells, crew.PlanIndex);
            }
            DrawPrescribedBurnToolPreview();
            if (VillageFacilityPreview is VillageFacility facility)
                DrawVillageFacilityPreview(facility);

            foreach (Bulldozer dozer in units.Dozers)
                overlayLines.AddCellPath(palette.FirebreakPlanColor,
                                         dozer.PlannedCells, dozer.PlanIndex);

            // SEAT가 아직 안 뿌린 구간. 어디까지 그을 수 있는지가 곧 적재량이라
            // 남은 계획이 보여야 판단이 선다.
            overlayLines.Layer(OverlayLines.LayerAerialPlan);

            foreach (Aircraft craft in units.Aircraft)
                overlayLines.AddCellPath(palette.Fade(palette.RetardantColor),
                                         craft.PlannedLine, craft.PlanIndex);

            // 예상 도달선을 먼저 깔아 미리보기가 그 위에 오게 한다.
            if (PredictedFrontCells != null)
            {
                // 점선으로 그린다. 실선으로 그리면 방화선과 헷갈린다.
                // 바람 색(강풍)은 거의 검정이라 지형 위에서 안 읽혀 명령 표식 색을 쓴다.
                //
                // 예전에는 셀 두 칸 찍고 한 칸 비웠다. 그러면 마디가 40m로 고정이라
                // 확대할수록 길어진다. 지금은 호 길이로 끊고 그 길이가 화면 px에서
                // 나오므로 어느 확대도에서도 같은 마디로 보인다.
                overlayLines.Layer(OverlayLines.LayerPredicted);
                overlayLines.AddCellPath(palette.OrderMarkerColor, PredictedFrontCells, 0,
                                         dashed: true);
            }

            overlayLines.Layer(OverlayLines.LayerRetardantPreview);
            overlayLines.AddCellPath(palette.RetardantColor, RetardantPreview, 0);

            if (FirebreakPreview != null)
            {
                // 앵커가 걸리면 계획 색, 아니면 위험 구역 색으로 경고한다.
                // 금지가 아니라 경고이므로 그릴 수는 있다.
                Color32 previewColor = FirebreakPreviewAnchored
                    ? palette.FirebreakPlanColor
                    : palette.DangerZoneColor;

                overlayLines.Layer(OverlayLines.LayerFirebreakPreview);
                overlayLines.AddCellPath(previewColor, FirebreakPreview, 0);
            }

            // 소방차마다 <b>남은</b> 이동 경로. PathIndex부터다.
            //
            // 0부터 그리면 이미 지나온 구간까지 그려지고, 특히 첫 조각이
            // "현재 위치 → 출발 셀"이라 도로를 무시하는 직선이 하나 생긴다.
            overlayLines.Layer(OverlayLines.LayerPath);
            DrawnOrderPaths = 0;

            // 도시 다듬기(2026-12-16) — 경로 선은 <b>고른 장비</b>의 것만 보인다(고르지 않은 장비의 선은 숨긴다). 이동은 파랑, 불 끄러 가는 출동은 주황.
            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.IsStored || !units.IsSelected(truck)) continue;
                Color32 pathColor = OrderPathColor(truck);
                DrawnOrderPaths++;
                var exit = truck.PendingGarageExit;
                Vector2 head = unitModels.InterpolatedPosition(truck);   // 그려진 차에서 시작(틱 사이 보간 · 2026-12-14)
                if (exit != null)
                {
                    overlayLines.AddCellPath(pathColor, exit, truck.GarageExitIndex, head: head);
                    head = (Vector2)exit[exit.Count - 1] + Vector2.one * 0.5f;
                }
                overlayLines.AddCellPath(pathColor, truck.Path, truck.PathIndex,
                                         head: head, lane: true);
            }

            // 소방차에서 지금 물을 대는 셀까지 물줄기 한 줄.
            //
            // <b>「물이 나가는지 화면에서 알 수 없다」 하나만 푼다.</b>
            // 예방 살수·화선 유지·잔불정리를 색으로 <b>안 가른다</b> —
            // 색을 늘리면 이 게임의 표시 규칙과 충돌한다:
            //   점선 = 예측(예상 도달선 하나뿐) · 흐림 = 아직 안 일어난 계획
            // 물줄기는 <b>지금 일어나는 일</b>이라 실선이고 안 흐리게 한다.
            //
            // <b>직선이다.</b> 기존 표시가 전부 지형에 붙는 평면 리본이고
            // 층을 높이로 쓰는 구조라(LayerStep 0.1m), 공중 포물선은
            // 새 표현 언어가 된다.
            //
            // 색은 <c>WaterPointColor</c>를 그대로 쓴다 — 급수점이 이미 그 색이라
            // 「물」이라는 뜻이 화면에서 이어지고, 팔레트 항목이 안 는다.
            // <c>Tint</c>를 안 씌우는 것은 이웃 오버레이(경로·선택 원·계획)와
            // 같게 맞춘 것이다. 분석 뷰에서 흐려지는 것은 소방서 사각뿐이다.
            //
            // 조건은 <c>Activity == Suppressing</c> 하나다. 탱크가 빈 채로 이
            // 상태에 머무는 창은 한 틱(0.1시뮬초)뿐이고 — 같은 틱에
            // <c>BeginAutoRefill</c>이 걸린다 — 화면에 안 보인다.
            overlayLines.Layer(OverlayLines.LayerSpray);

            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.Activity != TruckActivity.Suppressing) continue;
                if (truck is LadderTruck) continue;   // 사다리차 물줄기는 사다리 끝에서 나간다(WaterLook) — 차체에서 땅으로 긋는 이 선은 안 맞는다

                Vector2Int wet = truck.OrderTarget;
                overlayLines.AddSegment(palette.WaterPointColor, truck.Position,
                                        new Vector2(wet.x + 0.5f, wet.y + 0.5f));
            }

            // (2026-12-16 도시 다듬기: 장비 밑 검은 고리는 없앴다 — 장비는 이름표 · 선택 표시로 찾는다. 아래 설명은 옛 고리의 이력이다.)
            // 소방차 밑그림자. <b>선택과 무관하게 전부에게</b> 깔린다 —
            // 「어디 있는지 못 찾겠다」를 푸는 것이 목적이라, 이미 고른 차에만
            // 붙이면 아무것도 안 푼다.
            //
            // <b>채운 타원이 아니라 고리다.</b> OverlayLines에 채우는 모양이
            // 없고, 굵은 선으로 흉내 내면 <b>같은 높이의 사각형들이 겹쳐
            // z-파이팅이 난다</b>(GroundBias 하나에 층 하나라 높이가 상수다).
            // 진짜 채움이 필요하면 AddDisc를 새로 만들고 Probe Meshes에 한 줄
            // 더해야 한다 — 지금은 모양을 안 늘린다.
            //
            // 반지름은 소방차를 <b>겨우 감싸는 크기</b>다. 표시 치수가
            // 8.5 × 1.5 = 12.75m이므로 외접 반지름이 6.4m이고, 0.35셀 = 7m다.
            // 월드 크기라 확대도가 바뀌어도 차와의 비가 안 변한다.
            //
            // <b>중심은 차가 실제로 그려진 자리다</b>(UnitModels.GroundMarkerCell). 소방차 메시는
            // 도로 위에서 진행 방향 왼쪽 차선으로 0.25셀 = 5m 밀려 그려지는데
            // (RoadLanes, 렌더 전용), 고리를 시뮬 좌표 unit.Position에 두면 그 5m가
            // 그대로 어긋난다 — 실측(Probe Unit Visibility §4b) 최대 확대에서 45px,
            // 반지름 63px의 71%라 앞·뒤 범퍼가 둘 다 고리 밖으로 나갔다.
            // 경로선을 차와 같은 함수로 밀어 놓고 고리만 시뮬 좌표에 두는 것은
            // 같은 규칙을 반만 지킨 것이다. 밑그림자도 경로선과 같은 렌더 전용
            // 「차가 어디 있나」 표시이므로 같은 자리에 놓는다.
            //
            // 지붕이 바닥보다 화면 위로 1m쯤 밀려 보이는 것(기울기 75도 투영)은
            // 안 맞춘다 — 밑그림자의 뜻이 「지면 어디」이고 바닥은 정확히 이 자리다.
            // 밀림 양도 화면 자리마다 달라(7~24px) 한 값으로 맞출 수 없다.
            overlayLines.Layer(OverlayLines.LayerUnitShadow);

            // 선택된 소방차에서 목표 셀까지 선을 긋는다. 어디를 무는지 한눈에 보인다.
            // 후보 전체를 칠하는 것은 화선을 통째로 덮어 지저분하므로 기본은 끈다.
            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.IsStored || !units.IsSelected(truck) || simConfig == null || grid == null)
                    continue;

                if (showTargetCandidates)
                {
                    grid.CollectTargetCandidates(
                        truck.Position,
                        simConfig.SprayRangeCells * simConfig.ChaseRangeMultiplier,
                        truck.CommandAnchor, simConfig.RedeployRangeCells,
                        targetCandidateBuffer);

                    Color32 faded = palette.Fade(palette.OrderMarkerColor);
                    foreach (Vector2Int cell in targetCandidateBuffer) SetCell(cell, faded);
                }

                // 목표까지 직선을 긋던 것을 없앴다.
                //
                // 도로를 따라가는 경로선이 이미 같은 곳을 가리키는데, 직선은 그 위를
                // 가로질러 두 개의 다른 답처럼 보였다. 남는 정보는 없다 —
                // 경로선의 끝이 곧 목표다.
            }

            DrawOrderSpots();

            DrawnSelectionRings = 0;
            foreach (Unit unit in units.Units)
            {
                if (unit is FireTruck { IsStored: true }) continue;
                if (unit.HasOrderTarget && !unit.Lost && units.IsSelected(unit) && unit is not FireTruck { ShownOrderSpot: not null })
                {
                    // 고른 장비만 목적지 표시 · 경로 선(트럭이 아니면 직선)을 보인다 — 이동 파랑 · 출동 주황.
                    Color32 orderColor = OrderPathColor(unit);
                    overlayLines.Layer(OverlayLines.LayerOrder);
                    overlayLines.AddSquareOutline(orderColor, unit.OrderTarget, 3);
                    if (unit is not FireTruck)
                    {
                        overlayLines.Layer(OverlayLines.LayerPath);
                        overlayLines.AddSegment(orderColor, unit.Position, new Vector2(unit.OrderTarget.x + .5f, unit.OrderTarget.y + .5f));
                    }
                }

                // 선택된 유닛 주위의 원. 지금은 "선택됨"만 뜻하는 작은 원이다.
                //
                // 예전에는 여기서 작업 범위(소방차 살수 사거리 10셀 등)를 그렸다.
                // 그건 지름 400m라 일반 줌에서 450px — 화면 절반을 덮었다.
                // 무엇을 뜻하는지 정해지면 SelectionRingRadiusCells 한 곳만 고치면 된다.
                // 선택 원. 텍스처에 그리면 셀 하나가 텍셀 하나라 굵기가 20m로 고정된다.
                if (units.IsSelected(unit) && simConfig != null)
                {
                    // 선택 원의 중심도 차가 그려진 자리다(UnitModels.GroundMarkerCell) — 「이걸
                    // 골랐다」는 화면의 차를 두르는 표시라 밑그림자와 같은 규칙이다.
                    // 반지름 1.5셀 = 30m에 차선 5m면 17%라 눈에 띈다.
                    //
                    // <b>사거리 원(아래)만 unit.Position이다.</b> 뜻이 「시뮬 좌표에서
                    // 닿는 거리」라서다 — 살수 판정은 unit.Position에서 재므로 원도 거기
                    // 있어야 맞고, 반지름 10셀 = 200m에 5m는 2.5%라 안 보인다.
                    // 「셋 다 밀어야 하는 것 아닌가」로 오기 전에 이 줄을 볼 것.
                    overlayLines.Layer(OverlayLines.LayerSelection);
                    float deckHeight = unit is Aircraft craft && UnitModels.ParkedAtPad(craft)
                        ? UnitModels.AirDeckRange(craft.HomeStation, SurfaceHeightAtGrid).high
                        : float.NegativeInfinity;
                    // 모델 가까이 볼 때는 장비 크기에 맞춘 원(2026-12-15), 먼 줌 아이콘 화면은 전처럼 SelectionRingRadiusCells.
                    // 바닥의 파란 원은 가늘게(2026-12-16 · B2보다 얇게) — 선택은 이름표가 알리고 원은 자리만 보인다.
                    overlayLines.Width(simConfig.OverlayLineWidthPixels * SelectionRingWidthFraction);
                    overlayLines.AddRing(palette.RangeRingColor, unitModels.GroundMarkerCell(unit),
                                         ShowOverviewUnitIcons ? simConfig.SelectionRingRadiusCells : FittedRingCells(unit), deckHeight);
                    overlayLines.WidthDefault();
                    DrawnSelectionRings++;

                    // 살수 사거리 원. <b>고른 소방차에만</b> 뜬다.
                    //
                    // 예전에 이 자리에서 사거리를 그리다 없앴다 — 반지름 10셀은
                    // 지름 400m라 일반 줌에서 450px, 화면 세로의 42%다. 유닛
                    // 전부에게 그리면 화면이 원으로 덮인다. 「선택했을 때만」이
                    // 그것을 1~3개로 줄인다.
                    //
                    // <b>연하게 = 가늘게다.</b> 흐림은 「계획」, 알파는 아예 안
                    // 듣는다 — 근거는 OverlayLines.For 주석에 있다. 굵기는
                    // 여태 아무 뜻도 안 쓰던 축이라 충돌할 것이 없다.
                    //
                    // 그래서 <b>굵기가 두 원을 가른다</b> — 선택 원 3px(굵다 =
                    // 「이걸 고름」), 사거리 원 1.5px(가늘다 = 「닿는 데까지」).
                    // 색은 둘 다 RangeRingColor다. 팔레트 항목이 안 늘고,
                    // 같은 색이라 한 식구로 읽힌다.
                    //
                    // 굵기를 애셋에서 <b>받아 쓴다</b> — 0.5배라고 적어 두면
                    // OverlayLineWidthPixels를 바꿔도 비가 유지된다. 1.5px를
                    // 박아 두면 그날 이 자리만 안 따라온다.
                    // 급수차는 안 쏜다 — 그 차의 30m는 노란 원이 아래에서 따로 그린다(2026-12-23 claude/crew-entry).
                    if (unit is FireTruck { Lost: false } and not WaterTender)
                    {
                        overlayLines.Width(
                            simConfig.OverlayLineWidthPixels * RangeRingWidthFraction);
                        overlayLines.AddRing(palette.RangeRingColor, unit.Position, grid.SprayRangeCells(simConfig));
                        overlayLines.WidthDefault();
                    }
                }

                // 탑승한 대원은 소방차와 겹치므로 따로 그리지 않는다.
                if (unit is CrewSquad { IsAboard: true }) continue;

                // 불도저는 방화선 색으로 그린다. 하는 일이 방화선이라 그 편이 읽기 쉽고,
                // 팔레트에 항목을 새로 추가하지 않아도 된다.
                // 선택 표시로 깔던 사각 테두리를 걷어냈다.
                //
                // 한 변이 7셀(140m)이라 일반 줌에서 화면을 크게 덮었고, 게임 정보를
                // 하나도 담고 있지 않았다 — 순수하게 "골랐다"는 표시였다.
                // 지금은 몸통을 밝게 빛나게 해서 그 일을 대신한다.

                // 급수 중인 헬기는 탱크가 차오르는 게 보여야 한다. 왕복이 헬기의
                // 유일한 제약이라 "언제 다시 뜨나"가 화면에서 읽혀야 한다.
                // 도시에서는 이름표의 물 막대가 그 일을 한다 — 땅에 찍는 게이지는 둔치에 파란 판으로 보였다(2026-12-25).
                if (grid.City == null && unit is Aircraft { Activity: AircraftActivity.Scooping } scooping)
                    DrawLoadGauge(scooping);
            }

            // 고른 차가 소화전 · 급수 상대를 누를 수 있는 30m 원(2026-12-23) — 소화전 점과 같은 물 색 · 가늘게.
            if (HoseRings.Count > 0)
            {
                overlayLines.Layer(OverlayLines.LayerSelection);
                overlayLines.Width(simConfig.OverlayLineWidthPixels * RangeRingWidthFraction * 1.5f);
                foreach ((Vector2 center, float radius) in HoseRings) overlayLines.AddRing(palette.WaterPointColor, center, radius);
                overlayLines.WidthDefault();
            }
            DrawTenderRings();

        }

        /// <summary>검사용 — 직전 프레임에 노란 원을 그린 급수차.</summary>
        internal readonly List<FireTruck> LastTenderRings = new();

        /// <summary>검사용 — 이번 프레임에 그린 「설 자리」 표시 수.</summary>
        internal int DrawnOrderSpots;

        /// <summary>
        /// 명령으로 가는 소방차마다 설 자리에 작은 원(2026-12-23 claude/crew-entry · 사람 결정) — 도착하면 사라진다.
        /// 도로 밖을 찍었으면 찍은 점에 작은 ×와 설 자리까지 가는 선.
        /// </summary>
        private void DrawOrderSpots()
        {
            DrawnOrderSpots = 0;
            float cell = simConfig.CellSizeMeters;
            foreach (FireTruck truck in units.AllGroundTrucks)
            {
                if (truck.Lost || truck.IsStored || truck.ShownOrderSpot is not { } spot) continue;
                overlayLines.Layer(OverlayLines.LayerOrder);
                overlayLines.AddRing(palette.MovePathColor, spot, 2.5f / cell);
                overlayLines.AddRing(palette.MovePathColor, spot, .5f / cell);
                DrawnOrderSpots++;
                if (truck.OrderClicked is not { } clicked || Vector2.Distance(clicked, spot) <= .1f) continue;
                float arm = 1.5f / cell;
                overlayLines.AddSegment(palette.MovePathColor, clicked + new Vector2(-arm, -arm), clicked + new Vector2(arm, arm));
                overlayLines.AddSegment(palette.MovePathColor, clicked + new Vector2(-arm, arm), clicked + new Vector2(arm, -arm));
                overlayLines.AddSegment(palette.MovePathColor, clicked, spot);
            }
        }

        /// <summary>
        /// 급수차 노란 원(2026-12-23 claude/crew-entry · 사람 결정 · Wargame 보급차 방식) — 멈춰 있고 물이 있는 급수차는 고르지 않아도 항상 30m.
        /// 가는 노란 선 밑에 어두운 테를 깔아 밝은 땅에서도 멀리서 읽히게 한다(화면 픽셀 굵기라 확대와 무관).
        /// </summary>
        private void DrawTenderRings()
        {
            LastTenderRings.Clear();
            if (units == null) return;
            foreach (WaterTender tender in units.WaterTenders)
            {
                if (!tender.TenderRangeShown) continue;
                LastTenderRings.Add(tender);
                overlayLines.Layer(OverlayLines.LayerStation);
                overlayLines.Width(simConfig.OverlayLineWidthPixels * 1.7f);
                overlayLines.AddRing(palette.TenderRingEdgeColor, tender.Position, simConfig.TenderHoseCells);
                overlayLines.Layer(OverlayLines.LayerSelection);
                overlayLines.Width(simConfig.OverlayLineWidthPixels * .8f);
                overlayLines.AddRing(palette.TenderRingColor, tender.Position, simConfig.TenderHoseCells);
                overlayLines.WidthDefault();
            }
        }

        /// <summary>
        /// 유닛 표식 위에 얹는 적재량 게이지. 새 스프라이트도 이펙트도 쓰지 않고
        /// 다른 유닛 표기와 똑같이 셀 픽셀로 찍는다 — 렌더를 갈아끼울 때 남지 않는다.
        /// 선택 테두리(표식+4)보다 한 칸 위에 둬서 테두리를 끊지 않는다.
        /// </summary>
        private void DrawLoadGauge(Aircraft craft)
        {
            // 선택 테두리와 같은 폭이라 나란히 읽힌다. 칸이 곧 눈금이므로
            // 좁게 잡으면 차오르는 속도를 눈으로 판단할 수 없다.
            int width = unitMarkerSize + 4;
            int filled = Mathf.RoundToInt(craft.LoadFraction * width);

            // 빈 칸도 찍는다. 게이지의 전체 길이가 보여야 채워진 정도가 읽힌다.
            Color32 full = Tint(palette.WaterPointColor);
            Color32 empty = palette.Fade(palette.WaterPointColor);

            Vector3 cameraRight = ViewCamera != null ? transform.InverseTransformDirection(ViewCamera.transform.right) : Vector3.right;
            Vector2 right = new Vector2(cameraRight.x, cameraRight.z).normalized;
            Vector2 up = new(-right.y, right.x);
            int radius = width + 2;
            for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                Vector2 offset = new(dx, dy);
                int column = Mathf.RoundToInt(Vector2.Dot(offset, right)) + width / 2;
                int row = Mathf.RoundToInt(Vector2.Dot(offset, up)) - width / 2 - 1;
                if (column >= 0 && column < width && row >= 0 && row < 2)
                    SetPixel(craft.CurrentCell.x + dx, craft.CurrentCell.y + dy, column < filled ? full : empty);
            }
        }

        /// <summary>
        /// 주변 화재로부터의 위험 구역을 붉게 덮는다.
        /// "여기 세워도 되나"를 유닛을 옮기기 전에 판단할 수 있어야 한다.
        /// </summary>
        private void DrawDangerZone()
        {
            if (dangerMask == null || dangerMask.Length != buffer.Length)
                dangerMask = new bool[buffer.Length];

            grid.FillDangerMask(dangerMask);

            Color32 zone = palette.DangerZoneColor;
            float opacity = palette.DangerZoneOpacity;

            for (int i = 0; i < dangerMask.Length; i++)
                if (dangerMask[i]) buffer[i] = Color32.Lerp(buffer[i], zone, opacity);
        }

        // 원·사각 테두리를 텍스처에 찍던 헬퍼는 지웠다. 셀 하나가 텍셀
        // 하나라 굵기가 20m로 고정돼 최대 확대에서 180px짜리 띠가 됐다.
        // 지금은 OverlayLines가 3D 리본으로 그린다.
        //
        // 면을 칠하는 FillSquare는 남는다 — 면은 셀 해상도로 충분하다.

        private void DrawVillageFacilityPreview(VillageFacility facility)
        {
            Color32 color = VillageFacilityPreviewAllowed ? palette.OrderMarkerColor : palette.DangerZoneColor;
            int radius = facility.Kind == VillageFacilityKind.Sprinkler ? simConfig.SprinklerRadius : 0;
            for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
            {
                if (x * x + y * y > radius * radius) continue;
                Vector2Int cell = facility.Cell + new Vector2Int(x, y);
                if (!grid.InBounds(cell.x, cell.y)) continue;
                int index = cell.y * grid.Width + cell.x;
                buffer[index] = Color32.Lerp(buffer[index], color, .4f);
            }
            overlayLines.AddSquareOutline(color, facility.Cell, 1f);
        }

        private void DrawPrescribedBurnPlan(IReadOnlyList<Vector2Int> plan, int first, Vector2Int? working)
        {
            for (int i = first; i < plan.Count; i++)
            {
                Vector2Int cell = plan[i];
                if (cell == working || !grid.CanPrescribedBurn(cell)) continue;
                int index = cell.y * grid.Width + cell.x;
                buffer[index] = Color32.Lerp(buffer[index], palette.OrderMarkerColor, .55f);
            }
        }

        private void DrawPrescribedBurnToolPreview()
        {
            if (PrescribedBurnPreview == null && !PrescribedBurnCursor.HasValue && !PrescribedBurnRange.HasValue) return;
            Color32 color = PrescribedBurnRemoving ? palette.DangerZoneColor : palette.OrderMarkerColor;
            if (PrescribedBurnPreview != null)
            {
                foreach (Vector2Int cell in PrescribedBurnPreview)
                {
                    if (!grid.InBounds(cell.x, cell.y)) continue;
                    int index = cell.y * grid.Width + cell.x;
                    buffer[index] = Color32.Lerp(buffer[index], color, .75f);
                }
            }
            color.a = byte.MaxValue;
            if (PrescribedBurnCursor is { } cursor)
                overlayLines.AddRing(color, (Vector2)cursor.Cell + Vector2.one * .5f, cursor.Radius + .5f);
            if (PrescribedBurnRange is RectInt range && range.width > 0 && range.height > 0)
                overlayLines.AddRectOutline(color, new Rect(range.x, range.y, range.width, range.height));
        }

        private readonly List<WaterSourceMark> waterSourceMarks = new();

        /// <summary>진단 · 검사용 — 마지막으로 그린 물 공급원 표시.</summary>
        public IReadOnlyList<WaterSourceMark> LastWaterSourceMarks => waterSourceMarks;

        private void FillSquare(Vector2Int center, int size, Color32 color)
        {
            int half = size / 2;
            for (int oy = -half; oy <= half; oy++)
                for (int ox = -half; ox <= half; ox++)
                    SetPixel(center.x + ox, center.y + oy, color);
        }

        /// <summary>
        /// <see cref="FillSquare"/>인데 <b>미착화 셀만</b> 칠한다. 착화·연소·소진·잔불·진화
        /// 셀은 바닥색을 남긴다 — 마커가 불을 가리면 안 된다. 격자 밖 셀은 건너뛴다.
        /// </summary>
        private void FillSquareUnburnt(Vector2Int center, int size, Color32 color)
        {
            int half = size / 2;
            for (int oy = -half; oy <= half; oy++)
            {
                for (int ox = -half; ox <= half; ox++)
                {
                    int x = center.x + ox, y = center.y + oy;
                    if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) continue;
                    if (grid.GetCell(x, y).state != CellState.Unburnt) continue;
                    SetPixel(x, y, color);
                }
            }
        }

        /// <summary>
        /// 소방차 밑그림자 고리의 반지름(셀). 차를 겨우 감싼다 — 0.35셀 = 7m, 표시 치수
        /// 12.75m의 외접 반지름 6.4m에 여유 0.6m. 공개인 이유는 진단(Probe Unit
        /// Visibility)이 「차가 고리 안에 드는가」를 이 값으로 재기 때문이다.
        /// </summary>
        public const float TruckShadowRadiusCells = 0.35f;

        /// <summary>살수 사거리 원의 굵기 — 기본 오버레이 굵기의 몇 배인가.</summary>
        private const float RangeRingWidthFraction = 0.5f;

        /// <summary>호스 연결 중에 그릴 원(중심 · 반지름 칸) — 게임 러너가 매 프레임 채운다.</summary>
        internal readonly List<(Vector2 center, float radius)> HoseRings = new();

        /// <summary>선택 원 굵기 = 선 굵기의 이 비율(임시 · 2026-12-16 · 전에는 1).</summary>
        internal const float SelectionRingWidthFraction = 0.55f;

        /// <summary>이 장비의 명령 목적지가 타는 곳(불 · 타는 건물)이면 주황(출동), 아니면 파랑(이동).</summary>
        internal Color32 OrderPathColor(Unit unit)
        {
            Vector2Int target = unit.OrderTarget;
            bool toFire = false;
            if (grid != null && grid.InBounds(target.x, target.y))
            {
                CellState state = grid.GetCell(target.x, target.y).state;
                toFire = state is CellState.Burning or CellState.Igniting or CellState.Smouldering;
                if (!toFire && grid.Buildings?.AtCell(target.x, target.y) is { IsBurning: true }) toFire = true;
            }
            if (!toFire && unit is FireTruck { FocusBuilding: { IsBurning: true } }) toFire = true;
            return toFire ? palette.DispatchPathColor : palette.MovePathColor;
        }

        /// <summary>분석 모드면 색을 배경 쪽으로 눌러 데이터 레이어가 우선 읽히게 한다.</summary>
        private Color32 Tint(Color32 color) => AnalysisMode ? palette.Fade(color) : color;

        private void SetCell(Vector2Int cell, Color32 color) => SetPixel(cell.x, cell.y, color);

        private void SetPixel(int x, int y, Color32 color)
        {
            if (x < 0 || y < 0 || x >= grid.Width || y >= grid.Height) return;
            buffer[y * grid.Width + x] = color;
        }

        /// <summary>실제 지형 메시 위 높이. 삼각형과 같은 대각선(v00→v11)을 사용한다.</summary>
        public float SurfaceHeightAtGrid(float gx, float gy)
        {
            if (terrainVertices == null) return 0f;
            gx = Mathf.Clamp(gx, 0f, grid.Width);
            gy = Mathf.Clamp(gy, 0f, grid.Height);
            int x = Mathf.Min(Mathf.FloorToInt(gx), grid.Width - 1);
            int y = Mathf.Min(Mathf.FloorToInt(gy), grid.Height - 1);
            float u = gx - x, v = gy - y;
            int corner = y * (grid.Width + 1) + x;
            Vector2 slope = SurfaceTriangleSlope(corner, v >= u);
            return terrainVertices[corner].y + slope.x * u + slope.y * v;
        }

        // 주시점의 기준 고도만 종전 시점과 공유한다. 48셀·북쪽에서 카메라 위치를
        // 재현하기 위한 값이다. 지형에 붙는 표시와 광선은 실제 삼각형을 사용한다.
        internal float CameraFocusDatum(float gx, float gy)
        {
            if (grid == null) return 0f;
            float fx = Mathf.Clamp(gx - 0.5f, 0f, grid.Width - 1.001f);
            float fy = Mathf.Clamp(gy - 0.5f, 0f, grid.Height - 1.001f);

            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.FloorToInt(fy);
            int x1 = Mathf.Min(x0 + 1, grid.Width - 1);
            int y1 = Mathf.Min(y0 + 1, grid.Height - 1);

            float tx = fx - x0;
            float ty = fy - y0;

            float e00 = grid.GetCell(x0, y0).elevation;
            float e10 = grid.GetCell(x1, y0).elevation;
            float e01 = grid.GetCell(x0, y1).elevation;
            float e11 = grid.GetCell(x1, y1).elevation;

            float bottom = Mathf.Lerp(e00, e10, tx);
            float top = Mathf.Lerp(e01, e11, tx);
            return Mathf.Lerp(bottom, top, ty) * Exaggeration;
        }

        private Vector2 SurfaceTriangleSlope(int corner, bool upper)
        {
            int row = grid.Width + 1;
            float h00 = terrainVertices[corner].y;
            float h11 = terrainVertices[corner + row + 1].y;
            if (upper)
            {
                float h01 = terrainVertices[corner + row].y;
                return new Vector2(h11 - h01, h01 - h00);
            }
            float h10 = terrainVertices[corner + 1].y;
            return new Vector2(h10 - h00, h11 - h10);
        }

        /// <summary>광선이 지나는 칸을 가까운 쪽부터 방문해 실제 메시의 첫 삼각형을 찾는다.</summary>
        public bool TryRayToGridPoint(Ray ray, out Vector2 point)
        {
            point = default;
            if (terrainVertices == null || simConfig == null) return false;

            // x,z는 셀, y는 로컬 m. 두 벡터에 같은 변환을 써서 비균등 스케일도 보존한다.
            float size = simConfig.CellSizeMeters;
            Vector3 origin = transform.InverseTransformPoint(ray.origin);
            Vector3 dir = transform.InverseTransformVector(ray.direction);
            origin.x /= size;
            origin.z /= size;
            dir.x /= size;
            dir.z /= size;

            float enter = 0f, exit = float.PositiveInfinity;
            if (!ClipSurfaceAxis(origin.x, dir.x, 0f, grid.Width, ref enter, ref exit) ||
                !ClipSurfaceAxis(origin.z, dir.z, 0f, grid.Height, ref enter, ref exit) ||
                !ClipSurfaceAxis(origin.y, dir.y, minSurfaceY - .01f, maxSurfaceY + .01f, ref enter, ref exit))
                return false;

            Vector3 entry = origin + dir * enter;
            int x = Mathf.Clamp(Mathf.FloorToInt(entry.x), 0, grid.Width - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(entry.z), 0, grid.Height - 1);
            int stepX = System.Math.Sign(dir.x), stepY = System.Math.Sign(dir.z);
            float nextX = stepX == 0 ? float.PositiveInfinity : (x + (stepX > 0 ? 1 : 0) - origin.x) / dir.x;
            float nextY = stepY == 0 ? float.PositiveInfinity : (y + (stepY > 0 ? 1 : 0) - origin.z) / dir.z;
            float intervalX = stepX == 0 ? 0f : Mathf.Abs(1f / dir.x);
            float intervalY = stepY == 0 ? 0f : Mathf.Abs(1f / dir.z);

            while (x >= 0 && x < grid.Width && y >= 0 && y < grid.Height)
            {
                int corner = y * (grid.Width + 1) + x;
                float near = Mathf.Min(TriangleTime(true), TriangleTime(false));
                if (!float.IsInfinity(near))
                {
                    Vector3 hit = origin + dir * near;
                    // 지도 최대 경계는 마지막 셀이 소유한다.
                    point = new Vector2(Mathf.Clamp(hit.x, 0f, grid.Width - .0001f),
                                        Mathf.Clamp(hit.z, 0f, grid.Height - .0001f));
                    return true;
                }

                if (Mathf.Min(nextX, nextY) >= exit) break;
                bool crossX = nextX <= nextY, crossY = nextY <= nextX;
                if (crossX) { x += stepX; nextX += intervalX; }
                if (crossY) { y += stepY; nextY += intervalY; }

                float TriangleTime(bool upper)
                {
                    Vector2 slope = SurfaceTriangleSlope(corner, upper);
                    float denominator = dir.y - slope.x * dir.x - slope.y * dir.z;
                    if (Mathf.Abs(denominator) < .000001f) return float.PositiveInfinity;
                    float h = terrainVertices[corner].y + slope.x * (origin.x - x) + slope.y * (origin.z - y);
                    float t = (h - origin.y) / denominator;
                    if (t < 0f) return float.PositiveInfinity;
                    float u = origin.x + dir.x * t - x, v = origin.z + dir.z * t - y;
                    const float edge = .00005f;  // 공유 모서리에서 float 반올림으로 양쪽 모두 놓치지 않는다.
                    if (u < -edge || u > 1f + edge || v < -edge || v > 1f + edge) return float.PositiveInfinity;
                    return (upper ? u <= v + edge : v <= u + edge) ? t : float.PositiveInfinity;
                }
            }
            return false;
        }

        private static bool ClipSurfaceAxis(float origin, float dir, float low, float high, ref float enter, ref float exit)
        {
            if (dir == 0f) return origin >= low && origin <= high;
            float first = (low - origin) / dir, second = (high - origin) / dir;
            enter = Mathf.Max(enter, Mathf.Min(first, second));
            exit = Mathf.Min(exit, Mathf.Max(first, second));
            return enter <= exit;
        }

        /// <summary>
        /// 화면에 담기는 셀 사각형. 화면 여러 점의 광선을 <b>지형 표면</b>에 떨궈 낸다.
        ///
        /// 평면에 떨구면 안 된다. 이 지도는 고도 띠가 0~1,580m라 기울기 35도에서
        /// 위·아래 평면의 교차점이 113셀이나 벌어진다. 그 둘을 합쳐 감싸면 실제로
        /// 보이는 3천 셀짜리 화면에 23,200셀을 훑게 되고, 나무를 10만 그루 넘게
        /// 만들어 프레임을 통째로 먹는다.
        ///
        /// 지형 행진을 아홉 번 돌리는 비용이 그보다 훨씬 싸다.
        /// </summary>
        public bool TryVisibleCellRect(Camera camera,
                                       out int minX, out int minY, out int maxX, out int maxY)
        {
            minX = minY = maxX = maxY = 0;
            if (camera == null || grid == null || simConfig == null) return false;

            // At a shallow pitch the camera foot can be far outside the image. Test terrain and canopy bounds
            // of whole chunks so ridges, peripheral trees and rotated corners are included without a world-axis pad.
            if (trees.Ready) return trees.VisibleChunkCells(camera, out minX, out minY, out maxX, out maxY);

            float lowX = float.MaxValue, lowY = float.MaxValue;
            float highX = float.MinValue, highY = float.MinValue;
            bool any = false;

            // 귀퉁이만 보면 가장자리가 오목한 경우를 놓친다. 변 가운데와 화면
            // 중앙까지 아홉 점을 본다.
            for (int i = 0; i < 9; i++)
            {
                var viewport = new Vector3((i % 3) * 0.5f, (i / 3) * 0.5f, 0f);
                if (!TryRayToGridPoint(camera.ViewportPointToRay(viewport), out Vector2 cell))
                    continue;

                lowX = Mathf.Min(lowX, cell.x); highX = Mathf.Max(highX, cell.x);
                lowY = Mathf.Min(lowY, cell.y); highY = Mathf.Max(highY, cell.y);
                any = true;
            }

            // 카메라 발밑. 기울인 카메라는 자기 바로 아래를 화면 아래 끝에서 보는데,
            // 그 광선이 격자 밖을 향하면 위 표본에서 빠진다.
            float cellSize = simConfig.CellSizeMeters;
            Vector3 local = transform.InverseTransformPoint(camera.transform.position);
            var under = new Vector2(local.x / cellSize, local.z / cellSize);

            if (under.x >= 0f && under.y >= 0f && under.x < grid.Width && under.y < grid.Height)
            {
                lowX = Mathf.Min(lowX, under.x); highX = Mathf.Max(highX, under.x);
                lowY = Mathf.Min(lowY, under.y); highY = Mathf.Max(highY, under.y);
                any = true;
            }

            if (!any) return false;

            // 표본 사이로 삐져나온 지형을 위해 한 칸 여유.
            minX = Mathf.Max(0, Mathf.FloorToInt(lowX) - 2);
            maxX = Mathf.Min(grid.Width - 1, Mathf.CeilToInt(highX) + 2);
            minY = Mathf.Max(0, Mathf.FloorToInt(lowY) - 2);
            maxY = Mathf.Min(grid.Height - 1, Mathf.CeilToInt(highY) + 2);

            return minX <= maxX && minY <= maxY;
        }

        /// <summary>월드 좌표 → 셀 좌표. Quad 로컬 메시는 -0.5~0.5 범위다.</summary>
        public bool TryWorldToCell(Vector3 world, out int x, out int y)
        {
            x = y = -1;
            if (!TryWorldToGridPoint(world, out Vector2 point)) return false;

            x = Mathf.FloorToInt(point.x);
            y = Mathf.FloorToInt(point.y);
            return grid.InBounds(x, y);
        }

        /// <summary>
        /// 월드 좌표 → 소수 격자 좌표. 지형 메시는 원점 기준 월드 정렬이라 나눗셈 하나면 된다.
        /// 탑다운 직교 카메라는 광선이 전부 수직이라 고도와 무관하게 XZ가 그대로 맞는다.
        /// </summary>
        public bool TryWorldToGridPoint(Vector3 world, out Vector2 point)
        {
            point = Vector2.zero;
            if (grid == null) return false;

            float cellSize = simConfig != null ? simConfig.CellSizeMeters : 20f;
            Vector3 local = transform.InverseTransformPoint(world);
            point = new Vector2(local.x / cellSize, local.z / cellSize);

            return point.x >= 0f && point.y >= 0f && point.x < grid.Width && point.y < grid.Height;
        }

        /// <summary>화면에 안 나올 때 원인을 좁히기 위한 렌더 상태 덤프.</summary>
        public string DescribeRenderState()
        {
            var meshRenderer = GetComponent<MeshRenderer>();
            var meshFilter = GetComponent<MeshFilter>();
            var sb = new StringBuilder();

            sb.AppendLine($"[진단] MeshRenderer.enabled={meshRenderer.enabled} " +
                          $"mesh={(meshFilter != null && meshFilter.sharedMesh != null ? meshFilter.sharedMesh.name : "없음")}");

            if (instancedMaterial == null)
            {
                sb.AppendLine("[진단] 머티리얼 인스턴스가 없다 — Bind()가 호출되지 않았다.");
                return sb.ToString();
            }

            Texture baseMap = instancedMaterial.HasProperty(BaseMapId)
                ? instancedMaterial.GetTexture(BaseMapId) : null;

            // _Cull: 0=Off, 1=Front, 2=Back(기본). Back이면 뒷면에서 볼 때 통째로 사라진다.
            string cull = instancedMaterial.HasProperty("_Cull")
                ? instancedMaterial.GetFloat("_Cull") switch
                  { 0f => "Off", 1f => "Front", 2f => "Back", var v => v.ToString() }
                : "프로퍼티 없음";

            sb.AppendLine($"[진단] 셰이더='{instancedMaterial.shader.name}' " +
                          $"(_BaseMap 있음={instancedMaterial.HasProperty(BaseMapId)}) 컬링={cull}");
            sb.AppendLine($"[진단] _BaseMap={(baseMap != null ? baseMap.name : "null")} " +
                          $"mainTexture={(instancedMaterial.mainTexture != null ? instancedMaterial.mainTexture.name : "null")} " +
                          $"텍스처={(texture != null ? $"{texture.width}x{texture.height} filter={texture.filterMode} wrap={texture.wrapMode}" : "없음")}");

            if (buffer != null && buffer.Length > 0)
            {
                Color32 center = buffer[buffer.Length / 2];
                sb.Append($"[진단] 텍스처 중앙 픽셀 rgba=({center.r},{center.g},{center.b},{center.a}) " +
                          "— 전부 0이면 Refresh()가 안 돌았거나 팔레트가 검정이다.");
            }

            return sb.ToString();
        }

#if UNITY_EDITOR
        /// <summary>씬 생성 전용. SerializedProperty를 거치지 않고 필드에 직접 대입한다.</summary>
        public void EditorWire(FirePalette firePalette, TreeLibrary library = null,
                               Mesh truckMesh = null, Mesh scooperAircraftMesh = null, Mesh stationMesh = null)
        {
            palette = firePalette;

            // 나무 라이브러리는 씬에 박아 둬야 한다. 런타임 폴백(AssetFallback)은
            // 에디터 전용이라 빌드에서는 null이 되어 나무가 통째로 안 나온다.
            if (library != null) treeLibrary = library;

            // 소방차 메시도 같은 이유로 씬에 박는다. 폴백이 아예 없으므로 더 그렇다.
            if (truckMesh != null) fireTruckMesh = truckMesh;

            // 스쿠퍼 메시도 같다. 빠지면 임시 상자로 그린다.
            if (scooperAircraftMesh != null) scooperMesh = scooperAircraftMesh;
            if (stationMesh != null) garageStationMesh = stationMesh;
        }

        /// <summary>씬 생성 후 검증용.</summary>
        public bool HasPalette => palette != null;

        /// <summary>씬 생성 후 검증용. 비어 있으면 게임이 옛 상자 메시로 소방차를 그린다.</summary>
        public bool HasFireTruckMesh => fireTruckMesh != null;

        /// <summary>씬 생성 후 검증용. 비어 있으면 게임이 임시 상자로 스쿠퍼를 그린다.</summary>
        public bool HasScooperMesh => scooperMesh != null;
        public bool HasGarageStationMesh => garageStationMesh != null;
#endif

        private void OnDestroy()
        {
            fireEffects.Dispose();
            fireLook.Dispose();
            trees.Dispose();
            unitModels.Dispose();
            buildingBoxes.Release();
            cityStreets.Release();
            parkingLots.Release();
            river.Release();
            grass.Release();
            dayLook.Dispose();
            CityTrafficVisuals.Release();
            villageFacilityModels.Dispose();
            overlayLines.Dispose();
            Release(terrainMesh);
            Release(texture);
            Release(fireGroundMask);
            Release(fireGroundMaterial);
            Release(visibleFireGround);
            Release(instancedMaterial);
            terrainMesh = null;
            terrainVertices = null;
            texture = null;
            instancedMaterial = null;
        }

        private static void Release(UnityEngine.Object owned)
        {
            if (owned == null) return;
            if (Application.isPlaying) Destroy(owned);
            else DestroyImmediate(owned);
        }
    }
}
