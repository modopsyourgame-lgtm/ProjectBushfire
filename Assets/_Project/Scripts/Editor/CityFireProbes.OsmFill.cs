using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// OSM 도시 빈 땅 원인 표(2026-12-18 · 사람 확인 「도심 블록 여러 개가 건물 없이 회색 포장 바닥만」). 조각마다
    /// ① OSM 건물 외곽선 수 → 게임에 놓인 건물 수 · 못 지은 이유별(도로 접근 · 한 칸 하나 · 이음매 · 맞는 모델 없음 · 기타)
    /// ② 블록 안 면적 중 「아무것도 없는 포장 바닥」(건물 없음 · 바닥이 Lot 또는 공업 마당 · 철도 · 소방서 대지 제외) 비율과 그 칸이 OSM에서 무엇이었나
    /// ③ OSM에 원래 건물이 없는 블록(주차장 · 녹지 · 정보 없음)을 센다. 기준: ① 도심 빈 포장 ≤ 10%.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Empty Land (v4)")]
        public static void RunOsmEmptyLand() => Run("OSM 빈 땅", CheckOsmEmptyLand);

        private static readonly string[] OsmTileNames = { "① 도심", "② 격자 주택가", "③ 공업", "④ 교외" };

        private static bool CheckOsmEmptyLand(StringBuilder report)
        {
            var (config, _) = Assets();
            var grid = new FireGrid(config, MapKind.City, CityLayout.LatestGenerator);
            OsmBuildStats stats = OsmBuildStats.Last;
            CityLayout city = grid.City;
            if (city == null || stats == null || stats.Tile.Length == 0) { report.AppendLine("  ✘ v4 도시 · 수치가 없다"); return false; }
            IReadOnlyList<OsmTile> tiles = OsmTiles.All;
            int w = grid.Width;

            // 건물 칸 · 소방서 대지
            var built = new bool[w * grid.Height];
            foreach (BuildingPlan plan in city.Buildings)
                foreach (RectInt r in plan.AllParts())
                    foreach (Vector2Int c in r.allPositionsWithin) built[c.y * w + c.x] = true;
            var station = new bool[built.Length];
            foreach (Vector2Int c in city.HeadquartersLot.allPositionsWithin) if (grid.InBounds(c.x, c.y)) station[c.y * w + c.x] = true;
            foreach (Vector2Int e in city.GarageEntrances)
                foreach (Vector2Int c in new RectInt(e.x - 1, e.y + 1, 3, 2).allPositionsWithin) if (grid.InBounds(c.x, c.y)) station[c.y * w + c.x] = true;

            report.AppendLine($"    {stats}");
            report.AppendLine("    ── 건물: OSM 외곽선 → 지음 · 못 지은 이유(도로 접근 / 한 칸 하나 / 이음매 / 맞는 모델 없음 / 기타) · OSM 건물 칸 중 지은 칸 ──");
            for (int k = 0; k < stats.Tile.Length; k++)
            {
                OsmTileStats t = stats.Tile[k];
                int[] d = t.Dropped;
                report.AppendLine($"    {OsmTileNames[k],-8} OSM {t.Osm,5} → 지음 {t.Placed,5}(큰 건물 {t.MultiModel}) · 뺌 {t.Osm - t.Placed,5} = 도로 접근 {d[0]} / 한 칸 하나 {d[1]} / 이음매 {d[2]} / 모델 없음 {d[3]} / 기타 {d[4]}" +
                                  $" · 한 칸 두 채 {t.SharedCell} · OSM 건물 칸 {t.OsmCells} 중 지은 칸 {t.PlacedCells}({Pct(t.PlacedCells, t.OsmCells)})");
            }

            // 블록 · 빈 포장
            report.AppendLine("    ── 블록 안 땅: 빈 포장(아무것도 없는 회색 바닥) 비율 · 그 칸이 OSM에서 무엇이었나 · 바닥 종류 ──");
            bool ok = true;
            var label = new int[built.Length];
            for (int k = 0; k < tiles.Count; k++)
            {
                OsmTile tile = tiles[k];
                Vector2Int o = stats.Tile[k].Origin;
                var osmBuilding = new bool[tile.Size * tile.Size];
                foreach (OsmBuilding b in tile.Buildings) foreach (Vector2Int c in b.Cells) osmBuilding[tile.Index(c.x, c.y)] = true;
                int land = 0, empty = 0, emptyParking = 0, emptyGreen = 0, emptyLostBuilding = 0, emptyNoInfo = 0;
                var groundCount = new int[8];
                for (int ly = 0; ly < tile.Size; ly++)
                    for (int lx = 0; lx < tile.Size; lx++)
                    {
                        int x = o.x + lx, y = o.y + ly, i = y * w + x, li = tile.Index(lx, ly);
                        if (!BlockLand(grid, x, y) || tile.Rail[li] || station[i]) continue;
                        land++;
                        CityGround g = city.GroundAt(x, y);
                        groundCount[(int)g]++;
                        if (built[i] || (g != CityGround.Lot && g != CityGround.IndustrialYard)) continue;
                        empty++;
                        if (osmBuilding[li]) emptyLostBuilding++;
                        else if (tile.Parking[li]) emptyParking++;
                        else if (tile.Green[li] || tile.Landuse[li] == 'g') emptyGreen++;
                        else emptyNoInfo++;
                    }
                string grounds = string.Join(" · ", new[] { CityGround.Lot, CityGround.IndustrialYard, CityGround.Parking, CityGround.Lawn, CityGround.Park }
                    .Select(g => $"{g} {groundCount[(int)g]}"));
                report.AppendLine($"    {OsmTileNames[k],-8} 블록 땅 {land}칸 · 빈 포장 {empty}칸 = {Pct(empty, land)} — OSM 건물 자리 {emptyLostBuilding} · 주차장 {emptyParking} · 녹지 {emptyGreen} · 정보 없음 {emptyNoInfo} | {grounds}");
                if (k == 0) ok &= Expect(report, empty * 10 <= land, $"① 도심 빈 포장 {Pct(empty, land)}(목표 10% 이하)");

                // OSM에 원래 건물이 없는 블록
                int blocks = 0, noBuilding = 0, parkingBlocks = 0, greenBlocks = 0, otherBlocks = 0, noBuildingCells = 0;
                System.Array.Clear(label, 0, label.Length);
                var stack = new Stack<int>();
                for (int ly = 0; ly < tile.Size; ly++)
                    for (int lx = 0; lx < tile.Size; lx++)
                    {
                        int sx = o.x + lx, sy = o.y + ly, start = sy * w + sx;
                        if (label[start] != 0 || !BlockLand(grid, sx, sy)) continue;
                        blocks++;
                        int cells = 0, osm = 0, park = 0, green = 0;
                        label[start] = blocks;
                        stack.Push(start);
                        while (stack.Count > 0)
                        {
                            int at = stack.Pop(), x = at % w, y = at / w;
                            cells++;
                            int tx = x - o.x, ty = y - o.y;
                            if (tile.Inside(tx, ty))
                            {
                                int li = tile.Index(tx, ty);
                                if (osmBuilding[li]) osm++;
                                if (tile.Parking[li]) park++;
                                if (tile.Green[li] || tile.Landuse[li] == 'g') green++;
                            }
                            foreach (Vector2Int d in new[] { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down })
                            {
                                int nx = x + d.x, ny = y + d.y;
                                if (nx < o.x || ny < o.y || nx >= o.x + tile.Size || ny >= o.y + tile.Size) continue;
                                int ni = ny * w + nx;
                                if (label[ni] != 0 || !BlockLand(grid, nx, ny)) continue;
                                label[ni] = blocks;
                                stack.Push(ni);
                            }
                        }
                        if (osm > 0) continue;
                        noBuilding++;
                        noBuildingCells += cells;
                        if (park * 2 >= cells) parkingBlocks++;
                        else if (green * 2 >= cells) greenBlocks++;
                        else otherBlocks++;
                    }
                report.AppendLine($"    {"",-8} 블록 {blocks}개 중 OSM 건물이 원래 없는 블록 {noBuilding}개({noBuildingCells}칸) — 주차장 {parkingBlocks} · 녹지 {greenBlocks} · 정보 없음 {otherBlocks}");
            }
            WriteEmptyMap(grid, city, built, station, tiles, stats);
            ok &= CheckBlockFill(report, config, stats, city);
            return ok;
        }

        /// <summary>블록 종류 글자 — 채우지 않는 열린 땅(p 공원 · t 운동장 · s 학교 · m 묘지 · P 주차장 · g 녹지) 또는 토지 이용(r · c · i) · . 정보 없음.</summary>
        private static char BlockKindOf(BlockFillInfo b) => b.Excluded ? b.Open : b.UseFromLanduse ? b.Use : '.';

        /// <summary>
        /// 빈 블록 채우기 2차(생성기 v6) — 조각마다 「건물 0채인 블록」 수와 그 블록이 OSM에서 무엇인지(전 = v5 · 후 = v6), 채운 블록 · 기준 미달.
        /// 기준: 채우는 대상인 블록(열린 땅 · 주차장이 아니고 건물 칸 비율이 기준보다 적던 블록) 중 채운 뒤에도 기준 미달 0개.
        /// </summary>
        private static bool CheckBlockFill(StringBuilder report, SimConfig config, OsmBuildStats after, CityLayout city)
        {
            bool ok = true;
            int prior = city.GeneratorVersion >= 7 ? 6 : 5;   // 전 = 바로 앞 생성기(v7이면 v6 · 2026-12-19 대지 한 겹)
            new FireGrid(config, MapKind.City, prior);
            OsmBuildStats before = OsmBuildStats.Last;
            bool oneLot = city.GeneratorVersion >= 7;
            string Kinds(IEnumerable<BlockFillInfo> list)
            {
                var names = new (char k, string n)[] { ('r', "주택지"), ('c', "상업지"), ('i', "공업지"), ('.', "정보 없음"), ('p', "공원"), ('t', "운동장"), ('s', "학교"), ('m', "묘지"), ('P', "주차장"), ('g', "녹지") };
                var counts = list.GroupBy(BlockKindOf).ToDictionary(g => g.Key, g => g.Count());
                return string.Join(" · ", names.Select(x => $"{x.n} {(counts.TryGetValue(x.k, out int c) ? c : 0)}"));
            }
            report.AppendLine($"    ── 빈 블록 채우기: 건물 0채인 블록(OSM에서 무엇인가 — 물은 블록이 아니다) · 전 v{prior} / 후 v{city.GeneratorVersion}{(oneLot ? " · 대지 한 겹(안쪽은 뒷마당)" : "")} ──");
            var reasons = new Dictionary<string, int>();
            int targetsLeft = 0, targets = 0, added = 0;
            for (int k = 0; k < after.Tile.Length; k++)
            {
                var b5 = before.Blocks.Where(b => b.Tile == k).ToList();
                var b6 = after.Blocks.Where(b => b.Tile == k).ToList();
                var empty5 = b5.Where(b => b.BuildingsAfter == 0).ToList();
                var empty6 = b6.Where(b => b.BuildingsAfter == 0).ToList();
                var t6 = b6.Where(b => b.Target).ToList();
                int under = t6.Count(b => b.CoverAfter < b.Threshold - 1e-4f);
                targets += t6.Count;
                targetsLeft += under;
                added += b6.Sum(b => b.Added);   // 대상 블록 + 옛 철길 띠(v9 — 대상이 아닌 블록에도 짓는다)
                int noRoad = b6.Count(b => b.Under && !b.Target);
                foreach (BlockFillInfo b in t6.Where(b => b.CoverAfter < b.Threshold - 1e-4f))
                {
                    string why = b.UnderReason ?? "이유 없음";
                    reasons[why] = reasons.TryGetValue(why, out int rc) ? rc + 1 : 1;
                }
                report.AppendLine($"    {OsmTileNames[k],-8} 블록 {b6.Count} · 건물 0채 블록 전 {empty5.Count} → 후 {empty6.Count} · 채운 블록 {t6.Count}(지은 건물 {t6.Sum(b => b.Added)} · 깊이로 늘린 대지 {t6.Sum(b => b.Deepened)} · 뒷마당 칸 {b6.Sum(b => b.BackyardCells)}) · 채운 뒤 기준 미달 {under}" +
                                  $" · 도로에 맞닿은 빈 칸이 없어 못 채우는 미달 블록 {noRoad}({b6.Where(b => b.Under && !b.Target).Sum(b => b.Cells)}칸) · 옮겨 살린 건물 {after.Tile[k].Moved}");
                report.AppendLine($"    {"",-8}   전 0채 블록: {Kinds(empty5)}");
                report.AppendLine($"    {"",-8}   후 0채 블록: {Kinds(empty6)}");
                foreach (BlockFillInfo b in t6.Where(b => b.CoverAfter < b.Threshold - 1e-4f).Take(5))
                    report.AppendLine($"    {"",-8}   미달 블록 {b.Block}: 칸 {b.Cells} · 채울 수 있는 칸 {b.Fillable} · 건물 칸 {b.BuildingCellsBefore} → {b.BuildingCellsAfter}({b.CoverAfter:P0} < {b.Threshold:P0}) · 성격 {b.Use} · 남은 빈 칸 {b.EmptyLeft}(길가 {b.EmptyRoadSideLeft}){(b.UnderReason != null ? " · " + b.UnderReason : "")}");
            }
            int filledPlans = city.Buildings.Count(p => p.Origin == BuildingOrigin.Filled);
            ok &= Expect(report, added == filledPlans, $"채운 건물 수 {added} = 생성기가 「채움」으로 표시한 건물 {filledPlans}");
            string threshold = $"주택 {config.OsmFillCoverResidential:P0} · 상업 {config.OsmFillCoverCommercial:P0} · 공업 {config.OsmFillCoverIndustrial:P0}";
            if (!oneLot)
            {
                ok &= Expect(report, targets > 0 && targetsLeft == 0, $"채우는 대상인 블록 {targets}개 중 채운 뒤에도 기준 미달 {targetsLeft}개({threshold})");
                return ok;
            }
            // v7 — 기준 미달은 수와 이유만 적는다(사람 지시 · 기준을 맞추려고 안쪽에 짓지 않는다).
            report.AppendLine($"    채우는 대상 블록 {targets}개 중 채운 뒤에도 기준 미달 {targetsLeft}개({threshold}) — 이유: " + (reasons.Count == 0 ? "없음" : string.Join(" · ", reasons.Select(e => $"{e.Key} {e.Value}"))));
            ok &= Expect(report, targets > 0 && !reasons.ContainsKey("이유 없음"), $"기준 미달 블록은 모두 이유가 있다(대지 한 겹 규칙 때문인지)");
            // 채운 건물 — 대지 한 겹: 앞 변 칸마다 바로 앞이 도시 길 · 깊이 ≤ 2칸 · 깊이 2칸이면 뒤 줄은 어느 길에도 안 맞닿는다(뒤 길 대지를 안 먹었다).
            FireGrid grid = new FireGrid(config, MapKind.City, city.GeneratorVersion);
            int badFront = 0, tooDeep = 0, ateBack = 0, deepened = 0;
            bool Road(int x, int y) => grid.InBounds(x, y) && grid.IsRoad(x, y) && !grid.City.IsBridge(x, y) && grid.City.InCity(x, y) && grid.City.RoadClassAt(x, y) != RoadClass.Rural;
            foreach (BuildingPlan p in grid.City.Buildings.Where(p => p.Origin == BuildingOrigin.Filled))
            {
                bool sideways = p.Facing.x != 0;
                int depth = sideways ? p.Footprint.width : p.Footprint.height;
                if (depth > 2) tooDeep++;
                RectInt f = p.Footprint;
                Vector2Int d = p.Facing;
                var front = new List<Vector2Int>();
                var back = new List<Vector2Int>();
                foreach (Vector2Int c in f.allPositionsWithin)
                {
                    Vector2Int ahead = c + d;
                    if (!f.Contains(ahead)) front.Add(ahead);
                    if (!f.Contains(c - d)) back.Add(c);
                }
                if (front.Any(c => !Road(c.x, c.y))) badFront++;
                if (depth >= 2 && back.Any(c => Road(c.x + 1, c.y) || Road(c.x - 1, c.y) || Road(c.x, c.y + 1) || Road(c.x, c.y - 1))) ateBack++;
            }
            ok &= Expect(report, badFront == 0 && tooDeep == 0 && ateBack == 0 && deepened == 0,
                         $"채운 건물 대지 한 겹 — 앞 변 앞이 도로 아님 {badFront} · 깊이 3칸 이상 {tooDeep} · 뒤 줄이 다른 길에 맞닿음(뒤 길 대지를 먹음) {ateBack}");
            return ok;
        }

        /// <summary>블록 땅 = 도시 사각 안 · 도로 아님 · 물 아님.</summary>
        private static bool BlockLand(FireGrid grid, int x, int y) => grid.InBounds(x, y) && grid.City.InCity(x, y) && !grid.IsRoad(x, y) && !grid.IsWater(x, y);

        private static string Pct(int a, int b) => b > 0 ? $"{100.0 * a / b:F1}%" : "-";

        /// <summary>① 도심 칸 그림 — # 건물 · . 빈 포장 · P 주차장 바닥 · g 풀 · = 도로 · ~ 물 · S 소방서 대지(D:\Unity\_BushfireTemp\osm\empty_land_downtown.txt).</summary>
        private static void WriteEmptyMap(FireGrid grid, CityLayout city, bool[] built, bool[] station, IReadOnlyList<OsmTile> tiles, OsmBuildStats stats)
        {
            Directory.CreateDirectory(OsmOut);
            var sb = new StringBuilder();
            Vector2Int o = stats.Tile[0].Origin;
            int size = tiles[0].Size, w = grid.Width;
            for (int y = o.y + size - 1; y >= o.y; y--)
            {
                for (int x = o.x; x < o.x + size; x++)
                {
                    int i = y * w + x;
                    char c = grid.IsWater(x, y) ? '~' : grid.IsRoad(x, y) ? '=' : built[i] ? '#' : station[i] ? 'S' :
                        city.GroundAt(x, y) switch { CityGround.Parking => 'P', CityGround.Lawn or CityGround.Park => 'g', _ => '.' };
                    sb.Append(c);
                }
                sb.AppendLine();
            }
            File.WriteAllText(Path.Combine(OsmOut, "empty_land_downtown.txt"), sb.ToString());
        }
    }
}
