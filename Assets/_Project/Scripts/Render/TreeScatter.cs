using Bushfire.Diagnostics;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>
    /// 연료 셀 위에 나무를 개별 오브젝트로 세운다. <b>렌더 전용</b>이다 —
    /// 격자를 읽기만 하고 쓰지 않으므로 확산 계산에는 일절 관여하지 않는다.
    ///
    /// GameObject를 만들지 않는다. 셀 하나에 몇 그루씩이면 수만 개가 되고,
    /// Transform 수만 개는 시뮬과 상관없이 프레임을 잡아먹는다. 대신 매 프레임
    /// 보이는 범위의 행렬만 만들어 GPU 인스턴싱으로 넘긴다.
    ///
    /// ── 배치는 결정론적이다 ────────────────────────────────────────
    /// 위치·회전·크기 전부 (시드, 셀 좌표, 그루 번호) 해시에서 나온다.
    /// 난수 상태를 들고 있지 않으므로 몇 번을 다시 그리든 같은 자리에 선다.
    /// Random을 쓰면 프레임마다 흔들리고, 셀 단위로 캐시하면 그 캐시가
    /// 곧 렌더 레이어가 들고 있는 상태가 된다.
    /// </summary>
    public partial class TreeScatter
    {
        /// <summary>
        /// 인스턴싱 한 번에 넘기는 최대 그루 수. 플랫폼별 상한이 1023이라
        /// 그 단위로 끊어 넘긴다.
        /// </summary>
        private const int BatchSize = 1023;

        // 예전에는 임계값 하나에 그 언저리를 흐리게 처리하는 띠(ZoomFadeBand)를 뒀다.
        // 껌뻑임의 원인은 임계가 하나라는 것이었지 전환이 급하다는 게 아니었다 —
        // 휠 한 칸이 임계를 왕복하면 띠가 있어도 밝기만 왔다 갔다 할 뿐이다.
        // 지금은 켜는 값과 끄는 값을 벌려(70 / 40) 왕복할 구간 자체를 없앴고,
        // 상태가 뒤집힌 뒤의 급작스러움만 아래 시간 페이드로 눌러 준다.

        /// <summary>
        /// 셀 상태가 바뀔 때 나무가 줄어드는 속도(초당). 타 없어지는 셀과
        /// 진화된 셀 양쪽에 같이 걸린다 — 한 프레임에 사라지면 눈에 띈다.
        /// </summary>
        private const float FadeRatePerSecond = 1.6f;

        private FireGrid grid;
        private SimConfig config;
        private TreeLibrary library;
        private Transform terrain;
        private float verticalExaggeration = 1f;
        private int seed;


        // 살아 있는 나무는 Meshy 모델(TreeModels · 가까이 모델 · 멀리 임포스터 · B2). 탄 셀은 줄기(그루터기)만 남는다.
        private Mesh cylinderMesh;
        private Material trunkMaterial;
        private TreeModels models;
        private Material[] speciesModel, speciesImpostor;
        private readonly TreeSplit split = new();
        private int shrub, gumTall, gum, gumSpread;

        /// <summary>종류별 키 배율(<see cref="TreeKind.heightMeters"/> 기준)과 가로 비 — 넓게 퍼지는 종류는 셀을 덮지 않게 줄인다.</summary>
        private static float HeightFactor(string id) => id == "eucalyptus_spread" ? .65f : id == "eucalyptus_tree" ? .85f : id == "shrub" ? .8f : 1f;
        private static float WidthFactor(string id) => id == "eucalyptus_spread" ? .85f : 1f;

        /// <summary>가까운 나무가 그림자를 드리우는가(그래픽 품질).</summary>
        public bool CastShadows { get; set; } = true;

        // 셀마다 지금 그려지는 크기 비율. 목표값으로 서서히 따라간다.
        // 렌더 전용 상태다 — 시뮬은 이 배열의 존재를 모른다.
        private float[] cellFade;

        // 프레임 번호. 청크가 직전 프레임에도 보였는지 가리는 데 쓴다.
        private int frameCounter = 1;

        // 줌 히스테리시스 상태. 켜는 값을 넘어야 켜지고, 끄는 값 밑으로 내려가야 꺼진다.
        // 그 사이에서는 <b>직전 상태를 그대로 유지</b>한다 — 그래서 0에서 40까지
        // 확대하는 동안에는 안 보이고, 70을 넘어 켜진 뒤에는 40까지 축소해도 남는다.
        private bool shownByZoom;

        // 상태가 뒤집힌 직후의 급작스러움만 눌러 주는 시간 페이드. 켜고 끄는 판정
        // 자체는 위 임계값이 하므로, 이 값이 임계를 흐리지는 않는다.
        private float zoomFade;

        /// <summary>직전 프레임에 실제로 그린 그루 수. 진단이 이 값을 읽는다.</summary>
        public int DrawnTrees { get; private set; }

        /// <summary>
        /// 직전 프레임의 인스턴스 수. 나무 한 그루가 줄기와 수관 두 개라
        /// 그루 수의 두 배다 — GPU가 실제로 그리는 것은 이쪽이다.
        /// </summary>
        public int DrawnInstances { get; private set; }

        /// <summary>직전 프레임에 훑은 셀 수. 보이는 범위가 얼마나 되는지.</summary>
        public int ScannedCells { get; private set; }

        /// <summary>지금 나무가 켜져 있는지. 줌이 임계 밖이면 false.</summary>
        public bool Active { get; private set; }

        /// <summary>히스테리시스 판정 결과. 화면에 남아 있는지와는 별개다(페이드 중일 수 있다).</summary>
        public bool ShownByZoom => shownByZoom;

        /// <summary>직전에 판정에 쓴 화면 세로 셀 수. 비교식의 재료다.</summary>
        public float LastZoomCells { get; private set; }

        /// <summary>직전에 판정에 쓴 확대도(0~100). 이게 임계와 비교되는 좌변이다.</summary>
        public float LastZoomLevel { get; private set; }

        /// <summary>직전 프레임에 실제로 나간 인스턴싱 드로우 횟수.</summary>
        public int DrawCalls { get; private set; }

        /// <summary>직전 프레임에 GPU로 넘긴 삼각형 수. 여기가 비용의 본체다.</summary>
        public long TrianglesSubmitted { get; private set; }

        /// <summary>진단·벤치가 끄고 켤 수 있게. 끄면 아무것도 그리지 않는다.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 줌 히스테리시스를 무시하고 무조건 켠다. 자동 측정 전용이다.
        ///
        /// 손으로 재려면 확대도 70을 한 번 넘겼다가 내려야 나무가 켜지는데, 그
        /// 순서를 맞추기가 어려워 측정이 세 번 연속 "그루 0"으로 실패했다.
        /// 켤 때 페이드도 같이 끝까지 밀어 준다 — 안 그러면 목표에 붙는 데
        /// 250프레임이 걸려 예열이 끝난 줄 알고 재게 된다.
        /// </summary>
        public bool ForceShown
        {
            get => forceShown;
            set
            {
                if (forceShown == value) return;

                forceShown = value;
                if (!value) return;

                shownByZoom = true;
                zoomFade = 1f;
            }
        }

        private bool forceShown;

        /// <summary>
        /// 배치가 정말 결정론적인지 확인하려면 만들어진 행렬을 비교해야 한다.
        /// 게임에서는 켤 이유가 없으므로 기본은 끔 — 그루마다 도는 계산이다.
        /// </summary>
        public bool TrackContentHash { get; set; }

        /// <summary>직전 빌드의 내용 해시. <see cref="TrackContentHash"/>가 켜져 있을 때만.</summary>
        public ulong ContentHash { get; private set; }

        public bool Ready => grid != null && library != null && trunkMaterial != null && models != null;

        /// <summary>진단이 메시를 직접 훑어볼 수 있게. 이름과 메시 짝을 돌려준다.</summary>
        public IEnumerable<(string name, Mesh mesh)> DebugMeshes()
        {
            yield return ("줄기", cylinderMesh);
            if (models == null) yield break;
            foreach (TreeModels.Species species in models.species)
                yield return ($"나무({species.id})", species.mesh);
        }

        /// <summary>
        /// 인스턴싱이 정말 켜져 있는지, 메시가 몇 삼각형짜리인지 그대로 찍는다.
        /// "인스턴싱을 쓴다"는 코드가 있는 것과 실제로 도는 것은 다르다.
        /// </summary>
        public string DescribeRenderSetup()
        {
            string MeshInfo(Mesh mesh, string label) => mesh == null
                ? $"    {label,-18} 없음"
                : $"    {label,-18} 정점 {mesh.vertexCount,6} · 삼각형 {mesh.triangles.Length / 3,6}";

            var text = new System.Text.StringBuilder("  메시\n").Append(MeshInfo(cylinderMesh, "그루터기")).Append('\n');
            if (models != null)
                foreach (TreeModels.Species species in models.species)
                    text.Append(MeshInfo(species.mesh, species.id)).Append(" · 인스턴싱 ").Append(species.model.enableInstancing).Append('\n');
            return text.Append($"  그림자   캐스팅 {(CastShadows ? "가까운 모델" : "끔")} · 받기 true\n")
                .Append($"  거리     {TreeModels.ImpostorDistance:F0}m 너머는 임포스터\n")
                .Append("  게임오브젝트  0개 (전부 Graphics.RenderMeshInstanced)").ToString();
        }

        // 연료 → 나무 설정. 목록을 셀마다 훑으면 UnityEngine.Object의 ==(네이티브
        // 널 체크가 걸린다)가 셀 수만큼 돌아 그것만으로 프레임을 먹는다.
        private readonly Dictionary<FuelType, TreeKind> kindByFuel = new();

        // 회전은 미리 구운 표에서 꺼낸다. 그루마다 Sin/Cos를 부르면 28,000그루에
        // 삼각함수 56,000번이다. 64단계면 눈으로는 연속과 구분되지 않는다.
        private const int YawSteps = 64;
        private static readonly float[] YawSin = new float[YawSteps];
        private static readonly float[] YawCos = new float[YawSteps];

        static TreeScatter()
        {
            for (int i = 0; i < YawSteps; i++)
            {
                float angle = i / (float)YawSteps * Mathf.PI * 2f;
                YawSin[i] = Mathf.Sin(angle);
                YawCos[i] = Mathf.Cos(angle);
            }
        }

        /// <summary>
        /// 청크 하나가 들고 있는, 메시·재질이 같은 인스턴스 묶음.
        /// 배열을 계속 들고 있다가 그대로 다시 제출한다.
        /// </summary>
        private class ChunkGroup
        {
            public Mesh mesh;
            public Bounds meshBounds;
            public Material material, impostor;   // impostor가 있으면 나무 모델(가까이 · 멀리를 나눠 그린다)

            // 메시의 삼각형 수는 만들 때 한 번만 읽는다. Mesh.triangles는 부를 때마다
            // 인덱스 버퍼를 통째로 복사한다.
            public int triangles;

            public Matrix4x4[] matrices = System.Array.Empty<Matrix4x4>();
            public int count;
            public List<int> occludedInstances;

            public void Reset() => count = 0;

            public void Add(in Matrix4x4 matrix)
            {
                if (count == matrices.Length)
                    System.Array.Resize(ref matrices, Mathf.Max(64, matrices.Length * 2));

                matrices[count++] = matrix;
            }
        }

        /// <summary>
        /// 격자를 나눈 한 조각. 인스턴스 행렬을 만들어 두고 계속 재사용한다.
        ///
        /// 나무 자리는 (시드, 셀, 그루) 해시로 정해지므로 셀이 변하지 않는 한
        /// 행렬도 변할 이유가 없다. 매 프레임 처음부터 다시 만들던 것이
        /// 그루당 0.39µs를 먹었고, 2만 6천 그루에서 10.4ms였다.
        /// </summary>
        private class Chunk
        {
            public int minX, minY, maxX, maxY;
            public Bounds bounds;

            public ChunkGroup[] groups;
            public int treeCount;
            public CellTreeRange[] treeRanges;
            public List<TreePlacement> placements;

            /// <summary>다시 만들어야 하는가. 안쪽 셀이 실제로 변했을 때만 선다.</summary>
            public bool dirty = true;

            /// <summary>마지막으로 화면에 들어온 프레임. 오래됐으면 페이드를 목표값으로 맞춘다.</summary>
            public int lastSeenFrame = int.MinValue;

            /// <summary>지금 담긴 행렬이 어느 거리 단계로 만들어졌는지. 단계가 바뀌면 다시 만든다.</summary>
            public int builtBand = -1;

            /// <summary>이번 프레임의 거리 단계. 만들 때 이 값을 쓴다.</summary>
            public int band;
        }

        // 메시·재질 묶음: 0 = 그루터기(줄기), 1부터 나무 종류(TreeModels 순서).
        private const int GroupTrunk = 0;
        private const int GroupSpeciesFirst = 1;

        private int groupCount = 1;

        /// <summary>
        /// 셀 크기 비율을 이 단계로 끊어 저장한다.
        ///
        /// 연소가 진행되며 나무가 줄어드는 동안 값이 매 프레임 아주 조금씩 달라지는데,
        /// 그때마다 청크를 다시 만들면 캐시가 무의미해진다. 32단계면 한 단계가 3%라
        /// 22m 나무에서 0.7m — 눈에 안 보이고, 450초짜리 연소에서 다시 만드는 횟수가
        /// 프레임마다에서 32번으로 줄어든다.
        /// </summary>
        private const int FadeSteps = 32;

        /// <summary>
        /// 이 프레임 수 안에 보인 적 있으면 '계속 보이던 청크'로 친다.
        /// 화면 사각형의 한두 셀짜리 흔들림에 청크가 재생성되지 않게 하는 창이다.
        /// </summary>
        private const int RecentlyVisibleFrames = 30;

        private Chunk[] chunks;
        private readonly Plane[] frustumPlanes = new Plane[6];
        private System.Func<float, float, float> surfaceHeight;
        private float canopyReach, tallestTree;
        private int chunkCells = 16;
        private int chunksX, chunksY;

        // 셀마다 마지막으로 반영된 크기 단계(0~FadeSteps). 이게 바뀌면 청크가 더러워진다.
        private byte[] cellFadeStep;

        /// <summary>직전 프레임에 다시 만든 청크 수. 0이면 캐시가 그대로 쓰인 것이다.</summary>
        public int RebuiltChunks { get; private set; }

        /// <summary>화면에 들어온 청크 수.</summary>
        public int VisibleChunks { get; private set; }

        /// <summary>청크 한 변의 셀 수. 진단이 읽는다.</summary>
        public int ChunkCells => chunkCells;

        /// <summary>
        /// 그 셀이 속한 청크에 지금 담겨 있는 그루 수와 거리 단계.
        /// 솎아내기가 단조로운지 보려면 캐시 경로의 실제 값을 봐야 한다 —
        /// BuildForTest는 청크를 안 거쳐 거리 단계가 늘 0이라 아무것도 못 본다.
        /// </summary>
        public bool TryChunkAt(int cellX, int cellY, out int trees, out int band)
        {
            trees = 0;
            band = -1;

            if (chunks == null || !grid.InBounds(cellX, cellY)) return false;

            Chunk chunk = chunks[(cellY / chunkCells) * chunksX + (cellX / chunkCells)];
            trees = chunk.treeCount;
            band = chunk.builtBand;
            return true;
        }

        /// <summary>보관 중인 인스턴스 행렬의 총 바이트. 청크 크기를 고를 때의 재료다.</summary>
        public long CachedBytes
        {
            get
            {
                if (chunks == null) return 0;

                long total = 0;
                foreach (Chunk chunk in chunks)
                    foreach (ChunkGroup group in chunk.groups)
                        if (group != null) total += (long)group.matrices.Length * 64;

                return total;
            }
        }

        private void BuildChunkGrid()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.TreeChunks);
            chunkCells = Mathf.Max(2, config.TreeChunkCells);
            chunksX = Mathf.CeilToInt(grid.Width / (float)chunkCells);
            chunksY = Mathf.CeilToInt(grid.Height / (float)chunkCells);

            chunks = new Chunk[chunksX * chunksY];

            for (int cy = 0; cy < chunksY; cy++)
            {
                for (int cx = 0; cx < chunksX; cx++)
                {
                    var chunk = new Chunk
                    {
                        groups = new ChunkGroup[groupCount],
                        minX = cx * chunkCells,
                        minY = cy * chunkCells,
                        maxX = Mathf.Min(grid.Width - 1, (cx + 1) * chunkCells - 1),
                        maxY = Mathf.Min(grid.Height - 1, (cy + 1) * chunkCells - 1),
                    };
                    chunk.treeRanges = new CellTreeRange[(chunk.maxX - chunk.minX + 1) * (chunk.maxY - chunk.minY + 1)];
                    chunk.placements = new List<TreePlacement>();
                    chunks[cy * chunksX + cx] = chunk;
                }
            }
            RefreshChunkBounds();
        }

        private void RefreshChunkBounds()
        {
            if (chunks == null) return;
            float cell = config.CellSizeMeters;
            foreach (Chunk chunk in chunks)
            {
                float low = float.PositiveInfinity, high = float.NegativeInfinity;
                // Terrain corner heights average neighboring cells. Include that apron at chunk boundaries.
                for (int y = Mathf.Max(0, chunk.minY - 1); y <= Mathf.Min(grid.Height - 1, chunk.maxY + 1); y++)
                for (int x = Mathf.Max(0, chunk.minX - 1); x <= Mathf.Min(grid.Width - 1, chunk.maxX + 1); x++)
                {
                    float elevation = grid.GetCell(x, y).elevation * verticalExaggeration;
                    low = Mathf.Min(low, elevation);
                    high = Mathf.Max(high, elevation);
                }
                Vector3 min = new(chunk.minX * cell - canopyReach, low, chunk.minY * cell - canopyReach);
                Vector3 max = new((chunk.maxX + 1) * cell + canopyReach, high + tallestTree,
                                  (chunk.maxY + 1) * cell + canopyReach);
                Bounds local = new((min + max) * .5f, max - min);
                chunk.bounds = local;
                if (terrain == null) continue;
                Vector3 center = terrain.TransformPoint(local.center);
                chunk.bounds = new Bounds(center, Vector3.zero);
                for (int i = 0; i < 8; i++)
                    chunk.bounds.Encapsulate(terrain.TransformPoint(new Vector3(
                        (i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z)));
            }
        }

        internal bool VisibleChunkCells(Camera camera, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = y0 = int.MaxValue;
            x1 = y1 = -1;
            if (camera == null || chunks == null) return false;
            GeometryUtility.CalculateFrustumPlanes(camera, frustumPlanes);
            foreach (Chunk chunk in chunks)
            {
                if (!GeometryUtility.TestPlanesAABB(frustumPlanes, chunk.bounds)) continue;
                x0 = Mathf.Min(x0, chunk.minX);
                x1 = Mathf.Max(x1, chunk.maxX);
                y0 = Mathf.Min(y0, chunk.minY);
                y1 = Mathf.Max(y1, chunk.maxY);
            }
            return x1 >= x0;
        }

        private ChunkGroup GroupFor(Chunk chunk, int index)
        {
            ChunkGroup group = chunk.groups[index];
            if (group != null) return group;

            bool trunk = index == GroupTrunk;
            Mesh mesh = trunk ? cylinderMesh : models.species[index - GroupSpeciesFirst].mesh;
            group = new ChunkGroup
            {
                mesh = mesh,
                meshBounds = mesh.bounds,
                material = trunk ? trunkMaterial : speciesModel[index - GroupSpeciesFirst],
                impostor = trunk ? null : speciesImpostor[index - GroupSpeciesFirst],
                triangles = mesh.triangles.Length / 3,
            };

            chunk.groups[index] = group;
            return group;
        }

        public void Bind(FireGrid target, SimConfig simConfig, TreeLibrary treeLibrary,
                         Transform terrainTransform, float exaggeration,
                         System.Func<float, float, float> heightAtGrid = null)
        {
            // 판/씬을 다시 묶을 때 EnsureMaterials가 앞 재질을 잃어버리지 않게 먼저 해제한다.
            Dispose();
            grid = target;
            config = simConfig;
            library = treeLibrary;
            terrain = terrainTransform;
            verticalExaggeration = exaggeration;
            surfaceHeight = heightAtGrid;
            seed = simConfig.Seed;

            cellFade = new float[grid.Width * grid.Height];
            cellFadeStep = new byte[grid.Width * grid.Height];

            kindByFuel.Clear();
            canopyReach = tallestTree = 0f;
            foreach (TreeKind kind in library.Kinds)
            {
                if (kind?.fuel == null) continue;
                kindByFuel[kind.fuel] = kind;
                tallestTree = Mathf.Max(tallestTree, kind.heightMeters * (1f + kind.heightJitter));
                canopyReach = Mathf.Max(canopyReach, kind.trunkRadiusMeters * (1f + kind.heightJitter));
            }

            EnsureMeshes();
            EnsureMaterials();
            fadeTemplate = Resources.Load<Material>("TreeOcclusionFade");
            foreach (TreeKind kind in library.Kinds)
            {
                if (kind?.fuel == null || kind.treesPerCell <= 0 || models == null) continue;
                foreach (TreeModels.Species species in models.species)
                {
                    bool used = kind.canopyShape == CanopyShape.Sphere ? species.id == "shrub" : species.id.StartsWith("eucalyptus");
                    if (used) canopyReach = Mathf.Max(canopyReach, species.width * WidthFactor(species.id) * HeightFactor(species.id) *
                        kind.heightMeters * (1f + kind.heightJitter) * 1.12f);
                }
            }
            BuildChunkGrid();
        }

        /// <summary>직접 만든 나무 메시·재질만 해제한다. 라이브러리·연료 애셋은 소유하지 않는다.</summary>
        public void Dispose()
        {
            Release(cylinderMesh);
            Release(trunkMaterial);
            if (speciesModel != null)
                foreach (Material material in speciesModel) Release(material);
            if (speciesImpostor != null)
                foreach (Material material in speciesImpostor) Release(material);

            DisposeOcclusion();
            cylinderMesh = null;
            trunkMaterial = null;
            speciesModel = speciesImpostor = null;
            models = null;
            chunks = null;
            scratch = null;
            scratchSeen = false;
            cellFade = null;
            cellFadeStep = null;
            kindByFuel.Clear();
            grid = null;
            config = null;
            library = null;
            terrain = null;
            surfaceHeight = null;
            Active = false;
            DrawnTrees = DrawnInstances = ScannedCells = DrawCalls = 0;
            TrianglesSubmitted = 0;
        }

        private static void Release(UnityEngine.Object owned)
        {
            if (owned == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(owned);
            else UnityEngine.Object.DestroyImmediate(owned);
        }

        /// <summary>
        /// 나무를 세우지 않는 셀 사각형(격자, 양끝 포함). 소방서 마커 자리다.
        ///
        /// <b>렌더 전용이다.</b> 그 셀의 연료·상태는 그대로다 — 시뮬은 소방서 구역을
        /// 모르고(FireStation은 도로 셀 하나다), 여기서 나무만 안 그린다. 마커(흰 판)
        /// 위에 숲이 그대로 서 있던 것을 지우는 것이 전부이고, 그 셀은 여전히 탄다.
        /// 시뮬에 비가연 블록을 찍는 안은 지도 중앙에 140m 방화 블록을 만들어 벤치를
        /// 전부 다시 재야 하므로 안 골랐다.
        ///
        /// 사각형의 크기는 마커를 그리는 쪽(FireGridRenderer)이 준다 — 두 곳이 따로
        /// 7을 알면 한쪽만 바뀌는 날이 온다.
        /// </summary>
        public void SetClearing(int minX, int minY, int maxX, int maxY)
        {
            var next = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
            if (hasClearing && next.Equals(clearing)) return;

            RectInt previous = clearing;
            bool hadClearing = hasClearing;
            clearing = next;
            hasClearing = true;

            // 옛 자리와 새 자리에 걸치는 청크만 다시 만든다.
            if (chunks == null) return;
            foreach (Chunk chunk in chunks)
            {
                if (Overlaps(chunk, next) || (hadClearing && Overlaps(chunk, previous)))
                    chunk.dirty = true;
            }
        }

        private RectInt clearing;
        private bool hasClearing;
        private HashSet<Vector2Int> garageClearings = new();

        public void SetGarageClearings(IEnumerable<Vector2Int> cells)
        {
            var next = new HashSet<Vector2Int>(cells);
            if (garageClearings.SetEquals(next)) return;

            if (chunks != null)
            {
                var changed = new HashSet<Vector2Int>(garageClearings);
                changed.SymmetricExceptWith(next);
                foreach (Vector2Int cell in changed)
                {
                    var rect = new RectInt(cell.x, cell.y, 1, 1);
                    foreach (Chunk chunk in chunks)
                        if (Overlaps(chunk, rect)) chunk.dirty = true;
                }
            }
            garageClearings = next;
        }

        private bool IsCleared(int x, int y) =>
            (hasClearing && x >= clearing.xMin && x < clearing.xMax &&
             y >= clearing.yMin && y < clearing.yMax) ||
            (garageClearings.Count > 0 && garageClearings.Contains(new Vector2Int(x, y)));

        private static bool Overlaps(Chunk chunk, RectInt rect) =>
            chunk.maxX >= rect.xMin && chunk.minX < rect.xMax &&
            chunk.maxY >= rect.yMin && chunk.minY < rect.yMax;

        /// <summary>새 지형 메시의 배율에 맞춰 나무 경계와 인스턴스 행렬을 갱신한다.</summary>
        public void OnTerrainRebuilt(float exaggeration)
        {
            if (grid == null) return;
            verticalExaggeration = exaggeration;
            RefreshChunkBounds();
            if (cellFade == null || cellFade.Length != grid.Width * grid.Height)
            {
                cellFade = new float[grid.Width * grid.Height];
                cellFadeStep = new byte[grid.Width * grid.Height];
            }

            // 지도가 새로 생겼다. 청크를 전부 다시 만들게 표시한다.
            if (chunks != null)
                foreach (Chunk chunk in chunks)
                {
                    chunk.dirty = true;
                    chunk.builtBand = -1;
                    chunk.lastSeenFrame = int.MinValue;
                }
        }

        // ── 그리기 ──────────────────────────────────────────────────
        /// <param name="zoomCells">
        /// 지금 확대도(화면 세로 셀 수). 카메라에서 되돌려 내지 않고 받는다.
        ///
        /// 예전에는 camera.position.y로 계산했는데, 카메라 높이를 지표 기준으로
        /// 바꾸면서 그 값에 지형 고도가 섞였다. 지도 한가운데 고도 438m에 표시
        /// 과장 1.6배가 붙어 700m가 더해지는 바람에, 최대 확대(높이 209m)에서
        /// 909m로 읽혀 확대도가 100이 아니라 32.5로 나왔다. 켜짐 임계 70을
        /// 못 넘어 나무가 한 그루도 안 그려졌다. 줌을 아는 쪽은 러너이므로
        /// 거기서 받아 오는 것이 맞다 — 두 곳에서 따로 계산하면 또 갈린다.
        /// </param>
        public void Draw(Camera camera, float deltaTime, float zoomCells,
                         bool hasRect, int rectMinX, int rectMinY, int rectMaxX, int rectMaxY,
                         IReadOnlyList<OcclusionTarget> occlusionTargets = null)
        {
            DrawnTrees = 0;
            DrawnInstances = 0;
            ScannedCells = 0;
            DrawCalls = 0;
            TrianglesSubmitted = 0;
            RebuiltChunks = 0;
            VisibleChunks = 0;
            Active = false;
            ClearOcclusion();

            if (!Enabled || camera == null || !Ready) return;
            split.Begin(camera);

            LastZoomCells = zoomCells;
            LastZoomLevel = config.ZoomLevelAt(zoomCells);

            UpdateZoomVisibility(LastZoomLevel);

            // 상태가 뒤집힌 뒤에만 부드럽게 따라간다.
            float ease = 1f - Mathf.Exp(-FadeRatePerSecond * Mathf.Max(0f, deltaTime));
            float zoomTarget = shownByZoom ? 1f : 0f;
            zoomFade += (zoomTarget - zoomFade) * ease;

            // 지수 감쇠는 목표에 영원히 안 닿는다. 그대로 두면 0.999, 0.9999로
            // 기어가며 양자화 단계를 계속 넘나들어 청크가 매 프레임 더러워진다 —
            // 캐시를 만들어 놓고 캐시를 못 쓰게 된다.
            if (Mathf.Abs(zoomTarget - zoomFade) < 0.002f) zoomFade = zoomTarget;

            if (zoomFade <= 0.01f)
            {
                zoomFade = 0f;
                return;
            }

            Active = true;
            if (!hasRect) return;

            GeometryUtility.CalculateFrustumPlanes(camera, frustumPlanes);
            frameCounter++;
            Vector3 cameraPosition = camera.transform.position;
            Vector3 bottomRay = camera.ViewportPointToRay(new Vector3(.5f, 0f, 0f)).direction;
            if (bottomRay.y >= -.001f || Vector3.Dot(Vector3.ProjectOnPlane(bottomRay, Vector3.up), camera.transform.forward) <= 0f)
                bottomRay = Vector3.down;

            // 셀 사각형 → 청크 사각형. 화면 판정은 이제 청크 단위다.
            int c0x = Mathf.Clamp(rectMinX / chunkCells, 0, chunksX - 1);
            int c1x = Mathf.Clamp(rectMaxX / chunkCells, 0, chunksX - 1);
            int c0y = Mathf.Clamp(rectMinY / chunkCells, 0, chunksY - 1);
            int c1y = Mathf.Clamp(rectMaxY / chunkCells, 0, chunksY - 1);

            if (OcclusionFadeEnabled && fadeTemplate != null && occlusionTargets != null && occlusionTargets.Count > 0)
            {
                using (LongFrameRecorder.Measure(LongFrameSection.Occlusion))
                using (occlusionMarker.Auto())
                    PrepareOcclusion(camera, occlusionTargets);
            }

            for (int cy = c0y; cy <= c1y; cy++)
            {
                for (int cx = c0x; cx <= c1x; cx++)
                {
                    Chunk chunk = chunks[cy * chunksX + cx];
                    if (!GeometryUtility.TestPlanesAABB(frustumPlanes, chunk.bounds)) continue;
                    VisibleChunks++;

                    // 최근에 보였으면 서서히, 오래 못 봤으면 목표값으로 바로.
                    //
                    // 창을 1프레임으로 잡았다가 되돌렸다. 화면 사각형은 지형 행진으로
                    // 내는 값이라 프레임마다 한두 셀씩 흔들리는데, 그 흔들림에 가장자리
                    // 청크가 목록에 들락날락하며 매번 다시 만들어졌다. 패닝 중에
                    // 프레임당 12개가 재생성됐다. 반 초 안에 다시 보인 청크는
                    // 페이드가 거의 그대로라 다시 만들 이유가 없다.
                    bool wasVisible = frameCounter - chunk.lastSeenFrame <= RecentlyVisibleFrames;
                    chunk.lastSeenFrame = frameCounter;

                    if (!wasVisible) chunk.dirty = true;

                    // 카메라에서 얼마나 먼 청크인지. 단계가 바뀌었으면 다시 만든다.
                    chunk.band = config.TreeBandAt(ChunkDistanceCells(chunk, cameraPosition, bottomRay));
                    if (chunk.band != chunk.builtBand) chunk.dirty = true;

                    // 안쪽 셀이 실제로 변했는지만 본다. 여기가 매 프레임 도는 유일한
                    // 전체 훑기이고, 그루가 아니라 셀 단위라 훨씬 싸다.
                    if (ScanChunk(chunk, ease, wasVisible,
                                  rectMinX, rectMinY, rectMaxX, rectMaxY)) chunk.dirty = true;

                    if (chunk.dirty)
                    {
                        RebuildChunk(chunk);
                        RebuiltChunks++;
                    }

                    if (occlusionVolumes.Count > 0 && chunk.treeCount > 0)
                    {
                        using (LongFrameRecorder.Measure(LongFrameSection.Occlusion))
                        using (occlusionMarker.Auto())
                            FindOccludedTrees(chunk);
                    }

                    SubmitChunk(chunk, camera);
                }
            }
        }

        /// <summary>
        /// 청크 안 셀들의 크기 단계를 갱신하고, 하나라도 달라졌는지 돌려준다.
        /// 달라진 게 없으면 청크는 그대로 다시 제출된다 — 그게 이 구조의 전부다.
        /// </summary>
        private bool ScanChunk(Chunk chunk, float ease, bool wasVisible,
                               int rectMinX, int rectMinY, int rectMaxX, int rectMaxY)
        {
            bool changed = false;

            // 청크 전체가 아니라 화면 사각형과 겹치는 칸만 본다. 청크는 격자에
            // 맞춰 잘려 있어 가장자리 청크는 대부분이 화면 밖이다. 화면 밖 칸이
            // 한 프레임 늦게 갱신되는 것은 보이지 않는다 — 화면에 들어오는 순간
            // 사각형 안이 되어 그때 갱신된다.
            int y0 = Mathf.Max(chunk.minY, rectMinY);
            int y1 = Mathf.Min(chunk.maxY, rectMaxY);
            int x0 = Mathf.Max(chunk.minX, rectMinX);
            int x1 = Mathf.Min(chunk.maxX, rectMaxX);

            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    ScannedCells++;

                    int index = y * grid.Width + x;
                    float target = TargetFade(grid.GetCell(x, y));

                    float now = wasVisible
                        ? cellFade[index] + (target - cellFade[index]) * ease
                        : target;

                    // 같은 이유로 셀 페이드도 목표 근처에서 딱 붙인다.
                    cellFade[index] = Mathf.Abs(target - now) < 0.002f ? target : now;

                    byte step = (byte)Mathf.RoundToInt(
                        Mathf.Clamp01(cellFade[index] * zoomFade) * FadeSteps);

                    if (step == cellFadeStep[index]) continue;

                    cellFadeStep[index] = step;
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>시야 안에서 카메라에 가장 가까운 지면부터 청크까지의 거리(셀).</summary>
        private float ChunkDistanceCells(Chunk chunk, Vector3 cameraPosition, Vector3 bottomRay)
        {
            // At 75° the camera foot is visible. At 40° use the bottom edge, projected onto this chunk's elevation.
            Vector3 near = cameraPosition + bottomRay * Mathf.Max(0f, (cameraPosition.y - chunk.bounds.center.y) / -bottomRay.y);
            Vector3 delta = chunk.bounds.center - near;
            return new Vector2(delta.x, delta.z).magnitude / config.CellSizeMeters;
        }

        private void RebuildChunk(Chunk chunk)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.TreeChunks);
            foreach (ChunkGroup group in chunk.groups) group?.Reset();
            chunk.placements?.Clear();
            if (chunk.treeRanges != null) Array.Clear(chunk.treeRanges, 0, chunk.treeRanges.Length);
            chunk.treeCount = 0;
            chunk.builtBand = chunk.band;

            // 이 청크에서 남길 비율. 단계로 끊긴 값이라 단계 안에서는 안 흔들린다.
            float keepRatio = config.TreeKeepRatioForBand(chunk.band);

            float cellSize = config.CellSizeMeters;

            for (int y = chunk.minY; y <= chunk.maxY; y++)
            {
                for (int x = chunk.minX; x <= chunk.maxX; x++)
                {
                    // 소방서 마커 자리는 비운다(SetClearing). 연료·상태는 그대로다.
                    if (IsCleared(x, y)) continue;

                    Cell cell = grid.GetCell(x, y);
                    if (cell.fuel == null ||
                        !kindByFuel.TryGetValue(cell.fuel, out TreeKind kind) ||
                        kind.treesPerCell <= 0) continue;

                    float fade = cellFadeStep[y * grid.Width + x] / (float)FadeSteps;
                    if (fade <= 0.02f) continue;

                    EmitCell(chunk, x, y, cell, kind, fade, cellSize, keepRatio);
                }
            }

            chunk.dirty = false;
        }

        private void SubmitChunk(Chunk chunk, Camera camera)
        {
            DrawnTrees += chunk.treeCount;

            for (int groupIndex = 0; groupIndex < chunk.groups.Length; groupIndex++)
            {
                ChunkGroup group = chunk.groups[groupIndex];
                if (group == null || group.count == 0) continue;

                DrawnInstances += group.count;

                // 카메라가 없으면 배치모드다 — 만드는 비용만 재고 그리지 않는다.
                if (camera == null) { DrawCalls++; TrianglesSubmitted += (long)group.count * group.triangles; continue; }

                var parameters = new RenderParams(group.material)
                {
                    camera = camera,
                    matProps = fireAppearanceProperties,
                    shadowCastingMode = groupIndex != GroupTrunk && CastShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = true,
                    worldBounds = chunk.bounds,
                };

                if (group.occludedInstances is { Count: > 0 })
                {
                    using (LongFrameRecorder.Measure(LongFrameSection.Occlusion))
                    using (occlusionMarker.Auto())
                        SubmitOcclusionGroup(parameters, group, groupIndex);
                }
                else SubmitGroup(parameters, group, groupIndex, group.matrices, group.count, -1);
            }
        }

        /// <summary>묶음 하나를 그린다. type −1 = 그대로 · 0 = 가려서 옅게 · 1 = 타는 것을 가려서 옅게.</summary>
        private void SubmitGroup(RenderParams parameters, ChunkGroup group, int groupIndex, Matrix4x4[] matrices, int count, int type)
        {
            if (count == 0) return;
            if (groupIndex == GroupTrunk)
            {
                parameters.material = type >= 0 ? FadeMaterial(group.material, GroupTrunk, type)
                    : fireAppearanceProperties != null && fadeTemplate != null ? FadeMaterial(group.material, GroupTrunk, 2)
                    : group.material;
                SubmitInstances(parameters, group.mesh, matrices, count);
                TrianglesSubmitted += (long)count * group.triangles;
                return;
            }
            RenderParams card = parameters;
            parameters.material = type >= 0 ? FadeMaterial(group.material, groupIndex, type) : group.material;
            card.material = type >= 0 ? FadeMaterial(group.impostor, groupIndex + groupCount, type) : group.impostor;
            card.shadowCastingMode = ShadowCastingMode.Off;
            int near = split.Near, far = split.Far;
            DrawCalls += split.Submit(parameters, group.mesh, card, models.card, matrices, 0, count);
            TrianglesSubmitted += (long)(split.Near - near) * group.triangles + (long)(split.Far - far) * 2;
        }

        /// <summary>직전 프레임에 모델로 · 임포스터로 그린 나무 인스턴스 수.</summary>
        public int ModelInstances => split.Near;
        /// <summary>직전 프레임 나무 그리기의 CPU 시간(ms) — 성능 표.</summary>
        public double LastDrawMs { get; private set; }
        internal void ReportDrawTicks(long ticks) => LastDrawMs = ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        public int ImpostorInstances => split.Far;

        // 측정 호출 때만 직전 Draw가 실제로 제출한 묶음을 읽는다. 배열에서 count 뒤는 예전 데이터다.
        internal void VisitDrawnTreeGroups(System.Action<Bounds, Mesh, Matrix4x4[], int> visit)
        {
            if (DrawnInstances == 0 && DrawnTrees == 0) return;
            int trees = 0, instances = 0;
            foreach (Chunk chunk in chunks)
            {
                if (chunk.lastSeenFrame != frameCounter) continue;
                trees += chunk.treeCount;
                foreach (ChunkGroup group in chunk.groups)
                {
                    if (group == null || group.count == 0) continue;
                    visit(chunk.bounds, group.mesh, group.matrices, group.count);
                    instances += group.count;
                }
            }
            if (trees != DrawnTrees || instances != DrawnInstances)
                throw new System.InvalidOperationException($"나무 제출 수와 가림 표본이 다름: {trees}/{DrawnTrees}그루, {instances}/{DrawnInstances} 행렬");
        }

        internal void VisitDrawnTreeParts(System.Action<Vector2Int, int, Bounds, Matrix4x4> visit)
        {
            if (DrawnTrees == 0) return;
            foreach (Chunk chunk in chunks)
            {
                if (chunk.lastSeenFrame != frameCounter || chunk.treeCount == 0) continue;
                for (int y = chunk.minY; y <= chunk.maxY; y++)
                for (int x = chunk.minX; x <= chunk.maxX; x++)
                {
                    var cell = new Vector2Int(x, y);
                    CellTreeRange range = chunk.treeRanges[LocalCellIndex(chunk, x, y)];
                    for (int i = range.start; i < range.end; i++)
                    {
                        TreePlacement part = chunk.placements[i];
                        ChunkGroup group = chunk.groups[part.group];
                        visit(cell, part.treeIndex, group.mesh.bounds, group.matrices[part.index]);
                    }
                }
            }
        }

        /// <summary>
        /// 벤치 전용. 청크 캐시를 거치지 않고 사각형 하나를 직접 만들어 그루 수를 낸다.
        /// 소멸 추적처럼 셀 한 칸만 보고 싶을 때 청크 단위로는 못 본다.
        /// 만드는 코드는 청크 경로와 같은 EmitCell이라 배치가 갈릴 일은 없다.
        /// </summary>
        public int BuildForTest(int minX, int minY, int maxX, int maxY, float deltaTime)
        {
            DrawnTrees = 0;
            DrawnInstances = 0;
            ScannedCells = 0;
            DrawCalls = 0;
            TrianglesSubmitted = 0;
            ContentHash = 0UL;
            ClearOcclusion();
            if (!Ready) return 0;

            // 그룹 배열은 변이 수에 따라 커진다. 벤치용 임시 청크도 같은 크기여야 한다.
            if (scratch == null || scratch.groups == null || scratch.groups.Length != groupCount)
                scratch = new Chunk { groups = new ChunkGroup[groupCount] };
            scratch.minX = minX; scratch.minY = minY;
            scratch.maxX = maxX; scratch.maxY = maxY;

            float ease = 1f - Mathf.Exp(-FadeRatePerSecond * Mathf.Max(0f, deltaTime));
            zoomFade = 1f;
            ScanChunk(scratch, ease, scratchSeen, minX, minY, maxX, maxY);
            scratchSeen = true;

            RebuildChunk(scratch);
            DrawnTrees = scratch.treeCount;

            foreach (ChunkGroup group in scratch.groups)
                if (group != null) DrawnInstances += group.count;

            return DrawnTrees;
        }

        private Chunk scratch;
        private bool scratchSeen;

        /// <summary>셀 하나에 선 나무들을 만든다.
        ///
        /// 여기가 예전에는 프레임마다 전부 돌았다. 지금은 청크가 더러워졌을 때만 돈다.
        /// 회전이 Y축뿐이라 Matrix4x4.TRS도 쿼터니언도 쓰지 않는다 — 첫 구현은 TRS를
        /// 썼고 임계 줌에서 11.6ms가 나왔다.
        /// </summary>
        private void EmitCell(Chunk chunk, int x, int y, in Cell cell, TreeKind kind,
                              float fade, float cellSize, float keepRatio)
        {
            bool shrubs = kind.canopyShape == CanopyShape.Sphere;
            bool burnt = cell.state == CellState.Burnt;
            int cellStart = chunk.placements?.Count ?? 0;

            for (int i = 0; i < kind.treesPerCell; i++)
            {
                // 해시 한 번에서 네 값을 다 꺼낸다. 마지막 혼합 단계를 거친 값이라
                // 비트 구간끼리 상관이 없다.
                uint h = Hash(x, y, i);

                // 멀면 솎아낸다. 어느 그루를 뺄지는 그루마다 고정된 순위로 정한다 —
                // 순위가 고정이면 남는 집합이 비율에 따라 겹겹이 포개져(가까울수록
                // 더 많이 남는 쪽으로 포함 관계가 유지된다), 카메라가 움직여도
                // 남던 그루가 빠지고 빠졌던 그루가 들어오는 교체가 일어나지 않는다.
                // 교체가 일어나면 그게 곧 깜빡임이다.
                //
                // 위치·회전·크기와 상관을 갖지 않도록 한 번 더 섞어서 쓴다.
                if (keepRatio < 1f)
                {
                    uint rank = (h * 2654435761u) >> 24;      // 0~255
                    if (rank >= keepRatio * 256f) continue;
                }

                // 셀 안 어디에 설지. 가장자리는 비워 이웃 셀 나무와 겹치지 않게 한다.
                float fx = 0.12f + (h & 0xFFu) * (0.76f / 256f);
                float fy = 0.12f + ((h >> 8) & 0xFFu) * (0.76f / 256f);
                int yawIndex = (int)((h >> 16) & (YawSteps - 1));
                float sizeJitter = 1f + (((h >> 22) & 0xFFu) * (1f / 256f) - 0.5f)
                                        * 2f * kind.heightJitter;

                float height = kind.heightMeters * sizeJitter * fade;
                if (height <= 0.01f) continue;

                if (grid.City != null && grid.City.NearRail(new Vector2(x + fx, y + fy), cellSize, config.CityRailTreeClearMeters)) continue;   // 철길 자리(v9)

                float localX = (x + fx) * cellSize;
                float localZ = (y + fy) * cellSize;
                float groundY = surfaceHeight != null ? surfaceHeight(x + fx, y + fy) : cell.elevation * verticalExaggeration;

                Vector3 basePoint = terrain != null
                    ? terrain.TransformPoint(localX, groundY, localZ)
                    : new Vector3(localX, groundY, localZ);

                float sin = YawSin[yawIndex];
                float cos = YawCos[yawIndex];

                chunk.treeCount++;

                if (burnt)
                {
                    // 다 탄 셀 — 그루터기(검게 그을린 줄기)만 남는다.
                    ChunkGroup stump = GroupFor(chunk, GroupTrunk);
                    float stumpHeight = height * .94f;
                    float diameter = kind.trunkRadiusMeters * 2f * sizeJitter * fade;
                    chunk.placements?.Add(new TreePlacement(i, GroupTrunk, stump.count));
                    Push(stump, basePoint.x, basePoint.y + stumpHeight * 0.5f, basePoint.z, sin, cos, diameter, stumpHeight * 0.5f, diameter);
                    continue;
                }

                // 종류: 관목 지대는 덤불, 유칼립투스림은 큰 것 45% · 보통 35% · 퍼진 것 20%.
                uint pick = (Hash(x, y, i + 101) >> 7) % 100u;
                int species = shrubs ? shrub : pick < 45 ? gumTall : pick < 80 ? gum : gumSpread;
                string id = models.species[species].id;
                float treeHeight = height * HeightFactor(id);
                float width = treeHeight * WidthFactor(id);
                float squash = 0.88f + ((h >> 6) & 0x1Fu) * (0.24f / 31f);

                ChunkGroup group = GroupFor(chunk, GroupSpeciesFirst + species);
                chunk.placements?.Add(new TreePlacement(i, GroupSpeciesFirst + species, group.count));
                Push(group, basePoint.x, basePoint.y, basePoint.z, sin, cos, width * squash, treeHeight, width / squash);
            }

            if (chunk.treeRanges != null)
                chunk.treeRanges[LocalCellIndex(chunk, x, y)] = new CellTreeRange(cellStart, chunk.placements.Count);
        }

        /// <summary>
        /// 위치·Y축 회전·스케일을 행렬로 만들어 청크 배열에 담는다.
        /// 회전축이 Y 하나뿐이라 채울 성분은 여섯 개다.
        /// </summary>
        private void Push(ChunkGroup group, float px, float py, float pz,
                          float sin, float cos, float sx, float sy, float sz)
        {
            Matrix4x4 m = default;

            m.m00 = cos * sx;  m.m02 = sin * sz;  m.m03 = px;
            m.m11 = sy;                           m.m13 = py;
            m.m20 = -sin * sx; m.m22 = cos * sz;  m.m23 = pz;
            m.m33 = 1f;

            group.Add(m);

            // 그루마다 따로 해시를 내서 '더한다'. 순서에 안 휘둘리게 하기 위해서다 —
            // 청크로 나누면 제출 순서가 셀 순회 순서와 달라지는데, 배치가 같은지
            // 보려는 것이지 순서가 같은지 보려는 게 아니다.
            if (TrackContentHash) ContentHash += TreeHash(px, py, pz, sx, sy);
        }

// ── 페이드 ──────────────────────────────────────────────────
        /// <summary>
        /// 이 셀에 나무가 얼마나 서 있어야 하는가.
        /// 탄 셀에는 그루터기가 남는다. 타는 동안에는 수관 크기의 하한을 둔다.
        /// </summary>
        private static float TargetFade(in Cell cell)
        {
            if (cell.state == CellState.Burnt) return .28f;

            // 방화선 판정을 격자와 같은 함수로 한다. 따로 쓰면 한쪽만 고쳐진다.
            if (!FireGrid.IsCellFlammable(cell)) return 0f;

            switch (cell.state)
            {
                case CellState.Suppressed:
                case CellState.Smouldering:
                    return 0f;

                case CellState.Burning:
                    // Near the end of a burn the old size could round to zero while the cell
                    // was still burning, leaving nothing for the occlusion material to draw.
                    return Mathf.Clamp(cell.burnTimer / cell.fuel.BurnSeconds, .65f, 1f);

                default:
                    // 착화(Igniting)는 한 틱짜리 상태이고 연소 타이머가 아직 안 들어와
                    // 있다. 여기서 0으로 읽으면 그 틱에만 나무가 꺼졌다 켜진다.
                    return 1f;
            }
        }

        /// <summary>
        /// 셀 하나의 지금 크기 비율. 나무가 사라지는 과정을 로그로 보려면
        /// 그루 수가 아니라 이 값을 봐야 한다 — 작아지는 동안에도 그루 수는 그대로다.
        /// </summary>
        public float FadeAt(int x, int y) =>
            cellFade == null || !grid.InBounds(x, y) ? 0f : cellFade[y * grid.Width + x];

        /// <summary>
        /// 확대도 하나를 넣어 히스테리시스 상태를 갱신하고 결과를 돌려준다.
        ///
        /// 켜는 조건은 하나뿐이다 — 켜는 값 이상으로 확대. 끄는 조건도 하나뿐이다 —
        /// 끄는 값 미만으로 축소. 그 사이에서는 아무 일도 일어나지 않으므로,
        /// 0에서 출발해 끄는 값을 지나 켜는 값 직전까지 확대해도 여전히 꺼져 있다.
        ///
        /// 카메라 없이도 부를 수 있게 public이다 — 벤치가 확대도를 훑으며 검증한다.
        /// </summary>
        public bool UpdateZoomVisibility(float zoomLevel)
        {
            // 자동 측정 중에는 임계를 보지 않는다.
            if (forceShown) return shownByZoom = true;

            if (shownByZoom)
            {
                if (zoomLevel < config.TreeHideZoomLevel) shownByZoom = false;
            }
            else
            {
                if (zoomLevel >= config.TreeShowZoomLevel) shownByZoom = true;
            }

            return shownByZoom;
        }

        // ── 해시 ────────────────────────────────────────────────────
        /// <summary>
        /// (시드, 셀, 그루) → 32비트. FNV-1a에 최종 혼합(avalanche)을 붙였다.
        /// 시드를 넣는 이유는 지도가 바뀌면 나무 배치도 바뀌어야 하기 때문이다.
        /// 혼합 단계를 거치므로 비트 구간을 잘라 써도 서로 상관이 없다 —
        /// 위치·회전·크기를 이 한 값에서 나눠 쓴다.
        /// </summary>
        private uint Hash(int x, int y, int index)
        {
            unchecked
            {
                uint h = 2166136261u ^ (uint)seed;
                h = (h ^ (uint)x) * 16777619u;
                h = (h ^ (uint)y) * 16777619u;
                h = (h ^ (uint)index) * 16777619u;

                h ^= h >> 15;
                h *= 2246822519u;
                h ^= h >> 13;
                h *= 3266489917u;
                h ^= h >> 16;
                return h;
            }
        }

        private static float Unit(uint hash) => (hash & 0xFFFFFFu) / 16777216f;

        /// <summary>
        /// 그루 하나의 내용 해시. 더해서 쓰므로 순서에 무관하다 — 청크로 나누면
        /// 제출 순서가 셀 순회 순서와 달라지는데, 보려는 것은 배치가 같은지이지
        /// 순서가 같은지가 아니다.
        /// </summary>
        private static ulong TreeHash(float a, float b, float c, float d, float e)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                foreach (float value in stackalloc[] { a, b, c, d, e })
                {
                    hash ^= (uint)BitConverter.SingleToInt32Bits(value);
                    hash *= 1099511628211UL;
                }
                return hash;
            }
        }

        // ── 메시·재질 ───────────────────────────────────────────────
        private void EnsureMeshes()
        {
            // 살아 있는 나무는 구운 모델(TreeModels), 그루터기만 직접 만든 6각 기둥.
            if (cylinderMesh == null) cylinderMesh = BuildTrunk(6);
            models = TreeModels.Shared;
            if (models == null || models.species == null)
            {
                Debug.LogError("[TreeScatter] Resources/City/TreeModels가 없다 — Tools/ProjectBushfire/City Look/Bake Trees를 돌릴 것.");
                models = null;
                return;
            }
            shrub = models.IndexOf("shrub");
            gumTall = models.IndexOf("eucalyptus_tall");
            gum = models.IndexOf("eucalyptus_tree");
            gumSpread = models.IndexOf("eucalyptus_spread");
            groupCount = GroupSpeciesFirst + models.species.Length;
        }

        /// <summary>
        /// 줄기. 옆면만 있는 6각 기둥이다. 아래는 땅에 묻히고 위는 수관이 덮으므로
        /// 뚜껑이 필요 없다 — 기본 원기둥은 뚜껑까지 있어 80삼각형이었다.
        /// 크기 규약은 기본 원기둥과 같게 둔다(높이 2·지름 1). 호출부를 안 고쳐도 된다.
        /// </summary>
        private static Mesh BuildTrunk(int segments)
        {
            segments = Mathf.Max(3, segments);

            var vertices = new List<Vector3>();
            var triangles = new List<int>();

            for (int i = 0; i < segments; i++)
            {
                float a0 = i / (float)segments * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)segments * Mathf.PI * 2f;

                var b0 = new Vector3(Mathf.Cos(a0) * 0.5f, -1f, Mathf.Sin(a0) * 0.5f);
                var b1 = new Vector3(Mathf.Cos(a1) * 0.5f, -1f, Mathf.Sin(a1) * 0.5f);
                var t0 = new Vector3(b0.x, 1f, b0.z);
                var t1 = new Vector3(b1.x, 1f, b1.z);

                int at = vertices.Count;
                vertices.Add(b0); vertices.Add(b1); vertices.Add(t1); vertices.Add(t0);
                triangles.Add(at); triangles.Add(at + 2); triangles.Add(at + 1);
                triangles.Add(at); triangles.Add(at + 3); triangles.Add(at + 2);
            }

            return Finish(vertices, triangles, "TreeTrunk");
        }


        private static Mesh Finish(List<Vector3> vertices, List<int> triangles, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }


        // 삼각형 면의 방향이 일정한 원뿔도 눈은 위쪽에만 쌓인다.
        // 이 수관은 단색 재질이라 UV에 수관 밑에서 꼭대기까지의 높이를 담는다.
        private static void SetCanopyHeightUvs(Mesh mesh, List<Vector3> vertices, float offset)
        {
            var uvs = new List<Vector2>(vertices.Count);
            foreach (Vector3 vertex in vertices) uvs.Add(new Vector2(0f, vertex.y + offset));
            mesh.SetUVs(0, uvs);
        }

        private void EnsureMaterials()
        {
            if (library == null || models == null) return;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
            {
                Debug.LogError("[TreeScatter] URP/Lit 셰이더를 찾지 못했다. 나무를 그릴 수 없다.");
                return;
            }

            trunkMaterial = MakeMaterial(shader, "TreeTrunk", library.TrunkColor);
            // 종류 재질은 복제해 쓴다 — 눈과 가림 값을 바꾸면 원본 애셋이 바뀐다.
            speciesModel = new Material[models.species.Length];
            speciesImpostor = new Material[models.species.Length];
            for (int i = 0; i < models.species.Length; i++)
            {
                speciesModel[i] = new Material(models.species[i].model) { name = models.species[i].id };
                speciesImpostor[i] = new Material(models.species[i].impostor) { name = models.species[i].id + " impostor" };
                speciesModel[i].SetColor(CanopySnowId, canopySnow);
                speciesImpostor[i].SetColor(CanopySnowId, canopySnow);
            }
        }

        private static Material MakeMaterial(Shader shader, string name, Color color)
        {
            var material = new Material(shader)
            {
                name = name,
                enableInstancing = true,   // 이게 꺼져 있으면 인스턴싱이 조용히 무시된다
            };

            material.SetColor("_BaseColor", color);

            // 나무는 금속도 아니고 반질거리지도 않는다. 기본값이면 하이라이트가 튄다.
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.1f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);

            return material;
        }

        /// <summary>월드 좌표 → 소수 격자 좌표. 지형 로컬 기준이다.</summary>
        private bool TryTerrainPoint(Vector3 world, out Vector2 point)
        {
            float cellSize = config.CellSizeMeters;
            Vector3 local = terrain != null ? terrain.InverseTransformPoint(world) : world;
            point = new Vector2(local.x / cellSize, local.z / cellSize);
            return true;
        }
    }
}
