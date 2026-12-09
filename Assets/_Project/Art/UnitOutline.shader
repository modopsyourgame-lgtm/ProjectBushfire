Shader "Hidden/Bushfire/UnitOutline"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _UnitOutlineMaskValue;
            float4 _UnitOutlineBounds;
            float4 _UnitOutlineSampleSize;
            half4 _UnitOutlineDarkEdge;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Unit silhouette mask"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex MaskVertex
            #pragma fragment MaskFragment

            float4 MaskVertex(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            half4 MaskFragment() : SV_Target
            {
                return _UnitOutlineMaskValue;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Occluded unit outlines"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment

            TEXTURE2D_X(_UnitOutlineMask);

            float4 OutlineVertex(uint vertexID : SV_VertexID) : SV_POSITION
            {
                const float2 corners[6] = {
                    float2(0, 0), float2(0, 1), float2(1, 1),
                    float2(0, 0), float2(1, 1), float2(1, 0)
                };
                float2 viewport = lerp(_UnitOutlineBounds.xy, _UnitOutlineBounds.zw, corners[vertexID]);
                float2 clip = viewport * 2 - 1;
                return float4(clip.x, clip.y * _ProjectionParams.x, UNITY_NEAR_CLIP_VALUE, 1);
            }

            float4 MaskAt(float2 pixel)
            {
                int2 texel = int2(clamp(pixel, 0, _UnitOutlineSampleSize.zw));
                return LOAD_TEXTURE2D_X(_UnitOutlineMask, texel);
            }

            float4 NearestEdge(float4 current, float4 sample, float center)
            {
                // 한 유닛의 서브메시는 내부 선을 만들지 않는다. 겹치는 유닛은
                // 앞에 놓인 마스크의 값이 더 크므로 맞닿은 쪽 외곽선도 남는다.
                return (sample.a > max(center, current.a)) ? sample : current;
            }

            half4 OutlineFragment(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 pixel = positionCS.xy;
                float center = MaskAt(pixel).a;
                float2 inner = _UnitOutlineSampleSize.xy * 0.5;
                float2 outer = _UnitOutlineSampleSize.xy;
                float4 edge = 0;
                edge = NearestEdge(edge, MaskAt(pixel + float2( inner.x, 0)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(-inner.x, 0)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(0,  inner.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(0, -inner.y)), center);
                if (edge.a > 0) return half4(edge.rgb, 1);

                edge = NearestEdge(edge, MaskAt(pixel + float2( inner.x,  inner.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(-inner.x,  inner.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2( inner.x, -inner.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(-inner.x, -inner.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2( outer.x, 0)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(-outer.x, 0)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(0,  outer.y)), center);
                edge = NearestEdge(edge, MaskAt(pixel + float2(0, -outer.y)), center);
                clip(edge.a - 0.001);
                return _UnitOutlineDarkEdge;
            }
            ENDHLSL
        }
    }
}
