using System.Text.Json;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>Общее состояние между экранами.</summary>
public static class AppState
{
    public static ProcessingJob Job { get; set; }
    public static TrackItem Current { get; set; }
    /// <summary>Трек, выбранный в чарте, и из какого чарта.</summary>
    public static ChartEntry ChartPick { get; set; }
    public static string ChartPickSource { get; set; }

    /// <summary>Режим, с которым идёт текущая обработка: "fast" или "neural".</summary>
    public static string ActiveMode { get; set; }

    /// <summary>"fast" или "neural" (старая настройка, нужна как запасная)</summary>
    public static string SeparationMode
    {
        get => Preferences.Get("mode", "fast");
        set => Preferences.Set("mode", value);
    }
}

/// <summary>Поиск текстов песен в открытой базе LRCLIB (lrclib.net).</summary>
public static class LrcLib
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { BaseAddress = new Uri("https://lrclib.net/"), Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("KaraokeApp/1.0");
        return c;
    }

    class Item
    {
        public string TrackName { get; set; }
        public string ArtistName { get; set; }
        public string AlbumName { get; set; }
        public double? Duration { get; set; }
        public bool Instrumental { get; set; }
        public string PlainLyrics { get; set; }
        public string SyncedLyrics { get; set; }
    }

    static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };

    public static async Task<List<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var json = await Http.GetStringAsync("api/search?q=" + Uri.EscapeDataString(query), ct);
        var items = JsonSerializer.Deserialize<List<Item>>(json, Opts) ?? new List<Item>();
        return items
            .Where(i => !i.Instrumental)
            .Select(i => new SearchResult
            {
                Title = i.TrackName,
                Artist = i.ArtistName,
                Album = i.AlbumName,
                Duration = i.Duration ?? 0,
                SyncedLyrics = i.SyncedLyrics,
                PlainLyrics = i.PlainLyrics
            })
            .OrderByDescending(r => r.HasSynced)
            .Take(30)
            .ToList();
    }
}

/// <summary>Библиотека обработанных треков: library.json + папка с дорожками на каждый трек.</summary>
public static class Library
{
    public static List<TrackItem> Items { get; private set; } = new();

    /// <summary>Библиотека сохранена / из неё удалили трек (нужно для резервной копии).</summary>
    public static event Action Saved;
    public static event Action<string> Removed;

    static string IndexPath => Path.Combine(FileSystem.AppDataDirectory, "library.json");

    public static string TrackDir(string id) => Path.Combine(FileSystem.AppDataDirectory, "tracks", id);
    public static string LeadPath(string id) => Path.Combine(TrackDir(id), "lead.pcm");
    public static string BackPath(string id) => Path.Combine(TrackDir(id), "back.pcm");
    public static string MusicPath(string id) => Path.Combine(TrackDir(id), "music.pcm");
    public static string EnvPath(string id) => Path.Combine(TrackDir(id), "voice_env.bin");
    public static string CoverPath(string id, string name = "cover.jpg") => Path.Combine(TrackDir(id), name ?? "cover.jpg");

    /// <summary>Сохраняет новую обложку под новым именем файла (иначе Android покажет старую из кэша).</summary>
    public static void SetCover(TrackItem t, byte[] bytes)
    {
        var old = CoverPath(t.Id, t.CoverName);
        var name = "cover_" + DateTime.Now.Ticks + ".jpg";
        File.WriteAllBytes(CoverPath(t.Id, name), bytes);
        t.CoverName = name;
        try { if (File.Exists(old)) File.Delete(old); } catch { }
        Save();
    }

    public static void Load()
    {
        try
        {
            if (File.Exists(IndexPath))
                Items = JsonSerializer.Deserialize<List<TrackItem>>(File.ReadAllText(IndexPath)) ?? new();
            Items = Items.Where(t => File.Exists(MusicPath(t.Id))).ToList();
        }
        catch
        {
            Items = new();
        }
    }

    static readonly object SaveLock = new();

    public static void Save()
    {
        lock (SaveLock)
        {
            var tmp = IndexPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Items.ToList()));
            File.Move(tmp, IndexPath, true);
        }
        try { Saved?.Invoke(); } catch { }
    }

    public static void Add(TrackItem t)
    {
        Items.Insert(0, t);
        Save();
    }

    public static void Remove(TrackItem t)
    {
        Items.RemoveAll(x => x.Id == t.Id);
        Save();
        try { Directory.Delete(TrackDir(t.Id), true); } catch { }
        try { Removed?.Invoke(t.Id); } catch { }
    }
}

/// <summary>
/// Нейросети (модели UVR, формат ONNX), скачиваются один раз:
/// Vocal — Kim Vocal 2 (~66 МБ), отделяет весь голос от музыки;
/// Karaoke — UVR-MDX-NET Karaoke 2 (~50 МБ), отделяет основной голос от подпевок по звучанию.
/// </summary>
public static class ModelManager
{
    public enum Kind { Vocal, Karaoke, Inst }

    const string Base = "https://github.com/TRvlvr/model_repo/releases/download/all_public_uvr_models/";

    static string FileName(Kind k) => k switch { Kind.Vocal => "Kim_Vocal_2.onnx", Kind.Karaoke => "UVR_MDXNET_KARA_2.onnx", _ => "UVR-MDX-NET-Inst_HQ_3.onnx" };

    public static string PathOf(Kind k) => Path.Combine(FileSystem.AppDataDirectory, "models", FileName(k));
    public static string ModelPath => PathOf(Kind.Vocal);

    public static bool Ready(Kind k) => File.Exists(PathOf(k)) && new FileInfo(PathOf(k)).Length > 10_000_000;
    public static bool IsReady => Ready(Kind.Vocal);
    public static bool AllReady => Ready(Kind.Vocal) && Ready(Kind.Karaoke) && Ready(Kind.Inst);

    static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task DownloadAsync(IProgress<double> progress, CancellationToken ct)
    {
        // три модели: голос (~66 МБ), караоке (~50 МБ), чистая музыка (~67 МБ)
        var need = new[] { Kind.Vocal, Kind.Karaoke, Kind.Inst }.Where(k => !Ready(k)).ToList();
        for (int i = 0; i < need.Count; i++)
        {
            int idx = i;
            await DownloadAsync(need[i], new Progress<double>(p => progress?.Report((idx + p) / need.Count)), ct);
        }
        progress?.Report(1);
    }

    public static async Task DownloadAsync(Kind k, IProgress<double> progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (Ready(k)) { progress?.Report(1); return; }
            var path = PathOf(k);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".part";
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            // запрос идёт в фоновом потоке: на главном Android запрещает работу с сетью
            using var resp = await Task.Run(() => http.GetAsync(Base + FileName(k), HttpCompletionOption.ResponseHeadersRead, ct), ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 60_000_000;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tmp))
            {
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    progress?.Report(Math.Min(1.0, done / (double)total));
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        finally { Gate.Release(); }
    }
}

/// <summary>
/// Правильные название и исполнитель по имени файла: в именах файлов их часто путают местами
/// («Название - Исполнитель» вместо «Исполнитель - Название»). Сверяемся с базой Deezer.
/// </summary>
public static class TrackInfo
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<(string title, string artist)?> CanonicalAsync(string a, string b, CancellationToken ct = default)
    {
        try
        {
            var q = Uri.EscapeDataString($"{a} {b}".Trim());
            var json = await Http.GetStringAsync($"https://api.deezer.com/search?q={q}&limit=5", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                var title = r.GetProperty("title").GetString();
                var artist = r.GetProperty("artist").GetProperty("name").GetString();
                double direct = LyricsMatch.Similar(title, b) + LyricsMatch.Similar(artist, a);
                double swapped = LyricsMatch.Similar(title, a) + LyricsMatch.Similar(artist, b);
                if (Math.Max(direct, swapped) >= 0.9) return (title, artist);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return null;
    }
}

/// <summary>Обложки альбомов: iTunes Search API, запасной вариант — Deezer. Оба бесплатные и без ключа.</summary>
public static class CoverArt
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<byte[]> FindAsync(string title, string artist, CancellationToken ct = default)
    {
        var term = Uri.EscapeDataString($"{artist} {title}".Trim());
        if (term.Length == 0) return null;

        try
        {
            var json = await Http.GetStringAsync($"https://itunes.apple.com/search?term={term}&media=music&entity=song&limit=5", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                if (r.TryGetProperty("artworkUrl100", out var a) && a.GetString() is string url)
                    return await Http.GetByteArrayAsync(url.Replace("100x100bb", "600x600bb"), ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        try
        {
            var json = await Http.GetStringAsync($"https://api.deezer.com/search?q={term}&limit=3", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                if (r.TryGetProperty("album", out var al) && al.TryGetProperty("cover_xl", out var c) && c.GetString() is string url)
                    return await Http.GetByteArrayAsync(url, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return null;
    }
}
