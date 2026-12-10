using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    // A render-only level set. Cutting below the diagonal saddle (0.5) joins all eight neighbors.
    internal sealed class FireRegionSurface : IDisposable
    {
        private const float Boundary = .34f;
        private const float RefreshPeriod = .16f;
        private readonly List<Vector3> vertices = new();
        private readonly List<Vector2> coordinates = new();
        private readonly List<int> triangles = new();
        // X/Y store curtain and bed heights weighted by Z, the cell's animated coverage.
        private Vector3[] cells = Array.Empty<Vector3>();
        private int width, height, minX, minY, maxX, maxY, divisions;
        private float refreshAt;
        private Vector2 cameraCell;
        private Material material;
        private Mesh mesh;
        private Texture2D bedNoise;
        private bool tried, warm, hasSurface;

        internal bool Collecting { get; private set; }
        internal int AngledEdges { get; private set; }
        internal int BedPatches { get; private set; }

        internal Texture2D BedNoise
        {
            get
            {
                if (bedNoise != null) return bedNoise;
                const int size = 64;
                bedNoise = new Texture2D(size, size, TextureFormat.R8, true, true)
                {
                    name = "Fire bed noise",
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                };
                var texels = new byte[size * size];
                uint random = 0x239b71u;
                for (int i = 0; i < texels.Length; i++)
                {
                    unchecked { random = random * 1664525u + 1013904223u; }
                    texels[i] = (byte)(random >> 24);
                }
                bedNoise.SetPixelData(texels, 0);
                bedNoise.Apply(updateMipmaps: true, makeNoLongerReadable: true);
                return bedNoise;
            }
        }

        internal void Begin(int columns, int rows, int samplesPerCell, Vector2 view, float time)
        {
            Collecting = width != columns || height != rows || divisions != samplesPerCell ||
                time >= refreshAt || (view - cameraCell).sqrMagnitude > 2.25f;
            if (!Collecting) return;
            width = columns;
            height = rows;
            divisions = samplesPerCell;
            cameraCell = view;
            refreshAt = time + RefreshPeriod;
            int count = width * height;
            if (cells.Length != count) cells = new Vector3[count];
            else Array.Clear(cells, 0, count);
            minX = width;
            minY = height;
            maxX = maxY = -1;
        }

        internal void Reset()
        {
            refreshAt = 0f;
            hasSurface = Collecting = false;
            width = height = 0;
        }

        internal void AddCell(Vector2Int cell, float meters, float bedMeters, float coverage)
        {
            cells[cell.y * width + cell.x] = new Vector3(meters * coverage, bedMeters * coverage, coverage);
            minX = Mathf.Min(minX, cell.x);
            minY = Mathf.Min(minY, cell.y);
            maxX = Mathf.Max(maxX, cell.x);
            maxY = Mathf.Max(maxY, cell.y);
        }

        private Vector3 CellSurface(int x, int y) =>
            (uint)x < (uint)width && (uint)y < (uint)height ? cells[y * width + x] : Vector3.zero;

        internal bool HasCoverage(Vector2Int cell) => CellSurface(cell.x, cell.y).z >= Boundary;

        internal bool HasNeighbor(Vector2Int cell)
        {
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
                if ((x != 0 || y != 0) && CellSurface(cell.x + x, cell.y + y).z >= Boundary) return true;
            return false;
        }

        internal bool Contains(Vector2 point) => Sample(point, out _) >= Boundary;
        internal float HeightAt(Vector2 point)
        {
            Sample(point, out Vector2 meters);
            return meters.x;
        }

        private float Sample(Vector2 point, out Vector2 meters)
        {
            float x = point.x - .5f, y = point.y - .5f;
            int ix = Mathf.FloorToInt(x), iy = Mathf.FloorToInt(y);
            float u = Ease(x - ix), v = Ease(y - iy);
            Vector3 a = CellSurface(ix, iy), b = CellSurface(ix + 1, iy);
            Vector3 c = CellSurface(ix, iy + 1), d = CellSurface(ix + 1, iy + 1);
            Vector3 sample = Vector3.LerpUnclamped(Vector3.LerpUnclamped(a, b, u),
                Vector3.LerpUnclamped(c, d, u), v);
            meters = sample.z > 0f ? new Vector2(sample.x, sample.y) / sample.z : Vector2.zero;
            return sample.z;
        }

        private static float Ease(float value) => value * value * (3f - 2f * value);

        private static float Coverage(float a, float b, float c, float d, float u, float v) =>
            Mathf.LerpUnclamped(Mathf.LerpUnclamped(a, b, u), Mathf.LerpUnclamped(c, d, u), v);

        internal void Draw(Camera camera, int layer, Color core, Color edge, float time, Func<Vector2, Vector3> surface)
        {
            if (!tried)
            {
                tried = true;
                Shader shader = Resources.Load<Shader>("FireRegion");
                if (shader != null && shader.isSupported)
                {
                    material = new Material(shader) { name = "Connected fire front" };
                    material.SetTexture("_BedNoise", BedNoise);
                    mesh = new Mesh { name = "Fire region curtains", indexFormat = IndexFormat.UInt32 };
                    mesh.MarkDynamic();
                }
                else Debug.LogError("[FireRegion] Connected fire shader is unavailable.");
            }
            if (material == null) return;
            if (Collecting) Rebuild(surface);

            if (!hasSurface && warm) return;
            if (!hasSurface)
            {
                vertices.Clear();
                coordinates.Clear();
                triangles.Clear();
                Vector3 center = camera.transform.position + camera.transform.forward * (camera.nearClipPlane + .8f);
                AddQuad(center, center + camera.transform.right * .01f, .01f, .01f, 0f);
                Upload();
            }
            material.SetColor("_Core", core);
            material.SetColor("_Edge", edge);
            material.SetVector("_Motion", new Vector4(time, hasSurface ? 1f : 0f, 0f, 0f));
            var render = new RenderParams(material)
            {
                camera = camera,
                layer = layer,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
            };
            Graphics.RenderMesh(render, mesh, 0, Matrix4x4.identity);
            warm = true;
        }

        private void Rebuild(Func<Vector2, Vector3> surface)
        {
            vertices.Clear();
            coordinates.Clear();
            triangles.Clear();
            AngledEdges = BedPatches = 0;
            hasSurface = false;
            if (maxX < minX) return;

            for (int y = minY - 1; y <= maxY; y++)
            for (int x = minX - 1; x <= maxX; x++)
            {
                float a = CellSurface(x, y).z, b = CellSurface(x + 1, y).z;
                float c = CellSurface(x, y + 1).z, d = CellSurface(x + 1, y + 1).z;
                if (a < Boundary && b < Boundary && c < Boundary && d < Boundary) continue;
                Vector2 origin = new(x + .5f, y + .5f);
                if (a >= Boundary && b >= Boundary && c >= Boundary && d >= Boundary)
                {
                    if (divisions > 2) AddBedQuad(origin, 1f, surface);
                    continue;
                }

                float step = 1f / divisions;
                for (int dy = 0; dy < divisions; dy++)
                for (int dx = 0; dx < divisions; dx++)
                {
                    Vector2 p = origin + new Vector2(dx * step, dy * step);
                    float x0 = Ease(dx * step), x1 = Ease((dx + 1) * step);
                    float y0 = Ease(dy * step), y1 = Ease((dy + 1) * step);
                    float v0 = Coverage(a, b, c, d, x0, y0), v1 = Coverage(a, b, c, d, x1, y0);
                    float v2 = Coverage(a, b, c, d, x1, y1), v3 = Coverage(a, b, c, d, x0, y1);
                    March(p, step, v0, v1, v2, v3, surface);
                }
            }
            hasSurface = triangles.Count != 0;
            if (hasSurface) Upload();
        }

        private void March(Vector2 p, float step, float a, float b, float c, float d, Func<Vector2, Vector3> surface)
        {
            bool aIn = a >= Boundary, bIn = b >= Boundary, cIn = c >= Boundary, dIn = d >= Boundary;
            if (aIn && bIn && cIn && dIn)
            {
                if (divisions > 2) AddBedQuad(p, step, surface);
                return;
            }
            if (!(aIn || bIn || cIn || dIn)) return;
            Vector2 right = Vector2.right * step, up = Vector2.up * step;
            if (divisions > 2)
            {
                var v0 = new Vector3(p.x, p.y, a);
                var v1 = new Vector3(p.x + step, p.y, b);
                var v2 = new Vector3(p.x + step, p.y + step, c);
                var v3 = new Vector3(p.x, p.y + step, d);
                Vector3 center = (v0 + v1 + v2 + v3) * .25f;
                ClipBed(v0, v1, center, surface);
                ClipBed(v1, v2, center, surface);
                ClipBed(v2, v3, center, surface);
                ClipBed(v3, v0, center, surface);
            }
            Span<Vector2> edges = stackalloc Vector2[4];
            int count = 0;
            if (aIn != bIn) edges[count++] = p + right * Cross(a, b);
            if (bIn != cIn) edges[count++] = p + right + up * Cross(b, c);
            if (cIn != dIn) edges[count++] = p + up + right * Cross(d, c);
            if (dIn != aIn) edges[count++] = p + up * Cross(a, d);
            if (count == 2) AddStrip(edges[0], edges[1], surface);
            else
            {
                bool centerIn = (a + b + c + d) * .25f >= Boundary;
                int start = centerIn == aIn ? 0 : 1;
                AddStrip(edges[start], edges[start + 1], surface);
                AddStrip(edges[(start + 2) & 3], edges[(start + 3) & 3], surface);
            }
        }

        private static float Cross(float first, float second) => (Boundary - first) / (second - first);

        private void AddBedQuad(Vector2 origin, float size, Func<Vector2, Vector3> surface)
        {
            int start = vertices.Count;
            AddBedVertex(origin, surface);
            AddBedVertex(origin + Vector2.right * size, surface);
            AddBedVertex(origin + Vector2.one * size, surface);
            AddBedVertex(origin + Vector2.up * size, surface);
            AddBedIndices(start, 4);
        }

        private void ClipBed(Vector3 a, Vector3 b, Vector3 c, Func<Vector2, Vector3> surface)
        {
            Span<Vector3> points = stackalloc Vector3[3] { a, b, c };
            int start = vertices.Count;
            Vector3 last = c;
            foreach (Vector3 point in points)
            {
                bool oldInside = last.z >= Boundary, newInside = point.z >= Boundary;
                if (oldInside != newInside)
                    AddBedVertex(Vector3.LerpUnclamped(last, point, Cross(last.z, point.z)), surface);
                if (newInside) AddBedVertex(point, surface);
                last = point;
            }
            AddBedIndices(start, vertices.Count - start);
        }

        private void AddBedVertex(Vector2 p, Func<Vector2, Vector3> surface)
        {
            float coverage = Sample(p, out Vector2 meters);
            vertices.Add(surface(p) + Vector3.up * meters.y);
            coordinates.Add(new Vector2(-1f, Mathf.Clamp01((coverage - Boundary) / (1f - Boundary))));
        }

        private void AddBedIndices(int start, int length)
        {
            if (length < 3) return;
            BedPatches++;
            for (int i = 1; i < length - 1; i++)
            {
                triangles.Add(start);
                triangles.Add(start + i);
                triangles.Add(start + i + 1);
            }
        }

        private void AddStrip(Vector2 a, Vector2 b, Func<Vector2, Vector3> surface)
        {
            Vector2 direction = a - b;
            if (direction.sqrMagnitude < .000001f) return;
            if (Mathf.Abs(direction.x) > .01f && Mathf.Abs(direction.y) > .01f) AngledEdges++;
            AddQuad(surface(a), surface(b), HeightAt(a), HeightAt(b), 1f);
        }

        private void AddQuad(Vector3 a, Vector3 b, float heightA, float heightB, float vigor)
        {
            int start = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(a + Vector3.up * heightA);
            vertices.Add(b + Vector3.up * heightB);
            coordinates.Add(new Vector2(vigor, 0f));
            coordinates.Add(new Vector2(vigor, 0f));
            coordinates.Add(new Vector2(vigor, 1f));
            coordinates.Add(new Vector2(vigor, 1f));
            triangles.Add(start);
            triangles.Add(start + 1);
            triangles.Add(start + 2);
            triangles.Add(start + 2);
            triangles.Add(start + 1);
            triangles.Add(start + 3);
        }

        private void Upload()
        {
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, coordinates);
            mesh.SetTriangles(triangles, 0);
            Bounds bounds = mesh.bounds;
            bounds.Expand(10f);
            mesh.bounds = bounds;
        }

        public void Dispose()
        {
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
            if (material != null) UnityEngine.Object.Destroy(material);
            if (bedNoise != null) UnityEngine.Object.Destroy(bedNoise);
        }
    }
}
