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
        /// 도시 조작(2026-12-14) 화면 검사 · 캡처 — <c>-m1selftest city-control</c>.
        /// ① 일시정지하면 불꽃 · 연기 · 마을 차와 사람 · 장비 위치가 그대로(카메라는 움직인다) · 다시 흐르면 움직인다 · 배속 상한.
        /// </summary>
        private IEnumerator VerifyCityControl(Action<bool, string> check)
        {
            ignoreCursorOcclusion = true;
            StartNewGame();
            SetSituationTipsDisabled(true);
            BuildingFires fires = session.Buildings;
            CityLayout city = session.City;
            check(fires != null && city != null, "도시 지도");
            if (fires == null || city == null) yield break;
            fires.ScheduleFirstFire(-1f);
            Vector2Int hq = unitManager.Station.Cell;

            // ── ① 일시정지 ────────────────────────────────────────────────
            Building burning = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low &&
                    Vector2.Distance(b.Center, hq) is > 18f and < 40f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).First();
            fires.IgniteForTest(burning);
            fires.SetIntensityForTest(burning, 70f);
            // 숲 칸 하나에도 불(땅 불꽃 · 연기) — 도시 밖 가장 가까운 탈 수 있는 칸.
            Vector2Int forest = Enumerable.Range(0, grid.Height).SelectMany(y => Enumerable.Range(0, grid.Width).Select(x => new Vector2Int(x, y)))
                .Where(c => !grid.InCityCell(c.x, c.y) && grid.GetCell(c.x, c.y).fuelAmount > 0f && !grid.IsRoad(c.x, c.y) && grid.GetCell(c.x, c.y).state == CellState.Unburnt)
                .OrderBy(c => Vector2.Distance(c, city.Center)).First();
            grid.TryIgnite(forest.x, forest.y);
            // 소방차 한 대를 멀리 보내 두고 달리는 중에 멈춘다(그려진 자리 · 틱 사이 보간도 멈춰야 한다).
            unitManager.SelectOnly(unitManager.Trucks[0]);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(burning.Center), useRoads: true);
            paused = false;
            timeScaleIndex = 0;
            zoomVisibleCells = 36f;
            CenterCameraOn(Vector2Int.FloorToInt(burning.Center));
            yield return new WaitForSecondsRealtime(2.5f);

            paused = true;
            yield return null;
            yield return null;
            var before = PauseSnapshot();
            Vector3 cameraBefore = viewCamera.transform.position;
            CenterCameraOn(Vector2Int.FloorToInt(burning.Center) + new Vector2Int(6, 0));   // 카메라 조작은 일시정지 중에도 된다
            yield return new WaitForSecondsRealtime(1.5f);
            var after = PauseSnapshot();
            check(before.anim == after.anim && Math.Abs(before.signature - after.signature) < 1e-6,
                $"일시정지 1.5초 — 표시 시계 {before.anim:F3} → {after.anim:F3} · 불 표현 상태 {before.signature:F4} → {after.signature:F4}");
            // 카메라를 옮기면 화면 밖으로 나간 차 · 사람은 안 그려진다 — 두 번 다 그려진 같은 자리(차/사람 · 슬롯)끼리 댄다.
            var common = before.traffic.Keys.Intersect(after.traffic.Keys).ToList();
            bool trafficFrozen = common.Count > 0 && common.All(k => before.traffic[k] == after.traffic[k]);
            check(trafficFrozen, $"일시정지 — 차 · 사람 {common.Count}명(두 번 다 화면 안) 위치 그대로({(trafficFrozen ? "같음" : "달라짐")})");
            check(before.units.SequenceEqual(after.units), $"일시정지 — 장비 {before.units.Count}대 위치 그대로");
            check((viewCamera.transform.position - cameraBefore).sqrMagnitude > 1f, "일시정지 중에도 카메라는 움직인다");

            paused = false;
            yield return new WaitForSecondsRealtime(1f);
            var resumed = PauseSnapshot();
            var again = after.traffic.Keys.Intersect(resumed.traffic.Keys).ToList();
            check(resumed.anim > after.anim + .5f && again.Any(k => after.traffic[k] != resumed.traffic[k]),
                $"다시 흐르면 움직인다 — 표시 시계 +{resumed.anim - after.anim:F2}초 · 차 · 사람 위치 바뀜");

            // 배속 상한 — 8배속이어도 표시 애니메이션은 상한(4배)까지만.
            timeScaleIndex = 3;
            float animStart = gridRenderer.AnimationTime, realStart = Time.realtimeSinceStartup;
            yield return new WaitForSecondsRealtime(1f);
            float rate = (gridRenderer.AnimationTime - animStart) / (Time.realtimeSinceStartup - realStart);
            check(rate > config.VisualAnimationMaxRate * .8f && rate < config.VisualAnimationMaxRate * 1.1f,
                $"8배속에서 표시 애니메이션 {rate:F2}배(상한 {config.VisualAnimationMaxRate:F0}배)");
            timeScaleIndex = 0;
            paused = true;

            yield return CaptureCityControl(check, burning, hq);
        }

        /// <summary>캡처 다섯 — 물 공급원 점 · 사거리 원 · 건물 외곽선 · 건물 둘레에 나눠 선 소방차 · 모퉁이를 도는 소방차(연속 세 프레임).</summary>
        private IEnumerator CaptureCityControl(Action<bool, string> check, Building burning, Vector2Int hq)
        {
            BuildingFires fires = session.Buildings;
            FireTruck truck = unitManager.Trucks[0];

            // 물 공급원 점 — 소방차를 고른 화면.
            unitManager.SelectOnly(truck);
            zoomVisibleCells = 40f;
            CenterCameraOn(truck.CurrentCell);
            yield return null;
            yield return null;
            check(DrawnWaterMarks > 0, $"소방차를 고르면 30칸 안 물 공급원 점 {DrawnWaterMarks}개");
            yield return CaptureM3Frame("city-control-water-marks", check);

            // 사거리 원 — 가까이.
            zoomVisibleCells = 12f;
            CenterCameraOn(truck.CurrentCell);
            yield return CaptureM3Frame("city-control-range-ring", check);

            // 건물 외곽선 — 고른 소방차 · 마우스를 올린 건물(검사는 커서 대신 건물을 넣는다).
            Building hover = fires.All.Where(b => b.CanIgnite && b != burning && Vector2.Distance(b.Center, truck.Position) < 10f)
                .OrderBy(b => Vector2.Distance(b.Center, truck.Position)).FirstOrDefault();
            hoverBuildingForTest = hover;
            zoomVisibleCells = 20f;
            if (hover != null) CenterCameraOn(Vector2Int.FloorToInt(hover.Center));
            yield return null;
            check(hover != null && gridRenderer.HoverBuilding == hover, "마우스를 올린 건물 외곽선 · 밝히기");
            yield return CaptureM3Frame("city-control-building-hover", check);
            hoverBuildingForTest = null;

            // 건물 둘레에 나눠 선 소방차 셋.
            var three = unitManager.Trucks.Where(t => !t.IsStored || true).Take(3).ToList();
            unitManager.SelectInBox(u => three.Contains(u as FireTruck));
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(burning.Center), useRoads: true);
            paused = false;
            for (float waited = 0f; waited < 40f && three.Any(t => t.Activity is TruckActivity.Moving or TruckActivity.Idle); waited += Time.unscaledDeltaTime)
                yield return null;
            paused = true;
            // 2026-12-18: 같은 20m 칸 안에 11m 간격으로 둘이 설 수 있다(정차 간격 = 차 길이 + 여유) — 「서로 다른 칸」이 아니라 「서로 다른 자리(정차 간격 이상)」를 본다.
            var stands = three.Select(t => t.CurrentCell).ToList();
            float minGapMeters = float.MaxValue;
            for (int i = 0; i < three.Count; i++)
                for (int j = i + 1; j < three.Count; j++)
                    minGapMeters = Mathf.Min(minGapMeters, Vector2.Distance(three[i].Position, three[j].Position) * config.CellSizeMeters);
            float needMeters = config.CityTruckParkSpacingCells * config.CellSizeMeters - 1f;
            check(minGapMeters >= needMeters && three.All(t => t.FocusBuilding == burning),
                $"건물 둘레 서로 다른 자리에 섰다(차 사이 최소 {minGapMeters:F1}m ≥ {needMeters:F1}m) — {string.Join(" ", stands)}");
            zoomVisibleCells = 16f;
            CenterCameraOn(Vector2Int.FloorToInt(burning.Center));
            yield return CaptureM3Frame("city-control-trucks-around-building", check);

            // 모퉁이를 도는 소방차 — 연속 세 프레임.
            FireTruck mover = unitManager.Trucks[3 % unitManager.Trucks.Count];
            unitManager.SelectOnly(mover);
            // 18~30칸 떨어진 도로 칸 중 출발 4칸 뒤에 직각으로 꺾이는 길이 있는 곳.
            var route = new List<Vector2Int>();
            Vector2Int corner = default;
            bool hasCorner = false;
            Vector2Int from = mover.CurrentCell;
            foreach (Vector2Int far in Enumerable.Range(0, grid.Height).SelectMany(y => Enumerable.Range(0, grid.Width).Select(x => new Vector2Int(x, y)))
                         .Where(c => grid.IsRoad(c.x, c.y) && Vector2.Distance(c, from) is > 18f and < 30f)
                         .OrderBy(c => (c.x * 7919 + c.y * 104729) % 9973).Take(40))
            {
                unitManager.CommandAt(grid, far, useRoads: true);
                route = mover.Path.ToList();
                for (int i = 2; i < route.Count && !hasCorner; i++)
                    if (route[i] - route[i - 1] != route[i - 1] - route[i - 2] && Vector2.Distance(route[i - 1], mover.Position) > 4f &&
                        (route[i] - route[i - 1]).sqrMagnitude == 1 && (route[i - 1] - route[i - 2]).sqrMagnitude == 1)
                    { corner = route[i - 1]; hasCorner = true; }
                if (hasCorner) break;
            }
            check(hasCorner, $"모퉁이가 있는 길({route.Count}칸)");
            if (!hasCorner) yield break;
            zoomVisibleCells = 9f;
            CenterCameraOn(corner);
            paused = false;
            timeScaleIndex = 0;
            Vector2 cornerCenter = (Vector2)corner + Vector2.one * .5f;
            for (float waited = 0f; waited < 30f && Vector2.Distance(gridRenderer.InterpolatedPosition(mover), cornerCenter) > .9f; waited += Time.unscaledDeltaTime)
                yield return null;
            var frames = new List<(Vector2 at, float heading)>();
            for (int f = 0; f < 3; f++)
            {
                yield return new WaitForEndOfFrame();
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                string path = System.IO.Path.Combine(SaveService.Directory, $"city-control-corner-{f + 1}.png");
                System.IO.File.WriteAllBytes(path, shot.EncodeToPNG());
                Destroy(shot);
                gridRenderer.TryLastUnitDraw(mover, out Vector2 drawn, out Vector2 nose);
                frames.Add((drawn, Mathf.Atan2(nose.x, nose.y) * Mathf.Rad2Deg));
                yield return null;
            }
            paused = true;
            string line = string.Join(" → ", frames.Select(x => $"({x.at.x:F2},{x.at.y:F2}) {x.heading:F0}°"));
            Debug.Log($"[도시 조작] 모퉁이 연속 세 프레임 {line}");
            check(System.IO.File.Exists(System.IO.Path.Combine(SaveService.Directory, "city-control-corner-3.png")) &&
                  Vector2.Distance(frames[0].at, frames[2].at) > 1e-3f,
                $"모퉁이 연속 세 프레임 캡처 — {line}");
        }

        private (float anim, double signature, Dictionary<(bool, int), Vector2> traffic, List<Vector2> units) PauseSnapshot()
        {
            var samples = new List<VillageTraffic.Sample>();
            gridRenderer.TrafficVisuals?.CollectDrawn(samples);
            var traffic = samples.ToDictionary(s => (s.IsCar, s.Slot), s => s.Position);
            // 도시 v2(2026-12-14)는 마을 교통 대신 도시 교통(신호를 지키는 차 · 보행자)이다 — 같은 자리(차/사람 · 슬롯)로 댄다.
            CityTraffic city = gridRenderer.CityTrafficVisuals;
            if (city.Bound)
            {
                for (int i = 0; i < city.Cars.Count; i++)
                    if (city.Cars[i].Active) traffic[(true, 1000 + i)] = city.Cars[i].Position;
                for (int i = 0; i < city.Walkers.Count; i++)
                    if (city.Walkers[i].Active) traffic[(false, 1000 + i)] = city.Walkers[i].Position;
            }
            return (gridRenderer.AnimationTime, gridRenderer.AnimationSignature(), traffic,
                unitManager.Units.Where(u => !u.Lost).Select(u => gridRenderer.InterpolatedPosition(u)).ToList());
        }
    }
}
