using Bushfire.Diagnostics;
using System.Collections.Generic;
using Bushfire.Sim;
using Bushfire.Units;
using Unity.Profiling;
using UnityEngine;

namespace Bushfire.Render
{
    public partial class FireGridRenderer
    {
        private static readonly ProfilerMarker UnitReadabilityMarker = new("Bushfire.Render.UnitReadability");
        internal const float TreeOcclusionPaddingPixels = 6f;
        private readonly List<TreeScatter.OcclusionTarget> treeReadabilityTargets = new();
        private readonly Dictionary<Unit, TreeScatter.OcclusionTarget> treeUnitBounds = new();
        private readonly Dictionary<Unit, UnitOcclusion> unitOccluders = new();
        private readonly HashSet<Unit> outlinedUnits = new();

        [System.Flags]
        internal enum UnitOcclusion
        {
            None = 0,
            Terrain = 1,
            GroundFire = 2,
            RaisedEffects = 4,
        }

        internal bool UnitReadabilityEnabled { get; set; } = true;
        internal bool ShowOverviewUnitIcons { get; set; }
        internal int OcclusionTargetCount => treeReadabilityTargets.Count;
        internal int DrawnUnitOutlines { get; private set; }
        internal UnitOcclusion OccludersOf(Unit unit) => unitOccluders.TryGetValue(unit, out var value) ? value : UnitOcclusion.None;

        private void DrawUnitReadability()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.Occlusion);
            using var sample = UnitReadabilityMarker.Auto();
            treeReadabilityTargets.Clear();
            unitOccluders.Clear();
            outlinedUnits.Clear();
            DrawnUnitOutlines = 0;
            if (ViewCamera == null) return;
            if (!UnitReadabilityEnabled || ShowOverviewUnitIcons || AnalysisMode || units == null)
            {
                // 가림 외곽선은 끄더라도 선택 · 가리킴 외곽선은 남긴다(먼 줌 아이콘 화면은 아이콘이 알린다).
                outlineColors.Clear();
                if (!ShowOverviewUnitIcons && units != null)
                {
                    treeUnitBounds.Clear();
                    CollectTreeUnitBounds(unitModels.LastGroundDraws);
                    CollectTreeUnitBounds(unitModels.LastAirDraws);
                    MarkSelection();
                }
                else HoveredUnit = null;
                DrawnUnitOutlines = unitModels.DrawOccludedOutlines(outlinedUnits, ViewCamera, outlineColors);
                return;
            }

            treeUnitBounds.Clear();
            CollectTreeUnitBounds(unitModels.LastGroundDraws);
            CollectTreeUnitBounds(unitModels.LastAirDraws);
            MarkSelection();
            foreach (var model in treeUnitBounds.Values)
            {
                Rect rect = model.Pixels;
                if (!rect.Overlaps(ViewCamera.pixelRect)) continue;
                treeReadabilityTargets.Add(new TreeScatter.OcclusionTarget(rect, model.Depth));
            }

            // The model and its selection already share the rendered body center. Using that center also
            // handles the truck's lane offset and aircraft at their actual display altitude.
            foreach (Unit unit in units.Units)
            {
                if (unit.Lost || unit is FireTruck { IsStored: true } || !TryBodyWorldCenter(unit, out Vector3 world))
                    continue;
                Vector3 pixel = ViewCamera.WorldToScreenPoint(world);
                if (pixel.z < ViewCamera.nearClipPlane || pixel.z > ViewCamera.farClipPlane ||
                    !ViewCamera.pixelRect.Contains(pixel)) continue;

                Ray ray = ViewCamera.ScreenPointToRay(pixel);
                float bodyDistance = Vector3.Dot(world - ray.origin, ray.direction);
                UnitOcclusion occlusion = UnitOcclusion.None;
                if (TryRayToGridPoint(ray, out Vector2 cell))
                {
                    float size = simConfig.CellSizeMeters;
                    Vector3 terrain = transform.TransformPoint(new Vector3(cell.x * size,
                        SurfaceHeightAtGrid(cell.x, cell.y), cell.y * size));
                    float surfaceDistance = Vector3.Dot(terrain - ray.origin, ray.direction);
                    if (surfaceDistance < bodyDistance - .05f) occlusion |= UnitOcclusion.Terrain;

                    // The grade color and steam are painted into this same surface. Outline a
                    // model that overlaps the color immediately below or in front of it.
                    int x = Mathf.FloorToInt(cell.x), y = Mathf.FloorToInt(cell.y);
                    if (surfaceDistance <= bodyDistance + size && grid.InBounds(x, y))
                    {
                        CellState state = grid.GetCell(x, y).state;
                        int index = y * grid.Width + x;
                        if (state is CellState.Igniting or CellState.Burning or CellState.Smouldering ||
                            (steamLeft != null && steamLeft[index] > 0f))
                            occlusion |= UnitOcclusion.GroundFire;
                    }
                }

                bool raisedEffects = false;
                CheckRaisedFireOcclusion(ray, bodyDistance - .05f, ref raisedEffects);
                if (raisedEffects) occlusion |= UnitOcclusion.RaisedEffects;
                if (occlusion == UnitOcclusion.None) continue;
                unitOccluders.Add(unit, occlusion);
                outlinedUnits.Add(unit);
            }

            DrawnUnitOutlines = unitModels.DrawOccludedOutlines(outlinedUnits, ViewCamera, outlineColors);
        }

        private readonly Dictionary<Unit, Color32> outlineColors = new();

        /// <summary>마우스가 가리키는 장비(화면 사각형이 커서를 덮는 것 중 가장 작은 것). 없으면 null.</summary>
        internal Unit HoveredUnit { get; private set; }

        /// <summary>선택한 장비는 파란 외곽선, 마우스를 올린 장비는 흰 외곽선(색은 안 바꾼다).</summary>
        private void MarkSelection()
        {
            outlineColors.Clear();
            HoveredUnit = null;
            if (CursorPixel is Vector2 pointer)
            {
                float smallest = float.MaxValue;
                foreach (var entry in treeUnitBounds)
                {
                    Rect r = entry.Value.Pixels;
                    if (!r.Contains(pointer) || r.width * r.height >= smallest) continue;
                    smallest = r.width * r.height;
                    HoveredUnit = entry.Key;
                }
            }
            if (units == null) return;
            foreach (Unit unit in units.Units)
                if (!unit.Lost && unit is not FireTruck { IsStored: true } && units.IsSelected(unit))
                {
                    outlinedUnits.Add(unit);
                    outlineColors[unit] = palette.RangeRingColor;
                }
            if (HoveredUnit != null && !outlineColors.ContainsKey(HoveredUnit))
            {
                outlinedUnits.Add(HoveredUnit);
                outlineColors[HoveredUnit] = palette.SelectionColor;
            }
        }

        private void CollectTreeUnitBounds(IReadOnlyList<UnitModels.DrawRecord> draws)
        {
            foreach (var draw in draws)
            {
                if (draw.slot != 0 || draw.part == "물보라") continue;
                if (!TreeScatter.TryProjectBounds(ViewCamera, draw.mesh.bounds, draw.matrix, out Rect pixels,
                    out _, out float depth)) continue;

                Vector2 padding = Vector2.one * TreeOcclusionPaddingPixels;
                pixels.min -= padding;
                pixels.max += padding;
                if (treeUnitBounds.TryGetValue(draw.unit, out var previous))
                {
                    pixels = Rect.MinMaxRect(Mathf.Min(pixels.xMin, previous.Pixels.xMin), Mathf.Min(pixels.yMin, previous.Pixels.yMin),
                        Mathf.Max(pixels.xMax, previous.Pixels.xMax), Mathf.Max(pixels.yMax, previous.Pixels.yMax));
                    depth = Mathf.Max(depth, previous.Depth);
                }
                treeUnitBounds[draw.unit] = new TreeScatter.OcclusionTarget(pixels, depth);
            }
        }

        partial void CheckRaisedFireOcclusion(Ray ray, float maxDistance, ref bool occluded);
    }
}
