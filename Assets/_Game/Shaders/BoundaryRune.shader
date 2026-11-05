Shader "Custom/BoundaryRune"
{
    Properties
    {
        [Header(Core)]
        _GlowColor ("Glow Color", Color) = (0.45, 0.95, 0.9, 1)
        _CoreColor ("Core Color", Color) = (0.85, 1.0, 0.95, 1)
        _Intensity ("Intensity", Range(0, 5)) = 1.8

        [Header(Ring)]
        _RingWidth ("Ring Width", Range(0.002, 0.1)) = 0.02
        _RingSoftness ("Ring Softness", Range(0.001, 0.1)) = 0.015
        _InnerRingOffset ("Inner Ring Offset", Range(0, 0.2)) = 0.05

        [Header(Runes)]
        _RuneCount ("Rune Count", Float) = 64
        _RuneLength ("Rune Length", Range(0.005, 0.1)) = 0.025
        _RuneSpeed ("Rune Speed", Float) = 0.15
        _RuneIntensity ("Rune Intensity", Range(0, 2)) = 0.8

        [Header(Pulse)]
        _PulseSpeed ("Pulse Speed", Float) = 0.8
        _PulseAmount ("Pulse Amount", Range(0, 1)) = 0.35

        [Header(Fade)]
        _FadeDistance ("Fade Distance", Range(0.01, 0.5)) = 0.12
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
        Cull Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                half4  _GlowColor;
                half4  _CoreColor;
                float  _Intensity;
                float  _RingWidth;
                float  _RingSoftness;
                float  _InnerRingOffset;
                float  _RuneCount;
                float  _RuneLength;
                float  _RuneSpeed;
                float  _RuneIntensity;
                float  _PulseSpeed;
                float  _PulseAmount;
                float  _FadeDistance;
                float  _MapHalfSize;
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
                float2 p = IN.positionWS.xz;
                float halfSize = max(0.001, _MapHalfSize);

                float distX = abs(p.x) - halfSize;
                float distY = abs(p.y) - halfSize;
                float d = max(distX, distY) / halfSize;

                float inner = -0.02;
                float outer = _FadeDistance;
                if (d < inner || d > outer) discard;

                float ring = 1.0 - smoothstep(_RingWidth, _RingWidth + _RingSoftness, abs(d));

                float innerRing = 1.0 - smoothstep(
                    _RingWidth * 0.6,
                    _RingWidth * 0.6 + _RingSoftness,
                    abs(d + _InnerRingOffset));

                float tangent;
                if (distX > distY)
                {
                    tangent = p.y;
                }
                else
                {
                    tangent = p.x;
                }

                float runePhase = tangent * _RuneCount / halfSize + _Time.y * _RuneSpeed;
                float runeCell = frac(runePhase);
                float rune = 1.0 - smoothstep(0.0, _RuneLength, abs(runeCell - 0.5));
                rune *= smoothstep(0.0, _RingWidth * 3.0, abs(d));

                float pulse = 1.0 + sin(_Time.y * _PulseSpeed * 6.28318) * _PulseAmount;

                float falloff = 1.0 - saturate((d - _RingWidth) / max(0.001, _FadeDistance - _RingWidth));
                falloff = pow(falloff, 2.0);

                float glowStrength = (ring + innerRing * 0.6 + rune * _RuneIntensity) * falloff * pulse;

                half3 color = lerp(_GlowColor.rgb, _CoreColor.rgb, ring * 0.5);
                color *= _Intensity;

                return half4(color * glowStrength, glowStrength);
            }
            ENDHLSL
        }
    }
}
