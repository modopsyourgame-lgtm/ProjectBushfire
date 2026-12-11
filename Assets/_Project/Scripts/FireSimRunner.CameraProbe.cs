using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bushfire.Game;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        // 방위 샘플만 정확한 각도로 세팅한다. 입력·렌더·선택·커서 고정은 일반 플레이의 경로를 탄다.
        // 이전 버전에서도 같은 프로브를 실행해서 실제 화면 변환/입력 결과를 비교할 수 있다.
        private readonly FieldInfo cameraProbeYaw = typeof(FireSimRunner).GetField("cameraYaw",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private Vector3 CameraProbeGround(Vector2 cell)
        {
            float size = config.CellSizeMeters;
            return gridRenderer.transform.TransformPoint(new Vector3(cell.x * size,
                gridRenderer.SurfaceHeightAtGrid(cell.x, cell.y), cell.y * size));
        }

        private void SetCameraProbeView(Vector2 cell, float cells, float yaw)
        {
            cameraFocus = gridRenderer.transform.TransformPoint(
                new Vector3(cell.x, 0f, cell.y) * config.CellSizeMeters);
            cameraProbeYaw?.SetValue(this, yaw);
            zoomVisibleCells = cells;
            followTarget = null;
            ApplyCamera();
        }

        private IEnumerator VerifyWargameCamera(Action<bool, string> check)
        {
            StartNewGame();
            HoldMission();
            paused = true;
            var focus = new Vector2(grid.Width * .35f + .5f, grid.Height * .4f + .5f);
            check(UsesFieldHud, "일반 플레이와 같은 현장 HUD·지도 입력 경로 사용");
            var mouse = InputSystem.AddDevice<Mouse>();
            var keys = InputSystem.AddDevice<Keyboard>();
            var previousBackground = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                // E/Q 회전은 직전 프레임 길이(unscaledDeltaTime)만큼 돈다. 자체 검사는 타이틀의 글자 미리 그리기가 끝나기 전에 새 게임을 시작해
                // 새 게임 직후 1~2초짜리 프레임이 생길 수 있다 — 그 바로 뒤에 키를 누르면 한 번에 반 바퀴 넘게 돌아 각의 부호가 뒤집혀 읽힌다
                // (2026-12-12 · main 빌드에서도 같은 실패). 보통 길이(0.1초 미만)의 프레임이 5번 이어진 뒤 잰다.
                for (int wait = 0, calm = 0; wait < 600 && calm < 5; wait++)
                {
                    yield return null;
                    calm = Time.unscaledDeltaTime < .1f ? calm + 1 : 0;
                }
                yield return GarageMouseFrame(mouse, new Vector2(Screen.width * .5f, Screen.height * .5f));
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "-camera180audit") >= 0)
                {
                    yield return AuditWargameCamera180(mouse, focus, check);
                    yield break;
                }
                foreach (float cells in new[] { 6f, 12f, 24f, 48f, 96f, config.ZoomMaxCellsVisible })
                {
                    SetCameraProbeView(focus, cells, 0f);
                    bool close = cells <= 48f;
                    float t = Mathf.InverseLerp(Mathf.Log(close ? 6f : 48f),
                        Mathf.Log(close ? 48f : config.ZoomMaxCellsVisible), Mathf.Log(cells));
                    float expected = Mathf.Lerp(close ? 40f : 75f, close ? 75f : 80f, t * t * (3f - 2f * t));
                    float actual = viewCamera.transform.eulerAngles.x;
                    check(Mathf.Abs(Mathf.DeltaAngle(actual, expected)) < .02f,
                        $"{cells:0}셀 기울기 {actual:F2}° (곡선 {expected:F2}°)");
                }

                VerifyLegacyCameraProjection(focus, check);
                SetCameraProbeView(focus, 24f, 0f);
                void KeyPress(Key key)
                {
                    InputSystem.QueueStateEvent(keys, new KeyboardState(key));
                    InputSystem.Update();
                    keys.MakeCurrent();
                    HandleKeys();
                    InputSystem.QueueStateEvent(keys, new KeyboardState());
                    InputSystem.Update();
                }
                KeyPress(Key.E);
                float east = Mathf.DeltaAngle(0f, viewCamera.transform.eulerAngles.y);
                KeyPress(Key.Q);
                float west = Mathf.DeltaAngle(east, viewCamera.transform.eulerAngles.y);
                var middle = new Vector2(Screen.width * .5f, Screen.height * .5f);
                float beforeDrag = viewCamera.transform.eulerAngles.y;
                Vector3 fixedFocus = cameraFocus;
                yield return GarageMouseFrame(mouse, middle, MouseButton.Middle);
                yield return GarageMouseFrame(mouse, middle + Vector2.right * 85f, MouseButton.Middle);
                yield return GarageMouseFrame(mouse, middle + Vector2.right * 85f);
                float turn = Mathf.DeltaAngle(beforeDrag, viewCamera.transform.eulerAngles.y);
                KeyPress(Key.Home);
                check(east > 0f && west < 0f && Mathf.Abs(turn) > 1f && fixedFocus == cameraFocus &&
                    Mathf.Abs(Mathf.DeltaAngle(0f, viewCamera.transform.eulerAngles.y)) < .01f,
                    $"실제 E/Q·중버튼 드래그·Home (각 변화 {east:F2}/{west:F2}/{turn:F2}°, 복귀 {viewCamera.transform.eulerAngles.y:F2}°)");

                // 길과 문은 월드에 고정된다. 건물 앞 칸에서 출발한 모든 연결로 칸을 검증한다.
                bool garages = session.GarageSites.Count == 4;
                foreach (FireStation garage in session.GarageSites)
                {
                    garages &= garage.GarageFront == Vector2Int.down && garage.HasGarageAccess &&
                        garage.EntranceCell.y == garage.GarageFootprint.yMin - 1;
                    Vector2Int previous = garage.EntranceCell;
                    foreach (Vector2Int cell in garage.AccessPath)
                    {
                        garages &= !garage.GarageFootprint.Contains(cell) && (cell - previous).sqrMagnitude <= 1;
                        previous = cell;
                    }
                    garages &= grid.IsRoad(previous.x, previous.y);
                }
                check(garages, "차고 4곳 입구는 지도 남쪽이고 연결로가 건물을 피해 도로에 닿음");

                foreach (float yaw in new[] { 0f, 90f, 180f, 270f, 45f })
                {
                    float maxGroundError = 0f;
                    float maxAnchorError = 0f;
                    int picked = 0, boxed = 0, rays = 0, anchors = 0;
                    bool yawMatches = true;
                    foreach (float cells in new[] { 6f, 24f, 48f, 96f, config.ZoomMaxCellsVisible })
                    {
                        SetCameraProbeView(focus, cells, yaw);
                        yawMatches &= Mathf.Abs(Mathf.DeltaAngle(yaw, viewCamera.transform.eulerAngles.y)) < .02f;
                        foreach (Vector2 delta in new[] { Vector2.zero, new Vector2(.9f, .6f), new Vector2(-1f, .4f) })
                        {
                            Vector2 position = focus + delta;
                            Vector2 px = viewCamera.WorldToScreenPoint(CameraProbeGround(position));
                            if (!TryGetGridPoint(px, out Vector2 groundHit)) continue;
                            maxGroundError = Mathf.Max(maxGroundError, Vector2.Distance(position, groundHit));
                            rays++;
                        }

                        var cursor = new Vector2(Screen.width * .57f, Screen.height * .54f);
                        if (TryGetGridPoint(cursor, out Vector2 under))
                        {
                            Vector3 ground = CameraProbeGround(under);
                            float wheel = cells <= 6f ? -120f : 120f;
                            yield return GarageMouseFrame(mouse, cursor, scroll: wheel);
                            if (Mathf.Abs(zoomVisibleCells - cells) > .1f) anchors++;
                            maxAnchorError = Mathf.Max(maxAnchorError,
                                Vector2.Distance(cursor, viewCamera.WorldToScreenPoint(ground)));
                        }
                        SetCameraProbeView(focus, cells, yaw);
                        Vector2 ScreenAt(float x, float y) => new(Screen.width * x, Screen.height * y);
                        FireTruck first = unitManager.Trucks[0], second = unitManager.Trucks[1], outside = unitManager.Trucks[2];
                        if (!TryGetGridPoint(ScreenAt(.45f, .49f), out Vector2 one) ||
                            !TryGetGridPoint(ScreenAt(.55f, .52f), out Vector2 two) ||
                            !TryGetGridPoint(ScreenAt(.5f, .66f), out Vector2 three)) continue;
                        first.TeleportForTest(one);
                        second.TeleportForTest(two);
                        outside.TeleportForTest(three);
                        gridRenderer.Refresh();
                        if (!CameraProbeTruckCenter(first, out Vector2 firstPx) ||
                            !CameraProbeTruckCenter(second, out Vector2 secondPx) ||
                            !CameraProbeTruckCenter(outside, out Vector2 outsidePx)) continue;
                        unitManager.SelectOnly(null);
                        string audit = yaw == 180f ? DescribeCameraClick(firstPx, first, cells, 1) : null;
                        yield return GarageClick(mouse, firstPx);
                        bool hit = unitManager.Selected.Count == 1 && unitManager.IsSelected(first);
                        if (hit) picked++;
                        if (audit != null) LogCameraClick(audit, mouse, hit);
                        SetCameraProbeView(focus, cells, yaw);
                        unitManager.SelectOnly(null);
                        Vector2 pad = Vector2.one * Mathf.Min(Screen.height * .035f, 26f);
                        Vector2 from = Vector2.Min(firstPx, secondPx) - pad;
                        Vector2 to = Vector2.Max(firstPx, secondPx) + pad;
                        yield return GarageMouseFrame(mouse, from, MouseButton.Left);
                        yield return GarageMouseFrame(mouse, to, MouseButton.Left);
                        yield return GarageMouseFrame(mouse, to);
                        if (unitManager.IsSelected(first) && unitManager.IsSelected(second) && !unitManager.IsSelected(outside))
                            boxed++;
                        else
                            Debug.Log($"[카메라 드래그 표본] {yaw:0}° {cells:0}셀 화면 {Screen.width}×{Screen.height} " +
                                $"사각 {from}..{to}, 실제 도형 중심 {first.Name} {firstPx} 선택={unitManager.IsSelected(first)}, " +
                                $"{second.Name} {secondPx} 선택={unitManager.IsSelected(second)}, " +
                                $"{outside.Name} {outsidePx} 선택={unitManager.IsSelected(outside)}");
                    }
                    check(yawMatches && rays == 15 && maxGroundError < .1f,
                        $"방위 {yaw:0}° 지형 5배율×3지점 {rays}/15, 최대 오차 {maxGroundError:F4}셀");
                    check(yawMatches && anchors == 5 && maxAnchorError < 1f,
                        $"방위 {yaw:0}° 실제 휠 5배율, 커서 지형점 최대 이동 {maxAnchorError:F3}px ({anchors}/5)");
                    check(yawMatches && picked == 5 && boxed == 5,
                        $"방위 {yaw:0}° 유닛 클릭 {picked}/5, 두 대를 포함하고 바깥 차를 제외한 화면 드래그 {boxed}/5");
                }
                yield return VerifyCameraRidgeZoom(mouse, check);
                VerifyCameraHelmetAndClearance(focus, check);
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keys);
                InputSystem.settings.backgroundBehavior = previousBackground;
            }
        }

        private IEnumerator AuditWargameCamera180(Mouse mouse, Vector2 focus, Action<bool, string> check)
        {
            Vector2[] clickOffsets =
            {
                Vector2.zero, new(-.018f, .016f), new(.018f, .014f), new(-.018f, -.016f), new(.024f, -.012f),
            };
            FireTruck first = unitManager.Trucks[0], second = unitManager.Trucks[1], outside = unitManager.Trucks[2];
            Vector2 ScreenAt(float x, float y) => new(Screen.width * x, Screen.height * y);
            foreach (var (width, height) in new[] { (1280, 720), (1440, 900), (1920, 1080) })
            {
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
                float deadline = Time.realtimeSinceStartup + 10f;
                while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                    yield return null;
                check(Screen.width == width && Screen.height == height, $"{width}×{height} 클릭 검사의 해상도");
                int picked = 0;
                for (int sample = 0; sample < clickOffsets.Length; sample++)
                {
                    foreach (float cells in new[] { 6f, 24f, 48f, 96f, config.ZoomMaxCellsVisible })
                    {
                        if (openedStation >= 0) CloseHudStation();
                        unitManager.SelectOnly(null);
                        SetCameraProbeView(focus, cells, 180f);
                        Vector2 offset = clickOffsets[sample];
                        if (!TryGetGridPoint(ScreenAt(.45f + offset.x, .49f + offset.y), out Vector2 one) ||
                            !TryGetGridPoint(ScreenAt(.55f, .52f), out Vector2 two) ||
                            !TryGetGridPoint(ScreenAt(.5f, .66f), out Vector2 three))
                        {
                            Debug.Log($"[카메라 클릭 표본] {width}×{height} {cells:0}셀 {sample + 1}번 지형 투영 실패");
                            continue;
                        }
                        first.TeleportForTest(one);
                        second.TeleportForTest(two);
                        outside.TeleportForTest(three);
                        gridRenderer.Refresh();
                        if (!CameraProbeTruckCenter(first, out Vector2 click) ||
                            !CameraProbeTruckCenter(second, out Vector2 secondPixel) ||
                            !CameraProbeTruckCenter(outside, out Vector2 outsidePixel) ||
                            !viewCamera.pixelRect.Contains(click) || !viewCamera.pixelRect.Contains(secondPixel) ||
                            !viewCamera.pixelRect.Contains(outsidePixel))
                        {
                            Debug.Log($"[카메라 클릭 표본] {width}×{height} {cells:0}셀 {sample + 1}번 몸통 투영 실패");
                            continue;
                        }

                        string audit = DescribeCameraClick(click, first, cells, sample + 1);
                        yield return GarageClick(mouse, click);
                        bool hit = unitManager.Selected.Count == 1 && unitManager.IsSelected(first);
                        if (hit) picked++;
                        if (!hit || sample == 0) LogCameraClick(audit, mouse, hit);
                    }
                }
                check(picked == 25, $"{width}×{height} 180° 유닛 클릭 {picked}/25");
            }
        }

        private string DescribeCameraClick(Vector2 screen, Unit expected, float cells, int sample)
        {
            Vector2 gui = new(screen.x, Screen.height - screen.y);
            var blockers = new List<string>();
            void Inspect(string name, Rect rect)
            {
                if (rect.Contains(gui)) blockers.Add($"{name}={rect}");
            }
            Inspect("top", HudTopRect);
            Inspect("bottom", HudBottomRect);
            Inspect("score", HudScoreRect);
            if (openedStation >= 0 && !messageArchiveOpen) Inspect("station-panel", HudStationRect);
            if (showHudDebug) Inspect("debug", HudDebugRect);
            Inspect("guidance", GuidancePanelRect());
            Inspect("burn-tools", PrescribedBurnToolsRect());
            if (shopOpen) blockers.Add("shop");
            if (BlocksIncidentHudPointer(gui)) blockers.Add("incident-hud");

            bool hitsGround = TryGetGridPoint(screen, out Vector2 ground);
            bool hitsStation = TryGetStationMapHit(screen, gui, includeCandidates: false, out FireStation station, out bool byLabel);
            string stationResult = hitsStation ? $"{station.Kind}@{station.Cell} byLabel={byLabel}" : "none";
            var labels = stationLabels.Where(pair => pair.Value.Contains(gui))
                .Select(pair => $"{pair.Key.kind}@{pair.Key.cell}={pair.Value}");
            bool iconHit = TryPickUnitIcon(screen, trucksOnly: false, out Unit iconUnit);
            var peers = new List<string>();
            foreach (Unit unit in unitManager.Units)
            {
                bool hasIcon = TryUnitIconRect(unit, out Rect icon);
                bool iconContains = hasIcon && UnitIconContains(icon, gui);
                bool hasModel = gridRenderer.TryBodyWorldCenter(unit, out Vector3 world);
                if (!hasModel && !hasIcon && unit != expected) continue;
                Vector3 point = hasModel ? viewCamera.WorldToScreenPoint(world) : default;
                float pixelDistance = hasModel ? Vector2.Distance(screen, point) : float.PositiveInfinity;
                if (!iconContains && pixelDistance > 90f && unit is not FireTruck && unit != expected) continue;
                Vector3 adjacent = hasModel ? viewCamera.WorldToScreenPoint(world + viewCamera.transform.right * config.CellSizeMeters) : default;
                float cellDistance = pixelDistance / Mathf.Max(.001f, adjacent.x - point.x);
                peers.Add($"{unit.Name}@{unit.CurrentCell} model={hasModel}/{point:F2} delta={pixelDistance:F2}px/{cellDistance:F3}cell " +
                    $"icon={(hasIcon ? icon.ToString() : "none")} contains={iconContains}");
            }
            return $"{Screen.width}×{Screen.height} {viewCamera.transform.eulerAngles.y:0}° {cells:0}셀 #{sample} " +
                $"expected={expected.Name}@{expected.CurrentCell} click={screen:F2} gui={gui:F2} viewport={viewCamera.pixelRect} " +
                $"ground={hitsGround}/{ground:F3} block={BlocksFieldHudPointer(gui)}/{GuidanceLocksInput}/{ShellBlocksGame} " +
                $"hud=[{string.Join(", ", blockers)}] station={stationResult} labels=[{string.Join(", ", labels)}] " +
                $"icon-mode={UnitIconsVisible} icon-hit={(iconHit ? iconUnit.Name : "none")} radius={unitPickRadiusCells:F2} " +
                $"pre-station={openedStation} card-order={stationCardOrderPending} transfer={pendingTransfer} peers=[{string.Join(" | ", peers)}]";
        }

        private void LogCameraClick(string audit, Mouse mouse, bool hit)
        {
            string selected = string.Join(", ", unitManager.Selected.Select(unit => $"{unit.Name}@{unit.CurrentCell}"));
            Debug.Log($"[카메라 클릭 표본] {audit} => hit={hit} selected=[{selected}] opened={openedStation} " +
                $"mouse={mouse.position.ReadValue():F2}");
        }

        private bool CameraProbeTruckCenter(FireTruck truck, out Vector2 screen)
        {
            // 선택 함수와 독립적으로 실제 렌더 호출의 메시와 행렬을 투영한다. 발밑은 낮은 시점에서 몸통보다 아래다.
            foreach (var draw in gridRenderer.UnitModels.LastGroundDraws)
            {
                if (draw.unit != truck || draw.part != "몸통") continue;
                Vector3 point = viewCamera.WorldToScreenPoint(draw.matrix.MultiplyPoint3x4(draw.mesh.bounds.center));
                screen = point;
                return point.z > 0f;
            }
            screen = default;
            return false;
        }

        private IEnumerator VerifyCameraRidgeZoom(Mouse mouse, Action<bool, string> check)
        {
            // y=0 평면을 붙잡는 구판도 평지는 우연히 통과한다. 각 사분면에서 경사가 가장 큰
            // 내부 셀을 실제 높이로 찾고, 서로 반대쪽에 놓인 커서를 고정해 두 노치를 연속 적용한다.
            float worst = 0f;
            int sampleCount = 0;
            for (int quadrant = 0; quadrant < 4; quadrant++)
            {
                int halfW = grid.Width / 2, halfH = grid.Height / 2;
                int startX = (quadrant & 1) * halfW, startZ = (quadrant >> 1) * halfH;
                Vector2 peakSlope = default;
                float steepest = -1f;
                for (int x = startX + 18; x < startX + halfW - 18; x += 2)
                    for (int z = startZ + 18; z < startZ + halfH - 18; z += 2)
                    {
                        float dx = gridRenderer.SurfaceHeightAtGrid(x + 2f, z) - gridRenderer.SurfaceHeightAtGrid(x - 2f, z);
                        float dz = gridRenderer.SurfaceHeightAtGrid(x, z + 2f) - gridRenderer.SurfaceHeightAtGrid(x, z - 2f);
                        float slope = dx * dx + dz * dz;
                        if (slope <= steepest) continue;
                        steepest = slope;
                        peakSlope = new Vector2(x + .5f, z + .5f);
                    }
                foreach (Vector2 uv in new[] { new Vector2(.22f, .62f), new Vector2(.78f, .43f) })
                {
                    SetCameraProbeView(peakSlope, 48f, 0f);
                    var cursor = new Vector2(uv.x * Screen.width, uv.y * Screen.height);
                    if (!TryGetGridPoint(cursor, out Vector2 groundCell)) continue;
                    Vector3 ground = CameraProbeGround(groundCell);
                    float start = zoomVisibleCells;
                    for (int i = 0; i < 2; i++)
                    {
                        yield return GarageMouseFrame(mouse, cursor, scroll: 120f);
                        if (zoomVisibleCells < start) sampleCount++;
                        start = zoomVisibleCells;
                        worst = Mathf.Max(worst, Vector2.Distance(cursor, viewCamera.WorldToScreenPoint(ground)));
                    }
                }
            }
            check(sampleCount == 16 && worst < 1f,
                $"방위 0°·4곳 급경사·화면 양쪽·연속 두 노치 {sampleCount}/16 커서 지형점 최대 오차 {worst:F3}px");
        }

        private void VerifyLegacyCameraProjection(Vector2 focus, Action<bool, string> check)
        {
            SetCameraProbeView(focus, 48f, 0f);
            // 32bf6e4의 75°·48셀·북쪽 위 카메라를 독립 재현해 실제 화면 좌표를 비교한다.
            var referenceObject = new GameObject("48-cell camera reference");
            try
            {
                var reference = referenceObject.AddComponent<Camera>();
                reference.enabled = false;
                reference.CopyFrom(viewCamera);
                reference.fieldOfView = 45f;
                float radians = 75f * Mathf.Deg2Rad;
                float h = 48f * config.CellSizeMeters * Mathf.Pow(Mathf.Sin(radians), 2) / (45f * Mathf.Deg2Rad);
                // 표본은 셀 중심이다. 옛 카메라는 렌더 메시 대신 해당 셀의 고도를 초점에 더했다.
                float oldGround = grid.GetCell(Mathf.FloorToInt(focus.x), Mathf.FloorToInt(focus.y)).elevation *
                    config.TerrainExaggeration;
                Vector3 oldFocus = gridRenderer.transform.TransformPoint(
                    new Vector3(focus.x * config.CellSizeMeters, oldGround, focus.y * config.CellSizeMeters));
                reference.transform.SetPositionAndRotation(oldFocus + new Vector3(0f, h, -h / Mathf.Tan(radians)),
                    Quaternion.Euler(75f, 0f, 0f));
                float worst = 0f;
                foreach (int x in new[] { -8, 0, 8 })
                    foreach (int z in new[] { -8, 0, 8 })
                    {
                        Vector3 world = CameraProbeGround(focus + new Vector2(x, z));
                        worst = Mathf.Max(worst, Vector2.Distance(reference.WorldToScreenPoint(world), viewCamera.WorldToScreenPoint(world)));
                    }
                check(worst < .05f, $"북쪽 기본 48셀 9점의 구판 대비 투영 오차 {worst:F4}px");
            }
            finally { Destroy(referenceObject); }
        }

        private void VerifyCameraHelmetAndClearance(Vector2 focus, Action<bool, string> check)
        {
            var crew = unitManager.Crews[0];
            var carrier = unitManager.Trucks[0];
            carrier.TeleportForTest(focus);
            crew.Position = focus;
            crew.OrderBoard(carrier);
            crew.Tick(.1f, grid, config);
            int helmetViews = 0;
            float clearance = float.MaxValue;
            foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
            {
                // 렌더러 검사는 방위 입력 구현과 독립한다. 구판도 실제로 4개 방향에서 그려 본다.
                SetCameraProbeView(focus, 24f, 0f);
                viewCamera.transform.RotateAround(CameraProbeGround(focus), Vector3.up, yaw);
                gridRenderer.Refresh();
                Vector2 drawn = gridRenderer.UnitModels.GroundMarkerCell(carrier);
                Vector2 origin = viewCamera.WorldToScreenPoint(CameraProbeGround(drawn));
                foreach (var record in gridRenderer.UnitModels.LastGroundDraws)
                {
                    if (record.part != "헬멧" || record.unit != crew) continue;
                    Vector2 hat = viewCamera.WorldToScreenPoint(record.matrix.MultiplyPoint3x4(Vector3.zero));
                    if (hat.x > origin.x && hat.y > origin.y) helmetViews++;
                }
                for (int x = 8; x < grid.Width - 8; x += 19)
                    for (int z = 8; z < grid.Height - 8; z += 19)
                    {
                        SetCameraProbeView(new Vector2(x + .5f, z + .5f), 6f, yaw);
                        Vector3 at = gridRenderer.transform.InverseTransformPoint(viewCamera.transform.position);
                        float h = gridRenderer.SurfaceHeightAtGrid(at.x / config.CellSizeMeters, at.z / config.CellSizeMeters);
                        clearance = Mathf.Min(clearance, at.y - h);
                    }
            }
            check(helmetViews == 4, $"탑승 헬멧 실제 그리기 행렬이 차량의 화면 오른쪽 위 {helmetViews}/4방위");
            check(clearance >= config.CameraMinHeightMeters - .05f,
                $"6셀·4방위·격자 19셀 간격 지표와 카메라 최소 거리 {clearance:F2}m (안전선 {config.CameraMinHeightMeters:F2}m)");
        }
    }
}
