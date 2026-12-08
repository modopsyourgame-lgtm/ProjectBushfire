using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class AirReloadProbes
    {
        public static void Run()
        {
            bool legacyOnly = Array.IndexOf(Environment.GetCommandLineArgs(), "-legacy-air-probe") >= 0;
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var original = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            var catalog = UnityEngine.Object.Instantiate(original);
            // Exercise SEAT without changing its production sale setting.
            catalog.Find(UpgradeKind.Seat).maxLevel = 1;
            try
            {
                using var game = new GameSession(config, catalog, config.Seed, stationStorage: true, airBases: !legacyOnly);
                var runway = game.AirSites.First(site => site.Kind == StationKind.Runway);
                game.Profile.Earn(1000000);
                if (!legacyOnly) Require(Call(game, "TryBuyAirStation", runway.AirStationId, null), "활주로 구매");
                foreach (var item in new[] { UpgradeKind.Lat, UpgradeKind.Seat })
                    Require(legacyOnly ? game.Profile.TryBuy(item, out _) : Call(game, "TryBuyAircraft", item, runway.AirStationId, null),
                        $"{item} 구매");
                game.RebuildForNewFire();
                Require(game.Units.Aircraft.Count == 2, "고정익 두 기 편성");
                foreach (Aircraft craft in game.Units.Aircraft)
                {
                    CheckReload(craft, game.Grid, config);
                    Require(runway.AirFootprint.Contains(Vector2Int.FloorToInt(craft.Position)), $"{craft.Kind} 소속 활주로 재적재 위치");
                    Debug.Log($"[활주로 재적재] {craft.Kind} · {craft.Position} · {config.TurnaroundSecondsFor(craft.Kind):F1}시뮬초");
                }

                using var bench = new GameSession(config, catalog, config.Seed);
                bench.Profile.Earn(1000000);
                Require(bench.Profile.TryBuy(UpgradeKind.Lat, out _), "벤치 LAT 준비");
                bench.RebuildForNewFire();
                var baseline = bench.Units.Aircraft.Single();
                CheckReload(baseline, bench.Grid, config);
                Require(baseline.HomeStation == null && baseline.Position == bench.Units.Station.Center + bench.Units.AircraftPadOffset(0),
                    "벤치에서는 기존 본부 주기장이 유지된다");
                Require(SeasonFleet.IsExcludedFromBench(UpgradeKind.HelipadStation) &&
                    SeasonFleet.IsExcludedFromBench(UpgradeKind.RunwayStation), "벤치 자동 구매 대상에 항공 시설이 없어야 한다");
                Debug.Log("[활주로 재적재] 게임의 LAT·SEAT와 벤치 본부 주기장 통과");
            }
            finally { UnityEngine.Object.DestroyImmediate(catalog); }
        }

        private static bool Call(GameSession game, string name, params object[] args) =>
            (bool)typeof(GameSession).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(game, args);

        private static void CheckReload(Aircraft craft, FireGrid grid, SimConfig config)
        {
            var line = new List<Vector2Int>();
            for (int x = 15; x < 180; x++) line.Add(new Vector2Int(x, 105));
            craft.OrderLine(line);
            const float step = .1f;
            for (int i = 0; i < 3000 && craft.Activity != AircraftActivity.Loading; i++)
                craft.Tick(step, grid, config);
            Require(craft.Activity == AircraftActivity.Loading && craft.AtBase && craft.Load == 0f, $"{craft.Kind} 투하 후 만재 전에 귀항");
            float turnaround = config.TurnaroundSecondsFor(craft.Kind);
            craft.Tick(turnaround - step, grid, config);
            Require(craft.Activity == AircraftActivity.Loading && craft.Load == 0f, $"{craft.Kind} 재적재 시간 유지");
            craft.Tick(step * 2f, grid, config);
            Require(craft.Activity == AircraftActivity.Idle && craft.Load == craft.Capacity, $"{craft.Kind} 재적재 완료");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
