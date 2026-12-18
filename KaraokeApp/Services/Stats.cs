using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KaraokeApp.Services;

/// <summary>
/// Общая статистика карточки трека (просмотры, прослушивания, «сделали караоке», сердечки) и бан по устройству.
/// Счётчики хранит наш сервер (Worker + база D1). Без интернета события копятся на телефоне и уходят позже.
/// </summary>
public static class Stats
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static string Url => GeminiBack.ProxyUrl + "/stats";

    public record Counts(long V, long L, long C, long H);

    public class BanInfo
    {
        public bool Perm { get; set; }
        public long Until { get; set; }
        public string Reason { get; set; }
        public int Level { get; set; }
        /// <summary>true — полный бан: приложение не работает совсем (экран без «Закрыть», музыка не играет).</summary>
        public bool Hard { get; set; }
    }

    class Ev { public string ev { get; set; } public string k { get; set; } public string t { get; set; } }

    // ---------- id устройства ----------
    static string devId;
    /// <summary>Постоянный id устройства: Android — из ANDROID_ID (переживает переустановку), iOS — Keychain, запасной — файл настроек.</summary>
    public static string DeviceId
    {
        get
        {
            if (devId != null) return devId;
            try
            {
#if ANDROID
                var aid = Android.Provider.Settings.Secure.GetString(Android.App.Application.Context.ContentResolver, Android.Provider.Settings.Secure.AndroidId);
                if (!string.IsNullOrEmpty(aid))
                {
                    var h = SHA256.HashData(Encoding.UTF8.GetBytes("karanova|" + aid));
                    devId = "a" + Convert.ToHexString(h)[..40].ToLowerInvariant();
                    return devId;
                }
#endif
                string id = null;
                try { id = Task.Run(() => SecureStorage.Default.GetAsync("karanova_dev")).GetAwaiter().GetResult(); } catch { }
                if (string.IsNullOrEmpty(id)) id = Preferences.Get("karanova_dev", "");
                if (string.IsNullOrEmpty(id)) id = "i" + Guid.NewGuid().ToString("N");
                try { Task.Run(() => SecureStorage.Default.SetAsync("karanova_dev", id)).GetAwaiter().GetResult(); } catch { }
                Preferences.Set("karanova_dev", id);
                devId = id;
            }
            catch { var x = "x" + Guid.NewGuid().ToString("N"); try { Preferences.Set("karanova_dev", x); } catch { } devId = x; }
            return devId;
        }
    }

    // ---------- ключ песни (одна и та же в чартах, карточках и библиотеке) ----------
    public static string Key(string title, string artist)
    {
        static string Clean(string t)
        {
            t = (t ?? "").ToLowerInvariant().Replace('ё', 'е');
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[\(\[][^\)\]]*[\)\]]", " ");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N} ]", " ");
            return System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        }
        var first = System.Text.RegularExpressions.Regex.Split(artist ?? "", @",|&|\bfeat\.?\b|\bft\.?\b|\bx\b|\band\b|\bи\b|;", System.Text.RegularExpressions.RegexOptions.IgnoreCase)[0];
        return Clean(title) + "|" + Clean(first);
    }

    // ---------- бан ----------
    static BanInfo ban;
    public static event Action BanChanged;

    public static BanInfo Ban
    {
        get
        {
            if (ban == null)
            {
                try { var s = Preferences.Get("ban_json", ""); if (!string.IsNullOrEmpty(s)) ban = JsonSerializer.Deserialize<BanInfo>(s); } catch { ban = null; }
            }
            return ban;
        }
    }

    // ---------- время сервера ----------
    // Срок бана считаем по времени СЕРВЕРА, а не по часам телефона: человек не снимет бан, переведя часы вперёд.
    // Запоминаем время сервера из последнего ответа и считаем, сколько прошло по монотонному таймеру
    // (он не зависит от часов телефона и идёт во сне; сбрасывается только при перезагрузке).
    static long Mono()
    {
#if ANDROID
        return Android.OS.SystemClock.ElapsedRealtime() / 1000;
#elif IOS
        try { return (long)(clock_gettime_nsec_np(6) / 1_000_000_000UL); } catch { return Environment.TickCount64 / 1000; }
#else
        return Environment.TickCount64 / 1000;
#endif
    }
#if IOS
    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.dylib")]
    static extern ulong clock_gettime_nsec_np(int clockId);
#endif

    static long lastEstSave;

    /// <summary>Текущее время сервера (unix, секунды). Без связи с сервером после перезагрузки время «замирает» на последнем известном — бан не истекает раньше срока.</summary>
    public static long ServerNow()
    {
        try
        {
            long anchor = Preferences.Get("srv_now", 0L);
            if (anchor == 0) return DateTimeOffset.UtcNow.ToUnixTimeSeconds();   // сервер ещё ни разу не отвечал
            long mono = Mono();
            long anchorMono = Preferences.Get("srv_mono", 0L);
            if (mono < anchorMono)
            {
                // телефон перезагружали: продолжаем с последнего сохранённого значения, часы телефона не используем
                anchor = Math.Max(anchor, Preferences.Get("srv_est", anchor));
                anchorMono = mono;
                Preferences.Set("srv_now", anchor); Preferences.Set("srv_mono", mono);
            }
            long est = anchor + (mono - anchorMono);
            if (mono - lastEstSave >= 30 || lastEstSave > mono) { lastEstSave = mono; Preferences.Set("srv_est", est); }
            return est;
        }
        catch { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
    }

    static void SetServerNow(long now)
    {
        try
        {
            if (now < 1_600_000_000L || now > 4_000_000_000L) return;
            Preferences.Set("srv_now", now); Preferences.Set("srv_mono", Mono()); Preferences.Set("srv_est", now);
            lastEstSave = Mono();
        }
        catch { }
    }

    public static bool Banned
    {
        get { var b = Ban; return b != null && (b.Perm || b.Until > ServerNow()); }
    }

    public static bool HardBanned => Banned && Ban.Hard;

    static void SetBan(BanInfo b)
    {
        bool was = Banned, wasHard = HardBanned;
        ban = b;
        try { Preferences.Set("ban_json", b == null ? "" : JsonSerializer.Serialize(b)); } catch { }
        Dbg.Log("статистика", b == null ? "бан снят/нет" : $"БАН: уровень {b.Level}, {(b.Perm ? "навсегда" : "до " + DateTimeOffset.FromUnixTimeSeconds(b.Until).LocalDateTime)}, {b.Reason}");
        if (Banned && (!was || (HardBanned && !wasHard))) MainThread.BeginInvokeOnMainThread(() => { if (HardBanned) { try { Playback.Stop(notify: true); } catch { } } BanChanged?.Invoke(); ShowBanPage(); });
        else if (!Banned && was) MainThread.BeginInvokeOnMainThread(() => BanChanged?.Invoke());
    }

    static bool banShown;
    /// <summary>Показать экран «Доступ ограничен» (один раз за запуск, пока не закрыт).</summary>
    public static async void ShowBanPage()
    {
        try
        {
            if (banShown || !Banned) return;
            if (Shell.Current == null)
            {
                // оболочка ещё не создана — повторяем несколько раз
                for (int i = 0; i < 10 && Shell.Current == null; i++) await Task.Delay(500);
                if (Shell.Current == null || banShown || !Banned) return;
            }
            banShown = true;
            await Shell.Current.GoToAsync("ban");
        }
        catch (Exception ex) { banShown = false; Dbg.Log("статистика", "экран бана: " + ex.Message); }
    }
    public static void BanPageClosed()
    {
        banShown = false;
        // полный бан: экран закрыть нельзя — если его как-то убрали (свайп/назад), показываем снова
        if (HardBanned) MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(250); ShowBanPage(); });
    }

    // ---------- очередь событий ----------
    static readonly object Gate = new();
    static List<Ev> queue;
    static bool flushing;

    static List<Ev> Queue
    {
        get
        {
            if (queue != null) return queue;
            try { queue = JsonSerializer.Deserialize<List<Ev>>(Preferences.Get("stats_q", "[]")) ?? new(); queue.RemoveAll(e => e == null || string.IsNullOrEmpty(e.k)); while (queue.Count > 300) queue.RemoveAt(0); } catch { queue = new(); }
            return queue;
        }
    }

    static void SaveQueue() { try { Preferences.Set("stats_q", JsonSerializer.Serialize(Queue)); } catch { } }

    /// <summary>ev: view (открыли карточку), listen (слушали больше минуты), karaoke (сделали караоке), heart / unheart.</summary>
    public static void Track(string ev, string title, string artist)
    {
        try
        {
            if (Banned || string.IsNullOrWhiteSpace(title)) return;
            lock (Gate)
            {
                Queue.Add(new Ev { ev = ev, k = Key(title, artist), t = ((artist ?? "").Split(',')[0] + " — " + title).Trim() });
                while (Queue.Count > 300) Queue.RemoveAt(0);
                SaveQueue();
            }
            _ = FlushAsync(null);
        }
        catch { }
    }

    /// <summary>Отправляет накопленные события и возвращает числа по запрошенным ключам (null — нет сети/бан).</summary>
    public static async Task<Dictionary<string, Counts>> FlushAsync(IEnumerable<string> keys)
    {
        List<Ev> batch;
        lock (Gate)
        {
            if (flushing) return null;
            flushing = true;
            batch = Queue.Take(60).ToList();
        }
        try
        {
            var body = JsonSerializer.Serialize(new { dev = DeviceId, events = batch, keys = keys?.ToArray() ?? Array.Empty<string>() });
            using var resp = await Http.PostAsync(Url, new StringContent(body, Encoding.UTF8, "application/json"));
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                Dbg.Log("статистика", "сервер ответил " + code);
                // «битая» пачка (400/413) не должна застревать в очереди навсегда; сетевые/серверные сбои (5xx, 429) — оставляем
                if (code == 400 || code == 413) lock (Gate) { Queue.RemoveAll(e => batch.Contains(e)); SaveQueue(); }
                return null;
            }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            // ответ не от нашего сервера (портал Wi-Fi, прокси): бан не трогаем, события не теряем
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stats", out _)) { Dbg.Log("статистика", "неожиданный ответ сервера"); return null; }
            lock (Gate) { Queue.RemoveAll(e => batch.Contains(e)); SaveQueue(); }
            if (root.TryGetProperty("now", out var nowEl) && nowEl.ValueKind == JsonValueKind.Number) SetServerNow(nowEl.GetInt64());
            if (root.TryGetProperty("ban", out var bj) && bj.ValueKind == JsonValueKind.Object)
            {
                SetBan(new BanInfo
                {
                    Perm = bj.TryGetProperty("perm", out var pm) && pm.ValueKind == JsonValueKind.True,
                    Until = bj.TryGetProperty("until", out var un) && un.ValueKind == JsonValueKind.Number ? un.GetInt64() : 0,
                    Reason = bj.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null,
                    Level = bj.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : 0,
                    Hard = bj.TryGetProperty("hard", out var hd) && hd.ValueKind == JsonValueKind.True
                });
            }
            else if (Ban != null) SetBan(null);
            var res = new Dictionary<string, Counts>();
            if (root.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                foreach (var p in st.EnumerateObject())
                    {
                    static long G(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetInt64() : 0;
                    res[p.Name] = new Counts(G(p.Value, "v"), G(p.Value, "l"), G(p.Value, "c"), G(p.Value, "h"));
                }
            return res;
        }
        catch (Exception ex) { Dbg.Log("статистика", "нет связи: " + ex.Message); return null; }
        finally { lock (Gate) flushing = false; }
    }

    /// <summary>Числа одной песни (после отправки накопленных событий).</summary>
    public static async Task<Counts> GetAsync(string title, string artist)
    {
        var k = Key(title, artist);
        for (int i = 0; i < 3; i++)
        {
            var d = await FlushAsync(new[] { k });
            if (d != null) return d.TryGetValue(k, out var c) ? c : new Counts(0, 0, 0, 0);
            await Task.Delay(700);
        }
        return null;
    }

    /// <summary>12 → «12», 1234 → «1,2 тыс.», 12 500 → «12 тыс.», 5 300 000 → «5,3 М».</summary>
    public static string Compact(long n)
    {
        static string F(double v) => v >= 10 ? Math.Floor(v).ToString() : (Math.Floor(v * 10) / 10).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        if (n < 1000) return n.ToString();
        if (n < 1_000_000) return F(n / 1000.0) + " тыс.";
        if (n < 1_000_000_000) return F(n / 1_000_000.0) + " М";
        return F(n / 1_000_000_000.0) + " млрд";
    }

    // ---------- прослушивания: одно воспроизведение дольше минуты = +1 ----------
    static object lastPlayer; static double acc; static bool sentListen; static long lastTick;

    public static void ListenTick(Models.TrackItem t, bool playing, object player)
    {
        long now = Environment.TickCount64;
        double dt = Math.Min((now - lastTick) / 1000.0, 1.0);
        lastTick = now;
        if (t == null || player == null) return;
        if (!ReferenceEquals(player, lastPlayer)) { lastPlayer = player; acc = 0; sentListen = false; return; }
        if (!playing || sentListen) return;
        acc += dt;
        if (acc >= 60) { sentListen = true; Track("listen", t.Title, t.Artist); }
    }
}
