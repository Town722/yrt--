Shader "Hidden/PatrolV2/Post"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Saturation ("Saturation", Float) = 1.06
        _Contrast ("Contrast", Float) = 1.04
        _Vignette ("Vignette", Float) = 0.16
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float _Saturation, _Contrast, _Vignette;

            fixed4 frag(v2f_img i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                float lum = dot(c.rgb, float3(0.2126, 0.7152, 0.0722));
                float3 col = lerp(float3(lum, lum, lum), c.rgb, _Saturation);
                col = (col - 0.5) * _Contrast + 0.5;
                // gentle warm highlights / cool shadows
                col += float3(0.018, 0.010, -0.010) * saturate(lum);
                float2 uv = i.uv - 0.5;
                float v = 1.0 - dot(uv, uv) * _Vignette * 2.2;
                col *= saturate(v);
                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }
    }
}