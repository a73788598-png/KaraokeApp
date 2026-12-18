using System.Runtime.InteropServices;
using Android.Media;

namespace KaraokeApp.Audio;

/// <summary>Декодирование любого аудиофайла (MP3, M4A, FLAC, WAV, OGG…) встроенным декодером Android в стерео 44100 Гц.</summary>
public static class AudioDecoder
{
    const int TargetRate = 44100;

    sealed class Grow
    {
        public float[] Data = new float[1 << 20];
        public int Count;

        const int MaxSamples = 60_000_000; // ~22 мин стерео-канала: защита от нехватки памяти на огромных/битых файлах

        public void Add(float v)
        {
            if (Count == Data.Length)
            {
                if (Count >= MaxSamples) throw new Exception("Файл слишком длинный для обработки.");
            }
            if (Count == Data.Length) Array.Resize(ref Data, Data.Length * 2);
            Data[Count++] = v;
        }
    }

    /// <summary>Название, исполнитель и встроенная обложка из тегов файла.</summary>
    public static (string title, string artist, byte[] cover) ReadTags(string path)
    {
        try
        {
            using var r = new MediaMetadataRetriever();
            r.SetDataSource(path);
            var title = r.ExtractMetadata(MetadataKey.Title);
            var artist = r.ExtractMetadata(MetadataKey.Artist);
            var cover = r.GetEmbeddedPicture();
            return (title, artist, cover);
        }
        catch
        {
            return (null, null, null);
        }
    }

    public static (float[] left, float[] right) DecodeTo44k(string path, Action<double> progress, CancellationToken ct)
    {
        var extractor = new MediaExtractor();
        MediaCodec codec = null;
        try
        {
            extractor.SetDataSource(path);
            int track = -1;
            MediaFormat format = null;
            for (int i = 0; i < extractor.TrackCount; i++)
            {
                var f = extractor.GetTrackFormat(i);
                var mime = f.GetString(MediaFormat.KeyMime);
                if (mime != null && mime.StartsWith("audio/"))
                {
                    track = i;
                    format = f;
                    break;
                }
            }
            if (track < 0) throw new Exception("В файле не найдено аудио.");

            extractor.SelectTrack(track);
            string mimeType = format.GetString(MediaFormat.KeyMime);
            int sampleRate = format.GetInteger(MediaFormat.KeySampleRate);
            int channels = format.GetInteger(MediaFormat.KeyChannelCount);
            long durationUs = format.ContainsKey(MediaFormat.KeyDuration) ? format.GetLong(MediaFormat.KeyDuration) : 0;
            int pcmEncoding = 2; // ENCODING_PCM_16BIT
            if (channels < 1 || sampleRate < 1) throw new Exception("Некорректные параметры аудио в файле.");

            codec = MediaCodec.CreateDecoderByType(mimeType);
            codec.Configure(format, null, null, MediaCodecConfigFlags.None);
            codec.Start();

            var info = new MediaCodec.BufferInfo();
            var left = new Grow();
            var right = new Grow();
            byte[] bytes = Array.Empty<byte>();
            bool inputDone = false, outputDone = false;

            while (!outputDone)
            {
                ct.ThrowIfCancellationRequested();

                if (!inputDone)
                {
                    int inIndex = codec.DequeueInputBuffer(10000);
                    if (inIndex >= 0)
                    {
                        var inBuf = codec.GetInputBuffer(inIndex);
                        int size = inBuf == null ? -1 : extractor.ReadSampleData(inBuf, 0);
                        if (size < 0)
                        {
                            codec.QueueInputBuffer(inIndex, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                            inputDone = true;
                        }
                        else
                        {
                            long t = extractor.SampleTime;
                            codec.QueueInputBuffer(inIndex, 0, size, t, MediaCodecBufferFlags.None);
                            extractor.Advance();
                            if (durationUs > 0) progress?.Invoke(Math.Min(1.0, t / (double)durationUs));
                        }
                    }
                }

                int outIndex = codec.DequeueOutputBuffer(info, 10000);
                if (outIndex >= 0)
                {
                    if (info.Size > 0)
                    {
                        var outBuf = codec.GetOutputBuffer(outIndex);
                        outBuf.Position(info.Offset);
                        outBuf.Limit(info.Offset + info.Size);
                        if (bytes.Length < info.Size) bytes = new byte[info.Size];
                        outBuf.Get(bytes, 0, info.Size);

                        if (pcmEncoding == 4) // float
                        {
                            var s = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, info.Size));
                            for (int i = 0; i + channels - 1 < s.Length; i += channels)
                            {
                                left.Add(s[i]);
                                right.Add(channels > 1 ? s[i + 1] : s[i]);
                            }
                        }
                        else
                        {
                            var s = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, info.Size));
                            const float k = 1f / 32768f;
                            for (int i = 0; i + channels - 1 < s.Length; i += channels)
                            {
                                left.Add(s[i] * k);
                                right.Add((channels > 1 ? s[i + 1] : s[i]) * k);
                            }
                        }
                    }
                    codec.ReleaseOutputBuffer(outIndex, false);
                    if ((info.Flags & MediaCodecBufferFlags.EndOfStream) != 0) outputDone = true;
                }
                else if (outIndex == -2) // INFO_OUTPUT_FORMAT_CHANGED
                {
                    var of = codec.OutputFormat;
                    sampleRate = of.GetInteger(MediaFormat.KeySampleRate);
                    channels = of.GetInteger(MediaFormat.KeyChannelCount);
                    if (channels < 1 || sampleRate < 1) throw new Exception("Некорректные параметры аудио в файле.");
                    if (of.ContainsKey("pcm-encoding")) pcmEncoding = of.GetInteger("pcm-encoding");
                }
            }

            var l = new float[left.Count];
            var r = new float[right.Count];
            Array.Copy(left.Data, l, l.Length);
            Array.Copy(right.Data, r, r.Length);
            left.Data = null;
            right.Data = null;

            if (sampleRate != TargetRate)
            {
                l = Resample(l, sampleRate);
                r = Resample(r, sampleRate);
            }
            return (l, r);
        }
        finally
        {
            try { codec?.Stop(); } catch { }
            codec?.Release();
            extractor.Release();
        }
    }

    static float[] Resample(float[] x, int from)
    {
        if (x.Length == 0 || from < 1) return new float[0];
        long outLen = (long)x.Length * TargetRate / from;
        var y = new float[outLen];
        double step = from / (double)TargetRate;
        for (long i = 0; i < outLen; i++)
        {
            double p = i * step;
            int a = (int)p;
            double frac = p - a;
            float v0 = x[Math.Min(a, x.Length - 1)];
            float v1 = x[Math.Min(a + 1, x.Length - 1)];
            y[i] = (float)(v0 + (v1 - v0) * frac);
        }
        return y;
    }
}
