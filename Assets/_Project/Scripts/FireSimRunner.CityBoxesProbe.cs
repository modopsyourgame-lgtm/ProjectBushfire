using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        /// <summary>
        /// 도시 화재 후속(2026-12-14) 확인용 캡처 · 화면 검사 — <c>-m1selftest city-boxes</c>. 상자 건물 내려다보기 · 타는 건물과 세기 막대
        /// (가까이 · 중간 · 먼 줌) · 무너진 잔해 · 소방차를 골랐을 때 물 공급원 표시 · 도로로 가는 소방차 경로 · 고층 가림 반투명 ·
        /// 도시를 내려다본 프레임(상자 켜고 끈 비교).
        /// </summary>
        /// <summary>자체 검사는 실제 마우스 자리에 기대지 않는다 — 커서 근처 반투명은 편집기 검사 ⑤가 본다.</summary>
        private bool ignoreCursorOcclusion;

        private IEnumerator VerifyCityBoxes(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            BuildingBoxes boxes = gridRenderer.BuildingBoxRenderer;
            check(fires != null && city != null && boxes.Bound, $"도시 지도 · 상자 건물 프리팹 연결({boxes.Bound})");
            if (fires == null || city == null || !boxes.Bound) yield break;
            fires.ScheduleFirstFire(-1f);
            paused = true;
            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            Vector2Int hq = unitManager.Station.Cell;

            // 1) 도시 내려다보기 — 상자 수 · 프레임(상자 켬 · 끔).
            zoomVisibleCells = 110f;
            CenterCameraOn(center);
            yield return new WaitForSecondsRealtime(.4f);
            yield return new WaitForEndOfFrame();
            check(boxes.DrawnBuildings == fires.All.Count, $"상자 건물 {boxes.DrawnBuildings}/{fires.All.Count}채 · 그리기 {boxes.DrawCalls}번");
            yield return CaptureM3Frame("city-boxes-overview", check);
            float on = 0f, off = 0f;
            yield return MeasureFrames(60, ms => on = ms);
            boxes.Enabled = false;
            yield return MeasureFrames(60, ms => off = ms);
            boxes.Enabled = true;
            Debug.Log($"[상자 건물 프레임] 도시 내려다보기(세로 110칸) — 켬 평균 {on:F2}ms · 끔 {off:F2}ms · 차이 {on - off:+0.00;−0.00}ms · 상자 {fires.All.Count}채");
            check(on > 0f && on < 50f, $"상자 켬 평균 프레임 {on:F2}ms(끔 {off:F2}ms) < 50ms");

            // 2) 타는 고층과 세기 막대 — 가까이 · 중간 · 먼 줌.
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.High && Vector2.Distance(b.Center, hq) > 16f)
                .OrderBy(b => Vector2.Distance(b.Center, city.Center)).First();
            fires.IgniteForTest(tower);
            fires.SetIntensityForTest(tower, 72f);
            for (int i = 0; i < 30; i++) TickOnce(config.TickInterval);
            foreach (var (zoom, name) in new[] { (18f, "near"), (48f, "mid"), (130f, "far") })
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
                yield return new WaitForSecondsRealtime(.5f);
                yield return null;
                yield return new WaitForEndOfFrame();
                if (name == "far")
                    check(DrawnBuildingFireIcons >= 1 && DrawnBuildingFireBars == 0, $"먼 줌: 타는 건물에 빨간 불 아이콘({DrawnBuildingFireIcons}개)");
                else
                    check(DrawnBuildingFireBars >= 1 && NarrowestBuildingFireBar >= BuildingBoxes.MinBarWidthPixels,
                        $"{(name == "near" ? "가까이" : "중간")} 줌: 세기 막대 {DrawnBuildingFireBars}개 · 폭 {NarrowestBuildingFireBar:F0}px(≥ 60) · 「불 세기 {tower.Intensity:F0}」");
                yield return CaptureM3Frame($"city-boxes-fire-{name}", check);
            }
            fires.SetIntensityForTest(tower, 0f);

            // 3) 무너진 잔해.
            Building house = fires.All.First(b => b.CanIgnite && b.Height == BuildingHeight.High && city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential &&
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
            yield return new WaitForSecondsRealtime(.4f);
            check(house.State == BuildingState.Collapsed && BuildingBoxes.HeightMeters(house, config) <= config.BuildingRubbleHeightMeters + .01f,
                $"무너진 고층 → 높이 {BuildingBoxes.HeightMeters(house, config):F0}m 잔해");
            yield return CaptureM3Frame("city-boxes-rubble", check);

            // 4) 소방차를 골랐을 때 물 공급원 — 반경 30칸 안만 크게, 가장 가까운 하나에 진한 테두리.
            FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
            unitManager.SelectOnly(truck);
            OrderGroundPoint(hq + new Vector2Int(14, 0), useRoads: true);
            for (int i = 0; i < 600 && (truck.IsStored || truck.Path.Count > truck.PathIndex); i++) TickOnce(config.TickInterval);
            unitManager.SelectOnly(truck);
            zoomVisibleCells = 48f;
            CenterCameraOn(Vector2Int.FloorToInt(truck.Position));
            yield return new WaitForSecondsRealtime(.4f);
            yield return new WaitForEndOfFrame();
            var marks = gridRenderer.LastWaterSourceMarks;
            int shown = marks.Count;
            int nearest = marks.Count(m => m.Nearest);
            int outside = marks.Count(m => Vector2.Distance(m.Center, truck.Position) > config.WaterSourceShowRadiusCells);
            check(shown > 0 && nearest == 1 && outside == 0, $"소방차 선택: 반경 안 물 공급원 {shown}개만 작은 점 · 진한 테두리 {nearest}개 · 반경 밖 {outside}개");
            yield return CaptureM3Frame("city-boxes-water-sources", check);

            // 5) 도로로 가는 소방차 경로 — 도시 반대편 건물 불로 보낸다.
            Building far = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && city.InCity(b.Footprint.x, b.Footprint.y))
                .OrderByDescending(b => Vector2.Distance(b.Center, truck.Position)).First(b => Vector2.Distance(b.Center, city.Center) < city.Radius - 12f);
            fires.IgniteForTest(far);
            fires.SetIntensityForTest(far, 30f);
            unitManager.SelectOnly(truck);
            OrderGroundPoint(far.Footprint.position, useRoads: true);
            for (int i = 0; i < 12; i++) TickOnce(config.TickInterval);
            int blocked = truck.Path.Skip(truck.PathIndex).Count(c => grid.VehicleBlockedAt(c.x, c.y));
            zoomVisibleCells = 90f;
            CenterCameraOn(Vector2Int.FloorToInt((truck.Position + far.Center) * .5f));
            yield return new WaitForSecondsRealtime(.4f);
            check(truck.Path.Count > 0 && blocked == 0, $"도로로 가는 경로 {truck.Path.Count - truck.PathIndex}칸 · 도로 밖 칸 {blocked}");
            yield return CaptureM3Frame("city-boxes-road-route", check);
            fires.SetIntensityForTest(far, 0f);

            // 6) 고층 가림 반투명 — 고른 소방차를 초고층 바로 뒤(카메라에서 보면)에 세운다.
            Building superTall = fires.All.First(b => b.Height == BuildingHeight.SuperTall);
            cameraYaw = 0f;
            // 초고층 바로 북쪽(카메라에서 보면 뒤)의 도로 칸에 세운다 — 그 자리로 이동 명령을 줘서 다른 목적지로 안 떠나게.
            Vector2Int road = Enumerable.Range(superTall.Footprint.yMax, 6)
                .SelectMany(y => Enumerable.Range(superTall.Footprint.xMin - 2, superTall.Footprint.width + 4).Select(x => new Vector2Int(x, y)))
                .Where(c => !grid.VehicleBlockedAt(c.x, c.y) && !grid.IsWater(c.x, c.y))
                .OrderBy(c => Mathf.Abs(c.x + .5f - superTall.Center.x) + (c.y - superTall.Footprint.yMax)).First();
            Vector2 behind = (Vector2)road + Vector2.one * .5f;
            truck.TeleportForTest(behind);
            truck.SetAnchorForTest(behind);
            truck.OrderMove(road, null, .6f);
            for (int i = 0; i < 3; i++) TickOnce(config.TickInterval);
            unitManager.SelectOnly(truck);
            zoomVisibleCells = 30f;
            CenterCameraOn(Vector2Int.FloorToInt(superTall.Center));
            yield return new WaitForSecondsRealtime(.4f);
            yield return null;
            yield return new WaitForEndOfFrame();
            check(boxes.FadedIds.Contains(superTall.Id), $"고른 소방차를 가리는 초고층이 반투명(반투명 {boxes.FadedBuildings}채)");
            yield return CaptureM3Frame("city-boxes-occlusion", check);
            unitManager.SelectInBox(Vector2.zero, Vector2.zero);
        }

        /// <summary>frames 프레임의 평균 프레임 시간(ms · 실시간).</summary>
        private IEnumerator MeasureFrames(int frames, Action<float> result)
        {
            int vsync = QualitySettings.vSyncCount, target = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;   // 화면 주사율에 묶이면 켬 · 끔이 같게 나온다
            Application.targetFrameRate = -1;
            yield return null;
            float start = Time.realtimeSinceStartup;
            for (int i = 0; i < frames; i++) yield return null;
            result((Time.realtimeSinceStartup - start) * 1000f / frames);
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = target;
        }
    }
}
