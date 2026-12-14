using Bushfire.Render;
using UnityEngine;

namespace Bushfire
{
    public partial class FireSimRunner
    {
        private WinterSnowfall snowfall;
        private Light winterSun;
        private Color summerLightColor;
        private float summerLightIntensity;
        private float appliedWinterLight;

        private void UpdateWinterAppearance()
        {
            FirePalette palette = gridRenderer.Palette;
            if (palette == null) return;

            float previous = gridRenderer.WinterBlend;
            float blend = InWinter && !performanceRunning && performanceLabel == null
                ? 1f
                : Mathf.MoveTowards(previous, 0f, gridRenderer.AnimationDelta / palette.SnowMeltSeconds);
            if (blend != previous)
            {
                gridRenderer.WinterBlend = blend;
                ApplyBackgroundColor();
            }

            float normalViewBlend = gridRenderer.AnalysisMode ? 0f : blend;
            if (normalViewBlend != appliedWinterLight)
            {
                if (winterSun == null && normalViewBlend > 0f)
                {
                    var sunController = FindFirstObjectByType<SunController>();
                    if (sunController != null) winterSun = sunController.GetComponent<Light>();
                    if (winterSun != null)
                    {
                        summerLightColor = winterSun.color;
                        summerLightIntensity = winterSun.intensity;
                    }
                }
                if (winterSun != null)
                {
                    winterSun.color = Color.Lerp(summerLightColor, palette.WinterLightColor, normalViewBlend);
                    winterSun.intensity = summerLightIntensity * Mathf.Lerp(1f, palette.WinterLightIntensity, normalViewBlend);
                }
                appliedWinterLight = normalViewBlend;
            }

            if (normalViewBlend > 0f) snowfall ??= new WinterSnowfall();
            snowfall?.Draw(viewCamera, normalViewBlend, palette.WinterFlakeColor, gridRenderer.AnimationTime);
        }

        private void DisposeWinterAppearance()
        {
            if (winterSun != null && appliedWinterLight > 0f)
            {
                winterSun.color = summerLightColor;
                winterSun.intensity = summerLightIntensity;
            }
            snowfall?.Dispose();
        }
    }
}
