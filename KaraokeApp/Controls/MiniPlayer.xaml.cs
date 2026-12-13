using KaraokeApp.Audio;
using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>Мини-плеер внизу экранов: трек играет дальше, нажатие открывает полный плеер.</summary>
public partial class MiniPlayer : ContentView
{
    string shownId;

    public MiniPlayer()
    {
        InitializeComponent();
        Loaded += (_, _) => { Playback.Changed += OnChanged; Refresh(); };
        Unloaded += (_, _) => Playback.Changed -= OnChanged;
    }

    void OnChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    public void Refresh()
    {
        var t = Playback.Track;
        IsVisible = t != null;
        if (t == null) { shownId = null; return; }
        PlayButton.Source = Playback.IsPlaying ? "pause_white.png" : "play_white.png";
        SubLabel.Text = $"{t.Artist} · {Playback.ModeName}";
        if (shownId == t.Id && TitleLabel.Text == t.Title) return;
        shownId = t.Id;
        TitleLabel.Text = t.Title;
        CoverLetter.Text = t.Initial;
        Cover.BackgroundColor = t.CoverColor;
        CoverImage.Source = t.CoverFile;
    }

    async void OnOpen(object sender, TappedEventArgs e)
    {
        if (Playback.Track == null) return;
        AppState.Current = Playback.Track;
        await Shell.Current.GoToAsync("player");
    }

    void OnToggle(object sender, EventArgs e) => Playback.Toggle();

    void OnNext(object sender, EventArgs e) { Haptic.Tap(); Playback.Next(auto: false); }

    async void OnDevices(object sender, EventArgs e)
    {
        Haptic.Tap();
        try
        {
            var list = OutputRoute.List(Playback.Player?.RoutedId ?? 0).ToList();
            var names = list.Select(d => (d.Active ? "✓ " : "") + d.Name).ToArray();
            var pick = await Shell.Current.DisplayActionSheet("Устройство вывода звука", "Отмена", null, names);
            var i = Array.IndexOf(names, pick);
            if (i < 0) return;
            OutputRoute.PreferredId = list[i].Id;
            Playback.Player?.ReapplyOutput();
        }
        catch { }
    }
}
