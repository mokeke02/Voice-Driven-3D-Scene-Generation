using TMPro;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace SceneGen.UI
{
    public enum WristIndicatorMode
    {
        Idle,
        Listening,
        Processing
    }

    /// <summary>
    /// World-space activity log on the right wrist: recent status messages
    /// and a listening / processing indicator dot. Fed by the orchestrator from
    /// status_update messages and dictation events.
    /// </summary>
    public class WristStatusUI : MonoBehaviour
    {
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private Image indicatorImage;
        [SerializeField] private Color idleColor = new Color(0.5f, 0.5f, 0.5f);
        [SerializeField] private Color listeningColor = new Color(0.2f, 0.85f, 0.3f);
        [SerializeField] private Color processingColor = new Color(1.0f, 0.7f, 0.1f);
        [SerializeField] private float processingPulseSpeed = 3f;

        private WristIndicatorMode _mode = WristIndicatorMode.Idle;
        private readonly Queue<string> _messages = new Queue<string>();
        private string _lastMessage;
        public void Bind(TMP_Text text, Image indicator)
        {
            foreach (var canvas in GetComponentsInChildren<Canvas>()) canvas.enabled = false;
            string previous = statusText != null ? statusText.text : string.Empty;
            statusText = text;
            indicatorImage = indicator;
            if (_messages.Count == 0 && !string.IsNullOrWhiteSpace(previous)) SetStatus(previous);
            else RefreshHistory();
        }

        public void SetStatus(string message)
        {
            if (string.IsNullOrWhiteSpace(message) || message == _lastMessage) return;
            _lastMessage = message;
            _messages.Enqueue(message);
            while (_messages.Count > 3) _messages.Dequeue();
            RefreshHistory();
        }

        private void RefreshHistory()
        {
            if (statusText == null) return;
            statusText.text = string.Join("\n", _messages.Reverse().Select(message =>
            {
                string line = message.Replace('\n', ' ').Replace('\r', ' ').Trim();
                return line.Length <= 65 ? line : line.Substring(0, 62).TrimEnd() + "…";
            }));
        }

        public void SetMode(WristIndicatorMode mode)
        {
            _mode = mode;
        }

        private void Update()
        {
            if (indicatorImage == null) return;
            switch (_mode)
            {
                case WristIndicatorMode.Listening:
                    indicatorImage.color = listeningColor;
                    break;
                case WristIndicatorMode.Processing:
                    var c = processingColor;
                    c.a = 0.5f + 0.5f * Mathf.Abs(Mathf.Sin(Time.time * processingPulseSpeed));
                    indicatorImage.color = c;
                    break;
                default:
                    indicatorImage.color = idleColor;
                    break;
            }
        }
    }
}
