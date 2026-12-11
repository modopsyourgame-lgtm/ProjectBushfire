using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    public static class M3FollowupSaveProbes
    {
        [MenuItem("Tools/ProjectBushfire/Probe Region Save Migration")]
        public static void Run()
        {
            var config = AssetDatabase.LoadAssetAtPath<SimConfig>("Assets/_Project/Data/SimConfig.asset");
            var catalog = AssetDatabase.LoadAssetAtPath<ShopCatalog>("Assets/_Project/Data/ShopCatalog.asset");
            using var original = new GameSession(config, catalog, 12345, stationStorage: true, airBases: true);
            original.Grid.Quiet = true;
            original.Mission.Season.ImportState(Season.Fire, 6, 300f);
            original.SyncShopYear();
            original.Profile.Earn(600000f);
            FireStation garage = original.GarageSites.First(site => site.HasGarageAccess);
            FireStation helipad = original.AirSites.First(site => site.Kind == StationKind.Helipad);
            var buyAirStation = typeof(GameSession).GetMethod("TryBuyAirStation", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(original.TryBuyGarage(garage.Cell, out _, allowDuringSeason: true) &&
                original.Profile.TryBuy(UpgradeKind.LightHeli, out _) && original.Profile.TryBuy(UpgradeKind.Lat, out _) &&
                (bool)buyAirStation.Invoke(original, new object[] { helipad.AirStationId, null }),
                "형식 5 원본에 차고와 헬기장, 배정된 헬기, 배정 대기 비행기 준비");

            LoadResult summer = SaveService.Parse(SerializeVersion5(original.Capture()));
            Require(summer.Ok && summer.Snapshot.calendar.clockGameMinutes == 300f,
                "여름 달력은 그대로 이전");

            original.Mission.Season.ImportState(Season.Fire, 6, config.SummerGameMinutes);
            Require(original.Advance(config.TickInterval) == CalendarStep.EnterOffSeason &&
                original.TryStartTraining(original.Units.Trucks[0], out _), "진행 중 훈련이 있는 겨울 저장 준비");
            GameSnapshot legacy = original.Capture();
            legacy.calendar.clockGameMinutes = 300f;
            legacy.calendar.phaseClock = 21f;
            legacy.winter.training.Single().finishesAtGameMinute = 450f;

            string former = SaveService.DirectoryOverride;
            string folder = Path.Combine(Path.GetTempPath(), "bushfire_region_save_" + Guid.NewGuid().ToString("N"));
            SaveService.DirectoryOverride = folder;
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(SaveService.SavePath, SerializeVersion5(legacy));
                LoadResult migrated = SaveService.TryLoad();
                Require(migrated.Ok && migrated.Snapshot.version == 6 && migrated.Snapshot.openedRegionMask == 0,
                    "구역 필드 없는 형식 5를 형식 6으로 읽음");
                Require(migrated.Snapshot.calendar.clockGameMinutes == 100f && migrated.Snapshot.calendar.phaseClock == 21f &&
                    migrated.Snapshot.winter.training.Single().finishesAtGameMinute == 150f,
                    "형식 5 겨울 진행과 유료 훈련 종료 시각 비율 보존");

                using var restored = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, regionUnlocks: true);
                int announced = 0;
                restored.RegionUnlocked += _ => announced++;
                restored.Apply(migrated.Snapshot, 1);
                Require(restored.OpenRegionMask == RegionLayout.AllOpenMask && announced == 0 &&
                    restored.Profile.Garages.SequenceEqual(original.Profile.Garages) &&
                    restored.Profile.OwnsAirStation(helipad.AirStationId) && restored.Profile.Points == original.Profile.Points &&
                    restored.Profile.AircraftStationOf(AircraftKind.LightHeli, 0) == helipad.AirStationId &&
                    restored.Profile.LatCount == 1 && restored.Profile.AircraftStationOf(AircraftKind.Lat, 0) == 0 &&
                    restored.Units.Trucks[0].IsTraining,
                    "이전 소유·훈련 보존과 배정 대기 비행기를 포함한 무알림 구역 복원");

                ProfileState losses = restored.Profile.ExportState();
                losses.levels.RemoveAll(entry => entry.kind == (int)UpgradeKind.LightHeli || entry.kind == (int)UpgradeKind.Lat);
                losses.aircraftHomes.Clear();
                restored.Profile.ImportState(losses);
                restored.RebuildForNewFire();
                GameSnapshot current = restored.Capture();
                Require(current.version == 6 && current.openedRegionMask == RegionLayout.AllOpenMask, "열린 상태를 형식 6에 저장");
                SaveService.Save(current);
                LoadResult read = SaveService.TryLoad();
                Require(read.Ok && read.Snapshot.openedRegionMask == current.openedRegionMask &&
                    read.Snapshot.calendar.clockGameMinutes == current.calendar.clockGameMinutes &&
                    read.Snapshot.winter.training.Single().finishesAtGameMinute == 150f,
                    "형식 6 왕복에 겨울 시계와 훈련 시간을 다시 줄이지 않음");

                using var tools = new GameSession(config, catalog, 2, stationStorage: true, airBases: true);
                tools.Apply(read.Snapshot, 2);
                GameSnapshot toolCapture = tools.Capture();
                Require(tools.Regions == null && toolCapture.openedRegionMask == RegionLayout.AllOpenMask,
                    "구역 제한 없는 저장 경로에서도 기존 해금 상태가 남음");

                using var replay = new GameSession(config, catalog, 3, stationStorage: true, airBases: true, regionUnlocks: true);
                replay.Apply(toolCapture, 3);
                Require(replay.OpenRegionMask == RegionLayout.AllOpenMask && replay.Profile.LightHeliCount == 0 &&
                    replay.Profile.LatCount == 0 && replay.Profile.OwnsAirStation(helipad.AirStationId),
                    "장비를 잃은 뒤 형식 6에서 이어가도 열린 구역과 인수한 기지 유지");

                current.openedRegionMask = 1 << 4;
                Require(SaveService.Parse(JsonUtility.ToJson(current)).Status == LoadStatus.Corrupt, "존재하지 않는 구역 비트를 거부");
                current.openedRegionMask = 1 << 2;
                Require(SaveService.Parse(JsonUtility.ToJson(current)).Status == LoadStatus.Corrupt, "본부 구역이 닫힌 저장을 거부");
            }
            finally
            {
                SaveService.DirectoryOverride = former;
                foreach (string name in new[] { "save.json", "save.json.bak", "save.json.tmp" })
                    File.Delete(Path.Combine(folder, name));
                Directory.Delete(folder);
            }

            Debug.Log("[구역 저장] ✔ 형식 5 → 6 · 소유와 배정 대기 장비 · 겨울 훈련 이전 · 형식 6 왕복 · 해금 유지 · 잘못된 구역 비트 거부");
        }

        private static string SerializeVersion5(GameSnapshot snapshot)
        {
            snapshot.version = 5;
            return Regex.Replace(JsonUtility.ToJson(snapshot), @",\x22openedRegionMask\x22:\d+", "");
        }

        private static void Require(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException($"[구역 저장] {description} 실패");
        }
    }
}
