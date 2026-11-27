// Editor Play without XR. Requires a microphone. Only the local listener receives audio.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using SceneGen.App;
using SceneGen.Interaction;
using SceneGen.Speech;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

public static class RecordingCaptureSmoke
{
    public static async Task<string> Run()
    {
        var speech = UnityEngine.Object.FindFirstObjectByType<WhisperDictationService>();
        var menu = speech.GetComponent<WorldMenu>();
        var talk = speech.GetComponent<PushToTalkController>();
        var app = speech.GetComponent<SceneGenOrchestrator>();
        if (app.IsBusy || app.IsCapturing || menu.GetComponent<LiveVoiceController>().IsActive)
            throw new Exception("Requires idle input and Live stopped.");
        const string modeKey = "SceneGen.LiveMode", micKey = "SceneGen.Microphone";
        bool hadMode = PlayerPrefs.HasKey(modeKey), hadMic = PlayerPrefs.HasKey(micKey);
        int mode = PlayerPrefs.GetInt(modeKey);
        string mic = speech.SelectedMicrophone, url = speech.TranscribeUrl;
        bool ready = speech.MicrophoneReady, open = menu.IsOpen;
        var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        using var listener = new HttpListener();
        string endpoint = $"http://127.0.0.1:{port}/transcribe/";
        listener.Prefixes.Add(endpoint);
        var originalSettings = InputSystem.settings;
        var testSettings = UnityEngine.Object.Instantiate(originalSettings);
        var originalKeyboard = Keyboard.current;
        bool background = Application.runInBackground;
        Keyboard keyboard = null;
        try
        {
            SetMode("Live conversation");
            if (speech.MicrophoneReady) throw new Exception("Live mode kept recorded input ready.");
            speech.SelectMicrophone(string.Empty);
            GameObject.Find("World menu/Page/Change microphone").GetComponent<Button>().onClick.Invoke();
            if (speech.SelectedMicrophone != (Microphone.devices.FirstOrDefault() ?? string.Empty) ||
                PlayerPrefs.GetString(micKey) != speech.SelectedMicrophone)
                throw new Exception("Audio settings did not save the selected microphone.");
            SetMode("Recorded requests");
            speech.TranscribeUrl = endpoint;
            await Until(() => speech.MicrophoneReady, "microphone preparation");
            testSettings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            testSettings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings = testSettings;
            Application.runInBackground = true;
            keyboard = InputSystem.AddDevice<Keyboard>("RecordingCaptureSmoke");
            var panel = GameObject.Find("World menu").transform;
            menu.ShowPage("Create");
            var field = panel.Find("Page/Test request").GetComponent<TMP_InputField>();
            field.ActivateInputField();
            await Until(() => field.isFocused, "text field focus");
            await Keys(Key.Space, Key.G);
            if (talk.IsHeld) throw new Exception("Focused typing started recording.");
            await Keys();
            field.DeactivateInputField();

            var record = panel.Find("Record request").GetComponent<Button>();
            var stopwatch = Stopwatch.StartNew();
            record.onClick.Invoke();
            double callbackMs = stopwatch.Elapsed.TotalMilliseconds;
            if (callbackMs >= 100 || !talk.IsHeld || !speech.IsListening || menu.IsOpen)
                throw new Exception("Record button did not promptly start capture and close the menu.");
            menu.SetOpen(true);
            panel.Find("Record new object").GetComponent<Button>().onClick.Invoke();
            menu.SetOpen(false);
            if (talk.IsHeld || talk.IsAwaitingTranscript || !speech.MicrophoneReady)
                throw new Exception("Cancel did not release capture.");

            listener.Start();
            var incoming = listener.GetContextAsync();
            await Keys(Key.Space);
            if (!talk.IsHeld || talk.CurrentModule != "auto") throw new Exception("Space did not start a scene request.");
            await Keys(Key.Space, Key.G);
            if (talk.CurrentModule != "auto") throw new Exception("A held second shortcut changed the capture module.");
            await Keys(Key.G);
            if (!talk.IsAwaitingTranscript || talk.IsHeld) throw new Exception("Release did not send the first recording.");
            await Keys();
            await Keys(Key.G);
            if (talk.IsHeld || !talk.IsAwaitingTranscript) throw new Exception("A pending transcript allowed a second capture.");
            await Keys();
            if (await Task.WhenAny(incoming, Task.Delay(5000)) != incoming) throw new Exception("No WAV reached loopback.");
            var request = await incoming;
            using var data = new MemoryStream();
            await request.Request.InputStream.CopyToAsync(data);
            byte[] wav = data.ToArray();
            if (wav.Length < 44 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF")
                throw new Exception("Transcription did not receive a WAV.");
            double seconds = (wav.Length - 44) / (double)BitConverter.ToInt32(wav, 28);
            if (seconds < .15 || seconds > 1.5) throw new Exception("The upload included audio outside the marked utterance.");
            byte[] response = Encoding.UTF8.GetBytes("{\"text\":\"\"}");
            request.Response.ContentType = "application/json";
            request.Response.ContentLength64 = response.Length;
            await request.Response.OutputStream.WriteAsync(response, 0, response.Length);
            request.Response.Close();
            await Until(() => !talk.IsAwaitingTranscript, "loopback transcription");
            if (!speech.MicrophoneReady || app.IsBusy || app.IsCapturing)
                throw new Exception("Silence did not release the capture without submission.");

            listener.Stop();
            await Keys(Key.G);
            if (!talk.IsHeld || talk.CurrentModule != "generate") throw new Exception("G did not start object recording.");
            await Keys();
            await Until(() => !talk.IsAwaitingTranscript, "unreachable transcript recovery");
            if (speech.IsListening || app.IsBusy || talk.IsHeld) throw new Exception("Transcription failure kept capture pending.");

            var encoded = WhisperDictationService.EncodeWav(new[] { 1f, 1f, -1f, -1f, .25f, .75f }, 2, 16000);
            if (encoded.Length != 50 || BitConverter.ToInt16(encoded, 44) != 32767 ||
                BitConverter.ToInt16(encoded, 46) != -32767 || BitConverter.ToInt16(encoded, 48) != 16383)
                throw new Exception("WAV encoding did not downmix stereo PCM as expected.");
            return $"Keyboard arbitration, mode and microphone controls, WAV capture and recovery passed. Record callback {callbackMs:F1} ms, utterance {seconds:F2} s.";
        }
        finally
        {
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (originalKeyboard != null && originalKeyboard.added) originalKeyboard.MakeCurrent();
            InputSystem.settings = originalSettings;
            UnityEngine.Object.Destroy(testSettings);
            Application.runInBackground = background;
            app.CancelRecordedRequest();
            speech.TranscribeUrl = url;
            speech.SelectMicrophone(mic);
            SetMode(mode == 0 ? "Recorded requests" : "Live conversation");
            if (!hadMode) PlayerPrefs.DeleteKey(modeKey);
            if (!hadMic) PlayerPrefs.DeleteKey(micKey);
            PlayerPrefs.Save();
            speech.SetMicrophoneReady(ready);
            menu.ShowPage("Create");
            menu.SetOpen(open);
        }

        void SetMode(string prefix)
        {
            menu.SetOpen(true);
            menu.ShowPage("Audio");
            GameObject.Find("World menu/Page").GetComponentsInChildren<Button>()
                .Single(b => b.name.StartsWith(prefix)).onClick.Invoke();
        }

        async Task Keys(params Key[] keys)
        {
            keyboard.MakeCurrent();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
            await Task.Delay(120);
        }
    }

    static async Task Until(Func<bool> ready, string step)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!ready())
        {
            if (DateTime.UtcNow > end) throw new Exception("Timed out waiting for " + step);
            await Task.Delay(30);
        }
    }
}
