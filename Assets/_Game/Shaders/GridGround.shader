Shader "Custom/GridGround"
{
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

        [Header(Grid)]
        _LineColor ("Line Darken Factor", Color) = (0.55, 0.5, 0.42, 1)
        _GridSize  ("Grid Size", Float) = 1.0
        _GridOffset ("Grid Offset", Float) = 0.5
        _LineWidth ("Line Width", Range(0.001, 0.1)) = 0.012
        _LineOpacity ("Line Opacity", Range(0, 1)) = 0.4
        _LineSoftness ("Line Softness", Range(0.0001, 0.05)) = 0.004

        [Header(Edge Fade)]
        _EdgeFadeStart ("Edge Fade Start", Range(0, 1)) = 0.85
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
                half4  _LineColor;
                half4  _EdgeFadeColor;
                float  _Tiling;
                float  _TextureStrength;
                float  _NormalStrength;
                float  _AOStrength;
                float  _GridSize;
                float  _GridOffset;
                float  _LineWidth;
                float  _LineOpacity;
                float  _LineSoftness;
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

                // ===== 1) Albedo: base color =====
                half3 groundColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, worldUV).rgb;

                // ===== 2) Normal: perturb the surface direction =====
                half3 normalSample = UnpackNormal(SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, worldUV));

                float3 N = normalize(IN.normalWS);
                float3 T = normalize(IN.tangentWS.xyz - N * dot(N, IN.tangentWS.xyz));
                float3 B = cross(N, T) * IN.tangentWS.w;
                float3x3 TBN = float3x3(T, B, N);

                half3 detailN = lerp(half3(0, 0, 1), normalSample, saturate(_NormalStrength));
                float3 worldNormal = normalize(mul(detailN, TBN));

                // ===== 3) Roughness: how matte the surface is =====
                //    1 = fully rough (dirt), 0 = mirror.
                //    We use it to scale the specular highlight: rough = no highlight.
                half roughness = SAMPLE_TEXTURE2D(_RoughnessTex, sampler_RoughnessTex, worldUV).r;
                // Convert roughness to a "specular intensity": rough surface -> almost no spec
                half specularMask = 1.0h - roughness;
                // Dirt is matte, so keep the specular very subtle even where roughness is low
                specularMask *= 0.15h;

                // ===== 4) Ambient Occlusion: darken crevices =====
                //    AO is stored in the G channel of the combined mask texture.
                //    A value of 1 = fully open, 0 = deep crevice (no ambient light).
                half ao = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, worldUV).g;
                ao = lerp(1.0h, ao, saturate(_AOStrength));

                // ===== 5) Lighting =====
                Light mainLight = GetMainLight();
                float ndotl = dot(worldNormal, mainLight.direction) * 0.5 + 0.5;
                float bright = ndotl * 0.75 + 0.25;

                // Diffuse (with AO applied: crevices receive less light)
                half3 diffuse = groundColor * mainLight.color * bright * ao;

                // Cheap specular: Blinn-Phong style highlight, scaled by roughness
                float3 viewDir = normalize(_WorldSpaceCameraPos - IN.positionWS);
                float3 halfDir = normalize(mainLight.direction + viewDir);
                float spec = pow(saturate(dot(worldNormal, halfDir)), 32.0);
                half3 specular = mainLight.color * spec * specularMask;

                half3 lit = diffuse + specular;

                // Blend between "flat shaded" and "fully lit" by _TextureStrength
                half3 baseCol = lerp(groundColor * 0.6 * ao, lit, _TextureStrength);

                // ===== 6) Grid lines (darken only, no glow) =====
                float2 g = IN.positionWS.xz / _GridSize - _GridOffset;
                float2 dist = abs(g - round(g));
                float2 fw = fwidth(g);

                float2 aa = clamp(fw, 0.0001, max(0.0001, _LineWidth * 0.6));
                float2 halfW = max(_LineWidth * 0.5, aa * 0.5);
                float2 lineAA = 1.0 - smoothstep(halfW - aa, halfW + aa, dist);
                float lineMask = max(lineAA.x, lineAA.y);

                half3 darkened = baseCol * _LineColor.rgb;
                half3 withGrid = lerp(baseCol, darkened, lineMask * _LineOpacity);

                // ===== 7) Edge fade into surrounding vegetation =====
                float2 fromCenter = abs(IN.positionWS.xz);
                float normDist = max(fromCenter.x, fromCenter.y) / max(0.001, _MapHalfSize);
                float fade = smoothstep(_EdgeFadeStart, _EdgeFadeEnd, normDist);
                half3 finalColor = lerp(withGrid, _EdgeFadeColor.rgb, fade);

                return half4(finalColor, 1.0);
            }
            ENDHLSL
        }
    }
}
