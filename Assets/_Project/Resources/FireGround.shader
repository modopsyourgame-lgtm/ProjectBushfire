Shader "Bushfire/Fire Ground"
{
    Properties
    {
        _Mask ("Fire and Char Mask", 2D) = "black" {}
        _Ember ("Ember", Color) = (1,1,1,1)
        _Char ("Char", Color) = (0,0,0,1)
        _GlowColor ("Glow", Color) = (1,1,1,1)
        _BedNoise ("Fire bed", 2D) = "gray" {}
        _BedClock ("Fire bed motion", Vector) = (0,0,0,0)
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
            TEXTURE2D(_BedNoise);
            SAMPLER(sampler_BedNoise);

            CBUFFER_START(UnityPerMaterial)
                half4 _Ember;
                half4 _Char;
                half4 _GlowColor;
                float4 _BedClock;
            CBUFFER_END

            struct Model { float4 position : POSITION; float2 uv : TEXCOORD0; };
            struct Screen { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float2 bed : TEXCOORD1; };

            Screen Vert(Model input)
            {
                Screen output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uv = input.uv;
                output.bed = TransformObjectToWorld(input.position.xyz).xz * .0167;
                return output;
            }

            half4 Frag(Screen input) : SV_Target
            {
                half4 mask = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, input.uv);
                half ember = smoothstep(.04h, .86h, mask.r);
                half soot = smoothstep(.04h, .86h, mask.g);
                half alpha = saturate(.48h * ember + .84h * soot);
                half3 glow = _GlowColor.rgb * (mask.a * .23h);
                if (_BedClock.y > 0.0 && mask.r > .32h)
                {
                    half grain = SAMPLE_TEXTURE2D(_BedNoise, sampler_BedNoise,
                        input.bed + _BedClock.x * float2(-.043, .025)).r;
                    half bite = smoothstep(.31h, .77h, grain) * smoothstep(.32h, .80h, mask.r);
                    glow += lerp(_Ember.rgb, _GlowColor.rgb, .45h) * (.33h * bite);
                }
                return half4(lerp(_Char.rgb, _Ember.rgb, .72h * ember) * alpha + glow, alpha);
            }
            ENDHLSL
        }
    }
}
