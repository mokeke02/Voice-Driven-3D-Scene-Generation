using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.Execution
{
    internal sealed class SceneObjectGeneration
    {
        private const string GenUriPrefix = "gen://";

        private readonly MonoBehaviour _coroutineHost;
        private readonly SceneAssetLoader _assets;
        private readonly TransitionRunner _transitions;
        private readonly Transform _sceneRoot;
        private readonly GameObject _placeholderPrefab;
        private readonly Action<string> _reportStatus;
        private IFocusObjectGenerator _generator;
        private int _activeGenerations;

        internal bool IsGenerating => _activeGenerations > 0;

        internal SceneObjectGeneration(MonoBehaviour coroutineHost, IFocusObjectGenerator generator,
            SceneAssetLoader assets, TransitionRunner transitions, Transform sceneRoot,
            GameObject placeholderPrefab, Action<string> reportStatus)
        {
            _coroutineHost = coroutineHost;
            _generator = generator;
            _assets = assets;
            _transitions = transitions;
            _sceneRoot = sceneRoot;
            _placeholderPrefab = placeholderPrefab;
            _reportStatus = reportStatus;
        }

        internal IEnumerator Replace(AgentVisible oldVisible, string id, string category, string genPrompt,
            string opId, List<OperationResult> results)
        {
            if (IsGenerating)
            {
                results.Add(OperationResult.Fail(opId, "An object is already being generated. Use Change description in Create to revise its image."));
                yield break;
            }
            string model = CurrentGenerationModel;
            var cached = _generator as CachedFocusObjectGenerator;
            if (cached == null || !cached.CanEditSourceImage)
            {
                results.Add(OperationResult.Fail(opId, "Choose an image source that supports reference edits in Settings > AI models, then retry. Original kept."));
                yield break;
            }
            byte[] source = null;
            string sourceError = null;
            bool currentColor = false;
            foreach (var property in oldVisible.EditableProperties)
                if (property.key == "color" && !string.IsNullOrEmpty(property.value)) currentColor = true;
            string oldPrompt = GenPrompt(oldVisible.AssetUri);
            if (oldPrompt != null && !currentColor)
            {
                Task<byte[]> sourceTask = null;
                try { sourceTask = cached.SourceImage(oldPrompt, oldVisible.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel, oldVisible.GenerationKey); }
                catch (Exception error) { sourceError = error.Message; }
                if (sourceTask != null)
                {
                    while (!sourceTask.IsCompleted) yield return null;
                    if (!sourceTask.IsFaulted && !sourceTask.IsCanceled) source = sourceTask.Result;
                }
            }
            else if (!currentColor && GeneratedAssetLibrary.Shared.Find(oldVisible.AssetUri) != null)
            {
                try { source = GeneratedAssetLibrary.Shared.ReadImage(oldVisible.AssetUri); }
                catch (Exception) { /* Missing source images are replaced with a render of the current object. */ }
            }
            if (source != null && (source.Length < 8 || source[0] != 137 || source[1] != 80 || source[2] != 78 || source[3] != 71)) source = null;
            if (source == null && oldVisible != null)
            {
                try { source = ObjectReferenceImage.Capture(oldVisible.gameObject); }
                catch (Exception error) { sourceError = error.Message; }
            }
            if (source == null)
            {
                results.Add(OperationResult.Fail(opId, "Could not capture a reference image. Original kept. " + sourceError));
                yield break;
            }
            if (oldVisible == null || !SceneObjectRegistry.TryGet(id, out var owner) || owner != oldVisible)
            {
                results.Add(OperationResult.Fail(opId, "The object was removed before generation could start."));
                yield break;
            }
            if (IsGenerating)
            {
                results.Add(OperationResult.Fail(opId, "Wait for the current generation to finish before replacing this object."));
                yield break;
            }
            string key = Guid.NewGuid().ToString("N");
            var progress = new GenerationProgress(oldVisible.Id, genPrompt, isReplacement: true);
            var generation = cached.GenerateAsync(genPrompt, model, key, source, progress: progress);
            _coroutineHost.StartCoroutine(CompleteGeneratedReplacement(oldVisible, category, model, key, generation, progress));
            results.Add(OperationResult.Ok(opId, "Replacement started. The original stays until the new model is ready."));
        }

        internal IEnumerator Cancel(string id, string opId, List<OperationResult> results)
        {
            var progress = (_generator as CachedFocusObjectGenerator)?.ActiveGeneration;
            if (progress == null || progress.Finished || progress.ObjectId != id)
            {
                results.Add(OperationResult.Fail(opId, "No generation is running for that object."));
                yield break;
            }
            if (!progress.CanCancel && !progress.Cancelled)
            {
                results.Add(OperationResult.Fail(opId, "The new model is already being placed."));
                yield break;
            }

            progress.Cancel();
            while (!progress.Finished) yield return null;
            bool originalPresent = progress.IsReplacement && SceneObjectRegistry.Contains(id);
            results.Add(OperationResult.Ok(opId, originalPresent
                ? "Replacement cancelled. Original kept." : "Generation cancelled."));
        }

        private IEnumerator CompleteGeneratedReplacement(AgentVisible original, string category, string model, string key, Task<byte[]> generation, GenerationProgress progress)
        {
            _activeGenerations++;
            _reportStatus("Generating the replacement. The original stays here while you wait.");
            try
            {
                while (generation != null && !generation.IsCompleted)
                {
                    if (original == null || !SceneObjectRegistry.TryGet(original.Id, out var current) || current != original) progress.Cancel();
                    yield return null;
                }
                if (progress.Cancelled) { _reportStatus("Generation cancelled. Original kept."); yield break; }
                if (original == null || !SceneObjectRegistry.TryGet(original.Id, out var owner) || owner != original) { progress.Cancel(); yield break; }
                GameObject mesh = null;
                string importError = null;
                if (generation != null && !generation.IsFaulted && !generation.IsCanceled && generation.Result != null)
                {
                    progress.Stage = "Loading replacement into the scene";
                    yield return _assets.ImportMesh(generation.Result, original.Id, (loaded, error) => { mesh = loaded; importError = error; });
                }
                while (mesh != null && original != null && !progress.Cancelled && _transitions.IsTweening(original.transform))
                    yield return null;
                if (original == null || !SceneObjectRegistry.TryGet(original.Id, out owner) || owner != original) progress.Cancel();
                if (progress.Cancelled)
                {
                    if (mesh != null) UnityEngine.Object.Destroy(mesh);
                    _reportStatus("Generation cancelled. Original kept if it is still in the scene.");
                    yield break;
                }
                if (mesh == null)
                {
                    if (importError != null) progress.FailureSummary = "Loading the replacement into the scene failed";
                    string failure = "Generation failed. Original kept. " + (importError ?? GenerationError);
                    progress.Complete(failure);
                    _reportStatus(failure);
                    yield break;
                }
                if (!progress.BeginSwap()) { UnityEngine.Object.Destroy(mesh); yield break; }
                string sourceAssetUri = original.AssetUri != null && original.AssetUri.StartsWith("lib://", StringComparison.Ordinal)
                    ? original.AssetUri : original.SourceAssetUri;
                original.Initialize(original.Id, category, GenUriPrefix + progress.Prompt, original.Behavior);
                original.GenerationModel = model;
                original.GenerationKey = key;
                original.SourceAssetUri = sourceAssetUri;
                yield return SwapPlaceholder(original, mesh, fitReplacement: true);
                progress.Complete("Replacement ready");
                _reportStatus("Replacement ready: " + progress.Prompt);
            }
            finally
            {
                progress.Complete("Generation stopped. Original kept. " + GenerationError);
                _activeGenerations--;
            }
        }

        // ---- deferred completion for generated additions ----

        /// <summary>
        /// Phase two of a gen:// operation. Runs outside the batch coroutine: the
        /// batch has already reported ok and push-to-talk stays live.
        /// </summary>
        internal IEnumerator CompleteFocusObject(string prompt, Task<byte[]> generation, AgentVisible placeholder)
        {
            _activeGenerations++;
            var progress = placeholder != null ? placeholder.GetComponent<Placeholder>()?.Progress : null;
            try
            {
                byte[] glbBytes = null;
                if (generation != null)
                {
                    while (!generation.IsCompleted) yield return null;
                    glbBytes = generation.IsFaulted || generation.IsCanceled ? null : generation.Result;
                }
                if (progress != null && progress.Cancelled)
                {
                    if (placeholder != null) yield return _transitions.DissolveAndDestroy(placeholder.gameObject);
                    _reportStatus("Generation cancelled.");
                    yield break;
                }

                GameObject mesh = null;
                string importError = null;
                if (glbBytes != null && placeholder != null)
                {
                    if (progress != null) progress.Stage = "Loading object into the scene";
                    yield return _assets.ImportMesh(glbBytes, placeholder.Id, (loaded, error) => { mesh = loaded; importError = error; });
                }

                // Hand off the final transform, even if the mesh arrived partway through a resize.
                while (mesh != null && placeholder != null && progress?.Cancelled != true && _transitions.IsTweening(placeholder.transform))
                    yield return null;

                // A later utterance may have removed or replaced the object meanwhile.
                // Owning the id is the test: replace and remove both hand it over.
                if (placeholder == null ||
                    !SceneObjectRegistry.TryGet(placeholder.Id, out var owner) || owner != placeholder)
                {
                    if (mesh != null) UnityEngine.Object.Destroy(mesh);
                    progress?.Cancel();
                    yield break;
                }
                if (progress != null && progress.Cancelled)
                {
                    if (mesh != null) UnityEngine.Object.Destroy(mesh);
                    yield return _transitions.DissolveAndDestroy(placeholder.gameObject);
                    _reportStatus("Generation cancelled.");
                    yield break;
                }

                if (mesh == null)
                {
                    if (progress != null && importError != null) progress.FailureSummary = "Loading the 3D model into the scene failed";
                    string failure = "Generation failed. " + (importError ?? GenerationError);
                    progress?.Complete(failure);
                    SceneObjectRegistry.Unregister(placeholder);
                    _reportStatus(failure);
                    yield return _transitions.DissolveAndDestroy(placeholder.gameObject);
                    yield break;
                }
                if (progress != null) { prompt = progress.Prompt; placeholder.Initialize(placeholder.Id, placeholder.Category, GenUriPrefix + prompt, placeholder.Behavior); }
                string message = $"Generated: {prompt}";

                if (progress != null && !progress.BeginSwap())
                {
                    UnityEngine.Object.Destroy(mesh);
                    yield return _transitions.DissolveAndDestroy(placeholder.gameObject);
                    _reportStatus("Generation cancelled.");
                    yield break;
                }
                // Destruction of the stand-in during the swap must not cancel its
                // completed request. The executor owns progress until the fade ends.
                var standIn = placeholder.GetComponent<Placeholder>();
                if (standIn != null) standIn.Progress = null;
                yield return SwapPlaceholder(placeholder, mesh);
                progress?.Complete("Ready");
                _reportStatus(message);
            }
            finally
            {
                progress?.Complete("Generation stopped before the object was ready. " + GenerationError);
                _activeGenerations--;
            }
        }

        /// <summary>Hands the placeholder's id, transform and pose to the finished mesh.</summary>
        private IEnumerator SwapPlaceholder(AgentVisible placeholder, GameObject mesh, bool fitReplacement = false)
        {
            string id = placeholder.Id;
            string category = placeholder.Category;
            string assetUri = placeholder.AssetUri;
            string behavior = placeholder.Behavior;

            mesh.name = id;
            SceneMeshSetup.PrepareMesh(mesh, placeholder, _sceneRoot, fitReplacement);

            var newVisible = mesh.GetComponent<AgentVisible>();
            if (newVisible == null) newVisible = mesh.AddComponent<AgentVisible>();

            // Free the id before handing it to the finished mesh.
            SceneObjectRegistry.Unregister(placeholder);
            newVisible.Initialize(id, category, assetUri, behavior);
            newVisible.GenerationModel = placeholder.GenerationModel;
            newVisible.GenerationKey = placeholder.GenerationKey;
            newVisible.SourceAssetUri = placeholder.SourceAssetUri;
            mesh.SetActive(true);
            // Generated meshes always support the local color edit (plan.md D3).
            newVisible.EnsureEditable("color");
            foreach (var property in placeholder.EditableProperties)
            {
                // Refinement's image determines the new color. Addition placeholders can still carry local edits.
                if (property.key == "color" && fitReplacement) continue;
                newVisible.EnsureEditable(property.key);
                newVisible.TrySetProperty(property.key, property.value);
                if (property.key == "color" && ColorUtility.TryParseHtmlString(property.value, out Color color))
                    yield return _transitions.LerpBaseColor(mesh, color);
            }

            yield return _transitions.CrossFadeReplace(placeholder.gameObject, mesh);
        }

        private string GenerationError => (_generator as CachedFocusObjectGenerator)?.LastError ?? "The generated mesh could not be loaded.";

        internal string CurrentGenerationModel => (_generator as CachedFocusObjectGenerator)?.SelectedModel ?? CachedFocusObjectGenerator.DefaultModel;

        internal Task<byte[]> StartGeneration(string prompt, AgentVisible placeholder)
        {
            var progress = new GenerationProgress(placeholder.Id, prompt);
            placeholder.GetComponent<Placeholder>().Progress = progress;
            if (_generator is CachedFocusObjectGenerator cached)
                return cached.GenerateAsync(prompt, placeholder.GenerationModel, placeholder.GenerationKey, progress: progress);
            return _generator?.GenerateAsync(prompt);
        }

        internal GameObject CreatePlaceholder(string id)
        {
            var instance = _placeholderPrefab != null
                ? UnityEngine.Object.Instantiate(_placeholderPrefab, _sceneRoot)
                : Placeholder.CreateDefault(_sceneRoot);
            instance.name = id;
            var placeholder = instance.GetComponent<Placeholder>();
            if (placeholder == null) placeholder = instance.AddComponent<Placeholder>();
            var visible = instance.GetComponent<AgentVisible>();
            if (visible == null) visible = instance.AddComponent<AgentVisible>();
            visible.EnsureEditable("color");
            return instance;
        }

        internal static string GenPrompt(string assetUri)
        {
            return assetUri != null && assetUri.StartsWith(GenUriPrefix)
                ? assetUri.Substring(GenUriPrefix.Length)
                : null;
        }
    }
}
