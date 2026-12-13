using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Автоматически расставляет время для строк текста по дорожке вокала:
/// находит участки, где звучит голос, и распределяет по ним строки
/// пропорционально числу слогов, притягивая начало строк к началу фраз.
/// </summary>
public static class LyricsAligner
{
    const int Rate = 44100;
    const int Win = 2205;              // 50 мс
    const double FrameSec = Win / (double)Rate;

    public static List<LyricLine> Align(string trackId, IList<string> lines, ISet<int> sectionStarts, CancellationToken ct = default, bool leadOnly = false)
    {
        var env = Envelope(Library.LeadPath(trackId), Library.BackPath(trackId), ct, leadOnly);
        double duration = env.Length * FrameSec;
        var result = new List<LyricLine>();
        if (lines.Count == 0) return result;

        // порог голоса
        var sorted = env.Where(v => v > 0).OrderBy(v => v).ToArray();
        float p90 = sorted.Length > 0 ? sorted[(int)(sorted.Length * 0.9)] : 0;
        float thr = Math.Max(p90 * 0.18f, 0.003f);

        // участки голоса
        var segs = new List<(int s, int e)>();
        int start = -1;
        for (int i = 0; i < env.Length; i++)
        {
            bool v = env[i] > thr;
            if (v && start < 0) start = i;
            if (!v && start >= 0) { segs.Add((start, i)); start = -1; }
        }
        if (start >= 0) segs.Add((start, env.Length));

        var merged = new List<(int s, int e)>();
        foreach (var sg in segs)
        {
            if (merged.Count > 0 && sg.s - merged[^1].e < 7) merged[^1] = (merged[^1].s, sg.e);
            else merged.Add(sg);
        }
        merged.RemoveAll(sg => sg.e - sg.s < 4);

        var weights = lines.Select(Syllables).ToArray();
        double totalW = weights.Sum();

        if (merged.Count == 0)
        {
            double t = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                result.Add(new LyricLine { Time = t, Text = lines[i] });
                t += duration * weights[i] / totalW;
            }
            return result;
        }

        // --- привязка строк к фразам голоса (динамическое программирование) ---
        // Вместо деления «по слогам» на весь трек (ошибка копится, и текст уезжает на строку),
        // ищем такую разбивку голоса на N фраз, где длина каждой ближе всего к числу слогов строки,
        // а границы тянутся к настоящим паузам и вдохам.
        var units = new List<(int s, int e, double gap)>();   // gap — пауза перед участком, сек
        {
            int lastEnd = -1;
            foreach (var sg in segs.Where(x => x.e - x.s >= 2))
            {
                // сливаем совсем короткие провалы (< 0,15 c)
                if (units.Count > 0 && sg.s - units[^1].e < 3) { var u = units[^1]; units[^1] = (u.s, sg.e, u.gap); lastEnd = sg.e; continue; }
                units.Add((sg.s, sg.e, lastEnd < 0 ? 5 : (sg.s - lastEnd) * FrameSec));
                lastEnd = sg.e;
            }
            // длинные участки без пауз (быстрый речитатив) режем по самым тихим местам
            for (int pass = 0; pass < 6; pass++)
            {
                bool any = false;
                for (int u = 0; u < units.Count; u++)
                {
                    var (us, ue, ug) = units[u];
                    if ((ue - us) * FrameSec <= 2.4) continue;
                    int lo = us + (int)(0.7 / FrameSec), hi = ue - (int)(0.7 / FrameSec);
                    if (hi <= lo) continue;
                    int m = lo;
                    for (int f = lo; f < hi; f++) if (env[f] < env[m]) m = f;
                    units[u] = (us, m, ug);
                    units.Insert(u + 1, (m, ue, 0));
                    any = true; u++;
                }
                if (!any) break;
            }
        }
        int M = units.Count, N = lines.Count;
        var cs = new double[M + 1];                              // накопленное «звучащее» время
        for (int k = 0; k < M; k++) cs[k + 1] = cs[k] + (units[k].e - units[k].s) * FrameSec;
        double voiced = cs[M];

        if (M >= N && voiced > 1)
        {
            double sec = voiced / totalW;                        // секунд голоса на слог
            const int MaxU = 14;
            double skipPen = 0.6;                                // штраф за секунду неиспользованного голоса
            var f = new double[N + 1, M + 1];
            var from = new int[N + 1, M + 1];
            for (int i = 0; i <= N; i++) for (int k = 0; k <= M; k++) f[i, k] = double.MaxValue / 4;
            for (int k = 0; k <= M; k++) f[0, k] = skipPen * cs[k];
            for (int i = 1; i <= N; i++)
            {
                double expect = sec * weights[i - 1] + 0.25;
                for (int k = i; k <= M; k++)
                {
                    for (int j = k - 1; j >= Math.Max(i - 1, k - MaxU); j--)
                    {
                        if (f[i - 1, j] > 1e17) continue;
                        double d = cs[k] - cs[j] + 0.25;
                        double r = Math.Log(d / expect);
                        double cost = r * r;
                        // начало строки на настоящей паузе — хорошо
                        double g = Math.Min(units[j].gap, 0.8) / 0.8;
                        bool isSec = sectionStarts != null && sectionStarts.Contains(i - 1);
                        cost -= (isSec ? 1.6 : 0.7) * g;
                        if (isSec) cost += 0.6 * (1 - g);
                        double v = f[i - 1, j] + cost;
                        if (v < f[i, k]) { f[i, k] = v; from[i, k] = j; }
                    }
                }
            }
            double bestV = double.MaxValue; int bestK = -1;
            for (int k = N; k <= M; k++)
            {
                double v = f[N, k] + skipPen * (voiced - cs[k]);
                if (v < bestV) { bestV = v; bestK = k; }
            }
            if (bestK > 0)
            {
                var startUnit = new int[N];
                int kk = bestK;
                for (int i = N; i >= 1; i--) { int j = from[i, kk]; startUnit[i - 1] = j; kk = j; }
                double pv = -1;
                for (int i = 0; i < N; i++)
                {
                    double t = units[startUnit[i]].s * FrameSec;
                    if (t <= pv + 0.3) t = pv + 0.3;
                    result.Add(new LyricLine { Time = Math.Max(0, t - 0.1), Text = lines[i] });
                    pv = t;
                }
                return result;
            }
        }

        // запасной вариант: участков меньше, чем строк — делим по слогам
        double voicedTotal = merged.Sum(sg => (double)(sg.e - sg.s));
        var onsets = merged.Select(sg => sg.s * FrameSec).ToList();

        double VoicedToReal(double v)
        {
            foreach (var sg in merged)
            {
                double len = sg.e - sg.s;
                if (v <= len) return (sg.s + v) * FrameSec;
                v -= len;
            }
            return merged[^1].e * FrameSec;
        }

        double cum = 0, prev = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            double t = VoicedToReal(voicedTotal * cum / totalW);
            double best = t, bestDist = double.MaxValue;
            foreach (var o in onsets)
            {
                double d = o - t;
                if (d < -2.0 || d > 1.2) continue;
                if (Math.Abs(d) < bestDist && o > prev + 0.5) { bestDist = Math.Abs(d); best = o; }
            }
            if (best <= prev + 0.3) best = prev + 0.3;

            result.Add(new LyricLine { Time = Math.Max(0, best - 0.1), Text = lines[i] });
            prev = best;
            cum += weights[i];
        }
        return result;
    }

    static double Syllables(string line)
    {
        int n = 0;
        foreach (var c in line.ToLowerInvariant())
            if ("аеёиоуыэюяaeiouy".IndexOf(c) >= 0) n++;
        return Math.Max(1, n);
    }

    static float[] Envelope(string leadPath, string backPath, CancellationToken ct, bool leadOnly = false)
    {
        using var a = File.OpenRead(leadPath);
        using var b = File.OpenRead(backPath);
        int frames = (int)(Math.Min(a.Length, b.Length) / 4 / Win);
        var env = new float[frames];
        var ba = new byte[Win * 4];
        var bb = new byte[Win * 4];
        for (int f = 0; f < frames; f++)
        {
            if ((f & 255) == 0) ct.ThrowIfCancellationRequested();
            a.ReadExactly(ba);
            b.ReadExactly(bb);
            double sum = 0;
            for (int i = 0; i < Win; i++)
            {
                int o = i * 4;
                float l = (short)(ba[o] | ba[o + 1] << 8) + (leadOnly ? 0 : (short)(bb[o] | bb[o + 1] << 8));
                float r = (short)(ba[o + 2] | ba[o + 3] << 8) + (leadOnly ? 0 : (short)(bb[o + 2] | bb[o + 3] << 8));
                float m = (l + r) * 0.5f / 32768f;
                sum += m * m;
            }
            env[f] = (float)Math.Sqrt(sum / Win);
        }
        // сглаживание
        var s = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float acc = 0; int c = 0;
            for (int k = -2; k <= 2; k++)
            {
                int j = i + k;
                if (j >= 0 && j < frames) { acc += env[j]; c++; }
            }
            s[i] = acc / c;
        }
        return s;
    }
}
