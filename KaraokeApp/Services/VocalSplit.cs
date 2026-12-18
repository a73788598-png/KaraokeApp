using System.Runtime.InteropServices;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Деление уже выделенного нейросетью голоса на основной вокал и бэк-вокал.
/// Основной голос в миксе почти всегда по центру, подпевки и «йо», «эй» обычно разнесены по сторонам.
/// Маска «жадная»: всё, что хоть заметно похоже на центр, уходит в основной голос,
/// в бэк остаётся только явно боковое — чтобы при выключенном основном голосе он не просвечивал.
/// </summary>
public static class VocalSplit
{
    public const int Version = 4;

    /// <summary>
    /// Основной голос через караоке-нейросеть (UVR Karaoke 2). Вход — полный микс.
    /// Модель выдаёт «всё, кроме основного голоса» — основной голос = микс минус её выход.
    /// </summary>
    public static (float[] l, float[] r) LeadByKaraokeModel(float[] mixL, float[] mixR, Action<double> progress, CancellationToken ct)
    {
        var (oL, oR) = MdxSeparator.Run(ModelManager.PathOf(ModelManager.Kind.Karaoke), mixL, mixR, progress, ct, out bool isVocals);
        if (!isVocals)
        {
            for (int i = 0; i < oL.Length; i++)
            {
                oL[i] = mixL[i] - oL[i];
                oR[i] = mixR[i] - oR[i];
            }
        }
        return (oL, oR);
    }

    public static float[] SplitLead(float[] vL, float[] vR, Action<double> progress, CancellationToken ct)
        => CenterSplit.Extract(vL, vR, 0, 22050, 1, progress, ct, lo: 0.05, hi: 0.45);

    public static bool NeedsUpdate(TrackItem t) => t.Mode == "neural" && (t.SplitVersion < Version || (t.NeedsFull && Prefs.Quality == "high"));

    /// <summary>
    /// Пересчитывает основной голос и подпевки для старого трека караоке-нейросетью.
    /// Исходный микс восстанавливается из дорожек: основной + подпевки + музыка.
    /// </summary>
    public static void Update(TrackItem t, CancellationToken ct = default)
    {
        foreach (var k in new[] { ModelManager.Kind.Karaoke, ModelManager.Kind.Inst })
            if (!ModelManager.Ready(k))
                ModelManager.DownloadAsync(k, null, ct).GetAwaiter().GetResult();

        float[] mixL, mixR, musL, musR;
        {
            var (aL, aR) = Read(Library.LeadPath(t.Id));
            var (bL, bR) = Read(Library.BackPath(t.Id));
            (musL, musR) = Read(Library.MusicPath(t.Id));
            int n = Math.Min(aL.Length, Math.Min(bL.Length, musL.Length));
            mixL = new float[n]; mixR = new float[n];
            for (int i = 0; i < n; i++)
            {
                mixL[i] = aL[i] + bL[i] + musL[i];
                mixR[i] = aR[i] + bR[i] + musR[i];
            }
        }
        int len = mixL.Length;

        // чистая музыка от отдельной нейросети, усредняем со старой оценкой
        var (iL, iR) = MdxSeparator.Run(ModelManager.PathOf(ModelManager.Kind.Inst), mixL, mixR, null, ct, out _);
        for (int i = 0; i < len; i++)
        {
            iL[i] = 0.5f * (musL[i] + iL[i]);
            iR[i] = 0.5f * (musR[i] + iR[i]);
        }
        musL = musR = null;

        // основной голос — караоке-нейросеть, подпевки = весь голос (микс − музыка) − основной
        var (leadL, leadR) = LeadByKaraokeModel(mixL, mixR, null, ct);

        string leadTmp = Library.LeadPath(t.Id) + ".new", backTmp = Library.BackPath(t.Id) + ".new", musTmp = Library.MusicPath(t.Id) + ".new";
        try
        {
            Pcm.Write(leadTmp, len, i => (leadL[i], leadR[i]));
            Pcm.Write(backTmp, len, i => (mixL[i] - iL[i] - leadL[i], mixR[i] - iR[i] - leadR[i]));
            Pcm.Write(musTmp, len, i => (iL[i], iR[i]));
            File.Move(leadTmp, Library.LeadPath(t.Id), true);
            File.Move(backTmp, Library.BackPath(t.Id), true);
            File.Move(musTmp, Library.MusicPath(t.Id), true);
        }
        finally
        {
            foreach (var f in new[] { leadTmp, backTmp, musTmp }) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
        }

        t.SplitVersion = Version;
        t.NeedsFull = false;
        Library.Save();
    }

    static (float[] l, float[] r) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var s = MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, bytes.Length & ~3));
        int n = s.Length / 2;
        var l = new float[n];
        var r = new float[n];
        const float k = 1f / 32768f;
        for (int i = 0; i < n; i++)
        {
            l[i] = s[2 * i] * k;
            r[i] = s[2 * i + 1] * k;
        }
        return (l, r);
    }
}
