// 강 — 흐름을 따라 움직이는 잔물결 · 깊이 색 · 하늘 반사(프레넬) · 물가 거품. 만드는 쪽은 RiverSurface.
Shader "Bushfire/River"
{
    Properties
    {
        _Waves ("Waves (rg normal · a noise)", 2D) = "bump" {}
        _Shallow ("Shallow", Color) = (0.2, 0.6, 0.6, 1)
        _Deep ("Deep", Color) = (0.03, 0.2, 0.26, 1)
        _Foam ("Foam", Color) = (0.9, 0.95, 0.95, 1)
        _Sky ("Sky", Color) = (0.6, 0.75, 0.9, 1)
        _FlowTime ("Flow time", Float) = 0
        _Reflection ("Reflection", Range(0, 1)) = 1
        _CalmStart ("Calm start (m per pixel)", Float) = 0.12
        _CalmFull ("Calm full (m per pixel)", Float) = 0.24
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-20" "RenderType" = "Transparent" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_Waves); SAMPLER(sampler_Waves);
            CBUFFER_START(UnityPerMaterial)
                half4 _Shallow, _Deep, _Foam, _Sky;
                float _FlowTime, _Reflection, _CalmStart, _CalmFull;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; half4 color : COLOR; float2 flow : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; half4 color : COLOR; float2 flow : TEXCOORD1; float fog : TEXCOORD2; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = input.color;
                o.flow = input.flow;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            // 흐름 방향으로 밀리는 두 위상을 겹쳐 무늬가 늘어지지 않게 한다.
            float4 Flowing(float2 worldXZ, float2 flow, float metersPerTile, float speed)
            {
                float t0 = frac(_FlowTime * 0.25);
                float t1 = frac(_FlowTime * 0.25 + 0.5);
                float2 base = worldXZ / metersPerTile;
                float2 drift = flow * speed * 4.0 / metersPerTile;
                float4 a = SAMPLE_TEXTURE2D(_Waves, sampler_Waves, base - drift * t0);
                float4 b = SAMPLE_TEXTURE2D(_Waves, sampler_Waves, base - drift * t1 + float2(0.37, 0.61));
                return lerp(a, b, abs(1.0 - 2.0 * t0));
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float depth = i.color.r;
                float2 flow = i.flow;
                // 멀리서(한 픽셀이 덮는 거리가 클 때) 잔잔한 파란 물 — 잔물결 · 거품 잡음 · 반짝임이 몇 픽셀짜리 흰 얼룩이 되지 않게.
                // 가까이(_CalmStart 아래)는 그대로. 카메라 기울기로 늘어나지 않는 화면 가로 방향으로 잰다.
                float far = smoothstep(_CalmStart, _CalmFull, length(ddx(i.positionWS.xz)));
                depth = lerp(depth, saturate(depth * 0.4 + 0.6), far);
                float4 large = Flowing(i.positionWS.xz, flow, 38.0, 1.4);
                float4 fine = Flowing(i.positionWS.xz, flow, 11.0, 2.0);
                float2 slope = ((large.rg * 2 - 1) * 0.55 + (fine.rg * 2 - 1) * 0.35) * lerp(1.0, 0.25, far);
                float3 n = normalize(float3(slope.x, 1.6, slope.y));

                float3 v = normalize(GetWorldSpaceViewDir(i.positionWS));
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 body = lerp(_Shallow.rgb, _Deep.rgb, smoothstep(0.0, 1.0, depth));
                half3 lit = SampleSH(n) + light.color * saturate(dot(n, light.direction)) * light.shadowAttenuation;
                half3 color = body * lit;

                float fresnel = 0.03 + 0.97 * pow(1.0 - saturate(dot(n, v)), 4.0);
                half3 sky = _Sky.rgb * (0.75 + 0.25 * saturate(reflect(-v, n).y));
                color = lerp(color, sky, saturate(fresnel * 1.6 + 0.08) * _Reflection);
                float3 h = normalize(light.direction + v);
                color += light.color * pow(saturate(dot(n, h)), 180.0) * 0.8 * light.shadowAttenuation * _Reflection * (1.0 - far);

                // 물가 거품선 — 가장자리(color.g)에 잡음을 섞어 끊긴 흰 줄.
                float noise = lerp(Flowing(i.positionWS.xz, flow, 6.0, 1.0).a, 0.5, far);   // 멀면 잡음 없이 가는 띠
                float foam = smoothstep(0.62, 0.86, i.color.g * 0.75 + noise * 0.45);
                color = lerp(color, _Foam.rgb * (0.6 + 0.4 * light.shadowAttenuation), foam * lerp(0.85, 0.35, far));

                float alpha = saturate(lerp(0.5, 0.94, smoothstep(0.0, 0.8, depth)) + foam * 0.3);
                color = MixFog(color, i.fog);
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
}
