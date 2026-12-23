using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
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
                    var grid = new FireGrid(use, MapKind.City, 3);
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
                    var grid = new FireGrid(use, MapKind.City, 3);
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
                ok &= Expect(report, target.Grid.CityGenerator == CityLayout.LatestGenerator, $"새 게임은 최신 생성기 v{target.Grid.CityGenerator}(v{CityLayout.LatestGenerator})");
                string refused = null;
                try { target.Apply(read.Snapshot, 1); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, read.Ok && read.Snapshot.world.cityGenerator == 2 && refused == null && target.Grid.CityGenerator == 2 &&
                    target.Grid.MapSignature() == signature && CityFingerprint(target.Grid.City) == fingerprint,
                    $"v2 도시 저장 → 이어 하기: 저장의 생성기 {read.Snapshot.world.cityGenerator} · 불러온 도시 v{target.Grid.CityGenerator} · 같은 지도 서명 · 같은 도시 지문({fingerprint}){(refused != null ? " · 거부: " + refused : "")}");
                target.NewGame(77);
                ok &= Expect(report, target.Grid.CityGenerator == CityLayout.LatestGenerator, $"v2 도시를 이어 하다 새 게임 → v{target.Grid.CityGenerator}(v{CityLayout.LatestGenerator})");
            }
            // v3 저장 → 이어 하기(같은 도시 · 같은 지문). 2026-12-18부터 새 게임은 v4(OSM)라 v3 도시를 명시해 만든다.
            GameSession.CityGeneratorForNewGames = 3;
            GameSession source3;
            try { source3 = new GameSession(config, catalog, 3131, stationStorage: true, airBases: true, cityFires: true); }
            finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }
            using (var source = source3)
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
        }
        // ═══ ⑤ 임포스터 각도 수 · 비틀림 · 전환 거리 ═══════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe Impostor Angles (5)")]
        public static void RunImpostorAngles() => Run("임포스터 각도", CheckImpostorAngles);

        private static float Iou(bool[] a, bool[] b)
        {
            int both = 0, either = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] || b[i]) either++;
                if (a[i] && b[i]) both++;
            }
            return either == 0 ? 1f : both / (float)either;
        }

        private static bool CheckImpostorAngles(StringBuilder report)
        {
            bool ok = true;
            // 아틀라스 짜임 — 16방향 × 4높이각(옛 8 × 3) · 재질 값 · 그림 크기가 모든 건물에서 같다.
            int buildings = 0, badLayout = 0;
            foreach ((string id, _) in MeshyModelImport.ReadManifest())
            {
                MeshyModel model = MeshyLibrary.Get(id);
                if (model == null || !model.impostor || model.category != MeshyCategory.Building) continue;   // 급수차 임포스터는 건물이 아니다
                buildings++;
                Material material = model.Material(1);
                Texture2D atlas = material.GetTexture("_BaseMap") as Texture2D;
                bool good = atlas != null && atlas.width == BuildingImpostorAtlas.TilePixels * BuildingImpostorAtlas.Views &&
                            atlas.height == BuildingImpostorAtlas.TilePixels * BuildingImpostorAtlas.Rows &&
                            Mathf.Approximately(material.GetFloat("_Views"), BuildingImpostorAtlas.Views) && Mathf.Approximately(material.GetFloat("_Rows"), BuildingImpostorAtlas.Rows) &&
                            Mathf.Approximately(material.GetFloat("_ElevMin"), BuildingImpostorAtlas.ElevationMinRadians) && Mathf.Approximately(material.GetFloat("_ElevStep"), BuildingImpostorAtlas.ElevationStepRadians);
                if (!good) { badLayout++; report.AppendLine($"    ✘ {id}: 그림 {(atlas != null ? atlas.width + "×" + atlas.height : "없음")} · 재질 _Views {material.GetFloat("_Views")} _Rows {material.GetFloat("_Rows")}"); }
            }
            ok &= Expect(report, buildings == 18 && badLayout == 0 && BuildingImpostorAtlas.Views >= 16 && BuildingImpostorAtlas.Rows >= 4,
                $"건물 임포스터 {buildings}개 모두 {BuildingImpostorAtlas.Views}방향 × {BuildingImpostorAtlas.Rows}높이각({string.Join("·", BuildingImpostorAtlas.ElevationDegrees)}°) · 타일 {BuildingImpostorAtlas.TilePixels}px(옛 8방향 × 3높이각 35·57·78° · 타일 192px) — 짜임이 다른 것 {badLayout}");

            // 각도 오차 — 카메라가 타일 사이에 있을 때 입히는 그림이 실제 모델 실루엣과 얼마나 겹치나(IoU). 모델을 그 각도로 그린 것이 기준 · 타일은 굽는 각도로 그린 것과 같다.
            string layout = $"{BuildingImpostorAtlas.Views}×{BuildingImpostorAtlas.Rows}";
            using var renderer = new MaskRenderer();
            float[] cameraElevations = { 42f, 50f, 58f, 66f, 74f, 80f };   // 게임 카메라 기울기(최대 확대 40° ~ 지도 전체 80°)
            float[] oldElevations = { 35f, 57f, 78f };
            report.AppendLine("  모델 | 방식 | 실루엣 겹침(IoU) 평균 / 가장 나쁜 값 (방위 5° 간격 × 높이각 6개)");
            double[] sumOld = new double[1], sumNearest = new double[1], sumBlend = new double[1];
            float worstOld = 1f, worstNearest = 1f, worstBlend = 1f;
            int samples = 0;
            foreach (string id in new[] { "office_10f", "house_2storey", "apartment_slab_20f", "shop_midrise" })
            {
                MeshyModel model = MeshyLibrary.Get(id);
                Mesh mesh = model.Lod(0);
                Matrix4x4 m0 = model.MeshToModel(0);
                var centre = new Vector3(0f, model.impostorCenterY, 0f);
                float radius = model.impostorRadius;
                var cache = new Dictionary<(int az, int el), bool[]>();
                bool[] Render(float az, float el)
                {
                    var key = (Mathf.RoundToInt(az * 100f), Mathf.RoundToInt(el * 100f));
                    if (!cache.TryGetValue(key, out bool[] mask)) cache[key] = mask = renderer.Render(mesh, m0, centre, radius, az, el);
                    return mask;
                }
                double mOld = 0, mNearest = 0, mBlend = 0;
                float wOld = 1f, wNearest = 1f, wBlend = 1f;
                int n = 0;
                foreach (float el in cameraElevations)
                    for (float az = 0f; az < 360f; az += 5f)
                    {
                        bool[] truth = Render(az, el);
                        // 옛 — 8방향 · 3높이각에서 가장 가까운 한 장.
                        float oldAz = Mathf.Round(az / 45f) * 45f % 360f;
                        float oldEl = oldElevations.OrderBy(e => Mathf.Abs(e - el)).First();
                        float iouOld = Iou(truth, Render(oldAz, oldEl));
                        // 새 · 가장 가까운 한 장만(섞지 않음).
                        BuildingImpostorAtlas.Blend(az * Mathf.Deg2Rad, el * Mathf.Deg2Rad, out int c0, out int c1, out float fa, out int r0, out int r1, out float fe);
                        int nc = fa < .5f ? c0 : c1, nr = fe < .5f ? r0 : r1;
                        float iouNearest = Iou(truth, Render(nc * 360f / BuildingImpostorAtlas.Views, BuildingImpostorAtlas.ElevationDegrees[nr]));
                        // 새 · 이웃 네 장을 섞는다(셰이더와 같은 가중치 · 알파 0.45에서 자름).
                        bool[] a00 = Render(c0 * 360f / BuildingImpostorAtlas.Views, BuildingImpostorAtlas.ElevationDegrees[r0]);
                        bool[] a10 = Render(c1 * 360f / BuildingImpostorAtlas.Views, BuildingImpostorAtlas.ElevationDegrees[r0]);
                        bool[] a01 = Render(c0 * 360f / BuildingImpostorAtlas.Views, BuildingImpostorAtlas.ElevationDegrees[r1]);
                        bool[] a11 = Render(c1 * 360f / BuildingImpostorAtlas.Views, BuildingImpostorAtlas.ElevationDegrees[r1]);
                        var blended = new bool[truth.Length];
                        for (int i = 0; i < blended.Length; i++)
                        {
                            float low = Mathf.Lerp(a00[i] ? 1f : 0f, a10[i] ? 1f : 0f, fa), high = Mathf.Lerp(a01[i] ? 1f : 0f, a11[i] ? 1f : 0f, fa);
                            blended[i] = Mathf.Lerp(low, high, fe) >= .45f;
                        }
                        float iouBlend = Iou(truth, blended);
                        mOld += iouOld; mNearest += iouNearest; mBlend += iouBlend;
                        wOld = Mathf.Min(wOld, iouOld); wNearest = Mathf.Min(wNearest, iouNearest); wBlend = Mathf.Min(wBlend, iouBlend);
                        n++;
                    }
                report.AppendLine($"    {id,-20} 옛 8×3 한 장 {mOld / n:F3} / {wOld:F3} · 새 {layout} 한 장 {mNearest / n:F3} / {wNearest:F3} · 새 {layout} 섞기 {mBlend / n:F3} / {wBlend:F3}");
                sumOld[0] += mOld / n; sumNearest[0] += mNearest / n; sumBlend[0] += mBlend / n;
                worstOld = Mathf.Min(worstOld, wOld); worstNearest = Mathf.Min(worstNearest, wNearest); worstBlend = Mathf.Min(worstBlend, wBlend);
                samples++;
            }
            ok &= Expect(report, sumBlend[0] / samples >= .94 && worstBlend >= .80f,
                $"새 임포스터({layout} · 섞기)는 실제 실루엣과 평균 {sumBlend[0] / samples:F3} · 가장 나쁜 값 {worstBlend:F3} 겹친다(기준 평균 ≥ 0.94 · 최악 ≥ 0.80)");
            ok &= Expect(report, sumBlend[0] > sumOld[0] && worstBlend > worstOld,
                $"옛 방식(8방향 × 3높이각 · 가장 가까운 한 장)은 평균 {sumOld[0] / samples:F3} · 최악 {worstOld:F3} — 같은 판정에서 새 방식이 더 맞다(검사가 옛 값을 ✘로 가를 수 있다 · 한 장만 골라도 평균 {sumNearest[0] / samples:F3} · 최악 {worstNearest:F3})");

            // 전환 거리 — 원본 모델에서 임포스터로 바뀌는 화면 크기(px). 1080p · 세로 시야 45° · 거리 = 높이 × 1080 ÷ (2 × px × tan 22.5°).
            const float oldNormalPixels = 60f;   // 도시 다듬기(PR #27)의 「보통」 전환 크기
            float normalPixels = GraphicsLevel.For(1).ModelPixels;
            float tan = Mathf.Tan(22.5f * Mathf.Deg2Rad);
            string DistanceOf(float heightMeters, float px) => $"{heightMeters * 1080f / (2f * px * tan):F0}m";
            report.AppendLine($"  전환 거리(1080p · 높이 8m 주택 / 14m 상가 / 40m 오피스): 옛 보통 {oldNormalPixels:F0}px → {DistanceOf(8f, oldNormalPixels)} / {DistanceOf(14f, oldNormalPixels)} / {DistanceOf(40f, oldNormalPixels)} · 지금 보통 {normalPixels:F0}px → {DistanceOf(8f, normalPixels)} / {DistanceOf(14f, normalPixels)} / {DistanceOf(40f, normalPixels)}");
            ok &= Expect(report, normalPixels < oldNormalPixels, $"「보통」에서 원본 → 임포스터로 바뀌는 크기가 {oldNormalPixels:F0}px → {normalPixels:F0}px — 더 멀리서 바뀐다");
            return ok;
        }
        // ═══ ⑥ 장비 크기 1.0배 · 차선 안에 들어감 ═════════════════════════════════════

        [MenuItem("Tools/ProjectBushfire/City Blocks/Probe Equipment Size (6)")]
        public static void RunEquipmentSize() => Run("장비 크기", CheckEquipmentSize);

        private static float RealMeters(string realSize)
        {
            var match = System.Text.RegularExpressions.Regex.Match(realSize ?? "", @"(\d+(?:\.\d+)?)\s*m");
            return match.Success ? float.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0f;
        }

        private static bool CheckEquipmentSize(StringBuilder report)
        {
            bool ok = true;
            ok &= Expect(report, Mathf.Approximately(UnitModels.DisplayScale, 1f), $"장비 표시 배율 {UnitModels.DisplayScale:G}(1.0 = manifest real_size 그대로 · B1의 1.5배를 되돌림)");
            var manifest = MeshyModelImport.ReadManifest().ToDictionary(e => e.id, e => e);
            foreach (string id in new[] { "fire_engine", "ladder_truck", "bulldozer", "firefighting_helicopter" })
            {
                MeshyModel model = MeshyLibrary.Get(id);
                float real = RealMeters(manifest[id].realSize);
                // 길이 = 모델의 가장 긴 변 · 헬기는 길이 17m(동체 기준 z) — 그려지는 길이가 real_size와 ±8% 안.
                float drawnLength = Mathf.Max(model.sizeMeters.z, id == "firefighting_helicopter" ? 0f : model.sizeMeters.x) * UnitModels.DisplayScale;
                float old = drawnLength * 1.5f;
                ok &= Expect(report, Mathf.Abs(drawnLength - real) <= real * .08f, $"{id} 그려지는 길이 {drawnLength:F1}m ↔ real_size {real:F0}m(옛 1.5배는 {old:F1}m · {manifest[id].realSize})");
            }
            // 차선 — 소방차 폭이 지상 차로 폭보다 작다(간선 4차로 3.5m · 보조 2차로 4m · 골목 2.75m · 산지 3.5m).
            MeshyModel engine = MeshyLibrary.Get("fire_engine"), ladder = MeshyLibrary.Get("ladder_truck");
            foreach (RoadClass roadClass in new[] { RoadClass.Arterial, RoadClass.Collector, RoadClass.Alley, RoadClass.Rural })
            {
                float lane = CityStreets.LaneWidthMeters(roadClass);
                float width = engine.sizeMeters.x * UnitModels.DisplayScale;
                float oldWidth = engine.sizeMeters.x * 1.5f;
                bool fits = width < lane;
                report.AppendLine($"    {roadClass,-10} 차로 폭 {lane:F2}m · 소방차 폭 {width:F2}m({(fits ? "들어감" : "안 들어감")}) · 옛 1.5배 {oldWidth:F2}m({(oldWidth < lane ? "들어감" : "안 들어감")})");
                if (roadClass is RoadClass.Arterial or RoadClass.Collector) ok &= Expect(report, fits, $"{roadClass} 차로({lane:F2}m)에 소방차(폭 {width:F2}m · 길이 {engine.sizeMeters.z * UnitModels.DisplayScale:F1}m)가 들어간다");
            }
            // 대조군 — 옛 1.5배는 같은 판정에서 (적어도 한 도로 등급에서) 차선보다 컸다.
            bool oldBroke = new[] { RoadClass.Arterial, RoadClass.Collector, RoadClass.Alley }.Any(c => engine.sizeMeters.x * 1.5f >= CityStreets.LaneWidthMeters(c));
            ok &= Expect(report, oldBroke, $"대조군 — 옛 1.5배(폭 {engine.sizeMeters.x * 1.5f:F2}m)는 같은 판정에서 차선에 안 들어가는 도로가 있다(검사가 ✘를 낼 수 있다)");
            report.AppendLine($"    사다리차 폭 {ladder.sizeMeters.x * UnitModels.DisplayScale:F2}m · 길이 {ladder.sizeMeters.z * UnitModels.DisplayScale:F1}m");
            return ok;
        }    }
}
