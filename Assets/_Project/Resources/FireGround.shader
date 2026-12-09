Shader "Bushfire/Fire Ground"
{
    Properties
    {
        _Mask ("Fire and Char Mask", 2D) = "black" {}
        _Ember ("Ember", Color) = (1,1,1,1)
        _Char ("Char", Color) = (0,0,0,1)
        _GlowColor ("Glow", Color) = (1,1,1,1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-5" }
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_Mask);
            SAMPLER(sampler_Mask);

            CBUFFER_START(UnityPerMaterial)
                half4 _Ember;
                half4 _Char;
                half4 _GlowColor;
            CBUFFER_END

            struct Model { float4 position : POSITION; float2 uv : TEXCOORD0; };
            struct Screen { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };

            Screen Vert(Model input)
            {
                Screen output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Screen input) : SV_Target
            {
                half4 mask = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, input.uv);
                half ember = smoothstep(.04h, .86h, mask.r);
                half soot = smoothstep(.04h, .86h, mask.g);
                half alpha = saturate(.48h * ember + .84h * soot);
                return half4(lerp(_Char.rgb, _Ember.rgb, .72h * ember) * alpha + _GlowColor.rgb * (mask.a * .23h), alpha);
            }
            ENDHLSL
        }
    }
}
