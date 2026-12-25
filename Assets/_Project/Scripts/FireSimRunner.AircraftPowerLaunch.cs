using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 21-AircraftPower-All(2026-12-26 · claude/aircraft-power) — 테스트 모드 켬 · 여름 연차 5 · 1×. 네 기종 1대씩과 소방차 3대(게임의 기본 보유라 2대로 못 줄인다)가 기지에서 대기,
    /// 도시 밖 산불 1곳(중간 · 높음 불이 섞임 · 도로 가까이) · 낮은 건물 불 1곳. 카메라는 산불.
    /// 자체 검사 <c>-m1selftest city-aircraftpower-shots</c>가 같은 장면에서 투하 글씨 · 카드 · 선 투하 뒤의 산불을 찍는다.
    /// </summary>
    public partial class FireSimRunner
    {
        private void PrepareAircraftPowerAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            PrepareLadderFleet(2, 0);
            mission.Season.ImportState(Season.Fire, 5, 0f);
            session.SyncShopYear();
            profile.Earn(20_000_000f);
            UserSettings.Current.testMode = true;
            foreach (FireStation site in session.AirSites.ToList())
                if (!session.TryBuyAirStation(site.AirStationId, out string air)) throw new InvalidOperationException(air);
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.Lat, UpgradeKind.Scooper })
                if (!BuyItem(shopCatalog.Find(kind))) throw new InvalidOperationException($"{kind}를 사지 못했습니다.");
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            if (unitManager.Aircraft.Count != 4) throw new InvalidOperationException($"항공기가 넷이 아닙니다({unitManager.Aircraft.Count}).");

            airHouseTwo = airTower = null;
            FireStation pad = unitManager.Aircraft.First(a => a.ScoopsWater).HomeStation;
            airHouse = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low).OrderBy(b => Vector2.Distance(b.Center, pad.SiteCenter))
                .First(b => Vector2.Distance(b.Center, pad.SiteCenter) > 9f);
            if (!fires.IgniteForTest(airHouse, 1)) throw new InvalidOperationException("건물 불을 놓지 못했습니다.");

            airWild = AircraftWildfireCell(city, pad.SiteCenter, nearRoad: true);
            for (int dx = -4; dx <= 4; dx++) for (int dy = -2; dy <= 2; dy++) grid.TryIgnite(airWild.x + dx, airWild.y + dy);
            for (int i = 0; i < 60; i++) { AirPin(fires); TickOnce(config.TickInterval); }
            // 이 숲은 그대로 두면 거의 다 높음 · 극한이라, 시작 불만 중간 · 높음으로 섞는다(새로 붙는 불은 게임 그대로).
            float[] mix = { 1200f, 4200f, 2400f, 5600f };
            int n = 0;
            for (int y = 0; y < grid.Height; y++) for (int x = 0; x < grid.Width; x++)
                if (grid.GetCell(x, y).state is CellState.Burning or CellState.Igniting) grid.SetPeakIntensityForTest(x, y, mix[n++ % mix.Length]);
            fires.RandomFiresEnabled = true;

            unitManager.SelectOnly(null);
            zoomVisibleCells = 34f;
            cameraYaw = 0f;
            CenterCameraOn(airWild);
        }

        private bool AircraftPowerReady(BuildingFires fires) =>
            mission.Season.IsFireSeason && !paused && timeScaleIndex == 0 && UserSettings.Current.testMode && unitManager.Aircraft.Count == 4 &&
            unitManager.Aircraft.All(a => a.AtBase && a.Activity == AircraftActivity.Idle) && unitManager.Trucks.Count(t => t is not LadderTruck) >= 2 && airHouse.IsBurning && grid.BurningCount > 20;

        private IEnumerator VerifyAircraftPowerShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareAircraftPowerAll(); }
            catch (Exception e) { check(false, "실행기 21 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            session.Buildings.RandomFiresEnabled = false;
            paused = false;
            check(AircraftPowerReady(session.Buildings), $"실행기 21 — 항공기 {unitManager.Aircraft.Count} · 소방차 {unitManager.Trucks.Count} · 산불 칸 {grid.BurningCount}");
            yield return AirPlay(1.5f, () => false);
            yield return CaptureM3Frame("power-launch", check);

            foreach (AircraftKind kind in new[] { AircraftKind.LightHeli, AircraftKind.MediumHeli, AircraftKind.Scooper, AircraftKind.Lat })
            {
                Aircraft craft = unitManager.Aircraft.First(a => a.Kind == kind);
                unitManager.SelectOnly(craft);
                OpenHudStation(craft.HomeStation.AirStationId, focus: false);
                AirCamera(airWild, 34f, 0f);
                int serial = craft.LastAirResult.Serial;
                if (craft.UsesLine) ReportUnitOrder(unitManager.CommandAerialLine(grid, LineCells(airWild + new Vector2Int(-9, 0), airWild + new Vector2Int(9, 0)), out _));
                else ReportUnitOrder(OrderGroundPoint(airWild + new Vector2Int(kind == AircraftKind.LightHeli ? -4 : 4, 2), useRoads: true));
                yield return AirPlay(60f, () => craft.LastAirResult.Serial != serial);
                paused = false;
                yield return null;
                yield return null;
                paused = true;
                yield return CaptureM3Frame($"power-{kind}-text".ToLowerInvariant(), check);
                Aircraft.AirResult result = craft.LastAirResult;
                check(result.Serial != serial && DrawnAirDropTexts > 0, $"{craft.Name} — 투하 글씨 「{AirDropResultText(result)}」(물 맞은 불 {result.Hit}칸) · 카드 {craft.WildfireCellsOut}칸");
                yield return AirPlay(2.6f, () => false);
                yield return CaptureM3Frame($"power-{kind}-after".ToLowerInvariant(), check);
                check(DrawnAirDropTexts == 0, "2초 뒤 글씨가 사라진다");
                if (!craft.UsesLine || craft.IsScooper) craft.OrderEmergencyRetreat(grid, config);
            }
            OpenShopTab(EquipmentTab.Air);
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureM3Frame("power-shop", check);
            UserSettings.Current.testMode = false;
        }
    }
}
