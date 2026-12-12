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
            // 헬기 · 헬기장은 4년 차에야 열리지만(구역 3은 항공기를 보유해야 열린다) 확인용 상태는 2년 차 여름이다 —
            // 4년 차로 잠깐 올려 사고 2년 차로 되돌린다(구역은 다시 잠기지 않는다).
            mission.Season.ImportState(Season.Fire, 4, 0f);
            session.SyncShopYear();
            foreach (UpgradeKind kind in new[] { UpgradeKind.LightHeli, UpgradeKind.ExtraTruck })
                profile.TryBuy(kind, out _);
            PrepareM3Region();   // 소방서 1 인수
            session.TryBuyAirStation(FireStation.FirstAirStation, out string airNotice);
            Debug.Log($"[UI 확인] 헬기장: {airNotice}");
            mission.Season.ImportState(Season.Fire, 2, 0f);
            session.SyncShopYear();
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
            regionGuidance.Add(2);   // 안내 패널이 펼쳐진 모습을 찍는다(구역 열림 안내)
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

            // UI 크기 세 가지 비교(작게 · 보통 · 크게) — 화면이 좁아 못 쓰는 크기는 한 칸 작은 것으로 그려진다
            int savedUiSize = UserSettings.Current.uiScaleIndex;
            foreach (int sizeIndex in new[] { 0, 1, 2 })
            {
                UserSettings.Current.uiScaleIndex = sizeIndex;
                yield return new WaitForSecondsRealtime(.3f);
                yield return CaptureM3Frame($"ui-size{sizeIndex}-{Screen.width}x{Screen.height}", check);
            }
            UserSettings.Current.uiScaleIndex = savedUiSize;

            // 안내 패널을 접은 모습 · 미니맵 확대(3배, 화면 픽셀을 그대로 키움)
            guidanceCollapsed = true;
            yield return new WaitForSecondsRealtime(.3f);
            yield return CaptureM3Frame($"ui-guide-folded-{Screen.width}x{Screen.height}", check);
            guidanceCollapsed = false;
            yield return new WaitForSecondsRealtime(.2f);
            yield return new WaitForEndOfFrame();
            {
                Rect mini = UiMinimapRect();
                Rect crop = new(mini.x - 4f, mini.y - 4f, 270f, mini.height + 8f);
                Texture2D frame = ScreenCapture.CaptureScreenshotAsTexture();
                int cw = Mathf.RoundToInt(crop.width), ch = Mathf.RoundToInt(crop.height);
                Color[] pixels = frame.GetPixels(Mathf.RoundToInt(crop.x), Screen.height - Mathf.RoundToInt(crop.yMax), cw, ch);
                Destroy(frame);
                var big = new Texture2D(cw * 3, ch * 3, TextureFormat.RGBA32, false);
                for (int y = 0; y < ch * 3; y++)
                    for (int x = 0; x < cw * 3; x++) big.SetPixel(x, y, pixels[(y / 3) * cw + (x / 3)]);
                File.WriteAllBytes(Path.Combine(SaveService.Directory, $"ui-minimap-{Screen.width}x{Screen.height}.png"), big.EncodeToPNG());
                Destroy(big);
                check(mini.width >= 256f && mini.height >= 158f, "미니맵 크기 256×158");
            }

            Debug.Log($"[미니맵] 굽기 평균 {MinimapBakeAverageMilliseconds:F3}ms · 최대 {MinimapBakeMaxMilliseconds:F3}ms · {MinimapBakeCount}회");
            ClearStationCardOrders();
            OpenShop();
            foreach (var (tab, name) in new[] { (EquipmentTab.Ground, "equipment"), (EquipmentTab.Facilities, "facilities"), (EquipmentTab.Stations, "stations") })
            {
                equipmentTab = tab;
                uiShopScroll = Vector2.zero;
                yield return new WaitForSecondsRealtime(.3f);
                yield return CaptureM3Frame($"ui-shop-{name}-{Screen.width}x{Screen.height}", check);
            }
            // 못 사는 카드 — 장비 탭을 맨 아래로 내려 사유 상자(노랑)가 보이게
            equipmentTab = EquipmentTab.Ground;
            uiShopScroll = new Vector2(0f, 100000f);
            yield return new WaitForSecondsRealtime(.3f);
            yield return CaptureM3Frame($"ui-shop-cantbuy-{Screen.width}x{Screen.height}", check);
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

            // 겨울 — 업그레이드 창(「훈련」 버튼이 보이는 상태) 두 탭 · 위쪽 바의 노란 점
            StartNewGame();
            SetSituationTipsDisabled(true);
            PrepareM3Winter();
            paused = true;
            yield return new WaitForSecondsRealtime(.5f);
            check(TrainableNow(), "겨울에 훈련할 수 있는 장비가 있으면 「업그레이드」 버튼에 노란 점이 붙는다");
            FireTruck first = unitManager.Trucks.FirstOrDefault(t => !t.Lost);
            if (first != null) unitManager.ToggleSelection(first);
            yield return CaptureM3Frame($"ui-winter-main-{Screen.width}x{Screen.height}", check);
            OpenUpgradeWindow(0, new List<Unit>(unitManager.Selected));
            yield return new WaitForSecondsRealtime(.4f);
            yield return CaptureM3Frame($"ui-upgrade-training-{Screen.width}x{Screen.height}", check);
            OpenUpgradeWindow(1);
            yield return new WaitForSecondsRealtime(.4f);
            yield return CaptureM3Frame($"ui-upgrade-global-{Screen.width}x{Screen.height}", check);
            CloseShop();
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
            yield return null;   // 알림 목록은 프레임마다 한 번 만든다 — 누른 프레임이 지난 뒤에 본다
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

        /// <summary>
        /// <c>-m1selftest ui-layout</c> — 해상도(<c>-screen-width/-screen-height</c>)마다 새 화면이 서로 겹치거나 화면 밖으로 나가거나 버튼 글자가 줄임표로 잘리지 않는지 본다.
        /// 장면: 게임 화면(안내 패널 펼침 · 알림 3장 · 장비 둘 선택) · 상점 네 탭 · 영수증 창. 판정은 이번 프레임에 실제로 그려진 칸(<see cref="uiLayoutTexts"/> ·
        /// <see cref="uiLayoutButtons"/>)을 모아서 한다 — 계산식이 아니라 그려진 자리를 본다.
        /// </summary>
        private IEnumerator VerifyUiLayout(Action<bool, string> check)
        {
            StartNewGame();   // 첫 불 안내를 끄지 않는다 — 안내 패널이 펼쳐진 상태가 가장 붐빈다
            PrepareUiSummerScenario();
            regionGuidance.Add(2);   // 안내 패널을 펼친다(구역 열림 안내) — 왼쪽 위가 가장 붐빈 상태
            RebuildForNewFire();
            paused = false;
            timeScaleIndex = 0;
            for (int i = 0; i < 3000 && mission.Phase != MissionPhase.Active; i++) TickOnce(config.TickInterval);
            for (int i = 0; i < 40; i++) TickOnce(config.TickInterval);
            var trucks = unitManager.Trucks.Where(t => !t.Lost).Take(2).ToList();
            foreach (FireTruck truck in trucks) unitManager.ToggleSelection(truck);
            OrderGroundPoint(new Vector2Int(mission.IgnitionCell.x + 4, mission.IgnitionCell.y), useRoads: true);
            for (int i = 0; i < 80; i++) TickOnce(config.TickInterval);
            if (trucks.Count > 0) trucks[0].DrainForTest();
            PublishPlacementNotice(0, new List<string> { "소방차 2대" });
            CenterCameraOn(mission.IgnitionCell);
            paused = true;
            string size = $"{Screen.width}×{Screen.height}";
            int savedUiScale = UserSettings.Current.uiScaleIndex;

            IEnumerator Collect(string scene, Action<List<(string text, Rect slot, bool ellipsized)>, List<(string text, Rect rect)>> verify, bool scrolls = false)
            {
                uiLayoutTexts = new List<(string, Rect, bool)>();
                uiLayoutButtons = new List<(string, Rect)>();
                yield return new WaitForSecondsRealtime(.4f);
                yield return new WaitForEndOfFrame();
                var texts = uiLayoutTexts; var buttons = uiLayoutButtons;
                uiLayoutTexts = null; uiLayoutButtons = null;
                // 상점이 열려 있으면 아래 바는 어둡게 눌러져(입력 꺼짐) 창 뒤에 있다 — 창 안 버튼만 본다.
                if (scrolls) buttons = buttons.Where(b => UiToScreen(UiShopRect()).Contains(b.rect.center)).ToList();
                Rect screen = new(0f, 0f, Screen.width, Screen.height);
                // 상점 목록처럼 세로로 스크롤되는 장면은 세로로 창 밖에 있는 칸이 정상(스크롤 보기가 자른다) — 가로만 본다.
                bool Inside(Rect r) => r.xMin >= -.5f && r.xMax <= screen.xMax + .5f && (scrolls || (r.yMin >= -.5f && r.yMax <= screen.yMax + .5f));
                var outside = texts.Where(t => !Inside(t.slot)).Select(t => $"{t.text}{t.slot}").Concat(buttons.Where(b => !Inside(b.rect)).Select(b => $"{b.text}{b.rect}")).ToList();
                check(texts.Count > 0 && buttons.Count > 0, $"{size} {scene}: 글자 {texts.Count}칸 · 버튼 {buttons.Count}개를 모았다");
                check(outside.Count == 0, $"{size} {scene}: 화면 밖으로 나간 칸 없음" + (outside.Count > 0 ? " — " + string.Join(", ", outside.Take(4)) : ""));
                var overlaps = new List<string>();
                for (int i = 0; i < buttons.Count; i++)
                    for (int j = i + 1; j < buttons.Count; j++)
                    {
                        Rect a = buttons[i].rect, b = buttons[j].rect;
                        float w = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin), h = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
                        if (w > 1f && h > 1f && !(Mathf.Approximately(a.x, b.x) && Mathf.Approximately(a.y, b.y) && Mathf.Approximately(a.width, b.width)))
                            overlaps.Add($"「{buttons[i].text}」↔「{buttons[j].text}」");
                    }
                check(overlaps.Count == 0, $"{size} {scene}: 버튼끼리 겹침 없음" + (overlaps.Count > 0 ? " — " + string.Join(", ", overlaps.Take(4)) : ""));
                var cut = texts.Where(t => t.ellipsized && buttons.Any(b => Mathf.Approximately(b.rect.x, t.slot.x) && Mathf.Approximately(b.rect.y, t.slot.y) && Mathf.Approximately(b.rect.width, t.slot.width)))
                    .Select(t => t.text).ToList();
                check(cut.Count == 0, $"{size} {scene}: 버튼 글자가 줄임표로 잘리지 않음" + (cut.Count > 0 ? " — " + string.Join(", ", cut.Take(4)) : ""));
                var cutPrices = texts.Where(t => t.ellipsized && t.text.EndsWith("점")).Select(t => t.text).ToList();
                check(cutPrices.Count == 0, $"{size} {scene}: 가격 · 포인트 글자가 줄임표로 잘리지 않음" + (cutPrices.Count > 0 ? " — " + string.Join(", ", cutPrices.Take(4)) : ""));
                verify?.Invoke(texts, buttons);
            }

            bool Disjoint(string what, params (string name, Rect rect)[] panels)
            {
                var bad = new List<string>();
                for (int i = 0; i < panels.Length; i++)
                {
                    if (panels[i].rect.width <= 0f) continue;
                    for (int j = i + 1; j < panels.Length; j++)
                    {
                        if (panels[j].rect.width <= 0f) continue;
                        Rect a = panels[i].rect, b = panels[j].rect;
                        float w = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin), h = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
                        if (w > 1f && h > 1f) bad.Add($"{panels[i].name}↔{panels[j].name}");
                    }
                }
                check(bad.Count == 0, $"{size} {what}: 큰 구역끼리 겹침 없음" + (bad.Count > 0 ? " — " + string.Join(", ", bad) : ""));
                return bad.Count == 0;
            }

            // 세 가지 UI 크기(작게 · 보통 · 크게)를 차례로 — 화면이 좁아 못 쓰는 크기는 한 칸 작은 것으로 내려 그려지므로(UiScaleFor) 그 결과 화면을 본다.
            foreach (int sizeIndex in new[] { 1, 0, 2 })
            {
                UserSettings.Current.uiScaleIndex = sizeIndex;
                int effective = UiScaleIndexFor(sizeIndex, Screen.width, Screen.height);
                size = $"{Screen.width}×{Screen.height} {UiScaleNames[sizeIndex]}" + (effective != sizeIndex ? $"→{UiScaleNames[effective]}" : "");
                check(effective <= sizeIndex && UiScaleFits(effective, Screen.width, Screen.height), $"{size}: 쓰는 크기가 화면에 들어간다");
                if (sizeIndex == 2 && effective == 2) check(Screen.width / UiScaleOptions[2] >= UiMinVirtualWidth, $"{size}: 「크게」는 가상 화면이 충분히 넓을 때만");
                yield return null;
                yield return Collect("게임 화면", (texts, buttons) =>
                {
                    IReadOnlyList<UiAlert> alerts = RefreshUiAlerts();
                    var parts = new List<(string, Rect)> { ("위쪽 바", HudTopRect), ("상황 상자", HudScoreRect), ("안내", GuidancePanelRect()),
                        ("아래 바", HudBottomRect) };
                    for (int i = 0; i < alerts.Count; i++) parts.Add(($"알림{i + 1}", UiAlertRect(i)));
                    check(alerts.Count >= 2, $"{size} 게임 화면: 알림 카드 {alerts.Count}장");
                    Disjoint("게임 화면", parts.ToArray());
                    Disjoint("아래 바", ("미니맵", UiMinimapRect()), ("장비 카드 구역", UiCardZoneRect()), ("명령 칸", UiCommandPanelRect()));
                    UiTopRects top = UiTopLayout();
                    var topParts = new List<(string, Rect)> { ("포인트", top.Points), ("계절", top.SeasonText), ("남은 계절", top.BarLabel), ("일시정지", top.Pause),
                        ("상점", top.Shop), ("업그레이드", top.Upgrade), ("알림", top.Alerts), ("메뉴", top.Menu) };
                    for (int i = 0; i < top.Speeds.Length; i++) topParts.Add(($"배속{i + 1}", top.Speeds[i]));
                    Disjoint("위쪽 바", topParts.ToArray());
                    // 그려진 화면 픽셀 칸이 가상 좌표 × UI 크기와 같은지 — 검사가 재는 칸(UiScreenRect)이 실제 화면 자리를 말하는지 확인한다.
                    var shopButton = buttons.FirstOrDefault(b => b.text == "상점");
                    Rect expected = UiToScreen(top.Shop);
                    check(shopButton.rect.width > 0f && Mathf.Abs(shopButton.rect.x - expected.x) < 1.5f && Mathf.Abs(shopButton.rect.width - expected.width) < 1.5f &&
                        Mathf.Abs(shopButton.rect.y - expected.y) < 1.5f,
                        $"{size} 위쪽 바: 「상점」 그려진 화면 자리 {shopButton.rect} = 가상 자리 × {UiScale:F2} = {expected}");
                });
                yield return CaptureM3Frame($"ui-layout-main-{Screen.width}x{Screen.height}-ui{sizeIndex}", check);

                OpenShop();
                foreach (var (tab, name) in new[] { (EquipmentTab.Ground, "장비"), (EquipmentTab.Facilities, "시설"), (EquipmentTab.Stations, "기지 인수") })
                {
                    equipmentTab = tab;
                    yield return Collect($"상점 {name}", (texts, buttons) =>
                        check(UiShopRect().width >= 800f && UiShopRect().xMax <= UiW + .5f && UiShopRect().yMax <= UiH + .5f &&
                            UiShopRect().yMin >= HudTopHeight && (!GuidanceVisible || GuidancePanelRect().width <= 0f || !UiShopRect().Overlaps(GuidancePanelRect())),
                            $"{size} 상점 {name}: 창이 화면 안 · 위쪽 바 아래 · 안내 패널과 안 겹친다"), scrolls: true);
                }
                CloseShop();
            }

            // 겨울 — 업그레이드 창 두 탭(「훈련」 버튼 · 「사기」 버튼이 있는 상태)을 세 가지 UI 크기로
            StartNewGame();
            SetSituationTipsDisabled(true);
            PrepareM3Winter();
            paused = true;
            foreach (int sizeIndex in new[] { 1, 0, 2 })
            {
                UserSettings.Current.uiScaleIndex = sizeIndex;
                int effective = UiScaleIndexFor(sizeIndex, Screen.width, Screen.height);
                size = $"{Screen.width}×{Screen.height} {UiScaleNames[sizeIndex]}" + (effective != sizeIndex ? $"→{UiScaleNames[effective]}" : "");
                foreach (var (tab, name) in new[] { (0, "장비 훈련"), (1, "전체 강화") })
                {
                    OpenUpgradeWindow(tab);
                    yield return Collect($"업그레이드 {name}", (texts, buttons) =>
                        check(UiShopRect().width >= 600f && UiShopRect().xMax <= UiW + .5f && UiShopRect().yMax <= UiH + .5f && UiShopRect().yMin >= HudTopHeight &&
                            (!GuidanceVisible || GuidancePanelRect().width <= 0f || !UiShopRect().Overlaps(GuidancePanelRect())) &&
                            buttons.Any(b => b.text is "훈련" or "사기"),
                            $"{size} 업그레이드 {name}: 창이 화면 안 · 위쪽 바 아래 · 훈련/사기 버튼이 보인다"), scrolls: true);
                }
                CloseShop();
            }
            UserSettings.Current.uiScaleIndex = savedUiScale;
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
