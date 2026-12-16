using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>도시 블록 채우기(생성기 v3 · 2026-12-17) 편집기 검사.</summary>
    public static partial class CityFireProbes
    {
        /// <summary>도시 한 장의 지문 — 도로 등급 · 땅 · 구역 · 건물(자리 · 종류 · 방향) · 소화전 · 교차로. 같은 생성기 판이면 늘 같아야 한다.</summary>
        internal static string CityFingerprint(CityLayout city)
        {
            var sb = new StringBuilder();
            for (int y = 0; y < city.Height; y++)
                for (int x = 0; x < city.Width; x++)
                    sb.Append((int)city.RoadClassAt(x, y)).Append((int)city.GroundAt(x, y)).Append((int)city.ZoneAt(x, y)).Append(city.IsBridge(x, y) ? 'b' : '.');
            foreach (BuildingPlan p in city.Buildings)
                sb.Append('|').Append(p.Footprint.x).Append(',').Append(p.Footprint.y).Append(',').Append(p.Footprint.width).Append(',').Append(p.Footprint.height)
                  .Append(',').Append((int)p.Type).Append(',').Append(p.Facing.x).Append(',').Append(p.Facing.y).Append(',').Append(p.Variant);
            foreach (Vector2Int h in city.Hydrants) sb.Append('#').Append(h.x).Append(',').Append(h.y);
            foreach (Intersection i in city.Intersections) sb.Append('+').Append(i.Cell.x).Append(',').Append(i.Cell.y).Append(i.Signal ? 's' : 'n').Append(i.Arms);
            using SHA256 sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            return BitConverter.ToString(hash, 0, 6).Replace("-", "");
        }

        /// <summary>v1 · v2 생성기가 만든 도시 지문(2026-12-17 · PR #27 main 코드에서 잰 값). v3 작업이 옛 도시 저장을 안 바꿨다는 증거 — 다르면 옛 저장이 다른 도시로 열린다.</summary>
        private const string V1Fingerprint12345 = "07C369285061";
        private const string V2Fingerprint12345 = "75B07A315C0F";

        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe Old Generators Unchanged")]
        public static void RunOldGeneratorsUnchanged() => Run("옛 생성기 지문", CheckOldGenerators);

        private static bool CheckOldGenerators(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            foreach ((int generator, string expected) in new[] { (1, V1Fingerprint12345), (2, V2Fingerprint12345) })
            {
                var grid = new FireGrid(config, MapKind.City, generator);
                string fingerprint = CityFingerprint(grid.City);
                report.AppendLine($"  [지문] 생성기 v{generator} 시드 {config.Seed} = {fingerprint}");
                if (!string.IsNullOrEmpty(expected)) ok &= Expect(report, fingerprint == expected, $"생성기 v{generator} 지문이 기록과 같다({expected})");
            }
            return ok;
        }

        // ═══ ① 블록 깊이 최대 5칸 · ② 블록 채움 비율 ═══════════════════════════════════

        /// <summary>도시 블록(순환도로 안 · 도로 · 물 · 예약 자리가 아닌 칸이 4방향으로 이어진 덩어리)과 칸마다 가장 가까운 도로까지의 칸 수.</summary>
        private sealed class BlockMap
        {
            public int[] Id, Distance;
            public readonly List<List<int>> Blocks = new();
            public int Width, Height;
        }

        private static BlockMap MapBlocks(FireGrid grid, SimConfig config)
        {
            CityLayout city = grid.City;
            int w = grid.Width, h = grid.Height;
            float ring = config.CityRadiusCells - 2f;
            var map = new BlockMap { Id = new int[w * h], Distance = new int[w * h], Width = w, Height = h };
            bool Roadlike(int x, int y) => city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural);
            bool BlockCell(int x, int y) =>
                grid.InBounds(x, y) && Vector2.Distance(new Vector2(x + .5f, y + .5f), city.Center) <= ring - .5f &&
                !Roadlike(x, y) && !grid.IsWater(x, y) && city.FillAt(x, y) != CityFill.Reserved;
            for (int i = 0; i < map.Id.Length; i++) map.Id[i] = -1;
            var four = new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
            var queue = new Queue<int>();
            for (int s = 0; s < w * h; s++)
            {
                if (map.Id[s] >= 0 || !BlockCell(s % w, s / w)) continue;
                var members = new List<int>();
                map.Id[s] = map.Blocks.Count;
                queue.Enqueue(s);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    members.Add(i);
                    foreach (Vector2Int d in four)
                    {
                        int nx = i % w + d.x, ny = i / w + d.y;
                        if (!grid.InBounds(nx, ny) || map.Id[ny * w + nx] >= 0 || !BlockCell(nx, ny)) continue;
                        map.Id[ny * w + nx] = map.Blocks.Count;
                        queue.Enqueue(ny * w + nx);
                    }
                }
                map.Blocks.Add(members);
            }
            for (int i = 0; i < w * h; i++)
            {
                if (map.Id[i] < 0) continue;
                foreach (Vector2Int d in four)
                    if (Roadlike(i % w + d.x, i / w + d.y)) { map.Distance[i] = 1; queue.Enqueue(i); break; }
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (Vector2Int d in four)
                {
                    int nx = i % w + d.x, ny = i / w + d.y;
                    if (!grid.InBounds(nx, ny)) continue;
                    int j = ny * w + nx;
                    if (map.Id[j] < 0 || map.Distance[j] != 0) continue;
                    map.Distance[j] = map.Distance[i] + 1;
                    queue.Enqueue(j);
                }
            }
            return map;
        }

        /// <summary>블록 깊이(칸) = 가장 깊은 칸의 도로 거리 × 2 − 1(양쪽 길에서 같은 거리) — 길에서 3칸이면 깊이 5.</summary>
        private static (int blocks, int maxDepth, int overBlocks, int unreachedCells) DepthStats(BlockMap map, int maxDepth)
        {
            int deepest = 0, over = 0, unreached = 0;
            foreach (List<int> block in map.Blocks)
            {
                int d = 0;
                foreach (int i in block)
                {
                    if (map.Distance[i] == 0) unreached++;
                    d = Mathf.Max(d, map.Distance[i]);
                }
                int depth = d * 2 - 1;
                deepest = Mathf.Max(deepest, depth);
                if (depth > maxDepth) over++;
            }
            return (map.Blocks.Count, deepest, over, unreached);
        }

        private sealed class FillStats
        {
            public int Cells, Building, Yard, Plaza, Parking, Park, Empty;
            public int Filled => Building + Yard + Plaza + Parking + Park;
            public float Ratio => Cells == 0 ? 1f : Filled / (float)Cells;
            public float BuildingRatio => Cells == 0 ? 0f : Building / (float)Cells;
            public float YardRatio => Cells == 0 ? 0f : (Building + Yard) / (float)Cells;
        }

        /// <summary>구역별 블록 채움 — 건물 · 마당(건물에서 한 칸 안 · 또는 생성기가 마당으로 채운 칸) · 광장 · 주차장 · 소공원 · 빈 땅(그 밖)을 센다.</summary>
        private static Dictionary<CityZone, FillStats> FillByZone(FireGrid grid, BlockMap map, Func<int, int, bool> isBuilding)
        {
            CityLayout city = grid.City;
            int w = grid.Width;
            var result = new Dictionary<CityZone, FillStats>();
            foreach (List<int> block in map.Blocks)
                foreach (int i in block)
                {
                    int x = i % w, y = i / w;
                    CityZone zone = city.ZoneAt(x, y);
                    if (!result.TryGetValue(zone, out FillStats stats)) result[zone] = stats = new FillStats();
                    stats.Cells++;
                    if (zone == CityZone.Park) { stats.Park++; continue; }
                    if (isBuilding(x, y)) { stats.Building++; continue; }
                    bool near = false;
                    for (int dy = -1; dy <= 1 && !near; dy++)
                        for (int dx = -1; dx <= 1 && !near; dx++)
                            near = (dx != 0 || dy != 0) && grid.InBounds(x + dx, y + dy) && isBuilding(x + dx, y + dy);
                    switch (city.FillAt(x, y))
                    {
                        case CityFill.Plaza: stats.Plaza++; break;
                        case CityFill.Parking: stats.Parking++; break;
                        case CityFill.PocketPark: stats.Park++; break;
                        case CityFill.Yard: stats.Yard++; break;
                        default:
                            if (near) stats.Yard++; else stats.Empty++;
                            break;
                    }
                }
            return result;
        }

        private static Func<int, int, bool> BuildingMask(FireGrid grid)
        {
            var mask = new bool[grid.Width * grid.Height];
            foreach (BuildingPlan plan in grid.City.Buildings)
                foreach (Vector2Int c in plan.Footprint.allPositionsWithin) mask[c.y * grid.Width + c.x] = true;
            return (x, y) => mask[y * grid.Width + x];
        }

        private static string StatsLine(CityZone zone, FillStats s) =>
            $"    {CityLayout.ZoneName(zone)} — 블록 칸 {s.Cells} · 건물 {s.BuildingRatio:P0} · 건물+마당 {s.YardRatio:P0} · 채움 합계 {s.Ratio:P0} (광장 {s.Plaza} · 주차장 {s.Parking} · 소공원 {s.Park} · 빈 땅 {s.Empty})";


        private static void ListDeepBlocks(StringBuilder report, FireGrid grid, BlockMap map, int maxDepth)
        {
            int w = grid.Width;
            foreach (List<int> block in map.Blocks)
            {
                int d = block.Max(i => map.Distance[i]);
                if (d * 2 - 1 <= maxDepth) continue;
                int deepest = block.First(i => map.Distance[i] == d);
                int x0 = block.Min(i => i % w), x1 = block.Max(i => i % w), y0 = block.Min(i => i / w), y1 = block.Max(i => i / w);
                int water = 0, ringOut = 0, reservedNear = 0;
                foreach (int i in block)
                    foreach (Vector2Int o in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                    {
                        int nx = i % w + o.x, ny = i / w + o.y;
                        if (!grid.InBounds(nx, ny)) continue;
                        if (grid.IsWater(nx, ny)) water++;
                        else if (grid.City.FillAt(nx, ny) == CityFill.Reserved) reservedNear++;
                        else if (grid.City.RoadClassAt(nx, ny) is RoadClass.None or RoadClass.Rural) ringOut++;
                    }
                report.AppendLine($"      · 깊은 블록 {block.Count}칸 범위 ({x0},{y0})~({x1},{y1}) · 가장 깊은 칸 ({deepest % w},{deepest / w}) 도로까지 {d}칸 · 둘레: 물 {water} · 예약 {reservedNear} · 그 밖 비도로 {ringOut} · 구역 {grid.City.ZoneAt(deepest % w, deepest / w)}");
            }
        }
        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe Block Depth (1)")]
        public static void RunBlockDepth() => Run("블록 깊이", CheckBlockDepth);

        private static bool CheckBlockDepth(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            int limit = config.CityV3MaxBlockDepthCells;
            foreach (int seedKey in new[] { 12345, 777, 4242 })
            {
                SimConfig use = config;
                if (seedKey != config.Seed) { use = UnityEngine.Object.Instantiate(config); use.RestoreWorldIdentity(seedKey, config.GridWidth, config.GridHeight); }
                try
                {
                    var grid = new FireGrid(use, MapKind.City);
                    BlockMap blockMap = MapBlocks(grid, use);
                    var stats = DepthStats(blockMap, limit);
                    ListDeepBlocks(report, grid, blockMap, limit);
                    ok &= Expect(report, grid.CityGenerator == 3 && stats.overBlocks == 0 && stats.blocks > 20,
                        $"시드 {seedKey} — 블록 {stats.blocks}개 · 가장 깊은 블록 깊이 {stats.maxDepth}칸(최대 {limit}칸) · 넘는 블록 {stats.overBlocks}개 · 도로에 안 닿는 칸 {stats.unreachedCells}");
                }
                finally { if (use != config) UnityEngine.Object.DestroyImmediate(use); }
            }
            // 대조군 — 옛 생성기 v2의 블록은 같은 판정에서 깊이 5를 넘는다.
            var old = new FireGrid(config, MapKind.City, 2);
            var oldStats = DepthStats(MapBlocks(old, config), limit);
            ok &= Expect(report, oldStats.overBlocks > 0, $"대조군 v2 — 블록 {oldStats.blocks}개 중 깊이 {limit}칸을 넘는 블록 {oldStats.overBlocks}개 · 가장 깊은 {oldStats.maxDepth}칸(같은 판정이 ✘를 낼 수 있다)");
            return ok;
        }

        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe Block Fill (2)")]
        public static void RunBlockFill() => Run("블록 채움 비율", CheckBlockFill);

        private static bool CheckBlockFill(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            foreach (int seedKey in new[] { 12345, 777, 4242 })
            {
                SimConfig use = config;
                if (seedKey != config.Seed) { use = UnityEngine.Object.Instantiate(config); use.RestoreWorldIdentity(seedKey, config.GridWidth, config.GridHeight); }
                try
                {
                    var grid = new FireGrid(use, MapKind.City);
                    var by = FillByZone(grid, MapBlocks(grid, use), BuildingMask(grid));
                    report.AppendLine($"  시드 {seedKey} v3");
                    foreach (var pair in by.OrderBy(p => (int)p.Key)) report.AppendLine(StatsLine(pair.Key, pair.Value));
                    FillStats downtown = by.GetValueOrDefault(CityZone.Downtown) ?? new FillStats(), residential = by.GetValueOrDefault(CityZone.Residential) ?? new FillStats();
                    ok &= Expect(report, downtown.Ratio >= .70f && downtown.Empty == 0, $"도심 블록 채움 {downtown.Ratio:P0} ≥ 70% · 빈 땅 {downtown.Empty}칸");
                    ok &= Expect(report, residential.Ratio >= .85f && residential.Empty == 0, $"주택가 블록 채움 {residential.Ratio:P0} ≥ 85% · 빈 땅 {residential.Empty}칸");
                }
                finally { if (use != config) UnityEngine.Object.DestroyImmediate(use); }
            }
            // 대조군 — 옛 생성기 v2는 같은 판정에서 도심 · 주택가 모두 모자란다(빈 땅이 크다).
            var old = new FireGrid(config, MapKind.City, 2);
            var oldBy = FillByZone(old, MapBlocks(old, config), BuildingMask(old));
            report.AppendLine("  대조군 생성기 v2");
            foreach (var pair in oldBy.OrderBy(p => (int)p.Key)) report.AppendLine(StatsLine(pair.Key, pair.Value));
            FillStats oldDowntown = oldBy.GetValueOrDefault(CityZone.Downtown) ?? new FillStats(), oldResidential = oldBy.GetValueOrDefault(CityZone.Residential) ?? new FillStats();
            ok &= Expect(report, oldDowntown.Ratio < .70f || oldResidential.Ratio < .85f || oldDowntown.Empty > 0 || oldResidential.Empty > 0,
                $"대조군 v2 — 같은 판정에서 도심 {oldDowntown.Ratio:P0} · 주택가 {oldResidential.Ratio:P0}(빈 땅 {oldDowntown.Empty} · {oldResidential.Empty}) — 검사가 ✘를 낼 수 있다");
            return ok;
        }

        // ═══ 도시 통계(보고용) ═══════════════════════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Blocks/Report City Stats")]
        public static void RunCityStats() => Run("도시 통계", CheckCityStats);

        private static bool CheckCityStats(StringBuilder report)
        {
            var (config, _) = Assets();
            foreach (int generator in new[] { 2, 3 })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var grid = new FireGrid(config, MapKind.City, generator);
                double ms = clock.Elapsed.TotalMilliseconds;
                CityLayout city = grid.City;
                var types = city.Buildings.GroupBy(b => b.Type).OrderBy(g => (int)g.Key).Select(g => $"{g.Key} {g.Count()}");
                int roadCells = 0;
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                        if (city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural)) roadCells++;
                var map = MapBlocks(grid, config);
                var depth = DepthStats(map, config.CityV3MaxBlockDepthCells);
                report.AppendLine($"  생성기 v{generator} 시드 {config.Seed} — 생성 {ms:F0}ms · 건물 {city.Buildings.Count}채({string.Join(" · ", types)}) · 소화전 {city.Hydrants.Count}");
                report.AppendLine($"    도로 칸 {roadCells} · 도로 줄 {city.Roads.Count} · 교차로 {city.Intersections.Count}(신호 {city.Intersections.Count(i => i.Signal)}) · 블록 {depth.blocks}개 · 가장 깊은 블록 {depth.maxDepth}칸");
                var by = FillByZone(grid, map, BuildingMask(grid));
                foreach (var pair in by.OrderBy(p => (int)p.Key)) report.AppendLine(StatsLine(pair.Key, pair.Value));
                var allCells = by.Values.Where(s => s != null).ToList();
                int total = allCells.Sum(s => s.Cells), b = allCells.Sum(s => s.Building), empty = allCells.Sum(s => s.Empty);
                report.AppendLine($"    전체 블록 칸 {total} — 건물 {b / (float)total:P0} · 빈 땅 {empty / (float)total:P1}");
            }
            return true;
        }
        // ═══ 저장 — v2 도시 저장은 v2 생성기로 그대로 불러온다 ═══════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe V2 Save Loads As V2")]
        public static void RunV2SaveRoundtrip() => Run("v2 도시 저장", CheckV2Save);

        private static bool CheckV2Save(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            string json;
            int signature;
            string fingerprint;
            GameSession.CityGeneratorForNewGames = 2;
            try
            {
                using var source = new GameSession(config, catalog, 3131, stationStorage: true, airBases: true, cityFires: true);
                source.Grid.Quiet = true;
                json = JsonUtility.ToJson(source.Capture());
                signature = source.Grid.MapSignature();
                fingerprint = CityFingerprint(source.Grid.City);
            }
            finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }
            LoadResult read = SaveService.Parse(json);
            using (var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true))
            {
                target.Grid.Quiet = true;
                ok &= Expect(report, target.Grid.CityGenerator == CityLayout.LatestGenerator, $"새 게임은 최신 생성기 v{target.Grid.CityGenerator}(v3)");
                string refused = null;
                try { target.Apply(read.Snapshot, 1); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, read.Ok && read.Snapshot.world.cityGenerator == 2 && refused == null && target.Grid.CityGenerator == 2 &&
                    target.Grid.MapSignature() == signature && CityFingerprint(target.Grid.City) == fingerprint,
                    $"v2 도시 저장 → 이어 하기: 저장의 생성기 {read.Snapshot.world.cityGenerator} · 불러온 도시 v{target.Grid.CityGenerator} · 같은 지도 서명 · 같은 도시 지문({fingerprint}){(refused != null ? " · 거부: " + refused : "")}");
                target.NewGame(77);
                ok &= Expect(report, target.Grid.CityGenerator == CityLayout.LatestGenerator, $"v2 도시를 이어 하다 새 게임 → v{target.Grid.CityGenerator}(v3)");
            }
            // v3 저장 → 이어 하기(같은 도시 · 같은 지문).
            using (var source = new GameSession(config, catalog, 3131, stationStorage: true, airBases: true, cityFires: true))
            {
                source.Grid.Quiet = true;
                string v3 = JsonUtility.ToJson(source.Capture());
                LoadResult r3 = SaveService.Parse(v3);
                using var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
                target.Grid.Quiet = true;
                target.Apply(r3.Snapshot, 1);
                ok &= Expect(report, r3.Snapshot.world.cityGenerator == 3 && target.Grid.CityGenerator == 3 && CityFingerprint(target.Grid.City) == CityFingerprint(source.Grid.City),
                    $"v3 도시 저장 → 이어 하기: 생성기 {r3.Snapshot.world.cityGenerator} · 같은 도시 지문 {CityFingerprint(target.Grid.City)}");
            }
            return ok;
        }    }
}
