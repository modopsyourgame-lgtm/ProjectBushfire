using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 생성기 v2(도시 다시 짓기 B1 · 2026-12-14) 검사 ①~⑤ — 같은 시드 같은 도시 · 모든 건물이 사거리 안 · 강 위 도로는 다리 ·
    /// 소방서 후보 6~8곳 · 소화전 16칸과 거리 조건. 각 검사는 옛 생성기(v1)에 같은 판정을 대 보아 ✘를 낼 수 있음을 보인다.
    /// </summary>
    public static partial class CityFireProbes
    {
        // ── ① 같은 시드 같은 도시 · 통계 ────────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe City V2 (1 determinism + stats)")]
        public static void RunCityV2() => Run("도시 v2 생성", CheckCityV2);

        private static bool CheckCityV2(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var a = new FireGrid(config, MapKind.City);
            double v2Ms = clock.Elapsed.TotalMilliseconds;
            var b = new FireGrid(config, MapKind.City);
            clock.Restart();
            var old = new FireGrid(config, MapKind.City, 1);
            report.AppendLine($"    지도 생성 시간 — v2 {v2Ms:F0}ms(첫 번째 · JIT 포함) · v1 {clock.Elapsed.TotalMilliseconds:F0}ms");
            CityLayout layout = a.City;
            ok &= Expect(report, layout != null && layout.GeneratorVersion == CityLayout.LatestGenerator && a.CityGenerator == CityLayout.LatestGenerator && old.City.GeneratorVersion == 1,
                "새 도시는 생성기 v2 · 옛 도시는 v1을 따로 만든다");
            if (layout == null) return false;
            ok &= Expect(report, SameCity(a, b), "같은 시드는 같은 도시(지도 서명 · 건물 종류 · 정면 · 도로 줄 · 교차로 · 소화전 · 땅 · 차고 후보)");
            ok &= Expect(report, a.MapSignature() != old.MapSignature(), "v2와 v1은 다른 도시");
            SimConfig other = UnityEngine.Object.Instantiate(config);
            try
            {
                other.RestoreWorldIdentity(777, config.GridWidth, config.GridHeight);
                var c = new FireGrid(other, MapKind.City);
                ok &= Expect(report, c.MapSignature() != a.MapSignature() && SameCity(c, new FireGrid(other, MapKind.City)),
                    $"다른 시드(777)는 다른 도시이고 그 시드끼리도 같다 · 건물 {c.City.Buildings.Count}채");
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }
            AppendCityStats(report, a, old, config);
            string png = DumpCityMap(a, config, @"D:\Unity\_BushfireTemp\b1\citymap_v2.png");
            report.AppendLine($"    지도 그림(눈으로 보기용 · 판정 아님): {png}");
            return ok;
        }

        /// <summary>도시 배치를 한 칸 = 4픽셀 PNG로 — 구역 색 건물 · 도로 등급 · 물 · 다리 · 소방서 · 소화전 · 신호 교차로.</summary>
        public static string DumpCityMap(FireGrid grid, SimConfig config, string path)
        {
            const int scale = 4;
            CityLayout city = grid.City;
            var tex = new Texture2D(grid.Width * scale, grid.Height * scale, TextureFormat.RGB24, false);
            var pixels = new Color32[tex.width * tex.height];
            var buildingZone = new Dictionary<Vector2Int, BuildingType>();
            foreach (BuildingPlan plan in city.Buildings)
                foreach (Vector2Int c in plan.Footprint.allPositionsWithin) buildingZone[c] = plan.Type;
            void Fill(int x, int y, Color32 color, int inset = 0)
            {
                for (int py = inset; py < scale - inset; py++)
                    for (int px = inset; px < scale - inset; px++)
                        pixels[(y * scale + py) * tex.width + x * scale + px] = color;
            }
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    Cell cell = grid.GetCell(x, y);
                    Color32 c;
                    RoadClass rc = city.RoadClassAt(x, y);
                    if (city.IsBridge(x, y)) c = new Color32(150, 90, 40, 255);
                    else if (grid.IsWater(x, y)) c = new Color32(40, 90, 200, 255);
                    else if (rc == RoadClass.Arterial) c = new Color32(30, 30, 30, 255);
                    else if (rc == RoadClass.Collector) c = new Color32(80, 80, 80, 255);
                    else if (rc == RoadClass.Alley) c = new Color32(130, 130, 130, 255);
                    else if (rc == RoadClass.Rural) c = new Color32(110, 95, 70, 255);
                    else if (buildingZone.TryGetValue(new Vector2Int(x, y), out BuildingType type))
                        c = BuildingTypes.HeightOf(type) switch
                        {
                            BuildingHeight.SuperTall => new Color32(170, 0, 170, 255),
                            BuildingHeight.High => new Color32(220, 120, 0, 255),
                            _ => type is BuildingType.Warehouse or BuildingType.Factory ? new Color32(120, 70, 120, 255)
                                : type is BuildingType.ShopLow ? new Color32(230, 200, 60, 255) : new Color32(200, 90, 70, 255),
                        };
                    else if (city.InCity(x, y))
                        c = city.GroundAt(x, y) switch
                        {
                            CityGround.Park => new Color32(90, 180, 90, 255),
                            CityGround.Lawn => new Color32(170, 210, 150, 255),
                            CityGround.IndustrialYard => new Color32(170, 160, 170, 255),
                            _ => new Color32(215, 210, 200, 255),
                        };
                    else c = cell.fuel == config.ForestFuel ? new Color32(30, 100, 40, 255) : new Color32(120, 160, 80, 255);
                    Fill(x, y, c);
                }
            foreach (Vector2Int hyd in city.Hydrants) Fill(hyd.x, hyd.y, new Color32(0, 230, 255, 255), 1);
            foreach (Intersection i in city.Intersections) if (i.Signal) Fill(i.Cell.x, i.Cell.y, new Color32(0, 255, 0, 255), 1);
            foreach (Vector2Int g in city.GarageEntrances)
                for (int dy = -1; dy <= 2; dy++) for (int dx = -1; dx <= 1; dx++) Fill(g.x + dx, g.y + dy, new Color32(255, 0, 0, 255));
            if (city.Headquarters is Vector2Int hq)
                for (int dy = -1; dy <= 2; dy++) for (int dx = -1; dx <= 2; dx++) Fill(hq.x + dx, hq.y + dy, new Color32(255, 255, 255, 255));
            tex.SetPixels32(pixels);
            tex.Apply();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            return path;
        }

        private static bool SameCity(FireGrid a, FireGrid b)
        {
            CityLayout x = a.City, y = b.City;
            if (a.MapSignature() != b.MapSignature() || x.Buildings.Count != y.Buildings.Count) return false;
            for (int i = 0; i < x.Buildings.Count; i++)
            {
                BuildingPlan p = x.Buildings[i], q = y.Buildings[i];
                if (!p.Footprint.Equals(q.Footprint) || p.Height != q.Height || p.Type != q.Type || p.Facing != q.Facing) return false;
            }
            if (!x.Hydrants.SequenceEqual(y.Hydrants) || !x.GarageEntrances.SequenceEqual(y.GarageEntrances) || x.Headquarters != y.Headquarters) return false;
            if (x.Roads.Count != y.Roads.Count || x.Intersections.Count != y.Intersections.Count) return false;
            for (int i = 0; i < x.Roads.Count; i++)
                if (x.Roads[i].Class != y.Roads[i].Class || !x.Roads[i].Cells.SequenceEqual(y.Roads[i].Cells)) return false;
            for (int i = 0; i < x.Intersections.Count; i++)
                if (x.Intersections[i].Cell != y.Intersections[i].Cell || x.Intersections[i].Signal != y.Intersections[i].Signal) return false;
            for (int cy = 0; cy < a.Height; cy++)
                for (int cx = 0; cx < a.Width; cx++)
                    if (x.GroundAt(cx, cy) != y.GroundAt(cx, cy) || x.RoadClassAt(cx, cy) != y.RoadClassAt(cx, cy) ||
                        x.IsBridge(cx, cy) != y.IsBridge(cx, cy) || x.ZoneAt(cx, cy) != y.ZoneAt(cx, cy)) return false;
            return true;
        }

        /// <summary>기본 시드 도시 통계 — 구역별 · 종류별 건물 수, 도로 길이, 다리, 교차로 · 신호, 소방서 후보, 소화전, 숲 비율.</summary>
        private static void AppendCityStats(StringBuilder report, FireGrid grid, FireGrid old, SimConfig config)
        {
            CityLayout city = grid.City;
            float cell = config.CellSizeMeters;
            report.AppendLine($"  ── 기본 시드 {config.Seed} 도시(v2) 통계 ──");
            var byZone = new SortedDictionary<string, SortedDictionary<string, int>>();
            foreach (BuildingPlan plan in city.Buildings)
            {
                Vector2 c = plan.Footprint.center;
                string zone = CityLayout.ZoneName(city.ZoneAt(Mathf.FloorToInt(c.x), Mathf.FloorToInt(c.y)));
                if (!byZone.TryGetValue(zone, out var types)) byZone[zone] = types = new SortedDictionary<string, int>();
                string name = BuildingTypes.Name(plan.Type);
                types[name] = types.TryGetValue(name, out int k) ? k + 1 : 1;
            }
            var (low, high, superTall) = city.CountByHeight();
            report.AppendLine($"  건물 {city.Buildings.Count}채 — 낮음 {low} · 고층 {high} · 초고층 {superTall}");
            foreach (var zone in byZone)
                report.AppendLine($"    {zone.Key} {zone.Value.Values.Sum()}채: " + string.Join(" · ", zone.Value.Select(t => $"{t.Key} {t.Value}")));
            var typeTotals = city.Buildings.GroupBy(p => p.Type).OrderBy(g => (int)g.Key).Select(g => $"{BuildingTypes.Name(g.Key)} {g.Count()}");
            report.AppendLine("    종류별 합: " + string.Join(" · ", typeTotals));

            var roadCells = new Dictionary<RoadClass, int>();
            int bridgeCells = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    RoadClass c = city.RoadClassAt(x, y);
                    if (c != RoadClass.None) roadCells[c] = roadCells.TryGetValue(c, out int k) ? k + 1 : 1;
                    if (city.IsBridge(x, y)) bridgeCells++;
                }
            report.AppendLine("  도로 길이(칸 × 20m): " + string.Join(" · ", roadCells.OrderByDescending(p => (int)p.Key).Select(p =>
                $"{RoadClassName(p.Key)} {p.Value * cell / 1000f:F2}km")) + $" · 합 {roadCells.Values.Sum() * cell / 1000f:F2}km");
            report.AppendLine($"  다리 {CountBridges(grid)}곳(다리 칸 {bridgeCells}) · 교차로 {city.Intersections.Count}곳 · 신호등 교차로 {city.Intersections.Count(i => i.Signal)}곳");
            var hq = city.Headquarters ?? default;
            report.AppendLine($"  본부 {hq}(지도 중심에서 {Vector2.Distance(hq, city.Center):F1}칸) · 차고 후보 {city.GarageEntrances.Count}곳: " +
                              string.Join(" ", city.GarageEntrances.Select(e => $"{e}")));
            report.AppendLine($"  소화전 {city.Hydrants.Count}개(간격 규칙 {city.RegularHydrantCount} + 거리 조건 {city.Hydrants.Count - city.RegularHydrantCount}) · v1 {old.City.Hydrants.Count}개");
            int forest = 0, total = grid.Width * grid.Height;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                    if (grid.GetCell(x, y).fuel == config.ForestFuel) forest++;
            report.AppendLine($"  숲(유칼립투스림) {forest * 100f / total:F1}% · 도시 반지름 {city.Radius:F1}칸 · 도심 {city.DowntownRadius:F0}칸");
        }

        private static string RoadClassName(RoadClass c) => c switch
        {
            RoadClass.Arterial => "간선", RoadClass.Collector => "보조", RoadClass.Alley => "골목", RoadClass.Rural => "산지", _ => "?",
        };

        /// <summary>다리 = 이어진 다리 칸 덩어리 수.</summary>
        private static int CountBridges(FireGrid grid)
        {
            CityLayout city = grid.City;
            var seen = new HashSet<Vector2Int>();
            int count = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    var start = new Vector2Int(x, y);
                    if (!city.IsBridge(x, y) || !seen.Add(start)) continue;
                    count++;
                    var queue = new Queue<Vector2Int>();
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        Vector2Int c = queue.Dequeue();
                        foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                        {
                            Vector2Int next = c + d;
                            if (city.IsBridge(next.x, next.y) && seen.Add(next)) queue.Enqueue(next);
                        }
                    }
                }
            return count;
        }

        // ── ② 모든 건물이 도로에서 사거리 안 ──────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Building Reach (2)")]
        public static void RunBuildingReach() => Run("건물 사거리", CheckBuildingReach);

        private static bool CheckBuildingReach(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            int Unreachable(GameSession session, out int total)
            {
                FireGrid grid = session.Grid;
                float range = grid.SprayRangeCells(config);
                int missing = 0;
                total = session.Buildings.All.Count;
                foreach (Building building in session.Buildings.All)
                    if (!grid.TryVehicleStandCell(building.Footprint, false, range, building.Center, out _, out bool inRange, building) || !inRange)
                        missing++;
                return missing;
            }
            using (var session = new GameSession(config, catalog, 12345, cityFires: true))
            {
                int missing = Unreachable(session, out int total);
                ok &= Expect(report, session.Grid.CityGenerator == CityLayout.LatestGenerator && missing == 0,
                    $"v2 — 도로에서 사거리 {session.Grid.SprayRangeCells(config):G}칸 · 시야 안에 설 칸이 없는 건물 {missing}/{total}채(목표 0)");
            }
            // 대조군 — 옛 생성기 도시(같은 게임 함수). PR #24 때 1,685채 중 430채가 못 닿았다.
            var oldGrid = new FireGrid(config, MapKind.City, 1);
            var oldFires = BuildingFires.Create(oldGrid, config, new FireStation(oldGrid).Cell, 1);
            oldGrid.Buildings = oldFires;
            int oldMissing = oldFires.All.Count(b => !oldGrid.TryVehicleStandCell(b.Footprint, false, oldGrid.SprayRangeCells(config), b.Center, out _, out bool r, b) || !r);
            ok &= Expect(report, oldMissing > 0, $"대조군 v1 — 못 닿는 건물 {oldMissing}/{oldFires.All.Count}채(검사가 ✘를 낼 수 있다)");
            return ok;
        }

        // ── ③ 강 위 도로는 다리 · 장비가 다리를 건넌다 ───────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Bridges (3)")]
        public static void RunBridges() => Run("다리", CheckBridges);

        private static bool CheckBridges(StringBuilder report)
        {
            var (baseConfig, catalog) = Assets();
            SimConfig config = QuietBuildingConfig(baseConfig);
            try
            {
                bool ok = true;
                using var session = new GameSession(config, catalog, 12345, cityFires: true);
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                CityLayout city = grid.City;
                int roadOverWater = 0, missing = 0, bridgeNotRoad = 0, bridges = 0;
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        if (city.IsBridge(x, y)) { bridges++; if (!grid.IsRoad(x, y)) bridgeNotRoad++; }
                        if (!grid.IsRoad(x, y) || !city.WasWater(x, y)) continue;
                        roadOverWater++;
                        if (!city.IsBridge(x, y)) missing++;
                    }
                ok &= Expect(report, roadOverWater > 0 && missing == 0 && bridgeNotRoad == 0,
                    $"물 위를 지나는 도로 칸 {roadOverWater} — 다리 아님 {missing} · 다리인데 도로 아님 {bridgeNotRoad} · 다리 칸 {bridges} · 다리 {CountBridges(grid)}곳");

                // 장비가 다리를 건넌다 — 다리 양쪽 도로 칸 사이를 소방차로 실제로 달린다(경로 · 지나간 칸 모두).
                Vector2Int? bridgeCell = null;
                for (int y = 0; y < grid.Height && bridgeCell == null; y++)
                    for (int x = 0; x < grid.Width; x++)
                        if (city.IsBridge(x, y) && grid.InCityCell(x, y) && city.RoadClassAt(x, y) == RoadClass.Arterial) { bridgeCell = new Vector2Int(x, y); break; }
                if (bridgeCell == null) return Expect(report, false, "도시 안 간선 다리가 없다");
                // 다리 칸 줄을 따라 양 끝의 물 아닌 도로 칸.
                RoadLine line = city.Roads.First(l => l.Cells.Contains(bridgeCell.Value));
                int at = line.Cells.IndexOf(bridgeCell.Value);
                int before = at, after = at;
                while (before > 0 && city.IsBridge(line.Cells[before].x, line.Cells[before].y)) before--;
                while (after < line.Cells.Count - 1 && city.IsBridge(line.Cells[after].x, line.Cells[after].y)) after++;
                Vector2Int west = line.Cells[Math.Max(0, before - 4)], east = line.Cells[Math.Min(line.Cells.Count - 1, after + 4)];
                FireTruck truck = session.Units.Trucks[0];
                truck.TeleportForTest(new Vector2(west.x + .5f, west.y + .5f));
                session.Units.SelectOnly(truck);
                session.Units.CommandAt(grid, east, useRoads: true);
                bool pathCrosses = truck.Path.Any(c => city.IsBridge(c.x, c.y)) && truck.Path.All(c => !grid.IsWater(c.x, c.y));
                var visited = Track(session, truck, 20f, () => Vector2.Distance(truck.Position, (Vector2)east + Vector2.one * .5f) <= .7f);
                bool drove = visited.Any(c => city.IsBridge(c.x, c.y)) && visited.All(c => !grid.IsWater(c.x, c.y));
                ok &= Expect(report, pathCrosses && drove && Vector2.Distance(truck.Position, (Vector2)east + Vector2.one * .5f) <= .7f,
                    $"소방차가 {west} → {east}로 다리(다리 칸 {visited.Count(c => city.IsBridge(c.x, c.y))})를 건넜다 · 물 칸을 안 밟음");

                // 대조군 — 옛 생성기는 다리를 기록하지 않는다(물 위 도로가 그냥 그려지던 것).
                var old = new FireGrid(config, MapKind.City, 1);
                int oldBridges = 0;
                for (int y = 0; y < old.Height; y++)
                    for (int x = 0; x < old.Width; x++)
                        if (old.City.IsBridge(x, y)) oldBridges++;
                ok &= Expect(report, oldBridges == 0, $"대조군 v1 — 다리 기록 {oldBridges}(옛 도시는 강 위 도로를 다리로 모른다)");
                return ok;
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        // ── ④ 소방서 후보 6~8곳 · 거리 조건 ──────────────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Stations V2 (4)")]
        public static void RunStationsV2() => Run("소방서 후보", CheckStationsV2);

        private static bool CheckStationsV2(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            FireGrid grid = session.Grid;
            CityLayout city = grid.City;
            List<FireStation> sites = session.GarageSites.ToList();
            Vector2Int hq = session.Units.Station.Cell;
            // v4(OSM 사각 도시 · 2026-12-18)는 한가운데가 세로 이음매 강이라 8칸 안에 본부 대지가 없을 수 있다 — 도시 짧은 변의 1/8(15칸) 안.
            float hqLimit = city.Bounds is RectInt square ? Mathf.Min(square.width, square.height) / 8f : 8f;
            ok &= Expect(report, city.Headquarters == hq && Vector2.Distance(hq, city.Center) <= hqLimit,
                $"본부 {hq} — 도심 가까이(지도 중심에서 {Vector2.Distance(hq, city.Center):F1}칸 ≤ {hqLimit:F1}칸)");
            ok &= Expect(report, sites.Count >= 6 && sites.Count <= 8 && sites.All(s => s.HasGarageFootprint && s.HasGarageAccess),
                $"차고 후보 {sites.Count}곳(6~8) · 모두 차고 자리 · 출입로가 있다");
            ok &= Expect(report, session.Profile.Garages.Count == 0 && sites.Count <= FireStation.MaxGarages,
                $"처음에는 하나도 안 가졌다(인수해야 쓴다) · 기지 번호 공간 차고 {FireStation.MaxGarages} · 항공 {FireStation.FirstAirStation}~");

            // 어느 건물에서든 가장 가까운 소방서(본부 · 후보)까지 도로 거리(칸 · 4방향).
            int[] distance = RoadBfs(grid, sites.Select(s => s.Cell).Append(hq));   // 본부 포함
            int worst = 0, over = 0;
            RectInt worstAt = default;
            var stations = sites.Select(st => st.Cell).Append(hq).ToList();
            foreach (BuildingPlan plan in city.Buildings)
            {
                int best = int.MaxValue;
                RectInt f = plan.Footprint;
                for (int y = f.yMin - 1; y <= f.yMax; y++)
                    for (int x = f.xMin - 1; x <= f.xMax; x++)
                        if (grid.InBounds(x, y) && grid.IsRoad(x, y)) best = Math.Min(best, distance[y * grid.Width + x]);
                if ((best == int.MaxValue ? 9999 : best) > worst) { worst = best == int.MaxValue ? 9999 : best; worstAt = f; }
                if (best > config.CityV2GarageMaxRoadCells) over++;
            }
            float straight = stations.Min(st => Vector2.Distance(st, worstAt.center));
            report.AppendLine($"    가장 먼 건물 {worstAt.position} — 도로 {worst}칸 · 가장 가까운 소방서까지 직선 {straight:F1}칸(우회 {worst / Math.Max(1f, straight):F2}배)");
            ok &= Expect(report, over == 0, $"어느 건물에서든 가장 가까운 소방서(본부 · 후보)까지 도로 거리 최대 {worst}칸 ≤ {config.CityV2GarageMaxRoadCells}칸(넘는 건물 {over})");
            int minGap = int.MaxValue;
            for (int i = 0; i < sites.Count; i++)
            {
                int[] from = RoadBfs(grid, new[] { sites[i].Cell });
                for (int j = 0; j < sites.Count; j++)
                    if (i != j) minGap = Math.Min(minGap, from[sites[j].Cell.y * grid.Width + sites[j].Cell.x]);
            }
            report.AppendLine($"    후보끼리 가장 가까운 도로 거리 {minGap}칸 · 위치 " + string.Join(" ", sites.Select(s => $"{s.Cell}")));

            // 대조군 — 옛 생성기는 사분면마다 4곳.
            var old = new FireGrid(config, MapKind.City, 1);
            int oldCount = FireStation.FindGarageSites(old, config, new FireStation(old)).Count;
            ok &= Expect(report, oldCount == 4, $"대조군 v1 — 후보 {oldCount}곳(6~8 조건에 ✘)");
            return ok;
        }

        private static int[] RoadBfs(FireGrid grid, IEnumerable<Vector2Int> sources)
        {
            var distance = new int[grid.Width * grid.Height];
            for (int i = 0; i < distance.Length; i++) distance[i] = int.MaxValue;
            var queue = new Queue<Vector2Int>();
            foreach (Vector2Int s in sources) { distance[s.y * grid.Width + s.x] = 0; queue.Enqueue(s); }
            while (queue.Count > 0)
            {
                Vector2Int c = queue.Dequeue();
                foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                {
                    Vector2Int next = c + d;
                    if (!grid.InBounds(next.x, next.y) || !grid.IsRoad(next.x, next.y)) continue;
                    int j = next.y * grid.Width + next.x;
                    if (distance[j] != int.MaxValue) continue;
                    distance[j] = distance[c.y * grid.Width + c.x] + 1;
                    queue.Enqueue(next);
                }
            }
            return distance;
        }

        // ── ⑤ 소화전 간격 16칸 · 모든 건물의 소화전 거리 ─────────────────

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Hydrants V2 (5)")]
        public static void RunHydrantsV2() => Run("소화전 v2", CheckHydrantsV2);

        private static bool CheckHydrantsV2(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            var grid = new FireGrid(config, MapKind.City);
            var old = new FireGrid(config, MapKind.City, 1);
            CityLayout city = grid.City;
            float cover = config.CityV2HydrantCoverCells;
            int Uncovered(CityLayout layout) => layout.Buildings.Count(p =>
                !layout.Hydrants.Any(h => DistanceToRect(p.Footprint, new Vector2(h.x + .5f, h.y + .5f)) <= cover));
            report.AppendLine($"  소화전 v1 {old.City.Hydrants.Count}개(8칸) → v2 {city.Hydrants.Count}개(간격 {config.CityV2HydrantSpacingCells}칸 규칙 {city.RegularHydrantCount} + 거리 조건 {city.Hydrants.Count - city.RegularHydrantCount})");
            ok &= Expect(report, city.Hydrants.Count < old.City.Hydrants.Count, "개수가 줄었다");
            // 간격 규칙 — 규칙 소화전끼리는 간격의 절반(8칸)보다 가깝지 않고, 도시 도로 칸은 간격(16칸) 안에 소화전이 있다.
            var regular = city.Hydrants.Take(city.RegularHydrantCount).ToList();
            float half = config.CityV2HydrantSpacingCells * .5f, spacing = config.CityV2HydrantSpacingCells;
            float closest = float.MaxValue;
            for (int i = 0; i < regular.Count; i++)
                for (int j = i + 1; j < regular.Count; j++)
                    closest = Mathf.Min(closest, Vector2Int.Distance(regular[i], regular[j]));
            int roadCells = 0, farRoad = 0;
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    RoadClass c = city.RoadClassAt(x, y);
                    if (c == RoadClass.None || c == RoadClass.Rural || city.IsBridge(x, y)) continue;
                    roadCells++;
                    var cell = new Vector2Int(x, y);
                    if (!city.Hydrants.Any(h => Vector2Int.Distance(h, cell) <= spacing)) farRoad++;
                }
            ok &= Expect(report, closest >= half && farRoad == 0,
                $"규칙 소화전끼리 가장 가까운 거리 {closest:F1}칸 ≥ {half:G} · 도시 도로 {roadCells}칸 중 {spacing:G}칸 안에 소화전이 없는 칸 {farRoad} · 도로 {roadCells / (float)Math.Max(1, regular.Count):F1}칸에 하나");
            ok &= Expect(report, city.Hydrants.All(h => grid.IsRoad(h.x, h.y) && !city.IsBridge(h.x, h.y)), "소화전은 도로 위(다리 위는 없다)");
            int uncovered = Uncovered(city);
            ok &= Expect(report, uncovered == 0, $"모든 건물에서 {cover:G}칸 안에 소화전이 있다(없는 건물 {uncovered}/{city.Buildings.Count})");
            // 대조군 — 간격 규칙만(거리 조건 없이)이면 모자란 건물이 생기는지.
            var onlyRegular = city.Hydrants.Take(city.RegularHydrantCount).ToList();
            int withoutFill = city.Buildings.Count(p => !onlyRegular.Any(h => DistanceToRect(p.Footprint, new Vector2(h.x + .5f, h.y + .5f)) <= cover));
            report.AppendLine($"    대조 — 간격 규칙만이면 {cover:G}칸 밖 건물 {withoutFill}채(거리 조건이 {city.Hydrants.Count - city.RegularHydrantCount}개를 더해 0으로)");
            return ok;
        }

        private static float DistanceToRect(RectInt r, Vector2 p)
        {
            float dx = Mathf.Max(r.xMin - p.x, 0f, p.x - r.xMax);
            float dy = Mathf.Max(r.yMin - p.y, 0f, p.y - r.yMax);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
