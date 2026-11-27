using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class AtmosphereSmoke
{
    public static async Task<string> Run()
    {
        var e = UnityEngine.Object.FindFirstObjectByType<OperationExecutor>();
        var x = UnityEngine.Object.FindFirstObjectByType<SceneSnapshotExporter>();
        var w = UnityEngine.Object.FindFirstObjectByType<WorldSession>();
        var atmosphere = e.GetComponent<AtmosphereController>();
        var original = GameObject.Find("GrassGround");
        if (SceneObjectRegistry.Count != 0) throw new Exception("Requires an empty world");
        var saves = w.ListWorlds().ToDictionary(p => p, File.ReadAllBytes);

        try
        {
            UnityEngine.Object.FindFirstObjectByType<WorldMenu>().SetOpen(false);
            var sky = atmosphere.SkyMaterial;
            Check(RenderSettings.skybox == sky && EnvironmentState.SkyboxPrompt == null, "A new world shows the procedural sky");

            await Apply(e, x, "set_lighting", new { time_of_day = "night" });
            await Until(() => sky.GetFloat("_StarIntensity") > 0.7f, "night stars");
            await Apply(e, x, "set_environment", new { weather = "rain" });
            await Until(() => atmosphere.Rain != null && atmosphere.Rain.particleCount > 50, "rain particles");
            var landscape = x.BuildSnapshot().Environment;
            Check(landscape.Ground == "original" && landscape.Weather == "rain" && (original == null || original.activeSelf) &&
                RenderSettings.fog, "Rain keeps the original ground and activates fog");

            await Apply(e, x, "set_skybox", new { prompt = "a nebula", url = "file://skybox/nebula_sky" });
            Check(RenderSettings.skybox != sky && EnvironmentState.SkyboxPrompt == "a nebula", "A special sky image replaces the procedural sky");
            await Apply(e, x, "set_environment", new { weather = "overcast" });
            Check(RenderSettings.skybox == sky && EnvironmentState.SkyboxPrompt == null, "Weather brings the procedural sky back");

            var before = x.BuildSnapshot();
            var files = w.ListWorlds();
            w.SaveCopy();
            string path = w.ListWorlds().Except(files).Single();
            w.NewWorld(); await Until(() => !w.IsWorking, "new world");
            // Rain fades out over a few seconds.
            await Until(() => atmosphere.Rain.emission.rateOverTime.constant < 1f, "rain fade-out");
            Check(x.BuildSnapshot().Environment == null, "A new world clears the weather");
            w.LoadWorld(path); await Until(() => !w.IsWorking, "load world");
            var after = x.BuildSnapshot();
            Check(after.Environment != null && after.Environment.Weather == "overcast" && after.Lighting.TimeOfDay == before.Lighting.TimeOfDay &&
                RenderSettings.skybox == sky, "Saved weather and time of day reload with the procedural sky");

            return "Night, rain, sky override and weather restore passed.";
        }
        finally
        {
            w.NewWorld();
            await Until(() => !w.IsWorking, "cleanup world");
            foreach (string path in w.ListWorlds().Except(saves.Keys)) File.Delete(path);
            foreach (var saved in saves) File.WriteAllBytes(saved.Key, saved.Value);
        }
    }

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);

    }

    static async Task<OperationResult> Apply(OperationExecutor e, SceneSnapshotExporter x, string op, object p)
    {
        var result = new TaskCompletionSource<ExecutionResultMessage>();
        e.Execute(new OperationBatchMessage { BatchId = "atmosphere", Operations = new List<Operation> {
            new Operation { OpId = "sky", Op = op, Params = JObject.FromObject(p) }
        } }, x, result.SetResult);
        var outcome = (await result.Task).Results.Single();
        if (outcome.Status != "ok") throw new Exception(op + " failed: " + outcome.Error);
        await Until(() => !e.IsBusy, op);
        return outcome;
    }

    static async Task Until(Func<bool> predicate, string step)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!predicate()) { if (DateTime.UtcNow > end) throw new Exception("Timed out: " + step); await Task.Delay(30); }
    }
}
