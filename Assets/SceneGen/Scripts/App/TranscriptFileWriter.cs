using System;
using System.IO;
using UnityEngine;

namespace SceneGen.App
{
    /// <summary>
    /// Persists each final utterance to a JSON Lines file (one JSON object per
    /// line) so an external agent/LLM can read the spoken text. Lives next to the
    /// orchestrator, which calls <see cref="Append"/> when an utterance completes.
    /// </summary>
    public class TranscriptFileWriter : MonoBehaviour
    {
        [Tooltip("File name written under Application.persistentDataPath.")]
        [SerializeField] private string fileName = "transcript.jsonl";
        [Tooltip("Start a fresh file each time the app plays.")]
        [SerializeField] private bool clearOnStart = true;

        [Serializable]
        private struct Entry
        {
            public string id;
            public string timestamp; // ISO-8601 UTC
            public string text;
            public float asr_ms; // button release to final transcript, -1 when unknown
        }

        private string _path;

        /// <summary>Absolute path of the transcript file.</summary>
        public string FilePath => _path;

        private void Awake()
        {
            _path = Path.Combine(Application.persistentDataPath, fileName);
            if (clearOnStart)
            {
                try { File.WriteAllText(_path, string.Empty); }
                catch (Exception e) { Debug.LogWarning($"[TranscriptFileWriter] Could not reset file: {e.Message}"); }
            }
            Debug.Log($"[TranscriptFileWriter] Writing transcript to {_path}");
        }

        /// <summary>Append one completed utterance as a JSON line.</summary>
        public void Append(string utteranceId, string text, float asrMs = -1f)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var entry = new Entry
            {
                id = utteranceId,
                timestamp = DateTime.UtcNow.ToString("o"),
                text = text,
                asr_ms = asrMs
            };
            try
            {
                File.AppendAllText(_path, JsonUtility.ToJson(entry) + "\n");
            }
            catch (Exception e)
            {
                Debug.LogError($"[TranscriptFileWriter] Failed to write utterance: {e.Message}");
            }
        }
    }
}
