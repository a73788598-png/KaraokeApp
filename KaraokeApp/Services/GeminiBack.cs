using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Определение подпевок через Gemini (ключ пользователя, хранится только на телефоне).
/// Gemini слушает дорожку голоса (без музыки) вместе с пронумерованным текстом и называет строки,
/// которые поёт не основной вокалист (подпевки, хор, голоса на фоне). Работает в фоне, по одному треку.
/// Ключ нигде не сохраняется в коде и не попадает в репозиторий.
/// </summary>
public static class GeminiBack
{
    public static string Key { get => Preferences.Get("gemini_key", ""); set => Preferences.Set("gemini_key", (value ?? "").Trim()); }
    /// <summary>Адрес посредника (Cloudflare Worker) с общим ключом. Сам ключ в приложении не хранится.</summary>
    public const string ProxyUrl = "https://karanova-gemini.a73788598.workers.dev";
    public static bool UseProxy => Key.Length <= 20 && ProxyUrl.Length > 0;
    public static bool Enabled => Key.Length > 20 || ProxyUrl.Length > 0;
    public static string Status { get => Preferences.Get("gemini_status", ""); private set => Preferences.Set("gemini_status", value ?? ""); }

    // первая модель, которую отдаёт API; если её нет — пробуем следующую
    static readonly string[] ModelIds = { "gemini-3.8-flash", "gemini-3.5-flash", "gemini-2.5-flash" };

    static bool running;
    public static event Action Changed;

    public static void StartAuto()
    {
        if (running || !Enabled) return;
        running = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(20000);
                while (Enabled)
                {
                    var t = Library.Items.FirstOrDefault(x => x.HasLyrics && x.Mode == "neural" && NeedsAnalysis(x));
                    if (t == null) break;
                    try
                    {
                        Status = $"Анализирую подпевки: {t.Title}…"; Changed?.Invoke();
                        await AnalyzeAsync(t, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        Status = "Ошибка: " + ex.Message;
                        Changed?.Invoke();
                        break;   // ключ неверный/нет сети — не долбим дальше
                    }
                    await Task.Delay(3000);
                }
                if (!Status.StartsWith("Ошибка")) Status = "Готово: подпевки определены";
                Changed?.Invoke();
            }
            finally { running = false; }
        });
    }

    static int LineCount(TrackItem t) => LyricLine.ParseLrc(t.SyncedLyrics).Count;
    public static bool NeedsAnalysis(TrackItem t) => !(t.AiBackDone && t.AiBackLines == LineCount(t));

    public static HashSet<int> Parse(string s)
    {
        var set = new HashSet<int>();
        if (string.IsNullOrEmpty(s)) return set;
        foreach (var p in s.Split(';')) if (int.TryParse(p, out int i)) set.Add(i);
        return set;
    }

    public static async Task AnalyzeAsync(TrackItem t, CancellationToken ct)
    {
        var lines = LyricLine.ParseLrc(t.SyncedLyrics);
        var map = new List<int>();   // номер для Gemini (с 1) → индекс строки
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            var tx = (lines[i].Text ?? "").Trim();
            if (tx.Length == 0 || tx == "• • •") continue;
            map.Add(i);
            sb.Append(map.Count).Append(". ").AppendLine(tx);
        }
        if (map.Count == 0) { t.AiBackDone = true; t.AiBackLines = lines.Count; t.AiBack = ""; Library.Save(); return; }

        var wav = await Task.Run(() => MakeVocalWav16k(t.Id, ct), ct);
        string prompt =
            "Ты разбираешь песню. Дан звук только вокала (основной голос и подпевки вместе, без музыки) и текст по пронумерованным строкам.\n" +
            "Определи, какие строки поёт или произносит НЕ основной исполнитель, а подпевки: бэк-вокал, хор, возгласы и ад-либы на фоне, " +
            "голоса, звучащие позади основного (например, дикторы или «новости» фоном). Скобки в тексте часто, но не всегда означают подпевки; " +
            "строки без скобок тоже могут быть подпевками. Строки, которые читает основной исполнитель, не включай.\n" +
            "Ответь только JSON вида {\"backing\":[номера строк]}.\n\nТекст:\n" + sb;

        var body = new
        {
            contents = new[] { new { parts = new object[] {
                new { text = prompt },
                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0 }
        };
        string json = JsonSerializer.Serialize(body);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
        if (!UseProxy) http.DefaultRequestHeaders.Add("x-goog-api-key", Key);
        string text = null; string lastErr = null;
        foreach (var model in ModelIds)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var resp = await Task.Run(() => http.PostAsync(UseProxy ? $"{ProxyUrl}/gemini?model={model}" : $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent", content, ct), ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { lastErr = "модель " + model + " недоступна"; continue; }
            if (!resp.IsSuccessStatusCode)
            {
                string msg = raw;
                try { msg = JsonDocument.Parse(raw).RootElement.GetProperty("error").GetProperty("message").GetString(); } catch { }
                throw new Exception($"{(int)resp.StatusCode}: {msg}");
            }
            using var doc = JsonDocument.Parse(raw);
            text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            break;
        }
        if (text == null) throw new Exception(lastErr ?? "нет ответа");

        var res = new List<int>();
        using (var d = JsonDocument.Parse(text))
        {
            var arr = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement : d.RootElement.GetProperty("backing");
            foreach (var e in arr.EnumerateArray())
                if (e.TryGetInt32(out int n) && n >= 1 && n <= map.Count) res.Add(map[n - 1]);
        }
        t.AiBack = string.Join(";", res.Distinct().OrderBy(x => x));
        t.AiBackDone = true;
        t.AiBackLines = lines.Count;
        Library.Save();
    }

    /// <summary>Основной голос + подпевки, моно, 16 кГц: около 6 МБ на трек.</summary>
    static byte[] MakeVocalWav16k(string id, CancellationToken ct)
    {
        using var a = File.OpenRead(Library.LeadPath(id));
        using var b = File.OpenRead(Library.BackPath(id));
        long frames = Math.Min(a.Length, b.Length) / 4;
        long outN = frames * 16000 / 44100;
        var pcm = new byte[outN * 2];
        const int Chunk = 44100 * 4;   // секунда
        var ba = new byte[Chunk * 4]; var bb = new byte[Chunk * 4];
        long done = 0; long outPos = 0;
        double acc = 0; int cnt = 0; double step = 0;
        while (done < frames)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(Chunk, frames - done);
            a.ReadExactly(ba, 0, n * 4); b.ReadExactly(bb, 0, n * 4);
            for (int i = 0; i < n; i++)
            {
                int o = i * 4;
                double m = ((short)(ba[o] | ba[o + 1] << 8) + (short)(ba[o + 2] | ba[o + 3] << 8)
                          + (short)(bb[o] | bb[o + 1] << 8) + (short)(bb[o + 2] | bb[o + 3] << 8)) * 0.25;
                acc += m; cnt++; step += 16000.0 / 44100.0;
                if (step >= 1.0 && outPos < outN)
                {
                    step -= 1.0;
                    short v = (short)Math.Clamp(acc / cnt * 1.5, -32768, 32767);
                    pcm[outPos * 2] = (byte)(v & 0xFF); pcm[outPos * 2 + 1] = (byte)(v >> 8);
                    outPos++; acc = 0; cnt = 0;
                }
            }
            done += n;
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length); w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }
}
