using UnityEngine;
using UnityEngine.InputSystem;

namespace SceneGen.Interaction
{
    /// <summary>
    /// Smooth locomotion on the left thumbstick, snap turning on the right one.
    /// Movement is relative to where the user looks and flattened to the ground
    /// plane, so pushing the stick forward always walks toward the horizon they
    /// face. The rig root moves rather than the head: head tracking is written
    /// under TrackingSpace every frame, so moving the head transform would fight
    /// the tracking data. WASD and the arrow keys are a desk-testing fallback,
    /// the same idea as the space key in PushToTalkController.
    /// Snap turning rather than stick turning because continuous rotation is the
    /// main driver of simulator sickness, and the study measures SSQ.
    /// </summary>
    public class ThumbstickLocomotion : MonoBehaviour
    {
        [Tooltip("Found automatically when left empty.")]
        [SerializeField] private OVRCameraRig cameraRig;
        [Tooltip("Meters per second. Walking pace keeps long sessions comfortable.")]
        [SerializeField] private float moveSpeed = 2.0f;
        [Tooltip("Stick travel below this is ignored, so a resting thumb does not drift.")]
        [SerializeField] private float deadzone = 0.2f;
        [SerializeField] private bool enableSnapTurn = true;
        [SerializeField] private float snapTurnDegrees = 30f;

        // One flick of the stick is one turn: re-armed only after it returns to centre.
        private bool _turnArmed = true;

        public float MoveSpeed { get => moveSpeed; set => moveSpeed = Mathf.Clamp(value, 0f, 2f); }
        public bool SnapTurnEnabled { get => enableSnapTurn; set => enableSnapTurn = value; }

        // Desk testing has no tracked head, so the view uses a standing eye height.
        private const float DesktopEyeHeight = 1.6f;

        public Vector3? HeadPosition => cameraRig != null && cameraRig.centerEyeAnchor != null ? cameraRig.centerEyeAnchor.position : (Vector3?)null;

        /// <summary>Moves the rig horizontally so the head is above the point.</summary>
        public void MoveHeadOver(Vector3 point)
        {
            if (cameraRig == null) return;
            var head = cameraRig.centerEyeAnchor.position;
            cameraRig.transform.position += new Vector3(point.x - head.x, 0f, point.z - head.z);
        }

        /// <summary>
        /// Puts the user's floor at the ground height. Floor-level tracking makes the
        /// tracking space origin the physical floor; without a headset the eye is
        /// placed at a standing height instead.
        /// </summary>
        public void StandOn(float ground)
        {
            if (cameraRig == null) return;
            float floor = UnityEngine.XR.XRSettings.isDeviceActive ? cameraRig.trackingSpace.position.y
                : cameraRig.centerEyeAnchor.position.y - DesktopEyeHeight;
            if (Mathf.Abs(ground - floor) > 0.001f) cameraRig.transform.position += Vector3.up * (ground - floor);
        }

        private void Awake()
        {
            if (cameraRig == null) cameraRig = FindAnyObjectByType<OVRCameraRig>();
            if (cameraRig == null)
            {
                Debug.LogWarning("[ThumbstickLocomotion] No OVRCameraRig found, locomotion is off");
            }
        }

        private void Update()
        {
            if (cameraRig == null || cameraRig.centerEyeAnchor == null) return;
            Move();
            if (enableSnapTurn) SnapTurn();
        }

        private void Move()
        {
            Vector2 stick = OVRInput.Get(
                OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.LTouch);

            var keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) stick.y = 1f;
                if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) stick.y = -1f;
                if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) stick.x = 1f;
                if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) stick.x = -1f;
            }

            if (stick.magnitude < deadzone) return;

            // Same flattening as SceneSnapshotExporter, so moving and the agent's
            // direction words agree on what forward means.
            Transform head = cameraRig.centerEyeAnchor;
            Vector3 forward = head.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            // Clamped so a diagonal on the keyboard is not faster than a straight line.
            Vector3 direction = Vector3.ClampMagnitude(forward * stick.y + right * stick.x, 1f);
            cameraRig.transform.position += direction * (moveSpeed * Time.deltaTime);
        }

        private void SnapTurn()
        {
            float x = OVRInput.Get(
                OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch).x;

            if (!_turnArmed)
            {
                if (Mathf.Abs(x) < deadzone) _turnArmed = true;
                return;
            }
            if (Mathf.Abs(x) < 0.7f) return;

            _turnArmed = false;
            // Rotate around the head, not the rig origin, or a user standing away
            // from the origin swings sideways instead of turning in place.
            cameraRig.transform.RotateAround(
                cameraRig.centerEyeAnchor.position, Vector3.up, Mathf.Sign(x) * snapTurnDegrees);
        }
    }
}
