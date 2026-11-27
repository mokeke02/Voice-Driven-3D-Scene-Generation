// Selection glow drawn over the selected object's own meshes. The halo pass
// renders the back faces of a slightly inflated copy, so a soft band shows just
// outside the silhouette. The rim pass brightens the object's edges.
Shader "SceneGen/SelectionGlow"
{
    Properties
    {
        _BaseColor("Color", Color) = (0.35, 0.72, 1, 1)
        _Width("Halo width (fraction of view distance)", Range(0, 0.03)) = 0.008
        _Fill("Fill", Range(0, 1)) = 0.06
        _Rim("Rim", Range(0, 4)) = 1.2
        _Power("Rim power", Range(0.5, 8)) = 3
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            // Normals averaged over vertices at the same position, so the halo has no cracks at hard edges.
            float3 smoothOS : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionHCS : SV_POSITION;
            float3 normalWS : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _Width;
            half _Fill;
            half _Rim;
            half _Power;
        CBUFFER_END

        Varyings Build(Attributes IN, float width)
        {
            UNITY_SETUP_INSTANCE_ID(IN);
            Varyings OUT = (Varyings)0;
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
            float3 normalOS = dot(IN.smoothOS, IN.smoothOS) > 0.25 ? IN.smoothOS : IN.normalOS;
            float3 positionWS = TransformObjectToWorld(IN.positionOS.xyz);
            float3 normalWS = TransformObjectToWorldNormal(normalOS);
            // Scale with distance so the halo keeps about the same width on screen.
            positionWS += normalWS * width * distance(positionWS, GetCameraPositionWS());
            OUT.positionWS = positionWS;
            OUT.positionHCS = TransformWorldToHClip(positionWS);
            OUT.normalWS = normalWS;
            return OUT;
        }

        half Facing(Varyings IN)
        {
            // abs() tolerates meshes with flipped normals.
            return abs(dot(normalize(IN.normalWS), normalize(GetWorldSpaceViewDir(IN.positionWS))));
        }
        ENDHLSL

        Pass
        {
            Name "Halo"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            Varyings vert(Attributes IN) { return Build(IN, _Width); }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                // Strong next to the object, fading to nothing at the outer edge.
                return half4(_BaseColor.rgb, saturate(Facing(IN) * 2.5) * 0.7 * _BaseColor.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Rim"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            Offset -1, -1
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            Varyings vert(Attributes IN)
            {
                Varyings OUT = Build(IN, 0);
                UNITY_SETUP_INSTANCE_ID(IN);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                half glow = _Fill + _Rim * pow(1 - Facing(IN), _Power);
                return half4(_BaseColor.rgb, saturate(glow) * _BaseColor.a);
            }
            ENDHLSL
        }
    }
}
