using System.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// <c>-m1selftest field-flow</c> — 연속 진행 화면(상·하단 바, 오른쪽 기지 패널)의 조작 흐름 검사.
    /// 하단 바 두께 · 기지에서 꺼낸 차의 선택 유지 · 화면 끝 스크롤 · 발화 대기 중 구매 반영 · 기지 사각형 클릭 우선순위 ·
    /// 가려진 패널과 클릭 · 안내 문구를 실제 입력 경로(<c>HandleMouse</c>)로 본다.
    /// </summary>
    public partial class FireSimRunner
    {
        private IEnumerator VerifyFieldFlow(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            profile.Earn(3000000f);
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            bool ready = session.TryBuyGarage(session.GarageSites[0].Cell, out _, allowDuringSeason: true) &&
                         session.TryBuyGarage(session.GarageSites[1].Cell, out _, allowDuringSeason: true) &&
                         profile.TryBuy(UpgradeKind.ExtraCrew, out _) &&
                         profile.TryBuy(UpgradeKind.ExtraDozer, out _) &&
                         profile.TryBuy(UpgradeKind.Lat, out _) &&
                         AssignStationTruck(0, 1) && AssignStationTruck(1, 1);
            RebuildForNewFire();
            check(ready && unitManager.Stations.Count == 3, "소방서 둘과 지상·항공 장비를 편성, 소방차 둘을 소방서 1에 배정");
            if (!ready) yield break;

            var key = InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var background = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return FlowBottomBar(check);
                yield return FlowDispatchKeepsSelection(check, mouse);
                yield return FlowEmptyBaseClick(check, mouse);
                yield return FlowEdgeScroll(check, mouse);
                yield return FlowClickPriority(check, mouse);
                FlowHiddenPanels(check);
                FlowReturnToasts(check);
                FlowStandbyPurchase(check);
                yield return FlowPlacementNotices(check);
                yield return FlowStationPanelColors(check);
                yield return FlowTerrainShadeKey(check, key);
            }
            finally
            {
                InputSystem.RemoveDevice(key);
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = background;
            }
        }

        /// <summary>
        /// 검사가 달력을 못 넘기게 붙잡는다 — 발화 대기에서 발화 금지(armed 거짓), 여름 창은 처음으로. 조작 검사 수천 틱 동안 불이 붙고 끝나
        /// 계절이 넘어가면(한 해 결과 화면까지) 입력이 막혀 이후 검사가 엉뚱하게 실패한다.
        /// </summary>
        private void HoldMission(bool armed = false)
        {
            // 앞 검사가 수천 틱을 돌리는 동안 무작위 발화 시드의 불이 붙어 있을 수 있다(저장 스냅샷은 화재 중에 null이다) — 먼저 대기로 되돌린다.
            if (shellMode == ShellMode.YearResult) DismissYearResult();   // 앞 검사가 틱을 오래 돌려 한 해가 끝났다 — 결과 화면이 입력을 막는다
            ReturnToStandby();
            mission.Season.ImportState(Season.Fire, 6, 0f);
            CalendarState calendar = session.Capture().calendar;
            calendar.phase = (int)MissionPhase.Standby;
            calendar.phaseClock = 0f;
            calendar.armed = armed;
            mission.ImportCheckpoint(calendar);
        }

        /// <summary>
        /// 지금 불을 통제 → 영수증 → 같은 틱 전환(다음 화재 · 겨울)까지 한 번에 일으킨다 — 정산 유예가 없는 연속 진행의 전환 경로.
        /// 발화 대기 중이면 불이 없는 Active로 먼저 바꾼다(활성 화선 0 · 연소 0이라 그 틱에 판이 끝난다).
        /// <paramref name="summerWindowClosed"/>면 여름 창을 닫아 두어 전환이 겨울로 가게 한다.
        /// </summary>
        private CalendarStep FinishFireNow(bool summerWindowClosed = false)
        {
            if (summerWindowClosed) mission.Season.ImportState(Season.Fire, mission.Season.Year, mission.Season.WindowGameMinutes);
            if (mission.Phase != MissionPhase.Active)
            {
                CalendarState calendar = session.Capture().calendar;
                calendar.phase = (int)MissionPhase.Active;
                calendar.phaseClock = 0f;
                calendar.armed = false;
                mission.ImportCheckpoint(calendar);
            }
            grid.ResetForNextFire();
            return TickOnce(config.TickInterval);
        }

        // ── ① 하단 바 — 새 화면(2026-12-11 UI 개편)의 명령 칸 · 카드 · 탭이 두 해상도에서 바 안에 서고 글자가 맞는다 ──────────

        /// <summary>검사가 요구하는 크기 — 상수(<see cref="UiCardHeight"/> 등)를 도로 줄이면 검사가 잡도록 따로 적는다.</summary>
        private const float RequiredCommandButtonHeight = 34f;
        private const float RequiredBaseCardHeight = 100f;

        private IEnumerator FlowBottomBar(Action<bool, string> check)
        {
            // 소방차 한 대 — 지점 · 예방 살수 · 귀소 · 긴급 이탈 · 위치 보기 · 다른 기지로 · 강화 · 훈련이 다 뜨는 선택.
            unitManager.SelectOnly(unitManager.Trucks[2]);
            int commandCount = BuildUiCommands().Count;
            check(commandCount >= 6, $"소방차 한 대를 고르면 명령이 여섯 개 이상 뜬다 ({commandCount}개)");

            auditHudText = true;
            foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720) })
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                float deadline = Time.realtimeSinceStartup + 8f;
                while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                check(Screen.width == width && Screen.height == height, $"{width}×{height} 실제 Windows 해상도");

                hudTextCount = hudEllipsisCount = 0;
                hudTextError = null;
                uiLayoutButtons = new List<(string, Rect)>();
                uiLayoutTexts = new List<(string, Rect, bool)>();
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                var buttons = uiLayoutButtons; var texts = uiLayoutTexts;
                uiLayoutButtons = null; uiLayoutTexts = null;

                Rect commandPanel = UiCommandPanelRect();
                var commandRects = buttons.Where(b => commandPanel.Contains(b.rect.center)).ToList();
                bool thick = commandRects.Count >= 6 && commandRects.All(b => b.rect.height >= RequiredCommandButtonHeight - .01f && b.rect.width > 40f);
                bool inside = commandRects.All(b => commandPanel.Contains(b.rect.min) && commandPanel.Contains(b.rect.max - Vector2.one * .01f));
                check(thick, $"{width}×{height} 명령 버튼은 높이 {RequiredCommandButtonHeight}px 이상 ({commandRects.Count}개 · 가장 낮은 {(commandRects.Count > 0 ? commandRects.Min(b => b.rect.height) : 0f):F1}px)");
                check(inside && Mathf.Approximately(HudBottomHeight, HudBottomRect.height) &&
                    HudBottomRect.Contains(commandPanel.min) && HudBottomRect.Contains(commandPanel.max - Vector2.one * .01f),
                    $"{width}×{height} 명령 칸이 바 안에 들어가고 버튼은 칸 안에 있다 (바 {HudBottomHeight}px)");

                Rect cards = UiCardZoneRect();
                bool cardsOk = unitManager.Trucks.Count > 0 && uiCardScreenRects.Count > 0 &&
                    uiCardScreenRects.Values.All(r => r.height >= RequiredBaseCardHeight - .01f && r.yMax <= HudBottomRect.yMax + .01f && r.xMin >= cards.xMin - .5f);
                check(cardsOk, $"{width}×{height} 장비 카드는 높이 {RequiredBaseCardHeight}px 이상 · 바 아래 끝 안 · 카드 구역 왼쪽 끝부터 ({uiCardScreenRects.Count}장)");
                check(UiMinimapRect().xMax < cards.xMin && cards.xMax < commandPanel.xMin && UiMinimapRect().yMax <= HudBottomRect.yMax,
                    $"{width}×{height} 미니맵 · 카드 구역 · 명령 칸이 가로로 겹치지 않는다");
                check(hudTextCount > 20 && hudTextError == null,
                    $"{width}×{height} 하단 바 글자 맞춤 · {hudTextCount}칸 · {hudTextError ?? "넘침 없음"}");
            }
            auditHudText = false;
            unitManager.SelectOnly(null);
        }

        // ── ②-b 대기 차량이 0대인 기지를 눌러도 선택 · 전술 칸이 유지된다 ─────

        private IEnumerator FlowEmptyBaseClick(Action<bool, string> check, Mouse mouse)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            float resizeDeadline = Time.realtimeSinceStartup + 8f;
            while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartup < resizeDeadline) yield return null;   // 창 크기가 실제로 바뀐 뒤에 좌표를 잡는다
            yield return new WaitForSecondsRealtime(.6f);   // 창을 다시 만든 직후에는 입력 장치가 잠깐 안정되지 않는다 — 마우스 검사 전에 기다린다
            yield return null;
            yield return null;
            foreach (string path in new[] { "하단 바 버튼", "지도 기지 이름표" })
            {
                HoldMission();
                RebuildForNewFire();
                paused = true;
                CloseShop();
                openedStation = -1;
                FireStation station = unitManager.Stations[1];
                // 소방서 1의 차를 전부 밖으로 내보낸다(보관 상태가 풀리게 기지 입구에서 떨어뜨린다) — 사용자가 본 「모두 이탈」 상태.
                FireTruck outside = null;
                foreach (FireTruck truck in unitManager.Trucks)
                    if (truck.StorageStation == station)
                    {
                        truck.TeleportForTest(truck.Position + Vector2.right * 9f);
                        outside = truck;
                    }
                SelectHudUnit(outside);
                int before = unitManager.Selected.Count, tacticsBefore = HudTactics().Count;
                check(StoredTruckCount(station) == 0 && before == 1 && tacticsBefore > 0,
                    $"[{path}] 준비: 소방서 1의 대기 차량 0대 · 선택 {before}개 · 전술 {tacticsBefore}칸");
                toastUntil = 0f;
                if (path == "하단 바 버튼") OpenHudStation(1, focus: true);
                else
                {
                    FocusOnGarage(station);
                    yield return null;
                    TryGetStationLabel(station, out Rect label, StoredStationLabelWidth);
                    yield return GarageClick(mouse, new Vector2(label.center.x, Screen.height - label.center.y));
                }
                check(unitManager.Selected.Count == before && unitManager.Selected[0] == outside && HudTactics().Count == tacticsBefore,
                    $"[{path}] 대기 0대 기지를 눌러도 선택이 그대로다 ({unitManager.Selected.Count}개) · 전술 {HudTactics().Count}칸");
                check(openedStation == 1, $"[{path}] 기지 패널은 열린다 (패널 {openedStation})");
                check(Time.unscaledTime < toastUntil && toastText == "소방서 1 · 대기 중인 소방차 없음",
                    $"[{path}] 안내 토스트 「{toastText}」");
            }

            // 대기 차량이 있으면 지금처럼 그 차들로 선택이 바뀐다.
            HoldMission();
            RebuildForNewFire();
            toastUntil = 0f;
            int stored = StoredTruckCount(unitManager.Stations[0]);
            SelectHudUnit(unitManager.Trucks[0]);
            OpenHudStation(0, focus: false);
            check(stored >= 1 && unitManager.Selected.Count == stored && Time.unscaledTime >= toastUntil,
                $"대기 차량이 있는 기지는 그 차들을 선택한다 ({unitManager.Selected.Count}/{stored}대) · 토스트 없음");
            openedStation = -1;
            unitManager.SelectOnly(null);
        }

        // ── ② 기지에서 꺼내 출동한 뒤에도 선택 · 전술 칸 유지 ─────────

        private IEnumerator FlowDispatchKeepsSelection(Action<bool, string> check, Mouse mouse)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            float resizeDeadline = Time.realtimeSinceStartup + 8f;
            while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartup < resizeDeadline) yield return null;   // 창 크기가 실제로 바뀐 뒤에 좌표를 잡는다
            yield return new WaitForSecondsRealtime(.6f);   // 창을 다시 만든 직후에는 입력 장치가 잠깐 안정되지 않는다 — 마우스 검사 전에 기다린다
            yield return null;
            yield return null;
            Vector2 target = new(Screen.width * .55f, Screen.height * .5f);

            int errors = 0;
            Application.LogCallback count = (text, trace, type) => { if (type is LogType.Exception or LogType.Error) errors++; };
            Application.logMessageReceived += count;
            auditHudText = true;
            try
            {
                foreach (string path in new[] { "하단 바 버튼", "지도 기지 이름표", "목록에서 한 대" })
                {
                    HoldMission();
                    RebuildForNewFire();
                    paused = true;
                    CloseShop();
                    openedStation = -1;
                    FireStation station = unitManager.Stations[1];
                    int stored = StoredTruckCount(station);
                    if (path == "하단 바 버튼") OpenHudStation(1, focus: true);
                    else if (path == "지도 기지 이름표")
                    {
                        FocusOnGarage(station);
                        yield return null;
                        TryGetStationLabel(station, out Rect label, StoredStationLabelWidth);
                        yield return GarageClick(mouse, new Vector2(label.center.x, Screen.height - label.center.y));
                    }
                    else
                    {
                        OpenHudStation(1, focus: true);
                        SelectHudUnit(unitManager.Trucks[0]);
                        stored = 1;
                    }

                    int selectedBefore = unitManager.Selected.Count;
                    check(selectedBefore == stored && stored >= 1 && HudTactics().Count > 0 && openedStation == 1,
                        $"[{path}] 보관 차를 선택했고 기지 패널이 열려 있다 ({selectedBefore}/{stored}대) · 전술 칸 {HudTactics().Count}개");

                    // 패널을 연 채로(실제 플레이와 같다) 지도에 우클릭 출동.
                    if (!TryGetGridPoint(target, out _)) { check(false, $"[{path}] 출동 지점"); continue; }
                    target = FlowFreeMapPoint(target);   // 기지 이름표 · 알림 카드가 목표를 가리지 않는 지도 위 점(알림이 떠 있는 동안 이름표 자리가 바뀐다)
                    yield return GarageClick(mouse, target, MouseButton.Right);
                    var selectedTrucks = new List<FireTruck>();
                    foreach (Unit unit in unitManager.Selected) if (unit is FireTruck truck) selectedTrucks.Add(truck);
                    check(selectedTrucks.Count == stored, $"[{path}] 우클릭 뒤에도 같은 차가 선택돼 있다 ({selectedTrucks.Count}/{stored})");

                    bool allOut = false;
                    bool kept = true, tacticsKept = true;
                    int drawnBefore = hudBottomDrawn;
                    for (int tick = 0; tick < 3000 && !allOut; tick++)
                    {
                        TickOnce(config.TickInterval);
                        allOut = true;
                        foreach (FireTruck truck in selectedTrucks) allOut &= !truck.IsStored;
                        kept &= unitManager.Selected.Count == selectedTrucks.Count;
                        tacticsKept &= HudTactics().Count >= 3;
                    }
                    check(allOut, $"[{path}] 차가 기지에서 나왔다");
                    check(kept && unitManager.Selected.Count == selectedTrucks.Count && unitManager.HasTruckSelected,
                        $"[{path}] 나오는 동안과 나온 뒤에도 같은 차가 계속 선택돼 있다 ({unitManager.Selected.Count}/{selectedTrucks.Count})");
                    check(tacticsKept, $"[{path}] 전술 칸 목록이 계속 있다 ({HudTactics().Count}개)");

                    // 실제 그리기 — 나온 차가 선택된 채 몇 프레임을 그려도 하단 바가 끝까지 그려지고 예외가 없다.
                    int errorsBefore = errors;
                    for (int frame = 0; frame < 6; frame++)
                    {
                        for (int tick = 0; tick < 20; tick++) TickOnce(config.TickInterval);
                        yield return null;
                    }
                    yield return new WaitForEndOfFrame();
                    if (path == "하단 바 버튼") CaptureGarageCheck("flow-dispatched-1920x1080.png");
                    check(hudBottomDrawn - drawnBefore >= 3 && errors == errorsBefore && hudTextError == null,
                        $"[{path}] 나온 뒤에도 「선택한 유닛」·「전술」 칸이 매 프레임 끝까지 그려진다 (Repaint {hudBottomDrawn - drawnBefore}회 · 오류 {errors - errorsBefore}건 {hudTextError})");

                    // 귀소해서 다시 숨는 차는 선택에서 빠진다.
                    foreach (FireTruck truck in selectedTrucks) ReturnHudTruck(truck, truck.StorageStation);
                    bool hidden = false;
                    for (int tick = 0; tick < 6000 && !hidden; tick++)
                    {
                        TickOnce(config.TickInterval);
                        hidden = true;
                        foreach (FireTruck truck in selectedTrucks) hidden &= truck.IsStored;
                    }
                    bool dropped = hidden;
                    foreach (FireTruck truck in selectedTrucks) dropped &= !unitManager.IsSelected(truck);
                    check(dropped, $"[{path}] 귀소해서 다시 숨은 차는 선택에서 빠졌다");
                }

                // 기지 버튼으로 골라 둔 보관 차는 틱이 돌아도 풀리지 않는다(나간 적이 없다).
                HoldMission();
                RebuildForNewFire();
                OpenHudStation(1, focus: false);
                int held = unitManager.Selected.Count;
                for (int tick = 0; tick < 50; tick++) TickOnce(config.TickInterval);
                check(held >= 1 && unitManager.Selected.Count == held, "숨은 채 선택한 차는 틱이 돌아도 선택이 풀리지 않는다");

                // 지도에서 기지 건물을 직접 누르면, 건물 곁에 선 대원(보이는 유닛)이 클릭 반경 안이라 유닛이 먼저 골라진다 — 결정 3.
                HoldMission();
                RebuildForNewFire();
                openedStation = -1;
                FireStation garage = unitManager.Stations[1];
                FocusOnGarage(garage);
                yield return null;
                Vector3 buildingScreen = viewCamera.WorldToScreenPoint(GarageWorldPosition(garage));
                bool visibleNearby = false;
                foreach (Unit unit in unitManager.Units)
                    if (unit is not FireTruck { IsStored: true } && Vector2.Distance(unit.Position, garage.Center) <= unitPickRadiusCells) visibleNearby = true;
                yield return GarageClick(mouse, new Vector2(buildingScreen.x, buildingScreen.y));
                check(visibleNearby ? openedStation == -1 && unitManager.Selected.Count == 1 : openedStation == 1,
                    $"지도에서 기지 건물 클릭: 곁에 보이는 유닛이 {(visibleNearby ? "있어 유닛 선택" : "없어 기지 패널")} (패널 {openedStation} · 선택 {unitManager.Selected.Count})");
            }
            finally
            {
                Application.logMessageReceived -= count;
                auditHudText = false;
            }
            openedStation = -1;
            unitManager.SelectOnly(null);
        }

        /// <summary>
        /// 화면 점 <paramref name="preferred"/> 가까이에서 <b>지도 땅에 닿고</b> · HUD에 안 막히고 · 기지 이름표 · 건물 사각형에 안 닿는 점을 찾는다.
        /// 이름표 자리는 알림 카드(영수증 · 배치 안내)가 떠 있는 동안 비켜서 바뀐다 — 고정 좌표를 누르면 가끔 이름표를 눌러 출동 명령이 안 나간다.
        /// </summary>
        private Vector2 FlowFreeMapPoint(Vector2 preferred)
        {
            for (int ring = 0; ring < 12; ring++)
                for (int i = 0; i < Mathf.Max(1, ring * 8); i++)
                {
                    float angle = i * Mathf.PI * 2f / Mathf.Max(1, ring * 8);
                    Vector2 candidate = preferred + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * ring * 48f;
                    if (candidate.x < 8f || candidate.y < 8f || candidate.x > Screen.width - 8f || candidate.y > Screen.height - 8f) continue;
                    Vector2 gui = new(candidate.x, Screen.height - candidate.y);
                    if (!TryGetGridPoint(candidate, out _) || BlocksFieldHudPointer(gui) ||
                        TryGetStationMapHit(candidate, gui, false, out _)) continue;
                    // 카메라가 선택을 따라가며 이름표 자리가 조금씩 움직인다 — 이름표에서 넉넉히(90px) 떨어진 점만 쓴다.
                    bool nearLabel = false;
                    foreach (var pair in stationLabels)
                    {
                        Rect margin = pair.Value;
                        margin.xMin -= 90f; margin.yMin -= 90f; margin.xMax += 90f; margin.yMax += 90f;
                        nearLabel |= margin.Contains(gui);
                    }
                    if (nearLabel) continue;
                    return candidate;
                }
            return preferred;
        }

        // ── ③ 바 위에서도 화면 위·아래 끝 가장자리 스크롤 ──────────────

        private IEnumerator FlowEdgeScroll(Action<bool, string> check, Mouse mouse)
        {
            HoldMission();
            openedStation = -1;
            shopOpen = false;
            unitManager.SelectOnly(null);
            float W = Screen.width, H = Screen.height;
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H * .5f));
            check(BlocksFieldHudPointer(new Vector2(W * .5f, 6f)) && BlocksFieldHudPointer(new Vector2(W * .5f, H - 6f)),
                "화면 위·아래 끝은 상·하단 바 위다(바가 가린다)");

            Vector3 start = cameraFocus;
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, 6f));
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, 6f));
            check((cameraFocus - start).sqrMagnitude > 1e-4f, "하단 바 위 화면 아래 끝(14px 안)에서 지도가 밀린다");

            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H * .5f));
            start = cameraFocus;
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H - 6f));
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H - 6f));
            check((cameraFocus - start).sqrMagnitude > 1e-4f, "상단 바 위 화면 위 끝(14px 안)에서 지도가 밀린다");

            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H * .5f));
            start = cameraFocus;
            float zoom = zoomVisibleCells;
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, 70f));
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, 70f), null, 5f);
            yield return GarageMouseFrame(mouse, new Vector2(W * .5f, H - 20f), null, 5f);
            check((cameraFocus - start).sqrMagnitude < 1e-6f && Mathf.Approximately(zoom, zoomVisibleCells),
                "바 위 가장자리 밖에서는 스크롤도 휠 확대도 지도로 새지 않는다");

            // 바 위 클릭도 지도 명령으로 새지 않는다(기존 규칙 유지).
            unitManager.SelectOnly(unitManager.Trucks[2]);
            Vector2Int before = unitManager.Trucks[2].OrderTarget;
            yield return GarageClick(mouse, new Vector2(W * .5f, 70f), MouseButton.Right);
            check(unitManager.Trucks[2].OrderTarget == before && !unitManager.Trucks[2].HasOrderTarget,
                "바 위 우클릭은 지도 명령으로 새지 않는다");
            unitManager.SelectOnly(null);
        }

        // ── ⑤ 기지 사각형 안 클릭: 보이는 유닛이 먼저, 빈자리는 기지 패널 ──

        private IEnumerator FlowClickPriority(Action<bool, string> check, Mouse mouse)
        {
            openedStation = -1;
            HoldMission();
            RebuildForNewFire();
            FireStation hq = unitManager.Station;
            FocusOnGarage(hq);
            yield return null;
            yield return null;

            // 본부 소방차 한 대를 사각형 안 현장으로 꺼낸다(보이는 유닛).
            FireTruck visible = null;
            foreach (FireTruck truck in unitManager.Trucks)
                if (truck.StorageStation == hq) { visible = truck; break; }
            if (visible == null) { check(false, "본부 소방차가 없다"); yield break; }
            visible.TeleportForTest(hq.Center + new Vector2(2f, -1f));
            check(!visible.IsStored, "본부 사각형 안으로 꺼낸 소방차는 숨지 않았다");
            yield return null;

            Vector3 screenOfTruck = viewCamera.WorldToScreenPoint(gridRenderer.TruckMarkerWorldPosition(visible));
            bool onSquare = TryGetStationMapHit(screenOfTruck, new Vector2(screenOfTruck.x, Screen.height - screenOfTruck.y), false, out FireStation hit, out bool byLabel) &&
                            hit == hq && !byLabel;
            check(onSquare, "그 유닛 자리는 본부 사각형(건물 쪽)에 닿는다 — 옛 규칙이면 기지 패널이 열릴 자리");
            yield return GarageClick(mouse, new Vector2(screenOfTruck.x, screenOfTruck.y));
            check(openedStation == -1 && unitManager.Selected.Count == 1 && unitManager.Selected[0] == visible,
                $"기지 사각형 안 유닛 클릭은 유닛을 고르고 기지 패널을 열지 않는다 (패널 {openedStation} · 선택 {unitManager.Selected.Count})");

            // 이름표는 근처에 유닛이 있어도 항상 기지 패널.
            if (TryGetStationLabel(hq, out Rect label, StoredStationLabelWidth))
            {
                yield return GarageClick(mouse, new Vector2(label.center.x, Screen.height - label.center.y));
                check(openedStation == 0, $"기지 이름표 클릭은 항상 기지 패널을 연다 (패널 {openedStation})");
            }
            else check(false, "본부 이름표를 찾지 못했다");
            openedStation = -1;
            unitManager.SelectOnly(null);

            // 빈자리 — 보이는 유닛이 클릭 반경 밖인 사각형 안 지점.
            visible.TeleportForTest(hq.Center);
            yield return null;
            Vector2 empty = default;
            bool found = false;
            float radius = unitPickRadiusCells;
            for (int dy = -3; dy <= 3 && !found; dy++)
            for (int dx = -3; dx <= 3 && !found; dx++)
            {
                Vector2 point = hq.Center + new Vector2(dx, dy);
                bool free = true;
                foreach (Unit unit in unitManager.Units)
                    if (unit is not FireTruck { IsStored: true } && Vector2.Distance(unit.Position, point) <= radius + .5f) free = false;
                if (!free) continue;
                Vector3 sp = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                    new Vector3(point.x * config.CellSizeMeters, gridRenderer.SurfaceHeightAtGrid(point.x, point.y), point.y * config.CellSizeMeters)));
                if (!TryGetStationMapHit(sp, new Vector2(sp.x, Screen.height - sp.y), false, out FireStation emptyHit, out bool emptyLabel) ||
                    emptyHit != hq || emptyLabel || BlocksFieldHudPointer(new Vector2(sp.x, Screen.height - sp.y))) continue;
                empty = sp;
                found = true;
            }
            check(found, "본부 사각형 안에 보이는 유닛이 클릭 반경 밖인 빈자리가 있다");
            if (found)
            {
                yield return GarageClick(mouse, empty);
                check(openedStation == 0, $"빈자리 클릭은 기지 패널을 연다 (패널 {openedStation})");
            }
            openedStation = -1;
            unitManager.SelectOnly(null);
        }

        // ── ⑦ 귀소 안내 문구 ───────────────────────────────────────

        private void FlowReturnToasts(Action<bool, string> check)
        {
            HoldMission();
            RebuildForNewFire();
            FireStation hq = unitManager.Station;
            FireTruck truck = null;
            foreach (FireTruck candidate in unitManager.Trucks)
                if (candidate.StorageStation == hq) { truck = candidate; break; }
            if (truck == null) { check(false, "본부 소방차가 없다"); return; }
            truck.TeleportForTest(hq.Center + new Vector2(4f, 0f));
            CrewSquad crew = unitManager.Crew;

            // 소방차와 대원을 함께 고르고 기지를 우클릭 → 소방차만 돌아간다.
            unitManager.SelectOnly(truck);
            ((List<Unit>)unitManager.Selected).Add(crew);
            toastText = "";
            string returned = ReturnSelectedTrucks(hq);
            check(toastText == "소방차만 기지로 돌아갑니다" && returned != null,
                $"소방차와 다른 유닛을 함께 골라 기지를 우클릭하면 소방차만 돌아가고 안내한다 — 「{toastText}」");

            // 소방차 없이 「귀소」.
            unitManager.SelectOnly(crew);
            toastText = "";
            ReturnHudSelection();
            check(toastText == "돌아갈 소방차가 없습니다", $"돌아갈 소방차 없이 「귀소」를 누르면 안내한다 — 「{toastText}」");
            unitManager.SelectOnly(null);
        }

        // ── ⑥ 가려진 패널이 클릭을 막지 않는다 ───────────────────────

        private void FlowHiddenPanels(Action<bool, string> check)
        {
            float W = Screen.width, H = Screen.height;
            openedStation = 0;
            messageArchiveOpen = false;
            // 아래 바의 빈 자리(오른쪽 아래 끝 띠)는 지도 클릭을 막는다 — 바가 곧 가장 아래 UI다.
            var strip = new Vector2(W - 9f, H - 6f);
            check(HudBottomRect.Contains(strip) && BlocksFieldHudPointer(strip), "아래 바가 보이는 동안 그 자리는 지도 클릭을 막는다");
            // 알림 카드가 없는 오른쪽 가운데(바 · 카드 열 밖)는 지도 클릭을 막지 않는다 — 옛 패널은 사라졌다.
            var open = new Vector2(W - 9f, H * .5f);
            check(!BlocksFieldHudPointer(open), "알림 카드 · 바 밖의 오른쪽 가운데는 지도 클릭을 막지 않는다(옛 오른쪽 패널이 없다)");
            openedStation = -1;

            // 알림이 쌓여도 카드는 최대 3장만 그려지고 그 자리만 클릭을 막는다.
            for (int i = 0; i < 12; i++) PublishIncidentReceipt();
            uiAlertsFrame = -1;   // 알림 목록은 프레임마다 한 번 캐시한다 — 방금 쌓은 알림이 보이게 다시 만든다
            IReadOnlyList<UiAlert> alerts = RefreshUiAlerts();
            check(alerts.Count == UiAlertMax, $"알림 12건이 쌓여도 카드는 {alerts.Count}장(최대 {UiAlertMax})만 그려진다");
            check(BlocksFieldHudPointer(UiAlertRect(0).center), "그려진 알림 카드 자리는 지도 클릭을 막는다");
            Rect hidden = UiAlertRect(UiAlertMax);
            var hiddenPoint = new Vector2(hidden.x + 8f, hidden.y + 8f);
            check(!HudBottomRect.Contains(hiddenPoint) && !BlocksFieldHudPointer(hiddenPoint),
                "안 그려진(잘린) 알림 자리는 지도 클릭을 막지 않는다");
            ClearIncidentMessages();
        }

        // ── ④ 발화 대기 중 구매 · 재배정은 이번 불에, 화재 중은 다음 불에 + ⑦ 안내 문구 ──

        private void FlowStandbyPurchase(Action<bool, string> check)
        {
            HoldMission(armed: true);
            RebuildForNewFire();
            check(mission.Phase == MissionPhase.Standby, "발화 대기 단계");
            check(ApplyTimingText == "이번 화재부터" && Retime("X (다음 화재부터 적용)") == "X (이번 화재부터 적용)",
                "발화 대기 중 안내 문구는 「이번 화재부터」");

            FireStation site0 = session.GarageSites[2];
            int garagesBefore = profile.Garages.Count;
            BuyGarageFromPanel(site0.Cell);
            check(profile.Garages.Count == garagesBefore + 1 && shopMessage.Contains("이번 화재부터") && !shopMessage.Contains("다음 화재부터"),
                $"발화 대기 중 기지 구매 안내 — {shopMessage}");

            int trucksBefore = unitManager.Trucks.Count;
            int newStation = profile.Garages.Count;
            bool bought = BuyHudTruck(newStation);
            check(bought && stationNotice.Contains("이번 화재부터"), $"발화 대기 중 기지에 소방차 구매 안내 — {stationNotice}");
            bool moved = AssignStationTruck(2, newStation);
            check(moved && shopMessage.Contains("이번 화재부터"), $"발화 대기 중 재배정 안내 — {shopMessage}");
            check(unitManager.Trucks.Count == trucksBefore && unitManager.Stations.Count == garagesBefore + 1,
                "구매한 것은 발화 전에는 아직 편성에 없다");

            // 대기 중 현장으로 내보낸 차 — 발화 뒤에도 그 자리에 있어야 한다(위치 유지).
            const int fieldIndex = 0;
            FireTruck field = unitManager.Trucks[fieldIndex];
            Vector2 fieldPosition = field.Position + new Vector2(0f, 9f);
            field.TeleportForTest(fieldPosition);
            UnitManager standbyUnits = unitManager;
            for (int tick = 0; tick < 4000 && mission.Phase == MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active && grid.TotalIgnitions > 0,
                $"발화했다 — 방금 붙은 불은 지워지지 않았다 (착화 {grid.TotalIgnitions}셀 · 연소 {grid.BurningCount}셀)");
            check(!ReferenceEquals(standbyUnits, unitManager) && unitManager.Trucks.Count == profile.TruckCountFor(config) &&
                  unitManager.Stations.Count == profile.Garages.Count + 1,
                $"발화 순간에 편성이 다시 세워졌다 — 소방차 {unitManager.Trucks.Count}대 · 소방서 {unitManager.Stations.Count - 1}곳");
            FireTruck moved2 = unitManager.Trucks[2];
            check(moved2.StorageStation == unitManager.Stations[newStation] && moved2.IsStored,
                "재배정한 소방차는 새 기지에서 숨은 채 이번 불을 시작한다");
            var last = unitManager.Trucks[unitManager.Trucks.Count - 1];
            check(profile.TruckStationOf(unitManager.Trucks.Count - 1) == newStation && last.StorageStation == unitManager.Stations[newStation],
                "대기 중 산 소방차가 이번 불에 지정한 기지에서 나온다");
            FireTruck fieldAfter = unitManager.Trucks[fieldIndex];
            check(!fieldAfter.IsStored && Vector2.Distance(fieldAfter.Position, fieldPosition) < .01f,
                "현장에 나가 있던 차는 위치를 유지하고 숨지 않는다");
            bool othersHidden = true;
            for (int i = 1; i < unitManager.Trucks.Count; i++)
                if (i != 2) othersHidden &= unitManager.Trucks[i].IsStored;
            check(othersHidden, "현장 차 말고 기지에 있던 나머지 차는 숨은 채 유지된다");
            var snapshot = session.Capture();
            check(snapshot == null, "화재 중에는 저장하지 않는다(형식 변화 없음)");

            // 화재 중 구매는 지금처럼 다음 불부터.
            check(ApplyTimingText == "다음 화재부터", "화재 중 안내 문구는 「다음 화재부터」");
            UnitManager activeUnits = unitManager;
            int countNow = unitManager.Trucks.Count;
            bool boughtActive = BuyHudTruck(newStation);
            check(boughtActive || stationNotice.Contains("자리"), $"화재 중 소방차 구매 시도 — {stationNotice}");
            if (boughtActive)
                check(stationNotice.Contains("다음 화재부터") && !stationNotice.Contains("이번 화재부터"), $"화재 중 구매 안내 — {stationNotice}");
            for (int tick = 0; tick < 20; tick++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active && ReferenceEquals(activeUnits, unitManager) && unitManager.Trucks.Count == countNow,
                "화재 중에는 편성을 다시 세우지 않는다 — 다음 불부터");

            grid.ResetForNextFire();
            for (int tick = 0; tick < 5 && mission.Phase != MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Standby && unitManager.Trucks.Count == profile.TruckCountFor(config),
                "다음 화재 대기에서 화재 중에 산 소방차가 편성에 들어온다");

            // 바뀐 것이 없으면 발화 순간에 편성을 다시 세우지 않는다.
            UnitManager untouched = unitManager;
            for (int tick = 0; tick < 4000 && mission.Phase == MissionPhase.Standby; tick++) TickOnce(config.TickInterval);
            check(mission.Phase == MissionPhase.Active && ReferenceEquals(untouched, unitManager),
                "구매 · 재배정이 없었으면 발화 순간에 편성을 다시 세우지 않는다");
            check(session.Capture() == null, "화재 중에는 저장하지 않는다");
        }
    }
}
