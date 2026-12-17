using System.Text.RegularExpressions;

namespace KaraokeApp.Services;

/// <summary>
/// Слово-активатор: пока приложение открыто (Главная, Чарты, Поиск, Медиатека), можно сказать «Кара» или «Каратель» —
/// откроется окно помощника в голосовом режиме. Если после слова сразу сказана команда («Кара, включи следующий»), она отправляется сразу.
/// Распознавание — системное (iPhone: Speech, по возможности прямо на устройстве, без отправки звука). Выключено по умолчанию.
/// iPhone: работает только при открытом приложении. Android: пока только по тапу (бесконечное прослушивание даёт писк распознавателя).
/// </summary>
public static class WakeWord
{
    public static bool Supported =>
#if IOS
        true;
#else
        false;
#endif

    static readonly Regex Rx = new(@"(?<![а-яё])кара(?:тел[а-яё]*)?(?![а-яё])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool paused;
    static bool running;
    static CancellationTokenSource cts;
    public static string State = "выключено";

    public static void Pause()
    {
        paused = true;
        try { cts?.Cancel(); } catch { }
        State = "пауза (приложение не на экране)";
    }

    public static void Resume()
    {
        paused = false;
        if (!Supported || !KaratelVoice.Wake) { State = "выключено"; return; }
        MainThread.BeginInvokeOnMainThread(() => { _ = LoopAsync(); });
    }

    static bool PageAllows()
    {
        var p = Shell.Current?.CurrentPage;
        return p is Pages.HomePage || p is Pages.ChartsPage || p is Pages.SearchPage || p is Pages.LibraryPage;
    }

    static async Task LoopAsync()
    {
#if IOS
        if (running) return;
        running = true;
        var my = cts = new CancellationTokenSource();
        try
        {
            if (await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.Microphone>()) != PermissionStatus.Granted) { State = "нет доступа к микрофону"; Dbg.Log("кара", State); KaratelVoice.Wake = false; return; }
            var authTcs = new TaskCompletionSource<bool>();
            Speech.SFSpeechRecognizer.RequestAuthorization(s => authTcs.TrySetResult(s == Speech.SFSpeechRecognizerAuthorizationStatus.Authorized));
            if (!await authTcs.Task) { State = "нет доступа к распознаванию речи"; Dbg.Log("кара", State); KaratelVoice.Wake = false; return; }
            Dbg.Log("кара", "слушаю слово «Кара/Каратель»");
            while (!my.IsCancellationRequested && KaratelVoice.Wake && !paused)
            {
                if (VoiceInput.Listening || KaratelVoice.Speaking || Pages.KaratelPage.IsOpen || !PageAllows())
                {
                    State = "ждёт (другой экран или идёт разговор)";
                    await Task.Delay(1000, CancellationToken.None);
                    continue;
                }
                State = "слушает";
                var (hit, trailing) = await MainThread.InvokeOnMainThreadAsync(() => Session(my.Token));
                if (hit)
                {
                    Dbg.Log("кара", "услышал слово-активатор; продолжение: «" + trailing + "»");
                    State = "услышал";
                    MainThread.BeginInvokeOnMainThread(async () => { Haptic.Tap(); await Pages.KaratelPage.ShowAsync(true, trailing); });
                    await Task.Delay(2000, CancellationToken.None);
                }
                else await Task.Delay(250, CancellationToken.None);
            }
        }
        catch (Exception ex) { Dbg.Log("кара", "ошибка: " + ex.Message); }
        finally
        {
            running = false;
            try { var s = AVFoundation.AVAudioSession.SharedInstance(); s.SetCategory(AVFoundation.AVAudioSession.CategoryPlayback, out _); s.SetActive(true, out _); } catch { }
            if (!KaratelVoice.Wake) State = "выключено";
        }
#else
        await Task.CompletedTask;
#endif
    }

#if IOS
    /// <summary>Одна сессия прослушивания (до ~55 с). Возвращает, услышали ли слово, и что сказано после него.</summary>
    static async Task<(bool, string)> Session(CancellationToken ct)
    {
        var rec = new Speech.SFSpeechRecognizer(new Foundation.NSLocale("ru-RU"));
        if (!rec.Available) { await Task.Delay(2000); return (false, ""); }
        var session = AVFoundation.AVAudioSession.SharedInstance();
        // музыку не ставим на паузу и не портим звук наушников (A2DP, не телефонный профиль)
        session.SetCategory(AVFoundation.AVAudioSession.CategoryPlayAndRecord,
            AVFoundation.AVAudioSessionCategoryOptions.DefaultToSpeaker | AVFoundation.AVAudioSessionCategoryOptions.AllowBluetoothA2DP | AVFoundation.AVAudioSessionCategoryOptions.MixWithOthers, out _);
        session.SetActive(true, out _);

        var engine = new AVFoundation.AVAudioEngine();
        var req = new Speech.SFSpeechAudioBufferRecognitionRequest { ShouldReportPartialResults = true };
        try { if (rec.SupportsOnDeviceRecognition) req.RequiresOnDeviceRecognition = true; } catch { }
        var input = engine.InputNode;
        input.InstallTapOnBus(0, 1024, input.GetBusOutputFormat(0), (buf, when) => req.Append(buf));
        engine.Prepare();
        if (!engine.StartAndReturnError(out _)) { input.RemoveTapOnBus(0); return (false, ""); }

        string text = ""; DateTime changed = DateTime.UtcNow;
        var task = rec.GetRecognitionTask(req, (result, error) =>
        {
            var t = result?.BestTranscription?.FormattedString;
            if (!string.IsNullOrEmpty(t) && t != text) { text = t; changed = DateTime.UtcNow; }
        });
        var started = DateTime.UtcNow;
        bool hit = false; string trailing = "";
        try
        {
            while (!ct.IsCancellationRequested && (DateTime.UtcNow - started).TotalSeconds < 55)
            {
                await Task.Delay(120);
                if (paused || VoiceInput.Listening || KaratelVoice.Speaking || !PageAllows()) break;
                var m = Rx.Match(text ?? "");
                if (m.Success)
                {
                    // ждём конец фразы: если после «Кара» сразу команда — берём её
                    if ((DateTime.UtcNow - changed).TotalSeconds > 1.0)
                    {
                        hit = true;
                        trailing = (text.Substring(m.Index + m.Length)).Trim(' ', ',', '.', '!', '?', '-');
                        break;
                    }
                }
                else if (text.Length > 0 && (DateTime.UtcNow - changed).TotalSeconds > 4) { text = ""; }   // посторонняя речь — забываем
            }
        }
        finally { try { engine.Stop(); input.RemoveTapOnBus(0); req.EndAudio(); task?.Cancel(); } catch { } }
        return (hit, trailing);
    }
#endif
}
