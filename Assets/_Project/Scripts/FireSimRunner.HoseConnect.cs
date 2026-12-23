using System.Collections.Generic;
using System.Linq;
using Bushfire.Render;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    /// <summary>
    /// 호스 직접 연결(2026-12-23 · claude/railway · 사람 결정).
    ///   ㉮ 소화전 왼쪽 클릭 → 30m 원 · 연결할 차는 초록 테두리 → 누르면 연결.
    ///   ㉯ 소방차 · 급수차를 고르고 「급수」(V) → 30m 원 · 사다리차 · 소방차를 누르면 대줌 · 소화전을 누르면 받음.
    ///   이어진 상대(노란 테두리)를 다시 누르면 끊는다. 우클릭 · Esc로 취소. 원은 연결 뒤에도 남는다.
    /// </summary>
    public partial class FireSimRunner
    {
        private enum HoseMode { None, Hydrant, Supply }
        private HoseMode hoseMode;
        private WaterPoint hoseHydrant;
        /// <summary>소화전 점을 누를 수 있는 거리(화면 픽셀).</summary>
        private const float HydrantPickPixels = 13f;
        private readonly List<FireTruck> hoseSources = new();

        internal bool HoseConnecting => hoseMode != HoseMode.None;
        internal bool SupplyConnecting => hoseMode == HoseMode.Supply;
        internal WaterPoint ConnectingHydrant => hoseMode == HoseMode.Hydrant ? hoseHydrant : null;

        /// <summary>고른 차 중 물을 대줄 수 있는 차(일반 소방차 · 급수차).</summary>
        private List<FireTruck> HoseSources()
        {
            hoseSources.Clear();
            foreach (Unit unit in unitManager.Selected)
                if (unit is FireTruck { Lost: false, IsStored: false, IsTraining: false } truck && truck is not LadderTruck)
                    hoseSources.Add(truck);
            return hoseSources;
        }

        /// <summary>「급수」(V) — 연결 모드를 켜고 끈다.</summary>
        internal void ToggleSupplyConnect()
        {
            if (hoseMode == HoseMode.Supply) { CancelHoseMode(); return; }
            if (!grid.CityControls || HoseSources().Count == 0) { ShowShellToast("소방차나 급수차를 고르고 누르세요"); return; }
            SetHudOrder(HudOrder.None);
            hoseMode = HoseMode.Supply;
            hoseHydrant = null;
        }

        internal void StartHydrantConnect(WaterPoint point)
        {
            if (point == null) return;
            if (UnitManager.IsOnFire(grid, point.Cell)) { ShowShellToast("불타는 자리의 소화전은 못 씁니다", error: true); return; }
            SetHudOrder(HudOrder.None);
            hoseMode = HoseMode.Hydrant;
            hoseHydrant = point;
        }

        internal void CancelHoseMode()
        {
            hoseMode = HoseMode.None;
            hoseHydrant = null;
            ResetMapPointer();
        }

        /// <summary>틱마다(그리기 앞) — 고른 차가 없어졌으면 모드를 끝내고, 30m 원을 렌더러에 넘긴다.</summary>
        private void RefreshHoseMode()
        {
            if (gridRenderer == null || unitManager == null) return;
            gridRenderer.HoseRings.Clear();
            if (hoseMode == HoseMode.Supply && HoseSources().Count == 0) CancelHoseMode();
            if (hoseMode == HoseMode.Hydrant && (hoseHydrant == null || !unitManager.WaterPoints.Contains(hoseHydrant))) CancelHoseMode();
            if (hoseMode == HoseMode.Hydrant) gridRenderer.HoseRings.Add((hoseHydrant.Center, config.HydrantConnectCells));
            else if (hoseMode == HoseMode.Supply)
                foreach (FireTruck source in hoseSources) gridRenderer.HoseRings.Add((source.Position, config.LadderSupplyRangeCells));
        }

        /// <summary>왼쪽 클릭(끌지 않음). 참이면 호스가 쓴 클릭이다.</summary>
        internal bool TryHandleHoseClick(Vector2 screen)
        {
            if (grid == null || !grid.CityControls) return false;
            switch (hoseMode)
            {
                case HoseMode.Supply:
                    ClickSupplyTarget(screen);
                    return true;
                case HoseMode.Hydrant:
                    if (TryPickHoseTruck(screen, null, out FireTruck truck)) ClickHydrantTruck(truck);
                    else if (TryPickHydrant(screen, out WaterPoint other)) StartHydrantConnect(other);
                    return true;
                default:
                    if (TryPickUnitIcon(screen, false, out _) || TryPickHoseTruck(screen, null, out _) || !TryPickHydrant(screen, out WaterPoint point)) return false;
                    StartHydrantConnect(point);
                    return true;
            }
        }

        private bool TryPickHoseTruck(Vector2 screen, System.Predicate<FireTruck> accept, out FireTruck picked)
        {
            picked = null;
            float best = float.MaxValue;
            foreach (FireTruck truck in unitManager.HoseTrucks)
                if ((accept == null || accept(truck)) && ScreenDistance(truck, screen) is { } distance && distance < best) { best = distance; picked = truck; }
            return picked != null;
        }

        private void ClickHydrantTruck(FireTruck truck)
        {
            HoseReason reason = unitManager.CheckHydrantHose(grid, truck, hoseHydrant);
            if (reason == HoseReason.Ok && unitManager.ToggleHydrantHose(grid, truck, hoseHydrant, out string message)) ReportUnitOrder(message);
            else if (UnitManager.HoseReasonText(reason) is { Length: > 0 } why) ShowShellToast($"{truck.Name}: {why}", error: true);
        }

        /// <summary>대줄 상대인가 — 사다리차, 또는 고르지 않은 일반 소방차.</summary>
        private bool IsSupplyTargetCandidate(FireTruck truck) => truck is not WaterTender && (truck is LadderTruck || !unitManager.IsSelected(truck));

        private void ClickSupplyTarget(Vector2 screen)
        {
            List<FireTruck> sources = HoseSources();
            if (TryPickLadder(screen, out LadderTruck ladder)) ToggleSources(sources, ladder);
            else if (TryPickHoseTruck(screen, IsSupplyTargetCandidate, out FireTruck target)) ToggleSources(sources, target);
            else if (TryPickHydrant(screen, out WaterPoint point)) ToggleSourcesHydrant(sources, point);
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
            bool any = false;
            foreach (FireTruck source in sources)
            {
                HoseReason reason = unitManager.CheckSupplyHose(grid, source, target);
                if (reason == HoseReason.Ok && unitManager.ToggleSupplyHose(grid, source, target, out string on)) { ReportUnitOrder(on); any = true; }
                else if (failed == HoseReason.Unavailable) failed = reason;
            }
            if (!any && UnitManager.HoseReasonText(failed) is { Length: > 0 } why) ShowShellToast($"{target.Name}: {why}", error: true);
        }

        private void ToggleSourcesHydrant(List<FireTruck> sources, WaterPoint point)
        {
            var connected = sources.FindAll(s => unitManager.IsHydrantConnected(s, point));
            var act = connected.Count > 0 ? connected : sources;
            HoseReason failed = HoseReason.Unavailable;
            bool any = false;
            foreach (FireTruck source in act)
            {
                HoseReason reason = unitManager.CheckHydrantHose(grid, source, point);
                if (reason == HoseReason.Ok && unitManager.ToggleHydrantHose(grid, source, point, out string message)) { ReportUnitOrder(message); any = true; }
                else if (failed == HoseReason.Unavailable) failed = reason;
            }
            if (!any && UnitManager.HoseReasonText(failed) is { Length: > 0 } why) ShowShellToast(why, error: true);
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

        /// <summary>그 소화전 점이 지금 보이나 — 가까운 확대 · 장비를 골라 보이는 점 · 「급수」 중인 차의 30m 안.</summary>
        private bool HydrantDotShown(WaterPoint point)
        {
            if (!point.IsHydrant) return false;
            if (zoomVisibleCells <= config.HydrantDotMaxVisibleCells) return true;
            if (hoseMode == HoseMode.Hydrant && point == hoseHydrant) return true;
            if (hoseMode == HoseMode.Supply)
                foreach (FireTruck source in hoseSources)
                    if (Vector2.Distance(source.Position, point.Center) <= config.HydrantConnectCells) return true;
            if (gridRenderer.LastWaterSourceMarks is { } marks)
                foreach (var mark in marks)
                    if (mark.Hydrant && mark.Cell == point.Cell) return true;
            return false;
        }

        /// <summary>소화전 점의 화면 자리(아래가 0). 카메라 뒤면 거짓.</summary>
        private bool TryHydrantScreen(Vector2 cellCenter, out Vector2 screen)
        {
            float size = config.CellSizeMeters;
            Vector3 at = viewCamera.WorldToScreenPoint(gridRenderer.transform.TransformPoint(
                new Vector3(cellCenter.x * size, gridRenderer.SurfaceHeightAtGrid(cellCenter.x, cellCenter.y) + 1f, cellCenter.y * size)));
            screen = at;
            return at.z > 0f;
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

        /// <summary>검사용 — 지금 모드에서 그 차의 테두리 종류(0 = 없음 · 1 = 초록 · 2 = 회색 · 3 = 노랑)와 마우스 글씨.</summary>
        internal int HoseFrameKind(FireTruck truck, out string note)
        {
            note = null;
            if (hoseMode == HoseMode.None || truck.Lost || truck.IsStored || truck.IsTraining) return 0;
            if (hoseMode == HoseMode.Hydrant)
            {
                if (unitManager.IsHydrantConnected(truck, hoseHydrant)) { note = "클릭: 끊기"; return 3; }
                HoseReason reason = unitManager.CheckHydrantHose(grid, truck, hoseHydrant);
                note = reason == HoseReason.Ok ? "클릭: 소화전 연결" : UnitManager.HoseReasonText(reason);
                return reason == HoseReason.Ok ? 1 : 2;
            }
            if (!IsSupplyTargetCandidate(truck)) return 0;
            HoseReason failed = HoseReason.Unavailable;
            bool able = false;
            foreach (FireTruck source in hoseSources)
            {
                if (unitManager.IsSupplyConnected(source, truck)) { note = "클릭: 끊기"; return 3; }
                HoseReason reason = unitManager.CheckSupplyHose(grid, source, truck);
                if (reason == HoseReason.Ok) able = true;
                else if (failed == HoseReason.Unavailable) failed = reason;
            }
            note = able ? "클릭: 물 대주기" : UnitManager.HoseReasonText(failed);
            return able ? 1 : 2;
        }

        /// <summary>연결 모드의 테두리 · 마우스 글씨 · 위쪽 안내(화면 픽셀).</summary>
        /// <summary>빌드 자체 검사 캡처 전용 — 마우스 없이 이유 글씨를 그리게 포인터 자리를 정한다(평소 null).</summary>
        private Vector2? hosePointerForShot;

        private void DrawHoseOverlay()
        {
            if (hoseMode == HoseMode.None || Event.current.type != EventType.Repaint || viewCamera == null) return;
            FirePalette palette = gridRenderer.Palette;
            Vector2 pointer = hosePointerForShot ?? Event.current.mousePosition;
            string hovered = null;
            foreach (FireTruck truck in unitManager.HoseTrucks)
            {
                int kind = HoseFrameKind(truck, out string note);
                if (kind == 0 || !TryHoseFrame(truck, out Rect rect)) continue;
                DrawFrame(rect, kind == 1 ? palette.HoseOkColor : kind == 3 ? palette.HoseLinkedColor : palette.HoseNoColor, kind == 2 ? 2f : 3f);
                if (rect.Contains(pointer)) hovered = note;
            }
            // 고른 차가 받고 있는 소화전 · 연결하는 소화전은 노란 테두리.
            foreach (WaterPoint point in unitManager.WaterPoints)
            {
                if (!point.IsHydrant) continue;
                bool linked = hoseMode == HoseMode.Hydrant ? point == hoseHydrant
                    : hoseSources.Exists(s => unitManager.IsHydrantConnected(s, point));
                if (!linked || !TryHydrantScreen(point.Center, out Vector2 at)) continue;
                DrawFrame(new Rect(at.x - 10f, Screen.height - at.y - 10f, 20f, 20f), palette.HoseLinkedColor, 2f);
            }
            using var scale = new UiScaleScope(true);
            string hint = hoseMode == HoseMode.Hydrant ? "소화전 연결 — 차를 누르세요 · 우클릭 · Esc 취소"
                : "급수 — 사다리차 · 소방차 · 소화전을 누르세요 · 우클릭 · Esc 취소";
            float width = Mathf.Ceil(UiStyle(UiFont).CalcSize(new GUIContent(hint)).x) + 24f;
            var box = new Rect((UiW - width) * .5f, HudTopRect.yMax + 8f, width, 30f);
            DrawFlat(box, new Color(.05f, .08f, .12f, .92f));
            UiLabel(box, hint, Color.white, UiFont, TextAnchor.MiddleCenter);
            if (hovered != null) DrawPointerNote(hovered, UiFromScreen(pointer), above: false);
        }
    }
}
