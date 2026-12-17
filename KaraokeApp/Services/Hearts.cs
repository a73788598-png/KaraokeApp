using System.Text.Json;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>Трек, сохранённый сердечком из чарта/поиска/рекомендаций (скачивать его не обязательно).</summary>
public class SavedItem
{
    public string Title { get; set; }
    public string Artist { get; set; }
    public string CoverUrl { get; set; }
    public int Duration { get; set; }
    public bool Explicit { get; set; }
    public DateTime Added { get; set; }
}

/// <summary>Сердечки «Избранное» везде: у скачанных треков это TrackItem.Favorite, у остальных — список «Сохранённые».</summary>
public static class Hearts
{
    public static event Action Changed;

    static List<SavedItem> items;
    static string PathFile => Path.Combine(FileSystem.AppDataDirectory, "saved.json");

    public static List<SavedItem> Saved
    {
        get
        {
            if (items != null) return items;
            try { items = JsonSerializer.Deserialize<List<SavedItem>>(File.ReadAllText(PathFile)) ?? new(); } catch { items = new(); }
            return items;
        }
    }

    static void Save() { try { File.WriteAllText(PathFile, JsonSerializer.Serialize(Saved)); } catch { } }

    static TrackItem Downloaded(string title, string artist)
    {
        var k = Stats.Key(title, artist);
        return Library.Items.FirstOrDefault(t => Stats.Key(t.Title, t.Artist) == k);
    }

    public static bool IsSaved(string title, string artist)
    {
        var k = Stats.Key(title, artist);
        return Saved.Any(s => Stats.Key(s.Title, s.Artist) == k);
    }

    public static bool Is(object item) => item switch
    {
        TrackItem t => t.Favorite,
        ChartEntry e => IsSaved(e.Title, e.Artist) || (Downloaded(e.Title, e.Artist)?.Favorite ?? false),
        SavedItem s => true,
        _ => false
    };

    public static void Toggle(object item)
    {
        bool now;
        string title, artist;
        switch (item)
        {
            case TrackItem t:
                t.Favorite = !t.Favorite; now = t.Favorite; title = t.Title; artist = t.Artist;
                Library.Save();
                break;
            case ChartEntry e:
                {
                    now = !Is(e); title = e.Title; artist = e.Artist;
                    var k = Stats.Key(e.Title, e.Artist);
                    Saved.RemoveAll(s => Stats.Key(s.Title, s.Artist) == k);
                    if (now) Saved.Insert(0, new SavedItem { Title = e.Title, Artist = e.Artist, CoverUrl = e.CoverUrl, Duration = e.Duration, Explicit = e.Explicit, Added = DateTime.Now });
                    Save();
                    var d = Downloaded(e.Title, e.Artist);
                    if (d != null) { d.Favorite = now; Library.Save(); }
                    break;
                }
            case SavedItem s:
                {
                    now = false; title = s.Title; artist = s.Artist;
                    Saved.Remove(s); Save();
                    var d = Downloaded(s.Title, s.Artist);
                    if (d != null) { d.Favorite = false; Library.Save(); }
                    break;
                }
            default: return;
        }
        Stats.Track(now ? "heart" : "unheart", title, artist);
        Changed?.Invoke();
    }

    public static ChartEntry ToEntry(SavedItem s) => new()
    {
        Title = s.Title, Artist = s.Artist, CoverUrl = s.CoverUrl, Duration = s.Duration, Explicit = s.Explicit,
        Trend = "same", Position = 0
    };
}
