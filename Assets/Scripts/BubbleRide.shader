// Two-sided transparent soap-bubble shader for BubbleRide (built-in render pipeline, single-pass instanced VR safe).
// Faint body colour + bright fresnel rim, visible from outside and from inside.
Shader "BubbleRide/Bubble"
{
    Properties
    {
        _Color ("Body Color (alpha = body opacity)", Color) = (0.6, 0.85, 1, 0.12)
        _RimColor ("Rim Color (alpha = rim opacity)", Color) = (0.85, 0.95, 1, 0.8)
        _RimPower ("Rim Power", Range(0.5, 8)) = 2.5
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _Color;
            fixed4 _RimColor;
            half _RimPower;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldNormal : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float3 n = normalize(i.worldNormal);
                float3 viewDir = normalize(UnityWorldSpaceViewDir(i.worldPos));
                // abs() makes the rim identical for the outside and the inside of the shell.
                float rim = pow(1.0 - saturate(abs(dot(n, viewDir))), _RimPower);
                fixed3 rgb = lerp(_Color.rgb, _RimColor.rgb, rim);
                fixed a = saturate(_Color.a + rim * _RimColor.a);
                return fixed4(rgb, a);
            }
            ENDCG
        }
    }
}
