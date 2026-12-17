using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.InputSystem;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyFireAppearance(Action<bool, string> check)
        {
            StartNewGame();
            // B3(2026-12-17): 새 불 연출(FireLook)이 옛 불꽃 껍질 · 연기 줄기를 대신한다 — 이 검사는 옛 불 그림(FireEffects)을 재므로 새 연출을 끄고 돈다. 새 연출은 city-firelook · city-firelook-rules가 잰다.
            gridRenderer.FireLook.Enabled = false;
            HoldMission();
            paused = true;
            var focus = FireAppearanceFixture.Center;
            var end = new WaitForEndOfFrame();
            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var oldBackground = InputSystem.settings.backgroundBehavior;
            int oldVsync = QualitySettings.vSyncCount, oldTarget = Application.targetFrameRate;
            try
            {
                Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
                double deadline = Time.realtimeSinceStartupAsDouble + 8;
                while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return end;
                check(Screen.width == 1920 && Screen.height == 1080, $"화면과 성능 검사 해상도 {Screen.width}×{Screen.height}");
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                gridRenderer.UnitReadabilityEnabled = true;

                Vector2Int stationCell = unitManager.Station.Cell;
                yield return WarmSurveyView(stationCell, 24, 0, end);
                int half = gridRenderer.StationSquareCells / 2;
                var stationSquare = new RectInt(stationCell.x - half, stationCell.y - half,
                    gridRenderer.StationSquareCells, gridRenderer.StationSquareCells);
                Vector2Int sample = default;
                Color32 white = gridRenderer.Palette.FireStationColor;
                foreach (Vector2Int cell in stationSquare.allPositionsWithin)
                    if (FireGrid.IsCellFlammable(grid.GetCell(cell.x, cell.y)) && !grid.IsRoad(cell.x, cell.y) &&
                        !grid.GetCell(cell.x, cell.y).isWater && gridRenderer.PixelAt(cell.x, cell.y).Equals(white))
                    {
                        sample = cell;
                        break;
                    }
                bool stationBurns = stationSquare.Contains(sample) && grid.TryIgnite(sample.x, sample.y);
                gridRenderer.Refresh();
                float ember = gridRenderer.FireGroundMaskAt(sample).r;
                Color32 terrain = gridRenderer.PixelAt(sample.x, sample.y);
                yield return end;
                check(stationBurns && ember > .8f && !terrain.Equals(white),
                    $"소방서 흰 판이 불씨가 제출된 화재 셀을 덮지 않는다 ({sample}, 착화 {stationBurns}, 마스크 {ember:F2}, 지형 {terrain})");
                grid.ResetForNextFire();
                gridRenderer.ResetFireVisualTransitions();

                yield return VerifyConnectedFireRegion(focus, check, end);

                int grades = FireAppearanceFixture.PlaceFire(grid, config, gradeSamples: true);
                yield return WarmSurveyView(focus, 6, 0, end);
                var effects = gridRenderer.RenderedFire;
                var order = new[] { FireIntensityGrade.Low, FireIntensityGrade.Moderate, FireIntensityGrade.High, FireIntensityGrade.Extreme };
                var asset = Resources.Load<Material>("FireBillboard");
                check(asset != null && asset.HasProperty("_FlameTex") && asset.GetTexture("_FlameTex") != null &&
                    asset.GetTexture("_FlameTex").name == "fire_01" && asset.GetTexture("_SparkTex") != null,
                    "불꽃과 불티가 불꽃 재질에 연결된 Kenney 텍스처를 사용");
                check(grades == 4, "같은 지도에서 네 등급을 나란히 배치");
                var volumeField = typeof(FireEffects).GetField("volumes",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                object volumeRenderer = volumeField?.GetValue(effects);
                var shapeField = volumeRenderer?.GetType().GetField("shape",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Mesh flameShape = shapeField?.GetValue(volumeRenderer) as Mesh;
                check(flameShape != null && VerifyFlameSilhouette(flameShape, check),
                    "자체 생성한 입체 불꽃 메시를 실제 렌더러에 사용");
                var lightsProperty = typeof(FireEffects).GetProperty("LightCount",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                int visibleLights = (int?)lightsProperty?.GetValue(effects) ?? 0;
                check(visibleLights is > 0 and <= 3, $"가장 센 불기둥의 점광 효과 {visibleLights}/3개");
                foreach (int zoom in new[] { 6, 24, 48 })
                {
                    yield return WarmSurveyView(focus, zoom, 0, end);
                    var columns = effects.Billboards.Where(p => !p.IsSmoke && !p.IsSpark).GroupBy(p => p.Cell).ToArray();
                    bool centered = columns.Length == 4 && columns.All(group => group.Count() == 1 && group.All(p =>
                        Vector2.Distance(new Vector2(p.Source.x, p.Source.z), new Vector2(p.Center.x, p.Center.z)) < .001f));
                    check(centered, $"{zoom}셀에서 한 칸의 불꽃 레이어가 같은 중심축을 공유 ({columns.Length}칸)");
                    CaptureGarageCheck($"fire-columns-{zoom:D3}.png");
                }

                yield return WarmSurveyView(focus, 6, 0, end);
                var low = effects.Billboards.First(p => !p.IsSmoke && !p.IsSpark && p.Grade == FireIntensityGrade.Low);
                var cells = (Cell[])typeof(FireGrid).GetField("cells",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(grid);
                int cellIndex = low.Cell.y * grid.Width + low.Cell.x;
                Cell original = cells[cellIndex];
                float[] heights = new float[3];
                for (int i = 0; i < heights.Length; i++)
                {
                    cells[cellIndex].peakIntensity = original.peakIntensity * (.15f + .4f * i);
                    float settled = Time.unscaledTime + 1.05f;
                    while (Time.unscaledTime < settled) yield return end;
                    heights[i] = effects.Billboards.Where(p => p.Cell == low.Cell && !p.IsSmoke && !p.IsSpark)
                        .Max(p => p.Height);
                }
                cells[cellIndex] = original;
                check(heights[1] > heights[0] && heights[2] > heights[1] && heights[2] - heights[0] >= .15f,
                    $"낮음 등급 안에서도 강도에 따라 높이가 연속 증가 ({string.Join(" / ", heights.Select(h => h.ToString("F2")))}m)");
                yield return WarmSurveyView(focus, 6, 0, end);
                var initial = effects.Billboards.First(particle => !particle.IsSmoke && particle.Grade == FireIntensityGrade.Extreme);
                Vector2Int testCell = initial.Cell;
                float previousHeight = ProjectedFireHeight(effects.Billboards.Where(p => !p.IsSmoke && p.Cell == testCell));
                bool stepped = true;
                CaptureGarageCheck("water-before.png");
                for (int next = (int)FireIntensityGrade.High; next >= (int)FireIntensityGrade.Low; next--)
                {
                    float increment = .02f * config.StepWaterUnits((FireIntensityGrade)next) * config.SprayWaterPerCell;
                    for (int dose = 0; dose < 1024 && (int)grid.GradeAt(testCell.x, testCell.y) > next; dose++)
                        grid.ApplySuppressionWater(testCell.x, testCell.y, increment);
                    if (next == (int)FireIntensityGrade.High)
                    {
                        double splash = Time.realtimeSinceStartupAsDouble + .28;
                        while (Time.realtimeSinceStartupAsDouble < splash) yield return end;
                        var wet = effects.Billboards.Where(p => p.Cell == testCell).ToArray();
                        float wetHeight = ProjectedFireHeight(wet.Where(p => !p.IsSmoke && !p.IsSpark));
                        bool visibleSteam = wet.Any(p => p.IsSmoke && p.Tint.r > 200 && p.Height > config.CellSizeMeters * .3f);
                        check(wetHeight > 0f && wetHeight < previousHeight && visibleSteam,
                            $"물이 닿은 칸의 불기둥은 줄고 흰 증기가 커진다 ({previousHeight:F1} → {wetHeight:F1}px, 증기 {visibleSteam})");
                        CaptureGarageCheck("water-during.png");
                    }
                    double untilDry = Time.realtimeSinceStartupAsDouble + gridRenderer.Palette.SteamSeconds + .3;
                    while (Time.realtimeSinceStartupAsDouble < untilDry) yield return end;
                    var particles = effects.Billboards.Where(p => !p.IsSmoke && p.Cell == testCell).ToArray();
                    float smaller = ProjectedFireHeight(particles);
                    bool lower = grid.GetCell(testCell.x, testCell.y).state == CellState.Burning &&
                        particles.Any(p => (int)p.Grade == next) && smaller > 0f && smaller < previousHeight;
                    check(lower, $"살수 후 {FireIntensityNames.Of((FireIntensityGrade)next)} 실제 등급 " +
                        $"{FireIntensityNames.Of(grid.GradeAt(testCell.x, testCell.y))} · 불꽃 높이 {previousHeight:F1}→{smaller:F1}px");
                    stepped &= lower;
                    previousHeight = smaller;
                }
                check(stepped, "실제 살수로 극한 → 높음 → 중간 → 낮음에서 불꽃 화면 높이가 매번 감소");

                // Use the same naturally forested cell for the flame origin, char and recovery checks.
                grid.ResetForNextFire();
                Vector2Int forestCell = Enumerable.Range(0, cells.Length)
                    .Where(i => cells[i].fuel == config.ForestFuel)
                    .Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                    .OrderBy(cell => (cell - focus).sqrMagnitude)
                    .First();
                yield return WarmSurveyView(forestCell, 6, 0, end);
                grid.TryIgnite(forestCell.x, forestCell.y);
                int forestIndex = forestCell.y * grid.Width + forestCell.x;
                cells[forestIndex].state = CellState.Burning;
                cells[forestIndex].burnTimer = config.ForestFuel.BurnSeconds;
                cells[forestIndex].peakIntensity = config.GradeThresholdExtreme * 2f;
                yield return new WaitForSecondsRealtime(FireGridRenderer.FlameRiseSeconds);
                yield return end;
                var forestPillar = effects.Billboards.Where(p => p.Cell == forestCell && !p.IsSmoke && !p.IsSpark).ToArray();
                Vector3 ground = CameraProbeGround((Vector2)forestCell + Vector2.one * .5f);
                check(forestPillar.Length > 0 && forestPillar[0].Source.y > ground.y + 5f &&
                      gridRenderer.FireGroundMaskAt(forestCell).b > .25f,
                    "숲 화재의 불기둥은 수관에 닿고 그을림 강도가 수목 마스크에 전달된다");
                CaptureGarageCheck("burning-canopy.png");

                cells[forestIndex].state = CellState.Burnt;
                cells[forestIndex].fuelAmount = 0f;
                float fadeUntil = Time.unscaledTime + 1.3f;
                while (Time.unscaledTime < fadeUntil) yield return end;
                check(gridRenderer.Trees.FadeAt(forestCell.x, forestCell.y) is > .15f and < .4f &&
                      gridRenderer.FireGroundMaskAt(forestCell).g > .9f,
                    "다 탄 수목은 그을림 마스크를 유지한 작은 그루터기로 남는다");
                CaptureGarageCheck("burnt-forest.png");

                grid.ResetForNextFire();
                fadeUntil = Time.unscaledTime + 1.3f;
                while (Time.unscaledTime < fadeUntil) yield return end;
                check(gridRenderer.Trees.FadeAt(forestCell.x, forestCell.y) > .9f,
                    "다음 화재를 위한 연료 복구 시 수목 크기 복원");

                grid.ResetForNextFire();
                FireAppearanceFixture.PlaceFire(grid, config, gradeSamples: true);
                yield return end;
                yield return WarmSurveyView(focus, 6, 0, end);
                var firstFlames = effects.Billboards.Where(p => !p.IsSmoke).ToDictionary(p => p.Seed, p => (p.Phase, p.Width));
                double sampleAt = Time.realtimeSinceStartupAsDouble + .23;
                while (Time.realtimeSinceStartupAsDouble < sampleAt) yield return end;
                check(effects.Billboards.Any(p => !p.IsSmoke && firstFlames.TryGetValue(p.Seed, out var previous) &&
                    (Mathf.Abs(p.Phase - previous.Phase) > .02f || Mathf.Abs(p.Width - previous.Width) > .01f)) &&
                    Mathf.Abs(FireGridRenderer.GroundFireLightAt(.1f, 0f) - FireGridRenderer.GroundFireLightAt(.3f, 0f)) > .003f,
                    "불꽃의 모양과 불 셀의 밝기가 서로 다른 시각에 바뀜");

                var strongFireCells = effects.Billboards.Where(p => p.IsVolume && p.Grade >= FireIntensityGrade.High)
                    .Select(p => p.Cell).ToHashSet();
                var smokeStrands = effects.Billboards.Where(p => p.IsSmoke && p.Height > 120f).ToArray();
                bool weakHaze = effects.Billboards.Any(p => p.IsSmoke && p.Grade < FireIntensityGrade.High && p.Alpha <= .2f);
                check(weakHaze, "약한 불에는 기존 옅은 연기가 남음");
                check(strongFireCells.Count == 2 && smokeStrands.Length == 2 &&
                    strongFireCells.SetEquals(smokeStrands.Select(p => p.Cell)) &&
                    smokeStrands.All(p => OffsetInsideCell(p.Source, p.Cell) && p.Height >= 185f) &&
                    Mathf.Abs(smokeStrands[0].Height - smokeStrands[1].Height) >= .01f &&
                    Mathf.Abs(smokeStrands[0].Width - smokeStrands[1].Width) >= .01f &&
                    effects.Billboards.Count(p => p.IsSmoke && p.Grade >= FireIntensityGrade.High) == smokeStrands.Length,
                    $"센 불 두 칸이 서로 다른 높이·폭의 독립 연기를 한 줄기씩 방출 ({smokeStrands.Length}/2)");
                check(smokeStrands.Length == 2 && smokeStrands.All(p =>
                        p.Height * Mathf.Abs(p.Up.y) >= 380f && p.Width >= 28f && p.Alpha >= .94f && p.Tint.r <= 22),
                    "독립 연기가 380m 이상·폭 28m 이상·알파 0.94 이상의 짙은 줄기로 표시");

                var nearFadeMethod = typeof(FireEffects).GetMethod("SmokeNearFade",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                float near = (float?)nearFadeMethod?.Invoke(null, new object[] { 14f }) ?? 1f;
                float middle = (float?)nearFadeMethod?.Invoke(null, new object[] { 34f }) ?? 1f;
                float far = (float?)nearFadeMethod?.Invoke(null, new object[] { 62f }) ?? 0f;
                check(near is > .02f and < .12f && middle is > .45f and < .8f && far >= .99f,
                    $"카메라 근접 연기 알파 배율 ({near:F2} / {middle:F2} / {far:F2})");
                Vector2 wind = config.WindDirection;
                Vector2 smokeTravel = MeanSmokeTravel();
                float angle = config.WindDirectionDegrees;
                SetPrivate(config, "windDirectionDegrees", Mathf.Repeat(angle + 180f, 360f));
                yield return end;
                Vector2 reverseTravel = MeanSmokeTravel();
                SetPrivate(config, "windDirectionDegrees", angle);
                check(Vector2.Dot(smokeTravel, wind) > .1f && Vector2.Dot(reverseTravel, wind) < -.1f,
                    $"강한 불의 기둥은 풍향 반전 시 기울기도 반전 ({smokeTravel} → {reverseTravel})");
                check(asset != null && asset.HasProperty("_SmokeTex") && asset.GetTexture("_SmokeTex") != null &&
                    asset.GetTexture("_SmokeTex").name == "smoke_07", "연기가 Kenney 반투명 원본 이미지를 사용");
                // A full plume height is easier to sample at tactical zoom.
                yield return WarmSurveyView(focus, 24, 0, end);
                float peakOpacity = 0f, peakAltitude = 0f;
                bool withinSmokeCaps = true;
                double smokeUntil = Time.realtimeSinceStartupAsDouble + 3.2;
                do
                {
                    yield return end;
                    withinSmokeCaps &= effects.SmokeCount <= 32;
                    foreach (var puff in effects.Billboards)
                    {
                        if (!puff.IsSmoke) continue;
                        float top = puff.Center.y - puff.Source.y +
                            (Mathf.Abs(puff.Up.y) * puff.Height + Mathf.Abs(puff.Right.y) * puff.Width) * .5f;
                        peakAltitude = Mathf.Max(peakAltitude, top);
                        peakOpacity = Mathf.Max(peakOpacity, puff.Alpha);
                        withinSmokeCaps &= top <= 540f && puff.Alpha <= .98f;
                    }
                } while (Time.realtimeSinceStartupAsDouble < smokeUntil);
                check(withinSmokeCaps && peakOpacity >= .94f && peakAltitude >= 380f,
                    $"연기 주기 전체의 최대 불투명도 {peakOpacity:F3} · 지면 위 상단 {peakAltitude:F1}m · 동시 32개 상한");
                CaptureGarageCheck("smoke-plume.png");

                grid.ResetForNextFire();
                var priorityCells = Enumerable.Range(-10, 21).Select(x => focus + new Vector2Int(x, 0)).ToArray();
                var originalRow = priorityCells.Select(p => cells[p.y * grid.Width + p.x]).ToArray();
                FuelType smokeFuel = config.FuelBands.Select(band => band.fuel).First(f => f.name == "Fuel_Grassland");
                grid.TryIgnite(focus.x, focus.y);
                foreach (Vector2Int point in priorityCells)
                {
                    int i = point.y * grid.Width + point.x;
                    Cell source = cells[i];
                    source.fuel = smokeFuel;
                    source.state = CellState.Burning;
                    source.burnTimer = smokeFuel.BurnSeconds;
                    source.peakIntensity = config.GradeThresholdExtreme / config.BurnOutputFraction(0f);
                    cells[i] = source;
                }
                grid.Tick(config.TickInterval);
                foreach (var (zoom, limit) in new[] { (48, 10), (96, 6) })
                {
                    yield return WarmSurveyView(focus, zoom, 0, end);
                    Vector3 cameraLocal = gridRenderer.transform.InverseTransformPoint(viewCamera.transform.position) / config.CellSizeMeters;
                    Vector2 cameraCell = new(cameraLocal.x, cameraLocal.z);
                    var nearest = priorityCells.OrderBy(p => ((Vector2)p + Vector2.one * .5f - cameraCell).sqrMagnitude)
                        .Take(limit).ToHashSet();
                    var drawn = effects.Billboards.Where(p => p.IsSmoke && p.Height > 120f).ToArray();
                    check(drawn.Length == limit && nearest.SetEquals(drawn.Select(p => p.Cell)),
                        $"{zoom}셀에서 같은 세기 21곳 중 가까운 개별 연기 {drawn.Length}/{limit}개");
                }
                for (int i = 0; i < priorityCells.Length; i++)
                    cells[priorityCells[i].y * grid.Width + priorityCells[i].x] = originalRow[i];
                grid.ResetForNextFire();
                int large = FireAppearanceFixture.PlaceFire(grid, config);
                check(large > 500, $"비교용 대형 화재 {large:N0}셀");
                var snapshot = SnapshotFireCells();
                var fireFront = focus + new Vector2Int(11, 3);
                foreach (int zoom in new[] { 6, 24, 48 })
                {
                    yield return WarmSurveyView(fireFront, zoom, 0, end);
                    gridRenderer.FireAppearanceEnabled = false;
                    yield return end;
                    CaptureGarageCheck($"fire-{zoom:D3}-before.png");
                    gridRenderer.FireAppearanceEnabled = true;
                    for (int i = 0; i < 3; i++) yield return end;
                    CaptureGarageCheck($"fire-{zoom:D3}-after.png");
                }
                foreach (int zoom in new[] { 48, Mathf.RoundToInt(config.ZoomMaxCellsVisible) })
                {
                    yield return WarmSurveyView(focus, zoom, 0, end);
                    int visible = effects.Billboards.Count(p => p.IsSmoke && p.Height > 120f);
                    int limit = zoom <= 64 ? 10 : 6;
                    check(visible > 0 && visible <= limit, $"{zoom}셀 확대에서 개별 검은 연기 {visible}/{limit}개");
                    CaptureGarageCheck($"smoke-column-{zoom:D3}.png");
                }
                check(snapshot.SequenceEqual(SnapshotFireCells()), "불꽃·연기 표시를 교대해도 40,000셀의 상태가 동일");

                // Keep the smoke sources in the viewport independently of the large-fire draw budget.
                grid.ResetForNextFire();
                FireAppearanceFixture.PlaceFire(grid, config, gradeSamples: true);
                yield return WarmSurveyView(focus, 12, 0, end);
                var truck = unitManager.Trucks[0];
                bool smokeOverlap = false;
                // Cover a full puff lifetime (2.4–3.1s), at quarter-second sample times.
                double firstSample = Math.Ceiling(Time.unscaledTimeAsDouble * 4d) / 4d;
                for (int i = 0; i <= 13 && !smokeOverlap; i++)
                {
                    while (Time.unscaledTimeAsDouble < firstSample + i * .25d) yield return end;
                    if (!TryPlaceReadabilityTruckBehindSmoke(truck)) continue;
                    yield return end; // Test and capture the actual rendered frame after placement.
                    smokeOverlap = TruckOverlapsRenderedSmoke(truck);
                }
                check(smokeOverlap, "실제 차체 중심과 충분히 진한 연기 픽셀이 겹치는 검사 장면 준비");
                if (smokeOverlap)
                {
                    check(gridRenderer.OccludersOf(truck).HasFlag(FireGridRenderer.UnitOcclusion.RaisedEffects) &&
                        gridRenderer.DrawnUnitOutlines > 0, "실제 그리는 연기 뒤 차량에 윤곽선 제출");
                    CaptureGarageCheck("truck-behind-smoke.png");
                }

                grid.ResetForNextFire();
                int stress = FireAppearanceFixture.PlaceFire(grid, config, fullMap: true);
                check(stress > grid.Width * grid.Height / 2, $"지도 최대 연소 표시 표본 {stress:N0}/{grid.Width * grid.Height:N0}셀");
                gridRenderer.UnitReadabilityEnabled = false;
                yield return MeasureFireAppearanceFrames(focus, stress, check, end);

                gridRenderer.FireAppearanceEnabled = true;
                gridRenderer.UnitReadabilityEnabled = true;
                var fuelHeights = new List<float>(3);
                foreach ((string name, FuelType fuel) in new[]
                {
                    ("grass", config.FuelBands.Select(band => band.fuel).First(f => f.name == "Fuel_Grassland")),
                    ("shrub", config.FuelBands.Select(band => band.fuel).First(f => f.name == "Fuel_Shrub")),
                    ("forest", config.ForestFuel),
                })
                {
                    grid.ResetForNextFire();
                    gridRenderer.ResetFireVisualTransitions();
                    var cell = Enumerable.Range(0, cells.Length)
                        .Where(i => cells[i].fuel == fuel && FireGrid.IsCellFlammable(cells[i]) && !cells[i].isWater)
                        .Select(i => new Vector2Int(i % grid.Width, i / grid.Width))
                        .OrderBy(point => (point - focus).sqrMagnitude)
                        .First();
                    grid.TryIgnite(cell.x, cell.y);
                    int index = cell.y * grid.Width + cell.x;
                    cells[index].state = CellState.Burning;
                    cells[index].burnTimer = fuel.BurnSeconds;
                    cells[index].peakIntensity = config.GradeThresholdHigh / config.BurnOutputFraction(0f);
                    yield return new WaitForSecondsRealtime(FireGridRenderer.FlameRiseSeconds);
                    foreach (int zoom in new[] { 6, 24, 48 })
                    {
                        yield return WarmSurveyView(cell, zoom, 0, end);
                        var flame = effects.Billboards.Where(p => p.Cell == cell && !p.IsSmoke && !p.IsSpark).ToArray();
                        check(flame.Length == 1, $"{name} {zoom}셀 입체 불기둥 {flame.Length}개");
                        if (name == "grass" && zoom == 6 && flame.Length == 1)
                        {
                            check(OffsetInsideCell(flame[0].Source, cell), "초지 불기둥이 자기 칸 내부에서 결정적으로 격자 중심을 벗어남");
                        }
                        if (name == "grass" && zoom == 6 && flame.Length == 1)
                        {
                            Texture2D frame = ScreenCapture.CaptureScreenshotAsTexture();
                            Vector3 center = viewCamera.WorldToScreenPoint(flame[0].Center);
                            int litPixels = 0;
                            int cx = Mathf.RoundToInt(center.x), cy = Mathf.RoundToInt(center.y);
                            for (int y = Mathf.Max(0, cy - 28); y <= Mathf.Min(frame.height - 1, cy + 28); y++)
                            for (int x = Mathf.Max(0, cx - 36); x <= Mathf.Min(frame.width - 1, cx + 36); x++)
                            {
                                Color32 pixel = frame.GetPixel(x, y);
                                if (pixel.r > 208 && pixel.g > 105 && pixel.r > pixel.g * 1.16f && pixel.g > pixel.b * 1.45f)
                                    litPixels++;
                            }
                            Destroy(frame);
                            check(litPixels >= 8, $"Windows 프레임에 실제 발광 불꽃 픽셀 {litPixels}개");
                        }
                        if (name is "grass" or "forest")
                        {
                            yield return WarmSurveyView(cell, zoom, 90, end);
                            CaptureGarageCheck($"{name}-fire-{zoom:D3}-yaw090.png");
                            yield return WarmSurveyView(cell, zoom, 0, end);
                        }
                        if (zoom == 6)
                            fuelHeights.Add(flame.Select(p => p.Height).DefaultIfEmpty().Max());
                        CaptureGarageCheck($"{name}-fire-{zoom:D3}.png");
                    }
                    if (name == "grass")
                    {
                        yield return WarmSurveyView(cell, 6, 0, end);
                        Vector2Int approach = cell + Vector2Int.left;
                        truck.TeleportForTest((Vector2)approach + Vector2.one * .5f);
                        truck.OrderMove(approach, Array.Empty<Vector2Int>(), 0f);
                        grid.Tick(config.TickInterval);
                        yield return end;
                        CaptureGarageCheck("truck-spray-before.png");
                        bool sprayed = false;
                        for (int step = 0; step < 8 && !sprayed; step++)
                        {
                            truck.Tick(config.TickInterval, grid, config);
                            sprayed = truck.SprayedThisTick && grid.GetCell(cell.x, cell.y).suppression > 0f;
                        }
                        for (int frame = 0; frame < 3; frame++) yield return end;
                        check(sprayed, "실제 소방차 살수로 관측 셀에 물이 닿음");
                        CaptureGarageCheck("truck-spray-after.png");
                    }
                }
                check(fuelHeights.Count == 3 && fuelHeights[0] < fuelHeights[1] && fuelHeights[1] < fuelHeights[2],
                    $"같은 강도에서 초지·관목·숲 불기둥 높이 {string.Join(" / ", fuelHeights.Select(h => h.ToString("F2")))}m");

                Vector2 MeanSmokeTravel()
                {
                    Vector2 sum = Vector2.zero;
                    int particles = 0;
                    foreach (var p in effects.Billboards)
                    {
                        if (!p.IsSmoke || p.Grade < FireIntensityGrade.High) continue;
                        sum += new Vector2(p.Center.x - p.Source.x, p.Center.z - p.Source.z);
                        particles++;
                    }
                    return particles > 0 ? sum / particles : Vector2.zero;
                }

            }
            finally
            {
                gridRenderer.UnitReadabilityEnabled = true;
                gridRenderer.FireAppearanceEnabled = true;
                gridRenderer.SetTerrainColorBlending(true);
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldBackground;
                QualitySettings.vSyncCount = oldVsync;
                Application.targetFrameRate = oldTarget;
            }
        }

        private IEnumerator VerifyConnectedFireRegion(Vector2Int origin, Action<bool, string> check, WaitForEndOfFrame end)
        {
            const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            FireEffects effects = gridRenderer.RenderedFire;
            object region = typeof(FireEffects).GetProperty("Region", instance)?.GetValue(effects);
            var contains = region?.GetType().GetMethod("Contains", instance);
            var heightAt = region?.GetType().GetMethod("HeightAt", instance);
            var angles = region?.GetType().GetProperty("AngledEdges", instance);
            var inside = region?.GetType().GetProperty("BedPatches", instance);
            bool Contains(Vector2 p) => (bool?)contains?.Invoke(region, new object[] { p }) ?? false;
            float HeightAt(Vector2 p) => (float?)heightAt?.Invoke(region, new object[] { p }) ?? 0f;

            var cells = (Cell[])typeof(FireGrid).GetField("cells", instance).GetValue(grid);
            FuelType grass = config.FuelBands.Select(band => band.fuel).First(f => f.name == "Fuel_Grassland");
            var points = new[] { origin, origin + Vector2Int.right, origin + new Vector2Int(2, -1),
                origin + Vector2Int.up, origin + Vector2Int.one };
            var indexes = points.Select(p => p.y * grid.Width + p.x).ToArray();
            var original = indexes.Select(index => cells[index]).ToArray();
            Vector2 first = (Vector2)origin + Vector2.one * .5f;
            Vector2 bridge = (Vector2)origin + new Vector2(2f, 0f);
            Vector2 added = (Vector2)points[2] + Vector2.one * .5f;
            void Light(int index, float factor)
            {
                int slot = indexes[index];
                Cell cell = original[index];
                cell.fuel = grass;
                cell.state = CellState.Burning;
                cell.burnTimer = grass.BurnSeconds;
                cell.peakIntensity = config.GradeThresholdHigh * factor / config.BurnOutputFraction(0f);
                cells[slot] = cell;
            }

            for (int i = 0; i < points.Length; i++)
                if (i != 2) Light(i, i == 1 ? 2f : .5f);
            yield return WarmSurveyView(origin, 6, 0, end);
            yield return new WaitForSecondsRealtime(FireGridRenderer.FlameRiseSeconds);
            yield return end;
            float left = HeightAt(first), middle = HeightAt(first + Vector2.right * .5f);
            float right = HeightAt(first + Vector2.right);
            check(left > 0f && left < middle && middle < right && Mathf.Abs(middle - (left + right) * .5f) < .03f,
                $"연결 화염 영역 높이 연속 보간 {left:F2} → {middle:F2} → {right:F2}m");
            bool before = Contains(added);
            Light(2, 1f);
            yield return WarmSurveyView(origin, 6, 0, end);
            yield return new WaitForSecondsRealtime(FireGridRenderer.FlameRiseSeconds);
            yield return end;
            int angledEdges = (int?)angles?.GetValue(region) ?? 0;
            int innerStrips = (int?)inside?.GetValue(region) ?? 0;
            bool joined = Contains(bridge) && Contains(added) && Contains(first);
            check(joined && angledEdges > 0 && innerStrips > 0,
                $"8이웃 연결 화염 영역, 대각 경계 {angledEdges}개, 안쪽 불길 {innerStrips}개");
            cells[indexes[2]] = original[2];
            yield return WarmSurveyView(origin, 6, 0, end);
            check(!before && joined && !Contains(added) && Contains(first),
                "연결 화염 영역이 번질 때 커지고 꺼진 자리에서 줄어듦");
            for (int i = 0; i < indexes.Length; i++) cells[indexes[i]] = original[i];
            grid.ResetForNextFire();
            gridRenderer.ResetFireVisualTransitions();
        }

        private bool OffsetInsideCell(Vector3 world, Vector2Int cell)
        {
            Vector3 local = gridRenderer.transform.InverseTransformPoint(world) / config.CellSizeMeters;
            Vector2 offset = new(local.x - cell.x - .5f, local.z - cell.y - .5f);
            return offset.sqrMagnitude > .0004f && Mathf.Abs(offset.x) < .49f && Mathf.Abs(offset.y) < .49f;
        }

        private static bool VerifyFlameSilhouette(Mesh shape, Action<bool, string> check)
        {
            Vector3[] positions = shape.vertices;
            bool valid = positions.Length >= 40 && shape.bounds.size.z > .65f && shape.bounds.size.y > .9f;
            foreach (int pitch in new[] { 40, 75, 80 })
            {
                float small = float.PositiveInfinity, large = 0f;
                foreach (int yaw in new[] { 0, 90, 180, 270 })
                {
                    var rotation = Quaternion.Inverse(Quaternion.Euler(pitch, yaw, 0));
                    Vector3 forward = Quaternion.Euler(pitch, yaw, 0) * Vector3.forward;
                    float min = float.PositiveInfinity, max = float.NegativeInfinity;
                    foreach (Vector3 vertex in positions)
                    {
                        Vector3 view = rotation * (vertex - Vector3.up * .5f + forward * 6f);
                        float pixel = view.x / view.z;
                        min = Mathf.Min(min, pixel);
                        max = Mathf.Max(max, pixel);
                    }
                    small = Mathf.Min(small, max - min);
                    large = Mathf.Max(large, max - min);
                }
                float variation = (large - small) / large;
                bool steady = small > .1f && variation < .18f;
                check(steady, $"{pitch}도에서 방위 네 방향의 투영 불꽃 폭 변화 {variation:P1} (상한 18%)");
                valid &= steady;
            }
            return valid;
        }

        private float ProjectedFireHeight(IEnumerable<FireEffects.Billboard> particles)
        {
            float highest = 0f;
            foreach (var p in particles)
            {
                // The luminous middle 60% of the quad excludes the transparent tip and base.
                Vector3 upper = viewCamera.WorldToScreenPoint(p.Center + p.Up * (p.Height * .30f));
                Vector3 lower = viewCamera.WorldToScreenPoint(p.Center - p.Up * (p.Height * .30f));
                highest = Mathf.Max(highest, upper.y - lower.y);
            }
            return highest;
        }

        private bool TryPlaceReadabilityTruckBehindSmoke(Units.FireTruck truck)
        {
            var smoke = gridRenderer.RenderedFire.Billboards.Where(p => p.IsSmoke).OrderByDescending(p => p.Alpha).ToArray();
            foreach (var plume in smoke)
            {
                Vector3 lowest = plume.Center - plume.Up * (plume.Height * .38f);
                Vector3 pixel = viewCamera.WorldToScreenPoint(plume.Height > 100f ? lowest : plume.Center);
                if (!viewCamera.pixelRect.Contains((Vector2)pixel) || pixel.z < viewCamera.nearClipPlane) continue;
                Ray throughSmoke = viewCamera.ScreenPointToRay(pixel);
                if (!gridRenderer.TryRayToGridPoint(throughSmoke, out Vector2 target)) continue;
                truck.TeleportForTest(target);
                gridRenderer.Refresh();
                if (!gridRenderer.TryBodyWorldCenter(truck, out Vector3 body)) continue;
                // Translate the ray by the measured model offset (height and lane position).
                Vector3 offset = body - CameraProbeGround(target);
                var groundRay = new Ray(throughSmoke.origin - offset, throughSmoke.direction);
                if (!gridRenderer.TryRayToGridPoint(groundRay, out Vector2 corrected)) continue;
                truck.TeleportForTest(corrected);
                gridRenderer.Refresh();
                if (TruckOverlapsRenderedSmoke(truck)) return true;
            }
            return false;
        }

        private bool TruckOverlapsRenderedSmoke(Units.FireTruck truck)
        {
            if (!gridRenderer.TryBodyWorldCenter(truck, out Vector3 body)) return false;
            Vector3 screen = viewCamera.WorldToScreenPoint(body);
            if (screen.z < viewCamera.nearClipPlane || !viewCamera.pixelRect.Contains((Vector2)screen)) return false;
            Ray ray = viewCamera.ScreenPointToRay(screen);
            float distance = Vector3.Dot(body - ray.origin, ray.direction) - .05f;
            return gridRenderer.RenderedFire.Occludes(ray, distance, smoke: true);
        }

        private Cell[] SnapshotFireCells()
        {
            var cells = new Cell[grid.Width * grid.Height];
            for (int y = 0; y < grid.Height; y++)
            for (int x = 0; x < grid.Width; x++)
                cells[y * grid.Width + x] = grid.GetCell(x, y);
            return cells;
        }

        private IEnumerator MeasureFireAppearanceFrames(Vector2Int focus, int burning, Action<bool, string> check,
            WaitForEndOfFrame end)
        {
            const int samplesPerBlock = 64;
            var rows = new List<string> { "zoom,burning,enabled,frame_ms,flames,smoke" };
            (int cells, int flames, int smoke)[] views = { (6, 144, 32), (24, 100, 32), (48, 40, 32),
                (96, 0, 6), (Mathf.RoundToInt(config.ZoomMaxCellsVisible), 0, 6) };
            foreach (var view in views)
            {
                int zoom = view.cells;
                yield return WarmSurveyView(focus, zoom, 0, end);
                var off = new List<double>(samplesPerBlock * 2);
                var on = new List<double>(samplesPerBlock * 2);
                int mostFlames = 0, mostSmoke = 0;
                for (int block = 0; block < 4; block++)
                {
                    bool enabled = block is 1 or 2;
                    gridRenderer.FireAppearanceEnabled = enabled;
                    gridRenderer.SetTerrainColorBlending(enabled);
                    for (int i = 0; i < 20; i++) yield return end;
                    var timer = Stopwatch.StartNew();
                    for (int i = 0; i < samplesPerBlock; i++)
                    {
                        yield return end;
                        double ms = timer.Elapsed.TotalMilliseconds;
                        timer.Restart();
                        int flames = gridRenderer.RenderedFire.FlameCount, smoke = gridRenderer.RenderedFire.SmokeCount;
                        (enabled ? on : off).Add(ms);
                        mostFlames = Mathf.Max(mostFlames, flames);
                        mostSmoke = Mathf.Max(mostSmoke, smoke);
                        rows.Add(FormattableString.Invariant($"{zoom},{burning},{(enabled ? 1 : 0)},{ms:F4},{flames},{smoke}"));
                    }
                }
                off.Sort();
                on.Sort();
                double delta = Median(on) - Median(off);
                check(mostFlames <= view.flames && mostSmoke <= view.smoke && (view.smoke == 0 || mostSmoke > 0) &&
                    (view.flames == 0 || mostFlames > 0),
                    $"{zoom}셀 불꽃 최대 {mostFlames}, 연기 최대 {mostSmoke}, 거리별 상한");
                check(delta <= 3.5, FormattableString.Invariant($"{zoom}셀 끔/켬 중앙 {Median(off):F3}/{Median(on):F3}ms, 차이 {delta:F3}ms, 최악 {off[^1]:F3}/{on[^1]:F3}ms"));
            }
            gridRenderer.SetTerrainColorBlending(true);
            File.WriteAllLines(Path.Combine(SaveService.Directory, "fire-appearance-frames.csv"), rows);

            static double Median(List<double> data) => (data[data.Count / 2 - 1] + data[data.Count / 2]) * .5;
        }
    }
}
