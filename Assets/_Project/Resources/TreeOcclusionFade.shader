Shader "Bushfire/Tree Occlusion Fade"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Tree Color and Coverage", Color) = (1,1,1,1)
        _Smoothness ("Smoothness", Range(0,1)) = .1
        _Metallic ("Metallic", Range(0,1)) = 0
        [HideInInspector] _TreeFireMask ("Tree Fire", 2D) = "black" {}
        [HideInInspector] _TreeFireAppearance ("Fire Appearance", Float) = 0
        [HideInInspector] _TreeChar ("Char", Color) = (0,0,0,1)
        [HideInInspector] _TreeEmber ("Ember", Color) = (0,0,0,1)
        [HideInInspector] _TreeCanopySnow ("Canopy Snow", Color) = (1,1,1,0)
        [HideInInspector] _Surface ("Surface Type", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"

        // Use the same 4x4 Bayer pattern in every pass and frame so the exposed pixels always agree.
        void ClipTreeCoverage(float2 position)
        {
            uint2 pixel = (uint2)position;
            uint2 low = pixel & 1u;
            uint2 high = (pixel >> 1u) & 1u;
            uint rank = 4u * (2u * (low.x ^ low.y) + low.y) + 2u * (high.x ^ high.y) + high.y;
            clip(_BaseColor.a - (rank + .5) * .0625);
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LitPassVertex
            #pragma fragment FadeLitFragment
            #pragma multi_compile_instancing
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"

            TEXTURE2D(_TreeFireMask);
            float _TreeFireAppearance;
            float4x4 _TreeWorldToGrid;
            float4 _TreeMapScale;
            half4 _TreeChar;
            half4 _TreeEmber;
            half4 _TreeCanopySnow;

            void FadeLitFragment(Varyings input, out half4 color : SV_Target0)
            {
                ClipTreeCoverage(input.positionCS.xy);
                LitPassFragment(input, color);
                if (_TreeCanopySnow.a > 0.h)
                {
                    half upperCanopy = smoothstep(.48h, .79h, input.uv.y);
                    half upwardSurface = smoothstep(.02h, .45h, normalize(input.normalWS).y);
                    half coverage = upperCanopy * upwardSurface * _TreeCanopySnow.a;
                    // Keep the existing lighting and shadow contrast under the snow tint.
                    half3 luma = half3(.2126h, .7152h, .0722h);
                    half brightness = dot(color.rgb, luma) / max(.02h, dot(_BaseColor.rgb, luma));
                    color.rgb = lerp(color.rgb, _TreeCanopySnow.rgb * brightness, coverage);
                }
                if (_TreeFireAppearance > .5)
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    float3 originWS = TransformObjectToWorld(float3(0,0,0));
                    float2 uv = mul(_TreeWorldToGrid, float4(originWS, 1)).xz * _TreeMapScale.xy;
                    int2 maskSize = int2(_TreeMapScale.zw);
                    // Sample one cell for the entire instance so a crossing branch belongs to its trunk.
                    half3 damage = LOAD_TEXTURE2D(_TreeFireMask, clamp(int2(uv * maskSize), 0, maskSize - 1)).gba;
                    half strength = saturate(damage.y * 1.66h);
                    half soot = max(damage.x, strength * .92h);
                    color.rgb = lerp(color.rgb, _TreeChar.rgb * .54h, soot);
                    half rim = 1.h - abs(dot(normalize(input.normalWS), normalize(GetWorldSpaceViewDir(originWS))));
                    color.rgb += _TreeEmber.rgb * (rim * rim * strength * .23h * (1.h - damage.x) + damage.z * .31h);
                }
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment FadeDepthFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"

            half FadeDepthFragment(Varyings input) : SV_Target
            {
                ClipTreeCoverage(input.positionCS.xy);
                return DepthOnlyFragment(input);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment FadeNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"

            void FadeNormalsFragment(Varyings input, out half4 normal : SV_Target0)
            {
                ClipTreeCoverage(input.positionCS.xy);
                DepthNormalsFragment(input, normal);
            }
            ENDHLSL
        }
    }
}
