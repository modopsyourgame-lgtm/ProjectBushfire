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
    /// 빌드 자체 검사 <c>-m1selftest city-supply-shots</c>(2026-12-23 · 브랜치 claude/supply-click) — 사람이 눈으로 볼 캡처.
    ///   fire-1 · fire-4 · fire-4-ui125 불 글씨, launcher14-view · launcher14-slab 실행기 14 장면, tender 급수차가 대주는 장면.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifySupplyShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareLadderFleet(3, 1); }
            catch (Exception e) { check(false, "준비 실패: " + e.Message); yield break; }
            BuildingFires fires = session.Buildings;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            Vector2 hq = unitManager.Station.Cell + new Vector2(.5f, .5f);
            float far = config.RedeployRangeCells + 3f;
            int savedScale = UserSettings.Current.uiScaleIndex;

            // ── 불 글씨 — 불 1개, 가까운 불 4개 ──
            var candidates = fires.All.Where(b => b.CanIgnite && !b.HighRise && Vector2.Distance(b.Center, hq) > far)
                .OrderBy(b => Vector2.Distance(b.Center, hq)).ToList();
            Building first = candidates.FirstOrDefault(c => candidates.Count(o => o != c && Vector2.Distance(o.Center, c.Center) < 4f) >= 3);
            check(first != null, $"가까이 모인 낮은 건물 넷의 첫 건물 #{first?.Id}");
            if (first == null) yield break;
            var close = new[] { first }.Concat(candidates.Where(o => o != first).OrderBy(o => Vector2.Distance(o.Center, first.Center)).Take(3)).ToArray();
            cameraYaw = 0f;
            fires.IgniteForTest(first);
            fires.SetIntensityForTest(first, 40f);
            paused = true;
            zoomVisibleCells = 12f;
            CenterCameraOn(Vector2Int.FloorToInt(first.Center));
            yield return new WaitForSecondsRealtime(2f);
            yield return CaptureM3Frame("fire-1", check);
            foreach (Building b in close.Skip(1)) { fires.IgniteForTest(b); fires.SetIntensityForTest(b, 55f); }
            yield return new WaitForSecondsRealtime(2f);
            yield return CaptureM3Frame("fire-4", check);
            var rects = BuildingFireBarRects.ToList();
            int overlaps = 0;
            for (int i = 0; i < rects.Count; i++)
                for (int j = i + 1; j < rects.Count; j++)
                    if (rects[i].Overlaps(rects[j])) overlaps++;
            check(rects.Count >= 4 && overlaps == 0, $"불 4개 — 막대 {rects.Count}개 · 겹친 쌍 {overlaps}");
            UserSettings.Current.uiScaleIndex = 2;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureM3Frame("fire-4-ui125", check);
            UserSettings.Current.uiScaleIndex = savedScale;
            foreach (Building b in close) fires.SetIntensityForTest(b, 0f);
            paused = false;

            // ── 실행기 14 장면 ──
            PerfNewGame();
            try { PrepareHydrantAll(); }
            catch (Exception e) { check(false, "실행기 14 준비 실패: " + e.Message); yield break; }
            yield return new WaitForSecondsRealtime(3f);
            paused = true;
            yield return CaptureM3Frame("launcher14-view", check);
            Building tower = session.Buildings.All.FirstOrDefault(b => b.IsBurning && b.HighRise);
            if (tower != null)
            {
                zoomVisibleCells = 10f;
                CenterCameraOn(Vector2Int.FloorToInt(tower.Center));
                yield return new WaitForSecondsRealtime(1.5f);
                yield return CaptureM3Frame("launcher14-slab", check);
                cameraYaw = 135f;
                yield return new WaitForSecondsRealtime(1.5f);
                yield return CaptureM3Frame("launcher14-slab-yaw", check);
                cameraYaw = 0f;
            }
            UserSettings.Current.testMode = false;
            paused = false;

            // ── 급수차 — 사다리차에 대주고 · 쏘는 소방차에도 ──
            PerfNewGame();
            try { PrepareSupplyClickAll(); }
            catch (Exception e) { check(false, "실행기 15 준비 실패: " + e.Message); yield break; }
            yield return new WaitForSecondsRealtime(3f);
            yield return CaptureM3Frame("launcher15", check);
            check(SupplyClickAllReady(session.Buildings), $"실행기 15 — 급수차 {unitManager.WaterTenders.Count} · 사다리차 {unitManager.LadderTrucks[0].StatusText}");
            LadderTruck ladder = unitManager.LadderTrucks[0];
            WaterTender tender = unitManager.WaterTenders[0];
            unitManager.SelectOnly(tender);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
            unitManager.SelectInBox(u => u == unitManager.Trucks[0] || u == unitManager.Trucks[1]);
            unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
            unitManager.SelectOnly(null);
            timeScaleIndex = 2;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < deadline && ladder.Suppliers.Count < 3)
            {
                if (ladder.SupplyFire is { } f) session.Buildings.SetIntensityForTest(f, 40f);
                yield return null;
            }
            timeScaleIndex = 0;
            yield return new WaitForSecondsRealtime(1f);
            check(ladder.Suppliers.Contains(tender), $"급수차가 사다리차에 — 대주는 차 {ladder.Suppliers.Count} · 급수차 {tender.StatusText}");
            zoomVisibleCells = 8f;
            CenterCameraOn(Vector2Int.FloorToInt(tender.Position));
            yield return new WaitForSecondsRealtime(1.5f);
            paused = true;
            unitManager.SelectOnly(tender);
            yield return CaptureM3Frame("tender", check);
            unitManager.SelectOnly(null);
            OpenShopTab(EquipmentTab.Ground);
            yield return new WaitForSecondsRealtime(1.5f);
            yield return CaptureM3Frame("tender-shop", check);
            CloseShop();
            paused = false;
        }
    }
}
