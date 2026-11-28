Shader "BrosOverwatch/Gallery Haze"
{
    Properties
    {
        _HazeTint ("Haze Tint", Color) = (.42, .32, .52, 1)
        _Density ("Haze Density", Range(0, .15)) = .016
        _BeamStrength ("Light Beam Strength", Range(0, 4)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-30" "RenderType"="Transparent" }
        Pass
        {
            Name "GalleryHaze"
            Tags { "LightMode"="UniversalForward" }
            Blend One OneMinusSrcAlpha
            Cull Front
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float4 _HazeTint;
            float _Density;
            float _BeamStrength;
            float4 _SpotPositionRange[4];
            float4 _SpotDirectionOuter[4];
            float4 _SpotColorInner[4];
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings Vert(float3 positionOS : POSITION)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            float3 SpotScattering(float3 positionWS)
            {
                float3 light = 0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float4 source = _SpotPositionRange[i];
                    float3 delta = positionWS - source.xyz;
                    float distanceSquared = max(dot(delta, delta), .01);
                    float cosAngle = dot(delta * rsqrt(distanceSquared), _SpotDirectionOuter[i].xyz);
                    float cone = smoothstep(_SpotDirectionOuter[i].w, max(_SpotDirectionOuter[i].w + .001, _SpotColorInner[i].w), cosAngle);
                    cone *= lerp(.30, 1, smoothstep(.48, .90, cosAngle));
                    float range = saturate(1 - distanceSquared / max(source.w * source.w, .01));
                    light += _SpotColorInner[i].rgb * (cone * range * range / (1 + .32 * distanceSquared));
                }
                return light;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawDepth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    float nearDepth = 1;
                    float opaqueDepth = rawDepth;
                    bool hasSurface = rawDepth > .000001;
                #else
                    float nearDepth = UNITY_NEAR_CLIP_VALUE;
                    float opaqueDepth = lerp(nearDepth, 1, rawDepth);
                    bool hasSurface = rawDepth < .999999;
                #endif
                float3 originWS = ComputeWorldSpacePosition(uv, nearDepth, UNITY_MATRIX_I_VP);
                float3 directionWS = normalize(input.positionWS - originWS);
                float3 originOS = TransformWorldToObject(originWS);
                float3 directionOS = mul((float3x3)GetWorldToObjectMatrix(), directionWS);
                float3 inverse = lerp(-1, 1, step(0, directionOS)) / max(abs(directionOS), .00001);
                float3 a = (-.5 - originOS) * inverse;
                float3 b = (.5 - originOS) * inverse;
                float3 nearFace = min(a, b);
                float3 farFace = max(a, b);
                float first = max(0, max(nearFace.x, max(nearFace.y, nearFace.z)));
                float last = min(farFace.x, min(farFace.y, farFace.z));
                if (hasSurface)
                {
                    float3 surfaceWS = ComputeWorldSpacePosition(uv, opaqueDepth, UNITY_MATRIX_I_VP);
                    last = min(last, dot(surfaceWS - originWS, directionWS) - .025);
                }
                if (last <= first) discard;

                const int steps = 12;
                float stepLength = (last - first) / steps;
                float transmission = 1;
                float3 color = 0;
                [loop] for (int j = 0; j < steps; j++)
                {
                    float distance = first + (j + .5) * stepLength;
                    float3 pointOS = originOS + directionOS * distance;
                    float3 edge = saturate((.5 - abs(pointOS)) * float3(9, 8, 9));
                    float drift = sin(dot(pointOS, float3(9, 5, 12)) + _Time.y * .55) *
                        sin(dot(pointOS, float3(15, -8, 6)) - _Time.y * .34);
                    float lowMist = saturate(1 - (pointOS.y + .5) * 2);
                    float density = _Density * edge.x * edge.y * edge.z * (.72 + .65 * lowMist + .18 * drift);
                    float alpha = 1 - exp(-density * stepLength);
                    float3 pointWS = originWS + directionWS * distance;
                    color += transmission * alpha * (_HazeTint.rgb + _BeamStrength * SpotScattering(pointWS));
                    transmission *= 1 - alpha;
                }
                return half4(color, 1 - transmission);
            }
            ENDHLSL
        }
    }
}
