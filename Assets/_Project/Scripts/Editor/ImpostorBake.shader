// 임포스터 굽기 전용 — 알베도에 부드러운 위쪽 빛만 입혀 알파 1로. 실행 중 빛은 나무 셰이더가 다시 곱한다.
Shader "Hidden/Bushfire/ImpostorBake"
{
    Properties { _BaseMap ("Albedo", 2D) = "white" {} }
    SubShader
    {
        Pass
        {
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _BaseMap;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 normal : TEXCOORD1; float y : TEXCOORD2; float3 local : TEXCOORD3; };
            v2f Vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.y = v.vertex.y;
                o.local = v.vertex.xyz;
                return o;
            }
            float4 Frag(v2f i) : SV_Target
            {
                float3 albedo = tex2D(_BaseMap, i.uv).rgb;
                float shade = 0.72 + 0.28 * saturate(dot(normalize(i.normal), normalize(float3(0.3, 0.9, 0.3))));
                shade *= 0.85 + 0.15 * saturate(i.y * 1.6);     // 아래쪽 잎은 조금 어둡게
                shade *= lerp(0.68, 1.0, saturate(length(i.local - float3(0, 0.66, 0)) * 3.2));   // 나무 셰이더의 안쪽 어둠과 같게
                return float4(albedo * shade, 1);
            }
            ENDHLSL
        }
    }
}
