using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 돌출 건물의 모양 규칙(그리기 · 검사가 같이 쓴다 · 2026-12-18 빈 블록 채우기 2차) — OSM 외곽선(<see cref="BuildingPlan.Outline"/>)을
    /// 건물 칸(<see cref="Building.Parts"/>) 안으로 잘라 조각들로 만든다. 조각끼리 맞닿은 변(같은 건물 칸 경계)은 안쪽이라 벽을 안 세운다.
    /// 좌표는 격자(칸) 단위. 안쪽 구멍(중정)은 안 판다 — 바깥 고리 하나만.
    /// 2026-12-19 그리기에서 시뮬로 옮겼다 — 생성기 v7이 입구 · 보행로를 그리기와 같은 벽으로 정한다.
    /// </summary>
    public static class ExtrudeGeometry
    {
        private const float Eps = 1e-4f;

        /// <summary>외곽선 조각(반시계 · 격자 좌표)과 그 조각을 자른 사각형. 외곽선이 없으면 null.</summary>
        public static List<(Vector2[] Piece, RectInt Rect)> Pieces(BuildingPlan plan, Building b, out Vector2[] ring) => Pieces(plan, b.Parts, out ring);

        /// <summary>건물 칸(사각형들)만으로 — 생성기 v7이 아직 <see cref="Building"/>이 없을 때(2026-12-19).</summary>
        public static List<(Vector2[] Piece, RectInt Rect)> Pieces(BuildingPlan plan, IEnumerable<RectInt> parts, out Vector2[] ring)
        {
            ring = null;
            if (plan.Outline == null || plan.Outline.Length < 3) return null;
            ring = Ccw(Clean(plan.Outline));
            if (ring.Length < 3) return null;
            var pieces = new List<(Vector2[], RectInt)>();
            foreach (RectInt r in parts)
            {
                Vector2[] piece = ClipRect(ring, r);
                if (piece != null && piece.Length >= 3 && Mathf.Abs(SignedArea(piece)) > 1e-4f) pieces.Add((piece, r));
            }
            if (pieces.Count == 0)
            {
                // 외곽선이 건물 칸과 안 겹친다(좌표 반올림 · 아주 좁은 외곽선 — 2026-12-18 실측 99채 중 1채) — 건물 칸 사각형 그대로 세운다.
                ring = null;
                foreach (RectInt r in parts)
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
        public static List<(Vector2 A, Vector2 B)> Walls(List<(Vector2[] Piece, RectInt Rect)> pieces, Vector2[] ring, Building b) => Walls(pieces, ring, b.Covers);

        public static List<(Vector2 A, Vector2 B)> Walls(List<(Vector2[] Piece, RectInt Rect)> pieces, Vector2[] ring, Func<int, int, bool> covers)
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
                        if (covers(Mathf.FloorToInt(across.x), Mathf.FloorToInt(across.y))) continue;   // 같은 건물 칸 — 안쪽 변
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

}
