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

    /// <summary>Id трека — только буквы/цифры/«-»/«_» (защита от «../» из резервной копии или битого json).</summary>
    public static bool SafeId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
        foreach (var c in id)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) return false;
        return true;
    }

    public static string TrackDir(string id)
    {
        if (!SafeId(id)) throw new ArgumentException("Недопустимый id трека");
        return Path.Combine(FileSystem.AppDataDirectory, "tracks", id);
    }
    public static string LeadPath(string id) => Path.Combine(TrackDir(id), "lead.pcm");
    public static string BackPath(string id) => Path.Combine(TrackDir(id), "back.pcm");
    public static string MusicPath(string id) => Path.Combine(TrackDir(id), "music.pcm");
    public static string EnvPath(string id) => Path.Combine(TrackDir(id), "voice_env.bin");
    public static string CoverPath(string id, string name = "cover.jpg") => Path.Combine(TrackDir(id), SafeName(name));

    static string SafeName(string name)
    {
        var n = Path.GetFileName(name ?? "");
        return string.IsNullOrWhiteSpace(n) || n == "." || n == ".." ? "cover.jpg" : n;
    }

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
            Items = Items.Where(t => t != null && SafeId(t.Id) && File.Exists(MusicPath(t.Id))).ToList();
        }
        catch
        {
            // битый файл: сохраняем копию, чтобы следующий Save() не затёр единственную версию
            try { if (File.Exists(IndexPath)) File.Copy(IndexPath, IndexPath + ".bad", true); } catch { }
            Items = new();
        }
    }

    static readonly object SaveLock = new();

    public static void Save()
    {
        lock (SaveLock)
        {
            var tmp = IndexPath + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(Items.ToList()));
                File.Move(tmp, IndexPath, true);
            }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
        try { Saved?.Invoke(); } catch { }
    }

    static readonly object ItemsLock = new();
    /// <summary>Изменение списка «копией»: читающие потоки держат старый список и не ловят «Collection was modified».</summary>
    public static void Mutate(Action<List<TrackItem>> change)
    {
        lock (ItemsLock) { var n = new List<TrackItem>(Items); change(n); Items = n; }
    }

    public static void Add(TrackItem t)
    {
        Mutate(l => l.Insert(0, t));
        Save();
    }

    /// <summary>Полный сброс: удаляет треки и нейросети с телефона. Копии на ваших дисках НЕ трогает.</summary>
    public static void ResetAll(bool alsoModels)
    {
        var ids = Items.Select(x => x.Id).ToList();
        Items = new List<TrackItem>();
        Save();
        foreach (var id in ids) { try { Directory.Delete(TrackDir(id), true); } catch { } }
        try { var root = Path.Combine(FileSystem.AppDataDirectory, "tracks"); if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        if (alsoModels) { try { var m = Path.Combine(FileSystem.AppDataDirectory, "models"); if (Directory.Exists(m)) Directory.Delete(m, true); } catch { } }
    }

    public static long BytesOf(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    public static long TracksBytes => BytesOf(Path.Combine(FileSystem.AppDataDirectory, "tracks"));
    public static long ModelsBytes => BytesOf(Path.Combine(FileSystem.AppDataDirectory, "models"));

    public static void Remove(TrackItem t)
    {
        Mutate(l => l.RemoveAll(x => x.Id == t.Id));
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

    static bool CleanTmp(string p) { try { File.Delete(p); } catch { } return false; }

    public static async Task DownloadAsync(Kind k, IProgress<double> progress, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (Ready(k)) { progress?.Report(1); return; }
            var path = PathOf(k);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".part";
            const long Min = 10_000_000, Max = 400_000_000;
            long total = 0;   // полный размер файла (узнаём из ответа сервера)
            Exception last = null;
            // Докачка: если соединение «замёрзло» (приложение свернули, iOS усыпила сеть) или оборвалось —
            // продолжаем с того же места (Range), а не начинаем заново и не объявляем «готово».
            for (int attempt = 0; attempt < 12; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    long have = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
                    if (total > 0 && have == total) break;
                    using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                    using var rq = new HttpRequestMessage(HttpMethod.Get, Base + FileName(k));
                    if (have > 0) rq.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                    using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct); hdrCts.CancelAfter(TimeSpan.FromSeconds(30));
                    using var resp = await Task.Run(() => http.SendAsync(rq, HttpCompletionOption.ResponseHeadersRead, hdrCts.Token), hdrCts.Token);
                    if ((int)resp.StatusCode == 416) { if (total > 0 && have >= total) break; try { File.Delete(tmp); } catch { } continue; }
                    resp.EnsureSuccessStatusCode();
                    bool partial = (int)resp.StatusCode == 206;
                    if (!partial && have > 0) have = 0;   // сервер отдаёт файл целиком — качаем заново
                    long len = resp.Content.Headers.ContentLength ?? 0;
                    long full = partial ? (resp.Content.Headers.ContentRange?.Length ?? (len > 0 ? have + len : 0)) : len;
                    if (full > 0)
                    {
                        if (full < Min || full > Max) throw new Exception("Неожиданный размер файла нейросети.");
                        total = full;
                    }
                    long done = have;
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(tmp, partial ? FileMode.Append : FileMode.Create, FileAccess.Write);
                    var buf = new byte[1 << 16];
                    while (true)
                    {
                        // каждое чтение ограничено 25 с: «замороженное» соединение не висит бесконечно
                        using var rd = CancellationTokenSource.CreateLinkedTokenSource(ct); rd.CancelAfter(TimeSpan.FromSeconds(25));
                        int n = await src.ReadAsync(buf.AsMemory(), rd.Token);
                        if (n <= 0) break;
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        if (done > Max) throw new Exception("Файл нейросети слишком большой.");
                        progress?.Report(Math.Min(1.0, done / (double)(total > 0 ? total : 60_000_000)));
                    }
                    await dst.FlushAsync(ct);
                    if (total > 0 && done < total) throw new IOException("Соединение оборвалось, докачиваем…");
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex.Message.StartsWith("Неожиданный размер") || ex.Message.StartsWith("Файл нейросети слишком")) { try { File.Delete(tmp); } catch { } throw; }
                catch (Exception ex)
                {
                    last = ex;
                    Dbg.Log("модели", $"загрузка {k}: попытка {attempt + 1} прервана ({ex.GetType().Name}), докачиваем");
                    await Task.Delay(1500, ct);
                }
            }
            long got = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
            if (got < Min || (total > 0 && got != total))
                throw new Exception("Нейросеть скачалась не полностью (" + (got / 1048576) + " МБ" + (total > 0 ? " из " + total / 1048576 : "") + "). Нажмите ещё раз — докачается с того же места." + (last != null ? " " + last.Message : ""));
            File.Move(tmp, path, true);
            progress?.Report(1);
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

/// <summary>
/// Обложки: сначала Spotify (через наш сервер, там почти все треки), потом iTunes и Deezer.
/// Обложка берётся только если название и исполнитель найденного трека совпали с вашими — случайных картинок нет.
/// </summary>
public static class CoverArt
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 12_000_000 };

    static string Norm(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"\(.*?\)|\[.*?\]", " ");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\b(feat|ft|prod)\.?\s.*$", " ");
        s = s.Replace('ё', 'е');
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[^a-z0-9а-я]+", " ");
        return s.Trim();
    }

    static bool SameTitle(string a, string b)
    {
        a = Norm(a); b = Norm(b);
        return a.Length > 0 && (a == b || a.StartsWith(b + " ") || b.StartsWith(a + " "));
    }

    static bool SameArtist(string want, string got)
    {
        var w = Norm(want); var g = Norm(got);
        if (w.Length == 0) return true;
        return g.Length > 0 && (g == w || g.Contains(w) || w.Contains(g));
    }

    /// <summary>Ссылка на поиск обложки в Google Картинках.</summary>
    public static string GoogleUrl(string title, string artist)
        => "https://www.google.com/search?tbm=isch&q=" + Uri.EscapeDataString($"{artist} {title} обложка".Trim());

    public static async Task<byte[]> FindAsync(string title, string artist, CancellationToken ct = default)
    {
        title = (title ?? "").Trim(); artist = (artist ?? "").Trim();
        if (title.Length == 0) return null;
        var term = Uri.EscapeDataString($"{artist} {title}".Trim());

        // 1. Spotify через наш сервер
        if (GeminiBack.ProxyUrl.Length > 0)
        {
            try
            {
                var json = await Http.GetStringAsync($"{GeminiBack.ProxyUrl}/cover?title={Uri.EscapeDataString(title)}&artist={Uri.EscapeDataString(artist)}", ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("url", out var u) && u.GetString() is string url && url.StartsWith("https://"))
                    return await Http.GetByteArrayAsync(url, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        // 2. iTunes: только точное совпадение
        try
        {
            var json = await Http.GetStringAsync($"https://itunes.apple.com/search?term={term}&media=music&entity=song&limit=15", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                var n = r.TryGetProperty("trackName", out var tn) ? tn.GetString() : null;
                var ar = r.TryGetProperty("artistName", out var an) ? an.GetString() : null;
                if (!SameTitle(n, title) || !SameArtist(artist, ar)) continue;
                if (r.TryGetProperty("artworkUrl100", out var a) && a.GetString() is string url)
                    return await Http.GetByteArrayAsync(url.Replace("100x100bb", "600x600bb"), ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        // 3. Deezer: только точное совпадение
        try
        {
            var json = await Http.GetStringAsync($"https://api.deezer.com/search?q={term}&limit=15", ct);
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                var n = r.TryGetProperty("title", out var tn) ? tn.GetString() : null;
                var ar = r.TryGetProperty("artist", out var ao) && ao.TryGetProperty("name", out var an) ? an.GetString() : null;
                if (!SameTitle(n, title) || !SameArtist(artist, ar)) continue;
                if (r.TryGetProperty("album", out var al) && al.TryGetProperty("cover_xl", out var c) && c.GetString() is string url)
                    return await Http.GetByteArrayAsync(url, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return null;
    }
}
