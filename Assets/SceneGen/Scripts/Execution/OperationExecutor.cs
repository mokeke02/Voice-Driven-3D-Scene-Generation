using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    /// <summary>
    /// Executes operation batches from the agent in order, validates each operation
    /// at the system boundary, runs the declared comfort transition, and reports an
    /// execution_result with a fresh snapshot.
    /// </summary>
    public class OperationExecutor : MonoBehaviour
    {
        [SerializeField] private TransitionRunner transitions;
        [SerializeField] private SkyboxController skyboxController;
        [SerializeField] private LightingController lightingController;
        [SerializeField] private GlbRuntimeImporter glbImporter;
        [Tooltip("Component implementing IFocusObjectGenerator, normally CachedFocusObjectGenerator.")]
        [SerializeField] private MonoBehaviour focusObjectGenerator;
        [Tooltip("Optional. Stands in while a slow operation completes; see the contract on Placeholder. Empty uses the built-in default.")]
        [SerializeField] private GameObject placeholderPrefab;
        [Tooltip("Parent for all spawned objects.")]
        [SerializeField] private Transform sceneRoot;
        [Tooltip("Head transform for the central FOV check, e.g. CenterEyeAnchor.")]
        [SerializeField] private Transform headTransform;
        [SerializeField] private float centralFovDegrees = 25f;
        [Tooltip("Comfort cap (issue #10): minimum pause between consecutive operations of one batch, so a large batch never machine-guns visible changes.")]
        [SerializeField] private float secondsBetweenOperations = 0.35f;
        [Tooltip("Agent HTTP base for online model downloads. Empty uses the AgentConnection's server.")]
        [SerializeField] private string onlineLibraryUrl = "";

        // A village is a few hundred low-poly objects; more than this risks the
        // headset frame rate and makes every planner turn slower.
        private const int MaxSceneObjects = 400;

        /// <summary>
        /// Raised when a deferred operation finishes, long after its batch reported
        /// ok. The orchestrator puts the message on the wrist; Execution does not
        /// reference UI.
        /// </summary>
        public event Action<string> OnDeferredStatus;
        /// <summary>Starts steady ground aiming in the input layer. Null when pointing is unavailable.</summary>
        public Func<PointPurpose, string, PointRequest> RequestPoint { get; set; }
        /// <summary>Moves the user onto ground at a position. Returns false when the spot is blocked.</summary>
        public Func<Vector3, bool> TeleportUser { get; set; }

        private SceneObjectGeneration _generation;
        private EnvironmentController _environment;
        private SceneAssetLoader _assets;
        private int _activeBatches;
        public bool IsBusy => _activeBatches > 0 || IsGenerating;
        public bool IsGenerating => _generation?.IsGenerating ?? false;

        private Transform Head => headTransform != null ? headTransform : Camera.main?.transform;

        private void Awake()
        {
            var generator = focusObjectGenerator as IFocusObjectGenerator;
            // Runtime wiring keeps Setup.unity unchanged.
            _environment = GetComponent<EnvironmentController>();
            if (_environment == null) _environment = gameObject.AddComponent<EnvironmentController>();
            if (GetComponent<AtmosphereController>() == null) gameObject.AddComponent<AtmosphereController>();
            _assets = new SceneAssetLoader(glbImporter, sceneRoot,
                () => !string.IsNullOrEmpty(onlineLibraryUrl) ? onlineLibraryUrl.TrimEnd('/') : FindFirstObjectByType<AgentConnection>()?.HttpBaseUrl,
                status => OnDeferredStatus?.Invoke(status));
            _generation = new SceneObjectGeneration(this, generator, _assets, transitions, sceneRoot,
                placeholderPrefab, status => OnDeferredStatus?.Invoke(status));
            if (generator == null && focusObjectGenerator != null)
            {
                Debug.LogError("[OperationExecutor] focusObjectGenerator does not implement IFocusObjectGenerator");
            }
        }

        public void Execute(OperationBatchMessage batch, SceneSnapshotExporter exporter,
            Action<ExecutionResultMessage> onComplete)
        {
            StartCoroutine(ExecuteBatch(batch, exporter, onComplete));
        }

        private IEnumerator ExecuteBatch(OperationBatchMessage batch, SceneSnapshotExporter exporter,
            Action<ExecutionResultMessage> onComplete)
        {
            _activeBatches++;
            try
            {
                var results = new List<OperationResult>();
                var newIds = new HashSet<string>();
                for (int i = 0; i < batch.Operations.Count; i++)
                {
                    var operation = batch.Operations[i];
                    string id = operation.Params?.Value<string>("id");
                    bool targetedEdit = operation.Op == "remove" || operation.Op == "move" || operation.Op == "rotate" ||
                        operation.Op == "scale" || operation.Op == "replace" || operation.Op == "set_property";
                    if (operation.Op == "move" && operation.Params?.Value<string>("destination") == "point" &&
                        (exporter.SelectedObjectId == null || id != exporter.SelectedObjectId))
                        results.Add(OperationResult.Fail(operation.OpId, "A pointed move requires the selected source object. Object unchanged."));
                    else if (targetedEdit && exporter.SelectedObjectId != null && id != exporter.SelectedObjectId && !newIds.Contains(id))
                        results.Add(OperationResult.Fail(operation.OpId, "Only the highlighted object may be edited in this request."));
                    else
                    {
                        yield return ExecuteOperation(operation, results);
                        if (operation.Op == "add" && results[results.Count - 1].Status == "ok") newIds.Add(id);
                    }
                    if (i < batch.Operations.Count - 1 && secondsBetweenOperations > 0f)
                    {
                        yield return new WaitForSeconds(secondsBetweenOperations);
                    }
                }
                onComplete(new ExecutionResultMessage
                {
                    BatchId = batch.BatchId,
                    Results = results,
                    Scene = exporter.BuildSnapshot()
                });
            }
            finally { _activeBatches--; }
        }

        private IEnumerator ExecuteOperation(Operation op, List<OperationResult> results)
        {
            switch (op.Op)
            {
                case OperationNames.Add: yield return ExecuteAdd(op, results); break;
                case OperationNames.Remove: yield return ExecuteRemove(op, results); break;
                case OperationNames.Move: yield return ExecuteMove(op, results); break;
                case OperationNames.Rotate: yield return ExecuteRotate(op, results); break;
                case OperationNames.Scale: yield return ExecuteScale(op, results); break;
                case OperationNames.Replace: yield return ExecuteReplace(op, results); break;
                case OperationNames.CancelGeneration: yield return ExecuteCancelGeneration(op, results); break;
                case OperationNames.SetProperty: yield return ExecuteSetProperty(op, results); break;
                case OperationNames.SetSkybox: yield return ExecuteSetSkybox(op, results); break;
                case OperationNames.SetLighting: yield return ExecuteSetLighting(op, results); break;
                case OperationNames.SetEnvironment: yield return ExecuteSetEnvironment(op, results); break;
                case OperationNames.Populate: yield return ExecutePopulate(op, results); break;
                case OperationNames.Teleport: yield return ExecuteTeleport(op, results); break;
                default:
                    results.Add(OperationResult.Fail(op.OpId, $"unknown op '{op.Op}'"));
                    break;
            }
        }

        // ---- add ----

        private IEnumerator ExecuteAdd(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out AddParams p) || string.IsNullOrEmpty(p.Id) ||
                string.IsNullOrEmpty(p.Category) || !IsValidDestination(p.Position, p.Destination))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (SceneObjectRegistry.Contains(p.Id))
            {
                results.Add(OperationResult.Fail(op.OpId, $"duplicate id '{p.Id}'"));
                yield break;
            }
            if (p.Scale <= 0f)
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid scale"));
                yield break;
            }

            string genPrompt = SceneObjectGeneration.GenPrompt(p.AssetUri);
            if (genPrompt != null && IsGenerating)
            {
                results.Add(OperationResult.Fail(op.OpId, "One new object at a time. Wait for the current object or cancel it in the Create menu."));
                yield break;
            }
            Vector3 requested;
            if (p.Destination == "point")
            {
                // Nothing appears until the user confirms where the object goes.
                PointRequest point = null;
                yield return AwaitPoint(PointPurpose.Place, null, request => point = request);
                if (point.Error != null)
                {
                    results.Add(OperationResult.Fail(op.OpId, point.Error));
                    yield break;
                }
                requested = point.Position;
            }
            else requested = AboveLandscape(ProtocolVector.ToVector3(p.Position));
            GameObject instance;
            string storedAssetUri = p.AssetUri;

            if (genPrompt != null)
            {
                // Module 2, phase one: a placeholder occupies the final position so
                // this turn can report ok and the executor is free for the next batch.
                instance = _generation.CreatePlaceholder(p.Id);
            }
            else
            {
                instance = null;
                CatalogAssetManifest entry = null;
                string loadError = null;
                yield return _assets.ResolveAndLoad(p.AssetUri, p.Category, p.Height, p.Id,
                    (loaded, resolved, error) => { instance = loaded; entry = resolved; loadError = error; });
                if (instance == null)
                {
                    results.Add(OperationResult.Fail(op.OpId, loadError));
                    yield break;
                }
                instance.SetActive(true);
                instance.name = p.Id;
                if (string.IsNullOrEmpty(storedAssetUri) || SceneAssetLoader.IsOnlineUri(storedAssetUri))
                {
                    storedAssetUri = entry.AssetUri;
                }
            }
            if (instance.GetComponentInChildren<Collider>() == null) SceneMeshSetup.AddShapeColliders(instance);

            var visible = instance.GetComponent<AgentVisible>();
            if (visible == null) visible = instance.AddComponent<AgentVisible>();
            visible.Initialize(p.Id, p.Category, storedAssetUri, p.Behavior);
            visible.GenerationModel = genPrompt == null ? null : _generation.CurrentGenerationModel;
            visible.GenerationKey = genPrompt == null ? null : Guid.NewGuid().ToString("N");
            var libraryEntry = GeneratedAssetLibrary.Shared.Find(storedAssetUri);
            if (libraryEntry != null)
            {
                visible.GenerationModel = libraryEntry.GenerationModel;
                visible.GenerationKey = libraryEntry.GenerationKey;
                visible.SourceAssetUri = libraryEntry.ParentAssetUri;
                visible.EnsureEditable("color");
                foreach (var property in libraryEntry.Properties)
                {
                    visible.EnsureEditable(property.Key);
                    visible.TrySetProperty(property.Key, property.Value);
                    if (property.Key == "color" && ColorUtility.TryParseHtmlString(property.Value, out Color color))
                        yield return transitions.LerpBaseColor(instance, color);
                }
            }

            instance.transform.rotation = Quaternion.Euler(0f, p.RotationY, 0f);
            instance.transform.localScale = Vector3.one * p.Scale;
            instance.transform.position = requested;
            Physics.SyncTransforms();

            Vector3 snapped = PlacementValidator.SnapToGround(requested, instance);
            instance.transform.position = snapped;
            Physics.SyncTransforms();

            // Kick generation off before the fade so a warm result is not held up
            // by a transition the user is already watching.
            Task<byte[]> generation = genPrompt != null ? _generation.StartGeneration(genPrompt, visible) : null;

            yield return transitions.FadeIn(instance, IsInCentralFov(snapped));
            results.Add(OperationResult.Ok(op.OpId));

            if (genPrompt != null)
            {
                StartCoroutine(_generation.CompleteFocusObject(genPrompt, generation, visible));
            }
        }

        // Local persistence reuses the executor, but restores exact saved poses.
        // Re-running ground snapping would raise assets with off-centre pivots.
        public IEnumerator RestoreWorld(SceneGraph graph, string skyboxUrl, Action<string> completed)
        {
            _activeBatches++;
            var staged = new Dictionary<string, GameObject>();
            try
            {
                var objects = new List<SceneObject>(graph.Objects);
                objects.AddRange(graph.Agents);
                string failure = null;
                var landscape = graph.Environment;
                if (landscape != null && !(EnvironmentController.IsValid(landscape.Ground, EnvironmentController.Grounds) &&
                    EnvironmentController.IsValid(landscape.Terrain, EnvironmentController.Terrains) &&
                    EnvironmentController.IsValid(landscape.Water, EnvironmentController.Waters) &&
                    EnvironmentController.IsValid(landscape.Fog, EnvironmentController.Fogs) &&
                    EnvironmentController.IsValid(landscape.Weather, AtmosphereController.Weathers)))
                    failure = "Saved world has an unknown environment.";
                foreach (var item in failure == null ? objects : new List<SceneObject>())
                {
                    if (string.IsNullOrEmpty(item.Id) || staged.ContainsKey(item.Id) || item.Position == null ||
                        item.Position.Length != 3 || Array.Exists(item.Position, v => !float.IsFinite(v)) ||
                        !float.IsFinite(item.Scale) || item.Scale <= 0f || !float.IsFinite(item.RotationY))
                    { failure = "Saved world contains an invalid or duplicate object."; break; }
                    GameObject instance = null;
                    string prompt = SceneObjectGeneration.GenPrompt(item.AssetUri);
                    if (prompt != null)
                    {
                        byte[] bytes = null;
                        try
                        {
                            if (!(focusObjectGenerator is CachedFocusObjectGenerator cached))
                                throw new InvalidOperationException("Saved mesh cache is unavailable.");
                            bytes = cached.CachedMesh(prompt, item.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel, item.GenerationKey);
                        }
                        catch (Exception error) { failure = error.Message; }
                        if (failure != null) break;
                        yield return _assets.ImportMesh(bytes, item.Id, (loaded, error) => { instance = loaded; failure = error; });
                    }
                    else
                    {
                        string assetUri = GeneratedAssetLibrary.Shared.Find(item.AssetUri)?.AssetUri ??
                            AssetCatalog.Resolve(item.Category, item.AssetUri)?.AssetUri;
                        if (assetUri == null) { failure = "Saved asset is missing: " + item.AssetUri; break; }
                        yield return _assets.LoadCatalogAsset(assetUri, item.Id, (loaded, error) => { instance = loaded; failure = error; });
                    }
                    if (instance == null) { failure = failure ?? "Saved mesh could not be loaded: " + item.AssetUri; break; }
                    instance.SetActive(false);
                    staged.Add(item.Id, instance);
                }
                if (failure != null)
                {
                    completed("World unchanged. " + failure);
                    yield break;
                }

                foreach (var item in new List<AgentVisible>(SceneObjectRegistry.All))
                {
                    SceneObjectRegistry.Unregister(item);
                    Destroy(item.gameObject);
                }
                // Saved poses rest on the saved terrain, so it must exist first.
                yield return _environment.Apply(landscape, true);
                yield return null;
                var restored = new List<GameObject>();
                foreach (var item in objects)
                {
                    var instance = staged[item.Id];
                    instance.transform.SetParent(sceneRoot, false);
                    instance.transform.SetPositionAndRotation(ProtocolVector.ToVector3(item.Position), Quaternion.Euler(0f, item.RotationY, 0f));
                    instance.transform.localScale = Vector3.one * item.Scale;
                    if (instance.GetComponentInChildren<Collider>(true) == null) SceneMeshSetup.AddShapeColliders(instance);
                    var visible = instance.GetComponent<AgentVisible>() ?? instance.AddComponent<AgentVisible>();
                    visible.Initialize(item.Id, item.Category, item.AssetUri, (item as SceneAgent)?.Behavior);
                    // Older saves omit the model; their gen:// meshes came from TRELLIS 1 image mode.
                    visible.GenerationModel = SceneObjectGeneration.GenPrompt(item.AssetUri) == null ? item.GenerationModel : item.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel;
                    visible.GenerationKey = item.GenerationKey;
                    visible.SourceAssetUri = item.SourceAssetUri;
                    visible.GroupId = item.GroupId;
                    var libraryAsset = GeneratedAssetLibrary.Shared.Find(item.AssetUri);
                    if (libraryAsset != null)
                    {
                        visible.GenerationModel = item.GenerationModel ?? libraryAsset.GenerationModel;
                        visible.GenerationKey = item.GenerationKey ?? libraryAsset.GenerationKey;
                        visible.SourceAssetUri = item.SourceAssetUri ?? libraryAsset.ParentAssetUri;
                        foreach (var property in libraryAsset.Properties)
                        {
                            visible.EnsureEditable(property.Key);
                            visible.TrySetProperty(property.Key, property.Value);
                        }
                    }
                    if (SceneObjectGeneration.GenPrompt(item.AssetUri) != null || libraryAsset != null) visible.EnsureEditable("color");
                    instance.SetActive(true);
                    staged.Remove(item.Id);
                    foreach (var property in item.Properties)
                    {
                        visible.EnsureEditable(property.Key);
                        visible.TrySetProperty(property.Key, property.Value);
                    }
                    foreach (var property in visible.EditableProperties)
                        if (property.key == "color" && ColorUtility.TryParseHtmlString(property.value, out Color color))
                            transitions.SetBaseColor(instance, color);
                    restored.Add(instance);
                }
                Physics.SyncTransforms();
                // One wave: a saved village has hundreds of objects, and sequential
                // fades made reopening it take minutes.
                var head = Head;
                yield return transitions.RevealGroup(restored, head != null ? head.position : Vector3.zero,
                    Mathf.Clamp(restored.Count * 0.03f, 0.3f, 1.5f));
                yield return skyboxController.ApplySkybox(graph.Skybox.Prompt, skyboxUrl);
                yield return lightingController.ApplyLighting(graph.Lighting.TimeOfDay, graph.Lighting.Intensity);
                completed(null);
            }
            finally
            {
                foreach (var instance in staged.Values) if (instance != null) Destroy(instance);
                _activeBatches--;
            }
        }

        private IEnumerator ExecuteRemove(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out RemoveParams p) || string.IsNullOrEmpty(p.Id) == string.IsNullOrEmpty(p.GroupId) ||
                (p.Category != null && string.IsNullOrEmpty(p.GroupId)))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (!string.IsNullOrEmpty(p.GroupId))
            {
                yield return RemoveGroup(op, p, results);
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var visible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }
            // Unregister before the dissolve, not after it: the id is free the moment
            // remove is decided, so a deferred operation still holding this object
            // sees that it no longer owns the id and abandons its swap.
            SceneObjectRegistry.Unregister(visible);
            yield return transitions.DissolveAndDestroy(visible.gameObject);
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- move ----

        private IEnumerator ExecuteMove(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out MoveParams p) || string.IsNullOrEmpty(p.Id) || !IsValidDestination(p.Position, p.Destination))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var visible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }

            Vector3 requested;
            if (p.Destination == "point")
            {
                PointRequest point = null;
                yield return AwaitPoint(PointPurpose.Move, p.Id, request => point = request);
                if (point.Error != null)
                {
                    results.Add(OperationResult.Fail(op.OpId, point.Error));
                    yield break;
                }
                requested = point.Position;
                // The scene may have changed while the user was aiming.
                if (!SceneObjectRegistry.TryGet(p.Id, out visible))
                {
                    results.Add(OperationResult.Fail(op.OpId, "Selected object was removed."));
                    yield break;
                }
            }
            else requested = AboveLandscape(ProtocolVector.ToVector3(p.Position));
            Vector3 snapped = PlacementValidator.SnapToGround(requested, visible.gameObject);
            yield return transitions.TweenTransform(visible.transform, snapped, null, null);
            Physics.SyncTransforms();
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- teleport ----

        private IEnumerator ExecuteTeleport(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out TeleportParams p) || !IsValidDestination(p.Position, p.Destination))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (p.Destination == "point")
            {
                // The input layer moves the user when the hold completes and keeps aiming after a spot under water.
                PointRequest point = null;
                yield return AwaitPoint(PointPurpose.Teleport, null, request => point = request);
                results.Add(point.Error == null ? OperationResult.Ok(op.OpId) : OperationResult.Fail(op.OpId, point.Error));
                yield break;
            }
            if (TeleportUser == null) results.Add(OperationResult.Fail(op.OpId, "Teleport is unavailable in this scene."));
            else if (!TeleportUser(ProtocolVector.ToVector3(p.Position))) results.Add(OperationResult.Fail(op.OpId, "That spot is under water or outside the world. Choose dry ground."));
            else results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- rotate ----

        private IEnumerator ExecuteRotate(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out RotateParams p) || string.IsNullOrEmpty(p.Id))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var visible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }
            yield return transitions.TweenTransform(visible.transform, null, p.RotationY, null);
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- scale ----

        private IEnumerator ExecuteScale(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out ScaleParams p) || string.IsNullOrEmpty(p.Id))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (p.Scale <= 0f)
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid scale"));
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var visible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }
            // Scale around the base, so centered GLB pivots do not sink or float.
            Vector3 position = visible.transform.position;
            position.y += (position.y - visible.GetWorldBounds().min.y) * (p.Scale / visible.transform.localScale.y - 1f);
            yield return transitions.TweenTransform(visible.transform, position, null, p.Scale);
            Physics.SyncTransforms();
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- replace ----

        private IEnumerator ExecuteReplace(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out ReplaceParams p) || string.IsNullOrEmpty(p.Id) ||
                string.IsNullOrEmpty(p.Category))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var oldVisible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }
            string genPrompt = SceneObjectGeneration.GenPrompt(p.AssetUri);
            if (genPrompt != null)
            {
                yield return _generation.Replace(oldVisible, p.Id, p.Category, genPrompt, op.OpId, results);
                yield break;
            }

            GameObject instance = null;
            CatalogAssetManifest entry = null;
            string loadError = null;
            yield return _assets.ResolveAndLoad(p.AssetUri, p.Category, p.Height, p.Id,
                (loaded, resolved, error) => { instance = loaded; entry = resolved; loadError = error; });
            if (instance == null)
            {
                results.Add(OperationResult.Fail(op.OpId, loadError + " Original kept."));
                yield break;
            }
            if (oldVisible == null || !SceneObjectRegistry.TryGet(p.Id, out var ownerAfterLoad) || ownerAfterLoad != oldVisible)
            {
                Destroy(instance);
                results.Add(OperationResult.Fail(op.OpId, "The original was removed while loading the replacement."));
                yield break;
            }
            SceneMeshSetup.PrepareMesh(instance, oldVisible, sceneRoot);
            var newVisible = instance.GetComponent<AgentVisible>() ?? instance.AddComponent<AgentVisible>();
            newVisible.Initialize(p.Id, p.Category, entry.AssetUri, oldVisible.Behavior);
            var libraryEntry = GeneratedAssetLibrary.Shared.Find(entry.AssetUri);
            if (libraryEntry != null)
            {
                newVisible.GenerationModel = libraryEntry.GenerationModel;
                newVisible.GenerationKey = libraryEntry.GenerationKey;
                newVisible.SourceAssetUri = libraryEntry.ParentAssetUri;
                newVisible.EnsureEditable("color");
                foreach (var property in libraryEntry.Properties)
                {
                    newVisible.EnsureEditable(property.Key);
                    newVisible.TrySetProperty(property.Key, property.Value);
                }
            }
            SceneObjectRegistry.Unregister(oldVisible);
            instance.SetActive(true);
            if (libraryEntry != null)
                foreach (var property in libraryEntry.Properties)
                    if (property.Key == "color" && ColorUtility.TryParseHtmlString(property.Value, out Color color))
                        yield return transitions.LerpBaseColor(instance, color);
            yield return transitions.CrossFadeReplace(oldVisible.gameObject, instance);
            results.Add(OperationResult.Ok(op.OpId));
        }

        private IEnumerator ExecuteCancelGeneration(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out CancelGenerationParams request) || string.IsNullOrWhiteSpace(request.Id))
            {
                results.Add(OperationResult.Fail(op.OpId, "Cancellation needs the active generation's object ID."));
                yield break;
            }
            yield return _generation.Cancel(request.Id, op.OpId, results);
        }

        // ---- set_property ----

        private IEnumerator ExecuteSetProperty(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out SetPropertyParams p) || string.IsNullOrEmpty(p.Id) ||
                string.IsNullOrEmpty(p.Key) || p.Value == null)
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (!SceneObjectRegistry.TryGet(p.Id, out var visible))
            {
                results.Add(OperationResult.Fail(op.OpId, $"unknown id '{p.Id}'"));
                yield break;
            }
            if (!visible.HasProperty(p.Key))
            {
                results.Add(OperationResult.Fail(op.OpId, $"property not editable: {p.Key}"));
                yield break;
            }

            visible.TrySetProperty(p.Key, p.Value);
            // The color key gets a visual short lerp; other keys are stored only.
            if (p.Key == "color" && ColorUtility.TryParseHtmlString(p.Value, out Color color))
            {
                yield return transitions.LerpBaseColor(visible.gameObject, color);
            }
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- set_skybox ----

        private IEnumerator ExecuteSetSkybox(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out SetSkyboxParams p) || string.IsNullOrEmpty(p.Prompt))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            yield return skyboxController.ApplySkybox(p.Prompt, p.Url);
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- set_lighting ----

        private IEnumerator ExecuteSetLighting(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out SetLightingParams p) ||
                (p.TimeOfDay == null && !p.Intensity.HasValue))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            if (p.TimeOfDay != null && !LightingController.IsValidTimeOfDay(p.TimeOfDay))
            {
                results.Add(OperationResult.Fail(op.OpId, $"invalid time_of_day '{p.TimeOfDay}'"));
                yield break;
            }
            yield return lightingController.ApplyLighting(p.TimeOfDay, p.Intensity);
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- set_environment ----

        private IEnumerator ExecuteSetEnvironment(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out SetEnvironmentParams p) ||
                (p.Ground == null && p.Terrain == null && p.Water == null && p.Fog == null && p.Weather == null))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            string invalid = !EnvironmentController.IsValid(p.Ground, EnvironmentController.Grounds) ? $"invalid ground '{p.Ground}'" :
                !EnvironmentController.IsValid(p.Terrain, EnvironmentController.Terrains) ? $"invalid terrain '{p.Terrain}'" :
                !EnvironmentController.IsValid(p.Water, EnvironmentController.Waters) ? $"invalid water '{p.Water}'" :
                !EnvironmentController.IsValid(p.Fog, EnvironmentController.Fogs) ? $"invalid fog '{p.Fog}'" :
                !EnvironmentController.IsValid(p.Weather, AtmosphereController.Weathers) ? $"invalid weather '{p.Weather}'" : null;
            if (invalid != null)
            {
                results.Add(OperationResult.Fail(op.OpId, invalid));
                yield break;
            }
            var current = _environment.Current;
            bool generated = EnvironmentController.IsGenerated(current);
            // Weather or fog alone keeps the original ground; shaping it needs a generated one.
            string ground = p.Ground ?? (generated ? current.Ground : p.Terrain != null || p.Water != null ? "grass" : "original");
            var target = new EnvironmentSettings
            {
                Ground = ground,
                Terrain = p.Terrain ?? current?.Terrain ?? "flat",
                Water = p.Water ?? current?.Water ?? "none",
                Fog = p.Fog ?? current?.Fog ?? "none",
                Weather = p.Weather ?? current?.Weather ?? "clear",
                WaterYaw = current?.WaterYaw ?? 0f,
                Seed = current?.Seed ?? 0
            };
            if (!generated || target.Terrain != current.Terrain) target.Seed = UnityEngine.Random.Range(1, 1000000);
            // "The sea in front of me": new water opens where the user faces now.
            if (target.Water != "none" && (current == null || current.Water != target.Water)) target.WaterYaw = HeadYaw();

            // Objects keep their height above the ground while it reshapes.
            var riders = new List<(Transform transform, Vector3 from, Vector3 to)>();
            foreach (var visible in SceneObjectRegistry.All)
            {
                Vector3 position = visible.transform.position;
                float before = generated ? EnvironmentController.SurfaceHeight(current, position.x, position.z)
                    : Ground.TryHeight(position.x, position.z, out float hit) ? hit : 0f;
                float after = EnvironmentController.IsGenerated(target) ? EnvironmentController.SurfaceHeight(target, position.x, position.z) : before;
                float lifted = after + (position.y - before);
                riders.Add((visible.transform, position, new Vector3(position.x, lifted, position.z)));
            }
            var morph = StartCoroutine(_environment.Apply(target, false));
            for (float t = 0f; t < 1f; t += Time.deltaTime / Mathf.Max(0.01f, _environment.MorphSeconds))
            {
                float s = Mathf.SmoothStep(0f, 1f, t);
                foreach (var rider in riders) if (rider.transform != null) rider.transform.position = Vector3.Lerp(rider.from, rider.to, s);
                yield return null;
            }
            foreach (var rider in riders) if (rider.transform != null) rider.transform.position = rider.to;
            yield return morph;
            if (target.Weather != (current?.Weather ?? "clear"))
            {
                // Weather is drawn by the procedural sky, so a chosen sky image gives way to it.
                if (EnvironmentState.SkyboxPrompt != null) yield return skyboxController.ApplySkybox(null, null);
                yield return lightingController.ApplyLighting(null, null);
            }
            results.Add(OperationResult.Ok(op.OpId));
        }

        // ---- populate ----

        private IEnumerator ExecutePopulate(Operation op, List<OperationResult> results)
        {
            if (!TryParseParams(op, out PopulateParams p) || string.IsNullOrEmpty(p.GroupId) || p.Items == null ||
                p.Items.Count == 0 || p.Items.Count > 8 || p.Center == null || p.Center.Length != 3 ||
                Array.Exists(p.Center, v => !float.IsFinite(v)) || p.Radius.HasValue == (p.Size != null) ||
                (p.Radius.HasValue && (p.Radius < 0.5f || p.Radius > 60f)) ||
                (p.Size != null && (p.Size.Length != 2 || Array.Exists(p.Size, v => !(v >= 1f && v <= 120f)))) ||
                p.Items.Exists(item => item == null || string.IsNullOrEmpty(item.Category) || item.Count < 1 || item.Count > 60 ||
                    (item.Height.HasValue && !(item.Height >= 0.05f && item.Height <= 40f))) ||
                (p.Arrangement != null && Array.IndexOf(PopulateLayout.Arrangements, p.Arrangement) < 0) ||
                (p.Facing != null && Array.IndexOf(PopulateLayout.Facings, p.Facing) < 0))
            {
                results.Add(OperationResult.Fail(op.OpId, "invalid params"));
                yield break;
            }
            int requested = p.Items.Sum(item => item.Count);
            if (requested > 120)
            {
                results.Add(OperationResult.Fail(op.OpId, "populate places at most 120 objects per operation"));
                yield break;
            }
            if (SceneObjectRegistry.Count + requested > MaxSceneObjects)
            {
                results.Add(OperationResult.Fail(op.OpId,
                    $"The scene holds {SceneObjectRegistry.Count} objects; at most {MaxSceneObjects} keep the headset smooth. Use fewer objects or remove a group first."));
                yield break;
            }

            var variants = new List<List<CatalogAssetManifest>>();
            var radii = new List<float>();
            var notes = new List<string>();
            foreach (var item in p.Items)
            {
                var entries = new List<CatalogAssetManifest>();
                if (SceneAssetLoader.IsOnlineUri(item.AssetUri))
                {
                    CatalogAssetManifest online = null;
                    string failure = null;
                    yield return _assets.ResolveOnline(item.AssetUri, item.Category, item.Height, (entry, error) => { online = entry; failure = error; });
                    if (online != null) entries.Add(online);
                    else if (failure != null) notes.Add(failure);
                }
                else if (item.AssetUri != null)
                {
                    var entry = AssetCatalog.Resolve(null, item.AssetUri);
                    if (entry != null) entries.Add(entry);
                }
                else entries = AssetCatalog.ResolveVariants(item.Category);
                if (entries.Count == 0) notes.Add($"No library asset for {item.AssetUri ?? item.Category}.");
                variants.Add(entries);
                radii.Add(entries.Count == 0 ? -1f : entries.Max(e => (e.Size?[0] ?? 1.5f) * 0.5f));
            }

            var occupied = new List<PopulateLayout.Footprint>();
            foreach (var visible in SceneObjectRegistry.All)
            {
                var bounds = visible.GetWorldBounds();
                occupied.Add(new PopulateLayout.Footprint(new Vector2(bounds.center.x, bounds.center.z), Mathf.Max(bounds.extents.x, bounds.extents.z) * 0.8f));
            }
            int members = SceneObjectRegistry.All.Count(v => v.GroupId == p.GroupId);
            int seed = PopulateLayout.StableHash(p.GroupId) ^ (members * 7919);
            var head = Head;
            Vector3 viewer = head != null ? head.position : Vector3.zero;
            var placements = PopulateLayout.Plan(p, radii, occupied, new Vector2(viewer.x, viewer.z),
                _environment.IsUnderwater, seed, EnvironmentController.HalfExtent);

            var random = new System.Random(seed + 1);
            var spawned = new List<GameObject>();
            var templates = new Dictionary<string, GameObject>();
            int number = members;
            foreach (var placement in placements)
            {
                var options = variants[placement.Item];
                var entry = options[random.Next(options.Count)];
                string id;
                do id = $"{p.GroupId}_{++number}"; while (SceneObjectRegistry.Contains(id));
                if (!templates.TryGetValue(entry.AssetUri, out var template))
                {
                    string failure = null;
                    yield return _assets.LoadCatalogAsset(entry.AssetUri, id, (loaded, error) => { template = loaded; failure = error; });
                    templates.Add(entry.AssetUri, template);
                    if (template == null) notes.Add(failure ?? $"Could not load {entry.AssetUri}.");
                }
                if (template == null) continue;
                var instance = _assets.Clone(template);
                instance.name = id;
                instance.transform.rotation = Quaternion.Euler(0f, placement.Yaw, 0f);
                instance.transform.localScale = Vector3.one * placement.Scale;
                instance.transform.position = AboveLandscape(new Vector3(placement.Position.x, 0f, placement.Position.y));
                // Active before measuring: inactive renderers report empty bounds.
                // RevealGroup hides everything again in this same frame.
                instance.SetActive(true);
                if (instance.GetComponentInChildren<Collider>() == null) SceneMeshSetup.AddShapeColliders(instance);
                var visible = instance.GetComponent<AgentVisible>();
                if (visible == null) visible = instance.AddComponent<AgentVisible>();
                visible.Initialize(id, entry.Category, entry.AssetUri, null);
                visible.GroupId = p.GroupId;
                instance.transform.position = PlacementValidator.SnapToGround(instance.transform.position, instance);
                spawned.Add(instance);
            }
            foreach (var template in templates.Values) if (template != null) Destroy(template);
            Physics.SyncTransforms();
            if (spawned.Count == 0)
            {
                results.Add(OperationResult.Fail(op.OpId, notes.Count > 0 ? string.Join(" ", notes) :
                    "No free ground in that area; choose another area, a larger radius or fewer objects."));
                yield break;
            }
            yield return transitions.RevealGroup(spawned, viewer, Mathf.Clamp(spawned.Count * 0.03f, 0.3f, 1.5f));
            string summary = $"Placed {spawned.Count} of {requested} objects in {p.GroupId}.";
            if (spawned.Count < requested && notes.Count == 0)
                summary += " The rest found no free ground (crowded, water or the user's standing area).";
            results.Add(OperationResult.Ok(op.OpId, string.Join(" ", notes.Prepend(summary))));
        }

        private IEnumerator RemoveGroup(Operation op, RemoveParams p, List<OperationResult> results)
        {
            var members = SceneObjectRegistry.All.Where(v => v.GroupId == p.GroupId && (p.Category == null ||
                v.Category == p.Category || (v.Category != null && v.Category.StartsWith(p.Category + ".", StringComparison.Ordinal)))).ToList();
            if (members.Count == 0)
            {
                bool known = SceneObjectRegistry.All.Any(v => v.GroupId == p.GroupId);
                results.Add(OperationResult.Fail(op.OpId, known ? $"no {p.Category} in group '{p.GroupId}'" : $"unknown group '{p.GroupId}'"));
                yield break;
            }
            var dissolves = new List<Coroutine>();
            foreach (var visible in members)
            {
                SceneObjectRegistry.Unregister(visible);
                dissolves.Add(StartCoroutine(transitions.DissolveAndDestroy(visible.gameObject)));
            }
            foreach (var dissolve in dissolves) yield return dissolve;
            results.Add(OperationResult.Ok(op.OpId, $"Removed {members.Count} objects."));
        }

        /// <summary>Raises a requested point onto the generated landscape so ground rays start above it.</summary>
        private Vector3 AboveLandscape(Vector3 position)
        {
            var landscape = _environment.Current;
            if (EnvironmentController.IsGenerated(landscape)) position.y = Mathf.Max(position.y, EnvironmentController.SurfaceHeight(landscape, position.x, position.z));
            return position;
        }

        private float HeadYaw()
        {
            var head = Head;
            if (head == null) return 0f;
            Vector3 forward = head.forward;
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        // ---- helpers ----

        private static bool TryParseParams<T>(Operation op, out T parsed) where T : class
        {
            parsed = null;
            if (op.Params == null) return false;
            try
            {
                parsed = op.Params.ToObject<T>();
                return parsed != null;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private bool IsInCentralFov(Vector3 worldPosition)
        {
            var head = Head;
            if (head == null) return false;
            Vector3 toTarget = worldPosition - head.position;
            return Vector3.Angle(head.forward, toTarget) < centralFovDegrees;
        }

        /// <summary>Exactly one of a finite [x, y, z] position or destination "point".</summary>
        private static bool IsValidDestination(float[] position, string destination) => destination == null
            ? position != null && position.Length == 3 && Array.TrueForAll(position, float.IsFinite)
            : destination == "point" && position == null;

        /// <summary>Waits until the input layer confirms or cancels a steadily aimed ground position.</summary>
        private IEnumerator AwaitPoint(PointPurpose purpose, string objectId, Action<PointRequest> finished)
        {
            var request = RequestPoint?.Invoke(purpose, objectId);
            if (request == null)
            {
                request = new PointRequest(purpose, objectId);
                request.Cancel("Pointing input is unavailable. Nothing changed.");
            }
            // The input layer owns the timeout, so this only ends early if the batch stops.
            try { while (!request.Finished) yield return null; }
            finally { request.Cancel("Pointing stopped. Nothing changed."); }
            finished(request);
        }
    }
}
