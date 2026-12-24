using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class HomePage : ContentPage
{
    static bool crashShown;
    static bool updateShown;

    public HomePage()
    {
        InitializeComponent();
#if IOS
        Loaded += (s, e) => { TopFade.Attach(HeaderBox, HomeScroll); };
#endif
    }

    protected override async void OnAppearing()
    {
        try
        {
            base.OnAppearing();
            // защита от «пустой Главной» после свайпа/закрытия карточки: принудительно возвращаем видимость и пересчитываем раскладку
            try
            {
                if (Content != null)
                {
                    Content.IsVisible = true; Content.Opacity = 1; Content.TranslationX = 0; Content.TranslationY = 0;
                    Content.InvalidateMeasure();
                    Dispatcher.Dispatch(() => { try { Content?.InvalidateMeasure(); } catch { } });
                }
            }
            catch { }
            _ = FillRecsAsync();
            var mine = Library.Items.ToList();
            MyList.ItemsSource = mine;
            MyList.IsVisible = MyTitle.IsVisible = mine.Count > 0;

            var news = Updater.TakeWhatsNew();
            if (news != null)
            {
                updateShown = true;
                Updater.Pending = null;
                Updater.PendingNews = news;
                await Shell.Current.GoToAsync("update");
                return;
            }
            _ = CheckUpdate();

            if (crashShown) return;
            crashShown = true;
            var crash = CrashLog.Take();
            if (crash != null)
            {
                // окно не показываем: всё видно в Debug settings
                var text = Dbg.Redact(crash.Length > 1500 ? crash.Substring(0, 1500) : crash);
                Preferences.Set("last_crash", text);
                Dbg.Log("крах", "прошлый запуск: " + text.Replace('\n', ' '));
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnAppearing: " + ex.Message); }
    }

    /// <summary>Вышла новая версия — полноэкранное окно (один раз за запуск).</summary>
    async Task CheckUpdate()
    {
        if (updateShown) return;
        var r = await Updater.CheckAsync();
        if (r == null || updateShown) return;
        updateShown = true;
        Updater.Pending = r;
        await Shell.Current.GoToAsync("update");
    }

    async Task FillRecsAsync()
    {
        var recs = await Task.Run(() => HomeFeed.Recommendations(12));
        if (recs.Count == 0)
        {
            // чарты ещё ни разу не загружались — подгружаем «общий» и пробуем снова
            try { await Task.Run(() => HomeFeed.LoadAsync(HomeFeed.All, false, CancellationToken.None)); } catch { }
            recs = await Task.Run(() => HomeFeed.Recommendations(12));
        }
        MainThread.BeginInvokeOnMainThread(() =>
        {
            RecList.ItemsSource = recs;
            RecEmpty.IsVisible = recs.Count == 0;
            RecList.IsVisible = recs.Count > 0;
        });
        if (recs.Any(r => !r.HasCover)) _ = Task.Run(() => CoverCache.FillAsync(recs, CancellationToken.None));
    }

    async Task ToCharts(string filter)
    {
        HomeFeed.Filter = filter;
        await Shell.Current.GoToAsync("//charts");
    }

    async void OnTop50(object sender, TappedEventArgs e) { Haptic.Tap(); await ToCharts(HomeFeed.All); }
    async void OnAllCharts(object sender, TappedEventArgs e) { Haptic.Tap(); await ToCharts(HomeFeed.Filter); }
    async void OnYandex(object sender, TappedEventArgs e) { Haptic.Tap(); await ToCharts(Charts.Yandex); }
    async void OnSpotify(object sender, TappedEventArgs e) { Haptic.Tap(); await ToCharts(Charts.Spotify); }
    async void OnApple(object sender, TappedEventArgs e) { Haptic.Tap(); await ToCharts(Charts.Apple); }

    async void OnVk(object sender, TappedEventArgs e)
    {
        try
        {
            Haptic.Tap();
            await DisplayAlert("Чарты VK Музыки", "У VK Музыки нет открытого списка чартов, поэтому пока их здесь нет. Мы ищем способ подключить.", "Понятно");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnVk: " + ex.Message); }
    }

    async void OnMyTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if ((sender as BindableObject)?.BindingContext is not TrackItem t) return;
            Haptic.Tap();
            await Playback.StartQuietAsync(t, this);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnMyTapped: " + ex.Message); }
    }

    async void OnAllMine(object sender, TappedEventArgs e) { Haptic.Tap(); TracksPage.Favorites = false; await Shell.Current.GoToAsync("tracks"); }

    async void OnAllRecs(object sender, TappedEventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("recs"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    async void OnRecTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
            Haptic.Tap();
            AppState.ChartPick = c;
            AppState.ChartPickSource = null;
            await Shell.Current.GoToAsync("chart-track");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnRecTapped: " + ex.Message); }
    }

    // ----- свой файл -----
    async void OnUploadTapped(object sender, TappedEventArgs e)
    {
        try
        {
            var (path, fileName) = await PickAudio();
            if (path == null) return;

            var name = Path.GetFileNameWithoutExtension(fileName ?? path);
            string title = name, artist = "";
            var dash = name.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
            {
                artist = name.Substring(0, dash).Trim();
                title = name.Substring(dash + 3).Trim();
            }

            // теги из самого файла: название, исполнитель, встроенная обложка
            var tags = KaraokeApp.Audio.AudioDecoder.ReadTags(path);
            if (!string.IsNullOrWhiteSpace(tags.title)) title = tags.title;
            if (!string.IsNullOrWhiteSpace(tags.artist)) artist = tags.artist;

            AppState.Job = new ProcessingJob
            {
                AudioPath = path,
                Title = title,
                Artist = artist,
                LyricsQuery = $"{artist} {title}".Replace('_', ' ').Trim(),
                CoverBytes = tags.cover
            };
            await Shell.Current.GoToAsync("processing");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnUploadTapped: " + ex.Message); }
    }

    async Task<(string path, string name)> PickAudio()
    {
        try
        {
            return await AudioPick.PickAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Не получилось открыть файл", ex.Message, "OK");
            return (null, null);
        }
    }

    void OnHeaderSized(object sender, EventArgs e)
    { try { if (HeaderBox.Height > 0) TopSpacer.HeightRequest = HeaderBox.Height + 104; } catch { } }
}
