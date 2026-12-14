// 나무 — 모델(가까이) · 여러 방향 임포스터(멀리). 잎이 바람에 흔들리고(줄기 밑은 거의 안 움직임),
// 불 표시(그을음 · 불씨) · 눈 · 가림 반투명(화면 점 무늬)은 옛 나무 가림 셰이더와 같은 값을 읽는다.
Shader "Bushfire/Tree"
{
    Properties
    {
        _BaseMap ("Albedo / impostor atlas", 2D) = "white" {}
        _BaseColor ("Tint (a = coverage)", Color) = (1, 1, 1, 1)
        _Impostor ("Impostor", Float) = 0
        _Radius ("Impostor half size (unit tree)", Float) = 0.7
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.35
        [HideInInspector] _TreeFireMask ("Tree Fire", 2D) = "black" {}
        [HideInInspector] _TreeFireAppearance ("Fire Appearance", Float) = 0
        [HideInInspector] _TreeChar ("Char", Color) = (0,0,0,1)
        [HideInInspector] _TreeEmber ("Ember", Color) = (0,0,0,1)
        [HideInInspector] _TreeCanopySnow ("Canopy Snow", Color) = (1,1,1,0)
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
            float _Impostor, _Radius, _Cutoff;
        CBUFFER_END
        float4 _BushWind;
        float3 _LightDirection;

        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float3 uvh : TEXCOORD2;        // uv, 나무 높이 비율
            float3 originWS : TEXCOORD3;
            float fog : TEXCOORD4;
            float ao : TEXCOORD5;          // 안쪽 잎은 조금 어둡게(모델만 · 임포스터는 구울 때)
        };

        // 흔들림: 높이에 비례(줄기 밑 0) · 나무마다 위상 · 잎 떨림.
        float3 Sway(float3 positionWS, float3 originWS, float height01, float size)
        {
            float w = saturate((height01 - 0.28) / 0.6);
            float phase = originWS.x * 0.37 + originWS.z * 0.53;
            float t = _BushWind.w;
            float slow = sin(t * 1.5 + phase) * 0.012 + sin(t * 0.7 + phase * 0.31) * 0.008;
            float flutter = sin(t * 5.6 + dot(positionWS, float3(1.9, 1.3, 1.7))) * 0.004 * w;
            positionWS.xz += _BushWind.xy * (slow + flutter) * size * w * w * _BushWind.z;
            positionWS.y += flutter * size * 0.6 * _BushWind.z;
            return positionWS;
        }

        Varyings Place(Attributes input)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Varyings o = (Varyings)0;
            float3 origin = TransformObjectToWorld(float3(0, 0, 0));
            float3 axisX = TransformObjectToWorld(float3(1, 0, 0)) - origin;
            float3 axisY = TransformObjectToWorld(float3(0, 1, 0)) - origin;
            float3 axisZ = TransformObjectToWorld(float3(0, 0, 1)) - origin;
            float size = length(axisY);
            o.originWS = origin;
            o.ao = 1;
            if (_Impostor > 0.5)
            {
                float3 centre = origin + axisY * 0.5;
                float3 toEye = normalize(_WorldSpaceCameraPos - centre);
                float lx = dot(toEye.xz, normalize(axisX.xz)), lz = dot(toEye.xz, normalize(axisZ.xz));
                float azimuth = atan2(lx, lz);
                float column = floor(azimuth / 6.2831853 * 8 + 0.5);
                column = column - 8 * floor(column / 8);
                float elevation = asin(clamp(toEye.y, -1, 1));
                float row = elevation < 0.803 ? 0 : elevation < 1.178 ? 1 : 2;   // 35 · 57 · 78도로 구움
                float3 forward = -toEye;
                float3 right = normalize(cross(float3(0, 1, 0), forward));
                float3 up = cross(forward, right);
                float2 corner = input.positionOS.xy;
                float3 world = centre + (right * corner.x + up * corner.y) * _Radius * size;
                float h = corner.y * 0.5 + 0.5;
                o.positionWS = Sway(world, origin, h, size);
                o.normalWS = normalize(float3(toEye.x * 0.4, 1, toEye.z * 0.4));
                o.uvh = float3((column + corner.x * 0.5 + 0.5) / 8, (row + corner.y * 0.5 + 0.5) / 3, h);
            }
            else
            {
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                o.positionWS = Sway(world, origin, input.positionOS.y, size);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.uvh = float3(input.uv, input.positionOS.y);
                o.ao = lerp(0.68, 1.0, saturate(length(input.positionOS.xyz - float3(0, 0.66, 0)) * 3.2));
            }
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        half4 Albedo(Varyings i)
        {
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uvh.xy);
            if (_Impostor > 0.5) clip(c.a - _Cutoff);
            return c;
        }

        // 가림 반투명 — 늘 같은 4×4 점 무늬라 패스끼리 어긋나지 않는다.
        void ClipCoverage(float2 position)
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

            TEXTURE2D(_TreeFireMask);
            float _TreeFireAppearance;
            float4x4 _TreeWorldToGrid;
            float4 _TreeMapScale;
            half4 _TreeChar, _TreeEmber, _TreeCanopySnow;

            half4 Frag(Varyings i) : SV_Target
            {
                ClipCoverage(i.positionCS.xy);
                half3 albedo = Albedo(i).rgb * _BaseColor.rgb;
                // 나무마다 색을 조금 다르게 — 같은 모델이 반복돼 보이지 않게.
                float v = frac(sin(dot(i.originWS.xz, float2(12.9898, 78.233))) * 43758.5453);
                albedo *= lerp(0.84, 1.14, v);
                albedo = lerp(albedo, albedo * float3(1.12, 1.04, 0.8), step(0.8, frac(v * 7.31)));

                float3 n = normalize(i.normalWS);
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 ambient = SampleSH(n);
                #if defined(_SCREEN_SPACE_OCCLUSION)
                    ambient *= GetScreenSpaceAmbientOcclusion(GetNormalizedScreenSpaceUV(i.positionCS)).indirectAmbientOcclusion;
                #endif
                // 잎은 빛이 비쳐 들어 그늘 쪽도 덜 어둡다.
                float wrap = saturate(dot(n, light.direction) * 0.6 + 0.4);
                half3 color = albedo * (ambient + light.color * wrap * light.shadowAttenuation) * i.ao;

                if (_TreeCanopySnow.a > 0.h)
                {
                    half coverage = smoothstep(.45h, .8h, i.uvh.z) * smoothstep(.1h, .6h, n.y) * _TreeCanopySnow.a;
                    color = lerp(color, _TreeCanopySnow.rgb * (ambient + light.color * wrap * 0.7), coverage);
                }
                if (_TreeFireAppearance > .5)
                {
                    float2 uv = mul(_TreeWorldToGrid, float4(i.originWS, 1)).xz * _TreeMapScale.xy;
                    int2 maskSize = int2(_TreeMapScale.zw);
                    half3 damage = LOAD_TEXTURE2D(_TreeFireMask, clamp(int2(uv * maskSize), 0, maskSize - 1)).gba;
                    half strength = saturate(damage.y * 1.66h);
                    half soot = max(damage.x, strength * .92h);
                    color = lerp(color, _TreeChar.rgb * .54h, soot);
                    half rim = 1.h - abs(dot(n, normalize(GetWorldSpaceViewDir(i.originWS))));
                    color += _TreeEmber.rgb * (rim * rim * strength * .23h * (1.h - damage.x) + damage.z * .31h);
                }
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Off
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            Varyings ShadowVert(Attributes input)
            {
                Varyings o = Place(input);
                // 임포스터 판은 카메라를 보고 서 있어 그림자를 안 낸다.
                if (_Impostor > 0.5) { o.positionCS = float4(0, 0, 0, 1); return o; }
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(o.positionWS, normalize(o.normalWS), _LightDirection));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = positionCS;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target { return 0; }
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
                ClipCoverage(i.positionCS.xy);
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
                ClipCoverage(i.positionCS.xy);
                Albedo(i);
                return half4(normalize(i.normalWS), 0);
            }
            ENDHLSL
        }
    }
}
