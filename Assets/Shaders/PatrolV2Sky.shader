Shader "Skybox/PatrolV2Sky"
{
    Properties
    {
        _SkyTint ("Sky Tint", Color) = (0.45, 0.66, 0.86, 1)
        _GroundColor ("Ground Color", Color) = (0.28, 0.27, 0.20, 1)
        _HorizonColor ("Horizon Color", Color) = (0.78, 0.82, 0.80, 1)
        _ZenithColor ("Zenith Color", Color) = (0.24, 0.44, 0.68, 1)
        _Exposure ("Exposure", Float) = 0.95
        _SunSize ("Sun Size", Float) = 0.075
        _SunDir ("Sun Direction", Vector) = (0.4, 0.55, 0.3, 0)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };
            fixed4 _SkyTint, _GroundColor, _HorizonColor, _ZenithColor;
            float _Exposure, _SunSize;
            float4 _SunDir;

            float hash21(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
            float noise2(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = hash21(i), b = hash21(i + float2(1, 0)), c = hash21(i + float2(0, 1)), d = hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }
            float fbm(float2 p)
            {
                float s = 0.0, a = 0.5;
                for (int i = 0; i < 4; i++) { s += a * noise2(p); p = p * 2.03 + 17.1; a *= 0.5; }
                return s;
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float y = d.y;
                float3 horizon = _HorizonColor.rgb * (0.65 + 0.35 * _SkyTint.rgb);
                float3 zenith = _ZenithColor.rgb * (0.7 + 0.3 * _SkyTint.rgb);
                float t = pow(saturate(y * 1.1 + 0.05), 0.58);
                float3 sky = lerp(horizon, zenith, t);
                float3 ground = _GroundColor.rgb;
                float g = smoothstep(-0.10, 0.03, y);
                sky = lerp(ground, sky, g);

                // Soft layered clouds above horizon.
                if (y > 0.02)
                {
                    float2 uv = d.xz / (y + 0.28) * 0.55;
                    float n = fbm(uv + float2(_Time.y * 0.004, 0.0));
                    float n2 = fbm(uv * 2.1 + float2(3.1, -1.7));
                    float cloud = smoothstep(0.52, 0.86, n * 0.72 + n2 * 0.34) * smoothstep(0.02, 0.32, y) * 0.36;
                    sky = lerp(sky, float3(0.96, 0.95, 0.92) * _Exposure, cloud);
                }

                float3 sd = normalize(_SunDir.xyz);
                float sdot = saturate(dot(d, sd));
                float sunDisc = pow(sdot, lerp(900.0, 2800.0, saturate(1.0 - _SunSize * 4.0))) * 4.5;
                float halo = pow(sdot, 12.0) * 0.28 + pow(sdot, 3.0) * 0.10;
                float3 sunCol = float3(1.0, 0.88, 0.68);
                float3 col = sky * _Exposure + sunCol * (sunDisc + halo) * saturate(sd.y * 4.0 + 0.2);
                // Distant haze band.
                col = lerp(col, horizon * _Exposure, exp(-abs(y) * 12.0) * 0.32);
                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}