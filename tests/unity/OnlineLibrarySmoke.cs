// Online model tier through the real executor: download via the agent endpoint,
// height normalization, local cache with credits, catalog reuse, replace, missing
// models and save/load. Uses OnlineLibraryFixture on loopback port 8778 and an
// isolated cache. Run in an empty Setup world in Play mode:
// python -m uvicorn OnlineLibraryFixture:app --app-dir tests/unity --host 127.0.0.1 --port 8778
// unity command run_script --file tests/unity/OnlineLibrarySmoke.cs --entry OnlineLibrarySmoke.Run --timeout_ms 115000 --timeout 120
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class OnlineLibrarySmoke
{
    const string Fixture = "http://127.0.0.1:8778";

    public static async Task<string> Run()
    {
        var e = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var x = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        var w = UnityEngine.Object.FindFirstObjectByType<WorldSession>();
        if (SceneObjectRegistry.Count != 0) throw new Exception("Requires an empty world");
        var saved = w.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);
        var connection = e.GetComponent<AgentConnection>();
        var oldServer = connection.ServerUrl;
        var oldCache = OnlineAssetCache.Shared;
        string root = Path.Combine(Path.GetFullPath("Temp"), "online-cache-" + Guid.NewGuid().ToString("N"));

        using (var http = new HttpClient())
        try
        {
            connection.ServerUrl = "ws://127.0.0.1:8778/ws";
            OnlineAssetCache.Shared = new OnlineAssetCache(root);
            UnityEngine.Object.FindFirstObjectByType<WorldMenu>().SetOpen(false);
            async Task<int> Calls() => JObject.Parse(await http.GetStringAsync(Fixture + "/stats")).Value<int>("count");
            int before = await Calls();

            var added = await Apply(e, x, "add", new { id = "telescope_1", category = "prop.telescope",
                asset_uri = "online://polypizza/fixture_scope", height = 1.5f, position = new[] { 0f, 0f, 4f } });
            SceneObjectRegistry.TryGet("telescope_1", out var scope);
            Check(added.Status == "ok" && scope != null && scope.AssetUri == "lib://online/polypizza/fixture_scope",
                "An online model is downloaded and stored as a local library asset");
            var bounds = scope.GetWorldBounds();
            Check(Mathf.Abs(bounds.size.y - 1.5f) < 0.05f, $"Height is normalized to the requested 1.5 m ({bounds.size.y:0.00})");
            Check(Ground.TryHeight(scope.transform.position.x, scope.transform.position.z, out float ground) && Mathf.Abs(bounds.min.y - ground) < 0.05f,
                "The normalized model rests on the ground");
            var cached = OnlineAssetCache.Shared.Find("lib://online/polypizza/fixture_scope");
            Check(cached != null && File.Exists(Path.Combine(root, "polypizza", "fixture_scope", "model.glb")) &&
                File.ReadAllText(Path.Combine(root, "CREDITS.txt")).Contains("Fixture Creator"), "Cache keeps the file and the CC-BY credit");
            var manifest = AssetCatalog.BuildManifest();
            Check(manifest.Assets.Any(a => a.AssetUri == "lib://online/polypizza/fixture_scope" &&
                a.Category == "prop.telescope" && a.Description.Contains("Fixture Creator")),
                "The planner sees the kept model as an exact library asset");

            await Apply(e, x, "add", new { id = "telescope_3", category = "prop.telescope",
                asset_uri = "lib://online/polypizza/fixture_scope", position = new[] { -3f, 0f, 4f } });
            Check(await Calls() == before + 1, "Later uses load from the local copy without downloading again");

            var missing = await Apply(e, x, "add", new { id = "gone_1", category = "prop.telescope",
                asset_uri = "online://polypizza/missing", height = 1f, position = new[] { 0f, 0f, 8f } }, expectOk: false);
            Check(missing.Status == "error" && missing.Error.Contains("no longer exists") && !SceneObjectRegistry.Contains("gone_1"),
                "A removed online model reports the agent's reason");

            Check(manifest.Assets.All(asset => asset.AssetUri.StartsWith("lib://online/") || asset.AssetUri.StartsWith("lib://generated/")),
                "The inventory contains only downloaded and saved models");
            await Apply(e, x, "populate", new { group_id = "rock_layer", center = new[] { 0f, 0f, -12f }, radius = 7f,
                items = new[] { new { category = "rock.boulder", count = 3, asset_uri = "online://polypizza/fixture_rock", height = 1f } } });
            var layer = SceneObjectRegistry.All.Where(item => item.GroupId == "rock_layer").ToArray();
            Check(layer.Length == 3 && layer.All(item => item.AssetUri == "lib://online/polypizza/fixture_rock" &&
                item.GetComponentsInChildren<MeshFilter>().Any(mesh => mesh.sharedMesh != null)),
                "One Poly Pizza download supplies a layer with live mesh instances");
            await Apply(e, x, "add", new { id = "rock_1", category = "rock.boulder",
                asset_uri = "lib://online/polypizza/fixture_rock", position = new[] { 0f, 0f, -5f } });
            await Apply(e, x, "replace", new { id = "rock_1", category = "prop.telescope", asset_uri = "online://polypizza/fixture_scope", height = 1.5f });
            SceneObjectRegistry.TryGet("rock_1", out var replaced);
            Check(replaced != null && replaced.AssetUri == "lib://online/polypizza/fixture_scope", "Replace can swap in an online model");

            var snapshot = JsonConvert.SerializeObject(x.BuildSnapshot().Objects.OrderBy(o => o.Id).Select(o => new { o.Id, o.AssetUri,
                p = o.Position.Select(v => Math.Round(v, 3)) }));
            var files = w.ListWorlds();
            w.SaveCopy();
            string path = w.ListWorlds().Except(files).Single();
            w.NewWorld(); await Until(() => !w.IsWorking, "new world");
            w.LoadWorld(path); await Until(() => !w.IsWorking, "load world");
            var reloaded = JsonConvert.SerializeObject(x.BuildSnapshot().Objects.OrderBy(o => o.Id).Select(o => new { o.Id, o.AssetUri,
                p = o.Position.Select(v => Math.Round(v, 3)) }));
            Check(reloaded == snapshot && await Calls() == before + 3, "Saved worlds reload online models from the local copy");
            w.NewWorld(); await Until(() => !w.IsWorking, "cleanup world");
            return "Online download, local reuse, grounding, credits and world restore passed.";
        }
        finally
        {
            connection.ServerUrl = oldServer;
            OnlineAssetCache.Shared = oldCache;
            try { Directory.Delete(root, true); } catch (IOException) { }
            foreach (string p in w.ListWorlds()) if (!saved.ContainsKey(p)) File.Delete(p);
            foreach (var p in saved) File.WriteAllBytes(p.Key, p.Value);
        }
    }

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);

    }

    static async Task<OperationResult> Apply(OperationExecutor e, SceneSnapshotExporter x, string op, object p, bool expectOk = true)
    {
        var result = new TaskCompletionSource<ExecutionResultMessage>();
        e.Execute(new OperationBatchMessage { BatchId = "online", Operations = new List<Operation> {
            new Operation { OpId = "online_op", Op = op, Params = JObject.FromObject(p) }
        } }, x, result.SetResult);
        var outcome = (await result.Task).Results.Single();
        if (expectOk && outcome.Status != "ok") throw new Exception(op + " failed: " + outcome.Error);
        await Until(() => !e.IsBusy, op);
        return outcome;
    }

    static async Task Until(Func<bool> predicate, string step)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!predicate()) { if (DateTime.UtcNow > end) throw new Exception("Timed out: " + step); await Task.Delay(30); }
    }
}
