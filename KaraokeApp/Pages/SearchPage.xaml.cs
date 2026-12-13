using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class SearchPage : ContentPage
{
    CancellationTokenSource searchCts;
    bool crashShown;
    bool leftForOtherPage;

    public SearchPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // вернулись с другого экрана — поиск сбрасываем, чтобы текст не «застревал»
        if (leftForOtherPage)
        {
            leftForOtherPage = false;
            ResetSearch();
        }

        RefreshDownloaded();
        _ = LoadChart(Charts.Source, false);
        _ = CheckUpdate();

        var news = Updater.TakeWhatsNew();
        if (news != null)
            await DisplayAlert($"Что нового в версии {Updater.CurrentVersion}", string.Join("\n", news.Select(x => "• " + x)), "Отлично");

        if (crashShown) return;
        crashShown = true;
        var crash = CrashLog.Take();
        if (crash != null)
            await DisplayAlert("Прошлый запуск завершился с ошибкой",
                crash.Length > 1500 ? crash.Substring(0, 1500) : crash, "OK");
    }

    Updater.Release pendingUpdate;
    bool updating;

    async Task CheckUpdate()
    {
        if (updating || pendingUpdate != null) return;
        var r = await Updater.CheckAsync();
        if (r == null) return;
        pendingUpdate = r;
        UpdateText.Text = $"Доступна новая версия {r.Version}";
        UpdateBanner.IsVisible = true;
    }

    async void OnUpdateTapped(object sender, TappedEventArgs e)
    {
        var r = pendingUpdate;
        if (r == null || updating) return;
        string notes = string.IsNullOrWhiteSpace(r.Notes) ? "" : "\n\nЧто нового:\n" + r.Notes;
        if (!await DisplayAlert($"Версия {r.Version}", "Приложение скачает обновление и предложит его установить." + notes, "Обновить", "Позже"))
            return;
        if (!Updater.CanInstall)
        {
            await DisplayAlert("Нужно разрешение", "Разрешите приложению устанавливать обновления, затем вернитесь и нажмите «Обновить» снова.", "Открыть настройки");
            Updater.OpenInstallSettings();
            return;
        }
        updating = true;
        UpdateAction.IsVisible = false;
        try
        {
            await Updater.DownloadAndInstallAsync(r, new Progress<double>(p =>
                UpdateText.Text = $"Скачиваю версию {r.Version}… {(int)(p * 100)}%"));
            UpdateText.Text = "Подтвердите установку в открывшемся окне";
        }
        catch (Exception ex)
        {
            UpdateText.Text = $"Доступна новая версия {r.Version}";
            await DisplayAlert("Не удалось обновиться", ex.Message, "OK");
        }
        updating = false;
        UpdateAction.IsVisible = true;
    }

    async Task Go(string route)
    {
        leftForOtherPage = true;
        await Shell.Current.GoToAsync(route);
    }

    // ---------- поиск ----------

    void ResetSearch()
    {
        searchCts?.Cancel();
        QueryEntry.Text = "";
        QueryEntry.Unfocus();
        ShowHome();
    }

    void ShowHome()
    {
        ResultsPanel.IsVisible = false;
        HomeList.IsVisible = true;
        ClearButton.IsVisible = false;
        Busy.IsVisible = Busy.IsRunning = false;
    }

    void OnClear(object sender, EventArgs e) => ResetSearch();

    /// <summary>Жест «назад» при открытом поиске — закрывает поиск, а не приложение.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (!string.IsNullOrEmpty(QueryEntry.Text) || ResultsPanel.IsVisible)
        {
            ResetSearch();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        ClearButton.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);
        _ = SearchDebounced(e.NewTextValue, 600);
    }

    void OnSearchCompleted(object sender, EventArgs e) => _ = SearchDebounced(QueryEntry.Text, 0);

    async Task SearchDebounced(string text, int delayMs)
    {
        searchCts?.Cancel();
        var cts = searchCts = new CancellationTokenSource();
        var q = (text ?? "").Trim();

        if (q.Length < 2)
        {
            ResultsPanel.IsVisible = false;
            HomeList.IsVisible = true;
            Busy.IsVisible = Busy.IsRunning = false;
            return;
        }

        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
            HomeList.IsVisible = false;
            ResultsPanel.IsVisible = true;
            HintLabel.IsVisible = false;
            Results.IsVisible = false;
            Busy.IsVisible = Busy.IsRunning = true;

            // сверху — скачанные, ниже — каталог (без повторов и без уже скачанных)
            var mine = MusicSearch.Downloaded(q);
            var found = await MusicSearch.SearchAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            var list = mine.Concat(found.Where(f => !mine.Any(m =>
                LyricsMatch.Similar(m.Title, f.Title) > 0.7 && LyricsMatch.Similar(m.Artist, f.Artist) > 0.5))).ToList();

            Busy.IsVisible = Busy.IsRunning = false;
            Results.ItemsSource = list;
            Results.IsVisible = list.Count > 0;
            if (list.Count == 0)
            {
                HintLabel.Text = "Ничего не нашли. Попробуйте другой запрос или загрузите свой файл.";
                HintLabel.IsVisible = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (cts.IsCancellationRequested) return;
            Busy.IsVisible = Busy.IsRunning = false;
            Results.IsVisible = false;
            HintLabel.Text = "Не удалось выполнить поиск. Проверьте интернет и попробуйте ещё раз.";
            HintLabel.IsVisible = true;
        }
    }

    async void OnResultTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
        if (c.IsDownloaded)
        {
            var t = Library.Items.FirstOrDefault(x => x.Id == c.TrackId);
            if (t != null)
            {
                AppState.Current = t;
                await Go("player");
                return;
            }
        }
        AppState.ChartPick = c;
        AppState.ChartPickSource = null; // из поиска, не из чарта
        await Go("chart-track");
    }

    async void OnUploadTapped(object sender, TappedEventArgs e)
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
        await Go("processing");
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

    // ---------- главная: скачанные и чарты ----------

    void RefreshDownloaded()
    {
        var items = Library.Items.ToList();
        DownloadedSection.IsVisible = items.Count > 0;
        BindableLayout.SetItemsSource(DownloadedList, items);
    }

    async void OnDownloadedTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrackItem t) return;
        AppState.Current = t;
        await Go("player");
    }

    void OnYandex(object sender, EventArgs e) => _ = LoadChart(Charts.Yandex, false);
    void OnApple(object sender, EventArgs e) => _ = LoadChart(Charts.Apple, false);
    void OnSpotify(object sender, EventArgs e) => _ = LoadChart(Charts.Spotify, false);

    string shownChart;
    DateTime shownAt;
    CancellationTokenSource chartCts;

    async Task LoadChart(string src, bool force)
    {
        Charts.Source = src;
        StyleChartButtons(src);
        ChartTitle.Text = Charts.TitleOf(src);

        chartCts?.Cancel();
        var cts = chartCts = new CancellationTokenSource();

        var cached = await Task.Run(() => Charts.Cached(src));
        if (cts.IsCancellationRequested) return;
        bool hasCache = cached.HasValue;
        if (hasCache)
        {
            if (shownChart != src || shownAt != cached.Value.updated)
                ShowChart(src, cached.Value.items, cached.Value.updated, cts.Token);
        }
        else
        {
            HomeList.ItemsSource = null;
            shownChart = null;
            ChartUpdated.Text = "";
        }
        if (hasCache && !force && Charts.IsFresh(cached.Value.updated)) return;

        ChartError.IsVisible = false;
        if (!hasCache) ChartBusy.IsVisible = ChartBusy.IsRunning = true;
        try
        {
            var items = await Task.Run(() => Charts.FetchAsync(src, cts.Token));
            if (cts.IsCancellationRequested || Charts.Source != src) return;
            ShowChart(src, items, DateTime.Now, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (cts.IsCancellationRequested || Charts.Source != src) return;
            if (!hasCache)
            {
                ChartError.Text = $"Не удалось загрузить чарт {Charts.NameOf(src)}. Проверьте интернет или выберите другой.";
                ChartError.IsVisible = true;
            }
        }
        finally
        {
            if (cts == chartCts) ChartBusy.IsVisible = ChartBusy.IsRunning = false;
        }
    }

    void ShowChart(string src, List<ChartEntry> items, DateTime updated, CancellationToken ct)
    {
        shownChart = src;
        shownAt = updated;
        HomeList.ItemsSource = items;
        ChartUpdated.Text = "обновлено " + updated.ToString("HH:mm");
        // у Spotify нет обложек — догружаем в фоне
        if (items.Any(i => !i.HasCover))
            _ = Task.Run(() => CoverCache.FillAsync(items, ct));
    }

    void StyleChartButtons(string src)
    {
        var accent = Color.FromArgb("#FF3EA5");
        foreach (var (b, id) in new[] { (YandexButton, Charts.Yandex), (AppleButton, Charts.Apple), (SpotifyButton, Charts.Spotify) })
        {
            b.BackgroundColor = src == id ? accent : Colors.Transparent;
            b.TextColor = src == id ? Color.FromArgb("#0A0A0F") : Color.FromArgb("#C8C8D6");
        }
    }

    async void OnChartTapped(object sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
        AppState.ChartPick = c;
        AppState.ChartPickSource = Charts.Source;
        await Go("chart-track");
    }
}
