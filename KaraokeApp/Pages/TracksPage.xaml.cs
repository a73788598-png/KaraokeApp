using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Список треков: «Загруженные» или «Избранное».</summary>
public partial class TracksPage : ContentPage
{
    public static bool Favorites;
    bool opening;

    public TracksPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        TitleLabel.Text = Favorites ? "Избранное" : "Загруженные";
        EmptyLabel.Text = Favorites ? "Нажмите ♥ в плеере, и трек появится здесь." : "Здесь появятся скачанные треки.";
        Tracks.ItemsSource = (Favorites ? Library.Items.Where(t => t.Favorite) : Library.Items).ToList();
    }

    async void OnBack(object sender, EventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync(".."); }

    async void OnTrackTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrackItem t || opening) return;
        opening = true;
        Haptic.Tap();
        AppState.Current = t;
        try { await Shell.Current.GoToAsync("player"); }
        finally { opening = false; }
    }
}
