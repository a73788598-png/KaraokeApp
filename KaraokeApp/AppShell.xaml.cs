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
        Routing.RegisterRoute("update", typeof(Pages.UpdatePage));
        Routing.RegisterRoute("chart-track", typeof(Pages.ChartTrackPage));
    }
}
