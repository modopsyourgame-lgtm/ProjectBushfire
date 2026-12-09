using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bushfire.Game;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private IEnumerator VerifyUnitReadability(Action<bool, string> check)
        {
            StartNewGame();
            HoldMission();
            paused = true;
            profile.Earn(100_000_000);
            session.SyncShopYear();
            bool valid = true;
            foreach (var site in session.AirSites.ToArray())
                valid &= session.TryBuyAirStation(site.AirStationId, out _);
            foreach (var kind in new[] { UpgradeKind.ExtraTruck, UpgradeKind.ExtraCrew, UpgradeKind.ExtraDozer })
                for (int i = 0; i < profile.MaxLevelOf(kind); i++)
                    valid &= kind == UpgradeKind.ExtraTruck
                        ? session.TryBuyTruckForStation(0, out _)
                        : profile.TryBuy(kind, out _);
            var aircraftItems = new[] { UpgradeKind.LightHeli, UpgradeKind.MediumHeli, UpgradeKind.Lat, UpgradeKind.Scooper };
            foreach (var kind in aircraftItems)
                for (int i = 0; i < profile.MaxLevelOf(kind); i++)
                    valid &= session.TryBuyAircraft(kind, 0, out _);
            RebuildForNewFire();
            HoldMission();
            paused = true;
            toastUntil = 0f;
            check(valid, $"장비 상한까지 구매 후 편성 {unitManager.Units.Count}대 (소방차 {unitManager.Trucks.Count}, " +
                $"대원 {unitManager.Crews.Count}, 불도저 {unitManager.Dozers.Count}, 항공기 {unitManager.Aircraft.Count})");
            if (!valid) yield break;

            var end = new WaitForEndOfFrame();
            var oldBackground = InputSystem.settings.backgroundBehavior;
            var mouse = InputSystem.AddDevice<Mouse>();
            int oldVsync = QualitySettings.vSyncCount, oldTarget = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                Vector2Int forest = new(167, 145);
                var truck = unitManager.Trucks[0];
                var hidden = unitManager.Trucks[unitManager.Trucks.Count - 1];
                PlaceReadabilityTruck(truck, (Vector2)forest + new Vector2(-.4f, -.3f));
                var treeView = (zoom: 6, yaw: 0);
                (Vector2Int cell, int treeIndex, float opacity) faded = default;
                bool found = false;
                foreach (var view in new[] { (zoom: 6, yaw: 0), (zoom: 6, yaw: 90), (zoom: 12, yaw: 180), (zoom: 12, yaw: 270) })
                {
                    yield return WarmSurveyView(forest, view.zoom, view.yaw, end);
                    if (!gridRenderer.Trees.FadedTreeEntries().Any()) continue;
                    faded = gridRenderer.Trees.FadedTreeEntries().First();
                    treeView = view;
                    found = true;
                    break;
                }
                check(found && faded.opacity > 0f && faded.opacity < 1f &&
                    gridRenderer.Trees.FadedTrees < gridRenderer.Trees.DrawnTrees,
                    $"소방차 시선에 겹친 나무만 옅음 (후보 {found}, {faded.cell}, {faded.opacity:F2})");
                check(hidden.IsStored && !gridRenderer.TryBodyWorldCenter(hidden, out _) &&
                    gridRenderer.OccludersOf(hidden) == FireGridRenderer.UnitOcclusion.None, "보관 차량은 가림 검사에서 제외");

                if (found)
                {
                    gridRenderer.UnitReadabilityEnabled = false;
                    yield return end;
                    CaptureGarageCheck("truck-in-trees-before.png");
                    gridRenderer.UnitReadabilityEnabled = true;
                    yield return end;
                    CaptureGarageCheck("truck-in-trees-after.png");
                    int unselected = gridRenderer.Trees.FadedTrees;
                    unitManager.SelectOnly(truck);
                    yield return end;
                    check(unselected > 0 && gridRenderer.Trees.FadedTrees == unselected, "선택 여부와 관계없이 같은 나무를 옅게 표시");
                    var coveringCells = gridRenderer.Trees.FadedTreeEntries().Select(tree => tree.cell).Distinct().ToArray();
                    int ignited = 0;
                    foreach (Vector2Int cell in coveringCells)
                        if (grid.TryIgnite(cell.x, cell.y)) ignited++;
                    for (int i = 0; i < 4; i++) yield return end;
                    bool burningFaded = gridRenderer.Trees.FadedTreeEntries().Any(tree =>
                        coveringCells.Contains(tree.cell) && tree.opacity > faded.opacity && tree.opacity < 1f);
                    check(ignited > 0 && gridRenderer.Trees.FadedBurningTrees > 0 && burningFaded,
                        $"타는 나무도 원래 나무보다 옅고 수관의 일부가 남음 (착화 {ignited}셀, 타는 가림 나무 {gridRenderer.Trees.FadedBurningTrees}그루)");
                    CaptureGarageCheck("burning-tree-in-front-of-truck.png");
                }

                Vector2Int ridge = new(67, 103);
                // This is the measured ridge/heading where the terrain actually hides the fire cells.
                ApplySurveyHeight(.8f);
                yield return WarmSurveyView(ridge, 6, 90, end);
                Vector2 terrainPosition = FindTerrainHiddenTruck(ridge, truck);
                bool terrainFixture = terrainPosition != Vector2.zero;
                if (terrainFixture) PlaceReadabilityTruck(truck, terrainPosition);
                for (int i = 0; i < 4; i++) yield return end;
                var terrainOcclusion = gridRenderer.OccludersOf(truck);
                int terrainTargets = gridRenderer.OcclusionTargetCount;
                bool terrainOutlined = terrainFixture && terrainOcclusion.HasFlag(FireGridRenderer.UnitOcclusion.Terrain) &&
                    gridRenderer.DrawnUnitOutlines > 0;
                bool bodyVisible = gridRenderer.TryBodyWorldCenter(truck, out Vector3 terrainBody);
                Vector3 bodyPixel = bodyVisible ? viewCamera.WorldToScreenPoint(terrainBody) : Vector3.zero;
                File.WriteAllText(Path.Combine(SaveService.Directory, "terrain-truck-screen.txt"),
                    FormattableString.Invariant($"{bodyPixel.x:F2},{Screen.height - bodyPixel.y:F2},{bodyPixel.z:F2}"));
                CaptureGarageCheck("truck-behind-terrain.png");
                gridRenderer.UnitReadabilityEnabled = false;
                yield return end;
                CaptureGarageCheck("truck-behind-terrain-before.png");
                gridRenderer.UnitReadabilityEnabled = true;
                check(terrainOutlined, $"능선 뒤 차량에만 유닛 윤곽선 제출 ({terrainPosition}, " +
                    $"가림 {terrainOcclusion}, 시선 {terrainTargets}개)");
                if (found)
                    check(!gridRenderer.Trees.TryGetTreeOpacity(faded.cell.x, faded.cell.y, faded.treeIndex, out _),
                        "가림이 끝난 숲의 나무는 원래 표시로 복원");

                ApplySurveyHeight(.4f);
                PlaceReadabilityTruck(truck, new Vector2(109.5f, 73.5f));
                yield return WarmSurveyView(new Vector2Int(109, 73), 24, 0, end);
                bool clearTruck = gridRenderer.TryBodyWorldCenter(truck, out Vector3 truckBody) &&
                    gridRenderer.OccludersOf(truck) == FireGridRenderer.UnitOcclusion.None;
                check(clearTruck, "산·불과 겹치지 않는 차량은 윤곽선 없음");
                Ray belowBody = viewCamera.ScreenPointToRay(viewCamera.WorldToScreenPoint(truckBody));
                bool litGround = gridRenderer.TryRayToGridPoint(belowBody, out Vector2 hit) &&
                    grid.TryIgnite(Mathf.FloorToInt(hit.x), Mathf.FloorToInt(hit.y));
                yield return end;
                check(litGround && gridRenderer.OccludersOf(truck).HasFlag(FireGridRenderer.UnitOcclusion.GroundFire) &&
                    gridRenderer.DrawnUnitOutlines > 0, "차량 차체와 겹쳐 보이는 불 색 위에 윤곽선 제출");
                CaptureGarageCheck("truck-against-fire.png");

                yield return WarmSurveyView(new Vector2Int(109, 73), 96, 0, end);
                check(TryUnitIconRect(truck, out _) && gridRenderer.DrawnUnitOutlines == 0 &&
                    gridRenderer.OcclusionTargetCount == 0 && gridRenderer.Trees.FadedTrees == 0, "원거리 아이콘 모드 우선");

                int fieldUnits = PlaceReadabilityFleet(forest);
                yield return WarmSurveyView(forest, 24, treeView.yaw, end);
                check(gridRenderer.OcclusionTargetCount >= fieldUnits - 1,
                    $"최대 편성의 가림 표본 {gridRenderer.OcclusionTargetCount}/{fieldUnits}대");
                yield return MeasureReadabilityFrames(check, end);
            }
            finally
            {
                gridRenderer.UnitReadabilityEnabled = true;
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldBackground;
                QualitySettings.vSyncCount = oldVsync;
                Application.targetFrameRate = oldTarget;
            }
        }

        private void PlaceReadabilityTruck(FireTruck truck, Vector2 position)
        {
            var destination = Vector2Int.FloorToInt(position) + Vector2Int.left * 5;
            truck.TeleportForTest(position);
            truck.OrderMove(destination, new[] { destination }, 0f);
            truck.Tick(config.TickInterval, grid, config);
        }

        private Vector2 FindTerrainHiddenTruck(Vector2Int center, FireTruck truck)
        {
            var candidates = new List<(float centerDistance, Vector2 point)>();
            for (int z = -11; z <= 11; z++)
            for (int x = -13; x <= 13; x++)
            {
                Vector2 point = center + new Vector2(x + .5f, z + .5f);
                Vector3 surface = CameraProbeSurface(point.x, point.y);
                Vector3 body = surface + Vector3.up * 3f;
                Vector3 pixel = viewCamera.WorldToScreenPoint(body);
                if (pixel.z < viewCamera.nearClipPlane || pixel.z > viewCamera.farClipPlane ||
                    !viewCamera.pixelRect.Contains(pixel)) continue;
                Ray ray = viewCamera.ScreenPointToRay(pixel);
                if (!gridRenderer.TryRayToGridPoint(ray, out Vector2 hit)) continue;
                float covered = Vector3.Dot(body - CameraProbeSurface(hit.x, hit.y), ray.direction);
                if (covered > 1.5f)
                    candidates.Add((((Vector2)pixel - viewCamera.pixelRect.center).sqrMagnitude, point));
            }
            foreach (var candidate in candidates.OrderBy(p => p.centerDistance).Take(48))
            {
                PlaceReadabilityTruck(truck, candidate.point);
                gridRenderer.Refresh();
                if (!gridRenderer.TryBodyWorldCenter(truck, out Vector3 centerOfTruck)) continue;
                Vector3 pixel = viewCamera.WorldToScreenPoint(centerOfTruck);
                if (pixel.z < viewCamera.nearClipPlane || pixel.z > viewCamera.farClipPlane ||
                    !viewCamera.pixelRect.Contains(pixel)) continue;
                Ray ray = viewCamera.ScreenPointToRay(pixel);
                if (gridRenderer.TryRayToGridPoint(ray, out Vector2 hit) &&
                    Vector3.Dot(centerOfTruck - CameraProbeSurface(hit.x, hit.y), ray.direction) > 1f)
                    return candidate.point;
            }
            return Vector2.zero;
        }

        private int PlaceReadabilityFleet(Vector2Int center)
        {
            int i = 0;
            foreach (Unit unit in unitManager.Units)
            {
                Vector2 point = (Vector2)center + new Vector2((i % 8 - 3.5f) * 1.3f, (i / 8 - 1) * 1.6f);
                if (unit is FireTruck truck) PlaceReadabilityTruck(truck, point);
                else unit.Position = point;
                i++;
            }
            return i;
        }

        private IEnumerator MeasureReadabilityFrames(Action<bool, string> check, WaitForEndOfFrame end)
        {
            const int sampleFrames = 90;
            var before = new List<double>(sampleFrames * 2);
            var after = new List<double>(sampleFrames * 2);
            var rows = new List<string> { "enabled,frame_ms,targets,faded_trees,outlines" };
            for (int block = 0; block < 4; block++)
            {
                bool enabled = block is 1 or 2;
                gridRenderer.UnitReadabilityEnabled = enabled;
                for (int i = 0; i < 16; i++) yield return end;
                var timer = Stopwatch.StartNew();
                for (int i = 0; i < sampleFrames; i++)
                {
                    yield return end;
                    double ms = timer.Elapsed.TotalMilliseconds;
                    timer.Restart();
                    (enabled ? after : before).Add(ms);
                    rows.Add(FormattableString.Invariant($"{(enabled ? 1 : 0)},{ms:F4},{gridRenderer.OcclusionTargetCount},{gridRenderer.Trees.FadedTrees},{gridRenderer.DrawnUnitOutlines}"));
                }
            }
            before.Sort();
            after.Sort();
            double baseline = Median(before), active = Median(after), added = active - baseline;
            File.WriteAllLines(Path.Combine(SaveService.Directory, "unit-readability-frames.csv"), rows);
            check(added <= 2.0, FormattableString.Invariant(
                $"최대 편성 전후 중앙 {baseline:F3}/{active:F3}ms, 추가 {added:F3}ms (상한 2ms), 최악 {before[^1]:F3}/{after[^1]:F3}ms"));

            static double Median(List<double> values) =>
                (values[values.Count / 2 - 1] + values[values.Count / 2]) * .5;
        }
    }
}
