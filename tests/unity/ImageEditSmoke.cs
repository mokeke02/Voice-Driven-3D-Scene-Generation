// Editor Play, empty Setup world, ImageEditFixture on port 8775.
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

public static class ImageEditSmoke
{
    const string Out = "Logs/image-edit-tests";
    public static async Task<string> Run()
    {
        var g = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var e = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var x = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        var w = UnityEngine.Object.FindFirstObjectByType<WorldSession>();
        var connection = UnityEngine.Object.FindFirstObjectByType<AgentConnection>();
        if (SceneObjectRegistry.Count != 0) throw new Exception("Requires empty world");
        Directory.CreateDirectory(Out);
        var checks = new List<string>();
        var oldCache = g.CachePath; var oldServer = connection.ServerUrl;
        var prefs = new[] { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" }.ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        var saves = w.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);
        g.CachePath = Path.GetFullPath(Out + "/cache-" + Guid.NewGuid().ToString("N"));
        connection.ServerUrl = "ws://127.0.0.1:8775/ws";
        try
        {
            g.SetServiceUrl("http://127.0.0.1:8775");
            g.SetModel("trellis1_image");
            await Apply(e, x, "add", new { id = "image_1", category = "prop.campfire", asset_uri = "gen://low-poly blue teapot", position = new[] { 0f,0f,3f } });
            await Until(() => !e.IsBusy);
            SceneObjectRegistry.TryGet("image_1", out var original);
            if (await g.SourceImage("low-poly blue teapot", original.GenerationModel, original.GenerationKey) == null) throw new Exception("SANA source not saved");
            checks.Add("SANA image response imports a mesh and saves its source PNG");
            File.Delete(Path.Combine(g.CachePath, original.GenerationKey + ".png"));
            g.SetModel("gpt_trellis2_image");
            await Apply(e, x, "replace", new { id = original.Id, category = original.Category, asset_uri = "gen://new handleless teapot" });
            if (!SceneObjectRegistry.TryGet(original.Id, out var pending) || pending != original) throw new Exception("Original removed before new source image completes");
            await Until(() => g.ActiveGeneration.AwaitingReview);
            await Until(() => !e.IsBusy);
            SceneObjectRegistry.TryGet("image_1", out var fresh);
            if (fresh.GenerationModel != "gpt_trellis2_image" || fresh.GetComponent<Placeholder>() != null || await g.SourceImage(fresh.AssetUri.Substring(6), fresh.GenerationModel, fresh.GenerationKey) == null) throw new Exception("Missing-source regeneration failed");
            checks.Add("Legacy object without a source image creates a new source and keeps the original until ready");
            w.NewWorld(); await Until(() => !w.IsWorking);
            if (SceneObjectRegistry.Count != 0) throw new Exception("Test world was not cleared");
            return JsonConvert.SerializeObject(checks);
        }
        finally
        {
            string scratch = g.CachePath;
            g.CachePath = oldCache;
            connection.ServerUrl = oldServer;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            foreach (var p in prefs) { if (p.Value == null) PlayerPrefs.DeleteKey(p.Key); else PlayerPrefs.SetString(p.Key, p.Value); } PlayerPrefs.Save();
            foreach (var file in w.ListWorlds()) if (!saves.ContainsKey(file)) File.Delete(file);
            foreach (var file in saves) File.WriteAllBytes(file.Key, file.Value);
        }
    }
    public static async Task<string> RunProviders()
    {
        var generator = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var connection = UnityEngine.Object.FindFirstObjectByType<AgentConnection>();
        var oldCache = generator.CachePath;
        var oldServer = connection.ServerUrl;
        var prefs = new[] { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" }.ToDictionary(
            p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        string key = Guid.NewGuid().ToString("N");
        string prompt = "provider selection " + key;
        generator.CachePath = Path.GetFullPath(Out + "/cache-" + key);
        try
        {
            connection.ServerUrl = "ws://127.0.0.1:8775/ws";
            connection.Reconnect();
            await Until(() => ProviderCatalog.ImageSources.Any(option => option.Id == "fixture.photo"));
            generator.SetServiceUrl("http://127.0.0.1:8775");
            generator.SetModel("codex_trellis2_image_1024");
            if (generator.ImageSourceLabel != "Unavailable image source")
                throw new Exception("A legacy source removed from the agent is still offered.");
            generator.SetModel("flare_trellis2_image_1024");

            var output = new Dictionary<string, byte[]>();
            foreach (bool supportsEdit in new[] { false, true })
            {
                generator.NextImageSource();
                if (generator.CanEditSourceImage != supportsEdit || generator.SelectedMeshResolution != 1024)
                    throw new Exception("Discovered image choice lost edit capability or the selected TRELLIS resolution.");
                byte[] mesh = await generator.GenerateAsync(prompt, generator.SelectedModel, key);
                if (mesh == null) throw new Exception(generator.LastError);
                output.Add(generator.SelectedModel, mesh);
            }
            var requests = File.ReadAllLines(Out + "/requests.jsonl").Select(JObject.Parse)
                .Where(record => record.Value<string>("prompt") == prompt).ToArray();
            if (!requests.Where(record => record.Value<string>("stage") == "image")
                .Select(record => record.Value<string>("image_model")).SequenceEqual(new[] { "fixture.photo", "fixture-photo" }))
                throw new Exception("Discovered options did not reach the image endpoint as separate models.");
            if (requests.Count(record => record.Value<string>("stage") == "mesh" && record.Value<int?>("resolution") == 1024) != 2)
                throw new Exception("Mesh model and resolution were not independent of the source image choice.");

            using var http = new System.Net.Http.HttpClient();
            (await http.PostAsync("http://127.0.0.1:8775/providers/hide-fixture", null)).EnsureSuccessStatusCode();
            connection.Reconnect();
            await Until(() => ProviderCatalog.ImageSources.All(option => option.Id != "fixture.photo"));
            generator.SetServiceUrl("");
            foreach (var saved in output)
            {
                byte[] restored = await generator.GenerateAsync(prompt, saved.Key, key, cacheOnly: true);
                if (restored == null || !restored.SequenceEqual(saved.Value) || await generator.SourceImage(prompt, saved.Key, key) == null)
                    throw new Exception("A removed provider made its saved mesh or reference image unreadable.");
            }

            return "Discovered two hosted image providers and restored their caches after removal.";
        }
        finally
        {
            using var http = new System.Net.Http.HttpClient();
            try { (await http.PostAsync("http://127.0.0.1:8775/providers/show-fixture", null)).EnsureSuccessStatusCode(); }
            finally
            {
                string scratch = generator.CachePath;
                generator.CachePath = oldCache;
                connection.ServerUrl = oldServer;
                foreach (var pref in prefs)
                    if (pref.Value == null) PlayerPrefs.DeleteKey(pref.Key); else PlayerPrefs.SetString(pref.Key, pref.Value);
                PlayerPrefs.Save();
                connection.Reconnect();
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }
        }
    }

    static async Task Apply(OperationExecutor e, SceneSnapshotExporter x, string op, object p)
    {
        var done = new TaskCompletionSource<ExecutionResultMessage>();
        e.Execute(new OperationBatchMessage { BatchId = "image_test", Operations = new List<Operation> { new Operation { OpId = "image_test_0", Op = op, Params = JObject.FromObject(p) } } }, x, done.SetResult);
        var result = await done.Task;
        if (result.Results.Any(r => r.Status != "ok")) throw new Exception(JsonConvert.SerializeObject(result.Results));
    }
    static async Task Until(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!done()) { if (DateTime.UtcNow > end) throw new Exception("Timed out"); await Task.Delay(25); }
    }
}
