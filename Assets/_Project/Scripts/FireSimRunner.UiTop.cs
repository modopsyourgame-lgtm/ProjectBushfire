using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 1단계 상단 바 — 지금 내 상태. 왼쪽 포인트 · 연차와 계절 · 남은 계절 막대, 가운데 일시정지와 배속, 오른쪽 상점 · 알림 · 메뉴.
    /// 옛 상단 바의 「발화 대기 N분 / 화재 진행 N분 / 비화재 계절 / 정산」 글자는 상황 상자 머리줄로, 「남은 N분」은 막대의 마우스 설명으로,
    /// 「일시정지 / 배속 N×」 글자는 버튼 묶음으로, 「장비 상점」은 「상점」으로 옮겼다(HANDOFF 4절 「UI 개편안 채택」 이동 표).
    /// </summary>
    public partial class FireSimRunner
    {
        private const float UiTopPad = 12f;
        private const float UiTopControl = 36f;

        internal struct UiTopRects
        {
            public Rect Points, SeasonIcon, SeasonText, BarLabel, Bar, Pause, Shop, Upgrade, Alerts, Menu;
            public Rect[] Speeds;   // 1 · 2 · 4 · 8배 (+ 겨울 16배)
        }

        private int UiSpeedButtonCount => (timeScaleOptions?.Length ?? 0) + (InWinter ? 1 : 0);

        /// <summary>상단 바 사각형 — 그리기 · 클릭 막기 · 검사가 같은 값을 읽는다. 화면이 좁으면 가운데 묶음이 오른쪽으로 비켜난다.</summary>
        private UiTopRects UiTopLayout()
        {
            float y = (HudTopHeight - UiTopControl) * .5f;
            var rects = new UiTopRects();
            rects.Points = new Rect(UiTopPad, 3f, 132f, HudTopHeight - 6f);
            rects.SeasonIcon = new Rect(rects.Points.xMax + 12f, (HudTopHeight - 18f) * .5f, 18f, 18f);
            rects.SeasonText = new Rect(rects.SeasonIcon.xMax + 6f, y, 104f, UiTopControl);
            float barLabelWidth = 168f;
            const float menuWidth = 72f, alertWidth = 88f, upgradeWidth = 112f, shopWidth = 96f, gap = 8f;
            float right = UiW - UiTopPad;
            rects.Menu = new Rect(right - menuWidth, y, menuWidth, UiTopControl);
            rects.Alerts = new Rect(rects.Menu.x - gap - alertWidth, y, alertWidth, UiTopControl);
            // 2026-12-12 「업그레이드」 — 상점 바로 오른쪽(강조 버튼이 아닌 일반 버튼).
            rects.Upgrade = new Rect(rects.Alerts.x - gap - upgradeWidth, y, upgradeWidth, UiTopControl);
            rects.Shop = new Rect(rects.Upgrade.x - gap - shopWidth, y, shopWidth, UiTopControl);

            int count = UiSpeedButtonCount;
            float pauseWidth = 92f, speedWidth = 48f;
            const float speedGap = 4f;
            float barX = rects.SeasonText.xMax + 12f;
            // 화면이 좁으면(가상 화면 1,150px대) 가운데 묶음이 상점 버튼을 덮는다 — 먼저 남은 계절 막대를, 그다음 배속 · 일시정지 버튼을 줄인다.
            float Need() => pauseWidth + count * (speedWidth + speedGap);
            float Room() => rects.Shop.x - 16f - (barX + barLabelWidth + 16f);
            if (Need() > Room()) barLabelWidth = Mathf.Max(112f, barLabelWidth - (Need() - Room()));
            if (Need() > Room())
            {
                float over = Need() - Room();
                speedWidth = Mathf.Max(40f, speedWidth - over / Mathf.Max(1, count + 1));
                pauseWidth = Mathf.Max(84f, pauseWidth - Mathf.Max(0f, Need() - Room()));
            }
            rects.BarLabel = new Rect(barX, 7f, barLabelWidth, 20f);
            rects.Bar = new Rect(rects.BarLabel.x + 2f, 33f, barLabelWidth - 4f, 8f);
            float leftEnd = rects.BarLabel.xMax;
            float width = Need();
            float start = Mathf.Clamp(UiW * .5f - width * .5f, leftEnd + 16f, Mathf.Max(leftEnd + 16f, rects.Shop.x - 16f - width));
            rects.Pause = new Rect(start, y, pauseWidth, UiTopControl);
            rects.Speeds = new Rect[count];
            for (int i = 0; i < count; i++)
                rects.Speeds[i] = new Rect(rects.Pause.xMax + speedGap + i * (speedWidth + speedGap), y, speedWidth, UiTopControl);
            return rects;
        }

        private static string UiSpeedLabel(float scale) => $"{scale:F0}×";

        private void DrawUiTop()
        {
            UiTopRects layout = UiTopLayout();
            DrawFlat(HudTopRect, UiPanel);
            DrawFlat(new Rect(0f, HudTopHeight - 1f, UiW, 1f), UiLine);

            // 왼쪽 — 포인트(가장 큰 글자 · 초록)
            UiLabel(new Rect(layout.Points.x, layout.Points.y - 2f, layout.Points.width, 20f), "포인트", UiMuted);
            UiLabel(new Rect(layout.Points.x, layout.Points.y + 17f, layout.Points.width, 32f), $"{profile.Points:N0}", UiGreen, UiFontPoints);

            bool summer = mission.Season.IsFireSeason;
            UiSeasonIcon(layout.SeasonIcon, summer);
            UiLabel(layout.SeasonText, $"{mission.Season.Year}년 차 {mission.Season.Name}", UiText, UiFontMid);

            float window = mission.Season.WindowGameMinutes;
            float remaining = window > 0f ? Mathf.Clamp01(mission.Season.RemainingGameMinutes / window) : 0f;
            UiLabel(layout.BarLabel, $"남은 {mission.Season.Name} {Mathf.RoundToInt(remaining * 100f)}%", UiText);
            UiBar(layout.Bar, remaining, UiYellow);
            var barHover = new Rect(layout.BarLabel.x, 0f, layout.BarLabel.width, HudTopHeight);
            GUI.Label(barHover, new GUIContent(string.Empty,
                $"{mission.Season.Name}이 끝날 때까지 약 {mission.Season.RemainingGameMinutes:N0}분(게임 시간)"), GUIStyle.none);

            // 가운데 — 일시정지와 배속(고른 것은 흰 바탕)
            bool locked = SpeedLocked;
            if (UiButton(layout.Pause, "일시정지", paused ? UiButtonKind.Selected : UiButtonKind.Normal, !locked || paused,
                    locked ? "상점을 보는 동안은 1배속으로 흐른다" : "Space"))
                TogglePauseFromHud();
            for (int i = 0; i < layout.Speeds.Length; i++)
            {
                bool winterButton = i == timeScaleOptions.Length;
                float scale = winterButton ? WinterFastForward : timeScaleOptions[i];
                bool selected = !paused && (locked ? i == 0 :
                    winterButton ? winterFastForwardSelected && InWinter : !winterFastForwardSelected && timeScaleIndex == i);
                bool blocked = winterButton && WinterFastForwardBlocked;
                if (UiButton(layout.Speeds[i], UiSpeedLabel(scale), selected ? UiButtonKind.Selected : UiButtonKind.Normal, !locked && !blocked,
                        blocked ? WinterFastForwardBlockedText : winterButton ? $"겨울에만 · 키 {i + 1}" : $"키 {i + 1}"))
                    SelectPlaybackSpeed(i);
            }

            // 오른쪽 — 상점(강조 버튼은 한 화면에 하나) · 알림 · 메뉴
            RegisterGuidanceTarget(GuidanceTarget.Shop, layout.Shop);
            if (UiButton(layout.Shop, "상점", UiButtonKind.Emphasis, tooltip: "장비 · 시설 · 기지 인수"))
            {
                if (shopOpen && !upgradeWindow) CloseShop();
                else OpenShop();
            }
            RegisterGuidanceTarget(GuidanceTarget.Upgrade, layout.Upgrade);
            if (UiButton(layout.Upgrade, "업그레이드", shopOpen && upgradeWindow ? UiButtonKind.Active : UiButtonKind.Normal,
                    tooltip: "장비 훈련과 전체 강화 · 키 C"))
                ToggleUpgradeWindow();
            if (TrainableNow()) UiDot(new Rect(layout.Upgrade.xMax - 13f, layout.Upgrade.y - 3f, 14f, 14f), UiYellow);
            int unread = unreadReceipts + unreadNotices;
            if (UiButton(layout.Alerts, "알림", tooltip: "지난 알림과 영수증 보관함"))
            {
                if (messageArchiveOpen) CloseMessageArchive();
                else
                {
                    ClearStationCardOrders();
                    CloseShop();
                    messageArchiveOpen = true;
                }
            }
            UiBadge(layout.Alerts, unread);
            if (UiButton(layout.Menu, "메뉴", tooltip: "설정 · 저장하고 타이틀로 (Esc)"))
                OpenGameMenu();
        }

        private void TogglePauseFromHud()
        {
            if (SpeedLocked && !paused) return;
            paused = !paused;
            Debug.Log(paused ? "[배속] 일시정지" : $"[배속] 재개 {CurrentTimeScale:F0}x");
        }

        /// <summary>Esc를 눌러 메뉴가 열리는 것과 같은 상태로 연다(진행 중인 선택 · 명령 대기는 그대로 둔다).</summary>
        private void OpenGameMenu()
        {
            shellMode = ShellMode.Paused;
            settingsOpen = false;
        }
    }
}
