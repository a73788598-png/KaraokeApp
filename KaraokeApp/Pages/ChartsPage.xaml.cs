using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class ChartsPage : ContentPage
{
    string shown;
    DateTime shownAt;
    CancellationTokenSource cts;

    static WeakReference<ChartsPage> live;
    public ChartsPage()
    {
        InitializeComponent(); live = new WeakReference<ChartsPage>(this);
#if IOS
        Loaded += (s, e) => { TopFade.Attach(ChipsRow, List); if (ChipsRow.Parent is Grid g) Controls.TopPlate.Add(g, TitleRow, ChipsRow); };
#endif
    }

    /// <summary>Выбрать чарт из меню долгого нажатия: работает и когда страница уже открыта (OnAppearing тогда не вызывается).</summary>
    public static async void Pick(string f)
    {
        try
        {
            HomeFeed.Filter = f;
            await Shell.Current.GoToAsync("//charts");
            if (live != null && live.TryGetTarget(out var pg)) { shownResetFor(pg); _ = pg.Load(f, false); }
        }
        catch { }
    }
    static void shownResetFor(ChartsPage pg) { pg.shown = null; }


    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = Load(HomeFeed.Filter, false);
    }

    void OnAll(object s, EventArgs e) { Haptic.Tap(); _ = Load(HomeFeed.All, false); }
    void OnYandex(object s, EventArgs e) { Haptic.Tap(); _ = Load(Charts.Yandex, false); }
    void OnSpotify(object s, EventArgs e) { Haptic.Tap(); _ = Load(Charts.Spotify, false); }
    void OnApple(object s, EventArgs e) { Haptic.Tap(); _ = Load(Charts.Apple, false); }

    async void OnChartRefresh(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            try { await Load(HomeFeed.Filter, true); }
            catch { }
            finally { ChartRefresh.IsRefreshing = false; }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnChartRefresh: " + ex.Message); }
    }

    async Task Load(string f, bool force)
    {
        HomeFeed.Filter = f;
        Style(f);
        ChartTitle.Text = HomeFeed.TitleOf(f);

        cts?.Cancel();
        var my = cts = new CancellationTokenSource();

        var cached = await Task.Run(() => HomeFeed.LoadCached(f));
        if (my.IsCancellationRequested) return;
        bool has = cached != null && cached.Count > 0;
        if (has)
        {
            if (shown != f || (DateTime.Now - shownAt).TotalMinutes > 1) Show(f, cached, my.Token);
        }
        else
        {
            List.ItemsSource = null;
            shown = null;
            ChartUpdated.Text = "";
        }
        if (has && !force && f != HomeFeed.All) { var c = Charts.Cached(f); if (c.HasValue && Charts.IsFresh(c.Value.updated)) return; }
        if (has && !force && f == HomeFeed.All && (DateTime.Now - shownAt).TotalMinutes < 30) return;

        ChartError.IsVisible = false;
        if (!has) ChartBusy.IsVisible = ChartBusy.IsRunning = true;
        try
        {
            var items = await Task.Run(() => HomeFeed.LoadAsync(f, force, my.Token));
            if (my.IsCancellationRequested || HomeFeed.Filter != f) return;
            if (items != null && items.Count > 0) Show(f, items, my.Token);
            else if (!has) { ChartError.Text = "Чарт сейчас недоступен. Проверьте интернет."; ChartError.IsVisible = true; }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (my.IsCancellationRequested || HomeFeed.Filter != f) return;
            if (has && force) ChartUpdated.Text = "не удалось обновить";
            if (!has) { ChartError.Text = "Не удалось загрузить чарт. Проверьте интернет или выберите другой."; ChartError.IsVisible = true; }
        }
        finally
        {
            if (my == cts) ChartBusy.IsVisible = ChartBusy.IsRunning = false;
        }
    }

    void Show(string f, List<ChartEntry> items, CancellationToken ct)
    {
        shown = f;
        shownAt = DateTime.Now;
        List.ItemsSource = items;
        ChartUpdated.Text = "обновлено " + DateTime.Now.ToString("HH:mm");
        if (items.Any(i => !i.HasCover)) _ = Task.Run(() => CoverCache.FillAsync(items, ct));
    }

    void Style(string f)
    {
        foreach (var (b, id) in new[] { (AllButton, HomeFeed.All), (YandexButton, Charts.Yandex), (SpotifyButton, Charts.Spotify), (AppleButton, Charts.Apple) })
        {
            bool on = f == id;
            b.BackgroundColor = on ? Color.FromArgb("#FF2E93") : Color.FromArgb("#1E1B2B");
            b.TextColor = on ? Colors.White : Color.FromArgb("#C8C8D6");
        }
    }

    async void OnChartTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
            Haptic.Tap();
            AppState.ChartPick = c;
            // позицию и название чарта показываем только для одиночного чарта, не для общего
            AppState.ChartPickSource = HomeFeed.Filter == HomeFeed.All ? null : HomeFeed.Filter;
            await Shell.Current.GoToAsync("chart-track");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnChartTapped: " + ex.Message); }
    }
}
