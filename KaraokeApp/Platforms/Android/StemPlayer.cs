using System.Runtime.InteropServices;
using Android.Media;
using AEncoding = Android.Media.Encoding;

namespace KaraokeApp.Audio;

/// <summary>
/// Проигрывает три дорожки одновременно (основной вокал, бэк-вокал, музыка)
/// и смешивает их на лету с громкостью, которую задают ползунки.
/// </summary>
public sealed class StemPlayer : IDisposable
{
    const int Rate = 44100;
    const int Block = 2048; // кадров за один проход

    readonly FileStream[] files = new FileStream[3];
    readonly AudioTrack track;
    readonly Thread thread;
    readonly object sync = new();

    readonly long totalFrames;
    long readFrame;   // следующий кадр для чтения
    long baseFrame;   // кадр, с которого начат текущий отсчёт playback head
    long pendingSeek = -1;
    volatile bool running = true;
    volatile bool playing;

    /// <summary>Громкость: [0] основной вокал, [1] бэк-вокал, [2] музыка. 0..1</summary>
    public readonly float[] Volumes = { 1f, 1f, 1f };

    public event Action Ended;

    /// <summary>
    /// Участки (секунды), где по тексту звучат подпевки — то, что в скобках.
    /// Если заданы: в этих местах весь голос идёт как подпевки, вне их — как основной голос.
    /// </summary>
    volatile double[] backStart, backEnd;

    /// <summary>Подпевок в треке нет: бэк-дорожка (там часть основного голоса) следует ползунку основного голоса.</summary>
    volatile bool backMuted;
    public void SetBackMuted(bool m) => backMuted = m;

    public void SetBackSegments(IReadOnlyList<(double s, double e)> segs)
    {
        if (segs == null || segs.Count == 0) { backStart = null; backEnd = null; return; }
        // страховка: отрезки отсортированы, склеены, без «перевёрнутых» (иначе поиск по ним ломается и «минус» уезжает на полтрека)
        var clean = segs.Where(x => x.e > x.s).OrderBy(x => x.s).ToList();
        var mg = new List<(double s, double e)>();
        foreach (var sg in clean)
        {
            if (mg.Count > 0 && sg.s <= mg[^1].e) mg[^1] = (mg[^1].s, Math.Max(mg[^1].e, sg.e));
            else mg.Add(sg);
        }
        if (mg.Count == 0) { backStart = null; backEnd = null; return; }
        var st = mg.Select(x => x.s).ToArray();
        var en = mg.Select(x => x.e).ToArray();
        backEnd = en;
        backStart = st;
    }

    bool InBack(double t)
    {
        var st = backStart; var en = backEnd;
        if (st == null || en == null || st.Length != en.Length) return false;
        int i = Array.BinarySearch(st, t);
        if (i < 0) i = ~i - 1;
        return i >= 0 && t <= en[i];
    }

    float gLead = 1, gBack = 1, gMusic = 1;
    readonly EqFilter eq = new();
    readonly AudioTimestamp ts = new();

    public double Duration => totalFrames / (double)Rate;
    public bool IsPlaying => playing;

    public double Position
    {
        get
        {
            long ps = Interlocked.Read(ref pendingSeek);
            if (ps >= 0) return ps / (double)Rate;
            long head;
            try { head = track.PlaybackHeadPosition & 0xFFFFFFFFL; } catch { head = 0; }
            double frames = head;
            if (playing)
            {
                // точная позиция по метке времени звукового тракта: без «ступенек» и с учётом задержки вывода
                try
                {
                    if (track.GetTimestamp(ts) && ts.FramePosition > 0)
                    {
                        double el = (Java.Lang.JavaSystem.NanoTime() - ts.NanoTime) / 1e9;
                        double est = ts.FramePosition + Math.Max(0, el) * Rate;
                        if (el < 0.5 && Math.Abs(est - head) < 0.3 * Rate) frames = est;
                    }
                }
                catch { }
            }
            long pos = Math.Min(baseFrame + (long)frames, totalFrames);
            return pos / (double)Rate;
        }
    }

    public StemPlayer(string leadPath, string backPath, string musicPath)
    {
        try
        {
        files[0] = new FileStream(leadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        files[1] = new FileStream(backPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        files[2] = new FileStream(musicPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        totalFrames = files.Min(f => f.Length) / 4;

        int minBuf = AudioTrack.GetMinBufferSize(Rate, ChannelOut.Stereo, AEncoding.Pcm16bit);
        track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Media)
                .SetContentType(AudioContentType.Music)
                .Build())
            .SetAudioFormat(new AudioFormat.Builder()
                .SetSampleRate(Rate)
                .SetEncoding(AEncoding.Pcm16bit)
                .SetChannelMask(ChannelOut.Stereo)
                .Build())
            .SetBufferSizeInBytes(Math.Max(minBuf, Block * 4 * 2))
            .SetTransferMode(AudioTrackMode.Stream)
            .Build();

        KaraokeApp.OutputRoute.Apply(track);
        thread = new Thread(Loop) { IsBackground = true, Name = "StemPlayer" };
        thread.Start();
        }
        catch
        {
            // не удалось создать плеер: не оставляем открытые файлы и AudioTrack
            running = false;
            try { track?.Release(); } catch { }
            foreach (var f in files) { try { f?.Dispose(); } catch { } }
            throw;
        }
    }

    /// <summary>Применить выбранное устройство вывода (наушники/динамик) к уже играющему треку.</summary>
    public void ReapplyOutput() => KaraokeApp.OutputRoute.Apply(track);

    /// <summary>Куда сейчас реально идёт звук (id устройства), 0 — неизвестно.</summary>
    public int RoutedId { get { try { return track.RoutedDevice?.Id ?? 0; } catch { return 0; } } }

    public void Play()
    {
        if (readFrame >= totalFrames && Interlocked.Read(ref pendingSeek) < 0) Seek(0);
        if (disposed) return;
        playing = true;
        try { track.Play(); } catch { playing = false; }
    }

    public void Pause()
    {
        playing = false;
        try { track.Pause(); } catch { }
    }

    public void Seek(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return;
        long f = (long)(Math.Clamp(seconds, 0, Duration) * Rate);
        Interlocked.Exchange(ref pendingSeek, f);
    }

    void Loop()
    {
        try { LoopCore(); }
        catch (Exception ex)
        {
            // исключение в аудио-потоке не должно ронять приложение (файл закрыт при Dispose, ошибка чтения)
            playing = false;
            if (!disposed) System.Diagnostics.Debug.WriteLine("StemPlayer loop: " + ex.Message);
        }
    }

    void LoopCore()
    {
        var bytes = new byte[3][] { new byte[Block * 4], new byte[Block * 4], new byte[Block * 4] };
        var mix = new short[Block * 2];

        while (running)
        {
            long ps = Interlocked.Read(ref pendingSeek);
            if (ps >= 0)
            {
                lock (sync)
                {
                    bool wasPlaying = playing;
                    try { track.Pause(); track.Flush(); } catch { }
                    readFrame = ps;
                    baseFrame = ps;
                    foreach (var fs in files) fs.Position = ps * 4;
                    Interlocked.Exchange(ref pendingSeek, -1);
                    if (wasPlaying && running) track.Play();
                }
            }

            if (!playing)
            {
                Thread.Sleep(15);
                continue;
            }

            long remain = totalFrames - readFrame;
            if (remain <= 0)
            {
                // ждём, пока доиграет буфер
                Thread.Sleep(300);
                if (Interlocked.Read(ref pendingSeek) >= 0) continue;
                playing = false;
                try { track.Pause(); } catch { }
                MainThread.BeginInvokeOnMainThread(() => Ended?.Invoke());
                continue;
            }

            int frames = (int)Math.Min(Block, remain);
            int byteCount = frames * 4;
            for (int s = 0; s < 3; s++)
            {
                int got = 0;
                while (got < byteCount)
                {
                    int r = files[s].Read(bytes[s], got, byteCount - got);
                    if (r <= 0) break;
                    got += r;
                }
                if (got < byteCount) Array.Clear(bytes[s], got, byteCount - got);
            }
            readFrame += frames;

            float v0 = Volumes[0], v1 = Volumes[1], v2 = Volumes[2];
            // целевые громкости дорожек для этого куска
            float tLead = v0, tBack = v1;
            // бэк-дорожка содержит остатки основного голоса: вне подпевок она идёт по ползунку основного голоса (в «Караоке» — тишина),
            // внутри отмеченных подпевок играет громкостью подпевок (раньше при наличии хоть одной подпевки играла на всём треке)
            if (backMuted || backStart != null) tBack = v0;
            if (backStart != null)
            {
                double t = (readFrame - frames / 2) / (double)Rate;
                if (InBack(t)) { tLead = v1; tBack = v1; }   // подпевка: весь голос — громкостью подпевок
            }
            var a = MemoryMarshal.Cast<byte, short>(bytes[0].AsSpan(0, byteCount));
            var b = MemoryMarshal.Cast<byte, short>(bytes[1].AsSpan(0, byteCount));
            var c = MemoryMarshal.Cast<byte, short>(bytes[2].AsSpan(0, byteCount));
            int samples = frames * 2;
            // плавный переход громкости внутри куска, без щелчков
            float dl = (tLead - gLead) / frames, db = (tBack - gBack) / frames, dm = (v2 - gMusic) / frames;
            for (int f = 0; f < frames; f++)
            {
                gLead += dl; gBack += db; gMusic += dm;
                for (int ch = 0; ch < 2; ch++)
                {
                    int i = f * 2 + ch;
                    float v = a[i] * gLead + b[i] * gBack + c[i] * gMusic;
                    if (v > 32767f) v = 32767f; else if (v < -32768f) v = -32768f;
                    mix[i] = (short)v;
                }
            }
            gLead = tLead; gBack = tBack; gMusic = v2;

            eq.Process(mix, frames);
            try { track.Write(mix, 0, samples); } catch { }
        }
    }

    volatile bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        running = false;
        playing = false;
        try { track.Pause(); track.Flush(); track.Stop(); } catch { }
        try { thread?.Join(1000); } catch { }
        try { track.Release(); } catch { }
        foreach (var f in files) { try { f?.Dispose(); } catch { } }
    }
}
