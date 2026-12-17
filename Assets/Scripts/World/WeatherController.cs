using UnityEngine;

namespace PatrolV2
{
    public class WeatherController : MonoBehaviour
    {
        public Light sun;
        public Material skyboxMaterial;
        public int weatherIndex = 0;
        public readonly string[] names = { "晴天林隙", "林荫多云", "薄雾清晨" };

        private RenderSettingsSnapshot saved;

        private struct RenderSettingsSnapshot
        {
            public bool captured;
            public Color fogColor;
            public float fogDensity;
            public Color ambientSky, ambientEq, ambientGround;
            public float sunIntensity;
            public Color sunColor;
            public Vector3 sunEuler;
            public Color skyTint, skyGround;
            public float skyExposure, skySunSize;
        }

        private void Awake()
        {
            CaptureDefaults();
            Apply(weatherIndex);
        }

        private void CaptureDefaults()
        {
            if (saved.captured) return;
            saved.captured = true;
            saved.fogColor = RenderSettings.fogColor;
            saved.fogDensity = RenderSettings.fogDensity;
            saved.ambientSky = RenderSettings.ambientSkyColor;
            saved.ambientEq = RenderSettings.ambientEquatorColor;
            saved.ambientGround = RenderSettings.ambientGroundColor;
            if (sun != null)
            {
                saved.sunIntensity = sun.intensity;
                saved.sunColor = sun.color;
                saved.sunEuler = sun.transform.eulerAngles;
            }
            if (skyboxMaterial != null)
            {
                saved.skyTint = skyboxMaterial.HasProperty("_SkyTint") ? skyboxMaterial.GetColor("_SkyTint") : Color.cyan;
                saved.skyGround = skyboxMaterial.HasProperty("_GroundColor") ? skyboxMaterial.GetColor("_GroundColor") : Color.gray;
                if (skyboxMaterial.HasProperty("_Exposure")) saved.skyExposure = skyboxMaterial.GetFloat("_Exposure");
                if (skyboxMaterial.HasProperty("_SunSize")) saved.skySunSize = skyboxMaterial.GetFloat("_SunSize");
            }
        }

        public string CurrentName { get { return names[Mathf.Clamp(weatherIndex, 0, names.Length - 1)]; } }

        public void NextWeather()
        {
            weatherIndex = (weatherIndex + 1) % names.Length;
            Apply(weatherIndex);
        }

        public void SetWeather(int idx)
        {
            weatherIndex = ((idx % names.Length) + names.Length) % names.Length;
            Apply(weatherIndex);
        }

        public void Apply(int idx)
        {
            CaptureDefaults();
            weatherIndex = Mathf.Clamp(idx, 0, names.Length - 1);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            if (sun != null)
            {
                sun.shadows = LightShadows.Soft;
                sun.shadowStrength = 0.82f;
                sun.shadowBias = 0.04f;
                sun.shadowNormalBias = 0.35f;
            }
            if (weatherIndex == 0)
            {
                RenderSettings.fogColor = new Color(0.66f, 0.76f, 0.80f);
                RenderSettings.fogDensity = 0.0048f;
                RenderSettings.ambientSkyColor = new Color(0.56f, 0.67f, 0.72f);
                RenderSettings.ambientEquatorColor = new Color(0.43f, 0.48f, 0.43f);
                RenderSettings.ambientGroundColor = new Color(0.22f, 0.24f, 0.18f);
                if (sun != null) { sun.intensity = 1.28f; sun.color = new Color(1f, 0.95f, 0.84f); sun.transform.rotation = Quaternion.Euler(42f, -35f, 0f); }
                ApplySky(new Color(0.45f, 0.66f, 0.86f), new Color(0.28f, 0.27f, 0.20f), 0.95f, 0.075f);
            }
            else if (weatherIndex == 1)
            {
                RenderSettings.fogColor = new Color(0.58f, 0.67f, 0.66f);
                RenderSettings.fogDensity = 0.0075f;
                RenderSettings.ambientSkyColor = new Color(0.45f, 0.52f, 0.55f);
                RenderSettings.ambientEquatorColor = new Color(0.32f, 0.37f, 0.33f);
                RenderSettings.ambientGroundColor = new Color(0.16f, 0.18f, 0.14f);
                if (sun != null) { sun.intensity = 0.72f; sun.color = new Color(0.82f, 0.89f, 0.96f); sun.transform.rotation = Quaternion.Euler(55f, 65f, 0f); }
                ApplySky(new Color(0.42f, 0.52f, 0.60f), new Color(0.22f, 0.25f, 0.22f), 0.72f, 0.02f);
            }
            else
            {
                RenderSettings.fogColor = new Color(0.70f, 0.76f, 0.72f);
                RenderSettings.fogDensity = 0.0165f;
                RenderSettings.ambientSkyColor = new Color(0.58f, 0.64f, 0.64f);
                RenderSettings.ambientEquatorColor = new Color(0.43f, 0.48f, 0.46f);
                RenderSettings.ambientGroundColor = new Color(0.22f, 0.25f, 0.21f);
                if (sun != null) { sun.intensity = 0.46f; sun.color = new Color(0.90f, 0.94f, 0.93f); sun.transform.rotation = Quaternion.Euler(32f, -70f, 0f); sun.shadowStrength = 0.55f; }
                ApplySky(new Color(0.60f, 0.68f, 0.70f), new Color(0.33f, 0.37f, 0.34f), 0.68f, 0.01f);
            }
        }

        private void ApplySky(Color tint, Color ground, float exposure, float sunSize)
        {
            if (skyboxMaterial == null) return;
            if (skyboxMaterial.HasProperty("_SkyTint")) skyboxMaterial.SetColor("_SkyTint", tint);
            if (skyboxMaterial.HasProperty("_GroundColor")) skyboxMaterial.SetColor("_GroundColor", ground);
            if (skyboxMaterial.HasProperty("_Exposure")) skyboxMaterial.SetFloat("_Exposure", exposure);
            if (skyboxMaterial.HasProperty("_SunSize")) skyboxMaterial.SetFloat("_SunSize", sunSize);
            if (sun != null && skyboxMaterial.HasProperty("_SunDir"))
                skyboxMaterial.SetVector("_SunDir", -sun.transform.forward);
        }
    }
}