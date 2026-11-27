using System;
using System.Collections;
using System.Collections.Generic;
using SceneGen.SceneState;
using UnityEngine;
using UnityEngine.Networking;

namespace SceneGen.Execution
{
    /// <summary>
    /// Applies skyboxes with a fade-through-dark transition. A file://skybox/id
    /// url resolves against the local library below (primary path, no network,
    /// see the research repository's resources/app-docs/protocol.md set_skybox). An http(s) url downloads a generated
    /// equirectangular texture. No url, or an unknown library id, applies the
    /// procedural sky (AtmosphereController), or the static fallback without it.
    /// </summary>
    public class SkyboxController : MonoBehaviour
    {
        [Serializable]
        public class LibraryEntry
        {
            [Tooltip("Matches an id in agent/skybox_library.json, e.g. beach_sunset")]
            public string id;
            public Material material;
        }

        [Tooltip("Local skybox library: file://skybox/<id> urls resolve to these materials.")]
        [SerializeField] private List<LibraryEntry> library = new List<LibraryEntry>();
        [Tooltip("Material using the Skybox/Panoramic shader. The downloaded texture is assigned to it.")]
        [SerializeField] private Material panoramicSkyboxMaterial;
        [Tooltip("Applied when set_skybox arrives without a texture URL.")]
        [SerializeField] private Material fallbackSkyboxMaterial;
        [SerializeField] private float fadeSeconds = 1.0f;

        private const string LibraryUriPrefix = "file://skybox/";

        private Texture2D _currentTexture;
        public string CurrentUrl { get; private set; }

        /// <summary>Runs the full set_skybox operation. Never throws; failures fall back.</summary>
        public IEnumerator ApplySkybox(string prompt, string url)
        {
            // Without an image the procedural sky follows time of day and weather.
            var atmosphere = FindFirstObjectByType<AtmosphereController>();
            Material target = atmosphere != null ? atmosphere.SkyMaterial : fallbackSkyboxMaterial;

            if (!string.IsNullOrEmpty(url) && url.StartsWith(LibraryUriPrefix))
            {
                string id = url.Substring(LibraryUriPrefix.Length);
                var entry = library.Find(e => e != null && e.id == id && e.material != null);
                if (entry != null)
                {
                    target = entry.material;
                }
                else
                {
                    Debug.LogWarning($"[SkyboxController] Unknown library id '{id}', using fallback skybox");
                }
            }
            else if (!string.IsNullOrEmpty(url))
            {
                using (var request = UnityWebRequestTexture.GetTexture(url))
                {
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        var texture = DownloadHandlerTexture.GetContent(request);
                        panoramicSkyboxMaterial.SetTexture("_MainTex", texture);
                        if (_currentTexture != null) Destroy(_currentTexture);
                        _currentTexture = texture;
                        target = panoramicSkyboxMaterial;
                    }
                    else
                    {
                        Debug.LogWarning($"[SkyboxController] Download failed ({request.error}), using fallback skybox");
                    }
                }
            }

            if (RenderSettings.skybox != target) yield return FadeThroughDark(target);
            // The snapshot's prompt names a sky image; the procedural sky has none.
            EnvironmentState.SkyboxPrompt = atmosphere != null && target == atmosphere.SkyMaterial ? null : prompt;
            CurrentUrl = url;
        }

        private IEnumerator FadeThroughDark(Material target)
        {
            var current = RenderSettings.skybox;

            // Fade the current skybox to black when its shader supports exposure.
            if (current != null && current.HasProperty("_Exposure"))
            {
                float startExposure = current.GetFloat("_Exposure");
                for (float t = 0f; t < 1f; t += Time.deltaTime / (fadeSeconds * 0.5f))
                {
                    current.SetFloat("_Exposure", Mathf.Lerp(startExposure, 0f, t));
                    yield return null;
                }
                current.SetFloat("_Exposure", startExposure);
            }

            RenderSettings.skybox = target;

            // Fade the new skybox up from black.
            if (target != null && target.HasProperty("_Exposure"))
            {
                float endExposure = 1f;
                target.SetFloat("_Exposure", 0f);
                for (float t = 0f; t < 1f; t += Time.deltaTime / (fadeSeconds * 0.5f))
                {
                    target.SetFloat("_Exposure", Mathf.Lerp(0f, endExposure, t));
                    yield return null;
                }
                target.SetFloat("_Exposure", endExposure);
            }

            DynamicGI.UpdateEnvironment();
        }
    }
}
