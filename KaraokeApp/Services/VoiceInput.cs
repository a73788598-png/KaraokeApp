namespace KaraokeApp.Services;

/// <summary>
/// Голосовой ввод для Карателя: распознавание речи средствами самой системы (iPhone — Speech, Android — SpeechRecognizer).
/// Ключей не нужно; звук никуда, кроме системного распознавателя, не отправляется. Слушает, пока человек говорит, потом сам останавливается.
/// </summary>
public static class VoiceInput
{
    public static bool Listening { get; private set; }
    /// <summary>Громкость голоса 0..1 (для анимации шара в голосовом режиме).</summary>
    public static volatile float Level;
    static CancellationTokenSource cts;

    /// <summary>Остановить прослушивание досрочно (результат — то, что уже распознано).</summary>
    public static void Stop() { try { cts?.Cancel(); } catch { } }

    /// <summary>Слушать и вернуть распознанный текст (пусто — ничего не услышал или нет разрешения). partial вызывается на главном потоке.</summary>
    public static async Task<string> ListenAsync(Action<string> partial)
    {
        if (Listening) return "";
        Listening = true; Level = 0;
        Dbg.Log("голос", "слушаю (распознавание речи)");
        cts = new CancellationTokenSource();
        try
        {
            var st = await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.Microphone>());
            if (st != PermissionStatus.Granted) return "";
            return await MainThread.InvokeOnMainThreadAsync(() => ListenCore(partial, cts.Token));
        }
        catch { return ""; }
        finally { Listening = false; }
    }

    static Task<string> ListenCore(Action<string> partial, CancellationToken ct)
    {
#if IOS
        return ListenIos(partial, ct);
#elif ANDROID
        return ListenAndroid(partial, ct);
#else
        return Task.FromResult("");
#endif
    }

#if IOS
    static async Task<string> ListenIos(Action<string> partial, CancellationToken ct)
    {
        var authTcs = new TaskCompletionSource<bool>();
        Speech.SFSpeechRecognizer.RequestAuthorization(s => authTcs.TrySetResult(s == Speech.SFSpeechRecognizerAuthorizationStatus.Authorized));
        if (!await authTcs.Task) return "";

        var rec = new Speech.SFSpeechRecognizer(new Foundation.NSLocale("ru-RU"));
        if (!rec.Available) return "";
        try { Playback.Pause(); } catch { }

        var session = AVFoundation.AVAudioSession.SharedInstance();
        session.SetCategory(AVFoundation.AVAudioSession.CategoryPlayAndRecord, AVFoundation.AVAudioSessionCategoryOptions.DefaultToSpeaker | AVFoundation.AVAudioSessionCategoryOptions.AllowBluetooth, out _);
        try { session.SetMode(AVFoundation.AVAudioSession.ModeVoiceChat, out _); } catch { }   // эхоподавление: свой голос Карателя не слышится как речь
        session.SetActive(true, out _);
        try { session.OverrideOutputAudioPort(AVFoundation.AVAudioSessionPortOverride.Speaker, out _); } catch { }   // как кнопка «Динамик» в звонке: всегда громко, не в разговорный динамик

        var engine = new AVFoundation.AVAudioEngine();
        var req = new Speech.SFSpeechAudioBufferRecognitionRequest { ShouldReportPartialResults = true };
        // без интернета — распознаём прямо на телефоне (если язык поддерживает), чтобы простые команды работали офлайн
        try { if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet && rec.SupportsOnDeviceRecognition) req.RequiresOnDeviceRecognition = true; } catch { }
        // подсказка распознавателю: свои слова (иначе «Кара» слышится как «карась») и названия скачанных треков
        try
        {
            var hints = new List<string> { "Кара", "Каратель", "KaraNova", "Кара включи трек", "включи трек", "следующий трек", "предыдущий трек", "перемешай треки", "поставь на паузу" };
            foreach (var it in Library.Items.Take(150)) { if (!string.IsNullOrWhiteSpace(it.Title)) hints.Add(it.Title); if (!string.IsNullOrWhiteSpace(it.Artist)) hints.Add(it.Artist); }
            req.ContextualStrings = hints.Distinct().Take(300).ToArray();
        }
        catch { }
        var input = engine.InputNode;
        input.InstallTapOnBus(0, 1024, input.GetBusOutputFormat(0), (buf, when) =>
        {
            req.Append(buf);
            try
            {
                int n = (int)Math.Min(buf.FrameLength, 512);
                var ch0 = System.Runtime.InteropServices.Marshal.ReadIntPtr(buf.FloatChannelData);
                var arr = new float[n];
                System.Runtime.InteropServices.Marshal.Copy(ch0, arr, 0, n);
                double sum = 0; for (int i = 0; i < n; i++) sum += arr[i] * arr[i];
                Level = (float)Math.Clamp(Math.Sqrt(sum / Math.Max(1, n)) * 6, 0, 1);
            }
            catch { }
        });
        engine.Prepare();
        if (!engine.StartAndReturnError(out _)) { input.RemoveTapOnBus(0); return ""; }

        string text = "";
        var lastChange = DateTime.UtcNow;
        var started = DateTime.UtcNow;
        var task = rec.GetRecognitionTask(req, (result, error) =>
        {
            var t = result?.BestTranscription?.FormattedString;
            if (!string.IsNullOrEmpty(t) && t != text)
            {
                text = t; lastChange = DateTime.UtcNow;
                MainThread.BeginInvokeOnMainThread(() => partial?.Invoke(t));
            }
        });
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(150);
                var now = DateTime.UtcNow;
                if ((now - started).TotalSeconds > 14) break;                                   // слишком долго
                if (text.Length == 0 && (now - started).TotalSeconds > 6) break;                // молчит
                if (text.Length > 0 && (now - lastChange).TotalSeconds > 1.6) break;            // договорил
            }
        }
        finally
        {
            try { engine.Stop(); input.RemoveTapOnBus(0); req.EndAudio(); task?.Cancel(); } catch { }
            try { session.SetMode(AVFoundation.AVAudioSession.ModeDefault, out _); session.SetCategory(AVFoundation.AVAudioSession.CategoryPlayback, out _); session.SetActive(true, out _); } catch { }
        }
        return text;
    }
#endif

#if ANDROID
    sealed class Rl : Java.Lang.Object, Android.Speech.IRecognitionListener
    {
        public TaskCompletionSource<string> Done = new();
        public Action<string> Partial;
        public void OnBeginningOfSpeech() { }
        public void OnBufferReceived(byte[] buffer) { }
        public void OnEndOfSpeech() { }
        public void OnError(Android.Speech.SpeechRecognizerError error) => Done.TrySetResult("");
        public void OnEvent(int eventType, Android.OS.Bundle @params) { }
        public void OnReadyForSpeech(Android.OS.Bundle @params) { }
        public void OnRmsChanged(float rmsdB) { VoiceInput.Level = Math.Clamp((rmsdB + 2f) / 12f, 0f, 1f); }
        static string First(Android.OS.Bundle b)
        {
            var l = b?.GetStringArrayList(Android.Speech.SpeechRecognizer.ResultsRecognition);
            return l != null && l.Count > 0 ? l[0] : "";
        }
        public void OnPartialResults(Android.OS.Bundle partialResults) { var t = First(partialResults); if (t.Length > 0) Partial?.Invoke(t); }
        public void OnResults(Android.OS.Bundle results) => Done.TrySetResult(First(results));
    }

    static async Task<string> ListenAndroid(Action<string> partial, CancellationToken ct)
    {
        var ctx = Android.App.Application.Context;
        if (!Android.Speech.SpeechRecognizer.IsRecognitionAvailable(ctx)) return "";
        try { Playback.Pause(); } catch { }
        var sr = Android.Speech.SpeechRecognizer.CreateSpeechRecognizer(ctx);
        var l = new Rl { Partial = partial };
        sr.SetRecognitionListener(l);
        var intent = new Android.Content.Intent(Android.Speech.RecognizerIntent.ActionRecognizeSpeech);
        intent.PutExtra(Android.Speech.RecognizerIntent.ExtraLanguageModel, Android.Speech.RecognizerIntent.LanguageModelFreeForm);
        intent.PutExtra(Android.Speech.RecognizerIntent.ExtraLanguage, "ru-RU");
        intent.PutExtra(Android.Speech.RecognizerIntent.ExtraPartialResults, true);
        try { if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet) intent.PutExtra(Android.Speech.RecognizerIntent.ExtraPreferOffline, true); } catch { }
        sr.StartListening(intent);
        using var reg = ct.Register(() => MainThread.BeginInvokeOnMainThread(() => { try { sr.StopListening(); } catch { } }));
        var finished = await Task.WhenAny(l.Done.Task, Task.Delay(15000));
        try { sr.Destroy(); } catch { }
        return finished == l.Done.Task ? l.Done.Task.Result : "";
    }
#endif
}
