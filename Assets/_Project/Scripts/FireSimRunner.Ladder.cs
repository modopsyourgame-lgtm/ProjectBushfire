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
    /// 사다리차 · 초고층 화재(2026-12-20 · 브랜치 claude/ladder-truck)의 확인용 실행기와 자체 검사.
    /// <list type="bullet">
    /// <item>실행기 <c>ladder-all</c>(13-Ladder-All) — OSM 도시 · 여름 연차 4 · 사다리차 1 + 일반 소방차 4(모두 기지 대기) · 초고층 7층 불 1 + 일반 건물 불 1 · 카메라 초고층 근처.</item>
    /// <item><c>city-ladder-shots</c> — 사다리차 대기 · 펴는 중 3장 · 쏘는 중 · 초고층 알림 카드 · 상점 사다리차 칸 캡처. 일시정지면 펴기가 멈추는지도 본다.</item>
    /// <item><c>city-ladder-perf</c> — OSM 도심 가장 붐비는 곳 + 건물 불 8(초고층 포함) + 소방차 6 + 사다리차 2 · 1배속 중앙 · 8배속 P95.</item>
    /// </list>
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>본부에서 가장 가까운 초고층(불이 날 수 있는 것) — 없으면 null.</summary>
        private Building NearestSuperTall()
        {
            BuildingFires fires = session.Buildings;
            if (fires == null) return null;
            Vector2 hq = (Vector2)unitManager.Station.Cell + Vector2.one * .5f;
            return fires.All.Where(b => b.Height == BuildingHeight.SuperTall && !b.NoFire && b.State == BuildingState.Intact)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).FirstOrDefault();
        }

        /// <summary>여름 연차 4 · 돈 · 일반 소방차 trucks대 · 사다리차 ladders대를 사고 유닛을 다시 세운다(모두 기지에서 시작).</summary>
        private void PrepareLadderFleet(int trucks, int ladders)
        {
            if (session.City?.Bounds == null) throw new InvalidOperationException("도시 생성기 v4 이상(OSM) 지도가 아닙니다.");
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            profile.Earn(5_000_000f);
            ShopItem truckItem = shopCatalog.Find(UpgradeKind.ExtraTruck) ?? throw new InvalidOperationException("소방차 증차 상품이 없습니다.");
            ShopItem ladderItem = shopCatalog.Find(UpgradeKind.LadderTruck) ?? throw new InvalidOperationException("사다리차 상품이 없습니다.");
            for (int guard = 0; guard < 8 && profile.TruckCountFor(config) < trucks; guard++) if (!BuyItem(truckItem)) break;
            for (int guard = 0; guard < 8 && profile.LadderTruckCount < ladders; guard++) if (!BuyItem(ladderItem)) break;
            if (profile.TruckCountFor(config) < trucks || profile.LadderTruckCount < ladders)
                throw new InvalidOperationException($"소방차 {trucks}대 · 사다리차 {ladders}대를 사지 못했습니다(소방차 {profile.TruckCountFor(config)} · 사다리차 {profile.LadderTruckCount}).");
            session.RebuildForNewFire();
            SyncRenderAfterUnitRebuild();
        }

        /// <summary>
        /// 실행기 13-Ladder-All(2026-12-20) — OSM 도시 · 여름 연차 4 · 사다리차 1 + 일반 소방차 4(기지 대기) · 초고층 7층 불 + 그 근처 일반 건물 불 1 ·
        /// 카메라는 초고층 불 근처. 사람이 사다리차 모양 · 펴기 · 접기 · 물줄기 · 알림을 본다.
        /// </summary>
        private void PrepareLadderAll()
        {
            BuildingFires fires = session.Buildings ?? throw new InvalidOperationException("도시 화재 규칙이 아닙니다.");
            fires.ScheduleFirstFire(-1f);
            PrepareLadderFleet(4, 1);
            Building tower = NearestSuperTall() ?? throw new InvalidOperationException("지도에 초고층 건물이 없습니다.");
            Building house = fires.All.Where(b => b.CanIgnite && b.Height == BuildingHeight.Low && Vector2.Distance(b.Center, tower.Center) is > 8f and < 30f)
                .OrderBy(b => Vector2.Distance(b.Center, tower.Center)).FirstOrDefault()
                ?? throw new InvalidOperationException("초고층 근처에 일반 건물 불을 놓을 곳이 없습니다.");
            if (!fires.IgniteForTest(tower, 7) || !fires.IgniteForTest(house)) throw new InvalidOperationException("불을 놓지 못했습니다.");
            fires.SetIntensityForTest(tower, 30f);
            zoomVisibleCells = 40f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
            // 실행기 준비는 Start의 InitShell 안에서 돌고, 그 뒤 Start가 FitCameraToGrid로 지도 전체를 다시 맞춘다 —
            // 첫 프레임 뒤(FinishM3Launch)에 이 자리를 한 번 더 맞춘다(2026-12-20 · 실행기 확인에서 zoom=224로 찍혀 찾음).
            m3LaunchCamera = () => { zoomVisibleCells = 40f; cameraYaw = 0f; CenterCameraOn(Vector2Int.FloorToInt(tower.Center)); };
        }

        /// <summary>실행기 카메라 자리 — Start가 카메라를 지도 전체로 되돌린 뒤 FinishM3Launch가 한 번 부른다(없으면 null).</summary>
        private Action m3LaunchCamera;

        private bool LadderAllReady(BuildingFires cityFires) =>
            mission.Season.IsFireSeason && !paused && unitManager.Trucks.Count == 4 && unitManager.LadderTrucks.Count == 1 &&
            cityFires is { BurningCount: >= 2 } && cityFires.All.Any(b => b.IsBurning && b.Height == BuildingHeight.SuperTall && b.FireFloor == 7) &&
            session.City?.GeneratorVersion >= 4 && zoomVisibleCells <= 60f;

        // ── 자체 검사 city-ladder-shots ────────────────────────────────────

        private IEnumerator VerifyLadderShots(Action<bool, string> check)
        {
            PerfNewGame();   // 보통 품질 · 팁 끔 · 무작위 불 끔
            try { PrepareLadderFleet(4, 1); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            LadderTruck ladder = unitManager.LadderTrucks[0];
            Building tower = NearestSuperTall();
            check(tower != null, $"초고층 #{tower?.Id} — 지도 초고층 {fires.All.Count(b => b.Height == BuildingHeight.SuperTall)}채");
            if (tower == null) yield break;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            paused = false;
            timeScaleIndex = 0;

            // ① 대기 — 사다리를 접은 채 초고층 앞길에 세운다(기지 안은 차고에 가려 안 보인다).
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(tower.Center), useRoads: true);
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && (ladder.Velocity.sqrMagnitude > 1e-6f || ladder.Activity == TruckActivity.Moving ||
                   Vector2.Distance(ladder.Position, (Vector2)unitManager.Station.Cell) < 3f)) yield return null;
            timeScaleIndex = 0;
            unitManager.SelectOnly(null);
            check(ladder.Ladder == LadderState.Stowed, $"① 대기 — 사다리 {ladder.Ladder} · 자리 ({ladder.Position.x:F1},{ladder.Position.y:F1}) · 건물까지 {BuildingFires.DistanceTo(tower, ladder.Position) * 20f:F0}m");
            IEnumerator Aim(float zoom)
            {
                zoomVisibleCells = zoom;
                // 카메라를 차 뒤(건물 반대쪽)에 두고 건물 쪽을 본다 — 초고층 위로 카메라가 들리지 않고 사다리가 건물 벽을 배경으로 보인다.
                RectInt part = tower.NearestPart(ladder.Position);
                Vector2 wall = new(Mathf.Clamp(ladder.Position.x, part.xMin, part.xMax), Mathf.Clamp(ladder.Position.y, part.yMin, part.yMax));
                Vector2 toTower = wall - ladder.Position;
                if (toTower.sqrMagnitude < 1e-4f) toTower = tower.Center - ladder.Position;
                cameraYaw = Mathf.Atan2(toTower.x, toTower.y) * Mathf.Rad2Deg;
                CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
                yield return new WaitForSecondsRealtime(1.2f);
            }
            yield return Aim(6f);
            paused = true;
            yield return CaptureM3Frame("ladder-1-idle", check);
            paused = false;

            // ④ 초고층 알림 카드 — 7층에 불을 놓은 직후.
            fires.IgniteForTest(tower, 7);
            fires.SetIntensityForTest(tower, 30f);
            bool keep = true;
            IEnumerator Hold()
            {
                while (keep) { if (tower.IsBurning) fires.SetIntensityForTest(tower, 30f); yield return new WaitForSecondsRealtime(.3f); }
            }
            StartCoroutine(Hold());
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureM3Frame("ladder-4-alert", check);

            // ② 펴는 중 3장(25 · 55 · 85%) — 그 순간 일시정지해 찍고, 1초 뒤에도 진행이 그대로인지(일시정지면 멈춘다) 본다.
            unitManager.SelectOnly(ladder);
            unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            unitManager.SelectOnly(null);
            deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && ladder.Activity != TruckActivity.Deploying) yield return null;
            check(ladder.Activity == TruckActivity.Deploying, $"② 펴기 시작 — {ladder.StatusText}");
            yield return Aim(6f);
            int shot = 0;
            foreach (float at in new[] { .25f, .55f, .85f })
            {
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline && ladder.DeployProgress < at && ladder.Ladder != LadderState.Deployed) yield return null;
                paused = true;
                float frozen = ladder.DeployProgress;
                yield return CaptureM3Frame($"ladder-2-deploying-{++shot}", check);
                yield return new WaitForSecondsRealtime(1f);
                check(Mathf.Approximately(frozen, ladder.DeployProgress), $"② 펴는 중 {frozen * 100f:F0}% — 일시정지 1초 뒤 {ladder.DeployProgress * 100f:F0}%(멈춤)");
                paused = false;
            }

            // ③ 쏘는 중 — 사다리 끝에서 물줄기.
            deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline && !(ladder.Activity == TruckActivity.Suppressing && ladder.WaterFlowThisTick)) yield return null;
            yield return new WaitForSecondsRealtime(1.5f);
            check(ladder.BuildingSprayTicks > 0, $"③ 쏘는 중 — 분사 {ladder.BuildingSprayTicks}틱 · 물 {ladder.Water:F0}/{ladder.WaterCapacity:F0}L");
            yield return Aim(6f);
            yield return CaptureM3Frame("ladder-3-spraying", check);
            yield return Aim(16f);
            yield return CaptureM3Frame("ladder-3b-spraying-wide", check);
            keep = false;

            // ⑤ 상점 사다리차 칸.
            OpenShop();
            equipmentTab = EquipmentTab.Ground;
            uiShopScroll = new Vector2(0f, 100000f);
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame("ladder-5-shop", check);
            CloseShop();
        }

        // ── 자체 검사 city-ladder-perf ─────────────────────────────────────

        private IEnumerator VerifyLadderPerf(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareLadderFleet(6, 2); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            Building tower = NearestSuperTall();
            if (tower == null) { check(false, "지도에 초고층이 없다"); yield break; }
            Vector2 downtown = OsmBusiestDowntownSpot(out _);
            var picked = new List<Building>();
            foreach (Building b in fires.All.Where(b => b.CanIgnite && Vector2.Distance(b.Center, downtown) <= 26f).OrderBy(b => Vector2.Distance(b.Center, downtown)))
            {
                if (picked.Any(p => Vector2.Distance(p.Center, b.Center) < 7f)) continue;
                picked.Add(b);
                if (picked.Count == 7) break;
            }
            foreach (Building b in picked) { fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
            fires.IgniteForTest(tower, 7);
            fires.SetIntensityForTest(tower, 60f);
            check(true, $"불 {picked.Count + 1}곳(초고층 1 · 지도 초고층 {fires.All.Count(b => b.Height == BuildingHeight.SuperTall)}채 — 둘째 초고층이 없어 1곳) · 도심 가장 붐비는 곳~초고층 {Vector2.Distance(downtown, tower.Center) * 20f:F0}m");
            bool keepBurning = true;
            IEnumerator KeepAlive()
            {
                while (keepBurning)
                {
                    foreach (Building b in picked) { if (!b.IsBurning && b.CanIgnite) fires.IgniteForTest(b); fires.SetIntensityForTest(b, 60f); }
                    if (!tower.IsBurning && tower.State == BuildingState.Intact) fires.IgniteForTest(tower, 7);
                    fires.SetIntensityForTest(tower, 60f);
                    yield return new WaitForSecondsRealtime(.3f);
                }
            }
            StartCoroutine(KeepAlive());
            var trucks = unitManager.Trucks.Take(6).ToList();
            for (int i = 0; i < trucks.Count && i < picked.Count; i++)
            {
                unitManager.SelectOnly(trucks[i]);
                unitManager.CommandAt(grid, picked[i].Footprint.position, useRoads: true);
            }
            foreach (LadderTruck l in unitManager.LadderTrucks)
            {
                unitManager.SelectOnly(l);
                unitManager.CommandAt(grid, tower.Footprint.position, useRoads: true);
            }
            unitManager.SelectOnly(null);
            paused = false;
            timeScaleIndex = 3;
            float deadline = Time.realtimeSinceStartup + 180f;
            while (Time.realtimeSinceStartup < deadline && (trucks.Count(t => t.Activity == TruckActivity.Suppressing) < 5 ||
                   unitManager.LadderTrucks.Count(l => l.Ladder != LadderState.Stowed) < 1)) yield return null;
            check(trucks.Count(t => t.Activity == TruckActivity.Suppressing) >= 5, $"소방차 {trucks.Count(t => t.Activity == TruckActivity.Suppressing)}/6대 분사 중 · " +
                  $"사다리차 {string.Join(" · ", unitManager.LadderTrucks.Select(l => l.StatusText))} · 건물 불 {fires.BurningCount}채");
            Vector2 centre = (picked.Aggregate(Vector2.zero, (s, b) => s + b.Center) + tower.Center) / (picked.Count + 1);
            zoomVisibleCells = 60f;
            cameraYaw = 0f;
            CenterCameraOn(Vector2Int.FloorToInt(centre));
            using var capture = new PerfCapture(gridRenderer.Grass);
            timeScaleIndex = 0;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureFrames(capture, "ladder@1x", 300);
            var one = Summarize(capture.Frames.Where(f => f.Tag == "ladder@1x").ToList(), "OSM 도심 불 8(초고층 1) + 소방차 6 + 사다리차 2 · 1배속", check);
            timeScaleIndex = 3;
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureFrames(capture, "ladder@8x", 300);
            var eight = Summarize(capture.Frames.Where(f => f.Tag == "ladder@8x").ToList(), "OSM 도심 불 8(초고층 1) + 소방차 6 + 사다리차 2 · 8배속", check);
            timeScaleIndex = 0;
            keepBurning = false;
            capture.WriteCsv(Path.Combine(SaveService.Directory, "ladder-perf.csv"));
            check(one.median > 0f && one.median <= 20f, $"1배속 중앙 {one.median:F1}ms ≤ 20ms");
            check(eight.p95 > 0f && eight.p95 <= 50f, $"8배속 P95 {eight.p95:F1}ms ≤ 50ms");
            yield return CaptureM3Frame("ladder-6-perf-scene", check);
        }
    }
}
