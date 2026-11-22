using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 스쿠퍼가 수면을 낮게 스치며 물을 퍼 올릴 수 있는 <b>직선 활주 구간</b> 하나.
    /// 시작과 끝은 격자 좌표(셀 중심이 +0.5)다 — 선분이 지나는 모든 셀이 수면이다.
    ///
    /// 구간은 지도가 만들어질 때 정해진 수면에서 한 번 구하고 판이 바뀌어도 그대로다
    /// (<see cref="FireGrid.ScoopRuns"/>가 캐시한다). 도로가 하천을 가로지른 자리는 다리라
    /// 수면이 아니므로 구간이 거기서 끊긴다.
    /// </summary>
    public readonly struct ScoopRun
    {
        public readonly Vector2 start;
        public readonly Vector2 end;

        public ScoopRun(Vector2 start, Vector2 end)
        {
            this.start = start;
            this.end = end;
        }

        public float Length => Vector2.Distance(start, end);

        public Vector2 Midpoint => (start + end) * 0.5f;

        /// <summary>끝에서 시작으로 거꾸로 달리는 같은 구간. 더 가까운 쪽 끝으로 들어가려고 쓴다.</summary>
        public ScoopRun Reversed => new(end, start);

        /// <summary>
        /// 달리는 방향의 방위(도). 화면 위(격자 +y)가 0, 시계 방향으로 커진다 —
        /// 지도를 읽는 사람이 쓰는 방위라 보고서 표에 그대로 찍는다.
        /// </summary>
        public float BearingDegrees
        {
            get
            {
                Vector2 d = end - start;
                float degrees = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg;
                return degrees < 0f ? degrees + 360f : degrees;
            }
        }

        public override string ToString() =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture,
                          "({0:F1},{1:F1})→({2:F1},{3:F1}) 길이 {4:F1}셀 방위 {5:F0}°",
                          start.x, start.y, end.x, end.y, Length, BearingDegrees);
    }

    /// <summary>
    /// 지도에서 스쿠퍼 급수 구간을 찾는다.
    ///
    /// <b>정의</b> — 지나는 셀이 <b>하나도 빠짐없이</b> 수면인 선분 중 어느 쪽으로도 더 늘릴 수 없는 것.
    /// 선분이 스치는 셀까지 센다(셀 모서리를 살짝 치는 것도 그 셀을 지난 것이다). 방향은 2.8도 간격
    /// 64방향(180도를 64등분)이고, 방향마다 0.25셀 간격 평행선을 수면의 경계 상자 안에 깔아 각 선이 지나는 셀을
    /// 하나씩 따라간다(격자 순회 — 표본을 띄엄띄엄 찍지 않는다). 양 끝은 0.25셀씩 안으로 줄여 활주가 물가에서
    /// 시작하고 끝나지 않게 하고, 활주선에서 양옆 0.15셀 떨어진 평행선도 수면만 지나야 한다(물가 셀을 스치는 선은
    /// 모서리 0.01셀 차이로 유효와 무효가 갈려 부동소수 오차에 흔들린다).
    ///
    /// 하천이 폭 3칸으로 굽이쳐서 곧은 구간은 축 방향이 아니라 비스듬히 누운 좁은 띠 안에 있다 — 폭 3칸 띠 안에
    /// 길이 L짜리 선이 들어가려면 각도 오차가 1.5/L 라디안(L=60이면 1.4도) 안이어야 해서, 8방향이나 16방향으로는
    /// 가장 긴 구간을 놓친다. 처음 16방향 · 0.5셀 표본으로 만들었더니 셀 모서리를 건너뛰는 표본이 「수면만 지난다」고
    /// 잘못 통과시켰고(독립 구현으로 0.02셀 간격 대조에서 9개 중 5개가 어긋났다) 가장 긴 구간도 61.9셀 대신 57.0셀이었다.
    ///
    /// 같은 곧은 구간 위에서 평행선·이웃 방향이 거의 같은 선분을 수십 개 만들므로, 긴 것부터 골라 가며
    /// <b>중점이 이미 고른 구간의 짧은 쪽 길이의 절반 안</b>에 드는 후보는 버린다. 남는 목록이 「서로 다른 급수 구간」이고
    /// 보고서 표와 게임의 구간 선택이 같은 목록을 쓴다.
    ///
    /// 결정론적이다 — 난수가 없고, 정렬 키가 (길이 내림차순, 시작 x, 시작 y, 끝 x, 끝 y)로 동률이 없다.
    /// </summary>
    public static class ScoopRunFinder
    {
        /// <summary>180도를 나눈 방향 수. 2.8125도 간격.</summary>
        public const int Directions = 64;

        /// <summary>평행선 간격(셀). 폭 3칸 띠 안에서 선이 들어갈 자리를 놓치지 않을 만큼 촘촘하다.</summary>
        private const float LineSpacing = 0.25f;

        /// <summary>구간 양 끝을 안으로 줄이는 양(셀).</summary>
        private const float EndMargin = 0.25f;

        /// <summary>
        /// 활주선에서 양옆으로 이만큼 떨어진 평행선도 수면이어야 한다(셀). 물가 셀을 스치는 선 — 모서리 0.01셀 차이로
        /// 유효와 무효가 갈리는 선 — 을 거르고, 활주가 하천 가장자리에 붙어 육지 위를 나는 것처럼 보이지 않게 한다.
        /// </summary>
        private const float ClearanceCells = 0.15f;

        /// <summary>중점이 짧은 쪽 길이의 이 비율 안에 들면 같은 구간으로 본다.</summary>
        private const float SameStretchFraction = 0.5f;

        private delegate void IntervalVisitor(Vector2 origin, Vector2 direction, float tStart, float tEnd);

        /// <summary>길이 <paramref name="minLengthCells"/> 이상인 서로 다른 급수 구간. 긴 것부터.</summary>
        public static List<ScoopRun> Find(FireGrid grid, float minLengthCells)
        {
            var candidates = new List<ScoopRun>();

            ForEachWaterInterval(grid, minLengthCells + 2f * EndMargin, (origin, direction, tStart, tEnd) =>
            {
                Vector2 a = origin + direction * (tStart + EndMargin);
                Vector2 b = origin + direction * (tEnd - EndMargin);
                if (HasClearance(grid, a, b, direction)) candidates.Add(new ScoopRun(a, b));
            });

            return Thin(candidates);
        }

        /// <summary>
        /// 지도에서 가장 긴 곧은 수면의 길이(셀) — <see cref="Find"/>와 같은 규칙(양옆 여유 포함)으로. 수면이 없으면 0.
        /// 구간이 하나도 없을 때 「가장 긴 곧은 수면이 N셀뿐이다」를 말하려고 쓴다. 목록을 만들지 않는다 —
        /// 지금까지 최고보다 긴 마디만 양옆 여유를 검사하므로 싸다.
        /// </summary>
        public static float LongestLength(FireGrid grid)
        {
            float longest = 0f;

            ForEachWaterInterval(grid, 0f, (origin, direction, tStart, tEnd) =>
            {
                float length = tEnd - tStart - 2f * EndMargin;
                if (length <= longest) return;

                Vector2 a = origin + direction * (tStart + EndMargin);
                Vector2 b = origin + direction * (tEnd - EndMargin);
                if (HasClearance(grid, a, b, direction)) longest = length;
            });

            return longest;
        }

        /// <summary>활주선 a→b를 양옆 <see cref="ClearanceCells"/>씩 민 평행선 둘도 수면만 지나는지.</summary>
        private static bool HasClearance(FireGrid grid, Vector2 a, Vector2 b, Vector2 direction)
        {
            var side = new Vector2(-direction.y, direction.x) * ClearanceCells;
            return SegmentIsWater(grid, a + side, b + side) && SegmentIsWater(grid, a - side, b - side);
        }

        /// <summary>선분 a→b가 지나는 셀이 전부 수면인지. 마디 탐색과 같은 격자 순회를 쓴다.</summary>
        private static bool SegmentIsWater(FireGrid grid, Vector2 a, Vector2 b)
        {
            Vector2 d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f) return grid.IsWater(Mathf.FloorToInt(a.x), Mathf.FloorToInt(a.y));

            bool whole = false;
            ScanLine(grid, a, d / length, 0f, length, length - 0.001f, (o, dir, ts, te) => whole = true);
            return whole;
        }

        /// <summary>
        /// 모든 방향·평행선에서 「수면 셀만 이어진 마디」를 찾아 알린다(길이 <paramref name="minInterval"/> 이상).
        /// 마디는 선 위의 매개변수(t = 시작점에서의 거리) 구간 [tStart, tEnd]로 준다.
        /// </summary>
        private static void ForEachWaterInterval(FireGrid grid, float minInterval, IntervalVisitor visit)
        {
            if (grid == null || !TryWaterBounds(grid, out int minX, out int minY, out int maxX, out int maxY))
                return;

            // 상자는 수면 셀들의 바깥 경계다(셀 [minX, maxX] 전체를 덮는다).
            float left = minX, bottom = minY, right = maxX + 1f, top = maxY + 1f;
            var centre = new Vector2((left + right) * 0.5f, (bottom + top) * 0.5f);
            float reach = Mathf.Sqrt((right - left) * (right - left) + (top - bottom) * (top - bottom)) * 0.5f + 1f;
            int lines = Mathf.CeilToInt(reach / LineSpacing);

            for (int k = 0; k < Directions; k++)
            {
                float theta = k * Mathf.PI / Directions;
                var along = new Vector2(Mathf.Cos(theta), Mathf.Sin(theta));
                var across = new Vector2(-along.y, along.x);

                for (int line = -lines; line <= lines; line++)
                {
                    Vector2 origin = centre + across * (line * LineSpacing);
                    if (!ClipToBox(origin, along, left, bottom, right, top, out float t0, out float t1)) continue;

                    ScanLine(grid, origin, along, t0, t1, minInterval, visit);
                }
            }
        }

        /// <summary>
        /// 선분 [t0, t1]이 지나는 셀을 순서대로 따라가며 수면이 끊기지 않고 이어진 마디를 알린다.
        /// 격자 순회(Amanatides–Woo) — 한 번에 셀 경계 하나씩 넘으므로 지나는 셀을 빠뜨리지 않는다.
        /// </summary>
        private static void ScanLine(FireGrid grid, Vector2 origin, Vector2 direction,
                                     float t0, float t1, float minInterval, IntervalVisitor visit)
        {
            Vector2 p = origin + direction * t0;
            int cx = Mathf.FloorToInt(p.x), cy = Mathf.FloorToInt(p.y);

            float ax = Mathf.Abs(direction.x), ay = Mathf.Abs(direction.y);
            int stepX = direction.x > 0f ? 1 : -1, stepY = direction.y > 0f ? 1 : -1;

            float deltaX = ax > 1e-6f ? 1f / ax : float.PositiveInfinity;
            float deltaY = ay > 1e-6f ? 1f / ay : float.PositiveInfinity;

            // 현재 셀을 벗어나는 지점의 t. 한 축이 선과 나란하면 그 축으로는 안 벗어난다.
            float nextX = ax > 1e-6f ? t0 + (direction.x > 0f ? cx + 1f - p.x : p.x - cx) / ax : float.PositiveInfinity;
            float nextY = ay > 1e-6f ? t0 + (direction.y > 0f ? cy + 1f - p.y : p.y - cy) / ay : float.PositiveInfinity;

            float cellEnter = t0;
            bool inRun = false;
            float runStart = 0f, runEnd = 0f;

            while (cellEnter < t1)
            {
                float cellExit = Mathf.Min(Mathf.Min(nextX, nextY), t1);

                if (grid.IsWater(cx, cy))
                {
                    if (!inRun) { inRun = true; runStart = cellEnter; }
                    runEnd = cellExit;
                }
                else if (inRun)
                {
                    inRun = false;
                    if (runEnd - runStart >= minInterval) visit(origin, direction, runStart, runEnd);
                }

                // 다음 셀. 두 경계를 동시에 지나는 모서리면 한 축씩 차례로 넘는다(사이의 셀은 길이 0으로 지난다).
                if (nextX < nextY) { cx += stepX; nextX += deltaX; }
                else { cy += stepY; nextY += deltaY; }

                cellEnter = cellExit;
            }

            if (inRun && runEnd - runStart >= minInterval) visit(origin, direction, runStart, runEnd);
        }

        /// <summary>직선 origin + t·direction이 상자 [left,right]×[bottom,top] 안에 있는 t 구간. 닿지 않으면 false.</summary>
        private static bool ClipToBox(Vector2 origin, Vector2 direction,
                                      float left, float bottom, float right, float top,
                                      out float t0, out float t1)
        {
            t0 = float.NegativeInfinity;
            t1 = float.PositiveInfinity;

            return Slab(origin.x, direction.x, left, right, ref t0, ref t1) &&
                   Slab(origin.y, direction.y, bottom, top, ref t0, ref t1) &&
                   t0 < t1;
        }

        private static bool Slab(float origin, float direction, float low, float high, ref float t0, ref float t1)
        {
            if (Mathf.Abs(direction) < 1e-6f) return origin >= low && origin <= high;

            float a = (low - origin) / direction, b = (high - origin) / direction;
            if (a > b) (a, b) = (b, a);

            t0 = Mathf.Max(t0, a);
            t1 = Mathf.Min(t1, b);
            return true;
        }

        /// <summary>
        /// 긴 것부터 고르며 같은 구간 위의 겹친 후보를 버린다. 동률이 없는 정렬 키라 순서가 항상 같다.
        /// </summary>
        private static List<ScoopRun> Thin(List<ScoopRun> candidates)
        {
            candidates.Sort(LongestFirst);

            var kept = new List<ScoopRun>();
            foreach (ScoopRun candidate in candidates)
            {
                Vector2 mid = candidate.Midpoint;
                float length = candidate.Length;

                bool duplicate = false;
                foreach (ScoopRun other in kept)
                {
                    float near = SameStretchFraction * Mathf.Min(length, other.Length);
                    if ((mid - other.Midpoint).sqrMagnitude >= near * near) continue;

                    duplicate = true;
                    break;
                }

                if (!duplicate) kept.Add(candidate);
            }

            return kept;
        }

        private static int LongestFirst(ScoopRun a, ScoopRun b)
        {
            int byLength = b.Length.CompareTo(a.Length);
            if (byLength != 0) return byLength;

            int c = a.start.x.CompareTo(b.start.x);
            if (c != 0) return c;
            c = a.start.y.CompareTo(b.start.y);
            if (c != 0) return c;
            c = a.end.x.CompareTo(b.end.x);
            return c != 0 ? c : a.end.y.CompareTo(b.end.y);
        }

        /// <summary>수면 셀의 경계 셀 번호(양끝 포함). 수면이 하나도 없으면 false — 평행선을 지도 전체에 헛돌리지 않으려는 것이다.</summary>
        private static bool TryWaterBounds(FireGrid grid, out int minX, out int minY, out int maxX, out int maxY)
        {
            minX = minY = int.MaxValue;
            maxX = maxY = int.MinValue;

            for (int y = 0; y < grid.Height; y++)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!grid.IsWater(x, y)) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            return minX != int.MaxValue;
        }
    }
}
