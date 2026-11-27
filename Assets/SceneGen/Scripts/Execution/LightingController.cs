using System.Collections;
using SceneGen.SceneState;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// set_lighting: interpolates the directional light and ambient settings to a
    /// time-of-day preset over two seconds, dimmed by the current weather. The
    /// procedural sky follows the light (AtmosphereController).
    /// </summary>
    public class LightingController : MonoBehaviour
    {
        [SerializeField] private Light directionalLight;
        [SerializeField] private float transitionSeconds = 2.0f;
        [Tooltip("Yaw of the sun, kept constant across presets.")]
        [SerializeField] private float sunYaw = -30f;

        private struct Preset
        {
            public float SunPitch;
            public Color SunColor;
            public float SunIntensity;
            public float AmbientIntensity;

            public Preset(float pitch, Color color, float sun, float ambient)
            {
                SunPitch = pitch;
                SunColor = color;
                SunIntensity = sun;
                AmbientIntensity = ambient;
            }
        }

        public static bool IsValidTimeOfDay(string value) =>
            value == "dawn" || value == "day" || value == "dusk" || value == "night";

        private static Preset GetPreset(string timeOfDay)
        {
            switch (timeOfDay)
            {
                case "dawn": return new Preset(12f, new Color(1.00f, 0.76f, 0.55f), 0.9f, 0.6f);
                case "dusk": return new Preset(8f, new Color(1.00f, 0.60f, 0.36f), 0.8f, 0.5f);
                case "night": return new Preset(20f, new Color(0.44f, 0.50f, 0.70f), 0.25f, 0.2f);
                default: return new Preset(60f, Color.white, 1.1f, 1.0f);
            }
        }

        /// <summary>
        /// Null arguments keep the current value. Callers validate time_of_day first.
        /// </summary>
        public IEnumerator ApplyLighting(string timeOfDay, float? intensity)
        {
            string targetTime = timeOfDay ?? EnvironmentState.TimeOfDay;
            float targetIntensity = intensity ?? EnvironmentState.LightingIntensity;
            var preset = GetPreset(targetTime);

            Quaternion startRot = directionalLight.transform.rotation;
            Quaternion endRot = Quaternion.Euler(preset.SunPitch, sunYaw, 0f);
            Color startColor = directionalLight.color;
            float startSun = directionalLight.intensity;
            // Clouds dim the sun more than the ambient light.
            float weather = AtmosphereController.LightFactor(AtmosphereController.WeatherOf(EnvironmentState.Landscape));
            // Under thick cloud the light loses the warm dawn or dusk tint and turns cool grey.
            Color endColor = Color.Lerp(preset.SunColor, new Color(0.74f, 0.78f, 0.86f), Mathf.InverseLerp(1f, 0.4f, weather));
            float endSun = preset.SunIntensity * targetIntensity * weather;
            float startShadow = directionalLight.shadowStrength;
            // Clouds diffuse the light: shadows soften from crisp to faint.
            float endShadow = Mathf.Lerp(0.25f, 1f, Mathf.InverseLerp(0.4f, 1f, weather));
            float startAmbient = RenderSettings.ambientIntensity;
            float endAmbient = preset.AmbientIntensity * targetIntensity * (0.6f + 0.4f * weather);

            for (float t = 0f; t < 1f; t += Time.deltaTime / transitionSeconds)
            {
                float s = Mathf.SmoothStep(0f, 1f, t);
                directionalLight.transform.rotation = Quaternion.Slerp(startRot, endRot, s);
                directionalLight.color = Color.Lerp(startColor, endColor, s);
                directionalLight.intensity = Mathf.Lerp(startSun, endSun, s);
                directionalLight.shadowStrength = Mathf.Lerp(startShadow, endShadow, s);
                RenderSettings.ambientIntensity = Mathf.Lerp(startAmbient, endAmbient, s);
                yield return null;
            }
            directionalLight.transform.rotation = endRot;
            directionalLight.color = endColor;
            directionalLight.intensity = endSun;
            directionalLight.shadowStrength = endShadow;
            RenderSettings.ambientIntensity = endAmbient;

            EnvironmentState.TimeOfDay = targetTime;
            EnvironmentState.LightingIntensity = targetIntensity;
        }
    }
}
