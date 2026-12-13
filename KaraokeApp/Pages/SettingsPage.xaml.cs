using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class SettingsPage : ContentPage
{
    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color Line = Color.FromArgb("#23232F");
    bool downloading;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        VersionLabel.Text = "Версия " + Updater.CurrentVersion;
        FadeSlider.Value = Playback.CrossfadeSeconds;
        ShowFade();
        Refresh();
        ShowMig();
        Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () => { ShowMig(); return IsLoaded && Window != null; });
    }

    void ShowFade() => FadeLabel.Text = Playback.CrossfadeSeconds == 0 ? "Выключены" : $"Переход {Playback.CrossfadeSeconds} с";

    void OnFadeChanged(object sender, ValueChangedEventArgs e)
    {
        int v = (int)Math.Round(e.NewValue);
        if (v == Playback.CrossfadeSeconds) return;
        Playback.CrossfadeSeconds = v;
        ShowFade();
        Haptic.Tap();
    }

    void ShowMig()
    {
        int split = Library.Items.Count(VocalSplit.NeedsUpdate);
        bool running = Migration.IsRunning;
        string text;
        if (running) text = "⏳ Обновляется… " + Migration.Status;
        else if (split > 0) text = $"Звук можно улучшить в треках: {split} (около 8 минут на каждый)";
        else text = "✓ Все треки обновлены";
        if (!string.IsNullOrEmpty(Migration.LastError)) text += "\nОшибка: " + Migration.LastError;
        MigStatus.Text = text;
        MigButton.IsVisible = split > 0 && !running;
        MigButton.Text = $"Улучшить звук ({split})";
    }

    void OnMigrate(object sender, EventArgs e)
    {
        Haptic.Press();
        Migration.LastError = "";
        Migration.Start(includeSplit: true);
        MigStatus.Text = "⏳ Обновляется…";
        MigButton.IsVisible = false;
    }

    void Refresh()
    {
        bool neural = AppState.SeparationMode == "neural";
        FastCard.Stroke = neural ? Line : Accent;
        NeuralCard.Stroke = neural ? Accent : Line;
        bool ready = ModelManager.AllReady;
        ModelStatus.Text = ready ? "Нейросети скачаны и готовы к работе"
            : "Нейросети ещё не скачаны — скачаются сами при первой обработке";
        DownloadButton.IsVisible = !ready && !downloading;
    }

    void OnFastTapped(object sender, TappedEventArgs e)
    {
        AppState.SeparationMode = "fast";
        Refresh();
    }

    void OnNeuralTapped(object sender, TappedEventArgs e)
    {
        AppState.SeparationMode = "neural";
        Refresh();
    }

    async void OnSiteTapped(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://localexx.ru", BrowserLaunchMode.External); }
        catch { }
    }

    async void OnDownload(object sender, EventArgs e)
    {
        if (downloading) return;
        downloading = true;
        AppState.SeparationMode = "neural";
        DownloadButton.IsVisible = false;
        ModelProgress.IsVisible = true;
        ModelProgress.Progress = 0;
        try
        {
            await ModelManager.DownloadAsync(new Progress<double>(p =>
            {
                ModelProgress.Progress = p;
                ModelStatus.Text = $"Скачиваем… {(int)(p * 100)}%";
            }), CancellationToken.None);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Не удалось скачать", ex.Message, "OK");
        }
        downloading = false;
        ModelProgress.IsVisible = false;
        Refresh();
    }
}
