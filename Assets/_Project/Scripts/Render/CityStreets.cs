using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 도시 도로 3D(도시 다시 짓기 B1 · 2026-12-14) — 아스팔트 · 차선(노란 중앙선 · 흰 점선) · 연석과 보도 · 교차로 · 신호등과 횡단보도 · 정지선 ·
    /// 다리(상판 · 난간 · 교각). <b>렌더 전용</b> — 도시 배치(<see cref="CityLayout"/>)를 읽기만 한다. 도시 생성기 v2 도시에서만 그린다.
    ///
    /// 도로는 칸 계단이 아니라 도로 줄(<see cref="RoadLine"/>)의 칸 중심을 두 번 다듬은(Chaikin) 곡선을 따라 깐다 — 굽은 간선 · 순환도로가
    /// 톱니로 안 보이게. 메시는 도시가 바뀌거나 지형 과장이 바뀔 때만 다시 만든다(재질마다 메시 하나 · 매 프레임 드로우 몇 번).
    /// 신호등 불빛만 매 프레임 상태(<see cref="CityTraffic.LightFor"/>)에 맞춰 그린다.
    /// </summary>
    public sealed class CityStreets
    {
        // 폭(m · 임시) — 칸 20m 안에 차로 + 보도. 간선 4차로 · 보조 2차로 · 골목 좁은 2차로 · 산지 2차로(보도 없음).
        public static float AsphaltMeters(RoadClass c) => c switch
        {
            RoadClass.Arterial => 14f, RoadClass.Collector => 8f, RoadClass.Alley => 5.5f, RoadClass.Rural => 7f, _ => 0f,
        };
        /// <summary>차로 한 줄의 중심이 도로 가운데서 떨어진 거리(m) — 소방차 · 일반 차가 달리는 차로(오른쪽 바깥 차로).</summary>
        public static float RightLaneMeters(RoadClass c) => c switch
        {
            RoadClass.Arterial => 5.25f, RoadClass.Collector => 2f, RoadClass.Alley => 1.4f, RoadClass.Rural => 1.75f, _ => 0f,
        };
        public const float CurbMeters = .3f, CurbHeight = .18f, AsphaltLift = .12f, MarkLift = .16f;
        /// <summary>
        /// 횡단보도 · 정지선(교차로 칸 가운데에서 진입로 쪽으로 잰 칸). 횡단보도 가운데가 보도 선(가운데에서 <see cref="CityTraffic.SidewalkOffsetCells"/>)과
        /// 같아 보행자가 그 위로 건넌다. 정지선은 횡단보도 바로 뒤.
        /// </summary>
        public const float CrosswalkStartCells = .33f, CrosswalkDepthCells = .18f, StopLineCells = .56f;
        private const float DashOn = 3f, DashOff = 5f, LineWidth = .15f;
        private const float DeckThickness = 1.2f, RailHeight = 1.1f, PierEveryCells = 1.5f;

        private enum Part { Asphalt, White, Yellow, Sidewalk, Curb, Concrete, Railing, Pole, Count }

        private readonly Mesh[] meshes = new Mesh[(int)Part.Count];
        private readonly Material[] materials = new Material[(int)Part.Count];
        private Material lampOff, lampRed, lampYellow, lampGreen;
        private Mesh lampQuad;
        private CityLayout boundCity;
        private float boundExaggeration = -1f;
        private FirePalette palette;
        private readonly List<SignalHead> heads = new();
        private readonly List<Matrix4x4>[] lampBatches = { new(), new(), new(), new() };
        private readonly Matrix4x4[] buffer = new Matrix4x4[1023];

        /// <summary>신호등 머리 하나 — 교차로 칸 · 이 머리가 마주 보는 진입 방향(차가 오는 쪽) · 불빛 셋의 행렬(빨강 · 노랑 · 초록).</summary>
        public readonly struct SignalHead
        {
            public readonly Vector2Int Intersection, Approach;
            public readonly Matrix4x4 Red, Yellow, Green;
            public SignalHead(Vector2Int intersection, Vector2Int approach, Matrix4x4 red, Matrix4x4 yellow, Matrix4x4 green)
            {
                Intersection = intersection; Approach = approach; Red = red; Yellow = yellow; Green = green;
            }
        }

        // 자리가 정해진 소품(Meshy) — 본부 건물 · 소화전 · 가로수 · 공원 나무. 지형 좌표계 행렬.
        private readonly List<(MeshyModel model, Matrix4x4 local, float scale, bool tree)> props = new();
        private readonly MeshyBatcher propBatcher = new();
        public int Props => props.Count;
        public int Trees { get; private set; }
        public int HydrantModels { get; private set; }
        public MeshyBatcher PropBatcher => propBatcher;

        public int Vertices { get; private set; }
        public int Signals => heads.Count;
        public int CrosswalkCount { get; private set; }
        public int StopLineCount { get; private set; }
        public int BridgeDeckCount { get; private set; }
        public int DrawCalls { get; private set; }
        public bool Built => boundCity != null;

        public void Release()
        {
            for (int i = 0; i < meshes.Length; i++)
            {
                if (meshes[i] != null) Discard(meshes[i]);
                meshes[i] = null;
            }
            foreach (Material m in materials) if (m != null) Discard(m);
            foreach (Material m in new[] { lampOff, lampRed, lampYellow, lampGreen }) if (m != null) Discard(m);
            if (lampQuad != null) Discard(lampQuad);
            System.Array.Clear(materials, 0, materials.Length);
            lampOff = lampRed = lampYellow = lampGreen = null;
            lampQuad = null;
            boundCity = null;
            heads.Clear();
            props.Clear();
        }

        /// <summary>도시 · 지형 과장이 바뀌었으면 다시 만든다. surface = 격자 좌표 → 지형 표면 높이(m).</summary>
        public void Ensure(FireGrid grid, SimConfig config, FirePalette firePalette, float exaggeration, System.Func<float, float, float> surface)
        {
            CityLayout city = grid?.City;
            if (city == null || city.GeneratorVersion < 2 || firePalette == null)
            {
                if (boundCity != null) Release();
                return;
            }
            if (ReferenceEquals(city, boundCity) && Mathf.Approximately(exaggeration, boundExaggeration) && ReferenceEquals(palette, firePalette)) return;
            Release();
            palette = firePalette;
            Build(grid, config, city, surface);
            boundCity = city;
            boundExaggeration = exaggeration;
        }

        public void Draw(Camera camera, int layer, Transform terrain, CityTraffic traffic)
        {
            DrawCalls = 0;
            if (boundCity == null || camera == null) return;
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            for (int i = 0; i < meshes.Length; i++)
            {
                if (meshes[i] == null || meshes[i].vertexCount == 0) continue;
                var parameters = new RenderParams(materials[i])
                {
                    layer = layer,
                    receiveShadows = true,
                    shadowCastingMode = (Part)i is Part.Pole or Part.Railing or Part.Concrete ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    worldBounds = new Bounds(toWorld.MultiplyPoint3x4(meshes[i].bounds.center), meshes[i].bounds.size + Vector3.one * 10f),
                };
                Graphics.RenderMesh(parameters, meshes[i], 0, toWorld);
                DrawCalls++;
            }
            DrawProps(camera, layer, toWorld);
            if (heads.Count == 0 || lampQuad == null) return;
            foreach (List<Matrix4x4> list in lampBatches) list.Clear();
            foreach (SignalHead head in heads)
            {
                SignalLight light = traffic != null ? traffic.LightFor(head.Intersection, -head.Approach) : SignalLight.Red;
                lampBatches[light == SignalLight.Red ? 1 : 0].Add(toWorld * head.Red);
                lampBatches[light == SignalLight.Yellow ? 2 : 0].Add(toWorld * head.Yellow);
                lampBatches[light == SignalLight.Green ? 3 : 0].Add(toWorld * head.Green);
            }
            Material[] lamps = { lampOff, lampRed, lampYellow, lampGreen };
            for (int k = 0; k < lampBatches.Length; k++)
            {
                List<Matrix4x4> list = lampBatches[k];
                var parameters = new RenderParams(lamps[k]) { layer = layer, shadowCastingMode = ShadowCastingMode.Off, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f) };
                for (int offset = 0; offset < list.Count; offset += buffer.Length)
                {
                    int count = Mathf.Min(buffer.Length, list.Count - offset);
                    list.CopyTo(offset, buffer, 0, count);
                    Graphics.RenderMeshInstanced(parameters, lampQuad, 0, buffer, count);
                    DrawCalls++;
                }
            }
        }

        // ── 만들기 ─────────────────────────────────────────────────

        private sealed class Builder
        {
            public readonly List<Vector3> Vertices = new();
            public readonly List<Vector3> Normals = new();
            public readonly List<int> Triangles = new();

            /// <summary>위를 보는 사각형(시계 반대가 위 · a b c d 차례로 둘레).</summary>
            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                int i = Vertices.Count;
                Vertices.Add(a); Vertices.Add(b); Vertices.Add(c); Vertices.Add(d);
                for (int k = 0; k < 4; k++) Normals.Add(normal);
                Vector3 face = Vector3.Cross(b - a, c - a);
                if (Vector3.Dot(face, normal) >= 0f) { Triangles.Add(i); Triangles.Add(i + 1); Triangles.Add(i + 2); Triangles.Add(i); Triangles.Add(i + 2); Triangles.Add(i + 3); }
                else { Triangles.Add(i); Triangles.Add(i + 2); Triangles.Add(i + 1); Triangles.Add(i); Triangles.Add(i + 3); Triangles.Add(i + 2); }
            }

            /// <summary>상자(가운데 · 크기 · y축 회전) — 위 · 네 옆면(바닥은 안 그린다).</summary>
            public void Box(Vector3 center, Vector3 size, float yawDegrees)
            {
                Quaternion q = Quaternion.Euler(0f, yawDegrees, 0f);
                Vector3 h = size * .5f;
                Vector3 P(float x, float y, float z) => center + q * new Vector3(x * h.x, y * h.y, z * h.z);
                Quad(P(-1, 1, -1), P(1, 1, -1), P(1, 1, 1), P(-1, 1, 1), Vector3.up);
                Quad(P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), q * Vector3.forward);
                Quad(P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), q * Vector3.back);
                Quad(P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), q * Vector3.right);
                Quad(P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), q * Vector3.left);
            }

            public Mesh ToMesh(string name)
            {
                var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(Vertices);
                mesh.SetNormals(Normals);
                mesh.SetTriangles(Triangles, 0);
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        private void Build(FireGrid grid, SimConfig config, CityLayout city, System.Func<float, float, float> surface)
        {
            float cell = config.CellSizeMeters;
            var parts = new Builder[(int)Part.Count];
            for (int i = 0; i < parts.Length; i++) parts[i] = new Builder();
            CrosswalkCount = StopLineCount = BridgeDeckCount = 0;

            // 교차로 · 갈림길 칸(도로 이웃 셋 이상 · 줄이 겹치는 칸) — 여기서는 차선을 안 긋고 연석을 끊는다.
            var junction = new HashSet<Vector2Int>();
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (city.RoadClassAt(x, y) == RoadClass.None) continue;
                    int arms = 0;
                    foreach (Vector2Int d in Four)
                        if (city.RoadClassAt(x + d.x, y + d.y) != RoadClass.None) arms++;
                    if (arms >= 3) junction.Add(new Vector2Int(x, y));
                }
            foreach (Intersection i in city.Intersections) junction.Add(i.Cell);

            foreach (RoadLine line in city.Roads)
                BuildLine(line, grid, city, surface, cell, parts, junction);
            foreach (Intersection i in city.Intersections)
                BuildJunction(i, grid, city, surface, cell, parts);
            BuildProps(grid, city, surface, cell, junction);

            string[] names = { "Asphalt", "White", "Yellow", "Sidewalk", "Curb", "Concrete", "Railing", "Pole" };
            Vertices = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                meshes[i] = parts[i].ToMesh("City Streets " + names[i]);
                Vertices += meshes[i].vertexCount;
            }
            materials[(int)Part.Asphalt] = Lit("Asphalt", palette.CityAsphaltColor);
            materials[(int)Part.White] = Lit("Marking White", palette.CityMarkingWhiteColor);
            materials[(int)Part.Yellow] = Lit("Marking Yellow", palette.CityMarkingYellowColor);
            materials[(int)Part.Sidewalk] = Lit("Sidewalk", palette.CitySidewalkColor);
            materials[(int)Part.Curb] = Lit("Curb", palette.CityCurbColor);
            materials[(int)Part.Concrete] = Lit("Bridge", palette.CityBridgeColor);
            materials[(int)Part.Railing] = Lit("Railing", palette.CityRailingColor);
            materials[(int)Part.Pole] = Lit("Signal Pole", palette.CitySignalPoleColor);
            lampOff = Lit("Lamp Off", palette.CitySignalOffColor);
            lampRed = Lit("Lamp Red", palette.CitySignalRedColor, true);
            lampYellow = Lit("Lamp Yellow", palette.CitySignalYellowColor, true);
            lampGreen = Lit("Lamp Green", palette.CitySignalGreenColor, true);
            var quad = new Builder();
            quad.Quad(new Vector3(-.5f, -.5f, 0f), new Vector3(.5f, -.5f, 0f), new Vector3(.5f, .5f, 0f), new Vector3(-.5f, .5f, 0f), Vector3.back);
            lampQuad = quad.ToMesh("Signal Lamp");
        }

        private static readonly Vector2Int[] Four = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        private static uint Hash(int x, int y, int salt) => (uint)(x * 73856093 ^ y * 19349663 ^ salt * 83492791);

        /// <summary>
        /// 본부 건물(station_hq · 본부 대지 2×2 · 남쪽 도로를 본다) · 소화전(fire_hydrant · 도로 칸 가장자리 보도 · 표시 1.5배) ·
        /// 가로수(street_tree · 간선 · 보조도로 칸 넷 중 하나 꼴 · 보도 한쪽) · 공원 나무(공원 칸 둘 중 하나 꼴 · 가로수와 유칼립투스 반반) ·
        /// 뒷마당 나무(잔디 칸 셋 중 하나 꼴).
        /// </summary>
        private void BuildProps(FireGrid grid, CityLayout city, System.Func<float, float, float> surface, float cell, HashSet<Vector2Int> junction)
        {
            props.Clear();
            Trees = HydrantModels = 0;
            Matrix4x4 Place(Vector2 at, float yaw, float scale) =>
                Matrix4x4.TRS(new Vector3(at.x * cell, surface(at.x, at.y), at.y * cell), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale);
            if (city.Headquarters is Vector2Int hq && city.HeadquartersLot.width > 0 && MeshyLibrary.Get("station_hq") is MeshyModel hqModel)
            {
                RectInt lot = city.HeadquartersLot;
                float fit = Mathf.Min(lot.width * cell * .95f / hqModel.sizeMeters.x, lot.height * cell * .95f / hqModel.sizeMeters.z, 1.15f);
                props.Add((hqModel, Place(lot.center, 180f, fit), fit, false));
            }
            if (MeshyLibrary.Get("fire_hydrant") is MeshyModel hydrant)
                foreach (Vector2Int h in city.Hydrants)
                {
                    Vector2Int side = Vector2Int.zero;
                    foreach (Vector2Int d in Four)
                        if (city.RoadClassAt(h.x + d.x, h.y + d.y) == RoadClass.None) { side = d; break; }
                    Vector2 at = new Vector2(h.x + .5f, h.y + .5f) + (Vector2)side * .44f;
                    props.Add((hydrant, Place(at, Mathf.Atan2(-side.x, -side.y) * Mathf.Rad2Deg, 1.5f), 1.5f, false));
                    HydrantModels++;
                }
            MeshyModel street = MeshyLibrary.Get("street_tree"), gum = MeshyLibrary.Get("eucalyptus_tree");
            if (street == null) return;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    RoadClass c = city.RoadClassAt(x, y);
                    uint hash = Hash(x, y, 11);
                    if (c is RoadClass.Arterial or RoadClass.Collector && !junction.Contains(new Vector2Int(x, y)) && !city.IsBridge(x, y) && hash % 4 == 0)
                    {
                        bool horizontal = city.RoadClassAt(x - 1, y) != RoadClass.None || city.RoadClassAt(x + 1, y) != RoadClass.None;
                        Vector2 side = horizontal ? new Vector2(0f, hash % 8 < 4 ? 1f : -1f) : new Vector2(hash % 8 < 4 ? 1f : -1f, 0f);
                        Vector2Int beside = new(x + (int)side.x, y + (int)side.y);
                        if (city.RoadClassAt(beside.x, beside.y) != RoadClass.None) continue;
                        float scale = .85f + .3f * (hash % 97) / 97f;
                        props.Add((street, Place(new Vector2(x + .5f, y + .5f) + side * .465f, hash % 360, scale), scale, true));
                        Trees++;
                    }
                    else if (c == RoadClass.None && city.GroundAt(x, y) == CityGround.Park && hash % 2 == 0)
                    {
                        Vector2 jitter = new((hash % 13) / 13f - .5f, (hash / 13 % 13) / 13f - .5f);
                        MeshyModel kind = gum != null && hash % 4 == 0 ? gum : street;
                        float scale = (kind == gum ? .55f : .9f) + .25f * (hash % 89) / 89f;
                        props.Add((kind, Place(new Vector2(x + .5f, y + .5f) + jitter * .6f, hash % 360, scale), scale, true));
                        Trees++;
                    }
                    else if (c == RoadClass.None && city.GroundAt(x, y) == CityGround.Lawn && hash % 3 == 0)
                    {
                        // 뒷마당 나무(2026-12-14 캡처 뒤) — 주택가 블록 안쪽 잔디가 빈 공원처럼 보였다. 셋 중 하나 꼴 · 칸 안에서 조금 비켜(건물 칸을 안 넘게).
                        Vector2 jitter = new((hash % 11) / 11f - .5f, (hash / 11 % 11) / 11f - .5f);
                        float scale = .7f + .3f * (hash % 83) / 83f;
                        props.Add((street, Place(new Vector2(x + .5f, y + .5f) + jitter * .4f, hash % 360, scale), scale, true));
                        Trees++;
                    }
                }
        }

        private void DrawProps(Camera camera, int layer, Matrix4x4 toWorld)
        {
            if (props.Count == 0) return;
            propBatcher.Clear();
            Vector3 eye = camera.transform.position;
            float fov = camera.fieldOfView, screen = camera.pixelHeight;
            foreach (var (model, local, scale, tree) in props)
            {
                Matrix4x4 placement = toWorld * local;
                Vector3 baseAt = placement.MultiplyPoint3x4(Vector3.zero);
                int lod = MeshyLibrary.LodFor(model, MeshyLibrary.ProjectedPixels(eye, fov, screen, baseAt + Vector3.up * model.sizeMeters.y * scale * .5f,
                    model.sizeMeters.magnitude * scale));
                if (tree && lod > 0) placement = MeshyBatcher.BillboardPlacement(baseAt, camera, scale);
                propBatcher.Add(model, lod, placement);
            }
            DrawCalls += propBatcher.Flush(layer);
        }

        private static Material Lit(string name, Color color, bool glow = false)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            var m = new Material(shader) { name = "City " + name, enableInstancing = true };
            m.SetColor("_BaseColor", color);
            m.SetFloat("_Smoothness", .15f);
            if (glow)
            {
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                m.SetColor("_EmissionColor", color * 2.5f);
            }
            return m;
        }

        /// <summary>
        /// 칸 중심 목록 → 그릴 곡선(2026-12-14 캡처 뒤 고침). ① 꺾이는 칸 중심(앞 방향과 뒤 방향이 다른 칸)을 뺀다 — 한 칸 비켜 가는 계단 ·
        /// ㄱ자 모서리가 대각선이 되어 굽음이 완만해진다(교차로 칸 <paramref name="keep"/>는 남긴다). 그대로 두면 다듬은 굽음의 반지름이 도로 반폭보다
        /// 작아져 안쪽에서 아스팔트 조각이 부채처럼 튀어나왔다. ② 두 번 다듬는다(Chaikin — 자르는 길이는 0.45칸까지라 곡선이 도로 칸을 안 벗어난다).
        /// 닫힌 줄이면 고리로. 끝점은 그대로.
        /// </summary>
        public static List<Vector2> Smooth(IReadOnlyList<Vector2Int> cells, bool loop, ICollection<Vector2Int> keep = null)
        {
            int count = cells.Count;
            var points = new List<Vector2>(count);
            for (int i = 0; i < count; i++)
            {
                bool end = !loop && (i == 0 || i == count - 1);
                if (!end && count >= 3)
                {
                    Vector2Int before = cells[(i - 1 + count) % count], here = cells[i], after = cells[(i + 1) % count];
                    bool corner = here - before != after - here;
                    if (corner && (keep == null || !keep.Contains(here))) continue;
                }
                points.Add(new Vector2(cells[i].x + .5f, cells[i].y + .5f));
            }
            if (points.Count < 2) { points.Clear(); foreach (Vector2Int c in cells) points.Add(new Vector2(c.x + .5f, c.y + .5f)); }
            for (int pass = 0; pass < 2 && points.Count >= 3; pass++)
            {
                var next = new List<Vector2>(points.Count * 2);
                int n = points.Count;
                if (!loop) next.Add(points[0]);
                for (int i = 0; i < (loop ? n : n - 1); i++)
                {
                    Vector2 a = points[i], b = points[(i + 1) % n];
                    float t = Mathf.Min(.25f, .45f / Mathf.Max(1e-4f, Vector2.Distance(a, b)));
                    next.Add(Vector2.Lerp(a, b, t));
                    next.Add(Vector2.Lerp(a, b, 1f - t));
                }
                if (!loop) next.Add(points[n - 1]);
                points = next;
            }
            return points;
        }

        private void BuildLine(RoadLine line, FireGrid grid, CityLayout city, System.Func<float, float, float> surface, float cell,
                                      Builder[] parts, HashSet<Vector2Int> junction)
        {
            if (line.Cells.Count < 2) return;
            RoadClass roadClass = line.Class;
            List<Vector2> path = Smooth(line.Cells, line.Loop, junction);
            int n = path.Count;
            if (line.Loop) { path.Add(path[0]); n++; }

            // 점마다 바닥 높이 — 다리 위는 양쪽 뭍의 높이를 이은 상판 높이.
            var height = new float[n];
            var onBridge = new bool[n];
            for (int i = 0; i < n; i++)
            {
                Vector2Int c = Vector2Int.FloorToInt(path[i]);
                onBridge[i] = city.IsBridge(c.x, c.y) || city.WasWater(c.x, c.y) && grid.IsRoad(c.x, c.y);
                height[i] = surface(path[i].x, path[i].y);
            }
            for (int i = 0; i < n; i++)
            {
                if (!onBridge[i]) continue;
                int a = i, b = i;
                while (a > 0 && onBridge[a]) a--;
                while (b < n - 1 && onBridge[b]) b++;
                float ha = onBridge[a] ? height[a] : height[a], hb = onBridge[b] ? height[b] : height[b];
                float deck = Mathf.Max(ha, hb) + .6f;
                for (int k = a + 1; k < b; k++) height[k] = deck;
                i = b;
            }

            float half = AsphaltMeters(roadClass) * .5f / cell;
            bool urban = roadClass != RoadClass.Rural;
            float sidewalkOuter = .5f;   // 칸 가장자리까지
            float distance = 0f;
            for (int i = 0; i < n - 1; i++)
            {
                Vector2 a = path[i], b = path[i + 1];
                Vector2 dir = b - a;
                float length = dir.magnitude;
                if (length < 1e-4f) continue;
                dir /= length;
                Vector2 left = new(-dir.y, dir.x);
                float ha = height[i], hb = height[i + 1];
                Vector2Int midCell = Vector2Int.FloorToInt((a + b) * .5f);
                bool atJunction = junction.Contains(midCell);
                bool bridge = onBridge[i] || onBridge[i + 1];

                Vector3 W(Vector2 p, float h, float lift) => new(p.x * cell, h + lift, p.y * cell);

                // 아스팔트
                parts[(int)Part.Asphalt].Quad(W(a - left * half, ha, AsphaltLift), W(b - left * half, hb, AsphaltLift),
                    W(b + left * half, hb, AsphaltLift), W(a + left * half, ha, AsphaltLift), Vector3.up);

                // 연석 · 보도(도시 도로 · 교차로가 아닌 곳). 보도 바깥 끝은 칸 가장자리(줄이 칸 축에 나란할 때).
                if (urban && !atJunction)
                    foreach (int side in new[] { 1, -1 })
                    {
                        Vector2 inner = left * (side * half), curbOut = left * (side * (half + CurbMeters / cell)), outer = left * (side * sidewalkOuter);
                        Builder curb = parts[(int)Part.Curb], walk = parts[(int)Part.Sidewalk];
                        curb.Quad(W(a + inner, ha, AsphaltLift), W(b + inner, hb, AsphaltLift), W(b + inner, hb, CurbHeight), W(a + inner, ha, CurbHeight),
                            new Vector3(-left.x * side, 0f, -left.y * side));
                        curb.Quad(W(a + inner, ha, CurbHeight), W(b + inner, hb, CurbHeight), W(b + curbOut, hb, CurbHeight), W(a + curbOut, ha, CurbHeight), Vector3.up);
                        walk.Quad(W(a + curbOut, ha, CurbHeight - .02f), W(b + curbOut, hb, CurbHeight - .02f), W(b + outer, hb, CurbHeight - .02f),
                            W(a + outer, ha, CurbHeight - .02f), Vector3.up);
                    }

                // 다리 — 상판 아래 콘크리트 · 난간 · 교각.
                if (bridge)
                {
                    float deckHalf = urban ? sidewalkOuter : half + .1f;
                    Builder concrete = parts[(int)Part.Concrete];
                    concrete.Quad(W(a - left * deckHalf, ha, 0f), W(b - left * deckHalf, hb, 0f), W(b - left * deckHalf, hb, -DeckThickness),
                        W(a - left * deckHalf, ha, -DeckThickness), new Vector3(-left.x, 0f, -left.y));
                    concrete.Quad(W(a + left * deckHalf, ha, 0f), W(b + left * deckHalf, hb, 0f), W(b + left * deckHalf, hb, -DeckThickness),
                        W(a + left * deckHalf, ha, -DeckThickness), new Vector3(left.x, 0f, left.y));
                    concrete.Quad(W(a - left * deckHalf, ha, -DeckThickness), W(b - left * deckHalf, hb, -DeckThickness), W(b + left * deckHalf, hb, -DeckThickness),
                        W(a + left * deckHalf, ha, -DeckThickness), Vector3.down);
                    if (!urban)
                    {
                        // 산지 다리는 보도가 없으니 상판 윗면을 아스팔트 밖까지.
                        concrete.Quad(W(a - left * deckHalf, ha, AsphaltLift - .02f), W(b - left * deckHalf, hb, AsphaltLift - .02f),
                            W(b + left * deckHalf, hb, AsphaltLift - .02f), W(a + left * deckHalf, ha, AsphaltLift - .02f), Vector3.up);
                    }
                    foreach (int side in new[] { 1, -1 })
                    {
                        Vector2 edge = left * (side * (deckHalf - .03f));
                        Vector2 mid = (a + b) * .5f + edge;
                        float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                        parts[(int)Part.Railing].Box(new Vector3(mid.x * cell, (ha + hb) * .5f + CurbHeight + RailHeight * .5f, mid.y * cell),
                            new Vector3(.2f, RailHeight, length * cell), yaw);
                    }
                    BridgeDeckCount++;
                    float before = distance, after = distance + length;
                    if (Mathf.Floor(after / PierEveryCells) > Mathf.Floor(before / PierEveryCells) && onBridge[i] && onBridge[i + 1])
                    {
                        Vector2 at = (a + b) * .5f;
                        float top = (ha + hb) * .5f - DeckThickness;
                        float bottom = surface(at.x, at.y) - 2f;
                        float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                        foreach (int side in new[] { 1, -1 })
                        {
                            Vector2 p = at + left * (side * deckHalf * .6f);
                            float tall = Mathf.Max(.5f, top - bottom);
                            parts[(int)Part.Concrete].Box(new Vector3(p.x * cell, bottom + tall * .5f, p.y * cell), new Vector3(1.2f, tall, 1.2f), yaw);
                        }
                    }
                }

                // 차선 — 교차로 칸에서는 안 긋는다.
                if (!atJunction)
                    AddMarkings(parts, roadClass, a, b, left, ha, hb, distance, length, cell);
                distance += length;
            }
        }

        private static void AddMarkings(Builder[] parts, RoadClass roadClass, Vector2 a, Vector2 b, Vector2 left, float ha, float hb,
                                        float startCells, float lengthCells, float cell)
        {
            float w = LineWidth / cell * .5f;
            Vector3 W(Vector2 p, float h) => new(p.x * cell, h + MarkLift, p.y * cell);
            void Solid(Builder builder, float offsetMeters)
            {
                Vector2 o = left * (offsetMeters / cell);
                builder.Quad(W(a + o - left * w, ha), W(b + o - left * w, hb), W(b + o + left * w, hb), W(a + o + left * w, ha), Vector3.up);
            }
            void Dashed(Builder builder, float offsetMeters)
            {
                // 점선 — 길을 따라 잰 거리(m)로 칠한 구간만.
                float period = DashOn + DashOff;
                float s0 = startCells * cell, s1 = (startCells + lengthCells) * cell;
                for (float s = Mathf.Floor(s0 / period) * period; s < s1; s += period)
                {
                    float from = Mathf.Max(s, s0), to = Mathf.Min(s + DashOn, s1);
                    if (to <= from) continue;
                    float t0 = (from - s0) / (s1 - s0), t1 = (to - s0) / (s1 - s0);
                    Vector2 p0 = Vector2.Lerp(a, b, t0), p1 = Vector2.Lerp(a, b, t1);
                    Vector2 o = left * (offsetMeters / cell);
                    float h0 = Mathf.Lerp(ha, hb, t0), h1 = Mathf.Lerp(ha, hb, t1);
                    builder.Quad(W(p0 + o - left * w, h0), W(p1 + o - left * w, h1), W(p1 + o + left * w, h1), W(p0 + o + left * w, h0), Vector3.up);
                }
            }
            Builder white = parts[(int)Part.White], yellow = parts[(int)Part.Yellow];
            float edge = AsphaltMeters(roadClass) * .5f - .45f;
            switch (roadClass)
            {
                case RoadClass.Arterial:
                    Solid(yellow, .15f); Solid(yellow, -.15f);           // 노란 겹중앙선
                    Dashed(white, 3.5f); Dashed(white, -3.5f);           // 차로 경계 흰 점선
                    Solid(white, edge); Solid(white, -edge);
                    break;
                case RoadClass.Collector:
                    Solid(yellow, 0f);
                    Solid(white, edge); Solid(white, -edge);
                    break;
                case RoadClass.Rural:
                    Dashed(yellow, 0f);
                    Solid(white, edge); Solid(white, -edge);
                    break;
                // 골목 — 선 없음.
            }
        }

        /// <summary>교차로 칸 — 바닥 아스팔트를 칸 전체로 메우고, 신호 교차로면 진입로마다 횡단보도 · 정지선 · 신호등.</summary>
        private void BuildJunction(Intersection intersection, FireGrid grid, CityLayout city, System.Func<float, float, float> surface, float cell,
                                   Builder[] parts)
        {
            Vector2Int c = intersection.Cell;
            Vector2 center = new(c.x + .5f, c.y + .5f);
            float h = surface(center.x, center.y);
            RoadClass widest = city.RoadClassAt(c.x, c.y);
            float half = AsphaltMeters(widest) * .5f / cell;
            foreach (Vector2Int d in Four)
                if (city.RoadClassAt(c.x + d.x, c.y + d.y) is var arm and not RoadClass.None)
                    half = Mathf.Max(half, AsphaltMeters(arm) * .5f / cell);
            Vector3 W(Vector2 p, float lift) => new(p.x * cell, h + lift, p.y * cell);
            parts[(int)Part.Asphalt].Quad(W(center + new Vector2(-half, -half), AsphaltLift + .005f), W(center + new Vector2(half, -half), AsphaltLift + .005f),
                W(center + new Vector2(half, half), AsphaltLift + .005f), W(center + new Vector2(-half, half), AsphaltLift + .005f), Vector3.up);
            if (!intersection.Signal) return;

            for (int k = 0; k < 4; k++)
            {
                if ((intersection.Arms & (1 << k)) == 0) continue;
                Vector2Int d = Four[k];
                RoadClass approachClass = city.RoadClassAt(c.x + d.x, c.y + d.y);
                if (approachClass == RoadClass.None) continue;
                Vector2 along = new(d.x, d.y);            // 교차로에서 진입로 쪽
                Vector2 across = new(-d.y, d.x);
                float roadHalf = AsphaltMeters(approachClass) * .5f / cell;
                // 횡단보도 — 진입로 칸, 교차로 가장자리에서 시작해 깊이 4m. 줄무늬(폭 0.5m · 사이 0.5m)는 길 방향.
                float s0 = CrosswalkStartCells, s1 = CrosswalkStartCells + CrosswalkDepthCells;
                float stripe = .5f / cell;
                for (float t = -roadHalf + stripe * .5f; t + stripe <= roadHalf; t += stripe * 2f)
                {
                    Vector2 p0 = center + along * s0 + across * t, p1 = center + along * s1 + across * t;
                    parts[(int)Part.White].Quad(W(p0, MarkLift), W(p1, MarkLift), W(p1 + across * stripe, MarkLift), W(p0 + across * stripe, MarkLift), Vector3.up);
                }
                CrosswalkCount++;
                // 정지선 — 들어오는 쪽 차로(우측통행: 교차로로 오는 차의 오른쪽 = across 반대가 아니라 진입 방향 기준 오른쪽) 반쪽만.
                Vector2 inbound = -along;                       // 교차로로 오는 차의 진행 방향
                Vector2 right = new(inbound.y, -inbound.x);
                float lineHalf = .2f / cell;
                Vector2 q0 = center + along * StopLineCells, q1 = q0 + right * roadHalf;
                parts[(int)Part.White].Quad(W(q0 - along * lineHalf, MarkLift), W(q1 - along * lineHalf, MarkLift), W(q1 + along * lineHalf, MarkLift),
                    W(q0 + along * lineHalf, MarkLift), Vector3.up);
                StopLineCount++;
                // 신호등 — 진입로 오른쪽 모퉁이 보도에 기둥, 차로 위로 팔, 팔 끝에 머리(교차로 건너편이 아니라 정지선 앞에서 보이게 가까운 쪽).
                Vector2 corner = center + along * (CrosswalkStartCells + CrosswalkDepthCells + .04f) + right * (roadHalf + .12f);
                float yaw = Mathf.Atan2(inbound.x, inbound.y) * Mathf.Rad2Deg;   // 머리는 오는 차를 본다 = -inbound
                Vector3 baseAt = W(corner, CurbHeight);
                parts[(int)Part.Pole].Box(baseAt + Vector3.up * 3f, new Vector3(.25f, 6f, .25f), yaw);
                float arm = Mathf.Min(roadHalf * cell * .75f, 6f);
                Vector3 armCenter = baseAt + Vector3.up * 5.8f + new Vector3(-right.x, 0f, -right.y) * (arm * .5f);
                parts[(int)Part.Pole].Box(armCenter, new Vector3(arm, .18f, .18f), Mathf.Atan2(right.x, right.y) * Mathf.Rad2Deg - 90f);
                Vector3 headAt = baseAt + Vector3.up * 5.2f + new Vector3(-right.x, 0f, -right.y) * arm;
                parts[(int)Part.Pole].Box(headAt, new Vector3(.45f, 1.3f, .35f), yaw);
                // 불빛 — 머리 앞면(오는 차 쪽 = along 쪽)에 위에서부터 빨강 · 노랑 · 초록. 우측통행 관례상 가로형이지만 크기가 작아 세로로(가정).
                Vector3 face = new Vector3(along.x, 0f, along.y) * .19f;
                Quaternion look = Quaternion.LookRotation(new Vector3(-along.x, 0f, -along.y));   // 사각형 앞면(-Z)이 along 쪽을 본다
                Matrix4x4 Lamp(float dy) => Matrix4x4.TRS(headAt + face + Vector3.up * dy, look, Vector3.one * .32f);
                heads.Add(new SignalHead(c, d, Lamp(.4f), Lamp(0f), Lamp(-.4f)));
            }
        }

        /// <summary>플레이 중이면 Destroy, 에디터 배치 검사면 DestroyImmediate(Destroy는 편집 모드에서 오류를 찍는다).</summary>
        private static void Discard(UnityEngine.Object owned)
        {
            if (owned == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(owned);
            else UnityEngine.Object.DestroyImmediate(owned);
        }
    }
}
