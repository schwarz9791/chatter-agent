// 板の外周の帯。カーソルの周りを光らせ、近い角には L 字、辺の中ほどには棒のハンドルを出す。
// 頂点の object space の xy を板のローカル座標（m）として読む。色は白だけ（グラスの加算表示で暗い色は消える）
Shader "ChatterMascot/ScreenBoardFrame"
{
    Properties
    {
        _HalfSize ("Half Size", Vector) = (0.5, 0.5, 0, 0)
        _Band ("Band", Float) = 0.08
        _Cursor ("Cursor", Vector) = (0, 0, 0, 0)
        _GlowRadius ("Glow Radius", Float) = 0.3
        _Glow ("Glow", Range(0, 1)) = 0
        _Corner ("Corner Or Side", Vector) = (1, 1, 0, 0)
        _Handle ("Handle", Range(0, 1)) = 0
        _HandleReach ("Handle Reach", Float) = 0.05
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _HalfSize;
                float _Band;
                float4 _Cursor;
                float _GlowRadius;
                float _Glow;
                float4 _Corner;
                float _Handle;
                float _HandleReach;
            CBUFFER_END

            static const float GlowPeak = 0.6;
            static const float HandleOffset = 0.02;
            static const float HandleHalfThickness = 0.006;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 local : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.local = input.positionOS.xy;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.local;
                float2 a = abs(p) - _HalfSize.xy;
                float sd = length(max(a, 0.0)) + min(max(a.x, a.y), 0.0);

                // 帯の外周で切れて見えないよう、外側の半分で消えていく
                float band = 1.0 - smoothstep(_Band * 0.5, _Band, sd);
                float glowFalloff = 1.0 - saturate(length(p - _Cursor.xy) / _GlowRadius);
                float glow = _Glow * glowFalloff * glowFalloff * GlowPeak * band;

                // 外側の距離の等値線なので角は丸くなる。腕の端より先は端点までの距離で測る。
                // 端の丸みまで含めて、角から辺に沿って _HandleReach で終わる
                float arm = _HandleReach - HandleHalfThickness;
                float d = abs(sd - HandleOffset);
                float2 end1 = float2(-arm, HandleOffset);
                float2 end2 = float2(HandleOffset, -arm);
                if (a.x < -arm) d = length(a - end1);
                else if (a.y < -arm) d = length(a - end2);
                float inQuadrant = step(0.0, p.x * _Corner.x) * step(0.0, p.y * _Corner.y);

                // _Corner の成分の片方が 0 のときは辺。辺に沿って中点から _HandleReach までの棒（端は丸い）
                float2 along = abs(_Corner.x) > 0.5 ? float2(a.x, abs(p.y)) : float2(a.y, abs(p.x));
                float2 sideEnd = float2(along.x - HandleOffset, max(along.y - arm, 0.0));
                float isSide = step(abs(_Corner.x * _Corner.y), 0.5);
                float inHalf = step(0.0, p.x * _Corner.x + p.y * _Corner.y);
                d = lerp(d, length(sideEnd), isSide);
                inQuadrant = lerp(inQuadrant, inHalf, isSide);

                float daa = max(fwidth(d), 1e-5);
                float handle = _Handle * inQuadrant * saturate((HandleHalfThickness - d) / daa + 0.5);

                return half4(1, 1, 1, saturate(glow + handle));
            }
            ENDHLSL
        }
    }
}
