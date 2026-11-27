// Run PointingFixture on loopback port 8777. A spoken "put a tree there" travels through the scene
// socket, waits for a steady aim and places a real library tree. No model or GPU.
using System;
using System.IO;
using System.Threading.Tasks;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.Transport;
using UnityEngine;

public static class PointedPlacementSmoke
{

    public static async Task<string> Run()
    {
        if (UnityEngine.XR.XRSettings.isDeviceActive) throw new Exception("Run without active XR.");
        var app = UnityEngine.Object.FindFirstObjectByType<SceneGenOrchestrator>();
        if (app.IsBusy || app.IsCapturing || app.GetComponent<LiveVoiceController>().IsActive) throw new Exception("Application must be idle.");
        var menu = app.GetComponent<WorldMenu>(); var pointer = app.GetComponent<ScenePointer>();
        var connection = app.GetComponent<AgentConnection>();
        var origin = pointer.Interactor.transform;
        string oldServer = connection.ServerUrl;
        bool pointerEnabled = pointer.enabled, menuEnabled = menu.enabled, open = menu.IsOpen, rayEnabled = pointer.Interactor.enabled;
        var oldOrigin = new Pose(origin.position, origin.rotation);

        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var originalLibrary = GeneratedAssetLibrary.Shared;
        var library = new GeneratedAssetLibrary(Path.GetFullPath("Temp/pointing-" + Guid.NewGuid().ToString("N")));
        try
        {
            GeneratedAssetLibrary.Shared = library;
            library.Save("Pointing fixture", "tree.pine", "Pointing fixture", "trellis1_image", Guid.NewGuid().ToString("N"),
                File.ReadAllBytes("Assets/StreamingAssets/focus_test.glb"), null, null, new[] { 1f, 1f });
            floor.name = "Pointed placement fixture ground"; floor.layer = Ground.Layer; floor.transform.position = new Vector3(12, -0.05f, 12); floor.transform.localScale = new Vector3(30, 0.1f, 30);
            blocker.name = "Pointed placement fixture blocker"; blocker.transform.position = new Vector3(18, 0.5f, 12);
            blocker.AddComponent<AgentVisible>().Initialize("pointing_blocker_1", "rock.boulder", "lib://test", null);
            Physics.SyncTransforms(); menu.SetOpen(false); menu.enabled = pointer.enabled = false; pointer.Interactor.enabled = true;
            connection.ServerUrl = "ws://127.0.0.1:8777/ws"; connection.Reconnect();
            await Until(() => connection.IsConnected);

            AimDown(origin, 12, 12);
            Check(app.SubmitText("put a tree there"), "A placement request is submitted");
            await Until(() => app.ChoosingDestination == PointPurpose.Place);
            Check(!SceneObjectRegistry.Contains("pointing_fixture_1"), "Nothing is added before the aim is confirmed");
            await Until(() => !app.IsBusy);
            Check(app.LastTurnState == AgentStates.Done && SceneObjectRegistry.TryGet("pointing_fixture_1", out var tree) &&
                Mathf.Abs(tree.transform.position.x - 12) < 0.02f && Mathf.Abs(tree.transform.position.z - 12) < 0.02f,
                "A steady aim places a real library tree at the ring");
            SceneObjectRegistry.TryGet("pointing_fixture_1", out tree);
            Check(tree.GetComponentsInChildren<MeshCollider>().Length > 0 && tree.GetComponent<BoxCollider>() == null,
                "Placed objects get colliders that follow their meshes, not one bounding box");

            AimDown(origin, 18.2f, 12.2f);
            app.SubmitText("put a tree there");
            await Until(() => !app.IsBusy);
            Check(SceneObjectRegistry.TryGet("pointing_fixture_2", out var second) &&
                Mathf.Abs(second.transform.position.x - 18.2f) < 0.02f && Mathf.Abs(second.transform.position.z - 12.2f) < 0.02f,
                "Aiming at an existing object places on the ground behind it");

            origin.SetPositionAndRotation(new Vector3(12, 3, 12), Quaternion.LookRotation(Vector3.up));
            app.SubmitText("put a tree there");
            await Until(() => app.ChoosingDestination == PointPurpose.Place);
            app.ClearEditTarget();
            await Until(() => !app.IsBusy);
            Check(app.LastTurnState == AgentStates.Error && !SceneObjectRegistry.Contains("pointing_fixture_3"),
                "Cancel placement adds nothing");
            return "Pointed placement, mesh colliders, ground aim and cancellation passed.";
        }
        finally
        {
            GeneratedAssetLibrary.Shared = originalLibrary;
            if (Directory.Exists(library.RootPath)) Directory.Delete(library.RootPath, true);
            foreach (string id in new[] { "pointing_fixture_1", "pointing_fixture_2", "pointing_fixture_3" })
                if (SceneObjectRegistry.TryGet(id, out var obj)) UnityEngine.Object.Destroy(obj.gameObject);
            UnityEngine.Object.Destroy(floor); UnityEngine.Object.Destroy(blocker);
            pointer.Locked = false; pointer.Deselect(); origin.SetPositionAndRotation(oldOrigin.position, oldOrigin.rotation);
            pointer.Interactor.enabled = rayEnabled; pointer.enabled = pointerEnabled; menu.enabled = menuEnabled; menu.SetOpen(open);
            connection.ServerUrl = oldServer; connection.Reconnect();
        }
    }

    static void AimDown(Transform origin, float x, float z) =>
        origin.SetPositionAndRotation(new Vector3(x, 3, z), Quaternion.LookRotation(Vector3.down, Vector3.forward));

    static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(12);
        while (!condition()) { if (DateTime.UtcNow > end) throw new Exception("Pointed placement fixture timed out."); await Task.Delay(30); }
    }

    static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
}
