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
    static string keyCache;
    /// <summary>Ключ Gemini хранится в защищённом хранилище (Keychain / Keystore), не в обычных настройках. Старое значение переносится при первом чтении.</summary>
    public static string Key
    {
        get
        {
            if (keyCache != null) return keyCache;
            try
            {
                var v = SecureStorage.Default.GetAsync("gemini_key").GetAwaiter().GetResult();
                if (string.IsNullOrEmpty(v))
                {
                    var old = Preferences.Get("gemini_key", "");
                    if (!string.IsNullOrEmpty(old)) { SecureStorage.Default.SetAsync("gemini_key", old).GetAwaiter().GetResult(); v = old; }
                }
                Preferences.Remove("gemini_key");
                return keyCache = v ?? "";
            }
            catch { return keyCache = Preferences.Get("gemini_key", ""); }
        }
        set
        {
            var v = (value ?? "").Trim(); keyCache = v;
            try { if (v.Length == 0) SecureStorage.Default.Remove("gemini_key"); else SecureStorage.Default.SetAsync("gemini_key", v).GetAwaiter().GetResult(); Preferences.Remove("gemini_key"); }
            catch { Preferences.Set("gemini_key", v); }
        }
    }
    /// <summary>Адрес посредника (Cloudflare Worker) с общим ключом. Сам ключ в приложении не хранится.</summary>
    public const string ProxyUrl = "https://karanova-gemini.a73788598.workers.dev";
    public static bool UseProxy => Key.Length <= 20 && ProxyUrl.Length > 0;
    public static bool Enabled => Key.Length > 20 || ProxyUrl.Length > 0;
    public static string Status { get => Preferences.Get("gemini_status", ""); private set => Preferences.Set("gemini_status", value ?? ""); }

    // первая модель, которую отдаёт API; если её нет — пробуем следующую
    static readonly string[] ModelIds = { "gemini-3.8-flash", "gemini-3.5-flash", "gemini-3.5-flash-lite", "gemini-2.5-flash" };

    static bool running;
    public static event Action Changed;

    static DateTime lastFail = DateTime.MinValue;

    /// <summary>Мягкий запуск после сохранения трека: только если есть что разбирать и недавно не было ошибки.</summary>
    public static void StartAutoSoft()
    {
        if (running || !Enabled) return;
        if ((DateTime.UtcNow - lastFail).TotalMinutes < 5) return;
        try { if (!Library.Items.Any(x => x.HasLyrics && x.Mode == "neural" && NeedsAnalysis(x))) return; } catch { return; }
        StartAuto();
    }

    /// <summary>Перепроверить подпевки во всех треках с текстом. Ручные отметки (BackMarks/BackTimes) не трогаются: Gemini обновляет только свой результат AiBack.</summary>
    public static int RecheckAll()
    {
        int n = 0;
        try
        {
            foreach (var t in Library.Items.Where(x => x.HasLyrics && x.Mode == "neural").ToList())
            {
                t.AiBackPrev = t.AiBack;
                t.AiBackDone = false;
                n++;
            }
            if (n > 0) Library.Save();
        }
        catch { }
        if (n > 0) StartAuto();
        return n;
    }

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
                        lastFail = DateTime.UtcNow;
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
            "строки без скобок тоже могут быть подпевками. Строки, которые читает основной исполнитель, не включай. " +
            "Если в песне подпевок нет совсем (поёт один голос), верни пустой список. Не выдумывай: сомнительную строку лучше пропустить.\n" +
            "Ответь только JSON вида {\"backing\":[номера строк]}.\n\nТекст:\n" + sb;

        var body = new
        {
            contents = new[] { new { parts = new object[] {
                new { text = prompt },
                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0 }
        };
        string json = JsonSerializer.Serialize(body);

        string text = await GenerateAsync(json, ct);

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

    /// <summary>Запрос к Gemini (через общий сервер или по ключу пользователя); возвращает текст ответа.</summary>
    static async Task<string> GenerateAsync(string json, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(6), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        if (!UseProxy) http.DefaultRequestHeaders.Add("x-goog-api-key", Key);
        string lastErr = null;
        foreach (var model in ModelIds)
        {
            // 503 («модель перегружена»), 429, 500, 502, 504 у Gemini временные: пробуем ещё раз с паузой, потом следующую модель
            for (int attempt = 0; attempt < 3; attempt++)
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await Task.Run(() => http.PostAsync(UseProxy ? $"{ProxyUrl}/gemini?model={model}" : $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent", content, ct), ct);
                var raw = await resp.Content.ReadAsStringAsync(ct);
                int code = (int)resp.StatusCode;
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { lastErr = "модель " + model + " недоступна"; break; }
                if (!resp.IsSuccessStatusCode)
                {
                    string msg = raw;
                    try { msg = JsonDocument.Parse(raw).RootElement.GetProperty("error").GetProperty("message").GetString(); } catch { }
                    if (msg != null && msg.Length > 300) msg = msg.Substring(0, 300);
                    lastErr = $"{code}: {msg}";
                    bool temporary = code == 429 || code == 500 || code == 502 || code == 503 || code == 504;
                    if (!temporary) throw new Exception(lastErr);
                    if (attempt < 2) await Task.Delay(attempt == 0 ? 4000 : 10000, ct);
                    continue;
                }
                using var doc = JsonDocument.Parse(raw);
                return doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            }
        }
        throw new Exception(lastErr ?? "нет ответа");
    }

    /// <summary>
    /// Gemini слушает вокал и называет секунду начала каждой строки; потом время подтягивается к ближайшему
    /// настоящему началу голоса (±1 с). Возвращает строки с новым временем.
    /// </summary>
    public static async Task<List<LyricLine>> AlignAsync(TrackItem t, List<LyricLine> lines, CancellationToken ct)
    {
        var map = new List<int>();
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            var tx = (lines[i].Text ?? "").Trim();
            if (tx.Length == 0 || tx == "• • •") continue;
            map.Add(i);
            sb.Append(map.Count).Append(". ").AppendLine(tx);
        }
        if (map.Count < 3) throw new Exception("слишком мало строк текста");

        var wav = await Task.Run(() => MakeVocalWav16k(t.Id, ct), ct);
        double dur = (wav.Length - 44) / 32000.0;
        string prompt =
            $"Ты синхронизируешь текст песни со звуком. Дан звук вокала длиной {dur:0} секунд (основной голос и подпевки, без музыки) и текст по пронумерованным строкам.\n" +
            "Для каждой строки укажи, на какой секунде звука она НАЧИНАЕТСЯ — когда певец произносит её первое слово. Строки идут по порядку песни, время только растёт. " +
            "Подпевки и повторы тоже указывай, когда они звучат. Точность до 0,1 секунды. Не выдумывай: строку, которую не слышишь, пропусти.\n" +
            "Ответь только JSON вида {\"lines\":[{\"n\":1,\"start\":12.4}]}, start — число секунд от начала звука.\n\nТекст:\n" + sb;
        var body = new
        {
            contents = new[] { new { parts = new object[] {
                new { text = prompt },
                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0 }
        };
        string text = await GenerateAsync(JsonSerializer.Serialize(body), ct);

        var got = new double?[map.Count];
        using (var d = JsonDocument.Parse(text))
        {
            var arr = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement : d.RootElement.GetProperty("lines");
            foreach (var e in arr.EnumerateArray())
            {
                if (!e.TryGetProperty("n", out var nn) || !nn.TryGetInt32(out int n) || n < 1 || n > map.Count) continue;
                if (!e.TryGetProperty("start", out var st)) continue;
                double v;
                if (st.ValueKind == JsonValueKind.Number) v = st.GetDouble();
                else if (!double.TryParse(st.GetString()?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) continue;
                if (v >= 0 && v <= dur + 2) got[n - 1] = v;
            }
        }
        if (got.Count(x => x.HasValue) < map.Count * 0.7) throw new Exception("Gemini расставил время слишком немногим строкам");

        // пропущенные строки — между соседними известными (по прежним отступам)
        var tm = lines.Select(l => l.Time).ToArray();
        for (int k = 0; k < map.Count; k++) if (got[k].HasValue) tm[map[k]] = got[k].Value;
        for (int k = 0; k < map.Count; k++)
        {
            if (got[k].HasValue) continue;
            int i = map[k];
            int pk = k - 1; while (pk >= 0 && !got[pk].HasValue) pk--;
            if (pk >= 0) tm[i] = got[pk].Value + (lines[i].Time - lines[map[pk]].Time);
        }
        for (int i = 0; i < lines.Count; i++)
        {
            if (map.Contains(i)) continue;   // пустые строки и «• • •» — рядом с предыдущей
            tm[i] = i > 0 ? tm[i - 1] + 0.05 : 0;
        }

        // подтягиваем к ближайшему началу голоса
        try
        {
            var on = VocalTiming.Load(t.Id).Onsets;
            if (on != null && on.Length > 0)
                for (int i = 0; i < tm.Length; i++)
                {
                    if (!map.Contains(i)) continue;
                    double best = tm[i], bd = 1.0;
                    foreach (var o in on) { double dd = Math.Abs(o - tm[i]); if (dd < bd) { bd = dd; best = o; } }
                    tm[i] = Math.Max(0, best - 0.1);
                }
        }
        catch { }
        for (int i = 1; i < tm.Length; i++) if (tm[i] < tm[i - 1] + 0.05) tm[i] = tm[i - 1] + 0.05;
        return lines.Select((l, i) => new LyricLine { Time = tm[i], Text = l.Text }).ToList();
    }

    /// <summary>Gemini слушает вокал и записывает текст песни (подпевки — в скобках).</summary>
    public static async Task<string> TranscribeAsync(TrackItem t, CancellationToken ct)
    {
        var wav = await Task.Run(() => MakeVocalWav16k(t.Id, ct), ct);
        double dur = (wav.Length - 44) / 32000.0;
        string prompt =
            $"Ты записываешь слова песни на слух. Дан звук вокала длиной {dur:0} секунд (основной голос и подпевки, без музыки). Название: «{t.Title}», исполнитель: {t.Artist}.\n" +
            "Запиши ВЕСЬ текст песни от начала до конца на том языке, на котором поют, по одной фразе на строку, в порядке звучания. Повторы (припев) записывай каждый раз полностью. " +
            "Подпевки, отклики и выкрики (например «да-да», «эй», «воу») пиши в круглых скобках в конце строки или отдельной строкой в скобках. Без таймкодов, без пояснений, не выдумывай слов, которых не слышишь. " +
            "Ответь только JSON вида {\"lines\":[\"первая строка\",\"вторая строка\"]}.";
        var body = new
        {
            contents = new[] { new { parts = new object[] {
                new { text = prompt },
                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0 }
        };
        string text = await GenerateAsync(JsonSerializer.Serialize(body), ct);
        var res = new List<string>();
        using (var d = JsonDocument.Parse(text))
        {
            var arr = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement : d.RootElement.GetProperty("lines");
            foreach (var e in arr.EnumerateArray())
            {
                var s = e.ValueKind == JsonValueKind.String ? e.GetString() : (e.TryGetProperty("text", out var tx) ? tx.GetString() : null);
                if (!string.IsNullOrWhiteSpace(s)) res.Add(s.Trim());
            }
        }
        if (res.Count < 3) throw new Exception("Gemini не расслышал слов");
        return string.Join("\n", res);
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
