using Oculus.Interaction;
using Oculus.Interaction.Input;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>Meta Hand Tracking prefabs supply poses; ISDK handles finger-to-canvas input.</summary>
    public class WristHandInput : MonoBehaviour
    {
        [SerializeField] private OVRHand leftHandPrefab;
        [SerializeField] private OVRHand rightHandPrefab;
        [SerializeField] private OVRCameraRigRef handInteractionPrefab;
        public OVRHand Left { get; private set; }
        public OVRHand Right { get; private set; }
        public RayInteractor LeftRay { get; private set; }
        public RayInteractor RightRay { get; private set; }
        public bool HandsTracked => Tracked(Left) || Tracked(Right);
        public bool UsesXR => UnityEngine.XR.XRSettings.isDeviceActive || HandsTracked ||
            OVRInput.IsControllerConnected(OVRInput.Controller.LTouch) || OVRInput.IsControllerConnected(OVRInput.Controller.RTouch);
        private OVRSkeleton _leftSkeleton, _rightSkeleton;
        private PokeInteractor _poke;
        private Transform _tip;
        private OVRCameraRig _rig;
        private ScenePointer _scenePointer;
        private readonly IHand[] _interactionHands = new IHand[2];
        private readonly bool[] _pointing = new bool[2];
        private readonly DoublePinch[] _voicePinches = { new DoublePinch(), new DoublePinch() };
        private readonly DoublePinch[] _generationPinches = { new DoublePinch(), new DoublePinch() };
        private float _voiceCooldown;
        public event System.Action<bool> VoiceGesture;

        public void Initialize(OVRCameraRig rig)
        {
            if (rig == null) return;
            _rig = rig;
            _scenePointer = GetComponent<ScenePointer>();
            Left = EnsureHand(rig.leftHandAnchor, leftHandPrefab);
            Right = EnsureHand(rig.rightHandAnchor, rightHandPrefab);
            _leftSkeleton = Left.GetComponent<OVRSkeleton>();
            _rightSkeleton = Right.GetComponent<OVRSkeleton>();
            // Meta writes PointerPose in tracking-space coordinates, not world coordinates.
            Left.PointerPose.SetParent(rig.trackingSpace, false);
            Right.PointerPose.SetParent(rig.trackingSpace, false);
            var input = new GameObject("Meta hand interaction");
            input.transform.SetParent(transform, false);
            input.SetActive(false);
            var sdk = Instantiate(handInteractionPrefab, input.transform, false);
            sdk.InjectAllOVRCameraRigRef(rig, true);
            foreach (var ray in sdk.GetComponentsInChildren<RayInteractor>(true))
            {
                if (ray.name == "Left Meta hand ray") LeftRay = ray;
                else if (ray.name == "Right Meta hand ray") RightRay = ray;
                ray.MaxRayLength = 30;
                ray.GetComponentInChildren<RayInteractorCursorVisual>(true).PlayerHead = rig.centerEyeAnchor;
            }
            // The SDK rig supplies the hand visuals as well as the cursor and pinch feedback.
            foreach (var hand in new[] { Left, Right })
            {
                foreach (var visual in hand.GetComponentsInChildren<OVRMeshRenderer>(true)) visual.enabled = false;
                foreach (var renderer in hand.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
            }
            input.SetActive(true);
            _interactionHands[0] = LeftRay.GetComponentInChildren<IndexPinchSelector>(true).Hand;
            _interactionHands[1] = RightRay.GetComponentInChildren<IndexPinchSelector>(true).Hand;
            var go = new GameObject("Meta menu finger poke");
            go.transform.SetParent(transform, false);
            go.SetActive(false);
            _tip = go.transform;
            _poke = go.AddComponent<PokeInteractor>();
            _poke.InjectAllPokeInteractor(_tip, 0.006f);
        }

        private static OVRHand EnsureHand(Transform anchor, OVRHand prefab)
        {
            var hand = anchor.GetComponentInChildren<OVRHand>(true);
            if (hand != null) return hand;
            return Instantiate(prefab, anchor, false);
        }

        private static bool PoseTracked(OVRHand hand) => hand != null && hand.IsTracked && hand.IsDataHighConfidence;
        public static bool Tracked(OVRHand hand) => PoseTracked(hand) && !hand.IsSystemGestureInProgress;

        private void Update()
        {
            UpdateVoiceGestures(Left, 0);
            UpdateVoiceGestures(Right, 1);
        }

        private void UpdateVoiceGestures(OVRHand hand, int index)
        {
            if (_scenePointer?.WristAimHint != null)
            {
                _voicePinches[index].Reset();
                _generationPinches[index].Reset();
                return;
            }
            bool tracked = Tracked(hand);
            bool voice = _voicePinches[index].Update(tracked, tracked && hand.GetFingerIsPinching(OVRHand.HandFinger.Index), Time.unscaledTime);
            bool generate = _generationPinches[index].Update(tracked, tracked && hand.GetFingerIsPinching(OVRHand.HandFinger.Middle), Time.unscaledTime);
            if (generate || voice) RaiseVoiceGesture(generate);
        }

        public IHand InteractionHand(int index) => _interactionHands[index];

        public bool IsIndexPointing(int index)
        {
            var hand = InteractionHand(index);
            if (!Tracked(index == 0 ? Left : Right) || hand == null || !hand.IsTrackedDataValid || !hand.IsHighConfidence ||
                !hand.GetJointPose(HandJointId.HandWristRoot, out var wrist) ||
                !FingerExtension(hand, wrist.position, HandJointId.HandIndex1, HandJointId.HandIndex2, HandJointId.HandIndexTip, out var first) ||
                !FingerExtension(hand, wrist.position, HandJointId.HandMiddle1, HandJointId.HandMiddle2, HandJointId.HandMiddleTip, out var middle) ||
                !FingerExtension(hand, wrist.position, HandJointId.HandRing1, HandJointId.HandRing2, HandJointId.HandRingTip, out var ring) ||
                !FingerExtension(hand, wrist.position, HandJointId.HandPinky1, HandJointId.HandPinky2, HandJointId.HandPinkyTip, out var pinky))
                return _pointing[index] = false;
            float folded = _pointing[index] ? 0.65f : 0.55f;
            int curled = (middle < folded ? 1 : 0) + (ring < folded ? 1 : 0) + (pinky < folded ? 1 : 0);
            return _pointing[index] = first > (_pointing[index] ? 0.7f : 0.8f) && curled >= 2;
        }

        private static bool FingerExtension(IHand hand, Vector3 wrist, HandJointId root, HandJointId middle, HandJointId tip, out float extension)
        {
            extension = 0;
            if (!hand.GetJointPose(root, out var a) || !hand.GetJointPose(middle, out var b) || !hand.GetJointPose(tip, out var c)) return false;
            var baseDirection = a.position - wrist;
            var first = b.position - a.position;
            var last = c.position - b.position;
            if (baseDirection.sqrMagnitude < 0.000001f || first.sqrMagnitude < 0.000001f || last.sqrMagnitude < 0.000001f) return false;
            extension = Mathf.Min(Vector3.Dot(first.normalized, last.normalized),
                Vector3.Dot(baseDirection.normalized, (c.position - a.position).normalized));
            return true;
        }

        private void RaiseVoiceGesture(bool generate)
        {
            if (Time.unscaledTime < _voiceCooldown) return;
            _voiceCooldown = Time.unscaledTime + 0.65f;
            foreach (var pinch in _voicePinches) pinch.Reset();
            foreach (var pinch in _generationPinches) pinch.Reset();
            VoiceGesture?.Invoke(generate);
        }

        private static Transform Bone(OVRSkeleton skeleton, OVRSkeleton.BoneId legacy, OVRSkeleton.BoneId openXR)
        {
            if (skeleton == null || !skeleton.IsDataValid) return null;
            var type = skeleton.GetSkeletonType();
            var id = type == OVRSkeleton.SkeletonType.XRHandLeft || type == OVRSkeleton.SkeletonType.XRHandRight ? openXR : legacy;
            foreach (var bone in skeleton.Bones)
                if (bone.Id == id) return bone.Transform;
            return null;
        }

        public bool TryWrist(bool right, out Pose pose)
        {
            pose = default;
            if (!TryWristAnatomy(right, out var wrist, out var fingers, out var dorsal)) return false;
            pose = new Pose(wrist - fingers * 0.025f + dorsal * 0.045f, Quaternion.LookRotation(-dorsal, fingers));
            return true;
        }

        public bool TryForearmPanel(bool right, out Pose pose)
        {
            pose = default;
            if (!TryWristAnatomy(right, out var wrist, out var fingers, out var dorsal))
            {
                var controller = right ? OVRInput.Controller.RTouch : OVRInput.Controller.LTouch;
                if (Tracked(right ? Right : Left) || _rig == null || !OVRInput.IsControllerConnected(controller)) return false;
                var anchor = right ? _rig.rightHandAnchor : _rig.leftHandAnchor;
                wrist = anchor.position;
                fingers = anchor.forward;
                dorsal = anchor.up;
            }
            // Hand-only mode has no elbow. Keep wrist feedback usable with an estimated forearm.
            pose = HandPanelMotion.ForearmTarget(wrist - fingers * 0.24f, wrist, dorsal, right);
            return true;
        }

        private bool TryWristAnatomy(bool right, out Vector3 position, out Vector3 fingers, out Vector3 dorsal)
        {
            position = fingers = dorsal = default;
            // Use the same filtered world-space joint poses as the interaction hands.
            // System-menu gestures still provide valid anatomy for panel placement.
            var hand = InteractionHand(right ? 1 : 0);
            if (hand == null || !hand.IsTrackedDataValid || !hand.IsHighConfidence ||
                !hand.GetJointPose(HandJointId.HandWristRoot, out var wrist) ||
                !hand.GetJointPose(HandJointId.HandIndex1, out var index) ||
                !hand.GetJointPose(HandJointId.HandPinky1, out var pinky)) return false;
            position = wrist.position;
            fingers = ((index.position + pinky.position) * 0.5f - wrist.position).normalized;
            dorsal = -PalmNormal(right, wrist.position, index.position, pinky.position);
            return dorsal.sqrMagnitude > 0.5f && fingers.sqrMagnitude > 0.5f;
        }

        public static Vector3 PalmNormal(bool right, Vector3 wrist, Vector3 index, Vector3 pinky)
        {
            Vector3 fingers = (index + pinky) * 0.5f - wrist;
            Vector3 radial = index - pinky;
            // With fingers forward and palms down, the left index is toward +X,
            // and the right index toward -X. Both palm normals must point down.
            return (right ? Vector3.Cross(fingers, radial) : Vector3.Cross(radial, fingers)).normalized;
        }

        public static bool FacingHead(Pose panel, Transform head, bool holding)
        {
            Vector3 toHead = head.position - panel.position;
            // A small entry/exit margin also applies during the dwell, so angle noise
            // cannot repeatedly restart a deliberate watch pose before it opens.
            return panel.position.y >= head.position.y - (holding ? 0.33f : 0.3f) &&
                toHead.sqrMagnitude > 0.04f && toHead.sqrMagnitude < 0.64f &&
                Vector3.Dot(panel.rotation * Vector3.back, toHead.normalized) > (holding ? 0.35f : 0.5f) &&
                Vector3.Dot(head.forward, -toHead.normalized) > (holding ? 0.6f : 0.65f);
        }

        public void UpdatePoke(bool menuOpen, bool useRightHand = false)
        {
            if (_poke == null) return;
            var hand = useRightHand ? Right : Left;
            var tip = Tracked(hand) ? Bone(useRightHand ? _rightSkeleton : _leftSkeleton, OVRSkeleton.BoneId.Hand_IndexTip, OVRSkeleton.BoneId.XRHand_IndexTip) : null;
            var side = useRightHand ? OVRInput.Controller.RTouch : OVRInput.Controller.LTouch;
            bool controller = !HandsTracked && _rig != null && OVRInput.IsControllerConnected(side);
            bool active = menuOpen && (tip != null || controller);
            if (active && tip != null) _tip.SetPositionAndRotation(tip.position, tip.rotation);
            else if (active)
            {
                var anchor = useRightHand ? _rig.rightControllerAnchor : _rig.leftControllerAnchor;
                _tip.SetPositionAndRotation(anchor.TransformPoint(0, 0, 0.06f), anchor.rotation);
            }
            _poke.gameObject.SetActive(active);
        }
    }
}
namespace SceneGen.App
{
    public sealed class DoubleTap
    {
        private float _first = float.NegativeInfinity, _cooldown;
        public void Reset() { _first = float.NegativeInfinity; }
        public bool Tap(float now)
        {
            if (now < _cooldown || now - _first < 0.12f) return false;
            if (now - _first <= 0.65f)
            {
                Reset();
                _cooldown = now + 0.65f;
                return true;
            }
            _first = now;
            return false;
        }
    }

    /// <summary>Counts pinch starts with a release between them. Tracking must return open.</summary>
    public sealed class DoublePinch
    {
        private readonly DoubleTap _taps = new DoubleTap();
        private bool _wasPinching = true;
        public void Reset() { _taps.Reset(); _wasPinching = true; }
        public bool Update(bool tracked, bool pinching, float now)
        {
            if (!tracked) { Reset(); return false; }
            bool pressed = pinching && !_wasPinching;
            _wasPinching = pinching;
            return pressed && _taps.Tap(now);
        }
    }

}
