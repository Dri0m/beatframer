// BeatFramer: Snapdragon Game Super Resolution 1 (VR target, centre-only sharpening)
// for Beat Saber 1.44.1 (Unity 6000.0 Built-in Render Pipeline, Single-Pass Instanced XR, D3D11 SM5.0).
//
// Port of the VR target (SGSR_TARGET_VR) of Qualcomm's Unity package, Shaders/v1/sgsr.hlsl
// (Copyright (c) 2023, 2026 Qualcomm Innovation Center, Inc. SPDX-License-Identifier: BSD-3-Clause;
// see LICENSE-SGSR.txt for full license text).
//
// Drawn via Graphics.Blit(_smallRt, dest, mat, 0) inside OnRenderImage on a stereo presenter camera.
Shader "Hidden/BeatFramer/SGSR1_BuiltIn"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _SgsrViewportInfo ("Input size (1/w, 1/h, w, h)", Vector) = (0.000578, 0.000578, 1728, 1728)
        _SgsrEdgeSharpness ("Edge sharpness", Float) = 2.0
        _SgsrRegion0 ("Left eye sharpen region (lens centre u, v, radius, feather)", Vector) = (0.5, 0.5, 4, 0.05)
        _SgsrRegion1 ("Right eye sharpen region (lens centre u, v, radius, feather)", Vector) = (0.5, 0.5, 4, 0.05)
    }

    SubShader
    {
        ZTest Always ZWrite Off Cull Off Blend Off

        Pass
        {
            Name "SGSR1_BuiltIn"

            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ STEREO_INSTANCING_ON

            #include "UnityCG.cginc"

            #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                Texture2DArray _MainTex;
                SamplerState sampler_MainTex;
                #define SGSR_SAMPLE(uv) _MainTex.SampleLevel(sampler_MainTex, float3((uv), unity_StereoEyeIndex), 0)
                #define SGSR_GATHER_G(p) _MainTex.GatherGreen(sampler_MainTex, float3((p), unity_StereoEyeIndex))
            #else
                Texture2D _MainTex;
                SamplerState sampler_MainTex;
                #define SGSR_SAMPLE(uv) _MainTex.SampleLevel(sampler_MainTex, (uv), 0)
                #define SGSR_GATHER_G(p) _MainTex.GatherGreen(sampler_MainTex, (p))
            #endif

            float4 _SgsrViewportInfo;
            float _SgsrEdgeSharpness;
            float4 _SgsrRegion0;
            float4 _SgsrRegion1;

            #define SGSR_EDGE_THRESHOLD (4.0 / 255.0)
            #define SGSR_MAX_CORRECTION (23.0 / 255.0)

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f Vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float4 ToPerceptual(float4 v)
            {
                return sqrt(max(v, 0.0));
            }

            float4 GatherLuma(float2 p)
            {
                return ToPerceptual(SGSR_GATHER_G(p));
            }

            float FastLanczos2(float x)
            {
                float wA = x - 4.0;
                float wB = x * wA - wA;
                wA *= wA;
                return wB * wA;
            }

            float2 WeightY(float dx, float dy, float c, float2 dir, float stdDev)
            {
                float edgeDis = dx * dir.y + dy * dir.x;
                float x = (dx * dx + dy * dy) + edgeDis * edgeDis * (saturate(c * c * stdDev) * 0.7 - 1.0);
                float w = FastLanczos2(x);
                return float2(w, w * c);
            }

            float2 EdgeDirection(float4 left, float4 right)
            {
                float RxLz = right.x - left.z;
                float RwLy = right.w - left.y;
                float2 delta = float2(RxLz + RwLy, RxLz - RwLy);
                return delta * rsqrt(delta.x * delta.x + 3.075740e-05 + delta.y * delta.y);
            }

            half4 Frag(v2f input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = input.uv;
                float4 con1 = _SgsrViewportInfo;

                float4 src = SGSR_SAMPLE(uv);

                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    float4 region = (unity_StereoEyeIndex == 0) ? _SgsrRegion0 : _SgsrRegion1;
                #else
                    float4 region = _SgsrRegion0;
                #endif

                float2 fromCentre = (uv - region.xy) * float2(1.0, con1.w * con1.x);
                float dist2 = dot(fromCentre, fromCentre);
                float3 rgb = src.rgb;

                if (dist2 < region.z * region.z)
                {
                    float2 imgCoord = uv * con1.zw + float2(-0.5, 0.5);
                    float2 imgCoordPixel = floor(imgCoord);
                    float2 coord = imgCoordPixel * con1.xy;
                    float2 pl = imgCoord - imgCoordPixel;
                    float4 leftRaw = SGSR_GATHER_G(coord);

                    float3 v = sqrt(max(float3(leftRaw.y, leftRaw.z, src.g), 0.0));
                    float edgeVote = abs(v.y - v.x) + abs(v.z - v.x) + abs(v.z - v.y);

                    if (edgeVote > SGSR_EDGE_THRESHOLD)
                    {
                        float4 rest = ToPerceptual(float4(leftRaw.x, leftRaw.w, src.r, src.b));
                        float3 pix = float3(rest.z, v.z, rest.w);
                        float4 left = float4(rest.x, v.x, v.y, rest.y);
                        coord.x += con1.x;

                        float4 right = GatherLuma(coord + float2(con1.x, 0.0));
                        float4 upDown;
                        upDown.xy = GatherLuma(coord + float2(0.0, -con1.y)).wz;
                        upDown.zw = GatherLuma(coord + float2(0.0, con1.y)).yx;

                        float mean = (left.y + left.z + right.x + right.w) * 0.25;
                        left -= mean;
                        right -= mean;
                        upDown -= mean;
                        float centre = pix.g - mean;

                        float sum = dot(abs(left), 1.0) + dot(abs(right), 1.0) + dot(abs(upDown), 1.0);
                        float sumMean = 1.014185e+01 / max(sum, 1e-5);
                        float stdDev = sumMean * sumMean;

                        float2 dir = EdgeDirection(left, right);

                        float2 aWY = WeightY(pl.x, pl.y + 1.0, upDown.x, dir, stdDev);
                        aWY += WeightY(pl.x - 1.0, pl.y + 1.0, upDown.y, dir, stdDev);
                        aWY += WeightY(pl.x - 1.0, pl.y - 2.0, upDown.z, dir, stdDev);
                        aWY += WeightY(pl.x, pl.y - 2.0, upDown.w, dir, stdDev);
                        aWY += WeightY(pl.x + 1.0, pl.y - 1.0, left.x, dir, stdDev);
                        aWY += WeightY(pl.x, pl.y - 1.0, left.y, dir, stdDev);
                        aWY += WeightY(pl.x, pl.y, left.z, dir, stdDev);
                        aWY += WeightY(pl.x + 1.0, pl.y, left.w, dir, stdDev);
                        aWY += WeightY(pl.x - 1.0, pl.y - 1.0, right.x, dir, stdDev);
                        aWY += WeightY(pl.x - 2.0, pl.y - 1.0, right.y, dir, stdDev);
                        aWY += WeightY(pl.x - 2.0, pl.y, right.z, dir, stdDev);
                        aWY += WeightY(pl.x - 1.0, pl.y, right.w, dir, stdDev);

                        if (abs(aWY.x) > 1e-5)
                        {
                            float finalY = aWY.y / aWY.x;
                            float max4 = max(max(left.y, left.z), max(right.x, right.w));
                            float min4 = min(min(left.y, left.z), min(right.x, right.w));
                            float deltaY = clamp(_SgsrEdgeSharpness * finalY, min4, max4) - centre;
                            float fade = saturate((region.z - sqrt(dist2)) / max(region.w, 1e-4));
                            deltaY = clamp(deltaY, -SGSR_MAX_CORRECTION, SGSR_MAX_CORRECTION) * fade;
                            pix = saturate(pix + deltaY);
                        }
                        rgb = pix * pix;
                    }
                }

                return half4(rgb, src.a);
            }
            ENDCG
        }
    }
    Fallback Off
}
