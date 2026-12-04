using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Bushfire.Render;
using Bushfire.Sim;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyTerrainLook(Action<bool, string> check)
        {
            const BindingFlags privateMember = BindingFlags.Instance | BindingFlags.NonPublic;
            StartNewGame();
            paused = true;
            toastUntil = 0f;
            Screen.SetResolution(1440, 900, FullScreenMode.Windowed);
            float deadline = Time.realtimeSinceStartup + 8f;
            while ((Screen.width != 1440 || Screen.height != 900) && Time.realtimeSinceStartup < deadline)
                yield return null;
            check(Screen.width == 1440 && Screen.height == 900, "1440×900 Windows 캡처 해상도");

            Vector2Int ridge = TerrainProbeView();
            cameraFocus = gridRenderer.transform.TransformPoint(new Vector3(ridge.x + .5f, 0f, ridge.y + .5f) * config.CellSizeMeters);
            zoomVisibleCells = 64f;
            ApplyCamera();
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureGarageCheck("terrain-normal.png");
            gridRenderer.CycleView();
            gridRenderer.StepLayer(1);
            ApplyBackgroundColor();
            yield return null;
            yield return new WaitForEndOfFrame();
            CaptureGarageCheck("terrain-analysis.png");
            gridRenderer.CycleView();
            gridRenderer.CycleView();
            ApplyBackgroundColor();
            check(true, $"고정 비교 위치 · 지도 시드 {config.Seed} · 중심 {ridge} · 확대 {zoomVisibleCells:G}셀");

            Type render = typeof(FireGridRenderer);
            var palette = (FirePalette)render.GetField("palette", privateMember).GetValue(gridRenderer);
            var cells = (Cell[])typeof(FireGrid).GetField("cells", privateMember).GetValue(grid);
            var fuel = Array.Find(cells, cell => !cell.isWater && cell.fuel != null && cell.fuel.BurnSeconds > 0).fuel;
            Cell sample = new() { fuel = fuel, fuelAmount = 1f, state = CellState.Unburnt, elevation = 450f };
            int PrepareSlope(int x, float riseX, float riseZ)
            {
                const int row = 8;
                for (int y = -1; y <= 1; y++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        Cell point = sample;
                        point.elevation += (riseX * dx + riseZ * y) * config.CellSizeMeters;
                        cells[(row + y) * grid.Width + x + dx] = point;
                    }
                return row * grid.Width + x;
            }

            int flat = PrepareSlope(8, 0f, 0f);
            int sunny = PrepareSlope(16, .6f / .7f, -.4f / .7f);
            int dark = PrepareSlope(24, -3.6f, 2.4f);
            gridRenderer.RebuildTerrain();
            var buffer = (Color32[])render.GetField("buffer", privateMember).GetValue(gridRenderer);
            var contourMask = (bool[])render.GetField("contourMask", privateMember).GetValue(gridRenderer);
            MethodInfo drawNormal = render.GetMethod("DrawNormalBase", privateMember);
            MethodInfo drawAnalysis = render.GetMethod("DrawBlueprintBase", privateMember);

            // First verify the production colour path independently of the contour blend.
            contourMask[flat] = contourMask[sunny] = contourMask[dark] = false;
            drawNormal.Invoke(gridRenderer, null);
            Color32 bare = palette.ColorFor(sample);
            int Brightness(Color32 color) => color.r * 3 + color.g * 6 + color.b;
            check(buffer[flat].Equals(bare), $"평지 표시색이 기존 팔레트와 동일 · {buffer[flat]}");
            check(Brightness(buffer[sunny]) > Brightness(bare) && Brightness(buffer[dark]) < Brightness(bare),
                $"같은 연료의 맞은편 경사 밝기 · 양지 {Brightness(buffer[sunny])} / 평지 {Brightness(bare)} / 그늘 {Brightness(buffer[dark])}");

            contourMask[flat] = true;
            drawNormal.Invoke(gridRenderer, null);
            check(palette.DrawsNormalContour && palette.ContourIntervalMeters == 100f &&
                  buffer[flat].Equals(palette.BlendNormalContour(bare)) && !buffer[flat].Equals(bare),
                "일반 등고선의 기존 100m 간격과 옅은 혼합이 실제 버퍼에 반영된다");
            drawAnalysis.Invoke(gridRenderer, null);
            check(buffer[flat].Equals(palette.BlueprintContourColor), "분석 화면의 등고선 색은 그대로다");

            contourMask[sunny] = contourMask[dark] = true;
            float[] targets = { config.GradeThresholdModerate * .5f, config.GradeThresholdModerate * 1.1f,
                config.GradeThresholdHigh * 1.1f, config.GradeThresholdExtreme * 1.1f };
            var grades = new HashSet<Color32>();
            for (int i = 0; i < targets.Length; i++)
            {
                Cell burning = sample;
                burning.state = CellState.Burning;
                burning.burnTimer = fuel.BurnSeconds * .5f;
                burning.peakIntensity = targets[i] / config.BurnOutputFraction(.5f);
                cells[sunny] = cells[dark] = burning;
                drawNormal.Invoke(gridRenderer, null);
                FireIntensityGrade grade = grid.GradeAt(sunny % grid.Width, sunny / grid.Width);
                Color32 original = palette.ColorFor(burning, grade);
                check((int)grade == i && buffer[sunny].Equals(original) && buffer[dark].Equals(original) && grades.Add(original),
                    $"{grade} 단계는 두 경사와 등고선에서 같은 색으로 유지되고 다른 단계와 구별된다 · {original}");
            }

            foreach (CellState state in new[] { CellState.Smouldering, CellState.Suppressed })
            {
                sample.state = state;
                cells[sunny] = cells[dark] = sample;
                drawNormal.Invoke(gridRenderer, null);
                check(buffer[sunny].Equals(palette.ColorFor(sample)) && buffer[dark].Equals(palette.ColorFor(sample)),
                    $"{state} 상태색은 음영과 등고선의 영향을 받지 않는다");
            }
        }

        private Vector2Int TerrainProbeView()
        {
            Vector2Int chosen = new(grid.Width / 2, grid.Height / 2);
            float bestRange = -1f;
            for (int y = 32; y < grid.Height - 32; y += 16)
                for (int x = 32; x < grid.Width - 32; x += 16)
                {
                    float minimum = float.PositiveInfinity, maximum = float.NegativeInfinity;
                    for (int dy = -24; dy <= 24; dy += 4)
                        for (int dx = -28; dx <= 28; dx += 4)
                        {
                            float height = grid.GetCell(x + dx, y + dy).elevation;
                            minimum = Mathf.Min(minimum, height);
                            maximum = Mathf.Max(maximum, height);
                        }
                    if (maximum - minimum <= bestRange) continue;
                    bestRange = maximum - minimum;
                    chosen = new Vector2Int(x, y);
                }
            return chosen;
        }
    }
}
