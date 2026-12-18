using System.Runtime.InteropServices;
using AVFoundation;
using Foundation;

namespace KaraokeApp.Audio;

/// <summary>
/// Проигрывает три дорожки одновременно (основной вокал, бэк-вокал, музыка)
/// и смешивает их на лету с громкостью, которую задают ползунки. Версия для iOS (AVAudioEngine).
/// </summary>
public sealed class StemPlayer : IDisposable
{
    const int Rate = 44100;
    const int Block = 2048;   // кадров за один проход
    const int Ahead = 5;      // сколько блоков держим в очереди на воспроизведение

    readonly FileStream[] files = new FileStream[3];
    readonly AVAudioEngine engine = new();
    readonly AVAudioPlayerNode node = new();
    readonly AVAudioFormat format;
    readonly Thread thread;
    readonly object sync = new();

    readonly long totalFrames;
    long readFrame;
    long baseFrame;
    long pendingSeek = -1;
    int queued;
    int gen;
    volatile bool running = true;
    volatile bool playing;

    /// <summary>Громкость: [0] основной вокал, [1] бэк-вокал, [2] музыка. 0..1</summary>
    public readonly float[] Volumes = { 1f, 1f, 1f };

    public event Action Ended;

    volatile double[] backStart, backEnd;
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

    public double Duration => totalFrames / (double)Rate;
    public bool IsPlaying => playing;

    public double Position
    {
        get
        {
            long ps = Interlocked.Read(ref pendingSeek);
            if (ps >= 0) return ps / (double)Rate;
            long played = -1;
            try
            {
                var lt = node.LastRenderTime;
                if (lt != null)
                {
                    AVAudioTime pt = null;
                    foreach (var nm in new[] { "PlayerTimeFromNodeTime", "GetPlayerTimeFromNodeTime", "PlayerTimeForNodeTime", "GetPlayerTime", "PlayerTimeFor" })
                    {
                        var mi = typeof(AVAudioPlayerNode).GetMethod(nm, new[] { typeof(AVAudioTime) });
                        if (mi != null) { pt = mi.Invoke(node, new object[] { lt }) as AVAudioTime; break; }
                    }
                    if (pt != null && pt.SampleTime >= 0) played = pt.SampleTime;
                }
            }
            catch { }
            int ep = Volatile.Read(ref gen);
            // Если система на миг не дала время рендера или оно «откатилось» — отдаём последнюю известную позицию,
            // иначе отметка подпевок «прыгает» назад на несколько секунд.
            if (played < 0) return ep == lastEpoch ? lastPos : baseFrame / (double)Rate;
            double cur = Math.Min(baseFrame + played, totalFrames) / (double)Rate;
            if (ep == lastEpoch && cur < lastPos - 0.3 && playing) return lastPos;
            lastEpoch = ep; lastPos = cur;
            return cur;
        }
    }

    double lastPos;
    int lastEpoch = -1;

    static bool sessionReady;

    static void PrepareSession()
    {
        if (sessionReady) return;
        sessionReady = true;
        try
        {
            var s = AVAudioSession.SharedInstance();
            s.SetCategory(AVAudioSession.CategoryPlayback, out _);
            s.SetActive(true, out _);
        }
        catch { }
    }

    public StemPlayer(string leadPath, string backPath, string musicPath)
    {
        try
        {
        files[0] = new FileStream(leadPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        files[1] = new FileStream(backPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        files[2] = new FileStream(musicPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        totalFrames = files.Min(f => f.Length) / 4;

        PrepareSession();
        format = new AVAudioFormat(Rate, 2);
        engine.AttachNode(node);
        engine.Connect(node, engine.MainMixerNode, format);
        engine.Prepare();
        engine.StartAndReturnError(out _);

        thread = new Thread(Loop) { IsBackground = true, Name = "StemPlayer" };
        thread.Start();
        }
        catch
        {
            running = false;
            try { engine.Stop(); } catch { }
            foreach (var f in files) { try { f?.Dispose(); } catch { } }
            throw;
        }
    }

    /// <summary>Выбор устройства вывода на iOS делает система.</summary>
    public void ReapplyOutput() { }

    public int RoutedId => 0;

    public void Play()
    {
        if (readFrame >= totalFrames && Interlocked.Read(ref pendingSeek) < 0) Seek(0);
        PrepareSession();
        if (disposed) return;
        try
        {
            if (!engine.Running) engine.StartAndReturnError(out _);
            playing = true;
            node.Play();
        }
        catch { playing = false; }
    }

    public void Pause()
    {
        playing = false;
        try { node.Pause(); } catch { }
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
        var l = new float[Block];
        var r = new float[Block];

        while (running)
        {
            long ps = Interlocked.Read(ref pendingSeek);
            if (ps >= 0)
            {
                lock (sync)
                {
                    bool wasPlaying = playing;
                    try { node.Stop(); } catch { }
                    Interlocked.Increment(ref gen);
                    Interlocked.Exchange(ref queued, 0);
                    readFrame = ps;
                    baseFrame = ps;
                    foreach (var fs in files) fs.Position = ps * 4;
                    Interlocked.Exchange(ref pendingSeek, -1);
                    if (wasPlaying && running) { try { node.Play(); } catch { } }
                }
            }

            if (!playing) { Thread.Sleep(15); continue; }

            long remain = totalFrames - readFrame;
            if (remain <= 0)
            {
                // ждём, пока доиграет очередь
                if (Volatile.Read(ref queued) > 0) { Thread.Sleep(30); continue; }
                if (Interlocked.Read(ref pendingSeek) >= 0) continue;
                playing = false;
                try { node.Pause(); } catch { }
                MainThread.BeginInvokeOnMainThread(() => Ended?.Invoke());
                continue;
            }

            if (Volatile.Read(ref queued) >= Ahead) { Thread.Sleep(5); continue; }

            int frames = (int)Math.Min(Block, remain);
            int byteCount = frames * 4;
            for (int s = 0; s < 3; s++)
            {
                int got = 0;
                while (got < byteCount)
                {
                    int rd = files[s].Read(bytes[s], got, byteCount - got);
                    if (rd <= 0) break;
                    got += rd;
                }
                if (got < byteCount) Array.Clear(bytes[s], got, byteCount - got);
            }
            readFrame += frames;

            float v0 = Volumes[0], v1 = Volumes[1], v2 = Volumes[2];
            float tLead = v0, tBack = v1;
            // бэк-дорожка содержит остатки основного голоса, поэтому ВНЕ подпевок она идёт по ползунку основного голоса (в «Караоке» — тишина);
            // только внутри отмеченных подпевок играет громкостью подпевок. Раньше при наличии хоть одной подпевки дорожка играла на всём треке.
            if (backMuted || backStart != null) tBack = v0;
            if (backStart != null)
            {
                double t = (readFrame - frames / 2) / (double)Rate;
                if (InBack(t)) { tLead = v1; tBack = v1; }
            }
            var a = MemoryMarshal.Cast<byte, short>(bytes[0].AsSpan(0, byteCount));
            var b = MemoryMarshal.Cast<byte, short>(bytes[1].AsSpan(0, byteCount));
            var c = MemoryMarshal.Cast<byte, short>(bytes[2].AsSpan(0, byteCount));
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
            for (int f = 0; f < frames; f++) { l[f] = mix[f * 2] / 32768f; r[f] = mix[f * 2 + 1] / 32768f; }

            try
            {
                var buf = new AVAudioPcmBuffer(format, (uint)frames) { FrameLength = (uint)frames };
                var chans = buf.FloatChannelData;
                Marshal.Copy(l, 0, Marshal.ReadIntPtr(chans, 0), frames);
                Marshal.Copy(r, 0, Marshal.ReadIntPtr(chans, IntPtr.Size), frames);
                int g = Volatile.Read(ref gen);
                Interlocked.Increment(ref queued);
                node.ScheduleBuffer(buf, () =>
                {
                    if (g == Volatile.Read(ref gen)) Interlocked.Decrement(ref queued);
                    buf.Dispose();
                });
            }
            catch { Interlocked.Decrement(ref queued); }
        }
    }

    volatile bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        running = false;
        playing = false;
        try { node.Stop(); engine.Stop(); } catch { }
        try { thread?.Join(1000); } catch { }
        foreach (var f in files) { try { f?.Dispose(); } catch { } }
        try { node.Dispose(); engine.Dispose(); } catch { }
    }
}
