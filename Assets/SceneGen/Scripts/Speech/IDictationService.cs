using System;

namespace SceneGen.Speech
{
    /// <summary>
    /// Transcription-only speech input. All language understanding happens in the
    /// LLM. The speech service records microphone audio and returns text.
    /// </summary>
    public interface IDictationService
    {
        /// <summary>Listening and transcription progress shown to the user.</summary>
        event Action<string> OnPartialTranscription;

        /// <summary>Complete utterance, or empty on silence/failure. Ends the capture request.</summary>
        event Action<string> OnFinalTranscription;

        /// <summary>True while the microphone is open.</summary>
        event Action<bool> OnListeningChanged;

        bool IsListening { get; }

        void StartListening();
        void StopListening();
    }
}
