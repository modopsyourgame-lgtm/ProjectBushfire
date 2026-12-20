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
        /// <summary>층 수 — 풀 · 연석 · 아스팔트 · 선 · 진입로 아스팔트 · 진입로 경사(보도 색) · 기둥(회색) · 차단봉 빨강 · 차단봉 흰색 · 표지판 파랑 · 표지판 흰 P.</summary>
        public const int LayerCount = 11;
        private const int FirstSolidLayer = 6;
        /// <summary>진입로 높이(m · 땅 위) — 보도(0.16)보다 위 · 경사는 차도 아스팔트(0.12)에서 이 높이까지 오른다.</summary>
        public const float RampLift = .17f, RampRoadLift = .125f;
        /// <summary>진입로 바닥 높이(m · 땅 위) — 옛 판은 주차장 그리기가 깐 판(<see cref="RampLift"/>), 생성기 v8은 도로 면이 깐 아스팔트(<see cref="CityStreets.AsphaltLift"/>). 차단봉 · 정지선이 그 위에 선다.</summary>
        private float rampSurfaceLift = RampLift;
        /// <summary>층 높이(m · 땅 위) — 풀 · 연석 · 아스팔트 · 선(임시 · 땅과 겹쳐 깜빡이지 않을 만큼).</summary>
        private static readonly float[] Lift = { .03f, .06f, .08f, .10f };
        /// <summary>주차칸 선 폭(m · 임시).</summary>
        public const float LineMeters = .12f;
        /// <summary>세운 차 — 이 화면 크기(px)보다 작으면 안 그린다 · 이 크기 아래는 상자(임시).</summary>
        public const float CarMinPixels = 6f, CarDetailPixels = 30f;
        /// <summary>정지선(2026-12-19 3차) — 차단봉 기둥의 도로 쪽 면에서 띄우는 거리(m) · 깔린 바닥 위로 띄우는 높이(m — 주차칸 선이 아스팔트 위 0.02m인 것과 같다 · 겹쳐 깜빡이지 않게).</summary>
        public const float StopLineGapMeters = .1f, StopLineLift = .02f;
        /// <summary>
        /// 표지판(2026-12-19 3차) — 기둥 반폭 · 판 반두께 · 판 면에서 흰 P를 띄우는 거리(m). 판이 기둥보다 두꺼워 기둥이 판 속으로 들어간다 —
        /// 앞뒤 두 면에 P를 그리는데 기둥이 판 뒤에 붙어 있으면(처음 모양) 뒷면 P의 가운데를 기둥이 가린다.
        /// </summary>
        public const float SignPoleHalfMeters = .04f, SignPlateHalfThicknessMeters = .05f, SignGlyphGapMeters = .01f;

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
        /// <summary>그린 주차 타워 진입로 수 · 차단봉 수 · 표지판 수 · 옥상 주차장(타워 건물 번호 → 옥상 판) · 옥상에 세운 차.</summary>
        public int TowerRamps { get; private set; }
        public int Barriers { get; private set; }
        public int Signs { get; private set; }
        public readonly Dictionary<int, ParkingLot> RoofLots = new();
        /// <summary>검사용 — 그린 정지선(진입로 · 마지막 길 방향 시작 · 끝 m(LegStart 기준) · 가로 반폭 m). 진입로마다 하나여야 한다.</summary>
        public readonly List<(ParkingRamp Ramp, float From, float To, float HalfWidth)> StopLines = new();
        /// <summary>검사용 — 그린 표지판 P 면(진입로 · 면 법선(격자 평면 단위) · P 세로 줄 가운데 · P 고리 가운데(m)). 표지판마다 둘(차도 쪽 · 주차장 쪽)이어야 한다.</summary>
        public readonly List<(ParkingRamp Ramp, Vector2 Normal, Vector2 Stem, Vector2 Bowl)> SignFaces = new();
        public int RoofCars { get; private set; }
        /// <summary>검사용 — 층별 메시(풀 · 연석 · 아스팔트 · 선).</summary>
        public Mesh MeshOf(int layer) => meshes[layer];

        public void Ensure(FireGrid grid, SimConfig config, FirePalette palette, float exaggeration, Func<float, float, float> surfaceAt)
        {
            CityLayout layout = grid?.City;
            if (ReferenceEquals(layout, city) && Mathf.Approximately(exaggeration, boundExaggeration)) return;
            Release();
            if (layout == null || palette == null) return;
            bool anyTower = false;
            foreach (BuildingPlan plan in layout.Buildings) anyTower |= plan.Type == BuildingType.ParkingTower;
            if (layout.ParkingLots.Count == 0 && !anyTower) return;
            city = layout;
            boundExaggeration = exaggeration;
            float cell = config.CellSizeMeters;
            CityEntrances.EnsureRamps(grid, config);
            var builders = new Builder[LayerCount];
            for (int i = 0; i < LayerCount; i++) builders[i] = new Builder(i >= FirstSolidLayer);
            RoadField roadField = CityStreets.SharedField(layout, cell);
            // 생성기 v8 — 진입로 바닥(아스팔트 · 보도 색 경사 · 둥근 모서리 · 연석)은 도로 면(CityStreets)이 같은 거리장으로 한 번에 깐다. 여기서는 차단봉 · 표지판 · 정지선만.
            bool streetRamps = layout.SidewalkMeters > 0f;
            rampSurfaceLift = streetRamps ? CityStreets.AsphaltLift : RampLift;
            Stalls = 0;
            Lines = 0;
            foreach (ParkingLot lot in layout.ParkingLots)
            {
                for (int layer = streetRamps ? 1 : 0; layer < 3; layer++) March(lot, layer, builders[layer], cell, surfaceAt);   // v8 — 판 둘레 풀 띠는 안 깐다(땅이 풀이고 풀잎이 연석까지 자란다)
                AddLines(lot, builders[3], cell, surfaceAt);
                if (lot.Ramp != null)
                {
                    if (!streetRamps) AddRamp(lot.Ramp, builders[4], builders[5], roadField, cell, surfaceAt);
                    AddBarrier(lot.Ramp, builders, cell, config, surfaceAt);
                    Ramps++;
                }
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
            // 주차 타워(2026-12-19 2차) — 차 입구 진입로 · 차단봉 · 옥상 주차칸 선 · 세운 차(평지 주차장 규칙)
            foreach (ParkingRamp ramp in CityEntrances.TowerRampsOf(layout))
            {
                if (!streetRamps) AddRamp(ramp, builders[4], builders[5], roadField, cell, surfaceAt);
                AddBarrier(ramp, builders, cell, config, surfaceAt);
                TowerRamps++;
            }
            RoofCars = 0;
            for (int id = 0; id < layout.Buildings.Count; id++)
            {
                BuildingPlan plan = layout.Buildings[id];
                if (plan.Type != BuildingType.ParkingTower) continue;
                var pieces = ParkingTowers.PiecesOf(plan, out Vector2[] ring);
                if (pieces == null || pieces.Count == 0) continue;
                float roofY = ParkingTowers.RoofY(pieces, config, surfaceAt);
                Vector2 opening = layout.TowerRamps.TryGetValue(id, out TowerRamp tr) ? tr.Opening : ParkingTowers.FallbackOpening(pieces, ring);
                ParkingLot roof = ParkingTowers.RoofLot(id, plan, ring, ParkingTowers.CoreRect(pieces, opening, config), config);
                if (roof == null) continue;
                RoofLots[id] = roof;
                AddLines(roof, builders[3], cell, (x, y) => roofY - Lift[3] + .03f);
                foreach (ParkingStall stall in roof.Stalls)
                {
                    Stalls++;
                    if (!stall.Car) continue;
                    Vector2 nose = -stall.Front;
                    cars.Add((new Vector3(stall.Center.x * cell, roofY + .02f, stall.Center.y * cell), Mathf.Atan2(nose.x, nose.y) * Mathf.Rad2Deg));
                    RoofCars++;
                }
            }
            Lots = layout.ParkingLots.Count;
            string[] names = { "Parking Grass", "Parking Curb", "Parking Asphalt", "Parking Lines", "Parking Ramp", "Parking Ramp Slope",
                               "Parking Barrier Post", "Parking Barrier Red", "Parking Barrier White", "Parking Sign Blue", "Parking Sign White" };
            Color[] colors = { palette.CityGroundLawnColor, palette.CityCurbColor, palette.CityGroundParkingColor, palette.CityMarkingWhiteColor, palette.CityGroundParkingColor, palette.CitySidewalkColor,
                               palette.ParkingBarrierPost, palette.ParkingBarrierRed, palette.ParkingBarrierWhite, palette.ParkingSignBlue, palette.ParkingSignWhite };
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
            RoofLots.Clear();
            StopLines.Clear();
            SignFaces.Clear();
            city = null;
            Lots = Stalls = Lines = Vertices = DrawnCars = Ramps = TowerRamps = Barriers = Signs = RoofCars = 0;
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
            // 마지막 길 — 가로선마다 보도가 시작하는 곳까지 아스팔트(2026-12-19 2차) · 보도 시작 → 경사 끝(차도 안 0.4m)까지 보도 색 낮춘 경사(0.17 → 0.125m).
            // 보도 · 연석 · 흰 가장자리선은 같은 구간에서 CityStreets가 끊는다.
            int n = ramp.CurbOuter.Length;
            Vector2 start = ramp.LegStart * cell;
            float from = ramp.Path.Length == 3 ? -hw : 0f;
            float[] walk = ramp.SidewalkFrom ?? ramp.CurbOuter;
            Vector2 P(int k, float s) => start + ramp.Lateral * (-hw + k * ramp.WidthMeters / (n - 1)) + ramp.Direction * s;
            for (int k = 0; k + 1 < n; k++)
                asphalt.Quad(V(P(k, from), RampLift), V(P(k, walk[k]), RampLift), V(P(k + 1, walk[k + 1]), RampLift), V(P(k + 1, from), RampLift));
            const int steps = 8;
            for (int k = 0; k + 1 < n; k++)
                for (int t = 0; t < steps; t++)
                {
                    Vector3 Q(int line, int step)
                    {
                        float f = step / (float)steps;
                        Vector2 m = P(line, Mathf.Lerp(walk[line], ramp.SlopeEnd[line], f));
                        return V(m, Mathf.Lerp(RampLift, RampRoadLift, f));
                    }
                    slope.Quad(Q(k, t), Q(k, t + 1), Q(k + 1, t + 1), Q(k + 1, t));
                }
        }

        /// <summary>
        /// 차단봉 · 정지선 · 표지판(2026-12-19 2차 · 사람 지시 — 3차에 키웠다: 「차단봉은 보이긴 하지만 작아서 눈에 잘 안 띈다」) — 진입로마다 하나씩.
        /// 기둥 회색 높이 1.2m · 폭 0.4m(진입로 한쪽 가장자리 안) · 막대 길이 진입로 폭 − 0.5m · 두께 0.15m · 윗면 = 기둥 위 끝 · 0.5m마다 빨강 · 흰색 · 내린 채 멈춤.
        /// 정지선은 <see cref="AddStopLine"/> · 표지판(파란 1.2m 정사각 판 · 앞뒤 양면 흰 P · 기둥 3m)은 <see cref="AddSign"/>. 평지 주차장 · 주차 타워 진입로가 같은 함수를 쓴다.
        /// 자리는 <see cref="CityEntrances"/>가 정했다(BarrierS · BarrierSide · SignAlong · SignLateral) — 여기는 그리기만 한다.
        /// </summary>
        private void AddBarrier(ParkingRamp ramp, Builder[] b, float cell, SimConfig config, Func<float, float, float> surfaceAt)
        {
            Vector2 o = ramp.LegStart * cell, d = ramp.Direction, l = ramp.Lateral;
            float hw = ramp.WidthMeters * .5f, side = ramp.BarrierSide, postH = config.ParkingBarrierPostHeightMeters, postW = config.ParkingBarrierPostWidthMeters * .5f;
            float thick = config.ParkingBarrierBoomThicknessMeters, stripe = config.ParkingBarrierStripeMeters;
            Vector2 postAt = o + d * ramp.BarrierS + l * (side * (hw - postW));
            float ground = surfaceAt(postAt.x / cell, postAt.y / cell) + rampSurfaceLift;
            Box(b[6], postAt, d, postW, postW, ground, ground + postH);
            // 막대 — 기둥 안쪽 면에서 진입로 쪽으로
            float length = ramp.WidthMeters - .5f, startL = side * (hw - 2f * postW);
            int pieces = Mathf.CeilToInt(length / stripe - 1e-3f);
            for (int k = 0; k < pieces; k++)
            {
                float a = k * stripe, e = Mathf.Min(length, a + stripe);
                Vector2 c = o + d * ramp.BarrierS + l * (startL - side * (a + e) * .5f);
                Box(b[k % 2 == 0 ? 7 : 8], c, l, (e - a) * .5f, thick * .5f, ground + postH - thick, ground + postH);
            }
            Barriers++;
            AddStopLine(ramp, b[3], cell, config, surfaceAt);
            if (!ramp.SignOk) return;
            AddSign(ramp, b, cell, config, surfaceAt);
        }

        /// <summary>
        /// 정지선(2026-12-19 3차 · 사람 지시) — 차단봉 바로 앞 도로 쪽에 진입로 폭 전체를 가로지르는 흰 띠 하나(주차칸 선과 같은 층 · 같은 흰색).
        /// 길 방향 자리 = 기둥의 도로 쪽 면 + <see cref="StopLineGapMeters"/>부터 두께(<see cref="SimConfig.ParkingStopLineMeters"/>)만큼 — 기둥 폭에서 유도해 기둥을 키워도 안 겹친다.
        /// 차단봉은 보도 시작에서 0.8m 넘게 안쪽에 서므로(<c>PlaceBarrier</c>: 들이기 0.6 + 0.2) 0.2 + 0.1 + 0.35 = 0.65m인 띠 끝은 진입로 아스팔트 위에 남는다(검사가 본다).
        /// 가로로 1m 토막을 내 토막마다 지형 높이를 읽는다 — 진입로 판이 그렇게 깔려 있어 한 장으로 깔면 비탈에서 판 밑으로 꺼질 수 있다.
        /// 차단봉이 진입로 판이 시작하기 전(통로 안 · 곧은 길에서 길 방향 거리 &lt; 0)에 선 드문 자리는 그 앞부분을 주차장 아스팔트 높이에 맞춘다 — 판 높이로 두면 9cm 떠 보인다.
        /// </summary>
        private void AddStopLine(ParkingRamp ramp, Builder white, float cell, SimConfig config, Func<float, float, float> surfaceAt)
        {
            Vector2 o = ramp.LegStart * cell, d = ramp.Direction, l = ramp.Lateral;
            float hw = ramp.WidthMeters * .5f;
            float from = ramp.BarrierS + config.ParkingBarrierPostWidthMeters * .5f + StopLineGapMeters, to = from + config.ParkingStopLineMeters;
            int strips = Mathf.Max(1, Mathf.CeilToInt(ramp.WidthMeters / CityEntrances.RampLineStepMeters - 1e-3f));
            void Band(float s0, float s1, float lift)
            {
                if (s1 - s0 < 1e-3f) return;
                Vector3 V(float t, float s)
                {
                    Vector2 m = o + l * t + d * s;
                    return new Vector3(m.x, surfaceAt(m.x / cell, m.y / cell) + lift, m.y);
                }
                for (int k = 0; k < strips; k++)
                {
                    float t0 = -hw + k * ramp.WidthMeters / strips, t1 = -hw + (k + 1) * ramp.WidthMeters / strips;
                    white.Quad(V(t0, s0), V(t0, s1), V(t1, s1), V(t1, s0));
                }
            }
            // 진입로 판이 시작하는 곳 — AddRamp와 같은 규칙(꺾인 길의 마지막 길은 모퉁이 정사각형부터 · 곧은 길은 시작점부터)
            float plateFrom = ramp.Path.Length == 3 ? -hw : 0f;
            Band(from, Mathf.Min(to, plateFrom), Lift[2] + StopLineLift);
            Band(Mathf.Max(from, plateFrom), to, rampSurfaceLift + StopLineLift);
            StopLines.Add((ramp, from, to, hw));
        }

        /// <summary>
        /// 표지판(2026-12-19 3차에 키웠다) — 회색 기둥(높이 = 판 위 끝 3m) + 파란 정사각 판 1.2m(가로 = 진입로 가로 방향 · 차도와 주차장을 본다) + 앞뒤 두 면에 흰 P.
        /// 판을 기둥 가운데에 두고 기둥보다 두껍게 해 기둥이 판 속에 든다 — 뒤에서 봐도 기둥이 글자를 안 가린다.
        /// </summary>
        private void AddSign(ParkingRamp ramp, Builder[] b, float cell, SimConfig config, Func<float, float, float> surfaceAt)
        {
            Vector2 d = ramp.Direction, l = ramp.Lateral;
            float size = config.ParkingSignSizeMeters, poleH = config.ParkingSignPoleMeters;
            Vector2 signAt = ramp.LegStart * cell + d * ramp.SignAlong + l * ramp.SignLateral;
            float g0 = surfaceAt(signAt.x / cell, signAt.y / cell) + .02f;
            Box(b[6], signAt, d, SignPoleHalfMeters, SignPoleHalfMeters, g0, g0 + poleH - .02f);
            Box(b[9], signAt, l, size * .5f, SignPlateHalfThicknessMeters, g0 + poleH - size, g0 + poleH);
            float cy = g0 + poleH - size * .5f;
            AddSignFace(ramp, b[10], signAt, d, cy, size);    // 차도 쪽 면
            AddSignFace(ramp, b[10], signAt, -d, cy, size);   // 주차장 쪽 면 — 재질이 한 면만 그려(뒷면 버림) 앞면 글자는 뒤에서 안 보인다. 따로 그린다.
            Signs++;
        }

        /// <summary>
        /// 표지판 한 면의 흰 P — 면 법선 n(격자 평면 단위) 쪽에 선 사람에게 바로 읽히게: 글자 가로축 = 그 면을 보는 사람의 오른쪽 = (−n.y, n.x).
        /// 차도 쪽 면(n = 길 방향)에서는 그 축이 +가로 방향, 주차장 쪽 면(n = −길 방향)에서는 −가로 방향이 된다 — 같은 글자 좌표를 두 면에 쓰되 축을 면마다 다시 내므로
        /// 뒷면이 좌우 반전(거울상)되지 않는다. 앞면 꼭짓점을 그대로 뒤로 옮겨 그리면 뒤에서는 「ꟼ」로 보인다.
        /// 글자 좌표는 판 한 변 0.6m일 때의 값(처음 모양)이고 판 크기에 비례해 커진다.
        /// </summary>
        private void AddSignFace(ParkingRamp ramp, Builder white, Vector2 plate, Vector2 n, float cy, float size)
        {
            Vector2 right = new(-n.y, n.x), face = plate + n * (SignPlateHalfThicknessMeters + SignGlyphGapMeters);
            Vector3 outward = new(n.x, 0f, n.y);
            float k = size / .6f;
            Vector2 Bar(float x0, float x1, float y0, float y1)
            {
                Vector2 p0 = face + right * (x0 * k), p1 = face + right * (x1 * k);
                white.Face(new Vector3(p0.x, cy + y0 * k, p0.y), new Vector3(p1.x, cy + y0 * k, p1.y), new Vector3(p1.x, cy + y1 * k, p1.y), new Vector3(p0.x, cy + y1 * k, p0.y), outward);
                return (p0 + p1) * .5f;
            }
            Vector2 stem = Bar(-.15f, -.07f, -.22f, .22f);   // 세로 줄
            Bar(-.07f, .12f, .14f, .22f);                    // 위 가로
            Bar(-.07f, .12f, -.02f, .06f);                   // 가운데 가로
            Vector2 bowl = Bar(.12f, .20f, -.02f, .22f);     // 오른쪽 세로(고리)
            SignFaces.Add((ramp, n, stem, bowl));
        }

        /// <summary>직육면체(바닥 없음) — 가운데(m) · 한 축(단위 · 격자 평면) · 그 축 반길이 · 다른 축 반길이 · 높이 y0~y1(지형 m).</summary>
        private static void Box(Builder b, Vector2 centerM, Vector2 axis, float half, float halfOther, float y0, float y1)
        {
            Vector2 other = new(-axis.y, axis.x);
            Vector2 c00 = centerM - axis * half - other * halfOther, c10 = centerM + axis * half - other * halfOther, c11 = centerM + axis * half + other * halfOther, c01 = centerM - axis * half + other * halfOther;
            Vector3 V(Vector2 p, float y) => new(p.x, y, p.y);
            Vector3 N(Vector2 n) => new(n.x, 0f, n.y);
            b.Face(V(c00, y0), V(c10, y0), V(c10, y1), V(c00, y1), N(-other));
            b.Face(V(c10, y0), V(c11, y0), V(c11, y1), V(c10, y1), N(axis));
            b.Face(V(c11, y0), V(c01, y0), V(c01, y1), V(c11, y1), N(other));
            b.Face(V(c01, y0), V(c00, y0), V(c00, y1), V(c01, y1), N(-axis));
            b.Face(V(c00, y1), V(c10, y1), V(c11, y1), V(c01, y1), Vector3.up);
        }

        private const float RampCurbOuter = CityEntrances.RampCurbOuter, RampSlopeEnd = CityEntrances.RampSlopeEnd;

        private sealed class Builder
        {
            private readonly List<Vector3> vertices = new();
            private readonly List<int> triangles = new();
            private readonly bool solid;
            /// <summary>solid = 옆면이 있는 층(차단봉 · 표지판) — 법선을 면마다 다시 계산한다(평평한 판 층은 위 법선 하나).</summary>
            public Builder(bool solid = false) { this.solid = solid; }

            /// <summary>네모 하나 — 바깥(outward) 쪽이 앞면이 되게 감는다.</summary>
            public void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0f) { (b, d) = (d, b); }
                int i = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
                i = vertices.Count;
                vertices.Add(a); vertices.Add(c); vertices.Add(d);
                triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
            }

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
                mesh.SetTriangles(triangles, 0);
                if (solid) mesh.RecalculateNormals();
                else
                {
                    var normals = new Vector3[vertices.Count];
                    for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
                    mesh.SetNormals(normals);
                }
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }
    }
}
