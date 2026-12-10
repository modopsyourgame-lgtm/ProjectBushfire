using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyStationAcquisition(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            profile.Earn(200000f);
            FireStation garage = session.GarageSites.First(site => site.HasGarageAccess);
            FireStation helipad = session.AirSites.First(site => site.Kind == StationKind.Helipad);
            FireStation runway = session.AirSites.First(site => site.Kind == StationKind.Runway);
            FireStation[] sites = { garage, helipad, runway };
            var allSites = session.StationSites.Select(site => (site.Kind, site.Cell)).ToArray();
            float dt = config.TickInterval;

            int helipadId = helipad.AirStationId;
            bool refused = !session.TryBuyTruckForStation(1, out _) &&
                session.AssignTruck(0, 1, allowDuringSeason: true) == TruckAssignmentResult.Invalid &&
                !session.TryBuyAircraft(UpgradeKind.LightHeli, helipadId, out _) &&
                HudStation(1) == null && HudStation(helipadId) == null &&
                unitManager.Stations.Count == 1 && unitManager.Aircraft.Count == 0 &&
                !unitManager.StoredTrucksAt(garage).Any() &&
                !ReturnHudTruck(unitManager.Trucks[0], garage) && ReturnHudStationTrucks(1) == 0;
            check(refused, "인수 전 기지에 배정·출동·보관·귀소 불가");

            var draws = new List<(FireStation station, Mesh mesh, Material material, Matrix4x4 matrix, int slot)>();
            var original = new Dictionary<FireStation, (Mesh mesh, Material material, Matrix4x4 matrix, int slot)[]>();
            var outlines = new List<FireStation>();
            gridRenderer.UnitModels.StationDrawAudit = draws;
            gridRenderer.StationOutlineAudit = outlines;
            try
            {
                foreach (bool acquired in new[] { false, true })
                {
                    if (acquired)
                    {
                        float before = profile.Points;
                        int cost = sites.Sum(site => profile.PriceOf(site.FacilityItem));
                        bool purchased = session.TryBuyGarage(garage.Cell, out string garageReceipt, allowDuringSeason: true) &&
                            session.TryBuyAirStation(helipadId, out _) && session.TryBuyAirStation(runway.AirStationId, out _);
                        check(purchased && garageReceipt.Contains("인수") && profile.Points == before - cost,
                            "차고·헬기장·활주로 인수 및 기존 비용");
                        if (!purchased) yield break;
                        check(unitManager.Stations.Count == 1 && unitManager.Aircraft.Count == 0,
                            "인수 표시 즉시 반영, 기존 편성 반영 시점 유지");
                    }

                    foreach ((int width, int height) in new[] { (1280, 720), (1440, 900) })
                    {
                        Screen.SetResolution(width, height, FullScreenMode.Windowed);
                        float deadline = Time.realtimeSinceStartup + 10f;
                        while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                            yield return null;
                        check(Screen.width == width && Screen.height == height, $"{width}×{height} 해상도");

                        foreach (FireStation site in sites)
                        {
                            draws.Clear();
                            outlines.Clear();
                            FocusOnGarage(site);
                            yield return null;
                            yield return new WaitForEndOfFrame();

                            var rendered = draws.Where(draw => draw.station == site)
                                .Select(draw => (draw.mesh, draw.material, draw.matrix, draw.slot)).Distinct()
                                .OrderBy(draw => draw.slot).ToArray();
                            check(rendered.Length > 0 && outlines.Contains(site) == acquired,
                                $"{width}×{height} {site.Kind} 메시 표시 및 내 기지 테두리 ({acquired})");
                            if (!acquired) original[site] = rendered;
                            else check(original[site].SequenceEqual(rendered), $"{site.Kind} 인수 전후 메시·재질·행렬 동일");

                            bool labeled = TryGetStationLabel(site, out Rect label, StoredStationLabelWidth);
                            check(labeled && label.width == StoredStationLabelWidth && label.yMin >= HudTopRect.yMax &&
                                label.yMax <= HudBottomRect.yMin && !label.Overlaps(HudScoreRect), $"{site.Kind} 이름표 배치");
                            if (!acquired && labeled)
                            {
                                Vector2 screen = new(label.center.x, Screen.height - label.center.y);
                                bool activeHit = TryGetStationMapHit(screen, label.center, includeCandidates: false, out _);
                                check(!activeHit && StationAcquisitionLabel(site).StartsWith("인수 가능", StringComparison.Ordinal),
                                    $"{site.Kind} 인수 가격 표시 및 일반 기지 클릭 제외");
                                if (!site.IsAirStation)
                                    check(TryGetStationMapHit(screen, label.center, includeCandidates: true, out var candidate) && candidate == site,
                                        "기존 후보지 선택에서 차고 클릭 유지");
                            }
                            if (width == 1440)
                                CaptureGarageCheck($"station-acquisition-{site.Kind}-{(acquired ? "after" : "before")}.png");
                        }
                    }
                }
            }
            finally
            {
                gridRenderer.UnitModels.StationDrawAudit = null;
                gridRenderer.StationOutlineAudit = null;
            }

            bool assigned = session.AssignTruck(0, 1, allowDuringSeason: true) == TruckAssignmentResult.Assigned &&
                session.TryBuyAircraft(UpgradeKind.LightHeli, helipadId, out _);
            check(assigned, "인수 후 소방차와 항공기 배정 가능");
            if (!assigned) yield break;
            RebuildForNewFire();
            check(allSites.SequenceEqual(session.StationSites.Select(site => (site.Kind, site.Cell))), "편성 재구성 전후 기지의 지도 위치 유지");
            FireTruck truck = unitManager.Trucks[0];
            Aircraft heli = unitManager.Aircraft.FirstOrDefault(craft => craft.Kind == AircraftKind.LightHeli);
            FireStation home = HudStation(1);
            check(home != null && home.Cell == garage.Cell && truck.StorageStation == home && truck.IsStored &&
                heli is { AtBase: true } && heli.HomeStation.AirStationId == helipadId, "인수 기지에 장비 보관");
            if (home == null || heli == null) yield break;

            unitManager.SelectOnly(truck);
            var road = new Vector2Int(garage.Cell.x < grid.Width / 2 ? grid.Width - 3 : 2, garage.Cell.y);
            unitManager.CommandAt(grid, road, useRoads: true);
            for (int i = 0; i < 80; i++) unitManager.Tick(dt, grid);
            check(!truck.IsStored && ReturnHudTruck(truck, home), "인수 차고 소방차 출동과 귀소");
            for (int i = 0; i < 1200 && !truck.IsStored; i++) unitManager.Tick(dt, grid);
            check(truck.IsStored, "귀소한 소방차가 차고에 다시 보관됨");

            unitManager.SelectOnly(heli);
            var away = new Vector2Int(helipad.Cell.x < grid.Width / 2 ? grid.Width - 3 : 2, helipad.Cell.y);
            unitManager.CommandAt(grid, away, useRoads: true);
            for (int i = 0; i < 1200 && heli.AtBase; i++) unitManager.Tick(dt, grid);
            FireStation unowned = session.AirSites.First(site => !OwnsStationSite(site));
            check(!heli.AtBase && !ReturnStationAircraft(heli, unowned) && ReturnStationAircraft(heli, heli.HomeStation) &&
                heli.Activity == AircraftActivity.Returning, "인수 헬기장 출격 및 소속 기지 귀소");
        }
    }
}
