using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Bushfire.Render
{
    /// <summary>
    /// 설정의 「그래픽 품질」(낮음 0 · 보통 1 · 높음 2 · B2) — 단계별 값은 여기 한 곳. 숫자는 임시값이다.
    /// 도시 다듬기(2026-12-16)에서 단계 차이를 <b>눈에 보이게</b> 벌렸다 — 낮음은 풀잎이 없고(덤불만) 그림자가 짧고 흐리며 SSAO · 빛 번짐 · 물 반사가 없고 나무 · 건물 모델은 가까이서만,
    /// 높음은 풀이 1.5배 빽빽하고 더 멀리 · 그림자가 더 멀고 선명하며 SSAO 높음 · 나무 · 건물 모델은 거리 2배 · 물 반사가 강하다. <b>보통은 B2 값 그대로</b>다.
    /// </summary>
    public readonly struct GraphicsLevel
    {
        public readonly Vector2 Grass;          // 다 보이는 거리 · 사라지는 거리(m)
        public readonly float GrassDensity;     // 풀잎 밀도 — 0 = 풀잎 없음(덤불만) · 1 = 보통 · 1.5 = 빽빽
        public readonly float TreeImpostor;     // 이 거리(m) 너머 나무는 임포스터
        public readonly bool TreeShadows, Bloom;
        public readonly int AmbientOcclusion;   // 0 끔 · 1 보통(표본 적게) · 2 높음(표본 많게 · 절반 해상도 아님)
        public readonly float WaterReflections; // 0 끔 · 1 보통 · 1.7 강하게
        public readonly float ShadowReach;      // 그림자 거리 배율
        public readonly int ShadowCascades;
        public readonly int ShadowResolution;   // 그림자 지도 한 변(px)
        public readonly int Buildings;          // v2 원본 모델로 그리는 건물 상한
        public readonly float ModelPixels;      // 건물 원본 모델 문턱(화면 px) — 작을수록 더 먼 건물까지 원본
        public readonly float RenderScale;
        public readonly AntialiasingMode Antialiasing;

        private GraphicsLevel(Vector2 grass, float density, float impostor, bool treeShadows, int occlusion, bool bloom, float reflections,
                              float shadowReach, int cascades, int shadowResolution, AntialiasingMode antialiasing, int buildings, float modelPixels, float renderScale)
        {
            Grass = grass; GrassDensity = density; TreeImpostor = impostor; TreeShadows = treeShadows; AmbientOcclusion = occlusion; Bloom = bloom;
            WaterReflections = reflections; ShadowReach = shadowReach; ShadowCascades = cascades; ShadowResolution = shadowResolution;
            Antialiasing = antialiasing; Buildings = buildings; ModelPixels = modelPixels; RenderScale = renderScale;
        }

        public bool AmbientOcclusionOn => AmbientOcclusion > 0;

        public const int Default = 1;
        public static readonly string[] Names = { "낮음", "보통", "높음" };

        public static GraphicsLevel For(int level) => level switch
        {
            // 풀잎 없음(덤불만 90 → 240m) · 나무 70m 너머 임포스터 · 그림자 짧게(0.35배) · 1,024px · SSAO · 빛 번짐 · 물 반사 없음 · 건물 원본 50채(150px 이상) · 화면 크기 0.85배
            0 => new GraphicsLevel(new Vector2(90f, 240f), 0f, 70f, false, 0, false, 0f, .35f, 2, 1024, AntialiasingMode.FastApproximateAntialiasing, 50, 150f, .85f),
            // 풀 1.5배 빽빽 · 260 → 650m(첫 값 900m는 숲 가장자리가 43ms였다) · 나무 모델 400m(2배) · 그림자 1.8배 · 4단계 · 4,096px · SSAO 높음 · 물 반사 1.7배 · 건물 원본 500채(20px 이상 = 보통 40px의 거리 2배) · SMAA
            2 => new GraphicsLevel(new Vector2(260f, 650f), 1.5f, 400f, true, 2, true, 1.7f, 1.5f, 4, 4096, AntialiasingMode.SubpixelMorphologicalAntiAliasing, 500, 20f, 1f),
            // 보통 — B2 값 그대로(풀 180 → 500m · 나무 200m · 그림자 2단계 2,048px · 원본 건물 250채) · 원본 → 임포스터 전환은 60px → 40px(2026-12-17 · 임포스터를 16방향 × 4높이각 섞기로 바꿔 더 멀리서 바꿔도 비틀리지 않는다)
            _ => new GraphicsLevel(new Vector2(180f, 500f), 1f, 200f, true, 1, true, 1f, 1f, 2, 2048, AntialiasingMode.FastApproximateAntialiasing, 250, MeshyLibrary.DefaultDetailPixels, 1f),
        };
    }
}
