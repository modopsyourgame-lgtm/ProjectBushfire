using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 화면 글자 미리 데우기. 새 게임 첫 프레임의 HUD가 처음 보는 한글 글자를 한꺼번에 재느라 그 프레임이 184~191ms였다
    /// (2026-12-11 정산 검사 · 글자 맞춤만 101~106ms). 게임 코드의 문자열 글자(<c>Resources/HudGlyphs.txt</c> — 빌드가 만든다)와
    /// 상점 · 연료 이름을 HUD · 영수증 글자 크기로 HUD와 같은 길(<see cref="GUIStyle.CalcSize"/>)로 한 번 재 둔다. 그리는 결과는 안 바뀐다.
    ///
    /// <b>왜 CalcSize인가.</b> Unity 6의 IMGUI 글자는 TextCore 글꼴 애셋 아틀라스를 따로 쓴다 — 예전 글꼴 아틀라스
    /// (<c>Font.RequestCharactersInTexture</c>)를 데운 시도 1은 첫 프레임을 그대로 두었다.
    ///
    /// <b>왜 나눠서인가.</b> 998자를 한 번에 재면 1.55~1.76초 걸렸다(시도 2). 타이틀 화면에서 프레임마다 <see cref="WarmGlyphBudgetMs"/>만큼만
    /// 재고, 남은 것은 게임을 시작하거나 이어할 때(불러오는 순간) 마저 잰다.
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>미리 잴 기본 글꼴 크기 — 현장 HUD(14)와 영수증 · 알림(14 · 17 · 18).</summary>
        private static readonly int[] WarmGlyphSizes = { HudMinimumFont, 17, 18, UiFontPoints };
        private const double WarmGlyphBudgetMs = 6.0;
        private const int WarmGlyphChunk = 8;

        private string warmGlyphs;
        private int warmGlyphIndex;
        private double warmGlyphMs;
        private GUIStyle[] warmGlyphStyles;

        private bool HudGlyphsWarm => warmGlyphs != null && warmGlyphIndex >= warmGlyphs.Length;

        /// <summary>타이틀 등에서 프레임마다(Repaint 한 번) 부른다. 시간 예산만큼 재고 돌아온다.</summary>
        private void WarmHudGlyphsStep()
        {
            // 게임 중에는 안 한다(프레임마다 6ms를 보태지 않게) — 타이틀 · 메뉴가 떠 있을 때만.
            if (HudGlyphsWarm || !ShellBlocksGame || Event.current == null || Event.current.type != EventType.Repaint) return;
            PrepareHudGlyphWarmup();
            var clock = Stopwatch.StartNew();
            while (!HudGlyphsWarm && clock.Elapsed.TotalMilliseconds < WarmGlyphBudgetMs) WarmNextGlyphChunk();
            warmGlyphMs += clock.Elapsed.TotalMilliseconds;
            if (HudGlyphsWarm) LogHudGlyphWarmup("타이틀에서 나눠 끝냄");
        }

        /// <summary>게임을 시작 · 이어하기 직전에 남은 글자를 마저 잰다(불러오는 순간이라 HUD 첫 프레임보다 낫다).</summary>
        private void FinishHudGlyphWarmup()
        {
            // 준비(글자 모으기 · 스타일)는 GUI.skin이 필요해 OnGUI 안에서만 한다. 첫 OnGUI 전에 시작하면(드물다) 데우지 않고 넘어간다.
            if (HudGlyphsWarm || warmGlyphs == null) return;
            int before = warmGlyphIndex;
            var clock = Stopwatch.StartNew();
            while (!HudGlyphsWarm) WarmNextGlyphChunk();
            warmGlyphMs += clock.Elapsed.TotalMilliseconds;
            LogHudGlyphWarmup($"시작할 때 남은 {warmGlyphs.Length - before}자를 {clock.Elapsed.TotalMilliseconds:F1}ms에 마저 잼");
        }

        /// <summary>글자 모으기와 스타일 준비 — <b>OnGUI 안에서만</b> 부른다(GUI.skin).</summary>
        private void PrepareHudGlyphWarmup()
        {
            if (warmGlyphs != null) return;
            var text = new StringBuilder();
            var list = Resources.Load<TextAsset>("HudGlyphs");
            if (list != null) text.Append(list.text);
            else UnityEngine.Debug.LogWarning("[글자 데우기] Resources/HudGlyphs.txt가 없다 — 상점 · 연료 이름만 데운다(Validate Assets 참고).");
            if (session?.Catalog != null)
                foreach (ShopItem item in session.Catalog.Items)
                    if (item != null) text.Append(item.displayName);
            if (grid != null)
            {
                var fuels = new HashSet<FuelType>();
                for (int y = 0; y < grid.Height; y++)
                    for (int x = 0; x < grid.Width; x++)
                    {
                        FuelType fuel = grid.GetCell(x, y).fuel;
                        if (fuel != null && fuels.Add(fuel)) text.Append(fuel.DisplayName);
                    }
            }
            warmGlyphs = text.ToString();
            warmGlyphIndex = 0;
            var styles = new List<GUIStyle>();
            foreach (int size in WarmGlyphSizes)
            {
                styles.Add(new GUIStyle(GUI.skin.label) { fontSize = size, wordWrap = false, richText = false });
                styles.Add(new GUIStyle(GUI.skin.button) { fontSize = size, wordWrap = false, richText = false });
            }
            warmGlyphStyles = styles.ToArray();
        }

        private void WarmNextGlyphChunk()
        {
            int count = Mathf.Min(WarmGlyphChunk, warmGlyphs.Length - warmGlyphIndex);
            var content = new GUIContent(warmGlyphs.Substring(warmGlyphIndex, count));
            foreach (GUIStyle style in warmGlyphStyles) style.CalcSize(content);
            warmGlyphIndex += count;
        }

        private void LogHudGlyphWarmup(string how) =>
            UnityEngine.Debug.Log($"[글자 데우기] {warmGlyphs.Length}자 · 크기 {string.Join("/", WarmGlyphSizes)} · 모두 {warmGlyphMs:F1}ms · {how}");
    }
}
