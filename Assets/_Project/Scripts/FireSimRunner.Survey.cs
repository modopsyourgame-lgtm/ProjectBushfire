using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bushfire.Game;
using Bushfire.Sim;
using UnityEngine;
using UnityEngine.InputSystem;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const int SurveySamples = 32;

        private IEnumerator VerifyWargameSurvey(Action<bool, string> check)
        {
            StartNewGame();
            string[] arguments = Environment.GetCommandLineArgs();
            int distanceOption = Array.IndexOf(arguments, "-survey-tree-start");
            bool fireVisualSurvey = distanceOption >= 0;
            if (fireVisualSurvey)
            {
                if (distanceOption + 1 >= arguments.Length ||
                    !int.TryParse(arguments[distanceOption + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int distance) ||
                    distance is not (0 or 12 or 24 or 36 or 48 or 60))
                {
                    check(false, "숲 검사 거리는 12·24·36·48·60셀 또는 애셋 기본값(0)");
                    yield break;
                }
                if (distance != 0) SetPrivate(config, "treeThinStartCells", (float)distance);
            }
            HoldMission();
            profile.Earn(100000);
            bool crews = session.TryBuyTruckForStation(0, out string reason) &&
                profile.TryBuy(UpgradeKind.ExtraCrew, out reason) &&
                profile.TryBuy(UpgradeKind.ExtraCrew, out reason);
            check(crews, $"현장 세 쌍과 본부 보관차를 위한 편성 구매 ({reason})");
            if (!crews) yield break;
            RebuildForNewFire();
            HoldMission();
            paused = true;
            toastUntil = 0f;

            (string name, Vector2Int cell)[] sites = FindSurveySites();
            check(sites.Length == 3, "고정 지도에 서로 떨어진 평지·능선·숲 표본");
            if (sites.Length != 3) yield break;
            Vector2Int[] flameOffsets = { Vector2Int.zero, Vector2Int.left, Vector2Int.right, Vector2Int.up, Vector2Int.down };
            var initialTruck = new Vector2[sites.Length];
            var initialSquad = new Vector2[sites.Length];
            for (int i = 0; i < sites.Length; i++)
            {
                Vector2Int at = sites[i].cell;
                foreach (Vector2Int delta in flameOffsets)
                    if (!grid.TryIgnite(at.x + delta.x, at.y + delta.y))
                    {
                        check(false, $"{sites[i].name} 실제 착화 실패 {at + delta}");
                        yield break;
                    }
                Vector2 center = (Vector2)at + Vector2.one * .5f;
                var truck = unitManager.Trucks[i];
                var squad = unitManager.Crews[i];
                initialTruck[i] = center + new Vector2(-.9f, -.8f);
                initialSquad[i] = center + new Vector2(.9f, .8f);
                truck.TeleportForTest(initialTruck[i]);
                truck.OrderMove(at + Vector2Int.left * 4, new[] { at + Vector2Int.left * 4 }, 0f);
                squad.Position = initialSquad[i];
                squad.OrderMove(at + Vector2Int.right * 4);
            }
            if (fireVisualSurvey)
            {
                // Keep the old locations and units. Give each site actual burning cells from
                // more than one grade, including the two that render smoke.
                grid.Tick(config.TickInterval);
                foreach (var site in sites)
                for (int i = 0; i < flameOffsets.Length; i++)
                {
                    Vector2Int at = site.cell + flameOffsets[i];
                    float strength = i % 2 == 0 ? config.GradeThresholdExtreme * 1.2f :
                        (config.GradeThresholdHigh + config.GradeThresholdExtreme) * .5f;
                    grid.SetPeakIntensityForTest(at.x, at.y, strength / config.BurnOutputFraction(0f));
                }
            }
            // OrderMove는 명령을 놓고 정상 유닛 틱이 이동과 Activity를 갱신한다. 그 첫 틱 이후의 고정 스냅샷을 잰다.
            unitManager.Tick(config.TickInterval, grid);
            gridRenderer.Refresh();
            for (int i = 0; i < sites.Length; i++)
            {
                var truck = unitManager.Trucks[i];
                var squad = unitManager.Crews[i];
                bool truckModel = gridRenderer.TryBodyWorldCenter(truck, out _);
                bool squadModel = gridRenderer.TryBodyWorldCenter(squad, out _);
                bool valid = !truck.IsStored && truck.HasOrderTarget && truck.Activity == Units.TruckActivity.Moving &&
                    squad.HasOrderTarget && !squad.IsAboard && truck.Position != initialTruck[i] &&
                    squad.Position != initialSquad[i] && truckModel && squadModel;
                check(valid, $"{sites[i].name} {sites[i].cell} 착화 5셀, 차량 {truck.Activity} {initialTruck[i]}→{truck.Position} " +
                    $"보관={truck.IsStored} 모델={truckModel}, 대원 {initialSquad[i]}→{squad.Position} 명령={squad.HasOrderTarget} 모델={squadModel}");
                if (!valid) yield break;
            }
            var parked = unitManager.Trucks[3];
            bool excludesStored = parked.IsStored && !gridRenderer.TryBodyWorldCenter(parked, out _) && !TryUnitIconRect(parked, out _);
            check(excludesStored, $"본부 보관차 {parked.Name}은 몸통·아이콘·가림 표본에서 빠짐");
            if (!excludesStored) yield break;

            int oldVsync = QualitySettings.vSyncCount;
            int oldTarget = Application.targetFrameRate;
            var oldBackground = InputSystem.settings.backgroundBehavior;
            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var end = new WaitForEndOfFrame();
            try
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
                float timeout = Time.realtimeSinceStartup + 12f;
                while ((Screen.width != 1920 || Screen.height != 1080) && Time.realtimeSinceStartup < timeout)
                    yield return null;
                bool environment = Screen.width == 1920 && Screen.height == 1080 &&
                    Screen.fullScreenMode == FullScreenMode.Windowed && QualitySettings.vSyncCount == 0 && Application.targetFrameRate == -1;
                check(environment, $"Windows 플레이어 {Screen.width}×{Screen.height}·{Screen.fullScreenMode}·수직 동기화 {QualitySettings.vSyncCount}·FPS 제한 {Application.targetFrameRate}");
                if (!environment) yield break;
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                string output = SaveService.Directory;
                Directory.CreateDirectory(output);
                SaveSurveyMetadata(output, sites);
                int[] zooms = { 6, 12, 24, 48, 96, Mathf.RoundToInt(config.ZoomMaxCellsVisible) };
                int[] yaws = { 0, 90, 180, 270 };
                int rows = 0;
                int renderedSmoke = 0, renderedFlames = 0;
                double worstFrameMs = 0d;
                string summaryFile = Path.Combine(output, "survey.csv"), framesFile = Path.Combine(output, "survey-frames.csv");
                using (var summary = new StreamWriter(summaryFile, false, new UTF8Encoding(false)))
                using (var frames = new StreamWriter(framesFile, false, new UTF8Encoding(false)))
                {
                    summary.WriteLine("site,x,z,cells,yaw,exaggeration,samples,frame_p50_ms,frame_worst_ms,trees_min,trees_max,fire_total,fire_terrain,fire_trees,fire_both,unit_total,unit_terrain,unit_trees,unit_both,unit_icons");
                    frames.WriteLine("site,cells,yaw,exaggeration,frame,ms,trees");
                    var times = new double[SurveySamples];
                    var trees = new int[SurveySamples];
                    foreach (float exaggeration in new[] { .4f, .8f })
                    {
                        ApplySurveyHeight(exaggeration);
                        foreach (int zoom in zooms)
                            foreach (var site in sites)
                                foreach (int yaw in yaws)
                                {
                                    yield return WarmSurveyView(site.cell, zoom, yaw, end);
                                    long previous = Stopwatch.GetTimestamp();
                                    for (int i = 0; i < SurveySamples; i++)
                                    {
                                        yield return end;
                                        long now = Stopwatch.GetTimestamp();
                                        times[i] = (now - previous) * (1000d / Stopwatch.Frequency);
                                        previous = now;
                                        trees[i] = gridRenderer.Trees.DrawnTrees;
                                    }
                                    // 가림·문자열 변환·디스크 쓰기는 마지막 타임스탬프를 찍은 다음 수행한다.
                                    MeasureSurveyOcclusion(out int fireTotal, out int fireTerrain, out int fireTrees,
                                        out int fireBoth, out int unitTotal, out int unitTerrain, out int unitTrees,
                                        out int unitBoth, out int unitIcons);
                                    int minTrees = int.MaxValue, maxTrees = 0;
                                    for (int i = 0; i < SurveySamples; i++)
                                    {
                                        frames.WriteLine(FormattableString.Invariant(
                                            $"{site.name},{zoom},{yaw},{exaggeration:F1},{i + 1},{times[i]:F5},{trees[i]}"));
                                        minTrees = Mathf.Min(minTrees, trees[i]);
                                        maxTrees = Mathf.Max(maxTrees, trees[i]);
                                    }
                                    Array.Sort(times);
                                    renderedSmoke += gridRenderer.RenderedFire.SmokeCount;
                                    renderedFlames += gridRenderer.RenderedFire.FlameCount;
                                    worstFrameMs = Math.Max(worstFrameMs, times[SurveySamples - 1]);
                                    double median = (times[SurveySamples / 2 - 1] + times[SurveySamples / 2]) * .5;
                                    summary.WriteLine(FormattableString.Invariant(
                                        $"{site.name},{site.cell.x},{site.cell.y},{zoom},{yaw},{exaggeration:F1},{SurveySamples},{median:F5},{times[SurveySamples - 1]:F5},{minTrees},{maxTrees},{fireTotal},{fireTerrain},{fireTrees},{fireBoth},{unitTotal},{unitTerrain},{unitTrees},{unitBoth},{unitIcons}"));
                                    summary.Flush();
                                    frames.Flush();
                                    if (fireTotal <= 0 || unitTotal <= 0)
                                    {
                                        check(false, $"가림 분모 부족 {site.name} {zoom}셀 {yaw}° {exaggeration:F1}배: 불 {fireTotal} · 유닛 {unitTotal}");
                                        yield break;
                                    }
                                    rows++;
                                }
                    }
                }
                check(rows == 144, $"시점 측정 {rows}행, 실제 프레임 {rows * SurveySamples}개");
                if (fireVisualSurvey)
                {
                    check(renderedFlames > 0 && renderedSmoke > 0 && gridRenderer.UnitReadabilityEnabled,
                        $"실제 불꽃·연기 제출 누계 {renderedFlames}/{renderedSmoke}, 가림 켬");
                    check(worstFrameMs <= 16.7, FormattableString.Invariant(
                        $"솎기 {config.TreeThinStartCells:F0}셀의 모든 표본 최악 {worstFrameMs:F3}ms (상한 16.7ms)"));
                    ApplySurveyHeight(.4f);
                    yield return WarmSurveyView(sites[2].cell, 48, 0, end);
                    var upperTrees = new HashSet<(Vector2Int, int)>();
                    gridRenderer.Trees.VisitDrawnTreeParts((cell, index, bounds, matrix) =>
                    {
                        Vector3 viewport = viewCamera.WorldToViewportPoint(matrix.MultiplyPoint3x4(bounds.center));
                        if (viewport.z > 0f && viewport.x >= 0f && viewport.x <= 1f &&
                            viewport.y >= .5f && viewport.y <= 1f) upperTrees.Add((cell, index));
                    });
                    File.WriteAllText(Path.Combine(output, "forest-upper-density.txt"),
                        FormattableString.Invariant($"thinCells={config.TreeThinStartCells:F0},upperTrees={upperTrees.Count},allSubmittedTrees={gridRenderer.Trees.DrawnTrees}"));
                    CaptureGarageCheck("forest-upper-48.png");
                }

                if (Array.IndexOf(Environment.GetCommandLineArgs(), "-survey-no-captures") < 0)
                {
                    Directory.CreateDirectory(Path.Combine(output, "captures"));
                    int shots = 0;
                    foreach (float exaggeration in new[] { .1f, .4f, .8f })
                    {
                        ApplySurveyHeight(exaggeration);
                        foreach (int zoom in new[] { 6, 24, 48, zooms[zooms.Length - 1] })
                            foreach (int yaw in new[] { 0, 90 })
                            {
                                yield return WarmSurveyView(sites[1].cell, zoom, yaw, end);
                                string name = $"ridge-z{zoom:D3}-y{yaw:D3}-h{Mathf.RoundToInt(exaggeration * 10f):D2}.png";
                                CaptureGarageCheck(Path.Combine("captures", name));
                                shots++;
                            }
                    }
                    check(shots == 24, $"같은 능선 {sites[1].cell}의 원본 PNG {shots}장");
                }
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldBackground;
                QualitySettings.vSyncCount = oldVsync;
                Application.targetFrameRate = oldTarget;
            }
        }

        private IEnumerator WarmSurveyView(Vector2Int cell, int zoom, int yaw, WaitForEndOfFrame end)
        {
            bool shown = gridRenderer.Trees.ShownByZoom;
            SetCameraProbeView((Vector2)cell + Vector2.one * .5f, zoom, yaw);
            yield return end;
            // TreeScatter의 페이드 계수는 1.6/s. 표시 상태가 바뀐 경우 4초 후 잔차가 0.002 아래다.
            double warm = shown == gridRenderer.Trees.ShownByZoom ? .4d : 4d;
            double until = Time.realtimeSinceStartupAsDouble + warm;
            int frames = 0;
            do { yield return end; frames++; }
            while (frames < 20 || Time.realtimeSinceStartupAsDouble < until);
        }

        private void ApplySurveyHeight(float target)
        {
            for (int i = 0; i < 3 && !Mathf.Approximately(config.TerrainExaggeration, target); i++)
                config.StepTerrainExaggeration(1);
            gridRenderer.RefreshExaggerationIfChanged();
            ApplyCamera();
        }

        private (string name, Vector2Int cell)[] FindSurveySites()
        {
            var found = new List<(string name, Vector2Int cell)>();
            foreach (string name in new[] { "flat", "ridge", "forest" })
            {
                Vector2Int chosen = default;
                float best = float.NegativeInfinity;
                for (int z = 25; z < grid.Height - 24; z += 2)
                    for (int x = 25; x < grid.Width - 24; x += 2)
                    {
                        var at = new Vector2Int(x, z);
                        if ((at - unitManager.Station.Cell).sqrMagnitude < 24 * 24 ||
                            found.Exists(site => (at - site.cell).sqrMagnitude < 30 * 30)) continue;
                        if (!FireGrid.IsCellFlammable(grid.GetCell(x, z)) ||
                            !FireGrid.IsCellFlammable(grid.GetCell(x - 1, z)) || !FireGrid.IsCellFlammable(grid.GetCell(x + 1, z)) ||
                            !FireGrid.IsCellFlammable(grid.GetCell(x, z - 1)) || !FireGrid.IsCellFlammable(grid.GetCell(x, z + 1))) continue;
                        float lowest = float.MaxValue, highest = float.MinValue;
                        int forest = 0;
                        for (int dz = -6; dz <= 6; dz += 2)
                            for (int dx = -6; dx <= 6; dx += 2)
                            {
                                Cell sample = grid.GetCell(x + dx, z + dz);
                                lowest = Mathf.Min(lowest, sample.elevation);
                                highest = Mathf.Max(highest, sample.elevation);
                                if (sample.fuel == config.ForestFuel) forest++;
                            }
                        float relief = highest - lowest;
                        float score = name switch {
                            "flat" => -relief, "ridge" => grid.GetCell(x, z).elevation - lowest,
                            _ => forest - relief / 10000f };
                        if (score <= best) continue;
                        best = score;
                        chosen = at;
                    }
                if (float.IsNegativeInfinity(best)) break;
                found.Add((name, chosen));
            }
            return found.ToArray();
        }

        private void SaveSurveyMetadata(string output, (string name, Vector2Int cell)[] sites)
        {
            var text = new StringBuilder();
            text.AppendLine($"unity={Application.unityVersion}  development={Debug.isDebugBuild}  os={SystemInfo.operatingSystem}");
            text.AppendLine($"cpu={SystemInfo.processorType}  logical_cores={SystemInfo.processorCount}  ram_mb={SystemInfo.systemMemorySize}");
            text.AppendLine($"gpu={SystemInfo.graphicsDeviceName}  driver={SystemInfo.graphicsDeviceVersion}  api={SystemInfo.graphicsDeviceType}");
            text.AppendLine($"resolution={Screen.width}x{Screen.height} {Screen.fullScreenMode}  vsync={QualitySettings.vSyncCount}  target_fps={Application.targetFrameRate}");
            text.AppendLine($"map_seed={config.Seed}  units=3 moving trucks and 3 moving squads after a unit tick, 1 stored truck excluded  fire=5 real igniting cells per site  paused={paused}");
            text.AppendLine($"samples_per_pose={SurveySamples}  clock=end-of-frame to end-of-frame Stopwatch  warmup=20 frames and 0.4s, or 4s after tree visibility changes");
            text.AppendLine("occlusion=3D targets inside view frustum. terrain and trees include both, which counts their intersection. unit_icons counts visible HUD icons.");
            text.AppendLine("sites=flat minimizes 12-cell relief, ridge maximizes local height above nearby minimum, forest maximizes local forest coverage");
            foreach (var site in sites)
                text.AppendLine(FormattableString.Invariant($"{site.name}=({site.cell.x},{site.cell.y})  elevation_m={grid.GetCell(site.cell.x, site.cell.y).elevation:F1}"));
            File.WriteAllText(Path.Combine(output, "survey-meta.txt"), text.ToString(), new UTF8Encoding(false));
        }
    }
}
