// Editor Play, empty disposable world, Live stopped, ImageEditFixture on port 8775.
// unity command run_script --file tests/unity/GenerationFailureSmoke.cs --entry GenerationFailureSmoke.Run --timeout_ms 55000 --timeout 60 --json
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public static class GenerationFailureSmoke
{
    public static async Task<string> Run()
    {
        var generator = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var executor = generator.GetComponent<OperationExecutor>();
        var exporter = generator.GetComponent<SceneSnapshotExporter>();
        var app = generator.GetComponent<SceneGenOrchestrator>();
        var connection = generator.GetComponent<AgentConnection>();
        var menu = generator.GetComponent<WorldMenu>();
        if (SceneObjectRegistry.Count != 0 || executor.IsBusy || generator.GetComponent<LiveVoiceController>().IsActive)
            throw new Exception("Requires an empty, idle world with Live stopped.");

        var oldCache = generator.CachePath;
        string oldServer = connection.ServerUrl;
        string oldStatus = app.StatusText;
        var prefs = new[] { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" }
            .ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        string cache = Path.GetFullPath("Logs/generation-failure-tests/cache-" + Guid.NewGuid().ToString("N"));
        generator.CachePath = cache;
        connection.ServerUrl = "ws://127.0.0.1:8775/ws";
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        int port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();
        try
        {
            generator.SetModel("trellis1_image");
            generator.SetServiceUrl("http://127.0.0.1:" + port);
            menu.SetOpen(true);
            menu.ShowPage("Create");
            connection.Reconnect();
            await Until(() => connection.IsConnected);
            const string prompt = "fixture unreachable GPU";
            Check(app.SubmitText(prompt), "Generation request was submitted");
            await Until(() => generator.ActiveGeneration?.ObjectId == "failure_gem" && !executor.IsBusy);
            Check(generator.LastError.Contains("Checking GPU service") && generator.LastError.Contains(generator.ImageSourceLabel) &&
                generator.LastError.Contains("cannot reach the GPU service") && generator.LastError.Contains(":" + port) &&
                generator.LastError.Contains("start the selected GPU service"), "Refused SANA GPU connection names stage, destination and recovery");
            Check(!SceneObjectRegistry.Contains("failure_gem") && generator.ActiveGeneration.Finished,
                "Failed generated addition removes the placeholder without substituting an available catalog tree");
            Check(generator.ActiveGeneration.FailureSummary == "GPU service check: service unreachable",
                "Failed preflight identifies the GPU connection");
            var state = exporter.BuildSnapshot().Generation;
            Check(state != null && state.Finished && !state.ObjectPresent && state.ObjectId == "failure_gem" &&
                state.Prompt == prompt && state.Stage.Contains("cannot reach the GPU service"),
                "Snapshot retains the failed request and stage after placeholder removal");
            if (!app.IsBusy) throw new Exception("The fixture did not hold planner completion until generation failed.");
            connection.SendSceneSnapshot(exporter.BuildSnapshot());
            await Until(() => !app.IsBusy);
            Check(app.LastTurnState == AgentStates.Done && app.StatusText.Contains(generator.LastError),
                "A late planner success cannot hide a generation failure");
            app.ReportLocalStatus("Ready for another request");
            await Until(() => GameObject.Find("World menu/Page").GetComponentsInChildren<TMP_Text>()
                .Any(t => t.text.StartsWith("Last generation:") && t.text.Contains(generator.LastError)));
            var recovery = GameObject.Find("World menu/Page/Open connections").GetComponent<Button>();
            recovery.onClick.Invoke();
            Check(GameObject.Find("World menu/Page/Saved only") != null, "Failure links to service recovery");
            menu.ShowPage("Create");

            generator.SetServiceUrl("http://127.0.0.1:8775");
            Check(await Apply(executor, exporter, "add", new { id = "removed_gem", category = "tree.leafy", asset_uri = "gen://removed fixture tree", position = new[] { 0f, 0f, 3f } }) &&
                executor.IsGenerating, "Delayed generation is still running");
            Check(await Apply(executor, exporter, "remove", new { id = "removed_gem" }), "Placeholder removal is accepted during generation");
            await Until(() => !executor.IsBusy);
            Check(!SceneObjectRegistry.Contains("removed_gem"), "A removed placeholder is not resurrected when its mesh arrives");
            Check(await Apply(executor, exporter, "add", new { id = "cancel_gem", category = "tree.leafy",
                asset_uri = "gen://cancel fixture tree", position = new[] { 0f, 0f, 3f } }), "Cancellation fixture started");
            await Until(() => generator.ActiveGeneration?.ObjectId == "cancel_gem" && generator.ActiveGeneration.AwaitingReview);
            Check(await Apply(executor, exporter, "cancel_generation", new { id = "cancel_gem" }), "Cancel accepted during preview");
            await Until(() => !executor.IsBusy);
            Check(!SceneObjectRegistry.Contains("cancel_gem") && generator.ActiveGeneration.Cancelled,
                "Cancel removes the preview without a library fallback");

            foreach (var item in new[]
            {
                new[] { "gpt_trellis1_image", "fail image", "Creating image with OpenAI 2.5 Sunburst", "Fixture image failure" },
                new[] { "gpt_trellis2_image", "fail mesh", "Building mesh with TRELLIS 2", "Fixture mesh failure" }
            })
            {
                var progress = new GenerationProgress("failure_fixture", item[1]);
                var bytes = await generator.GenerateAsync(item[1], item[0], Guid.NewGuid().ToString("N"), progress: progress);
                progress.Complete("Generation failed. " + generator.LastError);
                Check(bytes == null && generator.LastError.Contains(item[2]) && generator.LastError.Contains(item[3]) &&
                    generator.LastError.Contains("HTTP 503") && generator.LastError.Contains("127.0.0.1:8775"),
                    item[2] + " preserves the HTTP diagnosis and destination");
                Check(progress.FailureSummary == (item[1] == "fail image" ? "Image generation failed" : "3D model generation failed"),
                    item[2] + " distinguishes image rejection from mesh failure on the wrist");
            }
            return "GPU recovery, persistent outcome, provider errors, removal and cancellation passed.";
        }
        finally
        {
            generator.CachePath = oldCache;
            if (Directory.Exists(cache)) Directory.Delete(cache, true);
            connection.ServerUrl = oldServer;
            connection.Reconnect();
            foreach (var pref in prefs)
            {
                if (pref.Value == null) PlayerPrefs.DeleteKey(pref.Key);
                else PlayerPrefs.SetString(pref.Key, pref.Value);
            }
            PlayerPrefs.Save();
            app.ReportLocalStatus(oldStatus);
            menu.ShowPage("Create");
        }
    }

    static async Task<bool> Apply(OperationExecutor executor, SceneSnapshotExporter exporter, string op, object parameters)
    {
        var done = new TaskCompletionSource<ExecutionResultMessage>();
        executor.Execute(new OperationBatchMessage { BatchId = "generation_failure", Operations = new List<Operation> {
            new Operation { OpId = "generation_failure_" + op, Op = op, Params = JObject.FromObject(parameters) } } }, exporter, done.SetResult);
        return (await done.Task).Results.All(r => r.Status == "ok");
    }
    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);

    }
    static async Task Until(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(15);
        while (!done())
        {
            if (DateTime.UtcNow > end) throw new Exception("Generation failure did not finish");
            await Task.Delay(25);
        }
    }
}
