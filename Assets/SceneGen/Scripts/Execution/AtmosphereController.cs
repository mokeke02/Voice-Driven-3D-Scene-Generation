using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Procedural sky and weather. The sky shader is driven every frame from the
    /// current time of day, weather and directional light, blending toward the
    /// targets so set_lighting and set_environment changes fade instead of
    /// cutting. Rain and snow are particles that follow the head, sized for Quest.
    /// </summary>
    public class AtmosphereController : MonoBehaviour
    {
        public static readonly string[] Weathers = { "clear", "cloudy", "overcast", "rain", "snow", "storm" };

        [SerializeField] private float blendPerSecond = 0.8f;
        [SerializeField] private Vector2 cloudWind = new Vector2(0.004f, 0.0015f);

        private Material _sky;
        private ParticleSystem _rain;
        private ParticleSystem _snow;
        private Light _sun;
        private Look _current;
        private bool _initialized;
        private float _nextLightning = -1f;
        private Vector2 _cloudOffset;

        /// <summary>Peak of the current lightning flash, for tests and status.</summary>
        public float Flash { get; private set; }
        public ParticleSystem Rain => _rain;
        public ParticleSystem Snow => _snow;

        /// <summary>The procedural sky material, also the fallback for set_skybox without an image.</summary>
        public Material SkyMaterial
        {
            get
            {
                if (_sky == null)
                {
                    var template = Resources.Load<Material>("ProceduralSky");
                    _sky = template != null ? new Material(template) : new Material(Shader.Find("SceneGen/ProceduralSky"));
                    _sky.name = "Procedural sky (runtime)";
                }
                return _sky;
            }
        }

        public static string WeatherOf(EnvironmentSettings settings) => settings?.Weather ?? "clear";

        /// <summary>Sun and ambient scale under clouds; LightingController applies it.</summary>
        public static float LightFactor(string weather)
        {
            switch (weather)
            {
                case "cloudy": return 0.9f;
                case "overcast": return 0.65f;
                case "rain": return 0.55f;
                case "snow": return 0.75f;
                case "storm": return 0.4f;
                default: return 1f;
            }
        }

        /// <summary>Minimum fog density a weather brings; an explicit fog setting can raise it.</summary>
        public static float WeatherFog(string weather)
        {
            switch (weather)
            {
                case "overcast": return 0.006f;
                case "rain": return 0.012f;
                case "snow": return 0.016f;
                case "storm": return 0.022f;
                default: return 0f;
            }
        }

        private struct Look
        {
            public Color Zenith, Horizon, Ground, CloudLight, CloudShade;
            public float Stars, Cover, Sun, Moon, Rain, Snow;

            public static Look Lerp(Look a, Look b, float t) => new Look
            {
                Zenith = Color.Lerp(a.Zenith, b.Zenith, t), Horizon = Color.Lerp(a.Horizon, b.Horizon, t),
                Ground = Color.Lerp(a.Ground, b.Ground, t), CloudLight = Color.Lerp(a.CloudLight, b.CloudLight, t),
                CloudShade = Color.Lerp(a.CloudShade, b.CloudShade, t), Stars = Mathf.Lerp(a.Stars, b.Stars, t),
                Cover = Mathf.Lerp(a.Cover, b.Cover, t), Sun = Mathf.Lerp(a.Sun, b.Sun, t), Moon = Mathf.Lerp(a.Moon, b.Moon, t),
                Rain = Mathf.Lerp(a.Rain, b.Rain, t), Snow = Mathf.Lerp(a.Snow, b.Snow, t)
            };
        }

        private static Look Target(string time, string weather)
        {
            var look = new Look();
            switch (time)
            {
                case "dawn":
                    look.Zenith = new Color(0.30f, 0.40f, 0.68f); look.Horizon = new Color(0.98f, 0.72f, 0.56f);
                    look.CloudLight = new Color(1.00f, 0.82f, 0.72f); look.CloudShade = new Color(0.58f, 0.50f, 0.58f);
                    look.Stars = 0.15f; look.Sun = 1f; look.Moon = 0.3f; break;
                case "dusk":
                    look.Zenith = new Color(0.17f, 0.19f, 0.44f); look.Horizon = new Color(0.98f, 0.52f, 0.34f);
                    look.CloudLight = new Color(1.00f, 0.66f, 0.50f); look.CloudShade = new Color(0.42f, 0.32f, 0.42f);
                    look.Stars = 0.3f; look.Sun = 1f; look.Moon = 0.35f; break;
                case "night":
                    look.Zenith = new Color(0.015f, 0.025f, 0.07f); look.Horizon = new Color(0.07f, 0.09f, 0.18f);
                    look.CloudLight = new Color(0.20f, 0.22f, 0.30f); look.CloudShade = new Color(0.08f, 0.09f, 0.13f);
                    look.Stars = 1f; look.Sun = 0f; look.Moon = 1f; break;
                default:
                    look.Zenith = new Color(0.24f, 0.47f, 0.86f); look.Horizon = new Color(0.72f, 0.84f, 0.96f);
                    look.CloudLight = new Color(0.98f, 0.98f, 0.99f); look.CloudShade = new Color(0.72f, 0.76f, 0.83f);
                    look.Stars = 0f; look.Sun = 1f; look.Moon = 0f; break;
            }
            float grey, brightness;
            switch (weather)
            {
                case "cloudy": look.Cover = 0.5f; grey = 0.15f; brightness = 1f; break;
                case "overcast": look.Cover = 0.93f; grey = 0.65f; brightness = 0.85f; break;
                case "rain": look.Cover = 0.9f; grey = 0.7f; brightness = 0.72f; look.Rain = 1f; break;
                case "snow": look.Cover = 0.85f; grey = 0.6f; brightness = 0.95f; look.Snow = 1f; break;
                case "storm": look.Cover = 1f; grey = 0.85f; brightness = 0.5f; look.Rain = 2f; break;
                default: look.Cover = 0.2f; grey = 0f; brightness = 1f; break;
            }
            Color Grey(Color c) { float l = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f; return new Color(l, l * 1.02f, l * 1.06f); }
            look.Zenith = Color.Lerp(look.Zenith, Grey(look.Zenith) * 1.1f, grey) * brightness;
            look.Horizon = Color.Lerp(look.Horizon, Grey(look.Horizon), grey) * brightness;
            look.CloudLight = Color.Lerp(look.CloudLight, Grey(look.CloudLight) * 0.85f, grey) * brightness;
            look.CloudShade = Color.Lerp(look.CloudShade, Grey(look.CloudShade) * 0.75f, grey) * brightness;
            look.Ground = Color.Lerp(look.Horizon, new Color(0.25f, 0.27f, 0.28f), 0.5f);
            look.Stars *= 1f - look.Cover;
            look.Sun *= 1f - look.Cover * 0.95f;
            look.Moon *= 1f - look.Cover * 0.9f;
            return look;
        }

        private void Start()
        {
            // A world without a chosen sky image shows the procedural sky.
            if (EnvironmentState.SkyboxPrompt == null) RenderSettings.skybox = SkyMaterial;
        }

        private void Update()
        {
            string weather = WeatherOf(EnvironmentState.Landscape);
            var target = Target(EnvironmentState.TimeOfDay, weather);
            _current = _initialized ? Look.Lerp(_current, target, Mathf.Clamp01(Time.deltaTime * blendPerSecond)) : target;
            _initialized = true;

            if (_sun == null) _sun = RenderSettings.sun != null ? RenderSettings.sun : FindDirectionalLight();
            Vector3 light = _sun != null ? -_sun.transform.forward : new Vector3(0f, 0.6f, 0.8f).normalized;
            bool night = EnvironmentState.TimeOfDay == "night";
            // At night the directional light stands in for moonlight.
            Vector3 sunDirection = night ? -light : light;
            Vector3 moonDirection = night ? light : new Vector3(-light.x, Mathf.Max(0.35f, light.y), -light.z).normalized;

            _cloudOffset += cloudWind * Time.deltaTime * (weather == "storm" ? 3f : 1f);
            UpdateLightning(weather);

            var sky = SkyMaterial;
            sky.SetColor("_ZenithColor", _current.Zenith);
            sky.SetColor("_HorizonColor", _current.Horizon);
            sky.SetColor("_GroundColor", _current.Ground);
            sky.SetVector("_SunDirection", sunDirection);
            sky.SetColor("_SunColor", new Color(1f, night ? 0.9f : 0.93f, 0.82f, _current.Sun));
            sky.SetVector("_MoonDirection", moonDirection);
            sky.SetColor("_MoonColor", new Color(0.92f, 0.94f, 1f, _current.Moon));
            sky.SetFloat("_StarIntensity", _current.Stars);
            sky.SetFloat("_CloudCover", _current.Cover);
            sky.SetColor("_CloudColor", _current.CloudLight);
            sky.SetColor("_CloudShade", _current.CloudShade);
            sky.SetVector("_CloudOffset", _cloudOffset);
            sky.SetFloat("_Flash", Flash * 0.6f);
            if (RenderSettings.fog && RenderSettings.skybox == sky) RenderSettings.fogColor = Color.Lerp(_current.Horizon, _current.Zenith, 0.25f);

            SetEmission(ref _rain, false, _current.Rain * 1500f);
            SetEmission(ref _snow, true, _current.Snow * 700f);
        }

        private void LateUpdate()
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null) return;
            if (_rain != null) _rain.transform.position = head.position + Vector3.up * 12f;
            if (_snow != null) _snow.transform.position = head.position + Vector3.up * 10f;
        }

        private void UpdateLightning(string weather)
        {
            Flash = Mathf.Max(0f, Flash - Time.deltaTime * 4f);
            if (weather != "storm") { _nextLightning = -1f; return; }
            if (_nextLightning < 0f) _nextLightning = Time.time + Random.Range(2f, 5f);
            if (Time.time < _nextLightning) return;
            Flash = 1f;
            _nextLightning = Time.time + Random.Range(5f, 12f);
        }

        private void SetEmission(ref ParticleSystem system, bool snow, float rate)
        {
            if (system == null && rate < 1f) return;
            if (system == null) system = CreateWeather(snow);
            var emission = system.emission;
            emission.rateOverTime = rate < 1f ? 0f : rate;
        }

        private ParticleSystem CreateWeather(bool snow)
        {
            var host = new GameObject(snow ? "Weather snow" : "Weather rain");
            host.transform.SetParent(transform, false);
            var system = host.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = snow ? 2000 : 3500;
            main.startLifetime = snow ? 9f : 1.1f;
            main.startSpeed = 0f;
            main.startSize = snow ? new ParticleSystem.MinMaxCurve(0.05f, 0.1f) : new ParticleSystem.MinMaxCurve(0.025f);
            main.startColor = snow ? new Color(1f, 1f, 1f, 0.9f) : new Color(0.75f, 0.8f, 0.92f, 0.45f);
            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(28f, 0.5f, 28f);
            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.World;
            velocity.x = new ParticleSystem.MinMaxCurve(snow ? 0.2f : 0.6f);
            velocity.y = new ParticleSystem.MinMaxCurve(snow ? -1.1f : -14f);
            velocity.z = new ParticleSystem.MinMaxCurve(snow ? 0.1f : 0.3f);
            if (snow)
            {
                var noise = system.noise;
                noise.enabled = true;
                noise.strength = 0.5f;
                noise.frequency = 0.3f;
            }
            var renderer = host.GetComponent<ParticleSystemRenderer>();
            var template = Resources.Load<Material>("WeatherParticle");
            renderer.sharedMaterial = template != null ? template : new Material(Shader.Find("SceneGen/WeatherParticle"));
            renderer.renderMode = snow ? ParticleSystemRenderMode.Billboard : ParticleSystemRenderMode.Stretch;
            renderer.velocityScale = snow ? 0f : 0.045f;
            renderer.lengthScale = snow ? 1f : 1.5f;
            // Drops right in front of the eye would otherwise fill the view as wide streaks.
            renderer.maxParticleSize = snow ? 0.012f : 0.006f;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            var emission = system.emission;
            emission.rateOverTime = 0f;
            system.Play();
            return system;
        }

        private static Light FindDirectionalLight()
        {
            foreach (var light in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional) return light;
            return null;
        }

        private void OnDestroy()
        {
            if (_sky != null) Destroy(_sky);
        }
    }
}
