using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// 철길(생성기 v9 · 2026-12-23) — 자갈길(폭 config) 위 선로 두 줄(침목 + 레일) · 선로 밑 어두운 띠 · 선로 끝 차막이.
    /// 침목 · 레일은 카메라가 낮을 때만 그린다(<see cref="SimConfig.CityRailDetailHeightMeters"/>) — 높으면 어두운 띠 두 줄로 읽힌다. 기차는 없다.
    /// </summary>
    public sealed partial class CityStreets
    {
        // 그리기 치수(m) — 모양 상수. 폭 · 간격 · 상세 높이는 SimConfig.
        private const float GravelLift = .09f, RailBedLift = .10f, SleeperLift = .11f, RailTopLift = .26f;
        private const float BedMeters = 2.7f, SleeperLengthMeters = 2.5f, SleeperWidthMeters = .28f, SleeperThickMeters = .08f, SleeperEveryMeters = .65f;
        private const float GaugeMeters = 1.5f, RailWidthMeters = .14f, RailSampleMeters = 1.5f;
        /// <summary>선로 끝이 다른 선로에서 이보다 멀면 차막이를 둔다(칸).</summary>
        private const float RailJoinCells = .15f;

        /// <summary>검사용 — 차막이 수 · 침목 수.</summary>
        public int RailBuffers { get; private set; }
        public int RailSleepers { get; private set; }
        private System.Func<float, float, float> railSurface;
        private float railDetailHeight, railCell;

        private void BuildRail(CityLayout city, SimConfig config, System.Func<Vector2, float> height, float cell, Builder[] parts)
        {
            RailBuffers = RailSleepers = 0;
            railSurface = null;
            if (city.RailTracks.Count == 0) return;
            railDetailHeight = config.CityRailDetailHeightMeters;
            railCell = cell;
            float half = city.RailHalfMeters / cell, track = config.CityRailTrackSpacingMeters * .5f / cell;
            var sampled = new List<List<Vector2>>();
            foreach (Vector2[] line in city.RailTracks) sampled.Add(Resample(Chaikin(Chaikin(line)), RailSampleMeters / cell));

            for (int k = 0; k < sampled.Count; k++)
            {
                List<Vector2> points = sampled[k];
                if (points.Count < 2) continue;
                Vector2[] normal = Normals(points);
                Strip(parts[(int)Part.Gravel], points, normal, 0f, half, GravelLift, height, cell);
                foreach (float side in new[] { -track, track })
                {
                    Strip(parts[(int)Part.RailBed], points, normal, side, BedMeters * .5f / cell, RailBedLift, height, cell);
                    foreach (float rail in new[] { -GaugeMeters * .5f / cell, GaugeMeters * .5f / cell })
                        RailBar(parts[(int)Part.RailSteel], points, normal, side + rail, height, cell);
                    Sleepers(parts[(int)Part.RailSleeper], points, side, height, cell);
                }
                // 선로 끝(강가 · 도시 경계) — 낮은 차막이. 다른 선로에 붙은 끝(갈림)은 뺀다.
                for (int end = 0; end < 2; end++)
                {
                    Vector2 at = end == 0 ? points[0] : points[^1];
                    Vector2 from = end == 0 ? points[1] : points[^2];
                    if (JoinsOther(sampled, k, at)) continue;
                    Vector2 dir = (at - from).normalized, across = new(-dir.y, dir.x);
                    float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                    foreach (float side in new[] { -track, track })
                    {
                        Vector2 p = at - dir * (.6f / cell) + across * side;
                        var center = new Vector3(p.x * cell, height(p), p.y * cell);
                        parts[(int)Part.RailRed].Box(center + Vector3.up * .55f, new Vector3(2.4f, .7f, .45f), yaw);
                        parts[(int)Part.White].Box(center + Vector3.up * .57f, new Vector3(2.42f, .16f, .47f), yaw);
                        foreach (float leg in new[] { -.8f, .8f })
                        {
                            Vector2 l = p + across * (leg / cell);
                            parts[(int)Part.Pole].Box(new Vector3(l.x * cell, height(l) + .25f, l.y * cell), new Vector3(.18f, .5f, .18f), yaw);
                        }
                    }
                    RailBuffers++;
                }
            }
        }

        private static bool JoinsOther(List<List<Vector2>> lines, int self, Vector2 p)
        {
            for (int k = 0; k < lines.Count; k++)
            {
                if (k == self) continue;
                List<Vector2> line = lines[k];
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    Vector2 a = line[i], d = line[i + 1] - a;
                    float t = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0f;
                    if ((a + d * t - p).magnitude < RailJoinCells) return true;
                }
            }
            return false;
        }

        private static List<Vector2> Chaikin(IReadOnlyList<Vector2> line)
        {
            var result = new List<Vector2>();
            if (line.Count < 3) { result.AddRange(line); return result; }
            result.Add(line[0]);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                if (i > 0) result.Add(Vector2.Lerp(line[i], line[i + 1], .25f));
                if (i + 2 < line.Count) result.Add(Vector2.Lerp(line[i], line[i + 1], .75f));
            }
            result.Add(line[line.Count - 1]);
            return result;
        }

        private static List<Vector2> Resample(List<Vector2> line, float step)
        {
            var result = new List<Vector2>();
            if (line.Count == 0) return result;
            result.Add(line[0]);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                int n = Mathf.Max(1, Mathf.CeilToInt((line[i + 1] - line[i]).magnitude / step));
                for (int j = 1; j <= n; j++) result.Add(Vector2.Lerp(line[i], line[i + 1], j / (float)n));
            }
            return result;
        }

        private static Vector2[] Normals(List<Vector2> points)
        {
            var normal = new Vector2[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 dir = (points[Mathf.Min(points.Count - 1, i + 1)] - points[Mathf.Max(0, i - 1)]).normalized;
                normal[i] = new Vector2(-dir.y, dir.x);
            }
            return normal;
        }

        /// <summary>선에서 옆으로 offset(칸) 옮긴 띠(반폭 half · 지형을 따라).</summary>
        private static void Strip(Builder into, List<Vector2> points, Vector2[] normal, float offset, float half, float lift, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p) => new(p.x * cell, height(p) + lift, p.y * cell);
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i] + normal[i] * offset, b = points[i + 1] + normal[i + 1] * offset;
                into.Quad(P(a - normal[i] * half), P(b - normal[i + 1] * half), P(b + normal[i + 1] * half), P(a + normal[i] * half), Vector3.up);
            }
        }

        /// <summary>레일 하나 — 윗면과 양옆면(높이 RailTopLift).</summary>
        private static void RailBar(Builder into, List<Vector2> points, Vector2[] normal, float offset, System.Func<Vector2, float> height, float cell)
        {
            Vector3 P(Vector2 p, float lift) => new(p.x * cell, height(p) + lift, p.y * cell);
            float half = RailWidthMeters * .5f / cell;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i] + normal[i] * offset, b = points[i + 1] + normal[i + 1] * offset;
                Vector2 al = a - normal[i] * half, ar = a + normal[i] * half, bl = b - normal[i + 1] * half, br = b + normal[i + 1] * half;
                into.Quad(P(al, RailTopLift), P(bl, RailTopLift), P(br, RailTopLift), P(ar, RailTopLift), Vector3.up);
                var side = new Vector3(normal[i].x, 0f, normal[i].y);
                into.Quad(P(al, SleeperLift), P(bl, SleeperLift), P(bl, RailTopLift), P(al, RailTopLift), -side);
                into.Quad(P(br, SleeperLift), P(ar, SleeperLift), P(ar, RailTopLift), P(br, RailTopLift), side);
            }
        }

        private void Sleepers(Builder into, List<Vector2> points, float offset, System.Func<Vector2, float> height, float cell)
        {
            float next = SleeperEveryMeters * .5f, walked = 0f;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector2 a = points[i], d = points[i + 1] - a;
                float length = d.magnitude * cell;
                if (length < 1e-4f) continue;
                Vector2 dir = d.normalized, across = new(-dir.y, dir.x);
                float yaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg;
                while (next <= walked + length)
                {
                    Vector2 p = a + d * ((next - walked) / length) + across * offset;
                    into.Box(new Vector3(p.x * cell, height(p) + SleeperLift + SleeperThickMeters * .5f, p.y * cell),
                             new Vector3(SleeperLengthMeters, SleeperThickMeters, SleeperWidthMeters), yaw);
                    RailSleepers++;
                    next += SleeperEveryMeters;
                }
                walked += length;
            }
        }

        /// <summary>침목 · 레일을 이번 화면에 그리는가 — 카메라가 땅에서 낮을 때만.</summary>
        private bool RailDetailVisible(Camera camera, Matrix4x4 toWorld)
        {
            if (railSurface == null) return true;
            Vector3 local = toWorld.inverse.MultiplyPoint3x4(camera.transform.position);
            return local.y - railSurface(local.x / railCell, local.z / railCell) <= railDetailHeight;
        }
    }
}
