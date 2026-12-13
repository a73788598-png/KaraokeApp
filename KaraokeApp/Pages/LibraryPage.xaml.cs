using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class LibraryPage : ContentPage
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    string shownKey;
    bool opening;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        // пересобираем список только если что-то поменялось — иначе экран каждый раз перерисовывается заново
        var key = string.Join("|", Library.Items.Select(t => t.Id + t.Title + t.Artist + t.CoverName));
        if (key != shownKey)
        {
            shownKey = key;
            Tracks.ItemsSource = Library.Items.ToList();
        }
        LoginBanner.IsVisible = !Account.IsSignedIn && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Preferences.Get("login_next", 0L);
        int n = Library.Items.Count;
        string word = (n % 10 == 1 && n % 100 != 11) ? "трек"
            : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? "трека" : "треков";
        CountLabel.Text = $"{n} {word} · вокал и минус уже разделены";
    }

    async void OnLoginBanner(object sender, EventArgs e)
    {
        Haptic.Tap();
        LoginBanner.IsVisible = false;
        await Shell.Current.GoToAsync("account");
    }

    void OnLoginLater(object sender, EventArgs e)
    {
        Haptic.Tap();
        Preferences.Set("login_next", DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds());
        LoginBanner.IsVisible = false;
    }

    async void OnTrackTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrackItem t) return;
        if (opening) return;
        opening = true;
        Haptic.Tap();
        AppState.Current = t;
        try { await Shell.Current.GoToAsync("player"); }
        finally { opening = false; }
    }
}
