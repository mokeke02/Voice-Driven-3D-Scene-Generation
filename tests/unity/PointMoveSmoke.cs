// Synthetic desktop ray through production PointDestinationInput and OperationExecutor: pointed moves and teleports.
// Run in Setup Play mode with voice stopped. Does not save the scene or worlds.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class PointMoveSmoke
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);

    }
    static async Task Until(Func<bool> condition, float seconds = 5)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition()) { if (DateTime.UtcNow > end) throw new Exception("Timed out waiting for move"); await Task.Delay(30); }
    }
    static Task<ExecutionResultMessage> Apply(OperationExecutor executor, SceneSnapshotExporter exporter, object parameters, string op = "move")
    {
        var result = new TaskCompletionSource<ExecutionResultMessage>();
        executor.Execute(new OperationBatchMessage { BatchId = "point_smoke", Operations = new List<Operation> {
            new Operation { OpId = "point_smoke_0", Op = op, Params = JObject.FromObject(parameters) }
        } }, exporter, result.SetResult);
        return result.Task;
    }
    static void Aim(Transform origin, float x, float z)
    {
        origin.SetPositionAndRotation(new Vector3(x, 3, z), Quaternion.LookRotation(Vector3.down, Vector3.forward));
    }
    public static async Task<string> Run()
    {

        var orchestrator = UnityEngine.Object.FindFirstObjectByType<SceneGenOrchestrator>();
        var pointer = orchestrator.GetComponent<ScenePointer>();
        var input = orchestrator.GetComponent<PointDestinationInput>();
        var executor = orchestrator.GetComponent<OperationExecutor>();
        var exporter = orchestrator.GetComponent<SceneSnapshotExporter>();
        var menu = orchestrator.GetComponent<WorldMenu>();
        if (executor.IsBusy || orchestrator.IsBusy || orchestrator.IsCapturing || orchestrator.GetComponent<LiveVoiceController>().IsActive)
            throw new Exception("Stop voice and wait for current work before running the fixture.");
        var origin = pointer.Interactor.transform;
        var oldOrigin = new Pose(origin.position, origin.rotation);
        bool oldPointerEnabled = pointer.enabled, oldInteractorEnabled = pointer.Interactor.enabled;
        bool oldMenuEnabled = menu.enabled, oldMenuOpen = menu.IsOpen, oldLocked = pointer.Locked;
        string oldTarget = pointer.TargetId, oldExported = exporter.SelectedObjectId;
        var rig = UnityEngine.Object.FindFirstObjectByType<OVRCameraRig>();
        var rigStart = rig.transform.position;
        var owned = new List<GameObject>();
        try
        {
            menu.SetOpen(false); menu.enabled = false;
            pointer.enabled = false; pointer.Interactor.enabled = true;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube); owned.Add(floor);
            floor.name = "Point move fixture ground";
            floor.transform.position = new Vector3(30, -0.05f, 30); floor.layer = Ground.Layer;
            floor.transform.localScale = new Vector3(20, 0.1f, 20);
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube); owned.Add(source);
            source.transform.position = new Vector3(30, 0.5f, 30);
            source.AddComponent<AgentVisible>().Initialize("point_move_951", "rock.boulder", "lib://test", null);
            pointer.SelectObject("point_move_951", -1);
            exporter.SelectedObjectId = "point_move_951";
            Physics.SyncTransforms();
            var initial = source.transform.position;
            Aim(origin, 33, 30);
            var task = Apply(executor, exporter, new { id = "point_move_951", destination = "point" });
            await Task.Delay(500);
            Check(input.Active != null && source.transform.position == initial, "A brief point does not move the source");
            pointer.Interactor.enabled = false;
            await Task.Delay(250);
            pointer.Interactor.enabled = true;
            await Task.Delay(650);
            Check(!task.IsCompleted && source.transform.position == initial, "Input loss resets the hold");
            Aim(origin, 34, 33);
            await Task.Delay(550);
            Check(!task.IsCompleted && source.transform.position == initial, "Changing destination resets the hold");
            await Until(() => task.IsCompleted);
            Check((await task).Results[0].Status == "ok" && Vector3.Distance(source.transform.position, new Vector3(34, 0.5f, 33)) < 0.02f,
                "A steady point moves to the marked ground without a pinch");
            Check(pointer.TargetId == "point_move_951", "The destination does not replace the selected source");

            Aim(origin, 32, 32);
            initial = source.transform.position;
            task = Apply(executor, exporter, new { id = "point_move_951", destination = "point" });
            await Task.Delay(350);
            menu.SetOpen(true);
            await Task.Delay(800);
            Check(!task.IsCompleted && source.transform.position == initial, "An open menu cannot confirm a destination");
            orchestrator.ClearEditTarget();
            await Until(() => task.IsCompleted);
            Check((await task).Results[0].Status == "error" && source.transform.position == initial,
                "Cancel move leaves the object unchanged");
            menu.SetOpen(false);

            var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube); owned.Add(blocker);
            blocker.transform.position = new Vector3(32, 0.5f, 30);
            var biome = blocker.AddComponent<AgentVisible>();
            biome.Initialize("point_move_952", "tree.pine", "lib://test", null);
            biome.GroupId = "fixture_forest";
            Physics.SyncTransforms();
            var wrong = await Apply(executor, exporter, new { id = "point_move_952", destination = "point" });
            Check(wrong.Results[0].Status == "error" && input.Active == null, "A pointed move cannot bypass selected-source validation");
            var head = rig.centerEyeAnchor;
            Func<float, float, bool> userAt = (x, z) => Vector2.Distance(new Vector2(head.position.x, head.position.z), new Vector2(x, z)) < 0.05f;
            var onObject = await Apply(executor, exporter, new { position = new[] { 32f, 0f, 30f } }, "teleport");
            Check(onObject.Results[0].Status == "ok" && userAt(32, 30) && Ground.TryHeight(32, 30, out float ground) &&
                // Without a headset the eye stands 1.6 m above the floor; with one the tracking origin is the floor.
                Mathf.Abs((UnityEngine.XR.XRSettings.isDeviceActive ? rig.trackingSpace.position.y : head.position.y - 1.6f) - ground) < 0.01f,
                "An object does not block teleport, and the user stands on the landscape");
            Aim(origin, 37, 34);
            task = Apply(executor, exporter, new { destination = "point" }, "teleport");
            await Task.Delay(350);
            Check(!task.IsCompleted && orchestrator.IsChoosingTeleport, "A pointed teleport waits for a steady aim");
            await Until(() => task.IsCompleted);
            Check((await task).Results[0].Status == "ok" && userAt(37, 34), "A pointed teleport moves the user after the hold");
            return "Pointed move, source validation, cancellation and ground teleport passed.";
        }
        finally
        {
            input.Cancel("Fixture ended.");
            await Until(() => !executor.IsBusy);
            rig.transform.position = rigStart;
            exporter.SelectedObjectId = oldExported;
            pointer.Locked = false; pointer.Deselect();
            if (oldTarget != null) pointer.SelectObject(oldTarget, -1);
            pointer.Locked = oldLocked;
            origin.SetPositionAndRotation(oldOrigin.position, oldOrigin.rotation);
            pointer.Interactor.enabled = oldInteractorEnabled;
            pointer.enabled = oldPointerEnabled;
            menu.enabled = oldMenuEnabled; menu.SetOpen(oldMenuOpen);
            foreach (var obj in owned) UnityEngine.Object.Destroy(obj);
        }
    }
}
