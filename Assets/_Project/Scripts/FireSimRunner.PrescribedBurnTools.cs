using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const int MaxBurnBrushRadius = 5;
        private readonly List<Vector2Int> burnBrushCells = new();
        private readonly HashSet<Vector2Int> burnBrushSet = new();
        private readonly HashSet<Vector2Int> erasableBurnCells = new();
        private Vector2Int burnStartCell;
        private Vector2Int burnBrushPrevious;
        private int burnBrushRadius = 1;
        private bool burnUseRange;
        private bool burnRemove;

        private Rect PrescribedBurnToolsRect()
        {
            if (!InWinter || hudOrder != HudOrder.PrescribedBurn || shopOpen) return default;
            const float width = 494f;
            Rect guide = GuidancePanelRect();
            float left = guide.width > 0f ? guide.xMax + HudGap : HudGap;
            float right = openedStation >= 0 && !messageArchiveOpen ? HudStationRect.xMin - HudGap : Screen.width - HudGap;
            if (right - left < width) right = Screen.width - HudGap;
            float actualWidth = Mathf.Min(width, right - left);
            return new Rect(right - actualWidth, HudBottomRect.yMin - 39f, actualWidth, 34f);
        }

        private void DrawPrescribedBurnTools()
        {
            Rect box = PrescribedBurnToolsRect();
            if (box.width <= 0f) return;
            HudBackground(box);
            Rect inner = HudInset(box, 4f);
            const float sizeControlsWidth = 112f;
            const float sizeButtonWidth = 28f;
            Rect tools = new(inner.x, inner.y, inner.width - sizeControlsWidth - 3f, inner.height);
            Rect decrease = new(inner.xMax - sizeControlsWidth, inner.y, sizeButtonWidth, inner.height);
            Rect radius = new(decrease.xMax, inner.y, sizeControlsWidth - 2f * sizeButtonWidth, inner.height);
            Rect increase = new(radius.xMax, inner.y, sizeButtonWidth, inner.height);
            if (HudButton(HudColumn(tools, 0, 4, 3f), burnUseRange ? "붓 · I" : "✓ 붓 · I")) SetBurnTool(range: false, burnRemove);
            if (HudButton(HudColumn(tools, 1, 4, 3f), burnUseRange ? "✓ 범위 · O" : "범위 · O")) SetBurnTool(range: true, burnRemove);
            if (HudButton(HudColumn(tools, 2, 4, 3f), burnRemove ? "추가 · U" : "✓ 추가 · U")) SetBurnTool(burnUseRange, remove: false);
            if (HudButton(HudColumn(tools, 3, 4, 3f), burnRemove ? "✓ 빼기 · J" : "빼기 · J")) SetBurnTool(burnUseRange, remove: true);
            if (HudButton(decrease, "−", !burnUseRange && burnBrushRadius > 1)) ChangeBurnBrushRadius(-1);
            HudLabel(radius, $"반경 {burnBrushRadius}");
            if (HudButton(increase, "+", !burnUseRange && burnBrushRadius < MaxBurnBrushRadius)) ChangeBurnBrushRadius(1);
        }

        private void HandlePrescribedBurnToolKeys(Keyboard keyboard)
        {
            if (keyboard.iKey.wasPressedThisFrame) SetBurnTool(range: false, burnRemove);
            if (keyboard.oKey.wasPressedThisFrame) SetBurnTool(range: true, burnRemove);
            if (keyboard.uKey.wasPressedThisFrame) SetBurnTool(burnUseRange, remove: false);
            if (keyboard.jKey.wasPressedThisFrame) SetBurnTool(burnUseRange, remove: true);
            if (burnUseRange) return;
            if (keyboard.numpadMinusKey.wasPressedThisFrame) ChangeBurnBrushRadius(-1);
            if (keyboard.numpadPlusKey.wasPressedThisFrame) ChangeBurnBrushRadius(1);
        }

        private void SetBurnTool(bool range, bool remove)
        {
            if (burnUseRange == range && burnRemove == remove) return;
            ResetMapPointer();
            burnUseRange = range;
            burnRemove = remove;
        }

        private void ChangeBurnBrushRadius(int amount)
        {
            int size = Mathf.Clamp(burnBrushRadius + amount, 1, MaxBurnBrushRadius);
            if (size == burnBrushRadius) return;
            ResetMapPointer();
            burnBrushRadius = size;
        }

        private CrewSquad SelectedBurnCrew()
        {
            foreach (Unit unit in unitManager.Selected)
                if (unit is CrewSquad { Lost: false, IsTraining: false } crew) return crew;
            return null;
        }

        private void BeginPrescribedBurnOrder()
        {
            if (!InWinter || shopOpen) return;
            if (hudOrder == HudOrder.PrescribedBurn && winterTutorialStep != WinterTutorialStep.BurnTool)
            {
                SetHudOrder(HudOrder.None);
                return;
            }
            if (SelectedBurnCrew() == null)
            {
                ShowShellToast("계획 소각을 맡길 대원 분대를 선택하세요.", error: true);
                return;
            }
            SetHudOrder(HudOrder.PrescribedBurn);
            ShowShellToast("붓이나 범위를 골라 왼쪽 버튼으로 끌면 소각 계획을 편집합니다.");
            AdvanceWinterTutorial(WinterTutorialStep.BurnTool);
        }

        private void CollectBurnCell(Vector2Int cell)
        {
            if ((burnRemove ? erasableBurnCells.Contains(cell) : grid.CanPrescribedBurn(cell)) && burnBrushSet.Add(cell))
                burnBrushCells.Add(cell);
        }

        private void PaintBurnBrush(Vector2Int center)
        {
            int radius = burnBrushRadius;
            for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
                if (x * x + y * y <= radius * radius) CollectBurnCell(center + new Vector2Int(x, y));
        }

        private RectInt BurnRange(Vector2Int start, Vector2Int end)
        {
            Vector2Int min = Vector2Int.Max(Vector2Int.zero, Vector2Int.Min(start, end));
            Vector2Int max = Vector2Int.Min(new Vector2Int(grid.Width, grid.Height), Vector2Int.Max(start, end) + Vector2Int.one);
            return new RectInt(min, Vector2Int.Max(Vector2Int.zero, max - min));
        }

        private void ApplyPrescribedBurnTool(Mouse mouse, Vector2Int cell)
        {
            if (mouse.leftButton.wasPressedThisFrame)
            {
                leftDragging = true;
                burnStartCell = burnBrushPrevious = cell;
                if (burnRemove && SelectedBurnCrew() is CrewSquad crew && crew.HasPrescribedBurnPlan)
                    for (int i = crew.PlanIndex; i < crew.PlannedCells.Count; i++) erasableBurnCells.Add(crew.PlannedCells[i]);
                if (!burnUseRange) PaintBurnBrush(cell);
            }

            gridRenderer.PrescribedBurnRemoving = burnRemove;
            if (burnUseRange)
                gridRenderer.PrescribedBurnRange = BurnRange(leftDragging ? burnStartCell : cell, cell);
            else
                gridRenderer.PrescribedBurnCursor = (cell, burnBrushRadius);
            if (!leftDragging) return;

            if (!burnUseRange)
            {
                if (cell != burnBrushPrevious)
                {
                    foreach (Vector2Int center in LineCells(burnBrushPrevious, cell)) PaintBurnBrush(center);
                    burnBrushPrevious = cell;
                }
                gridRenderer.PrescribedBurnPreview = burnBrushCells;
            }
            if (!mouse.leftButton.wasReleasedThisFrame) return;

            if (burnUseRange)
                foreach (Vector2Int candidate in BurnRange(burnStartCell, cell).allPositionsWithin)
                    CollectBurnCell(candidate);
            bool changed = session.TryEditPrescribedBurn(burnBrushCells, burnRemove, out string message);
            ShowShellToast(message, error: !changed);
            if (changed)
            {
                NotifyCommandIssued();
                if (!burnRemove) AdvanceWinterTutorial(WinterTutorialStep.PlanBurn);
            }
            leftDragging = false;
            ClearPrescribedBurnGesture();
        }

        private void HidePrescribedBurnCursor()
        {
            gridRenderer.PrescribedBurnCursor = null;
            gridRenderer.PrescribedBurnRange = null;
        }

        private void ClearPrescribedBurnGesture()
        {
            HidePrescribedBurnCursor();
            gridRenderer.PrescribedBurnPreview = null;
            burnBrushCells.Clear();
            burnBrushSet.Clear();
            erasableBurnCells.Clear();
        }
    }
}
