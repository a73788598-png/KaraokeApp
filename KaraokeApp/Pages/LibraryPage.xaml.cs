using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class LibraryPage : ContentPage
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Tracks.ItemsSource = null;
        Tracks.ItemsSource = Library.Items.ToList();
        int n = Library.Items.Count;
        string word = (n % 10 == 1 && n % 100 != 11) ? "трек"
            : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? "трека" : "треков";
        CountLabel.Text = $"{n} {word} · вокал и минус уже разделены";
    }

    async void OnTrackTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrackItem t) return;
        AppState.Current = t;
        await Shell.Current.GoToAsync("player");
    }
}
