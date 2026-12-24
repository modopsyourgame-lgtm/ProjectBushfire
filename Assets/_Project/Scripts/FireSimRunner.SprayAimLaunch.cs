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
    /// 실행기 19-SprayAim-All(2026-12-25 · claude/spray-aim) — 테스트 모드 켬 · 여름 연차 4 · 1×로 바로 시작. 고층 불에 소방차 2대(길을 따라
    /// 비스듬히) · 낮은 건물 불에 소방차 1대 · 다른 고층 불에 사다리차 1대가 쏘는 중 · 카메라는 첫 고층 불.
    /// 빌드 자체 검사 <c>-m1selftest city-sprayaim-shots</c>는 같은 장면에 돌출 건물 불을 더해 물줄기가 닿는 곳과 불 글씨 자리를 캡처한다.
    /// </summary>
    public partial class FireSimRunner
    {
        private Building aimTower, aimHouse, aimLadderTower;

        private void PrepareSprayAimAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(3, 1, 0);
            UserSettings.Current.testMode = true;   // StartNewGame이 끈 뒤에 켠다
            CityLayout city = session.City ?? throw new InvalidOperationException("도시 지도가 아닙니다.");
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            var towers = fires.All.Where(b => b.HighRise && b.CanIgnite && b.Floors(config) >= 8 && Vector2.Distance(b.Center, hq) > 8f)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).ToList();
            Building tower = null, house = null, second = null;
            Vector2[] spots = null;
            foreach (Building t in towers)
            {
                if ((spots = DiagonalSpots(t, city)) == null) continue;
                house = fires.All.Where(b => b.CanIgnite && !b.HighRise && b.Height == BuildingHeight.Low &&
                                             Vector2.Distance(b.Center, t.Center) is > 4f and < 9f && RoadPointsBeside(b).Count >= 4)
                    .OrderBy(b => Vector2.Distance(b.Center, t.Center)).FirstOrDefault();
                if (house == null) continue;
                second = towers.Where(b => b != t && Vector2.Distance(b.Center, t.Center) is > 6f and < 30f && Vector2.Distance(b.Center, house.Center) > 5f)
                    .OrderBy(b => Vector2.Distance(b.Center, t.Center)).FirstOrDefault();
                if (second == null) continue;
                tower = t;
                break;
            }
            if (tower == null) throw new InvalidOperationException("장면을 놓을 고층 · 낮은 건물이 없습니다.");
            if (!fires.IgniteForTest(tower, Mathf.Min(7, tower.Floors(config))) || !fires.IgniteForTest(house, 1) ||
                !fires.IgniteForTest(second, Mathf.Min(8, second.Floors(config))))
                throw new InvalidOperationException("불을 놓지 못했습니다.");
            fires.RandomFiresEnabled = false;   // 장면을 만드는 동안 다른 불이 안 섞이게
            aimTower = tower;
            aimHouse = house;
            aimLadderTower = second;
            AimPin(fires);

            var trucks = unitManager.Trucks.ToList();
            for (int t = 0; t < 2; t++)
            {
                trucks[t].TeleportForTest(spots[t]);
                trucks[t].OrderToBuildingPoint(tower, Vector2Int.FloorToInt(spots[t]), spots[t], new List<Vector2Int>(), false);
            }
            unitManager.SelectOnly(trucks[2]);
            unitManager.CommandAt(grid, house.Footprint.position, useRoads: true);
            LadderTruck ladder = unitManager.LadderTrucks[0];
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, second.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            bool Ready() => Spraying(trucks[0], tower) && Spraying(trucks[1], tower) && Spraying(trucks[2], house) &&
                            ladder.Ladder == LadderState.Deployed && Spraying(ladder, second);
            for (int i = 0; i < 9000 && !Ready(); i++)
            {
                AimPin(fires);
                TickOnce(config.TickInterval);
                foreach (FireTruck q in unitManager.AllGroundTrucks)
                    if (q.HydrantPoint == null && q.WaterFlowThisTick && i % 50 == 0) ConnectNearestHydrant(q);
            }
            if (!Ready())
                throw new InvalidOperationException("장면을 못 만들었습니다 — " + string.Join(" · ", unitManager.AllGroundTrucks.Select(q => q.StatusText)));
            foreach (FireTruck q in unitManager.AllGroundTrucks)
                if (q.HydrantPoint == null) ConnectNearestHydrant(q);
            fires.RandomFiresEnabled = true;

            zoomVisibleCells = 13f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center + new Vector2(zoomVisibleCells * .12f, zoomVisibleCells * .12f)));
        }

        /// <summary>그 고층에 물이 닿고 길을 따라 비스듬히 서는 도로 점 둘 — 물줄기가 길과 어긋난 각도로 올라간다. 없으면 null.</summary>
        private Vector2[] DiagonalSpots(Building b, CityLayout city)
        {
            float range = grid.SprayRangeCells(config) * .95f, connect = config.HydrantConnectCells;
            foreach (Vector2 h in city.Hydrants.Select(c => c + Vector2.one * .5f).Where(c => BuildingFires.DistanceTo(b, c) <= connect + range)
                         .OrderBy(c => BuildingFires.DistanceTo(b, c)))
            {
                var near = HoseSpots(h, connect * .9f)
                    .Where(p => grid.ReachesBuilding(p, b, range) && BuildingFires.DistanceTo(b, p) > .5f)
                    .Where(p =>
                    {
                        Vector2 axis = ParkSpotPlanner.RoadAxis(grid, Vector2Int.FloorToInt(p));
                        float along = Mathf.Abs(Vector2.Dot((b.NearestPoint(p) - p).normalized, axis));
                        return along is > .35f and < .85f;
                    })
                    .OrderBy(p => Vector2.Distance(p, h)).ToList();
                foreach (Vector2 p in near)
                {
                    int other = near.FindIndex(q => Vector2.Distance(p, q) > .7f);
                    if (other >= 0) return new[] { p, near[other] };
                }
            }
            return null;
        }

        private void AimPin(BuildingFires fires)
        {
            if (aimTower.IsBurning) fires.SetIntensityForTest(aimTower, 45f);
            if (aimHouse.IsBurning) fires.SetIntensityForTest(aimHouse, 55f);
            if (aimLadderTower.IsBurning) fires.SetIntensityForTest(aimLadderTower, 45f);
            foreach (FireTruck q in unitManager.AllGroundTrucks) q.RefillForTest();
        }

        private bool SprayAimAllReady(BuildingFires fires) =>
            mission.Season.IsFireSeason && !paused && UserSettings.Current.testMode && unitManager.Trucks.Count == 3 && unitManager.LadderTrucks.Count == 1 &&
            fires is { BurningCount: >= 3 } && aimTower is { IsBurning: true, HighRise: true } && aimHouse is { IsBurning: true, HighRise: false } &&
            unitManager.LadderTrucks[0].Ladder == LadderState.Deployed;

        private IEnumerator AimPlay(BuildingFires fires, float seconds, Func<bool> until = null)
        {
            paused = false;
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end && !(until?.Invoke() ?? false))
            {
                AimPin(fires);
                yield return null;
            }
            paused = true;
        }

        private IEnumerator AimCapture(string name, Vector2 at, float zoom, float yaw, float right, float forward, Action<bool, string> check)
        {
            zoomVisibleCells = zoom;
            cameraYaw = yaw;
            Vector3 shift = Quaternion.Euler(0f, yaw, 0f) * new Vector3(zoom * right, 0f, zoom * forward);
            CenterCameraOn(Vector2Int.FloorToInt(at + new Vector2(shift.x, shift.z)));
            yield return AimPlay(session.Buildings, .7f);
            yield return new WaitForSecondsRealtime(.3f);
            yield return CaptureM3Frame(name, check);
            // 불 글씨 — 알림 카드 밑 · 화면 밖에 없나
            var cards = FireAlertCardRects;
            int hidden = BuildingFireLabelRects.Count(label => cards.Any(card => card.Overlaps(label)));
            int outside = BuildingFireLabelRects.Count(label => label.xMin < 0f || label.xMax > UiW);
            check(hidden == 0 && outside == 0, $"{name} 불 글씨 {BuildingFireLabelRects.Count()}개 · 알림 카드 {cards.Count}장 — 카드와 겹침 {hidden} · 화면 밖 {outside}");
        }

        private void CheckAim(string when, Action<bool, string> check)
        {
            foreach (FireTruck q in unitManager.AllGroundTrucks)
            {
                if (!q.WaterFlowThisTick || q.LastSprayBuildingId < 0) continue;
                bool known = gridRenderer.TrySprayAim(q, out Vector3 target, out bool clear, out bool onSite, out float off);
                check(known && off <= .5f, $"{when} — {q.Name} 물줄기 끝 겉면에서 {(known ? off.ToString("F2") : "?")}m · 불 자리 {(onSite ? "맞음" : "아님(보이는 면)")} · 막힘 {(clear ? "없음" : "있음")}");
            }
        }

        private IEnumerator VerifySprayAimShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareSprayAimAll(); }
            catch (Exception e) { check(false, "실행기 19 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            BuildingFires fires = session.Buildings;
            paused = false;
            check(SprayAimAllReady(fires), $"실행기 19 — 소방차 {unitManager.Trucks.Count} + 사다리차 {unitManager.LadderTrucks.Count} · 불 {fires.BurningCount}");
            yield return AimPlay(fires, 3f);
            yield return CaptureM3Frame("sprayaim-launch", check);
            CheckAim("첫 화면", check);

            Vector2 trucksAt = (unitManager.Trucks[0].Position + unitManager.Trucks[1].Position) * .5f;
            Vector2 mid = (aimTower.Center + trucksAt) * .5f;
            yield return AimCapture("sprayaim-tower-0", mid, 7f, 0f, .1f, .2f, check);
            yield return AimCapture("sprayaim-tower-135", mid, 7f, 135f, .1f, .15f, check);
            yield return AimCapture("sprayaim-house", aimHouse.Center, 4.5f, 0f, .05f, 0f, check);
            yield return AimCapture("sprayaim-house-180", aimHouse.Center, 4.5f, 180f, .05f, 0f, check);
            Vector2 ladderAt = (aimLadderTower.Center + unitManager.LadderTrucks[0].Position) * .5f;
            foreach (float yaw in new[] { 45f, 90f, 135f })
                yield return AimCapture($"sprayaim-ladder-{yaw:0}", ladderAt, 11f, yaw, .05f, -.1f, check);
            // 가까이 확대 · 건물이 화면 오른쪽(알림 카드 쪽)
            yield return AimCapture("sprayaim-label-right", aimTower.Center, 7f, 0f, -.55f, .18f, check);
            yield return AimCapture("sprayaim-label-edge", aimTower.Center, 7f, 0f, -.8f, .18f, check);
            CheckAim("캡처 뒤", check);

            // 돌출 건물 — 낮은 건물의 소방차를 돌출 건물 불로 옮긴다.
            var extruded = gridRenderer.BuildingBoxRenderer.Extruded;
            FireTruck mover = unitManager.Trucks[2];
            Building block = fires.All.Where(b => b.CanIgnite && !b.HighRise && extruded.IsExtruded(b.Id) && RoadPointsBeside(b).Count >= 3)
                .OrderByDescending(b => extruded.HeightOf(b.Id) >= 8f).ThenBy(b => Vector2.Distance(b.Center, aimHouse.Center)).FirstOrDefault();
            check(block != null, $"돌출 건물 #{block?.Id}");
            if (block != null && fires.IgniteForTest(block, 1))
            {
                fires.SetIntensityForTest(block, 55f);
                Vector2 spot = RoadPointsBeside(block).OrderBy(p => Vector2.Distance(p, mover.Position)).First();
                mover.TeleportForTest(spot);
                mover.OrderToBuildingPoint(block, Vector2Int.FloorToInt(spot), spot, new List<Vector2Int>(), false);
                paused = false;
                float end = Time.realtimeSinceStartup + 25f;
                while (Time.realtimeSinceStartup < end && !Spraying(mover, block))
                {
                    AimPin(fires);
                    fires.SetIntensityForTest(block, 55f);
                    yield return null;
                }
                yield return AimPlay(fires, 3f);
                Vector2 blockAt = (block.Center + mover.Position) * .5f;
                yield return AimCapture("sprayaim-extruded-0", blockAt, 6f, 0f, .05f, .05f, check);
                yield return AimCapture("sprayaim-extruded-180", blockAt, 6f, 180f, .05f, .05f, check);
                CheckAim("돌출 건물", check);
            }
            UserSettings.Current.testMode = false;
        }
    }
}
