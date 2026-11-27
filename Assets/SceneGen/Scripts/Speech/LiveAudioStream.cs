using System;
using System.Collections.Generic;
using UnityEngine;

namespace SceneGen.Speech
{
    /// <summary>Microphone capture and ordered PCM playback, without API or scene logic.</summary>
    public sealed class LiveAudioStream : MonoBehaviour
    {
        public const int SampleRate = 24000;
        private const int FramesPerSecond = 25;
        public event Action<byte[]> InputFrame;
        public event Action<string> Failed;
        public bool Muted { get; set; }
        private AudioClip _microphone;
        private AudioClip _speakerClip;
        private AudioSource _speaker;
        private string _device;
        private int _readPosition;
        private float _captureStarted;
        private bool _receivedSamples;
        private readonly Queue<float> _playback = new Queue<float>();
        private readonly object _audioLock = new object();

        public void Begin(string device)
        {
            End();
            if (Microphone.devices.Length == 0) throw new InvalidOperationException("No microphone found. Check Settings.");
            if (!string.IsNullOrEmpty(device) && Array.IndexOf(Microphone.devices, device) < 0)
                throw new InvalidOperationException("Selected microphone disconnected. Choose one in Settings.");
            _device = string.IsNullOrEmpty(device) ? null : device;
            Microphone.GetDeviceCaps(_device, out int min, out int max);
            int rate = min == 0 && max == 0 ? SampleRate : Mathf.Clamp(SampleRate, min, max);
            _microphone = Microphone.Start(_device, true, 10, rate);
            if (_microphone == null) throw new InvalidOperationException("Cannot open microphone. Check Windows microphone access.");
            _readPosition = 0;
            _receivedSamples = false;
            _captureStarted = Time.unscaledTime;
            if (_speaker == null) _speaker = gameObject.AddComponent<AudioSource>();
            _speaker.playOnAwake = false;
            _speaker.spatialBlend = 0;
            _speaker.loop = true;
            _speakerClip = AudioClip.Create("GPT Live playback", SampleRate, 1, SampleRate, true, ReadPlayback);
            _speaker.clip = _speakerClip;
            _speaker.Play();
            Muted = false;
        }

        private void Update()
        {
            if (_microphone == null) return;
            int position = Microphone.GetPosition(_device);
            if (position < 0 || (!_receivedSamples && position == 0 && Time.unscaledTime - _captureStarted > 3))
            {
                End();
                Failed?.Invoke("Microphone stopped. Check the selected input and restart voice.");
                return;
            }
            if (position > 0) _receivedSamples = true;
            int available = (position - _readPosition + _microphone.samples) % _microphone.samples;
            int inputCount = _microphone.frequency / FramesPerSecond;
            int outputCount = SampleRate / FramesPerSecond;
            while (available >= inputCount)
            {
                int channels = _microphone.channels;
                var samples = new float[inputCount * channels];
                _microphone.GetData(samples, _readPosition);
                _readPosition = (_readPosition + inputCount) % _microphone.samples;
                available -= inputCount;
                var pcm = new byte[outputCount * 2];
                // Resample each 40 ms frame and downmix devices that return stereo.
                if (!Muted)
                    for (int i = 0; i < outputCount; i++)
                    {
                        float at = i * (float)inputCount / outputCount;
                        int left = (int)at, right = Math.Min(left + 1, inputCount - 1);
                        float sample = 0;
                        for (int c = 0; c < channels; c++)
                            sample += Mathf.Lerp(samples[left * channels + c], samples[right * channels + c], at - left);
                        short value = (short)(Mathf.Clamp(sample / channels, -1, 1) * short.MaxValue);
                        pcm[i * 2] = (byte)value;
                        pcm[i * 2 + 1] = (byte)(value >> 8);
                    }
                InputFrame?.Invoke(pcm);
                if (_microphone == null) return;
            }
        }

        public void PlayFrame(byte[] message)
        {
            // Byte 1 identifies an audio packet on the relay's mixed event stream.
            if (message.Length < 3 || (message.Length - 1) % 2 != 0)
                throw new InvalidOperationException("Invalid voice audio packet.");
            lock (_audioLock)
            {
                if (_playback.Count + (message.Length - 1) / 2 > SampleRate * 5)
                    throw new InvalidOperationException("Voice playback fell behind. Restart voice.");
                for (int i = 1; i < message.Length; i += 2)
                    _playback.Enqueue((short)(message[i] | (message[i + 1] << 8)) / 32768f);
            }
        }

        private void ReadPlayback(float[] samples)
        {
            lock (_audioLock)
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = _playback.Count > 0 ? _playback.Dequeue() : 0;
        }

        public void End()
        {
            if (_microphone != null)
            {
                Microphone.End(_device);
                Destroy(_microphone);
                _microphone = null;
            }
            if (_speaker != null) { _speaker.Stop(); _speaker.clip = null; }
            if (_speakerClip != null) Destroy(_speakerClip);
            _speakerClip = null;
            lock (_audioLock) _playback.Clear();
        }

        private void OnDisable() => End();
    }
}
