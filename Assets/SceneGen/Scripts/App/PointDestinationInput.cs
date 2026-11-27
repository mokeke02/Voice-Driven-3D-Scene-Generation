using System;
using SceneGen.Execution;
using SceneGen.Interaction;
using SceneGen.SceneState;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>
    /// Collects a ground position from a steady aim, for a move, a new object or a teleport.
    /// A ring marks the aimed ground and fills while the aim holds still.
    /// </summary>
    public sealed class PointDestinationInput : MonoBehaviour
    {
        public const float HoldSeconds = 0.7f;
        public const float HoldRadius = 0.3f;
        public const float TimeoutSeconds = 30f;
        public const string TeleportHint = "Hold your aim on dry ground to teleport. Objects do not block it.";
        private const string MoveHint = "Hold your aim on the ground to move the selected object.";
        private const string PlaceHint = "Hold your aim on the ground to place the new object.";

        /// <summary>The unfinished request, or null.</summary>
        public PointRequest Active => _request != null && !_request.Finished ? _request : null;
        public bool IsTeleporting => Active?.Purpose == PointPurpose.Teleport;
        public event Action<string> StatusChanged;

        private ScenePointer _pointer;
        private ThumbstickLocomotion _movement;
        private EnvironmentController _environment;
        private SceneGenOrchestrator _orchestrator;
        private PointRequest _request;
        private float _deadline;
        private LineRenderer _ring, _progress;
        private Material _material;
        private Vector3 _filtered, _anchor;
        private float _held;
        private bool _hasAnchor;
        private string _status;

        private void Awake()
        {
            _pointer = GetComponent<ScenePointer>();
            _movement = GetComponent<ThumbstickLocomotion>();
            _environment = GetComponent<EnvironmentController>();
            _orchestrator = GetComponent<SceneGenOrchestrator>();
        }

        /// <summary>Starts aiming. Replaces any unfinished request. A move keeps objectId fixed.</summary>
        public PointRequest Begin(PointPurpose purpose, string objectId)
        {
            Cancel("Cancelled by a new request.");
            _request = new PointRequest(purpose, objectId);
            if (_pointer == null || (purpose == PointPurpose.Teleport && _movement == null))
            {
                _request.Cancel("Pointing input is unavailable. Nothing changed.");
                return _request;
            }
            if (purpose == PointPurpose.Move) _pointer.LockTarget(objectId);
            else _pointer.CancelWristAim();
            _deadline = Time.unscaledTime + TimeoutSeconds;
            EnsureMarker();
            ResetHold();
            ShowStatus(Hint(purpose));
            return _request;
        }

        public void Cancel(string reason)
        {
            _request?.Cancel(reason);
            ResetHold();
            HideMarker();
        }

        /// <summary>
        /// Moves the user to stand on the landscape at the point. Scene objects never
        /// block it. False only under water or outside the ground.
        /// </summary>
        public bool TryTeleportTo(Vector3 point)
        {
            if (_movement == null || IsUnderwater(point) || !Ground.TryHeight(point.x, point.z, out _)) return false;
            _movement.MoveHeadOver(point);
            StandOnGround();
            Physics.SyncTransforms();
            return true;
        }

        // Every frame, so the user stands on the landscape at start, after teleports,
        // while walking over hills and after terrain changes. Scene objects never count.
        private void StandOnGround()
        {
            var head = _movement != null ? _movement.HeadPosition : null;
            if (head.HasValue && Ground.TryHeight(head.Value.x, head.Value.z, out float ground))
                _movement.StandOn(ground);
        }

        private void LateUpdate()
        {
            StandOnGround();
            var request = Active;
            if (request == null) { HideMarker(); return; }
            bool teleport = request.Purpose == PointPurpose.Teleport;
            if (_orchestrator.WorldInputBlocked) { Finish("Cancelled while the world changes. Nothing changed."); return; }
            if (Time.unscaledTime >= _deadline)
            {
                Finish(teleport ? "Teleport timed out." : "Destination timed out. Point at the ground and ask again.");
                return;
            }
            if (request.Purpose == PointPurpose.Move && !SceneObjectRegistry.Contains(request.ObjectId))
            {
                Finish("Selected object was removed. Move cancelled.");
                return;
            }
            // A move stays bound to the hand that captured its source.
            bool aiming = request.Purpose == PointPurpose.Move ? _pointer.TryGetAimRay(out var ray) : _pointer.TryGetCurrentAimRay(out ray);
            if (!aiming || !Ground.Raycast(ray, 30f, out var point) || (teleport && IsUnderwater(point)))
            {
                ResetHold();
                HideMarker();
                ShowStatus(Hint(request.Purpose));
                return;
            }
            // Smooth ray jitter before the dwell test. A wider radius at distance
            // accepts the same small angular motion near and far from the user.
            _filtered = !_hasAnchor ? point : Vector3.Lerp(_filtered, point, 1 - Mathf.Exp(-12f * Time.unscaledDeltaTime));
            float tolerance = HoldRadius + Vector3.Distance(ray.origin, point) * 0.015f;
            if (!_hasAnchor || Vector3.Distance(_anchor, _filtered) > tolerance)
            {
                _anchor = _filtered;
                _held = 0;
                _hasAnchor = true;
            }
            else _held += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            ShowStatus(teleport ? TeleportHint : "Aim here briefly to confirm. Small hand movements are OK.");
            DrawMarker(_filtered, _held / HoldSeconds);
            if (_held < HoldSeconds) return;
            // Confirm the visible marker, not an unseen position sampled after it.
            if (teleport && !TryTeleportTo(_filtered))
            {
                ResetHold();
                HideMarker();
                ShowStatus("Aim at dry ground inside the world.");
                return;
            }
            request.Confirm(_filtered);
            HideMarker();
            ShowStatus(request.Purpose == PointPurpose.Move ? "Moving the selected object."
                : request.Purpose == PointPurpose.Place ? "Placing the new object." : "Teleported.");
        }

        private void Finish(string reason)
        {
            Cancel(reason);
            ShowStatus(reason);
        }

        private static string Hint(PointPurpose purpose) =>
            purpose == PointPurpose.Move ? MoveHint : purpose == PointPurpose.Place ? PlaceHint : TeleportHint;

        private bool IsUnderwater(Vector3 point) => _environment != null && _environment.IsUnderwater(point.x, point.z);

        private void ResetHold() { _held = 0; _hasAnchor = false; }

        private void ShowStatus(string status)
        {
            if (_status == status) return;
            _status = status;
            StatusChanged?.Invoke(status);
        }

        private void HideMarker()
        {
            if (_ring == null) return;
            _ring.enabled = _progress.enabled = false;
        }

        private void EnsureMarker()
        {
            if (_ring != null) return;
            _material = new Material(Shader.Find("Sprites/Default"));
            _ring = MakeLine("Destination ring", 0.008f);
            _progress = MakeLine("Destination hold", 0.018f);
            HideMarker();
        }

        private LineRenderer MakeLine(string name, float width)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = _material;
            line.startWidth = line.endWidth = width;
            line.useWorldSpace = true;
            return line;
        }

        private void DrawMarker(Vector3 point, float progress)
        {
            foreach (var line in new[] { _ring, _progress })
            {
                line.enabled = true;
                line.startColor = line.endColor = ScenePointer.Module1Color;
                float fraction = line == _ring ? 1f : Mathf.Clamp01(progress);
                int segments = Mathf.Max(1, Mathf.CeilToInt(48 * fraction));
                line.positionCount = segments + 1;
                for (int i = 0; i <= segments; i++)
                {
                    float angle = 2 * Mathf.PI * fraction * i / segments;
                    line.SetPosition(i, point + new Vector3(Mathf.Sin(angle) * HoldRadius, 0.025f, Mathf.Cos(angle) * HoldRadius));
                }
            }
        }

        private void OnDisable() => Cancel("Pointing stopped. Nothing changed.");
        private void OnDestroy() { Cancel("Pointing stopped. Nothing changed."); if (_material != null) Destroy(_material); }
    }
}
