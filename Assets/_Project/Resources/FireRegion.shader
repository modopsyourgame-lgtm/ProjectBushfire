Shader "Bushfire/Fire Region"
{
    Properties
    {
        _Edge ("Edge", Color) = (1,.25,0,1)
        _Core ("Core", Color) = (1,.75,.2,1)
        _Motion ("Motion", Vector) = (0,0,0,0)
        _BedNoise ("Fire bed", 2D) = "gray" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-2" }
        Pass
        {
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BedNoise);
            SAMPLER(sampler_BedNoise);
            CBUFFER_START(UnityPerMaterial)
                half4 _Core;
                half4 _Edge;
                float4 _Motion;
            CBUFFER_END

            struct Vertex { float3 position : POSITION; float2 shape : TEXCOORD0; };
            struct Varying { float4 position : SV_POSITION; float3 field : TEXCOORD0; half2 shape : TEXCOORD1; };
            Varying Vert(Vertex input)
            {
                Varying output;
                float t = _Motion.x;
                float3 world = input.position;
                float2 wave = world.xz * .28;
                float upper = input.shape.x < 0.0 ? .30 : input.shape.y;
                world.x += upper * (sin(wave.x + wave.y - t * 4.6) * .75);
                world.z += upper * (sin(wave.x - wave.y - t * 5.2) * .65);
                world.y += upper * (sin(dot(wave, float2(1.3, .8)) - t * 6.0) * .45);
                output.position = TransformWorldToHClip(world);
                output.field = float3(input.position.xz * .44, t);
                output.shape = input.shape;
                return output;
            }

            half4 Frag(Varying input) : SV_Target
            {
                half h = input.shape.y;
                float t = input.field.z;
                if (input.shape.x < 0.0h)
                {
                    float2 p = input.field.xy * .038;
                    half grain = SAMPLE_TEXTURE2D(_BedNoise, sampler_BedNoise, p + t * float2(-.046, .018)).r;
                    float2 diagonal = float2(p.x * .6 + p.y * .8, p.y * .6 - p.x * .8);
                    half fine = SAMPLE_TEXTURE2D(_BedNoise, sampler_BedNoise, diagonal * .44 + t * float2(.013, -.025)).r;
                    half flicker = smoothstep(.32h, .77h, lerp(grain, fine, .47h));
                    half amount = smoothstep(0.0h, .46h, h) * lerp(.12h, .60h, flicker) * _Motion.y;
                    return half4(lerp(_Edge.rgb, _Core.rgb, flicker * .63h) * amount, 0.0h);
                }
                float phase = dot(input.field.xy, float2(.78, 1.13));
                half noise = .55h + .27h * sin(phase - t * 7.0 - h * 9.5)
                    + .18h * sin(phase * 2.1 + input.field.y - t * 5.1 - h * 15.0);
                half tongue = 1.0h - smoothstep(noise * .58h + .2h, noise * .60h + .43h, h);
                half skirt = smoothstep(0.0h, .13h, h) * (1.0h - smoothstep(.72h, 1.0h, h));
                half glow = skirt * tongue * lerp(.44h, .86h, noise) * input.shape.x * _Motion.y;
                return half4(lerp(_Edge.rgb, _Core.rgb, saturate(.88h - .86h * h + .15h * noise)) * glow, 0.0h);
            }
            ENDHLSL
        }
    }
}
