using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    /// <summary>도시 화재 후속(2026-12-14) 검사 — ② 물 공급원 표시. 씬 없이 돈다(표시 규칙은 그리기와 떨어진 계산).</summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe Water Source Marks")]
        public static void RunWaterSourceMarks() => Run("물 공급원 표시", CheckWaterSourceMarks);

        private static bool CheckWaterSourceMarks(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float radius = config.WaterSourceShowRadiusCells;
            var marks = new List<WaterSourceMark>();

            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            UnitManager units = session.Units;
            FireGrid grid = session.Grid;
            int hydrants = units.WaterPoints.Count(p => p.IsHydrant);

            // 아무것도 안 골랐다 — 표시 없음(소화전 363개는 평소 지도에 안 보인다 · 2026-12-14 두 번째 정리).
            units.SelectInBox(Vector2.zero, Vector2.zero);
            WaterSourceMarks.Collect(units, grid, config, null, marks);
            ok &= Expect(report, marks.Count == 0, $"고른 장비 없음: 물 공급원 표시 {marks.Count}개(소화전 {hydrants}개 전부 숨김)");

            // 소방차 하나를 도시 한 점에 두고 고른다.
            FireTruck truck = units.Trucks[0];
            Vector2 at = (Vector2)session.City.Center + new Vector2(35.5f, 4.5f);
            truck.TeleportForTest(at);
            units.SelectOnly(truck);
            WaterSourceMarks.Collect(units, grid, config, null, marks);
            float Dist(WaterSourceMark m) => Vector2.Distance(m.Center, at);
            int inside = units.WaterPoints.Count(p => Vector2.Distance(p.Center, at) <= radius);
            int far = marks.Count(m => Dist(m) > radius);
            WaterSourceMark[] nearest = marks.Where(m => m.Nearest).ToArray();
            float minDist = marks.Select(Dist).DefaultIfEmpty(float.MaxValue).Min();
            ok &= Expect(report, marks.Count > 0 && marks.Count == inside && far == 0,
                $"소방차 선택: 반경 {radius:G}칸 안 {marks.Count}개만(반경 안 물 공급원 {inside}개) · 반경 밖 표시 {far}개");
            ok &= Expect(report, nearest.Length == 1 && Mathf.Abs(Dist(nearest[0]) - minDist) < 1e-3f,
                $"가장 가까운 하나에만 진한 테두리({nearest.Length}개 · {(nearest.Length > 0 ? Dist(nearest[0]) : -1f):F1}칸)");

            // 물 부족 — 고르지 않아도 그 차에서 가장 가까운 물 공급원 하나에 표시.
            units.SelectInBox(Vector2.zero, Vector2.zero);
            Vector2 lowAt = (Vector2)session.City.Center + new Vector2(-20.5f, 12.5f);
            truck.TeleportForTest(lowAt);
            WaterSourceMarks.Collect(units, grid, config, new[] { truck }, marks);
            WaterPoint closest = units.WaterPoints.OrderBy(p => Vector2.Distance(p.Center, lowAt)).First();
            ok &= Expect(report, marks.Count == 1 && marks[0].Shortage && marks[0].Nearest && marks[0].Cell == closest.Cell,
                $"물 부족 소방차: 가장 가까운 물 공급원 하나에 표시({marks.Count}개 · ({(marks.Count > 0 ? marks[0].Cell.x : -1)},{(marks.Count > 0 ? marks[0].Cell.y : -1)}) · 정답 ({closest.Cell.x},{closest.Cell.y}))");
            truck.TeleportForTest(at);

            // 헬기 — 소화전은 안 커지고, 반경 안 가장 가까운 수면 하나만 표시된다.
            session.Profile.Earn(1_000_000f);
            session.Mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            session.Profile.TryBuy(UpgradeKind.LightHeli, out _);
            session.RebuildForNewFire();
            units = session.Units;
            Aircraft heli = units.Aircraft.FirstOrDefault(a => a.ScoopsWater);
            bool water = grid.TryFindNearestWater(session.City.Center, out Vector2Int lake);
            if (heli != null && water)
            {
                heli.Position = (Vector2)lake + new Vector2(12.5f, .5f);
                units.SelectOnly(heli);
                WaterSourceMarks.Collect(units, grid, config, null, marks);
                var scoops = marks.Where(m => m.Scoop).ToArray();
                bool hydrantsHidden = !marks.Any(m => m.Hydrant);
                ok &= Expect(report, hydrantsHidden && scoops.Length == 1 && scoops[0].Nearest &&
                    Vector2.Distance((Vector2)scoops[0].Cell + Vector2.one * .5f, heli.Position) <= radius,
                    $"헬기 선택: 소화전 표시 없음 · 물 뜨는 곳 {scoops.Length}곳(가장 가까운 수면 · 진한 테두리)");
                heli.Position = (Vector2)lake + new Vector2(radius + 25f, .5f);
                bool farLake = !WaterSourceMarks.TryNearestWater(grid, heli.Position, radius, out _);
                WaterSourceMarks.Collect(units, grid, config, null, marks);
                ok &= Expect(report, !farLake || !marks.Any(m => m.Scoop),
                    $"헬기가 수면에서 {radius:G}칸보다 멀면 물 뜨는 곳 표시 없음");
            }
            else ok &= Expect(report, false, $"헬기 {(heli != null ? "있음" : "없음")} · 수면 {(water ? "있음" : "없음")}");
            return ok;
        }
    }
}
