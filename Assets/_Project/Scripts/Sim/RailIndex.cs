using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 선로 중심선(격자 좌표)까지의 거리(생성기 v9 · 2026-12-23) — 생성기 · 그리기 · 나무 · 풀 · 검사가 같은 것을 쓴다.
    /// 만든 뒤에는 읽기만 하므로 배경 스레드(풀)에서 불러도 된다. 거리는 <see cref="ReachCells"/>까지만 잰다(그 밖은 무한).
    /// </summary>
    public sealed class RailIndex
    {
        public const float ReachCells = 1.5f;

        private readonly Dictionary<Vector2Int, List<(Vector2 a, Vector2 b)>> buckets = new();

        public RailIndex(IReadOnlyList<Vector2[]> tracks)
        {
            foreach (Vector2[] line in tracks)
                for (int i = 0; i + 1 < line.Length; i++)
                {
                    Vector2 a = line[i], b = line[i + 1];
                    var min = Vector2.Min(a, b) - Vector2.one * ReachCells;
                    var max = Vector2.Max(a, b) + Vector2.one * ReachCells;
                    for (int y = Mathf.FloorToInt(min.y); y <= Mathf.FloorToInt(max.y); y++)
                        for (int x = Mathf.FloorToInt(min.x); x <= Mathf.FloorToInt(max.x); x++)
                        {
                            var key = new Vector2Int(x, y);
                            if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<(Vector2, Vector2)>();
                            list.Add((a, b));
                        }
                }
        }

        /// <summary>점 → 가장 가까운 선로 중심선(칸). <see cref="ReachCells"/> 안에 없으면 +∞.</summary>
        public float Distance(Vector2 p)
        {
            if (!buckets.TryGetValue(new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y)), out var list)) return float.PositiveInfinity;
            float best = float.PositiveInfinity;
            foreach (var (a, b) in list)
            {
                Vector2 d = b - a;
                float t = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0f;
                best = Mathf.Min(best, (a + d * t - p).magnitude);
            }
            return best <= ReachCells ? best : float.PositiveInfinity;
        }

        /// <summary>선분 p–q가 선로 중심선을 45° 넘게 꺾어 건너는가(선로와 거의 나란히 비스듬히 걸치는 것은 건너는 것으로 안 친다).</summary>
        public bool Crosses(Vector2 p, Vector2 q)
        {
            int n = Mathf.Max(1, Mathf.CeilToInt((q - p).magnitude));
            for (int k = 0; k <= n; k++)
            {
                Vector2 at = Vector2.Lerp(p, q, k / (float)n);
                if (!buckets.TryGetValue(new Vector2Int(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y)), out var list)) continue;
                foreach (var (a, b) in list)
                {
                    float d = Cross(q - p, b - a);
                    if (Mathf.Abs(d) < 1e-9f) continue;
                    float s = Cross(a - p, b - a) / d, t = Cross(a - p, q - p) / d;
                    if (s >= 0f && s <= 1f && t >= 0f && t <= 1f && Mathf.Abs(Vector2.Dot((q - p).normalized, (b - a).normalized)) < .7f) return true;
                }
            }
            return false;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        /// <summary>칸 (x, y)의 네모가 선로 중심선에서 <paramref name="half"/>칸(≤ <see cref="ReachCells"/>) 안에 드는가 — 선분과 네모의 거리.</summary>
        public bool CellTouches(int x, int y, float half)
        {
            var min = new Vector2(x, y);
            var max = new Vector2(x + 1, y + 1);
            // 네모를 덮을 수 있는 선분은 네모와 이웃 점의 묶음에 있다(묶음은 ReachCells만큼 넓게 담겨 있다).
            if (!buckets.TryGetValue(new Vector2Int(x, y), out var list)) return false;
            foreach (var (a, b) in list)
                if (SegmentRectDistance(a, b, min, max) <= half) return true;
            return false;
        }

        private static float SegmentRectDistance(Vector2 a, Vector2 b, Vector2 min, Vector2 max)
        {
            // 선분이 네모를 지나면 0(Liang–Barsky).
            Vector2 d = b - a;
            float t0 = 0f, t1 = 1f;
            bool Clip(float p, float q)
            {
                if (Mathf.Abs(p) < 1e-9f) return q >= 0f;
                float r = q / p;
                if (p < 0f) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
            if (Clip(-d.x, a.x - min.x) && Clip(d.x, max.x - a.x) && Clip(-d.y, a.y - min.y) && Clip(d.y, max.y - a.y)) return 0f;
            // 아니면 선분 끝 → 네모, 네모 귀퉁이 → 선분 중 가장 가까운 것.
            float ToRect(Vector2 p) => (p - Vector2.Max(min, Vector2.Min(max, p))).magnitude;
            float ToSegment(Vector2 p)
            {
                float t = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0f;
                return (a + d * t - p).magnitude;
            }
            float best = Mathf.Min(ToRect(a), ToRect(b));
            best = Mathf.Min(best, ToSegment(min), ToSegment(max));
            return Mathf.Min(best, ToSegment(new Vector2(min.x, max.y)), ToSegment(new Vector2(max.x, min.y)));
        }
    }
}
