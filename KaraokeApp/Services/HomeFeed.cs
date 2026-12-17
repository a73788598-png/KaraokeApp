using System.Text.Json;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Данные для главной, вкладки «Чарты» и «Поиска»: общий топ-50, рекомендации, популярные и недавние запросы.
/// «Наш» топ-50 пока собирается из чартов Яндекс Музыки, Spotify и Apple Music (по очереди, без повторов);
/// когда появятся общие чарты KaraNova, здесь подключится сервер.
/// </summary>
public static class HomeFeed
{
    public const string All = "all";

    static readonly string[] Sources = { Charts.Yandex, Charts.Spotify, Charts.Apple };

    /// <summary>Какой чарт показывать во вкладке «Чарты»: all / yandex / spotify / apple. Запоминается.</summary>
    public static string Filter
    {
        get => Preferences.Get("chart_filter", All);
        set => Preferences.Set("chart_filter", value);
    }

    public static string TitleOf(string f) => f == All ? "ТОП-50 KARANOVA" : Charts.TitleOf(f);

    static List<ChartEntry> CachedOnly(string src)
    {
        try { return Charts.Cached(src)?.items; } catch { return null; }
    }

    /// <summary>Свежий чарт, если есть сеть; иначе то, что осталось в кэше.</summary>
    static async Task<List<ChartEntry>> Load(string src, bool force, CancellationToken ct)
    {
        var cached = Charts.Cached(src);
        if (cached.HasValue && !force && Charts.IsFresh(cached.Value.updated)) return cached.Value.items;
        try { return await Charts.FetchAsync(src, ct); }
        catch (OperationCanceledException) { throw; }
        catch { return cached?.items; }
    }

    /// <summary>Ключ для поиска одной и той же песни в разных чартах: без регистра, скобок, feat., «A, B» = «A & B».</summary>
    static string NormKey(ChartEntry e)
    {
        static string Clean(string t)
        {
            t = (t ?? "").ToLowerInvariant().Replace('ё', 'е');
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[\(\[][^\)\]]*[\)\]]", " ");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N} ]", " ");
            return System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        }
        var first = System.Text.RegularExpressions.Regex.Split(e.Artist ?? "", @",|&|\bfeat\.?\b|\bft\.?\b|\bx\b|\band\b|\bи\b|;", System.Text.RegularExpressions.RegexOptions.IgnoreCase)[0];
        return Clean(e.Title) + "|" + Clean(first);
    }

    static List<ChartEntry> Merge(IEnumerable<List<ChartEntry>> lists, int take)
    {
        var ls = lists.Where(l => l != null && l.Count > 0).ToList();
        var res = new List<ChartEntry>();
        var seen = new HashSet<string>();
        for (int i = 0; res.Count < take; i++)
        {
            bool any = false;
            foreach (var l in ls)
            {
                if (i >= l.Count) continue;
                any = true;
                var e = l[i];
                if (!seen.Add(NormKey(e)))
                {
                    // дубль песни из другого чарта: если там есть пометка «E», переносим её на уже добавленную запись
                    if (e.Explicit) { var k = NormKey(e); var ex = res.FirstOrDefault(r => NormKey(r) == k); if (ex != null) ex.Explicit = true; }
                    continue;
                }
                res.Add(new ChartEntry
                {
                    Title = e.Title, Artist = e.Artist, Duration = e.Duration, CoverUrl = e.CoverUrl, Trend = "same",
                    Explicit = e.Explicit,
                    Position = res.Count + 1
                });
                if (res.Count >= take) break;
            }
            if (!any) break;
        }
        return res;
    }

    /// <summary>Список для вкладки «Чарты». Для «Все» — общий топ-50, для остальных — сам чарт.</summary>
    public static async Task<List<ChartEntry>> LoadAsync(string filter, bool force, CancellationToken ct)
    {
        if (filter != All) return await Load(filter, force, ct);
        var lists = new List<List<ChartEntry>>();
        foreach (var s in Sources)
            lists.Add(await Load(s, force, ct));
        var merged = Merge(lists, 50);
        if (merged.Count == 0) throw new Exception("Чарты недоступны");
        CoverCache.Apply(merged);
        return merged;
    }

    /// <summary>Только то, что уже лежит на телефоне (мгновенно, без сети).</summary>
    public static List<ChartEntry> LoadCached(string filter)
    {
        if (filter != All) return CachedOnly(filter);
        var m = Merge(Sources.Select(CachedOnly), 50);
        if (m.Count > 0) CoverCache.Apply(m);
        return m.Count == 0 ? null : m;
    }

    /// <summary>Рекомендации: треки из верхушки всех чартов вперемешку. В течение суток набор не меняется.</summary>
    public static List<ChartEntry> Recommendations(int count)
    {
        var pool = new List<ChartEntry>();
        foreach (var s in Sources)
        {
            var l = CachedOnly(s);
            if (l != null) pool.AddRange(l.Take(30));
        }
        var rnd = new Random(DateTime.Now.Year * 1000 + DateTime.Now.DayOfYear);
        var res = new List<ChartEntry>();
        var seen = new HashSet<string>();
        foreach (var e in pool.OrderBy(_ => rnd.Next()))
        {
            if (!seen.Add(e.Key)) continue;
            res.Add(e);
            if (res.Count >= count) break;
        }
        CoverCache.Apply(res);
        return res;
    }

    /// <summary>Популярные запросы: самые частые исполнители из верха чартов, затем названия песен.</summary>
    public static List<string> PopularQueries(int count)
    {
        var top = new List<ChartEntry>();
        foreach (var s in Sources)
        {
            var l = CachedOnly(s);
            if (l != null) top.AddRange(l.Take(25));
        }
        var res = new List<string>();
        foreach (var g in top.Where(e => !string.IsNullOrWhiteSpace(e.Artist))
                     .GroupBy(e => e.Artist.Split(',')[0].Trim(), StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Count()))
        {
            res.Add(g.Key);
            if (res.Count >= count - 3) break;
        }
        foreach (var e in top.Take(10))
        {
            if (res.Count >= count) break;
            if (!string.IsNullOrWhiteSpace(e.Title) && !res.Contains(e.Title, StringComparer.OrdinalIgnoreCase)) res.Add(e.Title);
        }
        return res;
    }

    // ----- недавние запросы -----
    public static List<string> Recent
    {
        get
        {
            try { return JsonSerializer.Deserialize<List<string>>(Preferences.Get("recent_q", "[]")) ?? new(); }
            catch { return new(); }
        }
    }

    static void SaveRecent(List<string> l) => Preferences.Set("recent_q", JsonSerializer.Serialize(l));

    public static void AddRecent(string q)
    {
        q = (q ?? "").Trim();
        if (q.Length < 2) return;
        var l = Recent;
        l.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase));
        l.Insert(0, q);
        SaveRecent(l.Take(10).ToList());
    }

    public static void RemoveRecent(string q)
    {
        var l = Recent;
        l.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase));
        SaveRecent(l);
    }

    public static void ClearRecent() => Preferences.Remove("recent_q");
}
