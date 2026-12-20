using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 모델 덧붙임 자리 계산(2026-12-20 · 5단계) — 굽기(<see cref="MeshyDecalBake"/>)와 검사(<c>Probe OSM Model Decals</c>)가 같이 부르는 계산만 모았다.
    /// 입력은 모델 좌표 삼각형 목록과 수치뿐이라(편집기 API · 그래픽 장치를 안 쓴다) 유니티 없이도 같은 코드를 돌려 볼 수 있다.
    ///
    /// 재는 법 — 면마다 「깊이 지도」: 경계 상자 바깥에서 안쪽으로 평행 광선을 격자(가로 · 세로 <see cref="MapStep"/>)로 쏜 것과 같은 값을
    /// 삼각형을 그 면에 내리찍어(래스터) 한 번에 만든다(칸 가운데에서 가장 바깥 표면의 깊이). 주 벽면 = 깊이 최빈값(<see cref="PlaneBin"/> 구간).
    ///   문(문이 안 그려진 모델 · 정면 · 모델 X = 0) — 문틀 자리에서 가장 바깥 표면에 붙인다. 문틀은 그 자리의 가장 깊은 표면까지 닿는 상자라
    ///     발코니 · 들어간 창 띠 앞에서도 허공에 뜨지 않는다. 1층이 기둥뿐(필로티)이면 정면 기둥 앞면 깊이에 세우고 높이는 위층 바닥 밑까지.
    ///   창(밋밋한 면) — 주 벽면이 가로로 길게 이어진 높이 띠를 층수로 나눠 층마다, 평평한 구간마다 칸 간격으로 놓는다. 창 자리의 깊이가 고르지 않으면 안 단다.
    ///   난간(평지붕 + 밋밋한 면) — 그 면의 지붕 가장자리를 따라. 지붕 가장자리가 안쪽보다 <see cref="ExistingParapetMeters"/> 이상 높으면 이미 난간이 있는 모델이라 안 단다.
    /// </summary>
    public static class MeshyDecalPlanner
    {
        /// <summary>굽기가 <c>SimConfig</c>에서 읽어 넘기는 수치(m).</summary>
        public struct Settings
        {
            public float DoorWidth, DoorHeight, CanopyDepth;
            public float WindowWidth, WindowHeight, WindowSill, WindowSpacing, WindowEdge;
            public float FloorMeters;
            public float ParapetHeight, ParapetThickness;
        }

        // ── 굽기 안의 고정값(임시 · 재는 격자와 판정 여유) ──────────────
        /// <summary>깊이 지도 칸(m) — 창 · 난간. 문은 더 촘촘하게.</summary>
        public const float MapStep = .25f, DoorMapStep = .125f;
        /// <summary>주 벽면을 고르는 깊이 구간(m) · 벽으로 치는 여유(주 벽면 ±) · 창 자리 안 깊이 차 한도.</summary>
        public const float PlaneBin = .1f, WallTolerance = .1f, FlatTolerance = .1f;
        /// <summary>창틀 두께(창 둘레로 나오는 폭 m) · 창틀 · 창 유리를 벽(그 자리 가장 바깥 표면)에서 띄우는 거리.</summary>
        public const float WindowFrameMargin = .08f, WindowFrameOffset = .03f, WindowGlassOffset = .07f;
        /// <summary>문틀 · 유리문을 벽에서 띄우는 거리 · 문틀이 문 둘레로 나오는 폭 · 차양이 문보다 넓은 폭(한쪽) · 차양 두께 — 돌출 건물 문(<c>ExtrudedBuildings.AppendDoors</c>)과 같은 값.</summary>
        public const float DoorFrameOffset = .05f, DoorGlassOffset = .09f, DoorFrameMargin = .15f, DoorFrameRise = .1f, CanopyOverhang = .4f, CanopyThickness = .15f, CanopyRise = .15f;
        /// <summary>문틀 상자가 뒤로 닿는 가장 먼 거리(m · 발코니 · 들어간 창 띠) · 필로티에 세운 문틀의 두께.</summary>
        public const float DoorBoxMaxDepth = 2.5f, PilotiFrameDepth = .2f;
        /// <summary>필로티 판정 — 문 자리 아래쪽(이 높이까지)의 이 비율 이상이 뚫려 있으면 1층이 기둥뿐이다. 문 높이는 이보다 낮아지지 않는다.</summary>
        public const float OpenCheckHeight = 1.5f, OpenFraction = .8f, MinDoorHeight = 1.2f;
        /// <summary>벽 띠 — 한 줄의 벽 칸 수가 가장 넓은 줄의 이 비율 이상이면 벽 줄 · 이보다 낮은 띠는 층으로 안 친다.</summary>
        public const float WallRowFraction = .6f, MinBandMeters = 1.8f;
        /// <summary>지붕 가장자리가 안쪽보다 이만큼 높으면 이미 난간(테두리)이 있는 모델.</summary>
        public const float ExistingParapetMeters = .25f;

        /// <summary>
        /// 층수 — 그림(<c>MeshyDoorShots</c> · captures6/doors)에서 읽은 값. 밋밋한 면이 있는 모델만 적는다(벽 높이만으로는 2층 타운하우스 8m가 3층으로 나온다).
        /// 표에 없으면 0 — 벽 띠 높이 ÷ <see cref="Settings.FloorMeters"/>를 반올림한다.
        /// </summary>
        public static int StoreysOf(string modelId) => modelId switch
        {
            "house_1storey" => 1,
            "wooden_house" => 1,       // 높이 6m는 박공지붕까지 — 벽은 한 층
            "house_2storey" => 2,
            "townhouse_row" => 2,
            "villa_4f" => 4,           // 필로티 위 네 층
            "shop_lowrise" => 2,
            _ => 0,
        };

        // ═══ 깊이 지도 ═══════════════════════════════════════════════════════════

        /// <summary>깊이 지도를 내리찍는 방향 — 네 옆면은 <see cref="ModelSide"/>와 같은 번호, 5 = 위에서 아래(지붕).</summary>
        public enum Face { Front = 1, Back = 2, Right = 3, Left = 4, Top = 5 }

        /// <summary>모델 좌표 → 면 좌표(u 가로 · v 세로 · d 바깥으로 갈수록 큰 깊이). 옆면은 v = 모델 Y, 지붕은 u = X · v = Z · d = Y.</summary>
        public static void Project(Face face, Vector3 p, out float u, out float v, out float d)
        {
            switch (face)
            {
                case Face.Back: u = p.x; v = p.y; d = -p.z; break;
                case Face.Right: u = p.z; v = p.y; d = p.x; break;
                case Face.Left: u = p.z; v = p.y; d = -p.x; break;
                case Face.Top: u = p.x; v = p.z; d = p.y; break;
                default: u = p.x; v = p.y; d = p.z; break;
            }
        }

        public static Vector3 Unproject(Face face, float u, float v, float d) => face switch
        {
            Face.Back => new Vector3(u, v, -d),
            Face.Right => new Vector3(d, v, u),
            Face.Left => new Vector3(-d, v, u),
            Face.Top => new Vector3(u, d, v),
            _ => new Vector3(u, v, d),
        };

        public sealed class DepthMap
        {
            public const float None = float.NegativeInfinity;
            public readonly Face Face;
            public readonly float Step, UMin, VMin;
            public readonly int Width, Height;
            public readonly float[] Depth;

            public DepthMap(Face face, float step, float uMin, float vMin, int width, int height)
            {
                Face = face; Step = step; UMin = uMin; VMin = vMin; Width = width; Height = height;
                Depth = new float[Mathf.Max(0, width * height)];
                for (int k = 0; k < Depth.Length; k++) Depth[k] = None;
            }

            public float At(int i, int j) => i < 0 || j < 0 || i >= Width || j >= Height ? None : Depth[j * Width + i];
            public bool Hit(int i, int j) => At(i, j) > None;
            public float U(int i) => UMin + (i + .5f) * Step;
            public float V(int j) => VMin + (j + .5f) * Step;
            /// <summary>칸 가운데가 [lo, hi] 안에 드는 칸 번호 범위(없으면 first &gt; last).</summary>
            public void Columns(float lo, float hi, out int first, out int last)
            {
                first = Mathf.Max(0, Mathf.CeilToInt((lo - UMin) / Step - .5f - 1e-4f));
                last = Mathf.Min(Width - 1, Mathf.FloorToInt((hi - UMin) / Step - .5f + 1e-4f));
            }
            public void Rows(float lo, float hi, out int first, out int last)
            {
                first = Mathf.Max(0, Mathf.CeilToInt((lo - VMin) / Step - .5f - 1e-4f));
                last = Mathf.Min(Height - 1, Mathf.FloorToInt((hi - VMin) / Step - .5f + 1e-4f));
            }
        }

        /// <summary>
        /// 삼각형을 면에 내리찍어 칸 가운데마다 가장 바깥 깊이를 담는다. vLimit = 이 높이(v) 위는 안 잰다(문은 1층만 본다).
        /// </summary>
        public static DepthMap BuildMap(Vector3[] tri, Face face, float step, float vLimit = float.PositiveInfinity)
        {
            float uMin = float.MaxValue, uMax = float.MinValue, vMin = float.MaxValue, vMax = float.MinValue;
            foreach (Vector3 p in tri)
            {
                Project(face, p, out float u, out float v, out _);
                if (u < uMin) uMin = u;
                if (u > uMax) uMax = u;
                if (v < vMin) vMin = v;
                if (v > vMax) vMax = v;
            }
            if (tri.Length == 0) return new DepthMap(face, step, 0f, 0f, 0, 0);
            uMin = Mathf.Floor(uMin / step) * step;
            uMax = Mathf.Ceil(uMax / step) * step;
            vMin = Mathf.Floor(vMin / step) * step;
            vMax = Mathf.Min(Mathf.Ceil(vMax / step) * step, vMin + Mathf.Ceil((vLimit - vMin) / step) * step);
            int width = Mathf.Max(1, Mathf.RoundToInt((uMax - uMin) / step)), height = Mathf.Max(1, Mathf.RoundToInt((vMax - vMin) / step));
            var map = new DepthMap(face, step, uMin, vMin, width, height);
            float[] depth = map.Depth;
            for (int t = 0; t + 2 < tri.Length; t += 3)
            {
                Project(face, tri[t], out float u0, out float v0, out float d0);
                Project(face, tri[t + 1], out float u1, out float v1, out float d1);
                Project(face, tri[t + 2], out float u2, out float v2, out float d2);
                double den = ((double)v1 - v2) * ((double)u0 - u2) + ((double)u2 - u1) * ((double)v0 - v2);
                if (Math.Abs(den) < 1e-12) continue;   // 면과 나란한 삼각형(모서리로만 보인다)
                float loU = Mathf.Min(u0, Mathf.Min(u1, u2)), hiU = Mathf.Max(u0, Mathf.Max(u1, u2));
                float loV = Mathf.Min(v0, Mathf.Min(v1, v2)), hiV = Mathf.Max(v0, Mathf.Max(v1, v2));
                int i0 = Mathf.Max(0, Mathf.CeilToInt((loU - uMin) / step - .5f)), i1 = Mathf.Min(width - 1, Mathf.FloorToInt((hiU - uMin) / step - .5f));
                int j0 = Mathf.Max(0, Mathf.CeilToInt((loV - vMin) / step - .5f)), j1 = Mathf.Min(height - 1, Mathf.FloorToInt((hiV - vMin) / step - .5f));
                for (int j = j0; j <= j1; j++)
                {
                    double pv = vMin + (j + .5) * step;
                    for (int i = i0; i <= i1; i++)
                    {
                        double pu = uMin + (i + .5) * step;
                        double a = (((double)v1 - v2) * (pu - u2) + ((double)u2 - u1) * (pv - v2)) / den;
                        double b = (((double)v2 - v0) * (pu - u2) + ((double)u0 - u2) * (pv - v2)) / den;
                        double c = 1.0 - a - b;
                        if (a < -1e-6 || b < -1e-6 || c < -1e-6) continue;
                        float d = (float)(a * d0 + b * d1 + c * d2);
                        int k = j * width + i;
                        if (d > depth[k]) depth[k] = d;
                    }
                }
            }
            return map;
        }

        /// <summary>
        /// 깊이 최빈값(<see cref="PlaneBin"/> 구간 · 같은 수면 더 바깥 구간) → 그 구간 가운데 ±1.5구간 안 값들의 가운데값. 값이 없으면 NaN.
        /// </summary>
        public static float ModePlane(List<float> depths)
        {
            if (depths.Count == 0) return float.NaN;
            var bins = new Dictionary<int, int>();
            foreach (float d in depths)
            {
                int bin = Mathf.RoundToInt(d / PlaneBin);
                bins[bin] = bins.TryGetValue(bin, out int n) ? n + 1 : 1;
            }
            int best = int.MinValue, bestCount = -1;
            foreach (KeyValuePair<int, int> pair in bins)
                if (pair.Value > bestCount || (pair.Value == bestCount && pair.Key > best)) { best = pair.Key; bestCount = pair.Value; }
            float centre = best * PlaneBin;
            var near = new List<float>();
            foreach (float d in depths) if (Mathf.Abs(d - centre) <= PlaneBin * 1.5f) near.Add(d);
            near.Sort();
            return near[near.Count / 2];
        }

        // ═══ 계획 ═══════════════════════════════════════════════════════════════

        public sealed class Plan
        {
            public readonly string Id;
            public readonly List<ModelDecalPiece> Pieces = new();
            /// <summary>사람이 읽는 줄(굽기 로그 · 검사) — 무엇을 달았고 무엇을 왜 안 달았나.</summary>
            public readonly List<string> Notes = new();
            /// <summary>면별 창 수(밋밋한 면만 · 0도 적는다).</summary>
            public readonly Dictionary<ModelSide, int> Windows = new();
            public bool Door, Piloti;
            public int Parapets;

            public Plan(string id) { Id = id; }
            public ModelDecalModel ToModel() => new() { id = Id, pieces = Pieces.ToArray() };
        }

        private static readonly ModelSide[] Sides = { ModelSide.Front, ModelSide.Back, ModelSide.Right, ModelSide.Left };

        public static Plan PlanModel(string id, ModelDoorInfo info, Vector3[] tri, Settings s)
        {
            var plan = new Plan(id);
            if (tri == null || tri.Length < 3) { plan.Notes.Add("삼각형 없음"); return plan; }
            if (!info.HasDoor) PlanDoor(plan, tri, s);
            var walls = new Dictionary<ModelSide, Wall>();
            foreach (ModelSide side in Sides)
            {
                if (!info.IsBlank(side)) continue;
                Wall wall = MeasureWall(tri, side);
                walls[side] = wall;
                PlanWindows(plan, side, wall, s);
            }
            if (info.FlatRoof && info.BlankSides != 0) PlanParapets(plan, tri, walls, s);
            return plan;
        }

        private static ModelDecalPiece Piece(string kind, ModelSide side, float u, float v, float d, float width, float height, float depth) => new()
        {
            kind = kind,
            side = ModelDoors.SideName(side),
            center = Unproject((Face)(int)side, u, v, d),
            size = new Vector3(width, height, depth),
        };

        // ── 문 ────────────────────────────────────────────────────────

        private static void PlanDoor(Plan plan, Vector3[] tri, Settings s)
        {
            const ModelSide side = ModelSide.Front;
            float half = s.DoorWidth * .5f, frameHalf = half + DoorFrameMargin, canopyHalf = half + CanopyOverhang;
            DepthMap map = BuildMap(tri, Face.Front, DoorMapStep, s.DoorHeight + 3f);
            float top = float.MinValue;
            foreach (Vector3 p in tri) if (p.y > top) top = p.y;

            // 문 둘레(차양 폭 · 문 높이 + 1.5m)의 가장 바깥 표면 — 「가깝다 / 뚫렸다」를 가르는 기준.
            map.Columns(-canopyHalf, canopyHalf, out int ca, out int cb);
            map.Rows(0f, s.DoorHeight + 1.5f, out int ra, out int rb);
            float reference = DepthMap.None;
            for (int j = ra; j <= rb; j++)
                for (int i = ca; i <= cb; i++) reference = Mathf.Max(reference, map.At(i, j));
            if (reference <= DepthMap.None) { plan.Notes.Add("문: 정면 가운데에 표면이 없다 — 못 단다"); return; }
            bool Near(int i, int j) => map.At(i, j) >= reference - DoorBoxMaxDepth;

            map.Columns(-frameHalf, frameHalf, out int fa, out int fb);
            map.Rows(0f, OpenCheckHeight, out int oa, out int ob);
            int open = 0, total = 0;
            for (int j = oa; j <= ob; j++)
                for (int i = fa; i <= fb; i++) { total++; if (!Near(i, j)) open++; }
            bool piloti = total > 0 && open >= OpenFraction * total;

            float height = Mathf.Min(s.DoorHeight, top - .2f), wall, back;
            if (piloti)
            {
                // 위층 바닥 밑(문 자리 줄의 절반 이상이 가까운 표면인 가장 낮은 줄)까지가 문틀.
                float clearance = s.DoorHeight + DoorFrameRise;
                map.Rows(MinDoorHeight, s.DoorHeight + DoorFrameRise, out int qa, out int qb);
                for (int j = qa; j <= qb; j++)
                {
                    int near = 0;
                    for (int i = fa; i <= fb; i++) if (Near(i, j)) near++;
                    if (near * 2 < fb - fa + 1) continue;
                    clearance = map.V(j) - map.Step * .5f;
                    break;
                }
                height = Mathf.Min(height, clearance - DoorFrameRise);
                // 정면 기둥 앞면 깊이 = 그 아래 줄들(정면 전체 폭)의 가까운 표면 최빈값.
                map.Rows(0f, clearance - map.Step, out int pa, out int pb);
                var columns = new List<float>();
                for (int j = pa; j <= pb; j++)
                    for (int i = 0; i < map.Width; i++) if (Near(i, j)) columns.Add(map.At(i, j));
                wall = ModePlane(columns);
                if (float.IsNaN(wall)) { plan.Notes.Add("문: 필로티인데 정면 기둥을 못 찾았다 — 못 단다"); return; }
                back = wall - PilotiFrameDepth;
            }
            else
            {
                map.Rows(0f, height + DoorFrameRise, out int ha, out int hb);
                wall = DepthMap.None;
                for (int j = ha; j <= hb; j++)
                    for (int i = fa; i <= fb; i++) wall = Mathf.Max(wall, map.At(i, j));
                if (wall <= DepthMap.None) { plan.Notes.Add("문: 문 자리에 표면이 없다 — 못 단다"); return; }
                // 문틀 상자는 문 자리의 가장 깊은 표면까지 — 한도보다 먼 칸(벽 밑 틈으로 건너편 벽이 보이는 칸 · 뚫린 칸)은 안 센다.
                back = wall;
                for (int j = ha; j <= hb; j++)
                    for (int i = fa; i <= fb; i++)
                    {
                        float d = map.At(i, j);
                        if (d >= wall - DoorBoxMaxDepth && d < back) back = d;
                    }
            }
            if (height < MinDoorHeight) { plan.Notes.Add($"문: 문 높이가 {F(height)}m뿐이라 못 단다"); return; }

            float front = wall + DoorFrameOffset, frameTop = height + DoorFrameRise;
            plan.Pieces.Add(Piece(ModelDecals.Frame, side, 0f, frameTop * .5f, (back + front) * .5f, frameHalf * 2f, frameTop, front - back));
            plan.Pieces.Add(Piece(ModelDecals.Glass, side, 0f, height * .5f, wall + DoorGlassOffset, half * 2f, height, 0f));
            float canopyBottom = Mathf.Min(height + CanopyRise, top - .2f - CanopyRise);
            plan.Pieces.Add(Piece(ModelDecals.Canopy, side, 0f, canopyBottom + CanopyThickness * .5f, front + s.CanopyDepth * .5f, canopyHalf * 2f, CanopyThickness, s.CanopyDepth));
            plan.Door = true;
            plan.Piloti = piloti;
            plan.Notes.Add($"문: 정면 X 0 · 벽 깊이 {F(wall)} · 문 {F(s.DoorWidth)} × {F(height)}m · 문틀 깊이 {F(front - back)}m" + (piloti ? " · 필로티(기둥 앞면 깊이 · 위층 바닥 밑까지)" : ""));
        }

        // ── 벽 ────────────────────────────────────────────────────────

        public sealed class Wall
        {
            public DepthMap Map;
            /// <summary>주 벽면 깊이(면 좌표 · 값이 없으면 NaN).</summary>
            public float Plane = float.NaN;
            /// <summary>벽 띠(줄 번호 first ~ last) — 주 벽면이 가로로 길게 이어진 높이 구간.</summary>
            public readonly List<(int First, int Last)> Bands = new();
            public bool OnPlane(int i, int j) => Mathf.Abs(Map.At(i, j) - Plane) <= WallTolerance;
        }

        public static Wall MeasureWall(Vector3[] tri, ModelSide side)
        {
            var wall = new Wall { Map = BuildMap(tri, (Face)(int)side, MapStep) };
            DepthMap map = wall.Map;
            var hits = new List<float>();
            foreach (float d in map.Depth) if (d > DepthMap.None) hits.Add(d);
            wall.Plane = ModePlane(hits);
            if (float.IsNaN(wall.Plane)) return wall;
            var rowCount = new int[map.Height];
            int widest = 0;
            for (int j = 0; j < map.Height; j++)
            {
                for (int i = 0; i < map.Width; i++) if (wall.OnPlane(i, j)) rowCount[j]++;
                widest = Mathf.Max(widest, rowCount[j]);
            }
            int minRows = Mathf.CeilToInt(MinBandMeters / map.Step - 1e-4f);
            for (int j = 0; j < map.Height;)
            {
                if (rowCount[j] < WallRowFraction * widest || rowCount[j] == 0) { j++; continue; }
                int first = j;
                while (j < map.Height && rowCount[j] >= WallRowFraction * widest && rowCount[j] > 0) j++;
                if (j - first >= minRows) wall.Bands.Add((first, j - 1));
            }
            return wall;
        }

        // ── 창 ────────────────────────────────────────────────────────

        private static void PlanWindows(Plan plan, ModelSide side, Wall wall, Settings s)
        {
            plan.Windows[side] = 0;
            string name = ModelDoors.SideName(side);
            DepthMap map = wall.Map;
            if (wall.Bands.Count == 0) { plan.Notes.Add($"창({name}): 평평한 벽 띠가 없다 — 못 단다"); return; }
            float totalHeight = 0f;
            foreach (var band in wall.Bands) totalHeight += (band.Last - band.First + 1) * map.Step;
            int storeys = StoreysOf(plan.Id);
            if (storeys <= 0) storeys = Mathf.Max(1, Mathf.RoundToInt(totalHeight / Mathf.Max(1f, s.FloorMeters)));
            int count = 0;
            var rowsUsed = new List<string>();
            foreach (var band in wall.Bands)
            {
                float bandBottom = map.VMin + band.First * map.Step, bandHeight = (band.Last - band.First + 1) * map.Step;
                // 띠 수 = 층수면 띠마다 한 층, 아니면 높이 비례(띠마다 적어도 한 층).
                int floors = wall.Bands.Count == storeys ? 1 : Mathf.Max(1, Mathf.RoundToInt(storeys * bandHeight / totalHeight));
                float floorHeight = bandHeight / floors;
                float windowHeight = Mathf.Min(s.WindowHeight, floorHeight * .5f);
                float sill = Mathf.Min(s.WindowSill, (floorHeight - windowHeight) * .6f);
                // 이 띠의 모든 층 창 높이에서 주 벽면인 칸 — 층끼리 창 줄이 맞게 한 번만 고른다.
                var usable = new bool[map.Width];
                for (int i = 0; i < map.Width; i++) usable[i] = true;
                for (int f = 0; f < floors; f++)
                {
                    float y0 = bandBottom + f * floorHeight + sill;
                    map.Rows(y0 - WindowFrameMargin, y0 + windowHeight + WindowFrameMargin, out int ja, out int jb);
                    for (int i = 0; i < map.Width; i++)
                        for (int j = ja; j <= jb && usable[i]; j++) if (!wall.OnPlane(i, j)) usable[i] = false;
                }
                for (int i = 0; i < map.Width;)
                {
                    if (!usable[i]) { i++; continue; }
                    int first = i;
                    while (i < map.Width && usable[i]) i++;
                    float ua = map.UMin + first * map.Step, ub = map.UMin + i * map.Step;
                    float room = ub - ua - 2f * s.WindowEdge;
                    if (room < s.WindowWidth) continue;
                    int across = Mathf.FloorToInt((room - s.WindowWidth) / s.WindowSpacing + 1e-4f) + 1;
                    for (int f = 0; f < floors; f++)
                    {
                        float y0 = bandBottom + f * floorHeight + sill, y1 = y0 + windowHeight;
                        for (int k = 0; k < across; k++)
                        {
                            float centre = (ua + ub) * .5f + (k - (across - 1) * .5f) * s.WindowSpacing;
                            if (!FlatDepth(map, centre - s.WindowWidth * .5f - WindowFrameMargin, centre + s.WindowWidth * .5f + WindowFrameMargin,
                                           y0 - WindowFrameMargin, y1 + WindowFrameMargin, out float outer)) continue;
                            plan.Pieces.Add(Piece(ModelDecals.WindowFrame, side, centre, (y0 + y1) * .5f, outer + WindowFrameOffset,
                                                  s.WindowWidth + 2f * WindowFrameMargin, windowHeight + 2f * WindowFrameMargin, 0f));
                            plan.Pieces.Add(Piece(ModelDecals.WindowGlass, side, centre, (y0 + y1) * .5f, outer + WindowGlassOffset, s.WindowWidth, windowHeight, 0f));
                            count++;
                        }
                        string row = $"{F(y0)}~{F(y1)}";
                        if (!rowsUsed.Contains(row)) rowsUsed.Add(row);
                    }
                }
            }
            plan.Windows[side] = count;
            plan.Notes.Add($"창({name}): {count}개 · 벽 깊이 {F(wall.Plane)} · 벽 띠 {wall.Bands.Count} · {storeys}층 · 창 높이(m) {string.Join(" / ", rowsUsed)}");
        }

        /// <summary>사각형 안 칸이 전부 표면에 맞았고 깊이 차가 <see cref="FlatTolerance"/> 안인가 — 맞으면 가장 바깥 깊이.</summary>
        public static bool FlatDepth(DepthMap map, float u0, float u1, float v0, float v1, out float outer)
        {
            outer = DepthMap.None;
            map.Columns(u0, u1, out int ia, out int ib);
            map.Rows(v0, v1, out int ja, out int jb);
            if (ia > ib || ja > jb) return false;
            float inner = float.MaxValue;
            for (int j = ja; j <= jb; j++)
                for (int i = ia; i <= ib; i++)
                {
                    float d = map.At(i, j);
                    if (d <= DepthMap.None) return false;
                    outer = Mathf.Max(outer, d);
                    inner = Mathf.Min(inner, d);
                }
            return outer - inner <= FlatTolerance;
        }

        // ── 난간 ──────────────────────────────────────────────────────

        private static void PlanParapets(Plan plan, Vector3[] tri, Dictionary<ModelSide, Wall> walls, Settings s)
        {
            DepthMap roof = BuildMap(tri, Face.Top, MapStep);
            var boxes = new List<(ModelSide Side, float U0, float U1, float Level, float Plane)>();
            foreach (ModelSide side in Sides)
            {
                if (!walls.TryGetValue(side, out Wall wall)) continue;
                string name = ModelDoors.SideName(side);
                if (float.IsNaN(wall.Plane)) { plan.Notes.Add($"난간({name}): 벽면을 못 찾았다 — 못 단다"); continue; }
                DepthMap map = wall.Map;
                // 벽면 바로 안쪽(반 칸) · 더 안쪽(1 ~ 1.5m)의 지붕 높이를 벽을 따라 읽는다.
                var edge = new float[map.Width];
                var levels = new List<float>();
                for (int i = 0; i < map.Width; i++)
                {
                    edge[i] = RoofAt(roof, side, map.U(i), wall.Plane - map.Step * .5f);
                    if (edge[i] > DepthMap.None) levels.Add(edge[i]);
                }
                float level = ModePlane(levels);
                if (float.IsNaN(level)) { plan.Notes.Add($"난간({name}): 지붕 가장자리를 못 찾았다 — 못 단다"); continue; }
                int bestFirst = -1, bestLast = -2;
                for (int i = 0; i < map.Width;)
                {
                    if (Mathf.Abs(edge[i] - level) > PlaneBin * 1.5f) { i++; continue; }
                    int first = i;
                    while (i < map.Width && Mathf.Abs(edge[i] - level) <= PlaneBin * 1.5f) i++;
                    if (i - 1 - first > bestLast - bestFirst) { bestFirst = first; bestLast = i - 1; }
                }
                if (bestFirst < 0) { plan.Notes.Add($"난간({name}): 지붕 가장자리가 이어지지 않는다 — 못 단다"); continue; }
                var inside = new List<float>();
                for (int i = bestFirst; i <= bestLast; i++)
                    foreach (float inset in new[] { 1f, 1.25f, 1.5f })
                    {
                        float h = RoofAt(roof, side, map.U(i), wall.Plane - inset);
                        if (h > DepthMap.None) inside.Add(h);
                    }
                inside.Sort();
                float interior = inside.Count > 0 ? inside[inside.Count / 2] : level;
                if (level - interior >= ExistingParapetMeters)
                {
                    plan.Notes.Add($"난간({name}): 안 단다 — 지붕 가장자리가 안쪽보다 {F(level - interior)}m 높다(이미 난간 테두리가 있는 모델)");
                    continue;
                }
                boxes.Add((side, map.UMin + bestFirst * map.Step, map.UMin + (bestLast + 1) * map.Step, level, wall.Plane));
            }
            // 모서리 — 오른쪽 · 왼쪽 난간이 앞 · 뒤 난간과 만나는 끝은 두께만큼 줄인다(같은 자리에 윗면이 둘 겹치지 않게).
            foreach (var box in boxes)
            {
                float u0 = box.U0, u1 = box.U1;
                if (box.Side is ModelSide.Right or ModelSide.Left)
                    foreach (var other in boxes)
                    {
                        if (other.Side == ModelSide.Back) u0 = Mathf.Max(u0, -other.Plane + s.ParapetThickness);
                        if (other.Side == ModelSide.Front) u1 = Mathf.Min(u1, other.Plane - s.ParapetThickness);
                    }
                if (u1 - u0 < s.ParapetThickness) continue;
                // 바깥 면은 벽면에서 1cm 밖 · 아래는 지붕 가장자리에 2cm 묻는다.
                float outer = box.Plane + .01f, bottom = box.Level - .02f, topY = box.Level + s.ParapetHeight;
                plan.Pieces.Add(Piece(ModelDecals.Parapet, box.Side, (u0 + u1) * .5f, (bottom + topY) * .5f, outer - s.ParapetThickness * .5f, u1 - u0, topY - bottom, s.ParapetThickness));
                plan.Parapets++;
                plan.Notes.Add($"난간({ModelDoors.SideName(box.Side)}): 길이 {F(u1 - u0)}m · 지붕 가장자리 높이 {F(box.Level)}m");
            }
        }

        /// <summary>옆면 좌표(벽을 따라 u · 깊이 d)의 지붕 높이.</summary>
        private static float RoofAt(DepthMap roof, ModelSide side, float u, float d)
        {
            Vector3 p = Unproject((Face)(int)side, u, 0f, d);
            int i = Mathf.FloorToInt((p.x - roof.UMin) / roof.Step), j = Mathf.FloorToInt((p.z - roof.VMin) / roof.Step);
            return roof.At(i, j);
        }

        // ═══ 파일 ═══════════════════════════════════════════════════════════════

        private static string F(float value)
        {
            string text = value.ToString("0.###", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }

        /// <summary>
        /// decals.json 글(<see cref="ModelDecalFile"/> · <c>JsonUtility</c>가 읽는 모양) — 수는 mm까지, 조각마다 한 줄. 같은 입력이면 글자까지 같다
        /// (검사가 「다시 구우면 같은 내용」을 글자로 대 본다).
        /// </summary>
        public static string ToJson(IReadOnlyList<ModelDecalModel> models)
        {
            static string Vec(Vector3 v) => $"{{\"x\":{F(v.x)},\"y\":{F(v.y)},\"z\":{F(v.z)}}}";
            var json = new StringBuilder();
            json.Append("{\"version\":").Append(ModelDecals.Version).Append(",\"models\":[");
            for (int m = 0; m < models.Count; m++)
            {
                ModelDecalModel model = models[m];
                json.Append(m > 0 ? ",\n" : "\n").Append("{\"id\":\"").Append(model.id).Append("\",\"pieces\":[");
                for (int p = 0; p < model.pieces.Length; p++)
                {
                    ModelDecalPiece piece = model.pieces[p];
                    json.Append(p > 0 ? ",\n  " : "\n  ");
                    json.Append("{\"kind\":\"").Append(piece.kind).Append("\",\"side\":\"").Append(piece.side).Append("\",\"center\":").Append(Vec(piece.center))
                        .Append(",\"size\":").Append(Vec(piece.size)).Append('}');
                }
                json.Append(model.pieces.Length > 0 ? "\n]}" : "]}");
            }
            json.Append("\n]}\n");
            return json.ToString();
        }
    }
}
