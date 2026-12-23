using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 철길(생성기 v9 · 2026-12-23) — 선로 중심선에서 자갈길 폭 안에 건물 칸 · 주차장 · 진입로 · 보행로 · 나무가 없는가.
    /// 선로를 1m 간격으로 걸으며 폭 방향 1m 간격 점을 훑는다. 나무는 그리기(CityStreets)가 실제로 심은 자리를 읽는다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Railway (v9)")]
        public static void RunRailway() => Run("철길(v9)", CheckRailway);

        /// <summary>대조 — 생성기 v8(건널목 전)의 소방서 거리.</summary>
        public static void RunStationsV8Reference()
        {
            GameSession.CityGeneratorForNewGames = 8;
            try { RunStationsV2(); }
            finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }
        }

        /// <summary>차고 · 헬기장 · 활주로 자리(산 것 · 안 산 것 모두)와 본부가 덮는 칸 — 선로가 피해야 하는 곳.</summary>
        private static HashSet<Vector2Int> StationSiteCells(FireGrid grid, SimConfig config)
        {
            var units = new Bushfire.Units.UnitManager(grid, config);
            var method = typeof(Bushfire.Units.UnitManager).GetMethod("GetStationSites", BindingFlags.NonPublic | BindingFlags.Instance);
            var sites = (System.Collections.IEnumerable)method.Invoke(units, new object[] { grid });
            var cells = new HashSet<Vector2Int>();
            foreach (FireStation site in sites)
            {
                cells.Add(site.Cell);
                foreach (Vector2Int c in site.AirFootprint.allPositionsWithin) cells.Add(c);
                foreach (Vector2Int c in site.GarageFootprint.allPositionsWithin) cells.Add(c);
            }
            foreach (Vector2Int c in grid.City.HeadquartersLot.allPositionsWithin) cells.Add(c);
            return cells;
        }

        private static float Length(Vector2[] line, float cell)
        {
            float meters = 0f;
            for (int i = 0; i + 1 < line.Length; i++) meters += (line[i + 1] - line[i]).magnitude * cell;
            return meters;
        }

        private static IEnumerable<Vector2> Dense(Vector2[] line, float step)
        {
            for (int i = 0; i + 1 < line.Length; i++)
            {
                int n = Mathf.Max(1, Mathf.CeilToInt((line[i + 1] - line[i]).magnitude / step));
                for (int k = 0; k <= n; k++) yield return Vector2.Lerp(line[i], line[i + 1], k / (float)n);
            }
        }

        private static float DistanceToLine(Vector2[] line, Vector2 p)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i + 1 < line.Length; i++)
            {
                Vector2 a = line[i], d = line[i + 1] - a;
                float t = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector2.Dot(p - a, d) / d.sqrMagnitude) : 0f;
                best = Mathf.Min(best, (a + d * t - p).magnitude);
            }
            return best;
        }

        private static bool CheckRailway(StringBuilder report)
        {
            var (source, catalog) = Assets();
            var (streets, grid, config) = BuildProbeStreets(source, catalog);
            CityLayout city = grid.City;
            float cell = config.CellSizeMeters;
            bool ok = Expect(report, city.GeneratorVersion == CityLayout.LatestGenerator && city.GeneratorVersion >= 9, $"새 게임 = 생성기 v{city.GeneratorVersion}");
            float meters = 0f;
            foreach (Vector2[] line in city.RailTracks)
                for (int i = 0; i + 1 < line.Length; i++) meters += (line[i + 1] - line[i]).magnitude * cell;
            report.AppendLine($"  · 건널목 {streets.RailCrossings.Count}곳: " + string.Join(" ", streets.RailCrossings.Select(c => FormattableString.Invariant($"{c.x:0.#},{c.y:0.#}"))));
            report.AppendLine($"  · 선로 {city.RailTracks.Count}줄(" + string.Join(" · ", city.RailTracks.Select((line, k) => $"{(k == 0 ? "본선" : "지선")} {Length(line, cell):0}m × {city.RailTrackCounts[k]}")) +
                              $") · 합 {meters:0}m · 터널 입구 {streets.RailTunnels} · 침목 {streets.RailSleepers} · 자갈길 {city.RailHalfMeters * 2f:0.#}m");
            ok &= Expect(report, city.RailTracks.Count == 2 && streets.RailTunnels == 1, "본선 + 지선 · 지선 끝은 터널 입구 하나");

            // 선로가 끝나는 곳 — 지도 끝 · 화물역 · 본선(지선이 갈라지는 곳)뿐.
            var badEnds = new List<string>();
            CityLayout.RailStation station = city.RailFreightStation;
            for (int k = 0; k < city.RailTracks.Count; k++)
                foreach (Vector2 end in new[] { city.RailTracks[k][0], city.RailTracks[k][^1] })
                {
                    bool edge = end.x <= .05f || end.y <= .05f || end.x >= grid.Width - .05f || end.y >= grid.Height - .05f;
                    bool atStation = station != null && (end - station.End).magnitude < .1f;
                    bool onOther = city.RailTracks.Where((_, j) => j != k).Any(line => DistanceToLine(line, end) < .2f);
                    if (!edge && !atStation && !onOther) badEnds.Add($"{k}:{end.x:0.#},{end.y:0.#}");
                }
            ok &= Expect(report, badEnds.Count == 0, $"선로 끝은 지도 끝 · 화물역 · 갈림뿐(그 밖 {badEnds.Count} {string.Join(" ", badEnds)})");

            // 도심 조각(① · 왼쪽 위)에는 선로가 없다.
            var downtownTile = new Rect(36f, 100f, 61f, 61f);
            int downtownPoints = city.RailTracks.Sum(line => line.Count(p => downtownTile.Contains(p)));
            ok &= Expect(report, downtownPoints == 0, $"① 도심 조각의 선로 점 {downtownPoints}");

            // 승강장 — 도로에서 닿고(1칸 안), 기지 · 물 · 건물 칸을 안 덮는다.
            Rect pad = station.Platform;
            bool byRoad = false;
            for (int y = Mathf.FloorToInt(pad.yMin) - 1; y <= Mathf.FloorToInt(pad.yMax) + 1; y++)
                for (int x = Mathf.FloorToInt(pad.xMin) - 1; x <= Mathf.FloorToInt(pad.xMax) + 1; x++)
                    byRoad |= city.RoadClassAt(x, y) != RoadClass.None;
            ok &= Expect(report, byRoad, $"화물역 승강장 {pad.width * cell:0}×{pad.height * cell:0}m ({pad.xMin:0.#},{pad.yMin:0.#}) · 도로 옆");

            // 터널 내리막 — 땅이 파이는 네모에 길 · 건물 · 물 · 승강장이 없어야 한다.
            Rect trench = station.Trench;
            var trenchCells = new List<Vector2Int>();
            for (int y = Mathf.FloorToInt(trench.yMin); y <= Mathf.FloorToInt(trench.yMax); y++)
                for (int x = Mathf.FloorToInt(trench.xMin - .1f); x <= Mathf.FloorToInt(trench.xMax); x++) trenchCells.Add(new Vector2Int(x, y));
            int trenchRoad = trenchCells.Count(c => city.RoadClassAt(c.x, c.y) != RoadClass.None), trenchWater = trenchCells.Count(c => grid.IsWater(c.x, c.y)),
                trenchBuilt = city.Buildings.Count(plan => plan.AllParts().Any(part => new Rect(part.x, part.y, part.width, part.height).Overlaps(trench)));
            int roadRails = streets.RailCrossings.Count(c => trench.Contains(c));
            ok &= Expect(report, trenchRoad == 0 && trenchWater == 0 && trenchBuilt == 0 && roadRails == 0 && !trench.Overlaps(pad) &&
                                 Mathf.Abs(station.RampStartX - station.End.x - config.CityRailTunnelRampMeters / cell) < .01f,
                $"터널 내리막 {trench.width * cell:0}×{trench.height * cell:0.#}m ({trench.xMin:0.##},{trench.yMin:0.##}) · 깊이 {config.CityRailTunnelDepthMeters:0.#}m · " +
                $"길 칸 {trenchRoad} · 건물 {trenchBuilt} · 물 {trenchWater} · 건널목 {roadRails} · 승강장 겹침 {trench.Overlaps(pad)}");

            HashSet<Vector2Int> sites = StationSiteCells(grid, config);
            var gravel = new HashSet<Vector2Int>();
            foreach (Vector2[] line in city.RailTracks)
                foreach (Vector2 p in Dense(line, .1f))
                    for (float dx = -city.RailHalfMeters; dx <= city.RailHalfMeters; dx += 2.5f)
                        for (float dy = -city.RailHalfMeters; dy <= city.RailHalfMeters; dy += 2.5f)
                        {
                            var at = new Vector2Int(Mathf.FloorToInt(p.x + dx / cell), Mathf.FloorToInt(p.y + dy / cell));
                            if (dx * dx + dy * dy <= city.RailHalfMeters * city.RailHalfMeters && grid.InBounds(at.x, at.y)) gravel.Add(at);
                        }
            int onSite = gravel.Count(sites.Contains), onWater = gravel.Count(c => grid.IsWater(c.x, c.y)),
                onHouse = gravel.Count(c => grid.GetCell(c.x, c.y).fuel == config.BuildingFuel);
            ok &= Expect(report, onSite == 0 && onWater == 0 && onHouse == 0, $"선로가 기지 자리 {onSite} · 물 {onWater} · 건물 연료 칸 {onHouse}를 지난다(자갈길 칸 {gravel.Count})");

            var builtCells = new HashSet<Vector2Int>();
            foreach (BuildingPlan plan in city.Buildings)
                foreach (RectInt part in plan.AllParts())
                    foreach (Vector2Int c in part.allPositionsWithin) builtCells.Add(c);

            int samples = 0, onBuilding = 0, onParking = 0, onRamp = 0, onWalk = 0;
            var hitCells = new HashSet<Vector2Int>();
            foreach (Vector2[] line in city.RailTracks)
                for (int i = 0; i + 1 < line.Length; i++)
                {
                    Vector2 d = line[i + 1] - line[i], across = new Vector2(-d.y, d.x).normalized;
                    int n = Mathf.Max(1, Mathf.CeilToInt(d.magnitude * cell));
                    for (int s = 0; s <= n; s++)
                        for (float o = -city.RailHalfMeters + .25f; o <= city.RailHalfMeters - .2f; o += 1f)
                        {
                            Vector2 p = line[i] + d * (s / (float)n) + across * (o / cell);
                            samples++;
                            var at = new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.y));
                            if (builtCells.Contains(at)) { onBuilding++; hitCells.Add(at); }
                            if (city.InParkingLot(p)) onParking++;
                            if (CityEntrances.OnAnyRamp(city, p, cell, 0f)) onRamp++;
                            if (CityWalkways.OnAny(city, p, cell, 0f)) onWalk++;
                        }
                }
            ok &= Expect(report, onBuilding == 0, $"자갈길 위 건물 칸 — 점 {onBuilding}/{samples}");
            foreach (Vector2Int c in hitCells)
                foreach (BuildingPlan plan in city.Buildings)
                    if (plan.AllParts().Any(r => r.Contains(c)))
                        report.AppendLine($"    칸 {c.x},{c.y} · {plan.Type} · {plan.Origin} · 바닥 {plan.Footprint} · slot {plan.Slot}");
            ok &= Expect(report, onParking == 0 && onRamp == 0, $"자갈길 위 주차장 {onParking} · 진입로 {onRamp}");
            ok &= Expect(report, onWalk == 0, $"자갈길 위 보행로 {onWalk}");

            OsmBuildStats stats = OsmBuildStats.Last;
            report.AppendLine($"  · 옛 철길 자리에서 이은 길 {stats.RailCrossingJoins} · 새 자갈길에서 물린 끝 {stats.RailTrimmed}칸 · 옛 철길 자리에 남은 막다른 길 {stats.RailDeadEnds}");
            report.AppendLine("    이은 곳: " + string.Join(" ", stats.RailJoinCells.Select(j => $"{j.From.x},{j.From.y}→{j.To.x},{j.To.y}")));
            report.AppendLine("    남은 곳: " + string.Join(" ", stats.RailDeadEndCells.Select(c => $"{c.x},{c.y}")));

            var spots = (System.Collections.IDictionary)typeof(CityStreets).GetField("treeSpots", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(streets);
            int trees = 0, treesOnRail = 0;
            float nearest = float.PositiveInfinity;
            foreach (List<Matrix4x4> list in spots.Values.Cast<List<Matrix4x4>>())
                foreach (Matrix4x4 m in list)
                {
                    Vector3 at = m.GetColumn(3);
                    float distance = city.RailDistanceMeters(new Vector2(at.x / cell, at.z / cell), cell);
                    trees++;
                    nearest = Mathf.Min(nearest, distance);
                    if (distance < city.RailHalfMeters) treesOnRail++;
                }
            ok &= Expect(report, treesOnRail == 0, $"자갈길 위 나무 {treesOnRail}/{trees} (가장 가까운 나무 중심선에서 {nearest:0.#}m)");
            // 위에서 본 지도 재료(눈 확인용 — 도로 줄 · 선로 · 건물 칸).
            var dump = new StringBuilder();
            foreach (RoadLine line in city.Roads) dump.AppendLine("R " + string.Join(" ", line.Cells.Select(c => $"{c.x},{c.y}")));
            foreach (Vector2[] line in city.RailTracks) dump.AppendLine("T " + string.Join(" ", line.Select(p => FormattableString.Invariant($"{p.x:0.###},{p.y:0.###}"))));
            dump.AppendLine("B " + string.Join(" ", builtCells.Select(c => $"{c.x},{c.y}")));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var before = new FireGrid(config, MapKind.City, 8);
            double v8ms = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            _ = new FireGrid(config, MapKind.City, CityLayout.LatestGenerator);
            report.AppendLine($"  · 생성 시간(데이터 풀기 뒤) — v8 {v8ms:0}ms · v{CityLayout.LatestGenerator} {clock.Elapsed.TotalMilliseconds:0}ms");
            var oldRoads = new List<string>();
            var newRoads = new List<string>();
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (before.City.RoadClassAt(x, y) != RoadClass.None) oldRoads.Add($"{x},{y}");
                    if (city.RoadClassAt(x, y) != RoadClass.None) newRoads.Add($"{x},{y}");
                }
            var water = new List<string>();
            var forest = new List<string>();
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (grid.IsWater(x, y)) water.Add($"{x},{y}");
                    if (grid.GetCell(x, y).fuel == config.ForestFuel) forest.Add($"{x},{y}");
                }
            dump.AppendLine("W " + string.Join(" ", water));
            dump.AppendLine("F " + string.Join(" ", forest));
            dump.AppendLine("H " + string.Join(" ", city.HelipadAnchors.Select(p => FormattableString.Invariant($"{p.x:0},{p.y:0}"))));
            dump.AppendLine("G " + string.Join(" ", city.GarageEntrances.Select(p => $"{p.x},{p.y}")));
            dump.AppendLine("D " + string.Join(" ", city.Hydrants.Select(p => $"{p.x},{p.y}")));
            dump.AppendLine("S " + string.Join(" ", StationSiteCells(grid, config).Select(c => $"{c.x},{c.y}")));
            foreach (BuildingPlan plan in city.Buildings)
                dump.AppendLine($"P {plan.Type} {plan.Footprint.xMin} {plan.Footprint.yMin} {plan.Footprint.width} {plan.Footprint.height}");
            dump.AppendLine("O " + string.Join(" ", oldRoads));
            dump.AppendLine("N " + string.Join(" ", newRoads));
            System.IO.Directory.CreateDirectory(@"D:\Unity\_BushfireTemp\rail");
            System.IO.File.WriteAllText(@"D:\Unity\_BushfireTemp\rail\map.txt", dump.ToString());
            streets.Release();
            return ok;
        }
    }
}
