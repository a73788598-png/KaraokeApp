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

    public static List<LyricLine> Align(string trackId, IList<string> lines, CancellationToken ct = default)
    {
        var env = Envelope(Library.LeadPath(trackId), Library.BackPath(trackId), ct);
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

            // притягиваем к ближайшему началу фразы (вдохи между строками)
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

    static float[] Envelope(string leadPath, string backPath, CancellationToken ct)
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
                float l = (short)(ba[o] | ba[o + 1] << 8) + (short)(bb[o] | bb[o + 1] << 8);
                float r = (short)(ba[o + 2] | ba[o + 3] << 8) + (short)(bb[o + 2] | bb[o + 3] << 8);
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
