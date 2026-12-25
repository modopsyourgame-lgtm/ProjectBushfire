using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 산불 투하 결과 글씨(2026-12-26 · claude/aircraft-power) — 투하 자리에 「12칸 꺼짐」(초록) 또는 「불 약해짐」(노랑)을 <c>airDropTextSeconds</c>(실제 2초) 띄운다.
    /// 헬기는 부을 때마다, 대형 공중급수기 · 스쿠퍼는 선 한 번에 한 번(합계 — <see cref="Aircraft.LastAirResult"/>).
    /// </summary>
    public partial class FireSimRunner
    {
        private struct AirDropText { public Vector2 At; public string Text; public Color Color; public float Born; }
        private readonly List<AirDropText> airDropTexts = new();
        private readonly Dictionary<(AircraftKind, int), int> airResultSeen = new();
        private readonly List<Rect> airTextRects = new();
        /// <summary>검사용 — 직전에 그린 투하 글씨 수.</summary>
        internal int DrawnAirDropTexts { get; private set; }

        public static string AirDropResultText(in Aircraft.AirResult result) => result.Out > 0 ? $"{result.Out:N0}칸 꺼짐" : "불 약해짐";

        private void DrawAirDropTexts()
        {
            if (Event.current.type != EventType.Repaint || unitManager == null || viewCamera == null || gridRenderer == null) return;
            DrawnAirDropTexts = 0;
            float now = Time.unscaledTime;
            foreach (Aircraft craft in unitManager.Aircraft)
            {
                var key = (craft.Kind, craft.FleetOrdinal);
                airResultSeen.TryGetValue(key, out int seen);
                Aircraft.AirResult result = craft.LastAirResult;
                if (result.Serial == seen) continue;
                airResultSeen[key] = result.Serial;
                if (result.Serial > 0)
                    airDropTexts.Add(new AirDropText { At = result.Point, Text = AirDropResultText(result), Color = result.Out > 0 ? UiGreen : UiYellow, Born = now });
            }
            airDropTexts.RemoveAll(t => now - t.Born > config.AirDropTextSeconds);
            if (airDropTexts.Count == 0) return;

            using var scaled = new UiScaleScope(true);
            EnsureHudStyles();
            airDropStyle ??= BrightStyle(AirDropTextFont, TextAnchor.MiddleCenter);
            GUIStyle style = airDropStyle;
            airTextRects.Clear();
            for (int i = airDropTexts.Count - 1; i >= 0; i--)   // 새 것이 제자리, 겹치는 옛 것은 위로
            {
                AirDropText drop = airDropTexts[i];
                Vector3 pixel = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                    new Vector3(drop.At.x * config.CellSizeMeters, gridRenderer.SurfaceHeightAtGrid(drop.At.x, drop.At.y), drop.At.y * config.CellSizeMeters)));
                if (pixel.z <= 0f) continue;
                Vector2 at = UiFromScreen(new Vector2(pixel.x, Screen.height - pixel.y));
                float width = Mathf.Ceil(style.CalcSize(new GUIContent(drop.Text)).x) + 20f;
                var rect = new Rect(Mathf.Round(at.x - width * .5f), Mathf.Round(at.y - AirDropTextHeight * .5f), width, AirDropTextHeight);
                for (int k = 0; k < airTextRects.Count; k++)
                    if (rect.Overlaps(airTextRects[k])) { rect.y = airTextRects[k].yMin - rect.height - 2f; k = -1; }
                if (rect.xMax < 0f || rect.xMin > UiW || rect.yMax < 0f || rect.yMin > UiH) continue;
                airTextRects.Add(rect);
                DrawFlat(rect, HudBuildingFireBarBack);
                BrightLabel(rect, drop.Text, drop.Color, style);
                DrawnAirDropTexts++;
            }
        }

        private GUIStyle airDropStyle, airCardStyle;

        /// <summary>글자색을 안 어둡게 하는 굵은 글씨(보통 스타일은 회색이 곱해져 초록이 어둡게 보인다).</summary>
        private GUIStyle BrightStyle(int size, TextAnchor anchor)
        {
            var style = new GUIStyle(UiStyle(size, anchor)) { fontStyle = FontStyle.Bold };
            style.normal.textColor = Color.white;
            return style;
        }

        private void BrightLabel(Rect rect, string text, Color color, GUIStyle style)
        {
            Color saved = GUI.contentColor;
            GUI.contentColor = color;
            GUI.Label(rect, FitHudText(rect, text, style), style);
            GUI.contentColor = saved;
        }

        private const int AirDropTextFont = 24;
        private const float AirDropTextHeight = 36f;
    }
}
