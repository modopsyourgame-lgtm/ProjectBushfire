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
        private const int MaxBillboards = MaxFlames + MaxSmoke;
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

        private readonly struct GradeLook
        {
            public readonly float WidthCells;
            public readonly float HeightCells;
            public readonly int Tongues;

            public GradeLook(float widthCells, float heightCells, int tongues)
            {
                WidthCells = widthCells;
                HeightCells = heightCells;
                Tongues = tongues;
            }
        }

        private readonly struct Candidate
        {
            public readonly Vector2Int Cell;
            public readonly FireIntensityGrade Grade;
            public readonly uint Seed;

            public Candidate(int x, int y, FireIntensityGrade grade, uint seed)
            {
                Cell = new Vector2Int(x, y);
                Grade = grade;
                Seed = seed;
            }
        }

        internal readonly struct Billboard
        {
            public readonly FireIntensityGrade Grade;
            public readonly bool IsSmoke;
            public readonly bool IsSpark;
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
                             float alpha, Color32 tint, float seed, float phase, Vector3 windOffset, float depth, bool isSpark = false)
            {
                Grade = grade;
                IsSmoke = isSmoke;
                IsSpark = isSpark;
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

        private readonly List<Candidate> candidates = new(2048);
        private int[] groupWinners = Array.Empty<int>();
        private int groupColumns;
        private readonly List<Billboard> billboards = new(MaxBillboards);
        private readonly Plane[] frustum = new Plane[6];
        private readonly Vertex[] vertices = new Vertex[MaxBillboards * 4];
        private readonly Measurement[] flameStats = new Measurement[4];
        private readonly Measurement[] smokeStats = new Measurement[4];
        private Color flameLight, flameEdge;
        private Texture2D flameTexture, sparkTexture;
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
        private Color32 smokeColor;
        private int groupStride;
        private int flameBudget;
        private int smokeBudget;

        internal Detail Tier { get; private set; }
        internal int FlameCount { get; private set; }
        internal int SmokeCount { get; private set; }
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

        private static GradeLook LookOf(FireIntensityGrade grade) => grade switch
        {
            FireIntensityGrade.Low => new(.20f, .20f, 1),
            FireIntensityGrade.Moderate => new(.26f, .44f, 2),
            FireIntensityGrade.High => new(.34f, .88f, 3),
            _ => new(.47f, 1.55f, 4),
        };

        internal int FlameBillboardsPerCell(FireIntensityGrade grade)
        {
            int tongues = LookOf(grade).Tongues;
            return Tier switch
            {
                Detail.Close => tongues,
                Detail.Tactical => Mathf.Max(1, tongues - 1),
                Detail.Distant => grade == FireIntensityGrade.Extreme ? 2 : 1,
                _ => 0,
            };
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

            flameTexture = Resources.Load<Texture2D>("KenneyParticles/fire_01");
            sparkTexture = Resources.Load<Texture2D>("KenneyParticles/spark_03");
            if (flameTexture == null || sparkTexture == null || !flameTexture.isReadable)
            {
                Debug.LogError("[FireEffects] Kenney fire or spark texture is missing.");
                material = null;
                return;
            }
            material.SetTexture("_FlameTex", flameTexture);
            material.SetTexture("_SparkTex", sparkTexture);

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
            Array.Clear(flameStats, 0, flameStats.Length);
            Array.Clear(smokeStats, 0, smokeStats.Length);
            FlameCount = 0;
            SmokeCount = 0;
        }

        internal void BeginFrame(Camera view, float zoomCells, float cellSizeMeters, Vector2 windDirection,
                                 float windSpeed, float timeSeconds, FirePalette palette, int mapWidth, int mapHeight)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            ClearFrame();
            if (view == null) return;
            WarmUp();
            if (material == null) return;

            camera = view;
            cellSize = cellSizeMeters;
            seconds = timeSeconds;
            smokeColor = palette.SmokeColor;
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

            Tier = LayerOf(zoomCells);
            (groupStride, flameBudget, smokeBudget) = Tier switch
            {
                Detail.Close => (1, MaxFlames, MaxSmoke),
                Detail.Tactical => (2, 100, 18),
                Detail.Distant => (3, 52, 12),
                _ => (0, 0, 0),
            };
            if (groupStride > 1)
            {
                groupColumns = (mapWidth + groupStride - 1) / groupStride;
                int count = groupColumns * ((mapHeight + groupStride - 1) / groupStride) * flameStats.Length;
                if (groupWinners.Length < count) groupWinners = new int[count];
                Array.Fill(groupWinners, -1, 0, count);
            }
        }

        internal void AddCell(int x, int y, FireIntensityGrade grade)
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
                        candidates[existing] = new Candidate(x, y, grade, seed);
                    return;
                }
                groupWinners[group] = candidates.Count;
            }
            candidates.Add(new Candidate(x, y, grade, CellSeed(x, y)));
        }

        private bool SphereVisible(Vector3 point, float radius)
        {
            foreach (Plane plane in frustum)
                if (plane.GetDistanceToPoint(point) < -radius) return false;
            return true;
        }

        internal void Draw(int layer, Func<Vector2Int, Vector3> surfaceAt)
        {
            if (camera == null) return;
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            using var sample = DrawMarker.Auto();

            // The very first normal frame may have no fire. Submit a tiny transparent quad with
            // the same layout, pass and blend state to give the graphics driver an early draw.
            if (candidates.Count == 0)
            {
                if (needsWarmDraw)
                {
                    Vector3 center = cameraPosition + cameraForward * (camera.nearClipPlane + .5f);
                    var warm = new Billboard(default, false, center, center, cameraRight, smokeUp,
                        default, .01f, .01f, 0f, default, 0f, 0f, default, 0f);
                    WriteQuad(0, warm);
                    Submit(1, new Bounds(center, Vector3.one), layer);
                }
                return;
            }

            if (candidates.Count * FlameBillboardsPerCell(FireIntensityGrade.Extreme) > flameBudget)
                candidates.Sort(static (a, b) => a.Seed.CompareTo(b.Seed));

            foreach (Candidate candidate in candidates)
            {
                int tongues = FlameBillboardsPerCell(candidate.Grade);
                bool high = candidate.Grade >= FireIntensityGrade.High;
                if ((tongues == 0 || FlameCount == flameBudget) && (!high || SmokeCount == smokeBudget))
                    continue;

                // Only surviving candidates need a terrain sample and a world position.
                Vector3 ground = surfaceAt(candidate.Cell);
                float reach = high ? 1.8f : .7f;
                if (!SphereVisible(ground, reach * cellSize)) continue;
                for (int i = 0; i < tongues && FlameCount < flameBudget; i++)
                    AddFlame(candidate, ground, i, tongues);
                if (Tier == Detail.Close && high && FlameCount < flameBudget) AddSpark(candidate, ground);

                if (high)
                {
                    int puffs = Tier == Detail.Close && candidate.Grade == FireIntensityGrade.Extreme ? 2 : 1;
                    for (int i = 0; i < puffs && SmokeCount < smokeBudget; i++)
                        AddSmoke(candidate, ground, i);
                }

                if (FlameCount == flameBudget && SmokeCount == smokeBudget) break;
            }

            if (billboards.Count == 0) return;
            // One transparent batch. Keep the quads in back-to-front order within it.
            billboards.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
            Vector3 min = billboards[0].Center;
            Vector3 max = min;
            for (int i = 0; i < billboards.Count; i++)
            {
                WriteQuad(i, billboards[i]);
                int first = i * 4;
                for (int j = first; j < first + 4; j++)
                {
                    min = Vector3.Min(min, vertices[j].Position);
                    max = Vector3.Max(max, vertices[j].Position);
                }
            }
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            Submit(billboards.Count, bounds, layer);
        }

        private void AddFlame(in Candidate cell, Vector3 ground, int index, int tongues)
        {
            GradeLook look = LookOf(cell.Grade);
            float seed = UnitFloat(Hash(cell.Seed + (uint)index));
            float phase = Mathf.Repeat(seconds * (1.22f + .52f * seed) + seed, 1f);
            float flicker = .5f + .5f * Mathf.Sin(phase * Tau);
            float height = cellSize * look.HeightCells * (.80f + .20f * flicker);
            float width = cellSize * look.WidthCells * (.88f + .12f * flicker);
            float slot = tongues == 1 ? seed - .5f : index / (float)(tongues - 1) - .5f;
            Vector3 windOffset = wind * (height * .13f * windStrength);
            Vector3 center = ground + smokeUp * (height * .48f)
                + cameraRight * (cellSize * .35f * slot) + windOffset;
            AddBillboard(cell, ground, false, center, smokeUp, width, height, .72f + .22f * flicker,
                         Color.Lerp(flameEdge, flameLight, .35f + .60f * flicker), seed, phase, windOffset);
        }

        private void AddSpark(in Candidate cell, Vector3 ground)
        {
            float seed = UnitFloat(Hash(cell.Seed ^ 0x15717u));
            float age = Mathf.Repeat(seconds * (1.5f + seed) + seed, 1f);
            GradeLook look = LookOf(cell.Grade);
            float height = cellSize * look.HeightCells;
            float size = cellSize * (.027f + .02f * seed);
            Vector3 drift = wind * (height * .21f * windStrength * age);
            Vector3 center = ground + smokeUp * (height * (.45f + .5f * age)) +
                cameraRight * (seed - .5f) * cellSize * .28f + drift;
            AddBillboard(cell, ground, false, center, smokeUp, size, size, .7f * (1f - age),
                         flameLight, seed, age, drift, isSpark: true);
        }

        private void AddSmoke(in Candidate cell, Vector3 ground, int index)
        {
            GradeLook look = LookOf(cell.Grade);
            float seed = UnitFloat(Hash(cell.Seed ^ 0xd8163841u));
            float age = Mathf.Repeat(seconds / (2.4f + .7f * seed) + seed + index * .5f, 1f);
            float fade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age * 7f)) *
                         (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((age - .42f) / .58f)));
            float size = cellSize * (look.HeightCells * (.54f + .53f * age));
            float rise = cellSize * look.HeightCells * (.42f + .76f * age);
            float drift = cellSize * windStrength * (.12f + .77f * age);
            float alpha = (cell.Grade == FireIntensityGrade.Extreme ? .24f : .19f) * fade;
            if (alpha < .012f) return;

            Vector3 windOffset = wind * drift;
            Vector3 center = ground + Vector3.up * rise + windOffset;
            AddBillboard(cell, ground, true, center, smokeUp, size * 1.18f, size, alpha,
                         smokeColor, seed, age, windOffset);
        }

        private void AddBillboard(in Candidate cell, Vector3 ground, bool isSmoke, Vector3 center, Vector3 up,
                                  float width, float height, float alpha, Color32 tint, float seed,
                                  float phase, Vector3 windOffset, bool isSpark = false)
        {
            float radius = .5f * Mathf.Sqrt(width * width + height * height);
            if (!SphereVisible(center, radius)) return;
            // Keep the CPU occlusion test on the same alpha quantization as the batch vertex.
            float opacity = Mathf.RoundToInt(alpha * tint.a) / 255f;
            var effect = new Billboard(cell.Grade, isSmoke, ground, center, cameraRight, up,
                cell.Cell, width, height, opacity, tint, seed, phase, windOffset,
                Vector3.Dot(cameraForward, center - cameraPosition), isSpark);
            billboards.Add(effect);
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
            float packedPhase = effect.IsSmoke ? -1f - effect.Phase : effect.IsSpark ? 1f + effect.Phase : effect.Phase;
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
            var parameters = new RenderParams(material)
            {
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
                float distance = Vector3.Dot(effect.Center - ray.origin, cameraForward) / denominator;
                if (distance <= 0f || distance >= maxDistance) continue;
                Vector3 offset = ray.GetPoint(distance) - effect.Center;
                float u = .5f + Vector3.Dot(offset, effect.Right) / effect.Width;
                float v = .5f + Vector3.Dot(offset, effect.Up) / effect.Height;
                if (u <= 0f || u >= 1f || v <= 0f || v >= 1f) continue;
                float mask = effect.IsSmoke ? SmokeMask(u, v, effect.Seed, effect.Phase)
                                            : FlameMask(u, v, effect.Seed, effect.Phase);
                if (mask * effect.Alpha >= (effect.IsSmoke ? .09f : .22f)) return true;
            }
            return false;
        }

        // Keep these masks in step with FireBillboard.shader. Empty corners and faded wisps
        // leave the body readable and should not trigger stage 2's outline.
        private float FlameMask(float u, float v, float seed, float phase)
        {
            float bend = .11f * Mathf.Sin((phase + seed - v * .23f) * Tau) * v;
            float sampleU = .5f + (u - .5f) * .77f + bend;
            return flameTexture.GetPixelBilinear(sampleU, Mathf.Lerp(.14f, .86f, v)).a *
                Smooth01(u * 11f) * Smooth01((1f - u) * 11f) *
                Smooth01(v * 12f) * Smooth01((1f - v) * 10f);
        }

        private static float SmokeMask(float u, float v, float seed, float age)
        {
            float x = u - .5f;
            float y = v - .5f;
            float core = Smooth01((1f - 7f * x * x - 6f * y * y) * 1.4f);
            float side = x - (seed - .5f) * .35f;
            float crown = y - .12f - age * .07f;
            float lobe = Smooth01(1f - 13f * side * side - 14f * crown * crown);
            return Mathf.Max(.86f * core, .77f * lobe);
        }

        private static float Smooth01(float value)
        {
            value = Mathf.Clamp01(value);
            return value * value * (3f - 2f * value);
        }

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
