namespace KaraokeApp;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        KaraokeApp.Services.Library.Load();
        KaraokeApp.Services.CloudBackup.Init();
        KaraokeApp.Services.Library.Saved += KaraokeApp.Services.GeminiBack.StartAutoSoft;
        KaraokeApp.Services.Playback.Changed += KaraokeApp.PlaybackService.Sync;
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
        // старые треки обновляются в фоне под новую версию (подпевки, подстройка текста)
        KaraokeApp.Services.Migration.StartAuto();
        KaraokeApp.Services.GeminiBack.StartAuto();
        return new Window(new AppShell());
    }
}
