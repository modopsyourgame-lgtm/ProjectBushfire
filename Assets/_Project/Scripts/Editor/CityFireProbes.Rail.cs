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
            report.AppendLine($"  · 선로 묶음 {city.RailTracks.Count}줄 · {meters:0}m · 차막이 {streets.RailBuffers} · 침목 {streets.RailSleepers} · 자갈길 {city.RailHalfMeters * 2f:0.#}m");
            ok &= Expect(report, city.RailTracks.Count > 0 && meters > 1000f && streets.RailBuffers > 0, "선로가 있다");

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
            report.AppendLine($"  · 끊긴 길 이음 {stats.RailCrossingJoins} · 자갈길에서 물린 끝 {stats.RailTrimmed}칸 · 철길 옆에 남은 막다른 길 {stats.RailDeadEnds}");
            report.AppendLine("    이은 곳: " + string.Join(" ", stats.RailJoinCells.Select(j => $"{j.From.x},{j.From.y}→{j.To.x},{j.To.y}")));
            report.AppendLine("    남은 곳: " + string.Join(" ", stats.RailDeadEndCells.Select(c => $"{c.x},{c.y}({city.RailDistanceMeters((Vector2)c + Vector2.one * .5f, cell):0}m)")));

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
            dump.AppendLine("O " + string.Join(" ", oldRoads));
            dump.AppendLine("N " + string.Join(" ", newRoads));
            System.IO.Directory.CreateDirectory(@"D:\Unity\_BushfireTemp\rail");
            System.IO.File.WriteAllText(@"D:\Unity\_BushfireTemp\rail\map.txt", dump.ToString());
            streets.Release();
            return ok;
        }
    }
}
