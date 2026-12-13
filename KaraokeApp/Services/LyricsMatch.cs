using System.Text;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>Сравнение текстов песен: совпадает ли текст пользователя с текстом из базы, построчно.</summary>
public static class LyricsMatch
{
    public static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in (s ?? "").ToLowerInvariant().Replace('ё', 'е'))
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        return sb.ToString().Trim();
    }

    static HashSet<string> Grams(string s)
    {
        var g = new HashSet<string>();
        s = " " + s + " ";
        for (int i = 0; i + 3 <= s.Length; i++) g.Add(s.Substring(i, 3));
        return g;
    }

    /// <summary>Похожесть двух строк 0..1.</summary>
    public static double Similar(string a, string b)
    {
        a = Norm(a); b = Norm(b);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var ga = Grams(a); var gb = Grams(b);
        int inter = ga.Count(gb.Contains);
        return inter / (double)(ga.Count + gb.Count - inter);
    }

    /// <summary>
    /// Переносит время строк из текста базы на текст пользователя.
    /// Возвращает время для каждой строки пользователя или null (не нашлась пара) и долю совпавших строк.
    /// </summary>
    public static (double?[] times, double ratio) MapTimes(IList<string> user, List<LyricLine> online)
    {
        var on = online.Where(l => Norm(l.Text).Length > 0).ToList();
        var times = new double?[user.Count];
        int ptr = 0, matched = 0;
        for (int i = 0; i < user.Count; i++)
        {
            double best = 0; int bj = -1;
            for (int j = ptr; j < Math.Min(on.Count, ptr + 6); j++)
            {
                double s = Similar(user[i], on[j].Text);
                if (s > best) { best = s; bj = j; }
            }
            if (bj >= 0 && best >= 0.45)
            {
                times[i] = on[bj].Time;
                ptr = bj + 1;
                matched++;
            }
        }
        return (times, user.Count == 0 ? 0 : matched / (double)user.Count);
    }

    /// <summary>
    /// Ищет в интернете оригинальный синхронный текст этой песни.
    /// Если есть текст пользователя — подходит только версия, где совпадает хотя бы половина строк.
    /// </summary>
    public static async Task<string> FindOriginalAsync(TrackItem t, IList<string> userLines, CancellationToken ct = default)
    {
        var found = await LrcLib.SearchAsync($"{t.Artist} {t.Title}".Trim(), ct);
        if (found.Count == 0)
            found = await LrcLib.SearchAsync($"{t.Title} {t.Artist}".Trim(), ct);
        foreach (var cand in found.Where(r => r.HasSynced && (r.Duration <= 0 || Math.Abs(r.Duration - t.Duration) < 8)).Take(6))
        {
            if (userLines == null || userLines.Count == 0) return cand.SyncedLyrics;
            var (_, ratio) = MapTimes(userLines, LyricLine.ParseLrc(cand.SyncedLyrics));
            if (ratio >= 0.5) return cand.SyncedLyrics;
        }
        return null;
    }

    /// <summary>Совпадает ли текст трека с текстом из базы (значит, он и был взят оттуда).</summary>
    public static bool SameText(List<LyricLine> a, List<LyricLine> b)
    {
        var ua = a.Select(l => l.Text).Where(t => Norm(t).Length > 0).ToList();
        var (_, ratio) = MapTimes(ua, b);
        return ratio >= 0.7;
    }
}
