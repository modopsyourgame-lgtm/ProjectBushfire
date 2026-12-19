using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
    /// 도시 생성기 v4(2026-12-18 · 스포캔 OSM 조각 넷) 검사 — 가공 데이터 체크섬 · 같은 시드 같은 도시 · 길 없는 건물 0 · 도로 섬 0 ·
    /// 모든 소방서 후보 → 모든 건물 앞 도로 길찾기(전수 · 게임 길찾기 함수) · 수치 표 · 옛 도시 저장(v1~v3) 열기 · 배치 그림(ASCII · PNG).
    /// </summary>
    public static partial class CityFireProbes
    {
        private const string OsmOut = @"D:\Unity\_BushfireTemp\osm";

        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM City (v4)")]
        public static void RunOsmCity() => Run("OSM 도시 v4", CheckOsmCity);

        private static bool CheckOsmCity(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            Directory.CreateDirectory(OsmOut);

            // ── 가공 데이터 — 코드 안 상수 = 저장소 Data/OSM/processed 파일(바이트 SHA-256) ──
            string processed = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Data", "OSM", "processed"));
            using (SHA256 sha = SHA256.Create())
                for (int t = 0; t < OsmTileData.Ids.Length; t++)
                {
                    string inCode = Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(OsmTiles.Decompress(OsmTileData.GzipBase64[t]))));
                    string file = Path.Combine(processed, OsmTileData.Ids[t] + ".json");
                    string onDisk = File.Exists(file) ? Hex(sha.ComputeHash(File.ReadAllBytes(file))) : "(파일 없음)";
                    ok &= Expect(report, inCode == OsmTileData.Sha256[t] && onDisk == inCode,
                        $"조각 {OsmTileData.Ids[t]} — 코드 상수 SHA {inCode.Substring(0, 12)} = 기록 {OsmTileData.Sha256[t].Substring(0, 12)} = 파일 {onDisk.Substring(0, Math.Min(12, onDisk.Length))}");
                }

            // ── 같은 시드 같은 도시 · 생성 시간 ──
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int latest = CityLayout.LatestGenerator;   // 2026-12-18부터 v5(v4 + 큰 건물 · 빈 땅) — 길 · 소방서 검사는 새 게임 판으로
            var a = new FireGrid(config, MapKind.City, latest);
            double ms = clock.Elapsed.TotalMilliseconds;
            OsmBuildStats stats = OsmBuildStats.Last;
            var b = new FireGrid(config, MapKind.City, latest);
            ok &= Expect(report, a.City != null && a.City.GeneratorVersion == latest && latest >= 4 && a.City.Bounds != null,
                $"생성기 v{latest}(OSM 조각) = 새 게임 판 · 도시 사각 {a.City?.Bounds}");
            if (a.City == null) return false;
            ok &= Expect(report, a.MapSignature() == b.MapSignature() && CityFingerprint(a.City) == CityFingerprint(b.City), $"같은 시드는 같은 도시 · 생성 {ms:F0}ms(첫 번째 · 데이터 풀기 포함)");
            report.AppendLine($"    {stats}");
            CityLayout city = a.City;
            RectInt area = city.Bounds.Value;

            // ── 도로 섬 0 ──
            int islands = CountRoadIslands(a, out int roadCells);
            ok &= Expect(report, islands == 1, $"도시 도로가 한 덩어리 — 덩어리 {islands}(도로 {roadCells}칸 · 목표 1)");

            // ── 수치 표 ──
            int signals = city.Intersections.Count(i => i.Signal);
            int arterial = 0, collector = 0, alley = 0, bridges = 0;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                {
                    if (!a.IsRoad(x, y) || !city.InCity(x, y)) continue;
                    RoadClass c = city.RoadClassAt(x, y);
                    if (c == RoadClass.Arterial) arterial++; else if (c == RoadClass.Collector) collector++; else alley++;
                    if (city.IsBridge(x, y)) bridges++;
                }
            report.AppendLine($"    교차로 {city.Intersections.Count}(신호 {signals}) · 소화전 {city.Hydrants.Count}(간격 규칙 {city.RegularHydrantCount}) · 차고 후보 {city.GarageEntrances.Count} · 본부 {city.Headquarters}");
            report.AppendLine($"    도로 길이 — 간선 {arterial}칸 = {arterial * 20 / 1000f:F1}km · 보조 {collector}칸 = {collector * 20 / 1000f:F1}km · 그 밖 {alley}칸 · 다리 칸 {bridges}");
            var byType = city.Buildings.GroupBy(p => p.Type).OrderBy(g => (int)g.Key).Select(g => $"{BuildingTypes.Name(g.Key)} {g.Count()}");
            var (low, high, superTall) = city.CountByHeight();
            report.AppendLine($"    건물 {city.Buildings.Count}채(낮음 {low} · 고층 {high} · 초고층 {superTall}) — {string.Join(" · ", byType)}");
            ok &= Expect(report, city.GarageEntrances.Count == config.CityV2GarageCount, $"차고형 소방서 후보 {city.GarageEntrances.Count}곳(목표 {config.CityV2GarageCount})");
            ok &= Expect(report, city.Hydrants.Count > 0 && city.Intersections.Count > 0 && signals > 0, "소화전 · 교차로 · 신호가 있다");

            // ── 길 없는 건물 0 · 사거리 안 설 칸(게임 함수) ──
            // 2026-12-19: 「길 있음」을 새로 정했다 — 그려지는 모델 · 입구마다 보도까지 곧은 보행로(Probe OSM Walkways와 같은 CityWalkways). 옛 정의(정면 사각형 바로 앞 칸이
            // 도로)는 바닥 사각형만 봐서 대지 1×2의 뒷집 · 한 칸 두 채 뒷집을 못 봤다(v6에서 497채가 옛 검사를 통과하고 보행로가 없었다).
            using (var session = new GameSession(config, catalog, 12345, cityFires: true))
            {
                session.Grid.Quiet = true;
                FireGrid grid = session.Grid;
                ok &= Expect(report, grid.CityGenerator == latest && grid.MapSignature() == a.MapSignature(), $"새 게임 도시 = v{latest} 같은 지도");
                var fronts = new Vector2Int[city.Buildings.Count];
                int noFront = 0;
                for (int k = 0; k < city.Buildings.Count; k++)
                {
                    fronts[k] = FrontRoadOf(grid, city.Buildings[k]);   // 길찾기 목표(정면 앞 도로 칸) — 소방차가 서는 길
                    if (fronts[k].x < 0) noFront++;
                }
                List<WalkwayInfo> walkways = CityWalkways.Compute(grid, config, (x, y) => 0f);
                var noWalk = new HashSet<int>(walkways.Where(w => !w.Ok).Select(w => w.Building));
                var withDoor = new HashSet<int>(walkways.Select(w => w.Building));
                int towers = city.Buildings.Count(p => p.Type == BuildingType.ParkingTower);
                int noDoor = city.Buildings.Count - towers - withDoor.Count;
                ok &= Expect(report, noWalk.Count == 0 && noDoor == 0,
                             $"길 없는 건물 {noWalk.Count + noDoor}/{city.Buildings.Count}채(목표 0) — 현관 · 입구에서 보도까지 곧은 보행로(≤ 1칸 · 다른 대지 · 건물 · 주차장 안 지남) 없는 입구 {walkways.Count(w => !w.Ok)}/{walkways.Count} · 입구 없는 건물 {noDoor}(타워 {towers}채는 차 입구)");
                ok &= Expect(report, noFront == 0, $"정면 앞 도로 칸(소방차 길찾기 목표)이 없는 건물 {noFront}/{city.Buildings.Count}채(목표 0)");
                float range = grid.SprayRangeCells(config);
                int outOfRange = session.Buildings.All.Count(bd => !grid.TryVehicleStandCell(bd.Footprint, false, range, bd.Center, out _, out bool inRange, bd) || !inRange);
                ok &= Expect(report, outOfRange == 0, $"도로에서 사거리 {range:G}칸 · 시야 안에 설 칸이 없는 건물 {outOfRange}/{session.Buildings.All.Count}채(목표 0)");

                // ── 모든 소방서 후보 → 모든 건물 앞 도로(전수 · 게임 길찾기) ──
                var stations = new List<(string name, Vector2Int cell)> { ("본부", new FireStation(grid).Cell) };
                foreach (FireStation site in session.GarageSites) stations.Add(($"차고 {site.Cell}", site.EntranceCell));
                var finder = new RoadPathfinder(grid);
                int pairs = 0, reached = 0, worst = 0;
                clock.Restart();
                foreach ((string name, Vector2Int from) in stations)
                {
                    bool[] bfs = VehicleReach(grid, from);
                    int miss = 0;
                    foreach (Vector2Int front in fronts)
                    {
                        if (front.x < 0) continue;
                        pairs++;
                        List<Vector2Int> path = finder.FindPath(grid, config, from, front);
                        bool good = from == front || (ValidDrive(grid, from, path) && path[^1] == front && bfs[front.y * grid.Width + front.x]);
                        if (good) reached++;
                        else
                        {
                            miss++;
                            if (miss <= 3)
                                report.AppendLine($"      · {name} {from} → 앞 도로 {front} — 도달(칸 넓히기) {bfs[front.y * grid.Width + front.x]} · 길 {path.Count}칸 · 끝 {(path.Count > 0 ? path[^1] : front)} · 막힘 {grid.VehicleBlockedAt(front.x, front.y)} · 물 {grid.IsWater(front.x, front.y)} · 처음 어긋난 걸음 {BadStep(grid, from, path)}");
                        }
                    }
                    worst = Math.Max(worst, miss);
                    if (miss > 0) report.AppendLine($"      ✘ {name}에서 못 가는 건물 {miss}");
                }
                ok &= Expect(report, stations.Count == 1 + config.CityV2GarageCount && pairs > 0 && reached == pairs,
                    $"소방서 후보 {stations.Count}곳 × 건물 앞 도로 — 길찾기 {reached}/{pairs}쌍 성공({clock.Elapsed.TotalSeconds:F0}초 · 전수)");
            }

            // ── 옛 도시 저장(v1 · v2 · v3 · 형식 9의 v4 · v5 · v6 · v7)은 옛 생성기로 열린다 ──
            foreach (int generator in new[] { 1, 2, 3, 4, 5, 6, 7 })
            {
                GameSession.CityGeneratorForNewGames = generator;
                try
                {
                    using var source = new GameSession(config, catalog, 600 + generator, cityFires: true);
                    source.Grid.Quiet = true;
                    GameSnapshot snap = source.Capture();
                    snap.version = generator >= 4 ? 9 : 8;   // 형식 8 저장(이 브랜치 전 빌드가 쓴 것) · v4는 형식 9(2026-12-18 빈 땅 채우기 전 빌드)
                    LoadResult read = SaveService.Parse(JsonUtility.ToJson(snap));
                    GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator;
                    using var target = new GameSession(config, catalog, 9, cityFires: true);
                    target.Grid.Quiet = true;
                    string refused = null;
                    try { target.Apply(read.Snapshot, 9); }
                    catch (InvalidOperationException e) { refused = e.Message; }
                    ok &= Expect(report, read.Ok && refused == null && target.Grid.CityGenerator == generator && target.Grid.MapSignature() == source.Grid.MapSignature() &&
                        (target.Grid.City.Bounds != null) == (generator >= 4),
                        $"형식 {snap.version} · 생성기 v{generator} 도시 저장 → 이어 하기 생성기 v{target.Grid.CityGenerator} · 같은 지도{(refused != null ? " · 거부: " + refused : "")}");
                }
                finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }
            }

            // ── 배치 그림 ──
            string ascii = Path.Combine(OsmOut, "osm_city_ascii.txt");
            File.WriteAllText(ascii, AsciiCity(a), new UTF8Encoding(false));
            string png = DumpCityMap(a, config, Path.Combine(OsmOut, "osm_city_map.png"));
            report.AppendLine($"    배치 그림(눈으로 보기용 · 판정 아님): {ascii} · {png}");
            return ok;
        }

        private static string Hex(byte[] hash) => string.Concat(hash.Select(x => x.ToString("X2")));

        /// <summary>도시 도로(도시 사각 안 도로 칸)의 4방향 덩어리 수.</summary>
        private static int CountRoadIslands(FireGrid grid, out int roadCells)
        {
            int w = grid.Width, h = grid.Height, parts = 0;
            roadCells = 0;
            var seen = new bool[w * h];
            var queue = new Queue<int>();
            bool Road(int x, int y) => grid.InBounds(x, y) && grid.IsRoad(x, y) && grid.City.InCity(x, y);
            for (int s = 0; s < w * h; s++)
            {
                if (seen[s] || !Road(s % w, s / w)) continue;
                parts++;
                seen[s] = true;
                queue.Enqueue(s);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    roadCells++;
                    foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                    {
                        int nx = i % w + d.x, ny = i / w + d.y;
                        if (!Road(nx, ny) || seen[ny * w + nx]) continue;
                        seen[ny * w + nx] = true;
                        queue.Enqueue(ny * w + nx);
                    }
                }
            }
            return parts;
        }

        /// <summary>정면 변 바로 밖의 도시 길 칸(다리 아님) 중 변 가운데에 가장 가까운 것 — 없으면 (-1, -1).</summary>
        private static Vector2Int FrontRoadOf(FireGrid grid, BuildingPlan plan)
        {
            RectInt f = plan.Footprint;
            Vector2Int d = plan.Facing;
            var cells = new List<Vector2Int>();
            if (d.y != 0) { int y = d.y > 0 ? f.yMax : f.yMin - 1; for (int x = f.xMin; x < f.xMax; x++) cells.Add(new Vector2Int(x, y)); }
            else { int x = d.x > 0 ? f.xMax : f.xMin - 1; for (int y = f.yMin; y < f.yMax; y++) cells.Add(new Vector2Int(x, y)); }
            Vector2Int best = new(-1, -1);
            float bestDistance = float.MaxValue;
            foreach (Vector2Int c in cells)
            {
                if (!grid.InBounds(c.x, c.y) || !grid.IsRoad(c.x, c.y) || grid.City.IsBridge(c.x, c.y) || !grid.City.InCity(c.x, c.y)) continue;
                float dist = (new Vector2(c.x + .5f, c.y + .5f) - f.center).sqrMagnitude;
                if (dist < bestDistance) { bestDistance = dist; best = c; }
            }
            return best;
        }

        /// <summary>길찾기 결과가 실제로 달릴 수 있는 길인가 — 첫 칸이 출발 칸과 이웃(8방향)이고 모든 걸음이 이웃 칸 · 모든 칸에 설 수 있다(경로는 출발 칸을 안 담는다).</summary>
        /// <summary>ValidDrive가 처음 어긋난 걸음(진단용) — 칸 · 이유.</summary>
        private static string BadStep(FireGrid grid, Vector2Int from, List<Vector2Int> path)
        {
            Vector2Int at = from;
            foreach (Vector2Int c in path)
            {
                if (Mathf.Abs(c.x - at.x) > 1 || Mathf.Abs(c.y - at.y) > 1 || c == at) return $"{at}→{c} 이웃 아님";
                if (!grid.VehicleCanStandAt(c.x, c.y)) return $"{at}→{c} 설 수 없는 칸(도로 {grid.IsRoad(c.x, c.y)} · 막힘 {grid.VehicleBlockedAt(c.x, c.y)})";
                at = c;
            }
            return "없음";
        }

        private static bool ValidDrive(FireGrid grid, Vector2Int from, List<Vector2Int> path)
        {
            Vector2Int at = from;
            foreach (Vector2Int c in path)
            {
                if (Mathf.Abs(c.x - at.x) > 1 || Mathf.Abs(c.y - at.y) > 1 || c == at || !grid.VehicleCanStandAt(c.x, c.y)) return false;
                at = c;
            }
            return path.Count > 0;
        }

        /// <summary>지상 장비가 설 수 있는 칸으로 from에서 닿는 칸(4방향 · 게임의 막힌 칸 규칙).</summary>
        private static bool[] VehicleReach(FireGrid grid, Vector2Int from)
        {
            int w = grid.Width;
            var seen = new bool[w * grid.Height];
            if (!grid.VehicleCanStandAt(from.x, from.y)) return seen;
            var queue = new Queue<int>();
            seen[from.y * w + from.x] = true;
            queue.Enqueue(from.y * w + from.x);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (Vector2Int d in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                {
                    int nx = i % w + d.x, ny = i / w + d.y;
                    if (!grid.VehicleCanStandAt(nx, ny) || seen[ny * w + nx]) continue;
                    seen[ny * w + nx] = true;
                    queue.Enqueue(ny * w + nx);
                }
            }
            return seen;
        }

        /// <summary>한 칸 = 한 글자(북쪽이 위) — = 간선 · - 보조 · ~ 물 · B 다리 · # 건물 · + 철도 자리 · H 본부 · G 차고 후보 · 숲은 빈칸.</summary>
        private static string AsciiCity(FireGrid grid)
        {
            CityLayout city = grid.City;
            var hq = city.Headquarters ?? new Vector2Int(-1, -1);
            var garages = new HashSet<Vector2Int>(city.GarageEntrances);
            var building = new bool[grid.Width * grid.Height];
            foreach (BuildingPlan p in city.Buildings)
                foreach (Vector2Int c in p.Footprint.allPositionsWithin) building[c.y * grid.Width + c.x] = true;
            var sb = new StringBuilder();
            for (int y = grid.Height - 1; y >= 0; y--)
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    var c = new Vector2Int(x, y);
                    char ch = ' ';
                    if (c == hq) ch = 'H';
                    else if (garages.Contains(c)) ch = 'G';
                    else if (city.IsBridge(x, y)) ch = 'B';
                    else if (grid.IsRoad(x, y)) ch = city.RoadClassAt(x, y) == RoadClass.Arterial ? '=' : city.RoadClassAt(x, y) == RoadClass.Rural ? ':' : '-';
                    else if (grid.IsWater(x, y)) ch = '~';
                    else if (building[y * grid.Width + x]) ch = '#';
                    else if (city.InCity(x, y)) ch = city.GroundAt(x, y) == CityGround.IndustrialYard ? ',' : city.GroundAt(x, y) == CityGround.Park ? '"' : '.';
                    sb.Append(ch);
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
