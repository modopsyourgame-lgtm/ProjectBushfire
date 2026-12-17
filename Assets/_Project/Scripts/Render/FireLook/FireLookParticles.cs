using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>불 · 연기 · 물 입자의 종류 — <c>FireLookParticle.shader</c>의 <c>kind</c>와 같다.</summary>
    internal enum FireParticleKind
    {
        Flame = 0, Smoke = 1, Spark = 2, Steam = 3, Droplet = 4, WallMark = 5, WaterStream = 6, Dust = 7,
    }

    /// <summary>
    /// B3 입자 묶음(2026-12-17) — 한 프레임에 쓸 입자를 모아 뒤에서 앞으로 정렬한 뒤 판 하나씩 정점으로 써서 <b>한 번에</b> 그린다.
    /// 입자는 상태가 없다: 위치 · 크기 · 투명도는 (표시 시계 · 방출구 · 씨앗)으로 그때그때 계산하므로
    /// 시계가 멈추면(일시정지) 모든 입자가 그 자리에 멈추고, 같은 시계면 같은 그림이다(결정론).
    /// </summary>
    internal sealed class FireLookParticles : IDisposable
    {
        internal const string ShaderResource = "Shaders/FireLookParticle";
        private const MeshUpdateFlags UpdateFlags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;

        private static readonly VertexAttributeDescriptor[] Layout =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4),
            new(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4),
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 Position;
            public Color32 Color;
            public Vector4 Shape;
            public Vector4 Aux;
        }

        private struct Item
        {
            public Vector3 Center, Right, Up;
            public Color32 Color;
            public FireParticleKind Kind;
            public float Seed, Life, A, B, C;
        }

        private readonly int capacity;
        private readonly Item[] items;
        private readonly float[] keys;
        private readonly int[] order;
        private Vertex[] vertices;
        private Mesh mesh;
        private Material material;
        private bool tried;
        private int count;
        private Vector3 min, max;

        internal FireLookParticles(int capacity)
        {
            this.capacity = capacity;
            items = new Item[capacity];
            keys = new float[capacity];
            order = new int[capacity];
        }

        internal int Count => count;
        internal int Capacity => capacity;
        internal bool Ready => material != null;
        internal int Dropped { get; private set; }
        /// <summary>겹쳐 그리기 예산(화면 면적의 몇 배까지 큰 연기 판을 그리나) — 품질 단계가 정한다.</summary>
        internal float OverdrawBudget { get; set; } = 3f;
        /// <summary>예산 때문에 건너뛴 큰 연기 판 수(마지막 그리기).</summary>
        internal int Skipped { get; private set; }
        internal int CountOf(FireParticleKind kind)
        {
            int n = 0;
            for (int i = 0; i < count; i++) if (items[i].Kind == kind) n++;
            return n;
        }

        /// <summary>이 프레임에 방출한 입자의 화면 깊이 순 · 종류 · 위치(검사가 읽는다).</summary>
        internal void Snapshot(int index, out FireParticleKind kind, out Vector3 center, out float radius, out float alpha)
        {
            Item item = items[index];
            kind = item.Kind;
            center = item.Center;
            radius = Mathf.Max(item.Right.magnitude, item.Up.magnitude);
            alpha = item.Color.a / 255f;
        }

        internal void Clear()
        {
            count = 0;
            Dropped = 0;
        }

        internal bool Full => count >= capacity;

        internal void Add(FireParticleKind kind, Vector3 center, Vector3 halfRight, Vector3 halfUp, Color32 color,
                          float seed, float life, float a = 0f, float b = 0f, float c = 0f)
        {
            if (count >= capacity) { Dropped++; return; }
            ref Item item = ref items[count++];
            item.Center = center;
            item.Right = halfRight;
            item.Up = halfUp;
            item.Color = color;
            item.Kind = kind;
            item.Seed = seed;
            item.Life = life;
            item.A = a;
            item.B = b;
            item.C = c;
        }

        /// <summary>카메라를 보는 정사각 판(연기 · 수증기 · 먼지 · 물방울).</summary>
        internal void AddRound(FireParticleKind kind, Vector3 center, float radius, Camera view, Color32 color, float seed, float life,
                               float a = 0f, float b = 0f, float c = 0f, float rotation = 0f)
        {
            Vector3 right = view.transform.right, up = view.transform.up;
            if (rotation != 0f)
            {
                float s = Mathf.Sin(rotation), k = Mathf.Cos(rotation);
                (right, up) = (right * k + up * s, up * k - right * s);
            }
            Add(kind, center, right * radius, up * radius, color, seed, life, a, b, c);
        }

        /// <summary>축(bottom → top)을 따라 서고 카메라 쪽으로 눕는 판(불꽃 혀 · 불씨 · 물줄기 띠).</summary>
        internal void AddAlongAxis(FireParticleKind kind, Vector3 bottom, Vector3 top, float width, Camera view, Color32 color, float seed,
                                   float life, float a = 0f, float b = 0f, float c = 0f)
        {
            Vector3 axis = top - bottom;
            Vector3 toCamera = view.transform.position - (bottom + top) * .5f;
            Vector3 right = Vector3.Cross(axis, toCamera);
            if (right.sqrMagnitude < 1e-6f) right = view.transform.right;
            right = right.normalized * (width * .5f);
            Add(kind, (bottom + top) * .5f, right, axis * .5f, color, seed, life, a, b, c);
        }

        /// <summary>벽(법선)에 붙는 판(그을림 · 창 불빛). up = 위쪽 방향.</summary>
        internal void AddOnWall(Vector3 center, Vector3 normal, float halfWidth, float halfHeight, Color32 color, float seed, float life,
                                bool glow, Vector3 worldUp)
        {
            Vector3 right = Vector3.Cross(worldUp, normal);
            if (right.sqrMagnitude < 1e-6f) right = Vector3.Cross(Vector3.right, normal);
            right = right.normalized;
            Vector3 up = Vector3.Cross(normal, right).normalized;
            Add(FireParticleKind.WallMark, center + normal * .08f, right * halfWidth, up * halfHeight, color, seed, life, 0f, glow ? 1f : 0f, glow ? 1f : 0f);
        }

        private bool EnsureResources()
        {
            if (tried) return material != null;
            tried = true;
            Shader shader = Resources.Load<Shader>(ShaderResource);
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("[FireLook] FireLookParticle 셰이더를 쓸 수 없다.");
                return false;
            }
            material = new Material(shader) { name = "Fire look particles" };
            vertices = new Vertex[capacity * 4];
            mesh = new Mesh { name = "Fire look particles", indexFormat = capacity * 4 > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.MarkDynamic();
            mesh.SetVertexBufferParams(vertices.Length, Layout);
            if (mesh.indexFormat == IndexFormat.UInt16)
            {
                var indices = new ushort[capacity * 6];
                for (int i = 0; i < capacity; i++)
                {
                    int s = i * 6, v = i * 4;
                    indices[s] = (ushort)v; indices[s + 1] = (ushort)(v + 1); indices[s + 2] = (ushort)(v + 2);
                    indices[s + 3] = (ushort)(v + 2); indices[s + 4] = (ushort)(v + 1); indices[s + 5] = (ushort)(v + 3);
                }
                mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length, UpdateFlags);
            }
            else
            {
                var indices = new int[capacity * 6];
                for (int i = 0; i < capacity; i++)
                {
                    int s = i * 6, v = i * 4;
                    indices[s] = v; indices[s + 1] = v + 1; indices[s + 2] = v + 2;
                    indices[s + 3] = v + 2; indices[s + 4] = v + 1; indices[s + 5] = v + 3;
                }
                mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length, UpdateFlags);
            }
            mesh.subMeshCount = 1;
            return true;
        }

        /// <summary>
        /// 모은 입자를 그린다. 전역 값(시계 · 해 · 밝기)은 부른 쪽이 정해 넣는다.
        /// <paramref name="view"/> 깊이로 뒤에서 앞으로 정렬한다 — 불꽃(가산에 가까움)과 연기(알파)가 한 묶음에서 자연스럽게 섞인다.
        /// </summary>
        internal void Draw(Camera view, int layer, float time, Vector4 sunView, Vector4 sunColor, Vector4 ambientAndFlameBoost, float softDistance)
        {
            if (count == 0 || !EnsureResources()) return;
            Vector3 forward = view.transform.forward, origin = view.transform.position;
            // 겹쳐 그리기 예산 — 큰 연기 판(화면의 큰 몫)이 쌓이면 화소가 몇 번씩 그려진다. 합이 예산(화면 면적의 몇 배)을 넘으면
            // 큰 판 중 일부를 씨앗 순서대로 건너뛴다(같은 판이 계속 빠지므로 깜빡이지 않는다).
            float pixelsPerMeterAtOne = view.pixelHeight * .5f / Mathf.Tan(view.fieldOfView * .5f * Mathf.Deg2Rad);
            float screenArea = view.pixelWidth * (float)view.pixelHeight;
            float coverage = 0f;
            for (int i = 0; i < count; i++)
            {
                ref Item item = ref items[i];
                if (item.Kind != FireParticleKind.Smoke && item.Kind != FireParticleKind.Steam && item.Kind != FireParticleKind.Dust) continue;
                float depth = Mathf.Max(1f, Vector3.Dot(item.Center - origin, forward));
                float radiusPixels = item.Right.magnitude * pixelsPerMeterAtOne / depth;
                coverage += Mathf.Min(1f, 4f * radiusPixels * radiusPixels / screenArea);
            }
            float keepFraction = coverage > OverdrawBudget ? OverdrawBudget / coverage : 1f;
            Skipped = 0;
            int drawn = 0;
            for (int i = 0; i < count; i++)
            {
                ref Item item = ref items[i];
                if (FireLookSystem.DebugCostMode == 4 && (item.Kind == FireParticleKind.Smoke || item.Kind == FireParticleKind.Steam || item.Kind == FireParticleKind.Dust)) { Skipped++; continue; }
                if (FireLookSystem.DebugCostMode == 5 && (item.Kind == FireParticleKind.Flame || item.Kind == FireParticleKind.Spark)) { Skipped++; continue; }
                if (keepFraction < 1f && (item.Kind == FireParticleKind.Smoke || item.Kind == FireParticleKind.Steam || item.Kind == FireParticleKind.Dust))
                {
                    float depth = Mathf.Max(1f, Vector3.Dot(item.Center - origin, forward));
                    float radiusPixels = item.Right.magnitude * pixelsPerMeterAtOne / depth;
                    if (4f * radiusPixels * radiusPixels / screenArea > .01f && Mathf.Repeat(Mathf.Sin(item.Seed * 127.1f) * 43758.5453f, 1f) > keepFraction) { Skipped++; continue; }
                }
                keys[drawn] = -Vector3.Dot(item.Center - origin, forward);
                order[drawn] = i;
                drawn++;
            }
            if (drawn == 0) return;
            Array.Sort(keys, order, 0, drawn);
            int totalCount = count;
            count = drawn;
            min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            max = -min;
            for (int n = 0; n < count; n++)
            {
                ref Item item = ref items[order[n]];
                int v = n * 4;
                Vector3 r = item.Right, u = item.Up, c = item.Center;
                Vector4 aux = new(item.Life, item.A, item.B, item.C);
                float kind = (float)item.Kind;
                vertices[v] = new Vertex { Position = c - r - u, Color = item.Color, Shape = new Vector4(0, 0, kind, item.Seed), Aux = aux };
                vertices[v + 1] = new Vertex { Position = c + r - u, Color = item.Color, Shape = new Vector4(1, 0, kind, item.Seed), Aux = aux };
                vertices[v + 2] = new Vertex { Position = c - r + u, Color = item.Color, Shape = new Vector4(0, 1, kind, item.Seed), Aux = aux };
                vertices[v + 3] = new Vertex { Position = c + r + u, Color = item.Color, Shape = new Vector4(1, 1, kind, item.Seed), Aux = aux };
                Vector3 extent = new(Mathf.Abs(r.x) + Mathf.Abs(u.x), Mathf.Abs(r.y) + Mathf.Abs(u.y), Mathf.Abs(r.z) + Mathf.Abs(u.z));
                min = Vector3.Min(min, c - extent);
                max = Vector3.Max(max, c + extent);
            }
            int vertexCount = count * 4;
            mesh.SetVertexBufferData(vertices, 0, 0, vertexCount, 0, UpdateFlags);
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, count * 6) { bounds = bounds, firstVertex = 0, vertexCount = vertexCount }, UpdateFlags);
            mesh.bounds = bounds;
            Shader.SetGlobalFloat("_FireLookTime", time);
            Shader.SetGlobalVector("_FireLookSunView", sunView);
            Shader.SetGlobalVector("_FireLookSunColor", sunColor);
            Shader.SetGlobalVector("_FireLookAmbient", ambientAndFlameBoost);
            material.SetFloat("_SoftDistance", softDistance);
            var parameters = new RenderParams(material)
            {
                worldBounds = bounds,
                camera = view,
                layer = layer,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
            };
            Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.identity);
            count = totalCount;
        }

        public void Dispose()
        {
            if (mesh != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(mesh); else UnityEngine.Object.DestroyImmediate(mesh); }
            if (material != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(material); else UnityEngine.Object.DestroyImmediate(material); }
            mesh = null;
            material = null;
            tried = false;
        }
    }
}
