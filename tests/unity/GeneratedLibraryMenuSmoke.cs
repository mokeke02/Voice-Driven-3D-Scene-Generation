// Editor Play, empty idle world. Uses scratch artifacts and menu actions, without model services.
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
using UnityEngine.UI;

public static class GeneratedLibraryMenuSmoke
{
    public static async Task<string> Run()
    {
        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        var app = menu.GetComponent<SceneGenOrchestrator>();
        var executor = menu.GetComponent<OperationExecutor>();
        var exporter = menu.GetComponent<SceneSnapshotExporter>();
        var generator = menu.GetComponent<CachedFocusObjectGenerator>();
        var connection = menu.GetComponent<AgentConnection>();
        var controller = menu.GetComponent<ObjectLibraryController>();
        var pointer = menu.GetComponent<ScenePointer>();
        if (!Application.isPlaying || SceneObjectRegistry.Count != 0 || !controller.CanAct || executor.IsGenerating ||
            menu.GetComponent<LiveVoiceController>().IsActive || pointer.Locked)
            throw new Exception("Requires an empty idle world with Live stopped and no locked selection.");

        var baseline = exporter.BuildSnapshot();
        var oldShared = GeneratedAssetLibrary.Shared;
        string oldCache = generator.CachePath;
        bool oldConnectionEnabled = connection.enabled;
        string scratch = Path.GetFullPath("Temp/library-menu-" + Guid.NewGuid().ToString("N"));
        string cache = Path.Combine(scratch, "cache");
        var library = new GeneratedAssetLibrary(Path.Combine(scratch, "library"));
        var worlds = menu.GetComponent<WorldSession>();
        string previousPath = Path.Combine(worlds.DirectoryPath, "Previous world.json");
        byte[] previousWorld = File.Exists(previousPath) ? File.ReadAllBytes(previousPath) : null;
        string savedWorldPath = null;
        try
        {
            GeneratedAssetLibrary.Shared = library;
            generator.CachePath = cache;
            connection.enabled = false;
            Directory.CreateDirectory(cache);
            string key = Guid.NewGuid().ToString("N");
            File.WriteAllBytes(Path.Combine(cache, key + ".glb"), File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb"));
            var graph = JsonConvert.DeserializeObject<SceneGraph>(JsonConvert.SerializeObject(baseline));
            graph.Objects.Add(new SceneObject { Id = "library_menu_source", Category = "prop.menu_fixture",
                AssetUri = "gen://menu fixture stone", GenerationModel = CachedFocusObjectGenerator.DefaultModel,
                GenerationKey = key, Position = new[] { -8f, 0f, 6f }, Properties = new Dictionary<string, string> { ["color"] = "#C06030" } });
            await Restore(executor, graph);
            SceneObjectRegistry.TryGet("library_menu_source", out var source);
            Check(source != null && source.GetComponent<Placeholder>() == null, "A completed generated mesh is available from the isolated cache");
            pointer.SelectObject(source.Id, -1);
            menu.ShowPage("ObjectActions"); menu.SetOpen(true);
            string expectedName = controller.DefaultName;
            var save = Button("Save to library");
            save.onClick.Invoke();
            await Until(() => !controller.IsWorking);
            var saved = library.Entries.Single();
            Check(saved.Name == expectedName && saved.GenerationKey == key && source.AssetUri == saved.AssetUri &&
                saved.Properties["color"] == "#C06030", "Save records the exact variant and updates the selected source");
            Check(GameObject.Find("World menu/Page/Library reference") != null && Button("Place a copy").interactable,
                "Saving opens the reusable object with Place a copy as the next action");
            menu.ShowPage("Library");
            Button(saved.Name).onClick.Invoke();
            var image = GameObject.Find("World menu/Page/Library reference").GetComponent<RawImage>();
            Check(image.texture != null && image.texture.width == 512 && Button("Place a copy").interactable, "Library opens the saved exact asset with its reference image and placement action");
            Directory.Delete(cache, true);
            Check(!connection.enabled && !Directory.Exists(cache), "Placement starts with the planner offline and generated cache removed");
            Button("Place a copy").onClick.Invoke();
            await Until(() => !controller.IsWorking && !executor.IsBusy);
            var copy = SceneObjectRegistry.All.Single(o => o != source);
            Check(SceneObjectRegistry.Count == 2 && copy.AssetUri == saved.AssetUri && copy.GenerationKey == key &&
                copy.GetComponent<Placeholder>() == null && pointer.TargetId == copy.Id,
                "Place a copy loads the exact saved variant offline and selects it");

            var beforeFailure = JArray.FromObject(exporter.BuildSnapshot().Objects);
            string meshPath = Path.Combine(library.RootPath, "assets", saved.GenerationModel, key, "mesh.glb");
            byte[] libraryMesh = library.ReadMesh(saved.AssetUri);
            File.Delete(meshPath);
            Button("Place a copy").onClick.Invoke();
            await Until(() => !controller.IsWorking && !executor.IsBusy);
            Check(app.StatusText == controller.Message && app.StatusText.Contains("Could not place variant") &&
                app.StatusText.Contains("Restore it from a matching library backup") &&
                JToken.DeepEquals(beforeFailure, JArray.FromObject(exporter.BuildSnapshot().Objects)),
                "A missing library mesh points to a backup without changing the scene");
            File.WriteAllBytes(meshPath, libraryMesh);

            var savedWorld = new WorldSession.SavedWorld { Name = "Library deletion fixture", Scene = exporter.BuildSnapshot() };
            string worldsPath = menu.GetComponent<WorldSession>().DirectoryPath;
            Directory.CreateDirectory(worldsPath);
            savedWorldPath = Path.Combine(worldsPath, "Library deletion fixture " + key + ".json");
            File.WriteAllText(savedWorldPath, JsonConvert.SerializeObject(savedWorld));
            await Restore(executor, baseline);

            Button("Delete from library").onClick.Invoke();
            Button("Delete").onClick.Invoke();
            library.Reload();
            Check(library.Entries.Count == 0 && GameObject.Find("World menu/Page/" + saved.Name) == null &&
                AssetCatalog.Resolve(saved.Category, saved.AssetUri) == null && File.Exists(meshPath),
                "Deletion removes the entry from the menu and catalog while keeping a saved world's mesh");
            worlds.LoadWorld(savedWorldPath);
            await Until(() => !worlds.IsWorking);
            Check(SceneObjectRegistry.Count == 2 && SceneObjectRegistry.All.All(obj => obj.AssetUri == saved.AssetUri),
                "A saved world reopens with the exact removed variant");
            return "Library save, offline copy, missing mesh and deleted-variant reopen passed.";
        }
        finally
        {
            try { await Restore(executor, baseline); }
            finally
            {
                GeneratedAssetLibrary.Shared = oldShared;
                generator.CachePath = oldCache;
                connection.enabled = oldConnectionEnabled;
                pointer.Deselect();
                menu.ShowPage("Create");
                if (savedWorldPath != null) File.Delete(savedWorldPath);
                if (previousWorld == null) File.Delete(previousPath); else File.WriteAllBytes(previousPath, previousWorld);
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }
        }
    }

    static Button Button(string name) => GameObject.Find("World menu").GetComponentsInChildren<Button>()
        .SingleOrDefault(button => button.name == name && button.transform.parent.name == "Page") ?? throw new Exception("Missing active menu action: " + name);
    static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
    static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!done()) { if (DateTime.UtcNow > deadline) throw new Exception("Library menu fixture timed out"); await Task.Delay(25); }
    }
    static async Task Restore(OperationExecutor executor, SceneGraph graph)
    {
        var done = new TaskCompletionSource<string>();
        executor.StartCoroutine(executor.RestoreWorld(graph, null, done.SetResult));
        string error = await done.Task;
        await Until(() => !executor.IsBusy);
        if (error != null) throw new Exception(error);
    }
}
