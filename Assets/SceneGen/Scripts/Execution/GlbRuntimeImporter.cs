using System.Collections.Generic;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Runtime GLB import via glTFast, throttled by a TimeBudgetPerFrameDeferAgent
    /// so import work never blocks a VR frame for long.
    /// </summary>
    public class GlbRuntimeImporter : MonoBehaviour
    {
        private TimeBudgetPerFrameDeferAgent _deferAgent;
        private readonly List<(List<GameObject> owners, GltfImport import)> _loaded = new List<(List<GameObject>, GltfImport)>();

        private void Update()
        {
            for (int i = _loaded.Count - 1; i >= 0; i--)
            {
                _loaded[i].owners.RemoveAll(owner => owner == null);
                if (_loaded[i].owners.Count > 0) continue;
                _loaded[i].import.Dispose();
                _loaded.RemoveAt(i);
            }
        }

        public void RetainClone(GameObject source, GameObject clone)
        {
            foreach (var item in _loaded)
            {
                if (item.owners.Exists(owner => owner != null && (owner == source || owner.transform.IsChildOf(source.transform))))
                {
                    item.owners.Add(clone);
                    return;
                }
            }
        }

        private void OnDestroy()
        {
            foreach (var item in _loaded) item.import.Dispose();
            _loaded.Clear();
        }

        private void Awake()
        {
            _deferAgent = GetComponent<TimeBudgetPerFrameDeferAgent>();
            if (_deferAgent == null)
            {
                _deferAgent = gameObject.AddComponent<TimeBudgetPerFrameDeferAgent>();
            }
        }

        /// <summary>
        /// Imports GLB bytes and instantiates the main scene under a new root.
        /// Returns null on failure.
        /// </summary>
        public async Task<GameObject> ImportAsync(byte[] glbBytes, string rootName)
        {
            var import = new GltfImport(deferAgent: _deferAgent);
            GameObject root = null;
            bool retained = false;
            try
            {
                if (!await import.LoadGltfBinary(glbBytes) || this == null)
                {
                    Debug.LogError("[GlbRuntimeImporter] LoadGltfBinary failed or import was interrupted");
                    return null;
                }
                root = new GameObject(rootName);
                if (!await import.InstantiateMainSceneAsync(root.transform) || this == null)
                {
                    Debug.LogError("[GlbRuntimeImporter] InstantiateMainSceneAsync failed or import was interrupted");
                    return null;
                }
                // glTFast owns the runtime meshes, textures and materials. Keep them
                // while the object exists, then release them after removal or retry.
                _loaded.Add((new List<GameObject> { root }, import));
                retained = true;
                return root;
            }
            finally
            {
                if (!retained)
                {
                    if (root != null) Destroy(root);
                    import.Dispose();
                }
            }
        }
    }
}
