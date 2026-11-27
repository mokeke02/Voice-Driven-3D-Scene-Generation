using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneGen.Execution
{
    /// <summary>
    /// Temporarily swaps an object's materials for transparent URP clones so it can
    /// be alpha-faded, then restores the original shared materials. Works with
    /// URP Lit style shaders exposing _Surface and _BaseColor; other shaders keep
    /// their look and simply pop instead of fading.
    /// </summary>
    public class FadeHandle
    {
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly List<Material[]> _originals = new List<Material[]>();
        private readonly List<Material[]> _clones = new List<Material[]>();

        public static FadeHandle Create(GameObject target)
        {
            var handle = new FadeHandle();
            foreach (var renderer in target.GetComponentsInChildren<Renderer>())
            {
                var originals = renderer.sharedMaterials;
                var clones = new Material[originals.Length];
                for (int i = 0; i < originals.Length; i++)
                {
                    clones[i] = originals[i] != null ? MakeTransparentClone(originals[i]) : null;
                }
                handle._renderers.Add(renderer);
                handle._originals.Add(originals);
                handle._clones.Add(clones);
                renderer.sharedMaterials = clones;
            }
            return handle;
        }

        // Alpha is a fade fraction of the original opacity, including previews.
        public void SetAlpha(float alpha)
        {
            for (int r = 0; r < _clones.Count; r++)
            {
                for (int i = 0; i < _clones[r].Length; i++)
                {
                    var material = _clones[r][i];
                    if (material == null) continue;
                    if (material.HasProperty("_BaseColor"))
                    {
                        var c = material.GetColor("_BaseColor");
                        c.a = _originals[r][i].GetColor("_BaseColor").a * alpha;
                        material.SetColor("_BaseColor", c);
                    }
                    else if (material.HasProperty("_Color"))
                    {
                        var c = material.GetColor("_Color");
                        c.a = _originals[r][i].GetColor("_Color").a * alpha;
                        material.SetColor("_Color", c);
                    }
                }
            }
        }

        /// <summary>Puts the original shared materials back and destroys the clones.</summary>
        public void Restore()
        {
            for (int i = 0; i < _renderers.Count; i++)
            {
                if (_renderers[i] != null)
                {
                    _renderers[i].sharedMaterials = _originals[i];
                }
                foreach (var clone in _clones[i])
                {
                    if (clone != null) Object.Destroy(clone);
                }
            }
            _renderers.Clear();
            _originals.Clear();
            _clones.Clear();
        }

        internal static Material MakeTransparentClone(Material source)
        {
            var clone = new Material(source);
            if (clone.HasProperty("_Surface"))
            {
                // URP Lit / Simple Lit transparent surface setup.
                clone.SetFloat("_Surface", 1f);
                clone.SetFloat("_Blend", 0f);
                clone.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                clone.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                clone.SetFloat("_ZWrite", 0f);
                clone.SetOverrideTag("RenderType", "Transparent");
                clone.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                clone.renderQueue = (int)RenderQueue.Transparent;
            }
            return clone;
        }
    }
}
