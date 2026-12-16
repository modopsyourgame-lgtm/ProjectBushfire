// 건물 임포스터(도시 다듬기 · 2026-12-16 · 도시 블록 채우기 2026-12-17) — Meshy v2 모델을 24방향 × 5높이각에서 구워 둔 그림을 카메라를 보는 판 하나에 입힌다.
// 나무 임포스터(Tree.shader)와 같은 방식이다: 판은 건물 가운데에서 카메라를 보고 서고, 카메라가 건물 정면(+Z) 기준 어느 쪽에 있는지로 열을,
// 카메라 높이각으로 행(38 · 50 · 62 · 74 · 86도)을 고른다. 가장 가까운 한 장만 입히면 방향 · 높이각이 타일 사이일 때 건물이 비틀려 보이므로 이웃한 네 장을 섞는다. 색(_BaseColor)은 건물마다 색 변화 · 탄 정도로 곱해진다.
Shader "Bushfire/BuildingImpostor"
{
    Properties
    {
        _BaseMap ("Impostor atlas", 2D) = "white" {}
        _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _Radius ("Card half size (model metres)", Float) = 10
        _CenterY ("Card centre height (model metres)", Float) = 5
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.45
        _Views ("Azimuth views in the atlas", Float) = 24
        _Rows ("Elevation rows in the atlas", Float) = 5
        _ElevMin ("First row elevation (radians)", Float) = 0.6632
        _ElevStep ("Row spacing (radians)", Float) = 0.2094
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _Radius, _CenterY, _Cutoff, _Views, _Rows, _ElevMin, _ElevStep;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float2 uv : TEXCOORD2;
            float fog : TEXCOORD3;
            float4 tiles : TEXCOORD4;   // 섞을 열 둘 · 행 둘
            float2 weights : TEXCOORD5; // 열 가중치 · 행 가중치
        };

        Varyings Place(Attributes input)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Varyings o = (Varyings)0;
            float3 origin = TransformObjectToWorld(float3(0, 0, 0));
            float3 axisX = TransformObjectToWorld(float3(1, 0, 0)) - origin;
            float3 axisY = TransformObjectToWorld(float3(0, 1, 0)) - origin;
            float3 axisZ = TransformObjectToWorld(float3(0, 0, 1)) - origin;
            float3 centre = origin + axisY * _CenterY;
            float3 toEye = normalize(_WorldSpaceCameraPos - centre);
            float lx = dot(toEye.xz, normalize(axisX.xz)), lz = dot(toEye.xz, normalize(axisZ.xz));
            float azimuth = atan2(lx, lz);
            float a = azimuth / 6.2831853 * _Views;
            a = a - _Views * floor(a / _Views);
            float column0 = fmod(floor(a), _Views);
            float column1 = fmod(column0 + 1, _Views);
            float elevation = asin(clamp(toEye.y, -1, 1));
            float e = clamp((elevation - _ElevMin) / _ElevStep, 0, _Rows - 1);
            float row0 = min(floor(e), _Rows - 1);
            float row1 = min(row0 + 1, _Rows - 1);
            float3 forward = -toEye;
            float3 right = normalize(cross(float3(0, 1, 0), forward));
            float3 up = cross(forward, right);
            float2 corner = input.positionOS.xy;
            float size = length(axisY);
            o.positionWS = centre + (right * corner.x + up * corner.y) * _Radius * size;
            o.normalWS = normalize(float3(toEye.x * 0.4, 1, toEye.z * 0.4));
            // 좌우 뒤집힌 건물(행렬의 손잡이가 거꾸로)은 반대쪽에서 본 그림을 좌우로 뒤집어 입힌다.
            float hand = dot(cross(axisX, axisY), axisZ) < 0 ? -1.0 : 1.0;
            float u = hand < 0 ? 0.5 - corner.x * 0.5 : corner.x * 0.5 + 0.5;
            o.uv = float2(u, corner.y * 0.5 + 0.5);
            o.tiles = float4(column0, column1, row0, row1);
            o.weights = float2(a - floor(a), e - row0);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        half4 Albedo(Varyings i)
        {
            half4 s00 = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2((i.tiles.x + i.uv.x) / _Views, (i.tiles.z + i.uv.y) / _Rows));
            half4 s10 = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2((i.tiles.y + i.uv.x) / _Views, (i.tiles.z + i.uv.y) / _Rows));
            half4 s01 = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2((i.tiles.x + i.uv.x) / _Views, (i.tiles.w + i.uv.y) / _Rows));
            half4 s11 = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, float2((i.tiles.y + i.uv.x) / _Views, (i.tiles.w + i.uv.y) / _Rows));
            half4 c = lerp(lerp(s00, s10, i.weights.x), lerp(s01, s11, i.weights.x), i.weights.y);
            clip(c.a - _Cutoff);
            return c;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Place
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION

            half4 Frag(Varyings i) : SV_Target
            {
                half3 albedo = Albedo(i).rgb * _BaseColor.rgb;
                float3 n = normalize(i.normalWS);
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 ambient = SampleSH(n);
                #if defined(_SCREEN_SPACE_OCCLUSION)
                    ambient *= GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS)).indirectAmbientOcclusion;
                #endif
                float wrap = saturate(dot(n, light.direction) * 0.55 + 0.45);
                half3 color = albedo * (ambient + light.color * wrap * light.shadowAttenuation);
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Off
            ColorMask R

            HLSLPROGRAM
            #pragma vertex Place
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            half DepthFrag(Varyings i) : SV_Target
            {
                Albedo(i);
                return i.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Place
            #pragma fragment NormalFrag
            #pragma multi_compile_instancing
            half4 NormalFrag(Varyings i) : SV_Target
            {
                Albedo(i);
                return half4(normalize(i.normalWS), 0);
            }
            ENDHLSL
        }
    }
}
