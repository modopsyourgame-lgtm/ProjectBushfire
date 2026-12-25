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
    /// 실행기 20-Aircraft-All(2026-12-25 · claude/aircraft-check) — 테스트 모드 켬 · 여름 연차 5 · 1×로 바로 시작 · 점수 넉넉. 헬기장 3 · 활주로 2 보유,
    /// 경헬기 · 중형 헬기 · 대형 공중급수기 · 스쿠퍼 1대씩 기지에서 대기. 낮은 건물 불 2곳 · 고층 불 1곳 · 도시 밖 산불 1곳. 카메라는 헬기장 가까운 낮은 건물 불.
    /// 빌드 자체 검사 <c>-m1selftest city-aircraft-shots</c>는 같은 장면에서 네 기종을 보내 캡처한다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building airHouse, airHouseTwo, airTower;
        private Vector2Int airWild;

        private void PrepareAircraftAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            fires.RandomFiresEnabled = false;
            PrepareLadderFleet(3, 1);
            mission.Season.ImportState(Season.Fire, 5, 0f);
            session.SyncShopYear();
            profile.Earn(20_000_000f);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            foreach (FireStation site in session.AirSites.ToList())
                if (!session.TryBuyAirStation(site.AirStationId, out string air)) throw new InvalidOperationException(air);
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.Lat, UpgradeKind.Scooper })
                if (!BuyItem(shopCatalog.Find(kind))) throw new InvalidOperationException($"{kind}를 사지 못했습니다.");
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
            if (unitManager.Aircraft.Count != 4) throw new InvalidOperationException($"항공기가 넷이 아닙니다({unitManager.Aircraft.Count}).");

            FireStation pad = unitManager.Aircraft.First(a => a.ScoopsWater).HomeStation;
            var low = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low).OrderBy(b => Vector2.Distance(b.Center, pad.SiteCenter)).ToList();
            airHouse = low.First(b => Vector2.Distance(b.Center, pad.SiteCenter) > 9f);
            airHouseTwo = low.First(b => BuildingFires.DistanceTo(b, airHouse.Center) is > 7f and < 13f);   // 300m 안 — 첫 불을 끄면 여기로
            airTower = fires.All.Where(b => b.CanIgnite && b.HighRise).OrderBy(b => Vector2.Distance(b.Center, airHouse.Center)).First();
            if (!fires.IgniteForTest(airHouse, 1) || !fires.IgniteForTest(airHouseTwo, 1) || !fires.IgniteForTest(airTower, 7)) throw new InvalidOperationException("불을 놓지 못했습니다.");

            airWild = AircraftWildfireCell(city, pad.SiteCenter);
            for (int dx = -2; dx <= 2; dx++) for (int dy = -1; dy <= 1; dy++) grid.TryIgnite(airWild.x + dx, airWild.y + dy);
            for (int i = 0; i < 60; i++) { AirPin(fires); TickOnce(config.TickInterval); }
            fires.RandomFiresEnabled = true;

            unitManager.SelectOnly(null);
            zoomVisibleCells = 24f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(airHouse.Center));
        }

        /// <summary>도시 밖(어느 건물에서도 12칸 넘게) 불이 잘 붙는 숲 — 헬기장에서 가장 가까운 곳.</summary>
        private Vector2Int AircraftWildfireCell(CityLayout city, Vector2 from, bool nearRoad = false)
        {
            Vector2Int best = default;
            float bestDistance = float.MaxValue;
            for (int y = 14; y < grid.Height - 14; y++)
                for (int x = 14; x < grid.Width - 14; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), from);
                    if (d >= bestDistance || city.NearCity(x, y, 12f)) continue;
                    bool forest = true;
                    for (int k = -8; k <= 8 && forest; k++)
                        forest = grid.GetCell(x + k, y).fuel is { Flammable: true, FuelAmount: >= 15f } && grid.GetCell(x + k, y).fuel != config.BuildingFuel;
                    if (!forest) continue;
                    if (nearRoad)   // 소방차 물도 닿게 — 도로에서 5~8칸
                    {
                        float road = float.MaxValue;
                        for (int oy = -8; oy <= 8; oy++) for (int ox = -8; ox <= 8; ox++) if (grid.IsRoad(x + ox, y + oy)) road = Mathf.Min(road, Mathf.Sqrt(ox * ox + oy * oy));
                        if (road is < 5f or > 8f) continue;
                    }
                    best = new Vector2Int(x, y);
                    bestDistance = d;
                }
            if (bestDistance == float.MaxValue) throw new InvalidOperationException("산불을 놓을 숲을 찾지 못했습니다.");
            return best;
        }

        private void AirPin(BuildingFires fires)
        {
            foreach (Building b in new[] { airHouse, airHouseTwo, airTower }) if (b is { IsBurning: true }) fires.SetIntensityForTest(b, b == airTower ? 45f : 70f);
        }

        private bool AircraftAllReady(BuildingFires fires) =>
            mission.Season.IsFireSeason && !paused && timeScaleIndex == 0 && UserSettings.Current.testMode && unitManager.Aircraft.Count == 4 &&
            unitManager.Aircraft.All(a => a.AtBase && a.Activity == AircraftActivity.Idle) && fires is { BurningCount: >= 3 } &&
            airHouse.IsBurning && airHouseTwo.IsBurning && airTower.IsBurning && grid.BurningCount > 0;

        // ── 캡처 ──────────────────────────────────────────────────────────

        /// <summary>until이 참이 될 때까지 실제 화면으로 돌리고 그 프레임에서 멈춘다. each = 매 프레임(카메라 따라가기).</summary>
        private IEnumerator AirPlay(float seconds, Func<bool> until, Action each = null)
        {
            paused = false;
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end && !until())
            {
                AirPin(session.Buildings);
                each?.Invoke();
                yield return null;
            }
            paused = true;
        }

        private void AirCamera(Vector2 at, float zoom, float yaw)
        {
            zoomVisibleCells = zoom;
            cameraYaw = yaw;
            CenterCameraOn(Vector2Int.FloorToInt(at));
        }

        private Vector2 DrawnCell(Aircraft craft) => gridRenderer.TryBodyWorldCenter(craft, out Vector3 world)
            ? new Vector2(world.x, world.z) / config.CellSizeMeters : craft.Position;

        private IEnumerator AirShot(string name, Vector2 at, float zoom, float yaw, Action<bool, string> check)
        {
            AirCamera(at, zoom, yaw);
            paused = true;
            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureM3Frame(name, check);
        }

        private IEnumerator VerifyAircraftShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareAircraftAll(); }
            catch (Exception e) { check(false, "실행기 20 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            BuildingFires fires = session.Buildings;
            fires.RandomFiresEnabled = false;
            paused = false;
            check(AircraftAllReady(fires), $"실행기 20 — 항공기 {unitManager.Aircraft.Count} · 건물 불 {fires.BurningCount} · 산불 칸 {grid.BurningCount}");
            yield return AirPlay(2f, () => false);
            yield return CaptureM3Frame("aircraft-launch", check);

            Aircraft light = unitManager.Aircraft.First(a => a.Kind == AircraftKind.LightHeli), medium = unitManager.Aircraft.First(a => a.Kind == AircraftKind.MediumHeli);
            Aircraft lat = unitManager.Aircraft.First(a => a.Kind == AircraftKind.Lat), scooper = unitManager.Aircraft.First(a => a.Kind == AircraftKind.Scooper);

            // 기지
            yield return AirShot("aircraft-helipad", light.HomeStation.SiteCenter, 16f, 30f, check);
            yield return AirShot("aircraft-runway", lat.HomeStation.SiteCenter, 26f, 30f, check);
            int n = 0;
            foreach (FireStation site in session.AirSites)
                if (site != light.HomeStation && site != lat.HomeStation) yield return AirShot($"aircraft-base-{++n}", site.SiteCenter, site.Kind == StationKind.Runway ? 26f : 16f, 30f, check);

            // 고층 불에 헬기 — 안내
            unitManager.SelectOnly(light);
            ReportUnitOrder(OrderGroundPoint(airTower.Footprint.position, useRoads: true));
            check(unitManager.AirRefusal != null && light.AtBase, $"고층 불 안내 「{unitManager.AirRefusal}」");
            yield return AirShot("aircraft-highrise-refusal", airTower.Center, 14f, 0f, check);

            // 낮은 건물에 물 붓기
            foreach (Aircraft heli in new[] { light, medium })
            {
                unitManager.SelectOnly(heli);
                ReportUnitOrder(OrderGroundPoint(airHouse.Footprint.position, useRoads: true));
                int serial = heli.DropSerial;
                AirCamera(airHouse.Center + new Vector2(0f, 2.5f), 14f, 0f);
                OpenHudStation(heli.HomeStation.AirStationId, focus: false);
                yield return AirPlay(60f, () => heli.DropSerial > serial);
                yield return AirPlay(.45f, () => false);
                check(heli.DropSerial > serial, $"{heli.Name} 낮은 건물에 투하");
                yield return CaptureM3Frame($"aircraft-{(heli == light ? "light" : "medium")}-drop", check);
                yield return AirPlay(.5f, () => false);
                yield return CaptureM3Frame($"aircraft-{(heli == light ? "light" : "medium")}-drop2", check);
                // 강에서 물 푸기
                yield return AirPlay(60f, () => heli.Activity == AircraftActivity.Scooping && heli.LoadFraction > .3f && heli.LoadFraction < .9f);
                yield return AirShot($"aircraft-{(heli == light ? "light" : "medium")}-scoop", DrawnCell(heli), 7f, 20f, check);
                if (heli != light) heli.OrderEmergencyRetreat(grid, config);
            }
            yield return AirPlay(60f, () => light.LoadFraction > .95f);

            // 도심 가장 높은 건물 위로
            Building tallest = fires.All.OrderByDescending(b => gridRenderer.BuildingBoxRenderer.ShapeOf(b, fires, session.City, gridRenderer.SurfaceHeightAtGrid, gridRenderer.transform.localToWorldMatrix).Bounds.size.y).First();
            Vector2 side = (tallest.Center - light.HomePosition).normalized;
            light.OrderDrop(Vector2Int.FloorToInt(tallest.Center));   // 지나쳐 가면 한 프레임에 몇 칸씩 움직여 화면 밖에서 찍힌다 — 탑 위에서 멈춘다
            light.Position = light.PreviousPosition = tallest.Center - side * 30f;
            yield return AirPlay(20f, () => Vector2.Distance(DrawnCell(light), tallest.Center) < 1f);
            check(Vector2.Distance(DrawnCell(light), tallest.Center) < 6f && gridRenderer.TryBodyWorldCenter(light, out Vector3 over), "도심 가장 높은 건물 위를 지난다");
            yield return AirShot("aircraft-over-tower", tallest.Center, 16f, 40f, check);
            yield return AirShot("aircraft-over-tower-low", tallest.Center + new Vector2(0f, 5f), 14f, 0f, check);
            light.OrderEmergencyRetreat(grid, config);

            // 산불에 대형 공중급수기
            List<Vector2Int> line = LineCells(airWild + new Vector2Int(-12, 1), airWild + new Vector2Int(12, 1));
            unitManager.SelectOnly(lat);
            OpenHudStation(lat.HomeStation.AirStationId, focus: false);
            ReportUnitOrder(unitManager.CommandAerialLine(grid, line, out _));
            AirCamera(airWild, 34f, 0f);
            int from = lat.DropSerial;
            yield return AirPlay(60f, () => lat.DropSerial >= from + 12);
            yield return CaptureM3Frame("aircraft-lat-drop", check);
            yield return AirPlay(.4f, () => false);
            yield return CaptureM3Frame("aircraft-lat-drop2", check);
            check(lat.DropSerial > from, "대형 공중급수기가 산불에 뿌렸다");

            // 스쿠퍼 — 뿌리고 강을 스친다
            unitManager.SelectOnly(scooper);
            ReportUnitOrder(unitManager.CommandAerialLine(grid, line, out _));
            from = scooper.DropSerial;
            yield return AirPlay(60f, () => scooper.DropSerial >= from + 8);
            yield return CaptureM3Frame("aircraft-scooper-drop", check);
            yield return AirPlay(90f, () => scooper.IsSkimming && scooper.LoadFraction > .3f);
            check(scooper.IsSkimming, "스쿠퍼가 강을 스친다");
            yield return AirShot("aircraft-scooper-skim", DrawnCell(scooper), 9f, 30f, check);
            yield return AirShot("aircraft-scooper-skim-far", DrawnCell(scooper), 24f, 0f, check);
            UserSettings.Current.testMode = false;
        }
    }
}
