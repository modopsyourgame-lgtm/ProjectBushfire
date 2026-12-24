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
    /// 실행기 18-CrewTune-All(2026-12-24 · claude/crew-tune) — 테스트 모드 켬 · 여름 연차 4 · 1×로 바로 시작.
    /// 낮은 건물 불(세기 50)에 소방차 1대가 끄는 중 · 고층 불(세기 40)에 소방차 2대가 소화전에 이어진 채 끄는 중 · 둘 다 보이는 카메라.
    /// 빌드 자체 검사 <c>-m1selftest city-crewtune-shots</c>는 같은 장면에서 진입 전후의 화살표 · 창문 수증기를 캡처한다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building tuneHouse, tuneTower;

        private void PrepareCrewTuneAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(3, 0, 0);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            Building tower = null, house = null;
            Vector2[] spots = null;   // 고층 차 두 대가 설 자리 — 소화전 호스가 닿고 살수 거리 안인 도로 점
            foreach (Building t in fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 7 && Vector2.Distance(b.Center, hq) > 8f)
                         .OrderBy(b => Vector2.Distance(b.Center, hq)))
            {
                if ((spots = TuneHoseSpots(t, city)) == null) continue;
                house = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low &&
                                             Vector2.Distance(b.Center, t.Center) is > 4f and < 9f && RoadPointsBeside(b).Count >= 4)
                    .OrderBy(b => Vector2.Distance(b.Center, t.Center)).FirstOrDefault();
                if (house == null) continue;
                tower = t;
                break;
            }
            if (tower == null) throw new InvalidOperationException("소화전이 닿는 고층과 가까운 낮은 건물이 없습니다.");
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config))) || !fires.IgniteForTest(house, 1))
                throw new InvalidOperationException("불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 40f);
            fires.SetIntensityForTest(house, 50f);
            fires.RandomFiresEnabled = false;   // 장면을 만드는 동안 다른 불이 안 섞이게
            tuneTower = tower;
            tuneHouse = house;

            var trucks = unitManager.Trucks.ToList();
            for (int t = 0; t < 2; t++)
            {
                trucks[t].TeleportForTest(spots[t]);
                trucks[t].OrderToBuildingPoint(tower, Vector2Int.FloorToInt(spots[t]), spots[t], new List<Vector2Int>(), false);
            }
            unitManager.SelectOnly(trucks[2]);
            unitManager.CommandAt(grid, house.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            bool Ready() => Spraying(trucks[0], tower) && Spraying(trucks[1], tower) && Spraying(trucks[2], house) &&
                            trucks[0].HydrantPoint != null && trucks[1].HydrantPoint != null;
            for (int i = 0; i < 9000 && !Ready(); i++)
            {
                TuneTick(fires);
                for (int t = 0; t < 2; t++)
                    if (trucks[t].HydrantPoint == null && Spraying(trucks[t], tower)) ConnectNearestHydrant(trucks[t]);
            }
            if (!Ready())
                throw new InvalidOperationException($"장면을 못 만들었습니다 — {string.Join(" · ", trucks.Select(q => q.StatusText))} · 소화전 {trucks.Count(q => q.HydrantPoint != null)}");
            fires.RandomFiresEnabled = true;

            float apart = Vector2.Distance(house.Center, tower.Center);
            zoomVisibleCells = Mathf.Clamp(apart * 1.25f + 5f, 11f, 16f);   // 고층 7층 글씨까지 화면 안에
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt((house.Center + tower.Center) * .5f + new Vector2(zoomVisibleCells * .12f, zoomVisibleCells * .03f)));   // 오른쪽 알림 카드 밑으로 안 들어가게
        }

        /// <summary>한 소화전에 호스가 닿고 그 건물에 물이 닿는 서로 안 겹치는 도로 점 둘 — 없으면 null.</summary>
        private Vector2[] TuneHoseSpots(Building b, CityLayout city)
        {
            float range = grid.SprayRangeCells(config) * .95f, connect = config.HydrantConnectCells;
            foreach (Vector2 h in city.Hydrants.Select(c => c + Vector2.one * .5f).Where(c => BuildingFires.DistanceTo(b, c) <= connect + range)
                         .OrderBy(c => BuildingFires.DistanceTo(b, c)))
            {
                var near = HoseSpots(h, connect * .9f).Where(p => grid.ReachesBuilding(p, b, range)).OrderBy(p => Vector2.Distance(p, h)).ToList();
                foreach (Vector2 p in near)
                {
                    int other = near.FindIndex(q => Vector2.Distance(p, q) > .6f);
                    if (other >= 0) return new[] { p, near[other] };
                }
            }
            return null;
        }

        private void TuneTick(BuildingFires fires)
        {
            if (tuneTower.IsBurning) fires.SetIntensityForTest(tuneTower, 40f);
            if (tuneHouse.IsBurning) fires.SetIntensityForTest(tuneHouse, 50f);
            foreach (FireTruck q in unitManager.Trucks) q.RefillForTest();
            TickOnce(config.TickInterval);
        }

        private bool CrewTuneAllReady(BuildingFires fires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 3 &&
            fires is { BurningCount: >= 2 } && tuneTower is { IsBurning: true, HighRise: true } && tuneHouse is { IsBurning: true, HighRise: false } &&
            unitManager.Trucks.Count(q => q.HydrantPoint != null) >= 2;

        /// <summary>자체 검사 동안 불 세기와 물을 붙든다 — 화살표는 세기가 아니라 증감 속도라 그대로 읽힌다.</summary>
        private void TunePin(BuildingFires fires)
        {
            if (tuneTower.IsBurning) fires.SetIntensityForTest(tuneTower, 40f);
            if (tuneHouse.IsBurning) fires.SetIntensityForTest(tuneHouse, 50f);
            foreach (FireTruck q in unitManager.Trucks) q.RefillForTest();
        }

        private IEnumerator TunePlay(BuildingFires fires, float seconds, Func<bool> until = null)
        {
            paused = false;
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end && !(until?.Invoke() ?? false))
            {
                TunePin(fires);
                yield return null;
            }
            paused = true;
        }

        /// <summary>건물을 화면 왼쪽에 둔다 — 불 글씨가 오른쪽 알림 카드 밑으로 안 들어가게. forward는 화면 위쪽으로 당기는 비율(높은 층 글씨).</summary>
        private IEnumerator TuneCapture(string name, Building b, float zoom, float yaw, float right, float forward, Action<bool, string> check)
        {
            zoomVisibleCells = zoom;
            cameraYaw = yaw;
            Vector3 shift = Quaternion.Euler(0f, yaw, 0f) * new Vector3(zoom * right, 0f, zoom * forward);
            CenterCameraOn(Vector2Int.FloorToInt(b.Center + new Vector2(shift.x, shift.z)));
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureM3Frame(name, check);
        }

        private IEnumerator VerifyCrewTuneShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareCrewTuneAll(); }
            catch (Exception e) { check(false, "실행기 18 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            BuildingFires fires = session.Buildings;
            paused = false;
            check(CrewTuneAllReady(fires), $"실행기 18 — 소방차 {unitManager.Trucks.Count} · 소화전 {unitManager.Trucks.Count(q => q.HydrantPoint != null)} · 불 {fires.BurningCount}");
            yield return TunePlay(fires, 2f);
            yield return CaptureM3Frame("crewtune-launch", check);   // 실행기 첫 화면 그대로 — 두 불이 다 보이는지
            int houseStep = TrendStep(tuneHouse, config), towerStep = TrendStep(tuneTower, config);
            check(houseStep < 0 && towerStep == 0, $"진입 전 화살표 — 낮은 건물 {houseStep}(▼) · 고층 {towerStep}(–)");
            yield return TuneCapture("crewtune-scene", tuneTower, Mathf.Max(10f, Vector2.Distance(tuneHouse.Center, tuneTower.Center) * 2f), 0f, .2f, 0f, check);

            var trucks = unitManager.Trucks.ToList();
            bool low = unitManager.OrderEnter(grid, trucks[2], tuneHouse, out string lowMessage);
            bool high = unitManager.OrderEnter(grid, trucks[0], tuneTower, out string highMessage);
            check(low && high, $"진입 — {lowMessage} · {highMessage}");
            yield return TunePlay(fires, 25f, () => unitManager.CrewTeamsWorking(tuneHouse) > 0 && unitManager.CrewTeamsWorking(tuneTower) > 0);
            yield return TunePlay(fires, 2.5f);
            houseStep = TrendStep(tuneHouse, config);
            towerStep = TrendStep(tuneTower, config);
            check(unitManager.CrewTeamsWorking(tuneHouse) == 1 && unitManager.CrewTeamsWorking(tuneTower) == 1 && houseStep == -2 && towerStep == -1,
                $"진입 뒤 — 일하는 팀 {unitManager.CrewTeamsWorking(tuneHouse)} · {unitManager.CrewTeamsWorking(tuneTower)} · 화살표 낮은 {houseStep}(▼▼) · 고층 {towerStep}(▼)");
            foreach (float yaw in new[] { 0f, 180f })
            {
                yield return TuneCapture($"crewtune-low-{yaw:0}", tuneHouse, 6f, yaw, .3f, -.05f, check);
                yield return TuneCapture($"crewtune-high-{yaw:0}", tuneTower, 9f, yaw, .12f, .2f, check);
            }
            UserSettings.Current.testMode = false;
        }
    }
}
