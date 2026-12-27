// ウィジェットの .glb を描く。シーンの光源は見ず、斜め上からの決め打ちの陰影だけを付ける。
// ★ プロパティ名は URP/Lit に合わせること。UniGLTF がその名前で読み書きする
Shader "ChatterMascot/WidgetLit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _Cutoff ("Cutoff", Range(0, 1)) = 0.5
        [HDR] _EmissionColor ("Emission Color", Color) = (0, 0, 0)
        _EmissionMap ("Emission Map", 2D) = "white" {}

        _Surface ("Surface", Float) = 0
        _Blend ("Blend", Float) = 0
        _AlphaClip ("Alpha Clip", Float) = 0
        _SrcBlend ("Src Blend", Float) = 1
        _DstBlend ("Dst Blend", Float) = 0
        _ZWrite ("ZWrite", Float) = 1
        _Cull ("Cull", Float) = 2

        // 描画には使わない。無いと UniGLTF が材質を組むときにエラーを出す
        [HideInInspector] _WorkflowMode ("", Float) = 1
        [HideInInspector] _SmoothnessTextureChannel ("", Float) = 0
        [HideInInspector] _Smoothness ("", Float) = 0.5
        [HideInInspector] _Metallic ("", Float) = 0
        [HideInInspector] _MetallicGlossMap ("", 2D) = "white" {}
        [HideInInspector] _SpecGlossMap ("", 2D) = "white" {}
        [HideInInspector] _BumpScale ("", Float) = 1
        [HideInInspector] _BumpMap ("", 2D) = "bump" {}
        [HideInInspector] _OcclusionStrength ("", Float) = 1
        [HideInInspector] _OcclusionMap ("", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            // ★ アルファは重ねて書く。描いた所のアルファが 0 だと、部屋の映像に抜けてしまう
            Blend [_SrcBlend] [_DstBlend], One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_EmissionMap);
            SAMPLER(sampler_EmissionMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half4 _EmissionColor;
                half _Cutoff;
                half _Surface;
                half _AlphaClip;
            CBUFFER_END

            // 光の来る向き（ワールド）。キャラクターの正面はワールド -Z なので、見る人の側の斜め上に置く
            static const float3 LightDirection = normalize(float3(0.35, 0.85, -0.4));
            // 光の当たらない面の明るさ（リニア）
            static const half Shadow = 0.45;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input, bool front : SV_IsFrontFace) : SV_Target
            {
                half4 color = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor * input.color;
                clip(_AlphaClip > 0.5 ? color.a - _Cutoff : 1.0);

                float3 normal = normalize(input.normalWS) * (front ? 1.0 : -1.0);
                half lit = saturate(dot(normal, LightDirection) * 0.5 + 0.5);
                color.rgb *= lerp(Shadow, 1.0, lit);
                color.rgb += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
                color.a = _Surface > 0.5 ? color.a : 1.0;
                return color;
            }
            ENDHLSL
        }
    }
}
