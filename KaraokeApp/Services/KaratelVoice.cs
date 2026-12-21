using System.Text;
using System.Text.Json;

namespace KaraokeApp.Services;

/// <summary>
/// Голос Карателя. Основной — Gemini TTS через наш Worker (маршрут /tts, ключ только на сервере). Если сервер/квота недоступны —
/// запасной системный голос телефона (iPhone: AVSpeechSynthesizer, Android: TextToSpeech).
/// </summary>
public static class KaratelVoice
{
    public static readonly (string Id, string Name)[] Voices =
    {
        ("Kore", "Kore — уверенный"), ("Puck", "Puck — бодрый"), ("Charon", "Charon — спокойный"), ("Fenrir", "Fenrir — азартный"),
        ("Aoede", "Aoede — лёгкий"), ("Leda", "Leda — молодой"), ("Zephyr", "Zephyr — яркий"), ("Orus", "Orus — твёрдый"),
        ("Callirrhoe", "Callirrhoe — непринуждённый"), ("Autonoe", "Autonoe — звонкий"),
    };

    /// <summary>voice — озвучивать, когда говорил голосом (по умолчанию); always — всегда; off — выключено.</summary>
    public static string Mode
    {
        get { var m = Preferences.Get("kv_mode", "voice"); return m is "voice" or "always" or "off" ? m : "voice"; }
        set { if (value is "voice" or "always" or "off") Preferences.Set("kv_mode", value); }
    }
    public static string Voice
    {
        get { var v = Preferences.Get("kv_voice", "Kore"); return Voices.Any(x => x.Id == v) ? v : "Kore"; }   // только известные голоса — имя идёт на сервер и в имя кэша
        set { if (Voices.Any(x => x.Id == value)) Preferences.Set("kv_voice", value); }
    }
    public static bool Wake { get => Preferences.Get("kv_wake", false); set { Preferences.Set("kv_wake", value); if (value) WakeWord.Resume(); else WakeWord.Pause(); } }

    public static bool Speaking { get; private set; }
    /// <summary>Громкость собственного голоса 0..1 (шар в голосовом режиме «дышит» в такт).</summary>
    public static volatile float Level;
    /// <summary>Откуда сейчас идёт голос: gemini / система (для Debug).</summary>
    public static string LastSource = "";

    static CancellationTokenSource cts;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 25_000_000 };

    public static void Stop()
    {
        try { cts?.Cancel(); } catch { }
        StopPlatform();
    }

    public static async Task SpeakAsync(string text, string voice = null)
    {
        text = Clean(text);
        if (text.Length == 0) return;
        if (text.Length > 1500) text = text[..1500];
        if (voice != null && !Voices.Any(x => x.Id == voice)) voice = null;
        Stop();
        var my = cts = new CancellationTokenSource();
        var ct = my.Token;
        Speaking = true;
        try
        {
            byte[] wav = null;
            // короткие фразы (ответы на простые команды: «Перемешал треки») запоминаем на телефоне — со второго раза звучат мгновенно и без интернета
            string cacheFile = null;
            if (text.Length <= 45 || InPack(text))
            {
                try
                {
                    cacheFile = CachePath(voice ?? Voice, text);
                    if (File.Exists(cacheFile)) wav = await File.ReadAllBytesAsync(cacheFile, ct);
                }
                catch { }
            }
            bool online = true;
            try { online = Connectivity.Current.NetworkAccess == NetworkAccess.Internet; } catch { }
            if (wav == null && online)
            {
                try { wav = await FetchAsync(text, voice ?? Voice, ct); }
                catch (Exception ex) { Dbg.Log("голос", "Gemini TTS не получился: " + ex.Message); }
                if (wav != null && wav.Length > 100 && cacheFile != null) { try { await File.WriteAllBytesAsync(cacheFile, wav, ct); } catch { } }
            }
            if (ct.IsCancellationRequested) return;
            if (wav != null && wav.Length > 100)
            {
                LastSource = "gemini";
                Dbg.Log("голос", $"говорит Gemini ({wav.Length / 1024} КБ)");
                if (await PlayWav(wav, ct)) return;
            }
            LastSource = "система";
            Dbg.Log("голос", "говорит системный голос (запасной)");
            await SystemSpeak(text, ct);
        }
        catch (Exception ex) { Dbg.Log("голос", "ошибка озвучки: " + ex.Message); }
        finally { if (cts == my) { Speaking = false; Level = 0; } }
    }

    static string CachePath(string voice, string text)
    {
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(voice + "|" + text)))[..24];
        var dir = Path.Combine(FileSystem.CacheDirectory, "tts"); Directory.CreateDirectory(dir);
        return Path.Combine(dir, key + ".wav");
    }

    static bool prefetching;
    public static bool PackBusy => prefetching;

    /// <summary>Подпись прогресса пака в мегабайтах: «Скачано 12,4 МБ из ~48 МБ».</summary>
    public static string PackSizeText(int have, int total, long bytes)
    {
        double mb = bytes / 1048576.0;
        double est = have >= total && total > 0 ? mb : (have >= 8 ? mb / have * total : 48.0);
        if (est < mb) est = mb;
        return have >= total && total > 0 ? $"Скачано {mb:0.#} МБ — всё готово" : $"Скачано {mb:0.#} МБ из ~{est:0} МБ";
    }

    public const long MaxPackBytes = 72L * 1024 * 1024;

    static string TtsDir() { var d = Path.Combine(FileSystem.CacheDirectory, "tts"); return d; }

    /// <summary>Сколько байт занимают озвученные фразы в кэше телефона.</summary>
    public static long PackBytes()
    {
        try { var d = TtsDir(); return Directory.Exists(d) ? new DirectoryInfo(d).EnumerateFiles().Sum(f => f.Length) : 0; } catch { return 0; }
    }

    /// <summary>Перед скачиванием убираем файлы, которые не относятся к пакy текущего голоса (старые голоса, случайные фразы), чтобы не раздувать размер.</summary>
    static void TrimCache(string voice)
    {
        try
        {
            var d = TtsDir(); if (!Directory.Exists(d)) return;
            var keep = new HashSet<string>(PackTexts().Select(t => Path.GetFileName(CachePath(voice, t))));
            foreach (var f in new DirectoryInfo(d).EnumerateFiles().OrderBy(x => x.LastWriteTimeUtc).ToList())
            {
                if (PackBytes() < 40L * 1024 * 1024) break;
                if (!keep.Contains(f.Name)) { try { f.Delete(); } catch { } }
            }
        }
        catch { }
    }

    static IEnumerable<string> PackTexts() => Karatel.PackPhrases.Select(Clean).Where(x => x.Length > 0).Distinct();
    static bool InPack(string cleaned) => PackTexts().Contains(cleaned);

    /// <summary>Сколько фраз офлайн-пака уже лежит на телефоне для выбранного голоса: (есть, всего).</summary>
    public static (int Have, int Total) PackStatus()
    {
        string v = Voice; int have = 0, total = 0;
        foreach (var t in PackTexts()) { total++; try { if (File.Exists(CachePath(v, t))) have++; } catch { } }
        return (have, total);
    }

    /// <summary>Офлайн-пак Карателя: скачивает голосом Gemini все фиксированные ответы (команды и частые вопросы), чтобы они звучали без интернета.</summary>
    public static async Task<string> DownloadPackAsync(Action<int, int, long> progress = null)
    {
        if (prefetching) return "Уже скачивается…";
        try { if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return "Нет интернета: скачайте пак, когда он появится."; } catch { return "Нет интернета."; }
        prefetching = true;
        string v = Voice;
        try
        {
            TrimCache(v);
            var all = PackTexts().ToList();
            int total = all.Count, done = all.Count(t => File.Exists(CachePath(v, t))), fail = 0, streak = 0;
            long bytes = PackBytes();
            string stopMsg = null;
            DateTime resumeAt = DateTime.MinValue; int pauses = 0, lastDone = -1;
            void Report() { int d = done; long b2 = bytes; try { MainThread.BeginInvokeOnMainThread(() => progress?.Invoke(d, total, b2)); } catch { } }
            Report();
            var todo = new Queue<string>(all.Where(t => !File.Exists(CachePath(v, t))));
            // 3 фразы одновременно: у Gemini генерация одной фразы ~3–6 с, по одной это 10+ минут
            const int Parallel = 6;   // готовые фразы берутся из общего кэша сервера мгновенно, новые генерирует Gemini
            async Task Worker()
            {
                while (stopMsg == null)
                {
                    string text;
                    // общая пауза при лимите Gemini: ждём и продолжаем сами
                    for (DateTime ra; (ra = resumeAt) > DateTime.UtcNow && stopMsg == null; ) await Task.Delay(1000);
                    if (stopMsg != null) return;
                    lock (todo) { if (todo.Count == 0) return; text = todo.Dequeue(); }
                    if (Voice != v) { stopMsg = "Голос сменили — запустите скачивание ещё раз."; return; }
                    string f = CachePath(v, text);
                    byte[] wav = null;
                    for (int tries = 0; tries < 3 && wav == null; tries++)
                    {
                        try { wav = await FetchAsync(text, v, CancellationToken.None, true); } catch { }
                        if (wav == null) await Task.Delay(1500 * (tries + 1));   // 1,5 → 3 → 4,5 с
                    }
                    if (wav != null && wav.Length > 100)
                    {
                        await File.WriteAllBytesAsync(f, wav);
                        lock (todo) { streak = 0; done++; bytes += wav.Length; }
                        if (bytes > MaxPackBytes) { Dbg.Log("голос", "офлайн-пак: достигнут предел размера"); stopMsg = "Достигнут предел размера пака (72 МБ). Остальное докачивать не будем."; }
                    }
                    else
                    {
                        bool stop = false;
                        lock (todo)
                        {
                            fail++; streak++;
                            todo.Enqueue(text);   // вернуть фразу в очередь, не терять
                            if (streak >= 6)
                            {
                                streak = 0;
                                if (done > lastDone) { pauses = 0; lastDone = done; }
                                pauses++;
                                if (pauses > 8) stop = true;                          // ~8 пауз подряд без прогресса
                                else resumeAt = DateTime.UtcNow.AddSeconds(45);       // пауза и продолжаем
                            }
                        }
                        if (stop) { Dbg.Log("голос", $"офлайн-пак: остановка после серии отказов, скачано {done} из {total}"); stopMsg = $"Остановился на {done} из {total}: сервер озвучки отказывает (лимит или перегрузка Gemini). Нажмите кнопку позже — продолжит с того же места."; }
                    }
                    Report();
                }
            }
            await Task.WhenAll(Enumerable.Range(0, Parallel).Select(_ => Task.Run(Worker)));
            if (stopMsg != null) return stopMsg;
            Dbg.Log("голос", $"офлайн-пак голоса {v}: {done} из {total}");
            return fail == 0 || done >= total ? "Готово: пак скачан, Каратель говорит голосом " + v + " и без интернета." : $"Скачано {done} из {total}. Остальное — позже (лимит или сеть).";
        }
        catch (Exception ex) { Dbg.Log("голос", "офлайн-пак: " + ex.Message); return "Не получилось: " + ex.Message; }
        finally { prefetching = false; }
    }

    /// <summary>Убираем эмодзи и разметку, чтобы голос не «читал» значки.</summary>
    static string Clean(string t)
    {
        if (string.IsNullOrWhiteSpace(t)) return "";
        var sb = new StringBuilder();
        foreach (var r in t.EnumerateRunes())
        {
            if (r.Value > 0xFFFF) continue;                       // эмодзи вне BMP
            if (r.Value >= 0x2600 && r.Value <= 0x27BF) continue; // значки и дингбаты
            if (r.Value == '*' || r.Value == '#' || r.Value == '_' || r.Value == '`') continue;
            sb.Append(r.ToString());
        }
        return sb.ToString().Replace("  ", " ").Trim();
    }

    static async Task<byte[]> FetchAsync(string text, string voice, CancellationToken ct, bool pack = false)
    {
        var body = JsonSerializer.Serialize(pack ? new { text, voice, pack = true } : new { text, voice, pack = false });
        if (Stats.Banned) return null;
        using var rq = new HttpRequestMessage(HttpMethod.Post, GeminiBack.ProxyUrl + "/tts") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        rq.Headers.Add("x-dev", Stats.DeviceId);
        using var resp = await Http.SendAsync(rq, ct);
        if (!resp.IsSuccessStatusCode) { Dbg.Log("голос", "/tts вернул " + (int)resp.StatusCode); return null; }
        if (resp.Content.Headers.ContentLength > 25_000_000) { Dbg.Log("голос", "/tts: слишком большой ответ"); return null; }
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

#if IOS
    static AVFoundation.AVAudioPlayer player;
    static AVFoundation.AVSpeechSynthesizer synth;

    static void StopPlatform()
    {
        try { player?.Stop(); } catch { }
        try { synth?.StopSpeaking(AVFoundation.AVSpeechBoundary.Immediate); } catch { }
    }

    /// <summary>Всегда громкий динамик (не разговорный у уха): режим «звонка» по умолчанию уводит звук в разговорный динамик, и Каратель слышал сам себя.</summary>
    public static void ForceSpeaker()
    {
        try
        {
            var ses = AVFoundation.AVAudioSession.SharedInstance();
            ses.SetCategory(AVFoundation.AVAudioSession.CategoryPlayAndRecord,
                AVFoundation.AVAudioSessionCategoryOptions.DefaultToSpeaker | AVFoundation.AVAudioSessionCategoryOptions.AllowBluetoothA2DP, out _);
            ses.SetActive(true, out _);
            ses.OverrideOutputAudioPort(AVFoundation.AVAudioSessionPortOverride.Speaker, out _);
        }
        catch { }
    }

    static async Task<bool> PlayWav(byte[] wav, CancellationToken ct)
    {
        try
        {
            var p = AVFoundation.AVAudioPlayer.FromData(Foundation.NSData.FromArray(wav), out var err);
            if (p == null) { Dbg.Log("голос", "AVAudioPlayer: " + err?.LocalizedDescription); return false; }
            player = p;
            p.Volume = 1f;
            ForceSpeaker();
            p.MeteringEnabled = true;
            p.PrepareToPlay(); p.Play();
            while (p.Playing && !ct.IsCancellationRequested)
            {
                await Task.Delay(40);
                try { p.UpdateMeters(); Level = Math.Clamp((p.AveragePower(0) + 42f) / 42f, 0f, 1f); } catch { }
            }
            if (ct.IsCancellationRequested) p.Stop();
            return true;
        }
        catch (Exception ex) { Dbg.Log("голос", "PlayWav: " + ex.Message); return false; }
    }

    static async Task SystemSpeak(string text, CancellationToken ct)
    {
        ForceSpeaker();
        synth ??= new AVFoundation.AVSpeechSynthesizer();
        var u = new AVFoundation.AVSpeechUtterance(text) { Voice = AVFoundation.AVSpeechSynthesisVoice.FromLanguage("ru-RU"), Rate = 0.5f };
        synth.SpeakUtterance(u);
        await Task.Delay(300);
        var rnd = new Random();
        while (synth.Speaking && !ct.IsCancellationRequested) { Level = 0.25f + (float)rnd.NextDouble() * 0.5f; await Task.Delay(60); }
        if (ct.IsCancellationRequested) synth.StopSpeaking(AVFoundation.AVSpeechBoundary.Immediate);
    }
#elif ANDROID
    static Android.Media.MediaPlayer mp;
    static Android.Speech.Tts.TextToSpeech tts;

    sealed class TtsInit : Java.Lang.Object, Android.Speech.Tts.TextToSpeech.IOnInitListener
    {
        public TaskCompletionSource<bool> Ready = new();
        public void OnInit(Android.Speech.Tts.OperationResult status) => Ready.TrySetResult(status == Android.Speech.Tts.OperationResult.Success);
    }

    static void StopPlatform()
    {
        try { mp?.Stop(); } catch { }
        try { tts?.Stop(); } catch { }
    }

    static async Task<bool> PlayWav(byte[] wav, CancellationToken ct)
    {
        try
        {
            var file = System.IO.Path.Combine(FileSystem.CacheDirectory, "karatel_tts.wav");
            await File.WriteAllBytesAsync(file, wav, ct);
            var p = new Android.Media.MediaPlayer();
            mp = p;
            p.SetDataSource(file);
            p.Prepare();
            p.Start();
            var rnd = new Random();
            while (p.IsPlaying && !ct.IsCancellationRequested) { Level = 0.25f + (float)rnd.NextDouble() * 0.55f; await Task.Delay(60); }
            try { if (ct.IsCancellationRequested) p.Stop(); p.Release(); } catch { }
            return true;
        }
        catch (Exception ex) { Dbg.Log("голос", "PlayWav: " + ex.Message); return false; }
    }

    static async Task SystemSpeak(string text, CancellationToken ct)
    {
        if (tts == null)
        {
            var init = new TtsInit();
            tts = new Android.Speech.Tts.TextToSpeech(Android.App.Application.Context, init);
            if (!await init.Ready.Task) { tts = null; return; }
            try { tts.SetLanguage(new Java.Util.Locale("ru", "RU")); } catch { }
        }
        tts.Speak(text, Android.Speech.Tts.QueueMode.Flush, null, "karatel");
        // ждём, пока движок реально начнёт говорить (раньше выходили через 0,4 с, пока он ещё не начал)
        for (int i = 0; i < 50 && !tts.IsSpeaking && !ct.IsCancellationRequested; i++) await Task.Delay(60);
        var rnd = new Random();
        while (tts.IsSpeaking && !ct.IsCancellationRequested) { Level = 0.25f + (float)rnd.NextDouble() * 0.5f; await Task.Delay(60); }
        if (ct.IsCancellationRequested) tts.Stop();
        else await Task.Delay(600);   // хвост звука затихает, иначе микрофон его услышит
    }
#else
    static void StopPlatform() { }
    static Task<bool> PlayWav(byte[] wav, CancellationToken ct) => Task.FromResult(false);
    static Task SystemSpeak(string text, CancellationToken ct) => Task.CompletedTask;
#endif
}
