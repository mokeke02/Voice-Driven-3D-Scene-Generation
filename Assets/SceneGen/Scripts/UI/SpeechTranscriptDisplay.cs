using TMPro;
using UnityEngine;

namespace SceneGen.UI
{
    /// <summary>
    /// Transcript label bound to right wrist history at runtime. Fed the
    /// live spoken words (partial transcription) while the mic is open and the
    /// final utterance when a push-to-talk session ends. Kept deliberately simple:
    /// the orchestrator calls <see cref="SetTranscript"/> and <see cref="Clear"/>.
    /// </summary>
    public class SpeechTranscriptDisplay : MonoBehaviour
    {
        [SerializeField] private TMP_Text transcriptText;
        private UnityEngine.UI.Image _background;

        public void Bind(TMP_Text text)
        {
            foreach (var canvas in GetComponentsInChildren<Canvas>()) canvas.enabled = false;
            text.text = transcriptText != null ? transcriptText.text : string.Empty;
            transcriptText = text;
            _background = null;
        }

        private void Awake()
        {
            // Start empty; the last spoken words then stay on screen until new
            // speech replaces them (no generic "hold to talk" placeholder).
            if (transcriptText != null) transcriptText.text = string.Empty;
            _background = GetComponentInChildren<UnityEngine.UI.Image>();
            if (_background != null) _background.enabled = false;
        }

        /// <summary>
        /// Show the given spoken text. Empty text is ignored so the previous
        /// utterance stays visible while the user is silent.
        /// </summary>
        public void SetTranscript(string text)
        {
            if (transcriptText == null) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            transcriptText.text = text;
            if (_background != null) _background.enabled = true;
        }

        /// <summary>Blank the panel (not called during normal listening).</summary>
        public void Clear()
        {
            if (transcriptText != null) transcriptText.text = string.Empty;
            if (_background != null) _background.enabled = false;
        }
    }
}
