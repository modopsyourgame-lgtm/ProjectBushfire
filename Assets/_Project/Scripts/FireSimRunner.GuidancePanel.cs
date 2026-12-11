using System.Collections.Generic;
using Bushfire.Game;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const float GuidancePanelWidth = 296f;
        private const float GuidancePanelPadding = 8f;
        private const float GuidanceScrollBarWidth = 18f;
        private const float GuidanceHeaderHeight = HudLine + 2f * GuidancePanelPadding;
        private const float GuidanceRowGap = 5f;

        private bool guidanceCollapsed;
        private Vector2 guidanceScroll;
        private readonly GUIContent guidanceText = new();
        // marker: 0 없음 · 1 끝남(✓ 회색) · 2 지금(● 밝게) · 3 남음(○ 회색)
        private readonly List<(string text, float height, bool emphasized, int marker)> guidanceRows = new();

        private float GuidanceTextWidth => Mathf.Max(1f,
            GuidancePanelRect().width - 2f * GuidancePanelPadding - GuidanceScrollBarWidth);

        private int GuidanceTipMask => UserSettings.Current.disableTips ? 0 : UserSettings.Current.seenTipMask;

        private void GuideChanged()
        {
            guidanceCollapsed = false;
            guidanceScroll = Vector2.zero;
            ClearGuidanceTarget();
        }

        private void ToggleGuidancePanel()
        {
            guidanceCollapsed = !guidanceCollapsed;
            ClearGuidanceTarget();
        }

        private Rect GuidancePanelRect()
        {
            if (!GuidanceVisible) return default;

            Rect score = HudScoreRect;
            float top = score.yMax + 6f;
            float width = Mathf.Min(GuidancePanelWidth, Screen.width - 2f * score.x);
            float height = GuidanceHeaderHeight;
            if (!guidanceCollapsed)
            {
                if (GuidanceChecklist != null || GuidanceInstruction != null)
                    height = 418f;
                else
                {
                    height += regionGuidance.Count * 70f;
                    if (GuidanceTipMask != 0) height += HudLine;
                    for (int i = 0; i < SituationTipText.Length; i++)
                        if ((GuidanceTipMask & (1 << i)) != 0) height += 70f;
                    height = Mathf.Min(418f, height);
                }
            }
            height = Mathf.Clamp(height, GuidanceHeaderHeight,
                Mathf.Max(GuidanceHeaderHeight, HudBottomRect.yMin - top - 6f));
            return new Rect(score.x, top, width, height);
        }

        private void DrawGuidancePanel()
        {
            Rect panel = GuidancePanelRect();
            if (panel.width <= 0f) return;

            string[] checklist = GuidanceChecklist;
            string instruction = GuidanceInstruction;
            bool active = checklist != null || instruction != null;
            UiPanelBox(panel);
            Rect body = HudInset(panel, GuidancePanelPadding);
            Rect toggle = new(body.xMax - 66f, body.y, 66f, HudLine);
            Rect skip = new(toggle.xMin - 92f, body.y, 86f, HudLine);
            float labelRight = active ? skip.xMin : toggle.xMin;
            UiLabel(new Rect(body.x, body.y, labelRight - body.x - 6f, HudLine), "안내", UiText, UiFontMid);

            if (UiButton(toggle, guidanceCollapsed ? "펼치기" : "접기"))
            {
                ToggleGuidancePanel();
                return;
            }
            if (active && UiButton(skip, "건너뛰기"))
            {
                SkipActiveGuidance();
                return;
            }
            if (guidanceCollapsed) return;

            bool confirm = GuidanceCanConfirm;
            bool skipStep = GuidanceCanSkipStep;
            float footerHeight = confirm || skipStep ? HudLine + 6f : 0f;
            float viewTop = body.y + HudLine + 6f;
            Rect view = new(body.x, viewTop, body.width, body.yMax - viewTop - footerHeight);
            if (view.height > 0f)
                DrawGuidanceBody(view, checklist, instruction);

            Rect footer = new(body.x, body.yMax - HudLine, body.width, HudLine);
            if (confirm)
            {
                Rect button = skipStep ? HudColumn(footer, 0, 2) : footer;
                if (UiButton(button, "확인"))
                {
                    ConfirmActiveGuidance();
                    return;
                }
                if (Event.current.type == EventType.Repaint) DrawFrame(button, UiYellow, 2f);
            }
            if (skipStep && UiButton(confirm ? HudColumn(footer, 1, 2) : footer, "이 단계 건너뛰기"))
                SkipActiveGuidanceStep();
        }

        private const float GuidanceMarkerWidth = 20f;

        private void DrawGuidanceBody(Rect view, string[] checklist, string instruction)
        {
            guidanceRows.Clear();
            float width = view.width - GuidanceScrollBarWidth;
            float height = 0f;
            GUIStyle wrapped = UiStyle(UiFont, TextAnchor.UpperLeft, wrap: true);

            void AddRow(string text, bool emphasized = false, int marker = 0)
            {
                guidanceText.text = text;
                float textWidth = marker != 0 ? width - GuidanceMarkerWidth : width;
                float rowHeight = Mathf.Max(HudLine, wrapped.CalcHeight(guidanceText, textWidth));
                guidanceRows.Add((text, rowHeight, emphasized, marker));
                height += rowHeight + GuidanceRowGap;
            }

            if (!string.IsNullOrEmpty(instruction)) AddRow(instruction, emphasized: true);
            foreach (int region in regionGuidance)
                AddRow($"구역 {region} · {RegionUnlockGuidance}", emphasized: true);
            if (checklist != null)
            {
                int current = GuidanceCurrentStep;
                for (int i = 1; i < checklist.Length; i++)
                {
                    if (string.IsNullOrEmpty(checklist[i])) continue;
                    AddRow(checklist[i], emphasized: i == current, marker: i < current ? 1 : i == current ? 2 : 3);
                }
            }

            int tips = GuidanceTipMask;
            if (tips != 0)
            {
                AddRow("상황 팁", emphasized: true);
                for (int i = 0; i < SituationTipText.Length; i++)
                    if ((tips & (1 << i)) != 0) AddRow(SituationTipText[i]);
            }
            if (guidanceRows.Count == 0) return;

            guidanceScroll = GUI.BeginScrollView(view, guidanceScroll, new Rect(0f, 0f, width, height));
            float y = 0f;
            Color previous = GUI.contentColor;
            foreach (var row in guidanceRows)
            {
                float x = 0f, textWidth = width;
                if (row.marker != 0)
                {
                    var markerRect = new Rect(2f, y + (HudLine - 12f) * .5f, 12f, 12f);
                    if (row.marker == 1) UiLabel(new Rect(0f, y, GuidanceMarkerWidth, HudLine), "✓", UiMuted, UiFont, TextAnchor.MiddleCenter);
                    else UiDot(markerRect, row.marker == 2 ? UiText : UiMuted, filled: row.marker == 2);
                    x = GuidanceMarkerWidth;
                    textWidth = width - GuidanceMarkerWidth;
                }
                GUI.contentColor = row.marker == 1 || row.marker == 3 ? UiMuted : row.emphasized && row.marker == 0 ? UiYellow : UiText;
                guidanceText.text = row.text;
                GUI.Label(new Rect(x, y, textWidth, row.height), guidanceText, wrapped);
                y += row.height + GuidanceRowGap;
            }
            GUI.contentColor = previous;
            GUI.EndScrollView();
        }
    }
}
