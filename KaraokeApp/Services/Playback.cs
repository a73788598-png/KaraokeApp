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

    /// <summary>Плавный переход между треками, секунд (0 — выключен).</summary>
    public static int CrossfadeSeconds
    {
        get => Preferences.Get("crossfade", 4);
        set => Preferences.Set("crossfade", Math.Clamp(value, 0, 12));
    }

    /// <summary>Уходящий трек во время плавного перехода (новый уже главный: карточка и текст меняются сразу).</summary>
    static StemPlayer outgoing;
    static double fadeStart, fadeLen;
    static double gainMain = 1, gainOut = 0;
    static double NowSec => Environment.TickCount64 / 1000.0;
    static IDispatcherTimer fadeTimer;

    /// <summary>Пока открыт редактор подпевок: в конце трека не переходить на следующий (и не готовить плавный переход).</summary>
    public static bool HoldQueue { get; set; }

    public static bool IsPlaying => Player?.IsPlaying ?? false;

    /// <summary>Участки подпевок (текст в скобках) для текущего трека.</summary>
    public static void SetBackSegments(string trackId, IReadOnlyList<(double s, double e)> segs)
    {
        if (Track?.Id == trackId) Player?.SetBackSegments(segs);
    }

    public static void SetBackMuted(string trackId, bool muted)
    {
        if (Track?.Id == trackId) Player?.SetBackMuted(muted);
    }

    public static void Open(TrackItem t)
    {
        if (Stats.HardBanned || t == null) return;   // полный бан: ничего не играем
        Stop(notify: false);
        EnsureTimer();
        Attach(new StemPlayer(Library.LeadPath(t.Id), Library.BackPath(t.Id), Library.MusicPath(t.Id)), t);
    }

    /// <summary>То же, но тяжёлое создание плеера идёт не в потоке интерфейса — экран не подвисает.</summary>
    public static async Task OpenAsync(TrackItem t)
    {
        if (Stats.HardBanned) return;
        Stop(notify: false);
        EnsureTimer();
        var p = await Task.Run(() => new StemPlayer(Library.LeadPath(t.Id), Library.BackPath(t.Id), Library.MusicPath(t.Id)));
        Attach(p, t);
    }

    /// <summary>Тап по треку в списке: музыка сразу играет в мини-плеере, карточка плеера не открывается.</summary>
    public static async Task StartQuietAsync(TrackItem t, Page host)
    {
        try
        {
            if (Stats.HardBanned) return;
            AppState.Current = t;
            if (Track?.Id == t.Id && Player != null) { if (!Player.IsPlaying) Toggle(); return; }
            await OpenAsync(t);
        }
        catch (Exception ex)
        {
            if (host != null) await host.DisplayAlert("Не удалось открыть трек", ex.Message, "OK");
        }
    }

    // ---- Как в Spotify: после перезапуска приложения возвращаем последний трек на паузе, с той же секунды ----
    public static void SaveState()
    {
        try
        {
            var t = Track; var p = Player;
            if (t == null || p == null) return;
            Preferences.Set("last_track", t.Id);
            Preferences.Set("last_pos", p.Position);
#if IOS
            Foundation.NSUserDefaults.StandardUserDefaults.Synchronize();
#endif
        }
        catch { }
    }

    public static async Task RestoreLastAsync()
    {
        try
        {
            if (Stats.HardBanned) return;
            if (Track != null) return;
            string id = Preferences.Get("last_track", "");
            if (string.IsNullOrEmpty(id)) return;
            var t = Library.Items.FirstOrDefault(x => x.Id == id);
            if (t == null || !File.Exists(Library.LeadPath(t.Id)) || !File.Exists(Library.BackPath(t.Id)) || !File.Exists(Library.MusicPath(t.Id))) return;
            double pos = Preferences.Get("last_pos", 0.0);
            EnsureTimer();
            var p = await Task.Run(() => new StemPlayer(Library.LeadPath(t.Id), Library.BackPath(t.Id), Library.MusicPath(t.Id)));
            if (Track != null) { try { p.Dispose(); } catch { } return; }
            Player = p;
            Track = t;
            p.Ended += () => { if (Player == p) OnEnded(); };
            ApplyVolumes();
            if (pos > 1 && pos < p.Duration - 2) p.Seek(pos);
            RandomizeNext();
            Changed?.Invoke();
        }
        catch { }
    }

    static void Attach(StemPlayer p, TrackItem t)
    {
        if (Stats.HardBanned) { _ = Task.Run(() => { try { p.Dispose(); } catch { } }); return; }
        if (Player != null && Player != p) Stop(notify: false);   // параллельный OpenAsync: прежний плеер не должен остаться играть/утечь
        Player = p;
        Track = t;
        p.Ended += () => { if (Player == p) OnEnded(); };
        ApplyVolumes();
        Player.Play();
        RandomizeNext();
        SaveState();
        Changed?.Invoke();
    }

    /// <summary>Применить настройки громкости заново.</summary>
    public static void Reapply() => ApplyVolumes();

    /// <summary>«Стандартное» перемешивание: следующий трек выбирается случайно, повторы возможны.</summary>
    static void RandomizeNext()
    {
        if (!Shuffle || Prefs.SmartShuffle || Track == null) return;
        var order = Order();
        if (order.Count < 3) return;
        var rnd = new Random();
        var cand = order.Where(t => t.Id != Track.Id).ToList();
        var pick = cand[rnd.Next(cand.Count)];
        shuffled.Remove(pick.Id);
        int at = shuffled.IndexOf(Track.Id);
        shuffled.Insert(at + 1, pick.Id);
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

    /// <summary>Перетащить трек в очереди с позиции from на позицию to (индексы по Order()).</summary>
    public static void MoveInQueue(int from, int to)
    {
        var order = Order();
        if (from < 0 || to < 0 || from >= order.Count || to >= order.Count || from == to) return;
        if (Shuffle)
        {
            var id = shuffled[from]; shuffled.RemoveAt(from); shuffled.Insert(to, id);
        }
        else
        {
            var t = Library.Items[from]; Library.Items.RemoveAt(from); Library.Items.Insert(to, t);
            Library.Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Порядок воспроизведения: как в библиотеке или перемешанный.</summary>
    public static List<TrackItem> Order()
    {
        if (!Shuffle) return Library.Items.ToList();
        var ids = Library.Items.Select(t => t.Id).ToHashSet();
        shuffled.RemoveAll(i => !ids.Contains(i));
        foreach (var t in Library.Items) if (!shuffled.Contains(t.Id)) shuffled.Add(t.Id);
        return shuffled.Select(i => Library.Items.FirstOrDefault(t => t.Id == i)).Where(t => t != null).ToList();
    }

    static void OnEnded()
    {
        if (HoldQueue && Player != null)
        {
            Player.Seek(0);
            Player.Pause();
            Changed?.Invoke();
            return;
        }
        if (Repeat == 2 && Player != null)
        {
            Player.Seek(0);
            Player.Play();
            Changed?.Invoke();
            return;
        }
        if (!Prefs.Gapless)
        {
            // без «Без пауз» — две секунды тишины между треками
            var cur = Track;
            _ = Task.Run(async () =>
            {
                await Task.Delay(2000);
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (Track == cur && !(Player?.IsPlaying ?? false) && !Next(auto: true)) Changed?.Invoke();
                });
            });
            return;
        }
        if (!Next(auto: true)) Changed?.Invoke(); // плейлист кончился — просто пауза
    }

    /// <summary>Следующий трек. auto — сам закончился: после последнего стоп, если повтор плейлиста выключен.</summary>
    public static bool Next(bool auto)
    {
        if (Stats.HardBanned) return false;
        var order = Order();
        if (order.Count == 0) return false;
        int idx = order.FindIndex(t => t.Id == Track?.Id);
        for (int tries = 0; tries < order.Count; tries++)
        {
            idx++;
            if (idx >= order.Count)
            {
                if (auto && Repeat == 0)
                {
                    if (!Prefs.Nonstop || order.Count < 2) return false;
                    // нон-стоп: очередь кончилась — включаем случайный другой трек из библиотеки
                    var rnd = new Random();
                    var cand = order.Where(t => t.Id != Track?.Id).ToList();
                    try { Open(cand[rnd.Next(cand.Count)]); return true; } catch { return false; }
                }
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
        if (Stats.HardBanned) return;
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
        CancelFade();
        var old = Player;
        Player = null;
        Track = null;
        if (old != null) _ = Task.Run(() => { try { old.Dispose(); } catch { } });
        if (notify) Changed?.Invoke();
    }

    public static void Toggle()
    {
        if (Player == null || Stats.HardBanned) return;
        if (Player.IsPlaying) { Player.Pause(); outgoing?.Pause(); } else { Player.Play(); outgoing?.Play(); }
        SaveState();
        Changed?.Invoke();
    }

    public static void Pause()
    {
        if (Player == null || !Player.IsPlaying) return;
        Player.Pause();
        outgoing?.Pause();
        SaveState();
        Changed?.Invoke();
    }

    public static void SetVolumes(double lead, double back, double music)
    {
        Volumes[0] = lead; Volumes[1] = back; Volumes[2] = music;
        ApplyVolumes();
    }

    static void ApplyVolumes()
    {
        Apply(Player, gainMain);
        Apply(outgoing, gainOut);
    }

    static void Apply(StemPlayer p, double gain)
    {
        if (p == null) return;
        p.Volumes[0] = (float)(Volumes[0] / 100 * gain * Prefs.MasterGain);
        p.Volumes[1] = (float)(Volumes[1] / 100 * gain * Prefs.MasterGain);
        p.Volumes[2] = (float)(Volumes[2] / 100 * gain * Prefs.MasterGain);
    }

    // ----- плавный переход: следующий трек вплывает, пока текущий затихает -----

    static void EnsureTimer()
    {
        if (fadeTimer != null) return;
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        fadeTimer = d.CreateTimer();
        fadeTimer.Interval = TimeSpan.FromMilliseconds(100);
        fadeTimer.Tick += (_, _) => FadeTick();
        fadeTimer.Start();
    }

    static TrackItem PeekNext()
    {
        var order = Order();
        if (order.Count == 0) return null;
        int idx = order.FindIndex(t => t.Id == Track?.Id);
        idx++;
        if (idx >= order.Count)
        {
            if (Repeat != 1) return null;
            idx = 0;
        }
        var next = order[idx];
        return next.Id == Track?.Id && order.Count == 1 ? null : next;
    }

    static void CancelFade()
    {
        var o = outgoing;
        outgoing = null;
        if (o != null) _ = Task.Run(() => { try { o.Dispose(); } catch { } });
        gainMain = 1; gainOut = 0;
        ApplyVolumes();
    }

    static long lastSaveTick;
    static void FadeTick()
    {
        var p = Player;
        if (p == null) return;
        if (Stats.HardBanned) { try { Stop(notify: true); } catch { } return; }   // бан пришёл во время игры
        Stats.ListenTick(Track, p.IsPlaying, p);
        // позицию пишем раз в ~2 с, чтобы после убийства приложения (смахнули, вылет, переустановка) продолжить с той же секунды
        if (p.IsPlaying && Environment.TickCount64 - lastSaveTick > 2000)
        {
            lastSaveTick = Environment.TickCount64;
            try { Preferences.Set("last_track", Track.Id); Preferences.Set("last_pos", p.Position); } catch { }
        }

        // идёт переход: новый трек нарастает, прежний затихает (равная мощность, без провала громкости)
        if (outgoing != null)
        {
            double f = Math.Clamp((NowSec - fadeStart) / fadeLen, 0, 1);
            gainMain = Math.Sin(f * Math.PI / 2);
            gainOut = Math.Cos(f * Math.PI / 2);
            ApplyVolumes();
            if (f >= 1) CancelFade();
            return;
        }

        if (!p.IsPlaying || HoldQueue) return;
        int xf = (Prefs.Automix && Prefs.Gapless) ? CrossfadeSeconds : 0;
        if (xf <= 0 || Repeat == 2) return;
        double remain = p.Duration - p.Position;
        if (remain > xf || remain < 0.8) return;
        var next = PeekNext();
        if (next == null) return;
        try
        {
            var np = new StemPlayer(Library.LeadPath(next.Id), Library.BackPath(next.Id), Library.MusicPath(next.Id));
            np.Ended += () => { if (Player == np) OnEnded(); };
            outgoing = p;
            fadeStart = NowSec; fadeLen = Math.Max(0.8, remain);
            Player = np; Track = next;      // карточка, текст и отсчёт 3-2-1 переключаются сразу
            gainMain = 0; gainOut = 1;
            ApplyVolumes();
            np.Play();
            RandomizeNext();
            Haptic.Tap();
            Changed?.Invoke();
        }
        catch { outgoing = null; }
    }

    public static string ModeName => Mode switch
    {
        "original" => "Оригинал",
        "karaoke" => "Караоке",
        "vocal" => "Только голос",
        _ => "Свой микс"
    };
}
