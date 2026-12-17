Shader "PatrolV2/Ground"
{
    Properties
    {
        _MainTex ("Moss / Grass Albedo", 2D) = "white" {}
        _SecondTex ("Soil / Litter Albedo", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _Color ("Color Tint", Color) = (1, 1, 1, 1)
        _Tiling ("World Tiling", Float) = 1.0
        _Glossiness ("Smoothness", Range(0, 1)) = 0.08
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry-10" }
        LOD 200
        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows
        #pragma target 3.0
        sampler2D _MainTex;
        sampler2D _SecondTex;
        sampler2D _BumpMap;
        fixed4 _Color;
        float _Tiling;
        half _Glossiness;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            fixed4 color : COLOR;
        };

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float2 uv = IN.worldPos.xz * _Tiling;
            fixed4 moss = tex2D(_MainTex, uv * 0.35);
            fixed4 soil = tex2D(_SecondTex, uv * 0.27 + float2(0.31, 0.17));
            float n = 0.5 + 0.25 * sin(IN.worldPos.x * 0.23 + IN.worldPos.z * 0.17 + sin(IN.worldPos.z * 0.11) * 1.6)
                        + 0.25 * sin(IN.worldPos.x * 0.53 - IN.worldPos.z * 0.41 + 2.1);
            float blend = saturate(IN.color.a * 0.92 + (n - 0.5) * 0.36);
            o.Albedo = lerp(soil.rgb, moss.rgb, blend) * _Color.rgb * IN.color.rgb;
            o.Normal = UnpackNormal(tex2D(_BumpMap, uv * 0.35));
            o.Metallic = 0.0;
            o.Smoothness = _Glossiness;
            o.Occlusion = 1.0;
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Diffuse"
}