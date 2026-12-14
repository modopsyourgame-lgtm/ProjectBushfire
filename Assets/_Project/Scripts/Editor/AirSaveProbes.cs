using System;
using System.IO;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class AirSaveProbes
    {
        [MenuItem("Tools/ProjectBushfire/Probe Air Save Migration")]
        public static void Run()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var oldGame = new GameSession(config, catalog, config.Seed);
            oldGame.Profile.Earn(1000000);
            oldGame.Mission.Season.ImportState(Season.Fire, 6, 0f);
            oldGame.SyncShopYear();
            Require(oldGame.Profile.TryBuy(UpgradeKind.LightHeli, out _) && oldGame.Profile.TryBuy(UpgradeKind.Lat, out _),
                "형식 3 헬기와 고정익 구매 편성 준비");
            GameSnapshot old = oldGame.Capture();
            old.version = 3;
            // A format-three file contains neither field.
            string legacy = JsonUtility.ToJson(old).Replace(",\"airStations\":[]", "").Replace(",\"aircraftHomes\":[]", "");
            var migrated = SaveService.Parse(legacy);
            Require(migrated.Ok && migrated.Snapshot.version == GameSnapshot.CurrentVersion, "형식 3을 현재 형식으로 읽는다");

            using var game = new GameSession(config, catalog, config.Seed, stationStorage: true, airBases: true);
            var applied = game.Apply(migrated.Snapshot, 0);
            Require(game.Profile.LightHeliCount == 1 && game.Profile.LatCount == 1 && game.Units.Aircraft.Count == 0 &&
                applied.Notice.Contains("헬기장") && applied.Notice.Contains("활주로"), "이전한 항공기의 보유·출격 대기·안내");
            // 항공 기지 번호: 헬기장 첫 자리 = FirstAirStation, 활주로 첫 자리 = FirstAirStation + 헬기장 수(2026-12-14 — 차고 8곳으로 5 → 9).
            int pad = FireStation.FirstAirStation, strip = FireStation.FirstAirStation + FireStation.HelipadSiteCount;
            Require(BuyFacility(game, pad) && BuyFacility(game, strip), "맞는 시설을 사면 빈자리에 자동 배정");
            game.RebuildForNewFire();
            Require(game.Profile.AircraftStationOf(AircraftKind.LightHeli, 0) == pad &&
                game.Profile.AircraftStationOf(AircraftKind.Lat, 0) == strip && game.Units.Aircraft.Count == 2, "자동 배정 후 실제 편성");

            string former = SaveService.DirectoryOverride;
            SaveService.DirectoryOverride = Path.Combine(Path.GetTempPath(), "bushfire_air_save_" + Guid.NewGuid().ToString("N"));
            try
            {
                GameSnapshot snapshot = game.Capture();
                SaveService.Save(snapshot);
                var read = SaveService.TryLoad();
                Require(read.Ok && read.Snapshot.profile.airStations.Count == 2 &&
                    read.Snapshot.profile.aircraftHomes.Count == 2, "항공 저장을 파일로 쓴 뒤 다시 읽는다");
                using var restored = new GameSession(config, catalog, config.Seed, stationStorage: true, airBases: true);
                restored.Apply(read.Snapshot, 0);
                Require(SessionSignature.Diff(SessionSignature.Of(game), SessionSignature.Of(restored)).Count == 0 &&
                    SessionSignature.UnitsMatchProfile(restored) == null, "시설·소속·편성 왕복");

                read.Snapshot.profile.aircraftHomes[0].station = strip;
                Require(Refused(restored, read.Snapshot), "헬기를 활주로에 배정한 파일 거부");
                read.Snapshot.profile.aircraftHomes[0].station = pad;
                read.Snapshot.profile.airStations[0].cell += Vector2Int.one;
                Require(Refused(restored, read.Snapshot), "후보지 밖 항공 시설 저장 거부");
            }
            finally { SaveService.DirectoryOverride = former; }
            Debug.Log("[항공 저장] 형식 3 이전·자동 배정, 현재 형식 파일 왕복, 잘못된 저장 거부 통과");
        }

        private static bool BuyFacility(GameSession game, int id) =>
            (bool)typeof(GameSession).GetMethod("TryBuyAirStation", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(game, new object[] { id, null });

        public static void WritePlaytestSaves()
        {
            string[] args = Environment.GetCommandLineArgs();
            int option = Array.IndexOf(args, "-air-check-dir");
            if (option < 0 || option + 1 >= args.Length) return;
            string directory = args[option + 1];
            Directory.CreateDirectory(directory);
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            Write("ready.json", 1, FireStation.FirstAirStation + FireStation.HelipadSiteCount);
            Write("no-base.json", 1, 0);
            Write("helicopter.json", 4, FireStation.FirstAirStation);

            void Write(string file, int year, int station)
            {
                using var game = new GameSession(config, catalog, 20261126, stationStorage: true, airBases: true);
                game.Mission.Season.ImportState(Season.Fire, year, 0f);
                game.SyncShopYear();
                if (station != 0)
                {
                    game.Profile.Earn(game.Profile.PriceOf(year == 1 ? UpgradeKind.RunwayStation : UpgradeKind.HelipadStation));
                    Require(BuyFacility(game, station), "확인용 항공 기지 구매");
                }
                game.Profile.Earn(60000);
                string path = Path.Combine(directory, file);
                File.WriteAllText(path, JsonUtility.ToJson(game.Capture(), true));
                var loaded = SaveService.Parse(File.ReadAllText(path));
                Require(loaded.Ok && loaded.Snapshot.version == GameSnapshot.CurrentVersion && loaded.Snapshot.profile.points == 60000 &&
                    loaded.Snapshot.calendar.year == year && loaded.Snapshot.calendar.phase == (int)MissionPhase.Standby &&
                    loaded.Snapshot.calendar.armed, $"확인용 저장 {file}");
            }
        }

        private static bool Refused(GameSession game, GameSnapshot snapshot)
        {
            try { game.Apply(snapshot, 0); return false; }
            catch (InvalidOperationException) { return true; }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
