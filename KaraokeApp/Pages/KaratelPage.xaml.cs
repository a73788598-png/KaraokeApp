using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Окно ассистента «Каратель»: чат, быстрые подсказки, выполнение команд из белого списка.</summary>
public partial class KaratelPage : ContentPage
{
    static bool open, reopen, hooked;
    bool busy;
    Label typing;
    CancellationTokenSource cardCts;

#if IOS
    static UIKit.UIViewController sheetVc;
    sealed class SheetDel : UIKit.UIAdaptivePresentationControllerDelegate
    {
        public override void DidDismiss(UIKit.UIPresentationController presentationController) { open = false; sheetVc = null; try { VoiceInput.Stop(); } catch { } }
    }
#endif

    /// <summary>Когда человек вышел из карточки трека «назад», чат Карателя открывается снова; если ушёл дальше (скачивание, плеер) — нет.</summary>
    static void Hook()
    {
        if (hooked || Shell.Current == null) return;
        hooked = true;
        Shell.Current.Navigated += (s, e) =>
        {
            if (!reopen) return;
            var loc = e.Current?.Location?.OriginalString ?? "";
            if (loc.Contains("chart-track")) return;
            reopen = false;
            if (loc.Contains("processing") || loc.Contains("player")) return;
            MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(350); await ShowAsync(); });
        };
    }

    /// <summary>Открыть окно ассистента (из пузыря или Настроек).</summary>
    public static async Task ShowAsync()
    {
        if (open) return;
        open = true;
        try
        {
            Haptic.Tap();
            Hook();
            var page = new KaratelPage();
#if IOS
            var win = Application.Current?.Windows.FirstOrDefault();
            var ctx = win?.Handler?.MauiContext;
            var top = UIKit.UIApplication.SharedApplication.ConnectedScenes.OfType<UIKit.UIWindowScene>()
                .SelectMany(w => w.Windows).FirstOrDefault(w => w.IsKeyWindow)?.RootViewController;
            while (top?.PresentedViewController != null) top = top.PresentedViewController;
            if (ctx == null || top == null) { open = false; return; }
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(page, ctx);
            var vc = new UIKit.UIViewController { ModalPresentationStyle = UIKit.UIModalPresentationStyle.PageSheet };
            vc.OverrideUserInterfaceStyle = UIKit.UIUserInterfaceStyle.Dark;
            native.Frame = vc.View.Bounds;
            native.AutoresizingMask = UIKit.UIViewAutoresizing.FlexibleWidth | UIKit.UIViewAutoresizing.FlexibleHeight;
            vc.View.AddSubview(native);
            var sp = vc.SheetPresentationController;
            if (sp != null)
            {
                // половина экрана, можно вытянуть на весь
                sp.Detents = new[] { UIKit.UISheetPresentationControllerDetent.CreateMediumDetent(), UIKit.UISheetPresentationControllerDetent.CreateLargeDetent() };
                sp.PrefersGrabberVisible = true;
                sp.PreferredCornerRadius = 28;
                sp.SelectedDetentIdentifier = UIKit.UISheetPresentationControllerDetentIdentifier.Medium;
            }
            vc.PresentationController.Delegate = new SheetDel();
            sheetVc = vc;
            await top.PresentViewControllerAsync(vc, true);
#else
            await Shell.Current.Navigation.PushModalAsync(page);
#endif
        }
        catch { open = false; }
    }

    public KaratelPage()
    {
        InitializeComponent();
        if (Karatel.History.Count == 0)
            AddBubble("Привет! Я Каратель 😎 Найду трек, включу или переключу, открою нужный раздел, объясню, как тут всё устроено, и просто поболтаю. Что делаем?", false);
        else
            foreach (var m in Karatel.History)
            {
                AddBubble(m.Text, m.Role == "user");
                if (m.Cards != null) foreach (var c in m.Cards) AddCard(c);
            }
        foreach (var c in new[] { "Найди популярный трек", "Что нового в приложении?", "Как сделать резервную копию?", "Включи следующий" })
        {
            var b = new Button { Text = c, FontSize = 13, TextColor = Colors.White, BackgroundColor = Color.FromArgb("#241B3D"), CornerRadius = 16, Padding = new Thickness(14, 0), HeightRequest = 34 };
            var cc = c;
            b.Clicked += (_, _) => { Haptic.Tap(); _ = SendAsync(cc); };
            Chips.Add(b);
        }
    }

    

    void AddBubble(string text, bool mine)
    {
        var lbl = new Label { Text = text, TextColor = Colors.White, FontSize = 15 };
        var b = new Border
        {
            Content = lbl,
            Padding = new Thickness(14, 10),
            StrokeThickness = 0,
            BackgroundColor = mine ? Color.FromArgb("#B0338A") : Color.FromArgb("#1F1838"),
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            MaximumWidthRequest = 300,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(18) }
        };
        Chat.Add(b);
        _ = ScrollDown();
    }

    /// <summary>Карточка предложенного трека: обложка, название, исполнитель. Тап — наша карточка (скачать / сделать караоке).</summary>
    void AddCard(ChartEntry c)
    {
        var cover = new Border
        {
            WidthRequest = 56, HeightRequest = 56, StrokeThickness = 0, BackgroundColor = Color.FromArgb("#2A2046"),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(12) },
            Content = new Image { Source = c.CoverUrl, Aspect = Aspect.AspectFill }
        };
        var texts = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        texts.Add(new Label { Text = c.Title, TextColor = Colors.White, FontSize = 15, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation });
        texts.Add(new Label { Text = c.Artist, TextColor = Color.FromArgb("#9A93B5"), FontSize = 13, LineBreakMode = LineBreakMode.TailTruncation });
        var g = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(56), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)), ColumnSpacing = 12 };
        g.Add(cover, 0, 0); g.Add(texts, 1, 0);
        g.Add(new Label { Text = "›", TextColor = Color.FromArgb("#FF3EA5"), FontSize = 26, VerticalOptions = LayoutOptions.Center }, 2, 0);
        var card = new Border
        {
            Content = g, Padding = new Thickness(10), StrokeThickness = 1, Stroke = Color.FromArgb("#3A2F5C"), BackgroundColor = Color.FromArgb("#1A1430"),
            HorizontalOptions = LayoutOptions.Fill, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(18) }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => { Haptic.Tap(); await OpenCardAsync(c); };
        card.GestureRecognizers.Add(tap);
        Chat.Add(card);
        _ = ScrollDown();
    }

    async Task OpenCardAsync(ChartEntry c)
    {
        AppState.ChartPick = c;
        AppState.ChartPickSource = null;
        reopen = true;
        await CloseAsync();
        await Task.Delay(250);
        try { await Shell.Current.GoToAsync("chart-track"); } catch { reopen = false; }
    }

    async Task AddSuggestionsAsync(List<Karatel.Act> sug)
    {
        var cards = new List<ChartEntry>();
        cardCts?.Cancel();
        cardCts = new CancellationTokenSource();
        foreach (var a in sug.Take(3))
        {
            try
            {
                string q = (a.Name + " " + a.Query).Trim();
                if (q.Length == 0) continue;
                var found = await MusicSearch.SearchAsync(q, cardCts.Token);
                var best = found.FirstOrDefault(x => LyricsMatch.Norm(x.Title) == LyricsMatch.Norm(a.Query)) ?? found.FirstOrDefault();
                if (best == null || cards.Any(x => x.Title == best.Title && x.Artist == best.Artist)) continue;
                cards.Add(best);
                AddCard(best);
            }
            catch { }
        }
        if (cards.Count > 0 && Karatel.History.Count > 0) Karatel.History[^1].Cards = cards;
    }

    async Task ScrollDown()
    {
        await Task.Delay(60);
        try { await Scroll.ScrollToAsync(0, Math.Max(0, Chat.Height), false); } catch { }
    }

    void OnSend(object sender, EventArgs e) => _ = SendAsync(Input.Text);

    async Task SendAsync(string text)
    {
        text = (text ?? "").Trim();
        if (busy || text.Length == 0) return;
        busy = true;
        Input.Text = "";
        AddBubble(text, true);
        typing = new Label { Text = "Каратель печатает…", TextColor = Color.FromArgb("#9A93B5"), FontSize = 13 };
        Chat.Add(typing);
        _ = ScrollDown();
        var ans = await Karatel.AskAsync(text);
        AddBubble(ans.Reply, false);
        var sug = ans.Actions.Where(a => a.Type == "suggest_track").ToList();
        var rest = ans.Actions.Where(a => a.Type != "suggest_track").ToList();
        if (sug.Count > 0) await AddSuggestionsAsync(sug);
        Chat.Remove(typing);
        busy = false;
        // карточки трека чат не закрывают; остальные команды (открыть раздел, включить, поиск) — как раньше
        if (rest.Count > 0)
        {
            await Task.Delay(600);
            await CloseAsync();
            await Karatel.RunAsync(rest);
        }
    }

    IDispatcherTimer levelTimer;

    void OnVoiceClose(object sender, EventArgs e) { Haptic.Tap(); VoiceInput.Stop(); }

    async void OnMic(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (VoiceInput.Listening) { VoiceInput.Stop(); return; }
        if (busy) return;
        VoiceLayer.IsVisible = true;
        VoicePhase.Text = "Слушаю…"; VoiceText.Text = "";
        OrbFace.Mood = "listen";
        double lv = 0;
        levelTimer = Dispatcher.CreateTimer();
        levelTimer.Interval = TimeSpan.FromMilliseconds(33);
        levelTimer.Tick += (_, _) =>
        {
            double target = VoiceInput.Level;
            lv += (target - lv) * (target > lv ? 0.35 : 0.15);   // вверх быстрее, вниз плавнее
            OrbFace.Level = lv;
        };
        levelTimer.Start();
        string said = await VoiceInput.ListenAsync(t => { Input.Text = t; VoiceText.Text = t; });
        try { levelTimer.Stop(); } catch { }
        OrbFace.Level = 0;
        if (!string.IsNullOrWhiteSpace(said))
        {
            VoicePhase.Text = "Думаю…"; OrbFace.Mood = "think";
            await Task.Delay(250);
            VoiceLayer.IsVisible = false; OrbFace.Mood = "idle";
            await SendAsync(said);
        }
        else
        {
            VoiceLayer.IsVisible = false; OrbFace.Mood = "idle"; Input.Text = "";
            AddBubble("Не расслышал. Нажми 🎤 и скажи ещё раз (или проверь доступ к микрофону в настройках телефона).", false);
        }
    }

    async Task CloseAsync()
    {
        VoiceInput.Stop();
        open = false;
#if IOS
        try { var v = sheetVc; sheetVc = null; if (v != null) await v.DismissViewControllerAsync(true); } catch { }
#else
        try { await Navigation.PopModalAsync(); } catch { }
#endif
    }

    async void OnClose(object sender, EventArgs e) { Haptic.Tap(); await CloseAsync(); }
    protected override bool OnBackButtonPressed() { _ = CloseAsync(); return true; }
}
