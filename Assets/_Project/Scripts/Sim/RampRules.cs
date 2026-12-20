using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bushfire.Sim
{
    /// <summary>
    /// 주차장 진입로가 차도에 닿는 자리 규칙(2026-12-19 · 사람 지시) — 평지 주차장(그리기가 정한다)과 주차 타워(생성기 v7이 정한다)가 같이 쓴다.
    ///   · 도로의 곧은 구간에 도로와 직각(90 ± <c>parkingRampAngleDegrees</c>)으로 붙인다.
    ///   · 휘어진 구간 · 교차로에서 <c>parkingRampClearMeters</c>(15m) 안에는 두지 않는다 — 진입로 입 가장자리에서 길을 따라 그 거리 안에
    ///     ① 가운데선 방향이 각 허용값보다 많이 도는 곳(휘어짐) ② 다른 길(가로지르는 길)의 아스팔트 · 둥근 모퉁이가 우리 길 가장자리에 닿는 곳(교차로)이 없어야 한다.
    /// 좌표는 격자(칸), 거리는 m. 결정론 — 난수 없음.
    /// </summary>
    public static class RampRules
    {
        /// <summary>진입로가 차도에 닿는 자리의 판정 결과(검사가 그대로 찍는다).</summary>
        public struct Contact
        {
            public bool Ok;
            /// <summary>진입로 방향과 도로 방향 사이 각이 90°에서 벗어난 정도(도).</summary>
            public float AngleOffDegrees;
            /// <summary>입 가장자리에서 앞뒤 clear m 안 가운데선이 가장 많이 돈 각(도).</summary>
            public float CurveDegrees;
            /// <summary>가로지르는 길의 아스팔트 · 모퉁이까지 길을 따라 가장 가까운 거리(m · 입 가장자리 기준 · 없으면 큰 값).</summary>
            public float JunctionMeters;
            public int Line;
            public Vector2 RoadDirection;
            public string Reason;
        }

        /// <summary>
        /// 진입로 입 가운데(차도 아스팔트 가장자리 · 격자) · 진입로 방향(차도 쪽 · 단위) · 반폭(m)으로 판정한다.
        /// </summary>
        /// <param name="clearMeters">교차로 · 휘어진 구간에서 띄울 거리(m). 음수(기본)면 <c>parkingRampClearMeters</c>(15) — 생성기 v8의 둘째 시도만 다른 값(10)을 넘긴다.</param>
        public static Contact Check(RoadField field, Vector2 roadPoint, Vector2 direction, float halfWidthMeters, SimConfig config, float clearMeters = -1f)
        {
            var c = new Contact { JunctionMeters = RoadField.Far, Line = -1, Reason = "" };
            float cell = config.CellSizeMeters, tol = config.ParkingRampAngleDegrees, clear = clearMeters >= 0f ? clearMeters : config.ParkingRampClearMeters;
            if (!field.Nearest(roadPoint + direction * (.5f / cell), out int line, out int index, out float t, out Vector2 roadDir, out float centreMeters))
            {
                c.Reason = "길 없음";
                return c;
            }
            c.Line = line;
            c.RoadDirection = roadDir;
            c.AngleOffDegrees = Mathf.Abs(90f - Vector2.Angle(direction, roadDir));
            if (c.AngleOffDegrees > tol) { c.Reason = $"직각 아님({90f - c.AngleOffDegrees:F0}°)"; return c; }   // 값싼 것부터(나머지는 안 잰다)
            c.CurveDegrees = field.HeadingDeviation(line, index, t, clear + halfWidthMeters);
            if (c.CurveDegrees > tol) { c.Reason = $"휘어진 구간({c.CurveDegrees:F0}°)"; return c; }
            // 교차로 — 우리 길 가장자리 선과 맞은편 가장자리 선(맞은편에서 붙는 T자 길도 교차로다)을 따라 입 가장자리 밖 clear m까지(1m마다)
            // 가로지르는 길의 아스팔트 · 둥근 모퉁이(둥글림 반지름)가 닿나.
            Vector2 farEdge = roadPoint + direction * (2f * Mathf.Max(0f, centreMeters - .5f) / cell);
            foreach (Vector2 edge in new[] { roadPoint, farEdge })
                for (float s = 0f; s <= halfWidthMeters + clear + 1e-3f; s += 1f)
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        Vector2 q = edge + roadDir * (sign * s / cell);
                        float cross = field.CrossingAsphalt(q, line, roadDir);
                        if (cross > RoadField.FilletMeters) continue;
                        float fromMouth = Mathf.Max(0f, s - halfWidthMeters);
                        if (fromMouth < c.JunctionMeters) c.JunctionMeters = fromMouth;
                    }
            bool angleOk = c.AngleOffDegrees <= tol, curveOk = c.CurveDegrees <= tol, junctionOk = c.JunctionMeters >= clear;
            c.Ok = angleOk && curveOk && junctionOk;
            if (!angleOk) c.Reason = $"직각 아님({90f - c.AngleOffDegrees:F0}°)";
            else if (!curveOk) c.Reason = $"휘어진 구간({c.CurveDegrees:F0}°)";
            else if (!junctionOk) c.Reason = $"교차로 {c.JunctionMeters:F0}m";
            return c;
        }

        /// <summary>둥근 모퉁이 · 길 이음매로 보는 거리(m) — 둘째 길의 아스팔트가 이 안이면 두 길이 섞이는 자리다(둥글림 반지름 + 0.5).</summary>
        public const float CornerMeters = RoadField.FilletMeters + .5f;

        /// <summary>
        /// 진입로 입(차도에 닿는 점 · 폭 전체 · 길 방향 −1.5 ~ +0.6m)이 두 길이 섞이는 자리(교차로 둥근 모퉁이 · 폭이 다른 두 길의 이음매)를 피했나.
        /// <see cref="Check"/>의 교차로 거리는 「가로지르는」 길만 본다 — 나란히 이어진 두 길의 이음매(보도가 꺾이는 곳)는 이 검사가 잡는다(2026-12-20 · 캡처에서 봄).
        /// </summary>
        public static bool CornerClear(RoadField field, Vector2 roadPoint, Vector2 direction, float halfWidthMeters, float cell)
        {
            Vector2 tangent = new(-direction.y, direction.x);
            for (int a = -7; a <= 7; a++)
                foreach (float along in new[] { -1.5f, 0f, .6f })
                {
                    Vector2 g = roadPoint + (tangent * (a * halfWidthMeters / 7f) + direction * along) / cell;
                    if (field.SecondLineAsphalt(g) < CornerMeters) return false;
                }
            return true;
        }

        /// <summary>시작점(격자)에서 방향으로 도로 땅(보도 · 연석 · 차도)이 시작하는 거리(m · 0.1m 걸음 · 없으면 큰 값).</summary>
        public static float SidewalkDistance(RoadField field, Vector2 start, Vector2 direction, float cell, float maxMeters = 40f)
        {
            for (float s = 0f; s <= maxMeters; s += .1f)
                if (RoadGeometry.OnRoadLand(field, start + direction * (s / cell))) return s;
            return RoadField.Far;
        }

        /// <summary>
        /// 곧은 진입로 — 시작점(격자)에서 방향으로 폭 2 × 반폭, 가로 세 줄이 저마다 차도 아스팔트(거리 ≤ 0)에 닿을 때까지. 닿기 전 막힌 점이 있거나 maxMeters를 넘으면 실패.
        /// roadPoint = 가운데 줄이 아스팔트에 닿은 점, length = 가운데 줄 길이(m).
        /// </summary>
        public static bool TraceStraight(RoadField field, Vector2 start, Vector2 direction, float halfWidthMeters, float cell, float maxMeters,
                                         Func<Vector2, bool> blocked, out Vector2 roadPoint, out float lengthMeters)
        {
            roadPoint = default;
            lengthMeters = 0f;
            Vector2 tangent = new(-direction.y, direction.x);
            for (int k = -1; k <= 1; k++)
            {
                Vector2 from = start + tangent * (k * halfWidthMeters / cell);
                float hit = -1f;
                for (float s = 0f; s <= maxMeters + 1e-3f; s += .25f)
                {
                    Vector2 p = from + direction * (s / cell);
                    field.Sample(p, out float asphalt, out float outer);
                    if (asphalt <= 0f) { hit = s; break; }
                    if (asphalt > RoadGeometry.CurbMeters && outer > 0f && blocked != null && blocked(p)) return false;   // 도로 땅 밖에서만 막힘을 본다
                }
                if (hit < 0f) return false;
                if (k == 0) { roadPoint = from + direction * (hit / cell); lengthMeters = hit; }
            }
            return true;
        }

        /// <summary>
        /// 주차 타워 차 입구 · 진입로(생성기 v7) — 바깥 벽 중 폭이 진입로 폭 + 1m 이상인 벽에서, 벽 법선 방향 곧은 진입로가 1칸(20m) 안에 차도에 닿고
        /// <see cref="Check"/>를 통과하는 자리. 벽 가운데부터 1m씩 옆으로. 가장 짧은 것(같으면 벽 차례).
        /// </summary>
        public static bool FindTowerRamp(IReadOnlyList<(Vector2[] Piece, RectInt Rect)> pieces, IReadOnlyList<(Vector2 A, Vector2 B)> walls, RoadField field, SimConfig config,
                                         Func<Vector2, bool> blockedOther, out TowerRamp ramp)
        {
            ramp = default;
            float cell = config.CellSizeMeters, width = config.ParkingRampWidthMeters, hw = width * .5f;
            bool Blocked(Vector2 p)
            {
                if (blockedOther != null && blockedOther(p)) return true;
                foreach (var (piece, _) in pieces) if (ExtrudeGeometry.Inside(piece, p)) return true;
                return false;
            }
            bool found = false;
            float best = float.MaxValue;
            List<(Vector2 A, Vector2 B)> merged = BuildingAccess.MergeWalls(walls);
            foreach (var (a, b) in merged)
            {
                float len = (b - a).magnitude * cell;
                if (len < width + 1f) continue;
                Vector2 t = (b - a).normalized, n = new(t.y, -t.x);
                float margin = (hw + .5f) / len;
                for (int m = 0; ; m++)
                {
                    float up = .5f + m / len, down = .5f - m / len;
                    if (up > 1f - margin && down < margin) break;
                    foreach (float f in m == 0 ? new[] { .5f } : new[] { up, down })
                    {
                        if (f > 1f - margin || f < margin) continue;
                        Vector2 opening = Vector2.Lerp(a, b, f);
                        if (!TraceStraight(field, opening + n * (.05f / cell), n, hw, cell, cell, Blocked, out Vector2 roadPoint, out float length)) continue;
                        if (length >= best) continue;
                        if (SidewalkDistance(field, opening, n, cell) < config.ParkingBarrierRoomMeters) continue;   // 차단봉 · 표지판 자리(입구와 보도 사이)
                        Contact contact = Check(field, roadPoint, n, hw, config);
                        if (!contact.Ok) continue;
                        best = length;
                        found = true;
                        ramp = new TowerRamp(opening, n, t, roadPoint, length);
                    }
                }
            }
            return found;
        }
    }

    /// <summary>주차 타워 차 입구 · 진입로(생성기 v7 · 격자 좌표 · 그리기 전용 — 저장 안 함, 같은 시드면 같다).</summary>
    public readonly struct TowerRamp
    {
        /// <summary>1층 벽 위 차 입구 가운데 · 바깥 법선(차도 쪽) · 벽 방향 · 진입로가 차도 아스팔트에 닿는 점.</summary>
        public readonly Vector2 Opening, Normal, Tangent, RoadPoint;
        public readonly float LengthMeters;
        public TowerRamp(Vector2 opening, Vector2 normal, Vector2 tangent, Vector2 roadPoint, float lengthMeters)
        {
            Opening = opening; Normal = normal; Tangent = tangent; RoadPoint = roadPoint; LengthMeters = lengthMeters;
        }
    }
}
