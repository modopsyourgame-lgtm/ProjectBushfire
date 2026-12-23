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
    /// 빌드 자체 검사 <c>-m1selftest city-railway-shots</c>(2026-12-23 · claude/railway) — 사람이 눈으로 볼 캡처.
    ///   railway16 실행기 16 장면 · hose-hydrant 차를 고름(30m 원) · hose-hydrant-on 소화전 연결(노랑) · hose-too-far · hose-blocked 못 이은 까닭 ·
    ///   hose-supply 「급수」(사다리차 노랑) · hose-reason 회색 차에 마우스 · labels 불 글씨와 이름표.
    /// </summary>
    public partial class FireSimRunner
    {
        private bool TryTruckCenter(FireTruck truck, out Vector2 screen)
        {
            screen = default;
            if (!gridRenderer.TryTruckScreenRect(truck, out Rect body)) return false;
            screen = body.center;
            return true;
        }

        private IEnumerator VerifyRailwayShots(Action<bool, string> check)
        {
            PerfNewGame();
            try { PrepareRailwayAll(); }
            catch (Exception e) { check(false, "실행기 16 준비 실패: " + e.Message); yield break; }
            paused = true;
            float wait = Time.realtimeSinceStartup + 30f;
            while (!HudGlyphsWarm && Time.realtimeSinceStartup < wait) yield return null;
            paused = false;
            check(RailwayAllReady(session.Buildings), $"실행기 16 — 소방차 {unitManager.Trucks.Count} · 급수차 {unitManager.WaterTenders.Count} · 사다리차 {unitManager.LadderTrucks[0].StatusText} · " +
                $"사다리차까지 {string.Join(" · ", unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).Select(q => $"{Vector2.Distance(q.Position, unitManager.LadderTrucks[0].Position) * config.CellSizeMeters:F0}m"))} · " +
                $"소화전 {string.Join(" ", unitManager.Trucks.Select(q => unitManager.CheckHydrantHose(grid, q, railwayHydrant).ToString()))} · 불 {session.Buildings.BurningCount} · 고층 {railwayTower.IsBurning} · 대주는 {unitManager.LadderTrucks[0].AssignedSuppliers} · 일시정지 {paused} · 시험 {UserSettings.Current.testMode}");
            paused = true;
            yield return new WaitForSecondsRealtime(1f);
            yield return CaptureM3Frame("railway16", check);

            LadderTruck ladder = unitManager.LadderTrucks[0];
            FireTruck first = unitManager.Trucks[0], second = unitManager.Trucks[1];
            WaterPoint point = railwayHydrant;

            // ㉮ 차를 고르고 소화전 클릭 → 연결 · 다시 클릭 → 끊기 · 안 고르면 아무 일도 없다(2026-12-23 claude/crew-entry).
            unitManager.SelectOnly(first);
            yield return new WaitForSecondsRealtime(.6f);
            yield return CaptureM3Frame("hose-hydrant", check);
            bool clicked = TryHydrantScreen(point.Center, out Vector2 dot) && TryHandleHoseClick(dot) && first.ManualHydrant == point;
            yield return new WaitForSecondsRealtime(.6f);
            yield return CaptureM3Frame("hose-hydrant-on", check);
            bool unclick = TryHandleHoseClick(dot) && first.ManualHydrant == null;
            TryHandleHoseClick(dot);   // 다시 잇는다
            bool again = first.ManualHydrant == point;
            unitManager.SelectOnly(null);
            bool nothing = !TryHandleHoseClick(dot) && first.ManualHydrant == point;
            check(clicked && unclick && again && nothing,
                $"차 고르고 소화전 클릭 연결 {clicked} · 다시 클릭 끊기 {unclick} · 다시 연결 {again} · 안 고르고 클릭 = 변화 없음 {nothing}");

            // ㉯ 「급수」 → 사다리차 클릭.
            unitManager.SelectOnly(second);
            ToggleSupplyConnect();
            yield return new WaitForSecondsRealtime(.3f);
            bool supply = SupplyConnecting && TryTruckCenter(ladder, out Vector2 at) && TryHandleHoseClick(at) && second.AssignedLadder == ladder;
            paused = false;
            yield return new WaitForSecondsRealtime(1.5f);
            paused = true;
            yield return CaptureM3Frame("hose-supply", check);
            check(supply && ladder.Suppliers.Contains(second), $"「급수」 → 사다리차 클릭 {supply} · 물 대주는 중 {ladder.Suppliers.Contains(second)} · {second.StatusText}");

            // 급수차 「급수」 → 소방차.
            WaterTender tender = unitManager.WaterTenders[0];
            FireTruck third = unitManager.Trucks.FirstOrDefault(q => q != first && q != second && Vector2.Distance(q.Position, tender.Position) <= config.TenderHoseCells)
                ?? second;
            third.SetStateForTest(1000f, third.Activity);
            CancelHoseMode();
            unitManager.SelectOnly(tender);
            ToggleSupplyConnect();
            yield return new WaitForSecondsRealtime(.3f);
            bool tenderHose = TryTruckCenter(third, out at) && TryHandleHoseClick(at) && unitManager.IsSupplyConnected(tender, third);
            paused = false;
            yield return new WaitForSecondsRealtime(1.5f);
            paused = true;
            check(tenderHose && third.Water > 1000f, $"급수차 「급수」 → 소방차 {tenderHose} · 소방차 물 1000 → {third.Water:F0}L · {third.Name} · {Vector2.Distance(third.Position, tender.Position) * config.CellSizeMeters:F0}m");

            // 못 이은 까닭 — 첫째: 「급수」 중 멀리 있는 차 회색 · 마우스 글씨. 둘째 · 셋째: 소화전을 눌렀는데 멀거나 건물에 막힘.
            CancelHoseMode();
            zoomVisibleCells = 26f;
            CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
            third.TeleportForTest(ladder.Position + new Vector2(6f, 0f));
            paused = false;
            yield return null;
            yield return null;
            paused = true;
            unitManager.SelectOnly(second);
            ToggleSupplyConnect();
            yield return new WaitForSecondsRealtime(.6f);
            int gray = HoseFrameKind(third, out string why);
            bool framed = TryHoseFrame(third, out Rect frame);
            check(gray == 2 && why.Contains("안에서 멈추세요") && framed, $"「급수」 중 멀리 있는 차 — 회색 {gray == 2} · 이유 「{why}」");
            if (framed) hosePointerForShot = frame.center;
            yield return null;
            yield return CaptureM3Frame("hose-reason", check);
            hosePointerForShot = null;
            CancelHoseMode();

            third.TeleportForTest(point.Center + new Vector2(config.HydrantConnectCells + 1.2f, 0f));
            unitManager.SelectOnly(third);
            zoomVisibleCells = 12f;
            CenterCameraOn(Vector2Int.FloorToInt(point.Center));
            paused = false;
            yield return null;
            yield return null;
            paused = true;
            yield return new WaitForSecondsRealtime(.4f);
            bool farClick = TryHydrantScreen(point.Center, out dot) && TryHandleHoseClick(dot) && HoseFailText != null && HoseFailText.Contains("안에서 멈추세요");
            if (farClick) hosePointerForShot = new Vector2(dot.x, Screen.height - dot.y);
            yield return null;
            yield return CaptureM3Frame("hose-too-far", check);
            hosePointerForShot = null;
            check(farClick, $"멀리서 소화전 클릭 — 「{HoseFailText}」");

            Vector2? behindSpot = null;
            int reach = Mathf.CeilToInt(config.HydrantConnectCells);
            for (int y = point.Cell.y - reach; y <= point.Cell.y + reach && behindSpot == null; y++)
                for (int x = point.Cell.x - reach; x <= point.Cell.x + reach; x++)
                {
                    var spot = new Vector2(x + .5f, y + .5f);
                    if (!grid.VehicleCanStandAt(x, y) || Vector2.Distance(spot, point.Center) > config.HydrantConnectCells ||
                        grid.SightClear(spot, point.Center, null)) continue;
                    behindSpot = spot;
                    break;
                }
            if (behindSpot is { } behind)
            {
                third.TeleportForTest(behind);
                paused = false;
                yield return null;
                yield return null;
                paused = true;
                yield return new WaitForSecondsRealtime(.4f);
                bool blockedClick = TryHydrantScreen(point.Center, out dot) && TryHandleHoseClick(dot) && HoseFailBlockPoint != null;
                if (blockedClick) hosePointerForShot = new Vector2(dot.x, Screen.height - dot.y);
                yield return null;
                yield return CaptureM3Frame("hose-blocked", check);
                hosePointerForShot = null;
                check(blockedClick, $"건물 뒤에서 소화전 클릭 — 「{HoseFailText}」 · 점선 · X {HoseFailBlockPoint != null}");
            }
            else check(true, "건물에 막힌 자리를 이 소화전 둘레에서 못 찾음 — 점선 · X 캡처 생략");

            // ── 불 글씨와 이름표 — 사다리차 1 · 급수차 1 · 소방차 3이 한 고층 불에 ──
            PerfNewGame();
            try { PrepareRailwayAll(); }
            catch (Exception e) { check(false, "실행기 16 준비 실패(2): " + e.Message); yield break; }
            ladder = unitManager.LadderTrucks[0];
            foreach (FireTruck q in unitManager.Trucks.Concat<FireTruck>(unitManager.WaterTenders).ToList())
            {
                unitManager.SelectOnly(q);
                unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out _, null, ladder);
            }
            unitManager.SelectOnly(null);
            paused = false;
            yield return new WaitForSecondsRealtime(2f);
            cameraYaw = 0f;
            var lines = new System.Collections.Generic.List<string>();
            int hidden = 0, wouldHide = 0;
            bool shot = false;
            foreach (float zoom in new[] { 10f, 16f, 22f, 28f, 36f, 48f })
            {
                if (railwayTower.IsBurning) session.Buildings.SetIntensityForTest(railwayTower, 40f);
                zoomVisibleCells = zoom;
                CenterCameraOn(Vector2Int.FloorToInt(ladder.Position));
                yield return new WaitForSecondsRealtime(.8f);
                int before = BuildingFireBarWantedRects.Sum(bar => unitLabelBlocks.Count(label => label.Overlaps(bar)));
                int after = BuildingFireBarRects.Sum(bar => unitLabelBlocks.Count(label => label.Overlaps(bar)));
                wouldHide += before;
                hidden += after;
                lines.Add($"{zoom:F0}칸 {before}→{after}(이름표 {unitLabelBlocks.Count})");
                if (before > 0 && !shot) { shot = true; yield return CaptureM3Frame("labels-dodge", check); }
            }
            check(wouldHide > 0 && hidden == 0, $"불 글씨와 이름표 겹친 쌍(비키기 전 → 후) — {string.Join(" · ", lines)}");
            paused = false;
            UserSettings.Current.testMode = false;
        }
    }
}
