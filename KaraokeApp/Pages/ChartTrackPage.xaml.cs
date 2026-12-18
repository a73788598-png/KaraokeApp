using KaraokeApp.Models;
using KaraokeApp.Services;
using Microsoft.Maui.ApplicationModel;

namespace KaraokeApp.Pages;

/// <summary>Карточка трека из чарта: обложка, место, текст и кнопка «Сделать караоке».</summary>
public partial class ChartTrackPage : ContentPage
{
    ChartEntry entry;
    SearchResult lyrics;
    TrackItem existing;
    bool loaded;

    public ChartTrackPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        try
        {
            base.OnAppearing();
            if (loaded) { CheckExisting(); return; }
            loaded = true;

            entry = AppState.ChartPick;
            if (entry == null) { await Shell.Current.GoToAsync(".."); return; }

            bool fromChart = AppState.ChartPickSource != null;
            ChartLabel.Text = fromChart ? Charts.TitleOf(AppState.ChartPickSource) : "ТРЕК";
            ChartBadges.IsVisible = fromChart;
            TitleLabel.Text = entry.Title;
            ArtistLabel.Text = entry.Artist;
            Cover.BackgroundColor = entry.CoverColor;
            CoverLetter.Text = entry.Initial;
            if (entry.HasCover) CoverImage.Source = entry.CoverUrl;
            PositionLabel.Text = $"#{entry.Position} в {Charts.NameOf(AppState.ChartPickSource)}";
            TrendLabel.Text = entry.Trend switch
            {
                "up" => $"▲ поднялся на {entry.Shift}",
                "down" => $"▼ опустился на {entry.Shift}",
                "new" => "NEW · новинка",
                _ => "● на месте"
            };
            TrendLabel.TextColor = entry.TrendColor;

            HeartTop.BindingContext = entry;
            _ = LoadStatsAsync();
            CheckExisting();
            await FindLyrics();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnAppearing: " + ex.Message); }
    }

    /// <summary>Открытие карточки = +1 просмотр; затем показываем общие числа по песне.</summary>
    async Task LoadStatsAsync()
    {
        try
        {
            Stats.Track("view", entry.Title, entry.Artist);
            var c = await Stats.GetAsync(entry.Title, entry.Artist);
            if (c == null) return;
            StatV.Text = Stats.Compact(c.V); StatL.Text = Stats.Compact(c.L);
            StatC.Text = Stats.Compact(c.C); StatH.Text = Stats.Compact(c.H);
            StatsRow.IsVisible = true;
        }
        catch { }
    }

    void CheckExisting()
    {
        if (entry == null) return;
        existing = entry.TrackId != null
            ? Library.Items.FirstOrDefault(t => t.Id == entry.TrackId)
            : Library.Items.FirstOrDefault(t =>
                LyricsMatch.Similar(t.Title, entry.Title) > 0.7 &&
                (LyricsMatch.Similar(t.Artist, entry.Artist) > 0.4 ||
                 LyricsMatch.Norm(t.Artist).Contains(LyricsMatch.Norm((entry.Artist ?? "").Split(',')[0]))));
        MakeButton.Text = existing != null ? "Открыть караоке" : "Сделать караоке";
        HintLabel.IsVisible = existing == null;
    }

    async Task FindLyrics()
    {
        try
        {
            var artist = (entry.Artist ?? "").Split(',')[0].Trim();
            var found = await LrcLib.SearchAsync($"{artist} {entry.Title}".Trim());
            lyrics = found.FirstOrDefault(r => r.HasSynced) ?? found.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.PlainLyrics));
            LyricsStatus.Text = lyrics == null
                ? "Текст в базе не найден — его можно будет добавить после обработки"
                : lyrics.HasSynced
                    ? "✓ Найден синхронный текст — строки будут подсвечиваться под музыку"
                    : "Найден текст без таймингов — приложение подстроит его под голос";
            LyricsStatus.TextColor = lyrics?.HasSynced == true ? Color.FromArgb("#C6FF3D") : Color.FromArgb("#9A9AB0");
        }
        catch
        {
            LyricsStatus.Text = "Не удалось проверить текст — нет интернета?";
        }
        LyricsBusy.IsRunning = LyricsBusy.IsVisible = false;
    }

    async void OnDownload(object sender, EventArgs e)
    {
        try
        {
            if (entry == null) return;

            // Формируем поисковую фразу: название + исполнитель + скачать.
            // Launcher открывает URL во внешнем браузере по умолчанию.
            string query = $"{entry.Title} {entry.Artist} скачать";
            string url = "https://www.google.com/search?q=" + Uri.EscapeDataString(query);

            try
            {
                await Launcher.OpenAsync(new Uri(url));
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не удалось открыть браузер", ex.Message, "OK");
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDownload: " + ex.Message); }
    }

    async void OnMake(object sender, EventArgs e)
    {
        try
        {
            if (entry == null) return;
            if (existing != null)
            {
                AppState.Current = existing;
                try { await Shell.Current.GoToAsync("../player"); }
                catch (Exception ex) { Dbg.Log("nav", ex.Message); }
                return;
            }

            (string path, string name) picked;
            try
            {
                picked = await AudioPick.PickAsync($"Файл песни «{entry.Title}»");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не получилось открыть файл", ex.Message, "OK");
                return;
            }
            if (picked.path == null) return;

            AppState.Job = new ProcessingJob
            {
                AudioPath = picked.path,
                Title = entry.Title,
                Artist = entry.Artist,
                SyncedLyrics = lyrics?.SyncedLyrics,
                PlainLyrics = lyrics?.PlainLyrics,
                LyricsQuery = lyrics == null ? $"{(entry.Artist ?? "").Split(',')[0].Trim()} {entry.Title}" : null
            };
            // обложку из чарта используем сразу
            if (entry.HasCover && Uri.TryCreate(entry.CoverUrl, UriKind.Absolute, out var cu) && cu.Scheme == Uri.UriSchemeHttps)
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    var cb = await http.GetByteArrayAsync(cu);
                    if (cb.Length > 0 && cb.Length < 10_000_000) AppState.Job.CoverBytes = cb;
                }
                catch { }
            }
            try { await Shell.Current.GoToAsync("../processing"); }
            catch (Exception ex) { Dbg.Log("nav", ex.Message); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnMake: " + ex.Message); }
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
