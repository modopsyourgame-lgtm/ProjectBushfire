using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 「도로에서 물이 닿나」 전수 검사(2026-12-20 · 생성기 v8에서 단독주택 보행로를 40m까지 늘리자 `Probe Truck Park`의 무작위 한 채가 걸렸다 —
    /// 도로에서 2칸 떨어진 집에 연석 쪽 정차 자리가 하나도 없어 소방차 4대가 같은 점(옛 방식 칸 점)에 겹쳐 섰다).
    /// 불이 날 수 있는 건물마다, 게임이 쓰는 두 규칙으로 잰다:
    ///   · 옛 방식 한 점(<see cref="FireGrid.TryVehicleStandCell"/>) — 소방차 한 대가 스스로 불을 쫓을 때의 마지막 안전판.
    ///   · 정차 자리(<see cref="ParkSpotPlanner.Candidates"/> · 정차 간격을 지킨 서로 다른 자리 수) — 여러 대가 겹치지 않고 서는 자리.
    ///     연석 쪽 점에서 안 닿는 건물은 길 가운데 줄 · 교차로의 닿는 점도 후보가 된다(2026-12-20 수정 — 그 전에는 v7 37채 · v8 34채가 자리 0이었다).
    /// 통과 조건: 최신 생성기에서 「물이 아예 안 닿는 건물 0」 · 「정차 자리 0인 건물 0」(겹쳐 서는 원인). 앞 생성기(v7) 수는 비교용으로 찍는다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Water Reach (v7 vs latest)")]
        public static void RunOsmWaterReach() => Run("OSM 도로에서 물 닿음(전수)", CheckOsmWaterReach);

        private static bool CheckOsmWaterReach(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            foreach (int generator in new[] { 7, CityLayout.LatestGenerator }.Distinct())
            {
                bool latest = generator == CityLayout.LatestGenerator;
                var grid = new FireGrid(config, MapKind.City, generator) { Quiet = true };
                CityLayout city = grid.City;
                grid.Buildings = BuildingFires.Create(grid, config, city.Headquarters ?? Vector2Int.zero, 12345);
                OsmBuildStats build = OsmBuildStats.Last;
                float range = grid.SprayRangeCells(config);
                float spacing = config.CityTruckParkSpacingCells;
                int total = 0, none = 0, onlyOld = 0, few = 0;
                var perTileNone = new int[4];
                var perTileOnlyOld = new int[4];
                var noneList = new List<string>();
                var onlyOldList = new List<string>();
                var slots = new int[5];   // 서로 다른 연석 자리 0 · 1 · 2 · 3 · 4 이상
                foreach (Building b in grid.Buildings.All)
                {
                    if (!b.CanIgnite) continue;
                    total++;
                    bool old = grid.TryVehicleStandCell(b.Footprint, false, range, b.Center, out _, out bool oldInRange, b, config.CityCurbInsetCells) && oldInRange;
                    List<ParkSpotPlanner.Candidate> cands = ParkSpotPlanner.Candidates(grid, config, b, b.Footprint.center, 0f, range);
                    var inRange = cands.Where(c => c.InRange).ToList();
                    var taken = new List<Vector2>();
                    while (taken.Count < 4 && ParkSpotPlanner.TryPick(inRange, taken, b.Center, spacing, true, out ParkSpotPlanner.Candidate pick)) taken.Add(pick.Point);
                    slots[taken.Count]++;
                    int tile = TileIndexOf(build, Vector2Int.FloorToInt(b.Footprint.center));
                    string name = $"#{b.Id} {city.Buildings[b.Id].Type} ({b.Footprint.x},{b.Footprint.y})";
                    if (taken.Count == 0 && !old)
                    {
                        none++;
                        if (tile >= 0) perTileNone[tile]++;
                        if (noneList.Count < 12) noneList.Add(name);
                    }
                    else if (taken.Count == 0)
                    {
                        onlyOld++;
                        if (tile >= 0) perTileOnlyOld[tile]++;
                        if (onlyOldList.Count < 12) onlyOldList.Add(name);
                    }
                    else if (taken.Count < 4) few++;
                }
                report.AppendLine($"  ── 생성기 v{generator}{(latest ? "(최신)" : "(비교)")} — 불이 날 수 있는 건물 {total}채 · 사거리 {range * config.CellSizeMeters:F0}m · 정차 간격 {spacing * config.CellSizeMeters:F0}m ──");
                report.AppendLine($"    서로 다른 정차 자리 수(물이 닿는 자리 · 4대까지) — 0곳 {slots[0]} · 1곳 {slots[1]} · 2곳 {slots[2]} · 3곳 {slots[3]} · 4곳 이상 {slots[4]}");
                report.AppendLine($"    물이 아예 안 닿는 건물 {none}채(조각별 {string.Join(" · ", perTileNone)}){(noneList.Count > 0 ? " — " + string.Join(" · ", noneList) : "")}");
                report.AppendLine($"    정차 자리 후보는 없고 옛 방식 한 점만 닿는 건물 {onlyOld}채(조각별 {string.Join(" · ", perTileOnlyOld)}){(onlyOldList.Count > 0 ? " — " + string.Join(" · ", onlyOldList) : "")}");
                report.AppendLine($"    닿는 정차 자리 1~3곳뿐인 건물 {few}채(4대를 보내면 나머지는 닿지 않는 가장 가까운 자리에 선다)");
                if (latest)
                {
                    ok &= Expect(report, none == 0, $"v{generator}: 도로에서 물이 아예 안 닿는 건물 {none}채(목표 0)");
                    ok &= Expect(report, onlyOld == 0, $"v{generator}: 정차 자리 후보가 하나도 없는 건물 {onlyOld}채(목표 0 — 여러 대가 같은 점에 겹쳐 서는 원인)");
                }
            }
            return ok;
        }
    }
}
