using System;
using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    /// <summary>
    /// 돌출 건물의 모양 규칙(그리기 · 검사가 같이 쓴다 · 2026-12-18 빈 블록 채우기 2차) — OSM 외곽선(<see cref="BuildingPlan.Outline"/>)을
    /// 건물 칸(<see cref="Building.Parts"/>) 안으로 잘라 조각들로 만든다. 조각끼리 맞닿은 변(같은 건물 칸 경계)은 안쪽이라 벽을 안 세운다.
    /// 좌표는 격자(칸) 단위. 안쪽 구멍(중정)은 안 판다 — 바깥 고리 하나만.
    /// </summary>
    public static class ExtrudeGeometry
    {
        private const float Eps = 1e-4f;

        /// <summary>외곽선 조각(반시계 · 격자 좌표)과 그 조각을 자른 사각형. 외곽선이 없으면 null.</summary>
        public static List<(Vector2[] Piece, RectInt Rect)> Pieces(BuildingPlan plan, Building b, out Vector2[] ring)
        {
            ring = null;
            if (plan.Outline == null || plan.Outline.Length < 3) return null;
            ring = Ccw(Clean(plan.Outline));
            if (ring.Length < 3) return null;
            var pieces = new List<(Vector2[], RectInt)>();
            foreach (RectInt r in b.Parts)
            {
                Vector2[] piece = ClipRect(ring, r);
                if (piece != null && piece.Length >= 3 && Mathf.Abs(SignedArea(piece)) > 1e-4f) pieces.Add((piece, r));
            }
            if (pieces.Count == 0)
            {
                // 외곽선이 건물 칸과 안 겹친다(좌표 반올림 · 아주 좁은 외곽선 — 2026-12-18 실측 99채 중 1채) — 건물 칸 사각형 그대로 세운다.
                ring = null;
                foreach (RectInt r in b.Parts)
                    pieces.Add((new[] { new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax) }, r));
            }
            return pieces;
        }

        /// <summary>조각 넓이 합(칸²).</summary>
        public static float Area(List<(Vector2[] Piece, RectInt Rect)> pieces)
        {
            float a = 0f;
            if (pieces != null) foreach (var p in pieces) a += Mathf.Abs(SignedArea(p.Piece));
            return a;
        }

        /// <summary>
        /// 바깥 벽(격자 좌표 · 반시계 조각의 변 a → b · 바깥 법선 = 변 방향을 시계로 90°) — 사각형 경계 위의 변은 정수 좌표에서 끊어
        /// 건너편 칸이 같은 건물이면 뺀다. 자르기가 남긴 「다리」(오목한 외곽선이 사각형 경계를 따라 생긴 넓이 0 변)도 뺀다.
        /// </summary>
        public static List<(Vector2 A, Vector2 B)> Walls(List<(Vector2[] Piece, RectInt Rect)> pieces, Vector2[] ring, Building b)
        {
            var walls = new List<(Vector2, Vector2)>();
            foreach (var (piece, r) in pieces)
                for (int i = 0; i < piece.Length; i++)
                {
                    Vector2 a = piece[i], c = piece[(i + 1) % piece.Length];
                    if ((c - a).sqrMagnitude < 1e-8f) continue;
                    int side = BoundarySide(a, c, r);
                    if (side < 0) { walls.Add((a, c)); continue; }
                    // 경계 위의 변 — 정수 좌표(칸 경계)에서 끊어 조각마다 건너편 칸을 본다.
                    bool vertical = side == 0 || side == 1;
                    float t0 = vertical ? a.y : a.x, t1 = vertical ? c.y : c.x;
                    var cuts = new List<float> { 0f, 1f };
                    float lo = Mathf.Min(t0, t1), hi = Mathf.Max(t0, t1);
                    for (int k = Mathf.CeilToInt(lo + Eps); k < hi - Eps; k++) cuts.Add((k - t0) / (t1 - t0));
                    cuts.Sort();
                    for (int k = 0; k + 1 < cuts.Count; k++)
                    {
                        Vector2 p = Vector2.Lerp(a, c, cuts[k]), q = Vector2.Lerp(a, c, cuts[k + 1]);
                        if ((q - p).sqrMagnitude < 1e-8f) continue;
                        Vector2 mid = (p + q) * .5f;
                        Vector2 outward = side switch { 0 => Vector2.left, 1 => Vector2.right, 2 => Vector2.down, _ => Vector2.up };
                        Vector2 across = mid + outward * .5f;
                        if (b.Covers(Mathf.FloorToInt(across.x), Mathf.FloorToInt(across.y))) continue;   // 같은 건물 칸 — 안쪽 변
                        if (ring != null && !Inside(ring, mid - outward * .002f)) continue;                    // 자르기가 남긴 넓이 0 다리
                        walls.Add((p, q));
                    }
                }
            return walls;
        }

        /// <summary>변이 사각형 r의 어느 변 위에 놓였나 — 0 왼쪽 · 1 오른쪽 · 2 아래 · 3 위 · −1 아님.</summary>
        private static int BoundarySide(Vector2 a, Vector2 c, RectInt r)
        {
            if (Mathf.Abs(a.x - r.xMin) < Eps && Mathf.Abs(c.x - r.xMin) < Eps) return 0;
            if (Mathf.Abs(a.x - r.xMax) < Eps && Mathf.Abs(c.x - r.xMax) < Eps) return 1;
            if (Mathf.Abs(a.y - r.yMin) < Eps && Mathf.Abs(c.y - r.yMin) < Eps) return 2;
            if (Mathf.Abs(a.y - r.yMax) < Eps && Mathf.Abs(c.y - r.yMax) < Eps) return 3;
            return -1;
        }

        public static float SignedArea(IReadOnlyList<Vector2> p)
        {
            float a = 0f;
            for (int i = 0; i < p.Count; i++) { Vector2 u = p[i], v = p[(i + 1) % p.Count]; a += u.x * v.y - v.x * u.y; }
            return a * .5f;
        }

        public static Vector2 Centroid(IReadOnlyList<Vector2> p)
        {
            float a = 0f, cx = 0f, cy = 0f;
            for (int i = 0; i < p.Count; i++)
            {
                Vector2 u = p[i], v = p[(i + 1) % p.Count];
                float cross = u.x * v.y - v.x * u.y;
                a += cross; cx += (u.x + v.x) * cross; cy += (u.y + v.y) * cross;
            }
            if (Mathf.Abs(a) < 1e-8f)
            {
                Vector2 s = Vector2.zero;
                foreach (Vector2 q in p) s += q;
                return p.Count > 0 ? s / p.Count : s;
            }
            return new Vector2(cx, cy) / (3f * a);
        }

        /// <summary>점이 다각형 안인가(짝홀).</summary>
        public static bool Inside(IReadOnlyList<Vector2> poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 a = poly[i], c = poly[j];
                if ((a.y > p.y) != (c.y > p.y) && p.x < (c.x - a.x) * (p.y - a.y) / (c.y - a.y) + a.x) inside = !inside;
            }
            return inside;
        }

        /// <summary>같은 점 · 닫는 점을 뺀다.</summary>
        public static Vector2[] Clean(IReadOnlyList<Vector2> p)
        {
            var list = new List<Vector2>();
            foreach (Vector2 v in p) if (list.Count == 0 || (list[list.Count - 1] - v).sqrMagnitude > 1e-10f) list.Add(v);
            while (list.Count > 1 && (list[0] - list[list.Count - 1]).sqrMagnitude <= 1e-10f) list.RemoveAt(list.Count - 1);
            return list.ToArray();
        }

        public static Vector2[] Ccw(Vector2[] p)
        {
            if (SignedArea(p) >= 0f) return p;
            var r = (Vector2[])p.Clone();
            Array.Reverse(r);
            return r;
        }

        /// <summary>서덜랜드-호지먼 — 다각형을 축에 나란한 사각형으로 자른다(오목해도 되지만 사각형 변을 따라 넓이 0 다리가 남을 수 있다).</summary>
        public static Vector2[] ClipRect(Vector2[] poly, RectInt r)
        {
            List<Vector2> cur = new(poly);
            cur = ClipEdge(cur, p => p.x - r.xMin, (a, b) => Cross(a, b, r.xMin, true));
            cur = ClipEdge(cur, p => r.xMax - p.x, (a, b) => Cross(a, b, r.xMax, true));
            cur = ClipEdge(cur, p => p.y - r.yMin, (a, b) => Cross(a, b, r.yMin, false));
            cur = ClipEdge(cur, p => r.yMax - p.y, (a, b) => Cross(a, b, r.yMax, false));
            return cur.Count >= 3 ? Clean(cur) : null;
        }

        private static Vector2 Cross(Vector2 a, Vector2 b, float at, bool onX)
        {
            float t = onX ? (at - a.x) / (b.x - a.x) : (at - a.y) / (b.y - a.y);
            Vector2 p = Vector2.Lerp(a, b, t);
            if (onX) p.x = at; else p.y = at;
            return p;
        }

        private static List<Vector2> ClipEdge(List<Vector2> input, Func<Vector2, float> side, Func<Vector2, Vector2, Vector2> cross)
        {
            var output = new List<Vector2>();
            if (input.Count == 0) return output;
            Vector2 prev = input[input.Count - 1];
            bool prevIn = side(prev) >= 0f;
            foreach (Vector2 cur in input)
            {
                bool curIn = side(cur) >= 0f;
                if (curIn)
                {
                    if (!prevIn) output.Add(cross(prev, cur));
                    output.Add(cur);
                }
                else if (prevIn) output.Add(cross(prev, cur));
                prev = cur;
                prevIn = curIn;
            }
            return output;
        }

        /// <summary>귀 자르기 삼각분할(반시계 다각형) — 넓이 0 꼭짓점은 건너뛴다. 꼭짓점 번호 셋씩.</summary>
        public static List<int> Triangulate(IReadOnlyList<Vector2> poly)
        {
            var tris = new List<int>();
            var idx = new List<int>();
            for (int i = 0; i < poly.Count; i++) idx.Add(i);
            int guard = 0;
            while (idx.Count > 3 && guard++ < 10000)
            {
                bool cut = false;
                for (int k = 0; k < idx.Count; k++)
                {
                    int ia = idx[(k + idx.Count - 1) % idx.Count], ib = idx[k], ic = idx[(k + 1) % idx.Count];
                    Vector2 a = poly[ia], b = poly[ib], c = poly[ic];
                    float cross = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                    if (cross <= 1e-9f)
                    {
                        if (Mathf.Abs(cross) <= 1e-9f) { idx.RemoveAt(k); cut = true; break; }   // 한 줄 위 — 빼도 모양이 같다
                        continue;
                    }
                    bool contains = false;
                    foreach (int j in idx)
                    {
                        if (j == ia || j == ib || j == ic) continue;
                        if (InTriangle(poly[j], a, b, c)) { contains = true; break; }
                    }
                    if (contains) continue;
                    tris.Add(ia); tris.Add(ib); tris.Add(ic);
                    idx.RemoveAt(k);
                    cut = true;
                    break;
                }
                if (!cut) break;   // 꼬인 다각형 — 남은 것은 버린다
            }
            if (idx.Count == 3)
            {
                Vector2 a = poly[idx[0]], b = poly[idx[1]], c = poly[idx[2]];
                if ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x) > 1e-9f) { tris.Add(idx[0]); tris.Add(idx[1]); tris.Add(idx[2]); }
            }
            return tris;
        }

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }
    }

    /// <summary>
    /// 돌출 건물 그리기(2026-12-18) — 외곽선을 위로 세운 메시를 구역(20칸)마다 한 메시로 묶어 그린다(묶음마다 그리기 한 번 · 그림자 포함).
    /// 건물마다 바뀌는 값(그을음 · 무너짐 · 밝힘 · 잘라 보이기)은 64 × N 텍스처 한 장에 담아 셰이더가 꼭짓점마다 읽는다 — 메시는 도시 · 지형이 바뀔 때만 다시 만든다.
    /// 임포스터가 없다 — 면이 적은 메시라 먼 거리에서도 그대로 그린다(창 무늬만 멀어지면 평균 색으로 바뀐다).
    /// </summary>
    public sealed class ExtrudedBuildings
    {
        public const int ChunkCells = 20;
        private const int ParamWidth = 64;
        private static readonly int ParamsId = Shader.PropertyToID("_Params");

        private Material material;
        private Texture2D paramTexture;
        private Color[] parameters = Array.Empty<Color>();
        private bool paramsDirty = true;
        private readonly List<Mesh> chunks = new();
        private readonly List<Bounds> chunkBounds = new();

        private bool[] extruded = Array.Empty<bool>();
        private float[] heightOf = Array.Empty<float>();
        private float[] baseOf = Array.Empty<float>();
        private Vector3[] centerOf = Array.Empty<Vector3>();
        private Bounds[] boundsOf = Array.Empty<Bounds>();
        private List<(Vector2 A, Vector2 B)>[] wallsOf = Array.Empty<List<(Vector2, Vector2)>>();
        private List<Vector2[]>[] roofsOf = Array.Empty<List<Vector2[]>>();
        private FireAnchorModel[] anchorsOf = Array.Empty<FireAnchorModel>();
        private List<BuildingDoor>[] doorsOf = Array.Empty<List<BuildingDoor>>();

        /// <summary>입구(2026-12-19) — 입구를 단 건물 수 · 입구 총수 · 입구를 못 단 건물 번호(검사용).</summary>
        public int DoorBuildings { get; private set; }
        public int DoorCount { get; private set; }
        public readonly List<int> NoDoorIds = new();
        /// <summary>건물의 입구(없으면 빈 목록).</summary>
        public IReadOnlyList<BuildingDoor> DoorsOf(int id) => id >= 0 && id < doorsOf.Length && doorsOf[id] != null ? doorsOf[id] : (IReadOnlyList<BuildingDoor>)Array.Empty<BuildingDoor>();

        public int Count { get; private set; }
        /// <summary>메시를 만든 횟수(지형 높이가 바뀌면 다시 만든다 — 검사용).</summary>
        public int Builds { get; private set; }
        /// <summary>검사용 — 유한하지 않은 꼭짓점 수 · 가장 큰 건물(경계 상자 가장 긴 변 m)과 그 번호 · 가장 낮은 / 높은 꼭짓점(지형 m).</summary>
        public int NonFiniteVertices { get; private set; }
        public float LargestMeters { get; private set; }
        public int LargestId { get; private set; } = -1;
        public float LowestY { get; private set; }
        public float HighestY { get; private set; }
        public int Triangles { get; private set; }
        public int ChunkCount => chunks.Count;
        /// <summary>이번 프레임에 그린 묶음 수(그리기 호출 수).</summary>
        public int DrawnChunks { get; private set; }

        public bool IsExtruded(int id) => id >= 0 && id < extruded.Length && extruded[id];
        public float HeightOf(int id) => IsExtruded(id) ? heightOf[id] : 0f;
        /// <summary>지형 좌표계 경계 상자.</summary>
        public Bounds BoundsOf(int id) => boundsOf[id];

        /// <summary>건물 높이(m · OSM 높이 → 층수 × 3m → 구역 기본값 · 생성기가 정한 값). 0이면 높이 등급 상자 높이.</summary>
        public static float HeightMetersOf(BuildingPlan plan, Building b, SimConfig config) =>
            plan.HeightMeters > 0f ? Mathf.Max(3f, plan.HeightMeters) : config.BuildingBoxHeightMeters(b.Height);

        public void Release()
        {
            foreach (Mesh m in chunks) if (m != null) UnityEngine.Object.Destroy(m);
            chunks.Clear();
            chunkBounds.Clear();
            if (material != null) UnityEngine.Object.Destroy(material);
            if (paramTexture != null) UnityEngine.Object.Destroy(paramTexture);
            material = null;
            paramTexture = null;
            Count = 0;
            Triangles = 0;
        }

        /// <summary>돌출 건물 목록(ids)으로 메시를 새로 만든다.</summary>
        public void Build(BuildingFires fires, CityLayout city, SimConfig config, FirePalette palette, Func<float, float, float> surfaceAt, IReadOnlyList<int> ids)
        {
            foreach (Mesh m in chunks) if (m != null) UnityEngine.Object.Destroy(m);
            chunks.Clear();
            chunkBounds.Clear();
            int total = fires.All.Count;
            extruded = new bool[total];
            heightOf = new float[total];
            baseOf = new float[total];
            centerOf = new Vector3[total];
            boundsOf = new Bounds[total];
            wallsOf = new List<(Vector2, Vector2)>[total];
            roofsOf = new List<Vector2[]>[total];
            anchorsOf = new FireAnchorModel[total];
            doorsOf = new List<BuildingDoor>[total];
            DoorBuildings = DoorCount = 0;
            NoDoorIds.Clear();
            int[] occupancy = CityEntrances.Occupancy(city, fires);
            RoadField roadField = CityStreets.SharedField(city, config.CellSizeMeters);
            Count = 0;
            Triangles = 0;
            NonFiniteVertices = 0;
            LargestMeters = 0f;
            LargestId = -1;
            LowestY = float.MaxValue;
            HighestY = float.MinValue;
            float cell = config.CellSizeMeters;
            var byChunk = new Dictionary<int, MeshParts>();
            foreach (int id in ids)
            {
                Building b = fires.All[id];
                BuildingPlan plan = city.Buildings[id];
                var pieces = ExtrudeGeometry.Pieces(plan, b, out Vector2[] ring);
                if (pieces == null || pieces.Count == 0) continue;
                var walls = ExtrudeGeometry.Walls(pieces, ring, b);
                float height = HeightMetersOf(plan, b, config);
                float lowest = float.MaxValue, highest = float.MinValue;
                Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
                foreach (var (piece, _) in pieces)
                    foreach (Vector2 v in piece)
                    {
                        float s = surfaceAt(v.x, v.y);
                        lowest = Mathf.Min(lowest, s);
                        highest = Mathf.Max(highest, s);
                        min = Vector2.Min(min, v);
                        max = Vector2.Max(max, v);
                    }
                float baseY = lowest - .3f, roofY = highest + height;
                Vector2 c = (min + max) * .5f;
                Vector2 centroid = ExtrudeGeometry.Centroid(pieces[0].Piece);
                if (pieces.Count > 1)
                {
                    float area = 0f;
                    Vector2 sum = Vector2.zero;
                    foreach (var (piece, _) in pieces) { float a = Mathf.Abs(ExtrudeGeometry.SignedArea(piece)); sum += ExtrudeGeometry.Centroid(piece) * a; area += a; }
                    if (area > 0f) centroid = sum / area;
                }
                extruded[id] = true;
                heightOf[id] = roofY - lowest;
                baseOf[id] = baseY;
                centerOf[id] = new Vector3(centroid.x * cell, surfaceAt(centroid.x, centroid.y), centroid.y * cell);
                boundsOf[id] = new Bounds(new Vector3(c.x * cell, (baseY + roofY + config.ExtrudeParapetMeters) * .5f, c.y * cell),
                                          new Vector3((max.x - min.x) * cell, roofY + config.ExtrudeParapetMeters - baseY, (max.y - min.y) * cell));
                float span = Mathf.Max(boundsOf[id].size.x, Mathf.Max(boundsOf[id].size.y, boundsOf[id].size.z));
                if (span > LargestMeters) { LargestMeters = span; LargestId = id; }
                wallsOf[id] = walls;
                var roofs = new List<Vector2[]>();
                foreach (var (piece, _) in pieces) roofs.Add(piece);
                roofsOf[id] = roofs;
                List<BuildingDoor> doors = CityEntrances.PlaceDoors(b, plan, walls, roofs, city, occupancy, roadField, config);
                doorsOf[id] = doors;
                if (doors.Count > 0) { DoorBuildings++; DoorCount += doors.Count; } else NoDoorIds.Add(id);
                Count++;
                int key = Mathf.FloorToInt(c.x / ChunkCells) * 1000 + Mathf.FloorToInt(c.y / ChunkCells);
                if (!byChunk.TryGetValue(key, out MeshParts parts)) byChunk[key] = parts = new MeshParts();
                AppendBuilding(parts, id, plan, b, walls, roofs, doors, baseY, roofY, new Vector2(c.x * cell, c.y * cell), cell, config, palette, surfaceAt);
            }
            var keys = new List<int>(byChunk.Keys);
            keys.Sort();
            foreach (int key in keys)
            {
                MeshParts p = byChunk[key];
                foreach (Vector3 v in p.Positions)
                {
                    if (!float.IsFinite(v.x) || !float.IsFinite(v.y) || !float.IsFinite(v.z)) { NonFiniteVertices++; continue; }
                    LowestY = Mathf.Min(LowestY, v.y);
                    HighestY = Mathf.Max(HighestY, v.y);
                }
                var mesh = new Mesh { name = "ExtrudedBuildings " + key, indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(p.Positions);
                mesh.SetNormals(p.Normals);
                mesh.SetColors(p.Colors);
                mesh.SetUVs(0, p.Uv0);
                mesh.SetUVs(1, p.Uv1);
                mesh.SetTriangles(p.Indices, 0);
                mesh.RecalculateBounds();
                Bounds bounds = mesh.bounds;
                bounds.Expand(new Vector3(4f, 4f, 4f));   // 무너짐(가로 6%) 여유
                mesh.bounds = bounds;
                mesh.UploadMeshData(true);
                chunks.Add(mesh);
                chunkBounds.Add(bounds);
                Triangles += p.Indices.Count / 3;
            }
            EnsureMaterial(config, palette);
            int rows = Mathf.Max(1, Mathf.CeilToInt(total / (float)ParamWidth));
            if (paramTexture == null || paramTexture.height != rows)
            {
                if (paramTexture != null) UnityEngine.Object.Destroy(paramTexture);
                paramTexture = new Texture2D(ParamWidth, rows, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "ExtrudedBuildingParams" };
            }
            parameters = new Color[ParamWidth * rows];
            paramsDirty = true;
            if (material != null) material.SetTexture(ParamsId, paramTexture);
            Builds++;
            if (Builds <= 3 || Builds % 50 == 0)
                Debug.Log($"[돌출 건물] 메시 {Builds}번째 — 건물 {Count} · 묶음 {chunks.Count} · 삼각형 {Triangles}");
        }

        private void EnsureMaterial(SimConfig config, FirePalette palette)
        {
            if (material == null)
            {
                Shader shader = Resources.Load<Shader>("Shaders/ExtrudedBuilding");
                if (shader == null) { Debug.LogWarning("[돌출 건물] Resources/Shaders/ExtrudedBuilding 셰이더가 없다."); return; }
                material = new Material(shader) { name = "ExtrudedBuilding" };
            }
            material.SetFloat("_ScorchShade", palette.BuildingScorchShade);
            material.SetFloat("_HoverBrighten", palette.BuildingHoverBrighten);
            material.SetFloat("_FloorMeters", config.ExtrudeFloorMeters);
            material.SetColor("_Window0", palette.ExtrudeCommercialGlass);
            material.SetColor("_Window1", palette.ExtrudeApartmentWindow);
            material.SetColor("_Window2", palette.ExtrudeIndustrialWindow);
            material.SetColor("_Window3", palette.ExtrudeSuperTallGlass);
        }

        /// <summary>건물 하나의 그리기 값(매 프레임) — soot 0~1 · collapse 0~1(무너짐 진행 · 1 = 다 내려앉음) · lit · cutMeters(0 = 안 자름).</summary>
        public void SetState(int id, float soot, float collapse, bool lit, float cutMeters)
        {
            if (id < 0 || id >= parameters.Length) return;
            var c = new Color(soot, collapse, lit ? 1f : 0f, cutMeters);
            if (parameters[id] == c) return;
            parameters[id] = c;
            paramsDirty = true;
        }

        /// <summary>묶음을 그린다(지형 → 월드 행렬). 그린 묶음 수.</summary>
        public int Draw(int layer, Matrix4x4 toWorld, Camera camera)
        {
            DrawnChunks = 0;
            if (material == null || chunks.Count == 0) return 0;
            if (paramsDirty && paramTexture != null)
            {
                paramTexture.SetPixels(parameters);
                paramTexture.Apply(false, false);
                paramsDirty = false;
            }
            var rp = new RenderParams(material) { layer = layer, shadowCastingMode = ShadowCastingMode.On, receiveShadows = true };
            Plane[] planes = camera != null ? GeometryUtility.CalculateFrustumPlanes(camera) : null;
            for (int i = 0; i < chunks.Count; i++)
            {
                Bounds world = TransformBounds(chunkBounds[i], toWorld);
                rp.worldBounds = world;
                // 그림자 패스가 화면 밖 묶음의 그림자도 쓰므로 화면 밖이어도 그린다(유니티가 패스마다 다시 걸러 낸다).
                Graphics.RenderMesh(rp, chunks[i], 0, toWorld);
                if (planes == null || GeometryUtility.TestPlanesAABB(planes, world)) DrawnChunks++;
            }
            return DrawnChunks;
        }

        private static Bounds TransformBounds(Bounds b, Matrix4x4 m)
        {
            Vector3 c = m.MultiplyPoint3x4(b.center);
            Vector3 e = b.extents;
            Vector3 x = m.MultiplyVector(new Vector3(e.x, 0, 0)), y = m.MultiplyVector(new Vector3(0, e.y, 0)), z = m.MultiplyVector(new Vector3(0, 0, e.z));
            Vector3 ext = new(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            return new Bounds(c, ext * 2f);
        }

        // ── 메시 만들기 ─────────────────────────────────────────────

        private sealed class MeshParts
        {
            public readonly List<Vector3> Positions = new(), Normals = new();
            public readonly List<Color> Colors = new();
            public readonly List<Vector4> Uv0 = new(), Uv1 = new();
            public readonly List<int> Indices = new();
        }

        private static void AppendBuilding(MeshParts m, int id, BuildingPlan plan, Building b, List<(Vector2 A, Vector2 B)> walls, List<Vector2[]> roofs, List<BuildingDoor> doors,
                                           float baseY, float roofY, Vector2 centerMeters, float cell, SimConfig config, FirePalette palette, Func<float, float, float> surfaceAt)
        {
            float parapet = config.ExtrudeParapetMeters, thick = config.ExtrudeParapetThicknessMeters;
            float jitter = 1f + config.ExtrudeBrightnessJitter * (BuildingBoxes.Hash01(id, 11) * 2f - 1f);
            Color wall = plan.Style switch
            {
                ExtrudeStyle.Apartment => BuildingBoxes.Hash01(id, 13) < .5f ? palette.ExtrudeApartmentBrick : palette.ExtrudeApartmentBeige,
                ExtrudeStyle.Industrial => palette.ExtrudeIndustrialWall,
                ExtrudeStyle.SuperTall => palette.ExtrudeSuperTallFrame,
                _ => palette.ExtrudeCommercialWall,
            };
            wall = Scale(wall, jitter);
            Color cap = Scale(wall, .88f);
            cap.a = .5f;
            wall.a = 1f;
            Color roof = Scale(palette.ExtrudeRoof, jitter);
            roof.a = 0f;
            float style = (float)plan.Style;
            float wallTop = roofY - baseY;                       // 창을 그리는 위 끝(난간 아래)
            var uv1 = new Vector4(id, baseY, centerMeters.x, centerMeters.y);
            float run = 0f;
            foreach (var (ga, gb) in walls)
            {
                Vector3 a = new(ga.x * cell, 0f, ga.y * cell), c = new(gb.x * cell, 0f, gb.y * cell);
                Vector3 dir = c - a;
                float len = dir.magnitude;
                if (len < 1e-3f) continue;
                Vector3 n = new Vector3(dir.z, 0f, -dir.x) / len;   // 반시계 조각의 바깥(시계 90°)
                float sa = surfaceAt(ga.x, ga.y) - .3f, sc = surfaceAt(gb.x, gb.y) - .3f;
                float top = roofY + parapet;
                // 바깥 벽(바닥 → 난간 위)
                Quad(m, a + Vector3.up * sa, c + Vector3.up * sc, c + Vector3.up * top, a + Vector3.up * top, n, wall,
                     new Vector4(run, sa - baseY, style, wallTop), new Vector4(run + len, sc - baseY, style, wallTop),
                     new Vector4(run + len, top - baseY, style, wallTop), new Vector4(run, top - baseY, style, wallTop), uv1);
                if (parapet > 0f)
                {
                    // 난간 — 위 덮개(두께 thick)와 안쪽 면(지붕까지)
                    Vector3 inA = a - n * thick, inC = c - n * thick;
                    Quad(m, a + Vector3.up * top, c + Vector3.up * top, inC + Vector3.up * top, inA + Vector3.up * top, Vector3.up, cap,
                         new Vector4(run, top - baseY, style, 0f), new Vector4(run + len, top - baseY, style, 0f), new Vector4(run + len, top - baseY, style, 0f), new Vector4(run, top - baseY, style, 0f), uv1);
                    Quad(m, inC + Vector3.up * roofY, inA + Vector3.up * roofY, inA + Vector3.up * top, inC + Vector3.up * top, -n, cap,
                         new Vector4(run + len, roofY - baseY, style, 0f), new Vector4(run, roofY - baseY, style, 0f), new Vector4(run, top - baseY, style, 0f), new Vector4(run + len, top - baseY, style, 0f), uv1);
                }
                run += len;
            }
            AppendDoors(m, doors, plan, baseY, roofY, style, uv1, cell, config, palette, surfaceAt);
            foreach (Vector2[] piece in roofs)
            {
                List<int> tris = ExtrudeGeometry.Triangulate(piece);
                int start = m.Positions.Count;
                foreach (Vector2 v in piece)
                {
                    m.Positions.Add(new Vector3(v.x * cell, roofY, v.y * cell));
                    m.Normals.Add(Vector3.up);
                    m.Colors.Add(roof);
                    m.Uv0.Add(new Vector4(0f, roofY - baseY, style, 0f));
                    m.Uv1.Add(uv1);
                }
                // 격자 (x, y) → 지형 (x, z): 반시계(위에서 본) 삼각형은 지형 좌표에서 시계 — 순서를 바꿔 위를 앞면으로
                for (int t = 0; t + 2 < tris.Count; t += 3) { m.Indices.Add(start + tris[t]); m.Indices.Add(start + tris[t + 2]); m.Indices.Add(start + tris[t + 1]); }
            }
        }

        /// <summary>
        /// 입구(2026-12-19 · 사람 지시) — 벽에서 바깥으로 5 · 9cm 띄운 납작한 면들(벽 창 무늬 위를 덮는다 · 창 무늬 셰이더는 색 알파 0.75 이하를 안 그린다).
        /// 상업 · 사무 · 아파트 · 초고층 = 어두운 유리문 + 밝은 문틀 + 깊이 1m 평평한 차양. 공업 · 창고 = 회색 셔터(가로줄) + 앞 바닥에 콘크리트 진입판.
        /// 문 높이는 벽 − 0.2m를 못 넘긴다(낮은 창고 · 가게).
        /// </summary>
        private static void AppendDoors(MeshParts m, List<BuildingDoor> doors, BuildingPlan plan, float baseY, float roofY, float style, Vector4 uv1, float cell,
                                        SimConfig config, FirePalette palette, Func<float, float, float> surfaceAt)
        {
            if (doors == null) return;
            Color glass = palette.ExtrudeDoorGlass, frame = palette.ExtrudeDoorFrame, shutter = palette.ExtrudeShutter, line = palette.ExtrudeShutterLine, apron = palette.ExtrudeApron;
            glass.a = frame.a = shutter.a = line.a = apron.a = .5f;   // 알파 0.5 = 창 무늬 없음(난간과 같은 부위 값)
            foreach (BuildingDoor door in doors)
            {
                Vector3 n = new(door.Normal.x, 0f, door.Normal.y), t = new(door.Tangent.x, 0f, door.Tangent.y);
                Vector3 origin = new(door.Center.x * cell, 0f, door.Center.y * cell);
                float ground = surfaceAt(door.Center.x, door.Center.y), y0 = ground + .02f;
                float wallH = roofY - y0 - .2f;
                // 격자 (x, y) → 지형 (x, z)에서 법선 · 접선은 그대로 지형 좌표 방향이다.
                Vector3 P(float u, float h, float off) => origin + t * u + n * off + Vector3.up * (y0 + h);
                Vector4 UV(float h) => new(0f, y0 + h - baseY, style, 0f);
                void Face(float u0, float u1, float h0, float h1, float off, Color color, Vector3 normal) =>
                    Quad(m, P(u0, h0, off), P(u1, h0, off), P(u1, h1, off), P(u0, h1, off), normal, color, UV(h0), UV(h0), UV(h1), UV(h1), uv1);
                if (door.Shutter)
                {
                    float w = config.ExtrudeShutterWidthMeters * .5f, h = Mathf.Min(config.ExtrudeShutterHeightMeters, wallH);
                    Face(-w, w, 0f, h, .05f, shutter, n);
                    for (float y = .35f; y + .06f < h; y += .3f) Face(-w, w, y, y + .06f, .065f, line, n);
                    float half = config.ExtrudeApronWidthMeters * .5f;
                    for (float s = 0f; s < door.ApronMeters - 1e-3f; s += 4f)
                    {
                        float s1 = Mathf.Min(s + 4f, door.ApronMeters);
                        Vector3 a = origin + n * s - t * half, b = origin + n * s + t * half, c = origin + n * s1 + t * half, d = origin + n * s1 - t * half;
                        Vector3 L(Vector3 v) { v.y = surfaceAt(v.x / cell, v.z / cell) + .19f; return v; }
                        Quad(m, L(a), L(b), L(c), L(d), Vector3.up, apron, UV(0f), UV(0f), UV(0f), UV(0f), uv1);
                    }
                }
                else
                {
                    float w = config.ExtrudeDoorWidthMeters * .5f, h = Mathf.Min(config.ExtrudeDoorHeightMeters, wallH);
                    Face(-w - .15f, w + .15f, 0f, h + .1f, .05f, frame, n);
                    Face(-w, w, 0f, h, .09f, glass, n);
                    // 차양 — 문 위 평평한 판(깊이 · 두께 .15m · 폭 문 + 0.8m)
                    float depth = config.ExtrudeCanopyDepthMeters, cw = w + .4f, y1 = Mathf.Min(h + .15f, wallH - .15f), y2 = y1 + .15f;
                    Quad(m, P(-cw, y2, 0f), P(cw, y2, 0f), P(cw, y2, depth), P(-cw, y2, depth), Vector3.up, frame, UV(y2), UV(y2), UV(y2), UV(y2), uv1);
                    Quad(m, P(-cw, y1, 0f), P(cw, y1, 0f), P(cw, y1, depth), P(-cw, y1, depth), Vector3.down, frame, UV(y1), UV(y1), UV(y1), UV(y1), uv1);
                    Quad(m, P(-cw, y1, depth), P(cw, y1, depth), P(cw, y2, depth), P(-cw, y2, depth), n, frame, UV(y1), UV(y1), UV(y2), UV(y2), uv1);
                    Quad(m, P(-cw, y1, 0f), P(-cw, y1, depth), P(-cw, y2, depth), P(-cw, y2, 0f), -t, frame, UV(y1), UV(y1), UV(y2), UV(y2), uv1);
                    Quad(m, P(cw, y1, 0f), P(cw, y1, depth), P(cw, y2, depth), P(cw, y2, 0f), t, frame, UV(y1), UV(y1), UV(y2), UV(y2), uv1);
                }
            }
        }

        private static Color Scale(Color c, float k) => new(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), c.a);

        /// <summary>네모(a b c d · 반시계로 보이는 쪽이 앞) — 삼각형 둘.</summary>
        private static void Quad(MeshParts m, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Color color,
                                 Vector4 ua, Vector4 ub, Vector4 uc, Vector4 ud, Vector4 uv1)
        {
            int s = m.Positions.Count;
            m.Positions.Add(a); m.Positions.Add(b); m.Positions.Add(c); m.Positions.Add(d);
            for (int k = 0; k < 4; k++) { m.Normals.Add(n); m.Colors.Add(color); m.Uv1.Add(uv1); }
            m.Uv0.Add(ua); m.Uv0.Add(ub); m.Uv0.Add(uc); m.Uv0.Add(ud);
            // 앞면 = 법선 쪽에서 볼 때 시계(유니티 · 삼각형 a b c의 앞 법선 = Cross(b − a, c − a)) — 감는 방향을 법선으로 정한다
            Vector3 face = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(face, n) >= 0f) { m.Indices.Add(s); m.Indices.Add(s + 1); m.Indices.Add(s + 2); m.Indices.Add(s); m.Indices.Add(s + 2); m.Indices.Add(s + 3); }
            else { m.Indices.Add(s); m.Indices.Add(s + 2); m.Indices.Add(s + 1); m.Indices.Add(s); m.Indices.Add(s + 3); m.Indices.Add(s + 2); }
        }

        // ── 불 자리 ───────────────────────────────────────────────────

        /// <summary>
        /// 돌출 건물의 불 자리(바닥 가운데 기준 · 지형 m) — 바깥 벽을 따라 <c>extrudeFireSpacingMeters</c>마다 · 층마다(층 높이 <c>extrudeFloorMeters</c>)
        /// 후보를 놓고 도로 쪽 벽(벽에서 바깥으로 나가 건물 칸을 벗어난 뒤 2칸 안에 도시 길) 먼저 고루 고른다. 지붕은 조각 삼각형 가운데.
        /// </summary>
        public FireAnchorModel AnchorsOf(Building b, CityLayout city, SimConfig config, Func<float, float, float> surfaceAt)
        {
            int id = b.Id;
            if (!IsExtruded(id)) return null;
            if (anchorsOf[id] != null) return anchorsOf[id];
            float cell = config.CellSizeMeters, floorM = config.ExtrudeFloorMeters, spacing = config.ExtrudeFireSpacingMeters;
            Vector3 origin = centerOf[id];
            float topOfWalls = baseOf[id] + .3f + heightOf[id];
            var road = new List<FireAnchor>();
            var other = new List<FireAnchor>();
            foreach (var (ga, gb) in wallsOf[id])
            {
                Vector2 d = gb - ga;
                float lenCells = d.magnitude;
                if (lenCells < 1e-4f) continue;
                Vector2 dirG = d / lenCells, normalG = new(dirG.y, -dirG.x);
                bool roadSide = FacesRoad(b, city, (ga + gb) * .5f, normalG);
                int samples = Mathf.Max(1, Mathf.FloorToInt(lenCells * cell / spacing));
                for (int k = 0; k < samples; k++)
                {
                    Vector2 g = Vector2.Lerp(ga, gb, (k + .5f) / samples);
                    float ground = surfaceAt(g.x, g.y);
                    int floors = Mathf.Max(1, Mathf.FloorToInt((topOfWalls - ground) / floorM));
                    for (int f = 0; f < floors; f++)
                    {
                        float y = ground + (f + .55f) * floorM;
                        if (y > topOfWalls - .3f) break;
                        var p = new Vector3(g.x * cell, y, g.y * cell) + new Vector3(normalG.x, 0f, normalG.y) * .05f - origin;
                        (roadSide ? road : other).Add(new FireAnchor { p = p, n = new Vector3(normalG.x, 0f, normalG.y), f = f });
                    }
                }
            }
            int maxWalls = config.OsmOutlineFireWalls;
            FireAnchor[] first = FireLookAnchors.SpreadOrder(road, maxWalls);
            FireAnchor[] rest = FireLookAnchors.SpreadOrder(other, maxWalls - first.Length);
            var walls = new List<FireAnchor>(first);
            walls.AddRange(rest);
            var roofs = new List<FireAnchor>();
            float roofY = topOfWalls;
            foreach (Vector2[] piece in roofsOf[id])
            {
                List<int> tris = ExtrudeGeometry.Triangulate(piece);
                for (int t = 0; t + 2 < tris.Count; t += 3)
                {
                    Vector2 g = (piece[tris[t]] + piece[tris[t + 1]] + piece[tris[t + 2]]) / 3f;
                    roofs.Add(new FireAnchor { p = new Vector3(g.x * cell, roofY + .05f, g.y * cell) - origin, n = Vector3.up, f = -1 });
                }
            }
            Bounds bounds = boundsOf[id];
            var model = new FireAnchorModel
            {
                id = "extrude:" + id,
                height = topOfWalls - origin.y,
                size = new Vector3(bounds.size.x, topOfWalls - origin.y, bounds.size.z),
                walls = walls.ToArray(),
                roofs = FireLookAnchors.SpreadOrder(roofs, config.OsmOutlineFireRoofs),
            };
            anchorsOf[id] = model;
            return model;
        }

        /// <summary>불 효과 행렬의 원점(바닥 가운데 · 지형 m).</summary>
        public Vector3 OriginOf(int id) => centerOf[id];

        /// <summary>벽 가운데 g(격자)에서 바깥(normal)으로 — 건물 칸을 벗어난 뒤 2칸 안에 도시 길이 있나.</summary>
        public static bool FacesRoad(Building b, CityLayout city, Vector2 g, Vector2 normal)
        {
            for (float t = .02f; t < 30f; t += .1f)
            {
                Vector2 q = g + normal * t;
                if (b.Covers(Mathf.FloorToInt(q.x), Mathf.FloorToInt(q.y))) continue;
                for (float u = 0f; u <= 2f; u += .5f)
                {
                    Vector2 r = q + normal * u;
                    if (city.RoadClassAt(Mathf.FloorToInt(r.x), Mathf.FloorToInt(r.y)) != RoadClass.None) return true;
                }
                return false;
            }
            return false;
        }
    }
}
