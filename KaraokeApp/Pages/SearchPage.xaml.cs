using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class SearchPage : ContentPage
{
    CancellationTokenSource searchCts;

    /// <summary>Вызывается при повторном нажатии на вкладку «Поиск»: ставит курсор в поле и открывает клавиатуру.</summary>
    public static Action FocusQuery;
    static string pendingQuery;
    /// <summary>Открыть вкладку «Поиск» и сразу искать этот запрос (меню по долгому нажатию).</summary>
    public static async void RunQuery(string q)
    {
        try
        {
            pendingQuery = q;
            try { await Shell.Current.GoToAsync("//search"); } catch { }
            Instance?.ApplyPending();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "RunQuery: " + ex.Message); }
    }
    static SearchPage Instance;
    void ApplyPending()
    {
        var q = pendingQuery; pendingQuery = null;
        if (string.IsNullOrEmpty(q)) return;
        MainThread.BeginInvokeOnMainThread(() => { QueryEntry.Text = q; _ = SearchDebounced(q, 0); });
    }

    public SearchPage()
    {
#if IOS
        InitializeComponent(); Loaded += (s, e) => { TopFade.Attach(SearchBox, IdlePanel, Results); if (SearchBox.Parent is Grid g) Controls.TopPlate.Add(g, SearchBox, SearchBox); };
#else
        InitializeComponent();
#endif
        Instance = this; FocusQuery = () => MainThread.BeginInvokeOnMainThread(() => QueryEntry.Focus()); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        BuildIdle();
        ApplyPending();
    }

    void BuildIdle()
    {
        PopularFlex.Children.Clear();
        var pop = HomeFeed.PopularQueries(10);
        foreach (var q in pop) PopularFlex.Children.Add(Chip(q));
        if (pop.Count == 0)
            PopularFlex.Children.Add(new Label { Text = "Появятся, когда загрузятся чарты.", FontSize = 14, TextColor = (Color)Application.Current.Resources["MutedColor"] });

        RecentList.Children.Clear();
        var rec = HomeFeed.Recent;
        RecentHeader.IsVisible = rec.Count > 0;
        foreach (var q in rec)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)), Padding = new Thickness(0, 8) };
            var l = new Label { Text = "🕘  " + q, FontSize = 15, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
            var tap = new TapGestureRecognizer();
            var qq = q;
            tap.Tapped += (_, _) => { Haptic.Tap(); QueryEntry.Text = qq; _ = SearchDebounced(qq, 0); };
            l.GestureRecognizers.Add(tap);
            var x = new Label { Text = "✕", FontSize = 15, TextColor = (Color)Application.Current.Resources["DimColor"], Padding = new Thickness(12, 0), VerticalOptions = LayoutOptions.Center };
            var tx = new TapGestureRecognizer();
            tx.Tapped += (_, _) => { HomeFeed.RemoveRecent(qq); BuildIdle(); };
            x.GestureRecognizers.Add(tx);
            row.Add(l); row.Add(x, 1);
            RecentList.Children.Add(row);
        }
    }

    View Chip(string q)
    {
        var b = new Border
        {
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(14, 8),
            BackgroundColor = Color.FromArgb("#1E1B2B"),
            Stroke = Color.FromArgb("#3A2A5C"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            Content = new Label { Text = q, FontSize = 14 }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { Haptic.Tap(); QueryEntry.Text = q; _ = SearchDebounced(q, 0); };
        b.GestureRecognizers.Add(tap);
        return b;
    }

    void OnClearRecent(object sender, TappedEventArgs e) { HomeFeed.ClearRecent(); BuildIdle(); }

    void ResetSearch()
    {
        searchCts?.Cancel();
        QueryEntry.Text = "";
        QueryEntry.Unfocus();
        ShowIdle();
    }

    void ShowIdle()
    {
        ResultsPanel.IsVisible = false;
        IdlePanel.IsVisible = true;
        ClearButton.IsVisible = false;
        Busy.IsVisible = Busy.IsRunning = false;
        BuildIdle();
    }

    void OnClear(object sender, EventArgs e)
    {
        // «×» только стирает текст, клавиатура остаётся — можно сразу писать заново
        searchCts?.Cancel();
        QueryEntry.Text = "";
        ShowIdle();
        QueryEntry.Focus();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!string.IsNullOrEmpty(QueryEntry.Text) || ResultsPanel.IsVisible) { ResetSearch(); return true; }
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
        if (q.Length > 100) q = q.Substring(0, 100);   // разумный предел длины запроса

        if (q.Length < 2)
        {
            ResultsPanel.IsVisible = false;
            IdlePanel.IsVisible = true;
            Busy.IsVisible = Busy.IsRunning = false;
            return;
        }

        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
            IdlePanel.IsVisible = false;
            ResultsPanel.IsVisible = true;
            HintLabel.IsVisible = false;
            Results.IsVisible = false;
            Busy.IsVisible = Busy.IsRunning = true;

            var mine = MusicSearch.Downloaded(q);
            var found = await MusicSearch.SearchAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            var list = mine.Concat(found.Where(f => !mine.Any(m =>
                LyricsMatch.Similar(m.Title, f.Title) > 0.7 && LyricsMatch.Similar(m.Artist, f.Artist) > 0.5))).ToList();

            Busy.IsVisible = Busy.IsRunning = false;
            Results.ItemsSource = list;
            Results.IsVisible = list.Count > 0;
            if (list.Count > 0) HomeFeed.AddRecent(q);
            else
            {
                HintLabel.Text = "Ничего не нашли. Попробуйте другой запрос или загрузите свой файл на главной.";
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
        try
        {
            if ((sender as BindableObject)?.BindingContext is not ChartEntry c) return;
            try
            {
                if (c.IsDownloaded)
                {
                    var t = Library.Items.FirstOrDefault(x => x.Id == c.TrackId);
                    if (t != null) { await Playback.StartQuietAsync(t, this); return; }
                }
                AppState.ChartPick = c;
                AppState.ChartPickSource = null;
                await Shell.Current.GoToAsync("chart-track");
            }
            catch (Exception ex) { Dbg.Log("nav", ex.Message); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnResultTapped: " + ex.Message); }
    }
}
