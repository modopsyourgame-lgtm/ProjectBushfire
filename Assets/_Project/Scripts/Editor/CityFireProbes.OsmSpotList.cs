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

            // 마주 보는 방위(자체 검사 관례) — 바깥을 보는 법선 f를 정면으로 보려면 Atan2(−f.x, −f.y).
            float Facing(Vector2 f) => Mathf.Repeat(Mathf.Atan2(-f.x, -f.y) * Mathf.Rad2Deg, 360f);

            // ── 3단계: 평지 주차장 6곳(조각마다 · 가까이 진입로 쪽에서 + 위에서) ──
            var stage3 = new List<string>();
            var lotPicks = new List<ParkingLot>();
            foreach ((int t, int take) in new[] { (4, 2), (2, 2), (1, 1), (3, 1) })
                lotPicks.AddRange(city.ParkingLots.Where(l => l.Planned != null && TileOf(l.Planned.Value.Opening) == t).OrderBy(l => Mix(l.Index, 7)).Take(take));
            foreach (ParkingLot l in city.ParkingLots.OrderBy(l => Mix(l.Index, 13)))
            {
                if (lotPicks.Count >= 6) break;
                if (l.Planned != null && !lotPicks.Contains(l)) lotPicks.Add(l);
            }
            int lotShot = 0;
            foreach (ParkingLot l in lotPicks)
            {
                TowerRamp ramp = l.Planned.Value;
                lotShot++;
                Vector2 mouth = Vector2.Lerp(ramp.Opening, ramp.RoadPoint, .6f);
                stage3.Add(Line($"s3-lot{lotShot}-t{TileOf(ramp.Opening)}-near", mouth, 6f, Facing(ramp.Normal)));
                stage3.Add(Line($"s3-lot{lotShot}-t{TileOf(ramp.Opening)}-top", ramp.Opening - ramp.Normal * 1.2f, 9f, 0f));
            }
            File.WriteAllLines(Path.Combine(dir, "stage3.txt"), stage3, new UTF8Encoding(false));
            report.AppendLine($"  ✔ stage3.txt {stage3.Count}장(주차장 {lotPicks.Count}곳 / 전체 {city.ParkingLots.Count})");
            for (int why = 0; why < OsmBuildStats.LotFailureNames.Length; why++)
            {
                var list = build.LotFailures.Where(f => f.Why == why).ToList();
                report.AppendLine($"    못 낸 이유 — {OsmBuildStats.LotFailureNames[why]}: {list.Count}곳(외곽선 넓이 400㎡ 미만 {list.Count(f => f.AreaSquareMeters < 400f)} · 1,000㎡ 이상 {list.Count(f => f.AreaSquareMeters >= 1000f)})");
            }
            for (int k = 0; k < build.Tile.Length; k++)
                report.AppendLine($"    조각 {k + 1}: OSM 주차장 {build.Tile[k].ParkingOsm} → 타워 {build.Tile[k].ParkingTowers} · 평지 {build.Tile[k].ParkingLots}(주차칸 {build.Tile[k].ParkingStalls} · 세운 차 {build.Tile[k].ParkedCars}) (그중 다시 시도로 살림 {build.Tile[k].ParkingRevived}) · 못 냄 {build.Tile[k].ParkingDropped}(판 못 짬 {build.Tile[k].ParkingNoPlate} · 진입로 못 냄 {build.Tile[k].ParkingNoRamp} → 채움 건물이 들어섬 {build.Tile[k].ParkingFilled} · 풀밭으로 남음 {build.Tile[k].ParkingGrass} · 빈 칸이 없는 자투리 {build.Tile[k].ParkingSliver})");

            // ── 4단계: 주차 타워 2곳(차 입구 쪽 · 그 반대쪽 · 옆) ──
            var stage4 = new List<string>();
            int towerShot = 0;
            for (int id = 0; id < city.Buildings.Count && towerShot < 2; id++)
            {
                BuildingPlan plan = city.Buildings[id];
                if (plan.Type != BuildingType.ParkingTower || !city.TowerRamps.TryGetValue(id, out TowerRamp ramp)) continue;
                towerShot++;
                Vector2 c = plan.Footprint.center;
                stage4.Add(Line($"s4-tower{towerShot}-front", c, 6f, Facing(ramp.Normal)));
                stage4.Add(Line($"s4-tower{towerShot}-back", c, 6f, Facing(-ramp.Normal)));
                stage4.Add(Line($"s4-tower{towerShot}-side", c, 6f, Facing(ramp.Tangent)));
                stage4.Add(Line($"s4-tower{towerShot}-wide", c, 10f, Facing(ramp.Normal) + 35f));
            }
            File.WriteAllLines(Path.Combine(dir, "stage4.txt"), stage4, new UTF8Encoding(false));
            report.AppendLine($"  ✔ stage4.txt {stage4.Count}장(타워 {towerShot}곳 / 전체 {city.TowerRamps.Count})");

            // ── 5단계: 무작위 건물 20채(집 10 · 아파트 · 상가 10) — 정면(계획서의 도로 쪽)에서 가까이 ──
            var stage5 = new List<string>();
            bool Home(BuildingType t) => t is BuildingType.House or BuildingType.WoodenHouse or BuildingType.House2 or BuildingType.Townhouse;
            bool Big(BuildingType t) => t is BuildingType.Apartment or BuildingType.Villa or BuildingType.ShopLow or BuildingType.ShopMid or BuildingType.Office or BuildingType.Midrise;
            void Pick(string tag, Func<BuildingType, bool> match, int count, int perType)
            {
                int k = 0;
                var seenTypes = new Dictionary<BuildingType, int>();
                foreach (int id in Enumerable.Range(0, city.Buildings.Count).Where(i => match(city.Buildings[i].Type)).OrderBy(i => Mix(i, 29)))
                {
                    BuildingPlan plan = city.Buildings[id];
                    seenTypes.TryGetValue(plan.Type, out int had);
                    if (had >= perType) continue;   // 종류를 고르게
                    seenTypes[plan.Type] = had + 1;
                    Vector2 f = plan.Facing;
                    stage5.Add(Line($"s5-{tag}{++k:00}-{plan.Type}-{id}", plan.Footprint.center + f * .4f, 6f, Facing(f)));
                    if (k == count) break;
                }
            }
            Pick("home", Home, 10, 4);
            Pick("big", Big, 10, 2);
            File.WriteAllLines(Path.Combine(dir, "stage5.txt"), stage5, new UTF8Encoding(false));

            // ── 6단계: 길가에서 한 칸 들어간 단독주택(긴 보행로) 4채 · 다시 시도로 살린 주차장 4곳 · 뒤에서 본 집 줄 2곳 ──
            var stage6 = new List<string>();
            int far = 0;
            foreach (int id in Enumerable.Range(0, city.Buildings.Count).OrderBy(i => Mix(i, 61)))
            {
                BuildingPlan plan = city.Buildings[id];
                if (!BuildingAccess.IsDetachedHouse(plan.Type) || plan.Origin == BuildingOrigin.Filled) continue;
                Vector2 f = plan.Facing;
                int depth = plan.Facing.x != 0 ? plan.Footprint.width : plan.Footprint.height;
                Vector2Int front = Vector2Int.FloorToInt(plan.Footprint.center + f * (depth * .5f + .5f));
                if (City(front.x, front.y) || depth < 2) continue;   // 바닥이 2칸 깊이(앞마당 붙임)인 집 — 모델이 뒤 칸에 서고 보행로가 길다
                stage6.Add(Line($"s6-farhouse{++far}-{plan.Type}-{id}", plan.Footprint.center + f * .8f, 6f, Facing(f)));
                if (far == 4) break;
            }
            if (far < 4)
                foreach (int id in Enumerable.Range(0, city.Buildings.Count).OrderBy(i => Mix(i, 61)))
                {
                    BuildingPlan plan = city.Buildings[id];
                    int depth = plan.Facing.x != 0 ? plan.Footprint.width : plan.Footprint.height;
                    if (!BuildingAccess.IsDetachedHouse(plan.Type) || plan.Origin == BuildingOrigin.Filled || depth < 2) continue;
                    Vector2 f = plan.Facing;
                    stage6.Add(Line($"s6-deephouse{++far}-{plan.Type}-{id}", plan.Footprint.center + f * .8f, 6f, Facing(f)));
                    if (far == 4) break;
                }
            int revivedShot = 0;
            foreach (ParkingLot l in city.ParkingLots.Where(l => l.Revived && l.Planned != null).OrderBy(l => Mix(l.Index, 67)).Take(4))
            {
                TowerRamp ramp = l.Planned.Value;
                stage6.Add(Line($"s6-revived{++revivedShot}-t{TileOf(ramp.Opening)}", ramp.Opening + ramp.Normal * (ramp.LengthMeters * .5f / config.CellSizeMeters), 6f, Facing(ramp.Normal)));
            }
            // 뒤에서 본 집(밋밋한 면에 단 창) — 5단계 집 자리 둘을 반대쪽에서
            foreach (string line in stage5.Take(2))
            {
                string[] parts = line.Split(' ');
                float yaw = float.Parse(parts[4], CultureInfo.InvariantCulture);
                stage6.Add($"s6-back-{parts[0]} {parts[1]} {parts[2]} {parts[3]} {Mathf.Repeat(yaw + 180f, 360f).ToString("0.#", CultureInfo.InvariantCulture)}");
            }
            File.WriteAllLines(Path.Combine(dir, "stage6.txt"), stage6, new UTF8Encoding(false));
            report.AppendLine($"  ✔ stage6.txt {stage6.Count}장(깊은 대지 집 {far} · 살린 주차장 {revivedShot} / {city.ParkingLots.Count(l => l.Revived)})");
            report.AppendLine($"  ✔ stage5.txt {stage5.Count}장");
            report.AppendLine($"  ✔ stage1.txt {stage1.Count}곳(막다른 길 {deadEnds.Count} · 굽은 칸 {bends.Count} · 교차로 {city.Intersections.Count} · 광장 {city.Plazas.Count})");
            return true;
        }
    }
}
