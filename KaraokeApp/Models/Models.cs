using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Maui.Graphics;
using KaraokeApp.Services;

namespace KaraokeApp.Models;

public static class CoverPalette
{
    static readonly string[] Colors = { "#FF3EA5", "#2DE2FF", "#C6FF3D", "#FFD23E", "#FF7A2D", "#A98BFF" };

    public static Color For(string key)
    {
        int h = 0;
        foreach (var c in key ?? "") h = unchecked(h * 31 + c);
        return Color.FromArgb(Colors[Math.Abs(h % Colors.Length)]);
    }

    public static string Initial(string title)
        => string.IsNullOrWhiteSpace(title) ? "♪" : title.Trim().Substring(0, 1).ToUpperInvariant();

    public static string Time(double sec)
    {
        if (sec < 0 || double.IsNaN(sec)) sec = 0;
        int m = (int)(sec / 60), s = (int)(sec % 60);
        return $"{m}:{s:00}";
    }
}

/// <summary>Результат поиска в открытой базе текстов LRCLIB.</summary>
public class SearchResult
{
    public string Title { get; set; }
    public string Artist { get; set; }
    public string Album { get; set; }
    public double Duration { get; set; }
    public string SyncedLyrics { get; set; }
    public string PlainLyrics { get; set; }

    public bool HasSynced => !string.IsNullOrWhiteSpace(SyncedLyrics);
    public string DurationText => Duration > 0 ? CoverPalette.Time(Duration) : "";
    public string Initial => CoverPalette.Initial(Title);
    public Color CoverColor => CoverPalette.For(Title + Artist);
    public string Subtitle => string.IsNullOrWhiteSpace(Album) ? Artist : $"{Artist} · {Album}";
}

/// <summary>Обработанный трек в библиотеке.</summary>
public class TrackItem
{
    public string Id { get; set; }
    public string Title { get; set; }
    public string Artist { get; set; }
    public double Duration { get; set; }
    public string SyncedLyrics { get; set; }
    public string PlainLyrics { get; set; }
    /// <summary>Ручные отметки подпевок по номерам строк: "3:1;7:0" (1 — подпевка, 0 — не подпевка).</summary>
    public string BackMarks { get; set; }
    /// <summary>Текст с таймингами до «Подогнать текст» — чтобы можно было вернуть.</summary>
    public string SyncedBackup { get; set; }
    /// <summary>Подпевки по времени, вручную: "12.500-15.250;70-74.2" (секунды).</summary>
    public string BackTimes { get; set; }
    /// <summary>Строки-подпевки, найденные Gemini (индексы через «;»).</summary>
    public string AiBack { get; set; }
    /// <summary>Подпевки Gemini до перепроверки (чтобы можно было вернуть).</summary>
    public string AiBackPrev { get; set; }
    public bool AiBackDone { get; set; }
    public int AiBackLines { get; set; }
    /// <summary>"fast" или "neural"</summary>
    public string Mode { get; set; }
    public DateTime Created { get; set; }
    /// <summary>Отмечен сердечком в плеере.</summary>
    public bool Favorite { get; set; }

    [JsonIgnore] public string Initial => CoverPalette.Initial(Title);
    [JsonIgnore] public Color CoverColor => CoverPalette.For(Title + Artist);

    string expSynced, expPlain; bool expValue, expKnown;
    /// <summary>Значок «E»: в тексте есть мат или явные упоминания наркотиков (считается по тексту, пересчитывается при его смене).</summary>
    [JsonIgnore] public bool IsExplicit
    {
        get
        {
            if (!expKnown || !ReferenceEquals(expSynced, SyncedLyrics) || !ReferenceEquals(expPlain, PlainLyrics))
            {
                expSynced = SyncedLyrics; expPlain = PlainLyrics; expKnown = true;
                try { expValue = KaraokeApp.Services.ExplicitCheck.Check(string.IsNullOrWhiteSpace(SyncedLyrics) ? PlainLyrics : SyncedLyrics); } catch { expValue = false; }
            }
            return expValue;
        }
    }
    [JsonIgnore] public string ModeText => Mode == "neural" ? "Нейросеть" : "Быстрый режим";
    public string CoverName { get; set; } = "cover.jpg";
    /// <summary>Тайминги текста уже выровнены по дорожке вокала.</summary>
    public bool Refined { get; set; }
    /// <summary>Версия алгоритма подстройки, которым выровнен текст.</summary>
    public int RefineVersion { get; set; }
    /// <summary>Текст размечен вручную — автоматически не трогаем.</summary>
    public bool ManualSync { get; set; }
    /// <summary>Исходные тайминги (из базы или автоподстройки) до выравнивания по голосу.</summary>
    public string OriginalLyrics { get; set; }
    /// <summary>Откуда текст: lrclib — из базы, user — вставил пользователь, auto — подстроен по голосу.</summary>
    public string LyricsSource { get; set; }
    /// <summary>Уже проверяли, нет ли в интернете оригинального синхронного текста.</summary>
    public bool OriginalChecked { get; set; }
    /// <summary>Версия алгоритма деления голоса на основной и бэк.</summary>
    public int SplitVersion { get; set; }
    /// <summary>Трек сделан облегчённо (быстрый первый результат) — фоном его можно «доделать» всеми нейросетями.</summary>
    public bool NeedsFull { get; set; }
    [JsonIgnore] public string CoverFile
    {
        get
        {
            var p = Library.CoverPath(Id, CoverName);
            return File.Exists(p) ? p : null;
        }
    }
    [JsonIgnore] public bool HasLyrics => !string.IsNullOrWhiteSpace(SyncedLyrics);
}

/// <summary>Задание на обработку, которое передаётся с экрана поиска на экран обработки.</summary>
public class ProcessingJob
{
    public string AudioPath { get; set; }
    public string Title { get; set; }
    public string Artist { get; set; }
    public string SyncedLyrics { get; set; }
    public string PlainLyrics { get; set; }
    /// <summary>Если текста ещё нет — по этой строке его ищем в LRCLIB.</summary>
    public string LyricsQuery { get; set; }
    /// <summary>Обложка, найденная заранее на экране обработки.</summary>
    public byte[] CoverBytes { get; set; }
}

public class LyricLine
{
    public double Time { get; set; }
    public string Text { get; set; }

    static readonly Regex Tag = new(@"\[(\d+):(\d+(?:[.,]\d+)?)\]", RegexOptions.Compiled);

    public static List<LyricLine> ParseLrc(string lrc)
    {
        var list = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(lrc)) return list;
        foreach (var raw in lrc.Replace("\r", "").Split('\n'))
        {
            var matches = Tag.Matches(raw);
            if (matches.Count == 0) continue;
            var text = Tag.Replace(raw, "").Trim();
            if (text.Length == 0) text = "• • •";
            foreach (Match m in matches)
            {
                double t = int.Parse(m.Groups[1].Value) * 60 +
                           double.Parse(m.Groups[2].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
                list.Add(new LyricLine { Time = t, Text = text });
            }
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        if (list.Count > 0)
        {
            // три точки в начале (вступление) и в конце (после последней строки)
            if (list[0].Text != "• • •" && list[0].Time >= 4) list.Insert(0, new LyricLine { Time = 0, Text = "• • •" });
            if (list[^1].Text != "• • •") list.Add(new LyricLine { Time = list[^1].Time + 6, Text = "• • •" });
        }
        return list;
    }
}

public static class Lrc
{
    public static string Build(IEnumerable<LyricLine> lines)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var l in lines)
        {
            double t = Math.Max(0, l.Time);
            int m = (int)(t / 60);
            double s = t - m * 60;
            sb.Append('[').Append(m.ToString("00")).Append(':')
              .Append(s.ToString("00.00", System.Globalization.CultureInfo.InvariantCulture))
              .Append(']').Append(l.Text).Append('\n');
        }
        return sb.ToString();
    }
}
