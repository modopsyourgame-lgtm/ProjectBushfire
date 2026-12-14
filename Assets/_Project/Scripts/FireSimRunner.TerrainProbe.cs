using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Bushfire.Render;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Sim;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyWinterLook(Action<bool, string> check)
        {
            StartNewGame();
            paused = true;
            toastUntil = 0f;
            Vector2Int focus = unitManager.Station.Cell;
            SetCameraProbeView((Vector2)focus + Vector2.one * .5f, 24f, 0f);
            var tiles = (from y in Enumerable.Range(0, grid.Height)
                         from x in Enumerable.Range(0, grid.Width)
                         let cell = new Vector2Int(x, y)
                         orderby (cell - focus).sqrMagnitude
                         select cell).ToArray();
            // Keep the samples visible beside the headquarters overlay in the captures.
            int stationRadius = gridRenderer.StationSquareCells / 2;
            Vector2Int[] land = tiles.Where(cell =>
                Mathf.Max(Mathf.Abs(cell.x - focus.x), Mathf.Abs(cell.y - focus.y)) > stationRadius &&
                grid.CanPrescribedBurn(cell)).Take(3).ToArray();
            Vector2Int road = tiles.First(cell => grid.IsRoad(cell.x, cell.y));
            Vector2Int water = tiles.First(cell => grid.GetCell(cell.x, cell.y).isWater);
            Vector2Int house = tiles.First(cell => grid.GetCell(cell.x, cell.y).fuel == config.BuildingFuel);
            check(grid.BuildFirebreak(land[1].x, land[1].y), "겨울 비교용 방화선");

            static float Brightness(Color32 color) => (color.r + color.g + color.b) / 3f;
            Color32 GroundAt(Vector2Int point)
            {
                var pixels = (Color32[])typeof(FireGridRenderer).GetField("buffer",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(gridRenderer);
                return pixels[point.y * grid.Width + point.x];
            }

            yield return null;
            yield return CaptureM3Frame("summer-before", check);
            gridRenderer.DrawNormalBase(false, 0, 0, 0, 0, includeFireAppearance: false);
            Color32 summerGround = GroundAt(land[0]);
            Color32 summerFirebreak = GroundAt(land[1]);
            Color32 summerRoad = GroundAt(road);
            Color32 summerWater = GroundAt(water);
            Color32 summerHouse = GroundAt(house);
            Color summerSky = viewCamera.backgroundColor;
            Light sun = FindFirstObjectByType<SunController>().GetComponent<Light>();
            Color summerLight = sun.color;
            float summerIntensity = sun.intensity;

            mission.Season.ImportState(Season.Fire, 1, config.SummerGameMinutes);
            check(TickOnce(config.TickInterval) == CalendarStep.EnterOffSeason, "실제 달력으로 겨울 진입");
            check(grid.ApplyPrescribedBurn(land[2]), "비교용 소각지");
            toastUntil = 0f;
            yield return CaptureM3Frame("winter-snow", check);
            check(gridRenderer.Trees.DrawnTrees > 0, $"겨울 화면 수관 {gridRenderer.Trees.DrawnTrees}그루");
            gridRenderer.DrawNormalBase(false, 0, 0, 0, 0, includeFireAppearance: false);
            Color32 winterGround = GroundAt(land[0]);
            check(gridRenderer.WinterBlend == 1f && Brightness(winterGround) > Brightness(summerGround) + 32f,
                "겨울 지형 버퍼가 눈 색으로 밝아진다");
            check(GroundAt(land[1]).Equals(summerFirebreak) && GroundAt(road).Equals(summerRoad) &&
                GroundAt(water).Equals(summerWater) && GroundAt(house).Equals(summerHouse) &&
                Brightness(GroundAt(land[2])) < Brightness(winterGround) - 36f,
                "방화선·소각지·도로·물·건물이 눈 위에서 구분된다");
            check(viewCamera.backgroundColor == gridRenderer.Palette.WinterHazeColor &&
                sun.color == gridRenderer.Palette.WinterLightColor && sun.intensity < summerIntensity &&
                (snowfall?.VisibleFlakeCount ?? 0) > 0, "겨울 하늘·조명과 눈발 그리기");

            mission.Season.ImportState(Season.OffSeason, 1, config.WinterGameMinutes);
            check(TickOnce(config.TickInterval) == CalendarStep.EnterFireSeason, "실제 달력으로 다음 여름 진입");
            DismissYearResult();
            paused = true;
            toastUntil = 0f;
            yield return null;
            yield return null;
            check(gridRenderer.WinterBlend is > 0f and < 1f, "여름 복귀 때 눈이 점차 줄어든다");
            float deadline = Time.realtimeSinceStartup + gridRenderer.Palette.SnowMeltSeconds + 1f;
            while (gridRenderer.WinterBlend > 0f && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return CaptureM3Frame("summer-restored", check);
            gridRenderer.DrawNormalBase(false, 0, 0, 0, 0, includeFireAppearance: false);
            check(gridRenderer.WinterBlend == 0f && GroundAt(land[0]).Equals(summerGround) &&
                viewCamera.backgroundColor == summerSky && sun.color == summerLight &&
                Mathf.Approximately(sun.intensity, summerIntensity) && (snowfall?.VisibleFlakeCount ?? 0) == 0,
                "여름 지형·하늘·조명 복원과 눈발 종료");
        }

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
            MethodInfo drawAnalysis = render.GetMethod("DrawBlueprintBase", privateMember);
            // These exact RGB assertions isolate terrain shading from the separate fire animation.
            void DrawGroundPalette() => gridRenderer.DrawNormalBase(false, 0, 0, 0, 0, includeFireAppearance: false);

            // First verify the production colour path independently of the contour blend.
            contourMask[flat] = contourMask[sunny] = contourMask[dark] = false;
            DrawGroundPalette();
            Color32 bare = palette.ColorFor(sample);
            int Brightness(Color32 color) => color.r * 3 + color.g * 6 + color.b;
            check(buffer[flat].Equals(bare), $"평지 표시색이 기존 팔레트와 동일 · {buffer[flat]}");
            check(Brightness(buffer[sunny]) > Brightness(bare) && Brightness(buffer[dark]) < Brightness(bare),
                $"같은 연료의 맞은편 경사 밝기 · 양지 {Brightness(buffer[sunny])} / 평지 {Brightness(bare)} / 그늘 {Brightness(buffer[dark])}");

            contourMask[flat] = true;
            DrawGroundPalette();
            check(palette.DrawsNormalContour && palette.ContourIntervalMeters == 100f &&
                  buffer[flat].Equals(palette.BlendNormalContour(bare)) && !buffer[flat].Equals(bare),
                "일반 등고선의 기존 100m 간격과 옅은 혼합이 실제 버퍼에 반영된다");
            drawAnalysis.Invoke(gridRenderer, null);
            check(buffer[flat].Equals(palette.BlueprintContourColor), "분석 화면의 등고선 색은 그대로다");

            contourMask[sunny] = contourMask[dark] = true;
            float[] targets = { config.GradeThresholdModerate * .5f, config.GradeThresholdModerate * 1.1f,
                config.GradeThresholdHigh * 1.1f, config.GradeThresholdExtreme * 1.1f };
            var grades = new HashSet<Color32>();
            Color32 normalSunny = buffer[sunny], normalDark = buffer[dark];
            bool independentOfGrade = true;
            for (int i = 0; i < targets.Length; i++)
            {
                Cell burning = sample;
                burning.state = CellState.Burning;
                burning.burnTimer = fuel.BurnSeconds * .5f;
                burning.peakIntensity = targets[i] / config.BurnOutputFraction(.5f);
                cells[sunny] = cells[dark] = burning;
                DrawGroundPalette();
                if (i == 0)
                {
                    normalSunny = buffer[sunny];
                    normalDark = buffer[dark];
                }
                independentOfGrade &= buffer[sunny].Equals(normalSunny) && buffer[dark].Equals(normalDark);
                drawAnalysis.Invoke(gridRenderer, null);
                FireIntensityGrade grade = grid.GradeAt(sunny % grid.Width, sunny / grid.Width);
                Color32 original = palette.Fade(palette.ColorFor(burning, grade));
                check((int)grade == i && buffer[sunny].Equals(original) && buffer[dark].Equals(original) && grades.Add(original),
                    $"분석 화면의 {grade} 등급 색은 두 경사에서 같고 다른 등급과 구별된다 · {original}");
            }
            check(independentOfGrade, "일반 화면의 지형 바탕이 불 등급에 따라 달라지지 않는다");

            foreach (CellState state in new[] { CellState.Smouldering, CellState.Suppressed })
            {
                sample.state = state;
                cells[sunny] = cells[dark] = sample;
                if (state == CellState.Suppressed) DrawGroundPalette();
                else drawAnalysis.Invoke(gridRenderer, null);
                Color32 expected = state == CellState.Suppressed ? palette.ColorFor(sample) : palette.Fade(palette.ColorFor(sample));
                check(buffer[sunny].Equals(expected) && buffer[dark].Equals(expected),
                    $"{state} 상태색은 두 경사와 등고선에서 같다 ({(state == CellState.Suppressed ? "일반" : "분석")} 화면)");
            }

            // ⑦ 일반 지형의 세 음영 값과 분석 화면의 등급 색 독립성을 함께 확인한다.
            check(gridRenderer.TerrainShadeLevel == 1, "⑦ 기본 지형 음영은 1단계다");
            sample.state = CellState.Unburnt;
            Cell burningBase = sample;
            burningBase.state = CellState.Burning;
            burningBase.burnTimer = fuel.BurnSeconds * .5f;
            int flatL = PrepareSlope(8, 0f, 0f), sunnyL = PrepareSlope(16, .6f / .7f, -.4f / .7f), darkL = PrepareSlope(24, -3.6f, 2.4f);
            int Plateau(int x, float elevation)
            {
                const int row = 8;
                for (int y = -1; y <= 1; y++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        Cell point = sample;
                        point.elevation = elevation;
                        cells[(row + y) * grid.Width + x + dx] = point;
                    }
                return row * grid.Width + x;
            }
            int lowL = Plateau(32, 100f), highL = Plateau(40, 900f);
            // 셀 고도를 바꿨으므로 첫 검사 단계가 현재 단계와 같아도 조명 캐시를 다시 만든다.
            gridRenderer.RebuildTerrain();
            contourMask = (bool[])render.GetField("contourMask", privateMember).GetValue(gridRenderer);
            foreach (int index in new[] { flatL, sunnyL, darkL, lowL, highL }) contourMask[index] = false;
            var spreads = new Dictionary<int, int>();
            var heightGaps = new Dictionary<int, int>();
            var analysisColors = new Color32[targets.Length];
            foreach (int level in new[] { 1, 3, 2 })
            {
                gridRenderer.SetTerrainShadeLevel(level);
                DrawGroundPalette();
                Color32 bareL = palette.ColorFor(sample);
                Color32 flatColor = buffer[flatL], sunnyColor = buffer[sunnyL], darkColor = buffer[darkL];
                int spread = Brightness(sunnyColor) - Brightness(darkColor);
                spreads[level] = spread;
                heightGaps[level] = Brightness(buffer[highL]) - Brightness(buffer[lowL]);
                float HueDegrees(Color32 color) { Color.RGBToHSV(color, out float hue, out _, out _); return hue * 360f; }
                float HueGap(Color32 a, Color32 c) { float d = Mathf.Abs(HueDegrees(a) - HueDegrees(c)); return Mathf.Min(d, 360f - d); }
                float hueGap = Mathf.Max(HueGap(sunnyColor, bareL), Mathf.Max(HueGap(darkColor, bareL), HueGap(buffer[highL], bareL)));
                check(hueGap <= 3f, $"⑦ {level}단계 — 밝기만 바뀌고 색상은 그대로다 (최대 색상 차이 {hueGap:F1}°)");
                check(Brightness(sunnyColor) > Brightness(darkColor),
                    $"⑦ {level}단계 — 양지 {Brightness(sunnyColor)} · 평지 {Brightness(flatColor)} (기본색 {Brightness(bareL)}) · 그늘 {Brightness(darkColor)} · 대비 {spread} · 고도 낮음→높음 {Brightness(buffer[lowL])}→{Brightness(buffer[highL])}");

                var shown = new HashSet<Color32>();
                bool equalEverywhere = true;
                for (int i = 0; i < targets.Length; i++)
                {
                    Cell burning = burningBase;
                    burning.peakIntensity = targets[i] / config.BurnOutputFraction(.5f);
                    cells[sunnyL] = cells[darkL] = burning;
                    drawAnalysis.Invoke(gridRenderer, null);
                    Color32 actual = buffer[sunnyL];
                    if (level == 1) analysisColors[i] = actual;
                    equalEverywhere &= actual.Equals(analysisColors[i]) && buffer[darkL].Equals(actual) &&
                        !buffer[flatL].Equals(actual) && shown.Add(actual);
                }
                cells[sunnyL] = cells[darkL] = sample;
                check(equalEverywhere,
                    $"⑦ {level}단계 — 분석 화면의 네 등급 색이 서로 다르고 음영 단계·경사에 관계없이 같음");
            }
            check(spreads[2] > spreads[1] * 1.5f && spreads[3] >= spreads[2] * .9f,
                $"⑦ 2단계는 1단계보다 대비가 크다 (대비 1단계 {spreads[1]} → 2단계 {spreads[2]} → 3단계 {spreads[3]})");
            check(heightGaps[1] == 0 && heightGaps[2] == 0 && heightGaps[3] > 0 && heightGaps[3] <= 120,
                $"⑦ 높이 밝기는 3단계에서만, 높을수록 아주 조금 밝다 (낮음 100m → 높음 900m 밝기 차이 1단계 {heightGaps[1]} · 2단계 {heightGaps[2]} · 3단계 {heightGaps[3]})");
            gridRenderer.SetTerrainShadeLevel(FireGridRenderer.DefaultTerrainShadeLevel);
            check(gridRenderer.TerrainShadeLevel == 1, "⑦ 확인을 마치고 기본 1단계로 돌아왔다");

            StartNewGame();
            HoldMission();
            paused = true;
            Vector2Int mixed = MixedTerrainBoundary();
            FuelType leftFuel = grid.GetCell(mixed.x, mixed.y).fuel;
            FuelType rightFuel = grid.GetCell(mixed.x + 1, mixed.y).fuel;
            check(leftFuel != rightFuel, $"비교 지형 ({mixed.x},{mixed.y}): {leftFuel?.name} / {rightFuel?.name}");
            var end = new WaitForEndOfFrame();
            yield return WarmSurveyView(mixed, 6, 0, end);
            var mapTexture = (Texture2D)render.GetField("texture", privateMember).GetValue(gridRenderer);
            float regular = ReadTerrainStep(mapTexture, mixed);
            check(regular is > 0f and < .42f,
                $"일반 화면 텍스처에서 연료 경계 한 픽셀의 최대 색 변화 비율 {regular:P1} (상한 42%)");

            gridRenderer.CycleView();
            gridRenderer.StepLayer(2);
            yield return end;
            float blueprint = ReadTerrainStep(mapTexture, mixed);
            check(blueprint > .88f,
                $"F3 연료 분석 화면의 정확한 칸 경계 유지 ({blueprint:P1})");
            gridRenderer.CycleView();

            foreach (int zoom in new[] { 6, 24, 48 })
            {
                yield return WarmSurveyView(mixed, zoom, 0, end);
                CaptureGarageCheck($"terrain-boundary-{zoom:D3}.png");
            }
            FireAppearanceFixture.PlaceFire(grid, config, mixedFuel: true);
            foreach (int zoom in new[] { 6, 24, 48, Mathf.RoundToInt(config.ZoomMaxCellsVisible) })
            {
                yield return WarmSurveyView(mixed, zoom, 0, end);
                CaptureGarageCheck($"fire-boundary-{zoom:D3}.png");
            }

        }

        private Vector2Int MixedTerrainBoundary()
        {
            Vector2Int origin = FireAppearanceFixture.Center + new Vector2Int(11, 14);
            Vector2Int chosen = origin;
            float nearest = float.PositiveInfinity;
            static int Kind(FuelType fuel) => fuel?.name switch
            {
                "Fuel_Grassland" => 1,
                "Fuel_Shrub" => 2,
                "Fuel_EucalyptForest" => 4,
                _ => 0,
            };
            for (int y = origin.y - 18; y <= origin.y + 18; y++)
            for (int x = origin.x - 18; x <= origin.x + 18; x++)
            {
                int left = Kind(grid.GetCell(x, y).fuel);
                int right = Kind(grid.GetCell(x + 1, y).fuel);
                if (left == 0 || right == 0 || left == right) continue;
                int wanted = 7 ^ (left | right);
                bool third = false;
                for (int dy = -5; dy <= 5 && !third; dy++)
                    for (int dx = -5; dx <= 5 && !third; dx++)
                        third = Kind(grid.GetCell(x + dx, y + dy).fuel) == wanted;
                if (!third) continue;
                var point = new Vector2Int(x, y);
                float distance = (point - origin).sqrMagnitude;
                if (distance >= nearest) continue;
                nearest = distance;
                chosen = point;
            }
            return chosen;
        }

        private static float ReadTerrainStep(Texture2D source, Vector2Int left)
        {
            const int scale = 8;
            RenderTexture raster = RenderTexture.GetTemporary(source.width * scale, source.height * scale, 0);
            RenderTexture previous = RenderTexture.active;
            var strip = new Texture2D(scale + 1, 1, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(source, raster);
                RenderTexture.active = raster;
                strip.ReadPixels(new Rect(left.x * scale + scale / 2 - 1, left.y * scale + scale / 2, scale + 1, 1), 0, 0);
                Color32[] samples = strip.GetPixels32();
                float peak = 0f, sum = 0f;
                for (int i = 1; i < samples.Length; i++)
                {
                    Color32 a = samples[i - 1], b = samples[i];
                    float jump = Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                    peak = Mathf.Max(peak, jump);
                    sum += jump;
                }
                return sum > 4f ? peak / sum : -1f;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(raster);
                Destroy(strip);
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
