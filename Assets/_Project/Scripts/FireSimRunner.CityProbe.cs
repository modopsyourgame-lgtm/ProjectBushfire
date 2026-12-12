using System;
using System.Collections;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 도시 화재 1단계 Windows 자체 검사(2026-12-12). <c>-m1selftest city-winter</c> — ⑨ 겨울 건물 불과 16배속 자동 해제.
    /// 실제 러너(배속 · 알림 · 상단 바 단추)를 그대로 쓴다.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyCityWinter(Action<bool, string> check)
        {
            StartNewGame();
            check(session.CityFires && session.Buildings != null, "도시 화재 규칙으로 새 게임");
            mission.BeginOffSeason();
            RebuildForNewFire();
            BuildingFires fires = session.Buildings;
            foreach (Building b in fires.All.Where(b => b.IsBurning).ToList()) fires.SetIntensityForTest(b, 0f);
            paused = false;
            ClearIncidentMessages();

            int winterButton = timeScaleOptions.Length;
            SelectPlaybackSpeed(winterButton);
            check(InWinter && !WinterFastForwardBlocked && CurrentTimeScale == WinterFastForward, $"불이 없는 겨울에는 16배속 (배속 {CurrentTimeScale:F0})");

            Vector2Int hq = unitManager.Station.Cell;
            Building target = fires.All.First(b => b.CanIgnite && b.Height == BuildingHeight.Low &&
                Vector2.Distance(b.Center, hq) > 20f && Vector2.Distance(b.Center, hq) < 45f);
            int noticesBefore = placementNotices.Count;
            fires.IgniteForTest(target);
            check(CurrentTimeScale == 1f && !winterFastForwardSelected && timeScaleIndex == 0,
                $"16배속 중 건물에 불이 나면 1배속으로 (배속 {CurrentTimeScale:F0})");
            check(placementNotices.Count == noticesBefore + 1 && placementNotices[^1].Text == WinterFastForwardStoppedText,
                $"1배속으로 돌아왔다는 알림 「{(placementNotices.Count > 0 ? placementNotices[^1].Text : "")}」");

            toastText = "";
            SelectPlaybackSpeed(winterButton);
            check(CurrentTimeScale == 1f && WinterFastForwardBlocked && toastText == WinterFastForwardBlockedText,
                $"불이 타는 동안은 16배속을 못 고른다 — 「{toastText}」");

            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(target.Center));
            fires.SetIntensityForTest(target, 70f);
            for (int i = 0; i < 30; i++) TickOnce(config.TickInterval);
            yield return new WaitForSecondsRealtime(.6f);
            yield return null;
            yield return new WaitForEndOfFrame();
            check(DrawnBuildingFireBars >= 1, $"겨울 건물 불 위에 세기 막대 ({DrawnBuildingFireBars}개)");
            yield return CaptureM3Frame("city-winter-fire", check);

            fires.SetIntensityForTest(target, 0f);
            check(!WinterFastForwardBlocked, "불이 꺼지면 다시 고를 수 있다");
            SelectPlaybackSpeed(winterButton);
            check(CurrentTimeScale == WinterFastForward, $"끈 뒤 16배속 (배속 {CurrentTimeScale:F0})");
        }

        /// <summary>
        /// 도시 화재 1단계 확인용 캡처 — <c>-m1selftest city-shots</c>. 도시 전체 · 도심 · 주택가 · 숲 경계 · 타는 건물과 세기 막대 ·
        /// 무너진 건물 · 소화전과 급수 중인 소방차 · 산불 시작 알림. (겨울 건물 불은 <c>city-winter</c>가 찍는다.)
        /// </summary>
        private IEnumerator VerifyCityShots(Action<bool, string> check)
        {
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            check(fires != null && city != null, "도시 지도 · 건물 화재");
            if (fires == null || city == null) yield break;
            fires.ScheduleFirstFire(-1f);   // 찍을 불은 아래에서 놓는다
            paused = true;

            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            zoomVisibleCells = 220f;
            CenterCameraOn(new Vector2Int(grid.Width / 2, grid.Height / 2));
            yield return CaptureM3Frame("city-overview", check);

            zoomVisibleCells = 90f;
            CenterCameraOn(center + new Vector2Int(Mathf.RoundToInt(city.Radius * .6f), 0));
            yield return CaptureM3Frame("city-boundary", check);

            Vector2Int hq = unitManager.Station.Cell;
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.High && Vector2.Distance(b.Center, hq) > 16f)
                .OrderBy(b => Vector2.Distance(b.Center, city.Center)).First();
            fires.IgniteForTest(tower);
            fires.SetIntensityForTest(tower, 70f);
            zoomVisibleCells = 24f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
            for (int i = 0; i < 30; i++) TickOnce(config.TickInterval);
            yield return new WaitForSecondsRealtime(.6f);
            yield return null;
            yield return new WaitForEndOfFrame();
            check(tower.IsBurning && DrawnBuildingFireBars >= 1, $"타는 고층 건물 위 세기 막대 ({DrawnBuildingFireBars}개 · 세기 {tower.Intensity:F0})");
            yield return CaptureM3Frame("city-building-fire", check);
            fires.SetIntensityForTest(tower, 0f);

            Building house = fires.All.First(b => b.CanIgnite && b.Height == BuildingHeight.Low && city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential &&
                Vector2.Distance(b.Center, hq) > 40f);
            fires.IgniteForTest(house);
            fires.SetIntensityForTest(house, 100f);
            for (int i = 0; i < 2000 && house.State != BuildingState.Collapsed; i++)
            {
                TickOnce(config.TickInterval);
                foreach (Building other in fires.All.Where(b => b.IsBurning && b != house).ToList()) fires.SetIntensityForTest(other, 0f);
            }
            zoomVisibleCells = 20f;
            CenterCameraOn(Vector2Int.FloorToInt(house.Center));
            yield return new WaitForSecondsRealtime(.3f);
            check(house.State == BuildingState.Collapsed, "세기 100으로 30게임분 — 무너진 집");
            yield return CaptureM3Frame("city-collapsed", check);

            // 본부 차고에 든 차는 「급수」 대상이 아니다 — 먼저 도로로 내보낸 뒤 물을 비우고 명령 칸 「급수」를 누른다.
            FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
            unitManager.SelectOnly(truck);
            OrderGroundPoint(hq + new Vector2Int(14, 0), useRoads: true);
            for (int i = 0; i < 600 && truck.IsStored; i++) TickOnce(config.TickInterval);
            truck.DrainForTest();
            toastText = "";
            unitManager.SelectOnly(truck);
            RefillHudSelection();
            check(!truck.IsStored && toastText != "급수할 소방차가 없습니다", $"명령 칸 「급수」로 가까운 소화전에 보냈다 — 「{toastText}」");
            for (int i = 0; i < 4000 && truck.Activity != TruckActivity.Refilling; i++) TickOnce(config.TickInterval);
            for (int i = 0; i < 5; i++) TickOnce(config.TickInterval);
            WaterPoint at = unitManager.WaterPoints.OrderBy(p => Vector2.Distance(p.Center, truck.Position)).First();
            zoomVisibleCells = 16f;
            CenterCameraOn(Vector2Int.FloorToInt(truck.Position));
            yield return new WaitForSecondsRealtime(.3f);
            check(truck.Activity == TruckActivity.Refilling && at.IsHydrant, $"소화전에서 급수 중인 소방차(물 {truck.Water:F0}L)");
            yield return CaptureM3Frame("city-hydrant-refill", check);
            unitManager.SelectInBox(Vector2.zero, Vector2.zero);

            ClearIncidentMessages();
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(500000f);
            bool helipad = session.TryBuyAirStation(FireStation.FirstAirStation, out string air);
            ShopItem heli = shopCatalog.Find(UpgradeKind.LightHeli);
            bool bought = heli != null && BuyItem(heli);
            check(helipad && bought, $"헬기장 · 경헬기 구매 — 「{air}」 「{shopMessage}」");
            TickOnce(config.TickInterval);
            zoomVisibleCells = 60f;
            CenterCameraOn(center);
            yield return new WaitForSecondsRealtime(.3f);
            check(bought && session.WildfireUnlocked && GuidanceVisible &&
                placementNotices.Any(n => n.Text == WildfireStartGuidance), "헬기를 사면 산불 시작 알림과 안내");
            yield return CaptureM3Frame("city-wildfire-start", check);
        }
    }
}
