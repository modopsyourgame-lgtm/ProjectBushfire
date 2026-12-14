using System;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire.EditorTools
{
    public static partial class CityFireProbes
    {
        [MenuItem("Tools/ProjectBushfire/City Fire/Probe City Save")]
        public static void RunCitySave() => Run("도시 저장", CheckCitySave);

        // ── ⑫ 저장 형식 7 · 옛 저장 이전 ─────────────────────────────

        private static bool CheckCitySave(StringBuilder report)
        {
            var (config, catalog) = Assets();
            bool ok = true;
            float tick = config.TickInterval;

            // 1) 겨울(초지 착화 없음 · 저장 가능)에 타는 건물 · 무너진 건물 · 번진 사건을 만들고 저장한다.
            using var source = new GameSession(config, catalog, 7070, stationStorage: true, airBases: true, cityFires: true);
            source.Grid.Quiet = true;
            source.Mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            source.Advance(tick, publishReceipt: () => { });
            foreach (FireTruck truck in source.Units.Trucks) truck.DrainForTest();
            BuildingFires fires = source.Buildings;
            Vector2Int hq = source.Units.Station.Cell;
            Building collapse = FarBuilding(fires, hq, 60f, b => b.Height == BuildingHeight.Low);
            Building burn = FarBuilding(fires, hq, 60f, b => b.Height != BuildingHeight.Low && Vector2.Distance(b.Center, collapse.Center) > 30f);
            fires.IgniteForTest(collapse);
            fires.SetIntensityForTest(collapse, 100f);
            fires.IgniteForTest(burn);
            fires.SetIntensityForTest(burn, 35f);
            for (int i = 0, n = TicksForMinutes(config, 40f); i < n; i++) source.Advance(tick, publishReceipt: () => { });
            bool fixture = source.Mission.Phase == MissionPhase.OffSeason && collapse.State == BuildingState.Collapsed &&
                burn.IsBurning && fires.ActiveIncidentCount > 0 && source.CanCapture;
            ok &= Expect(report, fixture, $"겨울 고정 상황 — 무너진 건물 {fires.TotalCollapsed} · 타는 건물 {fires.BurningCount} · 사건 {fires.ActiveIncidentCount}");
            if (!fixture) return false;

            GameSnapshot captured = source.Capture();
            string atSave = Fingerprint(fires);
            string json = JsonUtility.ToJson(captured);
            LoadResult read = SaveService.Parse(json);
            ok &= Expect(report, read.Ok && read.Snapshot.version == GameSnapshot.CurrentVersion && GameSnapshot.CurrentVersion >= 7 && read.Snapshot.world.cityGenerator == CityLayout.LatestGenerator &&
                read.Snapshot.buildings.present && read.Snapshot.buildings.changed.Count == fires.BurningCount + fires.TotalCollapsed &&
                read.Snapshot.buildings.incidents.Count == fires.ActiveIncidentCount &&
                read.Snapshot.buildings.heights.Length == fires.All.Count &&
                read.Snapshot.buildings.hydrants.Length == source.City.Hydrants.Count && read.Snapshot.world.mapKind == (int)MapKind.City,
                $"형식 {read.Snapshot.version}(도시 생성기 {read.Snapshot.world.cityGenerator}) — 바뀐 건물 {read.Snapshot.buildings.changed.Count}채만 · 사건 {read.Snapshot.buildings.incidents.Count} · " +
                $"높이 {read.Snapshot.buildings.heights.Length} · 소화전 {read.Snapshot.buildings.hydrants.Length} · 파일 {json.Length / 1024}KB");
            if (!read.Ok) return false;

            using var target = new GameSession(config, catalog, 1, stationStorage: true, airBases: true, cityFires: true);
            target.Grid.Quiet = true;
            int startedAfterLoad = 0;
            target.BuildingIncidentStarted += _ => startedAfterLoad++;
            target.Apply(read.Snapshot, 1);
            BuildingFires loaded = target.Buildings;
            ok &= Expect(report, loaded != null && Fingerprint(loaded) == Fingerprint(fires) &&
                loaded.ActiveIncidents.Select(IncidentKey).OrderBy(k => k).SequenceEqual(fires.ActiveIncidents.Select(IncidentKey).OrderBy(k => k)) &&
                Mathf.Approximately(loaded.ElapsedGameMinutes, fires.ElapsedGameMinutes) && loaded.FirstFirePending == fires.FirstFirePending &&
                target.City.Hydrants.SequenceEqual(source.City.Hydrants) && target.WildfireUnlocked == source.WildfireUnlocked &&
                startedAfterLoad == 0,
                "왕복 — 건물마다 상태 · 세기 · 탄 시간 · 사건, 사건의 건물 · 끈 · 무너진 목록, 누계 · 시계 · 첫 불 예약 · 소화전이 같다(알림 다시 안 울림)");

            // 2) 저장 뒤 결정성 — 원래 게임과 불러온 게임을 같이 60게임분 돌리면 건물이 같은 길을 간다(난수 · 시계 이어짐).
            for (int i = 0, n = TicksForMinutes(config, 60f); i < n; i++)
            {
                source.Advance(tick, publishReceipt: () => { });
                target.Advance(tick, publishReceipt: () => { });
            }
            string after = Fingerprint(fires);
            ok &= Expect(report, after == Fingerprint(loaded) && after != atSave,
                $"불러온 뒤 60게임분 — 건물 상태가 원래 게임과 같다 ({after.Substring(0, Math.Min(56, after.Length))}…)");

            // 3) 지도가 안 맞으면 거부하고 지금 게임을 지킨다(건물 높이 · 소화전).
            foreach (var (label, edit) in new (string, Action<GameSnapshot>)[]
            {
                ("높이 등급", s => s.buildings.heights[0] = (s.buildings.heights[0] + 1) % 3),
                ("소화전 자리", s => s.buildings.hydrants[0] += 1),
                ("타는 건물의 사건", s => s.buildings.incidents.Clear()),
            })
            {
                GameSnapshot broken = SaveService.Parse(json).Snapshot;
                edit(broken);
                using var keep = new GameSession(config, catalog, 2, cityFires: true);
                FireGrid before = keep.Grid;
                string refused = null;
                try { keep.Apply(broken, 2); }
                catch (InvalidOperationException e) { refused = e.Message; }
                ok &= Expect(report, refused != null && ReferenceEquals(keep.Grid, before),
                    $"{label}이(가) 다르면 이어하기 거부 · 지금 게임 보존 — 「{refused}」");
            }

            // 4) 옛 저장(형식 3 · 4 · 5 · 6) — 숲 지도. 숲 지도로 읽고 마을 건물에 건물 불, 산불은 항공기를 가졌을 때만 열림.
            using var forest = new GameSession(config, catalog, 4242);
            forest.Grid.Quiet = true;
            GameSnapshot old = forest.Capture();
            int buildingCells = 0;
            for (int y = 0; y < forest.Grid.Height; y++)
                for (int x = 0; x < forest.Grid.Width; x++)
                    if (forest.Grid.GetCell(x, y).fuel == config.BuildingFuel) buildingCells++;
            foreach (int version in new[] { 3, 4, 5, 6 })
                foreach (bool withHeli in new[] { false, true })
                {
                    string oldJson = SerializeOld(old, version, withHeli);
                    LoadResult migrated = SaveService.Parse(oldJson);
                    bool parsed = migrated.Ok && migrated.Snapshot.version == GameSnapshot.CurrentVersion && migrated.Snapshot.world.cityGenerator == 0 && !migrated.Snapshot.buildings.present &&
                        migrated.Snapshot.world.mapKind == (int)MapKind.Forest && migrated.Snapshot.wildfireUnlocked == withHeli &&
                        !oldJson.Contains("\"buildings\"") && !oldJson.Contains("wildfireUnlocked") && !oldJson.Contains("mapKind");
                    if (!parsed)
                    {
                        ok &= Expect(report, false, $"형식 {version}{(withHeli ? " · 헬기" : "")} 읽기 — {migrated.Message}");
                        continue;
                    }
                    using var city = new GameSession(config, catalog, 9, stationStorage: true, airBases: true, cityFires: true);
                    city.Grid.Quiet = true;
                    int alerts = 0;
                    city.WildfireStarted += () => alerts++;
                    city.Apply(migrated.Snapshot, 9);
                    city.Advance(tick, publishReceipt: () => { });
                    BuildingFires villages = city.Buildings;
                    bool applied = city.Grid.Kind == MapKind.Forest && city.City == null && villages != null &&
                        villages.All.Count == buildingCells && buildingCells > 0 &&
                        villages.All.All(b => b.Footprint.width == 1 && b.Height == BuildingHeight.Low) &&
                        villages.BurningCount == 0 && !villages.FirstFirePending &&
                        city.Units.WaterPoints.All(p => !p.IsHydrant) &&
                        city.WildfireUnlocked == withHeli && city.Mission.NaturalIgnitionAllowed == withHeli && alerts == 0;
                    ok &= Expect(report, applied,
                        $"형식 {version}{(withHeli ? " · 헬기 1" : " · 항공기 없음")} → 7: 숲 지도 · 마을 건물 {villages?.All.Count}채(1×1 낮음) · " +
                        $"소화전 없음 · 산불 {(city.WildfireUnlocked ? "열림" : "닫힘")}(알림 {alerts})");

                    if (version != 6 || withHeli) continue;
                    // 옛 숲 지도의 마을에서도 건물 불이 난다.
                    Building first = null;
                    villages.IncidentStarted += incident => first ??= villages.All[incident.Origin];
                    for (int i = 0, n = TicksForMinutes(config, 400f); i < n && first == null; i++)
                        city.Advance(tick, publishReceipt: () => { });
                    ok &= Expect(report, first != null &&
                        city.Grid.GetCell(first.Footprint.xMin, first.Footprint.yMin).fuel == config.BuildingFuel && villages.RandomIgnitions > 0,
                        $"이어간 옛 숲 게임의 마을 집({first?.Footprint.position})에 건물 불이 났다");
                }
            return ok;
        }

        private static string Fingerprint(BuildingFires f)
        {
            var sb = new StringBuilder($"ign{f.TotalIgnited}/ext{f.TotalExtinguished}/col{f.TotalCollapsed}/spr{f.SpreadIgnitions}/rnd{f.RandomIgnitions}" +
                                       $"/veg{f.VegetationIgnitions}/wf{f.WildfireIgnitions}/t{f.ElapsedGameMinutes:F3}|");
            foreach (Building b in f.All)
                if (b.State != BuildingState.Intact || b.Intensity > 0f || b.Incident >= 0)
                    sb.Append($"{b.Id}:{(int)b.State}:{b.Intensity:F4}:{b.MinutesAtFull:F4}:{b.Incident};");
            return sb.ToString();
        }

        private static string IncidentKey(BuildingIncident i) =>
            $"{i.Id}:{i.Origin}:{i.FromWildfire}:{i.StartedGameMinute:F3}:{i.AreaName}:{string.Join(",", i.Buildings)}:" +
            $"{i.Extinguished}:{i.Collapsed}";

        /// <summary>현재 스냅샷을 옛 형식 파일로 — 그 형식에 없던 필드(도시 지도 종류 · 산불 열림 · 건물 화재)를 지운다.</summary>
        private static string SerializeOld(GameSnapshot current, int version, bool withHeli)
        {
            GameSnapshot copy = JsonUtility.FromJson<GameSnapshot>(JsonUtility.ToJson(current));
            copy.version = version;
            copy.wildfireUnlocked = false;
            // 형식 7 이하의 항공 기지 번호 공간(5~) — 2026-12-14 차고 8곳으로 9~가 됐다.
            int shift = FireStation.FirstAirStation - FireStation.LegacyFirstAirStation;
            foreach (AirStationRecord record in copy.profile.airStations) if (record.id >= FireStation.FirstAirStation) record.id -= shift;
            foreach (AircraftHomeRecord home in copy.profile.aircraftHomes) if (home.station >= FireStation.FirstAirStation) home.station -= shift;
            copy.buildings = new BuildingFiresState();
            copy.profile.levels.RemoveAll(e => PlayerProfile.IsAircraftItem((UpgradeKind)e.kind));
            if (withHeli) copy.profile.levels.Add(new LevelEntry { kind = (int)UpgradeKind.LightHeli, name = "LightHeli", level = 1 });
            string json = JsonUtility.ToJson(copy);
            json = json.Replace(",\"mapKind\":0", "").Replace(",\"wildfireUnlocked\":false", "")
                       .Replace(",\"buildings\":" + JsonUtility.ToJson(new BuildingFiresState()), "");
            return json;
        }
    }
}
