// Exercises the production hand ray with synthetic OVR hand states, not physical tracking.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using SceneGen.App;
using SceneGen.Execution;
using SceneGen.SceneState;
using UnityEngine;

public static class HandRaySmoke
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly Dictionary<OVRHand, HandFixture> Fixtures = new Dictionary<OVRHand, HandFixture>();

    sealed class HandFixture : IDataSource<HandDataAsset>
    {
        public readonly HandDataAsset Data = new HandDataAsset();
        public int CurrentDataVersion { get; private set; }
        public event Action InputDataAvailable = delegate { };
        public HandDataAsset GetData() => Data;
        public void MarkInputDataRequiresUpdate() { CurrentDataVersion++; InputDataAvailable(); }
    }
    static void State(OVRHand hand, bool tracked, bool pinching = false, bool middle = false)
    {
        foreach (string property in new[] { "IsTracked", "IsDataValid", "IsDataHighConfidence", "IsPointerPoseValid" })
            typeof(OVRHand).GetProperty(property).SetValue(hand, tracked);
        typeof(OVRHand).GetProperty("IsSystemGestureInProgress").SetValue(hand, false);
        var field = typeof(OVRHand).GetField("_handState", Private);
        var state = (OVRPlugin.HandState)field.GetValue(hand);
        state.Pinches = middle ? OVRPlugin.HandFingerPinch.Middle : pinching ? OVRPlugin.HandFingerPinch.Index : 0;
        field.SetValue(hand, state);
        if (Fixtures.TryGetValue(hand, out var fixture))
        {
            var data = fixture.Data;
            data.IsDataValid = true;
            data.IsConnected = data.IsTracked = data.IsHighConfidence = tracked;
            data.RootPoseOrigin = data.PointerPoseOrigin = tracked ? PoseOrigin.RawTrackedPose : PoseOrigin.None;
            data.IsFingerPinching[(int)HandFinger.Index] = pinching;
            data.FingerPinchStrength[(int)HandFinger.Index] = pinching ? 1 : 0;
            fixture.MarkInputDataRequiresUpdate();
        }
    }
    static void Aim(OVRHand hand, Transform tracking, Vector3 point, float distance = 0.2f)
    {
        hand.PointerPose.localPosition = tracking.InverseTransformPoint(point - Vector3.forward * distance);
        hand.PointerPose.localRotation = Quaternion.Inverse(tracking.rotation);
        if (Fixtures.TryGetValue(hand, out var fixture))
        {
            fixture.Data.Root = fixture.Data.PointerPose = new Pose(hand.PointerPose.localPosition, hand.PointerPose.localRotation);
            fixture.MarkInputDataRequiresUpdate();
        }
    }
    static void Shape(HandFixture fixture, string shape)
    {
        for (int j = 0; j < fixture.Data.JointPoses.Length; j++) fixture.Data.JointPoses[j] = Pose.identity;
        var roots = new[] { HandJointId.HandIndex1, HandJointId.HandMiddle1, HandJointId.HandRing1, HandJointId.HandPinky1 };
        var tips = new[] { HandJointId.HandIndexTip, HandJointId.HandMiddleTip, HandJointId.HandRingTip, HandJointId.HandPinkyTip };
        for (int finger = 0; finger < 4; finger++)
        {
            bool straight = shape == "open" || (shape == "point" && finger == 0);
            var start = new Vector3((finger - 1.5f) * 0.015f, 0, 0.065f);
            int root = (int)roots[finger];
            fixture.Data.JointPoses[root] = new Pose(start, Quaternion.identity);
            fixture.Data.JointPoses[root + 1] = new Pose(start + new Vector3(0, 0, 0.03f), Quaternion.identity);
            fixture.Data.JointPoses[root + 2] = new Pose(start + new Vector3(0, straight ? 0 : -0.02f, straight ? 0.05f : 0.025f), Quaternion.identity);
            fixture.Data.JointPoses[(int)tips[finger]] = new Pose(start + new Vector3(0, straight ? 0 : -0.045f, straight ? 0.075f : 0.01f), Quaternion.identity);
        }
        fixture.MarkInputDataRequiresUpdate();
    }
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);

    }
    // The ground the active pointer aims at, as used for pointed destinations.
    static bool AimGround(ScenePointer pointer, out Vector3 point)
    {
        point = default;
        return pointer.TryGetCurrentAimRay(out var ray) && Ground.Raycast(ray, 30f, out point);
    }
    static void AimDown(OVRHand hand, Transform tracking, Vector3 point)
    {
        hand.PointerPose.localPosition = tracking.InverseTransformPoint(point + Vector3.up * 2);
        hand.PointerPose.localRotation = Quaternion.Inverse(tracking.rotation) * Quaternion.LookRotation(Vector3.down, Vector3.forward);
        var fixture = Fixtures[hand];
        fixture.Data.Root = fixture.Data.PointerPose = new Pose(hand.PointerPose.localPosition, hand.PointerPose.localRotation);
        fixture.MarkInputDataRequiresUpdate();
    }
    public static async Task<string> Run()
    {

        var menu = UnityEngine.Object.FindFirstObjectByType<WorldMenu>();
        var pointer = menu.GetComponent<ScenePointer>();
        var hands = menu.GetComponent<WristHandInput>();
        var rig = UnityEngine.Object.FindFirstObjectByType<OVRCameraRig>();
        var trackingPosition = rig.trackingSpace.position;
        var trackingRotation = rig.trackingSpace.rotation;
        bool leftEnabled = hands.Left.enabled, rightEnabled = hands.Right.enabled;
        bool wasOpen = menu.IsOpen;
        int oldMode = PlayerPrefs.GetInt("SceneGen.LiveMode");
        bool hadMode = PlayerPrefs.HasKey("SceneGen.LiveMode");
        void SelectMode(string prefix)
        {
            menu.SetOpen(true);
            menu.ShowPage("Audio");
            foreach (var button in GameObject.Find("World menu/Page").GetComponentsInChildren<UnityEngine.UI.Button>())
                if (button.name.StartsWith(prefix)) { button.onClick.Invoke(); return; }
            throw new Exception("Missing voice mode " + prefix);
        }
        menu.SetOpen(true);
        var panel = GameObject.Find("World menu").transform;
        var objects = new List<GameObject>();
        var sdkHands = new[] { (Hand)hands.LeftRay.GetComponent<HandRef>().Hand, (Hand)hands.RightRay.GetComponent<HandRef>().Hand };
        var sources = Array.ConvertAll(sdkHands, hand => hand.ModifyDataFromSource);
        var updateModes = Array.ConvertAll(sdkHands, hand => hand.UpdateMode);
        try
        {
            SelectMode("Live conversation");
            hands.Left.enabled = false; hands.Right.enabled = false;
            hands.UpdatePoke(false);
            for (int i = 0; i < 2; i++)
            {
                var fixture = new HandFixture();
                fixture.Data.CopyFrom(sdkHands[i].GetData());
                fixture.Data.HandScale = 1;
                Shape(fixture, "point");
                Fixtures.Add(i == 0 ? hands.Left : hands.Right, fixture);
                sdkHands[i].ResetSources(fixture, fixture, DataSource<HandDataAsset>.UpdateModeFlags.AfterPreviousStep);
            }
            rig.trackingSpace.SetPositionAndRotation(new Vector3(4, 0.5f, -2), Quaternion.Euler(0, 55, 0));
            // Drive the production menu attachment with a tracked left hand near the viewer.
            State(hands.Left, true); State(hands.Right, false);
            menu.SetOpen(false);
            var nearHand = rig.centerEyeAnchor.position + new Vector3(-0.27f, -0.245f, 0.225f);
            Aim(hands.Left, rig.trackingSpace, nearHand, 0); await Task.Delay(160);
            menu.SetOpen(true);
            var menuStart = panel.position;
            Aim(hands.Left, rig.trackingSpace, nearHand + Vector3.forward * 0.15f, 0);
            await Task.Yield();
            Check(Vector3.Distance(panel.position, menuStart) < 0.10f, "Menu begins following without snapping");
            await Task.Delay(950);
            Check(Vector3.Distance(panel.position, menuStart + Vector3.forward * 0.15f) < 0.02f,
                "The menu follows forward hand movement");
            var heldMenu = panel.position;
            State(hands.Left, false);
            await Task.Delay(100);
            Check(menu.IsOpen && Vector3.Distance(panel.position, heldMenu) < .001f,
                "Lost hand tracking holds the open menu in place");
            menu.SetOpen(false);
            pointer.Deselect();
            foreach (int id in new[] { 951, 952 })
            {
                var root = new GameObject("hand_target_" + id); objects.Add(root);
                root.transform.position = new Vector3(id == 951 ? -1 : 1, 1, 5);
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(root.transform, false);
                root.AddComponent<AgentVisible>().Initialize(root.name, "rock.boulder", "lib://test", null);
                ScenePointer.MakeInteractable(cube.GetComponent<Collider>());
            }
            State(hands.Left, true); State(hands.Right, true);
            Aim(hands.Left, rig.trackingSpace, objects[0].transform.position, 2);
            Aim(hands.Right, rig.trackingSpace, objects[1].transform.position, 2);
            await Task.Delay(160);
            Check(hands.RightRay.gameObject.activeSelf && !hands.LeftRay.gameObject.activeSelf,
                "Simultaneous pointing enables only the right SDK ray");
            Check(pointer.TargetId == null, "Hand hover alone does not select an object");
            Check(pointer.CaptureTarget() == "hand_target_952", "Recording captures the pointed source without a selection pinch");
            pointer.Deselect();
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube); objects.Add(floor);
            floor.transform.position = new Vector3(0, -0.05f, 5); floor.layer = Ground.Layer;
            floor.transform.localScale = new Vector3(10, 0.1f, 10);
            Physics.SyncTransforms();
            var dot = menu.transform.Find("Ground pointer dot");
            AimDown(hands.Left, rig.trackingSpace, new Vector3(-3, 0, 7));
            AimDown(hands.Right, rig.trackingSpace, new Vector3(3, 0, 7));
            await Task.Delay(160);
            Check(AimGround(pointer, out var ownedGround) && Vector3.Distance(ownedGround, new Vector3(3, 0, 7)) < 0.02f &&
                Vector3.Distance(dot.position, ownedGround) < 0.01f, "Ground aim and the dot use the single active hand");
            State(hands.Left, false);
            var line = menu.transform.Find("Right index pointer").GetComponent<LineRenderer>();
            AimDown(hands.Right, rig.trackingSpace, new Vector3(0, 0, 7));
            foreach (string shape in new[] { "open", "fist", "point" })
            {
                Shape(Fixtures[hands.Right], shape);
                await Task.Delay(160);
                bool pointing = shape == "point";
                Check(line.enabled == pointing && AimGround(pointer, out _) == pointing && dot.gameObject.activeSelf == pointing,
                    "Only index pointing shows the ray and provides a ground location");
            }
            menu.SetOpen(true);
            await Task.Delay(80);
            Check(!line.enabled && !AimGround(pointer, out _) && !dot.gameObject.activeSelf,
                "Menu suppresses the ray and ground input");
            menu.SetOpen(false);

            Aim(hands.Right, rig.trackingSpace, objects[1].transform.position, 2);
            await Task.Delay(160);
            string source = pointer.CaptureTarget();
            Check(source == "hand_target_952", "The right hand captures a source for the move");
            var request = menu.GetComponent<PointDestinationInput>().Begin(PointPurpose.Move, source);
            var destination = new Vector3(3, 0, 5);
            AimDown(hands.Right, rig.trackingSpace, destination);
            await Task.Delay(350);
            State(hands.Right, false);
            State(hands.Left, true);
            AimDown(hands.Left, rig.trackingSpace, destination);
            await Task.Delay(900);
            Check(!request.Finished && !dot.gameObject.activeSelf, "Losing the source hand cannot confirm through the other hand");
            State(hands.Left, false);
            State(hands.Right, true);
            AimDown(hands.Right, rig.trackingSpace, destination);
            await Task.Delay(1000);
            Check(request.Finished && request.Error == null && Vector3.Distance(request.Position, destination) < .02f &&
                pointer.TargetId == source, "The original hand confirms the move and retains its source");

            pointer.Locked = false;
            pointer.Deselect();
            State(hands.Left, false);
            State(hands.Right, true);
            await Task.Delay(750);
            var gestures = new List<bool>();
            Action<bool> record = generate => gestures.Add(generate);
            hands.VoiceGesture += record;
            try
            {
                foreach (bool middle in new[] { true, false })
                {
                    int before = gestures.Count;
                    State(hands.Right, true, !middle, middle);
                    await Task.Delay(150);
                    Check(gestures.Count == before, "Holding the first pinch counts once");
                    State(hands.Right, true);
                    await Task.Delay(80);
                    State(hands.Right, true, !middle, middle);
                    await Task.Delay(50);
                    Check(gestures.Count == before + 1 && gestures[before] == middle,
                        "Two pinches choose the correct recording module");
                    State(hands.Right, true);
                    await Task.Delay(700);
                }
            }
            finally { hands.VoiceGesture -= record; }
            return "Hand ray, menu motion, move-source binding and pinch timing passed.";
        }
        finally
        {
            menu.GetComponent<PointDestinationInput>()?.Cancel("Hand fixture ended.");
            pointer.Locked = false; pointer.Deselect();
            foreach (var obj in objects) if (obj != null) UnityEngine.Object.Destroy(obj);
            State(hands.Left, false); State(hands.Right, false);
            for (int i = 0; i < 2; i++) sdkHands[i].ResetSources(sources[i], sources[i], updateModes[i]);
            Fixtures.Clear();
            hands.Left.enabled = leftEnabled; hands.Right.enabled = rightEnabled;
            rig.trackingSpace.SetPositionAndRotation(trackingPosition, trackingRotation);
            SelectMode(oldMode == 0 ? "Recorded requests" : "Live conversation");
            if (!hadMode) PlayerPrefs.DeleteKey("SceneGen.LiveMode");
            PlayerPrefs.Save();
            menu.ShowPage("Create");
            menu.SetOpen(wasOpen);
        }
    }
}
