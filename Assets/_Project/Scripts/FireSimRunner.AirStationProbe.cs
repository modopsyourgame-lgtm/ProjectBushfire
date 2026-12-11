using System;
using System.Collections;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyAirStationHud(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            profile.Earn(2000000);
            session.SyncShopYear();
            check(!BuyItem(session.Catalog.Find(UpgradeKind.Lat)) && shopMessage == "활주로가 필요합니다.",
                "활주로 없는 장비 상점 구매 거부");
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            check(!BuyItem(session.Catalog.Find(UpgradeKind.LightHeli)) && shopMessage == "헬기장이 필요합니다.",
                "헬기장 없는 장비 상점 구매 거부");
            foreach (FireStation garage in session.GarageSites)
                check(session.TryBuyGarage(garage.Cell, out _, allowDuringSeason: true), $"기존 차고 {garage.Cell}");
            foreach (FireStation site in session.AirSites)
                check(session.TryBuyAirStation(site.AirStationId, out _), $"{site.AirStationName} 후보지 구매");
            int helipad = FireStation.FirstAirStation, runway = helipad + FireStation.HelipadSiteCount;
            bool aircraftReady = session.TryBuyAircraft(UpgradeKind.LightHeli, helipad, out _) &&
                session.TryBuyAircraft(UpgradeKind.MediumHeli, helipad, out _) &&
                BuyItem(session.Catalog.Find(UpgradeKind.Lat)) && session.TryBuyAircraft(UpgradeKind.Scooper, runway, out _);
            check(aircraftReady, "헬기장과 활주로의 구매 배정 준비");
            if (!aircraftReady) yield break;
            RebuildForNewFire();
            check(StationReadyCount(helipad) == 2 && StationReadyCount(runway) == 2, "항공 시설별 대기 대수");

            Aircraft lat = null;
            foreach (Aircraft candidate in unitManager.Aircraft)
                if (candidate.Kind == AircraftKind.Lat) { lat = candidate; break; }
            check(lat != null && unitManager.Stations.Count == 5, "항공기와 차고 편성을 독립적으로 유지");
            if (lat == null) yield break;
            check(!HeadquartersPanelUnit(lat) && HeadquartersPanelUnit(unitManager.Crews[0]),
                "본부 장비 목록에 기지 소속 항공기 대신 대원이 나온다");
            lat.Position += Vector2.one * 20f;
            unitManager.SelectOnly(lat);
            check(BuildUiCommands().Exists(command => command.Name.StartsWith("귀소", StringComparison.Ordinal)),
                "항공기 선택에서 명령 칸 귀소 표시");
            ReturnHudSelection();
            check(lat.Activity == AircraftActivity.Returning && lat.HomeStation.AirStationId == runway, "하단 귀소는 소속 활주로로 복귀");

            foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720) })
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                float deadline = Time.realtimeSinceStartup + 10f;
                while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline) yield return null;
                check(Screen.width == width && Screen.height == height, $"{width}×{height} 해상도");
                BuildUiBases();
                Rect zone = UiCardZoneRect();
                check(uiBases.Contains(helipad) && uiBases.Contains(runway) && zone.width > 200f && HudBottomRect.Contains(zone.min) &&
                      HudBottomRect.Contains(zone.max - Vector2.one * .01f),
                    $"{width}×{height} 기지 탭에 헬기장 · 활주로가 있고 탭 · 카드 구역이 바 안에 있다 (탭 {uiBases.Count}개)");
                auditHudText = true;
                hudTextCount = hudEllipsisCount = 0;
                hudTextError = null;
                foreach (int station in new[] { helipad, runway })
                {
                    OpenHudStation(station, focus: true);
                    yield return null;
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    CaptureGarageCheck($"air-station-{station}-{width}x{height}.png");
                    check(openedStation == station, $"열린 기지 패널 · {StationName(station)}");
                }
                OpenShop();
                SetEquipmentTab(EquipmentTab.Stations);
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                CaptureGarageCheck($"air-base-shop-{width}x{height}.png");
                check(hudTextCount > 100 && hudTextError == null,
                    $"{width}×{height} 글자 맞춤과 말줄임표 · {hudTextCount}칸 · {hudTextError}");
                CloseShop();
                paused = true;
            }
            auditHudText = false;
        }
    }
}
