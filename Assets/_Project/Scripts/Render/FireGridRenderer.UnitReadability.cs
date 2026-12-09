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
        private readonly List<Vector3> treeReadabilityTargets = new();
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
                unitModels.DrawOccludedOutlines(outlinedUnits, ViewCamera);
                return;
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

                treeReadabilityTargets.Add(world);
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

            DrawnUnitOutlines = unitModels.DrawOccludedOutlines(outlinedUnits, ViewCamera);
        }

        partial void CheckRaisedFireOcclusion(Ray ray, float maxDistance, ref bool occluded);
    }
}
