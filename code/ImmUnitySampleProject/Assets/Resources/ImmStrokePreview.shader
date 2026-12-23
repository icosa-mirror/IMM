Shader "Hidden/IMM/StrokePreview"
{
    Properties
    {
        _Cull ("Cull", Float) = 0
        _ZWrite ("Write depth", Float) = 1
        _DepthBias ("Depth bias", Float) = 0
        _PreviewOpacity ("Preview opacity", Range(0, 1)) = 1
        _SelectionTint ("Selection tint", Color) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull [_Cull]
            ZWrite [_ZWrite]
            Offset 0, [_DepthBias]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ IMM_PREVIEW_VIEW_FADE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _SelectionTint;
                float _PreviewOpacity;
            CBUFFER_END
            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                #if defined(IMM_PREVIEW_VIEW_FADE)
                    float3 directionOS : TEXCOORD0;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings Vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS);
                o.color = v.color;
                o.color.rgb = lerp(o.color.rgb, _SelectionTint.rgb, _SelectionTint.a);
                o.color.a *= _PreviewOpacity;
                #if defined(IMM_PREVIEW_VIEW_FADE)
                    // Mixed selections use a zero direction for ordinary paint.
                    if (any(v.directionOS != 0))
                    {
                        float3 direction = TransformObjectToWorldDir(v.directionOS);
                        float3 ray = TransformObjectToWorld(v.positionOS) - GetCameraPositionWS();
                        float facing = saturate(dot(direction, SafeNormalize(ray)));
                        o.color.a *= facing * facing;
                    }
                #endif
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                #if defined(IMM_PREVIEW_VIEW_FADE)
                    clip(i.color.a - 1e-6);
                #endif
                return i.color;
            }
            ENDHLSL
        }
    }
}
