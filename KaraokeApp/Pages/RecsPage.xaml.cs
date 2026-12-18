using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class RecsPage : ContentPage
{
    public RecsPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        var l = HomeFeed.Recommendations(45);
        Grid.ItemsSource = l;
        if (l.Any(i => !i.HasCover)) _ = Task.Run(() => CoverCache.FillAsync(l, CancellationToken.None));
    }

    async void OnBack(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    async void OnTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
            Haptic.Tap();
            AppState.ChartPick = c;
            AppState.ChartPickSource = null;
            await Shell.Current.GoToAsync("chart-track");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnTapped: " + ex.Message); }
    }
}
