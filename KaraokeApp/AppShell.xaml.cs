namespace KaraokeApp;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute("processing", typeof(Pages.ProcessingPage));
        Routing.RegisterRoute("player", typeof(Pages.PlayerPage));
        Routing.RegisterRoute("lyrics", typeof(Pages.LyricsPage));
        Routing.RegisterRoute("edit", typeof(Pages.TrackEditPage));
        Routing.RegisterRoute("backedit", typeof(Pages.BackEditPage));
        Routing.RegisterRoute("update", typeof(Pages.UpdatePage));
        Routing.RegisterRoute("playback-settings", typeof(Pages.PlaybackSettingsPage));
        Routing.RegisterRoute("quality", typeof(Pages.QualityPage));
        Routing.RegisterRoute("equalizer", typeof(Pages.EqualizerPage));
        Routing.RegisterRoute("account", typeof(Pages.AccountPage));
        Routing.RegisterRoute("chart-track", typeof(Pages.ChartTrackPage));
        Routing.RegisterRoute("settings", typeof(Pages.SettingsPage));
        Routing.RegisterRoute("tracks", typeof(Pages.TracksPage));
        Routing.RegisterRoute("recs", typeof(Pages.RecsPage));
        Routing.RegisterRoute("backup", typeof(Pages.BackupPage));
        Services.CloudBackup.Ask = (t, m, ok, no) => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlert(t, m, ok, no));
        Services.CloudBackup.Tell = (t, m) => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlert(t, m, "Понятно"));
    }
}
