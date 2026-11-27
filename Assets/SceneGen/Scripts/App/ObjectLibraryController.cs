using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>Local library actions. Only refinement goes through the planner and model services.</summary>
    public sealed class ObjectLibraryController : MonoBehaviour
    {
        public bool IsWorking { get; private set; }
        private string _message = "Saved variants can be placed without an agent or GPU connection.";
        public string Message
        {
            get => GeneratedAssetLibrary.Shared.LoadError ?? _message;
            private set => _message = value;
        }
        public event Action Changed;
        private SceneGenOrchestrator _app;
        private OperationExecutor _executor;
        private SceneSnapshotExporter _exporter;
        private CachedFocusObjectGenerator _generator;
        private ScenePointer Pointer => GetComponent<ScenePointer>();
        public AgentVisible Selected => Pointer?.TargetId != null && SceneObjectRegistry.TryGet(Pointer.TargetId, out var obj) ? obj : null;
        public bool CanAct => !IsWorking && !_app.IsBusy && !_app.IsCapturing && !_app.WorldInputBlocked && !_executor.IsBusy;
        public bool CanSave => CanAct && Selected != null && Selected.GetComponent<Placeholder>() == null &&
            Selected.AssetUri != null && Selected.AssetUri.StartsWith("gen://", StringComparison.Ordinal);
        public bool CanRefine => CanAct && Selected != null && Selected.GetComponent<Placeholder>() == null;

        private void Awake()
        {
            _app = GetComponent<SceneGenOrchestrator>();
            _executor = GetComponent<OperationExecutor>();
            _exporter = GetComponent<SceneSnapshotExporter>();
            _generator = GetComponent<CachedFocusObjectGenerator>();
        }

        public string DefaultName
        {
            get
            {
                string text = Selected?.AssetUri;
                if (text != null && text.StartsWith("gen://", StringComparison.Ordinal)) text = text.Substring(6);
                else text = Selected?.Category?.Replace('.', ' ') ?? "Object variant";
                return text.Length > 72 ? text.Substring(0, 72).Trim() : text;
            }
        }

        public async Task SaveSelected(string name)
        {
            if (!CanSave) { Report("Select a completed generated object to save it in the library."); return; }
            if (string.IsNullOrWhiteSpace(name)) { Report("Enter a name for this variant."); return; }
            var obj = Selected;
            string prompt = obj.AssetUri.Substring(6);
            try
            {
                var library = GeneratedAssetLibrary.Shared;
                byte[] mesh = _generator.CachedMesh(prompt, obj.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel, obj.GenerationKey);
                if (mesh == null) throw new IOException("The generated mesh is missing. Restore its cache before saving this variant.");
                Begin("Saving library variant...");
                byte[] png = await _generator.SourceImage(prompt, obj.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel, obj.GenerationKey)
                    ?? ObjectReferenceImage.Capture(obj.gameObject);
                string model = obj.GenerationModel ?? CachedFocusObjectGenerator.DefaultModel;
                string key = obj.GenerationKey ?? Guid.NewGuid().ToString("N");
                string category = obj.Category, parent = obj.SourceAssetUri;
                var properties = obj.EditableProperties.Where(p => !string.IsNullOrEmpty(p.value)).ToDictionary(p => p.key, p => p.value);
                var bounds = obj.GetWorldBounds();
                float scale = Mathf.Max(.001f, Mathf.Abs(obj.transform.lossyScale.x));
                var size = new[] { Mathf.Max(bounds.size.x, bounds.size.z) / scale, bounds.size.y / scale };
                var saved = await Task.Run(() => library.Save(name.Trim(), category, prompt, model, key, mesh, png, parent, size, properties));
                obj.Initialize(obj.Id, saved.Category, saved.AssetUri, obj.Behavior);
                obj.SourceAssetUri = saved.ParentAssetUri;
                Report("Saved " + saved.Name + ". Place more copies from Library or request it by name.");
                SendCatalog();
            }
            catch (Exception error) { Report("Could not save variant. " + error.Message); }
            finally { End(); }
        }

        public void Place(string assetUri)
        {
            if (!CanAct) { Report("Wait for the current action to finish."); return; }
            var asset = GeneratedAssetLibrary.Shared.Find(assetUri);
            if (asset == null || asset.Removed) { Report("This variant is unavailable in the library."); return; }
            var head = FindFirstObjectByType<OVRCameraRig>()?.centerEyeAnchor;
            if (head == null) head = Camera.main?.transform;
            if (head == null) { Report("The viewing position is unavailable."); return; }
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            Vector3 position = head.position + forward * Mathf.Max(2.5f, (asset.Size?[0] ?? 1) + 1);
            position.y = 0;
            string id = SceneObjectRegistry.AllocateId(asset.Category);
            Begin("Loading " + asset.Name + "...");
            _executor.Execute(new OperationBatchMessage { BatchId = "library_" + Guid.NewGuid().ToString("N"),
                Operations = new List<Operation> { new Operation { OpId = id, Op = OperationNames.Add,
                    Params = JObject.FromObject(new AddParams { Id = id, Category = asset.Category, AssetUri = asset.AssetUri,
                        Position = ProtocolVector.FromVector3(position), Scale = 1 }) } } }, _exporter, result =>
            {
                End();
                var failed = result.Results.FirstOrDefault(r => r.Status != "ok");
                if (failed != null) Report("Could not place variant. " + failed.Error + " Clear space in front of you and try again.");
                else
                {
                    Pointer.SelectObject(id, -1);
                    Report("Placed " + asset.Name + ". Ask to move this copy, or open Object actions to refine it.");
                }
            });
        }

        public bool Delete(string assetUri)
        {
            if (!CanAct) { Report("Wait for the current action to finish."); return false; }
            var library = GeneratedAssetLibrary.Shared;
            var asset = library.Find(assetUri);
            if (asset == null || asset.Removed) { Report("This variant is unavailable in the library."); return false; }
            string message = "Deleted " + asset.Name + " from the library.";
            try
            {
                bool usedInWorld = SceneObjectRegistry.All.Any(obj => obj.AssetUri == assetUri) ||
                    GetComponent<WorldSession>().HasSavedAsset(assetUri);
                string warning = library.Delete(assetUri, keepForWorlds: usedInWorld);
                if (usedInWorld) message += " Its files are kept for worlds that use it.";
                if (warning != null) message += " " + warning;
            }
            catch (Exception error) { Report("Could not delete variant. " + error.Message); return false; }
            Report(message);
            SendCatalog();
            return true;
        }

        public bool Refine(string description)
        {
            if (!CanRefine || string.IsNullOrWhiteSpace(description)) return false;
            if (!_generator.CanEditSourceImage)
            { Report("Choose an image source that supports reference edits in Settings > AI models to refine the selected shape."); return false; }
            return _app.SubmitText("Refine the selected object: " + description, "generate");
        }

        private void SendCatalog()
        {
            var connection = GetComponent<AgentConnection>();
            if (connection.IsConnected) connection.SendSceneSnapshot(_exporter.BuildSnapshot(), AssetCatalog.BuildManifest());
        }
        private void Begin(string message) { IsWorking = true; _app.WorldInputBlocked = true; Report(message); }
        private void End() { if (!IsWorking) return; IsWorking = false; _app.WorldInputBlocked = false; Changed?.Invoke(); }
        private void Report(string message) { Message = message; _app.ReportLocalStatus(message); Changed?.Invoke(); }
    }
}
