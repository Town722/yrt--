using UnityEngine;

namespace PatrolV2
{
    [ExecuteAlways]
    public class PatrolPostFX : MonoBehaviour
    {
        public Material material;
        public float saturation = 1.06f;
        public float contrast = 1.04f;
        public float vignette = 0.16f;

        private void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (material == null)
            {
                Graphics.Blit(src, dst);
                return;
            }
            material.SetFloat("_Saturation", saturation);
            material.SetFloat("_Contrast", contrast);
            material.SetFloat("_Vignette", vignette);
            Graphics.Blit(src, dst, material);
        }
    }
}