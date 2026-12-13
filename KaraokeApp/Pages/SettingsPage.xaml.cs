using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class SettingsPage : ContentPage
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        VersionLabel.Text = "Версия " + Updater.CurrentVersion;
        var q = Prefs.Qualities.FirstOrDefault(x => x.key == Prefs.Quality);
        QualitySub.Text = q.title != null ? $"Качество: {q.title}" : "Качество обработки • Нейросети";
    }

    async void OnPlayback(object sender, TappedEventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync("playback-settings"); }
    async void OnQuality(object sender, TappedEventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync("quality"); }
    async void OnProcess(object sender, TappedEventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync("process-settings"); }

    async void OnSiteTapped(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://localexx.ru", BrowserLaunchMode.External); }
        catch { }
    }
}
