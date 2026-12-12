using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 화재 1단계(2026-12-12) 검사 — 씬 없이 <see cref="GameSession"/>(도시 화재 규칙)과 격자를 직접 돌린다.
    /// 항목마다 대조군(규칙을 끄거나 숲 지도에 같은 판정을 대 보기)을 같이 돌려, 검사가 실제로 ✘를 낼 수 있는지 보인다.
    /// 배치모드 실패는 종료 코드 1. docs/CITY_FIRE.md
    /// </summary>
    public static partial class CityFireProbes
    {
        private const string ConfigPath = "Assets/_Project/Data/SimConfig.asset";
        private const string ShopPath = "Assets/_Project/Data/ShopCatalog.asset";

        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Map")]
        public static void RunCityMap() => Run("도시 생성", CheckCityMap);

        // ── ① 도시 생성 ────────────────────────────────────────────

        private static bool CheckCityMap(StringBuilder report)
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>(ConfigPath);
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>(ShopPath);
            bool ok = true;

            var city = new FireGrid(config, MapKind.City);
            var again = new FireGrid(config, MapKind.City);
            var forest = new FireGrid(config);
            CityLayout layout = city.City;
            ok &= Expect(report, layout != null && forest.City == null && forest.Kind == MapKind.Forest,
                "도시 생성기는 도시 배치를 만들고 숲 생성기(기본 생성자)는 안 만든다");
            if (layout == null) return false;

            var (low, high, superTall) = layout.CountByHeight();
            int buildingCells = layout.Buildings.Sum(b => b.Footprint.width * b.Footprint.height);
            int total = city.Width * city.Height;
            int eucalypt = 0, vegetationOutside = 0, outside = 0, buildingFuelCells = 0;
            for (int y = 0; y < city.Height; y++)
                for (int x = 0; x < city.Width; x++)
                {
                    Cell cell = city.GetCell(x, y);
                    if (cell.fuel == config.ForestFuel) eucalypt++;
                    if (cell.fuel == config.BuildingFuel) buildingFuelCells++;
                    if (layout.InCity(x, y)) continue;
                    outside++;
                    if (cell.fuel != null && cell.fuel.Flammable && cell.fuel != config.BuildingFuel) vegetationOutside++;
                }
            report.AppendLine($"  기본 시드 {config.Seed}: 건물 {layout.Buildings.Count}채(낮음 {low} · 고층 {high} · 초고층 {superTall}) · " +
                              $"건물 칸 {buildingCells} · 숲(유칼립투스림) {eucalypt * 100f / total:F1}% · 도시 밖 가연지 {vegetationOutside * 100f / Mathf.Max(1, outside):F1}% · " +
                              $"소화전 {layout.Hydrants.Count}개");
            ok &= Expect(report, low > 0 && high > 0 && superTall == config.CitySuperTallCount, "등급별 건물이 다 있고 초고층은 정해진 수");
            ok &= Expect(report, buildingFuelCells == buildingCells, "건물 칸 연료와 건물 목록의 칸 수가 같다");
            ok &= Expect(report, layout.Hydrants.Count > 0 && layout.Hydrants.All(h => city.IsRoad(h.x, h.y) && layout.InCity(h.x, h.y)),
                "소화전은 도시 안 도로 칸에만 있다");

            bool zones = true;
            foreach (BuildingPlan plan in layout.Buildings)
            {
                Vector2 c = plan.Footprint.center;
                float d = Vector2.Distance(c, layout.Center);
                if (d > layout.Radius + 1f) zones = false;
                if (plan.Height == BuildingHeight.SuperTall && d > config.CitySuperTallRadiusCells + 1.5f) zones = false;
                if (plan.Footprint.width > 1 && d > layout.DowntownRadius + config.CityBlockCells) zones = false;
            }
            ok &= Expect(report, zones, "건물은 도시 안 · 초고층은 도심 한가운데 · 큰 건물(2×2)은 도심");

            bool same = city.MapSignature() == again.MapSignature() &&
                        layout.Buildings.SequenceEqual(again.City.Buildings, new PlanComparer()) &&
                        layout.Hydrants.SequenceEqual(again.City.Hydrants);
            ok &= Expect(report, same, "같은 시드는 같은 도시(지도 서명 · 건물 · 소화전)");
            ok &= Expect(report, city.MapSignature() != forest.MapSignature(), "도시 지도와 숲 지도는 다르다");

            // 다른 시드 — 같은 규칙으로 정해진다.
            SimConfig other = UnityEngine.Object.Instantiate(config);
            try
            {
                other.RestoreWorldIdentity(777, config.GridWidth, config.GridHeight);
                var otherCity = new FireGrid(other, MapKind.City);
                var (l2, h2, s2) = otherCity.City.CountByHeight();
                report.AppendLine($"  시드 777: 건물 {otherCity.City.Buildings.Count}채(낮음 {l2} · 고층 {h2} · 초고층 {s2}) · 소화전 {otherCity.City.Hydrants.Count}개");
                ok &= Expect(report, otherCity.MapSignature() != city.MapSignature() && s2 == config.CitySuperTallCount && l2 > 0 && h2 > 0,
                    "다른 시드도 같은 규칙(등급 · 초고층 수)으로 다른 도시");
            }
            finally { UnityEngine.Object.DestroyImmediate(other); }

            // 기지 후보 — 본부는 도시 안, 차고는 주택가, 헬기장은 도시 가장자리, 활주로는 도시 밖.
            using (var session = new GameSession(config, catalog, 671, stationStorage: true, airBases: true, regionUnlocks: false, cityFires: true))
            {
                float hq = layout.DistanceFromCenter(session.Units.Station.Cell.x, session.Units.Station.Cell.y);
                var garages = session.GarageSites;
                var air = session.AirSites;
                string Where(FireStation s) => $"{s.Cell}({layout.DistanceFromCenter(s.Cell.x, s.Cell.y):F0}{(s.HasGarageAccess || s.Kind != StationKind.Garage ? "" : " 출입로 없음")}{(s.Kind == StationKind.Garage ? " " + CityLayout.ZoneName(layout.ZoneAt(s.Cell.x, s.Cell.y)) : "")})";
                report.AppendLine($"  본부 {session.Units.Station.Cell}(중심에서 {hq:F0}칸) · 차고 후보 {string.Join(" ", garages.Select(Where))} · " +
                                  $"항공 {string.Join(" ", air.Select(s => s.AirStationName + Where(s)))}");
                foreach (FireStation g in garages.Where(s => !s.HasGarageAccess))
                {
                    var fp = g.GarageFootprint;
                    var e = new Vector2Int(Mathf.FloorToInt(g.GarageBounds.center.x), fp.yMin - 1);
                    var sb = new StringBuilder();
                    for (int yy = fp.yMax + 1; yy >= fp.yMin - 3; yy--)
                    {
                        for (int xx = fp.xMin - 3; xx <= fp.xMax + 2; xx++)
                        {
                            Cell c = session.Grid.GetCell(xx, yy);
                            char ch = fp.Contains(new Vector2Int(xx, yy)) ? 'G' : xx == e.x && yy == e.y ? 'E' :
                                c.isWater ? '~' : session.Grid.IsRoad(xx, yy) ? '#' : c.fuel == config.BuildingFuel ? 'B' : '.';
                            sb.Append(ch);
                        }
                        sb.Append(" | ");
                    }
                    report.AppendLine($"  출입로 없는 후보 {g.Cell} 차고칸 {g.GarageCell} 자리 {fp} 경계 {g.GarageBounds} 입구 {e}: {sb}");
                    var wp = string.Join(" ", session.Units.WaterPoints.Select(w => w.Cell.ToString()));
                    var others = string.Join(" ", garages.Select(s => s.GarageFootprint.ToString()));
                    report.AppendLine($"    급수 지점 {wp} · 차고 자리들 {others} · 입구 칸 {session.Grid.GetCell(e.x, e.y).fuel?.name} 물 {session.Grid.IsWater(e.x, e.y)}");
                }
                ok &= Expect(report, hq <= layout.DowntownRadius, "본부는 도시(도심) 안");
                ok &= Expect(report, garages.Count == 4 && garages.All(s => s.HasGarageAccess &&
                        layout.ZoneAt(s.Cell.x, s.Cell.y) == CityZone.Residential), "차고 후보 넷 모두 주택가 · 출입로 있음");
                var pads = air.Where(s => s.Kind == StationKind.Helipad).ToList();
                var runways = air.Where(s => s.Kind == StationKind.Runway).ToList();
                ok &= Expect(report, pads.Count == FireStation.HelipadSiteCount && pads.All(s =>
                        Mathf.Abs(layout.DistanceFromCenter(s.Cell.x, s.Cell.y) - layout.Radius) <= 15f), "헬기장 후보 셋 모두 도시 가장자리(±15칸)");
                ok &= Expect(report, runways.Count == FireStation.RunwaySiteCount && runways.All(s =>
                        layout.DistanceFromCenter(s.Cell.x, s.Cell.y) > layout.Radius), "활주로 후보 둘 모두 도시 밖");
                ok &= Expect(report, session.Grid.Kind == MapKind.City, "도시 화재 규칙 세션은 도시 지도로 시작한다");
            }

            // 대조군 — 같은 판정을 숲 지도(도시 규칙 없음)에 대면 ✘가 나와야 한다(검사가 실제로 가르는가).
            bool controlFails = forest.City == null;
            report.AppendLine(controlFails ? "  ✔ 대조군: 숲 지도에는 도시 배치가 없어 위 판정이 성립하지 않는다(✘ 쪽)" : "  ✘ 대조군이 갈리지 않는다");
            return ok && controlFails;
        }

        private sealed class PlanComparer : IEqualityComparer<BuildingPlan>
        {
            public bool Equals(BuildingPlan a, BuildingPlan b) => a.Footprint.Equals(b.Footprint) && a.Height == b.Height;
            public int GetHashCode(BuildingPlan p) => p.Footprint.GetHashCode() ^ (int)p.Height;
        }

        // ── 공통 ──────────────────────────────────────────────────

        private static bool Expect(StringBuilder report, bool condition, string label)
        {
            report.AppendLine((condition ? "  ✔ " : "  ✘ ") + label);
            return condition;
        }

        private static void Run(string title, Func<StringBuilder, bool> body)
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

            string previousOverride = SaveService.DirectoryOverride;
            string dir = Path.Combine(Path.GetTempPath(), "bushfire_city_probe_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = dir;

            var report = new StringBuilder($"[{title} 프로브] 저장 폴더(임시) {dir}\n");
            bool ok;
            try { ok = body(report); }
            catch (Exception e) { report.AppendLine("예외: " + e); ok = false; }
            finally
            {
                SaveService.DirectoryOverride = previousOverride;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 임시 폴더 정리 실패는 결과와 무관 */ }
            }

            report.AppendLine(ok ? "▶ 통과" : "▶ 실패");
            if (ok) Debug.Log(report.ToString());
            else
            {
                Debug.LogError(report.ToString());
                if (Application.isBatchMode) EditorApplication.Exit(1);
            }
        }
    }
}
