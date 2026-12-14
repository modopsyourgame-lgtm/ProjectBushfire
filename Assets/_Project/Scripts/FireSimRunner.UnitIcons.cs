using System.Collections.Generic;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private const float UnitIconSize = 24f;
        private const float UnitIconShowCells = 72f, UnitIconHideCells = 64f;
        private bool UnitIconsVisible { get; set; }
        private readonly Dictionary<Unit, Rect> unitIconRects = new();

        private void UpdateUnitIconVisibility(float cells)
        {
            if (cells >= UnitIconShowCells) UnitIconsVisible = true;
            else if (cells <= UnitIconHideCells) UnitIconsVisible = false;
        }

        // Unit markers share the equipment shop's Tabler texture cache. Draw-time tint follows each model.
        private Texture2D UnitIconTexture(Unit unit)
        {
            string file = unit switch
            {
                FireTruck => "truck.png",
                Bulldozer => "bulldozer.png",
                CrewSquad => "helmet.png",
                Aircraft { Kind: AircraftKind.LightHeli or AircraftKind.MediumHeli } => "helicopter.png",
                Aircraft => "plane.png",
                _ => null,
            };
            return file != null ? EquipmentIcon(file, 255) : null;
        }

        private Color32 UnitIconColor(Unit unit) => unit switch
        {
            FireTruck => gridRenderer.Palette.FireTruckColor,
            Bulldozer => gridRenderer.Palette.BulldozerColor,
            CrewSquad => gridRenderer.Palette.CrewSquadColor,
            Aircraft { IsScooper: true } => gridRenderer.Palette.ScooperColor,
            _ => gridRenderer.Palette.AircraftColor,
        };

        private void LayoutUnitIcons(Rect area)
        {
            unitIconRects.Clear();
            if (!UnitIconsVisible || ShellBlocksGame || (shopOpen && !ManagingStations)) return;
            int hudObstacles = labelObstacles.Count;
            foreach (Unit unit in unitManager.Units)
            {
                if (!TryUnitScreenPoint(unit, out Vector2 body) || UnitIconTexture(unit) == null) continue;
                Rect icon = new(body.x - UnitIconSize * .5f, Screen.height - body.y - UnitIconSize, UnitIconSize, UnitIconSize);
                if (icon.xMin < area.xMin || icon.xMax > area.xMax || icon.yMin < area.yMin || icon.yMax > area.yMax)
                    continue;
                bool blocked = false;
                for (int i = 0; i < hudObstacles; i++)
                    if (icon.Overlaps(labelObstacles[i])) { blocked = true; break; }
                if (blocked) continue;
                unitIconRects.Add(unit, icon);
                // A station name can move around its vehicles. Two vehicles at the same spot remain together.
                labelObstacles.Add(icon);
            }
        }

        private bool TryUnitIconRect(Unit unit, out Rect rect)
        {
            rect = default;
            if (!UnitIconsVisible || unit == null || unit.Lost || unit is FireTruck { IsStored: true }) return false;
            LayoutStationLabels();
            return unitIconRects.TryGetValue(unit, out rect);
        }

        private static bool UnitIconContains(Rect icon, Vector2 pointer) =>
            pointer.x >= icon.xMin && pointer.x < icon.xMax && pointer.y >= icon.yMin &&
            pointer.y <= icon.yMax + .5f;

        private bool TryPickUnitIcon(Vector2 screen, bool trucksOnly, out Unit picked)
        {
            picked = null;
            if (!UnitIconsVisible) return false;
            Vector2 gui = new(screen.x, Screen.height - screen.y);
            Unit current = unitManager.Selected.Count == 1 ? unitManager.Selected[0] : null;
            if (trucksOnly && stationSelectedTruck >= 0 && stationSelectedTruck < unitManager.Trucks.Count)
                current = unitManager.Trucks[stationSelectedTruck];
            bool afterCurrent = false;
            foreach (Unit unit in unitManager.Units)
            {
                if (trucksOnly && unit is not FireTruck) continue;
                // The icon's bottom is anchored to the model center. Include that edge and screen-pixel rounding.
                if (!TryUnitIconRect(unit, out Rect rect) || !UnitIconContains(rect, gui)) continue;
                if (afterCurrent) { picked = unit; return true; }
                picked ??= unit;
                afterCurrent = unit == current;
            }
            return picked != null;
        }

        private void DrawUnitIcons()
        {
            if (!UnitIconsVisible || Event.current.type != EventType.Repaint) return;
            LayoutStationLabels();
            Color saved = GUI.color;
            foreach (var entry in unitIconRects)
                if (!unitManager.IsSelected(entry.Key)) DrawIcon(entry.Key, entry.Value);
            // Keep the chosen vehicle and its frame visible even when several share one position.
            foreach (Unit unit in unitManager.Selected)
                if (unitIconRects.TryGetValue(unit, out Rect rect))
                {
                    DrawIcon(unit, rect);
                    DrawSelectionRing(rect, gridRenderer.Palette.RangeRingColor);   // 얇은 원(2026-12-14 — 전에는 네모 틀)
                }
            GUI.color = saved;

            void DrawIcon(Unit unit, Rect rect)
            {
                GUI.color = UnitIconColor(unit);
                GUI.DrawTexture(rect, UnitIconTexture(unit), ScaleMode.ScaleToFit, true);
            }
        }
    }
}
