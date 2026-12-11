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
    /// <c>-m1selftest ui-shots</c> — 2026-12-11 UI 개편(HANDOFF 4절)의 캡처 · 배치 검사. 2년 차 여름 · 불 둘 · 본부 · 소방서 1 · 헬기장 보유 · 포인트 넉넉한
    /// 확인용 상태를 스스로 만들고(<see cref="PrepareUiSummerScenario"/>) 화면을 PNG로 남긴다. 해상도는 <c>-screen-width/-screen-height</c>.
    /// 캡처 파일은 저장 폴더의 <c>shots/ui-*.png</c>가 아니라 <c>SaveService.Directory</c> 바로 아래에 남는다(<see cref="CaptureM3Frame"/>과 같다).
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>확인용 ① — 2년 차 여름, 불 둘, 본부 · 소방서 1 · 헬기장 보유, 포인트 넉넉.</summary>
        private void PrepareUiSummerScenario()
        {
            profile.Earn(900000f);
            mission.Season.ImportState(Season.Fire, 2, 0f);
            session.SyncShopYear();
            PrepareM3Region();   // 소방서 1 인수
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.ExtraTruck })
                profile.TryBuy(kind, out _);
            session.TryBuyAirStation(FireStation.FirstAirStation, out string airNotice);
            Debug.Log($"[UI 확인] 헬기장: {airNotice}");
            SimConfig.DebugForceSimultaneous = config.MaxSimultaneousIgnitionsAtYear(2);
        }

        private IEnumerator VerifyUiShots(Action<bool, string> check)
        {
            StartNewGame();
            SetSituationTipsDisabled(true);
            PrepareUiSummerScenario();
            RebuildForNewFire();
            paused = false;
            timeScaleIndex = 0;
            for (int i = 0; i < 3000 && mission.Phase != MissionPhase.Active; i++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active, "확인용 ① 불이 붙었다");
            for (int i = 0; i < 40; i++) TickOnce(config.TickInterval);
            var trucks = unitManager.Trucks.Where(t => !t.Lost).Take(2).ToList();
            foreach (FireTruck truck in trucks) unitManager.ToggleSelection(truck);
            OrderGroundPoint(new Vector2Int(mission.IgnitionCell.x + 4, mission.IgnitionCell.y), useRoads: true);
            for (int i = 0; i < 80; i++) TickOnce(config.TickInterval);
            if (trucks.Count > 0) trucks[0].DrainForTest();
            PublishPlacementNotice(0, new List<string> { "소방차 2대" });
            CenterCameraOn(mission.IgnitionCell);
            paused = true;
            yield return new WaitForSecondsRealtime(.5f);
            yield return CaptureM3Frame($"ui-main-{Screen.width}x{Screen.height}", check);

            Debug.Log($"[미니맵] 굽기 평균 {MinimapBakeAverageMilliseconds:F3}ms · 최대 {MinimapBakeMaxMilliseconds:F3}ms · {MinimapBakeCount}회");
            ClearStationCardOrders();
            OpenShop();
            foreach (var (tab, name) in new[] { (EquipmentTab.Ground, "equipment"), (EquipmentTab.Facilities, "facilities"), (EquipmentTab.Stations, "stations"), (EquipmentTab.Upgrades, "training") })
            {
                equipmentTab = tab;
                uiShopScroll = Vector2.zero;
                yield return new WaitForSecondsRealtime(.3f);
                yield return CaptureM3Frame($"ui-shop-{name}-{Screen.width}x{Screen.height}", check);
            }
            CloseShop();

            // 영수증 창 — 불을 모두 끄고(정산) 계산 중 → 확정 두 장면을 남긴다
            equipmentTab = EquipmentTab.Ground;
            paused = false;
            float deadline = Time.realtimeSinceStartup + 120f;
            while (mission.Phase == MissionPhase.Active && Time.realtimeSinceStartup < deadline)
            {
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        CellState state = grid.GetCell(x, y).state;
                        if (state is CellState.Burning or CellState.Igniting or CellState.Smouldering) grid.ApplySuppressionWater(x, y, 1_000_000f);
                    }
                yield return null;
            }
            while (incidentReceipts.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            check(incidentReceipts.Count > 0, "불을 끄면 영수증이 생긴다");
            if (incidentReceipts.Count == 0) yield break;
            paused = true;
            yield return new WaitForSecondsRealtime(.4f);
            check(UiAlertRectOf(UiAlertKind.Receipt).width > 0f, "초록 알림 카드가 보인다");
            yield return CaptureM3Frame($"ui-receipt-alert-{Screen.width}x{Screen.height}", check);
            receiptFromList = false;
            OpenIncidentReceipt(incidentReceipts.Count - 1);
            bool wasPending = incidentReceipts[incidentReceipts.Count - 1].Pending;
            yield return new WaitForSecondsRealtime(.3f);
            if (wasPending) yield return CaptureM3Frame($"ui-receipt-pending-{Screen.width}x{Screen.height}", check);
            float shadowDeadline = Time.realtimeSinceStartup + 60f;
            while (incidentReceipts[incidentReceipts.Count - 1].Pending && Time.realtimeSinceStartup < shadowDeadline) yield return null;
            check(!incidentReceipts[incidentReceipts.Count - 1].Pending, "계산이 끝나면 확정된다");
            yield return new WaitForSecondsRealtime(.3f);
            yield return CaptureM3Frame($"ui-receipt-confirmed-{Screen.width}x{Screen.height}", check);
        }

        /// <summary>
        /// <c>-m1selftest receipt-ui</c> — 새 화면의 영수증 흐름을 <b>실제 마우스</b>(바깥 도구 <c>tools/click_receipt_ui.ps1</c>)로 누른다:
        /// 초록 알림 카드 → 영수증 창이 열림 → 「세부 내역 펼치기」 → 「세부 내역 접기」 → 「확인」으로 닫힘. 도구가 읽는 「단계 x y 폭 높이」 파일은
        /// <c>receipt_ui_ready.txt</c>(창 안 픽셀 · 왼쪽 위 원점)다. 불을 끈 직후 방치 그림자 계산이 끝나기 전에는 「계산 중…」, 끝나면 숫자로 채워지는 것도 본다.
        /// </summary>
        private IEnumerator VerifyReceiptUi(Action<bool, string> check)
        {
            StartNewGame();
            SetSituationTipsDisabled(true);
            profile.Earn(100000f);
            paused = false;
            float deadline = Time.realtimeSinceStartup + 300f;
            for (int i = 0; i < 3000 && mission.Phase != MissionPhase.Active; i++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active, "불이 붙었다");
            yield return DouseActiveFires(deadline);
            while (incidentReceipts.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            check(incidentReceipts.Count > 0, "불을 끄면 영수증이 생긴다");
            if (incidentReceipts.Count == 0) yield break;
            paused = true;
            IncidentReceipt entry = incidentReceipts[incidentReceipts.Count - 1];
            yield return null; yield return null;
            bool alertVisible = UiAlertRectOf(UiAlertKind.Receipt).width > 0f;
            check(alertVisible, "정산하면 초록 영수증 알림이 오른쪽 위에 뜬다");
            if (!alertVisible) yield break;
            check(entry.Pending || entry.Settlement == null || entry.Settlement.Confirmed,
                $"정산 상태: {(entry.Pending ? "계산 중" : "확정")}");

            string ready = Path.Combine(SaveService.Directory, "receipt_ui_ready.txt");
            string Line(string step, Rect r) => string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0} {1:F0} {2:F0} {3:F0} {4:F0}", step, r.x, r.y, r.width, r.height);

            File.WriteAllText(ready, Line("alert", UiAlertRectOf(UiAlertKind.Receipt)));
            while (!ReceiptWindowOpen && Time.realtimeSinceStartup < deadline) yield return null;
            check(ReceiptWindowOpen, "실제 마우스로 알림을 누르면 영수증 창이 열린다");
            check(UiAlertRectOf(UiAlertKind.Receipt).width == 0f, "누른 알림은 사라진다");
            yield return null; yield return null;

            File.WriteAllText(ready, Line("expand", receiptToggleScreenRect));
            while (!receiptDetails && Time.realtimeSinceStartup < deadline) yield return null;
            check(receiptDetails, "실제 버튼으로 세부 내역을 펼친다");
            yield return null; yield return null;
            File.WriteAllText(ready, Line("collapse", receiptToggleScreenRect));
            while (receiptDetails && Time.realtimeSinceStartup < deadline) yield return null;
            check(!receiptDetails, "실제 버튼으로 세부 내역을 접는다");
            yield return null; yield return null;

            float pointsBefore = profile.Points;
            File.WriteAllText(ready, Line("confirm", receiptConfirmScreenRect));
            while (ReceiptWindowOpen && Time.realtimeSinceStartup < deadline) yield return null;
            check(!ReceiptWindowOpen && !messageArchiveOpen, "실제 「확인」 버튼으로 창이 닫힌다");
            check(profile.Points == pointsBefore, "창을 닫는 것은 포인트에 영향이 없다(포인트는 정산 확정 때 한 번만 들어온다)");
        }

        private IEnumerator DouseActiveFires(float deadline)
        {
            while (mission.Phase == MissionPhase.Active && Time.realtimeSinceStartup < deadline)
            {
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        CellState state = grid.GetCell(x, y).state;
                        if (state is CellState.Burning or CellState.Igniting or CellState.Smouldering) grid.ApplySuppressionWater(x, y, 1_000_000f);
                    }
                yield return null;
            }
        }
    }
}
