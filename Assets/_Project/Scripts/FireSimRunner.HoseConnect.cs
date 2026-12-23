using System.Collections.Generic;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 호스 직접 연결(2026-12-23 · claude/railway) · <b>차를 기준으로만</b>(2026-12-23 claude/crew-entry · 사람 결정).
    ///   ㉮ 일반 소방차 · 급수차 · 사다리차를 고르고 멈춰 있으면 30m 원 — 소화전을 왼쪽 클릭하면 바로 연결 · 연결된 소화전을 다시 클릭하면 끊기.
    ///      고른 차 없이 소화전만 누르면 아무 일도 없다.
    ///   ㉯ 다른 차에 물을 대주는 것은 「급수」(V) → 상대 차를 클릭(왼쪽 클릭은 차 선택과 겹친다). V 중에도 소화전을 누를 수 있다.
    /// 연결이 안 되면 커서 옆에 2초 동안 까닭 — 건물에 막혔으면 차 → 상대 빨간 점선과 막힌 자리 X.
    /// </summary>
    public partial class FireSimRunner
    {
        private bool hoseSupplyMode;
        /// <summary>소화전 점을 누를 수 있는 거리(화면 픽셀).</summary>
        private const float HydrantPickPixels = 13f;
        private const float HoseFailSeconds = 2f;
        private readonly List<FireTruck> hoseSources = new();
        private readonly List<FireTruck> hydrantSources = new();

        // 못 이은 까닭(2초) — 커서 옆 글씨 · 막혔으면 점선과 X.
        private string hoseFailText;
        private float hoseFailUntil;
        private Vector2 hoseFailFrom, hoseFailTo;
        private Vector2? hoseFailBlock;

        internal bool SupplyConnecting => hoseSupplyMode;
        internal bool HoseConnecting => hoseSupplyMode;
        /// <summary>검사용 — 지금 뜬 「못 잇는 까닭」(2초가 지나면 null).</summary>
        internal string HoseFailText => Time.unscaledTime < hoseFailUntil ? hoseFailText : null;
        /// <summary>검사용 — 지금 점선 · X를 그리는 막힌 자리.</summary>
        internal Vector2? HoseFailBlockPoint => Time.unscaledTime < hoseFailUntil ? hoseFailBlock : null;

        /// <summary>고른 차 중 물을 대줄 수 있는 차(일반 소방차 · 급수차).</summary>
        private List<FireTruck> HoseSources()
        {
            hoseSources.Clear();
            foreach (Unit unit in unitManager.Selected)
                if (unit is FireTruck { Lost: false, IsStored: false, IsTraining: false } truck && truck is not LadderTruck)
                    hoseSources.Add(truck);
            return hoseSources;
        }

        /// <summary>고른 차 중 소화전에 이을 수 있는 차(일반 · 급수차 · 사다리차).</summary>
        private List<FireTruck> HydrantSources()
        {
            unitManager.SelectedHoseTrucks(hydrantSources);
            return hydrantSources;
        }

        /// <summary>「급수」(V) — 연결 모드를 켜고 끈다.</summary>
        internal void ToggleSupplyConnect()
        {
            if (hoseSupplyMode) { CancelHoseMode(); return; }
            if (!grid.CityControls || HoseSources().Count == 0) { ShowShellToast("소방차나 급수차를 고르고 누르세요"); return; }
            SetHudOrder(HudOrder.None);
            hoseSupplyMode = true;
        }

        internal void CancelHoseMode()
        {
            hoseSupplyMode = false;
            ResetMapPointer();
        }

        /// <summary>틱마다(그리기 앞) — 고른 차가 없어졌으면 모드를 끝내고, 30m 원을 렌더러에 넘긴다(급수차 노란 원은 렌더러가 따로 그린다).</summary>
        private void RefreshHoseMode()
        {
            if (gridRenderer == null || unitManager == null) return;
            gridRenderer.HoseRings.Clear();
            if (grid == null || !grid.CityControls) return;
            if (hoseSupplyMode && HoseSources().Count == 0) CancelHoseMode();
            if (hoseSupplyMode)
                foreach (FireTruck source in hoseSources) AddHoseRing(source, config.LadderSupplyRangeCells);
            else
                foreach (FireTruck source in HydrantSources())
                    if (!source.HoseMoving) AddHoseRing(source, config.HydrantConnectCells);
        }

        private void AddHoseRing(FireTruck source, float radius)
        {
            if (!source.TenderRangeShown) gridRenderer.HoseRings.Add((source.Position, radius));   // 급수차는 노란 원이 이미 있다
        }

        /// <summary>왼쪽 클릭(끌지 않음). 참이면 호스가 쓴 클릭이다.</summary>
        internal bool TryHandleHoseClick(Vector2 screen)
        {
            if (grid == null || !grid.CityControls) return false;
            if (hoseSupplyMode)
            {
                ClickSupplyTarget(screen);
                return true;
            }
            List<FireTruck> sources = HydrantSources();
            if (sources.Count == 0 || !TryPickHydrant(screen, out WaterPoint point)) return false;   // 차를 안 골랐으면 소화전 클릭은 아무 일도 아니다
            // 커서 밑에 고르지 않은 장비가 있으면 그 장비를 고르려는 클릭이다(고른 차 자신의 몸 · 이름표 위의 점은 소화전).
            if (TryPickHoseTruck(screen, t => !unitManager.IsSelected(t), out _)) return false;
            if (TryPickUnitIcon(screen, false, out Unit icon) && !unitManager.IsSelected(icon)) return false;
            ClickSelectedHydrant(point);
            return true;
        }

        private bool TryPickHoseTruck(Vector2 screen, System.Predicate<FireTruck> accept, out FireTruck picked)
        {
            picked = null;
            float best = float.MaxValue;
            foreach (FireTruck truck in unitManager.HoseTrucks)
                if ((accept == null || accept(truck)) && ScreenDistance(truck, screen) is { } distance && distance < best) { best = distance; picked = truck; }
            return picked != null;
        }

        /// <summary>대줄 상대인가 — 사다리차, 또는 고르지 않은 일반 소방차.</summary>
        private bool IsSupplyTargetCandidate(FireTruck truck) => truck is not WaterTender && (truck is LadderTruck || !unitManager.IsSelected(truck));

        private void ClickSupplyTarget(Vector2 screen)
        {
            List<FireTruck> sources = HoseSources();
            if (TryPickLadder(screen, out LadderTruck ladder)) ToggleSources(sources, ladder);
            else if (TryPickHoseTruck(screen, IsSupplyTargetCandidate, out FireTruck target)) ToggleSources(sources, target);
            else if (TryPickHydrant(screen, out WaterPoint point)) ClickSelectedHydrant(point);
        }

        /// <summary>상대에게 이어진 차가 있으면 그 호스를 끊고, 없으면 이을 수 있는 차를 가까운 순서로 모두 잇는다.</summary>
        private void ToggleSources(List<FireTruck> sources, FireTruck target)
        {
            var connected = sources.FindAll(s => unitManager.IsSupplyConnected(s, target));
            if (connected.Count > 0)
            {
                foreach (FireTruck source in connected)
                    if (unitManager.ToggleSupplyHose(grid, source, target, out string off)) ReportUnitOrder(off);
                return;
            }
            sources.Sort((a, b) => (a.Position - target.Position).sqrMagnitude.CompareTo((b.Position - target.Position).sqrMagnitude));
            HoseReason failed = HoseReason.Unavailable;
            FireTruck failedSource = null;
            bool any = false;
            foreach (FireTruck source in sources)
            {
                HoseReason reason = unitManager.CheckSupplyHose(grid, source, target);
                if (reason == HoseReason.Ok && unitManager.ToggleSupplyHose(grid, source, target, out string on)) { ReportUnitOrder(on); any = true; }
                else if (failed == HoseReason.Unavailable) { failed = reason; failedSource = source; }
            }
            if (!any && failedSource != null)
                ShowHoseFail(failed, UnitTypeName(target), failedSource.Position, target.Position,
                    target is LadderTruck ? config.LadderSupplyRangeCells : config.TenderHoseCells);
        }

        /// <summary>규칙은 <see cref="UnitManager.ClickHydrant"/> — 여기는 알림과 「못 잇는 까닭」만.</summary>
        private void ClickSelectedHydrant(WaterPoint point)
        {
            var messages = new List<string>();
            if (!unitManager.ClickHydrant(grid, point, messages, out HoseReason failed, out FireTruck source)) return;
            foreach (string message in messages) ReportUnitOrder(message);
            if (messages.Count > 0 || source == null) return;
            if (UnitManager.IsOnFire(grid, point.Cell)) ShowShellToast("불타는 자리의 소화전은 못 씁니다", error: true);
            else ShowHoseFail(failed, "소화전", source.Position, point.Center, config.HydrantConnectCells);
        }

        private void ShowHoseFail(HoseReason reason, string targetName, Vector2 from, Vector2 to, float range)
        {
            string text = unitManager.HoseRefusalText(reason, targetName, Vector2.Distance(from, to), range);
            if (text.Length == 0) return;
            hoseFailText = text;
            hoseFailUntil = Time.unscaledTime + HoseFailSeconds;
            hoseFailFrom = from;
            hoseFailTo = to;
            hoseFailBlock = reason == HoseReason.Blocked && grid.TryFindSightBlock(from, to, null, out Vector2 hit) ? hit : null;
        }

        /// <summary>실행기 · 검사용 — 그 차에서 지금 이을 수 있는 가장 가까운 소화전에 잇는다(직접 누른 것과 같은 길).</summary>
        private bool ConnectNearestHydrant(FireTruck truck)
        {
            WaterPoint best = null;
            float bestSq = float.MaxValue;
            foreach (WaterPoint point in unitManager.WaterPoints)
            {
                if (!point.IsHydrant || unitManager.CheckHydrantHose(grid, truck, point) != HoseReason.Ok) continue;
                float d = (point.Center - truck.Position).sqrMagnitude;
                if (d >= bestSq) continue;
                bestSq = d;
                best = point;
            }
            return best != null && !unitManager.IsHydrantConnected(truck, best) && unitManager.ToggleHydrantHose(grid, truck, best, out _);
        }

        // ── 소화전 점 ──

        /// <summary>그 소화전 점이 지금 보이나 — 가까운 확대 · 장비를 골라 보이는 점 · 고른 차의 30m 안 · 고른 차가 이어 둔 것.</summary>
        private bool HydrantDotShown(WaterPoint point)
        {
            if (!point.IsHydrant) return false;
            if (zoomVisibleCells <= config.HydrantDotMaxVisibleCells) return true;
            foreach (FireTruck source in hoseSupplyMode ? HoseSources() : HydrantSources())
                if (Vector2.Distance(source.Position, point.Center) <= config.HydrantConnectCells || unitManager.IsHydrantConnected(source, point)) return true;
            if (gridRenderer.LastWaterSourceMarks is { } marks)
                foreach (var mark in marks)
                    if (mark.Hydrant && mark.Cell == point.Cell) return true;
            return false;
        }

        /// <summary>소화전 점의 화면 자리(아래가 0). 카메라 뒤면 거짓.</summary>
        private bool TryHydrantScreen(Vector2 cellCenter, out Vector2 screen) => TryGridScreen(cellCenter, 1f, out screen);

        /// <summary>격자 점(칸 좌표)을 땅 위 height m의 화면 자리로(아래가 0). 카메라 뒤면 거짓.</summary>
        private bool TryGridScreen(Vector2 at, float height, out Vector2 screen)
        {
            float size = config.CellSizeMeters;
            Vector3 point = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                new Vector3(at.x * size, gridRenderer.SurfaceHeightAtGrid(at.x, at.y) + height, at.y * size)));
            screen = point;
            return point.z > 0f;
        }

        internal bool TryPickHydrant(Vector2 screen, out WaterPoint picked)
        {
            picked = null;
            if (viewCamera == null || !grid.CityControls) return false;
            float best = HydrantPickPixels * HydrantPickPixels;
            foreach (WaterPoint point in unitManager.WaterPoints)
            {
                if (!point.IsHydrant || !HydrantDotShown(point) || !TryHydrantScreen(point.Center, out Vector2 at)) continue;
                float d = (at - screen).sqrMagnitude;
                if (d > best) continue;
                best = d;
                picked = point;
            }
            return picked != null;
        }

        /// <summary>지도 명령이 소화전 점 · 모형을 직접 눌렀나(2026-12-23) — 근처 도로는 그냥 이동이다.</summary>
        private WaterPoint ClickedHydrant(Vector2 screen) => TryPickHydrant(screen, out WaterPoint point) ? point : null;

        // ── 그리기 ──

        /// <summary>차를 두르는 테두리 자리(GUI · 위가 0). 몸이 안 보이면 이름표.</summary>
        private bool TryHoseFrame(FireTruck truck, out Rect rect)
        {
            if (gridRenderer.TryTruckScreenRect(truck, out Rect body) && body.width > 0f)
            {
                rect = new Rect(body.x, Screen.height - body.yMax, body.width, body.height);
                float grow = Mathf.Max(4f, (28f - Mathf.Min(rect.width, rect.height)) * .5f);
                rect = new Rect(rect.x - grow, rect.y - grow, rect.width + grow * 2f, rect.height + grow * 2f);
                return true;
            }
            return TryUnitIconRect(truck, out rect);
        }

        /// <summary>검사용 — 「급수」 중 그 차의 테두리 종류(0 = 없음 · 1 = 초록 · 2 = 회색 · 3 = 노랑)와 마우스 글씨.</summary>
        internal int HoseFrameKind(FireTruck truck, out string note)
        {
            note = null;
            if (!hoseSupplyMode || truck.Lost || truck.IsStored || truck.IsTraining || !IsSupplyTargetCandidate(truck)) return 0;
            HoseReason failed = HoseReason.Unavailable;
            FireTruck failedSource = null;
            bool able = false;
            foreach (FireTruck source in hoseSources)
            {
                if (unitManager.IsSupplyConnected(source, truck)) { note = "클릭: 끊기"; return 3; }
                HoseReason reason = unitManager.CheckSupplyHose(grid, source, truck);
                if (reason == HoseReason.Ok) able = true;
                else if (failed == HoseReason.Unavailable) { failed = reason; failedSource = source; }
            }
            note = able ? "클릭: 물 대주기" : failedSource == null ? "" : unitManager.HoseRefusalText(failed, UnitTypeName(truck),
                Vector2.Distance(failedSource.Position, truck.Position), truck is LadderTruck ? config.LadderSupplyRangeCells : config.TenderHoseCells);
            return able ? 1 : 2;
        }

        /// <summary>빌드 자체 검사 캡처 전용 — 마우스 없이 이유 글씨를 그리게 포인터 자리를 정한다(평소 null).</summary>
        private Vector2? hosePointerForShot;

        /// <summary>연결 테두리 · 마우스 글씨 · 위쪽 안내 · 못 이은 까닭(화면 픽셀).</summary>
        private void DrawHoseOverlay()
        {
            if (Event.current.type != EventType.Repaint || viewCamera == null || grid == null || !grid.CityControls) return;
            FirePalette palette = gridRenderer.Palette;
            Vector2 pointer = hosePointerForShot ?? Event.current.mousePosition;
            string hovered = null;
            if (hoseSupplyMode)
                foreach (FireTruck truck in unitManager.HoseTrucks)
                {
                    int kind = HoseFrameKind(truck, out string note);
                    if (kind == 0 || !TryHoseFrame(truck, out Rect rect)) continue;
                    DrawFrame(rect, kind == 1 ? palette.HoseOkColor : kind == 3 ? palette.HoseLinkedColor : palette.HoseNoColor, kind == 2 ? 2f : 3f);
                    if (rect.Contains(pointer)) hovered = note;
                }
            // 고른 차가 받고 있는 소화전은 노란 테두리(다시 누르면 끊긴다).
            List<FireTruck> receivers = hoseSupplyMode ? HoseSources() : HydrantSources();
            if (receivers.Count > 0)
                foreach (WaterPoint point in unitManager.WaterPoints)
                {
                    if (!point.IsHydrant || !receivers.Exists(s => unitManager.IsHydrantConnected(s, point)) || !TryHydrantScreen(point.Center, out Vector2 at)) continue;
                    DrawFrame(new Rect(at.x - 10f, Screen.height - at.y - 10f, 20f, 20f), palette.HoseLinkedColor, 2f);
                }
            bool failing = HoseFailText != null;
            if (failing && hoseFailBlock is { } hit && TryGridScreen(hoseFailFrom, 1.5f, out Vector2 from) && TryGridScreen(hoseFailTo, 1.5f, out Vector2 to))
            {
                var a = new Vector2(from.x, Screen.height - from.y);
                var b = new Vector2(to.x, Screen.height - to.y);
                DrawDashedLine(a, b, palette.DangerZoneColor, 3f, 9f, 6f);
                if (TryGridScreen(hit, 1.5f, out Vector2 cross))
                {
                    var c = new Vector2(cross.x, Screen.height - cross.y);
                    DrawDashedLine(c + new Vector2(-9f, -9f), c + new Vector2(9f, 9f), palette.DangerZoneColor, 4f, 100f, 0f);
                    DrawDashedLine(c + new Vector2(-9f, 9f), c + new Vector2(9f, -9f), palette.DangerZoneColor, 4f, 100f, 0f);
                }
            }
            using var scale = new UiScaleScope(true);
            if (hoseSupplyMode)
            {
                const string hint = "급수 — 사다리차 · 소방차 · 소화전을 누르세요 · 우클릭 · Esc 취소";
                float width = Mathf.Ceil(UiStyle(UiFont).CalcSize(new GUIContent(hint)).x) + 24f;
                var box = new Rect((UiW - width) * .5f, HudTopRect.yMax + 8f, width, 30f);
                DrawFlat(box, new Color(.05f, .08f, .12f, .92f));
                UiLabel(box, hint, Color.white, UiFont, TextAnchor.MiddleCenter);
            }
            if (failing) DrawPointerNote(hoseFailText, UiFromScreen(pointer), above: false);
            else if (hovered != null) DrawPointerNote(hovered, UiFromScreen(pointer), above: false);
        }

        /// <summary>화면 픽셀 점선(틈 0이면 실선). a · b는 GUI 좌표(위가 0).</summary>
        private void DrawDashedLine(Vector2 a, Vector2 b, Color color, float thickness, float dash, float gap)
        {
            Vector2 d = b - a;
            float length = d.magnitude;
            if (length < 1f) return;
            Matrix4x4 saved = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
            for (float x = 0f; x < length; x += dash + gap)
                DrawFlat(new Rect(a.x + x, a.y - thickness * .5f, Mathf.Min(dash, length - x), thickness), color);
            GUI.matrix = saved;
        }
    }
}
