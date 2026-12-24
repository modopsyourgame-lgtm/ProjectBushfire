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
    /// 도로는 칸 계단이 아니라 도로 줄(<see cref="RoadLine"/>)의 칸 중심을 세 번 다듬은(Chaikin) 곡선을 따라 깔고, 면은 그 곡선들의 거리장(<see cref="RoadField"/>)을 잘라 만든다(B2 · 2026-12-15) — 굽은 간선 · 순환도로가
    /// 톱니로 안 보이게. 메시는 도시가 바뀌거나 지형 과장이 바뀔 때만 다시 만든다(재질마다 메시 하나 · 매 프레임 드로우 몇 번).
    /// 신호등 불빛만 매 프레임 상태(<see cref="CityTraffic.LightFor"/>)에 맞춰 그린다.
    /// </summary>
    public sealed partial class CityStreets
    {
        // 폭(m · 임시) — 칸 20m 안에 차로 + 보도. 간선 4차로 · 보조 2차로 · 골목 2차로 · 산지 2차로(보도 없음). 2026-12-17: 소방차(Meshy 모델 폭 3.68m · 길이 9m)가 실제 크기(1.0배)로 차로 안에 들게 차로 폭을 4 ~ 4.5m로 넓혔다(간선 14 → 16 · 보조 8 → 9 · 골목 5.5 → 8 · 산지 7 → 8m).
        /// <summary>도로 칸 h의 소화전 모델이 서는 점(격자 칸 좌표) — 모델 배치와 급수 호스가 같이 쓴다. side = 도로가 아닌 이웃 방향.</summary>
        public static Vector2 HydrantPosition(CityLayout city, Vector2Int h, float cell, out Vector2Int side)
        {
            side = Vector2Int.zero;
            foreach (Vector2Int d in Four)
                if (city.RoadClassAt(h.x + d.x, h.y + d.y) == RoadClass.None) { side = d; break; }
            // v8 — 보도 띠(3m) 바깥 가장자리 안쪽 0.6m(띠 위). 옛 판은 칸 가장자리 쪽(.44칸).
            RoadClass hydrantRoad = city.RoadClassAt(h.x, h.y);
            float away = city.SidewalkMeters > 0f
                ? (AsphaltMeters(hydrantRoad) * .5f + CurbMeters + Mathf.Max(RoadGeometry.SidewalkBandMeters(hydrantRoad, city.SidewalkMeters) - .6f, .5f)) / cell : .44f;
            return new Vector2(h.x + .5f, h.y + .5f) + (Vector2)side * away;
        }

        public static float AsphaltMeters(RoadClass c) => RoadGeometry.AsphaltMeters(c);   // 값의 주인은 시뮬(2026-12-19 · 생성기 v7 보행로가 같은 보도를 잰다)
        /// <summary>차로 하나의 폭(m) — 아스팔트 폭 ÷ 차로 수(간선 4 · 보조 2 · 골목 2 · 산지 2). 지상 장비가 차선 안에 드는지 보는 기준(2026-12-17).</summary>
        public static float LaneWidthMeters(RoadClass c) => c switch
        {
            RoadClass.Arterial => AsphaltMeters(c) / 4f, RoadClass.Collector or RoadClass.Alley or RoadClass.Rural => AsphaltMeters(c) / 2f, _ => 0f,
        };
        /// <summary>차로 한 줄의 중심이 도로 가운데서 떨어진 거리(m) — 소방차 · 일반 차가 달리는 차로(오른쪽 바깥 차로).</summary>
        public static float RightLaneMeters(RoadClass c) => c switch
        {
            RoadClass.Arterial => 6f, RoadClass.Collector => 2.25f, RoadClass.Alley => 2f, RoadClass.Rural => 2f, _ => 0f,
        };
        public const float CurbMeters = RoadGeometry.CurbMeters, CurbHeight = .18f, AsphaltLift = .12f, MarkLift = .16f;
        /// <summary>생성기 v7 보행로 높이(m · 땅 위 · 보도 0.16 바로 아래 — 보도 끝에서 보도가 덮는다) = 돌출 건물 문 바닥 높이(2026-12-19 2차).</summary>
        public const float WalkwayLift = .14f;
        /// <summary>진입로가 보도 띠를 건너는 자리(보도 색 낮춘 경사)를 차도 아스팔트 위로 띄우는 높이(m · 겹침 방지).</summary>
        public const float ApronLift = .01f;
        /// <summary>도시 나무(가로수 · 공원 · 뒷마당 · 지형 좌표 m) — 입구 감사가 「문 앞 3m 가림」을 잰다.</summary>
        public IEnumerable<Vector3> TreePositions
        {
            get
            {
                foreach (var pair in treeSpots)
                    foreach (Matrix4x4 m in pair.Value) yield return m.GetColumn(3);
            }
        }
        /// <summary>
        /// 횡단보도 · 정지선(교차로 칸 가운데에서 진입로 쪽으로 잰 칸). 횡단보도 가운데가 보도 선(가운데에서 <see cref="CityTraffic.SidewalkOffsetCells"/>)과
        /// 같아 보행자가 그 위로 건넌다. 정지선은 횡단보도 바로 뒤.
        /// </summary>
        public const float CrosswalkStartCells = .33f, CrosswalkDepthCells = .18f, StopLineCells = .56f;
        private const float DashOn = 3f, DashOff = 5f, LineWidth = .15f;
        private const float DeckThickness = 1.2f, RailHeight = 1.1f, PierEveryCells = 1.5f;

        private enum Part { Asphalt, White, Yellow, Sidewalk, Curb, Concrete, Railing, Pole, Driveway, Apron, Gravel, RailBed, RailSleeper, RailSteel, RailRed, RailFar, RailSlab, StationRoof, RailRoadSteel, RailGroove, RailFarLine, TunnelDark, Count }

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
        private readonly List<(MeshyModel model, Matrix4x4 local, float scale)> props = new();
        private readonly MeshyBatcher propBatcher = new();
        /// <summary>가로수 · 공원 · 뒷마당 나무 — 숲과 같은 나무 모델(B2). 종류별 자리.</summary>
        private readonly Dictionary<int, List<Matrix4x4>> treeSpots = new();
        private readonly Dictionary<int, Matrix4x4[]> treeWorld = new();
        private readonly TreeSplit treeSplit = new();
        private Matrix4x4 treeWorldFor;
        private MaterialPropertyBlock treeSnow;   // 생성자에서 못 만든다(Unity 규칙) — 처음 쓸 때 만든다.
        private Color treeSnowColor = new(1f, 1f, 1f, 0f);
        internal bool TreesHidden { get; set; }
        /// <summary>가로수가 그림자를 드리우는가(그래픽 품질).</summary>
        public bool TreeShadows { get; set; } = true;

        /// <summary>가로수 · 공원 나무 수관의 눈(겨울).</summary>
        public void SetWinterCanopy(float amount, Color snowColor)
        {
            snowColor.a = Mathf.Clamp01(amount);
            treeSnowColor = snowColor;
        }
        public int TreeModelInstances => treeSplit.Near;
        public int TreeImpostorInstances => treeSplit.Far;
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

        private RoadField field;
        /// <summary>도로 거리장(풀 · 나무 · 검사가 읽는다). 안 만들었으면 null.</summary>
        public RoadField Field => field;

        /// <summary>검사용 — 부위 메시(Asphalt · White · Yellow · Sidewalk · Curb · Concrete · Railing · Pole). 없으면 null.</summary>
        public Mesh PartMesh(string part) => System.Enum.TryParse(part, out Part which) ? meshes[(int)which] : null;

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
            field = null;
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
            bool railDetail = RailDetailVisible(camera, toWorld);
            for (int i = 0; i < meshes.Length; i++)
            {
                if (meshes[i] == null || meshes[i].vertexCount == 0) continue;
                // 철길 — 가까우면 침목 · 레일 · 건널목 콘크리트 판, 멀면 어두운 띠와 밝은 두 줄(길 위까지 — 보통 확대에서도 1px 선으로 흩어지지 않게).
                if ((Part)i is Part.RailSleeper or Part.RailSteel or Part.RailSlab or Part.RailRoadSteel or Part.RailGroove && !railDetail) continue;
                if ((Part)i is Part.RailFar or Part.RailFarLine && railDetail) continue;
                var parameters = new RenderParams(materials[i])
                {
                    layer = layer,
                    receiveShadows = true,
                    shadowCastingMode = (Part)i is Part.Pole or Part.Railing or Part.Concrete or Part.RailRed or Part.StationRoof ? ShadowCastingMode.On : ShadowCastingMode.Off,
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

            /// <summary>위를 보는 삼각형(넓이가 없는 것은 버린다).</summary>
            public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            {
                Vector3 face = Vector3.Cross(b - a, c - a);
                if (face.sqrMagnitude < 1e-6f) return;
                int i = Vertices.Count;
                Vertices.Add(a); Vertices.Add(b); Vertices.Add(c);
                for (int k = 0; k < 3; k++) Normals.Add(normal);
                if (Vector3.Dot(face, normal) >= 0f) { Triangles.Add(i); Triangles.Add(i + 1); Triangles.Add(i + 2); }
                else { Triangles.Add(i); Triangles.Add(i + 2); Triangles.Add(i + 1); }
            }

            /// <summary>상자(가운데 · 크기 · y축 회전) — 위 · 네 옆면(바닥은 안 그린다).</summary>
            public void Box(Vector3 center, Vector3 size, float yawDegrees) => Box(center, size, Quaternion.Euler(0f, yawDegrees, 0f));

            /// <summary>아무 방향으로 돌린 상자 — 윗면 · 네 옆면(건널목 표지판 · 차단봉).</summary>
            public void Box(Vector3 center, Vector3 size, Quaternion q)
            {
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

        /// <summary>
        /// 도로 줄 → 부드럽게 편 길(2026-12-19 · 입구 · 출입구가 같은 도로 거리장을 쓰려고 꺼냈다). lines에는 길이 2 이상인 줄만 같은 차례로 담는다.
        /// </summary>
        public static List<RoadField.Path> BuildPaths(CityLayout city, List<RoadLine> lines) => BuildPaths(city, lines, out _);

        public static List<RoadField.Path> BuildPaths(CityLayout city, List<RoadLine> lines, out HashSet<Vector2Int> junction) =>
            RoadGeometry.BuildPaths(city, lines, out junction);

        /// <summary>도시의 도로 거리장(그리기 · 입구 · 출입구 · 보행로가 같이 쓴다 · 도시마다 한 번) — 주인은 <see cref="RoadGeometry.FieldOf"/>.</summary>
        public static RoadField SharedField(CityLayout city, float cell) => RoadGeometry.FieldOf(city, cell);

        private void Build(FireGrid grid, SimConfig config, CityLayout city, System.Func<float, float, float> surface)
        {
            float cell = config.CellSizeMeters;
            var parts = new Builder[(int)Part.Count];
            for (int i = 0; i < parts.Length; i++) parts[i] = new Builder();
            CrosswalkCount = StopLineCount = BridgeDeckCount = 0;

            var lines = new List<RoadLine>();
            var paths = BuildPaths(city, lines, out HashSet<Vector2Int> junction);
            CityEntrances.EnsureRamps(grid, config);
            curbCuts.Clear();
            CrosswalkAreas.Clear();
            streetRamps = city.SidewalkMeters > 0f;
            rampFillet = streetRamps ? config.ParkingRampFilletMeters : 0f;
            rampBoxes.Clear();
            rampBoxesInCell.Clear();
            foreach (ParkingRamp r in CityEntrances.AllRamps(city))
            {
                curbCuts.Add(new CurbCut(r, cell, rampFillet));   // v8은 둥근 모서리만큼 넓은 입에서 흰 가장자리선을 끊는다
                if (!streetRamps) continue;
                var box = new RampBox(r, cell, rampFillet);
                for (int y = Mathf.Max(0, Mathf.FloorToInt(box.Min.y)); y <= Mathf.Min(grid.Height - 1, Mathf.FloorToInt(box.Max.y)); y++)
                    for (int x = Mathf.Max(0, Mathf.FloorToInt(box.Min.x)); x <= Mathf.Min(grid.Width - 1, Mathf.FloorToInt(box.Max.x)); x++)
                    {
                        if (!rampBoxesInCell.TryGetValue(y * grid.Width + x, out List<int> list)) rampBoxesInCell[y * grid.Width + x] = list = new List<int>();
                        list.Add(rampBoxes.Count);
                    }
                rampBoxes.Add(box);
            }
            field = new RoadField(paths, cell, grid.Width, grid.Height, city.SidewalkMeters);
            signalCells.Clear();
            foreach (Intersection i in city.Intersections)
                if (i.Signal) signalCells.Add(i.Cell);
            float[] lift = BridgeLifts(grid, city, surface);
            float Height(Vector2 p) => surface(p.x, p.y) + BridgeLiftAt(lift, grid.Width, grid.Height, p);

            BuildSurfaces(grid, cell, parts, lift, Height);
            for (int i = 0; i < paths.Count; i++)
            {
                BuildMarkings(paths[i], i, Height, cell, parts);
                BuildBridge(paths[i], city, grid, surface, Height, cell, parts);
            }
            foreach (Intersection i in city.Intersections)
                BuildCrossing(i, lines, paths, city, Height, cell, parts);
            if (city.GeneratorVersion >= 7) BuildWalkways(grid, config, city, surface, cell, parts);
            else BuildDriveways(city, surface, cell, parts, junction);
            BuildRail(city, config, paths, Height, cell, parts);
            if (city.RailTracks.Count > 0) railSurface = surface;
            BuildProps(grid, city, surface, cell, junction);

            string[] names = { "Asphalt", "White", "Yellow", "Sidewalk", "Curb", "Concrete", "Railing", "Pole", "Driveway", "Apron",
                               "Rail Gravel", "Rail Bed", "Rail Sleeper", "Rail Steel", "Rail Red", "Rail Far", "Rail Slab", "Station Roof", "Rail Road Steel", "Rail Groove", "Rail Far Line", "Rail Tunnel Dark" };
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
            materials[(int)Part.Gravel] = Lit("Rail Gravel", palette.CityRailGravelColor);
            materials[(int)Part.RailBed] = Lit("Rail Bed", palette.CityRailBedColor);
            materials[(int)Part.RailSleeper] = Lit("Rail Sleeper", palette.CityRailSleeperColor);
            materials[(int)Part.RailSteel] = Lit("Rail Steel", palette.CityRailSteelColor);
            materials[(int)Part.RailRed] = Lit("Rail Red", palette.CityRailRedColor);
            materials[(int)Part.RailFar] = Lit("Rail Far Band", palette.CityRailBedColor);
            materials[(int)Part.RailSlab] = Lit("Rail Crossing Slab", palette.CityRailSlabColor);
            materials[(int)Part.StationRoof] = Lit("Station Roof", palette.CityStationRoofColor);
            materials[(int)Part.RailRoadSteel] = Lit("Rail Road Steel", palette.CityRailSteelColor);
            materials[(int)Part.RailGroove] = Lit("Rail Groove", palette.CityRailBedColor);
            materials[(int)Part.RailFarLine] = Lit("Rail Far Line", palette.CityRailSteelColor);
            materials[(int)Part.TunnelDark] = Lit("Rail Tunnel Dark", palette.CityRailTunnelColor);
            // 주차장 진입로(v8) — 몸통은 주차장 판과 같은 색(판과 이음매가 안 보이게), 보도 띠를 건너는 자리는 보도 색 낮춘 경사.
            materials[(int)Part.Driveway] = Lit("Driveway", palette.CityGroundParkingColor);
            materials[(int)Part.Apron] = Lit("Driveway Apron", palette.CitySidewalkColor);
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

        /// <summary>가로수 · 유칼립투스의 실제 키(m) — Meshy manifest real_size와 같다.</summary>
        private const float StreetTreeMeters = 8f, GumTreeMeters = 20f;

        /// <summary>
        /// 본부 건물(station_hq · 본부 대지 2×2 · 남쪽 도로를 본다) · 소화전(fire_hydrant · 도로 칸 가장자리 보도 · 표시 1.5배) ·
        /// 가로수(street_tree · 간선 · 보조도로 칸 넷 중 하나 꼴 · 보도 한쪽) · 공원 나무(공원 칸 둘 중 하나 꼴 · 가로수와 유칼립투스 반반) ·
        /// 뒷마당 나무(잔디 칸 셋 중 하나 꼴).
        /// </summary>
        /// <summary>집 앞 짧은 진입로 수(도시 다듬기 2026-12-16 · 검사가 읽는다).</summary>
        public int Driveways { get; private set; }

        /// <summary>
        /// 잔디 마당 집(주택 · 목조 · 2층 · 연립 · 빌라)마다 도로에서 집 앞까지 짧은 진입로(폭 3.5m · 길이 5m — 칸 가장자리에서 집 쪽으로)를 보도와 같은 포장으로 깐다.
        /// 집이 칸 안에서 보도에서 더 떨어져 있으면 진입로가 집 밑으로 들어가는 만큼은 집이 덮는다.
        /// </summary>
        private void BuildDriveways(CityLayout city, System.Func<float, float, float> surface, float cell, Builder[] parts, HashSet<Vector2Int> junction)
        {
            Driveways = 0;
            float half = 1.75f / cell;
            foreach (BuildingPlan plan in city.Buildings)
            {
                if (plan.Type is not (BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse or BuildingType.Villa)) continue;
                if (city.GroundAt(plan.Footprint.x, plan.Footprint.y) != CityGround.Lawn) continue;
                if (plan.Slot == 2 || plan.IsMultiPart) continue;   // 한 칸 두 채의 뒷집 · 큰 건물은 진입로를 안 그린다(앞집 하나 · 외곽선이 길에 맞닿는다)
                Vector2 centre = plan.Footprint.center, forward = new(plan.Facing.x, plan.Facing.y), across = new(-forward.y, forward.x);
                // 대지 깊이(칸) — 생성기 v3의 주택은 1×2칸이라 집이 대지 가운데에 서고, 진입로는 길가 가장자리에서 집 앞까지 이어진다(깊이 1칸이면 옛 5m 그대로).
                float lotDepth = plan.Facing.x != 0 ? plan.Footprint.width : plan.Footprint.height;
                float depth = Mathf.Max(5f, lotDepth * cell * .5f - 5f) / cell;
                Vector2 edge = centre + forward * (lotDepth * .5f);
                // 생성기 v6이 채우거나 옮긴 집이 교차로 칸(또는 그 옆) 앞이면 진입로를 안 그린다 — 교차로 모퉁이의 둥근 아스팔트가 칸 경계를 넘어와 진입로와 겹친다(2026-12-18 · 검사 v2look_roads).
                if (plan.Origin != BuildingOrigin.Osm)
                {
                    Vector2Int road = Vector2Int.FloorToInt(edge + forward * .5f), side = new(Mathf.RoundToInt(across.x), Mathf.RoundToInt(across.y));
                    if (junction.Contains(road) || junction.Contains(road + side) || junction.Contains(road - side)) continue;
                }
                Vector3 W(Vector2 p) => new(p.x * cell, surface(p.x, p.y) + .07f, p.y * cell);
                parts[(int)Part.Sidewalk].Quad(W(edge + across * half), W(edge - across * half), W(edge - across * half - forward * depth), W(edge + across * half - forward * depth), Vector3.up);
                Driveways++;
            }
        }

        /// <summary>
        /// 생성기 v7(2026-12-19 · 「길 있음」 새 정의) — 그려지는 건물마다 현관(모델 정면 가운데 · 돌출 건물 유리문)에서 보도까지 곧은 보행로를 보도와 같은 포장으로 깐다
        /// (<see cref="CityWalkways"/> · 옛 집 앞 짧은 보행로와 같은 높이 · 폭은 <c>cityWalkwayWidthMeters</c>). 끝 변은 보도 밑으로 조금 들어간다(보도가 덮는다).
        /// 셔터문은 돌출 건물의 콘크리트 진입판이 보행로다.
        /// </summary>
        private void BuildWalkways(FireGrid grid, SimConfig config, CityLayout city, System.Func<float, float, float> surface, float cell, Builder[] parts)
        {
            Driveways = 0;
            foreach (WalkwayInfo w in CityWalkways.Drawn(grid, config, (x, y) => surface(x, y)))
            {
                Vector2 forward = w.Normal, across = new(-forward.y, forward.x);
                float half = w.HalfWidthMeters / cell, len = (w.LengthMeters + .3f) / cell;
                Vector2 a = w.Door;
                Vector3 W(Vector2 p) => new(p.x * cell, surface(p.x, p.y) + WalkwayLift, p.y * cell);
                parts[(int)Part.Sidewalk].Quad(W(a + across * half), W(a + across * half + forward * len), W(a - across * half + forward * len), W(a - across * half), Vector3.up);
                Driveways++;
            }
        }

        private void BuildProps(FireGrid grid, CityLayout city, System.Func<float, float, float> surface, float cell, HashSet<Vector2Int> junction)
        {
            props.Clear();
            treeSpots.Clear();
            treeWorld.Clear();
            Trees = HydrantModels = 0;
            Matrix4x4 Place(Vector2 at, float yaw, float scale) =>
                Matrix4x4.TRS(new Vector3(at.x * cell, surface(at.x, at.y), at.y * cell), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale);
            if (city.Headquarters is Vector2Int hq && city.HeadquartersLot.width > 0 && MeshyLibrary.Get("station_hq") is MeshyModel hqModel)
            {
                RectInt lot = city.HeadquartersLot;
                float fit = Mathf.Min(lot.width * cell * .95f / hqModel.sizeMeters.x, lot.height * cell * .95f / hqModel.sizeMeters.z, 1.15f);
                props.Add((hqModel, Place(lot.center, 180f, fit), fit));
            }
            if (MeshyLibrary.Get("fire_hydrant") is MeshyModel hydrant)
                foreach (Vector2Int h in city.Hydrants)
                {
                    Vector2 at = HydrantPosition(city, h, cell, out Vector2Int side);
                    if (field.Asphalt(at) < .3f) continue;   // 굽은 길이 칸 가장자리까지 오는 곳
                    props.Add((hydrant, Place(at, Mathf.Atan2(-side.x, -side.y) * Mathf.Rad2Deg, 1.5f), 1.5f));
                    HydrantModels++;
                }
            TreeModels treeModels = TreeModels.Shared;
            if (treeModels == null) return;
            int street = treeModels.IndexOf("street_tree"), gum = treeModels.IndexOf("eucalyptus_tree");
            void Plant(int species, Vector2 at, float yaw, float height)
            {
                if (CityEntrances.OnAnyRamp(city, at, cell, 1.5f)) return;   // 주차장 진입로 위에는 안 심는다(2026-12-19)
                if (CityWalkways.NearDoorFront(city, at, cell, CityEntrances.FrontMeters + 2.5f)) return;   // 입구 앞 3m + 수관(2026-12-19 2차 · 입구 가림)
                if (city.NearRail(at, cell, height * .45f) || city.OnRailPlatform(at, cell, height * .45f)) return;   // 자갈길 · 승강장 위 · 수관이 걸리는 자리(v9)
                if (!treeSpots.TryGetValue(species, out List<Matrix4x4> list)) treeSpots[species] = list = new List<Matrix4x4>();
                list.Add(Matrix4x4.TRS(new Vector3(at.x * cell, surface(at.x, at.y), at.y * cell), Quaternion.Euler(0f, yaw, 0f), Vector3.one * height));
                Trees++;
            }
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
                        Vector2 spot = new Vector2(x + .5f, y + .5f) + side * .465f;
                        if (field.Asphalt(spot) < 1f) continue;
                        Plant(street, spot, hash % 360, StreetTreeMeters * scale);
                    }
                    else if (c == RoadClass.None && city.FillAt(x, y) == CityFill.Plaza && hash % 2 == 0)
                    {
                        // 광장(생성기 v3 · 도심의 작은 빈 땅) — 포장 위에 가로수.
                        Vector2 jitter = new((hash % 9) / 9f - .5f, (hash / 9 % 9) / 9f - .5f);
                        float scale = .85f + .3f * (hash % 79) / 79f;
                        if (field.Asphalt(new Vector2(x + .5f, y + .5f) + jitter * .4f) < 2f) continue;
                        Plant(street, new Vector2(x + .5f, y + .5f) + jitter * .4f, hash % 360, StreetTreeMeters * scale);
                    }
                    else if (c == RoadClass.None && city.GroundAt(x, y) == CityGround.Park && hash % 2 == 0)
                    {
                        Vector2 jitter = new((hash % 13) / 13f - .5f, (hash / 13 % 13) / 13f - .5f);
                        int kind = hash % 4 == 0 ? gum : street;
                        float scale = (kind == gum ? .55f : .9f) + .25f * (hash % 89) / 89f;
                        if (field.Asphalt(new Vector2(x + .5f, y + .5f) + jitter * .6f) < 2f) continue;
                        Plant(kind, new Vector2(x + .5f, y + .5f) + jitter * .6f, hash % 360, (kind == gum ? GumTreeMeters : StreetTreeMeters) * scale);
                    }
                    else if (c == RoadClass.None && city.GroundAt(x, y) == CityGround.Lawn && hash % 3 == 0)
                    {
                        // 뒷마당 나무(2026-12-14 캡처 뒤) — 주택가 블록 안쪽 잔디가 빈 공원처럼 보였다. 셋 중 하나 꼴 · 칸 안에서 조금 비켜(건물 칸을 안 넘게).
                        Vector2 jitter = new((hash % 11) / 11f - .5f, (hash / 11 % 11) / 11f - .5f);
                        float scale = .7f + .3f * (hash % 83) / 83f;
                        if (field.Asphalt(new Vector2(x + .5f, y + .5f) + jitter * .4f) < 2f) continue;
                        // v7(2026-12-19) — 집 칸 · 보행로 위에는 안 심는다(뒷마당 = 대지 한 겹 안쪽의 빈 풀밭).
                        if (city.GeneratorVersion >= 7 && (grid.Buildings?.AtCell(x, y) != null || CityWalkways.OnAny(city, new Vector2(x + .5f, y + .5f) + jitter * .4f, cell, 2.5f))) continue;
                        Plant(street, new Vector2(x + .5f, y + .5f) + jitter * .4f, hash % 360, StreetTreeMeters * scale);
                    }
                }
        }

        private void DrawProps(Camera camera, int layer, Matrix4x4 toWorld)
        {
            if (!TreesHidden) DrawTrees(camera, layer, toWorld);
            if (props.Count == 0) return;
            propBatcher.Clear();
            Vector3 eye = camera.transform.position;
            float fov = camera.fieldOfView, screen = camera.pixelHeight;
            foreach (var (model, local, scale) in props)
            {
                Matrix4x4 placement = toWorld * local;
                Vector3 baseAt = placement.MultiplyPoint3x4(Vector3.zero);
                int lod = MeshyLibrary.LodFor(model, MeshyLibrary.ProjectedPixels(eye, fov, screen, baseAt + Vector3.up * model.sizeMeters.y * scale * .5f,
                    model.sizeMeters.magnitude * scale));
                propBatcher.Add(model, lod, placement);
            }
            DrawCalls += propBatcher.Flush(layer);
        }

        private void DrawTrees(Camera camera, int layer, Matrix4x4 toWorld)
        {
            TreeModels treeModels = TreeModels.Shared;
            if (treeModels == null) return;
            treeSplit.Begin(camera);
            treeSnow ??= new MaterialPropertyBlock();
            treeSnow.SetColor("_TreeCanopySnow", treeSnowColor);
            if (treeWorldFor != toWorld) treeWorld.Clear();
            treeWorldFor = toWorld;
            foreach (var pair in treeSpots)
            {
                if (!treeWorld.TryGetValue(pair.Key, out Matrix4x4[] world))
                {
                    world = new Matrix4x4[pair.Value.Count];
                    for (int i = 0; i < world.Length; i++) world[i] = toWorld * pair.Value[i];
                    treeWorld[pair.Key] = world;
                }
                TreeModels.Species species = treeModels.species[pair.Key];
                var parameters = new RenderParams(species.model)
                {
                    camera = camera, layer = layer, receiveShadows = true, matProps = treeSnow,
                    shadowCastingMode = TreeShadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off,
                    worldBounds = new Bounds(toWorld.MultiplyPoint3x4(Vector3.zero), Vector3.one * 20000f),
                };
                RenderParams card = parameters;
                card.material = species.impostor;
                card.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                DrawCalls += treeSplit.Submit(parameters, species.mesh, card, treeModels.card, world, 0, world.Length);
            }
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

        /// <summary>칸 중심 목록 → 그릴 곡선 — 주인은 <see cref="RoadGeometry.Smooth"/>(2026-12-19 시뮬로 옮김).</summary>
        public static List<Vector2> Smooth(IReadOnlyList<Vector2Int> cells, bool loop, ICollection<Vector2Int> keep = null) => RoadGeometry.Smooth(cells, loop, keep);

        // ── 도로 면(거리장 등고선) ─────────────────────────────────

        private const int SquaresPerCell = 10;          // 칸 20m → 2m 격자
        private const float FlatEpsilon = .02f;          // m — 거리가 이만큼 같으면 한 조각으로 잇는다

        /// <summary>G 격자 좌표 · D 아스팔트까지 거리(차도 ∪ 진입로 · 둥근 합집합) · O 보도 바깥 끝까지 거리 · A 차도만의 아스팔트 거리(진입로가 없는 칸은 D와 같다).</summary>
        private struct Corner { public Vector2 G; public float D, O, A; }

        /// <summary>
        /// 진입로 한 줄의 상자(생성기 v8 · 2026-12-19 3차) — 통로 끝(또는 타워 입구)에서 차도 아스팔트 안 1m까지 · 폭 7m. 도로 면이 이 상자를 차도 거리장에 <b>둥근 합집합</b>
        /// (<see cref="RoundUnion"/> · 반지름 = <c>parkingRampFilletMeters</c> 3m)으로 더해 아스팔트 · 연석 · 보도를 한 번에 자른다 — 그래서
        ///   · 도로 → 진입로 모서리가 반지름 3m로 둥글고 연석이 그 둥근 선을 따라 돌며
        ///   · 보도 띠는 진입로가 지나는 자리에서 직각으로 끊기고(그 자리 = 보도 색 낮춘 경사)
        ///   · 진입로 밑에 보도 · 연석 조각이 남거나 아스팔트가 보도 밑으로 삐져나올 수가 없다(한 점은 한 종류로만 분류된다).
        /// 옛 판(v7 이하)은 주차장 그리기가 따로 판을 깔고 여기서 사각형으로 보도 · 연석을 뺐다(<see cref="CurbCut"/>) — 사람 확인에서 조각이 남았다.
        /// </summary>
        private readonly struct RampBox
        {
            public readonly Vector2 Start, Direction, Lateral;   // m
            public readonly float Length, Half;
            public readonly Vector2 Min, Max;                    // 격자 경계 상자(둥글림 여유 포함)
            public RampBox(ParkingRamp r, float cell, float fillet)
            {
                Start = r.LegStart * cell; Direction = r.Direction; Lateral = r.Lateral;
                Length = Vector2.Dot(r.RoadPoint * cell - Start, Direction) + 1f;
                Half = r.WidthMeters * .5f;
                Vector2 a = Start, b = Start + Direction * Length, l = Lateral * Half, pad = Vector2.one * (fillet + CurbMeters + 1f);
                Min = (Vector2.Min(Vector2.Min(a - l, a + l), Vector2.Min(b - l, b + l)) - pad) / cell;
                Max = (Vector2.Max(Vector2.Max(a - l, a + l), Vector2.Max(b - l, b + l)) + pad) / cell;
            }
            /// <summary>점(m)에서 상자까지 부호 거리(안이 음수).</summary>
            public float Distance(Vector2 p)
            {
                Vector2 rel = p - Start;
                float u = Vector2.Dot(rel, Direction), dx = Mathf.Max(-u, u - Length), dy = Mathf.Abs(Vector2.Dot(rel, Lateral)) - Half;
                if (dx <= 0f && dy <= 0f) return Mathf.Max(dx, dy);
                return new Vector2(Mathf.Max(dx, 0f), Mathf.Max(dy, 0f)).magnitude;
            }
        }

        /// <summary>둥근 합집합 — 두 모양이 만나는 오목한 모서리를 반지름 r의 원호로 메운다(다른 곳의 거리는 그대로). r = 0이면 그냥 합집합.</summary>
        private static float RoundUnion(float a, float b, float r) =>
            Mathf.Max(r, Mathf.Min(a, b)) - new Vector2(Mathf.Max(r - a, 0f), Mathf.Max(r - b, 0f)).magnitude;

        private readonly List<RampBox> rampBoxes = new();
        private readonly Dictionary<int, List<int>> rampBoxesInCell = new();
        /// <summary>진입로 바닥을 도로 면이 까나(생성기 v8) — 참이면 사각형 빼기(<see cref="CurbCut"/>)는 흰 가장자리선 끊기에만 쓴다.</summary>
        private bool streetRamps;
        private float rampFillet;

        private readonly Corner[] polyIn = new Corner[12], polyOut = new Corner[12];

        /// <summary>주차장 진입로가 지나는 연석 구간(2026-12-19) — 연석을 끊고 보도 색 경사(주차장 그리기가 깐다)를 낸다. 마지막 길 시작점(격자) · 방향 · 가로 · 길 방향 구간(m) · 반폭(m).</summary>
        private readonly struct CurbCut
        {
            public readonly Vector2 Origin, Direction, Lateral;
            public readonly float From, To, HalfWidth;
            public readonly Vector2 Min, Max;   // 격자 경계 상자(빠른 거름 · 흰 가장자리선 구간까지)
            /// <summary>흰 가장자리선을 끊는 길 방향 끝(m) — 차도 가장자리 + 1m(가장자리선은 아스팔트 가장자리 0.45m 안쪽).</summary>
            public readonly float MouthTo;
            public CurbCut(ParkingRamp r, float cell, float widen = 0f)
            {
                Origin = r.LegStart; Direction = r.Direction; Lateral = r.Lateral; From = r.CutFrom; To = r.CutTo; HalfWidth = r.WidthMeters * .5f + widen;
                MouthTo = To + 1f;
                Vector2 a = Origin + Direction * (From / cell), b = Origin + Direction * (MouthTo / cell), l = Lateral * (HalfWidth / cell);
                Min = Vector2.Min(Vector2.Min(a - l, a + l), Vector2.Min(b - l, b + l));
                Max = Vector2.Max(Vector2.Max(a - l, a + l), Vector2.Max(b - l, b + l));
            }
            public float U(Vector2 g, float cell) => Vector2.Dot(g - Origin, Direction) * cell;
            public float L(Vector2 g, float cell) => Vector2.Dot(g - Origin, Lateral) * cell;
            /// <summary>진입로 입(보도 시작 ~ 차도 가장자리 + 1m × 폭) 안인가 — 흰 가장자리선을 여기서 끊는다.</summary>
            public bool InMouth(Vector2 g, float cell)
            {
                float u = U(g, cell);
                return u >= From && u <= MouthTo && Mathf.Abs(L(g, cell)) <= HalfWidth;
            }
        }

        private bool TouchesAnyCut(Vector2 lo, Vector2 hi)
        {
            foreach (CurbCut cut in curbCuts)
                if (lo.x <= cut.Max.x && hi.x >= cut.Min.x && lo.y <= cut.Max.y && hi.y >= cut.Min.y) return true;
            return false;
        }

        private bool InAnyMouth(Vector2 g, float cell)
        {
            foreach (CurbCut cut in curbCuts)
                if (g.x >= cut.Min.x && g.x <= cut.Max.x && g.y >= cut.Min.y && g.y <= cut.Max.y && cut.InMouth(g, cell)) return true;
            return false;
        }
        private readonly List<CurbCut> curbCuts = new();
        /// <summary>연석을 끊은 진입로 수 · 검사용 — 횡단보도(줄무늬 + 정지선) 면적 사각형(격자 좌표 네 모서리).</summary>
        public int CurbCuts => curbCuts.Count;
        public readonly List<Vector2[]> CrosswalkAreas = new();
        private readonly HashSet<Vector2Int> signalCells = new();
        private readonly List<Vector2> offsetPoints = new(), offsetNormals = new();

        /// <summary>
        /// 도로가 지나는 칸마다 2m 격자로 거리장을 읽어 아스팔트(d ≤ 0) · 연석(0~0.3m) · 보도(그 밖 · 칸 가장자리까지)를 잘라 낸다.
        /// 한 함수의 구간이라 조각끼리 겹치지 않고, 격자 대각선을 지형 메시와 같게 잘라 높이가 지형에 붙는다.
        /// </summary>
        private void BuildSurfaces(FireGrid grid, float cell, Builder[] parts, float[] lift, System.Func<Vector2, float> height)
        {
            const int n = SquaresPerCell;
            CityLayout city = grid.City;
            var d = new float[(n + 1) * (n + 1)];
            var o = new float[(n + 1) * (n + 1)];
            var r = new float[(n + 1) * (n + 1)];   // 차도만의 아스팔트 거리(진입로 없는 칸은 d와 같다)
            var full = new byte[n * n];   // 1 = 온통 아스팔트 · 2 = 온통 보도
            var used = new bool[n * n];
            float curb = CurbMeters;
            for (int cy = 0; cy < grid.Height; cy++)
                for (int cx = 0; cx < grid.Width; cx++)
                {
                    // 광장(v8) — 외곽선 안을 보도 면에 더한다(보도 바깥 끝 거리 o와 광장 부호 거리의 작은 쪽 · 같은 2m 격자로 잘려 보도와 이음매 없이 붙는다).
                    bool plaza = city.Plazas.Count > 0 && city.NearPlaza(cx, cy);
                    rampBoxesInCell.TryGetValue(cy * grid.Width + cx, out List<int> boxes);
                    if (!field.NearCell(cx, cy) && !plaza && boxes == null) continue;
                    bool any = false;
                    for (int j = 0; j <= n; j++)
                        for (int i = 0; i <= n; i++)
                        {
                            // 칸 경계의 점은 그 칸 쪽에서 읽는다(이웃 칸의 선분 목록으로 새지 않게).
                            field.Sample(new Vector2(cx + Mathf.Min(i / (float)n, .9999f), cy + Mathf.Min(j / (float)n, .9999f)),
                                out float a, out float b);
                            if (plaza) b = Mathf.Min(b, city.PlazaDistance(new Vector2(cx + i / (float)n, cy + j / (float)n), cell));
                            r[j * (n + 1) + i] = a;
                            if (boxes != null)
                            {
                                Vector2 pm = new Vector2(cx + i / (float)n, cy + j / (float)n) * cell;
                                foreach (int k in boxes) a = RoundUnion(a, rampBoxes[k].Distance(pm), rampFillet);
                            }
                            d[j * (n + 1) + i] = a;
                            o[j * (n + 1) + i] = b;
                            any |= a <= curb || b <= 0f;
                        }
                    if (!any) continue;
                    bool bridgeLift = HasLift(lift, grid.Width, grid.Height, cx, cy);
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                        {
                            int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, e = c + 1;
                            // 온통 아스팔트 = 차도 안, 또는 진입로 몸통이 보도 띠 밖을 지나는 칸(보도 띠 안의 진입로는 보도 색 경사라 아래 Cut이 가른다).
                            bool asphalt = r[a] <= 0f && r[b] <= 0f && r[c] <= 0f && r[e] <= 0f;
                            bool drive = !asphalt && boxes != null && d[a] <= 0f && d[b] <= 0f && d[c] <= 0f && d[e] <= 0f && o[a] > 0f && o[b] > 0f && o[c] > 0f && o[e] > 0f &&
                                         r[a] > 0f && r[b] > 0f && r[c] > 0f && r[e] > 0f;
                            bool walk = d[a] > curb && d[b] > curb && d[c] > curb && d[e] > curb && o[a] <= 0f && o[b] <= 0f && o[c] <= 0f && o[e] <= 0f;
                            if (walk && !streetRamps && curbCuts.Count > 0 && TouchesAnyCut(new Vector2(cx + i / (float)n, cy + j / (float)n), new Vector2(cx + (i + 1) / (float)n, cy + (j + 1) / (float)n))) walk = false;   // 진입로 자리 보도는 잘라 낸다
                            full[j * n + i] = asphalt ? (byte)1 : drive ? (byte)3 : walk ? (byte)2 : (byte)0;
                            used[j * n + i] = false;
                        }
                    Vector2 G(int i, int j) => new(cx + i / (float)n, cy + j / (float)n);
                    // 온통 같은 칸들은 지형 삼각형 하나 안에 드는 직사각형으로 묶는다(j ≥ i1 또는 j1 ≤ i).
                    bool OneTriangle(int i0, int j0, int i1, int j1) => !bridgeLift && (j0 >= i1 || j1 <= i0);
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                        {
                            byte kind = full[j * n + i];
                            if (kind == 0 || used[j * n + i]) continue;
                            int i1 = i + 1, j1 = j + 1;
                            while (i1 < n && full[j * n + i1] == kind && !used[j * n + i1] && OneTriangle(i, j, i1 + 1, j1)) i1++;
                            while (j1 < n)
                            {
                                bool row = OneTriangle(i, j, i1, j1 + 1);
                                for (int k = i; k < i1 && row; k++) row = full[j1 * n + k] == kind && !used[j1 * n + k];
                                if (!row) break;
                                j1++;
                            }
                            for (int y = j; y < j1; y++)
                                for (int x = i; x < i1; x++) used[y * n + x] = true;
                            Flat(parts[(int)(kind == 1 ? Part.Asphalt : kind == 3 ? Part.Driveway : Part.Sidewalk)], G(i, j), G(i1, j1),
                                kind == 2 ? CurbHeight - .02f : AsphaltLift, cell, height);
                        }
                    // 경계 칸 — 거리가 한 방향으로 같으면(곧은 길) 길게 묶어 한 번에 자른다.
                    for (int j = 0; j < n; j++)
                        for (int i = 0; i < n; i++)
                        {
                            if (full[j * n + i] != 0 || used[j * n + i]) continue;
                            int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, e = c + 1;
                            if (!(d[a] <= curb || d[b] <= curb || d[c] <= curb || d[e] <= curb ||
                                  o[a] <= 0f || o[b] <= 0f || o[c] <= 0f || o[e] <= 0f)) continue;
                            int i1 = i + 1, j1 = j + 1;
                            if (boxes == null && Same(d, o, a, b) && Same(d, o, c, e))
                                while (i1 < n && OneTriangle(i, j, i1 + 1, j1) && full[j * n + i1] == 0 && !used[j * n + i1] &&
                                       Same(d, o, a, j * (n + 1) + i1 + 1) && Same(d, o, c, (j + 1) * (n + 1) + i1 + 1)) i1++;
                            if (boxes == null && i1 == i + 1 && Same(d, o, a, c) && Same(d, o, b, e))
                                while (j1 < n && OneTriangle(i, j, i1, j1 + 1) && full[j1 * n + i] == 0 && !used[j1 * n + i] &&
                                       Same(d, o, a, (j1 + 1) * (n + 1) + i) && Same(d, o, b, (j1 + 1) * (n + 1) + i + 1)) j1++;
                            for (int y = j; y < j1; y++)
                                for (int x = i; x < i1; x++) used[y * n + x] = true;
                            var c00 = new Corner { G = G(i, j), D = d[a], O = o[a], A = r[a] };
                            var c10 = new Corner { G = G(i1, j), D = d[j * (n + 1) + i1], O = o[j * (n + 1) + i1], A = r[j * (n + 1) + i1] };
                            var c01 = new Corner { G = G(i, j1), D = d[j1 * (n + 1) + i], O = o[j1 * (n + 1) + i], A = r[j1 * (n + 1) + i] };
                            var c11 = new Corner { G = G(i1, j1), D = d[j1 * (n + 1) + i1], O = o[j1 * (n + 1) + i1], A = r[j1 * (n + 1) + i1] };
                            Cut(c00, c01, c11, cell, parts, height, boxes != null);
                            Cut(c00, c11, c10, cell, parts, height, boxes != null);
                        }
                }
        }

        private static bool Same(float[] d, float[] o, int a, int b) =>
            Mathf.Abs(d[a] - d[b]) < FlatEpsilon && (o[a] <= 0f) == (o[b] <= 0f) && (Mathf.Abs(o[a] - o[b]) < FlatEpsilon || o[a] < -1f && o[b] < -1f);

        private static void Flat(Builder builder, Vector2 min, Vector2 max, float rise, float cell, System.Func<Vector2, float> height)
        {
            Vector3 W(float x, float y) => new(x * cell, height(new Vector2(x, y)) + rise, y * cell);
            builder.Quad(W(min.x, min.y), W(min.x, max.y), W(max.x, max.y), W(max.x, min.y), Vector3.up);
        }

        /// <summary>삼각형 하나를 아스팔트 · 연석 · 보도로 자른다(값은 삼각형 안에서 1차라 경계가 정확하다).</summary>
        private void Cut(in Corner a, in Corner b, in Corner c, float cell, Builder[] parts, System.Func<Vector2, float> height, bool ramp = false)
        {
            polyIn[0] = a; polyIn[1] = b; polyIn[2] = c;
            int count = Keep(polyIn, 3, polyOut, v => v.A);               // 차도
            Emit(parts[(int)Part.Asphalt], polyOut, count, AsphaltLift, cell, height);
            if (ramp)
            {
                // 진입로 몸통 — 보도 띠 밖(주차장 쪽)은 아스팔트.
                polyIn[0] = a; polyIn[1] = b; polyIn[2] = c;
                count = Keep(polyIn, 3, polyOut, v => v.D);
                count = Keep(polyOut, count, polyIn, v => -v.O);
                count = Keep(polyIn, count, polyOut, v => -v.A);
                Emit(parts[(int)Part.Driveway], polyOut, count, AsphaltLift, cell, height);
                // 보도 띠를 건너는 자리(둥근 모서리 포함) — 보도 색 낮춘 경사(연석 없이 차도 높이로 내려온 보도).
                polyIn[0] = a; polyIn[1] = b; polyIn[2] = c;
                count = Keep(polyIn, 3, polyOut, v => v.D);
                count = Keep(polyOut, count, polyIn, v => -v.A);
                count = Keep(polyIn, count, polyOut, v => v.O);
                Emit(parts[(int)Part.Apron], polyOut, count, AsphaltLift + ApronLift, cell, height);
            }

            polyIn[0] = a; polyIn[1] = b; polyIn[2] = c;
            count = Keep(polyIn, 3, polyOut, v => -v.D);                  // d ≥ 0
            count = Keep(polyOut, count, polyIn, v => v.D - CurbMeters);  // d ≤ 0.3
            count = Keep(polyIn, count, polyOut, v => v.O);               // 보도 안
            if (curbCuts.Count == 0 || streetRamps || !TouchesCut(polyOut, count))
            {
                Emit(parts[(int)Part.Curb], polyOut, count, CurbHeight, cell, height);
                CurbFace(parts[(int)Part.Curb], polyOut, count, cell, height);
            }
            else EmitCurbMinusCuts(parts[(int)Part.Curb], polyOut, count, cell, height);

            polyIn[0] = a; polyIn[1] = b; polyIn[2] = c;
            count = Keep(polyIn, 3, polyOut, v => CurbMeters - v.D);      // d ≥ 0.3
            count = Keep(polyOut, count, polyIn, v => v.O);
            // 진입로 자리(보도 시작 ~ 차도 · 폭 7m)는 보도를 뺀다 — 주차장 그리기가 보도 색 낮춘 경사로 채운다(2026-12-19 2차).
            if (curbCuts.Count == 0 || streetRamps || !TouchesCut(polyIn, count)) Emit(parts[(int)Part.Sidewalk], polyIn, count, CurbHeight - .02f, cell, height);
            else EmitMinusCuts(parts[(int)Part.Sidewalk], polyIn, count, cell, height, CurbHeight - .02f, false);
        }

        private bool TouchesCut(Corner[] polygon, int count)
        {
            Vector2 lo = polygon[0].G, hi = polygon[0].G;
            for (int i = 1; i < count; i++) { lo = Vector2.Min(lo, polygon[i].G); hi = Vector2.Max(hi, polygon[i].G); }
            foreach (CurbCut cut in curbCuts)
                if (lo.x <= cut.Max.x && hi.x >= cut.Min.x && lo.y <= cut.Max.y && hi.y >= cut.Min.y) return true;
            return false;
        }

        /// <summary>연석 다각형에서 진입로 구간을 뺀 조각들만 그린다(구간 = 길 방향 [From, To] × 가로 ±반폭 · 네 조각으로 나눠 겹침 없이).</summary>
        private void EmitCurbMinusCuts(Builder builder, Corner[] polygon, int count, float cell, System.Func<Vector2, float> height) =>
            EmitMinusCuts(builder, polygon, count, cell, height, CurbHeight, true);

        private void EmitMinusCuts(Builder builder, Corner[] polygon, int count, float cell, System.Func<Vector2, float> height, float rise, bool curbFace)
        {
            var pieces = new List<Corner[]>();
            var first = new Corner[count];
            System.Array.Copy(polygon, first, count);
            pieces.Add(first);
            foreach (CurbCut cut in curbCuts)
            {
                var next = new List<Corner[]>();
                foreach (Corner[] piece in pieces)
                {
                    float U(Corner v) => cut.U(v.G, cell);
                    float L(Corner v) => cut.L(v.G, cell);
                    Corner[] a = Clip(piece, v => U(v) - cut.From);                    // 구간 앞
                    Corner[] b = Clip(piece, v => cut.To - U(v));                      // 구간 뒤
                    Corner[] mid = Clip(Clip(piece, v => cut.From - U(v)), v => U(v) - cut.To);
                    Corner[] c = Clip(mid, v => L(v) + cut.HalfWidth);                 // 왼쪽 옆
                    Corner[] d = Clip(mid, v => cut.HalfWidth - L(v));                 // 오른쪽 옆
                    foreach (Corner[] part in new[] { a, b, c, d }) if (part.Length >= 3) next.Add(part);
                }
                pieces = next;
            }
            foreach (Corner[] piece in pieces)
            {
                Emit(builder, piece, piece.Length, rise, cell, height);
                if (curbFace) CurbFace(builder, piece, piece.Length, cell, height);
            }
        }

        private static Corner[] Clip(Corner[] input, System.Func<Corner, float> f)
        {
            var output = new Corner[input.Length * 2 + 2];
            int n = Keep(input, input.Length, output, f);
            var result = new Corner[n];
            System.Array.Copy(output, result, n);
            return result;
        }

        /// <summary>f(v) ≤ 0인 쪽만 남긴다(Sutherland–Hodgman).</summary>
        private static int Keep(Corner[] input, int count, Corner[] output, System.Func<Corner, float> f)
        {
            int result = 0;
            for (int i = 0; i < count; i++)
            {
                Corner p = input[i], q = input[(i + 1) % count];
                float fp = f(p), fq = f(q);
                if (fp <= 0f) output[result++] = p;
                if (fp < 0f && fq > 0f || fp > 0f && fq < 0f)
                {
                    float t = fp / (fp - fq);
                    output[result++] = new Corner { G = Vector2.Lerp(p.G, q.G, t), D = Mathf.Lerp(p.D, q.D, t), O = Mathf.Lerp(p.O, q.O, t), A = Mathf.Lerp(p.A, q.A, t) };
                }
            }
            return result;
        }

        private static void Emit(Builder builder, Corner[] polygon, int count, float rise, float cell, System.Func<Vector2, float> height)
        {
            if (count < 3) return;
            Vector3 W(Vector2 g) => new(g.x * cell, height(g) + rise, g.y * cell);
            for (int i = 1; i < count - 1; i++) builder.Triangle(W(polygon[0].G), W(polygon[i].G), W(polygon[i + 1].G), Vector3.up);
        }

        /// <summary>연석 옆면 — 아스팔트 경계(d = 0)에 놓인 변마다 길 쪽을 보는 낮은 벽.</summary>
        private static void CurbFace(Builder builder, Corner[] polygon, int count, float cell, System.Func<Vector2, float> height)
        {
            if (count < 3) return;
            Vector2 centre = Vector2.zero;
            for (int i = 0; i < count; i++) centre += polygon[i].G;
            centre /= count;
            for (int i = 0; i < count; i++)
            {
                Corner p = polygon[i], q = polygon[(i + 1) % count];
                if (Mathf.Abs(p.D) > 1e-3f || Mathf.Abs(q.D) > 1e-3f || (p.G - q.G).sqrMagnitude < 1e-8f) continue;
                Vector2 edge = q.G - p.G;
                var normal = new Vector2(-edge.y, edge.x).normalized;
                if (Vector2.Dot(normal, (p.G + q.G) * .5f - centre) < 0f) normal = -normal;   // 조각 밖(= 길 쪽)
                Vector3 W(Vector2 g, float rise) => new(g.x * cell, height(g) + rise, g.y * cell);
                builder.Quad(W(p.G, AsphaltLift), W(q.G, AsphaltLift), W(q.G, CurbHeight), W(p.G, CurbHeight), new Vector3(normal.x, 0f, normal.y));
            }
        }

        // ── 다리 높이 ──────────────────────────────────────────────

        /// <summary>다리 칸(물 위 도로)의 상판 높이 − 지형 높이. 한 다리(이어진 칸)는 양쪽 뭍 중 높은 쪽 + 0.6m로 평평하다.</summary>
        private static float[] BridgeLifts(FireGrid grid, CityLayout city, System.Func<float, float, float> surface)
        {
            var lift = new float[grid.Width * grid.Height];
            var seen = new bool[lift.Length];
            bool Deck(int x, int y) => grid.InBounds(x, y) && (city.IsBridge(x, y) || city.WasWater(x, y) && grid.IsRoad(x, y));
            var stack = new Stack<Vector2Int>();
            var group = new List<Vector2Int>();
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (seen[y * grid.Width + x] || !Deck(x, y)) continue;
                    group.Clear();
                    float bank = float.NegativeInfinity;
                    stack.Push(new Vector2Int(x, y));
                    seen[y * grid.Width + x] = true;
                    while (stack.Count > 0)
                    {
                        Vector2Int c = stack.Pop();
                        group.Add(c);
                        foreach (Vector2Int d in Four)
                        {
                            Vector2Int next = c + d;
                            if (!grid.InBounds(next.x, next.y)) continue;
                            if (Deck(next.x, next.y))
                            {
                                if (!seen[next.y * grid.Width + next.x]) { seen[next.y * grid.Width + next.x] = true; stack.Push(next); }
                            }
                            else if (grid.IsRoad(next.x, next.y)) bank = Mathf.Max(bank, surface(next.x + .5f, next.y + .5f));
                        }
                    }
                    if (float.IsNegativeInfinity(bank))
                        foreach (Vector2Int c in group) bank = Mathf.Max(bank, surface(c.x + .5f, c.y + .5f) + 1.4f);
                    foreach (Vector2Int c in group) lift[c.y * grid.Width + c.x] = Mathf.Max(0f, bank + .6f - surface(c.x + .5f, c.y + .5f));
                }
            return lift;
        }

        private static float BridgeLiftAt(float[] lift, int width, int height, Vector2 p)
        {
            float fx = p.x - .5f, fy = p.y - .5f;
            int x = Mathf.FloorToInt(fx), y = Mathf.FloorToInt(fy);
            float u = fx - x, v = fy - y;
            float At(int ax, int ay) => ax < 0 || ay < 0 || ax >= width || ay >= height ? 0f : lift[ay * width + ax];
            return Mathf.Lerp(Mathf.Lerp(At(x, y), At(x + 1, y), u), Mathf.Lerp(At(x, y + 1), At(x + 1, y + 1), u), v);
        }

        private static bool HasLift(float[] lift, int width, int height, int cx, int cy)
        {
            for (int y = Mathf.Max(0, cy - 1); y <= Mathf.Min(height - 1, cy + 1); y++)
                for (int x = Mathf.Max(0, cx - 1); x <= Mathf.Min(width - 1, cx + 1); x++)
                    if (lift[y * width + x] > 0f) return true;
            return false;
        }

        // ── 차선 ────────────────────────────────────────────────

        /// <summary>굽은 줄의 각 점에서 옆으로 <paramref name="offset"/>칸 민 점과 법선(모서리에서 폭이 안 줄게 늘인다). 뒤로 접힌 점은 앞 점에 붙인다.</summary>
        private static void Offset(IReadOnlyList<Vector2> path, bool loop, float offset, List<Vector2> points, List<Vector2> normals)
        {
            points.Clear();
            normals.Clear();
            int n = path.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 before = path[loop ? (i - 1 + n) % n : Mathf.Max(0, i - 1)], after = path[loop ? (i + 1) % n : Mathf.Min(n - 1, i + 1)];
                Vector2 dirIn = (path[i] - before).sqrMagnitude > 1e-8f ? (path[i] - before).normalized : (after - path[i]).normalized;
                Vector2 dirOut = (after - path[i]).sqrMagnitude > 1e-8f ? (after - path[i]).normalized : dirIn;
                Vector2 dir = (dirIn + dirOut).sqrMagnitude > 1e-6f ? (dirIn + dirOut).normalized : dirOut;
                Vector2 normal = new(-dir.y, dir.x);
                float stretch = 1f / Mathf.Max(.5f, Vector2.Dot(normal, new Vector2(-dirOut.y, dirOut.x)));
                Vector2 miter = normal * stretch;
                points.Add(path[i] + miter * offset);
                normals.Add(miter);
            }
            for (int i = 1; i < n; i++)
                if (Vector2.Dot(points[i] - points[i - 1], path[i] - path[i - 1]) < 0f) points[i] = points[i - 1];
        }

        private void BuildMarkings(in RoadField.Path path, int line, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            float w = LineWidth / cell * .5f;
            float edge = AsphaltMeters(path.Class) * .5f - .45f;
            Builder white = parts[(int)Part.White], yellow = parts[(int)Part.Yellow];
            IReadOnlyList<Vector2> source = path.Points;
            bool loop = path.Loop;
            void Line(Builder builder, float offsetMeters, bool dashed)
            {
                Offset(source, loop, offsetMeters / cell, offsetPoints, offsetNormals);
                int n = source.Count, count = loop ? n : n - 1;
                float along = 0f, period = DashOn + DashOff;
                for (int i = 0; i < count; i++)
                {
                    int j = (i + 1) % n;
                    float length = Vector2.Distance(source[i], source[j]);
                    if (length < 1e-4f) continue;
                    // 2m 조각으로 나눠 교차로 안 조각만 뺀다(점선은 칠하는 구간만).
                    int pieces = Mathf.Max(1, Mathf.CeilToInt(length * cell / 2f));
                    for (int k = 0; k < pieces; k++)
                    {
                        float t0 = k / (float)pieces, t1 = (k + 1f) / pieces;
                        float s0 = (along + length * t0) * cell, s1 = (along + length * t1) * cell;
                        if (!dashed) { Piece(builder, i, j, t0, t1); continue; }
                        float from = s0;
                        while (from < s1 - 1e-3f)
                        {
                            float phase = from % period;
                            float to = Mathf.Min(s1, from - phase + (phase < DashOn ? DashOn : period));
                            if (to <= from + 1e-4f) to = from + .01f;
                            if (phase < DashOn)
                                Piece(builder, i, j, t0 + Mathf.InverseLerp(s0, s1, from) * (t1 - t0), t0 + Mathf.InverseLerp(s0, s1, to) * (t1 - t0));
                            from = to;
                        }
                    }
                    along += length;
                }
                void Piece(Builder target, int i, int j, float t0, float t1)
                {
                    if (InCrossing(Vector2.Lerp(source[i], source[j], (t0 + t1) * .5f), line)) return;
                    Vector2 p0 = Vector2.Lerp(offsetPoints[i], offsetPoints[j], t0), p1 = Vector2.Lerp(offsetPoints[i], offsetPoints[j], t1);
                    if ((p1 - p0).sqrMagnitude < 1e-8f) return;
                    Vector2 n0 = Vector2.Lerp(offsetNormals[i], offsetNormals[j], t0) * w, n1 = Vector2.Lerp(offsetNormals[i], offsetNormals[j], t1) * w;
                    Vector3 W(Vector2 p) => new(p.x * cell, height(p) + MarkLift, p.y * cell);
                    if (curbCuts.Count > 0 && TouchesAnyCut(Vector2.Min(p0, p1) - Vector2.one * w, Vector2.Max(p0, p1) + Vector2.one * w))
                    {
                        // 주차장 진입로 입(2026-12-19 2차) — 0.25m 조각으로 나눠 입 안 조각은 안 칠한다.
                        int sub = Mathf.Max(1, Mathf.CeilToInt((p1 - p0).magnitude * cell / .25f));
                        for (int k = 0; k < sub; k++)
                        {
                            float a0 = k / (float)sub, a1 = (k + 1f) / sub;
                            Vector2 q0 = Vector2.Lerp(p0, p1, a0), q1 = Vector2.Lerp(p0, p1, a1);
                            if (InAnyMouth((q0 + q1) * .5f, cell) || InAnyMouth(q0, cell) || InAnyMouth(q1, cell)) continue;
                            Vector2 m0 = Vector2.Lerp(n0, n1, a0), m1 = Vector2.Lerp(n0, n1, a1);
                            target.Quad(W(q0 - m0), W(q1 - m1), W(q1 + m1), W(q0 + m0), Vector3.up);
                        }
                        return;
                    }
                    target.Quad(W(p0 - n0), W(p1 - n1), W(p1 + n1), W(p0 + n0), Vector3.up);
                }
            }
            switch (path.Class)
            {
                case RoadClass.Arterial:
                    Line(yellow, .15f, false); Line(yellow, -.15f, false);    // 노란 겹중앙선
                    Line(white, 3.5f, true); Line(white, -3.5f, true);        // 차로 경계 흰 점선
                    Line(white, edge, false); Line(white, -edge, false);
                    break;
                case RoadClass.Collector:
                    Line(yellow, 0f, false);
                    Line(white, edge, false); Line(white, -edge, false);
                    break;
                case RoadClass.Rural:
                    Line(yellow, 0f, true);
                    Line(white, edge, false); Line(white, -edge, false);
                    break;
                // 골목 — 선 없음.
            }
        }

        /// <summary>교차로 안(다른 길 아스팔트 위) 또는 횡단보도 · 정지선 자리.</summary>
        private bool InCrossing(Vector2 at, int line)
        {
            if (field.OtherAsphalt(at, line) < .5f) return true;
            var here = Vector2Int.FloorToInt(at);
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    var c = new Vector2Int(here.x + dx, here.y + dy);
                    if (!signalCells.Contains(c)) continue;
                    Vector2 centre = new(c.x + .5f, c.y + .5f);
                    if (Mathf.Max(Mathf.Abs(at.x - centre.x), Mathf.Abs(at.y - centre.y)) < StopLineCells + .02f) return true;
                }
            return false;
        }

        // ── 다리 ───────────────────────────────────────────────

        /// <summary>다리 — 상판 옆 · 밑 콘크리트 · 난간 · 교각.</summary>
        private void BuildBridge(in RoadField.Path path, CityLayout city, FireGrid grid, System.Func<float, float, float> surface,
                                 System.Func<Vector2, float> heightAt, float cell, Builder[] parts)
        {
            bool urban = path.Class != RoadClass.Rural;
            float half = AsphaltMeters(path.Class) * .5f / cell;
            int n = path.Points.Count, count = path.Loop ? n : n - 1;
            float distance = 0f;
            bool Deck(Vector2Int c) => grid.InBounds(c.x, c.y) && (city.IsBridge(c.x, c.y) || city.WasWater(c.x, c.y) && grid.IsRoad(c.x, c.y));
            for (int i = 0; i < count; i++)
            {
                Vector2 a = path.Points[i], b = path.Points[(i + 1) % n];
                float length = Vector2.Distance(a, b);
                if (length < 1e-4f) continue;
                Vector2 dir = (b - a) / length;
                Vector2 left = new(-dir.y, dir.x);
                bool onA = Deck(Vector2Int.FloorToInt(a)), onB = Deck(Vector2Int.FloorToInt(b));
                float before = distance, after = distance + length;
                distance = after;
                if (!onA && !onB) continue;
                float ha = heightAt(a), hb = heightAt(b);
                // v8 — 상판 = 차도 + 연석 + 보도 띠(띠 밖은 윗면이 없다 — 옛 판은 보도가 칸 가장자리까지라 반 칸).
                float deckHalf = urban ? (city.SidewalkMeters > 0f ? Mathf.Min(.5f, half + (CurbMeters + RoadGeometry.SidewalkBandMeters(path.Class, city.SidewalkMeters)) / cell) : .5f) : half + .1f;
                Builder concrete = parts[(int)Part.Concrete];
                Vector3 W(Vector2 p, float h, float rise) => new(p.x * cell, h + rise, p.y * cell);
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
                float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                foreach (int side in new[] { 1, -1 })
                {
                    Vector2 mid = (a + b) * .5f + left * (side * (deckHalf - .03f));
                    if (field.Asphalt(mid) < .2f) continue;   // 다른 길이 만나는 자리는 난간을 끊는다
                    parts[(int)Part.Railing].Box(new Vector3(mid.x * cell, (ha + hb) * .5f + CurbHeight + RailHeight * .5f, mid.y * cell),
                        new Vector3(.2f, RailHeight, length * cell), yaw);
                }
                BridgeDeckCount++;
                if (Mathf.Floor(after / PierEveryCells) > Mathf.Floor(before / PierEveryCells) && onA && onB)
                {
                    Vector2 at = (a + b) * .5f;
                    float top = (ha + hb) * .5f - DeckThickness;
                    float bottom = surface(at.x, at.y) - 2f;
                    foreach (int side in new[] { 1, -1 })
                    {
                        Vector2 p = at + left * (side * deckHalf * .6f);
                        float tall = Mathf.Max(.5f, top - bottom);
                        parts[(int)Part.Concrete].Box(new Vector3(p.x * cell, bottom + tall * .5f, p.y * cell), new Vector3(1.2f, tall, 1.2f), yaw);
                    }
                }
            }
        }

        // ── 횡단보도 · 정지선 · 신호등(길 방향을 따라) ──────────────────

        /// <summary>교차로 칸에서 이웃 칸 쪽으로 나가는 길 — 다듬은 줄의 길이 위에서 거리(칸)만큼 간 점과 바깥 방향.</summary>
        private readonly struct Arm
        {
            private readonly IReadOnlyList<Vector2> points;
            private readonly float[] arc;
            private readonly float start, total;
            private readonly int sign;
            private readonly bool loop;

            public Arm(IReadOnlyList<Vector2> points, bool loop, Vector2 centre, Vector2 neighbour)
            {
                this.points = points;
                this.loop = loop;
                int n = points.Count, count = loop ? n : n - 1;
                arc = new float[count + 1];
                for (int i = 0; i < count; i++) arc[i + 1] = arc[i] + Vector2.Distance(points[i], points[(i + 1) % n]);
                total = arc[count];
                float begin = 0f, other = 0f, near = float.MaxValue, far = float.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    Vector2 a = points[i], b = points[(i + 1) % n];
                    float t = Mathf.Clamp01(Vector2.Dot(centre - a, b - a) / Mathf.Max(1e-6f, (b - a).sqrMagnitude));
                    float d = Vector2.Distance(centre, Vector2.Lerp(a, b, t));
                    if (d < near) { near = d; begin = arc[i] + (arc[i + 1] - arc[i]) * t; }
                    float u = Mathf.Clamp01(Vector2.Dot(neighbour - a, b - a) / Mathf.Max(1e-6f, (b - a).sqrMagnitude));
                    float e = Vector2.Distance(neighbour, Vector2.Lerp(a, b, u));
                    if (e < far) { far = e; other = arc[i] + (arc[i + 1] - arc[i]) * u; }
                }
                start = begin;
                float delta = other - begin;
                if (loop && Mathf.Abs(delta) > total * .5f) delta = -delta;
                sign = delta >= 0f ? 1 : -1;
            }

            public void At(float distance, out Vector2 point, out Vector2 outward)
            {
                float s = start + sign * distance;
                s = loop ? Mathf.Repeat(s, total) : Mathf.Clamp(s, 0f, total);
                int i = System.Array.BinarySearch(arc, s);
                if (i < 0) i = ~i - 1;
                i = Mathf.Clamp(i, 0, arc.Length - 2);
                Vector2 a = points[i % points.Count], b = points[(i + 1) % points.Count];
                float length = arc[i + 1] - arc[i];
                point = Vector2.Lerp(a, b, length > 1e-5f ? (s - arc[i]) / length : 0f);
                outward = (b - a).sqrMagnitude > 1e-8f ? (b - a).normalized * sign : Vector2.up * sign;
            }
        }

        /// <summary>신호 교차로 진입로(팔) 하나의 횡단보도 · 정지선 자리(격자 좌표) — 그리기와 진입로 배치(주차장)가 같은 값을 쓴다.</summary>
        private readonly struct CrossingArm
        {
            public readonly Arm Arm;
            public readonly float RoadHalf, S1, LineHalf;
            public readonly Vector2 Near, NearAcross, Far, FarAcross, Stop, StopOut, StopEnd;
            public CrossingArm(Arm arm, float roadHalf, float s1, Vector2 near, Vector2 nearAcross, Vector2 far, Vector2 farAcross, Vector2 stop, Vector2 stopOut, Vector2 stopEnd, float lineHalf)
            {
                Arm = arm; RoadHalf = roadHalf; S1 = s1; Near = near; NearAcross = nearAcross; Far = far; FarAcross = farAcross; Stop = stop; StopOut = stopOut; StopEnd = stopEnd; LineHalf = lineHalf;
            }
            public Vector2[] CrosswalkQuad => new[] { Near - NearAcross * RoadHalf, Near + NearAcross * RoadHalf, Far + FarAcross * RoadHalf, Far - FarAcross * RoadHalf };
            public Vector2[] StopQuad => new[] { Stop - StopOut * LineHalf, StopEnd - StopOut * LineHalf, StopEnd + StopOut * LineHalf, Stop + StopOut * LineHalf };
        }

        private static bool TryCrossingArm(Intersection intersection, int k, List<RoadLine> lines, List<RoadField.Path> paths, CityLayout city, RoadField roadField, float cell, out CrossingArm result)
        {
            result = default;
            if (!intersection.Signal || (intersection.Arms & (1 << k)) == 0) return false;
            Vector2Int c = intersection.Cell;
            Vector2 centre = new(c.x + .5f, c.y + .5f);
            float widest = 0f;
            foreach (Vector2Int d in Four)
                if (city.RoadClassAt(c.x + d.x, c.y + d.y) is var around and not RoadClass.None)
                    widest = Mathf.Max(widest, AsphaltMeters(around) * .5f / cell);
            float nearest = Mathf.Clamp(widest + .01f, CrosswalkStartCells, .36f);
            Vector2Int next = c + Four[k];
            RoadClass approachClass = city.RoadClassAt(next.x, next.y);
            if (approachClass == RoadClass.None) return false;
            int found = LineThrough(lines, c, next);
            if (found < 0) return false;
            var arm = new Arm(paths[found].Points, paths[found].Loop, centre, new Vector2(next.x + .5f, next.y + .5f));
            float roadHalf = AsphaltMeters(approachClass) * .5f / cell;
            float depth = CrosswalkDepthCells, skewLimit = .40f;
            if (city.SidewalkMeters > 0f)
            {
                // v8 — 건널목 = 건너는 길(이 팔에 수직인 길)의 보도 띠가 이 팔을 가로지르는 자리. 보행자가 그 띠 가운데를 걷는다(CityTraffic.WalkLineCells).
                Vector2Int perp = new(Four[k].y, Four[k].x);
                RoadClass crossClass = RoadClass.None;
                foreach (int sign in new[] { 1, -1 })
                    if (city.RoadClassAt(c.x + perp.x * sign, c.y + perp.y * sign) is var pc and not RoadClass.None && AsphaltMeters(pc) > AsphaltMeters(crossClass)) crossClass = pc;
                if (crossClass == RoadClass.None) crossClass = approachClass;
                nearest = (AsphaltMeters(crossClass) * .5f + CurbMeters) / cell;
                depth = Mathf.Min(Mathf.Max(RoadGeometry.SidewalkBandMeters(crossClass, city.SidewalkMeters), 2.4f) / cell, StopLineCells - .03f - nearest);
                skewLimit = nearest + .07f;
            }
            // 비스듬히 만나는 길 — 건널목 양끝이 다른 길 위면 교차로에서 더 떨어뜨린다(.40칸까지).
            float s0 = nearest;
            for (float s = nearest; s <= skewLimit + 1e-4f; s += .02f)   // 보행자가 걷는 자리(.42칸)가 건널목 안에 남게
            {
                arm.At(s, out Vector2 probe, out Vector2 probeOut);
                Vector2 side = new Vector2(-probeOut.y, probeOut.x) * roadHalf;
                if (roadField.OtherAsphalt(probe + side, found) > .3f && roadField.OtherAsphalt(probe - side, found) > .3f) { s0 = s; break; }
            }
            float s1 = s0 + depth;
            arm.At(s0, out Vector2 near, out Vector2 nearOut);
            arm.At(s1, out Vector2 farAt, out Vector2 farOut);
            arm.At(StopLineCells, out Vector2 stop, out Vector2 stopOut);
            Vector2 inbound = -stopOut;
            Vector2 right = new(inbound.y, -inbound.x);
            result = new CrossingArm(arm, roadHalf, s1, near, new Vector2(-nearOut.y, nearOut.x), farAt, new Vector2(-farOut.y, farOut.x), stop, stopOut, stop + right * roadHalf, .2f / cell);
            return true;
        }

        /// <summary>도시의 횡단보도 · 정지선 면적(격자 좌표 네 모서리 · 그릴 때와 같은 값) — 주차장 진입로가 피한다.</summary>
        public static List<Vector2[]> CrosswalkAreasOf(CityLayout city, float cell)
        {
            var lines = new List<RoadLine>();
            var paths = BuildPaths(city, lines);
            RoadField roadField = SharedField(city, cell);
            var areas = new List<Vector2[]>();
            foreach (Intersection i in city.Intersections)
                for (int k = 0; k < 4; k++)
                    if (TryCrossingArm(i, k, lines, paths, city, roadField, cell, out CrossingArm arm)) { areas.Add(arm.CrosswalkQuad); areas.Add(arm.StopQuad); }
            return areas;
        }

        private void BuildCrossing(Intersection intersection, List<RoadLine> lines, List<RoadField.Path> paths, CityLayout city,
                                   System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            if (!intersection.Signal) return;
            Vector2Int c = intersection.Cell;
            for (int k = 0; k < 4; k++)
            {
                if (!TryCrossingArm(intersection, k, lines, paths, city, field, cell, out CrossingArm crossing)) continue;
                Vector2Int d = Four[k];
                Arm arm = crossing.Arm;
                float roadHalf = crossing.RoadHalf, s1 = crossing.S1, lineHalf = crossing.LineHalf;
                Vector2 near = crossing.Near, nearAcross = crossing.NearAcross, farAt = crossing.Far, farAcross = crossing.FarAcross, stop = crossing.Stop, stopOut = crossing.StopOut, q1 = crossing.StopEnd;
                Vector3 W(Vector2 p, float rise) => new(p.x * cell, height(p) + rise, p.y * cell);
                int found = LineThrough(lines, c, c + d);

                // 횡단보도 — 진입로 방향을 따라 줄무늬(폭 0.5m · 사이 0.5m).
                float stripe = .5f / cell;
                for (float t = -roadHalf + stripe * .5f; t + stripe <= roadHalf; t += stripe * 2f)
                {
                    // 그래도 다른 길 위에 걸치는 줄무늬는 빼서 건널목끼리 안 겹친다.
                    if (field.OtherAsphalt((near + nearAcross * (t + stripe * .5f) + farAt + farAcross * (t + stripe * .5f)) * .5f, found) < 0f) continue;
                    parts[(int)Part.White].Quad(W(near + nearAcross * t, MarkLift), W(farAt + farAcross * t, MarkLift),
                        W(farAt + farAcross * (t + stripe), MarkLift), W(near + nearAcross * (t + stripe), MarkLift), Vector3.up);
                }
                CrosswalkCount++;
                CrosswalkAreas.Add(crossing.CrosswalkQuad);

                // 정지선 — 들어오는 쪽 차로(우측통행: 교차로로 오는 차의 오른쪽) 반쪽만.
                parts[(int)Part.White].Quad(W(stop - stopOut * lineHalf, MarkLift), W(q1 - stopOut * lineHalf, MarkLift),
                    W(q1 + stopOut * lineHalf, MarkLift), W(stop + stopOut * lineHalf, MarkLift), Vector3.up);
                StopLineCount++;
                CrosswalkAreas.Add(crossing.StopQuad);

                // 신호등 — 진입로 오른쪽 모퉁이 보도에 기둥, 차로 위로 팔, 팔 끝에 머리.
                arm.At(s1 + .04f, out Vector2 poleAt, out Vector2 poleOut);
                Vector2 comingIn = -poleOut;
                Vector2 poleRight = new(comingIn.y, -comingIn.x);
                Vector2 corner = poleAt + poleRight * (roadHalf + .12f);
                float yaw = Mathf.Atan2(comingIn.x, comingIn.y) * Mathf.Rad2Deg;
                Vector3 baseAt = W(corner, CurbHeight);
                parts[(int)Part.Pole].Box(baseAt + Vector3.up * 3f, new Vector3(.25f, 6f, .25f), yaw);
                float reach = Mathf.Min(roadHalf * cell * .75f, 6f);
                Vector3 armCentre = baseAt + Vector3.up * 5.8f + new Vector3(-poleRight.x, 0f, -poleRight.y) * (reach * .5f);
                parts[(int)Part.Pole].Box(armCentre, new Vector3(reach, .18f, .18f), Mathf.Atan2(poleRight.x, poleRight.y) * Mathf.Rad2Deg - 90f);
                Vector3 headAt = baseAt + Vector3.up * 5.2f + new Vector3(-poleRight.x, 0f, -poleRight.y) * reach;
                parts[(int)Part.Pole].Box(headAt, new Vector3(.45f, 1.3f, .35f), yaw);
                // 불빛 — 머리 앞면(오는 차 쪽)에 위에서부터 빨강 · 노랑 · 초록.
                Vector3 face = new Vector3(poleOut.x, 0f, poleOut.y) * .19f;
                Quaternion look = Quaternion.LookRotation(new Vector3(-poleOut.x, 0f, -poleOut.y));
                Matrix4x4 Lamp(float dy) => Matrix4x4.TRS(headAt + face + Vector3.up * dy, look, Vector3.one * .32f);
                heads.Add(new SignalHead(c, d, Lamp(.4f), Lamp(0f), Lamp(-.4f)));
            }
        }

        private static int LineThrough(List<RoadLine> lines, Vector2Int at, Vector2Int next)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                var cells = lines[i].Cells;
                int n = cells.Count;
                for (int k = 0; k < n; k++)
                {
                    if (cells[k] != at) continue;
                    int after = lines[i].Loop ? (k + 1) % n : k + 1, before = lines[i].Loop ? (k - 1 + n) % n : k - 1;
                    if (after >= 0 && after < n && cells[after] == next || before >= 0 && before < n && cells[before] == next) return i;
                }
            }
            return -1;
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
