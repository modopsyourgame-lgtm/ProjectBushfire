using System;
using System.Collections.Generic;
using Bushfire.Diagnostics;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bushfire.Render
{
    public partial class FireGridRenderer
    {
        private const int FireLightPhases = 16;
        internal const float FlameRiseSeconds = .75f;
        internal const float FlameFallSeconds = .65f;
        private const float ResidualEmberSeconds = 2.4f;
        private const float PreheatStartsAt = .18f;
        private const float PreheatFullAt = .90f;
        private const float PreheatGroundShade = .34f;

        // Read-only with respect to the fire simulation. These clocks run at normal wall-clock speed.
        private struct FlameTransition
        {
            public bool Active;
            public float ChangedAt;
            public float VisibilityAtChange;
            public FireIntensityGrade LastGrade;

            public float Visibility(float now)
            {
                float duration = Active ? FlameRiseSeconds : FlameFallSeconds;
                float time = Mathf.Clamp01((now - ChangedAt) / duration);
                return Mathf.Lerp(VisibilityAtChange, Active ? 1f : 0f, time * time * (3f - 2f * time));
            }
        }

        private FlameTransition[] flameTransitions;
        private readonly int[] groundFireLight = new int[FireLightPhases];
        private readonly FireEffects fireEffects = new();
        private Func<Vector2, Vector3> fireCellSurface;
        private Material fireGroundMaterial;
        private Texture2D fireGroundMask;
        private Color32[] fireGroundPixels;
        private Mesh visibleFireGround;
        private Vector3[] fireGroundVertices;
        private RectInt fireGroundView;
        private readonly List<int> fireGroundIndices = new();

        internal bool FireAppearanceEnabled { get; set; } = true;
        internal bool FireGrowthEnabled { get; set; } = true;
        internal bool FireReadinessEnabled { get; set; } = true;
        internal FireEffects RenderedFire => fireEffects;
        internal Color FireGroundMaskAt(Vector2Int cell) =>
            fireGroundMask != null ? fireGroundMask.GetPixel(cell.x, cell.y) : Color.clear;

        internal void ResetFireVisualTransitions()
        {
            if (flameTransitions != null) Array.Clear(flameTransitions, 0, flameTransitions.Length);
            if (lastFlameAt != null) Array.Clear(lastFlameAt, 0, lastFlameAt.Length);
            if (renderedWetScale != null) Array.Clear(renderedWetScale, 0, renderedWetScale.Length);
            fireLook.Reset();
            fireEffects.ClearFrame();
        }

        private float FlameVisibility(int index, bool hasFlame, float now)
        {
            ref FlameTransition transition = ref flameTransitions[index];
            if (transition.Active != hasFlame)
            {
                transition.VisibilityAtChange = transition.Visibility(now);
                transition.ChangedAt = now;
                transition.Active = hasFlame;
            }
            if (!FireGrowthEnabled) return hasFlame ? 1f : 0f;
            if (!hasFlame && transition.VisibilityAtChange == 0f) return 0f;

            float visibility = transition.Visibility(now);
            if (!hasFlame && visibility <= 0f) transition.VisibilityAtChange = 0f;
            return visibility;
        }

        private float PreIgnitionAppearance(in Cell cell, int x, int y)
        {
            if (cell.state != CellState.Unburnt || !FireGrid.IsCellFlammable(cell) ||
                cell.wetBlockSeconds > 0f) return 0f;
            float block = simConfig.RetardantBlockConcentration;
            if (block > 0f && cell.retardant >= block) return 0f;
            float required = grid.IgnitionEnergyOf(cell);
            if (required <= 0f) return 0f;
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(PreheatStartsAt, PreheatFullAt, cell.heat / required));
        }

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

            float time = AnimationTime;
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
            fireEffects.UsesFireLook = fireLook.Enabled;
            fireLook.Wild.Begin();
            for (int i = 0; i < groundFireLight.Length; i++)
            {
                float phase = i * (2f * Mathf.PI / FireLightPhases);
                // Independent, fast local brightness pulses. No texture advection across the ground.
                groundFireLight[i] = Mathf.RoundToInt(GroundFireLightAt(time, phase) * 256f);
            }
            return true;
        }

        /// <summary>B3 불 · 연기 · 물 효과를 모아 그린다 — 장비 위치를 알려 연기가 장비를 덜 가리게 한다.</summary>
        private void OpenFireLookFrame()
        {
            if (AnalysisMode || !FireAppearanceEnabled || grid == null || simConfig == null || ViewCamera == null) { fireLook.Close(); return; }
            fireLook.BeginFrame(ViewCamera, AnimationTime, AnimationDelta, simConfig.WindDirection, grid.EffectiveWindSpeed, simConfig.CellSizeMeters,
                ViewZoomCells, FireEffects.LayerOf(ViewZoomCells), fireCellSurface ??= FireCellSurface);
        }

        private void DrawFireLook()
        {
            if (!fireLook.FrameOpen) return;
            fireLook.Frame.Equipment.Clear();
            if (units != null)
            {
                foreach (FireTruck truck in units.AllGroundTrucks) if (!truck.Lost && !truck.IsStored) fireLook.Frame.Equipment.Add(FireCellSurface(truck.Position) + Vector3.up * 2.5f);
                foreach (CrewSquad crew in units.Crews) fireLook.Frame.Equipment.Add(FireCellSurface(crew.Position) + Vector3.up * 1.5f);
                foreach (Bulldozer dozer in units.Dozers) fireLook.Frame.Equipment.Add(FireCellSurface(dozer.Position) + Vector3.up * 2f);
                foreach (Aircraft craft in units.Aircraft) fireLook.Frame.Equipment.Add(unitModels.TryBodyWorldCenter(craft, out Vector3 body) ? body : FireCellSurface(craft.Position) + Vector3.up * 40f);
            }
            fireLook.Water.LadderTip ??= truck => (unitModels.TryLadderTip(truck, out Vector3 tip), tip);   // 사다리차 물줄기는 사다리 끝에서(2026-12-20)
            fireLook.Water.AircraftAt ??= craft => (unitModels.TryAircraftBelly(craft, out Vector3 belly), belly, unitModels.AircraftPosition(craft, simConfig), unitModels.InterpolationAlpha);
            fireLook.Water.CrewNozzles ??= truck => (unitModels.TryCrewNozzles(truck, out Vector3 a, out Vector3 b), a, b);
            unitModels.LadderAimOverride ??= truck => fireLook.Water.TryAimOf(truck, out var aim) ? (true, aim.Shown) : (false, default);
            fireLook.Update(grid.Buildings, grid.City, buildingBoxes, transform, SurfaceHeightAtGrid, simConfig, units, grid, null);
            fireLook.Draw(gameObject.layer);
        }

        /// <summary>검사 · 캡처용 — 이 차 물줄기의 끝 · 가림 · 불 자리 · 겉면에서 떨어진 거리(m).</summary>
        internal bool TrySprayAim(FireTruck truck, out Vector3 target, out bool clear, out bool onSite, out float offSurface)
        {
            target = default;
            clear = onSite = false;
            offSurface = float.PositiveInfinity;
            if (fireLook == null || !fireLook.Water.TryAimOf(truck, out var aim)) return false;
            target = aim.Shown;
            clear = aim.Chosen.Clear;
            onSite = aim.Chosen.OnSite;
            BuildingShape shape = fireLook.Water.ShapeOf?.Invoke(aim.Building);
            if (shape != null && shape.Nearest(target, aim.Normal, out SurfacePoint on)) offSurface = Vector3.Distance(on.P, target);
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

        private void DrawFireGround(Mesh surface)
        {
            using var timing = LongFrameRecorder.Measure(LongFrameSection.FireEffects);
            fireGroundMaterial.SetVector("_BedClock",
                new Vector4(AnimationTime, fireEffects.Tier == FireEffects.Detail.Distant ? 1f : 0f, 0f, 0f));
            fireGroundMask.SetPixels32(fireGroundPixels);
            fireGroundMask.Apply(false);
            var parameters = new RenderParams(fireGroundMaterial)
            {
                layer = gameObject.layer,
                camera = ViewCamera,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
            };
            Graphics.RenderMesh(parameters, surface, 0, transform.localToWorldMatrix);
        }

        private Mesh FireGroundInView(int firstX, int firstY, int lastX, int lastY)
        {
            const int block = 16;
            int width = grid.Width, height = grid.Height;
            int left = Mathf.Clamp(firstX / block * block, 0, width);
            int lower = Mathf.Clamp(firstY / block * block, 0, height);
            int right = Mathf.Clamp((lastX / block + 1) * block, 0, width);
            int upper = Mathf.Clamp((lastY / block + 1) * block, 0, height);
            var view = new RectInt(left, lower, right - left, upper - lower);
            if (view.width <= 0 || view.height <= 0 || view.width * view.height >= width * height)
                return terrainMesh;

            if (visibleFireGround == null)
            {
                visibleFireGround = new Mesh { name = "Visible fire ground", indexFormat = IndexFormat.UInt32 };
                visibleFireGround.MarkDynamic();
            }
            bool changedTerrain = fireGroundVertices != terrainVertices;
            if (!changedTerrain && fireGroundView == view) return visibleFireGround;

            if (changedTerrain)
            {
                visibleFireGround.Clear();
                visibleFireGround.vertices = terrainVertices;
                visibleFireGround.uv = terrainMesh.uv;
                visibleFireGround.bounds = terrainMesh.bounds;
                fireGroundVertices = terrainVertices;
            }

            // Reuse the original terrain's vertices and winding; only submit the view's cells.
            fireGroundIndices.Clear();
            int stride = width + 1;
            for (int y = lower; y < upper; y++)
            for (int x = left; x < right; x++)
            {
                int a = y * stride + x;
                int b = a + stride;
                fireGroundIndices.Add(a);
                fireGroundIndices.Add(b);
                fireGroundIndices.Add(b + 1);
                fireGroundIndices.Add(a);
                fireGroundIndices.Add(b + 1);
                fireGroundIndices.Add(a + 1);
            }
            visibleFireGround.SetTriangles(fireGroundIndices, 0, calculateBounds: false);
            fireGroundView = view;
            return visibleFireGround;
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
