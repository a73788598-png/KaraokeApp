using System.Runtime.InteropServices;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Анализ дорожки вокала: где звучит голос и где начинаются фразы.
/// На этом построены самоподстройка строк и пословная заливка текста.
/// </summary>
public static class VocalTiming
{
    public const double FrameSec = 0.02; // 20 мс
    const int Win = 882;

    public sealed class Voice
    {
        public float[] Env;
        public float Thr;
        public double[] Onsets;
        public double Duration => Env.Length * FrameSec;
    }

    /// <summary>Пословная разметка одной строки.</summary>
    public sealed class LineWords
    {
        public int[] CharStart, CharEnd;
        public double[] Start, End;
        /// <summary>Где в строке реально звучит голос (для подпевок в скобках).</summary>
        public double VoiceStart = -1, VoiceEnd = -1;
        /// <summary>Начало «хвоста» после последней заметной паузы в строке и конец «головы» до первой (-1 — нет).</summary>
        public double TailStart = -1, HeadEnd = -1;

        /// <summary>То же, но дробное: плавное продвижение внутри слова.</summary>
        public double CharsSungF(double pos)
        {
            if (Start.Length == 0 || pos < Start[0]) return 0;
            for (int k = 0; k < Start.Length; k++)
            {
                if (pos < Start[k]) return CharEnd[k - 1];
                if (pos < End[k])
                {
                    double f = (pos - Start[k]) / Math.Max(0.01, End[k] - Start[k]);
                    return CharStart[k] + (CharEnd[k] - CharStart[k]) * f;
                }
            }
            return CharEnd[^1];
        }

        /// <summary>Сколько символов строки уже спето к моменту pos.</summary>
        public int CharsSung(double pos)
        {
            if (Start.Length == 0 || pos < Start[0]) return 0;
            for (int k = 0; k < Start.Length; k++)
            {
                if (pos < Start[k]) return CharEnd[k - 1];
                if (pos < End[k])
                {
                    double f = (pos - Start[k]) / Math.Max(0.01, End[k] - Start[k]);
                    return CharStart[k] + (int)Math.Round((CharEnd[k] - CharStart[k]) * f);
                }
            }
            return CharEnd[^1];
        }
    }

    // ---------- огибающая голоса ----------

    public static Voice Load(string trackId, CancellationToken ct = default)
    {
        float[] env = null;
        var path = Library.EnvPath(trackId);
        try
        {
            // битый/пустой кэш огибающей — просто пересчитываем
            if (File.Exists(path))
            {
                var raw = File.ReadAllBytes(path);
                if (raw.Length >= 4) env = MemoryMarshal.Cast<byte, float>(raw.AsSpan(0, raw.Length & ~3)).ToArray();
            }
        }
        catch { env = null; }
        if (env == null || env.Length == 0)
        {
            env = Compute(Library.LeadPath(trackId), Library.BackPath(trackId), ct);
            if (env.Length > 0)
            {
                try
                {
                    var tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, MemoryMarshal.AsBytes(env.AsSpan()).ToArray());
                    File.Move(tmp, path, true);
                }
                catch { }
            }
        }
        // NaN/Inf в кэше не должны ломать сортировку и пороги
        for (int q = 0; q < env.Length; q++) if (!float.IsFinite(env[q])) env[q] = 0;

        var sorted = env.Where(v => v > 0).OrderBy(v => v).ToArray();
        float p90 = sorted.Length > 0 ? sorted[(int)(sorted.Length * 0.9)] : 0;
        float thr = Math.Max(p90 * 0.18f, 0.003f);

        // начала фраз: голос появился после паузы хотя бы 0,16 с (короткие провалы до 0,1 с не считаем паузой)
        var onsets = new List<double>();
        int silence = 1000, shortGap = 0;
        bool voiced = false;
        for (int i = 0; i < env.Length; i++)
        {
            bool v = env[i] > thr;
            if (v)
            {
                if (!voiced && silence >= 8) onsets.Add(i * FrameSec);
                voiced = true;
                silence = 0;
                shortGap = 0;
            }
            else
            {
                silence++;
                shortGap++;
                if (shortGap > 5) voiced = false;
            }
        }
        return new Voice { Env = env, Thr = thr, Onsets = onsets.ToArray() };
    }

    static float[] Compute(string leadPath, string backPath, CancellationToken ct)
    {
        using var a = File.OpenRead(leadPath);
        using var b = File.OpenRead(backPath);
        int frames = (int)(Math.Min(a.Length, b.Length) / 4 / Win);
        var env = new float[frames];
        var ba = new byte[Win * 4];
        var bb = new byte[Win * 4];
        for (int f = 0; f < frames; f++)
        {
            if ((f & 511) == 0) ct.ThrowIfCancellationRequested();
            a.ReadExactly(ba);
            b.ReadExactly(bb);
            var sa = MemoryMarshal.Cast<byte, short>(ba);
            var sb = MemoryMarshal.Cast<byte, short>(bb);
            double sum = 0;
            for (int i = 0; i < Win; i++)
            {
                float m = (sa[2 * i] + sa[2 * i + 1] + sb[2 * i] + sb[2 * i + 1]) * (0.5f / 32768f);
                sum += m * m;
            }
            env[f] = (float)Math.Sqrt(sum / Win);
        }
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

    // ---------- самоподстройка строк ----------

    static bool IsPause(string text) => text.Trim() == "• • •";

    static double Nearest(double[] onsets, double t)
    {
        int i = Array.BinarySearch(onsets, t);
        if (i >= 0) return onsets[i];
        i = ~i;
        double best = double.MaxValue;
        if (i < onsets.Length) best = onsets[i];
        if (i > 0 && Math.Abs(onsets[i - 1] - t) < Math.Abs(best - t)) best = onsets[i - 1];
        return best;
    }

    public const int RefineVersion = 4;

    static double Match(double[] on, IEnumerable<double> times)
    {
        double sc = 0;
        foreach (var p in times)
        {
            double d = (Nearest(on, p) - p) / 0.2;
            sc += Math.Exp(-d * d);
        }
        return sc;
    }

    /// <summary>
    /// Выравнивает время строк по реальному голосу в этом файле. Осторожно, чтобы не «перескочить» на строку:
    /// 1) общий сдвиг (до ±1,5 с) и темп (±1,5 %) по всей песне — с штрафом за отклонение;
    /// 2) поправка по кускам из 8 строк, каждый кусок может сдвинуться не больше чем на 0,6 с
    ///    относительно предыдущего — так ловится постепенное отставание к концу трека;
    /// 3) мелкая привязка строки к началу фразы в пределах 0,3 с, без накопления.
    /// </summary>
    public static List<LyricLine> Refine(List<LyricLine> lines, Voice voice)
    {
        var on = voice.Onsets;
        if (lines.Count == 0 || on.Length < 3) return lines;
        var idx = Enumerable.Range(0, lines.Count).Where(i => !IsPause(lines[i].Text)).ToArray();
        if (idx.Length == 0) return lines;

        // 0) большой сдвиг (до ±12 с): текст из базы может быть от другой версии песни (длиннее/короче вступление)
        {
            double z0 = Match(on, idx.Select(i => lines[i].Time));
            double zb = z0, zo = 0;
            var scores = new double[241];
            for (int oi = -120; oi <= 120; oi++)
            {
                double off = oi * 0.1;
                double sc = Match(on, idx.Select(i => lines[i].Time + off)) - 0.12 * Math.Abs(off);
                scores[oi + 120] = sc;
                if (sc > zb) { zb = sc; zo = off; }
            }
            // второй по силе пик вдали от лучшего: если он почти такой же, песня с повторами — сдвиг ненадёжен
            double second = 0;
            for (int q = 0; q < scores.Length; q++)
                if (Math.Abs((q - 120) * 0.1 - zo) > 1.0 && scores[q] > second) second = scores[q];
            if (Math.Abs(zo) > 0.6 && zb > z0 * 1.8 + 4.0 && zb > second * 1.3)
                lines = lines.Select(l => new LyricLine { Time = Math.Max(0, l.Time + zo), Text = l.Text }).ToList();
        }

        // 1) общий сдвиг и темп
        double s0 = Match(on, idx.Select(i => lines[i].Time));
        double best = s0, bScale = 1, bOff = 0;
        for (int si = -15; si <= 15; si++)
        {
            double scale = 1 + si * 0.001;
            for (int oi = -30; oi <= 30; oi++)
            {
                double off = oi * 0.05;
                double sc = Match(on, idx.Select(i => lines[i].Time * scale + off)) - 0.8 * Math.Abs(off) - 30 * Math.Abs(scale - 1);
                if (sc > best) { best = sc; bScale = scale; bOff = off; }
            }
        }
        if (best < s0 * 1.2 + 0.5) { bScale = 1; bOff = 0; }
        var t1 = lines.Select(l => l.Time * bScale + bOff).ToArray();

        // 2) кусками по 8 строк, следим за плавным уходом
        const int W = 8;
        var centers = new List<double>();
        var offs = new List<double>();
        double cur = 0;
        for (int s = 0; s < idx.Length; s += W)
        {
            var seg = idx.Skip(s).Take(W).Select(i => t1[i]).ToArray();
            double Score(double o) => Match(on, seg.Select(t => t + o)) - Math.Abs(o - cur);
            double curScore = Score(cur), bestO = cur, bestS = curScore;
            for (int k = -12; k <= 12; k++)
            {
                double o = cur + k * 0.05;
                double sc = Score(o);
                if (sc > bestS) { bestS = sc; bestO = o; }
            }
            if (bestS > curScore + 0.6) cur = bestO;
            centers.Add(seg[Math.Min(seg.Length - 1, W / 2)]);
            offs.Add(cur);
        }

        double OffsetAt(double t)
        {
            if (t <= centers[0]) return offs[0];
            for (int k = 1; k < centers.Count; k++)
                if (t <= centers[k])
                {
                    double f = (t - centers[k - 1]) / Math.Max(0.001, centers[k] - centers[k - 1]);
                    return offs[k - 1] + (offs[k] - offs[k - 1]) * f;
                }
            return offs[^1];
        }

        // 3) мелкая привязка
        var result = new List<LyricLine>(lines.Count);
        double prev = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            double t = t1[i] + OffsetAt(t1[i]);
            if (!IsPause(lines[i].Text))
            {
                double o = Nearest(on, t);
                if (Math.Abs(o - t) < 0.3 && o > prev + 0.25) t = o;
            }
            if (t <= prev + 0.2) t = prev + 0.2;
            t = Math.Clamp(t, 0, voice.Duration);
            result.Add(new LyricLine { Time = Math.Max(0, t - 0.05), Text = lines[i].Text });
            prev = t;
        }
        return result;
    }

    // ---------- подпевки по тексту: всё, что в скобках ----------

    /// <summary>
    /// Находит в тексте фрагменты в скобках — так обычно пишут подпевки: «(да)», «(эй)», «(кис-кис)».
    /// По пословной разметке превращает их во временные участки.
    /// </summary>
    public static List<(double s, double e)> BackSegments(List<LyricLine> lines, List<LineWords> words)
    {
        var segs = new List<(double s, double e)>();
        for (int li = 0; li < lines.Count && li < words.Count; li++)
        {
            var text = lines[li].Text;
            var w = words[li];
            int depth = 0, open = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '(' || ch == '[') { if (depth++ == 0) open = i; }
                else if ((ch == ')' || ch == ']') && depth > 0 && --depth == 0)
                {
                    double s = double.MaxValue, e = double.MinValue;
                    for (int k = 0; k < w.CharStart.Length; k++)
                    {
                        // слово пересекается со скобками
                        if (w.CharEnd[k] > open && w.CharStart[k] < i + 1)
                        {
                            s = Math.Min(s, w.Start[k]);
                            e = Math.Max(e, w.End[k]);
                        }
                    }
                    if (s < e)
                    {
                        // скобки в конце строки — подпевка тянется до конца фразы; в начале — с начала фразы.
                        // Время слов лишь оценка, поэтому границы берём с запасом: лучше захватить лишнее, чем обрезать «пол-у».
                        string before = text.Substring(0, open).Trim();
                        string after = i + 1 < text.Length ? text.Substring(i + 1).Trim(' ', '.', ',', '!', '?', ';', '…', '-', '—') : "";
                        string inner = text.Substring(open + 1, i - open - 1);
                        double lo = s - 0.3, hi = e + 0.45;
                        double dur = Math.Max(0.7, 0.4 * Syllables(inner) + 0.5);
                        if (after.Length == 0 && w.VoiceEnd > 0)
                        {
                            // подпевка в конце строки: от самой заметной паузы перед хвостом (если есть), иначе по длине слова
                            lo = w.TailStart > 0 && w.VoiceEnd - w.TailStart < 2.4 ? w.TailStart - 0.1 : w.VoiceEnd - dur;
                            hi = w.VoiceEnd + 0.6;
                        }
                        else if (before.Length == 0 && w.VoiceStart >= 0)
                        {
                            lo = w.VoiceStart - 0.15;
                            hi = w.HeadEnd > 0 && w.HeadEnd - w.VoiceStart < 2.4 ? w.HeadEnd + 0.1 : w.VoiceStart + dur;
                        }
                        segs.Add((Math.Max(0, lo), hi));
                    }
                }
            }
        }
        segs.Sort((a, b) => a.s.CompareTo(b.s));
        // склеиваем пересекающиеся
        var merged = new List<(double s, double e)>();
        foreach (var sg in segs)
        {
            if (merged.Count > 0 && sg.s <= merged[^1].e) merged[^1] = (merged[^1].s, Math.Max(merged[^1].e, sg.e));
            else merged.Add(sg);
        }
        return merged;
    }


    // ---------- подпевки без скобок: по дорожкам разделения и ручным отметкам ----------

    /// <summary>Огибающие основной и бэк-дорожек отдельно (нужны, чтобы понять, кто поёт строку).</summary>
    public static (float[] lead, float[] back) LoadStemEnv(string trackId, CancellationToken ct = default)
    {
        using var a = File.OpenRead(Library.LeadPath(trackId));
        using var b = File.OpenRead(Library.BackPath(trackId));
        int frames = (int)(Math.Min(a.Length, b.Length) / 4 / Win);
        var el = new float[frames]; var eb = new float[frames];
        var ba = new byte[Win * 4]; var bb = new byte[Win * 4];
        for (int f = 0; f < frames; f++)
        {
            if ((f & 511) == 0) ct.ThrowIfCancellationRequested();
            a.ReadExactly(ba); b.ReadExactly(bb);
            var sa = MemoryMarshal.Cast<byte, short>(ba);
            var sb = MemoryMarshal.Cast<byte, short>(bb);
            double l = 0, k = 0;
            for (int i = 0; i < Win; i++)
            {
                float m1 = (sa[2 * i] + sa[2 * i + 1]) * (0.5f / 32768f);
                float m2 = (sb[2 * i] + sb[2 * i + 1]) * (0.5f / 32768f);
                l += m1 * m1; k += m2 * m2;
            }
            el[f] = (float)Math.Sqrt(l / Win); eb[f] = (float)Math.Sqrt(k / Win);
        }
        return (el, eb);
    }

    /// <summary>Строки, где бэк-дорожка заметно громче основной, — считаем подпевками.</summary>
    public static bool[] AutoBackLines(List<LyricLine> lines, List<LineWords> words, float[] lead, float[] back)
    {
        var res = new bool[lines.Count];
        for (int i = 0; i < lines.Count && i < words.Count; i++)
        {
            if (IsPause(lines[i].Text)) continue;
            var w = words[i];
            if (w.VoiceStart < 0) continue;
            int f0 = Math.Max(0, (int)(w.VoiceStart / FrameSec)), f1 = Math.Min(Math.Min(lead.Length, back.Length), (int)(w.VoiceEnd / FrameSec));
            if (f1 - f0 < 10) continue;
            double sl = 0, sb = 0;
            for (int f = f0; f < f1; f++) { sl += lead[f] * lead[f]; sb += back[f] * back[f]; }
            res[i] = sb > 1.5 * sl;
        }
        return res;
    }

    public static Dictionary<int, bool> ParseMarks(string s)
    {
        var d = new Dictionary<int, bool>();
        if (string.IsNullOrEmpty(s)) return d;
        foreach (var part in s.Split(';'))
        {
            var kv = part.Split(':');
            if (kv.Length == 2 && int.TryParse(kv[0], out int i)) d[i] = kv[1] == "1";
        }
        return d;
    }

    /// <summary>Время «м:сс:сс» (сотые доли), также «м:сс» и «м:сс.сс» → секунды; -1, если не разобрали.</summary>
    public static double ParseTime(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return -1;
        var parts = s.Trim().Replace(',', '.').Replace('.', ':').Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 1 || parts.Length > 3) return -1;
        foreach (var p in parts) foreach (var ch in p) if (ch < '0' || ch > '9') return -1;
        double m = 0, sec = 0, frac = 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length == 1) sec = double.Parse(parts[0], inv);
        else { m = double.Parse(parts[0], inv); sec = double.Parse(parts[1], inv); }
        if (parts.Length == 3) frac = double.Parse("0." + parts[2], System.Globalization.CultureInfo.InvariantCulture);
        return m * 60 + sec + frac;
    }

    /// <summary>Секунды → «м:сс:сс» (сотые доли, 00–99).</summary>
    public static string FormatTime(double sec)
    {
        int cs = (int)Math.Round(Math.Max(0, sec) * 100);
        return $"{cs / 6000}:{cs / 100 % 60:00}:{cs % 100:00}";
    }

    /// <summary>"12.5-15.25;70-74" → отрезки в секундах.</summary>
    public static List<(double s, double e)> ParseTimes(string raw)
    {
        var r = new List<(double s, double e)>();
        if (string.IsNullOrEmpty(raw)) return r;
        foreach (var part in raw.Split(';'))
        {
            var ab = part.Split('-');
            if (ab.Length != 2) continue;
            if (double.TryParse(ab[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a) &&
                double.TryParse(ab[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b) && b > a)
                r.Add((a, b));
        }
        return r;
    }

    public static string FormatTimes(IEnumerable<(double s, double e)> segs) =>
        string.Join(";", segs.Select(x => x.s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "-" + x.e.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Интервал строки: от её начала до следующей (но не дольше 8 с).</summary>
    public static (double a, double b) LineSpan(IList<LyricLine> ls, int i)
    {
        double a = ls[i].Time;
        double b = i + 1 < ls.Count ? ls[i + 1].Time : a + 4;
        return (a, Math.Min(Math.Max(b, a + 0.3), a + 8));
    }

    /// <summary>Сколько секунд интервала [a,b] закрыто подпевками.</summary>
    public static double Overlap(IEnumerable<(double s, double e)> segs, double a, double b)
    {
        double ov = 0;
        foreach (var sg in segs) ov += Math.Max(0, Math.Min(b, sg.e) - Math.Max(a, sg.s));
        return ov;
    }

    /// <summary>Строка считается подпевкой, если подпевки заняли заметную часть её времени (не случайный «хвост»).</summary>
    public static bool LineIsBack(IEnumerable<(double s, double e)> segs, double a, double b)
    {
        double ov = Overlap(segs, a, b);
        return ov >= 0.15 && ov >= Math.Min(0.45, 0.4 * (b - a));
    }

    /// <summary>Сливает перекрывающиеся отрезки.</summary>
    public static List<(double s, double e)> MergeSegs(IEnumerable<(double s, double e)> segs)
    {
        var l = segs.OrderBy(x => x.s).ToList();
        var merged = new List<(double s, double e)>();
        foreach (var sg in l)
        {
            if (merged.Count > 0 && sg.s <= merged[^1].e) merged[^1] = (merged[^1].s, Math.Max(merged[^1].e, sg.e));
            else merged.Add(sg);
        }
        return merged;
    }

    public static string FormatMarks(Dictionary<int, bool> d) => string.Join(";", d.Select(kv => kv.Key + ":" + (kv.Value ? "1" : "0")));

    /// <summary>Все подпевки: скобки в тексте + строки, найденные по дорожкам + ручные отметки (они главнее).</summary>
    public static List<(double s, double e)> AllBackSegments(List<LyricLine> lines, List<LineWords> words,
        Dictionary<int, bool> marks, bool[] auto, out bool[] state, bool useBrackets = true)
    {
        state = new bool[lines.Count];
        var segs = useBrackets ? BackSegments(lines, words) : new List<(double s, double e)>();
        for (int i = 0; i < lines.Count && i < words.Count; i++)
        {
            bool b = auto != null && i < auto.Length && auto[i];
            if (marks != null && marks.TryGetValue(i, out bool m)) b = m;
            state[i] = b;
            var w = words[i];
            if (b && w.VoiceStart >= 0 && !IsPause(lines[i].Text))
            {
                // интервал подпевки — только реальный отрезок самой строки: не дальше начала следующей строки и не длиннее 10 с
                double a0 = Math.Max(0, w.VoiceStart - 0.15);
                double e0 = w.VoiceEnd + 0.25;
                double lineEnd = i + 1 < lines.Count ? lines[i + 1].Time + 0.3 : a0 + 8;
                e0 = Math.Min(e0, Math.Max(lineEnd, a0 + 0.5));
                e0 = Math.Min(e0, a0 + 10);
                if (e0 > a0) segs.Add((a0, e0));
            }
        }
        segs.Sort((x, y) => x.s.CompareTo(y.s));
        var merged = new List<(double s, double e)>();
        foreach (var sg in segs)
        {
            if (merged.Count > 0 && sg.s <= merged[^1].e) merged[^1] = (merged[^1].s, Math.Max(merged[^1].e, sg.e));
            else merged.Add(sg);
        }
        return merged;
    }

    // ---------- слова внутри строки ----------

    static double Syllables(string w)
    {
        int n = 0;
        foreach (var c in w.ToLowerInvariant())
            if ("аеёиоуыэюяaeiouy".IndexOf(c) >= 0) n++;
        return Math.Max(1, n);
    }

    public static List<LineWords> Words(List<LyricLine> lines, Voice voice)
    {
        var all = new List<LineWords>(lines.Count);
        for (int li = 0; li < lines.Count; li++)
        {
            var text = lines[li].Text;
            var cs = new List<int>(); var ce = new List<int>();
            int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) break;
                int st = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                cs.Add(st); ce.Add(i);
            }
            int n = cs.Count;
            var w = new double[n];
            for (int k = 0; k < n; k++) w[k] = Syllables(text.Substring(cs[k], ce[k] - cs[k]));
            double W = w.Sum();

            double s = lines[li].Time;
            double e = li + 1 < lines.Count ? lines[li + 1].Time : Math.Min(voice.Duration, s + 8);
            e = Math.Min(e, s + 12);

            var voicedT = new List<double>();
            int f0 = Math.Max(0, (int)(s / FrameSec)), f1 = Math.Min(voice.Env.Length, (int)(e / FrameSec));
            for (int f = f0; f < f1; f++)
                if (voice.Env[f] > voice.Thr * 0.7f) voicedT.Add(f * FrameSec);

            var start = new double[n]; var end = new double[n];
            if (n > 0 && (voicedT.Count < 4 || IsPause(text)))
            {
                double dur = Math.Max(0.3, Math.Min(e - s, 0.28 * W + 0.4));
                double acc = 0;
                for (int k = 0; k < n; k++)
                {
                    start[k] = s + dur * acc / W;
                    acc += w[k];
                    end[k] = s + dur * acc / W;
                }
            }
            else if (n > 0)
            {
                int V = voicedT.Count;
                double acc = 0;
                for (int k = 0; k < n; k++)
                {
                    int a = Math.Min(V - 1, (int)(V * acc / W));
                    acc += w[k];
                    int b = Math.Min(V - 1, Math.Max(a, (int)Math.Ceiling(V * acc / W) - 1));
                    start[k] = voicedT[a];
                    end[k] = voicedT[b] + FrameSec;
                }
            }
            // «хвост» и «голова» строки: самые заметные паузы внутри голоса у краёв (там обычно подпевки в скобках)
            double tailStart = -1, headEnd = -1;
            if (voicedT.Count > 8)
            {
                double bestT = 0.12;
                for (int k = voicedT.Count - 1; k > 0 && voicedT[^1] - voicedT[k - 1] < 2.4; k--)
                {
                    double gap = voicedT[k] - voicedT[k - 1];
                    if (gap > bestT) { bestT = gap; tailStart = voicedT[k]; }
                }
                double bestH = 0.12;
                for (int k = 1; k < voicedT.Count && voicedT[k] - voicedT[0] < 2.4; k++)
                {
                    double gap = voicedT[k] - voicedT[k - 1];
                    if (gap > bestH) { bestH = gap; headEnd = voicedT[k - 1] + FrameSec; }
                }
            }
            all.Add(new LineWords
            {
                TailStart = tailStart, HeadEnd = headEnd,
                CharStart = cs.ToArray(), CharEnd = ce.ToArray(), Start = start, End = end,
                VoiceStart = voicedT.Count > 0 ? voicedT[0] : -1,
                VoiceEnd = voicedT.Count > 0 ? voicedT[^1] + FrameSec : -1
            });
        }
        return all;
    }
}
