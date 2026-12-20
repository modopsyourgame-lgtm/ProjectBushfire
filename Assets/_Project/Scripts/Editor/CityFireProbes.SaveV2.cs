using System;
using System.Linq;
using System.Reflection;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEditor;
using UnityEngine;

namespace Bushfire.EditorTools
{
    /// <summary>
    /// 도시 다시 짓기 B1(2026-12-14) ⑨ 저장 형식 8 — 도시 생성기 판을 적는다. 형식 7 도시 저장(생성기 판 없음)은 옛 생성기(v1)로 다시 만들어
    /// 그대로 이어 한다(항공 기지 번호 5~ → 9~). 숲 저장(형식 3~6)은 그대로 — <c>RunCitySave</c>가 본다.
    /// </summary>
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Rebuild/Probe Save Generator (9)")]
        public static void RunSaveGenerator() => Run("저장 · 도시 생성기 판", CheckSaveGenerator);

        private static bool CallInternal(GameSession session, string method, params object[] args) =>
            (bool)typeof(GameSession).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(session, args);

        private static bool CheckSaveGenerator(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;

            // 1) 새 게임(v2) 저장 → 읽기: 형식 8 · 생성기 2 · 같은 도시로 이어 한다.
            using (var source = new GameSession(config, catalog, 3131, stationStorage: true, airBases: true, cityFires: true))
            {
                source.Grid.Quiet = true;
                string json = JsonUtility.ToJson(source.Capture());
                LoadResult read = SaveService.Parse(json);
                using var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
                target.Grid.Quiet = true;
                target.Apply(read.Snapshot, 1);
                ok &= Expect(report, read.Ok && read.Snapshot.version == GameSnapshot.CurrentVersion && GameSnapshot.CurrentVersion == 10 && read.Snapshot.world.cityGenerator == CityLayout.LatestGenerator &&
                    target.Grid.CityGenerator == CityLayout.LatestGenerator && target.Grid.MapSignature() == source.Grid.MapSignature(),
                    $"새 도시 저장 — 형식 {read.Snapshot.version} · 생성기 {read.Snapshot.world.cityGenerator} → 이어 하기도 생성기 {target.Grid.CityGenerator} · 같은 지도");
            }

            // 2) 형식 7 도시 저장(옛 생성기 · 판 없음 · 항공 기지 번호 5~) → 옛 생성기로 다시 만들어 이어 한다.
            GameSession.CityGeneratorForNewGames = 1;
            string oldJson;
            int oldSignature;
            int[] airIds;
            Vector2Int[] garages;
            try
            {
                using var old = new GameSession(config, catalog, 4545, stationStorage: true, airBases: true, cityFires: true);
                old.Grid.Quiet = true;
                old.Profile.Earn(5_000_000f);
                old.Mission.Season.ImportState(Season.Fire, 5, 0f);
                old.SyncShopYear();
                foreach (FireStation site in old.GarageSites.Take(2)) old.TryBuyGarage(site.Cell, out _, allowDuringSeason: true);
                FireStation pad = old.AirSites.First();
                bool boughtPad = CallInternal(old, "TryBuyAirStation", pad.AirStationId, null);
                bool boughtHeli = CallInternal(old, "TryBuyAircraft", UpgradeKind.LightHeli, pad.AirStationId, null);
                GameSnapshot snap = old.Capture();
                ok &= Expect(report, old.Grid.CityGenerator == 1 && boughtPad && boughtHeli && snap.profile.airStations.Count == 1 &&
                    snap.profile.airStations[0].id >= FireStation.FirstAirStation && snap.profile.garages.Count == 2,
                    $"옛 도시(생성기 1) 고정 상황 — 차고 {snap.profile.garages.Count} · 항공 기지 {snap.profile.airStations[0].id} · 헬기 소속 {snap.profile.aircraftHomes.FirstOrDefault()?.station}");
                // 형식 7로 되돌린다 — 판 없음 · 항공 기지 번호 옛 공간(5~).
                int shift = FireStation.FirstAirStation - FireStation.LegacyFirstAirStation;
                snap.version = 7;
                snap.world.cityGenerator = 0;
                foreach (AirStationRecord r in snap.profile.airStations) r.id -= shift;
                foreach (AircraftHomeRecord h in snap.profile.aircraftHomes) if (h.station >= FireStation.FirstAirStation) h.station -= shift;
                oldJson = JsonUtility.ToJson(snap).Replace(",\"cityGenerator\":0", "");
                oldSignature = old.Grid.MapSignature();
                airIds = old.Profile.ExportState().airStations.Select(r => r.id).ToArray();
                garages = old.Profile.Garages.ToArray();
            }
            finally { GameSession.CityGeneratorForNewGames = CityLayout.LatestGenerator; }

            LoadResult migrated = SaveService.Parse(oldJson);
            ok &= Expect(report, migrated.Ok && migrated.Snapshot.version == GameSnapshot.CurrentVersion && migrated.Snapshot.world.cityGenerator == 1 &&
                !oldJson.Contains("cityGenerator") &&
                migrated.Snapshot.profile.airStations.Select(r => r.id).SequenceEqual(airIds),
                $"형식 7 도시 저장 읽기 — 생성기 판 없음 → 1 · 항공 기지 번호 {string.Join(",", migrated.Snapshot.profile.airStations.Select(r => r.id))}(원래 {string.Join(",", airIds)})");
            using (var target = new GameSession(config, catalog, 2, stationStorage: true, airBases: true, cityFires: true))
            {
                target.Grid.Quiet = true;
                string refused = null;
                try { target.Apply(migrated.Snapshot, 2); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, refused == null && target.Grid.CityGenerator == 1 && target.Grid.MapSignature() == oldSignature &&
                    target.Profile.Garages.SequenceEqual(garages) && target.Profile.OwnsAirStation(airIds[0]),
                    $"옛 도시 저장 이어 하기 — 옛 생성기로 같은 지도 · 차고 {target.Profile.Garages.Count} · 항공 기지 {airIds[0]} 보유{(refused != null ? " · 거부: " + refused : "")}");
                // 이어 하던 옛 도시에서 새 게임 → 새 도시(v2).
                target.NewGame(77);
                ok &= Expect(report, target.Grid.CityGenerator == CityLayout.LatestGenerator, $"옛 도시를 이어 하다 새 게임 — 생성기 {target.Grid.CityGenerator}");
            }

            // 3) 대조 — 판을 2로 바꿔 읽으면 지도가 안 맞아 거부하고 지금 게임을 지킨다(판을 안 적으면 옛 도시를 못 읽는다).
            GameSnapshot wrong = SaveService.Parse(oldJson).Snapshot;
            wrong.world.cityGenerator = 2;
            using (var keep = new GameSession(config, catalog, 3, cityFires: true))
            {
                FireGrid before = keep.Grid;
                string refused = null;
                try { keep.Apply(wrong, 3); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, refused != null && refused.StartsWith(GameSession.OldCitySaveRefusal) && ReferenceEquals(keep.Grid, before),
                    $"대조 — 옛 도시 저장을 새 생성기로 읽으면 「{GameSession.OldCitySaveRefusal}」로 거부 · 지금 게임 보존 — 「{refused}」");
            }

            // 4) 이 빌드가 모르는 판(더 새 도시)은 지도를 만들기 전에 막는다.
            GameSnapshot future = SaveService.Parse(oldJson).Snapshot;
            future.world.cityGenerator = CityLayout.LatestGenerator + 1;
            using (var keep = new GameSession(config, catalog, 3, cityFires: true))
            {
                FireGrid before = keep.Grid;
                string refused = null;
                try { keep.Apply(future, 3); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, refused != null && refused.StartsWith(GameSession.OldCitySaveRefusal) && ReferenceEquals(keep.Grid, before),
                    $"모르는 생성기 판 {future.world.cityGenerator} — 거부 · 지금 게임 보존 — 「{refused}」");
            }
            return ok;
        }
    }
}
