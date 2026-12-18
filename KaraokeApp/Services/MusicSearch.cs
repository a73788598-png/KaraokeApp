using System.Text.Json;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Поиск песен по каталогу Deezer (бесплатно, без ключа): правильные название, исполнитель и обложка, без повторов.
/// Сверху — уже скачанные треки из библиотеки.
/// </summary>
public static class MusicSearch
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    public static List<ChartEntry> Downloaded(string q)
    {
        var nq = LyricsMatch.Norm(q);
        if (nq.Length < 2) return new();
        return Library.Items
            .Where(t => LyricsMatch.Norm(t.Title + " " + t.Artist).Contains(nq)
                        || LyricsMatch.Norm(t.Artist + " " + t.Title).Contains(nq)
                        || LyricsMatch.Similar(t.Title + " " + t.Artist, q) > 0.5)
            .Select(t => new ChartEntry
            {
                Title = t.Title,
                Artist = t.Artist,
                CoverUrl = t.CoverFile,
                TrackId = t.Id,
                Explicit = t.IsExplicit,
                Trend = "same"
            }).ToList();
    }

    static string CleanTitle(string t)
    {
        // «Песня (feat. X)», «Песня - Remastered» и т.п. считаем одной песней
        var s = t ?? "";
        foreach (var cut in new[] { " (feat", " (ft", " [feat", " - remaster", " (remaster", " - live", " (prod" })
        {
            int i = s.IndexOf(cut, StringComparison.OrdinalIgnoreCase);
            if (i > 0) s = s.Substring(0, i);
        }
        return LyricsMatch.Norm(s);
    }

    public static async Task<List<ChartEntry>> SearchAsync(string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length > 300) return new List<ChartEntry>();
        var json = await Http.GetStringAsync($"https://api.deezer.com/search?q={Uri.EscapeDataString(q)}&limit=40", ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<ChartEntry>();
        var seen = new HashSet<string>();
        if (!doc.RootElement.TryGetProperty("data", out var dataArr) || dataArr.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in dataArr.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            var title = r.TryGetProperty("title", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
            string artist = null;
            if (r.TryGetProperty("artist", out var ao) && ao.ValueKind == JsonValueKind.Object && ao.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String) artist = an.GetString();
            if (string.IsNullOrEmpty(title)) continue;
            var key = CleanTitle(title) + "|" + LyricsMatch.Norm(artist);
            if (!seen.Add(key)) continue;
            var e = new ChartEntry { Title = title, Artist = artist, Trend = "same" };
            if (r.TryGetProperty("album", out var al) && al.TryGetProperty("cover_medium", out var c)) e.CoverUrl = Charts.HttpsOnly(c.GetString());
            if (r.TryGetProperty("explicit_lyrics", out var xl) && xl.ValueKind == JsonValueKind.True) e.Explicit = true;
            if (r.TryGetProperty("duration", out var d) && d.TryGetInt32(out var sec)) e.Duration = sec;
            list.Add(e);
            if (list.Count >= 25) break;
        }
        return list;
    }

    /// <summary>Ссылка на трек в iTunes Store (там песню можно купить файлом).</summary>
    public static async Task<string> ITunesUrlAsync(string artist, string title)
    {
        try
        {
            if (((artist?.Length ?? 0) + (title?.Length ?? 0)) > 300) return null;
            var q = Uri.EscapeDataString($"{artist} {title}");
            var json = await Http.GetStringAsync($"https://itunes.apple.com/search?term={q}&media=music&entity=song&limit=5&country=ru");
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
                if (r.TryGetProperty("trackViewUrl", out var u) && u.ValueKind == JsonValueKind.String) return Charts.HttpsOnly(u.GetString());
        }
        catch { }
        return null;
    }
}
