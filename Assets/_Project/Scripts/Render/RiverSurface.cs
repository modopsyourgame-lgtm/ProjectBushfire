using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 강(B2 · 2026-12-15) — 물 칸(다리 밑 포함)에서 만든 매끈한 물 면 · 모래/자갈 둑 띠 · 둑의 바위.
    /// 지형 색칠에는 물 색을 쓰지 않는다(강바닥 모래색) — 지형 텍스처가 칸 하나 = 텍셀 하나라 파랑이 옆 땅으로 번졌다.
    /// 지형 높이를 그대로 따라가므로(5×5 조각 · 같은 대각선) 시뮬 지형을 건드리지 않는다. 시뮬은 아무것도 모른다.
    /// </summary>
    public sealed class RiverSurface
    {
        public const int SamplesPerCell = 5;
        private const float WaterLift = .12f, BankOuter = .2f, BankInner = .5f;

        private Mesh water, banks;
        private Mesh rock;
        private Material waterMaterial, bankMaterial;
        private Texture2D waves, fieldTexture;
        private static readonly int WaterFieldId = Shader.PropertyToID("_WaterField"),
            WaterFieldInfoId = Shader.PropertyToID("_WaterFieldInfo"), WaterBedId = Shader.PropertyToID("_WaterBedColor");
        private readonly List<Matrix4x4> rocks = new();
        private readonly Matrix4x4[] buffer = new Matrix4x4[1023];
        private FireGrid builtGrid;
        private float builtExaggeration = -1f;

        public Mesh WaterMesh => water;
        public Mesh BankMesh => banks;
        public int RockCount => rocks.Count;
        public float FlowTime { get; private set; }

        /// <summary>칸 중심 기준의 물 비율(0~1) — 0.5보다 크면 물. 검사 · 풀/나무 배치가 쓴다.</summary>
        public float Coverage(Vector2 p) => Sample(field, p);

        private float[] field;
        private int fineWidth, fineHeight;

        public void Ensure(FireGrid grid, SimConfig config, FirePalette palette, float exaggeration,
                           Func<float, float, float> surface, RoadField roads)
        {
            if (grid == null || palette == null) return;
            if (ReferenceEquals(grid, builtGrid) && Mathf.Approximately(exaggeration, builtExaggeration)) return;
            Release();
            builtGrid = grid;
            builtExaggeration = exaggeration;
            float cell = config.CellSizeMeters;
            int w = grid.Width, h = grid.Height;
            CityLayout city = grid.City;
            var wet = new bool[w * h];
            bool any = false;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    any |= wet[y * w + x] = grid.IsWater(x, y) || (city != null && city.IsBridge(x, y));
            if (!any) return;
            field = BuildField(wet, w, h);
            ShareField(palette);
            Vector2[] flow = FlowDirections(grid, wet, w, h);
            EnsureMaterials(palette);
            waterMaterial.SetFloat("_CalmStart", config.RiverCalmStartMetersPerPixel);
            waterMaterial.SetFloat("_CalmFull", config.RiverCalmFullMetersPerPixel);
            BuildMeshes(wet, flow, palette, cell, surface, w, h);
            PlaceRocks(cell, surface, roads, w, h);
        }

        public void Draw(Camera camera, int layer, Transform terrain, float time, float winter, float reflection)
        {
            if (water == null || camera == null) return;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            FlowTime = time;
            waterMaterial.SetFloat("_FlowTime", time);
            waterMaterial.SetFloat("_Reflection", reflection);   // 0 끔 · 1 보통 · 1.7 강하게(품질 높음)
            bankMaterial.SetFloat("_SnowAmount", winter);
            var parameters = new RenderParams(waterMaterial) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f) };
            Graphics.RenderMesh(parameters, water, 0, toWorld);
            var bankParameters = new RenderParams(bankMaterial) { camera = camera, layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = parameters.worldBounds };
            Graphics.RenderMesh(bankParameters, banks, 0, toWorld);
            bankParameters.shadowCastingMode = ShadowCastingMode.On;
            for (int offset = 0; offset < rocks.Count; offset += buffer.Length)
            {
                int count = Mathf.Min(buffer.Length, rocks.Count - offset);
                for (int i = 0; i < count; i++) buffer[i] = toWorld * rocks[offset + i];
                Graphics.RenderMeshInstanced(bankParameters, rock, 0, buffer, count);
            }
        }

        public void Release()
        {
            Discard(water); Discard(banks); Discard(rock); Discard(waterMaterial); Discard(bankMaterial); Discard(waves);
            water = banks = rock = null;
            waterMaterial = bankMaterial = null;
            waves = null;
            rocks.Clear();
            field = null;
            Shader.SetGlobalVector(WaterFieldInfoId, Vector4.zero);
            Discard(fieldTexture);
            fieldTexture = null;
            builtGrid = null;
            builtExaggeration = -1f;
        }

        private static void Discard(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o);
            else UnityEngine.Object.DestroyImmediate(o);
        }

        /// <summary>지형 셰이더가 같은 물 모양으로 강바닥을 칠하게 전역 텍스처로 넘긴다(물 면 아래 네모난 땅 색 없애기).</summary>
        private void ShareField(FirePalette palette)
        {
            fieldTexture = new Texture2D(fineWidth, fineHeight, TextureFormat.R8, false, true)
            { name = "Water field", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            var bytes = new byte[field.Length];
            for (int i = 0; i < field.Length; i++) bytes[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(field[i]) * 255f);
            fieldTexture.SetPixelData(bytes, 0);
            fieldTexture.Apply(false, true);
            Shader.SetGlobalTexture(WaterFieldId, fieldTexture);
            Shader.SetGlobalColor(WaterBedId, palette.RiverBedColor);
            Shader.SetGlobalVector(WaterFieldInfoId, new Vector4(fineWidth, fineHeight, SamplesPerCell, 1f));
        }

        // ── 물 모양 ─────────────────────────────────────────

        /// <summary>칸 중심의 물 여부를 촘촘한 격자(칸당 5)에서 선형 보간하고 살짝 흐려 둥근 물가를 만든다.</summary>
        private float[] BuildField(bool[] wet, int w, int h)
        {
            fineWidth = w * SamplesPerCell + 1;
            fineHeight = h * SamplesPerCell + 1;
            var f = new float[fineWidth * fineHeight];
            float At(int x, int y) => wet[Mathf.Clamp(y, 0, h - 1) * w + Mathf.Clamp(x, 0, w - 1)] ? 1f : 0f;
            for (int j = 0; j < fineHeight; j++)
                for (int i = 0; i < fineWidth; i++)
                {
                    float px = i / (float)SamplesPerCell - .5f, py = j / (float)SamplesPerCell - .5f;
                    int x = Mathf.FloorToInt(px), y = Mathf.FloorToInt(py);
                    float tx = px - x, ty = py - y;
                    f[j * fineWidth + i] = Mathf.Lerp(Mathf.Lerp(At(x, y), At(x + 1, y), tx), Mathf.Lerp(At(x, y + 1), At(x + 1, y + 1), tx), ty);
                }
            var blur = new float[f.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                for (int j = 0; j < fineHeight; j++)
                    for (int i = 0; i < fineWidth; i++)
                    {
                        float sum = 0f;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                                sum += f[Mathf.Clamp(j + dy, 0, fineHeight - 1) * fineWidth + Mathf.Clamp(i + dx, 0, fineWidth - 1)];
                        blur[j * fineWidth + i] = sum / 9f;
                    }
                (f, blur) = (blur, f);
            }
            return f;
        }

        private float Sample(float[] f, Vector2 p)
        {
            if (f == null) return 0f;
            float px = Mathf.Clamp(p.x * SamplesPerCell, 0f, fineWidth - 1.001f), py = Mathf.Clamp(p.y * SamplesPerCell, 0f, fineHeight - 1.001f);
            int x = (int)px, y = (int)py;
            float tx = px - x, ty = py - y;
            return Mathf.Lerp(Mathf.Lerp(f[y * fineWidth + x], f[y * fineWidth + x + 1], tx),
                Mathf.Lerp(f[(y + 1) * fineWidth + x], f[(y + 1) * fineWidth + x + 1], tx), ty);
        }

        /// <summary>칸마다 흐름 방향 — 둘레 물 칸의 주축. 부호는 낮은 쪽(하류)으로, 평평하면 +y.</summary>
        private static Vector2[] FlowDirections(FireGrid grid, bool[] wet, int w, int h)
        {
            float low = 0f, high = 0f; int lowCount = 0, highCount = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (wet[y * w + x])
                    {
                        if (y < h / 2) { low += grid.GetCell(x, y).elevation; lowCount++; }
                        else { high += grid.GetCell(x, y).elevation; highCount++; }
                    }
            bool towardPlusY = lowCount == 0 || highCount == 0 || high / highCount <= low / lowCount + .5f;
            var result = new Vector2[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sxx = 0f, syy = 0f, sxy = 0f, mx = 0f, my = 0f; int n = 0;
                    for (int dy = -5; dy <= 5; dy++)
                        for (int dx = -5; dx <= 5; dx++)
                        {
                            int cx = x + dx, cy = y + dy;
                            if (cx < 0 || cy < 0 || cx >= w || cy >= h || !wet[cy * w + cx]) continue;
                            mx += dx; my += dy; n++;
                        }
                    if (n < 3) { result[y * w + x] = towardPlusY ? Vector2.up : Vector2.down; continue; }
                    mx /= n; my /= n;
                    for (int dy = -5; dy <= 5; dy++)
                        for (int dx = -5; dx <= 5; dx++)
                        {
                            int cx = x + dx, cy = y + dy;
                            if (cx < 0 || cy < 0 || cx >= w || cy >= h || !wet[cy * w + cx]) continue;
                            sxx += (dx - mx) * (dx - mx); syy += (dy - my) * (dy - my); sxy += (dx - mx) * (dy - my);
                        }
                    float angle = .5f * Mathf.Atan2(2f * sxy, sxx - syy);
                    var axis = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    if ((axis.y < 0f) == towardPlusY) axis = -axis;
                    result[y * w + x] = axis;
                }
            return result;
        }

        private struct Point { public Vector2 p; public float f; }

        /// <summary>볼록 다각형에서 값이 <paramref name="level"/> 이상(또는 이하)인 쪽만 남긴다.</summary>
        private static void Clip(List<Point> input, List<Point> output, float level, bool above)
        {
            output.Clear();
            for (int i = 0; i < input.Count; i++)
            {
                Point a = input[i], b = input[(i + 1) % input.Count];
                bool ai = above ? a.f >= level : a.f <= level, bi = above ? b.f >= level : b.f <= level;
                if (ai) output.Add(a);
                if (ai != bi)
                {
                    float t = (level - a.f) / (b.f - a.f);
                    output.Add(new Point { p = Vector2.LerpUnclamped(a.p, b.p, t), f = level });
                }
            }
        }

        private void BuildMeshes(bool[] wet, Vector2[] flow, FirePalette palette, float cell, Func<float, float, float> surface, int w, int h)
        {
            var wv = new List<Vector3>(); var wc = new List<Color>(); var wf = new List<Vector2>(); var wt = new List<int>();
            var bv = new List<Vector3>(); var bc = new List<Color>(); var bt = new List<int>();
            var poly = new List<Point>(8); var a = new List<Point>(8); var b = new List<Point>(8);
            var random = new System.Random(7);
            Color Bank(Vector2 p)
            {
                // 모래 바탕에 자갈 · 돌 얼룩(2.5m · 1m 잡음).
                float n = Mathf.PerlinNoise(p.x * 7.3f, p.y * 7.3f), m = Mathf.PerlinNoise(p.x * 21f + 11f, p.y * 21f);
                Color c = n > .52f ? palette.BankSandColor : n > .4f ? palette.BankGravelColor : palette.BankRockColor;
                return c * (.75f + .5f * m);
            }
            bool Near(int x, int y)
            {
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (x + dx >= 0 && y + dy >= 0 && x + dx < w && y + dy < h && wet[(y + dy) * w + x + dx]) return true;
                return false;
            }
            void Emit(List<Point> shape, Action<Point> add, List<int> tris, int start)
            {
                if (shape.Count < 3) return;
                foreach (Point p in shape) add(p);
                for (int k = 1; k + 1 < shape.Count; k++) { tris.Add(start); tris.Add(start + k + 1); tris.Add(start + k); }
            }
            var quad = new Point[4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!Near(x, y)) continue;
                    for (int sj = 0; sj < SamplesPerCell; sj++)
                        for (int si = 0; si < SamplesPerCell; si++)
                        {
                            int i = x * SamplesPerCell + si, j = y * SamplesPerCell + sj;
                            float s = 1f / SamplesPerCell;
                            Point Corner(int ci, int cj) => new() { p = new Vector2(ci * s, cj * s), f = field[cj * fineWidth + ci] };
                            quad[0] = Corner(i, j); quad[1] = Corner(i + 1, j); quad[2] = Corner(i + 1, j + 1); quad[3] = Corner(i, j + 1);
                            float max = Mathf.Max(quad[0].f, quad[1].f, Mathf.Max(quad[2].f, quad[3].f));
                            if (max < BankOuter) continue;
                            // 지형 삼각형과 같은 대각선(왼아래–오른위)으로 둘로.
                            for (int half = 0; half < 2; half++)
                            {
                                poly.Clear();
                                poly.Add(quad[0]);
                                if (half == 0) { poly.Add(quad[1]); poly.Add(quad[2]); }
                                else { poly.Add(quad[2]); poly.Add(quad[3]); }
                                Clip(poly, a, BankInner, true);
                                int start = wv.Count;
                                Emit(a, p =>
                                {
                                    wv.Add(new Vector3(p.p.x * cell, surface(p.p.x, p.p.y) + WaterLift, p.p.y * cell));
                                    float depth = Mathf.Clamp01((p.f - BankInner) / .45f), foam = Mathf.Clamp01(1f - (p.f - BankInner) / .12f);
                                    wc.Add(new Color(depth, foam, 0f, 1f));
                                    Vector2Int c = new(Mathf.Clamp((int)p.p.x, 0, w - 1), Mathf.Clamp((int)p.p.y, 0, h - 1));
                                    wf.Add(flow[c.y * w + c.x]);
                                }, wt, start);
                                Clip(poly, a, BankOuter, true);
                                Clip(a, b, BankInner, false);
                                start = bv.Count;
                                Emit(b, p =>
                                {
                                    float t = Mathf.InverseLerp(BankOuter, BankInner, p.f);
                                    bv.Add(new Vector3(p.p.x * cell, surface(p.p.x, p.p.y) + Mathf.Lerp(.03f, WaterLift + .02f, t), p.p.y * cell));
                                    bc.Add(Bank(p.p));
                                }, bt, start);
                            }
                        }
                }
            water = ToMesh("River water", wv, wc, wt, wf);
            banks = ToMesh("River banks", bv, bc, bt, null);
        }

        private static Mesh ToMesh(string name, List<Vector3> v, List<Color> c, List<int> t, List<Vector2> uv)
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(v);
            mesh.SetColors(c);
            if (uv != null) mesh.SetUVs(0, uv);
            mesh.SetTriangles(t, 0);
            var normals = new Vector3[v.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
            mesh.normals = normals;
            mesh.RecalculateBounds();
            return mesh;
        }

        // ── 둑의 바위 ────────────────────────────────────

        private void PlaceRocks(float cell, Func<float, float, float> surface, RoadField roads, int w, int h)
        {
            rock = BuildRock();
            var random = new System.Random(19);
            for (int j = 0; j < fineHeight - 1; j += 2)
                for (int i = 0; i < fineWidth - 1; i += 2)
                {
                    float f = field[j * fineWidth + i];
                    if (f < .24f || f > .55f || random.Next(3) != 0) continue;
                    Vector2 p = new(i / (float)SamplesPerCell + (float)(random.NextDouble() - .5) * .1f,
                                    j / (float)SamplesPerCell + (float)(random.NextDouble() - .5) * .1f);
                    if (roads != null && roads.Asphalt(p) < 2f) continue;
                    float size = Mathf.Lerp(.5f, 1.8f, Mathf.Pow((float)random.NextDouble(), 2f));
                    var position = new Vector3(p.x * cell, surface(p.x, p.y) + size * .1f, p.y * cell);
                    rocks.Add(Matrix4x4.TRS(position, Quaternion.Euler(0f, random.Next(360), 0f),
                        new Vector3(size, size * Mathf.Lerp(.45f, .7f, (float)random.NextDouble()), size * Mathf.Lerp(.7f, 1.2f, (float)random.NextDouble()))));
                }
        }

        private Mesh BuildRock()
        {
            // 정이십면체를 조금 찌그러뜨린 덩어리(면마다 납작한 색).
            float t = (1f + Mathf.Sqrt(5f)) * .5f;
            var p = new[]
            {
                new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
                new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
                new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
            };
            var random = new System.Random(3);
            for (int i = 0; i < p.Length; i++) p[i] = p[i].normalized * Mathf.Lerp(.75f, 1.15f, (float)random.NextDouble());
            int[] faces = { 0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
                            3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1 };
            var v = new List<Vector3>(); var n = new List<Vector3>(); var c = new List<Color>(); var tris = new List<int>();
            Color tone = bankMaterialRock;
            for (int i = 0; i < faces.Length; i += 3)
            {
                Vector3 a = p[faces[i]], b = p[faces[i + 1]], d = p[faces[i + 2]];
                Vector3 normal = Vector3.Cross(b - a, d - a).normalized;
                if (Vector3.Dot(normal, a) < 0f) { (b, d) = (d, b); normal = -normal; }
                Color face = tone * (.85f + .3f * (float)random.NextDouble());
                foreach (Vector3 q in new[] { a, b, d }) { tris.Add(v.Count); v.Add(q); n.Add(normal); c.Add(face); }
            }
            var mesh = new Mesh { name = "River rock" };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetColors(c);
            mesh.SetTriangles(tris, 0);
            return mesh;
        }

        private Color bankMaterialRock;

        private void EnsureMaterials(FirePalette palette)
        {
            bankMaterialRock = palette.BankRockColor * 1.35f;
            waves = BuildWaves(128);
            waterMaterial = new Material(Resources.Load<Shader>("Shaders/River")) { name = "River" };
            waterMaterial.SetTexture("_Waves", waves);
            waterMaterial.SetColor("_Shallow", palette.WaterShallowColor);
            waterMaterial.SetColor("_Deep", palette.WaterDeepColor);
            waterMaterial.SetColor("_Foam", palette.WaterFoamColor);
            waterMaterial.SetColor("_Sky", palette.WaterSkyColor);
            bankMaterial = new Material(Resources.Load<Material>("City/VertexLit")) { name = "River banks" };
            bankMaterial.SetColor("_Snow", palette.WinterGroundColor);
            bankMaterial.SetFloat("_Grain", .65f);
        }

        /// <summary>이어 붙는(주기) 잔물결 — rg는 기울기, a는 거품용 잡음. 저장소 안에서 코드로 만든다.</summary>
        private static Texture2D BuildWaves(int size)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            { name = "River waves", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear };
            var random = new System.Random(11);
            var waves = new (int kx, int ky, float phase, float amp)[18];
            for (int i = 0; i < waves.Length; i++)
            {
                int kx = random.Next(-7, 8), ky = random.Next(-7, 8);
                if (kx == 0 && ky == 0) kx = 3;
                waves[i] = (kx, ky, (float)random.NextDouble() * 6.283f, 1f / Mathf.Sqrt(kx * kx + ky * ky));
            }
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = 0f, dy = 0f, height = 0f;
                    foreach (var (kx, ky, phase, amp) in waves)
                    {
                        float angle = 6.283185f * (kx * x + ky * y) / size + phase;
                        float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
                        height += s * amp;
                        dx += c * amp * kx;
                        dy += c * amp * ky;
                    }
                    pixels[y * size + x] = new Color(Mathf.Clamp01(.5f + dx * .06f), Mathf.Clamp01(.5f + dy * .06f), .5f, Mathf.Clamp01(.5f + height * .22f));
                }
            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }
}
