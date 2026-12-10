using Bushfire.Diagnostics;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Bushfire.Sim;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>Raised fire and smoke drawn from the displayed grid. All motion is visual.</summary>
    internal sealed class FireEffects : IDisposable
    {
        internal const string MaterialResource = "FireBillboard";
        private const int MaxFlames = 144;
        private const int MaxSmoke = 24;
        private const int MaxVapor = 14;
        private const int MaxLights = 3;
        private const int MaxSmokeColumns = 4;
        private const int SmokeRootsPerColumn = 4;
        private const float MinimumRootWidthMeters = 24f;
        private const float JitterRadiusCells = .28f;
        private const float NeighborStrengthWeight = .32f;
        private const float SmokeFadeStart = 28f;
        private const float SmokeFadeEnd = 100f;
        private const int MaxBillboards = MaxFlames + MaxSmoke + MaxVapor;
        private const float Tau = 2f * Mathf.PI;
        private const float WindSpeedAtFullDrift = 100f;
        private const MeshUpdateFlags UpdateFlags =
            MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

        private static readonly ProfilerMarker DrawMarker = new("Bushfire.Render.FireEffects");
        private static readonly VertexAttributeDescriptor[] VertexLayout =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4),
        };

        internal enum Detail
        {
            Close,
            Tactical,
            Distant,
            Overview,
        }

        private readonly struct Candidate
        {
            public readonly Vector2Int Cell;
            public readonly FireIntensityGrade Grade;
            public readonly FuelType Fuel;
            public readonly float Strength;
            public readonly float WetScale;
            public readonly uint Seed;

            public Candidate(int x, int y, FireIntensityGrade grade, FuelType fuel, float strength, float wetScale, uint seed)
            {
                Cell = new Vector2Int(x, y);
                Grade = grade;
                Fuel = fuel;
                Strength = strength;
                WetScale = wetScale;
                Seed = seed;
            }
        }

        internal readonly struct Billboard
        {
            public readonly FireIntensityGrade Grade;
            public readonly bool IsSmoke;
            public readonly bool IsSpark;
            public readonly bool IsVolume;
            public readonly int ColumnPart;
            public readonly Vector3 Source;
            public readonly Vector3 Center;
            public readonly Vector3 Right;
            public readonly Vector3 Up;
            public readonly Vector2Int Cell;
            public readonly float Width;
            public readonly float Height;
            public readonly float Alpha;
            public readonly Color32 Tint;
            public readonly float Seed;
            public readonly float Phase;
            public readonly Vector3 WindOffset;
            public readonly float Depth;

            public Billboard(FireIntensityGrade grade, bool isSmoke, Vector3 source, Vector3 center,
                             Vector3 right, Vector3 up, Vector2Int cell, float width, float height,
                             float alpha, Color32 tint, float seed, float phase, Vector3 windOffset, float depth, bool isSpark = false, bool isVolume = false, int columnPart = 0)
            {
                Grade = grade;
                IsSmoke = isSmoke;
                IsSpark = isSpark;
                IsVolume = isVolume;
                ColumnPart = columnPart;
                Source = source;
                Center = center;
                Right = right;
                Up = up;
                Cell = cell;
                Width = width;
                Height = height;
                Alpha = alpha;
                Tint = tint;
                Seed = seed;
                Phase = phase;
                WindOffset = windOffset;
                Depth = depth;
            }
        }

        internal struct Measurement
        {
            public int Count { get; private set; }
            public float MinHeight { get; private set; }
            public float MaxHeight { get; private set; }
            public float MinWidth { get; private set; }
            public float MaxWidth { get; private set; }

            public void Add(in Billboard effect)
            {
                MinHeight = Count == 0 ? effect.Height : Mathf.Min(MinHeight, effect.Height);
                MinWidth = Count == 0 ? effect.Width : Mathf.Min(MinWidth, effect.Width);
                MaxHeight = Mathf.Max(MaxHeight, effect.Height);
                MaxWidth = Mathf.Max(MaxWidth, effect.Width);
                Count++;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 Position;
            public Color32 Color;
            public Vector4 Shape;

            public Vertex(Vector3 position, Color32 color, float u, float v, float seed, float phase)
            {
                Position = position;
                Color = color;
                Shape = new Vector4(u, v, seed, phase);
            }
        }

        internal readonly struct FireLight
        {
            public readonly Vector2Int Cell;
            public readonly float Strength;
            public readonly float Flicker;

            public FireLight(Vector2Int cell, float strength, float flicker)
            {
                Cell = cell;
                Strength = strength;
                Flicker = flicker;
            }
        }

        private readonly FireVolumes volumes = new(MaxFlames);
        private readonly FireSmokeGroups smokeGroups = new();
        private MaterialPropertyBlock smokeProperties;
        private readonly FireLight[] lights = new FireLight[MaxLights];
        internal int LightCount { get; private set; }
        internal FireLight LightAt(int index) => lights[index];

        private readonly List<Candidate> candidates = new(2048);
        private int[] groupWinners = Array.Empty<int>();
        private int groupColumns;
        private readonly List<(Vector2Int Cell, float Amount, bool Steam)> vapors = new(MaxVapor);
        private readonly List<Billboard> billboards = new(MaxBillboards);
        private readonly Plane[] frustum = new Plane[6];
        private readonly Vertex[] vertices = new Vertex[MaxBillboards * 4];
        private readonly Measurement[] flameStats = new Measurement[4];
        private readonly Measurement[] smokeStats = new Measurement[4];
        private Color flameLight, flameEdge;
        private Texture2D smokeTexture;
        private Camera camera;
        private Material material;
        private Mesh mesh;
        private bool triedMaterial;
        private bool needsWarmDraw;
        private float cellSize;
        private float seconds;
        private Vector3 wind;
        private float windStrength;
        private Vector3 cameraForward;
        private Vector3 cameraPosition;
        private Vector3 cameraRight;
        private Vector3 smokeUp;
        private Color32 smokeColor, steamColor;
        private int groupStride;
        private int flameBudget;
        private int smokeBudget;
        private FireGrid fireGrid;
        private float highStrength;
        private static readonly Vector2Int[] Neighbors =
            { Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };

        internal Detail Tier { get; private set; }
        internal int FlameCount { get; private set; }
        internal int SmokeCount { get; private set; }
        internal int SmokeColumnCount { get; private set; }
        internal float MinimumSmokeBaseWidth { get; private set; }
        internal float MinimumSmokeBaseCoverage { get; private set; }
        internal IReadOnlyList<Billboard> Billboards => billboards;
        internal Measurement FlameStats(FireIntensityGrade grade) => flameStats[(int)grade];
        internal Measurement SmokeStats(FireIntensityGrade grade) => smokeStats[(int)grade];

        internal static Detail LayerOf(float zoomCells) => zoomCells switch
        {
            <= 12f => Detail.Close,
            <= 32f => Detail.Tactical,
            <= 64f => Detail.Distant,
            _ => Detail.Overview,
        };

        private int FlameLayers => Tier switch
        {
            Detail.Close => 3,
            Detail.Tactical or Detail.Distant => 2,
            _ => 0,
        };

        private static Vector2 PillarSize(float strength, TreeKind vegetation)
        {
            if (vegetation == null || vegetation.treesPerCell == 0)
                return new Vector2(Mathf.Lerp(.21f, .48f, strength), Mathf.Lerp(.08f, .34f, strength));
            if (vegetation.canopyShape == CanopyShape.Sphere)
                return new Vector2(Mathf.Lerp(.18f, .38f, strength), Mathf.Lerp(.16f, .60f, strength));
            return new Vector2(Mathf.Lerp(.14f, .32f, strength), Mathf.Lerp(.28f, 1.18f, strength));
        }

        private float SmoothPillarStrength(Vector2Int cell, float strength)
        {
            float sum = 0f;
            int count = 0;
            foreach (Vector2Int step in Neighbors)
            {
                Vector2Int neighbor = cell + step;
                if ((uint)neighbor.x >= (uint)fireGrid.Width || (uint)neighbor.y >= (uint)fireGrid.Height) continue;
                Cell burning = fireGrid.GetCell(neighbor.x, neighbor.y);
                if (burning.state is not (CellState.Burning or CellState.Igniting)) continue;
                float intensity = fireGrid.CurrentIntensity(burning);
                sum += intensity / Mathf.Max(.001f, intensity + highStrength);
                count++;
            }
            return count == 0 ? strength : Mathf.Lerp(strength, sum / count, NeighborStrengthWeight);
        }

        private static Vector2 CellCenter(Vector2Int cell) => (Vector2)cell + Vector2.one * .5f;

        private static Vector2 JitteredCell(Vector2Int cell)
        {
            uint seed = CellSeed(cell.x, cell.y);
            float angle = UnitFloat(Hash(seed ^ 0xd8163841u)) * Tau;
            float radius = Mathf.Lerp(.08f, JitterRadiusCells, UnitFloat(Hash(seed ^ 0xcb1ab31fu)));
            return CellCenter(cell) + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }

        internal void WarmUp()
        {
            if (triedMaterial) return;
            triedMaterial = true;
            material = Resources.Load<Material>(MaterialResource);
            if (material == null || !material.shader.isSupported)
            {
                Debug.LogError("[FireEffects] FireBillboard 머티리얼을 사용할 수 없습니다.");
                material = null;
                return;
            }

            smokeTexture = material.GetTexture("_SmokeTex") as Texture2D;
            if (material.GetTexture("_SparkTex") == null || smokeTexture == null || !smokeTexture.isReadable)
            {
                Debug.LogError("[FireEffects] Kenney fire, spark or smoke texture is missing.");
                material = null;
                return;
            }
            mesh = new Mesh { name = "Fire and Smoke Billboards" };
            mesh.MarkDynamic();
            mesh.SetVertexBufferParams(vertices.Length, VertexLayout);
            var indices = new ushort[MaxBillboards * 6];
            for (int i = 0; i < MaxBillboards; i++)
            {
                int start = i * 6;
                int vertex = i * 4;
                indices[start] = (ushort)vertex;
                indices[start + 1] = (ushort)(vertex + 1);
                indices[start + 2] = (ushort)(vertex + 2);
                indices[start + 3] = (ushort)(vertex + 2);
                indices[start + 4] = (ushort)(vertex + 1);
                indices[start + 5] = (ushort)(vertex + 3);
            }
            mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
            mesh.SetIndexBufferData(indices, 0, 0, indices.Length, UpdateFlags);
            mesh.subMeshCount = 1;
            needsWarmDraw = true;
        }

        internal void ClearFrame()
        {
            camera = null;
            candidates.Clear();
            billboards.Clear();
            vapors.Clear();
            volumes.Clear();
            LightCount = 0;
            Array.Clear(flameStats, 0, flameStats.Length);
            Array.Clear(smokeStats, 0, smokeStats.Length);
            FlameCount = 0;
            SmokeCount = 0;
            SmokeColumnCount = 0;
            MinimumSmokeBaseWidth = MinimumSmokeBaseCoverage = 0f;
        }

        internal void BeginFrame(Camera view, float zoomCells, float cellSizeMeters, Vector2 windDirection,
                                 float windSpeed, float timeSeconds, FirePalette palette, FireGrid grid, float highThreshold)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            ClearFrame();
            if (view == null) return;
            WarmUp();
            if (material == null) return;

            camera = view;
            fireGrid = grid;
            highStrength = highThreshold;
            cellSize = cellSizeMeters;
            seconds = timeSeconds;
            smokeColor = palette.SmokeColor;
            steamColor = palette.SteamColor;
            flameLight = palette.FireLightColor;
            flameEdge = palette.FireEdgeColor;
            wind = new Vector3(windDirection.x, 0f, windDirection.y).normalized;
            windStrength = Mathf.Clamp01(windSpeed / WindSpeedAtFullDrift);
            cameraForward = camera.transform.forward;
            cameraPosition = camera.transform.position;
            Vector3 forwardOnGround = Vector3.ProjectOnPlane(cameraForward, Vector3.up);
            cameraRight = forwardOnGround.sqrMagnitude > .0001f
                ? Vector3.Cross(Vector3.up, forwardOnGround.normalized) : camera.transform.right;
            smokeUp = Vector3.Cross(cameraForward, cameraRight);
            GeometryUtility.CalculateFrustumPlanes(camera, frustum);
            smokeGroups.Refresh(grid, highThreshold, timeSeconds);

            Tier = LayerOf(zoomCells);
            (groupStride, flameBudget, smokeBudget) = Tier switch
            {
                Detail.Close => (1, MaxFlames, MaxSmoke),
                Detail.Tactical => (2, 100, MaxSmoke),
                Detail.Distant => (5, 40, MaxSmoke),
                _ => (0, 0, MaxSmoke),
            };
            if (groupStride > 1)
            {
                groupColumns = (grid.Width + groupStride - 1) / groupStride;
                int count = groupColumns * ((grid.Height + groupStride - 1) / groupStride) * flameStats.Length;
                if (groupWinners.Length < count) groupWinners = new int[count];
                Array.Fill(groupWinners, -1, 0, count);
            }
        }

        internal void AddCell(int x, int y, FireIntensityGrade grade, FuelType fuel, float normalizedStrength, float wetScale)
        {
            if (camera == null || Tier == Detail.Overview) return;

            if (groupStride > 1)
            {
                // A short fire remains visible when a neighboring cell shares its tile.
                int group = (y / groupStride * groupColumns + x / groupStride) * flameStats.Length + (int)grade;
                int existing = groupWinners[group];
                if (existing >= 0)
                {
                    Candidate previous = candidates[existing];
                    uint seed = CellSeed(x, y);
                    if (seed < previous.Seed)
                        candidates[existing] = new Candidate(x, y, grade, fuel, normalizedStrength, wetScale, seed);
                    return;
                }
                groupWinners[group] = candidates.Count;
            }
            candidates.Add(new Candidate(x, y, grade, fuel, normalizedStrength, wetScale, CellSeed(x, y)));
        }

        internal void AddVapor(int x, int y, float amount, bool steam)
        {
            if (camera == null || Tier == Detail.Overview || vapors.Count == MaxVapor) return;
            vapors.Add((new Vector2Int(x, y), amount, steam));
        }

        private bool SphereVisible(Vector3 point, float radius)
        {
            foreach (Plane plane in frustum)
                if (plane.GetDistanceToPoint(point) < -radius) return false;
            return true;
        }

        internal void Draw(int layer, Func<Vector2, Vector3> surfaceAt, TreeLibrary treeLibrary, TreeScatter trees)
        {
            if (camera == null) return;
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            using var sample = DrawMarker.Auto();

            // The very first normal frame may have no fire. Submit a tiny transparent quad with
            // the same layout, pass and blend state to give the graphics driver an early draw.
            DrawSmokeColumns(surfaceAt);
            if (candidates.Count == 0 && vapors.Count == 0 && billboards.Count == 0)
            {
                if (needsWarmDraw)
                {
                    Vector3 center = cameraPosition + cameraForward * (camera.nearClipPlane + .5f);
                    var warm = new Billboard(default, false, center, center, cameraRight, smokeUp,
                        default, .01f, .01f, 0f, default, 0f, 0f, default, 0f);
                    WriteQuad(0, warm);
                    Submit(1, new Bounds(center, Vector3.one), layer);
                }
                volumes.Draw(camera, layer, flameLight, flameEdge, seconds);
                return;
            }

            int layers = FlameLayers;
            if (candidates.Count * layers > flameBudget)
                candidates.Sort(static (a, b) => a.Seed.CompareTo(b.Seed));

            foreach (Candidate candidate in candidates)
            {
                bool showPillar = layers > 0 && FlameCount + layers <= flameBudget;
                bool high = candidate.Grade >= FireIntensityGrade.High;
                bool addHaze = !high && SmokeCount < smokeBudget && candidate.Strength > .05f;
                if (!showPillar && !addHaze) continue;

                Vector3 ground = surfaceAt(JitteredCell(candidate.Cell));
                if (!SphereVisible(ground, 1.8f * cellSize)) continue;
                if (showPillar)
                {
                    TreeKind vegetation = treeLibrary?.KindFor(candidate.Fuel);
                    float strength = SmoothPillarStrength(candidate.Cell, candidate.Strength);
                    Vector2 size = PillarSize(strength, vegetation) * candidate.WetScale;
                    Vector3 source = ground;
                    if (vegetation != null && vegetation.treesPerCell > 0)
                    {
                        Vector3 center = surfaceAt(CellCenter(candidate.Cell));
                        Vector3 canopy = trees.CanopyAnchor(candidate.Cell, center);
                        if (canopy != center) source = canopy;
                    }
                    AddFlame(candidate, source, size);
                    if (Tier == Detail.Close && high && FlameCount + layers < flameBudget)
                        AddSpark(candidate, source, size.y * cellSize);
                }

                if (addHaze) AddWeakSmoke(candidate, ground);

                if (FlameCount + layers > flameBudget && SmokeCount == smokeBudget) break;
            }

            foreach (var vapor in vapors)
            {
                Vector3 ground = surfaceAt(vapor.Steam ? CellCenter(vapor.Cell) : JitteredCell(vapor.Cell));
                float progress = 1f - vapor.Amount;
                float diameter = cellSize * (vapor.Steam ? .52f + .36f * progress : .26f + .23f * progress);
                Vector3 drift = wind * (progress * cellSize * .25f * windStrength);
                Vector3 center = ground + Vector3.up * (cellSize * (.12f + progress * .45f)) + drift;
                var source = new Candidate(vapor.Cell.x, vapor.Cell.y, default, null, 0f, 1f, CellSeed(vapor.Cell.x, vapor.Cell.y));
                AddBillboard(source, ground, true, center, smokeUp, diameter, diameter,
                    vapor.Amount * (vapor.Steam ? .82f : .28f), vapor.Steam ? steamColor : smokeColor,
                    UnitFloat(source.Seed), progress, drift, isVapor: true);
            }

            volumes.Draw(camera, layer, flameLight, flameEdge, seconds);
            if (billboards.Count == 0) return;
            // One transparent batch. Keep the quads in back-to-front order within it.
            billboards.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
            Vector3 min = billboards[0].Center;
            Vector3 max = min;
            int quads = 0;
            foreach (Billboard effect in billboards)
            {
                if (effect.IsVolume) continue;
                WriteQuad(quads, effect);
                int first = quads * 4;
                quads++;
                for (int j = first; j < first + 4; j++)
                {
                    min = Vector3.Min(min, vertices[j].Position);
                    max = Vector3.Max(max, vertices[j].Position);
                }
            }
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            if (quads > 0) Submit(quads, bounds, layer);
        }

        private void AddFlame(in Candidate cell, Vector3 source, Vector2 size)
        {
            float seed = UnitFloat(Hash(cell.Seed));
            float phase = Mathf.Repeat(seconds * (1.22f + .52f * seed) + seed, 1f);
            float height = cellSize * size.y;
            float width = cellSize * size.x;
            Vector3 center = source + Vector3.up * (height * .5f);
            if (!SphereVisible(center, .62f * Mathf.Sqrt(width * width + height * height))) return;

            volumes.Add(source, width, height);
            var volume = new Billboard(cell.Grade, false, source, center, cameraRight, Vector3.up,
                cell.Cell, width, height, 1f, flameLight, seed, phase, Vector3.zero,
                Vector3.Dot(cameraForward, center - cameraPosition), isVolume: true);
            billboards.Add(volume);
            flameStats[(int)cell.Grade].Add(volume);
            // Budget units remain the same as the former layered quad path.
            FlameCount += FlameLayers;
            RememberLight(new FireLight(cell.Cell, cell.Strength * cell.WetScale,
                .82f + .12f * Mathf.Sin(phase * Tau) + .06f * Mathf.Sin(phase * Tau * 3f)));
        }

        private void RememberLight(in FireLight lamp)
        {
            int index = Mathf.Min(LightCount, MaxLights - 1);
            if (LightCount == MaxLights && lights[index].Strength >= lamp.Strength) return;
            while (index > 0 && lights[index - 1].Strength < lamp.Strength)
            {
                lights[index] = lights[index - 1];
                index--;
            }
            lights[index] = lamp;
            LightCount = Mathf.Min(LightCount + 1, MaxLights);
        }

        private void AddSpark(in Candidate cell, Vector3 ground, float height)
        {
            float seed = UnitFloat(Hash(cell.Seed ^ 0x15717u));
            float age = Mathf.Repeat(seconds * (1.5f + seed) + seed, 1f);
            float size = cellSize * (.027f + .02f * seed);
            Vector3 drift = wind * (height * .13f * windStrength * age);
            Vector3 center = ground + Vector3.up * (height * smokeUp.y * (.45f + .5f * age)) + drift;
            AddBillboard(cell, ground, false, center, smokeUp, size, size, .7f * (1f - age),
                         flameLight, seed, age, drift, isSpark: true);
        }

        private void DrawSmokeColumns(Func<Vector2, Vector3> surfaceAt)
        {
            foreach (FireSmokeGroups.Group group in smokeGroups.Groups)
            {
                Vector2Int cell = Vector2Int.RoundToInt(group.Center);
                Vector3 source = surfaceAt(group.Center + Vector2.one * .5f);
                float mass = Mathf.Sqrt(group.Count);
                float height = Mathf.Min(260f, 186f + 6f * mass);
                float diameter = Mathf.Min(94f, 22f + 4.2f * mass);
                Vector3 lean = wind * (height * (.09f + .34f * windStrength));
                Vector3 axis = Vector3.up * height + lean;
                if (!SphereVisible(source + axis * .56f, height * .64f + diameter)) continue;

                uint id = CellSeed(cell.x, cell.y);
                float seed = UnitFloat(id);
                float age = Mathf.Repeat(seconds * .26f + seed, 1f);
                Color tint = (Color)smokeColor * .24f;
                tint.a = 1f;
                var emitter = new Candidate(cell.x, cell.y, FireIntensityGrade.High, null, 1f, 1f, id);
                int before = SmokeCount;
                Vector3 join = source + axis * .28f;
                AddBillboard(emitter, source, true, source + axis * .615f, axis.normalized,
                    diameter, axis.magnitude * .77f, .92f, tint, seed, age, lean * .615f, columnPart: 1);

                Vector3 crown = source + axis - Vector3.up * (diameter * .10f) + lean * .18f;
                AddBillboard(emitter, source, true, crown, smokeUp, diameter * 2.34f,
                    diameter * .64f, .79f, tint, seed, age, lean * 1.18f, columnPart: 2);
                DrawSmokeRoots(group, surfaceAt, join, tint);
                if (SmokeCount > before) SmokeColumnCount++;
                if (SmokeColumnCount == MaxSmokeColumns) break;
            }
        }

        private void DrawSmokeRoots(in FireSmokeGroups.Group group, Func<Vector2, Vector3> surfaceAt,
                                    Vector3 join, Color tint)
        {
            Vector2Int extent = group.Maximum - group.Minimum + Vector2Int.one;
            float footprint = Mathf.Max(extent.x, extent.y) * cellSize;
            float rootWidth = Mathf.Clamp(footprint * .32f, MinimumRootWidthMeters, 64f);
            Span<Vector2Int> emitted = stackalloc Vector2Int[SmokeRootsPerColumn];
            int count = 0;
            Vector2 minimum = new(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 maximum = new(float.NegativeInfinity, float.NegativeInfinity);
            for (int index = 0; index < SmokeRootsPerColumn; index++)
            {
                Vector2Int cell = group.RootCell(index);
                if (emitted[..count].IndexOf(cell) >= 0) continue;
                emitted[count++] = cell;
                Vector2 point = JitteredCell(cell);
                Vector3 ground = surfaceAt(point);
                Vector3 rise = join - ground;
                rise.y = Mathf.Max(18f, rise.y);
                uint id = CellSeed(cell.x, cell.y);
                float seed = UnitFloat(id);
                float age = Mathf.Repeat(seconds * .34f + seed, 1f);
                var root = new Candidate(cell.x, cell.y, FireIntensityGrade.High, null, 1f, 1f, id);
                int before = SmokeCount;
                AddBillboard(root, ground, true, ground + rise * .53f, rise.normalized,
                    rootWidth, rise.magnitude * 1.08f, .58f, tint, seed, age,
                    new Vector3(rise.x, 0f, rise.z) * .53f, columnPart: 3);
                if (SmokeCount > before)
                {
                    minimum = Vector2.Min(minimum, point);
                    maximum = Vector2.Max(maximum, point);
                }
            }
            if (float.IsPositiveInfinity(minimum.x)) return;
            Vector2 covered = (maximum - minimum) * cellSize;
            float width = Mathf.Max(covered.x, covered.y) + rootWidth * .9f;
            float ratio = width / footprint;
            MinimumSmokeBaseWidth = MinimumSmokeBaseWidth == 0f ? width : Mathf.Min(width, MinimumSmokeBaseWidth);
            MinimumSmokeBaseCoverage = MinimumSmokeBaseCoverage == 0f ? ratio : Mathf.Min(ratio, MinimumSmokeBaseCoverage);
        }

        private void AddWeakSmoke(in Candidate cell, Vector3 ground)
        {
            float seed = UnitFloat(Hash(cell.Seed ^ 0xd8163841u));
            float age = Mathf.Repeat(seconds / (2.4f + .7f * seed) + seed, 1f);
            float size = cellSize * (.31f + .32f * age);
            float rise = cellSize * (.24f + .55f * age);
            Vector3 drift = wind * (rise * windStrength * (.18f + .68f * age));
            float alpha = .17f * Mathf.Sin(age * Mathf.PI);
            AddBillboard(cell, ground, true, ground + Vector3.up * rise + drift, smokeUp,
                size * 1.18f, size, alpha, smokeColor, seed, age, drift);
        }

        internal static float SmokeNearFade(float distance) =>
            Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((distance - SmokeFadeStart) / (SmokeFadeEnd - SmokeFadeStart)));

        private void AddBillboard(in Candidate cell, Vector3 ground, bool isSmoke, Vector3 center, Vector3 up,
                                  float width, float height, float alpha, Color32 tint, float seed,
                                  float phase, Vector3 windOffset, bool isSpark = false, bool isVapor = false, int columnPart = 0)
        {
            float radius = .5f * Mathf.Sqrt(width * width + height * height);
            if (!SphereVisible(center, radius)) return;
            // Keep the CPU occlusion test on the same alpha quantization as the batch vertex.
            float opacity = Mathf.RoundToInt(alpha * tint.a) / 255f;
            Vector3 right = isSmoke ? Vector3.Cross(up, cameraForward).normalized : cameraRight;
            var effect = new Billboard(cell.Grade, isSmoke, ground, center, right, up,
                cell.Cell, width, height, opacity, tint, seed, phase, windOffset,
                Vector3.Dot(cameraForward, center - cameraPosition), isSpark, columnPart: columnPart);
            billboards.Add(effect);
            if (isVapor) return;
            if (isSmoke)
            {
                SmokeCount++;
                smokeStats[(int)cell.Grade].Add(effect);
            }
            else
            {
                FlameCount++;
                if (!isSpark) flameStats[(int)cell.Grade].Add(effect);
            }
        }

        private void WriteQuad(int index, in Billboard effect)
        {
            Vector3 right = effect.Right * (effect.Width * .5f);
            Vector3 up = effect.Up * (effect.Height * .5f);
            float packedPhase = effect.ColumnPart switch
            {
                1 => -3f - effect.Phase,
                2 => -5f - effect.Phase,
                3 => -7f - effect.Phase,
                _ => effect.IsSmoke ? -1f - effect.Phase : effect.IsSpark ? 1f + effect.Phase : 0f,
            };
            Color32 color = effect.Tint;
            color.a = (byte)Mathf.RoundToInt(effect.Alpha * 255f);
            int vertex = index * 4;
            vertices[vertex] = new Vertex(effect.Center - right - up, color, 0f, 0f, effect.Seed, packedPhase);
            vertices[vertex + 1] = new Vertex(effect.Center + right - up, color, 1f, 0f, effect.Seed, packedPhase);
            vertices[vertex + 2] = new Vertex(effect.Center - right + up, color, 0f, 1f, effect.Seed, packedPhase);
            vertices[vertex + 3] = new Vertex(effect.Center + right + up, color, 1f, 1f, effect.Seed, packedPhase);
        }

        private void Submit(int count, Bounds bounds, int layer)
        {
            int vertexCount = count * 4;
            mesh.SetVertexBufferData(vertices, 0, 0, vertexCount, 0, UpdateFlags);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, count * 6)
            {
                bounds = bounds,
                firstVertex = 0,
                vertexCount = vertexCount,
            }, UpdateFlags);
            mesh.bounds = bounds;
            smokeProperties ??= new MaterialPropertyBlock();
            smokeProperties.SetVector("_ColumnFadeRange", new Vector4(SmokeFadeStart, SmokeFadeEnd, 0f, 0f));
            var parameters = new RenderParams(material)
            {
                matProps = smokeProperties,
                worldBounds = bounds,
                camera = camera,
                layer = layer,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
            };
            Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.identity);
            needsWarmDraw = false;
        }

        internal bool Occludes(Ray ray, float maxDistance) => Occludes(ray, maxDistance, null);

        internal bool Occludes(Ray ray, float maxDistance, bool? smoke)
        {
            float denominator = Vector3.Dot(ray.direction, cameraForward);
            if (Mathf.Abs(denominator) <= .00001f) return false;
            foreach (Billboard effect in billboards)
            {
                if (effect.IsSpark || (smoke.HasValue && effect.IsSmoke != smoke.Value)) continue;
                if (effect.IsVolume)
                {
                    if (IntersectsFlame(ray, maxDistance, effect)) return true;
                    continue;
                }
                Vector3 plane = Vector3.Cross(effect.Right, effect.Up);
                float projected = Vector3.Dot(ray.direction, plane);
                if (Mathf.Abs(projected) <= .00001f) continue;
                float distance = Vector3.Dot(effect.Center - ray.origin, plane) / projected;
                if (distance <= 0f || distance >= maxDistance) continue;
                Vector3 hit = ray.GetPoint(distance);
                Vector3 offset = hit - effect.Center;
                float u = .5f + Vector3.Dot(offset, effect.Right) / effect.Width;
                float v = .5f + Vector3.Dot(offset, effect.Up) / effect.Height;
                if (u <= 0f || u >= 1f || v <= 0f || v >= 1f) continue;
                float mask = effect.ColumnPart is 1 or 3
                    ? ColumnMask(u, v, effect.Seed, effect.Phase, effect.ColumnPart == 3) : SmokeMask(u, v);
                float fade = effect.ColumnPart == 0 ? 1f : SmokeNearFade(Vector3.Distance(cameraPosition, hit));
                if (mask * effect.Alpha * fade >= .09f) return true;
            }
            return false;
        }

        // Conservative luminous core of the tapered volume for unit readability.
        private static bool IntersectsFlame(Ray ray, float maxDistance, in Billboard volume)
        {
            float horizontal = 1f / Mathf.Max(.01f, volume.Width * .34f);
            float vertical = 1f / Mathf.Max(.01f, volume.Height * .38f);
            Vector3 center = volume.Source + Vector3.up * (volume.Height * .42f);
            Vector3 metric = new(horizontal, vertical, horizontal);
            Vector3 origin = Vector3.Scale(ray.origin - center, metric);
            Vector3 direction = Vector3.Scale(ray.direction, metric);
            float a = direction.sqrMagnitude;
            float b = Vector3.Dot(origin, direction);
            float c = origin.sqrMagnitude - 1f;
            float discriminant = b * b - a * c;
            if (discriminant < 0f) return false;
            float radius = Mathf.Sqrt(discriminant);
            return (-b + radius) / a > 0f && (-b - radius) / a < maxDistance;
        }

        private float ColumnMask(float u, float v, float seed, float phase, bool root)
        {
            float center = .5f + .075f * Mathf.Sin(v * 11f - phase * Tau + seed * 4f) * v;
            float span = root ? Mathf.Lerp(.45f, .17f, v) : Mathf.Lerp(.135f, .49f, v);
            float across = (u - center) / span;
            float profile = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.43f, 1f, Mathf.Abs(across)));
            float grain = smokeTexture.GetPixelBilinear(.5f + across * .42f, Mathf.Repeat(v * 3.4f - phase, 1f)).a;
            float alpha = root ? Mathf.Lerp(.86f, 0f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.72f, 1f, v)))
                : Mathf.Lerp(1f, .65f, v);
            return profile * (.55f + .45f * grain) * alpha;
        }

        private float SmokeMask(float u, float v) =>
            Mathf.Clamp01(smokeTexture.GetPixelBilinear(u, v).a * 1.35f);

        private static float UnitFloat(uint seed) => (seed & 0x00ffffffu) / 16777216f;

        private static uint CellSeed(int x, int y) =>
            Hash(unchecked((uint)x * 0x9e3779b9u ^ (uint)y * 0x85ebca6bu));

        private static uint Hash(uint value)
        {
            unchecked
            {
                value = (value ^ (value >> 16)) * 0x7feb352du;
                value = (value ^ (value >> 15)) * 0x846ca68bu;
                return value ^ (value >> 16);
            }
        }

        public void Dispose()
        {
            volumes.Dispose();
            ClearFrame();
            if (mesh != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
                else UnityEngine.Object.DestroyImmediate(mesh);
            }
            mesh = null;
            material = null;
            triedMaterial = false;
        }
    }
}
