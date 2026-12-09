using System;
using UnityEngine;

namespace Bushfire.Render
{
    public partial class FireGridRenderer
    {
        private const int FireLightPhases = 16;
        private readonly int[] groundFireLight = new int[FireLightPhases];
        private readonly FireEffects fireEffects = new();
        private Func<Vector2Int, Vector3> fireCellSurface;

        internal bool FireAppearanceEnabled { get; set; } = true;
        internal FireEffects RenderedFire => fireEffects;

        private bool BeginFireAppearance()
        {
            if (!FireAppearanceEnabled || ViewCamera == null || simConfig == null)
            {
                fireEffects.ClearFrame();
                return false;
            }

            float time = Time.unscaledTime;
            fireEffects.BeginFrame(ViewCamera, ViewZoomCells, simConfig.CellSizeMeters,
                simConfig.WindDirection, grid.EffectiveWindSpeed, time, palette, grid.Width, grid.Height);
            for (int i = 0; i < groundFireLight.Length; i++)
            {
                float phase = i * (2f * Mathf.PI / FireLightPhases);
                // Independent, fast local brightness pulses. No texture advection across the ground.
                groundFireLight[i] = Mathf.RoundToInt(GroundFireLightAt(time, phase) * 256f);
            }
            return true;
        }

        private Vector3 FireCellSurface(Vector2Int cell)
        {
            float size = simConfig.CellSizeMeters;
            float centerX = cell.x + .5f, centerY = cell.y + .5f;
            return transform.TransformPoint(
                new Vector3(centerX * size, SurfaceHeightAtGrid(centerX, centerY), centerY * size));
        }

        internal static float GroundFireLightAt(float time, float phase) =>
            .95f + .035f * Mathf.Sin(time * 13f + phase) + .015f * Mathf.Sin(time * 21f - phase * 2f);

        private Color32 FlickerGroundFire(int index, Color32 color)
        {
            uint hash = unchecked((uint)index * 0x9E3779B9u);
            int phase = (int)(hash >> 28);
            int light = groundFireLight[phase];
            return new Color32((byte)((color.r * light + 128) >> 8), (byte)((color.g * light + 128) >> 8),
                (byte)((color.b * light + 128) >> 8), color.a);
        }

        partial void CheckRaisedFireOcclusion(Ray ray, float maxDistance, ref bool occluded) =>
            occluded = fireEffects.Occludes(ray, maxDistance);
    }
}
