using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Bushfire.Sim;

namespace Bushfire.Render
{
    /// <summary>
    /// 얇은 표시(선·원·테두리·점선)를 3D 리본으로 그린다.
    ///
    /// 왜 텍스처에서 옮겼나 — 격자 텍스처는 200×200으로 셀 하나가 텍셀 하나다.
    /// 즉 텍스처에 그은 선은 굵기가 <b>20m로 고정</b>이고, 화면에서는 확대할수록
    /// 두꺼워진다. 화면 세로 6셀이면 1080p에서 180px — 선이 아니라 띠가 된다.
    ///
    ///   화면 세로   셀당 픽셀   텍스처 선 굵기
    ///     6셀        180px        180px
    ///    48셀       22.5px       22.5px
    ///   220셀        4.9px        4.9px
    ///
    /// 3D로 옮기면 굵기를 월드 단위로 정할 수 있고, 그 월드 굵기를 매 프레임
    /// 확대도에서 되계산하면 화면에서 일정하게 보인다. 점선의 마디 길이도 같다.
    ///
    /// 리본은 지형을 따라간다. 꼭짓점마다 그 자리의 지표 높이를 읽어 얹으므로
    /// 경사에서 묻히거나 뜨지 않는다. 과장 0.1이라 거의 평지지만 실제 고도는
    /// 1,000m까지 가므로 한 높이로 깔면 어긋난다.
    ///
    /// <b>면으로 칠하는 것(위험 구역·지형색·소방서 채움)은 여전히 텍스처다.</b>
    /// 면은 셀 해상도로 충분하고 리본으로 옮기면 삼각형만 는다.
    ///
    /// 감는 방향은 <see cref="Quad"/> 한 곳에서만 정해진다. 예전에 원을 안쪽부터
    /// 넣어 법선이 -Y가 되는 바람에 위에서 볼 때 통째로 컬링된 적이 있다
    /// (Probe Meshes에서 "꼭대기면이아래향함 116/116"). 지금은 원·사각형·경로가
    /// 전부 같은 폴리라인 경로를 지나므로 한 군데만 맞으면 전부 맞는다.
    /// </summary>
    public class OverlayLines
    {
        /// <summary>지표에서 이만큼 띄운다(m). 지형과 같은 높이면 z-파이팅이 난다.</summary>
        private const float GroundBias = 0.6f;

        /// <summary>
        /// 층 하나당 더 띄우는 높이(m).
        ///
        /// 표시끼리 겹치면 같은 높이에서 z-파이팅이 난다. 텍스처에서는 나중에
        /// 칠한 것이 이겼으므로 그때의 순서를 높이로 옮겼다. 기울기 75도에서
        /// 0.1m는 화면에서 0.027m 밀릴 뿐이라 어긋나 보이지 않는다.
        /// </summary>
        private const float LayerStep = 0.1f;

        /// <summary>선을 지형에 맞춰 잘게 쪼갤 때의 간격(셀).</summary>
        private const float SampleStepCells = 1f;

        /// <summary>원을 몇 조각으로 그릴지. 48이면 최대 확대에서도 각이 안 보인다.</summary>
        private const int RingSegments = 48;

        // ── 층 (텍스처에 칠하던 순서 그대로. 클수록 위) ─────────────
        //
        // <b>번호를 한 칸씩 밀었다</b> — 밑그림자를 소방서 바로 위에 끼우면서다.
        // 값을 직접 쓰는 곳은 없고 전부 이 이름으로만 부르므로(FireGridRenderer
        // 10곳 · SimBench 7곳) 미는 것 자체는 무해하다. 다만 <b>같은 번호를 둘이
        // 나눠 쓰면 안 된다</b> — 같은 높이의 리본 둘이 겹치면 z-파이팅이 난다.
        public const int LayerStation = 0;

        /// <summary>
        /// 유닛 밑그림자. <b>소방서 바로 위, 나머지 전부의 아래다.</b>
        /// 소방서와 번호를 나눠 쓰지 않는 이유가 있다 — 소방차는 소방서 안에서
        /// 시작하므로 <b>둘이 반드시 겹친다.</b>
        /// </summary>
        public const int LayerUnitShadow = 1;

        public const int LayerPlan = 2;
        public const int LayerAerialPlan = 3;
        public const int LayerPredicted = 4;
        public const int LayerRetardantPreview = 5;
        public const int LayerFirebreakPreview = 6;
        public const int LayerPath = 7;
        public const int LayerOrder = 8;
        public const int LayerSelection = 9;

        /// <summary>
        /// 물줄기. <b>가장 위다</b> — 이 층만 <b>행동이 지금 진행 중</b>이라는
        /// 뜻이라 다른 것에 가리면 안 된다. 아래 층은 소방서(0) · 밑그림자(1) ·
        /// 계획(2 · 3 · 5 · 6) · 예측(4) · 경로(7) · 명령 표식(8) · 선택(9)이고,
        /// <b>그중 어느 것도 「지금 물이 나가는 중」을 뜻하지 않는다.</b>
        /// </summary>
        public const int LayerSpray = 10;

        /// <summary>색 하나에 해당하는 리본 묶음. 색마다 드로우가 한 번 나간다.</summary>
        private class Ribbon
        {
            public readonly List<Vector3> verts = new();
            public readonly List<int> tris = new();
            public Material material;
            public Mesh mesh;

            public void Clear()
            {
                verts.Clear();
                tris.Clear();
            }
        }

        private readonly Dictionary<Color32, Ribbon> ribbons = new();
        private Ribbon garageRoad;
        private readonly List<Vector2> garageRoadUvs = new();

        // 폴리라인을 만드는 동안 쓰는 작업 버퍼. 매 프레임 새로 할당하면
        // 경로가 긴 판에서 GC가 튄다.
        private readonly List<Vector2> points = new();
        private readonly List<float> cumulative = new();

        /// <summary>
        /// <see cref="PointAt"/>가 직전에 멈춘 구간. 호 길이는 앞으로만 가므로
        /// 여기서 이어 가면 된다.
        ///
        /// 매번 0부터 훑었더니 373칸 경로에서 O(n²)가 됐다 — 그것만으로
        /// 0.655ms였다. 짧은 경로에서는 안 보이다가 맵을 가로지를 때 튄다.
        /// </summary>
        private int cursor;

        private FirePalette palette;
        private SimConfig config;
        private FireGrid grid;
        private Transform terrain;
        private System.Func<float, float, float> surfaceHeight;
        private Shader shader;

        private Camera activeCamera;
        private float halfWidthCells;

        /// <summary>화면 1픽셀이 몇 셀인지의 절반. <see cref="Width"/>가 이걸 곱한다.</summary>
        private float halfWidthPerPixel;
        private float dashCells;
        private float layerLift;

        /// <summary>직전 프레임에 그린 삼각형 수. 진단이 읽는다.</summary>
        public int Triangles { get; private set; }

        /// <summary>직전 프레임의 드로우 횟수(= 쓰인 색 수).</summary>
        public int DrawCalls { get; private set; }

        /// <summary>직전에 쓴 선 굵기(m). 확대도에서 되계산한 값이다.</summary>
        public float LastWorldWidth { get; private set; }

        /// <summary>
        /// 배치모드 측정용 화면 세로(px). 0이면 <see cref="Screen.height"/>를 쓴다.
        ///
        /// 화면이 없는 배치모드에서는 Screen.height를 믿을 수 없다. 그대로 두면
        /// 점선 마디가 터무니없이 잘게 쪼개져 <b>비용 측정이 부풀려진다</b> —
        /// 계기가 측정 대상을 건드리는 그 함정이다.
        /// </summary>
        public float ScreenHeightOverride { get; set; }

        public bool Ready => palette != null && config != null && shader != null;

        /// <summary>진단이 리본 메시를 훑어볼 수 있게. 직전 프레임에 만든 것이다.</summary>
        public IEnumerable<(string name, Mesh mesh)> DebugMeshes()
        {
            int index = 0;
            foreach (Ribbon ribbon in ribbons.Values)
                yield return ($"리본{index++}", ribbon.mesh);
            if (garageRoad != null) yield return ("차고 연결로", garageRoad.mesh);
        }

        /// <summary>색별로 만든 리본 메시·재질을 소유자가 씬을 떠날 때 해제한다.</summary>
        public void Dispose()
        {
            foreach (Ribbon ribbon in ribbons.Values)
            {
                Release(ribbon.mesh);
                Release(ribbon.material);
            }
            ribbons.Clear();
            Release(garageRoad?.mesh);
            garageRoad = null;
            garageRoadUvs.Clear();
            points.Clear();
            cumulative.Clear();
            palette = null;
            config = null;
            grid = null;
            terrain = null;
            surfaceHeight = null;
            shader = null;
            activeCamera = null;
            Triangles = DrawCalls = 0;
        }

        private static void Release(UnityEngine.Object owned)
        {
            if (owned == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(owned);
            else UnityEngine.Object.DestroyImmediate(owned);
        }

        public void Bind(FirePalette firePalette, SimConfig simConfig, FireGrid fireGrid,
                         Transform terrainTransform, System.Func<float, float, float> heightAt)
        {
            palette = firePalette;
            config = simConfig;
            grid = fireGrid;
            terrain = terrainTransform;
            surfaceHeight = heightAt;

            shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
        }

        /// <summary>
        /// 화면에서 일정한 굵기로 보이게 할 월드 굵기(m).
        ///
        /// 화면 중앙 축척을 쓴다 — 확대도의 정의가 그것이라 같은 기준을 써야
        /// 두 값이 어긋나지 않는다. 월드 굵기를 고정하면 확대에서 너무 굵고
        /// 축소에서 사라진다. 반대로 이렇게 두면 어느 확대도에서도 같은 픽셀이다.
        /// </summary>
        public float WorldWidthFor(float zoomCells, float screenHeightPixels)
        {
            float metresPerPixel = zoomCells * config.CellSizeMeters /
                                   Mathf.Max(1f, screenHeightPixels);

            return config.OverlayLineWidthPixels * metresPerPixel;
        }

        // ── 프레임 ──────────────────────────────────────────────────

        /// <summary>이번 프레임에 그릴 것을 모으기 시작한다.</summary>
        public void Begin(Camera camera, float zoomCells)
        {
            Triangles = 0;
            DrawCalls = 0;
            activeCamera = camera;

            if (!Ready || camera == null) return;

            foreach (Ribbon ribbon in ribbons.Values) ribbon.Clear();
            garageRoad?.Clear();
            garageRoadUvs.Clear();

            float screenHeight = ScreenHeightOverride > 0f
                ? ScreenHeightOverride
                : Mathf.Max(1f, Screen.height);

            LastWorldWidth = WorldWidthFor(zoomCells, screenHeight);

            // 셀 단위로 미리 바꿔 둔다. 꼭짓점마다 나누면 같은 나눗셈을 수만 번 한다.
            halfWidthPerPixel = zoomCells / (2f * screenHeight);
            halfWidthCells = config.OverlayLineWidthPixels * halfWidthPerPixel;
            dashCells = config.OverlayDashPixels * zoomCells / screenHeight;

            layerLift = 0f;
        }

        /// <summary>다음 표시들이 놓일 층. 클수록 위에 온다.</summary>
        public void Layer(int index) => layerLift = index * LayerStep;

        /// <summary>
        /// 다음 표시들의 선 굵기(화면 픽셀). <see cref="Layer"/>와 같은 모양의
        /// 세터다 — <b>부른 뒤로 계속 걸리므로 쓴 자리에서 되돌려야 한다</b>
        /// (<see cref="WidthDefault"/>). <see cref="Begin"/>이 프레임마다
        /// 애셋 값으로 되돌리므로 빠뜨려도 다음 프레임에는 낫는다.
        ///
        /// <b>이 축은 여태 아무 뜻도 안 쓰고 있었다.</b> 굵기가
        /// <c>Begin</c>에서 프레임당 한 번 정해지는 전역이라 모든 리본이 같은
        /// 3px였다. 그래서 <b>충돌할 것이 없는 유일한 「연하게」 축</b>이다 —
        /// 아래 <see cref="For"/> 주석에 왜 알파도 흐림도 못 쓰는지 적어 뒀다.
        /// </summary>
        public void Width(float pixels) =>
            halfWidthCells = Mathf.Max(0.1f, pixels) * halfWidthPerPixel;

        /// <summary>굵기를 애셋 기본값(<c>OverlayLineWidthPixels</c>)으로 되돌린다.</summary>
        public void WidthDefault() => Width(config.OverlayLineWidthPixels);

        /// <summary>모은 것을 그린다.</summary>
        public void End()
        {
            if (!Ready || activeCamera == null) return;

            if (garageRoad != null) DrawRibbon(garageRoad, terrainSurface: true);
            foreach (Ribbon ribbon in ribbons.Values) DrawRibbon(ribbon, terrainSurface: false);
        }

        private void DrawRibbon(Ribbon ribbon, bool terrainSurface)
        {
            ribbon.mesh.Clear();
            if (ribbon.verts.Count == 0) return;

            ribbon.mesh.SetVertices(ribbon.verts);
            ribbon.mesh.SetTriangles(ribbon.tris, 0);
            if (terrainSurface)
            {
                ribbon.mesh.SetUVs(0, garageRoadUvs);
                ribbon.mesh.RecalculateNormals();
            }
            ribbon.mesh.RecalculateBounds();
            Triangles += ribbon.tris.Count / 3;
            DrawCalls++;

            var parameters = new RenderParams(ribbon.material)
            {
                camera = activeCamera,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = terrainSurface,
                worldBounds = ribbon.mesh.bounds,
            };
            Graphics.RenderMesh(parameters, ribbon.mesh, 0,
                                terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity);
        }

        // ── 모양 ────────────────────────────────────────────────────

        /// <summary>유닛에 붙는 작은 원. "선택됨"만 뜻한다.</summary>
        public void AddRing(Color32 color, Vector2 centre, float radiusCells, float floor = float.NegativeInfinity, int segments = RingSegments)
        {
            if (!Ready) return;
            Ribbon ribbon = For(color);
            Vector2 previous = centre + Vector2.right * radiusCells;
            for (int i = 1; i <= segments; i++)
            {
                float angle = i / (float)segments * Mathf.PI * 2f;
                Vector2 next = centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radiusCells;
                Span(ribbon, previous, next, floor);
                previous = next;
            }
        }

        /// <summary>셀 하나를 감싸는 정사각 테두리. 예전 DrawSquareOutline과 같은 크기다.</summary>
        public void AddSquareOutline(Color32 color, Vector2Int cell, float sizeCells)
        {
            var centre = new Vector2(cell.x + 0.5f, cell.y + 0.5f);
            Vector2 size = Vector2.one * sizeCells;
            AddRectOutline(color, new Rect(centre - size * 0.5f, size));
        }

        public void AddRectOutline(Color32 color, Rect bounds)
        {
            if (!Ready) return;

            points.Clear();
            points.Add(bounds.min);
            points.Add(new Vector2(bounds.xMax, bounds.yMin));
            points.Add(bounds.max);
            points.Add(new Vector2(bounds.xMin, bounds.yMax));
            points.Add(bounds.min);

            Emit(color, solid: true);
        }

        /// <summary>
        /// 셀 목록을 잇는 선. <paramref name="head"/>가 있으면 거기서 시작한다.
        ///
        /// <paramref name="lane"/>이면 좌측통행 차선으로 민다. 차를 미는 것과
        /// 같은 <see cref="RoadLanes"/>를 쓴다 — 따로 계산하면 선과 차가 어긋난다.
        /// </summary>
        public void AddCellPath(Color32 color, IReadOnlyList<Vector2Int> cells, int startIndex,
                                Vector2? head = null, bool lane = false, bool dashed = false)
        {
            if (!Ready || cells == null) return;

            points.Clear();
            if (head.HasValue) points.Add(head.Value);

            for (int i = Mathf.Max(0, startIndex); i < cells.Count; i++)
                points.Add(new Vector2(cells[i].x + 0.5f, cells[i].y + 0.5f));

            if (points.Count < 2) return;

            if (lane) ApplyLane();

            Emit(color, solid: !dashed);
        }

        /// <summary>두 점을 잇는 선 하나.</summary>
        public void AddSegment(Color32 color, Vector2 from, Vector2 to)
        {
            if (!Ready) return;

            points.Clear();
            points.Add(from);
            points.Add(to);

            Emit(color, solid: true);
        }

        public void AddGarageConnector(Material terrainMaterial, Game.FireStation garage, float widthCells)
        {
            if (!Ready || terrainMaterial == null || !garage.NeedsConnector) return;

            if (garageRoad == null)
            {
                garageRoad = new Ribbon { mesh = new Mesh { name = "GarageAccessRibbon" } };
                garageRoad.mesh.MarkDynamic();
            }
            garageRoad.material = terrainMaterial;
            float previousWidth = halfWidthCells;
            halfWidthCells = widthCells * 0.5f;
            Vector2 entrance = (Vector2)garage.EntranceCell + Vector2.one * 0.5f;
            points.Clear();
            points.Add(new Vector2(entrance.x, garage.GarageBounds.yMin));
            foreach (Vector2Int cell in garage.AccessPath)
                points.Add((Vector2)cell + Vector2.one * 0.5f);
            for (int i = 1; i < points.Count; i++)
                Span(garageRoad, points[i - 1], points[i]);

            // 사각 접합부를 채워 직각 코너 바깥쪽이 비지 않게 한다.
            Vector2 half = Vector2.right * halfWidthCells;
            for (int i = 1; i < points.Count - 1; i++)
                if (Vector2.Dot((points[i] - points[i - 1]).normalized, (points[i + 1] - points[i]).normalized) < 0.5f)
                    Quad(garageRoad, points[i] - half, points[i] + half);

            // 지형 재질로 합류한 도로 픽셀을 읽는다. 분석 모드의 도로색도 같이 바뀐다.
            Vector2 join = points[points.Count - 1];
            var uv = new Vector2(join.x / grid.Width, join.y / grid.Height);
            while (garageRoadUvs.Count < garageRoad.verts.Count) garageRoadUvs.Add(uv);
            halfWidthCells = previousWidth;
        }

        /// <summary>
        /// 폴리라인 전체를 좌측통행 차선으로 민다.
        ///
        /// 각 점의 진행 방향은 앞뒤 이웃에서 낸다. 그 점 하나의 방향만 쓰면
        /// 모서리에서 방향이 홱 꺾여 선이 튄다.
        /// </summary>
        private void ApplyLane()
        {
            int count = points.Count;

            for (int i = 0; i < count; i++)
            {
                Vector2 before = points[Mathf.Max(0, i - 1)];
                Vector2 after = points[Mathf.Min(count - 1, i + 1)];

                points[i] += RoadLanes.Offset(grid, config, points[i], after - before);
            }
        }

        // ── 리본 만들기 ─────────────────────────────────────────────

        /// <summary>
        /// <see cref="points"/>에 담긴 폴리라인을 리본으로 바꿔 넣는다.
        ///
        /// 점선은 호 길이로 끊는다. 마디 길이가 셀 단위로 이미 확대도에 맞춰져
        /// 있으므로 화면에서 일정하게 보인다. 셀 개수로 끊으면(예전 텍스처 방식)
        /// 확대할수록 마디가 길어진다.
        /// </summary>
        private void Emit(Color32 color, bool solid)
        {
            if (points.Count < 2) return;

            Ribbon ribbon = For(color);

            // 실선은 호 길이를 잴 필요가 없다. 원래 점들을 그대로 이으면 된다.
            // 호 길이로 되짚으면 같은 점을 다시 계산하느라 경로가 길수록 비싸진다.
            if (solid)
            {
                for (int i = 1; i < points.Count; i++) Span(ribbon, points[i - 1], points[i]);
                return;
            }

            cumulative.Clear();
            cumulative.Add(0f);
            cursor = 1;

            float total = 0f;
            for (int i = 1; i < points.Count; i++)
            {
                total += Vector2.Distance(points[i - 1], points[i]);
                cumulative.Add(total);
            }

            if (total < 0.0001f) return;

            float dash = Mathf.Max(0.05f, dashCells);
            float gap = dash * 0.5f;   // 예전 텍스처 점선의 2:1 비율을 지킨다

            for (float s = 0f; s < total; s += dash + gap)
                EmitRange(ribbon, s, Mathf.Min(s + dash, total));
        }

        private void EmitRange(Ribbon ribbon, float from, float to)
        {
            float length = to - from;
            if (length < 0.0001f) return;

            int steps = Mathf.Max(1, Mathf.CeilToInt(length / SampleStepCells));

            Vector2 previous = PointAt(from);

            for (int i = 1; i <= steps; i++)
            {
                Vector2 next = PointAt(Mathf.Lerp(from, to, i / (float)steps));
                Quad(ribbon, previous, next);
                previous = next;
            }
        }

        /// <summary>
        /// 점 두 개를 잇는다. 한 칸보다 길면 지형을 따라가도록 쪼갠다 —
        /// 한 조각으로 그으면 능선을 가로지를 때 가운데가 땅에 묻힌다.
        /// </summary>
        private void Span(Ribbon ribbon, Vector2 from, Vector2 to, float floor = float.NegativeInfinity)
        {
            float length = Vector2.Distance(from, to);
            if (length < 0.0001f) return;

            int steps = Mathf.Max(1, Mathf.CeilToInt(length / SampleStepCells));

            if (steps == 1)
            {
                Quad(ribbon, from, to, floor);
                return;
            }

            Vector2 previous = from;

            for (int i = 1; i <= steps; i++)
            {
                Vector2 next = Vector2.Lerp(from, to, i / (float)steps);
                Quad(ribbon, previous, next, floor);
                previous = next;
            }
        }

        /// <summary>폴리라인 위에서 호 길이 <paramref name="s"/>인 지점.</summary>
        private Vector2 PointAt(float s)
        {
            int last = cumulative.Count - 1;

            if (s <= 0f) return points[0];
            if (s >= cumulative[last]) return points[last];

            // 앞으로만 가는 것이 보통이지만, 뒤로도 물러설 수 있게 해 둔다 —
            // 부르는 쪽 순서에 기대면 언젠가 조용히 틀린 점을 낸다.
            cursor = Mathf.Clamp(cursor, 1, last);
            while (cursor < last && cumulative[cursor] < s) cursor++;
            while (cursor > 1 && cumulative[cursor - 1] > s) cursor--;

            float span = cumulative[cursor] - cumulative[cursor - 1];
            float t = span > 0.0001f ? (s - cumulative[cursor - 1]) / span : 0f;

            return Vector2.Lerp(points[cursor - 1], points[cursor], t);
        }

        /// <summary>
        /// 선분 하나를 사각형으로. <b>감는 방향은 여기서만 정해진다.</b>
        ///
        /// 넣는 순서는 (오른쪽뒤, 왼쪽뒤, 왼쪽앞, 오른쪽앞)이고 법선이 +Y다.
        /// 뒤집으면 위에서 볼 때 컬링되어 통째로 안 보인다 — 실제로 겪었다.
        /// </summary>
        private void Quad(Ribbon ribbon, Vector2 from, Vector2 to, float floor = float.NegativeInfinity)
        {
            Vector2 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.000001f) return;

            Vector2 direction = delta / length;
            var side = new Vector2(-direction.y, direction.x) * halfWidthCells;

            int at = ribbon.verts.Count;

            ribbon.verts.Add(PointOnLayer(from - side, layerLift, floor));
            ribbon.verts.Add(PointOnLayer(from + side, layerLift, floor));
            ribbon.verts.Add(PointOnLayer(to + side, layerLift, floor));
            ribbon.verts.Add(PointOnLayer(to - side, layerLift, floor));

            ribbon.tris.Add(at); ribbon.tris.Add(at + 1); ribbon.tris.Add(at + 2);
            ribbon.tris.Add(at); ribbon.tris.Add(at + 2); ribbon.tris.Add(at + 3);
        }

        /// <summary>
        /// 격자 좌표가 어느 층의 리본에서 실제로 놓이는 자리(지형 로컬, m).
        /// 진단이 「고리 중심이 화면 어디에 찍히나」를 그리는 쪽과 같은 식으로 내려고
        /// 쓴다 — 따로 계산하면 다른 것을 재게 된다.
        /// </summary>
        public Vector3 WorldPointOnLayer(Vector2 cell, int layer) =>
            PointOnLayer(cell, layer * LayerStep);

        private Vector3 PointOnLayer(Vector2 cell, float lift, float floor = float.NegativeInfinity)
        {
            float cellSize = config.CellSizeMeters;
            float y = surfaceHeight != null ? surfaceHeight(cell.x, cell.y) : 0f;

            return new Vector3(cell.x * cellSize,
                               Mathf.Max(y, floor) + GroundBias + lift,
                               cell.y * cellSize);
        }

        /// <summary>
        /// 색 하나에 붙는 리본·재질을 찾거나 만든다.
        ///
        /// ── <b>「연하게」를 알파로 내려는 사람에게</b> ────────────────────
        /// <b>알파는 여기서 아무 일도 안 한다.</b> 재질이
        /// <c>URP/Unlit</c>의 <b>불투명</b> 변종이고 <c>_BaseColor</c> 하나만
        /// 세운다 — <c>_Surface</c>·<c>_Blend</c>·<c>_ZWrite</c>·
        /// <c>renderQueue</c>를 아무것도 안 건드리므로 알파가 버려진다.
        /// 더 나쁜 것은 <b>사전 키가 <c>Color32</c>라 알파만 다른 색이 재질과
        /// 드로우콜을 하나 더 만든다</b>는 것이다 — 화면은 그대로인데 비용만 는다.
        /// 투명으로 돌리려면 표면 설정 넷에 렌더 순서까지 붙고, 그러면 겹친
        /// 리본이 서로 비쳐 두 번 어두워진다.
        ///
        /// <b>흐림(<c>FirePalette.Fade</c>)도 못 쓴다.</b> 그건 알파가 아니라
        /// 배경색 쪽으로 섞는 것인데, 쓰이는 네 자리가 전부 <b>계획·후보·빈 것</b>
        /// 이라(지연제 계획 경로 · 목표 후보 셀 · 빈 급수점 · 분석 뷰 지형)
        /// 표시 언어에서 <b>「아직 아니거나 비어 있음」</b>을 뜻한다.
        /// 지금 일어나는 것에 씌우면 뜻이 충돌한다.
        ///
        /// <b>그래서 남는 축은 굵기다</b> — <see cref="Width"/>를 볼 것.
        /// </summary>
        private Ribbon For(Color32 color)
        {
            if (ribbons.TryGetValue(color, out Ribbon ribbon)) return ribbon;

            var material = new Material(shader) { name = $"Overlay_{color}" };
            material.SetColor("_BaseColor", color);

            ribbon = new Ribbon { material = material, mesh = new Mesh { name = "OverlayRibbon" } };
            ribbon.mesh.MarkDynamic();

            ribbons[color] = ribbon;
            return ribbon;
        }
    }
}
