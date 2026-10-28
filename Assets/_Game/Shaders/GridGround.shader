Shader "Custom/GridGround"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.04, 0.05, 0.10, 1)
        _LineColor ("Line Color", Color) = (0.25, 0.65, 1.0, 1)
        _GridSize  ("Grid Size", Float) = 1.0
        _GridOffset ("Grid Offset (偶数图0/奇数图0.5)", Float) = 0.5
        _LineWidth ("Line Width", Range(0.001, 0.08)) = 0.02
        _LineGlow  ("Line Glow", Float) = 2.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }
        LOD 100

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                half4  _BaseColor;
                half4  _LineColor;
                float  _GridSize;
                float  _GridOffset;
                float  _LineWidth;
                float  _LineGlow;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS  = TransformObjectToWorld(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // 减去网格相位偏移 _GridOffset：
                //   偶数尺寸：格子中心在半整数、边界在整数 → offset 0
                //   奇数尺寸：格子中心在整数、边界在半整数 → offset 0.5
                float2 g = IN.positionWS.xz / _GridSize - _GridOffset;

                // 到最近整数（网格线=格子边界）的距离：0 = 正好在线上，0.5 = 格子中心
                float2 dist = abs(g - round(g));

                // 相邻像素对应的“格”宽度（屏幕导数 fwidth），用来做抗锯齿过渡
                float2 fw = fwidth(g);

                // 线宽取“设定值”和“约一像素”的较大者：
                // 近处按设定宽度，远处自动收成约一像素且保持亮度，不闪不淡
                float2 w = max(float2(_LineWidth, _LineWidth), fw);
                float2 lineAA = 1.0 - smoothstep(w - fw, w + fw, dist);
                float lineMask = max(lineAA.x, lineAA.y);

                half3 color = lerp(_BaseColor.rgb, _LineColor.rgb * _LineGlow, lineMask);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
