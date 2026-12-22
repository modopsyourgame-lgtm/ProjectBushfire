using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    /// <summary>
    /// 사다리차 우클릭 = 물 대주기 · 커서 옆 짧은 글씨(2026-12-23 · 사람 결정 · 브랜치 claude/supply-click).
    /// 사다리차는 이름표와 차체 모두 눌리고, 뒤의 건물 · 땅보다 먼저다.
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

        /// <summary>화면 점(아래가 0)이 사다리차의 이름표나 차체를 가리키나 — 여럿이면 가운데가 가까운 것.</summary>
        internal bool TryPickLadder(Vector2 screen, out LadderTruck picked)
        {
            picked = null;
            var gui = new Vector2(screen.x, Screen.height - screen.y);
            float best = float.MaxValue;
            foreach (LadderTruck ladder in unitManager.LadderTrucks)
            {
                if (ladder.Lost || ladder.IsStored || ladder.IsTraining) continue;
                float distance;
                if (TryUnitIconRect(ladder, out Rect label) && UnitIconContains(label, gui)) distance = 0f;
                else if (gridRenderer.TryTruckScreenRect(ladder, out Rect body) && body.Contains(screen)) distance = 1f + (body.center - screen).sqrMagnitude;
                else continue;
                if (distance >= best) continue;
                best = distance;
                picked = ladder;
            }
            return picked != null;
        }

        /// <summary>일반 소방차를 고른 채 사다리차를 찍었으면 대주기 명령을 내리고 참.</summary>
        private bool TryOrderSupply(Vector2 screen, out string message)
        {
            message = null;
            if (!grid.CityControls || !SelectionHasSupplier() || !TryPickLadder(screen, out LadderTruck ladder)) return false;
            message = unitManager.CommandAt(grid, Vector2Int.FloorToInt(ladder.Position), true, out bool dispatched, null, ladder);
            if (dispatched) AdvanceTutorial(TutorialStep.Dispatch);
            return true;
        }

        /// <summary>커서 옆 글씨 — 사다리차 위 「물 대주기 1/3」 · 「가득 참 · 분사」, 불난 건물 위 「분사」. 없으면 null.</summary>
        internal string SupplyCursorText(Vector2 screen)
        {
            if (grid == null || !grid.CityControls || !SelectionHasSupplier()) return null;
            if (TryPickLadder(screen, out LadderTruck ladder))
            {
                int slots = config.LadderSupplierSlots;
                return ladder.AssignedSuppliers >= slots ? "가득 참 · 분사" : $"물 대주기 {ladder.AssignedSuppliers}/{slots}";
            }
            return hasHoveredCell && grid.Buildings?.AtCell(hoveredCell.x, hoveredCell.y) is { IsBurning: true } ? "분사" : null;
        }

        private void DrawSupplyCursor()
        {
            if (Event.current.type != EventType.Repaint) return;
            using var scale = new UiScaleScope(true);
            if (hoveredHydrantText != null) DrawPointerNote(hoveredHydrantText, UiFromScreen(hoveredHydrantAt), above: true);
            if (!hasHoveredCell || sprayAimMode || hudOrder is not (HudOrder.None or HudOrder.Point)) return;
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
