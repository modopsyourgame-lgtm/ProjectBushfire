using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyStationCardOrders(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            check(gridRenderer.TerrainShadeLevel == 1, "새 게임의 기본 지형 음영은 1단계");
            profile.Earn(2000000);
            mission.Season.ImportState(Season.Fire, 6, 0f);
            session.SyncShopYear();
            FireStation garage = session.GarageSites[0];
            int runway = FireStation.FirstAirStation + FireStation.HelipadSiteCount;
            int helipad = FireStation.FirstAirStation;
            bool ready = session.TryBuyGarage(garage.Cell, out _, allowDuringSeason: true) &&
                AssignStationTruck(0, 1) && AssignStationTruck(1, 1) &&
                profile.TryBuy(UpgradeKind.ExtraCrew, out _) && profile.TryBuy(UpgradeKind.ExtraDozer, out _) &&
                session.TryBuyAirStation(runway, out _) && session.TryBuyAirStation(helipad, out _) &&
                session.TryBuyAircraft(UpgradeKind.Lat, runway, out _) &&
                session.TryBuyAircraft(UpgradeKind.LightHeli, helipad, out _);
            check(ready, "소방차 두 대와 대원·불도저·고정익·헬기의 기지 배치 준비");
            if (!ready) yield break;
            RebuildForNewFire();
            HoldMission();
            var first = unitManager.Trucks[0];
            var second = unitManager.Trucks[1];
            Vector2 entrance = first.Position;

            // 카드 컨트롤의 콜백을 호출한다. 명세 추가 전 플레이어에도 같은 검사를 붙일 수 있게 조회한다.
            const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags layout = BindingFlags.NonPublic | BindingFlags.Static;
            var click = GetType().GetMethod("SelectStationCard", instance);
            var toggle = GetType().GetMethod("ToggleStationCard", instance);
            var close = GetType().GetMethod("CloseHudStation", instance);
            var pending = GetType().GetField("stationCardOrderPending", instance);
            var checkedUnits = GetType().GetField("checkedStationUnits", instance)?.GetValue(this) as HashSet<Unit>;
            bool IsPending() => pending?.GetValue(this) is true;
            int CheckCount() => checkedUnits?.Count ?? 0;
            void Card(Unit unit) => click?.Invoke(this, new object[] { unit });
            void Check(Unit unit, bool value = true) => toggle?.Invoke(this, new object[] { unit, value });
            Rect RectOf(string member, params object[] args) =>
                GetType().GetMethod(member, layout)?.Invoke(null, args) is Rect rect ? rect : default;

            var mouse = InputSystem.AddDevice<Mouse>();
            var key = InputSystem.AddDevice<Keyboard>();
            var background = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                OpenHudStation(1, focus: false);
                FocusOnGarage(garage);
                yield return null;
                Vector2 target = StationCardProbeTarget(garage.Center, out Vector2Int firstCell);
                check(target != default && openedStation == 1, "기존 기지 열기와 패널 밖 지도 목표");
                if (target == default) yield break;

                Check(second);
                Card(first);
                check(IsPending() && CheckCount() == 0 && unitManager.Selected.Count == 1 && unitManager.IsSelected(first),
                    "카드 본문은 체크를 지우고 해당 소방차만 명령 대기로 선택");
                yield return GarageClick(mouse, target);
                gridRenderer.Refresh();
                // 소방차 Activity는 첫 틱에 올라간다. 클릭 직후에는 목표·입구 위치·모델로 출동을 확인한다.
                check(first.OrderTarget == firstCell && first.Position == entrance &&
                    !first.IsStored && second.IsStored && !IsPending() &&
                    gridRenderer.UnitModels.TryLastDraw(first, out _, out _, out _),
                    "지도 좌클릭으로 선택한 소방차만 입구에서 보이며 출동하고 명령 대기 종료");
                for (int i = 0; i < 20; i++) unitManager.Tick(config.TickInterval, grid);
                check(first.Position != entrance && second.IsStored,
                    "시뮬레이션이 흐르면 선택한 소방차만 입구에서 이동");

                Check(first);
                Check(second);
                Check(first, false);
                check(CheckCount() == 1 && unitManager.Selected.Count == 1 && unitManager.IsSelected(second),
                    "체크를 끄면 그 장비만 현재 선택에서 제외");
                Check(first);
                yield return GarageClick(mouse, target);
                Vector2Int firstLeft = first.OrderTarget;
                Vector2Int secondLeft = second.OrderTarget;
                check(CheckCount() == 2 && !first.IsStored && !second.IsStored &&
                    !IsPending() && (firstLeft - firstCell).sqrMagnitude <= 25 && (secondLeft - firstCell).sqrMagnitude <= 25,
                    "체크한 두 대 모두 지도 좌클릭 한 번으로 같은 지점의 기존 분산 이동 명령을 받음");
                Vector2 next = StationCardProbeTarget(garage.Center + Vector2.right * 9f, out Vector2Int secondCell);
                yield return GarageClick(mouse, next, MouseButton.Right);
                check(next != default && secondCell != firstCell && first.OrderTarget != firstLeft &&
                    second.OrderTarget != secondLeft && CheckCount() == 2,
                    "체크를 유지한 두 대 모두 다음 우클릭 명령을 받음");

                Check(second, false);
                InputSystem.QueueStateEvent(key, new KeyboardState(Key.Escape));
                InputSystem.Update();
                key.MakeCurrent();
                HandleKeys();
                InputSystem.QueueStateEvent(key, new KeyboardState());
                InputSystem.Update();
                check(!IsPending() && CheckCount() == 0 && openedStation == 1, "Esc는 패널을 유지하고 대기·체크 해제");
                Check(first);
                OpenHudStation(0, focus: false);
                check(!IsPending() && CheckCount() == 0 && openedStation == 0, "기지 전환에서 대기·체크 해제");
                Check(unitManager.Crews[0]);
                close?.Invoke(this, null);
                check(!IsPending() && CheckCount() == 0 && openedStation == -1, "패널 닫기에서 대기·체크 해제");

                // 일반 좌클릭의 유닛 선택 우선순위와 명령 대기 중 패널 클릭 차단.
                OpenHudStation(1, focus: false);
                Vector2Int oldTarget = first.OrderTarget;
                TryGetGridPoint(target, out Vector2 fieldPoint);
                first.TeleportForTest(fieldPoint);
                unitManager.SelectOnly(null);
                yield return GarageClick(mouse, target);
                check(unitManager.Selected.Count == 1 && unitManager.IsSelected(first) && !IsPending(),
                    "대기 없는 지도 좌클릭은 여전히 보이는 유닛을 선택");
                Card(first);
                Rect panel = HudInset(HudStationRect, 8f);
                Vector2 panelBlank = HudRow(panel, panel.height - HudLine).center;
                yield return GarageClick(mouse, new Vector2(panelBlank.x, Screen.height - panelBlank.y));
                check(!IsPending() && first.OrderTarget == oldTarget, "패널 안 다른 곳을 누르면 대기 취소, 지도 명령 차단");

                OpenHudStation(0, focus: false);
                var crew = unitManager.Crews[0];
                var dozer = unitManager.Dozers[0];
                Check(crew);
                Check(dozer);
                yield return GarageClick(mouse, next);
                check(crew.HasOrderTarget && crew.OrderTarget == secondCell && dozer.HasOrderTarget && dozer.OrderTarget == secondCell,
                    "본부 대원·불도저 카드도 함께 체크해 지도에 명령 가능");

                foreach (Aircraft aircraft in unitManager.Aircraft)
                {
                    OpenHudStation(aircraft.HomeStation.AirStationId, focus: false);
                    Card(aircraft);
                    yield return GarageClick(mouse, target);
                    check(aircraft.HasOrderTarget && aircraft.OrderTarget == firstCell &&
                        (!aircraft.UsesLine || aircraft.PlannedLine.Count == 1),
                        $"{aircraft.Kind} 카드의 지도 좌클릭은 기존 투하 명령을 클릭 셀에 적용");
                }

                // 첫 활주로는 지도 서쪽 끝에 있다. 전체 지도에서 이름표의 왼쪽 끝은 지형 밖에 걸친다.
                // 귀소로 처리되지 않는 불도저를 골라 실제 지점 명령이 받은 셀을 검사한다.
                OpenHudStation(0, focus: false);
                Card(dozer);
                FireStation edgeStation = HudStation(runway);
                SetCameraProbeView(edgeStation.Center, config.ZoomMaxCellsVisible, 0f);
                bool hasLabel = TryGetStationLabel(edgeStation, out Rect edgeLabel, StoredStationLabelWidth);
                Vector2 labelGui = new(edgeLabel.xMin + 2f, edgeLabel.center.y);
                Vector2 labelScreen = new(labelGui.x, Screen.height - labelGui.y);
                bool labelOnly = hasLabel && IsPending() && !BlocksFieldHudPointer(labelGui) &&
                    !TryGetGridPoint(labelScreen, out _) &&
                    TryGetStationMapHit(labelScreen, labelGui, false, out var labelStation, out bool viaLabel) &&
                    viaLabel && labelStation == edgeStation;
                check(labelOnly, "지도 밖으로 걸친 활주로 이름표만 맞고 지형은 맞지 않는 좌클릭 준비");
                if (labelOnly)
                {
                    yield return GarageClick(mouse, labelScreen);
                    check(dozer.HasOrderTarget && dozer.OrderTarget == ToCell(edgeStation.Center) && !IsPending(),
                        $"명령 대기 중 이름표만 좌클릭한 불도저 목표 {dozer.OrderTarget} = 기지 중심 {edgeStation.Cell}");
                }

                var fillMethod = GetType().GetMethod("HudFunctionFill", layout);
                if (fillMethod != null)
                {
                    bool disabledDistinct = true;
                    foreach (HudFunction kind in Enum.GetValues(typeof(HudFunction)))
                    {
                        Color active = HudFunctionColor(kind);
                        Color inactive = (Color)fillMethod.Invoke(null, new object[] { kind, false, false });
                        disabledDistinct &= HudLuminance(active) > HudLuminance(inactive) &&
                            HudLuminance(inactive) > HudLuminance(HudPanelColor) &&
                            HudContrast(HudTextOn(inactive), inactive) >= 4.5f;
                    }
                    check(disabledDistinct, "비활성 버튼은 기능 색을 낮추고 텍스트 대비 4.5 이상 유지");
                }

                foreach ((int width, int height) in new[] { (1920, 1080), (1280, 720) })
                {
                    Screen.SetResolution(width, height, FullScreenMode.Windowed);
                    float deadline = Time.realtimeSinceStartup + 10f;
                    while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    OpenHudStation(1, focus: true);
                    Check(first);
                    Check(second);
                    auditHudText = true;
                    hudTextError = null;
                    hudTextCount = 0;
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    Rect view = RectOf("StationCardScrollRect", HudInset(HudStationRect, 8f));
                    Rect card = new(0, 0, view.width - 17f, StationCardHeight);
                    Rect body = HudInset(card, 6f);
                    Rect checkbox = RectOf("StationCardCheckboxRect", body);
                    Rect image = RectOf("StationCardImageRect", body);
                    Rect text = RectOf("StationCardTextRect", body, image);
                    Rect buttons = HudRow(body, body.height - 48f, 22f);
                    Rect surface = RectOf("StationCardClickRect", card, buttons.y);
                    check(Screen.width == width && Screen.height == height && hudTextCount > 0 && hudTextError == null &&
                        checkbox.width >= 32 && checkbox.height >= 32 && text.width > 0 && !checkbox.Overlaps(text) && !checkbox.Overlaps(image),
                        $"{width}×{height}에서 체크박스 {checkbox.width}×{checkbox.height}px 및 이름·이미지 겹침 없음, HUD 글자 맞춤");
                    check(surface.Contains(text.center - Vector2.up * 22f) && !surface.Overlaps(buttons),
                        $"{width}×{height}에서 위치 보기 등 카드 버튼 행은 선택 영역 밖");
                    Rect note = RectOf("StationCardRestrictionRect", text);
                    if (note.width == 0f) note = HudRow(body, 67f, 22f);
                    check(!note.Overlaps(image) && note.xMin >= text.xMin && note.xMax <= text.xMax,
                        $"{width}×{height}에서 대원·불도저 안내가 장비 그림 밖에 위치");
                    Texture2D colors = ScreenCapture.CaptureScreenshotAsTexture();
                    Rect colorPanel = HudInset(HudStationRect, 8f);
                    Color purchase = colors.GetPixel((int)(colorPanel.x + 141), Screen.height - (int)(colorPanel.y + 36));
                    Color assign = colors.GetPixel((int)(colorPanel.x + 284), Screen.height - (int)(colorPanel.y + 36));
                    Color command = colors.GetPixel((int)(colorPanel.xMax - 58), Screen.height - (int)(colorPanel.y + 6));
                    Destroy(colors);
                    check(purchase.r > purchase.b + .3f && assign.b > assign.r + .3f && command.b > command.r &&
                        HudLuminance(purchase) > HudLuminance(assign) + .1f &&
                        HudLuminance(assign) > HudLuminance(command) + .1f,
                        $"{width}×{height} 기지 패널 화면의 금·파랑·청회색 휘도 {HudLuminance(purchase):F2}/{HudLuminance(assign):F2}/{HudLuminance(command):F2}");
                    CaptureGarageCheck($"station-card-orders-{width}x{height}.png");
                    OpenHudStation(0, focus: false);
                    stationScroll.y = profile.TrucksAtStation(0, config) * (StationCardHeight + HudGap);
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    check(hudTextError == null, $"{width}×{height} 본부 대원·불도저 카드 글자 맞춤");
                    CaptureGarageCheck($"station-hq-{width}x{height}.png");
                }
                CloseHudStation();
                Vector2 focus = new(grid.Width * .38f, grid.Height * .42f);
                first.Position = focus - Vector2.right * 5f;
                second.Position = focus + Vector2.right * 5f;
                SetCameraProbeView(focus, 48f, 0f);
                yield return new WaitForEndOfFrame();
                bool firstOnScreen = TryUnitScreenPoint(first, out Vector2 firstPixel);
                bool secondOnScreen = TryUnitScreenPoint(second, out Vector2 secondPixel);
                check(firstOnScreen && secondOnScreen, "Shift 선택 검사용 지도 차량 두 대 표시");
                if (firstOnScreen && secondOnScreen)
                {
                    yield return GarageClick(mouse, firstPixel);
                    InputSystem.QueueStateEvent(key, new KeyboardState(Key.LeftShift));
                    yield return null;
                    SetCameraProbeView(focus, 48f, 0f);
                    yield return GarageClick(mouse, secondPixel);
                    check(unitManager.IsSelected(first) && unitManager.IsSelected(second) && unitManager.Selected.Count == 2,
                        "Shift+지도 좌클릭으로 선택 추가");
                    SetCameraProbeView(focus, 48f, 0f);
                    yield return GarageClick(mouse, secondPixel);
                    check(unitManager.IsSelected(first) && !unitManager.IsSelected(second),
                        "Shift+지도 좌클릭으로 선택 제거");
                    // Earlier clicks start camera follow. Fix the view before reusing the projected drag endpoints.
                    SetCameraProbeView(focus, 48f, 0f);
                    yield return GarageMouseFrame(mouse, secondPixel - Vector2.one * 18f);
                    yield return GarageMouseFrame(mouse, secondPixel - Vector2.one * 18f, MouseButton.Left);
                    yield return GarageMouseFrame(mouse, secondPixel + Vector2.one * 18f, MouseButton.Left);
                    yield return GarageMouseFrame(mouse, secondPixel + Vector2.one * 18f);
                    check(unitManager.IsSelected(first) && unitManager.IsSelected(second), "Shift+드래그로 박스 안 차량 추가");
                    InputSystem.QueueStateEvent(key, new KeyboardState());
                    yield return null;
                    SetCameraProbeView(focus, 48f, 0f);
                    yield return GarageClick(mouse, secondPixel);
                    check(unitManager.Selected.Count == 1 && unitManager.IsSelected(second), "Shift 없는 지도 좌클릭은 단일 선택");
                }

                SetCameraProbeView(focus, 96f, 0f);
                yield return new WaitForEndOfFrame();
                bool firstIcon = TryUnitIconRect(first, out Rect firstTag);
                bool secondIcon = TryUnitIconRect(second, out Rect secondTag);
                check(firstIcon && secondIcon, "Shift 선택 검사용 원거리 차량 아이콘 표시");
                if (firstIcon && secondIcon)
                {
                    yield return GarageClick(mouse, new Vector2(firstTag.center.x, Screen.height - firstTag.center.y));
                    InputSystem.QueueStateEvent(key, new KeyboardState(Key.LeftShift));
                    yield return null;
                    Vector2 pixel = new(secondTag.center.x, Screen.height - secondTag.center.y);
                    SetCameraProbeView(focus, 96f, 0f);
                    yield return GarageClick(mouse, pixel);
                    bool added = unitManager.IsSelected(first) && unitManager.IsSelected(second);
                    SetCameraProbeView(focus, 96f, 0f);
                    yield return GarageClick(mouse, pixel);
                    check(added && unitManager.IsSelected(first) && !unitManager.IsSelected(second),
                        "원거리 아이콘의 Shift+좌클릭으로 추가·제거");
                    InputSystem.QueueStateEvent(key, new KeyboardState());
                    yield return null;
                }

                OpenHudStation(1, focus: false);
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "-station-card-real-clicks") >= 0)
                {
                    yield return VerifyStationCardClicks(first, second, check);
                }
                else
                {
                    Card(first);
                    var activate = GetType().GetMethod("ActivateStationCard", instance);
                    activate?.Invoke(this, new object[] { second, true });
                    bool group = unitManager.IsSelected(first) && unitManager.IsSelected(second) && CheckCount() == 2 && IsPending();
                    activate?.Invoke(this, new object[] { first, true });
                    check(group && unitManager.Selected.Count == 1 && unitManager.IsSelected(second) && CheckCount() == 1,
                        "Shift+카드와 체크박스가 공유하는 선택 토글 및 명령 대기 결과");
                }
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(key);
                InputSystem.settings.backgroundBehavior = background;
                auditHudText = false;
            }
        }

        private IEnumerator VerifyStationCardClicks(FireTruck first, FireTruck second, Action<bool, string> check)
        {
            int step = 0;
            foreach (var (width, height) in new[] { (1280, 720), (1920, 1080) })
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                float deadline = Time.realtimeSinceStartup + 10f;
                while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                    yield return null;

                check(Screen.width == width && Screen.height == height, $"실제 카드 클릭 해상도 {width}×{height}");
                OpenHudStation(1, focus: false);
                stationScroll = Vector2.zero;
                unitManager.SelectOnly(second);
                Rect view = StationCardScrollRect(HudInset(HudStationRect, 8f));
                Vector2 firstBody = new(view.x + 96f, view.y + 28f);
                Vector2 secondBody = firstBody + Vector2.up * (StationCardHeight + HudGap);
                // Local (32, 32) is inside the expanded checkbox and outside the old 18px checkbox.
                Vector2 firstCheckbox = new(view.x + 32f, view.y + 32f);
                var clicks = new[]
                {
                    (firstBody, false, first, (Unit)null, 0, "카드 본문 좌클릭으로 단일 선택"),
                    (secondBody, true, first, (Unit)second, 2, "Shift+카드 본문 좌클릭으로 선택 추가"),
                    (firstBody, true, second, (Unit)null, 1, "Shift+카드 본문 좌클릭으로 선택 제거"),
                    (firstCheckbox, false, first, (Unit)second, 2, "확장된 체크박스 클릭으로 같은 선택 추가"),
                };
                foreach (var (point, shift, selected, other, count, label) in clicks)
                {
                    yield return WaitForStationCardClick(step++, point, shift);
                    check(stationCardOrderPending && checkedStationUnits.Count == count && unitManager.IsSelected(selected) &&
                        (other == null ? unitManager.Selected.Count == 1 :
                            unitManager.Selected.Count == 2 && unitManager.IsSelected(other)), $"{label} ({width}×{height})");
                }
            }
        }

        // The Windows driver clicks the actual IMGUI controls in a separate player window.
        private static IEnumerator WaitForStationCardClick(int step, Vector2 point, bool shift)
        {
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(SaveService.Directory, $"card-click-{step}");
            File.WriteAllText(path + ".ready", FormattableString.Invariant(
                $"{Mathf.RoundToInt(point.x)},{Mathf.RoundToInt(point.y)},{Screen.width},{Screen.height},{(shift ? 1 : 0)}"));
            float deadline = Time.realtimeSinceStartup + 15f;
            while (!File.Exists(path + ".sent") && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return new WaitForEndOfFrame();
        }

        private Vector2 StationCardProbeTarget(Vector2 origin, out Vector2Int cell)
        {
            for (int distance = 8; distance <= 30; distance++)
            {
                Vector2 worldCell = origin + Vector2.up * distance;
                float size = config.CellSizeMeters;
                Vector2 screen = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(new Vector3(
                    worldCell.x * size, gridRenderer.SurfaceHeightAtGrid(worldCell.x, worldCell.y), worldCell.y * size)));
                Vector2 gui = new(screen.x, Screen.height - screen.y);
                if (BlocksFieldHudPointer(gui) || !TryGetGridPoint(screen, out Vector2 point) ||
                    TryGetStationMapHit(screen, gui, includeCandidates: false, out _)) continue;
                cell = ToCell(point);
                return screen;
            }
            cell = default;
            return default;
        }
    }
}
