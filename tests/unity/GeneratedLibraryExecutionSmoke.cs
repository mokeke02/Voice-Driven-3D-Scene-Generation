// Editor Play, empty idle disposable world. Run is offline; RunRefinement uses ImageEditFixture on 8775.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class GeneratedLibraryExecutionSmoke
{
    public static Task<string> Run() => CheckExecution(false);
    public static Task<string> RunRefinement() => CheckExecution(true);

    static async Task<string> CheckExecution(bool refinement)
    {
        var generator = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var executor = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var exporter = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        var connection = UnityEngine.Object.FindFirstObjectByType<AgentConnection>();
        if (SceneObjectRegistry.Count != 0 || executor.IsBusy)
            throw new Exception("Requires an empty idle world.");

        var oldShared = GeneratedAssetLibrary.Shared;
        var oldCache = generator.CachePath;
        var oldServer = connection.ServerUrl;
        var prefs = new[] { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" }
            .ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        string root = Path.GetFullPath("Temp/library-execution-" + Guid.NewGuid().ToString("N"));
        var library = new GeneratedAssetLibrary(Path.Combine(root, "library"));
        GeneratedAssetLibrary.Shared = library;
        string cache = Path.Combine(root, "cache");
        generator.CachePath = cache;
        generator.SetServiceUrl("");
        generator.SetModel("trellis1_image");
        try
        {
            byte[] smallMesh = File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb");
            var small = library.Save("Original variant", "prop.library_fixture", "small fixture", "trellis1_image",
                Guid.NewGuid().ToString("N"), smallMesh, null, null, new[] { .5f, 1f });
            var wide = library.Save("Tinted variant", "prop.library_fixture", "wide fixture", "trellis1_image",
                Guid.NewGuid().ToString("N"), smallMesh, null, small.AssetUri, new[] { .5f, 1f },
                new Dictionary<string, string> { ["color"] = "#32B05AFF" });
            Check(AssetCatalog.Resolve(wide.Category, wide.AssetUri)?.AssetUri == wide.AssetUri,
                "The catalog resolves a named same-category variant by exact URI");
            await Apply(executor, exporter, "add", new { id = "library_fixture", category = small.Category,
                asset_uri = small.AssetUri, position = new[] { -5f, 0f, 3f }, scale = 1f });
            SceneObjectRegistry.TryGet("library_fixture", out var original);
            Check(original != null && original.AssetUri == small.AssetUri && original.GetComponent<Placeholder>() == null,
                "Exact library add imports offline before reporting success");
            await Apply(executor, exporter, "replace", new { id = original.Id, category = wide.Category, asset_uri = wide.AssetUri });
            SceneObjectRegistry.TryGet("library_fixture", out var replacement);
            Check(replacement != original && replacement.AssetUri == wide.AssetUri && replacement.SourceAssetUri == small.AssetUri &&
                replacement.EditableProperties.Any(p => p.key == "color" && p.value == "#32B05AFF"),
                "Same-category library replacement keeps the exact variant, saved color and lineage");
            await Apply(executor, exporter, "replace", new { id = replacement.Id, category = small.Category, asset_uri = small.AssetUri });
            SceneObjectRegistry.TryGet("library_fixture", out original);
            AgentVisible kept;
            var missing = await Apply(executor, exporter, "replace", new { id = original.Id, category = small.Category, asset_uri = "lib://generated/missing" }, false);
            Check(missing.Results[0].Status == "error" && SceneObjectRegistry.TryGet(original.Id, out kept) && kept == original,
                "Unknown exact URI does not substitute a same-category asset");

            var saved = exporter.BuildSnapshot();
            string meshPath = Path.Combine(library.RootPath, "assets", small.GenerationModel, small.GenerationKey, "mesh.glb");
            File.WriteAllBytes(meshPath, new byte[] { 1, 2, 3 });
            var corruptReplacement = await Apply(executor, exporter, "replace", new { id = original.Id, category = small.Category, asset_uri = small.AssetUri }, false);
            Check(corruptReplacement.Results[0].Status == "error" && SceneObjectRegistry.TryGet(original.Id, out kept) && kept == original,
                "Corrupt exact library replacement retains original and reports load failure");
            string restoreError = await Restore(executor, saved);
            Check(restoreError != null && SceneObjectRegistry.TryGet(original.Id, out kept) && kept == original && SceneObjectRegistry.Count == 1, "Corrupt saved library mesh fails preflight with live scene untouched");
            File.WriteAllBytes(meshPath, smallMesh);
            restoreError = await Restore(executor, saved);
            SceneObjectRegistry.TryGet("library_fixture", out original);
            Check(restoreError == null && original.AssetUri == small.AssetUri,
                "Valid exact library world restores offline");
            var localRefinement = await Apply(executor, exporter, "replace", new { id = original.Id, category = original.Category,
                asset_uri = "gen://refine local fixture" }, false);
            Check(localRefinement.Results[0].Status == "error" &&
                localRefinement.Results[0].Error.Contains("Settings > AI models") &&
                localRefinement.Results[0].Error.Contains("reference edits") &&
                SceneObjectRegistry.TryGet(original.Id, out kept) && kept == original,
                "Local text image sources reject refinement with a useful Settings action");

            if (refinement)
            {
                generator.SetModel("gpt_trellis1_image");
                generator.SetServiceUrl("http://127.0.0.1:8775");
                connection.ServerUrl = "ws://127.0.0.1:8775/ws";
                const string oldTint = "#1294BCFF";
                await Apply(executor, exporter, "set_property", new { id = original.Id, key = "color", value = oldTint });
                ColorUtility.TryParseHtmlString(oldTint, out Color tint);
                string prompt = "captured library refinement " + Guid.NewGuid().ToString("N");
                await Apply(executor, exporter, "replace", new { id = original.Id, category = original.Category, asset_uri = "gen://" + prompt });
                Check(SceneObjectRegistry.TryGet(original.Id, out kept) && kept == original,
                    "Captured-reference refinement keeps original during generation");
                await Until(() => generator.ActiveGeneration.AwaitingReview);
                await Until(() => !executor.IsBusy);
                SceneObjectRegistry.TryGet("library_fixture", out var refined);
                var request = File.ReadAllLines("Logs/image-edit-tests/requests.jsonl").Select(JObject.Parse)
                    .Last(r => r.Value<string>("stage") == "image" && r.Value<string>("prompt") == prompt);
                Check(request.Value<string>("image_sha256")?.Length == 64 && refined != original && refined.SourceAssetUri == small.AssetUri,
                    "Library refinement uses a captured reference and records its immutable parent");
                Check(refined.EditableProperties.Any(p => p.key == "color" && string.IsNullOrEmpty(p.value)) && !HasTint(refined.gameObject, tint),
                    "Generated refinement keeps the new mesh colors instead of reapplying the original local tint");

                await Apply(executor, exporter, "replace", new { id = refined.Id, category = refined.Category,
                    asset_uri = "gen://cancel replacement " + Guid.NewGuid().ToString("N") });
                await Until(() => generator.ActiveGeneration.AwaitingReview);
                var cancelledReplace = await Apply(executor, exporter, "cancel_generation", new { id = refined.Id });
                Check(SceneObjectRegistry.TryGet(refined.Id, out kept) && kept == refined &&
                    cancelledReplace.Scene.Generation.Cancelled, "Cancel replacement retains the same original object");
                var stale = await Apply(executor, exporter, "cancel_generation", new { id = refined.Id }, false);
                Check(stale.Results[0].Status == "error", "Cancel rejects an already finished request");
            }
            return "Exact variant resolution, atomic restore and applicable refinement checks passed.";
        }
        finally
        {
            foreach (var visible in new List<AgentVisible>(SceneObjectRegistry.All))
            { visible.gameObject.SetActive(false); UnityEngine.Object.Destroy(visible.gameObject); }
            GeneratedAssetLibrary.Shared = oldShared;
            generator.CachePath = oldCache;
            connection.ServerUrl = oldServer;
            foreach (var pref in prefs)
            { if (pref.Value == null) PlayerPrefs.DeleteKey(pref.Key); else PlayerPrefs.SetString(pref.Key, pref.Value); }
            PlayerPrefs.Save();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static async Task<string> Restore(OperationExecutor executor, SceneGraph graph)
    {
        var done = new TaskCompletionSource<string>();
        executor.StartCoroutine(executor.RestoreWorld(graph, null, done.SetResult));
        return await done.Task;
    }
    static async Task<ExecutionResultMessage> Apply(OperationExecutor executor, SceneSnapshotExporter exporter, string op, object parameters, bool expectedOk = true)
    {
        var done = new TaskCompletionSource<ExecutionResultMessage>();
        executor.Execute(new OperationBatchMessage { BatchId = "library_fixture", Operations = new List<Operation> {
            new Operation { OpId = "library_fixture_op", Op = op, Params = JObject.FromObject(parameters) } } }, exporter, done.SetResult);
        var result = await done.Task;
        if (expectedOk && result.Results.Any(r => r.Status != "ok")) throw new Exception(JsonConvert.SerializeObject(result.Results));
        return result;
    }
    static void Check(bool passed, string message)
    { if (!passed) throw new Exception(message); }
    static async Task Until(Func<bool> finished)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!finished()) { if (DateTime.UtcNow > deadline) throw new Exception("Library fixture timed out"); await Task.Delay(25); }
    }

    static bool HasTint(GameObject obj, Color tint)
    {
        foreach (var renderer in obj.GetComponentsInChildren<Renderer>())
            foreach (var material in renderer.sharedMaterials)
                foreach (string property in new[] { "_BaseColor", "_Color", "baseColorFactor" })
                    if (material.HasProperty(property) && Vector4.Distance(material.GetColor(property), tint) < .001f) return true;
        return false;
    }
}
