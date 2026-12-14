using System;
using System.Collections;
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
        /// 도시 다시 짓기 B1(2026-12-14) 확인용 캡처 · 화면 검사 — <c>-m1selftest city-rebuild</c>. 1920×1080 —
        /// 도시 전체 · 도심 · 주거 · 공업 · 다리 · 차고 후보와 산 차고 · 신호 교차로 · 빨강에 선 일반 차를 지나는 출동 소방차 ·
        /// 건물 불 근접(집 · 고층) · 장비 모델(소방차 · 헬기) · 가까이 · 중간 · 먼 줌의 프레임(모델 켬 · 끔).
        /// </summary>
        private IEnumerator VerifyCityRebuild(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            check(fires != null && city != null && city.GeneratorVersion >= 2, $"새 게임 = 도시 생성기 v2({city?.GeneratorVersion})");
            if (fires == null || city == null || city.GeneratorVersion < 2) yield break;
            fires.ScheduleFirstFire(-1f);   // 찍을 불은 아래에서 놓는다
            paused = false;
            timeScaleIndex = 0;
            Vector2Int center = Vector2Int.FloorToInt(city.Center);
            CityTraffic traffic = gridRenderer.CityTrafficVisuals;
            CityStreets streets = gridRenderer.CityStreetVisuals;
            BuildingBoxes boxes = gridRenderer.BuildingBoxRenderer;

            IEnumerator Shot(string name, Vector2Int at, float zoom, float settle = 1.2f)
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(at);
                yield return new WaitForSecondsRealtime(settle);
                yield return CaptureM3Frame(name, check);
            }

            // 1) 도시 전체 · 구역
            yield return Shot("b1-city-whole", new Vector2Int(grid.Width / 2, grid.Height / 2), 220f);
            check(streets.Built && streets.Vertices > 0 && streets.Signals > 0,
                $"도로 3D 메시 정점 {streets.Vertices:N0} · 신호등 머리 {streets.Signals} · 횡단보도 {streets.CrosswalkCount} · 정지선 {streets.StopLineCount} · 다리 조각 {streets.BridgeDeckCount} · 소품 {streets.Props}");
            yield return Shot("b1-downtown", center, 34f, 2f);
            check(boxes.DrawnModels > 0, $"도심 — 건물 모델 {boxes.DrawnModels}채 · 그리기 {boxes.DrawCalls}번");
            Building Pick(CityZone zone) => fires.All.Where(b => city.ZoneAt(b.Footprint.x, b.Footprint.y) == zone)
                .OrderBy(b => Mathf.Abs(Vector2.Distance(b.Center, city.Center) - city.Radius * .55f)).FirstOrDefault();
            Building home = Pick(CityZone.Residential), plant = Pick(CityZone.Industrial);
            check(home != null && plant != null, "주거 · 공업 구역 건물");
            if (home != null) yield return Shot("b1-residential", Vector2Int.FloorToInt(home.Center), 30f, 2f);
            if (plant != null) yield return Shot("b1-industrial", Vector2Int.FloorToInt(plant.Center), 34f, 2f);

            // 2) 다리 · 차고 후보
            Vector2Int bridge = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                .Where(c => city.IsBridge(c.x, c.y)).OrderBy(c => (c - center).sqrMagnitude).FirstOrDefault();
            check(city.IsBridge(bridge.x, bridge.y), $"다리 칸 {bridge}");
            yield return Shot("b1-bridge", bridge, 16f);
            Vector2Int candidate = city.GarageEntrances.OrderBy(c => (c - center).sqrMagnitude).First();
            yield return Shot("b1-garage-candidate", candidate, 16f);

            // 3) 신호 교차로 — 일반 차 · 보행자
            Intersection signal = city.Intersections.Where(i => i.Signal).OrderBy(i => (i.Cell - center).sqrMagnitude).First();
            yield return Shot("b1-signal", signal.Cell, 9f, 4f);
            check(traffic.DrawnCars > 0 || traffic.DrawnWalkers > 0,
                $"신호 교차로 {signal.Cell} — 일반 차 {traffic.DrawnCars}대 · 보행자 {traffic.DrawnWalkers}명");

            // 4) 출동 소방차가 빨강에 선 일반 차를 지난다 — 간선이 곧게 서쪽에서 들어오는 신호 교차로.
            Vector2Int hqCell = unitManager.Station.Cell;
            Intersection junction = city.Intersections.Where(i => i.Signal && (i.Cell - hqCell).sqrMagnitude > 144).Where(i =>
                    Enumerable.Range(1, 7).All(d => city.RoadClassAt(i.Cell.x - d, i.Cell.y) == RoadClass.Arterial && !grid.IsWater(i.Cell.x - d, i.Cell.y)) &&
                    Enumerable.Range(1, 3).All(d => city.RoadClassAt(i.Cell.x + d, i.Cell.y) == RoadClass.Arterial))
                .OrderBy(i => (i.Cell - center).sqrMagnitude).FirstOrDefault();
            check(junction.Signal, $"서쪽에서 간선이 곧게 들어오는 신호 교차로 {junction.Cell}");
            if (junction.Signal)
            {
                Vector2Int j = junction.Cell;
                float red = -1f;
                for (float t = 0f; t < CityTraffic.Cycle * 2f && red < 0f; t += .05f)
                    if (traffic.LightAt(j, Vector2.right, t) == SignalLight.Red && traffic.LightAt(j, Vector2.right, t - .05f) != SignalLight.Red) red = t;
                zoomVisibleCells = 10f;
                CenterCameraOn(j);
                yield return null;
                traffic.SetClockForTest(red + .2f);
                traffic.SpawnCar(0, j + Vector2Int.left * 2, j + Vector2Int.left, false, .55f, false, .2f);
                yield return new WaitForSecondsRealtime(6f);   // 빨강(18초) 안에 정지선까지 굴러가 선다
                paused = true;
                CityTraffic.Car waiting = traffic.Cars[0];
                FireTruck truck = unitManager.Trucks.First(t => !t.Lost);
                if (truck.IsStored)
                {
                    unitManager.SelectOnly(truck);
                    OrderGroundPoint(j + Vector2Int.left * 6, useRoads: true);
                    for (int i = 0; i < 900 && truck.IsStored; i++) TickOnce(config.TickInterval);
                }
                Vector2 start = j + Vector2Int.left * 5 + new Vector2(.5f, .5f);
                truck.TeleportForTest(start);
                truck.PreviousPosition = start;
                unitManager.SelectOnly(truck);
                int east = Enumerable.Range(2, 6).Where(d => city.RoadClassAt(j.x + d, j.y) == RoadClass.Arterial).DefaultIfEmpty(1).Max();
                OrderGroundPoint(j + Vector2Int.right * east, useRoads: true);
                unitManager.SelectInBox(Vector2.zero, Vector2.zero);
                // 화면에서 달려 들어오게 1배속으로 흘린다(정지 화면에서 순간 이동하면 차 방향이 안 따라온다). 빨강은 아직 10초쯤 남았다.
                paused = false;
                timeScaleIndex = 0;
                for (float waited = 0f; waited < 12f && truck.Position.x < j.x - .2f; waited += Time.unscaledDeltaTime) yield return null;
                paused = true;
                yield return new WaitForSecondsRealtime(.3f);
                SignalLight light = traffic.LightFor(j, Vector2.right);
                check(waiting.Active && waiting.Speed < .02f && light == SignalLight.Red && truck.Position.x >= j.x - .2f,
                    $"빨강({light})에 선 일반 차(속도 {waiting.Speed:F3}) 옆으로 출동 소방차가 교차로에 들어섰다(x {truck.Position.x:F2} · 교차로 {j.x})");
                yield return CaptureM3Frame("b1-dispatch-through-red", check);
                paused = false;
            }

            // 5) 건물 불 근접 — 집 · 고층
            paused = true;
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && city.ZoneAt(b.Footprint.x, b.Footprint.y) == CityZone.Residential)
                .OrderBy(b => Mathf.Abs(Vector2.Distance(b.Center, city.Center) - city.Radius * .5f)).First();
            Building tower = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.High)
                .OrderBy(b => Vector2.Distance(b.Center, city.Center)).First();
            foreach (Building b in new[] { house, tower })
            {
                fires.IgniteForTest(b);
                fires.SetIntensityForTest(b, 72f);
            }
            for (int i = 0; i < 40; i++) TickOnce(config.TickInterval);
            paused = false;
            timeScaleIndex = 0;
            yield return Shot("b1-fire-house", Vector2Int.FloorToInt(house.Center), 12f, 1.5f);
            check(house.IsBurning && DrawnBuildingFireBars >= 1, $"타는 집 — 세기 막대 {DrawnBuildingFireBars}개 · 세기 {house.Intensity:F0}");
            yield return Shot("b1-fire-tower", Vector2Int.FloorToInt(tower.Center), 20f, 1.5f);
            check(tower.IsBurning, $"타는 고층 — 세기 {tower.Intensity:F0}");
            paused = true;
            foreach (Building b in new[] { house, tower }) fires.SetIntensityForTest(b, 0f);
            for (int i = 0; i < 5; i++) TickOnce(config.TickInterval);
            paused = false;

            // 6) 장비 모델 — 소방차 · 차고(산 것) · 헬기와 헬기장
            FireTruck closeTruck = unitManager.Trucks.Where(t => !t.Lost && !t.IsStored).OrderBy(t => (t.Position - (Vector2)center).sqrMagnitude).FirstOrDefault();
            if (closeTruck != null) yield return Shot("b1-equipment-truck", Vector2Int.FloorToInt(closeTruck.Position), 6f);
            ClearIncidentMessages();
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(800000f);
            bool garage = session.TryBuyGarage(candidate, out string garageMessage, allowDuringSeason: true);
            check(garage, $"차고 후보 {candidate} 구매 — 「{garageMessage}」");
            session.RebuildForNewFire();
            yield return Shot("b1-garage-bought", candidate, 14f);
            bool helipad = session.TryBuyAirStation(FireStation.FirstAirStation, out string air);
            ShopItem heli = shopCatalog.Find(UpgradeKind.LightHeli);
            bool bought = heli != null && BuyItem(heli);
            for (int i = 0; i < 3; i++) TickOnce(config.TickInterval);
            Aircraft copter = unitManager.Aircraft.FirstOrDefault(a => a.Kind == AircraftKind.LightHeli);
            check(helipad && bought && copter != null, $"헬기장 · 경헬기 — 「{air}」 「{shopMessage}」");
            if (copter != null) yield return Shot("b1-equipment-heli", Vector2Int.FloorToInt(copter.Position), 8f);

            // 7′) 가까운 줌의 비용 가르기 — 건물 원본 문턱(px)별 프레임 · 원본으로 그린 건물 수.
            zoomVisibleCells = 12f;
            CenterCameraOn(center);
            yield return new WaitForSecondsRealtime(1f);
            foreach (float threshold in new[] { 28f, 60f, 120f, 100000f })
            {
                MeshyLibrary.DetailPixels = threshold;
                yield return new WaitForSecondsRealtime(.3f);
                float ms = 0f;
                yield return MeasureFrames(60, v => ms = v);
                Debug.Log($"[B1 프레임 · 문턱] near · 건물 원본 문턱 {threshold:F0}px — {ms:F2}ms · 원본 {boxes.DetailBatcher.InstancesByLod[0]}채 · 상자 {boxes.ModelBatcher.InstancesByLod[2]}채 · 소품 원본 {streets.PropBatcher.InstancesByLod[0]} · 빌보드 {streets.PropBatcher.InstancesByLod[1]}");
            }
            MeshyLibrary.DetailPixels = MeshyLibrary.DefaultDetailPixels;

            // 7) 프레임 — 가까이 · 중간 · 먼 줌, 모델 켬 · 끔(도시 한가운데)
            ClearIncidentMessages();
            foreach (var (zoom, name) in new[] { (12f, "near"), (48f, "mid"), (220f, "far") })
            {
                zoomVisibleCells = zoom;
                CenterCameraOn(zoom >= 200f ? new Vector2Int(grid.Width / 2, grid.Height / 2) : center);
                yield return new WaitForSecondsRealtime(1f);
                float on = 0f, off = 0f;
                yield return MeasureFrames(90, ms => on = ms);
                int models = boxes.DrawnModels, calls = boxes.DrawCalls;
                double cpuBuildings = gridRenderer.BuildingDrawMs, cpuStreets = gridRenderer.StreetDrawMs;
                if (name == "mid") yield return CaptureM3Frame("b1-models-on-mid", check);
                UnitModels.UseMeshyModels = false;
                boxes.ModelsEnabled = false;
                yield return new WaitForSecondsRealtime(.3f);
                yield return MeasureFrames(90, ms => off = ms);
                if (name == "mid") yield return CaptureM3Frame("b1-models-off-mid", check);
                UnitModels.UseMeshyModels = true;
                boxes.ModelsEnabled = true;
                Debug.Log($"[B1 프레임] {name}(세로 {zoom:F0}칸) — 모델 켬 {on:F2}ms · 끔 {off:F2}ms · 건물 모델 {models}채 · 그리기 {calls}번 · 일반 차 {traffic.DrawnCars} · 보행자 {traffic.DrawnWalkers} · CPU 건물 {cpuBuildings:F2}ms · 도로와 교통 {cpuStreets:F2}ms");
                check(on > 0f && on < 50f, $"{name} 모델 켬 평균 프레임 {on:F2}ms(목표 ≤ 20ms · 끔 {off:F2}ms)");
            }
        }
    }
}
