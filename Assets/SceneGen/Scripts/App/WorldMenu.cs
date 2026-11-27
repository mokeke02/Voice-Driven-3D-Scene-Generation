using System;
using System.Collections;
using System.IO;
using SceneGen.Interaction;
using SceneGen.Execution;
using SceneGen.Transport;
using SceneGen.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SceneGen.App
{
    /// <summary>Explicitly opened menu that smoothly follows the left hand.</summary>
    [DefaultExecutionOrder(21000)] // Read hand poses after the interaction SDK updates them.
    public partial class WorldMenu : MonoBehaviour
    {
        public bool IsOpen => _canvas != null && _canvas.gameObject.activeSelf;
        [SerializeField] private Canvas _canvas;
        [SerializeField] private SceneInputRig _inputRig;
        private RectTransform _content;
        private TMP_Text _status;
        private TMP_Text _worldMessage;
        private TMP_Text _closeLabel;
        private Button _selectedObjectActions;
        private Button _plannerButton, _plannerModelButton, _plannerEffortButton, _imageModelButton;
        private Button _plannerDefaultButton;
        private Button _microphoneButton;
        private Button _meshModelButton, _meshResolutionButton, _meshLoadButton;
        private Button _meshDownloadButton;
        private TMP_Text _meshFileStatus;
        private WorldSession _worlds;
        private PushToTalkController _talk;
        private ThumbstickLocomotion _movement;
        private SpeechTranscriptDisplay _transcript;
        private AgentConnection _connection;
        private OVRCameraRig _rig;
        [SerializeField] private Button[] _tabs = new Button[4];
        private LiveVoiceController _voice;
        private TMP_Text _voiceStatus, _voiceUser, _voiceAssistant;
        private Button _voiceStart, _voiceMute;
        private TMP_InputField _voiceTestInput;
        private string _textDraft = "";
        private Button _sendText;
        private int _manualPage;
        private string _page;
        private int _providerCatalogRevision;
        private bool _showingGeneration;
        private bool _showingGenerationOutcome;
        private Texture2D _keyTexture;
        private Sprite _keySprite;
        private SceneGenOrchestrator _orchestrator;
        private CachedFocusObjectGenerator _generator;
        private TMP_Text _serviceStatus;
        private TMP_Text _imageServiceStatus;
#if UNITY_EDITOR
        private TMP_Text _localServiceStatus;
        private TMP_Text _serviceActionStatus;
        private Button _startService;
        private Button _stopService;
#endif
        private TMP_Text _offerText;
        private Button _offerButton;
        private TMP_Text _generationStatus;
        private TMP_Text _generationPrompt;
        private TMP_Text _generationOutcome;
        private Button _generationRecovery;
        private RawImage _previewImage;
        private Texture2D _previewTexture;
        private byte[] _previewBytes;
        private Button _retryImage;
        private Button _changeImage;
        private Button _cancelGeneration;
        private int _worldPage;
        private bool _logsVisible, _controlsVisible;
        public bool LogsVisible => _logsVisible;
        public bool ControlsVisible => _controlsVisible;
        private bool _talkWasEnabled;
        private bool _movementWasEnabled;
        private WristHandInput _hands;
        private Canvas _leftCanvas, _rightCanvas;
        private readonly HandPanelMotion _menuMotion = new HandPanelMotion();
        private readonly HandPanelMotion[] _wristMotion = { new HandPanelMotion(0.08f, 0.003f), new HandPanelMotion(0.08f, 0.003f) };
        private readonly WristPanelVisibility[] _wristVisibility = { new WristPanelVisibility(), new WristPanelVisibility() };
        private Button _backSettings;
        private TMP_Text _microphoneStatus;
        private SceneGen.Speech.WhisperDictationService _speech;
        private bool _liveMode;
        public Vector3 PanelPosition => _canvas.transform.position;
        private static readonly Color Ink = new Color(0.91f, 0.93f, 0.89f);
        private static readonly Color Panel = new Color(0.065f, 0.085f, 0.08f);
        private static readonly Color ButtonColor = new Color(0.16f, 0.21f, 0.19f);

        private IEnumerator Start()
        {
            _worlds = GetComponent<WorldSession>();
            _orchestrator = GetComponent<SceneGenOrchestrator>();
            _generator = GetComponent<CachedFocusObjectGenerator>();
            _connection = GetComponent<AgentConnection>();
            _voice = GetComponent<LiveVoiceController>();
            _talk = GetComponent<PushToTalkController>();
            _speech = GetComponent<SceneGen.Speech.WhisperDictationService>();
            _movement = GetComponent<ThumbstickLocomotion>();
            _transcript = FindFirstObjectByType<SpeechTranscriptDisplay>();
            _rig = _inputRig.Rig;
            _hands = _inputRig.Hands;
            _hands.VoiceGesture += HandleVoiceGesture;
            _liveMode = PlayerPrefs.GetInt("SceneGen.LiveMode", 0) != 0;
            _speech?.SetMicrophoneReady(!_liveMode);
            _controlsVisible = PlayerPrefs.GetInt("SceneGen.LeftWristControls", 1) != 0;
            _logsVisible = PlayerPrefs.GetInt("SceneGen.WristLogs", 1) != 0;
            if (_movement != null)
            {
                _movement.MoveSpeed = PlayerPrefs.GetFloat("SceneGen.MoveSpeed", 2f);
                _movement.SnapTurnEnabled = PlayerPrefs.GetInt("SceneGen.SnapTurn", 1) != 0;
            }
            _library = GetComponent<ObjectLibraryController>();
            BuildWristFeedback();
            BuildRecordingFeedback();
            Build();
            _talkWasEnabled = _talk != null && _talk.enabled;
            _movementWasEnabled = _movement != null && _movement.enabled;
            // Allow the XR runtime to report its first tracked frame before choosing desktop mode.
            yield return null;
            if (!_hands.UsesXR)
            {
                _inputRig.PrepareDesktopView();
                SetOpen(true);
            }
        }

        private void Build()
        {
            _canvas.worldCamera = _rig != null ? _rig.centerEyeAnchor.GetComponent<Camera>() : Camera.main;
            var rect = (RectTransform)_canvas.transform;
            Label(rect, "Scene studio", -475, 530, 600, 90, 56);
            _voiceStart = AddButton(rect, "Record request", 75, 530, 450, () =>
            {
                if (!_liveMode) ToggleRecording(false);
                else if (_voice.IsActive) _voice.StopVoice(); else _voice.StartVoice();
            });
            _voiceMute = AddButton(rect, "Record new object", 550, 530, 450, () =>
            { if (_liveMode) _voice.ToggleMute(); else if (_talk.IsHeld) _orchestrator.CancelRecordedRequest(); else ToggleRecording(true); });
            _voiceStart.GetComponentInChildren<TMP_Text>().fontSize = 32;
            _voiceMute.GetComponentInChildren<TMP_Text>().fontSize = 30;
            _status = Label(rect, "", 160, 445, 1250, 70, 28);
            _status.textWrappingMode = TextWrappingModes.NoWrap;
            _status.overflowMode = TextOverflowModes.Ellipsis;
            _backSettings = AddButton(rect, "Back", -665, 445, 230, () => ShowPage(_page == "Planner" ? "Models" : "Settings"));
            string[] pages = { "Create", "Library", "Worlds", "Settings" };
            _tabs = new Button[pages.Length];
            for (int i = 0; i < pages.Length; i++)
            {
                string page = pages[i];
                _tabs[i] = AddButton(rect, page, -585 + i * 390, 340, 365, () => ShowPage(page));
                var tabLabel = _tabs[i].GetComponentInChildren<TMP_Text>();
                tabLabel.fontSize = 34;
                tabLabel.textWrappingMode = TextWrappingModes.NoWrap;
            }
            _content = MakeRect(rect, "Page", 0, -20, 1550, 570);
            var close = AddButton(rect, "Return to world", -360, -535, 830, () => SetOpen(false));
            _closeLabel = close.GetComponentInChildren<TMP_Text>();
            _selectedObjectActions = AddButton(rect, "Selected object", 460, -535, 630, () => ShowPage("ObjectActions"));

            ShowPage("Create");
        }

        private void Update()
        {
            if (_canvas == null) return;
            RefreshCamera();
            RefreshWristFeedback();
            // Meta maps its left palm-facing index tap to Start, including hand tracking.
            if (OVRInput.GetDown(OVRInput.Button.Start, OVRInput.Controller.LHand | OVRInput.Controller.LTouch) ||
                OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.LTouch) ||
                (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame))
                SetOpen(!IsOpen);
            if (!IsOpen) return;
            if ((_page == "Models" || _page == "Planner") && _providerCatalogRevision != CachedFocusObjectGenerator.ImageChoicesRevision)
                ShowPage(_page);
            bool vr = _hands.UsesXR;
            RefreshLibraryControls();
            // Meta's module processes pointers but does not forward keyboard updates to TMP fields.
            if (vr && _voiceTestInput != null && _voiceTestInput.isFocused)
                _voiceTestInput.OnUpdateSelected(new BaseEventData(EventSystem.current));
            bool canChangePlanner = CanChangePlanner;
            if (_plannerButton != null) _plannerButton.interactable = canChangePlanner && SessionSelection.CanCycleProvider;
            if (_plannerModelButton != null) _plannerModelButton.interactable = canChangePlanner && SessionSelection.CanCycleModel;
            if (_plannerEffortButton != null) _plannerEffortButton.interactable = canChangePlanner && SessionSelection.CanCycleEffort;
            if (_plannerDefaultButton != null) _plannerDefaultButton.interactable = canChangePlanner && SessionSelection.HasPlannerOverride;
            if (_imageModelButton != null) _imageModelButton.interactable = canChangePlanner;
            bool canLoadMesh = !_generator.IsLoadingMesh && !_generator.IsDownloadingMesh &&
                (_generator.ActiveGeneration == null || _generator.ActiveGeneration.Finished);
            if (_meshModelButton != null) _meshModelButton.interactable = canLoadMesh;
            if (_meshResolutionButton != null) _meshResolutionButton.interactable = canLoadMesh;
            if (_meshDownloadButton != null) _meshDownloadButton.interactable = canLoadMesh && _generator.CanDownloadMesh;
            if (_meshFileStatus != null)
            {
                string resolutionLabel = _generator.SelectedMeshResolution is int resolution ? $"3D resolution: {resolution}\n" : "";
                _meshFileStatus.text = resolutionLabel + _generator.MeshDownloadStatus;
            }
            if (_meshLoadButton != null)
            {
                _meshLoadButton.interactable = canLoadMesh && _generator.SelectedMeshDownloaded == true;
                _meshLoadButton.GetComponentInChildren<TMP_Text>().text = _generator.IsLoadingMesh ? "Loading model..." : _generator.MeshLoadFailed ? "Retry model load" : "Load selected 3D model";
            }
            if (_microphoneButton != null) _microphoneButton.interactable = !_voice.IsActive && !_orchestrator.IsCapturing;
            if (_microphoneStatus != null) _microphoneStatus.text = _speech.MicrophoneStatus;
            bool canType = !_voice.IsActive && !_orchestrator.IsBusy && !_orchestrator.IsCapturing;
            if (_voiceTestInput != null) _voiceTestInput.interactable = canType;
            if (_sendText != null) _sendText.interactable = canType && _connection.IsConnected && !string.IsNullOrWhiteSpace(_voiceTestInput.text);
            if (_voiceStatus != null)
            {
                _voiceStatus.text = _orchestrator.AwaitingImageChange ? _orchestrator.StatusText : "Record request: create or edit the scene.\nRecord new object: generate a custom model.";
            }
            if (_voiceUser != null)
            {
                _voiceUser.text = "You: " + _voice.UserCaption;
                _voiceAssistant.text = "Assistant: " + _voice.AssistantCaption;
            }
            _voiceStart.GetComponentInChildren<TMP_Text>().text = _liveMode ? (_voice.IsActive ? "Stop voice" : "Start GPT Live") : _talk.IsHeld ? "Stop and send" : "Record request";
            _voiceStart.interactable = _voice.IsActive || _talk.IsHeld || (!_orchestrator.IsBusy && !_orchestrator.IsCapturing);
            if (!_liveMode && !_talk.IsHeld && !_speech.MicrophoneReady) _voiceStart.interactable = false;
            _voiceMute.interactable = _liveMode ? _voice.IsReady : _talk.IsHeld || (!_orchestrator.IsBusy && !_orchestrator.IsCapturing);
            if (!_liveMode && !_talk.IsHeld && !_speech.MicrophoneReady) _voiceMute.interactable = false;
            _voiceMute.GetComponentInChildren<TMP_Text>().text = _liveMode ? (_voice.IsMuted ? "Unmute microphone" : "Mute microphone") : _talk.IsHeld ? "Cancel recording" : "Record new object";
            _voiceStart.image.color = !_liveMode && _talk.IsHeld && _talk.CurrentModule != "generate" ? ScenePointer.Module1Color * 0.55f : ButtonColor;
            _voiceMute.image.color = !_liveMode && _talk.IsHeld && _talk.CurrentModule == "generate" ? ScenePointer.Module2Color * 0.55f : ButtonColor;
            _selectedObjectActions.gameObject.SetActive(!vr);
            _selectedObjectActions.interactable = GetComponent<ScenePointer>().TargetId != null;
            _status.text = _connection.IsConnected ? "Agent connected" : "Agent offline, retrying";
            if (!vr) _status.text += "    |    " + (_liveMode ? _voice.Status : _orchestrator.StatusText);
            if (_worldMessage != null) _worldMessage.text = _worlds.Message;
            if (_serviceStatus != null) _serviceStatus.text = _generator.ServiceStatus;
            if (_imageServiceStatus != null) _imageServiceStatus.text = _generator.ImageServiceStatus;
#if UNITY_EDITOR
            if (_localServiceStatus != null) _localServiceStatus.text = EditorDemoServices.LocalStatus;
            if (_serviceActionStatus != null) _serviceActionStatus.text = EditorDemoServices.ActionStatus;
            if (_startService != null) _startService.interactable = !EditorDemoServices.LocalActionRunning;
            if (_stopService != null) _stopService.interactable = !EditorDemoServices.LocalActionRunning;
#endif
            if (_offerText != null)
            {
                _offerText.text = _orchestrator.PendingGeneration != null
                    ? "Missing from the catalog: " + _orchestrator.PendingGeneration.Description : _orchestrator.StatusText;
                _offerText.gameObject.SetActive(_orchestrator.PendingGeneration != null || (!vr && _generationOutcome == null));
            }
            if (_offerButton != null) _offerButton.gameObject.SetActive(_orchestrator.PendingGeneration != null);
            if (_generationRecovery != null) _generationRecovery.gameObject.SetActive(_orchestrator.PendingGeneration == null &&
                _generator.ActiveGeneration?.Finished == true && !_generator.ActiveGeneration.Cancelled && !string.IsNullOrEmpty(_generator.LastError));
            _closeLabel.text = _worlds.IsWorking ? "Loading world..." : "Return to world";
            var progress = _generator.ActiveGeneration;
            bool showGeneration = progress != null && !progress.Finished && !_orchestrator.AwaitingImageChange;
            if (_page == "Create" && (showGeneration != _showingGeneration ||
                (progress?.Finished == true) != _showingGenerationOutcome)) ShowPage("Create");
            if (_generationPrompt != null) _generationPrompt.text = progress?.Prompt;
            if (_generationStatus != null) _generationStatus.text = progress != null
                ? progress.Status : "No object is being generated. Hold B to describe a new object.";
            if (_generationOutcome != null) _generationOutcome.text = "Last generation: " + progress?.Status;
            bool canRevise = progress != null && progress.AwaitingReview && !progress.Cancelled;
            if (_retryImage != null) _retryImage.interactable = canRevise;
            if (_changeImage != null) _changeImage.interactable = canRevise;
            if (_cancelGeneration != null) _cancelGeneration.interactable = progress != null && progress.CanCancel;
            if (_previewImage != null && progress?.Image != null && _previewBytes != progress.Image)
            {
                _previewBytes = progress.Image;
                if (_previewTexture != null) Destroy(_previewTexture);
                _previewTexture = new Texture2D(2, 2);
                _previewTexture.LoadImage(_previewBytes);
                _previewImage.texture = _previewTexture;
                _previewImage.color = Color.white;
            }
        }

        private void HandleVoiceGesture(bool generate)
        {
            if (!_liveMode && _talk != null && _talk.isActiveAndEnabled && !(_voiceTestInput?.isFocused ?? false))
                ToggleRecording(generate);
        }

        private void ToggleRecording(bool generate)
        {
            _talk.ToggleRecording(generate);
            if (_talk.IsHeld) SetOpen(false);
        }

        public void SetOpen(bool open)
        {
            if (_canvas == null) return;
            RefreshCamera();
            if (open && !IsOpen)
            {
                _talkWasEnabled = _talk != null && _talk.enabled;
                _movementWasEnabled = _movement != null && _movement.enabled;
                Transform head = _rig != null ? _rig.centerEyeAnchor : _canvas.worldCamera.transform;
                if (_hands.TryWrist(false, out var pose))
                {
                    AttachToHand(pose, head, true);
                }
                else
                {
                    Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                    if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
                    _canvas.transform.localScale = Vector3.one * (_hands.UsesXR ? 0.00025f : 0.001f);
                    _canvas.transform.SetPositionAndRotation(head.position + forward * (_hands.UsesXR ? 0.55f : 2f), Quaternion.LookRotation(forward));
                    _menuMotion.Reset(new Pose(_canvas.transform.position, _canvas.transform.rotation));
                }
            }
            _canvas.gameObject.SetActive(open);
            _inputRig.SetMenuOpen(open);
            if (_talk != null) _talk.enabled = _talkWasEnabled;
            if (_movement != null) _movement.enabled = !open && _movementWasEnabled;
        }

        private void AttachToHand(Pose wrist, Transform head, bool reset = false)
        {
            _canvas.transform.localScale = Vector3.one * 0.00025f;
            float width = ((RectTransform)_canvas.transform).rect.width * _canvas.transform.localScale.x;
            var target = HandPanelMotion.MenuTarget(wrist.position, head, width);
            if (reset) _menuMotion.Reset(target);
            var pose = _menuMotion.Follow(target, Time.unscaledDeltaTime);
            _canvas.transform.SetPositionAndRotation(pose.position, pose.rotation);
        }

        public void ToggleLogs()
        {
            _logsVisible = !_logsVisible;
            PlayerPrefs.SetInt("SceneGen.WristLogs", _logsVisible ? 1 : 0);
            PlayerPrefs.Save();
            if (!_logsVisible && _rightCanvas != null) _rightCanvas.gameObject.SetActive(false);
        }

        public void ToggleControls()
        {
            _controlsVisible = !_controlsVisible;
            PlayerPrefs.SetInt("SceneGen.LeftWristControls", _controlsVisible ? 1 : 0);
            PlayerPrefs.Save();
            if (!_controlsVisible && _leftCanvas != null) _leftCanvas.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (_hands == null || _canvas == null) return;
            var head = _rig != null ? _rig.centerEyeAnchor : _canvas.worldCamera?.transform;
            if (head == null) return;
            if (_recordingCanvas.gameObject.activeSelf)
                _recordingCanvas.transform.SetPositionAndRotation(head.position + head.forward * 0.95f - head.up * 0.32f, head.rotation);
            // Explicit opening owns visibility. Lost tracking holds the last panel pose.
            if (IsOpen && _hands.TryWrist(false, out var left))
                AttachToHand(left, head);
            UpdateWristPanel(0, _leftCanvas, _controlsVisible && !IsOpen, head);
            UpdateWristPanel(1, _rightCanvas, _logsVisible && !IsOpen, head);
            bool leftWrist = _leftCanvas.gameObject.activeSelf;
            bool rightWrist = _rightCanvas.gameObject.activeSelf;
            _hands.UpdatePoke(IsOpen || leftWrist || rightWrist, IsOpen || leftWrist);
        }

        private void UpdateWristPanel(int index, Canvas canvas, bool enabled, Transform head)
        {
            bool tracked = _hands.TryForearmPanel(index == 1, out var target);
            var visibility = _wristVisibility[index];
            bool facing = tracked && WristHandInput.FacingHead(target, head, visibility.IsHolding);
            bool wasVisible = visibility.Visible;
            bool visible = visibility.Update(enabled, tracked, facing, Time.unscaledDeltaTime);
            if (tracked)
            {
                target = HandPanelMotion.ReadableForearmTarget(target, head);
                var motion = _wristMotion[index];
                if (!wasVisible) motion.Reset(target);
                var pose = motion.Follow(target, Time.unscaledDeltaTime);
                canvas.transform.SetPositionAndRotation(pose.position, pose.rotation);
            }
            canvas.gameObject.SetActive(visible);
        }

        private void RefreshCamera()
        {
            // XR session changes can replace the camera component on the eye anchor.
            if (_canvas.worldCamera == null)
                _canvas.worldCamera = _rig != null ? _rig.centerEyeAnchor.GetComponent<Camera>() : Camera.main;
            if (_leftCanvas != null) _leftCanvas.worldCamera = _canvas.worldCamera;
            if (_rightCanvas != null) _rightCanvas.worldCamera = _canvas.worldCamera;
            if (_recordingCanvas != null) _recordingCanvas.worldCamera = _canvas.worldCamera;
        }

        public void ShowPage(string page)
        {
            if (_voiceTestInput != null) _textDraft = _voiceTestInput.text;
            _page = page;
            bool settingsChild = page == "Audio" || page == "Comfort" || page == "Models" || page == "Planner" || page == "Services" || page == "Help" || page == "Manual";
            _backSettings.gameObject.SetActive(settingsChild);
            ResetLibraryControls();
            _microphoneStatus = null;
            foreach (var tab in _tabs)
                tab.image.color = (tab.name == page || (settingsChild && tab.name == "Settings") ||
                    (tab.name == "Library" && (page == "LibraryAsset" || page == "LibraryDelete"))) ? new Color(0.27f, 0.37f, 0.31f) : ButtonColor;
            foreach (Transform child in _content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            _worldMessage = null;
            _plannerButton = _plannerModelButton = _plannerEffortButton = _plannerDefaultButton = _imageModelButton = null;
            _meshModelButton = _meshResolutionButton = _meshLoadButton = null;
            _meshDownloadButton = null;
            _meshFileStatus = null;
            _microphoneButton = null;
            _voiceStatus = _voiceUser = _voiceAssistant = null;
            _voiceTestInput = null;
            _sendText = null;
            _serviceStatus = null;
#if UNITY_EDITOR
            _localServiceStatus = null;
#endif
            _offerText = null;
            _offerButton = null;
            _generationStatus = null;
            _generationPrompt = null;
            _generationOutcome = null;
            _generationRecovery = null;
            _previewImage = null;
            _previewBytes = null;
            _retryImage = _changeImage = _cancelGeneration = null;
            switch (page)
            {
                case "Worlds": BuildWorlds(); break;
                case "ObjectActions": BuildObjectActions(); break;
                case "Library": BuildLibrary(); break;
                case "LibraryAsset": BuildLibraryAsset(); break;
                case "LibraryDelete": BuildLibraryDelete(); break;
                case "Variant": BuildVariant(); break;
                case "Settings": BuildSettings(); break;
                case "Audio": BuildAudio(); break;
                case "Comfort": BuildComfort(); break;
                case "Models": BuildModels(); break;
                case "Planner": BuildPlanner(); break;
                case "Services": BuildServices(); break;
                case "Manual": case "Help": BuildManual(); break;
                default: BuildCreate(); break;
            }
        }

        private void BuildCreate()
        {
            var progress = _generator.ActiveGeneration;
            _showingGeneration = progress != null && !progress.Finished && !_orchestrator.AwaitingImageChange;
            _showingGenerationOutcome = progress?.Finished == true;
            if (_showingGeneration)
            {
                Label(_content, progress.IsReplacement ? "Replacing the selected object" : "Generating an object", 0, 245, 1500, 80, 54).color = ScenePointer.Module2Color;
                _previewImage = MakeRect(_content, "Source image preview", -535, -25, 400, 400).gameObject.AddComponent<RawImage>();
                _previewImage.color = new Color(0.18f, 0.22f, 0.2f);
                _previewImage.raycastTarget = false;
                if (!_hands.UsesXR)
                {
                    _generationPrompt = Label(_content, progress.Prompt, 255, 150, 950, 135, 38);
                    _generationStatus = Label(_content, progress.Status, 255, 10, 950, 140, 38);
                }
                else Label(_content, "Raise your right wrist for progress.", 255, 85, 950, 90, 38);
                Label(_content, progress.IsReplacement
                    ? "The original stays in the scene until the new model is ready. Regenerating the image restarts this attempt."
                    : "The preview shows the current image. Regenerating the image restarts this attempt.", 255, -145, 950, 150, 34);
                _retryImage = AddButton(_content, "Regenerate image", -510, -330, 480, () => _generator.ActiveGeneration?.Retry());
                _changeImage = AddButton(_content, "Change description", 0, -330, 480, () =>
                {
                    _orchestrator.RequestImageChange();
                    SetOpen(false);
                });
                _cancelGeneration = AddButton(_content, progress.IsReplacement ? "Cancel replacement" : "Cancel generation", 510, -330, 480, () => _generator.ActiveGeneration?.Cancel());
                return;
            }
            BuildInput();
        }

        private void BuildWorlds()
        {
            AddButton(_content, "Save a copy", -400, 220, 700, () => { _worlds.SaveCopy(); ShowPage("Worlds"); });
            AddButton(_content, "New empty world", 400, 220, 700, () => { _worlds.NewWorld(); ShowPage("Worlds"); });
            var files = _worlds.ListWorlds();
            int pages = Mathf.Max(1, (files.Length + 1) / 2);
            _worldPage = Mathf.Clamp(_worldPage, 0, pages - 1);
            for (int i = 0; i < 2 && _worldPage * 2 + i < files.Length; i++)
            {
                string path = files[_worldPage * 2 + i];
                AddButton(_content, "Open " + Path.GetFileNameWithoutExtension(path), 0, 60 - i * 150, 1500,
                    () => _worlds.LoadWorld(path));
            }
            if (files.Length == 0) Label(_content, "No saved worlds yet.", 0, 30, 1500, 100, 44);
            if (pages > 1)
            {
                AddButton(_content, "Previous", -550, -240, 380, () => { _worldPage = (_worldPage + pages - 1) % pages; ShowPage("Worlds"); });
                Label(_content, $"{_worldPage + 1} / {pages}", 0, -240, 300, 80, 40);
                AddButton(_content, "Next", 550, -240, 380, () => { _worldPage = (_worldPage + 1) % pages; ShowPage("Worlds"); });
            }
            _worldMessage = Label(_content, _worlds.Message, 0, -380, 1500, 100, 38);
        }

        private void BuildSettings()
        {
            Label(_content, "Settings", 0, 265, 1500, 80, 48);
            AddButton(_content, "Audio and voice", -380, 120, 720, () => ShowPage("Audio"));
            AddButton(_content, "Movement and display", 380, 120, 720, () => ShowPage("Comfort"));
            AddButton(_content, "AI models", -380, -30, 720, () => ShowPage("Models"));
            AddButton(_content, "Connections", 380, -30, 720, () => ShowPage("Services"));
            AddButton(_content, "Controls and help", 0, -190, 1480, () => ShowPage("Help"));
            Label(_content, "Face your left palm toward you, then tap Meta's menu button.", 0, -325, 1500, 100, 34);
        }

        private void BuildModels()
        {
            _providerCatalogRevision = CachedFocusObjectGenerator.ImageChoicesRevision;
            _generator.CheckService();
            Label(_content, "AI models", 0, 270, 1500, 75, 46);
            string planner = SessionSelection.ModelLabel + (SessionSelection.HasEfforts ? " / " + SessionSelection.EffortLabel : "");
            Label(_content, "Scene planner: " + planner, -260, 135, 950, 85, 34);
            AddButton(_content, "Planner settings", 525, 135, 440, () => ShowPage("Planner"));
            Label(_content, "Image: " + _generator.ImageSourceLabel, -260, -10, 950, 85, 34);
            _imageModelButton = AddButton(_content, "Change image model", 525, -10, 440, () =>
            {
                if (!CanChangePlanner) return;
                _generator.NextImageSource(); ShowPage("Models");
            });
            Label(_content, "3D mesh: " + _generator.MeshModelLabel, -260, -155, 950, 85, 34);
            _meshModelButton = AddButton(_content, "Change 3D model", 525, -155, 440, () =>
            { if (_generator.IsLoadingMesh) return; _generator.NextMeshModel(); ShowPage("Models"); });
            _meshFileStatus = Label(_content, "", -260, -275, 950, 100, 32);
            if (_generator.SelectedMeshResolution.HasValue)
            {
                _meshResolutionButton = AddButton(_content, "Change 3D resolution", 525, -275, 440, () =>
                { _generator.NextMeshResolution(); ShowPage("Models"); });
            }
            _meshDownloadButton = AddButton(_content, "Download model", -385, -395, 730, () => { _ = _generator.DownloadSelectedMesh(); });
            _meshLoadButton = AddButton(_content, "Load selected 3D model", 385, -395, 730, () => { _ = _generator.LoadSelectedMesh(); });
        }

        private void BuildPlanner()
        {
            _providerCatalogRevision = CachedFocusObjectGenerator.ImageChoicesRevision;
            Label(_content, "Scene planner", 0, 270, 1500, 75, 46);
            Label(_content, "Provider: " + SessionSelection.ProviderLabel, -260, 135, 950, 85, 34);
            _plannerButton = AddButton(_content, "Change provider", 525, 135, 440, () => ChangePlanner(SessionSelection.NextBackend));
            Label(_content, "Model: " + SessionSelection.ModelLabel, -260, -10, 950, 85, 34);
            _plannerModelButton = AddButton(_content, "Change model", 525, -10, 440, () => ChangePlanner(SessionSelection.NextModel));
            if (SessionSelection.HasEfforts)
            {
                Label(_content, "Reasoning effort: " + SessionSelection.EffortLabel, -260, -155, 950, 85, 34);
                _plannerEffortButton = AddButton(_content, "Change effort", 525, -155, 440, () => ChangePlanner(SessionSelection.NextEffort));
            }
            _plannerDefaultButton = AddButton(_content, "Use agent default", 0, -300, 610,
                () => ChangePlanner(SessionSelection.UseAgentDefault));
        }

        private void ChangePlanner(Action change)
        {
            if (!CanChangePlanner) return;
            change();
            _connection.Reconnect();
            ShowPage("Planner");
        }

        private void BuildComfort()
        {
            Label(_content, "Movement and display", 0, 270, 1500, 80, 46);
            if (_movement != null)
            {
                string speed = _movement.MoveSpeed == 0 ? "Off" : _movement.MoveSpeed < 2 ? "Slow" : "Normal";
                AddButton(_content, "Movement speed: " + speed + " (change)", 0, 120, 1480, () =>
                { _movement.MoveSpeed = _movement.MoveSpeed == 0 ? 1 : _movement.MoveSpeed < 2 ? 2 : 0;
                  PlayerPrefs.SetFloat("SceneGen.MoveSpeed", _movement.MoveSpeed); PlayerPrefs.Save(); ShowPage("Comfort"); });
                AddButton(_content, (_movement.SnapTurnEnabled ? "Disable" : "Enable") + " snap turning", 0, -30, 1480, () =>
                { _movement.SnapTurnEnabled = !_movement.SnapTurnEnabled;
                  PlayerPrefs.SetInt("SceneGen.SnapTurn", _movement.SnapTurnEnabled ? 1 : 0); PlayerPrefs.Save(); ShowPage("Comfort"); });
            }
            AddButton(_content, (_controlsVisible ? "Hide" : "Show") + " left wrist", -385, -180, 730, () => { ToggleControls(); ShowPage("Comfort"); });
            AddButton(_content, (_logsVisible ? "Hide" : "Show") + " right wrist", 385, -180, 730, () => { ToggleLogs(); ShowPage("Comfort"); });
        }

        private void BuildAudio()
        {
            Label(_content, "Audio and voice", 0, 270, 1500, 80, 46);
            AddButton(_content, "Recorded requests" + (!_liveMode ? " (selected)" : ""), -385, 130, 730, () => SetVoiceMode(false));
            AddButton(_content, "Live conversation" + (_liveMode ? " (selected)" : ""), 385, 130, 730, () => SetVoiceMode(true));
            Label(_content, _liveMode ? "Start Live to talk continuously. Uses a paid voice session." : "The microphone stays ready locally. Only requests you record are sent.", 0, 10, 1500, 115, 32);
            string selected = _speech.SelectedMicrophone;
            Label(_content, "Input: " + (string.IsNullOrEmpty(selected) ? "System default" : selected), 0, -125, 1500, 100, 32);
            _microphoneButton = AddButton(_content, "Change microphone", -385, -255, 730, () =>
            {
                var devices = Microphone.devices;
                int next = Array.IndexOf(devices, _speech.SelectedMicrophone) + 1;
                _speech.SelectMicrophone(next < devices.Length ? devices[next] : string.Empty);
                ShowPage("Audio");
            });
            AddButton(_content, "Prepare microphone", 385, -255, 730, () => _speech.SetMicrophoneReady(!_liveMode)).interactable = !_liveMode;
            _microphoneStatus = Label(_content, _speech.MicrophoneStatus, 0, -395, 1500, 100, 30);
        }

        private void SetVoiceMode(bool live)
        {
            if (_orchestrator.IsCapturing || _orchestrator.IsBusy) return;
            if (_voice.IsActive) _voice.StopVoice();
            _liveMode = live;
            _speech.SetMicrophoneReady(!live);
            PlayerPrefs.SetInt("SceneGen.LiveMode", live ? 1 : 0); PlayerPrefs.Save();
            ShowPage("Audio");
        }

        private bool CanChangePlanner => _connection != null && (_voice == null || !_voice.IsActive) && !_orchestrator.IsBusy && !_orchestrator.IsCapturing
            && _orchestrator.PendingGeneration == null && (_generator?.ActiveGeneration == null || _generator.ActiveGeneration.Finished);

        private void BuildInput()
        {
            Label(_content, _orchestrator.AwaitingImageChange ? "Revise the current object" : "Speak, then stop and send", 0, 275, 1500, 75, 46);
            bool hasOutcome = _generator.ActiveGeneration?.Finished == true;
            if (hasOutcome)
            {
                if (!_hands.UsesXR || _generator.ActiveGeneration.FailureSummary != null)
                {
                    _generationOutcome = Label(_content, "Last generation: " + _generator.ActiveGeneration.Status, 0, 155, 1500, 150, 30);
                    _generationOutcome.enableAutoSizing = true;
                    _generationOutcome.fontSizeMin = 26;
                    _generationOutcome.fontSizeMax = 30;
                    _generationOutcome.overflowMode = TextOverflowModes.Ellipsis;
                }
                else Label(_content, "Raise your right wrist for the result.", 0, 155, 1500, 90, 32);
                _generationRecovery = AddButton(_content, "Open connections", 0, _hands.UsesXR ? -360 : -420, 1480, () => ShowPage("Services"));
                _generationRecovery.gameObject.SetActive(_orchestrator.PendingGeneration == null &&
                    !_generator.ActiveGeneration.Cancelled && !string.IsNullOrEmpty(_generator.LastError));
            }
            else _voiceStatus = Label(_content, "", 0, 185, 1500, 85, 30);
            _voiceUser = Label(_content, "", 0, hasOutcome ? 35 : 75, 1500, hasOutcome ? 75 : 110, 28);
            _voiceAssistant = Label(_content, "", 0, hasOutcome ? -55 : -45, 1500, hasOutcome ? 90 : 110, 28);
            _voiceUser.overflowMode = _voiceAssistant.overflowMode = TextOverflowModes.Ellipsis;
            if (_hands.UsesXR)
            {
                Label(_content, "Use Record request above. Point at an object before recording to edit it.\nUse the left wrist to select an object or find its actions.", 0, -185, 1500, 150, 34);
                _offerText = Label(_content, "", -260, -360, 970, 110, 30);
                _offerButton = AddButton(_content, "Generate this object", 515, -360, 455, () =>
                { if (_orchestrator.ApproveGeneration()) SetOpen(false); });
                return;
            }
            Label(_content, "Text request (PC keyboard, Live must be stopped)", 0, -135, 1500, 60, 30);
            var rect = MakeRect(_content, "Test request", 0, -210, 1500, 90);
            rect.gameObject.AddComponent<Image>().color = ButtonColor;
            _voiceTestInput = rect.gameObject.AddComponent<TMP_InputField>();
            var text = Label(rect, "", 0, 0, 1430, 85, 32);
            var placeholder = Label(rect, "Select here, then type with your PC keyboard", 0, 0, 1430, 85, 32);
            placeholder.color = new Color(.6f, .66f, .62f);
            _voiceTestInput.textViewport = rect;
            _voiceTestInput.textComponent = text as TextMeshProUGUI;
            _voiceTestInput.placeholder = placeholder;
            _voiceTestInput.characterLimit = 2000;
            _voiceTestInput.text = _textDraft;
            _sendText = AddButton(_content, "Send text request", 0, -315, 1400, () =>
            {
                if (_voice.IsActive || _orchestrator.IsBusy || _orchestrator.IsCapturing || string.IsNullOrWhiteSpace(_voiceTestInput.text)) return;
                string request = _voiceTestInput.text;
                if (_orchestrator.SubmitText(request, "auto")) SetOpen(false);
            });
            _offerText = Label(_content, "", -260, -420, 970, 90, 28);
            _offerText.overflowMode = TextOverflowModes.Ellipsis;
            _offerButton = AddButton(_content, "Generate instead", 515, -420, 455, () =>
            { if (_orchestrator.ApproveGeneration()) SetOpen(false); });
            _offerButton.GetComponentInChildren<TMP_Text>().fontSize = 30;
        }

        private void BuildServices()
        {
            if (_generator == null) return;
            Label(_content, "Selected: " + _generator.ServiceLocation, 0, 285, 1500, 70, 48);
            string local = CachedFocusObjectGenerator.LocalServiceUrl, current = _generator.ServiceUrl;
            string custom = current.Length > 0 && current != local ? current : _generator.DefaultServiceUrl;
            string[] targets = custom.Length > 0 && custom != local ? new[] { local, custom, "" } : new[] { local, "" };
            float width = targets.Length == 3 ? 480 : 720;
            for (int i = 0; i < targets.Length; i++)
            {
                string target = targets[i];
                string name = target == local ? "Local GPU" : target.Length == 0 ? "Saved only" : "Custom GPU";
                var button = AddButton(_content, name, (i - (targets.Length - 1) / 2f) * (width + 25), 195, width, () =>
                {
                    _generator.SetServiceUrl(target);
                    ShowPage("Services");
                });
                if (current == target) button.image.color = new Color(0.25f, 0.43f, 0.34f);
                if (Application.platform == RuntimePlatform.OSXEditor && target == local)
                    button.interactable = false;
            }
            Label(_content, _generator.ModelSelection + " (change in AI models)", 0, 90, 1500, 80, 34);
            Label(_content, current.Length == 0 ? "Uses saved objects." : current, 0, 10, 1500, 55, 32);
            _serviceStatus = Label(_content, _generator.ServiceStatus, 0, -48, 1500, 64, 32);
            _imageServiceStatus = Label(_content, _generator.ImageServiceStatus, 0, -110, 1500, 60, 32);
            foreach (var status in new[] { _serviceStatus, _imageServiceStatus })
            {
                status.enableAutoSizing = true;
                status.fontSizeMin = 26;
                status.fontSizeMax = 32;
            }
            _generator.CheckService();
#if UNITY_EDITOR
            if (current == local && Application.platform == RuntimePlatform.WindowsEditor)
            {
                _startService = AddButton(_content, "Start local GPU", -390, -190, 740, () => EditorDemoServices.RunLocal(true, _generator.SelectedModel));
                _stopService = AddButton(_content, "Stop local GPU", 390, -190, 740, () => EditorDemoServices.RunLocal(false, _generator.SelectedModel));
            }
            _localServiceStatus = Label(_content, EditorDemoServices.LocalStatus, 0, -280, 1500, 80, 30);
            _serviceActionStatus = Label(_content, EditorDemoServices.ActionStatus, 0, -342, 1500, 45, 26);
            _serviceActionStatus.enableAutoSizing = true;
            _serviceActionStatus.fontSizeMin = 26;
            _serviceActionStatus.fontSizeMax = 30;
            AddButton(_content, "Refresh status", -390, -415, 740, () =>
            {
                _generator.CheckService(); EditorDemoServices.RefreshStatus();
            });
            AddButton(_content, "Retry agent", 390, -415, 740, EditorDemoServices.StartAgent);
            EditorDemoServices.RefreshStatus();
#else
            Label(_content, "Start GPU services on the host PC. Choose its LAN address in the project configuration.", 0, -205, 1500, 150, 32);
            AddButton(_content, "Refresh status", 0, -365, 1400, () => _generator.CheckService());
#endif
        }

        private void BuildManual()
        {
            var page = WorldManual.Pages[_manualPage];
            Label(_content, page.Title, 0, 260, 1500, 80, 52);
            Label(_content, page.Body, 0, 145, 1500, 145, 34);
            for (int i = 0; i < page.Controls.GetLength(0); i++)
            {
                float y = -10 - i * 135;
                Keycap(page.Controls[i, 0], -660, y, true);
                Keycap(page.Controls[i, 1], -465, y, false);
                Label(_content, page.Controls[i, 2], 220, y, 1030, 125, 33);
            }
            AddButton(_content, "Previous", -555, -400, 390, () => { _manualPage = (_manualPage + WorldManual.Pages.Length - 1) % WorldManual.Pages.Length; ShowPage("Help"); });
            Label(_content, $"{_manualPage + 1} / {WorldManual.Pages.Length}", 0, -400, 200, 80, 36).alignment = TextAlignmentOptions.Center;
            AddButton(_content, "Next", 555, -400, 390, () => { _manualPage = (_manualPage + 1) % WorldManual.Pages.Length; ShowPage("Help"); });
        }

        private void Keycap(string text, float x, float y, bool controller)
        {
            bool round = controller && (text == "A" || text == "B" || text == "X" || text == "Y");
            var rect = MakeRect(_content, "Button " + text, x, y + 10, round ? 82 : 170, 82);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = new Color(0.29f, 0.39f, 0.34f);
            image.raycastTarget = false;
            if (round)
            {
                if (_keySprite == null)
                {
                    _keyTexture = new Texture2D(64, 64, TextureFormat.RGBA32, false);
                    for (int yy = 0; yy < 64; yy++) for (int xx = 0; xx < 64; xx++)
                        _keyTexture.SetPixel(xx, yy, Vector2.Distance(new Vector2(xx, yy), new Vector2(31.5f, 31.5f)) <= 31 ? Color.white : Color.clear);
                    _keyTexture.Apply();
                    _keySprite = Sprite.Create(_keyTexture, new Rect(0, 0, 64, 64), Vector2.one * 0.5f);
                }
                image.sprite = _keySprite;
            }
            var keyLabel = Label(rect, text, 0, 0, rect.sizeDelta.x - 8, 75, text.Length > 7 ? 25 : 31);
            keyLabel.alignment = TextAlignmentOptions.Center;
            if (text == "A" || text == "Space") keyLabel.color = ScenePointer.Module1Color;
            if (text == "B" || text == "G") keyLabel.color = ScenePointer.Module2Color;
            bool physical = controller ? round || text == "Trigger" || text.EndsWith("stick") : text == "Space" || text == "G" || text == "Esc" || text == "WASD" || text == "Click" || text == "Backspace";
            Label(_content, physical ? (controller ? "QUEST" : "COMPUTER") : "ACTION", x, y - 48, 190, 30, 20).alignment = TextAlignmentOptions.Center;
        }

        private static RectTransform MakeRect(Transform parent, string name, float x, float y, float w, float h)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(w, h);
            rect.anchoredPosition = new Vector2(x, y);
            return rect;
        }

        private static TMP_Text Label(Transform parent, string text, float x, float y, float w, float h, float size)
        {
            var label = MakeRect(parent, "Text", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = size;
            label.color = Ink;
            label.raycastTarget = false;
            label.richText = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            return label;
        }

        private static Button AddButton(Transform parent, string text, float x, float y, float w, Action action)
        {
            var rect = MakeRect(parent, text, x, y, w, 80);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = ButtonColor;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.highlightedColor = new Color(1.4f, 1.5f, 1.4f);
            colors.selectedColor = colors.highlightedColor;
            button.colors = colors;
            button.onClick.AddListener(() => action());
            var label = Label(rect, text, 0, 0, w - 50, 75, 38);
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 28;
            label.fontSizeMax = 38;
            return button;
        }

        private void OnDestroy()
        {
            if (_hands != null) _hands.VoiceGesture -= HandleVoiceGesture;
            if (_keySprite != null) Destroy(_keySprite);
            if (_keyTexture != null) Destroy(_keyTexture);
            if (_leftCanvas != null) Destroy(_leftCanvas.gameObject);
            if (_rightCanvas != null) Destroy(_rightCanvas.gameObject);
            if (_recordingCanvas != null) Destroy(_recordingCanvas.gameObject);
            if (_previewTexture != null) Destroy(_previewTexture);
            if (_libraryThumbnail != null) Destroy(_libraryThumbnail);
        }
    }
}
