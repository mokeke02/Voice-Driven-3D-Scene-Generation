using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using SceneGen.Speech;
using SceneGen.Transport;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SceneGen.App
{
    /// <summary>Voice session lifecycle and delegation to the existing scene planner.</summary>
    public sealed class LiveVoiceController : MonoBehaviour
    {
        public bool IsActive { get; private set; }
        public bool IsReady { get; private set; }
        public bool IsMuted => _audio != null && _audio.Muted;
        public string Status { get; private set; } = "Voice stopped";
        public string UserCaption { get; private set; } = "";
        public string AssistantCaption { get; private set; } = "";
        private AgentConnection _agent;
        private SceneGenOrchestrator _orchestrator;
        private LiveAudioStream _audio;
        private WebSocket _socket;
        private string _pendingTask;
        private float _taskStarted;
        private readonly Queue<byte[]> _input = new Queue<byte[]>();
        private bool _sending;
        private bool _forceGenerate;
        private string _lastGenerationUpdate;
        private float _nextGenerationUpdate;

        private void Awake()
        {
            _agent = GetComponent<AgentConnection>();
            _orchestrator = GetComponent<SceneGenOrchestrator>();
            _audio = gameObject.AddComponent<LiveAudioStream>();
            _audio.InputFrame += QueueInput;
            _audio.Failed += Fail;
        }

        public async void StartVoice()
        {
            if (IsActive || _orchestrator.IsBusy || _orchestrator.IsCapturing) return;
            GetComponent<WhisperDictationService>()?.SetMicrophoneReady(false);
            IsActive = true;
            Status = "Connecting to GPT Live...";
            UserCaption = AssistantCaption = "";
            var uri = new UriBuilder(_agent.HttpBaseUrl);
            uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
            uri.Path = "/voice";
            var socket = new WebSocket(uri.Uri.ToString());
            _socket = socket;
            socket.OnOpen += async () => { if (_socket != socket) await socket.Close(); };
            socket.OnMessage += bytes => { if (_socket == socket) Receive(bytes); };
            socket.OnError += error => { if (_socket == socket) Fail("Voice connection failed. Check the agent and API access."); };
            socket.OnClose += code =>
            {
                if (_socket != socket) return;
                bool wasReady = IsReady;
                Cleanup();
                Status = wasReady ? "Voice disconnected. Start voice to reconnect." : "Voice could not start. Check the agent and API access.";
            };
            try { await socket.Connect(); }
            catch (Exception) { if (_socket == socket) Fail("Cannot connect to the voice service."); }
        }

        private void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            _socket?.DispatchMessageQueue();
#endif
            PublishGenerationState();
            if (IsActive && (OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.RTouch) || (Keyboard.current?.gKey.wasPressedThisFrame ?? false)))
            {
                _forceGenerate = true;
                Status = "Next voice scene request: Generate";
            }
            if (_pendingTask == null) return;
            if (!_agent.IsConnected)
                CompleteTask("The scene agent disconnected. The scene may contain completed edits. Check the world before retrying.");
            else if (!_orchestrator.IsBusy)
                CompleteTask(_orchestrator.StatusText);
            else if (Time.unscaledTime - _taskStarted > 150)
                CompleteTask("The scene task is taking longer than expected and may still be running. Check the app status; do not repeat it yet.");
        }

        private void Receive(byte[] bytes)
        {
            try
            {
                if (bytes.Length > 0 && bytes[0] == 1) { if (IsReady) _audio.PlayFrame(bytes); return; }
                var message = JObject.Parse(Encoding.UTF8.GetString(bytes));
                switch (message.Value<string>("type"))
                {
                    case "voice_ready":
                        if (message.Value<int>("sample_rate") != LiveAudioStream.SampleRate)
                            throw new InvalidOperationException("Unsupported voice sample rate.");
                        _audio.Begin(GetComponent<WhisperDictationService>()?.SelectedMicrophone);
                        IsReady = true;
                        Status = "GPT Live listening (AI voice)";
                        if (_orchestrator.AwaitingImageChange) BeginDescriptionCapture();
                        break;
                    case "voice_transcript":
                        if (message.Value<string>("speaker") == "user") UserCaption = Tail(UserCaption + message.Value<string>("text"));
                        else AssistantCaption = Tail(AssistantCaption + message.Value<string>("text"));
                        FindFirstObjectByType<SceneGen.UI.SpeechTranscriptDisplay>()?.SetTranscript("You: " + UserCaption + "\nAssistant: " + AssistantCaption);
                        break;
                    case "voice_task":
                        var task = message.ToObject<VoiceTaskMessage>();
                        BeginTask(task.DelegationId, task.Text, task.LatestUserText);
                        break;
                    case "voice_error": Fail(message.Value<string>("message")); break;
                    case "voice_stopped":
                        var stopped = message.ToObject<VoiceStoppedMessage>();
                        StopVoice();
                        Status = stopped.Message;
                        FindFirstObjectByType<SceneGen.UI.WristStatusUI>()?.SetStatus(Status);
                        GetComponent<WorldMenu>()?.SetOpen(true);
                        break;
                }
            }
            catch (Exception error) { Fail(error is InvalidOperationException ? error.Message : "Invalid response from the voice service."); }
        }

        private void BeginTask(string id, string text, string latestUserText)
        {
            if (_pendingTask != null || _orchestrator.IsBusy || _orchestrator.IsCapturing || !_agent.IsConnected || _orchestrator.WorldInputBlocked)
            {
                _ = SendResult(id, "The scene edit did not start. Return to world, wait for the current operation, then repeat the request.");
                return;
            }
            if (_orchestrator.AwaitingImageChange)
            {
                if (string.IsNullOrWhiteSpace(latestUserText))
                {
                    BeginDescriptionCapture();
                    _ = SendResult(id, "The revised description was not available. Update the voice relay, or stop Live and use the text test in Create.");
                    return;
                }
                text = latestUserText;
            }
            bool accepted = _orchestrator.SubmitText(text, _forceGenerate ? "generate" : "auto");
            _forceGenerate = false;
            if (!accepted)
            {
                _ = SendResult(id, "The scene edit was not accepted. " + _orchestrator.StatusText);
                return;
            }
            if (!_orchestrator.IsBusy)
            {
                _ = SendResult(id, _orchestrator.StatusText);
                return;
            }
            _pendingTask = id;
            _taskStarted = Time.unscaledTime;
        }

        private void CompleteTask(string result)
        {
            string id = _pendingTask;
            _pendingTask = null;
            _forceGenerate = false;
            _ = SendResult(id, result);
        }

        private async Task SendResult(string id, string result)
        {
            try
            {
                if (_socket != null && IsReady)
                    await _socket.SendText(new JObject { ["type"] = "voice_result", ["delegation_id"] = id,
                        ["content"] = result.Length > 1400 ? result.Substring(0, 1400) : result }.ToString());
            }
            catch (Exception) { Fail("Could not return the scene result to GPT Live. Check the world before retrying."); }
        }

        // Planning finishes before image/mesh work. Keep Live informed independently
        // so an accepted operation cannot remain the last known generation result.
        private async void PublishGenerationState()
        {
            if (!IsReady) return;
            var generation = _orchestrator.GetGenerationState();
            if (generation?.Finished != true && Time.unscaledTime < _nextGenerationUpdate) return;
            string json = JsonConvert.SerializeObject(new VoiceGenerationMessage
                { Generation = generation, Services = _orchestrator.GetServiceState() });
            if (json == _lastGenerationUpdate) return;
            _lastGenerationUpdate = json;
            _nextGenerationUpdate = Time.unscaledTime + 2f;
            var socket = _socket;
            try { await socket.SendText(json); }
            catch (Exception)
            {
                if (socket == _socket) Fail("Could not send generation status to voice. Check Create, then restart voice.");
            }
        }

        public async void BeginDescriptionCapture()
        {
            if (!IsReady) return;
            try { await _socket.SendText("{\"type\":\"voice_description_start\"}"); }
            catch (Exception) { Fail("Could not start the image description. Stop Live and use the text test in Create."); }
        }

        private async void QueueInput(byte[] frame)
        {
            if (!IsReady) return;
            if (_input.Count >= 25) { Fail("Voice network is too slow. Restart voice after checking the connection."); return; }
            _input.Enqueue(frame);
            if (_sending) return;
            _sending = true;
            var socket = _socket;
            try { while (socket == _socket && _input.Count > 0) await socket.Send(_input.Dequeue()); }
            catch (Exception) { if (socket == _socket) Fail("Voice audio connection failed."); }
            finally { _sending = false; }
        }

        public void ToggleMute()
        {
            if (!IsReady) return;
            _audio.Muted = !_audio.Muted;
            Status = IsMuted ? "Microphone muted. Voice session remains active." : "GPT Live listening (AI voice)";
        }

        public async void StopVoice()
        {
            var socket = _socket;
            Cleanup();
            Status = "Voice stopped";
            if (socket == null) return;
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendText("{\"type\":\"voice_stop\"}");
                await socket.Close();
            }
            catch (Exception) { /* The server closes Live when this transport disconnects. */ }
        }

        private void Fail(string message) { StopVoice(); Status = message; }
        private void Cleanup()
        {
            _socket = null;
            IsActive = IsReady = false;
            _pendingTask = null;
            _forceGenerate = false;
            _lastGenerationUpdate = null;
            _nextGenerationUpdate = 0;
            _input.Clear();
            if (_audio != null) _audio.End();
        }
        private static string Tail(string text) => text.Length > 650 ? text.Substring(text.Length - 650) : text;
        private void OnDisable() => StopVoice();
    }
}
