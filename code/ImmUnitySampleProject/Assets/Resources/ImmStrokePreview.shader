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
            #pragma require integers : IMM_PREVIEW_VIEW_FADE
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
                    float4 fadeData : TEXCOORD0;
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
                    // Zero is reserved for ordinary ink in a mixed selection.
                    uint packed = (uint)v.fadeData.w;
                    if (packed != 0)
                    {
                        float3 bytes = uint3(packed, packed >> 8, packed >> 16) & 255u;
                        float3 direction = TransformObjectToWorldDir(bytes / 127.5 - 1.0);
                        // Match the native head-to-centre ray in both eyes.
                        #if defined(USING_STEREO_MATRICES)
                            float3 head = 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
                        #else
                            float3 head = GetCameraPositionWS();
                        #endif
                        float3 ray = TransformObjectToWorld(v.fadeData.xyz) - head;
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
