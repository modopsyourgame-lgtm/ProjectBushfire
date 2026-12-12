using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Bushfire.Game;
using Bushfire.Units;
using Bushfire.Render;

namespace Bushfire
{
    /// <summary>
    /// <c>-m1selftest field-flow</c>의 12-07 항목 — 새 장비가 놓인 기지 알림(③) · 영수증 흰 종이(④) · 기지 패널 색(⑤).
    /// </summary>
    public partial class FireSimRunner
    {
        private static Color ScreenPixel(Texture2D frame, float guiX, float guiY) =>
            frame.GetPixel(Mathf.RoundToInt(guiX), Mathf.RoundToInt(frame.height - 1 - guiY));

        private void ReturnToStandby()
        {
            if (mission.Phase != MissionPhase.Active) return;
            grid.ResetForNextFire();
            for (int tick = 0; tick < 6000 && mission.Phase != MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
        }

        private IEnumerator FlowPlacementNotices(Action<bool, string> check)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            float resizeDeadline = Time.realtimeSinceStartup + 8f;
            while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartup < resizeDeadline) yield return null;
            yield return null;
            yield return null;
            ClearIncidentMessages();
            ReturnToStandby();   // 앞 검사가 불을 붙여 둔 채 끝난다
            HoldMission(armed: true);
            RebuildForNewFire();
            paused = true;
            CloseShop();
            profile.Earn(2000000f);
            int errors = 0;
            Application.LogCallback count = (text, trace, type) => { if (type is LogType.Exception or LogType.Error) errors++; };
            Application.logMessageReceived += count;
            try
            {
                // 구매 · 재배정은 발화 때 편성에 들어간다 — 그 순간 기지별로 한 줄씩.
                session.SyncShopYear();
                bool boughtTruck = BuyHudTruck(1);
                int newTruck = profile.TruckCountFor(config) - 1;
                bool boughtHeli = profile.TryBuy(UpgradeKind.LightHeli, out _);
                int reassigned = -1, target = -1;
                for (int station = 2; station <= profile.Garages.Count && reassigned < 0; station++)
                    for (int truck = 0; truck < profile.TruckCountFor(config) && reassigned < 0; truck++)
                        if (profile.TruckStationOf(truck) != station && truck != newTruck && station != 1 && AssignStationTruck(truck, station))
                        { reassigned = truck; target = station; }
                check(boughtTruck && boughtHeli && reassigned >= 0, $"준비: 소방서 1에 소방차 구매 · 경헬기 구매 · 소방차 {reassigned}번을 {StationName(target)}로 재배정");
                check(placementNotices.Count == 0, "발화 전에는 아직 알림이 없다(편성에 안 들어갔다)");
                for (int tick = 0; tick < 4000 && mission.Phase == MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
                check(mission.Phase == MissionPhase.Active, "발화해서 편성이 서고");

                string Joined() => string.Join(" / ", placementNotices.ConvertAll(n => n.Text));
                var stations = new HashSet<int>();
                foreach (PlacementNotice notice in placementNotices) stations.Add(notice.Station);
                check(placementNotices.Count == stations.Count && stations.Contains(1) && stations.Contains(0) && stations.Contains(target),
                    $"장비가 놓인 기지마다 알림이 한 줄씩이다 ({placementNotices.Count}줄: {Joined()})");
                PlacementNotice one = placementNotices.Find(n => n.Station == 1);
                string truckName = unitManager.Trucks[newTruck].Name;
                check(one != null && one.Text == $"{truckName} → 소방서 1 배치", $"소방서 1 알림 문구 「{one?.Text}」");
                PlacementNotice hq = placementNotices.Find(n => n.Station == 0);
                check(hq != null && hq.Text.Contains("경헬기") && hq.Text.EndsWith("→ 본부 배치"), $"본부 알림에 경헬기 「{hq?.Text}」");
                PlacementNotice moved = placementNotices.Find(n => n.Station == target);
                check(moved != null && moved.Text.Contains(unitManager.Trucks[reassigned].Name), $"재배정한 소방차도 새 기지에 알린다 「{moved?.Text}」");
                if (one == null || hq == null) { check(false, "알림이 없어 나머지 검사를 못 한다"); yield break; }
                double left = one.VisibleUntil - Time.realtimeSinceStartupAsDouble;
                check(left > 7d && left <= ReceiptToastSeconds + .01 && unreadNotices == placementNotices.Count,
                    $"알림은 8초 뜨고 보관함에 남는다 (남은 {left:F1}초 · 안 읽음 {unreadNotices})");
                check(StationHighlightedAsPlaced(1) && StationHighlightedAsPlaced(0) && !StationHighlightedAsPlaced(profile.Garages.Count + 1),
                    "그 기지들의 버튼 · 이름표 강조가 켜졌다");

                // 실제로 그려진다 — 오른쪽 위 알림 카드(영수증 · 배치 안내)가 최대 3장 쌓이고, 클릭을 막고, 예외가 없다.
                incidentReceipts.Add(new IncidentReceipt(this, Time.realtimeSinceStartupAsDouble + 8d));
                unreadReceipts++;
                openedStation = -1;
                auditHudText = true;
                for (int frame = 0; frame < 4; frame++) yield return null;
                yield return new WaitForEndOfFrame();
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                uiAlertsFrame = -1;
                IReadOnlyList<UiAlert> alerts = RefreshUiAlerts();
                int receipts = 0, notices = 0;
                foreach (UiAlert alert in alerts) { if (alert.Kind == UiAlertKind.Receipt) receipts++; else if (alert.Kind == UiAlertKind.Notice) notices++; }
                check(alerts.Count == UiAlertMax && receipts >= 1,
                    $"알림 카드는 최대 {UiAlertMax}장이 쌓인다 (영수증 {receipts} · 배치 안내 {notices} · 합 {alerts.Count})");
                Rect firstCard = UiAlertRect(0), lastCard = UiAlertRect(alerts.Count - 1);
                check(firstCard.yMin >= HudTopHeight && lastCard.yMax <= HudBottomRect.yMin && BlocksIncidentHudPointer(lastCard.center) &&
                      BlocksFieldHudPointer(firstCard.center), "알림 카드는 위쪽 바 아래 · 아래 바 위에 있고 그 위 클릭은 지도 명령으로 새지 않는다");
                bool stripsRight = true;
                for (int slot = 0; slot < alerts.Count; slot++)
                {
                    Rect card = UiAlertRect(slot);
                    Color pixel = ScreenPixel(shot, card.x + 3f, card.center.y);
                    Color expected = alerts[slot].Strip;
                    stripsRight &= Mathf.Abs(pixel.r - expected.r) < .03f && Mathf.Abs(pixel.g - expected.g) < .03f && Mathf.Abs(pixel.b - expected.b) < .03f;
                }
                check(stripsRight, "알림 카드 왼쪽 색 띠가 종류 색으로 그려진다(영수증 초록 · 안내 회색)");
                UiAlert receiptCard = null;
                foreach (UiAlert alert in alerts) if (alert.Kind == UiAlertKind.Receipt) { receiptCard = alert; break; }
                check(receiptCard != null && Mathf.Abs(receiptCard.Strip.g - UiGreen.g) < .01f && Mathf.Abs(receiptCard.Strip.r - UiGreen.r) < .01f,
                    "영수증 카드의 색 띠는 초록이다");
                Destroy(shot);
                // 영수증 창 — 보관함에서 영수증을 열면 밝은 종이색 카드가 뜬다(나머지 화면은 어두운 색).
                messageArchiveOpen = true;
                selectedReceipt = incidentReceipts.Count - 1;
                receiptFromList = false;
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                shot = ScreenCapture.CaptureScreenshotAsTexture();
                Rect window = ReceiptWindowRect();
                Color paper = ScreenPixel(shot, window.x + 4f, window.y + 4f);
                check(ReceiptWindowOpen && paper.r > .85f && paper.g > .85f && paper.b > .8f, $"④ 영수증 창 배경은 밝은 종이색이다 (화면 픽셀 {paper})");
                Destroy(shot);
                messageArchiveOpen = false;
                selectedReceipt = -1;
                check(errors == 0 && hudTextError == null, $"알림 · 영수증 그리기에 예외가 없다 (오류 {errors}건 {hudTextError})");
                auditHudText = false;

                // 클릭: 그 기지로 카메라를 옮기고 패널을 연다.
                Vector3 before = cameraFocus;
                bool unreadBefore = !one.Read;
                OpenPlacementNotice(one);
                check(openedStation == 1 && cameraFocus != before && one.Read && unreadBefore && unreadNotices == placementNotices.Count - 1,
                    $"알림 클릭은 소방서 1로 카메라를 옮기고 패널을 연다 (패널 {openedStation})");

                // 시간이 지나면 틀은 사라지고 보관함에는 남는다.
                foreach (PlacementNotice notice in placementNotices) notice.VisibleUntil = 0d;
                check(VisibleNoticeCount(Time.realtimeSinceStartupAsDouble) == 0 && placementNotices.Count >= 3, "8초가 지나면 틀은 사라지고 보관함에 남는다");
                foreach (int station in new List<int>(placementHighlights.Keys)) placementHighlights[station] = 0d;
                check(!StationHighlightedAsPlaced(1), "강조도 몇 초 뒤 꺼진다");

                // 바뀐 것이 없으면 알림이 없다 · 새 게임 식 재구성은 알리지 않는다.
                int notesBefore = placementNotices.Count;
                ReturnToStandby();
                HoldMission(armed: true);
                RebuildForNewFire();
                for (int tick = 0; tick < 4000 && mission.Phase == MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
                check(placementNotices.Count == notesBefore, "구매 · 재배정이 없었으면 알림이 없다");
                BuyHudTruck(1);
                RebuildForNewFire();
                check(placementNotices.Count == notesBefore, "직접 재구성(새 게임 · 불러오기 · 검사)은 알리지 않는다");
            }
            finally
            {
                Application.logMessageReceived -= count;
                auditHudText = false;
                messageArchiveOpen = false;
                ClearIncidentMessages();
            }
            openedStation = -1;
        }

        /// <summary>⑦ F4로 지형 음영 단계를 돌리고(1→2→3→1) 현재 단계가 F3 진단 패널에 보인다.</summary>
        private IEnumerator FlowTerrainShadeKey(Action<bool, string> check, UnityEngine.InputSystem.Keyboard key)
        {
            gridRenderer.SetTerrainShadeLevel(FireGridRenderer.DefaultTerrainShadeLevel);
            toastUntil = 0f;
            var seen = new List<int> { gridRenderer.TerrainShadeLevel };
            for (int press = 0; press < 3; press++)
            {
                UnityEngine.InputSystem.InputSystem.QueueStateEvent(key, new UnityEngine.InputSystem.LowLevel.KeyboardState(UnityEngine.InputSystem.Key.F4));
                yield return null;
                UnityEngine.InputSystem.InputSystem.QueueStateEvent(key, new UnityEngine.InputSystem.LowLevel.KeyboardState());
                yield return null;
                seen.Add(gridRenderer.TerrainShadeLevel);
            }
            check(string.Join("→", seen) == "1→2→3→1", $"⑦ F4는 지형 음영을 1→2→3→1로 돌린다 ({string.Join("→", seen)})");
            check(toastText.StartsWith("지형 음영 1단계"), $"⑦ F4 안내 토스트 「{toastText}」");
            showHudDebug = true;
            auditHudText = true;
            hudTextError = null;
            for (int frame = 0; frame < 3; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            check(hudTextError == null, $"⑦ F3 진단 패널(지형 음영 {gridRenderer.TerrainShadeLevel}/{FireGridRenderer.TerrainShadeLevelCount}단계 줄 포함)이 칸 안에 들어온다 ({hudTextError})");
            showHudDebug = false;
            auditHudText = false;
        }

        /// <summary>
        /// ⑤ 새 화면 색 규칙(2026-12-11 UI 개편) — 글자 대비가 충분하고, 빨강 · 파랑 · 초록 · 노랑이 어두운 패널 위에서 읽히며,
        /// 강조 버튼(「상점」)이 실제로 흰 바탕으로 그려진다. 계산식이 아니라 그려진 픽셀로도 본다.
        /// </summary>
        private IEnumerator FlowStationPanelColors(Action<bool, string> check)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            float resizeDeadline = Time.realtimeSinceStartup + 8f;
            while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartup < resizeDeadline) yield return null;
            yield return null;
            yield return null;
            ClearIncidentMessages();
            ReturnToStandby();
            HoldMission(armed: true);
            RebuildForNewFire();
            paused = true;
            CloseShop();

            float body = HudContrast(UiText, UiPanelSolid), muted = HudContrast(UiMuted, UiPanelSolid);
            check(body >= 7f && muted >= 4.5f, $"⑤ 어두운 패널 위 글자 대비 — 본문 {body:F1} · 흐린 글자 {muted:F1}");
            string contrasts = "";
            bool readable = true;
            foreach (var (name, color) in new[] { ("빨강", UiRed), ("파랑", UiBlue), ("초록", UiGreen), ("노랑", UiYellow) })
            {
                float ratio = HudContrast(color, UiPanelSolid);
                readable &= ratio >= 4.5f;
                contrasts += $"{name} {ratio:F1} ";
            }
            check(readable, $"⑤ 의미 색 넷이 어두운 패널 위에서 읽힌다 (대비 {contrasts.Trim()})");
            check(HudContrast(UiInk, Color.white) >= 12f, $"⑤ 강조 버튼(흰 바탕)의 어두운 글자 대비 {HudContrast(UiInk, Color.white):F1}");

            for (int frame = 0; frame < 4; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            Rect shopButton = UiTopLayout().Shop;
            Color emphasis = ScreenPixel(shot, shopButton.x + 4f, shopButton.y + 4f);
            Color bar = ScreenPixel(shot, 4f, HudTopHeight - 4f);
            Destroy(shot);
            check(emphasis.r > .85f && emphasis.g > .85f && emphasis.b > .85f, $"⑤ 「상점」 강조 버튼은 흰 바탕으로 그려진다 (화면 {emphasis})");
            check(HudLuminance(bar) < .3f, $"⑤ 위쪽 바는 어두운 반투명 패널이다 (화면 {bar})");
            openedStation = -1;
        }
    }
}
