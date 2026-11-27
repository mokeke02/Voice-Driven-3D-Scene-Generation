// Run in an empty Setup scene in Play mode:
// unity command run_script --file tests/unity/WorldMenuSmoke.cs --entry WorldMenuSmoke.Run --timeout_ms 55000 --timeout 60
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

public static class WorldMenuSmoke
{
    public static async Task<string> Run()
    {

        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        var worlds = UnityEngine.Object.FindFirstObjectByType<WorldSession>();
        var executor = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var exporter = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        Check(Application.isPlaying && menu != null, "Menu exists in Play mode");
        menu.SetOpen(true);
        Check(SceneObjectRegistry.Count == 0 && worlds.CanChange, "Empty world is ready");
        var originalFiles = worlds.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);
        string invalidPath = Path.Combine(worlds.DirectoryPath, "smoke-invalid-" + Guid.NewGuid().ToString("N") + ".json");
        var oldLibrary = GeneratedAssetLibrary.Shared;
        var library = new GeneratedAssetLibrary(Path.GetFullPath("Temp/menu-" + Guid.NewGuid().ToString("N")));
        try
        {
            GeneratedAssetLibrary.Shared = library;
            var fixture = library.Save("Menu fixture", "tree.pine", "Menu fixture", "trellis1_image", Guid.NewGuid().ToString("N"),
                File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb"), null, null, new[] { 1f, 1f });
            await Apply(executor, exporter, "add", new { id = "smoke_pine_1", category = "tree.pine", asset_uri = fixture.AssetUri,
                position = new[] { 0f, 0f, 5f }, rotation_y = 37f, scale = 0.7f });
            SceneObjectRegistry.TryGet("smoke_pine_1", out var pine);
            pine.EnsureEditable("color");
            await Apply(executor, exporter, "set_property", new { id = pine.Id, key = "color", value = "#3070A0" });
            await Apply(executor, exporter, "set_lighting", new { time_of_day = "dusk", intensity = 0.6f });
            var before = exporter.BuildSnapshot();
            var filesBeforeSave = worlds.ListWorlds();
            worlds.SaveCopy();
            string savedPath = worlds.ListWorlds().Except(filesBeforeSave).Single();


            worlds.NewWorld();
            await Until(() => !worlds.IsWorking);
            Check(SceneObjectRegistry.Count == 0 && File.Exists(Path.Combine(worlds.DirectoryPath, "Previous world.json")),
                "New world is empty and saves a recovery copy");
            worlds.LoadWorld(savedPath);
            await Until(() => !worlds.IsWorking);
            var after = exporter.BuildSnapshot();
            Compare(before, after);

            File.WriteAllText(invalidPath, "{broken");
            worlds.LoadWorld(invalidPath);
            Compare(before, exporter.BuildSnapshot());
            Check(!worlds.IsWorking && worlds.Message.StartsWith("World unchanged."), "Corrupt save leaves the current world intact");


            worlds.NewWorld();
            await Until(() => !worlds.IsWorking);
            menu.ShowPage("Create");
            return "World save, recovery, reopen and corrupt-file handling passed.";
        }
        finally
        {
            GeneratedAssetLibrary.Shared = oldLibrary;
            Directory.Delete(library.RootPath, true);
            // Preserve every pre-test save, including the automatic recovery slot.
            foreach (string path in worlds.ListWorlds())
                if (!originalFiles.ContainsKey(path)) File.Delete(path);
            foreach (var file in originalFiles) File.WriteAllBytes(file.Key, file.Value);
        }
    }

    private static void Compare(SceneGraph expected, SceneGraph actual)
    {
        if (expected.Objects.Count != actual.Objects.Count) throw new Exception("Object count changed during reload");
        foreach (var item in expected.Objects)
        {
            var restored = actual.Objects.Single(o => o.Id == item.Id);
            if (restored.AssetUri != item.AssetUri || restored.Category != item.Category ||
                Vector3.Distance(ProtocolVector.ToVector3(restored.Position), ProtocolVector.ToVector3(item.Position)) > 0.00001f ||
                Mathf.Abs(Mathf.DeltaAngle(restored.RotationY, item.RotationY)) > 0.0001f ||
                Mathf.Abs(restored.Scale - item.Scale) > 0.00001f ||
                !JToken.DeepEquals(JObject.FromObject(restored.Properties), JObject.FromObject(item.Properties)))
                throw new Exception("Object changed during reload: " + JsonConvert.SerializeObject(new { item, restored }));
        }
        if (expected.Lighting.TimeOfDay != actual.Lighting.TimeOfDay ||
            Mathf.Abs(expected.Lighting.Intensity - actual.Lighting.Intensity) > 0.00001f)
            throw new Exception("Lighting changed during reload");
    }

    private static async Task Apply(OperationExecutor executor, SceneSnapshotExporter exporter, string op, object parameters)
    {
        var completion = new TaskCompletionSource<ExecutionResultMessage>();
        executor.Execute(new OperationBatchMessage { BatchId = "smoke", Operations = new List<Operation>
            { new Operation { OpId = "smoke_1", Op = op, Params = JObject.FromObject(parameters) } } }, exporter, completion.SetResult);
        var result = await completion.Task;
        await Until(() => !executor.IsBusy);
        if (result.Results.Any(r => r.Status != "ok")) throw new Exception(JsonConvert.SerializeObject(result.Results));
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(12);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new Exception("World operation timed out");
            await Task.Delay(50);
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);

    }
}
