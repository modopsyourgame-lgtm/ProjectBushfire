using System;
using System.Collections.Generic;
using Bushfire.Sim;
using Bushfire.Units;
using UnityEngine;

namespace Bushfire.Render
{
    /// <summary>
    /// B3 불 · 연기 · 물 효과의 주인(2026-12-17). 건물 불 · 산불 · 물을 한 입자 묶음에 모아 한 번에 그리고, 동적 광원을 품질 상한만큼 둔다.
    /// 표시 전용 — 격자 · 유닛 · 건물 화재를 읽기만 하고 시계는 표시 애니메이션 시계(일시정지하면 멈춘다)를 쓴다.
    /// 끄면(<see cref="Enabled"/> 거짓) 옛 효과 그대로(대조 · 「수정 전」 캡처 · 성능 비교).
    /// </summary>
    internal sealed class FireLookSystem : IDisposable
    {
        /// <summary>낮에도 불빛이 보이게 하는 불꽃 밝기 배율(임시값 · 노출 +0.3 · bloom 문턱 1.05에 맞춤).</summary>
        internal const float FlameBoost = 1.8f;

        internal bool Enabled { get; set; } = true;
        /// <summary>검사용 비용 분해 — 1 = 그리기 건너뜀(입자 쌓기만), 2 = 쌓기도 건너뜀, 3 = 광원만 끔.</summary>
        internal static int DebugCostMode;
        internal FireLookParticles Particles { get; private set; }
        internal BuildingFireLook Buildings { get; } = new();
        /// <summary>대원이 안에서 끄는 건물(창문 수증기 · 2026-12-24).</summary>
        private readonly HashSet<int> crewAt = new();
        internal WildfireLook Wild { get; } = new();
        internal WaterLook Water { get; } = new();
        internal FireLookTier Tier { get; private set; } = FireLookTier.For(1);
        internal int QualityLevel { get; private set; } = 1;

        private FireLookFrame frame = new();
        private readonly Plane[] frustum = new Plane[6];
        private readonly List<Light> lights = new();
        private GameObject lightRoot;
        private Light sun;
        private bool frameOpen;
        private readonly List<BuildingFireLook.LightCandidate> ranked = new();

        internal FireLookFrame Frame => frame;
        internal int LightsOn { get; private set; }
        internal int ParticleCount => Particles?.Count ?? 0;
        internal int DroppedParticles => Particles?.Dropped ?? 0;

        internal void SetQuality(int level)
        {
            if (Particles != null && level == QualityLevel) return;
            QualityLevel = level;
            Tier = FireLookTier.For(level);
            Particles?.Dispose();
            Particles = new FireLookParticles(Tier.Particles) { OverdrawBudget = level == 0 ? 1.4f : level == 2 ? 5f : 2.6f };
        }

        internal void Reset()
        {
            Buildings.Reset();
            Wild.Reset();
            Water.Reset();
            frameOpen = false;
        }

        /// <summary>프레임을 연다 — 입자 묶음을 비우고 공통 값을 채운다. 닫지 않은 채 다시 열면 그 프레임은 버린다.</summary>
        internal void BeginFrame(Camera camera, float time, float dt, Vector2 windDirection, float windSpeed, float cellSize, float zoomCells,
                                 FireEffects.Detail detail, Func<Vector2, Vector3> gridToWorld)
        {
            if (Particles == null) SetQuality(QualityLevel);
            frameOpen = false;
            if (!Enabled || camera == null) return;
            Particles.Clear();
            frame.Camera = camera;
            frame.Time = time;
            frame.Dt = dt;
            Vector3 wind = new(windDirection.x, 0f, windDirection.y);
            frame.Wind = wind.sqrMagnitude > 1e-6f ? wind.normalized : Vector3.right;
            frame.WindStrength = Mathf.Clamp01(windSpeed / 100f);
            frame.CellSize = cellSize;
            frame.ZoomCells = zoomCells;
            frame.Detail = detail;
            frame.Tier = Tier;
            frame.Particles = Particles;
            frame.GridToWorld = gridToWorld;
            frame.Equipment.Clear();
            Light sunLight = SunLight();
            frame.SunToward = sunLight != null ? -sunLight.transform.forward : new Vector3(.5f, .7f, .3f).normalized;
            GeometryUtility.CalculateFrustumPlanes(camera, frustum);
            frameOpen = true;
        }

        internal bool FrameOpen => frameOpen;

        /// <summary>이 프레임은 안 그린다(분석 화면 · 불 표시 끔).</summary>
        internal void Close() => frameOpen = false;
        internal Plane[] Frustum => frustum;

        private Light SunLight()
        {
            if (sun != null) return sun;
            sun = RenderSettings.sun;
            if (sun == null)
                foreach (Light l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional) { sun = l; break; }
            return sun;
        }

        /// <summary>건물 · 물 · 산불 효과를 모은다(입자만 쌓는다 — 그리기는 <see cref="Draw"/>).</summary>
        internal void Update(BuildingFires fires, CityLayout city, BuildingBoxes boxes, Transform terrain, Func<float, float, float> surfaceAt,
                             SimConfig config, UnitManager units, FireGrid grid, Func<int, bool> hiddenBuilding)
        {
            if (!frameOpen || DebugCostMode == 2) return;
            float now = frame.Time;
            Func<int, float> wetOf = id => Water.WetOfBuilding(id, now);
            Matrix4x4 toWorld = terrain != null ? terrain.localToWorldMatrix : Matrix4x4.identity;
            Water.ShapeOf = boxes != null && fires != null
                ? id => id >= 0 && id < fires.All.Count ? boxes.ShapeOf(fires.All[id], fires, city, surfaceAt, toWorld) : null
                : null;
            Water.SitesOf = id => Buildings.States.TryGetValue(id, out var siteState) ? siteState.Sites : null;
            Water.Update(frame, units, fires, grid, frustum,
                id => Buildings.States.TryGetValue(id, out var st) ? Mathf.Max(3f, st.Height) : fires != null && id < fires.All.Count ? BuildingBoxes.HeightMeters(fires.All[id], config) : 8f,
                id => fires != null && id < fires.All.Count && fires.All[id].IsBurning,
                id => fires != null && id < fires.All.Count ? fires.All[id].FireHeightMeters(config) : 0f);
            crewAt.Clear();
            if (units != null)
                foreach (FireTruck truck in units.Trucks)
                    if (!truck.Lost && truck.Crew.Working) crewAt.Add(truck.Crew.BuildingId);
            Buildings.Update(frame, fires, city, boxes, terrain, surfaceAt, config, frustum, wetOf, hiddenBuilding, crewAt);
            Wild.Emit(frame, grid, frustum, null);
            UpdateLights(now);
        }

        internal void Draw(int layer)
        {
            if (!frameOpen || Particles == null) return;
            if (DebugCostMode == 1 || DebugCostMode == 2) { frameOpen = false; return; }
            Light sunLight = SunLight();
            Color sunColor = sunLight != null ? sunLight.color * Mathf.Min(1.4f, sunLight.intensity) : Color.white;
            Color ambient = RenderSettings.ambientEquatorColor;
            Vector3 sunView = frame.SunView;
            Particles.Draw(frame.Camera, layer, frame.Time,
                new Vector4(sunView.x, sunView.y, sunView.z, 1f),
                new Vector4(sunColor.r, sunColor.g, sunColor.b, 1f),
                new Vector4(ambient.r, ambient.g, ambient.b, FlameBoost * Mathf.Lerp(.85f, 1f, QualityLevel / 2f)),
                3f);
            frameOpen = false;
        }

        // ── 동적 광원(품질별 상한) — 가까운 센 불부터 ──
        private void UpdateLights(float now)
        {
            int allowed = DebugCostMode == 3 ? 0 : Tier.Lights;
            while (lights.Count < allowed) lights.Add(NewLight(lights.Count));
            ranked.Clear();
            ranked.AddRange(Buildings.LightCandidates);
            Vector3 cam = frame.CameraPosition;
            ranked.Sort((a, b) =>
                (b.Strength / (1f + (b.Position - cam).sqrMagnitude * .00002f)).CompareTo(a.Strength / (1f + (a.Position - cam).sqrMagnitude * .00002f)));
            LightsOn = 0;
            for (int i = 0; i < lights.Count; i++)
            {
                Light l = lights[i];
                if (l == null) continue;
                bool on = i < allowed && i < ranked.Count;
                l.enabled = on;
                if (!on) continue;
                BuildingFireLook.LightCandidate c = ranked[i];
                l.transform.position = c.Position;
                l.range = c.Range;
                l.color = new Color(1f, .5f, .18f);
                l.intensity = Mathf.Lerp(.6f, 3.2f, Mathf.Clamp01(c.Strength));
                LightsOn++;
            }
        }

        private Light NewLight(int index)
        {
            if (lightRoot == null)
            {
                lightRoot = new GameObject("FireLook Lights") { hideFlags = HideFlags.DontSave };
            }
            var go = new GameObject("FireLook Light " + index) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(lightRoot.transform, false);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.shadows = LightShadows.None;
            l.renderMode = LightRenderMode.ForcePixel;
            l.enabled = false;
            return l;
        }

        public void Dispose()
        {
            Particles?.Dispose();
            Particles = null;
            foreach (Light l in lights) if (l != null) UnityEngine.Object.Destroy(l.gameObject);
            lights.Clear();
            if (lightRoot != null) UnityEngine.Object.Destroy(lightRoot);
            lightRoot = null;
        }
    }
}
