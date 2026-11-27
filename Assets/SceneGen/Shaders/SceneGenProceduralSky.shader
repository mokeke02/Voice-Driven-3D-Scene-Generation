// Stylized procedural sky for the low-poly scenes: a zenith-to-horizon gradient,
// sun and moon discs placed by AtmosphereController from the directional light,
// hashed stars, and flat cloud layer noise thresholded into soft-edged shapes.
// Everything is driven from script, so time of day and weather blend smoothly.
// Exposes _Exposure so SkyboxController's fade-through-dark works unchanged.
Shader "SceneGen/ProceduralSky"
{
    Properties
    {
        _ZenithColor("Zenith", Color) = (0.25, 0.48, 0.85, 1)
        _HorizonColor("Horizon", Color) = (0.70, 0.82, 0.95, 1)
        _GroundColor("Below horizon", Color) = (0.45, 0.50, 0.52, 1)
        _SunDirection("Sun direction", Vector) = (0, 0.6, 0.8, 0)
        _SunColor("Sun color (alpha = visibility)", Color) = (1, 0.95, 0.85, 1)
        _SunSize("Sun radius (radians)", Range(0.005, 0.2)) = 0.045
        _MoonDirection("Moon direction", Vector) = (0, 0.6, -0.8, 0)
        _MoonColor("Moon color (alpha = visibility)", Color) = (0.9, 0.92, 1, 0)
        _MoonSize("Moon radius (radians)", Range(0.005, 0.2)) = 0.04
        _StarIntensity("Stars", Range(0, 1)) = 0
        _CloudCover("Cloud cover", Range(0, 1)) = 0.25
        _CloudColor("Cloud light", Color) = (0.97, 0.97, 0.98, 1)
        _CloudShade("Cloud shade", Color) = (0.72, 0.76, 0.82, 1)
        _CloudOffset("Cloud offset", Vector) = (0, 0, 0, 0)
        _Flash("Lightning flash", Range(0, 1)) = 0
        _Exposure("Exposure", Range(0, 8)) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _ZenithColor;
                half4 _HorizonColor;
                half4 _GroundColor;
                float4 _SunDirection;
                half4 _SunColor;
                float _SunSize;
                float4 _MoonDirection;
                half4 _MoonColor;
                float _MoonSize;
                float _StarIntensity;
                float _CloudCover;
                half4 _CloudColor;
                half4 _CloudShade;
                float4 _CloudOffset;
                float _Flash;
                float _Exposure;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                Varyings OUT = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.direction = IN.positionOS.xyz;
                return OUT;
            }

            float Hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash(float3(i, 1.0)), b = Hash(float3(i + float2(1, 0), 1.0));
                float c = Hash(float3(i + float2(0, 1), 1.0)), d = Hash(float3(i + float2(1, 1), 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float Fbm(float2 p)
            {
                float sum = 0.0, amplitude = 0.55;
                for (int octave = 0; octave < 4; octave++)
                {
                    sum += ValueNoise(p) * amplitude;
                    p = p * 2.03 + float2(17.1, 9.2);
                    amplitude *= 0.5;
                }
                return sum;
            }

            float Disc(float3 direction, float3 center, float radius)
            {
                float cosine = dot(direction, center);
                return smoothstep(cos(radius), cos(radius * 0.8), cosine);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 d = normalize(IN.direction);
                float up = d.y;

                float3 color = up >= 0.0
                    ? lerp(_HorizonColor.rgb, _ZenithColor.rgb, pow(saturate(up), 0.45))
                    : lerp(_HorizonColor.rgb, _GroundColor.rgb, saturate(-up * 5.0));

                float3 sunDirection = normalize(_SunDirection.xyz);
                float sunCos = saturate(dot(d, sunDirection));
                color += _SunColor.rgb * _SunColor.a * (pow(sunCos, 48.0) * 0.45 + pow(sunCos, 6.0) * 0.12);

                // Stars: one candidate per direction cell, only above the horizon.
                float3 cell = floor(d * 140.0);
                float3 local = frac(d * 140.0) - 0.5;
                float starSeed = Hash(cell);
                float star = step(0.982, starSeed) * smoothstep(0.42, 0.05, length(local)) * saturate(up * 6.0);
                color += star * _StarIntensity * (0.55 + 0.45 * Hash(cell + 3.1));

                float3 moonDirection = normalize(_MoonDirection.xyz);
                float moon = Disc(d, moonDirection, _MoonSize);
                float bite = Disc(d, normalize(moonDirection + float3(0.018, 0.01, 0.0)), _MoonSize);
                color = lerp(color, _MoonColor.rgb, saturate(moon - bite * 0.85) * _MoonColor.a);
                color += _MoonColor.rgb * _MoonColor.a * pow(saturate(dot(d, moonDirection)), 300.0) * 0.25;

                color = lerp(color, _SunColor.rgb * 1.6, Disc(d, sunDirection, _SunSize) * _SunColor.a);

                // Clouds: a flat layer above the user, thresholded by cover.
                float2 uv = d.xz / max(up, 0.06) * 0.32 + _CloudOffset.xy;
                float n = Fbm(uv * 1.4);
                float threshold = 1.0 - _CloudCover * 0.95;
                float shape = smoothstep(threshold - 0.04, threshold + 0.08, n) * smoothstep(0.0, 0.18, up);
                float depth = saturate((n - threshold) * 2.5);
                float3 cloud = lerp(_CloudColor.rgb, _CloudShade.rgb, depth);
                cloud += _SunColor.rgb * _SunColor.a * pow(sunCos, 12.0) * 0.25;
                color = lerp(color, cloud, shape);

                color += _Flash;
                return half4(color * _Exposure, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
