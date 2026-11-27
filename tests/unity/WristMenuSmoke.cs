using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneGen.SceneState;
using SceneGen.Transport;
using System.Threading.Tasks;
using Oculus.Interaction;
using SceneGen.App;
using SceneGen.Execution;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public static class WristMenuSmoke
{
    public static async Task<string> Run()
    {
        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        var pointer = UnityEngine.Object.FindFirstObjectByType<ScenePointer>();
        var hands = menu.GetComponent<WristHandInput>();

        bool wasOpen = menu.IsOpen;
        menu.SetOpen(false);
        CheckMenuButton(menu);
        var logPanel = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Single(c => c.name == "Right wrist activity");
        var activity = logPanel.transform.Find("Current activity").GetComponent<TMP_Text>();
        var initial = new Pose(Vector3.zero, Quaternion.identity);
        var moved = new Pose(Vector3.right * .3f, Quaternion.Euler(0, 30, 0));
        var motion = new HandPanelMotion();
        motion.Reset(initial);
        Check(Vector3.Distance(motion.Follow(moved, 1f / 90).position, moved.position) > .2f,
            "Motion follows without snapping");
        for (int i = 0; i < 90; i++) motion.Follow(moved, 1f / 90);
        Check(Vector3.Distance(motion.Pose.position, moved.position) < .01f &&
            Quaternion.Angle(motion.Pose.rotation, moved.rotation) < 2f, "The panel catches up");
        var visibility = new WristPanelVisibility();
        Check(!visibility.Update(true, true, true, .02f), "A passing watch pose does not open feedback");
        for (int frame = 0; frame < 12; frame++) visibility.Update(true, true, true, .05f);
        Check(visibility.Visible, "Holding the watch pose opens feedback");
        Check(!visibility.Update(true, false, false, .01f), "Tracking loss hides wrist feedback immediately");
        Check(!visibility.Update(true, true, true, .01f), "Tracking return starts a new dwell");

        menu.SetOpen(true);
        var panel = GameObject.Find("World menu").transform;
        Check(panel.GetComponent<RayInteractable>() == null && panel.GetComponent<PokeInteractable>() != null,
            "Hand menu accepts touch and has no ray interaction surface");
        var oldPosition = panel.position; var oldRotation = panel.rotation; var oldScale = panel.localScale;
        bool oldMenu = menu.enabled, oldPointer = pointer.enabled, oldInteractor = pointer.Interactor.enabled;
        var events = UnityEngine.Object.FindFirstObjectByType<EventSystem>();
        var modules = events.GetComponents<BaseInputModule>();
        var states = Array.ConvertAll(modules, m => m.enabled);
        Button pressed = null;
        int clicks = 0;
        UnityEngine.Events.UnityAction clicked = () => clicks++;
        var pokeObject = new GameObject("Wrist fixture finger");
        try
        {
            menu.enabled = false; pointer.enabled = false; pointer.Interactor.enabled = false;
            hands.UpdatePoke(false);
            foreach (var module in modules) module.enabled = module is PointableCanvasModule;
            panel.SetPositionAndRotation(new Vector3(0,1,1), Quaternion.identity);
            panel.localScale = Vector3.one * 0.00025f;
            pressed = panel.Find("Settings").GetComponent<Button>();
            pressed.onClick.AddListener(clicked);
            pokeObject.SetActive(false);
            var poke = pokeObject.AddComponent<PokeInteractor>();
            poke.InjectAllPokeInteractor(pokeObject.transform, 0.006f);
            pokeObject.transform.position = pressed.transform.position - panel.forward * 0.08f;
            pokeObject.SetActive(true);
            await Task.Delay(150);
            await Press(pokeObject.transform, pressed.transform);
            Check(clicks == 1 && panel.Find("Page/Audio and voice") != null,
                "Finger approach, press and release opens Settings once at wrist scale");
            menu.SetOpen(false);
            menu.enabled = true;
            var generator = menu.GetComponent<CachedFocusObjectGenerator>();
            var executor = menu.GetComponent<OperationExecutor>();
            var exporter = menu.GetComponent<SceneSnapshotExporter>();
            const string urlKey = "SceneGen.GeneratorUrl", modelKey = "SceneGen.GenerationModel";
            var prefs = new[] { urlKey, modelKey }.ToDictionary(p => p, p => PlayerPrefs.HasKey(p) ? PlayerPrefs.GetString(p) : null);
            var cache = generator.CachePath;
            string scratch = Path.GetFullPath("Temp/wrist-failure-" + Guid.NewGuid().ToString("N"));
            try
            {
                generator.CachePath = scratch;
                generator.SetModel("trellis1_image");
                generator.SetServiceUrl("http://127.0.0.1:8775");
                var done = new TaskCompletionSource<ExecutionResultMessage>();
                executor.Execute(new OperationBatchMessage { BatchId = "wrist", Operations = {
                    new Operation { OpId = "wrist-add", Op = "add", Params = JObject.FromObject(new {
                        id = "wrist_failure_fixture", category = "tree.pine", asset_uri = "gen://delayed fail image wrist fixture",
                        position = new[] { 5f, 0f, 3f }
                    }) }
                } }, exporter, done.SetResult);
                if ((await done.Task).Results.Single().Status != "ok") throw new Exception("Could not start wrist fixture.");
                await WristUntil(() => activity.text.Contains("Creating image") && generator.ActiveGeneration.ElapsedSeconds >= 1);
                await WristUntil(() => generator.ActiveGeneration.Finished && activity.text.Contains("Image generation failed"));
                string outcome = activity.text;
                await Task.Delay(1100);
                await WristUntil(() => true);
                Check(activity.text == outcome, "A delayed real failure freezes the wrist timer");
            }
            finally
            {
                generator.ActiveGeneration?.Cancel();
                await Until(() => !executor.IsBusy);
                generator.CachePath = cache;
                foreach (var pref in prefs)
                    if (pref.Value == null) PlayerPrefs.DeleteKey(pref.Key); else PlayerPrefs.SetString(pref.Key, pref.Value);
                PlayerPrefs.Save();
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }

            async Task WristUntil(Func<bool> condition)
            {
                var deadline = DateTime.UtcNow.AddSeconds(12);
                do
                {
                    // Keep the canvas visible through the next Update; LateUpdate runs wrist tracking afterward.
                    await Awaitable.EndOfFrameAsync();
                    logPanel.gameObject.SetActive(true);
                    await Awaitable.EndOfFrameAsync();
                    if (DateTime.UtcNow > deadline) throw new Exception("Wrist activity did not reach the expected stage.");
                }
                while (!condition());
            }
        }
        finally
        {
            if (pressed != null) pressed.onClick.RemoveListener(clicked);
            UnityEngine.Object.Destroy(pokeObject);
            logPanel.gameObject.SetActive(false);
            panel.SetPositionAndRotation(oldPosition, oldRotation); panel.localScale = oldScale;
            menu.enabled = oldMenu; pointer.enabled = oldPointer; pointer.Interactor.enabled = oldInteractor;
            for (int i = 0; i < modules.Length; i++) modules[i].enabled = states[i];
            menu.ShowPage("Create"); menu.SetOpen(wasOpen);
        }
        return "Start edge, wrist motion, dwell, poke and delayed failure passed.";
    }

    static void CheckMenuButton(WorldMenu menu)
    {
        bool open = menu.IsOpen, logs = menu.LogsVisible, transcript = menu.ControlsVisible;
        var inputs = OVRInput.controllers.ToArray();
        var previous = inputs.Select(c => c.previousState).ToArray();
        var current = inputs.Select(c => c.currentState).ToArray();
        try
        {
            foreach (var controller in inputs) { controller.previousState.Buttons = 0; controller.currentState.Buttons = 0; }
            var left = inputs.Single(c => c.controllerType == OVRInput.Controller.LHand);
            menu.SetOpen(false);
            left.currentState.Buttons = (uint)OVRInput.RawButton.Start;
            menu.SendMessage("Update");
            if (!menu.IsOpen) throw new Exception("Left hand menu press did not open the main menu.");
            left.previousState = left.currentState;
            menu.SendMessage("Update");
            if (!menu.IsOpen) throw new Exception("Holding Menu toggled it more than once.");
            left.previousState.Buttons = 0;
            menu.SendMessage("Update");
            if (menu.IsOpen) throw new Exception("Second menu press did not close the menu.");
            if (logs != menu.LogsVisible || transcript != menu.ControlsVisible)
                throw new Exception("The menu button changed wrist feedback preferences.");
        }
        finally
        {
            for (int i = 0; i < inputs.Length; i++) { inputs[i].previousState = previous[i]; inputs[i].currentState = current[i]; }
            menu.SetOpen(open);
        }
    }

    static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new Exception("Wrist failure fixture timed out.");
            await Task.Delay(20);
        }
    }

    private static async Task Press(Transform finger, Transform button)
    {
        Vector3 normal = button.forward;
        finger.position = button.position - normal * 0.08f;
        await Task.Delay(90);
        for (int step = 1; step <= 24; step++)
        {
            float amount = step <= 12 ? step / 12f : (24 - step) / 12f;
            finger.position = button.position + normal * Mathf.Lerp(-0.08f, 0.025f, amount);
            await Task.Delay(35);
        }
    }

    private static void Check(bool result, string label)
    {
        if (!result) throw new Exception(label);

    }
}
