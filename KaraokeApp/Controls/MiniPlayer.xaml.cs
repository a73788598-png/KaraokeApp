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

    void OnClose(object sender, EventArgs e) => Playback.Stop();
}
