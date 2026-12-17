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
    public static string Mode { get => Preferences.Get("kv_mode", "voice"); set => Preferences.Set("kv_mode", value); }
    public static string Voice { get => Preferences.Get("kv_voice", "Kore"); set { Preferences.Set("kv_voice", value); _ = Task.Run(async () => { await Task.Delay(4000); await PrefetchAsync(); }); } }
    public static bool Wake { get => Preferences.Get("kv_wake", false); set { Preferences.Set("kv_wake", value); if (value) WakeWord.Resume(); else WakeWord.Pause(); } }

    public static bool Speaking { get; private set; }
    /// <summary>Громкость собственного голоса 0..1 (шар в голосовом режиме «дышит» в такт).</summary>
    public static volatile float Level;
    /// <summary>Откуда сейчас идёт голос: gemini / система (для Debug).</summary>
    public static string LastSource = "";

    static CancellationTokenSource cts;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public static void Stop()
    {
        try { cts?.Cancel(); } catch { }
        StopPlatform();
    }

    public static async Task SpeakAsync(string text, string voice = null)
    {
        text = Clean(text);
        if (text.Length == 0) return;
        Stop();
        var my = cts = new CancellationTokenSource();
        var ct = my.Token;
        Speaking = true;
        try
        {
            byte[] wav = null;
            // короткие фразы (ответы на простые команды: «Перемешал треки») запоминаем на телефоне — со второго раза звучат мгновенно и без интернета
            string cacheFile = null;
            if (text.Length <= 45)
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

    /// <summary>Заранее скачивает голосом Gemini все фиксированные ответы на простые команды, чтобы они звучали мгновенно и без интернета.
    /// Делается один раз для выбранного голоса, при интернете, тихо в фоне.</summary>
    public static async Task PrefetchAsync()
    {
        if (prefetching || Mode == "off") return;
        string v = Voice;
        if (Preferences.Get("kv_prefetch_" + v, 0) == Karatel.PhrasesVersion) return;
        try { if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return; } catch { return; }
        prefetching = true;
        try
        {
            int ok = 0;
            foreach (var phrase in Karatel.FixedReplies)
            {
                string text = Clean(phrase);
                if (text.Length == 0) continue;
                string f = CachePath(v, text);
                if (File.Exists(f)) { ok++; continue; }
                if (Voice != v) return;                         // голос сменили — начнём заново позже
                var wav = await FetchAsync(text, v, CancellationToken.None);
                if (wav != null && wav.Length > 100) { await File.WriteAllBytesAsync(f, wav); ok++; }
                await Task.Delay(1500);                         // не частим: у TTS на Worker есть лимит
            }
            if (ok >= Karatel.FixedReplies.Count) Preferences.Set("kv_prefetch_" + v, Karatel.PhrasesVersion);
            Dbg.Log("голос", $"заготовки фраз для голоса {v}: {ok} из {Karatel.FixedReplies.Count}");
        }
        catch (Exception ex) { Dbg.Log("голос", "заготовки фраз: " + ex.Message); }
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

    static async Task<byte[]> FetchAsync(string text, string voice, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { text, voice });
        using var resp = await Http.PostAsync(GeminiBack.ProxyUrl + "/tts", new StringContent(body, Encoding.UTF8, "application/json"), ct);
        if (!resp.IsSuccessStatusCode) { Dbg.Log("голос", "/tts вернул " + (int)resp.StatusCode); return null; }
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

    static async Task<bool> PlayWav(byte[] wav, CancellationToken ct)
    {
        try
        {
            var p = AVFoundation.AVAudioPlayer.FromData(Foundation.NSData.FromArray(wav), out var err);
            if (p == null) { Dbg.Log("голос", "AVAudioPlayer: " + err?.LocalizedDescription); return false; }
            player = p;
            p.MeteringEnabled = true;
            p.Prepare(); p.Play();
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
        await Task.Delay(400);
        var rnd = new Random();
        while (tts.IsSpeaking && !ct.IsCancellationRequested) { Level = 0.25f + (float)rnd.NextDouble() * 0.5f; await Task.Delay(60); }
        if (ct.IsCancellationRequested) tts.Stop();
    }
#else
    static void StopPlatform() { }
    static Task<bool> PlayWav(byte[] wav, CancellationToken ct) => Task.FromResult(false);
    static Task SystemSpeak(string text, CancellationToken ct) => Task.CompletedTask;
#endif
}
