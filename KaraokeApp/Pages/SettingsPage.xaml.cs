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
        Refresh();
        ShowMig();
        Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () => { ShowMig(); return IsLoaded && Window != null; });
    }

    void ShowMig()
    {
        int need = Library.Items.Count(Migration.Needs);
        bool running = Migration.IsRunning;
        string text;
        if (running) text = "⏳ Обновляется… " + Migration.Status;
        else if (need > 0) text = $"Ждут обновления: {need}";
        else text = "✓ Все треки обновлены";
        if (!string.IsNullOrEmpty(Migration.LastError)) text += "\nОшибка: " + Migration.LastError;
        MigStatus.Text = text;
        // кнопка нужна только пока есть что обновлять и обновление не идёт
        MigButton.IsVisible = need > 0 && !running;
    }

    void OnMigrate(object sender, EventArgs e)
    {
        Migration.LastError = "";
        Migration.Start();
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
