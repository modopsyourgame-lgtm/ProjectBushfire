using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 풀(B2 · 2026-12-15) — 4×4칸 묶음마다 풀 포기 자리를 한 번 만들어 두고 인스턴싱으로 그린다. 포기마다 0~1 순번이 있어
    /// 가까우면 다, 멀면 순번이 작은 것만(셰이더가 매끈하게 줄인다). 도로 · 보도 · 물 · 건물 칸에는 안 놓는다.
    /// 타는지 · 눈인지는 셰이더가 지형 칸 텍스처에서 읽으므로 판이 진행돼도 다시 만들지 않는다. 시뮬은 모른다.
    /// </summary>
    public sealed class GrassField
    {
        public const int ChunkCells = 4;
        /// <summary>포기 하나가 차지하는 땅(m²) — 흔들어 놓는 격자 간격의 제곱.</summary>
        public const float SpacingMeters = 1.0f;
        /// <summary>장식 덤불(grass_clump) 하나당 풀 칸 수(임시).</summary>
        private const int CellsPerClumpDecoration = 3;
        private const int Batch = 1023;
        private static readonly int RankId = Shader.PropertyToID("_Rank");

        private sealed class Part
        {
            public Matrix4x4[] matrices;
            public MaterialPropertyBlock block;
            public float firstRank;
        }

        private sealed class Chunk
        {
            public readonly List<Part> parts = new();
            public readonly List<(Matrix4x4 matrix, Vector2Int cell)> clumps = new();
            public Vector3 centre;
            public int count;
        }

        private readonly Dictionary<Vector2Int, Chunk> chunks = new();
        private readonly List<(Vector2Int key, float nearest, float density)> visibleChunks = new();
        private readonly List<Vector2Int> missingChunks = new();
        /// <summary>배경 스레드에서 만드는 중인 묶음(2026-12-20) — 끝나면 다음 그리기가 그릴 묶음으로 바꾼다.</summary>
        private readonly Dictionary<Vector2Int, Task<ChunkData>> pending = new();
        private readonly List<Vector2Int> finished = new();
        private readonly Dictionary<Vector2Int, int> lastUsed = new();
        private readonly List<Vector2Int> evict = new();
        /// <summary>지형 · 길 · 밀도가 바뀌면 오른다 — 그 전에 시작한 배경 계산의 결과는 버린다.</summary>
        private int generation;
        private int frame;

        /// <summary>
        /// 이 진하기(0~1 · 거리로 줄인 풀 비율) 이상인 묶음은 아직 없으면 그 프레임에 여러 코어로 만들고, 아래면 배경 스레드에서 만들어 둔다(다 될 때까지 안 그린다).
        /// 아래인 묶음은 카메라에서 멀어(약 400m) 풀이 1/4 이하만 · 한두 화소로 그려지는 자리다. 렌더러가 <see cref="SimConfig"/>에서 넣는다.
        /// </summary>
        public float BuildNowDensity { get; set; } = .25f;
        /// <summary>만들어 둔 묶음 수 상한 — 넘으면 오래 안 쓴 것부터 버린다(다시 필요하면 같은 자리로 다시 만든다). 렌더러가 넣는다.</summary>
        public int CacheLimit { get; set; } = 900;
        /// <summary>배경 계산을 한꺼번에 몇 개까지 맡기나 — 일꾼 하나에 셋(밀린 일이 많으면 카메라가 옮겨 가도 옛 자리 일부터 한다).</summary>
        private static int MaxPending => BackgroundWorkerCount * 3;

        /// <summary>
        /// 미리 만들 지점(격자 좌표 · 2026-12-20 성능 작업) — 렌더러가 프레임마다 화면 가운데 · 커서 아래 지표를 넣는다. 이 둘레
        /// <see cref="PrefetchMeters"/> 안의 묶음을 그리기 전에 배경에서 만들어 두어, 한 번에 확 확대해도 그 프레임에 계산이 몰리지 않게 한다.
        /// 자리는 그릴 때 만드는 것과 같은 함수(<see cref="ComputeChunk"/>)라 그림은 같다.
        /// </summary>
        public readonly List<Vector2> PrefetchPoints = new();
        /// <summary>미리 만들 반경(m · 임시값 — SimConfig grassPrefetchMeters).</summary>
        public float PrefetchMeters { get; set; } = 600f;
        /// <summary>배경에서 끝난 묶음을 그릴 묶음으로 바꾸는 데 한 프레임에 쓸 시간(ms · 임시값 — SimConfig grassAttachBudgetMs). 남은 것은 다음 프레임.</summary>
        public float AttachBudgetMs { get; set; } = 1.5f;
        private readonly List<(Vector2Int key, float distance)> prefetchKeys = new();

        /// <summary>마지막 <see cref="Draw"/>가 새로 만든 묶음 수(측정용).</summary>
        public int BuiltChunksLastFrame { get; private set; }
        /// <summary>지금까지 만든 묶음 수(측정용).</summary>
        public int BuiltChunksTotal { get; private set; }
        /// <summary>마지막 <see cref="Draw"/>에서 묶음 자리 계산(여러 코어 · 벽시계) · 그릴 묶음 만들기에 쓴 ms(측정용).</summary>
        /// <summary>배경에서 만드는 묶음이 남아 있나(검사가 할당이 가라앉길 기다릴 때).</summary>
        public bool BackgroundBusy => pending.Count > 0;
        public float ComputeMsLastFrame { get; private set; }
        public float MaterializeMsLastFrame { get; private set; }
        /// <summary>측정용 — 묶음 계산의 단계별 누적 틱(여러 스레드 합) · 켜야 잰다.</summary>
        internal static bool ProfilePhases;
        internal static long PhaseContextTicks, PhasePointTicks, PhasePlantTicks, PhaseClumpTicks;
        internal static long PredPlaza, PredLots, PredRamps, PredWalk, PredRoad, PredRiver, PredCell, PredOutside;
        private static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        private readonly List<Matrix4x4> clumpDraw = new();
        private readonly Matrix4x4[] clumpBuffer = new Matrix4x4[Batch];
        private Mesh blade;
        private Material material, clumpMaterial;
        private Mesh clumpMesh;
        private FireGrid grid;
        private float cellMeters, exaggeration = -1f;
        private Func<float, float, float> surface;
        private RoadField roads;
        private RiverSurface river;

        /// <summary>
        /// 풀잎 밀도 배율(품질 · 2026-12-16) — 0 = 풀잎 없음(장식 덤불만) · 1 = 보통(B2 값) · 1.5 = 빽빽. 자리는 최대 밀도(1.5배)로 만들어 두고
        /// 그리기가 순번 앞쪽 <c>배율 ÷ 1.5</c>만 쓴다(순번이 섞인 순서라 고르게 솎인다). 바뀌면 자리를 다시 만든다.
        /// </summary>
        public float DensityScale
        {
            get => densityScale;
            set
            {
                if (Mathf.Approximately(value, densityScale)) return;
                bool rebuild = (value > 0f) != (densityScale > 0f);
                densityScale = value;
                if (rebuild) Invalidate();
            }
        }
        private float densityScale = 1f;
        private const float BuildDensity = 1.5f;

        /// <summary>마지막 <see cref="Draw"/>가 넘긴 풀 포기 · 덤불 수.</summary>
        public int DrawnBlades { get; private set; }
        public int DrawnClumps { get; private set; }
        /// <summary>셰이더에 넘긴 흔들림 시각 — 표시 시계라 일시정지면 멈춘다.</summary>
        public float WindTime { get; private set; }

        /// <summary>검사용 — 지금까지 만든 모든 풀 포기 자리(격자 좌표).</summary>
        public IEnumerable<Vector2> PlacedPositions()
        {
            foreach (Chunk chunk in chunks.Values)
                foreach (Part part in chunk.parts)
                    foreach (Matrix4x4 m in part.matrices)
                        yield return new Vector2(m.m03, m.m23) / cellMeters;
        }

        public void Ensure(FireGrid world, float cellSize, float verticalExaggeration, Func<float, float, float> height,
                           RoadField roadField, RiverSurface water)
        {
            if (ReferenceEquals(world, grid) && Mathf.Approximately(verticalExaggeration, exaggeration)) return;
            Invalidate();
            grid = world;
            cellMeters = cellSize;
            exaggeration = verticalExaggeration;
            surface = height;
            roads = roadField;
            river = water;
        }

        public void Draw(Camera camera, int layer, Texture groundMap, Vector2 wind, float windStrength, float time,
                         float winter, float near, float far, bool visible)
        {
            DrawnBlades = DrawnClumps = 0;
            if (!visible || grid == null || camera == null || far <= 0f) return;
            EnsureAssets();
            material.SetTexture("_GroundMap", groundMap);
            material.SetVector("_MapSize", new Vector4(grid.Width * cellMeters, grid.Height * cellMeters, 0f, 0f));
            Vector2 direction = wind.sqrMagnitude > 1e-4f ? wind.normalized : Vector2.right;
            material.SetVector("_Wind", new Vector4(direction.x, direction.y, Mathf.Lerp(.5f, 1.4f, windStrength), 0f));
            WindTime = time;
            material.SetFloat("_WindTime", time);
            material.SetVector("_Fade", new Vector4(near, far, 0f, 0f));
            material.SetFloat("_Winter", winter);

            Vector3 eye = camera.transform.position;
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            float chunkMeters = ChunkCells * cellMeters;
            float ground = surface(Mathf.Clamp(eye.x / cellMeters, 0, grid.Width - 1), Mathf.Clamp(eye.z / cellMeters, 0, grid.Height - 1));
            float reach = Mathf.Sqrt(Mathf.Max(0f, far * far - (eye.y - ground) * (eye.y - ground)));
            frame++;
            CollectFinished();
            BuildInputs inputs = null;
            Prefetch(ref inputs);   // 멀리서 보고 있어도(풀이 아직 안 그려져도) 확대할 자리를 미리 만든다
            if (eye.y - ground >= far) { EvictOld(); return; }
            int minX = Mathf.Max(0, Mathf.FloorToInt((eye.x - reach) / chunkMeters)), maxX = Mathf.Min((grid.Width - 1) / ChunkCells, Mathf.FloorToInt((eye.x + reach) / chunkMeters));
            int minY = Mathf.Max(0, Mathf.FloorToInt((eye.z - reach) / chunkMeters)), maxY = Mathf.Min((grid.Height - 1) / ChunkCells, Mathf.FloorToInt((eye.z + reach) / chunkMeters));
            var parameters = new RenderParams(material) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f) };
            clumpDraw.Clear();
            // 보이는 묶음을 먼저 모으고(차례 그대로) 없는 묶음을 만든 뒤 그린다(2026-12-20 성능 작업). 전에는 그리면서 하나씩 만들어, 빠르게 확대하면
            // 한 프레임에 수십 묶음(최대 2초)이 주 스레드에 몰렸다. 진한 묶음은 그 프레임에 여러 코어로, 옅은(먼) 묶음은 배경 스레드에서 — 자리는 전과 비트까지 같다.
            visibleChunks.Clear();
            missingChunks.Clear();
            for (int cy = minY; cy <= maxY; cy++)
                for (int cx = minX; cx <= maxX; cx++)
                {
                    float gx = Mathf.Min((cx + .5f) * ChunkCells, grid.Width - 1), gy = Mathf.Min((cy + .5f) * ChunkCells, grid.Height - 1);
                    var centre = new Vector3((cx + .5f) * chunkMeters, surface(gx, gy), (cy + .5f) * chunkMeters);
                    var bounds = new Bounds(centre, new Vector3(chunkMeters, chunkMeters, chunkMeters));
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds)) continue;
                    float nearest = Mathf.Sqrt(bounds.SqrDistance(eye));
                    float density = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(near, far, nearest));
                    if (density <= 0f) continue;
                    var key = new Vector2Int(cx, cy);
                    visibleChunks.Add((key, nearest, density));
                    lastUsed[key] = frame;
                    if (chunks.ContainsKey(key)) continue;
                    if (density >= BuildNowDensity) missingChunks.Add(key);
                    else if (!pending.ContainsKey(key) && pending.Count < MaxPending)
                        pending[key] = StartBackground(key, inputs ??= MakeInputs());
                }
            BuiltChunksLastFrame = missingChunks.Count;
            if (missingChunks.Count > 0) BuildMissing(missingChunks, inputs ??= MakeInputs());
            EvictOld();
            foreach (var (key, nearest, density) in visibleChunks)
                {
                    if (!chunks.TryGetValue(key, out Chunk chunk)) continue;   // 옅은 묶음이 아직 배경에서 만드는 중
                    float shown = density * Mathf.Min(1f, densityScale / BuildDensity);
                    foreach (Part part in chunk.parts)
                    {
                        if (part.firstRank > shown) break;
                        int count = Mathf.Min(part.matrices.Length, Mathf.CeilToInt((shown - part.firstRank) * chunk.count) + 1);
                        parameters.matProps = part.block;
                        Graphics.RenderMeshInstanced(parameters, blade, 0, part.matrices, count);
                        DrawnBlades += count;
                    }
                    if (nearest < far * .75f && clumpMesh != null)
                        foreach (var (matrix, cell) in chunk.clumps)
                        {
                            var state = grid.GetCell(cell.x, cell.y).state;
                            if (state == CellState.Unburnt && winter < .5f) clumpDraw.Add(matrix);
                        }
                }
            if (clumpMesh != null && clumpDraw.Count > 0)
            {
                var clumpParameters = new RenderParams(clumpMaterial) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = parameters.worldBounds };
                for (int offset = 0; offset < clumpDraw.Count; offset += Batch)
                {
                    int count = Mathf.Min(Batch, clumpDraw.Count - offset);
                    clumpDraw.CopyTo(offset, clumpBuffer, 0, count);
                    Graphics.RenderMeshInstanced(clumpParameters, clumpMesh, 0, clumpBuffer, count);
                }
                DrawnClumps = clumpDraw.Count;
            }
        }

        /// <summary>만들어 둔 묶음을 다 버리고 돌던 배경 계산의 결과도 버린다(세대를 올린다).</summary>
        private void Invalidate()
        {
            chunks.Clear();
            pending.Clear();
            lastUsed.Clear();
            generation++;
        }

        public void Release()
        {
            Invalidate();
            Discard(blade);
            Discard(material);
            blade = null;
            material = null;
            grid = null;
            exaggeration = -1f;
        }

        private static void Discard(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        private void EnsureAssets()
        {
            if (blade == null) blade = BuildClumpBlades();
            if (material == null) material = new Material(Resources.Load<Material>("City/Grass")) { name = "Grass" };
            if (clumpMesh == null) clumpMesh = Resources.Load<Mesh>("City/GrassClump");
            if (clumpMaterial == null) clumpMaterial = Resources.Load<Material>("City/GrassClumpMaterial");
            if (clumpMaterial == null) clumpMesh = null;
        }

        /// <summary>가장 짧은 풀 포기 높이(m · 잎 0.45m × 크기 0.75) — 이보다 낮은 문 바닥은 풀에 묻힌다(입구 감사).</summary>
        public const float ShortestBladeMeters = .45f * .75f;

        private bool Plantable(Vector2 p) => GrowsAt(grid, roads, p, cellMeters) && (river == null || river.Coverage(p) < .12f);

        /// <summary>점(격자)에 풀이 나나 — 강 덮개만 빼고 <see cref="Plantable"/>과 같다(입구 감사가 부른다).</summary>
        public static bool GrowsAt(FireGrid grid, RoadField roads, Vector2 p, float cellMeters) =>
            CellAllows(grid, roads, Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y), out bool band) &&
            PointAllows(grid, roads, p, cellMeters, band, plaza: true, lots: null, ramps: null, walk: null, road: true);

        /// <summary>칸 하나만 보고 정하는 판정(<see cref="GrowsAt"/>의 앞부분) — 물 · 길 · 건물 · 땅 종류.</summary>
        private static bool CellAllows(FireGrid grid, RoadField roads, int x, int y, out bool band)
        {
            band = false;
            if (!grid.InBounds(x, y) || grid.IsWater(x, y)) return false;
            CityLayout city = grid.City;
            // 생성기 v8 — 도시 도로 칸도 보도 띠 밖은 풀밭이다(띠 · 아스팔트는 아래 거리장 판정이 뺀다). 다리 · 산지 길 칸은 전처럼 안 난다.
            band = city != null && city.SidewalkMeters > 0f && roads != null;
            if (grid.IsRoad(x, y) && !(band && city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural) && !city.IsBridge(x, y) && !city.WasWater(x, y))) return false;
            if (grid.Buildings?.AtCell(x, y) != null) return false;
            if (city != null && city.HasGround)
            {
                CityGround ground = city.GroundAt(x, y);
                // v8은 주차장 칸도 판 밖은 풀이 난다(판 · 진입로는 아래에서 뺀다) — 칸 모양으로 풀이 비는 네모를 안 남긴다.
                if (ground is CityGround.Lot or CityGround.IndustrialYard || (!band && ground is CityGround.Sidewalk or CityGround.Parking)) return false;
            }
            return true;
        }

        /// <summary>
        /// 점마다 정하는 판정(<see cref="GrowsAt"/>의 뒷부분) — 광장 · 주차장 판 · 진입로 · 보행로 · 아스팔트 거리.
        /// 거르개(plaza · lots · ramps · road)가 거짓이면 그 판정을 건너뛴다 — 그 칸 근처에 그런 것이 없어 원래 판정이 어차피 「풀이 난다」를 돌려주는 경우만
        /// 거짓으로 둔다(<see cref="MakeContext"/>). walk는 보행로 판정(<see cref="CityWalkways.OnAnyTester"/> — <see cref="CityWalkways.OnAny"/>와 같은 식) · null이면 OnAny.
        /// </summary>
        private static bool PointAllows(FireGrid grid, RoadField roads, Vector2 p, float cellMeters, bool band,
                                        bool plaza, IReadOnlyList<ParkingLot> lots, IReadOnlyList<ParkingRamp> ramps, Func<Vector2, float, bool> walk, bool road)
        {
            CityLayout city = grid.City;
            bool prof = ProfilePhases;
            long t = prof ? Now() : 0;
            if (plaza && band && city.Plazas.Count > 0 && city.PlazaDistance(p, cellMeters) < .3f) return false;   // 광장 포장
            if (prof) { long n = Now(); System.Threading.Interlocked.Add(ref PredPlaza, n - t); t = n; }
            // lots · ramps가 null이면 도시 전체(원래 판정), 목록이면 그 목록만 — 목록은 그 점에 닿을 수 있는 것을 다 담는다(MakeContext).
            if ((lots == null || lots.Count > 0 || ramps == null || ramps.Count > 0) && city != null && (city.ParkingLots.Count > 0 || city.TowerRamps.Count > 0) &&
                ((lots == null ? (band ? city.OnParkingPaving(p) : city.InParkingLot(p)) : lots.Count > 0 && CityLayout.InAnyLot(lots, p, band)) ||
                 (ramps == null ? CityEntrances.OnAnyRamp(city, p, cellMeters, band ? .3f : 1f) : ramps.Count > 0 && CityEntrances.OnAnyRampIn(ramps, p, cellMeters, band ? .3f : 1f)))) return false;   // 생성기 v6 주차장 판(외곽선대로 · 잔디 칸에도 걸친다)
            if (prof) { long n = Now(); System.Threading.Interlocked.Add(ref PredRamps, n - t); t = n; }
            if (city != null && (walk != null ? walk(p, .3f) : CityWalkways.OnAny(city, p, cellMeters, .3f))) return false;   // 생성기 v7 보행로(현관 → 보도)
            if (city != null && (city.NearRail(p, cellMeters, .3f) || city.OnRailPlatform(p, cellMeters, .3f))) return false;   // 생성기 v9 자갈길 · 승강장
            if (prof) { long n = Now(); System.Threading.Interlocked.Add(ref PredWalk, n - t); t = n; }
            if (road && roads != null)
            {
                roads.Sample(p, out float asphalt, out float outer);
                if (prof) { long n = Now(); System.Threading.Interlocked.Add(ref PredRoad, n - t); t = n; }
                if (asphalt < 1f || outer < .3f) return false;
            }
            return true;
        }

        /// <summary>
        /// 묶음 하나(4×4칸)의 판정 거르개 — 칸마다 앞부분 판정 결과와 「이 칸에 닿을 수 있는 광장 · 주차장 · 진입로 · 길이 있나」(2026-12-20 성능 작업).
        /// 거르개는 원래 판정의 범위 검사보다 넓게(여유 <see cref="GateMargin"/>칸) 잡아, 거르개가 거짓인 칸에서는 원래 판정이 반드시 「해당 없음」이다 —
        /// 그래서 <see cref="FastPlantable"/>은 <see cref="Plantable"/>과 같은 값을 낸다(<see cref="CountPlantableMismatches"/>가 잰다).
        /// </summary>
        private sealed class PlantContext
        {
            public BuildInputs In;
            public int X0, Y0;
            public readonly bool[] CellOk = new bool[ChunkCells * ChunkCells], Band = new bool[ChunkCells * ChunkCells],
                Plaza = new bool[ChunkCells * ChunkCells], Road = new bool[ChunkCells * ChunkCells];
            /// <summary>이 묶음(+ 여유)에 닿을 수 있는 주차장 · 진입로만(원래 판정은 도시 전체를 훑는다).</summary>
            public readonly List<ParkingLot> Lots = new();
            public readonly List<ParkingRamp> Ramps = new();
        }

        /// <summary>
        /// 묶음 계산에 쓰는 입력을 한 번에 붙잡아 둔다 — 배경 스레드가 도는 동안 주 스레드가 지형 · 길을 바꿔도(과장 F5 등) 섞이지 않게.
        /// 그런 일이 있으면 세대가 올라 그 결과는 버린다.
        /// </summary>
        private sealed class BuildInputs
        {
            public FireGrid Grid;
            public RoadField Roads;
            public RiverSurface River;
            public Func<float, float, float> Surface;
            public float CellMeters, DensityScale;
            public int Generation;
            public List<ParkingRamp> AllRamps;
            public Func<Vector2, float, bool> Walk;
        }

        private BuildInputs MakeInputs()
        {
            CityLayout city = grid.City;
            return new BuildInputs
            {
                Grid = grid, Roads = roads, River = river, Surface = surface, CellMeters = cellMeters, DensityScale = densityScale, Generation = generation,
                AllRamps = city != null ? CityEntrances.AllRamps(city).ToList() : new List<ParkingRamp>(),
                Walk = city != null ? CityWalkways.OnAnyTester(city, cellMeters) : null,
            };
        }

        private const float GateMargin = .05f;

        private static PlantContext MakeContext(int cx, int cy, BuildInputs input)
        {
            var ctx = new PlantContext { In = input, X0 = cx * ChunkCells, Y0 = cy * ChunkCells };
            FireGrid world = input.Grid;
            CityLayout city = world.City;
            for (int j = 0; j < ChunkCells; j++)
                for (int i = 0; i < ChunkCells; i++)
                {
                    int x = ctx.X0 + i, y = ctx.Y0 + j, k = j * ChunkCells + i;
                    ctx.CellOk[k] = CellAllows(world, input.Roads, x, y, out bool band);
                    ctx.Band[k] = band;
                    if (!ctx.CellOk[k]) continue;
                    ctx.Plaza[k] = city != null && city.NearPlaza(x, y);
                    ctx.Road[k] = input.Roads != null && input.Roads.NearCell(x, y) && !input.Roads.CellSurelyClear(x, y, 1f, .3f);   // 아래 PointAllows의 길 기준(asphalt < 1 · outer < .3)과 같은 값
                }
            if (city == null) return ctx;
            // 묶음 사각형(+ 여유) — 이 밖의 점은 FastPlantable이 원래 판정으로 돌린다.
            float rx0 = ctx.X0 - GateMargin, rx1 = ctx.X0 + ChunkCells + GateMargin, ry0 = ctx.Y0 - GateMargin, ry1 = ctx.Y0 + ChunkCells + GateMargin;
            foreach (ParkingLot lot in city.ParkingLots)
            {
                // CityLayout.InLots는 표본 격자 칸 번호가 0 ≤ i < Width일 때만 본다 — 그 사각형(+ 여유)이 묶음과 안 겹치면 묶음 안 어느 점도 그 주차장 안일 수 없다.
                float step = lot.StepGrid;
                if (lot.Origin.x - GateMargin <= rx1 && lot.Origin.x + lot.Width * step + GateMargin >= rx0 &&
                    lot.Origin.y - GateMargin <= ry1 && lot.Origin.y + lot.Height * step + GateMargin >= ry0) ctx.Lots.Add(lot);
            }
            float rampReach = CityEntrances.RampSearchMeters / input.CellMeters + GateMargin;   // OnAnyRamp의 거리 거르기와 같은 반지름(+ 여유)
            foreach (ParkingRamp r in input.AllRamps)
                if (RectDistance(r.RoadPoint, rx0, ry0, rx1, ry1) <= rampReach || (r.Path != null && r.Path.Length > 0 && RectDistance(r.Path[0], rx0, ry0, rx1, ry1) <= rampReach))
                    ctx.Ramps.Add(r);
            return ctx;
        }

        private static float RectDistance(Vector2 p, float x0, float y0, float x1, float y1)
        {
            float dx = Mathf.Max(0f, Mathf.Max(x0 - p.x, p.x - x1)), dy = Mathf.Max(0f, Mathf.Max(y0 - p.y, p.y - y1));
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary><see cref="Plantable"/>과 같은 값 — 거르개가 해당 없다고 한 판정은 건너뛴다. 묶음 밖으로 흔들려 나간 점은 원래 판정으로.</summary>
        private static bool FastPlantable(Vector2 p, PlantContext ctx)
        {
            BuildInputs input = ctx.In;
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), i = x - ctx.X0, j = y - ctx.Y0;
            if (i < 0 || j < 0 || i >= ChunkCells || j >= ChunkCells)
            {
                long to = ProfilePhases ? Now() : 0;
                bool outside = CellAllows(input.Grid, input.Roads, x, y, out bool outBand) &&
                               PointAllows(input.Grid, input.Roads, p, input.CellMeters, outBand, plaza: true, lots: null, ramps: null, input.Walk, road: true) &&
                               (input.River == null || input.River.Coverage(p) < .12f);
                if (ProfilePhases) System.Threading.Interlocked.Add(ref PredOutside, Now() - to);
                return outside;
            }
            int k = j * ChunkCells + i;
            return ctx.CellOk[k] && PointAllows(input.Grid, input.Roads, p, input.CellMeters, ctx.Band[k], ctx.Plaza[k], ctx.Lots, ctx.Ramps, input.Walk, ctx.Road[k]) &&
                   (input.River == null || input.River.Coverage(p) < .12f);
        }

        /// <summary>
        /// 검사용 — 묶음 count개에서 포기 후보 자리마다 <see cref="FastPlantable"/>과 <see cref="Plantable"/>을 대 본다. 다른 자리 수를 돌려준다(0이어야 한다).
        /// 후보 자리는 <see cref="ComputeChunk"/>와 같은 흔들기로 낸다.
        /// </summary>
        /// <summary>
        /// 검사용(2026-12-20) — 묶음마다 원래 만드는 법(이 작업 전 Build: 원래 판정 · 한 줄로)과 지금 만드는 법(거르개 · 한 스레드 / 여러 코어)의
        /// 풀 포기 · 덤불 행렬이 비트까지 같은지. 다른 묶음 수를 돌려준다.
        /// </summary>
        public int CountChunkMismatches(IEnumerable<Vector2Int> chunkKeys, out int compared)
        {
            compared = 0;
            int mismatches = 0;
            if (grid == null) return 0;
            BuildInputs inputs = MakeInputs();
            foreach (Vector2Int key in chunkKeys)
            {
                compared++;
                ChunkData reference = ReferenceChunk(key.x, key.y);
                ChunkData single = ComputeChunk(key.x, key.y, inputs), spread = ComputeChunk(key.x, key.y, inputs, spreadInside: true);
                if (!SameChunk(reference, single) || !SameChunk(reference, spread)) mismatches++;
            }
            return mismatches;
        }

        private static bool SameChunk(ChunkData a, ChunkData b)
        {
            if (a.Placed.Length != b.Placed.Length || a.Clumps.Count != b.Clumps.Count) return false;
            for (int i = 0; i < a.Placed.Length; i++) if (a.Placed[i] != b.Placed[i]) return false;
            for (int i = 0; i < a.Clumps.Count; i++) if (a.Clumps[i].matrix != b.Clumps[i].matrix || a.Clumps[i].cell != b.Clumps[i].cell) return false;
            return true;
        }

        /// <summary>이 작업 전의 Build를 그대로 옮긴 것(검사 기준) — 원래 판정(<see cref="Plantable"/>)을 점마다 차례로 부른다.</summary>
        private ChunkData ReferenceChunk(int cx, int cy)
        {
            var data = new ChunkData { Generation = generation };
            var random = new System.Random(unchecked(cx * 73856093 ^ cy * 19349663));
            var placed = new List<Matrix4x4>();
            float step = SpacingMeters / cellMeters / Mathf.Sqrt(BuildDensity);
            float x0 = cx * ChunkCells, y0 = cy * ChunkCells;
            if (densityScale > 0f)
            for (float v = y0; v < y0 + ChunkCells; v += step)
                for (float u = x0; u < x0 + ChunkCells; u += step)
                {
                    var p = new Vector2(u + (float)random.NextDouble() * step, v + (float)random.NextDouble() * step);
                    float yaw = (float)random.NextDouble() * 360f, size = Mathf.Lerp(.75f, 1.3f, (float)random.NextDouble());
                    if (!Plantable(p)) continue;
                    var position = new Vector3(p.x * cellMeters, surface(p.x, p.y), p.y * cellMeters);
                    placed.Add(Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one * size));
                }
            for (int i = placed.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (placed[i], placed[j]) = (placed[j], placed[i]);
            }
            data.Placed = placed.ToArray();
            for (int y = (int)y0; y < y0 + ChunkCells && y < grid.Height; y++)
                for (int x = (int)x0; x < x0 + ChunkCells && x < grid.Width; x++)
                {
                    if (random.Next(CellsPerClumpDecoration) != 0) continue;
                    var p = new Vector2(x + .15f + .7f * (float)random.NextDouble(), y + .15f + .7f * (float)random.NextDouble());
                    if (!Plantable(p)) continue;
                    if (grid.City != null && grid.City.HasGround && grid.City.GroundAt(x, y) == CityGround.Lawn) continue;
                    var position = new Vector3(p.x * cellMeters, surface(p.x, p.y), p.y * cellMeters);
                    data.Clumps.Add((Matrix4x4.TRS(position, Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f),
                        Vector3.one * Mathf.Lerp(.9f, 1.6f, (float)random.NextDouble())), new Vector2Int(x, y)));
                }
            return data;
        }

        public int CountPlantableMismatches(IEnumerable<Vector2Int> chunkKeys, out int compared)
        {
            compared = 0;
            if (grid == null) return -1;
            BuildInputs input = MakeInputs();
            int mismatches = 0;
            foreach (Vector2Int key in chunkKeys)
            {
                PlantContext ctx = MakeContext(key.x, key.y, input);
                var random = new System.Random(unchecked(key.x * 73856093 ^ key.y * 19349663));
                float step = SpacingMeters / cellMeters / Mathf.Sqrt(BuildDensity);
                float x0 = key.x * ChunkCells, y0 = key.y * ChunkCells;
                for (float v = y0; v < y0 + ChunkCells; v += step)
                    for (float u = x0; u < x0 + ChunkCells; u += step)
                    {
                        var p = new Vector2(u + (float)random.NextDouble() * step, v + (float)random.NextDouble() * step);
                        random.NextDouble(); random.NextDouble();
                        compared++;
                        if (FastPlantable(p, ctx) != Plantable(p)) mismatches++;
                    }
            }
            return mismatches;
        }

        /// <summary>묶음 하나의 자리 — 순수 계산(유니티 객체 없음)이라 여러 코어에서 동시에 만든다.</summary>
        private sealed class ChunkData
        {
            public int Generation;
            /// <summary>정확한 크기의 배열(2026-12-20 GC 줄이기 — 커지는 목록의 버리는 사본이 없다).</summary>
            public Matrix4x4[] Placed = Array.Empty<Matrix4x4>();
            public readonly List<(Matrix4x4 matrix, Vector2Int cell)> Clumps = new();
        }

        /// <summary>지금 그려야 하는 묶음들 — 배경에서 돌던 것은 끝나길 기다리고, 나머지는 여러 코어로 한꺼번에 만든다.</summary>
        private void BuildMissing(List<Vector2Int> keys, BuildInputs inputs)
        {
            var data = new ChunkData[keys.Count];
            var fresh = new List<int>(keys.Count);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // 배경에서 이미 끝난 것은 그 결과를 쓰고, 아직 도는 것은 기다리지 않고 새로 만든다 — 묶음 하나는 한 스레드로 20~50ms라
            // 기다리면 그만큼 튄다. 적으면 묶음 하나를 여러 코어로(점 판정을 나눠), 많으면 묶음끼리 여러 코어로.
            for (int i = 0; i < keys.Count; i++)
            {
                if (pending.TryGetValue(keys[i], out Task<ChunkData> task) && task.Status == TaskStatus.RanToCompletion && task.Result.Generation == generation)
                    data[i] = task.Result;
                else fresh.Add(i);
            }
            if (fresh.Count > 0 && fresh.Count <= SpreadInsideBelow)
                foreach (int f in fresh) data[f] = ComputeChunk(keys[f].x, keys[f].y, inputs, spreadInside: true);
            else if (fresh.Count > 0) Parallel.For(0, fresh.Count, f => data[fresh[f]] = ComputeChunk(keys[fresh[f]].x, keys[fresh[f]].y, inputs));
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < keys.Count; i++)
            {
                pending.Remove(keys[i]);
                chunks[keys[i]] = Materialize(data[i]);
            }
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            BuiltChunksTotal += keys.Count;
            ComputeMsLastFrame = (float)((t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            MaterializeMsLastFrame = (float)((t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        /// <summary>새로 만들 묶음이 이 수 이하면 묶음 하나를 여러 코어로 나눠 만든다(코어 수보다 적으면 묶음끼리 나누는 것이 코어를 다 못 쓴다).</summary>
        private static readonly int SpreadInsideBelow = Math.Max(1, Environment.ProcessorCount / 2);

        /// <summary>
        /// 배경 계산은 낮은 우선순위의 전용 스레드 몇 개(코어의 1/3)가 한다 — 스레드 풀에 수십 개를 띄우면 풀이 늘어나 주 스레드와 그 프레임의
        /// 여러 코어 작업(바닥 칸 칠하기 · 급한 묶음)이 밀려 수십 ms씩 튀었다(2026-12-20 「즉시 확대」 측정).
        /// </summary>
        private static readonly System.Collections.Concurrent.BlockingCollection<Action> backgroundWork = new();
        private static System.Threading.Thread[] backgroundWorkers;
        internal static int BackgroundWorkerCount => Math.Max(2, Environment.ProcessorCount / 3);

        private Task<ChunkData> StartBackground(Vector2Int key, BuildInputs inputs)
        {
            if (backgroundWorkers == null)
            {
                backgroundWorkers = new System.Threading.Thread[BackgroundWorkerCount];
                for (int i = 0; i < backgroundWorkers.Length; i++)
                {
                    backgroundWorkers[i] = new System.Threading.Thread(() => { foreach (Action job in backgroundWork.GetConsumingEnumerable()) job(); })
                    { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Grass chunks " + i };
                    backgroundWorkers[i].Start();
                }
            }
            var done = new TaskCompletionSource<ChunkData>(TaskCreationOptions.RunContinuationsAsynchronously);
            backgroundWork.Add(() =>
            {
                try { done.SetResult(ComputeChunk(key.x, key.y, inputs)); }
                catch (Exception e) { done.SetException(e); }
            });
            return done.Task;
        }

        /// <summary><see cref="PrefetchPoints"/> 둘레의 묶음 중 아직 없는 것을 가까운 것부터 배경에서 만든다(쓰는 중 표시도 해 상한에 안 버려지게).</summary>
        private void Prefetch(ref BuildInputs inputs)
        {
            if (PrefetchPoints.Count == 0 || PrefetchMeters <= 0f) return;
            float chunkMeters = ChunkCells * cellMeters;
            int maxCx = (grid.Width - 1) / ChunkCells, maxCy = (grid.Height - 1) / ChunkCells;
            prefetchKeys.Clear();
            foreach (Vector2 point in PrefetchPoints)
            {
                Vector2 at = point * cellMeters;
                int x0 = Mathf.Max(0, Mathf.FloorToInt((at.x - PrefetchMeters) / chunkMeters)), x1 = Mathf.Min(maxCx, Mathf.FloorToInt((at.x + PrefetchMeters) / chunkMeters));
                int y0 = Mathf.Max(0, Mathf.FloorToInt((at.y - PrefetchMeters) / chunkMeters)), y1 = Mathf.Min(maxCy, Mathf.FloorToInt((at.y + PrefetchMeters) / chunkMeters));
                for (int cy = y0; cy <= y1; cy++)
                    for (int cx = x0; cx <= x1; cx++)
                    {
                        float dx = Mathf.Max(0f, Mathf.Abs(at.x - (cx + .5f) * chunkMeters) - chunkMeters * .5f);
                        float dy = Mathf.Max(0f, Mathf.Abs(at.y - (cy + .5f) * chunkMeters) - chunkMeters * .5f);
                        float distance = Mathf.Sqrt(dx * dx + dy * dy);
                        if (distance > PrefetchMeters) continue;
                        var key = new Vector2Int(cx, cy);
                        lastUsed[key] = frame;
                        if (!chunks.ContainsKey(key) && !pending.ContainsKey(key)) prefetchKeys.Add((key, distance));
                    }
            }
            if (prefetchKeys.Count == 0 || pending.Count >= MaxPending) return;
            prefetchKeys.Sort((a, b) => a.distance.CompareTo(b.distance));
            foreach (var (key, _) in prefetchKeys)
            {
                if (pending.Count >= MaxPending) break;
                if (!pending.ContainsKey(key)) pending[key] = StartBackground(key, inputs ??= MakeInputs());
            }
        }

        /// <summary>배경에서 끝난 묶음을 그릴 묶음으로 바꾼다(지난 세대 결과 · 실패는 버린다 — 필요하면 다시 만든다).</summary>
        private void CollectFinished()
        {
            if (pending.Count == 0) return;
            finished.Clear();
            foreach (var entry in pending) if (entry.Value.IsCompleted) finished.Add(entry.Key);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            long budget = (long)(AttachBudgetMs * .001 * System.Diagnostics.Stopwatch.Frequency);
            foreach (Vector2Int key in finished)
            {
                // 한 프레임에 붙이는 시간을 묶는다 — 남은 것은 끝난 채로 기다리다 다음 프레임에(지금 그려야 하면 BuildMissing이 바로 가져간다).
                if (System.Diagnostics.Stopwatch.GetTimestamp() - start > budget) break;
                Task<ChunkData> task = pending[key];
                pending.Remove(key);
                if (task.Status != TaskStatus.RanToCompletion || task.Result.Generation != generation || chunks.ContainsKey(key)) continue;
                chunks[key] = Materialize(task.Result);
                BuiltChunksTotal++;
            }
        }

        /// <summary>만들어 둔 묶음이 상한을 넘으면 오래 안 쓴 것부터 버린다 — 다시 필요하면 같은 자리로 다시 만든다(그림은 같다).</summary>
        private void EvictOld()
        {
            if (chunks.Count <= CacheLimit) return;
            evict.Clear();
            foreach (Vector2Int key in chunks.Keys) evict.Add(key);
            evict.Sort((a, b) => (lastUsed.TryGetValue(a, out int ua) ? ua : 0).CompareTo(lastUsed.TryGetValue(b, out int ub) ? ub : 0));
            for (int i = 0; i < evict.Count && chunks.Count > CacheLimit; i++)
            {
                if (lastUsed.TryGetValue(evict[i], out int used) && used == frame) break;   // 이번 프레임에 쓰는 것은 안 버린다
                chunks.Remove(evict[i]);
                lastUsed.Remove(evict[i]);
            }
        }

        [ThreadStatic] private static List<(Vector2 p, float yaw, float size)> candidateBuffer;
        [ThreadStatic] private static bool[] okBuffer;

        /// <param name="spreadInside">점 판정을 여러 코어로 나눈다 — 난수는 판정 전에 같은 차례로 다 뽑아 두므로 자리는 나누지 않을 때와 같다.</param>
        private static ChunkData ComputeChunk(int cx, int cy, BuildInputs input, bool spreadInside = false)
        {
            var data = new ChunkData { Generation = input.Generation };
            FireGrid grid = input.Grid;
            float cellMeters = input.CellMeters;
            Func<float, float, float> surface = input.Surface;
            long ta = ProfilePhases ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            PlantContext ctx = MakeContext(cx, cy, input);
            long tb = ProfilePhases ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            long plant = 0;
            var random = new System.Random(unchecked(cx * 73856093 ^ cy * 19349663));
            Matrix4x4[] placed = data.Placed;
            float step = SpacingMeters / cellMeters / Mathf.Sqrt(BuildDensity);   // 1.5배 밀도로 만들어 두고 그리기가 솎는다
            float x0 = cx * ChunkCells, y0 = cy * ChunkCells;
            if (input.DensityScale > 0f)
            {
                // 후보 자리 · 방향 · 크기를 먼저 같은 차례로 다 뽑는다(판정 결과와 상관없이 후보마다 난수 넷 — 전과 같은 수열).
                // 후보 · 판정 목록은 스레드마다 하나를 되쓴다(2026-12-20 — 묶음마다 수백 KB씩 버리던 것이 GC를 자주 불렀다).
                List<(Vector2 p, float yaw, float size)> candidates = candidateBuffer ??= new List<(Vector2 p, float yaw, float size)>(16384);
                candidates.Clear();
                for (float v = y0; v < y0 + ChunkCells; v += step)
                    for (float u = x0; u < x0 + ChunkCells; u += step)
                    {
                        var p = new Vector2(u + (float)random.NextDouble() * step, v + (float)random.NextDouble() * step);
                        float yaw = (float)random.NextDouble() * 360f, size = Mathf.Lerp(.75f, 1.3f, (float)random.NextDouble());
                        candidates.Add((p, yaw, size));
                    }
                if (okBuffer == null || okBuffer.Length < candidates.Count) okBuffer = new bool[Math.Max(candidates.Count, 16384)];
                bool[] ok = okBuffer;
                if (spreadInside && candidates.Count > 512)
                {
                    int slices = Math.Max(2, Environment.ProcessorCount);
                    Parallel.For(0, slices, slice =>
                    {
                        long t = ProfilePhases ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                        int from = candidates.Count * slice / slices, to = candidates.Count * (slice + 1) / slices;
                        for (int i = from; i < to; i++) ok[i] = FastPlantable(candidates[i].p, ctx);
                        if (ProfilePhases) System.Threading.Interlocked.Add(ref PhasePlantTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t);
                    });
                }
                else
                {
                    long tp = ProfilePhases ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    for (int i = 0; i < candidates.Count; i++) ok[i] = FastPlantable(candidates[i].p, ctx);
                    if (ProfilePhases) plant += System.Diagnostics.Stopwatch.GetTimestamp() - tp;
                }
                int kept = 0;
                for (int i = 0; i < candidates.Count; i++) if (ok[i]) kept++;
                placed = data.Placed = new Matrix4x4[kept];
                kept = 0;
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (!ok[i]) continue;
                    var (p, yaw, size) = candidates[i];
                    var position = new Vector3(p.x * cellMeters, surface(p.x, p.y), p.y * cellMeters);
                    placed[kept++] = Matrix4x4.TRS(position, Quaternion.Euler(0f, yaw, 0f), Vector3.one * size);
                }
            }
            // 순번 = 섞은 순서 — 앞에서부터 그리면 고르게 솎인다.
            for (int i = placed.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (placed[i], placed[j]) = (placed[j], placed[i]);
            }

            long tc = ProfilePhases ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            // 장식 덤불 — 드문드문(공원 · 자연 풀밭).
            for (int y = (int)y0; y < y0 + ChunkCells && y < grid.Height; y++)
                for (int x = (int)x0; x < x0 + ChunkCells && x < grid.Width; x++)
                {
                    if (random.Next(CellsPerClumpDecoration) != 0) continue;
                    var p = new Vector2(x + .15f + .7f * (float)random.NextDouble(), y + .15f + .7f * (float)random.NextDouble());
                    if (!FastPlantable(p, ctx)) continue;
                    if (grid.City != null && grid.City.HasGround && grid.City.GroundAt(x, y) == CityGround.Lawn) continue;
                    var position = new Vector3(p.x * cellMeters, surface(p.x, p.y), p.y * cellMeters);
                    data.Clumps.Add((Matrix4x4.TRS(position, Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f),
                        Vector3.one * Mathf.Lerp(.9f, 1.6f, (float)random.NextDouble())), new Vector2Int(x, y)));
                }
            if (ProfilePhases)
            {
                long td = System.Diagnostics.Stopwatch.GetTimestamp();
                System.Threading.Interlocked.Add(ref PhaseContextTicks, tb - ta);
                System.Threading.Interlocked.Add(ref PhasePointTicks, tc - tb);
                System.Threading.Interlocked.Add(ref PhasePlantTicks, plant);
                System.Threading.Interlocked.Add(ref PhaseClumpTicks, td - tc);
            }
            return data;
        }

        /// <summary>계산한 자리를 그릴 묶음으로(주 스레드 — 재질 속성 묶음은 유니티 객체다).</summary>
        private static Chunk Materialize(ChunkData data)
        {
            var chunk = new Chunk();
            Matrix4x4[] placed = data.Placed;
            chunk.count = placed.Length;
            for (int offset = 0; offset < placed.Length; offset += Batch)
            {
                int count = Mathf.Min(Batch, placed.Length - offset);
                var matrices = new Matrix4x4[count];
                Array.Copy(placed, offset, matrices, 0, count);   // 전에는 GetRange(목록 사본) → ToArray — 같은 값, 사본 하나 덜
                var part = new Part { matrices = matrices, block = new MaterialPropertyBlock(), firstRank = offset / (float)placed.Length };
                var ranks = new float[count];
                for (int i = 0; i < count; i++) ranks[i] = (offset + i) / (float)placed.Length;
                part.block.SetFloatArray(RankId, ranks);
                chunk.parts.Add(part);
            }
            chunk.clumps.AddRange(data.Clumps);
            return chunk;
        }

        /// <summary>풀잎 다섯 장 한 포기(높이 0.45~0.75m). 꼭짓점 색 r = 높이 비율(흔들림 · 밝기).</summary>
        private static Mesh BuildClumpBlades()
        {
            var v = new List<Vector3>();
            var c = new List<Color>();
            var t = new List<int>();
            var random = new System.Random(5);
            for (int b = 0; b < 5; b++)
            {
                float angle = b * 72f + (float)random.NextDouble() * 30f;
                Quaternion turn = Quaternion.Euler(0f, angle, 0f);
                Vector3 root = turn * new Vector3(0f, 0f, .08f + .18f * (float)random.NextDouble());
                Vector3 side = turn * Vector3.right * .12f;
                float height = Mathf.Lerp(.45f, .75f, (float)random.NextDouble());
                Vector3 lean = turn * Vector3.forward * (.08f + .12f * (float)random.NextDouble());
                // 잎 하나 = 삼각형 하나(내려다보는 거리에서는 굽은 마디가 안 보이고, 수가 곧 비용이다).
                int start = v.Count;
                v.Add(root - side); v.Add(root + side); v.Add(root + lean + Vector3.up * height);
                c.Add(new Color(0f, 0f, 0f)); c.Add(new Color(0f, 0f, 0f)); c.Add(new Color(1f, 0f, 0f));
                t.AddRange(new[] { start, start + 2, start + 1 });
            }
            var mesh = new Mesh { name = "Grass blades" };
            mesh.SetVertices(v);
            mesh.SetColors(c);
            mesh.SetTriangles(t, 0);
            mesh.bounds = new Bounds(new Vector3(0f, .4f, 0f), Vector3.one * 1.8f);
            return mesh;
        }
    }
}
