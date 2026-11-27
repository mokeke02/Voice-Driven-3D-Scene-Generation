using Oculus.Interaction;
using UnityEngine;
using UnityEngine.InputSystem.UI;

namespace SceneGen.App
{
    /// <summary>Connects the scene's tracking rig and selects the active UI input module.</summary>
    [DefaultExecutionOrder(-100)]
    public sealed class SceneInputRig : MonoBehaviour
    {
        [SerializeField] private OVRCameraRig rig;
        [SerializeField] private WristHandInput hands;
        [SerializeField] private PointableCanvasModule xrInput;
        [SerializeField] private InputSystemUIInputModule desktopInput;

        public OVRCameraRig Rig => rig;
        public WristHandInput Hands => hands;

        private bool _menuOpen;
        private bool _xrMenuInput;

        private void Start()
        {
            hands.Initialize(rig);
        }

        public void PrepareDesktopView()
        {
#if UNITY_EDITOR
            if (rig != null)
            {
                rig.centerEyeAnchor.GetComponent<Camera>().fieldOfView = 60f;
            }
#endif
        }

        public void SetMenuOpen(bool open)
        {
            _menuOpen = open;
            ApplyModules(hands.UsesXR);
        }

        private void Update()
        {
            bool xr = hands.UsesXR;
            if (xr != _xrMenuInput) ApplyModules(xr);
        }

        private void OnEnable() => ApplyModules(hands.UsesXR);

        private void OnDisable()
        {
            if (xrInput != null) xrInput.enabled = false;
            if (desktopInput != null) desktopInput.enabled = false;
        }

        private void ApplyModules(bool xr)
        {
            _xrMenuInput = xr;
            if (xr)
            {
                desktopInput.enabled = false;
                xrInput.enabled = true;
            }
            else
            {
                xrInput.enabled = false;
                desktopInput.enabled = _menuOpen;
            }
        }
    }
}
