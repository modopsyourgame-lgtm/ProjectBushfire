using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Bushfire.Diagnostics;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyFireTransitions(Action<bool, string> check)
        {
            bool red = CommandLineValue("-m3firevisuals-red") == "yes";
            bool growthBefore = gridRenderer.FireGrowthEnabled;
            bool readinessBefore = gridRenderer.FireReadinessEnabled;
            UserSettings.Current.tutorialFinished = true;
            SetSituationTipsDisabled(true);
            StartNewGame();
            HoldMission();
            paused = true;

            var end = new WaitForEndOfFrame();
            var offsets = new Vector2Int[]
            {
                new(-3, -1), new(0, 0), new(1, 0), new(2, 0), new(2, 1), new(3, 1),
                new(3, 0), new(2, -1),
            };

            try
            {
                gridRenderer.FireGrowthEnabled = !red;
                gridRenderer.FireReadinessEnabled = !red;
                gridRenderer.ResetFireVisualTransitions();

                bool found = TryFindFireTransitionFixture(offsets, out Vector2Int origin);
                check(found, "도로·물·건물·잠긴 구역을 피한 산불 표시 검사 위치");
                if (!found) yield break;
                Vector2Int isolated = origin + offsets[0], root = origin + offsets[1], extension = origin + offsets[2];
                Vector2Int[] heated = offsets.Skip(3).Select(offset => origin + offset).ToArray();
                FuelType grass = config.FuelBands.Select(band => band.fuel).First(fuel => fuel.name == "Fuel_Grassland");
                var cells = (Cell[])typeof(FireGrid).GetField("cells", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(grid);
                foreach (Vector2Int offset in offsets)
                {
                    Vector2Int target = origin + offset;
                    int index = target.y * grid.Width + target.x;
                    cells[index].fuel = grass;
                    cells[index].fuelAmount = Mathf.Max(1f, cells[index].fuelAmount);
                }

                yield return WarmSurveyView(origin, 10, 0, end);
                FireEffects effects = gridRenderer.RenderedFire;
                bool rootIgnited = grid.TryIgnite(root.x, root.y);
                grid.Tick(config.TickInterval);
                yield return Until(Time.unscaledTime + FireGridRenderer.FlameRiseSeconds + .21f);
                bool canGrow = rootIgnited && FlameHeight(root) > 0f &&
                    grid.TryIgnite(isolated.x, isolated.y) && grid.TryIgnite(extension.x, extension.y);
                check(canGrow, $"실제 착화로 독립 불꽃과 연결 확장 셀을 준비 ({isolated}, {extension})");
                if (!canGrow) yield break;
                grid.Tick(config.TickInterval);
                float started = Time.unscaledTime;
                var reach = (Vector2)extension + new Vector2(.75f, .5f);
                yield return Until(started + .19f);
                float youngSingle = FlameHeight(isolated);
                float youngJoined = RegionHeight(extension);
                bool youngSpread = effects.Region.Contains(reach);

                yield return Until(started + .47f);
                float middleSingle = FlameHeight(isolated);
                float middleJoined = RegionHeight(extension);
                CaptureFrame("fire-growing");

                yield return Until(started + FireGridRenderer.FlameRiseSeconds + .21f);
                float fullSingle = FlameHeight(isolated);
                float fullJoined = RegionHeight(extension);
                bool fullSpread = effects.Region.Contains(reach);
                check(youngSingle > 0f && middleSingle > youngSingle * 1.2f && fullSingle > middleSingle * 1.06f,
                    $"개별 불꽃 성장 {youngSingle:F2}→{middleSingle:F2}→{fullSingle:F2}m");
                check(middleJoined > youngJoined + .05f && fullJoined > middleJoined + .05f && !youngSpread && fullSpread,
                    $"연결 불기둥 성장 {youngJoined:F2}→{middleJoined:F2}→{fullJoined:F2}m · 가장자리 확장");
                CaptureFrame("fire-grown");

                float effectiveRawHeat = .83f * grass.IgnitionEnergy;
                float partialRetardant = Mathf.Min(.25f, config.RetardantBlockConcentration * .8f);
                SetHeat(heated[0], 0f);
                SetHeat(heated[1], .38f * grass.IgnitionEnergy);
                SetHeat(heated[2], effectiveRawHeat);
                SetHeat(heated[3], effectiveRawHeat, retardant: partialRetardant);
                SetHeat(heated[4], effectiveRawHeat, wetBlock: 20f);
                Cell[] beforeAppearance = SnapshotFireCells();

                gridRenderer.FireReadinessEnabled = false;
                yield return end;
                Color32[] plain = heated.Select(point => gridRenderer.PixelAt(point.x, point.y)).ToArray();
                gridRenderer.FireReadinessEnabled = !red;
                yield return end;
                int[] shade = heated.Select((point, index) =>
                    Luminance(plain[index]) - Luminance(gridRenderer.PixelAt(point.x, point.y))).ToArray();
                float weakHaze = HazeOpacity(heated[1]);
                float strongHaze = HazeOpacity(heated[2]);
                check(shade[0] == 0 && shade[1] > 0 && shade[2] > shade[1] &&
                    shade[3] > 0 && shade[3] < shade[2] && shade[4] == 0,
                    $"착화 임계 대비 그을림 · 차가움 {shade[0]} / 약한 열 {shade[1]} / 강한 열 {shade[2]} / 지연제 {shade[3]} / 젖은 차단 {shade[4]}");
                check(strongHaze > weakHaze && weakHaze > 0f && HazeOpacity(heated[0]) == 0f &&
                    HazeOpacity(heated[4]) == 0f && effects.Billboards.Count(puff => puff.IsPreheat) <= 6 &&
                    heated.All(point => grid.GetCell(point.x, point.y).state == CellState.Unburnt),
                    $"불붙기 전 아지랑이 · 약한 열 {weakHaze:F3}, 강한 열 {strongHaze:F3} · 셀 미착화");
                CaptureFrame("fire-approaching-heat");

                gridRenderer.CycleView();
                yield return end;
                check(gridRenderer.AnalysisMode && !effects.Billboards.Any(puff => puff.IsPreheat),
                    "분석 화면에서는 아지랑이 생략");
                while (gridRenderer.AnalysisMode) gridRenderer.CycleView();
                yield return end;
                check(beforeAppearance.SequenceEqual(SnapshotFireCells()),
                    "표시 토글과 분석 전환 뒤 전체 격자 동일");

                // Recollect the connected mesh after the analysis view cleared its cache.
                yield return Until(Time.unscaledTime + .22f);
                fullSingle = FlameHeight(isolated);
                fullJoined = RegionHeight(extension);
                bool wet = grid.ApplySuppressionWater(isolated.x, isolated.y, 1000000f) &&
                           grid.ApplySuppressionWater(extension.x, extension.y, 1000000f);
                check(wet && grid.GetCell(isolated.x, isolated.y).state == CellState.Suppressed &&
                    grid.GetCell(extension.x, extension.y).state == CellState.Suppressed,
                    "실제 살수로 독립 불꽃과 연결 확장 셀을 진화");
                if (!wet) yield break;
                float stopped = Time.unscaledTime;

                yield return Until(stopped + .25f);
                float fallingSingle = FlameHeight(isolated);
                float fallingJoined = RegionHeight(extension);
                CaptureFrame("fire-shrinking");

                yield return Until(stopped + FireGridRenderer.FlameFallSeconds + .22f);
                float goneSingle = FlameHeight(isolated);
                float goneJoined = RegionHeight(extension);
                Color residualMask = gridRenderer.FireGroundMaskAt(isolated);
                bool smoke = effects.Billboards.Any(puff => puff.Cell == isolated && puff.IsSmoke &&
                    !puff.IsPreheat && !puff.IsTallSmoke && puff.Tint.Equals(gridRenderer.Palette.SmokeColor));
                check(fallingSingle > 0f && fallingSingle < fullSingle && goneSingle == 0f && residualMask.r > 0f && smoke,
                    $"진화 뒤 독립 불꽃 {fullSingle:F2}→{fallingSingle:F2}→{goneSingle:F2}m · 잔불 {residualMask.r:F2}, 연기 {smoke}");
                check(fallingJoined > 0f && fallingJoined < fullJoined && goneJoined == 0f &&
                    !effects.Region.Contains(reach) && FlameHeight(root) > 0f,
                    $"진화 뒤 연결 불기둥 {fullJoined:F2}→{fallingJoined:F2}→{goneJoined:F2}m · 나머지 화선 유지");
                CaptureFrame("fire-residual");
                yield return Until(stopped + 2.6f);
                Color settledMask = gridRenderer.FireGroundMaskAt(isolated);
                check(settledMask.r == 0f && !effects.Billboards.Any(puff => puff.Cell == isolated &&
                    !puff.IsPreheat && puff.Tint.Equals(gridRenderer.Palette.SmokeColor)),
                    "잠시 뒤 잔불과 연기가 사라진다");

                IEnumerator Until(float target)
                {
                    do { yield return end; } while (Time.unscaledTime < target);
                }

                float FlameHeight(Vector2Int point) => effects.Billboards
                    .Where(particle => particle.Cell == point && particle.IsVolume)
                    .Select(particle => particle.Height).DefaultIfEmpty().Max();

                float RegionHeight(Vector2Int point) => effects.Region.HeightAt((Vector2)point + Vector2.one * .5f);

                float HazeOpacity(Vector2Int point) => effects.Billboards
                    .Where(particle => particle.Cell == point && particle.IsPreheat)
                    .Select(particle => particle.Alpha).DefaultIfEmpty().Max();

                void SetHeat(Vector2Int point, float heat, float retardant = 0f, float wetBlock = 0f)
                {
                    ref Cell cell = ref cells[point.y * grid.Width + point.x];
                    cell.state = CellState.Unburnt;
                    cell.heat = heat;
                    cell.retardant = retardant;
                    cell.wetBlockSeconds = wetBlock;
                }

                void CaptureFrame(string name)
                {
                    string file = name + ".png";
                    CaptureGarageCheck(file);
                    check(File.Exists(Path.Combine(SaveService.Directory, file)), file + " 캡처");
                }
            }
            finally
            {
                gridRenderer.FireGrowthEnabled = growthBefore;
                gridRenderer.FireReadinessEnabled = readinessBefore;
                while (gridRenderer.AnalysisMode) gridRenderer.CycleView();
            }

            static int Luminance(Color32 color) => (color.r * 54 + color.g * 183 + color.b * 19) >> 8;
        }

        private bool TryFindFireTransitionFixture(Vector2Int[] offsets, out Vector2Int origin)
        {
            origin = default;
            int best = int.MaxValue;
            Vector2Int focus = FireAppearanceFixture.Center;
            for (int y = 7; y < grid.Height - 7; y++)
                for (int x = 7; x < grid.Width - 7; x++)
                {
                    Vector2Int candidate = new(x, y);
                    int distance = (candidate - focus).sqrMagnitude;
                    if (distance >= best) continue;
                    bool usable = true;
                    foreach (Vector2Int offset in offsets)
                    {
                        Vector2Int cell = candidate + offset;
                        Cell here = grid.GetCell(cell.x, cell.y);
                        if (grid.IsRegionLocked(cell.x, cell.y) || here.isWater || here.fuel == config.BuildingFuel ||
                            !FireGrid.IsCellFlammable(here))
                        {
                            usable = false;
                            break;
                        }
                    }
                    if (!usable) continue;
                    best = distance;
                    origin = candidate;
                }
            return best != int.MaxValue;
        }
    }
}
