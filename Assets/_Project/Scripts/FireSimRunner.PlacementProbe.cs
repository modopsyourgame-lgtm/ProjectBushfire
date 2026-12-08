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

                // 실제로 그려진다 — 알림 틀이 영수증 알림 아래에 쌓이고, 클릭을 막고, 예외가 없다.
                incidentReceipts.Add(new IncidentReceipt(this, Time.realtimeSinceStartupAsDouble + 8d));
                unreadReceipts++;
                openedStation = -1;
                int drawn = hudBottomDrawn;
                auditHudText = true;
                for (int frame = 0; frame < 4; frame++) yield return null;
                yield return new WaitForEndOfFrame();
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                double now = Time.realtimeSinceStartupAsDouble;
                int receipts = VisibleReceiptCount(now), notices = VisibleNoticeCount(now);
                Rect receiptRect = FieldToastRect(0, receipts);
                Rect noticeRect = FieldToastRect(receipts, receipts);
                check(receipts >= 1 && notices == placementNotices.Count && noticeRect.yMin >= receiptRect.yMax &&
                      noticeRect.yMax <= HudBottomRect.yMin, $"알림 틀이 영수증 알림 아래에 쌓인다 (영수증 {receipts} · 알림 {notices})");
                check(BlocksIncidentHudPointer(noticeRect.center), "알림 틀 위 클릭은 지도 명령으로 새지 않는다");
                Color paper = ScreenPixel(shot, receiptRect.x + 4f, receiptRect.y + 4f);
                Color noticePixel = ScreenPixel(shot, noticeRect.x + 5f, noticeRect.y + 5f);
                check(paper.r > .95f && paper.g > .95f && paper.b > .95f, $"④ 영수증 알림 배경은 흰색이다 (화면 픽셀 {paper})");
                check(HudLuminance(noticePixel) < .1f, $"배치 알림은 현재의 어두운 색 그대로다 (화면 픽셀 {noticePixel})");
                // 영수증 보관함 — 영수증 줄은 흰 종이, 배치 알림 줄은 어둡게.
                messageArchiveOpen = true;
                selectedReceipt = -1;
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                Destroy(shot);
                shot = ScreenCapture.CaptureScreenshotAsTexture();
                Rect archive = MessageArchiveRect();
                float inner = archive.x + 8f, top = archive.y + 8f + 28f;
                Color noticeRow = ScreenPixel(shot, inner + 4f, top + 3f);
                float receiptRow = top + placementNotices.Count * HudLine + 3f;
                Color receiptPixel = ScreenPixel(shot, inner + 4f, receiptRow);
                check(receiptPixel.r > .95f && receiptPixel.g > .95f && receiptPixel.b > .95f,
                    $"④ 보관함의 영수증 줄 배경은 흰색이다 (화면 픽셀 {receiptPixel})");
                check(HudLuminance(noticeRow) < .5f, $"보관함의 배치 알림 줄은 흰색이 아니다 (화면 픽셀 {noticeRow})");
                Destroy(shot);
                messageArchiveOpen = false;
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

        /// <summary>⑦ F4로 지형 음영 단계를 돌리고(2→3→1→2) 현재 단계가 F3 진단 패널에 보인다.</summary>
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
            check(string.Join("→", seen) == "2→3→1→2", $"⑦ F4는 지형 음영을 2→3→1→2로 돌린다 ({string.Join("→", seen)})");
            check(toastText.StartsWith("지형 음영 2단계"), $"⑦ F4 안내 토스트 「{toastText}」");
            showHudDebug = true;
            auditHudText = true;
            hudTextError = null;
            for (int frame = 0; frame < 3; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            check(hudTextError == null, $"⑦ F3 진단 패널(지형 음영 {gridRenderer.TerrainShadeLevel}/{FireGridRenderer.TerrainShadeLevelCount}단계 줄 포함)이 칸 안에 들어온다 ({hudTextError})");
            showHudDebug = false;
            auditHudText = false;
        }

        /// <summary>⑤ 기지 패널 색 — 배경 색상이 상점과 다르고, 기능 버튼 셋이 흑백으로도 갈리며, 글자 대비가 충분하다. 실제로 그려진 픽셀로 본다.</summary>
        private IEnumerator FlowStationPanelColors(Action<bool, string> check)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            yield return null;
            yield return null;
            ClearIncidentMessages();
            ReturnToStandby();
            HoldMission(armed: true);
            RebuildForNewFire();
            paused = true;
            CloseShop();

            float[] lum = { HudLuminance(HudPurchaseColor), HudLuminance(HudAssignColor), HudLuminance(HudCommandColor) };
            check(lum[0] - lum[1] >= .25f && lum[1] - lum[2] >= .15f,
                $"⑤ 기능 버튼 셋은 흑백(휘도)으로도 갈린다 — 구매 {lum[0]:F3} · 배정 {lum[1]:F3} · 명령/보기 {lum[2]:F3}");
            string contrasts = "";
            bool readable = true;
            foreach (HudFunction kind in new[] { HudFunction.Purchase, HudFunction.Assign, HudFunction.Command })
            {
                Color fill = HudFunctionColor(kind);
                float ratio = HudContrast(HudTextOn(fill), fill);
                readable &= ratio >= 4.5f;
                contrasts += $"{kind} {ratio:F1} ";
            }
            float panelText = HudContrast(Color.white, HudPanelColor);
            check(readable && panelText >= 7f, $"⑤ 글자 대비 ≥ 4.5 (버튼 {contrasts.Trim()} · 패널 위 흰 글자 {panelText:F1})");
            check(HudContrast(HudInkColor, HudPaperColor) >= 12f && HudContrast(HudNetGainColor, HudPaperColor) >= 4.5f &&
                  HudContrast(HudNetLossColor, HudPaperColor) >= 4.5f,
                $"④ 흰 종이 위 글자 대비 — 잉크 {HudContrast(HudInkColor, HudPaperColor):F1} · 순이익+ {HudContrast(HudNetGainColor, HudPaperColor):F1} · 순이익− {HudContrast(HudNetLossColor, HudPaperColor):F1}");
            Color.RGBToHSV(HudPanelColor, out float panelHue, out _, out _);
            Color.RGBToHSV(gridRenderer.Palette.BlueprintBackgroundColor, out float shopHue, out _, out _);
            float hueGap = Mathf.Abs(panelHue - shopHue); hueGap = Mathf.Min(hueGap, 1f - hueGap) * 360f;
            check(hueGap >= 60f, $"⑤ 패널 배경 색상이 상점·보관함 배경과 다르다 (패널 {panelHue * 360f:F0}° · 상점 {shopHue * 360f:F0}° · 차이 {hueGap:F0}°)");

            OpenHudStation(1, focus: false);
            for (int frame = 0; frame < 4; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            Rect outer = HudStationRect;
            Rect body = HudInset(outer, 8f);
            Color Near(Color a, Color b) => new(Mathf.Abs(a.r - b.r), Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b));
            bool Same(Color a, Color b) { Color d = Near(a, b); return d.r < .02f && d.g < .02f && d.b < .02f; }
            Color panelPixel = ScreenPixel(shot, outer.x + 3f, outer.y + 3f);
            Color purchase = ScreenPixel(shot, body.x + 136f + 4f, body.y + 30f + 3f);
            Color assign = ScreenPixel(shot, body.x + 279f + 4f, body.y + 30f + 3f);
            Color command = ScreenPixel(shot, body.xMax - 62f + 3f, body.y + 3f);
            Destroy(shot);
            check(Same(panelPixel, HudPanelColor), $"⑤ 기지 패널이 보라 남색으로 그려진다 (화면 {panelPixel})");
            check(Same(purchase, HudPurchaseColor), $"⑤ 구매 버튼은 금색이다 (화면 {purchase})");
            check(Same(assign, HudAssignColor), $"⑤ 배정(가져오기) 버튼은 파랑이다 (화면 {assign})");
            check(Same(command, HudCommandColor), $"⑤ 명령·보기(닫기) 버튼은 짙은 청회색이다 (화면 {command})");
            openedStation = -1;
        }
    }
}
