Shader "Bushfire/Fire Volume"
{
    Properties
    {
        _Core ("Core", Color) = (1,1,1,1)
        _Edge ("Edge", Color) = (1,1,1,1)
        _Motion ("Motion", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-2" }
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One One, Zero One
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Core;
                half4 _Edge;
                float4 _Motion;
            CBUFFER_END

            struct Model
            {
                float3 position : POSITION;
                float2 shape : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Screen
            {
                float4 position : SV_POSITION;
                float3 flow : TEXCOORD0;
                half2 shape : TEXCOORD1;
            };

            Screen Vert(Model input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 origin = TransformObjectToWorld(float3(0,0,0));
                float seed = frac(sin(dot(origin.xz, float2(.431,.213))) * 43758.5453);
                float phase = seed * 6.2831853;
                float clock = _Motion.x * lerp(.85, 1.15, seed);
                float height = input.shape.x;
                float3 flamePosition = input.position;
                float2 curl = sin(float2(phase, phase + 1.7) + height * float2(10.0, 14.0) - clock * 8.3);
                flamePosition.xz += curl * (.075 * height);
                flamePosition.xz *= 1.0 + .08 * sin(height * 21.0 - clock * 10.0 + phase);
                Screen output;
                output.position = TransformObjectToHClip(flamePosition);
                output.flow = float3(input.position.xz * 3.4, height * 3.8 - clock * 2.7 + phase);
                output.shape = input.shape;
                return output;
            }

            half4 Frag(Screen input) : SV_Target
            {
                half h = input.shape.x;
                half inner = input.shape.y;
                float3 p = input.flow;
                half turbulence = .5h + .22h * sin(p.z * 8.0 + sin(dot(p.xy, float2(9,6))) * 2.1)
                    + .26h * sin(p.z * 15.0 + sin(dot(p.xy, float2(-5,12))) * 1.7);
                half edges = smoothstep(0.0h, .13h, h) * (1.0h - smoothstep(.72h, 1.0h, h));
                half tongues = smoothstep(.22h + h * .30h, .75h, turbulence);
                half heat = saturate(.34h + .52h * inner - .45h * h + .23h * tongues);
                half glow = edges * tongues * lerp(.31h, .83h, inner) * _Motion.y;
                return half4(lerp(_Edge.rgb, _Core.rgb, heat) * glow, 0.0h);
            }
            ENDHLSL
        }
    }
}
