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
    public static class AirAssignmentProbes
    {
        [MenuItem("Tools/ProjectBushfire/Probe Air Assignment")]
        public static void Run()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            var factory = typeof(GameSession).GetConstructor(new[] { typeof(SimConfig), typeof(ShopCatalog), typeof(int), typeof(bool), typeof(bool) });
            Require(factory != null, "게임용 항공 기지 편성 경로가 없다.");
            using var game = (GameSession)factory.Invoke(new object[] { config, catalog, config.Seed, true, true });
            var buy = typeof(GameSession).GetMethod("TryBuyAircraft", BindingFlags.Instance | BindingFlags.NonPublic);
            var facility = typeof(GameSession).GetMethod("TryBuyAirStation", BindingFlags.Instance | BindingFlags.NonPublic);
            var transfer = typeof(GameSession).GetMethod("TryAssignAircraft", BindingFlags.Instance | BindingFlags.NonPublic);
            const int helipad = 5, secondHelipad = 6, runway = 8, secondRunway = 9;

            bool RunPurchase(UpgradeKind item, int id, bool allowed, string reason = "")
            {
                float before = game.Profile.Points;
                var args = new object[] { item, id, null };
                bool success = (bool)buy.Invoke(game, args);
                Require(success == allowed && (success || (before == game.Profile.Points && ((string)args[2]).Contains(reason))),
                    $"항공기 구매 {item}/{id} · {(string)args[2]}");
                return success;
            }
            bool Move(AircraftKind kind, int ordinal, int id) => (bool)transfer.Invoke(game, new object[] { kind, ordinal, id, null });
            void BuyFacility(int id) => Require((bool)facility.Invoke(game, new object[] { id, null }), $"기지 구매 {id}");

            Require(game.Units.Aircraft.Count == 0 && game.Units.Trucks.Count == config.TruckCount && game.Units.Crews.Count == 1,
                "새 게임 시작 편성");
            game.Profile.Earn(2000000f);
            game.Mission.Season.ImportState(Season.Fire, 6, 0f);
            game.SyncShopYear();
            RunPurchase(UpgradeKind.LightHeli, 0, false, "헬기장");
            RunPurchase(UpgradeKind.Lat, 0, false, "활주로");
            Require(game.TryBuyGarage(game.GarageSites[0].Cell, out _, allowDuringSeason: true), "차고 구매");
            Require(game.Profile.TryBuy(UpgradeKind.Lat, out _), "옛 저장의 배정 대기 항공기 준비");
            game.RebuildForNewFire();
            Require(game.Units.Aircraft.Count == 0, "본부와 차고에서는 배정되지 않은 항공기가 출격할 수 없다");

            BuyFacility(helipad);
            BuyFacility(runway);
            RunPurchase(UpgradeKind.LightHeli, runway, false, "헬기장");
            RunPurchase(UpgradeKind.Scooper, helipad, false, "활주로");
            RunPurchase(UpgradeKind.LightHeli, 0, true);
            RunPurchase(UpgradeKind.MediumHeli, helipad, true);
            RunPurchase(UpgradeKind.LightHeli, 0, false, "빈자리");
            RunPurchase(UpgradeKind.Scooper, runway, true);
            RunPurchase(UpgradeKind.Lat, 0, false, "빈자리");
            BuyFacility(secondHelipad);
            BuyFacility(secondRunway);
            RunPurchase(UpgradeKind.LightHeli, 0, true);
            RunPurchase(UpgradeKind.Lat, 0, true);
            Require(!Move(AircraftKind.LightHeli, 0, 0) && !Move(AircraftKind.LightHeli, 0, 1) &&
                !Move(AircraftKind.LightHeli, 0, runway) && !Move(AircraftKind.Lat, 0, helipad), "기지 유형이 다르면 이동할 수 없다");
            Require(Move(AircraftKind.LightHeli, 0, secondHelipad) && Move(AircraftKind.Scooper, 0, secondRunway),
                "같은 종류 기지의 빈자리로 보낼 수 있다");
            Require(!Move(AircraftKind.MediumHeli, 0, secondHelipad) && !Move(AircraftKind.Lat, 0, secondRunway),
                "만석인 기지에 가져올 수 없다");
            Require(game.Units.Aircraft.Count == 0, "구매와 재배정은 편성 시 적용한다.");
            game.RebuildForNewFire();

            var pads = new Dictionary<int, List<Vector2>>();
            foreach (Aircraft aircraft in game.Units.Aircraft)
            {
                var home = (FireStation)typeof(Aircraft).GetProperty("HomeStation").GetValue(aircraft);
                Require(home != null && home.IsAirStation && home.AirFootprint.Contains(Vector2Int.FloorToInt(aircraft.Position)),
                    $"기지 안 주기 · {aircraft.Name}");
                Require(aircraft.AtBase && (aircraft.UsesLine ? home.Kind == StationKind.Runway : home.Kind == StationKind.Helipad),
                    $"기종별 기지 · {aircraft.Name}");
                if (!pads.TryGetValue(home.AirStationId, out var positions)) pads.Add(home.AirStationId, positions = new());
                Require(positions.All(point => Vector2.Distance(point, aircraft.Position) >= 5.49f), "주기 간격");
                positions.Add(aircraft.Position);
            }
            Require(game.Units.Aircraft.Count == 6 && pads[helipad].Count == 1 && pads[secondHelipad].Count == 2 &&
                pads[runway].Count == 1 && pads[secondRunway].Count == 2, "기지별 배정과 첫 빈자리 구매");
            Debug.Log("[항공 배정] 시작 편성·기지 필요·주기·구매·재배정 통과");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
