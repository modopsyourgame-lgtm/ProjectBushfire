using System;
using Bushfire.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    public partial class FireGridRenderer
    {
        private const int FireLightPhases = 16;
        private readonly int[] groundFireLight = new int[FireLightPhases];
        private readonly FireEffects fireEffects = new();
        private Func<Vector2, Vector3> fireCellSurface;
        private Material fireGroundMaterial;
        private Texture2D fireGroundMask;
        private Color32[] fireGroundPixels;

        internal bool FireAppearanceEnabled { get; set; } = true;
        internal FireEffects RenderedFire => fireEffects;
        internal Color FireGroundMaskAt(Vector2Int cell) =>
            fireGroundMask != null ? fireGroundMask.GetPixel(cell.x, cell.y) : Color.clear;

        internal void SetTerrainColorBlending(bool enabled)
        {
            if (texture != null)
                texture.filterMode = enabled && !AnalysisMode ? FilterMode.Bilinear : FilterMode.Point;
        }

        private bool BeginFireAppearance()
        {
            if (!FireAppearanceEnabled || ViewCamera == null || simConfig == null)
            {
                fireEffects.ClearFrame();
                return false;
            }

            float time = Time.unscaledTime;
            if (fireGroundMask == null)
            {
                var shader = Resources.Load<Shader>("FireGround");
                if (shader != null && shader.isSupported)
                {
                    fireGroundMaterial ??= new Material(shader) { name = "Fire ground mask" };
                    fireGroundMask = new Texture2D(grid.Width, grid.Height, TextureFormat.RGBA32, false, true)
                    {
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp,
                        name = "Fire and char coverage",
                    };
                    fireGroundPixels = new Color32[grid.Width * grid.Height];
                    fireGroundMaterial.SetTexture("_Mask", fireGroundMask);
                    fireGroundMaterial.SetColor("_Ember", palette.EmberColor);
                    fireGroundMaterial.SetColor("_Char", palette.CharColor);
                    fireGroundMaterial.SetColor("_GlowColor", palette.FireEdgeColor);
                    fireGroundMaterial.SetTexture("_BedNoise", fireEffects.Region.BedNoise);
                }
            }
            if (fireGroundPixels != null) Array.Clear(fireGroundPixels, 0, fireGroundPixels.Length);
            Vector3 cameraLocal = transform.InverseTransformPoint(ViewCamera.transform.position) / simConfig.CellSizeMeters;
            fireEffects.BeginFrame(ViewCamera, ViewZoomCells, simConfig.CellSizeMeters, simConfig.WindDirection,
                grid.EffectiveWindSpeed, time, palette, grid, new Vector2(cameraLocal.x, cameraLocal.z),
                Mathf.Max(1f, simConfig.GradeThresholdHigh));
            for (int i = 0; i < groundFireLight.Length; i++)
            {
                float phase = i * (2f * Mathf.PI / FireLightPhases);
                // Independent, fast local brightness pulses. No texture advection across the ground.
                groundFireLight[i] = Mathf.RoundToInt(GroundFireLightAt(time, phase) * 256f);
            }
            return true;
        }

        private Vector3 FireCellSurface(Vector2 point)
        {
            float size = simConfig.CellSizeMeters;
            return transform.TransformPoint(
                new Vector3(point.x * size, SurfaceHeightAtGrid(point.x, point.y), point.y * size));
        }

        internal static float GroundFireLightAt(float time, float phase) =>
            .95f + .035f * Mathf.Sin(time * 13f + phase) + .015f * Mathf.Sin(time * 21f - phase * 2f);

        private void PaintFireLight()
        {
            const int radius = 3;
            for (int i = 0; i < fireEffects.LightCount; i++)
            {
                FireEffects.FireLight lamp = fireEffects.LightAt(i);
                float luminance = 235f * lamp.Strength * lamp.Flicker;
                for (int y = Mathf.Max(lamp.Cell.y - radius, 0); y <= Mathf.Min(lamp.Cell.y + radius, grid.Height - 1); y++)
                for (int x = Mathf.Max(lamp.Cell.x - radius, 0); x <= Mathf.Min(lamp.Cell.x + radius, grid.Width - 1); x++)
                {
                    int dx = x - lamp.Cell.x;
                    int dy = y - lamp.Cell.y;
                    float falloff = Mathf.Clamp01(1f - (dx * dx + dy * dy) / (float)(radius * radius));
                    int index = y * grid.Width + x;
                    byte glow = (byte)Mathf.RoundToInt(luminance * falloff * falloff);
                    fireGroundPixels[index].a = Math.Max(fireGroundPixels[index].a, glow);
                }
            }
        }

        private void DrawFireGround()
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            fireGroundMaterial.SetVector("_BedClock",
                new Vector4(Time.unscaledTime, fireEffects.Tier == FireEffects.Detail.Distant ? 1f : 0f, 0f, 0f));
            fireGroundMask.SetPixels32(fireGroundPixels);
            fireGroundMask.Apply(false);
            var parameters = new RenderParams(fireGroundMaterial)
            {
                layer = gameObject.layer,
                camera = ViewCamera,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
            };
            Graphics.RenderMesh(parameters, terrainMesh, 0, transform.localToWorldMatrix);
        }

        private byte GroundFireCoverage(int index)
        {
            uint hash = unchecked((uint)index * 0x9E3779B9u);
            int phase = (int)(hash >> 28);
            return (byte)Mathf.Min(255, groundFireLight[phase]);
        }

        partial void CheckRaisedFireOcclusion(Ray ray, float maxDistance, ref bool occluded) =>
            occluded = fireEffects.Occludes(ray, maxDistance);
    }
}
