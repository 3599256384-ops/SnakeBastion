Shader "Custom/GridGround"
{
    // =====================================================================
    // 地面着色器
    // ---------------------------------------------------------------------
    // 【历史】这个 shader 原名 GridGround，早期会用 `_LineOpacity` 画一层格子线，
    //   用来配合"蛇按格子移动"的玩法（一眼看出可行走范围）。
    //
    // 【为什么现在删掉格子线】
    //   蛇已改成连续世界坐标自由移动，**格子不再参与任何玩法判定**（只剩敌人 BFS 用它算路径，
    //   玩家完全看不到）。地面上的格线纯粹是视觉噪音，还容易让人误以为有格子限制 ✗
    //   所以本次把所有 `_Line*` / `_Grid*` 代码与参数全部移除，只保留：
    //     地面贴图 + 法线 + 粗糙度 + AO + 光照 + 边缘淡出
    //
    // 【为什么保留边缘淡出】
    //   地图边缘如果硬切，会看到一条突兀的直线。
    //   用 smoothstep 把最外圈渐变成"远处植被色"，视觉上自然过渡到背景 ✓
    // =====================================================================
    Properties
    {
        [Header(Ground Texture)]
        _MainTex ("Ground Color", 2D) = "white" {}
        _NormalTex ("Ground Normal", 2D) = "bump" {}
        _RoughnessTex ("Ground Roughness (R)", 2D) = "white" {}
        _AOTex ("Ground AO (G)", 2D) = "white" {}
        _Tiling ("Texture Tiling", Float) = 2.0
        _TextureStrength ("Texture Strength", Range(0, 1)) = 1.0
        _NormalStrength ("Normal Strength", Range(0, 2)) = 1.0
        _AOStrength ("AO Strength", Range(0, 1)) = 1.0

        [Header(Edge Fade)]
        _EdgeFadeStart ("Edge Fade Start", Range(0, 1)) = 0.92
        _EdgeFadeEnd   ("Edge Fade End", Range(0, 1)) = 1.0
        _EdgeFadeColor ("Edge Fade Color", Color) = (0.18, 0.22, 0.15, 1)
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float4 tangentWS   : TEXCOORD2;
            };

            TEXTURE2D(_MainTex);       SAMPLER(sampler_MainTex);
            TEXTURE2D(_NormalTex);     SAMPLER(sampler_NormalTex);
            TEXTURE2D(_RoughnessTex);  SAMPLER(sampler_RoughnessTex);
            TEXTURE2D(_AOTex);         SAMPLER(sampler_AOTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4  _EdgeFadeColor;
                float  _Tiling;
                float  _TextureStrength;
                float  _NormalStrength;
                float  _AOStrength;
                float  _EdgeFadeStart;
                float  _EdgeFadeEnd;
                float  _MapHalfSize;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS  = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.normalWS    = TransformObjectToWorldNormal(IN.normalOS);
                OUT.tangentWS   = float4(TransformObjectToWorldDir(IN.tangentOS.xyz), IN.tangentOS.w);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 worldUV = IN.positionWS.xz / max(0.001, _Tiling);

                // ===== 1) Albedo =====
                half3 groundColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, worldUV).rgb;

                // ===== 2) Normal =====
                half3 normalSample = UnpackNormal(SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, worldUV));

                float3 N = normalize(IN.normalWS);
                float3 T = normalize(IN.tangentWS.xyz - N * dot(N, IN.tangentWS.xyz));
                float3 B = cross(N, T) * IN.tangentWS.w;
                float3x3 TBN = float3x3(T, B, N);

                half3 detailN = lerp(half3(0, 0, 1), normalSample, saturate(_NormalStrength));
                float3 worldNormal = normalize(mul(detailN, TBN));

                // ===== 3) Roughness =====
                half roughness = SAMPLE_TEXTURE2D(_RoughnessTex, sampler_RoughnessTex, worldUV).r;
                half specularMask = 1.0h - roughness;
                specularMask *= 0.15h;

                // ===== 4) AO =====
                half ao = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, worldUV).g;
                ao = lerp(1.0h, ao, saturate(_AOStrength));

                // ===== 5) Lighting =====
                Light mainLight = GetMainLight();
                float ndotl = dot(worldNormal, mainLight.direction) * 0.5 + 0.5;
                float bright = ndotl * 0.75 + 0.25;

                half3 diffuse = groundColor * mainLight.color * bright * ao;

                float3 viewDir = normalize(_WorldSpaceCameraPos - IN.positionWS);
                float3 halfDir = normalize(mainLight.direction + viewDir);
                float spec = pow(saturate(dot(worldNormal, halfDir)), 32.0);
                half3 specular = mainLight.color * spec * specularMask;

                half3 lit = diffuse + specular;
                half3 baseCol = lerp(groundColor * 0.6 * ao, lit, _TextureStrength);

                // ===== 6) 边缘淡出 =====
                //   把最外圈渐变成"远处植被色"，地图边缘不会出现生硬的直线 ✓
                //   注意：这里没有任何格子线计算 —— 格线已随格子玩法一起移除。
                float2 fromCenter = abs(IN.positionWS.xz);
                float normDist = max(fromCenter.x, fromCenter.y) / max(0.001, _MapHalfSize);
                float fade = smoothstep(_EdgeFadeStart, _EdgeFadeEnd, normDist);
                half3 finalColor = lerp(baseCol, _EdgeFadeColor.rgb, fade);

                return half4(finalColor, 1.0);
            }
            ENDHLSL
        }
    }
}
