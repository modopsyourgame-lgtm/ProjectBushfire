using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 물줄기 겨냥 전수 검사(2026-12-25 claude/spray-aim) — 불이 날 수 있는 모든 건물을 정차 자리에서 쏜다(지붕 노즐 두 대 · 대원 · 고층은 사다리차,
    /// 고층은 5층 · 10층). 물줄기 끝과 <b>그리는 메시</b>(모델 삼각형 · 돌출 벽) 사이 거리, 끝에 닿기 전에 자기 건물을 지나가는 수,
    /// 다른 건물을 뚫는 수를 잰다. 「전」 = 옛 겨냥(칸 사각형 모서리 · 건물 가운데).
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Spray Aim")]
        public static void RunSprayAim() => Run("물줄기 겨냥", CheckSprayAim);

        /// <summary>모델 좌표 삼각형의 1m 격자 — 거리 · 선분 교차.</summary>
        private sealed class TriGrid
        {
            private const float Cell = 1f;
            private readonly Vector3[] tri;
            private readonly Dictionary<Vector3Int, List<int>> cells = new();
            private readonly int[] stamp;
            private int visit;

            public TriGrid(Vector3[] triangles)
            {
                tri = triangles;
                stamp = new int[tri.Length / 3];
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    Vector3Int lo = Key(Vector3.Min(tri[i], Vector3.Min(tri[i + 1], tri[i + 2])));
                    Vector3Int hi = Key(Vector3.Max(tri[i], Vector3.Max(tri[i + 1], tri[i + 2])));
                    for (int x = lo.x; x <= hi.x; x++)
                        for (int y = lo.y; y <= hi.y; y++)
                            for (int z = lo.z; z <= hi.z; z++)
                            {
                                var key = new Vector3Int(x, y, z);
                                if (!cells.TryGetValue(key, out List<int> list)) cells[key] = list = new List<int>();
                                list.Add(i);
                            }
                }
            }

            private static Vector3Int Key(Vector3 p) => Vector3Int.FloorToInt(p / Cell);

            /// <summary>그 상자에 걸친 삼각형(첫 꼭짓점 번호).</summary>
            public void Query(Vector3 min, Vector3 max, List<int> into)
            {
                into.Clear();
                visit++;
                Vector3Int lo = Key(min), hi = Key(max);
                for (int x = lo.x; x <= hi.x; x++)
                    for (int y = lo.y; y <= hi.y; y++)
                        for (int z = lo.z; z <= hi.z; z++)
                            if (cells.TryGetValue(new Vector3Int(x, y, z), out List<int> list))
                                foreach (int i in list)
                                    if (stamp[i / 3] != visit) { stamp[i / 3] = visit; into.Add(i); }
            }

            public Vector3 this[int i] => tri[i];
        }

        private sealed class Solid
        {
            // 모델 조각
            public readonly List<(TriGrid Grid, Matrix4x4 World, Matrix4x4 Local, float Scale)> Models = new();
            // 돌출 건물 벽(세계 삼각형)
            public TriGrid Walls;
            public BuildingShape Shape;
            private static readonly List<int> found = new();

            public float Distance(Vector3 p, float reach = 4f)
            {
                float best = float.MaxValue;
                void Measure(TriGrid grid, Matrix4x4 world, Vector3 localPoint, float localReach)
                {
                    grid.Query(localPoint - Vector3.one * localReach, localPoint + Vector3.one * localReach, found);
                    foreach (int i in found)
                        best = Mathf.Min(best, PointTriangle(p, world.MultiplyPoint3x4(grid[i]), world.MultiplyPoint3x4(grid[i + 1]), world.MultiplyPoint3x4(grid[i + 2])));
                }
                foreach (var part in Models) Measure(part.Grid, part.World, part.Local.MultiplyPoint3x4(p), reach / Mathf.Max(.01f, part.Scale));
                if (Walls != null) Measure(Walls, Matrix4x4.identity, p, reach);
                return Mathf.Min(best, reach);
            }

            /// <summary>선분 a→b가 처음 면에 닿는 비율(0~1) — 안 닿으면 거짓.</summary>
            public bool Hit(Vector3 a, Vector3 b, out float t)
            {
                float best = float.MaxValue;
                void Test(TriGrid grid, Vector3 la, Vector3 lb)
                {
                    grid.Query(Vector3.Min(la, lb), Vector3.Max(la, lb), found);
                    foreach (int i in found)
                        if (SegmentTriangle(la, lb, grid[i], grid[i + 1], grid[i + 2], out float at) && at < best) best = at;
                }
                foreach (var part in Models) Test(part.Grid, part.Local.MultiplyPoint3x4(a), part.Local.MultiplyPoint3x4(b));
                if (Walls != null) Test(Walls, a, b);
                t = best;
                if (best <= 1f) return true;
                if (Walls != null && Shape.Inside(b)) { t = 1f; return true; }   // 돌출 건물의 지붕으로 들어간다
                return false;
            }
        }

        private static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return ap.magnitude;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return bp.magnitude;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return cp.magnitude;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return (p - (b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6))))).magnitude;
            float denom = 1f / (va + vb + vc);
            return (p - (a + ab * (vb * denom) + ac * (vc * denom))).magnitude;
        }

        private static bool SegmentTriangle(Vector3 from, Vector3 to, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 dir = to - from, e1 = b - a, e2 = c - a;
            Vector3 pvec = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, pvec);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            Vector3 tvec = from - a;
            float u = Vector3.Dot(tvec, pvec) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 qvec = Vector3.Cross(tvec, e1);
            float v = Vector3.Dot(dir, qvec) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, qvec) * inv;
            return t >= 0f && t <= 1f;
        }

        private sealed class AimTally
        {
            public int Shots, Far, Through, Other, OnSite, Blocked;
            public float Worst, Sum;
            public void Add(float distance, bool through, bool other)
            {
                Shots++;
                if (distance > .5f) Far++;
                if (through) Through++;
                if (other) Other++;
                Worst = Mathf.Max(Worst, distance);
                Sum += distance;
            }
            public override string ToString() => Shots == 0 ? "—" :
                $"끝이 0.5m 밖 {Far,4}({Far * 100f / Shots,5:F1}%) · 최악 {(Worst >= 3.99f ? "≥4" : Worst.ToString("F2"))}m · 자기 건물 뚫음 {Through,4} · 다른 건물 뚫음 {Other,4}";
        }

        private static bool CheckSprayAim(StringBuilder report)
        {
            var (config, catalog) = Assets();
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.Grid.City;
            FireGrid grid = session.Grid;
            var boxes = new BuildingBoxes();
            boxes.Bind(palette, config);
            float cell = config.CellSizeMeters;
            Func<float, float, float> flat = (x, y) => 0f;
            Matrix4x4 toWorld = Matrix4x4.identity;
            BuildingShape ShapeOf(int id) => boxes.ShapeOf(fires.All[id], fires, city, flat, toWorld);

            var grids = new Dictionary<string, TriGrid>();
            var solids = new Dictionary<int, Solid>();
            var fallbackModels = new HashSet<string>();
            Solid SolidOf(int id)
            {
                if (solids.TryGetValue(id, out Solid solid)) return solid;
                BuildingShape shape = ShapeOf(id);
                solid = new Solid { Shape = shape };
                if (shape.Extruded)
                {
                    var tri = new List<Vector3>();
                    foreach (var (a, b, _) in shape.Walls)
                    {
                        Vector3 a0 = new(a.x, shape.BaseY, a.z), b0 = new(b.x, shape.BaseY, b.z), a1 = new(a.x, shape.TopY, a.z), b1 = new(b.x, shape.TopY, b.z);
                        tri.Add(a0); tri.Add(b0); tri.Add(b1); tri.Add(a0); tri.Add(b1); tri.Add(a1);
                    }
                    solid.Walls = new TriGrid(tri.ToArray());
                }
                else
                    foreach (var (modelId, world) in shape.ModelParts())
                    {
                        string key = modelId;
                        if (!grids.TryGetValue(key, out TriGrid g))
                        {
                            MeshyModel model = MeshyLibrary.Get(modelId);
                            if (model == null) { fallbackModels.Add(modelId); continue; }
                            FireLookAnchorBake.ReadTriangles(model, out Vector3[] tri, out _);
                            grids[key] = g = new TriGrid(tri);
                        }
                        solid.Models.Add((g, world, world.inverse, world.GetColumn(0).magnitude));
                    }
                solids[id] = solid;
                return solid;
            }

            // ── 불 붙이기 — 고층은 두 판(5층 · 10층) ──
            var high = fires.All.Where(b => b.HighRise && b.CanIgnite).ToList();
            var low = fires.All.Where(b => !b.HighRise && b.CanIgnite).ToList();
            float range = grid.SprayRangeCells(config);
            Vector2 from = city.Center;
            var sites = new List<SurfacePoint>();
            var blockers = new List<BuildingShape>();
            var seen = new HashSet<int>();
            var before = new SortedDictionary<string, AimTally>();
            var after = new SortedDictionary<string, AimTally>();
            var worstList = new List<(float d, string what)>();
            int noSpot = 0, onSite = 0, unclear = 0, total = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var chooseMs = new List<double>();

            var shapeIds = new Dictionary<BuildingShape, int>();
            var depth = new int[4];   // 「후」의 자기 뚫음이 끝에서 얼마나 앞인가: 1m 안 · 2m 안 · 4m 안 · 그 밖
            float throughAt = 0f;
            bool Pierces(Solid own, Vector3 nozzle, Vector3 target, float peak, out bool through, out bool other)
            {
                through = other = false;
                throughAt = 0f;
                const int steps = 48;
                Vector3 previous = WaterAim.PointAt(nozzle, target, peak, 0f);
                for (int i = 1; i <= steps; i++)
                {
                    Vector3 next = WaterAim.PointAt(nozzle, target, peak, i / (float)steps);
                    if (!through && own.Hit(previous, next, out float t) && (throughAt = (Vector3.Lerp(previous, next, t) - target).magnitude) > .6f) through = true;
                    if (!other)
                        foreach (BuildingShape shape in blockers)
                        {
                            Bounds bounds = shape.Bounds;
                            bounds.Expand(2f);
                            if (!bounds.Contains(previous) && !bounds.Contains(next)) continue;
                            if (BlockerSolid(shape).Hit(previous, next, out _)) { other = true; break; }
                        }
                    previous = next;
                }
                return through || other;
            }

            Solid BlockerSolid(BuildingShape shape) => SolidOf(shapeIds[shape]);

            void Shot(Building b, string kind, Solid own, BuildingShape shape, Vector2 truckGrid, Vector3 aimFrom, Vector3 oldNozzle,
                      Vector3 oldTarget, float aimY, int share, bool ladder, string group)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                WaterAim.Result chosen = WaterAim.Choose(shape, sites, aimFrom, aimY, share, blockers);
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                chooseMs.Add(ms);
                Vector3 nozzle = aimFrom;
                float peak = chosen.Peak;
                if (ladder)
                {
                    Vector3 back = aimFrom - chosen.Target;
                    back.y = 0f;
                    nozzle = chosen.Target + back.normalized * Mathf.Max(1f, config.LadderTipStandoffMeters) + Vector3.up * .8f;
                    peak = WaterAim.PeakFor(shape, blockers, nozzle, chosen.Target);
                }
                total++;
                if (chosen.OnSite) onSite++;
                if (!chosen.Clear) unclear++;
                string key = group + " · " + kind;
                if (!after.TryGetValue(key, out AimTally now)) after[key] = now = new AimTally();
                if (!before.TryGetValue(key, out AimTally old)) before[key] = old = new AimTally();
                Pierces(own, nozzle, chosen.Target, peak, out bool through, out bool other);
                if (through) depth[throughAt <= 1f ? 0 : throughAt <= 2f ? 1 : throughAt <= 4f ? 2 : 3]++;
                float distance = own.Distance(chosen.Target);
                now.Add(distance, through, other);
                if ((distance > .5f || through || other) && worstList.Count < 2000)
                    worstList.Add((distance + (through ? 100f : 0f) + (other ? 200f : 0f),
                        $"건물 {b.Id} {(shape.Extruded ? "돌출" : "모델")} {kind} 거리 {distance:F2}m{(through ? " · 자기 뚫음" : "")}{(other ? " · 다른 건물 뚫음" : "")}{(chosen.Clear ? "" : " · 가림")} 자리 {truckGrid.x:F1},{truckGrid.y:F1}"));

                Vector3 oldFrom = oldNozzle;
                if (kind.StartsWith("지붕"))
                {
                    Vector3 flatDir = oldTarget - new Vector3(truckGrid.x * cell, 0f, truckGrid.y * cell);
                    flatDir.y = 0f;
                    oldFrom = new Vector3(truckGrid.x * cell, 0f, truckGrid.y * cell) + Vector3.up * 3.1f + flatDir.normalized * 2.6f;
                }
                if (ladder) oldFrom = nozzle;
                float oldPeak = WaterAim.BasePeak(oldFrom, oldTarget);
                Pierces(own, oldFrom, oldTarget, oldPeak, out through, out other);
                old.Add(own.Distance(oldTarget), through, other);
            }

            void RunBuildings(List<Building> list, int floorWanted)
            {
                foreach (Building b in list)
                {
                    int floor = b.HighRise ? Mathf.Min(floorWanted, b.Floors(config)) : 1;
                    if (b.State != BuildingState.Intact) continue;
                    fires.IgniteForTest(b, floor);
                    List<ParkSpotPlanner.Candidate> candidates = ParkSpotPlanner.Candidates(grid, config, b, default, 0f, range);
                    var taken = new List<Vector2>();
                    var spots = new List<ParkSpotPlanner.Candidate>();
                    for (int k = 0; k < 2; k++)
                        if (ParkSpotPlanner.TryPick(candidates, taken, from, 11f / cell, true, out ParkSpotPlanner.Candidate c) && c.InRange)
                        {
                            spots.Add(c);
                            taken.Add(c.Point);
                        }
                    if (spots.Count == 0) { noSpot++; continue; }

                    BuildingShape shape = ShapeOf(b.Id);
                    Solid own = SolidOf(b.Id);
                    float fireHeight = b.FireHeightMeters(config);
                    float shapeHeight = shape.Bounds.max.y;
                    string group = b.HighRise ? $"고층 {floorWanted}층 불" : shapeHeight > 12f ? "중층(12m 넘음)" : "낮은 건물";
                    group += shape.Extruded ? " · 돌출" : " · 모델";
                    SprayAimCheck.ActiveSites(b, fires, city, boxes, toWorld, flat, config, .55f, sites);
                    float aimY = b.FireFloor > 1 || b.HighRise ? fireHeight : Mathf.Max(1.5f, shapeHeight * .45f);

                    for (int k = 0; k < spots.Count; k++)
                    {
                        Vector2 truckGrid = spots[k].Point;
                        var truck = new Vector3(truckGrid.x * cell, 0f, truckGrid.y * cell);
                        SprayAimCheck.Blockers(fires, b, truckGrid, ShapeOf, seen, blockers);
                        shapeIds.Clear();
                        foreach (int id in seen) shapeIds[ShapeOf(id)] = id;
                        Vector2 near = b.NearestPoint(truckGrid);
                        var toward = new Vector3(near.x * cell, 0f, near.y * cell);
                        // 옛 겨냥 — 고층 · 사다리차는 칸 사각형 모서리의 불 층 · 낮은 건물은 건물 가운데(높이의 반)
                        Vector3 oldTarget = b.HighRise ? toward + Vector3.up * fireHeight
                                                       : new Vector3(b.Center.x * cell, Mathf.Max(2f, shapeHeight * .5f), b.Center.y * cell);
                        Vector3 roof = WaterAim.RoofNozzle(truck, toward, shape);
                        Shot(b, k == 0 ? "지붕" : "지붕 둘째 차", own, shape, truckGrid, roof, roof, oldTarget, aimY, k, false, group);
                        if (k == 0)
                        {
                            Vector3 crewNozzle = Vector3.Lerp(truck, toward, .45f) + Vector3.up * 1.2f;
                            if (!shape.Inside(crewNozzle))
                                Shot(b, "대원", own, shape, truckGrid, crewNozzle, crewNozzle, oldTarget, aimY, 0, false, group);
                            if (b.HighRise)
                            {
                                var above = new Vector3(truck.x, Mathf.Max(4f, aimY), truck.z);
                                Vector3 oldLadder = toward + Vector3.up * fireHeight;
                                Shot(b, "사다리차", own, shape, truckGrid, above, above, oldLadder, aimY, 0, true, group);
                            }
                        }
                    }
                    fires.SetIntensityForTest(b, 0f);
                }
            }

            RunBuildings(low, 1);
            RunBuildings(high, 5);
            // 고층 10층은 새 판에서(한 번 탄 건물은 다시 못 붙인다)
            using (var second = new GameSession(config, catalog, 12345, cityFires: true))
            {
                fires = second.Buildings;
                city = second.Grid.City;
                grid = second.Grid;
                boxes.Release();
                boxes = new BuildingBoxes();
                boxes.Bind(palette, config);
                solids.Clear();
                RunBuildings(fires.All.Where(b => b.HighRise && b.CanIgnite).ToList(), 10);
            }
            boxes.Release();

            report.AppendLine($"  건물 — 낮은/중층 {low.Count} · 고층 {high.Count}(5층 · 10층) · 쏜 수 {total} · 닿는 정차 자리 없음 {noSpot} · " +
                              $"불 자리를 겨눔 {onSite * 100f / Mathf.Max(1, total):F1}% · 높이를 올려도 가림 {unclear} · {watch.Elapsed.TotalSeconds:F0}초");
            chooseMs.Sort();
            report.AppendLine($"  겨냥 고르기 한 번(편집기) — 평균 {chooseMs.Average():F2}ms · 99% {chooseMs[(int)(chooseMs.Count * .99f)]:F2}ms · 최악 {chooseMs[^1]:F2}ms (차가 자리를 옮기거나 불 자리가 바뀔 때만 다시 고른다)");
            var sumBefore = new AimTally();
            var sumAfter = new AimTally();
            foreach (var pair in after)
            {
                AimTally old = before[pair.Key], now = pair.Value;
                report.AppendLine($"  {pair.Key} ({now.Shots}발)\n      전  {old}\n      후  {now}");
                foreach (var (sum, t) in new[] { (sumBefore, old), (sumAfter, now) })
                {
                    sum.Shots += t.Shots; sum.Far += t.Far; sum.Through += t.Through; sum.Other += t.Other; sum.Sum += t.Sum;
                    sum.Worst = Mathf.Max(sum.Worst, t.Worst);
                }
            }
            report.AppendLine($"  합계 {sumAfter.Shots}발\n      전  {sumBefore} · 평균 {sumBefore.Sum / Mathf.Max(1, sumBefore.Shots):F2}m\n      후  {sumAfter} · 평균 {sumAfter.Sum / Mathf.Max(1, sumAfter.Shots):F2}m");
            report.AppendLine($"  후의 자기 뚫음 — 끝에서 1m 안 {depth[0]} · 1~2m {depth[1]} · 2~4m {depth[2]} · 4m 넘게 {depth[3]}");
            if (fallbackModels.Count > 0) report.AppendLine("  모델 없음: " + string.Join(", ", fallbackModels));
            foreach (var (_, what) in worstList.OrderByDescending(w => w.d).Take(25)) report.AppendLine("    · " + what);

            bool ok = true;
            ok &= Expect(report, total > 500, $"충분히 쐈다({total}발)");
            ok &= Expect(report, sumAfter.Far == 0, $"물줄기 끝이 모두 건물 겉면 0.5m 안(밖 {sumAfter.Far}발)");
            ok &= Expect(report, sumAfter.Other == 0, $"다른 건물을 뚫는 물줄기 0(지금 {sumAfter.Other})");
            ok &= Expect(report, sumBefore.Far > total / 20, $"대조 — 옛 겨냥은 겉면에서 벗어난다({sumBefore.Far}발)");
            return ok;
        }
    }
}
