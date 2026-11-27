using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.Surfaces;
using SceneGen.Execution;
using SceneGen.SceneState;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SceneGen.App
{
    /// <summary>Meta Ray Interaction components shared by world objects and the menu.</summary>
    [DefaultExecutionOrder(-10)]
    public class ScenePointer : MonoBehaviour
    {
        public static readonly Color Module1Color = new Color(0.35f, 0.72f, 1f);
        public static readonly Color Module2Color = new Color(1f, 0.55f, 0.18f);
        public string TargetId { get; private set; }
        public bool Locked { get; set; }
        public void LockTarget(string id) { TargetId = id; Locked = true; }
        [SerializeField] private RayInteractor controllerRay;
        public RayInteractor Interactor => controllerRay;
        private VirtualSelector _selector;
        private IndexPinchSelector _leftSelector, _rightSelector;
        [SerializeField] private SceneInputRig _inputRig;
        private OVRCameraRig _rig;
        private WorldMenu _menu;
        private Transform _origin;
        private LineRenderer _ray;
        private readonly LineRenderer[] _handRays = new LineRenderer[2];
        private Transform _groundDot;
        private Mesh _groundDotMesh;
        private int _activeHand = -1;
        private Material _material;
        private Material _glow;
        // Skinned meshes are baked each frame so the glow follows their pose.
        private readonly List<Mesh> _bakedGlow = new List<Mesh>();
        private readonly HashSet<Mesh> _smoothed = new HashSet<Mesh>();
        public bool HighlightVisible { get; private set; }
        private enum WristAim { None, Select }
        private WristAim _wristAim;
        private float _wristAimUntil;
        private SceneGenOrchestrator _orchestrator;
        private PointDestinationInput _destination;
        private float _nextScan;
        private string _dismissedTarget;
        private WristHandInput _hands;
        private bool _handTargetPinned;
        private RayInteractor _pinchedHand;
        private float _clearSelectionAt = float.PositiveInfinity;
        // Keep the source hand for destination pointing; never switch hands on tracking loss.
        private int _aimHand = -1;
        public string WristAimHint => _destination != null && _destination.IsTeleporting ? PointDestinationInput.TeleportHint
            : _wristAim == WristAim.Select ? "Point at an object and pinch or press the trigger." : null;

        public void ArmSelection()
        {
            if (Locked || _orchestrator.IsBusy || _orchestrator.IsCapturing || _orchestrator.WorldInputBlocked) return;
            _wristAim = WristAim.Select;
            _wristAimUntil = Time.unscaledTime + 20f;
            _clearSelectionAt = float.PositiveInfinity;
            _orchestrator.ReportLocalStatus(WristAimHint);
        }

        public void CancelWristAim() => _wristAim = WristAim.None;

        public void SelectObject(string id, int hand)
        {
            if (Locked) return;
            TargetId = id;
            _aimHand = hand;
            _handTargetPinned = true;
            _clearSelectionAt = float.PositiveInfinity;
        }

        public string CaptureTarget()
        {
            if (!_handTargetPinned && !Locked && !(_menu?.IsOpen ?? false) && _hands.HandsTracked)
            {
                var ray = ActiveHandRay;
                if (ray != null && ray.Interactable != null && ray.Interactable.GetComponentInParent<AgentVisible>() != null)
                    SelectTarget(ray);
            }
            if (TargetId != null && _aimHand >= 0) _handTargetPinned = true;
            return TargetId;
        }

        public bool TryGetAimRay(out Ray ray)
        {
            ray = default;
            if (_menu != null && _menu.IsOpen) return false;
            if (_aimHand >= 0)
            {
                var interactor = _aimHand == 0 ? _hands.LeftRay : _hands.RightRay;
                if (_activeHand != _aimHand || !_hands.IsIndexPointing(_aimHand) || !interactor.isActiveAndEnabled) return false;
                ray = new Ray(interactor.Origin, interactor.Forward);
                return true;
            }
            if (Interactor == null || !Interactor.enabled) return false;
            ray = new Ray(_origin.position, _origin.forward);
            return true;
        }

        public bool TryGetCurrentAimRay(out Ray aim)
        {
            aim = default;
            if (_menu != null && _menu.IsOpen) return false;
            // Current pointing is independent of the object pinned for an edit.
            var ray = ActiveHandRay;
            if (ray != null && ray.isActiveAndEnabled && _hands.IsIndexPointing(_activeHand))
            {
                aim = new Ray(ray.Origin, ray.Forward);
                return true;
            }
            if (Interactor == null || !Interactor.enabled) return false;
            aim = new Ray(_origin.position, _origin.forward);
            return true;
        }

        private RayInteractor ActiveHandRay => _activeHand == 0 ? _hands.LeftRay : _activeHand == 1 ? _hands.RightRay : null;

        public void SelectPointedTarget() => SelectTarget(Interactor);

        private void SelectTarget(RayInteractor ray)
        {
            if (Locked) return;
            _clearSelectionAt = float.PositiveInfinity;
            var visible = ray.Interactable != null ? ray.Interactable.GetComponentInParent<AgentVisible>() : null;
            TargetId = visible != null ? visible.Id : null;
            _aimHand = ray == _hands.LeftRay ? 0 : ray == _hands.RightRay ? 1 : -1;
            _handTargetPinned = TargetId != null;
            _dismissedTarget = null;
        }

        public void Deselect()
        {
            CancelWristAim();
            if (Locked) return;
            _handTargetPinned = false;
            _dismissedTarget = TargetId;
            TargetId = null;
            _aimHand = -1;
        }

        private void Start()
        {
            _rig = _inputRig.Rig;
            _menu = GetComponent<WorldMenu>();
            _orchestrator = GetComponent<SceneGenOrchestrator>();
            _destination = GetComponent<PointDestinationInput>();
            _hands = _inputRig.Hands;
            _origin = controllerRay.transform;
            _selector = controllerRay.GetComponent<VirtualSelector>();
            _hands.LeftRay.WhenStateChanged += HandleLeftRayState;
            _hands.RightRay.WhenStateChanged += HandleRightRayState;
            _leftSelector = _hands.LeftRay.GetComponentInChildren<IndexPinchSelector>(true);
            _rightSelector = _hands.RightRay.GetComponentInChildren<IndexPinchSelector>(true);
            _leftSelector.WhenSelected += HandleLeftPinch;
            _rightSelector.WhenSelected += HandleRightPinch;
            _hands.VoiceGesture += HandleVoiceGesture;
            _material = new Material(Shader.Find("Sprites/Default"));
            _material.color = Color.white;
            _ray = MakeLine("Pointer", 0.003f);
            _handRays[0] = MakeLine("Left index pointer", 0.0015f);
            _handRays[1] = MakeLine("Right index pointer", 0.0015f);
            BuildGroundDot();
            _glow = new Material(Resources.Load<Material>("SelectionGlow"));
        }

        public static RayInteractable MakeInteractable(Collider collider)
        {
            var surface = collider.gameObject.AddComponent<ColliderSurface>();
            surface.InjectAllColliderSurface(collider);
            var interactable = collider.gameObject.AddComponent<RayInteractable>();
            interactable.InjectAllRayInteractable(surface);
            return interactable;
        }

        private LineRenderer MakeLine(string name, float width)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.sharedMaterial = _material;
            line.startWidth = line.endWidth = width;
            line.useWorldSpace = true;
            return line;
        }

        private void BuildGroundDot()
        {
            // A filled, collider-free surface marker also works on ground with no SDK interactable.
            const int segments = 32;
            var vertices = new Vector3[segments + 1];
            var triangles = new int[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                float angle = i * Mathf.PI * 2 / segments;
                vertices[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0);
                triangles[i * 3] = 0;
                triangles[i * 3 + 1] = i + 1;
                triangles[i * 3 + 2] = (i + 1) % segments + 1;
            }
            _groundDotMesh = new Mesh { name = "Ground pointer dot", vertices = vertices, triangles = triangles };
            _groundDotMesh.RecalculateBounds();
            var go = new GameObject("Ground pointer dot", typeof(MeshFilter), typeof(MeshRenderer));
            _groundDot = go.transform;
            _groundDot.SetParent(transform, false);
            go.GetComponent<MeshFilter>().sharedMesh = _groundDotMesh;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            go.SetActive(false);
        }

        private void Update()
        {
            if (OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.LTouch) ||
                (Keyboard.current?.backspaceKey.wasPressedThisFrame ?? false))
                GetComponent<SceneGenOrchestrator>()?.ClearEditTarget();
            bool menu = _menu != null && _menu.IsOpen;
            if (menu || Locked || _orchestrator.IsBusy || _orchestrator.IsCapturing ||
                _orchestrator.WorldInputBlocked || Time.unscaledTime >= _wristAimUntil) CancelWristAim();
            // Palm menus accept touch only. Rays continue to select world objects when closed.
            bool left = !menu && _hands.IsIndexPointing(0), right = !menu && _hands.IsIndexPointing(1);
            // Keep the first pointing hand. A simultaneous start prefers the right hand.
            // A captured edit stays bound to its source hand, including through tracking loss.
            if (Locked && TargetId != null && _aimHand >= 0)
                _activeHand = (_aimHand == 0 ? left : right) ? _aimHand : -1;
            else if (!(_activeHand == 0 ? left : _activeHand == 1 && right))
                _activeHand = right ? 1 : left ? 0 : -1;
            _hands.LeftRay.gameObject.SetActive(_activeHand == 0);
            _hands.RightRay.gameObject.SetActive(_activeHand == 1);
            bool vr = !(_hands?.HandsTracked ?? false) && OVRInput.IsControllerConnected(OVRInput.Controller.RTouch);
            var camera = _rig != null ? _rig.centerEyeAnchor.GetComponent<Camera>() : Camera.main;
            if (camera == null) return;
            if (vr) _origin.SetPositionAndRotation(_rig.rightHandAnchor.position, _rig.rightHandAnchor.rotation);
            else if (!(_hands?.UsesXR ?? false))
            {
                var ray = camera.ScreenPointToRay(Mouse.current != null ? Mouse.current.position.ReadValue() : new Vector2(Screen.width / 2f, Screen.height / 2f));
                _origin.SetPositionAndRotation(ray.origin, Quaternion.LookRotation(ray.direction));
            }
            // Desktop menus keep the ordinary mouse module; only VR forwards SDK UI clicks.
            bool validInput = !menu && !_hands.HandsTracked && (vr || !_hands.UsesXR);
            Interactor.enabled = validInput;
            if (validInput && _wristAim != WristAim.None &&
                (vr ? OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch)
                    : (Mouse.current?.leftButton.wasPressedThisFrame ?? false)))
                ConfirmWristAim(Interactor);
            if (vr && !_destination.IsTeleporting && _wristAim == WristAim.None && OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch)) _selector.Select();
            else _selector.Unselect();
            if (Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + 0.25f;
                foreach (var visible in SceneObjectRegistry.All)
                    foreach (var collider in visible.GetComponentsInChildren<Collider>())
                        if (collider.GetComponent<RayInteractable>() == null) MakeInteractable(collider);
            }
        }

        private void HandleLeftPinch() => _pinchedHand = _hands.LeftRay;
        private void HandleRightPinch() => _pinchedHand = _hands.RightRay;
        private void HandleVoiceGesture(bool generate)
        {
            CancelWristAim();
            _clearSelectionAt = float.PositiveInfinity;
            _pinchedHand = null;
        }
        private void HandleLeftRayState(InteractorStateChangeArgs state) => HandleHandRayState(_hands.LeftRay, state);
        private void HandleRightRayState(InteractorStateChangeArgs state) => HandleHandRayState(_hands.RightRay, state);

        private void HandleHandRayState(RayInteractor ray, InteractorStateChangeArgs state)
        {
            if (state.NewState == InteractorState.Select && !_destination.IsTeleporting && _wristAim == WristAim.None && !(_menu?.IsOpen ?? false))
                SelectTarget(ray);
        }

        private void ConfirmWristAim(RayInteractor ray)
        {
            if (ray.Interactable == null || ray.Interactable.GetComponentInParent<AgentVisible>() == null) return;
            SelectTarget(ray);
            CancelWristAim();
        }

        private void LateUpdate()
        {
            if (Interactor == null) return;
            bool menu = _menu != null && _menu.IsOpen;
            DrawHandRay(0, _hands.LeftRay, menu);
            DrawHandRay(1, _hands.RightRay, menu);
            _ray.enabled = Interactor.enabled && (!menu || OVRInput.IsControllerConnected(OVRInput.Controller.RTouch));
            _ray.positionCount = 2;
            _ray.SetPosition(0, _origin.position);
            _ray.SetPosition(1, Interactor.End);
            DrawGroundDot(menu);
            if (!menu && !_destination.IsTeleporting && _pinchedHand != null && _pinchedHand.isActiveAndEnabled)
            {
                if (_wristAim != WristAim.None) ConfirmWristAim(_pinchedHand);
                else if (_pinchedHand.Interactable == null) _clearSelectionAt = Time.unscaledTime + 0.7f;
            }
            _pinchedHand = null;
            // Wait for the second voice pinch before clearing an existing edit target.
            if (Time.unscaledTime >= _clearSelectionAt)
            {
                _clearSelectionAt = float.PositiveInfinity;
                if (!Locked && !menu) Deselect();
            }
            if (!Locked && _handTargetPinned && (TargetId == null || !SceneObjectRegistry.Contains(TargetId))) Deselect();
            if (!Locked && !menu && !_destination.IsTeleporting && !_handTargetPinned && Interactor.enabled)
            {
                var visible = Interactor.Interactable != null ? Interactor.Interactable.GetComponentInParent<AgentVisible>() : null;
                var hoveredId = visible != null ? visible.Id : null;
                if (hoveredId != _dismissedTarget) _dismissedTarget = null;
                TargetId = hoveredId != _dismissedTarget ? hoveredId : null;
                _aimHand = -1;
            }
            AgentVisible target = null;
            bool selected = TargetId != null && SceneObjectRegistry.TryGet(TargetId, out target) && target != null;
            HighlightVisible = selected;
            var color = selected && target.AssetUri != null && target.AssetUri.StartsWith("gen://") ? Module2Color : Module1Color;
            _ray.startColor = _ray.endColor = selected ? color : Color.white;
            if (selected) DrawGlow(target, color);
        }

        private void DrawGlow(AgentVisible target, Color color)
        {
            _glow.SetColor("_BaseColor", color);
            int baked = 0;
            foreach (var renderer in target.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled) continue;
                Mesh mesh;
                var matrix = renderer.localToWorldMatrix;
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    if (baked == _bakedGlow.Count) _bakedGlow.Add(new Mesh());
                    mesh = _bakedGlow[baked++];
                    skinned.BakeMesh(mesh, true);
                    matrix = Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                }
                else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
                {
                    mesh = filter.sharedMesh;
                    StoreSmoothNormals(mesh);
                }
                else continue;
                var parameters = new RenderParams(_glow) { layer = renderer.gameObject.layer };
                for (int sub = 0; sub < mesh.subMeshCount; sub++) Graphics.RenderMesh(parameters, mesh, sub, matrix);
            }
        }

        // The halo inflates along normals averaged per position (UV channel 3), so hard edges do not open gaps.
        private void StoreSmoothNormals(Mesh mesh)
        {
            if (!mesh.isReadable || !_smoothed.Add(mesh)) return;
            var vertices = mesh.vertices;
            var normals = mesh.normals;
            if (normals.Length != vertices.Length) return;
            var sums = new Dictionary<Vector3, Vector3>(vertices.Length);
            for (int i = 0; i < vertices.Length; i++) { sums.TryGetValue(vertices[i], out var sum); sums[vertices[i]] = sum + normals[i]; }
            var smooth = new Vector3[vertices.Length];
            for (int i = 0; i < vertices.Length; i++) smooth[i] = sums[vertices[i]].normalized;
            mesh.SetUVs(3, smooth);
        }

        private void DrawHandRay(int index, RayInteractor interactor, bool menu)
        {
            var line = _handRays[index];
            line.enabled = !menu && _activeHand == index && interactor.isActiveAndEnabled && _hands.IsIndexPointing(index);
            if (!line.enabled) return;
            var ray = new Ray(interactor.Origin, interactor.Forward);
            var end = Physics.Raycast(ray, out var hit, 30f, ~0, QueryTriggerInteraction.Ignore) ? hit.point : ray.GetPoint(30f);
            line.positionCount = 2;
            line.SetPosition(0, ray.origin); line.SetPosition(1, end);
            line.startColor = line.endColor = new Color(0.9f, 0.93f, 0.9f, 0.65f);
        }

        private void DrawGroundDot(bool menu)
        {
            _groundDot.gameObject.SetActive(false);
            // The destination ring replaces the dot while a position is being chosen.
            if (menu || _destination.Active != null) return;
            var hand = ActiveHandRay;
            Ray ray;
            if (hand != null && hand.isActiveAndEnabled && _hands.IsIndexPointing(_activeHand))
                ray = new Ray(hand.Origin, hand.Forward);
            else if (Interactor.enabled) ray = new Ray(_origin.position, _origin.forward);
            else return;
            // Like ground pointing, the dot passes through scene objects to the ground.
            if (!Physics.Raycast(ray, out var hit, 30f, 1 << Ground.Layer, QueryTriggerInteraction.Ignore)) return;
            _groundDot.SetPositionAndRotation(hit.point + hit.normal * 0.008f, Quaternion.FromToRotation(Vector3.forward, hit.normal));
            _groundDot.localScale = Vector3.one * Mathf.Clamp(hit.distance * 0.003f, 0.012f, 0.045f);
            _groundDot.gameObject.SetActive(true);
        }

        private void OnDestroy()
        {
            foreach (var mesh in _bakedGlow) Destroy(mesh);
            if (_glow != null) Destroy(_glow);
            if (_hands != null)
            {
                _hands.VoiceGesture -= HandleVoiceGesture;
                if (_hands.LeftRay != null) _hands.LeftRay.WhenStateChanged -= HandleLeftRayState;
                if (_hands.RightRay != null) _hands.RightRay.WhenStateChanged -= HandleRightRayState;
            }
            if (_leftSelector != null) _leftSelector.WhenSelected -= HandleLeftPinch;
            if (_rightSelector != null) _rightSelector.WhenSelected -= HandleRightPinch;
            if (_material != null) Destroy(_material);
            if (_groundDotMesh != null) Destroy(_groundDotMesh);
        }
    }
}
