using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class TrackEditPage : ContentPage
{
    TrackItem track;
    byte[] newCover;
    bool loaded;

    public TrackEditPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        track = AppState.Current;
        if (track == null) { _ = Shell.Current.GoToAsync(".."); return; }

        if (!loaded)
        {
            loaded = true;
            TitleEntry.Text = track.Title;
            ArtistEntry.Text = track.Artist;
            Cover.BackgroundColor = track.CoverColor;
            CoverLetter.Text = track.Initial;
            var f = track.CoverFile;
            if (f != null)
            {
                var bytes = File.ReadAllBytes(f);
                CoverImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
            }
        }
        LyricsButton.Text = track.HasLyrics ? "Изменить текст песни" : "Добавить текст песни";
    }

    void ShowCover(byte[] bytes)
    {
        newCover = bytes;
        CoverImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
    }

    async void OnPickCover(object sender, EventArgs e)
    {
        try
        {
            var photo = await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Выберите обложку" });
            if (photo == null) return;
            await using var s = await photo.OpenReadAsync();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            ShowCover(ms.ToArray());
        }
        catch (Exception ex)
        {
            await DisplayAlert("Не удалось открыть картинку", ex.Message, "OK");
        }
    }

    async void OnFindCover(object sender, EventArgs e)
    {
        Busy.IsVisible = Busy.IsRunning = true;
        try
        {
            var bytes = await CoverArt.FindAsync(TitleEntry.Text?.Trim(), ArtistEntry.Text?.Trim());
            if (bytes == null)
                await DisplayAlert("Не нашли точного совпадения", "Чужую картинку ставить не будем. Проверьте название и исполнителя, нажмите «Найти в Google» и выберите картинку из галереи.", "OK");
            else
                ShowCover(bytes);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
        Busy.IsVisible = Busy.IsRunning = false;
    }

    async void OnGoogleCover(object sender, EventArgs e)
    {
        try { await Launcher.Default.OpenAsync(new Uri(CoverArt.GoogleUrl(TitleEntry.Text?.Trim(), ArtistEntry.Text?.Trim()))); }
        catch (Exception ex) { await DisplayAlert("Не удалось открыть браузер", ex.Message, "OK"); }
    }

    void OnSwap(object sender, EventArgs e)
    {
        (TitleEntry.Text, ArtistEntry.Text) = (ArtistEntry.Text, TitleEntry.Text);
    }

    void Apply()
    {
        var title = TitleEntry.Text?.Trim();
        var artist = ArtistEntry.Text?.Trim();
        if (!string.IsNullOrEmpty(title)) track.Title = title;
        if (!string.IsNullOrEmpty(artist)) track.Artist = artist;
        if (newCover != null)
        {
            Library.SetCover(track, newCover);
            newCover = null;
        }
        Library.Save();
    }

    async void OnSave(object sender, EventArgs e)
    {
        Apply();
        await Shell.Current.GoToAsync("..");
    }

    async void OnBackEdit(object sender, EventArgs e)
    {
        Apply();
        AppState.Current = track;
        await Shell.Current.GoToAsync("backedit");
    }

    async void OnLyrics(object sender, EventArgs e)
    {
        Apply();
        AppState.Current = track;
        await Shell.Current.GoToAsync("lyrics");
    }

    async void OnBack(object sender, EventArgs e) => await Shell.Current.GoToAsync("..");
}
