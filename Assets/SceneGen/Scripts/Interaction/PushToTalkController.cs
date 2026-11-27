using System;
using SceneGen.Speech;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace SceneGen.Interaction
{
    /// <summary>
    /// Tap-to-record from the wrist menu, with held controller and keyboard alternatives.
    /// </summary>
    public class PushToTalkController : MonoBehaviour
    {
        [SerializeField] private WhisperDictationService dictationService;
        [Tooltip("A button on the right Touch controller by default.")]
        [SerializeField] private OVRInput.Button button = OVRInput.Button.One;
        [SerializeField] private OVRInput.Controller controller = OVRInput.Controller.RTouch;

        private bool _held;
        private IDictationService _dictation;
        private bool _awaitingTranscript;
        private bool _tapCapture;
        public string CurrentModule { get; private set; } = "auto";
        public Func<bool> TryApproveGeneration;
        public Func<bool> CanStart;

        public bool IsHeld => _held;
        public bool IsAwaitingTranscript => _awaitingTranscript;

        private void Start()
        {
            _dictation = dictationService;
            if (_dictation != null)
            {
                _dictation.OnFinalTranscription += TranscriptFinished;
                _dictation.OnListeningChanged += ListeningChanged;
            }
        }

        private void ListeningChanged(bool listening)
        {
            // The service also stops at its recording limit. Show transcription as soon as the utterance ends.
            if (listening) return;
            _held = false;
            _tapCapture = false;
        }

        private void TranscriptFinished(string text)
        {
            _awaitingTranscript = false;
            _held = false;
            _tapCapture = false;
        }

        private void OnDestroy()
        {
            if (_dictation != null)
            {
                _dictation.OnFinalTranscription -= TranscriptFinished;
                _dictation.OnListeningChanged -= ListeningChanged;
            }
        }

        private void OnDisable()
        {
            EndCapture();
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            bool catalogHeld = OVRInput.Get(button, controller) || (keyboard?.spaceKey.isPressed ?? false);
            bool generateHeld = OVRInput.Get(OVRInput.Button.Two, controller) || (keyboard?.gKey.isPressed ?? false);
            if (_held)
            {
                if (_tapCapture) return;
                if (!(CurrentModule == "generate" ? generateHeld : catalogHeld)) EndCapture();
                return;
            }
            // Typing in the desktop menu must not start a microphone recording.
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (selected != null && selected.GetComponent<TMP_InputField>()?.isFocused == true) return;
            if (OVRInput.GetDown(OVRInput.Button.Two, controller) || (keyboard?.gKey.wasPressedThisFrame ?? false))
                BeginCapture(true);
            else if (OVRInput.GetDown(button, controller) || (keyboard?.spaceKey.wasPressedThisFrame ?? false))
                BeginCapture(false);
        }

        public void BeginCapture(bool generate, bool approveOffer = true)
        {
            if (_held || _awaitingTranscript || (CanStart != null && !CanStart())) return;
            if (generate && approveOffer && TryApproveGeneration != null && TryApproveGeneration()) return;
            if (_dictation == null) return;
            CurrentModule = generate ? "generate" : "auto";
            _held = true;
            _awaitingTranscript = true;
            _dictation.StartListening();
        }

        public void ToggleRecording(bool generate = false)
        {
            if (_held) { EndCapture(); return; }
            BeginCapture(generate, false);
            _tapCapture = _held;
        }

        public void EndCapture()
        {
            if (!_held) return;
            _held = false;
            _tapCapture = false;
            _dictation?.StopListening();
        }
    }
}
