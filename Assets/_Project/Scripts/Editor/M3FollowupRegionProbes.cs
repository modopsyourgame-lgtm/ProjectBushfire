using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class M3FollowupRegionProbes
    {
        private static readonly MethodInfo BuyAirStation = typeof(GameSession).GetMethod("TryBuyAirStation",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo BuyAircraft = typeof(GameSession).GetMethod("TryBuyAircraft",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo CreateShadowTerrain = typeof(FireGrid).GetMethod("CreateShadowTerrain",
            BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo TrySpotFire = typeof(FireGrid).GetMethod("TrySpotFire",
            BindingFlags.Instance | BindingFlags.NonPublic);

        [MenuItem("Tools/ProjectBushfire/Probe Region Unlocks")]
        public static void Run() => Verify(regionsEnabled: true);

        // Same fire geometry and assertions, with the gameplay zones disabled as on the earlier build.
        public static void RunLegacyWithoutRestrictionsRed() => Verify(regionsEnabled: false);

        private static void Verify(bool regionsEnabled)
        {
            SimConfig config = ScooperProbes.LoadConfig(globalSpeed: null, tweak: settings =>
            {
                // Guarantee heat delivery and a reproducible eastward spot four tiles away.
                settings.FindProperty("baseHeatTransfer").floatValue = 10000f;
                settings.FindProperty("spotFireEnabled").boolValue = false;
                settings.FindProperty("spotFireChancePerSecond").floatValue = 1f;
                settings.FindProperty("spotFireMaxDistanceCells").floatValue = 4f;
                settings.FindProperty("spotFireSpreadDegrees").floatValue = 0f;
            });
            try
            {
                ShopCatalog catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
                const int seed = 73451;
                using var game = new GameSession(config, catalog, seed, stationStorage: true, airBases: true,
                    regionUnlocks: regionsEnabled);
                using var control = new GameSession(config, catalog, seed, stationStorage: true, airBases: true,
                    regionUnlocks: !regionsEnabled);
                FireGrid grid = game.Grid;
                grid.Quiet = control.Grid.Quiet = true;
                RegionLayout layout = (regionsEnabled ? game : control).Regions;
                Vector2Int source = BoundarySource(layout, grid);
                Vector2Int adjacent = source + Vector2Int.right;
                Vector2Int spot = source + Vector2Int.right * 4;
                Require(!grid.TryIgnite(adjacent.x, adjacent.y), "잠긴 구역에서 직접 발화 거부");
                Require(game.OpenRegionMask == 1 && layout.RegionAt(game.Units.Station.Cell) == 1 &&
                    layout.Statistics[0].ForestRatio <= RegionLayout.MaximumStartingForest, "구역 1과 본부·유칼립투스림 10% 상한");
                VerifyLayout(game, config, catalog, seed);
                var rng = new System.Random(seed);
                for (int sample = 0; sample < 24; sample++)
                    Require(grid.TryPickNaturalIgnition(rng, out Vector2Int natural) && layout.RegionAt(natural) == 1,
                        $"초기 자연 발화 후보 {sample + 1}은 구역 1");

                var shadow = (FireGrid)CreateShadowTerrain.Invoke(grid, null);
                Require(shadow.IsRegionLocked(adjacent.x, adjacent.y), "정산 방치 격자가 발화 당시 잠금 경계를 복사");
                Require(grid.TryIgnite(source.x, source.y) && control.Grid.TryIgnite(source.x, source.y), "경계 서쪽 동시 발화");
                for (int i = 0; i < 20; i++)
                {
                    grid.Tick(config.TickInterval);
                    control.Grid.Tick(config.TickInterval);
                }
                Require(grid.GetCell(adjacent.x, adjacent.y).heat == 0f &&
                    grid.GetCell(adjacent.x, adjacent.y).state == CellState.Unburnt &&
                    control.Grid.GetCell(adjacent.x, adjacent.y).state != CellState.Unburnt,
                    "열 전달과 확산이 잠긴 경계에서만 멈춤");

                grid.ResetForNextFire();
                control.Grid.ResetForNextFire();
                Require(grid.TryIgnite(source.x, source.y) && control.Grid.TryIgnite(source.x, source.y), "비화용 발화 준비");
                grid.Tick(config.TickInterval);
                control.Grid.Tick(config.TickInterval);
                object[] spotCall = { source.x, source.y, source.y * grid.Width + source.x, 1f, config.SpotFireMinIntensity * 8f };
                TrySpotFire.Invoke(grid, spotCall);
                TrySpotFire.Invoke(control.Grid, spotCall);
                Require(grid.SpotFireCount == 0 && grid.GetCell(spot.x, spot.y).state == CellState.Unburnt &&
                    control.Grid.SpotFireCount == 1 && control.Grid.GetCell(spot.x, spot.y).fromSpotFire,
                    "같은 동쪽 비화가 열린 지도에서만 착화");

                game.Units.SelectOnly(game.Units.Trucks[0]);
                Require(game.Units.CommandAt(grid, adjacent, useRoads: true) == GameSession.LockedRegionMessage &&
                    game.Units.CommandSpray(grid, adjacent) == GameSession.LockedRegionMessage &&
                    game.Units.CommandAerialLine(grid, new[] { source, adjacent }, out string lineRefusal) == null &&
                    lineRefusal == GameSession.LockedRegionMessage,
                    "출동·살수와 경계를 넘는 항공 명령에 같은 거부 문구 사용");
                VerifyProgression(game, shadow, adjacent);
                Debug.Log("[구역] ✔ 결정론·비율·자연 발화/비화/확산 차단·명령·기지 인수·해금·정산 경계·다시 잠기지 않음");
            }
            finally { UnityEngine.Object.DestroyImmediate(config); }
        }

        private static void VerifyLayout(GameSession game, SimConfig config, ShopCatalog catalog, int seed)
        {
            using var duplicate = new GameSession(config, catalog, seed + 1, stationStorage: true, airBases: true, regionUnlocks: true);
            Require(game.Regions.Bounds.SequenceEqual(duplicate.Regions.Bounds), "같은 지도에서 발화 시드와 무관하게 구역이 같음");
            var owners = new int[game.Grid.Width * game.Grid.Height];
            float previous = -1f;
            for (int index = 0; index < RegionLayout.Count; index++)
            {
                RectInt rect = game.Regions.Bounds[index];
                RegionLayout.RegionStatistics stats = game.Regions.Statistics[index];
                Require(stats.Risk > previous && stats.ForestRatio >= game.Regions.Statistics[0].ForestRatio,
                    $"구역 {index + 1} 위험 증가와 시작 구역 최저 숲 비율");
                previous = stats.Risk;
                foreach (Vector2Int cell in rect.allPositionsWithin) owners[cell.y * game.Grid.Width + cell.x]++;
                Debug.Log($"[구역 {index + 1}] {rect.xMin},{rect.yMin}–{rect.xMax},{rect.yMax} (경계 제외) · " +
                    $"유칼립투스림 {stats.ForestRatio:P2} · 관목 {stats.ShrubRatio:P2} · 초지 {stats.GrassRatio:P2} · " +
                    $"평균 경사 {stats.MeanSlope:F2}° · 자연 발화 가능 {stats.NaturalIgnitionCells:N0}셀");
            }
            Require(owners.All(count => count == 1), "네 구역이 지도 전체를 빈 곳이나 겹침 없이 덮음");
        }

        private static void VerifyProgression(GameSession game, FireGrid shadow, Vector2Int beforeUnlock)
        {
            var notices = new List<int>();
            game.RegionUnlocked += notices.Add;
            game.Profile.Earn(500000f);
            game.Profile.CurrentYear = 10;
            float before = game.Profile.Points;
            FireStation lockedGarage = game.GarageSites.First(game.IsStationRegionLocked);
            FireStation openGarage = game.GarageSites.First(site => !game.IsStationRegionLocked(site) && site.HasGarageAccess);
            FireStation lockedAir = game.AirSites.First(game.IsStationRegionLocked);
            Require(!game.TryBuyGarage(lockedGarage.Cell, out string lockedText, allowDuringSeason: true) &&
                lockedText == GameSession.LockedRegionMessage &&
                !Purchase(BuyAirStation, game, new object[] { lockedAir.AirStationId, null }, out string airText) &&
                airText == GameSession.LockedRegionMessage && game.Profile.Points == before,
                "잠긴 차고 및 항공 후보지 인수 거부와 결제하지 않음");
            Require(game.TryBuyGarage(openGarage.Cell, out _, allowDuringSeason: true) && game.OpenRegionMask == 3 &&
                notices.SequenceEqual(new[] { 2 }) && !game.IsRegionLocked(beforeUnlock) &&
                shadow.IsRegionLocked(beforeUnlock.x, beforeUnlock.y),
                "차고 인수로 구역 2 해금, 발화 시점의 비동기 그림자는 기존 경계 유지");
            FireStation helipad = game.AirSites.First(site => site.Kind == StationKind.Helipad && !game.IsStationRegionLocked(site));
            FireStation runway = game.AirSites.First(site => site.Kind == StationKind.Runway && !game.IsStationRegionLocked(site));
            Require(Purchase(BuyAirStation, game, new object[] { helipad.AirStationId, null }, out _) &&
                Purchase(BuyAirStation, game, new object[] { runway.AirStationId, null }, out _) && game.OpenRegionMask == 3,
                "항공 기지 인수만으로 항공기 조건을 채우지 않음");
            Require(Purchase(BuyAircraft, game, new object[] { UpgradeKind.LightHeli, helipad.AirStationId, null }, out _) &&
                game.OpenRegionMask == 7 && notices.SequenceEqual(new[] { 2, 3 }), "첫 헬기로 구역 3 해금");
            Require(Purchase(BuyAircraft, game, new object[] { UpgradeKind.Lat, runway.AirStationId, null }, out _) &&
                game.OpenRegionMask == RegionLayout.AllOpenMask && notices.SequenceEqual(new[] { 2, 3, 4 }),
                "헬기 및 비행기를 함께 보유해 구역 4 해금");

            ProfileState profile = game.Profile.ExportState();
            profile.levels.RemoveAll(item => item.kind == (int)UpgradeKind.LightHeli || item.kind == (int)UpgradeKind.Lat);
            profile.aircraftHomes.Clear();
            game.Profile.ImportState(profile);
            game.RebuildForNewFire();
            Require(game.Profile.LightHeliCount == 0 && game.Profile.LatCount == 0 &&
                game.OpenRegionMask == RegionLayout.AllOpenMask && notices.SequenceEqual(new[] { 2, 3, 4 }),
                "항공기를 잃어도 구역은 다시 잠기지 않으며 중복 알림이 없음");
            game.NewGame(123);
            Require(game.OpenRegionMask == 1 && notices.SequenceEqual(new[] { 2, 3, 4 }), "새 게임에서 조용히 구역 1로 초기화");
            game.Grid.SetMeasurementMode(true);
            Require(game.Regions == null && !game.IsRegionLocked(beforeUnlock), "균질 측정 모드에서는 구역 제한을 쓰지 않음");
        }

        private static bool Purchase(MethodInfo method, GameSession game, object[] arguments, out string message)
        {
            bool success = (bool)method.Invoke(game, arguments);
            message = (string)arguments[^1];
            return success;
        }

        private static Vector2Int BoundarySource(RegionLayout layout, FireGrid grid)
        {
            foreach (Vector2Int source in layout.Bounds[0].allPositionsWithin)
            {
                Vector2Int adjacent = source + Vector2Int.right, spot = source + Vector2Int.right * 4;
                if (layout.RegionAt(adjacent) == 2 && layout.RegionAt(spot) == 2 &&
                    Flammable(grid, source) && Flammable(grid, adjacent) && Flammable(grid, spot)) return source;
            }
            throw new InvalidOperationException("[구역] 동쪽 경계의 가연 셀을 찾지 못했습니다.");
        }

        private static bool Flammable(FireGrid grid, Vector2Int cell) => grid.InBounds(cell.x, cell.y) &&
            FireGrid.IsCellFlammable(grid.GetCell(cell.x, cell.y));

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException($"[구역] {message} 실패");
        }
    }
}
