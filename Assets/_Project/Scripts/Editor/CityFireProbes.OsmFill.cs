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
