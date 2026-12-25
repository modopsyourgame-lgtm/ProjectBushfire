using System.Collections.Generic;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 도시 조작(2026-12-14 사용자 플레이) — 일시정지하면 화면 속 움직임도 멈춘다 · 사거리 · 건물을 찍으면 그 건물로 · 정확한 지점 이동.
    /// </summary>
    public partial class FireSimRunner
    {
        /// <summary>
        /// 표시 애니메이션 시계를 민다 — 일시정지 · 메뉴면 0, 아니면 배속만큼(상한 <see cref="Sim.SimConfig.VisualAnimationMaxRate"/>).
        /// 상점 · 업그레이드 창이 열려 시간이 1배로 흐르면 애니메이션도 1배로 흐른다(옛 규칙 그대로 — <see cref="CurrentTimeScale"/>가 정한다).
        /// 옛 자체 검사(<c>-m1selftest</c>)는 일시정지해 둔 채 불꽃이 자라기를 기다려 캡처하므로 예전처럼 실제 시간을 쓴다 — 새 검사 <c>city-control</c> · <c>city-look</c>만 이 시계를 쓴다.
        /// </summary>
        private void DriveAnimationClock()
        {
            // 그래픽 품질은 설정에서 바꾼 바로 다음 프레임에 걸린다(전에는 카메라를 움직여 ApplyCamera가 불려야 걸렸다 — 도시 다듬기 2026-12-16).
            if (gridRenderer != null && Bushfire.Game.UserSettings.Current != null) gridRenderer.Quality = Bushfire.Game.UserSettings.Current.graphicsQuality;
            if (selfTestMode != null && selfTestMode != "city-control" && selfTestMode != "city-look" && selfTestMode != "city-polish" && selfTestMode != "city-blocks" && selfTestMode != "city-firelook" && selfTestMode != "city-firelook-perf" && selfTestMode != "city-firepace-perf" && selfTestMode != "city-osm-perf" && selfTestMode != "city-osm-shots" && selfTestMode != "city-osm-fill-shots" && selfTestMode != "city-osm-fill2-shots" && selfTestMode != "city-osm-entrance-shots" && selfTestMode != "city-osm-access-shots" && selfTestMode != "city-firelook-rules" && selfTestMode is not ("city-perf-zoom" or "city-perf-steady" or "city-perf-shots" or "city-ladder-shots" or "city-ladder-perf" or "city-aircraft-shots" or "city-aircraftpower-shots")) return;
            float rate = ShellBlocksGame || paused ? 0f : Mathf.Min(CurrentTimeScale, config.VisualAnimationMaxRate);
            gridRenderer.AdvanceAnimationClock(Time.unscaledDeltaTime * rate);
            // 지상 장비는 틱(0.1시뮬초) 사이를 메워 그린다 — 도시 지도에서만(2026-12-14). 밀린 시뮬 시간 ÷ 틱 = 이번 틱 안에서 간 비율.
            gridRenderer.UnitInterpolationAlpha = grid != null && grid.CityControls ? Mathf.Clamp01(accumulator / config.TickInterval) : -1f;
        }

        // ── 물 공급원 표시(2026-12-14 두 번째 정리) ─────────────────────────────
        /// <summary>물 공급원 점의 지름(화면 px · 임시) · 가장 가까운 것의 진한 테두리 지름.</summary>
        internal const float WaterMarkDiameterPixels = 10f, WaterMarkNearestDiameterPixels = 16f;
        private Texture2D markDiscTexture, markRingTexture;
        private readonly List<FireTruck> lowWaterTrucks = new();
        /// <summary>자체 검사 캡처용 — 커서 대신 이 건물을 「마우스를 올린 건물」로 쓴다.</summary>
        private Building hoverBuildingForTest;
        /// <summary>검사용 — 직전 프레임에 그린 물 공급원 점 수와 점 지름(px).</summary>
        internal int DrawnWaterMarks { get; private set; }

        /// <summary>「물 부족」 경고가 뜬 소방차를 그리기에 넘긴다(그 차에서 가장 가까운 물 공급원에 점).</summary>
        private void FeedLowWaterTrucks()
        {
            lowWaterTrucks.Clear();
            if (unitManager != null)
                foreach (FireTruck truck in unitManager.Trucks)
                    if (LowWater(truck)) lowWaterTrucks.Add(truck);
            gridRenderer.LowWaterTrucks = lowWaterTrucks;
            // 소방차를 고르고 건물 위에 마우스를 올리면 그 건물 외곽선을 밝힌다(우클릭하면 그 건물로 간다).
            gridRenderer.HoverBuilding = hoverBuildingForTest != null ? hoverBuildingForTest : grid.CityControls && hasHoveredCell && !ShellBlocksGame && unitManager != null &&
                unitManager.HasTruckSelected && hudOrder == HudOrder.None &&
                grid.Buildings?.AtCell(hoveredCell.x, hoveredCell.y) is { State: not BuildingState.Collapsed } b ? b : null;
        }

        /// <summary>물 공급원 작은 점(지름 약 10px · 파랑) — 가장 가까운 하나(물 부족 표시 포함)는 진한 테두리.</summary>
        private void DrawWaterSourceMarks()
        {
            if (Event.current.type != EventType.Repaint) return;
            DrawnWaterMarks = 0;
            hoveredHydrantText = null;
            IReadOnlyList<WaterSourceMark> marks = gridRenderer.LastWaterSourceMarks;
            if (marks == null || viewCamera == null) return;
            markDiscTexture ??= RoundTexture(filled: true);
            FirePalette palette = gridRenderer.Palette;
            Color saved = GUI.color;
            float size = config.CellSizeMeters;
            Vector2 pointer = Event.current.mousePosition;   // 화면 픽셀(UI 크기 바깥에서 그린다)
            foreach (WaterSourceMark mark in marks)
            {
                Vector2 c = mark.Center;
                Vector3 at = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                    new Vector3(c.x * size, gridRenderer.SurfaceHeightAtGrid(c.x, c.y) + 1f, c.y * size)));
                if (at.z <= 0f) continue;
                var centre = new Vector2(at.x, Screen.height - at.y);
                if (mark.Nearest)
                {
                    GUI.color = palette.WaterSourceNearestColor;
                    GUI.DrawTexture(Square(centre, WaterMarkNearestDiameterPixels), markDiscTexture);
                }
                GUI.color = mark.Full ? palette.WaterSourceFullColor : palette.WaterPointColor;
                GUI.DrawTexture(Square(centre, WaterMarkDiameterPixels), markDiscTexture);
                DrawnWaterMarks++;
                if (mark.Hydrant && (pointer - centre).sqrMagnitude <= WaterMarkNearestDiameterPixels * WaterMarkNearestDiameterPixels)
                {
                    hoveredHydrantText = $"소화전 {mark.Users}/{config.HydrantTruckLimit} 사용 중";
                    hoveredHydrantAt = centre;
                }
            }
            DrawNearHydrantDots(marks, pointer, palette);
            GUI.color = saved;
        }

        /// <summary>가까운 확대(세로 <c>hydrantDotMaxVisibleCells</c>칸 이하) · 「급수」 중에는 아무것도 안 골라도 소화전 점(누를 수 있다).</summary>
        private void DrawNearHydrantDots(IReadOnlyList<WaterSourceMark> marks, Vector2 pointer, FirePalette palette)
        {
            if (!grid.CityControls) return;
            foreach (WaterPoint point in unitManager.WaterPoints)
            {
                if (!point.IsHydrant || !HydrantDotShown(point) || !TryHydrantScreen(point.Center, out Vector2 at)) continue;
                if (at.x < 0f || at.y < 0f || at.x > Screen.width || at.y > Screen.height) continue;
                bool marked = false;
                foreach (WaterSourceMark mark in marks)
                    if (mark.Hydrant && mark.Cell == point.Cell) { marked = true; break; }
                if (marked) continue;
                var centre = new Vector2(at.x, Screen.height - at.y);
                int users = unitManager.HydrantUsers(point);
                GUI.color = users >= config.HydrantTruckLimit ? palette.WaterSourceFullColor : palette.WaterPointColor;
                GUI.DrawTexture(Square(centre, WaterMarkDiameterPixels), markDiscTexture);
                DrawnWaterMarks++;
                if ((pointer - centre).sqrMagnitude <= WaterMarkNearestDiameterPixels * WaterMarkNearestDiameterPixels)
                {
                    hoveredHydrantText = $"소화전 {users}/{config.HydrantTruckLimit} 사용 중{(HydrantSources().Count > 0 ? " · 클릭: 연결" : "")}";
                    hoveredHydrantAt = centre;
                }
            }
            GUI.color = Color.white;
        }

        /// <summary>먼 줌에서 고른 장비 아이콘의 얇은 파란 원(전에는 네모 틀).</summary>
        private void DrawSelectionRing(Rect icon, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            markRingTexture ??= RoundTexture(filled: false);
            Color saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(Square(icon.center, SelectionRingDiameter(icon)), markRingTexture);
            GUI.color = saved;
        }

        /// <summary>먼 줌 선택 원의 지름(아이콘의 1.35배 · 임시).</summary>
        internal static float SelectionRingDiameter(Rect icon) => Mathf.Max(icon.width, icon.height) * 1.35f;

        /// <summary>선택 표시의 맨 위 GUI y — 도시 다듬기(2026-12-16)부터 선택은 이름표 테두리라 이름표 윗변이다(전에는 아이콘 둘레 원의 맨 위).</summary>
        internal static float SelectionRingTopY(Rect icon) => icon.yMin;

        private static Rect Square(Vector2 centre, float diameter) =>
            new(centre.x - diameter * .5f, centre.y - diameter * .5f, diameter, diameter);

        /// <summary>흰 원판 · 얇은 고리(64px · 가장자리 부드럽게) — 색은 GUI.color로 입힌다.</summary>
        private static Texture2D RoundTexture(bool filled)
        {
            const int n = 64;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            var pixels = new Color32[n * n];
            float r = n * .5f - 1f;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + .5f, y + .5f), new Vector2(n * .5f, n * .5f));
                    float a = filled ? Mathf.Clamp01(r - d + .5f) : Mathf.Clamp01(1.6f - Mathf.Abs(d - (r - 2f)));
                    pixels[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
