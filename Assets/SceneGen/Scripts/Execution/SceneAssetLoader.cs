using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;
using UnityEngine.Networking;
using Object = UnityEngine.Object;

namespace SceneGen.Execution
{
    /// <summary>
    /// Resolves library URIs and imports inactive objects for scene placement.
    /// </summary>
    internal sealed class SceneAssetLoader
    {
        private const string OnlineUriPrefix = "online://";
        // Quest budget for one downloaded model; the agent already filters search results.
        private const int MaxOnlineTriangles = 50000;

        private readonly GlbRuntimeImporter _importer;
        private readonly Transform _sceneRoot;
        private readonly Func<string> _agentBaseUrl;
        private readonly Action<string> _status;

        /// <param name="agentBaseUrl">Read only when a download is needed, so a changed URL takes effect.</param>
        /// <param name="status">Progress text for the user, such as a running download.</param>
        public SceneAssetLoader(GlbRuntimeImporter importer, Transform sceneRoot, Func<string> agentBaseUrl, Action<string> status)
        {
            _importer = importer;
            _sceneRoot = sceneRoot;
            _agentBaseUrl = agentBaseUrl;
            _status = status;
        }

        public static bool IsOnlineUri(string assetUri) => assetUri != null && assetUri.StartsWith(OnlineUriPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Resolves a library or online:// asset and loads it inactive. The entry
        /// carries the local lib:// URI that a saved world records.
        /// </summary>
        public IEnumerator ResolveAndLoad(string assetUri, string category, float? height, string id,
            Action<GameObject, CatalogAssetManifest, string> completed)
        {
            CatalogAssetManifest entry = null;
            string error = null;
            if (IsOnlineUri(assetUri))
                yield return ResolveOnline(assetUri, category, height, (resolved, failure) => { entry = resolved; error = failure; });
            else entry = AssetCatalog.Resolve(category, assetUri);
            if (entry == null)
            {
                completed(null, null, error ?? $"Unknown asset '{assetUri ?? category}'.");
                yield break;
            }
            yield return LoadCatalogAsset(entry.AssetUri, id, (loaded, failure) => completed(loaded, entry, failure));
        }

        /// <summary>
        /// online://polypizza/&lt;id&gt; to a catalog entry: the local copy when one
        /// exists, otherwise a download through the agent (which holds the API key),
        /// checked and kept as lib://online/polypizza/&lt;id&gt; with its credit.
        /// </summary>
        public IEnumerator ResolveOnline(string assetUri, string category, float? height, Action<CatalogAssetManifest, string> completed)
        {
            string rest = assetUri.Substring(OnlineUriPrefix.Length);
            int slash = rest.IndexOf('/');
            string provider = slash > 0 ? rest.Substring(0, slash) : "";
            string id = slash > 0 ? rest.Substring(slash + 1) : "";
            if (provider != "polypizza" || id.Length == 0)
            {
                completed(null, $"Unknown online asset '{assetUri}'.");
                yield break;
            }
            string cachedUri = OnlineAssetCache.UriFor(provider, id);
            if (OnlineAssetCache.Shared.Find(cachedUri) == null)
            {
                string baseUrl = _agentBaseUrl();
                if (string.IsNullOrEmpty(baseUrl)) { completed(null, "The agent connection is unavailable, so online models cannot be downloaded."); yield break; }
                _status("Downloading a model from Poly Pizza...");
                using (var request = UnityWebRequest.Get(baseUrl + "/online/" + provider + "/" + UnityWebRequest.EscapeURL(id)))
                {
                    request.timeout = 90;
                    yield return request.SendWebRequest();
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        string detail = null;
                        try { detail = JObject.Parse(request.downloadHandler.text).Value<string>("detail"); } catch (Exception) { }
                        completed(null, "Online model download failed: " + (detail ?? request.error) + " Choose a library object or offer generation.");
                        yield break;
                    }
                    OnlineAsset asset;
                    byte[] glb;
                    try
                    {
                        var json = JObject.Parse(request.downloadHandler.text);
                        glb = Convert.FromBase64String(json.Value<string>("glb_base64") ?? "");
                        asset = new OnlineAsset
                        {
                            Provider = provider, Id = id, Category = category,
                            Name = json.Value<string>("name"), Creator = json.Value<string>("creator"),
                            License = json.Value<string>("license"), LicenseUrl = json.Value<string>("license_url"),
                            Attribution = json.Value<string>("attribution"),
                            SourceUrl = json.Value<string>("source_url"), Triangles = json.Value<int?>("triangles"),
                            Height = Mathf.Clamp(height ?? DefaultHeight(category), 0.05f, 40f)
                        };
                    }
                    catch (Exception failure) when (failure is FormatException || failure is JsonException)
                    {
                        completed(null, "The agent returned an invalid online model.");
                        yield break;
                    }
                    // Import once to check the file and measure its footprint before keeping it.
                    GameObject probe = null;
                    string importError = null;
                    yield return ImportMesh(glb, "online probe " + id, (loaded, error) => { probe = loaded; importError = error; });
                    if (probe == null) { completed(null, importError); yield break; }
                    int triangles = probe.GetComponentsInChildren<MeshFilter>(true).Sum(f => f.sharedMesh != null ? f.sharedMesh.triangles.Length / 3 : 0)
                        + probe.GetComponentsInChildren<SkinnedMeshRenderer>(true).Sum(r => r.sharedMesh != null ? r.sharedMesh.triangles.Length / 3 : 0);
                    var normalized = Normalize(probe, "online probe", asset.Height);
                    var bounds = MeshBounds(normalized);
                    Object.Destroy(normalized);
                    if (triangles > MaxOnlineTriangles)
                    {
                        completed(null, $"That model has {triangles} triangles, too detailed for the headset. Choose another result.");
                        yield break;
                    }
                    asset.Size = new[] { Mathf.Round(Mathf.Max(bounds.size.x, bounds.size.z) * 10f) / 10f, Mathf.Round(bounds.size.y * 10f) / 10f };
                    try { OnlineAssetCache.Shared.Save(asset, glb); }
                    catch (Exception failure) when (failure is System.IO.IOException || failure is System.IO.InvalidDataException || failure is UnauthorizedAccessException)
                    {
                        completed(null, "Could not keep the online model on this device: " + failure.Message);
                        yield break;
                    }
                }
            }
            completed(AssetCatalog.Resolve(null, cachedUri), null);
        }

        /// <summary>Loads a lib:// mesh from the generated library or the online cache.</summary>
        public IEnumerator LoadCatalogAsset(string assetUri, string id, Action<GameObject, string> completed)
        {
            bool online = assetUri.StartsWith(OnlineAssetCache.UriPrefix, StringComparison.Ordinal);
            float height = 0f;
            byte[] bytes;
            try
            {
                if (online)
                {
                    var cache = OnlineAssetCache.Shared;
                    bytes = cache.ReadMesh(assetUri);
                    height = cache.Find(assetUri).Height;
                }
                else bytes = GeneratedAssetLibrary.Shared.ReadMesh(assetUri);
            }
            catch (Exception failure)
            {
                string source = online ? "cached online model" : "saved library asset";
                completed(null, $"Could not read {source}: {failure.Message}");
                yield break;
            }
            yield return ImportMesh(bytes, id, (model, error) =>
                completed(online && model != null ? Normalize(model, id, height) : model, error));
        }

        /// <summary>Imports GLB bytes as an inactive object; a file without renderers counts as a failure.</summary>
        public IEnumerator ImportMesh(byte[] bytes, string id, Action<GameObject, string> completed)
        {
            if (_importer == null) { completed(null, "Mesh importer is unavailable. Check the scene setup."); yield break; }
            Task<GameObject> import = null;
            string error = null;
            try { import = _importer.ImportAsync(bytes, id); }
            catch (Exception failure) { error = failure.Message; }
            if (import == null) { completed(null, "Loading mesh failed. " + error); yield break; }
            while (!import.IsCompleted) yield return null;
            var instance = !import.IsFaulted && !import.IsCanceled ? import.Result : null;
            if (instance != null && instance.GetComponentsInChildren<Renderer>(true).Length == 0)
            {
                Object.Destroy(instance);
                instance = null;
            }
            if (instance != null) instance.SetActive(false);
            completed(instance, instance != null ? null : "Loading mesh failed: " +
                (import.Exception?.GetBaseException().Message ?? "Invalid or incomplete GLB.") + " Restore the saved mesh or retry generation.");
        }

        /// <summary>
        /// Copies a loaded template inactive under the scene root, so the copy cannot
        /// change the live registry, and keeps the template's glTF resources alive for it.
        /// </summary>
        public GameObject Clone(GameObject template)
        {
            var stagingRoot = new GameObject("Saved asset staging");
            stagingRoot.SetActive(false);
            var instance = Object.Instantiate(template, stagingRoot.transform);
            instance.SetActive(false);
            instance.transform.SetParent(_sceneRoot, false);
            Object.Destroy(stagingRoot);
            _importer.RetainClone(template, instance);
            return instance;
        }

        /// <summary>Mesh bounds in the object's own frame; works while inactive, unlike Renderer.bounds.</summary>
        public static Bounds MeshBounds(GameObject target)
        {
            var root = target.transform.worldToLocalMatrix;
            bool any = false;
            var bounds = new Bounds();
            void Add(Mesh mesh, Transform transform)
            {
                if (mesh == null) return;
                var matrix = root * transform.localToWorldMatrix;
                var local = mesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var point = matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                        new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                    if (!any) { bounds = new Bounds(point, Vector3.zero); any = true; }
                    else bounds.Encapsulate(point);
                }
            }
            foreach (var filter in target.GetComponentsInChildren<MeshFilter>(true)) Add(filter.sharedMesh, filter.transform);
            foreach (var skinned in target.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Add(skinned.sharedMesh, skinned.transform);
            return any ? bounds : new Bounds(Vector3.zero, Vector3.one);
        }

        /// <summary>Online models arrive in arbitrary units and pivots: scale to height, base center at the pivot.</summary>
        private GameObject Normalize(GameObject imported, string id, float height)
        {
            var root = new GameObject(id);
            root.SetActive(false);
            root.transform.SetParent(_sceneRoot, false);
            var bounds = MeshBounds(imported);
            float factor = bounds.size.y > 1e-4f ? height / bounds.size.y : 1f;
            imported.transform.SetParent(root.transform, false);
            imported.transform.localScale *= factor;
            imported.transform.localPosition = -new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) * factor;
            imported.SetActive(true);
            return root;
        }

        /// <summary>Catalog height for the category when the planner gave none; 1 m otherwise.</summary>
        private static float DefaultHeight(string category)
        {
            var size = AssetCatalog.Resolve(category)?.Size;
            return size != null ? size[1] : 1f;
        }
    }
}
