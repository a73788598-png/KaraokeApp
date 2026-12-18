using System.Runtime.InteropServices;
using AudioToolbox;
using AVFoundation;
using Foundation;

namespace KaraokeApp.Audio;

/// <summary>Декодирование любого аудиофайла (MP3, M4A, FLAC, WAV…) средствами iOS в стерео 44100 Гц.</summary>
public static class AudioDecoder
{
    const int TargetRate = 44100;

    /// <summary>Название, исполнитель и встроенная обложка из тегов файла.</summary>
    public static (string title, string artist, byte[] cover) ReadTags(string path)
    {
        try
        {
            using var asset = AVAsset.FromUrl(NSUrl.FromFilename(path));
            string title = null, artist = null;
            byte[] cover = null;
            foreach (var m in asset.CommonMetadata)
            {
                var key = m.CommonKey?.ToString();
                if (key == "title") title = m.StringValue;
                else if (key == "artist") artist = m.StringValue;
                else if (key == "artwork") cover = m.DataValue?.ToArray();
            }
            return (title, artist, cover);
        }
        catch { return (null, null, null); }
    }

    public static (float[] left, float[] right) DecodeTo44k(string path, Action<double> progress, CancellationToken ct)
    {
        using var asset = AVAsset.FromUrl(NSUrl.FromFilename(path));
        var tracks = asset.TracksWithMediaType(AVMediaTypes.Audio.GetConstant());
        if (tracks == null || tracks.Length == 0) throw new Exception("В файле нет звука");
        double total = asset.Duration.Seconds;
        if (double.IsNaN(total) || double.IsInfinity(total) || total < 1) total = 1;
        if (total > 3600) total = 3600;   // защита от битых заголовков с гигантской длительностью

        using var reader = new AVAssetReader(asset, out var err);
        if (reader == null) throw new Exception("Не удалось открыть файл: " + err?.LocalizedDescription);
        var settings = new AudioSettings
        {
            Format = AudioFormatType.LinearPCM,
            SampleRate = TargetRate,
            NumberChannels = 2,
            LinearPcmBitDepth = 32,
            LinearPcmFloat = true,
            LinearPcmBigEndian = false,
            LinearPcmNonInterleaved = false
        };
        using var output = new AVAssetReaderTrackOutput(tracks[0], settings.Dictionary);
        reader.AddOutput(output);
        if (!reader.StartReading()) throw new Exception("Не удалось декодировать: " + reader.Error?.LocalizedDescription);

        var left = new float[(int)(Math.Min(total, 900) * TargetRate) + TargetRate];   // дальше растёт по мере чтения
        var right = new float[left.Length];
        int n = 0;
        var tmp = new float[1 << 16];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var sb = output.CopyNextSampleBuffer();
            if (sb == null) break;
            using var bb = sb.GetDataBuffer();
            if (bb == null) continue;
            int bytes = (int)bb.DataLength;
            int floats = bytes / 4;
            if (tmp.Length < floats) tmp = new float[floats];
            IntPtr ptr = IntPtr.Zero; bb.GetDataPointer(0, out _, out _, ref ptr);
            if (ptr == IntPtr.Zero) continue;
            Marshal.Copy(ptr, tmp, 0, floats);
            int frames = floats / 2;
            if (n + frames > 60_000_000) throw new Exception("Файл слишком длинный для обработки.");
            if (n + frames > left.Length)
            {
                Array.Resize(ref left, (n + frames) * 2);
                Array.Resize(ref right, left.Length);
            }
            for (int i = 0; i < frames; i++) { left[n + i] = tmp[i * 2]; right[n + i] = tmp[i * 2 + 1]; }
            n += frames;
            progress?.Invoke(Math.Min(1.0, n / (double)TargetRate / total));
        }
        Array.Resize(ref left, n);
        Array.Resize(ref right, n);
        return (left, right);
    }
}
