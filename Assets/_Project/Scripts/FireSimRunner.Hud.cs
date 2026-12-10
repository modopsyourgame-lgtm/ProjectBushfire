using Bushfire.Diagnostics;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Bushfire.Game;
using Bushfire.Units;
using Bushfire.Render;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const float HudTopHeight = 42f;

        // 하단 바 — 버튼이 구역 높이를 채운다. 1080p에서도 720p에서도 같은 픽셀 높이이며(IMGUI는 해상도에 비례하지 않는다)
        // 바 높이는 「버튼 최소 높이 × 두 줄」에서 거꾸로 정한다 — 버튼을 얇게 만드는 값이 따로 있을 수 없게.
        // 12-07 플레이 확인 「버튼을 세로로 길게」: 전술 버튼 38 → 52px, 바 130 → 158px. 내 소방서 칸은 한 줄짜리 타일이 머리줄 아래 전체
        // (158 − 20 − 28 = 110px)를 채운다.
        private const float HudBarButtonMinHeight = 52f;
        private const int HudBarBaseColumns = 5;   // 본부 + 후보지 넷(FireStation.FindGarageSites가 2×2)
        private const int HudBarButtonRows = 2;
        private const float HudBarPadding = 10f;
        private const float HudBarHeaderGap = 4f;
        private const float HudBottomHeight = HudBarPadding * 2f + HudLine + HudBarHeaderGap +
            HudBarButtonRows * HudBarButtonMinHeight + (HudBarButtonRows - 1) * HudGap;
        private const int HudMinimumFont = 14;
        private const float HudTopOpacity = 0.72f;
        private const float HudLine = 24f;
        private const float HudGap = 6f;

        private enum EquipmentTab { Ground, Air, Upgrades, Stations, Facilities }
        private enum HudOrder { None, Point, Firebreak, AerialLine, PrescribedBurn }
        private EquipmentTab equipmentTab;
        private HudOrder hudOrder;
        private readonly List<Vector2Int> burnBrushCells = new();
        private readonly HashSet<Vector2Int> burnBrushSet = new();
        private Vector2Int burnBrushPrevious;
        private bool showHudDebug;
        private int openedStation = -1;
        private int pendingTransfer = -1;
        private int upgradeTruck = -1;
        private bool bringTruck;
        private string stationNotice = "";
        private Vector2 equipmentScroll, stationScroll;
        private GUIStyle hudLabel, hudWrappedLabel, hudValue, hudButton, hudBaseCenter;
        private string hudTooltip;
        private bool auditHudText;
        private int hudTextCount, hudEllipsisCount;
        private int hudBottomDrawn;   // 검사 전용 — 하단 바를 끝까지 그린 Repaint 수(그리는 도중 예외가 나면 안 오른다)
        private string hudTextError;

        private bool UsesFieldHud => ContinuousIncidentPlay && selfTestMode != "continuous-flow";
        private static Rect HudTopRect => new(0f, 0f, Screen.width, HudTopHeight);
        private static Rect HudBottomRect => new(0f, Screen.height - HudBottomHeight, Screen.width, HudBottomHeight);
        private static Rect HudStationRect => new(Screen.width - 398f, HudTopHeight + 6f, 392f,
            Mathf.Max(0f, Screen.height - HudTopHeight - HudBottomHeight - 12f));
        private static Rect HudScoreRect => new(10f, HudTopHeight + 6f, 222f, HudLine * 4 + 12f);
        private static Rect HudDebugRect => new(10f, 166f, 306f, 252f);
        private static Rect HudShopRect
        {
            get
            {
                float width = Mathf.Min(970f, Screen.width - 342f);
                float left = Mathf.Min((Screen.width - width) * .5f, Screen.width - width - 320f);
                return new Rect(left, HudTopHeight + 16f, width,
                    Screen.height - HudTopHeight - HudBottomHeight - 32f);
            }
        }

        private Rect EquipmentShopRect
        {
            get
            {
                Rect box = HudShopRect;
                Rect guide = GuidancePanelRect();
                if (guide.width > 0f && box.Overlaps(guide))
                {
                    float left = guide.xMax + HudGap;
                    float right = Mathf.Max(box.xMax, Mathf.Min(Screen.width - HudGap, left + Mathf.Min(box.width, 440f)));
                    box = Rect.MinMaxRect(left, box.yMin, right, box.yMax);
                }
                return box;
            }
        }

        private static Rect HudInset(Rect rect, float amount) =>
            new(rect.x + amount, rect.y + amount, rect.width - 2 * amount, rect.height - 2 * amount);

        private static Rect HudRow(Rect rect, float y, float height = HudLine) =>
            new(rect.x, rect.y + y, rect.width, height);

        private static Rect HudColumn(Rect rect, int index, int count, float gap = HudGap)
        {
            float width = (rect.width - gap * (count - 1)) / count;
            return new Rect(rect.x + index * (width + gap), rect.y, width, rect.height);
        }

        private void EnsureHudStyles()
        {
            if (hudLabel != null) return;
            hudLabel = new GUIStyle(GUI.skin.label) { fontSize = HudMinimumFont, wordWrap = false,
                clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, richText = false,
                padding = new RectOffset(3, 3, 0, 0), fixedHeight = 0f };
            hudWrappedLabel = new GUIStyle(hudLabel) { wordWrap = true };
            hudValue = new GUIStyle(hudLabel) { alignment = TextAnchor.MiddleRight };
            hudBaseCenter = new GUIStyle(hudLabel) { alignment = TextAnchor.MiddleCenter };
            hudButton = new GUIStyle(GUI.skin.button) { fontSize = HudMinimumFont, wordWrap = false,
                clipping = TextClipping.Clip, alignment = TextAnchor.MiddleCenter, richText = false,
                padding = new RectOffset(6, 6, 0, 0), fixedHeight = 0f };
            hudLabel.CalcSize(new GUIContent(ActivePhaseText(0f)));
        }

        private GUIContent FitHudText(Rect slot, string full, GUIStyle style)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.HudTextFit);
            string text = full.Replace('\r', ' ').Replace('\n', ' ');
            var content = new GUIContent(text);
            Vector2 measured = style.CalcSize(content);
            if (measured.x > slot.width)
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    int mid = (low + high + 1) / 2;
                    content.text = text.Substring(0, mid) + "…";
                    if (style.CalcSize(content).x <= slot.width) low = mid;
                    else high = mid - 1;
                }
                if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
                content.text = text.Substring(0, low) + "…";
                content.tooltip = full;
                if (auditHudText) hudEllipsisCount++;
            }

            if (auditHudText && Event.current.type == EventType.Repaint)
            {
                hudTextCount++;
                Vector2 size = style.CalcSize(content);
                if (size.x > slot.width + .5f || size.y > slot.height + .5f ||
                    content.text.Contains("\n") || (content.tooltip != null && content.tooltip.Length > 0 && !content.text.EndsWith("…")))
                    hudTextError ??= $"{content.text} {size} / {slot}";
            }
            return content;
        }

        private void HudLabel(Rect rect, string text, bool number = false)
        {
            GUIStyle style = number ? hudValue : hudLabel;
            GUI.Label(rect, FitHudText(rect, text, style), style);
        }

        private bool HudButton(Rect rect, string text, bool enabled = true)
        {
            using var control = new GuiEnabledScope(enabled);
            return GUI.Button(rect, FitHudText(rect, text, hudButton), hudButton);
        }

        private void HudBackground(Rect rect, float opacity = 1f)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color saved = GUI.color;
            Color background = gridRenderer.Palette.BlueprintBackgroundColor;
            background.a = opacity;
            GUI.color = background;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = saved;
        }

        private bool BlocksFieldHudPointer(Vector2 point) => UsesFieldHud &&
            (HudTopRect.Contains(point) || HudBottomRect.Contains(point) ||
             (openedStation >= 0 && !messageArchiveOpen && HudStationRect.Contains(point)) || HudScoreRect.Contains(point) ||
             (showHudDebug && HudDebugRect.Contains(point)) || shopOpen || GuidancePanelRect().Contains(point) ||
             BlocksIncidentHudPointer(point));

        private bool ToggleHudDebug()
        {
            showHudDebug = !showHudDebug;
            return showHudDebug;
        }

        private void DrawFieldHud()
        {
            EnsureHudStyles();
            if (Event.current.type == EventType.Repaint) ClearGuidanceTarget();
            using (LongFrameRecorder.Measure(LongFrameSection.HudTop)) DrawHudTop();
            if (!shopOpen)
            {
                using (LongFrameRecorder.Measure(LongFrameSection.HudScore))
                    DrawHudScore();
                using (LongFrameRecorder.Measure(LongFrameSection.HudStations))
                    DrawStoredStations();
                DrawHudBottom();
                if (openedStation >= 0 && !messageArchiveOpen) DrawHudStation();
                using (LongFrameRecorder.Measure(LongFrameSection.HudAlerts))
                    DrawAlerts();
                using (LongFrameRecorder.Measure(LongFrameSection.HudIgnition))
                    DrawIgnitionAlert();
                DrawFirebreakPlan();
                if (showHudDebug) DrawHudDebug();
            }
            else
            {
                DrawHudBottom();
                DrawEquipmentShop();
            }
            if (!shopOpen && Time.unscaledTime < toastUntil && !string.IsNullOrEmpty(toastText))
            {
                Rect toast = HudShellNoticeRect;
                HudBackground(toast);
                DrawHudShellNotice(HudInset(toast, 2f));
            }
            using (LongFrameRecorder.Measure(LongFrameSection.HudMessages))
                DrawFieldMessages();
            DrawTutorialHighlight();
            DrawGuidanceSpotlight();
            DrawGuidancePanel();
            hudTooltip = GUI.tooltip;
            if (!GuidanceLocksInput && Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(hudTooltip))
            {
                Vector2 cursor = Event.current.mousePosition;
                float width = Mathf.Min(Screen.width - 20f, hudLabel.CalcSize(new GUIContent(hudTooltip)).x + 14f);
                var tip = new Rect(Mathf.Clamp(cursor.x + 10f, 8f, Screen.width - width - 8f),
                    Mathf.Clamp(cursor.y + 18f, 8f, Screen.height - HudLine - 12f), width, HudLine + 4f);
                HudBackground(tip);
                HudLabel(HudInset(tip, 2f), hudTooltip);
            }
        }

        private void DrawHudShellNotice(Rect rect)
        {
            if (Time.unscaledTime >= toastUntil || string.IsNullOrEmpty(toastText)) return;
            Color previous = GUI.contentColor;
            if (toastError) GUI.contentColor = new Color(1f, .55f, .45f);
            HudLabel(rect, toastText);
            GUI.contentColor = previous;
        }

        private static string ActivePhaseText(float elapsed) => $"화재 진행 {elapsed:F1}분";

        private void DrawHudTop()
        {
            HudBackground(HudTopRect, HudTopOpacity);
            Rect row = HudInset(HudTopRect, 8f);
            var shop = new Rect(row.xMax - 250f, row.y, 122f, row.height);
            var metrics = new Rect(row.x, row.y, shop.x - row.x - 10f, row.height);
            string season = $"{mission.Season.Name} {mission.Season.Year}년차 · {mission.Season.RemainingGameMinutes:F0}분 남음";
            string phase = mission.Phase switch
            {
                MissionPhase.Standby => $"발화 대기 {Mathf.Max(0f, mission.MinutesUntilIgnition):F1}분",
                MissionPhase.Active => ActivePhaseText(mission.ElapsedGameMinutes),
                MissionPhase.OffSeason => "비화재 계절",
                _ => "정산",
            };
            HudLabel(HudColumn(metrics, 0, 4), season);
            HudLabel(HudColumn(metrics, 1, 4), phase);
            HudLabel(HudColumn(metrics, 2, 4), $"{profile.Points:N0}점", number: true);
            HudLabel(HudColumn(metrics, 3, 4), paused ? "일시정지" : $"배속 {CurrentTimeScale:F0}×", number: true);
            RegisterGuidanceTarget(GuidanceTarget.Shop, shop);
            if (HudButton(shop, "장비 상점"))
            {
                if (shopOpen) CloseShop();
                else OpenShop();
            }
        }

        private void DrawHudScore()
        {
            Rect box = HudScoreRect;
            HudBackground(box);
            var row = HudInset(box, 6f);
            DrawHudValue(row, 0, "진화한 셀", $"{grid.SuppressedCount:N0}");
            DrawHudValue(row, HudLine, "방화선", $"{grid.FirebreakCount:N0}셀");
            DrawHudValue(row, HudLine * 2, "지켜낸 가연지", $"{grid.UnburntFlammableCount:N0}");
            DrawHudValue(row, HudLine * 3, "대원 생환", $"{unitManager.CrewAlive}/{unitManager.CrewTotal}");
        }

        private void DrawHudDebug()
        {
            Rect box = HudDebugRect;
            HudBackground(box);
            Rect row = HudInset(box, 6f);
            HudLabel(HudRow(row, 0), $"연소중 {grid.BurningCount} · 비화 {grid.SpotFireCount}회");
            HudLabel(HudRow(row, HudLine), $"진화 {suppressionsPerMinute:F0}/분 · 착화 {ignitionsPerMinute:F0}/분");
            HudLabel(HudRow(row, HudLine * 2), $"화선 {grid.PerimeterCells}셀 · 통제율 {grid.ContainmentFraction:P0}");
            HudLabel(HudRow(row, HudLine * 3), $"소진 {grid.BurntCount}셀 · 영향 {grid.AffectedCount}셀");
            HudLabel(HudRow(row, HudLine * 4), $"확산 {grid.InstantSpreadSimPerSecond:F2}m/시뮬초");
            HudLabel(HudRow(row, HudLine * 5), $"풍하 {grid.MaxDownwindCells:F1}셀 · 반경 {grid.MaxRadiusCells:F1}셀");
            HudLabel(HudRow(row, HudLine * 6), $"선택 {unitManager.Selected.Count}개 · {gridRenderer.ViewName}");
            HudLabel(HudRow(row, HudLine * 7), DescribeView());
            HudLabel(HudRow(row, HudLine * 8), DescribeWindNow());
            HudLabel(HudRow(row, HudLine * 9), $"지형 음영 {gridRenderer.TerrainShadeLevel}/{FireGridRenderer.TerrainShadeLevelCount}단계 · F4");
            DrawCellTooltip();
        }

        private void DrawHudValue(Rect box, float top, string label, string value)
        {
            Rect row = HudRow(box, top);
            HudLabel(HudColumn(row, 0, 2), label);
            HudLabel(HudColumn(row, 1, 2), value, number: true);
        }

        /// <summary>하단 바의 세 구역(내 소방서 · 선택한 유닛 · 전술). 그리기와 검사가 같은 사각형을 쓴다.</summary>
        private static void HudBarSections(out Rect bases, out Rect selected, out Rect tactics)
        {
            Rect row = HudInset(HudBottomRect, HudBarPadding);
            bases = new Rect(row.x, row.y, row.width * .42f - 10f, row.height);
            selected = new Rect(row.x + row.width * .42f, row.y, row.width * .22f - 10f, row.height);
            tactics = new Rect(row.x + row.width * .64f, row.y, row.width * .36f, row.height);
        }

        /// <summary>
        /// 구역 안의 버튼 사각형. 버튼은 머리줄 아래에서 구역 아래끝까지를 두 줄로 나눠 채운다(세 칸씩). 두 줄을 넘는 칸 번호는
        /// 그릴 자리가 없으므로 빈 사각형을 돌려준다 — 바 높이를 늘리지 않고 버튼을 얇게 만들지도 않는다.
        /// </summary>
        private static Rect HudBarButton(Rect section, int slot, int columns = 3)
        {
            int rowIndex = slot / columns;
            if (rowIndex >= HudBarButtonRows) return default;
            float top = HudLine + HudBarHeaderGap;
            float height = (section.height - top - HudGap * (HudBarButtonRows - 1)) / HudBarButtonRows;
            var row = new Rect(section.x, section.y + top + rowIndex * (height + HudGap), section.width, height);
            return HudColumn(row, slot % columns, columns);
        }

        /// <summary>
        /// 내 소방서 타일 — 한 줄짜리, 머리줄 아래에서 구역 아래끝까지 전부. 다섯 칸(본부 + 후보지 넷)이 고정 자리라
        /// 기지를 사도 기존 타일이 옮겨 다니지 않는다. 범위 밖 번호는 빈 사각형.
        /// </summary>
        private Rect HudBaseTile(Rect section, int slot, int row = 0)
        {
            if (slot < 0 || slot >= HudBarBaseColumns) return default;
            float top = HudLine + HudBarHeaderGap;
            float height = section.height - top;
            if (profile.HasAirStations) height = (height - HudGap) * .5f;
            return HudColumn(new Rect(section.x, section.y + top + row * (height + HudGap), section.width, height),
                slot, HudBarBaseColumns);
        }

        private readonly struct HudTactic
        {
            public readonly string Text;
            public readonly Action Action;
            public readonly bool Enabled;
            public HudTactic(string text, Action action, bool enabled = true) { Text = text; Action = action; Enabled = enabled; }
        }

        /// <summary>지금 선택으로 하단 바 전술 칸에 놓일 버튼들. 그리는 쪽과 검사가 같은 목록을 읽는다.</summary>
        private List<HudTactic> HudTactics()
        {
            var tactics = new List<HudTactic>();
            if (InWinter)
                tactics.Add(new HudTactic("계획 소각 · P", BeginPrescribedBurnOrder));
            if (HasPointCommand()) tactics.Add(new HudTactic("지점 명령 · 우클릭", () => SetHudOrder(HudOrder.Point)));
            if (unitManager.HasTruckSelected)
                tactics.Add(new HudTactic("예방 살수 · T", ToggleSprayAim));
            if (unitManager.HasTruckSelected || HasSelectedStationAircraft())
                tactics.Add(new HudTactic("귀소 · 기지 우클릭", ReturnHudSelection));
            if (unitManager.HasCrewSelected) tactics.Add(new HudTactic("방화선 · 우드래그", () => SetHudOrder(HudOrder.Firebreak)));
            if (unitManager.HasLineAircraftSelected) tactics.Add(new HudTactic("선 투하 · 우드래그", () => SetHudOrder(HudOrder.AerialLine)));
            if (unitManager.Selected.Count > 0) tactics.Add(new HudTactic("긴급 이탈 · X", RetreatSelection));
            return tactics;
        }

        private void DrawHudBottom()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.HudBottom);
            HudBackground(HudBottomRect);
            HudBarSections(out Rect bases, out Rect selected, out Rect tactics);
            HudLabel(HudRow(bases, 0f), "내 소방서");
            HudLabel(HudRow(selected, 0f), "선택한 유닛");
            HudLabel(HudRow(tactics, 0f), "전술");
            if (InWinter && !SpeedLocked && HudButton(new Rect(tactics.xMax - 132f, tactics.y, 132f, HudLine),
                $"겨울 {WinterFastForward:F0}× [5]")) SelectPlaybackSpeed(timeScaleOptions.Length);
            for (int i = 0; i <= profile.Garages.Count; i++)
            {
                int index = i;
                Rect tile = HudBaseTile(bases, i);
                if (tile.width <= 0f) break;
                if (i == 0 && !shopOpen) RegisterGuidanceTarget(GuidanceTarget.Headquarters, tile);
                if (HudBaseTileButton(tile, i, !shopOpen)) ClickHudBaseTile(index);
            }
            if (profile.HasAirStations)
            {
                foreach (FireStation site in session.AirSites)
                    if (profile.OwnsAirStation(site.AirStationId) &&
                        HudBaseTileButton(HudBaseTile(bases, site.AirStationId - FireStation.FirstAirStation, 1),
                            site.AirStationId, !shopOpen))
                        OpenHudStation(site.AirStationId, focus: true);
            }

            var units = unitManager.Selected;
            if (units.Count == 1)
            {
                Unit unit = units[0];
                HudLabel(HudRow(selected, HudLine), $"{unit.Name} · {UnitTypeName(unit)}");
                HudLabel(HudRow(selected, HudLine * 2), unit is FireTruck truck
                    ? $"물 {truck.Water:N0}/{truck.WaterCapacity:N0}L · {unit.StatusText}"
                    : unit is Aircraft aircraft ? $"적재 {aircraft.Load:N0}/{aircraft.Capacity:N0}L · {unit.StatusText}" : unit.StatusText);
            }
            else if (units.Count > 1)
            {
                HudLabel(HudRow(selected, HudLine), $"{units.Count}개 선택");
                var counts = new Dictionary<string, int>();
                foreach (var unit in units)
                {
                    string type = UnitTypeName(unit);
                    counts.TryGetValue(type, out int count);
                    counts[type] = count + 1;
                }
                HudLabel(HudRow(selected, HudLine * 2),
                    string.Join(" · ", System.Linq.Enumerable.Select(counts, pair => $"{pair.Key} {pair.Value}")));
            }
            else HudLabel(HudRow(selected, HudLine), "선택 없음");

            List<HudTactic> commands = HudTactics();
            for (int slot = 0; slot < commands.Count; slot++)
            {
                Rect button = HudBarButton(tactics, slot);
                if (button.width <= 0f) break;
                if (slot == 0 && InWinter && !shopOpen) RegisterGuidanceTarget(GuidanceTarget.BurnTool, button);
                if (HudButton(button, commands[slot].Text, !shopOpen && commands[slot].Enabled)) commands[slot].Action();
            }
            if (auditHudText && Event.current.type == EventType.Repaint) hudBottomDrawn++;
        }

        /// <summary>내 소방서 타일 한 칸 — 윗줄 기지 이름, 아랫줄 대기 대수. 두 줄 다 칸에 맞춰 줄이고(…) 전체는 툴팁으로 둔다.</summary>
        private bool HudBaseTileButton(Rect tile, int index, bool enabled)
        {
            using var control = new GuiEnabledScope(enabled);
            bool clicked = GUI.Button(tile, GUIContent.none, hudButton);
            DrawStationHighlight(tile, index);
            Rect inner = HudInset(tile, 4f);
            float half = inner.height * .5f;
            float line = Mathf.Min(HudLine, half - 1f);
            GUIStyle centered = hudBaseCenter;
            Rect title = new(inner.x, inner.y + half - line - 1f, inner.width, line);
            Rect status = new(inner.x, inner.y + half + 1f, inner.width, line);
            GUI.Label(title, FitHudText(title, StationName(index), centered), centered);
            int count = StationReadyCount(index);
            GUI.Label(status, FitHudText(status, $"대기 {count}대", centered), centered);
            return clicked;
        }

        private bool HasPointCommand()
        {
            foreach (Unit unit in unitManager.Selected)
                if (!unit.Lost && unit is FireTruck or CrewSquad or Bulldozer or Aircraft { UsesLine: false }) return true;
            return false;
        }

        private void SetHudOrder(HudOrder order)
        {
            stationCardOrderPending = false;
            sprayAimMode = false;
            hudOrder = order;
            ResetMapPointer();
        }

        private void ToggleSprayAim()
        {
            stationCardOrderPending = false;
            hudOrder = HudOrder.None;
            if (!unitManager.HasTruckSelected && !sprayAimMode)
                Debug.LogWarning("[명령] 살수하려면 먼저 소방차를 선택할 것.");
            sprayAimMode = !sprayAimMode && unitManager.HasTruckSelected;
        }

        private void RetreatSelection() => Debug.Log($"[명령] {unitManager.OrderEmergencyRetreat(grid)}");

        private void ReportUnitOrder(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Debug.Log($"[명령] {message}");
            NotifyCommandIssued();
        }

        private void ClickHudBaseTile(int station)
        {
            bool tutorialHeadquarters = station == 0 && tutorialStep == TutorialStep.Headquarters;
            OpenHudStation(station, focus: !tutorialHeadquarters);
            if (tutorialHeadquarters) AdvanceTutorial(TutorialStep.Headquarters);
            if (station == 0) AdvanceWinterTutorial(WinterTutorialStep.Headquarters);
        }

        private string OrderGroundPoint(Vector2Int cell, bool useRoads)
        {
            string message = unitManager.CommandAt(grid, cell, useRoads, out bool dispatchedTruck);
            if (dispatchedTruck) AdvanceTutorial(TutorialStep.Dispatch);
            return message;
        }

        private string OrderFieldLine(HudOrder order, Vector2 from, Vector2 to)
        {
            var line = LineCells(ToCell(from), ToCell(to));
            if (order == HudOrder.Firebreak)
            {
                string result = unitManager.CommandFirebreak(line);
                if (unitManager.HasCrewSelected) AdvanceTutorial(TutorialStep.Firebreak);
                return result;
            }
            string message = unitManager.CommandAerialLine(grid, line, out string refusal);
            if (!string.IsNullOrEmpty(refusal)) ShowShellToast(refusal, error: true);
            return message;
        }

        private void BeginPrescribedBurnOrder()
        {
            if (!InWinter || shopOpen) return;
            foreach (Unit unit in unitManager.Selected)
            {
                if (unit is not CrewSquad { Lost: false }) continue;
                SetHudOrder(HudOrder.PrescribedBurn);
                ShowShellToast("지도를 왼쪽 버튼으로 눌러 끌며 소각할 칸을 칠하세요.");
                AdvanceWinterTutorial(WinterTutorialStep.BurnTool);
                return;
            }
            ShowShellToast("계획 소각을 맡길 대원 분대를 선택하세요.", error: true);
        }

        private void PaintBurnBrush(Vector2Int center)
        {
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (x * x + y * y > 1) continue;
                Vector2Int cell = center + new Vector2Int(x, y);
                if (grid.CanPrescribedBurn(cell) && burnBrushSet.Add(cell))
                    burnBrushCells.Add(cell);
            }
        }

        private void ApplyPrescribedBurnBrush(Mouse mouse, Vector2Int cell)
        {
            if (mouse.leftButton.wasPressedThisFrame)
            {
                leftDragging = true;
                burnBrushPrevious = cell;
                PaintBurnBrush(cell);
                gridRenderer.PrescribedBurnPreview = burnBrushCells;
            }
            if (!leftDragging) return;

            if (cell != burnBrushPrevious)
            {
                foreach (Vector2Int center in LineCells(burnBrushPrevious, cell)) PaintBurnBrush(center);
                burnBrushPrevious = cell;
            }
            if (!mouse.leftButton.wasReleasedThisFrame) return;

            bool ordered = session.TryOrderPrescribedBurn(burnBrushCells, out string message);
            ShowShellToast(message, error: !ordered);
            if (ordered)
            {
                NotifyCommandIssued();
                AdvanceWinterTutorial(WinterTutorialStep.PlanBurn);
            }
            SetHudOrder(HudOrder.None);
        }

        private bool ApplyHudOrder(Mouse mouse, Vector2 point, Vector2 screen)
        {
            if (hudOrder == HudOrder.None) return false;
            if (mouse.rightButton.wasPressedThisFrame)
            {
                hudOrder = HudOrder.None;
                ResetMapPointer();
                return true;
            }
            if (hudOrder == HudOrder.PrescribedBurn)
            {
                ApplyPrescribedBurnBrush(mouse, ToCell(point));
                return true;
            }
            if (mouse.leftButton.wasPressedThisFrame)
            {
                leftDragging = true;
                leftDragStart = point;
                leftDragScreenStart = screen;
            }
            if (leftDragging && mouse.leftButton.wasReleasedThisFrame)
            {
                if (hudOrder == HudOrder.Point)
                    ReportUnitOrder(OrderGroundPoint(ToCell(point), useRoads: true));
                else if (Vector2.Distance(leftDragScreenStart, screen) >= dragThresholdPixels)
                    ReportUnitOrder(OrderFieldLine(hudOrder, leftDragStart, point));
                hudOrder = HudOrder.None;
                ResetMapPointer();
            }
            else if (leftDragging && hudOrder != HudOrder.Point)
            {
                var line = LineCells(ToCell(leftDragStart), ToCell(point));
                if (hudOrder == HudOrder.Firebreak)
                {
                    gridRenderer.FirebreakPreview = line;
                    UpdateFirebreakPlan(line);
                }
                else gridRenderer.RetardantPreview = line;
            }
            return true;
        }

        private static string UnitTypeName(Unit unit) => unit switch
        {
            FireTruck => "소방차",
            Bulldozer => "불도저",
            CrewSquad => "대원",
            Aircraft aircraft => AircraftName(aircraft.Kind),
            _ => "유닛",
        };

        private static string AircraftName(AircraftKind kind) => kind switch
        {
            AircraftKind.LightHeli => "경헬기",
            AircraftKind.MediumHeli => "중형 헬기",
            AircraftKind.Seat => "SEAT",
            AircraftKind.Lat => "대형 공중급수기",
            _ => "스쿠퍼",
        };

        private FireStation HudStation(int index)
        {
            if (index >= FireStation.FirstAirStation && profile.OwnsAirStation(index))
                foreach (FireStation site in session.AirSites)
                    if (site.AirStationId == index) return site;
            if (index < 0 || index > profile.Garages.Count) return null;
            if (index < unitManager.Stations.Count) return unitManager.Stations[index];
            foreach (FireStation site in session.GarageSites)
                if (site.Cell == profile.Garages[index - 1]) return site;
            return null;
        }

        private void OpenHudStation(int index, bool focus)
        {
            FireStation station = HudStation(index);
            if (station == null) return;
            ClearStationCardOrders();
            openedStation = index;
            pendingTransfer = upgradeTruck = -1;
            bringTruck = false;
            stationScroll = Vector2.zero;
            stationNotice = "";
            airTransfer = null;
            if (!station.IsAirStation) SelectStoredTrucksKeepingEmpty(station, index);
            followTarget = null;
            if (focus)
            {
                FocusOnGarage(station);
                MoveCamera(CameraHeading * Vector3.right * (zoomVisibleCells * config.CellSizeMeters * .24f));
            }
        }

        /// <summary>
        /// 기지를 눌러 그 기지의 대기 차량을 선택한다. 12-07 플레이 확인 「소방서 1 → 모두 이탈 → 다시 소방서 1을 누르면 전술 칸이 사라진다」의
        /// 원인은 <see cref="UnitManager.SelectStoredTrucks"/>가 선택을 먼저 비우고 대기 차량을 채우는데, 대기 차량이 0대면 빈 선택으로 바뀌는 것이었다.
        /// 규칙: 대기 차량이 0대이면 선택을 그대로 두고 카메라 · 패널만 연다(호출한 쪽) — 토스트로 이유만 알린다.
        /// </summary>
        private void SelectStoredTrucksKeepingEmpty(FireStation station, int index)
        {
            if (StoredTruckCount(station) == 0)
            {
                ShowShellToast($"{StationName(index)} · 대기 중인 소방차 없음");
                return;
            }
            unitManager.SelectStoredTrucks(station);
        }

        private void ShowUnitLocation(Unit unit)
        {
            followTarget = null;
            float size = config.CellSizeMeters;
            var point = gridRenderer.transform.TransformPoint(new Vector3(unit.Position.x * size, 0f, unit.Position.y * size));
            float offset = openedStation >= 0 ? zoomVisibleCells * size * .24f : 0f;
            cameraFocus = point + CameraHeading * Vector3.right * offset;
            ApplyCamera();
        }

        private bool ReturnHudTruck(FireTruck truck, FireStation station = null)
        {
            station ??= truck.StorageStation;
            if (truck.Lost || truck.IsStored || truck.IsTraining || station == null || truck.StorageStation != station) return false;
            truck.OrderReturnToStation(grid, config);
            return true;
        }

        private void ReturnHudSelection()
        {
            bool issued = false, airIssued = false;
            foreach (Unit unit in unitManager.Selected)
                if (unit is FireTruck truck) issued |= ReturnHudTruck(truck);
                else if (unit is Aircraft aircraft) airIssued |= ReturnStationAircraft(aircraft);
            if (airIssued) ReportUnitOrder("소속 기지로 복귀");
            else if (issued) ReportUnitOrder("소방서로 복귀");
            else if (HasSelectedStationAircraft()) ShowShellToast("돌아갈 항공기가 없습니다");
            else ShowShellToast("돌아갈 소방차가 없습니다");
        }

        private int ReturnHudStationTrucks(int index)
        {
            FireStation station = HudStation(index);
            if (station == null) return 0;
            int count = 0;
            foreach (FireTruck truck in unitManager.Trucks)
                if (ReturnHudTruck(truck, station)) count++;
            if (count > 0) ReportUnitOrder("소방서로 복귀");
            return count;
        }

        private bool TransferHudTruck(int truck, int station)
        {
            bool changed = AssignStationTruck(truck, station);
            stationNotice = shopMessage;
            if (changed)
            {
                ClearStationCardOrders();
                pendingTransfer = -1;
                bringTruck = false;
            }
            return changed;
        }

        private bool BuyHudTruck(int station)
        {
            session.SyncShopYear();
            bool bought = session.TryBuyTruckForStation(station, out stationNotice);
            stationNotice = Retime(stationNotice);
            return bought;
        }
    }
}
