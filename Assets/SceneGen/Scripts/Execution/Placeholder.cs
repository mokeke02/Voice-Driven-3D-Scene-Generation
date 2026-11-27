using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Phase-one stand-in for a slow operation: a neutral block with a pulsing
    /// emission so the user can see that something is on its way. The executor
    /// cross-fades it out when the real asset arrives.
    ///
    /// Authoring contract for a prefab assigned to OperationExecutor instead of
    /// the built-in default (week 2, to confirm with Maurice):
    /// - pivot at the base centre, like every catalog prefab, because the
    ///   executor ground-snaps the pivot;
    /// - about one metre on the longest axis at scale 1, so an operation's scale
    ///   factor means the same thing before and after the swap;
    /// - one renderer with a URP material exposing _EmissionColor (the
    ///   slot this pulse drives) and _BaseColor (the slot the fades drive);
    /// - a collider, or the executor adds an approximate bounds box;
    /// - no AgentVisible component; the executor adds one and keys it to the id.
    /// </summary>
    public class Placeholder : MonoBehaviour
    {
        private const float PreviewOpacity = 0.5f;
        [Tooltip("Emission pulses between black and this color.")]
        [SerializeField] private Color pulseColor = new Color(1f, 0.55f, 0.18f);
        [SerializeField] private float pulseSpeed = 2.5f;

        private Material _material;
        private byte[] _shownImage;
        private Texture2D _preview;
        private Mesh _cubeMesh;
        public GenerationProgress Progress;

        /// <summary>
        /// Builds the default placeholder in code so the two-phase path works with
        /// no prefab assigned: a unit cube whose pivot sits at its base.
        /// </summary>
        public static GameObject CreateDefault(Transform parent)
        {
            var root = new GameObject("placeholder");
            root.transform.SetParent(parent, false);

            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.transform.SetParent(root.transform, false);
            block.transform.localPosition = new Vector3(0f, 0.5f, 0f);

            // Unity's default cube rotates the negative-Z face UVs by 180 degrees.
            // Give this instance an upright image on every vertical face.
            var mesh = block.GetComponent<MeshFilter>().mesh;
            var uv = mesh.uv;
            var normals = mesh.normals;
            for (int i = 0; i < uv.Length; i++)
                if (normals[i].z < -0.5f) uv[i] = Vector2.one - uv[i];
            mesh.uv = uv;
            root.AddComponent<Placeholder>()._cubeMesh = mesh;
            return root;
        }

        private void Awake()
        {
            var blockRenderer = GetComponentInChildren<Renderer>();
            if (blockRenderer == null) return;
            // Own the transparent copy; never change the shared project material.
            _material = FadeHandle.MakeTransparentClone(blockRenderer.sharedMaterial);
            blockRenderer.sharedMaterial = _material;
            blockRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var color = _material.color;
            color.a = PreviewOpacity;
            _material.color = color;
            _material.EnableKeyword("_EMISSION");
            _material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }

        private void Update()
        {
            if (Progress != null)
            {
                if (Progress.Image != null && Progress.Image != _shownImage)
                {
                    _shownImage = Progress.Image;
                    if (_preview != null) Destroy(_preview);
                    _preview = new Texture2D(2, 2);
                    if (_preview.LoadImage(_shownImage) && _material != null)
                    {
                        _material.mainTexture = _preview;
                        _material.color = new Color(1f, 1f, 1f, PreviewOpacity);
                        if (_material.HasProperty("_BaseMap")) _material.SetTexture("_BaseMap", _preview);
                        _material.DisableKeyword("_EMISSION");
                    }
                }
            }
            // While a fade is running, FadeHandle has swapped this material out of
            // the renderer, so the pulse pauses for the length of the fade.
            if (_preview != null || _material == null || !_material.HasProperty("_EmissionColor")) return;
            float t = 0.5f + 0.5f * Mathf.Sin(Time.time * pulseSpeed);
            _material.SetColor("_EmissionColor", pulseColor * t);
        }

        private void OnDestroy()
        {
            if (Progress != null && !Progress.Finished) Progress.Cancel();
            if (_preview != null) Destroy(_preview);
            if (_material != null) Destroy(_material);
            if (_cubeMesh != null) Destroy(_cubeMesh);
        }
    }
}
