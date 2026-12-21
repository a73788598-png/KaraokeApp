using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class LibraryPage : ContentPage
{
    public LibraryPage()
    {
        InitializeComponent();
#if IOS
        Loaded += (s, e) => { TopFade.Attach(HeaderBox, LibScroll); if (HeaderBox.Parent is Grid g) Controls.TopPlate.Add(g, HeaderBox, HeaderBox); };
#endif
    }


    void OnHeaderSized(object sender, EventArgs e)
    {
        try { if (HeaderBox.Height > 0) TopSpacer.HeightRequest = HeaderBox.Height + 144; } catch { }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        VersionLabel.Text = "Версия " + Updater.CurrentVersion;
        LoginBanner.IsVisible = !Account.IsSignedIn && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Preferences.Get("login_next", 0L);
        int n = Library.Items.Count;
        string word = (n % 10 == 1 && n % 100 != 11) ? "трек"
            : (n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14)) ? "трека" : "треков";
        CountLabel.Text = $"{n} {word} · вокал и минус уже разделены";
        int fav = Library.Items.Count(t => t.Favorite);
        FavCount.Text = fav == 0 ? "Отмечайте треки сердечком в плеере" : $"{fav} шт.";
        DownCount.Text = $"{n} шт.";
        SavedCount.Text = Hearts.Saved.Count == 0 ? "Сердечко у трека в чартах и поиске" : $"{Hearts.Saved.Count} шт.";
        EmptyHint.IsVisible = n == 0;
        _ = CheckBackupAsync();
    }

    // ----- резервная копия: плашка «вернуть треки» -----
    static bool backupChecked;
    string bannerMode;
    List<RestorableTrack> found;

    async Task CheckBackupAsync()
    {
        try
        {
            if (CloudBackup.HasStores)
            {
                if (backupChecked) return;
                backupChecked = true;
                var list = await CloudBackup.FindRestorableAsync();
                if (list.Count == 0) return;
                found = list;
                bannerMode = "restore";
                BackupText.Text = $"На вашем диске найдено треков: {list.Count}. Вернуть их на этот телефон?";
                BackupYes.Text = "Вернуть";
                BackupBanner.IsVisible = true;
            }
            else if (Library.Items.Count == 0 && !LoginBanner.IsVisible &&
                     DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Preferences.Get("backup_connect_next", 0L))
            {
                bannerMode = "connect";
                BackupText.Text = "Уже делали треки раньше? Подключите Google Диск, и они вернутся. А новые будут сохраняться на ваш диск.";
                BackupYes.Text = "Подключить";
                BackupBanner.IsVisible = true;
            }
        }
        catch { }
    }

    async void OnBackupYes(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (bannerMode == "connect")
        {
            BackupBanner.IsVisible = false;
            await Shell.Current.GoToAsync("backup");
            return;
        }
        if (found == null) return;
        BackupYes.IsEnabled = false;
        try
        {
            int ok = await CloudBackup.RestoreAsync(found, s => MainThread.BeginInvokeOnMainThread(() => BackupText.Text = s));
            BackupBanner.IsVisible = false;
            found = null;
            OnAppearing();
        }
        catch (Exception ex) { BackupText.Text = ex.Message; }
        BackupYes.IsEnabled = true;
    }

    void OnBackupNo(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (bannerMode == "connect") Preferences.Set("backup_connect_next", DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds());
        BackupBanner.IsVisible = false;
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

    async void OnFavorites(object sender, TappedEventArgs e)
    {
        Haptic.Tap();
        TracksPage.Favorites = true;
        await Shell.Current.GoToAsync("tracks");
    }

    async void OnSaved(object sender, TappedEventArgs e)
    {
        Haptic.Tap();
        await Shell.Current.GoToAsync("saved");
    }

    async void OnDownloaded(object sender, TappedEventArgs e)
    {
        Haptic.Tap();
        TracksPage.Favorites = false;
        await Shell.Current.GoToAsync("tracks");
    }

    async void OnSiteTapped(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://localexx.ru", BrowserLaunchMode.External); } catch { }
    }

    async void OnBugTapped(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://t.me/lokkerrrr", BrowserLaunchMode.External); } catch { }
    }
}
