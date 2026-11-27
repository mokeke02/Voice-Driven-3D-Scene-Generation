// Editor Play, empty disposable world, ImageEditFixture on port 8775.
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class GeneratedEditsSmoke
{
    public static async Task<string> Run()
    {
        var g = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var e = g.GetComponent<OperationExecutor>();
        var x = g.GetComponent<SceneSnapshotExporter>();
        var app = g.GetComponent<SceneGenOrchestrator>();
        var connection = g.GetComponent<AgentConnection>();
        var worlds = g.GetComponent<WorldSession>();
        var menu = g.GetComponent<WorldMenu>();
        if (SceneObjectRegistry.Count != 0 || app.IsBusy || e.IsBusy || g.GetComponent<LiveVoiceController>().IsActive)
            throw new Exception("Requires an empty idle world with Live stopped.");
        const string id = "fixture_generated";
        const string fixture = "http://127.0.0.1:8775";
        string prompt = "gated teapot " + Guid.NewGuid().ToString("N");
        string scratch = Path.GetFullPath("Temp/generated-edits-" + Guid.NewGuid().ToString("N"));
        string oldCache = g.CachePath, oldServer = connection.ServerUrl;
        var prefs = new[] { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" }
            .ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        var oldLibrary = GeneratedAssetLibrary.Shared;
        var library = new GeneratedAssetLibrary(Path.Combine(scratch, "library"));
        var saves = worlds.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);
        using var http = new HttpClient();
        try
        {
            GeneratedAssetLibrary.Shared = library;
            library.Save("Catalog fixture", "prop.fixture_catalog", "Catalog object", "trellis1_image",
                Guid.NewGuid().ToString("N"), File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb"),
                null, null, new[] { 1f, 1f });
            g.CachePath = Path.Combine(scratch, "generated");
            g.SetModel("trellis1_image");
            g.SetServiceUrl(fixture);
            connection.ServerUrl = "ws://127.0.0.1:8775/ws";
            connection.Reconnect();
            await Until(() => connection.IsConnected, "fixture connection");
            menu.SetOpen(false);
            if (!app.SubmitText(prompt)) throw new Exception("Could not submit fixture request.");
            await Until(() => app.PendingGeneration != null && !app.IsBusy, "generation offer");
            if (e.IsGenerating || SceneObjectRegistry.Count != 1 || !SceneObjectRegistry.Contains("fixture_library") ||
                !app.ApproveGeneration())
                throw new Exception("Generation must wait for approval.");

            await Until(() => SceneObjectRegistry.TryGet(id, out var v) && v.GetComponent<Placeholder>() != null, "placeholder");
            SceneObjectRegistry.TryGet(id, out var preview);
            var renderer = preview.GetComponentInChildren<Renderer>();
            await Until(() => !app.IsBusy && renderer.sharedMaterial.mainTexture != null &&
                g.ActiveGeneration.AwaitingReview, "source preview");
            if (!Mathf.Approximately(renderer.sharedMaterial.color.a, .5f))
                throw new Exception("The source preview should remain half transparent.");
            var firstImage = g.ActiveGeneration.Image;
            await WaitForMesh(prompt);
            string revised = prompt + " with an orange handle";
            app.RequestImageChange();
            if (!app.SubmitText(revised)) throw new Exception("Image revision was rejected.");
            await WaitForMesh(revised);
            var revisedImage = g.ActiveGeneration.Image;
            if (revisedImage.SequenceEqual(firstImage)) throw new Exception("Revision did not produce a new source image.");
            await ReleaseMesh(prompt);
            var files = worlds.ListWorlds();
            worlds.SaveCopy();
            if (!worlds.Message.StartsWith("Wait for") || !worlds.ListWorlds().SequenceEqual(files))
                throw new Exception("Saving must wait for generation to finish.");

            await Edit(e, x, "set_property", new { id, key = "color", value = "#ff0000" });
            var scaling = Edit(e, x, "scale", new { id, scale = 2.5f });
            var transitions = g.GetComponent<TransitionRunner>();
            await Until(() => transitions.IsTweening(preview.transform), "scale transition");
            await ReleaseMesh(revised);
            await Until(() => g.ActiveGeneration.RequestFinished || scaling.IsCompleted, "mesh response");
            if (!g.ActiveGeneration.RequestFinished || scaling.IsCompleted)
                throw new Exception("Mesh did not arrive while scaling the preview.");
            await scaling;
            await Until(() => !e.IsBusy && !app.IsBusy, "GLB import");
            SceneObjectRegistry.TryGet(id, out var finished);
            if (finished == null || finished.AssetUri != "gen://" + revised || finished.GetComponent<Placeholder>() != null ||
                !finished.GetComponentsInChildren<MeshFilter>().Any(m => m.sharedMesh != null))
                throw new Exception("GLB did not replace the preview.");
            var color = finished.GetComponentInChildren<Renderer>().material.GetColor("baseColorFactor");
            if (color.r < .99f || color.g > .01f || color.b > .01f ||
                Vector3.Distance(finished.transform.localScale, Vector3.one * 2.5f) > .001f ||
                Mathf.Abs(PlacementValidator.SnapToGround(finished.transform.position, finished.gameObject).y - finished.transform.position.y) > .001f)
                throw new Exception("The imported mesh lost its color, scale or ground contact.");
            if (SceneObjectRegistry.Count != 2 || !SceneObjectRegistry.Contains("fixture_library") ||
                app.LastTurnState != AgentStates.Done || !app.StatusText.StartsWith("Generated:"))
                throw new Exception("The final outcome did not reach the app.");

            worlds.SaveCopy();
            string path = worlds.ListWorlds().Except(files).Single();
            worlds.NewWorld();
            await Until(() => !worlds.IsWorking, "new world");
            g.SetServiceUrl("");
            worlds.LoadWorld(path);
            await Until(() => !worlds.IsWorking, "offline world load");
            var restored = x.BuildSnapshot().Objects.Single(o => o.Id == id);
            if (restored.GenerationKey != finished.GenerationKey || restored.Properties["color"] != "#ff0000" ||
                !(await g.SourceImage(revised, restored.GenerationModel, restored.GenerationKey) ?? Array.Empty<byte>()).SequenceEqual(revisedImage))
                throw new Exception("Offline restore lost the generated asset or its edit.");
            worlds.NewWorld();
            await Until(() => !worlds.IsWorking, "cleanup");
            return "Offer, preview, concurrent scale, GLB material and offline restore passed.";
        }
        finally
        {
            try
            {
                g.ActiveGeneration?.Cancel();
                await Until(() => !e.IsBusy && !worlds.IsWorking, "generation cleanup");
            }
            finally
            {
                GeneratedAssetLibrary.Shared = oldLibrary;
                g.CachePath = oldCache;
                connection.ServerUrl = oldServer;
                connection.Reconnect();
                foreach (var pref in prefs)
                    if (pref.Value == null) PlayerPrefs.DeleteKey(pref.Key); else PlayerPrefs.SetString(pref.Key, pref.Value);
                PlayerPrefs.Save();
                foreach (string path in worlds.ListWorlds().Except(saves.Keys)) File.Delete(path);
                foreach (var file in saves) File.WriteAllBytes(file.Key, file.Value);
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }
        }

        async Task WaitForMesh(string description)
        {
            var deadline = DateTime.UtcNow.AddSeconds(12);
            string url = fixture + "/mesh/waiting?prompt=" + Uri.EscapeDataString(description);
            while (await http.GetStringAsync(url) != "true")
            {
                if (DateTime.UtcNow > deadline) throw new Exception("Fixture did not receive the mesh request.");
                await Task.Delay(50);
            }
        }

        async Task ReleaseMesh(string description)
        {
            using var response = await http.PostAsync(fixture + "/mesh/release?prompt=" + Uri.EscapeDataString(description), null);
            response.EnsureSuccessStatusCode();
        }
    }

    static async Task Edit(OperationExecutor e, SceneSnapshotExporter x, string op, object args)
    {
        var done = new TaskCompletionSource<ExecutionResultMessage>();
        e.Execute(new OperationBatchMessage { BatchId = op, Operations = {
            new Operation { OpId = op, Op = op, Params = JObject.FromObject(args) }
        } }, x, done.SetResult);
        var result = (await done.Task).Results.Single();
        if (result.Status != "ok") throw new Exception(op + ": " + result.Error);
    }

    static async Task Until(Func<bool> ready, string step)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        while (!ready())
        {
            if (DateTime.UtcNow > end) throw new Exception("Timed out waiting for " + step);
            await Task.Delay(15);
        }
    }
}
