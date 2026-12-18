using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KaraokeApp.Services;

/// <summary>
/// Комплексное БПФ. Степень двойки — radix-2; длина вида M·2^k с небольшим M (например 7680 = 15·512) —
/// двухступенчатый Кули–Тьюки; остальное — Блюстейн. Экземпляр НЕ потокобезопасен (внутренние буферы).
/// </summary>
public sealed class Fft
{
    readonly int n;
    readonly int kind; // 0 = radix-2, 1 = M×P, 2 = Блюстейн
    // radix-2
    readonly int[] rev;
    readonly double[] cosT, sinT;
    // M×P
    readonly int m, p;
    readonly Fft inner;
    readonly double[] dftRe, dftIm, twRe, twIm, yRe, yIm, colRe, colIm;
    // Блюстейн
    readonly double[] wRe, wIm, bRe, bIm, aRe, aIm;

    public int Length => n;

    public Fft(int n)
    {
        this.n = n;
        if ((n & (n - 1)) == 0)
        {
            kind = 0;
            rev = new int[n];
            int bits = 0;
            while ((1 << bits) < n) bits++;
            for (int i = 0; i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
                rev[i] = r;
            }
            cosT = new double[Math.Max(1, n / 2)];
            sinT = new double[Math.Max(1, n / 2)];
            for (int i = 0; i < n / 2; i++)
            {
                cosT[i] = Math.Cos(2 * Math.PI * i / n);
                sinT[i] = -Math.Sin(2 * Math.PI * i / n);
            }
            return;
        }

        int pw = 1;
        while (n % (pw * 2) == 0) pw *= 2;
        if (n / pw <= 64 && pw >= 16)
        {
            kind = 1;
            m = n / pw;
            p = pw;
            inner = new Fft(p);
            dftRe = new double[m * m]; dftIm = new double[m * m];
            for (int k = 0; k < m; k++)
                for (int j = 0; j < m; j++)
                {
                    double a = -2 * Math.PI * ((long)j * k % m) / m;
                    dftRe[k * m + j] = Math.Cos(a);
                    dftIm[k * m + j] = Math.Sin(a);
                }
            twRe = new double[m * p]; twIm = new double[m * p];
            for (int k1 = 0; k1 < m; k1++)
                for (int n2 = 0; n2 < p; n2++)
                {
                    double a = -2 * Math.PI * ((long)n2 * k1 % n) / n;
                    twRe[k1 * p + n2] = Math.Cos(a);
                    twIm[k1 * p + n2] = Math.Sin(a);
                }
            yRe = new double[m * p]; yIm = new double[m * p];
            colRe = new double[p]; colIm = new double[p];
            return;
        }

        kind = 2;
        int size = 1;
        while (size < 2 * n - 1) size <<= 1;
        inner = new Fft(size);
        wRe = new double[n]; wIm = new double[n];
        for (int k = 0; k < n; k++)
        {
            long kk = (long)k * k % (2L * n);
            double ang = Math.PI * kk / n;
            wRe[k] = Math.Cos(ang);
            wIm[k] = -Math.Sin(ang);
        }
        bRe = new double[size]; bIm = new double[size];
        bRe[0] = wRe[0]; bIm[0] = -wIm[0];
        for (int k = 1; k < n; k++)
        {
            bRe[k] = bRe[size - k] = wRe[k];
            bIm[k] = bIm[size - k] = -wIm[k];
        }
        inner.Forward(bRe, bIm);
        aRe = new double[size]; aIm = new double[size];
    }

    /// <summary>Прямое БПФ на месте.</summary>
    public void Forward(double[] re, double[] im)
    {
        if (kind == 0) { Radix2(re, im); return; }
        if (kind == 1) { MixedRadix(re, im); return; }

        int size = aRe.Length;
        for (int k = 0; k < n; k++)
        {
            aRe[k] = re[k] * wRe[k] - im[k] * wIm[k];
            aIm[k] = re[k] * wIm[k] + im[k] * wRe[k];
        }
        Array.Clear(aRe, n, size - n);
        Array.Clear(aIm, n, size - n);
        inner.Forward(aRe, aIm);
        for (int k = 0; k < size; k++)
        {
            double r = aRe[k] * bRe[k] - aIm[k] * bIm[k];
            double i = aRe[k] * bIm[k] + aIm[k] * bRe[k];
            aRe[k] = r; aIm[k] = i;
        }
        inner.Inverse(aRe, aIm);
        for (int k = 0; k < n; k++)
        {
            re[k] = aRe[k] * wRe[k] - aIm[k] * wIm[k];
            im[k] = aRe[k] * wIm[k] + aIm[k] * wRe[k];
        }
    }

    void MixedRadix(double[] re, double[] im)
    {
        // 1) для каждого n2: M-точечное ДПФ по n1 из x[P*n1 + n2], сразу с поворотным множителем
        for (int n2 = 0; n2 < p; n2++)
        {
            for (int k1 = 0; k1 < m; k1++)
            {
                double sr = 0, si = 0;
                int row = k1 * m;
                for (int n1 = 0; n1 < m; n1++)
                {
                    double xr = re[p * n1 + n2], xi = im[p * n1 + n2];
                    double cr = dftRe[row + n1], ci = dftIm[row + n1];
                    sr += xr * cr - xi * ci;
                    si += xr * ci + xi * cr;
                }
                int t = k1 * p + n2;
                yRe[t] = sr * twRe[t] - si * twIm[t];
                yIm[t] = sr * twIm[t] + si * twRe[t];
            }
        }
        // 2) для каждого k1: P-точечное БПФ, результат в X[k1 + M*k2]
        for (int k1 = 0; k1 < m; k1++)
        {
            Array.Copy(yRe, k1 * p, colRe, 0, p);
            Array.Copy(yIm, k1 * p, colIm, 0, p);
            inner.Forward(colRe, colIm);
            for (int k2 = 0; k2 < p; k2++)
            {
                re[k1 + m * k2] = colRe[k2];
                im[k1 + m * k2] = colIm[k2];
            }
        }
    }

    /// <summary>Обратное БПФ на месте (с делением на n).</summary>
    public void Inverse(double[] re, double[] im)
    {
        for (int i = 0; i < n; i++) im[i] = -im[i];
        Forward(re, im);
        double s = 1.0 / n;
        for (int i = 0; i < n; i++) { re[i] *= s; im[i] = -im[i] * s; }
    }

    void Radix2(double[] re, double[] im)
    {
        for (int i = 0; i < n; i++)
        {
            int j = rev[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1, step = n / len;
            for (int i = 0; i < n; i += len)
            {
                for (int j = 0; j < half; j++)
                {
                    double c = cosT[j * step], s = sinT[j * step];
                    int a = i + j, b = a + half;
                    double tr = re[b] * c - im[b] * s;
                    double ti = re[b] * s + im[b] * c;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                }
            }
        }
    }

    public static double[] Hann(int n)
    {
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
        return w;
    }
}

/// <summary>Запись дорожек в файлы 16 бит, стерео, 44100 Гц.</summary>
public static class Pcm
{
    public const int SampleRate = 44100;

    public static void Write(string path, int frames, Func<int, (float l, float r)> sample)
    {
        bool ok = false;
        try
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var buf = new byte[4096 * 4];
                int pos = 0;
                for (int i = 0; i < frames; i++)
                {
                    var (l, r) = sample(i);
                    short sl = ToShort(l), sr = ToShort(r);
                    buf[pos++] = (byte)sl; buf[pos++] = (byte)(sl >> 8);
                    buf[pos++] = (byte)sr; buf[pos++] = (byte)(sr >> 8);
                    if (pos == buf.Length) { fs.Write(buf, 0, pos); pos = 0; }
                }
                if (pos > 0) fs.Write(buf, 0, pos);
            }
            ok = true;
        }
        finally
        {
            // недописанный файл (нет места, отмена) не должен остаться как «готовая» дорожка
            if (!ok) { try { File.Delete(path); } catch { } }
        }
    }

    static short ToShort(float v)
    {
        if (float.IsNaN(v)) return 0;
        if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
        return (short)(v * 32767f);
    }
}

/// <summary>
/// Выделение центра стереопанорамы. Основной вокал обычно стоит ровно по центру,
/// а бэк-вокал и многие инструменты разнесены по сторонам.
/// Возвращает моно-сигнал «центра», остальное = исходный сигнал минус центр.
/// </summary>
public static class CenterSplit
{
    /// <param name="lo">Если задано (≥0): «жадная» маска — всё, что похоже на центр сильнее lo..hi, уходит в центр.</param>
    public static float[] Extract(float[] left, float[] right, double minHz, double maxHz, double sharpness,
        Action<double> progress, CancellationToken ct, double lo = -1, double hi = -1)
    {
        const int N = 4096, Hop = 1024;
        int len = Math.Min(left.Length, right.Length);
        var center = new float[len];
        var win = Fft.Hann(N);
        var fft = new Fft(N);
        var lr = new double[N]; var li = new double[N];
        var rr = new double[N]; var ri = new double[N];
        int kMin = Math.Max(1, (int)(minHz * N / Pcm.SampleRate));
        int kMax = Math.Min(N / 2, (int)(maxHz * N / Pcm.SampleRate));
        const double norm = 1.0 / 1.5; // сумма квадратов окна Ханна при перекрытии 75%
        int frames = (len + N) / Hop + 1;

        for (int f = 0; f < frames; f++)
        {
            if ((f & 31) == 0)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(f / (double)frames);
            }
            int start = f * Hop - N;
            for (int i = 0; i < N; i++)
            {
                int idx = start + i;
                double l = 0, r = 0;
                if (idx >= 0 && idx < len) { l = left[idx]; r = right[idx]; }
                lr[i] = l * win[i]; li[i] = 0;
                rr[i] = r * win[i]; ri[i] = 0;
            }
            fft.Forward(lr, li);
            fft.Forward(rr, ri);

            // центр в lr/li, всё остальное обнуляем
            for (int k = 0; k <= N / 2; k++)
            {
                double cRe = 0, cIm = 0;
                if (k >= kMin && k <= kMax)
                {
                    double aL = lr[k] * lr[k] + li[k] * li[k];
                    double aR = rr[k] * rr[k] + ri[k] * ri[k];
                    double cross = lr[k] * rr[k] + li[k] * ri[k];
                    double sim = 2 * cross / (aL + aR + 1e-12);
                    if (sim > 0)
                    {
                        double mask = lo >= 0
                            ? Math.Clamp((sim - lo) / (hi - lo), 0, 1)
                            : Math.Pow(sim, sharpness);
                        cRe = mask * 0.5 * (lr[k] + rr[k]);
                        cIm = mask * 0.5 * (li[k] + ri[k]);
                    }
                }
                lr[k] = cRe; li[k] = cIm;
                if (k > 0 && k < N / 2) { lr[N - k] = cRe; li[N - k] = -cIm; }
            }
            fft.Inverse(lr, li);
            for (int i = 0; i < N; i++)
            {
                int idx = start + i;
                if (idx >= 0 && idx < len) center[idx] += (float)(lr[i] * win[i] * norm);
            }
        }
        progress?.Invoke(1);
        return center;
    }
}

/// <summary>
/// Разделение нейросетью MDX-Net (модели UVR, формат ONNX).
/// Вход: стерео 44100 Гц. Выход: дорожка вокала.
/// Оба канала считаются одним комплексным БПФ, кадры — параллельно на всех ядрах.
/// </summary>
public static class MdxSeparator
{
    const int Hop = 1024;

    sealed class Work
    {
        public Fft Fft;
        public double[] Re, Im;
    }

    /// <summary>Параметры известных моделей UVR (по контрольной сумме хвоста файла, как в самом UVR).</summary>
    sealed record Params(int NFft, double Compensate, bool OutputIsVocals);

    static readonly Dictionary<string, Params> Known = new()
    {
        // Kim Vocal 2: выход — весь вокал
        ["970b3f9492014d18fefeedfe4773cb42"] = new(7680, 1.009, true),
        // UVR-MDX-NET Karaoke: выход — основной вокал
        ["2f5501189a2f6db6349916fabe8c90de"] = new(6144, 1.035, true),
        // UVR-MDX-NET Karaoke 2: выход — музыка вместе с подпевками (без основного голоса)
        ["1d64a6d2c30f709b8c9b4ce1366d96ee"] = new(5120, 1.065, false),
        // UVR-MDX-NET Inst HQ 3: выход — чистая музыка (всё, кроме голоса)
        ["55657dd70583b0fedfba5f67df11d711"] = new(6144, 1.022, false),
    };

    static string TailHash(string path)
    {
        using var fs = File.OpenRead(path);
        const long tail = 10000 * 1024;
        if (fs.Length > tail) fs.Seek(-tail, SeekOrigin.End);
        using var md5 = System.Security.Cryptography.MD5.Create();
        return Convert.ToHexString(md5.ComputeHash(fs)).ToLowerInvariant();
    }

    /// <summary>Старое имя: нейросеть выделения всего вокала.</summary>
    public static (float[] l, float[] r) ExtractVocals(string modelPath, float[] left, float[] right,
        Action<double> progress, CancellationToken ct)
        => Run(modelPath, left, right, progress, ct, out _);

    /// <summary>
    /// Прогоняет звук через модель MDX-Net. outputIsVocals — что модель выдаёт:
    /// true — голос (основной или весь), false — всё, кроме основного голоса.
    /// </summary>
    public static (float[] l, float[] r) Run(string modelPath, float[] left, float[] right,
        Action<double> progress, CancellationToken ct, out bool outputIsVocals)
    {
        EtaSeconds = -1;
        if (left == null || right == null || right.Length < left.Length) throw new ArgumentException("Каналы звука разной длины.");
        using var opts = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Cores,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
        };
        using var session = new InferenceSession(modelPath, opts);
        string inName = session.InputMetadata.Keys.First();
        var dims = session.InputMetadata[inName].Dimensions;
        int dimF = dims.Length > 2 && dims[2] > 0 ? dims[2] : 3072;
        int dimT = dims.Length > 3 && dims[3] > 0 ? dims[3] : 256;
        int nFft = dimF switch { 3072 => 7680, 2048 => 6144, 2560 => 5120, _ => (int)(dimF * 2.5) };
        // модель из сети — не доверяем размерам (иначе огромные массивы / деление на ноль / выход за границы)
        if (dimF < 16 || dimF > 8192 || dimT < 8 || dimT > 2048)
            throw new InvalidDataException("Нейросеть имеет неожиданную форму входа.");
        double compensate = 1.0;
        outputIsVocals = true;
        try
        {
            if (Known.TryGetValue(TailHash(modelPath), out var prm))
            {
                nFft = prm.NFft;
                compensate = prm.Compensate;
                outputIsVocals = prm.OutputIsVocals;
            }
        }
        catch { }
        if (modelPath.Contains("KARA_2", StringComparison.OrdinalIgnoreCase) || modelPath.Contains("Inst_HQ", StringComparison.OrdinalIgnoreCase)) outputIsVocals = false;

        int nBins = nFft / 2 + 1;
        int trim = nFft / 2;
        int chunk = Hop * (dimT - 1);
        int gen = chunk - 2 * trim;
        if (nFft < 64 || nFft > 65536 || dimF > nFft / 2 + 1 || gen <= 0)
            throw new InvalidDataException("Нейросеть не подходит (размеры окна).");
        int n = left.Length;
        int pad = gen - n % gen;
        int total = n + pad;

        var outL = new float[n];
        var outR = new float[n];
        var win = Fft.Hann(nFft);
        var input = new float[4 * dimF * dimT];
        var frameL = new float[dimT][];
        var frameR = new float[dimT][];
        for (int t = 0; t < dimT; t++) { frameL[t] = new float[nFft]; frameR[t] = new float[nFft]; }
        var waveL = new double[chunk];
        var waveR = new double[chunk];
        var env = new double[chunk];
        int plane = dimF * dimT;

        using var work = new ThreadLocal<Work>(() => new Work
        {
            Fft = new Fft(nFft),
            Re = new double[nFft],
            Im = new double[nFft]
        });
        var par = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Cores };

        for (int t = 0; t < dimT; t++)
        {
            int st = t * Hop - nFft / 2;
            for (int i = 0; i < nFft; i++)
            {
                int idx = st + i;
                if (idx >= 0 && idx < chunk) env[idx] += win[i] * win[i];
            }
        }

        int chunks = total / gen;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int c = 0; c < chunks; c++)
        {
            ct.ThrowIfCancellationRequested();
            if (c > 0 && ct.WaitHandle.WaitOne(CoolMs)) ct.ThrowIfCancellationRequested();
            long offset = (long)c * gen;

            // STFT: левый канал — в действительную часть, правый — в мнимую
            Parallel.For(0, dimT, par, t =>
            {
                var w = work.Value;
                var re = w.Re; var im = w.Im;
                int st = t * Hop - nFft / 2;
                for (int i = 0; i < nFft; i++)
                {
                    int idx = st + i;
                    if (idx < 0) idx = -idx;
                    else if (idx >= chunk) idx = 2 * (chunk - 1) - idx;
                    long src = offset + idx - trim;
                    double l = 0, r = 0;
                    if (src >= 0 && src < n) { l = left[src]; r = right[src]; }
                    re[i] = l * win[i];
                    im[i] = r * win[i];
                }
                w.Fft.Forward(re, im);
                for (int f = 0; f < dimF; f++)
                {
                    int g = f == 0 ? 0 : nFft - f;
                    double a = re[f], b = im[f], cc = re[g], d = -im[g];
                    int o = f * dimT + t;
                    input[o] = (float)((a + cc) * 0.5);              // L re
                    input[plane + o] = (float)((b + d) * 0.5);       // L im
                    input[2 * plane + o] = (float)((b - d) * 0.5);   // R re
                    input[3 * plane + o] = (float)(-(a - cc) * 0.5); // R im
                }
            });

            float[] output;
            var tensor = new DenseTensor<float>(input, new[] { 1, 4, dimF, dimT });
            using (var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inName, tensor) }))
            {
                output = results.First().AsEnumerable<float>().ToArray();
            }
            if (output.Length < 4 * plane) throw new InvalidDataException("Нейросеть вернула неожиданный размер данных.");

            // обратное STFT обоих каналов одним БПФ: S = XL + i·XR
            Parallel.For(0, dimT, par, t =>
            {
                var w = work.Value;
                var re = w.Re; var im = w.Im;
                Array.Clear(re); Array.Clear(im);
                int lim = Math.Min(dimF, nBins);
                for (int f = 0; f < lim; f++)
                {
                    int o = f * dimT + t;
                    double lr = output[o], li = output[plane + o];
                    double rr = output[2 * plane + o], ri = output[3 * plane + o];
                    re[f] = lr - ri;
                    im[f] = li + rr;
                    if (f > 0 && f < nFft / 2)
                    {
                        re[nFft - f] = lr + ri;
                        im[nFft - f] = -li + rr;
                    }
                }
                w.Fft.Inverse(re, im);
                var fl = frameL[t]; var fr = frameR[t];
                for (int i = 0; i < nFft; i++)
                {
                    fl[i] = (float)(re[i] * win[i]);
                    fr[i] = (float)(im[i] * win[i]);
                }
            });

            Array.Clear(waveL); Array.Clear(waveR);
            for (int t = 0; t < dimT; t++)
            {
                int st = t * Hop - nFft / 2;
                var fl = frameL[t]; var fr = frameR[t];
                int i0 = Math.Max(0, -st), i1 = Math.Min(nFft, chunk - st);
                for (int i = i0; i < i1; i++)
                {
                    waveL[st + i] += fl[i];
                    waveR[st + i] += fr[i];
                }
            }

            for (int i = trim; i < chunk - trim; i++)
            {
                long dst = offset + (i - trim);
                if (dst >= n) break;
                double e = env[i] > 1e-11 ? env[i] : 1;
                outL[dst] = (float)(waveL[i] / e * compensate);
                outR[dst] = (float)(waveR[i] / e * compensate);
            }

            double done = (c + 1) / (double)chunks;
            progress?.Invoke(done);
            EtaSeconds = sw.Elapsed.TotalSeconds / (c + 1) * (chunks - c - 1);
        }
        progress?.Invoke(1);
        EtaSeconds = 0;
        return (outL, outR);
    }

    /// <summary>Сколько секунд осталось нейросети (по фактической скорости уже обработанных кусков).</summary>
    public static double EtaSeconds { get; private set; } = -1;

    /// <summary>Фоновая работа (пересборка старых треков): занимаем только половину ядер, чтобы не тормозил интерфейс.</summary>
    [ThreadStatic] public static bool Background;
    /// <summary>Не грузим все ядра на 100 %: на iPhone это сильно греет (падает яркость и частота). Берём ~60 % ядер, в фоне — треть.</summary>
    static int Cores
    {
        get
        {
            int n = Background ? Math.Max(1, Environment.ProcessorCount / 3)
                : Math.Max(1, (int)Math.Round(Environment.ProcessorCount * 0.6));
            return ThermalLevel() >= 2 ? Math.Max(1, n / 2) : n;
        }
    }
    /// <summary>0 — холодно, 1 — тепло, 2 — горячо, 3 — очень горячо (iOS: ProcessInfo.ThermalState). Когда горячо — работаем медленнее.</summary>
    static int ThermalLevel()
    {
#if IOS
        try
        {
            return Foundation.NSProcessInfo.ProcessInfo.ThermalState switch
            {
                Foundation.NSProcessInfoThermalState.Fair => 1,
                Foundation.NSProcessInfoThermalState.Serious => 2,
                Foundation.NSProcessInfoThermalState.Critical => 3,
                _ => 0
            };
        }
        catch { }
#endif
        return 0;
    }
    static int CoolMs
    {
        get
        {
            int b = Background ? 120 : 60;
            return ThermalLevel() switch { 1 => b * 2, 2 => b * 6, 3 => b * 15, _ => b };
        }
    }
}
