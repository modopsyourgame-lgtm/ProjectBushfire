Shader "Bushfire/Fire Billboard"
{
    Properties
    {
        _FlameTex ("Flame", 2D) = "black" {}
        _SparkTex ("Spark", 2D) = "black" {}
        _SmokeTex ("Smoke", 2D) = "black" {}
        [HideInInspector] _ColumnFadeRange ("Near Fade", Vector) = (28,100,0,0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Name "Billboards"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha, Zero One
            ZTest LEqual
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex BillboardVertex
            #pragma fragment BillboardFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float4 shape : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float4 shape : TEXCOORD0;
                float3 worldPosition : TEXCOORD1;
            };

            Varyings BillboardVertex(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.color = input.color;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                    output.color.rgb = SRGBToLinear(input.color.rgb);
                #endif
                output.shape = input.shape;
                output.worldPosition = TransformObjectToWorld(input.positionOS);
                return output;
            }

            TEXTURE2D(_SparkTex);
            SAMPLER(sampler_SparkTex);
            TEXTURE2D(_SmokeTex);
            SAMPLER(sampler_SmokeTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _ColumnFadeRange;
            CBUFFER_END

            // FireEffects.ColumnMask mirrors this coverage for the unit outline ray.
            half ColumnMask(float2 uv, float seed, float phase, bool root)
            {
                float center = .5 + .075 * sin(uv.y * 11.0 - phase * 6.2831853 + seed * 4.0) * uv.y;
                float span = root ? lerp(.45, .17, uv.y) : lerp(.135, .49, uv.y);
                float across = (uv.x - center) / span;
                float profile = 1.0 - smoothstep(.43, 1.0, abs(across));
                half grain = SAMPLE_TEXTURE2D(_SmokeTex, sampler_SmokeTex,
                    float2(.5 + across * .42, frac(uv.y * 3.4 - phase))).a;
                half alpha = root ? lerp(.86h, 0.0h, smoothstep(.72, 1.0, uv.y)) : lerp(1.0h, .65h, uv.y);
                return profile * (.55h + .45h * grain) * alpha;
            }

            half4 BillboardFragment(Varyings input) : SV_Target
            {
                float phase = input.shape.w;
                if (phase < 0.0)
                {
                    bool root = phase <= -7.0;
                    bool trunk = phase <= -3.0 && phase > -5.0;
                    half coverage = root || trunk
                        ? ColumnMask(input.shape.xy, input.shape.z, -phase - (root ? 7.0 : 3.0), root)
                        : saturate(SAMPLE_TEXTURE2D(_SmokeTex, sampler_SmokeTex, input.shape.xy).a * 1.35h);
                    half fade = phase > -3.0 ? 1.0h : smoothstep(_ColumnFadeRange.x, _ColumnFadeRange.y,
                        distance(_WorldSpaceCameraPos, input.worldPosition));
                    half opacity = input.color.a * coverage * fade;
                    return half4(input.color.rgb * opacity, opacity);
                }
                half amount = input.color.a * SAMPLE_TEXTURE2D(_SparkTex, sampler_SparkTex, input.shape.xy).a;
                return half4(input.color.rgb * amount, 0.0);
            }
            ENDHLSL
        }
    }
}
