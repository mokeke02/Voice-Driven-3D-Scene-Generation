// Requires the model fixture on 127.0.0.1:8770 and an empty Setup world.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public static class GenerationModelSmoke
{
    public static async Task<string> Run()
    {
        var g = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        bool menuWasOpen = menu.IsOpen;
        string[] prefs = { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" };
        var oldPrefs = prefs.ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        var oldCache = g.CachePath;
        string scratch = Path.GetFullPath("Temp/model-cache-" + Guid.NewGuid().ToString("N"));
        g.CachePath = scratch;
        try
        {
            g.SetServiceUrl("http://127.0.0.1:8770"); g.SetModel(CachedFocusObjectGenerator.DefaultModel);
            const string requests = "Temp/model-requests.jsonl";
            int previousCount = File.Exists(requests) ? File.ReadLines(requests).Count() : 0;
            foreach (var model in new[] { "trellis1_image", "trellis2_image_1024" })
            {
                g.SetModel(model);
                if (await g.GenerateAsync("model comparison object", model) == null)
                    throw new Exception(g.LastError);
            }
            var sent = File.ReadLines(requests).Skip(previousCount).Select(JObject.Parse).ToArray();
            if (!sent.Select(r => r.Value<string>("model")).SequenceEqual(new[] { "trellis1_image", "trellis2_image" }) ||
                !sent.Select(r => r.Value<int?>("resolution")).SequenceEqual(new int?[] { null, 1024 }))
                throw new Exception("Mesh model or resolution was lost on the wire");

            string legacyDir = Path.Combine(g.CachePath, "trellis1_text");
            Directory.CreateDirectory(legacyDir);
            const string legacyKey = "12345678901234567890123456789012";
            File.Copy("Assets/StreamingAssets/focus_test.glb", Path.Combine(legacyDir, legacyKey + ".glb"));
            g.SetServiceUrl("");
            if (await g.GenerateAsync("legacy text cache", "trellis1_text", legacyKey, cacheOnly: true) == null)
                throw new Exception("Legacy direct-text cache failed");

            g.SetServiceUrl("http://127.0.0.1:8770");
            g.SetModel("flare_trellis1_image");
            menu.SetOpen(true);
            menu.ShowPage("Models");
            await Until(() => g.SelectedMeshDownloaded == true);
            GameObject.Find("World menu/Page/Change 3D model").GetComponent<Button>().onClick.Invoke();
            if (g.SelectedModel != "flare_trellis2_image" || g.IsLoadingMesh)
                throw new Exception("Switching mesh must retain the image source and defer loading");
            // The page rebuilds its buttons when the load state changes, so find the button by label each time.
            Button Load(string label) => UnityEngine.Object.FindObjectsByType<Button>(FindObjectsSortMode.None)
                .FirstOrDefault(b => b.GetComponentInChildren<TMP_Text>()?.text == label);
            await Until(() => Load("Load selected 3D model")?.interactable == true);
            Load("Load selected 3D model").onClick.Invoke();
            if (!g.IsLoadingMesh) throw new Exception("Explicit load did not start");
            await Until(() => !g.IsLoadingMesh);
            if (!g.MeshLoadFailed || !g.MeshLoadStatus.Contains("Retry"))
                throw new Exception("The failed load must provide a recovery action");
            await Until(() => Load("Retry model load")?.interactable == true);
            Load("Retry model load").onClick.Invoke();
            await Until(() => !g.IsLoadingMesh);
            if (g.MeshLoadFailed || g.MeshLoadStatus != "TRELLIS 2 ready")
                throw new Exception("Retry did not recover the selected mesh");
            return "Model routing, offline direct-text cache and explicit load retry passed.";
        }
        finally
        {
            menu.SetOpen(menuWasOpen);
            g.CachePath = oldCache;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            foreach (var p in oldPrefs) { if (p.Value == null) PlayerPrefs.DeleteKey(p.Key); else PlayerPrefs.SetString(p.Key,p.Value); }
            PlayerPrefs.Save();
        }
    }

    public static async Task<string> RunDownload()
    {
        var g = UnityEngine.Object.FindFirstObjectByType<CachedFocusObjectGenerator>();
        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        string[] prefs = { "SceneGen.GenerationModel", "SceneGen.GeneratorUrl" };
        var oldPrefs = prefs.ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
        try
        {
            g.SetServiceUrl("http://127.0.0.1:8770/install");
            g.SetModel("trellis2_image");
            menu.SetOpen(true);
            menu.ShowPage("Models");
            await Until(() => g.SelectedMeshDownloaded == true);
            var resolution = UnityEngine.Object.FindObjectsByType<Button>(FindObjectsSortMode.None)
                .Single(b => b.name == "Change 3D resolution");
            resolution.onClick.Invoke();
            await Until(() => g.SelectedMeshDownloaded == false);
            if (g.SelectedMeshResolution != 1024 || !g.CanDownloadMesh) throw new Exception("Switching must only check the cache");
            if (await g.GenerateAsync("missing-resolution-" + Guid.NewGuid().ToString("N")) != null || !g.LastError.Contains("Download model"))
                throw new Exception("Missing files must stop before image or mesh creation");
            var download = UnityEngine.Object.FindObjectsByType<Button>(FindObjectsSortMode.None)
                .Single(b => b.name == "Download model");
            if (!download.interactable) throw new Exception("Download button disabled for missing files");
            download.onClick.Invoke();
            await Until(() => !g.IsDownloadingMesh && g.SelectedMeshDownloaded == true);
            g.NextMeshResolution();
            if (g.SelectedMeshResolution != 1536 || g.SelectedMeshDownloaded != true || g.CanDownloadMesh)
                throw new Exception("1536 should share the 1024 download");
            return "Switch checks files without downloading. Download button installs both cascade modes.";
        }
        finally
        {
            menu.SetOpen(false);
            foreach (var p in oldPrefs) { if (p.Value == null) PlayerPrefs.DeleteKey(p.Key); else PlayerPrefs.SetString(p.Key,p.Value); }
            PlayerPrefs.Save();
        }
    }

    static async Task Until(Func<bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!done()) { if (DateTime.UtcNow > end) throw new Exception("Timed out"); await Task.Delay(20); }
    }
}
