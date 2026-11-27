using SceneGen.Execution;
using SceneGen.Interaction;
using SceneGen.SceneState;
using SceneGen.Speech;
using SceneGen.Transport;
using SceneGen.UI;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>
    /// Wires the core loop together: dictation output becomes a user_utterance,
    /// incoming operation batches go to the executor, execution results go back to
    /// the agent, and status plus listening state feed the wrist UI.
    /// </summary>
    public class SceneGenOrchestrator : MonoBehaviour
    {
        [SerializeField] private AgentConnection connection;
        [SerializeField] private WhisperDictationService dictationService;
        [SerializeField] private OperationExecutor executor;
        [SerializeField] private SceneSnapshotExporter exporter;
        [SerializeField] private WristStatusUI wristUi;
        [Tooltip("Transcript display, bound to right wrist history by WorldMenu.")]
        [SerializeField] private SpeechTranscriptDisplay transcriptDisplay;
        [Tooltip("Writes each final utterance to a file for an agent/LLM to read.")]
        [SerializeField] private TranscriptFileWriter transcriptFile;

        private IDictationService _dictation;
        private int _utteranceCounter;
        private PushToTalkController _talk;
        private string _currentUtteranceId;
        private string _deferredStatus;
        private bool _changeImage;
        public bool AwaitingImageChange => _changeImage;
        private string _capturedTarget;
        private bool _targetCaptured;
        private PointDestinationInput _destination;
        /// <summary>What the user is currently aiming a ground position for, or null.</summary>
        public PointPurpose? ChoosingDestination => _destination != null ? _destination.Active?.Purpose : null;
        public bool IsChoosingTeleport => ChoosingDestination == PointPurpose.Teleport;
        private string _offerTarget;
        private ScenePointer Pointer => GetComponent<ScenePointer>();
        public GenerationOffer PendingGeneration { get; private set; }
        public string StatusText { get; private set; } = "Connecting to agent";
        public string LastTurnState { get; private set; }
        // When push-to-talk was released, for the ASR latency joined into the
        // transcript JSONL by utterance id (A6). Negative means unknown.
        private float _listeningStoppedAt = -1f;

        public bool IsBusy { get; private set; }
        public bool WorldInputBlocked { get; set; }
        public bool IsCapturing => _talk != null && (_talk.IsHeld || _talk.IsAwaitingTranscript);
        private string _lastGenerationStage;
        private string _lastMeshLoadStatus;

        public GenerationState GetGenerationState()
        {
            var progress = GetComponent<CachedFocusObjectGenerator>()?.ActiveGeneration;
            if (progress == null) return null;
            return new GenerationState
            {
                ObjectId = progress.ObjectId, Prompt = progress.Prompt, Stage = progress.Stage,
                Finished = progress.Finished, Cancelled = progress.Cancelled,
                ObjectPresent = SceneObjectRegistry.Contains(progress.ObjectId)
            };
        }

        public ServiceState GetServiceState()
        {
            var generator = GetComponent<CachedFocusObjectGenerator>();
            if (generator == null) return null;
            return new ServiceState
            {
                Location = generator.ServiceLocation, SelectedModel = generator.SelectedModel,
                GpuStatus = generator.IsLoadingMesh || generator.MeshLoadFailed ? generator.MeshLoadStatus : generator.ServiceStatus,
                ImageStatus = generator.ImageServiceStatus,
                CheckedAt = generator.ServiceCheckedAt,
#if UNITY_EDITOR
                ProcessStatus = generator.ServiceUrl == CachedFocusObjectGenerator.LocalServiceUrl ? EditorDemoServices.LocalStatus : null,
#endif
            };
        }

        private float _nextServiceCheck;
        private void Update()
        {
            if (Time.unscaledTime >= _nextServiceCheck)
            {
                _nextServiceCheck = Time.unscaledTime + 10f;
                GetComponent<CachedFocusObjectGenerator>()?.CheckService();
#if UNITY_EDITOR
                EditorDemoServices.RefreshStatus();
#endif
            }
            var progress = GetComponent<CachedFocusObjectGenerator>()?.ActiveGeneration;
            var modelStatus = GetComponent<CachedFocusObjectGenerator>()?.MeshLoadStatus;
            if (!IsCapturing && !IsBusy && !executor.IsGenerating && modelStatus != null && modelStatus != _lastMeshLoadStatus)
            {
                _lastMeshLoadStatus = modelStatus;
                SetStatus(modelStatus);
            }
            if (progress == null || progress.Finished || IsCapturing || IsBusy || _changeImage) return;
            if (_lastGenerationStage == progress.Stage) return;
            _lastGenerationStage = progress.Stage;
            SetStatus(progress.Stage);
        }

        private void Start()
        {
            _destination = GetComponent<PointDestinationInput>();
            _destination.StatusChanged += SetStatus;
            executor.RequestPoint = _destination.Begin;
            executor.TeleportUser = _destination.TryTeleportTo;
            exporter.GenerationStateProvider = GetGenerationState;
            exporter.ServiceStateProvider = GetServiceState;
            connection.OnConnected += HandleConnected;
            connection.OnDisconnected += HandleDisconnected;
            connection.OnOperationBatch += HandleOperationBatch;
            connection.OnStatusUpdate += HandleStatusUpdate;
            executor.OnDeferredStatus += HandleDeferredStatus;
            _talk = GetComponent<PushToTalkController>();
            if (_talk != null)
            {
                _talk.TryApproveGeneration = ApproveGeneration;
                _talk.CanStart = () => !IsBusy && !WorldInputBlocked && !GetComponent<LiveVoiceController>().IsActive;
            }

            _dictation = dictationService;
            if (_dictation == null)
            {
                Debug.LogError("[SceneGenOrchestrator] No dictation service available");
                return;
            }
            _dictation.OnListeningChanged += HandleListeningChanged;
            _dictation.OnPartialTranscription += HandlePartialTranscription;
            _dictation.OnFinalTranscription += HandleFinalTranscription;

            wristUi.SetStatus("Connecting to agent");
            wristUi.SetMode(WristIndicatorMode.Idle);
        }

        private void OnDestroy()
        {
            if (_destination != null)
            {
                _destination.Cancel("Scene closed. Nothing changed.");
                _destination.StatusChanged -= SetStatus;
            }
            executor.RequestPoint = null;
            executor.TeleportUser = null;
            exporter.GenerationStateProvider = null;
            exporter.ServiceStateProvider = null;
            connection.OnConnected -= HandleConnected;
            connection.OnDisconnected -= HandleDisconnected;
            connection.OnOperationBatch -= HandleOperationBatch;
            connection.OnStatusUpdate -= HandleStatusUpdate;
            executor.OnDeferredStatus -= HandleDeferredStatus;
            if (_dictation != null)
            {
                _dictation.OnListeningChanged -= HandleListeningChanged;
                _dictation.OnPartialTranscription -= HandlePartialTranscription;
                _dictation.OnFinalTranscription -= HandleFinalTranscription;
            }
        }

        private void HandleConnected()
        {
            connection.SendSceneSnapshot(exporter.BuildSnapshot(), AssetCatalog.BuildManifest());
            SetStatus("Ready");
        }

        private void HandleDisconnected()
        {
            _destination?.Cancel("Agent disconnected. Nothing changed.");
            IsBusy = false;
            _capturedTarget = null;
            _targetCaptured = false;
            if (Pointer != null) Pointer.Locked = false;
            ClearGenerationOffer();
            SetStatus("Agent disconnected. Reconnecting...");
            wristUi.SetMode(WristIndicatorMode.Idle);
        }

        private void HandleListeningChanged(bool listening)
        {
            if (listening)
            {
                _capturedTarget = Pointer != null ? Pointer.CaptureTarget() : null;
                _targetCaptured = true;
                if (Pointer != null) Pointer.Locked = true;
                wristUi.SetMode(WristIndicatorMode.Listening);
                ClearGenerationOffer();
                SetStatus(_changeImage ? "Describe the revised object" : _talk != null && _talk.CurrentModule == "generate" ? "Listening: generate a new object" : "Listening: library and scene edits");
                // Leave the transcript panel showing the previous utterance until
                // new words arrive.
            }
            else
            {
                _listeningStoppedAt = Time.realtimeSinceStartup;
                wristUi.SetMode(WristIndicatorMode.Processing);
                SetStatus(_talk != null && _talk.CurrentModule == "generate" ? "Transcribing Generate input" : "Transcribing General voice");
            }
        }

        private void HandlePartialTranscription(string text)
        {
            // Spoken words go to the red transcript panel only. The wrist label is
            // for short status messages, not the live transcript.
            if (transcriptDisplay != null) transcriptDisplay.SetTranscript(text);
        }

        private void HandleFinalTranscription(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) SetStatus("No text received. Check the transcript and microphone.");
            else SubmitText(text, _talk != null ? _talk.CurrentModule : "catalog");
            if (!IsBusy)
            {
                wristUi.SetMode(WristIndicatorMode.Idle);
                _capturedTarget = null;
                _targetCaptured = false;
                if (Pointer != null) Pointer.Locked = false;
            }
        }

        public void RequestImageChange()
        {
            ClearGenerationOffer();
            _changeImage = true;
            GetComponent<LiveVoiceController>()?.BeginDescriptionCapture();
            SetStatus("Describe the complete revised object in Live, hold A / Space, or use the text test in Create.");
        }

        public void ClearGenerationOffer() => PendingGeneration = null;

        public void CancelRecordedRequest()
        {
            GetComponent<WhisperDictationService>().CancelRecording();
            SetStatus("Recording cancelled. Nothing sent.");
        }

        public void ClearEditTarget()
        {
            if (ChoosingDestination is PointPurpose purpose)
            {
                string message = purpose == PointPurpose.Teleport ? "Teleport cancelled."
                    : purpose == PointPurpose.Move ? "Move cancelled. Object unchanged." : "Placement cancelled. Nothing added.";
                _destination.Cancel(message);
                SetStatus(message);
                return;
            }
            // Keep the submitted target fixed until its request has completed.
            if (IsBusy || IsCapturing) return;
            if (Pointer != null) Pointer.Deselect();
            _capturedTarget = _offerTarget = null;
            _targetCaptured = false;
            exporter.SelectedObjectId = null;
            ClearGenerationOffer();
            _changeImage = false;
            SetStatus("No object selected. Point at an object to edit it.");
        }

        public bool ApproveGeneration()
        {
            if (PendingGeneration == null || IsBusy || WorldInputBlocked || !connection.IsConnected) return false;
            var offer = PendingGeneration;
            _capturedTarget = _offerTarget;
            _targetCaptured = true;
            if (Pointer != null) Pointer.LockTarget(_offerTarget);
            SubmitText(offer.Description, "generate", offer.Id);
            return true;
        }

        public bool BeginTeleport()
        {
            // Moves and placements only wait for a destination while a request is busy.
            if (WorldInputBlocked || IsBusy) return false;
            if (_destination.Begin(PointPurpose.Teleport, null).Finished) return false;
            GetComponent<WorldMenu>().SetOpen(false);
            return true;
        }

        public bool SubmitText(string text, string module = "auto", string generationOfferId = null)
        {
            if (WorldInputBlocked || IsBusy || string.IsNullOrWhiteSpace(text)) return false;
            string command = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
            if (generationOfferId == null && (command is "teleport" or "teleport me" or "teleport there" or "teleport me there" or "teleport me over there"))
            {
                if (!BeginTeleport()) return false;
                transcriptDisplay?.SetTranscript(text);
                return true;
            }
            if (IsChoosingTeleport) _destination.Cancel("Teleport cancelled by a new request.");
            if (_changeImage)
            {
                if (command.Equals("cancel generation", System.StringComparison.OrdinalIgnoreCase) ||
                    command.Equals("cancel the generation", System.StringComparison.OrdinalIgnoreCase))
                    _changeImage = false;
            }
            if (_changeImage)
            {
                _changeImage = false;
                _capturedTarget = null;
                _targetCaptured = false;
                if (Pointer != null) Pointer.Locked = false;
                var progress = GetComponent<CachedFocusObjectGenerator>().ActiveGeneration;
                if (progress == null || !progress.AwaitingReview)
                {
                    SetStatus("The image can no longer be revised. Wait for the object, then request an image edit.");
                    return false;
                }
                progress.Retry(text);
                SetStatus("Creating a revised image. The previous mesh attempt will be discarded.");
                return true;
            }
            if (!connection.IsConnected)
            {
                SetStatus("Agent disconnected. Reconnect before speaking again.");
                return false;
            }
            IsBusy = true;
            exporter.SelectedObjectId = _targetCaptured ? _capturedTarget : Pointer != null ? Pointer.CaptureTarget() : null;
            if (Pointer != null) Pointer.Locked = true;
            ClearGenerationOffer();
            _deferredStatus = null;
            _utteranceCounter++;
            string utteranceId = $"u_{_utteranceCounter}";
            _currentUtteranceId = utteranceId;
            Debug.Log($"[SceneGenOrchestrator] Utterance {utteranceId}: {text}");
            // Refresh the snapshot first: it carries the head pose, and the user may
            // have turned since the last one, which would make "in front of me"
            // resolve against where they used to face. Ordered ahead of the utterance
            // on the same socket, so the agent has it before it starts planning.
            connection.SendSceneSnapshot(exporter.BuildSnapshot(), AssetCatalog.BuildManifest());
            connection.SendUserUtterance(utteranceId, text, module, generationOfferId);
            float asrMs = _listeningStoppedAt >= 0f
                ? (Time.realtimeSinceStartup - _listeningStoppedAt) * 1000f
                : -1f;
            _listeningStoppedAt = -1f;
            if (transcriptFile != null) transcriptFile.Append(utteranceId, text, asrMs);
            wristUi.SetMode(WristIndicatorMode.Processing);
            SetStatus("Planning scene changes");
            if (transcriptDisplay != null) transcriptDisplay.SetTranscript(text);
            return true;
        }

        public void ReportLocalStatus(string message) => SetStatus(message);

        private void SetStatus(string message)
        {
            StatusText = message;
            wristUi.SetStatus(message);
        }

        private void HandleDeferredStatus(string message)
        {
            // A deferred operation finished long after its batch reported ok, so
            // this is the only place the user hears about it.
            _deferredStatus = message;
            SetStatus(message);
        }

        private void HandleOperationBatch(OperationBatchMessage batch)
        {
            executor.Execute(batch, exporter, result => connection.SendExecutionResult(result));
        }

        private void HandleStatusUpdate(StatusUpdateMessage status)
        {
            if (status.UtteranceId != null && status.UtteranceId != _currentUtteranceId) return;
            LastTurnState = status.State;
            IsBusy = status.State == AgentStates.Processing || status.State == AgentStates.Executing;
            if (!IsBusy)
            {
                _destination?.Cancel("Request ended. Nothing changed.");
                _capturedTarget = null;
                _targetCaptured = false;
                if (Pointer != null) Pointer.Locked = false;
            }
            PendingGeneration = status.GenerationOffer;
            if (PendingGeneration != null) _offerTarget = exporter.SelectedObjectId;
            StatusText = status.State == AgentStates.Error || status.GenerationOffer != null || IsBusy || _deferredStatus == null
                ? status.Message : _deferredStatus;
            if (!IsBusy && status.State == AgentStates.Done && PendingGeneration == null &&
                _deferredStatus == null && executor.IsGenerating)
                StatusText = "Generating objects. You can keep building while they load.";
            wristUi.SetStatus(StatusText);
            switch (status.State)
            {
                case AgentStates.Processing:
                case AgentStates.Executing:
                    wristUi.SetMode(WristIndicatorMode.Processing);
                    break;
                default:
                    wristUi.SetMode(WristIndicatorMode.Idle);
                    break;
            }
        }
    }
}
