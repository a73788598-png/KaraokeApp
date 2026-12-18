using System.ComponentModel;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

public class ChartEntry : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    public int Position { get; set; }
    public string Title { get; set; }
    public string Artist { get; set; }
    /// <summary>up / down / same / new</summary>
    public string Trend { get; set; }
    public int Shift { get; set; }
    /// <summary>Длительность (сек), если известна.</summary>
    public int Duration { get; set; }
    /// <summary>Если трек уже скачан и обработан — его id в библиотеке.</summary>
    [JsonIgnore] public string TrackId { get; set; }
    [JsonIgnore] public bool IsDownloaded => TrackId != null;
    [JsonIgnore] public string RightText => IsDownloaded ? "Скачан" : (Duration > 0 ? CoverPalette.Time(Duration) : "");

    bool isExplicitFlag;
    /// <summary>Значок «E»: источник (Яндекс, Apple, Deezer) пометил трек как «с ненормативной лексикой».</summary>
    public bool Explicit
    {
        get => isExplicitFlag;
        set
        {
            if (isExplicitFlag == value) return;
            isExplicitFlag = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Explicit)));
        }
    }

    string coverUrl;
    public string CoverUrl
    {
        get => coverUrl;
        set
        {
            if (coverUrl == value) return;
            coverUrl = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CoverUrl)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasCover)));
        }
    }

    [JsonIgnore] public bool HasCover => !string.IsNullOrEmpty(CoverUrl);
    [JsonIgnore] public string PositionText => Position.ToString();
    [JsonIgnore] public string TrendText => Trend switch
    {
        "up" => Shift > 0 ? $"▲ {Shift}" : "▲",
        "down" => Shift > 0 ? $"▼ {Shift}" : "▼",
        "new" => "NEW",
        _ => "●"
    };
    [JsonIgnore] public Color TrendColor => Trend switch
    {
        "up" => Color.FromArgb("#FF3EA5"),   // поднимается — розовый
        "down" => Color.FromArgb("#FF4D4D"), // опускается — красный
        "new" => Color.FromArgb("#2DE2FF"),  // новинка — голубой
        _ => Color.FromArgb("#FFD23E")       // на месте — жёлтый
    };
    [JsonIgnore] public string Initial => CoverPalette.Initial(Title);
    [JsonIgnore] public Color CoverColor => CoverPalette.For(Title + Artist);
    [JsonIgnore] public string Key => (Artist + "|" + Title).ToLowerInvariant();
}

/// <summary>
/// Чарты: Яндекс Музыка (топ-100, Россия), Apple Music (топ-100, Россия, официальная лента Apple)
/// и Spotify (ежедневный топ-200 Беларуси по данным kworb.net — русскоязычный топ). Кэш, обновление раз в час.
/// </summary>
public static class Charts
{
    public const string Yandex = "yandex";
    public const string Apple = "apple";
    public const string Spotify = "spotify";

    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Linux; Android 14) KaraokeApp/1.0");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru");
        return h;
    }

    public static string Source
    {
        get => Preferences.Get("chart", Yandex);
        set => Preferences.Set("chart", value);
    }

    public static string TitleOf(string src) => src switch
    {
        Spotify => "ТОП-200 SPOTIFY",
        Apple => "ТОП-100 APPLE MUSIC",
        _ => $"ТОП-100 ЯНДЕКС МУЗЫКИ · {YandexYear}"
    };

    public static string NameOf(string src) => src switch
    {
        Spotify => "Spotify",
        Apple => "Apple Music",
        _ => "Яндекс Музыке"
    };

    // имя файла — только из известных источников (никаких «../» из настроек)
    static string SafeSrc(string src) => src == Spotify || src == Apple ? src
        : src.Length == 10 && src.StartsWith("yandex") && src.Skip(6).All(char.IsAsciiDigit) ? src : Yandex;
    static string CachePath(string src) => Path.Combine(FileSystem.AppDataDirectory, $"chart2_{SafeSrc(src)}.json");
    static string PrevPath(string src) => Path.Combine(FileSystem.AppDataDirectory, $"chart2_{SafeSrc(src)}_prev.json");

    /// <summary>Ссылка на обложку из недоверенного ответа: только https, иначе null (http/file/javascript не пропускаем).</summary>
    public static string HttpsOnly(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048) return null;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null;
    }

    class Cache
    {
        public DateTime Updated { get; set; }
        public List<ChartEntry> Items { get; set; }
    }

    static Cache Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var c = JsonSerializer.Deserialize<Cache>(File.ReadAllText(path));
            return c?.Items == null ? null : c;
        }
        catch { return null; }
    }

    public static (List<ChartEntry> items, DateTime updated)? Cached(string src)
    {
        var c = Read(CachePath(src));
        if (c == null) return null;
        CoverCache.Apply(c.Items);
        return (c.Items, c.Updated);
    }

    public static bool IsFresh(DateTime updated) => DateTime.Now - updated < TimeSpan.FromHours(1);

    public static async Task<List<ChartEntry>> FetchAsync(string src, CancellationToken ct = default)
    {
        var items = src switch
        {
            Spotify => await FetchSpotify(ct),
            Apple => await FetchApple(ct),
            _ => await FetchYandex(ct)
        };
        if (items.Count == 0) throw new Exception("Чарт пустой");

        if (src == Apple) ApplyLocalTrends(src, items);
        else if (src == Yandex && YandexYearly) ApplyLocalTrends("yandex" + YandexYear, items);
        CoverCache.Apply(items);
        try
        {
            File.WriteAllText(CachePath(src), JsonSerializer.Serialize(new Cache { Updated = DateTime.Now, Items = items }));
        }
        catch { }
        return items;
    }

    /// <summary>У Apple нет стрелок — сравниваем с прошлым днём сами. Снимок «вчера» обновляем раз в сутки.</summary>
    static void ApplyLocalTrends(string src, List<ChartEntry> items)
    {
        var prev = Read(PrevPath(src));
        if (prev != null)
        {
            var pos = prev.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First().Position);
            foreach (var e in items)
            {
                if (!pos.TryGetValue(e.Key, out var was)) { e.Trend = "new"; continue; }
                int d = was - e.Position;
                e.Trend = d > 0 ? "up" : d < 0 ? "down" : "same";
                e.Shift = Math.Abs(d);
            }
        }
        else
        {
            foreach (var e in items) e.Trend = "same";
        }
        try
        {
            if (prev == null || DateTime.Now - prev.Updated > TimeSpan.FromHours(22))
                File.WriteAllText(PrevPath(src), JsonSerializer.Serialize(new Cache { Updated = DateTime.Now, Items = items }));
        }
        catch { }
    }

    // Год годового плейлиста «Топ-100 треков N» (по умолчанию текущий; если плейлиста ещё нет — предыдущий)
    public static int YandexYear { get; private set; } = DateTime.Now.Year;
    static bool YandexYearly; // true — данные из годового плейлиста (стрелки считаем сами), false — ежедневный чарт со своими стрелками

    static async Task<string> YGet(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Yandex-Music-Client", "YandexMusicAndroid/24023621");
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    // Ищет официальный плейлист «Топ-100 треков <год>» от Яндекс Музыки → (uid, kind)
    static async Task<(string uid, string kind, int year)?> FindYandexTop(CancellationToken ct)
    {
        for (int y = DateTime.Now.Year; y >= DateTime.Now.Year - 1; y--)
        {
            try
            {
                var json = await YGet("https://api.music.yandex.net/search?type=playlist&page=0&text=" + Uri.EscapeDataString($"Топ-100 треков {y}"), ct);
                using var d = JsonDocument.Parse(json);
                if (!d.RootElement.GetProperty("result").TryGetProperty("playlists", out var pl)
                    || !pl.TryGetProperty("results", out var rs)) continue;
                foreach (var r in rs.EnumerateArray())
                {
                    var title = r.TryGetProperty("title", out var t) ? t.GetString() : null;
                    var login = r.TryGetProperty("owner", out var o) && o.TryGetProperty("login", out var l) ? l.GetString() : null;
                    if (title != $"Топ-100 треков {y}" || login != "yandexmusic") continue;
                    var uid = r.GetProperty("uid").ToString();
                    var kind = r.GetProperty("kind").ToString();
                    if (uid.All(char.IsDigit) && kind.All(char.IsDigit)) return (uid, kind, y);
                }
            }
            catch { }
        }
        return null;
    }

    static async Task<List<ChartEntry>> FetchYandex(CancellationToken ct)
    {
        var found = await FindYandexTop(ct);
        if (found == null) { YandexYearly = false; return await FetchYandexDaily(ct); } // запасной: ежедневный чарт
        YandexYear = found.Value.year;
        YandexYearly = true;
        var list = new List<ChartEntry>();
        using var doc = JsonDocument.Parse(await YGet($"https://api.music.yandex.net/users/{found.Value.uid}/playlists/{found.Value.kind}", ct));
        int n = 0;
        foreach (var t in doc.RootElement.GetProperty("result").GetProperty("tracks").EnumerateArray())
        {
            if (!t.TryGetProperty("track", out var tr)) continue;
            n++;
            var e = new ChartEntry
            {
                Position = n,
                Title = tr.TryGetProperty("title", out var ti) && ti.ValueKind == JsonValueKind.String ? ti.GetString() ?? "" : "",
                Artist = tr.TryGetProperty("artists", out var ar) && ar.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", ar.EnumerateArray().Select(a => a.TryGetProperty("name", out var nm) ? nm.GetString() : "").Where(s => !string.IsNullOrEmpty(s)))
                    : "",
                Trend = "same"
            };
            if (tr.TryGetProperty("contentWarning", out var cw) && cw.ValueKind == JsonValueKind.String
                && string.Equals(cw.GetString(), "explicit", StringComparison.OrdinalIgnoreCase)) e.Explicit = true;
            if (tr.TryGetProperty("coverUri", out var cu) && cu.ValueKind == JsonValueKind.String && cu.GetString() is string uri && uri.Length > 0)
                e.CoverUrl = HttpsOnly("https://" + uri.Replace("%%", "400x400"));
            if (e.Title.Length > 0) list.Add(e);
            if (list.Count >= 100) break;
        }
        for (int i = 0; i < list.Count; i++) list[i].Position = i + 1;
        if (list.Count > 0) return list;
        YandexYearly = false;
        return await FetchYandexDaily(ct);
    }

    static async Task<List<ChartEntry>> FetchYandexDaily(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.music.yandex.net/landing3/chart/russia");
        req.Headers.Add("X-Yandex-Music-Client", "YandexMusicAndroid/24023621");
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<ChartEntry>();
        var tracks = doc.RootElement.GetProperty("result").GetProperty("chart").GetProperty("tracks");
        int n = 0;
        foreach (var t in tracks.EnumerateArray())
        {
            n++;
            if (!t.TryGetProperty("track", out var tr)) continue;
            var e = new ChartEntry
            {
                Position = n,
                Title = tr.TryGetProperty("title", out var ti) && ti.ValueKind == JsonValueKind.String ? ti.GetString() ?? "" : "",
                Artist = tr.TryGetProperty("artists", out var ar) && ar.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", ar.EnumerateArray().Select(a => a.TryGetProperty("name", out var nm) ? nm.GetString() : "").Where(s => !string.IsNullOrEmpty(s)))
                    : "",
                Trend = "same"
            };
            if (tr.TryGetProperty("contentWarning", out var cw) && cw.ValueKind == JsonValueKind.String
                && string.Equals(cw.GetString(), "explicit", StringComparison.OrdinalIgnoreCase)) e.Explicit = true;
            if (tr.TryGetProperty("coverUri", out var cu) && cu.GetString() is string uri && uri.Length > 0)
                e.CoverUrl = HttpsOnly("https://" + uri.Replace("%%", "400x400"));
            if (t.TryGetProperty("chart", out var ch))
            {
                if (ch.TryGetProperty("position", out var p) && p.TryGetInt32(out var pos)) e.Position = pos;
                if (ch.TryGetProperty("progress", out var pr)) e.Trend = pr.GetString() switch
                {
                    "up" => "up", "down" => "down", "new" => "new", _ => "same"
                };
                if (ch.TryGetProperty("shift", out var sh) && sh.TryGetInt32(out var s)) e.Shift = Math.Abs(s);
            }
            list.Add(e);
            if (list.Count >= 100) break;
        }
        return list;
    }

    static async Task<List<ChartEntry>> FetchApple(CancellationToken ct)
    {
        var json = await Http.GetStringAsync("https://rss.marketingtools.apple.com/api/v2/ru/music/most-played/100/songs.json", ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<ChartEntry>();
        int n = 0;
        foreach (var r in doc.RootElement.GetProperty("feed").GetProperty("results").EnumerateArray())
        {
            n++;
            var e = new ChartEntry
            {
                Position = n,
                Title = r.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() ?? "" : "",
                Artist = r.TryGetProperty("artistName", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString() ?? "" : "",
                Trend = "same"
            };
            if (r.TryGetProperty("contentAdvisoryRating", out var car) && car.ValueKind == JsonValueKind.String
                && string.Equals(car.GetString(), "Explicit", StringComparison.OrdinalIgnoreCase)) e.Explicit = true;
            if (r.TryGetProperty("artworkUrl100", out var a) && a.GetString() is string url)
                e.CoverUrl = HttpsOnly(url.Replace("100x100bb", "400x400bb"));
            list.Add(e);
        }
        return list;
    }

    static readonly TimeSpan RxTimeout = TimeSpan.FromSeconds(2);
    static readonly Regex Row = new(@"<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.Compiled, RxTimeout);
    static readonly Regex Cell = new(@"<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.Compiled, RxTimeout);
    static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled, RxTimeout);

    static async Task<List<ChartEntry>> FetchSpotify(CancellationToken ct)
    {
        var html = await Http.GetStringAsync("https://kworb.net/spotify/country/by_daily.html", ct);
        if (html.Length > 3_000_000) html = html.Substring(0, 3_000_000);
        var list = new List<ChartEntry>();
        foreach (Match r in Row.Matches(html))
        {
            var cells = Cell.Matches(r.Groups[1].Value)
                .Select(c => WebUtility.HtmlDecode(Tag.Replace(c.Groups[1].Value, "")).Trim()).ToList();
            if (cells.Count < 3 || !int.TryParse(cells[0], out var pos)) continue;
            var name = cells[2];
            var dash = name.IndexOf(" - ", StringComparison.Ordinal);
            var title = dash > 0 ? name.Substring(dash + 3) : name;
            // «трек (w/ гость)» → гость в исполнители
            string artist = dash > 0 ? name.Substring(0, dash) : "";
            var w = title.IndexOf(" (w/ ", StringComparison.Ordinal);
            if (w > 0 && title.EndsWith(")"))
            {
                artist += ", " + title.Substring(w + 5, title.Length - w - 6);
                title = title.Substring(0, w);
            }
            var e = new ChartEntry { Position = pos, Artist = artist, Title = title };
            var ch = cells[1];
            if (ch == "=" || ch.Length == 0) e.Trend = "same";
            else if (ch.StartsWith("NEW") || ch.StartsWith("RE")) e.Trend = "new";
            else if (ch.StartsWith("+")) { e.Trend = "up"; int.TryParse(ch.Substring(1), out var v); e.Shift = v; }
            else if (ch.StartsWith("-")) { e.Trend = "down"; int.TryParse(ch.Substring(1), out var v); e.Shift = v; }
            else e.Trend = "same";
            list.Add(e);
            if (list.Count >= 200) break;
        }
        return list;
    }
}

/// <summary>
/// Обложки для чарта Spotify (у kworb их нет): ищем в Deezer — бесплатно, без ключа,
/// по несколько штук за раз, и запоминаем на телефоне, чтобы второй раз не искать.
/// </summary>
public static class CoverCache
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    static Dictionary<string, string> map;
    static readonly object Lock = new();
    static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "chart_covers.json");

    static Dictionary<string, string> Map
    {
        get
        {
            if (map != null) return map;
            try { map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)); }
            catch { }
            return map ??= new Dictionary<string, string>();
        }
    }

    public static void Apply(IEnumerable<ChartEntry> items)
    {
        lock (Lock)
            foreach (var e in items)
            {
                if (!e.HasCover && Map.TryGetValue(e.Key, out var url) && !string.IsNullOrEmpty(url)) e.CoverUrl = url;
                if (!e.Explicit && Map.ContainsKey(e.Key + "#e")) e.Explicit = true;
            }
    }

    /// <summary>Догружает недостающие обложки, верх списка — раньше.</summary>
    public static async Task FillAsync(IList<ChartEntry> items, CancellationToken ct)
    {
        List<ChartEntry> todo;
        lock (Lock) todo = items.Where(e => !e.HasCover && !Map.ContainsKey(e.Key)).ToList();
        if (todo.Count == 0) return;
        using var sem = new SemaphoreSlim(4);
        int count = 0;
        var tasks = todo.Select(async e =>
        {
            try
            {
                await sem.WaitAsync(ct);
            }
            catch { return; }
            try
            {
                var (url, expl) = await Find(e, ct);
                lock (Lock) { Map[e.Key] = url ?? ""; if (expl) Map[e.Key + "#e"] = "1"; }
                if (url != null) MainThread.BeginInvokeOnMainThread(() => e.CoverUrl = url);
                if (expl) MainThread.BeginInvokeOnMainThread(() => e.Explicit = true);
                if (Interlocked.Increment(ref count) % 20 == 0) Save();
                await Task.Delay(150, ct);
            }
            catch { }
            finally { sem.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
        Save();
    }

    static async Task<(string url, bool expl)> Find(ChartEntry e, CancellationToken ct)
    {
        var artist = (e.Artist ?? "").Split(',', '&')[0].Trim().Replace("\"", " ");
        var title = (e.Title ?? "").Replace("\"", " ");
        if (artist.Length + title.Length > 300) return (null, false);
        foreach (var q in new[] { $"artist:\"{artist}\" track:\"{title}\"", $"{artist} {title}" })
        {
            var json = await Http.GetStringAsync($"https://api.deezer.com/search?q={Uri.EscapeDataString(q)}&limit=1", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data))
                foreach (var r in data.EnumerateArray())
                    if (r.TryGetProperty("album", out var al) && al.TryGetProperty("cover_medium", out var c))
                    {
                        bool expl = r.TryGetProperty("explicit_lyrics", out var ex) && ex.ValueKind == JsonValueKind.True;
                        return (Charts.HttpsOnly(c.GetString()), expl);
                    }
        }
        return (null, false);
    }

    static void Save()
    {
        try
        {
            string json;
            lock (Lock) json = JsonSerializer.Serialize(Map);
            File.WriteAllText(FilePath, json);
        }
        catch { }
    }
}
