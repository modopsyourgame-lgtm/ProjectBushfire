using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        // 장비 이름표(도시 다듬기 · 2026-12-16 · Wargame: Red Dragon 방식) — 장비마다 머리 위에 늘 떠 있는 작은 표지: 종류 아이콘 + 짧은 이름(소방차 3) + 물 게이지(물을 싣는 장비만).
        // 카메라 거리와 상관없이 화면 크기가 같고, 먼 줌의 24px 아이콘을 <b>대신한다</b>(이름표 안에 아이콘이 들어 있어 따로 둘이 안 보인다).
        // 선택하면 이름표가 밝게 뒤집히고(밝은 바탕 · 진한 글자) 테두리가 생기며, 마우스를 올리면 살짝 밝아진다. 숫자는 임시값.
        private const float UnitLabelHeight = 24f, UnitLabelIconSize = 18f, UnitLabelGaugeHeight = 3f, UnitLabelPad = 4f;
        private const float UnitLabelRaise = 12f;   // 장비 몸통 화면 점에서 이름표 아래 끝까지(px)
        private const float UnitIconShowCells = 72f, UnitIconHideCells = 64f;
        private bool UnitIconsVisible { get; set; }

        /// <summary>이름표 한 개 — 화면 사각형(GUI 좌표) · 글자 · 게이지(−1 = 없음).</summary>
        private struct UnitLabel
        {
            public Rect Rect;
            public string Text;
            public float Gauge;
        }

        private readonly Dictionary<Unit, UnitLabel> unitLabels = new();
        private readonly Dictionary<Unit, Rect> unitIconRects = new();   // 눌러 고르는 자리(= 이름표 사각형)
        private readonly Dictionary<string, float> unitLabelWidths = new();
        private readonly Dictionary<string, int> unitLabelCounts = new();
        private GUIStyle unitLabelStyle;

        private void UpdateUnitIconVisibility(float cells)
        {
            if (cells >= UnitIconShowCells) UnitIconsVisible = true;
            else if (cells <= UnitIconHideCells) UnitIconsVisible = false;
        }

        // Unit markers share the equipment shop's Tabler texture cache. Draw-time tint follows each model.
        private Texture2D UnitIconTexture(Unit unit)
        {
            string file = unit switch
            {
                FireTruck => "truck.png",
                Bulldozer => "bulldozer.png",
                CrewSquad => "helmet.png",
                Aircraft { Kind: AircraftKind.LightHeli or AircraftKind.MediumHeli } => "helicopter.png",
                Aircraft => "plane.png",
                _ => null,
            };
            return file != null ? EquipmentIcon(file, 255) : null;
        }

        private Color32 UnitIconColor(Unit unit) => unit switch
        {
            FireTruck => gridRenderer.Palette.FireTruckColor,
            Bulldozer => gridRenderer.Palette.BulldozerColor,
            CrewSquad => gridRenderer.Palette.CrewSquadColor,
            Aircraft { IsScooper: true } => gridRenderer.Palette.ScooperColor,
            _ => gridRenderer.Palette.AircraftColor,
        };

        /// <summary>이름표에 적는 종류 이름(짧게).</summary>
        internal static string UnitKindName(Unit unit) => unit switch
        {
            LadderTruck => "사다리차",
            WaterTender => "급수차",
            FireTruck => "소방차",
            Bulldozer => "불도저",
            CrewSquad => "대원",
            Aircraft { Kind: AircraftKind.LightHeli } => "경헬기",
            Aircraft { Kind: AircraftKind.MediumHeli } => "중형헬기",
            Aircraft { Kind: AircraftKind.Seat } => "SEAT",
            Aircraft { Kind: AircraftKind.Lat } => "공중급수기",
            Aircraft { IsScooper: true } => "스쿠퍼",
            _ => unit.Name,
        };

        /// <summary>물 게이지(0~1 · 물을 싣는 장비만 · 없으면 −1). SEAT는 물이 아니라 지연제라 안 단다.</summary>
        internal static float UnitWaterGauge(Unit unit) => unit switch
        {
            FireTruck truck when truck.WaterCapacity > 0f => Mathf.Clamp01(truck.Water / truck.WaterCapacity),
            Aircraft { Kind: AircraftKind.Seat } => -1f,
            Aircraft craft when craft.Capacity > 0f => craft.LoadFraction,
            _ => -1f,
        };

        private float UnitLabelWidth(string text)
        {
            if (unitLabelWidths.TryGetValue(text, out float width)) return width;
            EnsureHudStyles();
            unitLabelStyle ??= new GUIStyle(hudLabel) { padding = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.MiddleLeft };
            width = Mathf.Ceil(unitLabelStyle.CalcSize(new GUIContent(text)).x);
            unitLabelWidths[text] = width;
            return width;
        }

        private void LayoutUnitIcons(Rect area)
        {
            unitIconRects.Clear();
            unitLabels.Clear();
            if (ShellBlocksGame || (shopOpen && !ManagingStations) || unitManager == null) return;
            int hudObstacles = labelObstacles.Count;
            unitLabelCounts.Clear();
            foreach (Unit unit in unitManager.Units)
            {
                string kind = UnitKindName(unit);
                unitLabelCounts.TryGetValue(kind, out int number);
                unitLabelCounts[kind] = ++number;
                if (unit.Lost || unit is FireTruck { IsStored: true }) continue;
                if (!TryUnitScreenPoint(unit, out Vector2 body) || UnitIconTexture(unit) == null) continue;
                string text = $"{kind} {number}";
                float width = UnitLabelPad + UnitLabelIconSize + 3f + UnitLabelWidth(text) + UnitLabelPad;
                // 가까운 줌은 몸통 위로 12px 띄우고, 먼 줌(몸통 대신 이름표를 누르는 모드)은 이름표 가운데가 몸통 자리라 몸통 점을 눌러도 이름표가 눌린다.
                float raise = UnitIconsVisible ? -UnitLabelHeight * .5f : UnitLabelRaise;
                Rect label = new(body.x - width * .5f, Screen.height - body.y - raise - UnitLabelHeight, width, UnitLabelHeight);
                if (label.xMin < area.xMin || label.xMax > area.xMax || label.yMin < area.yMin || label.yMax > area.yMax)
                    continue;
                bool blocked = false;
                for (int i = 0; i < hudObstacles; i++)
                    if (label.Overlaps(labelObstacles[i])) { blocked = true; break; }
                if (blocked) continue;
                // 서로 다른 자리의 장비끼리 이름표가 겹치면 위로 쌓는다. 같은 자리(12px 안)의 장비는 겹친 채로 두어 눌러서 차례로 고른다.
                for (int stack = 0; stack < 4; stack++)
                {
                    bool overlapped = false;
                    foreach (var other in unitLabels)
                    {
                        Rect o = other.Value.Rect;
                        if (!label.Overlaps(o) || (label.center - o.center).sqrMagnitude < 12f * 12f) continue;
                        overlapped = true;
                        break;
                    }
                    if (!overlapped) break;
                    label.y -= UnitLabelHeight + 2f;
                }
                if (label.yMin < area.yMin) continue;
                unitLabels[unit] = new UnitLabel { Rect = label, Text = text, Gauge = UnitWaterGauge(unit) };
                unitIconRects.Add(unit, label);
                // A station name can move around its vehicles.
                labelObstacles.Add(label);
            }
        }

        private bool TryUnitIconRect(Unit unit, out Rect rect)
        {
            rect = default;
            if (unit == null || unit.Lost || unit is FireTruck { IsStored: true }) return false;
            LayoutStationLabels();
            return unitIconRects.TryGetValue(unit, out rect);
        }

        private static bool UnitIconContains(Rect icon, Vector2 pointer) =>
            pointer.x >= icon.xMin && pointer.x < icon.xMax && pointer.y >= icon.yMin &&
            pointer.y <= icon.yMax + .5f;

        private bool TryPickUnitIcon(Vector2 screen, bool trucksOnly, out Unit picked)
        {
            picked = null;
            Vector2 gui = new(screen.x, Screen.height - screen.y);
            Unit current = unitManager.Selected.Count == 1 ? unitManager.Selected[0] : null;
            if (trucksOnly && stationSelectedTruck >= 0 && stationSelectedTruck < unitManager.Trucks.Count)
                current = unitManager.Trucks[stationSelectedTruck];
            bool afterCurrent = false;
            foreach (Unit unit in unitManager.Units)
            {
                if (trucksOnly && unit is not FireTruck) continue;
                // 이름표를 눌러 고른다(가까운 줌에서도 · 먼 줌의 아이콘 자리 그대로). 겹친 이름표는 누를 때마다 다음 장비.
                if (!TryUnitIconRect(unit, out Rect rect) || !UnitIconContains(rect, gui)) continue;
                if (afterCurrent) { picked = unit; return true; }
                picked ??= unit;
                afterCurrent = unit == current;
            }
            return picked != null;
        }

        /// <summary>이름표 바탕 · 글자 · 테두리 색(선택 = 밝게 뒤집힘 · 올림 = 살짝 밝게). 검사가 읽는다.</summary>
        internal static void UnitLabelColors(bool selected, bool hovered, out Color fill, out Color ink, out Color border, out float borderWidth)
        {
            if (selected)
            {
                fill = new Color(.93f, .96f, 1f, 1f);
                ink = new Color(.05f, .09f, .15f, 1f);
                border = new Color(.20f, .55f, 1f, 1f);
                borderWidth = 2f;
            }
            else
            {
                fill = hovered ? new Color(.22f, .27f, .34f, .94f) : new Color(.07f, .10f, .14f, .88f);
                ink = Color.white;
                border = hovered ? new Color(.85f, .90f, 1f, .75f) : new Color(.62f, .72f, .88f, .45f);
                borderWidth = 1f;
            }
        }

        private void DrawUnitIcons()
        {
            if (Event.current.type != EventType.Repaint) return;
            LayoutStationLabels();
            if (unitLabels.Count == 0) return;
            EnsureHudStyles();
            unitLabelStyle ??= new GUIStyle(hudLabel) { padding = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.MiddleLeft };
            Color saved = GUI.color, savedContent = GUI.contentColor;
            Vector2 mouse = Event.current.mousePosition;
            foreach (var entry in unitLabels)
                if (!unitManager.IsSelected(entry.Key)) DrawLabel(entry.Key, entry.Value, false);
            // 고른 장비의 이름표는 맨 위에 — 여럿이 한 자리에 겹쳐 있어도 보인다.
            foreach (Unit unit in unitManager.Selected)
                if (unitLabels.TryGetValue(unit, out UnitLabel label)) DrawLabel(unit, label, true);
            GUI.color = saved;
            GUI.contentColor = savedContent;

            void DrawLabel(Unit unit, UnitLabel label, bool selected)
            {
                bool hovered = !selected && (gridRenderer.HoveredUnit == unit || label.Rect.Contains(mouse));
                UnitLabelColors(selected, hovered, out Color fill, out Color ink, out Color border, out float borderWidth);
                Rect r = label.Rect;
                DrawFlat(r, border);
                Rect inner = new(r.x + borderWidth, r.y + borderWidth, r.width - borderWidth * 2f, r.height - borderWidth * 2f);
                DrawFlat(inner, fill);
                Rect icon = new(r.x + UnitLabelPad, r.y + (r.height - UnitLabelIconSize) * .5f - (label.Gauge >= 0f ? 1f : 0f), UnitLabelIconSize, UnitLabelIconSize);
                GUI.color = selected ? ink : (Color)UnitIconColor(unit);
                GUI.DrawTexture(icon, UnitIconTexture(unit), ScaleMode.ScaleToFit, true);
                GUI.color = Color.white;
                GUI.contentColor = ink;
                var textRect = new Rect(icon.xMax + 3f, r.y + (label.Gauge >= 0f ? -1f : 0f), r.xMax - icon.xMax - 3f - UnitLabelPad, r.height);
                GUI.Label(textRect, label.Text, unitLabelStyle);
                if (label.Gauge >= 0f)
                {
                    // 물 게이지 — 이름표 아래쪽 가는 막대. 25% 이하면 주황.
                    Rect track = new(inner.x + 3f, inner.yMax - UnitLabelGaugeHeight - 2f, inner.width - 6f, UnitLabelGaugeHeight);
                    DrawFlat(track, selected ? new Color(.62f, .68f, .76f, 1f) : new Color(0f, 0f, 0f, .55f));
                    Color fillColor = label.Gauge <= .25f ? new Color(1f, .55f, .15f, 1f) : selected ? new Color(.10f, .45f, .95f, 1f) : new Color(.35f, .72f, 1f, 1f);
                    DrawFlat(new Rect(track.x, track.y, track.width * label.Gauge, track.height), fillColor);
                }
            }
        }
    }
}
