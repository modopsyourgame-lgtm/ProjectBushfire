using System;
using System.Collections.Generic;
using Bushfire.Diagnostics;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 상자 건물(도시 화재 후속 · 2026-12-14) — 건물마다 바닥 칸 모양 그대로 세운 단순한 상자. 나중에 Meshy 모델로 바꿔 끼울 자리라
    /// 높이 등급마다 프리팹 하나(Resources/Buildings/Building_Low · _High · _SuperTall · _Rubble)의 메시를 쓴다 — 메시 경계를
    /// 바닥 사각형 × 높이에 맞춰 늘이므로 어떤 모델이든 그 자리에 맞는다.
    ///   높이(임시) 낮음 8m · 고층 40m · 초고층 120m · 무너진 잔해 2m — 지형 과장(F5)과 무관한 실제 높이(바닥만 지형 표면을 따른다).
    ///   색(임시 · 파랑 계열 안 씀) 주택 밝은 베이지 · 상가 밝은 회색 · 도심 큰 건물 중간 회색 · 잔해 진한 회색. 지붕은 벽보다 조금 어둡게.
    ///   타는 건물은 벽이 탄 정도(세기 · 세기 100에 머문 분)에 따라 어두워진다.
    ///   고층 · 초고층이 고른 장비 · 커서 근처 · 그 뒤의 타는 건물을 가리면 반투명(나무 가림과 같은 판정 · 같은 투명 재질).
    /// 인스턴싱으로 묶어 그린다(재질 묶음마다 1,023개씩 한 번).
    /// </summary>
    public sealed class BuildingBoxes
    {
        public enum Look { House = 0, Shop = 1, Downtown = 2, Rubble = 3 }

        /// <summary>타는 벽 어두움 단계 수(재질 묶음 수를 정한다).</summary>
        public const int DarkSteps = 8;

        /// <summary>세기 막대 — 화면의 건물 폭만큼(최소 60px) · 두께 8px.</summary>
        public const float MinBarWidthPixels = 90f, BarThicknessPixels = 12f;   // 2026-12-23 — 글씨 1.5배에 맞춰 1.5배
        public static float BarWidthPixels(float projectedBuildingWidth) => Mathf.Max(MinBarWidthPixels, projectedBuildingWidth);

        /// <summary>커서 둘레 가림 판정 사각형의 반 변(화면 px).</summary>
        public const float CursorHalfPixels = 40f;
        /// <summary>장비를 가리는 고층은 반투명 대신 이 높이(m)까지만 그린다(2026-12-15 — 반투명 고층이 도로 위에 띠처럼 겹쳤다).</summary>
        public const float CutAwayMeters = 2.5f;

        private const int BatchSize = 1023;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly string[] PrefabNames = { "Building_Low", "Building_High", "Building_SuperTall", "Building_Rubble" };

        private readonly Mesh[] meshes = new Mesh[4];
        private Material template, fadeTemplate;
        private readonly Dictionary<int, Material> materials = new();
        private readonly Dictionary<int, List<Matrix4x4>> batches = new();
        private readonly List<int> batchKeys = new();
        private Matrix4x4[] buffer = new Matrix4x4[BatchSize];
        private readonly HashSet<int> faded = new();
        private readonly List<TreeScatter.OcclusionTarget> targets = new();
        private FirePalette palette;
        private SimConfig config;
        private readonly MeshyBatcher modelBatcher = new(), fadedBatcher = new(), detailBatcher = new(), shadowBatcher = new();
        private readonly Dictionary<(MeshyModel, int, int), Material> modelMaterials = new();
        // 모델 덧붙임(2026-12-20 · 문이 안 그려진 모델의 문 · 밋밋한 면의 창 · 평지붕 난간) — 원본 단계로 그리는 모델에만 같은 행렬로 얹는다.
        private readonly ModelDecals decals = new();
        public ModelDecals Decals => decals;

        /// <summary>도시 v2 건물을 Meshy 모델로 그리나(끄면 옛 상자 — 성능 비교 · 「모델 켬/끔」 캡처용).</summary>
        public bool ModelsEnabled { get; set; } = true;

        /// <summary>한 프레임에 원본(단계 0)으로 그리는 건물 수의 상한(임시 · 2026-12-14) — 화면에 큰 순서로. 나머지는 상자.</summary>
        /// <summary>원본으로 그리는 건물 채 수 상한 — 그래픽 품질이 바꾼다(B2).</summary>
        public int DetailBudget { get; set; } = 250;
        private readonly List<float> pixelBuffer = new();
        private MeshyModel[] placedModel = Array.Empty<MeshyModel>();
        // 프레임 사이에 담아 두는 건물 모델 자리(2026-12-14 측정 — 매 프레임 4,087채를 다시 계산하면 CPU 3.6~7.8ms).
        private MeshyModel[] staticModel = Array.Empty<MeshyModel>();
        private Matrix4x4[] staticLocal = Array.Empty<Matrix4x4>();
        private bool[] staticMirror = Array.Empty<bool>();
        // 한 건물의 나머지 모델(그리기 전용 · 같은 건물이 같이 탄다):
        //   뒷집(생성기 v3 · 2026-12-17) — 깊이 2칸 · 폭 1칸 주택 · 상가는 대지 앞 칸에 본래 모델, 뒤 칸에 같은 대지의 다른 모델 한 채.
        //   (큰 건물을 같은 모델 여럿으로 바둑판처럼 덮던 것은 2026-12-18 2차에서 없앴다 — 모델 하나로 덮이지 않으면 돌출 건물.)
        private MeshyModel[][] staticExtraModel = Array.Empty<MeshyModel[]>();
        private Matrix4x4[][] staticExtraLocal = Array.Empty<Matrix4x4[]>();
        private bool[] staticTiled = Array.Empty<bool>();
        private readonly ExtrudedBuildings extrude = new();
        private readonly List<int> extrudeIds = new();

        /// <summary>돌출 건물(OSM 외곽선을 세운 메시 · 2026-12-18) — 검사 · 프레임 기록이 읽는다.</summary>
        public ExtrudedBuildings Extruded => extrude;
        /// <summary>이번 프레임에 그린 돌출 건물 수.</summary>
        public int DrawnExtruded { get; private set; }
        private static readonly Matrix4x4 FlipX = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
        private CityLayout staticCity;
        private float staticProbe = float.NaN;

        /// <summary>도시가 바뀌었거나 지형 높이(과장)가 바뀌었으면 건물 모델 자리를 다시 담는다 — 지형은 두 점의 높이로 알아챈다.</summary>
        private void EnsureStaticPlacements(BuildingFires fires, CityLayout city, Func<float, float, float> surfaceAt)
        {
            int total = fires.All.Count;
            float probe = surfaceAt(city.Center.x, city.Center.y) + 3f * surfaceAt(city.Center.x + city.Radius * .5f, city.Center.y);
            if (ReferenceEquals(city, staticCity) && probe == staticProbe && staticModel.Length == total) return;
            staticCity = city;
            staticProbe = probe;
            staticModel = new MeshyModel[total];
            staticLocal = new Matrix4x4[total];
            staticMirror = new bool[total];
            staticTiled = new bool[total];
            staticExtraModel = new MeshyModel[total][];
            staticExtraLocal = new Matrix4x4[total][];
            extrudeIds.Clear();
            for (int i = 0; i < total; i++)
            {
                Building b = fires.All[i];
                if (IsBig(b, city))
                {
                    // 여러 칸 건물(생성기 v5 이상) — 모델 하나(1.3배까지)로 외곽선 70% 이상이면 그 모델, 아니면 외곽선을 세운 돌출 건물.
                    BigLook look = BigDecision(b, city, config, surfaceAt, out MeshyModel single, out Matrix4x4 singleLocal, out _, out _);
                    if (look == BigLook.Extrude) { extrudeIds.Add(i); continue; }
                    if (single == null) continue;
                    staticModel[i] = single;
                    staticLocal[i] = singleLocal;
                    staticMirror[i] = staticLocal[i].determinant < 0f;   // 행렬에 실제로 들어간 뒤집기(v8은 문 보행로 때문에 바뀔 수 있다)
                    staticTiled[i] = true;
                    continue;
                }
                if (TryStaticModelPlacement(b, city, config, surfaceAt, out MeshyModel m, out Matrix4x4 l, out _))
                {
                    staticModel[i] = m;
                    staticLocal[i] = l;
                    staticMirror[i] = staticLocal[i].determinant < 0f;   // 행렬에 실제로 들어간 뒤집기(v8은 문 보행로 때문에 바뀔 수 있다)
                    if (TryBackModelPlacement(b, city, config, surfaceAt, out MeshyModel back, out Matrix4x4 backLocal))
                    {
                        staticExtraModel[i] = new[] { back };
                        staticExtraLocal[i] = new[] { backLocal };
                    }
                }
            }
            if (palette != null) extrude.Build(fires, city, config, palette, surfaceAt, extrudeIds);
        }

        /// <summary>
        /// 그릴 모델 수(검사용) — 이 건물을 몇 개의 모델로 그리나(큰 건물은 외곽선을 덮는 여러 개 · 뒷집이면 둘 · 그 밖 하나 · 모델 없으면 0).
        /// </summary>
        public int ModelCountOf(Building building, BuildingFires fires, CityLayout city, Func<float, float, float> surfaceAt)
        {
            EnsureStaticPlacements(fires, city, surfaceAt);
            if (extrude.IsExtruded(building.Id)) return 1;   // 돌출 건물 — 메시 하나
            if (building.Id >= staticModel.Length || staticModel[building.Id] == null) return 0;
            return 1 + (staticExtraModel[building.Id]?.Length ?? 0);
        }
        private Matrix4x4[] placedMatrix = Array.Empty<Matrix4x4>();
        private float[] placedPixels = Array.Empty<float>();
        public int DrawnModels { get; private set; }
        /// <summary>검사용 — 이번 프레임에 그을음(어두운 단계)이 붙은 채 그린 건물 수(원본 · 임포스터 · 상자 단계별).</summary>
        public readonly int[] SootedDrawn = new int[3];
        public MeshyBatcher ModelBatcher => modelBatcher;
        /// <summary>원본(단계 0)으로 그린 건물 묶음 · 그 그림자 상자 묶음(검사 · 프레임 기록용).</summary>
        public MeshyBatcher DetailBatcher => detailBatcher;
        public MeshyBatcher ShadowBatcher => shadowBatcher;

        /// <summary>그리기를 켜고 끈다(성능 비교 · 검사용).</summary>
        public bool Enabled { get; set; } = true;
        public bool Bound => template != null && meshes[0] != null;

        public int DrawnBuildings { get; private set; }
        public int DrawCalls { get; private set; }
        public int FadedBuildings => faded.Count;
        public IReadOnlyCollection<int> FadedIds => faded;

        /// <summary>밝혀 그릴 건물(마우스를 올린 건물 · 2026-12-14). 없으면 −1.</summary>
        public int HighlightId { get; set; } = -1;

        /// <summary>
        /// 불 효과가 넣는 건물별 그을림(0~1 · B3 2026-12-17) — 있으면 타는 동안만이 아니라 꺼진 뒤에도 이 값으로 벽을 어둡게 한다(세기 · 머문 시간 식을 대신한다).
        /// 값이 없는 건물(−1을 돌려주면)은 옛 규칙(<see cref="Scorch"/>)을 따른다.
        /// </summary>
        public Func<int, float> SootOverride { get; set; }

        /// <summary>무너지는 중이면 0~1(내려앉은 정도), 아니면 −1 — 불 효과가 넣는다(모델이 내려앉는 1.5초).</summary>
        public Func<int, float> CollapseOverride { get; set; }

        private int DarkOf(Building b)
        {
            if (SootOverride != null)
            {
                float soot = SootOverride(b.Id);
                if (soot >= 0f) return Mathf.Clamp(Mathf.RoundToInt(soot * DarkSteps), 0, DarkSteps);
            }
            return DarkStepOf(b, config);
        }

        /// <summary>
        /// 불 효과가 건물의 모델 자리(월드)와 불 자리(모델 좌표)를 얻는 길 — 앞집 · 뒷집. 모델이 없으면 거짓(경계 상자 자리를 쓴다).
        /// </summary>
        public bool TryFirePlacements(Building building, BuildingFires fires, CityLayout city, Func<float, float, float> surfaceAt, Matrix4x4 toWorld,
                                      List<(MeshyModel Model, FireAnchorModel Anchors, Matrix4x4 World)> output)
        {
            if (!ModelsEnabled || city == null || city.GeneratorVersion < 2 || fires == null || building.Id >= fires.All.Count) return false;
            EnsureStaticPlacements(fires, city, surfaceAt);
            if (building.Id >= staticModel.Length) return false;
            if (extrude.IsExtruded(building.Id))
            {
                // 돌출 건물 — 외곽선 바깥 벽 · 지붕에서 만든 자리 하나(모델 없음 · 원점 = 바닥 가운데)
                FireAnchorModel anchors = extrude.AnchorsOf(building, city, config, surfaceAt);
                if (anchors == null) return false;
                output.Add((null, anchors, toWorld * Matrix4x4.Translate(extrude.OriginOf(building.Id))));
                return true;
            }
            MeshyModel front = staticModel[building.Id];
            if (front == null) return false;
            output.Add((front, FireLookAnchors.For(front.id, front.sizeMeters), toWorld * staticLocal[building.Id]));
            MeshyModel[] extra = staticExtraModel[building.Id];
            if (extra != null)
                for (int t = 0; t < extra.Length; t++)
                    output.Add((extra[t], FireLookAnchors.For(extra[t].id, extra[t].sizeMeters), toWorld * staticExtraLocal[building.Id][t]));
            return true;
        }

        private readonly Dictionary<int, BuildingShape> shapes = new();
        private Matrix4x4 shapeWorld;
        private CityLayout shapeCity;
        private float shapeProbe = float.NaN;
        private readonly List<(MeshyModel Model, FireAnchorModel Anchors, Matrix4x4 World)> shapeParts = new();

        /// <summary>
        /// 물줄기가 겨누는 건물 겉면(세계 · 2026-12-25) — 그리는 자리 그대로(모델 · 뒷집 · 돌출). 모델이 없으면 바닥 칸 상자. 도시 · 지형이 바뀌면 다시 만든다.
        /// </summary>
        public BuildingShape ShapeOf(Building building, BuildingFires fires, CityLayout city, Func<float, float, float> surfaceAt, Matrix4x4 toWorld)
        {
            float probe = city != null ? surfaceAt(city.Center.x, city.Center.y) + 3f * surfaceAt(city.Center.x + city.Radius * .5f, city.Center.y)
                                       : 0f;
            if (!ReferenceEquals(city, shapeCity) || probe != shapeProbe || toWorld != shapeWorld)
            {
                shapes.Clear();
                shapeCity = city;
                shapeProbe = probe;
                shapeWorld = toWorld;
            }
            if (shapes.TryGetValue(building.Id, out BuildingShape shape)) return shape;
            shape = new BuildingShape();
            float cell = config.CellSizeMeters;
            shapeParts.Clear();
            bool placed = TryFirePlacements(building, fires, city, surfaceAt, toWorld, shapeParts) && shapeParts.Count > 0;
            if (placed && extrude.TryShape(building.Id, out var walls, out var roofs, out float baseY, out float roofY))
            {
                Vector3 W(Vector2 g, float y) => toWorld.MultiplyPoint3x4(new Vector3(g.x * cell, y, g.y * cell));
                var list = new List<(Vector3, Vector3, Vector3)>(walls.Count);
                foreach (var (a, b) in walls)
                {
                    Vector2 d = (b - a).normalized;
                    list.Add((W(a, baseY), W(b, baseY), toWorld.MultiplyVector(new Vector3(d.y, 0f, -d.x)).normalized));
                }
                var pieces = new List<Vector2[]>(roofs.Count);
                foreach (Vector2[] r in roofs)
                {
                    var piece = new Vector2[r.Length];
                    for (int i = 0; i < r.Length; i++) { Vector3 w = W(r[i], baseY); piece[i] = new Vector2(w.x, w.z); }
                    pieces.Add(piece);
                }
                shape.SetExtruded(list, pieces, W(building.Center, baseY).y, W(building.Center, roofY).y);
            }
            else if (placed)
                foreach (var (model, _, world) in shapeParts)
                    shape.AddModel(model != null ? BuildingSurfaces.For(model.id, model.sizeMeters) : SurfaceModel.Box("box", Vector3.one), world);
            else
            {
                Vector2 c = building.Footprint.center;
                Vector3 size = new(building.Footprint.width * cell * .92f, HeightMeters(building, config), building.Footprint.height * cell * .92f);
                shape.AddModel(BuildingSurfaces.For("box:" + building.Height, size),
                    toWorld * Matrix4x4.TRS(new Vector3(c.x * cell, surfaceAt(c.x, c.y), c.y * cell), Quaternion.identity, Vector3.one));
            }
            shapes[building.Id] = shape;
            return shape;
        }

        public void Bind(FirePalette firePalette, SimConfig simConfig)
        {
            Release();
            palette = firePalette;
            config = simConfig;
            decals.Bind(firePalette);
            for (int i = 0; i < PrefabNames.Length; i++)
            {
                GameObject prefab = Resources.Load<GameObject>("Buildings/" + PrefabNames[i]);
                if (prefab == null) continue;
                meshes[i] = prefab.GetComponent<MeshFilter>()?.sharedMesh;
                template ??= prefab.GetComponent<MeshRenderer>()?.sharedMaterial;
            }
            fadeTemplate = Resources.Load<Material>("TreeOcclusionFade");
            if (!Bound) Debug.LogWarning("[상자 건물] Resources/Buildings 프리팹이 없다 — 건물 상자를 안 그린다(Tools > ProjectBushfire > City Fire > Create Building Box Assets).");
        }

        public void Release()
        {
            foreach (Material material in materials.Values)
                if (material != null) UnityEngine.Object.Destroy(material);
            materials.Clear();
            foreach (Material material in modelMaterials.Values)
                if (material != null) UnityEngine.Object.Destroy(material);
            modelMaterials.Clear();
            extrude.Release();
            decals.Release();
            staticCity = null;
            batches.Clear();
            batchKeys.Clear();
            faded.Clear();
        }

        // ── 규칙(검사가 화면 없이 부른다) ───────────────────────────────

        /// <summary>상자 높이(m) — 높이 등급 · 무너지면 잔해 높이. 지형 과장과 무관하다.</summary>
        public static float HeightMeters(Building building, SimConfig config) =>
            building.State == BuildingState.Collapsed ? config.BuildingRubbleHeightMeters : config.BuildingBoxHeightMeters(building.Height);

        /// <summary>건물 종류 → 본래 Meshy 모델(변형 0). 표는 <see cref="BuildingTypes.ModelIds"/> 한 곳 — 같은 길가 반복을 줄이려 건물마다 변형 번호가 다를 수 있다.</summary>
        public static string ModelIdFor(BuildingType type) => BuildingTypes.ModelId(type, 0);

        /// <summary>좌우 뒤집어 그리는 건물인가(도시 다듬기 2026-12-16 — 같은 모델이 같은 방향으로 이어져 보이지 않게). 앞면은 계속 도로를 향한다.</summary>
        public static bool IsMirrored(Building building) => Hash01(building.Id, 5) < .5f;

        /// <summary>
        /// 모델의 문 면이 도로(대지 정면)를 보게 더 돌릴 각도(도 · 2026-12-20 3차 · 생성기 v8부터) — 문이 뒤(−Z)에 그려진 모델(<see cref="ModelDoors"/> · 공장)은 반 바퀴.
        /// 옆에 문이 있는 모델은 지금 없다(바닥 폭 · 깊이가 바뀌어 따로 다뤄야 한다). 옛 생성기 도시는 그대로(0).
        /// </summary>
        public static float DoorYaw(MeshyModel model, CityLayout city) =>
            model != null && UsesDoorTable(city) && ModelDoors.Of(model.id).Side == ModelSide.Back ? 180f : 0f;

        /// <summary>
        /// 이 건물 모델을 좌우로 뒤집어 그리나 — 기본은 <see cref="IsMirrored"/>(건물 번호 해시). 생성기 v8부터 문이 가운데가 아닌 모델은, 그 뒤집기로는 문에서 보도까지
        /// 곧은 보행로가 안 나고(굽은 길 · 막다른 끝 앞) 반대로 뒤집으면 나는 경우 반대로 뒤집는다(2026-12-20). unmirrored = 뒤집기 전 행렬.
        /// 둘 다 안 되면 기본대로 — 보행로 계산(<see cref="CityWalkways"/>)이 정면 가운데로 물러난다.
        /// </summary>
        private static bool MirrorFor(Building building, CityLayout city, SimConfig config, MeshyModel model, Matrix4x4 unmirrored)
        {
            bool mirrored = IsMirrored(building);
            if (!UsesDoorTable(city) || model == null || Mathf.Approximately(ModelDoors.Of(model.id).OffsetMeters, 0f)) return mirrored;
            Dictionary<int, bool> known;
            lock (MirrorCache)
            {
                if (!MirrorCache.TryGetValue(city, out known)) MirrorCache.Add(city, known = new Dictionary<int, bool>());
                if (known.TryGetValue(building.Id, out bool cached)) return cached;
            }
            bool Ok(bool m) => SingleModelAccessUncached(building, city, config, model, m ? unmirrored * FlipX : unmirrored);
            bool result = Ok(mirrored) || !Ok(!mirrored) ? mirrored : !mirrored;
            lock (MirrorCache) known[building.Id] = result;
            return result;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CityLayout, Dictionary<int, bool>> MirrorCache = new();

        /// <summary>모델 문 기록표를 쓰는 도시인가(생성기 v8 이상).</summary>
        public static bool UsesDoorTable(CityLayout city) => city != null && city.GeneratorVersion >= 8;

        /// <summary>
        /// 모델 문(현관) 자리와 바깥 방향(격자) — 기록표의 면 · 모델 X를 그 건물의 행렬(배율 · 회전 · 좌우 뒤집기 포함)로 옮긴 것. 문 없음 모델은 정면 가운데(코드로 문을 단다).
        /// 표를 안 쓰는 도시는 옛 규칙(정면 가운데).
        /// </summary>
        public static Vector2 ModelDoorPoint(MeshyModel model, Matrix4x4 local, float cell, bool doorTable, out Vector2 normal)
        {
            ModelDoorInfo info = doorTable ? ModelDoors.Of(model.id) : default;
            float sign = info.Side == ModelSide.Back ? -1f : 1f;
            Vector3 n = local.MultiplyVector(new Vector3(0f, 0f, sign));
            normal = new Vector2(n.x, n.z).normalized;
            Vector3 d = local.MultiplyPoint3x4(new Vector3(doorTable ? info.OffsetMeters : 0f, 0f, sign * model.sizeMeters.z * .5f));
            return new Vector2(d.x, d.z) / cell;
        }

        /// <summary>건물마다 고정된 0~1 값(크기 · 색 변화 · 같은 건물은 늘 같다).</summary>
        public static float Hash01(int id, int salt) => (uint)((id + 1) * 2654435761u ^ (uint)salt * 40503u) % 10007 / 10007f;

        /// <summary>
        /// 모델 자리(지형 좌표계 · 모델 좌표 → 지형) — 바닥 가운데, 정면이 도로(<see cref="BuildingPlan.Facing"/>), 실제 크기(바닥 칸 안에 들게 줄이고
        /// 0.92~1.04배 변화). 옛 도시 · 무너진 건물 · 모델 없음이면 거짓. heightMeters = 그려진 모델 높이(불꽃 · 연기 자리).
        /// </summary>
        public static bool TryModelPlacement(Building building, CityLayout city, SimConfig config, Func<float, float, float> surfaceAt,
                                             out MeshyModel model, out Matrix4x4 local, out float heightMeters)
        {
            model = null;
            local = default;
            heightMeters = 0f;
            if (building.State == BuildingState.Collapsed) return false;
            return TryStaticModelPlacement(building, city, config, surfaceAt, out model, out local, out heightMeters);
        }

        /// <summary><see cref="TryModelPlacement"/>에서 무너짐만 안 본 것 — 도시 · 지형이 같으면 늘 같아 프레임 사이에 담아 둔다.</summary>
        public static bool TryStaticModelPlacement(Building building, CityLayout city, SimConfig config, Func<float, float, float> surfaceAt,
                                                    out MeshyModel model, out Matrix4x4 local, out float heightMeters)
        {
            model = null;
            local = default;
            heightMeters = 0f;
            if (city == null || city.GeneratorVersion < 2 || building.Id >= city.Buildings.Count) return false;
            if (IsBig(building, city))
            {
                if (BigDecision(building, city, config, surfaceAt, out model, out local, out _, out _) != BigLook.SingleModel || model == null) return false;
                heightMeters = model.sizeMeters.y * local.GetColumn(1).magnitude;
                return true;
            }
            BuildingPlan plan = city.Buildings[building.Id];
            string id = plan.ModelId;
            model = id != null ? MeshyLibrary.Get(id) : null;
            if (model == null) return false;
            float cell = config.CellSizeMeters;
            bool sideways = plan.Facing.x != 0;
            float acrossMeters = (sideways ? building.Footprint.height : building.Footprint.width) * cell;
            float deepMeters = (sideways ? building.Footprint.width : building.Footprint.height) * cell;
            Vector2 c = building.Footprint.center;
            if (plan.Slot != 0)
            {
                // 한 칸 두 채(v5) — 칸의 도로 쪽 절반(1) · 뒤쪽 절반(2)에 한 채씩. 생성기가 두 모델이 앞뒤로 들어가는 변형을 골라 두었다.
                deepMeters *= .5f;
                c += new Vector2(plan.Facing.x, plan.Facing.y) * (plan.Slot == 1 ? .25f : -.25f);
            }
            if (HasBackHouse(plan, city))
            {
                // 앞 칸(도로 쪽)에 본래 모델 — 대지가 1×2칸이라 앞 칸 한 칸 안에 든다. 뒷집은 TryBackModelPlacement.
                deepMeters *= .5f;
                c += new Vector2(plan.Facing.x, plan.Facing.y) * .5f;
            }
            float fit = Mathf.Min(1.1f, acrossMeters * .96f / Mathf.Max(.1f, model.sizeMeters.x), deepMeters * .96f / Mathf.Max(.1f, model.sizeMeters.z));
            float scale = Mathf.Min(fit, .95f + .10f * Hash01(building.Id, 1));   // 크기 ±5%
            float yaw = Mathf.Atan2(plan.Facing.x, plan.Facing.y) * Mathf.Rad2Deg + DoorYaw(model, city);
            local = Matrix4x4.TRS(new Vector3(c.x * cell, surfaceAt(c.x, c.y), c.y * cell), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale);
            if (MirrorFor(building, city, config, model, local)) local *= FlipX;
            heightMeters = model.sizeMeters.y * scale;
            return true;
        }


        /// <summary>
        /// 여러 칸 건물인가 — 생성기 v5 이상에서 OSM 외곽선 자체가 2칸 이상인 건물(<see cref="BuildingPlan.Outline"/>이 있다 · 한 칸 두 채가 아닌 것).
        /// 1칸 OSM 건물에 앞마당 한 칸을 붙인 것 · 생성기가 채운 건물(v6) · v4 이하는 옛 규칙(바닥 안에 모델 하나 · 1.1배까지).
        /// </summary>
        public static bool IsBig(Building building, CityLayout city)
        {
            if (city == null || building.Id >= city.Buildings.Count || building.Slot != 0) return false;
            BuildingPlan plan = city.Buildings[building.Id];
            if (!BuildingTypes.IsOutlineBuilding(plan, city)) return false;
            if (plan.Type == BuildingType.ParkingTower) return true;   // 주차 타워는 한 칸이어도 외곽선 돌출(층 · 옥상 주차)
            if (building.IsMultiPart) return true;
            return building.Footprint.width * building.Footprint.height > 1;
        }

        public enum BigLook { NotBig = 0, SingleModel = 1, Extrude = 2 }

        /// <summary>
        /// 여러 칸 건물을 어떻게 그리나(2026-12-18 2차 · 사람 지시 — 같은 모델을 바둑판처럼 깔지 않는다):
        /// 그 종류의 기존 모델 하나를 세 축 같은 배율 <c>osmTileMaxScale</c>(1.3)배까지 늘여 외곽선 사각형 하나 안에 놓았을 때 외곽선 넓이의
        /// <c>osmTileCoverTarget</c>(70%) 이상을 덮으면 그 모델 하나(<see cref="BigLook.SingleModel"/>), 아니면 OSM 외곽선을 세운 돌출 건물(<see cref="BigLook.Extrude"/>).
        /// 외곽선 넓이 = OSM 다각형을 건물 칸 안으로 자른 넓이(다각형이 없으면 칸 넓이). 다각형이 없어 돌출 건물을 못 만들면 가장 많이 덮는 모델 하나(덮임 미달이어도).
        /// 모델은 <c>osmTileMinScale</c>보다 작게는 안 줄인다. 정면은 건물 정면(도로 쪽) 또는 그와 직각.
        /// </summary>
        public static BigLook BigDecision(Building building, CityLayout city, SimConfig config, Func<float, float, float> surfaceAt,
                                          out MeshyModel model, out Matrix4x4 local, out float cover, out float scale)
        {
            model = null;
            local = default;
            cover = 0f;
            scale = 0f;
            if (!IsBig(building, city)) return BigLook.NotBig;
            BuildingPlan plan = city.Buildings[building.Id];
            float cell = config.CellSizeMeters;
            var pieces = ExtrudeGeometry.Pieces(plan, building, out _);
            if (plan.Type == BuildingType.ParkingTower && pieces != null && pieces.Count > 0) return BigLook.Extrude;   // 2026-12-19 2차
            float outlineArea = pieces != null && pieces.Count > 0 ? ExtrudeGeometry.Area(pieces) * cell * cell : 0f;
            if (outlineArea <= 0f) foreach (RectInt r in building.Parts) outlineArea += r.width * r.height * cell * cell;
            string[] ids = BuildingTypes.ModelIds(plan.Type);
            float facingYaw = Mathf.Atan2(plan.Facing.x, plan.Facing.y) * Mathf.Rad2Deg;
            float bestScore = float.MinValue;
            RectInt bestRect = building.Footprint;
            float bestYaw = facingYaw;
            if (ids != null)
                for (int v = 0; v < ids.Length; v++)
                {
                    MeshyModel m = MeshyLibrary.Get(ids[v]);
                    if (m == null) continue;
                    for (int turn = 0; turn < 2; turn++)
                    {
                        float yaw = facingYaw + 90f * turn;
                        bool swap = Mathf.Abs(Mathf.Round(yaw / 90f)) % 2 == 1;
                        float wx = swap ? m.sizeMeters.z : m.sizeMeters.x, wz = swap ? m.sizeMeters.x : m.sizeMeters.z;
                        foreach (RectInt part in building.Parts)
                        {
                            float s = Mathf.Min(config.OsmTileMaxScale, part.width * cell * .96f / wx, part.height * cell * .96f / wz);
                            if (s < config.OsmTileMinScale) continue;
                            float c = wx * wz * s * s / outlineArea;
                            float score = c - .03f * v - .01f * turn;
                            if (score <= bestScore) continue;
                            bestScore = score; model = m; bestRect = part; bestYaw = yaw; cover = c; scale = s;
                        }
                    }
                }
            bool extrudable = pieces != null && pieces.Count > 0;
            if (model != null && (cover >= config.OsmTileCoverTarget || !extrudable))
            {
                Vector2 c = bestRect.center;
                // 생성기 v7(2026-12-19) — 모델 정면(현관)에서 보도까지 곧은 보행로가 없으면 모델 하나 대신 돌출 건물(입구를 보행로가 되는 벽에 단다).
                local = Matrix4x4.TRS(new Vector3(c.x * cell, surfaceAt(c.x, c.y), c.y * cell), Quaternion.Euler(0f, bestYaw + DoorYaw(model, city), 0f), Vector3.one * scale);
                if (MirrorFor(building, city, config, model, local)) local *= FlipX;
                if (extrudable && city.GeneratorVersion >= 7 && !SingleModelAccess(building, city, config, model, local)) { model = null; local = default; return BigLook.Extrude; }
                return BigLook.SingleModel;
            }
            model = null;
            return extrudable ? BigLook.Extrude : BigLook.SingleModel;
        }

        /// <summary>큰 건물을 모델 하나로 그릴 때 그 정면(현관)에서 보도까지 곧은 보행로가 있나(생성기 v7 · <see cref="BuildingAccess.TraceWalkway"/>).</summary>
        private static bool SingleModelAccess(Building building, CityLayout city, SimConfig config, MeshyModel model, Matrix4x4 local)
        {
            Dictionary<int, bool> known;
            lock (SingleAccessCache)
            {
                if (!SingleAccessCache.TryGetValue(city, out known)) SingleAccessCache.Add(city, known = new Dictionary<int, bool>());
                if (known.TryGetValue(building.Id, out bool cached)) return cached;
            }
            bool ok = SingleModelAccessUncached(building, city, config, model, local);
            lock (SingleAccessCache) known[building.Id] = ok;
            return ok;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CityLayout, Dictionary<int, bool>> SingleAccessCache = new();

        private static bool SingleModelAccessUncached(Building building, CityLayout city, SimConfig config, MeshyModel model, Matrix4x4 local)
        {
            float cell = config.CellSizeMeters;
            Vector2 door = ModelDoorPoint(model, local, cell, UsesDoorTable(city), out Vector2 forward);
            int[] occ = CityEntrances.OccupancyOf(city);
            RoadField field = RoadGeometry.FieldOf(city, cell);
            return BuildingAccess.TraceWalkway(field, door + forward * (.05f / cell), forward, config.CityWalkwayWidthMeters * .5f, cell,
                BuildingAccess.MaxWalkwayMeters(city.Buildings[building.Id].Type, config, city.GeneratorVersion),
                p => CityEntrances.AccessBlocked(city, occ, building.Id, p), out _);
        }

        /// <summary>깊이 2칸 · 폭 1칸 주택 · 저층 · 중층 상가(생성기 v3)는 앞집 + 뒷집 둘을 그린다.</summary>
        public static bool HasBackHouse(BuildingPlan plan, CityLayout city)
        {
            // v4(OSM 조각)는 바닥이 실제 건물 모양이라 뒷집을 안 그린다 — 생성기 v6이 빈 블록에 v3 대지 규칙으로 채운 건물만 v3처럼 앞집 + 뒷집.
            // v7(2026-12-19)은 뒷집을 안 그린다 — 앞집에 막혀 보도로 가는 곧은 길이 없다(「길 있음」 새 정의). 채운 대지는 한 칸 · 한 겹.
            if (city == null || (city.GeneratorVersion != 3 && !(city.GeneratorVersion == 6 && plan.Origin == BuildingOrigin.Filled))) return false;
            if (plan.Type is not (BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa or BuildingType.ShopLow or BuildingType.ShopMid)) return false;
            bool sideways = plan.Facing.x != 0;
            return (sideways ? plan.Footprint.height : plan.Footprint.width) == 1 && (sideways ? plan.Footprint.width : plan.Footprint.height) == 2;
        }

        /// <summary>뒷집 모델 자리 — 대지 뒤 칸 가운데, 앞집과 다른 모델(변형 + 1 · 같은 길가 반복 규칙 바깥이라 모델 목록에서 다음 것). 앞집과 같은 방향을 본다.</summary>
        public static bool TryBackModelPlacement(Building building, CityLayout city, SimConfig config, Func<float, float, float> surfaceAt,
                                                 out MeshyModel model, out Matrix4x4 local)
        {
            model = null;
            local = default;
            if (city == null || building.Id >= city.Buildings.Count) return false;
            BuildingPlan plan = city.Buildings[building.Id];
            if (!HasBackHouse(plan, city)) return false;
            string[] ids = BuildingTypes.ModelIds(plan.Type);
            if (ids == null || ids.Length < 2) return false;
            string frontId = plan.ModelId;
            string id = null;
            for (int step = 1; step <= ids.Length && id == null; step++)
            {
                string candidate = ids[(plan.Variant + step + building.Id % 2) % ids.Length];
                if (candidate != frontId) id = candidate;
            }
            model = id != null ? MeshyLibrary.Get(id) : null;
            if (model == null) return false;
            float cell = config.CellSizeMeters;
            bool sideways = plan.Facing.x != 0;
            float acrossMeters = (sideways ? building.Footprint.height : building.Footprint.width) * cell;
            float fit = Mathf.Min(1.1f, acrossMeters * .96f / Mathf.Max(.1f, model.sizeMeters.x), cell * .96f / Mathf.Max(.1f, model.sizeMeters.z));
            float scale = Mathf.Min(fit, .90f + .10f * Hash01(building.Id, 7));
            Vector2 c = building.Footprint.center - new Vector2(plan.Facing.x, plan.Facing.y) * .5f;
            float yaw = Mathf.Atan2(plan.Facing.x, plan.Facing.y) * Mathf.Rad2Deg + DoorYaw(model, city);
            local = Matrix4x4.TRS(new Vector3(c.x * cell, surfaceAt(c.x, c.y), c.y * cell), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale);
            if (IsMirrored(building)) local *= FlipX;
            return true;
        }

        /// <summary>불꽃 · 연기를 얹을 높이(m) — 모델이면 그 높이의 0.9(지붕 · 윗층), 아니면 상자 높이.</summary>
        public float FlameHeightMeters(Building building, CityLayout city, Func<float, float, float> surfaceAt)
        {
            if (ModelsEnabled && extrude.IsExtruded(building.Id) && building.State != BuildingState.Collapsed) return extrude.HeightOf(building.Id) * .9f;
            if (ModelsEnabled && TryModelPlacement(building, city, config, surfaceAt, out _, out _, out float h)) return h * .9f;
            return HeightMeters(building, config);
        }

        /// <summary>겉모습 — 주택(주택가 낮은 건물) · 상가(도심 낮은 건물 · 주택가 고층) · 도심 큰 건물(도심 고층 · 초고층) · 잔해.</summary>
        public static Look LookOf(Building building, CityLayout city)
        {
            if (building.State == BuildingState.Collapsed) return Look.Rubble;
            bool downtown = city != null && city.ZoneAt(Mathf.FloorToInt(building.Center.x), Mathf.FloorToInt(building.Center.y)) == CityZone.Downtown;
            if (building.Height == BuildingHeight.Low) return downtown ? Look.Shop : Look.House;
            return downtown ? Look.Downtown : Look.Shop;
        }

        /// <summary>벽이 탄 정도(0~1) — 세기와 세기 100에 머문 분의 평균. 타지 않으면 0.</summary>
        public static float Scorch(Building building, SimConfig config) =>
            building.IsBurning
                ? Mathf.Clamp01(.5f * building.Intensity / 100f + .5f * building.MinutesAtFull / config.BuildingCollapseGameMinutes)
                : 0f;

        public static int DarkStepOf(Building building, SimConfig config) =>
            Mathf.Clamp(Mathf.RoundToInt(Scorch(building, config) * DarkSteps), 0, DarkSteps);

        /// <summary>
        /// 지형 좌표계(격자 칸 × 칸 크기 · 높이 m)에서 상자 행렬 — 바닥 사각형 그대로, 바닥은 baseY(지형 표면), 높이는 실제 m.
        /// 메시 경계를 그 상자에 맞춰 늘인다(어떤 메시든 바닥 가운데 · 바닥면이 맞는다).
        /// </summary>
        public static Matrix4x4 LocalMatrix(RectInt footprint, float baseY, float heightMeters, float cellSize, Bounds mesh)
        {
            Vector3 size = new(footprint.width * cellSize, heightMeters, footprint.height * cellSize);
            Vector3 center = new((footprint.xMin + footprint.width * .5f) * cellSize, baseY, (footprint.yMin + footprint.height * .5f) * cellSize);
            Vector3 meshSize = new(Mathf.Max(1e-4f, mesh.size.x), Mathf.Max(1e-4f, mesh.size.y), Mathf.Max(1e-4f, mesh.size.z));
            Vector3 scale = new(size.x / meshSize.x, size.y / meshSize.y, size.z / meshSize.z);
            Vector3 pivot = new(mesh.center.x, mesh.min.y, mesh.center.z);
            return Matrix4x4.TRS(center, Quaternion.identity, scale) * Matrix4x4.Translate(-pivot);
        }

        /// <summary>화면 사각형 · 가까운 깊이가 가림 대상 앞을 덮나(나무 가림과 같은 규칙 — 겹치고 앞에 있다).</summary>
        public static bool Occludes(Rect building, float buildingNear, TreeScatter.OcclusionTarget target) =>
            building.Overlaps(target.Pixels) && buildingNear < target.Depth;

        /// <summary>
        /// 가림 대상을 덮는 고층 · 초고층(타는 건물 자신은 빼고 — 자기 앞을 가리지 않는다). project가 건물의 화면 사각형과 깊이를 준다.
        /// </summary>
        public static void CollectFaded(IReadOnlyList<Building> all, Func<Building, (bool ok, Rect rect, float near, float far)> project,
                                        IReadOnlyList<TreeScatter.OcclusionTarget> targets, HashSet<int> output)
        {
            output.Clear();
            if (targets == null || targets.Count == 0) return;
            foreach (Building b in all)
            {
                if (b.Height == BuildingHeight.Low || b.State == BuildingState.Collapsed) continue;
                var p = project(b);
                if (!p.ok) continue;
                foreach (TreeScatter.OcclusionTarget target in targets)
                    if (Occludes(p.rect, p.near, target)) { output.Add(b.Id); break; }
            }
        }

        // ── 그리기 ────────────────────────────────────────────────────

        /// <summary>
        /// 상자를 그린다. unitTargets = 고른 장비 화면 사각형(나무 가림이 만든 것), cursor = 커서(없으면 null).
        /// 타는 건물 화면 사각형은 여기서 더한다.
        /// </summary>
        public void Draw(Camera camera, int layer, Transform terrain, BuildingFires fires, CityLayout city,
                         Func<float, float, float> surfaceAt, IReadOnlyList<TreeScatter.OcclusionTarget> unitTargets, Vector2? cursor)
        {
            DrawnBuildings = 0;
            DrawCalls = 0;
            faded.Clear();
            if (!Enabled || !Bound || fires == null || camera == null || config == null || palette == null) return;
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Buildings);
            float cell = config.CellSizeMeters;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;

            (bool ok, Rect rect, float near, float far) Project(Building b)
            {
                if (ModelsEnabled && extrude.IsExtruded(b.Id))
                {
                    bool inView = TreeScatter.TryProjectBounds(camera, extrude.BoundsOf(b.Id), toWorld, out Rect er, out float en, out float ef);
                    return (inView, er, en, ef);
                }
                if (ModelsEnabled && city != null && city.GeneratorVersion >= 2 &&
                    TryModelPlacement(b, city, config, surfaceAt, out MeshyModel model, out Matrix4x4 local, out _))
                {
                    Mesh lod0 = model.Lod(0);
                    bool fits = TreeScatter.TryProjectBounds(camera, lod0.bounds, toWorld * local * model.MeshToModel(0), out Rect r, out float n0, out float f0);
                    return (fits, r, n0, f0);
                }
                Mesh mesh = meshes[(int)b.Height];
                Matrix4x4 m = toWorld * LocalMatrix(b.Footprint, surfaceAt(b.Center.x, b.Center.y), HeightMeters(b, config), cell, mesh.bounds);
                bool ok = TreeScatter.TryProjectBounds(camera, mesh.bounds, m, out Rect rect, out float near, out float far);
                return (ok, rect, near, far);
            }

            targets.Clear();
            if (unitTargets != null) targets.AddRange(unitTargets);
            if (cursor is Vector2 pointer)
                targets.Add(new TreeScatter.OcclusionTarget(new Rect(pointer.x - CursorHalfPixels, pointer.y - CursorHalfPixels,
                    CursorHalfPixels * 2f, CursorHalfPixels * 2f), float.PositiveInfinity));
            if (fires.BurningCount > 0)
                foreach (Building b in fires.All)
                    // 깊이 = 타는 건물의 가까운 쪽 — 먼 쪽을 쓰면 타는 건물 <b>뒤</b>의 높은 건물까지 잘려 회색 판처럼 보였다(2026-12-23).
                    if (b.IsBurning && Project(b) is { ok: true } p) targets.Add(new TreeScatter.OcclusionTarget(p.rect, p.near));
            CollectFaded(fires.All, b => b.IsBurning ? default : Project(b), targets, faded);

            foreach (List<Matrix4x4> list in batches.Values) list.Clear();
            batchKeys.Clear();
            modelBatcher.Clear();
            detailBatcher.Clear();
            shadowBatcher.Clear();
            fadedBatcher.Clear();
            decals.Clear();
            DrawnModels = 0;
            DrawnExtruded = 0;
            Array.Clear(SootedDrawn, 0, SootedDrawn.Length);
            bool models = ModelsEnabled && city != null && city.GeneratorVersion >= 2;
            Vector3 cameraAt = camera.transform.position;
            // 원본 예산(2026-12-14 측정) — 원본 한 채 ≈ 12µs. 가까운 줌은 지평선까지 보여 문턱(28px)만으로는 2,276채(45.8ms)가 원본이 됐다.
            // 화면에 가장 크게 보이는 DetailBudget채까지만 원본, 나머지는 상자 — 가까이 본 건물은 늘 원본이다.
            float detailCutoff = 0f;
            int total = fires.All.Count;
            if (placedModel.Length < total) { placedModel = new MeshyModel[total]; placedMatrix = new Matrix4x4[total]; placedPixels = new float[total]; }
            if (models)
            {
                pixelBuffer.Clear();
                EnsureStaticPlacements(fires, city, surfaceAt);
                for (int i = 0; i < total; i++)
                {
                    placedModel[i] = null;
                    MeshyModel m = staticModel[i];
                    if (m == null) continue;
                    if (fires.All[i].State == BuildingState.Collapsed && !(CollapseOverride != null && CollapseOverride(fires.All[i].Id) >= 0f)) continue;
                    Matrix4x4 p = toWorld * staticLocal[i];
                    float px = MeshyLibrary.ProjectedPixels(cameraAt, camera.fieldOfView, camera.pixelHeight, p.MultiplyPoint3x4(Vector3.up * m.sizeMeters.y * .5f), m.sizeMeters.magnitude);
                    placedModel[i] = m;
                    placedMatrix[i] = p;
                    placedPixels[i] = px;
                    if (px >= MeshyLibrary.DetailPixels)
                    {
                        pixelBuffer.Add(px);
                        if (staticExtraModel[i] != null)   // 뒷집 · 큰 건물의 나머지 모델도 원본 상한(DetailBudget)에 센다 — 원본이 늘어 프레임이 느려지지 않게
                            for (int t = 0; t < staticExtraModel[i].Length; t++) pixelBuffer.Add(px);
                    }
                }
                if (pixelBuffer.Count > DetailBudget)
                {
                    pixelBuffer.Sort();
                    detailCutoff = pixelBuffer[pixelBuffer.Count - DetailBudget];
                }
            }
            for (int index = 0; index < total; index++)
            {
                Building b = fires.All[index];
                if (models && extrude.IsExtruded(index))
                {
                    // 돌출 건물 — 값만 넘기고 묶음 메시가 한꺼번에 그린다. 무너지면 12% 높이로 눌린 채 남는다(잔해 상자 대신).
                    float collapseNow = b.State != BuildingState.Collapsed ? 0f : CollapseOverride != null && CollapseOverride(b.Id) is float co && co >= 0f ? co : 1f;
                    float soot = SootOverride != null && SootOverride(b.Id) is float so && so >= 0f ? Mathf.Clamp01(so) : DarkStepOf(b, config) / (float)DarkSteps;
                    extrude.SetState(b.Id, soot, collapseNow, b.Id == HighlightId, faded.Contains(b.Id) ? CutAwayMeters : 0f);
                    if (soot > 0f) SootedDrawn[0]++;
                    DrawnBuildings++;
                    DrawnExtruded++;
                    continue;
                }
                if (models && placedModel[index] is MeshyModel model)
                {
                    Matrix4x4 placement = placedMatrix[index];
                    float pixels = placedPixels[index];
                    float collapse = b.State == BuildingState.Collapsed && CollapseOverride != null ? CollapseOverride(b.Id) : -1f;
                    if (collapse >= 0f)
                    {
                        // 무너지는 중 — 모델이 아래로 내려앉으며 납작해진다(Y 1 → 0.12 · 앞쪽이 먼저). 불 효과가 먼지를 일으킨다.
                        float e = collapse * collapse * (3f - 2f * collapse);
                        placement *= Matrix4x4.Scale(new Vector3(1f + .06f * e, Mathf.Lerp(1f, .12f, e), 1f + .06f * e));
                    }
                    // 원본(v2 모델) → 문턱 · 예산 밖이면 임포스터(2026-12-16 · 옛 면 10% 중간 단계는 없앴다) → 아주 작으면 상자.
                    int lod = MeshyLibrary.LodFor(model, pixels);
                    if (lod == 0 && pixels < detailCutoff) lod = MeshyLibrary.DemotedLod(model, pixels);
                    bool fade = faded.Contains(b.Id);
                    int tint = Mathf.FloorToInt(Hash01(b.Id, 2) * 3f) % 3;
                    if (fade)
                    {
                        // 잘라 보이기 — 낮은 상자(단계 2)로. 반투명이 아니라 도로 · 장비 위에 아무것도 안 겹친다.
                        float tall = model.sizeMeters.y * placement.GetColumn(1).magnitude;
                        Matrix4x4 plainPlacement = staticMirror[index] ? placement * FlipX : placement;
                        Matrix4x4 low = plainPlacement * Matrix4x4.Scale(new Vector3(1f, Mathf.Min(1f, CutAwayMeters / Mathf.Max(.1f, tall)), 1f));
                        modelBatcher.Add(model, 2, low, ModelMaterial(model, 2, DarkOf(b), false, b.Id == HighlightId, 2, false));
                        if (staticExtraModel[index] is MeshyModel[] cutExtras)   // 큰 건물 · 뒷집도 같이 낮게
                            for (int t = 0; t < cutExtras.Length; t++)
                            {
                                Matrix4x4 ep = toWorld * staticExtraLocal[index][t];
                                float et = cutExtras[t].sizeMeters.y * ep.GetColumn(1).magnitude;
                                Matrix4x4 eplain = staticMirror[index] ? ep * FlipX : ep;
                                modelBatcher.Add(cutExtras[t], 2, eplain * Matrix4x4.Scale(new Vector3(1f, Mathf.Min(1f, CutAwayMeters / Mathf.Max(.1f, et)), 1f)),
                                    ModelMaterial(cutExtras[t], 2, DarkOf(b), false, b.Id == HighlightId, 2, false));
                            }
                        DrawnBuildings++;
                        DrawnModels++;
                        continue;
                    }
                    bool mirrored = staticMirror[index];
                    // 뒤집힌 건물의 상자(단계 2)는 뒤집지 않는다(상자는 좌우 대칭 · 뒤집으면 면이 안팎으로 보인다).
                    Matrix4x4 plain = mirrored ? placement * FlipX : placement;
                    Material material = ModelMaterial(model, lod, DarkOf(b), false, b.Id == HighlightId, tint, mirrored && lod == 0);
                    if (DarkOf(b) > 0) SootedDrawn[Mathf.Clamp(lod, 0, 2)]++;
                    if (lod == 0)
                    {
                        // 원본(v2 모델 3~8만 면)은 그림자를 안 드리우고 같은 자리 상자(단계 2)가 그림자만 드리운다 — 그림자 패스의 면을 상자 12개로(2026-12-14).
                        detailBatcher.Add(model, 0, placement, material);
                        shadowBatcher.Add(model, 2, plain);
                        if (collapse < 0f) decals.Add(model.id, placement, DarkOf(b));   // 무너지는 중에는 뺀다
                    }
                    else if (lod == 1)
                    {
                        // 임포스터 판 — 뒤집힌 건물은 셰이더가 행렬의 손잡이(방향)를 읽어 그림을 좌우로 뒤집는다. 판은 그림자를 안 드리우고 같은 자리 상자가 대신 드리운다.
                        modelBatcher.Add(model, 1, placement, material);
                        shadowBatcher.Add(model, 2, plain);
                    }
                    else modelBatcher.Add(model, 2, plain, material);
                    if (staticExtraModel[index] is MeshyModel[] extras)
                    {
                        // 뒷집 · 큰 건물의 나머지 모델 — 같은 단계로 그린다(건물 하나의 일부 · 같이 타고 같이 어두워지고 같이 무너진다).
                        bool big = staticTiled[index];
                        for (int t = 0; t < extras.Length; t++)
                        {
                            MeshyModel back = extras[t];
                            Matrix4x4 backPlacement = toWorld * staticExtraLocal[index][t];
                            if (collapse >= 0f)
                            {
                                float e = collapse * collapse * (3f - 2f * collapse);
                                backPlacement *= Matrix4x4.Scale(new Vector3(1f + .06f * e, Mathf.Lerp(1f, .12f, e), 1f + .06f * e));
                            }
                            Matrix4x4 backPlain = mirrored ? backPlacement * FlipX : backPlacement;
                            Material backMaterial = ModelMaterial(back, lod, DarkOf(b), false, b.Id == HighlightId, tint, mirrored && lod == 0);
                            // 뒷집 그림자는 앞집 상자가 드리운 것으로 갈음한다(그림자 패스 비용). 큰 건물은 모델마다 그림자 상자(외곽선 전체가 그림자를 드리우게).
                            if (lod == 0) { detailBatcher.Add(back, 0, backPlacement, backMaterial); if (big) shadowBatcher.Add(back, 2, backPlain); }
                            else if (lod == 1) { modelBatcher.Add(back, 1, backPlacement, backMaterial); if (big) shadowBatcher.Add(back, 2, backPlain); }
                            else modelBatcher.Add(back, 2, backPlain, backMaterial);
                            if (lod == 0 && collapse < 0f) decals.Add(back.id, backPlacement, DarkOf(b));   // 덧붙임(위 if 사슬 밖)
                        }
                    }
                    DrawnBuildings++;
                    DrawnModels++;
                    continue;
                }
                int meshIndex = b.State == BuildingState.Collapsed ? 3 : (int)b.Height;
                Mesh mesh = meshes[meshIndex] ?? meshes[0];
                float boxHeight = faded.Contains(b.Id) ? Mathf.Min(CutAwayMeters, HeightMeters(b, config)) : HeightMeters(b, config);
                Matrix4x4 m = toWorld * LocalMatrix(b.Footprint, surfaceAt(b.Center.x, b.Center.y), boxHeight, cell, mesh.bounds);
                int key = ((((meshIndex * 4 + (int)LookOf(b, city)) * (DarkSteps + 1)) + DarkOf(b)) * 2) * 2 +
                          (b.Id == HighlightId ? 1 : 0);
                if (!batches.TryGetValue(key, out List<Matrix4x4> list)) batches.Add(key, list = new List<Matrix4x4>());
                if (list.Count == 0) batchKeys.Add(key);
                list.Add(m);
                DrawnBuildings++;
            }

            if (DrawnExtruded > 0) DrawCalls += extrude.Draw(layer, toWorld, camera);
            if (DrawnModels > 0)
            {
                DrawCalls += modelBatcher.Flush(layer);
                DrawCalls += detailBatcher.Flush(layer, ShadowCastingMode.Off, camera);   // 원본은 그림자 없음 — 시야 밖은 안 넘긴다(2026-12-20)
                DrawCalls += shadowBatcher.Flush(layer, ShadowCastingMode.ShadowsOnly);
                DrawCalls += fadedBatcher.Flush(layer, ShadowCastingMode.Off);
                DrawCalls += decals.Flush(layer);
            }
            foreach (int key in batchKeys)
            {
                int lit = key % 2, fade = key / 2 % 2, rest = key / 4;
                int dark = rest % (DarkSteps + 1); rest /= DarkSteps + 1;
                int look = rest % 4, meshIndex = rest / 4;
                Mesh mesh = meshes[meshIndex] ?? meshes[0];
                List<Matrix4x4> list = batches[key];
                for (int sub = 0; sub < Mathf.Min(2, mesh.subMeshCount); sub++)
                {
                    Material material = MaterialFor((Look)look, dark, sub == 1, fade == 1, lit == 1);
                    var parameters = new RenderParams(material)
                    {
                        layer = layer,
                        shadowCastingMode = fade == 1 ? ShadowCastingMode.Off : ShadowCastingMode.On,
                        receiveShadows = true,
                        worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                    };
                    for (int offset = 0; offset < list.Count; offset += BatchSize)
                    {
                        int count = Mathf.Min(BatchSize, list.Count - offset);
                        list.CopyTo(offset, buffer, 0, count);
                        Graphics.RenderMeshInstanced(parameters, mesh, sub, buffer, count);
                        DrawCalls++;
                    }
                }
            }
        }

        /// <summary>모델 재질 변형 — 원래 재질(텍스처)에 색 변화(3단) · 탄 정도로 어둡게 · 반투명 · 밝힘을 얹는다(쓰인 조합만 만든다).</summary>
        private Material ModelMaterial(MeshyModel model, int lod, int dark, bool fade, bool lit, int tint, bool mirror)
        {
            Material source = model.Material(lod);
            if (dark == 0 && !fade && !lit && tint == 1 && !mirror) return source;
            int key = ((((dark * 2 + (fade ? 1 : 0)) * 2 + (lit ? 1 : 0)) * 3 + tint) * 2) + (mirror ? 1 : 0);
            if (modelMaterials.TryGetValue((model, lod, key), out Material material) && material != null) return material;
            Color baseColor = source.HasProperty(BaseColorId) ? source.GetColor(BaseColorId) : Color.white;
            Color color = baseColor * (tint == 0 ? .9f : tint == 2 ? 1.07f : 1f);
            color = Color.Lerp(color, color * palette.BuildingScorchShade, dark / (float)DarkSteps);
            if (lit) color = Color.Lerp(color, Color.white, palette.BuildingHoverBrighten);
            color.a = fade ? palette.BuildingOccludedOpacity : 1f;
            if (fade && fadeTemplate != null)
            {
                material = new Material(fadeTemplate) { enableInstancing = true };
                Texture map = source.HasProperty("_BaseMap") ? source.GetTexture("_BaseMap") : null;
                if (map != null && material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", map);
            }
            else material = new Material(source) { enableInstancing = true };
            // 좌우 뒤집힌 모델은 행렬의 방향이 거꾸로라 앞면 · 뒷면이 바뀐다 — 컬링도 앞면으로 맞바꾼다.
            if (mirror && material.HasProperty("_Cull")) material.SetFloat("_Cull", 1f);
            material.name = $"{source.name} d{dark}{(fade ? " Fade" : "")}{(lit ? " Lit" : "")} t{tint}{(mirror ? " Mirror" : "")}";
            material.SetColor(BaseColorId, color);
            modelMaterials[(model, lod, key)] = material;
            return material;
        }

        private Material MaterialFor(Look look, int dark, bool roof, bool fade, bool lit = false)
        {
            int key = ((((int)look * (DarkSteps + 1) + dark) * 2 + (roof ? 1 : 0)) * 2 + (fade ? 1 : 0)) * 2 + (lit ? 1 : 0);
            if (materials.TryGetValue(key, out Material material) && material != null) return material;
            Color color = palette.BuildingColor(look);
            if (roof) color *= palette.BuildingRoofShade;
            color = Color.Lerp(color, color * palette.BuildingScorchShade, dark / (float)DarkSteps);
            if (lit) color = Color.Lerp(color, Color.white, palette.BuildingHoverBrighten);
            color.a = fade ? palette.BuildingOccludedOpacity : 1f;
            Material source = fade && fadeTemplate != null ? fadeTemplate : template;
            material = new Material(source) { name = $"Building {look} {(roof ? "Roof" : "Wall")} {dark}{(fade ? " Fade" : "")}{(lit ? " Lit" : "")}", enableInstancing = true };
            material.SetColor(BaseColorId, color);
            materials[key] = material;
            return material;
        }
    }
}
