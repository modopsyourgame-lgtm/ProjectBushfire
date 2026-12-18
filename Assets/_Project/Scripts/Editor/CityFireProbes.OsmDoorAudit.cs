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
    /// 돌출 건물 입구 전수 감사(2026-12-19 2차 · 사람 지시 5단계) — 입구마다 「안 보이는 이유」를 하나 골라 센다(앞에 쓴 것이 먼저):
    ///   ① 묻힘 — 문 앞 0.3m가 다른 건물 · 이 건물 안이거나, 문 바닥이 앞 땅의 그린 높이(보도 0.16m · 풀)보다 낮다
    ///   ② 겹쳐 깜빡임 — 문 · 문틀 · 차양 면이 벽에서 1cm 안(같은 평면)
    ///   ③ 도로 반대쪽 — 문에서 보도까지 곧은 보행로가 없다(<see cref="CityWalkways"/>와 같은 판정)
    ///   ④ 앞 3m 가림 — 문 앞 3m · 문 폭 안에 다른 건물 · 나무(가로수 · 뒷마당 나무 · 수관 반지름 2.5m)
    ///   ⑤ 임포스터 거리에서 사라짐 — 돌출 건물은 임포스터(구운 판)로 바뀌지 않는다(메시가 늘 그대로) — 구조적으로 0
    ///   ⑥ 그 밖 — 문 높이가 벽보다 높다 등
    /// 전 = 생성기 v6(이 작업 전 빌드와 같은 입구 · 같은 그리기 높이) · 후 = 생성기 v7. 후는 전부 0이어야 한다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe OSM Door Audit (why entrances are hidden)")]
        public static void RunOsmDoorAudit() => Run("OSM 돌출 건물 입구 감사", CheckOsmDoorAudit);

        private static readonly string[] DoorCauseNames = { "묻힘", "겹쳐 깜빡임", "도로 반대쪽(보도까지 길 없음)", "앞 3m 가림(건물 · 나무)", "임포스터 거리에서 사라짐", "그 밖" };

        private static bool CheckOsmDoorAudit(StringBuilder report)
        {
            var (config, _) = Assets();
            bool ok = true;
            float cell = config.CellSizeMeters;
            var palette = AssetDatabase.LoadAssetAtPath<FirePalette>("Assets/_Project/Data/FirePalette.asset");
            float Surface(float x, float y) => 0f;
            var rows = new Dictionary<int, int[]>();
            var totals = new Dictionary<int, (int Doors, int Buildings, int Visible)>();
            var examples = new Dictionary<int, List<string>>();
            foreach (int generator in new[] { 6, CityLayout.LatestGenerator })
            {
                var grid = new FireGrid(config, MapKind.City, generator) { Quiet = true };
                CityLayout city = grid.City;
                grid.Buildings = BuildingFires.Create(grid, config, city.Headquarters ?? Vector2Int.zero, 12345);
                BuildingFires fires = grid.Buildings;
                var ids = fires.All.Where(b => BuildingBoxes.BigDecision(b, city, config, Surface, out _, out _, out _, out _) == BuildingBoxes.BigLook.Extrude && city.Buildings[b.Id].Type != BuildingType.ParkingTower)
                                   .Select(b => b.Id).ToList();
                var meshes = new ExtrudedBuildings();
                meshes.Build(fires, city, config, palette, Surface, ids);
                var streets = new CityStreets();
                streets.Ensure(grid, config, palette, 1f, Surface);
                RoadField field = CityStreets.SharedField(city, cell);
                List<WalkwayInfo> walks = CityWalkways.Compute(grid, config, Surface).Where(w => w.Kind == WalkKind.ExtrudedDoor).ToList();
                var trees = streets.TreePositions.Select(p => new Vector2(p.x / cell, p.z / cell)).ToList();
                int[] occ = CityEntrances.Occupancy(city, fires);
                var counts = new int[DoorCauseNames.Length];
                int doors = 0, visible = 0;
                var ex = new List<string>();
                foreach (int id in ids)
                {
                    BuildingPlan plan = city.Buildings[id];
                    var pieces = ExtrudeGeometry.Pieces(plan, fires.All[id], out _).Select(p => p.Piece).ToList();
                    foreach (BuildingDoor d in meshes.DoorsOf(id))
                    {
                        doors++;
                        float half = (d.Shutter ? config.ExtrudeShutterWidthMeters : config.ExtrudeDoorWidthMeters) * .5f;
                        int cause = -1;
                        // ① 묻힘
                        Vector2 front = d.Center + d.Normal * (.3f / cell);
                        bool inside = CityEntrances.Blocked(city, occ, id, pieces, front) && occ[Mathf.FloorToInt(front.y) * city.Width + Mathf.FloorToInt(front.x)] >= 0;
                        // 문 앞에 그린 땅의 위 끝(m · 땅 위) — 보도 0.16 · 보행로 · 차도 · 셔터 진입판 0.19 · 풀이 나는 땅은 풀잎 끝(0.34m 넘는다) · 그 밖 0
                        float groundTop = RoadGeometry.OnSidewalk(field, front) ? CityStreets.CurbHeight - .02f
                                        : CityWalkways.OnAny(city, front, cell, 0f) ? CityStreets.WalkwayLift
                                        : RoadGeometry.OnRoadLand(field, front) ? CityStreets.AsphaltLift
                                        : d.Shutter ? ExtrudedBuildings.ApronLift
                                        : GrassField.GrowsAt(grid, field, front, cell) ? GrassField.ShortestBladeMeters : 0f;
                        if (inside || groundTop > ExtrudedBuildings.DoorBaseLift(city, field, d, cell) + .01f) cause = 0;
                        // ② 겹쳐 깜빡임 — 면 띄움이 1cm 아래
                        else if (ExtrudedBuildings.DoorFaceOffsetMeters < .01f) cause = 1;
                        // ③ 도로 반대쪽 — 보행로
                        else
                        {
                            WalkwayInfo w = walks.FirstOrDefault(x => x.Building == id && (x.Door - d.Center).sqrMagnitude < 1e-4f);
                            if (w == null || !w.Ok) cause = 2;
                            else
                            {
                                // ④ 앞 3m — 건물 · 나무(수관이 문 폭 띠에 걸림)
                                bool hidden = false;
                                for (float s = .25f; s <= CityEntrances.FrontMeters + 1e-3f && !hidden; s += .25f)
                                    for (float lat = -half; lat <= half + 1e-3f && !hidden; lat += .5f)
                                        if (CityEntrances.Blocked(city, occ, id, pieces, d.Center + (d.Normal * s + d.Tangent * lat) / cell)) hidden = true;
                                foreach (Vector2 t in trees)
                                {
                                    if (hidden) break;
                                    Vector2 rel = (t - d.Center) * cell;
                                    float along = Vector2.Dot(rel, d.Normal), across = Vector2.Dot(rel, d.Tangent);
                                    if (along > 0f && along < CityEntrances.FrontMeters + TreeCrownMeters && Mathf.Abs(across) < half + TreeCrownMeters) hidden = true;
                                }
                                if (hidden) cause = 3;
                                // ⑥ 그 밖 — 벽이 낮아 문이 사람 키(1.8m)보다 낮게 줄어든다(그리기는 문 높이를 벽 − 0.2m로 자른다)
                                else if (meshes.HeightOf(id) - ExtrudedBuildings.DoorBaseLift(city, field, d, cell) - .2f < 1.8f) cause = 5;
                            }
                        }
                        if (cause >= 0)
                        {
                            counts[cause]++;
                            if (ex.Count < 10) ex.Add($"#{id} ({d.Center.x:F1},{d.Center.y:F1}) {DoorCauseNames[cause]} · 건물 높이 {meshes.HeightOf(id):F1}m");
                        }
                        else visible++;
                    }
                }
                rows[generator] = counts;
                totals[generator] = (doors, ids.Count, visible);
                examples[generator] = ex;
                meshes.Release();
                streets.Release();
            }
            int after = CityLayout.LatestGenerator;
            report.AppendLine($"    {"이유",-30} {"전 v6",8} {"후 v" + after,8}");
            for (int k = 0; k < DoorCauseNames.Length; k++) report.AppendLine($"    {DoorCauseNames[k],-30} {rows[6][k],8} {rows[after][k],8}");
            report.AppendLine($"    {"보이는 입구 / 전체",-30} {totals[6].Visible + "/" + totals[6].Doors,8} {totals[after].Visible + "/" + totals[after].Doors,8}  (돌출 건물 {totals[6].Buildings} → {totals[after].Buildings}채)");
            foreach (string e in examples[6]) report.AppendLine("    · 전 " + e);
            foreach (string e in examples[after]) report.AppendLine("    · 후 " + e);
            ok &= Expect(report, totals[after].Doors > 0 && totals[after].Visible == totals[after].Doors, $"v{after} 입구 전부 도로 쪽 · 가림 0 — 안 보이는 입구 {totals[after].Doors - totals[after].Visible}/{totals[after].Doors}");
            return ok;
        }

        /// <summary>도시 나무 수관 반지름(m · 가로수 8m 높이 모델의 수관 — 앞 3m 가림 판정에 더한다).</summary>
        private const float TreeCrownMeters = 2.5f;
    }
}
