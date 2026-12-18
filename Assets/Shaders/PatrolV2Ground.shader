Shader "PatrolV2/Ground"
{
    Properties
    {
        _MainTex ("Moss / Grass Albedo", 2D) = "white" {}
        _SecondTex ("Soil / Litter Albedo", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _AOMap ("Ambient Occlusion", 2D) = "white" {}
        _RoughnessMap ("Roughness", 2D) = "white" {}
        _Color ("Color Tint", Color) = (1, 1, 1, 1)
        _Tiling ("World Tiling", Float) = 1.0
        _MainScale ("Main World Repeat / m", Float) = 0.5
        _SecondScale ("Second World Repeat / m", Float) = 0.5
        _UseRoughnessMap ("Use Roughness Map", Float) = 0.0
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
        sampler2D _AOMap;
        sampler2D _RoughnessMap;
        fixed4 _Color;
        float _Tiling;
        float _MainScale;
        float _SecondScale;
        float _UseRoughnessMap;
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
            float2 uvMain = uv * _MainScale;
            float2 uvSecond = uv * _SecondScale + float2(0.31, 0.17);
            fixed4 moss = tex2D(_MainTex, uvMain);
            fixed4 soil = tex2D(_SecondTex, uvSecond);
            float n = 0.5 + 0.25 * sin(IN.worldPos.x * 0.23 + IN.worldPos.z * 0.17 + sin(IN.worldPos.z * 0.11) * 1.6)
                        + 0.25 * sin(IN.worldPos.x * 0.53 - IN.worldPos.z * 0.41 + 2.1);
            float blend = saturate(IN.color.a * 0.92 + (n - 0.5) * 0.36);
            o.Albedo = lerp(soil.rgb, moss.rgb, blend) * _Color.rgb * IN.color.rgb;
            o.Normal = UnpackNormal(tex2D(_BumpMap, uvMain));
            o.Metallic = 0.0;
            if (_UseRoughnessMap > 0.5)
            {
                float rough = tex2D(_RoughnessMap, uvMain).r;
                o.Smoothness = saturate(1.0 - rough);
            }
            else
            {
                o.Smoothness = _Glossiness;
            }
            o.Occlusion = tex2D(_AOMap, uvMain).r;
            o.Alpha = 1.0;
        }
        ENDCG
    }
    FallBack "Diffuse"
}