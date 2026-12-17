using KaraokeApp.Audio;
using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>Мини-плеер внизу экранов: трек играет дальше, нажатие открывает полный плеер.</summary>
public partial class MiniPlayer : ContentView
{
    string shownId;
    bool hooked;

    /// <summary>Общий мини-плеер (iPhone): без внешних отступов, позицию задаёт GlobalMini.</summary>
    public void SetGlobal() { Plate.Margin = new Thickness(0); }

    public MiniPlayer()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Playback.Changed -= OnChanged; Playback.Changed += OnChanged;
            Refresh(); StartTimer();
            // при возврате на вкладку/страницу — сразу актуальное состояние (на каждой вкладке свой экземпляр)
            try
            {
                Element e = Parent;
                while (e != null && e is not Page) e = e.Parent;
                if (e is Page pg && !hooked) { hooked = true; pg.Appearing += (_, _) => { Refresh(); UpdateProgress(); timer?.Start(); }; }
            }
            catch { }
        };
        Unloaded += (_, _) => { timer?.Stop(); };
    }

    IDispatcherTimer timer;

    void StartTimer()
    {
        timer ??= Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick -= OnTick;
        timer.Tick += OnTick;
        timer.Start();
    }

    void OnTick(object s, EventArgs e) => UpdateProgress();

    void OnTrackSized(object s, EventArgs e) => UpdateProgress();

    /// <summary>Белая полоска внизу: сколько трека уже прошло.</summary>
    void UpdateProgress()
    {
        try
        {
            var p = Playback.Player;
            double w = ProgTrack.Width;
            if (p == null || w <= 0 || p.Duration <= 0) { Prog.WidthRequest = 0; return; }
            Prog.WidthRequest = Math.Clamp(p.Position / p.Duration, 0, 1) * w;
        }
        catch { }
    }

    void OnChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    public void Refresh()
    {
        var t = Playback.Track;
        IsVisible = t != null;
        if (t == null) { shownId = null; return; }
        PlayButton.Source = Playback.IsPlaying ? "i_pause.png" : "i_play.png";
        SubLabel.Text = $"{t.Artist} · {Playback.ModeName}";
        if (shownId == t.Id && TitleLabel.Text == t.Title && CoverImage.Source != null) return;
        shownId = t.Id;
        TitleLabel.Text = t.Title;
        try { ExpBadge.IsVisible = t.IsExplicit; } catch { }
        CoverLetter.Text = t.Initial;
        Cover.BackgroundColor = t.CoverColor;
        CoverImage.Source = t.CoverFile;
    }

    async void OnOpen(object sender, TappedEventArgs e)
    {
        if (Playback.Track == null) return;
        AppState.Current = Playback.Track;
        try { await Shell.Current.GoToAsync("player"); }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", "мини-плеер → плеер: " + ex.Message); }
    }

    void OnToggle(object sender, EventArgs e) => Playback.Toggle();

    void OnNext(object sender, EventArgs e) { Haptic.Tap(); Playback.Next(auto: false); }

    async void OnDevices(object sender, EventArgs e)
    {
        Haptic.Tap();
        await DeviceSheet.ShowAsync();
    }
}
