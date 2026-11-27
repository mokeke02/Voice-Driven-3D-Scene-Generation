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

public static class SceneCompositionSmoke
{
    public static async Task<string> Run()
    {
        var e = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var x = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        var w = UnityEngine.Object.FindFirstObjectByType<WorldSession>();
        var environment = e.GetComponent<EnvironmentController>();
        var original = GameObject.Find("GrassGround");
        if (SceneObjectRegistry.Count != 0) throw new Exception("Requires an empty world");
        var saved = w.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);

        var originalLibrary = GeneratedAssetLibrary.Shared;
        var library = new GeneratedAssetLibrary(Path.GetFullPath("Temp/composition-" + Guid.NewGuid().ToString("N")));
        try
        {
            GeneratedAssetLibrary.Shared = library;
            byte[] mesh = File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb");
            foreach (string category in new[] { "tree.pine", "tree.leafy" })
                library.Save(category, category, "Composition fixture", "trellis1_image", Guid.NewGuid().ToString("N"),
                    mesh, null, null, new[] { 1f, 1f });
            UnityEngine.Object.FindFirstObjectByType<WorldMenu>().SetOpen(false);
            await Apply(e, x, "set_environment", new { ground = "sand", terrain = "dunes", water = "sea" });
            var landscape = x.BuildSnapshot().Environment;
            Check(landscape != null && landscape.Ground == "sand" && landscape.Terrain == "dunes" && landscape.Water == "sea",
                "Snapshot reports the beach landscape");
            Check(original == null || !original.activeSelf, "Original ground is hidden behind the generated terrain");
            Check(Ground.TryHeight(0f, 0f, out float standing) && Mathf.Abs(standing) < 0.2f,
                "The user's standing area stays flat");
            Check(environment.IsUnderwater(Mathf.Sin(landscape.WaterYaw * Mathf.Deg2Rad) * 40f, Mathf.Cos(landscape.WaterYaw * Mathf.Deg2Rad) * 40f),
                "The sea opens in the direction the user faced");

            var forest = await Apply(e, x, "populate", new { group_id = "forest_1", items = new[] { new { category = "tree", count = 40 } },
                center = new[] { 0f, 0f, 0f }, radius = 25f });
            var trees = Members("forest_1");
            Check(trees.Count >= 25 && forest.Message != null && forest.Message.Contains("Placed " + trees.Count),
                "Forest populate places most trees in one operation and reports the count (" + trees.Count + ")");
            Check(trees.Select(t => t.AssetUri).Distinct().Count() > 1, "A parent category mixes several variants");
            Check(trees.All(t => !environment.IsUnderwater(t.transform.position.x, t.transform.position.z)), "No tree stands in the sea");
            var head = Camera.main.transform.position;
            Check(trees.All(t => Vector2.Distance(new Vector2(t.transform.position.x, t.transform.position.z), new Vector2(head.x, head.z)) > 1.8f),
                "The user's standing area stays clear");
            Check(trees.All(t => GroundError(t) < 0.05f), "Every tree rests on the dunes");
            Check(Mathf.Abs(trees.Max(t => t.transform.localScale.x) - trees.Min(t => t.transform.localScale.x)) > 0.05f, "Sizes vary within the group");

            var snapshot = x.BuildSnapshot();
            Check(snapshot.Objects.Count(o => o.GroupId == "forest_1") == trees.Count, "Snapshot carries group ids");
            await Apply(e, x, "set_environment", new { terrain = "hills", ground = "meadow", water = "none", fog = "light" });
            Check(Members("forest_1").All(t => GroundError(t) < 0.1f), "Trees ride the ground when the terrain changes");
            Check(RenderSettings.fog, "Light fog is applied");

            var before = x.BuildSnapshot();
            var files = w.ListWorlds();
            w.SaveCopy();
            string path = w.ListWorlds().Except(files).Single();
            w.NewWorld(); await Until(() => !w.IsWorking, "world change 1");
            Check(x.BuildSnapshot().Environment == null && (original == null || original.activeSelf) && !RenderSettings.fog,
                "A new world restores the original ground");
            w.LoadWorld(path); await Until(() => !w.IsWorking, "world change 2");
            var after = x.BuildSnapshot();
            Check(JsonConvert.SerializeObject(before.Environment) == JsonConvert.SerializeObject(after.Environment), "Saved landscape reloads");
            Check(JsonConvert.SerializeObject(Poses(before)) == JsonConvert.SerializeObject(Poses(after)), "Saved group members reload at their poses");
            Check(Members("forest_1").All(t => GroundError(t) < 0.1f), "Reloaded objects rest on the rebuilt terrain");
            w.NewWorld(); await Until(() => !w.IsWorking, "world change 3");
            return "Forest constraints, terrain changes and restore passed.";
        }
        finally
        {
            GeneratedAssetLibrary.Shared = originalLibrary;
            Directory.Delete(library.RootPath, true);
            foreach (string p in w.ListWorlds()) if (!saved.ContainsKey(p)) File.Delete(p);
            foreach (var p in saved) File.WriteAllBytes(p.Key, p.Value);
        }
    }

    static List<AgentVisible> Members(string group) => SceneObjectRegistry.All.Where(v => v.GroupId == group).ToList();

    static object Poses(SceneGraph graph) => graph.Objects.OrderBy(o => o.Id).Select(o => new { o.Id, o.GroupId, o.AssetUri,
        p = o.Position.Select(v => Math.Round(v, 3)), r = Math.Round(o.RotationY, 2), s = Math.Round(o.Scale, 3) }).ToList();

    static float GroundError(AgentVisible v) =>
        Mathf.Abs(v.transform.position.y - PlacementValidator.SnapToGround(v.transform.position, v.gameObject).y);

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);

    }

    static async Task<OperationResult> Apply(OperationExecutor e, SceneSnapshotExporter x, string op, object p, bool expectOk = true)
    {
        var result = new TaskCompletionSource<ExecutionResultMessage>();
        e.Execute(new OperationBatchMessage { BatchId = "composition", Operations = new List<Operation> {
            new Operation { OpId = "compose", Op = op, Params = JObject.FromObject(p) }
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
