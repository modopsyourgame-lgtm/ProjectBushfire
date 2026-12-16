using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Bushfire.Render
{
    /// <summary>
    /// 맑은 낮 (B2 · 2026-12-15) — 환경광 · 하늘/대기 원근(fog) · 색 보정(ACES) · 블룸 · 앰비언트 오클루전 · 그림자 거리.
    /// 해의 방향 · 색은 씬의 Sun, 색은 팔레트, 후처리 값은 <c>Resources/City/DayVolume</c>. 분석 화면(F3)은 전부 끈다.
    /// 품질 단계가 <see cref="Bloom"/> · <see cref="AmbientOcclusion"/> · <see cref="ShadowCascades"/> · <see cref="ShadowReach"/> · <see cref="Antialiasing"/>를 바꾼다.
    /// </summary>
    internal sealed class DayLook : IDisposable
    {
        public const string ProfilePath = "City/DayVolume";

        /// <summary>성능 측정용 — 후처리 · SSAO를 끈다.</summary>
        public bool PostHidden { get; set; }
        public bool Bloom { get; set; } = true;
        public bool AmbientOcclusion { get; set; } = true;
        public int ShadowCascades { get; set; } = 2;
        /// <summary>그림자 지도 한 변(px) · 화면 크기 배율 · SSAO 품질(0 끔 · 1 보통 · 2 높음) — 품질 단계가 바꾼다(도시 다듬기 2026-12-16).</summary>
        public int ShadowResolution { get; set; } = 2048;
        public float RenderScale { get; set; } = 1f;
        public int AmbientOcclusionQuality { get; set; } = 1;
        /// <summary>SSAO 높음을 실제로 걸었나(검사용) — 렌더러 기능의 표본 수 · 블러 · 해상도를 리플렉션으로 바꾼다.</summary>
        public string AmbientOcclusionApplied { get; private set; } = "";
        /// <summary>그림자 거리 배율(0 = 그림자 끔).</summary>
        public float ShadowReach { get; set; } = 1f;
        public AntialiasingMode Antialiasing { get; set; } = AntialiasingMode.FastApproximateAntialiasing;

        private Volume volume;
        private UniversalRenderPipelineAsset pipeline;
        private float savedDistance;
        private int savedCascades;
        private Vector3 savedSplit;
        private float savedSplit2;
        private ScriptableRendererFeature occlusion;
        private bool savedOcclusion;
        private int savedShadowResolution;
        private float savedRenderScale;
        private object savedOcclusionSettings;

        /// <summary>지금 켜진 상태 — 검사용.</summary>
        public float ShadowDistance { get; private set; }
        public bool Active => volume != null && volume.enabled;

        public void Apply(Camera camera, Transform owner, FirePalette palette, float focusDistance, bool analysis, float winter)
        {
            if (camera == null || palette == null) return;
            Ensure(owner);

            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = !analysis && !PostHidden;
            data.antialiasing = analysis || PostHidden ? AntialiasingMode.None : Antialiasing;
            data.renderShadows = !analysis && ShadowReach > 0f;
            if (volume != null)
            {
                volume.enabled = !analysis && !PostHidden;
                if (volume.profile.TryGet(out Bloom bloom)) bloom.active = Bloom;
            }

            Color haze = Color.Lerp(palette.SkyHazeColor, palette.WinterHazeColor, winter);
            RenderSettings.fog = !analysis;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = haze;
            // 대기 원근 — 화면 가운데(focus)는 선명하고 그 너머(지평선 쪽)가 옅어진다.
            RenderSettings.fogStartDistance = focusDistance * 1.3f + 250f;
            RenderSettings.fogEndDistance = focusDistance * 5f + 5000f;

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = palette.AmbientSkyColor;
            RenderSettings.ambientEquatorColor = palette.AmbientEquatorColor;
            RenderSettings.ambientGroundColor = palette.AmbientGroundColor;

            if (pipeline != null && ShadowReach > 0f)
            {
                // 내려다보는 카메라는 땅이 focus의 약 0.7~2배 거리에 있다 — 단계 경계를 그 구간에 모은다.
                ShadowDistance = Mathf.Clamp(focusDistance * 2.4f, 300f, 6000f) * ShadowReach;
                pipeline.shadowDistance = ShadowDistance;
                pipeline.shadowCascadeCount = ShadowCascades;
                pipeline.cascade4Split = new Vector3(.4f, .52f, .68f);
                pipeline.cascade2Split = .5f;
                if (pipeline.mainLightShadowmapResolution != ShadowResolution) pipeline.mainLightShadowmapResolution = ShadowResolution;
            }
            else ShadowDistance = 0f;

            if (pipeline != null && !Mathf.Approximately(pipeline.renderScale, RenderScale)) pipeline.renderScale = RenderScale;
            if (occlusion != null)
            {
                occlusion.SetActive(!analysis && AmbientOcclusion && !PostHidden);
                ApplyOcclusionQuality();
            }
        }

        // SSAO 설정은 렌더러 기능 안(내부 필드)에 있어 리플렉션으로 바꾼다 — 높음: 표본 많게 · 절반 해상도 아님 · 블러 높게, 보통: 에셋 값(저장해 둔 것).
        private int appliedOcclusionQuality = -1;
        private void ApplyOcclusionQuality()
        {
            int quality = Mathf.Clamp(AmbientOcclusionQuality, 1, 2);
            if (quality == appliedOcclusionQuality) return;
            try
            {
                var field = occlusion.GetType().GetField("m_Settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (field == null) { AmbientOcclusionApplied = "m_Settings 없음"; appliedOcclusionQuality = quality; return; }
                object settings = savedOcclusionSettings != null ? CloneOcclusion(savedOcclusionSettings) : field.GetValue(occlusion);
                if (quality == 2)
                {
                    Type type = settings.GetType();
                    object Enum(string name, string value) => System.Enum.Parse(type.GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).FieldType, value);
                    void Set(string name, object value) => type.GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).SetValue(settings, value);
                    Set("Samples", Enum("Samples", "High"));
                    Set("BlurQuality", Enum("BlurQuality", "High"));
                    Set("Downsample", false);
                    AmbientOcclusionApplied = "높음 — 표본 12 · 블러 높음 · 전체 해상도";
                }
                else AmbientOcclusionApplied = "보통 — 에셋 값";
                field.SetValue(occlusion, settings);
                occlusion.Create();
                appliedOcclusionQuality = quality;
            }
            catch (Exception e)
            {
                AmbientOcclusionApplied = "실패 — " + e.GetType().Name;
                appliedOcclusionQuality = quality;
            }
        }

        private static object CloneOcclusion(object settings)
        {
            var method = typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return method.Invoke(settings, null);
        }

        private void Ensure(Transform owner)
        {
            if (volume == null && Resources.Load<VolumeProfile>(ProfilePath) is VolumeProfile profile)
            {
                var holder = new GameObject("DayLook");
                holder.transform.SetParent(owner, false);
                volume = holder.AddComponent<Volume>();
                volume.isGlobal = true;
                volume.priority = 10f;
                volume.sharedProfile = profile;
            }
            if (pipeline != null) return;
            pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline == null) return;
            savedDistance = pipeline.shadowDistance;
            savedCascades = pipeline.shadowCascadeCount;
            savedSplit = pipeline.cascade4Split;
            savedSplit2 = pipeline.cascade2Split;
            savedShadowResolution = pipeline.mainLightShadowmapResolution;
            savedRenderScale = pipeline.renderScale;
            foreach (ScriptableRendererData renderer in pipeline.rendererDataList)
            {
                if (renderer == null) continue;
                foreach (ScriptableRendererFeature feature in renderer.rendererFeatures)
                    if (feature != null && feature.GetType().Name == "ScreenSpaceAmbientOcclusion")
                    {
                        occlusion = feature;
                        savedOcclusion = feature.isActive;
                        var settingsField = feature.GetType().GetField("m_Settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (settingsField != null) savedOcclusionSettings = CloneOcclusion(settingsField.GetValue(feature));
                    }
            }
        }

        public void Dispose()
        {
            if (volume != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(volume.gameObject);
                else UnityEngine.Object.DestroyImmediate(volume.gameObject);
                volume = null;
            }
            if (pipeline != null)
            {
                pipeline.shadowDistance = savedDistance;
                pipeline.shadowCascadeCount = savedCascades;
                pipeline.cascade4Split = savedSplit;
                pipeline.cascade2Split = savedSplit2;
                pipeline.mainLightShadowmapResolution = savedShadowResolution;
                pipeline.renderScale = savedRenderScale;
                if (occlusion != null)
                {
                    occlusion.SetActive(savedOcclusion);
                    var settingsField = occlusion.GetType().GetField("m_Settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (settingsField != null && savedOcclusionSettings != null) { settingsField.SetValue(occlusion, savedOcclusionSettings); occlusion.Create(); }
                }
                appliedOcclusionQuality = -1;
                savedOcclusionSettings = null;
                pipeline = null;
                occlusion = null;
            }
        }
    }
}
