using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 사다리차 우클릭 = 물 대주기 · 커서 옆 짧은 글씨(2026-12-23 · 사람 결정 · 브랜치 claude/supply-click).
    /// 사다리차는 이름표와 차체 모두 눌리고, 뒤의 건물 · 땅보다 먼저다. 급수차를 골랐으면 일반 소방차도 같다.
    /// </summary>
    public partial class FireSimRunner
    {
        private const float SupplyCursorHeight = 24f;

        /// <summary>마우스가 올라간 소화전 점의 글씨 · 화면 자리(픽셀 · 왼쪽 위 원점) — 점을 그릴 때 정한다.</summary>
        private string hoveredHydrantText;
        private Vector2 hoveredHydrantAt;

        /// <summary>검사용 — 지금 소화전 글씨.</summary>
        internal string HoveredHydrantText => hoveredHydrantText;

        private bool SelectionHasSupplier()
        {
            foreach (Unit unit in unitManager.Selected)
                if (unit is FireTruck { Lost: false } truck && truck is not LadderTruck) return true;
            return false;
        }

        private bool SelectionHas<T>() where T : FireTruck
        {
            foreach (Unit unit in unitManager.Selected)
                if (unit is T { Lost: false }) return true;
            return false;
        }

        private bool SelectionHasPlainTruck()
        {
            foreach (Unit unit in unitManager.Selected)
                if (unit is FireTruck { Lost: false } truck && truck is not LadderTruck and not WaterTender) return true;
            return false;
        }

        /// <summary>화면 점(아래가 0)이 사다리차의 이름표나 차체를 가리키나 — 여럿이면 가운데가 가까운 것.</summary>
        internal bool TryPickLadder(Vector2 screen, out LadderTruck picked)
        {
            picked = null;
            float best = float.MaxValue;
            foreach (LadderTruck ladder in unitManager.LadderTrucks)
                if (ScreenDistance(ladder, screen) is { } distance && distance < best) { best = distance; picked = ladder; }
            return picked != null;
        }

        /// <summary>대주기 대상 — 사다리차가 먼저. 급수차를 골랐으면 고르지 않은 일반 소방차도.</summary>
        internal bool TryPickSupplyTarget(Vector2 screen, out FireTruck picked)
        {
            if (TryPickLadder(screen, out LadderTruck ladder)) { picked = ladder; return true; }
            picked = null;
            if (!SelectionHas<WaterTender>()) return false;
            float best = float.MaxValue;
            foreach (FireTruck truck in unitManager.Trucks)
            {
                if (unitManager.IsSelected(truck)) continue;
                if (ScreenDistance(truck, screen) is { } distance && distance < best) { best = distance; picked = truck; }
            }
            return picked != null;
        }

        /// <summary>화면 점이 그 차의 이름표(0)나 차체(1 + 가운데까지)를 가리키나 — 아니면 null.</summary>
        private float? ScreenDistance(FireTruck truck, Vector2 screen)
        {
            if (truck.Lost || truck.IsStored || truck.IsTraining) return null;
            var gui = new Vector2(screen.x, Screen.height - screen.y);
            if (TryUnitIconRect(truck, out Rect label) && UnitIconContains(label, gui)) return 0f;
            if (gridRenderer.TryTruckScreenRect(truck, out Rect body) && body.Contains(screen)) return 1f + (body.center - screen).sqrMagnitude;
            return null;
        }

        /// <summary>일반 소방차 · 급수차를 고른 채 사다리차(급수차면 일반 소방차도)를 찍었으면 대주기 명령을 내리고 참.</summary>
        private bool TryOrderSupply(Vector2 screen, out string message)
        {
            message = null;
            if (!grid.CityControls || !SelectionHasSupplier() || !TryPickSupplyTarget(screen, out FireTruck target)) return false;
            message = unitManager.CommandAt(grid, Vector2Int.FloorToInt(target.Position), true, out bool dispatched, null, target);
            if (dispatched) AdvanceTutorial(TutorialStep.Dispatch);
            return true;
        }

        /// <summary>커서 옆 글씨 — 사다리차 위 「물 대주기 1/3」 · 「가득 참 · 분사」, 급수차로 소방차 위 「물 대주기」, 불난 건물 위 「분사」. 없으면 null.</summary>
        internal string SupplyCursorText(Vector2 screen)
        {
            if (grid == null || !grid.CityControls || !SelectionHasSupplier()) return null;
            if (TryPickSupplyTarget(screen, out FireTruck target))
            {
                if (target is not LadderTruck ladder) return "물 대주기";
                int slots = config.LadderSupplierSlots;
                // 급수차는 자리가 차도 들어간다(일반 소방차 한 대가 비켜 쏜다).
                bool full = ladder.AssignedSuppliers >= slots && !SelectionHas<WaterTender>();
                return full ? "가득 참 · 분사" : $"물 대주기 {ladder.AssignedSuppliers}/{slots}";
            }
            return SelectionHasPlainTruck() && hasHoveredCell && grid.Buildings?.AtCell(hoveredCell.x, hoveredCell.y) is { IsBurning: true } ? "분사" : null;
        }

        private void DrawSupplyCursor()
        {
            if (Event.current.type != EventType.Repaint) return;
            using var scale = new UiScaleScope(true);
            if (hoveredHydrantText != null) DrawPointerNote(hoveredHydrantText, UiFromScreen(hoveredHydrantAt), above: true);
            if (!hasHoveredCell || sprayAimMode || hoseMode != HoseMode.None || hudOrder is not (HudOrder.None or HudOrder.Point)) return;
            string text = SupplyCursorText(hoveredScreenPosition);
            if (text == null) return;
            DrawPointerNote(text, UiFromScreen(new Vector2(hoveredScreenPosition.x, Screen.height - hoveredScreenPosition.y)), above: false);
        }

        private void DrawPointerNote(string text, Vector2 at, bool above)
        {
            float width = Mathf.Ceil(UiStyle(UiFont).CalcSize(new GUIContent(text)).x) + 16f;
            var box = new Rect(at.x + 14f, above ? at.y - SupplyCursorHeight - 8f : at.y + 10f, width, SupplyCursorHeight);
            if (box.xMax > UiW) box.x = at.x - 8f - width;
            DrawFlat(box, new Color(.05f, .08f, .12f, .92f));
            UiLabel(box, text, Color.white, UiFont, TextAnchor.MiddleCenter);
        }
    }
}
