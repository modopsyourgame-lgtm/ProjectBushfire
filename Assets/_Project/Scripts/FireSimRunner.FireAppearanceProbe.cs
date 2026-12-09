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

                int grades = FireAppearanceFixture.PlaceFire(grid, config, gradeSamples: true);
                yield return WarmSurveyView(focus, 6, 0, end);
                var effects = gridRenderer.RenderedFire;
                var order = new[] { FireIntensityGrade.Low, FireIntensityGrade.Moderate, FireIntensityGrade.High, FireIntensityGrade.Extreme };
                int count = 0;
                float maxHeight = 0f;
                bool monotonic = true, paletteMatches = true;
                foreach (FireIntensityGrade grade in order)
                {
                    var stats = effects.FlameStats(grade);
                    monotonic &= stats.Count > count && stats.MaxHeight > maxHeight;
                    count = stats.Count;
                    maxHeight = stats.MaxHeight;
                    Color32 expected = gridRenderer.Palette.GradeColor(grade);
                    paletteMatches &= effects.Billboards.Any(p => !p.IsSmoke && p.Grade == grade) &&
                        effects.Billboards.All(p => p.IsSmoke || p.Grade != grade || p.Tint.Equals(expected));
                    check(stats.Count > 0, $"{FireIntensityNames.Of(grade)} 불꽃 {stats.Count}개, 최대 높이 {stats.MaxHeight:F2}m");
                }
                check(grades >= 4 && monotonic && paletteMatches,
                    "네 불 등급의 입자 수·높이가 순서대로 늘고 기존 네 팔레트 색을 그대로 사용");

                var firstFlames = effects.Billboards.Where(p => !p.IsSmoke).ToDictionary(p => p.Seed, p => p.Center);
                double sampleAt = Time.realtimeSinceStartupAsDouble + .23;
                while (Time.realtimeSinceStartupAsDouble < sampleAt) yield return end;
                check(effects.Billboards.Any(p => !p.IsSmoke && firstFlames.TryGetValue(p.Seed, out Vector3 previous) &&
                    (p.Center - previous).sqrMagnitude > .0001f) &&
                    Mathf.Abs(FireGridRenderer.GroundFireLightAt(.1f, 0f) - FireGridRenderer.GroundFireLightAt(.3f, 0f)) > .003f,
                    "불꽃의 위치와 불 셀의 밝기가 서로 다른 시각에 바뀜");

                bool smokeGrades = effects.FlameStats(FireIntensityGrade.High).Count > 0 && effects.SmokeCount > 0 &&
                    effects.Billboards.All(p => !p.IsSmoke || p.Grade is FireIntensityGrade.High or FireIntensityGrade.Extreme);
                Vector2 wind = config.WindDirection;
                Vector2 smokeTravel = MeanSmokeTravel();
                float angle = config.WindDirectionDegrees;
                SetPrivate(config, "windDirectionDegrees", Mathf.Repeat(angle + 180f, 360f));
                yield return end;
                Vector2 reverseTravel = MeanSmokeTravel();
                SetPrivate(config, "windDirectionDegrees", angle);
                check(smokeGrades && Vector2.Dot(smokeTravel, wind) > .1f && Vector2.Dot(reverseTravel, wind) < -.1f,
                    $"높음·극한 연기만 사용하고 풍향 반전 시 흐름 반전 ({smokeTravel} → {reverseTravel})");
                CaptureGarageCheck("four-fire-grades.png");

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

                Vector2 MeanSmokeTravel()
                {
                    Vector2 sum = Vector2.zero;
                    int particles = 0;
                    foreach (var p in effects.Billboards)
                    {
                        if (!p.IsSmoke) continue;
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
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldBackground;
                QualitySettings.vSyncCount = oldVsync;
                Application.targetFrameRate = oldTarget;
            }
        }

        private bool TryPlaceReadabilityTruckBehindSmoke(Units.FireTruck truck)
        {
            var smoke = gridRenderer.RenderedFire.Billboards.Where(p => p.IsSmoke).OrderByDescending(p => p.Alpha).ToArray();
            foreach (var plume in smoke)
            {
                Vector3 pixel = viewCamera.WorldToScreenPoint(plume.Center);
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
            (int cells, int flames, int smoke)[] views = { (6, 144, 24), (24, 100, 18), (48, 52, 12),
                (Mathf.RoundToInt(config.ZoomMaxCellsVisible), 0, 10) };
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
                check(mostFlames <= view.flames && mostSmoke <= view.smoke && mostSmoke > 0 &&
                    (view.flames == 0 || mostFlames > 0),
                    $"{zoom}셀 불꽃 최대 {mostFlames}, 연기 최대 {mostSmoke}, 거리별 상한");
                check(delta <= 2.0, FormattableString.Invariant($"{zoom}셀 끔/켬 중앙 {Median(off):F3}/{Median(on):F3}ms, 차이 {delta:F3}ms, 최악 {off[^1]:F3}/{on[^1]:F3}ms"));
            }
            File.WriteAllLines(Path.Combine(SaveService.Directory, "fire-appearance-frames.csv"), rows);

            static double Median(List<double> data) => (data[data.Count / 2 - 1] + data[data.Count / 2]) * .5;
        }
    }
}
