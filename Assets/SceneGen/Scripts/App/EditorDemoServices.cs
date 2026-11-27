#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using SceneGen.Execution;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>Development startup only. Never included in a headset build.</summary>
    public static class EditorDemoServices
    {
        public static string AgentStatus { get; private set; } = "Agent starts automatically in Play.";
        private static bool _startingAgent;
        private static string Root => Directory.GetParent(Application.dataPath).FullName;
        public static string LocalStatus { get; private set; } = "Local GPU: checking...";
        public static string ActionStatus { get; private set; } = "The local GPU starts only when you press Start.";
        public static bool LocalActionRunning { get; private set; }
        private static bool _refreshing;

        public static async void RefreshStatus()
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                using (var process = Launch("service-status", true))
                {
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> error = process.StandardError.ReadToEndAsync();
                    await Task.Run(() => process.WaitForExit());
                    if (process.ExitCode != 0) throw new Exception(await error);
                    var result = Newtonsoft.Json.Linq.JObject.Parse(await output);
                    LocalStatus = result.Value<string>("local");
                }
            }
            catch (Exception) { LocalStatus = "Local GPU: status unavailable"; }
            finally { _refreshing = false; }
        }

        public static async void RunLocal(bool start, string model)
        {
            if (LocalActionRunning) return;
            LocalActionRunning = true;
            ActionStatus = start ? "Starting local GPU..." : "Stopping local GPU...";
            try
            {
                using (var process = Launch((start ? "start-local" : "stop-local") + " --model " + CachedFocusObjectGenerator.MeshModelFor(model), true))
                {
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> error = process.StandardError.ReadToEndAsync();
                    await Task.Run(() => process.WaitForExit());
                    ActionStatus = (process.ExitCode == 0 ? await output : await error).Trim();
                }
            }
            catch (Exception error) { ActionStatus = "Local GPU action failed: " + error.Message; }
            finally { LocalActionRunning = false; RefreshStatus(); }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        public static async void StartAgent()
        {
            if (_startingAgent) return;
            _startingAgent = true;
            AgentStatus = "Starting agent...";
            try
            {
                using (var process = Launch("agent", true))
                {
                    Task<string> output = process.StandardOutput.ReadToEndAsync();
                    Task<string> error = process.StandardError.ReadToEndAsync();
                    await Task.Run(() => process.WaitForExit());
                    AgentStatus = process.ExitCode == 0 ? (await output).Trim() : (await error).Trim();
                    if (process.ExitCode != 0) UnityEngine.Debug.LogError("[Demo services] " + AgentStatus);
                }
            }
            catch (Exception error)
            {
                AgentStatus = "Cannot start Python. Install Python and the agent environment. " + error.Message;
                UnityEngine.Debug.LogError("[Demo services] " + AgentStatus);
            }
            finally { _startingAgent = false; }
        }

        private static Process Launch(string action, bool redirect)
        {
            string python = Path.Combine(Root, "agent", ".venv",
                Application.platform == RuntimePlatform.WindowsEditor ? "Scripts/python.exe" : "bin/python");
            if (!File.Exists(python))
                throw new FileNotFoundException("Run python3 tools/setup_lab.py setup in the project folder first.");
            return Process.Start(new ProcessStartInfo
            {
                FileName = python,
                Arguments = "\"" + Path.Combine(Root, "tools/demo_services.py") + "\" " + action,
                WorkingDirectory = Root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = redirect,
                RedirectStandardError = redirect
            });
        }
    }
}
#endif
