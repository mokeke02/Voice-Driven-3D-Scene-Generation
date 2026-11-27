using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>Local world files, independent of the agent and its connection.</summary>
    public class WorldSession : MonoBehaviour
    {
        public class SavedWorld
        {
            public int Version = 1;
            public string Name;
            public SceneGraph Scene;
            public string SkyboxUrl;
        }

        public string DirectoryPath => Path.Combine(Application.persistentDataPath, "worlds");
        public string Message { get; private set; } = "Saved on this device. New and Open keep a Previous world copy.";
        public bool IsWorking { get; private set; }
        public bool CanChange => !IsWorking && !_executor.IsBusy && !_orchestrator.IsBusy && !_orchestrator.IsCapturing && !_orchestrator.WorldInputBlocked;
        private OperationExecutor _executor;
        private SceneSnapshotExporter _exporter;
        private SceneGenOrchestrator _orchestrator;
        private SkyboxController _skybox;

        private void Awake()
        {
            _executor = GetComponent<OperationExecutor>();
            _exporter = GetComponent<SceneSnapshotExporter>();
            _orchestrator = GetComponent<SceneGenOrchestrator>();
            _skybox = FindFirstObjectByType<SkyboxController>();
        }

        public string[] ListWorlds()
        {
            try
            {
                return Directory.Exists(DirectoryPath)
                    ? Directory.GetFiles(DirectoryPath, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).ToArray()
                    : Array.Empty<string>();
            }
            catch (IOException e) { Message = "Cannot read saved worlds: " + e.Message; }
            catch (UnauthorizedAccessException e) { Message = "Cannot read saved worlds: " + e.Message; }
            return Array.Empty<string>();
        }

        public bool HasSavedAsset(string assetUri)
        {
            string[] paths;
            try { paths = Directory.GetFiles(DirectoryPath, "*.json"); }
            catch (DirectoryNotFoundException) { return false; }
            foreach (string path in paths)
            {
                try
                {
                    var scene = ReadWorld(path).Scene;
                    if (scene.Objects.Concat<SceneObject>(scene.Agents).Any(item => item.AssetUri == assetUri))
                        return true;
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException || error is ArgumentException)
                {
                    throw new IOException("Could not check saved world " + Path.GetFileNameWithoutExtension(path) + ". " + error.Message, error);
                }
            }
            return false;
        }

        private SavedWorld Capture(string name) => new SavedWorld
        { Name = name, Scene = _exporter.BuildSnapshot(), SkyboxUrl = _skybox.CurrentUrl };

        private void Write(string path, SavedWorld world)
        {
            Directory.CreateDirectory(DirectoryPath);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(world, Formatting.Indented));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public void SaveCopy()
        {
            if (!CanChange) { Message = "Wait for the current changes to finish before saving."; return; }
            string name = "World " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff");
            try
            {
                Write(Path.Combine(DirectoryPath, name + ".json"), Capture(name));
                Message = "Saved " + name + ".";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            { Message = "Could not save: " + e.Message; }
        }

        public void NewWorld() => ChangeWorld(null);
        public void LoadWorld(string path) => ChangeWorld(path);

        private void ChangeWorld(string path)
        {
            if (!CanChange) { Message = "Wait for the current changes to finish before switching worlds."; return; }
            SavedWorld saved;
            try
            {
                saved = path == null ? new SavedWorld { Name = "Empty world", Scene = new SceneGraph() }
                    : ReadWorld(path);
                Write(Path.Combine(DirectoryPath, "Previous world.json"), Capture("Previous world"));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException || e is ArgumentException)
            { Message = "World unchanged. " + e.Message; return; }
            StartCoroutine(Restore(saved));
        }

        private IEnumerator Restore(SavedWorld saved)
        {
            IsWorking = true;
            _orchestrator.WorldInputBlocked = true;
            _orchestrator.ClearGenerationOffer();
            Message = "Opening " + saved.Name + "...";
            try
            {
                string error = null;
                yield return _executor.RestoreWorld(saved.Scene, saved.SkyboxUrl, result => error = result);
                var connection = GetComponent<AgentConnection>();
                if (connection.IsConnected)
                    connection.SendSceneSnapshot(_exporter.BuildSnapshot(), AssetCatalog.BuildManifest());
                Message = error ?? "Opened " + saved.Name + ". Close the menu and hold A to speak.";
            }
            finally
            {
                IsWorking = false;
                _orchestrator.WorldInputBlocked = false;
            }
        }

        private static SavedWorld ReadWorld(string path)
        {
            var saved = JsonConvert.DeserializeObject<SavedWorld>(File.ReadAllText(path));
            Validate(saved);
            return saved;
        }

        private static void Validate(SavedWorld saved)
        {
            if (saved == null || saved.Version != 1 || saved.Scene?.Objects == null ||
                saved.Scene.Agents == null || saved.Scene.Skybox == null || saved.Scene.Lighting == null)
                throw new ArgumentException("This is not a supported world file.");
            var ids = new HashSet<string>();
            foreach (var item in saved.Scene.Objects.Concat<SceneObject>(saved.Scene.Agents))
            {
                if (item != null && item.GenerationKey != null && !Guid.TryParseExact(item.GenerationKey, "N", out _))
                    throw new ArgumentException("The world contains an invalid generated asset key.");
                if (item == null || string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Category) || item.Position == null || item.Position.Length != 3 ||
                    item.Position.Any(v => float.IsNaN(v) || float.IsInfinity(v)) ||
                    float.IsNaN(item.Scale) || float.IsInfinity(item.Scale) || item.Scale <= 0 ||
                    float.IsNaN(item.RotationY) || float.IsInfinity(item.RotationY) || item.Properties == null)
                    throw new ArgumentException("The world contains invalid objects.");
            }
            if (!LightingController.IsValidTimeOfDay(saved.Scene.Lighting.TimeOfDay) ||
                float.IsNaN(saved.Scene.Lighting.Intensity) || float.IsInfinity(saved.Scene.Lighting.Intensity) ||
                saved.Scene.Lighting.Intensity < 0)
                throw new ArgumentException("The world contains invalid lighting.");
        }
    }
}
