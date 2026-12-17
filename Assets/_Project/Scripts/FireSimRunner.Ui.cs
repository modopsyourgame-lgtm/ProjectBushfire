using System.Collections.Generic;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 2026-12-11 UI 개편안(HANDOFF 4절 「UI 개편안 채택」)의 공용 바탕 — 색 · 글자 · 버튼 · 막대 · 점 그리기.
    /// 색은 뜻이 하나다: 빨강 = 불 · 위험, 파랑 = 물 · 내 장비, 초록 = 포인트 · 좋은 결과, 노랑 = 주의, 회색 = 정보 · 대기.
    /// 강조 버튼(흰 바탕 · 어두운 글자)은 한 화면에 하나(게임 화면에서는 「상점」)이고, 상점 카드의 「사기」만 예외다.
    /// 색은 팔레트 애셋이 아니라 여기 상수다 — HudTheme과 같은 이유(애셋에 필드를 더하면 직렬화 함정이 있다).
    /// </summary>
    public partial class FireSimRunner
    {
        internal static readonly Color UiPanel = new(.05f, .07f, .10f, .86f);
        internal static readonly Color UiPanelSolid = new(.07f, .09f, .13f, .98f);
        internal static readonly Color UiCard = new(.11f, .14f, .19f, 1f);
        internal static readonly Color UiCardSelected = new(.10f, .20f, .32f, 1f);
        internal static readonly Color UiLine = new(.27f, .33f, .42f, 1f);
        internal static readonly Color UiButtonFill = new(.13f, .17f, .25f, 1f);
        internal static readonly Color UiText = new(.94f, .96f, .98f, 1f);
        internal static readonly Color UiMuted = new(.67f, .72f, .78f, 1f);
        internal static readonly Color UiInk = new(.07f, .09f, .12f, 1f);
        internal static readonly Color UiRed = new(1f, .40f, .34f, 1f);
        internal static readonly Color UiBlue = new(.38f, .70f, 1f, 1f);
        internal static readonly Color UiGreen = new(.40f, .90f, .55f, 1f);
        internal static readonly Color UiYellow = new(1f, .81f, .28f, 1f);
        internal static readonly Color UiOrange = new(1f, .55f, .16f, 1f);

        internal const int UiFont = HudMinimumFont;   // 14 — 글자는 이보다 작게 쓰지 않는다
        internal const int UiFontMid = 17;
        internal const int UiFontBig = 18;
        internal const int UiFontPoints = 24;

        // ── UI 크기(2026-12-12) ─────────────────────────────────────────
        // 위쪽 바 · 알림 · 안내 · 아래 바 · 상점 · 업그레이드 창 · 영수증 창은 「가상 화면」(실제 화면 ÷ UI 크기)에 그려지고 GUI.matrix가 키운다.
        // 보통(100%)은 배율 1이라 행렬을 안 건다 — 옛 화면과 픽셀까지 같다. 지도 위 이름표 · 유닛 아이콘은 화면 픽셀 그대로다.
        internal static readonly float[] UiScaleOptions = { .9f, 1f, 1.25f };
        internal static readonly string[] UiScaleNames = { "작게 90%", "보통 100%", "크게 125%" };
        /// <summary>이보다 좁은 가상 화면에서는 위쪽 바가 한 줄에 안 들어간다(가운데 묶음이 상점 버튼을 덮는다) — 그 크기를 못 쓴다.</summary>
        internal const float UiMinVirtualWidth = 1150f, UiMinVirtualHeight = 700f;

        internal static bool UiScaleFits(int index, int width, int height)
        {
            float scale = UiScaleOptions[Mathf.Clamp(index, 0, UiScaleOptions.Length - 1)];
            return width / scale >= UiMinVirtualWidth && height / scale >= UiMinVirtualHeight;
        }

        /// <summary>고른 크기 중 이 화면에서 실제로 쓰는 것(안 들어가면 한 칸씩 작은 것으로).</summary>
        internal static int UiScaleIndexFor(int index, int width, int height)
        {
            index = Mathf.Clamp(index, 0, UiScaleOptions.Length - 1);
            while (index > 0 && !UiScaleFits(index, width, height)) index--;
            return index;
        }

        internal static float UiScaleFor(int index, int width, int height) => UiScaleOptions[UiScaleIndexFor(index, width, height)];
        internal static float UiScale => UiScaleFor(Bushfire.Game.UserSettings.Current.uiScaleIndex, Screen.width, Screen.height);
        /// <summary>HUD가 그려지는 가상 화면 크기.</summary>
        internal static float UiW => Screen.width / UiScale;
        internal static float UiH => Screen.height / UiScale;
        /// <summary>HUD 가상 좌표 사각형 → 화면 픽셀(왼쪽 위 원점). 지도 이름표 배치 · 지도 클릭 막기처럼 화면 픽셀로 일하는 쪽이 쓴다.</summary>
        internal static Rect UiToScreen(Rect rect) { float s = UiScale; return new Rect(rect.x * s, rect.y * s, rect.width * s, rect.height * s); }
        /// <summary>화면 픽셀 점(왼쪽 위 원점) → HUD 가상 좌표.</summary>
        internal static Vector2 UiFromScreen(Vector2 point) => point / UiScale;

        /// <summary>HUD 그리기 구간에서 GUI.matrix를 UI 크기로 건다. 끝나면 원래 행렬로 되돌린다.</summary>
        internal readonly struct UiScaleScope : System.IDisposable
        {
            private readonly Matrix4x4 saved;
            private readonly bool applied;
            public UiScaleScope(bool on)
            {
                saved = GUI.matrix;
                float s = on ? UiScale : 1f;
                applied = !Mathf.Approximately(s, 1f);
                if (applied) GUI.matrix = saved * Matrix4x4.Scale(new Vector3(s, s, 1f));
            }
            public void Dispose() { if (applied) GUI.matrix = saved; }
        }

        internal enum UiButtonKind { Normal, Emphasis, Selected, Active, Dashed, Quiet }

        private readonly Dictionary<(int size, TextAnchor anchor, bool wrap), GUIStyle> uiStyles = new();
        private GUIStyle uiClickStyle;
        private Texture2D uiDisc, uiRing;

        private GUIStyle UiStyle(int size, TextAnchor anchor = TextAnchor.MiddleLeft, bool wrap = false)
        {
            if (uiStyles.TryGetValue((size, anchor, wrap), out GUIStyle style)) return style;
            style = new GUIStyle(GUI.skin.label) { fontSize = size, wordWrap = wrap, clipping = TextClipping.Clip,
                alignment = anchor, richText = false, padding = new RectOffset(2, 2, 0, 0), fixedHeight = 0f };
            uiStyles[(size, anchor, wrap)] = style;
            return style;
        }

        /// <summary>한 줄 글자. 칸보다 길면 …로 줄이고 전체는 마우스를 올리면 보인다(글자가 칸 밖으로 새지 않는다).</summary>
        private void UiLabel(Rect rect, string text, Color color, int size = UiFont, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            EnsureHudStyles();
            GUIStyle style = UiStyle(size, anchor);
            Color saved = GUI.contentColor;
            GUI.contentColor = color;
            GUI.Label(rect, FitHudText(rect, text, style), style);
            GUI.contentColor = saved;
        }

        /// <summary>여러 줄 글자(줄바꿈) — 칸 높이를 넘는 줄은 잘린다. 검사가 칸 높이를 넘는지 안 보므로 칸을 넉넉히 잡을 것.</summary>
        private void UiWrapped(Rect rect, string text, Color color, int size = UiFont)
        {
            EnsureHudStyles();
            Color saved = GUI.contentColor;
            GUI.contentColor = color;
            GUI.Label(rect, text, UiStyle(size, TextAnchor.UpperLeft, wrap: true));
            GUI.contentColor = saved;
        }

        private void UiBox(Rect rect, Color color) => DrawFlat(rect, color);

        /// <summary>배치 검사(<c>ui-layout</c>)만 켠다 — 이번 프레임에 그려진 글자 칸(줄임표가 붙었는지 포함)과 버튼 칸을 모은다. 평소에는 null이라 비용이 없다.</summary>
        /// <summary>그룹(<c>GUI.BeginGroup</c>) 안 지역 좌표 칸을 화면 좌표(왼쪽 위 원점)로 바꾼다 — 그리기 도중에만 맞다.</summary>
        /// <remarks>
        /// GUIToScreenPoint는 UI 크기(GUI.matrix)를 지역 위치에만 곱하고 그룹(BeginGroup) 오프셋과 칸 크기에는 안 곱한다 — 그룹 안 칸이 틀어진다.
        /// 그래서 (그룹 원점 + 지역 위치) 전체와 크기에 행렬의 배율을 직접 곱한다. 배율 1이면 예전 값과 같다.
        /// </remarks>
        private static Rect UiScreenRect(Rect local)
        {
            float s = GUI.matrix.m00;
            Vector2 origin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            return new Rect((origin + local.position) * s, local.size * s);
        }

        private List<(string text, Rect slot, bool ellipsized)> uiLayoutTexts;
        private List<(string text, Rect rect)> uiLayoutButtons;

        private void UiPanelBox(Rect rect, bool border = true)
        {
            DrawFlat(rect, UiPanel);
            if (border) DrawFrame(rect, UiLine, 1f);
        }

        /// <summary>세로 또는 가로 막대 — 0~1 채움.</summary>
        private void UiBar(Rect rect, float fraction, Color fill)
        {
            DrawFlat(rect, new Color(1f, 1f, 1f, .13f));
            fraction = Mathf.Clamp01(fraction);
            if (fraction > 0f) DrawFlat(new Rect(rect.x, rect.y, rect.width * fraction, rect.height), fill);
        }

        private Texture2D UiDisc() => uiDisc ??= BuildUiShape(32, 0f);
        private Texture2D UiRing() => uiRing ??= BuildUiShape(32, .28f);

        private static Texture2D BuildUiShape(int size, float hole)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            float radius = size * .5f - .5f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + .5f, y + .5f), new Vector2(size * .5f, size * .5f));
                    float edge = Mathf.Clamp01(radius - d + .5f);
                    if (hole > 0f) edge = Mathf.Min(edge, Mathf.Clamp01(d - (radius - size * hole) + .5f));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(edge * 255f));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>채운 점(●) · 속 빈 점(○). 글자 대신 그려서 글꼴에 모양이 없어도 안 깨진다.</summary>
        private void UiDot(Rect rect, Color color, bool filled = true)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, filled ? UiDisc() : UiRing());
            GUI.color = saved;
        }

        /// <summary>
        /// 버튼. 눌림 판정은 기본 버튼과 같고 바탕만 평면 색이다. 아이콘만 있는 버튼은 만들지 않는다(글자 필수).
        /// 강조(흰 바탕 · 어두운 글자)는 한 화면에 하나 — 호출하는 쪽이 지킨다.
        /// </summary>
        private bool UiButton(Rect rect, string text, UiButtonKind kind = UiButtonKind.Normal, bool enabled = true,
            string tooltip = null, int size = UiFont)
        {
            EnsureHudStyles();
            if (uiClickStyle == null)
            {
                uiClickStyle = new GUIStyle(GUI.skin.button) { wordWrap = false, clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleCenter, richText = false, padding = new RectOffset(4, 4, 0, 0), fixedHeight = 0f };
                foreach (GUIStyleState state in new[] { uiClickStyle.normal, uiClickStyle.hover, uiClickStyle.active, uiClickStyle.focused,
                             uiClickStyle.onNormal, uiClickStyle.onHover, uiClickStyle.onActive, uiClickStyle.onFocused })
                { state.background = null; state.textColor = Color.white; }
            }
            uiClickStyle.fontSize = size;
            bool hover = enabled && rect.Contains(Event.current.mousePosition);
            Color fill = kind switch
            {
                UiButtonKind.Emphasis => Color.white,
                UiButtonKind.Selected => Color.white,
                UiButtonKind.Active => new Color(.16f, .38f, .66f),
                UiButtonKind.Dashed => new Color(1f, 1f, 1f, .04f),
                UiButtonKind.Quiet => new Color(1f, 1f, 1f, .06f),
                _ => UiButtonFill,
            };
            Color ink = kind is UiButtonKind.Emphasis or UiButtonKind.Selected ? UiInk : UiText;
            if (!enabled)
            {
                fill = Color.Lerp(fill, UiPanelSolid, .55f);
                ink = UiMuted;
            }
            else if (hover) fill = Color.Lerp(fill, Color.white, kind is UiButtonKind.Emphasis or UiButtonKind.Selected ? -.12f : .14f);
            if (uiLayoutButtons != null && Event.current.type == EventType.Repaint) uiLayoutButtons.Add((text, UiScreenRect(rect)));
            DrawFlat(rect, fill);
            if (kind == UiButtonKind.Dashed) UiDashedFrame(rect, UiMuted);
            Color savedContent = GUI.contentColor;
            GUI.contentColor = ink;
            GUIContent content = FitHudText(rect, text, uiClickStyle);
            if (!string.IsNullOrEmpty(tooltip)) content.tooltip = tooltip;
            bool clicked = enabled && GUI.Button(rect, content, uiClickStyle);
            if (!enabled) GUI.Label(rect, content, uiClickStyle);
            GUI.contentColor = savedContent;
            return clicked;
        }

        private void UiDashedFrame(Rect rect, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            const float dash = 6f, gap = 4f;
            for (float x = rect.x; x < rect.xMax; x += dash + gap)
            {
                float width = Mathf.Min(dash, rect.xMax - x);
                DrawFlat(new Rect(x, rect.y, width, 1.5f), color);
                DrawFlat(new Rect(x, rect.yMax - 1.5f, width, 1.5f), color);
            }
            for (float y = rect.y; y < rect.yMax; y += dash + gap)
            {
                float height = Mathf.Min(dash, rect.yMax - y);
                DrawFlat(new Rect(rect.x, y, 1.5f, height), color);
                DrawFlat(new Rect(rect.xMax - 1.5f, y, 1.5f, height), color);
            }
        }

        /// <summary>작은 빨간 배지(안 읽은 개수). 숫자가 99를 넘으면 99+.</summary>
        private void UiBadge(Rect anchor, int count)
        {
            if (count <= 0) return;
            string text = count > 99 ? "99+" : count.ToString();
            float width = text.Length > 2 ? 34f : text.Length > 1 ? 26f : 20f;
            var rect = new Rect(anchor.xMax - width * .65f, anchor.y - 7f, width, 20f);
            DrawFlat(rect, UiRed);
            UiLabel(rect, text, Color.white, UiFont, TextAnchor.MiddleCenter);
        }

        /// <summary>해(여름) · 눈송이(겨울) 아이콘 — 글꼴에 모양이 없어도 되게 그린다.</summary>
        private void UiSeasonIcon(Rect rect, bool summer)
        {
            if (Event.current.type != EventType.Repaint) return;
            Vector2 center = rect.center;
            float r = rect.width * .5f;
            if (summer)
            {
                UiDot(new Rect(center.x - r * .5f, center.y - r * .5f, r, r), UiYellow);
                Matrix4x4 saved = GUI.matrix;
                for (int i = 0; i < 8; i++)
                {
                    GUI.matrix = saved;
                    GUIUtility.RotateAroundPivot(i * 45f, center);
                    DrawFlat(new Rect(center.x - 1f, center.y - r, 2f, r * .28f), UiYellow);
                }
                GUI.matrix = saved;
            }
            else
            {
                Matrix4x4 saved = GUI.matrix;
                for (int i = 0; i < 3; i++)
                {
                    GUI.matrix = saved;
                    GUIUtility.RotateAroundPivot(i * 60f, center);
                    DrawFlat(new Rect(center.x - 1f, center.y - r, 2f, r * 2f), UiBlue);
                }
                GUI.matrix = saved;
            }
        }
    }
}
