Shader "Bushfire/Fire Billboard"
{
    Properties
    {
        _FlameTex ("Flame", 2D) = "black" {}
        _SparkTex ("Spark", 2D) = "black" {}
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
                return output;
            }

            TEXTURE2D(_FlameTex);
            SAMPLER(sampler_FlameTex);
            TEXTURE2D(_SparkTex);
            SAMPLER(sampler_SparkTex);

            // Keep the silhouettes in step with FireEffects' center-ray mask.
            float FlameMask(float2 uv, float seed, float phase)
            {
                float bend = .11 * sin((phase + seed - uv.y * .23) * 6.2831853) * uv.y;
                float2 sampleUv = float2(.5 + (uv.x - .5) * .77 + bend, lerp(.14, .86, uv.y));
                float edges = smoothstep(0.0, 1.0, uv.x * 11) * smoothstep(0.0, 1.0, (1.0 - uv.x) * 11)
                    * smoothstep(0.0, 1.0, uv.y * 12) * smoothstep(0.0, 1.0, (1.0 - uv.y) * 10);
                return SAMPLE_TEXTURE2D(_FlameTex, sampler_FlameTex, sampleUv).a * edges;
            }

            float SmokeMask(float2 uv, float seed, float age)
            {
                float2 center = uv - .5;
                float core = smoothstep(0.0, 1.0, (1.0 - dot(center * center, float2(7.0, 6.0))) * 1.4);
                float2 lobe = center - float2((seed - .5) * .35, .12 + age * .07);
                float crown = smoothstep(0.0, 1.0, 1.0 - dot(lobe * lobe, float2(13.0, 14.0)));
                return max(.86 * core, .77 * crown);
            }

            half4 BillboardFragment(Varyings input) : SV_Target
            {
                float phase = input.shape.w;
                if (phase < 0.0)
                {
                    half opacity = input.color.a * SmokeMask(input.shape.xy, input.shape.z, -1.0 - phase);
                    return half4(input.color.rgb * opacity, opacity);
                }
                half amount = input.color.a * (phase >= 1.0
                    ? SAMPLE_TEXTURE2D(_SparkTex, sampler_SparkTex, input.shape.xy).a
                    : FlameMask(input.shape.xy, input.shape.z, phase));
                return half4(input.color.rgb * amount, 0.0);
            }
            ENDHLSL
        }
    }
}
