using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// VR comfort transitions for every operation. The executor declares which
    /// transition to run; nothing here is specific to a particular object type.
    /// One instance lives in the scene.
    /// </summary>
    public class TransitionRunner : MonoBehaviour
    {
        [Header("Durations (seconds)")]
        [SerializeField] private float fadeInDuration = 0.5f;
        [Tooltip("Used instead of fadeInDuration when the spawn point is inside the user's central FOV.")]
        [SerializeField] private float gentleFadeInDuration = 1.2f;
        [SerializeField] private float dissolveDuration = 0.5f;
        [SerializeField] private float tweenDuration = 0.7f;
        [SerializeField] private float propertyLerpDuration = 0.3f;

        private readonly Dictionary<Transform, int> _activeTransformTweens = new Dictionary<Transform, int>();

        public bool IsTweening(Transform target) => _activeTransformTweens.ContainsKey(target);

        /// <summary>Fade-in on add. Slower when spawning inside the central FOV.</summary>
        public IEnumerator FadeIn(GameObject target, bool inCentralFov)
        {
            float duration = inCentralFov ? gentleFadeInDuration : fadeInDuration;
            var handle = FadeHandle.Create(target);
            handle.SetAlpha(0f);
            yield return LerpAlpha(handle, 0f, 1f, duration);
            handle.Restore();
        }

        /// <summary>Dissolve on remove: alpha fade to zero, then destroy.</summary>
        public IEnumerator DissolveAndDestroy(GameObject target)
        {
            var handle = FadeHandle.Create(target);
            yield return LerpAlpha(handle, 1f, 0f, dissolveDuration);
            // Destroy is deferred to the end of the frame. Release colliders now
            // so the next completed operation can reuse this space immediately.
            if (target != null) target.SetActive(false);
            Destroy(target);
        }

        /// <summary>Tween on move, rotate and scale. Null arguments keep the current value.</summary>
        public IEnumerator TweenTransform(Transform target, Vector3? position, float? rotationY, float? scale)
        {
            Vector3 startPos = target.position;
            Quaternion startRot = target.rotation;
            Vector3 startScale = target.localScale;
            Vector3 endPos = position ?? startPos;
            Quaternion endRot = rotationY.HasValue ? Quaternion.Euler(0f, rotationY.Value, 0f) : startRot;
            Vector3 endScale = scale.HasValue ? Vector3.one * scale.Value : startScale;

            _activeTransformTweens.TryGetValue(target, out int count);
            _activeTransformTweens[target] = count + 1;
            try
            {
                for (float t = 0f; t < 1f; t += Time.deltaTime / tweenDuration)
                {
                    if (target == null) yield break;
                    float s = Mathf.SmoothStep(0f, 1f, t);
                    target.position = Vector3.Lerp(startPos, endPos, s);
                    target.rotation = Quaternion.Slerp(startRot, endRot, s);
                    target.localScale = Vector3.Lerp(startScale, endScale, s);
                    yield return null;
                }
                if (target == null) yield break;
                target.position = endPos;
                target.rotation = endRot;
                target.localScale = endScale;
            }
            finally
            {
                if (_activeTransformTweens[target] == 1) _activeTransformTweens.Remove(target);
                else _activeTransformTweens[target]--;
            }
        }

        /// <summary>Cross-fade on replace: the new object fades in while the old dissolves.</summary>
        public IEnumerator CrossFadeReplace(GameObject oldObject, GameObject newObject)
        {
            var fadeOut = StartCoroutine(DissolveAndDestroy(oldObject));
            yield return FadeIn(newObject, false);
            yield return fadeOut;
        }

        /// <summary>
        /// Populate reveal: every object starts invisible in the same frame, then they
        /// fade in nearest first, spread over spreadSeconds, so a layer appears as one
        /// wave instead of a long sequence of single fades.
        /// </summary>
        public IEnumerator RevealGroup(IReadOnlyList<GameObject> objects, Vector3 viewer, float spreadSeconds)
        {
            var order = new List<GameObject>(objects);
            order.Sort((a, b) => (a.transform.position - viewer).sqrMagnitude.CompareTo((b.transform.position - viewer).sqrMagnitude));
            var handles = new FadeHandle[order.Count];
            for (int i = 0; i < order.Count; i++) { handles[i] = FadeHandle.Create(order[i]); handles[i].SetAlpha(0f); }
            float total = spreadSeconds + fadeInDuration;
            for (float elapsed = 0f; elapsed < total; elapsed += Time.deltaTime)
            {
                for (int i = 0; i < order.Count; i++)
                {
                    if (order[i] == null) continue;
                    float start = order.Count > 1 ? spreadSeconds * i / (order.Count - 1) : 0f;
                    handles[i].SetAlpha(Mathf.Clamp01((elapsed - start) / fadeInDuration));
                }
                yield return null;
            }
            for (int i = 0; i < order.Count; i++)
                if (order[i] != null) { handles[i].SetAlpha(1f); handles[i].Restore(); }
        }

        /// <summary>Short color lerp on set_property for the color key.</summary>
        public IEnumerator LerpBaseColor(GameObject target, Color endColor)
        {
            var renderers = target.GetComponentsInChildren<Renderer>();
            for (float t = 0f; t < 1f; t += Time.deltaTime / propertyLerpDuration)
            {
                foreach (var renderer in renderers)
                {
                    if (renderer == null) continue;
                    foreach (var material in renderer.materials)
                    {
                        string prop = BaseColorProperty(material);
                        if (prop != null)
                        {
                            material.SetColor(prop, Color.Lerp(material.GetColor(prop), endColor, t));
                        }
                    }
                }
                yield return null;
            }
            SetBaseColor(target, endColor);
        }

        /// <summary>Immediate color for restored worlds, which reveal everything at once.</summary>
        public void SetBaseColor(GameObject target, Color color)
        {
            foreach (var renderer in target.GetComponentsInChildren<Renderer>())
            {
                if (renderer == null) continue;
                foreach (var material in renderer.materials)
                {
                    string prop = BaseColorProperty(material);
                    if (prop != null) material.SetColor(prop, color);
                }
            }
        }

        /// <summary>
        /// Base color under the three shader conventions in the project: URP Lit,
        /// the older built-in name, and glTFast's Shader Graphs/glTF-* on imported
        /// gen:// meshes, which exposes neither of the first two.
        /// </summary>
        private static string BaseColorProperty(Material material)
        {
            if (material.HasProperty("_BaseColor")) return "_BaseColor";
            if (material.HasProperty("_Color")) return "_Color";
            return material.HasProperty("baseColorFactor") ? "baseColorFactor" : null;
        }

        private static IEnumerator LerpAlpha(FadeHandle handle, float from, float to, float duration)
        {
            for (float t = 0f; t < 1f; t += Time.deltaTime / duration)
            {
                handle.SetAlpha(Mathf.Lerp(from, to, t));
                yield return null;
            }
            handle.SetAlpha(to);
        }
    }
}
