// 지형 — 칸 색 텍스처(상태 · 겨울 · 지연제 …)를 선명하게 읽고, 땅 종류(알파 = 코드)마다 결을 얹는다.
// 가파른 곳은 흙 · 바위. 반복이 안 보이게 큰 규모의 색 변화를 곱한다. 분석 화면은 _DetailStrength 0.
Shader "Bushfire/Ground"
{
    Properties
    {
        _BaseMap ("Cells (rgb colour · a ground type)", 2D) = "white" {}
        _Detail ("Detail noise", 2D) = "gray" {}
        _DetailStrength ("Detail strength", Range(0, 1)) = 1
        _InverseExaggeration ("Inverse terrain exaggeration", Float) = 2.5
        [HDR] _EmissionColor ("Emission", Color) = (0, 0, 0, 1)
        _EmissionMap ("Emission map", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; };
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float2 uv : TEXCOORD2; float fog : TEXCOORD3; };
        Varyings Vert(Attributes input)
        {
            Varyings o;
            o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.uv = input.uv;
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION

            TEXTURE2D(_BaseMap); TEXTURE2D(_EmissionMap);
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);
            // 물 모양(RiverSurface가 전역으로 넣는다) — 물 면 아래는 칸 색이 아니라 강바닥이 되어 네모난 땅 색이 비치지 않는다.
            TEXTURE2D(_WaterField);
            float4 _WaterFieldInfo;   // 가로 · 세로 · 칸당 표본 · 켜짐
            half4 _WaterBedColor;
            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_TexelSize;
                half4 _EmissionColor;
                float _DetailStrength, _InverseExaggeration;
            CBUFFER_END

            float4 Noise(float2 worldXZ, float metersPerTile)
            {
                return SAMPLE_TEXTURE2D(_Detail, sampler_Detail, worldXZ / metersPerTile);
            }

            // 1.5m 판 · 6m 슬래브의 줄눈. 화면 픽셀이 줄보다 크면 옅어진다.
            float Joint(float2 worldXZ, float spacing, float width)
            {
                float2 p = worldXZ / spacing;
                float2 d = abs(frac(p) - 0.5);
                float2 fw = fwidth(p);
                float2 lineAt = smoothstep(0.5 - width / spacing - fw, 0.5 - width / spacing + fw, d);
                return saturate(max(lineAt.x, lineAt.y)) * saturate(1.2 - max(fw.x, fw.y) * 6);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 size = _BaseMap_TexelSize.zw;
                float2 texel = i.uv * size;
                float2 xz = i.positionWS.xz;
                float4 cellType = SAMPLE_TEXTURE2D(_BaseMap, sampler_PointClamp, (floor(texel) + 0.5) / size);
                int type = (int)(cellType.a * 255.0 / 25.0 + 0.5);
                // 자연 땅(풀 · 공원 · 농지)은 칸 경계를 흐트러뜨려 각진 모서리를 없앤다. 도시 땅은 곧게.
                float jitter = (type == 0 || type == 5 || type == 8 || type == 9) ? 0.55 * _DetailStrength : 0.0;   // (4 잔디 마당은 칸 경계가 곧아야 건물 대지가 또렷하다)
                float2 wobble = (Noise(xz, 47).rg - 0.5) * 2 * jitter;
                float2 p = texel + wobble;
                // 흔든 자리가 도시 땅(보도 · 대지)이면 흔들지 않는다 — 공원 가장자리에 회색 얼룩이 안 생기게.
                int wobbled = (int)(SAMPLE_TEXTURE2D(_BaseMap, sampler_PointClamp, (floor(p) + 0.5) / size).a * 255.0 / 25.0 + 0.5);
                if (!(wobbled == 0 || wobbled == 5 || wobbled == 8 || wobbled == 9)) p = texel;
                float2 fw = max(fwidth(texel), 1e-5);
                float2 seam = floor(p + 0.5);
                p = seam + clamp((p - seam) / fw, -0.5, 0.5);   // 점 샘플처럼 선명하게, 경계만 1픽셀 부드럽게
                half4 cell = SAMPLE_TEXTURE2D(_BaseMap, sampler_LinearClamp, p / size);

                float3 n = normalize(i.normalWS);
                float3 albedo = cell.rgb;
                if (_DetailStrength > 0)
                {
                    float4 fine = Noise(xz, 24), mid = Noise(xz + 13.7, 71), macro = Noise(xz + 191.0, 530);
                    float slope = length(n.xz) / max(n.y, 0.05) * _InverseExaggeration;   // 실제 경사(tan)
                    if (type == 0 || type == 5)
                    {
                        albedo *= 1 + (fine.r - 0.5) * 0.55 + (mid.g - 0.5) * 0.45;
                        float dry = smoothstep(0.5, 0.72, macro.a);
                        albedo = lerp(albedo, albedo * float3(1.22, 1.08, 0.68), dry * 0.7);
                        if (type == 0)
                        {
                            float soil = smoothstep(0.32, 0.6, slope + (mid.g - 0.5) * 0.16);
                            float rock = smoothstep(0.8, 1.15, slope + (mid.r - 0.5) * 0.15);
                            float3 dirt = float3(0.23, 0.17, 0.095) * (1 + (fine.b - 0.5) * 0.7);
                            float3 stone = float3(0.17, 0.16, 0.14) * (1 + (mid.b - 0.5) * 0.5 + (fine.r - 0.5) * 0.25);
                            albedo = lerp(albedo, dirt, soil * (1 - rock));
                            albedo = lerp(albedo, stone, rock);
                        }
                    }
                    else if (type == 9)   // 숲 바닥 — 낙엽과 흙(나무 밑이라 바위를 안 섞는다)
                    {
                        albedo *= 0.92 + (fine.r - 0.5) * 0.55 + (mid.g - 0.5) * 0.4;
                        float litter = smoothstep(0.52, 0.72, mid.a * 0.6 + macro.r * 0.4);
                        albedo = lerp(albedo, float3(0.13, 0.095, 0.05) * (1 + (fine.b - 0.5) * 0.6), litter * 0.55);
                    }
                    else if (type == 2)   // 보도 — 1.5m 판
                        albedo *= (1 - Joint(xz, 1.5, 0.05) * 0.18) * (1 + (fine.b - 0.5) * 0.22 + (mid.g - 0.5) * 0.1);
                    else if (type == 3)   // 상가 포장 — 보도와 같은 계열 · 3m 판 줄눈
                        albedo *= (1 - Joint(xz, 3.0, 0.06) * 0.15) * (1 + (fine.b - 0.5) * 0.22 + (mid.g - 0.5) * 0.12);
                    else if (type == 10)   // 주차장 — 아스팔트에 2.6m 간격 흰 주차선(폭 0.3m · 세로 줄)과 칸 가운데 통로
                    {
                        // 선 덮임을 화소 폭으로 거르고(선이 화소보다 가늘어지면 사라지는 대신 선 몫만큼 옅게 남는다 · 2026-12-18 — 전에는 보통 확대에서 선이 아예 안 보였다)
                        float pixel = max(fwidth(xz.x), 1e-4);
                        float fromLine = abs(frac(xz.x / 2.6) - 0.5) * 2.6;
                        float cover = saturate((0.15 - fromLine) / pixel + 0.5);
                        float stripe = lerp(cover, 0.3 / 2.6, saturate(pixel / 1.3 - 0.5)) * step(0.0, frac(xz.y / 11.0) - 0.28);
                        albedo = lerp(albedo * (1 + (fine.r - 0.5) * 0.3), float3(0.78, 0.78, 0.74), stripe * 0.75);
                    }
                    else if (type == 4)   // 잔디밭
                        albedo *= 1 + (fine.r - 0.5) * 0.4 + (mid.g - 0.5) * 0.2;
                    else if (type == 6)   // 공업 포장 — 6m 콘크리트 슬래브와 얼룩
                        albedo *= (1 - Joint(xz, 6.0, 0.12) * 0.22) * (1 + (mid.b - 0.5) * 0.25 - smoothstep(0.6, 0.8, mid.g) * 0.12);
                    else if (type == 7)   // 강바닥
                        albedo *= 1 + (fine.r - 0.5) * 0.6;
                    else if (type == 8)   // 농지 이랑
                    {
                        float rows = sin(xz.x * 6.2831853 / 3.2) * saturate(1.2 - fwidth(xz.x) * 0.9);
                        albedo *= 1 + rows * 0.12 + (fine.r - 0.5) * 0.35 + (mid.g - 0.5) * 0.25;
                    }
                    else albedo *= 1 + (fine.r - 0.5) * 0.3;
                    albedo *= 1 + (macro.g - 0.5) * 0.22;
                    if (_WaterFieldInfo.w > 0.5)
                    {
                        float wet = SAMPLE_TEXTURE2D_LOD(_WaterField, sampler_LinearClamp, (texel * _WaterFieldInfo.z + 0.5) / _WaterFieldInfo.xy, 0).r;
                        albedo = lerp(albedo, _WaterBedColor.rgb * (1 + (fine.r - 0.5) * 0.6), smoothstep(0.3, 0.45, wet));
                    }
                    albedo = lerp(cell.rgb, albedo, _DetailStrength);
                }

                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 ambient = SampleSH(n);
                #if defined(_SCREEN_SPACE_OCCLUSION)
                    AmbientOcclusionFactor ao = GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS));
                    ambient *= ao.indirectAmbientOcclusion;
                #endif
                half3 color = albedo * (ambient + light.color * saturate(dot(n, light.direction)) * light.shadowAttenuation);
                color += _EmissionColor.rgb * SAMPLE_TEXTURE2D(_EmissionMap, sampler_PointClamp, i.uv).rgb;
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 ShadowVert(Attributes input) : SV_POSITION
            {
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, TransformObjectToWorldNormal(input.normalOS), _LightDirection));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return positionCS;
            }
            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings i) : SV_Target { return half4(normalize(i.normalWS), 0); }
            ENDHLSL
        }
    }
}
