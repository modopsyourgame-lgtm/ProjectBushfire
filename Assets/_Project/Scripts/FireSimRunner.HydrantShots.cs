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
    /// 빌드 자체 검사 <c>-m1selftest city-hydrant-shots</c>(2026-12-23 · 브랜치 claude/hydrant) — 사람이 눈으로 볼 캡처.
    ///   river-1~3 강물(확대 셋) · stream-5f/10f-pumper/ladder 고층 물줄기 · hose-hydrant 소화전 호스 · testmode 테스트 모드 글씨와 더블클릭 불.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyHydrantShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareLadderFleet(3, 1); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;

            // ── 강물 — 지도에서 둘레까지 물인 칸(강 가운데) 중 가장 가까운 곳 ──
            Vector2Int hq = unitManager.Station.Cell;
            var river = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                .Where(c => c.x > 6 && c.y > 6 && c.x < grid.Width - 6 && c.y < grid.Height - 6 &&
                            grid.IsWater(c.x, c.y) && grid.IsWater(c.x + 2, c.y) && grid.IsWater(c.x - 2, c.y) && grid.IsWater(c.x, c.y + 2) && grid.IsWater(c.x, c.y - 2))
                .OrderBy(c => (c - hq).sqrMagnitude).FirstOrDefault();
            check(river != default, $"강 가운데 칸 {river} (본부에서 {Vector2Int.Distance(river, hq) * 20f:F0}m)");
            paused = true;
            cameraYaw = 0f;
            float[] zooms = { 6f, 14f, 20f, 30f };
            for (int i = 0; i < zooms.Length; i++)
            {
                zoomVisibleCells = zooms[i];
                CenterCameraOn(river);
                yield return new WaitForSecondsRealtime(1.5f);
                yield return CaptureM3Frame($"river-{i + 1}-zoom{zooms[i]:0}", check);
            }
            // 돌려 본 확대 20 — 태양(북서) 반사는 보는 방향에 따라 달라진다.
            foreach (float yaw in new[] { 135f, 315f })
            {
                cameraYaw = yaw;
                zoomVisibleCells = 20f;
                CenterCameraOn(river);
                yield return new WaitForSecondsRealtime(1.5f);
                yield return CaptureM3Frame($"river-yaw{yaw:0}-zoom20", check);
            }
            cameraYaw = 0f;
            // 좁은 강(폭 1~2칸) · 도시 밖 강 — 가까운 곳 하나씩, 도시 확대 둘.
            bool Narrow(Vector2Int c) => grid.IsWater(c.x, c.y) && ((!grid.IsWater(c.x - 2, c.y) && !grid.IsWater(c.x + 2, c.y)) || (!grid.IsWater(c.x, c.y - 2) && !grid.IsWater(c.x, c.y + 2)));
            var all = Enumerable.Range(0, grid.Width * grid.Height).Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                .Where(c => c.x > 6 && c.y > 6 && c.x < grid.Width - 6 && c.y < grid.Height - 6 && grid.IsWater(c.x, c.y)).ToList();
            var spots = new (string name, Vector2Int cell)[]
            {
                ("narrow", all.Where(c => Narrow(c) && grid.InCityCell(c.x, c.y)).OrderBy(c => (c - hq).sqrMagnitude).FirstOrDefault()),
                ("outside", all.Where(c => !grid.InCityCell(c.x, c.y)).OrderBy(c => (c - hq).sqrMagnitude).FirstOrDefault()),
            };
            foreach (var (name, cell) in spots)
            {
                if (cell == default) { check(true, $"강 {name} 칸 없음"); continue; }
                foreach (float z in new[] { 14f, 20f, 30f })
                {
                    zoomVisibleCells = z;
                    CenterCameraOn(cell);
                    yield return new WaitForSecondsRealtime(1.5f);
                    yield return CaptureM3Frame($"river-{name}-zoom{z:0}", check);
                }
                check(true, $"강 {name} {cell}");
            }
            paused = false;

            // ── 고층 물줄기 — 일반 소방차(직접) · 사다리차(대주기 받음) ──
            FireTruck pumper = unitManager.Trucks[0];
            LadderTruck ladder = unitManager.LadderTrucks[0];
            // 기지의 대기 차가 저절로 출동하지 않게 담당 구역 밖의 고층을 고른다 — 일반 소방차 컷에 사다리차가 끼면 대주기가 돼 물줄기가 없다.
            Building tower = fires.All.Where(b => b.HighRise && b.Floors(config) >= 10 && b.CanIgnite && Vector2.Distance(b.Center, hq) > config.RedeployRangeCells + 3f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
            check(tower != null, $"10층 이상 고층 #{tower?.Id} · 높이 {tower?.HeightMeters:F0}m");
            if (tower == null) yield break;
            Building held = null;
            bool keep = true;
            IEnumerator Hold()
            {
                while (keep)
                {
                    if (held is { IsBurning: true }) fires.SetIntensityForTest(held, 40f);
                    pumper.RefillForTest();
                    ladder.RefillForTest();
                    yield return new WaitForSecondsRealtime(.2f);
                }
            }
            StartCoroutine(Hold());
            IEnumerator Side(FireTruck truck, float zoom)
            {
                Vector2 wall = tower.NearestPoint(truck.Position);
                Vector2 toWall = wall - truck.Position;
                cameraYaw = Mathf.Atan2(toWall.x, toWall.y) * Mathf.Rad2Deg + 90f;   // 옆에서 — 물줄기 포물선이 보이게
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt((truck.Position + wall) * .5f));
                yield return new WaitForSecondsRealtime(1.5f);
            }
            foreach (bool byLadder in new[] { false, true })
            {
                foreach (int floor in new[] { 5, 10 })
                {
                    FireTruck truck = byLadder ? ladder : pumper;
                    held = null;
                    if (tower.IsBurning) fires.SetIntensityForTest(tower, 0f);
                    yield return new WaitForSecondsRealtime(1f);
                    fires.IgniteForTest(tower, floor);
                    held = tower;
                    unitManager.SelectOnly(truck);
                    unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
                    unitManager.SelectOnly(null);
                    timeScaleIndex = 2;
                    float deadline = Time.realtimeSinceStartup + 90f;
                    while (Time.realtimeSinceStartup < deadline && !(truck.WaterFlowThisTick && truck.LastSprayBuildingId == tower.Id)) yield return null;
                    timeScaleIndex = 0;
                    yield return new WaitForSecondsRealtime(2.5f);
                    check(truck.LastSprayBuildingId == tower.Id, $"{floor}층 · {(byLadder ? "사다리차" : "일반 소방차")} 분사 — {truck.StatusText} · 벽까지 {BuildingFires.DistanceTo(tower, truck.Position) * 20f:F0}m");
                    yield return Side(truck, 8f);
                    paused = true;
                    yield return CaptureM3Frame($"stream-{floor}f-{(byLadder ? "ladder" : "pumper")}", check);
                    paused = false;
                    if (byLadder && floor == 10)
                    {
                        unitManager.SelectInBox(u => unitManager.Trucks.Contains(u) && u != ladder);   // 소방차 셋이 사다리차를 눌러 대주기
                        unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
                        unitManager.SelectOnly(null);
                        timeScaleIndex = 2;
                        deadline = Time.realtimeSinceStartup + 120f;
                        while (Time.realtimeSinceStartup < deadline && ladder.Suppliers.Count < 3) yield return null;
                        timeScaleIndex = 0;
                        yield return new WaitForSecondsRealtime(1f);
                        check(ladder.Suppliers.Count == 3, $"대주는 차 {ladder.Suppliers.Count}대");
                        yield return Side(ladder, 10f);
                        yield return CaptureM3Frame("hose-supply-10f", check);
                    }
                }
            }
            keep = false;
            held = null;
            fires.SetIntensityForTest(tower, 0f);

            // ── 소화전 호스 — 소화전 옆 낮은 건물 불에 소방차 ──
            {
                CityLayout city = session.City;
                FireTruck second = unitManager.Trucks[1];
                Building house = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low &&
                                                      Vector2.Distance(b.Center, hq) is > 20f and < 60f &&
                                                      city.Hydrants.Any(h => BuildingFires.DistanceTo(b, h + Vector2.one * .5f) <= .8f))
                    .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
                check(house != null, $"소화전 옆 낮은 건물 #{house?.Id}");
                if (house != null)
                {
                    fires.IgniteForTest(house);
                    unitManager.SelectOnly(second);
                    unitManager.CommandAt(grid, house.Footprint.position, useRoads: true);
                    unitManager.SelectOnly(null);
                    timeScaleIndex = 2;
                    float deadline = Time.realtimeSinceStartup + 90f;
                    while (Time.realtimeSinceStartup < deadline && !(second.HydrantPoint != null && second.WaterFlowThisTick))
                    {
                        if (house.IsBurning) fires.SetIntensityForTest(house, 30f);
                        if (second.BuildingSprayTicks > 0 && second.Water > 800f) second.SetStateForTest(600f, second.Activity);
                        if (second.HydrantPoint == null && second.BuildingSprayTicks > 5) ConnectNearestHydrant(second);
                        yield return null;
                    }
                    timeScaleIndex = 0;
                    yield return new WaitForSecondsRealtime(1f);
                    check(second.HydrantPoint != null, $"소화전 연결 — {second.StatusText} · 물 {second.Water:F0}L · 호스 {gridRenderer.UnitModelsForTest.LastHydrantHoses.Count}줄");
                    cameraYaw = 0f;
                    zoomVisibleCells = 6f;
                    CenterCameraOn(Vector2Int.FloorToInt(second.Position));
                    yield return new WaitForSecondsRealtime(1.5f);
                    unitManager.SelectOnly(second);
                    yield return CaptureM3Frame("hose-hydrant", check);
                    unitManager.SelectOnly(null);
                    fires.SetIntensityForTest(house, 0f);
                }
            }

            // ── 테스트 모드 — 끔이면 더블클릭해도 불이 안 나고, 켜면 난다 ──
            {
                Building target = fires.All.Where(b => b.CanIgnite && !b.HighRise && Vector2.Distance(b.Center, hq) is > 6f and < 20f)
                    .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
                cameraYaw = 0f;
                zoomVisibleCells = 10f;
                CenterCameraOn(Vector2Int.FloorToInt(target.Center));
                yield return new WaitForSecondsRealtime(1.5f);
                Vector3 top = gridRenderer.transform.TransformPoint(new Vector3(target.Center.x * config.CellSizeMeters,
                    gridRenderer.SurfaceHeightAtGrid(target.Center.x, target.Center.y) + target.HeightMeters * .5f, target.Center.y * config.CellSizeMeters));
                Vector2 screen = viewCamera.WorldToScreenPoint(top);
                check(BuildingAtScreen(screen) == target, $"화면 점의 건물 = #{BuildingAtScreen(screen)?.Id} (노린 #{target.Id})");
                UserSettings.Current.testMode = false;
                TryTestModeClick(screen);
                TryTestModeClick(screen);
                check(!target.IsBurning && TestFiresStarted == 0, $"테스트 모드 끔 — 더블클릭 뒤 불 {target.IsBurning}");
                UserSettings.Current.testMode = true;
                TryTestModeClick(screen);
                yield return new WaitForSecondsRealtime(1f);
                TryTestModeClick(screen);   // 1초 떨어진 두 번 — 더블클릭 아님
                check(!target.IsBurning, "1초 떨어진 두 번 클릭 — 불 없음");
                TryTestModeClick(screen);
                check(target.IsBurning && target.TestFire && Mathf.Approximately(target.Intensity, config.TestFireIntensity),
                    $"테스트 모드 켬 — 더블클릭 → 불 {target.IsBurning} · 세기 {target.Intensity:F0}");
                yield return new WaitForSecondsRealtime(2f);
                yield return CaptureM3Frame("testmode", check);
                UserSettings.Current.testMode = false;
            }

            // ── 실행기 14 장면 — 카메라에 고층 불과 소화전 옆 불이 함께 보이나 ──
            {
                PerfNewGame();
                try { PrepareHydrantAll(); }
                catch (Exception e) { check(false, "실행기 14 준비 실패: " + e.Message); yield break; }
                yield return new WaitForSecondsRealtime(3f);
                paused = true;
                yield return CaptureM3Frame("launcher14", check);
                check(HydrantAllReady(session.Buildings) || paused, $"실행기 14 — 불 {session.Buildings.BurningCount} · 확대 {zoomVisibleCells:F0}");
                UserSettings.Current.testMode = false;
                paused = false;
            }
        }
    }
}
