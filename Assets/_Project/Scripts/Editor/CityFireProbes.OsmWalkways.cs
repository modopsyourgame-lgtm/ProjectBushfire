using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 「길 있음」 새 정의 검사(2026-12-19 · 사람 확인 「블록 안 가운데 줄 집은 도로 · 보도로 가는 길이 없는데 옛 검사 『길 없는 건물 0』은 통과」).
    /// 계획서(바닥 사각형)가 아니라 <b>그려지는 모델 · 입구 하나하나</b>에서 보도까지 곧은 보행로를 기하로 잰다(<see cref="CityWalkways"/>) —
    /// 길이 ≤ 1칸(20m) · 다른 대지 · 건물 · 같은 대지의 다른 모델 · 주차장 · 물을 안 지남 · 가운데 줄이 보도에 먼저 닿음(현관이 그 도로를 본다) ·
    /// 보행로 판 끝 변(양 끝)이 보도 · 도로 땅에 닿음.
    ///   ① 전 = 생성기 v6(옛 검사가 통과시킨 것 중 실패 수 · 종류별 · 이유별 · 조각별) — 1단계 「왜 거짓 통과했나」의 숫자.
    ///   ② 후 = 생성기 v7 — 모든 입구 통과(목표 0) · 지운 OSM 건물(조각별) · 그려진 보행로 수.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Walkways (v6 vs v7)")]
        public static void RunOsmWalkways() => Run("OSM 보행로(길 있음 새 정의)", CheckOsmWalkways);

        private static readonly string[] WalkKindNames = { "모델(앞 줄 집 · 상가 …)", "뒷집(대지 1×2의 뒤 칸)", "한 칸 두 채 앞집", "한 칸 두 채 뒷집", "큰 건물 모델 하나", "돌출 건물 입구", "입구 없는 돌출 건물" };
        private static readonly string[] WalkFailNames = { "통과", "보도가 20m 밖", "다른 건물 · 대지에 막힘", "같은 대지의 다른 모델(앞집)에 막힘", "주차장에 막힘", "물", "지도 밖", "보도 없이 차도", "입구 없음", "판 끝이 보도에 안 닿음" };

        private static bool CheckOsmWalkways(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;
            float Surface(float x, float y) => 0f;

            // 모델 바닥 크기 표(시뮬이 현관 위치의 가장 나쁜 경우를 재는 값) = 실제 모델
            foreach (string id in new[] { "shop_lowrise", "shop_midrise", "office_10f", "apartment_slab_20f", "midrise_15f", "warehouse", "factory", "skyscraper_glass", "skyscraper_mixed",
                                          "house_1storey", "wooden_house", "house_2storey", "townhouse_row", "villa_4f" })
            {
                MeshyModel m = MeshyLibrary.Get(id);
                Vector2 table = BuildingTypes.ModelFootprintMeters(id);
                ok &= Expect(report, m != null && Mathf.Abs(m.sizeMeters.x - table.x) < .05f && Mathf.Abs(m.sizeMeters.z - table.y) < .05f,
                             $"모델 바닥 크기 표 {id} = 모델 {(m != null ? $"{m.sizeMeters.x:F2}×{m.sizeMeters.z:F2}" : "없음")}m · 표 {table.x:F2}×{table.y:F2}m");
            }
            foreach (int generator in new[] { 6, CityLayout.LatestGenerator })
            {
                bool latest = generator == CityLayout.LatestGenerator;
                var grid = new FireGrid(config, MapKind.City, generator) { Quiet = true };
                CityLayout city = grid.City;
                grid.Buildings = BuildingFires.Create(grid, config, city.Headquarters ?? Vector2Int.zero, 12345);
                OsmAccessStats accessStats = latest ? OsmAccessStats.Last : null;
                OsmBuildStats build = OsmBuildStats.Last;
                List<WalkwayInfo> all = CityWalkways.Compute(grid, config, Surface);
                report.AppendLine($"  ── 생성기 v{generator}{(latest ? "(후)" : "(전)")} — 건물 {city.Buildings.Count}채 · 그려지는 입구 {all.Count}개 ──");

                // 종류 × 이유 표
                var table = new int[WalkKindNames.Length, WalkFailNames.Length];
                foreach (WalkwayInfo w in all) table[(int)w.Kind, (int)w.Fail]++;
                for (int k = 0; k < WalkKindNames.Length; k++)
                {
                    int total = 0;
                    for (int f = 0; f < WalkFailNames.Length; f++) total += table[k, f];
                    if (total == 0) continue;
                    var parts = new List<string>();
                    for (int f = 0; f < WalkFailNames.Length; f++) if (table[k, f] > 0) parts.Add($"{WalkFailNames[f]} {table[k, f]}");
                    report.AppendLine($"    {WalkKindNames[k]} {total}: {string.Join(" · ", parts)}");
                }
                int failing = all.Count(w => !w.Ok);
                var failingBuildings = new HashSet<int>(all.Where(w => !w.Ok).Select(w => w.Building));
                int oldPassFailing = all.Count(w => !w.Ok && w.OldCheckPass);
                int oldPassBuildings = failingBuildings.Count(id => all.Any(w => w.Building == id && w.OldCheckPass));
                report.AppendLine($"    보행로 없는 입구 {failing}/{all.Count} · 그런 건물 {failingBuildings.Count}채 — 그중 옛 검사(정면 사각형 바로 앞 칸이 도로)를 통과한 건물 {oldPassBuildings}채 · 입구 {oldPassFailing}");
                // 조각별
                var perTile = new int[4];
                var perTileBuildings = new int[4];
                foreach (int id in failingBuildings)
                {
                    Vector2Int c = Vector2Int.FloorToInt(city.Buildings[id].Footprint.center);
                    int t = TileIndexOf(build, c);
                    if (t >= 0) perTileBuildings[t]++;
                }
                foreach (WalkwayInfo w in all.Where(w => !w.Ok))
                {
                    int t = TileIndexOf(build, Vector2Int.FloorToInt(w.Door));
                    if (t >= 0) perTile[t]++;
                }
                report.AppendLine("    조각별 보행로 없는 건물 · 입구 — " + string.Join(" · ", Enumerable.Range(0, 4).Select(t => $"{OsmTileNames[t]} {perTileBuildings[t]}채 · {perTile[t]}")));
                // 길이 분포(통과)
                var lengths = all.Where(w => w.Ok).Select(w => w.LengthMeters).OrderBy(v => v).ToList();
                if (lengths.Count > 0)
                    report.AppendLine($"    통과한 보행로 길이 — 중앙 {lengths[lengths.Count / 2]:F1}m · 90% {lengths[(int)(lengths.Count * .9f)]:F1}m · 가장 긴 {lengths[lengths.Count - 1]:F1}m");
                // (v8) 문 자리 — 기록된 문에서 난 보행로 · 가운데로 물러난 것 · 실패한 것의 자리
                int offDoor = all.Count(w => w.Ok && w.OffDoor);
                if (BuildingBoxes.UsesDoorTable(city))
                {
                    report.AppendLine($"    모델 문 자리(기록표) — 문에서 난 보행로 {all.Count(w => w.Ok && !w.OffDoor && w.Kind != WalkKind.ExtrudedDoor)} · 문 자리에서 못 내 정면 가운데로 물러난 것 {offDoor}");
                    foreach (WalkwayInfo w in all.Where(w => w.Ok && w.OffDoor).Take(12))
                        report.AppendLine($"      가운데로 물러남: 건물 {w.Building} {city.Buildings[w.Building].Type} {city.Buildings[w.Building].ModelId} 현관 ({w.Door.x:F1},{w.Door.y:F1})");
                    foreach (WalkwayInfo w in all.Where(w => !w.Ok).Take(12))
                        report.AppendLine($"      실패: 건물 {w.Building} {city.Buildings[w.Building].Type} {city.Buildings[w.Building].ModelId} {WalkKindNames[(int)w.Kind]} 현관 ({w.Door.x:F1},{w.Door.y:F1}) → {WalkFailNames[(int)w.Fail]}(막힘 없으면 보도까지 {w.FreeMeters:F0}m)");
                }
                // 예시(캡처 자리) — 뒷집 · 한 칸 두 채 뒷집 실패 중 앞 다섯
                foreach (WalkwayInfo w in all.Where(w => !w.Ok && (w.Kind == WalkKind.BackHouse || w.Kind == WalkKind.SlotBack)).Take(5))
                    report.AppendLine($"      예: 건물 {w.Building} {WalkKindNames[(int)w.Kind]} 현관 ({w.Door.x:F1},{w.Door.y:F1}) → {WalkFailNames[(int)w.Fail]}(막힘 없으면 보도까지 {w.FreeMeters:F0}m)");

                if (!latest) continue;

                // ── 후: 모두 통과 · 보행로 끝 변이 보도에 닿음 · 지운 수 ──
                ok &= Expect(report, failing == 0, $"v{generator} 보행로 없는 입구 {failing}(목표 0) — 그려지는 모든 모델 · 입구가 보도까지 곧은 보행로(≤ {cell:F0}m · 막힘 없음)");
                RoadField field = RoadGeometry.FieldOf(city, cell);
                int endOff = 0;
                foreach (WalkwayInfo w in all.Where(w => w.Ok))
                {
                    Vector2 t = new(-w.Normal.y, w.Normal.x);
                    Vector2 end = w.Door + w.Normal * ((w.LengthMeters + .1f) / cell);   // 보행로는 문에서 5cm 띄워 재기 시작한다(+ 끝에서 5cm)
                    foreach (float lat in new[] { -w.HalfWidthMeters, 0f, w.HalfWidthMeters })
                        if (!RoadGeometry.OnRoadLand(field, end + t * (lat / cell))) { endOff++; break; }
                }
                ok &= Expect(report, endOff == 0, $"보행로 판의 끝 변(양 끝 · 가운데)이 보도 · 도로 땅에 닿는다 — 안 닿는 것 {endOff}");
                int noDoor = all.Count(w => w.Kind == WalkKind.NoDoor);
                ok &= Expect(report, noDoor == 0, $"입구가 하나도 없는 돌출 건물 {noDoor}(목표 0)");
                var buildingsWithDoor = new HashSet<int>(all.Select(w => w.Building));
                int towers = city.Buildings.Count(p => p.Type == BuildingType.ParkingTower);
                int missing = city.Buildings.Count - towers - buildingsWithDoor.Count;
                ok &= Expect(report, missing == 0, $"입구(보행로)가 그려지지 않은 건물 {missing}(타워 {towers}채는 차 입구 · 진입로로 따로 본다)");
                if (accessStats != null && build != null)
                {
                    for (int t = 0; t < accessStats.Tile.Length && t < 4; t++)
                    {
                        var a = accessStats.Tile[t];
                        report.AppendLine($"    {OsmTileNames[t]}: 보행로 못 내 지운 OSM 건물 {a.Removed}(큰 건물 {a.RemovedBig} · 옮긴 건물 {a.RemovedMoved}) · 한 칸 두 채 뒷집 안 지음 {a.SharedSkipped} · " +
                                          $"(모델 건물 이유: 보도가 멂 {a.FailFar} · 막힘 {a.FailBlocked} · 보도 없이 차도 {a.FailNoSidewalk} · 도로 없음 {a.FailNoRoad}) · 주차 타워 OSM {a.TowersOsm}(차 입구 못 내 보통 건물로 {a.TowersReverted}) · 평지 주차장에서 {a.TowersFromLots}(넓이 되는 것 {a.TowerCandidates} · 진입로 못 냄 {a.TowerNoRamp})");
                    }
                    report.AppendLine($"    채우기 — 보행로를 못 내 그 자리에 안 놓은 대지 {accessStats.FillRejected}");
                }
                CityWalkways.Drawn(grid, config, Surface);
                int drawn = CityWalkways.Drawn(grid, config, Surface).Count;
                int expectDrawn = all.Count(w => w.Ok && !w.Shutter);
                ok &= Expect(report, drawn == expectDrawn, $"그릴 보행로 {drawn} = 통과한 유리문 · 모델 입구 {expectDrawn}(셔터문은 진입판이 보행로)");
            }
            return ok;
        }

        private static int TileIndexOf(OsmBuildStats build, Vector2Int c)
        {
            if (build == null) return -1;
            for (int t = 0; t < build.Tile.Length; t++)
            {
                OsmTileStats s = build.Tile[t];
                if (c.x >= s.Origin.x && c.y >= s.Origin.y && c.x < s.Origin.x + s.Size && c.y < s.Origin.y + s.Size) return t;
            }
            return -1;
        }
    }
}
