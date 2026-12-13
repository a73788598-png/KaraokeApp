namespace KaraokeApp;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        KaraokeApp.Services.Library.Load();
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
        // старые треки обновляются в фоне под новую версию (подпевки, подстройка текста)
        KaraokeApp.Services.Migration.StartAuto();
        return new Window(new AppShell());
    }
}
