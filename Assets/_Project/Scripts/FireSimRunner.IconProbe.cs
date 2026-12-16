using System;
using System.Collections;
using System.Collections.Generic;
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
        private IEnumerator VerifyWargameIcons(Action<bool, string> check)
        {
            StartNewGame();
            HoldMission();
            profile.Earn(2000000);
            session.SyncShopYear();
            int helipad = FireStation.FirstAirStation;
            int runway = helipad + FireStation.HelipadSiteCount;
            bool ready = profile.TryBuy(UpgradeKind.ExtraDozer, out string reason) &&
                session.TryBuyAirStation(helipad, out reason) && session.TryBuyAirStation(runway, out reason) &&
                session.TryBuyAircraft(UpgradeKind.LightHeli, helipad, out reason) &&
                session.TryBuyAircraft(UpgradeKind.MediumHeli, helipad, out reason) &&
                session.TryBuyAircraft(UpgradeKind.Lat, runway, out reason) &&
                session.TryBuyAircraft(UpgradeKind.Scooper, runway, out reason);
            check(ready, $"지상 장비·판매 중인 헬기와 비행기 준비 ({reason})");
            if (!ready) yield break;
            RebuildForNewFire();
            // SEAT는 판매 중지(maxLevel 0) 상태여서 기존 메시 프로브와 같은 렌더용 표본만 추가한다.
            unitManager.SpawnAircraftForTest(AircraftKind.Seat, 1, unitManager.Station.Center);
            HoldMission();
            paused = true;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            MethodInfo rectMethod = GetType().GetMethod("TryUnitIconRect", flags);
            MethodInfo textureMethod = GetType().GetMethod("UnitIconTexture", flags);
            MethodInfo colorMethod = GetType().GetMethod("UnitIconColor", flags);
            bool RectOf(Unit unit, out Rect rect)
            {
                object[] args = { unit, default(Rect) };
                bool shown = rectMethod?.Invoke(this, args) is true;
                rect = (Rect)args[1];
                return shown;
            }
            Texture2D Icon(Unit unit) => textureMethod?.Invoke(this, new object[] { unit }) as Texture2D;
            Vector2 ScreenAt(Vector2 gui) => new(gui.x, Screen.height - gui.y);
            var first = unitManager.Trucks[0];
            var second = unitManager.Trucks[1];
            var stored = unitManager.Trucks[2];
            var crew = unitManager.Crews[0];
            var dozer = unitManager.Dozers[0];
            var subjects = new List<Unit> { first, second, dozer, crew };
            subjects.AddRange(unitManager.Aircraft);
            var focus = new Vector2(grid.Width * .37f, grid.Height * .38f);
            var palette = gridRenderer.Palette;
            var mouse = InputSystem.AddDevice<Mouse>();
            var background = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            try
            {
                foreach (var (width, height) in new[] { (1280, 720), (1920, 1080) })
                {
                    Screen.SetResolution(width, height, FullScreenMode.Windowed);
                    float deadline = Time.realtimeSinceStartup + 10f;
                    while ((Screen.width != width || Screen.height != height) && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    check(Screen.width == width && Screen.height == height, $"{width}×{height} 실제 Game 뷰");
                    yield return GarageMouseFrame(mouse, new Vector2(width * .5f, height * .5f));
                    CloseHudStation();
                    unitManager.SelectOnly(null);
                    SetCameraProbeView(focus, 96f, 90f);
                    // 이름표·패널을 피한 필드 중앙, 몸통들이 식별되도록 3×3으로 배치한다.
                    for (int i = 0; i < subjects.Count; i++)
                        subjects[i].Position = focus + new Vector2((i % 3 - 1) * 7f, (i / 3 - 1) * 11f);
                    gridRenderer.Refresh();
                    bool transitions = true;
                    foreach (var (zoom, shown) in new[] {
                        (60f, false), (71f, false), (72f, true), (65f, true), (64f, false), (68f, false), (96f, true) })
                    {
                        SetCameraProbeView(focus, zoom, 90f);
                        transitions &= UnitIconsVisible == shown && RectOf(first, out _);   // 이름표는 어느 줌에서나 있다 — 바뀌는 것은 먼 줌 모드(몸통 대신 이름표로 고른다)
                    }
                    check(transitions, $"{width}×{height} 72셀 진입·64셀 해제와 양방향 히스테리시스");
                    bool dimensions = true, colors = true;
                    var shapes = new HashSet<Texture2D>();
                    Texture2D heliShape = null, planeShape = null;
                    bool grouped = true;
                    int helis = 0, planes = 0;
                    foreach (Unit unit in subjects)
                    {
                        dimensions &= RectOf(unit, out Rect r) && r.height == UnitLabelHeight && r.width >= 40f;   // 이름표(도시 다듬기 2026-12-16 · 먼 줌 아이콘을 대신한다)
                        Texture2D shape = Icon(unit);
                        if (shape != null) shapes.Add(shape); else grouped = false;
                        if (unit is Aircraft aircraft)
                        {
                            if (aircraft.Kind is AircraftKind.LightHeli or AircraftKind.MediumHeli)
                            {
                                if (helis++ == 0) heliShape = shape;
                                grouped &= shape == heliShape;
                            }
                            else
                            {
                                if (planes++ == 0) planeShape = shape;
                                grouped &= shape == planeShape;
                            }
                        }
                        Color32 expected = unit switch {
                            FireTruck => palette.FireTruckColor, Bulldozer => palette.BulldozerColor,
                            CrewSquad => palette.CrewSquadColor, Aircraft { IsScooper: true } => palette.ScooperColor,
                            _ => palette.AircraftColor };
                        colors &= colorMethod?.Invoke(this, new object[] { unit }) is Color32 actual && actual.Equals(expected);
                    }
                    check(dimensions && shapes.Count == 5 && grouped && helis == 2 && planes == 3 && colors,
                        $"{width}×{height} 모든 이름표 높이 {UnitLabelHeight}px · 폭 40px 이상={dimensions}, 고유 그림 {shapes.Count}/5, " +
                        $"같은 그림을 쓰는 헬기 {helis}·고정익 {planes}기종={grouped}, 실제 유닛 팔레트={colors}");
                    check(stored.IsStored && !RectOf(stored, out _), "차고 안에서 대기하는 차의 아이콘 없음");

                    // 전체 지도에서도 같은 크기. 구판에도 존재하는 실제 그리기 행렬로 대상을 특정해,
                    // 구판이 그림 API 부재뿐 아니라 실제 입력에서 실패하는지 확인한다.
                    SetCameraProbeView(focus, config.ZoomMaxCellsVisible, 90f);
                    gridRenderer.Refresh();
                    check(RectOf(first, out Rect far) && far.height == UnitLabelHeight,
                        $"{width}×{height} 지도 전체에서도 이름표 높이 {UnitLabelHeight}px");
                    Rect DrawnOrExpected(FireTruck truck)
                    {
                        if (RectOf(truck, out Rect drawn)) return drawn;
                        CameraProbeTruckCenter(truck, out Vector2 pixel);
                        return new Rect(pixel.x - 32f, Screen.height - pixel.y - (UnitIconsVisible ? -UnitLabelHeight * .5f : UnitLabelRaise) - UnitLabelHeight, 64f, UnitLabelHeight);
                    }
                    Rect firstRect = DrawnOrExpected(first);
                    Vector3 startFocus = cameraFocus;
                    Vector2 startPointer = Mouse.current.position.ReadValue();
                    yield return new WaitForEndOfFrame();
                    Color32[] before = SelectionRingTop(firstRect);
                    Vector2 aim = new(firstRect.center.x, firstRect.yMin + 3f);
                    string IconCandidates(Vector2 gui)
                    {
                        var names = new List<string>();
                        foreach (Unit u in subjects)
                            if (RectOf(u, out Rect q) && q.Contains(gui)) names.Add($"{u.Name}@{q}");
                        return string.Join(", ", names);
                    }
                    bool stationHit = TryGetStationMapHit(ScreenAt(aim), aim, false, out var aimedStation, out var labelHit);
                    string hits = IconCandidates(aim);
                    yield return GarageMouseFrame(mouse, ScreenAt(aim), MouseButton.Left);
                    string downHits = IconCandidates(aim);
                    Vector3 downFocus = cameraFocus;
                    yield return GarageMouseFrame(mouse, ScreenAt(aim));
                    followTarget = null;
                    check(unitManager.Selected.Count == 1 && unitManager.IsSelected(first),
                        $"{width}×{height} 모델 바깥의 아이콘 윗부분 클릭으로 해당 차량 선택");
                    if (!unitManager.IsSelected(first))
                        Debug.Log($"[아이콘 클릭 진단] 화면={width}x{height} 점={aim} 아이콘=[{hits}] 대상={first.Name} " +
                            $"선택={string.Join(", ", unitManager.Selected)} 기지히트={stationHit} 기지={aimedStation?.Cell} " +
                            $"이름표={labelHit} HUD차단={BlocksFieldHudPointer(aim)} 열린패널={openedStation} " +
                            $"초기 포인터={startPointer} 초점={startFocus} 누름초점={downFocus} 누름표식=[{downHits}]");
                    yield return new WaitForEndOfFrame();
                    Color32[] after = SelectionRingTop(DrawnOrExpected(first));
                    // 6칸 × 3줄 — 세로줄마다 셋 중 하나라도 바뀌면 센다(후처리 뒤 얇은 선이 1px 어긋나도 원이 있으면 잡힌다).
                    int columns = before.Length / 3, changed = 0;
                    for (int column = 0; column < columns; column++)
                        for (int row = 0; row < 3; row++)
                        {
                            int i = row * columns + column;
                            if (Mathf.Abs(before[i].r - after[i].r) + Mathf.Abs(before[i].g - after[i].g) +
                                Mathf.Abs(before[i].b - after[i].b) > 40) { changed++; break; }
                        }
                    check(changed >= columns / 2,
                        $"{width}×{height} 선택 직후 이름표 윗변(밝게 뒤집힘 · 파란 테두리 · 2026-12-16)에서 색이 바뀐 세로줄 {changed}/{columns}");

                    // 같은 높이에 실제 메시를 놓고 아이콘 중앙만 가로지르는 가는 박스를 긋는다.
                    SetCameraProbeView(focus, 96f, 0f);
                    bool placement = TryGetGridPoint(new Vector2(width * .46f, height * .52f), out Vector2 point1);
                    placement &= TryGetGridPoint(new Vector2(width * .55f, height * .52f), out Vector2 point2);
                    check(placement, "드래그 표본 두 차량의 실제 지도 좌표 확보");
                    if (!placement) yield break;
                    first.Position = point1; second.Position = point2;
                    gridRenderer.Refresh();
                    yield return null;
                    Rect a = DrawnOrExpected(first), b = DrawnOrExpected(second);
                    Vector2 low = Vector2.Min(a.center, b.center) - Vector2.one * 3f;
                    Vector2 high = Vector2.Max(a.center, b.center) + Vector2.one * 3f;
                    unitManager.SelectOnly(null);
                    yield return GarageMouseFrame(mouse, ScreenAt(low), MouseButton.Left);
                    yield return GarageMouseFrame(mouse, ScreenAt(high), MouseButton.Left);
                    yield return GarageMouseFrame(mouse, ScreenAt(high));
                    followTarget = null;
                    check(unitManager.IsSelected(first) && unitManager.IsSelected(second) && !unitManager.IsSelected(stored),
                        $"{width}×{height} 아이콘 중앙을 지나는 화면 드래그가 보이는 두 차량을 선택");

                    second.Position = first.Position;
                    unitManager.SelectOnly(null);
                    SetCameraProbeView(focus, 96f, 0f);
                    gridRenderer.Refresh();
                    yield return null;
                    a = DrawnOrExpected(first); b = DrawnOrExpected(second);
                    Vector2 common = new((a.center.x + b.center.x) * .5f, Mathf.Max(a.yMin, b.yMin) + 3f);
                    yield return GarageClick(mouse, ScreenAt(common));
                    followTarget = null;
                    bool firstWasPicked = unitManager.IsSelected(first), secondWasPicked = unitManager.IsSelected(second);
                    yield return GarageClick(mouse, ScreenAt(common));
                    followTarget = null;
                    check(a.Contains(common) && b.Contains(common) && (firstWasPicked ^ secondWasPicked) &&
                        (firstWasPicked ? unitManager.IsSelected(second) : unitManager.IsSelected(first)),
                        $"{width}×{height} 겹친 아이콘을 두 번 눌러 두 차량을 차례로 선택");

                    // 이름표의 원래 자리로 차를 옮긴다. 표시가 겹치지 않게 조정되더라도 둘 다 클릭할 수 있어야 한다.
                    var hq = unitManager.Station;
                    SetCameraProbeView(hq.Center, 96f, 0f);
                    gridRenderer.Refresh();
                    bool labelReady = TryGetStationLabel(hq, out Rect label, StoredStationLabelWidth);
                    Vector2 labelPoint = ScreenAt(label.center + Vector2.right * 30f);
                    float iconLift = UnitIconsVisible ? 0f : UnitLabelRaise + UnitLabelHeight * .5f;   // 이름표 가운데가 몸통 화면 점에서 올라간 높이(먼 줌은 0 — 이름표 가운데가 몸통 점)
                    if (labelReady && TryGetGridPoint(labelPoint - Vector2.up * iconLift, out Vector2 standing))
                    {
                        first.Position = standing;
                        gridRenderer.Refresh();
                        yield return null;
                        bool projected = CameraProbeTruckCenter(first, out Vector2 model);
                        Vector2 iconCenter = model + Vector2.up * iconLift;
                        bool overlap = label.Contains(ScreenAt(iconCenter)) && Vector2.Distance(iconCenter, labelPoint) < 12f;
                        unitManager.SelectOnly(null);
                        bool arranged = TryGetStationLabel(hq, out Rect current, StoredStationLabelWidth) &&
                            RectOf(first, out Rect vehicle) && !current.Overlaps(vehicle);
                        yield return GarageClick(mouse, ScreenAt(current.center));
                        check(projected && overlap && arranged && openedStation == 0 && !unitManager.IsSelected(first),
                            $"{width}×{height} 본부 이름표와 아이콘이 겹칠 위치에서 두 표시를 분리하고 이름표 클릭은 본부를 엶 " +
                            $"(실제모델 {projected}, 원래 중첩 {overlap}, 재배치 {arranged}, 패널 {openedStation})");
                        CloseHudStation();
                    }
                    else check(false, "본부 이름표에 겹치는 아이콘 표본 확보");
                }
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = background;
            }
        }

        /// <summary>선택 원 맨 위 고리 줄(가운데 14px · 2026-12-14 선택 표시가 아이콘 네모 테두리에서 얇은 원으로 바뀌었다).</summary>
        private static Color32[] SelectionRingTop(Rect icon) =>
            IconTopBorder(new Rect(icon.x, SelectionRingTopY(icon), icon.width, icon.height), rows: 3);

        private static Color32[] IconTopBorder(Rect gui, int rows = 1)
        {
            const int count = 6;
            var pixels = new Texture2D(count, rows, TextureFormat.RGB24, false);
            int x = Mathf.Clamp(Mathf.RoundToInt(gui.center.x) - count / 2, 0, Screen.width - count);
            int y = Mathf.Clamp(Screen.height - Mathf.CeilToInt(gui.yMin) - 1 - rows / 2, 0, Screen.height - rows);
            pixels.ReadPixels(new Rect(x, y, count, rows), 0, 0);
            pixels.Apply();
            Color32[] row = pixels.GetPixels32();
            Destroy(pixels);
            return row;
        }
    }
}
