using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneGen.Transport
{
    /// <summary>
    /// WebSocket client for the agent service. Owns (de)serialization of the
    /// protocol messages and reconnects automatically while enabled.
    /// All events fire on the Unity main thread.
    /// </summary>
    public class AgentConnection : MonoBehaviour
    {
        [SerializeField] private string serverUrl = "ws://127.0.0.1:8765/ws";
        [SerializeField] private float reconnectDelaySeconds = 3f;

        public event Action OnConnected;
        public event Action OnDisconnected;
        public event Action<OperationBatchMessage> OnOperationBatch;
        public event Action<StatusUpdateMessage> OnStatusUpdate;

        public string ServerUrl { get => serverUrl; set => serverUrl = value; }
        public bool IsConnected => _webSocket != null && _webSocket.State == WebSocketState.Open;
        public string HttpBaseUrl
        {
            get
            {
                var uri = new UriBuilder(EndpointUrl());
                uri.Scheme = uri.Scheme == "wss" ? "https" : "http";
                uri.Path = ""; uri.Query = "";
                return uri.Uri.ToString().TrimEnd('/');
            }
        }

        private static readonly HttpClient CatalogClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        private WebSocket _webSocket;
        private int _connectionAttempt;
        private bool _shuttingDown;
        private bool _restarting;
        private float _reconnectAt = -1f;

        private void Start()
        {
            Connect();
        }

        private void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            _webSocket?.DispatchMessageQueue();
#endif
            if (_reconnectAt > 0f && Time.unscaledTime >= _reconnectAt && !_shuttingDown)
            {
                _reconnectAt = -1f;
                Connect();
            }
        }

        private async void Connect()
        {
            int attempt = ++_connectionAttempt;
            string catalog = await FetchProviderCatalog();
            if (!this || _shuttingDown || attempt != _connectionAttempt) return;
            try { ProviderCatalog.Update(catalog); }
            catch (JsonException error)
            {
                ProviderCatalog.Update(null);
                Debug.LogWarning($"[AgentConnection] Invalid provider catalog: {error.Message}");
            }
            // Rebuilt on every attempt so a reconnect picks up the current choice.
            string url = BuildUrl();
            var socket = new WebSocket(url);
            _webSocket = socket;

            socket.OnOpen += async () =>
            {
                if (_webSocket != socket) { await socket.Close(); return; }
                Debug.Log($"[AgentConnection] Connected to {url}");
                OnConnected?.Invoke();
            };

            socket.OnMessage += data => { if (_webSocket == socket) HandleMessage(data); };

            socket.OnError += error =>
            {
                if (_webSocket != socket) return;
                Debug.LogWarning($"[AgentConnection] WebSocket error: {error}");
            };

            socket.OnClose += _ =>
            {
                if (_webSocket != socket) return;
                OnDisconnected?.Invoke();
                if (!_shuttingDown)
                {
                    Debug.Log($"[AgentConnection] Disconnected, retrying in {reconnectDelaySeconds}s");
                    _reconnectAt = Time.unscaledTime + reconnectDelaySeconds;
                }
            };

            // Connect() completes only when the socket closes; it also runs the
            // receive loop, so it must not be awaited before other setup.
            await socket.Connect();
        }

        /// <summary>Called only while idle. Reconnect sends the current world snapshot.</summary>
        public async void Reconnect()
        {
            if (_restarting || _shuttingDown) return;
            _restarting = true;
            _connectionAttempt++;
            _reconnectAt = -1f;
            var previous = _webSocket;
            _webSocket = null;
            OnDisconnected?.Invoke();
            try { if (previous != null) await previous.Close(); }
            catch (Exception error) { Debug.LogWarning("[AgentConnection] Closing old session: " + error.Message); }
            finally
            {
                _restarting = false;
                if (!_shuttingDown) _reconnectAt = Time.unscaledTime + 0.1f;
            }
        }

        private async Task<string> FetchProviderCatalog()
        {
            try
            {
                using var response = await CatalogClient.GetAsync(HttpBaseUrl + "/providers");
                return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : null;
            }
            catch (HttpRequestException) { return null; }
            catch (OperationCanceledException) { return null; }
        }

        private string EndpointUrl()
        {
            string url = serverUrl;
#if UNITY_EDITOR
            // serverUrl is the physical headset's LAN address, wrong for Editor Play
            // where the agent is always this same machine: routing through Wi-Fi to
            // reach yourself is slower and less reliable than loopback, and was the
            // cause of utterances silently failing to send during Editor testing.
            url = new UriBuilder(url) { Host = "127.0.0.1" }.Uri.ToString();
#endif
            return url;
        }

        private string BuildUrl()
        {
            string url = EndpointUrl();
            url = AppendQuery(url, SessionParameters.Backend, SessionSelection.Backend);
            url = AppendQuery(url, SessionParameters.Mode, SessionSelection.Mode);
            url = AppendQuery(url, SessionParameters.Model, SessionSelection.Model);
            url = AppendQuery(url, SessionParameters.Effort, SessionSelection.Effort);
            return url;
        }

        private static string AppendQuery(string url, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return url;
            string separator = url.Contains("?") ? "&" : "?";
            return $"{url}{separator}{key}={Uri.EscapeDataString(value)}";
        }

        private void HandleMessage(byte[] data)
        {
            string json = Encoding.UTF8.GetString(data);
            JObject envelope;
            try
            {
                envelope = JObject.Parse(json);
            }
            catch (JsonException e)
            {
                Debug.LogWarning($"[AgentConnection] Ignoring malformed message: {e.Message}");
                return;
            }

            string type = envelope.Value<string>("type");
            switch (type)
            {
                case MessageTypes.OperationBatch:
                    OnOperationBatch?.Invoke(envelope.ToObject<OperationBatchMessage>());
                    break;
                case MessageTypes.StatusUpdate:
                    OnStatusUpdate?.Invoke(envelope.ToObject<StatusUpdateMessage>());
                    break;
                default:
                    Debug.LogWarning($"[AgentConnection] Ignoring unknown message type '{type}'");
                    break;
            }
        }

        public void SendSceneSnapshot(SceneGraph scene, CatalogManifest catalog = null)
        {
            SendJson(new SceneSnapshotMessage { Scene = scene, Catalog = catalog });
        }

        public void SendUserUtterance(string utteranceId, string text, string module = "catalog", string generationOfferId = null)
        {
            SendJson(new UserUtteranceMessage { UtteranceId = utteranceId, Text = text, Module = module, GenerationOfferId = generationOfferId });
        }

        public void SendExecutionResult(ExecutionResultMessage result)
        {
            SendJson(result);
        }

        // Named SendJson to avoid clashing with MonoBehaviour.SendMessage.
        private async void SendJson(object message)
        {
            if (!IsConnected)
            {
                Debug.LogWarning("[AgentConnection] Not connected, dropping outgoing message");
                return;
            }
            string json = JsonConvert.SerializeObject(message);
            await _webSocket.SendText(json);
        }

        private async void OnApplicationQuit()
        {
            _shuttingDown = true;
            if (_webSocket != null)
            {
                await _webSocket.Close();
            }
        }
    }
}
