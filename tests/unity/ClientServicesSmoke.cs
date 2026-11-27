using System;
using System.Linq;
using System.Threading.Tasks;
using SceneGen.SceneState;
using SceneGen.Transport;
using SceneGen.App;
using SceneGen.Execution;
using UnityEngine;
using UnityEngine.UI;

public static class ClientServicesSmoke
{
    public static async Task<string> Run()
    {
        var generator = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var menu = generator.GetComponent<WorldMenu>();
        var connection = generator.GetComponent<AgentConnection>();
        var voice = generator.GetComponent<LiveVoiceController>();
        var exporter = generator.GetComponent<SceneSnapshotExporter>();
        if (voice.IsActive) throw new Exception("Stop Live before running this fixture.");
        string oldServer = connection.ServerUrl;
        bool hadPreference = PlayerPrefs.HasKey("SceneGen.GeneratorUrl");
        string oldPreference = PlayerPrefs.GetString("SceneGen.GeneratorUrl");
        string oldEnvironment = Environment.GetEnvironmentVariable("SCENEGEN_GENERATOR_URL");
        bool oldOpen = menu.IsOpen;
        Button[] Buttons() => GameObject.Find("World menu/Page").GetComponentsInChildren<Button>();
        void Select(string name) => Buttons().Single(b => b.name == name).onClick.Invoke();
        try
        {
            // Unreachable loopback port: no service or compute is contacted.
            const string custom = "http://127.0.0.1:8799";
            const string retiredRelay = "http://127.0.0.1:8767";
            Environment.SetEnvironmentVariable("SCENEGEN_GENERATOR_URL", retiredRelay);
            PlayerPrefs.SetString("SceneGen.GeneratorUrl", retiredRelay);
            if (generator.ServiceUrl == retiredRelay) throw new Exception("The retired relay is still selected.");
            Environment.SetEnvironmentVariable("SCENEGEN_GENERATOR_URL", custom);
            if (generator.ServiceUrl != custom) throw new Exception("The saved relay was not replaced by the configured URL.");
            menu.SetOpen(true);
            menu.ShowPage("Services");
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                Select("Local GPU");
                if (generator.ServiceUrl != CachedFocusObjectGenerator.LocalServiceUrl) throw new Exception("Local selection did not reach the generation client.");
                if (!Buttons().Any(b => b.name == "Start local GPU") || !Buttons().Any(b => b.name == "Stop local GPU"))
                    throw new Exception("Local lifecycle controls are missing.");
            }
            Select("Saved only");
            if (generator.ServiceUrl.Length != 0) throw new Exception("Saved only did not clear the service URL.");
            if (Buttons().Any(b => b.name == "Start local GPU")) throw new Exception("Saved only shows local lifecycle controls.");
            Select("Custom GPU");
            if (generator.ServiceUrl != custom) throw new Exception("Configured URL is not reachable after Saved only.");
            Canvas.ForceUpdateCanvases();
            var overflow = GameObject.Find("World menu/Page").GetComponentsInChildren<TMPro.TMP_Text>().Where(t => { t.ForceMeshUpdate(); return t.isTextOverflowing; }).Select(t => t.text).ToArray();
            if (overflow.Length > 0) throw new Exception("Services text overflows: " + string.Join("; ", overflow));
            foreach (var (url, status) in new[] {
                ("http://127.0.0.1:8775/startup", "Loading trellis2_image (4 min elapsed)"),
                ("http://127.0.0.1:8775/failed-startup", "Model loading failed"),
                ("http://127.0.0.1:8775", "Ready"),
                ("http://127.0.0.1:1", "Check Services") })
            {
                generator.SetServiceUrl(url);
                generator.CheckService();
                await Until(() =>
                {
                    if (generator.ServiceCheckedAt != null) return true;
                    generator.CheckService();
                    return false;
                });
                var state = exporter.BuildSnapshot().Services;
                if (state?.CheckedAt == null || !state.GpuStatus.Contains(status))
                    throw new Exception("Service snapshot did not report " + status + ": " + state?.GpuStatus);
            }

            connection.ServerUrl = "ws://127.0.0.1:8775/ws";
            menu.SetOpen(false);
            var progress = generator.ActiveGeneration;
            voice.StartVoice();
            await Until(() => voice.Status.StartsWith("Voice stopped after"));
            if (voice.IsActive || voice.IsReady || !menu.IsOpen || generator.ActiveGeneration != progress)
                throw new Exception("Idle voice stop must reopen the menu and preserve generation.");
            return "Service selection, snapshot recovery and the idle voice stop passed.";
        }
        finally
        {
            if (voice.IsActive) voice.StopVoice();
            connection.ServerUrl = oldServer;
            Environment.SetEnvironmentVariable("SCENEGEN_GENERATOR_URL", oldEnvironment);
            if (hadPreference) PlayerPrefs.SetString("SceneGen.GeneratorUrl", oldPreference);
            else PlayerPrefs.DeleteKey("SceneGen.GeneratorUrl");
            PlayerPrefs.Save();
            menu.ShowPage("Services");
            menu.SetOpen(oldOpen);
        }
    }
    static async Task Until(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!ready())
        {
            if (DateTime.UtcNow > deadline) throw new Exception("Service fixture timed out.");
            await Task.Delay(50);
        }
    }
}
