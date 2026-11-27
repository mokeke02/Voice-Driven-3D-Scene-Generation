using UnityEngine;

namespace SceneGen.App
{
    /// <summary>Filters a hand-mounted panel without inheriting tracking jitter.</summary>
    public sealed class HandPanelMotion
    {
        public Pose Pose { get; private set; }
        public bool Initialized { get; private set; }
        private readonly float _response;
        private readonly float _positionDeadband;

        public HandPanelMotion(float response = 0.12f, float positionDeadband = 0.006f)
        { _response = response; _positionDeadband = positionDeadband; }

        public void Reset(Pose pose) { Pose = pose; Initialized = true; }

        public Pose Follow(Pose target, float seconds)
        {
            if (!Initialized) Reset(target);
            // Limit recovery after a stalled frame and ignore sub-button-size noise.
            float blend = 1f - Mathf.Exp(-Mathf.Clamp(seconds, 0, 0.05f) / _response);
            var position = Pose.position;
            var offset = target.position - position;
            if (offset.magnitude > _positionDeadband)
                position += offset.normalized * (offset.magnitude - _positionDeadband) * blend;
            float angle = Quaternion.Angle(Pose.rotation, target.rotation);
            var rotation = angle <= 1.5f ? Pose.rotation : Quaternion.Slerp(Pose.rotation, target.rotation, blend * (angle - 1.5f) / angle);
            Pose = new Pose(position, rotation);
            return Pose;
        }

        public static Pose MenuTarget(Vector3 wrist, Transform head, float width)
        {
            // The hand supplies position; the head supplies a readable, upright orientation.
            var right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;
            if (right.sqrMagnitude < 0.01f) right = Vector3.right;
            var position = wrist + right * (width * 0.5f + 0.06f) + Vector3.up * 0.08f;
            var fromHead = position - head.position;
            // Preserve hand translation in depth, including close to the viewer.
            var facing = fromHead.sqrMagnitude > 0.0001f ? fromHead : head.forward;
            return new Pose(position, Quaternion.LookRotation(facing, Vector3.up));
        }

        public static Pose ForearmTarget(Vector3 elbow, Vector3 wrist, Vector3 dorsal, bool right)
        {
            var along = (wrist - elbow).normalized;
            var normal = Vector3.ProjectOnPlane(dorsal, along).normalized;
            // Text runs along the arm, readable when either wrist is raised across the chest.
            var textRight = right ? -along : along;
            var rotation = Quaternion.LookRotation(-normal, Vector3.Cross(-normal, textRight));
            return new Pose(Vector3.Lerp(elbow, wrist, 0.55f) + normal * 0.065f, rotation);
        }

        public static Pose ReadableForearmTarget(Pose anchor, Transform head)
        {
            // Keep the arm attachment and text direction, with limited tilt toward the eyes.
            // Visibility still uses the real forearm orientation, not this reading adjustment.
            var facing = Quaternion.LookRotation(anchor.position - head.position, anchor.rotation * Vector3.up);
            return new Pose(anchor.position, Quaternion.RotateTowards(anchor.rotation, facing, 25f));
        }
    }

    /// <summary>Deliberate watch-pose dwell opens feedback; leaving the pose hides it immediately.</summary>
    public sealed class WristPanelVisibility
    {
        public bool Visible { get; private set; }
        public bool IsHolding => _held > 0;
        public const float HoldSeconds = 0.6f;
        private float _held;
        public bool Update(bool enabled, bool tracked, bool facing, float seconds)
        {
            if (!enabled || !tracked || !facing) { Visible = false; _held = 0; return false; }
            _held += Mathf.Clamp(seconds, 0, 0.05f);
            Visible = _held >= HoldSeconds;
            return Visible;
        }
    }
}
