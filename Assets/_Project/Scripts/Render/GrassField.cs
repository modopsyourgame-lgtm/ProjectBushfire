using System;
using System.Collections.Generic;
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
                if (rebuild) chunks.Clear();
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
            chunks.Clear();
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
            if (eye.y - ground >= far) return;
            int minX = Mathf.Max(0, Mathf.FloorToInt((eye.x - reach) / chunkMeters)), maxX = Mathf.Min((grid.Width - 1) / ChunkCells, Mathf.FloorToInt((eye.x + reach) / chunkMeters));
            int minY = Mathf.Max(0, Mathf.FloorToInt((eye.z - reach) / chunkMeters)), maxY = Mathf.Min((grid.Height - 1) / ChunkCells, Mathf.FloorToInt((eye.z + reach) / chunkMeters));
            var parameters = new RenderParams(material) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f) };
            clumpDraw.Clear();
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
                    if (!chunks.TryGetValue(new Vector2Int(cx, cy), out Chunk chunk)) chunks[new Vector2Int(cx, cy)] = chunk = Build(cx, cy);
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

        public void Release()
        {
            chunks.Clear();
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
        public static bool GrowsAt(FireGrid grid, RoadField roads, Vector2 p, float cellMeters)
        {
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y);
            if (!grid.InBounds(x, y) || grid.IsWater(x, y)) return false;
            CityLayout city = grid.City;
            // 생성기 v8 — 도시 도로 칸도 보도 띠 밖은 풀밭이다(띠 · 아스팔트는 아래 거리장 판정이 뺀다). 다리 · 산지 길 칸은 전처럼 안 난다.
            bool band = city != null && city.SidewalkMeters > 0f && roads != null;
            if (grid.IsRoad(x, y) && !(band && city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural) && !city.IsBridge(x, y) && !city.WasWater(x, y))) return false;
            if (grid.Buildings?.AtCell(x, y) != null) return false;
            if (city != null && city.HasGround)
            {
                CityGround ground = city.GroundAt(x, y);
                // v8은 주차장 칸도 판 밖은 풀이 난다(판 · 진입로는 아래에서 뺀다) — 칸 모양으로 풀이 비는 네모를 안 남긴다.
                if (ground is CityGround.Lot or CityGround.IndustrialYard || (!band && ground is CityGround.Sidewalk or CityGround.Parking)) return false;
            }
            if (band && city.Plazas.Count > 0 && city.PlazaDistance(p, cellMeters) < .3f) return false;   // 광장 포장
            if (city != null && (city.ParkingLots.Count > 0 || city.TowerRamps.Count > 0) && ((band ? city.OnParkingPaving(p) : city.InParkingLot(p)) || CityEntrances.OnAnyRamp(city, p, cellMeters, band ? .3f : 1f))) return false;   // 생성기 v6 주차장 판(외곽선대로 · 잔디 칸에도 걸친다)
            if (city != null && CityWalkways.OnAny(city, p, cellMeters, .3f)) return false;   // 생성기 v7 보행로(현관 → 보도)
            if (roads != null)
            {
                roads.Sample(p, out float asphalt, out float outer);
                if (asphalt < 1f || outer < .3f) return false;
            }
            return true;
        }

        private Chunk Build(int cx, int cy)
        {
            var chunk = new Chunk();
            var random = new System.Random(unchecked(cx * 73856093 ^ cy * 19349663));
            var placed = new List<Matrix4x4>();
            float step = SpacingMeters / cellMeters / Mathf.Sqrt(BuildDensity);   // 1.5배 밀도로 만들어 두고 그리기가 솎는다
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
            // 순번 = 섞은 순서 — 앞에서부터 그리면 고르게 솎인다.
            for (int i = placed.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (placed[i], placed[j]) = (placed[j], placed[i]);
            }
            chunk.count = placed.Count;
            for (int offset = 0; offset < placed.Count; offset += Batch)
            {
                int count = Mathf.Min(Batch, placed.Count - offset);
                var part = new Part { matrices = placed.GetRange(offset, count).ToArray(), block = new MaterialPropertyBlock(), firstRank = offset / (float)placed.Count };
                var ranks = new float[count];
                for (int i = 0; i < count; i++) ranks[i] = (offset + i) / (float)placed.Count;
                part.block.SetFloatArray(RankId, ranks);
                chunk.parts.Add(part);
            }

            // 장식 덤불 — 드문드문(공원 · 자연 풀밭).
            for (int y = (int)y0; y < y0 + ChunkCells && y < grid.Height; y++)
                for (int x = (int)x0; x < x0 + ChunkCells && x < grid.Width; x++)
                {
                    if (random.Next(CellsPerClumpDecoration) != 0) continue;
                    var p = new Vector2(x + .15f + .7f * (float)random.NextDouble(), y + .15f + .7f * (float)random.NextDouble());
                    if (!Plantable(p)) continue;
                    if (grid.City != null && grid.City.HasGround && grid.City.GroundAt(x, y) == CityGround.Lawn) continue;
                    var position = new Vector3(p.x * cellMeters, surface(p.x, p.y), p.y * cellMeters);
                    chunk.clumps.Add((Matrix4x4.TRS(position, Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f),
                        Vector3.one * Mathf.Lerp(.9f, 1.6f, (float)random.NextDouble())), new Vector2Int(x, y)));
                }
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
