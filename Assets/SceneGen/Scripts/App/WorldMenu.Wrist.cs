using Oculus.Interaction.Surfaces;
using SceneGen.Execution;
using SceneGen.SceneState;
using SceneGen.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SceneGen.App
{
    public partial class WorldMenu
    {
        private ScenePointer _wristPointer;
        private TMP_Text _wristSelection, _wristHint, _wristActivity, _wristHistory, _wristTranscript, _historyButtonLabel;
        private TMP_Text _wristDeselectLabel;
        private Image _wristMicrophoneLevel;
        private Canvas _recordingCanvas;
        private TMP_Text _recordingActivity;
        private Image _recordingMicrophoneLevel;
        private Button _wristTeleport, _wristSelect, _wristDeselect, _wristObjectActions;
        private bool _showWristHistory;
        private bool _wasRecording;
        private float _recordingStartedAt;

        private void BuildWristFeedback()
        {
            _wristPointer = GetComponent<ScenePointer>();
            _leftCanvas = BuildWristPanel("Left wrist controls");
            var left = (RectTransform)_leftCanvas.transform;
            _wristSelection = WristText(left, "Selected object", 130, 145, 40);
            _wristHint = WristText(left, "Aim instructions", 25, 65, 30);
            _wristTeleport = AddButton(left, "Teleport", -249, -64, 230, () => _orchestrator.BeginTeleport());
            _wristSelect = AddButton(left, "Select", 0, -64, 230, () =>
            {
                if (_orchestrator.IsChoosingTeleport) _orchestrator.ClearEditTarget();
                _wristPointer.ArmSelection();
            });
            _wristDeselect = AddButton(left, "Deselect", 249, -64, 230, () =>
            {
                _wristPointer.CancelWristAim();
                _orchestrator.ClearEditTarget();
            });
            _wristDeselectLabel = _wristDeselect.GetComponentInChildren<TMP_Text>();
            _wristObjectActions = AddButton(left, "Object actions", 0, -160, 728, () =>
            {
                ShowPage("ObjectActions");
                SetOpen(true);
            });

            _rightCanvas = BuildWristPanel("Right wrist activity");
            var right = (RectTransform)_rightCanvas.transform;
            _wristActivity = WristText(right, "Current activity", 125, 150, 36);
            _wristHistory = WristText(right, "Recent activity", -12, 110, 28);
            _wristTranscript = WristText(right, "Last transcript", -90, 50, 27);
            _transcript?.Bind(_wristTranscript);
            var dot = MakeRect(right, "Microphone state", 357, 190, 16, 16).gameObject.AddComponent<Image>();
            dot.raycastTarget = false;
            _wristMicrophoneLevel = BuildMicrophoneLevel(right, 215, 720, 10);
            FindFirstObjectByType<WristStatusUI>()?.Bind(_wristHistory, dot);
            _historyButtonLabel = AddButton(right, "History", 0, -160, 728, () =>
                _showWristHistory = !_showWristHistory).GetComponentInChildren<TMP_Text>();
        }

        private void BuildRecordingFeedback()
        {
            var panel = new GameObject("Voice recording feedback", typeof(RectTransform), typeof(Canvas), typeof(Image));
            _recordingCanvas = panel.GetComponent<Canvas>();
            _recordingCanvas.renderMode = RenderMode.WorldSpace;
            var rect = (RectTransform)panel.transform;
            rect.sizeDelta = new Vector2(1000, 156);
            rect.localScale = Vector3.one * 0.00045f;
            panel.GetComponent<Image>().color = Panel;
            panel.GetComponent<Image>().raycastTarget = false;
            _recordingActivity = Label(rect, "", 0, 12, 940, 72, 42);
            _recordingActivity.alignment = TextAlignmentOptions.Center;
            _recordingMicrophoneLevel = BuildMicrophoneLevel(rect, -48, 880, 16);
            panel.SetActive(false);
        }

        private static Image BuildMicrophoneLevel(RectTransform parent, float y, float width, float height)
        {
            var track = MakeRect(parent, "Microphone level", 0, y, width, height);
            var background = track.gameObject.AddComponent<Image>();
            background.color = ButtonColor;
            background.raycastTarget = false;
            var level = MakeRect(track, "Level", 0, 0, 0, height).gameObject.AddComponent<Image>();
            level.rectTransform.pivot = new Vector2(0, 0.5f);
            level.rectTransform.anchoredPosition = new Vector2(-width / 2, 0);
            level.raycastTarget = false;
            track.gameObject.SetActive(false);
            return level;
        }

        private static void RefreshMicrophoneLevel(Image level, bool recording, Color color, float audioLevel)
        {
            var track = (RectTransform)level.transform.parent;
            track.gameObject.SetActive(recording);
            if (!recording) return;
            level.color = color;
            level.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, track.rect.width * audioLevel);
        }

        // Clone the empty main canvas before building its contents to reuse its Meta poke surface.
        private Canvas BuildWristPanel(string name)
        {
            var canvas = Instantiate(_canvas);
            canvas.gameObject.SetActive(false);
            canvas.name = name;
            var rect = (RectTransform)canvas.transform;
            rect.sizeDelta = new Vector2(800, 460);
            rect.localScale = Vector3.one * 0.00027f;
            canvas.GetComponent<BoundsClipper>().Size = new Vector3(800, 460, 0.1f);
            canvas.GetComponent<Image>().raycastTarget = false;
            return canvas;
        }

        private static TMP_Text WristText(RectTransform parent, string name, float y, float height, float size)
        {
            var text = Label(parent, "", 0, y, 720, height, size);
            text.name = name;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        private void RefreshWristFeedback()
        {
            bool recording = _talk.IsHeld;
            if (recording && !_wasRecording) _recordingStartedAt = Time.unscaledTime;
            _wasRecording = recording;
            bool transcribing = _talk.IsAwaitingTranscript;
            bool generating = _talk.CurrentModule == "generate";
            string mode = generating ? "New object" : "Scene request";
            string voiceActivity = recording ? "Recording · " + mode + " · " + FormatTime((int)(Time.unscaledTime - _recordingStartedAt))
                : transcribing ? "Transcribing · " + mode : null;
            var color = generating ? ScenePointer.Module2Color : ScenePointer.Module1Color;
            float audioLevel = recording ? Mathf.Clamp01(_speech.AudioLevel) : 0;
            _recordingCanvas.gameObject.SetActive(voiceActivity != null);
            if (voiceActivity != null)
            {
                _recordingActivity.text = voiceActivity;
                RefreshMicrophoneLevel(_recordingMicrophoneLevel, recording, color, audioLevel);
            }

            if (_leftCanvas.gameObject.activeSelf)
            {
                AgentVisible selected = null;
                bool hasSelection = _wristPointer.TargetId != null &&
                    SceneObjectRegistry.TryGet(_wristPointer.TargetId, out selected);
                _wristSelection.text = hasSelection
                    ? selected.Id.Replace('_', ' ') + "\n" + (selected.Category ?? "").Replace('.', ' ')
                    : "No object selected";
                _wristHint.text = _wristPointer.WristAimHint ?? "";
                bool canAim = !_wristPointer.Locked && !_orchestrator.IsBusy && !_orchestrator.IsCapturing &&
                    !_orchestrator.WorldInputBlocked;
                _wristTeleport.interactable = _wristSelect.interactable = canAim;
                _wristDeselect.interactable = canAim && (hasSelection || _wristPointer.WristAimHint != null)
                    || _orchestrator.ChoosingDestination != null;
                var choosing = _orchestrator.ChoosingDestination;
                _wristDeselectLabel.text = choosing == PointPurpose.Teleport ? "Cancel teleport"
                    : choosing == PointPurpose.Move ? "Cancel move" : choosing == PointPurpose.Place ? "Cancel placement" : "Deselect";
                _wristObjectActions.interactable = hasSelection && canAim;
            }

            if (!_rightCanvas.gameObject.activeSelf) return;
            RefreshMicrophoneLevel(_wristMicrophoneLevel, recording, color, audioLevel);
            var generation = _generator.ActiveGeneration;
            string activity = voiceActivity ?? (_liveMode && _voice.IsActive ? _voice.Status : _orchestrator.StatusText);
            string pending = voiceActivity ?? (_orchestrator.IsBusy ? activity : null);
            if (generation != null && (!generation.Finished || pending == null))
            {
                string stage = generation.Cancelled ? generation.Stage
                    : generation.FailureSummary ?? GenerationActivity(generation);
                if (generation.IsReplacement)
                {
                    string title = generation.Finished ? "Replacement for " : "Replacing ";
                    activity = title + generation.ObjectId.Replace('_', ' ') + "\n"
                        + stage + " · " + FormatTime(generation.ElapsedSeconds)
                        + (!generation.Finished && generation.CanCancel ? "\nOriginal stays until the new model is ready."
                            : generation.Finished && generation.Stage.Contains("Original kept.") ? "\nOriginal kept." : "");
                }
                else
                    activity = (pending == null ? "" : pending + "\n")
                        + stage + " · " + FormatTime(generation.ElapsedSeconds)
                        + (pending == null ? "\n" + generation.Prompt : "");
            }
            _wristActivity.text = activity;
            _wristHistory.gameObject.SetActive(_showWristHistory);
            _wristTranscript.gameObject.SetActive(_showWristHistory);
            _historyButtonLabel.text = _showWristHistory ? "Hide history" : "History";
        }

        private static string GenerationActivity(GenerationProgress progress)
        {
            if (progress.Stage.StartsWith("Generation failed", System.StringComparison.Ordinal))
                return progress.IsReplacement ? "Replacement failed" : "Couldn’t generate the object.";
            if (!progress.Finished && progress.IsRegeneratingImage && (progress.CreatingImage ||
                progress.Stage == "Regenerating the image")) return "Regenerating image";
            if (progress.CreatingImage && !progress.Finished) return "Creating image";
            if (progress.AwaitingReview) return progress.IsRegeneratingImage ? "Building 3D from the new image" : "Building 3D model";
            return progress.Stage;
        }

        private static string FormatTime(int seconds) => $"{seconds / 60:00}:{seconds % 60:00}";
    }
}
