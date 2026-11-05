Shader "Custom/EnergyCore"
{
    // =====================================================================
    // 能量核 Shader
    // ---------------------------------------------------------------------
    // 给基地中心那个"发光球体"用的材质。四个效果叠加：
    //   1. Fresnel 边缘光：球体边缘亮、正对镜头处暗 → 看起来像"半透明的能量体"
    //   2. 内部流动：用噪声 + UV 滚动，制造"能量在涌动"的错觉
    //   3. 呼吸脉动：整体亮度按 sin 波起伏
    //   4. 受击变红：由脚本传入 _HitFlash 控制（0 = 正常，1 = 全红）
    //
    // 【为什么用 Additive 混合】
    //   能量体应该是"发光的"，用 Additive（加法混合）叠加到背景上，
    //   而不是像实体那样遮挡背景。这样即使球体很小，看起来也像"在发光" ✓
    //
    // 【注意】这个 shader 是纯英文的（ShaderLab 的 Properties 块不接受中文注释）。
    // =====================================================================
    Properties
    {
        [Header(Base)]
        _CoreColor ("Core Color", Color) = (0.35, 0.85, 1.0, 1)
        _EdgeColor ("Edge Color", Color) = (0.8, 0.98, 1.0, 1)
        _Intensity ("Intensity", Range(0, 6)) = 2.0

        [Header(Fresnel)]
        _FresnelPower ("Fresnel Power", Range(0.5, 8)) = 2.5
        _FresnelStrength ("Fresnel Strength", Range(0, 3)) = 1.5

        [Header(Flow)]
        _FlowSpeed ("Flow Speed", Float) = 0.6
        _FlowScale ("Flow Scale", Float) = 6.0
        _FlowStrength ("Flow Strength", Range(0, 1)) = 0.35

        [Header(Pulse)]
        _PulseSpeed ("Pulse Speed", Float) = 1.2
        _PulseAmount ("Pulse Amount", Range(0, 1)) = 0.25

        [Header(Hit Flash)]
        _HitFlash ("Hit Flash", Range(0, 1)) = 0
        _HitColor ("Hit Color", Color) = (1, 0.15, 0.1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Blend SrcAlpha One
        ZWrite Off
        Cull Back

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
            };

            CBUFFER_START(UnityPerMaterial)
                half4  _CoreColor;
                half4  _EdgeColor;
                half4  _HitColor;
                float  _Intensity;
                float  _FresnelPower;
                float  _FresnelStrength;
                float  _FlowSpeed;
                float  _FlowScale;
                float  _FlowStrength;
                float  _PulseSpeed;
                float  _PulseAmount;
                float  _HitFlash;
            CBUFFER_END

            // Cheap 3D value noise: enough for an energy swirl, no texture needed.
            float hash3(float3 p)
            {
                p = frac(p * 0.3183099 + float3(0.1, 0.2, 0.3));
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float noise3(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);

                float n000 = hash3(i + float3(0, 0, 0));
                float n100 = hash3(i + float3(1, 0, 0));
                float n010 = hash3(i + float3(0, 1, 0));
                float n110 = hash3(i + float3(1, 1, 0));
                float n001 = hash3(i + float3(0, 0, 1));
                float n101 = hash3(i + float3(1, 0, 1));
                float n011 = hash3(i + float3(0, 1, 1));
                float n111 = hash3(i + float3(1, 1, 1));

                float nx00 = lerp(n000, n100, f.x);
                float nx10 = lerp(n010, n110, f.x);
                float nx01 = lerp(n001, n101, f.x);
                float nx11 = lerp(n011, n111, f.x);

                float nxy0 = lerp(nx00, nx10, f.y);
                float nxy1 = lerp(nx01, nx11, f.y);

                return lerp(nxy0, nxy1, f.z);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS  = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.normalWS    = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                // 1) Fresnel: bright at the rim, dark facing the camera
                float3 N = normalize(IN.normalWS);
                float3 V = normalize(_WorldSpaceCameraPos - IN.positionWS);
                float fresnel = 1.0 - saturate(dot(N, V));
                fresnel = pow(fresnel, _FresnelPower) * _FresnelStrength;

                // 2) Internal flow: animate 3D noise through the object
                float3 flowPos = IN.positionWS * _FlowScale + float3(0, -_Time.y * _FlowSpeed, 0);
                float flow = noise3(flowPos);
                flow = smoothstep(0.35, 0.85, flow);

                // 3) Breathing pulse
                float pulse = 1.0 + sin(_Time.y * _PulseSpeed * 6.28318) * _PulseAmount;

                // 4) Combine
                float strength = (0.25 + fresnel + flow * _FlowStrength) * pulse * _Intensity;

                // Color: core color in the middle, edge color at the rim
                half3 col = lerp(_CoreColor.rgb, _EdgeColor.rgb, saturate(fresnel));

                // 5) Hit flash: blend towards red, and boost brightness a bit
                col = lerp(col, _HitColor.rgb, _HitFlash);
                strength *= 1.0 + _HitFlash * 1.5;

                return half4(col * strength, saturate(strength));
            }
            ENDHLSL
        }
    }
}
