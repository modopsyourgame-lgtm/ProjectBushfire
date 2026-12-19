using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 사람 눈 확인용 캡처 자리 목록(2026-12-19 3차) — 「숫자 검사는 통과했는데 눈에는 틀렸다」가 두 번이라 단계마다 캡처를 열어 본다.
    /// 자리를 손으로 적지 않는다(도시가 바뀌면 낡는다) — 새 게임 도시에서 규칙으로 고른다(막다른 길 · 교차로 · 광장 · 주차장 · 타워 · 건물).
    /// 출력 = <c>city-osm-spots</c> 자체 검사가 읽는 줄(이름 x y 확대 방위). <c>-spotsout 폴더</c>.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Write OSM Capture Spots")]
        public static void RunOsmSpotList() => Run("OSM 캡처 자리 목록", WriteOsmSpotList);

        private static bool WriteOsmSpotList(StringBuilder report)
        {
            var (config, _) = Assets();
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-spotsout");
            string dir = at >= 0 && at + 1 < args.Length ? args[at + 1] : @"D:\Unity\_BushfireTemp\osm\r3\spots";
            Directory.CreateDirectory(dir);
            var grid = new FireGrid(config, MapKind.City, CityLayout.LatestGenerator);
            CityLayout city = grid.City;
            if (city?.Bounds == null) { report.AppendLine("  ✘ OSM 도시가 아니다"); return false; }
            RectInt area = city.Bounds.Value;
            int tile = OsmTiles.All[0].Size, midX = area.xMin + tile, midY = area.yMin + tile;
            // 조각 번호(1 도심 왼쪽 위 · 2 격자 주택가 왼쪽 아래 · 3 공업 오른쪽 위 · 4 교외 오른쪽 아래).
            int TileOf(Vector2 p) => p.x < midX ? (p.y > midY ? 1 : 2) : (p.y > midY ? 3 : 4);
            string Line(string name, Vector2 p, float zoom, float yaw) =>
                string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00} {2:0.00} {3:0.#} {4:0.#}", name, p.x, p.y, zoom, yaw);
            bool City(int x, int y) => city.RoadClassAt(x, y) is not (RoadClass.None or RoadClass.Rural);
            uint Mix(int a, int b) { unchecked { uint h = (uint)(a * 73856093) ^ (uint)(b * 19349663); h ^= h >> 13; h *= 0x5bd1e995; return h ^ (h >> 15); } }

            // ── 1단계: 막다른 길 · 교차로 · 굽은 길 · 광장 · 상가 줄 · 공장 줄 ──
            var deadEnds = new List<Vector2Int>();
            var bends = new List<Vector2Int>();
            foreach (Vector2Int c in area.allPositionsWithin)
            {
                if (!City(c.x, c.y)) continue;
                bool n = City(c.x, c.y + 1), s = City(c.x, c.y - 1), e = City(c.x + 1, c.y), w = City(c.x - 1, c.y);
                int count = (n ? 1 : 0) + (s ? 1 : 0) + (e ? 1 : 0) + (w ? 1 : 0);
                if (count == 1) deadEnds.Add(c);
                if (count == 2 && !(n && s) && !(e && w)) bends.Add(c);
            }
            var stage1 = new List<string>();
            foreach (int t in new[] { 4, 2, 1, 3 })
            {
                int take = t == 4 ? 3 : 1, k = 0;
                foreach (Vector2Int c in deadEnds.Where(c => TileOf(c) == t).OrderBy(c => Mix(c.x, c.y)).Take(take))
                    stage1.Add(Line($"s1-deadend-t{t}-{++k}", new Vector2(c.x + .5f, c.y + .5f), 7f, 0f));
                k = 0;
                foreach (Intersection i in city.Intersections.Where(i => TileOf(i.Cell) == t).OrderBy(i => Mix(i.Cell.x, i.Cell.y)).Take(t == 4 ? 2 : 1))
                    stage1.Add(Line($"s1-cross-t{t}-{++k}", new Vector2(i.Cell.x + .5f, i.Cell.y + .5f), 7f, 0f));
                k = 0;
                foreach (Intersection i in city.Intersections.Where(i => TileOf(i.Cell) == t && i.Signal).OrderBy(i => Mix(i.Cell.y, i.Cell.x)).Take(1))
                    stage1.Add(Line($"s1-signal-t{t}-{++k}", new Vector2(i.Cell.x + .5f, i.Cell.y + .5f), 6f, 0f));
                k = 0;
                foreach (Vector2Int c in bends.Where(c => TileOf(c) == t).OrderBy(c => Mix(c.x, c.y)).Take(1))
                    stage1.Add(Line($"s1-bend-t{t}-{++k}", new Vector2(c.x + .5f, c.y + .5f), 7f, 0f));
            }
            int p = 0;
            foreach (Vector2[] ring in city.Plazas.OrderByDescending(r => r.Length).Take(2))
            {
                Vector2 centre = Vector2.zero;
                foreach (Vector2 v in ring) centre += v;
                stage1.Add(Line($"s1-plaza-{++p}", centre / ring.Length, 7f, 0f));
            }
            foreach (var pick in new (string name, BuildingType type, int tile)[] { ("shop", BuildingType.ShopLow, 2), ("shop", BuildingType.ShopMid, 1), ("factory", BuildingType.Factory, 3), ("warehouse", BuildingType.Warehouse, 3), ("office", BuildingType.Office, 1) })
            {
                BuildingPlan? plan = city.Buildings.Where(b => b.Type == pick.type && TileOf(b.Footprint.center) == pick.tile).OrderBy(b => Mix(b.Footprint.x, b.Footprint.y)).Cast<BuildingPlan?>().FirstOrDefault();
                if (plan is BuildingPlan found) stage1.Add(Line($"s1-{pick.name}-t{pick.tile}", found.Footprint.center, 7f, 0f));
            }
            stage1.Add(Line("s1-suburb-wide", new Vector2(midX + tile * .5f, area.yMin + tile * .5f), 24f, 0f));
            stage1.Add(Line("s1-grid-wide", new Vector2(area.xMin + tile * .5f, area.yMin + tile * .5f), 24f, 0f));
            File.WriteAllLines(Path.Combine(dir, "stage1.txt"), stage1, new UTF8Encoding(false));

            // ── 2단계: 도로로 안 만든 주차장 service 길이 있던 자리(조각마다 긴 것 셋) + 1단계에서 길이 얽혀 있던 상가 자리 ──
            var stage2 = new List<string>();
            OsmBuildStats build = OsmBuildStats.Last;
            for (int k = 0; k < OsmTiles.All.Count; k++)
            {
                OsmTile osm = OsmTiles.All[k];
                Vector2Int origin = build.Tile[k].Origin;
                int taken = 0;
                foreach (int r in Enumerable.Range(0, osm.Roads.Count).Where(osm.RoadServesParking).OrderByDescending(r => osm.Roads[r].cells.Length).ThenBy(r => r))
                {
                    Vector2Int[] cells = osm.Roads[r].cells;
                    Vector2Int mid = cells[cells.Length / 2] + origin;
                    stage2.Add(Line($"s2-lotroad-t{k + 1}-{++taken}", new Vector2(mid.x + .5f, mid.y + .5f), 9f, 0f));
                    if (taken == 3) break;
                }
            }
            stage2.Add(Line("s2-mall-t2", new Vector2(48.5f, 50.5f), 9f, 0f));
            stage2.Add(Line("s2-suburb-wide", new Vector2(midX + tile * .5f, area.yMin + tile * .5f), 24f, 0f));
            stage2.Add(Line("s2-downtown-wide", new Vector2(area.xMin + tile * .5f, midY + tile * .5f), 24f, 0f));
            File.WriteAllLines(Path.Combine(dir, "stage2.txt"), stage2, new UTF8Encoding(false));
            report.AppendLine($"  ✔ stage2.txt {stage2.Count}곳 · {build}");
            report.AppendLine($"  ✔ stage1.txt {stage1.Count}곳(막다른 길 {deadEnds.Count} · 굽은 칸 {bends.Count} · 교차로 {city.Intersections.Count} · 광장 {city.Plazas.Count})");
            return true;
        }
    }
}
