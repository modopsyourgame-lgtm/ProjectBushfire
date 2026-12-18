using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// OSM 주차장 판 그리기(생성기 v6 · 2026-12-18 · 사람 지시 「주차장 다시 만들기」) — 바닥 텍스처는 칸당 한 텍셀이라 외곽선 모양을 못 그려서, 주차장마다
    /// 0.5m 부호 거리(<see cref="ParkingLot.Distance"/>)를 마칭 스퀘어로 잘라 풀 가장자리 · 연석 · 아스팔트 판을 따로 깔고 주차칸 선을 얹는다.
    /// 세운 차는 차도 차(car_sedan)와 같은 모델 · 재질이다 — 「기존 차 색 세트」가 프로젝트에 없어(차도 차도 은색 한 텍스처) 색을 지어내지 않는다.
    /// 세운 차는 화면에서 <see cref="CarMinPixels"/>보다 작으면 안 그리고(전체 보기에서도 안 그린다) <see cref="CarDetailPixels"/> 아래는 상자로 그린다.
    /// </summary>
    public sealed class ParkingLots
    {
        /// <summary>층 수 — 풀 · 연석 · 아스팔트 · 선 · 진입로 아스팔트 · 진입로 경사(보도 색).</summary>
        public const int LayerCount = 6;
        /// <summary>진입로 높이(m · 땅 위) — 보도(0.16)보다 위 · 경사는 차도 아스팔트(0.12)에서 이 높이까지 오른다.</summary>
        public const float RampLift = .17f, RampRoadLift = .125f;
        /// <summary>층 높이(m · 땅 위) — 풀 · 연석 · 아스팔트 · 선(임시 · 땅과 겹쳐 깜빡이지 않을 만큼).</summary>
        private static readonly float[] Lift = { .03f, .06f, .08f, .10f };
        /// <summary>주차칸 선 폭(m · 임시).</summary>
        public const float LineMeters = .12f;
        /// <summary>세운 차 — 이 화면 크기(px)보다 작으면 안 그린다 · 이 크기 아래는 상자(임시).</summary>
        public const float CarMinPixels = 6f, CarDetailPixels = 30f;

        private CityLayout city;
        private float boundExaggeration;
        private readonly Mesh[] meshes = new Mesh[LayerCount];
        private readonly Material[] materials = new Material[LayerCount];
        private readonly MeshyBatcher batcher = new();
        private readonly List<(Vector3 Local, float Yaw)> cars = new();
        private readonly Plane[] planes = new Plane[6];

        public bool Built => city != null;
        public int Lots { get; private set; }
        public int Stalls { get; private set; }
        public int ParkedCars => cars.Count;
        public int Lines { get; private set; }
        /// <summary>진입로를 그린 주차장 수.</summary>
        public int Ramps { get; private set; }
        public int Vertices { get; private set; }
        public int DrawnCars { get; private set; }
        /// <summary>검사용 — 층별 메시(풀 · 연석 · 아스팔트 · 선).</summary>
        public Mesh MeshOf(int layer) => meshes[layer];

        public void Ensure(FireGrid grid, SimConfig config, FirePalette palette, float exaggeration, Func<float, float, float> surfaceAt)
        {
            CityLayout layout = grid?.City;
            if (ReferenceEquals(layout, city) && Mathf.Approximately(exaggeration, boundExaggeration)) return;
            Release();
            if (layout == null || layout.ParkingLots.Count == 0 || palette == null) return;
            city = layout;
            boundExaggeration = exaggeration;
            float cell = config.CellSizeMeters;
            CityEntrances.EnsureRamps(grid, config);
            var builders = new Builder[LayerCount];
            for (int i = 0; i < LayerCount; i++) builders[i] = new Builder();
            RoadField roadField = CityStreets.SharedField(layout, cell);
            Stalls = 0;
            Lines = 0;
            foreach (ParkingLot lot in layout.ParkingLots)
            {
                for (int layer = 0; layer < 3; layer++) March(lot, layer, builders[layer], cell, surfaceAt);
                AddLines(lot, builders[3], cell, surfaceAt);
                if (lot.Ramp != null) { AddRamp(lot.Ramp, builders[4], builders[5], roadField, cell, surfaceAt); Ramps++; }
                foreach (ParkingStall stall in lot.Stalls)
                {
                    Stalls++;
                    if (!stall.Car) continue;
                    // 앞으로 넣어 세운다 — 차 앞(+Z)이 통로 반대쪽.
                    Vector2 nose = -stall.Front;
                    float yaw = Mathf.Atan2(nose.x, nose.y) * Mathf.Rad2Deg;
                    cars.Add((new Vector3(stall.Center.x * cell, surfaceAt(stall.Center.x, stall.Center.y) + Lift[2], stall.Center.y * cell), yaw));
                }
            }
            Lots = layout.ParkingLots.Count;
            string[] names = { "Parking Grass", "Parking Curb", "Parking Asphalt", "Parking Lines", "Parking Ramp", "Parking Ramp Slope" };
            Color[] colors = { palette.CityGroundLawnColor, palette.CityCurbColor, palette.CityGroundParkingColor, palette.CityMarkingWhiteColor, palette.CityGroundParkingColor, palette.CitySidewalkColor };
            Vertices = 0;
            for (int i = 0; i < LayerCount; i++)
            {
                meshes[i] = builders[i].ToMesh(names[i]);
                Vertices += meshes[i].vertexCount;
                materials[i] = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = names[i], enableInstancing = true };
                materials[i].SetColor("_BaseColor", colors[i]);
                materials[i].SetFloat("_Smoothness", .12f);
            }
        }

        public void Release()
        {
            for (int i = 0; i < LayerCount; i++)
            {
                if (meshes[i] != null) UnityEngine.Object.Destroy(meshes[i]);
                if (materials[i] != null) UnityEngine.Object.Destroy(materials[i]);
                meshes[i] = null;
                materials[i] = null;
            }
            cars.Clear();
            city = null;
            Lots = Stalls = Lines = Vertices = DrawnCars = Ramps = 0;
        }

        /// <summary>판 넷(그림자는 안 드리우고 받는다) · 세운 차(화면 안 · 충분히 큰 것만 · showCars 거짓이면 안 그린다).</summary>
        public void Draw(Camera camera, int layer, Transform terrain, bool showCars)
        {
            DrawnCars = 0;
            if (city == null || camera == null) return;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            for (int i = 0; i < LayerCount; i++)
            {
                if (meshes[i] == null || meshes[i].vertexCount == 0) continue;
                var parameters = new RenderParams(materials[i]) { layer = layer, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
                Graphics.RenderMesh(parameters, meshes[i], 0, toWorld);
            }
            if (!showCars || cars.Count == 0) return;
            MeshyModel sedan = MeshyLibrary.Get("car_sedan");
            if (sedan == null) return;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Vector3 cameraAt = camera.transform.position;
            float radius = sedan.sizeMeters.magnitude * .5f;
            batcher.Clear();
            foreach (var (local, yaw) in cars)
            {
                Vector3 world = toWorld.MultiplyPoint3x4(local + Vector3.up * .7f);
                bool visible = true;
                foreach (Plane p in planes)
                    if (p.GetDistanceToPoint(world) < -radius) { visible = false; break; }
                if (!visible) continue;
                float pixels = MeshyLibrary.ProjectedPixels(cameraAt, camera.fieldOfView, camera.pixelHeight, world, sedan.sizeMeters.magnitude);
                if (pixels < CarMinPixels) continue;
                batcher.Add(sedan, pixels >= CarDetailPixels ? 0 : 2, toWorld * Matrix4x4.TRS(local, Quaternion.Euler(0f, yaw, 0f), Vector3.one));
                DrawnCars++;
            }
            batcher.Flush(layer);
        }

        // ── 메시 ─────────────────────────────────────────────────

        /// <summary>층 하나를 마칭 스퀘어로 — 네 모서리가 다 안인 칸은 가로로 이어 사각형 하나로, 걸친 칸은 모서리 · 변 교차점 다각형을 부채꼴로.</summary>
        private static void March(ParkingLot lot, int layer, Builder b, float cell, Func<float, float, float> surfaceAt)
        {
            float lift = Lift[layer];
            Vector3 V(Vector2 g) => new(g.x * cell, surfaceAt(g.x, g.y) + lift, g.y * cell);
            var poly = new List<Vector2>(8);
            for (int j = -1; j < lot.Height; j++)
            {
                int runStart = int.MinValue;
                for (int i = -1; i <= lot.Width; i++)
                {
                    float a = lot.Level(i, j, layer), c = lot.Level(i + 1, j, layer), d = lot.Level(i + 1, j + 1, layer), e = lot.Level(i, j + 1, layer);
                    bool full = i < lot.Width && a > 0f && c > 0f && d > 0f && e > 0f;
                    if (full) { if (runStart == int.MinValue) runStart = i; continue; }
                    if (runStart != int.MinValue)
                    {
                        b.Quad(V(lot.SampleAt(runStart, j)), V(lot.SampleAt(i, j)), V(lot.SampleAt(i, j + 1)), V(lot.SampleAt(runStart, j + 1)));
                        runStart = int.MinValue;
                    }
                    if (i >= lot.Width || (a <= 0f && c <= 0f && d <= 0f && e <= 0f)) continue;
                    poly.Clear();
                    Vector2 p0 = lot.SampleAt(i, j), p1 = lot.SampleAt(i + 1, j), p2 = lot.SampleAt(i + 1, j + 1), p3 = lot.SampleAt(i, j + 1);
                    Corner(poly, p0, a, p1, c);
                    Corner(poly, p1, c, p2, d);
                    Corner(poly, p2, d, p3, e);
                    Corner(poly, p3, e, p0, a);
                    for (int k = 1; k + 1 < poly.Count; k++) b.Triangle(V(poly[0]), V(poly[k]), V(poly[k + 1]));
                }
            }
        }

        /// <summary>모서리 p(값 vp)가 안이면 넣고, 다음 모서리 q와 부호가 갈리면 변의 0 지점을 넣는다.</summary>
        private static void Corner(List<Vector2> poly, Vector2 p, float vp, Vector2 q, float vq)
        {
            if (vp > 0f) poly.Add(p);
            if ((vp > 0f) != (vq > 0f)) poly.Add(Vector2.Lerp(p, q, vp / (vp - vq)));
        }

        /// <summary>주차칸 옆 선(칸 깊이만큼 · 이웃 칸과 같은 선은 한 번).</summary>
        private void AddLines(ParkingLot lot, Builder b, float cell, Func<float, float, float> surfaceAt)
        {
            float lift = Lift[3];
            Vector3 V(Vector2 g) => new(g.x * cell, surfaceAt(g.x, g.y) + lift, g.y * cell);
            var seen = new HashSet<(int, int)>();
            float half = ParkingLot.StallWidth * .5f / cell, depth = ParkingLot.StallDepth * .5f / cell, thick = LineMeters * .5f / cell;
            foreach (ParkingStall stall in lot.Stalls)
            {
                Vector2 f = stall.Front, s = new(-f.y, f.x);
                foreach (float sign in new[] { -1f, 1f })
                {
                    Vector2 mid = stall.Center + s * (half * sign);
                    if (!seen.Add((Mathf.RoundToInt(mid.x * cell * 20f), Mathf.RoundToInt(mid.y * cell * 20f)))) continue;
                    Vector2 a = mid - f * depth, c = mid + f * depth;
                    b.Quad(V(a - s * thick), V(c - s * thick), V(c + s * thick), V(a + s * thick));
                    Lines++;
                }
            }
        }

        /// <summary>
        /// 진입로(2026-12-19) — 아스팔트 판(층 4 · 지형 + 0.17m · 보도 · 연석 구간은 가로선 1m마다 연석 바깥까지)과 보도 색 경사(층 5 · 연석 바깥 0.3m에서 차도 안 0.4m까지 0.17 → 0.125m).
        /// 연석은 같은 구간에서 <c>CityStreets</c>가 끊는다. 꺾인 길이면 앞 길은 모퉁이까지 · 마지막 길은 모퉁이 정사각형부터.
        /// </summary>
        private static void AddRamp(ParkingRamp ramp, Builder asphalt, Builder slope, RoadField field, float cell, Func<float, float, float> surfaceAt)
        {
            Vector3 V(Vector2 m, float lift) => new(m.x, surfaceAt(m.x / cell, m.y / cell) + lift, m.y);
            float hw = ramp.WidthMeters * .5f;
            // 앞 길(꺾인 길만) — 시작 → 모퉁이
            if (ramp.Path.Length == 3)
            {
                Vector2 a = ramp.Path[0] * cell, b = ramp.Path[1] * cell, d = (b - a).normalized, l = new(-d.y, d.x);
                asphalt.Quad(V(a - l * hw, RampLift), V(b - l * hw, RampLift), V(b + l * hw, RampLift), V(a + l * hw, RampLift));
            }
            // 마지막 길 — 가로선마다 연석 바깥까지 아스팔트 · 연석 바깥 → 경사 끝까지 보도 색 경사
            int n = ramp.CurbOuter.Length;
            Vector2 start = ramp.LegStart * cell;
            float from = ramp.Path.Length == 3 ? -hw : 0f;
            Vector2 P(int k, float s) => start + ramp.Lateral * (-hw + k * ramp.WidthMeters / (n - 1)) + ramp.Direction * s;
            for (int k = 0; k + 1 < n; k++)
                asphalt.Quad(V(P(k, from), RampLift), V(P(k, ramp.CurbOuter[k]), RampLift), V(P(k + 1, ramp.CurbOuter[k + 1]), RampLift), V(P(k + 1, from), RampLift));
            const int steps = 4;
            for (int k = 0; k + 1 < n; k++)
                for (int t = 0; t < steps; t++)
                {
                    Vector3 Q(int line, int step)
                    {
                        float s = Mathf.Lerp(ramp.CurbOuter[line], ramp.SlopeEnd[line], step / (float)steps);
                        Vector2 m = P(line, s);
                        float d = field.Asphalt(m / cell);
                        float h = d >= RampCurbOuter ? RampLift : Mathf.Lerp(RampRoadLift, RampLift, Mathf.Clamp01((d - RampSlopeEnd) / (RampCurbOuter - RampSlopeEnd)));
                        return V(m, h);
                    }
                    slope.Quad(Q(k, t), Q(k, t + 1), Q(k + 1, t + 1), Q(k + 1, t));
                }
        }

        private const float RampCurbOuter = CityEntrances.RampCurbOuter, RampSlopeEnd = CityEntrances.RampSlopeEnd;

        private sealed class Builder
        {
            private readonly List<Vector3> vertices = new();
            private readonly List<int> triangles = new();

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                Triangle(a, b, c);
                Triangle(a, c, d);
            }

            /// <summary>위를 보게 감는다(넓이 없는 것은 버린다).</summary>
            public void Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 face = Vector3.Cross(b - a, c - a);
                if (face.sqrMagnitude < 1e-8f) return;
                int i = vertices.Count;
                vertices.Add(a);
                if (face.y >= 0f) { vertices.Add(b); vertices.Add(c); }
                else { vertices.Add(c); vertices.Add(b); }
                triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
            }

            public Mesh ToMesh(string name)
            {
                var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(vertices);
                var normals = new Vector3[vertices.Count];
                for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
                mesh.SetNormals(normals);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }
    }
}
