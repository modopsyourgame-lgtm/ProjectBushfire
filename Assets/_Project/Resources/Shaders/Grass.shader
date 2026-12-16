// 풀잎 인스턴싱 — 색과 종류는 지형 칸 텍스처에서 읽는다(불에 타면 검게 · 겨울은 눈 색). 바람에 흔들리고
// 멀수록 순번(_Rank)이 큰 포기부터 줄어 사라진다. 만드는 쪽은 GrassField.
Shader "Bushfire/Grass"
{
    Properties
    {
        _GroundMap ("Ground cells", 2D) = "green" {}
        _MapSize ("Map size (m)", Vector) = (4000, 4000, 0, 0)
        _Wind ("Wind (xy dir, z strength)", Vector) = (1, 0, 0.3, 0)
        _WindTime ("Wind time", Float) = 0
        _Fade ("Fade (near, far)", Vector) = (220, 620, 0, 0)
        _Winter ("Winter", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_GroundMap);
            CBUFFER_START(UnityPerMaterial)
                float4 _MapSize, _Wind, _Fade;
                float _WindTime, _Winter;
            CBUFFER_END
            UNITY_INSTANCING_BUFFER_START(Grass)
                UNITY_DEFINE_INSTANCED_PROP(float, _Rank)
            UNITY_INSTANCING_BUFFER_END(Grass)

            struct Attributes { float4 positionOS : POSITION; half4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; half3 color : COLOR; float fog : TEXCOORD1; };

            Varyings Vert(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings o = (Varyings)0;
                float3 origin = TransformObjectToWorld(float3(0, 0, 0));
                float3 local = TransformObjectToWorld(input.positionOS.xyz) - origin;
                float4 cell = SAMPLE_TEXTURE2D_LOD(_GroundMap, sampler_PointClamp, origin.xz / _MapSize.xy, 0);
                int type = (int)(cell.a * 255.0 / 25.0 + 0.5);
                // 풀이 자라는 땅: 자연 풀 0 · 잔디 4 · 공원 5 · 농지 8(낮게). 탄 땅 · 길 · 도시 포장은 없앤다.
                float height = type == 0 || type == 5 ? 1.0 : type == 4 ? 0.55 : type == 8 ? 0.7 : 0.0;
                float dist = distance(origin, _WorldSpaceCameraPos);
                float density = 1.0 - smoothstep(_Fade.x, _Fade.y, dist);
                float rank = UNITY_ACCESS_INSTANCED_PROP(Grass, _Rank);
                float visible = saturate((density - rank) * 6.0);
                float grow = height * visible * (1.0 - _Winter * 0.65);
                local *= float3(sqrt(visible), grow, sqrt(visible));
                if (grow <= 0.001) local = 0;

                float h = input.color.r;
                float phase = dot(origin.xz, _Wind.xy) * 0.11 + origin.x * 0.73 + origin.z * 0.37;
                float gust = sin(_WindTime * 0.9 + dot(origin.xz, _Wind.xy) * 0.035) * 0.5 + 0.5;
                float sway = sin(_WindTime * 2.3 + phase) * 0.06 + gust * 0.16;
                local.xz += _Wind.xy * sway * _Wind.z * h * h;

                o.positionWS = origin + local;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                float variation = frac(origin.x * 0.137 + origin.z * 0.271);
                float3 base = cell.rgb * float3(1.02, 1.16, 0.78) * (0.9 + variation * 0.25);
                base = lerp(base, base * float3(1.15, 1.05, 0.65), step(0.82, variation));   // 드문 누런 포기
                o.color = base * lerp(0.62, 1.45, h);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                float3 up = float3(0, 1, 0);
                half3 color = i.color * (SampleSH(up) + light.color * saturate(light.direction.y * 0.85 + 0.15) * light.shadowAttenuation);
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }
    }
}
