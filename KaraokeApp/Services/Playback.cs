using KaraokeApp.Audio;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Общий плеер приложения: живёт отдельно от экрана плеера,
/// поэтому при выходе назад музыка продолжает играть в мини-плеере.
/// </summary>
public static class Playback
{
    public static StemPlayer Player { get; private set; }
    public static TrackItem Track { get; private set; }

    /// <summary>original / karaoke / vocal / custom</summary>
    public static string Mode { get; set; } = "karaoke";
    /// <summary>Громкость 0..100: основной голос, подпевки, музыка.</summary>
    public static readonly double[] Volumes = { 0, 40, 100 };

    /// <summary>Что-то изменилось: трек, пауза, конец трека.</summary>
    public static event Action Changed;

    /// <summary>Перемешивание (по умолчанию выключено).</summary>
    public static bool Shuffle { get; private set; }
    /// <summary>Повтор: 0 — выключен, 1 — весь плейлист, 2 — один трек.</summary>
    public static int Repeat { get; private set; }
    static List<string> shuffled = new();

    public static bool IsPlaying => Player?.IsPlaying ?? false;

    /// <summary>Участки подпевок (текст в скобках) для текущего трека.</summary>
    public static void SetBackSegments(string trackId, IReadOnlyList<(double s, double e)> segs)
    {
        if (Track?.Id == trackId) Player?.SetBackSegments(segs);
    }

    public static void Open(TrackItem t)
    {
        Stop(notify: false);
        var p = new StemPlayer(Library.LeadPath(t.Id), Library.BackPath(t.Id), Library.MusicPath(t.Id));
        Player = p;
        Track = t;
        p.Ended += () => { if (Player == p) OnEnded(); };
        ApplyVolumes();
        Player.Play();
        Changed?.Invoke();
    }

    // ----- очередь: скачанные треки в том же порядке, что и в библиотеке -----

    public static void ToggleShuffle()
    {
        Shuffle = !Shuffle;
        if (Shuffle) Reshuffle();
        Changed?.Invoke();
    }

    public static void CycleRepeat()
    {
        Repeat = (Repeat + 1) % 3;
        Changed?.Invoke();
    }

    static void Reshuffle()
    {
        var rnd = new Random();
        shuffled = new List<string>();
        if (Track != null) shuffled.Add(Track.Id);
        shuffled.AddRange(Library.Items.Where(t => t.Id != Track?.Id).OrderBy(_ => rnd.Next()).Select(t => t.Id));
    }

    /// <summary>Порядок воспроизведения: как в библиотеке или перемешанный.</summary>
    public static List<TrackItem> Order()
    {
        if (!Shuffle) return Library.Items.ToList();
        var ids = Library.Items.Select(t => t.Id).ToHashSet();
        shuffled.RemoveAll(i => !ids.Contains(i));
        foreach (var t in Library.Items) if (!shuffled.Contains(t.Id)) shuffled.Add(t.Id);
        return shuffled.Select(i => Library.Items.First(t => t.Id == i)).ToList();
    }

    static void OnEnded()
    {
        if (Repeat == 2 && Player != null)
        {
            Player.Seek(0);
            Player.Play();
            Changed?.Invoke();
            return;
        }
        if (!Next(auto: true)) Changed?.Invoke(); // плейлист кончился — просто пауза
    }

    /// <summary>Следующий трек. auto — сам закончился: после последнего стоп, если повтор плейлиста выключен.</summary>
    public static bool Next(bool auto)
    {
        var order = Order();
        if (order.Count == 0) return false;
        int idx = order.FindIndex(t => t.Id == Track?.Id);
        for (int tries = 0; tries < order.Count; tries++)
        {
            idx++;
            if (idx >= order.Count)
            {
                if (auto && Repeat == 0) return false;
                idx = 0;
            }
            try { Open(order[idx]); return true; }
            catch { }
        }
        return false;
    }

    /// <summary>Назад: если трек играет больше 3 секунд — с начала, иначе предыдущий.</summary>
    public static void Previous()
    {
        if (Player != null && Player.Position > 3) { Player.Seek(0); return; }
        var order = Order();
        if (order.Count == 0) return;
        int idx = order.FindIndex(t => t.Id == Track?.Id);
        for (int tries = 0; tries < order.Count; tries++)
        {
            idx = idx <= 0 ? order.Count - 1 : idx - 1;
            try { Open(order[idx]); return; }
            catch { }
        }
    }

    public static void Stop(bool notify = true)
    {
        Player?.Dispose();
        Player = null;
        Track = null;
        if (notify) Changed?.Invoke();
    }

    public static void Toggle()
    {
        if (Player == null) return;
        if (Player.IsPlaying) Player.Pause(); else Player.Play();
        Changed?.Invoke();
    }

    public static void Pause()
    {
        if (Player == null || !Player.IsPlaying) return;
        Player.Pause();
        Changed?.Invoke();
    }

    public static void SetVolumes(double lead, double back, double music)
    {
        Volumes[0] = lead; Volumes[1] = back; Volumes[2] = music;
        ApplyVolumes();
    }

    static void ApplyVolumes()
    {
        if (Player == null) return;
        Player.Volumes[0] = (float)(Volumes[0] / 100);
        Player.Volumes[1] = (float)(Volumes[1] / 100);
        Player.Volumes[2] = (float)(Volumes[2] / 100);
    }

    public static string ModeName => Mode switch
    {
        "original" => "Оригинал",
        "karaoke" => "Караоке",
        "vocal" => "Только голос",
        _ => "Свой микс"
    };
}
