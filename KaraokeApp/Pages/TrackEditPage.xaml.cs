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
            BackTimesEditor.Text = string.Join("\n", VocalTiming.ParseTimes(track.BackTimes)
                .Select(x => VocalTiming.FormatTime(x.s) + " - " + VocalTiming.FormatTime(x.e)));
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
                await DisplayAlert("Не нашли", "Проверьте название и исполнителя или выберите картинку из галереи.", "OK");
            else
                ShowCover(bytes);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
        Busy.IsVisible = Busy.IsRunning = false;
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
        // подпевки по времени: пропускаем строки, которые не разобрали, и говорим об этом
        var segs = new List<(double s, double e)>();
        var bad = new List<string>();
        foreach (var raw in (BackTimesEditor.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var ab = line.Split(new[] { '-', '–', '—' }, StringSplitOptions.RemoveEmptyEntries);
            double a = ab.Length == 2 ? VocalTiming.ParseTime(ab[0]) : -1;
            double b = ab.Length == 2 ? VocalTiming.ParseTime(ab[1]) : -1;
            if (a >= 0 && b > a) segs.Add((a, b)); else bad.Add(line);
        }
        track.BackTimes = segs.Count == 0 ? null : VocalTiming.FormatTimes(VocalTiming.MergeSegs(segs));
        BackTimesHint.IsVisible = bad.Count > 0;
        if (bad.Count > 0) BackTimesHint.Text = "Не понял, пропустил: " + string.Join("; ", bad);
        Library.Save();
    }

    async void OnSave(object sender, EventArgs e)
    {
        Apply();
        if (BackTimesHint.IsVisible) return;   // сначала поправьте непонятные строки
        await Shell.Current.GoToAsync("..");
    }

    async void OnLyrics(object sender, EventArgs e)
    {
        Apply();
        AppState.Current = track;
        await Shell.Current.GoToAsync("lyrics");
    }

    async void OnBack(object sender, EventArgs e) => await Shell.Current.GoToAsync("..");
}
