using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 돌출 건물 입구 · 주차장 출입구(2026-12-19 · 사람 지시) — 돌출 건물마다 입구가 하나 이상, 입구 앞 3m가 막히지 않았다, 꼭짓점 유한.
    /// (주차장 출입구 검사는 2단계에서 이 파일에 이어 붙는다.)
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Entrances (building doors · parking ramps)")]
        public static void RunOsmEntrances() => Run("OSM 입구 · 출입구", CheckOsmEntrances);

        private static bool CheckOsmEntrances(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            using var session = new GameSession(config, catalog, 12345, cityFires: true);
            session.Grid.Quiet = true;
            CityLayout city = session.City;
            BuildingFires fires = session.Buildings;
            ok &= Expect(report, city != null && city.GeneratorVersion == CityLayout.LatestGenerator, $"새 게임 = 생성기 v{city?.GeneratorVersion}");
            if (city == null) return false;
            float Surface(float x, float y) => 0f;

            // ── 1단계: 돌출 건물 입구 ──
            var ids = fires.All.Where(b => BuildingBoxes.BigDecision(b, city, config, Surface, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude).Select(b => b.Id).ToList();
            var meshes = new ExtrudedBuildings();
            var before = new ExtrudedBuildings();
            meshes.Build(fires, city, config, palette, Surface, ids);
            int[] occ = CityEntrances.Occupancy(city, fires);
            int shutters = 0, glass = 0, longWall = 0, noRoad = 0, blocked = 0, apronBlocked = 0, apronCount = 0, tooLowDoors = 0;
            float roadMax = 0f;
            var styleDoors = new int[4];
            var styleBuildings = new int[4];
            var noDoor = new List<string>();
            foreach (int id in ids)
            {
                Building b = fires.All[id];
                BuildingPlan plan = city.Buildings[id];
                styleBuildings[(int)plan.Style]++;
                IReadOnlyList<BuildingDoor> doors = meshes.DoorsOf(id);
                if (doors.Count == 0) { if (noDoor.Count < 8) noDoor.Add($"#{id}({plan.Style})"); continue; }
                var pieces = ExtrudeGeometry.Pieces(plan, b, out _).Select(p => p.Piece).ToList();
                foreach (BuildingDoor d in doors)
                {
                    styleDoors[(int)plan.Style]++;
                    if (d.Shutter) shutters++; else glass++;
                    if (d.Shutter != (plan.Style == ExtrudeStyle.Industrial)) blocked++;
                    if (d.WallMeters > config.ExtrudeLongWallMeters) longWall++;
                    if (d.RoadMeters >= CityEntrances.NoRoad) noRoad++; else roadMax = Mathf.Max(roadMax, d.RoadMeters);
                    float half = (d.Shutter ? config.ExtrudeShutterWidthMeters : config.ExtrudeDoorWidthMeters) * .5f;
                    // 더 촘촘히 다시 본다(0.25m × 폭 0.5m 간격) — 문 앞 3m
                    bool bad = false;
                    for (float s = .25f; s <= CityEntrances.FrontMeters + 1e-3f && !bad; s += .25f)
                        for (float lat = -half; lat <= half + 1e-3f && !bad; lat += .5f)
                            if (CityEntrances.Blocked(city, occ, id, pieces, d.Center + (d.Normal * s + d.Tangent * lat) / cell)) bad = true;
                    if (bad) blocked++;
                    if (d.Shutter)
                    {
                        apronCount++;
                        if (d.ApronMeters < 1f) apronBlocked++;
                    }
                }
            }
            report.AppendLine($"    돌출 건물 {ids.Count}채(상업 {styleBuildings[0]} · 아파트 {styleBuildings[1]} · 공업 {styleBuildings[2]} · 초고층 {styleBuildings[3]}) — 입구 {meshes.DoorCount}개 " +
                              $"(유리문 {glass} · 셔터문 {shutters}) · 입구 있는 건물 {meshes.DoorBuildings} · 긴 벽({config.ExtrudeLongWallMeters:F0}m 넘는) 입구 {longWall} · 차도까지 가장 먼 입구 {roadMax:F0}m · 차도 못 찾은 입구 {noRoad}");
            report.AppendLine($"    입구 수 — 상업 {styleDoors[0]} · 아파트 {styleDoors[1]} · 공업 {styleDoors[2]} · 초고층 {styleDoors[3]} · 셔터 진입판 {apronCount}개(1m 미만 {apronBlocked})");
            ok &= Expect(report, ids.Count > 0 && meshes.NoDoorIds.Count == 0, $"입구 1개 이상 — 돌출 건물 {ids.Count - meshes.NoDoorIds.Count}/{ids.Count} {(noDoor.Count > 0 ? "못 단 건물 " + string.Join(" ", noDoor) : "")}");
            ok &= Expect(report, blocked == 0, $"입구 앞 3m 안이 막힌 것(다른 건물 · 주차장 · 이 건물 안쪽 · 지도 밖) · 문 종류가 건물 종류와 다른 것 = {blocked}");
            ok &= Expect(report, meshes.NonFiniteVertices == 0 && meshes.Count == ids.Count, $"돌출 메시 꼭짓점 유한 {meshes.NonFiniteVertices == 0} · 삼각형 {meshes.Triangles}");
            meshes.Release();
            before.Release();
            return ok;
        }
    }
}
