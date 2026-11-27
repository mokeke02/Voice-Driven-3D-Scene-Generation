using System;
using System.Collections;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace SceneGen.Speech
{
    /// <summary>
    /// IDictationService backed by OpenAI's transcription API, reached through the
    /// agent service rather than directly: the API key stays server side, because a
    /// key compiled into a Unity build ships to everyone who installs it.
    ///
    /// The microphone is recorded
    /// locally, and one request is made after the button is released, so there are
    /// no live partial words. The panel shows a listening cue instead.
    /// </summary>
    public class WhisperDictationService : MonoBehaviour, IDictationService
    {
        [Tooltip("The agent service's transcribe endpoint. Host must match AgentConnection.")]
        [SerializeField] private string transcribeUrl = "http://127.0.0.1:8765/transcribe";
        [Tooltip("Longest single utterance. The local microphone buffer is reused between requests.")]
        [SerializeField] private int maxSeconds = 60;
        [Tooltip("16 kHz is plenty for speech and keeps the upload small.")]
        [SerializeField] private int preferredSampleRate = 16000;
        [Tooltip("Shown while recording and while waiting for the transcript.")]
        [SerializeField] private string listeningCue = "Listening...";
        [SerializeField] private string transcribingCue = "Transcribing...";

        public event Action<string> OnPartialTranscription;
        public event Action<string> OnFinalTranscription;
        public event Action<bool> OnListeningChanged;

        public string TranscribeUrl { get => transcribeUrl; set => transcribeUrl = value; }
        public bool IsListening { get; private set; }
        public float AudioLevel { get; private set; }
        private readonly float[] _levelSamples = new float[256];
        private float _nextLevelSample;
        private const string MicrophonePreference = "SceneGen.Microphone";
        public string SelectedMicrophone => PlayerPrefs.GetString(MicrophonePreference, string.Empty);

        public bool MicrophoneReady => _clip != null && Microphone.GetPosition(_device) > 0;
        public string MicrophoneStatus { get; private set; } = "Microphone off";
        public double DeviceOpenMilliseconds { get; private set; }
        private AudioClip _clip;
        private string _device;
        private int _sampleRate, _recordingStart;
        private float _startedAt;
        private bool _keepReady, _transcribing;
        private Coroutine _preparation;

        public void SelectMicrophone(string device)
        {
            if (IsListening || _transcribing) return;
            ReleaseMicrophone();
            PlayerPrefs.SetString(MicrophonePreference, device ?? string.Empty);
            PlayerPrefs.Save();
            if (_keepReady) SetMicrophoneReady(true);
        }

        // Device open/close can block Unity for a second on PC audio drivers. Open
        // during mode setup and retain a local ring; utterances only mark offsets.
        public void SetMicrophoneReady(bool ready)
        {
            _keepReady = ready;
            if (!ready) { CancelRecording(); ReleaseMicrophone(); return; }
            if (_clip == null && _preparation == null && isActiveAndEnabled)
                _preparation = StartCoroutine(PrepareMicrophone());
        }

        private IEnumerator PrepareMicrophone()
        {
            MicrophoneStatus = "Preparing microphone...";
            yield return null;
            if (!Application.HasUserAuthorization(UserAuthorization.Microphone))
                yield return Application.RequestUserAuthorization(UserAuthorization.Microphone);
            if (!_keepReady) { _preparation = null; yield break; }
            try
            {
                var devices = Microphone.devices;
                if (devices.Length == 0) throw new InvalidOperationException("No microphone found. Check Settings > Audio.");
                _device = SelectedMicrophone;
                if (!string.IsNullOrEmpty(_device) && Array.IndexOf(devices, _device) < 0)
                    throw new InvalidOperationException("Selected microphone disconnected. Choose one in Settings > Audio.");
                if (string.IsNullOrEmpty(_device)) _device = null;
                _sampleRate = ResolveSampleRate(_device, preferredSampleRate);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                _clip = Microphone.Start(_device, true, maxSeconds + 2, _sampleRate);
                DeviceOpenMilliseconds = timer.Elapsed.TotalMilliseconds;
                if (_clip == null) throw new InvalidOperationException("Cannot open microphone. Check microphone access.");
                _sampleRate = _clip.frequency;
            }
            catch (Exception error)
            {
                MicrophoneStatus = error.Message;
                Debug.LogError("[WhisperDictationService] " + error.Message);
            }
            float deadline = Time.realtimeSinceStartup + 3;
            while (_clip != null && Microphone.GetPosition(_device) == 0 && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (_clip != null)
            {
                if (Microphone.GetPosition(_device) <= 0)
                {
                    ReleaseMicrophone();
                    MicrophoneStatus = "Microphone did not start. Choose an input in Settings > Audio.";
                }
                else MicrophoneStatus = "Microphone ready. Only recorded requests are sent.";
            }
            _preparation = null;
        }

        private void Update()
        {
            if (IsListening && Time.realtimeSinceStartup - _startedAt >= maxSeconds) StopListening();
            if (!IsListening || _clip == null || Time.unscaledTime < _nextLevelSample) return;
            _nextLevelSample = Time.unscaledTime + 0.05f;
            int position = Microphone.GetPosition(_device);
            if (position < 0 || !Microphone.IsRecording(_device))
            {
                CancelRecording();
                ReleaseMicrophone();
                MicrophoneStatus = "Microphone disconnected. Choose an input in Settings > Audio.";
                OnPartialTranscription?.Invoke(MicrophoneStatus);
                return;
            }
            int offset = (position - _levelSamples.Length + _clip.samples) % _clip.samples;
            if (!_clip.GetData(_levelSamples, offset)) return;
            float energy = 0;
            foreach (float sample in _levelSamples) energy += sample * sample;
            AudioLevel = Mathf.Clamp01(Mathf.Sqrt(energy / _levelSamples.Length) * 12f);
        }

        public void StartListening()
        {
            if (IsListening || _transcribing) return;
            if (!MicrophoneReady)
            {
                OnPartialTranscription?.Invoke(MicrophoneStatus + " Try Record again when ready.");
                OnFinalTranscription?.Invoke(string.Empty);
                return;
            }
            _recordingStart = Microphone.GetPosition(_device);
            _startedAt = Time.realtimeSinceStartup;
            IsListening = true;
            AudioLevel = 0;
            OnListeningChanged?.Invoke(true);
            OnPartialTranscription?.Invoke(listeningCue);
        }

        public void StopListening()
        {
            if (!IsListening) return;
            int end = Microphone.GetPosition(_device);
            int count = end < 0 ? 0 : (end - _recordingStart + _clip.samples) % _clip.samples;
            // A stall longer than the ring overwrites this utterance. Never send
            // unrelated samples or fabricate a successful capture.
            bool overwritten = Time.realtimeSinceStartup - _startedAt >= _clip.length;
            IsListening = false;
            AudioLevel = 0;
            OnListeningChanged?.Invoke(false);
            if (count == 0 || overwritten)
            {
                OnPartialTranscription?.Invoke(overwritten ? "Recording interrupted. Please record again." : "No audio recorded. Check Settings > Audio.");
                OnFinalTranscription?.Invoke(string.Empty);
                return;
            }
            var samples = new float[count * _clip.channels];
            if (!_clip.GetData(samples, _recordingStart))
            {
                OnPartialTranscription?.Invoke("Could not read the recording. Please try again.");
                OnFinalTranscription?.Invoke(string.Empty);
                return;
            }
            _transcribing = true;
            OnPartialTranscription?.Invoke(transcribingCue);
            StartCoroutine(EncodeAndPost(samples, _clip.channels, _sampleRate));
        }

        private IEnumerator EncodeAndPost(float[] samples, int channels, int rate)
        {
            try
            {
                var task = Task.Run(() => EncodeWav(samples, channels, rate));
                while (!task.IsCompleted) yield return null;
                if (task.IsFaulted)
                {
                    Debug.LogException(task.Exception);
                    OnPartialTranscription?.Invoke("Could not encode the recording. Please try again.");
                    OnFinalTranscription?.Invoke(string.Empty);
                    yield break;
                }
                yield return PostForTranscript(task.Result);
            }
            finally { _transcribing = false; }
        }

        public void CancelRecording()
        {
            bool pending = IsListening || _transcribing;
            IsListening = false;
            AudioLevel = 0;
            StopAllCoroutines();
            _preparation = null;
            _transcribing = false;
            if (pending) { OnListeningChanged?.Invoke(false); OnFinalTranscription?.Invoke(string.Empty); }
        }

        private void ReleaseMicrophone()
        {
            if (_preparation != null) StopCoroutine(_preparation);
            _preparation = null;
            if (_clip != null) { Microphone.End(_device); Destroy(_clip); _clip = null; }
            MicrophoneStatus = "Microphone off";
        }

        private void OnDisable() { CancelRecording(); ReleaseMicrophone(); }
        private void OnApplicationPause(bool paused)
        {
            if (paused) { CancelRecording(); ReleaseMicrophone(); }
            else if (_keepReady) SetMicrophoneReady(true);
        }

        /// <summary>Clamps the wanted rate into what the device actually supports.</summary>
        private static int ResolveSampleRate(string device, int wanted)
        {
            Microphone.GetDeviceCaps(device, out int min, out int max);
            // A device reporting 0/0 accepts any rate.
            if (min == 0 && max == 0) return wanted;
            return Mathf.Clamp(wanted, min, max);
        }

        private IEnumerator PostForTranscript(byte[] wav)
        {
            string url = transcribeUrl;
#if UNITY_EDITOR
            // transcribeUrl is the physical headset's LAN address, wrong for Editor
            // Play, see the matching comment in AgentConnection.BuildUrl.
            url = new UriBuilder(url) { Host = "127.0.0.1" }.Uri.ToString();
#endif
            using (var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                request.timeout = 60;
                request.uploadHandler = new UploadHandlerRaw(wav) { contentType = "audio/wav" };
                request.downloadHandler = new DownloadHandlerBuffer();
                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogError($"[WhisperDictationService] Transcription request failed: {request.error}");
                    OnPartialTranscription?.Invoke("Could not reach the agent service");
                    OnFinalTranscription?.Invoke(string.Empty);
                    yield break;
                }

                TranscriptReply reply = null;
                string decodeError = "Empty response";
                try { reply = JsonUtility.FromJson<TranscriptReply>(request.downloadHandler.text); }
                catch (ArgumentException error) { decodeError = error.Message; }
                if (reply == null)
                {
                    Debug.LogError("[WhisperDictationService] Unreadable transcription reply: " + decodeError);
                    OnPartialTranscription?.Invoke("Could not read the agent's transcription response. Tap Record, speak, then tap Send to retry.");
                    OnFinalTranscription?.Invoke(string.Empty);
                    yield break;
                }
                if (!string.IsNullOrEmpty(reply.error))
                {
                    Debug.LogError($"[WhisperDictationService] {reply.error}");
                    OnPartialTranscription?.Invoke(reply.error);
                    OnFinalTranscription?.Invoke(string.Empty);
                    yield break;
                }
                if (string.IsNullOrWhiteSpace(reply.text))
                {
                    Debug.Log("[WhisperDictationService] Empty transcript, nothing was said");
                    OnPartialTranscription?.Invoke("No speech heard. Check the microphone in Settings. Tap Record, speak, then tap Send.");
                    OnFinalTranscription?.Invoke(string.Empty);
                    yield break;
                }

                OnFinalTranscription?.Invoke(reply.text.Trim());
            }
        }

        [Serializable]
        private class TranscriptReply
        {
            public string text;
            public string error;
        }

        /// <summary>
        /// 16 bit mono PCM in a standard 44 byte RIFF container. OpenAI reads the
        /// header, so whatever rate the device gave us is fine as long as it is
        /// declared correctly here.
        /// </summary>
        public static byte[] EncodeWav(float[] samples, int channels, int sampleRate)
        {
            if (channels < 1 || sampleRate < 1 || samples.Length % channels != 0) throw new ArgumentException("Invalid PCM data");
            int sampleCount = samples.Length / channels;

            // Downmix to mono: speech does not need stereo and it halves the upload.
            int monoCount = sampleCount;
            var mono = new float[monoCount];
            for (int i = 0; i < monoCount; i++)
            {
                float sum = 0f;
                for (int c = 0; c < channels; c++) sum += samples[i * channels + c];
                mono[i] = sum / channels;
            }

            int dataBytes = monoCount * 2;
            var wav = new byte[44 + dataBytes];

            void PutAscii(int offset, string text)
            {
                var bytes = Encoding.ASCII.GetBytes(text);
                Array.Copy(bytes, 0, wav, offset, bytes.Length);
            }
            void PutInt(int offset, int value) =>
                Array.Copy(BitConverter.GetBytes(value), 0, wav, offset, 4);
            void PutShort(int offset, short value) =>
                Array.Copy(BitConverter.GetBytes(value), 0, wav, offset, 2);

            PutAscii(0, "RIFF");
            PutInt(4, 36 + dataBytes);
            PutAscii(8, "WAVE");
            PutAscii(12, "fmt ");
            PutInt(16, 16);                                 // fmt chunk size
            PutShort(20, 1);                                // PCM
            PutShort(22, 1);                                // mono
            PutInt(24, sampleRate);
            PutInt(28, sampleRate * 2);                     // byte rate
            PutShort(32, 2);                                // block align
            PutShort(34, 16);                               // bits per sample
            PutAscii(36, "data");
            PutInt(40, dataBytes);

            int write = 44;
            for (int i = 0; i < monoCount; i++)
            {
                short value = (short)(Math.Clamp(mono[i], -1f, 1f) * short.MaxValue);
                wav[write++] = (byte)(value & 0xFF);
                wav[write++] = (byte)((value >> 8) & 0xFF);
            }
            return wav;
        }
    }
}
