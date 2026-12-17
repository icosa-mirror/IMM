Shader "Hidden/IMM/BrushGrid"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Grid
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            float3 _Tip;
            float4x4 _WorldToScene;

            half4 Grid(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.positionCS.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    clip(depth - 1e-6);
                #else
                    clip(0.999999 - depth);
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
                #endif
                float3 world = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float distanceToTip = length(world - _Tip);
                clip(0.18 - distanceToTip);

                // Lines on the visible surface, fixed to scene coordinates during navigation.
                float3 cell = mul(_WorldToScene, float4(world, 1)).xyz * 200.0;
                float3 footprint = max(fwidth(cell), 1e-5);
                float3 lineDistance = abs(frac(cell + 0.5) - 0.5) / footprint;
                float3 visible = smoothstep(0.001, 0.01, footprint) * (1 - smoothstep(0.25, 0.5, footprint));
                float3 strength = visible * saturate(1.5 - lineDistance);
                float peak = max(strength.x, max(strength.y, strength.z));
                float fade = 1 - smoothstep(0.06, 0.18, distanceToTip);
                return half4(0.42, 0.54, 0.68, peak * fade * 0.48);
            }
            ENDHLSL
        }
    }
}
