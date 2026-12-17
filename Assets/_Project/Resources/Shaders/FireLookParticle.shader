// B3 불 · 연기 · 물 효과(2026-12-17) — 입자 하나가 카메라를 보는(또는 축을 따라 늘어난) 판 하나다. 모양은 전부 이 셰이더가 코드로 그린다(텍스처 없음 · 값 잡음 3겹).
// 한 번에 그리기: 연기(알파) · 불꽃(밝은 가산) · 불씨 · 수증기 · 물방울 · 그을림 자국을 한 재질로 — 정점 TEXCOORD0.z가 종류다.
//   0 불꽃 혀   1 연기   2 불씨   3 수증기   4 물방울 · 물보라   5 벽 자국(그을림 · 불빛)   6 물줄기 띠   7 먼지
// 출력은 미리 곱한 알파(Blend One OneMinusSrcAlpha) — 불꽃은 알파를 낮게 두어 가산처럼 밝게 쌓인다.
Shader "Bushfire/Fire Look Particle"
{
    Properties
    {
        _SoftDistance ("Soft Distance", Float) = 3
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" }

        Pass
        {
            Name "FireLook"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha, Zero One
            ZTest LEqual
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float4 shape : TEXCOORD0;   // u v kind seed
                float4 aux : TEXCOORD1;     // life a b c
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float4 shape : TEXCOORD0;
                float4 aux : TEXCOORD1;
            };

            CBUFFER_START(UnityPerMaterial)
                float _SoftDistance;
            CBUFFER_END

            // CPU가 프레임마다 넣는 전역(표시 애니메이션 시계 — 일시정지하면 멈춘다).
            float _FireLookTime;
            float4 _FireLookSunView;     // xyz 해 방향(뷰 공간 · 해를 향함) w 해 세기
            float4 _FireLookAmbient;     // rgb 하늘 주변광 a 불꽃 밝기 배율(낮에도 보이게)
            float4 _FireLookSunColor;    // rgb 해 색

            Varyings Vertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                output.shape = input.shape;
                output.aux = input.aux;
                return output;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float Fbm(float2 p)
            {
                float v = ValueNoise(p) * .5;
                v += ValueNoise(p * 2.03 + 11.7) * .3;
                v += ValueNoise(p * 4.1 + 23.1) * .2;
                return v;
            }

            float Fbm2(float2 p)
            {
                return ValueNoise(p) * .6 + ValueNoise(p * 2.03 + 11.7) * .4;
            }

            // 가까운 판이 장면 깊이 속으로 파고들면 가장자리를 부드럽게 지운다(부드러운 입자).
            float SoftFade(float4 positionCS, float distance)
            {
                if (distance <= 0.0) return 1.0;
                float2 uv = positionCS.xy / _ScaledScreenParams.xy;
                float scene = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                return saturate((scene - positionCS.w) / distance);
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                float2 uv = input.shape.xy;
                int kind = (int)(input.shape.z + .5);
                float seed = input.shape.w;
                float life = input.aux.x;
                float2 p = (uv - .5) * 2.0;
                float t = _FireLookTime;
                float3 rgb = input.color.rgb;
                float alpha = input.color.a;

                // ── 0 불꽃 혀 — v는 밑(0)에서 끝(1) ──
                if (kind == 0)
                {
                    float v = uv.y;
                    float sway = (Fbm(float2(v * 2.2 + seed * 17.0, t * 2.6 + seed * 9.0)) - .5) * .9 * v;
                    float x = p.x + sway;
                    float width = pow(saturate(1.0 - v), .72) * (.35 + .65 * smoothstep(0.0, .22, v));
                    float flick = Fbm(float2(x * 2.6 + seed * 31.0, v * 3.4 - t * 4.2));
                    float body = 1.0 - smoothstep(width * .55, width * (.95 + .25 * flick), abs(x));
                    body *= 1.0 - smoothstep(.78, 1.0, v + (flick - .5) * .26);
                    float heat = saturate(1.0 - v * .95 - abs(x) * .55 + (flick - .5) * .35);
                    float3 hot = float3(1.0, .74, .32);
                    float3 mid = rgb;                                   // 주황
                    float3 cool = rgb * float3(.62, .20, .06);          // 끝은 붉게
                    float3 c = lerp(cool, mid, saturate(heat * 1.5));
                    c = lerp(c, hot, saturate(heat * heat * heat * .85));
                    float boost = _FireLookAmbient.a * (1.0 + input.aux.y);
                    float a = body * alpha * life * SoftFade(input.positionCS, 1.2);
                    return half4(c * boost * a, a * .32);
                }

                // ── 1 연기 · 7 먼지 · 3 수증기 ── 둥근 덩어리 · 가장자리 잡음 · 해 방향 음영
                if (kind == 1 || kind == 7 || kind == 3)
                {
                    float r = length(p);
                    if (r > 1.14) discard;   // 모서리(판의 21%)는 어차피 비어 있다 — 잡음을 계산하기 전에 버린다
                    float n = Fbm2(p * 1.9 + seed * 41.0 + float2(t * .07, -t * .11 * (kind == 3 ? 2.0 : 1.0)));
                    float edge = .86 + (n - .5) * .55;
                    float d = 1.0 - smoothstep(edge * .25, edge, r);
                    if (d <= 0.001) discard;
                    float2 dir = p;
                    float z = sqrt(max(0.0, 1.0 - r * r));
                    float3 normalView = normalize(float3(dir.x, dir.y, z) + (n - .5) * .5);
                    float lit = saturate(dot(normalView, _FireLookSunView.xyz) * .5 + .5);
                    float3 sky = _FireLookAmbient.rgb;
                    float3 sun = _FireLookSunColor.rgb * _FireLookSunView.w;
                    float3 light = sky * .85 + sun * lit * .8;
                    float3 baseColor = rgb;
                    // 밑에서 올려다 비치는 불빛(b = 세기 0~1) — 연기 밑동이 주황으로 물든다
                    float glow = input.aux.z * saturate(1.0 - life * 4.5) * saturate(.5 - dir.y * .35);
                    float3 c = baseColor * light + float3(1.0, .42, .12) * glow * .55;
                    float soft = SoftFade(input.positionCS, max(.5, _SoftDistance * (kind == 7 ? 1.0 : 1.4)));
                    float a = d * alpha * soft;
                    if (kind == 3) { c = lerp(c, float3(1, 1, 1) * (light + .2), .55); }
                    return half4(c * a, a);
                }

                // ── 2 불씨 — 늘어난 작은 점 ──
                if (kind == 2)
                {
                    float s = 1.0 - smoothstep(.0, 1.0, length(float2(p.x, p.y * .55)));
                    float twinkle = .7 + .3 * sin(t * 23.0 + seed * 40.0);
                    float a = s * s * alpha * life * twinkle;
                    float3 c = lerp(rgb, float3(1, .9, .6), s) * _FireLookAmbient.a * 1.6;
                    return half4(c * a, a * .2);
                }

                // ── 4 물방울 · 물보라 ──
                if (kind == 4)
                {
                    float r = length(p);
                    float n = Fbm(p * 2.4 + seed * 13.0);
                    float d = 1.0 - smoothstep(.35 + (n - .5) * .25, .95, r);
                    if (d <= 0.001) discard;
                    float3 light = _FireLookAmbient.rgb * .8 + _FireLookSunColor.rgb * _FireLookSunView.w * .5;
                    float3 c = lerp(float3(.74, .86, 1.0), float3(1, 1, 1), d) * (light + .25) * rgb;
                    float a = d * alpha * life * SoftFade(input.positionCS, .6);
                    return half4(c * a, a);
                }

                // ── 5 벽 자국 — aux.y = 1이면 불빛(가산) · 0이면 그을림(어둡게) ──
                if (kind == 5)
                {
                    float r = length(float2(p.x, p.y * (input.aux.z > .5 ? .9 : .6)));
                    float n = Fbm(p * 2.2 + seed * 17.0 + float2(0, input.aux.z > .5 ? t * 2.0 : 0.0));
                    float d = 1.0 - smoothstep(.3, .98, r + (n - .5) * .5);
                    if (d <= 0.001) discard;
                    if (input.aux.y > .5)
                    {
                        float flick = .75 + .25 * sin(t * 17.0 + seed * 31.0) + .1 * sin(t * 29.0 + seed * 7.0);
                        float a = d * d * alpha * life * flick;
                        return half4(rgb * _FireLookAmbient.a * a, 0.0);
                    }
                    float a = d * alpha * life;
                    return half4(rgb * a, a);
                }

                // ── 6 물줄기 띠 — u는 폭 · v는 노즐에서 끝으로. 줄무늬가 흘러간다 ──
                if (kind == 6)
                {
                    float across = 1.0 - smoothstep(.2, 1.0, abs(p.x));
                    float streak = Fbm(float2(p.x * 3.0 + seed * 9.0, uv.y * 7.0 - t * 5.0));
                    float a = across * (.4 + .6 * streak) * alpha * life;
                    float3 light = _FireLookAmbient.rgb * .7 + _FireLookSunColor.rgb * _FireLookSunView.w * .5;
                    float3 c = float3(.78, .9, 1.0) * (light + .35);
                    return half4(c * a, a);
                }

                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }
    }
}
