// 건물 임포스터 굽기 전용(도시 다듬기 · 2026-12-16) — 알베도에 부드러운 위쪽 빛만 입혀 알파 1로. 실행 중 빛은 임포스터 셰이더가 다시 곱한다.
Shader "Hidden/Bushfire/BuildingImpostorBake"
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
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 normal : TEXCOORD1; };
            v2f Vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }
            float4 Frag(v2f i, float facing : VFACE) : SV_Target
            {
                float3 albedo = tex2D(_BaseMap, i.uv).rgb;
                float3 n = normalize(i.normal) * (facing > 0 ? 1 : -1);
                // 지붕은 밝게, 벽은 방향에 따라 조금씩 다르게(굽는 방향과 무관한 고정 빛 — 실행 중 빛이 다시 곱해진다).
                float shade = 0.66 + 0.34 * saturate(dot(n, normalize(float3(0.35, 0.8, 0.25))));
                return float4(albedo * shade, 1);
            }
            ENDHLSL
        }
    }
}
