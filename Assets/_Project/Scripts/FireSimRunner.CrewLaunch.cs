using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 실행기 17-CrewEntry-All(2026-12-23 · claude/crew-entry) — 테스트 모드 켬 · 여름 연차 4 · 1×로 바로 시작.
    /// 낮은 건물 불(세기 40) 앞에 소방차 2대가 막 도착하는 중 · 가까운 고층 불(세기 40)에 소방차 2대가 쏘는 중 · 그 곁에 급수차 1 · 소화전.
    /// 빌드 자체 검사 <c>-m1selftest city-crew-shots</c>는 같은 장면에서 대원 · 급수차 원 · 설 자리 표시 · 터널을 캡처한다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building crewHouse, crewTower;

        private void PrepareCrewAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(4, 0, 1);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);

            var towers = fires.All.Where(b => b.HighRise && b.CanIgnite && Vector2.Distance(b.Center, hq) > 8f && RoadPointsBeside(b).Count >= 6)
                .OrderBy(b => Vector2.Distance(b.Center, hq));
            Building tower = null, house = null;
            foreach (Building t in towers)
            {
                house = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low &&
                                             Vector2.Distance(b.Center, t.Center) is > 4f and < 12f && RoadPointsBeside(b).Count >= 4)
                    .OrderBy(b => Vector2.Distance(b.Center, t.Center)).FirstOrDefault();
                if (house == null) continue;
                tower = t;
                break;
            }
            if (tower == null) throw new InvalidOperationException("고층 · 낮은 건물이 가까이 있는 자리가 없습니다.");
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config))) || !fires.IgniteForTest(house, 1))
                throw new InvalidOperationException("불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 40f);
            fires.SetIntensityForTest(house, 40f);
            fires.RandomFiresEnabled = false;
            crewTower = tower;
            crewHouse = house;

            var trucks = unitManager.Trucks.ToList();
            unitManager.SelectInBox(u => u == trucks[2] || u == trucks[3]);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            for (int i = 0; i < 9000 && !(Spraying(trucks[2], tower) && Spraying(trucks[3], tower)); i++) CrewTick(fires);

            // 급수차 1대 — 고층에 쏘는 소방차 30m 안.
            WaterTender tender = unitManager.WaterTenders[0];
            Vector2 beside = HoseSpots(trucks[2].Position, config.TenderHoseCells * .9f)
                .Where(p => trucks.All(q => Vector2.Distance(q.Position, p) > .55f)).OrderBy(p => Vector2.Distance(p, trucks[2].Position)).DefaultIfEmpty(trucks[2].Position).First();
            tender.TeleportForTest(beside);
            tender.SetAnchorForTest(Vector2.zero);

            // 낮은 건물 — 두 대가 막 도착하는 중.
            unitManager.SelectInBox(u => u == trucks[0] || u == trucks[1]);
            unitManager.CommandAt(grid, house.Footprint.position, useRoads: true);
            // 둘 다 설 자리 44m 안에 들면 멈춘다 — 막 도착하는 중(화면에 둘 다 보인다).
            float Left(FireTruck q) => q.ShownOrderSpot is { } spot ? Vector2.Distance(q.Position, spot) : 0f;
            for (int i = 0; i < 9000 && Mathf.Max(Left(trucks[0]), Left(trucks[1])) > 2.2f; i++) CrewTick(fires);
            unitManager.SelectOnly(trucks[0]);
            fires.RandomFiresEnabled = true;

            zoomVisibleCells = 4f;
            cameraYaw = 0f;
            Vector2 look = trucks[0].ShownOrderSpot ?? trucks[0].Position;
            CenterCameraOn(Vector2Int.FloorToInt(look + new Vector2(0f, -zoomVisibleCells * .1f)));
        }

        private void CrewTick(BuildingFires fires)
        {
            if (crewTower.IsBurning) fires.SetIntensityForTest(crewTower, 40f);
            if (crewHouse.IsBurning) fires.SetIntensityForTest(crewHouse, 40f);
            foreach (FireTruck q in unitManager.Trucks) q.RefillForTest();
            TickOnce(config.TickInterval);
        }

        private static bool Spraying(FireTruck q, Building b) => q.WaterFlowThisTick && q.LastSprayBuildingId == b.Id;

        private bool CrewAllReady(BuildingFires fires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 4 &&
            unitManager.WaterTenders.Count == 1 && fires is { BurningCount: >= 2 } && crewTower is { IsBurning: true, HighRise: true } &&
            crewHouse is { IsBurning: true, HighRise: false };

        /// <summary><c>-m1selftest city-crew-perf</c> — 실행기 17 장면 그대로(대원 · 급수차 원 · 불 둘) 1배속 프레임 중앙값.</summary>
        private IEnumerator VerifyCrewPerf(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareCrewAll(); }
            catch (Exception e) { check(false, "실행기 17 준비 실패: " + e.Message); yield break; }
            paused = false;
            timeScaleIndex = 0;
            BuildingFires fires = session.Buildings;
            float until = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < until && unitManager.Trucks.Count(q => q.Crew.State == CrewState.Spraying) < 2)
            {
                fires.SetIntensityForTest(crewHouse, 40f);
                yield return null;
            }
            check(unitManager.Trucks.Count(q => q.Crew.State == CrewState.Spraying) >= 2, $"대원이 분사 중인 차 {unitManager.Trucks.Count(q => q.Crew.State == CrewState.Spraying)}대");
            yield return new WaitForSecondsRealtime(2f);
            using var capture = new PerfCapture(gridRenderer.Grass);
            yield return CaptureFrames(capture, "crew@1x", 600);
            var one = Summarize(capture.Frames.Where(f => f.Tag == "crew@1x").ToList(), "실행기 17 장면 · 1배속", check);
            capture.WriteCsv(Path.Combine(SaveService.Directory, "crew-perf.csv"));
            check(one.median > 0f && one.median <= 20f, $"1배속 중앙 {one.median:F1}ms ≤ 20ms · P95 {one.p95:F1}ms");
            // 비교 — 같은 장면에서 대원만 태운다(이번 대원 그림의 몫).
            unitManager.CrewDeployEnabled = false;
            foreach (FireTruck q in unitManager.Trucks) q.Recall(grid);
            yield return new WaitForSecondsRealtime(4f);
            yield return CaptureFrames(capture, "nocrew@1x", 600);
            var none = Summarize(capture.Frames.Where(f => f.Tag == "nocrew@1x").ToList(), "실행기 17 장면 · 대원 없음 · 1배속", check);
            check(true, $"대원 그림 몫 — 중앙 {one.median - none.median:+0.0;-0.0}ms (대원 있음 {one.median:F1} · 없음 {none.median:F1})");
            unitManager.CrewDeployEnabled = true;
            UserSettings.Current.testMode = false;
        }

        private IEnumerator VerifyCrewShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareCrewAll(); }
            catch (Exception e) { check(false, "실행기 17 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            paused = false;
            BuildingFires fires = session.Buildings;
            check(CrewAllReady(fires), $"실행기 17 — 소방차 {unitManager.Trucks.Count} · 급수차 {unitManager.WaterTenders.Count} · 불 {fires.BurningCount} · 일시정지 {paused}");
            paused = true;
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureM3Frame("crew17", check);

            var trucks = unitManager.Trucks.ToList();
            FireTruck first = trucks[0];
            paused = false;
            float until = Time.realtimeSinceStartup + 25f;
            while (first.Crew.State != CrewState.Spraying && Time.realtimeSinceStartup < until)
            {
                fires.SetIntensityForTest(crewHouse, 40f);
                yield return null;
            }
            yield return new WaitForSecondsRealtime(1.2f);
            paused = true;
            zoomVisibleCells = 3f;
            CenterCameraOn(Vector2Int.FloorToInt((first.Crew.A + first.Position) * .5f));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("crew-spray-1", check);
            cameraYaw = 90f;
            CenterCameraOn(Vector2Int.FloorToInt(first.Crew.A));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("crew-spray-2", check);
            check(first.Crew.State == CrewState.Spraying, $"대원 2명 분사 — {first.Name} {first.Crew.State} · 그린 대원 {gridRenderer.UnitModels.DrawnCrewMembers}");

            cameraYaw = 180f;   // 문은 길 쪽(북) — 길 쪽에서 본다
            paused = false;
            bool ordered = unitManager.OrderEnter(grid, first, crewHouse, out string message);
            until = Time.realtimeSinceStartup + 10f;
            while (first.Crew.State != CrewState.Entering && Time.realtimeSinceStartup < until) yield return null;
            yield return new WaitForSecondsRealtime(1.5f);
            paused = true;
            zoomVisibleCells = 3.5f;
            CenterCameraOn(Vector2Int.FloorToInt(first.Crew.A));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("crew-enter", check);
            check(ordered && first.Crew.State == CrewState.Entering, $"입구로 뛰어감 — {message} · {first.Crew.State}");

            paused = false;
            yield return new WaitForSecondsRealtime(3f);
            paused = true;
            zoomVisibleCells = 16f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(first.Position));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("crew-normal", check);

            WaterTender tender = unitManager.WaterTenders[0];
            unitManager.SelectOnly(null);
            zoomVisibleCells = 12f;
            CenterCameraOn(Vector2Int.FloorToInt(tender.Position));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("tender-ring", check);
            check(tender.TenderRangeShown, $"급수차 노란 원 — {tender.StatusText}");

            // 설 자리 표시 — 도로 밖을 찍어 보낸다.
            FireTruck second = trucks[1];
            unitManager.SelectOnly(second);
            Vector2 off = second.Position + new Vector2(3.3f, 2.4f);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(off), true, out _, off);
            zoomVisibleCells = 14f;
            CenterCameraOn(Vector2Int.FloorToInt((second.Position + off) * .5f));
            yield return new WaitForSecondsRealtime(.8f);
            yield return CaptureM3Frame("order-spot", check);

            CityLayout.RailStation station = session.City?.RailFreightStation;
            if (station == null) { check(false, "화물역이 없습니다."); yield break; }
            unitManager.SelectOnly(null);
            zoomVisibleCells = 6f;
            cameraYaw = 270f;   // 동쪽에서 서쪽을 — 입구 면이 보이게
            CenterCameraOn(Vector2Int.FloorToInt(station.End + new Vector2(1.2f, 0f)));
            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureM3Frame("tunnel-close", check);
            zoomVisibleCells = 14f;
            cameraYaw = 180f;   // 남쪽 고층 건물이 터널을 가리지 않게 북쪽에서
            CenterCameraOn(Vector2Int.FloorToInt(new Vector2((station.Platform.center.x + station.End.x) * .5f, station.End.y)));
            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureM3Frame("tunnel-station", check);
            zoomVisibleCells = 22f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(new Vector2((station.Platform.center.x + station.End.x) * .5f, station.End.y)));
            yield return new WaitForSecondsRealtime(1.2f);
            yield return CaptureM3Frame("tunnel-top", check);
            UserSettings.Current.testMode = false;
        }
    }
}
