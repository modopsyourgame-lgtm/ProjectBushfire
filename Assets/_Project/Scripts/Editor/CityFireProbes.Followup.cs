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
            const int pointSize = 5;   // 장면의 급수 지점 표식 크기(waterPointMarkerSize)
            float radius = config.WaterSourceShowRadiusCells;
            int largestAllowed = pointSize + WaterSourceMarks.Grow;
            var marks = new List<WaterSourceMark>();

            using var session = new GameSession(config, catalog, 2024, cityFires: true);
            session.Grid.Quiet = true;
            UnitManager units = session.Units;
            FireGrid grid = session.Grid;
            int hydrants = units.WaterPoints.Count(p => p.IsHydrant);

            // 아무것도 안 골랐다 — 소화전은 전부 작은 점, 테두리 없음.
            units.SelectInBox(Vector2.zero, Vector2.zero);
            WaterSourceMarks.Collect(units, grid, config, pointSize, marks);
            ok &= Expect(report, marks.Where(m => m.Hydrant).All(m => m.Size == WaterSourceMarks.HydrantSize) && !marks.Any(m => m.Nearest),
                $"고른 장비 없음: 소화전 {hydrants}개 전부 {WaterSourceMarks.HydrantSize}칸 · 테두리 없음");

            // 소방차 하나를 도시 한 점에 두고 고른다.
            FireTruck truck = units.Trucks[0];
            Vector2 at = (Vector2)session.City.Center + new Vector2(35.5f, 4.5f);
            truck.TeleportForTest(at);
            units.SelectOnly(truck);
            WaterSourceMarks.Collect(units, grid, config, pointSize, marks);
            var grown = marks.Where(m => m.Size > (m.Hydrant ? WaterSourceMarks.HydrantSize : pointSize)).ToList();
            float Dist(WaterSourceMark m) => Vector2.Distance((Vector2)m.Cell + Vector2.one * .5f, at);
            int farGrown = grown.Count(m => Dist(m) > radius);
            int farHydrants = marks.Count(m => m.Hydrant && Dist(m) > radius);
            int farSmall = marks.Count(m => m.Hydrant && Dist(m) > radius && m.Size == WaterSourceMarks.HydrantSize);
            WaterSourceMark[] nearest = marks.Where(m => m.Nearest).ToArray();
            float minDist = marks.Where(m => Dist(m) <= radius).Select(Dist).DefaultIfEmpty(float.MaxValue).Min();
            ok &= Expect(report, grown.Count > 0 && farGrown == 0 && farSmall == farHydrants,
                $"소방차 선택: 반경 {radius:G}칸 안 {grown.Count}개만 커진다 · 반경 밖 소화전 {farHydrants}개는 {WaterSourceMarks.HydrantSize}칸 그대로(커진 것 {farGrown})");
            ok &= Expect(report, nearest.Length == 1 && Mathf.Abs(Dist(nearest[0]) - minDist) < 1e-3f,
                $"가장 가까운 하나에만 진한 테두리({nearest.Length}개 · {(nearest.Length > 0 ? Dist(nearest[0]) : -1f):F1}칸)");
            int largest = marks.Max(m => m.Size);
            ok &= Expect(report, largest <= largestAllowed,
                $"화면을 덮는 큰 네모 없음 — 가장 큰 표시 {largest}칸({largest * 20}m) ≤ {largestAllowed}칸");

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
                WaterSourceMarks.Collect(units, grid, config, pointSize, marks);
                var scoops = marks.Where(m => m.Scoop).ToArray();
                bool hydrantsSmall = marks.Where(m => m.Hydrant).All(m => m.Size == WaterSourceMarks.HydrantSize);
                ok &= Expect(report, hydrantsSmall && scoops.Length == 1 && scoops[0].Nearest &&
                    Vector2.Distance((Vector2)scoops[0].Cell + Vector2.one * .5f, heli.Position) <= radius,
                    $"헬기 선택: 소화전은 그대로 · 물 뜨는 곳 {scoops.Length}곳(가장 가까운 수면 · 진한 테두리)");
                heli.Position = (Vector2)lake + new Vector2(radius + 25f, .5f);
                bool farLake = !WaterSourceMarks.TryNearestWater(grid, heli.Position, radius, out _);
                WaterSourceMarks.Collect(units, grid, config, pointSize, marks);
                ok &= Expect(report, !farLake || !marks.Any(m => m.Scoop),
                    $"헬기가 수면에서 {radius:G}칸보다 멀면 물 뜨는 곳 표시 없음");
            }
            else ok &= Expect(report, false, $"헬기 {(heli != null ? "있음" : "없음")} · 수면 {(water ? "있음" : "없음")}");
            return ok;
        }
    }
}
