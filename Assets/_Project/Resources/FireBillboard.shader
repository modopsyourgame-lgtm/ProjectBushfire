Shader "Bushfire/Fire Billboard"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Name "Billboards"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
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

            float Triangle(float value)
            {
                return 1.0 - abs(2.0 * frac(value) - 1.0);
            }

            // Keep the silhouettes in step with FireEffects' center-ray mask.
            float FlameMask(float2 uv, float seed, float phase)
            {
                float bend = (seed - .5) * .26 * uv.y + (Triangle(phase) - .5) * .25 * uv.y * uv.y;
                float taper = .07 + .32 * (1.0 - uv.y);
                float core = smoothstep(0.0, 1.0, (taper - abs(uv.x - .5 - bend)) * 9.0);
                float tip = smoothstep(0.0, 1.0, (1.0 - uv.y) * 7.0) * smoothstep(0.0, 1.0, uv.y * 17.0);
                float rise = Triangle(uv.y * 2.6 - phase * 1.7 + seed);
                return core * tip * (.53 + .47 * rise);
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
                float mask = phase < 0.0
                    ? SmokeMask(input.shape.xy, input.shape.z, -1.0 - phase)
                    : FlameMask(input.shape.xy, input.shape.z, phase);
                return half4(input.color.rgb, input.color.a * mask);
            }
            ENDHLSL
        }
    }
}
