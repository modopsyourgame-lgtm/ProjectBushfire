using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Bushfire.Render
{
    /// <summary>
    /// 설정의 「그래픽 품질」(낮음 0 · 보통 1 · 높음 2 · B2) — 단계별 값은 여기 한 곳. 숫자는 임시값이다.
    /// </summary>
    public readonly struct GraphicsLevel
    {
        public readonly Vector2 Grass;          // 다 보이는 거리 · 사라지는 거리(m)
        public readonly float TreeImpostor;     // 이 거리(m) 너머 나무는 임포스터
        public readonly bool TreeShadows, AmbientOcclusion, Bloom, WaterReflections;
        public readonly float ShadowReach;      // 그림자 거리 배율
        public readonly int ShadowCascades;
        public readonly int Buildings;          // 원본 모델로 그리는 건물 상한
        public readonly AntialiasingMode Antialiasing;

        private GraphicsLevel(Vector2 grass, float impostor, bool treeShadows, bool occlusion, bool bloom, bool reflections,
                              float shadowReach, int cascades, AntialiasingMode antialiasing, int buildings)
        {
            Grass = grass; TreeImpostor = impostor; TreeShadows = treeShadows; AmbientOcclusion = occlusion; Bloom = bloom;
            WaterReflections = reflections; ShadowReach = shadowReach; ShadowCascades = cascades; Antialiasing = antialiasing; Buildings = buildings;
        }

        public const int Default = 1;
        public static readonly string[] Names = { "낮음", "보통", "높음" };

        public static GraphicsLevel For(int level) => level switch
        {
            0 => new GraphicsLevel(new Vector2(90f, 240f), 120f, false, false, false, false, .6f, 2, AntialiasingMode.FastApproximateAntialiasing, 250),
            2 => new GraphicsLevel(new Vector2(320f, 900f), 340f, true, true, true, true, 1.2f, 4, AntialiasingMode.SubpixelMorphologicalAntiAliasing, 600),
            _ => new GraphicsLevel(new Vector2(180f, 500f), 200f, true, true, true, true, 1f, 2, AntialiasingMode.FastApproximateAntialiasing, 400),
        };
    }
}
