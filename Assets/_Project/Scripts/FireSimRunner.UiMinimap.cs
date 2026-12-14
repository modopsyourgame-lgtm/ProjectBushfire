using System.Diagnostics;
using UnityEngine;
using Bushfire.Sim;
using Bushfire.Units;

namespace Bushfire
{
    /// <summary>
    /// 4단계 왼쪽 미니맵(약 200×124) — 지도 전체 축소. 불은 빨간 점, 내 장비는 파란 점, 지금 카메라 범위는 흰 사각형(지도는 처음부터 전부 열려 있다 — 2026-12-12 구역 잠금 삭제). 누르면 그 위치로 카메라가 간다.
    ///
    /// <b>비용 방법.</b> 지도는 <see cref="MinimapPixels"/>² 낮은 해상도 텍스처 한 장에 <see cref="MinimapBakeSeconds"/>초(실시간)마다 한 번만 다시 굽는다(셀 4만 개를 매 프레임 안 읽는다).
    /// 장비 점과 카메라 사각형은 그 위에 매 프레임 그린다(장비 수십 개 + 선 네 개). 카메라 네 모서리의 지형 광선은 <see cref="MinimapCornerSeconds"/>초마다만 다시 푼다.
    /// 굽는 시간은 <see cref="MinimapBakeMilliseconds"/>로 재서 자체 검사가 로그로 남긴다(<c>[미니맵]</c>).
    /// 굽는 값은 읽기 전용이라 시뮬 결과에 영향이 없다.
    /// </summary>
    public partial class FireSimRunner
    {
        private const int MinimapPixels = 100;
        private const float MinimapBakeSeconds = .5f;
        private const float MinimapCornerSeconds = .1f;
        private const float MinimapWidth = 256f, MinimapHeight = 158f;

        private Texture2D minimapTexture;
        private Color32[] minimapBuffer;
        private float minimapBakeTime = -99f, minimapCornerTime = -99f;
        private bool minimapDragging, minimapCornersValid;
        private readonly Vector2[] minimapCorners = new Vector2[4];
        private double minimapBakeTotalMs;
        private int minimapBakeCount;
        private float minimapBakeMaxMs;
        private int minimapGridWidth, minimapGridHeight;

        internal double MinimapBakeAverageMilliseconds => minimapBakeCount == 0 ? 0d : minimapBakeTotalMs / minimapBakeCount;
        internal float MinimapBakeMaxMilliseconds => minimapBakeMaxMs;
        internal int MinimapBakeCount => minimapBakeCount;

        private static Rect UiMinimapRect() => new(10f, HudBottomRect.y + (HudBottomHeight - MinimapHeight) * .5f, MinimapWidth, MinimapHeight);
        private static Rect UiMinimapMap() { Rect r = UiMinimapRect(); return new Rect(r.x, r.y, MinimapHeight, MinimapHeight); }

        private Vector2 MinimapToScreen(Rect map, Vector2 cell) =>
            new(map.x + cell.x / grid.Width * map.width, map.yMax - cell.y / grid.Height * map.height);

        private void BakeMinimap()
        {
            var clock = Stopwatch.StartNew();
            if (minimapTexture == null || minimapGridWidth != grid.Width || minimapGridHeight != grid.Height)
            {
                if (minimapTexture != null) Destroy(minimapTexture);
                minimapTexture = new Texture2D(MinimapPixels, MinimapPixels, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                minimapBuffer = new Color32[MinimapPixels * MinimapPixels];
                minimapGridWidth = grid.Width;
                minimapGridHeight = grid.Height;
            }
            float stepX = grid.Width / (float)MinimapPixels, stepY = grid.Height / (float)MinimapPixels;
            var palette = gridRenderer.Palette;
            BuildingFires buildings = grid.Buildings;   // 타는 건물도 빨간 점 · 무너진 건물은 탄 색(도시 화재)
            for (int py = 0; py < MinimapPixels; py++)
                for (int px = 0; px < MinimapPixels; px++)
                {
                    int x0 = Mathf.FloorToInt(px * stepX), y0 = Mathf.FloorToInt(py * stepY);
                    int x1 = Mathf.Min(grid.Width - 1, Mathf.Max(x0, Mathf.FloorToInt((px + 1) * stepX) - 1));
                    int y1 = Mathf.Min(grid.Height - 1, Mathf.Max(y0, Mathf.FloorToInt((py + 1) * stepY) - 1));
                    bool burning = false, suppressed = false, burnt = false;
                    for (int y = y0; y <= y1 && !burning; y++)
                        for (int x = x0; x <= x1; x++)
                        {
                            CellState state = grid.GetCell(x, y).state;
                            if (state is CellState.Burning or CellState.Igniting) { burning = true; break; }
                            if (buildings != null && buildings.IsBurningCell(y * grid.Width + x)) { burning = true; break; }
                            suppressed |= state == CellState.Suppressed;
                            burnt |= state is CellState.Burnt or CellState.Smouldering ||
                                (buildings != null && buildings.IsCollapsedCell(y * grid.Width + x));
                        }
                    Cell cell = grid.GetCell(x0, y0);
                    Color32 color;
                    if (burning) color = new Color32(255, 70, 55, 255);
                    else if (cell.isWater) color = new Color32(26, 44, 64, 255);
                    else if (suppressed) color = new Color32(185, 190, 195, 255);
                    else if (burnt) color = new Color32(70, 52, 46, 255);
                    else if (cell.fuel == null) color = new Color32(46, 50, 56, 255);
                    else if (cell.fuel.LossPenaltyMultiplier > 1f) color = new Color32(150, 150, 156, 255);
                    else
                    {
                        Color32 natural = palette.NaturalColorFor(cell.fuel);
                        color = new Color32((byte)(natural.r * .5f), (byte)(natural.g * .5f), (byte)(natural.b * .5f), 255);
                    }
                    minimapBuffer[py * MinimapPixels + px] = color;
                }
            minimapTexture.SetPixels32(minimapBuffer);
            minimapTexture.Apply(false);
            float ms = (float)clock.Elapsed.TotalMilliseconds;
            minimapBakeTotalMs += ms;
            minimapBakeCount++;
            if (ms > minimapBakeMaxMs) minimapBakeMaxMs = ms;
            minimapBakeTime = Time.unscaledTime;
        }

        private void RefreshMinimapCorners(Rect screenArea)
        {
            if (Time.unscaledTime - minimapCornerTime < MinimapCornerSeconds && minimapCornersValid) return;
            minimapCornerTime = Time.unscaledTime;
            Vector2[] corners =
            {
                new(screenArea.xMin, Screen.height - screenArea.yMin), new(screenArea.xMax, Screen.height - screenArea.yMin),
                new(screenArea.xMax, Screen.height - screenArea.yMax), new(screenArea.xMin, Screen.height - screenArea.yMax),
            };
            minimapCornersValid = true;
            for (int i = 0; i < 4; i++)
            {
                if (!TryGetGridPoint(corners[i], out Vector2 hit) && !TryGetGroundPoint(corners[i], out hit)) { minimapCornersValid = false; return; }
                minimapCorners[i] = new Vector2(Mathf.Clamp(hit.x, 0f, grid.Width), Mathf.Clamp(hit.y, 0f, grid.Height));
            }
        }

        private void UiLineSegment(Vector2 a, Vector2 b, Color color, float width)
        {
            if (Event.current.type != EventType.Repaint) return;
            Vector2 delta = b - a;
            float length = delta.magnitude;
            if (length < .5f) return;
            Matrix4x4 saved = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, a);
            DrawFlat(new Rect(a.x, a.y - width * .5f, length, width), color);
            GUI.matrix = saved;
        }

        private void DrawUiMinimap()
        {
            Rect box = UiMinimapRect(), map = UiMinimapMap();
            if (Event.current.type == EventType.Repaint && (minimapTexture == null || Time.unscaledTime - minimapBakeTime >= MinimapBakeSeconds))
                BakeMinimap();
            if (minimapTexture == null) return;
            DrawFlat(new Rect(map.x - 1f, map.y - 1f, map.width + 2f, map.height + 2f), UiLine);
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(map, minimapTexture, ScaleMode.StretchToFill, false);

            // 카메라 범위(흰 사각형)
            RefreshMinimapCorners(UiToScreen(new Rect(0f, HudTopHeight, UiW, HudBottomRect.yMin - HudTopHeight)));   // 지도가 보이는 화면 픽셀 범위
            if (minimapCornersValid)
            {
                Vector2[] points = new Vector2[4];
                for (int i = 0; i < 4; i++) points[i] = MinimapToScreen(map, minimapCorners[i]);
                for (int i = 0; i < 4; i++) UiLineSegment(points[i], points[(i + 1) % 4], Color.white, 1.5f);
            }

            // 내 장비(파란 점) — 고른 장비는 흰 테두리
            foreach (Unit unit in unitManager.Units)
            {
                if (unit.Lost || unit is CrewSquad { IsAboard: true }) continue;
                Vector2 point = MinimapToScreen(map, unit.Position);
                var dot = new Rect(point.x - 2.5f, point.y - 2.5f, 5f, 5f);
                if (unitManager.IsSelected(unit)) DrawFlat(new Rect(dot.x - 1f, dot.y - 1f, 7f, 7f), Color.white);
                DrawFlat(dot, UiBlue);
            }

            // 설명(범례) — 점이 무엇인지 글로 적는다
            float legendX = map.xMax + 8f, legendWidth = box.xMax - legendX;
            UiDot(new Rect(legendX, box.y + 20f, 12f, 12f), UiRed);
            UiLabel(new Rect(legendX + 16f, box.y + 15f, legendWidth - 16f, 24f), "불", UiText, UiFontMid);
            UiDot(new Rect(legendX, box.y + 56f, 12f, 12f), UiBlue);
            UiLabel(new Rect(legendX + 16f, box.y + 51f, legendWidth - 16f, 24f), "내 장비", UiText, UiFontMid);
            DrawFrame(new Rect(legendX, box.y + 92f, 12f, 12f), Color.white, 1.5f);
            UiLabel(new Rect(legendX + 16f, box.y + 87f, legendWidth - 16f, 24f), "화면", UiText, UiFontMid);
            UiLabel(new Rect(legendX, box.y + 124f, legendWidth, 22f), "눌러 이동", UiMuted);
            GUI.Label(map, new GUIContent(string.Empty, "지도 전체 — 누르면 그 위치로 카메라가 이동해요"), GUIStyle.none);

            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && map.Contains(e.mousePosition)) { minimapDragging = true; MoveCameraFromMinimap(map, e.mousePosition); e.Use(); }
            else if (e.type == EventType.MouseDrag && minimapDragging) { MoveCameraFromMinimap(map, e.mousePosition); e.Use(); }
            else if (e.type == EventType.MouseUp && minimapDragging) { minimapDragging = false; e.Use(); }
        }

        private void MoveCameraFromMinimap(Rect map, Vector2 mouse)
        {
            float gx = Mathf.Clamp((mouse.x - map.x) / map.width * grid.Width, 0f, grid.Width - 1f);
            float gy = Mathf.Clamp((map.yMax - mouse.y) / map.height * grid.Height, 0f, grid.Height - 1f);
            followTarget = null;
            CenterCameraOn(new Vector2Int(Mathf.FloorToInt(gx), Mathf.FloorToInt(gy)));
        }
    }
}
