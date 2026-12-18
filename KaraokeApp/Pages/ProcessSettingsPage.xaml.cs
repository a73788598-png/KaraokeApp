using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class ProcessSettingsPage : ContentPage
{
    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color Line = Color.FromArgb("#23232F");
    bool downloading;

    public ProcessSettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        ShowMig();
        Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () => { ShowMig(); return IsLoaded && Window != null; });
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
        bool ready = ModelManager.AllReady;
        ModelStatus.Text = ready ? "Нейросети скачаны и готовы к работе"
            : "Нейросети ещё не скачаны — скачаются сами при первой обработке";
        DownloadButton.IsVisible = !ready && !downloading;
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    async void OnDownload(object sender, EventArgs e)
    {
        try
        {
            if (downloading) return;
            downloading = true;
            DownloadButton.IsVisible = false;
            ModelProgress.IsVisible = true;
            ModelProgress.Progress = 0;
            bool bgOk = false;
            BgJob.Start("net", "Скачиваем нейросети", "KaraNova");
            try
            {
                await ModelManager.DownloadAsync(new Progress<double>(p =>
                {
                    ModelProgress.Progress = p;
                    ModelStatus.Text = $"Скачиваем… {(int)(p * 100)}%";
                    BgJob.Update(p, null, $"{(int)(p * 100)}%");
                }), CancellationToken.None);
                bgOk = true;
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не удалось скачать", ex.Message, "OK");
            }
            BgJob.End("net", bgOk);
            downloading = false;
            ModelProgress.IsVisible = false;
            Refresh();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDownload: " + ex.Message); }
    }
}
