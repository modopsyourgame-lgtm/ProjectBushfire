using System.Collections.Generic;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire.Render
{
    public readonly struct SurfacePoint
    {
        public readonly Vector3 P, N;
        public SurfacePoint(Vector3 p, Vector3 n) { P = p; N = n; }
    }

    /// <summary>
    /// 건물 하나의 겉면(세계 좌표 · 2026-12-25) — 모델(표면 지도 + 자리 행렬 · 앞집 · 뒷집)이거나 돌출 건물(외곽선 벽). 물줄기 겨냥 · 가림이 읽는다.
    /// </summary>
    public sealed class BuildingShape
    {
        private struct Part { public SurfaceModel Model; public Matrix4x4 World, Local; }
        private readonly List<Part> parts = new();
        private readonly List<(Vector3 A, Vector3 B, Vector3 N)> walls = new();
        private readonly List<Vector2[]> roofs = new();
        private float baseY, topY;
        private Bounds bounds;
        private bool empty = true;

        public Bounds Bounds => bounds;
        public bool Extruded => walls.Count > 0;
        /// <summary>모델 조각 (모델 id · 자리 행렬) — 검사가 같은 자리의 실제 메시와 대 본다.</summary>
        public IEnumerable<(string Id, Matrix4x4 World)> ModelParts()
        {
            foreach (Part p in parts) yield return (p.Model.Id, p.World);
        }
        public IReadOnlyList<(Vector3 A, Vector3 B, Vector3 N)> Walls => walls;
        public IReadOnlyList<Vector2[]> Roofs => roofs;
        public float BaseY => baseY;
        public float TopY => topY;

        private void Encapsulate(Vector3 p)
        {
            if (empty) { bounds = new Bounds(p, Vector3.zero); empty = false; }
            else bounds.Encapsulate(p);
        }

        public void AddModel(SurfaceModel model, Matrix4x4 world)
        {
            parts.Add(new Part { Model = model, World = world, Local = world.inverse });
            for (int k = 0; k < 8; k++)
                Encapsulate(world.MultiplyPoint3x4(new Vector3((k & 1) == 0 ? model.Min.x : model.Max.x, (k & 2) == 0 ? model.Min.y : model.Max.y, (k & 4) == 0 ? model.Min.z : model.Max.z)));
        }

        /// <summary>돌출 건물 — 벽(세계 · 바닥 높이의 두 끝과 바깥 법선) · 지붕 조각(세계 xz) · 바닥 · 지붕 높이(세계 y).</summary>
        public void SetExtruded(IEnumerable<(Vector3 A, Vector3 B, Vector3 N)> wallList, IEnumerable<Vector2[]> roofPieces, float baseWorld, float topWorld)
        {
            walls.AddRange(wallList);
            roofs.AddRange(roofPieces);
            baseY = baseWorld;
            topY = topWorld;
            foreach (var (a, b, _) in walls) { Encapsulate(new Vector3(a.x, baseWorld, a.z)); Encapsulate(new Vector3(b.x, topWorld, b.z)); }
        }

        public bool Inside(Vector3 w)
        {
            if (empty || !bounds.Contains(w)) return false;
            if (walls.Count > 0)
            {
                if (w.y < baseY || w.y > topY) return false;
                var p = new Vector2(w.x, w.z);
                foreach (Vector2[] piece in roofs) if (ExtrudeGeometry.Inside(piece, p)) return true;
                return false;
            }
            foreach (Part part in parts) if (part.Model.Inside(part.Local.MultiplyPoint3x4(w))) return true;
            return false;
        }

        /// <summary>선분이 건물을 지나가나 — 0.4m 간격 표본.</summary>
        public bool Blocks(Vector3 from, Vector3 to)
        {
            float length = Vector3.Distance(from, to);
            int n = Mathf.Max(1, Mathf.CeilToInt(length / .4f));
            for (int i = 0; i <= n; i++) if (Inside(Vector3.Lerp(from, to, i / (float)n))) return true;
            return false;
        }

        /// <summary>보는 쪽(viewer)을 향한 면에서 그 높이의 표면 점들.</summary>
        public void PointsAt(float worldY, Vector3 viewer, List<SurfacePoint> into)
        {
            if (walls.Count > 0)
            {
                float y = Mathf.Clamp(worldY, baseY + .8f, topY - .4f);
                foreach (var (a, b, n) in walls)
                {
                    float length = Vector3.Distance(a, b);
                    int count = Mathf.Max(1, Mathf.FloorToInt(length / 1.2f));
                    for (int k = 0; k < count; k++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, (k + .5f) / count);
                        p.y = y;
                        if (Vector3.Dot(n, viewer - p) > 0f) into.Add(new SurfacePoint(p, n));
                    }
                }
                return;
            }
            foreach (Part part in parts)
            {
                SurfaceModel m = part.Model;
                Vector3 origin = part.World.MultiplyPoint3x4(Vector3.zero);
                float scale = part.World.GetColumn(1).magnitude;
                int row = Mathf.Clamp(m.RowOf((worldY - origin.y) / Mathf.Max(1e-4f, scale)), 0, m.Rows - 1);
                for (int face = 0; face < 4; face++)
                {
                    Vector3 n = part.World.MultiplyVector(SurfaceModel.Normals[face]).normalized;
                    for (int col = 0; col < m.Cols[face]; col++)
                    {
                        if (!m.TrySample(face, col, row, out Vector3 local)) continue;
                        Vector3 p = part.World.MultiplyPoint3x4(local);
                        if (Vector3.Dot(n, viewer - p) > 0f) into.Add(new SurfacePoint(p, n));
                    }
                }
            }
        }

        /// <summary>그 점에서 가장 가까운 표면 점(법선이 비슷한 면).</summary>
        public bool Nearest(Vector3 point, Vector3 normal, out SurfacePoint found)
        {
            found = default;
            float best = float.MaxValue;
            if (walls.Count > 0)
            {
                float y = Mathf.Clamp(point.y, baseY + .8f, topY - .4f);
                foreach (var (a, b, n) in walls)
                {
                    if (Vector3.Dot(n, normal) < .3f) continue;
                    Vector3 ab = b - a;
                    ab.y = 0f;
                    Vector3 ap = point - a;
                    ap.y = 0f;
                    float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                    Vector3 p = a + ab * t;
                    p.y = y;
                    float d = (p - point).sqrMagnitude;
                    if (d < best) { best = d; found = new SurfacePoint(p, n); }
                }
                return best < float.MaxValue;
            }
            foreach (Part part in parts)
            {
                SurfaceModel m = part.Model;
                Vector3 localPoint = part.Local.MultiplyPoint3x4(point), localNormal = part.Local.MultiplyVector(normal).normalized;
                int face = 0;
                float facing = float.MinValue;
                for (int f = 0; f < 4; f++)
                {
                    float d = Vector3.Dot(SurfaceModel.Normals[f], localNormal);
                    if (d > facing) { facing = d; face = f; }
                }
                int row0 = Mathf.Clamp(m.RowOf(localPoint.y), 0, m.Rows - 1);
                for (int spread = 2; spread < m.Rows + 2; spread *= 4)   // 그 높이에 표면이 없으면 더 넓게
                {
                    bool any = false;
                    for (int row = Mathf.Max(0, row0 - spread); row <= Mathf.Min(m.Rows - 1, row0 + spread); row++)
                        for (int col = 0; col < m.Cols[face]; col++)
                        {
                            if (!m.TrySample(face, col, row, out Vector3 local)) continue;
                            any = true;
                            Vector3 p = part.World.MultiplyPoint3x4(local);
                            float d = (p - point).sqrMagnitude;
                            if (d < best) { best = d; found = new SurfacePoint(p, part.World.MultiplyVector(SurfaceModel.Normals[face]).normalized); }
                        }
                    if (any) break;
                }
            }
            return best < float.MaxValue;
        }
    }

    /// <summary>검사용 문 — 게임이 쓰는 불 자리 · 가림 모으기를 편집기 검사에서 그대로 부른다.</summary>
    public static class SprayAimCheck
    {
        private static BuildingFireLook look;

        public static void ActiveSites(Building b, BuildingFires fires, CityLayout city, BuildingBoxes boxes, Matrix4x4 toWorld,
                                       System.Func<float, float, float> surfaceAt, SimConfig config, float heat, List<SurfacePoint> into)
        {
            look ??= new BuildingFireLook();
            look.ActiveSites(b, fires, city, boxes, toWorld, surfaceAt, config, heat, into);
        }

        public static void Blockers(BuildingFires fires, Building own, Vector2 from, System.Func<int, BuildingShape> shapeOf,
                                    HashSet<int> seen, List<BuildingShape> into) =>
            WaterLook.CollectBlockers(fires, own, from, shapeOf, seen, into);
    }

    /// <summary>
    /// 물줄기 겨냥(2026-12-25 · 표시 전용 — 시뮬의 사거리 · 물 · 정차는 안 건드린다). 노즐에서 보이는 면의 가장 가까운 불 자리 → 없으면 불 높이의
    /// 노즐 쪽 표면 점. 포물선이 다른 건물을 지나가면 더 높이 넘기고, 그래도 안 되면 다음 점.
    /// </summary>
    public static class WaterAim
    {
        public const float MaxPeak = 60f;
        // 보통 → 낮게(처마 · 발코니 밑으로) → 거의 곧게 → 높이(다른 건물 위로)
        private static readonly float[] PeakTries = { 1f, .6f, .3f, .05f, 1.7f, 2.8f, 4.5f };
        private static readonly float[] ShareOffsets = { 0f, 1.6f, -1.6f, 3.2f, -3.2f };

        public struct Result
        {
            public Vector3 Target, Normal;
            public float Peak;
            public bool Clear, OnSite;
        }

        public static float BasePeak(Vector3 nozzle, Vector3 target)
        {
            float distance = Mathf.Max(3f, new Vector2(target.x - nozzle.x, target.z - nozzle.z).magnitude);
            return Mathf.Clamp(distance * .16f + 1.2f, 1.4f, 9f);
        }

        public static Vector3 PointAt(Vector3 nozzle, Vector3 target, float peak, float s) =>
            Vector3.Lerp(nozzle, target, s) + Vector3.up * (peak * 4f * s * (1f - s));

        /// <summary>소방차 지붕 노즐(세계) — 겨누는 쪽으로 2.6m · 높이 3.1m. 벽에 바짝 선 차는 노즐이 벽 안이 되지 않게 물린다.</summary>
        public static Vector3 RoofNozzle(Vector3 truck, Vector3 toward, BuildingShape own = null)
        {
            Vector3 flat = toward - truck;
            flat.y = 0f;
            Vector3 along = flat.normalized;
            Vector3 nozzle = truck + Vector3.up * 3.1f + along * 2.6f;
            if (own != null)
                for (int i = 1; i <= 14 && (own.Inside(nozzle) || own.Inside(nozzle + along * .6f)); i++)
                    nozzle = truck + Vector3.up * 3.1f + along * (2.6f - .4f * i);
            return nozzle;
        }

        /// <summary>포물선이 다른 건물을 · (끝 직전까지) 자기 건물을 지나가지 않나.</summary>
        public static bool Clear(BuildingShape own, IReadOnlyList<BuildingShape> others, Vector3 nozzle, Vector3 target, float peak)
        {
            float length = Vector3.Distance(nozzle, target) + peak * 2f;
            int n = Mathf.Clamp(Mathf.CeilToInt(length / .4f), 24, 240);
            for (int i = 1; i < n; i++)
            {
                float s = i / (float)n;
                Vector3 p = PointAt(nozzle, target, peak, s);
                if (others != null)
                    for (int k = 0; k < others.Count; k++)
                        if (Grazes(others[k], p)) return false;
                if (s < .99f && (target - p).sqrMagnitude > .36f && own.Inside(p)) return false;
            }
            return true;
        }

        /// <summary>그 노즐 · 목표에 쓸 포물선 높이(다른 건물을 안 지나가는 가장 낮은 것).</summary>
        public static float PeakFor(BuildingShape own, IReadOnlyList<BuildingShape> others, Vector3 nozzle, Vector3 target)
        {
            TryPeaks(own, others, nozzle, target, out float peak);
            return peak;
        }

        /// <summary>점이 다른 건물 안이거나 바로 곁(0.5m — 얇은 차양 · 간판)인가.</summary>
        private static bool Grazes(BuildingShape shape, Vector3 p) =>
            shape.Inside(p) || shape.Inside(p + Vector3.down * .5f) || shape.Inside(p + Vector3.right * .5f) || shape.Inside(p + Vector3.left * .5f) ||
            shape.Inside(p + Vector3.forward * .5f) || shape.Inside(p + Vector3.back * .5f);

        private static bool Seen(BuildingShape own, Vector3 nozzle, SurfacePoint s) =>
            Vector3.Dot(s.N, (nozzle - s.P).normalized) > .1f && !own.Blocks(nozzle, s.P + s.N * .8f);

        private static bool TryPeaks(BuildingShape own, IReadOnlyList<BuildingShape> others, Vector3 nozzle, Vector3 target, out float peak)
        {
            float basePeak = BasePeak(nozzle, target);
            foreach (float k in PeakTries)
            {
                peak = Mathf.Min(MaxPeak, basePeak * k);
                if (Clear(own, others, nozzle, target, peak)) return true;
            }
            peak = Mathf.Min(MaxPeak, basePeak * PeakTries[^1]);
            return false;
        }

        /// <param name="sites">그 건물의 불 자리(세계).</param>
        /// <param name="aimY">불 자리가 안 보일 때 겨누는 높이(세계 y — 불 난 층).</param>
        /// <param name="share">같은 불에 쏘는 차 가운데 몇 번째(0부터) — 목표를 조금씩 나눈다.</param>
        public static Result Choose(BuildingShape own, IReadOnlyList<SurfacePoint> sites, Vector3 nozzle, float aimY, int share,
                                    IReadOnlyList<BuildingShape> others)
        {
            var candidates = new List<(float Score, SurfacePoint Point, bool Site)>();
            if (sites != null)
                foreach (SurfacePoint s in sites)
                    if (Seen(own, nozzle, s)) candidates.Add(((s.P - nozzle).magnitude, s, true));
            candidates.Sort((a, b) => a.Score.CompareTo(b.Score));

            var points = new List<SurfacePoint>();
            var facade = new List<(float Score, SurfacePoint Point, bool Site)>();
            foreach (float dy in new[] { 0f, -3f, 3f, -6f, 6f })
            {
                points.Clear();
                own.PointsAt(aimY + dy, nozzle, points);
                foreach (SurfacePoint s in points)
                {
                    float horizontal = new Vector2(s.P.x - nozzle.x, s.P.z - nozzle.z).magnitude;
                    facade.Add((horizontal + Mathf.Abs(dy) * 4f, s, false));
                }
                if (facade.Count > 0 && Mathf.Abs(dy) >= 3f) break;
            }
            if (facade.Count == 0)
            {
                // 노즐이 건물 바로 곁이거나 안 — 노즐 쪽 먼 곳에서 본 면을 쓴다(허공을 겨누지 않게).
                Vector3 away = nozzle - own.Bounds.center;
                away.y = 0f;
                points.Clear();
                own.PointsAt(aimY, own.Bounds.center + (away.sqrMagnitude > .01f ? away.normalized : Vector3.forward) * 500f, points);
                foreach (SurfacePoint s in points) facade.Add(((s.P - nozzle).magnitude, s, false));
            }
            facade.Sort((a, b) => a.Score.CompareTo(b.Score));
            int seen = 0;
            foreach (var c in facade)
            {
                if (!Seen(own, nozzle, c.Point)) continue;
                candidates.Add(c);
                if (++seen >= 24) break;
            }
            if (candidates.Count == 0 && facade.Count > 0) candidates.Add(facade[0]);   // 다 가려졌다 — 노즐에 가장 가까운 면
            if (candidates.Count == 0) return default;

            Result chosen = default;
            bool picked = false;
            int tried = 0;
            foreach (var c in candidates)
            {
                if (++tried > 16) break;
                bool clear = TryPeaks(own, others, nozzle, c.Point.P, out float peak);
                if (!picked || clear)
                {
                    chosen = new Result { Target = c.Point.P, Normal = c.Point.N, Peak = peak, Clear = clear, OnSite = c.Site };
                    picked = true;
                }
                if (clear) break;
            }

            if (share > 0)
            {
                Vector3 tangent = Vector3.Cross(Vector3.up, chosen.Normal).normalized;
                Vector3 desired = chosen.Target + tangent * ShareOffsets[share % ShareOffsets.Length];
                if (own.Nearest(desired, chosen.Normal, out SurfacePoint side) && Seen(own, nozzle, side) &&
                    TryPeaks(own, others, nozzle, side.P, out float peak))
                    chosen = new Result { Target = side.P, Normal = side.N, Peak = peak, Clear = true, OnSite = chosen.OnSite };
            }
            return chosen;
        }
    }
}
