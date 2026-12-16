// 꼭짓점 색 + 해 · 그림자 · 하늘 빛. 강둑 · 바위처럼 코드로 만든 면에 쓴다.
Shader "Bushfire/VertexLit"
{
    Properties
    {
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Snow ("Snow", Color) = (0.9, 0.93, 0.96, 1)
        _SnowAmount ("Snow amount", Range(0, 1)) = 0
        _Grain ("Gravel grain", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        CBUFFER_START(UnityPerMaterial)
            half4 _Tint, _Snow;
            float _SnowAmount, _Grain;
        CBUFFER_END
        float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
        float ValueNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            float2 u = f * f * (3 - 2 * f);
            return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), u.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), u.x), u.y);
        }
        // 화면 한 픽셀이 무늬보다 크면 옅어져 멀리서 지글거리지 않는다.
        float Detail(float2 worldXZ, float frequency)
        {
            float2 p = worldXZ * frequency;
            float fade = saturate(1.5 - max(fwidth(p.x), fwidth(p.y)) * 2);
            return (ValueNoise(p) - 0.5) * fade;
        }
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; half4 color : COLOR; float fog : TEXCOORD2; };
        Varyings Vert(Attributes input)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Varyings o;
            o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.color = input.color;
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            half4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                half3 base = i.color.rgb * _Tint.rgb;
                if (_Grain > 0)
                {
                    float patch = Detail(i.positionWS.xz, 0.22), pebble = Detail(i.positionWS.xz, 1.1);
                    base *= 1 + _Grain * (patch * 0.7 + pebble * 0.9);
                }
                half3 albedo = lerp(base, _Snow.rgb, _SnowAmount * saturate(n.y));
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 color = albedo * (SampleSH(n) + light.color * saturate(dot(n, light.direction)) * light.shadowAttenuation);
                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            half4 Frag(Varyings i) : SV_Target { return half4(normalize(i.normalWS), 0); }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            half Frag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }
    }
}
