// 돌출 건물(2026-12-18 · 빈 블록 채우기 2차) — OSM 외곽선을 위로 세운 메시. 벽은 층(3m)마다 창 띠를 코드로 그린다(텍스처 없음).
// 꼭짓점 자료(ExtrudedBuildings.cs가 채운다):
//   COLOR     rgb = 이 건물의 벽(또는 지붕 · 난간) 색, a = 부위(1 벽 · 0.5 난간 · 0 지붕)
//   TEXCOORD0 x = 벽을 따라 잰 거리(m) · y = 건물 바닥에서 높이(m) · z = 색 묶음(0 상업 · 1 아파트 · 2 공업 · 3 초고층) · w = 벽 위 끝 높이(m · 난간 아래)
//   TEXCOORD1 x = 건물 번호(_Params 칸) · y = 바닥 높이(지형 좌표 m) · zw = 바닥 가운데(지형 좌표 x · z m)
// 건물마다 바뀌는 값은 _Params(64 × 64 · 한 칸 = 건물 하나)에서 읽는다: r 그을음 0~1 · g 무너짐 0~1(높이 1 → 0.12) · b 밝힘 0/1 · a 잘라 보이기 높이(m · 0 = 안 자름).
Shader "Bushfire/ExtrudedBuilding"
{
    Properties
    {
        _Params ("Per-building params", 2D) = "black" {}
        _ScorchShade ("Scorch shade", Float) = 0.3
        _HoverBrighten ("Hover brighten", Float) = 0.35
        _FloorMeters ("Floor height", Float) = 3
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        TEXTURE2D(_Params);
        CBUFFER_START(UnityPerMaterial)
            float _ScorchShade, _HoverBrighten, _FloorMeters;
            float4 _Window0, _Window1, _Window2, _Window3;
        CBUFFER_END
        float3 _LightDirection;

        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; float4 uv0 : TEXCOORD0; float4 uv1 : TEXCOORD1; };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            half4 color : COLOR;
            float4 wall : TEXCOORD2;      // x 벽 거리 · y 높이 · z 색 묶음 · w 벽 위 끝
            float2 state : TEXCOORD3;     // x 그을음 · y 밝힘
            float fog : TEXCOORD4;
        };

        // 건물 하나의 값 — 무너짐 · 잘라 보이기를 꼭짓점에 얹는다.
        float3 Place(Attributes input, out float2 state)
        {
            uint index = (uint)(input.uv1.x + 0.5);
            float4 p = LOAD_TEXTURE2D_LOD(_Params, int2(index % 64u, index / 64u), 0);
            float3 pos = input.positionOS.xyz;
            float baseY = input.uv1.y;
            float e = saturate(p.g);
            e = e * e * (3 - 2 * e);
            pos.y = baseY + (pos.y - baseY) * lerp(1, 0.12, e);
            pos.xz = input.uv1.zw + (pos.xz - input.uv1.zw) * (1 + 0.06 * e);
            if (p.a > 0) pos.y = min(pos.y, baseY + p.a);
            state = float2(p.r, p.b);
            return pos;
        }

        Varyings Vert(Attributes input)
        {
            Varyings o;
            float2 state;
            float3 pos = Place(input, state);
            o.positionWS = TransformObjectToWorld(pos);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.color = input.color;
            o.wall = input.uv0;
            o.state = state;
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        // 창 비율(0 벽 ~ 1 창) — 색 묶음마다 다른 무늬. 한 축의 무늬가 화면 한 픽셀보다 잘아지면 그 축만 평균(덮는 비율)으로 바뀐다
        // (비스듬히 본 벽은 높이 쪽만 빨리 잘아진다 — 두 축을 따로 흐려야 가까운 벽의 창 띠가 안 사라진다).
        float Axis(float t, float period, float a, float b, float w)
        {
            float x = frac(t / period) * period;
            float sharp = saturate((x - a) / w + 0.5) * saturate((b - x) / w + 0.5);
            float far = saturate(w / period * 2 - 0.8);   // 한 주기가 2.5픽셀 남짓이 되어야 흐리기 시작한다
            return lerp(sharp, (b - a) / period, far);
        }

        float WindowMask(float u, float v, float style, float top)
        {
            float floorM = _FloorMeters;
            float wu = max(fwidth(u), 1e-4), wv = max(fwidth(v), 1e-4);   // 분기 전에 잰다(미분은 같은 흐름에서만 맞다)
            float inside = saturate((v - 0.6) / wv + 0.5) * saturate((top - v) / wv + 0.5);
            float mask;
            if (style < 0.5)       mask = Axis(v, floorM, 1.0, 2.6, wv) * (1 - Axis(u, 1.5, 0, 0.12, wu));   // 상업 · 사무 — 이어진 유리 띠 + 1.5m 문설주
            else if (style < 1.5)  mask = Axis(v, floorM, 1.0, 2.3, wv) * Axis(u, 3.2, 0.9, 2.3, wu);         // 아파트 — 3.2m마다 1.4m 창
            else if (style < 2.5)  mask = Axis(v, floorM, 1.5, 2.3, wv) * Axis(u, 7.0, 2.6, 4.4, wu);         // 공업 · 창고 — 창 적게(7m마다 1.8m)
            else                   mask = Axis(v, floorM, 0.5, 3.0, wv) * (1 - Axis(u, 1.5, 0, 0.1, wu));    // 초고층 — 거의 유리
            return mask * inside;
        }

        half3 WindowColor(float style)
        {
            if (style < 0.5) return _Window0.rgb;
            if (style < 1.5) return _Window1.rgb;
            if (style < 2.5) return _Window2.rgb;
            return _Window3.rgb;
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
            half4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                half3 albedo = i.color.rgb;
                if (i.color.a > 0.75)
                {
                    float w = WindowMask(i.wall.x, i.wall.y, i.wall.z, i.wall.w);
                    albedo = lerp(albedo, WindowColor(i.wall.z), w);
                }
                albedo = lerp(albedo, albedo * _ScorchShade, saturate(i.state.x));
                albedo = lerp(albedo, 1, _HoverBrighten * step(0.5, i.state.y));
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 color = albedo * (SampleSH(n) + light.color * saturate(dot(n, light.direction)) * light.shadowAttenuation);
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
            Varyings ShadowVert(Attributes input)
            {
                Varyings o = Vert(input);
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
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(Varyings i) : SV_Target { return half4(normalize(i.normalWS), 0); }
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
    }
}
