Shader "PatrolV2/Vegetation"
{
    Properties
    {
        _Color ("Color Tint", Color) = (1, 1, 1, 1)
        _MainTex ("Leaf / Bark Albedo", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _Glossiness ("Smoothness", Range(0, 1)) = 0.12
        _WindStrength ("Wind Strength", Float) = 0.06
        _WindSpeed ("Wind Speed", Float) = 1.4
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 200
        Cull Off
        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows vertex:vert addshadow
        #pragma target 3.0

        sampler2D _MainTex;
        sampler2D _BumpMap;
        fixed4 _Color;
        half _Glossiness;
        half _WindStrength;
        half _WindSpeed;

        struct Input
        {
            float2 uv_MainTex;
            fixed4 color : COLOR;
            float3 worldPos;
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
            float phase = wp.x * 0.17 + wp.z * 0.13 + wp.y * 0.05;
            float sway = sin(_Time.y * _WindSpeed + phase) * 0.6 + sin(_Time.y * _WindSpeed * 1.73 + phase * 2.1) * 0.32;
            float mask = saturate(v.vertex.y * 0.42 + v.color.a * 0.45);
            float3 windDir = float3(0.82, 0.0, 0.57);
            v.vertex.xyz += windDir * sway * _WindStrength * mask;
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            fixed4 tex = tex2D(_MainTex, IN.uv_MainTex);
            fixed3 albedo = tex.rgb * _Color.rgb * IN.color.rgb;
            // Smooth large-scale color variation to break tiling without blocky patches.
            float var = 0.90 + 0.09 * sin(IN.worldPos.x * 0.9 + IN.worldPos.z * 0.7)
                             + 0.05 * sin(IN.worldPos.x * 0.27 - IN.worldPos.z * 0.31 + 1.3);
            o.Albedo = albedo * var;
            o.Metallic = 0.0;
            o.Smoothness = _Glossiness;
            o.Occlusion = 1.0;
            o.Normal = UnpackNormal(tex2D(_BumpMap, IN.uv_MainTex));
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Diffuse"
}